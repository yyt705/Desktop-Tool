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
        public int CalendarAgendaScrollPx;
        public int CalendarAgendaMaxScrollPx;
        public Rectangle CalendarAgendaRect;
        public bool CalendarShowUndated;
        public bool TodoHideCompleted;
        public long NoteCopiedFeedbackUntilTick;
        public string HoverAction;
        public string HoverTargetId;
        public readonly List<WidgetHitRegion> HitRegions = new List<WidgetHitRegion>();

        public bool PomodoroInitialized;
        public bool PomodoroRunning;
        public bool PomodoroIsBreak;
        public int PomodoroRemainingSec;
        public int PomodoroTotalSec;
        public int SysMonTickCounter;

        // Smooth Clock <-> Pomodoro capsule & content slide transition state (0f = Clock, 1f = Pomodoro)
        public bool ClockTabAnimInitialized;
        public float ClockTabAnimPos;
        public float ClockTabAnimFrom;
        public float ClockTabAnimTarget;
        public long ClockTabAnimStartTicks;
        public bool ClockTabAnimating;

        // Smooth Calendar agenda height transition when switching dates with different item counts
        public bool CalendarAgendaAnimInitialized;
        public bool CalendarAgendaAnimateNext;
        public float CalendarAgendaCurH;
        public float CalendarAgendaFromH;
        public float CalendarAgendaTargetH;
        public long CalendarAgendaStartTicks;
        public double CalendarAgendaDurationMs = 360.0;
        public bool CalendarAgendaAnimating;

        // Smooth Calendar selected-date highlight glide within the visible month grid
        public bool CalSelAnimInitialized;
        public int CalSelMonthKey;
        public float CalSelCurCol;
        public float CalSelCurRow;
        public float CalSelFromCol;
        public float CalSelFromRow;
        public float CalSelTargetCol;
        public float CalSelTargetRow;
        public long CalSelStartTicks;
        public double CalSelDurationMs = 360.0;
        public float CalSelAnimProgress = 1f;
        public bool CalSelAnimating;

        // Smooth "今天" button opacity fade-in / fade-out synchronized with date transitions
        public bool CalTodayAnimInitialized;
        public float CalTodayAlpha;
        public float CalTodayFromAlpha;
        public float CalTodayTargetAlpha;
        public long CalTodayStartTicks;
        public double CalTodayDurationMs = 360.0;
        public double CalTodayPendingDurationMs;
        public bool CalTodayAnimating;

        // Smooth directional horizontal slide transition for the Calendar agenda panel (left for later date, right for earlier date)
        public DateTime CalAgendaPrevDate;
        public bool CalAgendaHasPrevDate;
        public int CalAgendaSlideDir; // +1: newDate > prevDate (slides left, new enters from right); -1: newDate < prevDate (slides right, new enters from left)
        public float CalAgendaSlideProgress = 1f;
        public long CalAgendaSlideStartTicks;
        public double CalAgendaSlideDurationMs = 360.0;
        public bool CalAgendaSlideAnimating;

        // Smooth directional horizontal slide transition when switching Calendar months (< / > / cross-month Today / out-of-month day)
        public int CalMonthPrevYear;
        public int CalMonthPrevMonth;
        public bool CalMonthHasPrev;
        public int CalMonthSlideDir; // +1: later month (slides left, new enters from right); -1: earlier month (slides right, new enters from left)
        public float CalMonthSlideProgress = 1f;
        public long CalMonthSlideStartTicks;
        public double CalMonthSlideDurationMs = 320.0;
        public bool CalMonthSlideAnimating;

        public bool HasActiveAnimations
        {
            get
            {
                return ClockTabAnimating || CalendarAgendaAnimating || CalSelAnimating ||
                       CalTodayAnimating || CalAgendaSlideAnimating || CalMonthSlideAnimating;
            }
        }

        // Exact rendered Note geometry for truly seamless in-place editing
        public Rectangle NoteBoxRect;
        public Rectangle NoteTextRect;
        public float NoteFontPx = 12.8f;
        public float LastUiScale = 1f;
        public string LastLayoutMode = "";
        public Color NoteEditBgColor = Color.White;
        public bool IsEditingNote;
        public int NoteEditClosedAtTick;

        public WidgetRuntimeState()
        {
            DateTime today = DateTime.Today;
            CalendarYear = today.Year;
            CalendarMonth = today.Month;
            SelectedDate = today;
            LastObservedDate = today;
        }

        public void StartClockTabAnimation(float target)
        {
            float clamped = Math.Max(0f, Math.Min(1f, target));
            if (!ClockTabAnimInitialized)
            {
                ClockTabAnimInitialized = true;
                ClockTabAnimPos = 1f - clamped;
            }
            ClockTabAnimFrom = ClockTabAnimPos;
            ClockTabAnimTarget = clamped;
            ClockTabAnimStartTicks = Stopwatch.GetTimestamp();
            ClockTabAnimating = Math.Abs(ClockTabAnimTarget - ClockTabAnimFrom) > 0.001f;
            if (!ClockTabAnimating)
                ClockTabAnimPos = clamped;
        }

        public void StartCalendarAgendaAnimation(float targetH, double durationMs = 300.0)
        {
            if (!CalendarAgendaAnimInitialized)
            {
                CalendarAgendaAnimInitialized = true;
                CalendarAgendaCurH = targetH;
                CalendarAgendaTargetH = targetH;
                CalendarAgendaAnimating = false;
                return;
            }
            CalendarAgendaFromH = CalendarAgendaCurH;
            CalendarAgendaTargetH = targetH;
            CalendarAgendaDurationMs = Math.Max(140.0, durationMs);
            CalendarAgendaStartTicks = Stopwatch.GetTimestamp();
            CalendarAgendaAnimating = Math.Abs(CalendarAgendaTargetH - CalendarAgendaFromH) >= 1.5f;
            if (!CalendarAgendaAnimating)
                CalendarAgendaCurH = targetH;
        }

        public void StartCalendarTodayFade(float targetAlpha, double durationMs)
        {
            float clamped = Math.Max(0f, Math.Min(1f, targetAlpha));
            if (!CalTodayAnimInitialized)
            {
                CalTodayAnimInitialized = true;
                CalTodayAlpha = CalTodayFromAlpha = CalTodayTargetAlpha = clamped;
                CalTodayAnimating = false;
                return;
            }
            if (Math.Abs(CalTodayTargetAlpha - clamped) < 0.005f)
                return;
            CalTodayFromAlpha = CalTodayAlpha;
            CalTodayTargetAlpha = clamped;
            CalTodayDurationMs = Math.Max(140.0, durationMs);
            CalTodayStartTicks = Stopwatch.GetTimestamp();
            CalTodayAnimating = Math.Abs(CalTodayTargetAlpha - CalTodayFromAlpha) > 0.005f;
            if (!CalTodayAnimating)
                CalTodayAlpha = clamped;
        }

        public void StartCalendarAgendaSlide(DateTime prevDate, DateTime newDate, double durationMs)
        {
            if (prevDate.Date == newDate.Date)
                return;
            CalAgendaPrevDate = prevDate.Date;
            CalAgendaHasPrevDate = true;
            CalAgendaSlideDir = newDate.Date > prevDate.Date ? 1 : -1;
            CalAgendaSlideDurationMs = Math.Max(140.0, durationMs);
            CalAgendaSlideProgress = 0f;
            CalAgendaSlideStartTicks = Stopwatch.GetTimestamp();
            CalAgendaSlideAnimating = true;
        }

        public void StartCalendarMonthSlide(int prevYear, int prevMonth, int newYear, int newMonth, double durationMs)
        {
            if (prevYear == newYear && prevMonth == newMonth)
                return;
            CalMonthPrevYear = prevYear;
            CalMonthPrevMonth = prevMonth;
            CalMonthHasPrev = true;
            CalMonthSlideDir = (newYear * 12 + newMonth) > (prevYear * 12 + prevMonth) ? 1 : -1;
            CalMonthSlideDurationMs = Math.Max(140.0, durationMs);
            CalMonthSlideProgress = 0f;
            CalMonthSlideStartTicks = Stopwatch.GetTimestamp();
            CalMonthSlideAnimating = true;
        }

        public void StartCalendarSelectionAnimation(int monthKey, float targetCol, float targetRow, bool animate)
        {
            if (!CalSelAnimInitialized || CalSelMonthKey != monthKey || !animate)
            {
                CalSelAnimInitialized = true;
                CalSelMonthKey = monthKey;
                CalSelCurCol = CalSelFromCol = CalSelTargetCol = targetCol;
                CalSelCurRow = CalSelFromRow = CalSelTargetRow = targetRow;
                CalSelAnimProgress = 1f;
                CalSelAnimating = false;
                return;
            }
            if (Math.Abs(CalSelTargetCol - targetCol) < 0.01f && Math.Abs(CalSelTargetRow - targetRow) < 0.01f)
                return;
            CalSelFromCol = CalSelCurCol;
            CalSelFromRow = CalSelCurRow;
            CalSelTargetCol = targetCol;
            CalSelTargetRow = targetRow;
            double dc = CalSelTargetCol - CalSelFromCol;
            double dr = CalSelTargetRow - CalSelFromRow;
            double dist = Math.Sqrt(dc * dc + dr * dr);
            // Distance-proportional Fitts-law glide (~175ms adjacent -> ~520-620ms across the month)
            CalSelDurationMs = DesktopWidgetRenderer.ComputeCalendarDistanceDurationMs(dist);
            CalSelAnimProgress = 0f;
            CalSelStartTicks = Stopwatch.GetTimestamp();
            CalSelAnimating = true;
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
        private static long _lastDiskTick = -60000;
        private static bool _hasDiskSample;
        private static string _cachedDiskDrive = "C:";
        private static double _cachedDiskTotalGb;
        private static double _cachedDiskFreeGb;
        private static float _cachedDiskPercent;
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

                try
                {
                    if (!_hasDiskSample || unchecked((uint)(now - _lastDiskTick)) >= 20000u)
                    {
                        _lastDiskTick = now;
                        string sysRoot = Path.GetPathRoot(Environment.SystemDirectory);
                        if (string.IsNullOrEmpty(sysRoot)) sysRoot = "C:\\";
                        var di = new DriveInfo(sysRoot);
                        if (di.IsReady && di.TotalSize > 0)
                        {
                            const double gb = 1024.0 * 1024.0 * 1024.0;
                            _cachedDiskDrive = sysRoot.TrimEnd('\\');
                            _cachedDiskTotalGb = di.TotalSize / gb;
                            _cachedDiskFreeGb = di.AvailableFreeSpace / gb;
                            double used = Math.Max(0.0, di.TotalSize - di.AvailableFreeSpace);
                            _cachedDiskPercent = (float)Math.Max(0.0, Math.Min(100.0, used * 100.0 / di.TotalSize));
                            _hasDiskSample = true;
                        }
                    }
                    if (_hasDiskSample)
                    {
                        snap.DiskDrive = _cachedDiskDrive;
                        snap.DiskTotalGb = _cachedDiskTotalGb;
                        snap.DiskFreeGb = _cachedDiskFreeGb;
                        snap.DiskPercent = _cachedDiskPercent;
                    }
                }
                catch { }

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
        private static readonly string[] WeekHeaders = { "日", "一", "二", "三", "四", "五", "六" };
        private static readonly string[] WeekFullNames = { "星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六" };

        private static readonly Color UrgentCoral = Color.FromArgb(232, 78, 68);
        private static readonly Color HighAmber = Color.FromArgb(234, 154, 28);
        private static readonly Color CalmEmerald = Color.FromArgb(36, 178, 118);

        internal sealed class LinkedTodoRef
        {
            public FenceConfig OwnerFence;
            public TodoItemData Item;
        }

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

        private static bool IsLightBody(FenceTheme theme)
        {
            Color ink = theme.EffectiveBodyTextColor;
            double lum = 0.299 * ink.R + 0.587 * ink.G + 0.114 * ink.B;
            return lum < 128.0; // dark ink => light card surface
        }

        private static Color BodyInk(FenceTheme theme)
        {
            return theme.EffectiveBodyTextColor;
        }

        private static Color MutedInk(FenceTheme theme, int alpha = 155)
        {
            Color ink = theme.EffectiveBodyTextColor;
            return Color.FromArgb(Math.Max(0, Math.Min(255, alpha)), ink.R, ink.G, ink.B);
        }

        private static Color SoftPillFill(FenceTheme theme, bool hover)
        {
            if (IsLightBody(theme))
                return hover ? Color.FromArgb(195, 255, 255, 255) : Color.FromArgb(132, 255, 255, 255);
            return hover ? Color.FromArgb(62, 255, 255, 255) : Color.FromArgb(34, 255, 255, 255);
        }

        private static Color SoftCardFill(FenceTheme theme)
        {
            if (IsLightBody(theme))
                return Color.FromArgb(148, 255, 255, 255);
            return Color.FromArgb(34, 255, 255, 255);
        }

        private static Color SubtleHairline(FenceTheme theme)
        {
            if (IsLightBody(theme))
                return Color.FromArgb(36, 20, 28, 42);
            return Color.FromArgb(46, 255, 255, 255);
        }

        private static Color AccentSoftTint(FenceTheme theme, int lightAlpha = 28, int darkAlpha = 46)
        {
            Color a = theme.AccentColor;
            return Color.FromArgb(IsLightBody(theme) ? lightAlpha : darkAlpha, a.R, a.G, a.B);
        }

        private static Color AccentOnText(Color accent)
        {
            double lum = 0.299 * accent.R + 0.587 * accent.G + 0.114 * accent.B;
            return lum > 168 ? Color.FromArgb(20, 24, 34) : Color.White;
        }

        internal static Color ReadableAccent(Color c, FenceTheme theme)
        {
            if (IsLightBody(theme))
            {
                // Deepen bright/mid-bright accents (e.g. HighAmber, bright teal/cyan) on light glass so badges
                // and section headers reliably meet WCAG readability while keeping rich saturated hues.
                double lum = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
                if (lum > 98.0)
                {
                    double r1 = Math.Pow(c.R / 255.0, 1.18);
                    double g1 = Math.Pow(c.G / 255.0, 1.18);
                    double b1 = Math.Pow(c.B / 255.0, 1.18);
                    double lum1 = 255.0 * (0.299 * r1 + 0.587 * g1 + 0.114 * b1);
                    double scale = lum1 > 1.0 ? Math.Min(1.0, 86.0 / lum1) : 1.0;
                    int rr = Math.Max(0, Math.Min(255, (int)Math.Round(255.0 * r1 * scale)));
                    int gg = Math.Max(0, Math.Min(255, (int)Math.Round(255.0 * g1 * scale)));
                    int bb = Math.Max(0, Math.Min(255, (int)Math.Round(255.0 * b1 * scale)));
                    return Color.FromArgb(255, rr, gg, bb);
                }
                return Color.FromArgb(255, c.R, c.G, c.B);
            }
            // Lift luminance on dark glass so pill badges, overdue tags, and timestamps pop clearly
            return Color.FromArgb(255,
                Math.Min(255, (int)Math.Round(c.R + (255 - c.R) * 0.36)),
                Math.Min(255, (int)Math.Round(c.G + (255 - c.G) * 0.36)),
                Math.Min(255, (int)Math.Round(c.B + (255 - c.B) * 0.36)));
        }

        private static Color FrostedTagFill(Color rawCol, FenceTheme theme)
        {
            if (IsLightBody(theme))
            {
                // Luminous frosted pastel backing (80% white + 20% hue) keeps colored chips crisp over translucent glass
                int r = (int)Math.Round(255.0 * 0.80 + rawCol.R * 0.20);
                int g = (int)Math.Round(255.0 * 0.80 + rawCol.G * 0.20);
                int b = (int)Math.Round(255.0 * 0.80 + rawCol.B * 0.20);
                return Color.FromArgb(172, Math.Min(255, r), Math.Min(255, g), Math.Min(255, b));
            }
            return Color.FromArgb(62, rawCol);
        }

        internal static bool UsesGlassTextHalo(FenceTheme theme)
        {
            return theme != null &&
                   (theme.StyleKind == CardStyleKind.LiquidGlass ||
                    theme.StyleKind == CardStyleKind.Win11Acrylic);
        }

        // Windows-desktop-icon-inspired soft feathered adaptive halo (NOT a harsh solid cartoon outline):
        // - Dark ink on translucent glass -> subtle luminous frosted-white radial cushion (invisible on bright areas, lifts off dark wallpaper bands)
        // - Light ink on translucent glass -> authentic soft dark drop shadow + feathered radial surround
        // - Opaque themes -> disabled completely to preserve crisp editorial ink
        internal static void DrawGlassText(Graphics g, string text, Font font, Color color, RectangleF rect, StringFormat sf, FenceTheme theme, float dpi, float haloStrength = 1f)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (UsesGlassTextHalo(theme) && color.A >= 28 && haloStrength > 0.01f)
            {
                bool darkInk = IsLightBody(theme);
                float scale = (color.A / 255f) * Math.Max(0f, Math.Min(1.5f, haloStrength));
                float d = Math.Max(0.65f, 0.70f * dpi);
                if (darkInk)
                {
                    int aDiag = Math.Max(1, Math.Min(160, (int)Math.Round(36.0 * scale)));
                    int aDrop = Math.Max(1, Math.Min(160, (int)Math.Round(34.0 * scale)));
                    using (Brush hb = new SolidBrush(Color.FromArgb(aDiag, 255, 255, 255)))
                    {
                        g.DrawString(text, font, hb, new RectangleF(rect.X - d, rect.Y - d, rect.Width, rect.Height), sf);
                        g.DrawString(text, font, hb, new RectangleF(rect.X + d, rect.Y - d, rect.Width, rect.Height), sf);
                        g.DrawString(text, font, hb, new RectangleF(rect.X - d, rect.Y + d, rect.Width, rect.Height), sf);
                        g.DrawString(text, font, hb, new RectangleF(rect.X + d, rect.Y + d, rect.Width, rect.Height), sf);
                    }
                    using (Brush lb = new SolidBrush(Color.FromArgb(aDrop, 255, 255, 255)))
                        g.DrawString(text, font, lb, new RectangleF(rect.X, rect.Y + Math.Max(0.8f, 0.9f * dpi), rect.Width, rect.Height), sf);
                }
                else
                {
                    int aSurr = Math.Max(1, Math.Min(160, (int)Math.Round(46.0 * scale)));
                    int aDrop = Math.Max(1, Math.Min(200, (int)Math.Round(116.0 * scale)));
                    int aSoft = Math.Max(1, Math.Min(140, (int)Math.Round(42.0 * scale)));
                    using (Brush sb = new SolidBrush(Color.FromArgb(aSurr, 0, 0, 0)))
                    {
                        g.DrawString(text, font, sb, new RectangleF(rect.X - d, rect.Y - d, rect.Width, rect.Height), sf);
                        g.DrawString(text, font, sb, new RectangleF(rect.X + d, rect.Y - d, rect.Width, rect.Height), sf);
                        g.DrawString(text, font, sb, new RectangleF(rect.X - d, rect.Y + d, rect.Width, rect.Height), sf);
                        g.DrawString(text, font, sb, new RectangleF(rect.X + d, rect.Y + d, rect.Width, rect.Height), sf);
                    }
                    using (Brush db = new SolidBrush(Color.FromArgb(aDrop, 0, 0, 0)))
                        g.DrawString(text, font, db, new RectangleF(rect.X, rect.Y + Math.Max(0.95f, 1.05f * dpi), rect.Width, rect.Height), sf);
                    using (Brush fb = new SolidBrush(Color.FromArgb(aSoft, 0, 0, 0)))
                        g.DrawString(text, font, fb, new RectangleF(rect.X, rect.Y + Math.Max(1.45f, 1.65f * dpi), rect.Width, rect.Height), sf);
                }
            }
            using (Brush tb = new SolidBrush(color))
                g.DrawString(text, font, tb, rect, sf);
        }

        private static void DrawGlassTextAt(Graphics g, string text, Font font, Color color, float x, float y, StringFormat sf, FenceTheme theme, float dpi, float haloStrength = 1f)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (UsesGlassTextHalo(theme) && color.A >= 28 && haloStrength > 0.01f)
            {
                bool darkInk = IsLightBody(theme);
                float scale = (color.A / 255f) * Math.Max(0f, Math.Min(1.5f, haloStrength));
                float d = Math.Max(0.75f, 0.85f * dpi);
                if (darkInk)
                {
                    int aDiag = Math.Max(1, Math.Min(160, (int)Math.Round(42.0 * scale)));
                    int aDrop = Math.Max(1, Math.Min(160, (int)Math.Round(38.0 * scale)));
                    using (Brush hb = new SolidBrush(Color.FromArgb(aDiag, 255, 255, 255)))
                    {
                        g.DrawString(text, font, hb, x - d, y - d, sf);
                        g.DrawString(text, font, hb, x + d, y - d, sf);
                        g.DrawString(text, font, hb, x - d, y + d, sf);
                        g.DrawString(text, font, hb, x + d, y + d, sf);
                    }
                    using (Brush lb = new SolidBrush(Color.FromArgb(aDrop, 255, 255, 255)))
                        g.DrawString(text, font, lb, x, y + Math.Max(0.9f, 1.0f * dpi), sf);
                }
                else
                {
                    int aSurr = Math.Max(1, Math.Min(160, (int)Math.Round(46.0 * scale)));
                    int aDrop = Math.Max(1, Math.Min(200, (int)Math.Round(116.0 * scale)));
                    int aSoft = Math.Max(1, Math.Min(140, (int)Math.Round(42.0 * scale)));
                    using (Brush sb = new SolidBrush(Color.FromArgb(aSurr, 0, 0, 0)))
                    {
                        g.DrawString(text, font, sb, x - d, y - d, sf);
                        g.DrawString(text, font, sb, x + d, y - d, sf);
                        g.DrawString(text, font, sb, x - d, y + d, sf);
                        g.DrawString(text, font, sb, x + d, y + d, sf);
                    }
                    using (Brush db = new SolidBrush(Color.FromArgb(aDrop, 0, 0, 0)))
                        g.DrawString(text, font, db, x, y + Math.Max(1.0f, 1.15f * dpi), sf);
                    using (Brush fb = new SolidBrush(Color.FromArgb(aSoft, 0, 0, 0)))
                        g.DrawString(text, font, fb, x, y + Math.Max(1.55f, 1.75f * dpi), sf);
                }
            }
            using (Brush tb = new SolidBrush(color))
                g.DrawString(text, font, tb, x, y, sf);
        }

        private static void DrawThinScrollbar(Graphics g, Rectangle viewport, int scrollOffset, int maxScroll, FenceTheme theme, float dpi)
        {
            if (maxScroll <= 2 || viewport.Height < 24) return;
            int totalH = viewport.Height + maxScroll;
            int barW = Math.Max(2, (int)Math.Round(3 * dpi));
            int thumbH = Math.Max((int)Math.Round(18 * dpi), (int)Math.Round(viewport.Height * (viewport.Height / (double)totalH)));
            int travel = Math.Max(1, viewport.Height - thumbH - 4);
            int thumbY = viewport.Y + 2 + (int)Math.Round(travel * (scrollOffset / (double)maxScroll));
            Rectangle tr = new Rectangle(viewport.Right - barW, thumbY, barW, thumbH);
            using (GraphicsPath tp = FenceChromeForm.CreateRoundRectPath(tr, Math.Max(1, barW / 2)))
            using (Brush tb = new SolidBrush(MutedInk(theme, 82)))
                g.FillPath(tb, tp);
        }

        private static Color LerpColor(Color a, Color b, float t)
        {
            float k = Math.Max(0f, Math.Min(1f, t));
            return Color.FromArgb(
                (int)Math.Round(a.A + (b.A - a.A) * k),
                (int)Math.Round(a.R + (b.R - a.R) * k),
                (int)Math.Round(a.G + (b.G - a.G) * k),
                (int)Math.Round(a.B + (b.B - a.B) * k));
        }

        internal static double EvalCalendarSmoothEase(double u)
        {
            double t = Math.Max(0.0, Math.Min(1.0, u));
            // Organic S-curve blend (72% C2 quintic smootherstep + 28% cubic ease-out):
            // gentle responsive takeoff, unhurried visible glide, and soft cushioned magnetic landing.
            double sCurve = t * t * t * (t * (t * 6.0 - 15.0) + 10.0);
            double cOut = 1.0 - Math.Pow(1.0 - t, 3.0);
            return sCurve * 0.72 + cOut * 0.28;
        }

        internal static double ComputeCalendarDistanceDurationMs(double cellDist)
        {
            double d = Math.Max(0.0, cellDist);
            // Distance-proportional Fitts-law curve:
            //   1 cell (adjacent day)  -> ~175ms (crisp & immediate)
            //   2 cells                -> ~251ms
            //   3 cells                -> ~322ms
            //   4 cells                -> ~389ms
            //   5 cells                -> ~453ms
            //   6 cells                -> ~516ms
            //   7+ cells (far corners) -> ~577-620ms (relaxed fluid sweep)
            return Math.Max(160.0, Math.Min(620.0, 80.0 + Math.Pow(d, 0.85) * 95.0));
        }

        private static double ComputeCalendarDateTransitionDurationMs(WidgetRuntimeState state, int targetYear, int targetMonth, DateTime targetDate)
        {
            int targetMonthKey = targetYear * 100 + targetMonth;
            if (state != null && state.CalSelAnimInitialized && state.CalSelMonthKey == targetMonthKey)
            {
                DateTime firstOfMonth = new DateTime(targetYear, targetMonth, 1);
                DateTime gridStart = firstOfMonth.AddDays(-(int)firstOfMonth.DayOfWeek);
                int offset = (int)(targetDate.Date - gridStart.Date).TotalDays;
                if (offset >= 0 && offset < 42)
                {
                    double dc = (offset % 7) - state.CalSelCurCol;
                    double dr = (offset / 7) - state.CalSelCurRow;
                    double dist = Math.Sqrt(dc * dc + dr * dr);
                    return ComputeCalendarDistanceDurationMs(dist);
                }
            }
            if (state != null)
            {
                int monthDiff = Math.Abs((targetYear * 12 + targetMonth) - (state.CalendarYear * 12 + state.CalendarMonth));
                double daySpan = Math.Abs((targetDate.Date - state.SelectedDate.Date).TotalDays);
                if (monthDiff > 0 && daySpan < 0.5)
                    return Math.Min(480.0, 290.0 + Math.Pow(monthDiff, 0.7) * 55.0);
                if (daySpan <= 6.0)
                    return ComputeCalendarDistanceDurationMs(Math.Max(monthDiff > 0 ? 1.8 : 1.0, Math.Min(3.5, daySpan)));
                double equivCells = Math.Min(7.5, 4.0 + Math.Pow(Math.Max(1.0, daySpan / 14.0), 0.55) * 1.35);
                return ComputeCalendarDistanceDurationMs(equivCells);
            }
            return 340.0;
        }

        internal static bool StepWidgetAnimations(WidgetRuntimeState state)
        {
            if (state == null) return false;
            bool anyActive = false;
            long nowTicks = Stopwatch.GetTimestamp();

            if (state.ClockTabAnimating)
            {
                const double durationMs = 260.0;
                double elapsedMs = (nowTicks - state.ClockTabAnimStartTicks) * 1000.0 / Stopwatch.Frequency;
                if (elapsedMs >= durationMs)
                {
                    state.ClockTabAnimPos = state.ClockTabAnimTarget;
                    state.ClockTabAnimating = false;
                }
                else
                {
                    double u = Math.Max(0.0, Math.Min(1.0, elapsedMs / durationMs));
                    double ease = 1.0 - Math.Pow(1.0 - u, 3.0);
                    state.ClockTabAnimPos = (float)(state.ClockTabAnimFrom + (state.ClockTabAnimTarget - state.ClockTabAnimFrom) * ease);
                    anyActive = true;
                }
            }

            if (state.CalendarAgendaAnimating)
            {
                double calDurationMs = Math.Max(140.0, state.CalendarAgendaDurationMs);
                double elapsedMs = (nowTicks - state.CalendarAgendaStartTicks) * 1000.0 / Stopwatch.Frequency;
                if (elapsedMs >= calDurationMs)
                {
                    state.CalendarAgendaCurH = state.CalendarAgendaTargetH;
                    state.CalendarAgendaAnimating = false;
                }
                else
                {
                    double ease = EvalCalendarSmoothEase(elapsedMs / calDurationMs);
                    state.CalendarAgendaCurH = (float)(state.CalendarAgendaFromH + (state.CalendarAgendaTargetH - state.CalendarAgendaFromH) * ease);
                    anyActive = true;
                }
            }

            if (state.CalSelAnimating)
            {
                double selDurMs = Math.Max(140.0, state.CalSelDurationMs);
                double elapsedMs = (nowTicks - state.CalSelStartTicks) * 1000.0 / Stopwatch.Frequency;
                if (elapsedMs >= selDurMs)
                {
                    state.CalSelCurCol = state.CalSelTargetCol;
                    state.CalSelCurRow = state.CalSelTargetRow;
                    state.CalSelAnimProgress = 1f;
                    state.CalSelAnimating = false;
                }
                else
                {
                    double u = Math.Max(0.0, Math.Min(1.0, elapsedMs / selDurMs));
                    double ease = EvalCalendarSmoothEase(u);
                    state.CalSelCurCol = (float)(state.CalSelFromCol + (state.CalSelTargetCol - state.CalSelFromCol) * ease);
                    state.CalSelCurRow = (float)(state.CalSelFromRow + (state.CalSelTargetRow - state.CalSelFromRow) * ease);
                    state.CalSelAnimProgress = (float)u;
                    anyActive = true;
                }
            }

            if (state.CalTodayAnimating)
            {
                double fadeDurMs = Math.Max(140.0, state.CalTodayDurationMs);
                double elapsedMs = (nowTicks - state.CalTodayStartTicks) * 1000.0 / Stopwatch.Frequency;
                if (elapsedMs >= fadeDurMs)
                {
                    state.CalTodayAlpha = state.CalTodayTargetAlpha;
                    state.CalTodayAnimating = false;
                }
                else
                {
                    double ease = EvalCalendarSmoothEase(elapsedMs / fadeDurMs);
                    state.CalTodayAlpha = (float)(state.CalTodayFromAlpha + (state.CalTodayTargetAlpha - state.CalTodayFromAlpha) * ease);
                    anyActive = true;
                }
            }

            if (state.CalAgendaSlideAnimating)
            {
                double slideDurMs = Math.Max(140.0, state.CalAgendaSlideDurationMs);
                double elapsedMs = (nowTicks - state.CalAgendaSlideStartTicks) * 1000.0 / Stopwatch.Frequency;
                if (elapsedMs >= slideDurMs)
                {
                    state.CalAgendaSlideProgress = 1f;
                    state.CalAgendaSlideAnimating = false;
                    state.CalAgendaHasPrevDate = false;
                }
                else
                {
                    state.CalAgendaSlideProgress = (float)Math.Max(0.0, Math.Min(1.0, elapsedMs / slideDurMs));
                    anyActive = true;
                }
            }

            if (state.CalMonthSlideAnimating)
            {
                double monthDurMs = Math.Max(140.0, state.CalMonthSlideDurationMs);
                double elapsedMs = (nowTicks - state.CalMonthSlideStartTicks) * 1000.0 / Stopwatch.Frequency;
                if (elapsedMs >= monthDurMs)
                {
                    state.CalMonthSlideProgress = 1f;
                    state.CalMonthSlideAnimating = false;
                    state.CalMonthHasPrev = false;
                }
                else
                {
                    state.CalMonthSlideProgress = (float)Math.Max(0.0, Math.Min(1.0, elapsedMs / monthDurMs));
                    anyActive = true;
                }
            }

            return anyActive;
        }

        internal static List<LinkedTodoRef> CollectLinkedTodosForDate(IList<FenceConfig> allFences, DateTime day, WidgetStoreData widgetStore = null)
        {
            var list = new List<LinkedTodoRef>();
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            DateTime target = day.Date;
            if (allFences != null)
            {
                for (int i = 0; i < allFences.Count; i++)
                {
                    var fc = allFences[i];
                    if (fc == null || !string.Equals(CardKinds.Normalize(fc.CardKind), CardKinds.Todo, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (fc.WidgetData == null || fc.WidgetData.TodoItems == null) continue;
                    for (int j = 0; j < fc.WidgetData.TodoItems.Count; j++)
                    {
                        var item = fc.WidgetData.TodoItems[j];
                        if (item != null && !string.IsNullOrWhiteSpace(item.Text) && seenIds.Add(item.Id) && item.OccursOnDate(target))
                            list.Add(new LinkedTodoRef { OwnerFence = fc, Item = item });
                    }
                }
            }
            if (widgetStore != null && widgetStore.TodoItems != null)
            {
                for (int j = 0; j < widgetStore.TodoItems.Count; j++)
                {
                    var item = widgetStore.TodoItems[j];
                    if (item != null && !string.IsNullOrWhiteSpace(item.Text) && seenIds.Add(item.Id) && item.OccursOnDate(target))
                        list.Add(new LinkedTodoRef { OwnerFence = null, Item = item });
                }
            }
            return list
                .OrderBy(x => x.Item.IsUpcomingDeadlineOnDate(target) ? 1 : 0)
                .ThenBy(x => x.Item.Done ? 1 : 0)
                .ThenBy(x =>
                {
                    DateTime dd;
                    return x.Item.IsUpcomingDeadlineOnDate(target) && x.Item.TryGetDueDate(out dd) ? dd : DateTime.MinValue;
                })
                .ThenByDescending(x => x.Item.Priority)
                .ThenBy(x => string.IsNullOrEmpty(x.Item.StartTime) ? (x.Item.DueTime ?? "99:99") : x.Item.StartTime, StringComparer.Ordinal)
                .ToList();
        }

        internal static List<LinkedTodoRef> CollectUndatedTodos(IList<FenceConfig> allFences, WidgetStoreData widgetStore = null)
        {
            var list = new List<LinkedTodoRef>();
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            if (allFences != null)
            {
                for (int i = 0; i < allFences.Count; i++)
                {
                    var fc = allFences[i];
                    if (fc == null || !string.Equals(CardKinds.Normalize(fc.CardKind), CardKinds.Todo, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (fc.WidgetData == null || fc.WidgetData.TodoItems == null) continue;
                    for (int j = 0; j < fc.WidgetData.TodoItems.Count; j++)
                    {
                        var item = fc.WidgetData.TodoItems[j];
                        if (item != null && !string.IsNullOrWhiteSpace(item.Text) && !item.HasAnySchedule && seenIds.Add(item.Id))
                            list.Add(new LinkedTodoRef { OwnerFence = fc, Item = item });
                    }
                }
            }
            if (widgetStore != null && widgetStore.TodoItems != null)
            {
                for (int j = 0; j < widgetStore.TodoItems.Count; j++)
                {
                    var item = widgetStore.TodoItems[j];
                    if (item != null && !string.IsNullOrWhiteSpace(item.Text) && !item.HasAnySchedule && seenIds.Add(item.Id))
                        list.Add(new LinkedTodoRef { OwnerFence = null, Item = item });
                }
            }
            return list
                .OrderBy(x => x.Item.Done ? 1 : 0)
                .ThenByDescending(x => x.Item.Priority)
                .ToList();
        }

        internal static List<LinkedTodoRef> CollectOverdueTodos(IList<FenceConfig> allFences, DateTime today, WidgetStoreData widgetStore = null)
        {
            var list = new List<LinkedTodoRef>();
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            if (allFences != null)
            {
                for (int i = 0; i < allFences.Count; i++)
                {
                    var fc = allFences[i];
                    if (fc == null || !string.Equals(CardKinds.Normalize(fc.CardKind), CardKinds.Todo, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (fc.WidgetData == null || fc.WidgetData.TodoItems == null) continue;
                    for (int j = 0; j < fc.WidgetData.TodoItems.Count; j++)
                    {
                        var item = fc.WidgetData.TodoItems[j];
                        if (item != null && !string.IsNullOrWhiteSpace(item.Text) && item.IsPastDayOverdue(today) && seenIds.Add(item.Id))
                            list.Add(new LinkedTodoRef { OwnerFence = fc, Item = item });
                    }
                }
            }
            if (widgetStore != null && widgetStore.TodoItems != null)
            {
                for (int j = 0; j < widgetStore.TodoItems.Count; j++)
                {
                    var item = widgetStore.TodoItems[j];
                    if (item != null && !string.IsNullOrWhiteSpace(item.Text) && item.IsPastDayOverdue(today) && seenIds.Add(item.Id))
                        list.Add(new LinkedTodoRef { OwnerFence = null, Item = item });
                }
            }
            return list
                .OrderByDescending(x => x.Item.Priority)
                .ThenBy(x =>
                {
                    DateTime d;
                    if (x.Item.TryGetDueDate(out d)) return d;
                    if (x.Item.TryGetStartDate(out d)) return d;
                    return DateTime.MaxValue;
                })
                .ToList();
        }

        private static Dictionary<string, List<LinkedTodoRef>> BuildMonthTodoIndex(IList<FenceConfig> allFences, DateTime gridStart, int gridDays, WidgetStoreData widgetStore = null)
        {
            var map = new Dictionary<string, List<LinkedTodoRef>>(StringComparer.Ordinal);
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            DateTime gridEnd = gridStart.AddDays(gridDays - 1);

            Action<FenceConfig, TodoItemData> addItem = (ownerFence, item) =>
            {
                if (item == null || string.IsNullOrWhiteSpace(item.Text) || !item.HasAnySchedule || !seenIds.Add(item.Id))
                    return;

                DateTime sd, dd;
                bool hasS = item.TryGetStartDate(out sd);
                bool hasD = item.TryGetDueDate(out dd);
                DateTime lo, hi;
                if (item.IsSingleDaySchedule)
                {
                    // Single-day tasks ("仅当日") mark only their exact scheduled date on the month grid.
                    lo = hi = hasS ? sd : dd;
                }
                else if (hasS && hasD && sd <= dd)
                {
                    // Deadline tasks with an explicit start date mark their active [start..due] span.
                    lo = sd;
                    hi = dd;
                }
                else
                {
                    // Deadline tasks without a start date mark their due date cell on the grid (keeping earlier cells uncluttered),
                    // while selecting any date <= dueDate still surfaces them under "截止前完成" in the agenda panel.
                    lo = hi = hasD ? dd : sd;
                }
                if (hi < gridStart || lo > gridEnd) return;

                DateTime cur = lo < gridStart ? gridStart : lo;
                DateTime end = hi > gridEnd ? gridEnd : hi;
                int spanGuard = 0;
                while (cur <= end && spanGuard++ < 42)
                {
                    string key = cur.ToString("yyyy-MM-dd");
                    List<LinkedTodoRef> bucket;
                    if (!map.TryGetValue(key, out bucket))
                    {
                        bucket = new List<LinkedTodoRef>();
                        map[key] = bucket;
                    }
                    bucket.Add(new LinkedTodoRef { OwnerFence = ownerFence, Item = item });
                    cur = cur.AddDays(1);
                }
            };

            if (allFences != null)
            {
                for (int i = 0; i < allFences.Count; i++)
                {
                    var fc = allFences[i];
                    if (fc == null || !string.Equals(CardKinds.Normalize(fc.CardKind), CardKinds.Todo, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (fc.WidgetData == null || fc.WidgetData.TodoItems == null) continue;
                    for (int j = 0; j < fc.WidgetData.TodoItems.Count; j++)
                        addItem(fc, fc.WidgetData.TodoItems[j]);
                }
            }
            if (widgetStore != null && widgetStore.TodoItems != null)
            {
                for (int j = 0; j < widgetStore.TodoItems.Count; j++)
                    addItem(null, widgetStore.TodoItems[j]);
            }
            return map;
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

            if (pct <= 0)
            {
                using (GraphicsPath clearPath = FenceChromeForm.CreateBottomRoundedPath(bodyRect, Math.Max(1, cornerRadius)))
                using (Brush hitBrush = new SolidBrush(Color.FromArgb(1, theme.BodyGlaze.R, theme.BodyGlaze.G, theme.BodyGlaze.B)))
                    g.FillPath(hitBrush, clearPath);
                return;
            }

            if (LiquidGlassOpticalEngine.IsPureSolidOpaquePigment(theme, pct))
            {
                using (GraphicsPath solidPath = FenceChromeForm.CreateBottomRoundedPath(bodyRect, Math.Max(1, cornerRadius)))
                using (Brush solidBrush = new SolidBrush(Color.FromArgb(255, theme.BodyGlaze.R, theme.BodyGlaze.G, theme.BodyGlaze.B)))
                    g.FillPath(solidBrush, solidPath);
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

            int targetAlpha = Math.Max(2, (int)LiquidGlassOpticalEngine.ComputeFallbackSurfaceAlpha(theme.StyleKind, pct, false));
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

        /// <summary>
        /// Computes a subtle, disciplined desktop readability lift (capped strictly at 1.14x — NEVER zoomed-in giant text!)
        /// for large external-monitor cards, investing the extra space into richer multi-column / planner layouts instead!
        /// </summary>
        internal static float ComputeWidgetUiScale(Rectangle bodyRect, float dpi, string cardKind)
        {
            float d = Math.Max(1f, dpi);
            if (bodyRect.Width <= 0 || bodyRect.Height <= 0) return d;
            float wDip = bodyRect.Width / d;
            float hDip = bodyRect.Height / d;
            string normKind = CardKinds.Normalize(cardKind);
            float refW, refH;
            if (normKind == CardKinds.Calendar)
            {
                bool isSplit = wDip >= 385f && hDip >= 165f;
                refW = isSplit ? 460f : 340f;
                refH = isSplit ? 260f : 300f;
            }
            else
            {
                refW = 340f;
                refH = 250f;
            }
            float rw = wDip / refW;
            float rh = hDip / refH;
            float minR = Math.Min(rw, rh);
            if (minR <= 1.25f) return d;
            float geoR = (float)Math.Sqrt(rw * rh);
            float ratio = Math.Min(minR * 1.12f, 0.70f * minR + 0.30f * geoR);
            // Gentle desktop legibility lift (e.g. 100%-DPI 2560x1440 QHD -> ~1.09-1.12x, crisp ~14px text),
            // leaving room for multi-column grids, inline calendar event chips, and dual-pane dashboards!
            float boost = 1f + Math.Min(0.14f, (ratio - 1.25f) * 0.14f);
            float safeMaxBoost = Math.Max(1f, minR * 0.96f);
            boost = Math.Min(boost, safeMaxBoost);
            return d * Math.Max(1f, Math.Min(1.14f, boost));
        }

        public static void DrawWidgetBody(
            Graphics g,
            FenceConfig cfg,
            Rectangle bodyRect,
            FenceTheme theme,
            float dpi,
            WidgetRuntimeState state,
            IList<FenceConfig> allFences = null,
            WidgetStoreData widgetStore = null)
        {
            state.HitRegions.Clear();
            state.MaxScrollPx = 0;
            state.CalendarAgendaMaxScrollPx = 0;
            state.CalendarAgendaRect = Rectangle.Empty;
            if (bodyRect.Width < 36 || bodyRect.Height < 36) return;

            float uiScale = ComputeWidgetUiScale(bodyRect, dpi, cfg.CardKind);
            state.LastUiScale = uiScale;

            var data = cfg.EnsureWidgetData();
            bool ultraCompactW = bodyRect.Width < (int)Math.Round(110 * uiScale);
            bool compactW = !ultraCompactW && bodyRect.Width < (int)Math.Round(165 * uiScale);
            bool compactH = bodyRect.Height < (int)Math.Round(140 * uiScale);
            int padX = ultraCompactW
                ? Math.Max(4, (int)Math.Round(4 * uiScale))
                : (compactW ? Math.Max(6, (int)Math.Round(7 * uiScale)) : Math.Max(10, (int)Math.Round(12 * uiScale)));
            int padTop = compactH ? Math.Max(5, (int)Math.Round(6 * uiScale)) : Math.Max(7, (int)Math.Round(9 * uiScale));
            int brutalExtra = theme.StyleKind == CardStyleKind.NeoBrutalism ? Math.Max(2, (int)Math.Round(2.5f * uiScale)) : 0;
            int padBottom = (compactH ? Math.Max(7, (int)Math.Round(8 * uiScale)) : Math.Max(10, (int)Math.Round(12 * uiScale))) + brutalExtra;
            Rectangle content = new Rectangle(
                bodyRect.X + padX,
                bodyRect.Y + padTop,
                Math.Max(16, bodyRect.Width - padX * 2),
                Math.Max(16, bodyRect.Height - padTop - padBottom));

            GraphicsState saved = g.Save();
            g.SetClip(bodyRect, CombineMode.Intersect);
            try
            {
                switch (CardKinds.Normalize(cfg.CardKind))
                {
                    case CardKinds.Calendar:
                        DrawCalendar(g, data, content, theme, uiScale, state, allFences, widgetStore);
                        break;
                    case CardKinds.Todo:
                        DrawTodo(g, data, content, theme, uiScale, state);
                        break;
                    case CardKinds.Note:
                        DrawNote(g, data, content, theme, uiScale, state);
                        break;
                    case CardKinds.Clock:
                        DrawClock(g, data, content, theme, uiScale, state);
                        break;
                    case CardKinds.Countdown:
                        DrawCountdown(g, data, content, theme, uiScale, state);
                        break;
                    case CardKinds.SysMon:
                        DrawSysMon(g, content, theme, uiScale, state);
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

        private static void DrawPillButton(Graphics g, Rectangle r, string text, Font font, FenceTheme theme, bool accentFill, bool hover, float dpi, bool borderless = false, float alphaScale = 1f)
        {
            if (r.Width <= 2 || r.Height <= 2 || alphaScale <= 0.01f) return;
            float a = Math.Max(0f, Math.Min(1f, alphaScale));
            Rectangle drawR = new Rectangle(r.X, r.Y, Math.Max(2, r.Width - 1), Math.Max(2, r.Height - 1));
            int rad = Math.Max(4, Math.Min(drawR.Height / 2, (int)Math.Round(7 * dpi)));
            Color baseFill = accentFill
                ? (hover ? Color.FromArgb(252, theme.AccentColor) : Color.FromArgb(238, theme.AccentColor))
                : SoftPillFill(theme, hover);
            Color baseFg = accentFill ? AccentOnText(theme.AccentColor) : BodyInk(theme);
            Color fill = a >= 0.995f ? baseFill : Color.FromArgb(Math.Max(1, (int)Math.Round(baseFill.A * a)), baseFill);
            Color fg = a >= 0.995f ? baseFg : Color.FromArgb(Math.Max(1, (int)Math.Round(baseFg.A * a)), baseFg);

            using (GraphicsPath p = FenceChromeForm.CreateRoundRectPath(drawR, rad))
            using (Brush bg = new SolidBrush(fill))
            {
                g.FillPath(bg, p);
                if (!accentFill && !borderless)
                {
                    Color bdCol = SubtleHairline(theme);
                    if (a < 0.995f) bdCol = Color.FromArgb(Math.Max(1, (int)Math.Round(bdCol.A * a)), bdCol);
                    using (Pen border = new Pen(bdCol, 1f))
                        g.DrawPath(border, p);
                }
            }
            using (Brush tb = new SolidBrush(fg))
            using (StringFormat sf = CreateTypoFormat(StringAlignment.Center, StringAlignment.Center))
                g.DrawString(text, font, tb, drawR, sf);
        }

        private static void DrawSurfaceTile(Graphics g, Rectangle r, FenceTheme theme, float dpi, bool hovered = false, int radiusDip = 8)
        {
            if (r.Width <= 2 || r.Height <= 2) return;
            Rectangle drawR = new Rectangle(r.X, r.Y, Math.Max(2, r.Width - 1), Math.Max(2, r.Height - 1));
            int rad = Math.Max(4, (int)Math.Round(radiusDip * dpi));
            using (GraphicsPath p = FenceChromeForm.CreateRoundRectPath(drawR, rad))
            using (Brush bg = new SolidBrush(hovered ? SoftPillFill(theme, true) : SoftCardFill(theme)))
            using (Pen border = new Pen(SubtleHairline(theme), 1f))
            {
                g.FillPath(bg, p);
                g.DrawPath(border, p);
            }
        }

        private static void DrawCalendarNavArrowButton(Graphics g, Rectangle r, bool isNext, FenceTheme theme, bool hover, float dpi)
        {
            if (r.Width <= 2 || r.Height <= 2) return;
            Rectangle drawR = new Rectangle(r.X, r.Y, Math.Max(2, r.Width - 1), Math.Max(2, r.Height - 1));
            int rad = Math.Max(4, Math.Min(drawR.Height / 2, (int)Math.Round(6.5f * dpi)));
            Color fill = hover ? AccentSoftTint(theme, 26, 46) : SoftPillFill(theme, false);
            Color borderCol = hover ? Color.FromArgb(145, ReadableAccent(theme.AccentColor, theme)) : SubtleHairline(theme);
            Color strokeCol = hover ? ReadableAccent(theme.AccentColor, theme) : Color.FromArgb(220, BodyInk(theme));

            using (GraphicsPath p = FenceChromeForm.CreateRoundRectPath(drawR, rad))
            using (Brush bg = new SolidBrush(fill))
            using (Pen bd = new Pen(borderCol, 1f))
            {
                g.FillPath(bg, p);
                g.DrawPath(bd, p);
            }

            // Geometrically exact vector chevron centered on drawR (zero font baseline/overhang bias!)
            float cx = drawR.X + drawR.Width * 0.5f;
            float cy = drawR.Y + drawR.Height * 0.5f;
            float armY = Math.Max(2.8f, Math.Min(drawR.Height * 0.21f, 4.0f * dpi));
            float armX = armY * 0.56f;
            float strokeW = Math.Max(1.4f, 1.5f * dpi);
            PointF[] pts = isNext
                ? new[]
                {
                    new PointF(cx - armX, cy - armY),
                    new PointF(cx + armX, cy),
                    new PointF(cx - armX, cy + armY)
                }
                : new[]
                {
                    new PointF(cx + armX, cy - armY),
                    new PointF(cx - armX, cy),
                    new PointF(cx + armX, cy + armY)
                };
            using (Pen cp = new Pen(strokeCol, strokeW) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                g.DrawLines(cp, pts);
        }

        private static float MeasureDigitPathMidY(FontFamily family, FontStyle style, float emSizePx, StringFormat sf)
        {
            using (var p = new GraphicsPath())
            {
                p.AddString("08", family, (int)style, emSizePx, PointF.Empty, sf);
                RectangleF b = p.GetBounds();
                return b.Y + b.Height * 0.5f;
            }
        }

        private static void DrawLockedBaselineDayNumber(
            Graphics g,
            string text,
            FontFamily family,
            FontStyle style,
            float emSizePx,
            float refMidY,
            RectangleF rect,
            Color color,
            StringFormat sf,
            FenceTheme theme = null,
            float dpi = 1f,
            bool allowHalo = false)
        {
            using (var p = new GraphicsPath())
            {
                p.AddString(text, family, (int)style, emSizePx, PointF.Empty, sf);
                RectangleF gb = p.GetBounds();
                if (gb.Width <= 0.01f || gb.Height <= 0.01f) return;
                float tx = (rect.X + rect.Width * 0.5f) - (gb.X + gb.Width * 0.5f);
                float ty = (rect.Y + rect.Height * 0.5f) - refMidY;
                using (var m = new Matrix())
                {
                    m.Translate(tx, ty);
                    p.Transform(m);
                }
                if (allowHalo && UsesGlassTextHalo(theme) && color.A >= 28)
                {
                    bool darkInk = IsLightBody(theme);
                    float alphaFrac = color.A / 255f;
                    if (darkInk)
                    {
                        int aOuter = Math.Max(1, (int)Math.Round(34.0 * alphaFrac));
                        int aInner = Math.Max(1, (int)Math.Round(72.0 * alphaFrac));
                        using (Pen pOut = new Pen(Color.FromArgb(aOuter, 255, 255, 255), Math.Max(3.2f, 3.6f * dpi)) { LineJoin = LineJoin.Round })
                        using (Pen pIn = new Pen(Color.FromArgb(aInner, 255, 255, 255), Math.Max(1.8f, 2.0f * dpi)) { LineJoin = LineJoin.Round })
                        {
                            g.DrawPath(pOut, p);
                            g.DrawPath(pIn, p);
                        }
                    }
                    else
                    {
                        int aDrop = Math.Max(1, (int)Math.Round(115.0 * alphaFrac));
                        int aOuter = Math.Max(1, (int)Math.Round(42.0 * alphaFrac));
                        int aInner = Math.Max(1, (int)Math.Round(76.0 * alphaFrac));
                        GraphicsState st = g.Save();
                        g.TranslateTransform(0f, Math.Max(0.8f, 0.9f * dpi));
                        using (Brush db = new SolidBrush(Color.FromArgb(aDrop, 0, 0, 0)))
                            g.FillPath(db, p);
                        g.Restore(st);
                        using (Pen pOut = new Pen(Color.FromArgb(aOuter, 0, 0, 0), Math.Max(3.0f, 3.4f * dpi)) { LineJoin = LineJoin.Round })
                        using (Pen pIn = new Pen(Color.FromArgb(aInner, 0, 0, 0), Math.Max(1.6f, 1.8f * dpi)) { LineJoin = LineJoin.Round })
                        {
                            g.DrawPath(pOut, p);
                            g.DrawPath(pIn, p);
                        }
                    }
                }
                using (Brush br = new SolidBrush(color))
                    g.FillPath(br, p);
            }
        }

        // ==================== 1. CALENDAR WIDGET (WITH LIVE TODO INTEGRATION) ====================
        private static void DrawCalendar(
            Graphics g,
            WidgetCardData data,
            Rectangle area,
            FenceTheme theme,
            float dpi,
            WidgetRuntimeState state,
            IList<FenceConfig> allFences,
            WidgetStoreData widgetStore)
        {
            DateTime today = DateTime.Today;
            state.LastObservedDate = today;
            if (state.CalendarYear < 1900 || state.CalendarYear > 2200)
            {
                state.CalendarYear = today.Year;
                state.CalendarMonth = today.Month;
            }

            // Inspect SelectedDate & undated Todo items upfront so empty dates never waste space
            // while unscheduled todos remain immediately discoverable & manageable!
            DateTime selDay = state.SelectedDate.Date;
            string selKey = selDay.ToString("yyyy-MM-dd");
            string selNoteText;
            bool selHasNote = data.CalendarNotes.TryGetValue(selKey, out selNoteText) && !string.IsNullOrWhiteSpace(selNoteText);
            var selTodos = CollectLinkedTodosForDate(allFences, selDay, widgetStore);
            var overdueTodos = CollectOverdueTodos(allFences, today, widgetStore);
            var undatedTodos = CollectUndatedTodos(allFences, widgetStore);
            int activeUndatedCount = 0;
            for (int i = 0; i < undatedTodos.Count; i++)
                if (!undatedTodos[i].Item.Done) activeUndatedCount++;
            if (undatedTodos.Count == 0 && state.CalendarShowUndated)
                state.CalendarShowUndated = false;

            int selEventCount = selTodos.Count + (selHasNote ? 1 : 0);

            // Decide layout: Wide split (calendar left + agenda right) vs standard vertical stacked.
            // On large external-monitor cards (>= 620 DIP wide), give the Month Planner Grid 58% width
            // so each day cell can display inline color-coded event chips while keeping the right agenda crisp & balanced!
            bool splitLayout = area.Width >= (int)Math.Round(385 * dpi) && area.Height >= (int)Math.Round(165 * dpi);
            bool spaciousPlannerSplit = splitLayout && area.Width >= (int)Math.Round(620 * dpi);
            int splitGap = Math.Max(8, (int)Math.Round((spaciousPlannerSplit ? 12 : 10) * dpi));
            float calFrac = spaciousPlannerSplit ? 0.585f : 0.515f;
            Rectangle calArea = splitLayout
                ? new Rectangle(area.X, area.Y, (int)Math.Round(area.Width * calFrac), area.Height)
                : area;

            bool tightW = calArea.Width < (int)Math.Round(165 * dpi);
            bool compactW = calArea.Width < (int)Math.Round(205 * dpi);
            int navH = tightW
                ? Math.Max(18, (int)Math.Round(19 * dpi))
                : (compactW ? Math.Max(19, (int)Math.Round(20 * dpi)) : Math.Max(20, (int)Math.Round(21 * dpi)));
            int btnW = navH; // exact square nav icon buttons so vector chevrons sit visually balanced
            int todayW = tightW
                ? Math.Max(22, (int)Math.Round(24 * dpi))
                : (compactW ? Math.Max(28, (int)Math.Round(30 * dpi)) : Math.Max(36, (int)Math.Round(38 * dpi)));
            // Strictly equal gap between "今天", "<", and ">" (show "今天" ONLY when away from today)
            int navGap = tightW ? Math.Max(3, (int)Math.Round(3 * dpi)) : Math.Max(4, (int)Math.Round(4f * dpi));
            int titleGap = tightW ? Math.Max(3, (int)Math.Round(4 * dpi)) : Math.Max(5, (int)Math.Round(6 * dpi));

            bool onToday = !state.CalendarShowUndated &&
                           state.CalendarYear == today.Year &&
                           state.CalendarMonth == today.Month &&
                           state.SelectedDate.Date == today;
            bool showTodayBtn = !onToday;

            // Synchronized opacity fade for "今天" button over the exact same duration as the date glide
            float desiredTodayAlpha = showTodayBtn ? 1f : 0f;
            if (!state.CalTodayAnimInitialized)
            {
                state.StartCalendarTodayFade(desiredTodayAlpha, 360.0);
                state.CalTodayPendingDurationMs = 0;
            }
            else if (Math.Abs(state.CalTodayTargetAlpha - desiredTodayAlpha) > 0.005f)
            {
                double fadeDur = state.CalTodayPendingDurationMs > 0
                    ? state.CalTodayPendingDurationMs
                    : (state.CalSelAnimating ? state.CalSelDurationMs : ComputeCalendarDateTransitionDurationMs(state, state.CalendarYear, state.CalendarMonth, selDay));
                state.CalTodayPendingDurationMs = 0;
                state.StartCalendarTodayFade(desiredTodayAlpha, fadeDur);
            }
            else
            {
                state.CalTodayPendingDurationMs = 0;
            }
            bool renderTodayBtn = state.CalTodayAlpha > 0.015f;
            bool reserveTodaySlot = showTodayBtn || renderTodayBtn;

            Rectangle nextBtn = new Rectangle(calArea.Right - btnW, calArea.Y, btnW, navH);
            Rectangle prevBtn = new Rectangle(nextBtn.Left - navGap - btnW, calArea.Y, btnW, navH);
            Rectangle todayBtn = reserveTodaySlot
                ? new Rectangle(prevBtn.Left - navGap - todayW, calArea.Y, todayW, navH)
                : Rectangle.Empty;
            int monthRight = (reserveTodaySlot ? todayBtn.Left : prevBtn.Left) - titleGap;
            Rectangle monthRect = new Rectangle(calArea.X, calArea.Y, Math.Max(30, monthRight - calArea.X), navH);

            using (Font fMonth = new Font("Microsoft YaHei UI", Math.Max(10f, (tightW ? 11.5f : (compactW ? 12.2f : 13.5f)) * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fNav = new Font("Microsoft YaHei UI", Math.Max(9.5f, (compactW ? 10.2f : 10.8f) * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (StringFormat sfLeft = CreateTypoFormat(StringAlignment.Near, StringAlignment.Center, true))
            {
                string curTitle = FormatCalendarMonthTitle(state.CalendarYear, state.CalendarMonth, monthRect.Width, dpi);
                if (state.CalMonthSlideAnimating && state.CalMonthHasPrev && monthRect.Width >= 20)
                {
                    double mEase = EvalCalendarSmoothEase(state.CalMonthSlideProgress);
                    float tTravel = Math.Min(monthRect.Width * 0.35f, 22f * dpi);
                    int mDir = state.CalMonthSlideDir >= 0 ? 1 : -1;
                    float tOldOff = (float)(-mDir * tTravel * mEase);
                    float tNewOff = (float)(mDir * tTravel * (1.0 - mEase));
                    float tOldA = (float)Math.Max(0.0, Math.Min(1.0, 1.0 - mEase * 1.55));
                    float tNewA = (float)Math.Max(0.0, Math.Min(1.0, (mEase - 0.08) / 0.70));
                    string prevTitle = FormatCalendarMonthTitle(state.CalMonthPrevYear, state.CalMonthPrevMonth, monthRect.Width, dpi);
                    Color baseInk = BodyInk(theme);
                    GraphicsState tClip = g.Save();
                    try
                    {
                        g.SetClip(monthRect, CombineMode.Intersect);
                        if (tOldA > 0.03f)
                        {
                            Color oldCol = Color.FromArgb(Math.Max(1, (int)Math.Round(baseInk.A * tOldA)), baseInk);
                            DrawGlassText(g, prevTitle, fMonth, oldCol, new RectangleF(monthRect.X + tOldOff, monthRect.Y, monthRect.Width, monthRect.Height), sfLeft, theme, dpi, 1.05f);
                        }
                        if (tNewA > 0.03f)
                        {
                            Color newCol = Color.FromArgb(Math.Max(1, (int)Math.Round(baseInk.A * tNewA)), baseInk);
                            DrawGlassText(g, curTitle, fMonth, newCol, new RectangleF(monthRect.X + tNewOff, monthRect.Y, monthRect.Width, monthRect.Height), sfLeft, theme, dpi, 1.05f);
                        }
                    }
                    finally { g.Restore(tClip); }
                }
                else
                {
                    DrawGlassText(g, curTitle, fMonth, BodyInk(theme), monthRect, sfLeft, theme, dpi, 1.05f);
                }

                if (renderTodayBtn)
                    DrawPillButton(g, todayBtn, compactW ? "今" : "今天", fNav, theme, true, showTodayBtn && IsHovered(state, "cal_today"), dpi, false, state.CalTodayAlpha);
                DrawCalendarNavArrowButton(g, prevBtn, false, theme, IsHovered(state, "cal_prev"), dpi);
                DrawCalendarNavArrowButton(g, nextBtn, true, theme, IsHovered(state, "cal_next"), dpi);
            }
            if (showTodayBtn) AddHit(state, todayBtn, "cal_today");
            AddHit(state, prevBtn, "cal_prev");
            AddHit(state, nextBtn, "cal_next");

            // In stacked mode:
            // - Today ALWAYS surfaces unfinished overdue todos and active undated todos inline so nothing is forgotten.
            // - Empty non-Today dates keep the sleek single-line strip with a generous "+ 待办" button.
            int upcomingDeadlineCount = 0;
            for (int i = 0; i < selTodos.Count; i++)
                if (selTodos[i].Item.IsUpcomingDeadlineOnDate(selDay)) upcomingDeadlineCount++;

            bool showOverdueInStacked = !splitLayout && !state.CalendarShowUndated &&
                selDay == today && overdueTodos.Count > 0;
            bool autoShowUndatedInStacked = !splitLayout && !state.CalendarShowUndated &&
                selDay == today && activeUndatedCount > 0;
            int stackedVisibleCount = state.CalendarShowUndated
                ? undatedTodos.Count
                : (selEventCount + (upcomingDeadlineCount > 0 ? 1 : 0) +
                   (showOverdueInStacked ? (overdueTodos.Count + 1) : 0) +
                   (autoShowUndatedInStacked ? (undatedTodos.Count + 1) : 0));

            // Content-adaptive agenda height with smooth 60fps animated transition when clicking between dates:
            // - 0 items: compact single-line action strip (~35 DIP) fitting a comfortable "+ 待办" button
            // - 1 item : snug 1-row agenda panel (~60 DIP)
            // - 2+ items: comfortable multi-row scrollable agenda (~86-90 DIP)
            int agendaGap = Math.Max(4, (int)Math.Round(5 * dpi));
            int targetAgendaH = 0;
            if (!splitLayout && area.Height >= (int)Math.Round(152 * dpi))
            {
                if (stackedVisibleCount == 0)
                {
                    targetAgendaH = Math.Max(31, (int)Math.Round(35 * dpi));
                }
                else if (stackedVisibleCount == 1)
                {
                    targetAgendaH = area.Height >= (int)Math.Round(186 * dpi)
                        ? Math.Max(60, (int)Math.Round(64 * dpi))
                        : Math.Max(31, (int)Math.Round(35 * dpi));
                }
                else
                {
                    if (area.Height >= (int)Math.Round(220 * dpi))
                        targetAgendaH = Math.Min((int)Math.Round(area.Height * 0.40), Math.Max((int)Math.Round(90 * dpi), (int)Math.Round(98 * dpi)));
                    else if (area.Height >= (int)Math.Round(182 * dpi))
                        targetAgendaH = Math.Max((int)Math.Round(60 * dpi), (int)Math.Round(area.Height * 0.34));
                    else
                        targetAgendaH = Math.Max(31, (int)Math.Round(35 * dpi));
                }
            }

            int agendaH = targetAgendaH;
            if (!splitLayout)
            {
                if (!state.CalendarAgendaAnimInitialized)
                {
                    state.CalendarAgendaAnimInitialized = true;
                    state.CalendarAgendaCurH = targetAgendaH;
                    state.CalendarAgendaTargetH = targetAgendaH;
                    state.CalendarAgendaAnimating = false;
                }
                else if (state.CalendarAgendaAnimateNext)
                {
                    state.CalendarAgendaAnimateNext = false;
                    if (Math.Abs(targetAgendaH - state.CalendarAgendaCurH) >= 1.5f)
                        state.StartCalendarAgendaAnimation(targetAgendaH, state.CalendarAgendaDurationMs > 0 ? state.CalendarAgendaDurationMs : 360.0);
                    else
                    {
                        state.CalendarAgendaCurH = targetAgendaH;
                        state.CalendarAgendaTargetH = targetAgendaH;
                        state.CalendarAgendaAnimating = false;
                    }
                }
                else if (!state.CalendarAgendaAnimating)
                {
                    state.CalendarAgendaCurH = targetAgendaH;
                    state.CalendarAgendaTargetH = targetAgendaH;
                }
                agendaH = Math.Max(0, (int)Math.Round(state.CalendarAgendaCurH));
            }
            else
            {
                state.CalendarAgendaAnimating = false;
                state.CalendarAgendaAnimateNext = false;
            }

            int weekH = calArea.Height < (int)Math.Round(190 * dpi) ? Math.Max(13, (int)Math.Round(15 * dpi)) : Math.Max(15, (int)Math.Round(17 * dpi));
            int gridTop = calArea.Y + navH + Math.Max(2, (int)Math.Round(3 * dpi));
            int gridBottom = splitLayout ? calArea.Bottom : (calArea.Bottom - (agendaH > 0 ? (agendaH + agendaGap) : 0));
            int gridH = Math.Max(48, gridBottom - gridTop - weekH);

            float colW = calArea.Width / 7f;
            float rowH = gridH / 6f;

            using (Font fWeek = new Font("Microsoft YaHei UI", Math.Max(8.8f, Math.Min(10.6f * dpi, colW * 0.48f)), FontStyle.Bold, GraphicsUnit.Pixel))
            using (StringFormat sfC = CreateTypoFormat(StringAlignment.Center, StringAlignment.Center))
            {
                Color weekendCol = ReadableAccent(theme.AccentColor, theme);
                bool glassWeekendPill = UsesGlassTextHalo(theme);
                for (int c = 0; c < 7; c++)
                {
                    RectangleF cellHdrR = new RectangleF(calArea.X + c * colW, gridTop, colW, weekH);
                    if (c == 0 || c == 6)
                    {
                        if (glassWeekendPill)
                        {
                            // Frosted accent micro-capsule guarantees high contrast for "日"/"六" even when the accent hue
                            // matches the underlying wallpaper band (e.g., Windows auto-accent over blue-teal ocean).
                            int pillH = Math.Max(14, weekH - 1);
                            int pillW = Math.Max(pillH + (int)Math.Round(4 * dpi), Math.Min((int)Math.Floor(colW) - 3, (int)Math.Round(24 * dpi)));
                            Rectangle pillR = new Rectangle(
                                (int)Math.Round(cellHdrR.X + (cellHdrR.Width - pillW) * 0.5f),
                                gridTop + (weekH - pillH) / 2,
                                pillW,
                                pillH);
                            Color pillFill = IsLightBody(theme)
                                ? Color.FromArgb(186,
                                    Math.Min(255, (int)Math.Round(255.0 * 0.86 + theme.AccentColor.R * 0.14)),
                                    Math.Min(255, (int)Math.Round(255.0 * 0.86 + theme.AccentColor.G * 0.14)),
                                    Math.Min(255, (int)Math.Round(255.0 * 0.86 + theme.AccentColor.B * 0.14)))
                                : Color.FromArgb(68, theme.AccentColor);
                            Color pillBorder = Color.FromArgb(IsLightBody(theme) ? 68 : 92, weekendCol);
                            using (GraphicsPath wp = FenceChromeForm.CreateRoundRectPath(pillR, pillR.Height / 2))
                            using (Brush wbg = new SolidBrush(pillFill))
                            using (Pen wbd = new Pen(pillBorder, 1f))
                            {
                                g.FillPath(wbg, wp);
                                g.DrawPath(wbd, wp);
                            }
                            using (Brush wb = new SolidBrush(weekendCol))
                                g.DrawString(WeekHeaders[c], fWeek, wb, new RectangleF(pillR.X, pillR.Y, pillR.Width, pillR.Height), sfC);
                        }
                        else
                        {
                            using (Brush wb = new SolidBrush(Color.FromArgb(245, weekendCol)))
                                g.DrawString(WeekHeaders[c], fWeek, wb, cellHdrR, sfC);
                        }
                    }
                    else
                    {
                        DrawGlassText(g, WeekHeaders[c], fWeek, MutedInk(theme, 224), cellHdrR, sfC, theme, dpi, 1.0f);
                    }
                }
            }

            Rectangle gridRect = new Rectangle(calArea.X, gridTop + weekH, Math.Max(28, calArea.Width), Math.Max(48, gridH));
            if (state.CalMonthSlideAnimating && state.CalMonthHasPrev && gridRect.Width >= 28 && gridRect.Height >= 28)
            {
                // Synchronized directional horizontal slide transition between outgoing & incoming month grids:
                // - Later month  (+1): outgoing month slides left & fades out; incoming enters from right & fades in.
                // - Earlier month (-1): outgoing month slides right & fades out; incoming enters from left & fades in.
                double mEase = EvalCalendarSmoothEase(state.CalMonthSlideProgress);
                float mTravel = gridRect.Width * 0.86f;
                int mDir = state.CalMonthSlideDir >= 0 ? 1 : -1;
                float mOldOffX = (float)(-mDir * mTravel * mEase);
                float mNewOffX = (float)(mDir * mTravel * (1.0 - mEase));
                float mOldAlpha = (float)Math.Max(0.0, Math.Min(1.0, 1.0 - mEase * 1.45));
                float mNewAlpha = (float)Math.Max(0.0, Math.Min(1.0, (mEase - 0.06) / 0.70));

                GraphicsState gridClip = g.Save();
                try
                {
                    g.SetClip(gridRect, CombineMode.Intersect);
                    if (mOldAlpha > 0.02f)
                    {
                        using (var oldBmp = new Bitmap(gridRect.Width, gridRect.Height, PixelFormat.Format32bppPArgb))
                        using (var oldG = Graphics.FromImage(oldBmp))
                        using (var ia = new ImageAttributes())
                        {
                            oldG.Clear(Color.Transparent);
                            oldG.SmoothingMode = SmoothingMode.AntiAlias;
                            oldG.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                            oldG.TranslateTransform(-gridRect.X, -gridRect.Y);
                            DrawCalendarMonthGrid(oldG, data, gridRect, state.CalMonthPrevYear, state.CalMonthPrevMonth, today, theme, dpi, state, false, true, allFences, widgetStore);
                            var cm = new ColorMatrix { Matrix33 = mOldAlpha };
                            ia.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                            g.DrawImage(oldBmp,
                                new Rectangle((int)Math.Round(gridRect.X + mOldOffX), gridRect.Y, gridRect.Width, gridRect.Height),
                                0, 0, gridRect.Width, gridRect.Height, GraphicsUnit.Pixel, ia);
                        }
                    }
                    using (var newBmp = new Bitmap(gridRect.Width, gridRect.Height, PixelFormat.Format32bppPArgb))
                    using (var newG = Graphics.FromImage(newBmp))
                    using (var ia = new ImageAttributes())
                    {
                        newG.Clear(Color.Transparent);
                        newG.SmoothingMode = SmoothingMode.AntiAlias;
                        newG.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                        newG.TranslateTransform(-gridRect.X, -gridRect.Y);
                        DrawCalendarMonthGrid(newG, data, gridRect, state.CalendarYear, state.CalendarMonth, today, theme, dpi, state, true, false, allFences, widgetStore);
                        if (mNewAlpha > 0.015f)
                        {
                            var cm = new ColorMatrix { Matrix33 = mNewAlpha };
                            ia.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                            g.DrawImage(newBmp,
                                new Rectangle((int)Math.Round(gridRect.X + mNewOffX), gridRect.Y, gridRect.Width, gridRect.Height),
                                0, 0, gridRect.Width, gridRect.Height, GraphicsUnit.Pixel, ia);
                        }
                    }
                }
                finally { g.Restore(gridClip); }
            }
            else
            {
                DrawCalendarMonthGrid(g, data, gridRect, state.CalendarYear, state.CalendarMonth, today, theme, dpi, state, true, false, allFences, widgetStore);
            }

            // Render Integrated Agenda Panel (Scheduled Todos + Undated Todos + Calendar Notes!)
            Rectangle agendaR = splitLayout
                ? new Rectangle(calArea.Right + splitGap, area.Y, Math.Max(80, area.Right - calArea.Right - splitGap), area.Height)
                : (agendaH > 0 ? new Rectangle(area.X, area.Bottom - agendaH, area.Width, agendaH) : Rectangle.Empty);

            if (!agendaR.IsEmpty)
                DrawCalendarAgendaPanel(g, data, agendaR, theme, dpi, state, selDay, selKey, selHasNote, selNoteText, selTodos, overdueTodos, undatedTodos, splitLayout, autoShowUndatedInStacked, allFences, widgetStore);
        }

        private static string FormatCalendarMonthTitle(int year, int month, int availW, float dpi)
        {
            if (availW < (int)Math.Round(74 * dpi))
                return string.Format("{0}/{1:D2}", year % 100, month);
            if (availW < (int)Math.Round(106 * dpi))
                return string.Format("{0}.{1:D2}", year, month);
            return string.Format("{0}年 {1}月", year, month);
        }

        private static void DrawCalendarMonthGrid(
            Graphics g,
            WidgetCardData data,
            Rectangle gridRect,
            int displayYear,
            int displayMonth,
            DateTime today,
            FenceTheme theme,
            float dpi,
            WidgetRuntimeState state,
            bool registerHits,
            bool isOutgoingPrev,
            IList<FenceConfig> allFences,
            WidgetStoreData widgetStore)
        {
            float colW = gridRect.Width / 7f;
            float rowH = gridRect.Height / 6f;

            // Sunday-to-Saturday week grid (Sunday = column 0, Saturday = column 6)
            DateTime firstOfMonth = new DateTime(displayYear, displayMonth, 1);
            int startDow = (int)firstOfMonth.DayOfWeek;
            DateTime gridStart = firstOfMonth.AddDays(-startDow);
            var monthTodoMap = BuildMonthTodoIndex(allFences, gridStart, 42, widgetStore);

            int monthKey = displayYear * 100 + displayMonth;
            DateTime selRefDate = (isOutgoingPrev && state.CalAgendaHasPrevDate) ? state.CalAgendaPrevDate.Date : state.SelectedDate.Date;
            int selOffsetDays = (int)(selRefDate - gridStart.Date).TotalDays;
            bool hasVisibleSel = selOffsetDays >= 0 && selOffsetDays < 42;
            if (!isOutgoingPrev && hasVisibleSel)
            {
                int selCol = selOffsetDays % 7;
                int selRow = selOffsetDays / 7;
                if (!state.CalSelAnimInitialized || state.CalSelMonthKey != monthKey)
                {
                    state.StartCalendarSelectionAnimation(monthKey, selCol, selRow, false);
                }
                else if (Math.Abs(state.CalSelTargetCol - selCol) > 0.01f || Math.Abs(state.CalSelTargetRow - selRow) > 0.01f)
                {
                    state.StartCalendarSelectionAnimation(monthKey, selCol, selRow, true);
                }
            }

            // True Desktop Month Planner Mode on spacious large-screen cards:
            // When each cell has >= 54x48 DIP of room, turn empty day squares into crisp rounded planner tiles
            // with top-left day badge, top-right holiday label, and 1-3 inline color-coded event title chips!
            bool plannerCells = colW >= 54f * dpi && rowH >= 48f * dpi;
            if (!isOutgoingPrev)
                state.LastLayoutMode = plannerCells ? "cal_planner" : "cal_compact";

            if (!plannerCells && hasVisibleSel && !state.CalendarShowUndated &&
                (selRefDate != today || (!isOutgoingPrev && state.CalSelAnimating)))
            {
                float drawSelCol = isOutgoingPrev ? (selOffsetDays % 7) : state.CalSelCurCol;
                float drawSelRow = isOutgoingPrev ? (selOffsetDays / 7) : state.CalSelCurRow;
                // When gliding back into Today's solid accent cell, softly melt the outline out over the final 35% of landing
                float landFade = (!isOutgoingPrev && selRefDate == today && state.CalSelAnimating)
                    ? (float)Math.Max(0.0, Math.Min(1.0, (1.0 - state.CalSelAnimProgress) / 0.35))
                    : 1f;
                if (landFade > 0.02f)
                {
                    Rectangle animSelR = new Rectangle(
                        gridRect.X + (int)Math.Round(drawSelCol * colW) + 1,
                        gridRect.Y + (int)Math.Round(drawSelRow * rowH) + 1,
                        Math.Max(8, (int)Math.Floor(colW) - 2),
                        Math.Max(8, (int)Math.Floor(rowH) - 2));
                    int selRad = Math.Max(4, Math.Min(animSelR.Width, animSelR.Height) / 3);
                    Color baseFill = AccentSoftTint(theme, 34, 52);
                    Color fillCol = Color.FromArgb(Math.Max(1, (int)Math.Round(baseFill.A * landFade)), baseFill);
                    Color borderCol = Color.FromArgb(Math.Max(1, (int)Math.Round(215 * landFade)), ReadableAccent(theme.AccentColor, theme));
                    using (GraphicsPath sp = FenceChromeForm.CreateRoundRectPath(animSelR, selRad))
                    using (Brush hb = new SolidBrush(fillCol))
                    using (Pen borderPen = new Pen(borderCol, Math.Max(1.3f, 1.4f * dpi)))
                    {
                        g.FillPath(hb, sp);
                        g.DrawPath(borderPen, sp);
                    }
                }
            }

            DateTime cursor = gridStart;

            if (plannerCells)
            {
                float pDayPx = Math.Max(11.2f, Math.Min(13.4f * dpi, rowH * 0.23f));
                float pChipPx = Math.Max(9.3f, Math.Min(10.4f * dpi, rowH * 0.165f));
                float pHolPx = Math.Max(8.6f, Math.Min(9.6f * dpi, rowH * 0.155f));
                int hdrRowH = Math.Max(17, (int)Math.Round(Math.Max(pDayPx + 5f, 18.5f * dpi)));
                int chipH = Math.Max(14, (int)Math.Round(pChipPx + 4.5f));
                int chipGap = Math.Max(2, (int)Math.Round(2f * dpi));
                int cellPadX = Math.Max(3, (int)Math.Round(3.5f * dpi));
                int cellPadY = Math.Max(2, (int)Math.Round(3f * dpi));
                int chipTopGap = Math.Max(1, (int)Math.Round(1.5f * dpi));
                int chipAvailH = Math.Max(chipH, (int)Math.Floor(rowH - 4f) - cellPadY * 2 - hdrRowH - chipTopGap);
                int maxChips = Math.Max(1, Math.Min(3, (chipAvailH + chipGap) / Math.Max(12, chipH + chipGap)));
                Color cellBgNormal = IsLightBody(theme) ? Color.FromArgb(42, 255, 255, 255) : Color.FromArgb(22, 255, 255, 255);
                Color cellBgWeekend = IsLightBody(theme) ? Color.FromArgb(26, theme.AccentColor) : Color.FromArgb(28, theme.AccentColor);
                Color cellBgOutMonth = IsLightBody(theme) ? Color.FromArgb(18, 0, 0, 0) : Color.FromArgb(14, 0, 0, 0);
                Color cellBorderCol = Color.FromArgb(IsLightBody(theme) ? 28 : 34, BodyInk(theme));

                using (Font fDayReg = new Font("Segoe UI", pDayPx, FontStyle.Regular, GraphicsUnit.Pixel))
                using (Font fDayBold = new Font("Segoe UI", pDayPx, FontStyle.Bold, GraphicsUnit.Pixel))
                using (Font fChip = new Font("Microsoft YaHei UI", pChipPx, FontStyle.Regular, GraphicsUnit.Pixel))
                using (Font fChipDone = new Font("Microsoft YaHei UI", pChipPx, FontStyle.Strikeout, GraphicsUnit.Pixel))
                using (Font fHol = new Font("Microsoft YaHei UI", pHolPx, FontStyle.Regular, GraphicsUnit.Pixel))
                using (StringFormat sfL = CreateTypoFormat(StringAlignment.Near, StringAlignment.Center, true))
                using (StringFormat sfR = CreateTypoFormat(StringAlignment.Far, StringAlignment.Center, true))
                using (StringFormat sfC = CreateTypoFormat(StringAlignment.Center, StringAlignment.Center))
                {
                    for (int row = 0; row < 6; row++)
                    {
                        for (int col = 0; col < 7; col++)
                        {
                            DateTime d = cursor;
                            cursor = cursor.AddDays(1);
                            string dateKey = d.ToString("yyyy-MM-dd");
                            bool inMonth = d.Month == displayMonth && d.Year == displayYear;
                            bool isToday = d == today;
                            bool isSelected = !state.CalendarShowUndated && d == selRefDate;
                            string cellNoteText;
                            bool hasNote = data.CalendarNotes.TryGetValue(dateKey, out cellNoteText) && !string.IsNullOrWhiteSpace(cellNoteText);
                            List<LinkedTodoRef> dayTodos;
                            bool hasTodos = monthTodoMap.TryGetValue(dateKey, out dayTodos) && dayTodos.Count > 0;
                            bool hov = !isOutgoingPrev && IsHovered(state, "cal_day", dateKey);

                            Rectangle cellR = new Rectangle(
                                gridRect.X + (int)Math.Floor(col * colW) + 2,
                                gridRect.Y + (int)Math.Floor(row * rowH) + 2,
                                Math.Max(12, (int)Math.Floor(colW) - 4),
                                Math.Max(12, (int)Math.Floor(rowH) - 4));
                            if (registerHits) AddHit(state, cellR, "cal_day", dateKey);

                            int rad = Math.Max(5, (int)Math.Round(7f * dpi));
                            Color fill = hov
                                ? SoftPillFill(theme, true)
                                : (isToday
                                    ? AccentSoftTint(theme, 26, 46)
                                    : (!inMonth ? cellBgOutMonth : ((col == 0 || col == 6) ? cellBgWeekend : cellBgNormal)));
                            using (GraphicsPath cp = FenceChromeForm.CreateRoundRectPath(cellR, rad))
                            using (Brush cb = new SolidBrush(fill))
                            using (Pen cbd = new Pen(isToday ? Color.FromArgb(145, ReadableAccent(theme.AccentColor, theme)) : cellBorderCol, 1f))
                            {
                                g.FillPath(cb, cp);
                                g.DrawPath(cbd, cp);
                            }

                            // Top row: Today accent pill or crisp top-left day number + top-right holiday / overflow badge
                            Rectangle topRowR = new Rectangle(cellR.X + cellPadX, cellR.Y + cellPadY, Math.Max(10, cellR.Width - cellPadX * 2), hdrRowH);
                            string dayStr = d.Day.ToString();
                            if (isToday)
                            {
                                int pillSz = Math.Max(17, Math.Min(hdrRowH, (int)Math.Round(20f * dpi)));
                                int pillW = d.Day >= 10 ? Math.Max(pillSz + 4, (int)Math.Round(23f * dpi)) : pillSz;
                                Rectangle todayPill = new Rectangle(topRowR.X, topRowR.Y + (hdrRowH - pillSz) / 2, pillW, pillSz);
                                using (GraphicsPath tp = FenceChromeForm.CreateRoundRectPath(todayPill, pillSz / 2))
                                using (Brush tb = new SolidBrush(Color.FromArgb(238, theme.AccentColor)))
                                    g.FillPath(tb, tp);
                                using (Brush tf = new SolidBrush(AccentOnText(theme.AccentColor)))
                                    g.DrawString(dayStr, fDayBold, tf, todayPill, sfC);
                            }
                            else
                            {
                                Color dayCol = !inMonth
                                    ? MutedInk(theme, 118)
                                    : (isSelected ? ReadableAccent(theme.AccentColor, theme) : BodyInk(theme));
                                DrawGlassText(g, dayStr, isSelected ? fDayBold : fDayReg, dayCol, topRowR, sfL, theme, dpi, 0.85f);
                            }

                            // Collect prioritized inline chips (todos first, active before done, highest priority first, then day note)
                            var chips = new List<Tuple<string, Color, bool>>(4);
                            if (hasTodos)
                            {
                                foreach (var tr in dayTodos.OrderBy(x => x.Item.Done ? 1 : 0).ThenByDescending(x => x.Item.Priority))
                                {
                                    Color c;
                                    if (tr.Item.Done) c = MutedInk(theme, 130);
                                    else if (tr.Item.IsOverdue(DateTime.Now) || tr.Item.Priority == 2) c = UrgentCoral;
                                    else if (tr.Item.Priority == 1 || tr.Item.IsDeadlineSchedule) c = HighAmber;
                                    else c = theme.AccentColor;
                                    chips.Add(Tuple.Create(tr.Item.Text ?? "", c, tr.Item.Done));
                                }
                            }
                            if (hasNote)
                                chips.Add(Tuple.Create(cellNoteText.Trim(), CalmEmerald, false));

                            int overflow = chips.Count > maxChips ? (chips.Count - maxChips) : 0;
                            string hol = inMonth ? GetSolarHoliday(d.Month, d.Day) : null;
                            int rightAvailX = topRowR.X + Math.Max(22, (int)Math.Round(25f * dpi));
                            if (topRowR.Right - rightAvailX >= 18)
                            {
                                Rectangle topRightR = new Rectangle(rightAvailX, topRowR.Y, topRowR.Right - rightAvailX, hdrRowH);
                                if (overflow > 0)
                                    DrawGlassText(g, "+" + overflow, fHol, ReadableAccent(theme.AccentColor, theme), topRightR, sfR, theme, dpi, 0.70f);
                                else if (!string.IsNullOrEmpty(hol))
                                    DrawGlassText(g, hol, fHol, ReadableAccent(theme.AccentColor, theme), topRightR, sfR, theme, dpi, 0.70f);
                            }

                            // Render inline color-coded event chips inside the calendar cell!
                            int chipY = topRowR.Bottom + chipTopGap;
                            int drawCnt = Math.Min(maxChips, chips.Count);
                            for (int ci = 0; ci < drawCnt; ci++)
                            {
                                if (chipY + chipH > cellR.Bottom - cellPadY + 2) break;
                                var ch = chips[ci];
                                Rectangle chipR = new Rectangle(cellR.X + cellPadX, chipY, Math.Max(10, cellR.Width - cellPadX * 2), chipH);
                                chipY += chipH + chipGap;

                                Color barCol = ch.Item3 ? MutedInk(theme, 125) : ReadableAccent(ch.Item2, theme);
                                Color chipFill = ch.Item3
                                    ? Color.FromArgb(IsLightBody(theme) ? 20 : 28, BodyInk(theme))
                                    : Color.FromArgb(IsLightBody(theme) ? 38 : 56, ch.Item2);
                                using (GraphicsPath chp = FenceChromeForm.CreateRoundRectPath(chipR, Math.Max(3, (int)Math.Round(3.5f * dpi))))
                                using (Brush cfb = new SolidBrush(chipFill))
                                    g.FillPath(cfb, chp);

                                int barW = Math.Max(2, (int)Math.Round(2.5f * dpi));
                                Rectangle barR = new Rectangle(chipR.X + 1, chipR.Y + 2, barW, Math.Max(4, chipR.Height - 4));
                                using (GraphicsPath brp = FenceChromeForm.CreateRoundRectPath(barR, Math.Max(1, barW / 2)))
                                using (Brush brb = new SolidBrush(barCol))
                                    g.FillPath(brb, brp);

                                int txtPad = Math.Max(2, (int)Math.Round(2.5f * dpi));
                                Rectangle chTxtR = new Rectangle(barR.Right + txtPad, chipR.Y,
                                    Math.Max(8, chipR.Right - barR.Right - txtPad - 1), chipR.Height);
                                Color txtCol = ch.Item3 ? MutedInk(theme, 132) : BodyInk(theme);
                                DrawGlassText(g, ch.Item1, ch.Item3 ? fChipDone : fChip, txtCol, chTxtR, sfL, theme, dpi, 0.65f);
                            }
                        }
                    }
                }

                // Draw gliding selection ring cleanly OVER planner cards so card fills never mute the active day border
                if (hasVisibleSel && !state.CalendarShowUndated)
                {
                    float drawSelCol = isOutgoingPrev ? (selOffsetDays % 7) : state.CalSelCurCol;
                    float drawSelRow = isOutgoingPrev ? (selOffsetDays / 7) : state.CalSelCurRow;
                    Rectangle animSelR = new Rectangle(
                        gridRect.X + (int)Math.Round(drawSelCol * colW) + 2,
                        gridRect.Y + (int)Math.Round(drawSelRow * rowH) + 2,
                        Math.Max(12, (int)Math.Floor(colW) - 4),
                        Math.Max(12, (int)Math.Floor(rowH) - 4));
                    int selRad = Math.Max(5, (int)Math.Round(7f * dpi));
                    Color fillCol = AccentSoftTint(theme, 16, 26);
                    Color borderCol = Color.FromArgb(230, ReadableAccent(theme.AccentColor, theme));
                    using (GraphicsPath sp = FenceChromeForm.CreateRoundRectPath(animSelR, selRad))
                    using (Brush hb = new SolidBrush(fillCol))
                    using (Pen borderPen = new Pen(borderCol, Math.Max(1.6f, 1.8f * dpi)))
                    {
                        g.FillPath(hb, sp);
                        g.DrawPath(borderPen, sp);
                    }
                }
                return;
            }

            bool showHoliday = rowH >= 32f * dpi && colW >= 32f * dpi;
            // Ensure day font leaves dedicated vertical headroom above the event-dot track even on compact 6-row grids!
            float dayFontPx = Math.Max(8.8f, Math.Min(12.8f * dpi, Math.Min(rowH * 0.45f, colW * 0.49f)));

            using (FontFamily dayFamily = new FontFamily("Segoe UI"))
            using (Font fSub = new Font("Microsoft YaHei UI", Math.Max(7.8f, 8.5f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (StringFormat sfC = CreateTypoFormat(StringAlignment.Center, StringAlignment.Center))
            using (StringFormat sfPath = CreateTypoFormat(StringAlignment.Near, StringAlignment.Near))
            {
                // Shared vertical midlines for Regular & Bold prevent ANY baseline jump when selecting a date!
                float refMidRegY = MeasureDigitPathMidY(dayFamily, FontStyle.Regular, dayFontPx, sfPath);
                float refMidBoldY = MeasureDigitPathMidY(dayFamily, FontStyle.Bold, dayFontPx, sfPath);

                for (int row = 0; row < 6; row++)
                {
                    for (int col = 0; col < 7; col++)
                    {
                        DateTime d = cursor;
                        cursor = cursor.AddDays(1);
                        string dateKey = d.ToString("yyyy-MM-dd");
                        bool inMonth = d.Month == displayMonth && d.Year == displayYear;
                        bool isToday = d == today;
                        bool isSelected = !state.CalendarShowUndated && d == selRefDate;
                        bool hasNote = data.CalendarNotes.ContainsKey(dateKey);
                        List<LinkedTodoRef> dayTodos;
                        bool hasTodos = monthTodoMap.TryGetValue(dateKey, out dayTodos) && dayTodos.Count > 0;
                        bool hasEvents = hasNote || hasTodos;
                        bool hov = !isOutgoingPrev && IsHovered(state, "cal_day", dateKey);

                        Rectangle cellR = new Rectangle(
                            gridRect.X + (int)Math.Floor(col * colW) + 1,
                            gridRect.Y + (int)Math.Floor(row * rowH) + 1,
                            Math.Max(8, (int)Math.Floor(colW) - 2),
                            Math.Max(8, (int)Math.Floor(rowH) - 2));
                        if (registerHits) AddHit(state, cellR, "cal_day", dateKey);

                        int rad = Math.Max(4, Math.Min(cellR.Width, cellR.Height) / 3);
                        if (isToday)
                        {
                            using (GraphicsPath p = FenceChromeForm.CreateRoundRectPath(cellR, rad))
                            using (Brush ab = new SolidBrush(Color.FromArgb(232, theme.AccentColor)))
                                g.FillPath(ab, p);
                        }
                        else if (hov && !isSelected)
                        {
                            using (GraphicsPath p = FenceChromeForm.CreateRoundRectPath(cellR, rad))
                            using (Brush hb = new SolidBrush(SoftPillFill(theme, true)))
                                g.FillPath(hb, p);
                        }

                        Color fg = isToday
                            ? AccentOnText(theme.AccentColor)
                            : (!inMonth
                                ? MutedInk(theme, 128)
                                : ((col == 0 || col == 6) ? Color.FromArgb(236, BodyInk(theme).R, BodyInk(theme).G, BodyInk(theme).B) : BodyInk(theme)));

                        string hol = inMonth ? GetSolarHoliday(d.Month, d.Day) : null;
                        int dotSz = cellR.Height < (int)(24 * dpi) ? Math.Max(2, (int)Math.Round(2.4f * dpi)) : Math.Max(3, (int)Math.Round(3.0f * dpi));
                        int dotBottomPad = Math.Max(1, (int)Math.Round(1.2f * dpi));
                        int dotY = cellR.Bottom - dotSz - dotBottomPad;
                        // Optically centered day numbers with a uniform row baseline and clean breathing room above bottom event dots
                        float idealCenterY = cellR.Y + cellR.Height * 0.5f - Math.Max(0.4f, 0.8f * dpi);
                        float maxSafeCenterY = dotY - Math.Max(1.8f, 2.0f * dpi) - dayFontPx * 0.36f;
                        float dayCenterY = Math.Min(idealCenterY, maxSafeCenterY);
                        float uniformHalfH = Math.Max(4.5f, dayCenterY - cellR.Y);
                        RectangleF dayRect;
                        if (showHoliday && hol != null && !hasEvents)
                            dayRect = new RectangleF(cellR.X, cellR.Y + cellR.Height * 0.08f, cellR.Width, cellR.Height * 0.54f);
                        else
                            dayRect = new RectangleF(cellR.X, cellR.Y, cellR.Width, uniformHalfH * 2f);

                        bool useBold = isToday || isSelected;
                        DrawLockedBaselineDayNumber(
                            g,
                            d.Day.ToString(),
                            dayFamily,
                            useBold ? FontStyle.Bold : FontStyle.Regular,
                            dayFontPx,
                            useBold ? refMidBoldY : refMidRegY,
                            dayRect,
                            fg,
                            sfPath,
                            theme,
                            dpi,
                            !isToday);

                        if (showHoliday && hol != null && !hasEvents)
                        {
                            Color hc = isToday ? Color.FromArgb(225, fg) : Color.FromArgb(225, ReadableAccent(theme.AccentColor, theme));
                            RectangleF holR = new RectangleF(cellR.X, cellR.Y + cellR.Height * 0.58f, cellR.Width, cellR.Height * 0.34f);
                            if (isToday)
                            {
                                using (Brush hbr = new SolidBrush(hc))
                                    g.DrawString(hol, fSub, hbr, holR, sfC);
                            }
                            else
                            {
                                DrawGlassText(g, hol, fSub, hc, holR, sfC, theme, dpi, 0.9f);
                            }
                        }

                        // Dedicated bottom event dot track (up to 3 color-coded dots: urgent coral / high amber / accent / note)
                        if (hasEvents)
                        {
                            var dotColors = new List<Color>(3);
                            if (hasTodos)
                            {
                                foreach (var tr in dayTodos.OrderBy(x => x.Item.Done ? 1 : 0).ThenByDescending(x => x.Item.Priority))
                                {
                                    if (dotColors.Count >= 3) break;
                                    Color c;
                                    if (isToday) c = Color.FromArgb(tr.Item.Done ? 145 : 235, fg);
                                    else if (tr.Item.Done) c = MutedInk(theme, 120);
                                    else if (tr.Item.IsOverdue(DateTime.Now) || tr.Item.Priority == 2) c = ReadableAccent(UrgentCoral, theme);
                                    else if (tr.Item.Priority == 1 || tr.Item.IsDeadlineSchedule) c = ReadableAccent(HighAmber, theme);
                                    else c = ReadableAccent(theme.AccentColor, theme);
                                    dotColors.Add(c);
                                }
                            }
                            if (hasNote && dotColors.Count < 3)
                                dotColors.Add(isToday ? Color.FromArgb(215, fg) : ReadableAccent(CalmEmerald, theme));

                            int dotGap = Math.Max(2, (int)Math.Round(2f * dpi));
                            int totalDotW = dotColors.Count * dotSz + (dotColors.Count - 1) * dotGap;
                            int startDotX = cellR.X + (cellR.Width - totalDotW) / 2;
                            for (int di = 0; di < dotColors.Count; di++)
                            {
                                using (Brush db = new SolidBrush(dotColors[di]))
                                    g.FillEllipse(db, startDotX + di * (dotSz + dotGap), dotY, dotSz, dotSz);
                            }
                        }
                    }
                }
            }
        }

        private static void DrawCalendarAgendaTodoRow(
            Graphics g,
            LinkedTodoRef lt,
            Rectangle rr,
            Rectangle listR,
            int rowH,
            int chkSz,
            DateTime sel,
            DateTime now,
            bool showUndatedBadge,
            FenceTheme theme,
            float dpi,
            WidgetRuntimeState state,
            Font fRow,
            Font fRowDone,
            Font fTag,
            StringFormat sfL,
            StringFormat sfM,
            bool isOverdueRow = false)
        {
            var it = lt.Item;
            string keyId = (lt.OwnerFence != null ? lt.OwnerFence.Id : "__store__") + "|" + it.Id;
            if (rr.Bottom < listR.Top || rr.Top > listR.Bottom) return;

            bool hov = IsHovered(state, "cal_todo_edit", keyId) || IsHovered(state, "cal_todo_toggle", keyId);
            if (hov)
            {
                using (GraphicsPath rp = FenceChromeForm.CreateRoundRectPath(rr, Math.Max(3, (int)(4 * dpi))))
                using (Brush rb = new SolidBrush(SoftPillFill(theme, false)))
                    g.FillPath(rb, rp);
            }

            Rectangle chkR = new Rectangle(rr.X + 2, rr.Y + (rowH - chkSz) / 2, chkSz, chkSz);
            Rectangle chkHit = Rectangle.Intersect(Rectangle.Inflate(chkR, 3, 3), listR);
            AddHit(state, chkHit, "cal_todo_toggle", keyId);

            string timeTag = isOverdueRow
                ? it.FormatOverdueAgendaBadge(now.Date)
                : (showUndatedBadge ? "未定" : it.FormatForDateAgenda(sel));
            int tagW = !string.IsNullOrEmpty(timeTag)
                ? Math.Min((int)(rr.Width * 0.42f), (int)Math.Ceiling(g.MeasureString(timeTag, fTag, PointF.Empty, sfM).Width) + (int)Math.Round(10 * dpi))
                : 0;
            Rectangle txtR = new Rectangle(chkR.Right + Math.Max(6, (int)(7 * dpi)), rr.Y,
                Math.Max(16, rr.Right - (chkR.Right + Math.Max(6, (int)(7 * dpi))) - tagW - 4), rowH);
            AddHit(state, Rectangle.Intersect(txtR, listR), "cal_todo_edit", keyId);

            if (it.Done)
            {
                using (Brush ab = new SolidBrush(theme.AccentColor))
                    g.FillEllipse(ab, chkR);
                using (Pen cp = new Pen(AccentOnText(theme.AccentColor), Math.Max(1.4f, 1.6f * dpi)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    g.DrawLines(cp, new[]
                    {
                        new Point(chkR.X + (int)(chkR.Width * 0.24f), chkR.Y + (int)(chkR.Height * 0.52f)),
                        new Point(chkR.X + (int)(chkR.Width * 0.44f), chkR.Y + (int)(chkR.Height * 0.72f)),
                        new Point(chkR.X + (int)(chkR.Width * 0.78f), chkR.Y + (int)(chkR.Height * 0.28f))
                    });
                }
            }
            else
            {
                Color ringBase = isOverdueRow || it.IsOverdue(now) || it.Priority == 2 ? UrgentCoral : (it.Priority == 1 ? HighAmber : theme.AccentColor);
                Color ringCol = ReadableAccent(ringBase, theme);
                using (Pen rp = new Pen(ringCol, Math.Max(1.4f, 1.5f * dpi)))
                    g.DrawEllipse(rp, chkR);
            }

            using (Brush tb = new SolidBrush(it.Done ? MutedInk(theme, 128) : BodyInk(theme)))
                g.DrawString(it.Text, it.Done ? fRowDone : fRow, tb, txtR, sfL);

            if (tagW > 0)
            {
                bool overdue = isOverdueRow || (!showUndatedBadge && it.IsOverdue(now));
                bool isDeadlineStyle = !isOverdueRow && !showUndatedBadge && it.IsDeadlineSchedule;
                Color rawCol = showUndatedBadge
                    ? MutedInk(theme, 195)
                    : (overdue ? UrgentCoral : (isDeadlineStyle ? HighAmber : theme.AccentColor));
                Color tFg = it.Done
                    ? MutedInk(theme, 138)
                    : (showUndatedBadge ? MutedInk(theme, 200) : ReadableAccent(rawCol, theme));
                int tagH = Math.Max(17, (int)Math.Round(18.5f * dpi));
                Rectangle tagR = new Rectangle(rr.Right - tagW, rr.Y + Math.Max(1, (rowH - tagH) / 2), tagW, tagH);
                Color pillBg = showUndatedBadge
                    ? SoftPillFill(theme, false)
                    : (it.Done ? Color.FromArgb(IsLightBody(theme) ? 18 : 30, BodyInk(theme)) : FrostedTagFill(rawCol, theme));
                using (GraphicsPath tp = FenceChromeForm.CreateRoundRectPath(tagR, tagR.Height / 2))
                using (Brush tbg = new SolidBrush(pillBg))
                {
                    g.FillPath(tbg, tp);
                    if (!it.Done && !showUndatedBadge)
                    {
                        using (Pen tbd = new Pen(Color.FromArgb(IsLightBody(theme) ? 68 : 82, tFg), 1f))
                            g.DrawPath(tbd, tp);
                    }
                }
                using (Brush tf = new SolidBrush(tFg))
                using (StringFormat sfC = CreateTypoFormat(StringAlignment.Center, StringAlignment.Center))
                    g.DrawString(timeTag, fTag, tf, tagR, sfC);
            }
        }

        private static void DrawCalendarAgendaPanel(
            Graphics g,
            WidgetCardData data,
            Rectangle panelR,
            FenceTheme theme,
            float dpi,
            WidgetRuntimeState state,
            DateTime sel,
            string selKey,
            bool hasNote,
            string noteText,
            List<LinkedTodoRef> dayTodos,
            List<LinkedTodoRef> overdueTodos,
            List<LinkedTodoRef> undatedTodos,
            bool splitLayout,
            bool autoShowUndatedInStacked,
            IList<FenceConfig> allFences,
            WidgetStoreData widgetStore)
        {
            state.CalendarAgendaRect = panelR;
            DrawSurfaceTile(g, panelR, theme, dpi, false, 8);

            if (!state.CalAgendaSlideAnimating || !state.CalAgendaHasPrevDate || panelR.Width < 16 || panelR.Height < 16)
            {
                DrawCalendarAgendaInnerContent(g, data, panelR, theme, dpi, state, sel, selKey, hasNote, noteText,
                    dayTodos, overdueTodos, undatedTodos, splitLayout, autoShowUndatedInStacked);
                return;
            }

            // Synchronized directional horizontal slide transition inside the rounded agenda container
            // (entire agenda interior — date title, "+ 待办" button, divider, and todo rows — glides cleanly together!):
            // - Later date  (+1): outgoing date slides left & fades out; incoming date enters from right & fades in.
            // - Earlier date (-1): outgoing date slides right & fades out; incoming date enters from left & fades in.
            double ease = EvalCalendarSmoothEase(state.CalAgendaSlideProgress);
            float travel = Math.Min(panelR.Width * 0.85f, Math.Max(panelR.Width * 0.55f, 110f * dpi));
            int dir = state.CalAgendaSlideDir >= 0 ? 1 : -1;
            float oldOffX = (float)(-dir * travel * ease);
            float newOffX = (float)(dir * travel * (1.0 - ease));
            float oldAlpha = (float)Math.Max(0.0, Math.Min(1.0, 1.0 - ease * 1.45));
            float newAlpha = (float)Math.Max(0.0, Math.Min(1.0, (ease - 0.08) / 0.72));

            Rectangle clipRect = new Rectangle(panelR.X + 1, panelR.Y + 1, Math.Max(2, panelR.Width - 3), Math.Max(2, panelR.Height - 3));
            int clipRad = Math.Max(3, (int)Math.Round(7 * dpi));
            GraphicsState outerSaved = g.Save();
            try
            {
                using (GraphicsPath clipPath = FenceChromeForm.CreateRoundRectPath(clipRect, clipRad))
                {
                    g.SetClip(clipPath, CombineMode.Intersect);

                    // 1. Outgoing date pane (pure visual, dummy state so it never pollutes real HitRegions or scroll!)
                    if (oldAlpha > 0.02f)
                    {
                        DateTime prevDay = state.CalAgendaPrevDate.Date;
                        string prevKey = prevDay.ToString("yyyy-MM-dd");
                        string prevNoteText;
                        bool prevHasNote = data.CalendarNotes.TryGetValue(prevKey, out prevNoteText) && !string.IsNullOrWhiteSpace(prevNoteText);
                        var prevTodos = CollectLinkedTodosForDate(allFences, prevDay, widgetStore);
                        int activeUndated = 0;
                        if (undatedTodos != null)
                        {
                            for (int i = 0; i < undatedTodos.Count; i++)
                                if (!undatedTodos[i].Item.Done) activeUndated++;
                        }
                        bool prevAutoUndated = !splitLayout && prevDay == DateTime.Today && activeUndated > 0;
                        var dummyState = new WidgetRuntimeState { CalendarShowUndated = false };

                        using (var oldBmp = new Bitmap(panelR.Width, panelR.Height, PixelFormat.Format32bppPArgb))
                        using (var oldG = Graphics.FromImage(oldBmp))
                        using (var ia = new ImageAttributes())
                        {
                            oldG.Clear(Color.Transparent);
                            oldG.SmoothingMode = SmoothingMode.AntiAlias;
                            oldG.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                            oldG.TranslateTransform(-panelR.X, -panelR.Y);
                            DrawCalendarAgendaInnerContent(oldG, data, panelR, theme, dpi, dummyState, prevDay, prevKey, prevHasNote, prevNoteText,
                                prevTodos, overdueTodos, undatedTodos, splitLayout, prevAutoUndated);

                            var cm = new ColorMatrix { Matrix33 = oldAlpha };
                            ia.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                            g.DrawImage(oldBmp,
                                new Rectangle((int)Math.Round(panelR.X + oldOffX), panelR.Y, panelR.Width, panelR.Height),
                                0, 0, panelR.Width, panelR.Height, GraphicsUnit.Pixel, ia);
                        }
                    }

                    // 2. Incoming date pane (real state so HitRegions & scroll limits stay live mid-slide!)
                    using (var newBmp = new Bitmap(panelR.Width, panelR.Height, PixelFormat.Format32bppPArgb))
                    using (var newG = Graphics.FromImage(newBmp))
                    using (var ia = new ImageAttributes())
                    {
                        newG.Clear(Color.Transparent);
                        newG.SmoothingMode = SmoothingMode.AntiAlias;
                        newG.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                        newG.TranslateTransform(-panelR.X, -panelR.Y);
                        DrawCalendarAgendaInnerContent(newG, data, panelR, theme, dpi, state, sel, selKey, hasNote, noteText,
                            dayTodos, overdueTodos, undatedTodos, splitLayout, autoShowUndatedInStacked);

                        if (newAlpha > 0.015f)
                        {
                            var cm = new ColorMatrix { Matrix33 = newAlpha };
                            ia.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                            g.DrawImage(newBmp,
                                new Rectangle((int)Math.Round(panelR.X + newOffX), panelR.Y, panelR.Width, panelR.Height),
                                0, 0, panelR.Width, panelR.Height, GraphicsUnit.Pixel, ia);
                        }
                    }
                }
            }
            finally
            {
                g.Restore(outerSaved);
            }
        }

        private static void DrawCalendarAgendaInnerContent(
            Graphics g,
            WidgetCardData data,
            Rectangle panelR,
            FenceTheme theme,
            float dpi,
            WidgetRuntimeState state,
            DateTime sel,
            string selKey,
            bool hasNote,
            string noteText,
            List<LinkedTodoRef> dayTodos,
            List<LinkedTodoRef> overdueTodos,
            List<LinkedTodoRef> undatedTodos,
            bool splitLayout,
            bool autoShowUndatedInStacked)
        {
            DateTime today = DateTime.Today;
            int dayTotalCount = dayTodos.Count + (hasNote ? 1 : 0);
            int undatedCount = undatedTodos != null ? undatedTodos.Count : 0;
            bool undatedOnly = state.CalendarShowUndated && undatedCount > 0;
            bool showInlineUndatedSection = !undatedOnly && undatedCount > 0 && (splitLayout || autoShowUndatedInStacked);

            // Surface unfinished past-day overdue todos on Today (always) and on Today/future dates in Wide Split,
            // deduplicated against dayTodos so no task ever appears twice.
            var overdueForPanel = new List<LinkedTodoRef>();
            if (!undatedOnly && overdueTodos != null && overdueTodos.Count > 0 &&
                (sel == today || (splitLayout && sel >= today)))
            {
                var dayIds = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < dayTodos.Count; i++) dayIds.Add(dayTodos[i].Item.Id);
                for (int i = 0; i < overdueTodos.Count; i++)
                {
                    if (!dayIds.Contains(overdueTodos[i].Item.Id))
                        overdueForPanel.Add(overdueTodos[i]);
                }
            }
            bool showOverdueSection = overdueForPanel.Count > 0;

            int padX = Math.Max(7, (int)Math.Round(9 * dpi));
            int padY = Math.Max(4, (int)Math.Round(5 * dpi));
            string weekShort = "周" + WeekHeaders[(int)sel.DayOfWeek];
            string dateLbl = sel == today
                ? string.Format("今天 · {0}", sel.ToString("M/d"))
                : string.Format("{0} {1}", sel.ToString("M月d日"), weekShort);

            bool narrowPanel = panelR.Width < (int)Math.Round(198 * dpi);

            // Compact single-line action strip (used for empty non-Today dates or compact-height cards -> ZERO wasted blank area!)
            if (panelR.Height < (int)Math.Round(50 * dpi))
            {
                int btnHStrip = Math.Max(22, Math.Min(panelR.Height - 6, (int)Math.Round(24 * dpi)));
                int btnYStrip = panelR.Y + (panelR.Height - btnHStrip) / 2;
                int gapStrip = Math.Max(5, (int)Math.Round(6 * dpi));
                int addWStrip = narrowPanel ? Math.Max(46, (int)Math.Round(50 * dpi)) : Math.Max(58, (int)Math.Round(64 * dpi));

                Rectangle addBtnStrip = new Rectangle(panelR.Right - padX - addWStrip, btnYStrip, addWStrip, btnHStrip);
                AddHit(state, addBtnStrip, "cal_add_todo", selKey);

                string summary;
                bool hasStripAlert = false;
                if (dayTodos.Count > 0)
                {
                    var first = dayTodos[0].Item;
                    string tTag = first.FormatForDateAgenda(sel);
                    summary = dayTodos.Count == 1
                        ? string.Format("{0} · {1}{2}", sel.ToString("M/d"), string.IsNullOrEmpty(tTag) ? "" : (tTag + " "), first.Text)
                        : string.Format("{0} · {1} 等{2}项", sel.ToString("M/d"), first.Text, dayTodos.Count);
                }
                else if (showOverdueSection)
                {
                    hasStripAlert = true;
                    var firstOv = overdueForPanel[0].Item;
                    summary = overdueForPanel.Count == 1
                        ? string.Format("已逾期 · {0}", firstOv.Text)
                        : string.Format("已逾期 · {0} 等{1}项", firstOv.Text, overdueForPanel.Count);
                }
                else if (hasNote)
                    summary = sel.ToString("M/d") + " · " + noteText;
                else
                    summary = narrowPanel ? sel.ToString("M月d日") : dateLbl;

                int textRight = addBtnStrip.Left - gapStrip;
                bool hasStripContent = dayTotalCount > 0 || showOverdueSection;
                Color stripInk = hasStripAlert ? ReadableAccent(UrgentCoral, theme) : (hasStripContent ? BodyInk(theme) : MutedInk(theme, 168));
                using (Font fn = new Font("Microsoft YaHei UI", Math.Max(11f, (narrowPanel ? 11.6f : 12.2f) * dpi), hasStripContent ? FontStyle.Regular : FontStyle.Bold, GraphicsUnit.Pixel))
                using (Font fAction = new Font("Microsoft YaHei UI", Math.Max(10f, (narrowPanel ? 10.6f : 11.4f) * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
                using (Brush fb = new SolidBrush(stripInk))
                using (StringFormat sfL = CreateTypoFormat(StringAlignment.Near, StringAlignment.Center, true))
                {
                    g.DrawString(summary, fn, fb, new Rectangle(panelR.X + padX, panelR.Y, Math.Max(16, textRight - (panelR.X + padX)), panelR.Height), sfL);
                    DrawPillButton(g, addBtnStrip, narrowPanel ? "+待办" : "+ 待办", fAction, theme, true, IsHovered(state, "cal_add_todo", selKey), dpi);
                }
                return;
            }

            // Full Agenda Header + Scrollable Items (clean date title + "+ 待办" button + divider slide cleanly as one cohesive sheet)
            int hdrH = Math.Max(23, (int)Math.Round(25 * dpi));
            int hdrY = panelR.Y + padY;
            int btnH = Math.Max(22, (int)Math.Round(24 * dpi));
            int btnGap = Math.Max(5, (int)Math.Round(6 * dpi));
            int addTodoBtnW = narrowPanel ? Math.Max(48, (int)Math.Round(52 * dpi)) : Math.Max(58, (int)Math.Round(64 * dpi));

            Rectangle addTodoBtn = new Rectangle(panelR.Right - padX - addTodoBtnW, hdrY + (hdrH - btnH) / 2, addTodoBtnW, btnH);
            string addTargetKey = undatedOnly ? "__undated__" : selKey;
            AddHit(state, addTodoBtn, "cal_add_todo", addTargetKey);

            using (Font fHdr = new Font("Microsoft YaHei UI", Math.Max(11f, (narrowPanel ? 11.6f : 12.4f) * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fAction = new Font("Microsoft YaHei UI", Math.Max(10f, (narrowPanel ? 10.6f : 11.4f) * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (StringFormat sfL = CreateTypoFormat(StringAlignment.Near, StringAlignment.Center, true))
            {
                int leftLimit = addTodoBtn.Left - btnGap;
                Rectangle dateR = new Rectangle(panelR.X + padX, hdrY, Math.Max(30, leftLimit - (panelR.X + padX)), hdrH);
                string hdrText = undatedOnly ? "未定日期" : dateLbl;

                using (Brush hb = new SolidBrush(BodyInk(theme)))
                    g.DrawString(hdrText, fHdr, hb, dateR, sfL);

                DrawPillButton(g, addTodoBtn, narrowPanel ? "+待办" : "+ 待办", fAction, theme, true, IsHovered(state, "cal_add_todo", addTargetKey), dpi);
            }

            int divY = hdrY + hdrH + Math.Max(2, (int)Math.Round(3f * dpi));
            using (Pen dp = new Pen(SubtleHairline(theme), 1f))
                g.DrawLine(dp, panelR.X + padX, divY, panelR.Right - padX, divY);

            Rectangle listR = new Rectangle(panelR.X + padX, divY + Math.Max(2, (int)Math.Round(2.5f * dpi)),
                Math.Max(20, panelR.Width - padX * 2), Math.Max(14, panelR.Bottom - divY - padY - 1));

            if (!undatedOnly && dayTotalCount == 0 && !showOverdueSection && !showInlineUndatedSection)
            {
                // Wide split empty state when no dated, overdue, or undated items exist
                using (Font fEmpty = new Font("Microsoft YaHei UI", Math.Max(10.8f, 12.0f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
                using (Brush eb = new SolidBrush(MutedInk(theme, 138)))
                using (StringFormat sfC = CreateTypoFormat(StringAlignment.Center, StringAlignment.Center, true))
                    g.DrawString("当日暂无待办", fEmpty, eb, listR, sfC);
                return;
            }

            int rowH = Math.Max(22, (int)Math.Round(24 * dpi));
            int rowGap = Math.Max(2, (int)Math.Round(3 * dpi));
            int secH = Math.Max(18, (int)Math.Round(19 * dpi));

            // Partition SelectedDate todos into:
            //   1) onDayTodos       : single-day tasks on `sel` + deadline tasks whose DueDate == `sel`
            //   2) upcomingDeadlines: deadline tasks due strictly AFTER `sel` (with StartDate absent or <= `sel`)
            var onDayTodos = new List<LinkedTodoRef>();
            var upcomingDeadlines = new List<LinkedTodoRef>();
            for (int i = 0; i < dayTodos.Count; i++)
            {
                if (dayTodos[i].Item.IsUpcomingDeadlineOnDate(sel))
                    upcomingDeadlines.Add(dayTodos[i]);
                else
                    onDayTodos.Add(dayTodos[i]);
            }
            int onDayTotalCount = onDayTodos.Count + (hasNote ? 1 : 0);
            bool showUpcomingSection = !undatedOnly && upcomingDeadlines.Count > 0;
            bool drawDayEmptyBanner = showInlineUndatedSection && !showOverdueSection && splitLayout && dayTotalCount == 0;
            bool drawUndatedSectionHeader = showInlineUndatedSection;

            int contentH = 0;
            if (undatedOnly)
            {
                contentH = undatedCount > 0 ? undatedCount * (rowH + rowGap) - rowGap : 0;
            }
            else
            {
                if (drawDayEmptyBanner)
                    contentH += secH + rowGap;
                if (onDayTotalCount > 0)
                    contentH += onDayTotalCount * (rowH + rowGap);
                if (showOverdueSection)
                {
                    contentH += secH + rowGap;
                    contentH += overdueForPanel.Count * (rowH + rowGap);
                }
                if (showUpcomingSection)
                {
                    contentH += secH + rowGap;
                    contentH += upcomingDeadlines.Count * (rowH + rowGap);
                }
                if (showInlineUndatedSection)
                {
                    if (drawUndatedSectionHeader)
                        contentH += secH + rowGap;
                    contentH += undatedCount * (rowH + rowGap);
                }
                if (contentH > rowGap) contentH -= rowGap;
            }

            state.CalendarAgendaMaxScrollPx = Math.Max(0, contentH - listR.Height);
            state.CalendarAgendaScrollPx = Math.Max(0, Math.Min(state.CalendarAgendaMaxScrollPx, state.CalendarAgendaScrollPx));

            GraphicsState saved = g.Save();
            g.SetClip(listR, CombineMode.Intersect);
            try
            {
                int y = listR.Y - state.CalendarAgendaScrollPx;
                int rightScrollPad = state.CalendarAgendaMaxScrollPx > 0 ? Math.Max(5, (int)Math.Round(6 * dpi)) : 0;
                int rowW = Math.Max(20, listR.Width - rightScrollPad);
                int chkSz = Math.Max(13, (int)Math.Round(14.5f * dpi));
                DateTime now = DateTime.Now;

                float rowFontPx = Math.Max(11.2f, (narrowPanel ? 11.8f : 12.6f) * dpi);
                using (Font fRow = new Font("Microsoft YaHei UI", rowFontPx, FontStyle.Regular, GraphicsUnit.Pixel))
                using (Font fRowDone = new Font("Microsoft YaHei UI", rowFontPx, FontStyle.Strikeout, GraphicsUnit.Pixel))
                using (Font fTag = new Font("Microsoft YaHei UI", Math.Max(9.6f, 10.6f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
                using (Font fSec = new Font("Microsoft YaHei UI", Math.Max(9.6f, 10.6f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
                using (StringFormat sfL = CreateTypoFormat(StringAlignment.Near, StringAlignment.Center, true))
                using (StringFormat sfM = CreateTypoFormat(StringAlignment.Near, StringAlignment.Near))
                {
                    if (undatedOnly)
                    {
                        foreach (var lt in undatedTodos)
                        {
                            Rectangle rr = new Rectangle(listR.X, y, rowW, rowH);
                            y += rowH + rowGap;
                            DrawCalendarAgendaTodoRow(g, lt, rr, listR, rowH, chkSz, sel, now, true, theme, dpi, state, fRow, fRowDone, fTag, sfL, sfM);
                        }
                    }
                    else
                    {
                        if (drawDayEmptyBanner)
                        {
                            Rectangle er = new Rectangle(listR.X, y, rowW, secH);
                            y += secH + rowGap;
                            if (er.Bottom >= listR.Top && er.Top <= listR.Bottom)
                            {
                                using (Brush eb = new SolidBrush(MutedInk(theme, 130)))
                                    g.DrawString("当日暂无定时安排", fTag, eb, er, sfL);
                            }
                        }

                        // 1. On-day Todo items (single-day tasks on SelectedDate + deadline tasks due ON SelectedDate)
                        foreach (var lt in onDayTodos)
                        {
                            Rectangle rr = new Rectangle(listR.X, y, rowW, rowH);
                            y += rowH + rowGap;
                            DrawCalendarAgendaTodoRow(g, lt, rr, listR, rowH, chkSz, sel, now, false, theme, dpi, state, fRow, fRowDone, fTag, sfL, sfM);
                        }

                        // 2. Calendar day note (if present)
                        if (hasNote)
                        {
                            Rectangle nr = new Rectangle(listR.X, y, rowW, rowH);
                            y += rowH + rowGap;
                            if (nr.Bottom >= listR.Top && nr.Top <= listR.Bottom)
                            {
                                AddHit(state, Rectangle.Intersect(nr, listR), "cal_edit_note", selKey);
                                int dotD = Math.Max(6, (int)Math.Round(7 * dpi));
                                using (Brush db = new SolidBrush(CalmEmerald))
                                    g.FillEllipse(db, nr.X + 4, nr.Y + (rowH - dotD) / 2, dotD, dotD);
                                Rectangle ntR = new Rectangle(nr.X + dotD + Math.Max(7, (int)(8 * dpi)), nr.Y, Math.Max(16, rowW - dotD - 12), rowH);
                                using (Brush tb = new SolidBrush(BodyInk(theme)))
                                    g.DrawString(noteText, fRow, tb, ntR, sfL);
                            }
                        }

                        // 3. Unfinished past-day overdue Todo items ("已逾期": never silently disappear!)
                        if (showOverdueSection)
                        {
                            Rectangle sr = new Rectangle(listR.X, y, rowW, secH);
                            y += secH + rowGap;
                            if (sr.Bottom >= listR.Top && sr.Top <= listR.Bottom)
                            {
                                string secLabel = "已逾期";
                                Color secCol = ReadableAccent(UrgentCoral, theme);
                                using (Brush sb = new SolidBrush(Color.FromArgb(238, secCol)))
                                    g.DrawString(secLabel, fSec, sb, sr, sfL);
                                int lblW = (int)Math.Ceiling(g.MeasureString(secLabel, fSec, PointF.Empty, sfM).Width);
                                int lineX = sr.X + lblW + Math.Max(6, (int)Math.Round(6 * dpi));
                                if (lineX < sr.Right - 8)
                                {
                                    using (Pen sp = new Pen(SubtleHairline(theme), 1f))
                                        g.DrawLine(sp, lineX, sr.Y + sr.Height / 2, sr.Right, sr.Y + sr.Height / 2);
                                }
                            }
                            foreach (var lt in overdueForPanel)
                            {
                                Rectangle rr = new Rectangle(listR.X, y, rowW, rowH);
                                y += rowH + rowGap;
                                DrawCalendarAgendaTodoRow(g, lt, rr, listR, rowH, chkSz, sel, now, false, theme, dpi, state, fRow, fRowDone, fTag, sfL, sfM, true);
                            }
                        }

                        // 4. Active upcoming deadlines ("截止前完成": tasks due after SelectedDate whose optional StartDate <= SelectedDate)
                        if (showUpcomingSection)
                        {
                            Rectangle sr = new Rectangle(listR.X, y, rowW, secH);
                            y += secH + rowGap;
                            if (sr.Bottom >= listR.Top && sr.Top <= listR.Bottom)
                            {
                                string secLabel = "截止前完成";
                                Color secCol = ReadableAccent(HighAmber, theme);
                                using (Brush sb = new SolidBrush(Color.FromArgb(238, secCol)))
                                    g.DrawString(secLabel, fSec, sb, sr, sfL);
                                int lblW = (int)Math.Ceiling(g.MeasureString(secLabel, fSec, PointF.Empty, sfM).Width);
                                int lineX = sr.X + lblW + Math.Max(6, (int)Math.Round(6 * dpi));
                                if (lineX < sr.Right - 8)
                                {
                                    using (Pen sp = new Pen(SubtleHairline(theme), 1f))
                                        g.DrawLine(sp, lineX, sr.Y + sr.Height / 2, sr.Right, sr.Y + sr.Height / 2);
                                }
                            }
                            foreach (var lt in upcomingDeadlines)
                            {
                                Rectangle rr = new Rectangle(listR.X, y, rowW, rowH);
                                y += rowH + rowGap;
                                DrawCalendarAgendaTodoRow(g, lt, rr, listR, rowH, chkSz, sel, now, false, theme, dpi, state, fRow, fRowDone, fTag, sfL, sfM);
                            }
                        }

                        // 5. Unscheduled / undated Todo section (always inline in wide split, and auto-shown on Today in stacked)
                        if (showInlineUndatedSection)
                        {
                            if (drawUndatedSectionHeader)
                            {
                                Rectangle sr = new Rectangle(listR.X, y, rowW, secH);
                                y += secH + rowGap;
                                if (sr.Bottom >= listR.Top && sr.Top <= listR.Bottom)
                                {
                                    string secLabel = "未定日期";
                                    using (Brush sb = new SolidBrush(MutedInk(theme, 188)))
                                        g.DrawString(secLabel, fSec, sb, sr, sfL);
                                    int lblW = (int)Math.Ceiling(g.MeasureString(secLabel, fSec, PointF.Empty, sfM).Width);
                                    int lineX = sr.X + lblW + Math.Max(6, (int)Math.Round(6 * dpi));
                                    if (lineX < sr.Right - 8)
                                    {
                                        using (Pen sp = new Pen(SubtleHairline(theme), 1f))
                                            g.DrawLine(sp, lineX, sr.Y + sr.Height / 2, sr.Right, sr.Y + sr.Height / 2);
                                    }
                                }
                            }
                            foreach (var lt in undatedTodos)
                            {
                                Rectangle rr = new Rectangle(listR.X, y, rowW, rowH);
                                y += rowH + rowGap;
                                DrawCalendarAgendaTodoRow(g, lt, rr, listR, rowH, chkSz, sel, now, true, theme, dpi, state, fRow, fRowDone, fTag, sfL, sfM);
                            }
                        }
                    }
                }
                DrawThinScrollbar(g, listR, state.CalendarAgendaScrollPx, state.CalendarAgendaMaxScrollPx, theme, dpi);
            }
            finally { g.Restore(saved); }
        }

        // ==================== 2. TODO WIDGET (OPTIONAL START/DUE DATE & TIME) ====================
        private static void DrawTodo(Graphics g, WidgetCardData data, Rectangle area, FenceTheme theme, float dpi, WidgetRuntimeState state)
        {
            int total = data.TodoItems.Count;
            int done = data.TodoItems.Count(it => it.Done);
            int active = total - done;
            bool compactW = area.Width < (int)Math.Round(185 * dpi);
            bool compactH = area.Height < (int)Math.Round(140 * dpi);

            int topH = (compactW || compactH) ? Math.Max(24, (int)Math.Round(26 * dpi)) : Math.Max(28, (int)Math.Round(30 * dpi));
            int addW = area.Width < (int)Math.Round(162 * dpi)
                ? Math.Max(32, (int)Math.Round(36 * dpi))
                : Math.Max(56, (int)Math.Round(64 * dpi));
            Rectangle addBtn = new Rectangle(area.Right - addW, area.Y, addW, topH);
            AddHit(state, addBtn, "todo_add");

            bool showFilterPill = done > 0 && !compactW && area.Width >= (int)Math.Round(220 * dpi);
            int filterW = showFilterPill ? Math.Max(46, (int)Math.Round(54 * dpi)) : 0;
            int gapTop = Math.Max(6, (int)Math.Round((compactW ? 6 : 8) * dpi));
            Rectangle filterBtn = showFilterPill ? new Rectangle(addBtn.Left - gapTop - filterW, area.Y + 1, filterW, topH - 2) : Rectangle.Empty;
            if (showFilterPill) AddHit(state, filterBtn, "todo_filter");

            using (Font fBtn = new Font("Microsoft YaHei UI", Math.Max(10f, (compactW ? 10.8f : 11.4f) * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fStat = new Font("Microsoft YaHei UI", Math.Max(9.5f, (compactW ? 10.2f : 11.2f) * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (Font fFilter = new Font("Microsoft YaHei UI", Math.Max(9f, 10f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (StringFormat sfStat = CreateTypoFormat(StringAlignment.Near, StringAlignment.Near, true))
            {
                DrawPillButton(g, addBtn, area.Width < (int)Math.Round(162 * dpi) ? "+" : "+ 添加", fBtn, theme, true, IsHovered(state, "todo_add"), dpi);
                if (showFilterPill)
                    DrawPillButton(g, filterBtn, state.TodoHideCompleted ? "仅未完" : "全部", fFilter, theme, state.TodoHideCompleted, IsHovered(state, "todo_filter"), dpi);

                int barRight = (showFilterPill ? filterBtn.Left : addBtn.Left) - gapTop;
                string statText = compactW
                    ? string.Format("{0}/{1}", done, total)
                    : (total == 0 ? "0 项待办" : string.Format("待办 {0} · 完成 {1}", active, done));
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

            int listGap = compactH ? Math.Max(5, (int)(6 * dpi)) : Math.Max(7, (int)(9 * dpi));
            Rectangle listRect = new Rectangle(area.X, area.Y + topH + listGap, area.Width, Math.Max(16, area.Height - topH - listGap));
            if (total == 0)
            {
                using (Font fEmpty = new Font("Microsoft YaHei UI", Math.Max(10.5f, (compactW ? 11f : 12f) * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
                using (Brush eb = new SolidBrush(MutedInk(theme, 138)))
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(compactW ? "暂无待办" : "暂无待办事项\r\n点击右上角「+ 添加」新建任务", fEmpty, eb, listRect, sf);
                return;
            }

            DateTime now = DateTime.Now;
            var ordered = data.TodoItems
                .Select((item, idx) => new { Item = item, Index = idx })
                .Where(x => !state.TodoHideCompleted || !x.Item.Done)
                .OrderBy(x => x.Item.Done ? 1 : 0)
                .ThenBy(x => x.Item.IsOverdue(now) ? 0 : 1)
                .ThenByDescending(x => x.Item.Priority)
                .ThenBy(x =>
                {
                    DateTime d;
                    if (x.Item.TryGetDueDate(out d)) return d;
                    if (x.Item.TryGetStartDate(out d)) return d;
                    return DateTime.MaxValue;
                })
                .ThenBy(x => x.Index)
                .Select(x => x.Item)
                .ToList();

            if (ordered.Count == 0)
            {
                using (Font fEmpty = new Font("Microsoft YaHei UI", Math.Max(10.5f, 11.8f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
                using (Brush eb = new SolidBrush(MutedInk(theme, 145)))
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString("所有待办都已完成 ✓", fEmpty, eb, listRect, sf);
                return;
            }

            int singleRowH = (compactH || compactW) ? Math.Max(25, (int)Math.Round(27 * dpi)) : Math.Max(30, (int)Math.Round(33 * dpi));
            int schedRowH = (compactH || compactW) ? Math.Max(36, (int)Math.Round(38 * dpi)) : Math.Max(42, (int)Math.Round(46 * dpi));
            int rowGap = (compactH || compactW) ? Math.Max(4, (int)Math.Round(4 * dpi)) : Math.Max(5, (int)Math.Round(6 * dpi));
            int gridCols = listRect.Width >= (int)Math.Round(750 * dpi) ? 3
                : (listRect.Width >= (int)Math.Round(440 * dpi) ? 2 : 1);
            state.LastLayoutMode = gridCols > 1 ? ("todo_grid_" + gridCols) : "todo_list";
            int colGap = gridCols > 1 ? Math.Max(7, (int)Math.Round(8 * dpi)) : 0;

            int[] heights = new int[ordered.Count];
            int totalRows = (ordered.Count + gridCols - 1) / gridCols;
            int[] visualRowHeights = new int[totalRows];
            int totalH = 0;
            for (int r = 0; r < totalRows; r++)
            {
                int rowMaxH = singleRowH;
                for (int c = 0; c < gridCols; c++)
                {
                    int idx = r * gridCols + c;
                    if (idx >= ordered.Count) break;
                    bool showSub = ordered[idx].HasAnySchedule && !compactH;
                    int h = showSub ? schedRowH : singleRowH;
                    heights[idx] = h;
                    if (h > rowMaxH) rowMaxH = h;
                }
                visualRowHeights[r] = rowMaxH;
                totalH += rowMaxH + (r > 0 ? rowGap : 0);
            }
            state.MaxScrollPx = Math.Max(0, totalH - listRect.Height);
            state.ScrollOffsetPx = Math.Max(0, Math.Min(state.MaxScrollPx, state.ScrollOffsetPx));

            GraphicsState saved = g.Save();
            g.SetClip(listRect, CombineMode.Intersect);
            try
            {
                int rightScrollPad = state.MaxScrollPx > 0 ? Math.Max(5, (int)Math.Round(6 * dpi)) : 0;
                int availW = Math.Max(20, listRect.Width - rightScrollPad);
                int cardW = gridCols > 1 ? Math.Max(120, (availW - colGap * (gridCols - 1)) / gridCols) : availW;
                int checkSz = (compactH || compactW) ? Math.Max(14, (int)Math.Round(15 * dpi)) : Math.Max(16, (int)Math.Round(17 * dpi));
                int delSz = compactW ? Math.Max(16, (int)Math.Round(17 * dpi)) : Math.Max(18, (int)Math.Round(20 * dpi));
                int prioSz = compactW ? Math.Max(7, (int)Math.Round(8 * dpi)) : Math.Max(8, (int)Math.Round(9 * dpi));

                using (Font fItem = new Font("Microsoft YaHei UI", Math.Max(10.5f, (compactW ? 11.4f : 12.4f) * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
                using (Font fDone = new Font("Microsoft YaHei UI", Math.Max(10.5f, (compactW ? 11.4f : 12.4f) * dpi), FontStyle.Strikeout, GraphicsUnit.Pixel))
                using (Font fBadge = new Font("Microsoft YaHei UI", Math.Max(8.8f, 9.8f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
                using (Font fDel = new Font("Microsoft YaHei UI", Math.Max(10.5f, 12f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
                using (StringFormat sfL = CreateTypoFormat(StringAlignment.Near, StringAlignment.Center, true))
                using (StringFormat sfC = CreateTypoFormat(StringAlignment.Center, StringAlignment.Center))
                using (StringFormat sfM = CreateTypoFormat(StringAlignment.Near, StringAlignment.Near))
                {
                    int rowY = listRect.Y - state.ScrollOffsetPx;
                    for (int vr = 0; vr < totalRows; vr++)
                    {
                        int rH = visualRowHeights[vr];
                        int curRowTop = rowY;
                        rowY += rH + rowGap;
                        if (curRowTop + rH < listRect.Top || curRowTop > listRect.Bottom) continue;

                        for (int c = 0; c < gridCols; c++)
                        {
                            int i = vr * gridCols + c;
                            if (i >= ordered.Count) break;
                            var item = ordered[i];
                            int cx = listRect.X + c * (cardW + colGap);
                            int cw = (c == gridCols - 1 && gridCols > 1) ? Math.Max(cardW, listRect.X + availW - cx) : cardW;
                            Rectangle rowR = new Rectangle(cx, curRowTop, cw, rH);

                            bool rowHov = IsHovered(state, "todo_edit", item.Id) ||
                                          IsHovered(state, "todo_toggle", item.Id) ||
                                          IsHovered(state, "todo_prio", item.Id) ||
                                          IsHovered(state, "todo_del", item.Id);

                            DrawSurfaceTile(g, rowR, theme, dpi, rowHov, 7);

                            // Subtle left vertical priority bar for High (amber) / Urgent (coral) active tasks
                            if (!item.Done && item.Priority > 0)
                            {
                                int barW = Math.Max(2, (int)Math.Round(3 * dpi));
                                int barPad = Math.Max(5, (int)Math.Round(6 * dpi));
                                Rectangle pBar = new Rectangle(rowR.X + 2, rowR.Y + barPad, barW, Math.Max(8, rH - barPad * 2));
                                using (GraphicsPath bp = FenceChromeForm.CreateRoundRectPath(pBar, Math.Max(1, barW / 2)))
                                using (Brush pb = new SolidBrush(item.Priority == 2 ? UrgentCoral : HighAmber))
                                    g.FillPath(pb, bp);
                            }

                            int edgePad = compactW ? Math.Max(6, (int)(7 * dpi)) : Math.Max(9, (int)(10 * dpi));
                            Rectangle checkR = new Rectangle(rowR.X + edgePad, rowR.Y + (rH - checkSz) / 2, checkSz, checkSz);
                            Rectangle checkHit = Rectangle.Inflate(checkR, 4, 4);
                            Rectangle delR = new Rectangle(rowR.Right - delSz - Math.Max(4, (int)(5 * dpi)), rowR.Y + (rH - delSz) / 2, delSz, delSz);
                            int prioGap = Math.Max(4, (int)(5 * dpi));
                            Rectangle prioR = new Rectangle(delR.Left - prioGap - prioSz, rowR.Y + (rH - prioSz) / 2, prioSz, prioSz);
                            Rectangle prioHit = new Rectangle(prioR.X - 4, prioR.Y - 5, prioR.Width + 8, prioR.Height + 10);
                            if (prioHit.Right > delR.Left - 1)
                                prioHit.Width = Math.Max(6, delR.Left - 1 - prioHit.X);

                            int rightLimit = prioHit.Left - Math.Max(4, (int)(5 * dpi));
                            int textX = checkR.Right + edgePad;
                            int textW = Math.Max(16, rightLimit - textX);

                            Rectangle clipRow = Rectangle.Intersect(rowR, listRect);
                            if (clipRow.Height > 4)
                            {
                                AddHit(state, Rectangle.Intersect(new Rectangle(textX, rowR.Y, textW, rH), listRect), "todo_edit", item.Id);
                                AddHit(state, Rectangle.Intersect(checkHit, listRect), "todo_toggle", item.Id);
                                AddHit(state, Rectangle.Intersect(prioHit, listRect), "todo_prio", item.Id);
                                AddHit(state, Rectangle.Intersect(delR, listRect), "todo_del", item.Id);
                            }

                            // Circular checkbox
                            if (item.Done)
                            {
                                using (Brush ab = new SolidBrush(theme.AccentColor))
                                    g.FillEllipse(ab, checkR);
                                using (Pen cp = new Pen(AccentOnText(theme.AccentColor), Math.Max(1.5f, 1.7f * dpi)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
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
                                Color ring = IsHovered(state, "todo_toggle", item.Id)
                                    ? theme.AccentColor
                                    : (item.IsOverdue(now) ? UrgentCoral : MutedInk(theme, 150));
                                using (Pen rp = new Pen(ring, Math.Max(1.4f, 1.5f * dpi)))
                                    g.DrawEllipse(rp, checkR);
                            }

                            // Title + optional schedule chip on line 2
                            bool hasTwoLine = rH > singleRowH + 2 && item.HasAnySchedule;
                            if (hasTwoLine)
                            {
                                Rectangle titleR = new Rectangle(textX, rowR.Y + Math.Max(3, (int)(4 * dpi)), textW, Math.Max(16, (int)Math.Round(19 * dpi)));
                                using (Brush tb = new SolidBrush(item.Done ? MutedInk(theme, 120) : BodyInk(theme)))
                                    g.DrawString(item.Text, item.Done ? fDone : fItem, tb, titleR, sfL);

                                string badge = item.FormatScheduleBadge(now, compactW);
                                if (!string.IsNullOrEmpty(badge))
                                {
                                    bool overdue = item.IsOverdue(now);
                                    Color rawCol = overdue ? UrgentCoral : (item.IsDeadlineSchedule ? HighAmber : theme.AccentColor);
                                    Color bFg = item.Done ? MutedInk(theme, 134) : ReadableAccent(rawCol, theme);
                                    Color bBg = item.Done
                                        ? Color.FromArgb(IsLightBody(theme) ? 16 : 28, BodyInk(theme))
                                        : FrostedTagFill(rawCol, theme);
                                    int bh = Math.Max(14, (int)Math.Round(16 * dpi));
                                    int bw = Math.Min(textW, (int)Math.Ceiling(g.MeasureString(badge, fBadge, PointF.Empty, sfM).Width) + Math.Max(10, (int)(12 * dpi)));
                                    Rectangle br = new Rectangle(textX, titleR.Bottom + Math.Max(1, (int)(2 * dpi)), bw, bh);
                                    using (GraphicsPath bp = FenceChromeForm.CreateRoundRectPath(br, bh / 2))
                                    using (Brush bb = new SolidBrush(bBg))
                                    {
                                        g.FillPath(bb, bp);
                                        if (!item.Done)
                                        {
                                            using (Pen bbd = new Pen(Color.FromArgb(IsLightBody(theme) ? 66 : 80, bFg), 1f))
                                                g.DrawPath(bbd, bp);
                                        }
                                    }
                                    using (Brush bf = new SolidBrush(bFg))
                                        g.DrawString(badge, fBadge, bf, br, sfC);
                                }
                            }
                            else
                            {
                                Rectangle titleR = new Rectangle(textX, rowR.Y, textW, rH);
                                using (Brush tb = new SolidBrush(item.Done ? MutedInk(theme, 120) : BodyInk(theme)))
                                    g.DrawString(item.Text, item.Done ? fDone : fItem, tb, titleR, sfL);
                            }

                            if (item.Priority > 0 || rowHov)
                            {
                                Color prioColor = item.Priority == 2 ? UrgentCoral
                                    : (item.Priority == 1 ? HighAmber : MutedInk(theme, 95));
                                using (Brush pb = new SolidBrush(prioColor))
                                    g.FillEllipse(pb, prioR);
                            }

                            if (rowHov)
                            {
                                Color delFg = IsHovered(state, "todo_del", item.Id) ? UrgentCoral : MutedInk(theme, 165);
                                using (Brush db = new SolidBrush(delFg))
                                    g.DrawString("×", fDel, db, delR, sfC);
                            }
                        }
                    }
                }
                DrawThinScrollbar(g, listRect, state.ScrollOffsetPx, state.MaxScrollPx, theme, dpi);
            }
            finally { g.Restore(saved); }
        }

        // ==================== 3. NOTE WIDGET (SEAMLESS IN-PLACE STATIONERY + UNIFIED LINE PITCH) ====================
        private static Color ResolveNoteEditPaperColor(FenceTheme theme)
        {
            switch (theme.Id)
            {
                case "paper_warm":       return Color.FromArgb(255, 251, 246, 235);
                case "brutal_cream":     return Color.FromArgb(255, 255, 251, 240);
                case "brutal_dark":      return Color.FromArgb(255, 34, 38, 48);
                case "sharp_blueprint":  return Color.FromArgb(255, 24, 52, 88);
                case "sharp_bauhaus":    return Color.FromArgb(255, 248, 249, 251);
                case "skeuo_linen":      return Color.FromArgb(255, 244, 242, 237);
                case "skeuo_walnut":     return IsLightBody(theme) ? Color.FromArgb(255, 245, 237, 226) : Color.FromArgb(255, 49, 40, 34);
                case "liquid_aqua":      return IsLightBody(theme) ? Color.FromArgb(255, 237, 246, 251) : Color.FromArgb(255, 44, 72, 92);
                case "liquid_champagne": return IsLightBody(theme) ? Color.FromArgb(255, 250, 245, 236) : Color.FromArgb(255, 84, 73, 59);
                case "liquid_rose":      return IsLightBody(theme) ? Color.FromArgb(255, 251, 242, 245) : Color.FromArgb(255, 92, 66, 80);
                case "liquid_emerald":   return IsLightBody(theme) ? Color.FromArgb(255, 238, 247, 243) : Color.FromArgb(255, 42, 76, 66);
                case "liquid_obsidian":  return Color.FromArgb(255, 38, 42, 52);
                case "acrylic_dark":     return Color.FromArgb(255, 46, 50, 60);
                case "acrylic_light":    return Color.FromArgb(255, 247, 249, 252);
                default:
                    if (IsLightBody(theme))
                    {
                        int r = (int)Math.Round(246 * 0.72 + theme.BodyGlaze.R * 0.28);
                        int g = (int)Math.Round(249 * 0.72 + theme.BodyGlaze.G * 0.28);
                        int b = (int)Math.Round(252 * 0.72 + theme.BodyGlaze.B * 0.28);
                        return Color.FromArgb(255, Math.Min(255, Math.Max(225, r)), Math.Min(255, Math.Max(225, g)), Math.Min(255, Math.Max(225, b)));
                    }
                    else
                    {
                        int r = (int)Math.Round(44 * 0.74 + theme.BodyGlaze.R * 0.26);
                        int g = (int)Math.Round(48 * 0.74 + theme.BodyGlaze.G * 0.26);
                        int b = (int)Math.Round(58 * 0.74 + theme.BodyGlaze.B * 0.26);
                        return Color.FromArgb(255, Math.Min(76, Math.Max(28, r)), Math.Min(80, Math.Max(32, g)), Math.Min(90, Math.Max(38, b)));
                    }
            }
        }

        private static void DrawNote(Graphics g, WidgetCardData data, Rectangle area, FenceTheme theme, float dpi, WidgetRuntimeState state)
        {
            bool ultraCompact = area.Width < (int)Math.Round(108 * dpi) || area.Height < (int)Math.Round(86 * dpi);
            bool compactFooter = !ultraCompact && area.Width < (int)Math.Round(162 * dpi);
            int footH = ultraCompact ? 0 : (area.Height < (int)Math.Round(120 * dpi) ? Math.Max(20, (int)Math.Round(22 * dpi)) : Math.Max(24, (int)Math.Round(26 * dpi)));
            int footGap = ultraCompact ? 0 : Math.Max(6, (int)(7 * dpi));
            Rectangle textBoxR = new Rectangle(area.X, area.Y, area.Width, Math.Max(20, area.Height - footH - footGap));
            AddHit(state, textBoxR, "note_edit");

            Color editPaperCol = ResolveNoteEditPaperColor(theme);
            Rectangle boxDrawR = new Rectangle(textBoxR.X, textBoxR.Y, Math.Max(2, textBoxR.Width - 1), Math.Max(2, textBoxR.Height - 1));
            int boxRad = Math.Max(4, (int)Math.Round((ultraCompact ? 6 : 8) * dpi));
            if (state.IsEditingNote)
            {
                // Seamless 100% opaque theme-matched stationery paper with crisp accent focus outline -> ZERO inner rectangle seam!
                using (GraphicsPath p = FenceChromeForm.CreateRoundRectPath(boxDrawR, boxRad))
                using (Brush bg = new SolidBrush(editPaperCol))
                using (Pen focusPen = new Pen(Color.FromArgb(230, theme.AccentColor), Math.Max(1.4f, 1.5f * dpi)))
                {
                    g.FillPath(bg, p);
                    g.DrawPath(focusPen, p);
                }
            }
            else
            {
                DrawSurfaceTile(g, textBoxR, theme, dpi, IsHovered(state, "note_edit"), ultraCompact ? 6 : 8);
            }

            // Refined left accent stripe
            int stripeW = Math.Max(2, (int)Math.Round((ultraCompact ? 2.5f : 3f) * dpi));
            int stripePad = Math.Max(6, (int)Math.Round((ultraCompact ? 6 : 10) * dpi));
            if (textBoxR.Height > stripePad * 2 + 8)
            {
                using (GraphicsPath sp = FenceChromeForm.CreateRoundRectPath(
                    new Rectangle(textBoxR.X + Math.Max(4, (int)((ultraCompact ? 4 : 7) * dpi)), textBoxR.Y + stripePad, stripeW, textBoxR.Height - stripePad * 2),
                    Math.Max(1, stripeW / 2)))
                using (Brush sb = new SolidBrush(Color.FromArgb(state.IsEditingNote ? 245 : 200, theme.AccentColor)))
                    g.FillPath(sb, sp);
            }

            int padL = ultraCompact ? Math.Max(9, (int)Math.Round(11 * dpi)) : Math.Max(16, (int)Math.Round(18 * dpi));
            int padR = ultraCompact ? Math.Max(6, (int)Math.Round(7 * dpi)) : Math.Max(10, (int)Math.Round(12 * dpi));
            int padT = ultraCompact ? Math.Max(5, (int)Math.Round(6 * dpi)) : Math.Max(9, (int)Math.Round(10 * dpi));
            Rectangle viewR = new Rectangle(textBoxR.X + padL, textBoxR.Y + padT, Math.Max(16, textBoxR.Width - padL - padR), Math.Max(12, textBoxR.Height - padT * 2));

            string raw = WidgetCardData.IsLegacyStarterNoteText(data.NoteText) ? "" : (data.NoteText ?? "");
            bool empty = string.IsNullOrWhiteSpace(raw);
            string display = empty ? (ultraCompact ? "点击编辑…" : "点击此处直接编辑桌面便签…\n支持多行速记与滚轮浏览。") : raw;

            float fontPx = Math.Max(10.5f, (ultraCompact ? 11.2f : 12.8f) * dpi);

            // Persist exact rendered geometry so OpenNoteEditor docks seamlessly inside viewR with 0px shift!
            state.NoteBoxRect = textBoxR;
            state.NoteTextRect = viewR;
            state.NoteFontPx = fontPx;
            state.NoteEditBgColor = editPaperCol;

            if (!state.IsEditingNote)
            {
                using (Font fNote = new Font("Microsoft YaHei UI", fontPx, FontStyle.Regular, GraphicsUnit.Pixel))
                {
                    // Exact native Win32 font cell height so static reading & in-place TextBox editing have IDENTICAL line spacing (0px jump)!
                    int lineH = Math.Max(14, (int)Math.Ceiling(fNote.GetHeight(g)));
                    int linesPerCol = Math.Max(1, viewR.Height / lineH);
                    int colGap = Math.Max(18, (int)Math.Round(22 * dpi));
                    bool allowTwoCol = !empty && !ultraCompact && viewR.Width >= (int)Math.Round(440 * dpi) && linesPerCol >= 4;
                    List<string> wrapped2Col = allowTwoCol
                        ? WrapTextLines(g, display, fNote, Math.Max(60, (viewR.Width - colGap) / 2 - (int)(4 * dpi)))
                        : null;
                    bool useTwoCol = allowTwoCol && wrapped2Col != null && wrapped2Col.Count > linesPerCol;
                    state.LastLayoutMode = useTwoCol ? "note_2col" : "note_1col";

                    if (useTwoCol)
                    {
                        // Responsive 2-column magazine/editorial reading flow on wide desktop cards:
                        // ideal ~240-300px reading measure, 2x more content visible without scrolling!
                        int colW = Math.Max(60, (viewR.Width - colGap) / 2);
                        int extraLines = Math.Max(0, wrapped2Col.Count - linesPerCol * 2);
                        state.MaxScrollPx = extraLines * lineH;
                        state.ScrollOffsetPx = Math.Max(0, Math.Min(state.MaxScrollPx, state.ScrollOffsetPx));
                        int startLine = lineH > 0 ? (state.ScrollOffsetPx / lineH) : 0;

                        GraphicsState saved = g.Save();
                        g.SetClip(viewR, CombineMode.Intersect);
                        try
                        {
                            int divX = viewR.X + colW + colGap / 2;
                            using (Pen divP = new Pen(SubtleHairline(theme), 1f))
                                g.DrawLine(divP, divX, viewR.Y + 2, divX, viewR.Bottom - 2);

                            using (Brush tb = new SolidBrush(BodyInk(theme)))
                            using (StringFormat sfL = CreateTypoFormat(StringAlignment.Near, StringAlignment.Near))
                            {
                                for (int r = 0; r < linesPerCol; r++)
                                {
                                    int idxL = startLine + r;
                                    if (idxL < wrapped2Col.Count)
                                        g.DrawString(wrapped2Col[idxL], fNote, tb, new RectangleF(viewR.X, viewR.Y + r * lineH, colW - 2, lineH + 2), sfL);
                                    int idxR = startLine + linesPerCol + r;
                                    if (idxR < wrapped2Col.Count)
                                        g.DrawString(wrapped2Col[idxR], fNote, tb, new RectangleF(viewR.X + colW + colGap, viewR.Y + r * lineH, colW - 4, lineH + 2), sfL);
                                }
                            }
                            DrawThinScrollbar(g, viewR, state.ScrollOffsetPx, state.MaxScrollPx, theme, dpi);
                        }
                        finally { g.Restore(saved); }
                    }
                    else
                    {
                        List<string> wrapped = WrapTextLines(g, display, fNote, Math.Max(16, viewR.Width - (int)(4 * dpi)));
                        int contentH = Math.Max(lineH, wrapped.Count * lineH + 4);
                        state.MaxScrollPx = Math.Max(0, contentH - viewR.Height);
                        state.ScrollOffsetPx = Math.Max(0, Math.Min(state.MaxScrollPx, state.ScrollOffsetPx));

                        GraphicsState saved = g.Save();
                        g.SetClip(viewR, CombineMode.Intersect);
                        try
                        {
                            using (Brush tb = new SolidBrush(empty ? MutedInk(theme, 130) : BodyInk(theme)))
                            using (StringFormat sfL = CreateTypoFormat(StringAlignment.Near, StringAlignment.Near))
                            {
                                for (int i = 0; i < wrapped.Count; i++)
                                {
                                    int ly = viewR.Y + i * lineH - state.ScrollOffsetPx;
                                    if (ly + lineH < viewR.Top || ly > viewR.Bottom) continue;
                                    g.DrawString(wrapped[i], fNote, tb, new RectangleF(viewR.X, ly, viewR.Width - 4, lineH + 2), sfL);
                                }
                            }
                            DrawThinScrollbar(g, viewR, state.ScrollOffsetPx, state.MaxScrollPx, theme, dpi);
                        }
                        finally { g.Restore(saved); }
                    }
                }
            }

            if (ultraCompact) return;

            bool showCopied = state.NoteCopiedFeedbackUntilTick != 0 && unchecked((int)(state.NoteCopiedFeedbackUntilTick - Environment.TickCount)) > 0;
            int gap = Math.Max(5, (int)Math.Round(6 * dpi));
            int copyW = showCopied ? Math.Max(50, (int)Math.Round(58 * dpi)) : (compactFooter ? Math.Max(34, (area.Width - gap) / 2) : Math.Max(42, (int)Math.Round(48 * dpi)));
            int editW = compactFooter ? Math.Max(34, area.Width - gap - copyW) : Math.Max(42, (int)Math.Round(48 * dpi));
            Rectangle editBtn = new Rectangle(area.Right - editW, area.Bottom - footH, editW, footH);
            Rectangle copyBtn = new Rectangle(editBtn.Left - gap - copyW, area.Bottom - footH, copyW, footH);
            AddHit(state, editBtn, "note_edit");
            AddHit(state, copyBtn, "note_copy");

            using (Font fFoot = new Font("Microsoft YaHei UI", Math.Max(9.5f, (compactFooter ? 10.2f : 10.8f) * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (Font fBtn = new Font("Microsoft YaHei UI", Math.Max(9.5f, (compactFooter ? 10.2f : 10.8f) * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            {
                if (!compactFooter)
                {
                    int charCnt = raw.Replace("\r", "").Replace("\n", "").Length;
                    int lineCnt = empty ? 0 : raw.Replace("\r\n", "\n").Split('\n').Length;
                    string countText = state.IsEditingNote
                        ? "编辑中 · Ctrl+↵"
                        : (empty ? "空便签" : (lineCnt > 1 ? string.Format("{0} 字 · {1} 行", charCnt, lineCnt) : string.Format("{0} 字", charCnt)));
                    using (Brush cb = new SolidBrush(state.IsEditingNote ? ReadableAccent(theme.AccentColor, theme) : MutedInk(theme, 150)))
                    using (StringFormat sfL = CreateTypoFormat(StringAlignment.Near, StringAlignment.Center, true))
                        g.DrawString(countText, fFoot, cb, new Rectangle(area.X + 2, area.Bottom - footH, Math.Max(20, copyBtn.Left - area.X - 6), footH), sfL);
                }

                DrawPillButton(g, copyBtn, showCopied ? "已复制 ✓" : "复制", fFoot, theme, false, IsHovered(state, "note_copy") || showCopied, dpi);
                DrawPillButton(g, editBtn, state.IsEditingNote ? "完成 ✓" : "编辑", fBtn, theme, true, IsHovered(state, "note_edit"), dpi);
            }
        }

        private static List<string> WrapTextLines(Graphics g, string text, Font font, int maxWidth)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(text)) return result;
            string[] paragraphs = text.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
            using (StringFormat sf = CreateTypoFormat(StringAlignment.Near, StringAlignment.Near))
            {
                foreach (string para in paragraphs)
                {
                    if (para.Length == 0) { result.Add(""); continue; }
                    int start = 0;
                    while (start < para.Length)
                    {
                        int len = para.Length - start;
                        if (g.MeasureString(para.Substring(start, len), font, PointF.Empty, sf).Width <= maxWidth)
                        {
                            result.Add(para.Substring(start, len));
                            break;
                        }
                        // Binary search max fitting prefix
                        int lo = 1, hi = len;
                        while (lo < hi)
                        {
                            int mid = (lo + hi + 1) / 2;
                            if (g.MeasureString(para.Substring(start, mid), font, PointF.Empty, sf).Width <= maxWidth)
                                lo = mid;
                            else
                                hi = mid - 1;
                        }
                        result.Add(para.Substring(start, lo));
                        start += lo;
                    }
                }
            }
            return result;
        }

        // ==================== 4. CLOCK & POMODORO WIDGET ====================
        private static string GetPeriodGreeting(int hour)
        {
            if (hour < 6) return "凌晨";
            if (hour < 11) return "上午";
            if (hour < 14) return "中午";
            if (hour < 18) return "下午";
            if (hour < 22) return "晚上";
            return "深夜";
        }

        private static void DrawClock(Graphics g, WidgetCardData data, Rectangle area, FenceTheme theme, float dpi, WidgetRuntimeState state)
        {
            state.EnsurePomodoroInitialized(data);
            DateTime now = DateTime.Now;
            state.LastObservedDate = now.Date;

            // Wide Dual-Pane Studio Dashboard on large screens (>= 430x180 DIP):
            // Live Digital Clock + Day Progress on the left, Live Interactive Pomodoro Focus Ring on the right —
            // both visible & interactive simultaneously with zero tab switching!
            if (area.Width >= (int)Math.Round(430 * dpi) && area.Height >= (int)Math.Round(180 * dpi))
            {
                state.LastLayoutMode = "clock_dual";
                int splitGap = Math.Max(10, (int)Math.Round(12 * dpi));
                int leftW = (int)Math.Round((area.Width - splitGap) * 0.52f);
                Rectangle leftPane = new Rectangle(area.X, area.Y, leftW, area.Height);
                Rectangle rightPane = new Rectangle(leftPane.Right + splitGap, area.Y, Math.Max(140, area.Right - (leftPane.Right + splitGap)), area.Height);

                DrawWideClockStudioPane(g, leftPane, theme, dpi, now);

                DrawSurfaceTile(g, rightPane, theme, dpi, false, 9);
                int rpPadX = Math.Max(10, (int)Math.Round(12 * dpi));
                int rpPadY = Math.Max(8, (int)Math.Round(10 * dpi));
                Rectangle pomoInner = new Rectangle(rightPane.X + rpPadX, rightPane.Y + rpPadY,
                    Math.Max(60, rightPane.Width - rpPadX * 2), Math.Max(60, rightPane.Height - rpPadY * 2));
                DrawPomodoroPanel(g, data, pomoInner, theme, dpi, state, now, true);
                return;
            }

            state.LastLayoutMode = "clock_tabbed";
            bool isPomo = string.Equals(data.ClockMode, "pomodoro", StringComparison.OrdinalIgnoreCase);
            float targetPos = isPomo ? 1f : 0f;
            if (!state.ClockTabAnimInitialized)
            {
                state.ClockTabAnimPos = targetPos;
                state.ClockTabAnimTarget = targetPos;
                state.ClockTabAnimInitialized = true;
            }
            else if (!state.ClockTabAnimating && Math.Abs(state.ClockTabAnimPos - targetPos) > 0.005f)
            {
                state.ClockTabAnimPos = targetPos;
                state.ClockTabAnimTarget = targetPos;
            }
            float t = Math.Max(0f, Math.Min(1f, state.ClockTabAnimPos));

            bool ultraNarrow = area.Width < (int)Math.Round(112 * dpi);
            bool narrow = area.Width < (int)Math.Round(148 * dpi);
            bool shortH = area.Height < (int)Math.Round(120 * dpi);

            // True unified Fluent 2 Segmented Control (1 smooth pill track + 1 sliding animated active thumb)
            int tabH = (ultraNarrow || shortH) ? Math.Max(20, (int)Math.Round(22 * dpi)) : Math.Max(24, (int)Math.Round(26 * dpi));
            int tabW = Math.Min(area.Width, ultraNarrow ? area.Width : Math.Max(116, (int)Math.Round(144 * dpi)));
            Rectangle tabBar = new Rectangle(area.X + (area.Width - tabW) / 2, area.Y, tabW, tabH);
            int inset = Math.Max(2, (int)Math.Round(2.5f * dpi));
            int halfInnerW = Math.Max(14, (tabBar.Width - inset * 2) / 2);
            Rectangle tabClock = new Rectangle(tabBar.X + inset, tabBar.Y + inset, halfInnerW, Math.Max(12, tabH - inset * 2));
            Rectangle tabPomo = new Rectangle(tabClock.Right, tabBar.Y + inset, Math.Max(14, tabBar.Right - inset - tabClock.Right), tabClock.Height);
            AddHit(state, tabClock, "clock_mode", "clock");
            AddHit(state, tabPomo, "clock_mode", "pomodoro");

            using (GraphicsPath trackP = FenceChromeForm.CreateRoundRectPath(tabBar, tabH / 2))
            using (Brush bg = new SolidBrush(SoftCardFill(theme)))
            using (Pen bp = new Pen(SubtleHairline(theme), 1f))
            {
                g.FillPath(bg, trackP);
                g.DrawPath(bp, trackP);
            }

            if (!state.ClockTabAnimating)
            {
                if (!isPomo && IsHovered(state, "clock_mode", "pomodoro"))
                {
                    using (GraphicsPath hp = FenceChromeForm.CreateRoundRectPath(tabPomo, tabPomo.Height / 2))
                    using (Brush hb = new SolidBrush(SoftPillFill(theme, false)))
                        g.FillPath(hb, hp);
                }
                else if (isPomo && IsHovered(state, "clock_mode", "clock"))
                {
                    using (GraphicsPath hp = FenceChromeForm.CreateRoundRectPath(tabClock, tabClock.Height / 2))
                    using (Brush hb = new SolidBrush(SoftPillFill(theme, false)))
                        g.FillPath(hb, hp);
                }
            }

            // Smoothly interpolated capsule thumb
            int thumbX = (int)Math.Round(tabClock.X + (tabPomo.X - tabClock.X) * t);
            int thumbW = (int)Math.Round(tabClock.Width + (tabPomo.Width - tabClock.Width) * t);
            Rectangle activeTabR = new Rectangle(thumbX, tabClock.Y, Math.Max(12, thumbW), tabClock.Height);
            using (GraphicsPath ap = FenceChromeForm.CreateRoundRectPath(activeTabR, activeTabR.Height / 2))
            using (Brush ab = new SolidBrush(theme.AccentColor))
                g.FillPath(ab, ap);

            string lblClock = ultraNarrow ? "时" : "时钟";
            string lblPomo = ultraNarrow ? "番" : (narrow ? "专注" : "番茄钟");
            Color activeTxt = AccentOnText(theme.AccentColor);
            Color idleTxt = MutedInk(theme, 180);
            float txtBlend = Math.Max(0f, Math.Min(1f, (t - 0.22f) / 0.56f));
            using (Font fTab = new Font("Microsoft YaHei UI", Math.Max(9.2f, (ultraNarrow ? 10f : 11f) * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (StringFormat sfC = CreateTypoFormat(StringAlignment.Center, StringAlignment.Center))
            {
                using (Brush b1 = new SolidBrush(LerpColor(activeTxt, idleTxt, txtBlend)))
                    g.DrawString(lblClock, fTab, b1, tabClock, sfC);
                using (Brush b2 = new SolidBrush(LerpColor(idleTxt, activeTxt, txtBlend)))
                    g.DrawString(lblPomo, fTab, b2, tabPomo, sfC);
            }

            int bodyGap = shortH ? Math.Max(4, (int)(5 * dpi)) : Math.Max(7, (int)(9 * dpi));
            Rectangle body = new Rectangle(area.X, tabBar.Bottom + bodyGap, area.Width, Math.Max(20, area.Bottom - tabBar.Bottom - bodyGap));

            // Synchronized horizontal sliding content viewport (pad clip vertically by 2px so bottom rounded buttons never shave flat!)
            float slideSpan = body.Width + Math.Max(10, (int)Math.Round(14 * dpi));
            GraphicsState bodyClip = g.Save();
            g.SetClip(new Rectangle(area.X - 2, body.Y - 2, area.Width + 4, body.Height + 4), CombineMode.Intersect);
            try
            {
                if (t < 0.998f)
                {
                    GraphicsState clkSave = g.Save();
                    if (t > 0.002f) g.TranslateTransform(-t * slideSpan, 0f);
                    DrawClockFacePanel(g, body, theme, dpi, now, ultraNarrow, narrow);
                    g.Restore(clkSave);
                }
                if (t > 0.002f)
                {
                    GraphicsState pomoSave = g.Save();
                    if (t < 0.998f) g.TranslateTransform((1f - t) * slideSpan, 0f);
                    DrawPomodoroPanel(g, data, body, theme, dpi, state, now, isPomo);
                    g.Restore(pomoSave);
                }
            }
            finally
            {
                g.Restore(bodyClip);
            }
        }

        private static void DrawWideClockStudioPane(Graphics g, Rectangle pane, FenceTheme theme, float dpi, DateTime now)
        {
            int dayCardH = Math.Max(42, (int)Math.Round(46 * dpi));
            int gap = Math.Max(8, (int)Math.Round(10 * dpi));
            Rectangle clockZone = new Rectangle(pane.X, pane.Y, pane.Width, Math.Max(40, pane.Height - dayCardH - gap));

            string hm = now.ToString("HH:mm");
            string secStr = ":" + now.ToString("ss");
            int weekOfYear = System.Globalization.CultureInfo.CurrentCulture.Calendar.GetWeekOfYear(
                now, System.Globalization.CalendarWeekRule.FirstDay, DayOfWeek.Monday);
            string periodPill = string.Format("{0} · 第{1}周 · 第{2}天", GetPeriodGreeting(now.Hour), weekOfYear, now.DayOfYear);
            string dateStr = string.Format("{0}年{1}月{2}日 · {3}", now.Year, now.Month, now.Day, WeekFullNames[(int)now.DayOfWeek]);

            float timeFontPx = Math.Max(26f, Math.Min(60f * dpi, Math.Min(clockZone.Width * 0.245f, clockZone.Height * 0.44f)));
            float secFontPx = Math.Max(14f, timeFontPx * 0.36f);
            float secGap = Math.Max(2.5f, 3f * dpi);

            using (StringFormat sfMeasure = CreateTypoFormat(StringAlignment.Near, StringAlignment.Near))
            using (Font probeTime = new Font("Segoe UI", timeFontPx, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font probeSec = new Font("Segoe UI", secFontPx, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                float wProbe = g.MeasureString(hm, probeTime, PointF.Empty, sfMeasure).Width + secGap + g.MeasureString(":88", probeSec, PointF.Empty, sfMeasure).Width;
                if (wProbe > clockZone.Width - 8 && wProbe > 1f)
                {
                    float s = (clockZone.Width - 8) / wProbe;
                    timeFontPx = Math.Max(18f, timeFontPx * s);
                    secFontPx = Math.Max(11f, timeFontPx * 0.36f);
                }
            }

            using (Font fTime = new Font("Segoe UI", timeFontPx, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fSec = new Font("Segoe UI", secFontPx, FontStyle.Regular, GraphicsUnit.Pixel))
            using (Font fDate = new Font("Microsoft YaHei UI", Math.Max(11.5f, 13f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (Font fPill = new Font("Microsoft YaHei UI", Math.Max(9.5f, 10.6f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (StringFormat sfTypo = CreateTypoFormat(StringAlignment.Near, StringAlignment.Near))
            using (StringFormat sfC = CreateTypoFormat(StringAlignment.Center, StringAlignment.Center, true))
            {
                SizeF szHm = g.MeasureString(hm, fTime, PointF.Empty, sfTypo);
                SizeF szSec = g.MeasureString(":88", fSec, PointF.Empty, sfTypo);
                float totalW = szHm.Width + secGap + szSec.Width;
                float startX = clockZone.X + (clockZone.Width - totalW) / 2f;

                int pillH = Math.Max(19, (int)Math.Round(21 * dpi));
                int dateH = Math.Max(19, (int)Math.Round(21 * dpi));
                float blockH = pillH + 6f + szHm.Height + 6f + dateH;
                float curY = clockZone.Y + Math.Max(2f, (clockZone.Height - blockH) / 2f);

                int pw = Math.Min(clockZone.Width - 8, (int)Math.Ceiling(g.MeasureString(periodPill, fPill, PointF.Empty, sfTypo).Width) + Math.Max(16, (int)(18 * dpi)));
                Rectangle pr = new Rectangle(clockZone.X + (clockZone.Width - pw) / 2, (int)curY, pw, pillH);
                using (GraphicsPath pp = FenceChromeForm.CreateRoundRectPath(pr, pillH / 2))
                using (Brush pb = new SolidBrush(AccentSoftTint(theme, 24, 42)))
                    g.FillPath(pb, pp);
                using (Brush pf = new SolidBrush(ReadableAccent(theme.AccentColor, theme)))
                    g.DrawString(periodPill, fPill, pf, pr, sfC);
                curY += pillH + 6f;

                DrawGlassTextAt(g, hm, fTime, BodyInk(theme), startX, curY, sfTypo, theme, dpi, 1.0f);
                float hmAscent = fTime.Size * fTime.FontFamily.GetCellAscent(fTime.Style) / Math.Max(1f, fTime.FontFamily.GetEmHeight(fTime.Style));
                float secAscent = fSec.Size * fSec.FontFamily.GetCellAscent(fSec.Style) / Math.Max(1f, fSec.FontFamily.GetEmHeight(fSec.Style));
                DrawGlassTextAt(g, secStr, fSec, MutedInk(theme, 165), startX + szHm.Width + secGap, curY + (hmAscent - secAscent), sfTypo, theme, dpi, 0.9f);

                RectangleF dateRect = new RectangleF(clockZone.X, curY + szHm.Height + 6f, clockZone.Width, dateH);
                DrawGlassText(g, dateStr, fDate, MutedInk(theme, 215), dateRect, sfC, theme, dpi, 0.95f);
            }

            // Bottom "今日进度" studio telemetry strip with remaining hours today
            int elapsedSec = now.Hour * 3600 + now.Minute * 60 + now.Second;
            double dayFrac = elapsedSec / 86400.0;
            int remSec = Math.Max(0, 86400 - elapsedSec);
            int remH = remSec / 3600;
            int remM = (remSec % 3600) / 60;
            Rectangle cardR = new Rectangle(pane.X, pane.Bottom - dayCardH, pane.Width, dayCardH);
            DrawSurfaceTile(g, cardR, theme, dpi, false, 8);
            int cPad = Math.Max(10, (int)Math.Round(12 * dpi));
            int barH = Math.Max(5, (int)Math.Round(5.5f * dpi));
            using (Font fLbl = new Font("Microsoft YaHei UI", Math.Max(9.5f, 10.6f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (Font fPct = new Font("Segoe UI", Math.Max(10f, 11f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (StringFormat sfL = CreateTypoFormat(StringAlignment.Near, StringAlignment.Center, true))
            using (StringFormat sfR = CreateTypoFormat(StringAlignment.Far, StringAlignment.Center))
            {
                int rowH = Math.Max(16, (int)Math.Round(18 * dpi));
                Rectangle hdrR = new Rectangle(cardR.X + cPad, cardR.Y + Math.Max(6, (int)(7 * dpi)), cardR.Width - cPad * 2, rowH);
                string leftText = string.Format("今日进度 · 距明日还有 {0}小时{1}分", remH, remM);
                using (Brush lb = new SolidBrush(MutedInk(theme, 180)))
                    g.DrawString(leftText, fLbl, lb, new Rectangle(hdrR.X, hdrR.Y, Math.Max(40, hdrR.Width - (int)(44 * dpi)), rowH), sfL);
                using (Brush pb = new SolidBrush(ReadableAccent(theme.AccentColor, theme)))
                    g.DrawString(string.Format("{0}%", (int)Math.Round(dayFrac * 100)), fPct, pb, hdrR, sfR);
            }
            Rectangle bgBar = new Rectangle(cardR.X + cPad, cardR.Bottom - barH - Math.Max(8, (int)(9 * dpi)), Math.Max(20, cardR.Width - cPad * 2), barH);
            using (GraphicsPath bp = FenceChromeForm.CreateRoundRectPath(bgBar, barH / 2))
            using (Brush bb = new SolidBrush(SubtleHairline(theme)))
                g.FillPath(bb, bp);
            int fillW = Math.Max(barH, (int)Math.Round(bgBar.Width * dayFrac));
            using (GraphicsPath fp = FenceChromeForm.CreateRoundRectPath(new Rectangle(bgBar.X, bgBar.Y, Math.Min(bgBar.Width, fillW), barH), barH / 2))
            using (Brush fb = new SolidBrush(theme.AccentColor))
                g.FillPath(fb, fp);
        }

        private static void DrawClockFacePanel(Graphics g, Rectangle body, FenceTheme theme, float dpi, DateTime now, bool ultraNarrow, bool narrow)
        {
            bool showSec = body.Width >= (int)Math.Round(122 * dpi);
            bool stackedDate = body.Width < (int)Math.Round(90 * dpi);
            bool showDayCard = body.Height >= (int)Math.Round(128 * dpi) && body.Width >= (int)Math.Round(124 * dpi);
            bool showGreeting = body.Height >= (int)Math.Round(152 * dpi) && !narrow;

            int dayCardH = showDayCard ? Math.Max(34, (int)Math.Round(38 * dpi)) : 0;
            Rectangle mainClockArea = new Rectangle(body.X, body.Y, body.Width, Math.Max(24, body.Height - (showDayCard ? dayCardH + Math.Max(6, (int)(8 * dpi)) : 0)));

            string hm = now.ToString("HH:mm");
            string secStr = ":" + now.ToString("ss");
            string weekShort = "周" + WeekHeaders[(int)now.DayOfWeek];
            string dateStr = body.Width >= (int)Math.Round(178 * dpi)
                ? string.Format("{0}年{1}月{2}日 · {3}", now.Year, now.Month, now.Day, WeekFullNames[(int)now.DayOfWeek])
                : (body.Width >= (int)Math.Round(112 * dpi)
                    ? string.Format("{0}月{1}日 · {2}", now.Month, now.Day, weekShort)
                    : (stackedDate ? string.Format("{0}/{1}", now.Month, now.Day) : string.Format("{0}/{1} {2}", now.Month, now.Day, weekShort)));

            float timeFontPx = Math.Max(14f, Math.Min(mainClockArea.Width * (showSec ? 0.255f : 0.36f), mainClockArea.Height * 0.48f));
            float secFontPx = Math.Max(10.5f, timeFontPx * 0.38f);
            float secGap = showSec ? Math.Max(2f, 2.5f * dpi) : 0f;

            using (StringFormat sfMeasure = CreateTypoFormat(StringAlignment.Near, StringAlignment.Near))
            using (Font probeTime = new Font("Segoe UI", timeFontPx, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font probeSec = new Font("Segoe UI", secFontPx, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                float wProbe = g.MeasureString(hm, probeTime, PointF.Empty, sfMeasure).Width +
                               (showSec ? (secGap + g.MeasureString(":88", probeSec, PointF.Empty, sfMeasure).Width) : 0f);
                if (wProbe > mainClockArea.Width - 4 && wProbe > 1f)
                {
                    float scale = (mainClockArea.Width - 4) / wProbe;
                    timeFontPx = Math.Max(12f, timeFontPx * scale);
                    secFontPx = Math.Max(9.5f, timeFontPx * 0.38f);
                }
            }

            using (Font fTime = new Font("Segoe UI", timeFontPx, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fSec = new Font("Segoe UI", secFontPx, FontStyle.Regular, GraphicsUnit.Pixel))
            using (Font fDate = new Font("Microsoft YaHei UI", Math.Max(9.5f, (ultraNarrow ? 10.2f : 12.2f) * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (Font fGreet = new Font("Microsoft YaHei UI", Math.Max(9f, 10.2f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (StringFormat sfTypo = CreateTypoFormat(StringAlignment.Near, StringAlignment.Near))
            using (StringFormat sfC = CreateTypoFormat(StringAlignment.Center, StringAlignment.Center, true))
            {
                SizeF szHm = g.MeasureString(hm, fTime, PointF.Empty, sfTypo);
                SizeF szSec = showSec ? g.MeasureString(":88", fSec, PointF.Empty, sfTypo) : SizeF.Empty;
                float totalW = szHm.Width + (showSec ? (secGap + szSec.Width) : 0f);
                float startX = mainClockArea.X + (mainClockArea.Width - totalW) / 2f;

                float greetH = showGreeting ? Math.Max(16f, 18f * dpi) : 0f;
                float dateH = Math.Max(14f, (ultraNarrow ? 15f : 19f) * dpi);
                bool showStackedWeek = stackedDate && mainClockArea.Height >= (int)Math.Round(66 * dpi);
                float weekH = showStackedWeek ? Math.Max(13f, 14f * dpi) : 0f;
                float blockH = greetH + szHm.Height + dateH + weekH + 4f;
                float curY = mainClockArea.Y + Math.Max(0f, (mainClockArea.Height - blockH) / 2f);

                if (showGreeting)
                {
                    string period = GetPeriodGreeting(now.Hour);
                    int gw = (int)Math.Ceiling(g.MeasureString(period, fGreet, PointF.Empty, sfTypo).Width) + Math.Max(12, (int)(14 * dpi));
                    Rectangle gr = new Rectangle(mainClockArea.X + (mainClockArea.Width - gw) / 2, (int)curY, gw, Math.Max(15, (int)(16 * dpi)));
                    using (GraphicsPath gp = FenceChromeForm.CreateRoundRectPath(gr, gr.Height / 2))
                    using (Brush gb = new SolidBrush(AccentSoftTint(theme, 24, 42)))
                        g.FillPath(gb, gp);
                    using (Brush fb = new SolidBrush(ReadableAccent(theme.AccentColor, theme)))
                        g.DrawString(period, fGreet, fb, gr, sfC);
                    curY += greetH + 2f;
                }

                DrawGlassTextAt(g, hm, fTime, BodyInk(theme), startX, curY, sfTypo, theme, dpi, 1.0f);

                if (showSec)
                {
                    // Clean Swiss/Apple baseline-aligned typographic ':ss' (zero awkward floating pill!)
                    float hmAscent = fTime.Size * fTime.FontFamily.GetCellAscent(fTime.Style) / Math.Max(1f, fTime.FontFamily.GetEmHeight(fTime.Style));
                    float secAscent = fSec.Size * fSec.FontFamily.GetCellAscent(fSec.Style) / Math.Max(1f, fSec.FontFamily.GetEmHeight(fSec.Style));
                    float secY = curY + (hmAscent - secAscent);
                    DrawGlassTextAt(g, secStr, fSec, MutedInk(theme, 165), startX + szHm.Width + secGap, secY, sfTypo, theme, dpi, 0.9f);
                }

                RectangleF dateRect = new RectangleF(mainClockArea.X, curY + szHm.Height + Math.Max(2, 3 * dpi), mainClockArea.Width, dateH);
                DrawGlassText(g, dateStr, fDate, MutedInk(theme, 210), dateRect, sfC, theme, dpi, 0.95f);

                if (showStackedWeek)
                {
                    RectangleF weekRect = new RectangleF(mainClockArea.X, dateRect.Bottom, mainClockArea.Width, weekH);
                    DrawGlassText(g, weekShort, fDate, MutedInk(theme, 175), weekRect, sfC, theme, dpi, 0.9f);
                }
            }

            // Elevated "今日进度" sub-card at bottom
            if (showDayCard)
            {
                double dayFrac = (now.Hour * 3600 + now.Minute * 60 + now.Second) / 86400.0;
                Rectangle cardR = new Rectangle(body.X, body.Bottom - dayCardH - 1, body.Width, dayCardH);
                DrawSurfaceTile(g, cardR, theme, dpi, false, 8);
                int cPad = Math.Max(8, (int)Math.Round(10 * dpi));
                int barH = Math.Max(4, (int)Math.Round(5 * dpi));
                using (Font fLbl = new Font("Microsoft YaHei UI", Math.Max(9.2f, 10.2f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
                using (Font fPct = new Font("Segoe UI", Math.Max(9.5f, 10.5f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
                using (StringFormat sfL = CreateTypoFormat(StringAlignment.Near, StringAlignment.Near))
                using (StringFormat sfR = CreateTypoFormat(StringAlignment.Far, StringAlignment.Near))
                {
                    Rectangle hdrR = new Rectangle(cardR.X + cPad, cardR.Y + Math.Max(5, (int)(6 * dpi)), cardR.Width - cPad * 2, Math.Max(14, (int)(15 * dpi)));
                    using (Brush lb = new SolidBrush(MutedInk(theme, 175)))
                        g.DrawString("今日进度", fLbl, lb, hdrR, sfL);
                    using (Brush pb = new SolidBrush(ReadableAccent(theme.AccentColor, theme)))
                        g.DrawString(string.Format("{0}%", (int)Math.Round(dayFrac * 100)), fPct, pb, hdrR, sfR);
                }
                Rectangle bgBar = new Rectangle(cardR.X + cPad, cardR.Bottom - barH - Math.Max(6, (int)(7 * dpi)), Math.Max(20, cardR.Width - cPad * 2), barH);
                using (GraphicsPath bp = FenceChromeForm.CreateRoundRectPath(bgBar, barH / 2))
                using (Brush bb = new SolidBrush(SubtleHairline(theme)))
                    g.FillPath(bb, bp);
                int fillW = Math.Max(barH, (int)Math.Round(bgBar.Width * dayFrac));
                using (GraphicsPath fp = FenceChromeForm.CreateRoundRectPath(new Rectangle(bgBar.X, bgBar.Y, Math.Min(bgBar.Width, fillW), barH), barH / 2))
                using (Brush fb = new SolidBrush(theme.AccentColor))
                    g.FillPath(fb, fp);
            }
        }

        private static void DrawPomodoroPanel(Graphics g, WidgetCardData data, Rectangle body, FenceTheme theme, float dpi, WidgetRuntimeState state, DateTime now, bool registerHits)
        {
            int mm = Math.Max(0, state.PomodoroRemainingSec) / 60;
            int ss = Math.Max(0, state.PomodoroRemainingSec) % 60;
            bool running = state.PomodoroRunning;
            string remainStr = string.Format("{0:D2}:{1:D2}", mm, ss);
            string statusStr = running ? (state.PomodoroIsBreak ? "休息中" : "专注中") : (state.PomodoroIsBreak ? "休息暂停" : "准备专注");
            int todayDone = string.Equals(data.PomodoroCompletedDate, now.ToString("yyyy-MM-dd"), StringComparison.Ordinal) ? data.PomodoroCompletedToday : 0;
            double frac = state.PomodoroTotalSec > 0 ? (double)state.PomodoroRemainingSec / state.PomodoroTotalSec : 0.0;
            double clampedFrac = Math.Max(0.0, Math.Min(1.0, frac));
            Color arcColor = state.PomodoroIsBreak ? CalmEmerald : theme.AccentColor;
            Color readableArc = ReadableAccent(arcColor, theme);

            // Layout A: Wide-short strip
            if (body.Width >= (int)Math.Round(136 * dpi) && body.Height < (int)Math.Round(98 * dpi))
            {
                int ringDiam = Math.Max(42, Math.Min(body.Height - 4, (int)Math.Round(70 * dpi)));
                Rectangle ringR = new Rectangle(body.X + Math.Max(2, (int)(4 * dpi)), body.Y + (body.Height - ringDiam) / 2, ringDiam, ringDiam);
                DrawPomodoroArc(g, ringR, clampedFrac, arcColor, theme, dpi, running, state.PomodoroRemainingSec);
                using (Font fRing = new Font("Segoe UI", Math.Max(11f, Math.Min(ringDiam * 0.27f, 18f * dpi)), FontStyle.Bold, GraphicsUnit.Pixel))
                using (Brush nb = new SolidBrush(BodyInk(theme)))
                using (StringFormat sfC = CreateTypoFormat(StringAlignment.Center, StringAlignment.Center))
                    g.DrawString(remainStr, fRing, nb, ringR, sfC);

                int rightX = ringR.Right + Math.Max(8, (int)(10 * dpi));
                int rightW = Math.Max(48, body.Right - rightX);
                int ctrlH = Math.Max(22, (int)Math.Round(24 * dpi));
                int gap = Math.Max(4, (int)(5 * dpi));
                int statH = Math.Max(16, (int)Math.Round(18 * dpi));
                int stackTop = body.Y + Math.Max(0, (body.Height - (statH + gap + ctrlH)) / 2);

                using (Font fSub = new Font("Microsoft YaHei UI", Math.Max(9.5f, 11f * dpi), running ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
                using (Brush sb = new SolidBrush(running ? readableArc : MutedInk(theme, 180)))
                using (StringFormat sfL = CreateTypoFormat(StringAlignment.Near, StringAlignment.Center, true))
                    g.DrawString(running ? ("● " + statusStr) : (todayDone > 0 ? string.Format("{0} · ×{1}", statusStr, todayDone) : statusStr), fSub, sb,
                        new Rectangle(rightX, stackTop, rightW, statH), sfL);

                int resetW = Math.Max(30, Math.Min((int)(44 * dpi), (rightW - gap) * 42 / 100));
                int mainW = Math.Max(32, rightW - gap - resetW);
                Rectangle startBtn = new Rectangle(rightX, stackTop + statH + gap, mainW, ctrlH);
                Rectangle resetBtn = new Rectangle(startBtn.Right + gap, startBtn.Y, resetW, ctrlH);
                if (registerHits) { AddHit(state, startBtn, "pomo_toggle"); AddHit(state, resetBtn, "pomo_reset"); }

                bool iconBtns = rightW < (int)Math.Round(96 * dpi);
                using (Font fCtrl = new Font("Microsoft YaHei UI", Math.Max(9.5f, 11f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
                using (Font fReset = new Font("Microsoft YaHei UI", Math.Max(9.5f, 10.5f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
                {
                    DrawPillButton(g, startBtn, iconBtns ? (running ? "⏸" : "▶") : (running ? "暂停" : "开始"), fCtrl, theme, true, IsHovered(state, "pomo_toggle"), dpi);
                    DrawPillButton(g, resetBtn, iconBtns ? "↺" : "重置", fReset, theme, false, IsHovered(state, "pomo_reset"), dpi);
                }
                return;
            }

            // Layout B: Ultra-mini tile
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
                int ctrlY = body.Bottom - ctrlH - 1;
                int barY = ctrlY - gap - barH - 2;
                Rectangle numRect = new Rectangle(body.X, body.Y, body.Width, Math.Max(18, barY - body.Y - 2));
                using (Font fNum = new Font("Segoe UI", numPx, FontStyle.Bold, GraphicsUnit.Pixel))
                using (Brush nb = new SolidBrush(running ? readableArc : BodyInk(theme)))
                using (StringFormat sfC = CreateTypoFormat(StringAlignment.Center, StringAlignment.Center))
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
                if (registerHits) { AddHit(state, startBtn, "pomo_toggle"); AddHit(state, resetBtn, "pomo_reset"); }
                bool useSymbols = btnW < (int)Math.Round(38 * dpi);
                using (Font fCtrl = new Font("Microsoft YaHei UI", Math.Max(9.5f, 10.5f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    DrawPillButton(g, startBtn, useSymbols ? (running ? "⏸" : "▶") : (running ? "暂停" : "开始"), fCtrl, theme, true, IsHovered(state, "pomo_toggle"), dpi);
                    DrawPillButton(g, resetBtn, useSymbols ? "↺" : "重置", fCtrl, theme, false, IsHovered(state, "pomo_reset"), dpi);
                }
                return;
            }

            // Layout C: Standard / Tall circular Pomodoro ring with proportional hero typography & live focus telemetry!
            int ctrlHStd = Math.Max(24, (int)Math.Round(28 * dpi));
            int bottomPad = Math.Max(2, (int)Math.Round(3 * dpi));
            int presetH = (body.Height >= (int)(135 * dpi) && body.Width >= (int)(122 * dpi)) ? Math.Max(20, (int)Math.Round(23 * dpi)) : 0;
            int ringSpaceH = Math.Max(46, body.Height - ctrlHStd - bottomPad - (presetH > 0 ? presetH + (int)(12 * dpi) : 0) - Math.Max(8, (int)(10 * dpi)));
            int ringDiamStd = Math.Max(46, Math.Min(body.Width - Math.Max(14, (int)(20 * dpi)), ringSpaceH));
            Rectangle ringRStd = new Rectangle(body.X + (body.Width - ringDiamStd) / 2, body.Y + 2, ringDiamStd, ringDiamStd);
            DrawPomodoroArc(g, ringRStd, clampedFrac, arcColor, theme, dpi, running, state.PomodoroRemainingSec);

            bool showRingSub = ringDiamStd >= (int)Math.Round(68 * dpi);
            // Proportional hero countdown font scaled cleanly to the ring diameter (no cramped 27px cap!)
            float numPxStd = Math.Max(14f, Math.Min(ringDiamStd * 0.275f, 54f * dpi));
            using (StringFormat sfM = CreateTypoFormat(StringAlignment.Near, StringAlignment.Near))
            using (Font probe = new Font("Segoe UI", numPxStd, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                float maxInsideW = ringDiamStd * 0.68f;
                float pw = g.MeasureString("88:88", probe, PointF.Empty, sfM).Width;
                if (pw > maxInsideW && pw > 1f)
                    numPxStd = Math.Max(12f, numPxStd * (maxInsideW / pw));
            }
            float subPxStd = Math.Max(9f, Math.Min(13f * dpi, ringDiamStd * 0.088f));

            using (Font fNum = new Font("Segoe UI", numPxStd, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fSub = new Font("Microsoft YaHei UI", subPxStd, running ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
            using (StringFormat sfC = CreateTypoFormat(StringAlignment.Center, StringAlignment.Center, true))
            using (StringFormat sfM = CreateTypoFormat(StringAlignment.Near, StringAlignment.Near))
            {
                RectangleF numRect = showRingSub
                    ? new RectangleF(ringRStd.X, ringRStd.Y + ringDiamStd * 0.23f, ringDiamStd, ringDiamStd * 0.37f)
                    : (RectangleF)ringRStd;
                using (Brush nb = new SolidBrush(BodyInk(theme)))
                    g.DrawString(remainStr, fNum, nb, numRect, sfC);

                if (showRingSub)
                {
                    if (running)
                    {
                        // Distinct LIVE running status pill inside the ring with breathing active dot!
                        int pillH = Math.Max(17, (int)Math.Round(subPxStd * 1.65f));
                        int dotD = Math.Max(5, (int)Math.Round(5.5f * dpi));
                        int txtW = (int)Math.Ceiling(g.MeasureString(statusStr, fSub, PointF.Empty, sfM).Width);
                        int pillW = Math.Min((int)(ringDiamStd * 0.62f), txtW + dotD + Math.Max(18, (int)(20 * dpi)));
                        Rectangle sPill = new Rectangle(ringRStd.X + (ringDiamStd - pillW) / 2, ringRStd.Y + (int)(ringDiamStd * 0.595f), pillW, pillH);
                        bool pulseBright = (state.PomodoroRemainingSec & 1) == 0;
                        using (GraphicsPath sp = FenceChromeForm.CreateRoundRectPath(sPill, pillH / 2))
                        using (Brush sbg = new SolidBrush(Color.FromArgb(IsLightBody(theme) ? (pulseBright ? 34 : 22) : (pulseBright ? 64 : 44), arcColor)))
                            g.FillPath(sbg, sp);

                        int contentW = dotD + Math.Max(4, (int)(5 * dpi)) + txtW;
                        int cx0 = sPill.X + (sPill.Width - contentW) / 2;
                        using (Brush db = new SolidBrush(Color.FromArgb(pulseBright ? 255 : 140, readableArc)))
                            g.FillEllipse(db, cx0, sPill.Y + (sPill.Height - dotD) / 2, dotD, dotD);
                        using (Brush sb = new SolidBrush(readableArc))
                            g.DrawString(statusStr, fSub, sb, new RectangleF(cx0 + dotD + Math.Max(4, (int)(5 * dpi)), sPill.Y, txtW + 4, sPill.Height), sfC);
                    }
                    else
                    {
                        using (Brush sb = new SolidBrush(MutedInk(theme, 165)))
                            g.DrawString(statusStr, fSub, sb,
                                new RectangleF(ringRStd.X + 4, ringRStd.Y + ringDiamStd * 0.59f, ringDiamStd - 8, ringDiamStd * 0.18f), sfC);
                    }

                    if (ringDiamStd >= (int)Math.Round(82 * dpi))
                    {
                        int dotCount = 4;
                        int filled = Math.Min(dotCount, todayDone);
                        int dSz = Math.Max(4, (int)Math.Round(Math.Min(6f * dpi, ringDiamStd * 0.036f)));
                        int dGap = Math.Max(3, (int)Math.Round(dSz * 0.9f));
                        int totW = dotCount * dSz + (dotCount - 1) * dGap;
                        int dx = ringRStd.X + (ringDiamStd - totW) / 2;
                        int dy = ringRStd.Y + (int)(ringDiamStd * 0.795f);
                        for (int di = 0; di < dotCount; di++)
                        {
                            using (Brush db = new SolidBrush(di < filled ? readableArc : SubtleHairline(theme)))
                                g.FillEllipse(db, dx + di * (dSz + dGap), dy, dSz, dSz);
                        }
                    }
                }
            }

            int gapStd = Math.Max(6, (int)(7 * dpi));
            int maxCtrlW = Math.Max(54, body.Width);
            int mainWStd = Math.Min((int)Math.Round(90 * dpi), Math.Max(30, (maxCtrlW - gapStd) * 58 / 100));
            int resetWStd = Math.Min((int)Math.Round(56 * dpi), Math.Max(26, maxCtrlW - gapStd - mainWStd));
            int ctrlTotalW = mainWStd + gapStd + resetWStd;
            int ctrlYStd = body.Bottom - ctrlHStd - bottomPad;
            Rectangle startBtnStd = new Rectangle(body.X + (body.Width - ctrlTotalW) / 2, ctrlYStd, mainWStd, ctrlHStd);
            Rectangle resetBtnStd = new Rectangle(startBtnStd.Right + gapStd, ctrlYStd, resetWStd, ctrlHStd);
            if (registerHits) { AddHit(state, startBtnStd, "pomo_toggle"); AddHit(state, resetBtnStd, "pomo_reset"); }

            bool compactCtrl = mainWStd < (int)Math.Round(46 * dpi);
            using (Font fCtrl = new Font("Microsoft YaHei UI", Math.Max(9.5f, 11.4f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fPreset = new Font("Microsoft YaHei UI", Math.Max(9f, 10.4f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (StringFormat sfC = CreateTypoFormat(StringAlignment.Center, StringAlignment.Center, true))
            {
                DrawPillButton(g, startBtnStd, compactCtrl ? (running ? "⏸" : "▶") : (running ? "暂停计时" : "开始专注"), fCtrl, theme, true, IsHovered(state, "pomo_toggle"), dpi);
                DrawPillButton(g, resetBtnStd, compactCtrl ? "↺" : "重置", fPreset, theme, false, IsHovered(state, "pomo_reset"), dpi);

                if (presetH > 0)
                {
                    int py = ctrlYStd - presetH - Math.Max(6, (int)(7 * dpi));
                    if (running)
                    {
                        // While actively focusing, show calm live estimated finish-time capsule instead of idle presets!
                        DateTime endAt = now.AddSeconds(Math.Max(0, state.PomodoroRemainingSec));
                        string endText = state.PomodoroIsBreak
                            ? string.Format("休息进行中 · 预计 {0:HH:mm} 结束", endAt)
                            : string.Format("专注计时中 · 预计 {0:HH:mm} 结束", endAt);
                        int infoW = Math.Min(body.Width, Math.Max((int)(146 * dpi), (int)(body.Width * 0.78f)));
                        Rectangle infoR = new Rectangle(body.X + (body.Width - infoW) / 2, py, infoW, presetH);
                        DrawSurfaceTile(g, infoR, theme, dpi, false, presetH / 2);
                        using (Brush ib = new SolidBrush(readableArc))
                            g.DrawString(endText, fPreset, ib, infoR, sfC);
                    }
                    else
                    {
                        int pw = Math.Max(34, Math.Min((body.Width - gapStd * 2) / 3, (int)(58 * dpi)));
                        int pTotal = pw * 3 + gapStd * 2;
                        int px = body.X + (body.Width - pTotal) / 2;
                        Rectangle p25 = new Rectangle(px, py, pw, presetH);
                        Rectangle p5 = new Rectangle(p25.Right + gapStd, py, pw, presetH);
                        Rectangle p15 = new Rectangle(p5.Right + gapStd, py, pw, presetH);
                        if (registerHits)
                        {
                            AddHit(state, p25, "pomo_preset", "25");
                            AddHit(state, p5, "pomo_preset", "5");
                            AddHit(state, p15, "pomo_preset", "15");
                        }
                        bool shortPreset = pw < (int)Math.Round(46 * dpi);
                        int curMins = state.PomodoroTotalSec / 60;
                        DrawPillButton(g, p25, shortPreset ? "25m" : "25分", fPreset, theme, curMins == 25, IsHovered(state, "pomo_preset", "25"), dpi);
                        DrawPillButton(g, p5, shortPreset ? "5m" : "5分", fPreset, theme, curMins == 5, IsHovered(state, "pomo_preset", "5"), dpi);
                        DrawPillButton(g, p15, shortPreset ? "15m" : "15分", fPreset, theme, curMins == 15, IsHovered(state, "pomo_preset", "15"), dpi);
                    }
                }
            }
        }

        private static void DrawPomodoroArc(Graphics g, Rectangle ringR, double frac, Color arcColor, FenceTheme theme, float dpi, bool running = false, int remainSec = 0)
        {
            float baseStroke = Math.Max(4f, Math.Min(6.5f * dpi, ringR.Width * 0.068f));
            float stroke = running ? baseStroke * 1.15f : baseStroke;
            int pad = (int)Math.Ceiling(stroke) + (running ? Math.Max(3, (int)(4 * dpi)) : 1);
            Rectangle insetR = Rectangle.Inflate(ringR, -pad, -pad);
            if (insetR.Width <= 10 || insetR.Height <= 10) return;

            float cx = insetR.X + insetR.Width / 2f;
            float cy = insetR.Y + insetR.Height / 2f;
            float radius = insetR.Width / 2f;
            float clampedFrac = (float)Math.Max(0.0, Math.Min(1.0, frac));
            float sweep = clampedFrac * 360.0f;

            // When running: soft tinted inner atmosphere + outer breathing glow + precision 60-tick inner dial!
            if (running)
            {
                bool pulseBright = (remainSec & 1) == 0;
                using (Brush tintFill = new SolidBrush(Color.FromArgb(IsLightBody(theme) ? 14 : 24, arcColor)))
                    g.FillEllipse(tintFill, insetR);

                using (Pen haloPen = new Pen(Color.FromArgb(pulseBright ? 58 : 32, arcColor), stroke + Math.Max(4f, 5f * dpi)))
                    g.DrawEllipse(haloPen, insetR);

                // Subtle 60-tick chronometer inner rim when ring is large enough
                if (insetR.Width >= (int)Math.Round(96 * dpi))
                {
                    int tickCount = 60;
                    int activeTicks = (int)Math.Round(tickCount * clampedFrac);
                    float rOut = radius - stroke * 0.85f - 2f * dpi;
                    float rInShort = rOut - Math.Max(2.2f, 2.5f * dpi);
                    float rInMajor = rOut - Math.Max(4.2f, 4.8f * dpi);
                    using (Pen pAct = new Pen(Color.FromArgb(145, arcColor), Math.Max(1.1f, 1.2f * dpi)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    using (Pen pIdle = new Pen(Color.FromArgb(IsLightBody(theme) ? 28 : 38, BodyInk(theme)), 1f))
                    {
                        for (int i = 0; i < tickCount; i++)
                        {
                            double rad = (-90.0 + i * 6.0) * Math.PI / 180.0;
                            float cos = (float)Math.Cos(rad);
                            float sin = (float)Math.Sin(rad);
                            float rIn = (i % 5 == 0) ? rInMajor : rInShort;
                            Pen p = i < activeTicks ? pAct : pIdle;
                            g.DrawLine(p, cx + cos * rIn, cy + sin * rIn, cx + cos * rOut, cy + sin * rOut);
                        }
                    }
                }
            }

            using (Pen trackPen = new Pen(SubtleHairline(theme), baseStroke))
                g.DrawEllipse(trackPen, insetR);

            if (sweep > 0.5f)
            {
                Color activeStrokeCol = running ? arcColor : Color.FromArgb(198, arcColor);
                using (Pen arcPen = new Pen(activeStrokeCol, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawArc(arcPen, insetR, -90f, sweep);

                // Glowing leading tip orb when actively running!
                if (running)
                {
                    double tipRad = (-90.0 + sweep) * Math.PI / 180.0;
                    float tx = cx + (float)Math.Cos(tipRad) * radius;
                    float ty = cy + (float)Math.Sin(tipRad) * radius;
                    float glowR = stroke * 1.15f;
                    float orbR = stroke * 0.62f;
                    using (Brush gb = new SolidBrush(Color.FromArgb(95, arcColor)))
                        g.FillEllipse(gb, tx - glowR, ty - glowR, glowR * 2f, glowR * 2f);
                    using (Brush ob = new SolidBrush(Color.White))
                        g.FillEllipse(ob, tx - orbR, ty - orbR, orbR * 2f, orbR * 2f);
                    using (Pen op = new Pen(arcColor, Math.Max(1.5f, 1.8f * dpi)))
                        g.DrawEllipse(op, tx - orbR, ty - orbR, orbR * 2f, orbR * 2f);
                }
            }
        }

        // ==================== 5. COUNTDOWN WIDGET (FULL-SIZE RESPONSIVE HERO) ====================
        public static int ComputeCountdownDays(string targetDate, DateTime today)
        {
            DateTime parsed;
            if (!DateTime.TryParse(targetDate, out parsed)) return 0;
            return (parsed.Date - today.Date).Days;
        }

        private static string PickFittingDateLabel(Graphics g, DateTime parsed, bool hasParsed, string raw, Font font, int maxWidthPx, StringFormat sfMeasure)
        {
            if (!hasParsed) return raw ?? "";
            string full = string.Format("{0} · 周{1}", parsed.ToString("yyyy-MM-dd"), WeekHeaders[(int)parsed.DayOfWeek]);
            if (g.MeasureString(full, font, PointF.Empty, sfMeasure).Width <= maxWidthPx) return full;
            string iso = parsed.ToString("yyyy-MM-dd");
            if (g.MeasureString(iso, font, PointF.Empty, sfMeasure).Width <= maxWidthPx) return iso;
            string shortYmd = parsed.ToString("yy/MM/dd");
            if (g.MeasureString(shortYmd, font, PointF.Empty, sfMeasure).Width <= maxWidthPx) return shortYmd;
            return parsed.ToString("MM/dd");
        }

        private static void DrawCountdown(Graphics g, WidgetCardData data, Rectangle area, FenceTheme theme, float dpi, WidgetRuntimeState state)
        {
            DateTime today = DateTime.Today;
            state.LastObservedDate = today;

            bool ultraNarrow = area.Width < (int)Math.Round(114 * dpi);
            bool compactW = area.Width < (int)Math.Round(176 * dpi);
            bool shortH = area.Height < (int)Math.Round(118 * dpi);

            // Ultra-compact mini tile fallback
            if (ultraNarrow || (compactW && shortH))
            {
                if (data.CountdownItems.Count == 0)
                {
                    AddHit(state, area, "cd_add");
                    using (Font fEmpty = new Font("Microsoft YaHei UI", Math.Max(9.5f, 10.5f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
                    using (Brush eb = new SolidBrush(MutedInk(theme, 150)))
                    using (StringFormat sf = CreateTypoFormat(StringAlignment.Center, StringAlignment.Center))
                        g.DrawString("+ 倒数日", fEmpty, eb, area, sf);
                    return;
                }
                var hItem = data.CountdownItems[0];
                int hDays = ComputeCountdownDays(hItem.TargetDate, today);
                AddHit(state, area, "cd_edit", hItem.Id);
                DrawSurfaceTile(g, area, theme, dpi, IsHovered(state, "cd_edit", hItem.Id), 7);
                Color bCol = ReadableAccent(hDays == 0 ? CalmEmerald : (hDays > 0 ? theme.AccentColor : MutedInk(theme, 155)), theme);
                string nTxt = hDays == 0 ? "今天" : (Math.Abs(hDays) + (hDays > 0 ? " 天" : " 天前"));
                DateTime parsedMini;
                bool okMini = DateTime.TryParse(hItem.TargetDate, out parsedMini);
                int padU = Math.Max(5, (int)(6 * dpi));
                int innerW = Math.Max(16, area.Width - padU * 2);
                int topHMini = Math.Max(15, (int)(17 * dpi));
                int botHMini = Math.Max(13, (int)(15 * dpi));
                Rectangle numR = new Rectangle(area.X + padU, area.Y + padU + topHMini, innerW, Math.Max(18, area.Height - topHMini - botHMini - padU * 2));
                float nPx = Math.Max(12f, Math.Min(numR.Height * 0.62f, 22f * dpi));
                using (Font fT = new Font("Microsoft YaHei UI", Math.Max(9.2f, 10.5f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
                using (Font fN = new Font("Segoe UI", nPx, FontStyle.Bold, GraphicsUnit.Pixel))
                using (Font fS = new Font("Microsoft YaHei UI", Math.Max(8.5f, 9.6f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
                using (StringFormat sfC = CreateTypoFormat(StringAlignment.Center, StringAlignment.Center, true))
                using (StringFormat sfM = CreateTypoFormat(StringAlignment.Near, StringAlignment.Near))
                {
                    string dateMini = PickFittingDateLabel(g, parsedMini, okMini, hItem.TargetDate, fS, innerW, sfM);
                    using (Brush tb = new SolidBrush(BodyInk(theme)))
                        g.DrawString(hItem.Title, fT, tb, new Rectangle(area.X + padU, area.Y + padU, innerW, topHMini), sfC);
                    using (Brush nb = new SolidBrush(bCol))
                        g.DrawString(nTxt, fN, nb, numR, sfC);
                    using (Brush sb = new SolidBrush(MutedInk(theme, 155)))
                        g.DrawString(dateMini, fS, sb, new Rectangle(area.X + padU, area.Bottom - botHMini - padU, innerW, botHMini), sfC);
                }
                return;
            }

            int topH = Math.Max(21, (int)Math.Round(24 * dpi));
            bool tightTop = area.Width < (int)Math.Round(152 * dpi);
            int addW = tightTop ? Math.Max(28, (int)Math.Round(32 * dpi)) : Math.Max(48, (int)Math.Round(56 * dpi));
            Rectangle addBtn = new Rectangle(area.Right - addW, area.Y, addW, topH);
            AddHit(state, addBtn, "cd_add");

            using (Font fBtn = new Font("Microsoft YaHei UI", Math.Max(9.8f, 11.2f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fMeta = new Font("Microsoft YaHei UI", Math.Max(9.5f, 10.8f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (StringFormat sfL = CreateTypoFormat(StringAlignment.Near, StringAlignment.Center, true))
            {
                DrawPillButton(g, addBtn, tightTop ? "+" : "+ 添加", fBtn, theme, true, IsHovered(state, "cd_add"), dpi);
                DrawGlassText(g, compactW ? string.Format("{0} 项", data.CountdownItems.Count) : string.Format("共 {0} 个倒数日", data.CountdownItems.Count),
                    fMeta, MutedInk(theme, 200), new RectangleF(area.X, area.Y, Math.Max(20, addBtn.Left - area.X - 6), topH), sfL, theme, dpi, 0.9f);
            }

            int topGap = Math.Max(5, (int)(7 * dpi));
            Rectangle body = new Rectangle(area.X, area.Y + topH + topGap, area.Width, Math.Max(20, area.Height - topH - topGap));
            if (data.CountdownItems.Count == 0)
            {
                using (Font fEmpty = new Font("Microsoft YaHei UI", Math.Max(10.5f, 12f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
                using (Brush eb = new SolidBrush(MutedInk(theme, 138)))
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString("暂无倒数日\r\n点击右上角「+ 添加」记录重要日期", fEmpty, eb, body, sf);
                return;
            }

            // Wide Master-Detail Split Layout on large external monitors (>= 430x150 DIP):
            // Left Spotlight Hero (~44% width, full height) + Right Multi-Card Upcoming Grid (~56% width)!
            if (body.Width >= (int)Math.Round(430 * dpi) && body.Height >= (int)Math.Round(150 * dpi))
            {
                state.LastLayoutMode = "cd_split";
                DrawCountdownWideSplit(g, data, body, theme, dpi, state, today);
                return;
            }
            state.LastLayoutMode = "cd_stacked";

            // Responsive Hero Primary Countdown Card (adapts cleanly across narrow, medium, and wide windows!)
            var hero = data.CountdownItems[0];
            int heroDays = ComputeCountdownDays(hero.TargetDate, today);
            bool hasMore = data.CountdownItems.Count > 1 && body.Height >= (int)Math.Round(114 * dpi);
            int heroH = hasMore ? Math.Min((int)Math.Round(body.Height * 0.52), Math.Max((int)(66 * dpi), (int)(92 * dpi))) : body.Height;
            Rectangle heroR = new Rectangle(body.X, body.Y, body.Width, heroH);
            AddHit(state, heroR, "cd_edit", hero.Id);

            bool heroHov = IsHovered(state, "cd_edit", hero.Id) || IsHovered(state, "cd_del", hero.Id);
            DrawSurfaceTile(g, heroR, theme, dpi, heroHov, 9);

            Color badgeRaw = heroDays == 0 ? CalmEmerald : (heroDays > 0 ? theme.AccentColor : MutedInk(theme, 155));
            Color badgeColor = heroDays >= 0 ? ReadableAccent(badgeRaw, theme) : MutedInk(theme, 165);

            // Sleek left accent bar along hero card
            int accentBarW = Math.Max(3, (int)Math.Round(3.5f * dpi));
            int accentBarPad = Math.Max(8, (int)Math.Round(10 * dpi));
            if (heroR.Height > accentBarPad * 2 + 8)
            {
                Rectangle abR = new Rectangle(heroR.X + Math.Max(4, (int)(5 * dpi)), heroR.Y + accentBarPad, accentBarW, heroR.Height - accentBarPad * 2);
                using (GraphicsPath ap = FenceChromeForm.CreateRoundRectPath(abR, accentBarW / 2))
                using (Brush ab = new SolidBrush(badgeColor))
                    g.FillPath(ab, ap);
            }

            int delSz = Math.Max(18, (int)(20 * dpi));
            Rectangle heroDel = new Rectangle(heroR.Right - delSz - 4, heroR.Y + 4, delSz, delSz);
            AddHit(state, heroDel, "cd_del", hero.Id);

            string badgeTxt = heroDays == 0 ? "就是今天" : (heroDays > 0 ? "距离还有" : "已经过去");
            string shortBadgeTxt = heroDays == 0 ? "今天" : (heroDays > 0 ? "还有" : "已过");
            string numTxt = heroDays == 0 ? "今" : Math.Abs(heroDays).ToString();
            string unitTxt = "天";

            DateTime heroParsed;
            bool heroDateOk = DateTime.TryParse(hero.TargetDate, out heroParsed);

            int padL = Math.Max(12, (int)Math.Round(14 * dpi));
            int padR = Math.Max(10, (int)Math.Round(12 * dpi));
            float heroWDip = heroR.Width / Math.Max(1f, dpi);
            float heroHDip = heroR.Height / Math.Max(1f, dpi);

            using (Font fTag = new Font("Microsoft YaHei UI", Math.Max(8.6f, 9.6f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fTitle = new Font("Microsoft YaHei UI", Math.Max(11.5f, (heroWDip < 210f ? 12.8f : 14f) * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fDate = new Font("Microsoft YaHei UI", Math.Max(9.5f, 10.8f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (Font fUnit = new Font("Microsoft YaHei UI", Math.Max(10f, 11.5f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (StringFormat sfL = CreateTypoFormat(StringAlignment.Near, StringAlignment.Center, true))
            using (StringFormat sfC = CreateTypoFormat(StringAlignment.Center, StringAlignment.Center))
            using (StringFormat sfM = CreateTypoFormat(StringAlignment.Near, StringAlignment.Near))
            {
                if (heroWDip >= 238f && heroHDip >= 68f)
                {
                    // REGIME A: Wide Hero (spacious 2-column layout using EXACT measured right-number width!)
                    float heroNumPx = Math.Max(20f, Math.Min(36f * dpi, heroH * 0.44f));
                    int maxRightW = (int)Math.Round(heroR.Width * 0.38f);
                    using (Font probe = new Font("Segoe UI", heroNumPx, FontStyle.Bold, GraphicsUnit.Pixel))
                    {
                        float pw = g.MeasureString(numTxt, probe, PointF.Empty, sfM).Width + g.MeasureString(unitTxt, fUnit, PointF.Empty, sfM).Width + Math.Max(6, (int)(8 * dpi));
                        if (pw > maxRightW && pw > 1f)
                            heroNumPx = Math.Max(16f, heroNumPx * (maxRightW / pw));
                    }

                    using (Font fNum = new Font("Segoe UI", heroNumPx, FontStyle.Bold, GraphicsUnit.Pixel))
                    {
                        SizeF numSz = g.MeasureString(numTxt, fNum, PointF.Empty, sfM);
                        SizeF unitSz = g.MeasureString(unitTxt, fUnit, PointF.Empty, sfM);
                        float unitGap = Math.Max(2f, 3f * dpi);
                        int actualRightW = (int)Math.Ceiling(numSz.Width + unitGap + unitSz.Width);
                        int colGap = Math.Max(8, (int)(10 * dpi));
                        int leftColW = Math.Max(72, heroR.Width - padL - padR - actualRightW - colGap);

                        int tagH = Math.Max(16, (int)Math.Round(18 * dpi));
                        int titleH = Math.Max(19, (int)Math.Round(22 * dpi));
                        int dateH = Math.Max(15, (int)Math.Round(17 * dpi));
                        int stackH = tagH + 4 + titleH + 3 + dateH;
                        int sy = heroR.Y + Math.Max(5, (heroH - stackH) / 2);

                        int tagW = Math.Min(leftColW, (int)Math.Ceiling(g.MeasureString(badgeTxt, fTag, PointF.Empty, sfM).Width) + Math.Max(12, (int)(14 * dpi)));
                        Rectangle tagR = new Rectangle(heroR.X + padL, sy, tagW, tagH);
                        using (GraphicsPath bp = FenceChromeForm.CreateRoundRectPath(tagR, tagH / 2))
                        using (Brush bb = new SolidBrush(Color.FromArgb(IsLightBody(theme) ? 26 : 48, badgeRaw)))
                            g.FillPath(bb, bp);
                        using (Brush bfg = new SolidBrush(badgeColor))
                            g.DrawString(badgeTxt, fTag, bfg, tagR, sfC);

                        Rectangle titleR = new Rectangle(heroR.X + padL, tagR.Bottom + 4, leftColW, titleH);
                        using (Brush tb = new SolidBrush(BodyInk(theme)))
                            g.DrawString(hero.Title, fTitle, tb, titleR, sfL);

                        string dateLabel = PickFittingDateLabel(g, heroParsed, heroDateOk, hero.TargetDate, fDate, leftColW, sfM);
                        Rectangle dateR = new Rectangle(heroR.X + padL, titleR.Bottom + 3, leftColW, dateH);
                        using (Brush db = new SolidBrush(MutedInk(theme, 160)))
                            g.DrawString(dateLabel, fDate, db, dateR, sfL);

                        float numRightEdge = heroR.Right - padR - unitSz.Width - unitGap;
                        float numX = Math.Max(heroR.X + padL + leftColW + 4, numRightEdge - numSz.Width);
                        float numY = heroR.Y + (heroH - numSz.Height) / 2f;
                        using (Brush nb = new SolidBrush(badgeColor))
                            g.DrawString(numTxt, fNum, nb, numX, numY, sfM);
                        using (Brush ub = new SolidBrush(MutedInk(theme, 175)))
                            g.DrawString(unitTxt, fUnit, ub, numX + numSz.Width + unitGap, numY + numSz.Height - unitSz.Height - Math.Max(2f, 3f * dpi), sfM);
                    }
                }
                else if (heroHDip >= 78f)
                {
                    // REGIME B: Medium / Narrow Full-Width Stacked Hero (ZERO title or date truncation!)
                    int fullW = Math.Max(40, heroR.Width - padL - padR);
                    int row1H = Math.Max(18, (int)Math.Round(21 * dpi));
                    int row3H = Math.Max(15, (int)Math.Round(17 * dpi));
                    float heroNumPx = Math.Max(19f, Math.Min(30f * dpi, (heroH - row1H - row3H - (int)(18 * dpi)) * 0.78f));

                    using (Font fNum = new Font("Segoe UI", heroNumPx, FontStyle.Bold, GraphicsUnit.Pixel))
                    {
                        SizeF numSz = g.MeasureString(numTxt, fNum, PointF.Empty, sfM);
                        SizeF unitSz = g.MeasureString(unitTxt, fUnit, PointF.Empty, sfM);
                        int row2H = Math.Max(22, (int)Math.Ceiling(numSz.Height));
                        int gap12 = Math.Max(2, (int)(3 * dpi));
                        int gap23 = Math.Max(2, (int)(3 * dpi));
                        int stackH = row1H + gap12 + row2H + gap23 + row3H;
                        int sy = heroR.Y + Math.Max(5, (heroH - stackH) / 2);

                        // Row 1: Full-width bold Title + optional compact status pill on the right ONLY if it leaves full room for Title!
                        int pillH = Math.Max(16, (int)Math.Round(17 * dpi));
                        int pillW = (int)Math.Ceiling(g.MeasureString(shortBadgeTxt, fTag, PointF.Empty, sfM).Width) + Math.Max(10, (int)(12 * dpi));
                        float titleNeedW = g.MeasureString(hero.Title, fTitle, PointF.Empty, sfM).Width;
                        int hoverDelReserve = heroHov ? (delSz + 4) : 0;
                        bool showTopPill = (titleNeedW + pillW + hoverDelReserve + 8) <= fullW;

                        int titleW = showTopPill ? Math.Max(36, fullW - pillW - hoverDelReserve - 6) : Math.Max(36, fullW - hoverDelReserve);
                        Rectangle titleR = new Rectangle(heroR.X + padL, sy, titleW, row1H);
                        using (Brush tb = new SolidBrush(BodyInk(theme)))
                            g.DrawString(hero.Title, fTitle, tb, titleR, sfL);

                        if (showTopPill)
                        {
                            Rectangle pillR = new Rectangle(heroR.Right - padR - hoverDelReserve - pillW, sy + (row1H - pillH) / 2, pillW, pillH);
                            using (GraphicsPath bp = FenceChromeForm.CreateRoundRectPath(pillR, pillH / 2))
                            using (Brush bb = new SolidBrush(Color.FromArgb(IsLightBody(theme) ? 26 : 48, badgeRaw)))
                                g.FillPath(bb, bp);
                            using (Brush bfg = new SolidBrush(badgeColor))
                                g.DrawString(shortBadgeTxt, fTag, bfg, pillR, sfC);
                        }

                        // Row 2: Prominent accent days figure (with inline "还有"/"已过" prefix if top pill wasn't shown!)
                        int r2Y = titleR.Bottom + gap12;
                        float curX = heroR.X + padL;
                        float unitGap = Math.Max(2f, 3f * dpi);
                        if (!showTopPill && heroDays != 0)
                        {
                            SizeF preSz = g.MeasureString(shortBadgeTxt, fUnit, PointF.Empty, sfM);
                            using (Brush pb = new SolidBrush(MutedInk(theme, 168)))
                                g.DrawString(shortBadgeTxt, fUnit, pb, curX, r2Y + numSz.Height - preSz.Height - Math.Max(2f, 3f * dpi), sfM);
                            curX += preSz.Width + Math.Max(4f, 5f * dpi);
                        }
                        using (Brush nb = new SolidBrush(badgeColor))
                            g.DrawString(numTxt, fNum, nb, curX, r2Y, sfM);
                        using (Brush ub = new SolidBrush(MutedInk(theme, 175)))
                            g.DrawString(unitTxt, fUnit, ub, curX + numSz.Width + unitGap, r2Y + numSz.Height - unitSz.Height - Math.Max(2f, 3f * dpi), sfM);

                        // Row 3: Full-width target date (zero truncation!)
                        string dateLabel = PickFittingDateLabel(g, heroParsed, heroDateOk, hero.TargetDate, fDate, fullW, sfM);
                        Rectangle dateR = new Rectangle(heroR.X + padL, r2Y + row2H + gap23, fullW, row3H);
                        using (Brush db = new SolidBrush(MutedInk(theme, 160)))
                            g.DrawString(dateLabel, fDate, db, dateR, sfL);
                    }
                }
                else
                {
                    // REGIME C: Short Compact Hero (2-row inline layout: Full Title top | Date left + Days badge right)
                    int fullW = Math.Max(40, heroR.Width - padL - padR);
                    int r1H = Math.Max(18, (int)Math.Round(21 * dpi));
                    int r2H = Math.Max(19, (int)Math.Round(22 * dpi));
                    int sy = heroR.Y + Math.Max(4, (heroH - (r1H + r2H + 4)) / 2);

                    int titleW = heroHov ? Math.Max(30, fullW - delSz - 4) : fullW;
                    Rectangle titleR = new Rectangle(heroR.X + padL, sy, titleW, r1H);
                    using (Brush tb = new SolidBrush(BodyInk(theme)))
                        g.DrawString(hero.Title, fTitle, tb, titleR, sfL);

                    string daysPillTxt = heroDays == 0 ? "就是今天" : (heroDays > 0 ? ("还有 " + heroDays + " 天") : ("已过 " + (-heroDays) + " 天"));
                    int pW = (int)Math.Ceiling(g.MeasureString(daysPillTxt, fTag, PointF.Empty, sfM).Width) + Math.Max(12, (int)(14 * dpi));
                    if (pW > fullW * 0.55f)
                    {
                        daysPillTxt = heroDays == 0 ? "今天" : (Math.Abs(heroDays) + "天");
                        pW = (int)Math.Ceiling(g.MeasureString(daysPillTxt, fTag, PointF.Empty, sfM).Width) + Math.Max(10, (int)(12 * dpi));
                    }
                    int pH = Math.Max(17, (int)Math.Round(19 * dpi));
                    Rectangle pR = new Rectangle(heroR.Right - padR - pW, titleR.Bottom + 4 + (r2H - pH) / 2, pW, pH);
                    using (GraphicsPath bp = FenceChromeForm.CreateRoundRectPath(pR, pH / 2))
                    using (Brush bb = new SolidBrush(Color.FromArgb(IsLightBody(theme) ? 26 : 48, badgeRaw)))
                        g.FillPath(bb, bp);
                    using (Brush bfg = new SolidBrush(badgeColor))
                        g.DrawString(daysPillTxt, fTag, bfg, pR, sfC);

                    int dateMaxW = Math.Max(36, pR.Left - (heroR.X + padL) - 6);
                    string dateLabel = PickFittingDateLabel(g, heroParsed, heroDateOk, hero.TargetDate, fDate, dateMaxW, sfM);
                    Rectangle dateR = new Rectangle(heroR.X + padL, titleR.Bottom + 4, dateMaxW, r2H);
                    using (Brush db = new SolidBrush(MutedInk(theme, 160)))
                        g.DrawString(dateLabel, fDate, db, dateR, sfL);
                }

                if (heroHov)
                {
                    using (Brush xb = new SolidBrush(IsHovered(state, "cd_del", hero.Id) ? UrgentCoral : MutedInk(theme, 160)))
                        g.DrawString("×", fTitle, xb, heroDel, sfC);
                }
            }

            if (!hasMore) return;

            int listGap = Math.Max(6, (int)(7 * dpi));
            Rectangle listR = new Rectangle(body.X, heroR.Bottom + listGap, body.Width, Math.Max(16, body.Bottom - heroR.Bottom - listGap));
            int itemH = Math.Max(26, (int)(30 * dpi));
            int itemGap = Math.Max(4, (int)(5 * dpi));
            int totalH = (data.CountdownItems.Count - 1) * (itemH + itemGap) - itemGap;
            state.MaxScrollPx = Math.Max(0, totalH - listR.Height);
            state.ScrollOffsetPx = Math.Max(0, Math.Min(state.MaxScrollPx, state.ScrollOffsetPx));

            GraphicsState saved = g.Save();
            g.SetClip(listR, CombineMode.Intersect);
            try
            {
                int y = listR.Y - state.ScrollOffsetPx;
                int rightScrollPad = state.MaxScrollPx > 0 ? Math.Max(5, (int)(6 * dpi)) : 0;
                int rowW = Math.Max(20, listR.Width - rightScrollPad);
                bool compactSecondary = rowW < (int)Math.Round(195 * dpi);
                using (Font fRow = new Font("Microsoft YaHei UI", Math.Max(10.2f, 11.6f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
                using (Font fDays = new Font("Microsoft YaHei UI", Math.Max(9.2f, 10.4f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
                using (StringFormat sfL = CreateTypoFormat(StringAlignment.Near, StringAlignment.Center, true))
                using (StringFormat sfC = CreateTypoFormat(StringAlignment.Center, StringAlignment.Center))
                using (StringFormat sfM = CreateTypoFormat(StringAlignment.Near, StringAlignment.Near))
                {
                    for (int i = 1; i < data.CountdownItems.Count; i++)
                    {
                        var it = data.CountdownItems[i];
                        Rectangle r = new Rectangle(listR.X, y, rowW, itemH);
                        y += itemH + itemGap;
                        if (r.Bottom < listR.Top || r.Top > listR.Bottom) continue;

                        bool hov = IsHovered(state, "cd_promote", it.Id) || IsHovered(state, "cd_del", it.Id);
                        DrawSurfaceTile(g, r, theme, dpi, hov, 7);

                        Rectangle dBtn = new Rectangle(r.Right - delSz - 4, r.Y + (itemH - delSz) / 2, delSz, delSz);
                        AddHit(state, Rectangle.Intersect(r, listR), "cd_promote", it.Id);
                        AddHit(state, Rectangle.Intersect(dBtn, listR), "cd_del", it.Id);

                        int days = ComputeCountdownDays(it.TargetDate, today);
                        string dText = days == 0
                            ? "今天"
                            : (compactSecondary
                                ? (days > 0 ? (days + "天") : ("过" + (-days) + "天"))
                                : (days > 0 ? ("剩 " + days + " 天") : ("过 " + (-days) + " 天")));
                        Color pillRaw = days == 0 ? CalmEmerald : (days > 0 ? theme.AccentColor : MutedInk(theme, 155));
                        Color pillFg = days >= 0 ? ReadableAccent(pillRaw, theme) : MutedInk(theme, 170);
                        int pillW = Math.Max(36, (int)Math.Ceiling(g.MeasureString(dText, fDays, PointF.Empty, sfM).Width) + Math.Max(12, (int)(14 * dpi)));
                        int pillH = Math.Max(18, (int)(19 * dpi));
                        int pillRight = hov ? (dBtn.Left - 4) : (r.Right - Math.Max(8, (int)(9 * dpi)));
                        Rectangle pillR = new Rectangle(pillRight - pillW, r.Y + (itemH - pillH) / 2, pillW, pillH);

                        using (GraphicsPath pp = FenceChromeForm.CreateRoundRectPath(pillR, pillH / 2))
                        using (Brush pb = new SolidBrush(Color.FromArgb(IsLightBody(theme) ? 24 : 52, pillRaw)))
                            g.FillPath(pb, pp);
                        using (Brush db = new SolidBrush(pillFg))
                            g.DrawString(dText, fDays, db, pillR, sfC);

                        int tx = r.X + Math.Max(8, (int)(10 * dpi));
                        int tw = Math.Max(16, pillR.Left - tx - 6);
                        using (Brush tb = new SolidBrush(BodyInk(theme)))
                            g.DrawString(it.Title, fRow, tb, new Rectangle(tx, r.Y, tw, itemH), sfL);

                        if (hov)
                        {
                            using (Brush xb = new SolidBrush(IsHovered(state, "cd_del", it.Id) ? UrgentCoral : MutedInk(theme, 160)))
                                g.DrawString("×", fDays, xb, dBtn, sfC);
                        }
                    }
                }
                DrawThinScrollbar(g, listR, state.ScrollOffsetPx, state.MaxScrollPx, theme, dpi);
            }
            finally { g.Restore(saved); }
        }

        private static string FormatCountdownTimeframeHint(int days)
        {
            if (days == 0) return "就在今天";
            int abs = Math.Abs(days);
            if (abs == 1) return days > 0 ? "明天" : "昨天";
            if (abs < 7) return days > 0 ? "本周临近" : "几天前";
            int weeks = (int)Math.Round(abs / 7.0);
            if (abs < 60) return string.Format("约 {0} 周{1}", Math.Max(1, weeks), days > 0 ? "后" : "前");
            double months = abs / 30.4;
            if (abs < 365) return string.Format("约 {0:F1} 个月{1}", months, days > 0 ? "后" : "前");
            return string.Format("约 {0:F1} 年{1}", abs / 365.0, days > 0 ? "后" : "前");
        }

        private static void DrawCountdownWideSplit(Graphics g, WidgetCardData data, Rectangle body, FenceTheme theme, float dpi, WidgetRuntimeState state, DateTime today)
        {
            int splitGap = Math.Max(10, (int)Math.Round(12 * dpi));
            int heroW = (int)Math.Round((body.Width - splitGap) * 0.43f);
            Rectangle heroR = new Rectangle(body.X, body.Y, heroW, body.Height);
            Rectangle rightR = new Rectangle(heroR.Right + splitGap, body.Y, Math.Max(120, body.Right - (heroR.Right + splitGap)), body.Height);

            var hero = data.CountdownItems[0];
            int heroDays = ComputeCountdownDays(hero.TargetDate, today);
            AddHit(state, heroR, "cd_edit", hero.Id);
            bool heroHov = IsHovered(state, "cd_edit", hero.Id) || IsHovered(state, "cd_del", hero.Id);
            DrawSurfaceTile(g, heroR, theme, dpi, heroHov, 9);

            Color badgeRaw = heroDays == 0 ? CalmEmerald : (heroDays > 0 ? theme.AccentColor : MutedInk(theme, 155));
            Color badgeColor = heroDays >= 0 ? ReadableAccent(badgeRaw, theme) : MutedInk(theme, 165);

            // Sleek top accent bar along spotlight hero card
            int barH = Math.Max(3, (int)Math.Round(3.5f * dpi));
            Rectangle topBar = new Rectangle(heroR.X + Math.Max(10, (int)(12 * dpi)), heroR.Y + 2, Math.Max(20, heroR.Width - Math.Max(20, (int)(24 * dpi))), barH);
            using (GraphicsPath ap = FenceChromeForm.CreateRoundRectPath(topBar, barH / 2))
            using (Brush ab = new SolidBrush(badgeColor))
                g.FillPath(ab, ap);

            int delSz = Math.Max(18, (int)(20 * dpi));
            Rectangle heroDel = new Rectangle(heroR.Right - delSz - 6, heroR.Y + 6, delSz, delSz);
            AddHit(state, heroDel, "cd_del", hero.Id);

            int pad = Math.Max(14, (int)Math.Round(16 * dpi));
            int innerW = Math.Max(60, heroR.Width - pad * 2);
            DateTime heroParsed;
            bool heroDateOk = DateTime.TryParse(hero.TargetDate, out heroParsed);
            string badgeTxt = heroDays == 0 ? "就是今天" : (heroDays > 0 ? "距离还有" : "已经过去");
            string numTxt = heroDays == 0 ? "今" : Math.Abs(heroDays).ToString();
            string unitTxt = "天";
            string hintTxt = FormatCountdownTimeframeHint(heroDays);
            float heroNumPx = Math.Max(28f, Math.Min(48f * dpi, Math.Min(heroR.Height * 0.28f, innerW * 0.34f)));

            using (Font fTag = new Font("Microsoft YaHei UI", Math.Max(9.5f, 10.4f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fTitle = new Font("Microsoft YaHei UI", Math.Max(13f, 15f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fNum = new Font("Segoe UI", heroNumPx, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fUnit = new Font("Microsoft YaHei UI", Math.Max(11.5f, 13f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (Font fDate = new Font("Microsoft YaHei UI", Math.Max(10.5f, 11.6f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (StringFormat sfL = CreateTypoFormat(StringAlignment.Near, StringAlignment.Center, true))
            using (StringFormat sfC = CreateTypoFormat(StringAlignment.Center, StringAlignment.Center))
            using (StringFormat sfM = CreateTypoFormat(StringAlignment.Near, StringAlignment.Near))
            {
                SizeF numSz = g.MeasureString(numTxt, fNum, PointF.Empty, sfM);
                SizeF unitSz = g.MeasureString(unitTxt, fUnit, PointF.Empty, sfM);
                int tagH = Math.Max(19, (int)Math.Round(21 * dpi));
                int titleH = Math.Max(22, (int)Math.Round(25 * dpi));
                int numRowH = Math.Max(32, (int)Math.Ceiling(numSz.Height));
                int dateH = Math.Max(18, (int)Math.Round(20 * dpi));
                int stackH = tagH + 8 + titleH + 8 + numRowH + 8 + dateH;
                int sy = heroR.Y + Math.Max(12, (heroR.Height - stackH) / 2);

                int tagW = Math.Min(innerW, (int)Math.Ceiling(g.MeasureString(badgeTxt, fTag, PointF.Empty, sfM).Width) + Math.Max(14, (int)(16 * dpi)));
                Rectangle tagR = new Rectangle(heroR.X + pad, sy, tagW, tagH);
                using (GraphicsPath bp = FenceChromeForm.CreateRoundRectPath(tagR, tagH / 2))
                using (Brush bb = new SolidBrush(Color.FromArgb(IsLightBody(theme) ? 26 : 48, badgeRaw)))
                    g.FillPath(bb, bp);
                using (Brush bf = new SolidBrush(badgeColor))
                    g.DrawString(badgeTxt, fTag, bf, tagR, sfC);

                // Subtle timeframe hint pill next to status pill
                int hintW = (int)Math.Ceiling(g.MeasureString(hintTxt, fTag, PointF.Empty, sfM).Width) + Math.Max(12, (int)(14 * dpi));
                if (tagR.Right + 6 + hintW <= heroR.Right - pad)
                {
                    Rectangle hR = new Rectangle(tagR.Right + 6, sy, hintW, tagH);
                    using (GraphicsPath hp = FenceChromeForm.CreateRoundRectPath(hR, tagH / 2))
                    using (Brush hb = new SolidBrush(SoftPillFill(theme, false)))
                        g.FillPath(hb, hp);
                    using (Brush hf = new SolidBrush(MutedInk(theme, 185)))
                        g.DrawString(hintTxt, fTag, hf, hR, sfC);
                }

                Rectangle titleR = new Rectangle(heroR.X + pad, tagR.Bottom + 8, innerW, titleH);
                using (Brush tb = new SolidBrush(BodyInk(theme)))
                    g.DrawString(hero.Title, fTitle, tb, titleR, sfL);

                int numY = titleR.Bottom + 8;
                using (Brush nb = new SolidBrush(badgeColor))
                    g.DrawString(numTxt, fNum, nb, heroR.X + pad, numY, sfM);
                using (Brush ub = new SolidBrush(MutedInk(theme, 180)))
                    g.DrawString(unitTxt, fUnit, ub, heroR.X + pad + numSz.Width + Math.Max(4f, 5f * dpi), numY + numSz.Height - unitSz.Height - Math.Max(4f, 5f * dpi), sfM);

                string dateLabel = PickFittingDateLabel(g, heroParsed, heroDateOk, hero.TargetDate, fDate, innerW, sfM);
                Rectangle dateR = new Rectangle(heroR.X + pad, numY + numRowH + 8, innerW, dateH);
                using (Brush db = new SolidBrush(MutedInk(theme, 168)))
                    g.DrawString(dateLabel, fDate, db, dateR, sfL);

                if (heroHov)
                {
                    using (Brush xb = new SolidBrush(IsHovered(state, "cd_del", hero.Id) ? UrgentCoral : MutedInk(theme, 160)))
                        g.DrawString("×", fTitle, xb, heroDel, sfC);
                }
            }

            // Right Panel: Multi-card grid for remaining countdowns, or clean invite card when only 1 item exists
            if (data.CountdownItems.Count <= 1)
            {
                state.MaxScrollPx = 0;
                DrawSurfaceTile(g, rightR, theme, dpi, IsHovered(state, "cd_add"), 9);
                AddHit(state, rightR, "cd_add");
                using (Font fInv = new Font("Microsoft YaHei UI", Math.Max(11f, 12.2f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
                using (Brush ib = new SolidBrush(MutedInk(theme, 150)))
                using (StringFormat sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString("+ 记录更多重要日期\r\n点击任意项可置顶为主倒数日", fInv, ib, rightR, sfC);
                return;
            }

            int secCount = data.CountdownItems.Count - 1;
            int cols = rightR.Width >= (int)Math.Round(290 * dpi) ? 2 : 1;
            int colGap = cols > 1 ? Math.Max(7, (int)Math.Round(8 * dpi)) : 0;
            int rowGap = Math.Max(6, (int)Math.Round(7 * dpi));
            int tileH = cols > 1 ? Math.Max(54, (int)Math.Round(60 * dpi)) : Math.Max(42, (int)Math.Round(46 * dpi));
            int totalRows = (secCount + cols - 1) / cols;
            int totalH = totalRows * tileH + Math.Max(0, totalRows - 1) * rowGap;
            state.MaxScrollPx = Math.Max(0, totalH - rightR.Height);
            state.ScrollOffsetPx = Math.Max(0, Math.Min(state.MaxScrollPx, state.ScrollOffsetPx));

            GraphicsState saved = g.Save();
            g.SetClip(rightR, CombineMode.Intersect);
            try
            {
                int scrollPad = state.MaxScrollPx > 0 ? Math.Max(6, (int)(7 * dpi)) : 0;
                int availW = Math.Max(40, rightR.Width - scrollPad);
                int tileW = cols > 1 ? Math.Max(90, (availW - colGap * (cols - 1)) / cols) : availW;
                using (Font fRow = new Font("Microsoft YaHei UI", Math.Max(11f, 12.2f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
                using (Font fSub = new Font("Microsoft YaHei UI", Math.Max(9.4f, 10.2f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
                using (Font fDays = new Font("Microsoft YaHei UI", Math.Max(9.6f, 10.6f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
                using (StringFormat sfL = CreateTypoFormat(StringAlignment.Near, StringAlignment.Center, true))
                using (StringFormat sfC = CreateTypoFormat(StringAlignment.Center, StringAlignment.Center))
                using (StringFormat sfM = CreateTypoFormat(StringAlignment.Near, StringAlignment.Near))
                {
                    for (int idx = 0; idx < secCount; idx++)
                    {
                        var it = data.CountdownItems[idx + 1];
                        int vr = idx / cols;
                        int vc = idx % cols;
                        int tx = rightR.X + vc * (tileW + colGap);
                        int ty = rightR.Y + vr * (tileH + rowGap) - state.ScrollOffsetPx;
                        int tw = (vc == cols - 1 && cols > 1) ? Math.Max(tileW, rightR.X + availW - tx) : tileW;
                        Rectangle r = new Rectangle(tx, ty, tw, tileH);
                        if (r.Bottom < rightR.Top || r.Top > rightR.Bottom) continue;

                        bool hov = IsHovered(state, "cd_promote", it.Id) || IsHovered(state, "cd_del", it.Id);
                        DrawSurfaceTile(g, r, theme, dpi, hov, 8);

                        Rectangle dBtn = new Rectangle(r.Right - delSz - 4, r.Y + 4, delSz, delSz);
                        AddHit(state, Rectangle.Intersect(r, rightR), "cd_promote", it.Id);
                        AddHit(state, Rectangle.Intersect(dBtn, rightR), "cd_del", it.Id);

                        int days = ComputeCountdownDays(it.TargetDate, today);
                        Color pillRaw = days == 0 ? CalmEmerald : (days > 0 ? theme.AccentColor : MutedInk(theme, 155));
                        Color pillFg = days >= 0 ? ReadableAccent(pillRaw, theme) : MutedInk(theme, 170);
                        string dText = days == 0 ? "今天" : (days > 0 ? ("剩 " + days + " 天") : ("过 " + (-days) + " 天"));

                        int pPad = Math.Max(8, (int)Math.Round(10 * dpi));
                        int pillW = Math.Min(r.Width / 2, (int)Math.Ceiling(g.MeasureString(dText, fDays, PointF.Empty, sfM).Width) + Math.Max(12, (int)(14 * dpi)));
                        int pillH = Math.Max(18, (int)Math.Round(20 * dpi));

                        if (cols > 1)
                        {
                            // 2-column compact bento tile: title on top, date left + days badge right on bottom
                            Rectangle titleRect = new Rectangle(r.X + pPad, r.Y + Math.Max(7, (int)(8 * dpi)), Math.Max(20, r.Width - pPad * 2 - (hov ? delSz : 0)), Math.Max(18, (int)(20 * dpi)));
                            using (Brush tb = new SolidBrush(BodyInk(theme)))
                                g.DrawString(it.Title, fRow, tb, titleRect, sfL);

                            int botY = r.Bottom - pillH - Math.Max(7, (int)(8 * dpi));
                            Rectangle pillR = new Rectangle(r.Right - pPad - pillW, botY, pillW, pillH);
                            using (GraphicsPath pp = FenceChromeForm.CreateRoundRectPath(pillR, pillH / 2))
                            using (Brush pb = new SolidBrush(Color.FromArgb(IsLightBody(theme) ? 24 : 52, pillRaw)))
                                g.FillPath(pb, pp);
                            using (Brush db = new SolidBrush(pillFg))
                                g.DrawString(dText, fDays, db, pillR, sfC);

                            DateTime parsedIt;
                            bool okIt = DateTime.TryParse(it.TargetDate, out parsedIt);
                            string dtStr = okIt ? parsedIt.ToString("MM/dd") : (it.TargetDate ?? "");
                            Rectangle dtR = new Rectangle(r.X + pPad, botY, Math.Max(20, pillR.Left - (r.X + pPad) - 4), pillH);
                            using (Brush sb = new SolidBrush(MutedInk(theme, 158)))
                                g.DrawString(dtStr, fSub, sb, dtR, sfL);
                        }
                        else
                        {
                            int pillRight = hov ? (dBtn.Left - 4) : (r.Right - pPad);
                            Rectangle pillR = new Rectangle(pillRight - pillW, r.Y + (tileH - pillH) / 2, pillW, pillH);
                            using (GraphicsPath pp = FenceChromeForm.CreateRoundRectPath(pillR, pillH / 2))
                            using (Brush pb = new SolidBrush(Color.FromArgb(IsLightBody(theme) ? 24 : 52, pillRaw)))
                                g.FillPath(pb, pp);
                            using (Brush db = new SolidBrush(pillFg))
                                g.DrawString(dText, fDays, db, pillR, sfC);

                            int leftW = Math.Max(30, pillR.Left - (r.X + pPad) - 8);
                            int tH = Math.Max(17, (int)(19 * dpi));
                            int sH = Math.Max(14, (int)(15 * dpi));
                            int sy0 = r.Y + Math.Max(4, (tileH - (tH + sH + 2)) / 2);
                            using (Brush tb = new SolidBrush(BodyInk(theme)))
                                g.DrawString(it.Title, fRow, tb, new Rectangle(r.X + pPad, sy0, leftW, tH), sfL);
                            using (Brush sb = new SolidBrush(MutedInk(theme, 158)))
                                g.DrawString(it.TargetDate ?? "", fSub, sb, new Rectangle(r.X + pPad, sy0 + tH + 2, leftW, sH), sfL);
                        }

                        if (hov)
                        {
                            using (Brush xb = new SolidBrush(IsHovered(state, "cd_del", it.Id) ? UrgentCoral : MutedInk(theme, 160)))
                                g.DrawString("×", fDays, xb, dBtn, sfC);
                        }
                    }
                }
                DrawThinScrollbar(g, rightR, state.ScrollOffsetPx, state.MaxScrollPx, theme, dpi);
            }
            finally { g.Restore(saved); }
        }

        // ==================== 6. SYSTEM MONITOR WIDGET (BENTO TELEMETRY) ====================
        private static Color MetricColor(float pct, FenceTheme theme)
        {
            if (pct >= 88f) return ReadableAccent(UrgentCoral, theme);
            if (pct >= 68f) return ReadableAccent(HighAmber, theme);
            return ReadableAccent(theme.AccentColor, theme);
        }

        private static void DrawSysMon(Graphics g, Rectangle area, FenceTheme theme, float dpi, WidgetRuntimeState state)
        {
            var snap = SystemTelemetrySampler.Sample(false);
            bool ultraNarrow = area.Width < (int)Math.Round(125 * dpi);
            bool grid2x2 = !ultraNarrow && area.Width >= (int)Math.Round(172 * dpi) && area.Height < (int)Math.Round(142 * dpi);

            // Layout A: Wide-short 2x2 Bento Grid
            if (grid2x2)
            {
                state.LastLayoutMode = "sysmon_2x2";
                DrawSysMonGrid2x2(g, area, snap, theme, dpi);
                return;
            }

            // Layout B: Ultra-narrow vertical compact stack
            if (ultraNarrow || area.Height < (int)Math.Round(142 * dpi))
            {
                state.LastLayoutMode = "sysmon_compact";
                DrawSysMonCompactStack(g, area, snap, theme, dpi);
                return;
            }

            // Layout D: Wide 2-Column Asymmetric Bento Telemetry Dashboard on large external screens (>= 440x175 DIP)
            // Left: Tall CPU Sparkline Hero (with 25/50/75% guides + live Avg/Peak) + System Status Strip
            // Right: Stacked Radial-Ring Gauge Cards for Physical Memory & System Disk!
            if (area.Width >= (int)Math.Round(440 * dpi) && area.Height >= (int)Math.Round(175 * dpi))
            {
                state.LastLayoutMode = "sysmon_wide_bento";
                DrawSysMonWideBento(g, area, snap, theme, dpi);
                return;
            }

            state.LastLayoutMode = "sysmon_bento";
            // Layout C: Modern Bento Telemetry Dashboard (CPU Hero + Sparkline | Dual RAM & Disk Cards | Clean Status Footer)
            int gap = Math.Max(6, (int)Math.Round(7 * dpi));
            int footerH = Math.Max(30, (int)Math.Round(34 * dpi));
            int availH = Math.Max(80, area.Height - footerH - gap * 2);
            int cpuH = Math.Max(52, (int)Math.Round(availH * 0.50));
            int midH = Math.Max(46, availH - cpuH);

            // 1. CPU Hero Card with embedded live sparkline area chart
            Rectangle cpuR = new Rectangle(area.X, area.Y, area.Width, cpuH);
            DrawSurfaceTile(g, cpuR, theme, dpi, false, 8);
            int pad = Math.Max(8, (int)Math.Round(10 * dpi));
            Color cpuCol = MetricColor(snap.CpuPercent, theme);

            using (Font fLbl = new Font("Microsoft YaHei UI", Math.Max(10f, 11f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fBig = new Font("Segoe UI", Math.Max(14f, 17f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (StringFormat sfL = CreateTypoFormat(StringAlignment.Near, StringAlignment.Center))
            using (StringFormat sfR = CreateTypoFormat(StringAlignment.Far, StringAlignment.Center))
            {
                int topRowH = Math.Max(18, (int)Math.Round(22 * dpi));
                Rectangle topRow = new Rectangle(cpuR.X + pad, cpuR.Y + Math.Max(5, (int)(6 * dpi)), cpuR.Width - pad * 2, topRowH);
                using (Brush lb = new SolidBrush(MutedInk(theme, 185)))
                    g.DrawString("CPU 负载", fLbl, lb, topRow, sfL);
                using (Brush vb = new SolidBrush(cpuCol))
                    g.DrawString(string.Format("{0:F0}%", snap.CpuPercent), fBig, vb, topRow, sfR);

                Rectangle plot = new Rectangle(cpuR.X + pad, topRow.Bottom + Math.Max(3, (int)(4 * dpi)),
                    Math.Max(20, cpuR.Width - pad * 2), Math.Max(14, cpuR.Bottom - topRow.Bottom - pad - 2));

                if (snap.CpuHistory != null && snap.CpuHistory.Length >= 2 && plot.Height >= 16)
                {
                    var hist = snap.CpuHistory;
                    var pts = new PointF[hist.Length];
                    for (int i = 0; i < hist.Length; i++)
                    {
                        float tx = (float)i / (hist.Length - 1);
                        float ty = Math.Max(0.03f, Math.Min(1f, hist[i] / 100f));
                        pts[i] = new PointF(plot.X + tx * plot.Width, plot.Bottom - ty * plot.Height);
                    }
                    // Subtle baseline
                    using (Pen baseP = new Pen(SubtleHairline(theme), 1f))
                        g.DrawLine(baseP, plot.Left, plot.Bottom, plot.Right, plot.Bottom);
                    using (GraphicsPath fillPath = new GraphicsPath())
                    {
                        fillPath.AddLines(pts);
                        fillPath.AddLine(pts[pts.Length - 1], new PointF(plot.Right, plot.Bottom));
                        fillPath.AddLine(new PointF(plot.Right, plot.Bottom), new PointF(plot.Left, plot.Bottom));
                        fillPath.CloseFigure();
                        using (LinearGradientBrush lgb = new LinearGradientBrush(plot,
                            Color.FromArgb(85, cpuCol), Color.FromArgb(8, cpuCol), 90f))
                            g.FillPath(lgb, fillPath);
                    }
                    using (Pen linePen = new Pen(Color.FromArgb(230, cpuCol), Math.Max(1.6f, 1.8f * dpi)) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawLines(linePen, pts);
                    PointF head = pts[pts.Length - 1];
                    float dotR = Math.Max(2.2f, 2.5f * dpi);
                    using (Brush hb = new SolidBrush(cpuCol))
                        g.FillEllipse(hb, head.X - dotR, head.Y - dotR, dotR * 2, dotR * 2);
                }
                else
                {
                    int barH = Math.Max(5, (int)Math.Round(5.5f * dpi));
                    DrawMetricBar(g, new Rectangle(plot.X, plot.Bottom - barH, plot.Width, barH), snap.CpuPercent, cpuCol, theme);
                }
            }

            // 2. Dual Side-by-Side RAM & Disk Bento Tiles
            int midY = cpuR.Bottom + gap;
            int tileW = (area.Width - gap) / 2;
            Rectangle ramR = new Rectangle(area.X, midY, tileW, midH);
            Rectangle diskR = new Rectangle(ramR.Right + gap, midY, area.Right - (ramR.Right + gap), midH);

            string ramSub = snap.RamTotalGb > 0 ? string.Format("{0:F1} / {1:F0} GB", snap.RamUsedGb, snap.RamTotalGb) : "物理内存";
            string diskSub = snap.DiskTotalGb > 0 ? string.Format("可用 {0:F0} GB", snap.DiskFreeGb) : "系统分区";
            DrawBentoMetricTile(g, ramR, "内存", string.Format("{0:F0}%", snap.RamPercent), ramSub, snap.RamPercent, MetricColor(snap.RamPercent, theme), theme, dpi);
            DrawBentoMetricTile(g, diskR, "磁盘 " + snap.DiskDrive, string.Format("{0:F0}%", snap.DiskPercent), diskSub, snap.DiskPercent, MetricColor(snap.DiskPercent, theme), theme, dpi);

            // 3. Bottom System Status Strip (Real Battery OR Clean Live Uptime — ZERO fake 100% bar!)
            Rectangle footR = new Rectangle(area.X, area.Bottom - footerH, area.Width, footerH);
            DrawSurfaceTile(g, footR, theme, dpi, false, 8);
            using (Font fLbl = new Font("Microsoft YaHei UI", Math.Max(9.5f, 10.6f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (Font fVal = new Font("Microsoft YaHei UI", Math.Max(9.5f, 10.8f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (StringFormat sfL = CreateTypoFormat(StringAlignment.Near, StringAlignment.Center, true))
            using (StringFormat sfR = CreateTypoFormat(StringAlignment.Far, StringAlignment.Center))
            {
                if (snap.HasBattery)
                {
                    Color batCol = snap.BatteryPercent <= 20 ? UrgentCoral : CalmEmerald;
                    int dotD = Math.Max(6, (int)(7 * dpi));
                    using (Brush db = new SolidBrush(batCol))
                        g.FillEllipse(db, footR.X + pad, footR.Y + (footerH - dotD) / 2, dotD, dotD);
                    string batLbl = snap.BatteryCharging ? "电池电量（充电中）" : "电池电量";
                    using (Brush lb = new SolidBrush(MutedInk(theme, 180)))
                        g.DrawString(batLbl, fLbl, lb, new Rectangle(footR.X + pad + dotD + 7, footR.Y, Math.Max(40, footR.Width - pad * 2 - 58), footerH), sfL);
                    using (Brush vb = new SolidBrush(batCol))
                        g.DrawString(snap.BatteryPercent + "%", fVal, vb, new Rectangle(footR.Right - pad - 52, footR.Y, 52, footerH), sfR);
                }
                else
                {
                    int dotD = Math.Max(6, (int)(7 * dpi));
                    using (Brush db = new SolidBrush(CalmEmerald))
                        g.FillEllipse(db, footR.X + pad, footR.Y + (footerH - dotD) / 2, dotD, dotD);
                    int valW = Math.Max(66, (int)Math.Round(86 * dpi));
                    using (Brush lb = new SolidBrush(MutedInk(theme, 180)))
                        g.DrawString("系统已运行", fLbl, lb, new Rectangle(footR.X + pad + dotD + 7, footR.Y, Math.Max(30, footR.Width - pad * 2 - dotD - valW - 10), footerH), sfL);
                    using (Brush vb = new SolidBrush(BodyInk(theme)))
                        g.DrawString(snap.UptimeText, fVal, vb, new Rectangle(footR.Right - pad - valW, footR.Y, valW, footerH), sfR);
                }
            }
        }

        private static void DrawSysMonWideBento(Graphics g, Rectangle area, SystemTelemetrySnapshot snap, FenceTheme theme, float dpi)
        {
            int gap = Math.Max(8, (int)Math.Round(10 * dpi));
            int leftW = (int)Math.Round((area.Width - gap) * 0.55f);
            int rightW = Math.Max(140, area.Width - gap - leftW);
            int rightX = area.X + leftW + gap;

            int footerH = Math.Max(34, (int)Math.Round(38 * dpi));
            int cpuH = Math.Max(90, area.Height - footerH - gap);
            Rectangle cpuR = new Rectangle(area.X, area.Y, leftW, cpuH);
            Rectangle footR = new Rectangle(area.X, cpuR.Bottom + gap, leftW, Math.Max(30, area.Bottom - (cpuR.Bottom + gap)));

            // 1. Left Top: Tall CPU Sparkline Hero with 25%/50%/75% guides & live Avg/Peak stats
            DrawSurfaceTile(g, cpuR, theme, dpi, false, 9);
            int pad = Math.Max(10, (int)Math.Round(12 * dpi));
            Color cpuCol = MetricColor(snap.CpuPercent, theme);
            float avgCpu = snap.CpuPercent, peakCpu = snap.CpuPercent;
            if (snap.CpuHistory != null && snap.CpuHistory.Length > 0)
            {
                float sum = 0f;
                peakCpu = 0f;
                for (int i = 0; i < snap.CpuHistory.Length; i++)
                {
                    float v = snap.CpuHistory[i];
                    sum += v;
                    if (v > peakCpu) peakCpu = v;
                }
                avgCpu = sum / snap.CpuHistory.Length;
            }

            using (Font fLbl = new Font("Microsoft YaHei UI", Math.Max(10.5f, 11.6f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fMeta = new Font("Microsoft YaHei UI", Math.Max(9.2f, 10.2f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (Font fBig = new Font("Segoe UI", Math.Max(18f, 22f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (StringFormat sfL = CreateTypoFormat(StringAlignment.Near, StringAlignment.Center, true))
            using (StringFormat sfR = CreateTypoFormat(StringAlignment.Far, StringAlignment.Center))
            {
                int topRowH = Math.Max(22, (int)Math.Round(26 * dpi));
                Rectangle topRow = new Rectangle(cpuR.X + pad, cpuR.Y + Math.Max(8, (int)(9 * dpi)), cpuR.Width - pad * 2, topRowH);
                using (Brush lb = new SolidBrush(BodyInk(theme)))
                    g.DrawString("CPU 负载", fLbl, lb, new Rectangle(topRow.X, topRow.Y, Math.Max(60, topRow.Width / 2), topRowH), sfL);
                using (Brush vb = new SolidBrush(cpuCol))
                    g.DrawString(string.Format("{0:F0}%", snap.CpuPercent), fBig, vb, topRow, sfR);

                int subRowH = Math.Max(14, (int)Math.Round(16 * dpi));
                Rectangle subRow = new Rectangle(cpuR.X + pad, topRow.Bottom + 1, cpuR.Width - pad * 2, subRowH);
                using (Brush mb = new SolidBrush(MutedInk(theme, 165)))
                    g.DrawString(string.Format("均值 {0:F0}%  ·  峰值 {1:F0}%", avgCpu, peakCpu), fMeta, mb, subRow, sfL);

                Rectangle plot = new Rectangle(cpuR.X + pad, subRow.Bottom + Math.Max(6, (int)(8 * dpi)),
                    Math.Max(24, cpuR.Width - pad * 2), Math.Max(24, cpuR.Bottom - subRow.Bottom - pad - Math.Max(6, (int)(8 * dpi))));

                // Horizontal 25% / 50% / 75% reference guide lines
                using (Pen guidePen = new Pen(Color.FromArgb(IsLightBody(theme) ? 26 : 32, BodyInk(theme)), 1f))
                {
                    guidePen.DashStyle = DashStyle.Dot;
                    for (int gi = 1; gi <= 3; gi++)
                    {
                        float gy = plot.Bottom - plot.Height * (gi * 0.25f);
                        g.DrawLine(guidePen, plot.Left, gy, plot.Right, gy);
                    }
                }
                using (Pen baseP = new Pen(SubtleHairline(theme), 1f))
                    g.DrawLine(baseP, plot.Left, plot.Bottom, plot.Right, plot.Bottom);

                if (snap.CpuHistory != null && snap.CpuHistory.Length >= 2 && plot.Height >= 18)
                {
                    var hist = snap.CpuHistory;
                    var pts = new PointF[hist.Length];
                    for (int i = 0; i < hist.Length; i++)
                    {
                        float tx = (float)i / (hist.Length - 1);
                        float ty = Math.Max(0.03f, Math.Min(1f, hist[i] / 100f));
                        pts[i] = new PointF(plot.X + tx * plot.Width, plot.Bottom - ty * plot.Height);
                    }
                    using (GraphicsPath fillPath = new GraphicsPath())
                    {
                        fillPath.AddLines(pts);
                        fillPath.AddLine(pts[pts.Length - 1], new PointF(plot.Right, plot.Bottom));
                        fillPath.AddLine(new PointF(plot.Right, plot.Bottom), new PointF(plot.Left, plot.Bottom));
                        fillPath.CloseFigure();
                        using (LinearGradientBrush lgb = new LinearGradientBrush(plot,
                            Color.FromArgb(90, cpuCol), Color.FromArgb(8, cpuCol), 90f))
                            g.FillPath(lgb, fillPath);
                    }
                    using (Pen linePen = new Pen(Color.FromArgb(235, cpuCol), Math.Max(1.8f, 2.0f * dpi)) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawLines(linePen, pts);
                    PointF head = pts[pts.Length - 1];
                    float dotR = Math.Max(2.5f, 3.0f * dpi);
                    using (Brush hb = new SolidBrush(cpuCol))
                        g.FillEllipse(hb, head.X - dotR, head.Y - dotR, dotR * 2, dotR * 2);
                }
                else
                {
                    int barH = Math.Max(5, (int)Math.Round(6 * dpi));
                    DrawMetricBar(g, new Rectangle(plot.X, plot.Bottom - barH, plot.Width, barH), snap.CpuPercent, cpuCol, theme);
                }
            }

            // 2. Left Bottom: Clean System Status Strip (Battery or Uptime)
            DrawSurfaceTile(g, footR, theme, dpi, false, 8);
            using (Font fLbl = new Font("Microsoft YaHei UI", Math.Max(9.8f, 10.8f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (Font fVal = new Font("Microsoft YaHei UI", Math.Max(10f, 11.2f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (StringFormat sfL = CreateTypoFormat(StringAlignment.Near, StringAlignment.Center, true))
            using (StringFormat sfR = CreateTypoFormat(StringAlignment.Far, StringAlignment.Center))
            {
                int dotD = Math.Max(6, (int)(7 * dpi));
                if (snap.HasBattery)
                {
                    Color batCol = snap.BatteryPercent <= 20 ? UrgentCoral : CalmEmerald;
                    using (Brush db = new SolidBrush(batCol))
                        g.FillEllipse(db, footR.X + pad, footR.Y + (footR.Height - dotD) / 2, dotD, dotD);
                    string batLbl = snap.BatteryCharging ? "电池电量 · 充电中" : "电池电量";
                    using (Brush lb = new SolidBrush(MutedInk(theme, 180)))
                        g.DrawString(batLbl, fLbl, lb, new Rectangle(footR.X + pad + dotD + 7, footR.Y, Math.Max(40, footR.Width - pad * 2 - 64), footR.Height), sfL);
                    using (Brush vb = new SolidBrush(batCol))
                        g.DrawString(snap.BatteryPercent + "%", fVal, vb, new Rectangle(footR.Right - pad - 56, footR.Y, 56, footR.Height), sfR);
                }
                else
                {
                    using (Brush db = new SolidBrush(CalmEmerald))
                        g.FillEllipse(db, footR.X + pad, footR.Y + (footR.Height - dotD) / 2, dotD, dotD);
                    int valW = Math.Max(74, (int)Math.Round(96 * dpi));
                    using (Brush lb = new SolidBrush(MutedInk(theme, 180)))
                        g.DrawString("系统已运行", fLbl, lb, new Rectangle(footR.X + pad + dotD + 7, footR.Y, Math.Max(30, footR.Width - pad * 2 - dotD - valW - 10), footR.Height), sfL);
                    using (Brush vb = new SolidBrush(BodyInk(theme)))
                        g.DrawString(snap.UptimeText, fVal, vb, new Rectangle(footR.Right - pad - valW, footR.Y, valW, footR.Height), sfR);
                }
            }

            // 3. Right Column: Dual Stacked Radial-Ring Bento Cards (Memory + System Disk)
            int rightTileH = Math.Max(68, (area.Height - gap) / 2);
            Rectangle ramR = new Rectangle(rightX, area.Y, rightW, rightTileH);
            Rectangle diskR = new Rectangle(rightX, ramR.Bottom + gap, rightW, Math.Max(60, area.Bottom - (ramR.Bottom + gap)));

            string ramLine1 = snap.RamTotalGb > 0 ? string.Format("已用 {0:F1} GB / {1:F0} GB", snap.RamUsedGb, snap.RamTotalGb) : "物理内存";
            double ramFreeGb = Math.Max(0.0, snap.RamTotalGb - snap.RamUsedGb);
            string ramLine2 = snap.RamTotalGb > 0 ? string.Format("可用 {0:F1} GB", ramFreeGb) : "";
            DrawRadialMetricBentoTile(g, ramR, "物理内存", snap.RamPercent, ramLine1, ramLine2, MetricColor(snap.RamPercent, theme), theme, dpi);

            double diskUsedGb = Math.Max(0.0, snap.DiskTotalGb - snap.DiskFreeGb);
            string diskLine1 = snap.DiskTotalGb > 0 ? string.Format("可用 {0:F0} GB / {1:F0} GB", snap.DiskFreeGb, snap.DiskTotalGb) : "系统分区";
            string diskLine2 = snap.DiskTotalGb > 0 ? string.Format("已用 {0:F0} GB", diskUsedGb) : "";
            DrawRadialMetricBentoTile(g, diskR, "磁盘 " + snap.DiskDrive, snap.DiskPercent, diskLine1, diskLine2, MetricColor(snap.DiskPercent, theme), theme, dpi);
        }

        private static void DrawRadialMetricBentoTile(
            Graphics g,
            Rectangle r,
            string title,
            float pct,
            string detail1,
            string detail2,
            Color col,
            FenceTheme theme,
            float dpi)
        {
            DrawSurfaceTile(g, r, theme, dpi, false, 9);
            int pad = Math.Max(10, (int)Math.Round(12 * dpi));
            int ringSz = Math.Max(42, Math.Min(r.Height - pad * 2, Math.Min((int)Math.Round(66 * dpi), (int)Math.Round(r.Width * 0.34f))));
            Rectangle ringR = new Rectangle(r.X + pad, r.Y + (r.Height - ringSz) / 2, ringSz, ringSz);

            float stroke = Math.Max(4.2f, Math.Min(6.0f * dpi, ringSz * 0.11f));
            Rectangle arcR = Rectangle.Inflate(ringR, -(int)Math.Ceiling(stroke * 0.6f), -(int)Math.Ceiling(stroke * 0.6f));
            if (arcR.Width > 8 && arcR.Height > 8)
            {
                using (Pen trackP = new Pen(SubtleHairline(theme), stroke))
                    g.DrawEllipse(trackP, arcR);
                float sweep = Math.Max(0f, Math.Min(100f, pct)) * 3.6f;
                if (sweep > 1f)
                {
                    using (Pen valP = new Pen(col, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawArc(valP, arcR, -90f, sweep);
                }
            }

            using (Font fPct = new Font("Segoe UI", Math.Max(11f, Math.Min(15f * dpi, ringSz * 0.25f)), FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fTitle = new Font("Microsoft YaHei UI", Math.Max(11f, 12.2f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fSub = new Font("Microsoft YaHei UI", Math.Max(9.4f, 10.4f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (StringFormat sfC = CreateTypoFormat(StringAlignment.Center, StringAlignment.Center))
            using (StringFormat sfL = CreateTypoFormat(StringAlignment.Near, StringAlignment.Center, true))
            {
                using (Brush pb = new SolidBrush(col))
                    g.DrawString(string.Format("{0:F0}%", pct), fPct, pb, ringR, sfC);

                int txtX = ringR.Right + Math.Max(10, (int)Math.Round(12 * dpi));
                int txtW = Math.Max(28, r.Right - pad - txtX);
                int tH = Math.Max(18, (int)Math.Round(20 * dpi));
                int sH = Math.Max(15, (int)Math.Round(16 * dpi));
                bool showLine2 = !string.IsNullOrEmpty(detail2) && r.Height >= (int)Math.Round(76 * dpi);
                int stackH = tH + 3 + sH + (showLine2 ? (2 + sH) : 0);
                int sy = r.Y + Math.Max(pad / 2, (r.Height - stackH) / 2);

                using (Brush tb = new SolidBrush(BodyInk(theme)))
                    g.DrawString(title, fTitle, tb, new Rectangle(txtX, sy, txtW, tH), sfL);
                using (Brush sb = new SolidBrush(MutedInk(theme, 180)))
                    g.DrawString(detail1, fSub, sb, new Rectangle(txtX, sy + tH + 3, txtW, sH), sfL);
                if (showLine2)
                {
                    using (Brush sb2 = new SolidBrush(MutedInk(theme, 145)))
                        g.DrawString(detail2, fSub, sb2, new Rectangle(txtX, sy + tH + 3 + sH + 2, txtW, sH), sfL);
                }
            }
        }

        private static void DrawBentoMetricTile(Graphics g, Rectangle r, string title, string pctText, string subText, float pct, Color col, FenceTheme theme, float dpi)
        {
            DrawSurfaceTile(g, r, theme, dpi, false, 8);
            int pad = Math.Max(7, (int)Math.Round(9 * dpi));
            int barH = Math.Max(4, (int)Math.Round(5 * dpi));
            int innerW = Math.Max(20, r.Width - pad * 2);

            using (Font fLbl = new Font("Microsoft YaHei UI", Math.Max(9.5f, 10.6f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fPct = new Font("Segoe UI", Math.Max(12f, 14.5f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fSub = new Font("Microsoft YaHei UI", Math.Max(8.8f, 9.8f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            using (StringFormat sfL = CreateTypoFormat(StringAlignment.Near, StringAlignment.Center, true))
            using (StringFormat sfR = CreateTypoFormat(StringAlignment.Far, StringAlignment.Center))
            {
                int row1H = Math.Max(16, (int)Math.Round(19 * dpi));
                Rectangle r1 = new Rectangle(r.X + pad, r.Y + Math.Max(5, (int)(6 * dpi)), innerW, row1H);
                using (Brush lb = new SolidBrush(MutedInk(theme, 185)))
                    g.DrawString(title, fLbl, lb, new Rectangle(r1.X, r1.Y, Math.Max(20, innerW - (int)(44 * dpi)), row1H), sfL);
                using (Brush vb = new SolidBrush(col))
                    g.DrawString(pctText, fPct, vb, r1, sfR);

                int barY = r.Bottom - pad - barH + 1;
                if (barY - r1.Bottom >= (int)(13 * dpi))
                {
                    using (Brush sb = new SolidBrush(MutedInk(theme, 148)))
                        g.DrawString(subText, fSub, sb, new Rectangle(r.X + pad, r1.Bottom + 1, innerW, Math.Max(12, barY - r1.Bottom - 3)), sfL);
                }
                DrawMetricBar(g, new Rectangle(r.X + pad, barY, innerW, barH), pct, col, theme);
            }
        }

        private static void DrawMetricBar(Graphics g, Rectangle barBg, float pct, Color col, FenceTheme theme)
        {
            if (barBg.Width <= 4 || barBg.Height <= 1) return;
            using (GraphicsPath bp = FenceChromeForm.CreateRoundRectPath(barBg, Math.Max(1, barBg.Height / 2)))
            using (Brush bb = new SolidBrush(SubtleHairline(theme)))
                g.FillPath(bb, bp);
            int fillW = (int)Math.Round(barBg.Width * Math.Max(0f, Math.Min(100f, pct)) / 100.0);
            if (fillW > 2)
            {
                using (GraphicsPath fp = FenceChromeForm.CreateRoundRectPath(new Rectangle(barBg.X, barBg.Y, Math.Max(barBg.Height, Math.Min(barBg.Width, fillW)), barBg.Height), Math.Max(1, barBg.Height / 2)))
                using (Brush fb = new SolidBrush(col))
                    g.FillPath(fb, fp);
            }
        }

        private static void DrawSysMonGrid2x2(Graphics g, Rectangle area, SystemTelemetrySnapshot snap, FenceTheme theme, float dpi)
        {
            int gap = Math.Max(5, (int)Math.Round(6 * dpi));
            int cellW = Math.Max(40, (area.Width - gap) / 2);
            int cellH = Math.Max(28, (area.Height - gap) / 2);
            var items = new[]
            {
                Tuple.Create("CPU", string.Format("{0:F0}%", snap.CpuPercent), snap.CpuPercent, MetricColor(snap.CpuPercent, theme)),
                Tuple.Create("内存", string.Format("{0:F0}%", snap.RamPercent), snap.RamPercent, MetricColor(snap.RamPercent, theme)),
                Tuple.Create(snap.DiskDrive, string.Format("{0:F0}%", snap.DiskPercent), snap.DiskPercent, MetricColor(snap.DiskPercent, theme)),
                snap.HasBattery
                    ? Tuple.Create(snap.BatteryCharging ? "充电" : "电量", snap.BatteryPercent + "%", (float)snap.BatteryPercent, snap.BatteryPercent <= 20 ? UrgentCoral : CalmEmerald)
                    : Tuple.Create("运行", FormatCompactUptime(snap.UptimeText), -1f, CalmEmerald)
            };

            int pad = Math.Max(6, (int)(7 * dpi));
            int barH = Math.Max(4, (int)Math.Round(4.5f * dpi));
            using (Font fLabel = new Font("Microsoft YaHei UI", Math.Max(9.5f, 10.5f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fVal = new Font("Segoe UI", Math.Max(10.5f, 12f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (StringFormat sfL = CreateTypoFormat(StringAlignment.Near, StringAlignment.Center, true))
            using (StringFormat sfR = CreateTypoFormat(StringAlignment.Far, StringAlignment.Center))
            {
                for (int i = 0; i < 4; i++)
                {
                    var it = items[i];
                    Rectangle tile = new Rectangle(area.X + (i % 2) * (cellW + gap), area.Y + (i / 2) * (cellH + gap), cellW, cellH);
                    DrawSurfaceTile(g, tile, theme, dpi, false, 7);
                    int innerW = Math.Max(16, tile.Width - pad * 2);
                    int textH = it.Item3 >= 0f ? Math.Max(14, tile.Height - pad * 2 - barH - 3) : Math.Max(14, tile.Height - pad * 2);
                    using (Brush lb = new SolidBrush(MutedInk(theme, 185)))
                        g.DrawString(it.Item1, fLabel, lb, new Rectangle(tile.X + pad, tile.Y + pad, innerW, textH), sfL);
                    using (Brush vb = new SolidBrush(it.Item3 >= 0f ? it.Item4 : BodyInk(theme)))
                        g.DrawString(it.Item2, fVal, vb, new Rectangle(tile.X + pad, tile.Y + pad, innerW, textH), sfR);
                    if (it.Item3 >= 0f)
                        DrawMetricBar(g, new Rectangle(tile.X + pad, tile.Bottom - pad - barH, innerW, barH), it.Item3, it.Item4, theme);
                }
            }
        }

        private static void DrawSysMonCompactStack(Graphics g, Rectangle area, SystemTelemetrySnapshot snap, FenceTheme theme, float dpi)
        {
            var rows = new[]
            {
                Tuple.Create("CPU", string.Format("{0:F0}%", snap.CpuPercent), snap.CpuPercent, MetricColor(snap.CpuPercent, theme)),
                Tuple.Create("RAM", string.Format("{0:F0}%", snap.RamPercent), snap.RamPercent, MetricColor(snap.RamPercent, theme)),
                Tuple.Create(snap.DiskDrive, string.Format("{0:F0}%", snap.DiskPercent), snap.DiskPercent, MetricColor(snap.DiskPercent, theme))
            };
            int rowGap = Math.Max(4, (int)(5 * dpi));
            int rowH = Math.Max(20, (area.Height - rowGap * 2) / 3);
            int barH = Math.Max(4, (int)Math.Round(4 * dpi));
            using (Font fL = new Font("Microsoft YaHei UI", Math.Max(9f, 10f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fV = new Font("Segoe UI", Math.Max(9f, 10f * dpi), FontStyle.Bold, GraphicsUnit.Pixel))
            using (StringFormat sfL = CreateTypoFormat(StringAlignment.Near, StringAlignment.Near, true))
            using (StringFormat sfR = CreateTypoFormat(StringAlignment.Far, StringAlignment.Near))
            {
                int y = area.Y;
                for (int i = 0; i < rows.Length; i++)
                {
                    var it = rows[i];
                    Rectangle r = new Rectangle(area.X, y, area.Width, rowH);
                    y += rowH + rowGap;
                    DrawGlassText(g, it.Item1, fL, BodyInk(theme), r, sfL, theme, dpi, 0.95f);
                    DrawGlassText(g, it.Item2, fV, it.Item4, r, sfR, theme, dpi, 0.95f);
                    DrawMetricBar(g, new Rectangle(r.X, r.Bottom - barH, r.Width, barH), it.Item3, it.Item4, theme);
                }
            }
        }

        // ==================== INTERACTION & TICK LOGIC ====================
        private static bool ResolveLinkedTodo(FenceManager manager, string compositeKey, out FenceConfig ownerFence, out TodoItemData todo)
        {
            ownerFence = null;
            todo = null;
            if (manager == null || manager.Config == null || string.IsNullOrEmpty(compositeKey)) return false;
            int sep = compositeKey.IndexOf('|');
            if (sep <= 0 || sep >= compositeKey.Length - 1) return false;
            string fid = compositeKey.Substring(0, sep);
            string tid = compositeKey.Substring(sep + 1);
            if (!string.Equals(fid, "__store__", StringComparison.Ordinal))
            {
                ownerFence = manager.Config.Fences.FirstOrDefault(f => f != null && string.Equals(f.Id, fid, StringComparison.Ordinal));
                if (ownerFence != null && ownerFence.WidgetData != null && ownerFence.WidgetData.TodoItems != null)
                {
                    todo = ownerFence.WidgetData.TodoItems.FirstOrDefault(t => t != null && string.Equals(t.Id, tid, StringComparison.Ordinal));
                    if (todo != null) return true;
                }
            }
            var store = manager.Config.WidgetStore;
            if (store != null && store.TodoItems != null)
            {
                todo = store.TodoItems.FirstOrDefault(t => t != null && string.Equals(t.Id, tid, StringComparison.Ordinal));
                if (todo != null)
                {
                    ownerFence = manager.FindPrimaryTodoFence();
                    return true;
                }
            }
            return false;
        }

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
                    int prevY = state.CalendarYear, prevM = state.CalendarMonth;
                    DateTime d = new DateTime(prevY, prevM, 1).AddMonths(-1);
                    const double monthDur = 320.0;
                    state.StartCalendarMonthSlide(prevY, prevM, d.Year, d.Month, monthDur);
                    state.CalTodayPendingDurationMs = monthDur;
                    state.CalendarYear = d.Year;
                    state.CalendarMonth = d.Month;
                    state.CalendarAgendaScrollPx = 0;
                    form.RedrawLayeredSurface();
                    if (state.HasActiveAnimations) form.StartWidgetTransitionAnimation();
                    return true;
                }
                case "cal_next":
                {
                    int prevY = state.CalendarYear, prevM = state.CalendarMonth;
                    DateTime d = new DateTime(prevY, prevM, 1).AddMonths(1);
                    const double monthDur = 320.0;
                    state.StartCalendarMonthSlide(prevY, prevM, d.Year, d.Month, monthDur);
                    state.CalTodayPendingDurationMs = monthDur;
                    state.CalendarYear = d.Year;
                    state.CalendarMonth = d.Month;
                    state.CalendarAgendaScrollPx = 0;
                    form.RedrawLayeredSurface();
                    if (state.HasActiveAnimations) form.StartWidgetTransitionAnimation();
                    return true;
                }
                case "cal_today":
                {
                    int prevY = state.CalendarYear, prevM = state.CalendarMonth;
                    DateTime prevDate = state.SelectedDate.Date;
                    DateTime t = DateTime.Today;
                    double syncDurMs = ComputeCalendarDateTransitionDurationMs(state, t.Year, t.Month, t);
                    if (prevY != t.Year || prevM != t.Month)
                        state.StartCalendarMonthSlide(prevY, prevM, t.Year, t.Month, syncDurMs);
                    if (t != prevDate)
                        state.StartCalendarAgendaSlide(prevDate, t, syncDurMs);
                    state.CalendarAgendaDurationMs = syncDurMs;
                    state.CalTodayPendingDurationMs = syncDurMs;
                    state.CalendarYear = t.Year;
                    state.CalendarMonth = t.Month;
                    state.SelectedDate = t;
                    state.CalendarShowUndated = false;
                    state.CalendarAgendaScrollPx = 0;
                    state.CalendarAgendaAnimateNext = true;
                    form.RedrawLayeredSurface();
                    if (state.HasActiveAnimations) form.StartWidgetTransitionAnimation();
                    return true;
                }
                case "cal_day":
                {
                    DateTime parsed;
                    if (DateTime.TryParse(hit.TargetId, out parsed))
                    {
                        int prevY = state.CalendarYear, prevM = state.CalendarMonth;
                        DateTime prevDate = state.SelectedDate.Date;
                        DateTime nextDate = parsed.Date;
                        double syncDurMs = ComputeCalendarDateTransitionDurationMs(state, nextDate.Year, nextDate.Month, nextDate);
                        if (prevY != nextDate.Year || prevM != nextDate.Month)
                            state.StartCalendarMonthSlide(prevY, prevM, nextDate.Year, nextDate.Month, syncDurMs);
                        if (nextDate != prevDate)
                            state.StartCalendarAgendaSlide(prevDate, nextDate, syncDurMs);
                        state.CalendarAgendaDurationMs = syncDurMs;
                        state.CalTodayPendingDurationMs = syncDurMs;
                        state.SelectedDate = nextDate;
                        state.CalendarYear = nextDate.Year;
                        state.CalendarMonth = nextDate.Month;
                        state.CalendarShowUndated = false;
                        state.CalendarAgendaScrollPx = 0;
                        state.CalendarAgendaAnimateNext = true;
                        form.RedrawLayeredSurface();
                        if (state.HasActiveAnimations) form.StartWidgetTransitionAnimation();
                        if (isDoubleClick)
                            OpenCalendarNoteEditor(form, manager, state, nextDate.ToString("yyyy-MM-dd"));
                    }
                    return true;
                }
                case "cal_undated_toggle":
                {
                    state.CalendarShowUndated = !state.CalendarShowUndated;
                    state.CalendarAgendaScrollPx = 0;
                    state.CalendarAgendaAnimateNext = true;
                    form.RedrawLayeredSurface();
                    if (state.CalendarAgendaAnimating) form.StartWidgetTransitionAnimation();
                    return true;
                }
                case "cal_edit_note":
                {
                    OpenCalendarNoteEditor(form, manager, state, hit.TargetId ?? state.SelectedDate.ToString("yyyy-MM-dd"));
                    return true;
                }
                case "cal_add_todo":
                {
                    DateTime? presetDate = null;
                    if (!string.Equals(hit.TargetId, "__undated__", StringComparison.Ordinal))
                    {
                        DateTime parsed;
                        presetDate = DateTime.TryParse(hit.TargetId, out parsed) ? parsed.Date : state.SelectedDate.Date;
                    }
                    var todoFence = manager != null ? manager.FindPrimaryTodoFence() : null;
                    // Works seamlessly even if no Todo card is open on desktop (saves directly into unified WidgetStore!)
                    OpenTodoEditor(form, manager, null, todoFence, presetDate);
                    return true;
                }
                case "cal_todo_toggle":
                {
                    FenceConfig ownerFence;
                    TodoItemData item;
                    if (ResolveLinkedTodo(manager, hit.TargetId, out ownerFence, out item))
                    {
                        item.Done = !item.Done;
                        manager.SaveConfig();
                        manager.RedrawAllScheduleWidgets();
                        form.RedrawLayeredSurface();
                    }
                    return true;
                }
                case "cal_todo_edit":
                {
                    FenceConfig ownerFence;
                    TodoItemData item;
                    if (ResolveLinkedTodo(manager, hit.TargetId, out ownerFence, out item))
                        OpenTodoEditor(form, manager, item, ownerFence, null);
                    return true;
                }
                case "todo_add":
                {
                    OpenTodoEditor(form, manager, null, cfg, null);
                    return true;
                }
                case "todo_filter":
                {
                    state.TodoHideCompleted = !state.TodoHideCompleted;
                    state.ScrollOffsetPx = 0;
                    form.RedrawLayeredSurface();
                    return true;
                }
                case "todo_toggle":
                {
                    var item = data.TodoItems.FirstOrDefault(x => string.Equals(x.Id, hit.TargetId, StringComparison.Ordinal));
                    if (item != null)
                    {
                        item.Done = !item.Done;
                        manager.SaveConfig();
                        manager.RedrawAllScheduleWidgets();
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
                        manager.RedrawAllScheduleWidgets();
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
                        manager.RedrawAllScheduleWidgets();
                        form.RedrawLayeredSurface();
                    }
                    return true;
                }
                case "todo_edit":
                {
                    var item = data.TodoItems.FirstOrDefault(x => string.Equals(x.Id, hit.TargetId, StringComparison.Ordinal));
                    if (item != null)
                        OpenTodoEditor(form, manager, item, cfg, null);
                    return true;
                }
                case "note_edit":
                {
                    if (state.IsEditingNote || unchecked((uint)(Environment.TickCount - state.NoteEditClosedAtTick)) < 260u)
                        return true;
                    OpenNoteEditor(form, manager);
                    return true;
                }
                case "note_copy":
                {
                    try
                    {
                        if (!string.IsNullOrEmpty(data.NoteText))
                        {
                            Clipboard.SetText(data.NoteText);
                            state.NoteCopiedFeedbackUntilTick = unchecked(Environment.TickCount + 1600);
                            form.RedrawLayeredSurface();
                        }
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
                        state.StartClockTabAnimation(mode == "pomodoro" ? 1f : 0f);
                        manager.SaveConfig();
                        form.StartWidgetTransitionAnimation();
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
                        manager.RedrawAllScheduleWidgets();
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
                        manager.RedrawAllScheduleWidgets();
                        form.RedrawLayeredSurface();
                    }
                    return true;
                }
            }
            return false;
        }

        public static bool HandleWheel(FenceChromeForm form, WidgetRuntimeState state, int delta)
        {
            return HandleWheelAt(form, state, delta, form.PointToClient(Cursor.Position));
        }

        internal static bool HandleWheelAt(FenceChromeForm form, WidgetRuntimeState state, int delta, Point localPt)
        {
            string kind = CardKinds.Normalize(form.Config.CardKind);
            if (kind == CardKinds.Calendar)
            {
                // Wheel NEVER switches months in Calendar; only scrolls the agenda todo list when it overflows!
                if (state.CalendarAgendaMaxScrollPx > 0 && state.CalendarAgendaRect.Contains(localPt))
                {
                    int step = Math.Max(18, (int)Math.Round(24 * form.DpiScale));
                    int next = Math.Max(0, Math.Min(state.CalendarAgendaMaxScrollPx, state.CalendarAgendaScrollPx + (delta > 0 ? -step : step)));
                    if (next != state.CalendarAgendaScrollPx)
                    {
                        state.CalendarAgendaScrollPx = next;
                        form.RedrawLayeredSurface();
                    }
                    return true;
                }
                return false;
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
                case CardKinds.Note:
                {
                    if (state.NoteCopiedFeedbackUntilTick != 0 && unchecked((int)(state.NoteCopiedFeedbackUntilTick - Environment.TickCount)) <= 0)
                    {
                        state.NoteCopiedFeedbackUntilTick = 0;
                        return true;
                    }
                    return false;
                }
                case CardKinds.Calendar:
                case CardKinds.Countdown:
                case CardKinds.Todo:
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

        // ==================== RICH WIN11 FLUENT 2 EDITORS ====================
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

        /// <summary>
        /// Opens the unified Win11 Fluent 2 Todo schedule dialog supporting optional Start/Due Date &amp; Time.
        /// </summary>
        public static void OpenTodoEditor(
            FenceChromeForm form,
            FenceManager manager,
            TodoItemData existing,
            FenceConfig targetTodoFence = null,
            DateTime? presetDueDate = null)
        {
            if (form.IsDisposed || !form.IsHandleCreated) return;
            FenceConfig ownerCfg = targetTodoFence ?? (string.Equals(CardKinds.Normalize(form.Config.CardKind), CardKinds.Todo, StringComparison.OrdinalIgnoreCase) ? form.Config : null);
            FenceTheme theme = FenceTheme.Resolve(form.Config);
            float dpi = form.DpiScale;

            int w = (int)Math.Round(412 * dpi);
            int h = (int)Math.Round(380 * dpi);
            Rectangle bounds = ClampPopupToScreen(form, new Rectangle(
                form.Left + (form.Width - w) / 2,
                form.Top + form.HeaderHeight + (int)(8 * dpi),
                w, h));

            FluentWidgetDialogForm popup = null;
            bool closed = false;
            Action closePopup = () =>
            {
                if (closed) return;
                closed = true;
                if (popup != null)
                {
                    form.DetachInlinePopup(popup);
                    try { popup.Close(); popup.Dispose(); } catch { }
                }
                form.SendToDesktopBottom();
            };

            popup = FluentWidgetDialogs.BuildTodoDialog(
                bounds,
                theme,
                dpi,
                existing,
                presetDueDate,
                (txt, prio, schedKind, sDate, sTime, dDate, dTime) =>
                {
                    var store = manager != null && manager.Config != null ? manager.Config.EnsureWidgetStore() : null;
                    List<TodoItemData> targetList = ownerCfg != null
                        ? ownerCfg.EnsureWidgetData().TodoItems
                        : (store != null ? store.TodoItems : null);
                    if (targetList != null)
                    {
                        if (existing != null)
                        {
                            existing.Text = txt;
                            existing.Priority = prio;
                            existing.ScheduleKind = schedKind;
                            existing.StartDate = sDate;
                            existing.StartTime = sTime;
                            existing.DueDate = dDate;
                            existing.DueTime = dTime;
                            existing.NormalizeSchedule();
                        }
                        else
                        {
                            var created = new TodoItemData
                            {
                                Text = txt,
                                Priority = prio,
                                ScheduleKind = schedKind,
                                StartDate = sDate,
                                StartTime = sTime,
                                DueDate = dDate,
                                DueTime = dTime
                            };
                            created.NormalizeSchedule();
                            targetList.Insert(0, created);
                        }
                        if (store != null) store.HasTodoStore = true;
                        manager.SaveConfig();
                        manager.RedrawAllScheduleWidgets();
                    }
                    closePopup();
                },
                existing != null ? (Action)(() =>
                {
                    var store = manager != null && manager.Config != null ? manager.Config.EnsureWidgetStore() : null;
                    List<TodoItemData> targetList = ownerCfg != null
                        ? ownerCfg.EnsureWidgetData().TodoItems
                        : (store != null ? store.TodoItems : null);
                    if (targetList != null)
                        targetList.RemoveAll(x => string.Equals(x.Id, existing.Id, StringComparison.Ordinal));
                    if (store != null && !object.ReferenceEquals(store.TodoItems, targetList))
                        store.TodoItems.RemoveAll(x => string.Equals(x.Id, existing.Id, StringComparison.Ordinal));
                    if (store != null) store.HasTodoStore = true;
                    manager.SaveConfig();
                    manager.RedrawAllScheduleWidgets();
                    closePopup();
                }) : null,
                closePopup);

            form.AttachInlinePopup(popup);
            popup.Show();
            popup.Activate();
        }

        /// <summary>
        /// Seamless in-place Note editor: activates directly inside the exact Note stationery viewport
        /// with bespoke per-theme paper color, identical line pitch, zero second border, and zero ghost text.
        /// </summary>
        public static void OpenNoteEditor(FenceChromeForm form, FenceManager manager)
        {
            if (form.IsDisposed || !form.IsHandleCreated) return;
            var state = form.WidgetState;
            FenceTheme theme = FenceTheme.Resolve(form.Config);
            float dpi = form.DpiScale;
            var data = form.Config.EnsureWidgetData();

            // Close any previous inline popup FIRST so it never resets IsEditingNote after we set it!
            form.CloseActiveInlinePopup();
            state.IsEditingNote = true;
            form.RedrawLayeredSurface();

            Rectangle localView = state.NoteTextRect;
            if (localView.Width < 20 || localView.Height < 16)
            {
                int padX = Math.Max(14, (int)Math.Round(18 * dpi));
                int padY = Math.Max(10, (int)Math.Round(12 * dpi));
                int footH = Math.Max(28, (int)Math.Round(34 * dpi));
                localView = new Rectangle(
                    padX,
                    form.HeaderHeight + padY,
                    Math.Max(40, form.Width - padX * 2),
                    Math.Max(32, form.Height - form.HeaderHeight - padY * 2 - footH));
            }

            Rectangle screenView = ClampPopupToScreen(form, new Rectangle(
                form.Left + localView.X,
                form.Top + localView.Y,
                Math.Max(24, localView.Width),
                Math.Max(18, localView.Height)));

            Color bgCol = state.NoteEditBgColor.A > 0 ? Color.FromArgb(255, state.NoteEditBgColor) : ResolveNoteEditPaperColor(theme);
            Color fgCol = BodyInk(theme);
            Font boxFont = new Font("Microsoft YaHei UI", Math.Max(10.5f, state.NoteFontPx), FontStyle.Regular, GraphicsUnit.Pixel);

            var popup = new DesktopAnchoredNoteEditorForm(form.Handle, screenView, bgCol, fgCol);

            string initNoteText = WidgetCardData.IsLegacyStarterNoteText(data.NoteText) ? "" : (data.NoteText ?? "");
            var box = new TextBox
            {
                Text = initNoteText.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n"),
                Font = boxFont,
                BackColor = bgCol,
                ForeColor = fgCol,
                BorderStyle = BorderStyle.None,
                Multiline = true,
                AcceptsReturn = true,
                WordWrap = true,
                ScrollBars = ScrollBars.None,
                Dock = DockStyle.Fill
            };
            box.HandleCreated += (s, ev) =>
            {
                // Zero Win32 EDIT internal left/right margins so caret starts at exact same X pixel as static text!
                NativeMethods.SendMessage(box.Handle, 0x00D3, (IntPtr)3, IntPtr.Zero);
            };
            box.TextChanged += (s, ev) =>
            {
                try
                {
                    int lineCnt = Math.Max(1, box.GetLineFromCharIndex(box.TextLength) + 1);
                    int needH = lineCnt * boxFont.Height;
                    ScrollBars want = needH > box.ClientSize.Height ? ScrollBars.Vertical : ScrollBars.None;
                    if (box.ScrollBars != want) box.ScrollBars = want;
                }
                catch { }
            };
            popup.Controls.Add(box);
            popup.Disposed += (s, ev) => boxFont.Dispose();

            bool closed = false;
            Action<bool> finish = save =>
            {
                if (closed) return;
                closed = true;
                state.IsEditingNote = false;
                state.NoteEditClosedAtTick = Environment.TickCount;
                if (save)
                {
                    data.NoteText = box.Text;
                    if (manager != null)
                        manager.SaveConfig();
                }
                form.DetachInlinePopup(popup);
                try { popup.Close(); popup.Dispose(); } catch { }
                form.RedrawLayeredSurface();
                form.SendToDesktopBottom();
            };

            box.KeyDown += (s, ev) =>
            {
                if (ev.KeyCode == Keys.Escape) { ev.SuppressKeyPress = true; finish(false); }
                else if (ev.Control && ev.KeyCode == Keys.Enter) { ev.SuppressKeyPress = true; finish(true); }
            };
            popup.Deactivate += (s, ev) => finish(true);

            form.AttachInlinePopup(popup, preserveNoteEditing: true);
            popup.Show();
            popup.Activate();
            popup.AnchorAboveHostCard();
            box.Focus();
            box.SelectionStart = box.TextLength;
        }

        /// <summary>
        /// Computes the exact Win32 Z-order hwndInsertAfter that places an inline editor strictly
        /// IMMEDIATELY above <paramref name="hostCardHwnd"/> on the desktop layer while remaining
        /// strictly BELOW all normal application windows (never floating on top of other windows!).
        /// </summary>
        internal static IntPtr ComputeInsertAfterForDesktopCard(IntPtr popupHwnd, IntPtr hostCardHwnd)
        {
            if (hostCardHwnd == IntPtr.Zero || !NativeMethods.IsWindow(hostCardHwnd))
                return NativeMethods.HWND_BOTTOM;

            IntPtr prev = NativeMethods.GetWindow(hostCardHwnd, NativeMethods.GW_HWNDPREV);
            int guard = 0;
            while (prev != IntPtr.Zero && prev == popupHwnd && guard++ < 16)
                prev = NativeMethods.GetWindow(prev, NativeMethods.GW_HWNDPREV);

            if (prev == IntPtr.Zero)
                return NativeMethods.HWND_TOP;

            int prevEx = NativeMethods.GetWindowLong(prev, NativeMethods.GWL_EXSTYLE);
            if ((prevEx & NativeMethods.WS_EX_TOPMOST) != 0)
                return NativeMethods.HWND_TOP;

            return prev;
        }

        internal sealed class DesktopAnchoredNoteEditorForm : Form
        {
            private readonly IntPtr _hostCardHwnd;

            public DesktopAnchoredNoteEditorForm(IntPtr hostCardHwnd, Rectangle bounds, Color backColor, Color foreColor)
            {
                _hostCardHwnd = hostCardHwnd;
                FormBorderStyle = FormBorderStyle.None;
                AutoScaleMode = AutoScaleMode.None;
                ControlBox = false;
                MinimizeBox = false;
                MaximizeBox = false;
                ShowIcon = false;
                ShowInTaskbar = false;
                TopMost = false;
                StartPosition = FormStartPosition.Manual;
                BackColor = backColor;
                ForeColor = foreColor;
                Bounds = bounds;
            }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ExStyle |= NativeMethods.WS_EX_TOOLWINDOW;
                    cp.ExStyle &= ~NativeMethods.WS_EX_TOPMOST;
                    return cp;
                }
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                BindHostOwner();
            }

            protected override void SetVisibleCore(bool value)
            {
                base.SetVisibleCore(value);
                if (value && IsHandleCreated && !Disposing && !IsDisposed)
                {
                    BindHostOwner();
                    AnchorAboveHostCard();
                }
            }

            private void BindHostOwner()
            {
                if (IsHandleCreated && _hostCardHwnd != IntPtr.Zero && NativeMethods.IsWindow(_hostCardHwnd))
                {
                    if (NativeMethods.GetWindow(Handle, NativeMethods.GW_OWNER) != _hostCardHwnd)
                        NativeMethods.SetWindowLongPtr(Handle, NativeMethods.GWLP_HWNDPARENT, _hostCardHwnd);
                }
            }

            internal void AnchorAboveHostCard()
            {
                if (!IsHandleCreated || Disposing || IsDisposed || _hostCardHwnd == IntPtr.Zero) return;
                IntPtr after = ComputeInsertAfterForDesktopCard(Handle, _hostCardHwnd);
                NativeMethods.SetWindowPos(
                    Handle,
                    after,
                    0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == NativeMethods.WM_WINDOWPOSCHANGING && _hostCardHwnd != IntPtr.Zero && m.LParam != IntPtr.Zero)
                {
                    var wp = (NativeMethods.WINDOWPOS)Marshal.PtrToStructure(m.LParam, typeof(NativeMethods.WINDOWPOS));
                    if ((wp.flags & NativeMethods.SWP_NOZORDER) == 0)
                    {
                        wp.hwndInsertAfter = ComputeInsertAfterForDesktopCard(Handle, _hostCardHwnd);
                        wp.flags |= NativeMethods.SWP_NOOWNERZORDER;
                        Marshal.StructureToPtr(wp, m.LParam, false);
                    }
                }
                base.WndProc(ref m);
            }
        }

        /// <summary>
        /// Opens the unified Win11 Fluent 2 Calendar Day Note dialog.
        /// </summary>
        public static void OpenCalendarNoteEditor(FenceChromeForm form, FenceManager manager, WidgetRuntimeState state, string dateKey)
        {
            if (form.IsDisposed || !form.IsHandleCreated || string.IsNullOrWhiteSpace(dateKey)) return;
            FenceTheme theme = FenceTheme.Resolve(form.Config);
            float dpi = form.DpiScale;
            var data = form.Config.EnsureWidgetData();
            string cur;
            data.CalendarNotes.TryGetValue(dateKey, out cur);

            DateTime parsedDate;
            string dateHeader = DateTime.TryParse(dateKey, out parsedDate)
                ? string.Format("{0}月{1}日 周{2} · 日程备忘", parsedDate.Month, parsedDate.Day, WeekHeaders[(int)parsedDate.DayOfWeek])
                : (dateKey + " · 日程备忘");

            int w = (int)Math.Round(348 * dpi);
            int h = (int)Math.Round(206 * dpi);
            Rectangle bounds = ClampPopupToScreen(form, new Rectangle(
                form.Left + (form.Width - w) / 2,
                form.Top + form.HeaderHeight + (int)(12 * dpi),
                w, h));

            FluentWidgetDialogForm popup = null;
            bool closed = false;
            Action closePopup = () =>
            {
                if (closed) return;
                closed = true;
                if (popup != null)
                {
                    form.DetachInlinePopup(popup);
                    try { popup.Close(); popup.Dispose(); } catch { }
                }
                form.SendToDesktopBottom();
            };

            popup = FluentWidgetDialogs.BuildCalendarNoteDialog(
                bounds,
                theme,
                dpi,
                dateHeader,
                cur,
                val =>
                {
                    if (string.IsNullOrEmpty(val))
                        data.CalendarNotes.Remove(dateKey);
                    else
                        data.CalendarNotes[dateKey] = val;
                    state.CalendarAgendaAnimateNext = true;
                    manager.SaveConfig();
                    manager.RedrawAllScheduleWidgets();
                    form.RedrawLayeredSurface();
                    if (state.CalendarAgendaAnimating) form.StartWidgetTransitionAnimation();
                    closePopup();
                },
                () =>
                {
                    data.CalendarNotes.Remove(dateKey);
                    state.CalendarAgendaAnimateNext = true;
                    manager.SaveConfig();
                    manager.RedrawAllScheduleWidgets();
                    form.RedrawLayeredSurface();
                    if (state.CalendarAgendaAnimating) form.StartWidgetTransitionAnimation();
                    closePopup();
                },
                closePopup);

            form.AttachInlinePopup(popup);
            popup.Show();
            popup.Activate();
        }

        /// <summary>
        /// Opens the unified Win11 Fluent 2 Countdown dialog.
        /// </summary>
        public static void OpenCountdownEditor(FenceChromeForm form, FenceManager manager, CountdownItemData existing)
        {
            if (form.IsDisposed || !form.IsHandleCreated) return;
            FenceTheme theme = FenceTheme.Resolve(form.Config);
            float dpi = form.DpiScale;

            int w = (int)Math.Round(380 * dpi);
            int h = (int)Math.Round(222 * dpi);
            Rectangle bounds = ClampPopupToScreen(form, new Rectangle(
                form.Left + (form.Width - w) / 2,
                form.Top + form.HeaderHeight + (int)(10 * dpi),
                w, h));

            FluentWidgetDialogForm popup = null;
            bool closed = false;
            Action closePopup = () =>
            {
                if (closed) return;
                closed = true;
                if (popup != null)
                {
                    form.DetachInlinePopup(popup);
                    try { popup.Close(); popup.Dispose(); } catch { }
                }
                form.SendToDesktopBottom();
            };

            popup = FluentWidgetDialogs.BuildCountdownDialog(
                bounds,
                theme,
                dpi,
                existing,
                (title, dateStr) =>
                {
                    var data = form.Config.EnsureWidgetData();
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
                    manager.RedrawAllScheduleWidgets();
                    form.RedrawLayeredSurface();
                    closePopup();
                },
                existing != null ? (Action)(() =>
                {
                    var data = form.Config.EnsureWidgetData();
                    data.CountdownItems.RemoveAll(x => string.Equals(x.Id, existing.Id, StringComparison.Ordinal));
                    manager.SaveConfig();
                    manager.RedrawAllScheduleWidgets();
                    form.RedrawLayeredSurface();
                    closePopup();
                }) : null,
                closePopup);

            form.AttachInlinePopup(popup);
            popup.Show();
            popup.Activate();
        }
    }
}
