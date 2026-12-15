using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using Clipper2Lib;

namespace BtrLibrary
{
    /// <summary>
    /// The Lighten card: BTR Lighten's settings (inches) on the left, a live 2D preview of the face on the right.
    /// Clicking a hole in the preview drops its wall (it opens into the pocket); clicking it again brings the wall back.
    /// </summary>
    internal sealed class LightenCard : Form
    {
        private const double IN = 25.4;
        private readonly LightenProfile _profile;
        private readonly PreviewBox _view;
        private readonly Label _stats;
        private readonly Timer _debounce = new Timer { Interval = 150 };
        private LightenResult _result;
        public LightenParams Params { get; private set; }

        public LightenCard(LightenProfile profile, LightenParams p)
        {
            _profile = profile;
            Params = p.Clone();
            float s; using (var g = CreateGraphics()) s = g.DpiX / 96f;
            var t = Theme.P;
            Text = "BTR Lighten";
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false; MaximizeBox = true;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            KeyPreview = true;
            Size = new Size((int)(900 * s), (int)(600 * s));
            BackColor = t.Panel; ForeColor = t.Ink; Font = BtrFonts.Ui(9.5f);

            var form = new TableLayoutPanel { Dock = DockStyle.Left, Width = (int)(270 * s), ColumnCount = 2, Padding = new Padding((int)(10 * s)), AutoScroll = true };
            form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            form.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, (int)(80 * s)));

            void Row(string label, Control c)
            {
                var l = new Label { Text = label, AutoSize = true, ForeColor = t.Ink2, Margin = new Padding(0, (int)(7 * s), (int)(6 * s), 0) };
                form.Controls.Add(l, 0, form.RowCount);
                form.Controls.Add(c, 1, form.RowCount);
                form.RowCount++;
            }
            NumericUpDown Num(double inches, double min, double max, double step, int dec, Action<double> set)
            {
                var n = new NumericUpDown
                {
                    DecimalPlaces = dec, Increment = (decimal)step, Minimum = (decimal)min, Maximum = (decimal)max,
                    Value = (decimal)Math.Max(min, Math.Min(max, Math.Round(inches, dec))), Width = (int)(76 * s),
                    BackColor = t.Field, ForeColor = t.Ink, BorderStyle = BorderStyle.FixedSingle,
                };
                n.ValueChanged += (o, e) => { set((double)n.Value); Changed(); };
                return n;
            }

