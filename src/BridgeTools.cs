using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.CSharp;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace BtrLibrary
{
    /// <summary>
    /// The tools the Claude bridge offers. Anything that touches the SOLIDWORKS API runs on its UI thread through
    /// <see cref="_onUi"/>; pure calculations (gears, belts, library search) run on the bridge's own thread.
    /// SOLIDWORKS works in metres and radians; everything reported here is in inches (mm in brackets) unless it says otherwise.
    /// </summary>
    internal sealed class BridgeTools
    {
        public const string Instructions =
            "Drives SOLIDWORKS 2026 on this PC through the BTR Library add-in (FRC COTS parts library for teams 144 and 325). " +
            "Start with solidworks_status. Lengths are reported in inches (mm in brackets); the SOLIDWORKS API itself uses metres. " +
            "insert_part mates the part onto whatever the user has selected (holes, a round shaft, a hex flat) unless " +
            "mate_to_selection is false, so ask the user to select first, then call get_selection to check. " +
            "gear_pairs and belt_options answer from the team's parts library. run_csharp runs C# 5 against the SOLIDWORKS " +
            "API for anything the other tools don't cover (only when the user has allowed it in the pane's ⋯ menu).";

        private const double In = 0.0254;
        private readonly ISldWorks _app;
        private readonly Func<List<LibraryItem>> _items;
        private readonly Func<Func<object>, object> _onUi;
        private readonly Action<string> _status;
        private readonly Dictionary<string, Tool> _tools = new Dictionary<string, Tool>();

        private sealed class Tool
        {
            public string Name, Description;
            public Dictionary<string, object> Schema;
            public Func<Dictionary<string, object>, string> Run;
            public bool ReadOnly;
        }

        /// <param name="onUi">Runs a function on SOLIDWORKS's UI thread and returns its result (rethrows its exception).</param>
        /// <param name="status">Shows a line in the task pane's status bar (called on the bridge thread).</param>
        public BridgeTools(ISldWorks app, Func<List<LibraryItem>> items, Func<Func<object>, object> onUi, Action<string> status)
        {
            _app = app;
            _items = items;
            _onUi = onUi;
            _status = status ?? (_ => { });

            Add("solidworks_status", "SOLIDWORKS version, the active document (type, path, units, selection), and the parts library.",
                Schema(), a => Ui(Status), readOnly: true);

            Add("list_components", "Components in the active assembly: name, file, configuration, suppressed/fixed, and origin position in inches.",
                Schema(P("all_levels", "boolean", "Include components inside sub-assemblies (default false: top level only).")),
                a => Ui(() => Components(Json.Bool(a, "all_levels", false))), readOnly: true);

            Add("get_selection", "What the user has selected in the active document, with holes, shafts and hex flats measured (diameters, axes).",
                Schema(), a => Ui(Selection), readOnly: true);

            Add("search_library", "Search the BTR parts library the way a student would type it (\"20t gear\", \"1/2 hex bearing\", \"kraken\"; 1/2 = .5 = 0.500).",
                Schema(P("query", "string", "Search words.", true), P("limit", "integer", "Most results to return (default 25).")),
                a => SearchLibrary(Json.Str(a, "query", ""), (int)(Json.Num(a, "limit") ?? 25)), readOnly: true);

            Add("insert_part", "Insert a library part into the active assembly (or as a derived body into a part). With holes, a shaft or a hex flat " +
                "selected it goes on mated, one copy per selected hole; otherwise at the origin. One Ctrl+Z undoes it.",
                Schema(P("part", "string", "The part's library path (from search_library) or its exact name.", true),
                       P("configuration", "string", "Configuration to use (default: the file's default)."),
                       P("mate_to_selection", "boolean", "Mate onto the current selection (default true). False = at the origin.")),
                a => Ui(() => InsertPart(Json.Str(a, "part"), Json.Str(a, "configuration", ""), Json.Bool(a, "mate_to_selection", true))));

            Add("gear_pairs", "20DP spur gear pairs from the library that mesh at a centre distance (N1 + N2 = 40 × C).",
                Schema(P("center_distance_in", "number", "Centre-to-centre distance in inches.", true),
                       BoreP("bore_a", "Bore of the first gear (default hex)."), BoreP("bore_b", "Bore of the second gear (default hex).")),
                a => GearPairs(Json.Num(a, "center_distance_in") ?? 0, ParseBore(a, "bore_a"), ParseBore(a, "bore_b")), readOnly: true);

            Add("belt_options", "Timing belts. With center_distance_in: every pulley pair in the library with a stock belt (5-tooth steps) that fits " +
                "(0.020\" tight to 0.005\" loose). With pulley tooth counts too: the exact belt length and the stock belts either side.",
                Schema(P("center_distance_in", "number", "Centre-to-centre distance in inches.", true),
                       BoreP("bore_a", "Bore of pulley A (default hex)."), BoreP("bore_b", "Bore of pulley B (default hex)."),
                       P("teeth_a", "integer", "Pulley A teeth, for a direct calculation."), P("teeth_b", "integer", "Pulley B teeth."),
                       P("profile", "string", "HTD5 (default) or GT2, for the direct calculation.")),
                a => BeltOptions(a), readOnly: true);

            Add("new_document", "Start a new part or assembly from the default template (Tools › Options › Default Templates). It becomes the active document.",
                Schema(P("type", "string", "\"part\" or \"assembly\".", true)),
                a => Ui(() => NewDocument(Json.Str(a, "type", "part"))));

            Add("run_csharp", "Run C# 5 code (CodeDom, .NET Framework 4.8: no string interpolation, no => members) on SOLIDWORKS's UI thread. " +
                "The code is the body of `static object Run(ISldWorks app, IModelDoc2 doc, StringBuilder log)`: app = SOLIDWORKS, doc = the active " +
                "document (may be null), log.AppendLine(...) to report. Return a value or nothing. Usings: System, System.Linq, System.Text, " +
                "System.Collections.Generic, SolidWorks.Interop.sldworks, SolidWorks.Interop.swconst. Units are metres. Wrap edits in " +
                "doc.Extension.StartRecordingUndoObject() / FinishRecordingUndoObject2(\"name\", false) so one Ctrl+Z undoes them. " +
                "Never close or switch the user's active document. Only works if the user ticked \"Allow Claude to run code\".",
                Schema(P("code", "string", "The method body.", true)),
                a => RunCSharp(Json.Str(a, "code", "")));
        }

        // ================================================================ protocol side

        public List<object> List() => _tools.Values.Select(t =>
        {
            var d = new Dictionary<string, object> { ["name"] = t.Name, ["description"] = t.Description, ["inputSchema"] = t.Schema };
            if (t.ReadOnly) d["annotations"] = new Dictionary<string, object> { ["readOnlyHint"] = true };
            return (object)d;
        }).ToList();

        public Dictionary<string, object> Call(string name, Dictionary<string, object> args)
        {
            if (name == null || !_tools.TryGetValue(name, out var tool))
                return Text("Unknown tool: " + name, error: true);
            _status("Claude: " + name.Replace('_', ' ') + "…");
            try
            {
                var text = tool.Run(args);
                BridgeLog.Write(name + " ok");
                _status("Claude: " + FirstLine(text));
                return Text(text, error: false);
            }
            catch (Exception ex)
            {
                var e = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
                BridgeLog.Write(name + " failed: " + e);
                _status("Claude: " + name.Replace('_', ' ') + " failed");
                bool plain = e is InvalidOperationException || e is ArgumentException || e is TimeoutException;
                return Text(plain ? e.Message : e.GetType().Name + ": " + e.Message, error: true);
            }
        }

        private static string FirstLine(string s)
        {
            s = (s ?? "").Trim();
            int i = s.IndexOf('\n');
            s = i < 0 ? s : s.Substring(0, i).Trim();
            return s.Length > 120 ? s.Substring(0, 117) + "…" : s;
        }

        private static Dictionary<string, object> Text(string text, bool error) => new Dictionary<string, object>
        {
            ["content"] = new object[] { new Dictionary<string, object> { ["type"] = "text", ["text"] = text ?? "" } },
            ["isError"] = error,
        };

        private void Add(string name, string description, Dictionary<string, object> schema,
                         Func<Dictionary<string, object>, string> run, bool readOnly = false) =>
            _tools[name] = new Tool { Name = name, Description = description, Schema = schema, Run = run, ReadOnly = readOnly };

        private static KeyValuePair<string, Dictionary<string, object>> P(string name, string type, string description, bool required = false)
        {
            var d = new Dictionary<string, object> { ["type"] = type, ["description"] = description };
            if (required) d["x-required"] = true;
            return new KeyValuePair<string, Dictionary<string, object>>(name, d);
        }

        private static KeyValuePair<string, Dictionary<string, object>> BoreP(string name, string description)
        {
            var p = P(name, "string", description);
            p.Value["enum"] = new[] { "hex", "splinexs", "falcon", "8mm_key" };
            return p;
        }

        private static Dictionary<string, object> Schema(params KeyValuePair<string, Dictionary<string, object>>[] props)
        {
            var properties = new Dictionary<string, object>();
            var required = new List<string>();
            foreach (var p in props)
            {
                if (p.Value.Remove("x-required")) required.Add(p.Key);
                properties[p.Key] = p.Value;
            }
            var s = new Dictionary<string, object> { ["type"] = "object", ["properties"] = properties };
            if (required.Count > 0) s["required"] = required;
            return s;
        }

        private string Ui(Func<string> f) => (string)_onUi(() => f());

        private static string Len(double m) =>
            (m / In).ToString("0.###", CultureInfo.InvariantCulture) + "\" (" + (m * 1000).ToString("0.##", CultureInfo.InvariantCulture) + " mm)";
        private static string Pt(double[] p) => p == null ? "?" :
            "(" + string.Join(", ", p.Take(3).Select(v => (v / In).ToString("0.###", CultureInfo.InvariantCulture))) + ") in";
        private static string Dir(double[] v) => v == null ? "?" :
            "(" + string.Join(", ", v.Take(3).Select(x => x.ToString("0.###", CultureInfo.InvariantCulture))) + ")";

        private IModelDoc2 Active() =>
            _app.ActiveDoc as IModelDoc2 ?? throw new InvalidOperationException("No document is open in SOLIDWORKS.");

        // ================================================================ tools

        private string Status()
        {
            var sb = new StringBuilder();
            sb.AppendLine("SOLIDWORKS " + _app.RevisionNumber() + ", BTR Library " + typeof(BridgeTools).Assembly.GetName().Version.ToString(3));
            var doc = _app.ActiveDoc as IModelDoc2;
            if (doc == null) sb.AppendLine("No document open.");
            else
            {
                var type = (swDocumentTypes_e)doc.GetType();
                sb.AppendLine("Active: " + doc.GetTitle() + " (" + type.ToString().Replace("swDoc", "").ToLowerInvariant() + ")");
                var path = doc.GetPathName();
                sb.AppendLine("File: " + (string.IsNullOrEmpty(path) ? "(not saved yet)" : path));
                var unit = (swLengthUnit_e)doc.GetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swUnitsLinear);
                sb.AppendLine("Document units: " + unit.ToString().Replace("sw", ""));
                var cfg = doc.ConfigurationManager?.ActiveConfiguration?.Name;
                if (cfg != null) sb.AppendLine("Configuration: " + cfg);
                if (doc is IAssemblyDoc asm)
                    sb.AppendLine("Top-level components: " + Geo.Arr(asm.GetComponents(true)).Length);
                int sel = (doc.SelectionManager as ISelectionMgr)?.GetSelectedObjectCount2(-1) ?? 0;
                sb.AppendLine("Selected: " + sel + " item(s)");
            }
            var items = _items();
            sb.AppendLine("Library: " + items.Count + " parts in " + Settings.LibraryRoot);
            sb.Append("run_csharp: " + (Settings.BridgeCode ? "allowed" : "off (the user can allow it in the BTR pane › ⋯ › Claude bridge)"));
            return sb.ToString();
        }

        private string Components(bool allLevels)
        {
            var asm = Active() as IAssemblyDoc ?? throw new InvalidOperationException("The active document isn't an assembly.");
            var comps = Geo.Arr(asm.GetComponents(!allLevels)).OfType<IComponent2>().ToList();
            if (comps.Count == 0) return "The assembly is empty.";
            var root = Settings.LibraryRoot;
            var sb = new StringBuilder();
            sb.AppendLine(comps.Count + " component(s):");
            foreach (var c in comps.Take(500))
            {
                var path = c.GetPathName() ?? "";
                var xf = c.Transform2?.ArrayData as double[];
                var flags = new List<string>();
                if (c.IsSuppressed()) flags.Add("suppressed");
                if (c.IsFixed()) flags.Add("fixed");
                if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) flags.Add("library part");
                sb.Append("- ").Append(c.Name2);
                if (!string.IsNullOrEmpty(c.ReferencedConfiguration)) sb.Append(" [").Append(c.ReferencedConfiguration).Append(']');
                if (xf != null && xf.Length >= 12) sb.Append(" at ").Append(Pt(new[] { xf[9], xf[10], xf[11] }));
                if (flags.Count > 0) sb.Append(" (").Append(string.Join(", ", flags)).Append(')');
                sb.Append(" — ").AppendLine(path);
            }
            if (comps.Count > 500) sb.AppendLine("… and " + (comps.Count - 500) + " more.");
            return sb.ToString().TrimEnd();
        }

        private string Selection()
        {
            var doc = Active();
            var sm = doc.SelectionManager as ISelectionMgr;
            int n = sm?.GetSelectedObjectCount2(-1) ?? 0;
            if (n == 0) return "Nothing is selected.";
            var sb = new StringBuilder();
            sb.AppendLine(n + " selected:");
            for (int i = 1; i <= n; i++)
            {
                var t = (swSelectType_e)sm.GetSelectedObjectType3(i, -1);
                var comp = sm.GetSelectedObjectsComponent4(i, -1) as IComponent2;
                sb.AppendLine("- " + t.ToString().Replace("swSel", "").ToLowerInvariant() + (comp != null ? " on " + comp.Name2 : ""));
            }
            if (doc is IAssemblyDoc)
            {
                var geo = Geo.ReadSelection(_app, doc);
                if (geo.Count > 0) sb.AppendLine("Measured:");
                foreach (var s in geo)
                {
                    string on = s.Comp != null ? " on " + s.Comp.Name2 : "";
                    if (s.Hex != null)
                        sb.AppendLine("- hex " + (s.Hex.Bore ? "bore" : "shaft") + " " + Len(s.Hex.AF) + " across flats, axis " + Dir(s.Hex.A) + " through " + Pt(s.Hex.C) + on);
                    else if (s.Round != null)
                        sb.AppendLine("- " + (s.Round.Concave ? "hole" : "round shaft/boss") + " Ø" + Len(s.Round.R * 2) + ", axis " + Dir(s.Round.A) + " through " + Pt(s.Round.O) + on);
                    else if (s.Flat != null)
                        sb.AppendLine("- flat face, normal " + Dir(s.Flat.N) + " through " + Pt(s.Flat.P) + on);
                }
            }
            return sb.ToString().TrimEnd();
        }

        private string SearchLibrary(string query, int limit)
        {
            var items = _items();
            if (items.Count == 0) return "The library is empty on this PC. The user can click Sync in the BTR pane.";
            var found = Search.Find(items, query).ToList();
            if (found.Count == 0) return "No parts match \"" + query + "\".";
            var sb = new StringBuilder();
            sb.AppendLine(found.Count + " match(es)" + (found.Count > limit ? ", first " + limit : "") + ":");
            foreach (var i in found.Take(Math.Max(1, limit)))
                sb.AppendLine("- " + i.Name + " | " + i.Vendor + " › " + i.Category + " | " + i.Path);
            return sb.ToString().TrimEnd();
        }

        private LibraryItem Resolve(string part)
        {
            if (string.IsNullOrWhiteSpace(part)) throw new ArgumentException("Give the part's library path or name.");
            var items = _items();
            var hit = items.FirstOrDefault(i => string.Equals(i.Path, part, StringComparison.OrdinalIgnoreCase))
                   ?? items.FirstOrDefault(i => string.Equals(i.Name, part, StringComparison.OrdinalIgnoreCase));
            if (hit != null) return hit;
            var found = Search.Find(items, part).Take(6).ToList();
            if (found.Count == 1) return found[0];
            if (found.Count == 0) throw new ArgumentException("No library part matches \"" + part + "\". Try search_library.");
            throw new ArgumentException("\"" + part + "\" matches several parts; pass one path:\n" +
                string.Join("\n", found.Select(i => "- " + i.Name + " | " + i.Path)));
        }

        private string InsertPart(string part, string config, bool mate)
        {
            var item = Resolve(part);
            Active();
            return Inserter.Insert(_app, item, config, mate ? null : new List<Sel>());
        }

        private static Bore ParseBore(Dictionary<string, object> a, string key)
        {
            switch ((Json.Str(a, key, "hex") ?? "hex").ToLowerInvariant().Replace("-", "_").Replace(" ", "_"))
            {
                case "hex": return BtrLibrary.Bore.Hex;
                case "splinexs": case "spline_xs": case "kraken": return BtrLibrary.Bore.SplineXS;
                case "falcon": return BtrLibrary.Bore.Falcon;
                case "8mm_key": case "8mm": case "neo": case "vortex": return BtrLibrary.Bore.Key8mm;
                default: throw new ArgumentException(key + " must be hex, splinexs, falcon or 8mm_key.");
            }
        }

        private string GearPairs(double cIn, Bore a, Bore b)
        {
            if (cIn <= 0) throw new ArgumentException("center_distance_in must be more than 0.");
            var items = _items();
            var sb = new StringBuilder();
            sb.AppendLine("20DP at " + cIn.ToString("0.####", CultureInfo.InvariantCulture) + "\": N1 + N2 = " +
                          (cIn * 40).ToString("0.##", CultureInfo.InvariantCulture) + " teeth.");
            var pairs = Gears.Pairs(Gears.Family(items, a), Gears.Family(items, b), cIn);
            if (pairs.Count == 0)
            {
                sb.Append("No pair in the library meshes there (" + a + " / " + b + " bores).");
                return sb.ToString();
            }
            foreach (var p in pairs)
                sb.AppendLine("- " + p.Item1.Teeth + "T (" + a + ") + " + p.Item2.Teeth + "T (" + b + "), " +
                    ((double)p.Item2.Teeth / p.Item1.Teeth).ToString("0.###", CultureInfo.InvariantCulture) + ":1 — " +
                    p.Item1.Item.Name + " | " + p.Item2.Item.Name);
            return sb.ToString().TrimEnd();
        }

        private string BeltOptions(Dictionary<string, object> a)
        {
            double cIn = Json.Num(a, "center_distance_in") ?? 0;
            if (cIn <= 0) throw new ArgumentException("center_distance_in must be more than 0.");
            var sb = new StringBuilder();

            int ta = (int)(Json.Num(a, "teeth_a") ?? 0), tb = (int)(Json.Num(a, "teeth_b") ?? 0);
            if (ta > 0 && tb > 0)
            {
                var prof = (Json.Str(a, "profile", "HTD5") ?? "HTD5").ToUpperInvariant() == "GT2" ? BeltProfile.GT2 : BeltProfile.HTD5;
                double pitch = Belts.PitchMm(prof) / 1000;
                double r1 = ta * pitch / Math.PI / 2, r2 = tb * pitch / Math.PI / 2;
                double teeth = Belts.Length(r1, r2, cIn * In) / pitch;
                if (double.IsNaN(teeth)) throw new ArgumentException("The pulleys overlap at that distance.");
                sb.AppendLine(ta + "T + " + tb + "T " + prof + " at " + cIn.ToString("0.####", CultureInfo.InvariantCulture) +
                              "\": exact belt " + teeth.ToString("0.##", CultureInfo.InvariantCulture) + " teeth.");
                int lo = (int)Math.Floor((teeth - 1e-6) / Belts.BeltStep) * Belts.BeltStep, hi = (int)Math.Ceiling((teeth + 1e-6) / Belts.BeltStep) * Belts.BeltStep;
                if (Math.Abs(teeth - Math.Round(teeth / Belts.BeltStep) * Belts.BeltStep) < 1e-3) lo = hi = (int)Math.Round(teeth / Belts.BeltStep) * Belts.BeltStep;
                foreach (var bt in new[] { lo, hi }.Distinct())
                {
                    double c = Belts.CenterFor(r1, r2, bt * pitch) / In;
                    if (!double.IsNaN(c))
                        sb.AppendLine("- " + bt + "T belt: C-C " + c.ToString("0.####", CultureInfo.InvariantCulture) + "\" (" +
                                      (cIn - c >= 0 ? "+" : "") + (cIn - c).ToString("0.####", CultureInfo.InvariantCulture) + "\" from yours)");
                }
            }

            var options = Belts.Options(Belts.All(_items()), ParseBore(a, "bore_a"), ParseBore(a, "bore_b"), cIn);
            if (options.Count == 0) sb.Append("No pulley pair in the library takes a stock belt at that distance.");
            else
            {
                sb.AppendLine("From the library:");
                foreach (var o in options)
                    sb.AppendLine("- " + o.Text("A", "B") + ", belt C-C " + o.NominalCIn.ToString("0.####", CultureInfo.InvariantCulture) + "\"");
            }
            return sb.ToString().TrimEnd();
        }

        private string NewDocument(string type)
        {
            bool asm = (type ?? "").StartsWith("asm", StringComparison.OrdinalIgnoreCase) ||
                       (type ?? "").StartsWith("assem", StringComparison.OrdinalIgnoreCase);
            var pref = asm ? swUserPreferenceStringValue_e.swDefaultTemplateAssembly : swUserPreferenceStringValue_e.swDefaultTemplatePart;
            var template = _app.GetUserPreferenceStringValue((int)pref);
            if (string.IsNullOrEmpty(template) || !System.IO.File.Exists(template))
                throw new InvalidOperationException("No default " + (asm ? "assembly" : "part") +
                    " template is set. In SOLIDWORKS: Tools › Options › System Options › Default Templates.");
            var doc = _app.NewDocument(template, 0, 0, 0) as IModelDoc2
                ?? throw new InvalidOperationException("SOLIDWORKS didn't create the document.");
            return "New " + (asm ? "assembly" : "part") + ": " + doc.GetTitle();
        }

        // ---------------------------------------------------------------- run_csharp

        /// <summary>
        /// Code that closes a window it opened leaves SOLIDWORKS to activate whatever window was behind it (on
        /// 2026-12-15 a concept block then went into the wrong assembly). So the document that was active before the
        /// code ran is made active again if it's still open. Returns a note for the output, or null if nothing changed.
        /// </summary>
        private string RestoreActive(IModelDoc2 before)
        {
            if (_app == null || before == null) return null;
            try
            {
                string title = before.GetTitle();
                var now = _app.ActiveDoc as IModelDoc2;
                if (now != null && string.Equals(now.GetTitle(), title, StringComparison.OrdinalIgnoreCase)) return null;
                int err = 0;
                if (_app.ActivateDoc3(title, false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref err) == null) return null;
                return "\n(" + title + " made active again: the code left " + (now == null ? "no document" : now.GetTitle()) + " active.)";
            }
            catch { return null; }   // the document was closed: nothing to go back to
        }

        private string RunCSharp(string code)
        {
            if (!Settings.BridgeCode)
                throw new InvalidOperationException("Running code is off. The user can turn it on in SOLIDWORKS: BTR pane › ⋯ › Claude bridge › Allow Claude to run code.");
            if (string.IsNullOrWhiteSpace(code)) throw new ArgumentException("code is empty.");

            var method = Compile(code);   // compile here, off the UI thread
            return Ui(() =>
            {
                var log = new StringBuilder();
                object result;
                var before = _app?.ActiveDoc as IModelDoc2;
                string restored = null;
                try { result = method.Invoke(null, new object[] { _app, before, log }); }
                catch (TargetInvocationException ex) when (ex.InnerException != null)
                {
                    restored = RestoreActive(before);
                    throw new InvalidOperationException((log.Length > 0 ? log.ToString().TrimEnd() + "\n" : "") +
                        "Exception: " + ex.InnerException.GetType().Name + ": " + ex.InnerException.Message + (restored ?? ""));
                }
                restored = RestoreActive(before);
                var text = log.ToString().TrimEnd() + (restored ?? "");
                if (result != null)
                {
                    string r = result is System.Collections.IEnumerable e && !(result is string)
                        ? string.Join(", ", e.Cast<object>().Select(o => Convert.ToString(o, CultureInfo.InvariantCulture)))
                        : Convert.ToString(result, CultureInfo.InvariantCulture);
                    text += (text.Length > 0 ? "\n" : "") + "Returned: " + r;
                }
                return text.Length > 0 ? text : "Done (no output).";
            });
        }

        internal static MethodInfo Compile(string body)
        {
            const string head =
                "using System;\nusing System.Linq;\nusing System.Text;\nusing System.Collections.Generic;\n" +
                "using SolidWorks.Interop.sldworks;\nusing SolidWorks.Interop.swconst;\n" +
                "public static class BtrSnippet {\npublic static object Run(ISldWorks app, IModelDoc2 doc, StringBuilder log) {\n#line 1\n";
            string source = head + body + "\n#line hidden\nreturn null;\n}\n}\n";

            using (var provider = new CSharpCodeProvider())
            {
                var options = new CompilerParameters { GenerateInMemory = true, GenerateExecutable = false, TreatWarningsAsErrors = false };
                options.ReferencedAssemblies.Add("System.dll");
                options.ReferencedAssemblies.Add("System.Core.dll");
                options.ReferencedAssemblies.Add(typeof(ISldWorks).Assembly.Location);
                options.ReferencedAssemblies.Add(typeof(swDocumentTypes_e).Assembly.Location);
                var results = provider.CompileAssemblyFromSource(options, source);
                var errors = results.Errors.Cast<CompilerError>().Where(e => !e.IsWarning).ToList();
                if (errors.Count > 0)
                    throw new InvalidOperationException("Compile failed (C# 5):\n" +
                        string.Join("\n", errors.Take(10).Select(e => "line " + e.Line + ": " + e.ErrorText)));
                return results.CompiledAssembly.GetType("BtrSnippet").GetMethod("Run");
            }
        }
    }
}
