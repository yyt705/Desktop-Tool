using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Web.Script.Serialization;

namespace DeskFences
{
    public class FenceTheme
    {
        public string Id;
        public string Name;
        public Color BodyGlaze;       // Ultra-sheer liquid glass glaze on body
        public Color HeaderGlaze;     // Slightly brighter sheer glaze on header
        public Color TopCaustic;      // Curved glass top light reflection
        public Color BottomBounce;    // Soft bottom inner rim bounce light
        public Color RimTopLeft;      // Bright liquid-glass specular rim (top-left)
        public Color RimMid;          // Subtle mid-rim refraction
        public Color RimBottomRight;  // Secondary specular reflection (bottom-right)
        public Color DividerColor;    // Whisper-thin glass divider
        public Color TextColor;
        public bool TextShadow;       // Crisp subtle shadow for light text on clear glass
        public Color AccentColor;
        public bool IsLightMenu;

        // Fallback accent color if system DWM accent cannot be read
        public static readonly Color DefaultAccentColor = Color.FromArgb(0, 120, 212);
        public const string DefaultAccentHex = "#0078D4";
        public const string SystemAccentToken = "system";

        public sealed class AccentPreset
        {
            public string Value; // "" (default: follow Windows system accent) or "#RRGGBB"
            public string Name;
            public Color Swatch;
        }

        public static readonly AccentPreset[] AccentPresetList = new[]
        {
            new AccentPreset { Value = "",        Name = "跟随系统主题色（默认）", Swatch = Color.Empty },
            new AccentPreset { Value = "#1677FF", Name = "钴蓝",                   Swatch = Color.FromArgb(22, 119, 255) },
            new AccentPreset { Value = "#0078D4", Name = "天蓝",                   Swatch = Color.FromArgb(0, 120, 212) },
            new AccentPreset { Value = "#6366F1", Name = "靛紫",                   Swatch = Color.FromArgb(99, 102, 241) },
            new AccentPreset { Value = "#10B981", Name = "翠绿",                   Swatch = Color.FromArgb(16, 185, 129) },
            new AccentPreset { Value = "#F97316", Name = "橘橙",                   Swatch = Color.FromArgb(249, 115, 22) },
            new AccentPreset { Value = "#E11D48", Name = "绯红",                   Swatch = Color.FromArgb(225, 29, 72) },
            new AccentPreset { Value = "#D97706", Name = "琥珀金",                 Swatch = Color.FromArgb(217, 119, 6) },
            new AccentPreset { Value = "#64748B", Name = "石板灰",                 Swatch = Color.FromArgb(100, 116, 139) },
        };

        public static readonly KeyValuePair<string, string>[] PresetList = new[]
        {
            new KeyValuePair<string, string>("liquid_clear",    "液态透明玻璃（默认）"),
            new KeyValuePair<string, string>("liquid_ice",      "液态冰晶（浅色壁纸适配）"),
            new KeyValuePair<string, string>("liquid_obsidian", "液态深曜玻璃"),
            new KeyValuePair<string, string>("liquid_aqua",     "液态晴蓝玻璃"),
            new KeyValuePair<string, string>("liquid_champagne","液态晨曦玻璃"),
        };

