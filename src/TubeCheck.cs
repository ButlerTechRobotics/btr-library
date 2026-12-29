using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace BtrLibrary
{
    /// <summary>
    /// The out-of-date check for tubes made along layout sketch lines (TubeFrame). Each tube has a record in the assembly
    /// ("BTR Tube &lt;component&gt;" custom property: its line's length, how far each end was moved in or out, and which tube
    /// each end meets). The check finds each tube's line again through its mates, works the corners out again from the
    /// line as it is now, and calls the tube out of date when its length or start no longer match. Update swaps in a tube
    /// of the right length (same size, wall and holes) and redoes its end mate. Nothing changes until the user asks.
    /// </summary>
    internal static class TubeCheck
    {
        private const double In = 0.0254;
        private const double Tol = 0.0015;   // inches

        internal sealed class Tube
        {
            public string Key, Name, Group;
            public IComponent2 Comp;
            public TubeLine Line;
            public double RecLine, RecStart, RecEnd;
            public string[] Ends = { "free", "free" };
            public double W, H, Wall, Length;
            public Hardware.TubeHoles Holes;
            public bool Flat;
            public double NewStart, NewEnd, NewLength;
            public ISketchPoint StartPoint;      // the point its end mate uses (assembly context)
            public IFeature EndMate;
            public string Problem;               // the line is gone, or the tube part has no size record
            public bool Stale;
        }

        internal sealed class Report
        {
            public List<Tube> Tubes = new List<Tube>();
            public List<string> Orphans = new List<string>();   // records whose tube was deleted
            public int Stale => Tubes.Count(t => t.Stale && t.Problem == null);
            public int Gone => Tubes.Count(t => t.Problem != null);
            public bool Any => Stale > 0 || Gone > 0;

            public string Text()
            {
                var parts = new List<string>();
                if (Stale > 0) parts.Add(Stale == 1 ? "1 tube out of date" : $"{Stale} tubes out of date");
                if (Gone > 0) parts.Add(Gone == 1 ? "1 tube's line is gone" : $"{Gone} tubes' lines are gone");
                return string.Join(" · ", parts);
            }
        }

        /// <summary>The check runs after every rebuild, so each distinct line is logged once per session.</summary>
        private static readonly HashSet<string> Logged = new HashSet<string>();
        private static void LogOnce(string line) { if (Logged.Add(line)) MateLog.Write(line); }

        /// <summary>True if the assembly has any tube records (cheap: property names only).</summary>
        public static bool HasRecords(IModelDoc2 doc)
        {
            try
            {
                return doc.Extension.CustomPropertyManager[""].GetNames() is object[] names
                       && names.Any(n => n is string s && s.StartsWith(TubeFrame.RecordPrefix, StringComparison.Ordinal));
            }
            catch { return false; }
        }

        /// <summary>Reads every tube record and compares it with the sketch as it is now. Changes nothing.</summary>
        public static Report Check(ISldWorks app, IModelDoc2 doc)
        {
            var rep = new Report();
            if (doc == null || doc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY || !HasRecords(doc)) return rep;
            var cpm = doc.Extension.CustomPropertyManager[""];
            var assy = (IAssemblyDoc)doc;
            var mates = MatesByComponent(doc);

            foreach (var o in (object[])cpm.GetNames())
            {
                if (!(o is string key) || !key.StartsWith(TubeFrame.RecordPrefix, StringComparison.Ordinal)) continue;
                try
                {
                    cpm.Get5(key, false, out string val, out _, out _);
                    var t = Parse(key, val);
                    if (t == null) continue;
                    t.Comp = assy.GetComponentByName(t.Name) as IComponent2;
                    if (t.Comp == null) { rep.Orphans.Add(key); continue; }
                    if (t.Comp.IsSuppressed() || !(t.Comp.GetModelDoc2() is IModelDoc2)) continue;   // lightweight: not checked
                    ReadPart(t);
                    FindLine(app, t, mates.TryGetValue(t.Name, out var ms) ? ms : new List<Tuple<IFeature, IMate2>>());
                    if (t.Line == null) t.Problem = t.Problem ?? "its sketch line is gone";
                    rep.Tubes.Add(t);
                }
                catch (Exception ex) { LogOnce("tube check: " + key + ": " + ex); }
            }

            // Corners again, per group, from the lines as they are now.
            foreach (var group in rep.Tubes.Where(t => t.Problem == null).GroupBy(t => t.Group))
            {
                var list = group.ToList();
                var byName = list.ToDictionary(t => t.Name);
                var joints = new List<TubeJoint>();
                foreach (var t in list)
                    for (int e = 0; e < 2; e++)
                    {
                        string end = t.Ends[e];
                        bool isT = end.StartsWith("butt-t:"), isL = !isT && end.StartsWith("butt:");
                        if (!isT && !isL) continue;
                        if (!byName.TryGetValue(end.Substring(end.IndexOf(':') + 1), out var other)) continue;
                        var j = new TubeJoint { Through = other.Line, Butt = t.Line, ButtAtStart = e == 0, IsT = isT };
                        if (isL) j.ThroughAtStart = other.Ends[0] == "through:" + t.Name;
                        joints.Add(j);
                    }
                var first = list[0];
                double half = (first.Flat ? first.W : first.H) * In / 2;
                var cut = TubeFrame.Cuts(list.Select(t => t.Line).ToList(), joints, half);
                foreach (var t in list)
                {
                    t.NewStart = cut[t.Line][0] / In;
                    t.NewEnd = cut[t.Line][1] / In;
                    t.NewLength = Math.Round(t.Line.LengthIn - t.NewStart - t.NewEnd, 3);
                    t.Stale = Math.Abs(t.NewLength - t.Length) > Tol || Math.Abs(t.NewStart - t.RecStart) > Tol;
                    if (t.Stale)
                        LogOnce($"tube check: {t.Name} is {t.Length:0.###}in, its line now wants {t.NewLength:0.###}in (start {t.RecStart:0.###} → {t.NewStart:0.###})");
                }
            }
            foreach (var t in rep.Tubes.Where(t => t.Problem != null)) t.Stale = true;
            return rep;
        }

        /// <summary>Swaps each out-of-date tube for one of the right length and redoes its end mate, in one undo.</summary>
        public static string Update(ISldWorks app, IModelDoc2 doc)
        {
            var rep = Check(app, doc);
            var todo = rep.Tubes.Where(t => t.Stale && t.Problem == null).ToList();
            if (todo.Count == 0 && rep.Orphans.Count == 0)
                return rep.Gone > 0 ? $"Nothing to update: {rep.Text()} (delete those tubes, or undo the sketch change)." : "All tubes match their lines.";

            // Tube files first: making a new length opens a part window for a moment.
            var paths = todo.ToDictionary(t => t, t => Hardware.BoxTube(app, t.W, t.H, t.Wall, t.NewLength, t.Holes));
            var assy = (IAssemblyDoc)doc;
            var cpm = doc.Extension.CustomPropertyManager[""];
            var renamed = new Dictionary<string, string>();
            var problems = new List<string>();
            int done = 0;
            var comps = new List<IComponent2>();
            using (Inserter.Undo(doc, "BTR Tube update"))
            {
                foreach (var key in rep.Orphans) cpm.Delete2(key);
                foreach (var t in todo)
                {
                    try
                    {
                        MateLog.Write($"step: tube update {t.Name}: {t.Length:0.###} → {t.NewLength:0.###}in");
                        var before = (double[])t.Comp.Transform2.ArrayData;
                        var at = new[] { before[9], before[10], before[11] };
                        var startPoint = t.StartPoint;
                        if (t.EndMate != null) Mater.Delete(doc, t.EndMate);   // its value changes; made again below

                        doc.ClearSelection2(true);
                        if (!t.Comp.Select4(false, null, false)) { problems.Add(t.Name + ": couldn't select it"); continue; }
                        bool ok = assy.ReplaceComponents2(paths[t], "", false,
                            (int)swReplaceComponentsConfiguration_e.swReplaceComponentsConfiguration_MatchName, true);
                        doc.ClearSelection2(true);
                        if (!ok) { problems.Add(t.Name + ": SOLIDWORKS couldn't replace it"); continue; }

                        var now = FindReplaced(doc, paths[t], at);
                        if (now == null) { problems.Add(t.Name + ": replaced, but the new tube wasn't found"); continue; }
                        comps.Add(now);
                        if (now.Name2 != t.Name) renamed[t.Name] = now.Name2;

                        var planes = TubeFrame.Planes(now);
                        if (planes == null || startPoint == null) { problems.Add(now.Name2 + ": end not mated (slide it into place)"); done++; continue; }
                        var origin = V.Add(t.Line.P0, V.Mul(t.Line.D, t.NewStart * In));
                        var why = TubeFrame.MateEnd(doc, now, planes[0], sd => startPoint.Select4(true, sd), t.NewStart * In, origin);
                        if (why != null) problems.Add(now.Name2 + ": " + why);
                        done++;
                    }
                    catch (Exception ex) { problems.Add(t.Name + ": " + ex.Message); }
                }

                // Records: new names, new numbers.
                var inv = CultureInfo.InvariantCulture;
                string Ren(string n) => renamed.TryGetValue(n, out var r) ? r : n;
                // All the old keys go first: one tube's new name can be another's old one.
                foreach (var t in rep.Tubes)
                    if (t.Problem == null && Ren(t.Name) != t.Name) cpm.Delete2(t.Key);
                foreach (var t in rep.Tubes)
                {
                    if (t.Problem != null) continue;
                    var ends = t.Ends.Select(e =>
                    {
                        int c = e.IndexOf(':');
                        return c < 0 ? e : e.Substring(0, c + 1) + Ren(e.Substring(c + 1));
                    }).ToArray();
                    bool upd = todo.Contains(t);
                    string rec = string.Format(inv, "v1|group={0}|line={1:0.###}|start={2:0.####}|end={3:0.####}|startEnd={4}|endEnd={5}",
                        t.Group, upd ? t.Line.LengthIn : t.RecLine, upd ? t.NewStart : t.RecStart, upd ? t.NewEnd : t.RecEnd, ends[0], ends[1]);
                    string name = Ren(t.Name);
                    cpm.Add3(TubeFrame.RecordPrefix + name, (int)swCustomInfoType_e.swCustomInfoText, rec,
                             (int)swCustomPropertyAddOption_e.swCustomPropertyReplaceValue);
                }
            }
            Inserter.Finish(doc, comps);
            string msg = $"Updated {done} of {todo.Count} tube(s) to their lines.";
            if (rep.Gone > 0) msg += $" {rep.Text().Split('·').Last().Trim()}: delete those tubes yourself.";
            if (problems.Count > 0)
            {
                foreach (var p in problems) MateLog.Write("tube update: " + p);
                msg += " " + problems[0] + (problems.Count > 1 ? $" (+{problems.Count - 1} more in mates.log)" : "");
            }
            return msg;
        }

        // ---------------------------------------------------------------- reading

        private static Tube Parse(string key, string val)
        {
            if (string.IsNullOrEmpty(val) || !val.StartsWith("v1|")) return null;
            var t = new Tube { Key = key, Name = key.Substring(TubeFrame.RecordPrefix.Length) };
            foreach (var part in val.Split('|').Skip(1))
            {
                int eq = part.IndexOf('=');
                if (eq < 0) continue;
                string k = part.Substring(0, eq), v = part.Substring(eq + 1);
                double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double d);
                switch (k)
                {
                    case "group": t.Group = v; break;
                    case "line": t.RecLine = d; break;
                    case "start": t.RecStart = d; break;
                    case "end": t.RecEnd = d; break;
                    case "startEnd": t.Ends[0] = v; break;
                    case "endEnd": t.Ends[1] = v; break;
                }
            }
            return t;
        }

        /// <summary>Size, wall, length and holes from the tube part's "BTR Tube" property (WxHxwall|length|holes).</summary>
        private static void ReadPart(Tube t)
        {
            var md = t.Comp.GetModelDoc2() as IModelDoc2;
            if (md == null) { t.Problem = "its part isn't loaded"; return; }
            md.Extension.CustomPropertyManager[""].Get5("BTR Tube", false, out string v, out _, out _);
            var f = (v ?? "").Split('|');
            var size = f[0].Split('x');
            var inv = CultureInfo.InvariantCulture;
            if (f.Length < 3 || size.Length < 3
                || !double.TryParse(size[0], NumberStyles.Float, inv, out t.W) || !double.TryParse(size[1], NumberStyles.Float, inv, out t.H)
                || !double.TryParse(size[2], NumberStyles.Float, inv, out t.Wall) || !double.TryParse(f[1], NumberStyles.Float, inv, out t.Length))
            { t.Problem = "its part has no BTR Tube size record"; return; }
            Enum.TryParse(f[2], out t.Holes);
        }

        /// <summary>
        /// The tube's line and start point, from its mates: the coincident mate to a sketch line and the end mate to a sketch
        /// point. Flat = the tube's H axis (part Y) is the sketch normal, so its wide faces lie on the sketch plane.
        /// </summary>
        private static void FindLine(ISldWorks app, Tube t, List<Tuple<IFeature, IMate2>> mates)
        {
            ISketchSegment seg = null; IComponent2 segComp = null;
            foreach (var m in mates)
            {
                var mate = m.Item2;
                for (int i = 0; i < mate.GetMateEntityCount(); i++)
                {
                    var me = mate.MateEntity(i);
                    var rc = me.ReferenceComponent as IComponent2;
                    if (rc != null && rc.Name2 == t.Name) continue;
                    // A sketch in the assembly itself: its owner comes back as the root component, which has no
                    // Transform2 (null reference on every check, 2026-12-28). Its points are already in assembly space.
                    if (rc != null && rc.IsRoot()) rc = null;
                    object r = me.Reference;
                    if (r is ISketchSegment s && s is ISketchLine && seg == null) { seg = s; segComp = rc; }
                    else if (r is ISketchPoint p) { t.StartPoint = p; t.EndMate = m.Item1; }
                }
            }
            if (seg == null) return;
            t.Line = TubeFrame.FromSegment(app, seg, segComp);
            if (t.Line == null) return;
            var x = (double[])t.Comp.Transform2.ArrayData;
            t.Flat = Math.Abs(V.Dot(new[] { x[3], x[4], x[5] }, t.Line.N)) > 0.9;
        }

        /// <summary>Every mate in the assembly, by the names of the components it touches.</summary>
        private static Dictionary<string, List<Tuple<IFeature, IMate2>>> MatesByComponent(IModelDoc2 doc)
        {
            var map = new Dictionary<string, List<Tuple<IFeature, IMate2>>>();
            for (var f = doc.FirstFeature() as IFeature; f != null; f = f.GetNextFeature() as IFeature)
            {
                if (f.GetTypeName2() != "MateGroup") continue;
                for (var s = f.GetFirstSubFeature() as IFeature; s != null; s = s.GetNextSubFeature() as IFeature)
                {
                    if (!(s.GetSpecificFeature2() is IMate2 m)) continue;
                    try
                    {
                        for (int i = 0; i < m.GetMateEntityCount(); i++)
                            if (m.MateEntity(i).ReferenceComponent is IComponent2 c)
                            {
                                if (!map.TryGetValue(c.Name2, out var list)) map[c.Name2] = list = new List<Tuple<IFeature, IMate2>>();
                                list.Add(Tuple.Create(s, m));
                            }
                    }
                    catch { }
                }
                break;
            }
            return map;
        }

        /// <summary>The component of <paramref name="path"/> whose origin is nearest where the old tube was.</summary>
        private static IComponent2 FindReplaced(IModelDoc2 doc, string path, double[] at)
        {
            IComponent2 best = null; double bd = double.MaxValue;
            foreach (var o in (object[])((IAssemblyDoc)doc).GetComponents(true) ?? new object[0])
            {
                if (!(o is IComponent2 c) || !string.Equals(c.GetPathName(), path, StringComparison.OrdinalIgnoreCase)) continue;
                var x = (double[])c.Transform2.ArrayData;
                double d = V.Len(V.Sub(new[] { x[9], x[10], x[11] }, at));
                if (d < bd) { bd = d; best = c; }
            }
            return best;
        }
    }
}
