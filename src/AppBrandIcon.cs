using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace DeskFences
{
    /// <summary>
    /// Single-source pure-vector brand identity &amp; multi-resolution Windows icon renderer
    /// for 方糖桌面 (white rounded tile + warm tangerine 3-face isometric sugar cube).
    /// </summary>
    internal static class AppBrandIcon
    {
        public const string BrandDisplayName = "方糖桌面";
        public const string BrandTagline = "轻量液态玻璃桌面分区与卡片工具";

        // Warm tangerine-caramel sugar cube palette (Scheme C: 白底暖橘小方糖)
        private static readonly Color TileTop = Color.FromArgb(255, 255, 255, 255);
        private static readonly Color TileBottom = Color.FromArgb(255, 246, 249, 253);
        private static readonly Color TileRim = Color.FromArgb(54, 148, 163, 184);

        private static readonly Color TopFaceLight = Color.FromArgb(255, 255, 228, 168);
        private static readonly Color TopFaceDeep = Color.FromArgb(255, 250, 206, 126);

        private static readonly Color LeftFaceLight = Color.FromArgb(255, 255, 178, 58);
        private static readonly Color LeftFaceDeep = Color.FromArgb(255, 246, 142, 24);

        private static readonly Color RightFaceLight = Color.FromArgb(255, 255, 118, 38);
        private static readonly Color RightFaceDeep = Color.FromArgb(255, 234, 82, 16);

        private static readonly int[] MultiIcoSizes = new[] { 16, 20, 24, 32, 48, 64, 128, 256 };
        private static readonly int[] RuntimeIconSizes = new[] { 16, 20, 24, 32, 48 };

        public static void DrawLogo(Graphics g, RectangleF bounds, bool drawShadow = false)
        {
            if (g == null || bounds.Width <= 1f || bounds.Height <= 1f) return;

            float size = Math.Min(bounds.Width, bounds.Height);
            bool smallTray = size <= 26f;
            float ox = bounds.X + (bounds.Width - size) * 0.5f;
            float oy = bounds.Y + (bounds.Height - size) * 0.5f;

            GraphicsState saved = g.Save();
            try
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;

                // 1. Crisp pure-white rounded-square base tile (leaves subtle breathing margin so anti-alias edges never clip)
                float pad = smallTray ? 0.5f : Math.Max(1.0f, size * 0.032f);
                float tileSize = Math.Max(4f, size - pad * 2f);
                RectangleF tileRect = new RectangleF(ox + pad, oy + pad, tileSize, tileSize);
                float tileRad = tileSize * (smallTray ? 0.24f : 0.235f);

                if (drawShadow && size >= 28f)
                {
                    RectangleF shRect = new RectangleF(tileRect.X, tileRect.Y + Math.Max(1f, size * 0.03f), tileRect.Width, tileRect.Height);
                    using (GraphicsPath shPath = CreateRoundRectF(shRect, tileRad))
                    using (Brush shBr = new SolidBrush(Color.FromArgb(26, 20, 28, 42)))
                        g.FillPath(shBr, shPath);
                }

                using (GraphicsPath tilePath = CreateRoundRectF(tileRect, tileRad))
                using (LinearGradientBrush tileBg = new LinearGradientBrush(
                    new PointF(tileRect.X, tileRect.Top),
                    new PointF(tileRect.X, tileRect.Bottom),
                    TileTop,
                    TileBottom))
                {
                    g.FillPath(tileBg, tilePath);
                    float rimW = smallTray ? 0.8f : Math.Max(1.0f, Math.Min(2.0f, size * 0.008f));
                    using (Pen rimPen = new Pen(TileRim, rimW))
                        g.DrawPath(rimPen, tilePath);
                }

                // 2. Centered 3-face warm-tangerine rounded isometric sugar cube with crisp uniform white Y-seam
                const float cos30 = 0.8660254f;
                const float sin30 = 0.5f;
                float cx = tileRect.X + tileRect.Width * 0.5f;
                float cy = tileRect.Y + tileRect.Height * 0.5f + (smallTray ? 0f : tileSize * 0.005f);
                float outerR = tileSize * (smallTray ? 0.415f : 0.37f);

                // Shift each face slightly outward along its own bisector to produce an exact uniform white Y-seam
                float seamGap = smallTray ? Math.Max(1.25f, outerR * 0.19f) : Math.Max(1.6f, outerR * 0.145f);
                float shift = seamGap / (2f * cos30);
                float faceR = Math.Max(2f, outerR - shift);
                float faceCornerR = smallTray ? Math.Max(0.55f, faceR * 0.10f) : Math.Max(1.0f, faceR * 0.105f);

                // Top face (bisector: 0, -1)
                PointF topO = new PointF(cx, cy - shift);
                PointF[] topPts = new[]
                {
                    new PointF(topO.X, topO.Y - faceR),
                    new PointF(topO.X + faceR * cos30, topO.Y - faceR * sin30),
                    topO,
                    new PointF(topO.X - faceR * cos30, topO.Y - faceR * sin30)
                };
                FillRoundedFace(g, topPts, faceCornerR,
                    new PointF(topO.X - faceR * 0.6f, topO.Y - faceR),
                    new PointF(topO.X + faceR * 0.6f, topO.Y),
                    TopFaceLight, TopFaceDeep);

                // Left face (bisector: -cos30, +sin30)
                PointF leftO = new PointF(cx - shift * cos30, cy + shift * sin30);
                PointF[] leftPts = new[]
                {
                    new PointF(leftO.X - faceR * cos30, leftO.Y - faceR * sin30),
                    leftO,
                    new PointF(leftO.X, leftO.Y + faceR),
                    new PointF(leftO.X - faceR * cos30, leftO.Y + faceR * sin30)
                };
                FillRoundedFace(g, leftPts, faceCornerR,
                    new PointF(leftO.X - faceR * cos30, leftO.Y - faceR * sin30),
                    new PointF(leftO.X, leftO.Y + faceR),
                    LeftFaceLight, LeftFaceDeep);

                // Right face (bisector: +cos30, +sin30)
                PointF rightO = new PointF(cx + shift * cos30, cy + shift * sin30);
                PointF[] rightPts = new[]
                {
                    rightO,
                    new PointF(rightO.X + faceR * cos30, rightO.Y - faceR * sin30),
                    new PointF(rightO.X + faceR * cos30, rightO.Y + faceR * sin30),
                    new PointF(rightO.X, rightO.Y + faceR)
                };
                FillRoundedFace(g, rightPts, faceCornerR,
                    new PointF(rightO.X + faceR * cos30, rightO.Y - faceR * sin30),
                    new PointF(rightO.X, rightO.Y + faceR),
                    RightFaceLight, RightFaceDeep);
            }
            finally
            {
                g.Restore(saved);
            }
        }

        public static Bitmap RenderBitmap(int sizePx)
        {
            int sz = Math.Max(16, sizePx);
            var bmp = new Bitmap(sz, sz, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                DrawLogo(g, new RectangleF(0f, 0f, sz, sz), false);
            }
            return bmp;
        }

        /// <summary>
        /// Creates a crisp pixel-exact Icon matched to the current taskbar/window icon metric
        /// from a multi-size in-memory ICO container so Windows never performs blurry GDI downscaling.
        /// </summary>
        public static Icon CreateIcon(int preferredSizePx)
        {
            int target = Math.Max(16, Math.Min(48, preferredSizePx));
            byte[] icoBytes = BuildMultiSizeIcoBytes(RuntimeIconSizes);
            using (var ms = new MemoryStream(icoBytes))
            using (var picked = new Icon(ms, new Size(target, target)))
                return (Icon)picked.Clone();
        }

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        public static Icon CreateTrayIcon(float dpiScale)
        {
            int smSmall = GetSystemMetrics(49); // SM_CXSMICON
            int target = smSmall >= 16 && smSmall <= 48
                ? smSmall
                : Math.Max(16, Math.Min(48, (int)Math.Round(16f * Math.Max(1f, dpiScale))));
            return CreateIcon(target);
        }

        public static Icon CreateWindowIcon(float dpiScale)
        {
            int target = Math.Max(24, Math.Min(48, (int)Math.Round(32f * Math.Max(1f, dpiScale))));
            return CreateIcon(target);
        }

        public static void WriteMultiSizeIco(string filePath)
        {
            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllBytes(filePath, BuildMultiSizeIcoBytes(MultiIcoSizes));
        }

        public static byte[] BuildMultiSizeIcoBytes(int[] sizes)
        {
            var frames = new List<byte[]>(sizes.Length);
            var dims = new List<int>(sizes.Length);
            for (int i = 0; i < sizes.Length; i++)
            {
                int sz = sizes[i];
                using (Bitmap bmp = RenderBitmap(sz))
                {
                    dims.Add(sz);
                    frames.Add(sz <= 48 ? EncodeBmpIcoFrame(bmp) : EncodePngIcoFrame(bmp));
                }
            }

            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms))
            {
                // ICONDIR (6 bytes)
                bw.Write((ushort)0);
                bw.Write((ushort)1);
                bw.Write((ushort)frames.Count);

                int offset = 6 + frames.Count * 16;
                for (int i = 0; i < frames.Count; i++)
                {
                    int sz = dims[i];
                    byte bDim = sz >= 256 ? (byte)0 : (byte)sz;
                    bw.Write(bDim);               // bWidth
                    bw.Write(bDim);               // bHeight
                    bw.Write((byte)0);            // bColorCount
                    bw.Write((byte)0);            // bReserved
                    bw.Write((ushort)1);          // wPlanes
                    bw.Write((ushort)32);         // wBitCount
                    bw.Write((uint)frames[i].Length);
                    bw.Write((uint)offset);
                    offset += frames[i].Length;
                }
                for (int i = 0; i < frames.Count; i++)
                    bw.Write(frames[i]);

                bw.Flush();
                return ms.ToArray();
            }
        }

        private static byte[] EncodePngIcoFrame(Bitmap bmp)
        {
            using (var ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
        }

        private static byte[] EncodeBmpIcoFrame(Bitmap bmp)
        {
            int w = bmp.Width;
            int h = bmp.Height;
            int xorStride = w * 4;
            int andStride = ((w + 31) / 32) * 4;
            int pixelBytes = xorStride * h + andStride * h;

            byte[] topDown = new byte[xorStride * h];
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < h; y++)
                    Marshal.Copy(IntPtr.Add(bd.Scan0, y * bd.Stride), topDown, y * xorStride, xorStride);
            }
            finally
            {
                bmp.UnlockBits(bd);
            }

            using (var ms = new MemoryStream(40 + pixelBytes))
            using (var bw = new BinaryWriter(ms))
            {
                // BITMAPINFOHEADER (40 bytes)
                bw.Write(40);                     // biSize
                bw.Write(w);                      // biWidth
                bw.Write(h * 2);                  // biHeight (XOR + AND)
                bw.Write((ushort)1);              // biPlanes
                bw.Write((ushort)32);             // biBitCount
                bw.Write(0);                      // biCompression (BI_RGB)
                bw.Write(pixelBytes);             // biSizeImage
                bw.Write(0);                      // biXPelsPerMeter
                bw.Write(0);                      // biYPelsPerMeter
                bw.Write(0);                      // biClrUsed
                bw.Write(0);                      // biClrImportant

                // Bottom-up 32-bit BGRA XOR bitmap
                for (int y = h - 1; y >= 0; y--)
                    bw.Write(topDown, y * xorStride, xorStride);

                // 1-bpp AND mask (1 for fully transparent pixels, 0 otherwise)
                byte[] andRow = new byte[andStride];
                for (int y = h - 1; y >= 0; y--)
                {
                    Array.Clear(andRow, 0, andRow.Length);
                    int rowBase = y * xorStride;
                    for (int x = 0; x < w; x++)
                    {
                        byte alpha = topDown[rowBase + x * 4 + 3];
                        if (alpha == 0)
                            andRow[x >> 3] |= (byte)(0x80 >> (x & 7));
                    }
                    bw.Write(andRow);
                }

                bw.Flush();
                return ms.ToArray();
            }
        }

        private static void FillRoundedFace(Graphics g, PointF[] pts, float cornerRadius, PointF gradA, PointF gradB, Color cA, Color cB)
        {
            using (GraphicsPath path = CreateRoundedPolygonPath(pts, cornerRadius))
            using (LinearGradientBrush br = new LinearGradientBrush(gradA, gradB, cA, cB))
                g.FillPath(br, path);
        }

        private static GraphicsPath CreateRoundedPolygonPath(PointF[] pts, float radius)
        {
            var path = new GraphicsPath();
            int n = pts.Length;
            if (n < 3) return path;

            for (int i = 0; i < n; i++)
            {
                PointF prev = pts[(i - 1 + n) % n];
                PointF curr = pts[i];
                PointF next = pts[(i + 1) % n];

                float dx1 = prev.X - curr.X;
                float dy1 = prev.Y - curr.Y;
                float len1 = (float)Math.Sqrt(dx1 * dx1 + dy1 * dy1);

                float dx2 = next.X - curr.X;
                float dy2 = next.Y - curr.Y;
                float len2 = (float)Math.Sqrt(dx2 * dx2 + dy2 * dy2);

                float r = Math.Min(radius, Math.Min(len1, len2) * 0.36f);
                if (len1 < 0.001f || len2 < 0.001f || r < 0.05f)
                {
                    if (i == 0) path.StartFigure();
                    path.AddLine(curr, curr);
                    continue;
                }

                PointF a = new PointF(curr.X + (dx1 / len1) * r, curr.Y + (dy1 / len1) * r);
                PointF b = new PointF(curr.X + (dx2 / len2) * r, curr.Y + (dy2 / len2) * r);
                // Smooth quadratic-equivalent cubic Bezier corner fillet
                const float k = 0.6667f;
                PointF c1 = new PointF(a.X + (curr.X - a.X) * k, a.Y + (curr.Y - a.Y) * k);
                PointF c2 = new PointF(b.X + (curr.X - b.X) * k, b.Y + (curr.Y - b.Y) * k);
                path.AddBezier(a, c1, c2, b);
            }
            path.CloseFigure();
            return path;
        }

        private static GraphicsPath CreateRoundRectF(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            float rad = Math.Max(0.5f, Math.Min(radius, Math.Min(r.Width, r.Height) * 0.5f));
            float d = rad * 2f;
            path.AddArc(r.X, r.Y, d, d, 180f, 90f);
            path.AddArc(r.Right - d, r.Y, d, d, 270f, 90f);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0f, 90f);
            path.AddArc(r.X, r.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }
    }
}
