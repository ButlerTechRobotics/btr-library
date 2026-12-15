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

            // Which end is the front can't be told reliably from vendor geometry (Krakens have bolt holes on the same
            // circle at both ends, spline shafts have no plain round faces, caps and rings fool "biggest/thinnest
            // round" rules). So: try each flat the bolt holes end on, and keep the one that puts the motor's BODY on
            // the motor side of the plate with only its shaft poking through.
            var cands = new List<Flat>();
            foreach (var h in ringHoles)
                foreach (var e in h.Ends)
                {
                    if (Math.Abs(V.Dot(e.N, center.A)) < 0.99) continue;
                    if (cands.Any(c => V.Dot(c.N, e.N) > 0.99 && Math.Abs(V.Dot(V.Sub(c.P, e.P), e.N)) < 0.0005)) continue;
                    cands.Add(e);
                }
            if (cands.Count == 0 || m.Face == null) return "couldn't find the motor's mounting face";
            cands = Rank(motor, center, cands, m.Center.R);
            MateLog.Write($"motor: {ringHoles.Count} bolt hole(s) on the {m.CircleIn:0.###}\" circle, {cands.Count} candidate face(s)");

            if (!Mater.Concentric(doc, m.Center.Ctx, center.Ctx)) return "the centre mate failed";

            Flat chosen = null; double bestScore = double.MinValue; int bestIdx = -1;
            for (int i = 0; i < cands.Count; i++)
            {
                var mate = Mater.CoincidentMate(doc, m.Face.Ctx, cands[i].Ctx, swMateAlign_e.swMateAlignANTI_ALIGNED);
                if (mate == null) continue;
                doc.EditRebuild3();
                Reach(motor, m.Face, out double outside, out double inside);
                // Right: body (~4") outside, shaft (0.3"-2") inside. Score = body outside minus anything inside.
                bool good = outside > inside && inside > 0.1 * In && inside < 2.5 * In;
                double score = outside - inside + (good ? 1 : 0);
                MateLog.Write($"motor face {i + 1}: {outside / In:0.00}\" outside the plate, {inside / In:0.00}\" inside{(good ? " - right" : "")}");
                if (good) { chosen = cands[i]; bestIdx = i; break; }
                if (score > bestScore) { bestScore = score; bestIdx = i; }
                Mater.Delete(doc, mate);
            }
            if (chosen == null)
            {
                if (bestIdx < 0) return "centred, but the face mate failed";
                chosen = cands[bestIdx];
                if (Mater.CoincidentMate(doc, m.Face.Ctx, chosen.Ctx, swMateAlign_e.swMateAlignANTI_ALIGNED) == null)
                    return "centred, but the face mate failed";
                MateLog.Write($"motor: no face looked right, kept face {bestIdx + 1}");
            }

            // Line the bolt holes up, using a hole that ends on the chosen face.
            var bolt = ringHoles.FirstOrDefault(h => h.Ends.Any(e => V.Dot(e.N, chosen.N) > 0.99
                                                     && Math.Abs(V.Dot(V.Sub(e.P, chosen.P), chosen.N)) < 0.0005)) ?? ringHoles[0];
            if (!Mater.Concentric(doc, m.BoltHole.Ctx, bolt.Ctx))
                return "on, but its bolt holes aren't lined up (turn it by hand)";
            return null;
        }

        /// <summary>
        /// Orders mounting-face candidates from the part's own geometry: what sticks out past a face (on its outward
        /// side) has to fit through the plate's middle hole, and of those the face with the MOST sticking out wins:
        /// the shaft (~1") beats a rear cap (~0.25"), and a face inside the body loses because the can crosses it.
        /// Works in part space on face boxes, so it needs the motor's axis along a part axis (vendor models are);
        /// otherwise the order is left alone and the reach check alone decides.
        /// </summary>
        private static List<Flat> Rank(IComponent2 motor, Round center, List<Flat> cands, double holeR)
        {
            try
            {
                if (!(center.Face?.GetSurface() is ISurface cs) || !cs.IsCylinder()) return cands;
                var cp = (double[])cs.CylinderParams;              // origin xyz, axis xyz, radius (part space)
                int k = -1;
                for (int i = 0; i < 3; i++) if (Math.Abs(cp[3 + i]) > 0.99) k = i;
                if (k < 0) { MateLog.Write("motor: axis isn't along a part axis, can't rank faces"); return cands; }
                int u = (k + 1) % 3, w = (k + 2) % 3;

                var boxes = new List<double[]>();
                if (motor.GetModelDoc2() is IPartDoc part && part.GetBodies2((int)swBodyType_e.swSolidBody, true) is object[] bodies)
                    foreach (IBody2 b in bodies)
                        foreach (IFace2 f in (object[])b.GetFaces())
                            if (f.GetBox() is double[] fb) boxes.Add(fb);
                if (boxes.Count == 0) return cands;

                var scored = new List<Tuple<Flat, double, bool>>();
                foreach (var c in cands)
                {
                    if (!(c.Face?.GetBox() is double[] cb) || !(c.Face.Normal is double[] n)) { scored.Add(Tuple.Create(c, 0.0, false)); continue; }
                    double plane = (cb[k] + cb[k + 3]) / 2, s = Math.Sign(n[k]);
                    double stick = 0, rMax = 0;
                    foreach (var b in boxes)
                    {
                        double past = s > 0 ? b[k + 3] - plane : plane - b[k];
                        if (past < 0.0005) continue;                     // nothing of this face past the plane
                        stick = Math.Max(stick, past);
                        double r = Math.Max(Math.Max(Math.Abs(b[u] - cp[u]), Math.Abs(b[u + 3] - cp[u])),
                                            Math.Max(Math.Abs(b[w] - cp[w]), Math.Abs(b[w + 3] - cp[w])));
                        rMax = Math.Max(rMax, r);
                    }
                    bool fits = stick > 0.1 * In && rMax <= holeR + 0.0005;
                    MateLog.Write($"motor face at {plane / In:0.00}\" ({(s > 0 ? "+" : "-")}): {stick / In:0.00}\" sticks out, {rMax * 2 / In:0.00}\" wide{(fits ? ", fits the hole" : "")}");
                    scored.Add(Tuple.Create(c, stick, fits));
                }
                return scored.OrderByDescending(t => t.Item3).ThenByDescending(t => t.Item3 ? t.Item2 : 0).Select(t => t.Item1).ToList();
            }
            catch (Exception ex) { MateLog.Write("motor: ranking faces failed: " + ex.Message); return cands; }
        }

        /// <summary>How far the component reaches past the plate face, on the face's side (outside) and through it
        /// (inside). From the corners of its assembly-space box, so a little generous when it's not square.</summary>
        private static void Reach(IComponent2 comp, Flat face, out double outside, out double inside)
        {
            outside = inside = 0;
            if (!(comp.GetBox(false, false) is double[] b) || b.Length < 6) return;
            double lo = double.MaxValue, hi = double.MinValue;
            for (int k = 0; k < 8; k++)
            {
                var c = new[] { b[(k & 1) == 0 ? 0 : 3], b[(k & 2) == 0 ? 1 : 4], b[(k & 4) == 0 ? 2 : 5] };
                double d = V.Dot(V.Sub(c, face.P), face.N);
                lo = Math.Min(lo, d); hi = Math.Max(hi, d);
            }
            outside = Math.Max(0, hi); inside = Math.Max(0, -lo);
        }
    }
}
