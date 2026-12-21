using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;

namespace BtrLibrary
{
    /// <summary>
    /// Bolt a whole hole pattern from one pick. Select a flat face of a plate (or one hole) and press A: every clearance
    /// hole in that face is followed along its axis through the parts behind it. Each hole ends in one of:
    /// - a matching clearance hole further on (another plate, or both walls of a box tube): screw + locknut on the last one;
    /// - a hole at the tap drill size (Hole Wizard tapped hole, hex shaft end): screw only, sized for thread engagement;
    /// - nothing lined up: skipped, with a note.
    /// A gap between the head plate and the next part gets a spacer; the inside of a tube doesn't.
    /// </summary>
    internal static class Bolting
    {
        private const double In = 0.0254;
        private const double AxisTol = 0.0003;   // m, same as the auto-assembler

        /// <summary>Holes in every part of the assembly that isn't library or generated hardware, minus the ones that
        /// already have something in them.</summary>
        public static List<Round> Holes(ISldWorks app, IModelDoc2 doc, out int filled)
        {
            var holes = new List<Round>();
            var fillers = new List<Round>();
            string lib = Settings.LibraryRoot;
            foreach (var o in Geo.Arr(((IAssemblyDoc)doc).GetComponents(false)))
            {
                if (!(o is IComponent2 c) || c.IsSuppressed()) continue;
                if (!(c.GetModelDoc2() is IPartDoc)) continue;
                string path = c.GetPathName() ?? "";
                bool hardware = (lib.Length > 0 && path.StartsWith(lib, StringComparison.OrdinalIgnoreCase))
                                || path.IndexOf("BtrLibrary", StringComparison.OrdinalIgnoreCase) >= 0;
                CompGeo g;
                try { g = Geo.Collect(app, c); } catch { continue; }
                if (hardware) fillers.AddRange(g.Rounds.Where(r => !r.Concave));
                else holes.AddRange(Geo.WholeHoles(g.Rounds.Where(r => r.Concave)));
            }
            filled = 0;
            var open = new List<Round>();
            foreach (var h in holes)
                if (fillers.Any(r => AutoAssembler.Fills(r, h))) filled++; else open.Add(h);
            return open;
        }

        /// <summary>One bolt through <paramref name="hole"/>, head on <paramref name="head"/>, following the axis through
        /// <paramref name="holes"/>.</summary>
        public static BoltJob PlanStack(Round hole, Flat head, List<Round> holes, out string why)
        {
            why = null;
            var size = ScrewSize.ForHole(hole.DiaIn);
            if (size == null) { why = $"a {hole.DiaIn:0.###}\" hole isn't a screw clearance hole"; return null; }
            var into = V.Neg(head.N);
            double Along(Round r) => V.Dot(V.Sub(r.Mid ?? r.O, head.P), into);
            double self = Along(hole);

            // Holes on the same axis further in. A hole face split in two halves shows up twice; that's harmless here.
            var stack = holes.Where(x => !ReferenceEquals(x, hole) && x.Parallel(hole) && x.AxisDistance(hole.O) < AxisTol
                                         && Along(x) > self + 1e-4)
                             .OrderBy(Along).ToList();
            if (stack.Count == 0) { why = "no hole lined up behind it"; return null; }

            Round far = null;
            foreach (var x in stack)
            {
                if (ScrewSize.ForHole(x.DiaIn) == size) { far = x; continue; }    // another clearance hole: keep going
                if (Fasteners.IsTapFor(x, size)) { far = x; break; }            // tapped: the screw ends here
                break;                                                           // a bearing bore or other hole: stop
            }
            if (far == null)
            {
                why = $"the hole behind it is {stack[0].DiaIn:0.###}\", not a {size.Name} clearance or tapped hole";
                return null;
            }
            var farSel = new Sel { Round = far, Comp = far.Comp, Side = far.EndToward(Fasteners.IsTapFor(far, size) ? head.N : into) };
            return Fasteners.PlanOne(hole, head, farSel, stack[0], out why);
        }

        /// <summary>Plans from the A popup's single pick: a flat face (every clearance hole in it) or one hole.</summary>
        public static List<BoltJob> PlanSelection(ISldWorks app, IModelDoc2 doc, Sel s, List<string> notes)
        {
            var jobs = new List<BoltJob>();
            var holes = Holes(app, doc, out int filled);

            if (s.Round != null)
            {
                var side = s.Side ?? s.Round.Ends.FirstOrDefault();
                if (side == null) { notes.Add("the hole has no flat face around it to put a head on"); return jobs; }
                var job = PlanStack(s.Round, side, holes, out string why);
                if (job != null) jobs.Add(job); else notes.Add(why);
                return jobs;
            }

            var face = s.Flat;
            if (face == null) { notes.Add("select a flat face of a plate, or one hole"); return jobs; }

            // Clearance holes of the picked part that open onto the picked face's plane.
            var heads = new List<(Round hole, Flat end)>();
            foreach (var h in holes)
            {
                if (!Fasteners.SameComp(h.Comp, s.Comp) || ScrewSize.ForHole(h.DiaIn) == null) continue;
                var end = h.Ends.FirstOrDefault(e => V.Dot(e.N, face.N) > 0.999 && Math.Abs(V.Dot(V.Sub(e.P, face.P), face.N)) < 2e-5);
                if (end == null) continue;
                if (heads.Any(x => x.hole.Parallel(h) && x.hole.AxisDistance(h.O) < AxisTol)) continue;   // other half of a split hole face
                heads.Add((h, end));
            }
            if (heads.Count == 0)
            {
                notes.Add(filled > 0 ? "every clearance hole in this face already has something in it" : "no #4, #8, #10 or 1/4\" clearance holes open onto this face");
                return jobs;
            }

            var skipped = new Dictionary<string, int>();
            foreach (var (h, end) in heads)
            {
                var job = PlanStack(h, end, holes, out string why);
                if (job != null) jobs.Add(job);
                else { skipped.TryGetValue(why, out int n); skipped[why] = n + 1; }
            }
            foreach (var kv in skipped) notes.Add($"Skipped {kv.Value} hole{(kv.Value == 1 ? "" : "s")}: {kv.Key}");
            if (filled > 0) notes.Add($"{filled} hole(s) in the assembly already have a part in them and were left alone");
            return jobs;
        }

