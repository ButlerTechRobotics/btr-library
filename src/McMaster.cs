using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace BtrLibrary
{
    /// <summary>One stock length with its McMaster part number.</summary>
    internal sealed class Stock
    {
        public double LengthIn;
        public string Pn;
    }

    /// <summary>
    /// The team's hardware from McMaster-Carr (manifest/hardware.json, shipped next to the DLL): 18-8 stainless
    /// button head screws, 18-8 nylon-insert locknuts and aluminum round spacers for 8-32, 10-32 and 1/4-20, with
    /// head/nut/spacer sizes and every stock length's part number. Read from mcmaster.com on 2026-12-15.
    /// Sizes it doesn't list (e.g. #4-40) fall back to the generic generated hardware.
    /// </summary>
    internal static class McMaster
    {
        internal sealed class ScrewSpec { public string Size, Family, Kind, Material; public double HeadDia, HeadHeight; public List<Stock> Lengths = new List<Stock>(); }
        internal sealed class NutSpec { public string Size, Pn, Kind, Material; public double Af, Height; }
        internal sealed class SpacerSpec { public string Size, Family, Kind, Material; public double Od, Id; public List<Stock> Lengths = new List<Stock>(); }

        public static readonly Dictionary<string, ScrewSpec> Screws = new Dictionary<string, ScrewSpec>();
        public static readonly Dictionary<string, NutSpec> Nuts = new Dictionary<string, NutSpec>();
        public static readonly Dictionary<string, SpacerSpec> Spacers = new Dictionary<string, SpacerSpec>();
        public static string LoadError;

        /// <summary>ScrewSize.Name ("#10-32") → catalogue key ("10-32").</summary>
        public static string Key(ScrewSize s) => s.Name.TrimStart('#');

        static McMaster()
        {
            try
            {
                string path = Path.Combine(Path.GetDirectoryName(typeof(McMaster).Assembly.Location), "hardware.json");
                if (!File.Exists(path)) { LoadError = "hardware.json isn't next to the add-in"; return; }
                var root = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(File.ReadAllText(path));
                var screw = (Dictionary<string, object>)root["screw"];
                foreach (var kv in (Dictionary<string, object>)screw["sizes"])
                {
                    var d = (Dictionary<string, object>)kv.Value;
                    Screws[kv.Key] = new ScrewSpec
                    {
                        Size = kv.Key, Family = (string)screw["family"], Kind = (string)screw["kind"], Material = (string)screw["material"],
                        HeadDia = Num(d["headDia"]), HeadHeight = Num(d["headHeight"]), Lengths = Lengths(d["lengths"]),
                    };
                }
                var nut = (Dictionary<string, object>)root["nut"];
                foreach (var kv in (Dictionary<string, object>)nut["sizes"])
                {
                    var d = (Dictionary<string, object>)kv.Value;
                    Nuts[kv.Key] = new NutSpec
                    {
                        Size = kv.Key, Pn = (string)d["pn"], Kind = (string)nut["kind"], Material = (string)nut["material"],
                        Af = Num(d["af"]), Height = Num(d["height"]),
                    };
                }
                var sp = (Dictionary<string, object>)root["spacer"];
                foreach (var kv in (Dictionary<string, object>)sp["sizes"])
                {
                    var d = (Dictionary<string, object>)kv.Value;
                    Spacers[kv.Key] = new SpacerSpec
                    {
                        Size = kv.Key, Family = (string)sp["family"], Kind = (string)sp["kind"], Material = (string)sp["material"],
                        Od = Num(d["od"]), Id = Num(d["id"]), Lengths = Lengths(d["lengths"]),
                    };
                }
                Apply();
            }
            catch (Exception ex) { LoadError = "hardware.json: " + ex.Message; }
        }

        /// <summary>Makes ScrewSize's head/nut/spacer sizes the real McMaster ones, so planning (grip, gear clearance
        /// over screw heads) uses what actually gets built.</summary>
        private static void Apply()
        {
            foreach (var s in ScrewSize.All)
            {
                string k = Key(s);
                if (Screws.TryGetValue(k, out var sc)) { s.HeadD = sc.HeadDia; s.HeadH = sc.HeadHeight; }
                if (Nuts.TryGetValue(k, out var n)) { s.NutAF = n.Af; s.NutH = n.Height; }
                if (Spacers.TryGetValue(k, out var p)) { s.SpacerOD = p.Od; s.Clearance = p.Id; }
            }
        }

        /// <summary>Forces the static constructor (call before planning).</summary>
        public static bool Ready => LoadError == null && Screws.Count > 0;

        /// <summary>Shortest stock screw at least <paramref name="needIn"/> long, or null.</summary>
        public static Stock ScrewFor(ScrewSize s, double needIn) =>
            Screws.TryGetValue(Key(s), out var sc) ? sc.Lengths.Where(l => l.LengthIn >= needIn - 1e-6).OrderBy(l => l.LengthIn).FirstOrDefault() : null;

        /// <summary>The stock spacer closest to <paramref name="gapIn"/> (spacers come in 1/32"–1/16" steps).</summary>
        public static Stock SpacerFor(ScrewSize s, double gapIn) =>
            Spacers.TryGetValue(Key(s), out var sp) ? sp.Lengths.OrderBy(l => Math.Abs(l.LengthIn - gapIn)).FirstOrDefault() : null;

        private static double Num(object o) => Convert.ToDouble(o, System.Globalization.CultureInfo.InvariantCulture);

        private static List<Stock> Lengths(object o) =>
            ((object[])o).Cast<Dictionary<string, object>>()
                         .Select(d => new Stock { LengthIn = Num(d["length"]), Pn = (string)d["pn"] })
                         .OrderBy(s => s.LengthIn).ToList();
    }
}
