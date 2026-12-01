using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DeskFences
{
    internal sealed class WidgetHitRegion
    {
        public Rectangle Bounds;
        public string Action;
        public string TargetId;
    }

    internal sealed class WidgetRuntimeState
    {
        public int CalendarYear;
        public int CalendarMonth;
        public DateTime SelectedDate;
        public DateTime LastObservedDate;
        public int ScrollOffsetPx;
        public int MaxScrollPx;
        public string HoverAction;
        public string HoverTargetId;
        public readonly List<WidgetHitRegion> HitRegions = new List<WidgetHitRegion>();

        public bool PomodoroInitialized;
        public bool PomodoroRunning;
        public bool PomodoroIsBreak;
        public int PomodoroRemainingSec;
        public int PomodoroTotalSec;
        public int SysMonTickCounter;

        public WidgetRuntimeState()
        {
            DateTime today = DateTime.Today;
            CalendarYear = today.Year;
            CalendarMonth = today.Month;
            SelectedDate = today;
            LastObservedDate = today;
        }

        public void EnsurePomodoroInitialized(WidgetCardData data)
        {
            if (PomodoroInitialized) return;
            int mins = data != null ? Math.Max(1, data.PomodoroWorkMinutes) : 25;
            PomodoroTotalSec = mins * 60;
            PomodoroRemainingSec = PomodoroTotalSec;
            PomodoroIsBreak = false;
            PomodoroRunning = false;
            PomodoroInitialized = true;
        }

        public WidgetHitRegion HitTest(Point pt)
        {
            for (int i = HitRegions.Count - 1; i >= 0; i--)
            {
                if (HitRegions[i].Bounds.Contains(pt))
                    return HitRegions[i];
            }
            return null;
        }
    }

    internal sealed class SystemTelemetrySnapshot
    {
        public float CpuPercent;
        public float RamPercent;
        public double RamUsedGb;
        public double RamTotalGb;
        public float DiskPercent;
        public double DiskFreeGb;
        public double DiskTotalGb;
        public string DiskDrive = "C:";
        public bool HasBattery;
        public int BatteryPercent;
        public bool BatteryCharging;
        public string UptimeText = "";
        public float[] CpuHistory = new float[0];
    }

    internal static class SystemTelemetrySampler
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct FILETIME
        {
            public uint dwLowDateTime;
            public uint dwHighDateTime;
            public ulong ToUInt64() { return ((ulong)dwHighDateTime << 32) | dwLowDateTime; }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemTimes(out FILETIME idleTime, out FILETIME kernelTime, out FILETIME userTime);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        private static readonly object _lock = new object();
        private static bool _hasPrevCpu;
        private static ulong _prevIdle, _prevKernel, _prevUser;
        private static long _lastSampleTick = -10000;
        private static readonly Queue<float> _cpuHistory = new Queue<float>();
        private static SystemTelemetrySnapshot _latest;

        public static SystemTelemetrySnapshot Sample(bool force = false)
        {
            lock (_lock)
            {
                long now = Environment.TickCount;
                if (!force && _latest != null && unchecked((uint)(now - _lastSampleTick)) < 1200u)
                    return _latest;

                _lastSampleTick = now;
                var snap = new SystemTelemetrySnapshot();

                // 1. CPU usage via GetSystemTimes delta
                FILETIME idleFt, kernelFt, userFt;
                if (GetSystemTimes(out idleFt, out kernelFt, out userFt))
                {
                    ulong idle = idleFt.ToUInt64();
                    ulong kernel = kernelFt.ToUInt64();
                    ulong user = userFt.ToUInt64();
                    if (_hasPrevCpu)
                    {
                        ulong dIdle = idle >= _prevIdle ? (idle - _prevIdle) : 0;
                        ulong dKernel = kernel >= _prevKernel ? (kernel - _prevKernel) : 0;
                        ulong dUser = user >= _prevUser ? (user - _prevUser) : 0;
                        ulong total = dKernel + dUser;
                        if (total > 0)
                        {
                            double busy = total > dIdle ? (double)(total - dIdle) / total : 0.0;
                            snap.CpuPercent = (float)Math.Max(0.0, Math.Min(100.0, busy * 100.0));
                        }
                    }
                    else if (_latest != null)
                    {
                        snap.CpuPercent = _latest.CpuPercent;
                    }
                    _prevIdle = idle;
                    _prevKernel = kernel;
                    _prevUser = user;
                    _hasPrevCpu = true;
                }

                _cpuHistory.Enqueue(snap.CpuPercent);
                while (_cpuHistory.Count > 28) _cpuHistory.Dequeue();
                snap.CpuHistory = _cpuHistory.ToArray();

                // 2. Physical RAM usage via GlobalMemoryStatusEx
                try
                {
                    var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
                    if (GlobalMemoryStatusEx(ref mem) && mem.ullTotalPhys > 0)
                    {
                        const double gb = 1024.0 * 1024.0 * 1024.0;
                        snap.RamTotalGb = mem.ullTotalPhys / gb;
                        snap.RamUsedGb = Math.Max(0.0, (mem.ullTotalPhys - mem.ullAvailPhys) / gb);
                        snap.RamPercent = Math.Max(0f, Math.Min(100f, mem.dwMemoryLoad));
                    }
                }
                catch { }

                // 3. System drive usage
                try
                {
                    string sysRoot = Path.GetPathRoot(Environment.SystemDirectory);
                    if (string.IsNullOrEmpty(sysRoot)) sysRoot = "C:\\";
                    var di = new DriveInfo(sysRoot);
                    if (di.IsReady && di.TotalSize > 0)
                    {
                        const double gb = 1024.0 * 1024.0 * 1024.0;
                        snap.DiskDrive = sysRoot.TrimEnd('\\');
                        snap.DiskTotalGb = di.TotalSize / gb;
                        snap.DiskFreeGb = di.AvailableFreeSpace / gb;
                        double used = Math.Max(0.0, di.TotalSize - di.AvailableFreeSpace);
                        snap.DiskPercent = (float)Math.Max(0.0, Math.Min(100.0, used * 100.0 / di.TotalSize));
                    }
                }
                catch { }

                // 4. Battery or uptime
                try
                {
                    PowerStatus ps = SystemInformation.PowerStatus;
                    if (ps != null && (ps.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) == 0 &&
                        (ps.BatteryChargeStatus & BatteryChargeStatus.Unknown) == 0 &&
                        ps.BatteryLifePercent >= 0f && ps.BatteryLifePercent <= 1.0f)
                    {
                        snap.HasBattery = true;
                        snap.BatteryPercent = (int)Math.Round(ps.BatteryLifePercent * 100.0);
                        snap.BatteryCharging = ps.PowerLineStatus == PowerLineStatus.Online;
                    }
                }
                catch { }

                try
                {
                    TimeSpan up = TimeSpan.FromMilliseconds(Math.Max(0, Environment.TickCount & int.MaxValue));
                    if (up.TotalDays >= 1.0)
                        snap.UptimeText = string.Format("{0}天 {1}小时", (int)up.TotalDays, up.Hours);
                    else
                        snap.UptimeText = string.Format("{0}小时 {1}分", up.Hours, up.Minutes);
                }
                catch { }

                _latest = snap;
                return snap;
            }
        }
    }

    internal static class DesktopWidgetRenderer
    {
        private static readonly string[] WeekHeaders = { "一", "二", "三", "四", "五", "六", "日" };
        private static readonly string[] WeekFullNames = { "星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六" };

        private static string GetSolarHoliday(int month, int day)
        {
            switch (month * 100 + day)
            {
                case 101: return "元旦";
                case 214: return "情人";
                case 308: return "妇女";
                case 404: return "清明";
                case 501: return "劳动";
                case 504: return "青年";
                case 601: return "儿童";
                case 701: return "建党";
                case 801: return "建军";
                case 910: return "教师";
                case 1001: return "国庆";
                case 1225: return "圣诞";
                default: return null;
            }
        }

        private static Color BodyInk(FenceTheme theme)
        {
            return theme.EffectiveBodyTextColor;
        }

        private static Color MutedInk(FenceTheme theme, int alpha = 155)
        {
            Color ink = theme.EffectiveBodyTextColor;
            return Color.FromArgb(alpha, ink.R, ink.G, ink.B);
        }

        private static Color SoftPillFill(FenceTheme theme, bool hover)
        {
            if (theme.IsLightMenu)
                return hover ? Color.FromArgb(185, 255, 255, 255) : Color.FromArgb(120, 255, 255, 255);
            return hover ? Color.FromArgb(62, 255, 255, 255) : Color.FromArgb(32, 255, 255, 255);
        }

        private static Color SoftCardFill(FenceTheme theme)
        {
            return theme.IsLightMenu ? Color.FromArgb(105, 255, 255, 255) : Color.FromArgb(28, 255, 255, 255);
        }

        private static Color SubtleHairline(FenceTheme theme)
        {
            return theme.IsLightMenu ? Color.FromArgb(42, 20, 28, 42) : Color.FromArgb(46, 255, 255, 255);
        }

        private static Color AccentOnText(Color accent)
        {
            double lum = 0.299 * accent.R + 0.587 * accent.G + 0.114 * accent.B;
            return lum > 168 ? Color.FromArgb(20, 24, 34) : Color.White;
        }

        public static void DrawCardHeaderIcon(Graphics g, string cardKind, Rectangle r, FenceTheme theme, float dpi)
        {
            Color primary = Color.FromArgb(235, theme.TextColor);
            Color accent = theme.AccentColor;
            float stroke = Math.Max(1.25f, 1.35f * dpi);

            switch (CardKinds.Normalize(cardKind))
            {
                case CardKinds.Calendar:
                {
                    Rectangle box = new Rectangle(r.X + 1, r.Y + 2, r.Width - 2, r.Height - 3);
                    using (GraphicsPath p = FenceChromeForm.CreateRoundRectPath(box, Math.Max(2, (int)(2.5f * dpi))))
                    using (Pen pen = new Pen(primary, stroke))
                    {
                        g.DrawPath(pen, p);
                        int barY = box.Y + Math.Max(3, box.Height / 3);
                        g.DrawLine(pen, box.X + 1, barY, box.Right - 1, barY);
                        g.DrawLine(pen, box.X + box.Width / 3, r.Y, box.X + box.Width / 3, box.Y + 2);
                        g.DrawLine(pen, box.Right - box.Width / 3, r.Y, box.Right - box.Width / 3, box.Y + 2);
                    }
                    int dot = Math.Max(3, (int)Math.Round(3.5f * dpi));
                    using (Brush ab = new SolidBrush(accent))
                        g.FillEllipse(ab, box.X + (box.Width - dot) / 2, box.Bottom - dot - Math.Max(2, (int)(2 * dpi)), dot, dot);
                    break;
                }
                case CardKinds.Todo:
                {
                    Rectangle box = new Rectangle(r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2);
                    using (GraphicsPath p = FenceChromeForm.CreateRoundRectPath(box, Math.Max(3, (int)(3 * dpi))))
                    using (Pen pen = new Pen(primary, stroke))
                        g.DrawPath(pen, p);
                    using (Pen cp = new Pen(accent, Math.Max(1.6f, 1.7f * dpi)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    {
                        Point p1 = new Point(box.X + box.Width / 4, box.Y + box.Height / 2);
                        Point p2 = new Point(box.X + (int)(box.Width * 0.45f), box.Y + (int)(box.Height * 0.72f));
                        Point p3 = new Point(box.Right - box.Width / 5, box.Y + (int)(box.Height * 0.28f));
                        g.DrawLines(cp, new[] { p1, p2, p3 });
                    }
                    break;
                }
                case CardKinds.Note:
                {
                    Rectangle box = new Rectangle(r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2);
                    using (GraphicsPath p = FenceChromeForm.CreateRoundRectPath(box, Math.Max(2, (int)(2.5f * dpi))))
                    using (Pen pen = new Pen(primary, stroke))
                    {
                        g.DrawPath(pen, p);
                        int lx1 = box.X + Math.Max(2, (int)(3 * dpi));
                        int lx2 = box.Right - Math.Max(2, (int)(3 * dpi));
                        g.DrawLine(pen, lx1, box.Y + box.Height / 3, lx2, box.Y + box.Height / 3);
                        g.DrawLine(pen, lx1, box.Y + (box.Height * 2) / 3, lx1 + (lx2 - lx1) * 2 / 3, box.Y + (box.Height * 2) / 3);
                    }
                    break;
                }
                case CardKinds.Clock:
                {
                    Rectangle c = new Rectangle(r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2);
                    int cx = c.X + c.Width / 2;
                    int cy = c.Y + c.Height / 2;
                    using (Pen pen = new Pen(primary, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.DrawEllipse(pen, c);
                        g.DrawLine(pen, cx, cy, cx, c.Y + Math.Max(2, (int)(3 * dpi)));
                    }
                    using (Pen ap = new Pen(accent, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawLine(ap, cx, cy, c.Right - Math.Max(3, (int)(3.5f * dpi)), cy);
                    break;
                }
                case CardKinds.Countdown:
                {
                    int cx = r.X + r.Width / 2;
                    using (Pen pen = new Pen(primary, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    {
                        g.DrawLine(pen, r.X + 2, r.Y + 1, r.Right - 2, r.Y + 1);
                        g.DrawLine(pen, r.X + 2, r.Bottom - 1, r.Right - 2, r.Bottom - 1);
                        g.DrawLines(pen, new[]
                        {
                            new Point(r.X + 3, r.Y + 1),
                            new Point(cx, r.Y + r.Height / 2),
                            new Point(r.Right - 3, r.Y + 1)
                        });
                        g.DrawLines(pen, new[]
                        {
                            new Point(r.X + 3, r.Bottom - 1),
                            new Point(cx, r.Y + r.Height / 2),
                            new Point(r.Right - 3, r.Bottom - 1)
                        });
                    }
                    break;
                }
                case CardKinds.SysMon:
                {
                    int midY = r.Y + r.Height / 2;
                    using (Pen pen = new Pen(accent, Math.Max(1.5f, 1.6f * dpi)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    {
                        g.DrawLines(pen, new[]
                        {
                            new Point(r.X, midY),
                            new Point(r.X + r.Width / 4, midY),
                            new Point(r.X + (int)(r.Width * 0.42f), r.Y + 2),
                            new Point(r.X + (int)(r.Width * 0.60f), r.Bottom - 2),
                            new Point(r.X + (int)(r.Width * 0.78f), midY),
                            new Point(r.Right, midY)
                        });
                    }
                    break;
                }
            }
        }

        public static void DrawWidgetGlassBody(Graphics g, FenceConfig cfg, FenceTheme theme, Rectangle bodyRect, int cornerRadius)
        {
            DrawWidgetGlassBody(g, cfg, theme, bodyRect, cornerRadius, Rectangle.Empty, 1f, null);
        }

        internal static void DrawWidgetGlassBody(
            Graphics g,
            FenceConfig cfg,
            FenceTheme theme,
            Rectangle bodyRect,
            int cornerRadius,
            Rectangle cardScreenRect,
            float dpiScale,
            LiquidGlassOpticalEngine.OpticalSurface opticalSurface,
            Bitmap cachedOpticalSlice = null)
        {
            if (bodyRect.Width <= 4 || bodyRect.Height <= 4) return;
            int pct = cfg.EffectiveOpacityPercent;

            // Frameless style: ultra-minimal sheer clickable zone letting wallpaper breathe
            if (theme.StyleKind == CardStyleKind.Frameless)
            {
                int framelessA = pct <= 0 ? 1 : Math.Max(4, Math.Min(110, (int)Math.Round(pct * 0.95)));
                using (GraphicsPath fp = FenceChromeForm.CreateBottomRoundedPath(bodyRect, Math.Max(1, cornerRadius)))
                using (Brush fb = new SolidBrush(Color.FromArgb(framelessA, theme.BodyGlaze.R, theme.BodyGlaze.G, theme.BodyGlaze.B)))
                    g.FillPath(fb, fp);
                return;
            }

            if (pct <= 0)
            {
                // 100% pure transparent widget: invisible Alpha=1 fill keeps clicks interactive while showing raw wallpaper!
                using (GraphicsPath clearPath = FenceChromeForm.CreateBottomRoundedPath(bodyRect, Math.Max(1, cornerRadius)))
                using (Brush hitBrush = new SolidBrush(Color.FromArgb(1, theme.BodyGlaze.R, theme.BodyGlaze.G, theme.BodyGlaze.B)))
                    g.FillPath(hitBrush, clearPath);
                return;
            }

            if (pct > 0 && cachedOpticalSlice != null)
            {
                using (GraphicsPath glassPath = FenceChromeForm.CreateBottomRoundedPath(bodyRect, Math.Max(1, cornerRadius)))
                {
                    GraphicsState saved = g.Save();
                    g.SetClip(glassPath, CombineMode.Intersect);
                    if (cachedOpticalSlice.Width == bodyRect.Width && cachedOpticalSlice.Height == bodyRect.Height)
                    {
                        g.DrawImageUnscaled(cachedOpticalSlice, bodyRect.X, bodyRect.Y);
                    }
                    else
                    {
                        g.InterpolationMode = InterpolationMode.Bilinear;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        using (var ia = new System.Drawing.Imaging.ImageAttributes())
                        {
                            ia.SetWrapMode(WrapMode.TileFlipXY);
                            g.DrawImage(cachedOpticalSlice, bodyRect, 0, 0, cachedOpticalSlice.Width, cachedOpticalSlice.Height, GraphicsUnit.Pixel, ia);
                        }
                    }
                    g.Restore(saved);
                }
                return;
            }

            // Real optical iOS 26 Liquid Glass / Win11 Acrylic / Matte / Paper surface when calibrated wallpaper is available
            if (pct > 0 && opticalSurface != null && !cardScreenRect.IsEmpty)
            {
                using (Bitmap slice = LiquidGlassOpticalEngine.RenderCardSlice(
                    opticalSurface, cardScreenRect, bodyRect, cornerRadius + 1, theme, pct, dpiScale, false, false))
                {
                    if (slice != null)
                    {
                        using (GraphicsPath glassPath = FenceChromeForm.CreateBottomRoundedPath(bodyRect, Math.Max(1, cornerRadius)))
                        {
                            GraphicsState saved = g.Save();
                            g.SetClip(glassPath, CombineMode.Intersect);
                            g.DrawImageUnscaled(slice, bodyRect.X, bodyRect.Y);
                            g.Restore(saved);
                        }
                        return;
                    }
                }
            }

            // Fallback (live animated video wallpaper): ultra-clear translucent fill for Liquid Glass
            int targetAlpha = Math.Max(2, (int)LiquidGlassOpticalEngine.ComputeSurfaceAlpha(theme.StyleKind, pct, false));
            if (theme.StyleKind == CardStyleKind.LiquidGlass && pct < 100)
            {
                float opF = pct / 100f;
                float lt = LiquidGlassOpticalEngine.ComputeLiquidTintWeight(opF, false);
                targetAlpha = Math.Max(8, Math.Min(255, (int)Math.Round(Math.Max(lt * 255f, targetAlpha * 0.24f))));
            }

            Color cTop = Color.FromArgb(Math.Min(255, targetAlpha + 10), theme.BodyGlaze.R, theme.BodyGlaze.G, theme.BodyGlaze.B);
            Color cMid = Color.FromArgb(targetAlpha, theme.BodyGlaze.R, theme.BodyGlaze.G, theme.BodyGlaze.B);
            Color cBot = Color.FromArgb(Math.Min(255, targetAlpha + 6), theme.BottomBounce.R, theme.BottomBounce.G, theme.BottomBounce.B);

            using (GraphicsPath glassPath = FenceChromeForm.CreateBottomRoundedPath(bodyRect, Math.Max(1, cornerRadius)))
            using (LinearGradientBrush gb = new LinearGradientBrush(bodyRect, cTop, cBot, 90f))
            {
                gb.InterpolationColors = new ColorBlend(3)
                {
                    Colors = new[] { cTop, cMid, cBot },
                    Positions = new[] { 0.0f, 0.40f, 1.0f }
                };
                g.FillPath(gb, glassPath);
                if (theme.StyleKind == CardStyleKind.Win11Acrylic)
                    g.FillPath(FrostedGlassTexture.GetBrush(), glassPath);
            }
        }

        public static void DrawWidgetBody(
            Graphics g,
            FenceConfig cfg,
            Rectangle bodyRect,
            FenceTheme theme,
            float dpi,
            WidgetRuntimeState state)
        {
            state.HitRegions.Clear();
            state.MaxScrollPx = 0;
            if (bodyRect.Width < 36 || bodyRect.Height < 36) return;

            var data = cfg.EnsureWidgetData();
            bool ultraCompactW = bodyRect.Width < (int)Math.Round(110 * dpi);
            bool compactW = !ultraCompactW && bodyRect.Width < (int)Math.Round(165 * dpi);
            bool compactH = bodyRect.Height < (int)Math.Round(140 * dpi);
            int padX = ultraCompactW
                ? Math.Max(4, (int)Math.Round(4 * dpi))
                : (compactW ? Math.Max(5, (int)Math.Round(6 * dpi)) : Math.Max(8, (int)Math.Round(12 * dpi)));
            int padY = compactH ? Math.Max(5, (int)Math.Round(6 * dpi)) : Math.Max(6, (int)Math.Round(9 * dpi));
            Rectangle content = new Rectangle(
                bodyRect.X + padX,
                bodyRect.Y + padY,
                Math.Max(16, bodyRect.Width - padX * 2),
                Math.Max(16, bodyRect.Height - padY * 2));

            GraphicsState saved = g.Save();
            g.SetClip(bodyRect, CombineMode.Intersect);
            try
            {
                switch (CardKinds.Normalize(cfg.CardKind))
                {
                    case CardKinds.Calendar:
                        DrawCalendar(g, data, content, theme, dpi, state);
                        break;
                    case CardKinds.Todo:
                        DrawTodo(g, data, content, theme, dpi, state);
                        break;
                    case CardKinds.Note:
                        DrawNote(g, data, content, theme, dpi, state);
                        break;
                    case CardKinds.Clock:
                        DrawClock(g, data, content, theme, dpi, state);
                        break;
                    case CardKinds.Countdown:
                        DrawCountdown(g, data, content, theme, dpi, state);
                        break;
                    case CardKinds.SysMon:
                        DrawSysMon(g, content, theme, dpi, state);
                        break;
                }
            }
            finally
            {
                g.Restore(saved);
            }
        }

        private static void AddHit(WidgetRuntimeState state, Rectangle r, string action, string targetId = null)
        {
            if (r.Width > 0 && r.Height > 0)
                state.HitRegions.Add(new WidgetHitRegion { Bounds = r, Action = action, TargetId = targetId });
        }

        private static bool IsHovered(WidgetRuntimeState state, string action, string targetId = null)
        {
            return string.Equals(state.HoverAction, action, StringComparison.Ordinal) &&
                   string.Equals(state.HoverTargetId ?? "", targetId ?? "", StringComparison.Ordinal);
        }

        private static StringFormat CreateTypoFormat(StringAlignment align, StringAlignment lineAlign, bool ellipsis = false)
        {
            var sf = new StringFormat(StringFormat.GenericTypographic)
            {
                Alignment = align,
                LineAlignment = lineAlign,
                FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces
            };
            if (ellipsis) sf.Trimming = StringTrimming.EllipsisCharacter;
            return sf;
        }

        private static string FormatCompactUptime(string fullUptime)
        {
            if (string.IsNullOrWhiteSpace(fullUptime)) return "0m";
            string s = fullUptime.Trim();
            int idxDay = s.IndexOf('天');
            if (idxDay > 0) return s.Substring(0, idxDay).Trim() + "d";
            int idxHr = s.IndexOf("小时", StringComparison.Ordinal);
            if (idxHr > 0)
            {
                string hrs = s.Substring(0, idxHr).Trim();
                int hVal;
                if (int.TryParse(hrs, out hVal) && hVal > 0)
                    return hVal + "h";
            }
            int idxMin = s.IndexOf('分');
            if (idxMin > 0)
            {
                int sp = s.LastIndexOf(' ', idxMin);
                string mins = (sp >= 0 ? s.Substring(sp + 1, idxMin - sp - 1) : s.Substring(0, idxMin)).Trim();
                if (!string.IsNullOrEmpty(mins)) return mins + "m";
            }
            return s.Length > 5 ? s.Substring(0, 5) : s;
        }

        private static void DrawPillButton(Graphics g, Rectangle r, string text, Font font, FenceTheme theme, bool accentFill, bool hover, float dpi)
        {
            int rad = Math.Max(4, Math.Min(r.Height / 2, (int)Math.Round(7 * dpi)));
            Color fill = accentFill
                ? (hover ? Color.FromArgb(245, theme.AccentColor) : Color.FromArgb(212, theme.AccentColor))
                : SoftPillFill(theme, hover);
            Color fg = accentFill ? AccentOnText(theme.AccentColor) : BodyInk(theme);

            using (GraphicsPath p = FenceChromeForm.CreateRoundRectPath(r, rad))
            using (Brush bg = new SolidBrush(fill))
            {
                g.FillPath(bg, p);
                if (!accentFill)
                {
                    using (Pen border = new Pen(SubtleHairline(theme), 1f))
                        g.DrawPath(border, p);
                }
            }
            using (Brush tb = new SolidBrush(fg))
            using (StringFormat sf = CreateTypoFormat(StringAlignment.Center, StringAlignment.Center))
                g.DrawString(text, font, tb, r, sf);
        }

        // ==================== 1. CALENDAR WIDGET ====================
        private static void DrawCalendar(Graphics g, WidgetCardData data, Rectangle area, FenceTheme theme, float dpi, WidgetRuntimeState state)
        {
            DateTime today = DateTime.Today;
            state.LastObservedDate = today;
            if (state.CalendarYear < 1900 || state.CalendarYear > 2200)
            {
                state.CalendarYear = today.Year;
                state.CalendarMonth = today.Month;
            }

            bool tightW = area.Width < (int)Math.Round(165 * dpi);
            bool compactW = area.Width < (int)Math.Round(195 * dpi);
            int navH = compactW ? Math.Max(20, (int)Math.Round(22 * dpi)) : Math.Max(22, (int)Math.Round(26 * dpi));
            int btnW = tightW ? Math.Max(16, (int)Math.Round(17 * dpi)) : (compactW ? Math.Max(18, (int)Math.Round(20 * dpi)) : Math.Max(22, (int)Math.Round(24 * dpi)));
            int todayW = tightW ? Math.Max(20, (int)Math.Round(22 * dpi)) : (compactW ? Math.Max(24, (int)Math.Round(26 * dpi)) : Math.Max(34, (int)Math.Round(40 * dpi)));
            int gap = tightW ? Math.Max(2, (int)Math.Round(2 * dpi)) : (compactW ? Math.Max(2, (int)Math.Round(3 * dpi)) : Math.Max(4, (int)Math.Round(4 * dpi)));

            Rectangle nextBtn = new Rectangle(area.Right - btnW, area.Y, btnW, navH);
            Rectangle todayBtn = new Rectangle(nextBtn.Left - gap - todayW, area.Y, todayW, navH);
            Rectangle prevBtn = new Rectangle(todayBtn.Left - gap - btnW, area.Y, btnW, navH);
            Rectangle monthRect = new Rectangle(area.X, area.Y, Math.Max(30, prevBtn.Left - area.X - gap), navH);

            using (Font fMonth = new Font("Microsoft YaHei UI", Math.Max(10f, (tightW ? 11.5f : (compactW ? 12f : 13.5f)) * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fNav = new Font("Microsoft YaHei UI", Math.Max(9.5f, (compactW ? 10.5f : 11.5f) * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (Brush tb = new SolidBrush(BodyInk(theme)))
            using (StringFormat sfLeft = CreateTypoFormat(StringAlignment.Near, StringAlignment.Center, true))
            {
                string title = area.Width < (int)Math.Round(168 * dpi)
                    ? string.Format("{0}/{1:D2}", state.CalendarYear % 100, state.CalendarMonth)
                    : (area.Width < (int)Math.Round(210 * dpi)
                        ? string.Format("{0}.{1:D2}", state.CalendarYear, state.CalendarMonth)
                        : string.Format("{0}年 {1}月", state.CalendarYear, state.CalendarMonth));
                g.DrawString(title, fMonth, tb, monthRect, sfLeft);

                DrawPillButton(g, prevBtn, "‹", fNav, theme, false, IsHovered(state, "cal_prev"), dpi);
                DrawPillButton(g, todayBtn, "今", fNav, theme,
                    state.CalendarYear == today.Year && state.CalendarMonth == today.Month && state.SelectedDate == today,
                    IsHovered(state, "cal_today"), dpi);
                DrawPillButton(g, nextBtn, "›", fNav, theme, false, IsHovered(state, "cal_next"), dpi);
            }
            AddHit(state, prevBtn, "cal_prev");
            AddHit(state, todayBtn, "cal_today");
            AddHit(state, nextBtn, "cal_next");

            int noteBarH = area.Height >= (int)Math.Round(210 * dpi) ? Math.Max(28, (int)Math.Round(32 * dpi)) : 0;
            int weekH = area.Height < (int)Math.Round(185 * dpi) ? Math.Max(14, (int)Math.Round(16 * dpi)) : Math.Max(16, (int)Math.Round(20 * dpi));
            int gridTop = area.Y + navH + Math.Max(3, (int)Math.Round((compactW ? 3 : 5) * dpi));
            int gridBottom = area.Bottom - (noteBarH > 0 ? (noteBarH + Math.Max(5, (int)Math.Round(6 * dpi))) : 0);
            int gridH = Math.Max(48, gridBottom - gridTop - weekH);

            float colW = area.Width / 7f;
            float rowH = gridH / 6f;

            // Weekday header row (GenericTypographic prevents GDI+ overhang clipping in tight double-flush 4x4 cells)
            using (Font fWeek = new Font("Microsoft YaHei UI", Math.Max(8.8f, Math.Min(11f * dpi, colW * 0.50f)), FontStyle.Bold, GraphicsUnit.Pixel))
            using (StringFormat sfC = CreateTypoFormat(StringAlignment.Center, StringAlignment.Center))
            {
                for (int c = 0; c < 7; c++)
                {
                    Color wc = (c >= 5) ? Color.FromArgb(195, theme.AccentColor.R, theme.AccentColor.G, theme.AccentColor.B) : MutedInk(theme, 160);
                    using (Brush wb = new SolidBrush(wc))
                        g.DrawString(WeekHeaders[c], fWeek, wb, new RectangleF(area.X + c * colW, gridTop, colW, weekH), sfC);
                }
            }

            DateTime firstOfMonth = new DateTime(state.CalendarYear, state.CalendarMonth, 1);
            int startDow = ((int)firstOfMonth.DayOfWeek + 6) % 7; // Monday = 0
            DateTime cursor = firstOfMonth.AddDays(-startDow);
            bool showSub = rowH >= 28f * dpi && colW >= 30f * dpi;
            float dayFontPx = Math.Max(9f, Math.Min(13.5f * dpi, Math.Min(rowH * 0.48f, colW * 0.54f)));

            using (Font fDay = new Font("Microsoft YaHei UI", dayFontPx, FontStyle.Regular, GraphicsUnit.Pixel))
            using (Font fDayBold = new Font("Microsoft YaHei UI", dayFontPx, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fSub = new Font("Microsoft YaHei UI", Math.Max(8f, 8.8f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (StringFormat sfC = CreateTypoFormat(StringAlignment.Center, StringAlignment.Center))
            {
                for (int row = 0; row < 6; row++)
                {
                    for (int col = 0; col < 7; col++)
                    {
                        DateTime d = cursor;
                        cursor = cursor.AddDays(1);
                        string dateKey = d.ToString("yyyy-MM-dd");
                        bool inMonth = d.Month == state.CalendarMonth && d.Year == state.CalendarYear;
                        bool isToday = d == today;
                        bool isSelected = d == state.SelectedDate;
                        bool hasNote = data.CalendarNotes.ContainsKey(dateKey);
                        bool hov = IsHovered(state, "cal_day", dateKey);

                        Rectangle cellR = new Rectangle(
                            area.X + (int)Math.Floor(col * colW) + 1,
                            gridTop + weekH + (int)Math.Floor(row * rowH) + 1,
                            Math.Max(8, (int)Math.Floor(colW) - 2),
                            Math.Max(8, (int)Math.Floor(rowH) - 2));
                        AddHit(state, cellR, "cal_day", dateKey);

                        int rad = Math.Max(4, Math.Min(cellR.Width, cellR.Height) / 3);
                        if (isToday)
                        {
                            using (GraphicsPath p = FenceChromeForm.CreateRoundRectPath(cellR, rad))
                            using (Brush ab = new SolidBrush(Color.FromArgb(228, theme.AccentColor)))
                                g.FillPath(ab, p);
                        }
                        else if (isSelected || hov)
                        {
                            using (GraphicsPath p = FenceChromeForm.CreateRoundRectPath(cellR, rad))
                            using (Brush hb = new SolidBrush(SoftPillFill(theme, hov)))
                            {
                                g.FillPath(hb, p);
                                if (isSelected)
                                {
                                    using (Pen sp = new Pen(Color.FromArgb(200, theme.AccentColor), Math.Max(1.2f, 1.4f * dpi)))
                                        g.DrawPath(sp, p);
                                }
                            }
                        }

                        Color fg = isToday
                            ? AccentOnText(theme.AccentColor)
                            : (!inMonth
                                ? MutedInk(theme, 85)
                                : (col >= 5 ? Color.FromArgb(230, BodyInk(theme).R, BodyInk(theme).G, BodyInk(theme).B) : BodyInk(theme)));

                        string hol = inMonth ? GetSolarHoliday(d.Month, d.Day) : null;
                        RectangleF dayRect = showSub && hol != null
                            ? new RectangleF(cellR.X, cellR.Y + 1, cellR.Width, cellR.Height * 0.60f)
                            : new RectangleF(cellR.X, cellR.Y, cellR.Width, cellR.Height - (hasNote ? 3 : 0));

                        using (Brush fb = new SolidBrush(fg))
                            g.DrawString(d.Day.ToString(), (isToday || isSelected) ? fDayBold : fDay, fb, dayRect, sfC);

                        if (showSub && hol != null)
                        {
                            Color hc = isToday ? Color.FromArgb(230, fg) : Color.FromArgb(215, theme.AccentColor);
                            using (Brush hbr = new SolidBrush(hc))
                                g.DrawString(hol, fSub, hbr, new RectangleF(cellR.X, cellR.Y + cellR.Height * 0.56f, cellR.Width, cellR.Height * 0.40f), sfC);
                        }

                        if (hasNote)
                        {
                            int dotSz = Math.Max(3, (int)Math.Round(3.8f * dpi));
                            Color dc = isToday ? fg : theme.AccentColor;
                            using (Brush db = new SolidBrush(dc))
                                g.FillEllipse(db, cellR.X + (cellR.Width - dotSz) / 2, cellR.Bottom - dotSz - 1, dotSz, dotSz);
                        }
                    }
                }
            }

            // Bottom schedule preview / quick add strip
            if (noteBarH > 0)
            {
                Rectangle noteR = new Rectangle(area.X, area.Bottom - noteBarH, area.Width, noteBarH);
                string selKey = state.SelectedDate.ToString("yyyy-MM-dd");
                string noteText;
                bool hasSelNote = data.CalendarNotes.TryGetValue(selKey, out noteText) && !string.IsNullOrWhiteSpace(noteText);
                bool hovNote = IsHovered(state, "cal_edit_note", selKey);
                AddHit(state, noteR, "cal_edit_note", selKey);

                using (GraphicsPath np = FenceChromeForm.CreateRoundRectPath(noteR, Math.Max(6, (int)(7 * dpi))))
                using (Brush nb = new SolidBrush(hovNote ? SoftPillFill(theme, true) : SoftCardFill(theme)))
                using (Pen border = new Pen(SubtleHairline(theme), 1f))
                {
                    g.FillPath(nb, np);
                    g.DrawPath(border, np);
                }

                int pad = Math.Max(8, (int)(9 * dpi));
                string prefix = state.SelectedDate.ToString("M月d日");
                string display = hasSelNote ? (prefix + " · " + noteText) : (prefix + " · 点击添加日程…");
                using (Font fn = new Font("Microsoft YaHei UI", Math.Max(10.5f, 11.8f * dpi), hasSelNote ? FontStyle.Regular : FontStyle.Regular, GraphicsUnit.Pixel))
                using (Brush fb = new SolidBrush(hasSelNote ? BodyInk(theme) : MutedInk(theme, 145)))
                using (StringFormat sfL = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                    g.DrawString(display, fn, fb, new Rectangle(noteR.X + pad, noteR.Y, Math.Max(16, noteR.Width - pad * 2), noteR.Height), sfL);
            }
        }

        // ==================== 2. TODO WIDGET ====================
        private static void DrawTodo(Graphics g, WidgetCardData data, Rectangle area, FenceTheme theme, float dpi, WidgetRuntimeState state)
        {
            int total = data.TodoItems.Count;
            int done = data.TodoItems.Count(it => it.Done);
            bool compactW = area.Width < (int)Math.Round(180 * dpi);
            bool compactH = area.Height < (int)Math.Round(140 * dpi);

            int topH = (compactW || compactH) ? Math.Max(22, (int)Math.Round(24 * dpi)) : Math.Max(26, (int)Math.Round(28 * dpi));
            int addW = area.Width < (int)Math.Round(162 * dpi)
                ? Math.Max(28, (int)Math.Round(32 * dpi))
                : Math.Max(46, (int)Math.Round(56 * dpi));
            Rectangle addBtn = new Rectangle(area.Right - addW, area.Y, addW, topH);
            AddHit(state, addBtn, "todo_add");

            using (Font fBtn = new Font("Microsoft YaHei UI", Math.Max(10f, (compactW ? 11f : 11.5f) * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fStat = new Font("Microsoft YaHei UI", Math.Max(9.5f, (compactW ? 10.5f : 11.5f) * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (StringFormat sfStat = new StringFormat { FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
            {
                DrawPillButton(g, addBtn, area.Width < (int)Math.Round(162 * dpi) ? "+" : "+ 添加", fBtn, theme, true, IsHovered(state, "todo_add"), dpi);

                int barRight = addBtn.Left - Math.Max(6, (int)((compactW ? 7 : 10) * dpi));
                string statText = compactW
                    ? string.Format("{0}/{1}", done, total)
                    : (total == 0 ? "0 项待办" : string.Format("{0}/{1} 已完成", done, total));
                using (Brush sb = new SolidBrush(MutedInk(theme, 185)))
                    g.DrawString(statText, fStat, sb, new RectangleF(area.X, area.Y, Math.Max(20, barRight - area.X), topH - 6), sfStat);

                int progY = area.Y + topH - Math.Max(4, (int)(5 * dpi));
                int progH = Math.Max(4, (int)Math.Round(4.5f * dpi));
                int progW = Math.Max(20, barRight - area.X);
                Rectangle progBg = new Rectangle(area.X, progY, progW, progH);
                using (GraphicsPath bp = FenceChromeForm.CreateRoundRectPath(progBg, progH / 2))
                using (Brush bb = new SolidBrush(SubtleHairline(theme)))
                    g.FillPath(bb, bp);

                if (total > 0 && done > 0)
                {
                    int fillW = Math.Max(progH, (int)Math.Round(progW * (done / (double)total)));
                    Rectangle progFill = new Rectangle(area.X, progY, Math.Min(progW, fillW), progH);
                    using (GraphicsPath fp = FenceChromeForm.CreateRoundRectPath(progFill, progH / 2))
                    using (Brush fb = new SolidBrush(theme.AccentColor))
                        g.FillPath(fb, fp);
                }
            }

            int listGap = compactH ? Math.Max(4, (int)(5 * dpi)) : Math.Max(6, (int)(8 * dpi));
            Rectangle listRect = new Rectangle(area.X, area.Y + topH + listGap, area.Width, Math.Max(16, area.Height - topH - listGap));
            if (total == 0)
            {
                using (Font fEmpty = new Font("Microsoft YaHei UI", Math.Max(10.5f, (compactW ? 11f : 12f) * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
                using (Brush eb = new SolidBrush(MutedInk(theme, 135)))
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(compactW ? "暂无待办" : "暂无待办\r\n点击右上角「+ 添加」", fEmpty, eb, listRect, sf);
                return;
            }

            // Sort active first (priority desc), completed below
            var ordered = data.TodoItems
                .Select((item, idx) => new { Item = item, Index = idx })
                .OrderBy(x => x.Item.Done ? 1 : 0)
                .ThenByDescending(x => x.Item.Priority)
                .ThenBy(x => x.Index)
                .Select(x => x.Item)
                .ToList();

            int rowH = (compactH || compactW) ? Math.Max(24, (int)Math.Round(26 * dpi)) : Math.Max(28, (int)Math.Round(32 * dpi));
            int rowGap = (compactH || compactW) ? Math.Max(3, (int)Math.Round(4 * dpi)) : Math.Max(4, (int)Math.Round(5 * dpi));
            int totalH = ordered.Count * (rowH + rowGap) - rowGap;
            state.MaxScrollPx = Math.Max(0, totalH - listRect.Height);
            state.ScrollOffsetPx = Math.Max(0, Math.Min(state.MaxScrollPx, state.ScrollOffsetPx));

            GraphicsState saved = g.Save();
            g.SetClip(listRect, CombineMode.Intersect);
            try
            {
                int y = listRect.Y - state.ScrollOffsetPx;
                int checkSz = (compactH || compactW) ? Math.Max(13, (int)Math.Round(15 * dpi)) : Math.Max(15, (int)Math.Round(17 * dpi));
                int delSz = compactW ? Math.Max(16, (int)Math.Round(17 * dpi)) : Math.Max(18, (int)Math.Round(20 * dpi));
                int prioSz = compactW ? Math.Max(7, (int)Math.Round(8 * dpi)) : Math.Max(8, (int)Math.Round(9 * dpi));

                using (Font fItem = new Font("Microsoft YaHei UI", Math.Max(10.5f, (compactW ? 11.5f : 12.5f) * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
                using (Font fDone = new Font("Microsoft YaHei UI", Math.Max(10.5f, (compactW ? 11.5f : 12.5f) * dpi), FontStyle.Strikeout, GraphicsUnit.Pixel))
                using (Font fDel = new Font("Microsoft YaHei UI", Math.Max(10.5f, 12f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
                using (StringFormat sfL = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                using (StringFormat sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    foreach (var item in ordered)
                    {
                        Rectangle rowR = new Rectangle(listRect.X, y, listRect.Width, rowH);
                        y += rowH + rowGap;
                        if (rowR.Bottom < listRect.Top || rowR.Top > listRect.Bottom) continue;

                        bool rowHov = IsHovered(state, "todo_edit", item.Id) ||
                                      IsHovered(state, "todo_toggle", item.Id) ||
                                      IsHovered(state, "todo_prio", item.Id) ||
                                      IsHovered(state, "todo_del", item.Id);

                        using (GraphicsPath rp = FenceChromeForm.CreateRoundRectPath(rowR, Math.Max(5, (int)(6 * dpi))))
                        using (Brush rb = new SolidBrush(rowHov ? SoftPillFill(theme, true) : SoftCardFill(theme)))
                            g.FillPath(rb, rp);

                        int edgePad = compactW ? Math.Max(5, (int)(6 * dpi)) : Math.Max(7, (int)(8 * dpi));
                        Rectangle checkR = new Rectangle(rowR.X + edgePad, rowR.Y + (rowH - checkSz) / 2, checkSz, checkSz);
                        Rectangle checkHit = Rectangle.Inflate(checkR, 4, 4);
                        Rectangle delR = new Rectangle(rowR.Right - delSz - Math.Max(4, (int)(5 * dpi)), rowR.Y + (rowH - delSz) / 2, delSz, delSz);
                        Rectangle prioR = new Rectangle(
                            (compactW && !rowHov ? rowR.Right - Math.Max(5, (int)(6 * dpi)) : delR.Left - Math.Max(4, (int)(6 * dpi))) - prioSz,
                            rowR.Y + (rowH - prioSz) / 2, prioSz, prioSz);
                        Rectangle prioHit = Rectangle.Inflate(prioR, 4, 5);
                        int textRightLimit = (compactW && !rowHov && item.Priority == 0) ? (rowR.Right - edgePad) : (prioHit.Left - Math.Max(4, (int)(5 * dpi)));
                        Rectangle textR = new Rectangle(checkR.Right + edgePad, rowR.Y, Math.Max(16, textRightLimit - (checkR.Right + edgePad)), rowH);

                        Rectangle clipRow = Rectangle.Intersect(rowR, listRect);
                        if (clipRow.Height > 4)
                        {
                            AddHit(state, Rectangle.Intersect(textR, listRect), "todo_edit", item.Id);
                            AddHit(state, Rectangle.Intersect(checkHit, listRect), "todo_toggle", item.Id);
                            AddHit(state, Rectangle.Intersect(prioHit, listRect), "todo_prio", item.Id);
                            AddHit(state, Rectangle.Intersect(delR, listRect), "todo_del", item.Id);
                        }

                        // Circular checkbox
                        if (item.Done)
                        {
                            using (Brush ab = new SolidBrush(theme.AccentColor))
                                g.FillEllipse(ab, checkR);
                            using (Pen cp = new Pen(AccentOnText(theme.AccentColor), Math.Max(1.5f, 1.8f * dpi)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                            {
                                g.DrawLines(cp, new[]
                                {
                                    new Point(checkR.X + (int)(checkR.Width * 0.25f), checkR.Y + (int)(checkR.Height * 0.52f)),
                                    new Point(checkR.X + (int)(checkR.Width * 0.44f), checkR.Y + (int)(checkR.Height * 0.72f)),
                                    new Point(checkR.X + (int)(checkR.Width * 0.76f), checkR.Y + (int)(checkR.Height * 0.30f))
                                });
                            }
                        }
                        else
                        {
                            Color ring = IsHovered(state, "todo_toggle", item.Id) ? theme.AccentColor : MutedInk(theme, 150);
                            using (Pen rp = new Pen(ring, Math.Max(1.4f, 1.5f * dpi)))
                                g.DrawEllipse(rp, checkR);
                        }

                        // Text
                        using (Brush tb = new SolidBrush(item.Done ? MutedInk(theme, 120) : BodyInk(theme)))
                            g.DrawString(item.Text, item.Done ? fDone : fItem, tb, textR, sfL);

                        // Priority dot (normal subtle, high amber, urgent coral)
                        Color prioColor = item.Priority == 2
                            ? Color.FromArgb(235, 232, 82, 72)
                            : (item.Priority == 1 ? Color.FromArgb(235, 238, 158, 36) : MutedInk(theme, rowHov ? 90 : 42));
                        using (Brush pb = new SolidBrush(prioColor))
                            g.FillEllipse(pb, prioR);

                        // Delete × button
                        if (rowHov)
                        {
                            Color delFg = IsHovered(state, "todo_del", item.Id) ? Color.FromArgb(230, 224, 68, 62) : MutedInk(theme, 165);
                            using (Brush db = new SolidBrush(delFg))
                                g.DrawString("×", fDel, db, delR, sfC);
                        }
                    }
                }
            }
            finally
            {
                g.Restore(saved);
            }
        }

        // ==================== 3. NOTE WIDGET ====================
        private static void DrawNote(Graphics g, WidgetCardData data, Rectangle area, FenceTheme theme, float dpi, WidgetRuntimeState state)
        {
            bool ultraCompact = area.Width < (int)Math.Round(108 * dpi) || area.Height < (int)Math.Round(86 * dpi);
            bool compactFooter = !ultraCompact && area.Width < (int)Math.Round(162 * dpi);
            int footH = ultraCompact ? 0 : (area.Height < (int)Math.Round(120 * dpi) ? Math.Max(20, (int)Math.Round(22 * dpi)) : Math.Max(24, (int)Math.Round(26 * dpi)));
            int footGap = ultraCompact ? 0 : Math.Max(5, (int)(6 * dpi));
            Rectangle textBoxR = new Rectangle(area.X, area.Y, area.Width, Math.Max(20, area.Height - footH - footGap));
            AddHit(state, textBoxR, "note_edit");

            // Subtle frosted note sheet + left accent stripe
            using (GraphicsPath bp = FenceChromeForm.CreateRoundRectPath(textBoxR, Math.Max(6, (int)((ultraCompact ? 6 : 8) * dpi))))
            using (Brush bg = new SolidBrush(IsHovered(state, "note_edit") ? SoftPillFill(theme, true) : SoftCardFill(theme)))
            using (Pen border = new Pen(SubtleHairline(theme), 1f))
            {
                g.FillPath(bg, bp);
                g.DrawPath(border, bp);
            }

            int stripeW = Math.Max(2, (int)Math.Round((ultraCompact ? 2.5f : 3f) * dpi));
            int stripePad = Math.Max(5, (int)Math.Round((ultraCompact ? 6 : 9) * dpi));
            if (textBoxR.Height > stripePad * 2 + 8)
            {
                using (GraphicsPath sp = FenceChromeForm.CreateRoundRectPath(
                    new Rectangle(textBoxR.X + Math.Max(4, (int)((ultraCompact ? 4 : 6) * dpi)), textBoxR.Y + stripePad, stripeW, textBoxR.Height - stripePad * 2),
                    Math.Max(1, stripeW / 2)))
                using (Brush sb = new SolidBrush(Color.FromArgb(190, theme.AccentColor)))
                    g.FillPath(sb, sp);
            }

            int padL = ultraCompact ? Math.Max(9, (int)Math.Round(10 * dpi)) : Math.Max(14, (int)Math.Round(16 * dpi));
            int padR = ultraCompact ? Math.Max(5, (int)Math.Round(6 * dpi)) : Math.Max(9, (int)Math.Round(10 * dpi));
            int padT = ultraCompact ? Math.Max(5, (int)Math.Round(6 * dpi)) : Math.Max(8, (int)Math.Round(9 * dpi));
            Rectangle viewR = new Rectangle(textBoxR.X + padL, textBoxR.Y + padT, Math.Max(16, textBoxR.Width - padL - padR), Math.Max(12, textBoxR.Height - padT * 2));

            string raw = data.NoteText ?? "";
            bool empty = string.IsNullOrWhiteSpace(raw);
            string display = empty ? (ultraCompact ? "点击编辑…" : "点击此处记下灵感、备忘或临时片段…") : raw;

            using (Font fNote = new Font("Microsoft YaHei UI", Math.Max(10.5f, (ultraCompact ? 11.5f : 13f) * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            {
                SizeF measured = g.MeasureString(display, fNote, viewR.Width);
                int contentH = (int)Math.Ceiling(measured.Height) + 6;
                state.MaxScrollPx = Math.Max(0, contentH - viewR.Height);
                state.ScrollOffsetPx = Math.Max(0, Math.Min(state.MaxScrollPx, state.ScrollOffsetPx));

                GraphicsState saved = g.Save();
                g.SetClip(viewR, CombineMode.Intersect);
                try
                {
                    using (Brush tb = new SolidBrush(empty ? MutedInk(theme, 130) : BodyInk(theme)))
                        g.DrawString(display, fNote, tb, new RectangleF(viewR.X, viewR.Y - state.ScrollOffsetPx, viewR.Width, Math.Max(viewR.Height, contentH)));
                }
                finally { g.Restore(saved); }
            }

            if (ultraCompact) return;

            // Footer utility bar (auto-hides char count on narrow cards so Copy/Edit buttons never collide)
            int gap = Math.Max(4, (int)Math.Round((compactFooter ? 5 : 6) * dpi));
            int btnW = compactFooter
                ? Math.Max(34, (area.Width - gap) / 2)
                : Math.Max(42, (int)Math.Round(48 * dpi));
            Rectangle editBtn = new Rectangle(area.Right - btnW, area.Bottom - footH, btnW, footH);
            Rectangle copyBtn = new Rectangle(editBtn.Left - gap - btnW, area.Bottom - footH, btnW, footH);
            AddHit(state, editBtn, "note_edit");
            AddHit(state, copyBtn, "note_copy");

            using (Font fFoot = new Font("Microsoft YaHei UI", Math.Max(9.5f, (compactFooter ? 10.5f : 11f) * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (Font fBtn = new Font("Microsoft YaHei UI", Math.Max(9.5f, (compactFooter ? 10.5f : 11f) * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            {
                if (!compactFooter)
                {
                    string countText = string.Format("{0} 字", raw.Replace("\r", "").Replace("\n", "").Length);
                    using (Brush cb = new SolidBrush(MutedInk(theme, 150)))
                    using (StringFormat sfL = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                        g.DrawString(countText, fFoot, cb, new Rectangle(area.X + 2, area.Bottom - footH, Math.Max(20, copyBtn.Left - area.X - 6), footH), sfL);
                }

                DrawPillButton(g, copyBtn, "复制", fFoot, theme, false, IsHovered(state, "note_copy"), dpi);
                DrawPillButton(g, editBtn, "编辑", fBtn, theme, true, IsHovered(state, "note_edit"), dpi);
            }
        }

        // ==================== 4. CLOCK & POMODORO WIDGET ====================
        private static void DrawClock(Graphics g, WidgetCardData data, Rectangle area, FenceTheme theme, float dpi, WidgetRuntimeState state)
        {
            state.EnsurePomodoroInitialized(data);
            bool isPomo = string.Equals(data.ClockMode, "pomodoro", StringComparison.OrdinalIgnoreCase);

            bool ultraNarrow = area.Width < (int)Math.Round(112 * dpi);
            bool narrow = area.Width < (int)Math.Round(148 * dpi);
            bool shortH = area.Height < (int)Math.Round(120 * dpi);

            int tabH = (ultraNarrow || shortH) ? Math.Max(19, (int)Math.Round(21 * dpi)) : Math.Max(22, (int)Math.Round(24 * dpi));
            int tabW = Math.Min(area.Width, ultraNarrow ? area.Width : Math.Max(104, (int)Math.Round(132 * dpi)));
            Rectangle tabBar = new Rectangle(area.X + (area.Width - tabW) / 2, area.Y, tabW, tabH);
            Rectangle tabClock = new Rectangle(tabBar.X, tabBar.Y, tabBar.Width / 2, tabH);
            Rectangle tabPomo = new Rectangle(tabClock.Right, tabBar.Y, tabBar.Width - tabClock.Width, tabH);
            AddHit(state, tabClock, "clock_mode", "clock");
            AddHit(state, tabPomo, "clock_mode", "pomodoro");

            using (GraphicsPath tp = FenceChromeForm.CreateRoundRectPath(tabBar, tabH / 2))
            using (Brush bg = new SolidBrush(SoftCardFill(theme)))
                g.FillPath(bg, tp);

            string lblClock = ultraNarrow ? "时" : "时钟";
            string lblPomo = ultraNarrow ? "番" : (narrow ? "专注" : "番茄钟");
            using (Font fTab = new Font("Microsoft YaHei UI", Math.Max(9.5f, (ultraNarrow ? 10f : 11f) * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            {
                DrawPillButton(g, tabClock, lblClock, fTab, theme, !isPomo, IsHovered(state, "clock_mode", "clock"), dpi);
                DrawPillButton(g, tabPomo, lblPomo, fTab, theme, isPomo, IsHovered(state, "clock_mode", "pomodoro"), dpi);
            }

            int bodyGap = shortH ? Math.Max(4, (int)(5 * dpi)) : Math.Max(6, (int)(8 * dpi));
            Rectangle body = new Rectangle(area.X, tabBar.Bottom + bodyGap, area.Width, Math.Max(20, area.Bottom - tabBar.Bottom - bodyGap));
            DateTime now = DateTime.Now;
            state.LastObservedDate = now.Date;

            if (!isPomo)
            {
                // Responsive digital clock: dynamically fits font size to body.Width & adapts cleanly down to double-flush 3x3 (~64px)
                bool showSec = body.Width >= (int)Math.Round(116 * dpi);
                bool stackedDate = body.Width < (int)Math.Round(90 * dpi);
                float timeFontPx = Math.Max(14f, Math.Min(body.Width * (showSec ? 0.25f : 0.36f), body.Height * 0.46f));
                string hm = now.ToString("HH:mm");
                string sec = showSec ? now.ToString(":ss") : "";
                string weekShort = "周" + WeekHeaders[((int)now.DayOfWeek + 6) % 7];
                string dateStr = body.Width >= (int)Math.Round(175 * dpi)
                    ? string.Format("{0}年{1}月{2}日 · {3}", now.Year, now.Month, now.Day, WeekFullNames[(int)now.DayOfWeek])
                    : (body.Width >= (int)Math.Round(112 * dpi)
                        ? string.Format("{0}月{1}日 · {2}", now.Month, now.Day, weekShort)
                        : (stackedDate ? string.Format("{0}/{1}", now.Month, now.Day) : string.Format("{0}/{1} {2}", now.Month, now.Day, weekShort)));

                using (StringFormat sfMeasure = CreateTypoFormat(StringAlignment.Near, StringAlignment.Near))
                using (Font probeTime = new Font("Segoe UI", timeFontPx, FontStyle.Bold, GraphicsUnit.Pixel))
                using (Font probeSec = new Font("Segoe UI", Math.Max(10f, timeFontPx * 0.42f), FontStyle.Regular, GraphicsUnit.Pixel))
                {
                    float wProbe = g.MeasureString(hm, probeTime, PointF.Empty, sfMeasure).Width
                        + (showSec ? g.MeasureString(sec, probeSec, PointF.Empty, sfMeasure).Width : 0f);
                    if (wProbe > body.Width - 2 && wProbe > 1f)
                        timeFontPx = Math.Max(12f, timeFontPx * ((body.Width - 2) / wProbe));
                }
                float secFontPx = Math.Max(10f, timeFontPx * 0.42f);

                using (Font fTime = new Font("Segoe UI", timeFontPx, FontStyle.Bold, GraphicsUnit.Pixel))
                using (Font fSec = new Font("Segoe UI", secFontPx, FontStyle.Regular, GraphicsUnit.Pixel))
                using (Font fDate = new Font("Microsoft YaHei UI", Math.Max(9.5f, (ultraNarrow ? 10.5f : 12.5f) * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
                using (StringFormat sfTypo = CreateTypoFormat(StringAlignment.Near, StringAlignment.Near))
                using (StringFormat sfC = CreateTypoFormat(StringAlignment.Center, StringAlignment.Center, true))
                {
                    SizeF szHm = g.MeasureString(hm, fTime, PointF.Empty, sfTypo);
                    SizeF szSec = showSec ? g.MeasureString(sec, fSec, PointF.Empty, sfTypo) : SizeF.Empty;
                    float totalW = showSec ? (szHm.Width + szSec.Width) : szHm.Width;
                    float startX = body.X + (body.Width - totalW) / 2f;
                    bool showDayBar = body.Height >= (int)(110 * dpi) && body.Width >= (int)(112 * dpi);
                    bool showStackedWeek = stackedDate && body.Height >= (int)Math.Round(66 * dpi);
                    float dateH = Math.Max(14f, (ultraNarrow ? 15f : 20f) * dpi);
                    float weekH = showStackedWeek ? Math.Max(13f, 14f * dpi) : 0f;
                    float blockH = szHm.Height + dateH + weekH + (showDayBar ? 26f * dpi : 2f * dpi);
                    float timeY = body.Y + Math.Max(0f, (body.Height - blockH) / 2f);

                    using (Brush tb = new SolidBrush(BodyInk(theme)))
                        g.DrawString(hm, fTime, tb, startX, timeY, sfTypo);
                    if (showSec)
                    {
                        using (Brush sb = new SolidBrush(MutedInk(theme, 155)))
                            g.DrawString(sec, fSec, sb, startX + szHm.Width, timeY + (szHm.Height - szSec.Height) * 0.72f, sfTypo);
                    }

                    RectangleF dateRect = new RectangleF(body.X, timeY + szHm.Height + Math.Max(1, 2 * dpi), body.Width, dateH);
                    using (Brush db = new SolidBrush(MutedInk(theme, 195)))
                        g.DrawString(dateStr, fDate, db, dateRect, sfC);

                    if (showStackedWeek)
                    {
                        RectangleF weekRect = new RectangleF(body.X, dateRect.Bottom, body.Width, weekH);
                        using (Brush wb = new SolidBrush(MutedInk(theme, 150)))
                            g.DrawString(weekShort, fDate, wb, weekRect, sfC);
                    }

                    if (showDayBar)
                    {
                        double dayFrac = (now.Hour * 3600 + now.Minute * 60 + now.Second) / 86400.0;
                        int barH = Math.Max(5, (int)Math.Round(5.5f * dpi));
                        int barW = Math.Max(40, body.Width - Math.Max(16, (int)(20 * dpi)));
                        int barX = body.X + (body.Width - barW) / 2;
                        int barY = body.Bottom - barH - Math.Max(2, (int)(3 * dpi));
                        Rectangle bgBar = new Rectangle(barX, barY, barW, barH);
                        using (GraphicsPath bp = FenceChromeForm.CreateRoundRectPath(bgBar, barH / 2))
                        using (Brush bb = new SolidBrush(SubtleHairline(theme)))
                            g.FillPath(bb, bp);
                        int fillW = Math.Max(barH, (int)Math.Round(barW * dayFrac));
                        using (GraphicsPath fp = FenceChromeForm.CreateRoundRectPath(new Rectangle(barX, barY, Math.Min(barW, fillW), barH), barH / 2))
                        using (Brush fb = new SolidBrush(theme.AccentColor))
                            g.FillPath(fb, fp);

                        using (Font fTiny = new Font("Microsoft YaHei UI", Math.Max(9.5f, 10.5f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
                        using (Brush lb = new SolidBrush(MutedInk(theme, 145)))
                            g.DrawString(string.Format("今日已过 {0}%", (int)Math.Round(dayFrac * 100)), fTiny, lb,
                                new RectangleF(body.X, barY - Math.Max(15, 17 * dpi), body.Width, 16 * dpi), sfC);
                    }
                }
            }
            else
            {
                int mm = Math.Max(0, state.PomodoroRemainingSec) / 60;
                int ss = Math.Max(0, state.PomodoroRemainingSec) % 60;
                string remainStr = string.Format("{0:D2}:{1:D2}", mm, ss);
                string statusStr = state.PomodoroRunning ? (state.PomodoroIsBreak ? "休息中" : "专注中") : (state.PomodoroIsBreak ? "休息暂停" : "准备专注");
                int todayDone = string.Equals(data.PomodoroCompletedDate, now.ToString("yyyy-MM-dd"), StringComparison.Ordinal) ? data.PomodoroCompletedToday : 0;
                double frac = state.PomodoroTotalSec > 0 ? (double)state.PomodoroRemainingSec / state.PomodoroTotalSec : 0.0;
                double clampedFrac = Math.Max(0.0, Math.Min(1.0, frac));
                Color arcColor = state.PomodoroIsBreak ? Color.FromArgb(230, 42, 178, 120) : theme.AccentColor;

                // Layout A: Wide-short strip (e.g. 4x3 / 5x3) -> crisp horizontal split (ring left, controls right)
                if (body.Width >= (int)Math.Round(136 * dpi) && body.Height < (int)Math.Round(98 * dpi))
                {
                    int ringDiam = Math.Max(42, Math.Min(body.Height - 4, (int)Math.Round(70 * dpi)));
                    int ringX = body.X + Math.Max(2, (int)(4 * dpi));
                    int ringY = body.Y + (body.Height - ringDiam) / 2;
                    Rectangle ringR = new Rectangle(ringX, ringY, ringDiam, ringDiam);
                    float ringStroke = Math.Max(3.5f, 4.5f * dpi);
                    using (Pen trackPen = new Pen(SubtleHairline(theme), ringStroke))
                        g.DrawEllipse(trackPen, ringR);
                    float sweep = (float)(clampedFrac * 360.0);
                    if (sweep > 0.5f)
                    {
                        using (Pen arcPen = new Pen(arcColor, ringStroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            g.DrawArc(arcPen, ringR, -90f, sweep);
                    }
                    using (Font fRing = new Font("Segoe UI", Math.Max(11f, Math.Min(ringDiam * 0.27f, 17f * dpi)), FontStyle.Bold, GraphicsUnit.Pixel))
                    using (Brush nb = new SolidBrush(BodyInk(theme)))
                    using (StringFormat sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString(remainStr, fRing, nb, ringR, sfC);

                    int rightX = ringR.Right + Math.Max(8, (int)(10 * dpi));
                    int rightW = Math.Max(48, body.Right - rightX);
                    int ctrlH = Math.Max(22, (int)Math.Round(24 * dpi));
                    int gap = Math.Max(4, (int)(5 * dpi));
                    int statH = Math.Max(16, (int)Math.Round(18 * dpi));
                    int stackTop = body.Y + Math.Max(0, (body.Height - (statH + gap + ctrlH)) / 2);

                    using (Font fSub = new Font("Microsoft YaHei UI", Math.Max(9.5f, 11f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
                    using (Brush sb = new SolidBrush(MutedInk(theme, 180)))
                    using (StringFormat sfL = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                        g.DrawString(todayDone > 0 ? string.Format("{0} · ×{1}", statusStr, todayDone) : statusStr, fSub, sb,
                            new Rectangle(rightX, stackTop, rightW, statH), sfL);

                    int resetW = Math.Max(30, Math.Min((int)(44 * dpi), (rightW - gap) * 42 / 100));
                    int mainW = Math.Max(32, rightW - gap - resetW);
                    Rectangle startBtn = new Rectangle(rightX, stackTop + statH + gap, mainW, ctrlH);
                    Rectangle resetBtn = new Rectangle(startBtn.Right + gap, startBtn.Y, resetW, ctrlH);
                    AddHit(state, startBtn, "pomo_toggle");
                    AddHit(state, resetBtn, "pomo_reset");

                    bool iconBtns = rightW < (int)Math.Round(96 * dpi);
                    using (Font fCtrl = new Font("Microsoft YaHei UI", Math.Max(9.5f, 11f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
                    using (Font fReset = new Font("Microsoft YaHei UI", Math.Max(9.5f, 10.5f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
                    {
                        DrawPillButton(g, startBtn, iconBtns ? (state.PomodoroRunning ? "⏸" : "▶") : (state.PomodoroRunning ? "暂停" : "开始"), fCtrl, theme, true, IsHovered(state, "pomo_toggle"), dpi);
                        DrawPillButton(g, resetBtn, iconBtns ? "↺" : "重置", fReset, theme, false, IsHovered(state, "pomo_reset"), dpi);
                    }
                    return;
                }

                // Layout B: Ultra-mini tile (e.g. 3x3 square) -> crisp time + progress bar + icon action pills
                if (body.Width < (int)Math.Round(136 * dpi) && body.Height < (int)Math.Round(112 * dpi))
                {
                    int ctrlH = Math.Max(20, (int)Math.Round(22 * dpi));
                    int gap = Math.Max(4, (int)(4 * dpi));
                    int barH = Math.Max(4, (int)Math.Round(4.5f * dpi));
                    float numPx = Math.Max(14f, Math.Min(body.Width * 0.28f, (body.Height - ctrlH - barH - gap * 3) * 0.65f));
                    using (Font probe = new Font("Segoe UI", numPx, FontStyle.Bold, GraphicsUnit.Pixel))
                    {
                        float pw = g.MeasureString(remainStr, probe).Width;
                        if (pw > body.Width - 2 && pw > 1f)
                            numPx = Math.Max(12f, numPx * ((body.Width - 2) / pw));
                    }

                    int ctrlY = body.Bottom - ctrlH;
                    int barY = ctrlY - gap - barH - 2;
                    Rectangle numRect = new Rectangle(body.X, body.Y, body.Width, Math.Max(18, barY - body.Y - 2));
                    using (Font fNum = new Font("Segoe UI", numPx, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (Brush nb = new SolidBrush(BodyInk(theme)))
                    using (StringFormat sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString(remainStr, fNum, nb, numRect, sfC);

                    Rectangle barBg = new Rectangle(body.X + 2, barY, Math.Max(20, body.Width - 4), barH);
                    using (GraphicsPath bp = FenceChromeForm.CreateRoundRectPath(barBg, barH / 2))
                    using (Brush bb = new SolidBrush(SubtleHairline(theme)))
                        g.FillPath(bb, bp);
                    int fillW = (int)Math.Round(barBg.Width * clampedFrac);
                    if (fillW > 2)
                    {
                        using (GraphicsPath fp = FenceChromeForm.CreateRoundRectPath(new Rectangle(barBg.X, barBg.Y, Math.Max(barH, Math.Min(barBg.Width, fillW)), barH), barH / 2))
                        using (Brush fb = new SolidBrush(arcColor))
                            g.FillPath(fb, fp);
                    }

                    int btnW = Math.Max(22, (body.Width - gap) / 2);
                    Rectangle startBtn = new Rectangle(body.X, ctrlY, btnW, ctrlH);
                    Rectangle resetBtn = new Rectangle(startBtn.Right + gap, ctrlY, body.Right - (startBtn.Right + gap), ctrlH);
                    AddHit(state, startBtn, "pomo_toggle");
                    AddHit(state, resetBtn, "pomo_reset");

                    bool useSymbols = btnW < (int)Math.Round(38 * dpi);
                    using (Font fCtrl = new Font("Microsoft YaHei UI", Math.Max(9.5f, 10.5f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
                    {
                        DrawPillButton(g, startBtn, useSymbols ? (state.PomodoroRunning ? "⏸" : "▶") : (state.PomodoroRunning ? "暂停" : "开始"), fCtrl, theme, true, IsHovered(state, "pomo_toggle"), dpi);
                        DrawPillButton(g, resetBtn, useSymbols ? "↺" : "重置", fCtrl, theme, false, IsHovered(state, "pomo_reset"), dpi);
                    }
                    return;
                }

                // Layout C: Standard / Tall circular Pomodoro arc + controls
                int ctrlHStd = Math.Max(22, (int)Math.Round(26 * dpi));
                int presetH = (body.Height >= (int)(135 * dpi) && body.Width >= (int)(122 * dpi)) ? Math.Max(20, (int)Math.Round(22 * dpi)) : 0;
                int ringSpaceH = Math.Max(42, body.Height - ctrlHStd - (presetH > 0 ? presetH + (int)(10 * dpi) : 0) - Math.Max(6, (int)(8 * dpi)));
                int ringDiamStd = Math.Max(42, Math.Min(body.Width - Math.Max(8, (int)(14 * dpi)), ringSpaceH));
                Rectangle ringRStd = new Rectangle(body.X + (body.Width - ringDiamStd) / 2, body.Y, ringDiamStd, ringDiamStd);

                float ringStrokeStd = Math.Max(3.5f, Math.Min(5.5f * dpi, ringDiamStd * 0.08f));
                using (Pen trackPen = new Pen(SubtleHairline(theme), ringStrokeStd))
                    g.DrawEllipse(trackPen, ringRStd);

                float sweepStd = (float)(clampedFrac * 360.0);
                if (sweepStd > 0.5f)
                {
                    using (Pen arcPen = new Pen(arcColor, ringStrokeStd) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawArc(arcPen, ringRStd, -90f, sweepStd);
                }

                bool showRingSub = ringDiamStd >= (int)Math.Round(66 * dpi);
                float numPxStd = Math.Max(12f, Math.Min(ringDiamStd * 0.27f, 28f * dpi));
                using (Font fNum = new Font("Segoe UI", numPxStd, FontStyle.Bold, GraphicsUnit.Pixel))
                using (Font fSub = new Font("Microsoft YaHei UI", Math.Max(8.5f, 10.5f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
                using (StringFormat sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                {
                    using (Brush nb = new SolidBrush(BodyInk(theme)))
                        g.DrawString(remainStr, fNum, nb,
                            showRingSub
                                ? new RectangleF(ringRStd.X, ringRStd.Y + ringDiamStd * 0.24f, ringDiamStd, ringDiamStd * 0.42f)
                                : (RectangleF)ringRStd, sfC);
                    if (showRingSub)
                    {
                        using (Brush sb = new SolidBrush(MutedInk(theme, 165)))
                            g.DrawString(todayDone > 0 ? string.Format("{0} · ×{1}", statusStr, todayDone) : statusStr, fSub, sb,
                                new RectangleF(ringRStd.X + 4, ringRStd.Y + ringDiamStd * 0.62f, ringDiamStd - 8, ringDiamStd * 0.24f), sfC);
                    }
                }

                // Controls row (clamped cleanly within body.Width)
                int gapStd = Math.Max(4, (int)(6 * dpi));
                int maxCtrlW = Math.Max(52, body.Width);
                int mainWStd = Math.Min((int)Math.Round(66 * dpi), Math.Max(28, (maxCtrlW - gapStd) * 56 / 100));
                int resetWStd = Math.Min((int)Math.Round(48 * dpi), Math.Max(24, maxCtrlW - gapStd - mainWStd));
                int ctrlTotalW = mainWStd + gapStd + resetWStd;
                int ctrlYStd = body.Bottom - ctrlHStd;
                Rectangle startBtnStd = new Rectangle(body.X + (body.Width - ctrlTotalW) / 2, ctrlYStd, mainWStd, ctrlHStd);
                Rectangle resetBtnStd = new Rectangle(startBtnStd.Right + gapStd, ctrlYStd, resetWStd, ctrlHStd);
                AddHit(state, startBtnStd, "pomo_toggle");
                AddHit(state, resetBtnStd, "pomo_reset");

                bool compactCtrl = mainWStd < (int)Math.Round(42 * dpi);
                using (Font fCtrl = new Font("Microsoft YaHei UI", Math.Max(9.5f, 11.5f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
                using (Font fPreset = new Font("Microsoft YaHei UI", Math.Max(9f, 10.5f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
                {
                    DrawPillButton(g, startBtnStd, compactCtrl ? (state.PomodoroRunning ? "⏸" : "▶") : (state.PomodoroRunning ? "暂停" : "开始"), fCtrl, theme, true, IsHovered(state, "pomo_toggle"), dpi);
                    DrawPillButton(g, resetBtnStd, compactCtrl ? "↺" : "重置", fPreset, theme, false, IsHovered(state, "pomo_reset"), dpi);

                    if (presetH > 0)
                    {
                        int py = ctrlYStd - presetH - Math.Max(5, (int)(6 * dpi));
                        int pw = Math.Max(32, Math.Min((body.Width - gapStd * 2) / 3, (int)(54 * dpi)));
                        int pTotal = pw * 3 + gapStd * 2;
                        int px = body.X + (body.Width - pTotal) / 2;
                        Rectangle p25 = new Rectangle(px, py, pw, presetH);
                        Rectangle p5 = new Rectangle(p25.Right + gapStd, py, pw, presetH);
                        Rectangle p15 = new Rectangle(p5.Right + gapStd, py, pw, presetH);
                        AddHit(state, p25, "pomo_preset", "25");
                        AddHit(state, p5, "pomo_preset", "5");
                        AddHit(state, p15, "pomo_preset", "15");
                        bool shortPreset = pw < (int)Math.Round(46 * dpi);
                        DrawPillButton(g, p25, shortPreset ? "25分" : "专注25", fPreset, theme, false, IsHovered(state, "pomo_preset", "25"), dpi);
                        DrawPillButton(g, p5, shortPreset ? "5分" : "短休5", fPreset, theme, false, IsHovered(state, "pomo_preset", "5"), dpi);
                        DrawPillButton(g, p15, shortPreset ? "15分" : "长休15", fPreset, theme, false, IsHovered(state, "pomo_preset", "15"), dpi);
                    }
                }
            }
        }

        // ==================== 5. COUNTDOWN WIDGET ====================
        public static int ComputeCountdownDays(string targetDateStr, DateTime today)
        {
            DateTime dt;
            if (!DateTime.TryParse(targetDateStr, out dt)) return 0;
            return (int)(dt.Date - today.Date).TotalDays;
        }

        private static void DrawCountdown(Graphics g, WidgetCardData data, Rectangle area, FenceTheme theme, float dpi, WidgetRuntimeState state)
        {
            DateTime today = DateTime.Today;
            state.LastObservedDate = today;

            bool miniMode = area.Width < (int)Math.Round(135 * dpi) || area.Height < (int)Math.Round(118 * dpi);
            if (miniMode)
            {
                if (data.CountdownItems.Count == 0)
                {
                    int bw = Math.Min(Math.Max(44, area.Width - 8), (int)Math.Round(72 * dpi));
                    int bh = Math.Max(24, (int)Math.Round(26 * dpi));
                    Rectangle addPill = new Rectangle(area.X + (area.Width - bw) / 2, area.Y + (area.Height - bh) / 2, bw, bh);
                    AddHit(state, addPill, "cd_add");
                    using (Font fBtn = new Font("Microsoft YaHei UI", Math.Max(10f, 11f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
                        DrawPillButton(g, addPill, bw < 56 * dpi ? "+" : "+ 添加", fBtn, theme, true, IsHovered(state, "cd_add"), dpi);
                    return;
                }

                var heroMini = data.CountdownItems[0];
                int miniDays = ComputeCountdownDays(heroMini.TargetDate, today);
                Rectangle heroRect = area;
                AddHit(state, heroRect, "cd_edit", heroMini.Id);

                bool miniHov = IsHovered(state, "cd_edit", heroMini.Id) || IsHovered(state, "cd_add");
                using (GraphicsPath hp = FenceChromeForm.CreateRoundRectPath(heroRect, Math.Max(7, (int)(9 * dpi))))
                using (Brush hb = new SolidBrush(miniHov ? SoftPillFill(theme, true) : SoftCardFill(theme)))
                using (Pen border = new Pen(SubtleHairline(theme), 1f))
                {
                    g.FillPath(hb, hp);
                    g.DrawPath(border, hp);
                }

                int miniAddSz = Math.Max(16, (int)Math.Round(18 * dpi));
                Rectangle miniAddBtn = new Rectangle(heroRect.Right - miniAddSz - 4, heroRect.Y + 4, miniAddSz, miniAddSz);
                AddHit(state, miniAddBtn, "cd_add");

                Color mBadgeColor = miniDays == 0
                    ? Color.FromArgb(230, 36, 176, 114)
                    : (miniDays > 0 ? theme.AccentColor : Color.FromArgb(180, 126, 134, 148));
                string mBadgeTxt = miniDays == 0 ? "今天" : (miniDays > 0 ? "还有" : "已过");
                string mNumTxt = miniDays == 0 ? "TODAY" : Math.Abs(miniDays).ToString();

                bool wideShort = heroRect.Width >= (int)Math.Round(145 * dpi);
                int mPad = Math.Max(6, (int)(8 * dpi));
                using (StringFormat sfL = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                using (StringFormat sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                using (StringFormat sfR = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                {
                    if (wideShort)
                    {
                        // Wide-short strip (e.g. 4x3 / 5x3): Title + date on left, big accent number on right
                        int numColW = Math.Max(56, Math.Min((int)(heroRect.Width * 0.44), (int)(110 * dpi)));
                        int leftW = Math.Max(40, heroRect.Width - numColW - mPad * 2 - 4);
                        using (Font fT = new Font("Microsoft YaHei UI", Math.Max(11f, 13f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
                        using (Font fD = new Font("Microsoft YaHei UI", Math.Max(9.5f, 10.5f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
                        {
                            int midY = heroRect.Y + heroRect.Height / 2;
                            using (Brush tb = new SolidBrush(BodyInk(theme)))
                                g.DrawString(heroMini.Title, fT, tb, new Rectangle(heroRect.X + mPad, heroRect.Y + mPad, leftW, Math.Max(18, midY - heroRect.Y - mPad + 4)), sfL);
                            using (Brush db = new SolidBrush(MutedInk(theme, 160)))
                                g.DrawString(mBadgeTxt + " · " + heroMini.TargetDate, fD, db, new Rectangle(heroRect.X + mPad, midY + 2, leftW, Math.Max(16, heroRect.Bottom - midY - mPad)), sfL);
                        }

                        string fullNum = miniDays == 0 ? "TODAY" : (mNumTxt + "天");
                        float nPx = Math.Max(16f, Math.Min(28f * dpi, heroRect.Height * 0.42f));
                        using (Font probe = new Font("Segoe UI", nPx, FontStyle.Bold, GraphicsUnit.Pixel))
                        {
                            float wP = g.MeasureString(fullNum, probe).Width;
                            if (wP > numColW - 4 && wP > 1f)
                                nPx = Math.Max(13f, nPx * ((numColW - 4) / wP));
                        }
                        using (Font fN = new Font("Segoe UI", nPx, FontStyle.Bold, GraphicsUnit.Pixel))
                        using (Brush nb = new SolidBrush(mBadgeColor))
                            g.DrawString(fullNum, fN, nb, new Rectangle(heroRect.Right - numColW - mPad, heroRect.Y + (miniHov ? 10 : 0), numColW, heroRect.Height - (miniHov ? 10 : 0)), sfR);
                    }
                    else
                    {
                        // Ultra-mini 3x3 iOS-style centered hero tile (clean down to ~64px double-flush width!)
                        bool ultraTight = heroRect.Width < (int)Math.Round(96 * dpi);
                        int tightPad = ultraTight ? Math.Max(3, (int)Math.Round(4 * dpi)) : mPad;
                        int titleH = Math.Max(15, (int)Math.Round((ultraTight ? 16 : 18) * dpi));
                        int footH = heroRect.Height >= (int)Math.Round(76 * dpi) ? Math.Max(14, (int)Math.Round(15 * dpi)) : 0;
                        using (StringFormat sfTypoC = CreateTypoFormat(StringAlignment.Center, StringAlignment.Center, true))
                        using (StringFormat sfTypoM = CreateTypoFormat(StringAlignment.Near, StringAlignment.Near))
                        {
                            using (Font fT = new Font("Microsoft YaHei UI", Math.Max(9.5f, (ultraTight ? 10.5f : 11.5f) * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
                            using (Brush tb = new SolidBrush(BodyInk(theme)))
                                g.DrawString(heroMini.Title, fT, tb, new Rectangle(heroRect.X + tightPad, heroRect.Y + Math.Max(4, (int)(5 * dpi)), Math.Max(20, heroRect.Width - tightPad * 2 - (miniHov ? miniAddSz : 0)), titleH), sfTypoC);

                            string bigText = miniDays == 0 ? "TODAY" : (mNumTxt + "天");
                            int numZoneY = heroRect.Y + titleH + Math.Max(2, (int)(3 * dpi));
                            int numZoneH = Math.Max(20, heroRect.Bottom - numZoneY - footH - Math.Max(3, (int)(4 * dpi)));
                            float nPx = Math.Max(14f, Math.Min(26f * dpi, numZoneH * 0.72f));
                            using (Font probe = new Font("Segoe UI", nPx, FontStyle.Bold, GraphicsUnit.Pixel))
                            {
                                float wP = g.MeasureString(bigText, probe, PointF.Empty, sfTypoM).Width;
                                if (wP > heroRect.Width - 6 && wP > 1f)
                                    nPx = Math.Max(11.5f, nPx * ((heroRect.Width - 6) / wP));
                            }
                            using (Font fN = new Font("Segoe UI", nPx, FontStyle.Bold, GraphicsUnit.Pixel))
                            using (Brush nb = new SolidBrush(mBadgeColor))
                                g.DrawString(bigText, fN, nb, new Rectangle(heroRect.X + 2, numZoneY, heroRect.Width - 4, numZoneH), sfTypoC);

                            if (footH > 0)
                            {
                                string shortDate = heroMini.TargetDate.Length >= 10 ? heroMini.TargetDate.Substring(5).Replace('-', '/') : heroMini.TargetDate;
                                string footText = ultraTight
                                    ? (miniDays == 0 ? "就是今天" : ((miniDays > 0 ? "剩 " : "过 ") + shortDate))
                                    : (mBadgeTxt + " · " + shortDate);
                                using (Font fD = new Font("Microsoft YaHei UI", Math.Max(9f, (ultraTight ? 9.5f : 10f) * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
                                using (Brush db = new SolidBrush(MutedInk(theme, 155)))
                                    g.DrawString(footText, fD, db, new Rectangle(heroRect.X + 2, heroRect.Bottom - footH - 3, heroRect.Width - 4, footH), sfTypoC);
                            }
                        }
                    }

                    if (miniHov)
                    {
                        using (Font fPlus = new Font("Microsoft YaHei UI", Math.Max(10f, 11.5f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
                        using (Brush pb = new SolidBrush(IsHovered(state, "cd_add") ? theme.AccentColor : MutedInk(theme, 175)))
                            g.DrawString("+", fPlus, pb, miniAddBtn, sfC);
                    }
                }
                return;
            }

            bool compactW = area.Width < (int)Math.Round(185 * dpi);
            int topH = Math.Max(22, (int)Math.Round((compactW ? 24 : 26) * dpi));
            int addW = compactW ? Math.Max(30, (int)Math.Round(34 * dpi)) : Math.Max(46, (int)Math.Round(56 * dpi));
            Rectangle addBtn = new Rectangle(area.Right - addW, area.Y, addW, topH);
            AddHit(state, addBtn, "cd_add");

            using (Font fBtn = new Font("Microsoft YaHei UI", Math.Max(10f, 11.5f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fMeta = new Font("Microsoft YaHei UI", Math.Max(10f, 11.5f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (StringFormat sfL = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
            {
                DrawPillButton(g, addBtn, compactW ? "+" : "+ 添加", fBtn, theme, true, IsHovered(state, "cd_add"), dpi);
                using (Brush mb = new SolidBrush(MutedInk(theme, 175)))
                    g.DrawString(compactW ? string.Format("{0} 项", data.CountdownItems.Count) : string.Format("共 {0} 个纪念 / 截止日", data.CountdownItems.Count), fMeta, mb,
                        new Rectangle(area.X, area.Y, Math.Max(20, addBtn.Left - area.X - 6), topH), sfL);
            }

            Rectangle body = new Rectangle(area.X, area.Y + topH + Math.Max(6, (int)(8 * dpi)), area.Width, Math.Max(20, area.Height - topH - Math.Max(6, (int)(8 * dpi))));
            if (data.CountdownItems.Count == 0)
            {
                using (Font fEmpty = new Font("Microsoft YaHei UI", Math.Max(10.5f, 12f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
                using (Brush eb = new SolidBrush(MutedInk(theme, 135)))
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString("暂无倒数日\r\n点击「+」设置重要日程", fEmpty, eb, body, sf);
                return;
            }

            // Hero primary countdown card
            var hero = data.CountdownItems[0];
            int heroDays = ComputeCountdownDays(hero.TargetDate, today);
            bool hasMore = data.CountdownItems.Count > 1 && body.Height >= (int)(115 * dpi);
            int heroH = hasMore ? Math.Min((int)Math.Round(body.Height * 0.54), Math.Max(72, (int)(92 * dpi))) : body.Height;
            Rectangle heroR = new Rectangle(body.X, body.Y, body.Width, heroH);
            AddHit(state, heroR, "cd_edit", hero.Id);

            bool heroHov = IsHovered(state, "cd_edit", hero.Id) || IsHovered(state, "cd_del", hero.Id);
            using (GraphicsPath hp = FenceChromeForm.CreateRoundRectPath(heroR, Math.Max(8, (int)(10 * dpi))))
            using (Brush hb = new SolidBrush(heroHov ? SoftPillFill(theme, true) : SoftCardFill(theme)))
            using (Pen border = new Pen(SubtleHairline(theme), 1f))
            {
                g.FillPath(hb, hp);
                g.DrawPath(border, hp);
            }

            int delSz = Math.Max(18, (int)(20 * dpi));
            Rectangle heroDel = new Rectangle(heroR.Right - delSz - 5, heroR.Y + 4, delSz, delSz);
            AddHit(state, heroDel, "cd_del", hero.Id);

            Color badgeColor = heroDays == 0
                ? Color.FromArgb(230, 36, 176, 114)
                : (heroDays > 0 ? theme.AccentColor : Color.FromArgb(180, 126, 134, 148));
            string badgeTxt = heroDays == 0 ? "就是今天" : (heroDays > 0 ? "还有" : "已过");
            string numTxt = heroDays == 0 ? "TODAY" : Math.Abs(heroDays).ToString();

            int pad = Math.Max(8, (int)((compactW ? 8 : 11) * dpi));
            int badgeW = compactW ? Math.Max(30, (int)(36 * dpi)) : Math.Max(34, (int)(44 * dpi));
            int badgeH = Math.Max(18, (int)(20 * dpi));
            float availNumW = Math.Max(36f, heroR.Width - pad * 2 - badgeW - Math.Max(22, (int)(26 * dpi)));
            float heroNumPx = heroDays == 0 ? Math.Max(14f, 20f * dpi) : Math.Max(18f, Math.Min(34f * dpi, heroH * 0.44f));
            using (Font probe = new Font("Segoe UI", heroNumPx, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                float pw = g.MeasureString(numTxt, probe).Width;
                if (pw > availNumW && pw > 1f)
                    heroNumPx = Math.Max(13f, heroNumPx * (availNumW / pw));
            }

            using (Font fTitle = new Font("Microsoft YaHei UI", Math.Max(11f, (compactW ? 12.5f : 13.5f) * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fDate = new Font("Microsoft YaHei UI", Math.Max(9.5f, 11f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (Font fNum = new Font("Segoe UI", heroNumPx, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fUnit = new Font("Microsoft YaHei UI", Math.Max(10f, 11.5f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (StringFormat sfL = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
            using (StringFormat sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                Rectangle titleR = new Rectangle(heroR.X + pad, heroR.Y + Math.Max(6, (int)(7 * dpi)), Math.Max(20, heroDel.Left - heroR.X - pad - 4), Math.Max(18, (int)(22 * dpi)));
                using (Brush tb = new SolidBrush(BodyInk(theme)))
                    g.DrawString(hero.Title, fTitle, tb, titleR, sfL);

                if (heroHov)
                {
                    using (Brush db = new SolidBrush(IsHovered(state, "cd_del", hero.Id) ? Color.FromArgb(230, 224, 68, 62) : MutedInk(theme, 160)))
                        g.DrawString("×", fTitle, db, heroDel, sfC);
                }

                int rowY = titleR.Bottom + Math.Max(2, (int)(3 * dpi));
                Rectangle badgeR = new Rectangle(heroR.X + pad, rowY + Math.Max(4, (heroR.Bottom - rowY - badgeH) / 2 - 4), badgeW, badgeH);
                using (GraphicsPath bp = FenceChromeForm.CreateRoundRectPath(badgeR, badgeH / 2))
                using (Brush bb = new SolidBrush(badgeColor))
                    g.FillPath(bb, bp);
                using (Brush bfg = new SolidBrush(AccentOnText(badgeColor)))
                    g.DrawString(badgeTxt, fDate, bfg, badgeR, sfC);

                SizeF numSz = g.MeasureString(numTxt, fNum);
                float numX = badgeR.Right + Math.Max(5, 7 * dpi);
                float numY = rowY + Math.Max(0, (heroR.Bottom - rowY - numSz.Height - (int)(12 * dpi)) / 2f);
                using (Brush nb = new SolidBrush(badgeColor))
                    g.DrawString(numTxt, fNum, nb, numX, numY);
                if (heroDays != 0)
                {
                    using (Brush ub = new SolidBrush(MutedInk(theme, 180)))
                        g.DrawString("天", fUnit, ub, numX + numSz.Width - 4, numY + numSz.Height - Math.Max(16, 19 * dpi));
                }

                using (Brush db = new SolidBrush(MutedInk(theme, 145)))
                    g.DrawString("目标日期 " + hero.TargetDate, fDate, db, new Rectangle(heroR.X + pad, heroR.Bottom - Math.Max(16, (int)(18 * dpi)), Math.Max(20, heroR.Width - pad * 2), Math.Max(15, (int)(17 * dpi))), sfL);
            }

            if (!hasMore) return;

            Rectangle listR = new Rectangle(body.X, heroR.Bottom + Math.Max(6, (int)(7 * dpi)), body.Width, Math.Max(16, body.Bottom - heroR.Bottom - Math.Max(6, (int)(7 * dpi))));
            int itemH = Math.Max(24, (int)(28 * dpi));
            int itemGap = Math.Max(4, (int)(4 * dpi));
            int totalH = (data.CountdownItems.Count - 1) * (itemH + itemGap) - itemGap;
            state.MaxScrollPx = Math.Max(0, totalH - listR.Height);
            state.ScrollOffsetPx = Math.Max(0, Math.Min(state.MaxScrollPx, state.ScrollOffsetPx));

            GraphicsState saved = g.Save();
            g.SetClip(listR, CombineMode.Intersect);
            try
            {
                int y = listR.Y - state.ScrollOffsetPx;
                using (Font fRow = new Font("Microsoft YaHei UI", Math.Max(10.5f, 11.8f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
                using (Font fDays = new Font("Microsoft YaHei UI", Math.Max(10f, 11f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
                using (StringFormat sfL = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                using (StringFormat sfR = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                using (StringFormat sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    for (int i = 1; i < data.CountdownItems.Count; i++)
                    {
                        var it = data.CountdownItems[i];
                        Rectangle r = new Rectangle(listR.X, y, listR.Width, itemH);
                        y += itemH + itemGap;
                        if (r.Bottom < listR.Top || r.Top > listR.Bottom) continue;

                        bool hov = IsHovered(state, "cd_promote", it.Id) || IsHovered(state, "cd_del", it.Id);
                        using (GraphicsPath rp = FenceChromeForm.CreateRoundRectPath(r, Math.Max(5, (int)(6 * dpi))))
                        using (Brush rb = new SolidBrush(hov ? SoftPillFill(theme, true) : SoftCardFill(theme)))
                            g.FillPath(rb, rp);

                        Rectangle dBtn = new Rectangle(r.Right - delSz - 4, r.Y + (itemH - delSz) / 2, delSz, delSz);
                        AddHit(state, Rectangle.Intersect(r, listR), "cd_promote", it.Id);
                        AddHit(state, Rectangle.Intersect(dBtn, listR), "cd_del", it.Id);

                        int days = ComputeCountdownDays(it.TargetDate, today);
                        string dText = days == 0 ? "今天" : (days > 0 ? ("剩 " + days + " 天") : ("过 " + (-days) + " 天"));
                        int dWidth = Math.Max(46, (int)(54 * dpi));
                        Rectangle dRect = new Rectangle(dBtn.Left - dWidth - 2, r.Y, dWidth, itemH);
                        Rectangle tRect = new Rectangle(r.X + 8, r.Y, Math.Max(16, dRect.Left - r.X - 10), itemH);

                        using (Brush tb = new SolidBrush(BodyInk(theme)))
                            g.DrawString(it.Title, fRow, tb, tRect, sfL);
                        using (Brush db = new SolidBrush(days >= 0 ? theme.AccentColor : MutedInk(theme, 145)))
                            g.DrawString(dText, fDays, db, dRect, sfR);
                        if (hov)
                        {
                            using (Brush xb = new SolidBrush(IsHovered(state, "cd_del", it.Id) ? Color.FromArgb(230, 224, 68, 62) : MutedInk(theme, 155)))
                                g.DrawString("×", fDays, xb, dBtn, sfC);
                        }
                    }
                }
            }
            finally { g.Restore(saved); }
        }

        // ==================== 6. SYSTEM MONITOR WIDGET ====================
        private static Color MetricColor(float pct, FenceTheme theme)
        {
            if (pct >= 85f) return Color.FromArgb(235, 228, 76, 68);
            if (pct >= 62f) return Color.FromArgb(235, 236, 156, 36);
            return theme.AccentColor;
        }

        private static void DrawSysMon(Graphics g, Rectangle area, FenceTheme theme, float dpi, WidgetRuntimeState state)
        {
            var snap = SystemTelemetrySampler.Sample(false);
            bool grid2x2 = area.Width >= (int)Math.Round(175 * dpi) && area.Height < (int)Math.Round(130 * dpi);
            bool ultraNarrow = area.Width < (int)Math.Round(118 * dpi);
            bool mediumW = !ultraNarrow && area.Width < (int)Math.Round(185 * dpi);

            var rows = new[]
            {
                new
                {
                    Label = "CPU",
                    Detail = string.Format("{0:F0}%", snap.CpuPercent),
                    Pct = snap.CpuPercent,
                    Color = MetricColor(snap.CpuPercent, theme)
                },
                new
                {
                    Label = ultraNarrow ? "RAM" : "内存",
                    Detail = (ultraNarrow || mediumW || grid2x2)
                        ? string.Format("{0:F0}%", snap.RamPercent)
                        : (snap.RamTotalGb > 0 ? string.Format("{0:F1}/{1:F0} GB ({2:F0}%)", snap.RamUsedGb, snap.RamTotalGb, snap.RamPercent) : string.Format("{0:F0}%", snap.RamPercent)),
                    Pct = snap.RamPercent,
                    Color = MetricColor(snap.RamPercent, theme)
                },
                new
                {
                    Label = (ultraNarrow || mediumW || grid2x2) ? snap.DiskDrive : ("系统盘 " + snap.DiskDrive),
                    Detail = (ultraNarrow || mediumW || grid2x2)
                        ? string.Format("{0:F0}%", snap.DiskPercent)
                        : (snap.DiskTotalGb > 0 ? string.Format("剩 {0:F0} GB ({1:F0}%)", snap.DiskFreeGb, snap.DiskPercent) : string.Format("{0:F0}%", snap.DiskPercent)),
                    Pct = snap.DiskPercent,
                    Color = MetricColor(snap.DiskPercent, theme)
                },
                snap.HasBattery
                    ? new
                    {
                        Label = ultraNarrow ? "BAT" : ((mediumW || grid2x2) ? (snap.BatteryCharging ? "充电" : "电量") : (snap.BatteryCharging ? "电量 (充电中)" : "电池电量")),
                        Detail = snap.BatteryPercent + "%",
                        Pct = (float)snap.BatteryPercent,
                        Color = snap.BatteryPercent <= 20 ? Color.FromArgb(235, 228, 76, 68) : Color.FromArgb(230, 40, 178, 118)
                    }
                    : new
                    {
                        Label = ultraNarrow ? "UP" : ((mediumW || grid2x2) ? "运行" : "系统运行"),
                        Detail = (ultraNarrow || grid2x2) ? FormatCompactUptime(snap.UptimeText) : snap.UptimeText,
                        Pct = 100f,
                        Color = Color.FromArgb(190, 40, 178, 118)
                    }
            };

            // Wide-short layout (e.g. 4x3 / 5x3): clean 2x2 bento telemetry grid
            if (grid2x2)
            {
                int gap = Math.Max(5, (int)Math.Round(6 * dpi));
                int cellW = Math.Max(40, (area.Width - gap) / 2);
                int cellH = Math.Max(28, (area.Height - gap) / 2);
                int pad = Math.Max(6, (int)Math.Round(7 * dpi));
                int barH = Math.Max(4, (int)Math.Round(4.5f * dpi));

                using (Font fLabel = new Font("Microsoft YaHei UI", Math.Max(9.5f, 10.5f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
                using (Font fVal = new Font("Segoe UI", Math.Max(10.5f, 12f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
                using (StringFormat sfL = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                using (StringFormat sfR = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                {
                    for (int i = 0; i < 4; i++)
                    {
                        var item = rows[i];
                        int col = i % 2;
                        int row = i / 2;
                        Rectangle tile = new Rectangle(area.X + col * (cellW + gap), area.Y + row * (cellH + gap), cellW, cellH);
                        using (GraphicsPath tp = FenceChromeForm.CreateRoundRectPath(tile, Math.Max(6, (int)(7 * dpi))))
                        using (Brush tb = new SolidBrush(SoftCardFill(theme)))
                            g.FillPath(tb, tp);

                        int innerW = Math.Max(16, tile.Width - pad * 2);
                        int valW = Math.Min((int)(innerW * 0.65f), (int)Math.Ceiling(g.MeasureString(item.Detail, fVal).Width) + 2);
                        int labelW = Math.Max(12, innerW - valW - 2);
                        int textH = Math.Max(14, tile.Height - pad * 2 - barH - 3);
                        using (Brush lb = new SolidBrush(MutedInk(theme, 195)))
                            g.DrawString(item.Label, fLabel, lb, new Rectangle(tile.X + pad, tile.Y + pad - 1, labelW, textH), sfL);
                        using (Brush vb = new SolidBrush(BodyInk(theme)))
                            g.DrawString(item.Detail, fVal, vb, new Rectangle(tile.Right - pad - valW, tile.Y + pad - 1, valW, textH), sfR);

                        Rectangle barBg = new Rectangle(tile.X + pad, tile.Bottom - pad - barH, innerW, barH);
                        using (GraphicsPath bp = FenceChromeForm.CreateRoundRectPath(barBg, barH / 2))
                        using (Brush bb = new SolidBrush(SubtleHairline(theme)))
                            g.FillPath(bb, bp);
                        int fillW = (int)Math.Round(innerW * Math.Max(0f, Math.Min(100f, item.Pct)) / 100.0);
                        if (fillW > 2)
                        {
                            using (GraphicsPath fp = FenceChromeForm.CreateRoundRectPath(new Rectangle(barBg.X, barBg.Y, Math.Max(barH, Math.Min(innerW, fillW)), barH), barH / 2))
                            using (Brush fb = new SolidBrush(item.Color))
                                g.FillPath(fb, fp);
                        }
                    }
                }
                return;
            }

            bool showSpark = area.Height >= (int)(160 * dpi) && area.Width >= (int)(110 * dpi) && snap.CpuHistory != null && snap.CpuHistory.Length >= 2;
            int sparkH = showSpark ? Math.Max(34, (int)Math.Round(area.Height * 0.24)) : 0;
            int rowsH = Math.Max(56, area.Height - (showSpark ? sparkH + Math.Max(8, (int)(9 * dpi)) : 0));

            int rowCount = rowsH < (int)Math.Round(86 * dpi) ? 3 : 4;
            bool compactVert = rowsH < (int)Math.Round(116 * dpi);
            int rowGap = compactVert ? Math.Max(3, (int)Math.Round(3.5f * dpi)) : Math.Max(5, (int)Math.Round(6 * dpi));
            int rowH = Math.Max(18, (rowsH - rowGap * (rowCount - 1)) / rowCount);

            using (Font fLabel = new Font("Microsoft YaHei UI", Math.Max(9f, (compactVert || ultraNarrow ? 10f : 11.5f) * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fVal = new Font("Microsoft YaHei UI", Math.Max(9f, (compactVert || ultraNarrow ? 9.5f : 11f) * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (StringFormat sfL = CreateTypoFormat(StringAlignment.Near, StringAlignment.Near, true))
            using (StringFormat sfR = CreateTypoFormat(StringAlignment.Far, StringAlignment.Near, true))
            using (StringFormat sfM = CreateTypoFormat(StringAlignment.Near, StringAlignment.Near))
            {
                int y = area.Y;
                int barH = compactVert ? Math.Max(4, (int)Math.Round(4f * dpi)) : Math.Max(5, (int)Math.Round(5.5f * dpi));
                for (int i = 0; i < rowCount; i++)
                {
                    var item = rows[i];
                    Rectangle r = new Rectangle(area.X, y, area.Width, rowH);
                    y += rowH + rowGap;

                    int textH = Math.Max(12, rowH - barH - Math.Max(2, (int)((compactVert ? 2 : 4) * dpi)));
                    int detailW = Math.Min((int)(r.Width * 0.66f), (int)Math.Ceiling(g.MeasureString(item.Detail, fVal, PointF.Empty, sfM).Width) + 2);
                    int labelW = Math.Max(14, r.Width - detailW - 2);
                    Rectangle leftR = new Rectangle(r.X, r.Y, labelW, textH);
                    Rectangle rightR = new Rectangle(r.Right - detailW, r.Y, detailW, textH);
                    using (Brush lb = new SolidBrush(BodyInk(theme)))
                        g.DrawString(item.Label, fLabel, lb, leftR, sfL);
                    using (Brush vb = new SolidBrush(MutedInk(theme, 195)))
                        g.DrawString(item.Detail, fVal, vb, rightR, sfR);

                    Rectangle barBg = new Rectangle(r.X, r.Bottom - barH, r.Width, barH);
                    using (GraphicsPath bp = FenceChromeForm.CreateRoundRectPath(barBg, barH / 2))
                    using (Brush bb = new SolidBrush(SubtleHairline(theme)))
                        g.FillPath(bb, bp);

                    int fillW = (int)Math.Round(r.Width * Math.Max(0f, Math.Min(100f, item.Pct)) / 100.0);
                    if (fillW > 2)
                    {
                        Rectangle fillR = new Rectangle(r.X, barBg.Y, Math.Max(barH, Math.Min(r.Width, fillW)), barH);
                        using (GraphicsPath fp = FenceChromeForm.CreateRoundRectPath(fillR, barH / 2))
                        using (Brush fb = new SolidBrush(item.Color))
                            g.FillPath(fb, fp);
                    }
                }
            }

            if (showSpark)
            {
                Rectangle spR = new Rectangle(area.X, area.Bottom - sparkH, area.Width, sparkH);
                using (GraphicsPath bgP = FenceChromeForm.CreateRoundRectPath(spR, Math.Max(6, (int)(7 * dpi))))
                using (Brush bg = new SolidBrush(SoftCardFill(theme)))
                using (Pen border = new Pen(SubtleHairline(theme), 1f))
                {
                    g.FillPath(bg, bgP);
                    g.DrawPath(border, bgP);
                }

                var hist = snap.CpuHistory;
                int pad = Math.Max(5, (int)(6 * dpi));
                Rectangle plot = new Rectangle(spR.X + pad, spR.Y + pad, Math.Max(10, spR.Width - pad * 2), Math.Max(10, spR.Height - pad * 2));
                var pts = new PointF[hist.Length];
                for (int i = 0; i < hist.Length; i++)
                {
                    float tx = hist.Length > 1 ? (float)i / (hist.Length - 1) : 1f;
                    float ty = Math.Max(0f, Math.Min(1f, hist[i] / 100f));
                    pts[i] = new PointF(plot.X + tx * plot.Width, plot.Bottom - ty * plot.Height);
                }
                using (GraphicsPath fillPath = new GraphicsPath())
                {
                    fillPath.AddLines(pts);
                    fillPath.AddLine(pts[pts.Length - 1], new PointF(plot.Right, plot.Bottom));
                    fillPath.AddLine(new PointF(plot.Right, plot.Bottom), new PointF(plot.Left, plot.Bottom));
                    fillPath.CloseFigure();
                    using (LinearGradientBrush lgb = new LinearGradientBrush(plot,
                        Color.FromArgb(95, theme.AccentColor), Color.FromArgb(10, theme.AccentColor), 90f))
                        g.FillPath(lgb, fillPath);
                }
                using (Pen linePen = new Pen(Color.FromArgb(225, theme.AccentColor), Math.Max(1.5f, 1.7f * dpi)) { LineJoin = LineJoin.Round })
                    g.DrawLines(linePen, pts);
            }
        }

        // ==================== INTERACTION & TICK LOGIC ====================
        public static bool HandleClick(
            FenceChromeForm form,
            FenceManager manager,
            WidgetRuntimeState state,
            Point localPt,
            bool isDoubleClick)
        {
            var hit = state.HitTest(localPt);
            if (hit == null) return false;
            var cfg = form.Config;
            var data = cfg.EnsureWidgetData();

            switch (hit.Action)
            {
                case "cal_prev":
                {
                    DateTime d = new DateTime(state.CalendarYear, state.CalendarMonth, 1).AddMonths(-1);
                    state.CalendarYear = d.Year;
                    state.CalendarMonth = d.Month;
                    form.RedrawLayeredSurface();
                    return true;
                }
                case "cal_next":
                {
                    DateTime d = new DateTime(state.CalendarYear, state.CalendarMonth, 1).AddMonths(1);
                    state.CalendarYear = d.Year;
                    state.CalendarMonth = d.Month;
                    form.RedrawLayeredSurface();
                    return true;
                }
                case "cal_today":
                {
                    DateTime t = DateTime.Today;
                    state.CalendarYear = t.Year;
                    state.CalendarMonth = t.Month;
                    state.SelectedDate = t;
                    form.RedrawLayeredSurface();
                    return true;
                }
                case "cal_day":
                {
                    DateTime parsed;
                    if (DateTime.TryParse(hit.TargetId, out parsed))
                    {
                        state.SelectedDate = parsed.Date;
                        state.CalendarYear = parsed.Year;
                        state.CalendarMonth = parsed.Month;
                        form.RedrawLayeredSurface();
                        if (isDoubleClick)
                            OpenCalendarNoteEditor(form, manager, state, parsed.ToString("yyyy-MM-dd"));
                    }
                    return true;
                }
                case "cal_edit_note":
                {
                    OpenCalendarNoteEditor(form, manager, state, hit.TargetId ?? state.SelectedDate.ToString("yyyy-MM-dd"));
                    return true;
                }
                case "todo_add":
                {
                    OpenTodoEditor(form, manager, null);
                    return true;
                }
                case "todo_toggle":
                {
                    var item = data.TodoItems.FirstOrDefault(x => string.Equals(x.Id, hit.TargetId, StringComparison.Ordinal));
                    if (item != null)
                    {
                        item.Done = !item.Done;
                        manager.SaveConfig();
                        form.RedrawLayeredSurface();
                    }
                    return true;
                }
                case "todo_prio":
                {
                    var item = data.TodoItems.FirstOrDefault(x => string.Equals(x.Id, hit.TargetId, StringComparison.Ordinal));
                    if (item != null)
                    {
                        item.Priority = (item.Priority + 1) % 3;
                        manager.SaveConfig();
                        form.RedrawLayeredSurface();
                    }
                    return true;
                }
                case "todo_del":
                {
                    int removed = data.TodoItems.RemoveAll(x => string.Equals(x.Id, hit.TargetId, StringComparison.Ordinal));
                    if (removed > 0)
                    {
                        manager.SaveConfig();
                        form.RedrawLayeredSurface();
                    }
                    return true;
                }
                case "todo_edit":
                {
                    var item = data.TodoItems.FirstOrDefault(x => string.Equals(x.Id, hit.TargetId, StringComparison.Ordinal));
                    if (item != null)
                        OpenTodoEditor(form, manager, item);
                    return true;
                }
                case "note_edit":
                {
                    OpenNoteEditor(form, manager);
                    return true;
                }
                case "note_copy":
                {
                    try
                    {
                        if (!string.IsNullOrEmpty(data.NoteText))
                            Clipboard.SetText(data.NoteText);
                    }
                    catch { }
                    return true;
                }
                case "clock_mode":
                {
                    string mode = string.Equals(hit.TargetId, "pomodoro", StringComparison.OrdinalIgnoreCase) ? "pomodoro" : "clock";
                    if (!string.Equals(data.ClockMode, mode, StringComparison.OrdinalIgnoreCase))
                    {
                        data.ClockMode = mode;
                        state.EnsurePomodoroInitialized(data);
                        manager.SaveConfig();
                        form.RedrawLayeredSurface();
                    }
                    return true;
                }
                case "pomo_toggle":
                {
                    state.EnsurePomodoroInitialized(data);
                    if (state.PomodoroRemainingSec <= 0)
                        state.PomodoroRemainingSec = state.PomodoroTotalSec;
                    state.PomodoroRunning = !state.PomodoroRunning;
                    form.RedrawLayeredSurface();
                    return true;
                }
                case "pomo_reset":
                {
                    state.EnsurePomodoroInitialized(data);
                    state.PomodoroRunning = false;
                    state.PomodoroIsBreak = false;
                    state.PomodoroTotalSec = Math.Max(1, data.PomodoroWorkMinutes) * 60;
                    state.PomodoroRemainingSec = state.PomodoroTotalSec;
                    form.RedrawLayeredSurface();
                    return true;
                }
                case "pomo_preset":
                {
                    int mins;
                    if (int.TryParse(hit.TargetId, out mins) && mins >= 1 && mins <= 180)
                    {
                        state.PomodoroRunning = false;
                        state.PomodoroIsBreak = mins != 25;
                        state.PomodoroTotalSec = mins * 60;
                        state.PomodoroRemainingSec = state.PomodoroTotalSec;
                        state.PomodoroInitialized = true;
                        form.RedrawLayeredSurface();
                    }
                    return true;
                }
                case "cd_add":
                {
                    OpenCountdownEditor(form, manager, null);
                    return true;
                }
                case "cd_edit":
                {
                    var item = data.CountdownItems.FirstOrDefault(x => string.Equals(x.Id, hit.TargetId, StringComparison.Ordinal));
                    if (item != null)
                        OpenCountdownEditor(form, manager, item);
                    return true;
                }
                case "cd_promote":
                {
                    int idx = data.CountdownItems.FindIndex(x => string.Equals(x.Id, hit.TargetId, StringComparison.Ordinal));
                    if (idx > 0)
                    {
                        var item = data.CountdownItems[idx];
                        data.CountdownItems.RemoveAt(idx);
                        data.CountdownItems.Insert(0, item);
                        manager.SaveConfig();
                        form.RedrawLayeredSurface();
                    }
                    return true;
                }
                case "cd_del":
                {
                    int removed = data.CountdownItems.RemoveAll(x => string.Equals(x.Id, hit.TargetId, StringComparison.Ordinal));
                    if (removed > 0)
                    {
                        manager.SaveConfig();
                        form.RedrawLayeredSurface();
                    }
                    return true;
                }
            }
            return false;
        }

        public static bool HandleWheel(FenceChromeForm form, WidgetRuntimeState state, int delta)
        {
            string kind = CardKinds.Normalize(form.Config.CardKind);
            if (kind == CardKinds.Calendar)
            {
                DateTime d = new DateTime(state.CalendarYear, state.CalendarMonth, 1).AddMonths(delta > 0 ? -1 : 1);
                state.CalendarYear = d.Year;
                state.CalendarMonth = d.Month;
                form.RedrawLayeredSurface();
                return true;
            }
            if (state.MaxScrollPx > 0)
            {
                int step = Math.Max(24, (int)Math.Round(36 * form.DpiScale));
                int next = Math.Max(0, Math.Min(state.MaxScrollPx, state.ScrollOffsetPx + (delta > 0 ? -step : step)));
                if (next != state.ScrollOffsetPx)
                {
                    state.ScrollOffsetPx = next;
                    form.RedrawLayeredSurface();
                }
                return true;
            }
            return false;
        }

        public static bool TickOneSecond(FenceConfig cfg, WidgetRuntimeState state, out string completedToastTitle, out string completedToastBody)
        {
            completedToastTitle = null;
            completedToastBody = null;
            string kind = CardKinds.Normalize(cfg.CardKind);
            switch (kind)
            {
                case CardKinds.Clock:
                {
                    var data = cfg.EnsureWidgetData();
                    state.EnsurePomodoroInitialized(data);
                    bool isPomo = string.Equals(data.ClockMode, "pomodoro", StringComparison.OrdinalIgnoreCase);
                    if (state.PomodoroRunning)
                    {
                        if (state.PomodoroRemainingSec > 0)
                            state.PomodoroRemainingSec--;
                        if (state.PomodoroRemainingSec <= 0)
                        {
                            state.PomodoroRunning = false;
                            if (!state.PomodoroIsBreak)
                            {
                                string todayKey = DateTime.Today.ToString("yyyy-MM-dd");
                                if (!string.Equals(data.PomodoroCompletedDate, todayKey, StringComparison.Ordinal))
                                {
                                    data.PomodoroCompletedDate = todayKey;
                                    data.PomodoroCompletedToday = 0;
                                }
                                data.PomodoroCompletedToday++;
                                completedToastTitle = "专注番茄已完成";
                                completedToastBody = string.Format("已完成 1 个专注时段（今日累计 {0} 个），休息一下吧！", data.PomodoroCompletedToday);
                                state.PomodoroIsBreak = true;
                                state.PomodoroTotalSec = Math.Max(1, data.PomodoroBreakMinutes) * 60;
                                state.PomodoroRemainingSec = state.PomodoroTotalSec;
                            }
                            else
                            {
                                completedToastTitle = "休息结束";
                                completedToastBody = "可以开始下一轮专注了！";
                                state.PomodoroIsBreak = false;
                                state.PomodoroTotalSec = Math.Max(1, data.PomodoroWorkMinutes) * 60;
                                state.PomodoroRemainingSec = state.PomodoroTotalSec;
                            }
                            try { System.Media.SystemSounds.Asterisk.Play(); } catch { }
                        }
                        return true;
                    }
                    return !isPomo;
                }
                case CardKinds.SysMon:
                {
                    state.SysMonTickCounter++;
                    if (state.SysMonTickCounter >= 2)
                    {
                        state.SysMonTickCounter = 0;
                        SystemTelemetrySampler.Sample(true);
                        return true;
                    }
                    return false;
                }
                case CardKinds.Calendar:
                case CardKinds.Countdown:
                {
                    if (DateTime.Today != state.LastObservedDate)
                    {
                        state.LastObservedDate = DateTime.Today;
                        return true;
                    }
                    return false;
                }
                default:
                    return false;
            }
        }

        // ==================== INLINE EDITORS ====================
        private static Rectangle ClampPopupToScreen(FenceChromeForm form, Rectangle desired)
        {
            try
            {
                Rectangle work = Screen.FromPoint(new Point(form.Left + form.Width / 2, form.Top + form.Height / 2)).WorkingArea;
                if (work.Width > 0 && work.Height > 0)
                {
                    int w = Math.Min(desired.Width, Math.Max(80, work.Width - 16));
                    int h = Math.Min(desired.Height, Math.Max(24, work.Height - 16));
                    int x = Math.Max(work.Left + 6, Math.Min(work.Right - w - 6, desired.X));
                    int y = Math.Max(work.Top + 6, Math.Min(work.Bottom - h - 6, desired.Y));
                    return new Rectangle(x, y, w, h);
                }
            }
            catch { }
            return desired;
        }

        public static void OpenTodoEditor(FenceChromeForm form, FenceManager manager, TodoItemData existing)
        {
            if (form.IsDisposed || !form.IsHandleCreated) return;
            FenceTheme theme = FenceTheme.Resolve(form.Config);
            float dpi = form.DpiScale;
            int padX = Math.Max(8, (int)Math.Round(10 * dpi));
            int popupW = Math.Max((int)Math.Round(160 * dpi), form.Width - padX * 2);

            Font boxFont = new Font("Microsoft YaHei UI", 12.5f * dpi, FontStyle.Regular, GraphicsUnit.Pixel);
            int boxH = InlineTextPopupForm.ComputeSingleLinePillHeight(boxFont, dpi, Math.Max(30, (int)Math.Round(34 * dpi)));
            Rectangle popupBounds = ClampPopupToScreen(form, new Rectangle(form.Left + padX, form.Top + form.HeaderHeight + Math.Max(6, (int)(8 * dpi)), popupW, boxH));

            var popup = new InlineTextPopupForm(
                popupBounds,
                existing != null ? existing.Text : "",
                boxFont,
                theme,
                dpi,
                multiline: false);
            TextBox box = popup.InputBox;
            popup.Disposed += (s, ev) => boxFont.Dispose();

            bool closed = false;
            Action<bool, bool> commit = (save, keepOpen) =>
            {
                if (closed) return;
                string txt = box.Text.Trim();
                if (save && !string.IsNullOrEmpty(txt))
                {
                    var data = form.Config.EnsureWidgetData();
                    if (existing != null)
                        existing.Text = txt;
                    else
                        data.TodoItems.Insert(0, new TodoItemData { Text = txt, Priority = 0 });
                    manager.SaveConfig();
                    form.RedrawLayeredSurface();
                }
                if (keepOpen && existing == null && save && !string.IsNullOrEmpty(txt))
                {
                    box.Text = "";
                    box.Focus();
                    return;
                }
                closed = true;
                form.DetachInlinePopup(popup);
                try { popup.Close(); popup.Dispose(); } catch { }
                form.SendToDesktopBottom();
            };

            box.KeyDown += (s, ev) =>
            {
                if (ev.KeyCode == Keys.Enter) { ev.SuppressKeyPress = true; commit(true, existing == null); }
                else if (ev.KeyCode == Keys.Escape) { ev.SuppressKeyPress = true; commit(false, false); }
            };
            popup.Deactivate += (s, ev) => commit(true, false);

            form.AttachInlinePopup(popup);
            popup.Show();
            popup.Activate();
            box.Focus();
            if (existing != null) box.SelectAll();
        }

        public static void OpenNoteEditor(FenceChromeForm form, FenceManager manager)
        {
            if (form.IsDisposed || !form.IsHandleCreated) return;
            FenceTheme theme = FenceTheme.Resolve(form.Config);
            float dpi = form.DpiScale;
            int padX = Math.Max(10, (int)Math.Round(12 * dpi));
            int padY = Math.Max(8, (int)Math.Round(9 * dpi));
            int footH = Math.Max(28, (int)Math.Round(30 * dpi));
            var data = form.Config.EnsureWidgetData();

            Font boxFont = new Font("Microsoft YaHei UI", 12.5f * dpi, FontStyle.Regular, GraphicsUnit.Pixel);
            Rectangle noteBounds = ClampPopupToScreen(form, new Rectangle(
                form.Left + padX,
                form.Top + form.HeaderHeight + padY,
                Math.Max((int)Math.Round(170 * dpi), form.Width - padX * 2),
                Math.Max((int)Math.Round(84 * dpi), form.Height - form.HeaderHeight - padY * 2 - footH)));
            var popup = new InlineTextPopupForm(
                noteBounds,
                data.NoteText ?? "",
                boxFont,
                theme,
                dpi,
                multiline: true);
            TextBox box = popup.InputBox;
            popup.Disposed += (s, ev) => boxFont.Dispose();

            bool closed = false;
            Action<bool> finish = save =>
            {
                if (closed) return;
                closed = true;
                if (save)
                {
                    data.NoteText = box.Text;
                    manager.SaveConfig();
                    form.RedrawLayeredSurface();
                }
                form.DetachInlinePopup(popup);
                try { popup.Close(); popup.Dispose(); } catch { }
                form.SendToDesktopBottom();
            };

            box.KeyDown += (s, ev) =>
            {
                if (ev.KeyCode == Keys.Escape) { ev.SuppressKeyPress = true; finish(false); }
                else if (ev.Control && ev.KeyCode == Keys.Enter) { ev.SuppressKeyPress = true; finish(true); }
            };
            popup.Deactivate += (s, ev) => finish(true);

            form.AttachInlinePopup(popup);
            popup.Show();
            popup.Activate();
            box.Focus();
            box.SelectionStart = box.TextLength;
        }

        public static void OpenCalendarNoteEditor(FenceChromeForm form, FenceManager manager, WidgetRuntimeState state, string dateKey)
        {
            if (form.IsDisposed || !form.IsHandleCreated || string.IsNullOrWhiteSpace(dateKey)) return;
            FenceTheme theme = FenceTheme.Resolve(form.Config);
            float dpi = form.DpiScale;
            var data = form.Config.EnsureWidgetData();
            string cur;
            data.CalendarNotes.TryGetValue(dateKey, out cur);

            int padX = Math.Max(8, (int)Math.Round(10 * dpi));
            Font boxFont = new Font("Microsoft YaHei UI", 12f * dpi, FontStyle.Regular, GraphicsUnit.Pixel);
            int boxH = InlineTextPopupForm.ComputeSingleLinePillHeight(boxFont, dpi, Math.Max(30, (int)Math.Round(34 * dpi)));
            int popupY = Math.Max(form.Top + form.HeaderHeight + 6, form.Bottom - boxH - Math.Max(8, (int)(10 * dpi)));
            Rectangle calNoteBounds = ClampPopupToScreen(form, new Rectangle(form.Left + padX, popupY, Math.Max((int)Math.Round(160 * dpi), form.Width - padX * 2), boxH));

            var popup = new InlineTextPopupForm(
                calNoteBounds,
                cur ?? "",
                boxFont,
                theme,
                dpi,
                multiline: false);
            TextBox box = popup.InputBox;
            popup.Disposed += (s, ev) => boxFont.Dispose();

            bool closed = false;
            Action<bool> finish = save =>
            {
                if (closed) return;
                closed = true;
                if (save)
                {
                    string val = box.Text.Trim();
                    if (string.IsNullOrEmpty(val))
                        data.CalendarNotes.Remove(dateKey);
                    else
                        data.CalendarNotes[dateKey] = val;
                    manager.SaveConfig();
                    form.RedrawLayeredSurface();
                }
                form.DetachInlinePopup(popup);
                try { popup.Close(); popup.Dispose(); } catch { }
                form.SendToDesktopBottom();
            };

            box.KeyDown += (s, ev) =>
            {
                if (ev.KeyCode == Keys.Enter) { ev.SuppressKeyPress = true; finish(true); }
                else if (ev.KeyCode == Keys.Escape) { ev.SuppressKeyPress = true; finish(false); }
            };
            popup.Deactivate += (s, ev) => finish(true);

            form.AttachInlinePopup(popup);
            popup.Show();
            popup.Activate();
            box.Focus();
            box.SelectAll();
        }

        public static void OpenCountdownEditor(FenceChromeForm form, FenceManager manager, CountdownItemData existing)
        {
            if (form.IsDisposed || !form.IsHandleCreated) return;
            FenceTheme theme = FenceTheme.Resolve(form.Config);
            float dpi = form.DpiScale;
            bool light = theme.IsLightMenu;
            int w = Math.Max((int)Math.Round(220 * dpi), Math.Min((int)Math.Round(290 * dpi), form.Width - 12));
            int h = (int)Math.Round(132 * dpi);
            Rectangle cdBounds = ClampPopupToScreen(form, new Rectangle(
                form.Left + (form.Width - w) / 2,
                form.Top + form.HeaderHeight + 10,
                w, h));
            w = cdBounds.Width;
            h = cdBounds.Height;

            var popup = new Form
            {
                FormBorderStyle = FormBorderStyle.None,
                AutoScaleMode = AutoScaleMode.None,
                ControlBox = false,
                ShowInTaskbar = false,
                TopMost = true,
                StartPosition = FormStartPosition.Manual,
                BackColor = light ? Color.FromArgb(248, 250, 253) : Color.FromArgb(36, 40, 50),
                ForeColor = light ? Color.FromArgb(22, 28, 38) : Color.White,
                Bounds = cdBounds
            };
            popup.HandleCreated += (s, e) => NativeMethods.ApplyWin11RoundedCorners(popup.Handle);
            popup.Paint += (s, ev) =>
            {
                using (Pen border = new Pen(light ? Color.FromArgb(205, 212, 222) : Color.FromArgb(72, 78, 92), 1.5f))
                    ev.Graphics.DrawRectangle(border, 0, 0, popup.Width - 1, popup.Height - 1);
            };

            int pad = (int)Math.Round(12 * dpi);
            Font font = new Font("Microsoft YaHei UI", 12f * dpi, FontStyle.Regular, GraphicsUnit.Pixel);
            var titleBox = new TextBox
            {
                Text = existing != null ? existing.Title : "",
                Font = font,
                BackColor = light ? Color.White : Color.FromArgb(46, 52, 64),
                ForeColor = popup.ForeColor,
                Location = new Point(pad, pad),
                Width = w - pad * 2,
                BorderStyle = BorderStyle.FixedSingle
            };

            DateTime initDate = DateTime.Today.AddDays(7);
            if (existing != null) DateTime.TryParse(existing.TargetDate, out initDate);
            var picker = new DateTimePicker
            {
                Format = DateTimePickerFormat.Short,
                Value = initDate < new DateTime(1900, 1, 1) ? DateTime.Today : initDate,
                Font = font,
                Location = new Point(pad, titleBox.Bottom + (int)Math.Round(10 * dpi)),
                Width = w - pad * 2
            };

            int btnW = (int)Math.Round(66 * dpi);
            int btnH = (int)Math.Round(28 * dpi);
            var okBtn = new Button
            {
                Text = "保存",
                FlatStyle = FlatStyle.Flat,
                BackColor = theme.AccentColor,
                ForeColor = AccentOnText(theme.AccentColor),
                Font = font,
                Size = new Size(btnW, btnH),
                Location = new Point(w - pad - btnW, h - pad - btnH)
            };
            okBtn.FlatAppearance.BorderSize = 0;

            var cancelBtn = new Button
            {
                Text = "取消",
                FlatStyle = FlatStyle.Flat,
                BackColor = light ? Color.FromArgb(232, 236, 242) : Color.FromArgb(56, 62, 76),
                ForeColor = popup.ForeColor,
                Font = font,
                Size = new Size(btnW, btnH),
                Location = new Point(okBtn.Left - (int)Math.Round(8 * dpi) - btnW, okBtn.Top)
            };
            cancelBtn.FlatAppearance.BorderSize = 0;

            bool closed = false;
            Action<bool> finish = save =>
            {
                if (closed) return;
                closed = true;
                if (save)
                {
                    string title = titleBox.Text.Trim();
                    if (!string.IsNullOrEmpty(title))
                    {
                        var data = form.Config.EnsureWidgetData();
                        string dateStr = picker.Value.Date.ToString("yyyy-MM-dd");
                        if (existing != null)
                        {
                            existing.Title = title;
                            existing.TargetDate = dateStr;
                        }
                        else
                        {
                            data.CountdownItems.Insert(0, new CountdownItemData { Title = title, TargetDate = dateStr });
                        }
                        manager.SaveConfig();
                        form.RedrawLayeredSurface();
                    }
                }
                form.DetachInlinePopup(popup);
                try { popup.Close(); popup.Dispose(); font.Dispose(); } catch { }
                form.SendToDesktopBottom();
            };

            okBtn.Click += (s, ev) => finish(true);
            cancelBtn.Click += (s, ev) => finish(false);
            titleBox.KeyDown += (s, ev) =>
            {
                if (ev.KeyCode == Keys.Enter) { ev.SuppressKeyPress = true; finish(true); }
                else if (ev.KeyCode == Keys.Escape) { ev.SuppressKeyPress = true; finish(false); }
            };
            popup.Deactivate += (s, ev) => finish(false);

            popup.Controls.Add(titleBox);
            popup.Controls.Add(picker);
            popup.Controls.Add(cancelBtn);
            popup.Controls.Add(okBtn);
            form.AttachInlinePopup(popup);
            popup.Show();
            popup.Activate();
            titleBox.Focus();
            titleBox.SelectAll();
        }
    }
}
