using System;
using System.Collections.Generic;
using System.Linq;
using Clipper2Lib;

namespace BtrLibrary
{
    internal enum LightenPattern { Isogrid, Honeycomb, Square, Diamond, ConnectHoles, None }

    /// <summary>Lighten settings, in millimetres (the card shows inches). Defaults match BTR Lighten's.</summary>
    internal sealed class LightenParams
    {
        private const double IN = 25.4;
        public double OuterWall = 0.15 * IN, RibWidth = 0.10 * IN, HoleWall = 0.10 * IN, FilletRadius = 0.0625 * IN;
        public bool RoundReflex = true;
        public LightenPattern Pattern = LightenPattern.Isogrid;
        public double CellSize = 1.25 * IN, Angle = 0, OffsetX = 0, OffsetY = 0;
        public int IslandSpokes = 2;
        public double Cleanup = 0.04 * IN, MinArea = 0.06 * IN * IN;
        public HashSet<int> NoWall = new HashSet<int>();      // hole ids that open into the pocket (no wall)

        public LightenParams Clone()
        {
            var p = (LightenParams)MemberwiseClone();
            p.NoWall = new HashSet<int>(NoWall);
            return p;
        }
    }

    /// <summary>A hole in the face: its outline, and centre/radius if it is a plain circle (mm, face frame).</summary>
    internal sealed class LightenHole
    {
        public int Id;
        public List<PointD> Points = new List<PointD>();
        public bool IsCircle;
        public double Cx, Cy, R;
        public double Area => Math.Abs(Clipper.Area(new PathD(Points)));
        public PointD Center => IsCircle ? new PointD(Cx, Cy) : Lighten.Centroid(Points);
    }

    /// <summary>The flat face to lighten: outer outline (counter-clockwise) and holes, mm, face frame.</summary>
    internal sealed class LightenProfile
    {
        public List<PointD> Outer = new List<PointD>();
        public List<LightenHole> Holes = new List<LightenHole>();
    }

    internal sealed class LightenResult
    {
        public List<PathD> Pockets = new List<PathD>();         // outer rings of the pockets, counter-clockwise
        public double FaceArea, RemovedArea;
        public List<string> Warnings = new List<string>();
        public List<double[]> AutoRibs = new List<double[]>();  // spokes added to tie floating hole walls in
    }

    /// <summary>
    /// Pocket and isogrid lightening for a flat plate: a port of BTR Lighten's pockets.js (itself a port of pockets.py,
    /// on GEOS) to Clipper2. Same steps: shrink the outline by the outer wall, take out a wall round each hole, cut the
    /// rib pattern out of what is left, tie floating hole walls in with spokes, drop slivers and tiny pockets, round
    /// the corners with the fillet radius.
    /// </summary>
    internal static class Lighten
    {
        private const int Prec = 4;                 // Clipper2 decimal places (0.0001 mm)
        private const double ArcTol = 0.002;        // mm: chord error of rounded corners (~16 segments per quarter at r = 1.6 mm)
        private const int CircleSegs = 64;