        public static string ColorToHex(Color c)
        {
            return string.Format("#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B);
        }

        public static bool TryParseHexColor(string hex, out Color color)
        {
            color = Color.Empty;
            if (string.IsNullOrWhiteSpace(hex)) return false;
            string s = hex.Trim();
            if (s.StartsWith("#")) s = s.Substring(1);
            if (s.Length != 6) return false;
            int rgb;
            if (!int.TryParse(s, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out rgb))
                return false;
            color = Color.FromArgb(255, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
            return true;
        }

        public static string NormalizeAccentSetting(string accentColorHex)
        {
            if (string.IsNullOrWhiteSpace(accentColorHex)) return "";
            string trimmed = accentColorHex.Trim();
            // Legacy "system" token maps cleanly to "" (follow system accent default)
            if (string.Equals(trimmed, SystemAccentToken, StringComparison.OrdinalIgnoreCase))
                return "";
            Color parsed;
            if (TryParseHexColor(trimmed, out parsed))
                return ColorToHex(parsed);
            return "";
        }

        public static Color ResolveAccentColor(string themeId, string accentColorHex)
        {
            string norm = NormalizeAccentSetting(accentColorHex);
            Color custom;
            if (TryParseHexColor(norm, out custom))
                return custom;
            return NativeMethods.GetSystemAccentColor();
        }

        public static FenceTheme Resolve(FenceConfig cfg)
        {
            if (cfg == null) return Resolve("liquid_clear", null);
            return Resolve(cfg.ThemeId, cfg.AccentColorHex);
        }

        public static FenceTheme Resolve(string themeId, string accentColorHex = null)
        {
            Color accent = ResolveAccentColor(themeId, accentColorHex);
            switch (themeId)
            {
                case "liquid_ice":
                    return new FenceTheme
                    {
                        Id = "liquid_ice",
                        Name = "液态冰晶",
                        BodyGlaze = Color.FromArgb(64, 245, 250, 255),
                        HeaderGlaze = Color.FromArgb(178, 246, 250, 255),
                        TopCaustic = Color.FromArgb(115, 255, 255, 255),
                        BottomBounce = Color.FromArgb(48, 255, 255, 255),
                        RimTopLeft = Color.FromArgb(235, 255, 255, 255),
                        RimMid = Color.FromArgb(120, 225, 238, 255),
                        RimBottomRight = Color.FromArgb(180, 255, 255, 255),
                        DividerColor = Color.FromArgb(95, 255, 255, 255),
                        TextColor = Color.FromArgb(20, 26, 36),
                        TextShadow = false,
                        AccentColor = accent,
                        IsLightMenu = true
                    };
                case "liquid_obsidian":
                    return new FenceTheme
                    {
                        Id = "liquid_obsidian",
                        Name = "液态深曜玻璃",
                        BodyGlaze = Color.FromArgb(72, 16, 20, 30),
                        HeaderGlaze = Color.FromArgb(168, 22, 26, 38),
                        TopCaustic = Color.FromArgb(70, 255, 255, 255),
                        BottomBounce = Color.FromArgb(34, 210, 228, 255),
                        RimTopLeft = Color.FromArgb(200, 255, 255, 255),
                        RimMid = Color.FromArgb(72, 200, 220, 255),
                        RimBottomRight = Color.FromArgb(140, 220, 236, 255),
                        DividerColor = Color.FromArgb(62, 255, 255, 255),
                        TextColor = Color.FromArgb(248, 250, 255),
                        TextShadow = true,
                        AccentColor = accent,
                        IsLightMenu = false
                    };
                case "liquid_aqua":
                    return new FenceTheme
                    {
                        Id = "liquid_aqua",
                        Name = "液态晴蓝玻璃",
                        BodyGlaze = Color.FromArgb(56, 128, 198, 255),
                        HeaderGlaze = Color.FromArgb(164, 34, 88, 148),
                        TopCaustic = Color.FromArgb(85, 235, 248, 255),
                        BottomBounce = Color.FromArgb(40, 180, 230, 255),
                        RimTopLeft = Color.FromArgb(225, 235, 248, 255),
                        RimMid = Color.FromArgb(92, 165, 220, 255),
                        RimBottomRight = Color.FromArgb(160, 210, 240, 255),
                        DividerColor = Color.FromArgb(72, 220, 242, 255),
                        TextColor = Color.FromArgb(250, 253, 255),
                        TextShadow = true,
                        AccentColor = accent,
                        IsLightMenu = false
                    };
                case "liquid_champagne":
                    return new FenceTheme
                    {
                        Id = "liquid_champagne",
                        Name = "液态晨曦玻璃",
                        BodyGlaze = Color.FromArgb(56, 255, 224, 190),
                        HeaderGlaze = Color.FromArgb(162, 118, 86, 58),
                        TopCaustic = Color.FromArgb(88, 255, 248, 238),
                        BottomBounce = Color.FromArgb(38, 255, 232, 205),
                        RimTopLeft = Color.FromArgb(225, 255, 248, 238),
                        RimMid = Color.FromArgb(90, 255, 226, 194),
                        RimBottomRight = Color.FromArgb(160, 255, 240, 220),
                        DividerColor = Color.FromArgb(72, 255, 242, 226),
                        TextColor = Color.FromArgb(255, 252, 246),
                        TextShadow = true,
                        AccentColor = accent,
                        IsLightMenu = false
                    };
                case "liquid_clear":
                default:
                    // Sheer frosted Liquid Glass body (~28%) + clearly legible frosted glass title bar (~65%)
                    return new FenceTheme
                    {
                        Id = "liquid_clear",
                        Name = "液态透明玻璃",
                        BodyGlaze = Color.FromArgb(52, 246, 249, 255),
                        HeaderGlaze = Color.FromArgb(168, 244, 248, 254),
                        TopCaustic = Color.FromArgb(98, 255, 255, 255),
                        BottomBounce = Color.FromArgb(42, 255, 255, 255),
                        RimTopLeft = Color.FromArgb(228, 255, 255, 255),
                        RimMid = Color.FromArgb(88, 255, 255, 255),
                        RimBottomRight = Color.FromArgb(162, 255, 255, 255),
                        DividerColor = Color.FromArgb(86, 255, 255, 255),
                        TextColor = Color.FromArgb(22, 28, 38),
                        TextShadow = false,
                        AccentColor = accent,
                        IsLightMenu = true
                    };
            }
        }
    }

    public static class CardKinds
    {
        public const string Icons = "icons";
        public const string Calendar = "calendar";
        public const string Todo = "todo";
        public const string Note = "note";
        public const string Clock = "clock";
        public const string Countdown = "countdown";
        public const string SysMon = "sysmon";

        public sealed class CardKindInfo
        {
            public string Kind;
            public string MenuLabel;
            public string DefaultTitle;
            public string FluentGlyph;
            public Size DefaultGridSize;
            public Size MinGridSize;
            public Size MinPixelSizeDip; // Minimum readable total card pixel size at 1.0x DPI (even when double-flush!)
        }

        public static readonly CardKindInfo[] WidgetCatalog = new[]
        {
            new CardKindInfo { Kind = Calendar,  MenuLabel = "日历日程卡片",   DefaultTitle = "日历",   FluentGlyph = "\uE787", DefaultGridSize = new Size(5, 4), MinGridSize = new Size(4, 4), MinPixelSizeDip = new Size(144, 210) },
            new CardKindInfo { Kind = Todo,      MenuLabel = "待办清单卡片",   DefaultTitle = "待办",   FluentGlyph = "\uE73A", DefaultGridSize = new Size(5, 5), MinGridSize = new Size(4, 3), MinPixelSizeDip = new Size(132, 136) },
            new CardKindInfo { Kind = Note,      MenuLabel = "桌面便签卡片",   DefaultTitle = "便签",   FluentGlyph = "\uE70B", DefaultGridSize = new Size(5, 4), MinGridSize = new Size(4, 3), MinPixelSizeDip = new Size(128, 136) },
            new CardKindInfo { Kind = Clock,     MenuLabel = "时钟 / 番茄钟",  DefaultTitle = "时钟",   FluentGlyph = "\uE823", DefaultGridSize = new Size(5, 4), MinGridSize = new Size(3, 3), MinPixelSizeDip = new Size(68, 132) },
            new CardKindInfo { Kind = Countdown, MenuLabel = "倒数日卡片",     DefaultTitle = "倒数日", FluentGlyph = "\uE916", DefaultGridSize = new Size(5, 4), MinGridSize = new Size(3, 3), MinPixelSizeDip = new Size(68, 132) },
            new CardKindInfo { Kind = SysMon,    MenuLabel = "系统状态监控",   DefaultTitle = "系统",   FluentGlyph = "\uE9D9", DefaultGridSize = new Size(5, 4), MinGridSize = new Size(3, 3), MinPixelSizeDip = new Size(68, 132) },
        };

        public static string Normalize(string kind)
        {
            if (string.IsNullOrWhiteSpace(kind)) return Icons;
            string k = kind.Trim().ToLowerInvariant();
            switch (k)
            {
                case Icons:
                case Calendar:
                case Todo:
                case Note:
                case Clock:
                case Countdown:
                case SysMon:
                    return k;
                default:
                    return Icons;
            }
        }

        public static CardKindInfo FindWidgetInfo(string kind)
        {
            string norm = Normalize(kind);
            foreach (var info in WidgetCatalog)
                if (info.Kind == norm) return info;
            return null;
        }

        public static string GetDefaultTitle(string kind)
        {
            var info = FindWidgetInfo(kind);
            return info != null ? info.DefaultTitle : "新分区";
        }

        public static Size GetDefaultGridSize(string kind)
        {
            var info = FindWidgetInfo(kind);
            return info != null ? info.DefaultGridSize : new Size(5, 4);
        }

        public static Size GetMinGridSize(string kind)
        {
            var info = FindWidgetInfo(kind);
            return info != null && info.MinGridSize.Width >= 3 && info.MinGridSize.Height >= 3
                ? info.MinGridSize
                : new Size(3, 3);
        }

        public static Size GetMinPixelSizeDip(string kind)
        {
            var info = FindWidgetInfo(kind);
            return info != null && info.MinPixelSizeDip.Width > 0 && info.MinPixelSizeDip.Height > 0
                ? info.MinPixelSizeDip
                : Size.Empty;
        }

        /// <summary>
        /// Computes the effective minimum outer grid size for a card taking into account BOTH
        /// its structural MinGridSize AND its minimum readable logical pixel size under the
        /// specified horizontal flush state (compactLeft / compactRight). When sandwiched on
        /// both sides, sidePad disappears (width = InnerCols * CellWidth); if a narrow icon
        /// grid would push the card below MinPixelSizeDip, this raises min OuterCols/OuterRows.
        /// </summary>
        public static Size GetEffectiveMinGridSize(
            string kind, DesktopGridMetrics metrics, float dpi, bool compactLeft, bool compactRight)
        {
            Size minGrid = GetMinGridSize(kind);
            Size minDip = GetMinPixelSizeDip(kind);
            if (minDip.IsEmpty || metrics.CellWidth <= 0 || metrics.CellHeight <= 0)
                return minGrid;

            float d = Math.Max(1f, dpi);
            int reqW = (int)Math.Ceiling(minDip.Width * d);
            int reqH = (int)Math.Ceiling(minDip.Height * d);
            int sidePad = Math.Max(14, (int)Math.Round(metrics.CellWidth * 0.32));
            int extraW = (compactLeft ? 0 : sidePad) + (compactRight ? 0 : sidePad);
            int headerH = Math.Min(Math.Max(34, metrics.CellHeight - 16), Math.Max(38, (int)Math.Round(42 * d)));
            int bottomPad = Math.Max(10, (int)Math.Round(metrics.CellHeight * 0.16));
            int topGap = Math.Max(8, (int)Math.Round(metrics.CellHeight * 0.18));
            int extraH = headerH + topGap + bottomPad;

            int needInnerCols = Math.Max(1, (int)Math.Ceiling(Math.Max(1, reqW - extraW) / (double)metrics.CellWidth));
            int needInnerRows = Math.Max(1, (int)Math.Ceiling(Math.Max(1, reqH - extraH) / (double)metrics.CellHeight));
            return new Size(
                Math.Max(minGrid.Width, needInnerCols + 2),
                Math.Max(minGrid.Height, needInnerRows + 2));
        }
    }

    public class TodoItemData
    {
        public string Id { get; set; }
        public string Text { get; set; }
        public bool Done { get; set; }
        public int Priority { get; set; } // 0=normal, 1=high, 2=urgent

        public TodoItemData()
        {
            Id = Guid.NewGuid().ToString("N");
            Text = "";
        }
    }

    public class CountdownItemData
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string TargetDate { get; set; } // yyyy-MM-dd

        public CountdownItemData()
        {
            Id = Guid.NewGuid().ToString("N");
            Title = "";
            TargetDate = DateTime.Today.AddDays(7).ToString("yyyy-MM-dd");
        }
    }

