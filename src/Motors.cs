using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace BtrLibrary
{
    /// <summary>Which motors fit which bolt circle. Matched against library part names.</summary>
    internal sealed class MotorKind
    {
        public string Name;
        public string[] Keys;       // all must appear in the library item's name/search text
        public string[] Not = new string[0];
        public double CircleIn;     // bolt-circle diameter

        public static readonly MotorKind[] All =
        {
            new MotorKind { Name = "Kraken X60",  Keys = new[] { "kraken", "x60" },  CircleIn = 2.0 },
            new MotorKind { Name = "Kraken X44",  Keys = new[] { "kraken", "x44" },  CircleIn = 1.375 },
            new MotorKind { Name = "Falcon 500",  Keys = new[] { "falcon" },          CircleIn = 2.0 },
            new MotorKind { Name = "NEO Vortex",  Keys = new[] { "vortex" },          CircleIn = 2.0 },
            new MotorKind { Name = "NEO",         Keys = new[] { "neo" }, Not = new[] { "vortex", "550" }, CircleIn = 2.0 },
            new MotorKind { Name = "NEO 550",     Keys = new[] { "neo", "550" },      CircleIn = 0.984 },   // 25 mm
            new MotorKind { Name = "Minion",      Keys = new[] { "minion" },          CircleIn = 1.375 },
        };

        public bool Matches(LibraryItem i)
        {
            var t = i.SearchText ?? i.Name.ToLowerInvariant();
            return Keys.All(t.Contains) && !Not.Any(t.Contains);
        }
    }

    /// <summary>A motor mount picked by the user: middle hole + one bolt hole of its circle.</summary>
    internal sealed class MotorMount
    {
        public Round Center, BoltHole;
        public Flat Face;           // plate face the motor sits on (outward normal toward the motor)
        public double CircleIn;
    }

    /// <summary>
    /// FRCShaper's "Motors": click the mount's middle hole, then one bolt hole of its circle. The distance says which
    /// motors fit; the motor goes on that face, its pilot concentric with the middle hole and a bolt hole lined up.
    /// </summary>
    internal static class Motors
    {
        private const double In = 0.0254;

        public static MotorMount Mount(List<Sel> sel)
        {
            if (sel.Count != 2 || sel[0].Round == null || sel[1].Round == null) return null;
            var c = sel[0].Round; var b = sel[1].Round;
            if (!c.Concave || !b.Concave || !c.Parallel(b) || b.R >= c.R) return null;
            var size = ScrewSize.ForHole(b.DiaIn);
            if (size == null || size.Name != "#10-32" && size.Name != "#8-32" && size.Name != "#4-40") return null;
            double circle = 2 * b.AxisDistance(c.O) / In;
            if (circle < 0.8 || circle > 2.5) return null;
            // Motor goes on the face of the middle hole that was clicked (or, on spacers, the bolt hole's face).
            var face = sel[1].Side ?? sel[0].Side;
            if (sel[0].Side != null && sel[1].Side != null
                && Math.Abs(V.Dot(V.Sub(sel[1].Side.P, sel[0].Side.P), sel[0].Side.N)) < 0.0005)
                face = sel[0].Side;
            return new MotorMount { Center = c, BoltHole = b, Face = face, CircleIn = circle };
        }

        /// <summary>Library motors that fit the mount, best first.</summary>
        public static List<LibraryItem> Fitting(IEnumerable<LibraryItem> items, double circleIn)
        {
            var list = new List<LibraryItem>();
            foreach (var k in MotorKind.All)
            {
                if (Math.Abs(k.CircleIn - circleIn) > 0.03) continue;
                list.AddRange(items.Where(k.Matches).Where(i => !list.Contains(i)));
            }
            return list;
        }

        public static double? CircleFor(LibraryItem item)
        {
            foreach (var k in MotorKind.All) if (k.Matches(item)) return k.CircleIn;
            return null;
        }

        /// <summary>Mates an inserted motor onto the mount. Null on success, else why not.</summary>
        public static string Mate(ISldWorks app, IModelDoc2 doc, IComponent2 motor, MotorMount m)
        {
            var g = Geo.Collect(app, motor);
            double ring = m.CircleIn * In / 2;

            // Motor's bolt holes: small round holes. Its centre: any round face whose axis has 2+ of them at the ring.
            var holes = g.Rounds.Where(r => r.Concave && r.R < 0.0035).ToList();
            Round center = null; int bestCount = 1; List<Round> ringHoles = null;
            foreach (var c in g.Rounds)
            {
                if (c.R < 0.002) continue;
                var on = holes.Where(h => h.Parallel(c) && Math.Abs(h.AxisDistance(c.O) - ring) < 0.0006).ToList();
                if (on.Count > bestCount || on.Count == bestCount && center != null && !c.Concave && c.R > center.R)
                { bestCount = on.Count; center = c; ringHoles = on; }
            }
            if (center == null) return $"couldn't find the motor's {m.CircleIn:0.###}\" bolt circle";

            // A Kraken (and others) has screw holes on the same circle at BOTH ends, so the ring can include rear holes.
            // The mounting face is the shaft end: find the shaft (thinnest round on the centre axis) and keep only the
            // holes on its side of the motor.
            // Middle of the housing: the biggest round on the centre axis (the motor's can).
            var coaxial = g.Rounds.Where(r => !r.Concave && r.Mid != null && r.Parallel(center) && center.AxisDistance(r.O) < 0.0005).ToList();
            var can = coaxial.OrderByDescending(r => r.R).FirstOrDefault();
            var mids = g.Rounds.Where(r => r.Mid != null).Select(r => r.Mid).ToList();
            var bodyMid = can?.Mid ?? (mids.Count == 0 ? center.O
                : new[] { mids.Average(m => m[0]), mids.Average(m => m[1]), mids.Average(m => m[2]) });

            // Shaft end, first choice: the end the motor reaches furthest past the middle of its can. The shaft sticks
            // out an inch or more; the back has at most a cap. (Spline shafts often have no plain round faces, so
            // "the thinnest round on the axis" found the back of a Kraken.) Uses the component's box, which lines up
            // with the motor's axis for vendor models inserted square.
            double[] shaftDir = null;
            string how = null;
            if (motor.GetBox(false, false) is double[] box && box.Length >= 6)
                for (int k = 0; k < 3; k++)
                {
                    if (Math.Abs(center.A[k]) < 0.99) continue;
                    double ahead = box[k + 3] - bodyMid[k], behind = bodyMid[k] - box[k];
                    if (Math.Abs(ahead - behind) > 0.1 * In)
                    {
                        bool plus = ahead > behind;                       // shaft toward +axis k
                        shaftDir = (center.A[k] > 0) == plus ? center.A : V.Neg(center.A);
                        how = $"box: reaches {ahead / In:0.00}\" / {behind / In:0.00}\" either side of the can's middle";
                    }
                }
            // Second choice: the thinnest round on the axis.
            if (shaftDir == null)
            {
                var shaft = coaxial.Where(r => r.R < 0.006).OrderBy(r => r.R).FirstOrDefault();
                if (shaft != null)
                {
                    double along = V.Dot(V.Sub(shaft.Mid, bodyMid), center.A);
                    if (Math.Abs(along) > 0.002) { shaftDir = along > 0 ? center.A : V.Neg(center.A); how = "thinnest round on the axis"; }
                }
            }
            MateLog.Write("motor shaft end: " + (how ?? "not found"));
            if (shaftDir != null)
            {
                var front = ringHoles.Where(h => h.Mid != null && V.Dot(V.Sub(h.Mid, bodyMid), shaftDir) > 0).ToList();
                if (front.Count >= 1) ringHoles = front;
            }

            // Mounting face: of the bolt holes' end faces that face the shaft's way, the one furthest toward the shaft
            // (the front face, not the bottom of a blind tapped hole).
            Flat motorFace = null; double bestT = double.MinValue;
            foreach (var h in ringHoles)
                foreach (var e in h.Ends)
                {
                    if (shaftDir != null && V.Dot(e.N, shaftDir) < 0.99) continue;
                    double tpos = shaftDir != null ? V.Dot(e.P, shaftDir) : 0;
                    if (motorFace == null || tpos > bestT) { bestT = tpos; motorFace = e; }
                }

            if (!Mater.Concentric(doc, m.Center.Ctx, center.Ctx)) return "the centre mate failed";
            if (motorFace != null && m.Face != null
                && !Mater.Coincident(doc, m.Face.Ctx, motorFace.Ctx, swMateAlign_e.swMateAlignANTI_ALIGNED))
                return "centred, but the face mate failed";
            if (!Mater.Concentric(doc, m.BoltHole.Ctx, ringHoles[0].Ctx))
                return "on, but its bolt holes aren't lined up (turn it by hand)";
            return null;
        }
    }
}
