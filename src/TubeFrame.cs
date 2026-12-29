using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace BtrLibrary
{
    /// <summary>One selected sketch line, in assembly space, with what the tube on it mates to.</summary>
    internal sealed class TubeLine
    {
        public ISketchSegment Seg;     // as selected (assembly context)
        public ISketchPoint Start;
        public IComponent2 Comp;       // the layout part's component, or null for a sketch in the assembly itself
        public IFeature Plane;         // the sketch's reference plane in assembly context, or null (sketch on a face)
        public double[] P0, D, N;      // start point, unit direction, sketch normal (assembly space, metres)
        public double LengthIn;
    }

    /// <summary>
    /// Two selected lines meeting: an L corner (they share an end; either can run through) or a T (Butt ends partway
    /// along Through). The through tube is untouched at a T and extended to the corner's outside at an L; the butting
    /// tube stops short so its square end just clears the through tube's side.
    /// </summary>
    internal sealed class TubeJoint
    {
        public TubeLine Through, Butt;
        public bool ThroughAtStart;    // L: which end of Through is at the corner
        public bool ButtAtStart;       // which end of Butt is at the joint
        public bool IsT;

        public void Swap()
        {
            if (IsT) return;
            var t = Through; Through = Butt; Butt = t;
            bool b = ThroughAtStart; ThroughAtStart = ButtAtStart; ButtAtStart = b;
        }
    }

    /// <summary>
    /// Box tube along layout sketch lines, in an assembly: select lines of a layout part's sketch (or of a sketch in the
    /// assembly), press A, pick size/wall/holes/which way the wide side faces on the card, Build. Each tube is its own
    /// component, made at the line's length and mated to it: Top or Right plane on the sketch plane, the other on the
    /// line, Front plane on the start point (verified on a moved, 30°-turned layout part 2026-12-16).
    /// </summary>
    internal static class TubeFrame
    {
        private const double In = 0.0254;

        public static List<TubeLine> ReadLines(ISldWorks app, IModelDoc2 doc)
        {
            var list = new List<TubeLine>();
            if (!(doc.SelectionManager is ISelectionMgr sm)) return list;
            var mu = (IMathUtility)app.GetMathUtility();
            int n = sm.GetSelectedObjectCount2(-1);
            for (int i = 1; i <= n; i++)
            {
                try
                {
                    int type = sm.GetSelectedObjectType3(i, -1);
                    if (type != (int)swSelectType_e.swSelSKETCHSEGS && type != (int)swSelectType_e.swSelEXTSKETCHSEGS) continue;
                    if (!(sm.GetSelectedObject6(i, -1) is ISketchLine line) || !(line is ISketchSegment seg)) continue;
                    var comp = sm.GetSelectedObjectsComponent4(i, -1) as IComponent2;
                    if (list.Exists(t => t.Seg == seg)) continue;
                    var tl = FromSegment(app, seg, comp);
                    if (tl != null) list.Add(tl);
                }
                catch (Exception ex) { MateLog.Write("tube line: couldn't read a selected line: " + ex.Message); }
            }
            return list;
        }

        /// <summary>
        /// A sketch line in assembly space: ends through the sketch's ModelToSketchTransform, then the layout component's
        /// transform (null comp = a sketch in the assembly itself). Null if it isn't a line or is under 1/4".
        /// </summary>
        public static TubeLine FromSegment(ISldWorks app, ISketchSegment seg, IComponent2 comp)
        {
            if (!(seg is ISketchLine line)) return null;
            var mu = (IMathUtility)app.GetMathUtility();
            var sketch = seg.GetSketch();
            var toModel = (MathTransform)sketch.ModelToSketchTransform.Inverse();
            double[] Map(double[] v, bool vec)
            {
                if (vec)
                {
                    var m = (IMathVector)((IMathVector)mu.CreateVector(v)).MultiplyTransform(toModel);
                    if (comp != null) m = (IMathVector)m.MultiplyTransform(comp.Transform2);
                    return (double[])m.ArrayData;
                }
                var q = (IMathPoint)((IMathPoint)mu.CreatePoint(v)).MultiplyTransform(toModel);
                if (comp != null) q = (IMathPoint)q.MultiplyTransform(comp.Transform2);
                return (double[])q.ArrayData;
            }
            var sp = (ISketchPoint)line.GetStartPoint2();
            var ep = (ISketchPoint)line.GetEndPoint2();
            var p0 = Map(new[] { sp.X, sp.Y, sp.Z }, false);
            var p1 = Map(new[] { ep.X, ep.Y, ep.Z }, false);
            var d = V.Sub(p1, p0);
            double len = V.Len(d);
            if (len < 0.25 * In) return null;

            IFeature plane = null;
            if (((IFeature)sketch).GetParents() is object[] parents && parents.Length > 0 && parents[0] is IFeature pf
                && pf.GetTypeName2() == "RefPlane")
                plane = comp != null ? comp.FeatureByName(pf.Name) as IFeature : pf;

            return new TubeLine
            {
                Seg = seg, Start = sp, Comp = comp, Plane = plane,
                P0 = p0, D = V.Mul(d, 1 / len), N = V.Norm(Map(new double[] { 0, 0, 1 }, true)),
                LengthIn = Math.Round(len / In, 3),
            };
        }

        public static string Run(ISldWorks app, IModelDoc2 doc, List<TubeLine> lines)
        {
            if (lines.Count == 0) return "Select the layout sketch's lines first (not in sketch edit), then press A.";
            TubeChoice pick;
            using (var card = new TubeCard(lines, FindJoints(lines)))
            {
                if (card.ShowDialog(new QuickInsert.SwOwner(app)) != DialogResult.OK) return "Tubes cancelled.";
                pick = card.Choice;
            }
            if (pick.Lines.Count == 0) return "No lines ticked.";

            // Corners: how far each tube's start/end moves in along its line (negative = extended past the line's end).
            double half = (pick.Flat ? pick.W : pick.H) * In / 2;   // in-plane half-width, the same for every tube
            var cut = Cuts(pick.Lines, pick.Joints, half);
            double LengthOf(TubeLine l) => Math.Round(l.LengthIn - (cut[l][0] + cut[l][1]) / In, 3);
            var tooShort = pick.Lines.Where(l => LengthOf(l) < 0.5).ToList();
            if (tooShort.Count > 0)
                return $"The {Hardware.Fmt(tooShort[0].LengthIn).Replace("in", "\"")} line is too short for its corners: untick a corner or the line.";

            // Make every tube file first: generating a new one opens a part window for a moment.
            var paths = new Dictionary<double, string>();
            foreach (var l in pick.Lines)
                if (!paths.ContainsKey(LengthOf(l)))
                    paths[LengthOf(l)] = Hardware.BoxTube(app, pick.W, pick.H, pick.Wall, LengthOf(l), pick.Holes);

            var mu = (IMathUtility)app.GetMathUtility();
            var comps = new List<IComponent2>();
            var compOf = new Dictionary<TubeLine, IComponent2>();
            var problems = new List<string>();
            int ok = 0;
            using (Inserter.Undo(doc, "BTR Tubes"))
            {
                foreach (var l in pick.Lines)
                {
                    try
                    {
                        double len = LengthOf(l), shift = cut[l][0];
                        var origin = V.Add(l.P0, V.Mul(l.D, shift));
                        MateLog.Write($"step: tube {len:0.###}in on the {l.LengthIn:0.###}in line, start moved {shift / In:0.###}in");
                        var c = Inserter.AddFile(app, doc, paths[len], "", 1)[0];
                        comps.Add(c);
                        compOf[l] = c;
                        // Pose first, so the mates' "closest" alignment keeps it the way it was planned.
                        // Tube axes: X across the W (wide) side, Y across H, Z along. Flat = wide faces on the sketch plane.
                        double[] x, y, z = l.D;
                        if (pick.Flat) { y = l.N; x = V.Cross(y, z); }
                        else { x = l.N; y = V.Cross(z, x); }
                        c.Transform2 = (MathTransform)mu.CreateTransform(new[] { x[0], x[1], x[2], y[0], y[1], y[2], z[0], z[1], z[2], origin[0], origin[1], origin[2], 1, 0, 0, 0 });
                        var why = Mate(doc, c, l, pick.Flat, shift, origin);
                        if (why == null) ok++; else problems.Add($"{l.LengthIn:0.###}\" line: {why}");
                    }
                    catch (Exception ex) { problems.Add($"{l.LengthIn:0.###}\" line: {ex.Message}"); }
                }
                WriteRecords(doc, pick, cut, compOf);
            }
            Inserter.Finish(doc, comps);
            string msg = $"Put in {comps.Count} tube(s), {ok} fully mated to their lines.";
            return problems.Count == 0 ? msg : msg + " " + problems[0] + (problems.Count > 1 ? $" (+{problems.Count - 1} more in mates.log)" : "");
        }

        /// <summary>The three mates; returns null when all held, else what didn't.</summary>
        private static string Mate(IModelDoc2 doc, IComponent2 tube, TubeLine l, bool flat, double shift, double[] origin)
        {
            var planes = new List<IFeature>();
            for (var f = tube.FirstFeature() as IFeature; f != null; f = f.GetNextFeature() as IFeature)
                if (f.GetTypeName2() == "RefPlane") planes.Add(f);
            if (planes.Count < 3) return "the tube part has no Front/Top/Right planes";
            IFeature front = planes[0], top = planes[1], right = planes[2];
            IFeature onSketch = flat ? top : right, onLine = flat ? right : top;

            var failed = new List<string>();
            if (l.Plane == null) failed.Add("the sketch isn't on a plane, so the tube can turn about its line");
            else if (!Coincident(doc, sd => onSketch.Select2(true, 1), sd => l.Plane.Select2(true, 1), "tube plane ~ sketch plane"))
                failed.Add("sketch-plane mate failed");
            if (!Coincident(doc, sd => onLine.Select2(true, 1), sd => l.Seg.Select4(true, sd), "tube plane ~ line"))
                failed.Add("line mate failed");
            var endWhy = MateEnd(doc, tube, front, sd => l.Start.Select4(true, sd), shift, origin);
            if (endWhy != null) failed.Add(endWhy);
            return failed.Count == 0 ? null : string.Join(", ", failed);
        }

        /// <summary>The tube's Front plane on the line's start point: coincident, or a distance mate when the end is
        /// trimmed or extended (checked after a rebuild and flipped if it lands the wrong way). Null when it held.</summary>
        internal static string MateEnd(IModelDoc2 doc, IComponent2 tube, IFeature front, Func<SelectData, bool> selPoint, double shift, double[] origin)
        {
            if (Math.Abs(shift) < 1e-6)
                return Coincident(doc, sd => front.Select2(true, 1), selPoint, "tube end ~ start point") ? null : "end mate failed";
            foreach (bool flip in new[] { false, true })
            {
                var m = Distance(doc, sd => front.Select2(true, 1), selPoint, Math.Abs(shift), flip, "tube end ~ start point (distance)");
                if (m == null) continue;
                doc.EditRebuild3();
                var t = (double[])tube.Transform2.ArrayData;
                if (V.Len(V.Sub(new[] { t[9], t[10], t[11] }, origin)) < 1e-4) return null;
                Mater.Delete(doc, m);
            }
            return "end distance mate failed";
        }

        /// <summary>The tube part's Front, Top and Right planes (its first three reference planes), or null.</summary>
        internal static IFeature[] Planes(IComponent2 tube)
        {
            var planes = new List<IFeature>();
            for (var f = tube.FirstFeature() as IFeature; f != null; f = f.GetNextFeature() as IFeature)
                if (f.GetTypeName2() == "RefPlane") planes.Add(f);
            return planes.Count < 3 ? null : planes.Take(3).ToArray();
        }

        private static object Distance(IModelDoc2 doc, Func<SelectData, bool> a, Func<SelectData, bool> b, double metres, bool flip, string what)
        {
            try
            {
                doc.ClearSelection2(true);
                var sd = ((ISelectionMgr)doc.SelectionManager).CreateSelectData();
                sd.Mark = 1;
                bool s1 = a(sd), s2 = b(sd);
                int err = 0;
                var m = ((IAssemblyDoc)doc).AddMate5((int)swMateType_e.swMateDISTANCE, (int)swMateAlign_e.swMateAlignCLOSEST, flip,
                                                     metres, metres, metres, 1, 1, 0, 0, 0, false, false, 0, out err);
                doc.ClearSelection2(true);
                if (m == null) MateLog.Write($"{what} FAILED: {(swAddMateError_e)err}; selected {s1}/{s2}");
                return m;
            }
            catch (Exception ex) { MateLog.Write($"{what} FAILED: {ex.Message}"); return null; }
        }

        // ---------------------------------------------------------------- records

        public const string RecordPrefix = "BTR Tube ";

        /// <summary>
        /// What the out-of-date check needs, as an assembly custom property per tube ("BTR Tube " + component name):
        /// <c>v1|group=..|line=24|start=0|end=-1|startEnd=free|endEnd=through:Box Tube ..-2</c>, inches. The line itself
        /// isn't stored: the tube's coincident mate to it already points at it. Ends: free, through:&lt;tube&gt; (L corner,
        /// runs past), butt:&lt;tube&gt; (stops against it), butt-t:&lt;tube&gt; (a T against its side).
        /// </summary>
        private static void WriteRecords(IModelDoc2 doc, TubeChoice pick, Dictionary<TubeLine, double[]> cut, Dictionary<TubeLine, IComponent2> compOf)
        {
            try
            {
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                string group = Guid.NewGuid().ToString("N").Substring(0, 8);
                var ends = compOf.Keys.ToDictionary(l => l, l => new[] { "free", "free" });
                foreach (var j in pick.Joints)
                {
                    if (!compOf.ContainsKey(j.Through) || !compOf.ContainsKey(j.Butt)) continue;
                    ends[j.Butt][j.ButtAtStart ? 0 : 1] = (j.IsT ? "butt-t:" : "butt:") + compOf[j.Through].Name2;
                    if (!j.IsT) ends[j.Through][j.ThroughAtStart ? 0 : 1] = "through:" + compOf[j.Butt].Name2;
                }
                var cpm = doc.Extension.CustomPropertyManager[""];
                foreach (var kv in compOf)
                {
                    var l = kv.Key;
                    string rec = string.Format(inv, "v1|group={0}|line={1:0.###}|start={2:0.####}|end={3:0.####}|startEnd={4}|endEnd={5}",
                        group, l.LengthIn, cut[l][0] / In, cut[l][1] / In, ends[l][0], ends[l][1]);
                    cpm.Add3(RecordPrefix + kv.Value.Name2, (int)swCustomInfoType_e.swCustomInfoText, rec,
                             (int)swCustomPropertyAddOption_e.swCustomPropertyReplaceValue);
                }
            }
            catch (Exception ex) { MateLog.Write("tube records: " + ex.Message); }
        }

        // ---------------------------------------------------------------- corners

        private const double JointTol = 0.01 * In;

        /// <summary>L corners (shared ends; the longer line runs through) and Ts (an end on another line's middle).</summary>
        public static List<TubeJoint> FindJoints(List<TubeLine> lines)
        {
            var joints = new List<TubeJoint>();
            double[] End(TubeLine l, bool start) => start ? l.P0 : V.Add(l.P0, V.Mul(l.D, l.LengthIn * In));
            bool Coplanar(TubeLine a, TubeLine b) =>
                Math.Abs(V.Dot(a.N, b.N)) > 0.999 && Math.Abs(V.Dot(V.Sub(b.P0, a.P0), a.N)) < JointTol
                && Math.Abs(V.Dot(a.D, b.D)) < 0.9986;   // not (nearly) parallel: within 3° there's no corner to make

            for (int i = 0; i < lines.Count; i++)
                for (int j = i + 1; j < lines.Count; j++)
                {
                    var a = lines[i]; var b = lines[j];
                    if (!Coplanar(a, b)) continue;
                    foreach (bool ea in new[] { true, false })
                        foreach (bool eb in new[] { true, false })
                            if (V.Len(V.Sub(End(a, ea), End(b, eb))) < JointTol)
                            {
                                var jt = new TubeJoint { Through = a, ThroughAtStart = ea, Butt = b, ButtAtStart = eb };
                                if (b.LengthIn > a.LengthIn + 1e-6) jt.Swap();
                                joints.Add(jt);
                            }
                }
            foreach (var a in lines)
                foreach (var b in lines)
                {
                    if (a == b || !Coplanar(a, b)) continue;
                    foreach (bool eb in new[] { true, false })
                    {
                        var e = End(b, eb);
                        double along = V.Dot(V.Sub(e, a.P0), a.D);
                        if (along < JointTol || along > a.LengthIn * In - JointTol) continue;   // at an end: that's an L
                        if (V.Len(V.Sub(e, V.Add(a.P0, V.Mul(a.D, along)))) < JointTol)
                            joints.Add(new TubeJoint { Through = a, Butt = b, ButtAtStart = eb, IsT = true });
                    }
                }
            return joints;
        }

        /// <summary>
        /// [start, end] shift of each tube along its line (m): positive = shorter, negative = extended. The butting tube
        /// stops where its square end's nearer corner just touches the through tube's side: a·(1+|cos φ|)/sin φ from
        /// the joint, a = in-plane half-width, φ = angle between the lines. At an L the through tube reaches past the
        /// corner far enough to cover the butting tube's end.
        /// </summary>
        public static Dictionary<TubeLine, double[]> Cuts(List<TubeLine> lines, List<TubeJoint> joints, double a)
        {
            var cut = lines.ToDictionary(l => l, l => new double[2]);
            foreach (var j in joints)
            {
                if (!cut.ContainsKey(j.Through) || !cut.ContainsKey(j.Butt)) continue;
                var u = j.ButtAtStart ? j.Butt.D : V.Neg(j.Butt.D);          // from the joint into the butting tube
                var nA = V.Cross(j.Through.N, j.Through.D);                  // across the through tube, in the plane
                double sin = Math.Abs(V.Dot(u, nA)), cos = V.Dot(u, j.Through.D);
                if (sin < 0.05) continue;
                double t = a * (1 + Math.Abs(cos)) / sin;
                int bi = j.ButtAtStart ? 0 : 1;
                cut[j.Butt][bi] = Math.Max(cut[j.Butt][bi], t);
                if (j.IsT) continue;
                var outward = j.ThroughAtStart ? V.Neg(j.Through.D) : j.Through.D;   // out of the through tube at the corner
                var v = V.Cross(j.Through.N, u);
                double ext = Math.Max(0, t * V.Dot(u, outward) + a * Math.Abs(V.Dot(v, outward)));
                int ti = j.ThroughAtStart ? 0 : 1;
                cut[j.Through][ti] = Math.Min(cut[j.Through][ti], -ext);
            }
            return cut;
        }

        /// <summary>Coincident by selection (planes and sketch entities aren't IEntity, so Mater's helpers can't take them).</summary>
        private static bool Coincident(IModelDoc2 doc, Func<SelectData, bool> a, Func<SelectData, bool> b, string what)
        {
            try
            {
                doc.ClearSelection2(true);
                var sd = ((ISelectionMgr)doc.SelectionManager).CreateSelectData();
                sd.Mark = 1;
                bool s1 = a(sd), s2 = b(sd);
                int err = 0;
                var m = ((IAssemblyDoc)doc).AddMate5((int)swMateType_e.swMateCOINCIDENT, (int)swMateAlign_e.swMateAlignCLOSEST, false,
                                                     0, 0, 0, 1, 1, 0, 0, 0, false, false, 0, out err);
                doc.ClearSelection2(true);
                if (m == null) MateLog.Write($"{what} FAILED: {(swAddMateError_e)err}; selected {s1}/{s2}");
                return m != null;
            }
            catch (Exception ex) { MateLog.Write($"{what} FAILED: {ex.Message}"); return false; }
        }

        // ---------------------------------------------------------------- card

        internal sealed class TubeChoice
        {
            public double W, H, Wall;
            public Hardware.TubeHoles Holes;
            public bool Flat;
            public List<TubeLine> Lines;
            public List<TubeJoint> Joints;
        }

        /// <summary>Last card settings, for the next time.</summary>
        private static int _size = 1, _wall, _holes, _orient;

        private sealed class TubeCard : Form
        {
            private static readonly (string Name, double W, double H)[] Sizes =
                { ("1x1", 1, 1), ("2x1", 2, 1), ("2x2", 2, 2), ("1.5x1.5", 1.5, 1.5) };
            private static readonly double[] Walls = { 0.0625, 0.125 };

            public TubeChoice Choice;
            private readonly ComboBox _size = Combo(), _wall = Combo(), _holes = Combo(), _orient = Combo();
            private readonly TreeView _tree = new TreeView();
            private readonly List<TubeLine> _lines;

            public TubeCard(List<TubeLine> lines, List<TubeJoint> joints)
            {
                _lines = lines;
                float s; using (var g = CreateGraphics()) s = g.DpiX / 96f;
                var p = Theme.P;
                Text = "BTR Tubes";
                FormBorderStyle = FormBorderStyle.FixedToolWindow;
                StartPosition = FormStartPosition.CenterParent;
                ShowInTaskbar = false;
                KeyPreview = true;
                Size = new Size((int)(520 * s), (int)(440 * s));
                BackColor = p.Panel; ForeColor = p.Ink; Font = BtrFonts.Ui(9.5f);

                foreach (var z in Sizes) _size.Items.Add(z.Name);
                foreach (var w in Walls) _wall.Items.Add(Hardware.Frac(w) + "\" wall");
                _size.SelectedIndex = TubeFrame._size; _wall.SelectedIndex = TubeFrame._wall;
                _size.SelectedIndexChanged += (o, e) => Refill();
                Refill();
                _holes.SelectedIndex = Math.Min(TubeFrame._holes, _holes.Items.Count - 1);
                _orient.SelectedIndex = Math.Min(TubeFrame._orient, _orient.Items.Count - 1);

                var grid = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 2, AutoSize = true, Padding = new Padding((int)(10 * s)) };
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110 * s));
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                void Row(string label, Control c)
                {
                    grid.Controls.Add(new Label { Text = label, AutoSize = true, ForeColor = p.Ink2, Margin = new Padding(0, (int)(6 * s), 0, 0) });
                    c.Dock = DockStyle.Fill; grid.Controls.Add(c);
                }
                Row("Tube", _size); Row("Wall", _wall); Row("Holes", _holes); Row("Wide side", _orient);

                var title = new Label { Text = "One tube per ticked line, made to the line's length and mated to it.", Dock = DockStyle.Top, Height = (int)(30 * s), Padding = new Padding((int)(10 * s), (int)(8 * s), 0, 0), ForeColor = p.Ink2 };
                _tree.Dock = DockStyle.Fill;
                _tree.CheckBoxes = true;
                _tree.BorderStyle = BorderStyle.None;
                _tree.BackColor = p.Panel; _tree.ForeColor = p.Ink;
                _tree.ItemHeight = (int)(24 * s);
                foreach (var l in lines)
                {
                    var n = _tree.Nodes.Add($"{Hardware.Fmt(l.LengthIn).Replace("in", "\"")} line" + (l.Comp != null ? $" in {l.Comp.Name2}" : " in this assembly's sketch")
                                            + (l.Plane == null ? " (sketch on a face: free to turn)" : ""));
                    n.Tag = l; n.Checked = true;
                }
                if (joints.Count > 0)
                {
                    var g = _tree.Nodes.Add("Corners (untick to leave a joint overlapping · double-click an L corner to swap)");
                    g.Checked = true;
                    foreach (var j in joints) { var c = g.Nodes.Add(JointText(j)); c.Tag = j; c.Checked = true; }
                    g.Expand();
                }
                _tree.AfterCheck += (o, e) =>
                {
                    if (e.Action == TreeViewAction.Unknown) return;
                    foreach (TreeNode c in e.Node.Nodes) c.Checked = e.Node.Checked;
                };
                _tree.NodeMouseDoubleClick += (o, e) =>
                {
                    if (e.Node.Tag is TubeJoint j && !j.IsT) { j.Swap(); e.Node.Text = JointText(j); }
                };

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

            private static string L(TubeLine l) => Hardware.Fmt(l.LengthIn).Replace("in", "\"");

            private static string JointText(TubeJoint j) => j.IsT
                ? $"T: the {L(j.Butt)} line stops against the side of the {L(j.Through)} tube"
                : $"Corner: the {L(j.Through)} tube runs through, the {L(j.Butt)} tube butts against it";

            private static ComboBox Combo() => new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat };

            /// <summary>Hole and orientation choices depend on the size: a square tube has one of each.</summary>
            private void Refill()
            {
                var z = Sizes[_size.SelectedIndex];
                bool square = Math.Abs(z.W - z.H) < 1e-6;
                int h = _holes.SelectedIndex, o = _orient.SelectedIndex;
                _holes.Items.Clear(); _orient.Items.Clear();
                _holes.Items.Add("Every face");
                if (!square)
                {
                    _holes.Items.Add($"{z.W:0.###}\" faces only");
                    _holes.Items.Add($"{z.H:0.###}\" faces only");
                    _orient.Items.Add($"Flat: {z.W:0.###}\" faces on the sketch plane (you see the {z.W:0.###}\" side)");
                    _orient.Items.Add($"Standing: {z.W:0.###}\" faces stand up off the sketch (you see the {z.H:0.###}\" side)");
                }
                else _orient.Items.Add("Square: either way");
                _holes.SelectedIndex = Math.Max(0, Math.Min(h, _holes.Items.Count - 1));
                _orient.SelectedIndex = Math.Max(0, Math.Min(o, _orient.Items.Count - 1));
                _holes.Enabled = !square; _orient.Enabled = !square;
            }

            private void Done()
            {
                var z = Sizes[_size.SelectedIndex];
                TubeFrame._size = _size.SelectedIndex; TubeFrame._wall = _wall.SelectedIndex;
                TubeFrame._holes = _holes.SelectedIndex; TubeFrame._orient = _orient.SelectedIndex;
                Choice = new TubeChoice
                {
                    W = z.W, H = z.H, Wall = Walls[_wall.SelectedIndex],
                    Holes = (Hardware.TubeHoles)_holes.SelectedIndex,   // All, Wide (= W), Narrow (= H): W >= H in every size
                    Flat = _orient.SelectedIndex == 0,
                    Lines = _tree.Nodes.Cast<TreeNode>().Where(n => n.Checked && n.Tag is TubeLine).Select(n => (TubeLine)n.Tag).ToList(),
                };
                Choice.Joints = _tree.Nodes.Cast<TreeNode>().SelectMany(n => n.Nodes.Cast<TreeNode>())
                                     .Where(n => n.Checked && n.Tag is TubeJoint j && Choice.Lines.Contains(j.Through) && Choice.Lines.Contains(j.Butt))
                                     .Select(n => (TubeJoint)n.Tag).ToList();
                DialogResult = DialogResult.OK;
            }
        }
    }
}