    public class WidgetCardData
    {
        public List<TodoItemData> TodoItems { get; set; }
        public string NoteText { get; set; }
        public Dictionary<string, string> CalendarNotes { get; set; }
        public List<CountdownItemData> CountdownItems { get; set; }
        public string ClockMode { get; set; } // "clock" or "pomodoro"
        public int PomodoroWorkMinutes { get; set; }
        public int PomodoroBreakMinutes { get; set; }
        public int PomodoroCompletedToday { get; set; }
        public string PomodoroCompletedDate { get; set; }

        public WidgetCardData()
        {
            TodoItems = new List<TodoItemData>();
            NoteText = "";
            CalendarNotes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            CountdownItems = new List<CountdownItemData>();
            ClockMode = "clock";
            PomodoroWorkMinutes = 25;
            PomodoroBreakMinutes = 5;
            PomodoroCompletedToday = 0;
            PomodoroCompletedDate = DateTime.Today.ToString("yyyy-MM-dd");
        }

        public void Normalize()
        {
            if (TodoItems == null) TodoItems = new List<TodoItemData>();
            TodoItems.RemoveAll(it => it == null || string.IsNullOrWhiteSpace(it.Text));
            foreach (var it in TodoItems)
            {
                if (string.IsNullOrWhiteSpace(it.Id)) it.Id = Guid.NewGuid().ToString("N");
                it.Priority = Math.Max(0, Math.Min(2, it.Priority));
            }
            if (NoteText == null) NoteText = "";
            var normCal = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (CalendarNotes != null)
            {
                foreach (var kv in CalendarNotes)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                        normCal[kv.Key.Trim()] = kv.Value.Trim();
                }
            }
            CalendarNotes = normCal;
            if (CountdownItems == null) CountdownItems = new List<CountdownItemData>();
            CountdownItems.RemoveAll(it => it == null || string.IsNullOrWhiteSpace(it.Title));
            foreach (var it in CountdownItems)
            {
                if (string.IsNullOrWhiteSpace(it.Id)) it.Id = Guid.NewGuid().ToString("N");
                DateTime parsed;
                if (string.IsNullOrWhiteSpace(it.TargetDate) || !DateTime.TryParse(it.TargetDate, out parsed))
                    it.TargetDate = DateTime.Today.ToString("yyyy-MM-dd");
                else
                    it.TargetDate = parsed.ToString("yyyy-MM-dd");
            }
            if (!string.Equals(ClockMode, "pomodoro", StringComparison.OrdinalIgnoreCase))
                ClockMode = "clock";
            else
                ClockMode = "pomodoro";
            if (PomodoroWorkMinutes < 1 || PomodoroWorkMinutes > 180) PomodoroWorkMinutes = 25;
            if (PomodoroBreakMinutes < 1 || PomodoroBreakMinutes > 60) PomodoroBreakMinutes = 5;
            if (PomodoroCompletedToday < 0) PomodoroCompletedToday = 0;
            if (string.IsNullOrWhiteSpace(PomodoroCompletedDate))
                PomodoroCompletedDate = DateTime.Today.ToString("yyyy-MM-dd");
        }

