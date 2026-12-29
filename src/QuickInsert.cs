using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace BtrLibrary
{
    /// <summary>
    /// FRCShaper's part search (the A key): a small search box at the cursor. Type a part the way you'd say it
    /// ("20t gear", "1/2 hex bearing", "10-32 x 1.5"), pick a line with ↑ ↓, Enter. What's selected decides the
    /// lines at the top: two holes → the screw that fits; a motor mount → the motors that fit; a hole or hex →
    /// whatever you pick goes on it mated.
    /// </summary>
    internal sealed class QuickInsert : Form
    {
        private sealed class Line
        {
            public string Text, Sub;
            public bool Context;
            public Func<string> Run;   // returns a status message (null: the tool reported its own)
            public string Complete;    // picking it types this into the box instead of running
            public string Keys;        // extra search words for a tool line
        }

        private readonly ISldWorks _app;
        private readonly IModelDoc2 _doc;
        private readonly List<LibraryItem> _items;
        private readonly List<Sel> _sel;
        private readonly List<Line> _context = new List<Line>();
        private readonly List<Line> _tools = new List<Line>();
        private readonly bool _part;   // opened in a part: tools only (no library or generated parts)
        private readonly Action<string, bool> _status;
        private readonly TextBox _box = new TextBox();
        private readonly ListBox _list = new ListBox();
        private readonly Label _hint = new Label();
        private readonly float _s;
        private Font _fMain, _fSub;

        public static void Open(ISldWorks app, List<LibraryItem> items, Action<string, bool> status)
        {
            var doc = app.ActiveDoc as IModelDoc2;
            int type = doc?.GetType() ?? 0;
            if (type != (int)swDocumentTypes_e.swDocASSEMBLY && type != (int)swDocumentTypes_e.swDocPART)
            {
                status("Part search works in an assembly (and its tools in a part).", true);
                return;
            }
            bool part = type == (int)swDocumentTypes_e.swDocPART;
            var form = new QuickInsert(app, doc, items, part ? new List<Sel>() : Geo.ReadSelection(app, doc), status);
            var pos = Cursor.Position;
            var wa = Screen.FromPoint(pos).WorkingArea;
            form.Location = new Point(Math.Max(wa.Left, Math.Min(pos.X - 20, wa.Right - form.Width)),
                                      Math.Max(wa.Top, Math.Min(pos.Y - 20, wa.Bottom - form.Height)));
            form.Show(new SwOwner(app));
            form.Activate();
            form._box.Focus();
        }

        private QuickInsert(ISldWorks app, IModelDoc2 doc, List<LibraryItem> items, List<Sel> sel, Action<string, bool> status)
        {
            _app = app; _doc = doc; _items = items; _sel = sel; _status = status;
            _part = doc.GetType() == (int)swDocumentTypes_e.swDocPART;
            using (var g = CreateGraphics()) _s = g.DpiX / 96f;

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            KeyPreview = true;
            Size = new Size((int)(480 * _s), (int)(380 * _s));
            Padding = new Padding((int)(1 * _s));
            var p = Theme.P;
            BackColor = p.Accent;

            var inner = new Panel { Dock = DockStyle.Fill, BackColor = p.Panel, Padding = new Padding((int)(8 * _s)) };
            Controls.Add(inner);

            _box.BorderStyle = BorderStyle.None;
            _box.Font = BtrFonts.Ui(12f);
            _box.BackColor = p.Field; _box.ForeColor = p.Ink;
            var boxHost = new FieldHost(_box) { Dock = DockStyle.Top, Height = (int)(34 * _s) };

            _hint.Dock = DockStyle.Bottom;
            _hint.Height = (int)(22 * _s);
            _hint.Font = BtrFonts.Ui(8.5f);
            _hint.ForeColor = p.Ink2;
            _hint.TextAlign = ContentAlignment.MiddleLeft;

            _fMain = BtrFonts.UiMedium(10f);
            _fSub = BtrFonts.Ui(8.5f);
            _list.Dock = DockStyle.Fill;
            _list.BorderStyle = BorderStyle.None;
            _list.BackColor = p.Panel;
            _list.DrawMode = DrawMode.OwnerDrawFixed;
            _list.ItemHeight = (int)(40 * _s);
            _list.IntegralHeight = false;
            _list.DrawItem += DrawLine;
            _list.DoubleClick += (s, e) => RunSelected();

            inner.Controls.Add(_list);
            inner.Controls.Add(new Panel { Dock = DockStyle.Top, Height = (int)(6 * _s), BackColor = p.Panel });
            inner.Controls.Add(boxHost);
            inner.Controls.Add(_hint);

            if (!_part) BuildContext();
            BuildTools();
            _hint.Text = HintText();
            _box.TextChanged += (s, e) => Fill();
            KeyDown += OnKey;
            Deactivate += (s, e) => { if (!_running) Close(); };
            Fill();
        }

        private bool _running;

        // ---------------------------------------------------------------- lines

        private string HintText()
        {
            if (_part) return "↑↓ pick   Enter run   Esc close   ·   In a part: tools only. Parts go in from an assembly.";
            string what;
            if (_sel.Count == 0) what = "Nothing selected: the part goes in at the origin.";
            else if (_context.Count > 0) what = "Lines at the top use your selection.";
            else if (_sel.Exists(x => x.Round != null || x.Hex != null))
                what = _sel.Count == 1 ? "The part goes on the selected hole/shaft, mated." : $"One mated copy on each of the {_sel.Count} picks.";
            else what = "The selection isn't a hole, shaft or hex, so the part goes in at the origin.";
            return "↑↓ pick   Enter insert   Esc close   ·   " + what;
        }

        private void BuildContext()
        {
            // Tubes whose layout sketch lines changed since they were made (TubeCheck): first, whatever is selected.
            try
            {
                var tubes = TubeCheck.Check(_app, _doc);
                if (tubes.Stale > 0)
                    _context.Add(new Line
                    {
                        Context = true, Keys = "update tube tubes out of date",
                        Text = tubes.Stale == 1 ? "Update 1 out-of-date tube" : $"Update {tubes.Stale} out-of-date tubes",
                        Sub = "Their layout lines changed · resized and re-trimmed to the lines as they are now, one undo"
                              + (tubes.Gone > 0 ? $" · {tubes.Gone} tube(s) lost their line: delete those yourself" : ""),
                        Run = () => TubeCheck.Update(_app, _doc),
                    });
            }
            catch (Exception ex) { MateLog.Write("tube check (popup): " + ex.Message); }

            // A closed sketch outline: a real plate part from it (an assembly sketch can't be extruded).
            var plateNotes = new List<string>();
            var plates = PlateSketch.Read(_app, _doc, plateNotes);
            if (plates.Count > 0)
                _context.Add(new Line
                {
                    Context = true,
                    Text = plates.Count == 1 ? $"Plate from this sketch ({plates[0].WIn:0.##}\" x {plates[0].HIn:0.##}\")" : $"{plates.Count} plates from these sketch outlines",
                    Sub = "A real 6061 part from the closed outline, its inner loops as holes · placed on the sketch · pick thickness and side",
                    Run = () => PlateSketch.Run(_app, _doc, plates, plateNotes),
                });
            else if (plateNotes.Count > 0)
                _context.Add(new Line { Context = true, Text = "Plate from sketch: nothing to make", Sub = plateNotes[0], Run = null });

            // Layout sketch lines: a box tube on each, mated to it.
            var tubeLines = TubeFrame.ReadLines(_app, _doc);
            if (tubeLines.Count > 0)
                _context.Add(new Line
                {
                    Context = true,
                    Text = $"Box tube along {(tubeLines.Count == 1 ? "this sketch line" : tubeLines.Count + " sketch lines")} ("
                           + string.Join(", ", tubeLines.Take(4).Select(t => Hardware.Fmt(t.LengthIn).Replace("in", "\""))) + (tubeLines.Count > 4 ? ", …" : "") + ")",
                    Sub = "Made to each line's length and mated to it · pick size, wall, holes and which way the wide side faces",
                    Run = () => TubeFrame.Run(_app, _doc, tubeLines),
                });

            // Motor mount: middle hole + a bolt hole of its circle.
            var mount = Motors.Mount(_sel);
            if (mount != null)
            {
                foreach (var m in Motors.Fitting(_items, mount.CircleIn))
                {
                    var item = m;
                    _context.Add(new Line
                    {
                        Context = true, Text = item.Name + " on this mount",
                        Sub = $"{mount.CircleIn:0.###}\" bolt circle · lined up and mated",
                        Run = () => InsertMotor(item, mount),
                    });
                }
                if (_context.Count == 0)
                    _context.Add(new Line { Context = true, Text = $"No library motor fits a {mount.CircleIn:0.###}\" bolt circle", Sub = "Sync, or add the motor's CAD to the library", Run = null });
                return;
            }

            // A flat on each of two hex shafts: the gear pairs that mesh at that distance.
            if (_sel.Count == 2 && _sel.All(x => x.Hex != null && !x.Hex.Bore))
            {
                var ax = _sel.Select((x, i) => new GearAxis { ShaftHex = x.Hex, O = x.Hex.C, A = x.Hex.A, Placed = true, Label = i == 0 ? "first" : "second" }).ToList();
                if (Gears.Parallel(ax[0], ax[1]))
                {
                    double d = Gears.Distance(ax[0], ax[1]);
                    var fam = Gears.Family(_items, Bore.Hex);
                    foreach (var pr in Gears.Pairs(fam, fam, d))
                    {
                        var p = pr;
                        _context.Add(new Line
                        {
                            Context = true,
                            Text = $"{p.Item1.Teeth}T + {p.Item2.Teeth}T gears ({(double)p.Item2.Teeth / p.Item1.Teeth:0.##}:1)",
                            Sub = $"{p.Item1.Teeth}T on the first shaft you picked · {d:0.###}\" apart · 20DP",
                            Run = () => BuildGears(p.Item1, ax[0], p.Item2, ax[1]),
                        });
                    }
                    foreach (var opt in Belts.Options(Belts.All(_items), Bore.Hex, Bore.Hex, d))
                    {
                        var o = opt;
                        _context.Add(new Line
                        {
                            Context = true,
                            Text = $"{o.A.Teeth}T + {o.B.Teeth}T pulleys, {o.BeltTeeth}T {o.A.Profile} belt ({(double)o.B.Teeth / o.A.Teeth:0.##}:1)",
                            Sub = $"{o.A.Teeth}T on the first shaft · {o.A.WidthMm} mm wide · belt made for {o.NominalCIn:0.###}\", shafts are {d:0.###}\"",
                            Run = () => BuildBelt(o, ax[0], ax[1]),
                        });
                    }
                    if (_context.Count == 0)
                        _context.Add(new Line { Context = true, Text = $"No gears or belt in the library fit {d:0.###}\" apart", Sub = "20DP gears: (teeth + teeth) / 40\" · belts: 5-tooth stock lengths", Run = null });
                    return;
                }
            }

            // One flat face, or one clearance hole: bolt it (and the face's whole hole pattern) through whatever is behind.
            // Planning looks at every part, so it only happens when the line is picked.
            if (_sel.Count == 1)
            {
                var one = _sel[0];
                if (one.Flat != null && one.Hex == null)
                    _context.Add(new Line
                    {
                        Context = true, Text = "Bolt the holes in this face",
                        Sub = "Screws through the lined-up holes behind · locknuts, or into tapped holes · a list to check first",
                        Run = () => Bolting.Run(_app, _doc, one),
                    });
                else if (one.Round != null && one.Round.Concave && ScrewSize.ForHole(one.Round.DiaIn) is ScrewSize hs)
                    _context.Add(new Line
                    {
                        Context = true, Text = $"Bolt this hole ({hs.Name})",
                        Sub = "Head on the side you clicked · through the lined-up holes · locknut, or into a tapped hole",
                        Run = () => Bolting.Run(_app, _doc, one),
                    });
            }

            // Head hole(s) + far hole/face: screw, nut, spacer.
            if (_sel.Count >= 2)
            {
                var jobs = Fasteners.Plan(_sel, out string why);
                if (jobs != null)
                {
                    var first = jobs[0];
                    _context.Add(new Line
                    {
                        Context = true,
                        Text = (jobs.Count > 1 ? $"{jobs.Count}x " : "") + first.Describe(),
                        Sub = $"{first.GripIn:0.###}\" grip · nut on the far face" + (jobs.Any(j => j.GapIn > 0) ? " · spacer fills the gap" : ""),
                        Run = () => BuildBolts(jobs),
                    });
                }
            }
        }

        private void Fill()
        {
            var q = _box.Text.Trim();
            var lines = new List<Line>();
            if (q.Length == 0) { lines.AddRange(_context); lines.AddRange(_tools); }
            else if (!_part)
            {
                // "10-32 x 1.5": a generated screw.
                var screw = ParseScrew(q);
                if (screw != null) lines.Add(screw);
                // "2x1 x 24", "box tube 1x1x1/8 x 12": a generated hole-patterned tube.
                lines.AddRange(ParseTube(q));
            }
            if (q.Length > 0)
                lines.AddRange(_tools.Where(t => Search.Matches(t.Text + " " + t.Keys, q)));

            if (!_part)
                foreach (var item in Search.Find(_items, q).Take(60))
                {
                    var it = item;
                    lines.Add(new Line { Text = it.Name, Sub = it.Vendor + " · " + it.Category, Run = () => InsertItem(it) });
                }
            if (q.Length > 0) lines.AddRange(_context.Where(c => Search.Matches(c.Text, q)));

            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (var l in lines) _list.Items.Add(l);
            if (_list.Items.Count > 0) _list.SelectedIndex = 0;
            _list.EndUpdate();
        }

        private Line ParseScrew(string q)
        {
            var m = Regex.Match(q.ToLowerInvariant(), @"^(?:shcs\s*)?(#?4-40|#?8-32|#?10-32|1/4-20)\s*x\s*([\d./]+)\s*(?:""|in)?\s*(?:shcs)?$");
            if (!m.Success) return null;
            var name = m.Groups[1].Value.StartsWith("1/4") ? "1/4-20" : "#" + m.Groups[1].Value.TrimStart('#');
            var size = ScrewSize.All.FirstOrDefault(s => s.Name == name);
            double len = Search.ParseInches(m.Groups[2].Value);
            if (size == null || len <= 0 || len > 8) return null;
            return new Line
            {
                Text = $"{size.Name} x {Hardware.Fmt(len).Replace("in", "\"")} socket head cap screw",
                Sub = "Made for you · mated into the selected hole",
                Run = () => InsertGenerated(Hardware.Screw(_app, size, len), $"{size.Name} x {len}\" screw"),
            };
        }

        /// <summary>
        /// The BTR tools, always listed under the selection's lines (and found by name when typing). A tool that needs
        /// a selection it doesn't have is greyed, with what to select in its second line.
        /// </summary>
        private void BuildTools()
        {
            const string T = "BTR tool · ";
            if (_part)
            {
                var face = SelectedFace(_doc);
                bool flat = face != null && ((ISurface)face.GetSurface()).IsPlane();
                _tools.Add(new Line
                {
                    Text = "Lighten this face", Keys = "lighten pocket isogrid ribs weight",
                    Sub = T + (flat ? "Pockets and ribs cut into the plate, with a preview to tune first" : "Select the plate's flat face first, then press A"),
                    Run = flat ? () => { LightenSw.Run(_app, _status); return (string)null; } : (Func<string>)null,
                });
                _tools.Add(new Line { Text = "Box tube, bolts, gears, belts, motors", Keys = "tube bolt gear belt chain motor auto assemble screw", Sub = T + "Press A in an assembly for these", Run = null });
                return;
            }

            _tools.Add(new Line
            {
                Text = "Box tube", Keys = "tube box frame rail 2x1 1x1", Complete = "2x1 x ",
                Sub = T + "Hole-patterned 6061 tube · type size and length (2x1 x 24), or select layout sketch lines first",
            });

            var one = _sel.Count == 1 ? _sel[0] : null;
            bool plate = one != null && one.Flat != null && one.Hex == null && one.Comp != null;
            _tools.Add(new Line
            {
                Text = plate ? "Lighten this plate" : "Lighten a plate", Keys = "lighten pocket isogrid ribs weight",
                Sub = T + (plate ? "Opens the plate's part with this face selected, then the Lighten preview" : "Select the plate's flat face first, then press A"),
                Run = plate ? () => { LightenSw.RunOnComponent(_app, _doc, one.Comp, one.Flat.Face, _status); return (string)null; } : (Func<string>)null,
            });
            _tools.Add(new Line
            {
                Text = "Auto-assemble (Shift+A)", Keys = "auto assemble gearbox motor bearing shaft plate",
                Sub = T + "Finds the plates' holes and plans motors, bearings, shafts, gears and screws · a list to check first",
                Run = () => { AutoAssembler.Run(_app, _items, _status); return (string)null; },
            });
            if (!_context.Exists(c => c.Text.StartsWith("Bolt ")))
                _tools.Add(new Line { Text = "Bolt holes", Keys = "bolt screw nut locknut tapped", Sub = T + "Select a plate's face or one hole, then press A", Run = null });
            if (_sel.Count < 2)
                _tools.Add(new Line { Text = "Gears, belt or chain", Keys = "gear belt chain pulley sprocket ratio", Sub = T + "Select two holes or shafts on parallel axes, then press A", Run = null });
            _tools.Add(new Line { Text = "Screw by size", Keys = "screw shcs bolt", Complete = "10-32 x ", Sub = T + "Type size and length (10-32 x 1.5) · goes in the selected hole" });
        }

        private static IFace2 SelectedFace(IModelDoc2 doc)
        {
            try
            {
                var sm = (ISelectionMgr)doc.SelectionManager;
                return sm.GetSelectedObjectCount2(-1) == 1 ? sm.GetSelectedObject6(1, -1) as IFace2 : null;
            }
            catch { return null; }
        }

        /// <summary>
        /// "2x1 x 24" or "box tube 1x1x1/8 x 12": a line per choice of wall (1/16" and 1/8" unless one was typed) and,
        /// for a rectangular tube, of drilled faces (all, the wide faces only, the narrow faces only).
        /// </summary>
        private List<Line> ParseTube(string q)
        {
            var lines = new List<Line>();
            var t = Regex.Replace(q.ToLowerInvariant(), @"\b(box|tube|tubing)\b|""|\bin\b", " ").Trim();
            bool asked = Regex.IsMatch(q.ToLowerInvariant(), @"\b(box|tube)");
            var m = Regex.Match(t, @"^(\d*\.?\d+)\s*x\s*(\d*\.?\d+)(?:\s*x\s*([\d./]+))?\s*(?:x|\s)\s*([\d./]+)$");
            if (!m.Success)
            {
                if (asked) lines.Add(new Line { Text = "Box tube: type its size and length", Sub = "e.g. 2x1 x 24 · 1x1x1/8 x 12 (both walls are offered unless you type one)", Run = null });
                return lines;
            }
            double w = Search.ParseInches(m.Groups[1].Value), h = Search.ParseInches(m.Groups[2].Value);
            double len = Search.ParseInches(m.Groups[4].Value);
            var walls = m.Groups[3].Success ? new[] { Search.ParseInches(m.Groups[3].Value) } : new[] { 0.0625, 0.125 };
            if (w < 0.5 || h < 0.5 || w > 4 || h > 4 || len <= 0 || len > 120) return lines;
            bool square = Math.Abs(w - h) < 1e-6;
            var holeKinds = square ? new[] { Hardware.TubeHoles.All } : new[] { Hardware.TubeHoles.All, Hardware.TubeHoles.Wide, Hardware.TubeHoles.Narrow };
            double wide = Math.Max(w, h), narrow = Math.Min(w, h);
            int perRow = Hardware.TubeStations(len).Length;
            foreach (var wall in walls)
            {
                if (wall <= 0 || wall > 0.25 || wall >= Math.Min(w, h) / 2) continue;
                foreach (var hk in holeKinds)
                {
                    var holes = hk; var wl = wall;
                    string where = hk == Hardware.TubeHoles.All ? "holes on every face"
                                 : hk == Hardware.TubeHoles.Wide ? $"holes on the {wide:0.###}\" faces only"
                                 : $"holes on the {narrow:0.###}\" faces only";
                    string size = $"{w:0.###}x{h:0.###}x{wl:0.####}";
                    lines.Add(new Line
                    {
                        Text = $"{w:0.###}x{h:0.###} box tube x {Hardware.Fmt(len).Replace("in", "\"")} · {Hardware.Frac(wl)}\" wall · {where}",
                        Sub = $"Made for you · 6061 aluminum · #10 holes on a 0.5\" grid, {perRow} per row · at the origin, along Z",
                        Run = () => InsertGenerated(Hardware.BoxTube(_app, w, h, wl, len, holes), $"{size} x {len:0.###}\" box tube", mate: false),
                    });
                }
            }
            return lines;
        }

        // ---------------------------------------------------------------- running

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { Close(); e.Handled = true; }
            else if (e.KeyCode == Keys.Enter) { RunSelected(); e.Handled = e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Up)
            {
                int n = _list.Items.Count;
                if (n > 0) _list.SelectedIndex = (Math.Max(0, _list.SelectedIndex) + (e.KeyCode == Keys.Down ? 1 : n - 1)) % n;
                e.Handled = e.SuppressKeyPress = true;
            }
        }

        private void RunSelected()
        {
            if (!(_list.SelectedItem is Line l)) return;
            if (l.Complete != null)
            {
                _box.Text = l.Complete;
                _box.SelectionStart = _box.Text.Length;
                _box.Focus();
                return;
            }
            if (l.Run == null) return;
            _running = true;
            Hide();
            var old = Cursor.Current;
            Cursor.Current = Cursors.WaitCursor;
            try { var msg = l.Run(); if (msg != null) _status(msg, false); }
            catch (Exception ex) { _status(ex.Message, true); }
            finally { Cursor.Current = old; Close(); }
        }

        private string InsertItem(LibraryItem item) => Inserter.Insert(_app, item, "", _sel);

        private string InsertGenerated(string path, string name, bool mate = true)
        {
            var targets = mate ? _sel.FindAll(t => t.Round != null || t.Hex != null) : new List<Sel>();
            int mated = 0; List<IComponent2> comps;
            using (Inserter.Undo(_doc, "BTR Insert " + name))
            {
                comps = Inserter.AddFile(_app, _doc, path, "", Math.Max(1, targets.Count));
                for (int i = 0; i < targets.Count; i++)
                    if (Mater.Mate(_app, _doc, comps[i], targets[i]) == null) mated++;
            }
            Inserter.Finish(_doc, comps);
            return targets.Count == 0 ? $"Inserted {name} at the origin." : $"Inserted {comps.Count}x {name}, {mated} mated.";
        }

        private string BuildBolts(List<BoltJob> jobs)
        {
            var added = new List<IComponent2>(); var problems = new List<string>(); int ok;
            using (Inserter.Undo(_doc, "BTR Bolts"))
                ok = Fasteners.Build(_app, _doc, jobs, added, problems);
            Inserter.Finish(_doc, added);
            return problems.Count == 0
                ? $"Put in {jobs.Count} screw(s) with nuts{(jobs.Any(j => j.GapIn > 0) ? " and spacers" : "")}. Ctrl+Z undoes it."
                : $"Put in {ok}/{jobs.Count} screws fully mated ({problems[0]}).";
        }

        private string BuildGears(GearItem ga, GearAxis a, GearItem gb, GearAxis b)
        {
            var added = new List<IComponent2>(); string problem;
            using (Inserter.Undo(_doc, $"BTR Gears {ga.Teeth}T+{gb.Teeth}T"))
                problem = Gears.Build(_app, _doc, ga, a, gb, b, added);
            Inserter.Finish(_doc, added);
            return problem == null
                ? $"{ga.Teeth}T and {gb.Teeth}T gears are on, in one plane. Slide them into place along the shafts."
                : $"Gears inserted: {problem}.";
        }

        private string BuildBelt(BeltOption o, GearAxis a, GearAxis b)
        {
            var added = new List<IComponent2>(); string problem;
            using (Inserter.Undo(_doc, $"BTR Belt {o.BeltTeeth}T"))
                problem = Belts.Build(_app, _doc, o, a, b, added);
            Inserter.Finish(_doc, added);
            return problem == null
                ? $"{o.A.Teeth}T and {o.B.Teeth}T pulleys and a {o.BeltTeeth}T belt are on. Slide them into place along the shafts."
                : $"Pulleys and belt inserted: {problem}.";
        }

        private string InsertMotor(LibraryItem item, MotorMount mount)
        {
            string problem; List<IComponent2> comps;
            using (Inserter.Undo(_doc, "BTR Motor " + item.Name))
            {
                comps = Inserter.AddComponents(_app, _doc, item, "", 1);
                problem = Motors.Mate(_app, _doc, comps[0], mount);
            }
            Inserter.Finish(_doc, comps);
            return problem == null ? $"{item.Name} is on the mount, lined up. Ctrl+Z undoes it." : $"{item.Name} inserted: {problem}.";
        }

        // ---------------------------------------------------------------- drawing

        private void DrawLine(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var l = (Line)_list.Items[e.Index];
            var p = Theme.P;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            var g = e.Graphics;
            using (var bg = new SolidBrush(sel ? Theme.Mix(p.Panel, p.Accent, 0.16f) : p.Panel)) g.FillRectangle(bg, e.Bounds);
            if (l.Context)
                using (var bar = new SolidBrush(p.Accent)) g.FillRectangle(bar, e.Bounds.X, e.Bounds.Y + 4 * _s, 3 * _s, e.Bounds.Height - 8 * _s);
            float x = e.Bounds.X + 10 * _s;
            TextRenderer.DrawText(g, l.Text, _fMain, new Rectangle((int)x, e.Bounds.Y + (int)(3 * _s), e.Bounds.Width - (int)(14 * _s), (int)(20 * _s)),
                l.Run == null ? p.Ink2 : p.Ink, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, l.Sub ?? "", _fSub, new Rectangle((int)x, e.Bounds.Y + (int)(21 * _s), e.Bounds.Width - (int)(14 * _s), (int)(17 * _s)),
                p.Ink2, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _fMain?.Dispose(); _fSub?.Dispose(); }
            base.Dispose(disposing);
        }

        /// <summary>SOLIDWORKS' main window as a WinForms owner, so the popup stays on top of it.</summary>
        internal sealed class SwOwner : IWin32Window
        {
            public SwOwner(ISldWorks app)
            {
                try { Handle = new IntPtr(((IFrame)app.Frame()).GetHWndx64()); } catch { Handle = IntPtr.Zero; }
            }
            public IntPtr Handle { get; }
        }
    }

    /// <summary>Search that reads parts the way people say them: 1/2, .5 and 0.500 all match.</summary>
    internal static class Search
    {
        private static readonly Dictionary<LibraryItem, string> Cache = new Dictionary<LibraryItem, string>();

        public static IEnumerable<LibraryItem> Find(List<LibraryItem> items, string query)
        {
            var words = Words(query);
            if (words.Length == 0) return Enumerable.Empty<LibraryItem>();
            return items.Where(i => Matches(TextOf(i), words))
                        .OrderBy(i => Norm(i.Name).StartsWith(words[0]) ? 0 : 1)
                        .ThenBy(i => i.Name, NaturalComparer.Instance);
        }

        public static bool Matches(string text, string query) => Matches(Norm(text), Words(query));

        private static bool Matches(string normText, string[] words) => words.All(w => normText.Contains(w));

        private static string[] Words(string q) =>
            Norm(q).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);

        private static string TextOf(LibraryItem i)
        {
            lock (Cache)
            {
                if (!Cache.TryGetValue(i, out var t)) Cache[i] = t = Norm(i.SearchText ?? i.Name);
                return t;
            }
        }

        /// <summary>Lower case, inches spelled one way: 1/2 → 0.5, .500 → 0.5, 1-1/8 → 1.125, quotes dropped.</summary>
        public static string Norm(string s)
        {
            s = (s ?? "").ToLowerInvariant().Replace("\"", " ").Replace("”", " ").Replace("(", " ").Replace(")", " ").Replace(",", " ");
            s = Regex.Replace(s, @"(\d+)-(\d+)/(\d+)", m => Num(double.Parse(m.Groups[1].Value) + double.Parse(m.Groups[2].Value) / double.Parse(m.Groups[3].Value)));
            s = Regex.Replace(s, @"(?<![\d.])(\d+)/(\d+)(?![\d])", m => Num(double.Parse(m.Groups[1].Value) / Math.Max(1, double.Parse(m.Groups[2].Value))));
            s = Regex.Replace(s, @"(?<![\d.])\.(\d+)", "0.$1");
            s = Regex.Replace(s, @"(\d+\.\d*?)0+(?!\d)", "$1");
            s = Regex.Replace(s, @"(\d+)\.(?!\d)", "$1");
            return s;
        }

        private static string Num(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);

        public static double ParseInches(string s)
        {
            var n = Norm(s).Trim();
            return double.TryParse(n, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
        }
    }
}
