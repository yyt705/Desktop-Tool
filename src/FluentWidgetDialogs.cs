using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace DeskFences
{
    internal sealed class FluentDialogPalette
    {
        public bool IsLight;
        public Color CanvasBg;
        public Color CardBg;
        public Color SubtleBg;
        public Color HoverBg;
        public Color Border;
        public Color Hairline;
        public Color TextPrimary;
        public Color TextMuted;
        public Color Accent;
        public Color AccentText;
        public Color AccentSoftBg;
        public Color DangerFg;
        public Color DangerBg;
        public Color DangerHoverBg;

        public static FluentDialogPalette Resolve(Color accent, bool? forceLight = null)
        {
            bool light = forceLight.HasValue ? forceLight.Value : NativeMethods.IsSystemLightTheme();
            double lum = 0.299 * accent.R + 0.587 * accent.G + 0.114 * accent.B;
            Color accentFg = lum > 168.0 ? Color.FromArgb(20, 24, 34) : Color.White;

            return new FluentDialogPalette
            {
                IsLight = light,
                CanvasBg = light ? Color.FromArgb(243, 245, 249) : Color.FromArgb(32, 35, 43),
                CardBg = light ? Color.FromArgb(255, 255, 255) : Color.FromArgb(43, 47, 58),
                SubtleBg = light ? Color.FromArgb(236, 240, 246) : Color.FromArgb(53, 58, 70),
                HoverBg = light ? Color.FromArgb(228, 234, 243) : Color.FromArgb(63, 69, 84),
                Border = light ? Color.FromArgb(214, 221, 232) : Color.FromArgb(68, 74, 90),
                Hairline = light ? Color.FromArgb(226, 231, 239) : Color.FromArgb(56, 62, 76),
                TextPrimary = light ? Color.FromArgb(24, 28, 36) : Color.FromArgb(242, 245, 250),
                TextMuted = light ? Color.FromArgb(100, 108, 124) : Color.FromArgb(158, 167, 184),
                Accent = accent,
                AccentText = accentFg,
                AccentSoftBg = Color.FromArgb(light ? 26 : 48, accent),
                DangerFg = light ? Color.FromArgb(214, 56, 52) : Color.FromArgb(250, 118, 112),
                DangerBg = light ? Color.FromArgb(253, 238, 237) : Color.FromArgb(64, 38, 42),
                DangerHoverBg = light ? Color.FromArgb(250, 224, 222) : Color.FromArgb(82, 44, 48)
            };
        }

        public Color ReadableAccent()
        {
            if (IsLight)
            {
                double lum = 0.299 * Accent.R + 0.587 * Accent.G + 0.114 * Accent.B;
                if (lum > 165.0)
                    return Color.FromArgb(255, (int)(Accent.R * 0.78), (int)(Accent.G * 0.78), (int)(Accent.B * 0.78));
                return Accent;
            }
            return Color.FromArgb(255,
                Math.Min(255, (int)Math.Round(Accent.R + (255 - Accent.R) * 0.34)),
                Math.Min(255, (int)Math.Round(Accent.G + (255 - Accent.G) * 0.34)),
                Math.Min(255, (int)Math.Round(Accent.B + (255 - Accent.B) * 0.34)));
        }
    }

    internal enum FluentButtonKind
    {
        Primary,
        Secondary,
        Danger,
        DangerSolid,
        Ghost
    }

    internal sealed class FluentRoundButton : Control
    {
        private readonly FluentDialogPalette _pal;
        private readonly FluentButtonKind _kind;
        private readonly float _dpi;
        private bool _hover;
        private bool _down;

        public FluentRoundButton(string text, FluentDialogPalette pal, FluentButtonKind kind, float dpi, Font font)
        {
            Text = text;
            _pal = pal;
            _kind = kind;
            _dpi = Math.Max(1f, dpi);
            Font = font;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
        internal void PerformClick() { OnClick(EventArgs.Empty); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Rectangle r = new Rectangle(0, 0, Math.Max(2, Width - 1), Math.Max(2, Height - 1));
            int rad = Math.Max(5, (int)Math.Round(6 * _dpi));

            Color fill, fg, border = Color.Transparent;
            switch (_kind)
            {
                case FluentButtonKind.Primary:
                    fill = _down ? ControlPaint.Dark(_pal.Accent, 0.08f) : (_hover ? ControlPaint.Light(_pal.Accent, 0.08f) : _pal.Accent);
                    fg = _pal.AccentText;
                    break;
                case FluentButtonKind.Danger:
                    fill = _down ? _pal.DangerHoverBg : (_hover ? _pal.DangerHoverBg : _pal.DangerBg);
                    fg = _pal.DangerFg;
                    border = Color.FromArgb(_pal.IsLight ? 60 : 85, _pal.DangerFg);
                    break;
                case FluentButtonKind.DangerSolid:
                    fill = _pal.IsLight
                        ? (_down ? Color.FromArgb(164, 34, 24) : (_hover ? Color.FromArgb(182, 40, 28) : Color.FromArgb(196, 43, 28)))
                        : (_down ? Color.FromArgb(188, 56, 52) : (_hover ? Color.FromArgb(228, 86, 80) : Color.FromArgb(212, 68, 62)));
                    fg = Color.White;
                    break;
                case FluentButtonKind.Ghost:
                    fill = _down ? _pal.HoverBg : (_hover ? _pal.SubtleBg : Color.Transparent);
                    fg = _pal.TextMuted;
                    break;
                default:
                    fill = _down ? _pal.HoverBg : (_hover ? _pal.SubtleBg : _pal.CardBg);
                    fg = _pal.TextPrimary;
                    border = _pal.Border;
                    break;
            }

            using (GraphicsPath p = FenceChromeForm.CreateRoundRectPath(r, rad))
            {
                if (fill.A > 0)
                {
                    using (Brush bg = new SolidBrush(fill))
                        g.FillPath(bg, p);
                }
                if (border.A > 0)
                {
                    using (Pen bp = new Pen(border, 1f))
                        g.DrawPath(bp, p);
                }
            }

            using (Brush tb = new SolidBrush(Enabled ? fg : _pal.TextMuted))
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(Text, Font, tb, new RectangleF(0, 0, Width, Height), sf);
        }
    }

    internal sealed class FluentToggleSwitch : Control
    {
        private readonly FluentDialogPalette _pal;
        private readonly float _dpi;
        private readonly Timer _animTimer;
        private bool _checked;
        private bool _hover;
        private float _animT;
        private float _animFrom;
        private float _animTarget;
        private long _animStartTicks;
        private bool _animating;
        public event EventHandler CheckedChanged;

        internal float AnimProgress { get { return _animT; } }
        internal bool IsAnimating { get { return _animating; } }

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked == value) return;
                _checked = value;
                _animFrom = _animT;
                _animTarget = _checked ? 1f : 0f;
                _animStartTicks = Stopwatch.GetTimestamp();
                _animating = true;
                if (!IsDisposed && _animTimer != null && !_animTimer.Enabled)
                    _animTimer.Start();
                Invalidate();
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
        }

        public FluentToggleSwitch(FluentDialogPalette pal, float dpi, bool initial)
        {
            _pal = pal;
            _dpi = Math.Max(1f, dpi);
            _checked = initial;
            _animT = _animFrom = _animTarget = initial ? 1f : 0f;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            _animTimer = new Timer { Interval = 15 };
            _animTimer.Tick += (s, e) => StepAnim();
        }

        private void StepAnim()
        {
            if (!_animating) { _animTimer.Stop(); return; }
            const double durMs = 180.0;
            double elapsedMs = (Stopwatch.GetTimestamp() - _animStartTicks) * 1000.0 / Stopwatch.Frequency;
            if (elapsedMs >= durMs)
            {
                _animT = _animTarget;
                _animating = false;
                _animTimer.Stop();
            }
            else
            {
                double u = Math.Max(0.0, Math.Min(1.0, elapsedMs / durMs));
                double ease = 1.0 - Math.Pow(1.0 - u, 3.0);
                _animT = (float)(_animFrom + (_animTarget - _animFrom) * ease);
            }
            if (!IsDisposed) Invalidate();
        }

        private static Color Blend(Color a, Color b, float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            return Color.FromArgb(
                (int)Math.Round(a.A + (b.A - a.A) * t),
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _animTimer != null)
            {
                _animTimer.Stop();
                _animTimer.Dispose();
            }
            base.Dispose(disposing);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnClick(EventArgs e) { Checked = !Checked; base.OnClick(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            int h = Math.Max(16, Math.Min(Height - 2, (int)Math.Round(18 * _dpi)));
            int w = Math.Max(32, Math.Min(Width - 2, (int)Math.Round(36 * _dpi)));
            Rectangle track = new Rectangle((Width - w) / 2, (Height - h) / 2, w, h);
            float t = Math.Max(0f, Math.Min(1f, _animT));

            Color offBg = _hover ? _pal.HoverBg : _pal.SubtleBg;
            Color onBg = _hover ? ControlPaint.Light(_pal.Accent, 0.08f) : _pal.Accent;
            Color trackFill = Blend(offBg, onBg, t);

            using (GraphicsPath tp = FenceChromeForm.CreateRoundRectPath(track, h / 2))
            {
                using (Brush bg = new SolidBrush(trackFill))
                    g.FillPath(bg, tp);
                if (t < 0.99f)
                {
                    int bAlpha = Math.Max(0, Math.Min(255, (int)Math.Round(255 * (1f - t))));
                    if (bAlpha > 0)
                    {
                        using (Pen bp = new Pen(Color.FromArgb(bAlpha, _pal.Border), 1.2f))
                            g.DrawPath(bp, tp);
                    }
                }
            }

            float knobPad = Math.Max(3f, 3f * _dpi);
            float knobH = Math.Max(10f, h - knobPad * 2f);
            float stretch = (float)Math.Sin(Math.PI * t) * Math.Max(2f, 3.2f * _dpi);
            float knobW = knobH + stretch;
            float offCx = track.Left + knobPad + knobH * 0.5f;
            float onCx = track.Right - knobPad - knobH * 0.5f;
            float cx = offCx + (onCx - offCx) * t;
            float knobX = Math.Max(track.Left + 2f, Math.Min(track.Right - knobW - 2f, cx - knobW * 0.5f));
            float knobY = track.Top + (h - knobH) * 0.5f;
            Color offKnob = _pal.IsLight ? Color.FromArgb(118, 126, 142) : Color.FromArgb(178, 186, 202);
            Color knobCol = Blend(offKnob, _pal.AccentText, t);

            using (Brush kb = new SolidBrush(knobCol))
            {
                if (stretch > 0.35f)
                {
                    Rectangle kr = Rectangle.Round(new RectangleF(knobX, knobY, knobW, knobH));
                    using (GraphicsPath kp = FenceChromeForm.CreateRoundRectPath(kr, Math.Max(2, kr.Height / 2)))
                        g.FillPath(kb, kp);
                }
                else
                {
                    g.FillEllipse(kb, knobX, knobY, knobW, knobH);
                }
            }
        }
    }

    internal sealed class FluentInputCard : Panel
    {
        private readonly FluentDialogPalette _pal;
        private readonly float _dpi;
        private readonly string _placeholder;
        private bool _focused;
        public TextBox InnerBox { get; private set; }

        public FluentInputCard(FluentDialogPalette pal, float dpi, Font font, string initialText, string placeholder, bool multiline)
        {
            _pal = pal;
            _dpi = Math.Max(1f, dpi);
            _placeholder = placeholder ?? "";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;

            int px = Math.Max(9, (int)Math.Round(10 * _dpi));
            int py = multiline ? Math.Max(7, (int)Math.Round(8 * _dpi)) : Math.Max(8, (int)Math.Round(9 * _dpi));
            Padding = new Padding(px, py, px, multiline ? (py + 2) : Math.Max(6, (int)Math.Round(7 * _dpi)));

            InnerBox = new TextBox
            {
                Text = initialText ?? "",
                Font = font,
                BackColor = pal.CardBg,
                ForeColor = pal.TextPrimary,
                BorderStyle = BorderStyle.None,
                Multiline = multiline,
                WordWrap = true,
                AcceptsReturn = false,
                Dock = DockStyle.Fill
            };
            InnerBox.GotFocus += (s, e) => { _focused = true; Invalidate(); };
            InnerBox.LostFocus += (s, e) => { _focused = false; Invalidate(); };
            InnerBox.TextChanged += (s, e) => Invalidate();
            Controls.Add(InnerBox);

            // Overlay subtle placeholder label when TextBox is empty (only visible when TextLength == 0)
            if (!string.IsNullOrEmpty(_placeholder))
            {
                var ph = new Label
                {
                    Text = _placeholder,
                    Font = font,
                    ForeColor = Color.FromArgb(140, pal.TextMuted),
                    BackColor = pal.CardBg,
                    AutoSize = true,
                    Location = new Point(px + 1, py),
                    Cursor = Cursors.IBeam,
                    Visible = string.IsNullOrEmpty(InnerBox.Text)
                };
                ph.Click += (s, e) => InnerBox.Focus();
                InnerBox.TextChanged += (s, e) => ph.Visible = string.IsNullOrEmpty(InnerBox.Text);
                Controls.Add(ph);
                ph.BringToFront();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Math.Max(2, Width - 1), Math.Max(2, Height - 1));
            int rad = Math.Max(5, (int)Math.Round(6 * _dpi));

            using (GraphicsPath p = FenceChromeForm.CreateRoundRectPath(r, rad))
            using (Brush bg = new SolidBrush(_pal.CardBg))
            using (Pen bp = new Pen(_focused ? Color.FromArgb(145, _pal.Accent) : _pal.Border, 1f))
            {
                g.FillPath(bg, p);
                g.DrawPath(bp, p);
                // Win11 Fluent 2 signature rounded bottom accent focus underline
                if (_focused)
                {
                    GraphicsState saved = g.Save();
                    g.SetClip(p, CombineMode.Intersect);
                    int barH = Math.Max(2, (int)Math.Round(2.2f * _dpi));
                    using (Brush ab = new SolidBrush(_pal.Accent))
                        g.FillRectangle(ab, r.X, r.Bottom - barH + 1, r.Width + 1, barH);
                    g.Restore(saved);
                }
            }
        }
    }

    internal sealed class FluentPriorityPicker : Control
    {
        private readonly FluentDialogPalette _pal;
        private readonly float _dpi;
        private readonly string[] _labels = { "普通", "重要", "紧急" };
        private readonly Color[] _dots;
        private readonly Timer _animTimer;
        private int _selected;
        private int _hoverIdx = -1;
        private float _animPos;
        private float _animFrom;
        private float _animTarget;
        private long _animStartTicks;
        private bool _animating;
        public event EventHandler SelectedChanged;

        internal float AnimPos { get { return _animPos; } }
        internal bool IsAnimating { get { return _animating; } }

        public int SelectedIndex
        {
            get { return _selected; }
            set
            {
                int v = Math.Max(0, Math.Min(2, value));
                if (_selected == v) return;
                _selected = v;
                _animFrom = _animPos;
                _animTarget = v;
                _animStartTicks = Stopwatch.GetTimestamp();
                _animating = true;
                if (!IsDisposed && _animTimer != null && !_animTimer.Enabled)
                    _animTimer.Start();
                Invalidate();
                if (SelectedChanged != null) SelectedChanged(this, EventArgs.Empty);
            }
        }

        public FluentPriorityPicker(FluentDialogPalette pal, float dpi, Font font, int initial, string[] customLabels = null, Color[] customDots = null)
        {
            _pal = pal;
            _dpi = Math.Max(1f, dpi);
            Font = font;
            if (customLabels != null && customLabels.Length == 3)
                _labels = customLabels;
            _selected = Math.Max(0, Math.Min(2, initial));
            _animPos = _animFrom = _animTarget = _selected;
            _dots = (customDots != null && customDots.Length == 3)
                ? customDots
                : new[] { pal.ReadableAccent(), Color.FromArgb(234, 154, 28), Color.FromArgb(232, 78, 68) };
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            _animTimer = new Timer { Interval = 15 };
            _animTimer.Tick += (s, e) => StepAnim();
        }

        private void StepAnim()
        {
            if (!_animating) { _animTimer.Stop(); return; }
            const double durMs = 200.0;
            double elapsedMs = (Stopwatch.GetTimestamp() - _animStartTicks) * 1000.0 / Stopwatch.Frequency;
            if (elapsedMs >= durMs)
            {
                _animPos = _animTarget;
                _animating = false;
                _animTimer.Stop();
            }
            else
            {
                double u = Math.Max(0.0, Math.Min(1.0, elapsedMs / durMs));
                double ease = 1.0 - Math.Pow(1.0 - u, 3.0);
                _animPos = (float)(_animFrom + (_animTarget - _animFrom) * ease);
            }
            if (!IsDisposed) Invalidate();
        }

        private static Color Blend(Color a, Color b, float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            return Color.FromArgb(
                (int)Math.Round(a.A + (b.A - a.A) * t),
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _animTimer != null)
            {
                _animTimer.Stop();
                _animTimer.Dispose();
            }
            base.Dispose(disposing);
        }

        private Rectangle GetSegRect(int idx)
        {
            int inset = Math.Max(3, (int)Math.Round(3 * _dpi));
            int gap = Math.Max(3, (int)Math.Round(3 * _dpi));
            int segW = Math.Max(24, (Width - 1 - inset * 2 - gap * 2) / 3);
            int x = inset + idx * (segW + gap);
            int w = idx == 2 ? Math.Max(24, Width - 1 - inset - x) : segW;
            return new Rectangle(x, inset, w, Math.Max(16, Height - 1 - inset * 2));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = -1;
            for (int i = 0; i < 3; i++)
                if (GetSegRect(i).Contains(e.Location)) { h = i; break; }
            if (h != _hoverIdx) { _hoverIdx = h; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { _hoverIdx = -1; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                for (int i = 0; i < 3; i++)
                    if (GetSegRect(i).Contains(e.Location)) { SelectedIndex = i; break; }
            }
            base.OnMouseDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Rectangle track = new Rectangle(0, 0, Math.Max(2, Width - 1), Math.Max(2, Height - 1));
            int rad = Math.Max(6, (int)Math.Round(7 * _dpi));
            using (GraphicsPath tp = FenceChromeForm.CreateRoundRectPath(track, rad))
            using (Brush bg = new SolidBrush(_pal.SubtleBg))
            using (Pen bp = new Pen(_pal.Border, 1f))
            {
                g.FillPath(bg, tp);
                g.DrawPath(bp, tp);
            }

            Rectangle[] segs = { GetSegRect(0), GetSegRect(1), GetSegRect(2) };
            int segRad = Math.Max(4, (int)Math.Round(5 * _dpi));

            // Hover pill for non-selected segment
            if (_hoverIdx >= 0 && _hoverIdx < 3 && _hoverIdx != _selected)
            {
                using (GraphicsPath hp = FenceChromeForm.CreateRoundRectPath(segs[_hoverIdx], segRad))
                using (Brush hb = new SolidBrush(_pal.HoverBg))
                    g.FillPath(hb, hp);
            }

            // Smooth 60 FPS sliding active selector capsule + interpolated border tint
            float pos = Math.Max(0f, Math.Min(2f, _animPos));
            int i0 = Math.Min(1, (int)Math.Floor(pos));
            int i1 = Math.Min(2, i0 + 1);
            float frac = Math.Max(0f, Math.Min(1f, pos - i0));
            Rectangle r0 = segs[i0];
            Rectangle r1 = segs[i1];
            Rectangle pillR = new Rectangle(
                (int)Math.Round(r0.X + (r1.X - r0.X) * frac),
                r0.Y,
                Math.Max(20, (int)Math.Round(r0.Width + (r1.Width - r0.Width) * frac)),
                r0.Height);
            Color borderDot = Blend(_dots[i0], _dots[i1], frac);
            using (GraphicsPath sp = FenceChromeForm.CreateRoundRectPath(pillR, segRad))
            using (Brush sb = new SolidBrush(_pal.CardBg))
            using (Pen ap = new Pen(Color.FromArgb(_pal.IsLight ? 120 : 165, borderDot), 1.2f))
            {
                g.FillPath(sb, sp);
                g.DrawPath(ap, sp);
            }

            int dotD = Math.Max(6, (int)Math.Round(7 * _dpi));
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                for (int i = 0; i < 3; i++)
                {
                    Rectangle sr = segs[i];
                    float closeness = Math.Max(0f, 1f - Math.Abs(pos - i));
                    Color txtCol = Blend(_pal.TextMuted, _pal.TextPrimary, closeness);

                    SizeF txtSz = g.MeasureString(_labels[i], Font);
                    int gap = Math.Max(5, (int)Math.Round(5 * _dpi));
                    int totW = dotD + gap + (int)Math.Ceiling(txtSz.Width);
                    int sx = sr.X + (sr.Width - totW) / 2;
                    using (Brush db = new SolidBrush(_dots[i]))
                        g.FillEllipse(db, sx, sr.Y + (sr.Height - dotD) / 2, dotD, dotD);
                    using (Brush tb = new SolidBrush(txtCol))
                        g.DrawString(_labels[i], Font, tb, new RectangleF(sx + dotD + gap, sr.Y, txtSz.Width + 6, sr.Height), sf);
                }
            }
        }
    }

    internal sealed class FluentDateChip : Control
    {
        private static readonly string[] WeekChars = { "日", "一", "二", "三", "四", "五", "六" };
        private readonly FluentDialogPalette _pal;
        private readonly float _dpi;
        private DateTime _value;
        private bool _hover;
        private Form _dropPopup;
        public event EventHandler ValueChanged;

        public DateTime Value
        {
            get { return _value; }
            set
            {
                if (_value.Date == value.Date) return;
                _value = value.Date;
                Invalidate();
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }

        public FluentDateChip(FluentDialogPalette pal, float dpi, Font font, DateTime initial)
        {
            _pal = pal;
            _dpi = Math.Max(1f, dpi);
            Font = font;
            _value = initial.Date < new DateTime(1900, 1, 1) ? DateTime.Today : initial.Date;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            if (!Enabled) return;
            OpenMiniCalendar();
        }

        private void OpenMiniCalendar()
        {
            if (_dropPopup != null && !_dropPopup.IsDisposed) { _dropPopup.Close(); return; }
            Point screenLoc = PointToScreen(new Point(0, Height + 4));
            var cal = new FluentMiniCalendarPopup(_pal, _dpi, _value, picked =>
            {
                Value = picked;
            });
            Rectangle work = Screen.FromPoint(screenLoc).WorkingArea;
            int x = Math.Max(work.Left + 6, Math.Min(work.Right - cal.Width - 6, screenLoc.X));
            int y = (screenLoc.Y + cal.Height <= work.Bottom - 6) ? screenLoc.Y : Math.Max(work.Top + 6, PointToScreen(Point.Empty).Y - cal.Height - 4);
            cal.Location = new Point(x, y);
            _dropPopup = cal;
            cal.Show(FindForm());
            cal.Activate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Rectangle r = new Rectangle(0, 0, Math.Max(2, Width - 1), Math.Max(2, Height - 1));
            int rad = Math.Max(5, (int)Math.Round(6 * _dpi));
            Color bg = !Enabled ? _pal.SubtleBg : (_hover ? _pal.HoverBg : _pal.CardBg);
            Color border = !Enabled ? _pal.Hairline : (_hover ? Color.FromArgb(145, _pal.Accent) : _pal.Border);

            using (GraphicsPath p = FenceChromeForm.CreateRoundRectPath(r, rad))
            using (Brush b = new SolidBrush(bg))
            using (Pen pen = new Pen(border, 1f))
            {
                g.FillPath(b, p);
                g.DrawPath(pen, p);
            }

            string text = string.Format("{0:yyyy-MM-dd}  周{1}", _value, WeekChars[(int)_value.DayOfWeek]);
            int pad = Math.Max(8, (int)Math.Round(9 * _dpi));
            int chevW = Math.Max(14, (int)Math.Round(16 * _dpi));
            using (Brush tb = new SolidBrush(Enabled ? _pal.TextPrimary : Color.FromArgb(120, _pal.TextMuted)))
            using (Brush cb = new SolidBrush(Enabled ? _pal.TextMuted : Color.FromArgb(95, _pal.TextMuted)))
            using (StringFormat sfL = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            using (StringFormat sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                g.DrawString(text, Font, tb, new RectangleF(pad, 0, Math.Max(16, Width - pad - chevW - 4), Height), sfL);
                g.DrawString("▾", Font, cb, new RectangleF(Width - chevW - 3, 0, chevW, Height), sfC);
            }
        }
    }

    internal sealed class FluentTimeChip : Control
    {
        private readonly FluentDialogPalette _pal;
        private readonly float _dpi;
        private bool _hasTime;
        private int _hour;
        private int _minute;
        private bool _hoverMain;
        private bool _hoverClear;
        private Form _dropPopup;

        public bool HasTime { get { return _hasTime; } set { _hasTime = value; Invalidate(); } }
        public int Hour { get { return _hour; } set { _hour = ((value % 24) + 24) % 24; Invalidate(); } }
        public int Minute { get { return _minute; } set { _minute = ((value % 60) + 60) % 60; Invalidate(); } }

        public string FormattedTime
        {
            get { return _hasTime ? string.Format("{0:D2}:{1:D2}", _hour, _minute) : null; }
        }

        public FluentTimeChip(FluentDialogPalette pal, float dpi, Font font, bool hasInit, int defHour, int defMin)
        {
            _pal = pal;
            _dpi = Math.Max(1f, dpi);
            Font = font;
            _hasTime = hasInit;
            _hour = Math.Max(0, Math.Min(23, defHour));
            _minute = Math.Max(0, Math.Min(59, defMin));
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        private Rectangle ClearRect()
        {
            int cw = Math.Max(18, (int)Math.Round(20 * _dpi));
            return new Rectangle(Width - cw - 2, 2, cw, Math.Max(12, Height - 5));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool hc = Enabled && _hasTime && ClearRect().Contains(e.Location);
            bool hm = Enabled && !hc;
            if (hc != _hoverClear || hm != _hoverMain) { _hoverClear = hc; _hoverMain = hm; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { _hoverMain = false; _hoverClear = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnEnabledChanged(EventArgs e) { if (!Enabled) _hasTime = false; Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!Enabled || e.Button != MouseButtons.Left) return;
            if (_hasTime && ClearRect().Contains(e.Location))
            {
                _hasTime = false;
                Invalidate();
                return;
            }
            if (!_hasTime)
            {
                _hasTime = true;
                Invalidate();
            }
            OpenTimePopup();
        }

        private void OpenTimePopup()
        {
            if (_dropPopup != null && !_dropPopup.IsDisposed) { _dropPopup.Close(); return; }
            Point screenLoc = PointToScreen(new Point(0, Height + 4));
            var tp = new FluentMiniTimePopup(_pal, _dpi, _hour, _minute, (h, m, cleared) =>
            {
                if (cleared) _hasTime = false;
                else { _hasTime = true; _hour = h; _minute = m; }
                Invalidate();
            });
            Rectangle work = Screen.FromPoint(screenLoc).WorkingArea;
            int x = Math.Max(work.Left + 6, Math.Min(work.Right - tp.Width - 6, screenLoc.X - (tp.Width - Width)));
            int y = (screenLoc.Y + tp.Height <= work.Bottom - 6) ? screenLoc.Y : Math.Max(work.Top + 6, PointToScreen(Point.Empty).Y - tp.Height - 4);
            tp.Location = new Point(x, y);
            _dropPopup = tp;
            tp.Show(FindForm());
            tp.Activate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Rectangle r = new Rectangle(0, 0, Math.Max(2, Width - 1), Math.Max(2, Height - 1));
            int rad = Math.Max(5, (int)Math.Round(6 * _dpi));

            if (!Enabled)
            {
                using (GraphicsPath p = FenceChromeForm.CreateRoundRectPath(r, rad))
                using (Brush b = new SolidBrush(_pal.SubtleBg))
                using (Pen pen = new Pen(_pal.Hairline, 1f))
                { g.FillPath(b, p); g.DrawPath(pen, p); }
                using (Brush tb = new SolidBrush(Color.FromArgb(100, _pal.TextMuted)))
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString("时间可选", Font, tb, r, sf);
                return;
            }

            if (!_hasTime)
            {
                using (GraphicsPath p = FenceChromeForm.CreateRoundRectPath(r, rad))
                using (Brush b = new SolidBrush(_hoverMain ? _pal.HoverBg : _pal.SubtleBg))
                using (Pen pen = new Pen(_hoverMain ? Color.FromArgb(135, _pal.Accent) : _pal.Border, 1f) { DashStyle = DashStyle.Dash })
                { g.FillPath(b, p); g.DrawPath(pen, p); }
                using (Brush tb = new SolidBrush(_hoverMain ? _pal.ReadableAccent() : _pal.TextMuted))
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString("+ 具体时间", Font, tb, r, sf);
                return;
            }

            using (GraphicsPath p = FenceChromeForm.CreateRoundRectPath(r, rad))
            using (Brush b = new SolidBrush(_hoverMain ? Color.FromArgb(_pal.IsLight ? 38 : 62, _pal.Accent) : _pal.AccentSoftBg))
            using (Pen pen = new Pen(Color.FromArgb(145, _pal.Accent), 1f))
            { g.FillPath(b, p); g.DrawPath(pen, p); }

            Rectangle cr = ClearRect();
            using (Brush tb = new SolidBrush(_pal.ReadableAccent()))
            using (StringFormat sfL = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString(string.Format("{0:D2}:{1:D2}", _hour, _minute), Font, tb, new RectangleF(4, 0, Math.Max(20, cr.Left - 4), Height), sfL);

            if (_hoverClear)
            {
                using (GraphicsPath cp = FenceChromeForm.CreateRoundRectPath(cr, 4))
                using (Brush cb = new SolidBrush(_pal.DangerBg))
                    g.FillPath(cb, cp);
            }
            using (Brush xb = new SolidBrush(_hoverClear ? _pal.DangerFg : _pal.TextMuted))
            using (StringFormat sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString("×", Font, xb, cr, sfC);
        }
    }

    internal sealed class FluentMiniCalendarPopup : Form
    {
        private static readonly string[] Wk = { "日", "一", "二", "三", "四", "五", "六" };
        private readonly FluentDialogPalette _pal;
        private readonly float _dpi;
        private readonly Action<DateTime> _onPick;
        private int _year;
        private int _month;
        private DateTime _selected;
        private int _hoverDayIdx = -1;
        private int _hoverBtn = -1; // 0=prev, 1=next, 2=today, 3=tmr, 4=nextWeek

        public FluentMiniCalendarPopup(FluentDialogPalette pal, float dpi, DateTime initial, Action<DateTime> onPick)
        {
            _pal = pal;
            _dpi = Math.Max(1f, dpi);
            _selected = initial.Date;
            _year = _selected.Year;
            _month = _selected.Month;
            _onPick = onPick;

            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = pal.CardBg;
            Size = new Size((int)Math.Round(244 * _dpi), (int)Math.Round(256 * _dpi));
            DoubleBuffered = true;
            KeyPreview = true;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int dark = _pal.IsLight ? 0 : 1;
            NativeMethods.DwmSetWindowAttribute(Handle, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            NativeMethods.ApplyWin11RoundedCorners(Handle);
            NativeMethods.SetWin11WindowBorderColor(Handle, _pal.Border);
        }

        protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); try { Close(); } catch { } }
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Close(); base.OnKeyDown(e); }

        private void LayoutRects(out Rectangle prevR, out Rectangle nextR, out Rectangle gridR, out Rectangle[] quickBtns)
        {
            int pad = (int)Math.Round(10 * _dpi);
            int hdrH = (int)Math.Round(26 * _dpi);
            int btnSz = (int)Math.Round(24 * _dpi);
            nextR = new Rectangle(Width - pad - btnSz, pad, btnSz, btnSz);
            prevR = new Rectangle(nextR.Left - 4 - btnSz, pad, btnSz, btnSz);

            int footH = (int)Math.Round(26 * _dpi);
            int qGap = (int)Math.Round(6 * _dpi);
            int qW = (Width - pad * 2 - qGap * 2) / 3;
            int qY = Height - pad - footH;
            quickBtns = new[]
            {
                new Rectangle(pad, qY, qW, footH),
                new Rectangle(pad + qW + qGap, qY, qW, footH),
                new Rectangle(pad + (qW + qGap) * 2, qY, Width - pad - (pad + (qW + qGap) * 2), footH)
            };
            int weekH = (int)Math.Round(18 * _dpi);
            gridR = new Rectangle(pad, pad + hdrH + weekH + 4, Width - pad * 2, Math.Max(60, qY - (pad + hdrH + weekH + 10)));
        }

        private DateTime GridStart()
        {
            DateTime f = new DateTime(_year, _month, 1);
            int dow = (int)f.DayOfWeek;
            return f.AddDays(-dow);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Rectangle prevR, nextR, gridR;
            Rectangle[] qBtns;
            LayoutRects(out prevR, out nextR, out gridR, out qBtns);
            int hb = -1, hd = -1;
            if (prevR.Contains(e.Location)) hb = 0;
            else if (nextR.Contains(e.Location)) hb = 1;
            else
            {
                for (int i = 0; i < qBtns.Length; i++) if (qBtns[i].Contains(e.Location)) { hb = 2 + i; break; }
            }
            if (hb < 0 && gridR.Contains(e.Location))
            {
                int col = Math.Max(0, Math.Min(6, (int)((e.X - gridR.X) * 7f / gridR.Width)));
                int row = Math.Max(0, Math.Min(5, (int)((e.Y - gridR.Y) * 6f / gridR.Height)));
                hd = row * 7 + col;
            }
            if (hb != _hoverBtn || hd != _hoverDayIdx)
            {
                _hoverBtn = hb;
                _hoverDayIdx = hd;
                Cursor = (hb >= 0 || hd >= 0) ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Rectangle prevR, nextR, gridR;
            Rectangle[] qBtns;
            LayoutRects(out prevR, out nextR, out gridR, out qBtns);
            if (prevR.Contains(e.Location)) { DateTime d = new DateTime(_year, _month, 1).AddMonths(-1); _year = d.Year; _month = d.Month; Invalidate(); return; }
            if (nextR.Contains(e.Location)) { DateTime d = new DateTime(_year, _month, 1).AddMonths(1); _year = d.Year; _month = d.Month; Invalidate(); return; }
            if (qBtns[0].Contains(e.Location)) { Pick(DateTime.Today); return; }
            if (qBtns[1].Contains(e.Location)) { Pick(DateTime.Today.AddDays(1)); return; }
            if (qBtns[2].Contains(e.Location)) { Pick(DateTime.Today.AddDays(7)); return; }
            if (gridR.Contains(e.Location))
            {
                int col = Math.Max(0, Math.Min(6, (int)((e.X - gridR.X) * 7f / gridR.Width)));
                int row = Math.Max(0, Math.Min(5, (int)((e.Y - gridR.Y) * 6f / gridR.Height)));
                Pick(GridStart().AddDays(row * 7 + col));
            }
        }

        private void Pick(DateTime d)
        {
            if (_onPick != null) _onPick(d.Date);
            Close();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(_pal.CardBg);

            Rectangle prevR, nextR, gridR;
            Rectangle[] qBtns;
            LayoutRects(out prevR, out nextR, out gridR, out qBtns);
            int pad = (int)Math.Round(10 * _dpi);

            using (Font fHdr = new Font("Microsoft YaHei UI", 12.2f * _dpi, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fWk = new Font("Microsoft YaHei UI", 10f * _dpi, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fDay = new Font("Microsoft YaHei UI", 11f * _dpi, FontStyle.Regular, GraphicsUnit.Pixel))
            using (Font fDayB = new Font("Microsoft YaHei UI", 11f * _dpi, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fQ = new Font("Microsoft YaHei UI", 10.5f * _dpi, FontStyle.Regular, GraphicsUnit.Pixel))
            using (StringFormat sfL = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
            using (StringFormat sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                using (Brush hb = new SolidBrush(_pal.TextPrimary))
                    g.DrawString(string.Format("{0}年 {1}月", _year, _month), fHdr, hb, new RectangleF(pad, pad, prevR.Left - pad - 4, prevR.Height), sfL);

                Action<Rectangle, bool, bool> drawNav = (nr, isNext, hov) =>
                {
                    Rectangle drawR = new Rectangle(nr.X, nr.Y, Math.Max(2, nr.Width - 1), Math.Max(2, nr.Height - 1));
                    using (GraphicsPath p = FenceChromeForm.CreateRoundRectPath(drawR, Math.Max(4, (int)Math.Round(6 * _dpi))))
                    using (Brush b = new SolidBrush(hov ? _pal.AccentSoftBg : _pal.SubtleBg))
                    using (Pen bd = new Pen(hov ? _pal.ReadableAccent() : _pal.Border, 1f))
                    {
                        g.FillPath(b, p);
                        g.DrawPath(bd, p);
                    }
                    float cx = drawR.X + drawR.Width * 0.5f;
                    float cy = drawR.Y + drawR.Height * 0.5f;
                    float armY = Math.Max(3.2f, Math.Min(drawR.Height * 0.21f, 4.4f * _dpi));
                    float armX = armY * 0.56f;
                    PointF[] pts = isNext
                        ? new[] { new PointF(cx - armX, cy - armY), new PointF(cx + armX, cy), new PointF(cx - armX, cy + armY) }
                        : new[] { new PointF(cx + armX, cy - armY), new PointF(cx - armX, cy), new PointF(cx + armX, cy + armY) };
                    using (Pen cp = new Pen(hov ? _pal.ReadableAccent() : _pal.TextPrimary, Math.Max(1.45f, 1.55f * _dpi))
                        { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                        g.DrawLines(cp, pts);
                };
                drawNav(prevR, false, _hoverBtn == 0);
                drawNav(nextR, true, _hoverBtn == 1);

                float colW = gridR.Width / 7f;
                float rowH = gridR.Height / 6f;
                int wkY = prevR.Bottom + 4;
                for (int c = 0; c < 7; c++)
                {
                    using (Brush wb = new SolidBrush((c == 0 || c == 6) ? _pal.ReadableAccent() : _pal.TextMuted))
                        g.DrawString(Wk[c], fWk, wb, new RectangleF(gridR.X + c * colW, wkY, colW, (int)(18 * _dpi)), sfC);
                }

                DateTime cur = GridStart();
                DateTime today = DateTime.Today;
                float dayEm = 11.4f * _dpi;
                using (FontFamily dayFam = new FontFamily("Segoe UI"))
                using (StringFormat sfPath = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Near })
                {
                    float refMidRegY, refMidBoldY;
                    using (var rp = new GraphicsPath())
                    {
                        rp.AddString("08", dayFam, (int)FontStyle.Regular, dayEm, PointF.Empty, sfPath);
                        RectangleF rb = rp.GetBounds();
                        refMidRegY = rb.Y + rb.Height * 0.5f;
                    }
                    using (var rp = new GraphicsPath())
                    {
                        rp.AddString("08", dayFam, (int)FontStyle.Bold, dayEm, PointF.Empty, sfPath);
                        RectangleF rb = rp.GetBounds();
                        refMidBoldY = rb.Y + rb.Height * 0.5f;
                    }

                    for (int i = 0; i < 42; i++)
                    {
                        DateTime d = cur.AddDays(i);
                        int rIdx = i / 7, cIdx = i % 7;
                        Rectangle cell = new Rectangle(
                            gridR.X + (int)Math.Floor(cIdx * colW) + 1,
                            gridR.Y + (int)Math.Floor(rIdx * rowH) + 1,
                            Math.Max(10, (int)Math.Floor(colW) - 2),
                            Math.Max(10, (int)Math.Floor(rowH) - 2));

                        bool isSel = d == _selected;
                        bool isToday = d == today;
                        bool inMo = d.Month == _month;
                        if (isSel)
                        {
                            using (GraphicsPath cp = FenceChromeForm.CreateRoundRectPath(cell, 5))
                            using (Brush ab = new SolidBrush(_pal.Accent))
                                g.FillPath(ab, cp);
                        }
                        else if (i == _hoverDayIdx || isToday)
                        {
                            using (GraphicsPath cp = FenceChromeForm.CreateRoundRectPath(cell, 5))
                            using (Brush hb = new SolidBrush(i == _hoverDayIdx ? _pal.HoverBg : _pal.AccentSoftBg))
                            {
                                g.FillPath(hb, cp);
                                if (isToday)
                                    using (Pen tp = new Pen(_pal.Accent, 1.2f)) g.DrawPath(tp, cp);
                            }
                        }

                        Color fg = isSel ? _pal.AccentText : (!inMo ? Color.FromArgb(95, _pal.TextMuted) : _pal.TextPrimary);
                        bool bold = isSel || isToday;
                        using (var dp = new GraphicsPath())
                        {
                            dp.AddString(d.Day.ToString(), dayFam, (int)(bold ? FontStyle.Bold : FontStyle.Regular), dayEm, PointF.Empty, sfPath);
                            RectangleF gb = dp.GetBounds();
                            if (gb.Width > 0.01f && gb.Height > 0.01f)
                            {
                                using (var mx = new Matrix())
                                {
                                    mx.Translate((cell.X + cell.Width * 0.5f) - (gb.X + gb.Width * 0.5f), (cell.Y + cell.Height * 0.5f) - (bold ? refMidBoldY : refMidRegY));
                                    dp.Transform(mx);
                                }
                                using (Brush fb = new SolidBrush(fg))
                                    g.FillPath(fb, dp);
                            }
                        }
                    }
                }

                string[] qLabels = { "今天", "明天", "下周" };
                for (int i = 0; i < 3; i++)
                {
                    using (GraphicsPath qp = FenceChromeForm.CreateRoundRectPath(qBtns[i], 5))
                    using (Brush qb = new SolidBrush(_hoverBtn == 2 + i ? _pal.HoverBg : _pal.SubtleBg))
                        g.FillPath(qb, qp);
                    using (Brush tb = new SolidBrush(_pal.TextPrimary))
                        g.DrawString(qLabels[i], fQ, tb, qBtns[i], sfC);
                }
            }
        }
    }

    internal sealed class FluentMiniTimePopup : Form
    {
        private readonly FluentDialogPalette _pal;
        private readonly float _dpi;
        private readonly Action<int, int, bool> _onApply;
        private int _hour;
        private int _minute;
        private int _hoverZone = -1; // 0=h+,1=h-,2=m+,3=m-, 10..14 presets, 20=clear, 21=ok
        private static readonly int[,] Presets = { { 9, 0 }, { 12, 0 }, { 14, 0 }, { 18, 0 }, { 21, 0 } };

        public FluentMiniTimePopup(FluentDialogPalette pal, float dpi, int hour, int min, Action<int, int, bool> onApply)
        {
            _pal = pal;
            _dpi = Math.Max(1f, dpi);
            _hour = ((hour % 24) + 24) % 24;
            _minute = ((min % 60) + 60) % 60;
            _onApply = onApply;

            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = pal.CardBg;
            Size = new Size((int)Math.Round(226 * _dpi), (int)Math.Round(186 * _dpi));
            DoubleBuffered = true;
            KeyPreview = true;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int dark = _pal.IsLight ? 0 : 1;
            NativeMethods.DwmSetWindowAttribute(Handle, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            NativeMethods.ApplyWin11RoundedCorners(Handle);
            NativeMethods.SetWin11WindowBorderColor(Handle, _pal.Border);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (_onApply != null) _onApply(_hour, _minute, false);
            try { Close(); } catch { }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape || e.KeyCode == Keys.Enter)
            {
                if (_onApply != null) _onApply(_hour, _minute, false);
                Close();
            }
            base.OnKeyDown(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            int dir = e.Delta > 0 ? 1 : -1;
            if (e.X < Width / 2) _hour = (_hour + dir + 24) % 24;
            else _minute = ((_minute + dir * 5) % 60 + 60) % 60;
            if (_onApply != null) _onApply(_hour, _minute, false);
            Invalidate();
            base.OnMouseWheel(e);
        }

        private void LayoutZones(out Rectangle hUp, out Rectangle hDn, out Rectangle mUp, out Rectangle mDn, out Rectangle[] preR, out Rectangle clrR, out Rectangle okR)
        {
            int pad = (int)Math.Round(10 * _dpi);
            int colW = (int)Math.Round(56 * _dpi);
            int cx = Width / 2;
            int hX = cx - colW - (int)(8 * _dpi);
            int mX = cx + (int)(8 * _dpi);
            int btnH = (int)Math.Round(22 * _dpi);
            int valH = (int)Math.Round(34 * _dpi);
            hUp = new Rectangle(hX, pad, colW, btnH);
            hDn = new Rectangle(hX, pad + btnH + valH, colW, btnH);
            mUp = new Rectangle(mX, pad, colW, btnH);
            mDn = new Rectangle(mX, pad + btnH + valH, colW, btnH);

            int pY = hDn.Bottom + (int)Math.Round(10 * _dpi);
            int pH = (int)Math.Round(22 * _dpi);
            int pGap = (int)Math.Round(4 * _dpi);
            int pW = (Width - pad * 2 - pGap * 4) / 5;
            preR = new Rectangle[5];
            for (int i = 0; i < 5; i++)
                preR[i] = new Rectangle(pad + i * (pW + pGap), pY, pW, pH);

            int fH = (int)Math.Round(26 * _dpi);
            int fY = Height - pad - fH;
            clrR = new Rectangle(pad, fY, (int)Math.Round(72 * _dpi), fH);
            okR = new Rectangle(Width - pad - (int)Math.Round(66 * _dpi), fY, (int)Math.Round(66 * _dpi), fH);
        }

        private int HitZone(Point pt)
        {
            Rectangle hUp, hDn, mUp, mDn, clrR, okR;
            Rectangle[] preR;
            LayoutZones(out hUp, out hDn, out mUp, out mDn, out preR, out clrR, out okR);
            if (hUp.Contains(pt)) return 0;
            if (hDn.Contains(pt)) return 1;
            if (mUp.Contains(pt)) return 2;
            if (mDn.Contains(pt)) return 3;
            for (int i = 0; i < 5; i++) if (preR[i].Contains(pt)) return 10 + i;
            if (clrR.Contains(pt)) return 20;
            if (okR.Contains(pt)) return 21;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int hz = HitZone(e.Location);
            if (hz != _hoverZone) { _hoverZone = hz; Cursor = hz >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int hz = HitZone(e.Location);
            if (hz == 0) _hour = (_hour + 1) % 24;
            else if (hz == 1) _hour = (_hour + 23) % 24;
            else if (hz == 2) _minute = (_minute + 5) % 60;
            else if (hz == 3) _minute = (_minute + 55) % 60;
            else if (hz >= 10 && hz <= 14) { _hour = Presets[hz - 10, 0]; _minute = Presets[hz - 10, 1]; if (_onApply != null) _onApply(_hour, _minute, false); Close(); return; }
            else if (hz == 20) { if (_onApply != null) _onApply(_hour, _minute, true); Close(); return; }
            else if (hz == 21) { if (_onApply != null) _onApply(_hour, _minute, false); Close(); return; }
            else return;
            if (_onApply != null) _onApply(_hour, _minute, false);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(_pal.CardBg);

            Rectangle hUp, hDn, mUp, mDn, clrR, okR;
            Rectangle[] preR;
            LayoutZones(out hUp, out hDn, out mUp, out mDn, out preR, out clrR, out okR);

            using (Font fNum = new Font("Segoe UI", 22f * _dpi, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fArr = new Font("Microsoft YaHei UI", 10f * _dpi, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fPre = new Font("Segoe UI", 9.8f * _dpi, FontStyle.Regular, GraphicsUnit.Pixel))
            using (Font fBtn = new Font("Microsoft YaHei UI", 11f * _dpi, FontStyle.Bold, GraphicsUnit.Pixel))
            using (StringFormat sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                Action<Rectangle, string, bool> drawStep = (r, txt, hov) =>
                {
                    using (GraphicsPath p = FenceChromeForm.CreateRoundRectPath(r, 5))
                    using (Brush b = new SolidBrush(hov ? _pal.HoverBg : _pal.SubtleBg))
                        g.FillPath(b, p);
                    using (Brush tb = new SolidBrush(_pal.TextMuted))
                        g.DrawString(txt, fArr, tb, r, sfC);
                };
                drawStep(hUp, "▲", _hoverZone == 0);
                drawStep(hDn, "▼", _hoverZone == 1);
                drawStep(mUp, "▲", _hoverZone == 2);
                drawStep(mDn, "▼", _hoverZone == 3);

                Rectangle hVal = new Rectangle(hUp.X, hUp.Bottom, hUp.Width, hDn.Top - hUp.Bottom);
                Rectangle mVal = new Rectangle(mUp.X, mUp.Bottom, mUp.Width, mDn.Top - mUp.Bottom);
                Rectangle colonR = new Rectangle(hUp.Right, hUp.Bottom - 2, mUp.Left - hUp.Right, hDn.Top - hUp.Bottom);
                using (Brush nb = new SolidBrush(_pal.TextPrimary))
                {
                    g.DrawString(_hour.ToString("D2"), fNum, nb, hVal, sfC);
                    g.DrawString(_minute.ToString("D2"), fNum, nb, mVal, sfC);
                }
                using (Brush cb = new SolidBrush(_pal.TextMuted))
                    g.DrawString(":", fNum, cb, colonR, sfC);

                for (int i = 0; i < 5; i++)
                {
                    bool act = _hour == Presets[i, 0] && _minute == Presets[i, 1];
                    using (GraphicsPath pp = FenceChromeForm.CreateRoundRectPath(preR[i], 4))
                    using (Brush pb = new SolidBrush(act ? _pal.AccentSoftBg : (_hoverZone == 10 + i ? _pal.HoverBg : _pal.SubtleBg)))
                        g.FillPath(pb, pp);
                    using (Brush tb = new SolidBrush(act ? _pal.ReadableAccent() : _pal.TextPrimary))
                        g.DrawString(string.Format("{0:D2}:{1:D2}", Presets[i, 0], Presets[i, 1]), fPre, tb, preR[i], sfC);
                }

                using (GraphicsPath cp = FenceChromeForm.CreateRoundRectPath(clrR, 5))
                using (Brush cb = new SolidBrush(_hoverZone == 20 ? _pal.DangerHoverBg : _pal.DangerBg))
                    g.FillPath(cb, cp);
                using (Brush tb = new SolidBrush(_pal.DangerFg))
                    g.DrawString("清除时间", fBtn, tb, clrR, sfC);

                using (GraphicsPath op = FenceChromeForm.CreateRoundRectPath(okR, 5))
                using (Brush ob = new SolidBrush(_hoverZone == 21 ? ControlPaint.Light(_pal.Accent, 0.08f) : _pal.Accent))
                    g.FillPath(ob, op);
                using (Brush tb = new SolidBrush(_pal.AccentText))
                    g.DrawString("确定", fBtn, tb, okR, sfC);
            }
        }
    }

    internal sealed class FluentWidgetDialogForm : Form
    {
        public FluentDialogPalette Palette { get; private set; }
        public float Dpi { get; private set; }
        public string DialogTitle { get; private set; }
        public string CardKindIcon { get; private set; }
        public int HeaderHeightPx { get; private set; }
        public int FooterHeightPx { get; private set; }
        public event Action CloseRequested;

        private bool _closeHover;
        private bool _dragging;
        private Point _dragOffset;

        public FluentWidgetDialogForm(string title, string cardKindIcon, FluentDialogPalette palette, float dpi, Rectangle bounds)
        {
            DialogTitle = title;
            CardKindIcon = cardKindIcon;
            Palette = palette;
            Dpi = Math.Max(1f, dpi);
            HeaderHeightPx = (int)Math.Round(44 * Dpi);
            FooterHeightPx = (int)Math.Round(54 * Dpi);

            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            ControlBox = false;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = palette.CanvasBg;
            ForeColor = palette.TextPrimary;
            Bounds = bounds;
            DoubleBuffered = true;
            KeyPreview = true;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int dark = Palette.IsLight ? 0 : 1;
            NativeMethods.DwmSetWindowAttribute(Handle, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            NativeMethods.ApplyWin11RoundedCorners(Handle);
            NativeMethods.SetWin11WindowBorderColor(Handle, Palette.Border);
        }

        private Rectangle CloseBtnRect()
        {
            int sz = (int)Math.Round(28 * Dpi);
            int pad = (int)Math.Round(10 * Dpi);
            return new Rectangle(Width - pad - sz, (HeaderHeightPx - sz) / 2, sz, sz);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragging)
            {
                Location = new Point(Cursor.Position.X - _dragOffset.X, Cursor.Position.Y - _dragOffset.Y);
                return;
            }
            bool ch = CloseBtnRect().Contains(e.Location);
            if (ch != _closeHover) { _closeHover = ch; Cursor = ch ? Cursors.Hand : Cursors.Default; Invalidate(CloseBtnRect()); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_closeHover) { _closeHover = false; Invalidate(CloseBtnRect()); }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                if (CloseBtnRect().Contains(e.Location))
                {
                    if (CloseRequested != null) CloseRequested();
                    return;
                }
                if (e.Y <= HeaderHeightPx)
                {
                    _dragging = true;
                    _dragOffset = new Point(Cursor.Position.X - Left, Cursor.Position.Y - Top);
                }
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e) { _dragging = false; base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Palette.CanvasBg);

            int pad = (int)Math.Round(16 * Dpi);
            // Subtle elevated header strip + icon badge + bold title + Win11 circular close button
            int iconBox = (int)Math.Round(24 * Dpi);
            Rectangle iconBg = new Rectangle(pad, (HeaderHeightPx - iconBox) / 2, iconBox, iconBox);
            using (GraphicsPath ip = FenceChromeForm.CreateRoundRectPath(iconBg, (int)Math.Round(6 * Dpi)))
            using (Brush ib = new SolidBrush(Palette.AccentSoftBg))
                g.FillPath(ib, ip);

            var mockTheme = new FenceTheme { TextColor = Palette.ReadableAccent(), AccentColor = Palette.Accent };
            int innerPad = Math.Max(4, (int)Math.Round(5 * Dpi));
            DesktopWidgetRenderer.DrawCardHeaderIcon(g, CardKindIcon,
                new Rectangle(iconBg.X + innerPad, iconBg.Y + innerPad, iconBg.Width - innerPad * 2, iconBg.Height - innerPad * 2),
                mockTheme, Dpi);

            Rectangle closeR = CloseBtnRect();
            using (Font fTitle = new Font("Microsoft YaHei UI", 13.5f * Dpi, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Brush tb = new SolidBrush(Palette.TextPrimary))
            using (StringFormat sfL = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                g.DrawString(DialogTitle, fTitle, tb, new RectangleF(iconBg.Right + (int)(9 * Dpi), 0, closeR.Left - iconBg.Right - (int)(14 * Dpi), HeaderHeightPx), sfL);

            if (_closeHover)
            {
                using (GraphicsPath cp = FenceChromeForm.CreateRoundRectPath(closeR, (int)Math.Round(6 * Dpi)))
                using (Brush cb = new SolidBrush(Palette.HoverBg))
                    g.FillPath(cb, cp);
            }
            using (Font fX = new Font("Segoe UI", 13f * Dpi, FontStyle.Regular, GraphicsUnit.Pixel))
            using (Brush xb = new SolidBrush(_closeHover ? Palette.TextPrimary : Palette.TextMuted))
            using (StringFormat sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString("✕", fX, xb, closeR, sfC);

            // Clean hairline dividers framing the body & footer
            using (Pen hp = new Pen(Palette.Hairline, 1f))
            {
                g.DrawLine(hp, pad, HeaderHeightPx - 1, Width - pad, HeaderHeightPx - 1);
                g.DrawLine(hp, 0, Height - FooterHeightPx, Width, Height - FooterHeightPx);
            }
            // Subtle footer surface tint (classic Win11 ContentDialog footer shelf)
            using (Brush fb = new SolidBrush(Palette.IsLight ? Color.FromArgb(248, 250, 253) : Color.FromArgb(27, 30, 38)))
                g.FillRectangle(fb, 0, Height - FooterHeightPx + 1, Width, FooterHeightPx - 1);
        }
    }

    internal static class FluentWidgetDialogs
    {
        private static Panel CreateGroupedCard(FluentDialogPalette pal, float dpi, Rectangle bounds)
        {
            var card = new Panel { Bounds = bounds, BackColor = Color.Transparent };
            card.Paint += (s, ev) =>
            {
                ev.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(0, 0, Math.Max(2, card.Width - 1), Math.Max(2, card.Height - 1));
                using (GraphicsPath p = FenceChromeForm.CreateRoundRectPath(r, Math.Max(6, (int)Math.Round(8 * dpi))))
                using (Brush bg = new SolidBrush(pal.CardBg))
                using (Pen bp = new Pen(pal.Border, 1f))
                {
                    ev.Graphics.FillPath(bg, p);
                    ev.Graphics.DrawPath(bp, p);
                }
            };
            return card;
        }

        public static FluentWidgetDialogForm BuildTodoDialog(
            Rectangle bounds,
            FenceTheme theme,
            float dpi,
            TodoItemData existing,
            DateTime? presetDueDate,
            Action<string, int, string, string, string, string, string> onSave,
            Action onDelete,
            Action onCancel,
            bool? forceLight = null)
        {
            var pal = FluentDialogPalette.Resolve(theme.AccentColor, forceLight);
            var dlg = new FluentWidgetDialogForm(existing != null ? "编辑待办" : "新建待办", CardKinds.Todo, pal, dpi, bounds);

            int w = dlg.Width;
            int h = dlg.Height;
            int pad = (int)Math.Round(16 * dpi);
            int y = dlg.HeaderHeightPx + (int)Math.Round(12 * dpi);

            Font fLbl = new Font("Microsoft YaHei UI", 11f * dpi, FontStyle.Bold, GraphicsUnit.Pixel);
            Font fBody = new Font("Microsoft YaHei UI", 12.2f * dpi, FontStyle.Regular, GraphicsUnit.Pixel);
            Font fSmall = new Font("Microsoft YaHei UI", 11f * dpi, FontStyle.Regular, GraphicsUnit.Pixel);
            Font fBtnB = new Font("Microsoft YaHei UI", 11.5f * dpi, FontStyle.Bold, GraphicsUnit.Pixel);
            dlg.Disposed += (s, e) => { fLbl.Dispose(); fBody.Dispose(); fSmall.Dispose(); fBtnB.Dispose(); };

            // 1. Title input card
            var titleInput = new FluentInputCard(pal, dpi, fBody, existing != null ? existing.Text : "", "输入待办事项内容…", false)
            {
                Bounds = new Rectangle(pad, y, w - pad * 2, (int)Math.Round(36 * dpi))
            };
            dlg.Controls.Add(titleInput);
            y = titleInput.Bottom + (int)Math.Round(10 * dpi);

            // 2. Priority segmented control
            var lblPrio = new Label
            {
                Text = "优先级",
                Font = fLbl,
                ForeColor = pal.TextMuted,
                BackColor = Color.Transparent,
                AutoSize = true,
                Location = new Point(pad, y)
            };
            dlg.Controls.Add(lblPrio);
            y += (int)Math.Round(18 * dpi);

            var prioPicker = new FluentPriorityPicker(pal, dpi, fSmall, existing != null ? existing.Priority : 0)
            {
                Bounds = new Rectangle(pad, y, w - pad * 2, (int)Math.Round(32 * dpi))
            };
            dlg.Controls.Add(prioPicker);
            y = prioPicker.Bottom + (int)Math.Round(10 * dpi);

            // 3. Schedule Mode 3-way segmented selector: 不设日期 / 仅当日 / 截止前完成
            int initMode = 0; // 0=undated, 1=single_day, 2=deadline
            if (existing != null)
            {
                if (existing.IsSingleDaySchedule) initMode = 1;
                else if (existing.IsDeadlineSchedule) initMode = 2;
            }
            else if (presetDueDate.HasValue)
            {
                initMode = 1; // Creating from a specific Calendar day defaults to "仅当日" (1-click switch to 截止前!)
            }

            var lblSched = new Label
            {
                Text = "日程类型",
                Font = fLbl,
                ForeColor = pal.TextMuted,
                BackColor = Color.Transparent,
                AutoSize = true,
                Location = new Point(pad, y)
            };
            dlg.Controls.Add(lblSched);
            y += (int)Math.Round(18 * dpi);

            var modePicker = new FluentPriorityPicker(
                pal, dpi, fSmall, initMode,
                new[] { "不设日期", "仅当日", "截止前完成" },
                new[] { pal.TextMuted, pal.ReadableAccent(), Color.FromArgb(234, 154, 28) })
            {
                Bounds = new Rectangle(pad, y, w - pad * 2, (int)Math.Round(32 * dpi))
            };
            dlg.Controls.Add(modePicker);
            y = modePicker.Bottom + (int)Math.Round(8 * dpi);

            // 4. Optional Schedule Fluent Grouped Card adapting cleanly to the selected mode
            int rowH = (int)Math.Round(40 * dpi);
            var schedCard = CreateGroupedCard(pal, dpi, new Rectangle(pad, y, w - pad * 2, rowH * 2 + 1));
            schedCard.Paint += (s, ev) =>
            {
                using (Pen hp = new Pen(pal.Hairline, 1f))
                    ev.Graphics.DrawLine(hp, (int)(12 * dpi), rowH, schedCard.Width - (int)(12 * dpi), rowH);
            };

            DateTime defaultDate = presetDueDate.HasValue ? presetDueDate.Value.Date : DateTime.Today;
            DateTime initStartDate = defaultDate;
            bool hasInitStart = existing != null && existing.TryGetStartDate(out initStartDate);
            if (!hasInitStart) initStartDate = defaultDate;
            int startHr = 9, startMin = 0;
            bool hasInitStartTime = existing != null && !string.IsNullOrEmpty(existing.StartTime);
            if (hasInitStartTime)
            {
                TimeSpan stTs;
                if (TimeSpan.TryParse(existing.StartTime, out stTs)) { startHr = stTs.Hours; startMin = stTs.Minutes; }
            }

            DateTime initDueDate = defaultDate;
            bool hasInitDue = presetDueDate.HasValue;
            DateTime parsedDue;
            if (existing != null && existing.TryGetDueDate(out parsedDue)) { initDueDate = parsedDue; hasInitDue = true; }
            else if (hasInitStart) { initDueDate = initStartDate; }
            int dueHr = 18, dueMin = 0;
            bool hasInitDueTime = existing != null && !string.IsNullOrEmpty(existing.DueTime);
            if (hasInitDueTime)
            {
                TimeSpan dtTs;
                if (TimeSpan.TryParse(existing.DueTime, out dtTs)) { dueHr = dtTs.Hours; dueMin = dtTs.Minutes; }
            }

            int rPad = (int)Math.Round(12 * dpi);
            int lblW = (int)Math.Round(34 * dpi);
            int tglW = (int)Math.Round(40 * dpi);
            int ctrlH = (int)Math.Round(28 * dpi);
            int dateW = (int)Math.Round(144 * dpi);
            int timeX = rPad + lblW + tglW + (int)(12 * dpi) + dateW + (int)(8 * dpi);
            int timeW = Math.Max((int)Math.Round(86 * dpi), schedCard.Width - timeX - rPad);

            // Row 1 (Single-day: required 日期 + opt start time | Deadline: optional 开始日期 + opt start time)
            bool initRow1Checked = (initMode == 1) || (initMode == 2 && hasInitStart);
            var lblS = new Label { Text = initMode == 1 ? "日期" : "开始", Font = fLbl, ForeColor = pal.TextPrimary, BackColor = Color.Transparent, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, Bounds = new Rectangle(rPad, 0, lblW, rowH) };
            var tglS = new FluentToggleSwitch(pal, dpi, initRow1Checked) { Bounds = new Rectangle(rPad + lblW + 2, (rowH - ctrlH) / 2, tglW, ctrlH) };
            var dateS = new FluentDateChip(pal, dpi, fSmall, initStartDate) { Bounds = new Rectangle(tglS.Right + (int)(10 * dpi), (rowH - ctrlH) / 2, dateW, ctrlH) };
            var timeS = new FluentTimeChip(pal, dpi, fSmall, hasInitStartTime, startHr, startMin) { Bounds = new Rectangle(timeX, (rowH - ctrlH) / 2, timeW, ctrlH) };

            // Row 2 (Single-day: optional 结束时间 on same day | Deadline: required 截止日期 + opt due time)
            int r2Y = rowH + 1;
            bool initRow2Checked = (initMode == 2) || (initMode == 1 && hasInitDueTime);
            var lblD = new Label { Text = initMode == 1 ? "结束" : "截止", Font = fLbl, ForeColor = pal.TextPrimary, BackColor = Color.Transparent, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, Bounds = new Rectangle(rPad, r2Y, lblW, rowH) };
            var tglD = new FluentToggleSwitch(pal, dpi, initRow2Checked) { Bounds = new Rectangle(rPad + lblW + 2, r2Y + (rowH - ctrlH) / 2, tglW, ctrlH) };
            var dateD = new FluentDateChip(pal, dpi, fSmall, initDueDate) { Bounds = new Rectangle(tglD.Right + (int)(10 * dpi), r2Y + (rowH - ctrlH) / 2, dateW, ctrlH) };
            var timeD = new FluentTimeChip(pal, dpi, fSmall, hasInitDueTime, dueHr, dueMin) { Bounds = new Rectangle(timeX, r2Y + (rowH - ctrlH) / 2, timeW, ctrlH) };

            bool syncingMode = false;
            Action applyModeUi = () =>
            {
                syncingMode = true;
                try
                {
                    int m = modePicker.SelectedIndex;
                    if (m == 0)
                    {
                        lblS.Text = "开始";
                        lblD.Text = "截止";
                        lblS.ForeColor = pal.TextMuted;
                        lblD.ForeColor = pal.TextMuted;
                        tglS.Checked = false;
                        tglD.Checked = false;
                        tglS.Enabled = false;
                        tglD.Enabled = false;
                        dateS.Enabled = false;
                        timeS.Enabled = false;
                        dateD.Enabled = false;
                        timeD.Enabled = false;
                    }
                    else if (m == 1)
                    {
                        lblS.Text = "日期";
                        lblD.Text = "结束";
                        lblS.ForeColor = pal.TextPrimary;
                        lblD.ForeColor = pal.TextPrimary;
                        tglS.Checked = true;
                        tglS.Enabled = false; // single-day date is required
                        dateS.Enabled = true;
                        timeS.Enabled = true;
                        dateD.Value = dateS.Value;
                        dateD.Enabled = false; // same day as Row 1
                        tglD.Enabled = true;
                        timeD.Enabled = tglD.Checked;
                    }
                    else
                    {
                        lblS.Text = "开始";
                        lblD.Text = "截止";
                        lblS.ForeColor = pal.TextPrimary;
                        lblD.ForeColor = pal.TextPrimary;
                        tglS.Enabled = true;
                        dateS.Enabled = tglS.Checked;
                        timeS.Enabled = tglS.Checked;
                        tglD.Checked = true;
                        tglD.Enabled = false; // deadline date is required
                        dateD.Enabled = true;
                        timeD.Enabled = true;
                    }
                }
                finally { syncingMode = false; }
            };

            int prevMode = initMode;
            modePicker.SelectedChanged += (s, ev) =>
            {
                int nextMode = modePicker.SelectedIndex;
                if (prevMode == 1 && nextMode == 2)
                {
                    dateD.Value = dateS.Value;
                    tglS.Checked = false; // default: no start date in deadline mode unless user opts in
                }
                else if (prevMode == 2 && nextMode == 1)
                {
                    dateS.Value = dateD.Value;
                    tglD.Checked = timeD.HasTime;
                }
                else if (prevMode == 0 && nextMode == 2)
                {
                    tglS.Checked = false;
                }
                else if (prevMode == 0 && nextMode == 1)
                {
                    tglD.Checked = false;
                }
                prevMode = nextMode;
                applyModeUi();
            };
            tglS.CheckedChanged += (s, ev) => { if (!syncingMode && modePicker.SelectedIndex == 2) { dateS.Enabled = tglS.Checked; timeS.Enabled = tglS.Checked; } };
            tglD.CheckedChanged += (s, ev) => { if (!syncingMode && modePicker.SelectedIndex == 1) { timeD.Enabled = tglD.Checked; } };
            dateS.ValueChanged += (s, ev) => { if (!syncingMode && modePicker.SelectedIndex == 1) dateD.Value = dateS.Value; };
            applyModeUi();

            schedCard.Controls.AddRange(new Control[] { lblS, tglS, dateS, timeS, lblD, tglD, dateD, timeD });
            dlg.Controls.Add(schedCard);

            // 5. Unified Footer Buttons
            int btnW = (int)Math.Round(76 * dpi);
            int btnH = (int)Math.Round(32 * dpi);
            int btnY = h - dlg.FooterHeightPx + (dlg.FooterHeightPx - btnH) / 2;

            Action doSave = () =>
            {
                string txt = titleInput.InnerBox.Text.Trim();
                if (string.IsNullOrEmpty(txt)) { titleInput.InnerBox.Focus(); return; }
                int m = modePicker.SelectedIndex;
                string kind = null, sd = null, st = null, dd = null, dt = null;
                if (m == 1)
                {
                    kind = TodoItemData.ScheduleKindSingleDay;
                    sd = dateS.Value.ToString("yyyy-MM-dd");
                    st = timeS.FormattedTime;
                    dd = sd;
                    dt = tglD.Checked ? timeD.FormattedTime : null;
                }
                else if (m == 2)
                {
                    kind = TodoItemData.ScheduleKindDeadline;
                    sd = tglS.Checked ? dateS.Value.ToString("yyyy-MM-dd") : null;
                    st = tglS.Checked ? timeS.FormattedTime : null;
                    dd = dateD.Value.ToString("yyyy-MM-dd");
                    dt = timeD.FormattedTime;
                }
                if (onSave != null) onSave(txt, prioPicker.SelectedIndex, kind, sd, st, dd, dt);
            };

            var okBtn = new FluentRoundButton(existing != null ? "保存" : "添加", pal, FluentButtonKind.Primary, dpi, fBtnB)
            {
                Bounds = new Rectangle(w - pad - btnW, btnY, btnW, btnH)
            };
            var cancelBtn = new FluentRoundButton("取消", pal, FluentButtonKind.Secondary, dpi, fSmall)
            {
                Bounds = new Rectangle(okBtn.Left - (int)(8 * dpi) - btnW, btnY, btnW, btnH)
            };
            okBtn.Click += (s, e) => doSave();
            cancelBtn.Click += (s, e) => { if (onCancel != null) onCancel(); };
            dlg.CloseRequested += () => { if (onCancel != null) onCancel(); };

            if (existing != null && onDelete != null)
            {
                var delBtn = new FluentRoundButton("删除", pal, FluentButtonKind.Danger, dpi, fSmall)
                {
                    Bounds = new Rectangle(pad, btnY, (int)Math.Round(66 * dpi), btnH)
                };
                delBtn.Click += (s, e) => onDelete();
                dlg.Controls.Add(delBtn);
            }

            dlg.Controls.Add(cancelBtn);
            dlg.Controls.Add(okBtn);

            titleInput.InnerBox.KeyDown += (s, ev) =>
            {
                if (ev.KeyCode == Keys.Enter) { ev.SuppressKeyPress = true; doSave(); }
                else if (ev.KeyCode == Keys.Escape) { ev.SuppressKeyPress = true; if (onCancel != null) onCancel(); }
            };
            dlg.KeyDown += (s, ev) =>
            {
                if (ev.KeyCode == Keys.Escape) { ev.SuppressKeyPress = true; if (onCancel != null) onCancel(); }
            };
            dlg.Shown += (s, e) => { titleInput.InnerBox.Focus(); if (existing != null) titleInput.InnerBox.SelectAll(); };
            return dlg;
        }

        public static FluentWidgetDialogForm BuildCountdownDialog(
            Rectangle bounds,
            FenceTheme theme,
            float dpi,
            CountdownItemData existing,
            Action<string, string> onSave,
            Action onDelete,
            Action onCancel,
            bool? forceLight = null)
        {
            var pal = FluentDialogPalette.Resolve(theme.AccentColor, forceLight);
            var dlg = new FluentWidgetDialogForm(existing != null ? "编辑倒数日" : "新建倒数日", CardKinds.Countdown, pal, dpi, bounds);

            int w = dlg.Width;
            int h = dlg.Height;
            int pad = (int)Math.Round(16 * dpi);
            int y = dlg.HeaderHeightPx + (int)Math.Round(12 * dpi);

            Font fLbl = new Font("Microsoft YaHei UI", 11f * dpi, FontStyle.Bold, GraphicsUnit.Pixel);
            Font fBody = new Font("Microsoft YaHei UI", 12.2f * dpi, FontStyle.Regular, GraphicsUnit.Pixel);
            Font fSmall = new Font("Microsoft YaHei UI", 11f * dpi, FontStyle.Regular, GraphicsUnit.Pixel);
            Font fBtnB = new Font("Microsoft YaHei UI", 11.5f * dpi, FontStyle.Bold, GraphicsUnit.Pixel);
            dlg.Disposed += (s, e) => { fLbl.Dispose(); fBody.Dispose(); fSmall.Dispose(); fBtnB.Dispose(); };

            var titleInput = new FluentInputCard(pal, dpi, fBody, existing != null ? existing.Title : "", "输入重要日期或纪念日名称…", false)
            {
                Bounds = new Rectangle(pad, y, w - pad * 2, (int)Math.Round(36 * dpi))
            };
            dlg.Controls.Add(titleInput);
            y = titleInput.Bottom + (int)Math.Round(12 * dpi);

            DateTime initDate = DateTime.Today.AddDays(7);
            if (existing != null) DateTime.TryParse(existing.TargetDate, out initDate);
            if (initDate < new DateTime(1900, 1, 1)) initDate = DateTime.Today;

            int rowH = (int)Math.Round(46 * dpi);
            var dateCard = CreateGroupedCard(pal, dpi, new Rectangle(pad, y, w - pad * 2, rowH));
            int rPad = (int)Math.Round(12 * dpi);
            int ctrlH = (int)Math.Round(28 * dpi);
            var lblDate = new Label
            {
                Text = "目标日期",
                Font = fLbl,
                ForeColor = pal.TextPrimary,
                BackColor = Color.Transparent,
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleLeft,
                Bounds = new Rectangle(rPad, 0, (int)Math.Round(62 * dpi), rowH)
            };
            var dateChip = new FluentDateChip(pal, dpi, fSmall, initDate)
            {
                Bounds = new Rectangle(lblDate.Right + (int)(4 * dpi), (rowH - ctrlH) / 2, (int)Math.Round(146 * dpi), ctrlH)
            };
            var previewLbl = new Label
            {
                Font = fBtnB,
                ForeColor = pal.ReadableAccent(),
                BackColor = Color.Transparent,
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleRight,
                Bounds = new Rectangle(dateChip.Right + 6, 0, Math.Max(40, dateCard.Width - dateChip.Right - rPad - 6), rowH)
            };
            Action syncPreview = () =>
            {
                int days = (dateChip.Value.Date - DateTime.Today).Days;
                previewLbl.Text = days == 0 ? "就是今天" : (days > 0 ? ("还有 " + days + " 天") : ("已过 " + (-days) + " 天"));
            };
            syncPreview();
            dateChip.ValueChanged += (s, ev) => syncPreview();

            dateCard.Controls.AddRange(new Control[] { lblDate, dateChip, previewLbl });
            dlg.Controls.Add(dateCard);

            int btnW = (int)Math.Round(76 * dpi);
            int btnH = (int)Math.Round(32 * dpi);
            int btnY = h - dlg.FooterHeightPx + (dlg.FooterHeightPx - btnH) / 2;

            Action doSave = () =>
            {
                string title = titleInput.InnerBox.Text.Trim();
                if (string.IsNullOrEmpty(title)) { titleInput.InnerBox.Focus(); return; }
                if (onSave != null) onSave(title, dateChip.Value.ToString("yyyy-MM-dd"));
            };

            var okBtn = new FluentRoundButton(existing != null ? "保存" : "添加", pal, FluentButtonKind.Primary, dpi, fBtnB)
            {
                Bounds = new Rectangle(w - pad - btnW, btnY, btnW, btnH)
            };
            var cancelBtn = new FluentRoundButton("取消", pal, FluentButtonKind.Secondary, dpi, fSmall)
            {
                Bounds = new Rectangle(okBtn.Left - (int)(8 * dpi) - btnW, btnY, btnW, btnH)
            };
            okBtn.Click += (s, e) => doSave();
            cancelBtn.Click += (s, e) => { if (onCancel != null) onCancel(); };
            dlg.CloseRequested += () => { if (onCancel != null) onCancel(); };

            if (existing != null && onDelete != null)
            {
                var delBtn = new FluentRoundButton("删除", pal, FluentButtonKind.Danger, dpi, fSmall)
                {
                    Bounds = new Rectangle(pad, btnY, (int)Math.Round(66 * dpi), btnH)
                };
                delBtn.Click += (s, e) => onDelete();
                dlg.Controls.Add(delBtn);
            }

            dlg.Controls.Add(cancelBtn);
            dlg.Controls.Add(okBtn);

            titleInput.InnerBox.KeyDown += (s, ev) =>
            {
                if (ev.KeyCode == Keys.Enter) { ev.SuppressKeyPress = true; doSave(); }
                else if (ev.KeyCode == Keys.Escape) { ev.SuppressKeyPress = true; if (onCancel != null) onCancel(); }
            };
            dlg.KeyDown += (s, ev) =>
            {
                if (ev.KeyCode == Keys.Escape) { ev.SuppressKeyPress = true; if (onCancel != null) onCancel(); }
            };
            dlg.Shown += (s, e) => { titleInput.InnerBox.Focus(); if (existing != null) titleInput.InnerBox.SelectAll(); };
            return dlg;
        }

        public static FluentWidgetDialogForm BuildCalendarNoteDialog(
            Rectangle bounds,
            FenceTheme theme,
            float dpi,
            string dateHeader,
            string existingNote,
            Action<string> onSave,
            Action onClear,
            Action onCancel,
            bool? forceLight = null)
        {
            var pal = FluentDialogPalette.Resolve(theme.AccentColor, forceLight);
            var dlg = new FluentWidgetDialogForm(dateHeader, CardKinds.Calendar, pal, dpi, bounds);

            int w = dlg.Width;
            int h = dlg.Height;
            int pad = (int)Math.Round(16 * dpi);
            int y = dlg.HeaderHeightPx + (int)Math.Round(12 * dpi);

            Font fBody = new Font("Microsoft YaHei UI", 12.2f * dpi, FontStyle.Regular, GraphicsUnit.Pixel);
            Font fSmall = new Font("Microsoft YaHei UI", 11f * dpi, FontStyle.Regular, GraphicsUnit.Pixel);
            Font fBtnB = new Font("Microsoft YaHei UI", 11.5f * dpi, FontStyle.Bold, GraphicsUnit.Pixel);
            dlg.Disposed += (s, e) => { fBody.Dispose(); fSmall.Dispose(); fBtnB.Dispose(); };

            int inputH = Math.Max((int)Math.Round(68 * dpi), h - dlg.HeaderHeightPx - dlg.FooterHeightPx - (int)Math.Round(24 * dpi));
            var noteInput = new FluentInputCard(pal, dpi, fBody, existingNote ?? "", "记录当日日程备忘、会议或提醒…", true)
            {
                Bounds = new Rectangle(pad, y, w - pad * 2, inputH)
            };
            dlg.Controls.Add(noteInput);

            int btnW = (int)Math.Round(76 * dpi);
            int btnH = (int)Math.Round(32 * dpi);
            int btnY = h - dlg.FooterHeightPx + (dlg.FooterHeightPx - btnH) / 2;

            Action doSave = () =>
            {
                string val = noteInput.InnerBox.Text.Replace("\r\n", " ").Replace("\n", " ").Trim();
                if (onSave != null) onSave(val);
            };

            var okBtn = new FluentRoundButton("保存", pal, FluentButtonKind.Primary, dpi, fBtnB)
            {
                Bounds = new Rectangle(w - pad - btnW, btnY, btnW, btnH)
            };
            var cancelBtn = new FluentRoundButton("取消", pal, FluentButtonKind.Secondary, dpi, fSmall)
            {
                Bounds = new Rectangle(okBtn.Left - (int)(8 * dpi) - btnW, btnY, btnW, btnH)
            };
            okBtn.Click += (s, e) => doSave();
            cancelBtn.Click += (s, e) => { if (onCancel != null) onCancel(); };
            dlg.CloseRequested += () => { if (onCancel != null) onCancel(); };

            if (!string.IsNullOrWhiteSpace(existingNote) && onClear != null)
            {
                var clrBtn = new FluentRoundButton("清除", pal, FluentButtonKind.Danger, dpi, fSmall)
                {
                    Bounds = new Rectangle(pad, btnY, (int)Math.Round(66 * dpi), btnH)
                };
                clrBtn.Click += (s, e) => onClear();
                dlg.Controls.Add(clrBtn);
            }

            dlg.Controls.Add(cancelBtn);
            dlg.Controls.Add(okBtn);

            noteInput.InnerBox.KeyDown += (s, ev) =>
            {
                if (ev.KeyCode == Keys.Enter) { ev.SuppressKeyPress = true; doSave(); }
                else if (ev.KeyCode == Keys.Escape) { ev.SuppressKeyPress = true; if (onCancel != null) onCancel(); }
            };
            dlg.KeyDown += (s, ev) =>
            {
                if (ev.KeyCode == Keys.Escape) { ev.SuppressKeyPress = true; if (onCancel != null) onCancel(); }
            };
            dlg.Shown += (s, e) => { noteInput.InnerBox.Focus(); noteInput.InnerBox.SelectionStart = noteInput.InnerBox.TextLength; };
            return dlg;
        }

        /// <summary>
        /// Builds a native Win11 Fluent 2 ContentDialog for destructive or high-impact confirmations
        /// (such as removing a card-bound Sticky Note), complete with elevated surface hierarchy,
        /// optional content excerpt preview card, hairline two-tone footer shelf, and semantic danger CTA.
        /// </summary>
        public static FluentWidgetDialogForm BuildConfirmDialog(
            Rectangle bounds,
            Color accentColor,
            float dpi,
            string title,
            string message,
            string confirmText,
            string cancelText,
            bool destructive,
            string cardKindIcon = CardKinds.Note,
            string previewExcerpt = null,
            Action onConfirm = null,
            Action onCancel = null,
            bool? forceLight = null)
        {
            float d = Math.Max(1f, dpi);
            var pal = FluentDialogPalette.Resolve(accentColor, forceLight);
            bool hasPreview = !string.IsNullOrWhiteSpace(previewExcerpt);

            int w = Math.Max((int)Math.Round(376 * d), bounds.Width);
            int pad = (int)Math.Round(18 * d);
            int headerH = (int)Math.Round(46 * d);
            int footerH = (int)Math.Round(56 * d);
            int msgH = (int)Math.Round(44 * d);
            int prevH = hasPreview ? (int)Math.Round(56 * d) : 0;
            int gapPrev = hasPreview ? (int)Math.Round(10 * d) : 0;
            int bodyPadTop = (int)Math.Round(14 * d);
            int bodyPadBot = (int)Math.Round(16 * d);
            int totalH = headerH + bodyPadTop + msgH + gapPrev + prevH + bodyPadBot + footerH;
            Rectangle finalBounds = new Rectangle(bounds.X, bounds.Y, w, Math.Max(totalH, bounds.Height));

            var dlg = new FluentWidgetDialogForm(title ?? "确认操作", cardKindIcon ?? CardKinds.Note, pal, d, finalBounds);

            Font fMsg = new Font("Microsoft YaHei UI", 12.2f * d, FontStyle.Regular, GraphicsUnit.Pixel);
            Font fPrev = new Font("Microsoft YaHei UI", 11.4f * d, FontStyle.Regular, GraphicsUnit.Pixel);
            Font fBtn = new Font("Microsoft YaHei UI", 11.5f * d, FontStyle.Regular, GraphicsUnit.Pixel);
            Font fBtnB = new Font("Microsoft YaHei UI", 11.5f * d, FontStyle.Bold, GraphicsUnit.Pixel);
            dlg.Disposed += (s, e) => { fMsg.Dispose(); fPrev.Dispose(); fBtn.Dispose(); fBtnB.Dispose(); };

            int y = dlg.HeaderHeightPx + bodyPadTop;
            int badgeSz = (int)Math.Round(34 * d);
            var msgPanel = new Panel
            {
                Bounds = new Rectangle(pad, y, w - pad * 2, msgH),
                BackColor = Color.Transparent
            };
            msgPanel.Paint += (s, ev) =>
            {
                Graphics g = ev.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                Rectangle badgeR = new Rectangle(0, Math.Max(0, (msgPanel.Height - badgeSz) / 2), badgeSz, badgeSz);
                Color badgeBg = destructive ? pal.DangerBg : pal.AccentSoftBg;
                Color badgeFg = destructive ? pal.DangerFg : pal.ReadableAccent();
                using (Brush bb = new SolidBrush(badgeBg))
                    g.FillEllipse(bb, badgeR);
                using (Pen bp = new Pen(Color.FromArgb(pal.IsLight ? 52 : 76, badgeFg), 1f))
                    g.DrawEllipse(bp, badgeR);

                using (Font fGlyph = new Font("Segoe Fluent Icons", 14.5f * d, FontStyle.Regular, GraphicsUnit.Pixel))
                using (Brush gb = new SolidBrush(badgeFg))
                using (StringFormat sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(destructive ? "\uE7BA" : "\uE946", fGlyph, gb, badgeR, sfC);

                Rectangle textR = new Rectangle(badgeR.Right + (int)Math.Round(12 * d), 0, Math.Max(60, msgPanel.Width - badgeR.Right - (int)Math.Round(12 * d)), msgPanel.Height);
                using (Brush tb = new SolidBrush(pal.TextPrimary))
                using (StringFormat sfL = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter })
                    g.DrawString(message ?? "", fMsg, tb, textR, sfL);
            };
            dlg.Controls.Add(msgPanel);
            y += msgH;

            if (hasPreview)
            {
                y += gapPrev;
                string cleanedPreview = previewExcerpt.Replace("\r\n", "\n").Replace("\r", "\n").Trim();
                var prevCard = CreateGroupedCard(pal, d, new Rectangle(pad, y, w - pad * 2, prevH));
                prevCard.Paint += (s, ev) =>
                {
                    Graphics g = ev.Graphics;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                    int barW = Math.Max(3, (int)Math.Round(3f * d));
                    int barPad = Math.Max(8, (int)Math.Round(9 * d));
                    Rectangle barR = new Rectangle((int)Math.Round(10 * d), barPad, barW, Math.Max(12, prevCard.Height - barPad * 2));
                    using (GraphicsPath bp = FenceChromeForm.CreateRoundRectPath(barR, barW / 2))
                    using (Brush bb = new SolidBrush(destructive ? Color.FromArgb(190, pal.DangerFg) : pal.Accent))
                        g.FillPath(bb, bp);

                    int tx = barR.Right + (int)Math.Round(10 * d);
                    Rectangle tr = new Rectangle(tx, (int)Math.Round(7 * d), Math.Max(40, prevCard.Width - tx - (int)Math.Round(12 * d)), prevCard.Height - (int)Math.Round(14 * d));
                    using (Brush tb = new SolidBrush(pal.TextMuted))
                    using (StringFormat sfP = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter })
                        g.DrawString(cleanedPreview, fPrev, tb, tr, sfP);
                };
                dlg.Controls.Add(prevCard);
            }

            int btnH = (int)Math.Round(32 * d);
            int btnY = dlg.Height - dlg.FooterHeightPx + (dlg.FooterHeightPx - btnH) / 2;
            int gapBtn = (int)Math.Round(8 * d);
            int confirmW = (int)Math.Round(92 * d);
            int cancelW = (int)Math.Round(82 * d);

            var confirmBtn = new FluentRoundButton(confirmText ?? "确定", pal, destructive ? FluentButtonKind.DangerSolid : FluentButtonKind.Primary, d, fBtnB)
            {
                Bounds = new Rectangle(w - pad - confirmW, btnY, confirmW, btnH)
            };
            var cancelBtn = new FluentRoundButton(cancelText ?? "取消", pal, FluentButtonKind.Secondary, d, fBtn)
            {
                Bounds = new Rectangle(confirmBtn.Left - gapBtn - cancelW, btnY, cancelW, btnH)
            };

            confirmBtn.Click += (s, e) =>
            {
                if (onConfirm != null) onConfirm();
                else { dlg.DialogResult = DialogResult.Yes; dlg.Close(); }
            };
            cancelBtn.Click += (s, e) =>
            {
                if (onCancel != null) onCancel();
                else { dlg.DialogResult = DialogResult.Cancel; dlg.Close(); }
            };
            dlg.CloseRequested += () =>
            {
                if (onCancel != null) onCancel();
                else { dlg.DialogResult = DialogResult.Cancel; dlg.Close(); }
            };
            dlg.KeyDown += (s, ev) =>
            {
                if (ev.KeyCode == Keys.Escape)
                {
                    ev.SuppressKeyPress = true;
                    if (onCancel != null) onCancel();
                    else { dlg.DialogResult = DialogResult.Cancel; dlg.Close(); }
                }
            };

            dlg.Controls.Add(cancelBtn);
            dlg.Controls.Add(confirmBtn);
            dlg.Shown += (s, e) => cancelBtn.Focus();
            return dlg;
        }

        public static bool ShowConfirmDialog(
            IWin32Window owner,
            Rectangle? anchorScreenRect,
            Color accentColor,
            float dpi,
            string title,
            string message,
            string confirmText,
            string cancelText,
            bool destructive,
            string cardKindIcon = CardKinds.Note,
            string previewExcerpt = null)
        {
            float d = Math.Max(1f, dpi);
            int dlgW = (int)Math.Round(396 * d);
            int dlgH = (int)Math.Round((string.IsNullOrWhiteSpace(previewExcerpt) ? 178 : 244) * d);

            Rectangle work = anchorScreenRect.HasValue
                ? Screen.FromRectangle(anchorScreenRect.Value).WorkingArea
                : Screen.FromPoint(Cursor.Position).WorkingArea;

            int x, y;
            if (anchorScreenRect.HasValue)
            {
                Rectangle ar = anchorScreenRect.Value;
                x = ar.Left + (ar.Width - dlgW) / 2;
                y = ar.Top + (ar.Height - dlgH) / 2;
            }
            else
            {
                x = work.Left + (work.Width - dlgW) / 2;
                y = work.Top + (work.Height - dlgH) / 2;
            }
            x = Math.Max(work.Left + 12, Math.Min(work.Right - dlgW - 12, x));
            y = Math.Max(work.Top + 12, Math.Min(work.Bottom - dlgH - 12, y));

            using (var dlg = BuildConfirmDialog(
                new Rectangle(x, y, dlgW, dlgH),
                accentColor,
                d,
                title,
                message,
                confirmText,
                cancelText,
                destructive,
                cardKindIcon,
                previewExcerpt))
            {
                DialogResult dr = owner != null ? dlg.ShowDialog(owner) : dlg.ShowDialog();
                return dr == DialogResult.Yes;
            }
        }
    }
}
