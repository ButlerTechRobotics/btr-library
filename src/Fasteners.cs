using System;
using System.Collections.Generic;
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

        public string Describe()
        {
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
        public static BoltJob PlanOne(Round hole, Flat head, Sel far, out string why)
        {
            why = null;
            bool catalogue = McMaster.Ready;              // loads hardware.json (real head/nut sizes) before they're read
            var size = ScrewSize.ForHole(hole.DiaIn);
            if (size == null) { why = $"a {hole.DiaIn:0.###}\" hole isn't a #4, #8, #10 or 1/4\" clearance hole"; return null; }

            var into = V.Neg(head.N);                      // from the head into the stack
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
            Flat front = far.Round?.EndToward(head.N);
            if (back != null && front != null)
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

                    MateLog.Write("step: bolt: nut part");
                    var np = mc ? Hardware.McNut(app, j.Size) : new Hardware.HwPart { Path = Hardware.Nut(app, j.Size), Config = "" };
                    var nut = Inserter.AddFile(app, doc, np.Path, np.Config, 1)[0];
                    added.Add(nut);
                    err = Mater.BoreOnAxis(doc, Geo.Collect(app, nut), j.Hole, j.NutFace, swMateAlign_e.swMateAlignANTI_ALIGNED) ?? err;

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
