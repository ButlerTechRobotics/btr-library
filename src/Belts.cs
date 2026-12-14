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
        public string Text(string la, string lb) =>
            $"{A.Teeth}T on {la} + {B.Teeth}T on {lb}, {BeltTeeth}T {A.Profile} {A.WidthMm}mm belt ({(double)B.Teeth / A.Teeth:0.##}:1)";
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

        /// <summary>Puts both pulleys on (in one plane) and a belt around them at the real distance between the axes.</summary>
        public static string Build(ISldWorks app, IModelDoc2 doc, BeltOption o, GearAxis a, GearAxis b, List<IComponent2> added)
        {
            string err = Gears.PlacePair(app, doc, o.A.Item, a, o.B.Item, b, added, out var ga, out var gb);

            double c = Gears.Distance(a, b) * In;
            var path = Hardware.Belt(app, o.A.Profile, o.A.WidthMm, o.BeltTeeth, $"{o.A.Teeth}T-{o.B.Teeth}T", o.A.PitchRadiusM, o.B.PitchRadiusM, c);
            var belt = Inserter.AddFile(app, doc, path, "", 1)[0]; added.Add(belt);
            var bg = Geo.Collect(app, belt);

            // Belt's inner arcs: the smaller-radius one goes round the smaller pulley.
            var arcs = bg.Rounds.Where(r => r.Concave).OrderBy(r => r.R).ToList();
            if (arcs.Count < 2) return err ?? "the belt has no inner arcs to mate";
            bool aSmaller = o.A.Teeth <= o.B.Teeth;
            var arcA = aSmaller ? arcs[0] : arcs[arcs.Count - 1];
            var arcB = aSmaller ? arcs[arcs.Count - 1] : arcs[0];

            var ra = Hub(ga, a); var rb = Hub(gb, b);
            if (ra == null || rb == null) return err ?? "the pulleys have no round face to centre the belt on";
            if (!Mater.Concentric(doc, ra, arcA.Ctx)) return err ?? "the belt's first concentric mate failed";
            if (!Mater.Concentric(doc, rb, arcB.Ctx)) return err ?? "the belt's second concentric mate failed";

            // Flush with the pulleys' outer faces, so it sits in their plane.
            doc.EditRebuild3();
            bg = Geo.Collect(app, belt);
            var pf = Gears.SideFace(ga, a.A); var bf = Gears.SideFace(bg, a.A);
            if (pf != null && bf != null) Mater.Coincident(doc, pf.Ctx, bf.Ctx, swMateAlign_e.swMateAlignALIGNED);
            return err;
        }

        /// <summary>A round face on the axis to centre the belt on: the mount's middle hole, or the pulley's flange.</summary>
        private static object Hub(CompGeo g, GearAxis ax)
        {
            if (ax.Center != null) return ax.Center.Ctx;
            // Pulley flange: its biggest outside round face (on the pulley's axis).
            var r = g.Rounds.Where(x => !x.Concave).OrderByDescending(x => x.R).FirstOrDefault();
            return r?.Ctx;
        }
    }
}
