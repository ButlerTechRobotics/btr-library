using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace BtrLibrary
{
    /// <summary>An inch screw size FRC teams use, with the hole sizes that mean "this screw goes here".</summary>
    internal sealed class ScrewSize
    {
        public string Name;                 // "#10-32"
        public double Major;                // shank diameter, in
        public double HeadD, HeadH;         // socket head cap screw head, in
        public double NutAF, NutH;          // Nylock nut, in
        public double SpacerOD;             // round spacer OD, in (ID = clearance)
        public double ClearMin, ClearMax;   // holes in this range are clearance holes for it, in
        public double Clearance;            // spacer bore, in

        public static readonly ScrewSize[] All =
        {
            new ScrewSize { Name = "#4-40",  Major = 0.112, HeadD = 0.183, HeadH = 0.112, NutAF = 0.250,  NutH = 0.141, SpacerOD = 0.250, ClearMin = 0.108, ClearMax = 0.135, Clearance = 0.120 },
            new ScrewSize { Name = "#8-32",  Major = 0.164, HeadD = 0.270, HeadH = 0.164, NutAF = 0.344,  NutH = 0.204, SpacerOD = 0.3125, ClearMin = 0.160, ClearMax = 0.185, Clearance = 0.170 },
            new ScrewSize { Name = "#10-32", Major = 0.190, HeadD = 0.312, HeadH = 0.190, NutAF = 0.375,  NutH = 0.236, SpacerOD = 0.375, ClearMin = 0.186, ClearMax = 0.215, Clearance = 0.196 },
            new ScrewSize { Name = "1/4-20", Major = 0.250, HeadD = 0.375, HeadH = 0.250, NutAF = 0.4375, NutH = 0.312, SpacerOD = 0.500, ClearMin = 0.245, ClearMax = 0.280, Clearance = 0.257 },
        };

        /// <summary>Stock socket head cap screw lengths (under the head), in.</summary>
        public static readonly double[] Lengths =
            { 0.25, 0.375, 0.5, 0.625, 0.75, 0.875, 1, 1.125, 1.25, 1.375, 1.5, 1.75, 2, 2.25, 2.5, 2.75, 3, 3.25, 3.5, 3.75, 4, 4.5, 5, 5.5, 6 };

        public static ScrewSize ForHole(double diaIn)
        {
            foreach (var s in All) if (diaIn >= s.ClearMin && diaIn <= s.ClearMax) return s;
            return null;
        }

        public string FileTag => Name.Replace("#", "").Replace("/", "_");
    }

    /// <summary>
    /// Makes simple, correctly sized hardware parts (screws, Nylock nuts, spacers, hex shaft) the first time they're
    /// needed and keeps them in "_btr-hardware" in the library folder (hidden from the tree). Built through the API
    /// in a hidden document, so nothing flashes and nothing needs Toolbox.
    /// </summary>
    internal static class Hardware
    {
        private const double In = 0.0254;

        public static string Screw(ISldWorks app, ScrewSize s, double lengthIn) =>
            Ensure(app, $"SHCS {s.FileTag} x {Fmt(lengthIn)}", doc =>
            {
                Extrude(doc, sk => sk.CreateCircleByRadius(0, 0, 0, s.Major * In / 2), lengthIn * In, false);
                Extrude(doc, sk => sk.CreateCircleByRadius(0, 0, 0, s.HeadD * In / 2), s.HeadH * In, true);
            });

        public static string Nut(ISldWorks app, ScrewSize s) =>
            // Name changed from "Nylock Nut <size>": files under the old name were undersized across the flats.
            Ensure(app, $"{s.FileTag} Nylock Nut", doc =>
                Extrude(doc, sk =>
                {
                    Hexagon(sk, s.NutAF * In);
                    sk.CreateCircleByRadius(0, 0, 0, s.Major * In / 2);
                }, s.NutH * In, false));

        public static string Spacer(ISldWorks app, ScrewSize s, double lengthIn) =>
            Ensure(app, $"Spacer {s.FileTag} x {Fmt(lengthIn)}", doc =>
                Extrude(doc, sk =>
                {
                    sk.CreateCircleByRadius(0, 0, 0, s.SpacerOD * In / 2);
                    sk.CreateCircleByRadius(0, 0, 0, s.Clearance * In / 2);
                }, lengthIn * In, false));

        /// <summary>Hex shaft with a #10-32 tap-drill hole down the middle (FRC shafts are tapped), which also gives
        /// the mates a round face on the axis.</summary>
        public static string HexShaft(ISldWorks app, double afIn, double lengthIn) =>
            // Name changed from "Hex Shaft 0.5in x 2in": files under the old name were made 0.433" across the flats.
            Ensure(app, $"{Fmt(afIn)} Hex Shaft x {Fmt(lengthIn)}", doc =>
                Extrude(doc, sk =>
                {
                    Hexagon(sk, afIn * In);
                    sk.CreateCircleByRadius(0, 0, 0, 0.159 * In / 2);
                }, lengthIn * In, false));

        /// <summary>Hole spacing and size of the generic FRC hole pattern: #10 clearance on a 0.5" grid.</summary>
        public const double TubePitchIn = 0.5, TubeHoleIn = 0.196;
        private static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

        /// <summary>
        /// Aluminum box tube <paramref name="wIn"/> x <paramref name="hIn"/> (X x Y) with the given wall, running
        /// <paramref name="lengthIn"/> along +Z from the origin. Every face has #10 holes on a 0.5" grid: rows at
        /// TubeRows across the face, holes TubeStations along the length (centred, so both ends match).
        /// </summary>
        public static string BoxTube(ISldWorks app, double wIn, double hIn, double wallIn, double lengthIn, TubeHoles holes = TubeHoles.All) =>
            Ensure(app, $"Box Tube {wIn.ToString("0.###", Inv)}x{hIn.ToString("0.###", Inv)}x{wallIn.ToString("0.####", Inv)} x {Fmt(lengthIn)}{TubeHolesTag(wIn, hIn, holes)}", doc =>
            {
                double w = wIn * In / 2, h = hIn * In / 2, t = wallIn * In;
                Extrude(doc, sk =>
                {
                    sk.CreateCornerRectangle(-w, -h, 0, w, h, 0);
                    sk.CreateCornerRectangle(-w + t, -h + t, 0, w - t, h - t, 0);
                }, lengthIn * In, false);
                var along = TubeStations(lengthIn);
                // Top plane (normal Y) drills the two W-wide faces; Right plane (normal X) the two H-wide faces.
                bool square = Math.Abs(wIn - hIn) < 1e-6;
                bool drillW = square || holes == TubeHoles.All || (holes == TubeHoles.Wide) == (wIn >= hIn);
                bool drillH = square || holes == TubeHoles.All || (holes == TubeHoles.Wide) == (hIn > wIn);
                if (drillW) CutHoles(app, doc, 1, TubeRows(wIn).SelectMany(x => along.Select(z => new[] { x * In, 0, z * In })));
                if (drillH) CutHoles(app, doc, 2, TubeRows(hIn).SelectMany(y => along.Select(z => new[] { 0, y * In, z * In })));
                SetAluminum(doc);
                // What the tube is, for the out-of-date check: "W x H x wall | length | holes", inches.
                try
                {
                    doc.Extension.CustomPropertyManager[""].Add3("BTR Tube",
                        (int)swCustomInfoType_e.swCustomInfoText,
                        $"{wIn.ToString("0.###", Inv)}x{hIn.ToString("0.###", Inv)}x{wallIn.ToString("0.####", Inv)}|{lengthIn.ToString("0.###", Inv)}|{holes}",
                        (int)swCustomPropertyAddOption_e.swCustomPropertyReplaceValue);
                }
                catch { }
            });

        /// <summary>File name tag for which faces have holes ("" = every face).</summary>
        public static string TubeHolesTag(double wIn, double hIn, TubeHoles holes)
        {
            if (holes == TubeHoles.All || Math.Abs(wIn - hIn) < 1e-6) return "";
            double face = holes == TubeHoles.Wide ? Math.Max(wIn, hIn) : Math.Min(wIn, hIn);
            return $" ({face.ToString("0.###", Inv)}in faces drilled)";
        }

        /// <summary>
        /// 6061 aluminum on every configuration, checked by reading it back. "6061 Alloy" is the name in SOLIDWORKS
        /// Materials (read back fine 2026-12-16); "6061-T6 (SS)" is the fallback in case a library lacks it.
        /// </summary>
        internal static void SetAluminum(IModelDoc2 doc)
        {
            if (!(doc is IPartDoc part)) return;
            var configs = (doc.GetConfigurationNames() as string[]) ?? new string[0];
            foreach (var name in new[] { "6061 Alloy", "6061-T6 (SS)" })
            {
                bool all = true;
                foreach (var cfg in configs.DefaultIfEmpty(""))
                {
                    try { part.SetMaterialPropertyName2(cfg, "SOLIDWORKS Materials", name); } catch { }
                    string got;
                    try { got = part.GetMaterialPropertyName2(cfg, out _); } catch { got = null; }
                    if (!string.Equals(got, name, StringComparison.OrdinalIgnoreCase)) all = false;
                }
                if (all) return;
            }
            MateLog.Write("box tube: couldn't set 6061 aluminum");
        }

        /// <summary>Which faces of a rectangular tube get the hole pattern.</summary>
        public enum TubeHoles { All, Wide, Narrow }

        /// <summary>Row offsets across a face (in): the 0.5" grid points at least 0.5" in from both edges.</summary>
        public static double[] TubeRows(double faceIn)
        {
            int k = (int)Math.Floor((faceIn / 2 - TubePitchIn) / TubePitchIn + 1e-6);
            if (k < 0) return new[] { 0.0 };
            return Enumerable.Range(-k, 2 * k + 1).Select(i => i * TubePitchIn).ToArray();
        }

        /// <summary>Hole positions along the tube (in), 0.5" apart, centred, at least 0.25" from each end.</summary>
        public static double[] TubeStations(double lengthIn)
        {
            int n = (int)Math.Floor((lengthIn - 2 * 0.25) / TubePitchIn + 1e-6) + 1;
            if (n < 1) return new double[0];
            double first = (lengthIn - (n - 1) * TubePitchIn) / 2;
            return Enumerable.Range(0, n).Select(i => first + i * TubePitchIn).ToArray();
        }

        /// <summary>Circles at model points on reference plane <paramref name="planeIndex"/> (0 Front, 1 Top, 2 Right),
        /// cut through all in both directions.</summary>
        private static void CutHoles(ISldWorks app, IModelDoc2 doc, int planeIndex, IEnumerable<double[]> centres)
        {
            var pts = centres.ToList();
            if (pts.Count == 0) return;
            var plane = RefPlane(doc, planeIndex) ?? throw new InvalidOperationException("The part template is missing a reference plane.");
            doc.ClearSelection2(true);
            plane.Select2(false, 0);
            var sk = doc.SketchManager;
            sk.InsertSketch(true);
            var xf = sk.ActiveSketch?.ModelToSketchTransform ?? throw new InvalidOperationException("Couldn't start a sketch for the tube holes.");
            var mu = (IMathUtility)app.GetMathUtility();
            bool db = sk.AddToDB, show = sk.DisplayWhenAdded;
            sk.AddToDB = true;
            sk.DisplayWhenAdded = false;
            try
            {
                foreach (var p in pts)
                {
                    var s = (double[])((IMathPoint)((IMathPoint)mu.CreatePoint(p)).MultiplyTransform(xf)).ArrayData;
                    sk.CreateCircleByRadius(s[0], s[1], 0, TubeHoleIn * In / 2);
                }
            }
            finally { sk.AddToDB = db; sk.DisplayWhenAdded = show; }
            // Sd = false: both directions, each through all.
            var cut = doc.FeatureManager.FeatureCut4(false, false, false, (int)swEndConditions_e.swEndCondThroughAll, (int)swEndConditions_e.swEndCondThroughAll,
                0.01, 0.01, false, false, false, false, 0, 0, false, false, false, false, false, true, true, true, true, false,
                (int)swStartConditions_e.swStartSketchPlane, 0, false, false);
            if (cut == null)
            {
                try { if (sk.ActiveSketch != null) sk.InsertSketch(true); } catch { }
                throw new InvalidOperationException("SOLIDWORKS couldn't cut the tube's holes.");
            }
        }

        /// <summary>
        /// A closed timing belt (smooth band, no teeth) round pulleys of pitch radius r1 at the origin and r2 at (c, 0),
        /// all in metres. Made at the real centre distance so it mates without fighting; the name says the stock belt.
        /// </summary>
        public static string Belt(ISldWorks app, BeltProfile profile, int widthMm, int teeth, string pulleys, double r1, double r2, double c)
        {
            // Pitch line to inside (tooth land) and to the back of the belt.
            double inner = profile == BeltProfile.HTD5 ? 0.00057 : 0.00038;
            double back = profile == BeltProfile.HTD5 ? 0.0010 : 0.0008;
            return Ensure(app, $"Belt {profile} {teeth}T {widthMm}mm ({pulleys} at {Fmt(c / In)})", doc =>
                Extrude(doc, sk =>
                {
                    Loop(sk, r1 - inner, r2 - inner, c);
                    Loop(sk, r1 + back, r2 + back, c);
                }, widthMm / 1000.0, false));
        }

        /// <summary>
        /// A roller chain as two bands of side plates (no rollers or pins) round sprockets of pitch radius r1 at the
        /// origin and r2 at (c, 0), metres. The bands are <paramref name="gap"/> apart, which is the sprocket's tooth
        /// thickness, so the teeth sit between them. Made at the real centre distance; the name says the link count.
        /// </summary>
        public static string Chain(ISldWorks app, ChainSize size, int links, string sprockets, double r1, double r2, double c, double gap)
        {
            double h = size.PlateHeightIn * In / 2, t = size.PlateThickIn * In;
            Action<ISketchManager> band = sk => { Loop(sk, r1 - h, r2 - h, c); Loop(sk, r1 + h, r2 + h, c); };
            return Ensure(app, $"Chain {size.Name} {links} links ({sprockets} at {Fmt(c / In)}, {Fmt(gap / In)} teeth)", doc =>
            {
                Extrude(doc, band, t, false);
                Extrude(doc, band, t, false, t + gap);
            });
        }

        /// <summary>
        /// A hexagon <paramref name="af"/> across the flats (m), centred on the origin, as six lines with corners at
        /// AF/sqrt(3). Not CreatePolygon: it always puts its point on a corner whatever its "inscribed" flag says, so
        /// a 0.5" shaft came out 0.433" across the flats (found 2026-12-14).
        /// </summary>
        private static void Hexagon(ISketchManager sk, double af)
        {
            double rc = af / Math.Sqrt(3);
            for (int i = 0; i < 6; i++)
            {
                double a0 = i * Math.PI / 3, a1 = (i + 1) * Math.PI / 3;
                sk.CreateLine(rc * Math.Cos(a0), rc * Math.Sin(a0), 0, rc * Math.Cos(a1), rc * Math.Sin(a1), 0);
            }
        }

        /// <summary>Two arcs joined by their outside tangent lines: the outline of a belt round two pulleys.</summary>
        private static void Loop(ISketchManager sk, double r1, double r2, double c)
        {
            double nx = (r1 - r2) / c, ny = Math.Sqrt(Math.Max(0, 1 - nx * nx));
            double ux = r1 * nx, uy = r1 * ny;              // tangent point on circle 1 (top), bottom is (ux, -uy)
            double vx = c + r2 * nx, vy = r2 * ny;          // tangent point on circle 2 (top)
            sk.CreateArc(0, 0, 0, ux, uy, 0, ux, -uy, 0, 1);      // round the left, counter-clockwise
            sk.CreateArc(c, 0, 0, vx, -vy, 0, vx, vy, 0, 1);      // round the right, counter-clockwise
            sk.CreateLine(ux, uy, 0, vx, vy, 0);
            sk.CreateLine(ux, -uy, 0, vx, -vy, 0);
        }

        public static string Fmt(double inches)
        {
            double r = Math.Round(inches * 1000) / 1000;
            return r.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "in";
        }


        // ---------------------------------------------------------------- McMaster-Carr parts (configurable)

        /// <summary>A part file and the configuration to insert.</summary>
        internal sealed class HwPart { public string Path, Config, Pn; }

        /// <summary>18-8 button head screw: one file per size, a configuration per stock length named
        /// "0.5in (92949A265)", with PartNo/Description/Vendor/Material properties for the BOM.</summary>
        public static HwPart McScrew(ISldWorks app, ScrewSize s, Stock st)
        {
            var sc = McMaster.Screws[McMaster.Key(s)];
            string path = Path.Combine(Folder, $"BHCS {s.FileTag} 18-8 (McMaster {sc.Family}).SLDPRT");
            string cfg = $"{Fmt(st.LengthIn)} ({st.Pn})";
            EnsureConfig(app, path, cfg, st.LengthIn, doc =>
            {
                var len = Extrude(doc, sk => sk.CreateCircleByRadius(0, 0, 0, s.Major * In / 2), st.LengthIn * In, false);
                Extrude(doc, sk => sk.CreateCircleByRadius(0, 0, 0, sc.HeadDia * In / 2), sc.HeadHeight * In, true);
                return len;
            }, Props(st.Pn, $"Button head hex drive screw, {s.Name} x {Frac(st.LengthIn)}\", {sc.Material}", sc.Material));
            return new HwPart { Path = path, Config = cfg, Pn = st.Pn };
        }

        /// <summary>18-8 nylon-insert locknut: one file per size, one configuration named by its part number.</summary>
        public static HwPart McNut(ISldWorks app, ScrewSize s)
        {
            var n = McMaster.Nuts[McMaster.Key(s)];
            string path = Path.Combine(Folder, $"Locknut {s.FileTag} 18-8 nylon-insert (McMaster {n.Pn}).SLDPRT");
            EnsureConfig(app, path, n.Pn, double.NaN, doc =>
            {
                Extrude(doc, sk => { Hexagon(sk, n.Af * In); sk.CreateCircleByRadius(0, 0, 0, s.Major * In / 2); }, n.Height * In, false);
                return null;
            }, Props(n.Pn, $"Nylon-insert locknut, {s.Name}, {n.Material}", n.Material));
            return new HwPart { Path = path, Config = n.Pn, Pn = n.Pn };
        }

        /// <summary>Aluminum round spacer: one file per size, a configuration per stock length.</summary>
        public static HwPart McSpacer(ISldWorks app, ScrewSize s, Stock st)
        {
            var sp = McMaster.Spacers[McMaster.Key(s)];
            string path = Path.Combine(Folder, $"Spacer {s.FileTag} aluminum {Fmt(sp.Od)} OD (McMaster 92510A).SLDPRT");
            string cfg = $"{Fmt(st.LengthIn)} ({st.Pn})";
            EnsureConfig(app, path, cfg, st.LengthIn, doc =>
                Extrude(doc, sk =>
                {
                    sk.CreateCircleByRadius(0, 0, 0, sp.Od * In / 2);
                    sk.CreateCircleByRadius(0, 0, 0, sp.Id * In / 2);
                }, st.LengthIn * In, false),
                Props(st.Pn, $"Unthreaded round spacer, {Frac(sp.Od)}\" OD x {Frac(st.LengthIn)}\" long, for {s.Name}, {sp.Material}", sp.Material));
            return new HwPart { Path = path, Config = cfg, Pn = st.Pn };
        }

        private static Dictionary<string, string> Props(string pn, string desc, string material) => new Dictionary<string, string>
        {
            { "PartNo", pn }, { "Description", desc }, { "Vendor", "McMaster-Carr" }, { "Material", material },
        };

        /// <summary>
        /// Makes sure <paramref name="path"/> exists and has configuration <paramref name="cfg"/>. A new file is built
        /// with <paramref name="build"/> (which returns the feature whose depth is the length, or null), and its first
        /// configuration is named <paramref name="cfg"/>. An existing file gets the configuration added with the
        /// length set in that configuration only. Configurations already there are found without opening the file.
        /// Built/edited in a normal window (see the hidden-sketch rule), with the user's document re-activated before
        /// the part is closed.
        /// </summary>
        private static void EnsureConfig(ISldWorks app, string path, string cfg, double lengthIn, Func<IModelDoc2, IFeature> build,
                                         Dictionary<string, string> props)
        {
            bool exists = File.Exists(path);
            // Loaded (an assembly uses it, opened read-only): ask the loaded copy. Asking about the file on disk while
            // it's loaded and changed (another configuration shown) missed the configuration, so a bolt run re-added it,
            // failed to save the read-only part and skipped the bolt (2026-12-15).
            if (exists && app.GetOpenDocumentByName(path) is IModelDoc2 loaded && loaded.GetConfigurationByName(cfg) != null)
                return;
            object names = exists ? app.GetConfigurationNames(path) : null;
            var list = (names as string[]) ?? (names as object[])?.Cast<string>().ToArray() ?? new string[0];
            if (exists && list.Contains(cfg))
                return;

            MateLog.Write("step: hardware: " + System.IO.Path.GetFileName(path) + " [" + cfg + "] exists=" + exists +
                          " loaded=" + (app.GetOpenDocumentByName(path) != null) + " names on disk: " + string.Join(" | ", list));
            string active = (app.ActiveDoc as IModelDoc2)?.GetTitle();
            IModelDoc2 doc;
            bool wasOpen = false;
            if (!exists)
            {
                string template = app.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplatePart);
                if (string.IsNullOrEmpty(template) || !File.Exists(template))
                    throw new InvalidOperationException(
                        "SOLIDWORKS has no default part template, so BTR can't make hardware. Set one in Tools > Options > Default Templates.");
                doc = app.NewDocument(template, 0, 0, 0) as IModelDoc2;
            }
            else if (app.GetOpenDocumentByName(path) is IModelDoc2 open)
            {
                // Already loaded (e.g. inserted earlier, so open hidden): edit that copy. Calling OpenDoc6 on a file
                // that is already open threw RPC_E_SERVERFAULT and hung SOLIDWORKS (2026-12-15).
                doc = open;
                wasOpen = true;
                // Inserting opens hardware read-only; a new length has to be saved into it.
                try { if (doc.IsOpenedReadOnly()) doc.SetReadOnlyState(false); } catch { }
            }
            else
            {
                // Hidden: opening it in a visible window crashed SOLIDWORKS 2026 every time (access violation in
                // OpenDoc6, 2026-12-15), while a hidden open works. Adding a configuration isn't sketching, so the
                // hidden-sketch crash doesn't apply.
                int oe = 0, ow = 0;
                using (Inserter.Hidden(app))
                    doc = app.OpenDoc6(path, (int)swDocumentTypes_e.swDocPART, (int)swOpenDocOptions_e.swOpenDocOptions_Silent, "", ref oe, ref ow) as IModelDoc2;
            }
            if (doc == null) throw new InvalidOperationException("SOLIDWORKS couldn't open or make " + Path.GetFileName(path) + ".");

            try
            {
                MateLog.Write("step: hardware: got doc, building/adding config");
                if (!exists)
                {
                    var len = build(doc);
                    if (len != null) len.Name = "Length";
                    if (doc.GetActiveConfiguration() is IConfiguration first) first.Name = cfg;
                }
                else
                {
                    if (doc.ConfigurationManager.AddConfiguration2(cfg, "", "", 0, "", "", true) == null)
                        throw new InvalidOperationException($"Couldn't add configuration {cfg} to {Path.GetFileName(path)}.");
                    doc.ShowConfiguration2(cfg);
                    if (!double.IsNaN(lengthIn))
                    {
                        var dim = (((doc as IPartDoc)?.FeatureByName("Length") as IFeature)?.GetFirstDisplayDimension() as IDisplayDimension)?.GetDimension2(0);
                        if (dim == null) throw new InvalidOperationException($"{Path.GetFileName(path)} has no Length feature to size.");
                        dim.SetSystemValue3(lengthIn * In, (int)swSetValueInConfiguration_e.swSetValue_InSpecificConfigurations, new[] { cfg });
                    }
                }
                MateLog.Write("step: hardware: properties + save");
                var cpm = doc.Extension.CustomPropertyManager[cfg];
                foreach (var kv in props)
                    cpm.Add3(kv.Key, (int)swCustomInfoType_e.swCustomInfoText, kv.Value, (int)swCustomPropertyAddOption_e.swCustomPropertyReplaceValue);
                doc.ForceRebuild3(false);
                int e = 0, w = 0;
                bool ok = exists
                    ? doc.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref e, ref w)
                    : doc.Extension.SaveAs(path, (int)swSaveAsVersion_e.swSaveAsCurrentVersion, (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, ref e, ref w);
                if (!ok) throw new InvalidOperationException($"Couldn't save {Path.GetFileName(path)} (error {e}).");
            }
            finally
            {
                MateLog.Write("step: hardware: re-activate user doc + close");
                if (active != null) Inserter.EnsureActive(app, active);
                // By full path: CloseDoc(GetTitle()) silently left the new part open (2026-12-15). A part that was
                // already open before (in use by an assembly) stays open.
                if (!wasOpen) app.CloseDoc(path);
            }
        }

        /// <summary>1.5 → "1-1/2", 0.375 → "3/8" (to 1/64").</summary>
        public static string Frac(double inches)
        {
            int whole = (int)Math.Floor(inches + 1e-9);
            int n = (int)Math.Round((inches - whole) * 64);
            if (n == 64) { whole++; n = 0; }
            int d = 64;
            while (n > 0 && n % 2 == 0) { n /= 2; d /= 2; }
            if (n == 0) return whole.ToString();
            return (whole > 0 ? whole + "-" : "") + n + "/" + d;
        }

        // ---------------------------------------------------------------- building

        public static string Folder
        {
            get
            {
                var shared = Path.Combine(Settings.LibraryRoot, "_btr-hardware");
                try
                {
                    Directory.CreateDirectory(shared);
                    var probe = Path.Combine(shared, ".write-test");
                    File.WriteAllText(probe, ""); File.Delete(probe);
                    return shared;
                }
                catch
                {
                    var local = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),
                                             "BtrLibrary", "Hardware");
                    Directory.CreateDirectory(local);
                    return local;
                }
            }
        }

        private static string Ensure(ISldWorks app, string name, Action<IModelDoc2> build)
        {
            string path = Path.Combine(Folder, name + ".SLDPRT");
            if (File.Exists(path)) return path;
            return MakeAt(app, path, build);
        }

        /// <summary>Builds a new part with <paramref name="build"/> and saves it at <paramref name="path"/> (overwrites).</summary>
        internal static string MakeAt(ISldWorks app, string path, Action<IModelDoc2> build)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            string template = app.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplatePart);
            if (string.IsNullOrEmpty(template) || !File.Exists(template))
                throw new InvalidOperationException(
                    "SOLIDWORKS has no default part template, so BTR can't make hardware. Set one in Tools > Options > Default Templates.");

            // NOT hidden: sketching in a document made with DocumentVisible(false) crashed SOLIDWORKS 2026
            // (RPC_E_SERVERFAULT in SketchManager, 2026-12-14). The new part flashes up, then the user's document is
            // activated again BEFORE the part is closed (closing the active doc crashed it on 2026-11-18).
            string active = (app.ActiveDoc as IModelDoc2)?.GetTitle();
            var doc = app.NewDocument(template, 0, 0, 0) as IModelDoc2;
            if (doc == null) throw new InvalidOperationException("SOLIDWORKS couldn't make a new part for " + name + ".");

            try
            {
                build(doc);
                doc.ForceRebuild3(false);
                int e = 0, w = 0;
                if (!doc.Extension.SaveAs(path, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                                          (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, ref e, ref w))
                    throw new InvalidOperationException($"Couldn't save {name} (error {e}).");
            }
            finally
            {
                if (active != null) Inserter.EnsureActive(app, active);
                app.CloseDoc(File.Exists(path) ? path : doc.GetTitle());
            }
            return path;
        }

        /// <summary>One piece of a plate outline in the plate's own XY (metres): a line, an arc or a full circle.</summary>
        internal sealed class PlateSeg
        {
            public bool Arc, Circle;
            public double X1, Y1, X2, Y2;   // line ends; arc start/end
            public double Cx, Cy, R;        // arc/circle centre and radius
            public int Dir;                 // arc: 1 counter-clockwise, -1 clockwise
        }

        /// <summary>Plate side relative to its sketch: in front (+Z), behind (−Z) or centred on it.</summary>
        public enum PlateSide { Front, Back, Centred }

        /// <summary>
        /// A plate at <paramref name="path"/>: the outline and hole segments sketched on Front (same XY as the source
        /// sketch), extruded <paramref name="thickIn"/>, 6061, with a "BTR Plate" property. Always a new file.
        /// </summary>
        public static string Plate(ISldWorks app, string path, List<PlateSeg> segs, double thickIn, PlateSide side, string source, bool cornerAtOrigin = true)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            return MakeAt(app, path, doc =>
            {
                var front = FrontPlane(doc) ?? throw new InvalidOperationException("The part template has no Front plane.");
                doc.ClearSelection2(true);
                front.Select2(false, 0);
                var sk = doc.SketchManager;
                sk.InsertSketch(true);
                bool db = sk.AddToDB, show = sk.DisplayWhenAdded;
                sk.AddToDB = true;
                sk.DisplayWhenAdded = false;
                try
                {
                    foreach (var g in segs)
                    {
                        if (g.Circle) sk.CreateCircleByRadius(g.Cx, g.Cy, 0, g.R);
                        else if (g.Arc) sk.CreateArc(g.Cx, g.Cy, 0, g.X1, g.Y1, 0, g.X2, g.Y2, 0, (short)g.Dir);
                        else sk.CreateLine(g.X1, g.Y1, 0, g.X2, g.Y2, 0);
                    }
                }
                finally { sk.AddToDB = db; sk.DisplayWhenAdded = show; }
                FullyDefine(doc, cornerAtOrigin);
                int end = side == PlateSide.Centred ? (int)swEndConditions_e.swEndCondMidPlane : (int)swEndConditions_e.swEndCondBlind;
                var feat = doc.FeatureManager.FeatureExtrusion2(true, false, side == PlateSide.Back, end, 0, thickIn * In, 0,
                    false, false, false, false, 0, 0, false, false, false, false,
                    true, true, true, (int)swStartConditions_e.swStartSketchPlane, 0, false);
                if (feat == null)
                {
                    try { sk.InsertSketch(true); } catch { }
                    throw new InvalidOperationException("SOLIDWORKS couldn't extrude the plate: is the outline closed, with no overlapping lines?");
                }
                ((IFeature)feat).Name = "Plate";
                SetAluminum(doc);
                try
                {
                    doc.Extension.CustomPropertyManager[""].Add3("BTR Plate", (int)swCustomInfoType_e.swCustomInfoText,
                        $"{thickIn.ToString("0.####", Inv)}|{side}|{source}", (int)swCustomPropertyAddOption_e.swCustomPropertyReplaceValue);
                }
                catch { }
            });
        }

        /// <summary>
        /// Makes the open sketch black: the point on the origin (a corner, or a circle's centre) is tied to it, then
        /// SOLIDWORKS' Fully Define Sketch adds baseline dimensions and relations. Without the origin tie it added
        /// 17 dimensions and stayed blue; with it, fully defined (gusset trial, 2026-12-16). Failures only get logged.
        /// </summary>
        private static void FullyDefine(IModelDoc2 doc, bool cornerAtOrigin)
        {
            try
            {
                var sk = doc.SketchManager;
                doc.ClearSelection2(true);
                bool o1 = doc.Extension.SelectByID2("Point1@Origin", "EXTSKETCHPOINT", 0, 0, 0, false, 0, null, 0);
                bool o2 = doc.Extension.SelectByID2("", "SKETCHPOINT", 0, 0, 0, true, 0, null, 0);
                if (o1 && o2) doc.SketchAddConstraints("sgCOINCIDENT");
                doc.ClearSelection2(true);
                int rel = (int)(swSketchFullyDefineRelationType_e.swSketchFullyDefineRelationType_Horizontal
                              | swSketchFullyDefineRelationType_e.swSketchFullyDefineRelationType_Vertical
                              | swSketchFullyDefineRelationType_e.swSketchFullyDefineRelationType_Coincident
                              | swSketchFullyDefineRelationType_e.swSketchFullyDefineRelationType_Equal);
                int r = sk.FullyDefineSketch(true, true, rel, true, (int)swAutodimScheme_e.swAutodimSchemeBaseline, null,
                                             (int)swAutodimScheme_e.swAutodimSchemeBaseline, null,
                                             (int)swAutodimHorizontalPlacement_e.swAutodimHorizontalPlacementBelow,
                                             (int)swAutodimVerticalPlacement_e.swAutodimVerticalPlacementLeft);
                var status = (swConstrainedStatus_e)(sk.ActiveSketch?.GetConstrainedStatus() ?? 0);
                if (status != swConstrainedStatus_e.swFullyConstrained)
                    MateLog.Write($"plate sketch: origin tie {o1}/{o2}, Fully Define {(swAutodimStatus_e)r}, sketch {status}");
            }
            catch (Exception ex) { MateLog.Write("plate sketch: Fully Define failed: " + ex.Message); }
        }

        /// <summary>Sketches on the Front plane and extrudes blind (reverse = toward -Z).</summary>
        private static IFeature Extrude(IModelDoc2 doc, Action<ISketchManager> draw, double depth, bool reverse, double startOffset = 0)
        {
            var front = FrontPlane(doc) ?? throw new InvalidOperationException("The part template has no Front plane.");
            doc.ClearSelection2(true);
            front.Select2(false, 0);
            var sk = doc.SketchManager;
            sk.InsertSketch(true);
            bool db = sk.AddToDB, show = sk.DisplayWhenAdded;
            sk.AddToDB = true;
            sk.DisplayWhenAdded = false;
            try { draw(sk); }
            finally { sk.AddToDB = db; sk.DisplayWhenAdded = show; }

            var feat = doc.FeatureManager.FeatureExtrusion2(true, false, reverse,
                (int)swEndConditions_e.swEndCondBlind, 0, depth, 0,
                false, false, false, false, 0, 0, false, false, false, false,
                true, true, true, startOffset > 0 ? (int)swStartConditions_e.swStartOffset : (int)swStartConditions_e.swStartSketchPlane, startOffset, false);
            if (feat == null)
            {
                try { sk.InsertSketch(true); } catch { }
                throw new InvalidOperationException("SOLIDWORKS couldn't build the hardware part.");
            }
            return feat as IFeature;
        }

        /// <summary>The first reference plane in the tree is Front in every template, whatever the language.</summary>
        private static IFeature FrontPlane(IModelDoc2 doc) => RefPlane(doc, 0);

        /// <summary>The n-th reference plane in the tree: Front, Top, Right in every template, whatever the language.</summary>
        private static IFeature RefPlane(IModelDoc2 doc, int n)
        {
            for (var f = doc.FirstFeature() as IFeature; f != null; f = f.GetNextFeature() as IFeature)
                if (f.GetTypeName2() == "RefPlane" && n-- == 0) return f;
            return null;
        }
    }
}
