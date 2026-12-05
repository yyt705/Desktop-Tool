using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace DeskFences
{
    public enum CardStyleKind
    {
        Win11Acrylic,    // Windows 11 Fluent Acrylic (8 DIP corners + milky frosted surface + isotropic micro-grain + neutral 1px rim)
        LiquidGlass,     // Apple iOS 26 optical Liquid Glass (10 DIP G^2 corners + curved lens refraction + RGB dispersion + Fresnel rim)
        Skeuomorphic,    // Tactile 3D physical cards (brushed aluminum linen / stitched walnut leather with sculpted bevels & textures)
        WarmPaper,       // Editorial stationery index card (4 DIP corners + warm ivory paper + double sepia ruled hairline)
        NeoBrutalism,    // Bold 6 DIP graphic pop cards (thick ink outline + crisp hard offset drop shadow)
        SharpIndustrial  // Crisp 2 DIP architectural sharp corners (Swiss Bauhaus accent bar / blueprint L-brackets)
    }

    public class FenceTheme
    {
        public string Id;
        public string Name;
        public CardStyleKind StyleKind;
        public int CornerRadiusDip = 10; // Style-specific outer corner radius in DIP (2=sharp, 4=paper, 6=pop, 8=Win11, 10=Liquid Glass/walnut, 12=linen)
        public int RecommendedTransparencyPercent { get { return GetRecommendedTransparencyPercent(Id); } }
        public Color BodyGlaze;       // Base surface glaze tint on body
        public Color HeaderGlaze;     // Slightly brighter glaze on header
        public Color TopCaustic;      // Curved glass top light reflection
        public Color BottomBounce;    // Soft bottom inner rim bounce light
        public Color RimTopLeft;      // Bright directional specular rim (top-left)
        public Color RimMid;          // Subtle mid-rim refraction
        public Color RimBottomRight;  // Secondary specular reflection (bottom-right)
        public Color DividerColor;    // Whisper-thin header/body divider
        public Color TextColor;
        public Color BodyTextColor;   // Optional body ink override for dual-polarity cards (e.g. dark leather header + cream parchment body)
        public bool TextShadow;       // Crisp subtle shadow for light text on dark/vivid glass
        public Color AccentColor;
        public bool IsLightMenu;

        public Color EffectiveBodyTextColor
        {
            get { return BodyTextColor.IsEmpty ? TextColor : BodyTextColor; }
        }

        public int GetCornerRadius(float dpiScale)
        {
            float d = Math.Max(1f, dpiScale);
            if (CornerRadiusDip <= 2) return Math.Max(1, (int)Math.Round(CornerRadiusDip * d));
            return Math.Max(2, (int)Math.Round(CornerRadiusDip * d));
        }

        public sealed class StyleGroup
        {
            public string Key;
            public string Name;
            public string PreviewThemeId;
            public CardStyleKind Kind;
            public bool StartsNewSection;
            public KeyValuePair<string, string>[] Variants;
        }

        public static readonly KeyValuePair<string, string>[] LiquidGlassColors = new[]
        {
            new KeyValuePair<string, string>("liquid_clear",     "清透玻璃（默认）"),
            new KeyValuePair<string, string>("liquid_obsidian",  "深空黑曜"),
            new KeyValuePair<string, string>("liquid_aqua",      "晴海蔚蓝"),
            new KeyValuePair<string, string>("liquid_champagne", "晨曦香槟"),
            new KeyValuePair<string, string>("liquid_rose",      "樱绯粉晶"),
            new KeyValuePair<string, string>("liquid_emerald",   "翠岚玉绿"),
        };

        public static readonly KeyValuePair<string, string>[] AcrylicVariants = new[]
        {
            new KeyValuePair<string, string>("acrylic_auto",  "跟随系统（浅/深）"),
            new KeyValuePair<string, string>("acrylic_light", "浅色磨砂"),
            new KeyValuePair<string, string>("acrylic_dark",  "深色磨砂"),
        };

        public static readonly KeyValuePair<string, string>[] TactileVariants = new[]
        {
            new KeyValuePair<string, string>("skeuo_linen",  "拉丝金属 · 亚麻"),
            new KeyValuePair<string, string>("skeuo_walnut", "胡桃木 · 缝线皮革"),
            new KeyValuePair<string, string>("paper_warm",   "暖白纸张 · 索引卡"),
        };

        public static readonly KeyValuePair<string, string>[] GraphicVariants = new[]
        {
            new KeyValuePair<string, string>("brutal_cream",    "波普奶油"),
            new KeyValuePair<string, string>("brutal_dark",     "暗夜赛博"),
            new KeyValuePair<string, string>("sharp_bauhaus",   "瑞士极简"),
            new KeyValuePair<string, string>("sharp_blueprint", "建筑蓝图"),
        };

        // Curated 4-category commercial-grade catalog (16 unmistakably distinct styles):
        //   Section 1 (Glass):    液态玻璃 (optical refractive lens), 磨砂亚克力 (frosted micro-grain)
        //   Section 2 (Surface):  实体材质 (metal/leather/paper),     平面设计 (Pop / Cyber / Swiss / Blueprint)
        public static readonly StyleGroup[] StyleCatalog = new[]
        {
            new StyleGroup { Key = "liquid",  Name = "液态玻璃",   PreviewThemeId = "liquid_clear", Kind = CardStyleKind.LiquidGlass,  Variants = LiquidGlassColors },
            new StyleGroup { Key = "acrylic", Name = "磨砂亚克力", PreviewThemeId = "acrylic_auto", Kind = CardStyleKind.Win11Acrylic, Variants = AcrylicVariants },
            new StyleGroup { Key = "tactile", Name = "实体材质",   PreviewThemeId = "skeuo_linen",  Kind = CardStyleKind.Skeuomorphic, StartsNewSection = true, Variants = TactileVariants },
            new StyleGroup { Key = "graphic", Name = "平面设计",   PreviewThemeId = "brutal_cream", Kind = CardStyleKind.NeoBrutalism, Variants = GraphicVariants },
        };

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
            new KeyValuePair<string, string>("liquid_clear",     "清透玻璃（默认）"),
            new KeyValuePair<string, string>("liquid_obsidian",  "深空黑曜"),
            new KeyValuePair<string, string>("liquid_aqua",      "晴海蔚蓝"),
            new KeyValuePair<string, string>("liquid_champagne", "晨曦香槟"),
            new KeyValuePair<string, string>("liquid_rose",      "樱绯粉晶"),
            new KeyValuePair<string, string>("liquid_emerald",   "翠岚玉绿"),
            new KeyValuePair<string, string>("acrylic_auto",     "跟随系统亚克力"),
            new KeyValuePair<string, string>("acrylic_light",    "浅色磨砂"),
            new KeyValuePair<string, string>("acrylic_dark",     "深色磨砂"),
            new KeyValuePair<string, string>("skeuo_linen",      "拉丝金属 · 亚麻"),
            new KeyValuePair<string, string>("skeuo_walnut",     "胡桃木 · 缝线皮革"),
            new KeyValuePair<string, string>("paper_warm",       "暖白纸张 · 索引卡"),
            new KeyValuePair<string, string>("brutal_cream",     "波普奶油"),
            new KeyValuePair<string, string>("brutal_dark",      "暗夜赛博"),
            new KeyValuePair<string, string>("sharp_bauhaus",    "瑞士极简"),
            new KeyValuePair<string, string>("sharp_blueprint",  "建筑蓝图"),
        };

        public static string GetShortDisplayName(string themeId)
        {
            string norm = NormalizeThemeId(themeId);
            switch (norm)
            {
                case "liquid_clear":     return "清透玻璃";
                case "liquid_obsidian":  return "深空黑曜";
                case "liquid_aqua":      return "晴海蔚蓝";
                case "liquid_champagne": return "晨曦香槟";
                case "liquid_rose":      return "樱绯粉晶";
                case "liquid_emerald":   return "翠岚玉绿";
                case "acrylic_auto":     return "自动亚克力";
                case "acrylic_light":    return "浅色磨砂";
                case "acrylic_dark":     return "深色磨砂";
                case "skeuo_linen":      return "拉丝亚麻";
                case "skeuo_walnut":     return "胡桃皮质";
                case "paper_warm":       return "暖白纸感";
                case "brutal_cream":     return "波普奶油";
                case "brutal_dark":      return "暗夜赛博";
                case "sharp_bauhaus":    return "瑞士极简";
                case "sharp_blueprint":  return "建筑蓝图";
                default:                 return "清透玻璃";
            }
        }

        /// <summary>
        /// Returns the most visually balanced user-facing Transparency percentage (0% = solid, 100% = clear)
        /// tailored to each style's optical shader and material grammar. Automatically synced when switching styles.
        /// </summary>
        public static int GetRecommendedTransparencyPercent(string themeId)
        {
            string norm = NormalizeThemeId(themeId);
            switch (norm)
            {
                case "acrylic_auto":
                case "acrylic_light":
                case "acrylic_dark":
                    return 45; // Win11 Fluent Acrylic crisp frosted micro-grain translucency
                case "liquid_clear":
                case "liquid_obsidian":
                case "liquid_aqua":
                case "liquid_champagne":
                case "liquid_rose":
                case "liquid_emerald":
                    return 35; // Apple iOS 26 crystal-clear curved lens sweet spot
                case "skeuo_linen":
                    return 8;  // Brushed aluminum & linen tactile craft
                case "skeuo_walnut":
                    return 5;  // Stitched walnut leather & warm parchment
                case "paper_warm":
                    return 10; // Editorial warm stationery paper
                case "sharp_bauhaus":
                    return 10; // Crisp Swiss modernist geometric surface
                case "sharp_blueprint":
                    return 12; // Deep architectural blueprint paper
                case "brutal_cream":
                case "brutal_dark":
                    return 0;  // Neo-Brutalism bold opaque pop block & crisp ink border
                default:
                    return 35;
            }
        }

        public static bool IsValidThemeId(string themeId)
        {
            if (string.IsNullOrWhiteSpace(themeId)) return false;
            foreach (var kv in PresetList)
                if (string.Equals(kv.Key, themeId.Trim(), StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        public static string NormalizeThemeId(string themeId)
        {
            if (string.IsNullOrWhiteSpace(themeId)) return "liquid_clear";
            string t = themeId.Trim();
            foreach (var kv in PresetList)
                if (string.Equals(kv.Key, t, StringComparison.OrdinalIgnoreCase))
                    return kv.Key;
            // Backward-compatible migration for retired look-alike presets
            switch (t.ToLowerInvariant())
            {
                case "liquid_ice":
                    return "liquid_clear";
                case "win11_mica_auto":
                case "win11_mica_tint":
                    return "acrylic_auto";
                case "win11_mica_light":
                case "minimal_light":
                case "skeuo_neumorph":
                case "frameless_clean":
                    return "acrylic_light";
                case "win11_mica_dark":
                case "minimal_dark":
                case "skeuo_neumorph_dark":
                    return "acrylic_dark";
                default:
                    return "liquid_clear";
            }
        }

        public static bool ThemeMatchesGroup(string themeId, StyleGroup group)
        {
            if (group == null || group.Variants == null) return false;
            string norm = NormalizeThemeId(themeId);
            foreach (var v in group.Variants)
                if (string.Equals(v.Key, norm, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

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
            string norm = NormalizeThemeId(themeId);
            switch (norm)
            {
                case "liquid_obsidian":
                    return new FenceTheme
                    {
                        Id = "liquid_obsidian",
                        Name = "深空黑曜",
                        StyleKind = CardStyleKind.LiquidGlass,
                        CornerRadiusDip = 10,
                        BodyGlaze = Color.FromArgb(38, 12, 16, 26),
                        HeaderGlaze = Color.FromArgb(50, 16, 20, 32),
                        TopCaustic = Color.FromArgb(108, 255, 255, 255),
                        BottomBounce = Color.FromArgb(48, 188, 218, 255),
                        RimTopLeft = Color.FromArgb(236, 255, 255, 255),
                        RimMid = Color.FromArgb(42, 186, 212, 255),
                        RimBottomRight = Color.FromArgb(104, 178, 206, 255),
                        DividerColor = Color.FromArgb(48, 255, 255, 255),
                        TextColor = Color.FromArgb(250, 252, 255),
                        TextShadow = true,
                        AccentColor = accent,
                        IsLightMenu = false
                    };
                case "liquid_aqua":
                    return new FenceTheme
                    {
                        Id = "liquid_aqua",
                        Name = "晴海蔚蓝",
                        StyleKind = CardStyleKind.LiquidGlass,
                        CornerRadiusDip = 10,
                        BodyGlaze = Color.FromArgb(30, 82, 182, 255),
                        HeaderGlaze = Color.FromArgb(42, 68, 164, 246),
                        TopCaustic = Color.FromArgb(128, 236, 250, 255),
                        BottomBounce = Color.FromArgb(56, 148, 222, 255),
                        RimTopLeft = Color.FromArgb(246, 240, 252, 255),
                        RimMid = Color.FromArgb(48, 162, 224, 255),
                        RimBottomRight = Color.FromArgb(114, 152, 218, 255),
                        DividerColor = Color.FromArgb(56, 226, 246, 255),
                        TextColor = Color.FromArgb(250, 253, 255),
                        TextShadow = true,
                        AccentColor = accent,
                        IsLightMenu = false
                    };
                case "liquid_champagne":
                    return new FenceTheme
                    {
                        Id = "liquid_champagne",
                        Name = "晨曦香槟",
                        StyleKind = CardStyleKind.LiquidGlass,
                        CornerRadiusDip = 10,
                        BodyGlaze = Color.FromArgb(30, 255, 218, 176),
                        HeaderGlaze = Color.FromArgb(42, 248, 204, 158),
                        TopCaustic = Color.FromArgb(130, 255, 250, 240),
                        BottomBounce = Color.FromArgb(52, 255, 224, 186),
                        RimTopLeft = Color.FromArgb(246, 255, 250, 240),
                        RimMid = Color.FromArgb(46, 255, 226, 190),
                        RimBottomRight = Color.FromArgb(114, 255, 222, 184),
                        DividerColor = Color.FromArgb(56, 255, 244, 228),
                        TextColor = Color.FromArgb(255, 252, 246),
                        TextShadow = true,
                        AccentColor = accent,
                        IsLightMenu = false
                    };
                case "liquid_rose":
                    return new FenceTheme
                    {
                        Id = "liquid_rose",
                        Name = "樱绯粉晶",
                        StyleKind = CardStyleKind.LiquidGlass,
                        CornerRadiusDip = 10,
                        BodyGlaze = Color.FromArgb(30, 255, 198, 224),
                        HeaderGlaze = Color.FromArgb(42, 248, 182, 212),
                        TopCaustic = Color.FromArgb(132, 255, 245, 250),
                        BottomBounce = Color.FromArgb(54, 255, 210, 232),
                        RimTopLeft = Color.FromArgb(248, 255, 246, 252),
                        RimMid = Color.FromArgb(48, 255, 206, 228),
                        RimBottomRight = Color.FromArgb(116, 255, 204, 226),
                        DividerColor = Color.FromArgb(56, 255, 238, 246),
                        TextColor = Color.FromArgb(255, 250, 253),
                        TextShadow = true,
                        AccentColor = accent,
                        IsLightMenu = false
                    };
                case "liquid_emerald":
                    return new FenceTheme
                    {
                        Id = "liquid_emerald",
                        Name = "翠岚玉绿",
                        StyleKind = CardStyleKind.LiquidGlass,
                        CornerRadiusDip = 10,
                        BodyGlaze = Color.FromArgb(28, 128, 232, 200),
                        HeaderGlaze = Color.FromArgb(40, 108, 216, 184),
                        TopCaustic = Color.FromArgb(128, 238, 255, 248),
                        BottomBounce = Color.FromArgb(52, 162, 242, 218),
                        RimTopLeft = Color.FromArgb(246, 242, 255, 250),
                        RimMid = Color.FromArgb(46, 168, 236, 214),
                        RimBottomRight = Color.FromArgb(112, 158, 232, 208),
                        DividerColor = Color.FromArgb(54, 228, 252, 244),
                        TextColor = Color.FromArgb(248, 255, 252),
                        TextShadow = true,
                        AccentColor = accent,
                        IsLightMenu = false
                    };
                case "acrylic_auto":
                case "acrylic_light":
                case "acrylic_dark":
                {
                    // Authentic Windows 11 Taskbar Calendar / Notification Center Flyout Acrylic:
                    // 8 DIP native DWMWCP_ROUND corners, bright luminous milky frosted tint letting vibrant
                    // wallpaper colors glow through softly, denser top header band + full-width hairline divider!
                    bool useLightAcr = norm == "acrylic_light" ||
                        (norm == "acrylic_auto" && NativeMethods.IsSystemLightTheme());
                    if (useLightAcr)
                    {
                        return new FenceTheme
                        {
                            Id = norm,
                            Name = norm == "acrylic_auto" ? "跟随系统亚克力" : "浅色磨砂",
                            StyleKind = CardStyleKind.Win11Acrylic,
                            CornerRadiusDip = 8,
                            BodyGlaze = Color.FromArgb(186, 252, 253, 255),
                            HeaderGlaze = Color.FromArgb(222, 248, 250, 252),
                            TopCaustic = Color.FromArgb(36, 255, 255, 255),
                            BottomBounce = Color.FromArgb(24, 245, 248, 252),
                            RimTopLeft = Color.FromArgb(148, 218, 222, 228),
                            RimMid = Color.FromArgb(132, 210, 214, 222),
                            RimBottomRight = Color.FromArgb(142, 204, 208, 216),
                            DividerColor = Color.FromArgb(44, 0, 0, 0),
                            TextColor = Color.FromArgb(24, 24, 26),
                            TextShadow = false,
                            AccentColor = accent,
                            IsLightMenu = true
                        };
                    }
                    return new FenceTheme
                    {
                        Id = norm,
                        Name = norm == "acrylic_auto" ? "跟随系统亚克力" : "深色磨砂",
                        StyleKind = CardStyleKind.Win11Acrylic,
                        CornerRadiusDip = 8,
                        BodyGlaze = Color.FromArgb(192, 34, 36, 40),
                        HeaderGlaze = Color.FromArgb(224, 42, 44, 50),
                        TopCaustic = Color.FromArgb(24, 255, 255, 255),
                        BottomBounce = Color.FromArgb(16, 26, 28, 32),
                        RimTopLeft = Color.FromArgb(110, 96, 100, 110),
                        RimMid = Color.FromArgb(88, 78, 82, 92),
                        RimBottomRight = Color.FromArgb(98, 84, 88, 98),
                        DividerColor = Color.FromArgb(54, 255, 255, 255),
                        TextColor = Color.FromArgb(246, 247, 250),
                        TextShadow = false,
                        AccentColor = accent,
                        IsLightMenu = false
                    };
                }
                case "skeuo_linen":
                    // Tactile brushed anodized aluminum header + woven warm linen body + 3D raised double-bevel rim
                    return new FenceTheme
                    {
                        Id = "skeuo_linen",
                        Name = "经典亚麻金属",
                        StyleKind = CardStyleKind.Skeuomorphic,
                        CornerRadiusDip = 12,
                        BodyGlaze = Color.FromArgb(236, 236, 233, 226),
                        HeaderGlaze = Color.FromArgb(248, 226, 230, 236),
                        TopCaustic = Color.FromArgb(248, 246, 248, 251),
                        BottomBounce = Color.FromArgb(230, 214, 210, 202),
                        RimTopLeft = Color.FromArgb(235, 255, 255, 255),
                        RimMid = Color.FromArgb(165, 186, 190, 198),
                        RimBottomRight = Color.FromArgb(150, 118, 122, 132),
                        DividerColor = Color.FromArgb(125, 118, 124, 134),
                        TextColor = Color.FromArgb(38, 42, 48),
                        TextShadow = false,
                        AccentColor = accent,
                        IsLightMenu = true
                    };
                case "skeuo_walnut":
                    // Rich saddle-stitched espresso walnut leather header + warm tactile cream parchment body
                    return new FenceTheme
                    {
                        Id = "skeuo_walnut",
                        Name = "胡桃木皮质",
                        StyleKind = CardStyleKind.Skeuomorphic,
                        CornerRadiusDip = 10,
                        BodyGlaze = Color.FromArgb(240, 243, 235, 220),
                        HeaderGlaze = Color.FromArgb(250, 74, 52, 38),
                        TopCaustic = Color.FromArgb(245, 96, 68, 50),
                        BottomBounce = Color.FromArgb(235, 226, 214, 194),
                        RimTopLeft = Color.FromArgb(195, 214, 176, 128),
                        RimMid = Color.FromArgb(165, 128, 94, 64),
                        RimBottomRight = Color.FromArgb(215, 58, 40, 28),
                        DividerColor = Color.FromArgb(175, 196, 152, 98),
                        TextColor = Color.FromArgb(252, 244, 230),
                        BodyTextColor = Color.FromArgb(48, 34, 24),
                        TextShadow = true,
                        AccentColor = accent,
                        IsLightMenu = true
                    };
                case "sharp_blueprint":
                    // Crisp 2 DIP sharp corners, architectural slate-navy drafting board + technical L-corner accent brackets
                    return new FenceTheme
                    {
                        Id = "sharp_blueprint",
                        Name = "建筑蓝图",
                        StyleKind = CardStyleKind.SharpIndustrial,
                        CornerRadiusDip = 2,
                        BodyGlaze = Color.FromArgb(228, 22, 34, 49),
                        HeaderGlaze = Color.FromArgb(242, 28, 44, 64),
                        TopCaustic = Color.FromArgb(40, accent.R, accent.G, accent.B),
                        BottomBounce = Color.FromArgb(16, 14, 22, 34),
                        RimTopLeft = Color.FromArgb(185, 76, 114, 154),
                        RimMid = Color.FromArgb(145, 56, 88, 124),
                        RimBottomRight = Color.FromArgb(185, 76, 114, 154),
                        DividerColor = Color.FromArgb(156, accent.R, accent.G, accent.B),
                        TextColor = Color.FromArgb(232, 242, 255),
                        TextShadow = false,
                        AccentColor = accent,
                        IsLightMenu = false
                    };
                case "sharp_bauhaus":
                    // Crisp 2 DIP sharp corners, Dieter Rams / Swiss gallery white + bold 3px top accent bar + stark graphite frame
                    return new FenceTheme
                    {
                        Id = "sharp_bauhaus",
                        Name = "瑞士极简",
                        StyleKind = CardStyleKind.SharpIndustrial,
                        CornerRadiusDip = 2,
                        BodyGlaze = Color.FromArgb(236, 250, 251, 253),
                        HeaderGlaze = Color.FromArgb(248, 255, 255, 255),
                        TopCaustic = Color.FromArgb(0, 255, 255, 255),
                        BottomBounce = Color.FromArgb(0, 240, 242, 246),
                        RimTopLeft = Color.FromArgb(215, 42, 48, 58),
                        RimMid = Color.FromArgb(215, 42, 48, 58),
                        RimBottomRight = Color.FromArgb(215, 42, 48, 58),
                        DividerColor = Color.FromArgb(124, 42, 48, 58),
                        TextColor = Color.FromArgb(20, 24, 30),
                        TextShadow = false,
                        AccentColor = accent,
                        IsLightMenu = true
                    };
                case "brutal_cream":
                {
                    // Bold 6 DIP Neo-Brutalist graphic card: warm buttercream + vibrant accent-tinted header + 2px ink border + hard offset shadow
                    int hr = (255 * 74 + accent.R * 26) / 100;
                    int hg = (252 * 74 + accent.G * 26) / 100;
                    int hb = (242 * 74 + accent.B * 26) / 100;
                    return new FenceTheme
                    {
                        Id = "brutal_cream",
                        Name = "波普奶油",
                        StyleKind = CardStyleKind.NeoBrutalism,
                        CornerRadiusDip = 6,
                        BodyGlaze = Color.FromArgb(244, 255, 251, 240),
                        HeaderGlaze = Color.FromArgb(252, hr, hg, hb),
                        TopCaustic = Color.FromArgb(0, 255, 255, 255),
                        BottomBounce = Color.FromArgb(0, 255, 248, 232),
                        RimTopLeft = Color.FromArgb(250, 24, 24, 27),
                        RimMid = Color.FromArgb(250, 24, 24, 27),
                        RimBottomRight = Color.FromArgb(250, 24, 24, 27),
                        DividerColor = Color.FromArgb(235, 24, 24, 27),
                        TextColor = Color.FromArgb(22, 22, 26),
                        TextShadow = false,
                        AccentColor = accent,
                        IsLightMenu = true
                    };
                }
                case "brutal_dark":
                    // Bold 6 DIP Cyber-Pop obsidian card + vivid accent hard ink border + hard offset accent shadow
                    return new FenceTheme
                    {
                        Id = "brutal_dark",
                        Name = "暗夜赛博",
                        StyleKind = CardStyleKind.NeoBrutalism,
                        CornerRadiusDip = 6,
                        BodyGlaze = Color.FromArgb(238, 18, 19, 26),
                        HeaderGlaze = Color.FromArgb(248, 26, 28, 38),
                        TopCaustic = Color.FromArgb(0, accent.R, accent.G, accent.B),
                        BottomBounce = Color.FromArgb(0, 12, 14, 20),
                        RimTopLeft = Color.FromArgb(245, accent.R, accent.G, accent.B),
                        RimMid = Color.FromArgb(245, accent.R, accent.G, accent.B),
                        RimBottomRight = Color.FromArgb(245, accent.R, accent.G, accent.B),
                        DividerColor = Color.FromArgb(205, accent.R, accent.G, accent.B),
                        TextColor = Color.FromArgb(244, 246, 255),
                        TextShadow = false,
                        AccentColor = accent,
                        IsLightMenu = false
                    };
                case "paper_warm":
                    return new FenceTheme
                    {
                        Id = "paper_warm",
                        Name = "暖白纸感",
                        StyleKind = CardStyleKind.WarmPaper,
                        CornerRadiusDip = 4,
                        BodyGlaze = Color.FromArgb(228, 250, 246, 238),
                        HeaderGlaze = Color.FromArgb(244, 253, 250, 244),
                        TopCaustic = Color.FromArgb(18, 255, 252, 245),
                        BottomBounce = Color.FromArgb(18, 236, 228, 214),
                        RimTopLeft = Color.FromArgb(180, 222, 212, 196),
                        RimMid = Color.FromArgb(170, 214, 204, 188),
                        RimBottomRight = Color.FromArgb(175, 210, 198, 182),
                        DividerColor = Color.FromArgb(72, 110, 92, 68),
                        TextColor = Color.FromArgb(46, 38, 30),
                        TextShadow = false,
                        AccentColor = accent,
                        IsLightMenu = true
                    };
                case "liquid_clear":
                default:
                    // Signature Apple iOS 26 Clear Liquid Glass: ultra-clear Snell convex squircle lens + dual-corner Fresnel specular
                    return new FenceTheme
                    {
                        Id = "liquid_clear",
                        Name = "清透玻璃",
                        StyleKind = CardStyleKind.LiquidGlass,
                        CornerRadiusDip = 10,
                        BodyGlaze = Color.FromArgb(22, 250, 252, 255),
                        HeaderGlaze = Color.FromArgb(30, 252, 254, 255),
                        TopCaustic = Color.FromArgb(146, 255, 255, 255),
                        BottomBounce = Color.FromArgb(58, 226, 242, 255),
                        RimTopLeft = Color.FromArgb(252, 255, 255, 255),
                        RimMid = Color.FromArgb(44, 240, 248, 255),
                        RimBottomRight = Color.FromArgb(118, 226, 242, 255),
                        DividerColor = Color.FromArgb(54, 255, 255, 255),
                        TextColor = Color.FromArgb(16, 22, 32),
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
            new CardKindInfo { Kind = Calendar,  MenuLabel = "日历日程",     DefaultTitle = "日历",   FluentGlyph = "\uE787", DefaultGridSize = new Size(5, 4), MinGridSize = new Size(4, 4), MinPixelSizeDip = new Size(144, 210) },
            new CardKindInfo { Kind = Todo,      MenuLabel = "待办清单",     DefaultTitle = "待办",   FluentGlyph = "\uE73A", DefaultGridSize = new Size(5, 5), MinGridSize = new Size(4, 3), MinPixelSizeDip = new Size(132, 136) },
            new CardKindInfo { Kind = Note,      MenuLabel = "桌面便签",     DefaultTitle = "便签",   FluentGlyph = "\uE70B", DefaultGridSize = new Size(5, 4), MinGridSize = new Size(4, 3), MinPixelSizeDip = new Size(128, 136) },
            new CardKindInfo { Kind = Clock,     MenuLabel = "时钟与番茄钟", DefaultTitle = "时钟",   FluentGlyph = "\uE823", DefaultGridSize = new Size(5, 4), MinGridSize = new Size(3, 3), MinPixelSizeDip = new Size(68, 132) },
            new CardKindInfo { Kind = Countdown, MenuLabel = "倒数日",       DefaultTitle = "倒数日", FluentGlyph = "\uE916", DefaultGridSize = new Size(5, 4), MinGridSize = new Size(3, 3), MinPixelSizeDip = new Size(68, 132) },
            new CardKindInfo { Kind = SysMon,    MenuLabel = "系统监视器",   DefaultTitle = "系统",   FluentGlyph = "\uE9D9", DefaultGridSize = new Size(5, 4), MinGridSize = new Size(3, 3), MinPixelSizeDip = new Size(68, 132) },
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

        public static string GetMenuGlyph(string kind)
        {
            var info = FindWidgetInfo(kind);
            return info != null ? info.FluentGlyph : "\uF0E2";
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
        public const string ScheduleKindSingleDay = "single_day";
        public const string ScheduleKindDeadline = "deadline";

        public string Id { get; set; }
        public string Text { get; set; }
        public bool Done { get; set; }
        public int Priority { get; set; } // 0=normal, 1=high, 2=urgent
        public string ScheduleKind { get; set; } // "single_day" (只在某一天做) | "deadline" (截止到某天之前做) | null (legacy auto-infer)
        public string StartDate { get; set; } // optional yyyy-MM-dd
        public string StartTime { get; set; } // optional HH:mm (only meaningful with StartDate)
        public string DueDate { get; set; }   // optional yyyy-MM-dd
        public string DueTime { get; set; }   // optional HH:mm (only meaningful with DueDate)

        public TodoItemData()
        {
            Id = Guid.NewGuid().ToString("N");
            Text = "";
        }

        public static string NormalizeDateToken(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            DateTime dt;
            if (DateTime.TryParseExact(raw.Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out dt) ||
                DateTime.TryParse(raw.Trim(), out dt))
            {
                return dt.Date.ToString("yyyy-MM-dd");
            }
            return null;
        }

        public static string NormalizeTimeToken(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            TimeSpan ts;
            if (TimeSpan.TryParseExact(raw.Trim(), @"hh\:mm", System.Globalization.CultureInfo.InvariantCulture, out ts) ||
                TimeSpan.TryParseExact(raw.Trim(), @"h\:mm", System.Globalization.CultureInfo.InvariantCulture, out ts))
            {
                if (ts.TotalHours >= 0 && ts.TotalHours < 24)
                    return string.Format("{0:D2}:{1:D2}", ts.Hours, ts.Minutes);
            }
            DateTime dt;
            if (DateTime.TryParse(raw.Trim(), out dt))
                return dt.ToString("HH:mm");
            return null;
        }

        public void NormalizeSchedule()
        {
            StartDate = NormalizeDateToken(StartDate);
            DueDate = NormalizeDateToken(DueDate);

            if (string.IsNullOrEmpty(StartDate) && string.IsNullOrEmpty(DueDate))
            {
                StartTime = null;
                DueTime = null;
                ScheduleKind = null;
                return;
            }
            if (string.Equals(ScheduleKind, ScheduleKindSingleDay, StringComparison.OrdinalIgnoreCase))
            {
                ScheduleKind = ScheduleKindSingleDay;
                string day = !string.IsNullOrEmpty(StartDate) ? StartDate : DueDate;
                StartDate = day;
                DueDate = day;
                StartTime = NormalizeTimeToken(StartTime);
                DueTime = NormalizeTimeToken(DueTime);
            }
            else if (string.Equals(ScheduleKind, ScheduleKindDeadline, StringComparison.OrdinalIgnoreCase))
            {
                ScheduleKind = ScheduleKindDeadline;
                if (string.IsNullOrEmpty(DueDate) && !string.IsNullOrEmpty(StartDate))
                {
                    DueDate = StartDate;
                    DueTime = StartTime;
                    StartDate = null;
                    StartTime = null;
                }
                StartTime = string.IsNullOrEmpty(StartDate) ? null : NormalizeTimeToken(StartTime);
                DueTime = string.IsNullOrEmpty(DueDate) ? null : NormalizeTimeToken(DueTime);
            }
            else
            {
                ScheduleKind = null;
                StartTime = string.IsNullOrEmpty(StartDate) ? null : NormalizeTimeToken(StartTime);
                DueTime = string.IsNullOrEmpty(DueDate) ? null : NormalizeTimeToken(DueTime);
            }
        }

        public bool TryGetStartDate(out DateTime date)
        {
            date = DateTime.MinValue;
            return !string.IsNullOrEmpty(StartDate) &&
                   DateTime.TryParseExact(StartDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                       System.Globalization.DateTimeStyles.None, out date);
        }

        public bool TryGetDueDate(out DateTime date)
        {
            date = DateTime.MinValue;
            return !string.IsNullOrEmpty(DueDate) &&
                   DateTime.TryParseExact(DueDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                       System.Globalization.DateTimeStyles.None, out date);
        }

        public bool TryGetDueDateTime(out DateTime dt, out bool hasTime)
        {
            dt = DateTime.MinValue;
            hasTime = false;
            DateTime d;
            if (!TryGetDueDate(out d)) return false;
            TimeSpan ts;
            if (!string.IsNullOrEmpty(DueTime) && TimeSpan.TryParse(DueTime, out ts))
            {
                dt = d.Date.Add(ts);
                hasTime = true;
            }
            else
            {
                dt = d.Date.AddDays(1).AddTicks(-1);
                hasTime = false;
            }
            return true;
        }

        [System.Web.Script.Serialization.ScriptIgnore]
        public bool HasStartDate { get { DateTime _; return TryGetStartDate(out _); } }

        [System.Web.Script.Serialization.ScriptIgnore]
        public bool HasDueDate { get { DateTime _; return TryGetDueDate(out _); } }

        [System.Web.Script.Serialization.ScriptIgnore]
        public bool HasAnySchedule { get { return HasStartDate || HasDueDate; } }

        [System.Web.Script.Serialization.ScriptIgnore]
        public string EffectiveScheduleKind
        {
            get
            {
                DateTime sd, dd;
                bool hasS = TryGetStartDate(out sd);
                bool hasD = TryGetDueDate(out dd);
                if (!hasS && !hasD) return "";
                if (string.Equals(ScheduleKind, ScheduleKindSingleDay, StringComparison.OrdinalIgnoreCase))
                    return ScheduleKindSingleDay;
                if (string.Equals(ScheduleKind, ScheduleKindDeadline, StringComparison.OrdinalIgnoreCase))
                    return ScheduleKindDeadline;
                // Legacy auto-inference for configs saved before v1.24.0:
                // - StartDate only, or StartDate == DueDate -> single_day (只在某一天做)
                // - DueDate only, or multi-day [StartDate, DueDate] -> deadline (截止到某天之前做)
                if (hasS && (!hasD || sd == dd))
                    return ScheduleKindSingleDay;
                return ScheduleKindDeadline;
            }
        }

        [System.Web.Script.Serialization.ScriptIgnore]
        public bool IsSingleDaySchedule { get { return EffectiveScheduleKind == ScheduleKindSingleDay; } }

        [System.Web.Script.Serialization.ScriptIgnore]
        public bool IsDeadlineSchedule { get { return EffectiveScheduleKind == ScheduleKindDeadline; } }

        public bool IsOverdue(DateTime now)
        {
            if (Done) return false;
            DateTime dueDt;
            bool hasTime;
            if (!TryGetDueDateTime(out dueDt, out hasTime)) return false;
            return hasTime ? (now > dueDt) : (now.Date > dueDt.Date);
        }

        public bool IsPastDayOverdue(DateTime today)
        {
            if (Done) return false;
            DateTime sd, dd;
            bool hasS = TryGetStartDate(out sd);
            bool hasD = TryGetDueDate(out dd);
            if (!hasS && !hasD) return false;
            DateTime endDate = hasD ? dd : sd;
            return endDate.Date < today.Date;
        }

        public string FormatOverdueAgendaBadge(DateTime today)
        {
            DateTime sd, dd;
            bool hasS = TryGetStartDate(out sd);
            bool hasD = TryGetDueDate(out dd);
            if (!hasS && !hasD) return "已逾期";
            DateTime endDate = hasD ? dd : sd;
            int days = (today.Date - endDate.Date).Days;
            if (days <= 0) return "已逾期";
            return string.Format("逾期{0}天", days);
        }

        public bool OccursOnDate(DateTime day)
        {
            DateTime target = day.Date;
            DateTime sd, dd;
            bool hasS = TryGetStartDate(out sd);
            bool hasD = TryGetDueDate(out dd);
            if (!hasS && !hasD) return false;

            if (IsSingleDaySchedule)
            {
                DateTime anchor = hasS ? sd : dd;
                return target == anchor;
            }

            // Deadline task ("截止到某天之前做的"):
            // Visible on `target <= dueDate`, EXCEPT hidden when an optional StartDate lies in the future (`sd > target`).
            DateTime deadline = hasD ? dd : sd;
            if (target > deadline) return false;
            if (hasS && sd > target) return false;
            return true;
        }

        public bool IsUpcomingDeadlineOnDate(DateTime day)
        {
            if (!IsDeadlineSchedule || !OccursOnDate(day)) return false;
            DateTime dd;
            return TryGetDueDate(out dd) && dd > day.Date;
        }

        private static string FormatFriendlyDay(DateTime date, DateTime today)
        {
            int diff = (date.Date - today.Date).Days;
            if (diff == 0) return "今天";
            if (diff == 1) return "明天";
            if (diff == -1) return "昨天";
            if (date.Year == today.Year) return date.ToString("M/d");
            return date.ToString("yy/M/d");
        }

        public string FormatScheduleBadge(DateTime now, bool compact = false)
        {
            DateTime sd, dd;
            bool hasS = TryGetStartDate(out sd);
            bool hasD = TryGetDueDate(out dd);
            if (!hasS && !hasD) return null;

            DateTime today = now.Date;
            if (IsOverdue(now))
            {
                int overdueDays = (today - dd.Date).Days;
                if (overdueDays > 0)
                    return compact ? string.Format("逾期{0}天", overdueDays) : string.Format("已逾期 {0} 天 · {1}", overdueDays, dd.ToString("M/d"));
                return !string.IsNullOrEmpty(DueTime) ? ("已逾期 " + DueTime) : "已逾期";
            }

            if (IsSingleDaySchedule)
            {
                DateTime anchor = hasS ? sd : dd;
                string dayStr = FormatFriendlyDay(anchor, today);
                if (!string.IsNullOrEmpty(StartTime) && !string.IsNullOrEmpty(DueTime))
                    return string.Format("{0} {1}-{2}", dayStr, StartTime, DueTime);
                if (!string.IsNullOrEmpty(StartTime))
                    return string.Format("{0} {1}", dayStr, StartTime);
                if (!string.IsNullOrEmpty(DueTime))
                    return string.Format("{0} {1}", dayStr, DueTime);
                return compact ? (dayStr + "当日") : (dayStr + " 当日");
            }
            if (hasS && hasD)
            {
                if (sd == dd)
                {
                    string dayStr = FormatFriendlyDay(dd, today);
                    if (!string.IsNullOrEmpty(DueTime))
                        return compact ? (dayStr + " " + DueTime) : (dayStr + " " + DueTime + " 截止");
                    return compact ? (dayStr + "止") : (dayStr + " 截止");
                }
                string sPart = FormatFriendlyDay(sd, today) + (!compact && !string.IsNullOrEmpty(StartTime) ? (" " + StartTime) : "");
                string dPart = FormatFriendlyDay(dd, today) + (!compact && !string.IsNullOrEmpty(DueTime) ? (" " + DueTime) : "");
                return sPart + " → " + dPart;
            }
            if (hasD)
            {
                string dayStr = FormatFriendlyDay(dd, today);
                if (!string.IsNullOrEmpty(DueTime))
                    return compact ? (dayStr + " " + DueTime) : (dayStr + " " + DueTime + " 截止");
                return compact ? (dayStr + " 止") : (dayStr + " 截止");
            }
            // Only StartDate fallback
            string stDay = FormatFriendlyDay(sd, today);
            if (!string.IsNullOrEmpty(StartTime))
                return compact ? (stDay + " " + StartTime) : (stDay + " " + StartTime + " 开始");
            return compact ? (stDay + " 起") : (stDay + " 开始");
        }

        public string FormatForDateAgenda(DateTime day)
        {
            DateTime target = day.Date;
            DateTime sd, dd;
            bool hasS = TryGetStartDate(out sd);
            bool hasD = TryGetDueDate(out dd);

            if (IsSingleDaySchedule)
            {
                if (!string.IsNullOrEmpty(StartTime) && !string.IsNullOrEmpty(DueTime))
                    return StartTime + "-" + DueTime;
                if (!string.IsNullOrEmpty(StartTime)) return StartTime;
                if (!string.IsNullOrEmpty(DueTime)) return DueTime;
                return "当日";
            }

            if (hasD && dd == target)
                return !string.IsNullOrEmpty(DueTime) ? (DueTime + " 止") : "当日截止";
            if (hasD && dd > target)
            {
                int daysLeft = (dd - target).Days;
                if (daysLeft == 1) return "明天止";
                return dd.ToString("M/d") + " 止";
            }
            if (hasS && sd == target)
                return !string.IsNullOrEmpty(StartTime) ? (StartTime + " 起") : "开始";
            return "";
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
                it.NormalizeSchedule();
            }
            if (NoteText == null || WidgetCardData.IsLegacyStarterNoteText(NoteText)) NoteText = "";
            if (CalendarNotes == null)
            {
                CalendarNotes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
            else if (!object.ReferenceEquals(CalendarNotes.Comparer, StringComparer.OrdinalIgnoreCase))
            {
                var normCal = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in CalendarNotes)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                        normCal[kv.Key.Trim()] = kv.Value.Trim();
                }
                CalendarNotes = normCal;
            }
            else
            {
                var removals = new List<string>();
                var updates = new List<KeyValuePair<string, string>>();
                foreach (var kv in CalendarNotes)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key) || string.IsNullOrWhiteSpace(kv.Value))
                    {
                        removals.Add(kv.Key);
                    }
                    else
                    {
                        string tk = kv.Key.Trim();
                        string tv = kv.Value.Trim();
                        if (!string.Equals(tk, kv.Key, StringComparison.Ordinal) || !string.Equals(tv, kv.Value, StringComparison.Ordinal))
                        {
                            removals.Add(kv.Key);
                            updates.Add(new KeyValuePair<string, string>(tk, tv));
                        }
                    }
                }
                for (int i = 0; i < removals.Count; i++) CalendarNotes.Remove(removals[i]);
                for (int i = 0; i < updates.Count; i++) CalendarNotes[updates[i].Key] = updates[i].Value;
            }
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

        public static bool IsLegacyStarterNoteText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string norm = text.Replace("\r\n", "\n").Replace("\r", "\n").Replace("...", "…").Trim();
            return string.Equals(norm, "点击此处直接编辑桌面便签…\n支持多行速记与滚轮浏览。", StringComparison.Ordinal);
        }

        public static WidgetCardData CreateStarterData(string kind)
        {
            var data = new WidgetCardData();
            switch (CardKinds.Normalize(kind))
            {
                case CardKinds.Todo:
                    data.TodoItems.Add(new TodoItemData
                    {
                        Text = "点击左侧圆圈勾选完成",
                        Priority = 1,
                        DueDate = DateTime.Today.ToString("yyyy-MM-dd"),
                        DueTime = "18:00"
                    });
                    data.TodoItems.Add(new TodoItemData { Text = "点击「+ 添加」可设开始/截止时间", Priority = 0 });
                    break;
                case CardKinds.Note:
                    // Start truly empty; reading view renders a non-editable placeholder hint so clicking to edit is immediately blank!
                    data.NoteText = "";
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

    /// <summary>
    /// Unified persistent data store for all widget card types.
    /// Deleting a widget card from the desktop NEVER deletes user data — re-creating that card restores everything automatically,
    /// and Calendar stays linked to Todo items even if no Todo card is currently open on desktop.
    /// </summary>
    public class WidgetStoreData
    {
        public bool HasTodoStore { get; set; }
        public bool HasNoteStore { get; set; }
        public bool HasCalendarStore { get; set; }
        public bool HasCountdownStore { get; set; }
        public bool HasClockStore { get; set; }

        public List<TodoItemData> TodoItems { get; set; }
        public string NoteText { get; set; }
        public Dictionary<string, string> CalendarNotes { get; set; }
        public List<CountdownItemData> CountdownItems { get; set; }
        public string ClockMode { get; set; }
        public int PomodoroWorkMinutes { get; set; }
        public int PomodoroBreakMinutes { get; set; }
        public int PomodoroCompletedToday { get; set; }
        public string PomodoroCompletedDate { get; set; }

        public WidgetStoreData()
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
            var seenTodoIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = TodoItems.Count - 1; i >= 0; i--)
            {
                var it = TodoItems[i];
                if (string.IsNullOrWhiteSpace(it.Id)) it.Id = Guid.NewGuid().ToString("N");
                if (!seenTodoIds.Add(it.Id)) { TodoItems.RemoveAt(i); continue; }
                it.Priority = Math.Max(0, Math.Min(2, it.Priority));
                it.NormalizeSchedule();
            }
            if (NoteText == null || WidgetCardData.IsLegacyStarterNoteText(NoteText)) NoteText = "";
            if (CalendarNotes == null)
            {
                CalendarNotes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
            else if (!object.ReferenceEquals(CalendarNotes.Comparer, StringComparer.OrdinalIgnoreCase))
            {
                var normCal = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in CalendarNotes)
                    if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                        normCal[kv.Key.Trim()] = kv.Value.Trim();
                CalendarNotes = normCal;
            }
            else
            {
                var removals = new List<string>();
                var updates = new List<KeyValuePair<string, string>>();
                foreach (var kv in CalendarNotes)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key) || string.IsNullOrWhiteSpace(kv.Value))
                        removals.Add(kv.Key);
                    else
                    {
                        string tk = kv.Key.Trim();
                        string tv = kv.Value.Trim();
                        if (!string.Equals(tk, kv.Key, StringComparison.Ordinal) || !string.Equals(tv, kv.Value, StringComparison.Ordinal))
                        {
                            removals.Add(kv.Key);
                            updates.Add(new KeyValuePair<string, string>(tk, tv));
                        }
                    }
                }
                for (int i = 0; i < removals.Count; i++) CalendarNotes.Remove(removals[i]);
                for (int i = 0; i < updates.Count; i++) CalendarNotes[updates[i].Key] = updates[i].Value;
            }

            if (CountdownItems == null) CountdownItems = new List<CountdownItemData>();
            CountdownItems.RemoveAll(it => it == null || string.IsNullOrWhiteSpace(it.Title));
            var seenCdIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = CountdownItems.Count - 1; i >= 0; i--)
            {
                var it = CountdownItems[i];
                if (string.IsNullOrWhiteSpace(it.Id)) it.Id = Guid.NewGuid().ToString("N");
                if (!seenCdIds.Add(it.Id)) { CountdownItems.RemoveAt(i); continue; }
                DateTime parsed;
                it.TargetDate = (!string.IsNullOrWhiteSpace(it.TargetDate) && DateTime.TryParse(it.TargetDate, out parsed))
                    ? parsed.ToString("yyyy-MM-dd")
                    : DateTime.Today.ToString("yyyy-MM-dd");
            }

            ClockMode = string.Equals(ClockMode, "pomodoro", StringComparison.OrdinalIgnoreCase) ? "pomodoro" : "clock";
            if (PomodoroWorkMinutes < 1 || PomodoroWorkMinutes > 180) PomodoroWorkMinutes = 25;
            if (PomodoroBreakMinutes < 1 || PomodoroBreakMinutes > 60) PomodoroBreakMinutes = 5;
            if (PomodoroCompletedToday < 0) PomodoroCompletedToday = 0;
            if (string.IsNullOrWhiteSpace(PomodoroCompletedDate))
                PomodoroCompletedDate = DateTime.Today.ToString("yyyy-MM-dd");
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
        public string AccentColorHex { get; set; } // "" (follow Windows system accent), "#RRGGBB", or legacy "system"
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

        // User-facing Chinese "透明度" (Transparency): 0% = 完全不透明 (solid), 100% = 完全纯透明 (pure transparent)
        [System.Web.Script.Serialization.ScriptIgnore]
        public int EffectiveTransparencyPercent
        {
            get { return 100 - EffectiveOpacityPercent; }
        }

        public void SetTransparencyPercent(int transparencyPercent)
        {
            int clampedT = Math.Max(0, Math.Min(100, transparencyPercent));
            SetOpacityPercent(100 - clampedT);
        }

        [System.Web.Script.Serialization.ScriptIgnore]
        public bool IsParkedOnCurrentDisplay { get; set; }

        public WidgetCardData EnsureWidgetData()
        {
            if (WidgetData == null) WidgetData = new WidgetCardData();
            WidgetData.Normalize();
            return WidgetData;
        }

        public bool HasMeaningfulUserWidgetData()
        {
            if (!IsWidgetCard || WidgetData == null) return false;
            string kind = CardKinds.Normalize(CardKind);
            if (kind == CardKinds.Todo)
                return WidgetData.TodoItems != null && WidgetData.TodoItems.Count > 0;
            if (kind == CardKinds.Note)
                return !string.IsNullOrWhiteSpace(WidgetData.NoteText);
            if (kind == CardKinds.Countdown)
                return WidgetData.CountdownItems != null && WidgetData.CountdownItems.Count > 0;
            if (kind == CardKinds.Calendar)
                return WidgetData.CalendarNotes != null && WidgetData.CalendarNotes.Count > 0;
            return false;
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
        // True when a small screen physically cannot fit this card without overlapping others;
        // preserved non-destructively in this display's profile and auto-restored on larger screens!
        public bool Parked { get; set; }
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
        public bool AutoSyncStyleTransparency { get; set; }
        public bool AllowSqueezeOnCreate { get; set; }
        public bool CompactFenceIcons { get; set; }
        public WidgetStoreData WidgetStore { get; set; }

        public AppConfig()
        {
            Fences = new List<FenceConfig>();
            Locked = false;
            DisplayProfiles = new Dictionary<string, DisplayProfile>(StringComparer.OrdinalIgnoreCase);
            GlobalThemeId = null;
            GlobalAccentColorHex = null;
            GlobalOpacityPercent = null;
            AutoSyncStyleTransparency = true;
            AllowSqueezeOnCreate = true;
            CompactFenceIcons = false;
            WidgetStore = new WidgetStoreData();
        }

        public WidgetStoreData EnsureWidgetStore()
        {
            if (WidgetStore == null) WidgetStore = new WidgetStoreData();
            WidgetStore.Normalize();
            return WidgetStore;
        }

        public WidgetCardData CreateOrRestoreWidgetData(string cardKind)
        {
            var store = EnsureWidgetStore();
            string norm = CardKinds.Normalize(cardKind);
            switch (norm)
            {
                case CardKinds.Todo:
                    if (!store.HasTodoStore)
                    {
                        var starter = WidgetCardData.CreateStarterData(CardKinds.Todo);
                        store.TodoItems.AddRange(starter.TodoItems);
                        store.HasTodoStore = true;
                    }
                    return new WidgetCardData { TodoItems = store.TodoItems };

                case CardKinds.Calendar:
                    store.HasCalendarStore = true;
                    return new WidgetCardData { CalendarNotes = store.CalendarNotes };

                case CardKinds.Countdown:
                    if (!store.HasCountdownStore)
                    {
                        var starter = WidgetCardData.CreateStarterData(CardKinds.Countdown);
                        store.CountdownItems.AddRange(starter.CountdownItems);
                        store.HasCountdownStore = true;
                    }
                    return new WidgetCardData { CountdownItems = store.CountdownItems };

                case CardKinds.Note:
                    // Sticky notes are strictly bound to their individual card (deleting a Note card clears that note)
                    return WidgetCardData.CreateStarterData(CardKinds.Note);

                case CardKinds.Clock:
                    if (store.HasClockStore)
                    {
                        return new WidgetCardData
                        {
                            ClockMode = store.ClockMode,
                            PomodoroWorkMinutes = store.PomodoroWorkMinutes,
                            PomodoroBreakMinutes = store.PomodoroBreakMinutes,
                            PomodoroCompletedToday = store.PomodoroCompletedToday,
                            PomodoroCompletedDate = store.PomodoroCompletedDate
                        };
                    }
                    store.HasClockStore = true;
                    return WidgetCardData.CreateStarterData(CardKinds.Clock);

                default:
                    return WidgetCardData.CreateStarterData(norm);
            }
        }

        public void CaptureFenceIntoWidgetStore(FenceConfig fc)
        {
            if (fc == null || !fc.IsWidgetCard) return;
            var store = EnsureWidgetStore();
            var data = fc.EnsureWidgetData();
            string kind = CardKinds.Normalize(fc.CardKind);
            switch (kind)
            {
                case CardKinds.Todo:
                    store.HasTodoStore = true;
                    if (!object.ReferenceEquals(data.TodoItems, store.TodoItems))
                    {
                        store.TodoItems.Clear();
                        store.TodoItems.AddRange(data.TodoItems);
                    }
                    break;
                case CardKinds.Calendar:
                    store.HasCalendarStore = true;
                    if (!object.ReferenceEquals(data.CalendarNotes, store.CalendarNotes))
                    {
                        store.CalendarNotes.Clear();
                        foreach (var kv in data.CalendarNotes)
                            store.CalendarNotes[kv.Key] = kv.Value;
                    }
                    break;
                case CardKinds.Countdown:
                    store.HasCountdownStore = true;
                    if (!object.ReferenceEquals(data.CountdownItems, store.CountdownItems))
                    {
                        store.CountdownItems.Clear();
                        store.CountdownItems.AddRange(data.CountdownItems);
                    }
                    break;
                case CardKinds.Note:
                    // Sticky notes stay bound to their individual card rather than the shared store
                    break;
                case CardKinds.Clock:
                    store.HasClockStore = true;
                    store.ClockMode = data.ClockMode;
                    store.PomodoroWorkMinutes = data.PomodoroWorkMinutes;
                    store.PomodoroBreakMinutes = data.PomodoroBreakMinutes;
                    store.PomodoroCompletedToday = data.PomodoroCompletedToday;
                    store.PomodoroCompletedDate = data.PomodoroCompletedDate;
                    break;
            }
            store.Normalize();
        }

        public void SyncWidgetStoreFromFences()
        {
            var store = EnsureWidgetStore();
            if (Fences == null) return;
            bool syncedClock = false;
            foreach (var f in Fences)
            {
                if (f == null || !f.IsWidgetCard) continue;
                var data = f.EnsureWidgetData();
                string kind = CardKinds.Normalize(f.CardKind);
                if (kind == CardKinds.Todo)
                {
                    store.HasTodoStore = true;
                    if (!object.ReferenceEquals(data.TodoItems, store.TodoItems))
                    {
                        var existingIds = new HashSet<string>(store.TodoItems.Select(x => x.Id), StringComparer.Ordinal);
                        foreach (var it in data.TodoItems)
                            if (existingIds.Add(it.Id)) store.TodoItems.Add(it);
                        data.TodoItems = store.TodoItems;
                    }
                }
                else if (kind == CardKinds.Calendar)
                {
                    store.HasCalendarStore = true;
                    if (!object.ReferenceEquals(data.CalendarNotes, store.CalendarNotes))
                    {
                        foreach (var kv in data.CalendarNotes)
                            store.CalendarNotes[kv.Key] = kv.Value;
                        data.CalendarNotes = store.CalendarNotes;
                    }
                }
                else if (kind == CardKinds.Countdown)
                {
                    store.HasCountdownStore = true;
                    if (!object.ReferenceEquals(data.CountdownItems, store.CountdownItems))
                    {
                        var existingIds = new HashSet<string>(store.CountdownItems.Select(x => x.Id), StringComparer.Ordinal);
                        foreach (var it in data.CountdownItems)
                            if (existingIds.Add(it.Id)) store.CountdownItems.Add(it);
                        data.CountdownItems = store.CountdownItems;
                    }
                }
                else if (kind == CardKinds.Clock && !syncedClock)
                {
                    store.HasClockStore = true;
                    store.ClockMode = data.ClockMode;
                    store.PomodoroWorkMinutes = data.PomodoroWorkMinutes;
                    store.PomodoroBreakMinutes = data.PomodoroBreakMinutes;
                    store.PomodoroCompletedToday = data.PomodoroCompletedToday;
                    store.PomodoroCompletedDate = data.PomodoroCompletedDate;
                    syncedClock = true;
                }
            }
            store.Normalize();
        }

        private void MigrateAndBindWidgetStore()
        {
            var store = EnsureWidgetStore();
            if (Fences == null) return;
            foreach (var f in Fences)
            {
                if (f == null || !f.IsWidgetCard) continue;
                var data = f.EnsureWidgetData();
                string kind = CardKinds.Normalize(f.CardKind);
                if (kind == CardKinds.Todo)
                {
                    if (!store.HasTodoStore)
                    {
                        var seen = new HashSet<string>(store.TodoItems.Select(x => x.Id), StringComparer.Ordinal);
                        foreach (var it in data.TodoItems)
                            if (seen.Add(it.Id)) store.TodoItems.Add(it);
                        store.HasTodoStore = true;
                    }
                    else
                    {
                        var seen = new HashSet<string>(store.TodoItems.Select(x => x.Id), StringComparer.Ordinal);
                        foreach (var it in data.TodoItems)
                            if (seen.Add(it.Id)) store.TodoItems.Add(it);
                    }
                    data.TodoItems = store.TodoItems;
                }
                else if (kind == CardKinds.Calendar)
                {
                    foreach (var kv in data.CalendarNotes)
                        if (!store.CalendarNotes.ContainsKey(kv.Key))
                            store.CalendarNotes[kv.Key] = kv.Value;
                    store.HasCalendarStore = true;
                    data.CalendarNotes = store.CalendarNotes;
                }
                else if (kind == CardKinds.Countdown)
                {
                    var seen = new HashSet<string>(store.CountdownItems.Select(x => x.Id), StringComparer.Ordinal);
                    foreach (var it in data.CountdownItems)
                        if (seen.Add(it.Id)) store.CountdownItems.Add(it);
                    store.HasCountdownStore = true;
                    data.CountdownItems = store.CountdownItems;
                }
                else if (kind == CardKinds.Clock)
                {
                    if (!store.HasClockStore)
                    {
                        store.ClockMode = data.ClockMode;
                        store.PomodoroWorkMinutes = data.PomodoroWorkMinutes;
                        store.PomodoroBreakMinutes = data.PomodoroBreakMinutes;
                        store.PomodoroCompletedToday = data.PomodoroCompletedToday;
                        store.PomodoroCompletedDate = data.PomodoroCompletedDate;
                        store.HasClockStore = true;
                    }
                }
            }
            store.Normalize();
        }

        public static string GetConfigPath()
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fences_config.json");
        }

        public static string GetBackupPath(string path = null)
        {
            string basePath = string.IsNullOrEmpty(path) ? GetConfigPath() : path;
            return Path.ChangeExtension(basePath, "bak.json");
        }

        public static AppConfig Load() { return Load(GetConfigPath()); }

        internal static AppConfig TryLoadBackup(string path = null)
        {
            string bak = GetBackupPath(path);
            if (!File.Exists(bak)) return null;
            try { return Load(bak); }
            catch { return null; }
        }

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
                cfg.Fences.RemoveAll(f => f == null);
                var seenFenceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var claimedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var f in cfg.Fences)
                {
                    if (string.IsNullOrWhiteSpace(f.Id) || !seenFenceIds.Add(f.Id))
                    {
                        f.Id = Guid.NewGuid().ToString("N");
                        seenFenceIds.Add(f.Id);
                    }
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
                    f.ThemeId = FenceTheme.NormalizeThemeId(f.ThemeId);
                    f.AccentColorHex = FenceTheme.NormalizeAccentSetting(f.AccentColorHex);
                    if (f.BackdropOpacity < 0.0 || f.BackdropOpacity > 1.6) f.BackdropOpacity = 1.0;
                    if (f.GlassOpacityPercent.HasValue)
                        f.GlassOpacityPercent = Math.Max(0, Math.Min(100, f.GlassOpacityPercent.Value));
                    f.HeaderOpacity = 1.0;
                }
                bool hasExplicitGlobalTheme = FenceTheme.IsValidThemeId(cfg.GlobalThemeId);
                if (hasExplicitGlobalTheme)
                    cfg.GlobalThemeId = FenceTheme.NormalizeThemeId(cfg.GlobalThemeId);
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
                cfg.MigrateAndBindWidgetStore();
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
            SyncWidgetStoreFromFences();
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
                // Keep a rolling last-known-good backup copy so unexpected power loss never loses layouts/notes
                try
                {
                    string bakPath = GetBackupPath(path);
                    string bakTmp = bakPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    File.Copy(path, bakTmp, true);
                    if (File.Exists(bakPath))
                        File.Replace(bakTmp, bakPath, null);
                    else
                        File.Move(bakTmp, bakPath);
                }
                catch { }
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }
}