        public static WidgetCardData CreateStarterData(string kind)
        {
            var data = new WidgetCardData();
            switch (CardKinds.Normalize(kind))
            {
                case CardKinds.Todo:
                    data.TodoItems.Add(new TodoItemData { Text = "点击左侧圆圈勾选完成", Priority = 1 });
                    data.TodoItems.Add(new TodoItemData { Text = "点击右上角「+ 添加」记录新待办", Priority = 0 });
                    break;
                case CardKinds.Note:
                    data.NoteText = "点击此处直接编辑桌面便签…\r\n支持多行速记与滚轮浏览。";
                    break;
                case CardKinds.Countdown:
                    var nextYear = new DateTime(DateTime.Today.Year + 1, 1, 1);
                    data.CountdownItems.Add(new CountdownItemData
                    {
                        Title = nextYear.Year + " 年元旦",
                        TargetDate = nextYear.ToString("yyyy-MM-dd")
                    });
                    break;
            }
            return data;
        }
    }

    public class FenceConfig
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string CardKind { get; set; }
        public int OuterCol { get; set; }
        public int OuterRow { get; set; }
        public int OuterCols { get; set; }
        public int OuterRows { get; set; }
        public string ThemeId { get; set; }
        public string AccentColorHex { get; set; } // "" (default Alipay Blue #1677FF), "#RRGGBB", or "system"
        public double BackdropOpacity { get; set; } // Legacy scalar (0.0..1.6); kept synced with GlassOpacityPercent
        public int? GlassOpacityPercent { get; set; } // Smooth user-facing 0..100% opacity
        public double HeaderOpacity { get; set; }
        public List<string> MemberIconNames { get; set; }
        public List<string> MemberIconIds { get; set; }
        public Dictionary<string, string> MemberParsingNames { get; set; }
        public WidgetCardData WidgetData { get; set; }

