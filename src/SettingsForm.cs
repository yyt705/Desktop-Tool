using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DeskFences
{
    /// <summary>
    /// Native Windows 11 Fluent 2 Settings window rendered with 32-bit premultiplied ARGB over live
    /// DWM Mica (DWMSBT_MAINWINDOW), automatically following both Windows Light/Dark mode and
    /// DeskFences' active global accent color in real time. Zero child HWNDs (zero WinForms control
    /// alpha corruption over Mica, zero leaked sub-handles, crisp PerMonitorV2 vector rendering).
    /// </summary>
    internal sealed class SettingsForm : Form
    {
        private readonly FenceManager _manager;
        private float _dpi = 1f;
        private bool _isLight = true;
        private bool _micaActive;
        private Color _lastIconAccent = Color.Empty;
        private Icon _ownedWindowIcon;

        private int _selectedTab;
        private int _styleCategoryFilter; // 0=All, 1=Liquid, 2=Acrylic, 3=Tactile, 4=Graphic
        private int _scrollY;
        private int _contentTotalHeight;
        private Rectangle _contentViewport;

        // Interactive hover/press/slider/numeric-edit state
        private string _hoverId;
        private string _pressId;
        private bool _draggingSlider;
        private Rectangle _sliderTrackRect;
        private Rectangle _numBoxRect;
        private bool _editingNum;
        private bool _selectAllNum;
        private string _numEditBuf = "";
        private int _numCaret;
        private bool _caretVisible = true;
        private readonly Timer _caretTimer;

        // Inline toast confirmation feedback inside content pane (e.g. wallpaper refresh / export success)
        private string _statusToast;
        private readonly Timer _toastTimer;

        // Unified 60 FPS WinUI 3 Fluent 2 motion engine for toggles, nav indicator, segmented selectors, and slider
        private sealed class ScalarAnim
        {
            public float Current;
            public float From;
            public float Target;
            public long StartTicks;
            public double DurationMs;
            public bool Active;
            public bool Initialized;

            public float Sample(float target, double durationMs, bool snapNow, Action ensureTimer)
            {
                if (!Initialized || snapNow)
                {
                    Initialized = true;
                    Current = From = Target = target;
                    Active = false;
                    return Current;
                }
                if (Math.Abs(Target - target) > 0.001f)
                {
                    From = Current;
                    Target = target;
                    StartTicks = Stopwatch.GetTimestamp();
                    DurationMs = durationMs;
                    Active = true;
                    if (ensureTimer != null) ensureTimer();
                }
                return Current;
            }

            public bool Step(long nowTicks)
            {
                if (!Active) return false;
                double elapsedMs = (nowTicks - StartTicks) * 1000.0 / Stopwatch.Frequency;
                if (elapsedMs >= DurationMs)
                {
                    Current = Target;
                    Active = false;
                    return false;
                }
                double u = Math.Max(0.0, Math.Min(1.0, elapsedMs / DurationMs));
                double ease = 1.0 - Math.Pow(1.0 - u, 3.0);
                Current = (float)(From + (Target - From) * ease);
                return true;
            }
        }

        private readonly Timer _uiAnimTimer;
        private readonly Dictionary<string, ScalarAnim> _toggleAnims = new Dictionary<string, ScalarAnim>(StringComparer.Ordinal);
        private readonly ScalarAnim _navIndYAnim = new ScalarAnim();
        private readonly ScalarAnim _catPillXAnim = new ScalarAnim();
        private readonly ScalarAnim _catPillWAnim = new ScalarAnim();
        private readonly ScalarAnim _tpPillXAnim = new ScalarAnim();
        private readonly ScalarAnim _tpPillWAnim = new ScalarAnim();
        private readonly ScalarAnim _sliderValAnim = new ScalarAnim();
        private bool _snapLayoutAnimsNextPaint;

        // Active inline card-rename popup (Tab 2)
        private InlineTextPopupForm _renamePopup;

        // Cached fonts rebuilt cleanly on DPI changes
        private Font _fBrand;
        private Font _fBrandSub;
        private Font _fNav;
        private Font _fNavBold;
        private Font _fPageTitle;
        private Font _fSection;
        private Font _fCardTitle;
        private Font _fCardDesc;
        private Font _fBody;
        private Font _fSmall;
        private Font _fTiny;
        private Font _fGlyph10Bold;
        private Font _fGlyph14;
        private Font _fGlyph16;

        // Cached optical preview bitmap to keep Appearance live preview banner ultra-crisp & <1ms on hover repaints
        private Bitmap _previewBannerCache;
        private string _previewCacheKey;

        private sealed class HitRegion
        {
            public string Id;
            public Rectangle Rect;
            public bool HandCursor;
            public Action OnClick;
        }
        private readonly List<HitRegion> _hits = new List<HitRegion>(64);

        internal int SelectedTab { get { return _selectedTab; } }
        internal bool IsLightMode { get { return _isLight; } }
        internal bool MicaActive { get { return _micaActive; } }
        internal Color ActiveAccentColor { get { return GetAccent(); } }
        internal int RegisteredHitCount { get { return _hits.Count; } }
        internal bool HasActiveUiAnimation
        {
            get
            {
                if (_navIndYAnim.Active || _catPillXAnim.Active || _catPillWAnim.Active ||
                    _tpPillXAnim.Active || _tpPillWAnim.Active || _sliderValAnim.Active)
                    return true;
                foreach (var kv in _toggleAnims)
                    if (kv.Value.Active) return true;
                return false;
            }
        }

        private void EnsureUiAnimRunning()
        {
            if (!IsDisposed && _uiAnimTimer != null && !_uiAnimTimer.Enabled)
                _uiAnimTimer.Start();
        }

        private void StepUiAnimations()
        {
            long now = Stopwatch.GetTimestamp();
            bool any = false;
            any |= _navIndYAnim.Step(now);
            any |= _catPillXAnim.Step(now);
            any |= _catPillWAnim.Step(now);
            any |= _tpPillXAnim.Step(now);
            any |= _tpPillWAnim.Step(now);
            any |= _sliderValAnim.Step(now);
            foreach (var kv in _toggleAnims)
                any |= kv.Value.Step(now);
            if (!any && _uiAnimTimer != null && _uiAnimTimer.Enabled)
                _uiAnimTimer.Stop();
            if (!IsDisposed && IsHandleCreated)
                Invalidate();
        }

        public SettingsForm(FenceManager manager, int initialTab = 0)
        {
            _manager = manager;
            _selectedTab = Math.Max(0, Math.Min(4, initialTab));
            _dpi = NativeMethods.GetWindowDpiScale(IntPtr.Zero);
            _isLight = NativeMethods.IsSystemLightTheme();

            Text = "DeskFences 设置";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = true;
            MaximizeBox = false;
            ShowInTaskbar = true;
            AutoScaleMode = AutoScaleMode.None;
            KeyPreview = true;

            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.ResizeRedraw |
                ControlStyles.OptimizedDoubleBuffer,
                true);

            RebuildFonts();
            Size desiredSz = new Size(S(920), S(668));
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Size = new Size(Math.Min(desiredSz.Width, wa.Width - S(40)), Math.Min(desiredSz.Height, wa.Height - S(40)));
            MinimumSize = new Size(Math.Min(S(780), Size.Width), Math.Min(S(520), Size.Height));
            BackColor = _isLight ? Color.FromArgb(243, 245, 249) : Color.FromArgb(32, 34, 40);
            SyncWindowIcon();

            _caretTimer = new Timer { Interval = 530 };
            _caretTimer.Tick += (s, e) =>
            {
                if (!_editingNum) { _caretTimer.Stop(); return; }
                _caretVisible = !_caretVisible;
                Invalidate();
            };

            _toastTimer = new Timer { Interval = 2600 };
            _toastTimer.Tick += (s, e) =>
            {
                _toastTimer.Stop();
                _statusToast = null;
                Invalidate();
            };

            _uiAnimTimer = new Timer { Interval = 15 };
            _uiAnimTimer.Tick += (s, e) => StepUiAnimations();
        }

        private int S(float dip)
        {
            return Math.Max(1, (int)Math.Round(dip * _dpi));
        }

        private float Sf(float dip)
        {
            return Math.Max(1f, dip * _dpi);
        }

        private Color GetAccent()
        {
            return _manager != null ? _manager.GetGlobalAccentColor() : NativeMethods.GetSystemAccentColor();
        }

        private static Color GetReadableOnAccent(Color accent)
        {
            return LiquidGlassOpticalEngine.RelativeLuminance(accent) > 0.44
                ? Color.FromArgb(20, 24, 30)
                : Color.White;
        }

        private static Color BlendColor(Color a, Color b, float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            return Color.FromArgb(
                (int)Math.Round(a.A + (b.A - a.A) * t),
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));
        }

        private void SyncWindowIcon()
        {
            Color acc = GetAccent();
            if (_ownedWindowIcon != null && _lastIconAccent.ToArgb() == acc.ToArgb())
                return;
            try
            {
                Icon next = CreateSettingsWindowIcon(acc);
                Icon = next;
                if (_ownedWindowIcon != null) _ownedWindowIcon.Dispose();
                _ownedWindowIcon = next;
                _lastIconAccent = acc;
            }
            catch { }
        }

        private static Icon CreateSettingsWindowIcon(Color accent)
        {
            using (var bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                Color top = BlendColor(accent, Color.White, 0.18f);
                Color bot = BlendColor(accent, Color.Black, 0.12f);
                using (GraphicsPath bg = AppleCornerGeometry.CreateContinuousRoundRectPath(new Rectangle(2, 2, 28, 28), 7))
                using (LinearGradientBrush br = new LinearGradientBrush(new Rectangle(2, 2, 28, 28), top, bot, 135f))
                    g.FillPath(br, bg);
                Color fg = GetReadableOnAccent(accent);
                using (Brush b1 = new SolidBrush(Color.FromArgb(242, fg)))
                using (Brush b2 = new SolidBrush(Color.FromArgb(165, fg)))
                {
                    using (GraphicsPath p1 = AppleCornerGeometry.CreateContinuousRoundRectPath(new Rectangle(8, 8, 7, 7), 2)) g.FillPath(b1, p1);
                    using (GraphicsPath p2 = AppleCornerGeometry.CreateContinuousRoundRectPath(new Rectangle(17, 8, 7, 7), 2)) g.FillPath(b2, p2);
                    using (GraphicsPath p3 = AppleCornerGeometry.CreateContinuousRoundRectPath(new Rectangle(8, 17, 7, 7), 2)) g.FillPath(b2, p3);
                    using (GraphicsPath p4 = AppleCornerGeometry.CreateContinuousRoundRectPath(new Rectangle(17, 17, 7, 7), 2)) g.FillPath(b1, p4);
                }
                IntPtr hIcon = bmp.GetHicon();
                Icon copy = (Icon)Icon.FromHandle(hIcon).Clone();
                NativeMethods.DestroyIcon(hIcon);
                return copy;
            }
        }

        private void RebuildFonts()
        {
            DisposeFonts();
            _fBrand = new Font("Microsoft YaHei UI", Sf(14f), FontStyle.Bold, GraphicsUnit.Pixel);
            _fBrandSub = new Font("Microsoft YaHei UI", Sf(11f), FontStyle.Regular, GraphicsUnit.Pixel);
            _fNav = new Font("Microsoft YaHei UI", Sf(13.5f), FontStyle.Regular, GraphicsUnit.Pixel);
            _fNavBold = new Font("Microsoft YaHei UI", Sf(13.5f), FontStyle.Bold, GraphicsUnit.Pixel);
            _fPageTitle = new Font("Microsoft YaHei UI", Sf(22f), FontStyle.Bold, GraphicsUnit.Pixel);
            _fSection = new Font("Microsoft YaHei UI", Sf(12.5f), FontStyle.Bold, GraphicsUnit.Pixel);
            _fCardTitle = new Font("Microsoft YaHei UI", Sf(13.5f), FontStyle.Regular, GraphicsUnit.Pixel);
            _fCardDesc = new Font("Microsoft YaHei UI", Sf(11.8f), FontStyle.Regular, GraphicsUnit.Pixel);
            _fBody = new Font("Microsoft YaHei UI", Sf(12.5f), FontStyle.Regular, GraphicsUnit.Pixel);
            _fSmall = new Font("Microsoft YaHei UI", Sf(11.5f), FontStyle.Regular, GraphicsUnit.Pixel);
            _fTiny = new Font("Microsoft YaHei UI", Sf(10.2f), FontStyle.Regular, GraphicsUnit.Pixel);
            _fGlyph10Bold = new Font("Segoe Fluent Icons", Sf(9.5f), FontStyle.Bold, GraphicsUnit.Pixel);
            _fGlyph14 = new Font("Segoe Fluent Icons", Sf(14f), FontStyle.Regular, GraphicsUnit.Pixel);
            _fGlyph16 = new Font("Segoe Fluent Icons", Sf(16f), FontStyle.Regular, GraphicsUnit.Pixel);
        }

        private void DisposeFonts()
        {
            Action<Font> d = f => { if (f != null) f.Dispose(); };
            d(_fBrand); d(_fBrandSub); d(_fNav); d(_fNavBold);
            d(_fPageTitle); d(_fSection); d(_fCardTitle); d(_fCardDesc);
            d(_fBody); d(_fSmall); d(_fTiny); d(_fGlyph10Bold); d(_fGlyph14); d(_fGlyph16);
            _fBrand = _fBrandSub = _fNav = _fNavBold = _fPageTitle = _fSection =
            _fCardTitle = _fCardDesc = _fBody = _fSmall = _fTiny = _fGlyph10Bold = _fGlyph14 = _fGlyph16 = null;
        }

        private void InvalidatePreviewCache()
        {
            if (_previewBannerCache != null)
            {
                _previewBannerCache.Dispose();
                _previewBannerCache = null;
            }
            _previewCacheKey = null;
        }

        internal void SelectTab(int tabIndex)
        {
            int next = Math.Max(0, Math.Min(4, tabIndex));
            if (_selectedTab != next)
            {
                CommitNumEdit(true);
                CloseInlineRename();
                _selectedTab = next;
                _scrollY = 0;
                _hoverId = null;
                Invalidate();
            }
        }

        internal void RefreshFromManager()
        {
            if (IsDisposed) return;
            bool sysLight = NativeMethods.IsSystemLightTheme();
            if (sysLight != _isLight)
            {
                _isLight = sysLight;
                BackColor = _isLight ? Color.FromArgb(243, 245, 249) : Color.FromArgb(32, 34, 40);
                if (IsHandleCreated)
                    _micaActive = NativeMethods.ApplyWin11MicaBackdrop(Handle, _isLight);
            }
            SyncWindowIcon();
            InvalidatePreviewCache();
            Invalidate();
        }

        private void ShowStatusToast(string msg)
        {
            _statusToast = msg;
            _toastTimer.Stop();
            _toastTimer.Start();
            Invalidate();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            float actualDpi = NativeMethods.GetWindowDpiScale(Handle);
            if (Math.Abs(actualDpi - _dpi) > 0.02f)
            {
                _dpi = actualDpi;
                RebuildFonts();
                Size desiredSz = new Size(S(920), S(668));
                Rectangle wa = Screen.FromHandle(Handle).WorkingArea;
                Size = new Size(Math.Min(desiredSz.Width, wa.Width - S(40)), Math.Min(desiredSz.Height, wa.Height - S(40)));
                MinimumSize = new Size(Math.Min(S(780), Size.Width), Math.Min(S(520), Size.Height));
            }
            _isLight = NativeMethods.IsSystemLightTheme();
            _micaActive = NativeMethods.ApplyWin11MicaBackdrop(Handle, _isLight);
            SyncWindowIcon();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_DPICHANGED)
            {
                int newDpi = (int)(m.WParam.ToInt64() & 0xFFFF);
                if (newDpi >= 72 && newDpi <= 480)
                {
                    _dpi = Math.Max(1f, newDpi / 96f);
                    RebuildFonts();
                    MinimumSize = new Size(S(780), S(540));
                    InvalidatePreviewCache();
                    _snapLayoutAnimsNextPaint = true;
                    _catPillXAnim.Initialized = false;
                    _catPillWAnim.Initialized = false;
                    _tpPillXAnim.Initialized = false;
                    _tpPillWAnim.Initialized = false;
                    if (m.LParam != IntPtr.Zero)
                    {
                        var rc = (NativeMethods.RECT)Marshal.PtrToStructure(m.LParam, typeof(NativeMethods.RECT));
                        NativeMethods.SetWindowPos(Handle, IntPtr.Zero, rc.Left, rc.Top,
                            rc.Right - rc.Left, rc.Bottom - rc.Top,
                            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
                    }
                    Invalidate();
                    m.Result = IntPtr.Zero;
                    return;
                }
            }
            if (m.Msg == NativeMethods.WM_ERASEBKGND)
            {
                m.Result = (IntPtr)1;
                return;
            }
            if (m.Msg == NativeMethods.WM_PAINT && _micaActive && ClientSize.Width > 0 && ClientSize.Height > 0)
            {
                NativeMethods.PaintPremultipliedDib(Handle, ClientSize.Width, ClientSize.Height, g =>
                    DrawSettingsUi(g, ClientSize.Width, ClientSize.Height, true));
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            _snapLayoutAnimsNextPaint = true;
            _catPillXAnim.Initialized = false;
            _catPillWAnim.Initialized = false;
            _tpPillXAnim.Initialized = false;
            _tpPillWAnim.Initialized = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (_micaActive) return;
            DrawSettingsUi(e.Graphics, ClientSize.Width, ClientSize.Height, false);
        }

        internal void RenderToBitmap(Bitmap target)
        {
            if (target == null || target.Width <= 0 || target.Height <= 0) return;
            using (var g = Graphics.FromImage(target))
                DrawSettingsUi(g, target.Width, target.Height, false);
        }

        internal bool SimulateClickById(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            var hit = _hits.FirstOrDefault(h => string.Equals(h.Id, id, StringComparison.Ordinal));
            if (hit == null || hit.OnClick == null) return false;
            hit.OnClick();
            return true;
        }

        // =========================================================================
        // Palette & Layout-Synchronized WinUI 3 Fluent 2 Drawing Engine
        // =========================================================================

        private struct UiPalette
        {
            public bool Light;
            public bool Mica;
            public Color Accent;
            public Color AccentFg;
            public Color AccentHover;
            public Color AccentSoft;
            public Color AccentBorder;
            public Color WindowBg;
            public Color CardBg;
            public Color CardBgHover;
            public Color CardBorder;
            public Color Divider;
            public Color TextPrimary;
            public Color TextSecondary;
            public Color TextMuted;
            public Color NavActiveBg;
            public Color NavHoverBg;
            public Color ControlBg;
            public Color ControlBorder;
            public Color ControlBottomBorder;
            public Color DangerFg;
            public Color DangerSoft;
            public Color AmberBg;
            public Color AmberBorder;
            public Color AmberFg;
        }

        private UiPalette BuildPalette(bool overMica)
        {
            Color acc = GetAccent();
            Color accFg = GetReadableOnAccent(acc);
            bool lt = _isLight;
            return new UiPalette
            {
                Light = lt,
                Mica = overMica,
                Accent = acc,
                AccentFg = accFg,
                AccentHover = BlendColor(acc, lt ? Color.Black : Color.White, 0.10f),
                AccentSoft = Color.FromArgb(lt ? 24 : 44, acc),
                AccentBorder = Color.FromArgb(lt ? 82 : 112, acc),
                WindowBg = lt ? Color.FromArgb(243, 245, 249) : Color.FromArgb(30, 32, 38),
                CardBg = lt
                    ? Color.FromArgb(overMica ? 210 : 252, 255, 255, 255)
                    : Color.FromArgb(overMica ? 170 : 245, 44, 47, 56),
                CardBgHover = lt
                    ? Color.FromArgb(overMica ? 236 : 255, 255, 255, 255)
                    : Color.FromArgb(overMica ? 205 : 252, 52, 56, 66),
                CardBorder = lt ? Color.FromArgb(22, 0, 0, 0) : Color.FromArgb(26, 255, 255, 255),
                Divider = lt ? Color.FromArgb(22, 0, 0, 0) : Color.FromArgb(28, 255, 255, 255),
                TextPrimary = lt ? Color.FromArgb(24, 28, 36) : Color.FromArgb(244, 246, 252),
                TextSecondary = lt ? Color.FromArgb(92, 100, 114) : Color.FromArgb(172, 180, 194),
                TextMuted = lt ? Color.FromArgb(116, 124, 138) : Color.FromArgb(142, 150, 166),
                NavActiveBg = lt ? Color.FromArgb(overMica ? 18 : 22, 0, 0, 0) : Color.FromArgb(overMica ? 24 : 30, 255, 255, 255),
                NavHoverBg = lt ? Color.FromArgb(11, 0, 0, 0) : Color.FromArgb(14, 255, 255, 255),
                ControlBg = lt
                    ? Color.FromArgb(overMica ? 228 : 255, 255, 255, 255)
                    : Color.FromArgb(overMica ? 186 : 255, 52, 56, 66),
                ControlBorder = lt ? Color.FromArgb(30, 0, 0, 0) : Color.FromArgb(34, 255, 255, 255),
                ControlBottomBorder = lt ? Color.FromArgb(52, 0, 0, 0) : Color.FromArgb(46, 255, 255, 255),
                DangerFg = lt ? Color.FromArgb(196, 43, 28) : Color.FromArgb(255, 132, 122),
                DangerSoft = lt ? Color.FromArgb(20, 196, 43, 28) : Color.FromArgb(34, 255, 112, 102),
                AmberBg = lt ? Color.FromArgb(28, 245, 158, 11) : Color.FromArgb(34, 245, 158, 11),
                AmberBorder = lt ? Color.FromArgb(72, 217, 119, 6) : Color.FromArgb(92, 251, 191, 36),
                AmberFg = lt ? Color.FromArgb(146, 64, 14) : Color.FromArgb(253, 224, 132)
            };
        }

        private void AddHit(string id, Rectangle rect, Action onClick, bool handCursor = true)
        {
            _hits.Add(new HitRegion { Id = id, Rect = rect, OnClick = onClick, HandCursor = handCursor });
        }

        private void DrawSettingsUi(Graphics g, int w, int h, bool overMica)
        {
            _hits.Clear();
            _sliderTrackRect = Rectangle.Empty;
            _numBoxRect = Rectangle.Empty;

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            UiPalette pal = BuildPalette(overMica);
            if (overMica)
                g.Clear(Color.Transparent); // Alpha=0 exposes live hardware Win11 Mica!
            else
                g.Clear(pal.WindowBg);

            // Subtle translucent veil over Mica inside the right content pane so cards pop cleanly
            int navW = S(202);
            Rectangle navRect = new Rectangle(0, 0, navW, h);
            Rectangle rightRect = new Rectangle(navW, 0, Math.Max(1, w - navW), h);

            if (!overMica)
            {
                using (Brush sb = new SolidBrush(pal.Light ? Color.FromArgb(236, 239, 245) : Color.FromArgb(26, 28, 34)))
                    g.FillRectangle(sb, navRect);
            }
            using (Pen divP = new Pen(pal.Divider, 1f))
                g.DrawLine(divP, navW, S(8), navW, h - S(8));

            DrawSidebar(g, navRect, pal);

            int padX = S(26);
            int padTop = S(16);
            int padBot = S(18);
            _contentViewport = new Rectangle(rightRect.X, rightRect.Y, rightRect.Width, rightRect.Height);

            GraphicsState clipSt = g.Save();
            g.SetClip(_contentViewport);

            int contentW = Math.Max(S(360), rightRect.Width - padX * 2 - S(6));
            int startX = rightRect.X + padX;
            int y = padTop - _scrollY;
            int startY = y;

            switch (_selectedTab)
            {
                case 0: y = DrawGeneralTab(g, startX, y, contentW, pal); break;
                case 1: y = DrawAppearanceTab(g, startX, y, contentW, pal); break;
                case 2: y = DrawCardsTab(g, startX, y, contentW, pal); break;
                case 3: y = DrawDisplaysTab(g, startX, y, contentW, pal); break;
                case 4: y = DrawAboutTab(g, startX, y, contentW, pal); break;
            }

            _contentTotalHeight = Math.Max(0, (y - startY) + padTop + padBot);
            int maxScroll = Math.Max(0, _contentTotalHeight - _contentViewport.Height);
            if (_scrollY > maxScroll) _scrollY = maxScroll;

            // Clip any hit regions outside content viewport (for scrolled content)
            for (int i = _hits.Count - 1; i >= 0; i--)
            {
                if (_hits[i].Id.StartsWith("nav_", StringComparison.Ordinal)) continue;
                Rectangle clipped = Rectangle.Intersect(_hits[i].Rect, _contentViewport);
                if (clipped.IsEmpty) _hits.RemoveAt(i);
                else _hits[i].Rect = clipped;
            }

            // Thin Win11 overlay scrollbar when content overflows
            if (maxScroll > 2)
            {
                int sbTrackH = Math.Max(S(40), _contentViewport.Height - S(20));
                int thumbH = Math.Max(S(28), (int)Math.Round(sbTrackH * (_contentViewport.Height / (double)_contentTotalHeight)));
                int thumbY = _contentViewport.Y + S(10) + (int)Math.Round((sbTrackH - thumbH) * (_scrollY / (double)maxScroll));
                Rectangle thumbR = new Rectangle(rightRect.Right - S(8), thumbY, S(4), thumbH);
                using (GraphicsPath sp = AppleCornerGeometry.CreateContinuousRoundRectPath(thumbR, S(2)))
                using (Brush sbr = new SolidBrush(pal.Light ? Color.FromArgb(72, 0, 0, 0) : Color.FromArgb(88, 255, 255, 255)))
                    g.FillPath(sbr, sp);
            }

            g.Restore(clipSt);

            // Subtle floating status confirmation pill at bottom-right if active
            if (!string.IsNullOrEmpty(_statusToast))
                DrawStatusToast(g, rightRect, pal, _statusToast);
        }

        private void DrawSidebar(Graphics g, Rectangle navRect, UiPalette pal)
        {
            int pad = S(10);
            int y = S(14);

            // Brand header with live-accent 2x2 rounded icon
            int icoSz = S(32);
            Rectangle icoR = new Rectangle(pad + S(8), y, icoSz, icoSz);
            DrawBrandTileIcon(g, icoR, pal.Accent);

            int tx = icoR.Right + S(10);
            using (Brush tb = new SolidBrush(pal.TextPrimary))
                g.DrawString("DeskFences", _fBrand, tb, tx, y + S(1));
            using (Brush sb = new SolidBrush(pal.TextMuted))
                g.DrawString("桌面分区与卡片 · v" + FenceManager.GetAppVersion(), _fBrandSub, sb, tx, y + S(18));

            y += icoSz + S(18);

            var topTabs = new[]
            {
                Tuple.Create(0, "\uE713", "常规"),
                Tuple.Create(1, "\uE790", "外观"),
                Tuple.Create(2, "\uF0E2", "卡片管理"),
                Tuple.Create(3, "\uE7F4", "屏幕与备份")
            };

            int itemH = S(38);
            int itemW = navRect.Width - pad * 2;
            int activeNavY = y;
            foreach (var t in topTabs)
            {
                Rectangle r = new Rectangle(pad, y, itemW, itemH);
                if (_selectedTab == t.Item1) activeNavY = r.Y;
                DrawNavItem(g, r, t.Item1, t.Item2, t.Item3, pal);
                y += itemH + S(4);
            }

            // Bottom "关于" pinned cleanly with subtle separator
            int aboutY = navRect.Bottom - itemH - S(12);
            using (Pen sep = new Pen(pal.Divider, 1f))
                g.DrawLine(sep, pad + S(8), aboutY - S(8), navRect.Right - pad - S(8), aboutY - S(8));
            if (_selectedTab == 4) activeNavY = aboutY;
            DrawNavItem(g, new Rectangle(pad, aboutY, itemW, itemH), 4, "\uE946", "关于", pal);

            // Authentic WinUI 3 connected 3px vertical accent indicator pill gliding smoothly between tabs
            int indH = S(16);
            float targetIndY = activeNavY + (itemH - indH) * 0.5f;
            float animIndY = _navIndYAnim.Sample(targetIndY, 220.0, _snapLayoutAnimsNextPaint, EnsureUiAnimRunning);
            Rectangle ind = new Rectangle(pad, (int)Math.Round(animIndY), S(3), indH);
            using (GraphicsPath ip = AppleCornerGeometry.CreateContinuousRoundRectPath(ind, S(2)))
            using (Brush ib = new SolidBrush(pal.Accent))
                g.FillPath(ib, ip);
            _snapLayoutAnimsNextPaint = false;
        }

        private void DrawBrandTileIcon(Graphics g, Rectangle r, Color accent)
        {
            Color top = BlendColor(accent, Color.White, 0.20f);
            Color bot = BlendColor(accent, Color.Black, 0.14f);
            int rad = Math.Max(4, r.Width / 4);
            using (GraphicsPath bg = AppleCornerGeometry.CreateContinuousRoundRectPath(r, rad))
            using (LinearGradientBrush br = new LinearGradientBrush(r, top, bot, 135f))
                g.FillPath(br, bg);

            int pad = Math.Max(4, (int)Math.Round(r.Width * 0.21f));
            int gap = Math.Max(2, (int)Math.Round(r.Width * 0.09f));
            int cell = Math.Max(3, (r.Width - pad * 2 - gap) / 2);
            int cr = Math.Max(1, cell / 4);
            Color fg = GetReadableOnAccent(accent);
            using (Brush b1 = new SolidBrush(Color.FromArgb(244, fg)))
            using (Brush b2 = new SolidBrush(Color.FromArgb(165, fg)))
            {
                Rectangle[] cells = new[]
                {
                    new Rectangle(r.X + pad, r.Y + pad, cell, cell),
                    new Rectangle(r.X + pad + cell + gap, r.Y + pad, cell, cell),
                    new Rectangle(r.X + pad, r.Y + pad + cell + gap, cell, cell),
                    new Rectangle(r.X + pad + cell + gap, r.Y + pad + cell + gap, cell, cell)
                };
                for (int i = 0; i < 4; i++)
                {
                    using (GraphicsPath cp = AppleCornerGeometry.CreateContinuousRoundRectPath(cells[i], cr))
                        g.FillPath((i == 0 || i == 3) ? b1 : b2, cp);
                }
            }
        }

        private void DrawNavItem(Graphics g, Rectangle r, int tabIdx, string glyph, string label, UiPalette pal)
        {
            string id = "nav_" + tabIdx;
            bool active = _selectedTab == tabIdx;
            bool hover = _hoverId == id;
            AddHit(id, r, () => SelectTab(tabIdx));

            if (active || hover)
            {
                using (GraphicsPath p = AppleCornerGeometry.CreateContinuousRoundRectPath(r, S(6)))
                using (Brush br = new SolidBrush(active ? pal.NavActiveBg : pal.NavHoverBg))
                    g.FillPath(br, p);
            }

            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (Brush gb = new SolidBrush(active ? pal.Accent : pal.TextSecondary))
                g.DrawString(glyph, _fGlyph16, gb, new RectangleF(r.X + S(12), r.Y, S(20), r.Height), sf);

            using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            using (Brush tb = new SolidBrush(active ? pal.TextPrimary : pal.TextSecondary))
                g.DrawString(label, active ? _fNavBold : _fNav, tb, new RectangleF(r.X + S(40), r.Y, r.Width - S(46), r.Height), sf);
        }

        // =========================================================================
        // Tab 0: 常规 (General)
        // =========================================================================
        private int DrawGeneralTab(Graphics g, int x, int y, int w, UiPalette pal)
        {
            y = DrawPageHeader(g, x, y, w, "常规", null, pal);

            y = DrawSectionHeader(g, x, y, "系统与启动", pal);
            bool startupOn = _manager.IsStartupEnabledPublic();
            y = DrawToggleCard(g, x, y, w, "tgl_startup", "\uE7B5", true,
                "开机自动启动",
                "登录 Windows 后自动在后台运行并恢复全部桌面分区与卡片",
                startupOn,
                () => _manager.SetStartupEnabled(!_manager.IsStartupEnabledPublic()),
                pal);

            y += S(10);
            y = DrawSectionHeader(g, x, y, "桌面交互与保护", pal);

            y = DrawToggleCard(g, x, y, w, "tgl_lock", "\uE72E", false,
                "锁定分区位置与大小",
                "防止误拖动边框或误调整尺寸，分区内图标仍可正常点击和打开",
                _manager.IsLocked,
                () => _manager.SetLocked(!_manager.IsLocked),
                pal);

            y = DrawToggleCard(g, x, y, w, "tgl_hide", "\uED1A", false,
                "隐藏所有桌面卡片",
                "临时收起所有分区边框与功能卡片，随时可再次恢复显示",
                _manager.IsHiddenByUser,
                () => _manager.SetHiddenByUser(!_manager.IsHiddenByUser),
                pal);

            y = DrawToggleCard(g, x, y, w, "tgl_compact", "\uE80A", false,
                "分区内图标始终紧凑排列",
                "类似手机文件夹，移走图标后自动补位；多选拖动时成组一起移至新位置",
                _manager.CompactFenceIcons,
                () => _manager.SetCompactFenceIcons(!_manager.CompactFenceIcons),
                pal);

            y = DrawToggleCard(g, x, y, w, "tgl_squeeze", "\uE8A9", false,
                "新建卡片空间不足时允许挤压邻近卡片",
                "优先寻找完整空位放置新卡片；仅桌面放不下时才自动缩窄邻近边缘",
                _manager.AllowSqueezeOnCreate,
                () => _manager.SetAllowSqueezeOnCreate(!_manager.AllowSqueezeOnCreate),
                pal);

            y += S(10);
            y = DrawSectionHeader(g, x, y, "快捷操作", pal);

            int gap = S(8);
            int btnW = (w - gap * 2) / 3;
            int btnH = S(36);
            DrawActionButton(g, new Rectangle(x, y, btnW, btnH), "act_region", "\uE7A8", "框选新建分区", true, false, () =>
            {
                WindowState = FormWindowState.Minimized;
                BeginInvoke((Action)(() => _manager.StartRegionDrawNewFence()));
            }, pal);
            DrawActionButton(g, new Rectangle(x + btnW + gap, y, btnW, btnH), "act_blank", "\uE710", "新建空白分区", false, false, () =>
            {
                _manager.CreateNewFence();
                ShowStatusToast("已新建空白分区");
            }, pal);
            DrawActionButton(g, new Rectangle(x + (btnW + gap) * 2, y, w - (btnW + gap) * 2, btnH), "act_wp", "\uE72C", "刷新壁纸采样", false, false, () =>
            {
                _manager.RefreshWallpaperSamplingNow();
                ShowStatusToast("已重新采样当前桌面壁纸");
            }, pal);
            y += btnH + S(8);

            return y;
        }

        // =========================================================================
        // Tab 1: 外观 (Appearance Gallery + Live Preview + Accent + Transparency)
        // =========================================================================
        private int DrawAppearanceTab(Graphics g, int x, int y, int w, UiPalette pal)
        {
            y = DrawPageHeader(g, x, y, w, "外观", "所有调整实时同步到真实桌面", pal);

            // 1. Live Preview Banner (renders real active theme over actual wallpaper or rich bloom fallback)
            int bannerH = S(104);
            Rectangle bannerR = new Rectangle(x, y, w, bannerH);
            DrawAppearancePreviewBanner(g, bannerR, pal);
            y += bannerH + S(10);

            // 2. Category segmented filter strip (with smooth 60 FPS sliding accent capsule)
            string[] catLabels = new[] { "全部 (16)", "液态玻璃 (6)", "磨砂亚克力 (3)", "实体材质 (3)", "平面设计 (4)" };
            int segX = x;
            int segH = S(28);
            Rectangle[] segRects = new Rectangle[catLabels.Length];
            for (int ci = 0; ci < catLabels.Length; ci++)
            {
                int idx = ci;
                int segW = MeasureTextWidth(g, catLabels[ci], _fSmall) + S(22);
                Rectangle sr = new Rectangle(segX, y, segW, segH);
                segRects[ci] = sr;
                string hid = "cat_" + idx;
                bool hov = _hoverId == hid;
                AddHit(hid, sr, () =>
                {
                    if (_styleCategoryFilter != idx)
                    {
                        _styleCategoryFilter = idx;
                        Invalidate();
                    }
                });
                using (GraphicsPath sp = AppleCornerGeometry.CreateContinuousRoundRectPath(sr, S(6)))
                using (Brush sb = new SolidBrush(hov ? pal.NavActiveBg : (pal.Light ? Color.FromArgb(14, 0, 0, 0) : Color.FromArgb(18, 255, 255, 255))))
                    g.FillPath(sb, sp);
                segX += segW + S(6);
            }
            int activeCatIdx = Math.Max(0, Math.Min(catLabels.Length - 1, _styleCategoryFilter));
            Rectangle targetCatR = segRects[activeCatIdx];
            float animCatX = _catPillXAnim.Sample(targetCatR.X, 210.0, false, EnsureUiAnimRunning);
            float animCatW = _catPillWAnim.Sample(targetCatR.Width, 210.0, false, EnsureUiAnimRunning);
            Rectangle animCatR = new Rectangle((int)Math.Round(animCatX), y, Math.Max(S(24), (int)Math.Round(animCatW)), segH);
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                using (Brush tb = new SolidBrush(pal.TextSecondary))
                    for (int ci = 0; ci < catLabels.Length; ci++)
                        g.DrawString(catLabels[ci], _fSmall, tb, segRects[ci], sf);

                using (GraphicsPath cp = AppleCornerGeometry.CreateContinuousRoundRectPath(animCatR, S(6)))
                using (Brush cb = new SolidBrush(pal.Accent))
                using (Brush ab = new SolidBrush(pal.AccentFg))
                {
                    g.FillPath(cb, cp);
                    var clipState = g.Save();
                    g.SetClip(cp, CombineMode.Intersect);
                    for (int ci = 0; ci < catLabels.Length; ci++)
                        g.DrawString(catLabels[ci], _fSmall, ab, segRects[ci], sf);
                    g.Restore(clipState);
                }
            }
            y += segH + S(10);

            // 3. Visual Style Gallery Grid (4 columns)
            var presets = GetFilteredStylePresets();
            string activeThemeId = _manager.GetGlobalThemeId();
            int cols = 4;
            int gap = S(7);
            int tileW = (w - gap * (cols - 1)) / cols;
            int tileH = S(72);

            for (int i = 0; i < presets.Count; i++)
            {
                int col = i % cols;
                int row = i / cols;
                int tx = x + col * (tileW + gap);
                int ty = y + row * (tileH + gap);
                Rectangle tr = new Rectangle(tx, ty, tileW, tileH);
                string tid = presets[i].Key;
                bool sel = string.Equals(activeThemeId, tid, StringComparison.OrdinalIgnoreCase);
                DrawStyleGalleryTile(g, tr, tid, FenceTheme.GetShortDisplayName(tid), sel, pal);
            }
            int rows = (presets.Count + cols - 1) / cols;
            y += rows * tileH + Math.Max(0, rows - 1) * gap + S(12);

            // 4. Accent Color Card (clicking updates desktop AND live re-tints this Settings window!)
            int accCardH = S(50);
            Rectangle accCard = new Rectangle(x, y, w, accCardH);
            DrawElevatedCardBox(g, accCard, false, pal);

            int lblW = S(86);
            using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
            using (Brush lb = new SolidBrush(pal.TextPrimary))
                g.DrawString("主题强调色", _fCardTitle, lb, new RectangleF(accCard.X + S(16), accCard.Y, lblW, accCard.Height), sf);

            string curAccentSetting = _manager.GetGlobalAccentSetting();
            int sx = accCard.X + S(16) + lblW + S(6);
            int midY = accCard.Y + accCard.Height / 2;

            // "跟随系统" pill
            bool isSysAcc = string.IsNullOrEmpty(curAccentSetting);
            int sysW = S(86);
            int sysH = S(26);
            Rectangle sysR = new Rectangle(sx, midY - sysH / 2, sysW, sysH);
            AddHit("acc_sys", sysR, () => _manager.ApplyAccentColorToAll(""));
            using (GraphicsPath sp = AppleCornerGeometry.CreateContinuousRoundRectPath(sysR, sysH / 2))
            {
                using (Brush sb = new SolidBrush(isSysAcc ? pal.AccentSoft : (_hoverId == "acc_sys" ? pal.NavActiveBg : pal.ControlBg)))
                    g.FillPath(sb, sp);
                using (Pen spn = new Pen(isSysAcc ? pal.Accent : pal.ControlBorder, isSysAcc ? 1.5f : 1f))
                    g.DrawPath(spn, sp);
            }
            Color sysCol = NativeMethods.GetSystemAccentColor();
            int dotD = S(10);
            using (Brush db = new SolidBrush(sysCol))
                g.FillEllipse(db, sysR.X + S(9), midY - dotD / 2, dotD, dotD);
            using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
            using (Brush tb = new SolidBrush(isSysAcc ? pal.Accent : pal.TextPrimary))
                g.DrawString("跟随系统", _fSmall, tb, new RectangleF(sysR.X + S(23), sysR.Y, sysR.Width - S(26), sysR.Height), sf);
            sx = sysR.Right + S(10);

            // 7 curated accent swatches
            int swD = S(22);
            int swGap = S(7);
            bool matchedPreset = isSysAcc;
            for (int i = 1; i < FenceTheme.AccentPresetList.Length; i++)
            {
                var preset = FenceTheme.AccentPresetList[i];
                string pVal = preset.Value;
                bool isSel = string.Equals(curAccentSetting, pVal, StringComparison.OrdinalIgnoreCase);
                if (isSel) matchedPreset = true;
                Rectangle swR = new Rectangle(sx, midY - swD / 2, swD, swD);
                string hid = "acc_" + i;
                AddHit(hid, Rectangle.Inflate(swR, S(3), S(3)), () => _manager.ApplyAccentColorToAll(pVal));
                if (isSel)
                {
                    Rectangle ring = Rectangle.Inflate(swR, S(3), S(3));
                    using (Pen rp = new Pen(pal.Accent, Sf(2f)))
                        g.DrawEllipse(rp, ring);
                }
                else if (_hoverId == hid)
                {
                    Rectangle ring = Rectangle.Inflate(swR, S(2), S(2));
                    using (Pen rp = new Pen(pal.ControlBottomBorder, Sf(1.2f)))
                        g.DrawEllipse(rp, ring);
                }
                using (Brush sb = new SolidBrush(preset.Swatch))
                    g.FillEllipse(sb, swR);
                using (Pen ep = new Pen(Color.FromArgb(45, 0, 0, 0), 1f))
                    g.DrawEllipse(ep, swR);
                sx += swD + swGap;
            }

            // Right-aligned Custom Color button
            int custW = S(108);
            int custH = S(28);
            Rectangle custR = new Rectangle(accCard.Right - S(14) - custW, midY - custH / 2, custW, custH);
            bool customActive = !matchedPreset && !string.IsNullOrEmpty(curAccentSetting);
            DrawActionButton(g, custR, "acc_custom", customActive ? null : "\uEF3C", customActive ? curAccentSetting : "自定义颜色", customActive, false, () =>
            {
                _manager.PickGlobalCustomAccentColor();
            }, pal);

            y += accCardH + S(8);

            // 5. Transparency Slider + Numeric Box + Presets + Auto-Sync Toggle Card
            int trCardH = S(94);
            Rectangle trCard = new Rectangle(x, y, w, trCardH);
            DrawElevatedCardBox(g, trCard, false, pal);

            int topRowY = trCard.Y + S(12);
            int topRowH = S(30);
            int topMidY = topRowY + topRowH / 2;
            int curTransp = _manager.GetGlobalTransparencyPercent();
            int recTransp = FenceTheme.GetRecommendedTransparencyPercent(activeThemeId);

            using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
            using (Brush lb = new SolidBrush(pal.TextPrimary))
                g.DrawString("卡片透明度", _fCardTitle, lb, new RectangleF(trCard.X + S(16), topRowY, lblW, topRowH), sf);

            // Preset pills on the far right
            var presetVals = new[] { Tuple.Create("推荐", recTransp), Tuple.Create("0%", 0), Tuple.Create("45%", 45), Tuple.Create("70%", 70), Tuple.Create("100%", 100) };
            int pGap = S(5);
            int pillsTotalW = 0;
            int[] pillWidths = new int[presetVals.Length];
            for (int i = 0; i < presetVals.Length; i++)
            {
                pillWidths[i] = MeasureTextWidth(g, presetVals[i].Item1, _fTiny) + S(14);
                pillsTotalW += pillWidths[i] + (i > 0 ? pGap : 0);
            }
            int pillsX = trCard.Right - S(14) - pillsTotalW;
            int pillH = S(24);
            int px = pillsX;
            Rectangle[] pillRects = new Rectangle[presetVals.Length];
            int activePresetIdx = -1;
            for (int i = 0; i < presetVals.Length; i++)
            {
                int targetPct = presetVals[i].Item2;
                bool activeP = (i == 0 && curTransp == recTransp) || (i > 0 && curTransp == targetPct && !(targetPct == recTransp));
                if (activeP && activePresetIdx < 0) activePresetIdx = i;
                Rectangle pr = new Rectangle(px, topMidY - pillH / 2, pillWidths[i], pillH);
                pillRects[i] = pr;
                string pid = "tp_" + i;
                AddHit(pid, pr, () =>
                {
                    CommitNumEdit(false);
                    _manager.ApplyTransparencyPercentToAll(targetPct, true);
                });
                using (GraphicsPath pp = AppleCornerGeometry.CreateContinuousRoundRectPath(pr, S(5)))
                using (Brush pb = new SolidBrush(_hoverId == pid ? pal.NavActiveBg : (pal.Light ? Color.FromArgb(14, 0, 0, 0) : Color.FromArgb(20, 255, 255, 255))))
                    g.FillPath(pb, pp);
                px += pillWidths[i] + pGap;
            }
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                using (Brush tb = new SolidBrush(pal.TextSecondary))
                    for (int i = 0; i < presetVals.Length; i++)
                        g.DrawString(presetVals[i].Item1, _fTiny, tb, pillRects[i], sf);

                if (activePresetIdx >= 0)
                {
                    Rectangle tpTarget = pillRects[activePresetIdx];
                    float animTpX = _tpPillXAnim.Sample(tpTarget.X, 195.0, false, EnsureUiAnimRunning);
                    float animTpW = _tpPillWAnim.Sample(tpTarget.Width, 195.0, false, EnsureUiAnimRunning);
                    Rectangle animTpR = new Rectangle((int)Math.Round(animTpX), topMidY - pillH / 2, Math.Max(S(18), (int)Math.Round(animTpW)), pillH);
                    using (GraphicsPath ap = AppleCornerGeometry.CreateContinuousRoundRectPath(animTpR, S(5)))
                    using (Brush ab = new SolidBrush(pal.Accent))
                    using (Brush fg = new SolidBrush(pal.AccentFg))
                    {
                        g.FillPath(ab, ap);
                        var clipState = g.Save();
                        g.SetClip(ap, CombineMode.Intersect);
                        for (int i = 0; i < presetVals.Length; i++)
                            g.DrawString(presetVals[i].Item1, _fTiny, fg, pillRects[i], sf);
                        g.Restore(clipState);
                    }
                }
                else
                {
                    _tpPillXAnim.Initialized = false;
                    _tpPillWAnim.Initialized = false;
                }
            }

            // Inline editable numeric percentage box right left of pills
            int numW = S(56);
            int numH = S(26);
            _numBoxRect = new Rectangle(pillsX - S(10) - numW, topMidY - numH / 2, numW, numH);
            AddHit("tp_numbox", _numBoxRect, () => BeginNumEdit(curTransp));
            using (GraphicsPath np = AppleCornerGeometry.CreateContinuousRoundRectPath(_numBoxRect, S(5)))
            {
                using (Brush nb = new SolidBrush(pal.ControlBg))
                    g.FillPath(nb, np);
                using (Pen npen = new Pen(_editingNum ? pal.Accent : pal.ControlBorder, 1f))
                    g.DrawPath(npen, np);
            }
            // WinUI 3 bottom 2px accent underline when editing
            if (_editingNum)
            {
                using (Pen ul = new Pen(pal.Accent, Sf(2f)))
                    g.DrawLine(ul, _numBoxRect.Left + S(3), _numBoxRect.Bottom - 1, _numBoxRect.Right - S(3), _numBoxRect.Bottom - 1);
            }
            string numDisp = _editingNum ? (_numEditBuf + "%") : (curTransp + "%");
            if (_editingNum && _selectAllNum && !string.IsNullOrEmpty(_numEditBuf))
            {
                Rectangle selBox = Rectangle.Inflate(_numBoxRect, -S(5), -S(4));
                using (GraphicsPath sp = AppleCornerGeometry.CreateContinuousRoundRectPath(selBox, S(3)))
                using (Brush sb = new SolidBrush(pal.Accent))
                    g.FillPath(sb, sp);
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                using (Brush tb = new SolidBrush(pal.AccentFg))
                    g.DrawString(numDisp, _fSmall, tb, _numBoxRect, sf);
            }
            else
            {
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                using (Brush tb = new SolidBrush(pal.TextPrimary))
                    g.DrawString(numDisp, _fSmall, tb, _numBoxRect, sf);
                if (_editingNum && _caretVisible)
                {
                    int tw = MeasureTextWidth(g, _numEditBuf, _fSmall);
                    int fullW = MeasureTextWidth(g, numDisp, _fSmall);
                    int textStartX = _numBoxRect.X + (_numBoxRect.Width - fullW) / 2;
                    string prefix = _numEditBuf.Substring(0, Math.Max(0, Math.Min(_numEditBuf.Length, _numCaret)));
                    int cx = textStartX + MeasureTextWidth(g, prefix, _fSmall);
                    using (Pen cp = new Pen(pal.TextPrimary, 1.2f))
                        g.DrawLine(cp, cx, _numBoxRect.Top + S(5), cx, _numBoxRect.Bottom - S(6));
                }
            }

            // Horizontal slider track between label and numeric box
            int trackL = trCard.X + S(16) + lblW + S(10);
            int trackR = _numBoxRect.Left - S(14);
            int trackH = S(4);
            _sliderTrackRect = new Rectangle(trackL, topMidY - trackH / 2, Math.Max(S(60), trackR - trackL), trackH);
            AddHit("tp_slider", new Rectangle(_sliderTrackRect.X - S(8), topRowY, _sliderTrackRect.Width + S(16), topRowH), null);

            using (GraphicsPath trkP = AppleCornerGeometry.CreateContinuousRoundRectPath(_sliderTrackRect, Math.Max(1, trackH / 2)))
            using (Brush trkB = new SolidBrush(pal.Light ? Color.FromArgb(42, 0, 0, 0) : Color.FromArgb(56, 255, 255, 255)))
                g.FillPath(trkB, trkP);

            float dispTransp = _sliderValAnim.Sample(curTransp, 200.0, _draggingSlider, EnsureUiAnimRunning);
            int fillW = (int)Math.Round(_sliderTrackRect.Width * (Math.Max(0f, Math.Min(100f, dispTransp)) / 100.0));
            if (fillW > 1)
            {
                Rectangle fillR = new Rectangle(_sliderTrackRect.X, _sliderTrackRect.Y, Math.Max(trackH, fillW), trackH);
                using (GraphicsPath fp = AppleCornerGeometry.CreateContinuousRoundRectPath(fillR, Math.Max(1, trackH / 2)))
                using (Brush fb = new SolidBrush(pal.Accent))
                    g.FillPath(fb, fp);
            }
            int thumbD = S(17);
            int thumbCx = _sliderTrackRect.X + fillW;
            Rectangle thumbR = new Rectangle(thumbCx - thumbD / 2, topMidY - thumbD / 2, thumbD, thumbD);
            using (Brush sh = new SolidBrush(Color.FromArgb(30, 0, 0, 0)))
                g.FillEllipse(sh, thumbR.X, thumbR.Y + 1, thumbR.Width, thumbR.Height);
            using (Brush tb = new SolidBrush(pal.Light ? Color.White : Color.FromArgb(68, 72, 82)))
                g.FillEllipse(tb, thumbR);
            using (Pen rim = new Pen(pal.ControlBorder, 1f))
                g.DrawEllipse(rim, thumbR);
            int innerD = (_draggingSlider || _hoverId == "tp_slider") ? S(10) : S(8);
            using (Brush dot = new SolidBrush(pal.Accent))
                g.FillEllipse(dot, thumbCx - innerD / 2, topMidY - innerD / 2, innerD, innerD);

            // Divider + Auto-sync toggle inside same card
            int divY = trCard.Y + S(50);
            using (Pen dp = new Pen(pal.Divider, 1f))
                g.DrawLine(dp, trCard.X + S(16), divY, trCard.Right - S(16), divY);

            Rectangle syncRow = new Rectangle(trCard.X + S(16), divY + S(6), trCard.Width - S(32), S(32));
            using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
            using (Brush sb = new SolidBrush(pal.TextSecondary))
                g.DrawString("切换外观风格时，自动调整为该风格的推荐最佳透明度", _fCardDesc, sb, new RectangleF(syncRow.X, syncRow.Y, syncRow.Width - S(60), syncRow.Height), sf);
            DrawToggleSwitch(g, new Rectangle(syncRow.Right - S(40), syncRow.Y + (syncRow.Height - S(20)) / 2, S(40), S(20)),
                "tgl_autosync", _manager.AutoSyncStyleTransparency,
                () => _manager.SetAutoSyncStyleTransparency(!_manager.AutoSyncStyleTransparency), pal);

            y += trCardH + S(8);
            return y;
        }

        private List<KeyValuePair<string, string>> GetFilteredStylePresets()
        {
            if (_styleCategoryFilter == 0)
                return FenceTheme.PresetList.ToList();
            int grpIdx = _styleCategoryFilter - 1;
            if (grpIdx >= 0 && grpIdx < FenceTheme.StyleCatalog.Length)
                return FenceTheme.StyleCatalog[grpIdx].Variants.ToList();
            return FenceTheme.PresetList.ToList();
        }

        private void DrawAppearancePreviewBanner(Graphics g, Rectangle r, UiPalette pal)
        {
            string themeId = _manager.GetGlobalThemeId();
            int transp = _manager.GetGlobalTransparencyPercent();
            int opacity = Math.Max(0, Math.Min(100, 100 - transp));
            var theme = FenceTheme.Resolve(themeId, _manager.GetGlobalAccentSetting());
            var surf = _manager.GetOpticalWallpaperSurface(Screen.PrimaryScreen.Bounds);
            int surfGen = surf != null ? surf.Generation : -1;
            string key = string.Format("{0}|{1}|{2}|{3}x{4}|{5}", theme.Id, theme.AccentColor.ToArgb(), opacity, r.Width, r.Height, surfGen);

            if (_previewBannerCache == null || _previewCacheKey != key)
            {
                InvalidatePreviewCache();
                _previewBannerCache = RenderPreviewBannerBitmap(r.Width, r.Height, theme, opacity, surf);
                _previewCacheKey = key;
            }

            if (_previewBannerCache != null)
            {
                using (GraphicsPath clip = AppleCornerGeometry.CreateContinuousRoundRectPath(r, S(10)))
                {
                    GraphicsState st = g.Save();
                    g.SetClip(clip, CombineMode.Intersect);
                    g.DrawImageUnscaled(_previewBannerCache, r.X, r.Y);
                    g.Restore(st);
                    using (Pen bp = new Pen(pal.CardBorder, 1f))
                        g.DrawPath(bp, clip);
                }
            }
        }

        private Bitmap RenderPreviewBannerBitmap(int w, int h, FenceTheme theme, int opacityPct, LiquidGlassOpticalEngine.OpticalSurface realSurf)
        {
            var bmp = new Bitmap(Math.Max(1, w), Math.Max(1, h), PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                // 1. Background wallpaper slice (real cached wallpaper or lush accent-harmonized bloom fallback)
                bool drewRealWp = false;
                if (realSurf != null && realSurf.SharpBgr != null && realSurf.Width > 0 && realSurf.Height > 0)
                {
                    using (var wpBmp = BuildWallpaperSliceBitmap(realSurf, w, h))
                    {
                        if (wpBmp != null)
                        {
                            g.DrawImage(wpBmp, 0, 0, w, h);
                            drewRealWp = true;
                        }
                    }
                }
                if (!drewRealWp)
                {
                    // Calm, low-chroma neutral studio backdrop gently harmonized with active accent (zero glaring electric blue!)
                    Color baseA = _isLight ? Color.FromArgb(204, 212, 224) : Color.FromArgb(46, 52, 64);
                    Color baseB = _isLight ? Color.FromArgb(178, 189, 206) : Color.FromArgb(30, 34, 44);
                    Color c1 = BlendColor(baseA, theme.AccentColor, _isLight ? 0.12f : 0.16f);
                    Color c2 = BlendColor(baseB, theme.AccentColor, _isLight ? 0.16f : 0.12f);
                    using (LinearGradientBrush bg = new LinearGradientBrush(new Rectangle(0, 0, w, h), c1, c2, 135f))
                        g.FillRectangle(bg, 0, 0, w, h);
                    using (Brush b1 = new SolidBrush(Color.FromArgb(_isLight ? 72 : 28, 255, 255, 255)))
                        g.FillEllipse(b1, -w / 8, -h / 2, (int)(w * 0.55), (int)(h * 1.45));
                    using (Brush b2 = new SolidBrush(Color.FromArgb(_isLight ? 36 : 34, theme.AccentColor)))
                        g.FillEllipse(b2, (int)(w * 0.50), -h / 4, (int)(w * 0.52), (int)(h * 1.45));
                }

                // Build an optical surface matching this exact banner bitmap so mini cards render genuine optical refraction!
                var localOpt = LiquidGlassOpticalEngine.BuildSurfaceFromBitmap(bmp, new Rectangle(0, 0, w, h));

                int pad = S(14);
                int cardH = h - pad * 2;
                int leftCardW = Math.Min(S(215), (int)(w * 0.34f));
                int rightCardW = Math.Min(S(185), (int)(w * 0.29f));
                Rectangle leftCard = new Rectangle(pad, pad, leftCardW, cardH);
                Rectangle rightCard = new Rectangle(leftCard.Right + S(12), pad, rightCardW, cardH);

                DrawMiniPreviewCard(g, localOpt, leftCard, theme, opacityPct, false);
                DrawMiniPreviewCard(g, localOpt, rightCard, theme, opacityPct, true);

                // Right-side style metadata summary
                int metaX = rightCard.Right + S(16);
                int metaW = Math.Max(S(100), w - metaX - pad);
                bool bannerDark = !LiquidGlassOpticalEngine.IsSurfaceRegionLight(localOpt, new Rectangle(metaX, pad, metaW, cardH), theme, 0, false);
                Color metaFg = bannerDark ? Color.White : Color.FromArgb(22, 26, 34);
                Color metaSub = bannerDark ? Color.FromArgb(225, 255, 255, 255) : Color.FromArgb(200, 32, 38, 48);

                string catName = GetCategoryNameForTheme(theme.Id);
                int transp = 100 - opacityPct;
                int rec = FenceTheme.GetRecommendedTransparencyPercent(theme.Id);
                string tagText = transp == rec ? string.Format("透明度 {0}%（推荐）", transp) : string.Format("透明度 {0}%", transp);

                using (var sfR = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Near })
                {
                    if (bannerDark)
                    {
                        using (Brush sh = new SolidBrush(Color.FromArgb(110, 0, 0, 0)))
                            g.DrawString(FenceTheme.GetShortDisplayName(theme.Id), _fBrand, sh, new RectangleF(metaX, pad + S(11), metaW, S(22)), sfR);
                    }
                    using (Brush fb = new SolidBrush(metaFg))
                        g.DrawString(FenceTheme.GetShortDisplayName(theme.Id), _fBrand, fb, new RectangleF(metaX, pad + S(10), metaW, S(22)), sfR);
                    using (Brush sb = new SolidBrush(metaSub))
                        g.DrawString(string.Format("{0} · 圆角 {1} DIP", catName, theme.CornerRadiusDip), _fSmall, sb, new RectangleF(metaX, pad + S(33), metaW, S(18)), sfR);

                    int tagW = MeasureTextWidth(g, tagText, _fTiny) + S(18);
                    int tagH = S(22);
                    Rectangle tagR = new Rectangle(w - pad - tagW, pad + S(56), tagW, tagH);
                    using (GraphicsPath tp = AppleCornerGeometry.CreateContinuousRoundRectPath(tagR, tagH / 2))
                    {
                        using (Brush tb = new SolidBrush(bannerDark ? Color.FromArgb(60, 0, 0, 0) : Color.FromArgb(175, 255, 255, 255)))
                            g.FillPath(tb, tp);
                        using (Pen tpen = new Pen(bannerDark ? Color.FromArgb(115, 255, 255, 255) : Color.FromArgb(55, 0, 0, 0), 1f))
                            g.DrawPath(tpen, tp);
                    }
                    using (var sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    using (Brush tf = new SolidBrush(metaFg))
                        g.DrawString(tagText, _fTiny, tf, tagR, sfC);
                }
            }
            return bmp;
        }

        private static Bitmap BuildWallpaperSliceBitmap(LiquidGlassOpticalEngine.OpticalSurface surf, int dstW, int dstH)
        {
            if (surf == null || surf.SharpBgr == null || surf.Width <= 0 || surf.Height <= 0) return null;
            try
            {
                var src = new Bitmap(surf.Width, surf.Height, PixelFormat.Format24bppRgb);
                var bd = src.LockBits(new Rectangle(0, 0, surf.Width, surf.Height), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                try
                {
                    int rowBytes = surf.Width * 3;
                    for (int y = 0; y < surf.Height; y++)
                        Marshal.Copy(surf.SharpBgr, y * rowBytes, IntPtr.Add(bd.Scan0, y * bd.Stride), rowBytes);
                }
                finally { src.UnlockBits(bd); }

                var crop = new Bitmap(dstW, dstH, PixelFormat.Format32bppPArgb);
                using (var cg = Graphics.FromImage(crop))
                {
                    cg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    float scale = Math.Max((float)dstW / src.Width, (float)dstH / src.Height);
                    int sw = (int)Math.Round(src.Width * scale);
                    int sh = (int)Math.Round(src.Height * scale);
                    cg.DrawImage(src, (dstW - sw) / 2, (dstH - sh) / 2, sw, sh);
                }
                src.Dispose();
                return crop;
            }
            catch { return null; }
        }

        private void DrawMiniPreviewCard(Graphics g, LiquidGlassOpticalEngine.OpticalSurface opt, Rectangle r, FenceTheme theme, int opacityPct, bool isWidget)
        {
            int cr = Math.Max(2, Math.Min(S(11), theme.GetCornerRadius(_dpi)));
            int hdrH = S(24);
            Rectangle faceR = theme.StyleKind == CardStyleKind.NeoBrutalism
                ? new Rectangle(r.X, r.Y, r.Width - S(3), r.Height - S(3))
                : r;

            if (theme.StyleKind == CardStyleKind.NeoBrutalism)
            {
                Rectangle shR = new Rectangle(faceR.X + S(3), faceR.Y + S(3), faceR.Width, faceR.Height);
                using (GraphicsPath sp = AppleCornerGeometry.CreateContinuousRoundRectPath(shR, cr))
                using (Brush sb = new SolidBrush(theme.Id == "brutal_cream" ? Color.FromArgb(230, 24, 24, 28) : Color.FromArgb(185, theme.AccentColor)))
                    g.FillPath(sb, sp);
            }

            using (GraphicsPath cardPath = AppleCornerGeometry.CreateContinuousRoundRectPath(faceR, cr))
            {
                GraphicsState st = g.Save();
                g.SetClip(cardPath, CombineMode.Intersect);
                if (opacityPct > 0 && opt != null)
                {
                    using (var slice = LiquidGlassOpticalEngine.RenderCardSlice(opt, faceR, new Rectangle(0, 0, faceR.Width, faceR.Height), cr, theme, opacityPct, _dpi, false, false))
                    {
                        if (slice != null)
                            g.DrawImageUnscaled(slice, faceR.X, faceR.Y);
                    }
                    // Header subtle tint band
                    using (var hdrSlice = LiquidGlassOpticalEngine.RenderCardSlice(opt, faceR, new Rectangle(0, 0, faceR.Width, hdrH), cr, theme, opacityPct, _dpi, true, false))
                    {
                        if (hdrSlice != null)
                            g.DrawImageUnscaled(hdrSlice, faceR.X, faceR.Y);
                    }
                }
                if (theme.Id == "sharp_bauhaus")
                {
                    using (Brush ab = new SolidBrush(theme.AccentColor))
                        g.FillRectangle(ab, faceR.X, faceR.Y, faceR.Width, S(3));
                }
                using (Pen divP = new Pen(Color.FromArgb(Math.Max(45, (int)theme.DividerColor.A), theme.DividerColor), 1f))
                    g.DrawLine(divP, faceR.X + S(6), faceR.Y + hdrH, faceR.Right - S(6), faceR.Y + hdrH);

                // Adaptive readable text color for glass/light/dark cards
                bool unusedSh, unusedHl;
                Color hdrFg = theme.StyleKind == CardStyleKind.LiquidGlass && opt != null
                    ? LiquidGlassOpticalEngine.ResolveGlassReadableTextColor(opt, new Rectangle(faceR.X, faceR.Y, faceR.Width, hdrH), theme, opacityPct, true, out unusedSh, out unusedHl)
                    : theme.TextColor;
                Color bodyFg = theme.StyleKind == CardStyleKind.LiquidGlass && opt != null
                    ? LiquidGlassOpticalEngine.ResolveGlassReadableTextColor(opt, new Rectangle(faceR.X, faceR.Y + hdrH, faceR.Width, faceR.Height - hdrH), theme, opacityPct, false, out unusedSh, out unusedHl)
                    : theme.EffectiveBodyTextColor;

                using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
                using (Brush hb = new SolidBrush(hdrFg))
                    g.DrawString(isWidget ? "今日待办" : "工作文档", _fSmall, hb, new RectangleF(faceR.X + S(10), faceR.Y, faceR.Width - S(28), hdrH), sf);

                if (!isWidget)
                {
                    // 3 colorful miniature desktop icons
                    Color[] cols = new[] { Color.FromArgb(245, 250, 255), Color.FromArgb(251, 191, 36), Color.FromArgb(52, 211, 153) };
                    string[] names = new[] { "方案", "资料", "报表" };
                    int iconSz = S(22);
                    int iy = faceR.Y + hdrH + S(10);
                    int step = Math.Max(S(46), (faceR.Width - S(24)) / 3);
                    for (int k = 0; k < 3; k++)
                    {
                        int cx = faceR.X + S(16) + k * step + iconSz / 2;
                        Rectangle ir = new Rectangle(cx - iconSz / 2, iy, iconSz, iconSz);
                        using (GraphicsPath ip = AppleCornerGeometry.CreateContinuousRoundRectPath(ir, S(5)))
                        using (Brush ib = new SolidBrush(cols[k]))
                            g.FillPath(ib, ip);
                        using (var sfC = new StringFormat { Alignment = StringAlignment.Center })
                        using (Brush tb = new SolidBrush(bodyFg))
                            g.DrawString(names[k], _fTiny, tb, new RectangleF(cx - S(22), ir.Bottom + S(3), S(44), S(15)), sfC);
                    }
                }
                else
                {
                    // 2 miniature todo lines with accent checkmark
                    int ty = faceR.Y + hdrH + S(9);
                    Rectangle cb1 = new Rectangle(faceR.X + S(10), ty + S(2), S(11), S(11));
                    using (GraphicsPath cp = AppleCornerGeometry.CreateContinuousRoundRectPath(cb1, S(3)))
                    using (Brush ab = new SolidBrush(theme.AccentColor))
                        g.FillPath(ab, cp);
                    using (Brush tb = new SolidBrush(Color.FromArgb(180, bodyFg)))
                        g.DrawString("确认界面配色方案", _fTiny, tb, cb1.Right + S(6), ty);

                    int ty2 = ty + S(20);
                    Rectangle cb2 = new Rectangle(faceR.X + S(10), ty2 + S(2), S(11), S(11));
                    using (GraphicsPath cp = AppleCornerGeometry.CreateContinuousRoundRectPath(cb2, S(3)))
                    using (Pen ap = new Pen(theme.AccentColor, 1.3f))
                        g.DrawPath(ap, cp);
                    using (Brush tb = new SolidBrush(bodyFg))
                        g.DrawString("整理多屏桌面布局", _fTiny, tb, cb2.Right + S(6), ty2);
                }
                g.Restore(st);

                float rimW = theme.StyleKind == CardStyleKind.NeoBrutalism ? Sf(1.6f) : Sf(1.1f);
                Color rimCol = theme.StyleKind == CardStyleKind.NeoBrutalism ? theme.RimTopLeft : Color.FromArgb(Math.Max(110, (int)theme.RimTopLeft.A), theme.RimTopLeft);
                using (Pen rp = new Pen(rimCol, rimW))
                    g.DrawPath(rp, cardPath);

                if (theme.Id == "sharp_blueprint")
                {
                    int arm = S(7);
                    using (Pen bp = new Pen(theme.AccentColor, Sf(1.6f)))
                    {
                        g.DrawLines(bp, new[] { new Point(faceR.Left, faceR.Top + arm), new Point(faceR.Left, faceR.Top), new Point(faceR.Left + arm, faceR.Top) });
                        g.DrawLines(bp, new[] { new Point(faceR.Right - arm, faceR.Top), new Point(faceR.Right, faceR.Top), new Point(faceR.Right, faceR.Top + arm) });
                        g.DrawLines(bp, new[] { new Point(faceR.Left, faceR.Bottom - arm), new Point(faceR.Left, faceR.Bottom), new Point(faceR.Left + arm, faceR.Bottom) });
                        g.DrawLines(bp, new[] { new Point(faceR.Right - arm, faceR.Bottom), new Point(faceR.Right, faceR.Bottom), new Point(faceR.Right, faceR.Bottom - arm) });
                    }
                }
            }
        }

        private void DrawStyleGalleryTile(Graphics g, Rectangle r, string themeId, string shortName, bool selected, UiPalette pal)
        {
            string hid = "style_" + themeId;
            bool hov = _hoverId == hid;
            AddHit(hid, r, () => _manager.ApplyThemeToAll(themeId));

            using (GraphicsPath cardP = AppleCornerGeometry.CreateContinuousRoundRectPath(r, S(8)))
            {
                using (Brush bg = new SolidBrush(selected || hov ? pal.CardBgHover : pal.CardBg))
                    g.FillPath(bg, cardP);
                using (Pen bp = new Pen(selected ? pal.Accent : (hov ? pal.ControlBottomBorder : pal.CardBorder), selected ? Sf(1.8f) : 1f))
                    g.DrawPath(bp, cardP);
            }

            Rectangle thumb = new Rectangle(r.X + S(5), r.Y + S(5), r.Width - S(10), S(42));
            var th = FenceTheme.Resolve(themeId, _manager.GetGlobalAccentSetting());
            bool isGlassFamily = th.StyleKind == CardStyleKind.LiquidGlass || th.StyleKind == CardStyleKind.Win11Acrylic;

            using (GraphicsPath tp = AppleCornerGeometry.CreateContinuousRoundRectPath(thumb, S(6)))
            {
                GraphicsState st = g.Save();
                g.SetClip(tp, CombineMode.Intersect);

                // Calm, low-chroma studio mat (ZERO loud electric-blue wall!):
                // Glass styles sit over a quiet dove-slate tonal surface so translucency & colorways read cleanly;
                // tactile/graphic opaque styles sit over a serene gallery mat so material & silhouette take center stage.
                Color matTop, matBot;
                if (isGlassFamily)
                {
                    matTop = pal.Light ? Color.FromArgb(214, 220, 229) : Color.FromArgb(50, 56, 68);
                    matBot = pal.Light ? Color.FromArgb(196, 204, 216) : Color.FromArgb(36, 41, 52);
                }
                else
                {
                    matTop = pal.Light ? Color.FromArgb(234, 237, 242) : Color.FromArgb(42, 46, 54);
                    matBot = pal.Light ? Color.FromArgb(225, 229, 236) : Color.FromArgb(34, 38, 46);
                }
                using (LinearGradientBrush mat = new LinearGradientBrush(thumb, matTop, matBot, 135f))
                    g.FillRectangle(mat, thumb);

                if (isGlassFamily)
                {
                    // Whisper-soft neutral light contour behind glass tiles so optical refraction & tint read effortlessly
                    using (Brush softHi = new SolidBrush(Color.FromArgb(pal.Light ? 86 : 26, 255, 255, 255)))
                        g.FillEllipse(softHi, thumb.X - thumb.Width / 5, thumb.Y - S(12), (int)(thumb.Width * 0.72f), (int)(thumb.Height * 1.15f));
                    using (Brush softLo = new SolidBrush(Color.FromArgb(pal.Light ? 24 : 38, 15, 23, 42)))
                        g.FillEllipse(softLo, thumb.X + (int)(thumb.Width * 0.42f), thumb.Y + S(6), (int)(thumb.Width * 0.68f), (int)(thumb.Height * 1.15f));
                }

                // Make the miniature card material itself the visual hero (~84% x 76% of the studio mat)
                int miniW = (int)(thumb.Width * 0.84f);
                int miniH = S(31);
                Rectangle mr = new Rectangle(thumb.X + (thumb.Width - miniW) / 2, thumb.Y + (thumb.Height - miniH) / 2, miniW, miniH);
                int mcr = Math.Max(1, Math.Min(S(7), (int)Math.Round(th.CornerRadiusDip * 0.7f)));

                if (th.StyleKind == CardStyleKind.NeoBrutalism)
                {
                    Rectangle sh = new Rectangle(mr.X + S(2), mr.Y + S(2), mr.Width, mr.Height);
                    using (GraphicsPath shp = AppleCornerGeometry.CreateContinuousRoundRectPath(sh, mcr))
                    using (Brush shb = new SolidBrush(themeId == "brutal_cream" ? Color.FromArgb(225, 24, 24, 28) : Color.FromArgb(185, th.AccentColor)))
                        g.FillPath(shb, shp);
                }
                else
                {
                    // Delicate ambient shadow lifts light glass/paper cards cleanly off the studio mat
                    Rectangle sh = new Rectangle(mr.X, mr.Y + S(1), mr.Width, mr.Height);
                    using (GraphicsPath shp = AppleCornerGeometry.CreateContinuousRoundRectPath(sh, mcr))
                    using (Brush shb = new SolidBrush(Color.FromArgb(pal.Light ? 24 : 52, 0, 0, 0)))
                        g.FillPath(shb, shp);
                }

                using (GraphicsPath mp = AppleCornerGeometry.CreateContinuousRoundRectPath(mr, mcr))
                {
                    Color bodyCol, hdrCol, rimCol, inkCol;
                    ResolveGalleryMiniColors(themeId, th, out bodyCol, out hdrCol, out rimCol, out inkCol);

                    using (Brush mb = new SolidBrush(bodyCol))
                        g.FillPath(mb, mp);

                    GraphicsState hst = g.Save();
                    g.SetClip(mp, CombineMode.Intersect);
                    int mhh = S(10);

                    if (themeId == "acrylic_auto")
                    {
                        // Diagonal 50/50 Light & Dark split so "Auto (Light/Dark)" is instantly clear
                        using (Brush hb = new SolidBrush(Color.FromArgb(245, 250, 252, 255)))
                            g.FillRectangle(hb, mr.X, mr.Y, mr.Width, mhh);
                        using (GraphicsPath darkTri = new GraphicsPath())
                        {
                            darkTri.AddPolygon(new[]
                            {
                                new Point(mr.Right, mr.Top),
                                new Point(mr.Right, mr.Bottom),
                                new Point(mr.Left + mr.Width / 3, mr.Bottom),
                                new Point(mr.Left + (int)(mr.Width * 0.62f), mr.Top)
                            });
                            using (Brush db = new SolidBrush(Color.FromArgb(228, 38, 42, 50)))
                                g.FillPath(db, darkTri);
                        }
                    }
                    else
                    {
                        using (Brush hb = new SolidBrush(hdrCol))
                            g.FillRectangle(hb, mr.X, mr.Y, mr.Width, mhh);
                        using (Pen div = new Pen(Color.FromArgb(Math.Max(34, (int)th.DividerColor.A / 2), th.DividerColor), 1f))
                            g.DrawLine(div, mr.X + S(4), mr.Y + mhh, mr.Right - S(4), mr.Y + mhh);
                    }

                    // Miniature UI skeleton inside each swatch (tiny title bar + 3 subtle icon dots) for instant realism
                    if (themeId != "acrylic_auto")
                    {
                        using (Brush tb = new SolidBrush(Color.FromArgb(140, inkCol)))
                            g.FillRectangle(tb, mr.X + S(6), mr.Y + S(4), S(20), S(2));
                        int dotSz = S(5);
                        int dotY = mr.Y + mhh + S(7);
                        using (Brush db = new SolidBrush(Color.FromArgb(62, inkCol)))
                        {
                            for (int d = 0; d < 3; d++)
                                g.FillRectangle(db, mr.X + S(7) + d * S(10), dotY, dotSz, dotSz);
                        }
                    }

                    if (th.StyleKind == CardStyleKind.LiquidGlass)
                    {
                        using (LinearGradientBrush sheen = new LinearGradientBrush(mr, Color.FromArgb(88, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 32f))
                            g.FillRectangle(sheen, mr);
                    }
                    else if (themeId == "paper_warm")
                    {
                        using (Pen rule = new Pen(Color.FromArgb(110, 180, 146, 112), 1f))
                            g.DrawLine(rule, mr.X + S(4), mr.Y + mhh + S(2), mr.Right - S(4), mr.Y + mhh + S(2));
                    }
                    else if (themeId == "sharp_bauhaus")
                    {
                        using (Brush ab = new SolidBrush(th.AccentColor))
                            g.FillRectangle(ab, mr.X, mr.Y, mr.Width, S(2));
                    }
                    else if (themeId == "sharp_blueprint")
                    {
                        int arm = S(5);
                        using (Pen bp = new Pen(th.AccentColor, Sf(1.4f)))
                        {
                            g.DrawLines(bp, new[] { new Point(mr.Left, mr.Top + arm), new Point(mr.Left, mr.Top), new Point(mr.Left + arm, mr.Top) });
                            g.DrawLines(bp, new[] { new Point(mr.Right - arm, mr.Top), new Point(mr.Right, mr.Top), new Point(mr.Right, mr.Top + arm) });
                            g.DrawLines(bp, new[] { new Point(mr.Left, mr.Bottom - arm), new Point(mr.Left, mr.Bottom), new Point(mr.Left + arm, mr.Bottom) });
                            g.DrawLines(bp, new[] { new Point(mr.Right - arm, mr.Bottom), new Point(mr.Right, mr.Bottom), new Point(mr.Right, mr.Bottom - arm) });
                        }
                    }
                    g.Restore(hst);

                    using (Pen mpen = new Pen(rimCol, th.StyleKind == CardStyleKind.NeoBrutalism ? 1.5f : 1f))
                        g.DrawPath(mpen, mp);
                }

                using (Pen matBorder = new Pen(pal.Light ? Color.FromArgb(18, 0, 0, 0) : Color.FromArgb(22, 255, 255, 255), 1f))
                    g.DrawPath(matBorder, tp);
                g.Restore(st);
            }

            if (selected)
            {
                int dot = S(16);
                Rectangle dr = new Rectangle(thumb.Right - dot - S(3), thumb.Top + S(3), dot, dot);
                using (Brush db = new SolidBrush(pal.Accent))
                    g.FillEllipse(db, dr);
                using (var sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                using (Brush cb = new SolidBrush(pal.AccentFg))
                    g.DrawString("\uE73E", _fGlyph10Bold, cb, dr, sfC);
            }

            int labelY = thumb.Bottom + S(3);
            int recPct = FenceTheme.GetRecommendedTransparencyPercent(themeId);
            using (var sfL = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            using (Brush tb = new SolidBrush(selected ? pal.Accent : pal.TextPrimary))
                g.DrawString(shortName, _fSmall, tb, new RectangleF(r.X + S(7), labelY, r.Width - S(42), S(20)), sfL);
            using (var sfR = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center })
            using (Brush pb = new SolidBrush(pal.TextMuted))
                g.DrawString(recPct + "%", _fTiny, pb, new RectangleF(r.Right - S(36), labelY, S(29), S(20)), sfR);
        }

        private static void ResolveGalleryMiniColors(string themeId, FenceTheme th, out Color bodyCol, out Color hdrCol, out Color rimCol, out Color inkCol)
        {
            bodyCol = th.BodyGlaze;
            hdrCol = th.HeaderGlaze;
            rimCol = th.RimTopLeft;
            inkCol = th.EffectiveBodyTextColor;
            switch (themeId)
            {
                case "liquid_clear":
                    bodyCol = Color.FromArgb(182, 248, 251, 255);
                    hdrCol = Color.FromArgb(218, 255, 255, 255);
                    rimCol = Color.FromArgb(215, 255, 255, 255);
                    inkCol = Color.FromArgb(62, 74, 92);
                    break;
                case "liquid_obsidian":
                    bodyCol = Color.FromArgb(212, 24, 30, 42);
                    hdrCol = Color.FromArgb(228, 36, 44, 60);
                    rimCol = Color.FromArgb(150, 148, 168, 200);
                    inkCol = Color.FromArgb(226, 234, 248);
                    break;
                case "liquid_aqua":
                    bodyCol = Color.FromArgb(178, 152, 212, 250);
                    hdrCol = Color.FromArgb(204, 186, 228, 255);
                    rimCol = Color.FromArgb(205, 215, 240, 255);
                    inkCol = Color.FromArgb(22, 68, 114);
                    break;
                case "liquid_champagne":
                    bodyCol = Color.FromArgb(190, 248, 226, 188);
                    hdrCol = Color.FromArgb(214, 254, 238, 208);
                    rimCol = Color.FromArgb(210, 238, 206, 156);
                    inkCol = Color.FromArgb(104, 72, 34);
                    break;
                case "liquid_rose":
                    bodyCol = Color.FromArgb(186, 248, 204, 224);
                    hdrCol = Color.FromArgb(212, 255, 222, 236);
                    rimCol = Color.FromArgb(210, 242, 188, 214);
                    inkCol = Color.FromArgb(118, 48, 82);
                    break;
                case "liquid_emerald":
                    bodyCol = Color.FromArgb(182, 156, 228, 204);
                    hdrCol = Color.FromArgb(206, 188, 242, 224);
                    rimCol = Color.FromArgb(205, 190, 244, 226);
                    inkCol = Color.FromArgb(22, 92, 72);
                    break;
                case "acrylic_light":
                    bodyCol = Color.FromArgb(228, 247, 249, 252);
                    hdrCol = Color.FromArgb(242, 252, 253, 255);
                    rimCol = Color.FromArgb(150, 178, 186, 198);
                    inkCol = Color.FromArgb(46, 52, 64);
                    break;
                case "acrylic_dark":
                    bodyCol = Color.FromArgb(224, 42, 46, 54);
                    hdrCol = Color.FromArgb(236, 54, 58, 68);
                    rimCol = Color.FromArgb(140, 118, 126, 140);
                    inkCol = Color.FromArgb(230, 235, 244);
                    break;
                case "acrylic_auto":
                    bodyCol = Color.FromArgb(235, 246, 249, 253);
                    hdrCol = Color.FromArgb(245, 252, 254, 255);
                    rimCol = Color.FromArgb(155, 148, 158, 174);
                    break;
            }
        }

        private static string GetCategoryNameForTheme(string themeId)
        {
            foreach (var grp in FenceTheme.StyleCatalog)
            {
                if (FenceTheme.ThemeMatchesGroup(themeId, grp))
                    return grp.Name;
            }
            return "液态玻璃";
        }

        // =========================================================================
        // Tab 2: 卡片管理 (Quick Create + Active Cards List + Parked Shelter)
        // =========================================================================
        private int DrawCardsTab(Graphics g, int x, int y, int w, UiPalette pal)
        {
            y = DrawPageHeader(g, x, y, w, "卡片管理", null, pal);

            y = DrawSectionHeader(g, x, y, "快捷新建", pal);
            var createItems = new List<Tuple<string, string, string, bool, Action>>
            {
                Tuple.Create("cr_region", "\uE7A8", "框选分区", true, (Action)(() =>
                {
                    WindowState = FormWindowState.Minimized;
                    BeginInvoke((Action)(() => _manager.StartRegionDrawNewFence()));
                })),
                Tuple.Create("cr_blank", "\uE710", "空白分区", false, (Action)(() =>
                {
                    _manager.CreateNewFence();
                    ShowStatusToast("已新建空白分区");
                }))
            };
            foreach (var wi in CardKinds.WidgetCatalog)
            {
                string kind = wi.Kind;
                string label = wi.DefaultTitle;
                createItems.Add(Tuple.Create("cr_w_" + kind, wi.FluentGlyph, label, false, (Action)(() =>
                {
                    _manager.CreateWidgetCard(kind);
                    ShowStatusToast("已新建「" + label + "」卡片");
                })));
            }

            int cols = 4;
            int gap = S(7);
            int chipW = (w - gap * (cols - 1)) / cols;
            int chipH = S(34);
            for (int i = 0; i < createItems.Count; i++)
            {
                int col = i % cols;
                int row = i / cols;
                Rectangle cr = new Rectangle(x + col * (chipW + gap), y + row * (chipH + gap), chipW, chipH);
                var it = createItems[i];
                DrawActionButton(g, cr, it.Item1, it.Item2, it.Item3, it.Item4, false, it.Item5, pal);
            }
            int chipRows = (createItems.Count + cols - 1) / cols;
            y += chipRows * chipH + Math.Max(0, chipRows - 1) * gap + S(14);

            var allFences = _manager.Config != null && _manager.Config.Fences != null ? _manager.Config.Fences : new List<FenceConfig>();
            var activeCards = DisplayProfileManager.GetActiveFences(allFences);
            var parkedCards = DisplayProfileManager.GetParkedFences(allFences);

            y = DrawSectionHeader(g, x, y, string.Format("当前桌面上的卡片（{0}）", activeCards.Count), pal);

            if (activeCards.Count == 0)
            {
                Rectangle emptyR = new Rectangle(x, y, w, S(54));
                DrawElevatedCardBox(g, emptyR, false, pal);
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                using (Brush tb = new SolidBrush(pal.TextSecondary))
                    g.DrawString("当前桌面还没有分区或功能卡片，可点击上方按钮立即创建", _fBody, tb, emptyR, sf);
                y += emptyR.Height + S(12);
            }
            else
            {
                int rowH = S(52);
                Rectangle listBox = new Rectangle(x, y, w, activeCards.Count * rowH);
                DrawElevatedCardBox(g, listBox, false, pal);

                for (int i = 0; i < activeCards.Count; i++)
                {
                    var fc = activeCards[i];
                    string fid = fc.Id;
                    int ry = y + i * rowH;
                    if (i > 0)
                    {
                        using (Pen dp = new Pen(pal.Divider, 1f))
                            g.DrawLine(dp, x + S(14), ry, x + w - S(14), ry);
                    }

                    string glyph = fc.IsWidgetCard ? CardKinds.GetMenuGlyph(fc.CardKind) : "\uF0E2";
                    string title = string.IsNullOrWhiteSpace(fc.Title)
                        ? (fc.IsWidgetCard ? CardKinds.GetDefaultTitle(fc.CardKind) : "未命名分区")
                        : fc.Title;
                    string sub = DescribeCardSubtitle(fc);

                    int icoSz = S(30);
                    Rectangle icoR = new Rectangle(x + S(14), ry + (rowH - icoSz) / 2, icoSz, icoSz);
                    using (GraphicsPath ip = AppleCornerGeometry.CreateContinuousRoundRectPath(icoR, S(6)))
                    using (Brush ib = new SolidBrush(fc.IsWidgetCard
                        ? (pal.Light ? Color.FromArgb(14, 0, 0, 0) : Color.FromArgb(20, 255, 255, 255))
                        : pal.AccentSoft))
                        g.FillPath(ib, ip);
                    using (var sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    using (Brush gb = new SolidBrush(fc.IsWidgetCard ? pal.TextSecondary : pal.Accent))
                        g.DrawString(glyph, _fGlyph14, gb, icoR, sfC);

                    int btnH = S(26);
                    int btnY = ry + (rowH - btnH) / 2;
                    int delW = S(48);
                    int renW = S(58);
                    int locW = S(48);
                    int bGap = S(5);
                    Rectangle delR = new Rectangle(x + w - S(14) - delW, btnY, delW, btnH);
                    Rectangle renR = new Rectangle(delR.Left - bGap - renW, btnY, renW, btnH);
                    Rectangle locR = new Rectangle(renR.Left - bGap - locW, btnY, locW, btnH);

                    int textX = icoR.Right + S(12);
                    int textW = Math.Max(S(80), locR.Left - textX - S(10));
                    using (var sfL = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                    {
                        using (Brush tb = new SolidBrush(pal.TextPrimary))
                            g.DrawString(title, _fCardTitle, tb, new RectangleF(textX, ry + S(8), textW, S(18)), sfL);
                        using (Brush sb = new SolidBrush(pal.TextSecondary))
                            g.DrawString(sub, _fTiny, sb, new RectangleF(textX, ry + S(28), textW, S(16)), sfL);
                    }

                    Rectangle titleRectForRename = new Rectangle(textX, ry + S(10), Math.Min(S(210), Math.Max(S(140), textW)), S(30));
                    DrawCompactPillButton(g, locR, "card_loc_" + i, "定位", false, () =>
                    {
                        _manager.LocateFenceOnDesktop(fid);
                        ShowStatusToast("已在桌面上高亮定位「" + title + "」");
                    }, pal);
                    DrawCompactPillButton(g, renR, "card_ren_" + i, "重命名", false, () => BeginInlineCardRename(fid, title, titleRectForRename), pal);
                    DrawCompactPillButton(g, delR, "card_del_" + i, "移除", true, () => _manager.RequestDeleteFenceFromUi(fid), pal);
                }
                y += listBox.Height + S(12);
            }

            // Parked Cards Shelter
            if (parkedCards.Count > 0)
            {
                y = DrawSectionHeader(g, x, y, string.Format("小屏暂存区（{0}）", parkedCards.Count), pal);
                int pRowH = S(48);
                Rectangle shBox = new Rectangle(x, y, w, parkedCards.Count * pRowH);
                using (GraphicsPath sp = AppleCornerGeometry.CreateContinuousRoundRectPath(shBox, S(8)))
                {
                    using (Brush sb = new SolidBrush(pal.AmberBg)) g.FillPath(sb, sp);
                    using (Pen spn = new Pen(pal.AmberBorder, 1f)) g.DrawPath(spn, sp);
                }
                for (int i = 0; i < parkedCards.Count; i++)
                {
                    var pc = parkedCards[i];
                    string pid = pc.Id;
                    int py = y + i * pRowH;
                    string pTitle = string.IsNullOrWhiteSpace(pc.Title)
                        ? (pc.IsWidgetCard ? CardKinds.GetDefaultTitle(pc.CardKind) : "未命名分区")
                        : pc.Title;
                    Rectangle resR = new Rectangle(x + w - S(14) - S(72), py + (pRowH - S(26)) / 2, S(72), S(26));
                    using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                    using (Brush tb = new SolidBrush(pal.AmberFg))
                        g.DrawString("「" + pTitle + "」已安全暂存，切回大屏自动恢复", _fSmall, tb, new RectangleF(x + S(14), py, resR.Left - x - S(24), pRowH), sf);
                    DrawCompactPillButton(g, resR, "park_res_" + i, "立即恢复", false, () =>
                    {
                        if (!_manager.RestoreParkedFence(pid))
                            ShowStatusToast("当前屏幕空间不足，请先尝试「紧凑整理」");
                    }, pal);
                }
                y += shBox.Height + S(10);
            }
            else
            {
                Rectangle calmR = new Rectangle(x, y, w, S(42));
                DrawElevatedCardBox(g, calmR, false, pal);
                using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
                using (Brush tb = new SolidBrush(pal.TextSecondary))
                    g.DrawString("小屏暂存区：所有卡片均已正常显示在当前桌面", _fSmall, tb, new RectangleF(calmR.X + S(14), calmR.Y, calmR.Width - S(28), calmR.Height), sf);
                y += calmR.Height + S(8);
            }

            return y;
        }

        private static string DescribeCardSubtitle(FenceConfig fc)
        {
            string dim = string.Format("{0}×{1} 格", fc.OuterCols, fc.OuterRows);
            if (!fc.IsWidgetCard)
                return string.Format("图标分区 · {0} 个图标 · {1}", fc.MemberIconIds != null ? fc.MemberIconIds.Count : 0, dim);
            string kindTitle = CardKinds.GetDefaultTitle(fc.CardKind);
            if (fc.CardKind == CardKinds.Todo && fc.WidgetData != null && fc.WidgetData.TodoItems != null)
            {
                int pending = fc.WidgetData.TodoItems.Count(t => t != null && !t.Done);
                return string.Format("{0}卡片 · {1} 项待办 · {2}", kindTitle, pending, dim);
            }
            return string.Format("{0}卡片 · {1}", kindTitle, dim);
        }

        // =========================================================================
        // Tab 3: 屏幕与备份 (Displays & Backup)
        // =========================================================================
        private int DrawDisplaysTab(Graphics g, int x, int y, int w, UiPalette pal)
        {
            y = DrawPageHeader(g, x, y, w, "屏幕与备份", null, pal);

            y = DrawSectionHeader(g, x, y, "当前屏幕拓扑", pal);
            int banH = S(68);
            Rectangle banR = new Rectangle(x, y, w, banH);
            using (GraphicsPath bp = AppleCornerGeometry.CreateContinuousRoundRectPath(banR, S(8)))
            {
                using (Brush bb = new SolidBrush(pal.AccentSoft)) g.FillPath(bb, bp);
                using (Pen bpen = new Pen(pal.AccentBorder, 1f)) g.DrawPath(bpen, bp);
            }

            // Mini monitor silhouette diagram (primary tinted with active accent color!)
            Screen[] screens = Screen.AllScreens;
            int monX = banR.X + S(16);
            int monBaseY = banR.Y + banH - S(18);
            int shownMons = Math.Min(3, Math.Max(1, screens.Length));
            for (int i = 0; i < shownMons; i++)
            {
                bool prim = screens.Length > i && screens[i].Primary;
                int mw = prim ? S(44) : S(34);
                int mh = prim ? S(30) : S(23);
                Rectangle mr = new Rectangle(monX, monBaseY - mh, mw, mh);
                using (GraphicsPath mp = AppleCornerGeometry.CreateContinuousRoundRectPath(mr, S(4)))
                using (Brush mb = new SolidBrush(prim ? pal.Accent : Color.FromArgb(140, pal.TextSecondary)))
                    g.FillPath(mb, mp);
                using (var sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                using (Brush tb = new SolidBrush(prim ? pal.AccentFg : Color.White))
                    g.DrawString((i + 1).ToString(), _fTiny, tb, mr, sfC);
                monX += mw + S(5);
            }

            int infoX = monX + S(10);
            int infoW = Math.Max(S(140), banR.Right - infoX - S(14));
            using (var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            {
                using (Brush tb = new SolidBrush(pal.TextPrimary))
                    g.DrawString("已自动匹配当前屏幕专属布局方案", _fCardTitle, tb, new RectangleF(infoX, banR.Y + S(14), infoW, S(20)), sf);
                using (Brush sb = new SolidBrush(pal.TextSecondary))
                    g.DrawString(_manager.GetCurrentDisplaySummary(), _fCardDesc, sb, new RectangleF(infoX, banR.Y + S(36), infoW, S(18)), sf);
            }
            y += banH + S(8);

            int bGap = S(8);
            int halfW = (w - bGap) / 2;
            int actH = S(34);
            DrawActionButton(g, new Rectangle(x, y, halfW, actH), "disp_reapply", "\uE72C", "恢复当前屏幕布局", false, false, () =>
            {
                _manager.ReapplyCurrentDisplayProfile();
                ShowStatusToast("已按当前屏幕档案恢复布局");
            }, pal);
            DrawActionButton(g, new Rectangle(x + halfW + bGap, y, w - halfW - bGap, actH), "disp_compact", "\uE8A9", "紧凑整理全部卡片", false, false, () =>
            {
                _manager.CompactRelayoutCurrentScreen();
                ShowStatusToast("已完成卡片紧凑整理");
            }, pal);
            y += actH + S(14);

            // Saved Display Profiles List
            var profiles = (_manager.Config != null && _manager.Config.DisplayProfiles != null)
                ? _manager.Config.DisplayProfiles.Values
                    .OrderByDescending(p => string.Equals(p.Key, _manager.Config.ActiveProfileKey, StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(p => p.LastUsedUtcTicks)
                    .ToList()
                : new List<DisplayProfile>();

            y = DrawSectionHeader(g, x, y, string.Format("已保存的多屏布局档案（{0}）", profiles.Count), pal);
            if (profiles.Count == 0)
            {
                Rectangle ep = new Rectangle(x, y, w, S(46));
                DrawElevatedCardBox(g, ep, false, pal);
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                using (Brush tb = new SolidBrush(pal.TextSecondary))
                    g.DrawString("尚无已保存的多屏档案，首次调整布局后将自动记录", _fSmall, tb, ep, sf);
                y += ep.Height + S(12);
            }
            else
            {
                int rowH = S(50);
                Rectangle box = new Rectangle(x, y, w, profiles.Count * rowH);
                DrawElevatedCardBox(g, box, false, pal);
                for (int i = 0; i < profiles.Count; i++)
                {
                    var pr = profiles[i];
                    string pKey = pr.Key;
                    bool isCur = _manager.Config != null && string.Equals(pKey, _manager.Config.ActiveProfileKey, StringComparison.OrdinalIgnoreCase);
                    int ry = y + i * rowH;
                    if (i > 0)
                    {
                        using (Pen dp = new Pen(pal.Divider, 1f))
                            g.DrawLine(dp, x + S(14), ry, x + w - S(14), ry);
                    }
                    int icoSz = S(28);
                    Rectangle ir = new Rectangle(x + S(14), ry + (rowH - icoSz) / 2, icoSz, icoSz);
                    using (GraphicsPath ip = AppleCornerGeometry.CreateContinuousRoundRectPath(ir, S(6)))
                    using (Brush ib = new SolidBrush(isCur ? pal.AccentSoft : (pal.Light ? Color.FromArgb(14, 0, 0, 0) : Color.FromArgb(18, 255, 255, 255))))
                        g.FillPath(ib, ip);
                    using (var sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    using (Brush gb = new SolidBrush(isCur ? pal.Accent : pal.TextSecondary))
                        g.DrawString("\uE7F4", _fGlyph14, gb, ir, sfC);

                    int rightReserve = isCur ? S(84) : S(64);
                    int tx = ir.Right + S(12);
                    int tw = Math.Max(S(100), w - (tx - x) - rightReserve - S(14));
                    string title = string.IsNullOrWhiteSpace(pr.Label) ? pKey : pr.Label;
                    int fCnt = pr.Fences != null ? pr.Fences.Count : 0;
                    int parkedCnt = pr.Fences != null ? pr.Fences.Values.Count(v => v != null && v.Parked) : 0;
                    string sub = parkedCnt > 0
                        ? string.Format("记录 {0} 个卡片位置 · 暂存 {1} 个", fCnt, parkedCnt)
                        : string.Format("记录 {0} 个卡片位置与散落图标记忆", fCnt);

                    using (var sfL = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                    {
                        using (Brush tb = new SolidBrush(pal.TextPrimary))
                            g.DrawString(title, _fBody, tb, new RectangleF(tx, ry + S(8), tw, S(18)), sfL);
                        using (Brush sb = new SolidBrush(pal.TextSecondary))
                            g.DrawString(sub, _fTiny, sb, new RectangleF(tx, ry + S(27), tw, S(16)), sfL);
                    }

                    if (isCur)
                    {
                        Rectangle badge = new Rectangle(x + w - S(14) - S(70), ry + (rowH - S(22)) / 2, S(70), S(22));
                        using (GraphicsPath bp2 = AppleCornerGeometry.CreateContinuousRoundRectPath(badge, S(11)))
                        using (Brush bb2 = new SolidBrush(pal.AccentSoft))
                            g.FillPath(bb2, bp2);
                        using (var sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        using (Brush tb = new SolidBrush(pal.Accent))
                            g.DrawString("当前使用", _fTiny, tb, badge, sfC);
                    }
                    else
                    {
                        Rectangle delR = new Rectangle(x + w - S(14) - S(50), ry + (rowH - S(26)) / 2, S(50), S(26));
                        DrawCompactPillButton(g, delR, "prof_del_" + i, "清理", true, () =>
                        {
                            if (_manager.DeleteSavedDisplayProfile(pKey))
                                ShowStatusToast("已清理废弃屏幕档案");
                        }, pal);
                    }
                }
                y += box.Height + S(14);
            }

            // Config Backup & Migration Card
            y = DrawSectionHeader(g, x, y, "配置备份与迁移", pal);
            int bkH = S(104);
            Rectangle bkCard = new Rectangle(x, y, w, bkH);
            DrawElevatedCardBox(g, bkCard, false, pal);

            string cfgPath = AppConfig.GetConfigPath();
            string bakPath = AppConfig.GetBackupPath(cfgPath);
            string bakStatus = File.Exists(bakPath)
                ? string.Format("自动滚动备份已就绪（最近保存：{0:yyyy/MM/dd HH:mm}）", File.GetLastWriteTime(bakPath))
                : "自动滚动备份已启用（保存配置后自动生成 .bak.json）";

            using (var sfL = new StringFormat { Trimming = StringTrimming.EllipsisPath, FormatFlags = StringFormatFlags.NoWrap })
            {
                using (Brush tb = new SolidBrush(pal.TextPrimary))
                    g.DrawString(bakStatus, _fCardTitle, tb, new RectangleF(bkCard.X + S(16), bkCard.Y + S(12), bkCard.Width - S(32), S(20)), sfL);
                using (Brush sb = new SolidBrush(pal.TextSecondary))
                    g.DrawString("配置文件：" + cfgPath, _fTiny, sb, new RectangleF(bkCard.X + S(16), bkCard.Y + S(34), bkCard.Width - S(32), S(16)), sfL);
            }

            int bkBtnY = bkCard.Y + S(58);
            int bkBtnH = S(32);
            int bkW = (bkCard.Width - S(32) - S(8) * 2) / 3;
            DrawActionButton(g, new Rectangle(bkCard.X + S(16), bkBtnY, bkW, bkBtnH), "cfg_export", "\uEDE1", "导出备份…", true, false, HandleExportBackup, pal);
            DrawActionButton(g, new Rectangle(bkCard.X + S(16) + bkW + S(8), bkBtnY, bkW, bkBtnH), "cfg_import", "\uE8B5", "导入恢复…", false, false, HandleImportBackup, pal);
            DrawActionButton(g, new Rectangle(bkCard.X + S(16) + (bkW + S(8)) * 2, bkBtnY, bkCard.Width - S(32) - (bkW + S(8)) * 2, bkBtnH), "cfg_dir", "\uE838", "打开配置目录", false, false, () => _manager.OpenConfigFolderPublic(), pal);

            y += bkH + S(8);
            return y;
        }

        // =========================================================================
        // Tab 4: 关于 (About)
        // =========================================================================
        private int DrawAboutTab(Graphics g, int x, int y, int w, UiPalette pal)
        {
            y = DrawPageHeader(g, x, y, w, "关于", null, pal);

            int heroH = S(90);
            Rectangle hero = new Rectangle(x, y, w, heroH);
            DrawElevatedCardBox(g, hero, false, pal);

            int icoSz = S(48);
            Rectangle icoR = new Rectangle(hero.X + S(18), hero.Y + (heroH - icoSz) / 2, icoSz, icoSz);
            DrawBrandTileIcon(g, icoR, pal.Accent);

            int tx = icoR.Right + S(16);
            using (Brush tb = new SolidBrush(pal.TextPrimary))
                g.DrawString("DeskFences", _fPageTitle, tb, tx, hero.Y + S(16));
            string verBadge = "v" + FenceManager.GetAppVersion() + " · 64 位原生";
            int nameW = MeasureTextWidth(g, "DeskFences", _fPageTitle);
            int badgeW = MeasureTextWidth(g, verBadge, _fTiny) + S(16);
            Rectangle vr = new Rectangle(tx + nameW + S(10), hero.Y + S(21), badgeW, S(20));
            using (GraphicsPath vp = AppleCornerGeometry.CreateContinuousRoundRectPath(vr, S(10)))
            using (Brush vb = new SolidBrush(pal.AccentSoft))
                g.FillPath(vb, vp);
            using (var sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (Brush tb = new SolidBrush(pal.Accent))
                g.DrawString(verBadge, _fTiny, tb, vr, sfC);

            using (Brush sb = new SolidBrush(pal.TextSecondary))
                g.DrawString("Windows 11 轻量原生桌面分区与功能卡片工具", _fBody, sb, tx, hero.Y + S(50));
            y += heroH + S(12);

            // Runtime Summary Card
            var allFences = _manager.Config != null && _manager.Config.Fences != null ? _manager.Config.Fences : new List<FenceConfig>();
            int activeCnt = DisplayProfileManager.GetActiveFences(allFences).Count;
            int parkedCnt = DisplayProfileManager.GetParkedFences(allFences).Count;
            int memberCnt = allFences.Where(f => !f.IsWidgetCard && f.MemberIconIds != null).Sum(f => f.MemberIconIds.Count);

            y = DrawSectionHeader(g, x, y, "运行概况", pal);
            int sumH = S(108);
            Rectangle sumCard = new Rectangle(x, y, w, sumH);
            DrawElevatedCardBox(g, sumCard, false, pal);

            string[] rows = new[]
            {
                string.Format("桌面卡片：{0} 个显示中{1}，共整理 {2} 个桌面图标", activeCnt, parkedCnt > 0 ? string.Format("（{0} 个暂存）", parkedCnt) : "", memberCnt),
                string.Format("当前外观：{0} · 透明度 {1}%", FenceTheme.GetShortDisplayName(_manager.GetGlobalThemeId()), _manager.GetGlobalTransparencyPercent()),
                "配置文件：" + AppConfig.GetConfigPath()
            };
            for (int i = 0; i < rows.Length; i++)
            {
                int ry = sumCard.Y + S(12) + i * S(30);
                using (var sfL = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisPath, FormatFlags = StringFormatFlags.NoWrap })
                using (Brush tb = new SolidBrush(i == 2 ? pal.TextSecondary : pal.TextPrimary))
                    g.DrawString(rows[i], _fBody, tb, new RectangleF(sumCard.X + S(16), ry, sumCard.Width - S(32), S(24)), sfL);
            }
            y += sumH + S(12);

            // Maintenance & Reset
            y = DrawSectionHeader(g, x, y, "维护与诊断", pal);
            string diagPath = _manager.GetWinDDiagLogPath();
            bool hasDiag = !string.IsNullOrEmpty(diagPath);
            int mGap = S(8);
            int btnCnt = hasDiag ? 3 : 2;
            int btnW = (w - mGap * (btnCnt - 1)) / btnCnt;
            int btnH = S(36);
            DrawActionButton(g, new Rectangle(x, y, btnW, btnH), "ab_reset", "\uE777", "恢复默认外观", false, false, () =>
            {
                _manager.ResetAppearanceToDefault();
                ShowStatusToast("已恢复默认清透玻璃外观与系统主题色");
            }, pal);
            DrawActionButton(g, new Rectangle(x + btnW + mGap, y, btnW, btnH), "ab_cfgdir", "\uE838", "打开配置目录", false, false, () => _manager.OpenConfigFolderPublic(), pal);
            if (hasDiag)
            {
                DrawActionButton(g, new Rectangle(x + (btnW + mGap) * 2, y, w - (btnW + mGap) * 2, btnH), "ab_diag", "\uE9D9", "查看诊断日志", false, false, () =>
                {
                    try { Process.Start("explorer.exe", "/select,\"" + diagPath + "\""); } catch { }
                }, pal);
            }
            y += btnH + S(8);
            return y;
        }

        // =========================================================================
        // Shared Fluent 2 Primitive Drawing Helpers
        // =========================================================================

        private int DrawPageHeader(Graphics g, int x, int y, int w, string title, string badgeText, UiPalette pal)
        {
            using (Brush tb = new SolidBrush(pal.TextPrimary))
                g.DrawString(title, _fPageTitle, tb, x, y);
            if (!string.IsNullOrEmpty(badgeText))
            {
                int bw = MeasureTextWidth(g, badgeText, _fTiny) + S(18);
                int bh = S(22);
                Rectangle br = new Rectangle(x + w - bw, y + S(5), bw, bh);
                using (GraphicsPath bp = AppleCornerGeometry.CreateContinuousRoundRectPath(br, bh / 2))
                using (Brush bb = new SolidBrush(pal.AccentSoft))
                    g.FillPath(bb, bp);
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                using (Brush fb = new SolidBrush(pal.Accent))
                    g.DrawString(badgeText, _fTiny, fb, br, sf);
            }
            return y + S(38);
        }

        private int DrawSectionHeader(Graphics g, int x, int y, string text, UiPalette pal)
        {
            using (Brush sb = new SolidBrush(pal.TextSecondary))
                g.DrawString(text, _fSection, sb, x + S(2), y);
            return y + S(24);
        }

        private void DrawElevatedCardBox(Graphics g, Rectangle r, bool hovered, UiPalette pal)
        {
            using (GraphicsPath p = AppleCornerGeometry.CreateContinuousRoundRectPath(r, S(8)))
            {
                using (Brush bg = new SolidBrush(hovered ? pal.CardBgHover : pal.CardBg))
                    g.FillPath(bg, p);
                using (Pen bp = new Pen(pal.CardBorder, 1f))
                    g.DrawPath(bp, p);
            }
        }

        private int DrawToggleCard(Graphics g, int x, int y, int w, string id, string glyph, bool accentIcon,
            string title, string desc, bool isOn, Action onToggle, UiPalette pal)
        {
            int h = S(62);
            Rectangle r = new Rectangle(x, y, w, h);
            bool hov = _hoverId == id;
            AddHit(id, r, onToggle);
            DrawElevatedCardBox(g, r, hov, pal);

            int icoSz = S(32);
            Rectangle icoR = new Rectangle(r.X + S(16), r.Y + (h - icoSz) / 2, icoSz, icoSz);
            using (GraphicsPath ip = AppleCornerGeometry.CreateContinuousRoundRectPath(icoR, S(6)))
            using (Brush ib = new SolidBrush(accentIcon ? pal.AccentSoft : (pal.Light ? Color.FromArgb(14, 0, 0, 0) : Color.FromArgb(18, 255, 255, 255))))
                g.FillPath(ib, ip);
            using (var sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (Brush gb = new SolidBrush(accentIcon ? pal.Accent : pal.TextSecondary))
                g.DrawString(glyph, _fGlyph16, gb, icoR, sfC);

            int swW = S(40);
            int swH = S(20);
            Rectangle swR = new Rectangle(r.Right - S(16) - swW, r.Y + (h - swH) / 2, swW, swH);

            int stateW = S(34);
            using (var sfR = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center })
            using (Brush sb = new SolidBrush(pal.TextSecondary))
                g.DrawString(isOn ? "开启" : "关闭", _fBody, sb, new RectangleF(swR.Left - S(10) - stateW, r.Y, stateW, h), sfR);

            DrawToggleVisual(g, swR, id, isOn, pal);

            int tx = icoR.Right + S(14);
            int tw = Math.Max(S(100), swR.Left - S(48) - tx);
            using (var sfL = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            {
                using (Brush tb = new SolidBrush(pal.TextPrimary))
                    g.DrawString(title, _fCardTitle, tb, new RectangleF(tx, r.Y + S(12), tw, S(20)), sfL);
                using (Brush db = new SolidBrush(pal.TextSecondary))
                    g.DrawString(desc, _fCardDesc, db, new RectangleF(tx, r.Y + S(33), tw, S(18)), sfL);
            }
            return y + h + S(7);
        }

        private void DrawToggleSwitch(Graphics g, Rectangle swR, string id, bool isOn, Action onToggle, UiPalette pal)
        {
            AddHit(id, Rectangle.Inflate(swR, S(4), S(4)), onToggle);
            DrawToggleVisual(g, swR, id, isOn, pal);
        }

        private void DrawToggleVisual(Graphics g, Rectangle swR, string id, bool isOn, UiPalette pal)
        {
            ScalarAnim anim;
            if (!_toggleAnims.TryGetValue(id ?? "", out anim))
            {
                anim = new ScalarAnim();
                _toggleAnims[id ?? ""] = anim;
            }
            float t = Math.Max(0f, Math.Min(1f, anim.Sample(isOn ? 1f : 0f, 185.0, false, EnsureUiAnimRunning)));

            Color offFill = pal.Light ? Color.FromArgb(10, 0, 0, 0) : Color.FromArgb(14, 255, 255, 255);
            Color trackFill = BlendColor(offFill, pal.Accent, t);
            using (GraphicsPath tp = AppleCornerGeometry.CreateContinuousRoundRectPath(swR, swR.Height / 2))
            {
                using (Brush fb = new SolidBrush(trackFill))
                    g.FillPath(fb, tp);
                if (t < 0.99f)
                {
                    Color offBorder = pal.Light ? Color.FromArgb(128, 80, 88, 100) : Color.FromArgb(145, 190, 198, 212);
                    int bAlpha = Math.Max(0, Math.Min(255, (int)Math.Round(offBorder.A * (1f - t))));
                    if (bAlpha > 0)
                    {
                        using (Pen bp = new Pen(Color.FromArgb(bAlpha, offBorder), Sf(1.3f)))
                            g.DrawPath(bp, tp);
                    }
                }
            }

            // Authentic WinUI 3 ToggleSwitch knob: smooth glide + gentle mid-travel horizontal pill stretch + color crossfade
            float offDiam = Math.Max(8f, swR.Height - S(8));
            float onDiam = Math.Max(10f, swR.Height - S(6));
            float knobH = offDiam + (onDiam - offDiam) * t;
            float stretch = (float)Math.Sin(Math.PI * t) * Math.Max(2f, Sf(3.6f));
            float knobW = knobH + stretch;
            float offX = swR.X + S(4);
            float onX = swR.Right - onDiam - S(3);
            float centerX = (offX + offDiam * 0.5f) + ((onX + onDiam * 0.5f) - (offX + offDiam * 0.5f)) * t;
            float knobX = Math.Max(swR.X + S(2), Math.Min(swR.Right - knobW - S(2), centerX - knobW * 0.5f));
            float knobY = swR.Y + (swR.Height - knobH) * 0.5f;

            Color offKnob = pal.Light ? Color.FromArgb(92, 100, 114) : Color.FromArgb(204, 210, 222);
            Color knobCol = BlendColor(offKnob, pal.AccentFg, t);
            RectangleF kr = new RectangleF(knobX, knobY, knobW, knobH);
            using (Brush kb = new SolidBrush(knobCol))
            {
                if (stretch > 0.35f)
                {
                    Rectangle rInt = Rectangle.Round(kr);
                    using (GraphicsPath kp = AppleCornerGeometry.CreateContinuousRoundRectPath(rInt, Math.Max(2, rInt.Height / 2)))
                        g.FillPath(kb, kp);
                }
                else
                {
                    g.FillEllipse(kb, kr);
                }
            }
        }

        private void DrawActionButton(Graphics g, Rectangle r, string id, string glyph, string label, bool primary, bool danger, Action onClick, UiPalette pal)
        {
            bool hov = _hoverId == id;
            bool prs = _pressId == id;
            AddHit(id, r, onClick);

            using (GraphicsPath p = AppleCornerGeometry.CreateContinuousRoundRectPath(r, S(6)))
            {
                if (primary)
                {
                    Color fill = prs ? BlendColor(pal.Accent, Color.Black, 0.16f) : (hov ? pal.AccentHover : pal.Accent);
                    using (Brush br = new SolidBrush(fill)) g.FillPath(br, p);
                }
                else if (danger)
                {
                    using (Brush br = new SolidBrush(hov ? Color.FromArgb(36, pal.DangerFg) : pal.DangerSoft)) g.FillPath(br, p);
                }
                else
                {
                    using (Brush br = new SolidBrush(hov ? pal.CardBgHover : pal.ControlBg)) g.FillPath(br, p);
                    using (Pen bp = new Pen(pal.ControlBorder, 1f)) g.DrawPath(bp, p);
                    using (Pen btm = new Pen(pal.ControlBottomBorder, 1f))
                        g.DrawLine(btm, r.Left + S(4), r.Bottom, r.Right - S(4), r.Bottom);
                }
            }

            Color fg = primary ? pal.AccentFg : (danger ? pal.DangerFg : pal.TextPrimary);
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            using (Brush tb = new SolidBrush(fg))
            {
                if (!string.IsNullOrEmpty(glyph))
                {
                    int gw = S(16);
                    int tw = MeasureTextWidth(g, label, _fBody);
                    int gap = S(6);
                    int sx = r.X + Math.Max(S(6), (r.Width - (gw + gap + tw)) / 2);
                    g.DrawString(glyph, _fGlyph14, tb, new RectangleF(sx, r.Y, gw, r.Height), sf);
                    using (var sfL = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                        g.DrawString(label, _fBody, tb, new RectangleF(sx + gw + gap, r.Y, Math.Max(S(24), r.Right - (sx + gw + gap) - S(4)), r.Height), sfL);
                }
                else
                {
                    g.DrawString(label, _fBody, tb, r, sf);
                }
            }
        }

        private void DrawCompactPillButton(Graphics g, Rectangle r, string id, string label, bool danger, Action onClick, UiPalette pal)
        {
            bool hov = _hoverId == id;
            AddHit(id, r, onClick);
            using (GraphicsPath p = AppleCornerGeometry.CreateContinuousRoundRectPath(r, S(5)))
            {
                Color bg = danger
                    ? (hov ? Color.FromArgb(40, pal.DangerFg) : pal.DangerSoft)
                    : (hov ? pal.NavActiveBg : (pal.Light ? Color.FromArgb(12, 0, 0, 0) : Color.FromArgb(18, 255, 255, 255)));
                using (Brush br = new SolidBrush(bg)) g.FillPath(br, p);
            }
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (Brush tb = new SolidBrush(danger ? pal.DangerFg : pal.TextPrimary))
                g.DrawString(label, _fTiny, tb, r, sf);
        }

        private void DrawStatusToast(Graphics g, Rectangle rightRect, UiPalette pal, string msg)
        {
            int tw = MeasureTextWidth(g, msg, _fSmall) + S(28);
            int th = S(32);
            Rectangle tr = new Rectangle(rightRect.Right - tw - S(22), rightRect.Bottom - th - S(16), tw, th);
            using (GraphicsPath tp = AppleCornerGeometry.CreateContinuousRoundRectPath(tr, th / 2))
            {
                using (Brush bg = new SolidBrush(Color.FromArgb(238, pal.Accent)))
                    g.FillPath(bg, tp);
            }
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (Brush tb = new SolidBrush(pal.AccentFg))
                g.DrawString(msg, _fSmall, tb, tr, sf);
        }

        private static int MeasureTextWidth(Graphics g, string text, Font font)
        {
            if (string.IsNullOrEmpty(text) || font == null) return 0;
            using (var sf = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap })
                return (int)Math.Ceiling(g.MeasureString(text, font, int.MaxValue, sf).Width);
        }

        // =========================================================================
        // Inline Actions (Numeric Edit, Inline Card Rename, Export/Import Backup)
        // =========================================================================

        private void BeginNumEdit(int currentPct)
        {
            _editingNum = true;
            _selectAllNum = true;
            _numEditBuf = currentPct.ToString();
            _numCaret = _numEditBuf.Length;
            _caretVisible = true;
            _caretTimer.Stop();
            _caretTimer.Start();
            Invalidate();
        }

        private void CommitNumEdit(bool apply)
        {
            if (!_editingNum) return;
            string raw = _numEditBuf;
            _editingNum = false;
            _selectAllNum = false;
            _caretTimer.Stop();
            if (apply && !string.IsNullOrEmpty(raw))
            {
                int val;
                if (int.TryParse(raw, out val))
                    _manager.ApplyTransparencyPercentToAll(Math.Max(0, Math.Min(100, val)), true);
            }
            Invalidate();
        }

        private void BeginInlineCardRename(string fenceId, string currentTitle, Rectangle clientRect)
        {
            CloseInlineRename();
            Point screenTopLeft = PointToScreen(new Point(clientRect.X, clientRect.Y));
            var theme = FenceTheme.Resolve(_isLight ? "acrylic_light" : "acrylic_dark", _manager.GetGlobalAccentSetting());
            var popup = new InlineTextPopupForm(
                new Rectangle(screenTopLeft.X, screenTopLeft.Y, clientRect.Width, Math.Max(S(28), clientRect.Height)),
                currentTitle,
                _fCardTitle,
                theme,
                _dpi,
                multiline: false,
                useSmallRadius: true);
            TextBox box = popup.InputBox;
            bool done = false;
            Action<bool> finish = save =>
            {
                if (done) return;
                done = true;
                if (save && !string.IsNullOrWhiteSpace(box.Text))
                    _manager.RenameFence(fenceId, box.Text.Trim());
                if (_renamePopup == popup) _renamePopup = null;
                try { popup.Close(); popup.Dispose(); } catch { }
                Invalidate();
            };
            box.KeyDown += (s, ev) =>
            {
                if (ev.KeyCode == Keys.Enter) { ev.SuppressKeyPress = true; finish(true); }
                else if (ev.KeyCode == Keys.Escape) { ev.SuppressKeyPress = true; finish(false); }
            };
            popup.Deactivate += (s, ev) => finish(true);
            _renamePopup = popup;
            popup.Show(this);
            popup.Activate();
            box.Focus();
            box.SelectAll();
        }

        private void CloseInlineRename()
        {
            if (_renamePopup != null)
            {
                try { _renamePopup.Close(); _renamePopup.Dispose(); } catch { }
                _renamePopup = null;
            }
        }

        private void HandleExportBackup()
        {
            using (var dlg = new SaveFileDialog
            {
                Title = "导出 DeskFences 配置备份",
                Filter = "JSON 配置文件 (*.json)|*.json|所有文件 (*.*)|*.*",
                FileName = string.Format("DeskFences_Backup_{0:yyyyMMdd_HHmm}.json", DateTime.Now),
                OverwritePrompt = true
            })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                string err;
                if (_manager.ExportConfigToFile(dlg.FileName, out err))
                    ShowStatusToast("配置备份导出成功");
                else
                    MessageBox.Show(this, "导出配置失败：\n" + err, "DeskFences", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void HandleImportBackup()
        {
            using (var dlg = new OpenFileDialog
            {
                Title = "选择要恢复的 DeskFences 配置文件",
                Filter = "JSON 配置文件 (*.json)|*.json|所有文件 (*.*)|*.*",
                CheckFileExists = true
            })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                bool confirmed = FluentWidgetDialogs.ShowConfirmDialog(
                    this,
                    Bounds,
                    GetAccent(),
                    _dpi,
                    "确认导入配置",
                    "导入所选配置将替换当前的桌面分区布局与卡片内容（原配置会自动保留滚动备份）。",
                    "继续导入",
                    "取消",
                    false,
                    CardKinds.Icons,
                    Path.GetFileName(dlg.FileName));
                if (!confirmed) return;
                string err;
                if (_manager.ImportConfigFromFile(dlg.FileName, out err))
                    ShowStatusToast("配置导入成功，已同步桌面布局");
                else
                    MessageBox.Show(this, "导入配置失败（文件格式无效或已损坏）：\n" + err, "DeskFences", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        // =========================================================================
        // Mouse & Keyboard Input Routing
        // =========================================================================

        private HitRegion FindHit(Point pt)
        {
            for (int i = _hits.Count - 1; i >= 0; i--)
            {
                if (_hits[i].Rect.Contains(pt))
                    return _hits[i];
            }
            return null;
        }

        private void UpdateSliderFromX(int mouseX, bool save)
        {
            if (_sliderTrackRect.Width <= 0) return;
            double frac = Math.Max(0.0, Math.Min(1.0, (mouseX - _sliderTrackRect.X) / (double)_sliderTrackRect.Width));
            int pct = (int)Math.Round(frac * 100.0);
            _manager.ApplyTransparencyPercentToAll(pct, save);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_draggingSlider)
            {
                UpdateSliderFromX(e.X, false);
                return;
            }
            var hit = FindHit(e.Location);
            string nextId = hit != null ? hit.Id : null;
            if (!string.Equals(_hoverId, nextId, StringComparison.Ordinal))
            {
                _hoverId = nextId;
                Cursor = (hit != null && hit.HandCursor) ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverId != null)
            {
                _hoverId = null;
                Cursor = Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;

            if (_editingNum && !_numBoxRect.Contains(e.Location))
                CommitNumEdit(true);

            var hit = FindHit(e.Location);
            if (hit == null) return;

            if (hit.Id == "tp_slider")
            {
                _draggingSlider = true;
                Capture = true;
                UpdateSliderFromX(e.X, false);
                return;
            }

            _pressId = hit.Id;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_draggingSlider)
            {
                _draggingSlider = false;
                Capture = false;
                UpdateSliderFromX(e.X, true);
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            string pressed = _pressId;
            _pressId = null;
            Invalidate();
            if (string.IsNullOrEmpty(pressed)) return;
            var hit = FindHit(e.Location);
            if (hit != null && string.Equals(hit.Id, pressed, StringComparison.Ordinal) && hit.OnClick != null)
                hit.OnClick();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!_contentViewport.Contains(e.Location)) return;
            int maxScroll = Math.Max(0, _contentTotalHeight - _contentViewport.Height);
            if (maxScroll <= 0) return;
            int step = S(48);
            int next = Math.Max(0, Math.Min(maxScroll, _scrollY - Math.Sign(e.Delta) * step));
            if (next != _scrollY)
            {
                _scrollY = next;
                Invalidate();
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (_editingNum)
            {
                Keys k = e.KeyCode;
                if (k == Keys.Enter || k == Keys.Tab) { e.Handled = true; CommitNumEdit(true); return; }
                if (k == Keys.Escape) { e.Handled = true; CommitNumEdit(false); return; }
                if (k == Keys.Left)
                {
                    e.Handled = true;
                    _selectAllNum = false;
                    if (_numCaret > 0) _numCaret--;
                    Invalidate();
                    return;
                }
                if (k == Keys.Right)
                {
                    e.Handled = true;
                    _selectAllNum = false;
                    if (_numCaret < _numEditBuf.Length) _numCaret++;
                    Invalidate();
                    return;
                }
                if (k == Keys.Back)
                {
                    e.Handled = true;
                    if (_selectAllNum) { _numEditBuf = ""; _numCaret = 0; _selectAllNum = false; }
                    else if (_numCaret > 0) { _numEditBuf = _numEditBuf.Remove(_numCaret - 1, 1); _numCaret--; }
                    Invalidate();
                    return;
                }
                if (k == Keys.Delete)
                {
                    e.Handled = true;
                    if (_selectAllNum) { _numEditBuf = ""; _numCaret = 0; _selectAllNum = false; }
                    else if (_numCaret < _numEditBuf.Length) { _numEditBuf = _numEditBuf.Remove(_numCaret, 1); }
                    Invalidate();
                    return;
                }
                char digit = '\0';
                if (k >= Keys.D0 && k <= Keys.D9 && !e.Shift) digit = (char)('0' + (k - Keys.D0));
                else if (k >= Keys.NumPad0 && k <= Keys.NumPad9) digit = (char)('0' + (k - Keys.NumPad0));
                if (digit != '\0')
                {
                    e.Handled = true;
                    if (_selectAllNum) { _numEditBuf = digit.ToString(); _numCaret = 1; _selectAllNum = false; }
                    else if (_numEditBuf.Length < 3) { _numEditBuf = _numEditBuf.Insert(_numCaret, digit.ToString()); _numCaret++; }
                    Invalidate();
                    return;
                }
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                Close();
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                CloseInlineRename();
                if (_uiAnimTimer != null) { _uiAnimTimer.Stop(); _uiAnimTimer.Dispose(); }
                if (_caretTimer != null) { _caretTimer.Stop(); _caretTimer.Dispose(); }
                if (_toastTimer != null) { _toastTimer.Stop(); _toastTimer.Dispose(); }
                InvalidatePreviewCache();
                DisposeFonts();
                if (_ownedWindowIcon != null)
                {
                    try { Icon = null; _ownedWindowIcon.Dispose(); } catch { }
                    _ownedWindowIcon = null;
                }
            }
            base.Dispose(disposing);
        }
    }
}
