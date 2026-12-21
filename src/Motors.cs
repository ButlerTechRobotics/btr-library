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
        public static string Mate(ISldWorks app, IModelDoc2 doc, IComponent2 motor, MotorMount m) => Mate(app, doc, motor, m, out _);

        /// <param name="bodyR">radius of the motor's body (biggest round on its axis), m; 0 if unknown.</param>
        public static string Mate(ISldWorks app, IModelDoc2 doc, IComponent2 motor, MotorMount m, out double bodyR) =>
            Mate(app, doc, motor, m, null, out bodyR);

        public static string Mate(ISldWorks app, IModelDoc2 doc, IComponent2 motor, MotorMount m, List<Round> plateRing, out double bodyR)
        {
            bodyR = 0;
            if (m.Face == null) return "no plate face to mount the motor on";
            var plan = Plan(app, motor, m.CircleIn, m.Center.R);
            foreach (var line in plan.Log) MateLog.Write(line);
            if (plan.Error != null) return plan.Error;
            bodyR = plan.BodyR;

            if (!Mater.Concentric(doc, m.Center.Ctx, plan.Center.Ctx)) return "the centre mate failed";
            // Plate face normal points out toward the motor, the motor's front face normal points out along the shaft:
            // opposite, so the body sits outside and the shaft goes in.
            if (!Mater.Coincident(doc, m.Face.Ctx, plan.Face.Ctx, swMateAlign_e.swMateAlignANTI_ALIGNED))
                return "centred, but the face mate failed";
            doc.EditRebuild3();
            Reach(motor, m.Face, out double outside, out double inside);
            MateLog.Write($"motor placed: {outside / In:0.00}\" outside the plate, {inside / In:0.00}\" through it");
            var bolt = BestBolt(app, motor, m, plateRing) ?? plan.Bolt;
            if (!Mater.Concentric(doc, m.BoltHole.Ctx, bolt.Ctx))
                return "on, but its bolt holes aren't lined up (turn it by hand)";
            return null;
        }

        /// <summary>
        /// Which of the seated motor's bolt holes to line up with the plate's first ring hole, so that as many of the
        /// plate's ring holes as possible land on a motor hole. A Kraken has 11 holes on a 12-position 30° grid: lining
        /// up any one left the 4th hole of a 90° pattern on the empty position (no screw there, 2026-12-17).
        /// </summary>
        private static Round BestBolt(ISldWorks app, IComponent2 motor, MotorMount m, List<Round> plateRing)
        {
            try
            {
                if (plateRing == null || plateRing.Count < 2) return null;
                var c = m.Center; var axis = c.A;
                double ring = m.CircleIn * In / 2;
                var u = V.Norm(V.Cross(axis, Math.Abs(axis[0]) < 0.9 ? new double[] { 1, 0, 0 } : new double[] { 0, 1, 0 }));
                var v = V.Cross(axis, u);
                double Ang(double[] p) { var w = V.Sub(p, c.O); return Math.Atan2(V.Dot(w, v), V.Dot(w, u)); }
                double Wrap(double t) { while (t > Math.PI) t -= 2 * Math.PI; while (t <= -Math.PI) t += 2 * Math.PI; return t; }

                // The motor's holes where it sits now (it was mated and rebuilt just before this).
                // By size, as Plan does: the Kraken's tapped holes don't come out Concave (0 found, 2026-12-17).
                var mine = Geo.Collect(app, motor).Rounds.Where(r => r.R >= 0.0015 && r.R <= 0.0035 && r.Parallel(c)
                                                                   && Math.Abs(r.AxisDistance(c.O) - ring) < 0.0006).ToList();
                var holes = new List<Tuple<Round, double>>();
                foreach (var r in mine)
                {
                    double a = Ang(r.O);
                    if (!holes.Any(h => Math.Abs(Wrap(h.Item2 - a)) < 0.01)) holes.Add(Tuple.Create(r, a));
                }
                var plate = plateRing.Select(h => Ang(h.O)).ToList();
                double first = Ang(m.BoltHole.O);
                Round best = null; int bestHit = -1;
                foreach (var h in holes)
                {
                    double turn = Wrap(first - h.Item2);
                    int hit = plate.Count(p => holes.Any(x => Math.Abs(Wrap(x.Item2 + turn - p)) < 0.01));
                    if (hit > bestHit) { bestHit = hit; best = h.Item1; }
                }
                MateLog.Write($"motor: {holes.Count} bolt holes; best turn lines up {bestHit} of {plate.Count} plate holes");
                return best;
            }
            catch (Exception ex) { MateLog.Write("motor: bolt choice " + ex.Message); return null; }
        }

        internal sealed class MountPlan
        {
            public Round Center, Bolt;
            public Flat Face;
            public double BodyR;
            public string Error;
            public List<string> Log = new List<string>();
        }

        /// <summary>
        /// Works out how a motor mounts, without mating anything (so it can be tested against a live model).
        /// Bolt pattern: bolt-sized cylinders (#4 to 1/4", holes OR pins: WCP's Kraken has its tapped holes filled with
        /// solid thread cylinders) on the bolt circle. Mounting face candidates: flats square to the axis just past
        /// either end of those (a chamfer can sit between hole and face), facing away from them. The winner: what
        /// sticks out past the face must fit the plate's middle hole, and the face with the most sticking out wins
        /// (the shaft, not a rear cap; a face inside the body loses because the can crosses it).
        /// </summary>
        internal static MountPlan Plan(ISldWorks app, IComponent2 motor, double circleIn, double plateHoleR)
        {
            var plan = new MountPlan();
            var g = Geo.Collect(app, motor);
            double ring = circleIn * In / 2;

            var bolts = g.Rounds.Where(r => r.R >= 0.0015 && r.R <= 0.0035).ToList();
            Round center = null; List<Round> ringBolts = null; int bestCount = 1;
            foreach (var c in g.Rounds)
            {
                if (c.R < 0.002) continue;
                var on = bolts.Where(h => h.Parallel(c) && Math.Abs(h.AxisDistance(c.O) - ring) < 0.0006).ToList();
                int n = Distinct(on);
                if (n > bestCount || n == bestCount && center != null && c.R > center.R)
                { bestCount = n; center = c; ringBolts = on; }
            }
            if (center == null) { plan.Error = $"couldn't find the motor's {circleIn:0.###}\" bolt circle"; return plan; }
            plan.Center = center;
            var O = center.O; var A = center.A;
            plan.BodyR = g.Rounds.Where(r => !r.Concave && r.Parallel(center) && center.AxisDistance(r.O) < 0.0005)
                                 .Select(r => r.R).DefaultIfEmpty(0).Max();

            var axes = new Dictionary<string, PartAxis>();
            PartAxis AxisFor(IComponent2 c)
            {
                string key = c.Name2 ?? "";
                if (!axes.TryGetValue(key, out var pa)) axes[key] = pa = new PartAxis(app, c, O, A);
                return pa;
            }

            var spans = ringBolts.Select(h => AxisFor(h.Comp).Span(h.Face)).ToList();
            plan.Log.Add($"motor: {Distinct(ringBolts)} bolt hole(s) on the {circleIn:0.###}\" circle, " +
                         string.Join(", ", spans.Select(s => $"{s.T0 / In:0.00}..{s.T1 / In:0.00}\"").Distinct()));

            // Candidate faces: flats square to the axis within 0.1" past an end of a bolt hole, facing away from it,
            // and big enough to reach the bolt circle.
            var cands = new List<Tuple<Flat, double, double>>();     // face, position along the axis, normal sign
            foreach (var f in g.Flats)
            {
                double s = V.Dot(f.N, A);
                if (Math.Abs(s) < 0.99) continue;
                var fs = AxisFor(f.Comp).Span(f.Face);
                double tpos = (fs.T0 + fs.T1) / 2;
                if (fs.R < ring) continue;
                bool near = spans.Any(b => s > 0 ? tpos >= b.T1 - 0.0005 && tpos - b.T1 <= 0.0025
                                                 : tpos <= b.T0 + 0.0005 && b.T0 - tpos <= 0.0025);
                if (!near) continue;
                if (cands.Any(c => Math.Sign(c.Item3) == Math.Sign(s) && Math.Abs(c.Item2 - tpos) < 0.0005)) continue;
                cands.Add(Tuple.Create(f, tpos, s));
            }
            if (cands.Count == 0) { plan.Error = "couldn't find the motor's mounting face"; return plan; }

            // Every face of the motor, as spans along the axis.
            var all = new List<Span>();
            foreach (var pc in Parts(motor))
                if (pc.GetModelDoc2() is IPartDoc part)
                    foreach (var bo in Geo.Arr(part.GetBodies2((int)swBodyType_e.swSolidBody, true)))
                        if (bo is IBody2 body)
                            foreach (var fo in Geo.Arr(body.GetFaces()))
                                if (fo is IFace2 face) all.Add(AxisFor(pc).Span(face));

            Tuple<Flat, double, double> best = null; double bestStick = -1;
            foreach (var c in cands)
            {
                double plane = c.Item2, sgn = Math.Sign(c.Item3), stick = 0, wide = 0;
                foreach (var sp in all)
                {
                    double past = sgn > 0 ? sp.T1 - plane : plane - sp.T0;
                    if (past < 0.0005) continue;
                    stick = Math.Max(stick, past);
                    wide = Math.Max(wide, sp.R);
                }
                bool fits = stick > 0.1 * In && wide <= plateHoleR + 0.0005;
                plan.Log.Add($"motor face at {plane / In:0.000}\" facing {(sgn > 0 ? "+" : "-")}: {stick / In:0.00}\" sticks out, " +
                             $"{wide * 2 / In:0.00}\" wide{(fits ? ", fits the " + (plateHoleR * 2 / In).ToString("0.00") + "\" hole" : "")}");
                if (fits && stick > bestStick) { bestStick = stick; best = c; }
            }
            if (best == null)
            {
                plan.Error = $"none of the motor's faces leaves just a shaft through the {plateHoleR * 2 / In:0.00}\" hole " +
                             "(is the plate's middle hole big enough?)";
                return plan;
            }
            plan.Face = best.Item1;

            // A bolt hole that ends at the chosen face, for lining the pattern up.
            double bp = best.Item2, bs = Math.Sign(best.Item3);
            int bi = spans.FindIndex(b => bs > 0 ? Math.Abs(bp - b.T1) <= 0.0025 : Math.Abs(b.T0 - bp) <= 0.0025);
            plan.Bolt = ringBolts[bi < 0 ? 0 : bi];
            plan.Log.Add($"motor: mounting face at {bp / In:0.000}\", shaft side {(bs > 0 ? "+" : "-")}");
            return plan;
        }

        /// <summary>Number of different holes (split faces of one hole share an axis).</summary>
        private static int Distinct(List<Round> holes)
        {
            var kept = new List<Round>();
            foreach (var h in holes) if (!kept.Any(k => k.AxisDistance(h.O) < 0.0002)) kept.Add(h);
            return kept.Count;
        }

        private static IEnumerable<IComponent2> Parts(IComponent2 c, int depth = 0)
        {
            if (depth > 5 || c.IsSuppressed()) yield break;
            if (c.GetModelDoc2() is IPartDoc) { yield return c; yield break; }
            foreach (var o in Geo.Arr(c.GetChildren()))
                if (o is IComponent2 ch) foreach (var p in Parts(ch, depth + 1)) yield return p;
        }

        internal struct Span { public double T0, T1, R; }

        /// <summary>The motor's axis in one part's own space, to measure that part's faces (boxes) along and around it.</summary>
        private sealed class PartAxis
        {
            private readonly double[] _o, _a;
            private readonly int _k = -1;

            public PartAxis(ISldWorks app, IComponent2 c, double[] o, double[] a)
            {
                var xf = c.Transform2 as MathTransform;
                var inv = xf?.Inverse() as MathTransform;
                var s = new Space(app, inv);
                _o = s.Point(o); _a = V.Norm(s.Dir(a));
                for (int i = 0; i < 3; i++) if (Math.Abs(_a[i]) > 0.999) _k = i;
            }

            public Span Span(IFace2 f)
            {
                var sp = new Span { T0 = double.MaxValue, T1 = double.MinValue };
                if (!(f?.GetBox() is double[] b) || b.Length < 6) { sp.T0 = sp.T1 = 0; return sp; }
                if (_k >= 0)
                {
                    int u = (_k + 1) % 3, w = (_k + 2) % 3;
                    double s0 = (b[_k] - _o[_k]) * Math.Sign(_a[_k]), s1 = (b[_k + 3] - _o[_k]) * Math.Sign(_a[_k]);
                    sp.T0 = Math.Min(s0, s1); sp.T1 = Math.Max(s0, s1);
                    sp.R = Math.Max(Math.Max(Math.Abs(b[u] - _o[u]), Math.Abs(b[u + 3] - _o[u])),
                                    Math.Max(Math.Abs(b[w] - _o[w]), Math.Abs(b[w + 3] - _o[w])));
                    return sp;
                }
                // Axis not along a part axis: box corners (a bit generous on the width).
                for (int i = 0; i < 8; i++)
                {
                    var c = new[] { b[(i & 1) == 0 ? 0 : 3], b[(i & 2) == 0 ? 1 : 4], b[(i & 4) == 0 ? 2 : 5] };
                    double t = V.Dot(V.Sub(c, _o), _a);
                    sp.T0 = Math.Min(sp.T0, t); sp.T1 = Math.Max(sp.T1, t);
                    sp.R = Math.Max(sp.R, V.DistToAxis(c, _o, _a));
                }
                return sp;
            }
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
