using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace BtrLibrary
{
    /// <summary>One screw to put in: through a head hole, nut on the far face, spacer in any gap.</summary>
    internal sealed class BoltJob
    {
        public ScrewSize Size;
        public Round Hole;          // the hole the head sits over
        public Flat HeadFace;       // face the head sits on
        public Flat NutFace;        // face the nut sits on
        public Flat GapStart;       // face the spacer starts from (null = no spacer)
        public double GripIn, LengthIn, GapIn;
        public Stock ScrewStock, SpacerStock;     // McMaster stock items (null: generic generated hardware)
        public bool Tapped;                       // far hole is tapped: no nut, the screw threads into it
        public double EngageIn;                   // tapped: thread engaged

        public string Describe()
        {
            if (Tapped)
            {
                string t = ScrewStock == null
                    ? $"{Size.Name} x {Hardware.Fmt(LengthIn).Replace("in", "\"")} SHCS into the tapped hole"
                    : $"{Size.Name} x {Hardware.Frac(ScrewStock.LengthIn)}\" button head into the tapped hole";
                t += $" ({EngageIn:0.##}\" of thread)";
                if (GapStart != null) t += SpacerStock != null ? $" + {Hardware.Frac(SpacerStock.LengthIn)}\" spacer" : $" + {Hardware.Fmt(GapIn).Replace("in", "\"")} spacer";
                if (ScrewStock != null) t += $"   (McMaster {ScrewStock.Pn}{(SpacerStock != null ? ", " + SpacerStock.Pn : "")})";
                return t;
            }
            if (ScrewStock == null)
                return $"{Size.Name} x {Hardware.Fmt(LengthIn).Replace("in", "\"")} SHCS + Nylock nut" +
                       (GapIn > 0 ? $" + {Hardware.Fmt(GapIn).Replace("in", "\"")} spacer" : "");
            var nut = McMaster.Nuts[McMaster.Key(Size)];
            string s = $"{Size.Name} x {Hardware.Frac(ScrewStock.LengthIn)}\" button head + locknut";
            string pns = ScrewStock.Pn + ", " + nut.Pn;
            if (SpacerStock != null)
            {
                s += $" + {Hardware.Frac(SpacerStock.LengthIn)}\" spacer";
                if (Math.Abs(SpacerStock.LengthIn - GapIn) > 0.01) s += $" (gap is {GapIn:0.###}\")";
                pns += ", " + SpacerStock.Pn;
            }
            return s + $"   (McMaster {pns})";
        }
    }

    /// <summary>
    /// FRCShaper's "Bolts and nuts": select the hole(s) where the head goes, then the far hole or face. Works out the
    /// grip, picks the stock screw that reaches through a Nylock nut, and fills any gap with a cut-to-fit spacer.
    /// </summary>
    internal static class Fasteners
    {
        private const double In = 0.0254;
        private const double ThreadPastNut = 0.04;   // in: at least a thread or so sticking out of the nut

        /// <summary>Tap drill for each size, in (#43, #29, #21, #7): the size a tapped hole is modelled at, with a
        /// cosmetic thread, by the Hole Wizard and by hex shaft ends.</summary>
        public static double TapDrillIn(ScrewSize s)
        {
            switch (s.Name)
            {
                case "#4-40": return 0.089;
                case "#8-32": return 0.136;
                case "#10-32": return 0.159;
                case "1/4-20": return 0.201;
                default: return 0;
            }
        }

        /// <summary>Is this hole a tapped hole for <paramref name="s"/> (modelled at the tap drill size)?</summary>
        public static bool IsTapFor(Round r, ScrewSize s) =>
            r != null && r.Concave && TapDrillIn(s) > 0 && Math.Abs(r.DiaIn - TapDrillIn(s)) <= 0.008;

        /// <summary>Plan from a selection: head holes first, far hole/face last. Null if it doesn't look like that.</summary>
        public static List<BoltJob> Plan(List<Sel> sel, out string why)
        {
            why = null;
            if (sel.Count < 2) { why = "select the head hole(s), then the far hole or face"; return null; }
            var far = sel[sel.Count - 1];
            var heads = sel.GetRange(0, sel.Count - 1);

            var jobs = new List<BoltJob>();
            foreach (var h in heads)
            {
                if (h.Round == null || !h.Round.Concave || h.Side == null) { why = "the first picks must be holes"; return null; }
                var job = PlanOne(h.Round, h.Side, far, out why);
                if (job == null) return null;
                jobs.Add(job);
            }
            return jobs;
        }

        /// <summary>
        /// One screw: <paramref name="head"/> is the face the head sits on (outward normal toward the head).
        /// <paramref name="far"/> is the far hole (its clicked face is where the nut goes) or a far face.
        /// </summary>
        public static BoltJob PlanOne(Round hole, Flat head, Sel far, out string why) => PlanOne(hole, head, far, null, out why);

        /// <summary>
        /// As above. <paramref name="next"/> is the first hole behind the head hole (where a spacer would end); null =
        /// the far hole. A far hole at the tap drill size is a tapped hole: no nut, length from thread engagement.
        /// </summary>
        public static BoltJob PlanOne(Round hole, Flat head, Sel far, Round next, out string why)
        {
            why = null;
            bool catalogue = McMaster.Ready;              // loads hardware.json (real head/nut sizes) before they're read
            var size = ScrewSize.ForHole(hole.DiaIn);
            if (size == null) { why = $"a {hole.DiaIn:0.###}\" hole isn't a #4, #8, #10 or 1/4\" clearance hole"; return null; }

            var into = V.Neg(head.N);                      // from the head into the stack
            if (far.Round != null && IsTapFor(far.Round, size) && hole.Parallel(far.Round))
                return PlanTapped(hole, head, far.Round, next, size, catalogue, out why);
            Flat nutFace = far.Round != null ? far.Side : far.Flat;
            if (nutFace == null) { why = "the far pick must be a hole or a flat face"; return null; }
            if (far.Round != null && !hole.Parallel(far.Round)) { why = "the two holes aren't lined up"; return null; }

            // If the far pick was a hole, the nut goes on its face that looks away from the head.
            if (far.Round != null)
            {
                var outer = far.Round.EndToward(into);
                if (outer != null) nutFace = outer;
            }

            double grip = V.Dot(V.Sub(nutFace.P, head.P), into) / In;
            if (grip <= 0.01) { why = "the far face is on the head's side of the hole"; return null; }

            var job = new BoltJob { Size = size, Hole = hole, HeadFace = head, NutFace = nutFace, GripIn = grip };

            // Gap: from the back of the head plate to the front of the far part.
            var back = hole.EndToward(into);
            var nextPart = next ?? far.Round;
            Flat front = nextPart?.EndToward(head.N);
            if (back != null && front != null && !SameComp(nextPart.Comp, hole.Comp))
            {
                double gap = V.Dot(V.Sub(front.P, back.P), into) / In;
                if (gap > 0.02) { job.GapIn = Math.Round(gap * 1000) / 1000; job.GapStart = back; }
            }

            double need = grip + size.NutH + ThreadPastNut;
            if (catalogue && McMaster.Screws.ContainsKey(McMaster.Key(size)))
            {
                // The team's McMaster hardware: stock screw lengths and spacer lengths with part numbers.
                job.ScrewStock = McMaster.ScrewFor(size, need);
                if (job.ScrewStock == null) { why = $"needs a {size.Name} screw longer than McMaster's longest ({need:0.##}\")"; return null; }
                job.LengthIn = job.ScrewStock.LengthIn;
                if (job.GapStart != null) job.SpacerStock = McMaster.SpacerFor(size, job.GapIn);
                return job;
            }
            job.LengthIn = Array.Find(ScrewSize.Lengths, l => l >= need - 1e-6);
            if (job.LengthIn == 0) { why = $"needs a screw longer than 6\" ({need:0.##}\")"; return null; }
            return job;
        }

        /// <summary>A screw into a tapped hole: shortest stock length that engages 1.5 diameters of thread (or the
        /// hole's depth if less), without bottoming out in a blind hole.</summary>
        private static BoltJob PlanTapped(Round hole, Flat head, Round tap, Round next, ScrewSize size, bool catalogue, out string why)
        {
            why = null;
            var into = V.Neg(head.N);
            var entry = tap.EndToward(head.N);
            var mid = tap.Mid ?? tap.O;
            double entryAlong = entry != null ? V.Dot(V.Sub(entry.P, head.P), into)
                                              : V.Dot(V.Sub(mid, head.P), into) - 0.25 * In;   // no flat entry face: guess
            double grip = entryAlong / In;
            if (grip <= 0.01) { why = "the tapped hole is on the head's side"; return null; }

            // Depth: entry to the far end. A blind hole's bottom is a flat whose normal points back up the hole, or there's
            // no second flat at all (a drill-point bottom): then the depth is twice entry-to-middle.
            double midAlong = V.Dot(V.Sub(mid, head.P), into);
            bool blind = tap.Ends.Count < 2 || tap.Ends.Exists(e => V.Dot(V.Sub(mid, e.P), e.N) > 1e-6);
            double far = tap.Ends.Count >= 2 ? tap.Ends.Max(e => V.Dot(V.Sub(e.P, head.P), into)) : 2 * midAlong - entryAlong;
            double depth = Math.Max(0, far - entryAlong) / In;
            if (depth < 0.1) { why = "the tapped hole is too shallow to measure"; return null; }

            double minEng = Math.Min(1.5 * size.Major, blind ? depth - 0.03 : depth);
            double maxLen = blind ? grip + depth - 0.03 : grip + depth + 0.25;
            double need = grip + Math.Max(minEng, 0.1);
            var job = new BoltJob { Size = size, Hole = hole, HeadFace = head, NutFace = null, GripIn = grip, Tapped = true };

            var back = hole.EndToward(into);
            var nextPart = next ?? tap;
            Flat front = nextPart.EndToward(head.N);
            if (back != null && front != null && !SameComp(nextPart.Comp, hole.Comp))
            {
                double gap = V.Dot(V.Sub(front.P, back.P), into) / In;
                if (gap > 0.02) { job.GapIn = Math.Round(gap * 1000) / 1000; job.GapStart = back; }
            }

            if (catalogue && McMaster.Screws.ContainsKey(McMaster.Key(size)))
            {
                job.ScrewStock = McMaster.ScrewFor(size, need);
                if (job.ScrewStock == null || job.ScrewStock.LengthIn > maxLen + 1e-6)
                { why = $"no stock {size.Name} screw between {need:0.###}\" and {maxLen:0.###}\" for a {depth:0.##}\" deep tapped hole"; return null; }
                job.LengthIn = job.ScrewStock.LengthIn;
                if (job.GapStart != null) job.SpacerStock = McMaster.SpacerFor(size, job.GapIn);
            }
            else
            {
                job.LengthIn = Array.Find(ScrewSize.Lengths, l => l >= need - 1e-6);
                if (job.LengthIn == 0 || job.LengthIn > maxLen + 1e-6)
                { why = $"no stock {size.Name} screw between {need:0.###}\" and {maxLen:0.###}\""; return null; }
            }
            job.EngageIn = Math.Min(job.LengthIn - grip, depth);
            return job;
        }

        public static bool SameComp(IComponent2 a, IComponent2 b)
        {
            if (a == null || b == null) return false;
            try { return a.Name2 == b.Name2; } catch { return ReferenceEquals(a, b); }
        }

        /// <summary>Puts the screws, nuts and spacers in and mates them. Call inside an undo scope.</summary>
        public static int Build(ISldWorks app, IModelDoc2 doc, List<BoltJob> jobs, List<IComponent2> added, List<string> problems)
        {
            int ok = 0;
            foreach (var j in jobs)
            {
                try
                {
                    string err = null;
                    MateLog.Write("step: bolt: " + j.Describe());
                    bool mc = j.ScrewStock != null;
                    var sp1 = mc ? Hardware.McScrew(app, j.Size, j.ScrewStock) : new Hardware.HwPart { Path = Hardware.Screw(app, j.Size, j.LengthIn), Config = "" };
                    MateLog.Write("step: bolt: insert screw");
                    var screw = Inserter.AddFile(app, doc, sp1.Path, sp1.Config, 1)[0];
                    added.Add(screw);
                    err = Mater.IntoHole(doc, Geo.Collect(app, screw), j.Hole, j.HeadFace) ?? err;

                    if (!j.Tapped)
                    {
                        MateLog.Write("step: bolt: nut part");
                        var np = mc ? Hardware.McNut(app, j.Size) : new Hardware.HwPart { Path = Hardware.Nut(app, j.Size), Config = "" };
                        var nut = Inserter.AddFile(app, doc, np.Path, np.Config, 1)[0];
                        added.Add(nut);
                        err = Mater.BoreOnAxis(doc, Geo.Collect(app, nut), j.Hole, j.NutFace, swMateAlign_e.swMateAlignANTI_ALIGNED) ?? err;
                    }

                    if (j.GapStart != null)
                    {
                        MateLog.Write("step: bolt: spacer part");
                        var spp = mc && j.SpacerStock != null ? Hardware.McSpacer(app, j.Size, j.SpacerStock)
                                                              : new Hardware.HwPart { Path = Hardware.Spacer(app, j.Size, j.GapIn), Config = "" };
                        var sp = Inserter.AddFile(app, doc, spp.Path, spp.Config, 1)[0];
                        added.Add(sp);
                        err = Mater.BoreOnAxis(doc, Geo.Collect(app, sp), j.Hole, j.GapStart, swMateAlign_e.swMateAlignANTI_ALIGNED) ?? err;
                    }
                    if (err == null) ok++; else problems.Add(err);
                }
                catch (Exception ex) { problems.Add(ex.Message); }
            }
            return ok;
        }
    }
}
