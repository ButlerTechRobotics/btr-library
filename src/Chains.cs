using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace BtrLibrary
{
    /// <summary>A roller chain size (ANSI), inches.</summary>
    internal sealed class ChainSize
    {
        public string Name;
        public double PitchIn, PlateHeightIn, PlateThickIn, ToothIn;   // ToothIn: nominal sprocket tooth thickness

        public static readonly ChainSize C25 = new ChainSize { Name = "#25", PitchIn = 0.25, PlateHeightIn = 0.237, PlateThickIn = 0.030, ToothIn = 0.110 };
        public static readonly ChainSize C35 = new ChainSize { Name = "#35", PitchIn = 0.375, PlateHeightIn = 0.354, PlateThickIn = 0.050, ToothIn = 0.168 };
    }

    /// <summary>A sprocket from the library.</summary>
    internal sealed class SprocketItem
    {
        public LibraryItem Item;
        public int Teeth;
        public ChainSize Size;
        public Bore Bore;
        /// <summary>Pitch radius (m): p / (2 sin(180°/N)).</summary>
        public double PitchRadiusM => Size.PitchIn * 0.0254 / (2 * Math.Sin(Math.PI / Teeth));
        /// <summary>Outside radius (m), tooth tips: p·(0.6 + cot(180°/N))/2.</summary>
        public double OuterRadiusM => Size.PitchIn * 0.0254 * (0.6 + 1 / Math.Tan(Math.PI / Teeth)) / 2;
    }

    /// <summary>A sprocket pair plus the chain (whole links) that fits the distance between them.</summary>
    internal sealed class ChainOption
    {
        public SprocketItem A, B;
        public int Links;
        public double NominalCIn;
        public double Gap;            // m off the motor plate, set by the planner
        public string Text(string la, string lb) =>
            $"{A.Teeth}T on {la} + {B.Teeth}T on {lb}, {A.Size.Name} chain, {Links} links" + (Links % 2 == 1 ? " (needs a half link)" : "");
    }

    /// <summary>
    /// Sprockets and chain between two parallel axes. A chain's length in pitches is worked out like a belt's, from
    /// the sprockets' pitch radii (Belts.Length / Belts.CenterFor), and must be a whole number of links; an odd count
    /// needs a half link. The measured centre distance may be up to 0.005" short of or 0.020" past the chain's.
    /// </summary>
    internal static class Chains
    {
        private const double In = 0.0254;

        public static List<SprocketItem> All(IEnumerable<LibraryItem> items)
        {
            var list = new List<SprocketItem>();
            foreach (var it in items)
            {
                var cat = (it.Category ?? "").ToLowerInvariant();
                if (!cat.Contains("sprocket")) continue;
                var size = cat.Contains("#35") ? ChainSize.C35 : cat.Contains("#25") ? ChainSize.C25 : null;
                var t = Regex.Match(it.Name, @"^(\d+)T", RegexOptions.IgnoreCase);
                if (size == null || !t.Success) continue;
                var n = it.Name.ToLowerInvariant();
                // SplineXL plate sprockets need a hub to go on a shaft: not offered.
                Bore? bore = n.Contains("1/2\" hex") || n.Contains("1/2\" rounded hex") ? Bore.Hex
                           : n.Contains("splinexs") ? Bore.SplineXS
                           : n.Contains("falcon") ? Bore.Falcon
                           : n.Contains("8mm key") ? Bore.Key8mm : (Bore?)null;
                if (bore == null) continue;
                var si = new SprocketItem { Item = it, Teeth = int.Parse(t.Groups[1].Value), Size = size, Bore = bore.Value };
                // One per teeth/size/bore; prefer aluminum (lighter), then the first listed.
                var dup = list.FirstOrDefault(x => x.Teeth == si.Teeth && x.Size == si.Size && x.Bore == si.Bore);
                if (dup != null)
                {
                    if (n.Contains("aluminum") && !dup.Item.Name.ToLowerInvariant().Contains("aluminum")) list[list.IndexOf(dup)] = si;
                    continue;
                }
                list.Add(si);
            }
            return list;
        }

        /// <summary>Every sprocket pair (bores to suit each axis) with a whole-link chain that fits at <paramref name="cIn"/>.</summary>
        public static List<ChainOption> Options(List<SprocketItem> all, Bore boreA, Bore boreB, double cIn)
        {
            var result = new List<ChainOption>();
            foreach (var a in all.Where(x => x.Bore == boreA))
                foreach (var b in all.Where(x => x.Bore == boreB && x.Size == a.Size))
                {
                    // Physically possible: the sprockets' teeth clear each other by 0.05", and the chain wraps at least
                    // 120° of the small one. Without this, 10T + 36T at 1.5" (overlapping sprockets) was offered.
                    if (!Fits(a.OuterRadiusM, b.OuterRadiusM, a.PitchRadiusM, b.PitchRadiusM, cIn * In, 0.05 * In, 120)) continue;
                    double p = a.Size.PitchIn * In;
                    double links = Belts.Length(a.PitchRadiusM, b.PitchRadiusM, cIn * In) / p;
                    if (double.IsNaN(links)) continue;
                    ChainOption best = null;
                    foreach (int n in new[] { (int)Math.Floor(links), (int)Math.Ceiling(links) }.Distinct())
                    {
                        if (n < 16) continue;
                        double c = Belts.CenterFor(a.PitchRadiusM, b.PitchRadiusM, n * p) / In;
                        double diff = cIn - c;
                        if (double.IsNaN(c) || diff < -Belts.LooseIn || diff > Belts.TightIn) continue;
                        var o = new ChainOption { A = a, B = b, Links = n, NominalCIn = c };
                        if (best == null || best.Links % 2 == 1 && n % 2 == 0) best = o;   // even (no half link) first
                    }
                    if (best != null) result.Add(best);
                }
            return result;
        }

        /// <summary>
        /// Two wheels at centre distance <paramref name="c"/> (m) clear each other by <paramref name="clear"/> (outside radii
        /// <paramref name="o1"/>, <paramref name="o2"/>), and the loop wraps at least <paramref name="minWrapDeg"/> of the
        /// smaller one (pitch radii <paramref name="r1"/>, <paramref name="r2"/>): wrap = 180° − 2·asin(|r2 − r1| / C).
        /// </summary>
        public static bool Fits(double o1, double o2, double r1, double r2, double c, double clear, double minWrapDeg)
        {
            if (c < o1 + o2 + clear) return false;
            double s = Math.Abs(r2 - r1) / c;
            if (s >= 1) return false;
            return (Math.PI - 2 * Math.Asin(s)) * 180 / Math.PI >= minWrapDeg;
        }

        /// <summary>
        /// Puts both sprockets on, lined up by their tooth plates, spaced off the motor plate, and a chain whose two
        /// bands of side plates sit either side of the teeth.
        /// </summary>
        public static string Build(ISldWorks app, IModelDoc2 doc, ChainOption o, GearAxis a, GearAxis b, List<IComponent2> added)
        {
            double tooth = o.A.Size.ToothIn * In;
            Flat Plate(CompGeo g) => TeethPlate(g, a.A, tooth)?.Item1;
            string err = Gears.PlacePair(app, doc, o.A.Item, a, o.B.Item, b, added, out var ga, out var gb, o.Gap, Plate);

            // The chain's bands go either side of the real tooth plate, so measure it.
            var tp = TeethPlate(ga, a.A, tooth);
            double gap = tp != null ? V.Dot(V.Sub(tp.Item2.P, tp.Item1.P), a.A) : tooth;
            double c = Gears.Distance(a, b) * In;
            var path = Hardware.Chain(app, o.A.Size, o.Links, $"{o.A.Teeth}T-{o.B.Teeth}T", o.A.PitchRadiusM, o.B.PitchRadiusM, c, gap);
            var chain = Inserter.AddFile(app, doc, path, "", 1)[0]; added.Add(chain);
            return Belts.MateLoop(app, doc, chain, a, b, ga, gb, o.A.Teeth <= o.B.Teeth, (cg, sa) =>
            {
                var plate = TeethPlate(sa, a.A, tooth);
                // The chain's inner face that looks along +axis (top of the lower band) onto the tooth plate's lower face.
                var band = Gears.FacePair(cg, a.A, gap, 0.0005, facingIn: true);
                if (plate == null || band == null) return "chain on, but the sprocket's teeth weren't found (slide the chain into place)";
                return Mater.Coincident(doc, plate.Item1.Ctx, band.Item1.Ctx, swMateAlign_e.swMateAlignANTI_ALIGNED) ? null : "chain on, but its mate onto the teeth failed";
            }) ?? err;
        }

        /// <summary>A sprocket's tooth plate: two faces looking away from each other about a tooth thickness apart.</summary>
        internal static Tuple<Flat, Flat> TeethPlate(CompGeo g, double[] axis, double toothM) =>
            Gears.FacePair(g, axis, toothM, 0.03 * In, facingIn: false);
    }
}