        public static LightenResult Compute(LightenProfile profile, LightenParams p)
        {
            var res = new LightenResult();
            var outer = Union(new PathsD { new PathD(profile.Outer) });
            res.FaceArea = Math.Abs(Clipper.Area(outer)) - profile.Holes.Sum(h => h.Area);

            var region0 = Buffer(outer, -p.OuterWall, JoinType.Miter, 20);
            if (region0.Count == 0) { res.Warnings.Add("The outer wall is thicker than the part: nothing left to pocket."); return res; }

            var keepOut = new PathsD();
            foreach (var h in profile.Holes)
                if (!p.NoWall.Contains(h.Id)) keepOut.AddRange(Halo(h, p.HoleWall));
            if (keepOut.Count > 0) region0 = Clipper.Difference(region0, Union(keepOut), FillRule.NonZero, Prec);

            // Rib centre lines.
            var ribLines = new PathsD();
            var b = Bounds(outer);
            switch (p.Pattern)
            {
                case LightenPattern.Isogrid:
                case LightenPattern.Honeycomb:
                case LightenPattern.Square:
                case LightenPattern.Diamond:
                    ribLines.AddRange(PatternLines(p.Pattern, b, Math.Max(p.CellSize, 1.0), p.Angle, p.OffsetX, p.OffsetY));
                    break;
                case LightenPattern.ConnectHoles:
                    if (profile.Holes.Count >= 2)
                        foreach (var e in DelaunayEdges(profile.Holes.Select(h => h.Center).ToList())) ribLines.Add(e);
                    break;
            }

            PathsD CutRibs(PathsD lines)
            {
                if (lines.Count == 0) return region0;
                var ribs = Clipper.InflatePaths(lines, p.RibWidth / 2, JoinType.Miter, EndType.Butt, 2, Prec);
                return Clipper.Difference(region0, Union(ribs), FillRule.NonZero, Prec);
            }
            var region = CutRibs(ribLines);

            // Floating islands (a hole wall that no rib touches) would fall out of the part: tie them in with spokes.
            for (int pass = 0; pass < 4 && p.IslandSpokes > 0; pass++)
            {
                var segs = new List<double[]>();
                foreach (var poly in Polygons(region))
                    foreach (var island in poly.Holes)
                        segs.AddRange(Spokes(poly.Outer, island, p.IslandSpokes, p.RibWidth));
                if (segs.Count == 0) break;
                res.AutoRibs.AddRange(segs);
                foreach (var s in segs) ribLines.Add(new PathD { new PointD(s[0], s[1]), new PointD(s[2], s[3]) });
                region = CutRibs(ribLines);
            }

            int dropped = 0;
            foreach (var poly in Polygons(region))
            {
                dropped += poly.Holes.Count;                                   // merge any island left into the void
                var q0 = new PathsD { poly.Outer };
                foreach (var q in Polygons(RemoveThin(q0, p.Cleanup)))
                {
                    var qp = new PathsD { q.Outer };
                    if (Math.Abs(Clipper.Area(qp)) < p.MinArea) continue;
                    if (p.FilletRadius > 0 && Buffer(qp, -p.FilletRadius * 0.999, JoinType.Miter, 20).Count == 0) continue;   // an end mill can't get in
                    var rq = RoundCorners(qp, p.FilletRadius, p.RoundReflex);
                    foreach (var rr in Polygons(rq))
                        if (Math.Abs(Clipper.Area(rr.Outer)) >= p.MinArea) res.Pockets.Add(rr.Outer);
                }
            }
            if (dropped > 0) res.Warnings.Add($"{dropped} hole wall(s) couldn't be tied in and were merged into the pocket.");
            res.RemovedArea = res.Pockets.Sum(q => Math.Abs(Clipper.Area(q)));
            return res;
        }

        // ------------------------------------------------------------------ steps

        private static PathsD Union(PathsD g) => Clipper.Union(g, new PathsD(), FillRule.NonZero, Prec);

        private static PathsD Buffer(PathsD g, double d, JoinType jt, double miterLimit) =>
            Clipper.InflatePaths(g, d, jt, EndType.Polygon, miterLimit, Prec, ArcTol);

        /// <summary>Shrink then grow (mitre) to delete anything thinner than <paramref name="width"/>.</summary>
        private static PathsD RemoveThin(PathsD g, double width)
        {
            if (width <= 0) return g;
            var s = Buffer(g, -width / 2, JoinType.Miter, 5);
            return s.Count == 0 ? s : Buffer(s, width / 2, JoinType.Miter, 5);
        }

        /// <summary>Mitre in / round out gives arcs of radius r on the pocket's inside corners; the same the other way
        /// round also rounds its outside (reflex) corners.</summary>
        private static PathsD RoundCorners(PathsD g, double r, bool reflexToo)
        {
            if (r <= 0) return g;
            var s = Buffer(g, -r, JoinType.Miter, 20);
            if (s.Count == 0) return s;
            s = Buffer(s, r, JoinType.Round, 2);
            if (reflexToo && s.Count > 0)
            {
                var s2 = Buffer(Buffer(s, r, JoinType.Miter, 20), -r, JoinType.Round, 2);
                if (s2.Count > 0) s = s2;
            }
            return s;
        }

        /// <summary>The wall round a hole: a true circle for round holes, a rounded offset otherwise.</summary>
        private static PathsD Halo(LightenHole h, double wall)
        {
            if (h.IsCircle) return new PathsD { Circle(h.Cx, h.Cy, h.R + wall) };
            return Buffer(new PathsD { new PathD(h.Points) }, wall, JoinType.Round, 2);
        }

        public static PathD Circle(double cx, double cy, double r, int n = CircleSegs)
        {
            var c = new PathD(n);
            for (int i = 0; i < n; i++) { double a = 2 * Math.PI * i / n; c.Add(new PointD(cx + r * Math.Cos(a), cy + r * Math.Sin(a))); }
            return c;
        }

