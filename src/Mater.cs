using System;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace BtrLibrary
{
    /// <summary>
    /// Mates a freshly inserted component to what the user selected (FRCShaper-style):
    ///  - a round hole: concentric, and the bolt head / bearing flange sits on the face that was clicked next to;
    ///  - a round shaft: concentric only (it can still slide);
    ///  - a flat of a hex shaft (or hex bore): two flats of the part's hex put against two of the shaft's.
    /// Every method returns null on success, or a short reason.
    /// </summary>
    internal static class Mater
    {
        public static string Mate(ISldWorks app, IModelDoc2 doc, IComponent2 comp, Sel t)
        {
            var g = Geo.Collect(app, comp);
            if (t.Round != null) return t.Round.Concave ? IntoHole(doc, g, t.Round, t.Side) : OntoShaft(doc, g, t.Round);
            if (t.Hex != null) return OnHex(doc, g, t.Hex);
            return "pick a hole, a shaft or a flat of a hex shaft";
        }

        // ---------------------------------------------------------------- round

        public static string IntoHole(IModelDoc2 doc, CompGeo g, Round hole, Flat side)
        {
            Round best = null; double bestScore = double.MaxValue;
            foreach (var c in g.Rounds)
            {
                double rel = Math.Abs(c.R - hole.R) / hole.R;
                if (rel > 0.4) continue;
                double score = rel + (c.Concave ? 0.5 : 0) + (c.R <= hole.R * 1.02 ? 0 : 0.15) - (c.Shoulder != null ? 0.03 : 0);
                if (score < bestScore) { bestScore = score; best = c; }
            }
            if (best == null) return $"nothing on the part fits a {hole.DiaIn:0.###}\" hole";

            if (!Concentric(doc, hole.Ctx, best.Ctx)) return "the concentric mate failed";
            if (side == null) return null;

            // Shoulder (head/flange underside) sits ON the face; a plain end sits flush WITH it.
            var sh = best.Shoulder;
            if (sh != null) return Coincident(doc, side.Ctx, sh.Ctx, swMateAlign_e.swMateAlignANTI_ALIGNED) ? null : "concentric only";
            var end = best.Ends.Count > 0 ? best.Ends[0] : null;
            if (end == null) return null;
            return Coincident(doc, side.Ctx, end.Ctx, swMateAlign_e.swMateAlignALIGNED) ? null : "concentric only";
        }

        public static string OntoShaft(IModelDoc2 doc, CompGeo g, Round shaft)
        {
            Round best = null; double bestScore = double.MaxValue;
            foreach (var c in g.Rounds)
            {
                double rel = Math.Abs(c.R - shaft.R) / shaft.R;
                if (rel > 0.4) continue;
                double score = rel + (c.Concave ? 0 : 0.5) + (c.R >= shaft.R * 0.98 ? 0 : 0.15);
                if (score < bestScore) { bestScore = score; best = c; }
            }
            if (best == null) return $"no bore on the part fits a {shaft.DiaIn:0.###}\" shaft";
            return Concentric(doc, shaft.Ctx, best.Ctx) ? null : "the concentric mate failed";
        }

        /// <summary>Puts a part with a round bore (nut, spacer, washer) on an axis, its end against a face.</summary>
        public static string BoreOnAxis(IModelDoc2 doc, CompGeo g, Round axis, Flat face, swMateAlign_e align)
        {
            Round bore = null;
            foreach (var c in g.Rounds) if (c.Concave && (bore == null || c.R < bore.R)) bore = c;
            if (bore == null) return "no bore on the part";
            if (!Concentric(doc, axis.Ctx, bore.Ctx)) return "the concentric mate failed";
            if (face == null || bore.Ends.Count == 0) return null;
            return Coincident(doc, face.Ctx, bore.Ends[0].Ctx, align) ? null : "concentric only";
        }

        // ---------------------------------------------------------------- hex

        public static string OnHex(IModelDoc2 doc, CompGeo g, Hex target)
        {
            Hex best = null; double bestErr = double.MaxValue;
            foreach (var h in g.Hexes)
            {
                if (h.Bore == target.Bore) continue;
                double bore = h.Bore ? h.AF : target.AF, shaft = h.Bore ? target.AF : h.AF;
                double gap = bore - shaft;                   // bore must be the same size or a bit bigger
                if (gap < -0.0003 || gap > 0.0025) continue;
                if (Math.Abs(gap) < bestErr) { bestErr = Math.Abs(gap); best = h; }
            }
            if (best == null)
                return target.Bore
                    ? $"no hex shaft on the part fits a {target.AfIn:0.###}\" hex bore"
                    : $"no hex bore on the part fits a {target.AfIn:0.###}\" hex";

            // A bore's flats face the axis and a shaft's face away, so touching flats are anti-aligned.
            if (!Coincident(doc, target.F1.Ctx, best.F1.Ctx, swMateAlign_e.swMateAlignANTI_ALIGNED))
                return "the hex mate failed";
            if (!Coincident(doc, target.F2.Ctx, best.F2.Ctx, swMateAlign_e.swMateAlignANTI_ALIGNED))
                return "only one hex flat mated (the part can still turn)";
            return null;
        }

        // ---------------------------------------------------------------- mate primitives

        public static bool Concentric(IModelDoc2 doc, object a, object b, bool lockRotation = false)
        {
            var assy = (IAssemblyDoc)doc;
            var d = (IConcentricMateFeatureData)assy.CreateMateData((int)swMateType_e.swMateCONCENTRIC);
            d.EntitiesToMate = new[] { a, b };
            d.MateAlignment = (int)swMateAlign_e.swMateAlignCLOSEST;
            d.LockRotation = lockRotation;
            return assy.CreateMate(d) != null;
        }

        public static bool Coincident(IModelDoc2 doc, object a, object b, swMateAlign_e align)
        {
            var assy = (IAssemblyDoc)doc;
            var d = (ICoincidentMateFeatureData)assy.CreateMateData((int)swMateType_e.swMateCOINCIDENT);
            d.EntitiesToMate = new[] { a, b };
            d.MateAlignment = (int)align;
            return assy.CreateMate(d) != null;
        }

        public static bool Parallel(IModelDoc2 doc, object a, object b)
        {
            var assy = (IAssemblyDoc)doc;
            var d = (IParallelMateFeatureData)assy.CreateMateData((int)swMateType_e.swMatePARALLEL);
            d.EntitiesToMate = new[] { a, b };
            d.MateAlignment = (int)swMateAlign_e.swMateAlignCLOSEST;
            return assy.CreateMate(d) != null;
        }
    }
}
