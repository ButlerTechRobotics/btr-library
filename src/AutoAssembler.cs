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
        private sealed class MotorJob : Job
        {
            public LibraryItem Item; public MotorMount Mount; public GearAxis Axis;
            public List<Round> Ring;          // the plate's motor screw holes (screw heads end up inside the gearbox)
            public string Key;                // the motor's axis in this assembly, for Flips
            public List<BoltJob> Bolts = new List<BoltJob>();   // screws into the motor, planned once it's placed
            public IComponent2 Placed;
            public double CanR;               // set at build: radius of the motor's body (m)
        }
        private sealed class BearingJob : Job { public LibraryItem Item; public Round Hole; public Flat Face; public IComponent2 Placed; }
        private sealed class ShaftJob : Job { public BearingJob A, B; public double LengthIn; public Flat EndFace; public GearAxis Axis; }
        /// <summary>One way to drive B from A: a gear pair, pulleys + belt, or sprockets + chain.</summary>
        private sealed class DriveOption
        {
            public string Text;
            public double Ratio;
            public bool SameWay;               // belt/chain: both wheels turn the same way (gear mate reversed)
            public Func<List<IComponent2>, string> Build;
        }
        private sealed class DriveKind
        {
            public string Name;                                  // Gears, Belt, Chain
            public List<DriveOption> Options = new List<DriveOption>();   // only ones that fit, sorted by ratio
        }
        /// <summary>A motor/shaft pair: the user picks the kind (gears, belt, chain) and one option of it.</summary>
        private sealed class PairJob : Job
        {
            public GearAxis A, B;
            public double DistIn;
            public List<DriveKind> Kinds = new List<DriveKind>();
            public int Kind, Choice;
            public DriveOption Picked => Kinds.Count == 0 ? null : Kinds[Kind].Options[Math.Max(0, Math.Min(Choice, Kinds[Kind].Options.Count - 1))];
        }
        private sealed class ScrewJob : Job { public BoltJob Bolt; }

        /// <summary>Motors the user flipped (double-click on the card), by MotorKey; kept for the session.</summary>
        private static readonly HashSet<string> Flips = new HashSet<string>();

        /// <summary>The motor's axis line in this assembly (the same for every plate on it), rounded to 0.5 mm.</summary>
        private static string MotorKey(IModelDoc2 doc, Round c)
        {
            var a = c.A;
            int k = Array.FindIndex(a, x => Math.Abs(x) > 0.3);
            if (k >= 0 && a[k] < 0) a = V.Neg(a);
            var foot = V.Sub(c.O, V.Mul(a, V.Dot(c.O, a)));
            string R(double v) => Math.Round(v / 0.0005).ToString();
            return $"{doc.GetPathName()}|{R(foot[0])},{R(foot[1])},{R(foot[2])}|{Math.Round(a[0], 2)},{Math.Round(a[1], 2)},{Math.Round(a[2], 2)}";
        }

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

            // Double-clicking a motor flips it and plans again, so the drive options follow it to its new side.
            while (true)
            {
                string flip;
                using (var card = new PlanCard(jobs, notes))
                {
                    var r = card.ShowDialog(new QuickInsert.SwOwner(app));
                    flip = card.FlipKey;
                    if (r != DialogResult.OK && flip == null) { status("Auto-assemble cancelled.", false); return; }
                    if (flip == null) break;
                }
                if (!Flips.Remove(flip)) Flips.Add(flip);
                Cursor.Current = Cursors.WaitCursor;
                try { jobs = Plan(app, doc, items, out notes); }
                finally { Cursor.Current = old; }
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
                foreach (var r in Geo.WholeHoles(g.Rounds.Where(r => r.Concave && r.Ends.Count > 0)))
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

            // 1. Motors: a big hole with 2+ screw holes on a known bolt circle around it. Found first, then grouped by axis.
            var found = new List<(Round c, double circle, List<Round> ring)>();
            foreach (var c in holes.Where(h => h.DiaIn > 0.3 && h.DiaIn < 1.8).OrderByDescending(h => h.R))
            {
                if (used.Contains(c)) continue;
                foreach (var circle in MotorKind.All.Select(k => k.CircleIn).Distinct())
                {
                    var ring = holes.Where(h => !used.Contains(h) && h.Comp == c.Comp && h != c && ScrewSize.ForHole(h.DiaIn) != null
                                                && h.Parallel(c) && Math.Abs(h.AxisDistance(c.O) - circle * In / 2) < 0.0006
                                                && Math.Abs(V.Dot(V.Sub(h.O, c.O), c.A)) < 0.02).ToList();
                    if (ring.Count < 2) continue;
                    found.Add((c, circle, ring));
                    used.Add(c); foreach (var h in ring) used.Add(h);
                    break;
                }
            }
            // The same pattern on two plates on one axis is ONE motor plus wrench access for its screws (2026-12-16: a
            // duplicated gearbox plate planned two Krakens on one axis, and every pulley then "hit" the other one).
            // Which plate, and which face, the user picks by double-clicking the motor on the card (flips, by axis).
            var groups = new List<List<(Round c, double circle, List<Round> ring)>>();
            foreach (var f in found)
            {
                var g = groups.FirstOrDefault(x => x[0].c.Parallel(f.c) && x[0].c.AxisDistance(f.c.O) < 0.0005 && x[0].circle == f.circle);
                if (g != null) g.Add(f); else groups.Add(new List<(Round, double, List<Round>)> { f });
            }
            foreach (var g in groups)
            {
                // A fixed order along the axis, so a flip always means the same plate.
                var refA = g[0].c.A;
                g.Sort((x, y) => V.Dot(x.c.O, refA).CompareTo(V.Dot(y.c.O, refA)));
                var (c, circle, ring) = g[0];
                string key = MotorKey(doc, c);
                bool flip = Flips.Contains(key);
                var motor = Motors.Fitting(items, circle).FirstOrDefault();
                if (motor == null) { notes.Add($"No library motor for the {circle:0.###}\" mount (Sync to get the motors)."); continue; }
                Flat face;
                string where;
                if (g.Count >= 2)
                {
                    // Motor on the first or last plate along the axis, on its outside face; the others are wrench access.
                    var pick = flip ? g[g.Count - 1] : g[0];
                    (c, circle, ring) = pick;
                    face = Outer(c);
                    where = $"on {c.Comp.Name2}";
                    foreach (var w in g.Where(x => x.c != c))
                        notes.Add($"The {circle:0.###}\" motor pattern on {w.c.Comp.Name2} is wrench access for {motor.Name}'s screws: left empty.");
                }
                else
                {
                    var outer = Outer(c);
                    face = flip ? (c.Ends.FirstOrDefault(e => e != outer) ?? outer) : outer;
                    where = $"on {c.Comp.Name2}, {(flip ? "inside" : "outside")} face";
                }
                jobs.Add(new MotorJob
                {
                    Item = motor, Key = key, Mount = new MotorMount { Center = c, BoltHole = ring[0], Face = face, CircleIn = circle },
                    Axis = new GearAxis { Center = c, MotorFace = face, O = c.O, A = c.A, Bore = Gears.BoreForMotor(motor), Label = motor.Name,
                                          Plates = { c.Comp } },
                    Ring = ring,
                    Text = $"{motor.Name} ({circle:0.###}\" mount) {where}   (double-click to flip side)",
                });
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
                    Axis = new GearAxis { O = a.Hole.O, A = a.Hole.A, Bore = Bore.Hex, Hole = a.Hole, Plates = { a.Hole.Comp, b.Hole.Comp } },
                    Text = $"1/2\" hex shaft, {Hardware.Fmt(len).Replace("in", "\"")} between plates + bearing flanges",
                });
            }

            // 3. Gears between motors/shafts whose distance is a 20DP centre distance the library has gears for.
            PlanPairs(app, doc, jobs, items, notes, holes);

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

        /// <summary>
        /// Whether gears of outside radius ra (on a) and rb (on b) fit: inside the plates, clear of other shafts and
        /// motors, clear of spacers. Returns -1 if not, else how far off the plate they must sit (m) to clear the
        /// motor screws' heads (0 = the normal 1/16").
        /// </summary>
        private static double Room(GearAxis a, double ra, GearAxis b, double rb, List<GearAxis> axes, List<MotorJob> motors,
                                   List<Round> holes, out string why)
        {
            why = null;
            double gap = 0;
            foreach (var g in new[] { Tuple.Create(a, ra), Tuple.Create(b, rb) })
            {
                var on = g.Item1; double r = g.Item2;
                // Other shafts and motors.
                foreach (var x in axes)
                    if (x != a && x != b && V.DistToAxis(x.O, on.O, on.A) < r + 0.125 * In) { why = "hits " + x.Label; return -1; }
                // Inside the plates (when the axis runs along an assembly axis, so the plates' boxes are tight).
                int k = Array.FindIndex(on.A, c => Math.Abs(c) > 0.999);
                if (k >= 0)
                    foreach (var plate in a.Plates.Concat(b.Plates).Distinct())
                        if (plate?.GetBox(false, false) is double[] box && box.Length >= 6)
                            for (int u = 0; u < 3; u++)
                            {
                                if (u == k) continue;
                                if (on.O[u] - r < box[u] - 0.0005 || on.O[u] + r > box[u + 3] + 0.0005) { why = "past a plate edge"; return -1; }
                            }
                // Screws: motor screws' heads are inside the gearbox (lift the gears over them); others carry spacers.
                foreach (var h in holes)
                {
                    var size = ScrewSize.ForHole(h.DiaIn);
                    if (size == null || Math.Abs(V.Dot(h.A, on.A)) < 0.9995) continue;
                    double dist = V.DistToAxis(h.O, on.O, on.A);
                    bool motorScrew = motors.Any(m => m.Ring != null && m.Ring.Contains(h));
                    if (motorScrew)
                    {
                        if (dist < r + size.HeadD * In / 2 + 0.03 * In) gap = Math.Max(gap, (size.HeadH + 1 / 32.0) * In);
                    }
                    else if (a.Plates.Contains(h.Comp) || b.Plates.Contains(h.Comp))
                    {
                        if (dist < r + size.SpacerOD * In / 2 + 0.03 * In) { why = "hits a spacer"; return -1; }
                    }
                }
            }
            return gap;
        }

        /// <summary>
        /// Screws for a placed motor: from inside the gearbox (head on the plate face away from the motor) through each
        /// ring hole into the motor's tapped hole behind it. Bolting.PlanStack picks the stock length (1.5× thread, no
        /// nut). Before 2026-12-16 the ring holes were reserved for the motor and got nothing.
        /// </summary>
        private static void PlanMotorScrews(ISldWorks app, IModelDoc2 doc, IComponent2 motor, MotorJob j)
        {
            try
            {
                if (j.Ring == null) return;
                // The motor's tapped holes: small cylinders on its bolt circle. On the Kraken they don't come out Concave
                // (0 found, 2026-12-17), so they're marked here: on the bolt circle inside a motor they're holes.
                var c0 = j.Mount.Center; double ringR = j.Mount.CircleIn * In / 2;
                var tapped = Geo.Collect(app, motor).Rounds.Where(r => r.R >= 0.0015 && r.R <= 0.0035 && r.Parallel(c0)
                                                                     && Math.Abs(r.AxisDistance(c0.O) - ringR) < 0.0006).ToList();
                foreach (var r in tapped) r.Concave = true;
                MateLog.Write($"motor screws: {tapped.Count} tapped hole face(s) on the motor's bolt circle");
                var stack = j.Ring.Concat(tapped).ToList();
                int n = 0;
                foreach (var h in j.Ring)
                {
                    var head = h.Ends.FirstOrDefault(e => V.Dot(e.N, j.Mount.Face.N) < -0.99);
                    if (head == null) continue;
                    var bolt = Bolting.PlanStack(h, head, stack, out string why);
                    if (bolt != null) { j.Bolts.Add(bolt); n++; }
                    else MateLog.Write("motor screw skipped: " + why);
                }
                MateLog.Write($"motor screws: {n} of {j.Ring.Count}");
            }
            catch (Exception ex) { MateLog.Write("motor screws: " + ex.Message); }
        }

        /// <summary>
        /// A gear mate between the two wheels of a drive, so turning one turns the other: ratio = teeth (A:B), reversed
        /// for belts and chains (same direction) and not for gears (opposite).
        /// </summary>
        private static bool LinkWheels(ISldWorks app, IModelDoc2 doc, IComponent2 a, IComponent2 b, DriveOption pick)
        {
            try
            {
                doc.EditRebuild3();
                var ra = Geo.MainAxis(Geo.Collect(app, a)); var rb = Geo.MainAxis(Geo.Collect(app, b));
                if (ra == null || rb == null) { MateLog.Write("link: no round face on a wheel"); return false; }
                bool ok = Mater.Gear(doc, ra.Ctx, rb.Ctx, 1.0, pick.Ratio, pick.SameWay);
                MateLog.Write($"link: gear mate 1:{pick.Ratio:0.###}{(pick.SameWay ? " reversed" : "")} " + (ok ? "made" : "FAILED"));
                return ok;
            }
            catch (Exception ex) { MateLog.Write("link: " + ex.Message); return false; }
        }

        /// <summary>
        /// Turns one gear of a pair so its teeth sit in the other's gaps (they came in overlapping, 2026-12-20). A motor
        /// pinion turns on its own (it's only concentric); a gear on a hex shaft turns with everything that is on that
        /// shaft (shaft, bearings, other wheels), so no mate is broken. A shaft already linked to another drive by a
        /// gear mate is left alone; when both sides are linked, the pair is skipped.
        /// </summary>
        private static void PhaseGears(ISldWorks app, IModelDoc2 doc, IComponent2 ga, GearAxis a, IComponent2 gb, GearAxis b,
                                       List<IComponent2> added, HashSet<GearAxis> linked, HashSet<IComponent2> motors)
        {
            try
            {
                IComponent2 turn, still; GearAxis axis; List<IComponent2> group;
                if (a.Center != null) { turn = ga; still = gb; axis = a; group = new List<IComponent2> { ga }; }
                else if (b.Center != null) { turn = gb; still = ga; axis = b; group = new List<IComponent2> { gb }; }
                else
                {
                    if (!linked.Contains(b)) { turn = gb; still = ga; axis = b; }
                    else if (!linked.Contains(a)) { turn = ga; still = gb; axis = a; }
                    else { MateLog.Write("phase: both shafts already linked, gears left as they are"); return; }
                    group = ShaftGroup(app, added, axis, motors);
                    if (!group.Contains(turn)) group.Add(turn);
                }

                doc.EditRebuild3();
                double need = PhaseError(app, turn, still, out int nt, out int ns, out double[] o, out double[] n);
                if (double.IsNaN(need)) { MateLog.Write("phase: couldn't find the teeth"); return; }
                MateLog.Write($"phase: {nt}T against {ns}T, turning {group.Count} part(s) {need * 180 / Math.PI:0.00}°");
                if (Math.Abs(need) < 0.002) return;

                Turn(app, doc, group, o, n, need);
                double after = PhaseError(app, turn, still, out _, out _, out _, out _);
                // A rotation that went the other way leaves twice the error: turn back past the start.
                if (Math.Abs(after) > 0.004 && Math.Abs(Wrap(after - 2 * need, 2 * Math.PI / nt)) < 0.004)
                {
                    Turn(app, doc, group, o, n, -after);
                    after = PhaseError(app, turn, still, out _, out _, out _, out _);
                }
                MateLog.Write($"phase: {(Math.Abs(after) < 0.004 ? "meshed" : "still off")} ({after * 180 / Math.PI:0.00}° left)");
            }
            catch (Exception ex) { MateLog.Write("phase: " + ex.Message); }
        }

        /// <summary>Everything built this run that turns with a hex shaft: its main axis lies on the shaft's line
        /// (shaft, bearings, gears, pulleys, sprockets). Not motors, belts or chains.</summary>
        private static List<IComponent2> ShaftGroup(ISldWorks app, List<IComponent2> added, GearAxis axis, HashSet<IComponent2> motors)
        {
            var list = new List<IComponent2>();
            foreach (var c in added.Distinct())
            {
                if (motors.Contains(c)) continue;
                string name = System.IO.Path.GetFileName(c.GetPathName() ?? "");
                if (name.StartsWith("Belt ", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Chain ", StringComparison.OrdinalIgnoreCase)) continue;
                var r = Geo.MainAxis(Geo.Collect(app, c));
                if (r != null && Math.Abs(V.Dot(r.A, axis.A)) > 0.9995 && V.DistToAxis(r.O, axis.O, axis.A) < 0.0002) list.Add(c);
            }
            return list;
        }

        /// <summary>Rotates components rigidly about the line (o, n) by <paramref name="ang"/> radians, then rebuilds.</summary>
        private static void Turn(ISldWorks app, IModelDoc2 doc, List<IComponent2> group, double[] o, double[] n, double ang)
        {
            var mu = (IMathUtility)app.GetMathUtility();
            var rot = (MathTransform)mu.CreateTransformRotateAxis(mu.CreatePoint(o), mu.CreateVector(n), ang);
            foreach (var c in group)
                c.Transform2 = (MathTransform)((MathTransform)c.Transform2).Multiply(rot);
            doc.EditRebuild3();
        }

        /// <summary>
        /// How far <paramref name="turn"/> must rotate about its axis (right-handed about <paramref name="n"/>, rad, within
        /// ±half a tooth) to mesh with <paramref name="still"/>. Teeth are the tip faces: the coaxial cylinders at the largest
        /// radius (WCP gears: one per tooth). Meshed = with one gear's tooth pointing at the other gear, the other has a gap
        /// there; turning one by α turns the other by −α·N1/N2, so the condition holds at every tooth.
        /// NaN if either gear's teeth can't be found.
        /// </summary>
        private static double PhaseError(ISldWorks app, IComponent2 turn, IComponent2 still, out int nt, out int ns, out double[] o, out double[] n)
        {
            var tt = Teeth(app, turn, out o, out n); var ts = Teeth(app, still, out var os, out _);
            nt = tt?.Count ?? 0; ns = ts?.Count ?? 0;
            if (nt < 6 || ns < 6) return double.NaN;
            // Frame: u from the still gear's axis to the turning gear's, w = n × u.
            var ax = n;
            var d = V.Sub(o, os); d = V.Sub(d, V.Mul(ax, V.Dot(d, ax)));
            var u = V.Norm(d);
            double Ang(double[] v, double[] refDir) => Math.Atan2(V.Dot(v, V.Cross(ax, refDir)), V.Dot(v, refDir));
            double phiS = Ang(ts[0], u);                 // still gear: from its centre toward the turning gear
            double psiT = Ang(tt[0], V.Neg(u));          // turning gear: from its centre toward the still gear
            double want = Math.PI / nt - phiS * ns / nt;
            return Wrap(want - psiT, 2 * Math.PI / nt);
        }

        /// <summary>Unit directions (perpendicular to the axis) from a gear's centre to each tooth tip, plus its axis.</summary>
        private static List<double[]> Teeth(ISldWorks app, IComponent2 gear, out double[] o, out double[] n)
        {
            o = n = null;
            var g = Geo.Collect(app, gear);
            var main = Geo.MainAxis(g);
            if (main == null) return null;
            o = main.O; n = main.A;
            var axO = o; var axN = n;
            var onAxis = g.Rounds.Where(r => !r.Concave && r.Mid != null && Math.Abs(V.Dot(r.A, axN)) > 0.9999
                                             && r.AxisDistance(axO) < 0.0001).ToList();
            if (onAxis.Count == 0) return null;
            double maxR = onAxis.Max(r => r.R);
            var list = new List<double[]>();
            foreach (var r in onAxis.Where(r => r.R > maxR - 0.00005 && r.Sweep < Math.PI))
            {
                var v = V.Sub(r.Mid, axO); v = V.Sub(v, V.Mul(axN, V.Dot(v, axN)));
                if (V.Len(v) > 1e-6) list.Add(V.Norm(v));
            }
            return list;
        }

        /// <summary>x reduced to (−p/2, p/2].</summary>
        private static double Wrap(double x, double p)
        {
            x %= p; if (x > p / 2) x -= p; if (x <= -p / 2) x += p;
            return x;
        }

        private static void PlanPairs(ISldWorks app, IModelDoc2 doc, List<Job> jobs, List<LibraryItem> items, List<string> notes, List<Round> holes)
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
            var sprockets = Chains.All(items);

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
                    var pj = new PairJob { A = a, B = b, DistIn = d, Text = $"{a.Label} to {b.Label} ({d:0.###}\" apart)" };

                    // Gears.
                    var gk = new DriveKind { Name = "Gears" };
                    int hit = 0;
                    foreach (var p in Gears.Pairs(Fam(a.Bore), Fam(b.Bore), d))
                    {
                        var gap = Room(a, Gears.OuterR(p.Item1), b, Gears.OuterR(p.Item2), axes, motors, holes, out _);
                        if (gap < 0) { hit++; continue; }
                        var g1 = p.Item1; var g2 = p.Item2; double r = (double)g2.Teeth / g1.Teeth;
                        gk.Options.Add(new DriveOption
                        {
                            Ratio = r,
                            Text = $"{r:0.00}:1   {g1.Teeth}T + {g2.Teeth}T" + (gap > 0 ? $"   ({gap / In:0.00}\" off the plate)" : ""),
                            Build = added => Gears.Build(app, doc, g1, ax, g2, bx, added, gap),
                        });
                    }

                    // Pulleys and belt: pitch radius plus ~0.1" for the flange.
                    var bk = new DriveKind { Name = "Belt" };
                    foreach (var o in Belts.Options(pulleys, a.Bore, b.Bore, d))
                    {
                        var gap = Room(a, o.A.PitchRadiusM + 0.1 * In, b, o.B.PitchRadiusM + 0.1 * In, axes, motors, holes, out _);
                        if (gap < 0) { hit++; continue; }
                        o.Gap = gap; var oo = o; double r = (double)o.B.Teeth / o.A.Teeth;
                        bk.Options.Add(new DriveOption
                        {
                            Ratio = r,
                            Text = $"{r:0.00}:1   {o.A.Teeth}T + {o.B.Teeth}T {o.A.Profile} {o.A.WidthMm}mm, {o.BeltTeeth}T belt",
                            SameWay = true,
                            Build = added => Belts.Build(app, doc, oo, ax, bx, added),
                        });
                    }

                    // Sprockets and chain: pitch radius plus half the chain's plate height.
                    var ck = new DriveKind { Name = "Chain" };
                    foreach (var o in Chains.Options(sprockets, a.Bore, b.Bore, d))
                    {
                        double h = o.A.Size.PlateHeightIn / 2 * In;
                        var gap = Room(a, o.A.PitchRadiusM + h, b, o.B.PitchRadiusM + h, axes, motors, holes, out _);
                        if (gap < 0) { hit++; continue; }
                        o.Gap = gap; var oo = o; double r = (double)o.B.Teeth / o.A.Teeth;
                        ck.Options.Add(new DriveOption
                        {
                            Ratio = r,
                            Text = $"{r:0.00}:1   {o.A.Teeth}T + {o.B.Teeth}T {o.A.Size.Name}, {o.Links} links" + (o.Links % 2 == 1 ? " (+ half link)" : ""),
                            SameWay = true,
                            Build = added => Chains.Build(app, doc, oo, ax, bx, added),
                        });
                    }

                    if (hit > 0) notes.Add($"{hit} option(s) for {a.Label}–{b.Label} left out: they'd hit a plate edge, shaft, motor or spacer.");
                    foreach (var k in new[] { gk, bk, ck })
                        if (k.Options.Count > 0)
                        {
                            k.Options = k.Options.OrderBy(o => o.Ratio).ThenBy(o => o.Text).ToList();
                            pj.Kinds.Add(k);
                        }
                    if (pj.Kinds.Count > 0)
                    {
                        pj.Kind = 0;                                         // gears first where they fit
                        pj.Choice = pj.Kinds[0].Options.Count - 1;           // biggest reduction, until a target ratio says otherwise
                        jobs.Add(pj);
                    }
                }
            if (jobs.OfType<PairJob>().Any())
                notes.Add("Drives: pick gears, belt or chain and a ratio for each pair (only options that fit are listed). On a motor they're spaced off the plate; between two shafts they stay together but can still slide. Teeth aren't phased: turn a gear to mesh.");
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
        internal static bool Fills(Round r, Round hole)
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
            int done = 0, flipped = 0;
            using (Inserter.Undo(doc, "BTR Auto-assemble"))
            {
                foreach (var j in jobs.OfType<MotorJob>())
                    Try(() =>
                    {
                        var c = Inserter.AddComponents(app, doc, j.Item, "", 1)[0]; added.Add(c);
                        j.Axis.Placed = true;
                        var err = Motors.Mate(app, doc, c, j.Mount, j.Ring, out j.CanR);
                        MateLog.Write($"motor body: {j.CanR * 2 / In:0.00}\" across");
                        if (err == null) j.Placed = c;
                        return err;
                    });

                foreach (var j in jobs.OfType<BearingJob>())
                    Try(() =>
                    {
                        var c = Inserter.AddComponents(app, doc, j.Item, "", 1)[0]; added.Add(c); j.Placed = c;
                        var g = Geo.Collect(app, c);
                        var side = j.Face;
                        // A motor on the same face would sit on the flange: put the flange inside the plate instead,
                        // and make the gears on that shaft clear it.
                        var flange = g.Rounds.Where(r => !r.Concave).OrderByDescending(r => r.R).FirstOrDefault();
                        var clash = jobs.OfType<MotorJob>().FirstOrDefault(m => m.On && m.CanR > 0 && m.Mount.Center.Comp == j.Hole.Comp
                                        && V.Dot(m.Mount.Face.N, j.Face.N) > 0.99 && flange != null
                                        && m.Mount.Center.AxisDistance(j.Hole.O) < m.CanR + flange.R + 0.02 * In);
                        if (clash != null)
                        {
                            var inner = j.Hole.Ends.FirstOrDefault(e => V.Dot(e.N, j.Face.N) < -0.99);
                            if (inner != null)
                            {
                                side = inner;
                                double t = flange.Ends.Count >= 2 ? Math.Abs(V.Dot(V.Sub(flange.Ends[1].P, flange.Ends[0].P), flange.A)) : 0.1 * In;
                                foreach (var s in jobs.OfType<ShaftJob>().Where(s => s.A == j || s.B == j))
                                    s.Axis.FlangeClear = Math.Max(s.Axis.FlangeClear, t + 1 / 32.0 * In);
                                MateLog.Write($"bearing: flange would hit the {clash.Item.Name}, so it goes inside the plate ({t / In:0.000}\" flange)");
                                flipped++;
                            }
                        }
                        return Mater.IntoHole(doc, g, j.Hole, side);
                    });

                foreach (var j in jobs.OfType<ShaftJob>())
                    Try(() =>
                    {
                        // Length from the placed bearings: outside of one flange to outside of the other (the plan's
                        // plate-to-plate length came up a flange short at each end, 2026-12-16). The end mates to that face.
                        var endFace = j.EndFace;
                        double extra = 0;
                        foreach (var b in new[] { j.A, j.B })
                        {
                            if (b.Placed == null || b.Face == null) continue;
                            var outer = Geo.Collect(app, b.Placed).Flats.Where(f => V.Dot(f.N, b.Face.N) > 0.999)
                                           .OrderByDescending(f => V.Dot(V.Sub(f.P, b.Face.P), b.Face.N)).FirstOrDefault();
                            if (outer == null) continue;
                            double ext = V.Dot(V.Sub(outer.P, b.Face.P), b.Face.N);
                            if (ext < 0.0001 || ext > 0.5 * In) continue;      // flange turned inside, or not a flange
                            extra += ext;
                            if (b == j.A) endFace = outer;
                        }
                        j.LengthIn = Math.Round((j.LengthIn + extra / In) * 1000) / 1000;
                        MateLog.Write($"shaft: {j.LengthIn:0.###}in ({extra / In:0.###}in of bearing flanges)");
                        var c = Inserter.AddFile(app, doc, Hardware.HexShaft(app, 0.5, j.LengthIn), "", 1)[0]; added.Add(c);
                        var g = Geo.Collect(app, c);
                        j.Axis.ShaftHex = g.Hexes.FirstOrDefault(h => !h.Bore);
                        j.Axis.Placed = true;
                        var bore = g.Rounds.Where(r => r.Concave).OrderBy(r => r.R).FirstOrDefault();
                        if (bore == null || !Mater.Concentric(doc, j.A.Hole.Ctx, bore.Ctx)) return "shaft: concentric mate failed";
                        var end = bore.Ends.FirstOrDefault();
                        if (end != null) Mater.Coincident(doc, endFace.Ctx, end.Ctx, swMateAlign_e.swMateAlignALIGNED);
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

                var linked = new HashSet<GearAxis>();
                var motorComps = new HashSet<IComponent2>(jobs.OfType<MotorJob>().Where(m => m.Placed != null).Select(m => m.Placed));
                foreach (var j in jobs.OfType<PairJob>())
                    Try(() =>
                    {
                        var pick = j.Picked;
                        MateLog.Write("step: pair " + j.A.Label + "-" + j.B.Label + ": " + j.Kinds[j.Kind].Name + " " + pick.Text);
                        if (!j.A.Placed || !j.B.Placed) return $"{j.Kinds[j.Kind].Name.ToLowerInvariant()} {j.A.Label}–{j.B.Label}: its shaft or motor wasn't built";
                        int before = added.Count;
                        var r = pick.Build(added);
                        if (added.Count >= before + 2)
                        {
                            // Teeth into gaps first: the gear mate keeps whatever phase the gears have when it's made.
                            if (!pick.SameWay)
                                PhaseGears(app, doc, added[before], j.A, added[before + 1], j.B, added, linked, motorComps);
                            // Turn together: a gear mate between the two wheels at the teeth ratio (2026-12-16).
                            if (LinkWheels(app, doc, added[before], added[before + 1], pick)) { linked.Add(j.A); linked.Add(j.B); }
                        }
                        return r;
                    });

                var bolts = jobs.OfType<ScrewJob>().Select(s => s.Bolt).ToList();
                // Motor screws last, after a rebuild: planned straight after the motor's mates, the motor hadn't moved
                // yet and no tapped hole lined up ("no hole lined up behind it", 2026-12-17).
                var placedMotors = jobs.OfType<MotorJob>().Where(m => m.Placed != null).ToList();
                if (placedMotors.Count > 0)
                {
                    doc.EditRebuild3();
                    foreach (var m in placedMotors) PlanMotorScrews(app, doc, m.Placed, m);
                }
                bolts.AddRange(placedMotors.SelectMany(m => m.Bolts));
                MateLog.Write("step: bolts: " + bolts.Count);
                if (bolts.Count > 0) done += Fasteners.Build(app, doc, bolts, added, problems);
            }
            MateLog.Write("step: finish (end undo)");
            Inserter.Finish(doc, added);
            // One last full rebuild: straight after the build, SOLIDWORKS reported the shaft and its bearings fully
            // constrained (they wouldn't turn) until something rebuilt the assembly (2026-12-16).
            try { doc.ForceRebuild3(false); } catch { }

            void Try(Func<string> step)
            {
                try { var p = step(); if (p == null) done++; else problems.Add(p); }
                catch (Exception ex) { problems.Add(ex.Message); }
            }

            MateLog.Write($"auto-assemble: {done}/{jobs.Count} done, {added.Count} part(s) added" +
                          (problems.Count == 0 ? "" : "; problems: " + string.Join(" | ", problems)));
            string flipNote = flipped > 0 ? $" {flipped} bearing(s) went flange-in to clear the motor." : "";
            return problems.Count == 0
                ? $"Auto-assembled {done} item(s), all mated.{flipNote} Ctrl+Z undoes it."
                : $"Auto-assembled {done}/{jobs.Count}; {problems.Count} need a look ({problems[0]}). Details: ⋯ › Show mate log.";
        }

        // ---------------------------------------------------------------- plan card

        private sealed class PlanCard : Form
        {
            private readonly TreeView _tree = new TreeView();
            private readonly List<DriveRow> _rows = new List<DriveRow>();

            /// <summary>One motor/shaft pair on the card: tick, kind (Gears/Belt/Chain), and the option of that kind.</summary>
            private sealed class DriveRow
            {
                public PairJob Job;
                public CheckBox On;
                public ComboBox Kind, Option;
            }
            private readonly TextBox _target = new TextBox();
            /// <summary>Set when the user double-clicked a motor: plan again with it flipped.</summary>
            public string FlipKey;

            public PlanCard(List<Job> jobs, List<string> notes)
            {
                float s; using (var g = CreateGraphics()) s = g.DpiX / 96f;
                var p = Theme.P;
                Text = "BTR Auto-assemble";
                FormBorderStyle = FormBorderStyle.FixedToolWindow;
                StartPosition = FormStartPosition.CenterParent;
                ShowInTaskbar = false;
                KeyPreview = true;
                Size = new Size((int)(560 * s), (int)(560 * s));
                BackColor = p.Panel; ForeColor = p.Ink; Font = BtrFonts.Ui(9.5f);

                var title = new Label { Text = "Check the plan, then Build (Enter). Untick anything you don't want. Double-click a motor to put it on the other side.", Dock = DockStyle.Top, Height = (int)(34 * s), Padding = new Padding((int)(10 * s), (int)(10 * s), 0, 0), ForeColor = p.Ink2 };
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
                Group("Screws, nuts and spacers", jobs.OfType<ScrewJob>());
                if (notes.Count > 0)
                {
                    var n = _tree.Nodes.Add("Notes");
                    foreach (var t in notes.Distinct()) n.Nodes.Add(t);
                }
                _tree.NodeMouseDoubleClick += (o, e) =>
                {
                    if (!(e.Node.Tag is MotorJob m) || m.Key == null) return;
                    Apply();
                    FlipKey = m.Key;
                    DialogResult = DialogResult.Retry;
                };
                _tree.AfterCheck += (o, e) =>
                {
                    if (e.Action == TreeViewAction.Unknown) return;
                    foreach (TreeNode c in e.Node.Nodes) c.Checked = e.Node.Checked;
                };

                // Target ratio: picks the closest option on every gear/belt line. Remembered for next time.
                var pairs = jobs.OfType<PairJob>().ToList();
                var drives = new TableLayoutPanel
                {
                    Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Padding = new Padding((int)(8 * s), 0, (int)(8 * s), (int)(6 * s)),
                    Visible = pairs.Count > 0,
                };
                drives.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                drives.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                drives.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                ComboBox Combo(int w) => new ComboBox
                {
                    DropDownStyle = ComboBoxStyle.DropDownList, Width = (int)(w * s), FlatStyle = FlatStyle.Flat,
                    BackColor = p.Field, ForeColor = p.Ink, Margin = new Padding((int)(4 * s), (int)(2 * s), 0, (int)(2 * s)),
                };
                foreach (var j in pairs)
                {
                    var row = new DriveRow { Job = j, Kind = Combo(90), Option = Combo(300) };
                    row.On = new CheckBox { Text = j.Text, Checked = j.On, AutoSize = true, ForeColor = p.Ink, Margin = new Padding(0, (int)(6 * s), (int)(6 * s), 0) };
                    row.Option.Dock = DockStyle.Fill;
                    foreach (var k in j.Kinds) row.Kind.Items.Add($"{k.Name} ({k.Options.Count})");
                    row.Kind.SelectedIndex = j.Kind;
                    var r = row;
                    row.Kind.SelectedIndexChanged += (o, e) => { r.Job.Kind = r.Kind.SelectedIndex; FillOptions(r); PickRatio(r); };
                    row.Option.SelectedIndexChanged += (o, e) => r.Job.Choice = r.Option.SelectedIndex;
                    row.On.CheckedChanged += (o, e) => { r.Kind.Enabled = r.Option.Enabled = r.On.Checked; };
                    FillOptions(row);
                    // Label on its own line, then the two pickers, so long option texts have room.
                    drives.Controls.Add(row.On, 0, drives.RowCount);
                    drives.SetColumnSpan(row.On, 3);
                    drives.RowCount++;
                    drives.Controls.Add(new Label { Width = (int)(14 * s) }, 0, drives.RowCount);
                    drives.Controls.Add(row.Kind, 1, drives.RowCount);
                    drives.Controls.Add(row.Option, 2, drives.RowCount);
                    drives.RowCount++;
                    _rows.Add(row);
                }

                var ratioBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = (int)(34 * s), Padding = new Padding((int)(8 * s), 0, 0, 0), Visible = pairs.Count > 0 };
                var rl = new Label { Text = "Target ratio", AutoSize = true, Margin = new Padding(0, (int)(7 * s), (int)(6 * s), 0), ForeColor = p.Ink2 };
                _target.Width = (int)(60 * s); _target.Text = Settings.TargetRatio;
                _target.BackColor = p.Field; _target.ForeColor = p.Ink; _target.BorderStyle = BorderStyle.FixedSingle;
                var rl2 = new Label { Text = ":1   for every drive (blank = biggest reduction)", AutoSize = true, Margin = new Padding((int)(2 * s), (int)(7 * s), 0, 0), ForeColor = p.Ink2 };
                ratioBar.Controls.Add(rl); ratioBar.Controls.Add(_target); ratioBar.Controls.Add(rl2);
                _target.TextChanged += (o, e) => { foreach (var r in _rows) PickRatio(r); };
                foreach (var r in _rows) PickRatio(r);

                var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = (int)(46 * s), Padding = new Padding((int)(8 * s)) };
                var build = new BtrButton("Build", BtnKind.Primary) { UiScale = s };
                var cancel = new BtrButton("Cancel") { UiScale = s };
                build.FitToText(); cancel.FitToText();
                build.Click += (o, e) => { Apply(); DialogResult = DialogResult.OK; };
                cancel.Click += (o, e) => DialogResult = DialogResult.Cancel;
                bar.Controls.Add(build); bar.Controls.Add(cancel);

                Controls.Add(_tree);
                Controls.Add(drives);
                Controls.Add(ratioBar);
                Controls.Add(title);
                Controls.Add(bar);
                KeyDown += (o, e) =>
                {
                    if (e.KeyCode == Keys.Enter) { Apply(); DialogResult = DialogResult.OK; }
                    else if (e.KeyCode == Keys.Escape) DialogResult = DialogResult.Cancel;
                };
                Shown += (o, e) => _tree.ExpandAll();
            }

            private static void FillOptions(DriveRow r)
            {
                r.Option.Items.Clear();
                foreach (var o in r.Job.Kinds[r.Job.Kind].Options) r.Option.Items.Add(o.Text);
            }

            /// <summary>The option of the row's kind closest to the target ratio (by log ratio), else the biggest reduction.</summary>
            private void PickRatio(DriveRow r)
            {
                var opts = r.Job.Kinds[r.Job.Kind].Options;
                if (opts.Count == 0) return;
                var txt = (_target.Text ?? "").Trim().Replace(":1", "").Trim();
                int pick = opts.Count - 1;
                if (double.TryParse(txt, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double want) && want > 0)
                {
                    double best = double.MaxValue;
                    for (int i = 0; i < opts.Count; i++)
                    {
                        double d = Math.Abs(Math.Log(opts[i].Ratio / want));
                        if (d < best) { best = d; pick = i; }
                    }
                }
                r.Option.SelectedIndex = pick;
                r.Job.Choice = pick;
            }

            private void Apply()
            {
                Settings.TargetRatio = (_target.Text ?? "").Trim();
                foreach (TreeNode g in _tree.Nodes)
                    foreach (TreeNode c in g.Nodes)
                    {
                        if (!(c.Tag is Job j)) continue;
                        j.On = c.Checked;
                    }
                foreach (var r in _rows)
                {
                    r.Job.On = r.On.Checked;
                    r.Job.Kind = Math.Max(0, r.Kind.SelectedIndex);
                    r.Job.Choice = Math.Max(0, r.Option.SelectedIndex);
                }
            }
        }
    }
}
