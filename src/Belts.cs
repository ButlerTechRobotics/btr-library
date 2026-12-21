using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace BtrLibrary
{
    internal enum BeltProfile { HTD5, GT2 }

    /// <summary>A timing-belt pulley from the library.</summary>
    internal sealed class PulleyItem
    {
        public LibraryItem Item;
        public int Teeth;
        public BeltProfile Profile;
        public int WidthMm;
        public Bore Bore;
        public double PitchRadiusM => Teeth * Belts.PitchMm(Profile) / Math.PI / 2 / 1000;
    }

    /// <summary>A pulley pair plus the stock belt that fits the distance between them.</summary>
    internal sealed class BeltOption
    {
        public PulleyItem A, B;
        public int BeltTeeth;
        public double NominalCIn;     // C-C the belt is made for
        public double Gap;            // m off the motor plate (clears the motor screw heads); set by the planner
        public string Text(string la, string lb) =>
            $"{A.Teeth}T on {la} + {B.Teeth}T on {lb}, {BeltTeeth}T {A.Profile} {A.WidthMm}mm belt";
    }

    /// <summary>
    /// Pulleys and belts between two parallel axes. A belt's pitch length for pulleys of pitch radius r1, r2 at
    /// centre distance C is 2·C·cos φ + π(r1+r2) + 2φ(r2−r1), with sin φ = (r2−r1)/C. Stock belts come in whole teeth
    /// (5-tooth steps here), so the distance picks which pulley pairs and belt work.
    /// </summary>
    internal static class Belts
    {
        private const double In = 0.0254;
        public const int BeltStep = 5;                 // stock belts: multiples of 5 teeth
        public const double LooseIn = 0.005, TightIn = 0.020;   // measured C may be this much under / over the belt's C

        public static double PitchMm(BeltProfile p) => p == BeltProfile.HTD5 ? 5 : 3;

        public static List<PulleyItem> All(IEnumerable<LibraryItem> items)
        {
            var list = new List<PulleyItem>();
            foreach (var it in items)
            {
                var cat = (it.Category ?? "").ToLowerInvariant();
                if (!cat.Contains("pulley")) continue;
                var name = it.Name;
                var t = Regex.Match(name, @"^(\d+)T", RegexOptions.IgnoreCase);
                var w = Regex.Match(cat + " " + (it.Description ?? ""), @"(\d+)\s*mm wide", RegexOptions.IgnoreCase);
                if (!t.Success) continue;
                var p = cat.Contains("htd5") || name.Contains("HTD5") ? BeltProfile.HTD5 : cat.Contains("gt2") || name.Contains("GT2") ? BeltProfile.GT2 : (BeltProfile?)null;
                if (p == null) continue;
                var n = name.ToLowerInvariant();
                Bore? bore = n.Contains("1/2\" hex") || n.Contains("1/2 hex") ? Bore.Hex
                           : n.Contains("splinexs") ? Bore.SplineXS
                           : n.Contains("falcon") ? Bore.Falcon
                           : n.Contains("8mm key") ? Bore.Key8mm : (Bore?)null;
                if (bore == null) continue;
                var pi = new PulleyItem { Item = it, Teeth = int.Parse(t.Groups[1].Value), Profile = p.Value, WidthMm = w.Success ? int.Parse(w.Groups[1].Value) : 9, Bore = bore.Value };
                if (list.Any(x => x.Teeth == pi.Teeth && x.Profile == pi.Profile && x.WidthMm == pi.WidthMm && x.Bore == pi.Bore)) continue;
                list.Add(pi);
            }
            return list;
        }

        /// <summary>Belt pitch length (m) for pitch radii r1, r2 (m) at centre distance c (m).</summary>
        public static double Length(double r1, double r2, double c)
        {
            double s = (r2 - r1) / c;
            if (Math.Abs(s) >= 1) return double.NaN;
            double phi = Math.Asin(s);
            return 2 * c * Math.Cos(phi) + Math.PI * (r1 + r2) + 2 * phi * (r2 - r1);
        }

        /// <summary>Centre distance (m) a belt of pitch length <paramref name="len"/> needs.</summary>
        public static double CenterFor(double r1, double r2, double len)
        {
            double lo = Math.Abs(r2 - r1) * 1.0001 + 1e-6, hi = len / 2;
            if (!(Length(r1, r2, lo) < len)) return double.NaN;
            for (int i = 0; i < 80; i++)
            {
                double mid = (lo + hi) / 2;
                if (Length(r1, r2, mid) < len) lo = mid; else hi = mid;
            }
            return (lo + hi) / 2;
        }

        /// <summary>Every pulley pair (bores to suit each axis) with a stock belt that fits at <paramref name="cIn"/>.</summary>
        public static List<BeltOption> Options(List<PulleyItem> all, Bore boreA, Bore boreB, double cIn)
        {
            var result = new List<BeltOption>();
            foreach (int width in new[] { 9, 15 })
            {
                foreach (var a in all.Where(x => x.Bore == boreA && x.WidthMm == width))
                    foreach (var b in all.Where(x => x.Bore == boreB && x.WidthMm == width && x.Profile == a.Profile))
                    {
                        // Flanges (about pitch radius + 0.1") clear each other, and the belt wraps 100°+ of the small pulley.
                        if (!Chains.Fits(a.PitchRadiusM + 0.1 * In, b.PitchRadiusM + 0.1 * In, a.PitchRadiusM, b.PitchRadiusM, cIn * In, 0.03 * In, 100)) continue;
                        double pitch = PitchMm(a.Profile) / 1000;
                        double teeth = Length(a.PitchRadiusM, b.PitchRadiusM, cIn * In) / pitch;
                        if (double.IsNaN(teeth)) continue;
                        // Nearest stock belts either side; keep the one whose C fits.
                        foreach (int bt in new[] { (int)Math.Floor(teeth / BeltStep) * BeltStep, (int)Math.Ceiling(teeth / BeltStep) * BeltStep }.Distinct())
                        {
                            if (bt < 30) continue;
                            double c = CenterFor(a.PitchRadiusM, b.PitchRadiusM, bt * pitch) / In;
                            double diff = cIn - c;                  // >0: belt is a bit tight, <0: loose
                            if (double.IsNaN(c) || diff < -LooseIn || diff > TightIn) continue;
                            result.Add(new BeltOption { A = a, B = b, BeltTeeth = bt, NominalCIn = c });
                        }
                    }
                if (result.Count > 0) break;                        // 9 mm if it works, else 15 mm
            }
            return result.OrderBy(o => o.A.Profile).ThenBy(o => o.A.Teeth).ThenBy(o => o.B.Teeth).ToList();
        }

        /// <summary>
        /// Puts both pulleys on, lined up by their grooves, spaced off the motor plate, and a belt in the grooves at the
        /// real distance between the axes.
        /// </summary>
        public static string Build(ISldWorks app, IModelDoc2 doc, BeltOption o, GearAxis a, GearAxis b, List<IComponent2> added)
        {
            double w = o.A.WidthMm / 1000.0;
            Flat Floor(CompGeo g) => Groove(g, a.A, w)?.Item1;
            string err = Gears.PlacePair(app, doc, o.A.Item, a, o.B.Item, b, added, out var ga, out var gb, o.Gap, Floor);

            double c = Gears.Distance(a, b) * In;
            var path = Hardware.Belt(app, o.A.Profile, o.A.WidthMm, o.BeltTeeth, $"{o.A.Teeth}T-{o.B.Teeth}T", o.A.PitchRadiusM, o.B.PitchRadiusM, c);
            var belt = Inserter.AddFile(app, doc, path, "", 1)[0]; added.Add(belt);
            return MateLoop(app, doc, belt, a, b, ga, gb, o.A.Teeth <= o.B.Teeth, (bg, pa) =>
            {
                // Belt's face looking back along the axis, onto the groove's floor face (the flange it rests against).
                var groove = Groove(pa, a.A, w);
                var bf = bg.Flats.Where(f => V.Dot(f.N, a.A) < -0.999).OrderBy(f => V.Dot(f.P, a.A)).FirstOrDefault();
                if (groove == null || bf == null) return "belt on, but the pulley's groove wasn't found (slide the belt into place)";
                return Mater.Coincident(doc, groove.Item1.Ctx, bf.Ctx, swMateAlign_e.swMateAlignANTI_ALIGNED) ? null : "belt on, but its groove mate failed";
            }) ?? err;
        }

        /// <summary>A pulley's groove: the two flange faces that look at each other, at least a belt width apart.
        /// The narrowest pair the belt fits between, up to 8 mm wider: WCP's 16T GT2 SplineXS pulley (WCP-1178) has a
        /// 15 mm groove for a 9 mm belt, the 36T hex one (WCP-0663) 10.7 mm. The old ±2.5 mm window missed the 16T, so the
        /// driven pulley wasn't lined up and the belt wasn't seated (2026-12-16).</summary>
        internal static Tuple<Flat, Flat> Groove(CompGeo g, double[] axis, double widthM)
        {
            var lo = g.Flats.Where(f => V.Dot(f.N, axis) > 0.999).ToList();
            var hi = g.Flats.Where(f => V.Dot(f.N, axis) < -0.999).ToList();
            Tuple<Flat, Flat> best = null; double bestS = double.MaxValue;
            foreach (var f1 in lo)
                foreach (var f2 in hi)
                {
                    double s = V.Dot(V.Sub(f2.P, f1.P), axis);
                    if (s < widthM - 0.0001 || s > widthM + 0.008) continue;
                    if (s < bestS) { bestS = s; best = Tuple.Create(f1, f2); }
                }
            return best;
        }

        /// <summary>
        /// Shared by belts and chains: the loop's inner arcs concentric with each axis (smaller arc on the smaller
        /// wheel), then <paramref name="seat"/> mates it into the wheel's plane (after a rebuild, with fresh geometry).
        /// </summary>
        internal static string MateLoop(ISldWorks app, IModelDoc2 doc, IComponent2 loop, GearAxis a, GearAxis b, CompGeo ga, CompGeo gb,
                                        bool aSmaller, Func<CompGeo, CompGeo, string> seat)
        {
            var bg = Geo.Collect(app, loop);
            var arcs = bg.Rounds.Where(r => r.Concave).OrderBy(r => r.R).ToList();
            if (arcs.Count < 2) return "the loop has no inner arcs to mate";
            var arcA = aSmaller ? arcs[0] : arcs[arcs.Count - 1];
            var arcB = aSmaller ? arcs[arcs.Count - 1] : arcs[0];

            var ra = Hub(ga, a); var rb = Hub(gb, b);
            if (ra == null || rb == null) return "no round face on the wheels to centre the loop on";
            if (!Mater.Concentric(doc, ra, arcA.Ctx)) return "the loop's first concentric mate failed";
            if (!Mater.Concentric(doc, rb, arcB.Ctx)) return "the loop's second concentric mate failed";

            doc.EditRebuild3();
            var wheel = ga.Comp != null ? Geo.Collect(app, ga.Comp) : ga;     // where wheel A is now
            return seat(Geo.Collect(app, loop), wheel);
        }

        /// <summary>A round face on the axis to centre the belt on: the motor plate's middle hole, a shaft's bearing hole, else the wheel.</summary>
        private static object Hub(CompGeo g, GearAxis ax)
        {
            // Something on the axis that doesn't turn: the loop is a rigid part held by both arcs, so centring it on a
            // wheel's face locked that wheel (the hex shaft wouldn't turn, 2026-12-16). Plate holes don't spin.
            if (ax.Center != null) return ax.Center.Ctx;
            if (ax.Hole != null) return ax.Hole.Ctx;
            return Geo.MainAxis(g)?.Ctx;
        }
    }
}