        private static double[] Bounds(PathsD g)
        {
            double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
            foreach (var path in g) foreach (var q in path) { x0 = Math.Min(x0, q.x); y0 = Math.Min(y0, q.y); x1 = Math.Max(x1, q.x); y1 = Math.Max(y1, q.y); }
            return new[] { x0, y0, x1, y1 };
        }

        /// <summary>Rib centre lines covering the bounds for a grid pattern.</summary>
        private static PathsD PatternLines(LightenPattern kind, double[] b, double cell, double angleDeg, double ox, double oy)
        {
            double cx = (b[0] + b[2]) / 2 + ox, cy = (b[1] + b[3]) / 2 + oy;
            double span = Math.Sqrt((b[2] - b[0]) * (b[2] - b[0]) + (b[3] - b[1]) * (b[3] - b[1])) * 1.2 + cell * 2;
            var lines = new PathsD();
            void Family(double thetaDeg, double spacing)
            {
                double t = thetaDeg * Math.PI / 180, dx = Math.Cos(t), dy = Math.Sin(t), nx = -dy, ny = dx;
                int n = (int)Math.Floor(span / spacing) + 2;
                for (int k = -n; k <= n; k++)
                {
                    double off = k * spacing, px = cx + nx * off, py = cy + ny * off;
                    lines.Add(new PathD { new PointD(px - dx * span, py - dy * span), new PointD(px + dx * span, py + dy * span) });
                }
            }
            switch (kind)
            {
                case LightenPattern.Isogrid:
                    double h = cell * Math.Sqrt(3) / 2;            // equilateral triangles: line spacing = triangle height
                    foreach (var a in new[] { 0.0, 60, 120 }) Family(angleDeg + a, h);
                    break;
                case LightenPattern.Square: Family(angleDeg, cell); Family(angleDeg + 90, cell); break;
                case LightenPattern.Diamond: Family(angleDeg + 45, cell); Family(angleDeg + 135, cell); break;
                case LightenPattern.Honeycomb: lines.AddRange(HexGrid(cx, cy, span, cell, angleDeg, b)); break;
            }
            return lines;
        }

        /// <summary>Honeycomb: <paramref name="cell"/> is each hexagon's across-flats width (pointy-top).</summary>
        private static PathsD HexGrid(double cx, double cy, double span, double cell, double angleDeg, double[] b)
        {
            double R = cell / Math.Sqrt(3), w = cell, hstep = 1.5 * R, pad = 2 * R;
            int n = (int)Math.Floor(span / Math.Min(w, hstep)) + 3;
            double t = angleDeg * Math.PI / 180, ct = Math.Cos(t), st = Math.Sin(t);
            PointD Rot(double x, double y) => new PointD(cx + x * ct - y * st, cy + x * st + y * ct);
            var lines = new PathsD();
            for (int row = -n; row <= n; row++)
            {
                double y = row * hstep, xoff = Math.Abs(row % 2) == 1 ? w / 2 : 0;
                for (int col = -n; col <= n; col++)
                {
                    double x = col * w + xoff;
                    var c = Rot(x, y);
                    if (c.x < b[0] - pad || c.x > b[2] + pad || c.y < b[1] - pad || c.y > b[3] + pad) continue;
                    var pts = new PathD();
                    for (int k = 0; k <= 6; k++) { double a = (60 * (k % 6) + 30) * Math.PI / 180; pts.Add(Rot(x + R * Math.Cos(a), y + R * Math.Sin(a))); }
                    lines.Add(pts);
                }
            }
            return lines;
        }