            var pattern = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = (int)(120 * s), FlatStyle = FlatStyle.Flat, BackColor = t.Field, ForeColor = t.Ink };
            var names = new[] { "Isogrid", "Honeycomb", "Square", "Diamond", "Connect holes", "Walls only" };
            pattern.Items.AddRange(names);
            pattern.SelectedIndex = (int)Params.Pattern;
            var head = new Label { Text = "Pattern", AutoSize = true, ForeColor = t.Ink2, Margin = new Padding(0, (int)(4 * s), 0, (int)(2 * s)) };
            form.Controls.Add(head, 0, form.RowCount); form.RowCount++;
            form.Controls.Add(pattern, 0, form.RowCount); form.SetColumnSpan(pattern, 2); form.RowCount++;
            pattern.SelectedIndexChanged += (o, e) => { Params.Pattern = (LightenPattern)pattern.SelectedIndex; Changed(); };

            Row("Cell size (in)", Num(Params.CellSize / IN, 0.25, 12, 0.125, 3, v => Params.CellSize = v * IN));
            Row("Pattern angle (°)", Num(Params.Angle, -180, 180, 15, 1, v => Params.Angle = v));
            Row("Outer wall (in)", Num(Params.OuterWall / IN, 0.02, 2, 0.025, 3, v => Params.OuterWall = v * IN));
            Row("Rib width (in)", Num(Params.RibWidth / IN, 0.02, 1, 0.025, 3, v => Params.RibWidth = v * IN));
            Row("Hole wall (in)", Num(Params.HoleWall / IN, 0, 1, 0.025, 3, v => Params.HoleWall = v * IN));
            Row("Corner radius (in)", Num(Params.FilletRadius / IN, 0, 0.5, 0.0625, 4, v => Params.FilletRadius = v * IN));
            var reflex = new CheckBox { Text = "Round outside corners too", Checked = Params.RoundReflex, AutoSize = true, ForeColor = t.Ink, Margin = new Padding(0, (int)(6 * s), 0, 0) };
            reflex.CheckedChanged += (o, e) => { Params.RoundReflex = reflex.Checked; Changed(); };
            form.Controls.Add(reflex, 0, form.RowCount); form.SetColumnSpan(reflex, 2); form.RowCount++;
            var tip = new Label
            {
                Text = "Click a hole in the preview to drop its wall (it opens into the pocket). Corner radius = end mill radius: 1/16\" for a 1/8\" bit.",
                AutoSize = false, Width = (int)(240 * s), Height = (int)(64 * s), ForeColor = t.Ink2, Margin = new Padding(0, (int)(12 * s), 0, 0),
            };
            form.Controls.Add(tip, 0, form.RowCount); form.SetColumnSpan(tip, 2); form.RowCount++;
            _stats = new Label { AutoSize = false, Width = (int)(240 * s), Height = (int)(70 * s), ForeColor = t.Ink, Margin = new Padding(0, (int)(8 * s), 0, 0) };
            form.Controls.Add(_stats, 0, form.RowCount); form.SetColumnSpan(_stats, 2); form.RowCount++;

            _view = new PreviewBox(this) { Dock = DockStyle.Fill };

            var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = (int)(46 * s), Padding = new Padding((int)(8 * s)) };
            var cut = new BtrButton("Cut pockets", BtnKind.Primary) { UiScale = s };
            var cancel = new BtrButton("Cancel") { UiScale = s };
            cut.FitToText(); cancel.FitToText();
            cut.Click += (o, e) => Accept();
            cancel.Click += (o, e) => DialogResult = DialogResult.Cancel;
            bar.Controls.Add(cut); bar.Controls.Add(cancel);

            Controls.Add(_view);
            Controls.Add(form);
            Controls.Add(bar);
            KeyDown += (o, e) =>
            {
                if (e.KeyCode == Keys.Enter && !(ActiveControl is NumericUpDown)) Accept();
                else if (e.KeyCode == Keys.Escape) DialogResult = DialogResult.Cancel;
            };
            _debounce.Tick += (o, e) => { _debounce.Stop(); Recompute(); };
            Shown += (o, e) => Recompute();
        }

        private void Accept()
        {
            if (_result == null || _result.Pockets.Count == 0) { System.Media.SystemSounds.Beep.Play(); return; }
            DialogResult = DialogResult.OK;
        }

        private void Changed() { _debounce.Stop(); _debounce.Start(); }

        private void Recompute()
        {
            try { _result = Lighten.Compute(_profile, Params); }
            catch (Exception ex) { _result = null; _stats.Text = "Couldn't work out pockets: " + ex.Message; _view.Invalidate(); return; }
            double face = _result.FaceArea, rem = _result.RemovedArea;
            _stats.Text = $"{_result.Pockets.Count} pockets · {rem / Math.Max(face, 1e-9) * 100:0}% of the face removed" +
                          $"\n({rem / (IN * IN):0.00} of {face / (IN * IN):0.00} sq in)" +
                          (_result.Warnings.Count > 0 ? "\n" + string.Join("\n", _result.Warnings) : "");
            _view.Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _debounce.Dispose();
            base.Dispose(disposing);
        }

        /// <summary>The face drawn to fit: material grey, pockets orange, walled holes ringed, open holes dashed.</summary>
        private sealed class PreviewBox : Control
        {
            private readonly LightenCard _card;
            private double _scale, _ox, _oy;

            public PreviewBox(LightenCard card)
            {
                _card = card;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                Cursor = Cursors.Hand;
            }

            private void Fit()
            {
                var o = _card._profile.Outer;
                double x0 = o.Min(q => q.x), x1 = o.Max(q => q.x), y0 = o.Min(q => q.y), y1 = o.Max(q => q.y);
                double pad = 20;
                _scale = Math.Min((Width - 2 * pad) / Math.Max(x1 - x0, 1e-6), (Height - 2 * pad) / Math.Max(y1 - y0, 1e-6));
                _ox = Width / 2.0 - (x0 + x1) / 2 * _scale;
                _oy = Height / 2.0 + (y0 + y1) / 2 * _scale;
            }

            private PointF Px(PointD q) => new PointF((float)(_ox + q.x * _scale), (float)(_oy - q.y * _scale));
            private PointF[] Px(IEnumerable<PointD> pts) => pts.Select(Px).ToArray();

            protected override void OnPaint(PaintEventArgs e)
            {
                var t = Theme.P;
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(t.Bg);
                if (Width < 40 || Height < 40) return;
                Fit();
                var prof = _card._profile;
                using (var mat = new SolidBrush(Color.FromArgb((t.Ink2.R + 2 * t.Bg.R) / 3, (t.Ink2.G + 2 * t.Bg.G) / 3, (t.Ink2.B + 2 * t.Bg.B) / 3)))
                using (var bg = new SolidBrush(t.Bg))
                using (var pocket = new SolidBrush(t.Orange))
                using (var edge = new Pen(t.Ink2, 1))
                using (var open = new Pen(t.Accent, 1.5f) { DashStyle = DashStyle.Dash })
                {
                    g.FillPolygon(mat, Px(prof.Outer));
                    g.DrawPolygon(edge, Px(prof.Outer));
                    if (_card._result != null)
                        foreach (var q in _card._result.Pockets) { var pts = Px(q); if (pts.Length > 2) g.FillPolygon(pocket, pts); }
                    foreach (var h in prof.Holes)
                    {
                        var pts = Px(h.Points);
                        g.FillPolygon(bg, pts);
                        g.DrawPolygon(_card.Params.NoWall.Contains(h.Id) ? open : edge, pts);
                    }
                }
            }

            protected override void OnMouseClick(MouseEventArgs e)
            {
                base.OnMouseClick(e);
                if (_scale <= 0) return;
                var q = new PointD((e.X - _ox) / _scale, (_oy - e.Y) / _scale);
                var p = _card.Params;
                // The smallest hole whose wall zone holds the click.
                var hit = _card._profile.Holes
                    .Where(h => Clipper.PointInPolygon(q, new PathD(h.Points)) != PointInPolygonResult.IsOutside
                                || (h.IsCircle && Math.Sqrt((q.x - h.Cx) * (q.x - h.Cx) + (q.y - h.Cy) * (q.y - h.Cy)) <= h.R + p.HoleWall))
                    .OrderBy(h => h.Area).FirstOrDefault();
                if (hit == null) return;
                if (!p.NoWall.Remove(hit.Id)) p.NoWall.Add(hit.Id);
                _card.Recompute();
            }
        }
    }
}
