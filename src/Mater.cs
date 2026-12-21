using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace BtrLibrary
{
    /// <summary>
    /// Mates a freshly inserted component to what the user selected (FRCShaper-style):
    ///  - a round hole: concentric, and the bolt head / bearing flange sits on the face that was clicked next to;
    ///  - a round shaft: concentric only (it can still slide);
    ///  - a flat of a hex shaft (or hex bore): two flats of the part's hex put against two of the shaft's.
    /// Every method returns null on success, or a short reason.
    /// </summary>
    internal static class Mater
    {
        public static string Mate(ISldWorks app, IModelDoc2 doc, IComponent2 comp, Sel t)
        {
            var g = Geo.Collect(app, comp);
            if (t.Round != null) return t.Round.Concave ? IntoHole(doc, g, t.Round, t.Side) : OntoShaft(doc, g, t.Round);
            if (t.Hex != null) return OnHex(doc, g, t.Hex);
            return "pick a hole, a shaft or a flat of a hex shaft";
        }

        // ---------------------------------------------------------------- round

        public static string IntoHole(IModelDoc2 doc, CompGeo g, Round hole, Flat side)
        {
            Round best = null; double bestScore = double.MaxValue;
            foreach (var c in g.Rounds)
            {
                double rel = Math.Abs(c.R - hole.R) / hole.R;
                if (rel > 0.4) continue;
                double score = rel + (c.Concave ? 0.5 : 0) + (c.R <= hole.R * 1.02 ? 0 : 0.15) - (c.Shoulder != null ? 0.03 : 0);
                if (score < bestScore) { bestScore = score; best = c; }
            }
            if (best == null) return $"nothing on the part fits a {hole.DiaIn:0.###}\" hole";

            if (!Concentric(doc, hole.Ctx, best.Ctx)) return "the concentric mate failed";
            if (side == null) return null;

            // Shoulder (head/flange underside) sits ON the face; a plain end sits flush WITH it.
            var sh = Shoulder(g, best);
            if (sh != null) return Coincident(doc, side.Ctx, sh.Ctx, swMateAlign_e.swMateAlignANTI_ALIGNED) ? null : "concentric only";
            var end = best.Ends.Count > 0 ? best.Ends[0] : null;
            if (end == null) return null;
            return Coincident(doc, side.Ctx, end.Ctx, swMateAlign_e.swMateAlignALIGNED) ? null : "concentric only";
        }

        /// <summary>
        /// The flange underside or screw-head underside for a pilot/shank cylinder. Usually it's a flat right next to the
        /// cylinder (Round.Shoulder), but vendor bearings often have a relief groove between the pilot and the flange, so
        /// failing that: the nearest flat square to the axis, past the far end of the cylinder (within 1/4"), facing back
        /// toward it.
        /// </summary>
        internal static Flat Shoulder(CompGeo g, Round c)
        {
            var sh = c.Shoulder;
            if (sh != null || c.Mid == null) return sh;

            // Where the cylinder's known plain end is (if any), so we look at the other end.
            double endT = 0, half = 0;
            var end = c.Ends.FirstOrDefault();
            if (end != null) { endT = V.Dot(V.Sub(end.P, c.Mid), c.A); half = Math.Abs(endT); }

            Flat best = null; double bestDist = double.MaxValue;
            foreach (var f in g.Flats)
            {
                if (Math.Abs(V.Dot(f.N, c.A)) < 0.995) continue;                 // square to the axis
                if (V.Dot(V.Sub(c.Mid, f.P), f.N) <= 1e-6) continue;             // faces back toward the cylinder
                double t = V.Dot(V.Sub(f.P, c.Mid), c.A);
                if (end != null && Math.Sign(t) == Math.Sign(endT)) continue;    // not the plain end's side
                double past = Math.Abs(t) - half;                                // beyond the cylinder's far end
                if (past < -0.0005 || past > 0.25 * Geo.In) continue;
                if (past < bestDist) { bestDist = past; best = f; }
            }
            return best;
        }

        public static string OntoShaft(IModelDoc2 doc, CompGeo g, Round shaft)
        {
            Round best = null; double bestScore = double.MaxValue;
            foreach (var c in g.Rounds)
            {
                double rel = Math.Abs(c.R - shaft.R) / shaft.R;
                if (rel > 0.4) continue;
                double score = rel + (c.Concave ? 0 : 0.5) + (c.R >= shaft.R * 0.98 ? 0 : 0.15);
                if (score < bestScore) { bestScore = score; best = c; }
            }
            if (best == null) return $"no bore on the part fits a {shaft.DiaIn:0.###}\" shaft";
            return Concentric(doc, shaft.Ctx, best.Ctx) ? null : "the concentric mate failed";
        }

        /// <summary>Puts a part with a round bore (nut, spacer, washer) on an axis, its end against a face.</summary>
        public static string BoreOnAxis(IModelDoc2 doc, CompGeo g, Round axis, Flat face, swMateAlign_e align)
        {
            Round bore = null;
            foreach (var c in g.Rounds) if (c.Concave && (bore == null || c.R < bore.R)) bore = c;
            if (bore == null) return "no bore on the part";
            if (!Concentric(doc, axis.Ctx, bore.Ctx)) return "the concentric mate failed";
            if (face == null || bore.Ends.Count == 0) return null;
            return Coincident(doc, face.Ctx, bore.Ends[0].Ctx, align) ? null : "concentric only";
        }

        // ---------------------------------------------------------------- hex

        public static string OnHex(IModelDoc2 doc, CompGeo g, Hex target)
        {
            Hex best = null; double bestErr = double.MaxValue;
            foreach (var h in g.Hexes)
            {
                if (h.Bore == target.Bore) continue;
                double bore = h.Bore ? h.AF : target.AF, shaft = h.Bore ? target.AF : h.AF;
                double gap = bore - shaft;                   // bore must be the same size or a bit bigger
                if (gap < -0.0003 || gap > 0.0005) continue;   // real hex fits are ~0.002"; 0.02" max
                if (Math.Abs(gap) < bestErr) { bestErr = Math.Abs(gap); best = h; }
            }
            if (best == null)
                return target.Bore
                    ? $"no hex shaft on the part fits a {target.AfIn:0.###}\" hex bore"
                    : $"no hex bore on the part fits a {target.AfIn:0.###}\" hex";

            // A bore's flats face the axis and a shaft's face away, so touching flats are anti-aligned.
            if (!Coincident(doc, target.F1.Ctx, best.F1.Ctx, swMateAlign_e.swMateAlignANTI_ALIGNED))
                return "the hex mate failed";
            if (!Coincident(doc, target.F2.Ctx, best.F2.Ctx, swMateAlign_e.swMateAlignANTI_ALIGNED))
                return "only one hex flat mated (the part can still turn)";
            return null;
        }

        // ---------------------------------------------------------------- mate primitives

        /// <summary>
        /// A gear mate (turning a turns b): ratio a:b as <paramref name="num"/>:<paramref name="den"/> (diameters or
        /// teeth), <paramref name="reverse"/> for wheels that turn the same way (belt, chain).
        /// </summary>
        public static bool Gear(IModelDoc2 doc, object a, object b, double num, double den, bool reverse)
        {
            if (a == null || b == null) return false;
            try
            {
                doc.ClearSelection2(true);
                var sm = (ISelectionMgr)doc.SelectionManager;
                var sd = sm.CreateSelectData(); sd.Mark = 1;
                bool s1 = a is IEntity ea && ea.Select4(true, sd);
                bool s2 = b is IEntity eb && eb.Select4(true, sd);
                if (!s1 || !s2) { MateLog.Write("gear: couldn't select the wheels"); return false; }
                var mate = ((IAssemblyDoc)doc).AddMate5((int)swMateType_e.swMateGEAR, (int)swMateAlign_e.swMateAlignALIGNED, reverse,
                                                        0, 0, 0, num, den, 0, 0, 0, false, false, 0, out int err);
                doc.ClearSelection2(true);
                if (mate == null) MateLog.Write("gear: AddMate5 error " + err);
                return mate != null;
            }
            catch (Exception ex) { MateLog.Write("gear: " + ex.Message); return false; }
        }

        public static bool Concentric(IModelDoc2 doc, object a, object b, bool lockRotation = false) =>
            Make(doc, swMateType_e.swMateCONCENTRIC, a, b, swMateAlign_e.swMateAlignCLOSEST, lockRotation);

        public static bool Coincident(IModelDoc2 doc, object a, object b, swMateAlign_e align) =>
            Make(doc, swMateType_e.swMateCOINCIDENT, a, b, align, false);

        public static bool Parallel(IModelDoc2 doc, object a, object b) =>
            Make(doc, swMateType_e.swMatePARALLEL, a, b, swMateAlign_e.swMateAlignCLOSEST, false);

        /// <summary>A distance mate between two parallel faces (AddMate5). Returns the mate feature, or null.</summary>
        public static object Distance(IModelDoc2 doc, object a, object b, double metres, bool flip) =>
            AddMate(doc, swMateType_e.swMateDISTANCE, swMateAlign_e.swMateAlignCLOSEST, a, b, metres, flip);

        /// <summary>A coincident mate that returns its feature (so it can be deleted again), or null.</summary>
        public static object CoincidentMate(IModelDoc2 doc, object a, object b, swMateAlign_e align) =>
            AddMate(doc, swMateType_e.swMateCOINCIDENT, align, a, b, 0, false);

        private static object AddMate(IModelDoc2 doc, swMateType_e type, swMateAlign_e align, object a, object b, double metres, bool flip)
        {
            string what = type == swMateType_e.swMateDISTANCE ? "distance" : type.ToString();
            if (a == null || b == null) { MateLog.Write(what + ": missing entity"); return null; }
            var assy = (IAssemblyDoc)doc;
            try
            {
                doc.ClearSelection2(true);
                var sd = ((ISelectionMgr)doc.SelectionManager).CreateSelectData();
                sd.Mark = 1;
                bool s1 = a is IEntity ea && ea.Select4(true, sd);
                bool s2 = b is IEntity eb && eb.Select4(true, sd);
                int err = 0;
                var mate = assy.AddMate5((int)type, (int)align, flip,
                                         metres, metres, metres, 1, 1, 0, 0, 0, false, false, 0, out err);
                doc.ClearSelection2(true);
                if (mate == null) MateLog.Write($"{what} FAILED: {(swAddMateError_e)err}; selected {s1}/{s2}; {Describe(a)} / {Describe(b)}");
                return mate;
            }
            catch (Exception ex) { MateLog.Write(what + " FAILED: " + ex.Message); return null; }
        }

        /// <summary>Deletes a mate made a moment ago (to try it the other way round).</summary>
        public static void Delete(IModelDoc2 doc, object mate)
        {
            try
            {
                doc.ClearSelection2(true);
                if (mate is IFeature f && f.Select2(false, 0)) doc.Extension.DeleteSelection2(0);
                doc.ClearSelection2(true);
            }
            catch (Exception ex) { MateLog.Write("couldn't delete a mate: " + ex.Message); }
        }

        /// <summary>
        /// CreateMate with feature data first; if SOLIDWORKS returns nothing, select both entities and try the classic
        /// AddMate5, which at least says why (swAddMateError_e). Every failure goes to mates.log (⋯ › Show mate log).
        /// </summary>
        private static bool Make(IModelDoc2 doc, swMateType_e type, object a, object b, swMateAlign_e align, bool lockRotation)
        {
            string name = type.ToString().Replace("swMate", "").ToLowerInvariant();
            if (a == null || b == null)
            {
                MateLog.Write($"{name}: missing entity ({Describe(a)} / {Describe(b)})");
                return false;
            }
            var assy = (IAssemblyDoc)doc;

            string first;
            try
            {
                object d = assy.CreateMateData((int)type);
                var ents = new[] { a, b };
                switch (d)
                {
                    case IConcentricMateFeatureData c:
                        c.EntitiesToMate = ents; c.MateAlignment = (int)align; c.LockRotation = lockRotation; break;
                    case ICoincidentMateFeatureData co:
                        co.EntitiesToMate = ents; co.MateAlignment = (int)align; break;
                    case IParallelMateFeatureData p:
                        p.EntitiesToMate = ents; p.MateAlignment = (int)align; break;
                }
                if (d != null && assy.CreateMate(d) != null) return true;
                first = d == null ? "CreateMateData returned null" : "CreateMate returned null";
            }
            catch (Exception ex) { first = "CreateMate threw " + ex.Message; }

            try
            {
                doc.ClearSelection2(true);
                var sm = (ISelectionMgr)doc.SelectionManager;
                var sd = sm.CreateSelectData();
                sd.Mark = 1;
                bool s1 = a is IEntity ea && ea.Select4(true, sd);
                bool s2 = b is IEntity eb && eb.Select4(true, sd);
                int err = 0;
                var mate = assy.AddMate5((int)type, (int)align, false, 0, 0, 0, 1, 1, 0, 0, 0, false, lockRotation,
                                         0, out err);
                doc.ClearSelection2(true);
                if (mate != null)
                {
                    MateLog.Write($"{name}: {first}; AddMate5 worked");
                    return true;
                }
                MateLog.Write($"{name} FAILED: {first}; AddMate5 {(swAddMateError_e)err}; selected {s1}/{s2}; " +
                              $"{Describe(a)} / {Describe(b)}; align {align}");
            }
            catch (Exception ex)
            {
                MateLog.Write($"{name} FAILED: {first}; AddMate5 threw {ex.Message}; {Describe(a)} / {Describe(b)}");
            }
            return false;
        }

        /// <summary>What an entity is and whether it's in the assembly's context (has a component) or only the part's.</summary>
        private static string Describe(object o)
        {
            if (o == null) return "null";
            try
            {
                string kind = o is IFace2 f ? (Geo.IsCylinder(f) ? "cyl face" : Geo.IsPlane(f) ? "flat face" : "face")
                            : o is IEdge ? "edge" : o.GetType().Name;
                var comp = (o as IEntity)?.GetComponent() as IComponent2;
                return kind + (comp != null ? " on " + comp.Name2 : " (part space, no component)");
            }
            catch (Exception ex) { return "? (" + ex.Message + ")"; }
        }
    }

    /// <summary>Mate diagnostics at %LOCALAPPDATA%\BtrLibrary\mates.log (last ~1 MB).</summary>
    internal static class MateLog
    {
        private static readonly object Gate = new object();
        public static string PathName => System.IO.Path.Combine(
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "BtrLibrary", "mates.log");

        public static void Write(string line)
        {
            try
            {
                lock (Gate)
                {
                    System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PathName));
                    var fi = new System.IO.FileInfo(PathName);
                    if (fi.Exists && fi.Length > 1024 * 1024) System.IO.File.Delete(PathName);
                    System.IO.File.AppendAllText(PathName, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + line + "\r\n");
                }
            }
            catch { }
        }
    }
}
