using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace BtrLibrary
{
    // =====================================================================================================
    // Geometry the auto-mate tools work with. Everything here is in ASSEMBLY coordinates (metres), so faces
    // from different components can be compared. Ctx is the assembly-context entity a mate needs.
    // =====================================================================================================

    /// <summary>A flat face. N is its outward normal (out of the material).</summary>
    internal sealed class Flat
    {
        public IComponent2 Comp;
        public IFace2 Face;
        private EntRef _ctx;
        /// <summary>The assembly-context entity, looked up fresh from its persistent ID each time (see EntRef).</summary>
        public object Ctx { get => _ctx?.Get(); set => _ctx = EntRef.Make(value); }
        public double[] P, N;
    }

    /// <summary>A cylindrical face: a hole (Concave) or a pin/shaft/OD.</summary>
    internal sealed class Round
    {
        public IComponent2 Comp;
        public IFace2 Face;
        private EntRef _ctx;
        /// <summary>The assembly-context entity, looked up fresh from its persistent ID each time (see EntRef).</summary>
        public object Ctx { get => _ctx?.Get(); set => _ctx = EntRef.Make(value); }
        public double[] O, A;          // a point on the axis, unit axis
        public double R;
        public bool Concave;
        public double[] Mid;           // middle of the face (for "which side is the material on")
        public double Sweep = 2 * Math.PI;   // how far round the face goes (rad): a pocket's corner fillet is ~90°
        public List<Flat> Ends = new List<Flat>();   // flat faces at its ends, square to the axis

        public double DiaIn => R * 2 / 0.0254;

        /// <summary>The end face whose outward normal points most along <paramref name="dir"/>.</summary>
        public Flat EndToward(double[] dir)
        {
            Flat best = null; double b = 0.5;
            foreach (var e in Ends) { double d = V.Dot(e.N, dir); if (d > b) { b = d; best = e; } }
            return best;
        }

        /// <summary>Head/flange underside: an end face that faces back along this cylinder.</summary>
        public Flat Shoulder
        {
            get
            {
                foreach (var e in Ends)
                    if (Mid != null && V.Dot(V.Sub(Mid, e.P), e.N) > 1e-6) return e;
                return null;
            }
        }

        /// <summary>Perpendicular distance between this axis and another parallel axis.</summary>
        public double AxisDistance(double[] p) => V.DistToAxis(p, O, A);
        public bool Parallel(Round o) => Math.Abs(V.Dot(A, o.A)) > 0.9995;
    }

    /// <summary>
    /// An assembly-context entity that survives changes to the assembly. Raw face pointers go stale once components
    /// are added (the auto-assembler plans, shows its card, adds parts, and only then mates), and a mate on a stale
    /// face silently fails. So keep the persistent ID from the assembly and look the face up again on every use,
    /// falling back to the original pointer if SOLIDWORKS won't give an ID.
    /// </summary>
    internal sealed class EntRef
    {
        /// <summary>The assembly the geometry is being read from. Set by Geo.Collect / Geo.ReadSelection (UI thread only).</summary>
        public static IModelDoc2 Doc;

        private readonly object _live;
        private readonly object _id;
        private readonly IModelDoc2 _doc;

        private EntRef(object live, object id, IModelDoc2 doc) { _live = live; _id = id; _doc = doc; }

        public static EntRef Make(object entity)
        {
            if (entity == null) return null;
            object id = null;
            var doc = Doc;
            try { if (doc != null) id = doc.Extension.GetPersistReference3(entity); } catch { }
            return new EntRef(entity, id, doc);
        }

        public object Get()
        {
            if (_id != null && _doc != null)
            {
                try
                {
                    int err = 0;
                    var o = _doc.Extension.GetObjectByPersistReference3(_id, out err);
                    if (o != null && err == (int)swPersistReferencedObjectStates_e.swPersistReferencedObject_Ok) return o;
                }
                catch { }
            }
            return _live;
        }
    }

    /// <summary>A hex shaft or hex bore, found from its flat faces.</summary>
    internal sealed class Hex
    {
        public Flat F1, F2;            // two neighbouring flats (60° apart)
        public double[] C, A;          // a point on the axis, unit axis
        public double AF;              // across flats
        public bool Bore;
        public double AfIn => AF / 0.0254;
    }

    /// <summary>One thing the user selected.</summary>
    internal sealed class Sel
    {
        public Round Round;            // a hole/shaft (face or circular edge)
        public Flat Side;              // for a hole: the face around it on the side that was clicked
        public Flat Flat;              // a plain flat face
        public Hex Hex;                // when Flat is one face of a hex
        public double[] Pick;
        public IComponent2 Comp;
    }

    /// <summary>Everything round/flat/hex on one component (and its sub-components).</summary>
    internal sealed class CompGeo
    {
        public IComponent2 Comp;
        public List<Round> Rounds = new List<Round>();
        public List<Flat> Flats = new List<Flat>();
        public List<Hex> Hexes = new List<Hex>();
    }

    internal static class Geo
    {
        /// <summary>
        /// The round face on a wheel's (gear, pulley, sprocket) own axis. The axis is found by a vote: the hub, flanges,
        /// chamfers and bore all share the centre line, while a spline's root fillets (and pocket fillets) each have
        /// their own. "Smallest concave round" picked a SplineXS sprocket's root fillet and put it off-centre on the
        /// motor (2026-12-15). Returns the largest round on the winning axis, or null.
        /// </summary>
        public static Round MainAxis(CompGeo g)
        {
            Round best = null; int bestVotes = 0; double bestR = 0;
            foreach (var r in g.Rounds)
            {
                int votes = 0; Round big = r;
                foreach (var s in g.Rounds)
                    if (Math.Abs(V.Dot(s.A, r.A)) > 0.9999 && s.AxisDistance(r.O) < 0.0001)
                    { votes++; if (s.R > big.R) big = s; }
                if (votes > bestVotes || votes == bestVotes && big.R > bestR) { bestVotes = votes; best = big; bestR = big.R; }
            }
            return best;
        }

        private const double Square = 0.995;
        public const double In = 0.0254;

        // ---------------------------------------------------------------- component geometry

        public static CompGeo Collect(ISldWorks app, IComponent2 comp)
        {
            var g = new CompGeo { Comp = comp };
            EntRef.Doc = app.ActiveDoc as IModelDoc2;
            ResolveFully(comp);
            Collect(app, comp, g, 0);
            return g;
        }

        public static void ResolveFully(IComponent2 comp)
        {
            try
            {
                int s = comp.GetSuppression2();
                if (s == (int)swComponentSuppressionState_e.swComponentLightweight
                    || s == (int)swComponentSuppressionState_e.swComponentFullyLightweight)
                    comp.SetSuppression2((int)swComponentSuppressionState_e.swComponentFullyResolved);
            }
            catch { }
        }

        private static void Collect(ISldWorks app, IComponent2 comp, CompGeo g, int depth)
        {
            if (depth > 5 || comp.IsSuppressed()) return;
            var model = comp.GetModelDoc2();
            if (model is IPartDoc part)
            {
                // The part's faces only map onto the component (GetCorresponding) in the configuration the component uses.
                // With the part active in another one, every face came back unmapped and the mates failed (two McMaster
                // screws of other lengths sat at the origin, 2026-12-15). So show the component's configuration first.
                try
                {
                    string want = comp.ReferencedConfiguration;
                    if (!string.IsNullOrEmpty(want) && ((IModelDoc2)model).GetActiveConfiguration() is IConfiguration act
                        && !string.Equals(act.Name, want, StringComparison.Ordinal))
                        ((IModelDoc2)model).ShowConfiguration2(want);
                }
                catch { }
                var space = new Space(app, comp.Transform2);
                Func<IFace2, object> ctx = f => comp.GetCorresponding(f) ?? f;
                foreach (var bo in Arr(part.GetBodies2((int)swBodyType_e.swSolidBody, true)))
                {
                    if (!(bo is IBody2 body)) continue;
                    var bodyFlats = new List<Flat>();
                    foreach (var fo in Arr(body.GetFaces()))
                    {
                        if (!(fo is IFace2 f)) continue;
                        try
                        {
                            if (IsCylinder(f)) g.Rounds.Add(MakeRound(app, f, space, comp, ctx));
                            else if (IsPlane(f)) bodyFlats.Add(MakeFlat(f, space, comp, ctx));
                        }
                        catch { }
                    }
                    g.Flats.AddRange(bodyFlats);
                    g.Hexes.AddRange(FindHexes(bodyFlats));
                }
            }
            else if (model is IAssemblyDoc)
            {
                foreach (var o in Arr(comp.GetChildren()))
                    if (o is IComponent2 child) Collect(app, child, g, depth + 1);
            }
        }

        public static Flat MakeFlat(IFace2 f, Space s, IComponent2 comp, Func<IFace2, object> ctx)
        {
            var p = (double[])((ISurface)f.GetSurface()).PlaneParams;
            var n = f.Normal is double[] fn && fn.Length >= 3 ? fn : new[] { p[0], p[1], p[2] };
            return new Flat
            {
                Comp = comp, Face = f, Ctx = ctx(f),
                P = s.Point(new[] { p[3], p[4], p[5] }),
                N = V.Norm(s.Dir(n)),
            };
        }

        /// <summary>
        /// Only real holes: concave faces whose sweep, added up over the faces of the same part on the same axis and
        /// radius (SOLIDWORKS often splits a hole into two halves), goes all the way round. Lighten's pocket fillets
        /// and slot ends are partial cylinders; counted as holes they made 8 "motors" and 180 "#4-40 screws" out of
        /// one isogrid plate (2026-12-17).
        /// </summary>
        public static List<Round> WholeHoles(IEnumerable<Round> rounds)
        {
            var list = rounds.ToList();
            return list.Where(r =>
            {
                if (r.Sweep >= 2 * Math.PI - 0.1) return true;
                double total = list.Where(x => x.Comp == r.Comp && Math.Abs(x.R - r.R) < 1e-5 && x.Parallel(r) && x.AxisDistance(r.O) < 1e-5)
                                   .Sum(x => x.Sweep);
                return total >= 2 * Math.PI - 0.1;
            }).ToList();
        }

        public static Round MakeRound(ISldWorks app, IFace2 f, Space s, IComponent2 comp, Func<IFace2, object> ctx)
        {
            var p = (double[])((ISurface)f.GetSurface()).CylinderParams;
            var axisLocal = V.Norm(new[] { p[3], p[4], p[5] });
            var r = new Round
            {
                Comp = comp, Face = f, Ctx = ctx(f),
                O = s.Point(new[] { p[0], p[1], p[2] }),
                A = V.Norm(s.Dir(axisLocal)),
                R = p[6],
            };
            if (f.GetBox() is double[] b && b.Length >= 6)
                r.Mid = s.Point(new[] { (b[0] + b[3]) / 2, (b[1] + b[4]) / 2, (b[2] + b[5]) / 2 });

            // Angle the face covers: its UV range in the angle direction (the one within 2π; the larger of the two if
            // both are, since lengths here are metres).
            try
            {
                if (f.GetUVBounds() is double[] uv && uv.Length >= 4)
                {
                    double du = Math.Abs(uv[1] - uv[0]), dv = Math.Abs(uv[3] - uv[2]);
                    bool uOk = du <= 2 * Math.PI + 1e-6, vOk = dv <= 2 * Math.PI + 1e-6;
                    r.Sweep = uOk && vOk ? Math.Max(du, dv) : uOk ? du : vOk ? dv : 2 * Math.PI;
                }
            }
            catch { }

            var planes = AdjacentPlanes(f, axisLocal);
            foreach (var pf in planes) r.Ends.Add(MakeFlat(pf, s, comp, ctx));
            r.Concave = IsConcave(app, f, planes);
            return r;
        }

        // ---------------------------------------------------------------- the user's selection

        public static List<Sel> ReadSelection(ISldWorks app, IModelDoc2 doc)
        {
            var list = new List<Sel>();
            EntRef.Doc = doc;
            if (!(doc.SelectionManager is ISelectionMgr sm)) return list;
            int n = sm.GetSelectedObjectCount2(-1);
            for (int i = 1; i <= n; i++)
            {
                try
                {
                    var s = FromSelection(app, sm, i);
                    if (s == null) continue;
                    var face = s.Round?.Face ?? s.Flat?.Face;
                    if (list.Exists(x => app.IsSame(x.Round?.Face ?? x.Flat?.Face, face) == (int)swObjectEquality.swObjectSame)) continue;
                    list.Add(s);
                }
                catch { }
            }
            return list;
        }

        private static Sel FromSelection(ISldWorks app, ISelectionMgr sm, int i)
        {
            int type = sm.GetSelectedObjectType3(i, -1);
            object obj = sm.GetSelectedObject6(i, -1);
            var comp = sm.GetSelectedObjectsComponent4(i, -1) as IComponent2;
            var pick = sm.GetSelectionPoint2(i, -1) as double[];
            Func<IFace2, object> ctx = f => f;   // selected entities are already in assembly context

            IFace2 cyl = null, plane = null;
            if (type == (int)swSelectType_e.swSelFACES && obj is IFace2 f0)
            {
                if (IsCylinder(f0)) cyl = f0;
                else if (IsPlane(f0)) plane = f0;
                else return null;
            }
            else if (type == (int)swSelectType_e.swSelEDGES && obj is IEdge e)
            {
                if (!(e.GetCurve() is ICurve c) || !c.IsCircle()) return null;
                foreach (var o in Arr(e.GetTwoAdjacentFaces2()))
                {
                    if (!(o is IFace2 af)) continue;
                    if (IsCylinder(af)) cyl = af;
                    else if (IsPlane(af) && plane == null) plane = af;
                }
                if (cyl == null) return null;
            }
            else return null;

            var sel = new Sel { Comp = comp, Pick = pick };
            var space = ChooseSpace(app, comp, pick, cyl ?? plane);

            if (cyl != null)
            {
                sel.Round = MakeRound(app, cyl, space, comp, ctx);
                if (plane != null) sel.Side = MakeFlat(plane, space, comp, ctx);
                else if (sel.Round.Ends.Count > 0)
                {
                    sel.Side = sel.Round.Ends[0];
                    if (pick != null && sel.Round.Ends.Count > 1)
                    {
                        double best = double.MaxValue;
                        foreach (var end in sel.Round.Ends)
                        {
                            double d = Math.Abs(V.Dot(V.Sub(pick, end.P), end.N));
                            if (d < best) { best = d; sel.Side = end; }
                        }
                    }
                }
                return sel;
            }

            sel.Flat = MakeFlat(plane, space, comp, ctx);
            // Is it one flat of a hex shaft or hex bore? Look at the other faces of its body.
            try
            {
                if (plane.GetBody() is IBody2 body)
                {
                    var flats = new List<Flat> { sel.Flat };
                    foreach (var fo in Arr(body.GetFaces()))
                        if (fo is IFace2 bf && IsPlane(bf) && app.IsSame(bf, plane) != (int)swObjectEquality.swObjectSame)
                            flats.Add(MakeFlat(bf, space, comp, ctx));
                    sel.Hex = HexFrom(sel.Flat, flats);
                }
            }
            catch { }
            return sel;
        }

        /// <summary>
        /// The selection point is in assembly space. Face geometry from a component is normally in the component's
        /// own space, so we move it with the component transform, but check against the click to be sure.
        /// </summary>
        private static Space ChooseSpace(ISldWorks app, IComponent2 comp, double[] pick, IFace2 face)
        {
            var identity = new Space(app, null);
            if (comp == null) return identity;
            var moved = new Space(app, comp.Transform2);
            if (pick == null || pick.Length < 3 || face == null) return moved;
            try
            {
                double Err(Space s)
                {
                    var surf = (ISurface)face.GetSurface();
                    if (surf.IsCylinder())
                    {
                        var p = (double[])surf.CylinderParams;
                        return Math.Abs(V.DistToAxis(pick, s.Point(new[] { p[0], p[1], p[2] }),
                                                     V.Norm(s.Dir(new[] { p[3], p[4], p[5] }))) - p[6]);
                    }
                    var q = (double[])surf.PlaneParams;
                    return Math.Abs(V.Dot(V.Sub(pick, s.Point(new[] { q[3], q[4], q[5] })), V.Norm(s.Dir(new[] { q[0], q[1], q[2] }))));
                }
                return Err(identity) + 1e-7 < Err(moved) ? identity : moved;
            }
            catch { return moved; }
        }

        // ---------------------------------------------------------------- hex

        private static List<Hex> FindHexes(List<Flat> flats)
        {
            var found = new List<Hex>();
            if (flats.Count < 3 || flats.Count > 3000) return found;
            foreach (var f in flats)
            {
                var h = HexFrom(f, flats);
                if (h == null) continue;
                if (found.Exists(x => x.Bore == h.Bore && Math.Abs(x.AF - h.AF) < 1e-4
                                      && Math.Abs(V.Dot(x.A, h.A)) > Square && V.DistToAxis(h.C, x.C, x.A) < 1e-4)) continue;
                found.Add(h);
            }
            return found;
        }

        /// <summary>
        /// Treats <paramref name="seed"/> as one flat of a hex: needs a parallel opposite flat (across flats 4–40 mm)
        /// and a neighbour 60° round that is the same distance from the centre.
        /// </summary>
        public static Hex HexFrom(Flat seed, List<Flat> flats)
        {
            foreach (var opp in flats)
            {
                if (ReferenceEquals(opp, seed) || V.Dot(opp.N, seed.N) > -Square) continue;
                double off = V.Dot(V.Sub(opp.P, seed.P), seed.N);   // >0: opposite face is in front → bore
                double af = Math.Abs(off);
                if (af < 0.004 || af > 0.04) continue;
                bool bore = off > 0;
                double s = bore ? 1 : -1;                          // centre is in front of a bore's flats

                foreach (var nb in flats)
                {
                    if (ReferenceEquals(nb, seed) || ReferenceEquals(nb, opp)) continue;
                    if (Math.Abs(V.Dot(nb.N, seed.N) - 0.5) > 0.01) continue;
                    var axis = V.Norm(V.Cross(seed.N, nb.N));
                    // Centre X: s*AF/2 in front of seed and of nb, on the plane through seed.P square to the axis.
                    var c = Solve3(seed.N, nb.N, axis,
                                   V.Dot(seed.P, seed.N) + s * af / 2,
                                   V.Dot(nb.P, nb.N) + s * af / 2,
                                   V.Dot(seed.P, axis));
                    if (c == null) continue;
                    // All SIX sides must be there, each AF/2 from the centre: three of them can line up by chance
                    // (a 50T gear's pocket walls gave seven fake "hex bores", 2026-12-14).
                    bool all = true;
                    var side = V.Cross(axis, seed.N);
                    for (int k = 0; k < 6 && all; k++)
                    {
                        double th = k * Math.PI / 3;
                        var dir = V.Add(V.Mul(seed.N, Math.Cos(th)), V.Mul(side, Math.Sin(th)));
                        all = flats.Exists(f => V.Dot(f.N, dir) > 0.9995 && Math.Abs(V.Dot(V.Sub(c, f.P), f.N) - s * af / 2) < 1e-4);
                    }
                    if (!all) continue;
                    return new Hex { F1 = seed, F2 = nb, C = c, A = axis, AF = af, Bore = bore };
                }
            }
            return null;
        }

        private static double[] Solve3(double[] r1, double[] r2, double[] r3, double b1, double b2, double b3)
        {
            double det = r1[0] * (r2[1] * r3[2] - r2[2] * r3[1]) - r1[1] * (r2[0] * r3[2] - r2[2] * r3[0]) + r1[2] * (r2[0] * r3[1] - r2[1] * r3[0]);
            if (Math.Abs(det) < 1e-9) return null;
            double Dx(double[] a, double[] b, double[] c) => a[0] * (b[1] * c[2] - b[2] * c[1]) - a[1] * (b[0] * c[2] - b[2] * c[0]) + a[2] * (b[0] * c[1] - b[1] * c[0]);
            var c1 = new[] { b1, r1[1], r1[2] }; var c2 = new[] { b2, r2[1], r2[2] }; var c3 = new[] { b3, r3[1], r3[2] };
            double x = Dx(c1, c2, c3) / det;
            c1 = new[] { r1[0], b1, r1[2] }; c2 = new[] { r2[0], b2, r2[2] }; c3 = new[] { r3[0], b3, r3[2] };
            double y = Dx(c1, c2, c3) / det;
            c1 = new[] { r1[0], r1[1], b1 }; c2 = new[] { r2[0], r2[1], b2 }; c3 = new[] { r3[0], r3[1], b3 };
            double z = Dx(c1, c2, c3) / det;
            return new[] { x, y, z };
        }

        // ---------------------------------------------------------------- face helpers

        public static bool IsCylinder(IFace2 f) => f.GetSurface() is ISurface s && s.IsCylinder();
        public static bool IsPlane(IFace2 f) => f.GetSurface() is ISurface s && s.IsPlane();

        /// <summary>Flat faces sharing an edge with the cylinder and square to its axis (axis in the face's own space).</summary>
        private static List<IFace2> AdjacentPlanes(IFace2 cyl, double[] axis)
        {
            var list = new List<IFace2>();
            foreach (var o in Arr(cyl.GetEdges()))
            {
                if (!(o is IEdge e)) continue;
                foreach (var fo in Arr(e.GetTwoAdjacentFaces2()))
                {
                    if (!(fo is IFace2 f) || list.Contains(f) || !IsPlane(f)) continue;
                    var p = (double[])((ISurface)f.GetSurface()).PlaneParams;
                    if (Math.Abs(V.Dot(V.Norm(new[] { p[0], p[1], p[2] }), axis)) >= Square) list.Add(f);
                }
            }
            return list;
        }

        /// <summary>
        /// Hole or shaft? A hole's circle is an inner loop of the flat face around it; a shaft end's circle is the
        /// outer loop. Falls back to the face sense (cylinder surface normals point away from the axis).
        /// </summary>
        private static bool IsConcave(ISldWorks app, IFace2 cyl, List<IFace2> planes)
        {
            foreach (var plane in planes)
                foreach (var lo in Arr(plane.GetLoops()))
                {
                    if (!(lo is ILoop2 loop)) continue;
                    foreach (var eo in Arr(loop.GetEdges()))
                    {
                        if (!(eo is IEdge e)) continue;
                        foreach (var fo in Arr(e.GetTwoAdjacentFaces2()))
                            if (fo != null && app.IsSame(fo, cyl) == (int)swObjectEquality.swObjectSame)
                                return !loop.IsOuter();
                    }
                }
            return !cyl.FaceInSurfaceSense();
        }

        public static object[] Arr(object o) => o as object[] ?? new object[0];
    }

    /// <summary>Moves part-space points/directions into assembly space with a component transform.</summary>
    internal sealed class Space
    {
        private readonly IMathUtility _mu;
        private readonly MathTransform _xf;

        public Space(ISldWorks app, MathTransform xf)
        {
            _xf = xf;
            if (xf != null) _mu = (IMathUtility)app.GetMathUtility();
        }

        public double[] Point(double[] p)
        {
            if (_xf == null) return p;
            var mp = (IMathPoint)_mu.CreatePoint(new[] { p[0], p[1], p[2] });
            return (double[])((IMathPoint)mp.MultiplyTransform(_xf)).ArrayData;
        }

        public double[] Dir(double[] v)
        {
            if (_xf == null) return v;
            var mv = (IMathVector)_mu.CreateVector(new[] { v[0], v[1], v[2] });
            return (double[])((IMathVector)mv.MultiplyTransform(_xf)).ArrayData;
        }
    }

    internal static class V
    {
        public static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        public static double[] Sub(double[] a, double[] b) => new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };
        public static double[] Add(double[] a, double[] b) => new[] { a[0] + b[0], a[1] + b[1], a[2] + b[2] };
        public static double[] Mul(double[] a, double k) => new[] { a[0] * k, a[1] * k, a[2] * k };
        public static double[] Neg(double[] a) => new[] { -a[0], -a[1], -a[2] };
        public static double[] Cross(double[] a, double[] b) =>
            new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };
        public static double Len(double[] a) => Math.Sqrt(Dot(a, a));
        public static double[] Norm(double[] v)
        {
            double l = Len(v);
            return l < 1e-12 ? v : new[] { v[0] / l, v[1] / l, v[2] / l };
        }
        public static double DistToAxis(double[] p, double[] o, double[] a)
        {
            var d = Sub(p, o);
            double t = Dot(d, a);
            return Len(new[] { d[0] - a[0] * t, d[1] - a[1] * t, d[2] - a[2] * t });
        }
    }
}
