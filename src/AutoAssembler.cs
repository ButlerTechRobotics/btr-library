using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace BtrLibrary
{
    /// <summary>
    /// FRCShaper's auto-assembler (Shift+A), for SOLIDWORKS: reads the holes in the plates of the open assembly and
    /// plans motors (on 2"/1.375" bolt circles), flanged bearings (1.125", 1", 0.875" holes), hex shafts between
    /// bearing holes that line up, and screws/nuts/spacers between #4–1/4" holes that line up. The plan card lists
    /// it all with checkboxes; Build puts it in, mated, as one Ctrl+Z.
    /// </summary>
    internal static class AutoAssembler
    {
        private const double In = 0.0254;
        private const double AxisTol = 0.0003;   // m: holes this close are "lined up"

        // Bearing hole size → library part (name must contain all keys). First match wins.
        private static readonly (double hole, string[] keys)[] Bearings =
        {
            (1.125, new[] { "1/2\" hex", "1.125\" od", "flanged" }),
            (1.125, new[] { "hex", "1.125", "bearing" }),
            (1.000, new[] { "rounded hex", "1.000", "bearing" }),
            (0.875, new[] { "1/2\" rounded hex", "0.875", "bearing" }),
            (0.875, new[] { "hex", "0.875", "bearing" }),
        };

        private abstract class Job
        {
            public string Text;
            public bool On = true;
        }
        private sealed class MotorJob : Job { public LibraryItem Item; public MotorMount Mount; public GearAxis Axis; }
        private sealed class BearingJob : Job { public LibraryItem Item; public Round Hole; public Flat Face; public IComponent2 Placed; }
        private sealed class ShaftJob : Job { public BearingJob A, B; public double LengthIn; public Flat EndFace; public GearAxis Axis; }
        /// <summary>Gears or pulleys+belt between two axes; the user picks one of the Choices.</summary>
        private sealed class PairJob : Job
        {
            public GearAxis A, B;
            public bool IsBelt;
            public List<string> Choices = new List<string>();
            public List<Func<List<IComponent2>, string>> Builders = new List<Func<List<IComponent2>, string>>();
            public int Choice;
        }
        private sealed class ScrewJob : Job { public BoltJob Bolt; }

        public static void Run(ISldWorks app, List<LibraryItem> items, Action<string, bool> status)
        {
            var doc = app.ActiveDoc as IModelDoc2;
            if (doc == null || doc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            { status("Auto-assemble works in an assembly of plates.", true); return; }

            List<Job> jobs; List<string> notes;
            var old = Cursor.Current;
            Cursor.Current = Cursors.WaitCursor;
            try { jobs = Plan(app, doc, items, out notes); }
            finally { Cursor.Current = old; }

            if (jobs.Count == 0)
            {
                status("Auto-assemble found nothing to put in" + (notes.Count > 0 ? ": " + notes[0] : ". It looks for bearing, motor and bolt holes in plates."), true);
                return;
            }

            using (var card = new PlanCard(jobs, notes))
            {
                if (card.ShowDialog(new QuickInsert.SwOwner(app)) != DialogResult.OK) { status("Auto-assemble cancelled.", false); return; }
            }

            Cursor.Current = Cursors.WaitCursor;
            try { status(Build(app, doc, jobs.Where(j => j.On).ToList()), false); }
            catch (Exception ex) { status("Auto-assemble stopped: " + ex.Message, true); }
            finally { Cursor.Current = old; }
        }

        // ---------------------------------------------------------------- planning

        private static List<Job> Plan(ISldWorks app, IModelDoc2 doc, List<LibraryItem> items, out List<string> notes)
        {
            notes = new List<string>();
            var jobs = new List<Job>();
            var assy = (IAssemblyDoc)doc;

            // Holes in every top-level part (the plates). Library/hardware parts are skipped.
            var holes = new List<Round>();
            string lib = Settings.LibraryRoot;
            var centroid = new double[3]; int nc = 0;
            var fillers = new List<Round>();   // pins, pilots, shanks and bosses of parts already in (library + generated hardware)
            foreach (var o in Geo.Arr(assy.GetComponents(true)))
            {
                if (!(o is IComponent2 c) || c.IsSuppressed()) continue;
                string path = c.GetPathName() ?? "";
                if (path.StartsWith(lib, StringComparison.OrdinalIgnoreCase) || path.IndexOf("BtrLibrary", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    try { fillers.AddRange(Geo.Collect(app, c).Rounds.Where(r => !r.Concave)); } catch { }
                    continue;
                }
                if (!(c.GetModelDoc2() is IPartDoc)) continue;
                var g = Geo.Collect(app, c);
                foreach (var r in g.Rounds.Where(r => r.Concave && r.Ends.Count > 0))
                {
                    holes.Add(r);
                    if (r.Mid != null) { centroid = V.Add(centroid, r.Mid); nc++; }
                }
            }
            if (nc > 0) centroid = V.Mul(centroid, 1.0 / nc);
            var used = new HashSet<Round>();

            // Holes that already have something in them (from an earlier Shift+A, or put in by hand) are left alone.
            int filled = 0;
            foreach (var h in holes)
                if (fillers.Any(r => Fills(r, h))) { used.Add(h); filled++; }
            if (filled > 0)
                notes.Insert(0, $"{filled} hole(s) already have a part in them, so they're left alone");

            // Face of a hole that looks out of the assembly (away from the middle of all the holes). When every hole is in
            // one plate, "away from the middle" is sideways and says nothing, so use the side the user is looking at.
            Flat Outer(Round h)
            {
                var mid = h.Mid ?? h.O;
                double along = V.Dot(V.Sub(mid, centroid), h.A);
                double thick = h.Ends.Count >= 2 ? Math.Abs(V.Dot(V.Sub(h.Ends[1].P, h.Ends[0].P), h.A)) : 0.001;
                if (Math.Abs(along) <= Math.Max(thick, 0.001) && h.Ends.Count >= 2)
                {
                    var viewer = h.Ends.OrderByDescending(e => TowardViewer(app, doc, e.N)).First();
                    if (TowardViewer(app, doc, viewer.N) > 0.05) return viewer;
                }
                var end = h.EndToward(along >= 0 ? h.A : V.Neg(h.A));
                return end ?? h.Ends[0];
            }

            // Partner: a hole in another part on the same axis.
            Round Partner(Round h, Func<Round, bool> ok) =>
                holes.Where(x => x != h && !used.Contains(x) && x.Comp != h.Comp && ok(x) && x.Parallel(h) && x.AxisDistance(h.O) < AxisTol)
                     .OrderBy(x => Math.Abs(V.Dot(V.Sub(x.O, h.O), h.A))).FirstOrDefault();

            // 1. Motors: a big hole with 2+ screw holes on a known bolt circle around it.
            foreach (var c in holes.Where(h => h.DiaIn > 0.3 && h.DiaIn < 1.8).OrderByDescending(h => h.R))
            {
                if (used.Contains(c)) continue;
                foreach (var circle in MotorKind.All.Select(k => k.CircleIn).Distinct())
                {
                    var ring = holes.Where(h => !used.Contains(h) && h.Comp == c.Comp && h != c && ScrewSize.ForHole(h.DiaIn) != null
                                                && h.Parallel(c) && Math.Abs(h.AxisDistance(c.O) - circle * In / 2) < 0.0006
                                                && Math.Abs(V.Dot(V.Sub(h.O, c.O), c.A)) < 0.02).ToList();
                    if (ring.Count < 2) continue;
                    var motor = Motors.Fitting(items, circle).FirstOrDefault();
                    if (motor == null) { notes.Add($"No library motor for the {circle:0.###}\" mount (Sync to get the motors)."); continue; }
                    var face = Outer(c);
                    jobs.Add(new MotorJob
                    {
                        Item = motor, Mount = new MotorMount { Center = c, BoltHole = ring[0], Face = face, CircleIn = circle },
                        Axis = new GearAxis { Center = c, MotorFace = face, O = c.O, A = c.A, Bore = Gears.BoreForMotor(motor), Label = motor.Name },
                        Text = $"{motor.Name} ({circle:0.###}\" mount)",
                    });
                    used.Add(c); foreach (var h in ring) used.Add(h);
                    break;
                }
            }

            // 2. Bearings, and a hex shaft between two that line up.
            var bearingJobs = new List<BearingJob>();
            foreach (var h in holes.Where(h => !used.Contains(h)))
            {
                var item = BearingFor(items, h.DiaIn);
                if (item == null) continue;
                var bj = new BearingJob { Item = item, Hole = h, Face = Outer(h), Text = $"{item.Name} in a {h.DiaIn:0.###}\" hole" };
                bearingJobs.Add(bj); jobs.Add(bj); used.Add(h);
            }
            foreach (var a in bearingJobs)
            {
                if (jobs.OfType<ShaftJob>().Any(s => s.A == a || s.B == a)) continue;
                var b = bearingJobs.Where(x => x != a && x.Hole.Comp != a.Hole.Comp && x.Hole.Parallel(a.Hole) && x.Hole.AxisDistance(a.Hole.O) < AxisTol
                                               && !jobs.OfType<ShaftJob>().Any(s => s.A == x || s.B == x))
                                   .OrderBy(x => Math.Abs(V.Dot(V.Sub(x.Hole.O, a.Hole.O), a.Hole.A))).FirstOrDefault();
                if (b == null) continue;
                // Shaft runs from the outside face of one plate to the outside face of the other.
                double span = Math.Abs(V.Dot(V.Sub(b.Face.P, a.Face.P), a.Hole.A)) / In;
                if (span < 0.25 || span > 48) continue;
                double len = Math.Round(span * 1000) / 1000;
                jobs.Add(new ShaftJob
                {
                    A = a, B = b, LengthIn = len, EndFace = a.Face,
                    Axis = new GearAxis { O = a.Hole.O, A = a.Hole.A, Bore = Bore.Hex },
                    Text = $"1/2\" hex shaft, {Hardware.Fmt(len).Replace("in", "\"")} long",
                });
            }

            // 3. Gears between motors/shafts whose distance is a 20DP centre distance the library has gears for.
            PlanPairs(app, doc, jobs, items, notes);

            // 4. Screws through clearance holes that line up across two parts.
            foreach (var h in holes.Where(h => !used.Contains(h) && ScrewSize.ForHole(h.DiaIn) != null).ToList())
            {
                if (used.Contains(h)) continue;
                var size = ScrewSize.ForHole(h.DiaIn);
                var p = Partner(h, x => ScrewSize.ForHole(x.DiaIn) == size);
                if (p == null) continue;
                var head = Outer(h);
                var bolt = Fasteners.PlanOne(h, head, new Sel { Round = p, Side = p.EndToward(V.Neg(head.N)) }, out string why);
                used.Add(h); used.Add(p);
                if (bolt == null) { if (notes.Count < 5) notes.Add("Skipped a screw: " + why + "."); continue; }
                jobs.Add(new ScrewJob { Bolt = bolt, Text = bolt.Describe() });
            }
            return jobs;
        }

        private static void PlanPairs(ISldWorks app, IModelDoc2 doc, List<Job> jobs, List<LibraryItem> items, List<string> notes)
        {
            var motors = jobs.OfType<MotorJob>().ToList();
            var shafts = jobs.OfType<ShaftJob>().ToList();
            for (int i = 0; i < shafts.Count; i++) shafts[i].Axis.Label = "shaft " + (i + 1);
            for (int i = 0; i < motors.Count; i++) if (motors.Count > 1) motors[i].Axis.Label += " " + (i + 1);

            double MotorDist(GearAxis x) => motors.Count == 0 ? 0 : motors.Min(m => V.Len(V.Sub(m.Axis.O, x.O)));
            var axes = motors.Select(m => m.Axis).Concat(shafts.Select(s => s.Axis)).ToList();
            var families = new Dictionary<Bore, List<GearItem>>();
            List<GearItem> Fam(Bore b) => families.TryGetValue(b, out var f) ? f : families[b] = Gears.Family(items, b);
            var pulleys = Belts.All(items);

            for (int i = 0; i < axes.Count; i++)
                for (int j = i + 1; j < axes.Count; j++)
                {
                    var a = axes[i]; var b = axes[j];
                    if (a.Center != null && b.Center != null) continue;           // two motors don't gear together
                    if (!Gears.Parallel(a, b)) continue;
                    double d = Gears.Distance(a, b);
                    if (d < 0.4 || d > 8) continue;
                    // Driving side first: a motor, else the shaft nearer a motor.
                    if (b.Center != null || a.Center == null && MotorDist(b) < MotorDist(a)) { var t = a; a = b; b = t; }
                    var ax = a; var bx = b;
                    var gears = Gears.Pairs(Fam(a.Bore), Fam(b.Bore), d);
                    if (gears.Count > 0)
                    {
                        var gj = new PairJob { A = a, B = b, Text = $"Gears, {a.Label} to {b.Label} ({d:0.###}\" apart)" };
                        foreach (var p in gears)
                        {
                            gj.Choices.Add($"{p.Item1.Teeth}T on {a.Label}  +  {p.Item2.Teeth}T on {b.Label}   ({(double)p.Item2.Teeth / p.Item1.Teeth:0.##}:1)");
                            gj.Builders.Add(added => Gears.Build(app, doc, p.Item1, ax, p.Item2, bx, added));
                        }
                        jobs.Add(gj);
                    }

                    var belts = Belts.Options(pulleys, a.Bore, b.Bore, d);
                    if (belts.Count > 0)
                    {
                        // Where gears also fit, gears are ticked and the belt isn't.
                        var bj = new PairJob { A = a, B = b, IsBelt = true, On = gears.Count == 0, Text = $"Belt, {a.Label} to {b.Label} ({d:0.###}\" apart)" };
                        foreach (var o in belts)
                        {
                            bj.Choices.Add(o.Text(a.Label, b.Label));
                            bj.Builders.Add(added => Belts.Build(app, doc, o, ax, bx, added));
                        }
                        jobs.Add(bj);
                    }
                }
            if (jobs.OfType<PairJob>().Any())
                notes.Add("Gears and belts: pick the one you want under each line. They go on in one plane and still slide along the shafts together; slide them into place (and turn gears to mesh).");
        }

        private static LibraryItem BearingFor(List<LibraryItem> items, double holeIn)
        {
            foreach (var (hole, keys) in Bearings)
            {
                if (Math.Abs(hole - holeIn) > 0.012) continue;
                var it = items.FirstOrDefault(i => keys.All(k => (i.Name + " " + i.Description).ToLowerInvariant().Contains(k)));
                if (it != null) return it;
            }
            return null;
        }

        /// <summary>Is this round (a bearing pilot, screw shank, motor boss...) sitting in that hole: same axis, and its
        /// length overlaps the hole's length?</summary>
        private static bool Fills(Round r, Round hole)
        {
            if (!r.Parallel(hole) || hole.AxisDistance(r.O) > 0.001 || r.R > hole.R * 1.05) return false;
            var hm = hole.Mid ?? hole.O; var rm = r.Mid ?? r.O;
            double Half(Round x, double[] m) => x.Ends.Count == 0 ? 0.5 * In : x.Ends.Max(e => Math.Abs(V.Dot(V.Sub(e.P, m), x.A)));
            double gap = Math.Abs(V.Dot(V.Sub(rm, hm), hole.A));
            return gap <= Half(hole, hm) + Half(r, rm) + 0.02 * In;
        }

        /// <summary>How much a direction (assembly space) points out of the screen toward the user: +1 straight at them.</summary>
        private static double TowardViewer(ISldWorks app, IModelDoc2 doc, double[] n)
        {
            try
            {
                if (!(doc.ActiveView is IModelView view) || !(view.Orientation3 is MathTransform xf)) return 0;
                var mu = (IMathUtility)app.GetMathUtility();
                var v = (IMathVector)mu.CreateVector(new[] { n[0], n[1], n[2] });
                var d = (double[])((IMathVector)v.MultiplyTransform(xf)).ArrayData;
                return d[2] / Math.Max(1e-9, Math.Sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]));
            }
            catch { return 0; }
        }

        // ---------------------------------------------------------------- building

        private static string Build(ISldWorks app, IModelDoc2 doc, List<Job> jobs)
        {
            var added = new List<IComponent2>();
            var problems = new List<string>();
            int done = 0;
            using (Inserter.Undo(doc, "BTR Auto-assemble"))
            {
                foreach (var j in jobs.OfType<MotorJob>())
                    Try(() =>
                    {
                        var c = Inserter.AddComponents(app, doc, j.Item, "", 1)[0]; added.Add(c);
                        j.Axis.Placed = true;
                        return Motors.Mate(app, doc, c, j.Mount);
                    });

                foreach (var j in jobs.OfType<BearingJob>())
                    Try(() =>
                    {
                        var c = Inserter.AddComponents(app, doc, j.Item, "", 1)[0]; added.Add(c); j.Placed = c;
                        return Mater.IntoHole(doc, Geo.Collect(app, c), j.Hole, j.Face);
                    });

                foreach (var j in jobs.OfType<ShaftJob>())
                    Try(() =>
                    {
                        var c = Inserter.AddFile(app, doc, Hardware.HexShaft(app, 0.5, j.LengthIn), "", 1)[0]; added.Add(c);
                        var g = Geo.Collect(app, c);
                        j.Axis.ShaftHex = g.Hexes.FirstOrDefault(h => !h.Bore);
                        j.Axis.Placed = true;
                        var bore = g.Rounds.Where(r => r.Concave).OrderBy(r => r.R).FirstOrDefault();
                        if (bore == null || !Mater.Concentric(doc, j.A.Hole.Ctx, bore.Ctx)) return "shaft: concentric mate failed";
                        var end = bore.Ends.FirstOrDefault();
                        if (end != null) Mater.Coincident(doc, j.EndFace.Ctx, end.Ctx, swMateAlign_e.swMateAlignALIGNED);
                        // Turn the bearings' hex bores to match the shaft.
                        var flat = g.Hexes.FirstOrDefault()?.F1;
                        foreach (var b in new[] { j.A, j.B })
                        {
                            if (flat == null || b.Placed == null) continue;
                            var hex = Geo.Collect(app, b.Placed).Hexes.FirstOrDefault(h => h.Bore);
                            if (hex != null) Mater.Parallel(doc, flat.Ctx, hex.F1.Ctx);
                        }
                        return null;
                    });

                foreach (var j in jobs.OfType<PairJob>())
                    Try(() =>
                    {
                        if (!j.A.Placed || !j.B.Placed) return $"{(j.IsBelt ? "belt" : "gears")} {j.A.Label}–{j.B.Label}: its shaft or motor wasn't built";
                        return j.Builders[Math.Max(0, Math.Min(j.Choice, j.Builders.Count - 1))](added);
                    });

                var bolts = jobs.OfType<ScrewJob>().Select(s => s.Bolt).ToList();
                if (bolts.Count > 0) done += Fasteners.Build(app, doc, bolts, added, problems);
            }
            Inserter.Finish(doc, added);

            void Try(Func<string> step)
            {
                try { var p = step(); if (p == null) done++; else problems.Add(p); }
                catch (Exception ex) { problems.Add(ex.Message); }
            }

            MateLog.Write($"auto-assemble: {done}/{jobs.Count} done, {added.Count} part(s) added" +
                          (problems.Count == 0 ? "" : "; problems: " + string.Join(" | ", problems)));
            return problems.Count == 0
                ? $"Auto-assembled {done} item(s), all mated. Ctrl+Z undoes it."
                : $"Auto-assembled {done}/{jobs.Count}; {problems.Count} need a look ({problems[0]}). Details: ⋯ › Show mate log.";
        }

        // ---------------------------------------------------------------- plan card

        private sealed class PlanCard : Form
        {
            private readonly TreeView _tree = new TreeView();

            public PlanCard(List<Job> jobs, List<string> notes)
            {
                float s; using (var g = CreateGraphics()) s = g.DpiX / 96f;
                var p = Theme.P;
                Text = "BTR Auto-assemble";
                FormBorderStyle = FormBorderStyle.FixedToolWindow;
                StartPosition = FormStartPosition.CenterParent;
                ShowInTaskbar = false;
                KeyPreview = true;
                Size = new Size((int)(420 * s), (int)(480 * s));
                BackColor = p.Panel; ForeColor = p.Ink; Font = BtrFonts.Ui(9.5f);

                var title = new Label { Text = "Check the plan, then Build (Enter). Untick anything you don't want.", Dock = DockStyle.Top, Height = (int)(34 * s), Padding = new Padding((int)(10 * s), (int)(10 * s), 0, 0), ForeColor = p.Ink2 };
                _tree.Dock = DockStyle.Fill;
                _tree.CheckBoxes = true;
                _tree.BorderStyle = BorderStyle.None;
                _tree.BackColor = p.Panel; _tree.ForeColor = p.Ink;
                _tree.ItemHeight = (int)(24 * s);

                void Group(string name, IEnumerable<Job> list)
                {
                    var l = list.ToList();
                    if (l.Count == 0) return;
                    var n = _tree.Nodes.Add($"{name}   {l.Count}");
                    n.Checked = true;
                    foreach (var j in l) { var c = n.Nodes.Add(j.Text); c.Tag = j; c.Checked = true; }
                }
                Group("Motors", jobs.OfType<MotorJob>());
                Group("Bearings", jobs.OfType<BearingJob>());
                Group("Shafts", jobs.OfType<ShaftJob>());
                void Pairs(string name, List<PairJob> list)
                {
                    if (list.Count == 0) return;
                    var gn = _tree.Nodes.Add($"{name}   {list.Count}");
                    gn.Checked = list.Any(j => j.On);
                    foreach (var j in list)
                    {
                        var jn = gn.Nodes.Add(j.Text); jn.Tag = j; jn.Checked = j.On;
                        for (int i = 0; i < j.Choices.Count; i++)
                        {
                            var on = jn.Nodes.Add(j.Choices[i]);
                            on.Tag = i; on.Checked = i == j.Choice;
                        }
                    }
                }
                Pairs("Gears", jobs.OfType<PairJob>().Where(j => !j.IsBelt).ToList());
                Pairs("Pulleys and belts", jobs.OfType<PairJob>().Where(j => j.IsBelt).ToList());
                Group("Screws, nuts and spacers", jobs.OfType<ScrewJob>());
                if (notes.Count > 0)
                {
                    var n = _tree.Nodes.Add("Notes");
                    foreach (var t in notes.Distinct()) n.Nodes.Add(t);
                }
                _tree.AfterCheck += (o, e) =>
                {
                    if (e.Action == TreeViewAction.Unknown) return;
                    if (e.Node.Tag is int)
                    {
                        // Gear options work like radio buttons: one pair per line.
                        foreach (TreeNode sib in e.Node.Parent.Nodes) if (sib != e.Node) sib.Checked = false;
                        if (e.Node.Checked) e.Node.Parent.Checked = true;
                        return;
                    }
                    foreach (TreeNode c in e.Node.Nodes) if (!(c.Tag is int)) c.Checked = e.Node.Checked;
                };

                var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = (int)(46 * s), Padding = new Padding((int)(8 * s)) };
                var build = new BtrButton("Build", BtnKind.Primary) { UiScale = s };
                var cancel = new BtrButton("Cancel") { UiScale = s };
                build.FitToText(); cancel.FitToText();
                build.Click += (o, e) => { Apply(); DialogResult = DialogResult.OK; };
                cancel.Click += (o, e) => DialogResult = DialogResult.Cancel;
                bar.Controls.Add(build); bar.Controls.Add(cancel);

                Controls.Add(_tree);
                Controls.Add(title);
                Controls.Add(bar);
                KeyDown += (o, e) =>
                {
                    if (e.KeyCode == Keys.Enter) { Apply(); DialogResult = DialogResult.OK; }
                    else if (e.KeyCode == Keys.Escape) DialogResult = DialogResult.Cancel;
                };
                Shown += (o, e) => _tree.ExpandAll();
            }

            private void Apply()
            {
                foreach (TreeNode g in _tree.Nodes)
                    foreach (TreeNode c in g.Nodes)
                    {
                        if (!(c.Tag is Job j)) continue;
                        j.On = c.Checked;
                        if (j is PairJob gj)
                        {
                            gj.Choice = -1;
                            foreach (TreeNode o in c.Nodes) if (o.Checked && o.Tag is int k) gj.Choice = k;
                            if (gj.Choice < 0) gj.On = false;
                        }
                    }
            }
        }
    }
}