        [System.Web.Script.Serialization.ScriptIgnore]
        public bool IsWidgetCard
        {
            get { return !string.IsNullOrEmpty(CardKind) && !string.Equals(CardKind, CardKinds.Icons, StringComparison.OrdinalIgnoreCase); }
        }

        [System.Web.Script.Serialization.ScriptIgnore]
        public int MinOuterCols
        {
            get { return CardKinds.GetMinGridSize(CardKind).Width; }
        }

        [System.Web.Script.Serialization.ScriptIgnore]
        public int MinOuterRows
        {
            get { return CardKinds.GetMinGridSize(CardKind).Height; }
        }

        [System.Web.Script.Serialization.ScriptIgnore]
        public int EffectiveOpacityPercent
        {
            get
            {
                if (GlassOpacityPercent.HasValue)
                    return Math.Max(0, Math.Min(100, GlassOpacityPercent.Value));
                if (BackdropOpacity <= 0.01) return 0;
                double baseScale = IsWidgetCard ? 60.0 : 30.0;
                return Math.Max(1, Math.Min(100, (int)Math.Round(BackdropOpacity * baseScale)));
            }
        }

        public void SetOpacityPercent(int percent)
        {
            int clamped = Math.Max(0, Math.Min(100, percent));
            GlassOpacityPercent = clamped;
            BackdropOpacity = clamped == 0 ? 0.0 : Math.Round(clamped / 100.0, 2);
        }