        /// <summary>The A popup's "Bolt …" line: plan, show the card, build. Returns the status text.</summary>
        public static string Run(ISldWorks app, IModelDoc2 doc, Sel s)
        {
            var notes = new List<string>();
            var old = Cursor.Current;
            Cursor.Current = Cursors.WaitCursor;
            List<BoltJob> jobs;
            try { jobs = PlanSelection(app, doc, s, notes); }
            finally { Cursor.Current = old; }
            if (jobs.Count == 0) return "No bolts to put in: " + (notes.FirstOrDefault() ?? "nothing lined up") + ".";

            using (var card = new BoltCard(jobs, notes))
                if (card.ShowDialog(new QuickInsert.SwOwner(app)) != DialogResult.OK) return "Bolts cancelled.";
            var chosen = BoltCard.LastChosen ?? new List<BoltJob>();
            if (chosen.Count == 0) return "No bolts ticked.";

            var added = new List<IComponent2>(); var problems = new List<string>(); int ok;
            Cursor.Current = Cursors.WaitCursor;
            try
            {
                using (Inserter.Undo(doc, "BTR Bolts"))
                    ok = Fasteners.Build(app, doc, chosen, added, problems);
                Inserter.Finish(doc, added);
            }
            finally { Cursor.Current = old; }
            int tapped = chosen.Count(j => j.Tapped);
            string what = $"{chosen.Count} screw(s)" + (tapped > 0 ? $", {tapped} into tapped holes" : "") +
                          (chosen.Any(j => !j.Tapped) ? ", locknuts" : "") + (chosen.Any(j => j.GapStart != null) ? " and spacers" : "");
            return problems.Count == 0 ? $"Put in {what}. Ctrl+Z undoes it."
                                       : $"Put in {ok}/{chosen.Count} screws fully mated ({problems[0]}).";
        }

        /// <summary>The bolts found, grouped by what they are, each with a tick box; notes underneath.</summary>
        private sealed class BoltCard : Form
        {
            public static List<BoltJob> LastChosen;
            private readonly TreeView _tree = new TreeView();

            public BoltCard(List<BoltJob> jobs, List<string> notes)
            {
                LastChosen = null;
                float s; using (var g = CreateGraphics()) s = g.DpiX / 96f;
                var p = Theme.P;
                Text = "BTR Bolts";
                FormBorderStyle = FormBorderStyle.FixedToolWindow;
                StartPosition = FormStartPosition.CenterParent;
                ShowInTaskbar = false;
                KeyPreview = true;
                Size = new Size((int)(600 * s), (int)(420 * s));
                BackColor = p.Panel; ForeColor = p.Ink; Font = BtrFonts.Ui(9.5f);

                var title = new Label { Text = "Check the bolts, then Build (Enter). Untick any you don't want.", Dock = DockStyle.Top, Height = (int)(34 * s), Padding = new Padding((int)(10 * s), (int)(10 * s), 0, 0), ForeColor = p.Ink2 };
                _tree.Dock = DockStyle.Fill;
                _tree.CheckBoxes = true;
                _tree.BorderStyle = BorderStyle.None;
                _tree.BackColor = p.Panel; _tree.ForeColor = p.Ink;
                _tree.ItemHeight = (int)(24 * s);

                // Same hardware = one group; each hole is a line under it with its grip.
                foreach (var grp in jobs.GroupBy(j => j.Describe()))
                {
                    var n = _tree.Nodes.Add($"{grp.Count()}x {grp.Key}");
                    n.Checked = true;
                    foreach (var j in grp)
                    {
                        var c = n.Nodes.Add(j.Tapped ? $"{j.GripIn:0.###}\" to the tapped hole, {j.EngageIn:0.##}\" of thread"
                                                     : $"{j.GripIn:0.###}\" grip" + (j.GapStart != null ? $", {j.GapIn:0.###}\" gap" : ""));
                        c.Tag = j; c.Checked = true;
                    }
                }
                if (notes.Count > 0)
                {
                    var n = _tree.Nodes.Add("Notes");
                    foreach (var t in notes.Distinct()) n.Nodes.Add(t);
                }
                _tree.AfterCheck += (o, e) =>
                {
                    if (e.Action == TreeViewAction.Unknown) return;
                    foreach (TreeNode c in e.Node.Nodes) c.Checked = e.Node.Checked;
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
                Controls.Add(bar);
                KeyDown += (o, e) =>
                {
                    if (e.KeyCode == Keys.Enter) Done();
                    else if (e.KeyCode == Keys.Escape) DialogResult = DialogResult.Cancel;
                };
                Shown += (o, e) => _tree.ExpandAll();
            }

            private void Done()
            {
                LastChosen = _tree.Nodes.Cast<TreeNode>().SelectMany(n => n.Nodes.Cast<TreeNode>())
                                  .Where(c => c.Checked && c.Tag is BoltJob).Select(c => (BoltJob)c.Tag).ToList();
                DialogResult = DialogResult.OK;
            }
        }
    }
}