        /// <summary>Rib segments from a floating island's centre to the nearest points of the pocket's outline.</summary>
        private static List<double[]> Spokes(PathD exterior, PathD island, int nSpokes, double ribW)
        {
            var c = Centroid(island);
            var samples = SampleRing(exterior, 120);
            double minSep = nSpokes > 1 ? Math.Max(360.0 / nSpokes - 35.0, 60.0) * Math.PI / 180 : 0;
            double Dist(PointD q) => Math.Sqrt((q.x - c.x) * (q.x - c.x) + (q.y - c.y) * (q.y - c.y));
            var chosen = new List<PointD>();
            foreach (var q in samples.Select((q, i) => new { q, i }).OrderBy(a => Dist(a.q)).ThenBy(a => a.i).Select(a => a.q))
            {
                double ang = Math.Atan2(q.y - c.y, q.x - c.x);
                bool ok = true;
                foreach (var r in chosen)
                {
                    double qa = Math.Atan2(r.y - c.y, r.x - c.x);
                    double m = (ang - qa + Math.PI) % (2 * Math.PI); if (m < 0) m += 2 * Math.PI;
                    if (Math.Abs(m - Math.PI) < minSep) { ok = false; break; }
                }
                if (ok) chosen.Add(q);
                if (chosen.Count >= nSpokes) break;
            }
            return chosen.Select(q =>
            {
                double dx = q.x - c.x, dy = q.y - c.y, L = Math.Sqrt(dx * dx + dy * dy); if (L == 0) L = 1;
                return new[] { c.x, c.y, q.x + dx / L * ribW, q.y + dy / L * ribW };   // past the outline, so it bridges
            }).ToList();
        }

        /// <summary><paramref name="n"/> points evenly spaced by length round a closed ring.</summary>
        private static List<PointD> SampleRing(PathD ring, int n)
        {
            var seg = new List<double>(); double total = 0;
            for (int i = 0; i < ring.Count; i++) { var a = ring[i]; var b = ring[(i + 1) % ring.Count]; double l = Math.Sqrt((b.x - a.x) * (b.x - a.x) + (b.y - a.y) * (b.y - a.y)); seg.Add(l); total += l; }
            var outp = new List<PointD>();
            for (int k = 0; k < n; k++)
            {
                double d = total * k / n; int i = 0;
                while (i < seg.Count - 1 && d > seg[i]) { d -= seg[i]; i++; }
                var a = ring[i]; var b = ring[(i + 1) % ring.Count]; double t = seg[i] > 0 ? d / seg[i] : 0;
                outp.Add(new PointD(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t));
            }
            return outp;
        }

        public static PointD Centroid(IList<PointD> pts)
        {
            double a = 0, cx = 0, cy = 0;
            for (int i = 0; i < pts.Count; i++)
            {
                var p0 = pts[i]; var p1 = pts[(i + 1) % pts.Count]; double f = p0.x * p1.y - p1.x * p0.y;
                a += f; cx += (p0.x + p1.x) * f; cy += (p0.y + p1.y) * f;
            }
            if (Math.Abs(a) < 1e-12) return pts.Count > 0 ? pts[0] : new PointD(0, 0);
            return new PointD(cx / (3 * a), cy / (3 * a));
        }

        /// <summary>A region as polygons, each an outer ring and its holes (Clipper's PolyTree, one level deep).</summary>
        private sealed class Poly { public PathD Outer; public List<PathD> Holes = new List<PathD>(); }
        private static List<Poly> Polygons(PathsD g)
        {
            var tree = new PolyTreeD();
            Clipper.BooleanOp(ClipType.Union, g, null, tree, FillRule.NonZero, Prec);
            var list = new List<Poly>();
            void Walk(PolyPathD node)
            {
                for (int i = 0; i < node.Count; i++)
                {
                    var outerNode = (PolyPathD)node[i];
                    var poly = new Poly { Outer = outerNode.Polygon };
                    for (int j = 0; j < outerNode.Count; j++)
                    {
                        var hole = (PolyPathD)outerNode[j];
                        poly.Holes.Add(hole.Polygon);
                        Walk(hole);                                 // material inside a hole: polygons of their own
                    }
                    list.Add(poly);
                }
            }
            Walk(tree);
            return list;
        }

        /// <summary>Delaunay triangulation edges (Bowyer–Watson) of a few points: the "connect holes" ribs.</summary>
        private static PathsD DelaunayEdges(List<PointD> pts)
        {
            var edges = new PathsD();
            int n = pts.Count;
            if (n < 2) return edges;
            if (n == 2) { edges.Add(new PathD { pts[0], pts[1] }); return edges; }
            double minx = pts.Min(q => q.x), miny = pts.Min(q => q.y), maxx = pts.Max(q => q.x), maxy = pts.Max(q => q.y);
            double d = Math.Max(maxx - minx, maxy - miny) * 20 + 1, mx = (minx + maxx) / 2, my = (miny + maxy) / 2;
            var all = new List<PointD>(pts) { new PointD(mx - d, my - d), new PointD(mx + d, my - d), new PointD(mx, my + d) };
            var tris = new List<int[]> { new[] { n, n + 1, n + 2 } };
            for (int i = 0; i < n; i++)
            {
                var bad = tris.Where(t => InCircle(all[t[0]], all[t[1]], all[t[2]], all[i])).ToList();
                var boundary = new List<int[]>();
                foreach (var t in bad)
                    for (int e = 0; e < 3; e++)
                    {
                        int a = t[e], b = t[(e + 1) % 3];
                        bool shared = bad.Any(o => o != t && o.Contains(a) && o.Contains(b));
                        if (!shared) boundary.Add(new[] { a, b });
                    }
                tris.RemoveAll(t => bad.Contains(t));
                foreach (var e in boundary) tris.Add(new[] { e[0], e[1], i });
            }
            var seen = new HashSet<long>();
            foreach (var t in tris)
                for (int e = 0; e < 3; e++)
                {
                    int a = t[e], b = t[(e + 1) % 3];
                    if (a >= n || b >= n) continue;
                    long key = (long)Math.Min(a, b) * 100000 + Math.Max(a, b);
                    if (seen.Add(key)) edges.Add(new PathD { pts[a], pts[b] });
                }
            return edges;
        }

