using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace BtrLibrary
{
    /// <summary>A 20DP spur gear from the library.</summary>
    internal sealed class GearItem
    {
        public LibraryItem Item;
        public int Teeth;
        public int CdTeeth;      // teeth to use for centre distance (WCP's small pinions are cut for e.g. "10t Center Distance")
        public override string ToString() => Teeth + "T";
    }

    internal enum Bore { Hex, SplineXS, Falcon, Key8mm }

    /// <summary>Where a gear goes: a hex shaft (mated by its flats) or a motor (concentric with the mount's middle hole).</summary>
    internal sealed class GearAxis
    {
        public Hex ShaftHex;     // hex shaft: set once the shaft exists
        public Round Center;     // motor: the plate's middle hole
        public Flat MotorFace;   // motor: the plate face the motor sits on
        public List<IComponent2> Plates = new List<IComponent2>();   // the plate(s) it goes through
        public double FlangeClear;   // set at build: a bearing flange inside the motor plate, gears must clear it (m)
        public double[] O, A;
        public Bore Bore = Bore.Hex;
        public string Label;
        public bool Placed;      // its shaft/motor has been put in
    }

    /// <summary>
    /// Gears between two parallel axes. For 20DP, centre distance = (N1 + N2) / 40 inches, so the distance between
    /// two shafts says which tooth-count pairs fit; the library says which of those exist.
    /// </summary>
    internal static class Gears
    {
        public const double DP = 20;
        private const double In = 0.0254;
        public const double TeethTol = 0.15;   // WCP adds ~0.003" to C-C (0.12 teeth); more than this isn't a mesh

        public static List<GearItem> Family(IEnumerable<LibraryItem> items, Bore bore)
        {
            Func<LibraryItem, bool> ok;
            switch (bore)
            {
                case Bore.SplineXS: ok = i => Cat(i).Contains("20dp") && Cat(i).Contains("splinexs"); break;
                case Bore.Falcon: ok = i => Cat(i).Contains("motor bore") && i.Name.ToLowerInvariant().Contains("falcon"); break;
                case Bore.Key8mm: ok = i => Cat(i).Contains("motor bore") && i.Name.ToLowerInvariant().Contains("8mm key"); break;
                default: ok = i => Cat(i).Contains("20dp") && Cat(i).Contains("hex bore") && !Cat(i).Contains("3-8"); break;
            }

            var list = new List<GearItem>();
            foreach (var it in items.Where(ok)
                                    // Aluminum first (lighter), then plain before pocketed/MotionX, wide before thin.
                                    .OrderBy(i => Cat(i).Contains("aluminum") ? 0 : 1)
                                    .ThenBy(i => i.Name.Contains("MotionX") ? 2 : i.Name.Contains("Pocketed") ? 1 : 0)
                                    .ThenBy(i => i.Name.Contains("Thin") ? 1 : 0))
            {
                var m = Regex.Match(it.Name, @"^(\d+)T", RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                int n = int.Parse(m.Groups[1].Value);
                var cd = Regex.Match(it.Description ?? "", @"(\d+)t center distance", RegexOptions.IgnoreCase);
                int cdn = cd.Success ? int.Parse(cd.Groups[1].Value) : n;
                if (list.Any(g => g.Teeth == n && g.CdTeeth == cdn)) continue;
                list.Add(new GearItem { Item = it, Teeth = n, CdTeeth = cdn });
            }
            return list.OrderBy(g => g.Teeth).ToList();
        }

        private static string Cat(LibraryItem i) => (i.Category ?? "").ToLowerInvariant().Replace("/", " ").Replace("  ", " ");

        public static Bore BoreForMotor(LibraryItem motor)
        {
            var t = (motor.SearchText ?? motor.Name).ToLowerInvariant();
            if (t.Contains("kraken")) return Bore.SplineXS;
            if (t.Contains("falcon")) return Bore.Falcon;
            return Bore.Key8mm;                      // NEO / Vortex: 8 mm keyed
        }

        /// <summary>Every (gear on A, gear on B) the library has that meshes at distance <paramref name="cIn"/>.</summary>
        public static List<Tuple<GearItem, GearItem>> Pairs(List<GearItem> a, List<GearItem> b, double cIn)
        {
            double sum = cIn * 2 * DP;
            var list = new List<Tuple<GearItem, GearItem>>();
            foreach (var x in a)
                foreach (var y in b)
                    if (Math.Abs(x.CdTeeth + y.CdTeeth - sum) <= TeethTol) list.Add(Tuple.Create(x, y));
            return list.OrderBy(p => p.Item1.Teeth).ToList();
        }

        public static double Distance(GearAxis a, GearAxis b) => V.DistToAxis(b.O, a.O, a.A) / In;
        public static bool Parallel(GearAxis a, GearAxis b) => Math.Abs(V.Dot(a.A, b.A)) > 0.9995;

        /// <summary>Puts both gears on and keeps them in one plane (they still slide together along the shafts).</summary>
        public static string Build(ISldWorks app, IModelDoc2 doc, GearItem ga, GearAxis a, GearItem gb, GearAxis b, List<IComponent2> added,
                                   double gap = 0) =>
            PlacePair(app, doc, ga.Item, a, gb.Item, b, added, out _, out _, gap);

        /// <summary>Outside radius of a 20DP gear (m); WCP's small pinions are cut to their centre-distance size.</summary>
        public static double OuterR(GearItem g) => (g.CdTeeth + 2) / (2 * DP) * In;

        /// <summary>
        /// Puts one part on each axis (gears, pulleys, sprockets) and keeps them in one plane: the face of each that is
        /// furthest along the axis, flush with each other. They still slide together along the shafts.
        /// </summary>
        public static string PlacePair(ISldWorks app, IModelDoc2 doc, LibraryItem ia, GearAxis a, LibraryItem ib, GearAxis b,
                                       List<IComponent2> added, out CompGeo geoA, out CompGeo geoB, double gap = 0,
                                       Func<CompGeo, Flat> planeFace = null)
        {
            var ca = Inserter.AddComponents(app, doc, ia, "", 1)[0]; added.Add(ca);
            string err = OnAxis(app, doc, ca, a, out geoA);
            var cb = Inserter.AddComponents(app, doc, ib, "", 1)[0]; added.Add(cb);
            err = OnAxis(app, doc, cb, b, out geoB) ?? err;

            // The mates moved them: read their faces again where they are now.
            MateLog.Write("step: gears: rebuild after hex mates");
            doc.EditRebuild3();
            geoA = Geo.Collect(app, ca); geoB = Geo.Collect(app, cb);
            // The faces that must line up: for gears the end faces; for pulleys/sprockets the caller picks (groove or
            // tooth plate), because a hub on one side would otherwise put the belt or chain on a slant.
            var fa = planeFace != null ? planeFace(geoA) : SideFace(geoA, a.A);
            var fb = planeFace != null ? planeFace(geoB) : SideFace(geoB, a.A);
            if (fa != null && fb != null && !Mater.Coincident(doc, fa.Ctx, fb.Ctx, swMateAlign_e.swMateAlignALIGNED))
                err = err ?? "they aren't held in one plane";

            // Axial position: on a motor, the pinion sits just inside the motor plate (1/16" off its inner face), which
            // takes the gear on the other axis with it. On two shafts there's no obvious spot, so they're left to slide.
            if (err == null && a.Center != null)
            {
                MateLog.Write("step: gears: space pinion off the plate");
                err = NearPlate(app, doc, ca, a, Math.Max(PlateGap, Math.Max(gap, b.FlangeClear)));
            }
            return err;
        }

        private const double PlateGap = 0.0625 * In;

        /// <summary>Distance mate from the motor plate's inner face (the mount hole's end away from the motor) to the
        /// pinion face that looks at it; checks which side it landed on and flips it if needed.</summary>
        private static string NearPlate(ISldWorks app, IModelDoc2 doc, IComponent2 gear, GearAxis ax, double gapM)
        {
            var hole = ax.Center;
            if (hole.Ends.Count < 2 || ax.MotorFace == null) return null;
            // Inner face: the hole's end that isn't the face the motor sits on. Its outward normal points into the gearbox.
            var inner = hole.Ends.OrderBy(e => V.Dot(e.N, ax.MotorFace.N)).First();
            if (V.Dot(inner.N, ax.MotorFace.N) > -0.99) return null;

            for (int attempt = 0; attempt < 2; attempt++)
            {
                MateLog.Write("step: pinion: read faces (attempt " + attempt + ")");
                var g = Geo.Collect(app, gear);
                // The part's outermost face toward the plate (a pulley's or sprocket's hub, if it has one): the one
                // furthest back along the plate's normal. Not the nearest face where it happens to sit now: on a
                // pulley that was the flange, the hub then went through the plate and both tries failed (2026-12-15).
                var face = g.Flats.Where(f => V.Dot(f.N, inner.N) < -0.999)
                                  .OrderBy(f => V.Dot(f.P, inner.N)).FirstOrDefault();
                if (face == null) return "pinion on, but no flat face on it to space it off the plate";
                MateLog.Write("step: pinion: distance mate " + (gapM / In).ToString("0.000") + "in");
                var mate = Mater.Distance(doc, inner.Ctx, face.Ctx, gapM, attempt == 1);
                if (mate == null) return "pinion on, but its spacing mate failed (slide it into place)";
                MateLog.Write("step: pinion: rebuild + check side");
                doc.EditRebuild3();
                var now = Geo.Collect(app, gear).Flats.Where(f => V.Dot(f.N, inner.N) < -0.999)
                              .Select(f => V.Dot(V.Sub(f.P, inner.P), inner.N)).DefaultIfEmpty(-1).Min();
                if (now > gapM * 0.5) return null;              // every face on the gearbox side of the plate: right
                MateLog.Write("step: pinion: wrong side, deleting the mate");
                Mater.Delete(doc, mate);                         // it went through the plate: try the other way
            }
            return "pinion on, but it landed on the wrong side of the plate (slide it into place)";
        }

        private static string OnAxis(ISldWorks app, IModelDoc2 doc, IComponent2 gear, GearAxis ax, out CompGeo g)
        {
            g = Geo.Collect(app, gear);
            if (ax.ShaftHex != null) return Mater.OnHex(doc, g, ax.ShaftHex);
            if (ax.Center != null)
            {
                // Motor pinion: a round face in its bore, concentric with the mount's middle hole.
                var bore = g.Rounds.Where(r => r.Concave && r.R > 0.0015 && r.R < 0.006).OrderBy(r => r.R).FirstOrDefault()
                        ?? g.Rounds.Where(r => r.R > 0.0015 && r.R < 0.006).OrderBy(r => r.R).FirstOrDefault();
                if (bore == null) return "no round face in the motor part's bore to centre it on";
                return Mater.Concentric(doc, ax.Center.Ctx, bore.Ctx) ? null : "the concentric mate on the motor failed";
            }
            return "no shaft to put the gear on";
        }

        /// <summary>
        /// Two parallel faces square to <paramref name="axis"/>, the first at s1 and the second at s2 &gt; s1 (positions along
        /// the axis), with s2 − s1 closest to <paramref name="want"/> (within <paramref name="tol"/>). <paramref name="facingIn"/>
        /// true: the faces look at each other (empty space between them, e.g. a pulley's groove between its flanges);
        /// false: they look away from each other (material between, e.g. a sprocket's tooth plate).
        /// </summary>
        internal static Tuple<Flat, Flat> FacePair(CompGeo g, double[] axis, double want, double tol, bool facingIn)
        {
            var lo = g.Flats.Where(f => V.Dot(f.N, axis) * (facingIn ? 1 : -1) > 0.999).ToList();
            var hi = g.Flats.Where(f => V.Dot(f.N, axis) * (facingIn ? 1 : -1) < -0.999).ToList();
            Tuple<Flat, Flat> best = null; double bestD = double.MaxValue;
            foreach (var f1 in lo)
                foreach (var f2 in hi)
                {
                    double s = V.Dot(V.Sub(f2.P, f1.P), axis);
                    if (s <= 1e-5) continue;
                    double d = Math.Abs(s - want);
                    if (d <= tol && d < bestD) { bestD = d; best = Tuple.Create(f1, f2); }
                }
            return best;
        }

        internal static Flat SideFace(CompGeo g, double[] axis)
        {
            Flat best = null; double bestP = double.MinValue;
            foreach (var f in g.Flats)
            {
                if (V.Dot(f.N, axis) < 0.999) continue;
                double p = V.Dot(f.P, axis);
                if (p > bestP) { bestP = p; best = f; }
            }
            return best;
        }
    }
}
