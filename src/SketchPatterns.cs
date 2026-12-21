using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace BtrLibrary
{
    /// <summary>A motor face for a sketch pattern (vendor docs, 2026-12-16).</summary>
    internal sealed class MotorFace
    {
        public string Name;
        public double CircleIn, PilotIn;   // bolt circle; pilot boss (0 = not confirmed)
        public int Positions;              // hole positions round the circle (30° apart = 12)

        public static readonly MotorFace[] All =
        {
            // WCP docs: 11 #10-32 holes on a 2" circle, 30° apart; 3/4" pilot (shared with X44, CIM, NEO, Falcon).
            new MotorFace { Name = "Kraken X60", CircleIn = 2.0, PilotIn = 0.75, Positions = 12 },
            // WCP docs: 11 #10-32 holes on a 1.375" circle, 30° apart; 3/4" pilot.
            new MotorFace { Name = "Kraken X44", CircleIn = 1.375, PilotIn = 0.75, Positions = 12 },
            // REV docs: #10-32 on a 2" circle; NEO V1.1 / 2.0 output pilot 19.05 mm (0.75").
            new MotorFace { Name = "NEO", CircleIn = 2.0, PilotIn = 0.75, Positions = 12 },
            // REV docs: #10-32 on a 2" circle. Pilot not found in the docs: check the CAD.
            new MotorFace { Name = "NEO Vortex", CircleIn = 2.0, PilotIn = 0, Positions = 12 },
            // WCP docs list the Falcon's 2" #10-32 pattern and 3/4" pilot as the same as the X60's.
            new MotorFace { Name = "Falcon 500", CircleIn = 2.0, PilotIn = 0.75, Positions = 12 },
        };
    }

    /// <summary>
    /// Sketch patterns: while editing a 2D sketch, Shift+A (or ⋯ › Sketch pattern…) draws a motor bolt pattern, or two
    /// axles at the exact centre distance for a gear pair (20DP), a belt (HTD5/GT2) or a chain (#25/#35), with what
    /// goes at each axle (a point, a bearing bore, a motor pattern). Drawn at the selected sketch point (else the
    /// sketch origin), towards a second selected point (else the card's angle). Construction line + dimension for the
    /// centre distance, pitch circles as construction, relations so the pattern holds together when dragged.
    /// </summary>
    internal static class SketchPatterns
    {
        private const double In = 0.0254;
        public const double HoleIn = 0.196;   // #10 close-fit clearance, as the rest of the library

        public static void Open(ISldWorks app, Action<string, bool> status)
        {
            var doc = app.ActiveDoc as IModelDoc2;
            var sketch = doc?.SketchManager?.ActiveSketch;
            if (sketch == null) { status("Open a sketch first (edit or start one), then Shift+A for a sketch pattern.", true); return; }
            if (sketch.Is3D()) { status("Sketch patterns work in 2D sketches.", true); return; }

            // Where: the first selected sketch point/circle centre, towards the second.
            double[] a = { 0, 0 }, toward = null;
            try
            {
                var sm = (ISelectionMgr)doc.SelectionManager;
                var pts = new List<double[]>();
                for (int i = 1; i <= sm.GetSelectedObjectCount2(-1); i++)
                {
                    var o = sm.GetSelectedObject6(i, -1);
                    ISketchPoint sp = o as ISketchPoint;
                    if (sp == null && o is ISketchArc arc) sp = arc.GetCenterPoint2() as ISketchPoint;
                    if (sp == null) continue;
                    pts.Add(new[] { sp.X, sp.Y });
                }
                if (pts.Count > 0) a = pts[0];
                if (pts.Count > 1) toward = pts[1];
            }
            catch { }

            Pattern pick;
            using (var card = new PatternCard(toward != null))
            {
                if (card.ShowDialog(new QuickInsert.SwOwner(app)) != DialogResult.OK) { status("Sketch pattern cancelled.", false); return; }
                pick = card.Picked;
            }
            double angle = toward != null ? Math.Atan2(toward[1] - a[1], toward[0] - a[0]) : pick.AngleDeg * Math.PI / 180;
            try
            {
                string msg = Draw(app, doc, pick, a, angle);
                status(msg, false);
            }
            catch (Exception ex) { status("Couldn't draw the pattern: " + ex.Message, true); }
        }

        // ---------------------------------------------------------------- what to draw

        internal enum Kind { Motor, Gears, Belt, Chain }

        internal sealed class EndThing
        {
            public string Name;
            public double BoreIn;          // bearing bore, or 0
            public MotorFace Motor;        // or null
            public override string ToString() => Name;

            public static List<EndThing> Choices()
            {
                var l = new List<EndThing>
                {
                    new EndThing { Name = "Just a point" },
                    new EndThing { Name = "1.125\" bearing bore (1/2\" hex bearing)", BoreIn = 1.125 },
                    new EndThing { Name = "0.875\" bearing bore (3/8\" hex bearing)", BoreIn = 0.875 },
                };
                foreach (var m in MotorFace.All) l.Add(new EndThing { Name = m.Name + " motor pattern", Motor = m });
                return l;
            }
        }

        internal sealed class Pattern
        {
            public Kind Kind;
            public MotorFace Motor; public int Holes; public double RotateDeg, PilotHoleIn;   // motor
            public int TeethA, TeethB, BeltTeeth, Links; public double ExtraIn, WantIn = 4;  // pairs (Belt/Chain: picked from WantIn)
            public bool Gt2, Chain35;
            public EndThing AtA, AtB;
            public double AngleDeg;

            /// <summary>Centre distance (in) and the two pitch radii (in), or NaN when it can't be made.</summary>
            public double Center(out double ra, out double rb)
            {
                ra = rb = 0;
                switch (Kind)
                {
                    case Kind.Gears:
                        ra = TeethA / 40.0; rb = TeethB / 40.0;   // 20DP: pitch diameter = N / 20
                        return (TeethA + TeethB) / 40.0 + ExtraIn;
                    case Kind.Belt:
                    {
                        double p = (Gt2 ? 3 : 5) / 1000.0;   // m
                        ra = TeethA * p / (2 * Math.PI) / In; rb = TeethB * p / (2 * Math.PI) / In;
                        double fa = ra + 0.1, fb = rb + 0.1, pa = ra, pb = rb;   // flanges, as Belts.Options
                        return Pick(ra, rb, p, Belts.BeltStep, 30, (c) => Chains.Fits(fa * In, fb * In, pa * In, pb * In, c * In, 0.03 * In, 100), ref BeltTeeth);
                    }
                    case Kind.Chain:
                    {
                        double p = Chain35 ? 0.375 : 0.25;
                        ra = p / (2 * Math.Sin(Math.PI / TeethA)); rb = p / (2 * Math.Sin(Math.PI / TeethB));
                        double oa = p * (0.6 + 1 / Math.Tan(Math.PI / TeethA)) / 2, ob = p * (0.6 + 1 / Math.Tan(Math.PI / TeethB)) / 2;
                        double ra2 = ra, rb2 = rb;
                        return Pick(ra, rb, p * In, 1, 16, (c) => Chains.Fits(oa * In, ob * In, ra2 * In, rb2 * In, c * In, 0.05 * In, 120), ref Links);
                    }
                }
                return 0;
            }

            /// <summary>
            /// The stock belt (multiples of <paramref name="step"/> teeth) or whole-link chain whose exact centre distance
            /// is closest to <see cref="WantIn"/> and that clears and wraps as the auto-assembler requires. Returns that
            /// exact C (in): drawn as is, it sits dead centre of Shift+A's fit window, so the drive comes back
            /// perfectly tensioned (2026-12-16: the user types the distance they want, not tooth counts).
            /// </summary>
            private double Pick(double ra, double rb, double pitchM, int step, int min, Func<double, bool> fits, ref int count)
            {
                double best = double.NaN, bestErr = double.MaxValue; int bestN = 0;
                double want = Math.Max(WantIn, 0.1);
                double n0 = Belts.Length(ra * In, rb * In, want * In) / pitchM;
                int top = (int)(double.IsNaN(n0) ? min : n0) + 20 * step;
                for (int n = min; n <= top; n += step)
                {
                    double c = Belts.CenterFor(ra * In, rb * In, n * pitchM) / In;
                    if (double.IsNaN(c) || !fits(c)) continue;
                    double err = Math.Abs(c - want);
                    if (err < bestErr) { bestErr = err; best = c; bestN = n; }
                }
                if (bestN > 0) count = bestN;
                return best;
            }

            public string Describe()
            {
                if (Kind == Kind.Motor) return $"{Motor.Name} pattern, {Holes} holes";
                double c = Center(out _, out _);
                string ratio = $"{(double)TeethB / TeethA:0.###}:1";
                string what = Kind == Kind.Gears ? $"{TeethA}T + {TeethB}T 20DP gears"
                            : Kind == Kind.Belt ? $"{TeethA}T + {TeethB}T {(Gt2 ? "GT2" : "HTD5")} pulleys, {BeltTeeth}T belt"
                            : $"{TeethA}T + {TeethB}T {(Chain35 ? "#35" : "#25")} sprockets, {Links} links{(Links % 2 == 1 ? " (+ half link)" : "")}";
                if (Kind != Kind.Gears && !double.IsNaN(c)) return $"{what} ({ratio})\nexact C-C {c:0.####}\" (wanted {WantIn:0.###}\")";
                return double.IsNaN(c) ? what + ": no belt/chain fits these" : $"{what} ({ratio}) at {c:0.####}\"";
            }
        }

        // ---------------------------------------------------------------- drawing

        // The pattern holds its own shape but floats as a whole (2026-12-16, after testing): hole spacing (radial
        // construction lines + angle dimensions, collinear at 180°), sizes and the centre distance are fixed; where it
        // sits and which way it turns are left free so the user can move, spin and dimension it to their plate.
        // The first version had only hole-on-circle relations and came apart when dragged; the second tied it to the
        // origin and to horizontal, which left nothing to place.
        private static string Draw(ISldWorks app, IModelDoc2 doc, Pattern pick, double[] a, double angle)
        {
            var sk = doc.SketchManager;
            bool inputDim = app.GetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate);
            bool db = sk.AddToDB, show = sk.DisplayWhenAdded;
            app.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate, false);
            sk.AddToDB = true; sk.DisplayWhenAdded = false;
            try
            {
                string done;
                if (pick.Kind == Kind.Motor)
                {
                    var c = DrawMotor(doc, pick.Motor, a, pick.Holes, null, angle, pick.RotateDeg * Math.PI / 180, pick.PilotHoleIn);
                    done = $"Drew the {pick.Describe()}.";
                }
                else
                {
                    double cc = pick.Center(out double ra, out double rb);
                    if (double.IsNaN(cc)) return pick.Describe() + ": pick a longer belt/chain.";
                    var b = new[] { a[0] + Math.Cos(angle) * cc * In, a[1] + Math.Sin(angle) * cc * In };
                    var line = sk.CreateLine(a[0], a[1], 0, b[0], b[1], 0) as ISketchSegment;
                    if (line == null) return "Couldn't draw the centre line.";
                    line.ConstructionGeometry = true;
                    var sl = (ISketchLine)line;
                    var endA = DrawEnd(doc, pick.AtA, a, line, angle);
                    var endB = DrawEnd(doc, pick.AtB, b, line, angle + Math.PI);
                    Tie(doc, "sgCOINCIDENT", sl.GetStartPoint2() as ISketchPoint, endA);
                    Tie(doc, "sgCOINCIDENT", sl.GetEndPoint2() as ISketchPoint, endB);
                    Pitch(doc, a, ra, endA, -1);
                    Pitch(doc, b, rb, endB, 1);
                    Dimension(doc, line, new[] { (a[0] + b[0]) / 2 - Math.Sin(angle) * 0.4 * In, (a[1] + b[1]) / 2 + Math.Cos(angle) * 0.4 * In });
                    done = $"Drew {pick.Describe()}.";
                }
                done += " It moves and turns as one piece: drag it into place, then dimension it to your plate.";
                return done;
            }
            finally
            {
                sk.AddToDB = db; sk.DisplayWhenAdded = show;
                app.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate, inputDim);
                doc.ClearSelection2(true);
                doc.GraphicsRedraw2();
            }
        }

        /// <summary>A construction pitch circle on an axle, with its diameter.</summary>
        private static void Pitch(IModelDoc2 doc, double[] at, double rIn, ISketchPoint centre, int side)
        {
            var c = Construction(doc.SketchManager, at, rIn * In);
            if (c == null) return;
            Tie(doc, "sgCOINCIDENT", Centre(c), centre);
            Dimension(doc, c, new[] { at[0] + side * rIn * In * 0.7, at[1] - rIn * In * 0.9 });
        }

        /// <summary>
        /// The angle from line <paramref name="x"/> (direction <paramref name="fromAng"/>) to <paramref name="y"/>
        /// (<paramref name="toAng"/>), both starting at <paramref name="at"/>: collinear at 0°/180°, else an angle
        /// dimension placed on the bisector.
        /// </summary>
        private static void AngleBetween(IModelDoc2 doc, ISketchSegment x, ISketchSegment y, double[] at, double fromAng, double toAng, double rIn)
        {
            if (x == null || y == null) return;
            double d = Norm(toAng - fromAng);
            if (Math.Abs(Math.Sin(d)) < 1e-4) { Tie(doc, "sgCOLINEAR", x, y); return; }
            double mid = fromAng + d / 2;
            Dimension(doc, x, new[] { at[0] + Math.Cos(mid) * rIn * In, at[1] + Math.Sin(mid) * rIn * In }, y);
        }

        private static double Norm(double t) { while (t > Math.PI) t -= 2 * Math.PI; while (t <= -Math.PI) t += 2 * Math.PI; return t; }

        /// <summary>What goes at one axle; returns the point at its centre.</summary>
        private static ISketchPoint DrawEnd(IModelDoc2 doc, EndThing e, double[] at, ISketchSegment line, double lineAng)
        {
            var sk = doc.SketchManager;
            if (e.Motor != null) return DrawMotor(doc, e.Motor, at, 4, line, lineAng, 0, e.Motor.PilotIn > 0 ? e.Motor.PilotIn + 0.01 : 0);
            if (e.BoreIn > 0)
            {
                var c = sk.CreateCircleByRadius(at[0], at[1], 0, e.BoreIn * In / 2) as ISketchSegment;
                Dimension(doc, c, new[] { at[0] + e.BoreIn * In * 0.6, at[1] + e.BoreIn * In * 0.6 });
                return Centre(c);
            }
            return sk.CreatePoint(at[0], at[1], 0) as ISketchPoint;
        }

        /// <summary>
        /// A motor face, fully defined: construction bolt circle, pilot clearance hole, <paramref name="holes"/> #10 holes
        /// on radial construction lines, angle-dimensioned to each other only, so the face spins freely about its
        /// centre. Drawn starting at <paramref name="refAng"/> (+45° for 4 holes, so they clear a centre line). Returns the centre point.
        /// </summary>
        private static ISketchPoint DrawMotor(IModelDoc2 doc, MotorFace m, double[] at, int holes, ISketchSegment refLine, double refAng, double rotate, double pilotHoleIn)
        {
            var sk = doc.SketchManager;
            double R = m.CircleIn * In / 2;
            var bc = sk.CreateCircleByRadius(at[0], at[1], 0, R) as ISketchSegment;
            if (bc == null) return null;
            bc.ConstructionGeometry = true;
            var cen = Centre(bc);
            Dimension(doc, bc, new[] { at[0] + R * 1.2, at[1] - R * 1.2 });
            if (pilotHoleIn > 0)
            {
                var pilot = sk.CreateCircleByRadius(at[0], at[1], 0, pilotHoleIn * In / 2) as ISketchSegment;
                Tie(doc, "sgCONCENTRIC", pilot, bc);
                Dimension(doc, pilot, new[] { at[0] - pilotHoleIn * In * 0.8, at[1] - pilotHoleIn * In * 0.8 });
            }
            double first = refAng + (holes == 4 ? Math.PI / 4 : 0) + rotate;
            var radial = new List<ISketchSegment>(); var made = new List<ISketchSegment>(); var angs = new List<double>();
            for (int i = 0; i < holes; i++)
            {
                double t = first + i * 2 * Math.PI / holes;
                double hx = at[0] + Math.Cos(t) * R, hy = at[1] + Math.Sin(t) * R;
                var rl = sk.CreateLine(at[0], at[1], 0, hx, hy, 0) as ISketchSegment;
                var h = sk.CreateCircleByRadius(hx, hy, 0, HoleIn * In / 2) as ISketchSegment;
                if (rl == null || h == null) continue;
                rl.ConstructionGeometry = true;
                var l = (ISketchLine)rl;
                Tie(doc, "sgCOINCIDENT", l.GetStartPoint2() as ISketchPoint, cen);
                Tie(doc, "sgCOINCIDENT", l.GetEndPoint2() as ISketchPoint, Centre(h));
                Tie(doc, "sgCOINCIDENT", Centre(h), bc);
                radial.Add(rl); made.Add(h); angs.Add(t);
            }
            for (int i = 0; i + 1 < radial.Count; i++) AngleBetween(doc, radial[i], radial[i + 1], at, angs[i], angs[i + 1], m.CircleIn * 0.3);
            if (made.Count > 1)
            {
                doc.ClearSelection2(true);
                foreach (var h in made) h.Select4(true, null);
                doc.SketchAddConstraints("sgSAMELENGTH");   // equal circles
                doc.ClearSelection2(true);
            }
            if (made.Count > 0) Dimension(doc, made[0], new[] { at[0] + Math.Cos(angs[0]) * (R + 0.3 * In), at[1] + Math.Sin(angs[0]) * (R + 0.3 * In) });
            return cen;
        }

        private static ISketchSegment Construction(ISketchManager sk, double[] at, double r)
        {
            if (r <= 0) return null;
            var c = sk.CreateCircleByRadius(at[0], at[1], 0, r) as ISketchSegment;
            if (c != null) c.ConstructionGeometry = true;
            return c;
        }

        private static ISketchPoint Centre(ISketchSegment s) => (s as ISketchArc)?.GetCenterPoint2() as ISketchPoint;

        /// <summary>A sketch relation between two entities (points or segments); failures are ignored.</summary>
        private static void Tie(IModelDoc2 doc, string relation, object x, object y, bool single = false)
        {
            if (x == null || (y == null && !single)) return;
            try
            {
                doc.ClearSelection2(true);
                bool s1 = x is ISketchPoint px ? px.Select4(false, null) : ((ISketchSegment)x).Select4(false, null);
                bool s2 = y == null || (y is ISketchPoint py ? py.Select4(true, null) : ((ISketchSegment)y).Select4(true, null));
                if (s1 && s2) doc.SketchAddConstraints(relation);
            }
            catch { }
            finally { doc.ClearSelection2(true); }
        }

        /// <summary>A dimension on one segment (diameter for circles, length for lines), placed at <paramref name="at"/>.</summary>
        private static void Dimension(IModelDoc2 doc, ISketchSegment s, double[] at, ISketchSegment second = null)
        {
            if (s == null) return;
            try
            {
                doc.ClearSelection2(true);
                if (!s.Select4(false, null)) return;
                if (second != null && !second.Select4(true, null)) return;
                double x = 0, y = 0;
                if (at != null) { x = at[0]; y = at[1]; }
                else if (s is ISketchArc arc && arc.GetCenterPoint2() is ISketchPoint c) { x = c.X + 0.15 * In; y = c.Y + 0.15 * In; }
                doc.AddDimension2(x, y, 0);
            }
            catch { }
            finally { doc.ClearSelection2(true); }
        }

        // ---------------------------------------------------------------- card

        private static Pattern _last;

        private sealed class PatternCard : Form
        {
            public Pattern Picked;
            private readonly ComboBox _kind = Combo(), _motor = Combo(), _holes = Combo(), _profile = Combo(), _atA = Combo(), _atB = Combo();
            private readonly NumericUpDown _ta = Num(8, 120, 0), _tb = Num(8, 120, 0), _len = Num(0.5m, 48, 3), _extra = Num(-0.005m, 0.02m, 4),
                                           _rot = Num(-360, 360, 0), _angle = Num(-360, 360, 0), _pilot = Num(0, 3, 3);
            private readonly Label _result = new Label();
            private readonly TableLayoutPanel _grid = new TableLayoutPanel();
            private readonly Dictionary<Control, Label> _labels = new Dictionary<Control, Label>();
            private readonly bool _towardPicked;
            private readonly float _s;

            public PatternCard(bool towardPicked)
            {
                _towardPicked = towardPicked;
                using (var g = CreateGraphics()) _s = g.DpiX / 96f;
                var p = Theme.P;
                Text = "BTR Sketch pattern";
                FormBorderStyle = FormBorderStyle.FixedToolWindow;
                StartPosition = FormStartPosition.CenterParent;
                ShowInTaskbar = false;
                KeyPreview = true;
                Size = new Size((int)(500 * _s), (int)(470 * _s));
                BackColor = p.Panel; ForeColor = p.Ink; Font = BtrFonts.Ui(9.5f);

                _kind.Items.AddRange(new object[] { "Motor bolt pattern", "Gear pair (20DP)", "Belt (pulleys + belt)", "Chain (sprockets + chain)" });
                foreach (var m in MotorFace.All) _motor.Items.Add(m.Name);
                _holes.Items.AddRange(new object[] { "2 holes (180°)", "4 holes (90°)", "6 holes (60°)" });
                foreach (var e in EndThing.Choices()) { _atA.Items.Add(e); _atB.Items.Add(e); }

                _grid.Dock = DockStyle.Top; _grid.ColumnCount = 2; _grid.AutoSize = true;
                _grid.Padding = new Padding((int)(10 * _s));
                _grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150 * _s));
                _grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                Row("Pattern", _kind);
                Row("Motor", _motor); Row("Holes", _holes); Row("Rotate (°)", _rot); Row("Pilot hole (in)", _pilot);
                Row("Profile", _profile);
                Row("Teeth, first axle", _ta); Row("Teeth, second axle", _tb); Row("C-C wanted (in)", _len);
                Row("Extra C-C (in)", _extra);
                Row("At first axle", _atA); Row("At second axle", _atB);
                Row(_towardPicked ? "Angle (toward 2nd point)" : "Angle from +X (°)", _angle);
                _angle.Enabled = !_towardPicked;

                _result.Dock = DockStyle.Top; _result.Height = (int)(44 * _s);
                _result.Padding = new Padding((int)(10 * _s), (int)(6 * _s), (int)(10 * _s), 0);
                _result.Font = BtrFonts.UiMedium(10f); _result.ForeColor = p.Ink;

                var hint = new Label { Text = "Drawn at the selected sketch point (else the origin). Construction line + dimension for the centre distance.", Dock = DockStyle.Top, Height = (int)(34 * _s), Padding = new Padding((int)(10 * _s), (int)(8 * _s), (int)(10 * _s), 0), ForeColor = p.Ink2 };

                var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = (int)(46 * _s), Padding = new Padding((int)(8 * _s)) };
                var draw = new BtrButton("Draw", BtnKind.Primary) { UiScale = _s };
                var cancel = new BtrButton("Cancel") { UiScale = _s };
                draw.FitToText(); cancel.FitToText();
                draw.Click += (o, e) => Done();
                cancel.Click += (o, e) => DialogResult = DialogResult.Cancel;
                bar.Controls.Add(draw); bar.Controls.Add(cancel);

                Controls.Add(_result);
                Controls.Add(_grid);
                Controls.Add(hint);
                Controls.Add(bar);

                // Last time's values, else: Kraken X60 4 holes; 12T + 36T; 1.125" bearing at both ends.
                var l = _last;
                _kind.SelectedIndex = l == null ? 1 : (int)l.Kind;
                _motor.SelectedIndex = l == null ? 0 : Math.Max(0, Array.IndexOf(MotorFace.All, l.Motor));
                _holes.SelectedIndex = l == null ? 1 : (l.Holes == 2 ? 0 : l.Holes == 6 ? 2 : 1);
                _rot.Value = l == null ? 0 : (decimal)l.RotateDeg;
                _ta.Value = l?.TeethA ?? 12; _tb.Value = l?.TeethB ?? 36;
                decimal extra = l == null ? 0.003m : (decimal)l.ExtraIn;
                _angle.Value = l == null ? 0 : (decimal)l.AngleDeg;
                _atA.SelectedIndex = l == null ? 1 : Math.Max(0, IndexOf(_atA, l.AtA)); _atB.SelectedIndex = l == null ? 1 : Math.Max(0, IndexOf(_atB, l.AtB));
                FillProfile(false);
                _extra.Value = Math.Max(_extra.Minimum, Math.Min(_extra.Maximum, extra));
                // The profile list is empty for a motor or gears (crashed reopening after a motor pattern, 2026-12-16).
                if (l != null && _profile.Items.Count > 1) _profile.SelectedIndex = (l.Kind == Kind.Belt && l.Gt2) || (l.Kind == Kind.Chain && l.Chain35) ? 1 : 0;
                _len.Value = Math.Max(_len.Minimum, Math.Min(_len.Maximum, (decimal)(l?.WantIn ?? 4)));
                SetPilot();

                foreach (var c in new Control[] { _kind, _motor, _holes, _profile, _atA, _atB })
                    ((ComboBox)c).SelectedIndexChanged += (o, e) => { if (o == _kind) FillProfile(true); if (o == _motor) SetPilot(); Refresh2(); };
                foreach (var n in new[] { _ta, _tb, _len, _extra, _rot, _angle, _pilot }) n.ValueChanged += (o, e) => Refresh2();
                KeyDown += (o, e) =>
                {
                    if (e.KeyCode == Keys.Enter) { Done(); e.SuppressKeyPress = true; }
                    else if (e.KeyCode == Keys.Escape) DialogResult = DialogResult.Cancel;
                };
                Refresh2();
            }

            private static int IndexOf(ComboBox c, EndThing e) { for (int i = 0; i < c.Items.Count; i++) if (((EndThing)c.Items[i]).Name == e?.Name) return i; return -1; }

            private void Row(string label, Control c)
            {
                var l = new Label { Text = label, AutoSize = true, ForeColor = Theme.P.Ink2, Margin = new Padding(0, (int)(6 * _s), 0, 0) };
                c.Dock = DockStyle.Fill;
                _grid.Controls.Add(l); _grid.Controls.Add(c);
                _labels[c] = l;
            }

            private void Show(Control c, bool on) { c.Visible = on; _labels[c].Visible = on; }

            /// <summary>
            /// Profile list, and the extra C-C kept inside what the auto-assembler accepts for this kind, so Shift+A on the
            /// finished plate offers exactly this drive (2026-12-16): belts and chain −0.005"..+0.020" of the exact C
            /// (Belts.LooseIn/TightIn), gears ≤ 0.15 teeth (Gears.TeethTol, 0.00375"). Belts snap to stock (5-tooth steps).
            /// </summary>
            private void FillProfile(bool reset)
            {
                _profile.Items.Clear();
                var k = (Kind)_kind.SelectedIndex;
                if (k == Kind.Belt) _profile.Items.AddRange(new object[] { "HTD5 (5 mm)", "GT2 (3 mm)" });
                else if (k == Kind.Chain) _profile.Items.AddRange(new object[] { "#25", "#35" });
                if (_profile.Items.Count > 0) _profile.SelectedIndex = 0;

                decimal lo = k == Kind.Gears ? 0 : -(decimal)Belts.LooseIn;
                decimal hi = k == Kind.Gears ? (decimal)(Gears.TeethTol / 40) : (decimal)Belts.TightIn;
                hi = Math.Floor(hi * 10000) / 10000;
                _extra.Minimum = Math.Min(lo, _extra.Value); _extra.Maximum = Math.Max(hi, _extra.Value);
                _extra.Value = reset ? (k == Kind.Gears ? 0.003m : 0m) : Math.Max(lo, Math.Min(hi, _extra.Value));
                _extra.Minimum = lo; _extra.Maximum = hi;

                _len.Increment = 0.25m;
            }

            private void SetPilot()
            {
                var m = MotorFace.All[Math.Max(0, _motor.SelectedIndex)];
                _pilot.Value = m.PilotIn > 0 ? (decimal)(m.PilotIn + 0.01) : 0;
            }

            private void Refresh2()
            {
                var k = (Kind)_kind.SelectedIndex;
                bool motor = k == Kind.Motor, pair = !motor;
                Show(_motor, motor); Show(_holes, motor); Show(_rot, motor); Show(_pilot, motor);
                Show(_profile, k == Kind.Belt || k == Kind.Chain);
                Show(_ta, pair); Show(_tb, pair); Show(_len, k == Kind.Belt || k == Kind.Chain); Show(_extra, k == Kind.Gears);
                Show(_atA, pair); Show(_atB, pair); Show(_angle, true);
                _labels[_len].Text = k == Kind.Belt ? "C-C wanted (in) → nearest stock belt" : "C-C wanted (in) → nearest whole links";
                _labels[_extra].Text = k == Kind.Gears ? "Extra C-C (0 to 0.0037\")" : "Extra C-C (-0.005 to +0.020\")";
                var m = MotorFace.All[Math.Max(0, _motor.SelectedIndex)];
                _result.Text = Read().Describe() + (motor && m.PilotIn == 0 ? "\n" + m.Name + " pilot size not confirmed: set the pilot hole from its CAD." : "");
            }

            private Pattern Read()
            {
                var k = (Kind)_kind.SelectedIndex;
                return new Pattern
                {
                    Kind = k,
                    Motor = MotorFace.All[Math.Max(0, _motor.SelectedIndex)],
                    Holes = _holes.SelectedIndex == 0 ? 2 : _holes.SelectedIndex == 2 ? 6 : 4,
                    RotateDeg = (double)_rot.Value, PilotHoleIn = (double)_pilot.Value,
                    TeethA = (int)_ta.Value, TeethB = (int)_tb.Value,
                    WantIn = (double)_len.Value, ExtraIn = k == Kind.Gears ? (double)_extra.Value : 0,
                    Gt2 = k == Kind.Belt && _profile.SelectedIndex == 1, Chain35 = k == Kind.Chain && _profile.SelectedIndex == 1,
                    AtA = (EndThing)_atA.SelectedItem, AtB = (EndThing)_atB.SelectedItem,
                    AngleDeg = (double)_angle.Value,
                };
            }

            private void Done()
            {
                var p = Read();
                if (p.Kind != Kind.Motor && double.IsNaN(p.Center(out _, out _))) { _result.Text = p.Describe(); return; }
                Picked = _last = p;
                DialogResult = DialogResult.OK;
            }

            private static ComboBox Combo() => new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat };
            private static NumericUpDown Num(decimal min, decimal max, int places) =>
                new NumericUpDown { Minimum = min, Maximum = max, DecimalPlaces = places, Increment = places == 0 ? 1 : (decimal)Math.Pow(10, -places) };
        }
    }
}