        private static bool InCircle(PointD a, PointD b, PointD c, PointD p)
        {
            // Orientation-independent circumcircle test.
            double ax = a.x - p.x, ay = a.y - p.y, bx = b.x - p.x, by = b.y - p.y, cx = c.x - p.x, cy = c.y - p.y;
            double det = (ax * ax + ay * ay) * (bx * cy - cx * by) - (bx * bx + by * by) * (ax * cy - cx * ay) + (cx * cx + cy * cy) * (ax * by - bx * ay);
            double orient = (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
            return orient > 0 ? det > 0 : det < 0;
        }

        // ------------------------------------------------------------------ outline → lines and arcs

        /// <summary>One piece of a pocket outline for the sketch: a line a→b, or a 3-point arc a→m→b.</summary>
        internal sealed class Seg { public bool Arc; public PointD A, M, B; }

        /// <summary>
        /// A closed polyline as lines and true arcs: greedy, a run is an arc while every point sits on one circle
        /// (within <paramref name="tol"/> mm). Port of BTR Lighten's fitArcs; rounded corners come back as arcs.
        /// </summary>
        public static List<Seg> FitArcs(PathD pts, double tol = 0.01, double maxR = 5000)
        {
            int n = pts.Count; var segs = new List<Seg>(); int i = 0;
            while (i < n)
            {
                int bestJ = -1, j = i + 2;
                while (j <= n)
                {
                    var run = new List<PointD>(); for (int k = i; k <= j; k++) run.Add(pts[k % n]);
                    if (!CircleFrom3(run[0], run[run.Count / 2], run[run.Count - 1], out var c, out var r) || r > maxR || r < 0.05) break;
                    if (run.All(q => Math.Abs(Math.Sqrt((q.x - c.x) * (q.x - c.x) + (q.y - c.y) * (q.y - c.y)) - r) <= tol)) { bestJ = j; j++; }
                    else break;
                }
                if (bestJ >= 0 && bestJ - i >= 3)
                {
                    var run = new List<PointD>(); for (int k = i; k <= bestJ; k++) run.Add(pts[k % n]);
                    segs.Add(new Seg { Arc = true, A = run[0], M = run[run.Count / 2], B = run[run.Count - 1] });
                    i = bestJ;
                }
                else { segs.Add(new Seg { A = pts[i], B = pts[(i + 1) % n] }); i++; }
            }
            return segs;
        }

        private static bool CircleFrom3(PointD p1, PointD p2, PointD p3, out PointD c, out double r)
        {
            double d = 2 * (p1.x * (p2.y - p3.y) + p2.x * (p3.y - p1.y) + p3.x * (p1.y - p2.y));
            c = new PointD(0, 0); r = 0;
            if (Math.Abs(d) < 1e-9) return false;
            double a2 = p1.x * p1.x + p1.y * p1.y, b2 = p2.x * p2.x + p2.y * p2.y, c2 = p3.x * p3.x + p3.y * p3.y;
            double ux = (a2 * (p2.y - p3.y) + b2 * (p3.y - p1.y) + c2 * (p1.y - p2.y)) / d;
            double uy = (a2 * (p3.x - p2.x) + b2 * (p1.x - p3.x) + c2 * (p2.x - p1.x)) / d;
            c = new PointD(ux, uy); r = Math.Sqrt((p1.x - ux) * (p1.x - ux) + (p1.y - uy) * (p1.y - uy));
            return true;
        }
    }
}