        public WidgetCardData EnsureWidgetData()
        {
            if (WidgetData == null) WidgetData = new WidgetCardData();
            WidgetData.Normalize();
            return WidgetData;
        }

        public FenceConfig()
        {
            Id = Guid.NewGuid().ToString("N");
            Title = "新分区";
            CardKind = CardKinds.Icons;
            OuterCol = 1;
            OuterRow = 0;
            OuterCols = 5;
            OuterRows = 4;
            ThemeId = "liquid_clear";
            AccentColorHex = "";
            BackdropOpacity = 1.0;
            GlassOpacityPercent = null;
            HeaderOpacity = 1.0;
            MemberIconNames = new List<string>();
            MemberIconIds = new List<string>();
            MemberParsingNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        public bool IsInOuterRect(int col, int row)
        {
            return col >= OuterCol && col < OuterCol + OuterCols &&
                   row >= OuterRow && row < OuterRow + OuterRows;
        }

        public bool IsInInnerRect(int col, int row)
        {
            return col >= OuterCol + 1 && col < OuterCol + OuterCols - 1 &&
                   row >= OuterRow + 1 && row < OuterRow + OuterRows - 1;
        }

        public bool IsOnBorderRing(int col, int row)
        {
            return IsInOuterRect(col, row) && !IsInInnerRect(col, row);
        }

        /// <summary>
        /// Cells strictly claimed by this fence's inner area, top title bar, and bottom rim (InnerCols x OuterRows).
        /// Left and right outer side columns are adaptive: spacious when empty, compact when occupied by a
        /// flush neighbor fence, desktop icon, or monitor edge.
        /// </summary>
        public bool IsInRequiredFootprint(int col, int row)
        {
            return col >= OuterCol + 1 && col < OuterCol + OuterCols - 1 &&
                   row >= OuterRow && row < OuterRow + OuterRows;
        }

        public bool IsInLeftSideColumn(int col, int row)
        {
            return col == OuterCol && row >= OuterRow && row < OuterRow + OuterRows;
        }

        public bool IsInRightSideColumn(int col, int row)
        {
            return col == OuterCol + OuterCols - 1 && row >= OuterRow && row < OuterRow + OuterRows;
        }

        /// <summary>
        /// Grid-level overlap test between two zones.
        /// Horizontally adjacent zones may sit flush side-by-side (0 empty columns between their inner icon columns;
        /// their touching glass border rims tuck cleanly to a crisp 2px hairline channel).
        /// Vertically stacked zones still share 1 reserved row for the lower zone's title bar.
        /// </summary>
        public static bool GridRectsOverlap(
            int colA, int rowA, int colsA, int rowsA,
            int colB, int rowB, int colsB, int rowsB)
        {
            bool overlapX = (colA + 1 < colB + colsB - 1) && (colB + 1 < colA + colsA - 1);
            bool overlapY = (rowA + 1 < rowB + rowsB) && (rowB + 1 < rowA + rowsA);
            return overlapX && overlapY;
        }

        /// <summary>
        /// Returns true when two zones sit directly flush side-by-side (0 empty columns between their inner
        /// icon columns) and overlap vertically in visual span so their shared vertical edges must tuck.
        /// </summary>
        public static bool AreHorizontallyFlush(
            int colA, int rowA, int colsA, int rowsA,
            int colB, int rowB, int colsB, int rowsB,
            out bool aIsLeftOfB)
        {
            aIsLeftOfB = false;
            bool overlapY = (rowA + 1 < rowB + rowsB) && (rowB + 1 < rowA + rowsA);
            if (!overlapY) return false;

            if (colA + colsA - 1 == colB + 1)
            {
                aIsLeftOfB = true;
                return true;
            }
            if (colB + colsB - 1 == colA + 1)
            {
                aIsLeftOfB = false;
                return true;
            }
            return false;
        }

        public bool OverlapsGrid(FenceConfig other)
        {
            if (other == null) return false;
            return GridRectsOverlap(OuterCol, OuterRow, OuterCols, OuterRows, other.OuterCol, other.OuterRow, other.OuterCols, other.OuterRows);
        }
    }

    public class CellOffset
    {
        public int Col { get; set; }
        public int Row { get; set; }
    }

    public class MonitorGridSnapshot
    {
        public int Left { get; set; }
        public int Top { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }

        public Rectangle ToRectangle()
        {
            return new Rectangle(Left, Top, Width, Height);
        }

        public static MonitorGridSnapshot FromRectangle(Rectangle r)
        {
            return new MonitorGridSnapshot { Left = r.Left, Top = r.Top, Width = r.Width, Height = r.Height };
        }
    }

