using System;
using System.Collections.Generic;
using System.Linq;
using Clipper2Lib;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace BtrLibrary
{
    /// <summary>
    /// BTR Lighten inside SOLIDWORKS: reads the selected flat face of a part (outline and holes), shows the Lighten
    /// card, then sketches the pockets on that face and cuts them through all, as one undo step. The face is read in
    /// a 2D frame of our own (x along the outline's longest straight edge, so 0° lines the pattern up with the plate);
    /// at cut time each point goes frame → model → the sketch's own coordinates.
    /// </summary>
    internal static class LightenSw
    {
        private const double MM = 0.001;

        /// <summary>The face's plane: origin, x, y and the outward normal (model space, metres).</summary>
        internal sealed class Frame
        {
            public double[] O, X, Y, N;
            public PointD To2d(double[] p) { var d = V.Sub(p, O); return new PointD(V.Dot(d, X) / MM, V.Dot(d, Y) / MM); }
            public double[] To3d(PointD q) => V.Add(O, V.Add(V.Mul(X, q.x * MM), V.Mul(Y, q.y * MM)));
        }

        /// <summary>
        /// Lighten from an assembly: opens the plate's part in its own window (Open Part), selects the face there that
        /// matches the one picked in the assembly (same area, same plane in part or assembly space), then runs Lighten.
        /// </summary>
        public static void RunOnComponent(ISldWorks app, IModelDoc2 asm, IComponent2 comp, IFace2 asmFace, Action<string, bool> status)
        {
            if (!(comp.GetModelDoc2() is IModelDoc2 model) || model.GetType() != (int)swDocumentTypes_e.swDocPART)
            { status("Lighten needs a plate that is a part, not a sub-assembly.", true); return; }
            double area = asmFace.GetArea();
            var want = (double[])((ISurface)asmFace.GetSurface()).PlaneParams;   // normal xyz, point xyz

            asm.ClearSelection2(true);
            comp.Select4(false, null, false);
            ((IAssemblyDoc)asm).OpenCompFile();
            var part = app.ActiveDoc as IModelDoc2;
            if (part == null || part.GetType() != (int)swDocumentTypes_e.swDocPART)
            { status("Couldn't open the plate's part: right-click it › Open Part, select the face, then Lighten.", true); return; }

            var mu = (IMathUtility)app.GetMathUtility();
            var xf = comp.Transform2;
            IFace2 best = null; double bestScore = double.MaxValue;
            foreach (object b in (object[])((IPartDoc)part).GetBodies2((int)swBodyType_e.swSolidBody, true) ?? new object[0])
                foreach (object o in (object[])((IBody2)b).GetFaces() ?? new object[0])
                {
                    var f = (IFace2)o;
                    var su = (ISurface)f.GetSurface();
                    if (!su.IsPlane() || Math.Abs(f.GetArea() - area) > 1e-6 * Math.Max(area, 1e-6)) continue;
                    var pp = (double[])su.PlaneParams;
                    double score = PlaneGap(pp, want);
                    if (xf != null)
                    {
                        var n = (double[])((IMathVector)((IMathVector)mu.CreateVector(new[] { pp[0], pp[1], pp[2] })).MultiplyTransform(xf)).ArrayData;
                        var p = (double[])((IMathPoint)((IMathPoint)mu.CreatePoint(new[] { pp[3], pp[4], pp[5] })).MultiplyTransform(xf)).ArrayData;
                        score = Math.Min(score, PlaneGap(new[] { n[0], n[1], n[2], p[0], p[1], p[2] }, want));
                    }
                    if (score < bestScore) { bestScore = score; best = f; }
                }
            if (best == null || bestScore > 1e-4)
            { status("Opened the plate's part, but couldn't find the same face: select it there and press A.", true); return; }
            part.ClearSelection2(true);
            ((IEntity)best).Select4(false, null);
            Run(app, status);
        }

        /// <summary>How far apart two planes (normal, point) are: normal mismatch plus the point's distance off the other plane.</summary>
        private static double PlaneGap(double[] a, double[] b)
        {
            double dot = a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
            if (dot < 0.9999) return double.MaxValue;
            return (1 - dot) + Math.Abs((a[3] - b[3]) * b[0] + (a[4] - b[4]) * b[1] + (a[5] - b[5]) * b[2]);
        }

        public static void Run(ISldWorks app, Action<string, bool> status)
        {
            var doc = app.ActiveDoc as IModelDoc2;
            if (doc == null) { status("Open a part and select the flat face to lighten.", true); return; }
            var sel = (ISelectionMgr)doc.SelectionManager;
            var face = sel.GetSelectedObjectCount2(-1) > 0 ? sel.GetSelectedObject6(1, -1) as IFace2 : null;
            if (doc.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                status(face != null
                    ? "Lighten works in the plate's own part: right-click the plate › Open Part, select the face there, then Lighten."
                    : "Open the plate part and select the flat face to lighten.", true);
                return;
            }
            if (face == null) { status("Select the flat face of the plate to lighten first.", true); return; }
            if (!((ISurface)face.GetSurface()).IsPlane()) { status("Lighten needs a flat face: the selected face is curved.", true); return; }

            LightenProfile profile; Frame frame;
            try { profile = ReadFace(face, out frame); }
            catch (Exception ex) { status("Couldn't read the face: " + ex.Message, true); return; }

            var p = Settings.LightenParams();
            using (var card = new LightenCard(profile, p))
            {
                if (card.ShowDialog() != System.Windows.Forms.DialogResult.OK) { status("Lighten cancelled.", false); return; }
                p = card.Params;
            }
            Settings.SaveLightenParams(p);

            var res = Lighten.Compute(profile, p);
            if (res.Pockets.Count == 0) { status("Nothing to cut with those settings.", true); return; }
            string err;
            using (Inserter.Undo(doc, "BTR Lighten"))
                err = Cut(app, doc, face, frame, res);
            if (err != null) { status(err, true); return; }
            status($"Lightened: {res.Pockets.Count} pockets, {res.RemovedArea / Math.Max(res.FaceArea, 1e-9) * 100:0}% of the face removed. Ctrl+Z undoes it.", false);
        }

        // ------------------------------------------------------------------ reading the face

        public static LightenProfile ReadFace(IFace2 face, out Frame frame)
        {
            var n = V.Norm((double[])face.Normal);
            var loops = ((object[])face.GetLoops()).Cast<ILoop2>().ToList();
            var outerLoop = loops.FirstOrDefault(l => l.IsOuter()) ?? throw new InvalidOperationException("the face has no outer loop");

            // x along the longest straight edge of the outline (else any direction square to the normal).
            double[] x = null; double best = 0;
            foreach (IEdge e in (object[])outerLoop.GetEdges())
            {
                var c = (ICurve)e.GetCurve();
                if (!c.IsLine()) continue;
                var cp = e.GetCurveParams3();
                var d = V.Sub((double[])cp.EndPoint, (double[])cp.StartPoint);
                double len = V.Len(d);
                if (len > best) { best = len; x = d; }
            }
            if (x == null) x = Math.Abs(n[0]) < 0.9 ? new[] { 1.0, 0, 0 } : new[] { 0.0, 1, 0 };
            x = V.Norm(V.Sub(x, V.Mul(n, V.Dot(x, n))));
            var y = V.Cross(n, x);

            var pts0 = LoopPoints(outerLoop, out _, out _);
            var box = pts0.Aggregate(new[] { double.MaxValue, double.MaxValue, double.MaxValue, double.MinValue, double.MinValue, double.MinValue },
                (b, p) => new[] { Math.Min(b[0], p[0]), Math.Min(b[1], p[1]), Math.Min(b[2], p[2]), Math.Max(b[3], p[0]), Math.Max(b[4], p[1]), Math.Max(b[5], p[2]) });
            var o = new[] { (box[0] + box[3]) / 2, (box[1] + box[4]) / 2, (box[2] + box[5]) / 2 };
            frame = new Frame { O = o, X = x, Y = y, N = n };

            var prof = new LightenProfile { Outer = Ccw(pts0.Select(frame.To2d).ToList()) };
            int id = 0;
            foreach (var l in loops.Where(l => !l.IsOuter()))
            {
                var pts = LoopPoints(l, out bool isCircle, out double[] circle);
                if (pts.Count < 3) continue;
                var h = new LightenHole { Id = id++, Points = Ccw(pts.Select(frame.To2d).ToList()) };
                if (isCircle)
                {
                    var c2 = frame.To2d(new[] { circle[0], circle[1], circle[2] });
                    h.IsCircle = true; h.Cx = c2.x; h.Cy = c2.y; h.R = circle[6] / MM;
                }
                prof.Holes.Add(h);
            }
            return prof;
        }

        private static List<PointD> Ccw(List<PointD> pts)
        {
            if (Clipper.Area(new PathD(pts)) < 0) pts.Reverse();
            return pts;
        }

        /// <summary>
        /// A loop as model-space points, its edges chained end to end (tessellated arcs and splines). Also says whether
        /// the loop is one circle (a full-circle edge, or arcs of the same circle), with SOLIDWORKS's circle params.
        /// </summary>
        private static List<double[]> LoopPoints(ILoop2 loop, out bool isCircle, out double[] circle)
        {
            isCircle = false; circle = null;
            var segs = new List<List<double[]>>();
            bool allSameCircle = true;
            foreach (IEdge e in (object[])loop.GetEdges())
            {
                var c = (ICurve)e.GetCurve();
                var cp = e.GetCurveParams3();
                var s = (double[])cp.StartPoint; var t = (double[])cp.EndPoint;
                var pts = new List<double[]>();
                if (c.IsCircle())
                {
                    var cpar = (double[])c.CircleParams;    // centre xyz, axis xyz, radius
                    if (circle == null) circle = cpar;
                    else if (V.Len(V.Sub(new[] { cpar[0], cpar[1], cpar[2] }, new[] { circle[0], circle[1], circle[2] })) > 1e-6 || Math.Abs(cpar[6] - circle[6]) > 1e-6) allSameCircle = false;
                }
                else allSameCircle = false;

                if (c.IsLine()) { pts.Add(s); pts.Add(t); }
                else
                {
                    // Sample the curve over the edge's own parameter range (GetTessPts can go the long way round an arc).
                    double u0 = cp.UMinValue, u1 = cp.UMaxValue;
                    int k = c.IsCircle() ? Math.Max(4, (int)Math.Ceiling(Math.Abs(u1 - u0) / (2 * Math.PI / 96))) : 64;
                    for (int i = 0; i <= k; i++)
                    {
                        var ev = (double[])c.Evaluate2(u0 + (u1 - u0) * i / k, 0);
                        pts.Add(new[] { ev[0], ev[1], ev[2] });
                    }
                    if (!cp.Sense) pts.Reverse();
                    if (pts.Count > 2 && V.Len(V.Sub(pts[0], pts[pts.Count - 1])) < 1e-9) pts.RemoveAt(pts.Count - 1);   // full circle
                }
                segs.Add(pts);
            }
            isCircle = circle != null && allSameCircle;

            // Chain the edges by their end points.
            var outp = new List<double[]>();
            if (segs.Count == 0) return outp;
            outp.AddRange(segs[0]);
            var left = segs.Skip(1).ToList();
            while (left.Count > 0)
            {
                var end = outp[outp.Count - 1];
                int k = left.FindIndex(sg => V.Len(V.Sub(sg[0], end)) < 1e-5);
                bool rev = false;
                if (k < 0) { k = left.FindIndex(sg => V.Len(V.Sub(sg[sg.Count - 1], end)) < 1e-5); rev = k >= 0; }
                if (k < 0) k = Enumerable.Range(0, left.Count).OrderBy(i => V.Len(V.Sub(left[i][0], end))).First();
                var next = left[k]; left.RemoveAt(k);
                if (rev) { next = new List<double[]>(next); next.Reverse(); }
                outp.AddRange(V.Len(V.Sub(next[0], end)) < 1e-5 ? next.Skip(1) : next);
            }
            if (outp.Count > 1 && V.Len(V.Sub(outp[0], outp[outp.Count - 1])) < 1e-5) outp.RemoveAt(outp.Count - 1);
            return outp;
        }

        // ------------------------------------------------------------------ cutting

        /// <summary>Sketches the pockets on the face and cuts them through all. Null if it worked, else why not.</summary>
        private static string Cut(ISldWorks app, IModelDoc2 doc, IFace2 face, Frame frame, LightenResult res)
        {
            doc.ClearSelection2(true);
            if (!((IEntity)face).Select4(false, null)) return "Couldn't select the face to sketch on.";
            var sk = doc.SketchManager;
            sk.InsertSketch(true);
            var sketch = sk.ActiveSketch;
            if (sketch == null) return "Couldn't start a sketch on the face.";
            var xf = sketch.ModelToSketchTransform;
            var mu = (IMathUtility)app.GetMathUtility();
            double[] S(PointD q)
            {
                var mp = (IMathPoint)mu.CreatePoint(frame.To3d(q));
                return (double[])((IMathPoint)mp.MultiplyTransform(xf)).ArrayData;
            }

            bool db = sk.AddToDB, show = sk.DisplayWhenAdded;
            sk.AddToDB = true; sk.DisplayWhenAdded = false;
            int made = 0;
            try
            {
                foreach (var pocket in res.Pockets)
                    foreach (var s in Lighten.FitArcs(pocket))
                    {
                        var a = S(s.A); var b = S(s.B);
                        if (s.Arc)
                        {
                            var m = S(s.M);
                            if (sk.Create3PointArc(a[0], a[1], 0, b[0], b[1], 0, m[0], m[1], 0) != null) { made++; continue; }
                        }
                        if (Math.Abs(a[0] - b[0]) + Math.Abs(a[1] - b[1]) < 1e-9) continue;
                        if (sk.CreateLine(a[0], a[1], 0, b[0], b[1], 0) != null) made++;
                    }
            }
            finally { sk.AddToDB = db; sk.DisplayWhenAdded = show; }
            if (made == 0) { sk.InsertSketch(true); return "The pocket sketch came out empty."; }

            // Through all, into the material (the face's outward normal points away from it). Retried the other way.
            var fm = doc.FeatureManager;
            IFeature cut = null;
            foreach (bool dir in new[] { false, true })
            {
                cut = fm.FeatureCut4(true, false, dir, (int)swEndConditions_e.swEndCondThroughAll, (int)swEndConditions_e.swEndCondBlind,
                    0.01, 0.01, false, false, false, false, 0, 0, false, false, false, false, false, true, true, true, true, false,
                    (int)swStartConditions_e.swStartSketchPlane, 0, false, false) as IFeature;
                if (cut != null) break;
            }
            if (cut == null)
            {
                try { if (sk.ActiveSketch != null) sk.InsertSketch(true); } catch { }
                return "SOLIDWORKS couldn't cut the pockets (the sketch is left in the tree to look at).";
            }
            try
            {
                cut.Name = UniqueName(doc, "BTR Lighten");
                if (cut.GetFirstSubFeature() is IFeature skf) skf.Name = UniqueName(doc, "BTR Lighten sketch");
            }
            catch { }
            doc.ClearSelection2(true);
            doc.EditRebuild3();
            doc.GraphicsRedraw2();
            return null;
        }

        private static string UniqueName(IModelDoc2 doc, string name)
        {
            var part = doc as IPartDoc;
            if (part == null || part.FeatureByName(name) == null) return name;
            for (int i = 2; ; i++) if (part.FeatureByName($"{name} {i}") == null) return $"{name} {i}";
        }
    }
}
