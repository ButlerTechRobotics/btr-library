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
            public double CanR;               // set at build: radius of the motor's body (m)
        }
        private sealed class BearingJob : Job { public LibraryItem Item; public Round Hole; public Flat Face; public IComponent2 Placed; }
        private sealed class ShaftJob : Job { public BearingJob A, B; public double LengthIn; public Flat EndFace; public GearAxis Axis; }
        /// <summary>Gears or pulleys+belt between two axes; the user picks one of the Choices.</summary>
        private sealed class PairJob : Job
        {
            public GearAxis A, B;
            public bool IsBelt;
            public List<string> Choices = new List<string>();
            public List<Func<List<IComponent2>, string>> Builders = new List<Func<List<IComponent2>, string>>();
            public List<double> Ratios = new List<double>();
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
                        Axis = new GearAxis { Center = c, MotorFace = face, O = c.O, A = c.A, Bore = Gears.BoreForMotor(motor), Label = motor.Name,
                                              Plates = { c.Comp } },
                        Ring = ring,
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
                    Axis = new GearAxis { O = a.Hole.O, A = a.Hole.A, Bore = Bore.Hex, Plates = { a.Hole.Comp, b.Hole.Comp } },
                    Text = $"1/2\" hex shaft, {Hardware.Fmt(len).Replace("in", "\"")} long",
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
                    var fits = new List<Tuple<GearItem, GearItem, double, double>>();   // gear A, gear B, ratio, gap off the plate (m)
                    int hit = 0;
                    foreach (var p in gears)
                    {
                        double ra = Gears.OuterR(p.Item1), rb = Gears.OuterR(p.Item2);
                        var gap = Room(a, ra, b, rb, axes, motors, holes, out string why);
                        if (gap < 0) { hit++; continue; }
                        fits.Add(Tuple.Create(p.Item1, p.Item2, (double)p.Item2.Teeth / p.Item1.Teeth, gap));
                    }
                    if (hit > 0) notes.Add($"{hit} gear pair(s) for {a.Label}–{b.Label} left out: they'd hit a plate edge, shaft, motor or spacer.");
                    if (fits.Count > 0)
                    {
                        var gj = new PairJob { A = a, B = b, Text = $"Gears, {a.Label} to {b.Label} ({d:0.###}\" apart)" };
                        foreach (var p in fits.OrderBy(f => f.Item3))
                        {
                            var g1 = p.Item1; var g2 = p.Item2; double gap = p.Item4;
                            gj.Choices.Add($"{p.Item3:0.00}:1   {g1.Teeth}T on {a.Label} + {g2.Teeth}T on {b.Label}" +
                                           (gap > 0 ? $"   ({gap / In:0.00}\" off the plate, clears the motor screws)" : ""));
                            gj.Ratios.Add(p.Item3);
                            gj.Builders.Add(added => Gears.Build(app, doc, g1, ax, g2, bx, added, gap));
                        }
                        gj.Choice = gj.Choices.Count - 1;      // biggest reduction, until a target ratio says otherwise
                        jobs.Add(gj);
                    }
                    gears = fits.Select(f => Tuple.Create(f.Item1, f.Item2)).ToList();

                    // Pulleys: pitch radius plus ~0.1" for the flange; same room checks as gears.
                    int beltHit = 0;
                    var belts = Belts.Options(pulleys, a.Bore, b.Bore, d)
                        .Where(o => { bool ok = Room(a, o.A.PitchRadiusM + 0.1 * In, b, o.B.PitchRadiusM + 0.1 * In, axes, motors, holes, out _) >= 0;
                                      if (!ok) beltHit++; return ok; }).ToList();
                    if (beltHit > 0) notes.Add($"{beltHit} pulley pair(s) for {a.Label}–{b.Label} left out: they'd hit a plate edge, shaft, motor or spacer.");
                    if (belts.Count > 0)
                    {
                        // Where gears also fit, gears are ticked and the belt isn't.
                        var bj = new PairJob { A = a, B = b, IsBelt = true, On = gears.Count == 0, Text = $"Belt, {a.Label} to {b.Label} ({d:0.###}\" apart)" };
                        foreach (var o in belts.OrderBy(o => (double)o.B.Teeth / o.A.Teeth))
                        {
                            double r = (double)o.B.Teeth / o.A.Teeth;
                            bj.Choices.Add($"{r:0.00}:1   " + o.Text(a.Label, b.Label));
                            bj.Ratios.Add(r);
                            bj.Builders.Add(added => Belts.Build(app, doc, o, ax, bx, added));
                        }
                        bj.Choice = bj.Choices.Count - 1;
                        jobs.Add(bj);
                    }
                }
            if (jobs.OfType<PairJob>().Any())
                notes.Add("Gears and belts: type a target ratio or tick one option per line. On a motor they're spaced off the plate; between two shafts they stay together but can still slide. Teeth aren't phased: turn a gear to mesh.");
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
            int done = 0, flipped = 0;
            using (Inserter.Undo(doc, "BTR Auto-assemble"))
            {
                foreach (var j in jobs.OfType<MotorJob>())
                    Try(() =>
                    {
                        var c = Inserter.AddComponents(app, doc, j.Item, "", 1)[0]; added.Add(c);
                        j.Axis.Placed = true;
                        var err = Motors.Mate(app, doc, c, j.Mount, out j.CanR);
                        MateLog.Write($"motor body: {j.CanR * 2 / In:0.00}\" across");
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
                        MateLog.Write("step: pair " + j.A.Label + "-" + j.B.Label + " choice " + j.Choice);
                        if (!j.A.Placed || !j.B.Placed) return $"{(j.IsBelt ? "belt" : "gears")} {j.A.Label}–{j.B.Label}: its shaft or motor wasn't built";
                        return j.Builders[Math.Max(0, Math.Min(j.Choice, j.Builders.Count - 1))](added);
                    });

                var bolts = jobs.OfType<ScrewJob>().Select(s => s.Bolt).ToList();
                MateLog.Write("step: bolts: " + bolts.Count);
                if (bolts.Count > 0) done += Fasteners.Build(app, doc, bolts, added, problems);
            }
            MateLog.Write("step: finish (end undo)");
            Inserter.Finish(doc, added);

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
            private readonly List<Tuple<PairJob, TreeNode>> _pairs = new List<Tuple<PairJob, TreeNode>>();
            private readonly TextBox _target = new TextBox();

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
                        _pairs.Add(Tuple.Create(j, jn));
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

                // Target ratio: picks the closest option on every gear/belt line. Remembered for next time.
                var ratioBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = (int)(34 * s), Padding = new Padding((int)(8 * s), 0, 0, 0), Visible = _pairs.Count > 0 };
                var rl = new Label { Text = "Target ratio", AutoSize = true, Margin = new Padding(0, (int)(7 * s), (int)(6 * s), 0), ForeColor = p.Ink2 };
                _target.Width = (int)(60 * s); _target.Text = Settings.TargetRatio;
                _target.BackColor = p.Field; _target.ForeColor = p.Ink; _target.BorderStyle = BorderStyle.FixedSingle;
                var rl2 = new Label { Text = ":1   (blank = biggest reduction)", AutoSize = true, Margin = new Padding((int)(2 * s), (int)(7 * s), 0, 0), ForeColor = p.Ink2 };
                ratioBar.Controls.Add(rl); ratioBar.Controls.Add(_target); ratioBar.Controls.Add(rl2);
                _target.TextChanged += (o, e) => PickRatios();
                PickRatios();

                var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = (int)(46 * s), Padding = new Padding((int)(8 * s)) };
                var build = new BtrButton("Build", BtnKind.Primary) { UiScale = s };
                var cancel = new BtrButton("Cancel") { UiScale = s };
                build.FitToText(); cancel.FitToText();
                build.Click += (o, e) => { Apply(); DialogResult = DialogResult.OK; };
                cancel.Click += (o, e) => DialogResult = DialogResult.Cancel;
                bar.Controls.Add(build); bar.Controls.Add(cancel);

                Controls.Add(_tree);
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

            private void PickRatios()
            {
                var txt = (_target.Text ?? "").Trim().Replace(":1", "").Trim();
                bool has = double.TryParse(txt, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double want) && want > 0;
                foreach (var pr in _pairs)
                {
                    var j = pr.Item1; if (j.Ratios.Count == 0) continue;
                    int pick = j.Ratios.Count - 1;
                    if (has)
                    {
                        double best = double.MaxValue;
                        for (int i = 0; i < j.Ratios.Count; i++)
                        {
                            double d = Math.Abs(Math.Log(j.Ratios[i] / want));
                            if (d < best) { best = d; pick = i; }
                        }
                    }
                    foreach (TreeNode o in pr.Item2.Nodes) if (o.Tag is int k) o.Checked = k == pick;
                }
            }

            private void Apply()
            {
                Settings.TargetRatio = (_target.Text ?? "").Trim();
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