    public class FenceProfileLayout
    {
        public int OuterCol { get; set; }
        public int OuterRow { get; set; }
        public int OuterCols { get; set; }
        public int OuterRows { get; set; }
        public Dictionary<string, CellOffset> MemberSlots { get; set; }

        public FenceProfileLayout()
        {
            MemberSlots = new Dictionary<string, CellOffset>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public class DisplayProfile
    {
        public string Key { get; set; }
        public string Label { get; set; }
        public List<MonitorGridSnapshot> Areas { get; set; }
        public Dictionary<string, FenceProfileLayout> Fences { get; set; }
        public Dictionary<string, CellOffset> LooseIcons { get; set; }
        public bool AutoGenerated { get; set; }
        public long LastUsedUtcTicks { get; set; }

        public DisplayProfile()
        {
            Areas = new List<MonitorGridSnapshot>();
            Fences = new Dictionary<string, FenceProfileLayout>(StringComparer.OrdinalIgnoreCase);
            LooseIcons = new Dictionary<string, CellOffset>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public class AppConfig
    {
        private bool _loadedLegacyMembers;
        public List<FenceConfig> Fences { get; set; }
        public bool Locked { get; set; }
        public string ActiveProfileKey { get; set; }
        public Dictionary<string, DisplayProfile> DisplayProfiles { get; set; }
        public string GlobalThemeId { get; set; }
        public string GlobalAccentColorHex { get; set; }
        public int? GlobalOpacityPercent { get; set; }

        public AppConfig()
        {
            Fences = new List<FenceConfig>();
            Locked = false;
            DisplayProfiles = new Dictionary<string, DisplayProfile>(StringComparer.OrdinalIgnoreCase);
            GlobalThemeId = null;
            GlobalAccentColorHex = null;
            GlobalOpacityPercent = null;
        }

        public static string GetConfigPath()
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fences_config.json");
        }

        public static AppConfig Load() { return Load(GetConfigPath()); }

        internal static AppConfig Load(string path)
        {
            string json;
            try { json = File.ReadAllText(path, System.Text.Encoding.UTF8); }
            catch (FileNotFoundException) { return null; }
            try
            {
                var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var cfg = ser.Deserialize<AppConfig>(json);
                if (cfg == null) throw new InvalidDataException("配置文件为空。");
                if (cfg.Fences == null) cfg.Fences = new List<FenceConfig>();
                var claimedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var f in cfg.Fences)
                {
                    f.CardKind = CardKinds.Normalize(f.CardKind);
                    Size defSz = CardKinds.GetDefaultGridSize(f.CardKind);
                    if (f.OuterCols < 3) f.OuterCols = defSz.Width;
                    else if (f.OuterCols < f.MinOuterCols) f.OuterCols = f.MinOuterCols;
                    if (f.OuterRows < 3) f.OuterRows = defSz.Height;
                    else if (f.OuterRows < f.MinOuterRows) f.OuterRows = f.MinOuterRows;
                    if (f.MemberIconNames == null) f.MemberIconNames = new List<string>();
                    if (f.MemberIconIds == null) f.MemberIconIds = new List<string>();
                    f.MemberParsingNames = f.MemberParsingNames == null
                        ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                        : new Dictionary<string, string>(f.MemberParsingNames, StringComparer.OrdinalIgnoreCase);
                    if (f.IsWidgetCard)
                    {
                        f.MemberIconIds.Clear();
                        f.MemberIconNames.Clear();
                        f.MemberParsingNames.Clear();
                        f.EnsureWidgetData();
                    }
                    else
                    {
                        f.MemberIconIds.RemoveAll(id => string.IsNullOrWhiteSpace(id) || !claimedIds.Add(id));
                        f.MemberIconNames.RemoveAll(string.IsNullOrWhiteSpace);
                        if (f.MemberIconNames.Count > 0) cfg._loadedLegacyMembers = true;
                    }
                    if (string.IsNullOrEmpty(f.ThemeId) || !f.ThemeId.StartsWith("liquid_"))
                        f.ThemeId = "liquid_clear";
                    f.AccentColorHex = FenceTheme.NormalizeAccentSetting(f.AccentColorHex);
                    if (f.BackdropOpacity < 0.0 || f.BackdropOpacity > 1.6) f.BackdropOpacity = 1.0;
                    if (f.GlassOpacityPercent.HasValue)
                        f.GlassOpacityPercent = Math.Max(0, Math.Min(100, f.GlassOpacityPercent.Value));
                    f.HeaderOpacity = 1.0;
                }
                bool hasExplicitGlobalTheme = !string.IsNullOrEmpty(cfg.GlobalThemeId) && cfg.GlobalThemeId.StartsWith("liquid_");
                bool hasExplicitGlobalAccent = cfg.GlobalAccentColorHex != null;
                bool hasExplicitGlobalOpacity = cfg.GlobalOpacityPercent.HasValue;
                if (hasExplicitGlobalOpacity)
                    cfg.GlobalOpacityPercent = Math.Max(0, Math.Min(100, cfg.GlobalOpacityPercent.Value));
                if (hasExplicitGlobalAccent)
                    cfg.GlobalAccentColorHex = FenceTheme.NormalizeAccentSetting(cfg.GlobalAccentColorHex);
                if (!hasExplicitGlobalTheme)
                    cfg.GlobalThemeId = cfg.Fences.Count > 0 ? cfg.Fences[0].ThemeId : "liquid_clear";
                if (!hasExplicitGlobalAccent)
                {
                    string inferredAccent = "";
                    foreach (var f in cfg.Fences)
                    {
                        if (!string.IsNullOrEmpty(f.AccentColorHex)) { inferredAccent = f.AccentColorHex; break; }
                    }
                    cfg.GlobalAccentColorHex = inferredAccent;
                }
                if (hasExplicitGlobalTheme || hasExplicitGlobalAccent || hasExplicitGlobalOpacity)
                {
                    foreach (var f in cfg.Fences)
                    {
                        if (hasExplicitGlobalTheme) f.ThemeId = cfg.GlobalThemeId;
                        if (hasExplicitGlobalAccent) f.AccentColorHex = cfg.GlobalAccentColorHex;
                        if (hasExplicitGlobalOpacity) f.SetOpacityPercent(cfg.GlobalOpacityPercent.Value);
                    }
                }
                var normalizedProfiles = new Dictionary<string, DisplayProfile>(StringComparer.OrdinalIgnoreCase);
                if (cfg.DisplayProfiles != null)
                {
                    foreach (var kv in cfg.DisplayProfiles)
                    {
                        if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value == null) continue;
                        var p = kv.Value;
                        if (string.IsNullOrWhiteSpace(p.Key)) p.Key = kv.Key;
                        if (p.Areas == null) p.Areas = new List<MonitorGridSnapshot>();
                        var normFences = new Dictionary<string, FenceProfileLayout>(StringComparer.OrdinalIgnoreCase);
                        if (p.Fences != null)
                        {
                            foreach (var fk in p.Fences)
                            {
                                if (string.IsNullOrWhiteSpace(fk.Key) || fk.Value == null) continue;
                                var fl = fk.Value;
                                if (fl.OuterCols < 3) fl.OuterCols = 5;
                                if (fl.OuterRows < 3) fl.OuterRows = 4;
                                var normSlots = new Dictionary<string, CellOffset>(StringComparer.OrdinalIgnoreCase);
                                if (fl.MemberSlots != null)
                                {
                                    foreach (var sk in fl.MemberSlots)
                                    {
                                        if (!string.IsNullOrWhiteSpace(sk.Key) && sk.Value != null)
                                            normSlots[sk.Key] = sk.Value;
                                    }
                                }
                                fl.MemberSlots = normSlots;
                                normFences[fk.Key] = fl;
                            }
                        }
                        p.Fences = normFences;
                        var normLoose = new Dictionary<string, CellOffset>(StringComparer.OrdinalIgnoreCase);
                        if (p.LooseIcons != null)
                        {
                            foreach (var lk in p.LooseIcons)
                            {
                                if (!string.IsNullOrWhiteSpace(lk.Key) && lk.Value != null)
                                    normLoose[lk.Key] = lk.Value;
                            }
                        }
                        p.LooseIcons = normLoose;
                        normalizedProfiles[p.Key] = p;
                    }
                }
                cfg.DisplayProfiles = normalizedProfiles;
                return cfg;
            }
            catch (Exception ex)
            {
                throw new InvalidDataException("无法读取分区配置：" + path, ex);
            }
        }

        public void Save() { Save(GetConfigPath()); }

        internal void Save(string path)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                string json = ser.Serialize(this);
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false)))
                {
                    writer.Write(json);
                    writer.Flush();
                    stream.Flush(true);
                }
                if (File.Exists(path))
                {
                    string backup = Path.ChangeExtension(path, "legacy.json");
                    File.Replace(temp, path, _loadedLegacyMembers && !File.Exists(backup) ? backup : null);
                    _loadedLegacyMembers = false;
                }
                else File.Move(temp, path);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }
}
