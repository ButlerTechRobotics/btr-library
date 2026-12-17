using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace BtrLibrary
{
    /// <summary>One plate to make: an outer outline plus the closed loops directly inside it (holes), in sketch XY.</summary>
    internal sealed class PlateDraft
    {
        public List<Hardware.PlateSeg> Segs = new List<Hardware.PlateSeg>();
        public int Holes;
        public double WIn, HIn;          // outline box size
        public string SketchName;
        public IComponent2 Comp;         // the component the sketch is in, or null for a sketch in the assembly
        public double[] O, X, Y, Z;      // sketch origin and axes in assembly space
        public bool OnFace;              // the sketch is on a part face (so "in front" = out of that face)
        public bool CornerAtOrigin;      // a corner of the outline sits on the part origin (else a circle's centre)
    }

    /// <summary>
    /// Plate from sketch: SOLIDWORKS can't extrude a sketch that lives in an assembly, so this makes a real part from
    /// it. Select a line of a closed outline (in an assembly sketch, or a component's sketch), press A, pick thickness
    /// and side. Each closed outline becomes a plate; closed loops inside it are holes. The part is saved next to the
    /// assembly in Plates\, placed exactly on the sketch, and locked to the sketch's component (fixed for an assembly
    /// sketch), so it has no in-context references to break.
    /// </summary>
    internal static class PlateSketch
    {
        private const double In = 0.0254, Tol = 1e-6;

        public static List<PlateDraft> Read(ISldWorks app, IModelDoc2 doc, List<string> notes)
        {
            var drafts = new List<PlateDraft>();
            if (!(doc.SelectionManager is ISelectionMgr sm)) return drafts;
            // sketch key → (sketch, comp, selected segment keys or null for "whole sketch")
            var picks = new Dictionary<string, Tuple<ISketch, IComponent2, HashSet<string>>>();
            int n = sm.GetSelectedObjectCount2(-1);
            for (int i = 1; i <= n; i++)
            {
                try
                {
                    int type = sm.GetSelectedObjectType3(i, -1);
                    var obj = sm.GetSelectedObject6(i, -1);
                    var comp = sm.GetSelectedObjectsComponent4(i, -1) as IComponent2;
                    ISketch sketch = null; string segKey = null;
                    if ((type == (int)swSelectType_e.swSelSKETCHSEGS || type == (int)swSelectType_e.swSelEXTSKETCHSEGS) && obj is ISketchSegment seg)
                    {
                        sketch = seg.GetSketch();
                        segKey = Key(ToSeg(seg));
                    }
                    else if (type == (int)swSelectType_e.swSelSKETCHES && obj is IFeature f)
                        sketch = f.GetSpecificFeature2() as ISketch;
                    if (sketch == null) continue;
                    // A plate's own sketch lies exactly on the assembly sketch it came from, so a click can pick it.
                    // Making a plate from it would lock the new plate to the old one (2026-12-16).
                    if (comp != null && IsBtrPlate(comp))
                    {
                        notes.Add($"{comp.Name2} is a plate already: its own sketch was skipped. Hide or delete it, then select the assembly sketch's line.");
                        continue;
                    }
                    string k = (comp?.Name2 ?? "") + "/" + ((IFeature)sketch).Name;
                    if (!picks.TryGetValue(k, out var p)) picks[k] = p = Tuple.Create(sketch, comp, new HashSet<string>());
                    if (segKey == null) p.Item3.Add("*"); else p.Item3.Add(segKey);
                }
                catch (Exception ex) { MateLog.Write("plate: couldn't read a selection: " + ex.Message); }
            }

            var mu = (IMathUtility)app.GetMathUtility();
            foreach (var p in picks.Values)
            {
                try { drafts.AddRange(FromSketch(mu, p.Item1, p.Item2, p.Item3, notes)); }
                catch (Exception ex) { notes.Add($"{((IFeature)p.Item1).Name}: {ex.Message}"); }
            }
            return drafts;
        }

        private static bool IsBtrPlate(IComponent2 comp)
        {
            try
            {
                if (!(comp.GetModelDoc2() is IModelDoc2 md)) return false;
                md.Extension.CustomPropertyManager[""].Get5("BTR Plate", false, out string v, out _, out _);
                return !string.IsNullOrEmpty(v);
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------- sketch → loops → plates

        private sealed class Loop
        {
            public List<Hardware.PlateSeg> Segs = new List<Hardware.PlateSeg>();
            public List<double[]> Poly = new List<double[]>();
            public double Area;
            public Loop Parent;
            public int Depth;
        }

        private static IEnumerable<PlateDraft> FromSketch(IMathUtility mu, ISketch sketch, IComponent2 comp, HashSet<string> picked, List<string> notes)
        {
            string name = ((IFeature)sketch).Name;
            var segs = new List<Hardware.PlateSeg>();
            int odd = 0;
            foreach (object o in (object[])sketch.GetSketchSegments() ?? new object[0])
            {
                var s = (ISketchSegment)o;
                if (s.ConstructionGeometry) continue;
                var g = ToSeg(s);
                if (g == null) { odd++; continue; }
                segs.Add(g);
            }
            if (odd > 0) notes.Add($"{name}: {odd} spline/ellipse piece(s) skipped: only lines, arcs and circles become plates.");

            var loops = Chain(segs, out int open);
            if (open > 0) notes.Add($"{name}: {open} line(s) aren't part of a closed outline (gaps or T-junctions) and were left out.");
            if (loops.Count == 0) yield break;

            // Nesting: a loop's parent is the smallest loop containing it.
            foreach (var l in loops)
            {
                var pt = l.Poly[0];
                l.Parent = loops.Where(o => o != l && o.Area > l.Area && Inside(pt, o.Poly)).OrderBy(o => o.Area).FirstOrDefault();
            }
            foreach (var l in loops) { int d = 0; for (var q = l.Parent; q != null; q = q.Parent) d++; l.Depth = d; }

            // Where the sketch is, in assembly space.
            var toModel = (MathTransform)sketch.ModelToSketchTransform.Inverse();
            double[] Map(double[] v, bool vec)
            {
                if (vec)
                {
                    var m = (IMathVector)((IMathVector)mu.CreateVector(v)).MultiplyTransform(toModel);
                    if (comp != null) m = (IMathVector)m.MultiplyTransform(comp.Transform2);
                    return V.Norm((double[])m.ArrayData);
                }
                var q = (IMathPoint)((IMathPoint)mu.CreatePoint(v)).MultiplyTransform(toModel);
                if (comp != null) q = (IMathPoint)q.MultiplyTransform(comp.Transform2);
                return (double[])q.ArrayData;
            }
            bool onFace = !(((IFeature)sketch).GetParents() is object[] parents && parents.Length > 0
                            && parents[0] is IFeature pf && pf.GetTypeName2() == "RefPlane");

            bool all = picked.Contains("*");
            foreach (var outer in loops.Where(l => l.Depth % 2 == 0))
            {
                var holes = loops.Where(l => l.Parent == outer).ToList();
                if (!all && !outer.Segs.Concat(holes.SelectMany(h => h.Segs)).Any(g => picked.Contains(Key(g)))) continue;
                // The part's origin goes on the outline's lowest-left corner (a circle's centre for a round plate), so
                // Fully Define dimensions everything from a real corner of the plate.
                var corners = outer.Segs.Where(g => !g.Circle).SelectMany(g => new[] { new[] { g.X1, g.Y1 }, new[] { g.X2, g.Y2 } }).ToList();
                var anchor = corners.Count > 0 ? corners.OrderBy(q => Math.Round(q[1] / Tol)).ThenBy(q => q[0]).First()
                                               : new[] { outer.Segs[0].Cx, outer.Segs[0].Cy };
                var d = new PlateDraft
                {
                    SketchName = name, Comp = comp, Holes = holes.Count, OnFace = onFace, CornerAtOrigin = corners.Count > 0,
                    O = Map(new double[] { anchor[0], anchor[1], 0 }, false), X = Map(new double[] { 1, 0, 0 }, true),
                    Y = Map(new double[] { 0, 1, 0 }, true), Z = Map(new double[] { 0, 0, 1 }, true),
                    WIn = (outer.Poly.Max(q => q[0]) - outer.Poly.Min(q => q[0])) / In,
                    HIn = (outer.Poly.Max(q => q[1]) - outer.Poly.Min(q => q[1])) / In,
                };
                foreach (var g in outer.Segs.Concat(holes.SelectMany(h => h.Segs)))
                    d.Segs.Add(new Hardware.PlateSeg
                    {
                        Arc = g.Arc, Circle = g.Circle, Dir = g.Dir, R = g.R,
                        X1 = g.X1 - anchor[0], Y1 = g.Y1 - anchor[1], X2 = g.X2 - anchor[0], Y2 = g.Y2 - anchor[1],
                        Cx = g.Cx - anchor[0], Cy = g.Cy - anchor[1],
                    });
                yield return d;
            }
        }

        /// <summary>A sketch segment as a plate segment (sketch XY, metres), or null for splines/ellipses/points.</summary>
        private static Hardware.PlateSeg ToSeg(ISketchSegment s)
        {
            if (s is ISketchLine ln)
            {
                var a = (ISketchPoint)ln.GetStartPoint2(); var b = (ISketchPoint)ln.GetEndPoint2();
                return new Hardware.PlateSeg { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y };
            }
            if (s is ISketchArc arc)
            {
                var c = (ISketchPoint)arc.GetCenterPoint2(); var a = (ISketchPoint)arc.GetStartPoint2(); var b = (ISketchPoint)arc.GetEndPoint2();
                double r = Math.Sqrt((a.X - c.X) * (a.X - c.X) + (a.Y - c.Y) * (a.Y - c.Y));
                bool circle = arc.IsCircle() == 1 || (Math.Abs(a.X - b.X) < Tol && Math.Abs(a.Y - b.Y) < Tol);
                return new Hardware.PlateSeg { Arc = !circle, Circle = circle, Cx = c.X, Cy = c.Y, R = r, X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, Dir = arc.GetRotationDir() >= 0 ? 1 : -1 };
            }
            return null;
        }

        private static string Key(Hardware.PlateSeg g) => g == null ? "" :
            g.Circle ? $"c{Math.Round(g.Cx / Tol)},{Math.Round(g.Cy / Tol)},{Math.Round(g.R / Tol)}"
                     : string.Join("|", new[] { $"{Math.Round(g.X1 / Tol)},{Math.Round(g.Y1 / Tol)}", $"{Math.Round(g.X2 / Tol)},{Math.Round(g.Y2 / Tol)}" }.OrderBy(z => z));

        /// <summary>Closed loops from the segments: circles alone, lines/arcs chained end to end where exactly two meet.</summary>
        private static List<Loop> Chain(List<Hardware.PlateSeg> segs, out int open)
        {
            var loops = new List<Loop>();
            string P(double x, double y) => $"{Math.Round(x / 1e-5)},{Math.Round(y / 1e-5)}";   // 0.01 mm
            foreach (var c in segs.Where(g => g.Circle))
            {
                var l = new Loop(); l.Segs.Add(c); Sample(c, l.Poly, false); loops.Add(l);
            }
            var rest = segs.Where(g => !g.Circle).ToList();
            var at = new Dictionary<string, List<Hardware.PlateSeg>>();
            foreach (var g in rest)
                foreach (var k in new[] { P(g.X1, g.Y1), P(g.X2, g.Y2) })
                {
                    if (!at.TryGetValue(k, out var list)) at[k] = list = new List<Hardware.PlateSeg>();
                    list.Add(g);
                }
            var used = new HashSet<Hardware.PlateSeg>();
            open = 0;
            foreach (var start in rest)
            {
                if (used.Contains(start)) continue;
                var loop = new Loop();
                var g = start; string from = P(start.X1, start.Y1);
                bool closed = false;
                while (g != null && !used.Contains(g))
                {
                    used.Add(g);
                    bool fwd = P(g.X1, g.Y1) == from;
                    loop.Segs.Add(g);
                    Sample(g, loop.Poly, !fwd);
                    string to = fwd ? P(g.X2, g.Y2) : P(g.X1, g.Y1);
                    if (to == P(start.X1, start.Y1) && loop.Segs.Count > 1 || (g.Arc && to == from && loop.Segs.Count == 1)) { closed = true; break; }
                    var next = at.TryGetValue(to, out var cands) && cands.Count == 2 ? cands.FirstOrDefault(c => c != g) : null;
                    from = to; g = next;
                }
                if (closed && loop.Poly.Count >= 3) loops.Add(loop);
                else open += loop.Segs.Count;
            }
            foreach (var l in loops) l.Area = Math.Abs(Area(l.Poly));
            loops.RemoveAll(l => l.Area < 1e-10);
            return loops;
        }

        private static void Sample(Hardware.PlateSeg g, List<double[]> poly, bool reverse)
        {
            var pts = new List<double[]>();
            if (g.Circle)
                for (int i = 0; i < 24; i++) { double a = i * Math.PI / 12; pts.Add(new[] { g.Cx + g.R * Math.Cos(a), g.Cy + g.R * Math.Sin(a) }); }
            else if (g.Arc)
            {
                double a0 = Math.Atan2(g.Y1 - g.Cy, g.X1 - g.Cx), a1 = Math.Atan2(g.Y2 - g.Cy, g.X2 - g.Cx);
                double sweep = a1 - a0;
                if (g.Dir > 0) { while (sweep <= 0) sweep += 2 * Math.PI; } else { while (sweep >= 0) sweep -= 2 * Math.PI; }
                for (int i = 0; i < 12; i++) { double a = a0 + sweep * i / 12; pts.Add(new[] { g.Cx + g.R * Math.Cos(a), g.Cy + g.R * Math.Sin(a) }); }
                pts.Add(new[] { g.X2, g.Y2 });
                if (reverse) { pts.Reverse(); }
                pts.RemoveAt(pts.Count - 1);
            }
            else pts.Add(reverse ? new[] { g.X2, g.Y2 } : new[] { g.X1, g.Y1 });
            poly.AddRange(pts);
        }

        private static double Area(List<double[]> p)
        {
            double a = 0;
            for (int i = 0; i < p.Count; i++) { var q = p[i]; var r = p[(i + 1) % p.Count]; a += q[0] * r[1] - r[0] * q[1]; }
            return a / 2;
        }

        private static bool Inside(double[] pt, List<double[]> poly)
        {
            bool c = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
                if ((poly[i][1] > pt[1]) != (poly[j][1] > pt[1]) &&
                    pt[0] < (poly[j][0] - poly[i][0]) * (pt[1] - poly[i][1]) / (poly[j][1] - poly[i][1]) + poly[i][0]) c = !c;
            return c;
        }

        // ---------------------------------------------------------------- build

        public static string Run(ISldWorks app, IModelDoc2 doc, List<PlateDraft> drafts, List<string> notes)
        {
            if (drafts.Count == 0)
                return notes.Count > 0 ? "No closed outline to make a plate from. " + notes[0] : "Select a line of a closed sketch outline first, then press A.";
            string asmPath = doc.GetPathName();
            if (string.IsNullOrEmpty(asmPath)) return "Save the assembly first: plates are saved next to it, in a Plates folder.";

            PlateCard.Result pick;
            using (var card = new PlateCard(drafts, notes))
            {
                if (card.ShowDialog(new QuickInsert.SwOwner(app)) != DialogResult.OK) return "Plates cancelled.";
                pick = card.Picked;
            }
            if (pick.Drafts.Count == 0) return "No plates ticked.";

            // Make the parts first: each opens a part window for a moment.
            string dir = Path.Combine(Path.GetDirectoryName(asmPath), "Plates");
            string asmName = Path.GetFileNameWithoutExtension(asmPath);
            var made = new List<Tuple<PlateDraft, string>>();
            var problems = new List<string>();
            foreach (var d in pick.Drafts)
            {
                try
                {
                    var side = pick.Side;
                    string path = Unique(Path.Combine(dir, $"{asmName} - {Clean(d.SketchName)} plate.SLDPRT"));
                    MateLog.Write("step: plate " + Path.GetFileName(path));
                    Hardware.Plate(app, path, d.Segs, pick.ThickIn, side, d.SketchName, d.CornerAtOrigin);
                    made.Add(Tuple.Create(d, path));
                }
                catch (Exception ex) { problems.Add(ex.Message); }
            }

            var mu = (IMathUtility)app.GetMathUtility();
            var comps = new List<IComponent2>();
            int held = 0;
            using (Inserter.Undo(doc, "BTR Plates"))
            {
                foreach (var m in made)
                {
                    try
                    {
                        var d = m.Item1;
                        var c = Inserter.AddFile(app, doc, m.Item2, "", 1)[0];
                        comps.Add(c);
                        c.Transform2 = (MathTransform)mu.CreateTransform(new[] { d.X[0], d.X[1], d.X[2], d.Y[0], d.Y[1], d.Y[2], d.Z[0], d.Z[1], d.Z[2], d.O[0], d.O[1], d.O[2], 1, 0, 0, 0 });
                        if (Hold(doc, c, d.Comp)) held++;
                        else problems.Add(Path.GetFileNameWithoutExtension(m.Item2) + " is placed but not held: mate or fix it");
                    }
                    catch (Exception ex) { problems.Add(ex.Message); }
                }
            }
            Inserter.Finish(doc, comps);
            string msg = $"Made {comps.Count} plate(s) in {dir}" + (held == comps.Count ? "." : $", {held} held in place.");
            return problems.Count == 0 ? msg : msg + " " + problems[0] + (problems.Count > 1 ? $" (+{problems.Count - 1} more)" : "");
        }

        /// <summary>Keeps the plate where it was put: a lock mate to the sketch's component, or fixed for an assembly sketch.</summary>
        private static bool Hold(IModelDoc2 doc, IComponent2 plate, IComponent2 owner)
        {
            var asm = (IAssemblyDoc)doc;
            try
            {
                if (owner != null)
                {
                    doc.ClearSelection2(true);
                    var sd = ((ISelectionMgr)doc.SelectionManager).CreateSelectData();
                    sd.Mark = 1;
                    bool s1 = plate.Select4(true, sd, false), s2 = owner.Select4(true, sd, false);
                    int err = 0;
                    var mate = asm.AddMate5((int)swMateType_e.swMateLOCK, (int)swMateAlign_e.swMateAlignCLOSEST, false,
                                            0, 0, 0, 1, 1, 0, 0, 0, false, false, 0, out err);
                    doc.ClearSelection2(true);
                    if (mate != null) return true;
                    MateLog.Write($"plate lock mate FAILED: {(swAddMateError_e)err}; selected {s1}/{s2}; fixing it instead");
                }
                doc.ClearSelection2(true);
                plate.Select4(false, null, false);
                asm.FixComponent();
                doc.ClearSelection2(true);
                return plate.IsFixed();
            }
            catch (Exception ex) { MateLog.Write("plate hold: " + ex.Message); return false; }
        }

        private static string Clean(string s) => string.Concat(s.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '-' : ch));

        private static string Unique(string path)
        {
            if (!File.Exists(path)) return path;
            string dir = Path.GetDirectoryName(path), stem = Path.GetFileNameWithoutExtension(path);
            for (int i = 2; ; i++)
            {
                string p = Path.Combine(dir, $"{stem} {i}.SLDPRT");
                if (!File.Exists(p)) return p;
            }
        }

        // ---------------------------------------------------------------- card

        private static int _thick = 2, _side;

        private sealed class PlateCard : Form
        {
            internal sealed class Result { public double ThickIn; public Hardware.PlateSide Side; public List<PlateDraft> Drafts; }

            private static readonly double[] Thicks = { 0.0625, 0.09, 0.125, 0.1875, 0.25 };
            public Result Picked;
            private readonly ComboBox _thick = Combo(), _side = Combo();
            private readonly TreeView _tree = new TreeView();

            public PlateCard(List<PlateDraft> drafts, List<string> notes)
            {
                float s; using (var g = CreateGraphics()) s = g.DpiX / 96f;
                var p = Theme.P;
                Text = "BTR Plates";
                FormBorderStyle = FormBorderStyle.FixedToolWindow;
                StartPosition = FormStartPosition.CenterParent;
                ShowInTaskbar = false;
                KeyPreview = true;
                Size = new Size((int)(500 * s), (int)(400 * s));
                BackColor = p.Panel; ForeColor = p.Ink; Font = BtrFonts.Ui(9.5f);

                foreach (var t in Thicks) _thick.Items.Add(t == 0.09 ? "0.090\"" : Hardware.Frac(t) + "\"");
                _thick.SelectedIndex = PlateSketch._thick;
                bool face = drafts.All(d => d.OnFace);
                _side.Items.Add(face ? "Out from the face the sketch is on" : "In front of the sketch (its +Z side)");
                _side.Items.Add(face ? "Into the face (behind the sketch)" : "Behind the sketch");
                _side.Items.Add("Centred on the sketch");
                _side.SelectedIndex = PlateSketch._side;

                var grid = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 2, AutoSize = true, Padding = new Padding((int)(10 * s)) };
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100 * s));
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                void Row(string label, Control c)
                {
                    grid.Controls.Add(new Label { Text = label, AutoSize = true, ForeColor = p.Ink2, Margin = new Padding(0, (int)(6 * s), 0, 0) });
                    c.Dock = DockStyle.Fill; grid.Controls.Add(c);
                }
                Row("Thickness", _thick); Row("Side", _side);

                var title = new Label { Text = "Each closed outline becomes a 6061 plate; closed loops inside it are holes.", Dock = DockStyle.Top, Height = (int)(30 * s), Padding = new Padding((int)(10 * s), (int)(8 * s), 0, 0), ForeColor = p.Ink2 };
                _tree.Dock = DockStyle.Fill;
                _tree.CheckBoxes = true;
                _tree.BorderStyle = BorderStyle.None;
                _tree.BackColor = p.Panel; _tree.ForeColor = p.Ink;
                _tree.ItemHeight = (int)(24 * s);
                foreach (var d in drafts)
                {
                    var n = _tree.Nodes.Add($"{d.WIn:0.##}\" x {d.HIn:0.##}\" plate from {d.SketchName}" + (d.Comp != null ? $" in {d.Comp.Name2}" : "")
                                            + (d.Holes > 0 ? $" · {d.Holes} hole(s)" : ""));
                    n.Tag = d; n.Checked = true;
                }
                if (notes.Count > 0)
                {
                    var n = _tree.Nodes.Add("Notes");
                    foreach (var t in notes.Distinct()) n.Nodes.Add(t);
                    n.Expand();
                }

                var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = (int)(46 * s), Padding = new Padding((int)(8 * s)) };
                var build = new BtrButton("Build", BtnKind.Primary) { UiScale = s };
                var cancel = new BtrButton("Cancel") { UiScale = s };
                build.FitToText(); cancel.FitToText();
                build.Click += (o, e) => Done();
                cancel.Click += (o, e) => DialogResult = DialogResult.Cancel;
                bar.Controls.Add(build); bar.Controls.Add(cancel);

                Controls.Add(_tree);
                Controls.Add(title);
                Controls.Add(grid);
                Controls.Add(bar);
                KeyDown += (o, e) =>
                {
                    if (e.KeyCode == Keys.Enter) Done();
                    else if (e.KeyCode == Keys.Escape) DialogResult = DialogResult.Cancel;
                };
            }

            private static ComboBox Combo() => new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat };

            private void Done()
            {
                PlateSketch._thick = _thick.SelectedIndex; PlateSketch._side = _side.SelectedIndex;
                Picked = new Result
                {
                    ThickIn = Thicks[_thick.SelectedIndex],
                    Side = (Hardware.PlateSide)_side.SelectedIndex,
                    Drafts = _tree.Nodes.Cast<TreeNode>().Where(n => n.Checked && n.Tag is PlateDraft).Select(n => (PlateDraft)n.Tag).ToList(),
                };
                DialogResult = DialogResult.OK;
            }
        }
    }
}
