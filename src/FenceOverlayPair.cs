using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DeskFences
{
    /// <summary>
    /// Authentic Windows 11 WinUI 3 MenuFlyout renderer with Segoe Fluent Icons,
    /// generous item spacing, rounded hover pills, and DWM rounded corners on root & submenus.
    /// </summary>
    internal interface IWin11AcrylicMenu
    {
        bool IsLightTheme { get; }
        Color AccentColor { get; }
        float DpiScale { get; }
        bool ShowCheckColumn { get; }
        bool AcrylicActive { get; }
        void ApplyUnifiedLayout();
    }

    internal sealed class Win11MenuItem : ToolStripMenuItem
    {
        public string FluentGlyph { get; set; }
        public Color SwatchColor { get; set; }
        public string GlassPreviewThemeId { get; set; }
        public bool IsRadioItem { get; set; }
        public bool IsDestructive { get; set; }
        // Optional right-aligned Win11 secondary hint / value badge (e.g. "30%", "浅色云母", "v1.10.0")
        public string HintText { get; set; }
        // Optional live overrides painted directly without triggering WinForms ToolStrip relayout on open menus
        public string LiveText { get; set; }
        public string LiveHintText { get; set; }
        // Optional direct click handler for submenu parent items (WinForms normally suppresses Click on MouseUp when HasDropDownItems==true)
        public Action OnDirectSubmenuClick { get; set; }

        public Win11MenuItem(string text, string fluentGlyph, float dpiScale, EventHandler onClick = null)
            : base(text, null, onClick)
        {
            FluentGlyph = fluentGlyph;
            SwatchColor = Color.Empty;
            AutoSize = false;
            Padding = Padding.Empty;
            Margin = Padding.Empty;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && OnDirectSubmenuClick != null && HasDropDownItems &&
                e.X >= 0 && e.X < Width && e.Y >= 0 && e.Y < Height)
            {
                var action = OnDirectSubmenuClick;
                Win11MenuRenderer.CloseMenuChain(this);
                action();
                return;
            }
            base.OnMouseUp(e);
        }
    }

    internal sealed class Win11MenuSeparator : ToolStripSeparator
    {
        public Win11MenuSeparator(float dpiScale)
        {
            AutoSize = false;
            Margin = Padding.Empty;
            Padding = Padding.Empty;
        }
    }

    internal static class Win11MenuSurfacePainter
    {
        internal static int MeasureItemTextWidthGdiPlus(string text, Font font)
        {
            if (string.IsNullOrEmpty(text) || font == null) return 0;
            using (var bmp = new Bitmap(1, 1, PixelFormat.Format32bppPArgb))
            using (var g = Graphics.FromImage(bmp))
            using (var sf = new StringFormat(StringFormat.GenericTypographic)
            {
                FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces
            })
            {
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                SizeF sz = g.MeasureString(text, font, int.MaxValue, sf);
                return (int)Math.Ceiling(sz.Width);
            }
        }

        public static void ApplyUnifiedLayout(ToolStripDropDownMenu strip, float dpiScale, bool showCheckCol)
        {
            float d = Math.Max(1f, dpiScale);
            int rowH = (int)Math.Round(33 * d);
            int sepH = Math.Max(8, (int)Math.Round(9 * d));
            int padY = Math.Max(2, (int)Math.Round(3 * d));
            int textX = Win11MenuRenderer.GetTextStartX(showCheckCol, d);
            int minW = (int)Math.Round((showCheckCol ? 204 : 196) * d);
            int maxW = minW;

            // Special single-panel Acrylic slider dropdown (ZERO child HWND, edge-to-edge native Win11 Acrylic!)
            OpacitySliderMenuHost soleSlider = null;
            if (strip.Items.Count == 1)
                soleSlider = strip.Items[0] as OpacitySliderMenuHost;
            if (soleSlider != null && soleSlider.SliderControl != null)
            {
                strip.SuspendLayout();
                try
                {
                    Size sz = soleSlider.SliderControl.Size;
                    strip.CanOverflow = false;
                    soleSlider.AutoSize = false;
                    soleSlider.Padding = Padding.Empty;
                    soleSlider.Margin = Padding.Empty;
                    // Keep the windowless placeholder item strictly inside ToolStripDropDownMenu's internal DisplayRectangle
                    // so WinForms NEVER activates RequiresScrollButtons (which would show spurious ▲/▼ scroll arrows!).
                    // PaintMenu still paints SliderControl edge-to-edge across the full strip.ClientSize (sz).
                    soleSlider.Size = new Size(Math.Max(16, sz.Width - 16), Math.Max(16, sz.Height - 16));
                    strip.AutoSize = false;
                    strip.Size = sz;
                }
                finally
                {
                    strip.ResumeLayout(true);
                }
                return;
            }

            using (var bmp = new Bitmap(1, 1, PixelFormat.Format32bppPArgb))
            using (var g = Graphics.FromImage(bmp))
            using (var sf = new StringFormat(StringFormat.GenericTypographic)
            {
                FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces
            })
            {
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                foreach (ToolStripItem raw in strip.Items)
                {
                    if (!raw.Available) continue;
                    var host = raw as OpacitySliderMenuHost;
                    if (host != null && host.SliderControl != null)
                    {
                        maxW = Math.Max(maxW, host.SliderControl.Width);
                        continue;
                    }
                    var mi = raw as ToolStripMenuItem;
                    if (mi != null)
                    {
                        var wmi = mi as Win11MenuItem;
                        int rightPad = Win11MenuRenderer.GetRightPadding(mi.HasDropDownItems, d);
                        string sampleText = mi.Text ?? "";
                        if (sampleText.StartsWith("全局透明度 ("))
                            sampleText = "全局透明度 (100%)";
                        SizeF sz = g.MeasureString(sampleText, strip.Font, int.MaxValue, sf);
                        int hintW = 0;
                        string sampleHint = wmi != null ? (!string.IsNullOrEmpty(wmi.LiveHintText) ? wmi.LiveHintText : wmi.HintText) : null;
                        if (!string.IsNullOrEmpty(sampleHint))
                        {
                            if (sampleHint.EndsWith("%")) sampleHint = "100%";
                            using (Font hintFont = new Font("Microsoft YaHei UI", Math.Max(10.5f, 12f * d), FontStyle.Regular, GraphicsUnit.Pixel))
                            {
                                SizeF hsz = g.MeasureString(sampleHint, hintFont, int.MaxValue, sf);
                                hintW = (int)Math.Ceiling(hsz.Width) + (int)Math.Ceiling(18 * d);
                            }
                        }
                        int needed = textX + (int)Math.Ceiling(sz.Width) + hintW + (int)Math.Ceiling(8 * d) + rightPad;
                        if (needed > maxW) maxW = needed;
                    }
                }
            }

            strip.SuspendLayout();
            try
            {
                int firstIdx = -1, lastIdx = -1;
                for (int i = 0; i < strip.Items.Count; i++)
                {
                    if (!strip.Items[i].Available) continue;
                    if (firstIdx < 0) firstIdx = i;
                    lastIdx = i;
                }

                int totalH = 4; // ToolStripDropDownMenu internal top/bottom 2px display chrome
                for (int i = 0; i < strip.Items.Count; i++)
                {
                    ToolStripItem raw = strip.Items[i];
                    if (!raw.Available) continue;
                    int topM = (i == firstIdx) ? padY : 0;
                    int botM = (i == lastIdx) ? padY : 0;
                    raw.AutoSize = false;
                    raw.Padding = Padding.Empty;
                    raw.Margin = new Padding(0, topM, 0, botM);

                    var host = raw as OpacitySliderMenuHost;
                    if (host != null && host.SliderControl != null)
                    {
                        int hh = host.SliderControl.Height;
                        host.Size = new Size(maxW, hh);
                        totalH += topM + hh + botM;
                    }
                    else if (raw is ToolStripSeparator)
                    {
                        raw.Size = new Size(maxW, sepH);
                        totalH += topM + sepH + botM;
                    }
                    else
                    {
                        raw.Size = new Size(maxW, rowH);
                        totalH += topM + rowH + botM;
                    }
                }

                strip.AutoSize = false;
                strip.Size = new Size(maxW, totalH);
            }
            finally
            {
                strip.ResumeLayout(true);
            }
        }

        public static void PaintMenu(
            Graphics g,
            ToolStripDropDownMenu strip,
            bool isLight,
            Color accent,
            float dpiScale,
            bool showCheckCol,
            bool acrylicActive,
            Font glyphFont,
            bool isLiquidGlass = false)
        {
            float d = Math.Max(1f, dpiScale);
            int w = strip.ClientSize.Width;
            int h = strip.ClientSize.Height;
            if (w <= 0 || h <= 0) return;

            if (acrylicActive)
            {
                if (isLiquidGlass)
                {
                    // Apple iOS 26 Liquid Glass floating popup: lower translucent crystal fill over DWM blur
                    // + asymmetric directional 1px specular border + inset 0 1px 1px top meniscus inner glow
                    Color glaze = isLight ? Color.FromArgb(112, 248, 252, 255) : Color.FromArgb(108, 24, 28, 38);
                    using (Brush gb = new SolidBrush(glaze))
                        g.FillRectangle(gb, 0, 0, w, h);
                    int menuR = Math.Max(6, (int)Math.Round(8 * d));
                    Rectangle outerR = new Rectangle(0, 0, w - 1, h - 1);
                    using (GraphicsPath mp = FenceChromeForm.CreateRoundRectPath(outerR, menuR))
                    using (LinearGradientBrush specRim = new LinearGradientBrush(
                        outerR,
                        Color.FromArgb(isLight ? 235 : 190, 255, 255, 255),
                        Color.FromArgb(isLight ? 24 : 20, 220, 238, 255),
                        42f))
                    {
                        specRim.InterpolationColors = new ColorBlend(3)
                        {
                            Colors = new[]
                            {
                                Color.FromArgb(isLight ? 235 : 190, 255, 255, 255),
                                Color.FromArgb(isLight ? 72 : 54, 232, 244, 255),
                                Color.FromArgb(isLight ? 24 : 20, 220, 238, 255)
                            },
                            Positions = new[] { 0.0f, 0.42f, 1.0f }
                        };
                        using (Pen rimP = new Pen(specRim, Math.Max(1.0f, 1.05f * d)))
                            g.DrawPath(rimP, mp);
                    }
                    // Top inner specular meniscus highlight (inset 0 1px 1px rgba(255,255,255,0.42))
                    using (LinearGradientBrush topGlow = new LinearGradientBrush(
                        new Rectangle(2, 1, Math.Max(4, w - 4), Math.Max(2, (int)Math.Round(3 * d))),
                        Color.FromArgb(isLight ? 115 : 85, 255, 255, 255),
                        Color.FromArgb(0, 255, 255, 255),
                        90f))
                        g.FillRectangle(topGlow, menuR / 2, 1, Math.Max(4, w - menuR), Math.Max(2, (int)Math.Round(3 * d)));
                }
                else
                {
                    // Luminous WinUI 3 Acrylic tint glaze over live DWM DWMSBT_TRANSIENTWINDOW blur
                    // (bright milky frosted glass in Light mode, rich translucent charcoal in Dark mode)
                    Color glaze = isLight ? Color.FromArgb(148, 252, 252, 253) : Color.FromArgb(136, 44, 44, 46);
                    using (Brush gb = new SolidBrush(glaze))
                        g.FillRectangle(gb, 0, 0, w, h);
                }
            }
            else
            {
                Color bg = isLight ? Color.FromArgb(250, 250, 251) : Color.FromArgb(44, 44, 46);
                using (Brush b = new SolidBrush(bg))
                    g.FillRectangle(b, 0, 0, w, h);
                Color border = isLight ? Color.FromArgb(218, 220, 224) : Color.FromArgb(70, 72, 78);
                using (Pen bp = new Pen(border, 1f))
                    g.DrawRectangle(bp, 0, 0, w - 1, h - 1);
            }

            Color textCol = isLight ? Color.FromArgb(255, 25, 25, 27) : Color.FromArgb(255, 245, 245, 247);
            Color disabledCol = isLight ? Color.FromArgb(255, 146, 150, 158) : Color.FromArgb(255, 130, 134, 142);
            Color hintCol = isLight ? Color.FromArgb(255, 118, 122, 132) : Color.FromArgb(255, 162, 166, 178);
            Color iconCol = isLight ? Color.FromArgb(255, 32, 36, 42) : Color.FromArgb(255, 236, 238, 244);
            Color dangerCol = isLight ? Color.FromArgb(255, 196, 43, 28) : Color.FromArgb(255, 255, 140, 148);
            Color dangerHoverCol = isLight ? Color.FromArgb(20, 196, 43, 28) : Color.FromArgb(30, 255, 110, 118);
            Color checkCol = isLight ? Color.FromArgb(255, 30, 32, 36) : Color.FromArgb(255, 240, 242, 246);
            Color hoverCol = isLight ? Color.FromArgb(12, 0, 0, 0) : Color.FromArgb(16, 255, 255, 255);
            Color sepCol = isLight ? Color.FromArgb(18, 0, 0, 0) : Color.FromArgb(24, 255, 255, 255);
            Color chevronCol = isLight ? Color.FromArgb(145, 0, 0, 0) : Color.FromArgb(168, 255, 255, 255);

            int textX = Win11MenuRenderer.GetTextStartX(showCheckCol, d);
            int iconX = Win11MenuRenderer.GetIconStartX(showCheckCol, d);
            int iconBox = (int)Math.Round(16 * d);
            int checkX = (int)Math.Round(10 * d);
            int checkBox = (int)Math.Round(16 * d);
            int hoverInsetX = (int)Math.Round(4 * d);
            int hoverInsetY = Math.Max(1, (int)Math.Round(2 * d));
            int hoverRad = Math.Max(4, (int)Math.Round(4 * d));

            using (Font hintFont = new Font("Microsoft YaHei UI", Math.Max(10.5f, 12f * d), FontStyle.Regular, GraphicsUnit.Pixel))
            using (StringFormat sfCenter = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (StringFormat sfRight = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            using (StringFormat sfText = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            {
                foreach (ToolStripItem raw in strip.Items)
                {
                    if (!raw.Available) continue;
                    var sliderHost = raw as OpacitySliderMenuHost;
                    if (sliderHost != null && sliderHost.SliderControl != null)
                    {
                        // Paint slider foreground directly onto parent's unified Win11 Acrylic DIB (ZERO child HWND / ZERO seam!)
                        sliderHost.SliderControl.PaintContent(g, Point.Empty);
                        continue;
                    }
                    Rectangle b = raw.Bounds;
                    if (b.Width <= 0 || b.Height <= 0) continue;

                    if (raw is ToolStripSeparator)
                    {
                        int sy = b.Top + b.Height / 2;
                        using (Pen sp = new Pen(sepCol, 1f))
                            g.DrawLine(sp, 0, sy, w, sy);
                        continue;
                    }

                    var mi = raw as ToolStripMenuItem;
                    if (mi == null) continue;
                    var wmi = mi as Win11MenuItem;
                    bool isDanger = wmi != null && wmi.IsDestructive && mi.Enabled;

                    // Soft native Win11 rounded hover pill — upgraded to floating Liquid Glass capsule pill on Liquid Glass themes
                    if ((mi.Selected || mi.Pressed) && mi.Enabled)
                    {
                        Rectangle hr = new Rectangle(
                            hoverInsetX,
                            b.Top + hoverInsetY,
                            Math.Max(8, w - hoverInsetX * 2),
                            Math.Max(8, b.Height - hoverInsetY * 2));
                        int effHoverRad = isLiquidGlass ? Math.Max(hoverRad, hr.Height / 2) : hoverRad;
                        using (GraphicsPath hp = FenceChromeForm.CreateRoundRectPath(hr, effHoverRad))
                        {
                            Color pillFill = isDanger
                                ? dangerHoverCol
                                : (isLiquidGlass
                                    ? (isLight ? Color.FromArgb(mi.Pressed ? 115 : 88, 255, 255, 255) : Color.FromArgb(mi.Pressed ? 54 : 38, 255, 255, 255))
                                    : hoverCol);
                            using (Brush hb = new SolidBrush(pillFill))
                                g.FillPath(hb, hp);
                            if (isLiquidGlass && !isDanger)
                            {
                                using (LinearGradientBrush pillRim = new LinearGradientBrush(
                                    hr,
                                    Color.FromArgb(isLight ? 210 : 125, 255, 255, 255),
                                    Color.FromArgb(14, 255, 255, 255),
                                    40f))
                                using (Pen rp = new Pen(pillRim, 1f))
                                    g.DrawPath(rp, hp);
                            }
                        }
                    }

                    // Dedicated left indicator column (radio bullet '•' or thin checkmark '✓')
                    if (showCheckCol && mi.Checked)
                    {
                        float cx = checkX + checkBox / 2f;
                        float cy = b.Top + b.Height / 2f;
                        bool isRadio = wmi != null && wmi.IsRadioItem;
                        if (isRadio)
                        {
                            float dotD = Math.Max(4f, 4.4f * d);
                            using (Brush db = new SolidBrush(checkCol))
                                g.FillEllipse(db, cx - dotD / 2f, cy - dotD / 2f, dotD, dotD);
                        }
                        else
                        {
                            using (Pen cp = new Pen(checkCol, Math.Max(1.15f, 1.25f * d)))
                            {
                                cp.StartCap = LineCap.Round;
                                cp.EndCap = LineCap.Round;
                                cp.LineJoin = LineJoin.Round;
                                g.DrawLines(cp, new[]
                                {
                                    new PointF(cx - 4.0f * d, cy + 0.1f * d),
                                    new PointF(cx - 1.1f * d, cy + 3.0f * d),
                                    new PointF(cx + 4.3f * d, cy - 3.0f * d)
                                });
                            }
                        }
                    }

                    // Dedicated icon / color-swatch / glass-preview column
                    Rectangle iconRect = new Rectangle(iconX, b.Top, iconBox, b.Height);
                    string glassId = wmi != null ? wmi.GlassPreviewThemeId : null;
                    Color swatch = (wmi != null && !wmi.SwatchColor.IsEmpty)
                        ? wmi.SwatchColor
                        : (mi.Tag is Color ? (Color)mi.Tag : Color.Empty);
                    string glyph = (wmi != null && !string.IsNullOrEmpty(wmi.FluentGlyph))
                        ? wmi.FluentGlyph
                        : (mi.Tag as string);

                    if (!string.IsNullOrEmpty(glassId))
                    {
                        DrawGlassPreviewTile(g, iconRect, glassId, isLight, d);
                    }
                    else if (!swatch.IsEmpty)
                    {
                        int dotSz = Math.Max(11, (int)Math.Round(13 * d));
                        Rectangle dotR = new Rectangle(
                            iconRect.X + (iconRect.Width - dotSz) / 2,
                            b.Top + (b.Height - dotSz) / 2,
                            dotSz, dotSz);
                        using (Brush sb = new SolidBrush(swatch))
                            g.FillEllipse(sb, dotR);
                        using (Pen rim = new Pen(isLight ? Color.FromArgb(46, 0, 0, 0) : Color.FromArgb(85, 255, 255, 255), 1f))
                            g.DrawEllipse(rim, dotR);
                    }
                    else if (!string.IsNullOrEmpty(glyph) && glyphFont != null)
                    {
                        Color gCol = isDanger ? dangerCol : (mi.Enabled ? iconCol : disabledCol);
                        using (Brush gb = new SolidBrush(gCol))
                            g.DrawString(glyph, glyphFont, gb, iconRect, sfCenter);
                    }

                    // Crisp aligned text label + optional right-aligned Win11 secondary hint badge
                    int rightPad = Win11MenuRenderer.GetRightPadding(mi.HasDropDownItems, d);
                    string drawHint = wmi != null ? (!string.IsNullOrEmpty(wmi.LiveHintText) ? wmi.LiveHintText : wmi.HintText) : null;
                    int hintReserve = 0;
                    if (!string.IsNullOrEmpty(drawHint))
                    {
                        SizeF hsz = g.MeasureString(drawHint, hintFont, int.MaxValue, sfRight);
                        hintReserve = (int)Math.Ceiling(hsz.Width) + (int)Math.Ceiling(10 * d);
                        Rectangle hintRect = new Rectangle(
                            Math.Max(textX + 20, w - rightPad - hintReserve),
                            b.Top,
                            hintReserve,
                            b.Height);
                        using (Brush htb = new SolidBrush(mi.Enabled ? hintCol : disabledCol))
                            g.DrawString(drawHint, hintFont, htb, hintRect, sfRight);
                    }
                    Rectangle textRect = new Rectangle(
                        textX,
                        b.Top,
                        Math.Max(12, w - textX - rightPad - hintReserve),
                        b.Height);
                    string drawText = (wmi != null && !string.IsNullOrEmpty(wmi.LiveText)) ? wmi.LiveText : (mi.Text ?? "");
                    Color labelColor = isDanger ? dangerCol : (mi.Enabled ? textCol : disabledCol);
                    using (Brush tb = new SolidBrush(labelColor))
                        g.DrawString(drawText, strip.Font, tb, textRect, sfText);

                    // Ultra-thin native Win11 submenu chevron '>'
                    if (mi.HasDropDownItems)
                    {
                        float cx = w - 15f * d;
                        float cy = b.Top + b.Height / 2f;
                        float sz = 3.0f * d;
                        using (Pen ap = new Pen(chevronCol, Math.Max(1.0f, 1.05f * d)))
                        {
                            ap.StartCap = LineCap.Round;
                            ap.EndCap = LineCap.Round;
                            ap.LineJoin = LineJoin.Round;
                            g.DrawLines(ap, new[]
                            {
                                new PointF(cx - sz * 0.5f, cy - sz),
                                new PointF(cx + sz * 0.5f, cy),
                                new PointF(cx - sz * 0.5f, cy + sz)
                            });
                        }
                    }
                }
            }
        }

        private static void DrawGlassPreviewTile(Graphics g, Rectangle slot, string themeId, bool menuLight, float d)
        {
            int sz = Math.Max(12, (int)Math.Round(14 * d));
            Rectangle r = new Rectangle(
                slot.X + (slot.Width - sz) / 2,
                slot.Top + (slot.Height - sz) / 2,
                sz, sz);
            int rad = Math.Max(3, (int)Math.Round(3.5f * d));
            Color topCol, botCol, rimCol;
            bool isLiquid = themeId != null && themeId.StartsWith("liquid_");
            bool isSkeuo = themeId != null && themeId.StartsWith("skeuo_");
            bool isSharp = themeId != null && themeId.StartsWith("sharp_");
            bool isBrutal = themeId != null && themeId.StartsWith("brutal_");
            bool isSplitAuto = themeId == "win11_mica_auto" || themeId == "acrylic_auto";
            if (isLiquid) rad = Math.Max(4, (int)Math.Round(4.8f * d));
            else if (isSharp) rad = 0;
            else if (themeId == "paper_warm") rad = Math.Max(1, (int)Math.Round(1.2f * d));
            else if (isBrutal) rad = Math.Max(2, (int)Math.Round(2.0f * d));
            else if (themeId != null && themeId.StartsWith("win11_mica_")) rad = Math.Max(2, (int)Math.Round(2.5f * d));
            switch (themeId)
            {
                case "win11_mica_auto":
                    topCol = Color.FromArgb(245, 245, 247, 251);
                    botCol = Color.FromArgb(245, 36, 38, 44);
                    rimCol = Color.FromArgb(165, 148, 154, 168);
                    break;
                case "win11_mica_light":
                    topCol = Color.FromArgb(250, 250, 251, 253);
                    botCol = Color.FromArgb(250, 236, 240, 247);
                    rimCol = Color.FromArgb(165, 182, 188, 200);
                    break;
                case "win11_mica_dark":
                    topCol = Color.FromArgb(250, 44, 46, 52);
                    botCol = Color.FromArgb(250, 28, 30, 36);
                    rimCol = Color.FromArgb(160, 96, 102, 116);
                    break;
                case "win11_mica_tint":
                {
                    Color sysAcc = NativeMethods.GetSystemAccentColor();
                    topCol = Color.FromArgb(248, (242 + sysAcc.R) / 2, (244 + sysAcc.G) / 2, (248 + sysAcc.B) / 2);
                    botCol = Color.FromArgb(248, (186 + sysAcc.R) / 2, (192 + sysAcc.G) / 2, (204 + sysAcc.B) / 2);
                    rimCol = Color.FromArgb(170, sysAcc.R, sysAcc.G, sysAcc.B);
                    break;
                }
                case "acrylic_auto":
                    topCol = Color.FromArgb(238, 246, 248, 252);
                    botCol = Color.FromArgb(238, 42, 44, 50);
                    rimCol = Color.FromArgb(160, 140, 146, 160);
                    break;
                case "liquid_ice":
                    topCol = Color.FromArgb(245, 245, 250, 255);
                    botCol = Color.FromArgb(245, 206, 228, 254);
                    rimCol = Color.FromArgb(155, 130, 170, 220);
                    break;
                case "liquid_obsidian":
                    topCol = Color.FromArgb(245, 48, 56, 76);
                    botCol = Color.FromArgb(245, 16, 20, 30);
                    rimCol = Color.FromArgb(165, 125, 145, 180);
                    break;
                case "liquid_aqua":
                    topCol = Color.FromArgb(245, 136, 212, 255);
                    botCol = Color.FromArgb(245, 62, 152, 238);
                    rimCol = Color.FromArgb(155, 48, 130, 214);
                    break;
                case "liquid_champagne":
                    topCol = Color.FromArgb(245, 255, 238, 204);
                    botCol = Color.FromArgb(245, 244, 198, 142);
                    rimCol = Color.FromArgb(155, 200, 148, 86);
                    break;
                case "liquid_rose":
                    topCol = Color.FromArgb(245, 255, 224, 238);
                    botCol = Color.FromArgb(245, 238, 154, 194);
                    rimCol = Color.FromArgb(160, 198, 112, 154);
                    break;
                case "liquid_emerald":
                    topCol = Color.FromArgb(245, 186, 248, 228);
                    botCol = Color.FromArgb(245, 64, 186, 152);
                    rimCol = Color.FromArgb(155, 46, 150, 122);
                    break;
                case "acrylic_light":
                    topCol = Color.FromArgb(238, 248, 250, 252);
                    botCol = Color.FromArgb(238, 234, 238, 244);
                    rimCol = Color.FromArgb(160, 172, 178, 188);
                    break;
                case "acrylic_dark":
                    topCol = Color.FromArgb(238, 58, 60, 66);
                    botCol = Color.FromArgb(238, 38, 40, 46);
                    rimCol = Color.FromArgb(155, 108, 112, 124);
                    break;
                case "skeuo_linen":
                    topCol = Color.FromArgb(250, 224, 228, 235);
                    botCol = Color.FromArgb(250, 238, 235, 228);
                    rimCol = Color.FromArgb(190, 126, 132, 142);
                    break;
                case "skeuo_neumorph":
                    topCol = Color.FromArgb(252, 240, 244, 250);
                    botCol = Color.FromArgb(252, 222, 228, 238);
                    rimCol = Color.FromArgb(180, 168, 178, 196);
                    break;
                case "skeuo_neumorph_dark":
                    topCol = Color.FromArgb(252, 54, 58, 68);
                    botCol = Color.FromArgb(252, 32, 34, 40);
                    rimCol = Color.FromArgb(175, 96, 102, 118);
                    break;
                case "skeuo_walnut":
                    topCol = Color.FromArgb(252, 78, 54, 38);
                    botCol = Color.FromArgb(252, 244, 236, 220);
                    rimCol = Color.FromArgb(200, 128, 94, 64);
                    break;
                case "sharp_blueprint":
                    topCol = Color.FromArgb(250, 28, 44, 64);
                    botCol = Color.FromArgb(250, 18, 28, 42);
                    rimCol = NativeMethods.GetSystemAccentColor();
                    break;
                case "sharp_bauhaus":
                    topCol = Color.FromArgb(252, 252, 253, 255);
                    botCol = Color.FromArgb(252, 242, 244, 248);
                    rimCol = Color.FromArgb(220, 38, 44, 54);
                    break;
                case "brutal_cream":
                    topCol = Color.FromArgb(252, 255, 244, 212);
                    botCol = Color.FromArgb(252, 255, 251, 240);
                    rimCol = Color.FromArgb(245, 24, 24, 28);
                    break;
                case "brutal_dark":
                    topCol = Color.FromArgb(252, 28, 30, 42);
                    botCol = Color.FromArgb(252, 16, 18, 26);
                    rimCol = NativeMethods.GetSystemAccentColor();
                    break;
                case "minimal_light":
                    topCol = Color.FromArgb(250, 250, 251, 252);
                    botCol = Color.FromArgb(250, 242, 244, 247);
                    rimCol = Color.FromArgb(165, 186, 192, 202);
                    break;
                case "minimal_dark":
                    topCol = Color.FromArgb(250, 36, 40, 48);
                    botCol = Color.FromArgb(250, 26, 29, 36);
                    rimCol = Color.FromArgb(160, 82, 88, 104);
                    break;
                case "paper_warm":
                    topCol = Color.FromArgb(252, 252, 248, 240);
                    botCol = Color.FromArgb(252, 244, 236, 222);
                    rimCol = Color.FromArgb(170, 196, 182, 158);
                    break;
                case "frameless_clean":
                    topCol = Color.FromArgb(40, 255, 255, 255);
                    botCol = Color.FromArgb(25, 220, 228, 240);
                    rimCol = menuLight ? Color.FromArgb(135, 130, 140, 156) : Color.FromArgb(155, 185, 194, 210);
                    break;
                default: // liquid_clear
                    topCol = Color.FromArgb(235, 255, 255, 255);
                    botCol = Color.FromArgb(220, 218, 230, 246);
                    rimCol = menuLight ? Color.FromArgb(135, 140, 158, 182) : Color.FromArgb(165, 198, 214, 236);
                    break;
            }
            if (isBrutal)
            {
                Rectangle faceR = new Rectangle(r.X, r.Y, Math.Max(6, r.Width - 2), Math.Max(6, r.Height - 2));
                Rectangle shR = new Rectangle(faceR.X + 2, faceR.Y + 2, faceR.Width, faceR.Height);
                using (GraphicsPath sp = FenceChromeForm.CreateRoundRectPath(shR, rad))
                using (Brush sb = new SolidBrush(themeId == "brutal_cream" ? Color.FromArgb(230, 24, 24, 28) : Color.FromArgb(180, rimCol)))
                    g.FillPath(sb, sp);
                using (GraphicsPath fp = FenceChromeForm.CreateRoundRectPath(faceR, rad))
                using (LinearGradientBrush lb = new LinearGradientBrush(faceR, topCol, botCol, LinearGradientMode.Vertical))
                using (Pen rp = new Pen(rimCol, Math.Max(1.3f, 1.4f * d)))
                {
                    g.FillPath(lb, fp);
                    g.DrawPath(rp, fp);
                }
                return;
            }
            using (GraphicsPath p = FenceChromeForm.CreateRoundRectPath(r, rad))
            using (LinearGradientBrush lb = new LinearGradientBrush(r, topCol, botCol, isSplitAuto ? LinearGradientMode.ForwardDiagonal : LinearGradientMode.Vertical))
            using (Pen rp = new Pen(rimCol, 1f))
            {
                if (isSplitAuto)
                {
                    lb.InterpolationColors = new ColorBlend(4)
                    {
                        Colors = new[] { topCol, topCol, botCol, botCol },
                        Positions = new[] { 0.0f, 0.49f, 0.51f, 1.0f }
                    };
                }
                else if (isSkeuo && themeId != "skeuo_neumorph" && themeId != "skeuo_neumorph_dark")
                {
                    lb.InterpolationColors = new ColorBlend(4)
                    {
                        Colors = new[] { topCol, topCol, botCol, botCol },
                        Positions = new[] { 0.0f, 0.36f, 0.38f, 1.0f }
                    };
                }
                if (themeId == "frameless_clean")
                    rp.DashStyle = DashStyle.Dash;
                g.FillPath(lb, p);
                g.DrawPath(rp, p);
                if (isLiquid)
                {
                    using (Pen spec = new Pen(Color.FromArgb(215, 255, 255, 255), 1.1f))
                        g.DrawLine(spec, r.Left + 3, r.Top + 2, r.Right - 4, r.Top + 2);
                }
                else if (themeId == "sharp_bauhaus")
                {
                    using (Brush accB = new SolidBrush(NativeMethods.GetSystemAccentColor()))
                        g.FillRectangle(accB, r.Left + 1, r.Top + 1, Math.Max(2, r.Width - 1), Math.Max(2, (int)Math.Round(2.5f * d)));
                }
                else if (themeId == "sharp_blueprint")
                {
                    using (Pen bp = new Pen(rimCol, 1.2f))
                    {
                        g.DrawLine(bp, r.Left, r.Top, r.Left + 4, r.Top);
                        g.DrawLine(bp, r.Left, r.Top, r.Left, r.Top + 4);
                        g.DrawLine(bp, r.Right, r.Bottom, r.Right - 4, r.Bottom);
                        g.DrawLine(bp, r.Right, r.Bottom, r.Right, r.Bottom - 4);
                    }
                }
                else if (themeId == "paper_warm")
                {
                    using (Pen lp = new Pen(Color.FromArgb(95, 130, 108, 78), 1f))
                        g.DrawLine(lp, r.Left + 2, r.Top + Math.Max(4, r.Height / 3), r.Right - 2, r.Top + Math.Max(4, r.Height / 3));
                }
            }
        }
    }

    internal sealed class Win11AcrylicMenu : ContextMenuStrip, IWin11AcrylicMenu
    {
        private readonly bool _isLight;
        private readonly Color _accent;
        private readonly float _dpiScale;
        private readonly bool _showCheckColumn;
        private readonly bool _isLiquidGlass;
        private Font _menuFont;
        private Font _glyphFont;
        private bool _acrylicActive;
        private IntPtr _outsideClickHook;
        private NativeMethods.LowLevelMouseProc _outsideClickHookProc;

        public bool IsLightTheme { get { return _isLight; } }
        public Color AccentColor { get { return _accent; } }
        public float DpiScale { get { return _dpiScale; } }
        public bool ShowCheckColumn { get { return _showCheckColumn; } }
        public bool AcrylicActive { get { return _acrylicActive; } }
        internal bool HasOutsideClickHook { get { return _outsideClickHook != IntPtr.Zero; } }

        public Win11AcrylicMenu(bool isLight, Color accent, float dpiScale, bool showCheckColumn, bool isLiquidGlass = false)
        {
            _isLight = isLight;
            _accent = accent;
            _dpiScale = Math.Max(1f, dpiScale);
            _showCheckColumn = showCheckColumn;
            _isLiquidGlass = isLiquidGlass;
            _menuFont = new Font("Microsoft YaHei UI", 13.5f * _dpiScale, FontStyle.Regular, GraphicsUnit.Pixel);
            _glyphFont = new Font("Segoe Fluent Icons", 14f * _dpiScale, FontStyle.Regular, GraphicsUnit.Pixel);

            AutoSize = false;
            CanOverflow = false;
            Font = _menuFont;
            ShowImageMargin = false;
            ShowCheckMargin = false;
            DropShadowEnabled = false;
            Padding = Padding.Empty;
            Renderer = new Win11MenuRenderer(isLight, accent, _dpiScale);
        }

        public void ApplyUnifiedLayout()
        {
            Win11MenuSurfacePainter.ApplyUnifiedLayout(this, _dpiScale, _showCheckColumn);
        }

        internal static bool IsPointInMenuTree(ToolStripDropDown root, Point screenPt)
        {
            if (root == null || root.IsDisposed || !root.Visible) return false;
            Rectangle rect;
            NativeMethods.RECT wr;
            if (root.IsHandleCreated && NativeMethods.GetWindowRect(root.Handle, out wr))
                rect = Rectangle.FromLTRB(wr.Left, wr.Top, wr.Right, wr.Bottom);
            else
                rect = root.Bounds;
            if (rect.Contains(screenPt)) return true;

            foreach (ToolStripItem raw in root.Items)
            {
                var ddi = raw as ToolStripDropDownItem;
                if (ddi == null || !ddi.HasDropDownItems || ddi.DropDown == null || !ddi.DropDown.Visible)
                    continue;
                if (IsPointInMenuTree(ddi.DropDown, screenPt))
                    return true;
            }
            return false;
        }

        private void InstallOutsideClickHook()
        {
            if (_outsideClickHook != IntPtr.Zero || IsDisposed) return;
            try
            {
                _outsideClickHookProc = OutsideClickHookCallback;
                IntPtr hMod = NativeMethods.GetModuleHandle(null);
                _outsideClickHook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _outsideClickHookProc, hMod, 0);
            }
            catch { _outsideClickHook = IntPtr.Zero; }
        }

        private void UninstallOutsideClickHook()
        {
            if (_outsideClickHook != IntPtr.Zero)
            {
                try { NativeMethods.UnhookWindowsHookEx(_outsideClickHook); } catch { }
                _outsideClickHook = IntPtr.Zero;
            }
        }

        private IntPtr OutsideClickHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && !IsDisposed && Visible)
            {
                int msg = (int)wParam;
                if (msg == NativeMethods.WM_LBUTTONDOWN ||
                    msg == NativeMethods.WM_RBUTTONDOWN ||
                    msg == NativeMethods.WM_MBUTTONDOWN ||
                    msg == NativeMethods.WM_XBUTTONDOWN)
                {
                    try
                    {
                        var info = (NativeMethods.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(NativeMethods.MSLLHOOKSTRUCT));
                        Point pt = new Point(info.pt.X, info.pt.Y);
                        if (!IsPointInMenuTree(this, pt) && IsHandleCreated)
                        {
                            BeginInvoke((Action)(() =>
                            {
                                if (!IsDisposed && Visible)
                                    Close(ToolStripDropDownCloseReason.AppClicked);
                            }));
                        }
                    }
                    catch { }
                }
            }
            return NativeMethods.CallNextHookEx(_outsideClickHook, nCode, wParam, lParam);
        }

        protected override void OnOpening(System.ComponentModel.CancelEventArgs e)
        {
            ApplyUnifiedLayout();
            base.OnOpening(e);
            ApplyUnifiedLayout();
        }

        protected override void OnOpened(EventArgs e)
        {
            base.OnOpened(e);
            InstallOutsideClickHook();
        }

        protected override void OnClosed(ToolStripDropDownClosedEventArgs e)
        {
            UninstallOutsideClickHook();
            base.OnClosed(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            Invalidate();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.Style |= unchecked((int)NativeMethods.WS_CLIPCHILDREN);
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            _acrylicActive = NativeMethods.ApplyWin11AcrylicBackdrop(Handle, _isLight);
            if (!_acrylicActive)
                NativeMethods.ApplyWin11RoundedCorners(Handle);
        }

        private OpacitySliderMenuControl FindOpenEditingSlider()
        {
            return FindOpenEditingSliderIn(Items);
        }

        private static OpacitySliderMenuControl FindOpenEditingSliderIn(ToolStripItemCollection items)
        {
            if (items == null) return null;
            foreach (ToolStripItem item in items)
            {
                var mi = item as ToolStripMenuItem;
                if (mi == null || !mi.HasDropDownItems || mi.DropDown == null || !mi.DropDown.Visible) continue;
                var dd = mi.DropDown as Win11AcrylicDropDown;
                if (dd != null)
                {
                    var slider = dd.FindSliderControl();
                    if (slider != null && slider.IsEditingNumeric) return slider;
                }
                var nested = FindOpenEditingSliderIn(mi.DropDown.Items);
                if (nested != null) return nested;
            }
            return null;
        }

        protected override bool ProcessCmdKey(ref Message m, Keys keyData)
        {
            var slider = FindOpenEditingSlider();
            if (slider != null && slider.HandleCommandKey(keyData))
                return true;
            return base.ProcessCmdKey(ref m, keyData);
        }

        protected override bool ProcessDialogKey(Keys keyData)
        {
            var slider = FindOpenEditingSlider();
            if (slider != null && slider.HandleCommandKey(keyData))
                return true;
            if ((keyData & Keys.KeyCode) == Keys.Escape && Visible)
            {
                Close(ToolStripDropDownCloseReason.Keyboard);
                return true;
            }
            return base.ProcessDialogKey(keyData);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            // Belt-and-suspenders guard: never let WinForms paint classic blue ToolStripScrollButton ▲/▼ chrome over Acrylic menus
            for (int i = 0; i < Controls.Count; i++)
            {
                if (Controls[i].Visible) Controls[i].Visible = false;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_ACTIVATEAPP && m.WParam == IntPtr.Zero && Visible)
            {
                Close(ToolStripDropDownCloseReason.AppFocusChange);
            }
            else if (m.Msg == NativeMethods.WM_CANCELMODE && Visible)
            {
                Close(ToolStripDropDownCloseReason.AppFocusChange);
            }
            if (m.Msg == NativeMethods.WM_NCCALCSIZE)
            {
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == 0x0086 && _acrylicActive) // WM_NCACTIVATE: prevent DefWindowProc from painting classic Win32 WS_CAPTION title bar!
            {
                m.Result = new IntPtr(1);
                Invalidate();
                return;
            }
            if (m.Msg == 0x0085 && _acrylicActive) // WM_NCPAINT
            {
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == NativeMethods.WM_ERASEBKGND && _acrylicActive)
            {
                m.Result = (IntPtr)1;
                return;
            }
            if (m.Msg == NativeMethods.WM_PAINT && _acrylicActive && ClientSize.Width > 0 && ClientSize.Height > 0)
            {
                NativeMethods.PaintPremultipliedDib(Handle, ClientSize.Width, ClientSize.Height, g =>
                    Win11MenuSurfacePainter.PaintMenu(g, this, _isLight, _accent, _dpiScale, _showCheckColumn, true, _glyphFont, _isLiquidGlass));
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (_acrylicActive) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            Win11MenuSurfacePainter.PaintMenu(e.Graphics, this, _isLight, _accent, _dpiScale, _showCheckColumn, false, _glyphFont, _isLiquidGlass);
        }

        protected override void Dispose(bool disposing)
        {
            UninstallOutsideClickHook();
            if (disposing)
            {
                if (_menuFont != null) { _menuFont.Dispose(); _menuFont = null; }
                if (_glyphFont != null) { _glyphFont.Dispose(); _glyphFont = null; }
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class Win11AcrylicDropDown : ToolStripDropDownMenu, IWin11AcrylicMenu
    {
        private readonly bool _isLight;
        private readonly Color _accent;
        private readonly float _dpiScale;
        private readonly bool _showCheckColumn;
        private readonly bool _isLiquidGlass;
        private Font _menuFont;
        private Font _glyphFont;
        private bool _acrylicActive;

        public bool IsLightTheme { get { return _isLight; } }
        public Color AccentColor { get { return _accent; } }
        public float DpiScale { get { return _dpiScale; } }
        public bool ShowCheckColumn { get { return _showCheckColumn; } }
        public bool AcrylicActive { get { return _acrylicActive; } }

        public Win11AcrylicDropDown(bool isLight, Color accent, float dpiScale, bool showCheckColumn, bool isLiquidGlass = false)
        {
            _isLight = isLight;
            _accent = accent;
            _dpiScale = Math.Max(1f, dpiScale);
            _showCheckColumn = showCheckColumn;
            _isLiquidGlass = isLiquidGlass;
            _menuFont = new Font("Microsoft YaHei UI", 13.5f * _dpiScale, FontStyle.Regular, GraphicsUnit.Pixel);
            _glyphFont = new Font("Segoe Fluent Icons", 14f * _dpiScale, FontStyle.Regular, GraphicsUnit.Pixel);

            AutoSize = false;
            CanOverflow = false;
            Font = _menuFont;
            ShowImageMargin = false;
            ShowCheckMargin = false;
            DropShadowEnabled = false;
            Padding = Padding.Empty;
            Renderer = new Win11MenuRenderer(isLight, accent, _dpiScale);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (FindSliderControl() != null)
            {
                // Belt-and-suspenders guard: never show internal ToolStripScrollButton ▲/▼ arrows on the slider panel
                for (int i = 0; i < Controls.Count; i++)
                {
                    if (Controls[i].Visible) Controls[i].Visible = false;
                }
            }
        }

        public void ApplyUnifiedLayout()
        {
            Win11MenuSurfacePainter.ApplyUnifiedLayout(this, _dpiScale, _showCheckColumn);
        }

        internal OpacitySliderMenuControl FindSliderControl()
        {
            foreach (ToolStripItem item in Items)
            {
                var host = item as OpacitySliderMenuHost;
                if (host != null && host.SliderControl != null)
                    return host.SliderControl;
            }
            return null;
        }

        protected override void OnOpening(System.ComponentModel.CancelEventArgs e)
        {
            var slider = FindSliderControl();
            if (slider != null) slider.AttachOwner(this);
            ApplyUnifiedLayout();
            base.OnOpening(e);
            ApplyUnifiedLayout();
        }

        protected override void OnClosed(ToolStripDropDownClosedEventArgs e)
        {
            var slider = FindSliderControl();
            if (slider != null)
            {
                slider.EndNumericEdit(true);
                slider.CancelDrag();
            }
            base.OnClosed(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            var slider = FindSliderControl();
            if (slider != null)
            {
                slider.AttachOwner(this);
                slider.HandleMouseDown(e);
                return;
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var slider = FindSliderControl();
            if (slider != null)
            {
                slider.AttachOwner(this);
                slider.HandleMouseMove(e);
                return;
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            var slider = FindSliderControl();
            if (slider != null)
            {
                slider.HandleMouseUp(e);
                return;
            }
            if (e.Button == MouseButtons.Left)
            {
                var hitItem = GetItemAt(e.Location) as Win11MenuItem;
                if (hitItem != null && hitItem.OnDirectSubmenuClick != null && hitItem.HasDropDownItems)
                {
                    var action = hitItem.OnDirectSubmenuClick;
                    Win11MenuRenderer.CloseMenuChain(hitItem);
                    action();
                    return;
                }
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            var slider = FindSliderControl();
            if (slider != null)
            {
                slider.HandleMouseWheel(e);
                return;
            }
            base.OnMouseWheel(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            var slider = FindSliderControl();
            if (slider != null)
                slider.HandleMouseLeave();
            base.OnMouseLeave(e);
            Invalidate();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.Style |= unchecked((int)NativeMethods.WS_CLIPCHILDREN);
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            var slider = FindSliderControl();
            if (slider != null) slider.AttachOwner(this);
            _acrylicActive = NativeMethods.ApplyWin11AcrylicBackdrop(Handle, _isLight);
            if (!_acrylicActive)
                NativeMethods.ApplyWin11RoundedCorners(Handle);
        }

        protected override bool ProcessCmdKey(ref Message m, Keys keyData)
        {
            var slider = FindSliderControl();
            if (slider != null && slider.IsEditingNumeric)
            {
                if (slider.HandleCommandKey(keyData))
                    return true;
            }
            return base.ProcessCmdKey(ref m, keyData);
        }

        protected override bool ProcessDialogKey(Keys keyData)
        {
            var slider = FindSliderControl();
            if (slider != null && slider.IsEditingNumeric)
            {
                if (slider.HandleCommandKey(keyData))
                    return true;
            }
            return base.ProcessDialogKey(keyData);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_NCCALCSIZE)
            {
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == 0x0086 && _acrylicActive) // WM_NCACTIVATE: prevent DefWindowProc from painting classic Win32 WS_CAPTION title bar!
            {
                m.Result = new IntPtr(1);
                Invalidate();
                return;
            }
            if (m.Msg == 0x0085 && _acrylicActive) // WM_NCPAINT
            {
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == NativeMethods.WM_ERASEBKGND && _acrylicActive)
            {
                m.Result = (IntPtr)1;
                return;
            }
            if (m.Msg == NativeMethods.WM_PAINT && _acrylicActive && ClientSize.Width > 0 && ClientSize.Height > 0)
            {
                NativeMethods.PaintPremultipliedDib(Handle, ClientSize.Width, ClientSize.Height, g =>
                    Win11MenuSurfacePainter.PaintMenu(g, this, _isLight, _accent, _dpiScale, _showCheckColumn, true, _glyphFont, _isLiquidGlass));
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (_acrylicActive) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            Win11MenuSurfacePainter.PaintMenu(e.Graphics, this, _isLight, _accent, _dpiScale, _showCheckColumn, false, _glyphFont, _isLiquidGlass);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_menuFont != null) { _menuFont.Dispose(); _menuFont = null; }
                if (_glyphFont != null) { _glyphFont.Dispose(); _glyphFont = null; }
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Authentic Windows 11 WinUI 3 MenuFlyout factory & renderer helper.
    /// Produces true Transient Acrylic (DWMSBT_TRANSIENTWINDOW) menus with native DWM rounded corners,
    /// full-width hairline separators, 32 DIP row rhythm, and exact 1-column or 2-column ([•/✓] [Icon] [Text]) alignment.
    /// </summary>
    internal class Win11MenuRenderer : ToolStripProfessionalRenderer
    {
        public Win11MenuRenderer(bool isLight, Color accent, float dpiScale = 1f) : base(new Win11MenuColorTable(isLight))
        {
            RoundedEdges = false;
        }

        internal static int GetIconStartX(bool showCheckCol, float dpiScale)
        {
            return (int)Math.Round((showCheckCol ? 32 : 14) * Math.Max(1f, dpiScale));
        }

        internal static int GetTextStartX(bool showCheckCol, float dpiScale)
        {
            return (int)Math.Round((showCheckCol ? 58 : 42) * Math.Max(1f, dpiScale));
        }

        internal static int GetRightPadding(bool hasDropDown, float dpiScale)
        {
            float d = Math.Max(1f, dpiScale);
            return (int)Math.Round((hasDropDown ? 30 : 16) * d);
        }

        public static ContextMenuStrip CreateWin11Menu(bool isLight, Color accent, float dpiScale, bool showCheckColumn = false, bool isLiquidGlass = false)
        {
            return new Win11AcrylicMenu(isLight, accent, dpiScale, showCheckColumn, isLiquidGlass);
        }

        public static Win11MenuItem CreateMenuItem(string text, string fluentGlyph, float dpiScale, EventHandler onClick = null)
        {
            return new Win11MenuItem(text, fluentGlyph, dpiScale, onClick);
        }

        public static Win11MenuSeparator CreateSeparator(float dpiScale)
        {
            return new Win11MenuSeparator(dpiScale);
        }

        public static void StyleSubMenu(ToolStripMenuItem parent, bool isLight, Color accent, float dpiScale, bool showCheckColumn = false, bool isLiquidGlass = false)
        {
            parent.DropDown = new Win11AcrylicDropDown(isLight, accent, dpiScale, showCheckColumn, isLiquidGlass);
        }

        internal static void CloseMenuChain(ToolStripItem item)
        {
            ToolStripDropDown root = null;
            ToolStrip cur = item != null ? item.Owner : null;
            int guard = 0;
            while (cur != null && guard++ < 16)
            {
                var dd = cur as ToolStripDropDown;
                if (dd == null) break;
                root = dd;
                cur = dd.OwnerItem != null ? dd.OwnerItem.Owner : null;
            }
            if (root != null && !root.IsDisposed && root.Visible)
                root.Close(ToolStripDropDownCloseReason.ItemClicked);
        }

        public static Win11MenuItem CreateStyleSubMenu(
            string activeThemeId,
            bool isLight,
            Color accent,
            float dpiScale,
            Action<string> onSelectTheme)
        {
            string normActive = FenceTheme.NormalizeThemeId(activeThemeId);
            bool isLiquidMenu = FenceTheme.Resolve(normActive).StyleKind == CardStyleKind.LiquidGlass;
            var styleSub = CreateMenuItem("外观风格", "\uE81E", dpiScale);
            styleSub.HintText = FenceTheme.GetShortDisplayName(normActive);
            StyleSubMenu(styleSub, isLight, accent, dpiScale, true, isLiquidMenu);

            foreach (var grp in FenceTheme.StyleCatalog)
            {
                if (grp.StartsNewSection && styleSub.DropDownItems.Count > 0)
                    styleSub.DropDownItems.Add(CreateSeparator(dpiScale));
                bool isMulti = grp.Variants != null && grp.Variants.Length > 1;
                bool groupActive = FenceTheme.ThemeMatchesGroup(normActive, grp);
                string previewId = groupActive ? normActive : grp.PreviewThemeId;
                if (isMulti)
                {
                    // Allow clicking the level-2 style group item directly to select the FIRST item of its level-3 submenu,
                    // while hovering still opens the level-3 submenu for picking any specific variant!
                    string firstVariantId = grp.Variants[0].Key;
                    Action selectFirst = () =>
                    {
                        if (onSelectTheme != null) onSelectTheme(firstVariantId);
                    };
                    var groupItem = CreateMenuItem(grp.Name, null, dpiScale, (s, e) =>
                    {
                        CloseMenuChain(s as ToolStripItem);
                        selectFirst();
                    });
                    groupItem.OnDirectSubmenuClick = selectFirst;
                    groupItem.GlassPreviewThemeId = previewId;
                    groupItem.IsRadioItem = true;
                    groupItem.Checked = groupActive;
                    StyleSubMenu(groupItem, isLight, accent, dpiScale, true, isLiquidMenu);
                    foreach (var v in grp.Variants)
                    {
                        string tid = v.Key;
                        var vItem = CreateMenuItem(v.Value, null, dpiScale, (s, e) =>
                        {
                            if (onSelectTheme != null) onSelectTheme(tid);
                        });
                        vItem.GlassPreviewThemeId = tid;
                        vItem.IsRadioItem = true;
                        vItem.Checked = string.Equals(normActive, tid, StringComparison.OrdinalIgnoreCase);
                        groupItem.DropDownItems.Add(vItem);
                    }
                    styleSub.DropDownItems.Add(groupItem);
                }
                else
                {
                    string singleId = grp.Variants[0].Key;
                    var singleItem = CreateMenuItem(grp.Name, null, dpiScale, (s, e) =>
                    {
                        if (onSelectTheme != null) onSelectTheme(singleId);
                    });
                    singleItem.GlassPreviewThemeId = singleId;
                    singleItem.IsRadioItem = true;
                    singleItem.Checked = groupActive;
                    styleSub.DropDownItems.Add(singleItem);
                }
            }
            return styleSub;
        }

        public static Win11MenuItem CreateOpacitySubMenu(
            int initialPercent,
            bool isLight,
            Color accent,
            float dpiScale,
            Action<int> onChanged,
            out OpacitySliderMenuHost sliderHost)
        {
            int clamped = Math.Max(0, Math.Min(100, initialPercent));
            var sub = CreateMenuItem("卡片透明度", "\uE706", dpiScale);
            sub.HintText = string.Format("{0}%", clamped);
            var dd = new Win11AcrylicDropDown(isLight, accent, dpiScale, false);
            sub.DropDown = dd;
            var host = new OpacitySliderMenuHost(
                clamped,
                isLight,
                accent,
                dpiScale,
                pct =>
                {
                    // Update LiveHintText WITHOUT mutating sub.Text while the parent menu is open so WinForms
                    // NEVER triggers PerformLayout() or corrupts open menu bounds/hover regions!
                    sub.LiveHintText = string.Format("{0}%", pct);
                    if (sub.Owner != null && !sub.Owner.IsDisposed && sub.Owner.IsHandleCreated)
                        sub.Owner.Invalidate();
                    if (onChanged != null) onChanged(pct);
                },
                () =>
                {
                    ToolStripDropDown root = sub.Owner as ToolStripDropDown;
                    if (root != null) root.Close(ToolStripDropDownCloseReason.Keyboard);
                    else if (sub.DropDown != null) sub.DropDown.Close(ToolStripDropDownCloseReason.Keyboard);
                });
            sub.DropDownItems.Add(host);
            sliderHost = host;
            return sub;
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) { }
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e) { }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) { }
        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e) { }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) { }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { }
    }

    internal class Win11MenuColorTable : ProfessionalColorTable
    {
        private readonly bool _isLight;
        public Win11MenuColorTable(bool isLight) { _isLight = isLight; }
        public override Color ImageMarginGradientBegin { get { return _isLight ? Color.FromArgb(249, 249, 250) : Color.FromArgb(44, 44, 46); } }
        public override Color ImageMarginGradientMiddle { get { return ImageMarginGradientBegin; } }
        public override Color ImageMarginGradientEnd { get { return ImageMarginGradientBegin; } }
    }

    internal static class FrostedGlassTexture
    {
        private static Bitmap _grainTile;
        private static TextureBrush _grainBrush;
        private static readonly object _lock = new object();

        public static TextureBrush GetBrush()
        {
            lock (_lock)
            {
                if (_grainBrush != null) return _grainBrush;
                const int sz = 96;
                _grainTile = new Bitmap(sz, sz, PixelFormat.Format32bppArgb);
                var bd = _grainTile.LockBits(new Rectangle(0, 0, sz, sz), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try
                {
                    byte[] buf = new byte[Math.Abs(bd.Stride) * sz];
                    var rng = new Random(2026);
                    for (int y = 0; y < sz; y++)
                    {
                        int row = y * bd.Stride;
                        for (int x = 0; x < sz; x++)
                        {
                            int idx = row + x * 4;
                            // Delicate frosted glass micro-grain (subtle alternating bright/soft frost sparkles)
                            bool bright = rng.Next(2) == 0;
                            byte v = bright ? (byte)255 : (byte)210;
                            buf[idx] = v;
                            buf[idx + 1] = v;
                            buf[idx + 2] = v;
                            buf[idx + 3] = (byte)rng.Next(10, 26); // Subtle frosted tactility
                        }
                    }
                    Marshal.Copy(buf, 0, bd.Scan0, buf.Length);
                }
                finally
                {
                    _grainTile.UnlockBits(bd);
                }
                _grainBrush = new TextureBrush(_grainTile, WrapMode.Tile);
                return _grainBrush;
            }
        }
    }

    /// <summary>
    /// Interlayer Apple Liquid Glass backdrop embedded strictly BETWEEN Wallpaper Engine / Desktop Wallpaper (WorkerW)
    /// and Native Desktop Icons (SHELLDLL_DefView).
    /// Uses SetLayeredWindowAttributes(LWA_ALPHA) (proven 100% visible inside Windows 11 Build 26300 Progman!)
    /// with low translucent alpha (~18-24%) so LIVE 60 FPS Wallpaper Engine shines directly through in real time!
    /// </summary>
    public class FenceBackdropForm : Form
    {
        private IntPtr _interlayerParent = IntPtr.Zero;
        private IntPtr _interlayerInsertAfter = IntPtr.Zero;
        private bool _isEmbeddedInInterlayer;

        private Color _topColor = Color.FromArgb(255, 255, 255);
        private Color _midColor = Color.FromArgb(240, 246, 255);
        private Color _botColor = Color.FromArgb(248, 252, 255);
        private byte _lastAlpha = 0;
        private int _lastDstX = int.MinValue, _lastDstY = int.MinValue, _lastW = -1, _lastH = -1, _lastCornerR = -1;
        private bool _lastVisible;
        private Bitmap _opticalBmp;
        private Rectangle _optCardRect;
        private Rectangle _optBodyRect;
        private string _optThemeId;
        private int _optOpacityPct = -1;
        private int _optSurfaceGen = -1;
        private int _optDownscale = 0;
        private bool _useGrain = true;
        private NativeMethods.ReusableLayeredDib _paintDib;
        private int _paintSrcW;
        private int _paintSrcH;
        private Rectangle _hwndScreenBodyRect;
        private Rectangle _visibleScreenBodyRect;
        private bool _hasInPlaceCrop;

        internal bool HasVisibleScreenBodyRect { get { return _lastVisible && !_visibleScreenBodyRect.IsEmpty; } }
        internal Rectangle VisibleScreenBodyRect { get { return _visibleScreenBodyRect; } }
        internal int LastCornerRadius { get { return _lastCornerR > 0 ? _lastCornerR : 4; } }
        internal int SyncSetWindowPosCount { get; private set; }

        public FenceBackdropForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            // Pure black RGB(0,0,0) is reserved as LWA_COLORKEY so any uninitialized / corner pixel is
            // 100% hardware-transparent in DWM (eliminating SetWindowRgn black-corner flashes permanently!).
            BackColor = Color.Black;
            DoubleBuffered = false;
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint,
                true);
            SetStyle(
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                false);
        }

        private void BlitBackdropToHdc(IntPtr dstHdc)
        {
            if (dstHdc == IntPtr.Zero || _paintDib == null || !_paintDib.IsReady || _paintSrcW <= 0 || _paintSrcH <= 0)
                return;
            int dstW = Width;
            int dstH = Height;
            NativeMethods.RECT wr;
            if (IsHandleCreated && NativeMethods.GetWindowRect(Handle, out wr))
            {
                int rw = wr.Right - wr.Left;
                int rh = wr.Bottom - wr.Top;
                if (rw > 0 && rh > 0) { dstW = rw; dstH = rh; }
            }
            if (dstW <= 0 || dstH <= 0) return;
            // Always exact 1:1 BitBlt (never stretch colorkey pixels -> razor-sharp corners, zero dark fringe!)
            int blitW = Math.Min(dstW, _paintSrcW);
            int blitH = Math.Min(dstH, _paintSrcH);
            NativeMethods.BitBlt(dstHdc, 0, 0, blitW, blitH, _paintDib.MemDc, 0, 0, NativeMethods.SRCCOPY);
        }

        private void UploadOpticalToPaintDib(Bitmap opticalBmp, int dstW, int dstH, int cornerRadius)
        {
            if (opticalBmp == null || opticalBmp.Width <= 0 || opticalBmp.Height <= 0 || dstW <= 0 || dstH <= 0) return;
            if (_paintDib == null) _paintDib = new NativeMethods.ReusableLayeredDib();
            if (_paintDib.Draw(dstW, dstH, g =>
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                if (opticalBmp.Width == dstW && opticalBmp.Height == dstH)
                {
                    g.DrawImageUnscaled(opticalBmp, 0, 0);
                }
                else
                {
                    g.InterpolationMode = InterpolationMode.Bilinear;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    using (var ia = new ImageAttributes())
                    {
                        ia.SetWrapMode(WrapMode.TileFlipXY);
                        g.DrawImage(opticalBmp, new Rectangle(0, 0, dstW, dstH), 0, 0, opticalBmp.Width, opticalBmp.Height, GraphicsUnit.Pixel, ia);
                    }
                }
            }))
            {
                // Stamp exact 1:1 bottom-left & bottom-right rounded corner cutouts to RGB(0,0,0) hardware colorkey
                _paintDib.ApplyBottomRoundedColorKey(dstW, dstH, cornerRadius);
                _paintSrcW = dstW;
                _paintSrcH = dstH;
            }
        }

        private void RenderGradientToPaintDib(int w, int h, int cornerRadius)
        {
            if (w <= 0 || h <= 0) return;
            if (_paintDib == null) _paintDib = new NativeMethods.ReusableLayeredDib();
            Color safeTop = Color.FromArgb(255, Math.Max(4, (int)_topColor.R), Math.Max(4, (int)_topColor.G), Math.Max(4, (int)_topColor.B));
            Color safeMid = Color.FromArgb(255, Math.Max(4, (int)_midColor.R), Math.Max(4, (int)_midColor.G), Math.Max(4, (int)_midColor.B));
            Color safeBot = Color.FromArgb(255, Math.Max(4, (int)_botColor.R), Math.Max(4, (int)_botColor.G), Math.Max(4, (int)_botColor.B));
            if (_paintDib.Draw(w, h, g =>
            {
                Rectangle r = new Rectangle(0, 0, w, h);
                using (LinearGradientBrush b = new LinearGradientBrush(r, safeTop, safeBot, 90f))
                {
                    b.InterpolationColors = new ColorBlend(3)
                    {
                        Colors = new[] { safeTop, safeMid, safeBot },
                        Positions = new[] { 0.0f, 0.35f, 1.0f }
                    };
                    g.FillRectangle(b, r);
                }
                if (_useGrain)
                    g.FillRectangle(FrostedGlassTexture.GetBrush(), r);
            }))
            {
                _paintDib.ApplyBottomRoundedColorKey(w, h, cornerRadius);
                _paintSrcW = w;
                _paintSrcH = h;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= NativeMethods.WS_EX_TOOLWINDOW
                            | NativeMethods.WS_EX_LAYERED
                            | NativeMethods.WS_EX_TRANSPARENT
                            | NativeMethods.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_ERASEBKGND)
            {
                // Paint the valid glass DIB immediately into any newly exposed strip during resize/expand
                // so DWM NEVER composites zero-filled black edge pixels!
                if (m.WParam != IntPtr.Zero)
                    BlitBackdropToHdc(m.WParam);
                m.Result = (IntPtr)1;
                return;
            }
            if (m.Msg == NativeMethods.WM_PAINT && _paintDib != null && _paintDib.IsReady && _paintSrcW > 0 && _paintSrcH > 0)
            {
                NativeMethods.PAINTSTRUCT ps;
                IntPtr hdc = NativeMethods.BeginPaint(Handle, out ps);
                if (hdc != IntPtr.Zero)
                {
                    try { BlitBackdropToHdc(hdc); }
                    finally { NativeMethods.EndPaint(Handle, ref ps); }
                }
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == NativeMethods.WM_WINDOWPOSCHANGING && !_isEmbeddedInInterlayer)
            {
                var wp = (NativeMethods.WINDOWPOS)Marshal.PtrToStructure(m.LParam, typeof(NativeMethods.WINDOWPOS));
                wp.hwndInsertAfter = NativeMethods.HWND_BOTTOM;
                wp.flags &= ~NativeMethods.SWP_NOZORDER;
                wp.flags |= NativeMethods.SWP_NOACTIVATE;
                Marshal.StructureToPtr(wp, m.LParam, false);
            }
            base.WndProc(ref m);
        }

        public void AttachToInterlayer(IntPtr parentHwnd, IntPtr insertAfterHwnd, IntPtr fallbackOwner)
        {
            _lastDstX = int.MinValue;
            _lastVisible = false;
            _hwndScreenBodyRect = Rectangle.Empty;
            _visibleScreenBodyRect = Rectangle.Empty;
            _hasInPlaceCrop = false;
            if (!IsHandleCreated)
            {
                var ensure = Handle;
            }

            if (NativeMethods.IsWindow(parentHwnd) &&
                (insertAfterHwnd == NativeMethods.HWND_TOP || NativeMethods.GetParent(insertAfterHwnd) == parentHwnd))
            {
                _interlayerParent = parentHwnd;
                _interlayerInsertAfter = insertAfterHwnd;

                uint style = unchecked((uint)NativeMethods.GetWindowLong(Handle, NativeMethods.GWL_STYLE));
                style = (style & ~NativeMethods.WS_POPUP) | NativeMethods.WS_CHILD | NativeMethods.WS_CLIPSIBLINGS;
                NativeMethods.SetWindowLongPtr(Handle, NativeMethods.GWL_STYLE, new IntPtr(unchecked((int)style)));

                NativeMethods.SetParent(Handle, parentHwnd);

                // Re-apply WS_EX_LAYERED + LWA_ALPHA|LWA_COLORKEY AFTER SetParent (required by Win11 24H2/26300 Progman Raised Desktop!)
                int exStyle = NativeMethods.GetWindowLong(Handle, NativeMethods.GWL_EXSTYLE);
                exStyle |= NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
                NativeMethods.SetWindowLongPtr(Handle, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
                NativeMethods.SetLayeredWindowAttributes(Handle, 0, 52, NativeMethods.LWA_ALPHA | NativeMethods.LWA_COLORKEY);
                _lastAlpha = 52;

                if (NativeMethods.GetParent(Handle) == parentHwnd)
                {
                    _isEmbeddedInInterlayer = true;
                    NativeMethods.SetWindowPos(Handle, insertAfterHwnd, 0, 0, 0, 0,
                        NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
                    return;
                }
            }

            _isEmbeddedInInterlayer = false;
            _interlayerParent = _interlayerInsertAfter = IntPtr.Zero;
            uint fallbackStyle = unchecked((uint)NativeMethods.GetWindowLong(Handle, NativeMethods.GWL_STYLE));
            if ((fallbackStyle & NativeMethods.WS_CHILD) != 0)
            {
                NativeMethods.SetParent(Handle, IntPtr.Zero);
                fallbackStyle = (fallbackStyle & ~NativeMethods.WS_CHILD) | NativeMethods.WS_POPUP;
                NativeMethods.SetWindowLongPtr(Handle, NativeMethods.GWL_STYLE, new IntPtr(unchecked((int)fallbackStyle)));
            }
            NativeMethods.SetWindowLongPtr(Handle, NativeMethods.GWLP_HWNDPARENT, fallbackOwner);
            NativeMethods.SetLayeredWindowAttributes(Handle, 0, 52, NativeMethods.LWA_ALPHA | NativeMethods.LWA_COLORKEY);
            _lastAlpha = 52;
            SendToDesktopBottom();
        }

        public void HideBackdrop()
        {
            _lastVisible = false;
            _hwndScreenBodyRect = Rectangle.Empty;
            _visibleScreenBodyRect = Rectangle.Empty;
            _hasInPlaceCrop = false;
            if (!IsHandleCreated) return;
            NativeMethods.ShowWindow(Handle, NativeMethods.SW_HIDE);
        }

        /// <summary>
        /// Crops the visible body of this interlayer backdrop horizontally to <paramref name="keepScreenRect"/>
        /// purely in-place via LWA_COLORKEY(RGB(0,0,0)) + local BitBlt (ZERO SetWindowPos into Progman!).
        /// Eliminates cross-process Explorer stalls and DWM header/body tearing during adaptive animations.
        /// </summary>
        internal bool CropVisibleHorizontalBandInPlace(Rectangle keepScreenRect, int cornerRadius)
        {
            if (!_lastVisible || !IsHandleCreated || _paintDib == null || !_paintDib.IsReady ||
                _paintSrcW <= 0 || _paintSrcH <= 0 || _hwndScreenBodyRect.IsEmpty)
                return false;
            if (keepScreenRect.Top != _hwndScreenBodyRect.Top || keepScreenRect.Height != _hwndScreenBodyRect.Height)
                return false;
            int keepL = keepScreenRect.Left - _hwndScreenBodyRect.Left;
            int keepR = keepScreenRect.Right - _hwndScreenBodyRect.Left;
            if (keepL < 0 || keepR > _paintSrcW || keepR <= keepL)
                return false;
            if (keepScreenRect == _visibleScreenBodyRect)
                return true;

            int cr = Math.Max(4, cornerRadius);
            _paintDib.ApplyHorizontalCropColorKey(_paintSrcW, _paintSrcH, keepL, keepR, cr);
            _visibleScreenBodyRect = keepScreenRect;
            _lastCornerR = cr;
            _hasInPlaceCrop = true;
            NativeMethods.RedrawWindow(
                Handle,
                IntPtr.Zero,
                IntPtr.Zero,
                NativeMethods.RDW_INVALIDATE | NativeMethods.RDW_UPDATENOW | NativeMethods.RDW_NOERASE);
            return true;
        }

        public void SendToDesktopBottom()
        {
            if (!IsHandleCreated) return;
            IntPtr after = _isEmbeddedInInterlayer ? _interlayerInsertAfter : NativeMethods.HWND_BOTTOM;
            NativeMethods.SetWindowPos(
                Handle, after,
                0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
        }

        internal void SyncVisuals(
            Rectangle cardScreenRect,
            Rectangle bodyScreenRect,
            FenceTheme theme,
            int opacityPercent,
            int cornerRadius,
            float dpiScale,
            bool isAnimating,
            LiquidGlassOpticalEngine.OpticalSurface opticalSurface)
        {
            if (!IsHandleCreated)
            {
                var ensure = Handle;
            }

            if (opacityPercent <= 0 || theme == null || theme.StyleKind == CardStyleKind.Frameless)
            {
                HideBackdrop();
                return;
            }

            int w = Math.Max(4, bodyScreenRect.Width);
            int h = Math.Max(4, bodyScreenRect.Height);
            int cr = Math.Max(4, cornerRadius);
            bool hasOptical = opticalSurface != null && !opticalSurface.IsLiveWallpaper && opticalSurface.BlurBgr != null;
            // Only Win11 Acrylic uses frosted noise micro-grain; Apple Liquid Glass is optically smooth molten crystal!
            _useGrain = theme.StyleKind == CardStyleKind.Win11Acrylic;

            // Static optical Liquid Glass renders at 100% refracted alpha (255 for opacityPct>=12) to eliminate
            // double-exposure ghosting; live video wallpapers & other styles use unified smooth alpha curves.
            byte alphaByte = hasOptical
                ? LiquidGlassOpticalEngine.ComputeOpticalSurfaceAlpha(theme.StyleKind, opacityPercent, false)
                : LiquidGlassOpticalEngine.ComputeFallbackSurfaceAlpha(theme.StyleKind, opacityPercent, false);

            Color newTop = Color.FromArgb(255, theme.TopCaustic.R, theme.TopCaustic.G, theme.TopCaustic.B);
            Color newMid = Color.FromArgb(255, theme.BodyGlaze.R, theme.BodyGlaze.G, theme.BodyGlaze.B);
            Color newBot = Color.FromArgb(255, theme.BottomBounce.R, theme.BottomBounce.G, theme.BottomBounce.B);
            bool colorChanged = (newTop != _topColor || newMid != _midColor || newBot != _botColor);
            _topColor = newTop;
            _midColor = newMid;
            _botColor = newBot;

            bool opticalUpdated = false;
            bool cornerChanged = cr != _lastCornerR;
            if (hasOptical)
            {
                int targetDownscale = isAnimating ? 4 : 1;
                bool cacheValid = _opticalBmp != null &&
                    _optCardRect == cardScreenRect &&
                    _optBodyRect == bodyScreenRect &&
                    _optThemeId == theme.Id &&
                    _optOpacityPct == opacityPercent &&
                    _optSurfaceGen == opticalSurface.Generation &&
                    _optDownscale == targetDownscale;
                // Always render exact world-coordinate-locked optical glass (at ultra-fast 1/4-res ~0.5-0.7ms
                // during squeeze/resize animation, and crisp 1:1 native resolution on settle!) uploaded at
                // exact 1:1 size with hardware LWA_COLORKEY bottom rounded corners (ZERO SetWindowRgn, ZERO black corners!).
                if (!cacheValid)
                {
                    Rectangle localSlice = new Rectangle(
                        bodyScreenRect.X - cardScreenRect.X,
                        bodyScreenRect.Y - cardScreenRect.Y,
                        w, h);
                    Bitmap nextBmp = LiquidGlassOpticalEngine.RenderCardSlice(
                        opticalSurface, cardScreenRect, localSlice, cr + 1, theme, opacityPercent, dpiScale, false, true, targetDownscale);
                    if (nextBmp != null)
                    {
                        if (_opticalBmp != null) _opticalBmp.Dispose();
                        _opticalBmp = nextBmp;
                        _optCardRect = cardScreenRect;
                        _optBodyRect = bodyScreenRect;
                        _optThemeId = theme.Id;
                        _optOpacityPct = opacityPercent;
                        _optSurfaceGen = opticalSurface.Generation;
                        _optDownscale = targetDownscale;
                        UploadOpticalToPaintDib(_opticalBmp, w, h, cr);
                        _lastCornerR = cr;
                        opticalUpdated = true;
                    }
                }
                else if (cornerChanged || _hasInPlaceCrop || _paintSrcW != w || _paintSrcH != h || _paintDib == null || !_paintDib.IsReady)
                {
                    UploadOpticalToPaintDib(_opticalBmp, w, h, cr);
                    _lastCornerR = cr;
                    opticalUpdated = true;
                }
            }
            else
            {
                if (_opticalBmp != null)
                {
                    _opticalBmp.Dispose();
                    _opticalBmp = null;
                    _optDownscale = 0;
                    opticalUpdated = true;
                }
                if (colorChanged || cornerChanged || _hasInPlaceCrop || w != _paintSrcW || h != _paintSrcH || _paintDib == null || !_paintDib.IsReady)
                {
                    RenderGradientToPaintDib(w, h, cr);
                    _lastCornerR = cr;
                    opticalUpdated = true;
                }
            }
            _hasInPlaceCrop = false;

            if (alphaByte != _lastAlpha)
            {
                _lastAlpha = alphaByte;
                NativeMethods.SetLayeredWindowAttributes(Handle, 0, alphaByte, NativeMethods.LWA_ALPHA | NativeMethods.LWA_COLORKEY);
            }

            int dstX = bodyScreenRect.X;
            int dstY = bodyScreenRect.Y;
            if (_isEmbeddedInInterlayer && _interlayerParent != IntPtr.Zero)
            {
                var pt = new NativeMethods.POINT { X = bodyScreenRect.X, Y = bodyScreenRect.Y };
                NativeMethods.ScreenToClient(_interlayerParent, ref pt);
                dstX = pt.X;
                dstY = pt.Y;
            }

            bool needShow = !_lastVisible || !NativeMethods.IsWindowVisible(Handle);
            bool posChanged = dstX != _lastDstX || dstY != _lastDstY;
            bool sizeChanged = w != _lastW || h != _lastH;

            if (needShow || posChanged || sizeChanged)
            {
                // ZERO SetWindowRgn + LWA_COLORKEY(RGB(0,0,0)): both the rounded corner cutouts and any
                // newly allocated edge pixels are hardware-transparent in DWM (mathematically zero black flash!).
                uint swpFlags = NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER;
                if (needShow)
                    swpFlags |= NativeMethods.SWP_SHOWWINDOW;
                else
                    swpFlags |= NativeMethods.SWP_NOZORDER;
                if (!sizeChanged && !needShow)
                    swpFlags |= NativeMethods.SWP_NOSIZE;
                if (!posChanged && !needShow)
                    swpFlags |= NativeMethods.SWP_NOMOVE;

                IntPtr after = _isEmbeddedInInterlayer ? _interlayerInsertAfter : NativeMethods.HWND_BOTTOM;
                NativeMethods.SetWindowPos(Handle, after, dstX, dstY, w, h, swpFlags);
                SyncSetWindowPosCount++;
                _lastDstX = dstX;
                _lastDstY = dstY;
                _lastW = w;
                _lastH = h;
                _lastVisible = true;
            }
            _hwndScreenBodyRect = new Rectangle(bodyScreenRect.X, bodyScreenRect.Y, w, h);
            _visibleScreenBodyRect = _hwndScreenBodyRect;

            if (needShow || posChanged || sizeChanged || cornerChanged || colorChanged || opticalUpdated)
            {
                // Exact 1:1 BitBlt directly from _paintDib (<0.04ms, RDW_NOERASE) -> atomic shape + pixels!
                NativeMethods.RedrawWindow(
                    Handle,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    NativeMethods.RDW_INVALIDATE | NativeMethods.RDW_UPDATENOW | NativeMethods.RDW_NOERASE);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width <= 0 || Height <= 0) return;
            Rectangle r = new Rectangle(0, 0, Width, Height);
            if (_opticalBmp != null)
            {
                e.Graphics.CompositingMode = CompositingMode.SourceCopy;
                if (_opticalBmp.Width == Width && _opticalBmp.Height == Height)
                {
                    e.Graphics.DrawImageUnscaled(_opticalBmp, 0, 0);
                }
                else
                {
                    e.Graphics.InterpolationMode = InterpolationMode.Bilinear;
                    e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
                    using (var ia = new ImageAttributes())
                    {
                        ia.SetWrapMode(WrapMode.TileFlipXY);
                        e.Graphics.DrawImage(_opticalBmp, r, 0, 0, _opticalBmp.Width, _opticalBmp.Height, GraphicsUnit.Pixel, ia);
                    }
                }
                return;
            }
            using (LinearGradientBrush b = new LinearGradientBrush(r, _topColor, _botColor, 90f))
            {
                b.InterpolationColors = new ColorBlend(3)
                {
                    Colors = new[] { _topColor, _midColor, _botColor },
                    Positions = new[] { 0.0f, 0.35f, 1.0f }
                };
                e.Graphics.FillRectangle(b, r);
            }
            if (_useGrain)
                e.Graphics.FillRectangle(FrostedGlassTexture.GetBrush(), r);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_opticalBmp != null)
                {
                    _opticalBmp.Dispose();
                    _opticalBmp = null;
                }
                if (_paintDib != null)
                {
                    _paintDib.Dispose();
                    _paintDib = null;
                }
                if (_isEmbeddedInInterlayer && IsHandleCreated)
                {
                    try
                    {
                        NativeMethods.ShowWindow(Handle, NativeMethods.SW_HIDE);
                        NativeMethods.SetParent(Handle, IntPtr.Zero);
                    }
                    catch { }
                    _isEmbeddedInInterlayer = false;
                }
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Per-pixel layered click-through wallpaper mask placed strictly behind FenceChromeForm
    /// and strictly above SHELLDLL_DefView (SysListView32) ONLY during active fence drags.
    /// Masks ONLY the tight bounding rects of the dragged fence's stationary member icons with
    /// exact clean desktop wallpaper (Alpha==255), leaving all other pixels strictly Alpha==0.
    /// Completely hides old icons during drag with ZERO offscreen coordinate movement and ZERO LVIS_CUT residue.
    /// </summary>
    internal sealed class OldSlotMaskForm : Form
    {
        private IntPtr _insertAfter = IntPtr.Zero;
        internal bool IsMaskVisible { get; private set; }
        internal Rectangle MaskBounds { get; private set; }
        internal Rectangle[] MaskedScreenRects { get; private set; }

        public OldSlotMaskForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= NativeMethods.WS_EX_TOOLWINDOW
                            | NativeMethods.WS_EX_LAYERED
                            | NativeMethods.WS_EX_TRANSPARENT
                            | NativeMethods.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_WINDOWPOSCHANGING)
            {
                var wp = (NativeMethods.WINDOWPOS)Marshal.PtrToStructure(m.LParam, typeof(NativeMethods.WINDOWPOS));
                wp.flags |= NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER;
                if (_insertAfter != IntPtr.Zero && NativeMethods.IsWindow(_insertAfter))
                {
                    wp.hwndInsertAfter = _insertAfter;
                    wp.flags &= ~NativeMethods.SWP_NOZORDER;
                }
                else
                {
                    wp.hwndInsertAfter = NativeMethods.HWND_BOTTOM;
                    wp.flags &= ~NativeMethods.SWP_NOZORDER;
                }
                Marshal.StructureToPtr(wp, m.LParam, false);
            }
            base.WndProc(ref m);
        }

        public void EnsurePrepared()
        {
            if (IsDisposed || IsHandleCreated) return;
            var ensure = Handle;
        }

        public void ShowMask(Rectangle screenRect, Bitmap premulMask, IntPtr desktopOwner, IntPtr chromeHwnd)
        {
            ShowMask(screenRect, premulMask, null, desktopOwner, chromeHwnd);
        }

        public void ShowMask(Rectangle screenRect, Bitmap premulMask, Rectangle[] maskedScreenRects, IntPtr desktopOwner, IntPtr insertAfterHwnd)
        {
            if (premulMask == null || screenRect.Width <= 0 || screenRect.Height <= 0) return;
            if (!IsHandleCreated) { var ensure = Handle; }
            if (desktopOwner != IntPtr.Zero)
                NativeMethods.SetWindowLongPtr(Handle, NativeMethods.GWLP_HWNDPARENT, desktopOwner);

            _insertAfter = (insertAfterHwnd != IntPtr.Zero && NativeMethods.IsWindow(insertAfterHwnd))
                ? insertAfterHwnd : NativeMethods.HWND_BOTTOM;
            MaskBounds = screenRect;
            MaskedScreenRects = maskedScreenRects ?? new Rectangle[0];
            NativeMethods.PresentLayeredBitmap(Handle, premulMask, screenRect.X, screenRect.Y);
            NativeMethods.SetWindowPos(
                Handle,
                _insertAfter,
                screenRect.X, screenRect.Y, screenRect.Width, screenRect.Height,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_NOOWNERZORDER);
            IsMaskVisible = true;
        }

        public void EnsureBehind(IntPtr chromeHwnd)
        {
            if (!IsMaskVisible || !IsHandleCreated) return;
            _insertAfter = (chromeHwnd != IntPtr.Zero && NativeMethods.IsWindow(chromeHwnd))
                ? chromeHwnd : NativeMethods.HWND_BOTTOM;
            NativeMethods.SetWindowPos(
                Handle, _insertAfter, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
        }

        public void HideMask()
        {
            IsMaskVisible = false;
            MaskBounds = Rectangle.Empty;
            MaskedScreenRects = null;
            _insertAfter = IntPtr.Zero;
            if (IsHandleCreated)
                NativeMethods.ShowWindow(Handle, NativeMethods.SW_HIDE);
        }
    }

    /// <summary>
    /// True per-pixel translucent Apple Liquid Glass frame rendered via UpdateLayeredWindow:
    /// - At rest: interior pixels have Alpha == 0 (100% natively mouse click-through to Windows Desktop!),
    ///   while the sheer translucent Title Bar + Directional Specular Rim show LIVE Wallpaper Engine underneath
    ///   with silky GPU-antialiased rounded corners (zero jagged SetWindowRgn!).
    /// - Explorer draws the icons throughout a drag. The frame follows confirmed whole-cell moves.
    /// </summary>
    public class FenceChromeForm : Form
    {
        private readonly FenceManager _manager;
        public FenceConfig Config { get; private set; }
        public FenceBackdropForm Backdrop { get; private set; }

        public float DpiScale { get; private set; }
        private int _headerHeight = 40;
        public int HeaderHeight { get { return _headerHeight; } }
        public int RegionBorderThickness { get { return Math.Max(4, (int)Math.Round(4 * DpiScale)); } }
        public int CornerRadius { get { return FenceTheme.Resolve(Config).GetCornerRadius(DpiScale); } }
        private int CornerGrab { get { return Math.Max(16, (int)Math.Round(18 * DpiScale)); } }

        private bool _hoverMenuBtn;
        private bool _desktopVisible = true;
        private bool _startingInteraction;
        private bool _releasedDuringStart;
        private bool _dragPending;
        private bool _isDragging;
        private bool _isDragSurfaceActive;
        private bool _dragReleasePending;
        private bool _dragRelocated;
        private bool _isDragOverlapping;
        private Bitmap _dragNativeIconsLayer;
        private Bitmap _dragOldSlotMaskLayer;
        private OldSlotMaskForm _oldSlotMask;
        private bool _oldSlotMaskActive;
        internal OldSlotMaskForm OldSlotMask { get { return _oldSlotMask; } }
        private sealed class DragPreWarm : IDisposable
        {
            public Bitmap Layer;
            public Bitmap OldSlotMask;
            public WallpaperCaptureDiag WpDiag;
            public Rectangle FenceBounds;
            public int HeaderHeight;
            public int HostGeneration;
            public int DesktopItemCount;
            public bool AnySelected;
            public bool DesktopWasForeground;
            public long CapturedAtMs;
            public List<DesktopIconInfo> Members;

            public void Dispose()
            {
                if (Layer != null)
                {
                    Layer.Dispose();
                    Layer = null;
                }
                if (OldSlotMask != null)
                {
                    OldSlotMask.Dispose();
                    OldSlotMask = null;
                }
            }
        }
        private DragPreWarm _dragPreWarm;
        private readonly Timer _hoverWarmTimer;
        private long _hoverWarmCooldownUntilMs = -10000;
        private string _lastPreWarmInfo = "none";
        private string _lastPreWarmRejectReason = "none";
        private bool _asyncCaptureInFlight;
        private int _dragSessionSeq;
        private readonly Stopwatch _dragPerfWatch = new Stopwatch();
        private double _perfDownMs;
        private bool _perfHadPreWarmAtDown;
        private bool _perfDidDownPreWarm;
        private double _perfSinceDownToStartMs;
        private double _perfBeginDragMs;
        private double _perfCaptureMs;
        private bool _perfAdoptedPreWarm;
        private bool _perfUsedAsyncMidDragCap;
        private NativeMethods.CaptureDiag _perfCapDiag;
        private WallpaperCaptureDiag _perfWpDiag;
        private double _perfRedrawMs;
        private double _perfMaskTotalMs;
        private bool _perfOldSlotMaskShown;
        private double _perfStartEndMs;
        private bool _perfLoggedFirstStep;
        private double _perfFirstStepSinceDownMs;
        private double _perfFirstStepSinceStartMs;
        private int _perfFirstStepDx;
        private int _perfFirstStepDy;
        private double _perfFirstStepAnimMs;
        private Point _dragStartMouse;
        private Rectangle _dragStartBounds;
        private int _dragStartLeftPad;
        private double _curDragIconOffsetX;
        private double _velDragIconOffsetX;
        private double _targetDragIconOffsetX;
        private Point? _lastDragCandidate;
        private bool _dragDpiChanged;
        private int _dragStartOuterCol;
        private int _dragStartOuterRow;
        private int _dragStepCol;
        private int _dragStepRow;
        private DesktopGridMetrics _dragMetrics;
        private Rectangle[] _dragWorkAreas;
        private List<DesktopIconInfo> _capturedMembers;

        private enum ResizeEdge { None, Left, Right, Top, Bottom, TopLeft, TopRight, BottomLeft, BottomRight }
        private ResizeEdge _pendingResizeEdge = ResizeEdge.None;
        private ResizeEdge _resizeEdge = ResizeEdge.None;
        private Point _resizeStartMouse;
        private int _resizeStartCol, _resizeStartRow, _resizeStartCols, _resizeStartRows;
        private int _resizeStepCol, _resizeStepRow;
        private DesktopGridMetrics _resizeMetrics;
        private Rectangle _resizeWorkArea;
        private Rectangle[] _resizeWorkAreas;

        private class ResizeMemberTrack
        {
            public int Index;
            public string Identity;
            public int Col;
            public int Row;
            public Point StartClientPos;
            public Point CurrentClientPos;
            public Point AnimTargetClientPos;
            public double CurX;
            public double CurY;
            public double VelX;
            public double VelY;
            public bool EverMoved;
        }
        private List<ResizeMemberTrack> _resizeTracks;

        private Form _renamePopup;
        private bool _isHeaderRenaming;
        private Rectangle _insertionBarRect = Rectangle.Empty;
        private Font _titleFont;
        private readonly WidgetRuntimeState _widgetState = new WidgetRuntimeState();
        internal WidgetRuntimeState WidgetState { get { return _widgetState; } }

        internal void AttachInlinePopup(Form popup)
        {
            CloseRenamePopup();
            _renamePopup = popup;
        }

        internal void DetachInlinePopup(Form popup)
        {
            if (_renamePopup == popup)
                _renamePopup = null;
        }

        internal void OnWidgetTick()
        {
            if (IsDisposed || !IsHandleCreated || !_desktopVisible || !Config.IsWidgetCard || IsInteracting)
                return;
            string toastTitle, toastBody;
            bool needRedraw = DesktopWidgetRenderer.TickOneSecond(Config, _widgetState, out toastTitle, out toastBody);
            if (!string.IsNullOrEmpty(toastTitle))
            {
                _manager.SaveConfig();
                _manager.ShowWidgetToast(toastTitle, toastBody);
            }
            if (needRedraw)
                RedrawLayeredSurface();
        }

        // Smooth frame-rate-independent critically damped 2nd-order spring animation
        private readonly Timer _animTimer;
        private readonly Stopwatch _animWatch = new Stopwatch();
        private bool _holdingHighResTimer;
        private double _animLastMs;
        private double _curL, _curT, _curR, _curB;
        private double _velL, _velT, _velR, _velB;
        private Rectangle _animTargetBounds;
        private bool _releasePending;
        private bool _completingInteraction;
        private Bitmap _widgetOpticalBmp;
        private Rectangle _widgetOptCardRect;
        private Rectangle _widgetOptBodyRect;
        private string _widgetOptThemeId;
        private int _widgetOptOpacityPct = -1;
        private int _widgetOptSurfaceGen;
        private int _widgetOptDownscale;
        private NativeMethods.ReusableLayeredDib _layeredDib;
        private ContextMenuStrip _activeContextMenu;
        private int _lastMenuClosedTickMs = int.MinValue;
        private bool _hasOldSlotGlassBridge;
        private Rectangle _backdropCoreScreenRect;
        private int _backdropCoreCornerR;
        private bool _lastLayeredWasFastAnim;
        internal LiquidGlassOpticalEngine.OpticalSurface TestOpticalSurfaceOverride { get; set; }
        // Interactive Apple iOS 26 Liquid Glass pointer specular flow & underdamped jelly capsule spring
        // (strictly idle-stopped when settled -> 0% idle CPU!)
        private readonly Timer _hoverFxTimer;
        private readonly Stopwatch _hoverFxWatch = new Stopwatch();
        private double _hoverFxLastMs;
        private bool _hoverHeaderActive;
        private double _hoverSheenTargetX;
        private double _hoverSheenX;
        private double _hoverSheenAlpha;
        private double _menuPillScale = 1.0;
        private double _menuPillVel = 0.0;
        private double _menuPillTargetScale = 1.0;
        internal bool IsAnimating { get { return _animTimer != null && _animTimer.Enabled; } }
        internal bool CompletingInteraction { get { return _startingInteraction || _completingInteraction; } }
        internal bool IsActivelyDragging { get { return _isDragging || _dragReleasePending; } }
        internal bool IsActivelyResizing { get { return _resizeEdge != ResizeEdge.None || _releasePending; } }
        internal bool HasOldSlotGlassBridge { get { return _hasOldSlotGlassBridge; } }
        internal bool HasBackdropWingMode { get { return !_backdropCoreScreenRect.IsEmpty; } }
        internal bool IsInteracting
        {
            get
            {
                return _startingInteraction || _dragPending || _pendingResizeEdge != ResizeEdge.None ||
                       _isDragging || _dragReleasePending ||
                       _resizeEdge != ResizeEdge.None || _releasePending || _completingInteraction;
            }
        }
        internal bool HasActiveOldSlotMask
        {
            get { return _oldSlotMaskActive && _oldSlotMask != null && _oldSlotMask.IsMaskVisible; }
        }
        internal IntPtr OldSlotMaskHandle
        {
            get { return (_oldSlotMask != null && !_oldSlotMask.IsDisposed && _oldSlotMask.IsHandleCreated) ? _oldSlotMask.Handle : IntPtr.Zero; }
        }
        internal void GetDragStartGridOrigin(out int col, out int row)
        {
            col = _dragStartOuterCol;
            row = _dragStartOuterRow;
        }

        public FenceChromeForm(FenceManager manager, FenceConfig config)
        {
            _manager = manager;
            Config = config;
            DpiScale = NativeMethods.GetWindowDpiScale(IntPtr.Zero);
            RebuildFonts();
            Backdrop = new FenceBackdropForm();

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;

            _animTimer = new Timer { Interval = 8 };
            _animTimer.Tick += OnAnimTimerTick;

            _hoverWarmTimer = new Timer { Interval = 50 };
            _hoverWarmTimer.Tick += OnHoverWarmTimerTick;

            _hoverFxTimer = new Timer { Interval = 16 };
            _hoverFxTimer.Tick += OnHoverFxTick;
        }

        internal static void StepUnderdampedSpring(ref double cur, ref double vel, double target, double omega, double zeta, double dt)
        {
            double disp = cur - target;
            double acc = -omega * omega * disp - 2.0 * zeta * omega * vel;
            vel += acc * dt;
            cur += vel * dt;
        }

        private void StopHoverFx(bool resetInstant = false)
        {
            if (_hoverFxTimer != null && _hoverFxTimer.Enabled)
                _hoverFxTimer.Stop();
            if (resetInstant)
            {
                _hoverHeaderActive = false;
                _hoverSheenAlpha = 0.0;
                _menuPillScale = 1.0;
                _menuPillVel = 0.0;
                _menuPillTargetScale = 1.0;
            }
        }

        private void EnsureHoverFxRunning()
        {
            if (IsDisposed || !IsHandleCreated || !_desktopVisible || IsInteracting) return;
            if (!_hoverFxTimer.Enabled)
            {
                _hoverFxWatch.Restart();
                _hoverFxLastMs = 0;
                _hoverFxTimer.Start();
            }
        }

        private void OnHoverFxTick(object sender, EventArgs e)
        {
            if (IsDisposed || !IsHandleCreated || !_desktopVisible || IsInteracting)
            {
                StopHoverFx(true);
                return;
            }
            if (FenceTheme.Resolve(Config).StyleKind != CardStyleKind.LiquidGlass)
            {
                StopHoverFx(true);
                return;
            }
            double nowMs = _hoverFxWatch.Elapsed.TotalMilliseconds;
            double dt = Math.Min(0.035, Math.Max(0.004, (nowMs - _hoverFxLastMs) / 1000.0));
            _hoverFxLastMs = nowMs;

            double targetAlpha = _hoverHeaderActive ? 1.0 : 0.0;
            double blendA = 1.0 - Math.Exp(-16.0 * dt);
            _hoverSheenAlpha += (targetAlpha - _hoverSheenAlpha) * blendA;
            double blendX = 1.0 - Math.Exp(-20.0 * dt);
            _hoverSheenX += (_hoverSheenTargetX - _hoverSheenX) * blendX;

            // Underdamped iOS jelly spring (zeta=0.58, omega=28) for capsule button tactile feedback
            StepUnderdampedSpring(ref _menuPillScale, ref _menuPillVel, _menuPillTargetScale, 28.0, 0.58, dt);

            bool settled =
                Math.Abs(targetAlpha - _hoverSheenAlpha) < 0.01 &&
                (!_hoverHeaderActive || Math.Abs(_hoverSheenTargetX - _hoverSheenX) < 0.8) &&
                Math.Abs(_menuPillTargetScale - _menuPillScale) < 0.004 &&
                Math.Abs(_menuPillVel) < 0.04;
            if (settled)
            {
                _hoverSheenAlpha = targetAlpha;
                _hoverSheenX = _hoverSheenTargetX;
                _menuPillScale = _menuPillTargetScale;
                _menuPillVel = 0.0;
                _hoverFxTimer.Stop();
            }
            RedrawLayeredSurface();
        }

        private void StartAnimTimer()
        {
            if (!_holdingHighResTimer)
            {
                NativeMethods.AcquireHighResTimer();
                _holdingHighResTimer = true;
            }
            if (!_animTimer.Enabled)
                _animTimer.Start();
        }

        private void StopAnimTimer()
        {
            if (_animTimer != null && _animTimer.Enabled)
                _animTimer.Stop();
            _animWatch.Stop();
            if (_holdingHighResTimer)
            {
                _holdingHighResTimer = false;
                NativeMethods.ReleaseHighResTimer();
            }
        }

        private void RebuildFonts()
        {
            if (_titleFont != null) _titleFont.Dispose();
            _titleFont = new Font("Microsoft YaHei UI", 13.5f * DpiScale, FontStyle.Regular, GraphicsUnit.Pixel);
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_LAYERED;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            UpdateDpiScale();
            AttachToDesktopLayer();
            SyncBoundsFromGrid(_manager.GetGridMetrics());
        }

        public void UpdateDpiScale()
        {
            float newScale = NativeMethods.GetWindowDpiScale(Handle);
            if (Math.Abs(newScale - DpiScale) > 0.02f)
            {
                DpiScale = newScale;
                RebuildFonts();
            }
        }

        public void AttachToDesktopLayer()
        {
            IntPtr owner = _manager.GetDesktopOwner();
            if (IsHandleCreated)
            {
                NativeMethods.SetWindowLongPtr(Handle, NativeMethods.GWLP_HWNDPARENT, owner);
            }
            IntPtr interParent, interAfter;
            _manager.GetInterlayerHost(out interParent, out interAfter);
            Backdrop.AttachToInterlayer(interParent, interAfter, owner);
            SendToDesktopBottom();
        }

        private bool _applyingZOrderAnchor;
        private bool _hidingIntentionally;

        internal void SetApplyingZOrderAnchor(bool active)
        {
            _applyingZOrderAnchor = active;
        }

        public void SendToDesktopBottom()
        {
            if (IsHandleCreated)
            {
                IntPtr owner = _manager != null ? _manager.GetDesktopOwner() : IntPtr.Zero;
                IntPtr after = _manager != null ? _manager.GetDesktopChromeInsertAfter(Handle) : NativeMethods.HWND_BOTTOM;
                const uint flags = NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE |
                                   NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER;
                _applyingZOrderAnchor = true;
                try
                {
                    NativeMethods.SetWindowPos(Handle, after, 0, 0, 0, 0, flags);
                    if (after != NativeMethods.HWND_TOP &&
                        owner != IntPtr.Zero &&
                        FenceManager.IsWindowBehindDesktop(Handle, owner))
                    {
                        NativeMethods.SetWindowPos(Handle, NativeMethods.HWND_TOP, 0, 0, 0, 0, flags);
                    }
                }
                finally
                {
                    _applyingZOrderAnchor = false;
                }
            }
            Backdrop.SendToDesktopBottom();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_MOUSEACTIVATE)
            {
                // Keep clicking/dragging a desktop fence strictly non-activating so it NEVER steals focus,
                // never exits Win+D Show Desktop mode, and never pulls DesktopOwner (Progman) above sibling fences!
                m.Result = (IntPtr)NativeMethods.MA_NOACTIVATE;
                return;
            }
            if (m.Msg == NativeMethods.WM_SYSCOMMAND)
            {
                // Never let Win+D / Win+M minimize a desktop fence overlay!
                if ((m.WParam.ToInt64() & 0xFFF0) == NativeMethods.SC_MINIMIZE)
                {
                    m.Result = IntPtr.Zero;
                    return;
                }
            }
            else if (m.Msg == NativeMethods.WM_WINDOWPOSCHANGING)
            {
                var wp = (NativeMethods.WINDOWPOS)Marshal.PtrToStructure(m.LParam, typeof(NativeMethods.WINDOWPOS));
                if (_desktopVisible && !_hidingIntentionally && (wp.flags & NativeMethods.SWP_HIDEWINDOW) != 0)
                {
                    // Prevent Windows Win+D Show-Desktop transitions from momentarily hiding visible fence chrome.
                    wp.flags &= ~NativeMethods.SWP_HIDEWINDOW;
                }
                if (_applyingZOrderAnchor)
                {
                    wp.flags |= NativeMethods.SWP_NOOWNERZORDER;
                }
                else if (_oldSlotMaskActive && _oldSlotMask != null && _oldSlotMask.IsMaskVisible)
                {
                    // Preserve Z-order directly above OldSlotMaskForm during drag moves so the moving fence
                    // never slips behind the stationary old-slot wallpaper mask and never moves DesktopOwner.
                    wp.flags |= NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOOWNERZORDER;
                }
                else if ((wp.flags & NativeMethods.SWP_NOZORDER) != 0)
                {
                    // Caller only moves/resizes/repaints without requesting Z-order change: do not churn Z-order.
                }
                else if ((wp.flags & NativeMethods.SWP_NOACTIVATE) != 0)
                {
                    // Windows is atomically raising/lowering DesktopOwner together with its owned fences
                    // (e.g. Win+D Show Desktop): do NOT fight Windows' atomic wp.hwndInsertAfter, eliminating
                    // the 1-frame header flicker on Win+D! EnsureChromeAboveDesktop repairs any edge cases.
                }
                else
                {
                    // External activation attempt: keep strictly above DesktopOwner and below all normal apps.
                    wp.hwndInsertAfter = _manager != null ? _manager.GetDesktopChromeInsertAfter(Handle) : NativeMethods.HWND_BOTTOM;
                    wp.flags &= ~NativeMethods.SWP_NOZORDER;
                    wp.flags |= NativeMethods.SWP_NOOWNERZORDER;
                }
                Marshal.StructureToPtr(wp, m.LParam, false);
            }
            else if (m.Msg == NativeMethods.WM_DPICHANGED)
            {
                if (_isDragging)
                {
                    // Use one physical desktop grid for the whole gesture, including monitor crossings.
                    _dragDpiChanged = true;
                    m.Result = IntPtr.Zero;
                    return;
                }
                int newDpi = m.WParam.ToInt32() & 0xFFFF;
                base.WndProc(ref m);
                if (newDpi >= 96 && newDpi <= 480)
                {
                    DpiScale = newDpi / 96f;
                    RebuildFonts();
                    if (IsHandleCreated && !Disposing)
                        BeginInvoke((Action)SyncAfterDpiChange);
                }
                return;
            }
            base.WndProc(ref m);
        }

        private void SyncAfterDpiChange()
        {
            if (IsDisposed || !IsHandleCreated || !_manager.DesktopReady) return;
            if (_isDragging)
            {
                _dragDpiChanged = true;
                return;
            }
            if (_resizeTracks != null)
            {
                AnimateToBounds(ComputeGridBounds(_resizeMetrics));
                RefreshVisuals();
            }
            else SyncBoundsFromGrid(_manager.GetGridMetrics());
        }

        public static Rectangle ComputeGridBounds(
            int outerCol, int outerRow, int outerCols, int outerRows,
            DesktopGridMetrics m, float dpiScale, out int headerHeight)
        {
            return ComputeGridBounds(outerCol, outerRow, outerCols, outerRows, m, dpiScale, null, out headerHeight, false, false);
        }

        public static Rectangle ComputeGridBounds(
            int outerCol, int outerRow, int outerCols, int outerRows,
            DesktopGridMetrics m, float dpiScale, Rectangle? workAreaBounds, out int headerHeight,
            bool compactLeft = false, bool compactRight = false)
        {
            int innerLeft = m.OriginX + (outerCol + 1) * m.CellWidth;
            int innerTop = m.OriginY + (outerRow + 1) * m.CellHeight;
            int innerRight = m.OriginX + (outerCol + outerCols - 1) * m.CellWidth;
            int innerBottom = m.OriginY + (outerRow + outerRows - 1) * m.CellHeight;

            // Adaptive Apple Liquid Glass framing around InnerRect:
            // When the adjacent left/right column is empty -> spacious frosted margin (sidePad = 32% cellW);
            // when the adjacent column is occupied (flush neighbor fence, desktop icon, or monitor edge) ->
            // compact flush edge ([innerLeft, innerRight]) with zero overlap and crisp 2px rim separation!
            int sidePad = Math.Max(14, (int)Math.Round(m.CellWidth * 0.32));
            int bottomPad = Math.Max(10, (int)Math.Round(m.CellHeight * 0.16));
            headerHeight = Math.Min(Math.Max(34, m.CellHeight - 16), Math.Max(38, (int)Math.Round(42 * dpiScale)));
            int minInterZoneGap = Math.Max(12, (int)Math.Round(12 * dpiScale));
            int maxSafeTopGap = Math.Max(8, m.CellHeight - headerHeight - bottomPad - minInterZoneGap);
            int topInnerGap = Math.Max(8, Math.Min(maxSafeTopGap, (int)Math.Round(m.CellHeight * 0.18)));
            int titleBottomY = innerTop - topInnerGap;
            int titleTopY = titleBottomY - headerHeight;

            bool effCompactLeft = compactLeft;
            bool effCompactRight = compactRight;
            if (workAreaBounds.HasValue && workAreaBounds.Value.Width > 0 && workAreaBounds.Value.Height > 0)
            {
                Rectangle work = workAreaBounds.Value;
                if (!effCompactLeft && innerLeft >= work.Left - 4 && (innerLeft - sidePad) < work.Left + 2)
                    effCompactLeft = true;
                if (!effCompactRight && innerRight <= work.Right + 4 && (innerRight + sidePad) > work.Right - 2)
                    effCompactRight = true;
            }

            int unclampedLeft = effCompactLeft
                ? innerLeft
                : Math.Max(innerLeft - m.CellWidth, innerLeft - sidePad);
            int rawLeft = unclampedLeft;
            int rawTop = Math.Max(innerTop - m.CellHeight, titleTopY);
            int rawRight;
            if (effCompactRight)
            {
                rawRight = innerRight;
            }
            else
            {
                int defaultRight = innerRight + sidePad;
                int minReadabilityRight = effCompactLeft ? defaultRight : Math.Max(unclampedLeft + 140, defaultRight);
                rawRight = Math.Min(innerRight + m.CellWidth, minReadabilityRight);
            }
            int rawBottom = Math.Min(innerBottom + m.CellHeight, Math.Max(rawTop + headerHeight + 60, innerBottom + bottomPad));

            if (workAreaBounds.HasValue && workAreaBounds.Value.Width > 0 && workAreaBounds.Value.Height > 0)
            {
                Rectangle work = workAreaBounds.Value;
                const int edgeInset = 2;
                int maxBottom = work.Bottom - edgeInset;

                if (innerLeft >= work.Left - 4 && rawLeft < work.Left)
                    rawLeft = work.Left;
                if (innerTop >= work.Top - 4 && rawTop < work.Top)
                    rawTop = work.Top;
                if (innerRight <= work.Right + 4 && rawRight > work.Right)
                    rawRight = Math.Max(rawLeft + 4, work.Right);
                if (innerBottom <= work.Bottom + 4 && rawBottom > maxBottom)
                    rawBottom = Math.Max(rawTop + headerHeight + Math.Min(48, m.CellHeight), maxBottom);
            }

            int fw = Math.Max(4, rawRight - rawLeft);
            int fh = Math.Max(headerHeight + 4, rawBottom - rawTop);
            return new Rectangle(rawLeft, rawTop, fw, fh);
        }

        public Rectangle ComputeGridBounds(DesktopGridMetrics m)
        {
            Rectangle? workArea = null;
            if (_manager != null && _manager.IsOutOfProcessDesktopHost() && m.CellWidth > 0 && m.CellHeight > 0)
            {
                int innerCols = Math.Max(1, Config.OuterCols - 2);
                int innerRows = Math.Max(1, Config.OuterRows - 2);
                int cx = m.OriginX + (Config.OuterCol + 1) * m.CellWidth + (innerCols * m.CellWidth) / 2;
                int cy = m.OriginY + (Config.OuterRow + 1) * m.CellHeight + (innerRows * m.CellHeight) / 2;
                Rectangle work = Screen.FromPoint(new Point(cx, cy)).WorkingArea;
                if (work.Width > 0 && work.Height > 0)
                    workArea = work;
            }
            bool compactLeft = false, compactRight = false;
            if (_manager != null)
            {
                _manager.GetAdaptiveHorizontalCompact(
                    Config.Id, Config.OuterCol, Config.OuterRow, Config.OuterCols, Config.OuterRows,
                    m, out compactLeft, out compactRight);
            }
            int hh;
            Rectangle r = ComputeGridBounds(
                Config.OuterCol, Config.OuterRow, Config.OuterCols, Config.OuterRows,
                m, DpiScale, workArea, out hh, compactLeft, compactRight);
            _headerHeight = hh;
            return r;
        }

        private Rectangle ComputeBodyScreenRect(Rectangle cardBounds, out int bodyCr)
        {
            const int inset = 1;
            FenceTheme theme = FenceTheme.Resolve(Config);
            int shadowExtra = theme.StyleKind == CardStyleKind.NeoBrutalism ? Math.Max(3, (int)Math.Round(3 * DpiScale)) : 0;
            int hh = HeaderHeight;
            int cr = theme.GetCornerRadius(DpiScale);
            bodyCr = Math.Max(1, cr - inset);
            return new Rectangle(
                cardBounds.X + inset,
                cardBounds.Y + hh,
                Math.Max(4, cardBounds.Width - inset * 2 - shadowExtra),
                Math.Max(4, cardBounds.Height - hh - inset - shadowExtra));
        }

        internal void ExitBackdropWingModeAndSync()
        {
            if (_backdropCoreScreenRect.IsEmpty) return;
            if (IsAnimating) return;
            _backdropCoreScreenRect = Rectangle.Empty;
            if (_desktopVisible && !IsDisposed && IsHandleCreated && !_isDragSurfaceActive)
            {
                if (!_oldSlotMaskActive) SyncBackdrop(false);
                RedrawLayeredSurface(false);
            }
        }

        internal void SyncAdaptiveBoundsAnimated(DesktopGridMetrics m)
        {
            if (IsDisposed || !IsHandleCreated || IsInteracting || m.CellWidth <= 0 || m.CellHeight <= 0)
                return;
            Rectangle target = ComputeGridBounds(m);
            if (_animTimer.Enabled && _animTargetBounds == target)
            {
                PumpAnimationIfDue(false);
                return;
            }
            if (Bounds == target && !_animTimer.Enabled)
                return;
            ClearDragPreWarm();

            // Pure horizontal adaptive expand/squeeze on an icon fence ("Wing-on-Chrome"):
            // Keep FenceBackdropForm stationary over the unchanging inner core (ZERO SetWindowPos into
            // explorer.exe's Progman -> eliminates the ~31ms cross-process stall AND DWM header/body border
            // split!), while FenceChromeForm renders the full-height moving margin wing + header + border
            // atomically inside ONE UpdateLayeredWindow commit at 120+ FPS!
            FenceTheme theme = FenceTheme.Resolve(Config);
            bool canUseBackdropWing = !Config.IsWidgetCard && !_isDragSurfaceActive && _desktopVisible &&
                Config.EffectiveOpacityPercent > 0 && theme.StyleKind != CardStyleKind.Frameless &&
                Backdrop != null && !Backdrop.IsDisposed && Backdrop.HasVisibleScreenBodyRect &&
                target.Y == Bounds.Y && target.Height == Bounds.Height;
            if (canUseBackdropWing)
            {
                int bodyCr;
                Rectangle targetBody = ComputeBodyScreenRect(target, out bodyCr);
                Rectangle curBackdropVis = !_backdropCoreScreenRect.IsEmpty
                    ? _backdropCoreScreenRect
                    : Backdrop.VisibleScreenBodyRect;
                Rectangle desiredCore = Rectangle.Intersect(curBackdropVis, targetBody);
                if (desiredCore.Width >= 8 && desiredCore.Height >= 8 &&
                    desiredCore.Top == curBackdropVis.Top && desiredCore.Height == curBackdropVis.Height)
                {
                    if (desiredCore == curBackdropVis)
                    {
                        _backdropCoreScreenRect = desiredCore;
                        _backdropCoreCornerR = Backdrop.LastCornerRadius;
                        AnimateToBounds(target);
                        return;
                    }
                    else
                    {
                        _backdropCoreScreenRect = desiredCore;
                        _backdropCoreCornerR = bodyCr;
                        AnimateToBounds(target);
                        if (!_backdropCoreScreenRect.IsEmpty && !Backdrop.CropVisibleHorizontalBandInPlace(desiredCore, bodyCr))
                        {
                            _backdropCoreScreenRect = Rectangle.Empty;
                            SyncBackdrop(true);
                            RedrawLayeredSurface(true);
                        }
                        return;
                    }
                }
            }

            _backdropCoreScreenRect = Rectangle.Empty;
            AnimateToBounds(target);
        }

        internal void SyncAdaptiveBoundsImmediate(DesktopGridMetrics m)
        {
            if (IsDisposed || !IsHandleCreated || IsInteracting || m.CellWidth <= 0 || m.CellHeight <= 0)
                return;
            Rectangle target = ComputeGridBounds(m);
            if (_animTimer.Enabled) StopAnimTimer();
            _backdropCoreScreenRect = Rectangle.Empty;
            if (Bounds == target) return;
            ClearDragPreWarm();
            if (_desktopVisible)
            {
                RedrawLayeredSurfaceAt(target, false);
                SyncBackdrop();
            }
            else
            {
                Bounds = target;
            }
        }

        public void SyncBoundsFromGrid(DesktopGridMetrics m)
        {
            CloseRenamePopup();
            ClearDragPreWarm();
            SettleInteraction(_manager.CanCommitToCurrentDesktop(), false);
            StopAnimTimer();
            _backdropCoreScreenRect = Rectangle.Empty;
            Bounds = ComputeGridBounds(m);
            if (_desktopVisible)
            {
                RedrawLayeredSurface();
                SyncBackdrop();
            }
        }

        public void SetDesktopVisibility(bool visible)
        {
            if (_desktopVisible == visible) return;
            _desktopVisible = visible;
            if (!IsHandleCreated || IsDisposed) return;
            if (!visible)
            {
                CloseRenamePopup();
                ClearDragPreWarm();
                StopHoverFx(true);
                _backdropCoreScreenRect = Rectangle.Empty;
                _hidingIntentionally = true;
                try { Hide(); } finally { _hidingIntentionally = false; }
                if (Backdrop != null && !Backdrop.IsDisposed) Backdrop.HideBackdrop();
            }
            else
            {
                _backdropCoreScreenRect = Rectangle.Empty;
                Show();
                RedrawLayeredSurface();
                SyncBackdrop();
                SendToDesktopBottom();
            }
        }

        private void CloseRenamePopup()
        {
            bool wasHeaderRenaming = _isHeaderRenaming;
            _isHeaderRenaming = false;
            if (_renamePopup != null)
            {
                var p = _renamePopup;
                _renamePopup = null;
                try { p.Close(); p.Dispose(); } catch { }
            }
            if (wasHeaderRenaming && _desktopVisible && !IsDisposed && IsHandleCreated)
                RedrawLayeredSurface();
        }

        public void RefreshVisuals()
        {
            if (!_desktopVisible) return;
            _backdropCoreScreenRect = Rectangle.Empty;
            RedrawLayeredSurface();
            SyncBackdrop();
        }

        internal void SetInsertionIndicator(Rectangle localBarRect)
        {
            if (_insertionBarRect == localBarRect) return;
            _insertionBarRect = localBarRect;
            if (_desktopVisible && !IsDisposed && IsHandleCreated)
                RedrawLayeredSurface();
        }

        internal void ClearInsertionIndicator()
        {
            if (_insertionBarRect.IsEmpty) return;
            _insertionBarRect = Rectangle.Empty;
            if (_desktopVisible && !IsDisposed && IsHandleCreated)
                RedrawLayeredSurface();
        }

        private void OnAnimTimerTick(object sender, EventArgs e)
        {
            if (!_animTimer.Enabled) return;
            if (!_manager.DesktopReady)
            {
                SettleInteraction(false, false);
                return;
            }
            double nowMs = _animWatch.Elapsed.TotalMilliseconds;
            double dt = Math.Min(0.05, Math.Max(0.004, (nowMs - _animLastMs) / 1000.0));
            _animLastMs = nowMs;
            StepAnimation(dt);
        }

        /// <summary>
        /// Exact closed-form critically damped 2nd-order spring (zeta = 1.0, zero overshoot).
        /// Produces natural S-curve acceleration and cushioned deceleration while preserving
        /// continuous momentum across multi-cell drags at any frame rate.
        /// </summary>
        internal static void StepCriticallyDampedSpring(ref double cur, ref double vel, double target, double omega, double dt)
        {
            double d = cur - target;
            double e = Math.Exp(-omega * dt);
            double c2 = vel + omega * d;
            cur = target + (d + c2 * dt) * e;
            vel = (vel - c2 * omega * dt) * e;
        }

        private void StepAnimation(double dt)
        {
            // Natural Apple-style critically damped spring on independent edge coordinates (L, T, R, B)
            // so stationary opposite edges stay pixel-locked with mathematically zero ±1px rounding jitter!
            // omega=25.0 for crisp responsive neighbor adaptive glide, omega=22.0 for active resize, omega=20.0 for drag.
            double omega = _resizeEdge != ResizeEdge.None ? 22.0 : (_isDragging ? 20.0 : 25.0);
            StepCriticallyDampedSpring(ref _curL, ref _velL, _animTargetBounds.Left, omega, dt);
            StepCriticallyDampedSpring(ref _curT, ref _velT, _animTargetBounds.Top, omega, dt);
            StepCriticallyDampedSpring(ref _curR, ref _velR, _animTargetBounds.Right, omega, dt);
            StepCriticallyDampedSpring(ref _curB, ref _velB, _animTargetBounds.Bottom, omega, dt);
            int prevIconOffX = (int)Math.Round(_curDragIconOffsetX);
            StepCriticallyDampedSpring(ref _curDragIconOffsetX, ref _velDragIconOffsetX, _targetDragIconOffsetX, omega, dt);
            int nextIconOffX = (int)Math.Round(_curDragIconOffsetX);

            bool resizeIconsSettled = StepResizeIconSprings(dt);

            bool settled =
                Math.Abs(_animTargetBounds.Left - _curL) < 0.5 && Math.Abs(_velL) < 12.0 &&
                Math.Abs(_animTargetBounds.Top - _curT) < 0.5 && Math.Abs(_velT) < 12.0 &&
                Math.Abs(_animTargetBounds.Right - _curR) < 0.5 && Math.Abs(_velR) < 12.0 &&
                Math.Abs(_animTargetBounds.Bottom - _curB) < 0.5 && Math.Abs(_velB) < 12.0 &&
                Math.Abs(_targetDragIconOffsetX - _curDragIconOffsetX) < 0.5 && Math.Abs(_velDragIconOffsetX) < 12.0 &&
                resizeIconsSettled;

            int x = settled ? _animTargetBounds.Left : (int)Math.Round(_curL);
            int y = settled ? _animTargetBounds.Top : (int)Math.Round(_curT);
            int r = settled ? _animTargetBounds.Right : (int)Math.Round(_curR);
            int b = settled ? _animTargetBounds.Bottom : (int)Math.Round(_curB);
            int w = Math.Max(4, r - x);
            int h = Math.Max(4, b - y);
            if (settled) _curDragIconOffsetX = _targetDragIconOffsetX;

            bool sizeChanged = (Bounds.Width != w || Bounds.Height != h);
            bool posChanged = (Bounds.X != x || Bounds.Y != y);
            bool iconOffsetChanged = _isDragSurfaceActive && (nextIconOffX != prevIconOffX);

            if (posChanged || sizeChanged || iconOffsetChanged)
            {
                bool fastAnim = !settled;
                Rectangle nextBounds = new Rectangle(x, y, w, h);
                bool needsOpticalMoveRedraw = posChanged && (
                    Config.IsWidgetCard ||
                    !_isDragSurfaceActive ||
                    (Config.EffectiveOpacityPercent > 0 && GetOpticalSurface(nextBounds) != null));
                if (sizeChanged || iconOffsetChanged || needsOpticalMoveRedraw)
                {
                    // Atomic zero-copy UpdateLayeredWindow (move + resize + live optical refraction in ONE DWM transaction,
                    // BEFORE syncing WinForms Bounds -> eliminates double DWM sync, black edge flash, and drag color pop!)
                    RedrawLayeredSurfaceAt(nextBounds, fastAnim);
                }
                else
                {
                    Bounds = nextBounds;
                }

                // In Wing-on-Chrome mode, FenceBackdropForm stays untouched over the stationary core
                // (ZERO SetWindowPos into Progman!) while FenceChromeForm draws the moving margin wing!
                if (!_oldSlotMaskActive && _backdropCoreScreenRect.IsEmpty && Config.EffectiveOpacityPercent > 0)
                    SyncBackdrop(fastAnim);
            }

            if (settled) FinishAnimation();
        }

        /// <summary>
        /// Advances every displaced resize member along its own critically damped 2nd-order spring
        /// (omega=30.0 > resize frame omega=22.0) so squeezed icons immediately glide smoothly ahead of the
        /// shrinking border via ultra-fast direct LVM_SETITEMPOSITION32 (~0.15ms per icon).
        /// </summary>
        private bool StepResizeIconSprings(double dt)
        {
            if (_resizeTracks == null || _resizeTracks.Count == 0) return true;
            const double omegaIcon = 30.0;
            bool allSettled = true;
            List<KeyValuePair<int, Point>> directMoves = null;
            List<KeyValuePair<string, Point>> pidlMoves = null;

            foreach (var tr in _resizeTracks)
            {
                bool trackDone =
                    Math.Abs(tr.AnimTargetClientPos.X - tr.CurX) < 0.5 && Math.Abs(tr.VelX) < 10.0 &&
                    Math.Abs(tr.AnimTargetClientPos.Y - tr.CurY) < 0.5 && Math.Abs(tr.VelY) < 10.0;
                if (trackDone)
                {
                    tr.CurX = tr.AnimTargetClientPos.X;
                    tr.CurY = tr.AnimTargetClientPos.Y;
                    tr.VelX = 0;
                    tr.VelY = 0;
                    if (tr.CurrentClientPos != tr.AnimTargetClientPos)
                    {
                        tr.CurrentClientPos = tr.AnimTargetClientPos;
                        tr.EverMoved = true;
                        if (directMoves == null)
                        {
                            directMoves = new List<KeyValuePair<int, Point>>();
                            pidlMoves = new List<KeyValuePair<string, Point>>();
                        }
                        directMoves.Add(new KeyValuePair<int, Point>(tr.Index, tr.AnimTargetClientPos));
                        pidlMoves.Add(new KeyValuePair<string, Point>(tr.Identity, tr.AnimTargetClientPos));
                    }
                    continue;
                }

                StepCriticallyDampedSpring(ref tr.CurX, ref tr.VelX, tr.AnimTargetClientPos.X, omegaIcon, dt);
                StepCriticallyDampedSpring(ref tr.CurY, ref tr.VelY, tr.AnimTargetClientPos.Y, omegaIcon, dt);

                bool nowDone =
                    Math.Abs(tr.AnimTargetClientPos.X - tr.CurX) < 0.5 && Math.Abs(tr.VelX) < 10.0 &&
                    Math.Abs(tr.AnimTargetClientPos.Y - tr.CurY) < 0.5 && Math.Abs(tr.VelY) < 10.0;
                if (!nowDone) allSettled = false;

                int nx = nowDone ? tr.AnimTargetClientPos.X : (int)Math.Round(tr.CurX);
                int ny = nowDone ? tr.AnimTargetClientPos.Y : (int)Math.Round(tr.CurY);
                if (nowDone)
                {
                    tr.CurX = tr.AnimTargetClientPos.X;
                    tr.CurY = tr.AnimTargetClientPos.Y;
                    tr.VelX = 0;
                    tr.VelY = 0;
                }
                Point next = new Point(nx, ny);
                if (next != tr.CurrentClientPos)
                {
                    tr.CurrentClientPos = next;
                    tr.EverMoved = true;
                    if (directMoves == null)
                    {
                        directMoves = new List<KeyValuePair<int, Point>>();
                        pidlMoves = new List<KeyValuePair<string, Point>>();
                    }
                    directMoves.Add(new KeyValuePair<int, Point>(tr.Index, next));
                    pidlMoves.Add(new KeyValuePair<string, Point>(tr.Identity, next));
                }
            }

            if (directMoves != null && directMoves.Count > 0)
                _manager.MoveResizeIconsLiveFrame(directMoves, pidlMoves);
            return allSettled;
        }

        private void CommitResizeTracksFinal(bool applyIconPositions)
        {
            if (_resizeTracks == null || _resizeTracks.Count == 0) return;
            var directMoves = new List<KeyValuePair<int, Point>>();
            var pidlMoves = new List<KeyValuePair<string, Point>>();
            var finalCells = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);

            foreach (var tr in _resizeTracks)
            {
                Point target = applyIconPositions ? tr.AnimTargetClientPos : tr.StartClientPos;
                tr.CurX = target.X;
                tr.CurY = target.Y;
                tr.VelX = 0;
                tr.VelY = 0;
                if (tr.EverMoved || tr.CurrentClientPos != target)
                {
                    tr.CurrentClientPos = target;
                    directMoves.Add(new KeyValuePair<int, Point>(tr.Index, target));
                    pidlMoves.Add(new KeyValuePair<string, Point>(tr.Identity, target));
                }
                if (applyIconPositions)
                    finalCells[tr.Identity] = new Point(tr.Col, tr.Row);
            }

            if (pidlMoves.Count > 0)
                _manager.CommitResizeIconsFinal(directMoves, pidlMoves, applyIconPositions ? finalCells : null);
        }

        private bool HasUnsettledResizeTracks()
        {
            if (_resizeTracks == null || _resizeTracks.Count == 0) return false;
            foreach (var tr in _resizeTracks)
            {
                if (tr.CurrentClientPos != tr.AnimTargetClientPos ||
                    Math.Abs(tr.AnimTargetClientPos.X - tr.CurX) >= 0.5 ||
                    Math.Abs(tr.AnimTargetClientPos.Y - tr.CurY) >= 0.5)
                    return true;
            }
            return false;
        }

        private void FinishAnimation()
        {
            _velL = _velT = _velR = _velB = 0;
            _velDragIconOffsetX = 0;
            StopAnimTimer();
            if (_dragReleasePending)
                CompleteRigidDrag(true, true, true);
            else if (_releasePending)
                CompleteResize(true, true, true);
            else
            {
                StepResizeIconSprings(1.0);
                // If a dragged neighbor's OldSlotMaskForm still overlaps our expanded margin,
                // keep Wing-on-Chrome active (ZERO SetWindowPos mid-drag!) and do a crisp 1:1 redraw;
                // otherwise hand off cleanly back to FenceBackdropForm at rest (SyncBackdrop FIRST, then clear wing!).
                bool keepWingForMask = !_backdropCoreScreenRect.IsEmpty &&
                    _manager != null &&
                    (_manager.HasAnyOldSlotMaskOverlapping(Config.Id, Bounds) ||
                     _manager.HasAnyActivelyDraggingOrResizingSibling(Config.Id));
                if (keepWingForMask)
                {
                    if (_desktopVisible && !IsDisposed && IsHandleCreated && !_isDragSurfaceActive)
                        RedrawLayeredSurface(false);
                }
                else
                {
                    _backdropCoreScreenRect = Rectangle.Empty;
                    if (_desktopVisible && !IsDisposed && IsHandleCreated)
                    {
                        if (!_isDragSurfaceActive)
                        {
                            if (!_oldSlotMaskActive) SyncBackdrop(false);
                            RedrawLayeredSurface(false);
                        }
                        else if (_lastLayeredWasFastAnim && GetOpticalSurface(Bounds) != null)
                        {
                            // Held dragged card just paused on a cell: sharpen 4x fastAnim drag refraction to 1:1 native crystal!
                            RedrawLayeredSurface(false);
                        }
                    }
                }
            }
        }

        internal void PumpAnimationIfDueFromPeer()
        {
            if (IsDisposed || !IsHandleCreated || IsInteracting || !_animTimer.Enabled) return;
            PumpAnimationIfDue(false);
        }

        private void PumpAnimationIfDue(bool forceResizeLaunch = false)
        {
            if (!_animTimer.Enabled) return;
            double nowMs = _animWatch.Elapsed.TotalMilliseconds;
            double elapsedMs = nowMs - _animLastMs;
            if (!forceResizeLaunch && elapsedMs < 6.0) return;
            _animLastMs = nowMs;
            double dt = forceResizeLaunch
                ? Math.Min(0.04, Math.Max(0.014, elapsedMs / 1000.0))
                : Math.Min(0.04, elapsedMs / 1000.0);
            StepAnimation(dt);
        }

        private void AnimateToBounds(Rectangle target, bool forceResizeLaunch = false)
        {
            _animTargetBounds = target;

            if (Bounds == target &&
                (!_isDragSurfaceActive || Math.Abs(_targetDragIconOffsetX - _curDragIconOffsetX) < 0.5) &&
                !HasUnsettledResizeTracks())
            {
                FinishAnimation();
                return;
            }

            if (!_animTimer.Enabled)
            {
                _curL = Bounds.Left;
                _curT = Bounds.Top;
                _curR = Bounds.Right;
                _curB = Bounds.Bottom;
                _velL = _velT = _velR = _velB = 0;
                _velDragIconOffsetX = 0;
                _animWatch.Restart();
                _animLastMs = 0;
                StartAnimTimer();
                // Gentle immediate frame-0 spring launch so both fence and squeezed icons visibly start
                // gliding on the exact mouse-move event with zero frame delay!
                StepAnimation(0.016);
            }
            else
            {
                // Advance smoothly on real elapsed time; when a resize step just displaced icons,
                // launch them on frame 0 immediately without waiting for the next timer tick!
                PumpAnimationIfDue(forceResizeLaunch);
            }
        }

        private LiquidGlassOpticalEngine.OpticalSurface GetOpticalSurface()
        {
            return GetOpticalSurface(Bounds);
        }

        private LiquidGlassOpticalEngine.OpticalSurface GetOpticalSurface(Rectangle cardBounds)
        {
            if (TestOpticalSurfaceOverride != null) return TestOpticalSurfaceOverride;
            if (_manager == null || !_manager.IsOutOfProcessDesktopHost()) return null;
            return _manager.GetOpticalWallpaperSurface(cardBounds);
        }

        public void SyncBackdrop(bool isAnimating = false)
        {
            if (Backdrop == null || Backdrop.IsDisposed) return;
            int opacityPct = Config.EffectiveOpacityPercent;
            FenceTheme theme = FenceTheme.Resolve(Config);
            if (!_desktopVisible || Config.IsWidgetCard || opacityPct <= 0 || theme.StyleKind == CardStyleKind.Frameless)
            {
                Backdrop.HideBackdrop();
                return;
            }
            int inset = 1;
            int shadowExtra = theme.StyleKind == CardStyleKind.NeoBrutalism ? Math.Max(3, (int)Math.Round(3 * DpiScale)) : 0;
            int hh = HeaderHeight;
            int cr = theme.GetCornerRadius(DpiScale);
            Rectangle bodyRect = new Rectangle(
                Location.X + inset,
                Location.Y + hh,
                Math.Max(4, Width - inset * 2 - shadowExtra),
                Math.Max(4, Height - hh - inset - shadowExtra));
            Backdrop.SyncVisuals(
                Bounds,
                bodyRect,
                theme,
                opacityPct,
                Math.Max(1, cr - inset),
                DpiScale,
                isAnimating,
                GetOpticalSurface());
        }

        internal void ClearDragPreWarm()
        {
            if (_hoverWarmTimer != null && _hoverWarmTimer.Enabled)
                _hoverWarmTimer.Stop();
            if (_dragPreWarm != null)
            {
                _dragPreWarm.Dispose();
                _dragPreWarm = null;
            }
        }

        private bool HasFreshPreWarmForCurrentBounds()
        {
            return _dragPreWarm != null &&
                   _dragPreWarm.Layer != null &&
                   _dragPreWarm.FenceBounds == Bounds &&
                   _dragPreWarm.HeaderHeight == HeaderHeight &&
                   _dragPreWarm.HostGeneration == _manager.CurrentHostGeneration &&
                   (_manager.SessionElapsedMs - _dragPreWarm.CapturedAtMs) <= 10000;
        }

        private void ScheduleHoverPreWarm(int delayMs = 50)
        {
            if (IsDisposed || !IsHandleCreated || !Visible || _manager.Config.Locked ||
                Config.MemberIconIds.Count == 0 || _manager.IsBusy || IsInteracting)
                return;
            if (_manager.SessionElapsedMs < _hoverWarmCooldownUntilMs) return;
            if (HasFreshPreWarmForCurrentBounds()) return;
            if (!_hoverWarmTimer.Enabled)
            {
                _hoverWarmTimer.Interval = delayMs;
                _hoverWarmTimer.Start();
            }
        }

        private void SchedulePostDropPreWarm()
        {
            if (IsDisposed || !IsHandleCreated || !Visible || _manager.Config.Locked ||
                Config.MemberIconIds.Count == 0)
                return;
            if (_manager.SessionElapsedMs < _hoverWarmCooldownUntilMs) return;
            Point local = PointToClient(Cursor.Position);
            if (local.X < 0 || local.X >= Width || local.Y < 0 || local.Y > HeaderHeight ||
                GetMenuButtonRect().Contains(local) || HitTestResizeEdge(local) != ResizeEdge.None)
                return;
            if (_hoverWarmTimer.Enabled) _hoverWarmTimer.Stop();
            _hoverWarmTimer.Interval = 380;
            _hoverWarmTimer.Start();
        }

        private void OnHoverWarmTimerTick(object sender, EventArgs e)
        {
            _hoverWarmTimer.Stop();
            if (IsDisposed || !IsHandleCreated || !Visible || _manager.Config.Locked ||
                _isDragging || _dragPending || _resizeEdge != ResizeEdge.None || _pendingResizeEdge != ResizeEdge.None)
                return;
            Point local = PointToClient(Cursor.Position);
            if (local.X < 0 || local.X >= Width || local.Y < 0 || local.Y > HeaderHeight ||
                GetMenuButtonRect().Contains(local) || HitTestResizeEdge(local) != ResizeEdge.None)
                return;
            if (_manager.IsBusy)
            {
                // Post-drop outsider slide animation is still finishing; retry cleanly once settled
                _hoverWarmTimer.Interval = 220;
                _hoverWarmTimer.Start();
                return;
            }
            TryPreWarmDragCapture();
        }

        internal bool TryPreWarmDragCapture()
        {
            return StartPreWarmCapture(false, null, Rectangle.Empty, 0);
        }

        private bool StartPreWarmCapture(bool forActiveDrag, List<DesktopIconInfo> explicitMembers, Rectangle explicitFenceBounds, int explicitDragSeq)
        {
            if (IsDisposed || !IsHandleCreated || !Visible || _manager.Config.Locked ||
                !_manager.DesktopReady || Config.MemberIconIds.Count == 0)
                return false;
            if (!forActiveDrag && _manager.IsBusy) return false;
            if (_asyncCaptureInFlight) return false;

            var sw = Stopwatch.StartNew();
            List<DesktopIconInfo> members;
            int hostGen, itemCount;
            bool usedFastPath;
            if (forActiveDrag && explicitMembers != null && explicitMembers.Count > 0)
            {
                members = new List<DesktopIconInfo>(explicitMembers);
                hostGen = _manager.CurrentHostGeneration;
                itemCount = _manager.GetDesktopItemCount();
                usedFastPath = true;
            }
            else
            {
                if (!_manager.TryGetLiveMembersForPreWarm(this, out members, out hostGen, out itemCount, out usedFastPath) ||
                    members == null || members.Count == 0)
                {
                    ClearDragPreWarm();
                    _hoverWarmCooldownUntilMs = _manager.SessionElapsedMs + 800;
                    _lastPreWarmInfo = string.Format("skipFast({0:F1}ms)", sw.Elapsed.TotalMilliseconds);
                    return false;
                }
            }

            double getMs = sw.Elapsed.TotalMilliseconds;
            Rectangle reqFenceBounds = (forActiveDrag && !explicitFenceBounds.IsEmpty) ? explicitFenceBounds : Bounds;
            int hh = HeaderHeight;
            Rectangle bodyScreenRect = new Rectangle(reqFenceBounds.X, reqFenceBounds.Y + hh, reqFenceBounds.Width, Math.Max(2, reqFenceBounds.Height - hh));
            IntPtr lv = _manager.GetDesktopListViewHandle();
            if (lv == IntPtr.Zero) return false;
            IntPtr wallpaperWorker = _manager.GetWallpaperWorkerHandle();
            Color? inProcBackColor = _manager.GetInProcessDesktopBackColor();
            WallpaperCalibrationContext wpCal = _manager.CaptureWallpaperCalibrationContext(reqFenceBounds);

            bool anySelected = false;
            for (int i = 0; i < members.Count; i++)
            {
                if (members[i].Selected) { anySelected = true; break; }
            }
            bool desktopWasFg = _manager.IsDesktopListViewForeground();

            // For out-of-process real Explorer: run PrintWindow(0) AND wallpaper mask generation on a
            // background ThreadPool thread so DeskFences' UI thread NEVER stalls during hover, click, or drag start!
            // For in-process PrivateDesktopView unit tests: run inline synchronously (~5ms) to avoid same-thread SendMessage deadlock.
            if (_manager.IsOutOfProcessDesktopHost())
            {
                _asyncCaptureInFlight = true;
                int capturedDragSeq = forActiveDrag ? explicitDragSeq : _dragSessionSeq;
                var membersCopy = new List<DesktopIconInfo>(members);
                System.Threading.ThreadPool.QueueUserWorkItem(delegate
                {
                    var capSw = Stopwatch.StartNew();
                    NativeMethods.CaptureDiag diag;
                    WallpaperCaptureDiag wpDiag = new WallpaperCaptureDiag { Source = "none" };
                    Bitmap bmp = null;
                    Bitmap maskBmp = null;
                    try
                    {
                        bmp = NativeMethods.CaptureNativeListViewIconsTransparent(lv, bodyScreenRect, membersCopy, out diag);
                        if (bmp != null && !diag.UsedFallbackFullContent)
                            maskBmp = DesktopWallpaperCache.BuildMemberWallpaperMask(reqFenceBounds, membersCopy, wallpaperWorker, null, wpCal, out wpDiag);
                    }
                    catch
                    {
                        diag = new NativeMethods.CaptureDiag();
                        if (bmp != null) { bmp.Dispose(); bmp = null; }
                        if (maskBmp != null) { maskBmp.Dispose(); maskBmp = null; }
                    }
                    double capMs = capSw.Elapsed.TotalMilliseconds;
                    try
                    {
                        if (!IsDisposed && IsHandleCreated)
                        {
                            BeginInvoke((Action)(() => CompleteAsyncPreWarmCapture(
                                bmp, maskBmp, diag, wpDiag, reqFenceBounds, hh, hostGen, itemCount, anySelected, desktopWasFg,
                                membersCopy, usedFastPath, getMs, capMs, forActiveDrag, capturedDragSeq)));
                        }
                        else
                        {
                            if (bmp != null) bmp.Dispose();
                            if (maskBmp != null) maskBmp.Dispose();
                        }
                    }
                    catch
                    {
                        _asyncCaptureInFlight = false;
                        if (bmp != null) bmp.Dispose();
                        if (maskBmp != null) maskBmp.Dispose();
                    }
                });
                return true;
            }

            // In-process synchronous path (PrivateDesktopView regression tests)
            NativeMethods.CaptureDiag syncDiag;
            WallpaperCaptureDiag syncWpDiag = new WallpaperCaptureDiag { Source = "none" };
            Bitmap syncBmp = NativeMethods.CaptureNativeListViewIconsTransparent(lv, bodyScreenRect, members, out syncDiag);
            Bitmap syncMask = (syncBmp != null && !syncDiag.UsedFallbackFullContent)
                ? DesktopWallpaperCache.BuildMemberWallpaperMask(reqFenceBounds, members, IntPtr.Zero, inProcBackColor, null, out syncWpDiag)
                : null;
            double syncCapMs = sw.Elapsed.TotalMilliseconds - getMs;
            return StoreOrApplyCapturedBitmap(syncBmp, syncMask, syncDiag, syncWpDiag, reqFenceBounds, hh, hostGen, itemCount,
                anySelected, desktopWasFg, members, usedFastPath, getMs, syncCapMs, forActiveDrag, explicitDragSeq);
        }

        private void CompleteAsyncPreWarmCapture(
            Bitmap bmp, Bitmap maskBmp, NativeMethods.CaptureDiag diag, WallpaperCaptureDiag wpDiag, Rectangle reqFenceBounds, int hh,
            int hostGen, int itemCount, bool anySelected, bool desktopWasFg,
            List<DesktopIconInfo> members, bool usedFastPath, double getMs, double capMs,
            bool forActiveDrag, int reqDragSeq)
        {
            _asyncCaptureInFlight = false;
            StoreOrApplyCapturedBitmap(bmp, maskBmp, diag, wpDiag, reqFenceBounds, hh, hostGen, itemCount,
                anySelected, desktopWasFg, members, usedFastPath, getMs, capMs, forActiveDrag, reqDragSeq);
        }

        private bool StoreOrApplyCapturedBitmap(
            Bitmap bmp, Bitmap maskBmp, NativeMethods.CaptureDiag diag, WallpaperCaptureDiag wpDiag, Rectangle reqFenceBounds, int hh,
            int hostGen, int itemCount, bool anySelected, bool desktopWasFg,
            List<DesktopIconInfo> members, bool usedFastPath, double getMs, double capMs,
            bool forActiveDrag, int reqDragSeq)
        {
            if (IsDisposed || !IsHandleCreated)
            {
                if (bmp != null) bmp.Dispose();
                if (maskBmp != null) maskBmp.Dispose();
                return false;
            }
            bool matchesInFlightHoverForActiveDrag = !forActiveDrag && _isDragging && _dragNativeIconsLayer == null &&
                _dragSessionSeq == reqDragSeq + 1 && _capturedMembers != null && _capturedMembers.Count > 0;
            if (bmp == null)
            {
                if (maskBmp != null) maskBmp.Dispose();
                if (!forActiveDrag) _hoverWarmCooldownUntilMs = _manager.SessionElapsedMs + 650;
                _lastPreWarmInfo = string.Format("nullBmp(get={0:F1},cap={1:F1})", getMs, capMs);
                if (matchesInFlightHoverForActiveDrag)
                    StartPreWarmCapture(true, _capturedMembers, _dragStartBounds, _dragSessionSeq);
                return false;
            }
            if (diag.UsedFallbackFullContent)
            {
                bmp.Dispose();
                if (maskBmp != null) maskBmp.Dispose();
                if (!forActiveDrag) _hoverWarmCooldownUntilMs = _manager.SessionElapsedMs + 650;
                _lastPreWarmInfo = string.Format("fallbackSkip(get={0:F1},cap={1:F1})", getMs, capMs);
                if (matchesInFlightHoverForActiveDrag)
                    StartPreWarmCapture(true, _capturedMembers, _dragStartBounds, _dragSessionSeq);
                return false;
            }

            _lastPreWarmInfo = string.Format("ok(fast={0},get={1:F1},cap={2:F1},iA={3},lA={4},mask={5},wp={6}:{7},{8}/{9:F1}ms)",
                usedFastPath ? 1 : 0, getMs, capMs, diag.UsedTrueIconAlpha ? 1 : 0, diag.UsedTrueLabelAlpha ? 1 : 0, maskBmp != null ? 1 : 0,
                wpDiag.Source ?? "?", wpDiag.CalibrationShift.X, wpDiag.CalibrationShift.Y, wpDiag.ElapsedMs);

            // If the user ALREADY started dragging this fence while background PrintWindow was running,
            // seamlessly attach the freshly captured 32-bit ARGB icons + old-slot wallpaper mask mid-drag!
            bool matchesActiveDragSeq = forActiveDrag ? (_dragSessionSeq == reqDragSeq) : (_dragSessionSeq == reqDragSeq + 1);
            if (_isDragging && _dragNativeIconsLayer == null &&
                matchesActiveDragSeq &&
                _dragStartBounds == reqFenceBounds && HeaderHeight == hh &&
                _manager.CurrentHostGeneration == hostGen &&
                _capturedMembers != null && _capturedMembers.Count == members.Count)
            {
                _dragNativeIconsLayer = bmp;
                _dragOldSlotMaskLayer = maskBmp;
                _perfUsedAsyncMidDragCap = true;
                _perfCaptureMs = capMs;
                _perfCapDiag = diag;
                _perfWpDiag = wpDiag;
                ActivateCapturedDragVisuals();
                return true;
            }

            if (_isDragging || _dragReleasePending || _completingInteraction ||
                Bounds != reqFenceBounds || HeaderHeight != hh ||
                _manager.CurrentHostGeneration != hostGen ||
                _manager.GetDesktopItemCount() != itemCount)
            {
                bmp.Dispose();
                if (maskBmp != null) maskBmp.Dispose();
                return false;
            }

            ClearDragPreWarm();
            _dragPreWarm = new DragPreWarm
            {
                Layer = bmp,
                OldSlotMask = maskBmp,
                WpDiag = wpDiag,
                FenceBounds = reqFenceBounds,
                HeaderHeight = hh,
                HostGeneration = hostGen,
                DesktopItemCount = itemCount,
                AnySelected = anySelected,
                DesktopWasForeground = desktopWasFg,
                CapturedAtMs = _manager.SessionElapsedMs,
                Members = members
            };
            // Pre-create hidden mask HWND at rest so first-drag ShowMask never pays cold WinForms handle creation (~40ms)
            if (maskBmp != null)
            {
                if (_oldSlotMask == null || _oldSlotMask.IsDisposed)
                    _oldSlotMask = new OldSlotMaskForm();
                _oldSlotMask.EnsurePrepared();
            }
            return true;
        }

        private bool TryAdoptPreWarm(DragPreWarm pre, Rectangle bodyScreenRect, out Bitmap layer, out Bitmap oldSlotMask)
        {
            layer = null;
            oldSlotMask = null;
            _lastPreWarmRejectReason = "none";
            if (pre == null || pre.Layer == null || _capturedMembers == null) { _lastPreWarmRejectReason = "null"; return false; }
            if (pre.FenceBounds != Bounds || pre.HeaderHeight != HeaderHeight) { _lastPreWarmRejectReason = "bounds"; return false; }
            if (pre.Layer.Width != bodyScreenRect.Width || pre.Layer.Height != bodyScreenRect.Height) { _lastPreWarmRejectReason = "size"; return false; }
            if (pre.HostGeneration != _manager.CurrentHostGeneration) { _lastPreWarmRejectReason = "gen"; return false; }
            if (pre.DesktopItemCount != _manager.GetDesktopItemCount()) { _lastPreWarmRejectReason = "count"; return false; }
            if ((_manager.SessionElapsedMs - pre.CapturedAtMs) > 10000) { _lastPreWarmRejectReason = "age"; return false; }
            if (pre.Members == null || pre.Members.Count != _capturedMembers.Count) { _lastPreWarmRejectReason = "memCount"; return false; }
            if (pre.AnySelected && pre.DesktopWasForeground != _manager.IsDesktopListViewForeground()) { _lastPreWarmRejectReason = "fg"; return false; }

            for (int i = 0; i < _capturedMembers.Count; i++)
            {
                var a = pre.Members[i];
                var b = _capturedMembers[i];
                if (a.Index != b.Index ||
                    !StringComparer.OrdinalIgnoreCase.Equals(a.Identity, b.Identity) ||
                    a.ClientPosition != b.ClientPosition ||
                    a.ScreenBounds != b.ScreenBounds ||
                    a.IconBounds != b.IconBounds ||
                    a.LabelBounds != b.LabelBounds ||
                    a.Selected != b.Selected)
                {
                    _lastPreWarmRejectReason = "memberDiff";
                    return false;
                }
            }

            layer = pre.Layer;
            pre.Layer = null;
            oldSlotMask = pre.OldSlotMask;
            pre.OldSlotMask = null;
            return true;
        }

        private void ActivateCapturedDragVisuals()
        {
            var sw = Stopwatch.StartNew();
            bool hasMask = _dragOldSlotMaskLayer != null && !_dragStartBounds.IsEmpty;
            _isDragSurfaceActive = true;
            _oldSlotMaskActive = hasMask;
            IntPtr maskInsertAfter = Handle;

            if (hasMask && IsHandleCreated)
            {
                // Atomically anchor dragged fence on top, all sibling FenceChromeForms directly beneath it,
                // and OldSlotMaskForm strictly beneath ALL FenceChromeForms (and above SysListView32):
                // Normal Apps > Dragging.Chrome > Sibling.Chromes > OldSlotMaskForm > SysListView32 > Wallpaper.
                if (_manager != null)
                {
                    _manager.AnchorDragChromeAndSiblingsAboveMask(this, out maskInsertAfter);
                }
                else
                {
                    _applyingZOrderAnchor = true;
                    try
                    {
                        NativeMethods.SetWindowPos(
                            Handle, NativeMethods.HWND_BOTTOM, 0, 0, 0, 0,
                            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
                    }
                    finally
                    {
                        _applyingZOrderAnchor = false;
                    }
                }
            }

            double tRedraw = sw.Elapsed.TotalMilliseconds;
            RedrawLayeredSurface();
            _perfRedrawMs = sw.Elapsed.TotalMilliseconds - tRedraw;

            if (hasMask)
            {
                double tMask = sw.Elapsed.TotalMilliseconds;
                if (_oldSlotMask == null || _oldSlotMask.IsDisposed)
                    _oldSlotMask = new OldSlotMaskForm();
                Rectangle[] maskedRects = DesktopWallpaperCache.ComputeMemberMaskScreenRects(_dragStartBounds, _capturedMembers);
                _oldSlotMask.ShowMask(_dragStartBounds, _dragOldSlotMaskLayer, maskedRects, _manager.GetDesktopOwner(), maskInsertAfter);
                if (_manager != null)
                {
                    _manager.EnsureSiblingChromesAboveDesktop(Handle);
                    _manager.RefreshSiblingsOverlappingMask(Config.Id, _dragStartBounds);
                }
                _perfOldSlotMaskShown = _oldSlotMask.IsMaskVisible;
                if (Backdrop != null && !Backdrop.IsDisposed)
                    Backdrop.HideBackdrop();
                _perfMaskTotalMs = sw.Elapsed.TotalMilliseconds - tMask;
            }
        }

        private void EnterRigidDragSurface()
        {
            DisposeDragVisuals();
            _oldSlotMaskActive = false;
            _perfCaptureMs = 0;
            _perfAdoptedPreWarm = false;
            _perfUsedAsyncMidDragCap = false;
            _perfCapDiag = new NativeMethods.CaptureDiag();
            _perfWpDiag = new WallpaperCaptureDiag { Source = "none" };
            _perfRedrawMs = 0;
            _perfMaskTotalMs = 0;
            _perfOldSlotMaskShown = false;
            var pre = _dragPreWarm;
            _dragPreWarm = null;
            if (_hoverWarmTimer != null && _hoverWarmTimer.Enabled)
                _hoverWarmTimer.Stop();

            bool hasMembers = _capturedMembers != null && _capturedMembers.Count > 0;
            if (!hasMembers)
            {
                if (pre != null) pre.Dispose();
                _isDragSurfaceActive = false;
                return;
            }

            var sw = Stopwatch.StartNew();
            int hh = HeaderHeight;
            Rectangle bodyScreenRect = new Rectangle(_dragStartBounds.X, _dragStartBounds.Y + hh, _dragStartBounds.Width, Math.Max(2, _dragStartBounds.Height - hh));
            Bitmap adopted;
            Bitmap adoptedMask;
            WallpaperCaptureDiag preWpDiag = pre != null ? pre.WpDiag : new WallpaperCaptureDiag { Source = "none" };
            if (TryAdoptPreWarm(pre, bodyScreenRect, out adopted, out adoptedMask))
            {
                _dragNativeIconsLayer = adopted;
                _dragOldSlotMaskLayer = adoptedMask;
                _perfWpDiag = preWpDiag;
                _perfAdoptedPreWarm = true;
            }
            else
            {
                if (pre != null) pre.Dispose();
                if (!_manager.IsOutOfProcessDesktopHost())
                {
                    // In-process PrivateDesktopView tests: capture inline synchronously (~5ms)
                    IntPtr lv = _manager.GetDesktopListViewHandle();
                    if (lv != IntPtr.Zero)
                    {
                        _dragNativeIconsLayer = NativeMethods.CaptureNativeListViewIconsTransparent(lv, bodyScreenRect, _capturedMembers, out _perfCapDiag);
                        if (_dragNativeIconsLayer != null && !_perfCapDiag.UsedFallbackFullContent)
                            _dragOldSlotMaskLayer = DesktopWallpaperCache.BuildMemberWallpaperMask(_dragStartBounds, _capturedMembers, IntPtr.Zero, _manager.GetInProcessDesktopBackColor(), null, out _perfWpDiag);
                    }
                }
                else if (!_asyncCaptureInFlight)
                {
                    // Real Explorer cold click (or after a transient hover skip): NEVER block an active drag
                    // with a hover cooldown and NEVER block UI thread for 200ms! Launch background capture immediately
                    // so 32-bit ARGB icons attach seamlessly mid-drag!
                    StartPreWarmCapture(true, _capturedMembers, _dragStartBounds, _dragSessionSeq);
                }
            }
            _perfCaptureMs = sw.Elapsed.TotalMilliseconds;

            if (_dragNativeIconsLayer != null)
            {
                if (_dragOldSlotMaskLayer == null && !_dragStartBounds.IsEmpty)
                {
                    _dragOldSlotMaskLayer = DesktopWallpaperCache.BuildMemberWallpaperMask(
                        _dragStartBounds, _capturedMembers, _manager.GetWallpaperWorkerHandle(),
                        _manager.GetInProcessDesktopBackColor(), _manager.CaptureWallpaperCalibrationContext(_dragStartBounds), out _perfWpDiag);
                }
                ActivateCapturedDragVisuals();
            }
            else
            {
                _isDragSurfaceActive = _asyncCaptureInFlight;
            }
        }

        private void WriteDragPerfLog(int memberCount, bool moved)
        {
            if (!_manager.IsOutOfProcessDesktopHost()) return;
            try
            {
                string logPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "DeskFences_drag_perf.log");
                if (System.IO.File.Exists(logPath) && new System.IO.FileInfo(logPath).Length > 65536)
                    System.IO.File.Delete(logPath);
                string line = string.Format(
                    "[{0:HH:mm:ss.fff}] title={1} mem={2} cell={3}x{4} moved={5} | hover={6} | down={7:F1}ms(hadW={8},didW={9}) | down->start={10:F1}ms | begin={11:F1}ms({12}) | cap={13:F1}ms(adopt={14},asyncMid={15},rej={16},iA={17},lA={18},fb={19}) | redraw={20:F1}ms | mask={21:F1}ms(shown={22},wp={23},cal={24},{25},p={26},{27:F1}ms) | step1={28}(down->{29:F1}ms,startEnd->{30:F1}ms,d={31}x{32},anim={33:F1}ms){34}",
                    DateTime.Now,
                    Config.Title,
                    memberCount,
                    _dragMetrics.CellWidth,
                    _dragMetrics.CellHeight,
                    moved ? 1 : 0,
                    _lastPreWarmInfo,
                    _perfDownMs,
                    _perfHadPreWarmAtDown ? 1 : 0,
                    _perfDidDownPreWarm ? 1 : 0,
                    _perfSinceDownToStartMs,
                    _perfBeginDragMs,
                    _manager.LastBeginDragNote ?? "?",
                    _perfCaptureMs,
                    _perfAdoptedPreWarm ? 1 : 0,
                    _perfUsedAsyncMidDragCap ? 1 : 0,
                    _lastPreWarmRejectReason,
                    _perfCapDiag.UsedTrueIconAlpha ? 1 : 0,
                    _perfCapDiag.UsedTrueLabelAlpha ? 1 : 0,
                    _perfCapDiag.UsedFallbackFullContent ? 1 : 0,
                    _perfRedrawMs,
                    _perfMaskTotalMs,
                    _perfOldSlotMaskShown ? 1 : 0,
                    _perfWpDiag.Source ?? "none",
                    _perfWpDiag.CalibrationShift.X,
                    _perfWpDiag.CalibrationShift.Y,
                    _perfWpDiag.PatchCount,
                    _perfWpDiag.ElapsedMs,
                    _perfLoggedFirstStep ? 1 : 0,
                    _perfFirstStepSinceDownMs,
                    _perfFirstStepSinceStartMs,
                    _perfFirstStepDx,
                    _perfFirstStepDy,
                    _perfFirstStepAnimMs,
                    Environment.NewLine);
                System.IO.File.AppendAllText(logPath, line);
            }
            catch { }
        }

        private void ExitRigidDragSurface()
        {
            _isDragSurfaceActive = false;
            _oldSlotMaskActive = false;
            DisposeDragVisuals();
            if (!Disposing && !IsDisposed)
            {
                SyncBackdrop();
                RedrawLayeredSurface();
                if (_oldSlotMask != null && !_oldSlotMask.IsDisposed)
                    _oldSlotMask.HideMask();
                if (_manager != null)
                    _manager.ClearSiblingOldSlotGlassBridges(Config.Id);
                SendToDesktopBottom();
            }
            else
            {
                if (_oldSlotMask != null && !_oldSlotMask.IsDisposed)
                    _oldSlotMask.HideMask();
                if (_manager != null)
                    _manager.ClearSiblingOldSlotGlassBridges(Config.Id);
            }
        }

        private void DisposeDragVisuals()
        {
            if (_dragNativeIconsLayer != null)
            {
                _dragNativeIconsLayer.Dispose();
                _dragNativeIconsLayer = null;
            }
            if (_dragOldSlotMaskLayer != null)
            {
                _dragOldSlotMaskLayer.Dispose();
                _dragOldSlotMaskLayer = null;
            }
        }

        /// <summary>
        /// Paints the entire per-pixel alpha Apple Liquid Glass frame into a persistent zero-copy
        /// 32-bit premultiplied ARGB DIB section and presents it atomically via UpdateLayeredWindow.
        /// At rest, interior pixels remain strictly Alpha==0 -> 100% native Windows desktop click-through!
        /// </summary>
        public void RedrawLayeredSurface(bool fastAnim = false)
        {
            RedrawLayeredSurfaceAt(Bounds, fastAnim);
        }

        private void RedrawLayeredSurfaceAt(Rectangle targetBounds, bool fastAnim)
        {
            if (!IsHandleCreated || targetBounds.Width <= 4 || targetBounds.Height <= 4) return;
            _lastLayeredWasFastAnim = fastAnim;
            if (_layeredDib == null) _layeredDib = new NativeMethods.ReusableLayeredDib();
            bool ok = _layeredDib.DrawAndPresent(
                Handle,
                targetBounds.X,
                targetBounds.Y,
                targetBounds.Width,
                targetBounds.Height,
                g => DrawLayeredSurface(g, targetBounds, fastAnim));
            if (!ok)
            {
                using (var bitmap = new Bitmap(targetBounds.Width, targetBounds.Height, PixelFormat.Format32bppPArgb))
                {
                    using (var g = Graphics.FromImage(bitmap)) DrawLayeredSurface(g, targetBounds, fastAnim);
                    NativeMethods.PresentLayeredBitmap(Handle, bitmap, targetBounds.X, targetBounds.Y);
                }
            }
            if (ok && Bounds != targetBounds)
            {
                // UpdateLayeredWindow already moved & resized the Win32 HWND atomically without WM_WINDOWPOSCHANGED;
                // sync WinForms' cached Bounds/ClientSize directly in O(1) with ZERO redundant SetWindowPos!
                UpdateBounds(targetBounds.X, targetBounds.Y, targetBounds.Width, targetBounds.Height,
                    targetBounds.Width, targetBounds.Height);
            }
            else if (!ok && Bounds != targetBounds)
            {
                Bounds = targetBounds;
            }
        }

        internal void DrawLayeredSurface(Graphics g, bool fastAnim = false)
        {
            DrawLayeredSurface(g, Bounds, fastAnim);
        }

        internal void DrawLayeredSurface(Graphics g, Rectangle cardBounds, bool fastAnim)
        {
            FenceTheme theme = FenceTheme.Resolve(Config);
            int opacityPct = Config.EffectiveOpacityPercent;
            int w = cardBounds.Width;
            int h = cardBounds.Height;
            int hh = HeaderHeight;
            int cr = theme.GetCornerRadius(DpiScale);
            int bt = RegionBorderThickness;
            int brutalShadow = theme.StyleKind == CardStyleKind.NeoBrutalism ? Math.Max(3, (int)Math.Round(3 * DpiScale)) : 0;
            int faceW = Math.Max(8, w - brutalShadow);
            int faceH = Math.Max(8, h - brutalShadow);
            // Keep optical surface available at all opacities (including drag & 100% transparency) so optical glass
            // live-refracts during drag AND header text/dividers adapt cleanly to underlying wallpaper brightness!
            var opticalSurface = GetOpticalSurface(cardBounds);

            g.Clear(Color.FromArgb(0, 0, 0, 0));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            double opFrac = Math.Max(0, Math.Min(100, opacityPct)) / 100.0;
            double rimScale = 0.65 + 0.35 * Math.Pow(opFrac, 0.55);
            double clearOutlineBoost = opacityPct >= 20 ? 0.0 : (20 - Math.Max(0, opacityPct)) / 20.0;

            // 0. Neo-Brutalism signature hard offset graphic drop shadow (strictly outside card face!)
            if (brutalShadow > 0)
            {
                Rectangle shOuter = new Rectangle(brutalShadow, brutalShadow, faceW - 1, faceH - 1);
                Rectangle shFace = new Rectangle(0, 0, faceW - 1, faceH - 1);
                Color shColor = theme.Id == "brutal_cream"
                    ? Color.FromArgb((int)Math.Round(235 * rimScale), 20, 20, 24)
                    : Color.FromArgb((int)Math.Round(185 * rimScale), theme.AccentColor);
                using (GraphicsPath shP = CreateRoundRectPath(shOuter, cr))
                using (GraphicsPath faceP = CreateRoundRectPath(shFace, cr))
                using (Region shReg = new Region(shP))
                using (Brush shB = new SolidBrush(shColor))
                {
                    shReg.Exclude(faceP);
                    g.FillRegion(shB, shReg);
                }
            }

            // 1. Header bar: unified 1px-inset concentric surface geometry matching outerR (0..faceW-1) and rimR (1..faceW-2)
            //    to 0.00px sub-pixel precision, clipped by the FULL-CARD Apple G^2 continuous path so top corners NEVER
            //    form double-layered or mismatched arcs at any DPI (even when corner lead-in p > hh)!
            const int hdrInset = 1;
            Rectangle hdrRect = new Rectangle(hdrInset, hdrInset, Math.Max(4, faceW - hdrInset * 2), Math.Max(4, hh - hdrInset));
            Rectangle hdrOpticalRect = new Rectangle(0, 0, Math.Max(4, faceW), Math.Max(4, hh));
            Rectangle hdrBandRect = new Rectangle(0, 0, faceW, hh);
            int innerCr = Math.Max(1, cr - hdrInset);
            RectangleF fullSurfRectF = new RectangleF(0.5f, 0.5f, Math.Max(4f, faceW - 2f), Math.Max(4f, faceH - 2f));
            float fullSurfCrF = Math.Max(1f, cr - 0.5f);
            using (GraphicsPath fullSurfPath = AppleCornerGeometry.CreateContinuousRoundRectPathF(fullSurfRectF, fullSurfCrF))
            {
            bool drewOpticalHeader = false;
            if (opticalSurface != null && opacityPct > 0 && theme.StyleKind != CardStyleKind.Frameless)
            {
                int hdrDownscale = fastAnim ? 3 : 1;
                using (Bitmap hdrBmp = LiquidGlassOpticalEngine.RenderCardSlice(
                    opticalSurface, cardBounds, hdrOpticalRect, cr, theme, opacityPct, DpiScale, true, false, hdrDownscale, false))
                {
                    if (hdrBmp != null)
                    {
                        GraphicsState saved = g.Save();
                        g.SetClip(fullSurfPath, CombineMode.Intersect);
                        g.SetClip(hdrBandRect, CombineMode.Intersect);
                        if (hdrBmp.Width == hdrOpticalRect.Width && hdrBmp.Height == hdrOpticalRect.Height)
                        {
                            g.DrawImageUnscaled(hdrBmp, 0, 0);
                        }
                        else
                        {
                            g.InterpolationMode = InterpolationMode.Bilinear;
                            g.PixelOffsetMode = PixelOffsetMode.Half;
                            using (var ia = new ImageAttributes())
                            {
                                ia.SetWrapMode(WrapMode.TileFlipXY);
                                g.DrawImage(hdrBmp, hdrOpticalRect, 0, 0, hdrBmp.Width, hdrBmp.Height, GraphicsUnit.Pixel, ia);
                            }
                        }
                        g.Restore(saved);
                        drewOpticalHeader = true;
                    }
                }
            }
            if (!drewOpticalHeader)
            {
                // At 100% transparency (opacityPct == 0): Alpha=1 invisible hit-testable area so title bar stays draggable/clickable!
                int hdrAlpha = opacityPct <= 0
                    ? 1
                    : Math.Max(4, (int)LiquidGlassOpticalEngine.ComputeFallbackSurfaceAlpha(theme.StyleKind, opacityPct, true));

                if (theme.StyleKind == CardStyleKind.Frameless)
                {
                    using (GraphicsPath hdrPath = CreateRoundRectPath(new Rectangle(2, 2, Math.Max(4, faceW - 4), Math.Max(4, hh - 4)), Math.Max(6, (hh - 4) / 2)))
                    using (Brush hb = new SolidBrush(Color.FromArgb(hdrAlpha, theme.HeaderGlaze.R, theme.HeaderGlaze.G, theme.HeaderGlaze.B)))
                        g.FillPath(hb, hdrPath);
                }
                else
                {
                    GraphicsState saved = g.Save();
                    g.SetClip(fullSurfPath, CombineMode.Intersect);
                    g.SetClip(hdrBandRect, CombineMode.Intersect);
                    Color hdrGlaze = Color.FromArgb(hdrAlpha, theme.HeaderGlaze.R, theme.HeaderGlaze.G, theme.HeaderGlaze.B);
                    using (Brush hb = new SolidBrush(hdrGlaze))
                        g.FillRectangle(hb, hdrBandRect);

                    if (opacityPct > 0 && theme.StyleKind == CardStyleKind.LiquidGlass)
                    {
                        int causticAlpha = Math.Max(10, (int)Math.Round(theme.TopCaustic.A * Math.Max(0.28, hdrAlpha / 255.0)));
                        Color topCaustic = Color.FromArgb(causticAlpha, theme.TopCaustic.R, theme.TopCaustic.G, theme.TopCaustic.B);
                        using (LinearGradientBrush caustic = new LinearGradientBrush(
                            new Rectangle(0, 0, Math.Max(4, faceW), hh),
                            topCaustic,
                            Color.FromArgb(0, 255, 255, 255),
                            90f))
                        {
                            g.FillRectangle(caustic, hdrBandRect);
                        }
                    }
                    else if (opacityPct > 0 && theme.StyleKind == CardStyleKind.Win11Acrylic)
                    {
                        g.FillRectangle(FrostedGlassTexture.GetBrush(), hdrBandRect);
                    }
                    g.Restore(saved);
                }
            }

            // 1a. Liquid Glass delicate header zone separation sheen (makes header read cleanly as title band while staying one sculpted glass slab)
            if (opacityPct > 0 && theme.StyleKind == CardStyleKind.LiquidGlass && drewOpticalHeader)
            {
                Rectangle hdrScreenProbe = new Rectangle(cardBounds.X + hdrRect.X, cardBounds.Y + hdrRect.Y, hdrRect.Width, hdrRect.Height);
                bool hdrIsLight = LiquidGlassOpticalEngine.IsSurfaceRegionLight(opticalSurface, hdrScreenProbe, theme, opacityPct, true);
                double sheenScale = Math.Min(1.0, opFrac / 0.60);
                int topA = (int)Math.Round((hdrIsLight ? 44 : 28) * sheenScale);
                int botA = (int)Math.Round((hdrIsLight ? 16 : 8) * sheenScale);
                if (topA > 2)
                {
                    GraphicsState saved = g.Save();
                    g.SetClip(fullSurfPath, CombineMode.Intersect);
                    g.SetClip(hdrBandRect, CombineMode.Intersect);
                    using (LinearGradientBrush hSheen = new LinearGradientBrush(
                        hdrBandRect,
                        Color.FromArgb(topA, 255, 255, 255),
                        Color.FromArgb(botA, 255, 255, 255),
                        90f))
                    {
                        g.FillRectangle(hSheen, hdrBandRect);
                    }
                    g.Restore(saved);
                }
            }

            // 1b. Apple iOS 26 Liquid Glass flowing pointer specular sheen on hover (strictly clipped to fullSurfPath!)
            if (theme.StyleKind == CardStyleKind.LiquidGlass && !_isDragSurfaceActive && _hoverSheenAlpha > 0.02 && faceW > 24)
            {
                GraphicsState ss = g.Save();
                g.SetClip(fullSurfPath, CombineMode.Intersect);
                g.SetClip(hdrBandRect, CombineMode.Intersect);
                float orbW = Math.Max(84f * DpiScale, Math.Min(170f * DpiScale, faceW * 0.52f));
                float orbH = Math.Max(hh * 2.0f, 52f * DpiScale);
                float ox = (float)_hoverSheenX - orbW * 0.5f;
                float oy = -orbH * 0.28f;
                using (GraphicsPath orbP = new GraphicsPath())
                {
                    orbP.AddEllipse(ox, oy, orbW, orbH);
                    using (PathGradientBrush pgb = new PathGradientBrush(orbP))
                    {
                        int peakA = Math.Min(255, (int)Math.Round((theme.IsLightMenu ? 88 : 66) * _hoverSheenAlpha));
                        pgb.CenterColor = Color.FromArgb(peakA, 255, 255, 255);
                        pgb.SurroundColors = new[] { Color.FromArgb(0, 224, 240, 255) };
                        pgb.FocusScales = new PointF(0.28f, 0.25f);
                        g.FillPath(pgb, orbP);
                    }
                }
                g.Restore(ss);
            }

            // 1c. Signature sculptural header overlays (brushed metal gradient, leather saddle stitching, Swiss top bar, cyber accent tab)
            if (opacityPct > 0 && theme.StyleKind != CardStyleKind.Frameless)
            {
                int hdrOvA = Math.Max(8, (int)LiquidGlassOpticalEngine.ComputeSurfaceAlpha(theme.StyleKind, opacityPct, true));
                GraphicsState hs = g.Save();
                g.SetClip(fullSurfPath, CombineMode.Intersect);
                g.SetClip(hdrBandRect, CombineMode.Intersect);
                if (theme.StyleKind == CardStyleKind.Skeuomorphic)
                {
                    if (theme.Id == "skeuo_linen")
                    {
                        // Classic brushed anodized aluminum 3-stop header bevel + crisp top highlight lip
                        Color mTop = Color.FromArgb(Math.Min(255, (int)(hdrOvA * 0.62)), 255, 255, 255);
                        Color mMid = Color.FromArgb(Math.Min(255, (int)(hdrOvA * 0.16)), 230, 234, 240);
                        Color mBot = Color.FromArgb(Math.Min(255, (int)(hdrOvA * 0.32)), 142, 148, 160);
                        using (LinearGradientBrush mg = new LinearGradientBrush(hdrRect, mTop, mBot, 90f))
                        {
                            mg.InterpolationColors = new ColorBlend(3)
                            {
                                Colors = new[] { mTop, mMid, mBot },
                                Positions = new[] { 0.0f, 0.48f, 1.0f }
                            };
                            g.FillRectangle(mg, hdrRect);
                        }
                        using (Pen lip = new Pen(Color.FromArgb(Math.Min(255, (int)(hdrOvA * 0.85)), 255, 255, 255), 1f))
                            g.DrawLine(lip, hdrRect.Left + innerCr / 2, hdrRect.Top + 1, hdrRect.Right - innerCr / 2, hdrRect.Top + 1);
                    }
                    else if (theme.Id == "skeuo_walnut")
                    {
                        // Sculpted warm saddle-leather vertical highlight + delicate antique-brass stitch inlay
                        Color lTop = Color.FromArgb(Math.Min(255, (int)(hdrOvA * 0.28)), 232, 186, 134);
                        Color lBot = Color.FromArgb(Math.Min(255, (int)(hdrOvA * 0.34)), 24, 14, 8);
                        using (LinearGradientBrush lg = new LinearGradientBrush(hdrRect, lTop, lBot, 90f))
                            g.FillRectangle(lg, hdrRect);
                        Rectangle stitchR = new Rectangle(hdrRect.X + 4, hdrRect.Y + 4, Math.Max(4, hdrRect.Width - 8), Math.Max(4, hdrRect.Height - 4));
                        using (Pen stitchP = new Pen(Color.FromArgb(Math.Min(255, (int)(hdrOvA * 0.48)), 228, 192, 136), 1f))
                        {
                            stitchP.DashStyle = DashStyle.Custom;
                            stitchP.DashPattern = new[] { 3.5f, 2.5f };
                            g.DrawLine(stitchP, stitchR.Left + 4, stitchR.Top, stitchR.Right - 4, stitchR.Top);
                        }
                    }
                }
                else if (theme.StyleKind == CardStyleKind.SharpIndustrial && theme.Id == "sharp_bauhaus")
                {
                    // Signature Dieter Rams / Swiss modernist 3px solid accent top bar
                    int barH = Math.Max(3, (int)Math.Round(3 * DpiScale));
                    using (Brush barB = new SolidBrush(Color.FromArgb(Math.Min(255, (int)(hdrOvA * 0.96)), theme.AccentColor)))
                        g.FillRectangle(barB, hdrRect.Left, hdrRect.Top, hdrRect.Width, barH);
                }
                else if (theme.StyleKind == CardStyleKind.NeoBrutalism && theme.Id == "brutal_dark")
                {
                    // Cyber-pop crisp left accent indicator stripe in header
                    int stripeW = Math.Max(4, (int)Math.Round(4 * DpiScale));
                    using (Brush sb = new SolidBrush(Color.FromArgb(Math.Min(255, (int)(hdrOvA * 0.96)), theme.AccentColor)))
                        g.FillRectangle(sb, hdrRect.Left, hdrRect.Top, stripeW, hdrRect.Height);
                }
                g.Restore(hs);
            }

            _hasOldSlotGlassBridge = false;
            if (Config.IsWidgetCard)
            {
                Rectangle widgetBody = new Rectangle(hdrInset, hh, Math.Max(4, faceW - hdrInset * 2), Math.Max(4, faceH - hh - hdrInset));
                Bitmap cachedWidgetSlice = null;
                if (opticalSurface != null && opacityPct > 0 && theme.StyleKind != CardStyleKind.Frameless)
                {
                    int targetDownscale = fastAnim ? 4 : 1;
                    bool wCacheValid = _widgetOpticalBmp != null &&
                        _widgetOptCardRect == cardBounds &&
                        _widgetOptBodyRect == widgetBody &&
                        _widgetOptThemeId == theme.Id &&
                        _widgetOptOpacityPct == opacityPct &&
                        _widgetOptSurfaceGen == opticalSurface.Generation &&
                        _widgetOptDownscale == targetDownscale;
                    if (!wCacheValid)
                    {
                        Bitmap nextWidgetOpt = LiquidGlassOpticalEngine.RenderCardSlice(
                            opticalSurface, cardBounds, widgetBody, cr, theme, opacityPct, DpiScale, false, false, targetDownscale, false);
                        if (nextWidgetOpt != null)
                        {
                            if (_widgetOpticalBmp != null) _widgetOpticalBmp.Dispose();
                            _widgetOpticalBmp = nextWidgetOpt;
                            _widgetOptCardRect = cardBounds;
                            _widgetOptBodyRect = widgetBody;
                            _widgetOptThemeId = theme.Id;
                            _widgetOptOpacityPct = opacityPct;
                            _widgetOptSurfaceGen = opticalSurface.Generation;
                            _widgetOptDownscale = targetDownscale;
                        }
                    }
                    cachedWidgetSlice = _widgetOpticalBmp;
                }
                else if (_widgetOpticalBmp != null)
                {
                    _widgetOpticalBmp.Dispose();
                    _widgetOpticalBmp = null;
                    _widgetOptDownscale = 0;
                }
                DesktopWidgetRenderer.DrawWidgetGlassBody(
                    g, Config, theme, widgetBody, innerCr, cardBounds, DpiScale, opticalSurface, cachedWidgetSlice);
                FenceTheme widgetDrawTheme = theme;
                if (theme.StyleKind == CardStyleKind.LiquidGlass && opticalSurface != null && opacityPct > 0)
                {
                    bool wDarkShadow, wLightHalo;
                    Rectangle widgetScreen = new Rectangle(cardBounds.X + widgetBody.X, cardBounds.Y + widgetBody.Y, widgetBody.Width, widgetBody.Height);
                    Color adaptiveBodyText = LiquidGlassOpticalEngine.ResolveGlassReadableTextColor(
                        opticalSurface, widgetScreen, theme, opacityPct, false, out wDarkShadow, out wLightHalo);
                    if (adaptiveBodyText != theme.TextColor || wDarkShadow != theme.TextShadow)
                    {
                        widgetDrawTheme = new FenceTheme
                        {
                            Id = theme.Id,
                            Name = theme.Name,
                            StyleKind = theme.StyleKind,
                            CornerRadiusDip = theme.CornerRadiusDip,
                            BodyGlaze = theme.BodyGlaze,
                            HeaderGlaze = theme.HeaderGlaze,
                            TopCaustic = theme.TopCaustic,
                            BottomBounce = theme.BottomBounce,
                            RimTopLeft = theme.RimTopLeft,
                            RimMid = theme.RimMid,
                            RimBottomRight = theme.RimBottomRight,
                            DividerColor = theme.DividerColor,
                            TextColor = adaptiveBodyText,
                            BodyTextColor = adaptiveBodyText,
                            TextShadow = wDarkShadow,
                            AccentColor = theme.AccentColor,
                            IsLightMenu = !wDarkShadow && adaptiveBodyText.R < 128
                        };
                    }
                }
                DesktopWidgetRenderer.DrawWidgetBody(g, Config, widgetBody, widgetDrawTheme, DpiScale, _widgetState);
            }
            else if (_isDragSurfaceActive)
            {
                // When OldSlotMaskForm covers the stationary originals above SysListView32, FenceBackdropForm
                // hides during drag and FenceChromeForm renders the EXACT same optical glass slice directly
                // underneath the captured 32-bit ARGB icons (zero color jump on pickup, live refraction on drag,
                // zero color jump on drop!).
                if (_oldSlotMaskActive && opacityPct > 0 && theme.StyleKind != CardStyleKind.Frameless)
                {
                    const int inset = 1;
                    Rectangle glassRect = new Rectangle(inset, hh, Math.Max(4, faceW - inset * 2), Math.Max(4, faceH - hh - inset));
                    Rectangle bodyBandRect = new Rectangle(0, hh, faceW, Math.Max(4, faceH - hh));
                    int bodyCr = Math.Max(1, cr - inset);
                    bool drewOpticalDragBody = false;
                    if (opticalSurface != null)
                    {
                        int dragDownscale = fastAnim ? 4 : ((glassRect.Width * glassRect.Height > 320000) ? 2 : 1);
                        using (Bitmap dragOptBmp = LiquidGlassOpticalEngine.RenderCardSlice(
                            opticalSurface, cardBounds, glassRect, cr, theme, opacityPct, DpiScale, false, false, dragDownscale, false))
                        {
                            if (dragOptBmp != null)
                            {
                                GraphicsState saved = g.Save();
                                g.SetClip(fullSurfPath, CombineMode.Intersect);
                                g.SetClip(bodyBandRect, CombineMode.Intersect);
                                if (dragOptBmp.Width == glassRect.Width && dragOptBmp.Height == glassRect.Height)
                                {
                                    g.DrawImageUnscaled(dragOptBmp, glassRect.X, glassRect.Y);
                                }
                                else
                                {
                                    g.InterpolationMode = InterpolationMode.Bilinear;
                                    g.PixelOffsetMode = PixelOffsetMode.Half;
                                    using (var ia = new ImageAttributes())
                                    {
                                        ia.SetWrapMode(WrapMode.TileFlipXY);
                                        g.DrawImage(dragOptBmp, glassRect, 0, 0, dragOptBmp.Width, dragOptBmp.Height, GraphicsUnit.Pixel, ia);
                                    }
                                }
                                g.Restore(saved);
                                drewOpticalDragBody = true;
                            }
                        }
                    }
                    if (!drewOpticalDragBody)
                    {
                        // Live animated video wallpaper / non-optical fallback: match FenceBackdropForm's exact alpha & gradient!
                        int targetAlpha = Math.Max(4, (int)LiquidGlassOpticalEngine.ComputeFallbackSurfaceAlpha(theme.StyleKind, opacityPct, false));
                        Color cTop = Color.FromArgb(targetAlpha, theme.TopCaustic.R, theme.TopCaustic.G, theme.TopCaustic.B);
                        Color cMid = Color.FromArgb(targetAlpha, theme.BodyGlaze.R, theme.BodyGlaze.G, theme.BodyGlaze.B);
                        Color cBot = Color.FromArgb(targetAlpha, theme.BottomBounce.R, theme.BottomBounce.G, theme.BottomBounce.B);
                        GraphicsState saved = g.Save();
                        g.SetClip(fullSurfPath, CombineMode.Intersect);
                        g.SetClip(bodyBandRect, CombineMode.Intersect);
                        using (LinearGradientBrush gb = new LinearGradientBrush(glassRect, cTop, cBot, 90f))
                        {
                            gb.InterpolationColors = new ColorBlend(3)
                            {
                                Colors = new[] { cTop, cMid, cBot },
                                Positions = new[] { 0.0f, 0.35f, 1.0f }
                            };
                            g.FillRectangle(gb, bodyBandRect);
                            if (theme.StyleKind == CardStyleKind.Win11Acrylic)
                                g.FillRectangle(FrostedGlassTexture.GetBrush(), bodyBandRect);
                        }
                        g.Restore(saved);
                    }
                }
                if (_dragNativeIconsLayer != null)
                {
                    GraphicsState saved = g.Save();
                    g.SetClip(fullSurfPath, CombineMode.Intersect);
                    g.SetClip(new Rectangle(0, hh, faceW, Math.Max(2, faceH - hh)), CombineMode.Intersect);
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.None;
                    int iconDrawX = (int)Math.Round(_curDragIconOffsetX);
                    g.DrawImage(
                        _dragNativeIconsLayer,
                        new Rectangle(iconDrawX, hh, _dragNativeIconsLayer.Width, _dragNativeIconsLayer.Height),
                        new Rectangle(0, 0, _dragNativeIconsLayer.Width, _dragNativeIconsLayer.Height),
                        GraphicsUnit.Pixel);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.Restore(saved);
                }
            }
            else
            {
                // At rest: give the slim resize rim BELOW the header an almost-invisible hit-testable glaze (Alpha=1 at
                // 100% transparent) while keeping the header corners untouched and interior strictly Alpha==0 click-through!
                using (GraphicsPath outerGrab = CreateRoundRectPath(new Rectangle(0, 0, faceW - 1, faceH - 1), cr))
                using (Pen grabPen = new Pen(Color.FromArgb(opacityPct <= 0 ? 1 : 5, 255, 255, 255), bt * 2f))
                {
                    GraphicsState gs = g.Save();
                    g.SetClip(outerGrab, CombineMode.Intersect);
                    g.SetClip(new Rectangle(0, hh, faceW, Math.Max(0, faceH - hh)), CombineMode.Intersect);
                    g.DrawPath(grabPen, outerGrab);
                    g.Restore(gs);
                }
                g.CompositingMode = CompositingMode.SourceCopy;
                using (Brush clearInterior = new SolidBrush(Color.Transparent))
                    g.FillRectangle(clearInterior, bt, hh, Math.Max(0, faceW - bt * 2), Math.Max(0, faceH - hh - bt));
                g.CompositingMode = CompositingMode.SourceOver;

                // Unified Wing-on-Chrome & OldSlotMaskForm glass bridge:
                // 1) During horizontal adaptive expand/squeeze (Wing-on-Chrome), FenceBackdropForm stays
                //    stationary over _backdropCoreScreenRect (ZERO cross-process SetWindowPos into Progman!),
                //    while FenceChromeForm paints the exact set difference (liveBodyPath \ coreVisiblePath) —
                //    the full-height moving side margin + old corner fill — atomically alongside the header &
                //    border rim in ONE UpdateLayeredWindow commit (guaranteed razor-straight border at 120 FPS!).
                // 2) Any overlapping OldSlotMaskForm icon rects are unioned into the same region so expanded
                //    margins never show wallpaper cutouts, while interior pixels over FenceBackdropForm stay
                //    strictly Alpha==0 (zero double-glass!).
                if (opacityPct > 0 && theme.StyleKind != CardStyleKind.Frameless)
                {
                    const int inset = 1;
                    Rectangle bodyLocalRect = new Rectangle(
                        inset, hh,
                        Math.Max(4, faceW - inset * 2),
                        Math.Max(4, faceH - hh - inset));
                    List<Rectangle> bridgeRects = _manager != null
                        ? _manager.CollectOverlappingOldSlotMaskRects(Config.Id, cardBounds, bodyLocalRect)
                        : null;
                    bool hasWing = !_backdropCoreScreenRect.IsEmpty;
                    bool hasBridge = bridgeRects != null && bridgeRects.Count > 0;
                    if (hasWing || hasBridge)
                    {
                        int bodyCr = Math.Max(1, cr - inset);
                        using (GraphicsPath bodyClip = CreateBottomRoundedPath(bodyLocalRect, bodyCr))
                        using (Region overlayReg = new Region())
                        {
                            overlayReg.MakeEmpty();
                            if (hasWing)
                            {
                                Rectangle coreLocal = new Rectangle(
                                    _backdropCoreScreenRect.X - cardBounds.X,
                                    _backdropCoreScreenRect.Y - cardBounds.Y,
                                    _backdropCoreScreenRect.Width,
                                    _backdropCoreScreenRect.Height);
                                overlayReg.Union(bodyClip);
                                // Exclude the EXACT per-row opaque pixel mask of FenceBackdropForm (shared with
                                // ApplyBottomRoundedColorKey / ApplyHorizontalCropColorKey) so every single pixel
                                // around the Apple continuous bottom corner is partitioned 1:1 with ZERO gap & ZERO double-glass!
                                int coreR = Math.Max(1, _backdropCoreCornerR);
                                int cornerRows = NativeMethods.ReusableLayeredDib.ComputeBottomCornerRowSpan(coreLocal.Width, coreLocal.Height, coreR);
                                int straightH = Math.Max(0, coreLocal.Height - cornerRows);
                                if (straightH > 0)
                                    overlayReg.Exclude(new Rectangle(coreLocal.X, coreLocal.Y, coreLocal.Width, straightH));
                                for (int rowY = straightH; rowY < coreLocal.Height; rowY++)
                                {
                                    int keepX0, keepX1;
                                    NativeMethods.ReusableLayeredDib.ComputeBottomRoundedKeepRange(
                                        coreLocal.Width, coreLocal.Height, coreR, rowY, out keepX0, out keepX1);
                                    if (keepX1 > keepX0)
                                        overlayReg.Exclude(new Rectangle(coreLocal.X + keepX0, coreLocal.Y + rowY, keepX1 - keepX0, 1));
                                }
                            }
                            if (hasBridge)
                            {
                                using (Region bridgeReg = new Region())
                                {
                                    bridgeReg.MakeEmpty();
                                    for (int i = 0; i < bridgeRects.Count; i++)
                                        bridgeReg.Union(bridgeRects[i]);
                                    bridgeReg.Intersect(bodyClip);
                                    overlayReg.Union(bridgeReg);
                                }
                                _hasOldSlotGlassBridge = true;
                            }

                            RectangleF regBoundsF = overlayReg.GetBounds(g);
                            Rectangle unionLocal = Rectangle.Intersect(Rectangle.Ceiling(regBoundsF), bodyLocalRect);
                            if (unionLocal.Width > 0 && unionLocal.Height > 0)
                            {
                                GraphicsState bState = g.Save();
                                g.SetClip(overlayReg, CombineMode.Replace);
                                bool drewOpticalBridge = false;
                                if (opticalSurface != null)
                                {
                                    int bridgeStep = (fastAnim && unionLocal.Width * unionLocal.Height > 48000) ? 4 : 1;
                                    using (Bitmap bridgeBmp = LiquidGlassOpticalEngine.RenderCardSlice(
                                        opticalSurface, cardBounds, unionLocal, cr, theme, opacityPct, DpiScale, false, false, bridgeStep, false))
                                    {
                                        if (bridgeBmp != null)
                                        {
                                            g.CompositingMode = CompositingMode.SourceCopy;
                                            if (bridgeBmp.Width == unionLocal.Width && bridgeBmp.Height == unionLocal.Height)
                                            {
                                                g.DrawImageUnscaled(bridgeBmp, unionLocal.X, unionLocal.Y);
                                            }
                                            else
                                            {
                                                g.InterpolationMode = InterpolationMode.Bilinear;
                                                g.PixelOffsetMode = PixelOffsetMode.Half;
                                                using (var ia = new ImageAttributes())
                                                {
                                                    ia.SetWrapMode(WrapMode.TileFlipXY);
                                                    g.DrawImage(bridgeBmp, unionLocal, 0, 0, bridgeBmp.Width, bridgeBmp.Height, GraphicsUnit.Pixel, ia);
                                                }
                                            }
                                            drewOpticalBridge = true;
                                        }
                                    }
                                }
                                if (!drewOpticalBridge)
                                {
                                    byte alphaByte = LiquidGlassOpticalEngine.ComputeFallbackSurfaceAlpha(theme.StyleKind, opacityPct, false);
                                    Color cTop = Color.FromArgb(alphaByte, theme.TopCaustic.R, theme.TopCaustic.G, theme.TopCaustic.B);
                                    Color cMid = Color.FromArgb(alphaByte, theme.BodyGlaze.R, theme.BodyGlaze.G, theme.BodyGlaze.B);
                                    Color cBot = Color.FromArgb(alphaByte, theme.BottomBounce.R, theme.BottomBounce.G, theme.BottomBounce.B);
                                    g.CompositingMode = CompositingMode.SourceCopy;
                                    using (LinearGradientBrush gb = new LinearGradientBrush(bodyLocalRect, cTop, cBot, 90f))
                                    {
                                        gb.InterpolationColors = new ColorBlend(3)
                                        {
                                            Colors = new[] { cTop, cMid, cBot },
                                            Positions = new[] { 0.0f, 0.35f, 1.0f }
                                        };
                                        g.FillRectangle(gb, unionLocal);
                                    }
                                    if (theme.StyleKind == CardStyleKind.Win11Acrylic)
                                    {
                                        g.CompositingMode = CompositingMode.SourceOver;
                                        g.FillRectangle(FrostedGlassTexture.GetBrush(), unionLocal);
                                    }
                                }
                                g.Restore(bState);
                            }
                        }
                    }
                }

                // Native Windows 11 Fluent 2 luminous vertical insertion pill (no clunky dumbbell dots;
                // layered soft ambient glow + contrast halo + smooth vertical accent gradient + inner light spine!)
                if (!_insertionBarRect.IsEmpty && _insertionBarRect.Width > 0 && _insertionBarRect.Height > 8)
                {
                    RectangleF barF = new RectangleF(_insertionBarRect.X, _insertionBarRect.Y, _insertionBarRect.Width, _insertionBarRect.Height);
                    Color acc = theme.AccentColor;
                    Color accLight = Color.FromArgb(255,
                        Math.Min(255, acc.R + (255 - acc.R) * 34 / 100),
                        Math.Min(255, acc.G + (255 - acc.G) * 34 / 100),
                        Math.Min(255, acc.B + (255 - acc.B) * 34 / 100));

                    // Soft feathered outer ambient bloom (2 subtle concentric pill layers)
                    float g2PadX = Math.Max(2.5f, 3.4f * DpiScale);
                    float g2PadY = Math.Max(2.0f, 2.8f * DpiScale);
                    RectangleF bloom2 = new RectangleF(barF.X - g2PadX, barF.Y - g2PadY, barF.Width + g2PadX * 2f, barF.Height + g2PadY * 2f);
                    using (GraphicsPath bp2 = CreateCapsulePathF(bloom2))
                    using (Brush bb2 = new SolidBrush(Color.FromArgb(26, acc)))
                        g.FillPath(bb2, bp2);

                    float g1PadX = Math.Max(1.3f, 1.8f * DpiScale);
                    float g1PadY = Math.Max(1.0f, 1.5f * DpiScale);
                    RectangleF bloom1 = new RectangleF(barF.X - g1PadX, barF.Y - g1PadY, barF.Width + g1PadX * 2f, barF.Height + g1PadY * 2f);
                    using (GraphicsPath bp1 = CreateCapsulePathF(bloom1))
                    using (Brush bb1 = new SolidBrush(Color.FromArgb(58, acc)))
                        g.FillPath(bb1, bp1);

                    // Crisp 0.8px contrast back-plate so accent pill pops over matching wallpaper colors
                    RectangleF rimF = RectangleF.Inflate(barF, 0.7f, 0.7f);
                    using (GraphicsPath rp = CreateCapsulePathF(rimF))
                    using (Brush rb = new SolidBrush(Color.FromArgb(92, theme.IsLightMenu ? Color.White : Color.Black)))
                        g.FillPath(rb, rp);

                    // Primary Win11 Fluent 2 full-capsule vertical accent pill with gentle top-center luminance
                    using (GraphicsPath barP = CreateCapsulePathF(barF))
                    using (LinearGradientBrush barGrad = new LinearGradientBrush(
                        new RectangleF(barF.X, barF.Y - 1f, Math.Max(2f, barF.Width), barF.Height + 2f),
                        acc, acc, 90f))
                    {
                        barGrad.InterpolationColors = new ColorBlend(3)
                        {
                            Colors = new[] { Color.FromArgb(245, acc), Color.FromArgb(255, accLight), Color.FromArgb(245, acc) },
                            Positions = new[] { 0.0f, 0.42f, 1.0f }
                        };
                        g.FillPath(barGrad, barP);
                    }

                    // Hair-thin luminous inner specular spine
                    float spineW = Math.Max(1.0f, barF.Width * 0.34f);
                    float spineInsetY = Math.Max(2.5f, barF.Width * 0.85f);
                    if (barF.Height > spineInsetY * 2f + 4f)
                    {
                        RectangleF spineF = new RectangleF(
                            barF.X + (barF.Width - spineW) * 0.5f,
                            barF.Y + spineInsetY,
                            spineW,
                            barF.Height - spineInsetY * 2f);
                        using (GraphicsPath sp = CreateCapsulePathF(spineF))
                        using (LinearGradientBrush sg = new LinearGradientBrush(
                            spineF,
                            Color.FromArgb(145, 255, 255, 255),
                            Color.FromArgb(24, 255, 255, 255),
                            90f))
                            g.FillPath(sg, sp);
                    }
                }
            }

            // 3. Full-width edge-to-edge header/body divider tailored to EVERY CardStyleKind's architectural grammar
            //    + adaptive wallpaper contrast! Clipped cleanly to fullSurfPath (so it connects flush to both left & right
            //    inner rims without fading out early or protruding) and strictly stays in y <= hh - 1 (Alpha==0 interior!).
            Rectangle divScreenStrip = new Rectangle(cardBounds.X + 4, cardBounds.Y + Math.Max(0, hh - 2), Math.Max(8, faceW - 8), 2);
            bool divSurfaceIsLight = opticalSurface != null
                ? LiquidGlassOpticalEngine.IsSurfaceRegionLight(opticalSurface, divScreenStrip, theme, opacityPct, true)
                : theme.IsLightMenu;
            int divA = (int)Math.Round(theme.DividerColor.A * (0.64 + 0.36 * Math.Pow(opFrac, 0.55)));
            if (clearOutlineBoost > 0.0 && theme.StyleKind != CardStyleKind.Frameless)
                divA = Math.Max(divA, (int)Math.Round(56 * clearOutlineBoost));

            GraphicsState divClipSt = g.Save();
            if (theme.StyleKind != CardStyleKind.Frameless)
            {
                g.SetClip(fullSurfPath, CombineMode.Intersect);
                g.SetClip(hdrBandRect, CombineMode.Intersect);
            }

            if (theme.StyleKind == CardStyleKind.LiquidGlass)
            {
                // Full-width edge-to-edge Apple Liquid Glass delicate translucent crystal hairline:
                // whisper-soft cool crystal tint (hh - 2) + airy pearlescent specular catch-light (hh - 1),
                // refined and luminous rather than a heavy dark groove!
                double glassDivScale = 0.76 + 0.24 * Math.Pow(opFrac, 0.50);
                int grooveA = Math.Min(255, (int)Math.Round((divSurfaceIsLight ? 24 : 22) * glassDivScale));
                int gleamA = Math.Min(255, (int)Math.Round((divSurfaceIsLight ? 105 : 74) * glassDivScale));
                if (clearOutlineBoost > 0.0)
                {
                    grooveA = Math.Max(grooveA, (int)Math.Round(22 * clearOutlineBoost));
                    gleamA = Math.Max(gleamA, (int)Math.Round(72 * clearOutlineBoost));
                }
                Color grooveCol = divSurfaceIsLight ? Color.FromArgb(grooveA, 42, 62, 88) : Color.FromArgb(grooveA, 0, 0, 0);
                Color gleamCol = Color.FromArgb(gleamA, 255, 255, 255);
                using (Pen gp = new Pen(grooveCol, 1f))
                    g.DrawLine(gp, 1, hh - 2, faceW - 2, hh - 2);
                using (Pen lp = new Pen(gleamCol, 1f))
                    g.DrawLine(lp, 1, hh - 1, faceW - 2, hh - 1);
            }
            else if (theme.StyleKind == CardStyleKind.Win11Mica)
            {
                // Native Windows 11 Fluent 2 Mica card: crisp full-width CardStrokeColorDefault hairline (1..faceW-2)
                Color baseC = (opacityPct <= 25 && opticalSurface != null)
                    ? (divSurfaceIsLight ? Color.FromArgb(Math.Max(divA, 54), 16, 22, 32) : Color.FromArgb(Math.Max(divA, 68), 255, 255, 255))
                    : Color.FromArgb(Math.Min(255, Math.Max(divA, 34)), theme.DividerColor);
                if (theme.IsLightMenu && opacityPct > 25)
                {
                    using (Pen topLight = new Pen(Color.FromArgb(Math.Min(255, (int)Math.Round(110 * opFrac)), 255, 255, 255), 1f))
                        g.DrawLine(topLight, 1, hh - 2, faceW - 2, hh - 2);
                }
                using (Pen divPen = new Pen(baseC, 1f))
                    g.DrawLine(divPen, 1, hh - 1, faceW - 2, hh - 1);
            }
            else if (theme.StyleKind == CardStyleKind.Win11Acrylic)
            {
                // Native Win11 Taskbar Calendar / Notification Flyout: clean edge-to-edge translucent divider
                Color baseC = (opacityPct <= 25 && opticalSurface != null)
                    ? (divSurfaceIsLight ? Color.FromArgb(Math.Max(divA, 54), 16, 22, 32) : Color.FromArgb(Math.Max(divA, 68), 255, 255, 255))
                    : Color.FromArgb(Math.Min(255, Math.Max(divA, 34)), theme.DividerColor);
                if (theme.IsLightMenu && opacityPct > 25)
                {
                    using (Pen sheen = new Pen(Color.FromArgb(Math.Min(255, (int)Math.Round(96 * opFrac)), 255, 255, 255), 1f))
                        g.DrawLine(sheen, 1, hh - 2, faceW - 2, hh - 2);
                }
                using (Pen divPen = new Pen(baseC, 1f))
                    g.DrawLine(divPen, 1, hh - 1, faceW - 2, hh - 1);
            }
            else if (theme.StyleKind == CardStyleKind.NeoBrutalism)
            {
                // Full-width crisp bold graphic ink divider
                using (Pen divPen = new Pen(Color.FromArgb(Math.Min(255, Math.Max(divA, 90)), theme.DividerColor), Math.Max(1.6f, 1.8f * DpiScale)))
                    g.DrawLine(divPen, 1, hh - 1, faceW - 2, hh - 1);
            }
            else if (theme.StyleKind == CardStyleKind.SharpIndustrial)
            {
                // Full-width architectural CAD drafting hairline (+ blueprint precision registration end-ticks)
                Color lineCol = Color.FromArgb(Math.Min(255, Math.Max(divA, 72)), theme.DividerColor);
                using (Pen divPen = new Pen(lineCol, 1f))
                {
                    g.DrawLine(divPen, 1, hh - 1, faceW - 2, hh - 1);
                    if (theme.Id == "sharp_blueprint" && faceW > 60)
                    {
                        int tx1 = Math.Max(6, (int)Math.Round(7 * DpiScale));
                        int tx2 = faceW - 1 - tx1;
                        g.DrawLine(divPen, tx1, hh - 3, tx1, hh - 1);
                        g.DrawLine(divPen, tx2, hh - 3, tx2, hh - 1);
                    }
                }
            }
            else if (theme.StyleKind == CardStyleKind.Skeuomorphic)
            {
                if (theme.Id == "skeuo_neumorph" || theme.Id == "skeuo_neumorph_dark")
                {
                    // Full-width edge-to-edge physically debossed 2px carved Soft UI groove
                    bool darkNeu = theme.Id == "skeuo_neumorph_dark";
                    using (Pen darkP = new Pen(Color.FromArgb(Math.Min(255, Math.Max(divA, 68)), theme.DividerColor), 1f))
                        g.DrawLine(darkP, 1, hh - 2, faceW - 2, hh - 2);
                    using (Pen lightP = new Pen(Color.FromArgb(Math.Min(255, (int)Math.Round((darkNeu ? 86 : 225) * rimScale)), 255, 255, 255), 1f))
                        g.DrawLine(lightP, 1, hh - 1, faceW - 2, hh - 1);
                }
                else
                {
                    // Full-width machined brushed-aluminum / antique-brass leather seam (hh - 2 highlight + hh - 1 seam)
                    bool isWalnut = theme.Id == "skeuo_walnut";
                    using (Pen lipP = new Pen(Color.FromArgb(Math.Min(255, (int)Math.Round((isWalnut ? 84 : 155) * rimScale)), isWalnut ? Color.FromArgb(236, 198, 138) : Color.White), 1f))
                        g.DrawLine(lipP, 1, hh - 2, faceW - 2, hh - 2);
                    using (Pen seamP = new Pen(Color.FromArgb(Math.Min(255, Math.Max(divA, 88)), theme.DividerColor), 1f))
                        g.DrawLine(seamP, 1, hh - 1, faceW - 2, hh - 1);
                    if (opacityPct > 10 && Config.IsWidgetCard)
                    {
                        int castH = Math.Max(4, (int)Math.Round(5 * DpiScale));
                        Rectangle castR = new Rectangle(1, hh, Math.Max(2, faceW - 2), castH);
                        using (LinearGradientBrush cb = new LinearGradientBrush(
                            castR,
                            Color.FromArgb((int)Math.Round(36 * opFrac), 0, 0, 0),
                            Color.FromArgb(0, 0, 0, 0),
                            90f))
                            g.FillRectangle(cb, castR);
                    }
                }
            }
            else if (theme.StyleKind == CardStyleKind.WarmPaper)
            {
                // Full-width edge-to-edge editorial stationery double-ruled sepia ink line
                int primaryA = Math.Min(255, Math.Max(divA, 62));
                using (Pen p1 = new Pen(Color.FromArgb(primaryA, theme.DividerColor), 1f))
                    g.DrawLine(p1, 1, hh - 3, faceW - 2, hh - 3);
                using (Pen p2 = new Pen(Color.FromArgb(Math.Max(28, primaryA / 2), theme.DividerColor), 1f))
                    g.DrawLine(p2, 1, hh - 1, faceW - 2, hh - 1);
            }
            else if (theme.StyleKind == CardStyleKind.Frameless)
            {
                // Full-width continuous accent hairline right across the Frameless header base
                int barA = Math.Min(255, Math.Max(divA, 118));
                using (Pen up = new Pen(Color.FromArgb(barA, theme.AccentColor), Math.Max(1.4f, 1.5f * DpiScale)))
                    g.DrawLine(up, 2, hh - 2, Math.Max(4, faceW - 3), hh - 2);
            }
            else // MinimalMatte
            {
                // Full-width edge-to-edge Swiss-editorial hairline with ultra-transparent wallpaper adaptation
                Color lineC = (opacityPct <= 25 && opticalSurface != null)
                    ? (divSurfaceIsLight ? Color.FromArgb(Math.Max(divA, 54), 16, 22, 32) : Color.FromArgb(Math.Max(divA, 68), 255, 255, 255))
                    : Color.FromArgb(Math.Min(255, Math.Max(divA, 40)), theme.DividerColor);
                using (Pen divPen = new Pen(lineC, 1f))
                    g.DrawLine(divPen, 1, hh - 1, faceW - 2, hh - 1);
            }
            g.Restore(divClipSt);

            // 4. Signature card elevation / sculpted bevel / industrial brackets / graphic ink rim
            DrawLiquidGlassRim(g, theme, faceW, faceH, cr, rimScale, clearOutlineBoost);

            // WCAG >= 4.5:1 adaptive header text/icon ink across Liquid Glass & high-transparency / Frameless styles!
            Color hdrTextColor = theme.TextColor;
            bool hdrDarkShadow = theme.TextShadow;
            bool hdrLightHalo = false;
            if (opticalSurface != null &&
                (theme.StyleKind == CardStyleKind.LiquidGlass ||
                 theme.StyleKind == CardStyleKind.Frameless ||
                 opacityPct <= 55))
            {
                Rectangle hdrScreen = new Rectangle(cardBounds.X + hdrRect.X, cardBounds.Y + hdrRect.Y, hdrRect.Width, hdrRect.Height);
                hdrTextColor = LiquidGlassOpticalEngine.ResolveGlassReadableTextColor(
                    opticalSurface, hdrScreen, theme, opacityPct, true, out hdrDarkShadow, out hdrLightHalo);
            }
            FenceTheme hdrIconTheme = (hdrTextColor == theme.TextColor && hdrDarkShadow == theme.TextShadow)
                ? theme
                : new FenceTheme
                {
                    Id = theme.Id,
                    Name = theme.Name,
                    StyleKind = theme.StyleKind,
                    CornerRadiusDip = theme.CornerRadiusDip,
                    BodyGlaze = theme.BodyGlaze,
                    HeaderGlaze = theme.HeaderGlaze,
                    TopCaustic = theme.TopCaustic,
                    BottomBounce = theme.BottomBounce,
                    RimTopLeft = theme.RimTopLeft,
                    RimMid = theme.RimMid,
                    RimBottomRight = theme.RimBottomRight,
                    DividerColor = theme.DividerColor,
                    TextColor = hdrTextColor,
                    TextShadow = hdrDarkShadow,
                    AccentColor = theme.AccentColor,
                    IsLightMenu = theme.IsLightMenu
                };

            // 5. Minimalist card type header icon (adapts smoothly even on double-flush 3x3 ~75px narrow cards)
            bool ultraCompactHdr = faceW < (int)Math.Round(110 * DpiScale);
            bool compactHdr = !ultraCompactHdr && faceW < (int)Math.Round(136 * DpiScale);
            int iconSz = ultraCompactHdr
                ? Math.Max(10, (int)Math.Round(11.5f * DpiScale))
                : (int)Math.Round(14 * DpiScale);
            int iconX = ultraCompactHdr
                ? Math.Max(4, (int)Math.Round(5 * DpiScale))
                : (compactHdr ? Math.Max(5, (int)Math.Round(7 * DpiScale)) : (int)Math.Round(14 * DpiScale));
            int iconY = (hh - iconSz) / 2;
            if (Config.IsWidgetCard)
                DesktopWidgetRenderer.DrawCardHeaderIcon(g, Config.CardKind, new Rectangle(iconX, iconY, iconSz, iconSz), hdrIconTheme, DpiScale);
            else
                DrawZoneGridIcon(g, new Rectangle(iconX, iconY, iconSz, iconSz), hdrIconTheme);

            // 6. Title text (guard narrow 1-col double-flush frames so text stays legible & never overlaps menu dots;
            // hide static title while inline rename pill is active so old text never peeks behind rounded corners)
            int titleGap = ultraCompactHdr
                ? Math.Max(2, (int)Math.Round(3 * DpiScale))
                : (int)Math.Round((compactHdr ? 5 : 9) * DpiScale);
            int textX = iconX + iconSz + titleGap;
            Rectangle menuRect = GetMenuButtonRect(faceW);
            int availTitleW = menuRect.Left - textX - (ultraCompactHdr ? 2 : 4);
            bool hidingForRename = _isHeaderRenaming && _renamePopup != null && !_renamePopup.IsDisposed;
            if (availTitleW >= 8 && !hidingForRename)
            {
                Rectangle titleRect = new Rectangle(textX, 0, availTitleW, hh);
                string title = string.IsNullOrEmpty(Config.Title) ? "未命名分区" : Config.Title;
                Font useTitleFont = _titleFont;
                Font compactTitleFont = null;
                if (ultraCompactHdr)
                {
                    compactTitleFont = new Font("Microsoft YaHei UI", Math.Max(10f, 11.5f * DpiScale), FontStyle.Regular, GraphicsUnit.Pixel);
                    useTitleFont = compactTitleFont;
                }
                try
                {
                    using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic)
                    {
                        Trimming = StringTrimming.EllipsisCharacter,
                        FormatFlags = StringFormatFlags.NoWrap,
                        LineAlignment = StringAlignment.Center
                    })
                    {
                        if (hdrDarkShadow)
                        {
                            using (Brush sb = new SolidBrush(Color.FromArgb(148, 0, 0, 0)))
                                g.DrawString(title, useTitleFont, sb, new Rectangle(titleRect.X, titleRect.Y + 1, titleRect.Width, titleRect.Height), sf);
                        }
                        else if (hdrLightHalo || opacityPct <= 15)
                        {
                            int haloA = hdrLightHalo ? 132 : (int)Math.Round((15 - opacityPct) / 15.0 * 145.0);
                            if (haloA > 8)
                            {
                                using (Brush hb = new SolidBrush(Color.FromArgb(haloA, 255, 255, 255)))
                                    g.DrawString(title, useTitleFont, hb, new Rectangle(titleRect.X, titleRect.Y + 1, titleRect.Width, titleRect.Height), sf);
                            }
                        }
                        using (Brush tb = new SolidBrush(hdrTextColor))
                            g.DrawString(title, useTitleFont, tb, titleRect, sf);
                    }
                }
                finally
                {
                    if (compactTitleFont != null) compactTitleFont.Dispose();
                }
            }

            // 7. Floating Liquid Glass capsule button with sub-pixel centered pill bloom + rock-solid stationary 3 dots
            //    Strictly clipped inside fullSurfPath ∩ hdrBandRect so hover glow/bloom can NEVER bleed outside the card!
            bool isLiquidCard = theme.StyleKind == CardStyleKind.LiquidGlass;
            float cx = menuRect.Left + menuRect.Width / 2f;
            float cy = menuRect.Top + menuRect.Height / 2f;
            double pillScale = isLiquidCard ? Math.Max(0.88, Math.Min(1.16, _menuPillScale)) : 1.0;
            GraphicsState menuClipSt = g.Save();
            if (theme.StyleKind != CardStyleKind.Frameless)
            {
                g.SetClip(fullSurfPath, CombineMode.Intersect);
                g.SetClip(hdrBandRect, CombineMode.Intersect);
            }
            if (isLiquidCard && (_hoverMenuBtn || Math.Abs(pillScale - 1.0) > 0.008))
            {
                float swF = Math.Max(14f, (float)(menuRect.Width * pillScale));
                float shF = Math.Max(14f, (float)(menuRect.Height * pillScale));
                RectangleF pillR = new RectangleF(cx - swF * 0.5f, cy - shF * 0.5f, swF, shF);
                float vis = _hoverMenuBtn ? 1.0f : Math.Max(0f, Math.Min(1f, (float)(Math.Abs(pillScale - 1.0) / 0.06)));
                using (GraphicsPath mp = CreateCapsulePathF(pillR))
                {
                    int fillA = Math.Max(1, (int)Math.Round((hdrDarkShadow ? 58 : 112) * vis));
                    using (Brush hb = new SolidBrush(Color.FromArgb(fillA, 255, 255, 255)))
                        g.FillPath(hb, mp);
                    int rimA1 = Math.Max(1, (int)Math.Round((hdrDarkShadow ? 205 : 235) * vis));
                    int rimA2 = Math.Max(0, (int)Math.Round(24 * vis));
                    using (LinearGradientBrush capRim = new LinearGradientBrush(
                        pillR,
                        Color.FromArgb(rimA1, 255, 255, 255),
                        Color.FromArgb(rimA2, 220, 238, 255),
                        42f))
                    using (Pen cp = new Pen(capRim, 1f))
                        g.DrawPath(cp, mp);
                }
            }
            else if (_hoverMenuBtn)
            {
                using (GraphicsPath mp = CreateRoundRectPath(menuRect, Math.Max(5, (int)((ultraCompactHdr ? 5 : 7) * DpiScale))))
                using (Brush hb = new SolidBrush(Color.FromArgb(hdrDarkShadow ? 48 : 26, hdrDarkShadow ? Color.White : Color.Black)))
                    g.FillPath(hb, mp);
            }

            // Keep the 3 dots strictly fixed in place (exact constant center, radius & spacing — zero hover jitter!)
            float dotR = ultraCompactHdr ? Math.Max(1.0f, 1.05f * DpiScale) : Math.Max(1.15f, 1.25f * DpiScale);
            float dotGap = (ultraCompactHdr ? 3.1f : 4.4f) * DpiScale;
            using (Brush db = new SolidBrush(Color.FromArgb(_hoverMenuBtn ? 255 : 220, hdrTextColor)))
            {
                for (int i = -1; i <= 1; i++)
                {
                    float dx = cx + i * dotGap - dotR;
                    g.FillEllipse(db, dx, cy - dotR, dotR * 2, dotR * 2);
                }
            }
            g.Restore(menuClipSt);
            } // end using (fullSurfPath)
        }

        private static GraphicsPath CreateCapsulePathF(RectangleF r)
        {
            var path = new GraphicsPath();
            float d = Math.Min(r.Width, r.Height);
            if (d <= 1f) { path.AddRectangle(r); return path; }
            if (r.Height > r.Width + 0.01f)
            {
                // Vertical capsule (top semicircle + bottom semicircle)
                path.AddArc(r.X, r.Y, d, d, 180f, 180f);
                path.AddArc(r.X, r.Bottom - d, d, d, 0f, 180f);
            }
            else
            {
                // Horizontal capsule (left semicircle + right semicircle)
                path.AddArc(r.X, r.Y, d, d, 90f, 180f);
                path.AddArc(r.Right - d, r.Y, d, d, 270f, 180f);
            }
            path.CloseFigure();
            return path;
        }

        private void DrawLiquidGlassRim(Graphics g, FenceTheme theme, int w, int h, int cr, double rimScale = 1.0, double clearOutlineBoost = 0.0)
        {
            Rectangle outerR = new Rectangle(0, 0, w - 1, h - 1);
            if (outerR.Width <= 4 || outerR.Height <= 4) return;

            Rectangle rimR = new Rectangle(1, 1, w - 3, h - 3);
            if (_isDragOverlapping)
            {
                using (GraphicsPath rimPath = CreateRoundRectPath(rimR, Math.Max(4, cr - 1)))
                using (Pen warnPen = new Pen(Color.FromArgb(235, 255, 162, 92), Math.Max(2.0f, 2.2f * DpiScale)))
                    g.DrawPath(warnPen, rimPath);
                return;
            }

            if (rimScale <= 0.01 && clearOutlineBoost <= 0.01) return;
            Func<Color, Color> sc = c => Color.FromArgb(Math.Max(0, Math.Min(255, (int)Math.Round(c.A * rimScale))), c.R, c.G, c.B);
            // At ultra-high transparency (80%..100%), blend in a refined dual-tone contrast hairline
            // (soft dark outer contact stroke + subtle luminous inner stroke) so card boundaries stay
            // crisp and unmistakable over BOTH light and dark desktop wallpapers!
            int minDarkEdgeA = (int)Math.Round(54 * clearOutlineBoost);
            int minLightRimA = (int)Math.Round(122 * clearOutlineBoost);

            // Frameless style: no outer frame — just a refined glowing accent hairline beneath header
            if (theme.StyleKind == CardStyleKind.Frameless)
                return;

            // Win11 Mica & Win11 Acrylic: authentic Fluent 2 ControlElevationBorder (soft ambient shadow + directional 1px card stroke)
            if (theme.StyleKind == CardStyleKind.Win11Mica || theme.StyleKind == CardStyleKind.Win11Acrylic)
            {
                int darkA = Math.Max((int)Math.Round((theme.IsLightMenu ? 24 : 62) * rimScale), minDarkEdgeA);
                using (GraphicsPath shadowPath = CreateRoundRectPath(outerR, cr))
                using (Pen softEdge = new Pen(Color.FromArgb(darkA, 0, 0, 0), 1f))
                    g.DrawPath(softEdge, shadowPath);
                Color topStroke = Color.FromArgb(
                    Math.Max((int)Math.Round((theme.IsLightMenu ? 205 : 64) * rimScale), minLightRimA),
                    255, 255, 255);
                Color midRaw = sc(theme.RimMid);
                Color midStroke = clearOutlineBoost > 0.0
                    ? Color.FromArgb(Math.Max(midRaw.A, (int)Math.Round(96 * clearOutlineBoost)), 255, 255, 255)
                    : midRaw;
                Color botRaw = sc(theme.IsLightMenu
                    ? Color.FromArgb(32, 0, 0, 0)
                    : Color.FromArgb(30, 255, 255, 255));
                Color botStroke = clearOutlineBoost > 0.0
                    ? Color.FromArgb(Math.Max(botRaw.A, (int)Math.Round(84 * clearOutlineBoost)), 255, 255, 255)
                    : botRaw;
                using (GraphicsPath rimPath = CreateRoundRectPath(rimR, Math.Max(1, cr - 1)))
                using (LinearGradientBrush elevGrad = new LinearGradientBrush(rimR, topStroke, botStroke, 90f))
                {
                    elevGrad.InterpolationColors = new ColorBlend(3)
                    {
                        Colors = new[] { topStroke, midStroke, botStroke },
                        Positions = new[] { 0.0f, 0.18f, 1.0f }
                    };
                    using (Pen elevPen = new Pen(elevGrad, Math.Max(1.0f, 1.05f * DpiScale)))
                        g.DrawPath(elevPen, rimPath);
                }
                return;
            }

            // Skeuomorphic & Neumorphism physical cards: tactile 3D sculpted double-bevel / extruded Soft UI / walnut rim
            if (theme.StyleKind == CardStyleKind.Skeuomorphic)
            {
                if (theme.Id == "skeuo_neumorph" || theme.Id == "skeuo_neumorph_dark")
                {
                    bool darkNeu = theme.Id == "skeuo_neumorph_dark";
                    // Soft sculpted extruded dual-light rim (luminous top-left + deep ambient shadow bottom-right)
                    using (GraphicsPath outerP = CreateRoundRectPath(outerR, cr))
                    using (LinearGradientBrush outG = new LinearGradientBrush(
                        outerR,
                        sc(darkNeu ? Color.FromArgb(92, 120, 128, 146) : Color.FromArgb(145, 255, 255, 255)),
                        Color.FromArgb(Math.Max((int)Math.Round((darkNeu ? 210 : 140) * rimScale), minDarkEdgeA), darkNeu ? 12 : 140, darkNeu ? 14 : 152, darkNeu ? 18 : 174),
                        45f))
                    using (Pen outPen = new Pen(outG, Math.Max(1.2f, 1.25f * DpiScale)))
                        g.DrawPath(outPen, outerP);

                    using (GraphicsPath innerP = CreateRoundRectPath(rimR, Math.Max(2, cr - 1)))
                    using (LinearGradientBrush inG = new LinearGradientBrush(
                        rimR,
                        Color.FromArgb(Math.Max((int)Math.Round((darkNeu ? 108 : 245) * rimScale), minLightRimA), darkNeu ? 115 : 255, darkNeu ? 122 : 255, darkNeu ? 138 : 255),
                        sc(darkNeu ? Color.FromArgb(185, 20, 22, 28) : Color.FromArgb(165, 168, 178, 198)),
                        45f))
                    using (Pen inPen = new Pen(inG, Math.Max(2.0f, 2.2f * DpiScale)))
                        g.DrawPath(inPen, innerP);
                    return;
                }

                // Classic Brushed Linen-Metal & Walnut Leather: crisp dark physical casing + directional 3D inner bevel
                Color outerCasing = theme.Id == "skeuo_walnut"
                    ? Color.FromArgb(Math.Max((int)Math.Round(210 * rimScale), minDarkEdgeA), 46, 30, 20)
                    : Color.FromArgb(Math.Max((int)Math.Round(145 * rimScale), minDarkEdgeA), 96, 102, 114);
                using (GraphicsPath outerP = CreateRoundRectPath(outerR, cr))
                using (Pen outerPen = new Pen(outerCasing, Math.Max(1.1f, 1.15f * DpiScale)))
                    g.DrawPath(outerPen, outerP);

                using (GraphicsPath innerP = CreateRoundRectPath(rimR, Math.Max(2, cr - 1)))
                using (LinearGradientBrush bevG = new LinearGradientBrush(
                    rimR,
                    Color.FromArgb(Math.Max((int)Math.Round(theme.RimTopLeft.A * rimScale), minLightRimA), theme.RimTopLeft.R, theme.RimTopLeft.G, theme.RimTopLeft.B),
                    sc(theme.RimBottomRight),
                    48f))
                using (Pen bevPen = new Pen(bevG, Math.Max(1.35f, 1.5f * DpiScale)))
                    g.DrawPath(bevPen, innerP);
                return;
            }

            // Sharp Industrial (2 DIP crisp corners): architectural CAD L-brackets or Swiss Bauhaus graphite frame
            if (theme.StyleKind == CardStyleKind.SharpIndustrial)
            {
                Color baseStroke = theme.Id == "sharp_blueprint"
                    ? Color.FromArgb(Math.Max((int)Math.Round(theme.RimTopLeft.A * rimScale), minLightRimA), theme.RimTopLeft.R, theme.RimTopLeft.G, theme.RimTopLeft.B)
                    : Color.FromArgb(Math.Max((int)Math.Round(theme.RimTopLeft.A * rimScale), minDarkEdgeA), theme.RimTopLeft.R, theme.RimTopLeft.G, theme.RimTopLeft.B);
                using (GraphicsPath sharpP = CreateRoundRectPath(outerR, cr))
                using (Pen sharpPen = new Pen(baseStroke, Math.Max(1.1f, 1.2f * DpiScale)))
                    g.DrawPath(sharpPen, sharpP);

                if (theme.Id == "sharp_blueprint")
                {
                    // Four precision architectural L-corner brackets in accent color
                    int arm = Math.Min(Math.Max(8, (int)Math.Round(10 * DpiScale)), Math.Min(w / 4, h / 4));
                    using (Pen bp = new Pen(Color.FromArgb(Math.Min(255, (int)Math.Round(240 * rimScale)), theme.AccentColor), Math.Max(1.7f, 1.9f * DpiScale)))
                    {
                        g.DrawLines(bp, new[] { new Point(0, arm), new Point(0, 0), new Point(arm, 0) });
                        g.DrawLines(bp, new[] { new Point(w - 1 - arm, 0), new Point(w - 1, 0), new Point(w - 1, arm) });
                        g.DrawLines(bp, new[] { new Point(0, h - 1 - arm), new Point(0, h - 1), new Point(arm, h - 1) });
                        g.DrawLines(bp, new[] { new Point(w - 1 - arm, h - 1), new Point(w - 1, h - 1), new Point(w - 1, h - 1 - arm) });
                    }
                }
                return;
            }

            // Neo-Brutalism (6 DIP bold graphic ink frame): crisp thick border matching the offset drop shadow
            if (theme.StyleKind == CardStyleKind.NeoBrutalism)
            {
                float inkW = Math.Max(1.8f, 2.0f * DpiScale);
                Color inkCol = Color.FromArgb(Math.Min(255, (int)Math.Round(theme.RimTopLeft.A * rimScale)), theme.RimTopLeft.R, theme.RimTopLeft.G, theme.RimTopLeft.B);
                Rectangle inkR = new Rectangle(1, 1, Math.Max(4, w - 3), Math.Max(4, h - 3));
                using (GraphicsPath inkP = CreateRoundRectPath(inkR, Math.Max(2, cr - 1)))
                using (Pen inkPen = new Pen(inkCol, inkW))
                    g.DrawPath(inkPen, inkP);
                return;
            }

            // Minimal Matte / Warm Paper: clean architectural 1px border (no exaggerated glass glare)
            if (theme.StyleKind != CardStyleKind.LiquidGlass)
            {
                int darkA = Math.Max((int)Math.Round((theme.IsLightMenu ? 28 : 54) * rimScale), minDarkEdgeA);
                using (GraphicsPath shadowPath = CreateRoundRectPath(outerR, cr))
                using (Pen softEdge = new Pen(Color.FromArgb(darkA, 0, 0, 0), 1f))
                    g.DrawPath(softEdge, shadowPath);
                Color flatBase = sc(theme.RimTopLeft);
                Color flatStroke = clearOutlineBoost > 0.0
                    ? Color.FromArgb(Math.Max(flatBase.A, minLightRimA), 255, 255, 255)
                    : flatBase;
                using (GraphicsPath rimPath = CreateRoundRectPath(rimR, Math.Max(1, cr - 1)))
                using (Pen flatPen = new Pen(flatStroke, Math.Max(1.0f, 1.05f * DpiScale)))
                    g.DrawPath(flatPen, rimPath);
                return;
            }

            // Authentic Apple iOS 26 Liquid Glass wafer-thin dual-corner Fresnel specular rim:
            // 1. Ultra-delicate outer floating contact hairline (never a heavy dark border; boosts cleanly at 80%..100% transparency)
            int glassDarkA = Math.Max((int)Math.Round((theme.IsLightMenu ? 14 : 32) * rimScale), minDarkEdgeA);
            using (GraphicsPath shadowPath = CreateRoundRectPath(outerR, cr))
            using (Pen darkEdge = new Pen(Color.FromArgb(glassDarkA, 0, 0, 0), 1f))
                g.DrawPath(darkEdge, shadowPath);

            // 2. Iconic Apple 135° / 315° dual-opposing-corner Fresnel specular hairline (wafer-thin 1.0px):
            //    Crisp primary catch-light at Top-Left (pos 0.0), dissolving into ultra-sheer glass at
            //    Top-Right & Bottom-Left flanks (pos ~0.30..0.66), rising to a refined secondary reflection at Bottom-Right (pos 1.0).
            float strokeW = Math.Max(1.0f, 1.05f * DpiScale);
            Color rimTL = Color.FromArgb(Math.Max((int)Math.Round(sc(theme.RimTopLeft).A * 0.94), minLightRimA), theme.RimTopLeft.R, theme.RimTopLeft.G, theme.RimTopLeft.B);
            Color rimMidC = clearOutlineBoost > 0.0
                ? Color.FromArgb(Math.Max(sc(theme.RimMid).A, (int)Math.Round(96 * clearOutlineBoost)), 255, 255, 255)
                : Color.FromArgb(Math.Max(14, (int)Math.Round(sc(theme.RimMid).A * 0.72)), theme.RimMid.R, theme.RimMid.G, theme.RimMid.B);
            Color rimQuietC = clearOutlineBoost > 0.0
                ? Color.FromArgb(Math.Max(22, (int)Math.Round(84 * clearOutlineBoost)), 255, 255, 255)
                : Color.FromArgb(Math.Max(12, rimMidC.A / 2), rimMidC.R, rimMidC.G, rimMidC.B);
            Color rimBR = clearOutlineBoost > 0.0
                ? Color.FromArgb(Math.Max(sc(theme.RimBottomRight).A, (int)Math.Round(96 * clearOutlineBoost)), 255, 255, 255)
                : Color.FromArgb(Math.Max(16, (int)Math.Round(sc(theme.RimBottomRight).A * 0.82)), theme.RimBottomRight.R, theme.RimBottomRight.G, theme.RimBottomRight.B);
            using (GraphicsPath rimPath = CreateRoundRectPath(rimR, Math.Max(4, cr - 1)))
            using (LinearGradientBrush rimGrad = new LinearGradientBrush(rimR, rimTL, rimBR, 42f))
            {
                rimGrad.InterpolationColors = new ColorBlend(4)
                {
                    Colors = new[]
                    {
                        rimTL,
                        rimMidC,
                        rimQuietC,
                        rimBR
                    },
                    Positions = new[] { 0.0f, 0.24f, 0.64f, 1.0f }
                };
                using (Pen rimPen = new Pen(rimGrad, strokeW))
                    g.DrawPath(rimPen, rimPath);

                // Pointer-tracking specular hot-spot along the top rim when hovering a Liquid Glass card:
                // strictly clipped inside the outer card silhouette and smoothly attenuated near far corners
                // so hovering the right-side "..." menu button NEVER spills highlight outside the card!
                if (_hoverSheenAlpha > 0.03 && w > 36)
                {
                    float edgeMargin = Math.Max(14f * DpiScale, cr * 0.65f);
                    float distFromEdge = Math.Min((float)_hoverSheenX, Math.Max(0f, (w - 1) - (float)_hoverSheenX));
                    float cornerAtten = Math.Max(0.20f, Math.Min(1.0f, distFromEdge / Math.Max(1f, edgeMargin)));
                    float spotW = Math.Max(56f * DpiScale, Math.Min(130f * DpiScale, w * 0.40f));
                    float spotLeft = Math.Max(0.5f, (float)_hoverSheenX - spotW * 0.5f);
                    float spotRight = Math.Min(w - 1.5f, (float)_hoverSheenX + spotW * 0.5f);
                    if (spotRight > spotLeft + 4f)
                    {
                        RectangleF spotR = new RectangleF(spotLeft, 0.5f, spotRight - spotLeft, Math.Max(16f, cr * 1.35f));
                        using (GraphicsPath innerCardClip = AppleCornerGeometry.CreateContinuousRoundRectPathF(
                            new RectangleF(0.5f, 0.5f, Math.Max(4f, w - 2f), Math.Max(4f, h - 2f)), Math.Max(1f, cr - 0.5f)))
                        {
                            GraphicsState rimSt = g.Save();
                            g.SetClip(innerCardClip, CombineMode.Intersect);
                            g.SetClip(spotR, CombineMode.Intersect);
                            using (LinearGradientBrush hotGrad = new LinearGradientBrush(
                                new RectangleF((float)_hoverSheenX - spotW * 0.5f, 0f, spotW, 4f),
                                Color.FromArgb(0, 255, 255, 255),
                                Color.FromArgb(0, 255, 255, 255),
                                0f))
                            {
                                int hotA = Math.Min(255, (int)Math.Round(175 * _hoverSheenAlpha * cornerAtten));
                                hotGrad.InterpolationColors = new ColorBlend(3)
                                {
                                    Colors = new[] { Color.FromArgb(0, 255, 255, 255), Color.FromArgb(hotA, 255, 255, 255), Color.FromArgb(0, 255, 255, 255) },
                                    Positions = new[] { 0.0f, 0.5f, 1.0f }
                                };
                                using (Pen hotPen = new Pen(hotGrad, Math.Max(1.0f, 1.15f * DpiScale)))
                                    g.DrawPath(hotPen, rimPath);
                            }
                            g.Restore(rimSt);
                        }
                    }
                }
            }
        }

        private static GraphicsPath CreateTopRoundedPath(Rectangle r, int radius)
        {
            return AppleCornerGeometry.CreateContinuousTopRoundedPath(r, radius);
        }

        internal static GraphicsPath CreateBottomRoundedPath(Rectangle r, int radius)
        {
            return AppleCornerGeometry.CreateContinuousBottomRoundedPath(r, radius);
        }

        public static GraphicsPath CreateRoundRectPath(Rectangle r, int radius)
        {
            return AppleCornerGeometry.CreateContinuousRoundRectPath(r, radius);
        }

        private static void DrawZoneGridIcon(Graphics g, Rectangle r, FenceTheme theme)
        {
            int gap = Math.Max(2, r.Width / 6);
            int cell = Math.Max(3, (r.Width - gap) / 2);
            int rad = Math.Max(1, cell / 3);

            Rectangle[] cells = new[]
            {
                new Rectangle(r.X, r.Y, cell, cell),
                new Rectangle(r.X + cell + gap, r.Y, cell, cell),
                new Rectangle(r.X, r.Y + cell + gap, cell, cell),
                new Rectangle(r.X + cell + gap, r.Y + cell + gap, cell, cell)
            };

            if (theme.TextShadow)
            {
                using (Brush sb = new SolidBrush(Color.FromArgb(115, 0, 0, 0)))
                {
                    foreach (var c in cells)
                    {
                        using (GraphicsPath sp = CreateRoundRectPath(new Rectangle(c.X, c.Y + 1, c.Width, c.Height), rad))
                            g.FillPath(sb, sp);
                    }
                }
            }

            Color primary = Color.FromArgb(235, theme.TextColor);
            Color secondary = Color.FromArgb(160, theme.TextColor);
            using (Brush b1 = new SolidBrush(primary))
            using (Brush b2 = new SolidBrush(secondary))
            {
                for (int i = 0; i < 4; i++)
                {
                    using (GraphicsPath p = CreateRoundRectPath(cells[i], rad))
                        g.FillPath((i == 0 || i == 3) ? b1 : b2, p);
                }
            }
        }

        private Rectangle GetMenuButtonRect()
        {
            int faceW = Width;
            if (FenceTheme.Resolve(Config).StyleKind == CardStyleKind.NeoBrutalism)
                faceW = Math.Max(8, Width - Math.Max(3, (int)Math.Round(3 * DpiScale)));
            return GetMenuButtonRect(faceW);
        }

        private Rectangle GetMenuButtonRect(int width)
        {
            bool ultraCompact = width < (int)Math.Round(110 * DpiScale);
            bool isLiquid = FenceTheme.Resolve(Config).StyleKind == CardStyleKind.LiquidGlass;
            int padR = ultraCompact
                ? Math.Max(2, (int)Math.Round(3 * DpiScale))
                : (width < (int)Math.Round(136 * DpiScale)
                    ? Math.Max(4, (int)Math.Round(5 * DpiScale))
                    : (int)Math.Round((isLiquid ? 11 : 8) * DpiScale));
            int btnSz = ultraCompact
                ? Math.Min((int)Math.Round(20 * DpiScale), Math.Max(16, width / 4))
                : Math.Min((int)Math.Round(28 * DpiScale), Math.Max(18, width / 3));
            return new Rectangle(width - btnSz - padR, (HeaderHeight - btnSz) / 2, btnSz, btnSz);
        }

        private ResizeEdge HitTestResizeEdge(Point pt)
        {
            if (_manager.Config.Locked) return ResizeEdge.None;

            int bt = RegionBorderThickness + 3;
            int cg = CornerGrab;

            bool left = pt.X <= bt;
            bool right = pt.X >= Width - bt;
            bool top = pt.Y <= bt;
            bool bottom = pt.Y >= Height - bt;

            bool nearLeft = pt.X <= cg;
            bool nearRight = pt.X >= Width - cg;
            bool nearTop = pt.Y <= cg;
            bool nearBottom = pt.Y >= Height - cg;

            if ((top && nearLeft) || (left && nearTop)) return ResizeEdge.TopLeft;
            if ((top && nearRight) || (right && nearTop)) return ResizeEdge.TopRight;
            if ((bottom && nearLeft) || (left && nearBottom)) return ResizeEdge.BottomLeft;
            if ((bottom && nearRight) || (right && nearBottom)) return ResizeEdge.BottomRight;
            if (left) return ResizeEdge.Left;
            if (right) return ResizeEdge.Right;
            if (top) return ResizeEdge.Top;
            if (bottom) return ResizeEdge.Bottom;
            return ResizeEdge.None;
        }

        private static Cursor EdgeToCursor(ResizeEdge edge)
        {
            switch (edge)
            {
                case ResizeEdge.Left:
                case ResizeEdge.Right: return Cursors.SizeWE;
                case ResizeEdge.Top:
                case ResizeEdge.Bottom: return Cursors.SizeNS;
                case ResizeEdge.TopLeft:
                case ResizeEdge.BottomRight: return Cursors.SizeNWSE;
                case ResizeEdge.TopRight:
                case ResizeEdge.BottomLeft: return Cursors.SizeNESW;
                default: return Cursors.Default;
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if ((e.Button != MouseButtons.Left && e.Button != MouseButtons.Right) || !_manager.PrepareFenceInteraction())
                return;

            if (e.Button == MouseButtons.Right)
            {
                ShowContextMenu(e.Location);
                return;
            }
            if (e.Button != MouseButtons.Left) return;

            // Ignore double-click's 2nd MouseDown so OnMouseDoubleClick opens inline rename cleanly
            // without triggering capture, icon parking, or snap toggling.
            if (e.Clicks >= 2) return;

            if (GetMenuButtonRect().Contains(e.Location))
            {
                if (FenceTheme.Resolve(Config).StyleKind == CardStyleKind.LiquidGlass)
                {
                    // Tactile iOS jelly squish on press -> elastic spring rebound!
                    _menuPillScale = 0.89;
                    _menuPillVel = 0.0;
                    _menuPillTargetScale = 1.0;
                    EnsureHoverFxRunning();
                    RedrawLayeredSurface();
                }
                if (_activeContextMenu != null && !_activeContextMenu.IsDisposed && _activeContextMenu.Visible)
                {
                    _activeContextMenu.Close(ToolStripDropDownCloseReason.AppClicked);
                    return;
                }
                if (_lastMenuClosedTickMs != int.MinValue &&
                    unchecked(Environment.TickCount - _lastMenuClosedTickMs) < 180)
                {
                    return;
                }
                ShowContextMenu(new Point(GetMenuButtonRect().Left, GetMenuButtonRect().Bottom + 2));
                return;
            }

            ResizeEdge edge = HitTestResizeEdge(e.Location);
            if (edge != ResizeEdge.None)
            {
                CloseRenamePopup();
                StopAnimTimer();
                ClearDragPreWarm();
                _pendingResizeEdge = edge;
                _resizeStartMouse = Cursor.Position;
                Capture = true;
                return;
            }

            if (Config.IsWidgetCard && e.Y > HeaderHeight)
            {
                CloseRenamePopup();
                DesktopWidgetRenderer.HandleClick(this, _manager, _widgetState, e.Location, false);
                return;
            }

            if (e.Y <= HeaderHeight && !_manager.Config.Locked)
            {
                CloseRenamePopup();
                StopAnimTimer();
                if (_hoverWarmTimer.Enabled) _hoverWarmTimer.Stop();
                _dragPerfWatch.Restart();
                _perfHadPreWarmAtDown = HasFreshPreWarmForCurrentBounds();
                _perfDidDownPreWarm = false;
                _perfLoggedFirstStep = false;
                _dragPending = true;
                _dragStartMouse = Cursor.Position;
                Capture = true;
                // Never block OnMouseDown with synchronous GetAllIcons or PrintWindow!
                // On real Explorer (out-of-process), kick off a non-blocking background capture if not already warm.
                if (Config.MemberIconIds.Count > 0 && !_perfHadPreWarmAtDown &&
                    _manager.IsOutOfProcessDesktopHost() && !_asyncCaptureInFlight &&
                    _manager.SessionElapsedMs >= _hoverWarmCooldownUntilMs)
                {
                    _perfDidDownPreWarm = StartPreWarmCapture(false, null, Rectangle.Empty, 0);
                }
                _perfDownMs = _dragPerfWatch.Elapsed.TotalMilliseconds;
            }
        }

        private bool StartActualResize(ResizeEdge edge)
        {
            _pendingResizeEdge = ResizeEdge.None;
            StopHoverFx(true);
            _backdropCoreScreenRect = Rectangle.Empty;
            if (!_manager.PrepareFenceInteraction())
            {
                if (IsHandleCreated && Capture) Capture = false;
                return false;
            }
            _resizeStartCol = Config.OuterCol;
            _resizeStartRow = Config.OuterRow;
            _resizeStartCols = Config.OuterCols;
            _resizeStartRows = Config.OuterRows;
            _resizeStepCol = 0;
            _resizeStepRow = 0;
            var members = CaptureMembers(false, out _resizeMetrics);
            if (members == null)
            {
                if (IsHandleCreated && Capture) Capture = false;
                return false;
            }
            _resizeEdge = edge;
            _resizeWorkAreas = MonitorGrid.GetAreas(_resizeMetrics);
            _resizeWorkArea = MonitorGrid.BestArea(_resizeWorkAreas,
                new Point(_resizeStartCol, _resizeStartRow), new Size(_resizeStartCols, _resizeStartRows), _resizeMetrics);
            _resizeTracks = new List<ResizeMemberTrack>(members.Count);
            foreach (var ic in members)
            {
                _resizeTracks.Add(new ResizeMemberTrack
                {
                    Index = ic.Index,
                    Identity = ic.Identity,
                    Col = ic.GridCol(_resizeMetrics),
                    Row = ic.GridRow(_resizeMetrics),
                    StartClientPos = ic.ClientPosition,
                    CurrentClientPos = ic.ClientPosition,
                    AnimTargetClientPos = ic.ClientPosition,
                    CurX = ic.ClientPosition.X,
                    CurY = ic.ClientPosition.Y,
                    VelX = 0,
                    VelY = 0,
                    EverMoved = false
                });
            }
            CaptureOrFinish();
            return _resizeEdge != ResizeEdge.None;
        }

        private bool StartActualDrag()
        {
            _dragPending = false;
            StopHoverFx(true);
            _backdropCoreScreenRect = Rectangle.Empty;
            _perfSinceDownToStartMs = _dragPerfWatch.Elapsed.TotalMilliseconds;
            if (!_manager.PrepareFenceInteraction())
            {
                if (IsHandleCreated && Capture) Capture = false;
                return false;
            }
            _isDragOverlapping = false;
            _dragReleasePending = false;
            _dragRelocated = false;
            _lastDragCandidate = null;
            _dragStartBounds = Bounds;
            _dragStartOuterCol = Config.OuterCol;
            _dragStartOuterRow = Config.OuterRow;
            _dragStepCol = 0;
            _dragStepRow = 0;
            _dragSessionSeq++;
            bool trustedWarm = _dragPreWarm != null &&
                _dragPreWarm.FenceBounds == Bounds &&
                _dragPreWarm.HostGeneration == _manager.CurrentHostGeneration &&
                (_manager.SessionElapsedMs - _dragPreWarm.CapturedAtMs) <= 1500;
            double tBegin = _dragPerfWatch.Elapsed.TotalMilliseconds;
            _capturedMembers = CaptureMembers(true, trustedWarm, out _dragMetrics);
            _perfBeginDragMs = _dragPerfWatch.Elapsed.TotalMilliseconds - tBegin;
            if (_capturedMembers == null)
            {
                if (IsHandleCreated && Capture) Capture = false;
                return false;
            }

            _isDragging = true;
            _dragStartLeftPad = (_dragMetrics.OriginX + (_dragStartOuterCol + 1) * _dragMetrics.CellWidth) - _dragStartBounds.X;
            _curDragIconOffsetX = 0.0;
            _velDragIconOffsetX = 0.0;
            _targetDragIconOffsetX = 0.0;
            if (_dragWorkAreas == null || _dragWorkAreas.Length == 0)
                _dragWorkAreas = MonitorGrid.GetAreas(_dragMetrics);
            EnterRigidDragSurface();
            _perfStartEndMs = _dragPerfWatch.Elapsed.TotalMilliseconds;
            CaptureOrFinish();
            return _isDragging;
        }

        private List<DesktopIconInfo> CaptureMembers(bool dragging, out DesktopGridMetrics metrics)
        {
            return CaptureMembers(dragging, false, out metrics);
        }

        private List<DesktopIconInfo> CaptureMembers(bool dragging, bool trustedRecentPreWarm, out DesktopGridMetrics metrics)
        {
            _startingInteraction = true;
            _releasedDuringStart = false;
            try
            {
                return dragging ? _manager.BeginFenceDrag(this, trustedRecentPreWarm, out metrics) : _manager.BeginFenceResize(this, out metrics);
            }
            finally { _startingInteraction = false; }
        }

        private void CaptureOrFinish()
        {
            if (_releasedDuringStart)
                SettleInteraction(_manager.CanCommitToCurrentDesktop(), false);
            else
                Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            if (_dragPending)
            {
                Point cur = Cursor.Position;
                if (Math.Abs(cur.X - _dragStartMouse.X) >= 2 || Math.Abs(cur.Y - _dragStartMouse.Y) >= 2)
                {
                    if (StartActualDrag())
                        MoveDragTo(Cursor.Position);
                }
                return;
            }

            if (_isDragging)
            {
                MoveDragTo(Cursor.Position);
                return;
            }

            if (_pendingResizeEdge != ResizeEdge.None)
            {
                Point cur = Cursor.Position;
                if (Math.Abs(cur.X - _resizeStartMouse.X) < 4 && Math.Abs(cur.Y - _resizeStartMouse.Y) < 4)
                    return;
                if (!StartActualResize(_pendingResizeEdge))
                    return;
            }

            if (_resizeEdge != ResizeEdge.None)
            {
                Point cur = Cursor.Position;
                int cw = Math.Max(1, _resizeMetrics.CellWidth);
                int ch = Math.Max(1, _resizeMetrics.CellHeight);
                // Responsive 0.22-cell first-step breakout + positive Schmitt-trigger hysteresis
                // (matches fence dragging feel instead of waiting 50% of a cell!).
                _resizeStepCol = ComputeGridStep(cur.X - _resizeStartMouse.X, cw, _resizeStepCol);
                _resizeStepRow = ComputeGridStep(cur.Y - _resizeStartMouse.Y, ch, _resizeStepRow);
                int dCol = _resizeStepCol;
                int dRow = _resizeStepRow;

                if (_resizeWorkArea.IsEmpty) return;

                bool moveRight = _resizeEdge == ResizeEdge.Right || _resizeEdge == ResizeEdge.TopRight || _resizeEdge == ResizeEdge.BottomRight;
                bool moveBottom = _resizeEdge == ResizeEdge.Bottom || _resizeEdge == ResizeEdge.BottomLeft || _resizeEdge == ResizeEdge.BottomRight;
                bool moveLeft = _resizeEdge == ResizeEdge.Left || _resizeEdge == ResizeEdge.TopLeft || _resizeEdge == ResizeEdge.BottomLeft;
                bool moveTop = _resizeEdge == ResizeEdge.Top || _resizeEdge == ResizeEdge.TopLeft || _resizeEdge == ResizeEdge.TopRight;

                // Compute live minimum grid size taking into account BOTH structural grid floor AND
                // real pixel width when flush-squeezed on left/right sides by neighboring cards/edges!
                bool curCompactL = false, curCompactR = false;
                if (Config.IsWidgetCard && _manager != null)
                {
                    _manager.GetAdaptiveHorizontalCompact(
                        Config.Id, Config.OuterCol, Config.OuterRow, Config.OuterCols, Config.OuterRows,
                        _resizeMetrics, out curCompactL, out curCompactR);
                }
                Size effMin = Config.IsWidgetCard
                    ? CardKinds.GetEffectiveMinGridSize(Config.CardKind, _resizeMetrics, DpiScale, curCompactL, curCompactR)
                    : new Size(Config.MinOuterCols, Config.MinOuterRows);
                int minCols = effMin.Width;
                int minRows = effMin.Height;
                var start = new Rectangle(_resizeStartCol, _resizeStartRow, _resizeStartCols, _resizeStartRows);
                Rectangle candidate = MonitorGrid.Resize(start, _resizeWorkArea, dCol, dRow, moveLeft, moveTop, moveRight, moveBottom, _resizeWorkAreas, minCols, minRows);
                int candCol = candidate.X;
                int candRow = candidate.Y;
                int candCols = candidate.Width;
                int candRows = candidate.Height;

                // Pixel-exact candidate guard: re-evaluates adaptive flush edges at the CANDIDATE geometry
                // so shrinking into a double-flush squeeze can NEVER drop a widget below its readable pixel floor.
                Size minDip = Config.IsWidgetCard ? CardKinds.GetMinPixelSizeDip(Config.CardKind) : Size.Empty;
                Func<int, int, int, int, bool> meetsWidgetMinBounds = (cCol, cRow, cCols, cRows) =>
                {
                    if (!Config.IsWidgetCard || minDip.IsEmpty) return true;
                    bool cL = false, cR = false;
                    if (_manager != null)
                        _manager.GetAdaptiveHorizontalCompact(Config.Id, cCol, cRow, cCols, cRows, _resizeMetrics, out cL, out cR);
                    Size reqGrid = CardKinds.GetEffectiveMinGridSize(Config.CardKind, _resizeMetrics, DpiScale, cL, cR);
                    if (cCols < reqGrid.Width && cCols < Config.OuterCols) return false;
                    if (cRows < reqGrid.Height && cRows < Config.OuterRows) return false;
                    int dummyHh;
                    Rectangle pxBounds = ComputeGridBounds(cCol, cRow, cCols, cRows, _resizeMetrics, DpiScale, null, out dummyHh, cL, cR);
                    int reqPxW = (int)Math.Round(minDip.Width * DpiScale);
                    int reqPxH = (int)Math.Round(minDip.Height * DpiScale);
                    if (pxBounds.Width < reqPxW && cCols < Config.OuterCols) return false;
                    if (pxBounds.Height < reqPxH && cRows < Config.OuterRows) return false;
                    return true;
                };

                // Prevent resizing into any other zone, protect member capacity, and enforce widget min size.
                // Test the combined diagonal candidate FIRST so reshaping wide-short <-> narrow-tall succeeds smoothly.
                int memberCount = _resizeTracks != null ? _resizeTracks.Count : 0;
                int newCol = Config.OuterCol;
                int newCols = Config.OuterCols;
                int newRow = Config.OuterRow;
                int newRows = Config.OuterRows;

                bool jointValid = candCols >= minCols && candRows >= minRows &&
                    meetsWidgetMinBounds(candCol, candRow, candCols, candRows) &&
                    (candCols - 2) * (candRows - 2) >= memberCount &&
                    !_manager.WouldOverlapAnyOtherFence(Config.Id, candCol, candRow, candCols, candRows, _resizeMetrics, DpiScale);
                if (jointValid)
                {
                    newCol = candCol;
                    newRow = candRow;
                    newCols = candCols;
                    newRows = candRows;
                }
                else
                {
                    if (candCol != Config.OuterCol || candCols != Config.OuterCols)
                    {
                        int step = candCols > Config.OuterCols ? -1 : 1;
                        int tryCols = candCols;
                        int rightEdge = _resizeStartCol + _resizeStartCols;
                        while (true)
                        {
                            int tryCol = moveLeft ? (rightEdge - tryCols) : candCol;
                            bool fitsMembers = tryCols >= minCols &&
                                meetsWidgetMinBounds(tryCol, newRow, tryCols, newRows) &&
                                (tryCols - 2) * (newRows - 2) >= memberCount;
                            if (fitsMembers && !_manager.WouldOverlapAnyOtherFence(Config.Id, tryCol, newRow, tryCols, newRows, _resizeMetrics, DpiScale))
                            {
                                newCol = tryCol;
                                newCols = tryCols;
                                break;
                            }
                            if (tryCols == Config.OuterCols) break;
                            tryCols += step;
                        }
                    }

                    if (candRow != Config.OuterRow || candRows != Config.OuterRows)
                    {
                        int step = candRows > Config.OuterRows ? -1 : 1;
                        int tryRows = candRows;
                        int bottomEdge = _resizeStartRow + _resizeStartRows;
                        while (true)
                        {
                            int tryRow = moveTop ? (bottomEdge - tryRows) : candRow;
                            bool fitsMembers = tryRows >= minRows &&
                                meetsWidgetMinBounds(newCol, tryRow, newCols, tryRows) &&
                                (newCols - 2) * (tryRows - 2) >= memberCount;
                            if (fitsMembers && !_manager.WouldOverlapAnyOtherFence(Config.Id, newCol, tryRow, newCols, tryRows, _resizeMetrics, DpiScale))
                            {
                                newRow = tryRow;
                                newRows = tryRows;
                                break;
                            }
                            if (tryRows == Config.OuterRows) break;
                            tryRows += step;
                        }
                    }
                }

                if (newCol != Config.OuterCol || newRow != Config.OuterRow || newCols != Config.OuterCols || newRows != Config.OuterRows)
                {
                    Config.OuterCol = newCol;
                    Config.OuterRow = newRow;
                    Config.OuterCols = newCols;
                    Config.OuterRows = newRows;

                    bool anyDisplaced = PlanResizeMemberTargets();
                    AnimateToBounds(ComputeGridBounds(_resizeMetrics), anyDisplaced);
                    _manager.SyncAllFenceAdaptiveBounds(_resizeMetrics, true, Config.Id);
                }
                else
                {
                    PumpAnimationIfDue();
                    _manager.PumpActiveSiblingAnimations(Config.Id);
                }
                return;
            }

            bool hm = GetMenuButtonRect().Contains(e.Location);
            bool isLiquid = FenceTheme.Resolve(Config).StyleKind == CardStyleKind.LiquidGlass;
            if (isLiquid)
            {
                bool inHdr = e.Y <= HeaderHeight;
                if (inHdr)
                {
                    if (!_hoverHeaderActive)
                        _hoverSheenX = e.X;
                    _hoverHeaderActive = true;
                    _hoverSheenTargetX = e.X;
                    EnsureHoverFxRunning();
                }
                else if (_hoverHeaderActive)
                {
                    _hoverHeaderActive = false;
                    EnsureHoverFxRunning();
                }
            }
            if (hm != _hoverMenuBtn)
            {
                _hoverMenuBtn = hm;
                if (isLiquid)
                {
                    _menuPillTargetScale = hm ? 1.06 : 1.0;
                    EnsureHoverFxRunning();
                }
                RedrawLayeredSurface();
            }

            ResizeEdge hoverEdge = HitTestResizeEdge(e.Location);
            if (hoverEdge != ResizeEdge.None)
            {
                if (_hoverWarmTimer.Enabled) _hoverWarmTimer.Stop();
                if (_widgetState.HoverAction != null)
                {
                    _widgetState.HoverAction = null;
                    _widgetState.HoverTargetId = null;
                    RedrawLayeredSurface();
                }
                Cursor = EdgeToCursor(hoverEdge);
            }
            else if (hm)
            {
                if (_hoverWarmTimer.Enabled) _hoverWarmTimer.Stop();
                if (_widgetState.HoverAction != null)
                {
                    _widgetState.HoverAction = null;
                    _widgetState.HoverTargetId = null;
                    RedrawLayeredSurface();
                }
                Cursor = Cursors.Hand;
            }
            else if (Config.IsWidgetCard && e.Y > HeaderHeight)
            {
                if (_hoverWarmTimer.Enabled) _hoverWarmTimer.Stop();
                var hit = _widgetState.HitTest(e.Location);
                string nextAct = hit != null ? hit.Action : null;
                string nextId = hit != null ? hit.TargetId : null;
                if (!string.Equals(nextAct, _widgetState.HoverAction, StringComparison.Ordinal) ||
                    !string.Equals(nextId, _widgetState.HoverTargetId, StringComparison.Ordinal))
                {
                    _widgetState.HoverAction = nextAct;
                    _widgetState.HoverTargetId = nextId;
                    RedrawLayeredSurface();
                }
                Cursor = hit != null ? Cursors.Hand : Cursors.Default;
            }
            else
            {
                if (_widgetState.HoverAction != null)
                {
                    _widgetState.HoverAction = null;
                    _widgetState.HoverTargetId = null;
                    RedrawLayeredSurface();
                }
                Cursor = Cursors.Default;
                if (e.Y <= HeaderHeight && !Config.IsWidgetCard)
                    ScheduleHoverPreWarm();
                else if (_hoverWarmTimer.Enabled)
                    _hoverWarmTimer.Stop();
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (Config.IsWidgetCard && !_isDragging && _resizeEdge == ResizeEdge.None)
                DesktopWidgetRenderer.HandleWheel(this, _widgetState, e.Delta);
        }

        private void MoveDragTo(Point cursor)
        {
            if (!_isDragging) return;
            int cw = _dragMetrics.CellWidth, ch = _dragMetrics.CellHeight;
            if (cw <= 0 || ch <= 0) return;

            int dx = cursor.X - _dragStartMouse.X;
            int dy = cursor.Y - _dragStartMouse.Y;

            // Strict desktop grid stepping with responsive initial breakout (0.22 cell) and
            // guaranteed 0.12-cell positive Schmitt-trigger hysteresis at EVERY boundary:
            // feels immediate on the first pull while remaining mathematically impossible to oscillate.
            _dragStepCol = ComputeGridStep(dx, cw, _dragStepCol);
            _dragStepRow = ComputeGridStep(dy, ch, _dragStepRow);
            var desired = new Point(_dragStartOuterCol + _dragStepCol, _dragStartOuterRow + _dragStepRow);
            var size = new Size(Config.OuterCols, Config.OuterRows);
            Rectangle area = MonitorGrid.BestArea(_dragWorkAreas, desired, size, _dragMetrics);
            Rectangle fenceArea = MonitorGrid.FenceOuterBounds(area, _dragWorkAreas);
            if (fenceArea.Width < size.Width || fenceArea.Height < size.Height) return;
            Point target = MonitorGrid.ClampOrigin(area, desired, size, _dragWorkAreas);
            if (_lastDragCandidate == target)
            {
                PumpAnimationIfDue();
                _manager.PumpActiveSiblingAnimations(Config.Id);
                _manager.PumpLiveDragOutsiderAnimation();
                return;
            }
            _lastDragCandidate = target;

            Config.OuterCol = target.X;
            Config.OuterRow = target.Y;

            bool overlapping = _manager.WouldOverlapAnyOtherFence(
                Config.Id, target.X, target.Y, size.Width, size.Height, _dragMetrics, DpiScale);
            if (overlapping != _isDragOverlapping)
            {
                _isDragOverlapping = overlapping;
                RedrawLayeredSurface();
            }
            double tAnim = _dragPerfWatch.Elapsed.TotalMilliseconds;
            Rectangle targetBounds = ComputeGridBounds(_dragMetrics);
            int targetLeftPad = (_dragMetrics.OriginX + (Config.OuterCol + 1) * _dragMetrics.CellWidth) - targetBounds.X;
            _targetDragIconOffsetX = targetLeftPad - _dragStartLeftPad;
            AnimateToBounds(targetBounds);
            _manager.SyncAllFenceAdaptiveBounds(_dragMetrics, true, Config.Id);
            // Real-time live outsider icon evasion & automatic return-to-home while holding the dragged card!
            _manager.UpdateLiveDragOutsiders(this, _capturedMembers, target.X, target.Y, _dragWorkAreas, _dragMetrics, true);
            if (!_perfLoggedFirstStep && (target.X != _dragStartOuterCol || target.Y != _dragStartOuterRow))
            {
                _perfLoggedFirstStep = true;
                _perfFirstStepSinceDownMs = tAnim;
                _perfFirstStepSinceStartMs = tAnim - _perfStartEndMs;
                _perfFirstStepDx = dx;
                _perfFirstStepDy = dy;
                _perfFirstStepAnimMs = _dragPerfWatch.Elapsed.TotalMilliseconds - tAnim;
            }
        }

        private static double RightStepThreshold(int step)
        {
            if (step == 0) return 0.22;
            if (step == 1) return 1.38;
            if (step >= 2) return step + 0.54;
            if (step == -1) return -0.10;
            if (step == -2) return -1.26;
            return step + 0.58;
        }

        private static double LeftStepThreshold(int step)
        {
            return -RightStepThreshold(-step);
        }

        internal static int ComputeGridStep(int deltaPx, int cellPx, int currentStep)
        {
            double cells = deltaPx / (double)cellPx;
            while (cells >= RightStepThreshold(currentStep))
                currentStep++;
            while (cells <= LeftStepThreshold(currentStep))
                currentStep--;
            return currentStep;
        }

        private bool PlanResizeMemberTargets()
        {
            if (_resizeTracks == null || _resizeTracks.Count == 0) return false;

            var occupied = new HashSet<long>();
            Func<int, int, long> keyOf = (c, r) => (((long)c) << 32) | (uint)r;

            var displaced = new List<ResizeMemberTrack>();
            foreach (var tr in _resizeTracks)
            {
                if (Config.IsInInnerRect(tr.Col, tr.Row))
                    occupied.Add(keyOf(tr.Col, tr.Row));
                else
                    displaced.Add(tr);
            }

            bool movedAny = false;
            foreach (var tr in displaced)
            {
                int bestCol = tr.Col;
                int bestRow = tr.Row;
                int bestDist = int.MaxValue;

                for (int r = Config.OuterRow + 1; r < Config.OuterRow + Config.OuterRows - 1; r++)
                {
                    for (int c = Config.OuterCol + 1; c < Config.OuterCol + Config.OuterCols - 1; c++)
                    {
                        if (!occupied.Contains(keyOf(c, r)))
                        {
                            int dist = Math.Abs(c - tr.Col) + Math.Abs(r - tr.Row);
                            if (dist < bestDist)
                            {
                                bestDist = dist;
                                bestCol = c;
                                bestRow = r;
                            }
                        }
                    }
                }

                if (bestDist < int.MaxValue)
                {
                    int dx = (bestCol - tr.Col) * _resizeMetrics.CellWidth;
                    int dy = (bestRow - tr.Row) * _resizeMetrics.CellHeight;
                    tr.Col = bestCol;
                    tr.Row = bestRow;
                    tr.AnimTargetClientPos = new Point(tr.AnimTargetClientPos.X + dx, tr.AnimTargetClientPos.Y + dy);
                    occupied.Add(keyOf(bestCol, bestRow));
                    movedAny = true;
                }
            }
            return movedAny;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            if (_dragPending || _pendingResizeEdge != ResizeEdge.None)
            {
                _dragPending = false;
                _pendingResizeEdge = ResizeEdge.None;
                if (IsHandleCreated && Capture) Capture = false;
                return;
            }
            if (_startingInteraction)
            {
                _releasedDuringStart = true;
                return;
            }
            if (_isDragging)
            {
                if (Capture) MoveDragTo(Cursor.Position);
                PrepareRigidDragRelease();
                AnimateToBounds(_animTargetBounds);
            }
            else if (_resizeEdge != ResizeEdge.None)
            {
                PrepareResizeRelease();
                AnimateToBounds(_animTargetBounds);
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture)
            {
                if (_dragPending || _pendingResizeEdge != ResizeEdge.None)
                {
                    _dragPending = false;
                    _pendingResizeEdge = ResizeEdge.None;
                    return;
                }
                if (_isDragging || _resizeEdge != ResizeEdge.None)
                    SettleInteraction(_manager.CanCommitToCurrentDesktop(), true);
            }
        }

        internal void RecoverMissedMouseUp()
        {
            if (_dragPending || _pendingResizeEdge != ResizeEdge.None)
            {
                if (!Capture || (Control.MouseButtons & MouseButtons.Left) == 0)
                {
                    _dragPending = false;
                    _pendingResizeEdge = ResizeEdge.None;
                    if (IsHandleCreated && Capture) Capture = false;
                }
                return;
            }
            if ((_isDragging || _resizeEdge != ResizeEdge.None) &&
                (!Capture || (Control.MouseButtons & MouseButtons.Left) == 0))
                SettleInteraction(_manager.CanCommitToCurrentDesktop(), true);
        }

        private void PrepareResizeRelease()
        {
            _resizeEdge = ResizeEdge.None;
            _releasePending = true;
            if (IsHandleCreated && Capture) Capture = false;
            _animTargetBounds = ComputeGridBounds(_resizeMetrics);
        }

        private void PrepareRigidDragRelease()
        {
            _isDragging = false;
            _dragReleasePending = true;
            if (IsHandleCreated && Capture) Capture = false;
            bool wasOverlapping = _isDragOverlapping;
            if (_isDragOverlapping)
            {
                _isDragOverlapping = false;
                RedrawLayeredSurface();
            }

            bool foundSpot;
            Rectangle[] areas = _dragWorkAreas != null && _dragWorkAreas.Length > 0
                ? _dragWorkAreas
                : MonitorGrid.GetAreas(_dragMetrics);
            Point resolved = FenceManager.FindNearestNonOverlappingOrigin(
                _manager.Config.Fences,
                Config.Id,
                Config.OuterCol, Config.OuterRow,
                Config.OuterCols, Config.OuterRows,
                _dragStartOuterCol, _dragStartOuterRow,
                areas, _dragMetrics, DpiScale,
                out foundSpot);

            Config.OuterCol = foundSpot ? resolved.X : _dragStartOuterCol;
            Config.OuterRow = foundSpot ? resolved.Y : _dragStartOuterRow;
            _animTargetBounds = ComputeGridBounds(_dragMetrics);
            int releaseLeftPad = (_dragMetrics.OriginX + (Config.OuterCol + 1) * _dragMetrics.CellWidth) - _animTargetBounds.X;
            _targetDragIconOffsetX = releaseLeftPad - _dragStartLeftPad;
            _dragRelocated = wasOverlapping || Bounds != _animTargetBounds;
            _manager.SyncAllFenceAdaptiveBounds(_dragMetrics, true, Config.Id);
            _manager.UpdateLiveDragOutsiders(this, _capturedMembers, Config.OuterCol, Config.OuterRow, areas, _dragMetrics, true);
        }

        internal void SettleInteraction(bool applyIconPositions, bool enforce)
        {
            if (_completingInteraction) return;
            _dragPending = false;
            _pendingResizeEdge = ResizeEdge.None;
            if (_isDragging || _dragReleasePending)
            {
                if (_isDragging)
                {
                    if (applyIconPositions)
                    {
                        PrepareRigidDragRelease();
                    }
                    else
                    {
                        _isDragging = false;
                        if (IsHandleCreated && Capture) Capture = false;
                        Config.OuterCol = _dragStartOuterCol;
                        Config.OuterRow = _dragStartOuterRow;
                        _animTargetBounds = ComputeGridBounds(_dragMetrics);
                    }
                }
                CompleteRigidDrag(applyIconPositions, enforce, false);
                return;
            }
            if (!_releasePending)
            {
                if (_resizeEdge == ResizeEdge.None)
                {
                    if (_animTimer != null && _animTimer.Enabled && !_animTargetBounds.IsEmpty)
                    {
                        StopAnimTimer();
                        if (!Disposing && !IsDisposed)
                        {
                            bool keepWingForMask = !_backdropCoreScreenRect.IsEmpty &&
                                _manager != null &&
                                (_manager.HasAnyOldSlotMaskOverlapping(Config.Id, _animTargetBounds) ||
                                 _manager.HasAnyActivelyDraggingOrResizingSibling(Config.Id));
                            if (keepWingForMask)
                            {
                                if (_desktopVisible)
                                    RedrawLayeredSurfaceAt(_animTargetBounds, false);
                                else
                                    Bounds = _animTargetBounds;
                            }
                            else
                            {
                                _backdropCoreScreenRect = Rectangle.Empty;
                                if (Bounds != _animTargetBounds)
                                    Bounds = _animTargetBounds;
                                if (_desktopVisible)
                                {
                                    SyncBackdrop();
                                    RedrawLayeredSurface();
                                }
                            }
                        }
                    }
                    else if (!_backdropCoreScreenRect.IsEmpty &&
                             (_manager == null ||
                              (!_manager.HasAnyOldSlotMaskOverlapping(Config.Id, Bounds) &&
                               !_manager.HasAnyActivelyDraggingOrResizingSibling(Config.Id))))
                    {
                        ExitBackdropWingModeAndSync();
                    }
                    return;
                }
                PrepareResizeRelease();
            }
            CompleteResize(applyIconPositions, enforce, false);
        }

        private void CompleteRigidDrag(bool applyIconPositions, bool enforce, bool animateNeighbors = true)
        {
            if (_completingInteraction) return;
            _completingInteraction = true;
            _dragReleasePending = false;
            _isDragging = false;
            StopAnimTimer();

            var captured = _capturedMembers;
            Rectangle oldBounds = _dragStartBounds;
            bool relocated = _dragRelocated;
            Rectangle[] workAreas = _dragWorkAreas;
            _capturedMembers = null;
            _dragStartBounds = Rectangle.Empty;
            _dragRelocated = false;
            _lastDragCandidate = null;
            _dragWorkAreas = null;
            _dragSessionSeq++;
            bool moved = Config.OuterCol != _dragStartOuterCol || Config.OuterRow != _dragStartOuterRow;

            try
            {
                if (!applyIconPositions)
                {
                    Config.OuterCol = _dragStartOuterCol;
                    Config.OuterRow = _dragStartOuterRow;
                    moved = false;
                }

                if (_dragDpiChanged && IsHandleCreated && !Disposing && _manager.CanCommitToCurrentDesktop())
                {
                    UpdateDpiScale();
                    _animTargetBounds = ComputeGridBounds(_dragMetrics);
                }
                _dragDpiChanged = false;

                if (!Disposing && !IsDisposed && Bounds != _animTargetBounds)
                {
                    bool sizeChanged = Bounds.Width != _animTargetBounds.Width || Bounds.Height != _animTargetBounds.Height;
                    if (sizeChanged || (_isDragSurfaceActive && GetOpticalSurface(_animTargetBounds) != null))
                        RedrawLayeredSurfaceAt(_animTargetBounds, false);
                    else
                        Bounds = _animTargetBounds;
                    if (!_oldSlotMaskActive) SyncBackdrop();
                }

                // After an overlap recovery / spring glide, let DWM latch the final stopped glass
                // position for 1 vsync BEFORE touching SysListView32 so Explorer's desktop thread
                // is completely settled when icons move.
                if (relocated && !Disposing && !IsDisposed && _isDragSurfaceActive && _dragNativeIconsLayer != null)
                {
                    try { NativeMethods.DwmFlush(); } catch { }
                }

                // Zero-flash DWM-synchronized handoff: move icons ONCE directly from old cells -> target cells!
                bool snapRestored = false;
                if (moved && _manager.CanCommitToCurrentDesktop())
                {
                    bool committed = _manager.CommitRigidDragDrop(
                        this, captured, _dragMetrics, workAreas,
                        _dragStartOuterCol, _dragStartOuterRow,
                        Config.OuterCol, Config.OuterRow,
                        applyIconPositions && enforce,
                        oldBounds,
                        out snapRestored);
                    if (!committed)
                    {
                        Config.OuterCol = _dragStartOuterCol;
                        Config.OuterRow = _dragStartOuterRow;
                        moved = false;
                        _animTargetBounds = ComputeGridBounds(_dragMetrics);
                        if (!Disposing && !IsDisposed && Bounds != _animTargetBounds)
                        {
                            Bounds = _animTargetBounds;
                            if (!_oldSlotMaskActive) SyncBackdrop();
                        }
                    }
                }
                else
                {
                    // Card returned to start or drag was cancelled: cleanly restore any live-evicted outsiders to Home!
                    _manager.RollbackLiveDragOutsiders(applyIconPositions && animateNeighbors);
                }

                // 2. Wait for DWM to ingest & present Explorer's synchronously painted frame when icons moved
                //    (so old cells are already empty wallpaper and new cells already show the crisp real icons!).
                if (!Disposing && !IsDisposed && _isDragSurfaceActive && _dragNativeIconsLayer != null && moved)
                {
                    int minFlushes = (relocated || snapRestored) ? 4 : 2;
                    int minMs = (relocated || snapRestored) ? 64 : 32;
                    var handoffWatch = Stopwatch.StartNew();
                    try
                    {
                        int flushes = 0;
                        while (flushes < minFlushes || handoffWatch.ElapsedMilliseconds < minMs)
                        {
                            if (NativeMethods.DwmFlush() != 0) break;
                            flushes++;
                            if (flushes >= 24) break;
                        }
                    }
                    catch { }
                }

                // 3. Atomically restore FenceBackdropForm underneath, clear drag overlay back to Alpha==0,
                //    and hide OldSlotMaskForm!
                _isDragOverlapping = false;
                ExitRigidDragSurface();
                if (!Disposing && !IsDisposed)
                {
                    Rectangle postDropTarget = ComputeGridBounds(_dragMetrics);
                    if (Bounds != postDropTarget)
                    {
                        if (animateNeighbors && applyIconPositions)
                            AnimateToBounds(postDropTarget);
                        else
                        {
                            Bounds = postDropTarget;
                            if (_desktopVisible) { RedrawLayeredSurface(); SyncBackdrop(); }
                        }
                    }
                }
                _manager.SyncAllFenceAdaptiveBounds(_dragMetrics, animateNeighbors && applyIconPositions, Config.Id);
                if (_dragPerfWatch.IsRunning)
                {
                    _dragPerfWatch.Stop();
                    WriteDragPerfLog(captured != null ? captured.Count : 0, moved);
                }
            }
            finally
            {
                try { _manager.EndFenceMutation(this, false, moved); }
                finally { _completingInteraction = false; }
                if (!Disposing && !IsDisposed)
                    SchedulePostDropPreWarm();
            }
        }

        private void CompleteResize(bool applyIconPositions, bool enforce, bool animateNeighbors = true)
        {
            if (_completingInteraction) return;
            _completingInteraction = true;
            _releasePending = false;
            StopAnimTimer();
            try
            {
                if (applyIconPositions)
                {
                    if (!Disposing && !IsDisposed && Bounds != _animTargetBounds)
                    {
                        Bounds = _animTargetBounds;
                        SyncBackdrop();
                        RedrawLayeredSurface();
                    }
                    CommitResizeTracksFinal(true);
                }
                else
                {
                    Config.OuterCol = _resizeStartCol;
                    Config.OuterRow = _resizeStartRow;
                    Config.OuterCols = _resizeStartCols;
                    Config.OuterRows = _resizeStartRows;
                    CommitResizeTracksFinal(false);
                }
                if (_manager != null)
                    _manager.ClearSiblingOldSlotGlassBridges(Config.Id);
                _manager.SyncAllFenceAdaptiveBounds(_resizeMetrics, animateNeighbors && applyIconPositions, Config.Id);
            }
            finally
            {
                _resizeTracks = null;
                try { _manager.EndFenceMutation(this, enforce); }
                finally { _completingInteraction = false; }
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            ClearDragPreWarm();
            bool needRedraw = false;
            bool isLiquid = FenceTheme.Resolve(Config).StyleKind == CardStyleKind.LiquidGlass;
            if (_hoverHeaderActive)
            {
                _hoverHeaderActive = false;
                if (isLiquid) EnsureHoverFxRunning();
            }
            if (_hoverMenuBtn)
            {
                _hoverMenuBtn = false;
                if (isLiquid)
                {
                    _menuPillTargetScale = 1.0;
                    EnsureHoverFxRunning();
                }
                needRedraw = true;
            }
            if (_widgetState.HoverAction != null)
            {
                _widgetState.HoverAction = null;
                _widgetState.HoverTargetId = null;
                needRedraw = true;
            }
            if (needRedraw) RedrawLayeredSurface();
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left) return;
            if (e.Y <= HeaderHeight && !GetMenuButtonRect().Contains(e.Location))
            {
                ClearDragPreWarm();
                BeginInlineRename();
            }
            else if (Config.IsWidgetCard && e.Y > HeaderHeight && HitTestResizeEdge(e.Location) == ResizeEdge.None)
            {
                DesktopWidgetRenderer.HandleClick(this, _manager, _widgetState, e.Location, true);
            }
        }

        public void BeginInlineRename()
        {
            ClearDragPreWarm();
            if (!_manager.PrepareFenceInteraction()) return;
            if (_renamePopup != null) return;
            FenceTheme theme = FenceTheme.Resolve(Config);

            // Align the rounded input pill seamlessly with the header title text & menu button
            bool ultraCompactHdr = Width < (int)Math.Round(110 * DpiScale);
            bool compactHdr = !ultraCompactHdr && Width < (int)Math.Round(136 * DpiScale);
            int iconSz = ultraCompactHdr ? Math.Max(10, (int)Math.Round(11.5f * DpiScale)) : (int)Math.Round(14 * DpiScale);
            int iconX = ultraCompactHdr
                ? Math.Max(4, (int)Math.Round(5 * DpiScale))
                : (compactHdr ? Math.Max(5, (int)Math.Round(7 * DpiScale)) : (int)Math.Round(14 * DpiScale));
            int textX = iconX + iconSz + (ultraCompactHdr ? Math.Max(2, (int)Math.Round(3 * DpiScale)) : (int)Math.Round((compactHdr ? 5 : 9) * DpiScale));
            int padInsideX = Math.Max(8, (int)Math.Round(9 * DpiScale));
            int minLeft = iconX + iconSz + Math.Max(3, (int)Math.Round(4 * DpiScale));
            int pillLeft = Math.Max(minLeft, textX - padInsideX);
            int pillRight = GetMenuButtonRect().Left - Math.Max(4, (int)Math.Round(5 * DpiScale));
            int pillW = Math.Max((int)Math.Round(108 * DpiScale), pillRight - pillLeft);
            int maxPillH = Math.Max(22, HeaderHeight - Math.Max(6, (int)Math.Round(6 * DpiScale)));
            int pillH = InlineTextPopupForm.ComputeSingleLinePillHeight(_titleFont, DpiScale, maxPillH);
            int pillTop = (HeaderHeight - pillH) / 2;
            Rectangle pillBounds = new Rectangle(Location.X + pillLeft, Location.Y + pillTop, pillW, pillH);
            try
            {
                Rectangle work = Screen.FromPoint(new Point(Location.X + Width / 2, Location.Y + HeaderHeight / 2)).WorkingArea;
                if (work.Width > 0 && work.Height > 0)
                {
                    int cw = Math.Min(pillBounds.Width, Math.Max(80, work.Width - 12));
                    int cx = Math.Max(work.Left + 4, Math.Min(work.Right - cw - 4, pillBounds.X));
                    int cy = Math.Max(work.Top + 4, Math.Min(work.Bottom - pillBounds.Height - 4, pillBounds.Y));
                    pillBounds = new Rectangle(cx, cy, cw, pillBounds.Height);
                }
            }
            catch { }

            var popup = new InlineTextPopupForm(
                pillBounds,
                Config.Title,
                _titleFont,
                theme,
                DpiScale,
                multiline: false);
            TextBox box = popup.InputBox;

            bool committed = false;
            Action<bool> finish = save =>
            {
                if (committed) return;
                committed = true;
                if (save)
                {
                    string val = box.Text.Trim();
                    if (!string.IsNullOrEmpty(val))
                    {
                        Config.Title = val;
                        _manager.SaveConfig();
                    }
                }
                _isHeaderRenaming = false;
                if (_renamePopup == popup) _renamePopup = null;
                try { popup.Close(); popup.Dispose(); } catch { }
                RedrawLayeredSurface();
                SendToDesktopBottom();
            };

            box.KeyDown += (s, ev) =>
            {
                if (ev.KeyCode == Keys.Enter) { ev.SuppressKeyPress = true; finish(true); }
                else if (ev.KeyCode == Keys.Escape) { ev.SuppressKeyPress = true; finish(false); }
            };
            popup.Deactivate += (s, ev) => finish(true);

            _renamePopup = popup;
            _isHeaderRenaming = true;
            RedrawLayeredSurface();
            popup.Show();
            popup.Activate();
            box.Focus();
            box.SelectAll();
        }

        private void ShowContextMenu(Point localPt)
        {
            ClearDragPreWarm();
            FenceTheme theme = FenceTheme.Resolve(Config);
            bool menuLight = theme.IsLightMenu;
            bool isLiquidMenu = theme.StyleKind == CardStyleKind.LiquidGlass;
            var menu = Win11MenuRenderer.CreateWin11Menu(menuLight, theme.AccentColor, DpiScale, false, isLiquidMenu);

            menu.Items.Add(Win11MenuRenderer.CreateMenuItem(Config.IsWidgetCard ? "重命名卡片" : "重命名分区", "\uE8AC", DpiScale, (s, e) => BeginInlineRename()));

            if (Config.IsWidgetCard)
            {
                string kind = CardKinds.Normalize(Config.CardKind);
                if (kind == CardKinds.Todo)
                {
                    var wdata = Config.EnsureWidgetData();
                    int doneCount = 0;
                    for (int i = 0; i < wdata.TodoItems.Count; i++)
                        if (wdata.TodoItems[i].Done) doneCount++;
                    menu.Items.Add(Win11MenuRenderer.CreateMenuItem("新建待办", "\uE710", DpiScale, (s, e) => DesktopWidgetRenderer.OpenTodoEditor(this, _manager, null)));
                    var clearDoneMi = Win11MenuRenderer.CreateMenuItem("清理已完成待办", "\uE74D", DpiScale, (s, e) =>
                    {
                        var data = Config.EnsureWidgetData();
                        if (data.TodoItems.RemoveAll(it => it.Done) > 0)
                        {
                            _manager.SaveConfig();
                            RedrawLayeredSurface();
                        }
                    });
                    clearDoneMi.Enabled = doneCount > 0;
                    if (doneCount > 0) clearDoneMi.HintText = string.Format("{0} 项", doneCount);
                    menu.Items.Add(clearDoneMi);
                }
                else if (kind == CardKinds.Calendar)
                {
                    menu.Items.Add(Win11MenuRenderer.CreateMenuItem("回到今天", "\uE787", DpiScale, (s, e) =>
                    {
                        DateTime t = DateTime.Today;
                        _widgetState.CalendarYear = t.Year;
                        _widgetState.CalendarMonth = t.Month;
                        _widgetState.SelectedDate = t;
                        RedrawLayeredSurface();
                    }));
                    menu.Items.Add(Win11MenuRenderer.CreateMenuItem("编辑日程备注", "\uE70F", DpiScale, (s, e) =>
                        DesktopWidgetRenderer.OpenCalendarNoteEditor(this, _manager, _widgetState, _widgetState.SelectedDate.ToString("yyyy-MM-dd"))));
                }
                else if (kind == CardKinds.Note)
                {
                    string noteTxt = Config.EnsureWidgetData().NoteText;
                    menu.Items.Add(Win11MenuRenderer.CreateMenuItem("编辑便签", "\uE70F", DpiScale, (s, e) => DesktopWidgetRenderer.OpenNoteEditor(this, _manager)));
                    var copyMi = Win11MenuRenderer.CreateMenuItem("复制全部内容", "\uE8C8", DpiScale, (s, e) =>
                    {
                        try
                        {
                            string txt = Config.EnsureWidgetData().NoteText;
                            if (!string.IsNullOrEmpty(txt)) Clipboard.SetText(txt);
                        }
                        catch { }
                    });
                    copyMi.Enabled = !string.IsNullOrWhiteSpace(noteTxt);
                    menu.Items.Add(copyMi);
                }
                else if (kind == CardKinds.Clock)
                {
                    var cdata = Config.EnsureWidgetData();
                    bool isPomo = string.Equals(cdata.ClockMode, "pomodoro", StringComparison.OrdinalIgnoreCase);
                    var modeMi = Win11MenuRenderer.CreateMenuItem("切换时钟 / 番茄钟", "\uE823", DpiScale, (s, e) =>
                    {
                        var data = Config.EnsureWidgetData();
                        data.ClockMode = string.Equals(data.ClockMode, "pomodoro", StringComparison.OrdinalIgnoreCase) ? "clock" : "pomodoro";
                        _widgetState.EnsurePomodoroInitialized(data);
                        _manager.SaveConfig();
                        RedrawLayeredSurface();
                    });
                    modeMi.HintText = isPomo ? "番茄钟" : "时钟";
                    menu.Items.Add(modeMi);
                }
                else if (kind == CardKinds.Countdown)
                {
                    menu.Items.Add(Win11MenuRenderer.CreateMenuItem("新建倒数日", "\uE710", DpiScale, (s, e) => DesktopWidgetRenderer.OpenCountdownEditor(this, _manager, null)));
                }
                else if (kind == CardKinds.SysMon)
                {
                    menu.Items.Add(Win11MenuRenderer.CreateMenuItem("刷新系统状态", "\uE72C", DpiScale, (s, e) =>
                    {
                        SystemTelemetrySampler.Sample(true);
                        RedrawLayeredSurface();
                    }));
                }
            }
            else
            {
                var sortSub = Win11MenuRenderer.CreateMenuItem("整理图标", "\uE8CB", DpiScale);
                if (Config.MemberIconIds == null || Config.MemberIconIds.Count == 0)
                {
                    sortSub.Enabled = false;
                    sortSub.HintText = "空";
                }
                else
                {
                    Win11MenuRenderer.StyleSubMenu(sortSub, menuLight, theme.AccentColor, DpiScale);
                    sortSub.DropDownItems.Add(Win11MenuRenderer.CreateMenuItem("紧凑排列（保持顺序）", "\uE80A", DpiScale, (s, e) => _manager.SortFenceIcons(Config.Id, FenceSortMode.CompactOrder)));
                    sortSub.DropDownItems.Add(Win11MenuRenderer.CreateSeparator(DpiScale));
                    sortSub.DropDownItems.Add(Win11MenuRenderer.CreateMenuItem("按名称排列", "\uE8C1", DpiScale, (s, e) => _manager.SortFenceIcons(Config.Id, FenceSortMode.Name)));
                    sortSub.DropDownItems.Add(Win11MenuRenderer.CreateMenuItem("按类型排列", "\uE8F1", DpiScale, (s, e) => _manager.SortFenceIcons(Config.Id, FenceSortMode.Type)));
                    sortSub.DropDownItems.Add(Win11MenuRenderer.CreateMenuItem("按修改时间排列", "\uE823", DpiScale, (s, e) => _manager.SortFenceIcons(Config.Id, FenceSortMode.ModifiedTime)));
                }
                menu.Items.Add(sortSub);
            }
            menu.Items.Add(Win11MenuRenderer.CreateSeparator(DpiScale));

            string activeThemeId = _manager.GetGlobalThemeId();
            menu.Items.Add(Win11MenuRenderer.CreateStyleSubMenu(
                activeThemeId,
                menuLight,
                theme.AccentColor,
                DpiScale,
                tid => _manager.ApplyThemeToAll(tid)));

            var accentSub = Win11MenuRenderer.CreateMenuItem("主题强调色", "\uE790", DpiScale);
            Win11MenuRenderer.StyleSubMenu(accentSub, menuLight, theme.AccentColor, DpiScale, true, isLiquidMenu);
            string curAccentNorm = _manager.GetGlobalAccentSetting();
            foreach (var preset in FenceTheme.AccentPresetList)
            {
                string val = preset.Value;
                Color swatch = preset.Swatch.IsEmpty ? NativeMethods.GetSystemAccentColor() : preset.Swatch;
                var mi = Win11MenuRenderer.CreateMenuItem(preset.Name, null, DpiScale, (s, e) =>
                {
                    _manager.ApplyAccentColorToAll(val);
                });
                mi.SwatchColor = swatch;
                mi.IsRadioItem = true;
                mi.Checked = string.Equals(curAccentNorm, val, StringComparison.OrdinalIgnoreCase);
                accentSub.DropDownItems.Add(mi);
            }
            accentSub.DropDownItems.Add(Win11MenuRenderer.CreateSeparator(DpiScale));
            accentSub.DropDownItems.Add(Win11MenuRenderer.CreateMenuItem("自定义颜色…", "\uEF3C", DpiScale, (s, e) => PickCustomAccentColor()));
            menu.Items.Add(accentSub);

            bool opacityChanged = false;
            OpacitySliderMenuHost opacityHost;
            var opacitySub = Win11MenuRenderer.CreateOpacitySubMenu(
                _manager.GetGlobalTransparencyPercent(Config),
                menuLight,
                theme.AccentColor,
                DpiScale,
                pct =>
                {
                    opacityChanged = true;
                    _manager.ApplyTransparencyPercentToAll(pct, false);
                },
                out opacityHost);
            menu.Items.Add(opacitySub);

            menu.Items.Add(Win11MenuRenderer.CreateSeparator(DpiScale));
            menu.Items.Add(Win11MenuRenderer.CreateMenuItem("新建空白分区", "\uE710", DpiScale, (s, e) => _manager.CreateNewFence()));
            menu.Items.Add(Win11MenuRenderer.CreateMenuItem("框选区域新建", "\uE7A8", DpiScale, (s, e) => _manager.StartRegionDrawNewFence()));
            var widgetSub = Win11MenuRenderer.CreateMenuItem("新建功能卡片", "\uF0E2", DpiScale);
            Win11MenuRenderer.StyleSubMenu(widgetSub, menuLight, theme.AccentColor, DpiScale);
            foreach (var winfo in CardKinds.WidgetCatalog)
            {
                string kind = winfo.Kind;
                widgetSub.DropDownItems.Add(Win11MenuRenderer.CreateMenuItem(winfo.MenuLabel, winfo.FluentGlyph, DpiScale, (s, e) => _manager.CreateWidgetCard(kind)));
            }
            menu.Items.Add(widgetSub);
            menu.Items.Add(Win11MenuRenderer.CreateSeparator(DpiScale));

            var deleteMi = Win11MenuRenderer.CreateMenuItem(
                Config.IsWidgetCard ? "移除此卡片" : "移除此分区",
                "\uE74D", DpiScale, (s, e) => _manager.RequestDeleteFenceFromUi(Config.Id));
            deleteMi.IsDestructive = true;
            menu.Items.Add(deleteMi);

            if (_activeContextMenu != null && !_activeContextMenu.IsDisposed && _activeContextMenu.Visible)
                _activeContextMenu.Close(ToolStripDropDownCloseReason.AppClicked);
            _activeContextMenu = menu;

            menu.Closed += (s, e) =>
            {
                if (ReferenceEquals(_activeContextMenu, menu))
                {
                    _activeContextMenu = null;
                    _lastMenuClosedTickMs = Environment.TickCount;
                }
                if (opacityChanged)
                {
                    opacityChanged = false;
                    _manager.SaveConfig();
                    _manager.RefreshTrayVisualsIfReady();
                }
                if (!IsDisposed && IsHandleCreated)
                    BeginInvoke((Action)(() => { if (!menu.IsDisposed) menu.Dispose(); }));
                else if (!menu.IsDisposed)
                    menu.Dispose();
            };
            // Pre-compute exact unified size BEFORE Show() so WinForms smartly flips menus onto small screens.
            // Show at screen coordinates (NOT owned by MA_NOACTIVATE FenceChromeForm) and promote foreground first
            // so WinForms ModalMenuFilter + Win11AcrylicMenu's outside-click hook dismiss reliably on ANY outside click!
            ((IWin11AcrylicMenu)menu).ApplyUnifiedLayout();
            Point screenPt = PointToScreen(localPt);
            var ensureHandle = menu.Handle;
            NativeMethods.SetForegroundWindow(ensureHandle);
            menu.Show(screenPt);
            if (menu.IsHandleCreated) NativeMethods.SetForegroundWindow(menu.Handle);
        }

        public void PickCustomAccentColor()
        {
            _manager.PickGlobalCustomAccentColor();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed)
            {
                if (_activeContextMenu != null && !_activeContextMenu.IsDisposed)
                {
                    try { _activeContextMenu.Close(); _activeContextMenu.Dispose(); } catch { }
                    _activeContextMenu = null;
                }
                if (_isDragging || _dragReleasePending || _resizeEdge != ResizeEdge.None || _releasePending)
                    SettleInteraction(_manager.CanCommitToCurrentDesktop(), false);
                ClearDragPreWarm();
                DisposeDragVisuals();
                if (_hoverWarmTimer != null)
                {
                    _hoverWarmTimer.Stop();
                    _hoverWarmTimer.Dispose();
                }
                StopHoverFx(true);
                if (_hoverFxTimer != null)
                {
                    _hoverFxTimer.Dispose();
                }
                StopAnimTimer();
                if (_animTimer != null)
                {
                    _animTimer.Dispose();
                }
                if (_renamePopup != null)
                {
                    try { _renamePopup.Close(); _renamePopup.Dispose(); } catch { }
                    _renamePopup = null;
                }
                if (_titleFont != null) _titleFont.Dispose();
                if (_widgetOpticalBmp != null)
                {
                    _widgetOpticalBmp.Dispose();
                    _widgetOpticalBmp = null;
                }
                if (_layeredDib != null)
                {
                    _layeredDib.Dispose();
                    _layeredDib = null;
                }
                if (_oldSlotMask != null && !_oldSlotMask.IsDisposed)
                {
                    _oldSlotMask.HideMask();
                    _oldSlotMask.Close();
                    _oldSlotMask.Dispose();
                    _oldSlotMask = null;
                }
                if (Backdrop != null && !Backdrop.IsDisposed)
                {
                    Backdrop.Close();
                    Backdrop.Dispose();
                }
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Borderless Apple Liquid Glass / Win11 Fluent inline text input pill.
    /// Overrides WM_GETMINMAXINFO (ptMinTrackSize = 1x1) so Windows NEVER inflates
    /// single-line popups to SM_CYMIN (~39-48px), completely eliminating the blank
    /// gray/white strip beneath single-line TextBoxes on High-DPI Windows 11.
    /// </summary>
    /// <summary>
    /// Authentic Windows 11 Fluent 2 inline TextBox popup:
    ///   - 4 DIP ControlCornerRadius (DWMWCP_ROUNDSMALL)
    ///   - Native DWM 1px neutral perimeter stroke (ZERO white outer halo outside the border!)
    ///   - Clean input-active fill + signature 2 DIP bottom accent focus bar (TextControlBorderThemeThicknessFocused)
    /// </summary>
    internal sealed class InlineTextPopupForm : Form
    {
        private readonly Rectangle _requestedBounds;
        private readonly Color _fillColor;
        private readonly Color _accentColor;
        private readonly Color _outerBorderColor;
        private readonly float _dpi;
        private readonly bool _multiline;
        private readonly int _padX;
        private readonly int _padY;
        private bool _dwmRounded;

        public TextBox InputBox { get; private set; }

        public InlineTextPopupForm(
            Rectangle bounds,
            string initialText,
            Font font,
            FenceTheme theme,
            float dpi,
            bool multiline = false,
            bool useSmallRadius = false)
        {
            _requestedBounds = bounds;
            _dpi = Math.Max(1f, dpi);
            _multiline = multiline;
            _padX = Math.Max(8, (int)Math.Round((multiline ? 10 : 8) * _dpi));
            _padY = Math.Max(4, (int)Math.Round((multiline ? 8 : 4) * _dpi));

            bool light = theme != null && theme.IsLightMenu;
            _fillColor = light ? Color.FromArgb(255, 255, 255) : Color.FromArgb(38, 40, 46);
            _accentColor = theme != null ? theme.AccentColor : Color.FromArgb(0, 103, 192);
            _outerBorderColor = light ? Color.FromArgb(204, 208, 214) : Color.FromArgb(78, 82, 92);

            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ControlBox = false;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowIcon = false;
            Text = string.Empty;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            MinimumSize = new Size(1, 1);
            BackColor = _fillColor;
            Padding = Padding.Empty;

            InputBox = new TextBox
            {
                Text = initialText ?? string.Empty,
                Font = font,
                BackColor = _fillColor,
                ForeColor = light ? Color.FromArgb(24, 26, 30) : Color.FromArgb(245, 247, 252),
                BorderStyle = BorderStyle.None,
                Multiline = multiline,
                AcceptsReturn = multiline,
                WordWrap = multiline,
                ScrollBars = multiline ? ScrollBars.Vertical : ScrollBars.None
            };

            Controls.Add(InputBox);
            Bounds = bounds;
            LayoutInputBox();

            MouseDown += (s, ev) =>
            {
                if (InputBox != null && !InputBox.IsDisposed)
                    InputBox.Focus();
            };
        }

        public static int ComputeSingleLinePillHeight(Font font, float dpi, int maxHeight)
        {
            float d = Math.Max(1f, dpi);
            int textH = font != null ? Math.Max(14, font.Height) : (int)Math.Round(18 * d);
            int padV = Math.Max(4, (int)Math.Round(4.5f * d));
            int desired = textH + padV * 2 + Math.Max(2, (int)Math.Round(2f * d));
            int ceiling = Math.Max(textH + 6, maxHeight);
            return Math.Min(ceiling, Math.Max((int)Math.Round(26 * d), desired));
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == NativeMethods.WM_GETMINMAXINFO && m.LParam != IntPtr.Zero)
            {
                var mmi = (NativeMethods.MINMAXINFO)Marshal.PtrToStructure(m.LParam, typeof(NativeMethods.MINMAXINFO));
                mmi.ptMinTrackSize.X = 1;
                mmi.ptMinTrackSize.Y = 1;
                Marshal.StructureToPtr(mmi, m.LParam, false);
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (Bounds != _requestedBounds)
                Bounds = _requestedBounds;
            // Native Win11 Fluent 2 TextBox: 4 DIP ControlCornerRadius + exact DWM 1px neutral outer border (zero white halo!)
            _dwmRounded = NativeMethods.ApplyWin11RoundedCorners(Handle, true);
            if (_dwmRounded)
                NativeMethods.SetWin11WindowBorderColor(Handle, _outerBorderColor);
            else
                ApplyFallbackRoundRegion();
            LayoutInputBox();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (!_dwmRounded && IsHandleCreated)
                ApplyFallbackRoundRegion();
            LayoutInputBox();
        }

        private void ApplyFallbackRoundRegion()
        {
            if (Width <= 4 || Height <= 4) return;
            int r = Math.Max(4, (int)Math.Round(4f * _dpi));
            using (GraphicsPath gp = FenceChromeForm.CreateRoundRectPath(new Rectangle(0, 0, Width, Height), r))
            {
                Region old = Region;
                Region = new Region(gp);
                if (old != null) old.Dispose();
            }
        }

        private void LayoutInputBox()
        {
            if (InputBox == null || InputBox.IsDisposed) return;
            int barH = Math.Max(2, (int)Math.Round(2f * _dpi));
            int availW = Math.Max(16, ClientSize.Width - _padX * 2);
            int usableH = Math.Max(12, ClientSize.Height - barH);
            if (_multiline)
            {
                int availH = Math.Max(16, usableH - _padY * 2);
                InputBox.Bounds = new Rectangle(_padX, _padY, availW, availH);
            }
            else
            {
                int prefH = Math.Max(12, InputBox.PreferredHeight);
                int top = Math.Max(2, (usableH - prefH) / 2);
                int h = Math.Min(prefH, Math.Max(12, usableH - top));
                InputBox.Bounds = new Rectangle(_padX, top, availW, h);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(_fillColor);

            int w = ClientSize.Width;
            int h = ClientSize.Height;
            if (w <= 4 || h <= 4) return;

            // On non-Win11 fallback (no DWM border), draw flush 1px outer border at (0,0)-(w-1,h-1) with zero white halo
            if (!_dwmRounded)
            {
                int cornerR = Math.Max(4, (int)Math.Round(4f * _dpi));
                using (GraphicsPath borderPath = FenceChromeForm.CreateRoundRectPath(new Rectangle(0, 0, w - 1, h - 1), cornerR))
                using (Pen borderPen = new Pen(_outerBorderColor, 1f))
                    g.DrawPath(borderPen, borderPath);
            }

            // Iconic Win11 Fluent 2 focused TextBox 2 DIP bottom accent underline (curves cleanly into DWMWCP_ROUNDSMALL corners!)
            int barH = Math.Max(2, (int)Math.Round(2f * _dpi));
            using (Brush accBrush = new SolidBrush(_accentColor))
                g.FillRectangle(accBrush, 0, h - barH, w, barH);
        }
    }

    /// <summary>
    /// Zero-HWND Acrylic-native inline 0%-100% transparency slider (0% = solid opaque, 100% = pure transparent)
    /// + direct keyboard numeric input painted directly onto Win11AcrylicDropDown's unified 32-bit premultiplied DIB
    /// (zero child Win32 HWND -> zero edge gaps, zero blue strips, 100% edge-to-edge native Win11 Transient Acrylic!).
    /// </summary>
    internal sealed class OpacitySliderMenuControl : IDisposable
    {
        private readonly float _dpi;
        private readonly bool _light;
        private readonly Color _fgColor;
        private readonly Color _mutedColor;
        private readonly Color _accentColor;
        private readonly Action<int> _onChanged;
        private readonly Action _onCloseMenu;
        private readonly Font _fTitle;
        private readonly Font _fInput;
        private readonly Font _fSmall;
        private readonly Rectangle _numBoxFrame;
        private readonly Rectangle _trackRect;
        private readonly Rectangle[] _presetRects;
        private readonly int[] _presetValues = new[] { 0, 40, 70, 100 };
        private readonly Timer _caretTimer;
        private readonly Stopwatch _notifyThrottle = Stopwatch.StartNew();
        private long _lastNotifyMs = -1000;
        private bool _hasDeferredNotify;
        private Control _owner;
        private bool _disposed;

        private int _percent; // True transparency percent: 0 = completely opaque, 100 = completely transparent
        private string _editBuffer;
        private int _caretIndex;
        private bool _editingNumeric;
        private bool _selectAllNumeric;
        private bool _caretVisible;
        private bool _draggingSlider;
        private int _hoverPreset = -1;
        private bool _hoverNumBox;

        public Size Size { get; private set; }
        public int Width { get { return Size.Width; } }
        public int Height { get { return Size.Height; } }
        public int CurrentPercent { get { return _percent; } }
        public string InputText { get { return _editingNumeric ? _editBuffer : _percent.ToString(); } }
        public bool IsEditingNumeric { get { return _editingNumeric; } }
        public int CaretIndex { get { return _caretIndex; } }
        internal Rectangle NumBoxFrame { get { return _numBoxFrame; } }

        public OpacitySliderMenuControl(
            int initialTransparencyPercent,
            bool isLight,
            Color accentColor,
            float dpi,
            Action<int> onChanged,
            Action onCloseMenu)
        {
            _percent = Math.Max(0, Math.Min(100, initialTransparencyPercent));
            _editBuffer = _percent.ToString();
            _dpi = Math.Max(1f, dpi);
            _light = isLight;
            _accentColor = accentColor.IsEmpty ? NativeMethods.GetSystemAccentColor() : accentColor;
            _onChanged = onChanged;
            _onCloseMenu = onCloseMenu;

            _fgColor = _light ? Color.FromArgb(26, 26, 28) : Color.FromArgb(245, 245, 247);
            _mutedColor = _light ? Color.FromArgb(108, 112, 122) : Color.FromArgb(174, 178, 190);

            int w = (int)Math.Round(244 * _dpi);
            int h = (int)Math.Round(104 * _dpi);
            Size = new Size(w, h);

            _fTitle = new Font("Microsoft YaHei UI", 13f * _dpi, FontStyle.Regular, GraphicsUnit.Pixel);
            _fInput = new Font("Segoe UI", 12.5f * _dpi, FontStyle.Regular, GraphicsUnit.Pixel);
            _fSmall = new Font("Microsoft YaHei UI", 11f * _dpi, FontStyle.Regular, GraphicsUnit.Pixel);

            int padX = (int)Math.Round(14 * _dpi);
            int padY = (int)Math.Round(10 * _dpi);

            // Row 1: "透明度" label on left + unified native Win11 Fluent 2 NumberBox [ 20% ] flush on right
            int numBoxW = (int)Math.Round(54 * _dpi);
            int numBoxH = Math.Max(24, (int)Math.Round(26 * _dpi));
            _numBoxFrame = new Rectangle(w - padX - numBoxW, padY, numBoxW, numBoxH);

            // Row 2: Smooth 0% (实心) -> 100% (纯透明) slider track
            int sliderY = _numBoxFrame.Bottom + (int)Math.Round(14 * _dpi);
            int thumbPad = (int)Math.Round(7 * _dpi);
            _trackRect = new Rectangle(padX + thumbPad, sliderY, Math.Max(40, w - (padX + thumbPad) * 2), Math.Max(4, (int)Math.Round(4 * _dpi)));

            // Row 3: 4 evenly distributed quick-preset pills (0%, 40%, 70%, 100%)
            int row3H = Math.Max(22, (int)Math.Round(24 * _dpi));
            int row3Y = h - padY - row3H;
            int gap = (int)Math.Round(6 * _dpi);
            int totalW = w - padX * 2;
            int pw = (totalW - gap * (_presetValues.Length - 1)) / _presetValues.Length;
            _presetRects = new Rectangle[_presetValues.Length];
            for (int i = 0; i < _presetValues.Length; i++)
            {
                int px = padX + i * (pw + gap);
                int pillW = (i == _presetValues.Length - 1) ? (w - padX - px) : pw;
                _presetRects[i] = new Rectangle(px, row3Y, pillW, row3H);
            }

            _caretTimer = new Timer { Interval = 520 };
            _caretTimer.Tick += (s, e) =>
            {
                if (_editingNumeric)
                {
                    _caretVisible = !_caretVisible;
                    InvalidateOwner(false);
                }
            };
        }

        internal void AttachOwner(Control owner)
        {
            _owner = owner;
        }

        private void InvalidateOwner(bool immediate)
        {
            if (_owner == null || _owner.IsDisposed || !_owner.IsHandleCreated) return;
            _owner.Invalidate();
            if (immediate) _owner.Update();
        }

        public void SetPercent(int pct, bool notify = true)
        {
            int clamped = Math.Max(0, Math.Min(100, pct));
            bool changed = clamped != _percent;
            _percent = clamped;
            _editBuffer = _percent.ToString();
            _caretIndex = _editBuffer.Length;
            _selectAllNumeric = false;
            InvalidateOwner(false);
            if (notify && (changed || _onChanged != null))
            {
                if (_onChanged != null) _onChanged(_percent);
            }
        }

        public void SimulateNumericInput(string text, bool commit = true)
        {
            _editingNumeric = true;
            _selectAllNumeric = false;
            _editBuffer = "";
            _caretIndex = 0;
            if (!string.IsNullOrEmpty(text))
            {
                foreach (char ch in text)
                    if (ch >= '0' && ch <= '9')
                        InsertDigit(ch);
            }
            if (commit)
                EndNumericEdit(true);
        }

        private void ResetCaretBlink()
        {
            _caretVisible = true;
            _caretTimer.Stop();
            if (_editingNumeric)
                _caretTimer.Start();
        }

        private Rectangle GetNumSuffixRect()
        {
            int suffixW = Math.Max(13, (int)Math.Round(13 * _dpi));
            int innerPadR = Math.Max(5, (int)Math.Round(6 * _dpi));
            return new Rectangle(_numBoxFrame.Right - innerPadR - suffixW, _numBoxFrame.Y, suffixW, _numBoxFrame.Height);
        }

        private Rectangle GetNumTextRect()
        {
            Rectangle suffixR = GetNumSuffixRect();
            int innerPadL = Math.Max(5, (int)Math.Round(6 * _dpi));
            return new Rectangle(_numBoxFrame.X + innerPadL, _numBoxFrame.Y, Math.Max(12, suffixR.Left - (_numBoxFrame.X + innerPadL) - 1), _numBoxFrame.Height);
        }

        private static StringFormat CreateNumTextFormat()
        {
            return new StringFormat(StringFormat.GenericTypographic)
            {
                Alignment = StringAlignment.Far,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces
            };
        }

        private float[] MeasureCaretPositions(Graphics g, string text, Rectangle numTextR)
        {
            if (string.IsNullOrEmpty(text))
                return new float[] { numTextR.Right };
            int len = text.Length;
            float[] pos = new float[len + 1];
            using (StringFormat sf = CreateNumTextFormat())
            {
                CharacterRange[] ranges = new CharacterRange[len];
                for (int i = 0; i < len; i++)
                    ranges[i] = new CharacterRange(i, 1);
                sf.SetMeasurableCharacterRanges(ranges);
                Region[] regions = g.MeasureCharacterRanges(text, _fInput, numTextR, sf);
                RectangleF[] rects = new RectangleF[len];
                for (int i = 0; i < len; i++)
                {
                    rects[i] = regions[i].GetBounds(g);
                    regions[i].Dispose();
                }
                pos[0] = Math.Max(numTextR.Left, rects[0].Left - 0.5f);
                for (int i = 1; i < len; i++)
                    pos[i] = (rects[i - 1].Right + rects[i].Left) * 0.5f;
                pos[len] = Math.Min(numTextR.Right + 1.0f, rects[len - 1].Right + 0.5f);
            }
            return pos;
        }

        private int HitTestCaretIndex(int mouseX)
        {
            string buf = _editBuffer ?? "";
            if (buf.Length == 0) return 0;
            Rectangle textR = GetNumTextRect();
            using (var bmp = new Bitmap(Math.Max(1, Size.Width), Math.Max(1, Size.Height), PixelFormat.Format32bppPArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                float[] pos = MeasureCaretPositions(g, buf, textR);
                int bestIdx = buf.Length;
                float bestDist = float.MaxValue;
                for (int i = 0; i < pos.Length; i++)
                {
                    float dist = Math.Abs(mouseX - pos[i]);
                    if (dist < bestDist)
                    {
                        bestDist = dist;
                        bestIdx = i;
                    }
                }
                return bestIdx;
            }
        }

        private void BeginNumericEdit()
        {
            _editingNumeric = true;
            _selectAllNumeric = true;
            _editBuffer = _percent.ToString();
            _caretIndex = _editBuffer.Length;
            ResetCaretBlink();
            if (_owner != null && !_owner.IsDisposed && _owner.IsHandleCreated)
            {
                NativeMethods.SetForegroundWindow(_owner.Handle);
                _owner.Focus();
            }
            InvalidateOwner(false);
        }

        internal void EndNumericEdit(bool commit = false)
        {
            if (!_editingNumeric) return;
            string pending = _editBuffer;
            _editingNumeric = false;
            _selectAllNumeric = false;
            _caretTimer.Stop();
            if (commit && !string.IsNullOrEmpty(pending))
            {
                int val;
                if (int.TryParse(pending, out val))
                {
                    int clamped = Math.Max(0, Math.Min(100, val));
                    bool changed = clamped != _percent;
                    _percent = clamped;
                    _editBuffer = _percent.ToString();
                    _caretIndex = _editBuffer.Length;
                    InvalidateOwner(false);
                    if (changed && _onChanged != null)
                        _onChanged(_percent);
                    return;
                }
            }
            _editBuffer = _percent.ToString();
            _caretIndex = _editBuffer.Length;
            InvalidateOwner(false);
        }

        internal void CancelDrag()
        {
            if (!_draggingSlider) return;
            _draggingSlider = false;
            if (_owner != null && !_owner.IsDisposed && _owner.Capture)
                _owner.Capture = false;
        }

        private void InsertDigit(char digit)
        {
            if (_selectAllNumeric)
            {
                _editBuffer = digit.ToString();
                _caretIndex = 1;
                _selectAllNumeric = false;
            }
            else
            {
                if (_editBuffer == null) _editBuffer = "";
                _caretIndex = Math.Max(0, Math.Min(_editBuffer.Length, _caretIndex));
                if (_editBuffer.Length < 3)
                {
                    _editBuffer = _editBuffer.Insert(_caretIndex, digit.ToString());
                    _caretIndex++;
                }
                else
                {
                    // Replace character at caret (or last digit if at end) so typing never silently dead-ends at 3 digits
                    int pos = _caretIndex < _editBuffer.Length ? _caretIndex : (_editBuffer.Length - 1);
                    _editBuffer = _editBuffer.Substring(0, pos) + digit + _editBuffer.Substring(pos + 1);
                    _caretIndex = Math.Min(_editBuffer.Length, pos + 1);
                }
            }
            ResetCaretBlink();
            InvalidateOwner(false);
        }

        internal bool HandleCommandKey(Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            if (key == Keys.Enter || key == Keys.Tab)
            {
                EndNumericEdit(true);
                return true;
            }
            if (key == Keys.Escape)
            {
                EndNumericEdit(false);
                return true;
            }
            if (key == Keys.Left)
            {
                if (_selectAllNumeric)
                {
                    _selectAllNumeric = false;
                    _caretIndex = 0;
                }
                else if (_caretIndex > 0)
                {
                    _caretIndex--;
                }
                ResetCaretBlink();
                InvalidateOwner(false);
                return true;
            }
            if (key == Keys.Right)
            {
                if (_selectAllNumeric)
                {
                    _selectAllNumeric = false;
                    _caretIndex = _editBuffer != null ? _editBuffer.Length : 0;
                }
                else if (_editBuffer != null && _caretIndex < _editBuffer.Length)
                {
                    _caretIndex++;
                }
                ResetCaretBlink();
                InvalidateOwner(false);
                return true;
            }
            if (key == Keys.Home)
            {
                _selectAllNumeric = false;
                _caretIndex = 0;
                ResetCaretBlink();
                InvalidateOwner(false);
                return true;
            }
            if (key == Keys.End)
            {
                _selectAllNumeric = false;
                _caretIndex = _editBuffer != null ? _editBuffer.Length : 0;
                ResetCaretBlink();
                InvalidateOwner(false);
                return true;
            }
            if (key == Keys.Back)
            {
                if (_selectAllNumeric)
                {
                    _selectAllNumeric = false;
                    _editBuffer = "";
                    _caretIndex = 0;
                }
                else if (!string.IsNullOrEmpty(_editBuffer) && _caretIndex > 0)
                {
                    _editBuffer = _editBuffer.Remove(_caretIndex - 1, 1);
                    _caretIndex--;
                }
                ResetCaretBlink();
                InvalidateOwner(false);
                return true;
            }
            if (key == Keys.Delete)
            {
                if (_selectAllNumeric)
                {
                    _selectAllNumeric = false;
                    _editBuffer = "";
                    _caretIndex = 0;
                }
                else if (!string.IsNullOrEmpty(_editBuffer) && _caretIndex < _editBuffer.Length)
                {
                    _editBuffer = _editBuffer.Remove(_caretIndex, 1);
                }
                ResetCaretBlink();
                InvalidateOwner(false);
                return true;
            }
            if (key == Keys.Up || key == Keys.Down)
            {
                int curVal = _percent;
                int parsed;
                if (!string.IsNullOrEmpty(_editBuffer) && int.TryParse(_editBuffer, out parsed))
                    curVal = parsed;
                int nextVal = Math.Max(0, Math.Min(100, curVal + (key == Keys.Up ? 1 : -1)));
                _editBuffer = nextVal.ToString();
                _caretIndex = _editBuffer.Length;
                _selectAllNumeric = false;
                ResetCaretBlink();
                InvalidateOwner(false);
                return true;
            }
            if (key >= Keys.D0 && key <= Keys.D9)
            {
                InsertDigit((char)('0' + (key - Keys.D0)));
                return true;
            }
            if (key >= Keys.NumPad0 && key <= Keys.NumPad9)
            {
                InsertDigit((char)('0' + (key - Keys.NumPad0)));
                return true;
            }
            if (key == Keys.A && (keyData & Keys.Control) != 0)
            {
                _selectAllNumeric = true;
                _caretIndex = _editBuffer != null ? _editBuffer.Length : 0;
                InvalidateOwner(false);
                return true;
            }
            return false;
        }

        private Rectangle SliderHitRect()
        {
            return Rectangle.Inflate(_trackRect, (int)Math.Round(10 * _dpi), (int)Math.Round(12 * _dpi));
        }

        private void UpdateFromSliderX(int x, bool forceNotify = false)
        {
            double frac = (_trackRect.Width > 0) ? (x - _trackRect.X) / (double)_trackRect.Width : 0.0;
            int pct = (int)Math.Round(Math.Max(0.0, Math.Min(1.0, frac)) * 100.0);
            if (pct == _percent && !forceNotify) return;
            _percent = pct;
            _editBuffer = _percent.ToString();
            _selectAllNumeric = false;
            // Repaint slider thumb & numeric readout FIRST directly on parent Acrylic DIB
            InvalidateOwner(true);
            long nowMs = _notifyThrottle.ElapsedMilliseconds;
            if (forceNotify || pct == 0 || pct == 100 || (nowMs - _lastNotifyMs) >= 24)
            {
                _lastNotifyMs = nowMs;
                _hasDeferredNotify = false;
                if (_onChanged != null) _onChanged(_percent);
            }
            else
            {
                _hasDeferredNotify = true;
            }
        }

        internal void HandleMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            if (_numBoxFrame.Contains(e.Location))
            {
                if (!_editingNumeric)
                {
                    BeginNumericEdit();
                }
                else if (e.Clicks >= 2 && !_selectAllNumeric)
                {
                    _selectAllNumeric = true;
                    _caretIndex = _editBuffer != null ? _editBuffer.Length : 0;
                    InvalidateOwner(false);
                }
                else
                {
                    _selectAllNumeric = false;
                    _caretIndex = HitTestCaretIndex(e.X);
                    ResetCaretBlink();
                    InvalidateOwner(false);
                }
                return;
            }
            if (SliderHitRect().Contains(e.Location))
            {
                EndNumericEdit(false);
                _draggingSlider = true;
                if (_owner != null && !_owner.IsDisposed) _owner.Capture = true;
                UpdateFromSliderX(e.X);
                return;
            }
            for (int i = 0; i < _presetRects.Length; i++)
            {
                if (_presetRects[i].Contains(e.Location))
                {
                    EndNumericEdit(false);
                    SetPercent(_presetValues[i], true);
                    return;
                }
            }
            // Clicking empty space on the slider panel commits the typed number cleanly!
            EndNumericEdit(true);
        }

        internal void HandleMouseMove(MouseEventArgs e)
        {
            if (_draggingSlider)
            {
                UpdateFromSliderX(e.X);
                return;
            }
            int nextHoverPreset = -1;
            for (int i = 0; i < _presetRects.Length; i++)
                if (_presetRects[i].Contains(e.Location)) { nextHoverPreset = i; break; }
            bool nextHoverNum = _numBoxFrame.Contains(e.Location);
            bool overSlider = SliderHitRect().Contains(e.Location);
            if (_owner != null && !_owner.IsDisposed)
                _owner.Cursor = nextHoverNum ? Cursors.IBeam : ((overSlider || nextHoverPreset >= 0) ? Cursors.Hand : Cursors.Default);
            if (nextHoverPreset != _hoverPreset || nextHoverNum != _hoverNumBox)
            {
                _hoverPreset = nextHoverPreset;
                _hoverNumBox = nextHoverNum;
                InvalidateOwner(false);
            }
        }

        internal void HandleMouseLeave()
        {
            if (_owner != null && !_owner.IsDisposed && !_draggingSlider)
                _owner.Cursor = Cursors.Default;
            if (_hoverPreset != -1 || _hoverNumBox)
            {
                _hoverPreset = -1;
                _hoverNumBox = false;
                InvalidateOwner(false);
            }
        }

        internal void HandleMouseUp(MouseEventArgs e)
        {
            if (_draggingSlider)
            {
                _draggingSlider = false;
                if (_owner != null && !_owner.IsDisposed && _owner.Capture) _owner.Capture = false;
                if (_hasDeferredNotify)
                {
                    _hasDeferredNotify = false;
                    _lastNotifyMs = _notifyThrottle.ElapsedMilliseconds;
                    if (_onChanged != null) _onChanged(_percent);
                }
            }
        }

        internal void HandleMouseWheel(MouseEventArgs e)
        {
            int step = e.Delta > 0 ? 5 : -5;
            SetPercent(_percent + step, true);
        }

        internal void PaintContent(Graphics g, Point offset)
        {
            if (_disposed) return;
            GraphicsState saved = null;
            if (!offset.IsEmpty)
            {
                saved = g.Save();
                g.TranslateTransform(offset.X, offset.Y);
            }
            try
            {
                int padX = (int)Math.Round(14 * _dpi);
                using (StringFormat sfL = new StringFormat(StringFormat.GenericTypographic) { LineAlignment = StringAlignment.Center })
                using (StringFormat sfC = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    using (Brush tb = new SolidBrush(_fgColor))
                        g.DrawString("透明度", _fTitle, tb, new Rectangle(padX, _numBoxFrame.Y, _numBoxFrame.Left - padX - 6, _numBoxFrame.Height), sfL);

                    // Native Windows 11 Fluent 2 NumberBox: unified single-frame control with '%' nested cleanly inside,
                    // subtle Fluent elevation bottom hairline at rest, iconic 2px bottom accent focus bar when editing,
                    // and tight text-fitted selection highlight (no double-nested colored pill!).
                    int boxRad = Math.Max(4, (int)Math.Round(5 * _dpi));
                    Color boxBg = _light
                        ? Color.FromArgb(_editingNumeric ? 252 : (_hoverNumBox ? 236 : 216), 255, 255, 255)
                        : Color.FromArgb(_editingNumeric ? 235 : (_hoverNumBox ? 205 : 182), _editingNumeric ? 34 : 52, _editingNumeric ? 36 : 54, _editingNumeric ? 42 : 60);
                    Color boxOuterRim = _light
                        ? Color.FromArgb(_editingNumeric ? 48 : (_hoverNumBox ? 42 : 28), 0, 0, 0)
                        : Color.FromArgb(_editingNumeric ? 58 : (_hoverNumBox ? 52 : 34), 255, 255, 255);
                    using (GraphicsPath np = FenceChromeForm.CreateRoundRectPath(_numBoxFrame, boxRad))
                    {
                        using (Brush nb = new SolidBrush(boxBg))
                            g.FillPath(nb, np);
                        using (Pen nPen = new Pen(boxOuterRim, 1f))
                            g.DrawPath(nPen, np);

                        // Clipped bottom accent focus bar (2px when editing) or Win11 Fluent elevation hairline (1px at rest)
                        GraphicsState bxSt = g.Save();
                        g.SetClip(np, CombineMode.Intersect);
                        if (_editingNumeric)
                        {
                            int barH = Math.Max(2, (int)Math.Round(2f * _dpi));
                            using (Brush ab = new SolidBrush(_accentColor))
                                g.FillRectangle(ab, _numBoxFrame.X, _numBoxFrame.Bottom - barH, _numBoxFrame.Width, barH);
                        }
                        else
                        {
                            Color botStroke = _light
                                ? Color.FromArgb(_hoverNumBox ? 115 : 88, 0, 0, 0)
                                : Color.FromArgb(_hoverNumBox ? 140 : 110, 255, 255, 255);
                            using (Brush bb = new SolidBrush(botStroke))
                                g.FillRectangle(bb, _numBoxFrame.X, _numBoxFrame.Bottom - 1, _numBoxFrame.Width, 1);
                        }
                        g.Restore(bxSt);
                    }

                    // Measure digit string + muted '%' suffix cleanly paired inside _numBoxFrame
                    string disp = InputText ?? "";
                    Rectangle suffixR = GetNumSuffixRect();
                    Rectangle numTextR = GetNumTextRect();

                    using (StringFormat sfR = CreateNumTextFormat())
                    {
                        SizeF digitSz = string.IsNullOrEmpty(disp) ? SizeF.Empty : g.MeasureString(disp, _fInput, 100, sfR);
                        if (_editingNumeric && _selectAllNumeric && disp.Length > 0)
                        {
                            float padSel = Math.Max(2f, 2.2f * _dpi);
                            float selW = Math.Min(numTextR.Width + padSel, Math.Max(10f, digitSz.Width + padSel * 2f));
                            float selH = Math.Min(_numBoxFrame.Height - 6f * _dpi, Math.Max(14f, digitSz.Height + 2f * _dpi));
                            float selX = Math.Max(_numBoxFrame.X + 3f, numTextR.Right - digitSz.Width - padSel);
                            RectangleF selR = new RectangleF(selX, _numBoxFrame.Y + (_numBoxFrame.Height - selH) * 0.5f, selW, selH);
                            using (GraphicsPath sp = AppleCornerGeometry.CreateContinuousRoundRectPathF(selR, Math.Max(2f, 2.5f * _dpi)))
                            using (Brush sb = new SolidBrush(Color.FromArgb(220, _accentColor)))
                                g.FillPath(sb, sp);
                            using (Brush wb = new SolidBrush(Color.White))
                                g.DrawString(disp, _fInput, wb, numTextR, sfR);
                        }
                        else
                        {
                            using (Brush nb = new SolidBrush(_fgColor))
                                g.DrawString(disp, _fInput, nb, numTextR, sfR);
                            if (_editingNumeric && _caretVisible)
                            {
                                float[] caretXs = MeasureCaretPositions(g, disp, numTextR);
                                int ci = Math.Max(0, Math.Min(caretXs.Length - 1, _caretIndex));
                                float cx = caretXs[ci];
                                float caretTop = _numBoxFrame.Top + 6f * _dpi;
                                float caretBot = _numBoxFrame.Bottom - 7f * _dpi;
                                using (Pen cp = new Pen(_fgColor, Math.Max(1.0f, 1.1f * _dpi)))
                                    g.DrawLine(cp, cx, caretTop, cx, caretBot);
                            }
                        }

                        using (Brush pb = new SolidBrush(_mutedColor))
                            g.DrawString("%", _fSmall, pb, suffixR, sfC);
                    }

                    // Native Win11 slim slider track
                    int trackRad = Math.Max(2, _trackRect.Height / 2);
                    Color trackBg = _light ? Color.FromArgb(46, 0, 0, 0) : Color.FromArgb(62, 255, 255, 255);
                    using (GraphicsPath tp = FenceChromeForm.CreateRoundRectPath(_trackRect, trackRad))
                    using (Brush tb = new SolidBrush(trackBg))
                        g.FillPath(tb, tp);

                    int fillW = (int)Math.Round(_trackRect.Width * (_percent / 100.0));
                    if (fillW > 1)
                    {
                        Rectangle fillR = new Rectangle(_trackRect.X, _trackRect.Y, Math.Max(_trackRect.Height, Math.Min(_trackRect.Width, fillW)), _trackRect.Height);
                        using (GraphicsPath fp = FenceChromeForm.CreateRoundRectPath(fillR, trackRad))
                        using (Brush fb = new SolidBrush(_accentColor))
                            g.FillPath(fb, fp);
                    }

                    // Native Win11 circular thumb (outer light ring + inner accent dot)
                    int thumbSz = Math.Max(14, (int)Math.Round(16 * _dpi));
                    int thumbCx = _trackRect.X + fillW;
                    int thumbCy = _trackRect.Y + _trackRect.Height / 2;
                    Rectangle thumbR = new Rectangle(thumbCx - thumbSz / 2, thumbCy - thumbSz / 2, thumbSz, thumbSz);
                    using (Brush shadowB = new SolidBrush(Color.FromArgb(32, 0, 0, 0)))
                        g.FillEllipse(shadowB, new Rectangle(thumbR.X, thumbR.Y + 1, thumbR.Width, thumbR.Height));
                    using (Brush thumbB = new SolidBrush(_light ? Color.White : Color.FromArgb(68, 70, 76)))
                        g.FillEllipse(thumbB, thumbR);
                    using (Pen thumbRim = new Pen(_light ? Color.FromArgb(36, 0, 0, 0) : Color.FromArgb(55, 255, 255, 255), 1f))
                        g.DrawEllipse(thumbRim, thumbR);
                    int innerDot = Math.Max(6, (int)Math.Round(8 * _dpi));
                    Rectangle innerR = new Rectangle(thumbCx - innerDot / 2, thumbCy - innerDot / 2, innerDot, innerDot);
                    using (Brush dotB = new SolidBrush(_accentColor))
                        g.FillEllipse(dotB, innerR);

                    // Soft Win11 translucent quick-preset pills (0% = solid, 40% = frosted, 70% = clear, 100% = transparent)
                    for (int i = 0; i < _presetRects.Length; i++)
                    {
                        bool active = _percent == _presetValues[i];
                        bool hov = _hoverPreset == i;
                        Color pillFill = active
                            ? Color.FromArgb(228, _accentColor)
                            : (_light
                                ? Color.FromArgb(hov ? 26 : 14, 0, 0, 0)
                                : Color.FromArgb(hov ? 34 : 20, 255, 255, 255));
                        Color pillFg = active ? Color.White : _fgColor;
                        using (GraphicsPath pp = FenceChromeForm.CreateRoundRectPath(_presetRects[i], Math.Max(4, (int)Math.Round(4 * _dpi))))
                        using (Brush pb = new SolidBrush(pillFill))
                            g.FillPath(pb, pp);
                        using (Brush tf = new SolidBrush(pillFg))
                            g.DrawString(_presetValues[i] + "%", _fSmall, tf, _presetRects[i], sfC);
                    }
                }
            }
            finally
            {
                if (saved != null) g.Restore(saved);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_caretTimer != null) { _caretTimer.Stop(); _caretTimer.Dispose(); }
            if (_fTitle != null) _fTitle.Dispose();
            if (_fInput != null) _fInput.Dispose();
            if (_fSmall != null) _fSmall.Dispose();
        }
    }

    /// <summary>
    /// Windowless ToolStripItem hosting OpacitySliderMenuControl directly inside Win11AcrylicDropDown
    /// (zero child HWND, zero Acrylic border gaps).
    /// </summary>
    internal sealed class OpacitySliderMenuHost : ToolStripItem
    {
        public OpacitySliderMenuControl SliderControl { get; private set; }

        public OpacitySliderMenuHost(
            int initialTransparencyPercent,
            bool isLight,
            Color accentColor,
            float dpi,
            Action<int> onChanged,
            Action onCloseMenu)
        {
            SliderControl = new OpacitySliderMenuControl(initialTransparencyPercent, isLight, accentColor, dpi, onChanged, onCloseMenu);
            AutoSize = false;
            Margin = Padding.Empty;
            Padding = Padding.Empty;
            Size = new Size(Math.Max(16, SliderControl.Width - 16), Math.Max(16, SliderControl.Height - 16));
        }

        public override Size GetPreferredSize(Size constrainingSize)
        {
            return SliderControl != null
                ? new Size(Math.Max(16, SliderControl.Width - 16), Math.Max(16, SliderControl.Height - 16))
                : base.GetPreferredSize(constrainingSize);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && SliderControl != null)
            {
                SliderControl.Dispose();
                SliderControl = null;
            }
            base.Dispose(disposing);
        }
    }
}
