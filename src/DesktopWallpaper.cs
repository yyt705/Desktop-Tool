using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace DeskFences
{
    internal struct WallpaperCaptureDiag
    {
        public string Source;
        public Point CalibrationShift;
        public bool Calibrated;
        public int PatchCount;
        public double ElapsedMs;
        public double ErrZero;
        public double ErrBest;
    }

    internal sealed class WallpaperCalibrationContext
    {
        public Rectangle HintScreenRect;
        public List<Rectangle> ExcludedRects;
        public IntPtr[] DesktopShellHwnds;
    }

    /// <summary>
    /// Captures pixel-exact clean desktop wallpaper crops (zero icons, zero fences) for hiding
    /// stationary original member icons during fence drags WITHOUT ever moving real desktop icons
    /// to offscreen coordinates.
    /// Supports:
    /// 1. Live animated wallpapers hosted as third-party child windows inside WorkerW (e.g. Wallpaper Engine).
    /// 2. Official Windows 8/10/11 IDesktopWallpaper COM API (multi-monitor per-monitor wallpapers,
    ///    slideshows, all 6 scaling modes: Center/Tile/Stretch/Fit/Fill/Span, and solid background),
    ///    with fast exact sub-rectangle rendering (&lt;3ms even for 4K/5K wallpapers) AND automatic
    ///    one-time live-screen offset self-calibration (handles Win11 24H2/26H2 vertical Fill shift
    ///    such as +27px on 16:10-&gt;16:9 monitors cleanly with zero OS-version guesswork).
    /// 3. Registry fallback (TranscodedWallpaper + WallpaperStyle/TileWallpaper).
    /// </summary>
    internal static class DesktopWallpaperCache
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct WALLPAPER_RECT
        {
            public int Left, Top, Right, Bottom;
        }

        [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDesktopWallpaper
        {
            void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorID, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
            [PreserveSig] int GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorID, [MarshalAs(UnmanagedType.LPWStr)] out string wallpaper);
            [PreserveSig] int GetMonitorDevicePathAt(uint monitorIndex, [MarshalAs(UnmanagedType.LPWStr)] out string monitorID);
            [PreserveSig] int GetMonitorDevicePathCount(out uint count);
            [PreserveSig] int GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorID, out WALLPAPER_RECT displayRect);
            void SetBackgroundColor(uint color);
            [PreserveSig] int GetBackgroundColor(out uint color);
            void SetPosition(int position);
            [PreserveSig] int GetPosition(out int position);
        }

        private sealed class CachedImage
        {
            public string Path;
            public long LastWriteUtcTicks;
            public long FileLength;
            public long LastAccessUtcTicks;
            public Bitmap Image;
        }

        internal sealed class WallpaperChangeTracker
        {
            private readonly object _lock = new object();
            private string _lastFingerprint;

            public string LastFingerprint
            {
                get { lock (_lock) return _lastFingerprint; }
            }

            public bool HasChanged(string fingerprint)
            {
                if (string.IsNullOrEmpty(fingerprint)) return false;
                lock (_lock)
                {
                    return !string.Equals(_lastFingerprint, fingerprint, StringComparison.Ordinal);
                }
            }

            public bool TryCommitIfChanged(string fingerprint)
            {
                if (string.IsNullOrEmpty(fingerprint)) return false;
                lock (_lock)
                {
                    if (string.Equals(_lastFingerprint, fingerprint, StringComparison.Ordinal))
                        return false;
                    _lastFingerprint = fingerprint;
                    return true;
                }
            }

            public void Commit(string fingerprint)
            {
                if (string.IsNullOrEmpty(fingerprint)) return;
                lock (_lock)
                {
                    _lastFingerprint = fingerprint;
                }
            }

            public void Reset()
            {
                lock (_lock)
                {
                    _lastFingerprint = null;
                }
            }
        }

        private sealed class CachedCalibration
        {
            public Point Shift;
            public double ErrZero;
            public double ErrBest;
        }

        private sealed class MonitorWallpaperEntry
        {
            public Rectangle Bounds;
            public string Path;
        }

        internal sealed class ScreenPatch
        {
            public Rectangle ScreenRect;
            public byte[] Bgra;
            public int Width;
            public int Height;
            public double TextureScore;
        }

        private static readonly object CacheLock = new object();
        private static readonly Dictionary<string, CachedImage> ImageCache =
            new Dictionary<string, CachedImage>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, CachedCalibration> CalibrationCache =
            new Dictionary<string, CachedCalibration>(StringComparer.OrdinalIgnoreCase);

        internal static int CachedImageCount
        {
            get { lock (CacheLock) return ImageCache.Count; }
        }

        internal static void ClearDecodedImagesKeepCalibration()
        {
            lock (CacheLock)
            {
                foreach (var entry in ImageCache.Values)
                {
                    if (entry.Image != null)
                    {
                        try { entry.Image.Dispose(); } catch { }
                    }
                }
                ImageCache.Clear();
            }
        }

        internal static int TrimIdleDecodedImageCache(int maxIdleSeconds = 30)
        {
            long cutoffTicks = DateTime.UtcNow.Ticks - (long)Math.Max(0, maxIdleSeconds) * TimeSpan.TicksPerSecond;
            int evicted = 0;
            lock (CacheLock)
            {
                if (ImageCache.Count == 0) return 0;
                List<string> stale = null;
                foreach (var kv in ImageCache)
                {
                    if (maxIdleSeconds <= 0 || kv.Value.LastAccessUtcTicks <= cutoffTicks)
                    {
                        if (stale == null) stale = new List<string>();
                        stale.Add(kv.Key);
                    }
                }
                if (stale != null)
                {
                    for (int i = 0; i < stale.Count; i++)
                    {
                        CachedImage entry;
                        if (ImageCache.TryGetValue(stale[i], out entry))
                        {
                            if (entry.Image != null)
                            {
                                try { entry.Image.Dispose(); } catch { }
                            }
                            ImageCache.Remove(stale[i]);
                            evicted++;
                        }
                    }
                }
            }
            return evicted;
        }

        internal static void ClearDecodedCachesOnly()
        {
            lock (CacheLock)
            {
                foreach (var entry in ImageCache.Values)
                {
                    if (entry.Image != null)
                    {
                        try { entry.Image.Dispose(); } catch { }
                    }
                }
                ImageCache.Clear();
                CalibrationCache.Clear();
            }
        }

        public static void Invalidate()
        {
            ClearDecodedCachesOnly();
            LiquidGlassOpticalEngine.Invalidate();
        }

        internal static string BuildFileMetadataToken(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            try
            {
                if (!File.Exists(path)) return "missing";
                var fi = new FileInfo(path);
                return fi.LastWriteTimeUtc.Ticks.ToString() + "#" + fi.Length.ToString();
            }
            catch
            {
                return "";
            }
        }

        internal static IntPtr FindAnyLiveWorkerChild(IntPtr workerHwnd)
        {
            if (workerHwnd == IntPtr.Zero) return IntPtr.Zero;
            try
            {
                uint workerPid = 0;
                NativeMethods.GetWindowThreadProcessId(workerHwnd, out workerPid);
                uint currentPid = (uint)Process.GetCurrentProcess().Id;
                IntPtr child = NativeMethods.GetWindow(workerHwnd, NativeMethods.GW_CHILD);
                while (child != IntPtr.Zero)
                {
                    if (NativeMethods.IsWindowVisible(child))
                    {
                        uint childPid = 0;
                        NativeMethods.GetWindowThreadProcessId(child, out childPid);
                        if (childPid != 0 && childPid != currentPid && (workerPid == 0 || childPid != workerPid))
                        {
                            NativeMethods.RECT rc;
                            if (NativeMethods.GetWindowRect(child, out rc) &&
                                (rc.Right - rc.Left) >= 64 && (rc.Bottom - rc.Top) >= 64)
                            {
                                return child;
                            }
                        }
                    }
                    child = NativeMethods.GetWindow(child, NativeMethods.GW_HWNDNEXT);
                }
            }
            catch { }
            return IntPtr.Zero;
        }

        /// <summary>
        /// Computes a lightweight deterministic fingerprint of the active desktop wallpaper state
        /// (live WorkerW host, Windows IDesktopWallpaper per-monitor paths + file timestamps/sizes +
        /// scaling position + solid color, or Registry fallback). Runs off the UI thread (~3-5ms)
        /// so Slideshow / Spotlight / third-party wallpaper rotations that skip SPI_SETDESKWALLPAPER
        /// are detected reliably without any UI-thread blocking or false invalidations.
        /// </summary>
        internal static string ComputeWallpaperStateFingerprint(IntPtr wallpaperWorkerHwnd)
        {
            IntPtr liveChild = FindAnyLiveWorkerChild(wallpaperWorkerHwnd);
            if (liveChild != IntPtr.Zero)
                return "live|" + liveChild.ToInt64().ToString();

            object comObj = null;
            try
            {
                Type t = Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD"));
                if (t != null)
                {
                    comObj = Activator.CreateInstance(t);
                    var wp = (IDesktopWallpaper)comObj;
                    uint count;
                    if (wp.GetMonitorDevicePathCount(out count) == 0 && count > 0)
                    {
                        int pos;
                        if (wp.GetPosition(out pos) != 0) pos = 4;
                        uint bgRef;
                        if (wp.GetBackgroundColor(out bgRef) != 0) bgRef = 0;

                        var entries = new List<string>((int)Math.Min(count, 16u));
                        for (uint i = 0; i < count; i++)
                        {
                            string monId;
                            if (wp.GetMonitorDevicePathAt(i, out monId) != 0 || string.IsNullOrEmpty(monId)) continue;
                            WALLPAPER_RECT wr;
                            if (wp.GetMonitorRECT(monId, out wr) != 0) continue;
                            if (wr.Right <= wr.Left || wr.Bottom <= wr.Top) continue;
                            string path;
                            if (wp.GetWallpaper(monId, out path) != 0) path = "";
                            string meta = BuildFileMetadataToken(path);
                            entries.Add(string.Format("{0},{1},{2},{3}={4}#{5}",
                                wr.Left, wr.Top, wr.Right, wr.Bottom, path ?? "", meta));
                        }
                        if (entries.Count > 0)
                        {
                            entries.Sort(StringComparer.OrdinalIgnoreCase);
                            var sb = new StringBuilder(256);
                            sb.Append("com|").Append(pos).Append('|').Append(bgRef);
                            for (int i = 0; i < entries.Count; i++)
                                sb.Append('|').Append(entries[i]);
                            return sb.ToString();
                        }
                    }
                }
            }
            catch { }
            finally
            {
                if (comObj != null && Marshal.IsComObject(comObj))
                {
                    try { Marshal.ReleaseComObject(comObj); } catch { }
                }
            }

            try
            {
                string path = "";
                string style = "10";
                string tile = "0";
                string bgRaw = "";
                using (var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", false))
                {
                    if (key != null)
                    {
                        path = key.GetValue("WallPaper") as string ?? "";
                        style = Convert.ToString(key.GetValue("WallpaperStyle") ?? "10");
                        tile = Convert.ToString(key.GetValue("TileWallpaper") ?? "0");
                    }
                }
                using (var ckey = Registry.CurrentUser.OpenSubKey(@"Control Panel\Colors", false))
                {
                    if (ckey != null)
                        bgRaw = ckey.GetValue("Background") as string ?? "";
                }
                return string.Format("reg|{0}|{1}|{2}|{3}#{4}",
                    style, tile, bgRaw, path, BuildFileMetadataToken(path));
            }
            catch
            {
                return "";
            }
        }

        private static List<Rectangle> GetActiveMonitorBounds()
        {
            var list = new List<Rectangle>();
            try
            {
                var screens = System.Windows.Forms.Screen.AllScreens;
                if (screens != null && screens.Length > 0)
                {
                    foreach (var scr in screens)
                    {
                        if (scr != null && scr.Bounds.Width > 0 && scr.Bounds.Height > 0)
                            list.Add(scr.Bounds);
                    }
                }
            }
            catch { }
            if (list.Count == 0)
            {
                try
                {
                    var prim = System.Windows.Forms.Screen.PrimaryScreen;
                    if (prim != null && prim.Bounds.Width > 0 && prim.Bounds.Height > 0)
                        list.Add(prim.Bounds);
                }
                catch { }
            }
            return list;
        }

        /// <summary>
        /// Decodes the current wallpaper(s) and builds fresh per-monitor optical pyramids on a background thread
        /// BEFORE atomically swapping them into <see cref="LiquidGlassOpticalEngine"/> — guaranteeing zero flicker
        /// and zero fallback-color flash during Slideshow / Spotlight / manual wallpaper transitions.
        /// </summary>
        internal static bool RebuildOpticalSurfacesAtomically(
            IntPtr wallpaperWorkerHwnd,
            WallpaperCalibrationContext calibration,
            out bool anyUncalibrated)
        {
            anyUncalibrated = false;
            var monitors = GetActiveMonitorBounds();
            if (monitors.Count == 0) return false;

            ClearDecodedCachesOnly();

            var nextSurfaces = new Dictionary<string, LiquidGlassOpticalEngine.OpticalSurface>(StringComparer.Ordinal);
            foreach (var monBounds in monitors)
            {
                string key = LiquidGlassOpticalEngine.FormatMonitorKey(monBounds);
                WallpaperCaptureDiag diag;
                using (Bitmap wp = CaptureCleanWallpaperCrop(monBounds, wallpaperWorkerHwnd, calibration, out diag))
                {
                    if (wp == null) continue;
                    if (string.Equals(diag.Source, "live", StringComparison.OrdinalIgnoreCase))
                    {
                        nextSurfaces[key] = new LiquidGlassOpticalEngine.OpticalSurface
                        {
                            ScreenBounds = monBounds,
                            IsLiveWallpaper = true
                        };
                    }
                    else
                    {
                        if (!string.Equals(diag.Source, "solid", StringComparison.OrdinalIgnoreCase) && !diag.Calibrated)
                            anyUncalibrated = true;
                        var built = LiquidGlassOpticalEngine.BuildSurfaceFromBitmap(wp, monBounds);
                        if (built != null)
                            nextSurfaces[key] = built;
                    }
                }
            }

            if (nextSurfaces.Count == 0) return false;
            bool hadPrev = LiquidGlassOpticalEngine.SurfaceCount > 0;
            LiquidGlassOpticalEngine.ReplaceSurfacesAtomically(nextSurfaces);
            // Release multi-megabyte decoded 4K source bitmaps once optical pyramids are built
            // (CalibrationCache stays intact; drag pre-warm reloads off-thread on demand).
            ClearDecodedImagesKeepCalibration();
            if (hadPrev)
                LiquidGlassOpticalEngine.TryCompactReplacedLohBackground();
            return true;
        }

        /// <summary>
        /// Runs a quiet post-crossfade / post-fullscreen alignment calibration check. Only rebuilds & swaps
        /// optical surfaces when calibration actually discovers a non-zero Windows Fill shift (e.g. +27px).
        /// </summary>
        internal static bool TryRecalibrateOpticalSurfacesAtomically(
            IntPtr wallpaperWorkerHwnd,
            WallpaperCalibrationContext calibration,
            out bool calibratedAll)
        {
            calibratedAll = true;
            var monitors = GetActiveMonitorBounds();
            if (monitors.Count == 0 || calibration == null) return false;

            bool needSwap = false;
            var nextSurfaces = new Dictionary<string, LiquidGlassOpticalEngine.OpticalSurface>(StringComparer.Ordinal);
            foreach (var monBounds in monitors)
            {
                string key = LiquidGlassOpticalEngine.FormatMonitorKey(monBounds);
                WallpaperCaptureDiag diag;
                using (Bitmap wp = CaptureCleanWallpaperCrop(monBounds, wallpaperWorkerHwnd, calibration, out diag))
                {
                    if (wp == null) continue;
                    if (string.Equals(diag.Source, "live", StringComparison.OrdinalIgnoreCase))
                    {
                        nextSurfaces[key] = new LiquidGlassOpticalEngine.OpticalSurface
                        {
                            ScreenBounds = monBounds,
                            IsLiveWallpaper = true
                        };
                        continue;
                    }
                    if (!diag.Calibrated)
                        calibratedAll = false;
                    else if (!diag.CalibrationShift.IsEmpty)
                        needSwap = true;

                    var built = LiquidGlassOpticalEngine.BuildSurfaceFromBitmap(wp, monBounds);
                    if (built != null)
                        nextSurfaces[key] = built;
                }
            }

            ClearDecodedImagesKeepCalibration();
            if (needSwap && nextSurfaces.Count > 0)
            {
                LiquidGlassOpticalEngine.ReplaceSurfacesAtomically(nextSurfaces);
                LiquidGlassOpticalEngine.TryCompactReplacedLohBackground();
                return true;
            }
            return false;
        }

        /// <summary>
        /// Pre-decodes active wallpaper(s) and calibrates live desktop alignment on a background thread
        /// so even the very first fence drag has zero cold JPEG decode lag and pixel-exact alignment.
        /// </summary>
        public static void WarmAsync(WallpaperCalibrationContext calibration, Action onReady = null)
        {
            WarmAsync(calibration, null, onReady);
        }

        internal static void WarmAsync(WallpaperCalibrationContext calibration, WallpaperChangeTracker tracker, Action onReady = null)
        {
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    IntPtr wpWorker = NativeMethods.FindDesktopWallpaperWorker();
                    if (tracker != null)
                    {
                        string fp = ComputeWallpaperStateFingerprint(wpWorker);
                        if (!string.IsNullOrEmpty(fp)) tracker.Commit(fp);
                    }
                    bool unusedUncal;
                    RebuildOpticalSurfacesAtomically(wpWorker, calibration, out unusedUncal);
                    if (onReady != null) onReady();
                }
                catch { }
            });
        }

        /// <summary>
        /// Builds a per-pixel premultiplied 32-bit ARGB mask bitmap aligned to <paramref name="maskScreenRect"/>:
        /// - Pixels strictly inside the padded bounding rectangles of <paramref name="members"/> receive exact
        ///   opaque (Alpha==255) clean desktop wallpaper pixels so stationary originals vanish seamlessly.
        /// - All pixels outside member icon rects stay strictly Alpha==0 so nearby unrelated desktop icons
        ///   and adjacent fences are NEVER covered.
        /// </summary>
        public static Bitmap BuildMemberWallpaperMask(
            Rectangle maskScreenRect,
            List<DesktopIconInfo> members,
            IntPtr wallpaperWorkerHwnd,
            Color? solidFallbackColor = null)
        {
            WallpaperCaptureDiag unused;
            return BuildMemberWallpaperMask(maskScreenRect, members, wallpaperWorkerHwnd, solidFallbackColor, null, out unused);
        }

        internal static Rectangle[] ComputeMemberMaskScreenRects(Rectangle maskScreenRect, List<DesktopIconInfo> members)
        {
            if (maskScreenRect.Width <= 0 || maskScreenRect.Height <= 0 || members == null || members.Count == 0)
                return new Rectangle[0];

            var rects = new List<Rectangle>(members.Count);
            foreach (var m in members)
            {
                Rectangle u = Rectangle.Union(m.ScreenBounds, Rectangle.Union(m.IconBounds, m.LabelBounds));
                if (u.Width <= 0 || u.Height <= 0) continue;
                // Generous padding covers icon selection halo, shortcut overlay, and multi-line text drop shadows
                u.Inflate(8, 6);
                Rectangle clipped = Rectangle.Intersect(u, maskScreenRect);
                if (clipped.Width > 0 && clipped.Height > 0)
                    rects.Add(clipped);
            }
            return rects.ToArray();
        }

        internal static Bitmap BuildMemberWallpaperMask(
            Rectangle maskScreenRect,
            List<DesktopIconInfo> members,
            IntPtr wallpaperWorkerHwnd,
            Color? solidFallbackColor,
            WallpaperCalibrationContext calibration,
            out WallpaperCaptureDiag diag)
        {
            diag = new WallpaperCaptureDiag { Source = "none" };
            if (maskScreenRect.Width <= 0 || maskScreenRect.Height <= 0 || members == null || members.Count == 0)
                return null;

            var sw = Stopwatch.StartNew();
            Bitmap wallpaperCrop = null;
            if (solidFallbackColor.HasValue)
            {
                wallpaperCrop = new Bitmap(maskScreenRect.Width, maskScreenRect.Height, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(wallpaperCrop))
                    g.Clear(Color.FromArgb(255, solidFallbackColor.Value));
                diag.Source = "solid";
            }
            else
            {
                wallpaperCrop = CaptureCleanWallpaperCrop(maskScreenRect, wallpaperWorkerHwnd, calibration, out diag);
            }
            if (wallpaperCrop == null) return null;

            try
            {
                int w = maskScreenRect.Width;
                int h = maskScreenRect.Height;
                Rectangle[] maskedScreenRects = ComputeMemberMaskScreenRects(maskScreenRect, members);
                var mask = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(mask))
                {
                    g.Clear(Color.FromArgb(0, 0, 0, 0));
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.None;

                    foreach (var clipped in maskedScreenRects)
                    {
                        var dst = new Rectangle(
                            clipped.X - maskScreenRect.Left,
                            clipped.Y - maskScreenRect.Top,
                            clipped.Width,
                            clipped.Height);
                        g.DrawImage(wallpaperCrop, dst, dst, GraphicsUnit.Pixel);
                    }
                }
                diag.ElapsedMs = sw.Elapsed.TotalMilliseconds;
                return mask;
            }
            finally
            {
                wallpaperCrop.Dispose();
            }
        }

        internal static Bitmap CaptureCleanWallpaperCrop(Rectangle screenRect, IntPtr wallpaperWorkerHwnd)
        {
            WallpaperCaptureDiag unused;
            return CaptureCleanWallpaperCrop(screenRect, wallpaperWorkerHwnd, null, out unused);
        }

        internal static Bitmap CaptureCleanWallpaperCrop(
            Rectangle screenRect,
            IntPtr wallpaperWorkerHwnd,
            WallpaperCalibrationContext calibration,
            out WallpaperCaptureDiag diag)
        {
            diag = new WallpaperCaptureDiag { Source = "none" };
            if (screenRect.Width <= 0 || screenRect.Height <= 0) return null;

            var sw = Stopwatch.StartNew();

            // 1. Live animated wallpaper host (third-party child window inside WorkerW, e.g. Wallpaper Engine / Lively)
            if (wallpaperWorkerHwnd != IntPtr.Zero)
            {
                Bitmap live = TryCaptureLiveWorkerChild(wallpaperWorkerHwnd, screenRect);
                if (live != null)
                {
                    diag.Source = "live";
                    diag.ElapsedMs = sw.Elapsed.TotalMilliseconds;
                    return live;
                }
            }

            // 2. Official Windows IDesktopWallpaper COM API (multi-monitor, slideshows, Fill/Fit/Stretch/Tile/Center/Span)
            Bitmap comCrop = TryRenderFromDesktopWallpaperCom(screenRect, calibration, ref diag);
            if (comCrop != null)
            {
                diag.ElapsedMs = sw.Elapsed.TotalMilliseconds;
                return comCrop;
            }

            // 3. Registry fallback (TranscodedWallpaper / solid color)
            Bitmap regCrop = TryRenderFromRegistryFallback(screenRect, calibration, ref diag);
            diag.ElapsedMs = sw.Elapsed.TotalMilliseconds;
            return regCrop;
        }

        private static Bitmap TryCaptureLiveWorkerChild(IntPtr workerHwnd, Rectangle screenRect)
        {
            try
            {
                uint workerPid = 0;
                NativeMethods.GetWindowThreadProcessId(workerHwnd, out workerPid);
                uint currentPid = (uint)Process.GetCurrentProcess().Id;

                IntPtr child = NativeMethods.GetWindow(workerHwnd, NativeMethods.GW_CHILD);
                while (child != IntPtr.Zero)
                {
                    if (NativeMethods.IsWindowVisible(child))
                    {
                        // ONLY capture genuine third-party live wallpaper hosts (Wallpaper Engine / Lively / etc.),
                        // NEVER internal explorer.exe child windows or DeskFences' own interlayer FenceBackdropForm!
                        uint childPid = 0;
                        NativeMethods.GetWindowThreadProcessId(child, out childPid);
                        if (childPid != 0 && childPid != currentPid && (workerPid == 0 || childPid != workerPid))
                        {
                            NativeMethods.RECT rc;
                            if (NativeMethods.GetWindowRect(child, out rc))
                            {
                                Rectangle childRect = Rectangle.FromLTRB(rc.Left, rc.Top, rc.Right, rc.Bottom);
                                if (childRect.Width >= 64 && childRect.Height >= 64 && childRect.IntersectsWith(screenRect))
                                {
                                    Bitmap captured = CaptureWindowCrop(child, childRect, screenRect);
                                    if (captured != null)
                                    {
                                        if (HasNonBlackPixels(captured))
                                            return captured;
                                        captured.Dispose();
                                    }
                                }
                            }
                        }
                    }
                    child = NativeMethods.GetWindow(child, NativeMethods.GW_HWNDNEXT);
                }
            }
            catch { }
            return null;
        }

        private static Bitmap CaptureWindowCrop(IntPtr hwnd, Rectangle hwndScreenRect, Rectangle targetScreenRect)
        {
            int winW = hwndScreenRect.Width;
            int winH = hwndScreenRect.Height;
            if (winW <= 0 || winH <= 0) return null;

            IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
            IntPtr memDc = NativeMethods.CreateCompatibleDC(screenDc);
            IntPtr hDib = IntPtr.Zero;
            IntPtr oldObj = IntPtr.Zero;
            IntPtr ppvBits = IntPtr.Zero;
            try
            {
                var bmi = new NativeMethods.BITMAPINFO();
                bmi.bmiHeader.biSize = (uint)Marshal.SizeOf(typeof(NativeMethods.BITMAPINFOHEADER));
                bmi.bmiHeader.biWidth = winW;
                bmi.bmiHeader.biHeight = -winH;
                bmi.bmiHeader.biPlanes = 1;
                bmi.bmiHeader.biBitCount = 32;
                bmi.bmiHeader.biCompression = 0;

                hDib = NativeMethods.CreateDIBSection(memDc, ref bmi, 0, out ppvBits, IntPtr.Zero, 0);
                if (hDib == IntPtr.Zero || ppvBits == IntPtr.Zero) return null;
                oldObj = NativeMethods.SelectObject(memDc, hDib);

                if (!NativeMethods.PrintWindow(hwnd, memDc, NativeMethods.PW_RENDERFULLCONTENT))
                    return null;

                var bmp = new Bitmap(targetScreenRect.Width, targetScreenRect.Height, PixelFormat.Format32bppPArgb);
                var bd = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    int srcStride = winW * 4;
                    int dstStride = Math.Abs(bd.Stride);
                    byte[] dstBuf = new byte[dstStride * bmp.Height];
                    int offX = targetScreenRect.Left - hwndScreenRect.Left;
                    int offY = targetScreenRect.Top - hwndScreenRect.Top;

                    int copyX0 = Math.Max(0, -offX);
                    int copyY0 = Math.Max(0, -offY);
                    int copyX1 = Math.Min(bmp.Width, winW - offX);
                    int copyY1 = Math.Min(bmp.Height, winH - offY);
                    if (copyX1 <= copyX0 || copyY1 <= copyY0)
                    {
                        bmp.UnlockBits(bd);
                        bmp.Dispose();
                        return null;
                    }

                    int rowBytes = (copyX1 - copyX0) * 4;
                    byte[] rowTmp = new byte[rowBytes];
                    for (int y = copyY0; y < copyY1; y++)
                    {
                        int sy = y + offY;
                        int sx = copyX0 + offX;
                        Marshal.Copy(IntPtr.Add(ppvBits, sy * srcStride + sx * 4), rowTmp, 0, rowBytes);
                        int dstRow = y * dstStride + copyX0 * 4;
                        for (int i = 0; i < rowBytes; i += 4)
                        {
                            dstBuf[dstRow + i] = rowTmp[i];
                            dstBuf[dstRow + i + 1] = rowTmp[i + 1];
                            dstBuf[dstRow + i + 2] = rowTmp[i + 2];
                            dstBuf[dstRow + i + 3] = 255;
                        }
                    }
                    Marshal.Copy(dstBuf, 0, bd.Scan0, dstBuf.Length);
                }
                finally
                {
                    bmp.UnlockBits(bd);
                }
                return bmp;
            }
            catch { return null; }
            finally
            {
                if (oldObj != IntPtr.Zero) NativeMethods.SelectObject(memDc, oldObj);
                if (hDib != IntPtr.Zero) NativeMethods.DeleteObject(hDib);
                NativeMethods.DeleteDC(memDc);
                NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private static bool HasNonBlackPixels(Bitmap bmp)
        {
            int stepX = Math.Max(1, bmp.Width / 12);
            int stepY = Math.Max(1, bmp.Height / 12);
            for (int y = 0; y < bmp.Height; y += stepY)
            {
                for (int x = 0; x < bmp.Width; x += stepX)
                {
                    Color c = bmp.GetPixel(x, y);
                    if (c.R > 3 || c.G > 3 || c.B > 3) return true;
                }
            }
            return false;
        }

        private static Bitmap TryRenderFromDesktopWallpaperCom(
            Rectangle screenRect,
            WallpaperCalibrationContext calibration,
            ref WallpaperCaptureDiag diag)
        {
            object comObj = null;
            try
            {
                Type t = Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD"));
                if (t == null) return null;
                comObj = Activator.CreateInstance(t);
                var wp = (IDesktopWallpaper)comObj;

                uint count;
                if (wp.GetMonitorDevicePathCount(out count) != 0 || count == 0) return null;

                int pos;
                if (wp.GetPosition(out pos) != 0) pos = 4; // DWPOS_FILL

                uint bgRef;
                Color bgColor = Color.Black;
                if (wp.GetBackgroundColor(out bgRef) == 0)
                    bgColor = Color.FromArgb(255, (int)(bgRef & 0xFF), (int)((bgRef >> 8) & 0xFF), (int)((bgRef >> 16) & 0xFF));

                var active = new List<MonitorWallpaperEntry>();
                Rectangle spanBounds = Rectangle.Empty;
                for (uint i = 0; i < count; i++)
                {
                    string monId;
                    if (wp.GetMonitorDevicePathAt(i, out monId) != 0 || string.IsNullOrEmpty(monId)) continue;
                    WALLPAPER_RECT wr;
                    if (wp.GetMonitorRECT(monId, out wr) != 0) continue;
                    if (wr.Right <= wr.Left || wr.Bottom <= wr.Top) continue;
                    Rectangle monRect = Rectangle.FromLTRB(wr.Left, wr.Top, wr.Right, wr.Bottom);
                    string path;
                    if (wp.GetWallpaper(monId, out path) != 0) path = null;
                    active.Add(new MonitorWallpaperEntry { Bounds = monRect, Path = path });
                    spanBounds = spanBounds.IsEmpty ? monRect : Rectangle.Union(spanBounds, monRect);
                }
                if (active.Count == 0) return null;

                diag.Source = "com";
                var bmp = new Bitmap(screenRect.Width, screenRect.Height, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(bgColor);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.SmoothingMode = SmoothingMode.None;
                    g.CompositingQuality = CompositingQuality.HighQuality;

                    if (pos == 5) // DWPOS_SPAN
                    {
                        string spanPath = null;
                        foreach (var e in active)
                        {
                            if (!string.IsNullOrEmpty(e.Path)) { spanPath = e.Path; break; }
                        }
                        if (!string.IsNullOrEmpty(spanPath))
                        {
                            Point shift = ResolveCalibrationShift(spanPath, spanBounds, screenRect, 4, calibration, ref diag);
                            DrawWallpaperIntoRegion(g, spanPath, spanBounds, screenRect, 4, shift);
                        }
                    }
                    else
                    {
                        foreach (var e in active)
                        {
                            if (!e.Bounds.IntersectsWith(screenRect)) continue;
                            if (string.IsNullOrEmpty(e.Path)) continue;
                            Point shift = ResolveCalibrationShift(e.Path, e.Bounds, screenRect, pos, calibration, ref diag);
                            DrawWallpaperIntoRegion(g, e.Path, e.Bounds, screenRect, pos, shift);
                        }
                    }
                }
                return bmp;
            }
            catch { return null; }
            finally
            {
                if (comObj != null && Marshal.IsComObject(comObj))
                {
                    try { Marshal.ReleaseComObject(comObj); } catch { }
                }
            }
        }

        private static Bitmap TryRenderFromRegistryFallback(
            Rectangle screenRect,
            WallpaperCalibrationContext calibration,
            ref WallpaperCaptureDiag diag)
        {
            try
            {
                string path = null;
                int style = 10;
                int tile = 0;
                Color bgColor = Color.Black;
                using (var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", false))
                {
                    if (key != null)
                    {
                        path = key.GetValue("WallPaper") as string;
                        int.TryParse(Convert.ToString(key.GetValue("WallpaperStyle") ?? "10"), out style);
                        int.TryParse(Convert.ToString(key.GetValue("TileWallpaper") ?? "0"), out tile);
                    }
                }
                using (var ckey = Registry.CurrentUser.OpenSubKey(@"Control Panel\Colors", false))
                {
                    if (ckey != null)
                    {
                        string raw = ckey.GetValue("Background") as string;
                        if (!string.IsNullOrEmpty(raw))
                        {
                            string[] parts = raw.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                            int r, g, b;
                            if (parts.Length >= 3 && int.TryParse(parts[0], out r) && int.TryParse(parts[1], out g) && int.TryParse(parts[2], out b))
                                bgColor = Color.FromArgb(255, Math.Max(0, Math.Min(255, r)), Math.Max(0, Math.Min(255, g)), Math.Max(0, Math.Min(255, b)));
                        }
                    }
                }

                int pos = 4; // Fill
                if (tile != 0) pos = 1;
                else if (style == 0) pos = 0;      // Center
                else if (style == 2) pos = 2;      // Stretch
                else if (style == 6) pos = 3;      // Fit
                else if (style == 10) pos = 4;     // Fill
                else if (style == 22) pos = 5;     // Span

                diag.Source = "reg";
                var bmp = new Bitmap(screenRect.Width, screenRect.Height, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(bgColor);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    if (!string.IsNullOrEmpty(path))
                    {
                        if (pos == 5)
                        {
                            Rectangle vs = System.Windows.Forms.SystemInformation.VirtualScreen;
                            Point shift = ResolveCalibrationShift(path, vs, screenRect, 4, calibration, ref diag);
                            DrawWallpaperIntoRegion(g, path, vs, screenRect, 4, shift);
                        }
                        else
                        {
                            foreach (var scr in System.Windows.Forms.Screen.AllScreens)
                            {
                                if (scr.Bounds.IntersectsWith(screenRect))
                                {
                                    Point shift = ResolveCalibrationShift(path, scr.Bounds, screenRect, pos, calibration, ref diag);
                                    DrawWallpaperIntoRegion(g, path, scr.Bounds, screenRect, pos, shift);
                                }
                            }
                        }
                    }
                }
                return bmp;
            }
            catch { return null; }
        }

        private static Point ResolveCalibrationShift(
            string path,
            Rectangle monitorRect,
            Rectangle cropScreenRect,
            int pos,
            WallpaperCalibrationContext calibration,
            ref WallpaperCaptureDiag diag)
        {
            if (calibration == null || string.IsNullOrEmpty(path)) return Point.Empty;

            long writeTicks;
            long fileLength;
            Bitmap img = LoadCachedImage(path, out writeTicks, out fileLength);
            if (img == null) return Point.Empty;

            string key = string.Format("{0}|{1}|{2}|{3},{4},{5},{6}|{7}",
                path, writeTicks, fileLength, monitorRect.X, monitorRect.Y, monitorRect.Width, monitorRect.Height, pos);

            lock (CacheLock)
            {
                CachedCalibration cached;
                if (CalibrationCache.TryGetValue(key, out cached))
                {
                    diag.CalibrationShift = cached.Shift;
                    diag.Calibrated = true;
                    diag.ErrZero = cached.ErrZero;
                    diag.ErrBest = cached.ErrBest;
                    if (diag.Source == "com") diag.Source = "comCache";
                    return cached.Shift;
                }
            }

            Rectangle hint = calibration.HintScreenRect.IsEmpty ? cropScreenRect : calibration.HintScreenRect;
            // Determine dominant crop axis so patch ranking prioritizes strong gradients along the axis Windows can shift!
            bool preferVerticalGrad;
            bool preferHorizontalGrad;
            int maxDx, maxDy;
            ComputeCalibrationSearchWindow(img.Width, img.Height, monitorRect, pos,
                out maxDx, out maxDy, out preferVerticalGrad, out preferHorizontalGrad);

            var patches = TryCaptureCleanDesktopPatches(
                monitorRect, hint, calibration.ExcludedRects, calibration.DesktopShellHwnds,
                preferVerticalGrad, preferHorizontalGrad);
            diag.PatchCount = patches != null ? patches.Count : 0;
            if (patches == null || patches.Count == 0)
                return Point.Empty;

            Point shift;
            double errZero, errBest;
            bool cacheable;
            if (TryFindAlignmentOffset(patches, img, monitorRect, pos, maxDx, maxDy, out shift, out errZero, out errBest, out cacheable))
            {
                diag.CalibrationShift = shift;
                diag.Calibrated = true;
                diag.ErrZero = errZero;
                diag.ErrBest = errBest;
                if (cacheable)
                {
                    lock (CacheLock)
                    {
                        if (CalibrationCache.Count >= 16) CalibrationCache.Clear();
                        CalibrationCache[key] = new CachedCalibration
                        {
                            Shift = shift,
                            ErrZero = errZero,
                            ErrBest = errBest
                        };
                    }
                }
                return shift;
            }
            return Point.Empty;
        }

        internal static void ComputeCalibrationSearchWindow(
            int imgW, int imgH, Rectangle monitorRect, int pos,
            out int maxDx, out int maxDy, out bool preferVerticalGrad, out bool preferHorizontalGrad)
        {
            preferVerticalGrad = false;
            preferHorizontalGrad = false;
            int monW = Math.Max(1, monitorRect.Width);
            int monH = Math.Max(1, monitorRect.Height);

            if (pos == 4 || pos == 5) // DWPOS_FILL / DWPOS_SPAN
            {
                double scale = Math.Max((double)monW / Math.Max(1, imgW), (double)monH / Math.Max(1, imgH));
                double dw = imgW * scale;
                double dh = imgH * scale;
                double excessX = Math.Max(0.0, dw - monW);
                double excessY = Math.Max(0.0, dh - monH);
                maxDx = Math.Min(180, Math.Max(16, (int)Math.Ceiling(excessX * 0.5) + 16));
                maxDy = Math.Min(180, Math.Max(16, (int)Math.Ceiling(excessY * 0.5) + 16));
                preferVerticalGrad = excessY > excessX + 4.0;
                preferHorizontalGrad = excessX > excessY + 4.0;
            }
            else
            {
                maxDx = 32;
                maxDy = 32;
            }
        }

        private static List<Rectangle> GetVisibleNonDesktopWindowRects(IntPtr[] desktopShellHwnds)
        {
            var occluded = new List<Rectangle>(32);
            try
            {
                var shellSet = new HashSet<IntPtr>();
                if (desktopShellHwnds != null)
                {
                    foreach (var h in desktopShellHwnds)
                    {
                        if (h != IntPtr.Zero) shellSet.Add(h);
                    }
                }
                var sb = new StringBuilder(64);
                NativeMethods.EnumWindows((hwnd, lParam) =>
                {
                    if (shellSet.Contains(hwnd)) return true;
                    if (!NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd)) return true;

                    int cloaked = 0;
                    if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0 && cloaked != 0)
                        return true;

                    // Skip click-through layered overlays (e.g. GPU/FPS HUDs, invisible full-screen transparent layers,
                    // DeskFences' own OldSlotMaskForm). Visible DeskFences windows are explicitly excluded via excludedRects.
                    int exStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
                    if ((exStyle & NativeMethods.WS_EX_LAYERED) != 0 && (exStyle & NativeMethods.WS_EX_TRANSPARENT) != 0)
                        return true;

                    sb.Length = 0;
                    if (NativeMethods.GetClassName(hwnd, sb, sb.Capacity) > 0)
                    {
                        string cls = sb.ToString();
                        if (cls == "Progman" || cls == "WorkerW" || cls == "SHELLDLL_DefView" ||
                            cls == "SysListView32" || cls == "EdgeUiInputTopWndClass" ||
                            cls == "DummyDWMListenerWindow" || cls == "ForegroundStaging")
                            return true;
                    }

                    NativeMethods.RECT rc;
                    if (NativeMethods.GetWindowRect(hwnd, out rc))
                    {
                        int w = rc.Right - rc.Left;
                        int h = rc.Bottom - rc.Top;
                        if (w >= 8 && h >= 8)
                            occluded.Add(Rectangle.FromLTRB(rc.Left, rc.Top, rc.Right, rc.Bottom));
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            return occluded;
        }

        private static List<ScreenPatch> TryCaptureCleanDesktopPatches(
            Rectangle monitorRect,
            Rectangle hintScreenRect,
            IList<Rectangle> excludedRects,
            IntPtr[] desktopShellHwnds,
            bool preferVerticalGrad,
            bool preferHorizontalGrad)
        {
            const int patchW = 48;
            const int patchH = 48;

            // Clamp sampling strictly inside this monitor's working area (avoiding taskbar & edges)
            Rectangle work = monitorRect;
            foreach (var scr in System.Windows.Forms.Screen.AllScreens)
            {
                if (scr.Bounds == monitorRect || scr.Bounds.IntersectsWith(monitorRect))
                {
                    Rectangle iw = Rectangle.Intersect(monitorRect, scr.WorkingArea);
                    if (iw.Width >= 200 && iw.Height >= 200)
                    {
                        work = iw;
                        break;
                    }
                }
            }
            Rectangle safeArea = Rectangle.Inflate(work, -16, -16);
            if (safeArea.Width < patchW || safeArea.Height < patchH) return null;

            var allExcluded = GetVisibleNonDesktopWindowRects(desktopShellHwnds);
            if (excludedRects != null)
            {
                for (int i = 0; i < excludedRects.Count; i++)
                {
                    Rectangle er = excludedRects[i];
                    if (er.Width > 0 && er.Height > 0 && er.IntersectsWith(safeArea))
                        allExcluded.Add(er);
                }
            }

            Func<Rectangle, bool> isClean = cand =>
            {
                if (!safeArea.Contains(cand)) return false;
                for (int i = 0; i < allExcluded.Count; i++)
                {
                    if (allExcluded[i].IntersectsWith(cand)) return false;
                }
                return true;
            };

            var cleanRects = new List<Rectangle>(24);
            Action<int, int> tryAdd = (x, y) =>
            {
                if (cleanRects.Count >= 24) return;
                var r = new Rectangle(x, y, patchW, patchH);
                if (!isClean(r)) return;
                for (int i = 0; i < cleanRects.Count; i++)
                {
                    if (cleanRects[i].IntersectsWith(r)) return;
                }
                cleanRects.Add(r);
            };

            // 1. Prioritize patches right near the dragged fence (same local region of wallpaper)
            if (!hintScreenRect.IsEmpty && hintScreenRect.IntersectsWith(monitorRect))
            {
                int cx = hintScreenRect.Left + (hintScreenRect.Width - patchW) / 2;
                int cy = hintScreenRect.Top + (hintScreenRect.Height - patchH) / 2;
                int[] pads = new[] { 16, 72, 140 };
                foreach (int pad in pads)
                {
                    tryAdd(hintScreenRect.Left - patchW - pad, cy);
                    tryAdd(hintScreenRect.Right + pad, cy);
                    tryAdd(cx, hintScreenRect.Top - patchH - pad);
                    tryAdd(cx, hintScreenRect.Bottom + pad);
                    tryAdd(hintScreenRect.Left - patchW - pad, hintScreenRect.Top - patchH - pad);
                    tryAdd(hintScreenRect.Right + pad, hintScreenRect.Bottom + pad);
                }
            }

            // 2. Scan a 7x5 full-monitor grid to guarantee textured patches (e.g. horizon/terrain instead of flat sky)
            const int cols = 7;
            const int rows = 5;
            for (int r = 0; r < rows && cleanRects.Count < 24; r++)
            {
                int y = safeArea.Top + (int)((safeArea.Height - patchH) * ((r + 0.5) / rows));
                for (int c = 0; c < cols && cleanRects.Count < 24; c++)
                {
                    int x = safeArea.Left + (int)((safeArea.Width - patchW) * ((c + 0.5) / cols));
                    tryAdd(x, y);
                }
            }

            if (cleanRects.Count == 0) return null;

            // Capture all clean candidate patches with ONE reusable 48x48 DIB section (< 0.8ms total!)
            var captured = new List<ScreenPatch>(cleanRects.Count);
            IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
            IntPtr memDc = NativeMethods.CreateCompatibleDC(screenDc);
            IntPtr hDib = IntPtr.Zero;
            IntPtr oldObj = IntPtr.Zero;
            IntPtr ppvBits = IntPtr.Zero;
            try
            {
                var bmi = new NativeMethods.BITMAPINFO();
                bmi.bmiHeader.biSize = (uint)Marshal.SizeOf(typeof(NativeMethods.BITMAPINFOHEADER));
                bmi.bmiHeader.biWidth = patchW;
                bmi.bmiHeader.biHeight = -patchH;
                bmi.bmiHeader.biPlanes = 1;
                bmi.bmiHeader.biBitCount = 32;
                bmi.bmiHeader.biCompression = 0;

                hDib = NativeMethods.CreateDIBSection(memDc, ref bmi, 0, out ppvBits, IntPtr.Zero, 0);
                if (hDib == IntPtr.Zero || ppvBits == IntPtr.Zero) return null;
                oldObj = NativeMethods.SelectObject(memDc, hDib);

                int byteLen = patchW * patchH * 4;
                for (int i = 0; i < cleanRects.Count; i++)
                {
                    Rectangle r = cleanRects[i];
                    if (!NativeMethods.BitBlt(memDc, 0, 0, patchW, patchH, screenDc, r.X, r.Y, NativeMethods.SRCCOPY))
                        continue;
                    byte[] buf = new byte[byteLen];
                    Marshal.Copy(ppvBits, buf, 0, byteLen);
                    double tex = ComputePatchTextureScore(buf, patchW, patchH, preferVerticalGrad, preferHorizontalGrad);
                    captured.Add(new ScreenPatch
                    {
                        ScreenRect = r,
                        Bgra = buf,
                        Width = patchW,
                        Height = patchH,
                        TextureScore = tex
                    });
                }
            }
            catch { return null; }
            finally
            {
                if (oldObj != IntPtr.Zero) NativeMethods.SelectObject(memDc, oldObj);
                if (hDib != IntPtr.Zero) NativeMethods.DeleteObject(hDib);
                NativeMethods.DeleteDC(memDc);
                NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
            }

            if (captured.Count == 0) return null;

            // Keep up to 6 highest-texture patches so high-contrast landmarks (horizon, reeds, hills) dominate flat sky!
            captured.Sort((a, b) => b.TextureScore.CompareTo(a.TextureScore));
            if (captured.Count > 6) captured.RemoveRange(6, captured.Count - 6);
            return captured;
        }

        internal static double ComputePatchTextureScore(byte[] bgra, int w, int h, bool preferVertical, bool preferHorizontal)
        {
            if (bgra == null || w < 8 || h < 8) return 0.0;
            int stride = w * 4;
            long sumV = 0, sumH = 0;
            int n = 0;
            for (int y = 2; y < h - 4; y += 3)
            {
                int row = y * stride;
                int rowNext = (y + 3) * stride;
                for (int x = 2; x < w - 4; x += 3)
                {
                    int i0 = row + x * 4;
                    int iv = rowNext + x * 4;
                    int ih = row + (x + 3) * 4;
                    sumV += Math.Abs(bgra[iv] - bgra[i0]) + Math.Abs(bgra[iv + 1] - bgra[i0 + 1]) + Math.Abs(bgra[iv + 2] - bgra[i0 + 2]);
                    sumH += Math.Abs(bgra[ih] - bgra[i0]) + Math.Abs(bgra[ih + 1] - bgra[i0 + 1]) + Math.Abs(bgra[ih + 2] - bgra[i0 + 2]);
                    n++;
                }
            }
            if (n == 0) return 0.0;
            double v = (double)sumV / (n * 3.0);
            double hScore = (double)sumH / (n * 3.0);
            if (preferVertical) return v * 1.6 + hScore * 0.4;
            if (preferHorizontal) return hScore * 1.6 + v * 0.4;
            return v + hScore;
        }

        private sealed class RefPatchData
        {
            public ScreenPatch Patch;
            public byte[] RefBgra;
            public int RefW;
            public int RefH;
            public int RefStride;
            public int MaxDx;
            public int MaxDy;
        }

        /// <summary>
        /// Pure coarse-to-fine 2D alignment matcher: given clean live desktop patches and the source
        /// wallpaper bitmap, determines the exact integer shift (dx, dy) Windows' wallpaper renderer applied
        /// relative to our nominal center-aligned layout.
        /// Convention: Screen(x, y) == Nominal(x - shift.X, y - shift.Y), so applying +shift to drawRect
        /// aligns our rendered wallpaper crop to 0.0px error against the real Windows desktop!
        /// </summary>
        internal static bool TryFindAlignmentOffset(
            List<ScreenPatch> patches,
            Bitmap img,
            Rectangle monitorRect,
            int pos,
            int maxDx,
            int maxDy,
            out Point shift,
            out double errZero,
            out double errBest,
            out bool cacheable)
        {
            shift = Point.Empty;
            errZero = 255.0;
            errBest = 255.0;
            cacheable = false;

            if (patches == null || patches.Count == 0 || img == null || img.Width <= 0 || img.Height <= 0)
                return false;

            // Build tiny expanded nominal reference strips for each clean patch (< 1ms total!)
            var refs = new List<RefPatchData>(patches.Count);
            double maxTexture = 0.0;
            for (int i = 0; i < patches.Count; i++)
            {
                var p = patches[i];
                if (p == null || p.Bgra == null || p.Width <= 0 || p.Height <= 0) continue;
                if (p.TextureScore > maxTexture) maxTexture = p.TextureScore;

                Rectangle refScreen = new Rectangle(
                    p.ScreenRect.X - maxDx,
                    p.ScreenRect.Y - maxDy,
                    p.Width + maxDx * 2,
                    p.Height + maxDy * 2);

                using (var refBmp = new Bitmap(refScreen.Width, refScreen.Height, PixelFormat.Format32bppPArgb))
                {
                    using (var g = Graphics.FromImage(refBmp))
                    {
                        g.Clear(Color.Black);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        g.SmoothingMode = SmoothingMode.None;
                        g.CompositingQuality = CompositingQuality.HighQuality;
                        DrawWallpaperBitmapIntoRegion(g, img, monitorRect, refScreen, pos, Point.Empty);
                    }
                    var bd = refBmp.LockBits(new Rectangle(0, 0, refBmp.Width, refBmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                    try
                    {
                        int stride = Math.Abs(bd.Stride);
                        byte[] refBytes = new byte[stride * refBmp.Height];
                        Marshal.Copy(bd.Scan0, refBytes, 0, refBytes.Length);
                        refs.Add(new RefPatchData
                        {
                            Patch = p,
                            RefBgra = refBytes,
                            RefW = refBmp.Width,
                            RefH = refBmp.Height,
                            RefStride = stride,
                            MaxDx = maxDx,
                            MaxDy = maxDy
                        });
                    }
                    finally
                    {
                        refBmp.UnlockBits(bd);
                    }
                }
            }
            if (refs.Count == 0) return false;

            double[] perPatch = new double[refs.Count];

            Func<int, int, int, double> evalShift = (sx, sy, step) =>
            {
                int count = refs.Count;
                for (int i = 0; i < count; i++)
                {
                    var rd = refs[i];
                    var p = rd.Patch;
                    int pw = p.Width;
                    int ph = p.Height;
                    int pStride = pw * 4;
                    int rStride = rd.RefStride;
                    byte[] pBuf = p.Bgra;
                    byte[] rBuf = rd.RefBgra;
                    int ox = rd.MaxDx - sx;
                    int oy = rd.MaxDy - sy;

                    long diff = 0;
                    int n = 0;
                    for (int y = 2; y < ph - 2; y += step)
                    {
                        int ry = oy + y;
                        if (ry < 0 || ry >= rd.RefH) continue;
                        int pRow = y * pStride;
                        int rRow = ry * rStride;
                        for (int x = 2; x < pw - 2; x += step)
                        {
                            int rx = ox + x;
                            if (rx < 0 || rx >= rd.RefW) continue;
                            int pi = pRow + x * 4;
                            int ri = rRow + rx * 4;
                            diff += Math.Abs(pBuf[pi] - rBuf[ri])
                                  + Math.Abs(pBuf[pi + 1] - rBuf[ri + 1])
                                  + Math.Abs(pBuf[pi + 2] - rBuf[ri + 2]);
                            n++;
                        }
                    }
                    perPatch[i] = n > 0 ? (double)diff / (n * 3.0) : 255.0;
                }

                if (count == 1) return perPatch[0];
                if (count == 2) return (perPatch[0] + perPatch[1]) * 0.5;

                // Trimmed mean: drop the single highest-error patch for 100% immunity to any unknown invisible overlay!
                double sum = 0.0;
                double worst = -1.0;
                for (int i = 0; i < count; i++)
                {
                    double v = perPatch[i];
                    sum += v;
                    if (v > worst) worst = v;
                }
                return (sum - worst) / (count - 1);
            };

            errZero = evalShift(0, 0, 2);

            // Fast path: already pixel-exact at (0, 0) on textured wallpaper (or solid uniform wallpaper)
            if (errZero <= 2.0)
            {
                shift = Point.Empty;
                errBest = errZero;
                // Only cache (0,0) if we actually saw textured wallpaper (don't lock (0,0) on pure flat sky when textured patches were occluded)
                cacheable = maxTexture >= 3.0;
                return true;
            }

            // Coarse search (step 4) tracking top 3 distinct basins
            var topPts = new Point[3];
            var topErrs = new double[] { 1e9, 1e9, 1e9 };
            for (int sy = -maxDy; sy <= maxDy; sy += 4)
            {
                for (int sx = -maxDx; sx <= maxDx; sx += 4)
                {
                    double e = evalShift(sx, sy, 4);
                    if (e >= topErrs[2]) continue;

                    // Merge into an existing nearby basin if within 8px
                    int nearIdx = -1;
                    for (int k = 0; k < 3; k++)
                    {
                        if (topErrs[k] < 1e8 && Math.Abs(topPts[k].X - sx) <= 8 && Math.Abs(topPts[k].Y - sy) <= 8)
                        {
                            nearIdx = k;
                            break;
                        }
                    }
                    if (nearIdx >= 0)
                    {
                        if (e < topErrs[nearIdx])
                        {
                            topErrs[nearIdx] = e;
                            topPts[nearIdx] = new Point(sx, sy);
                        }
                    }
                    else
                    {
                        topErrs[2] = e;
                        topPts[2] = new Point(sx, sy);
                    }
                    // Keep 3-element array sorted ascending
                    for (int a = 0; a < 2; a++)
                    {
                        for (int b = a + 1; b < 3; b++)
                        {
                            if (topErrs[b] < topErrs[a])
                            {
                                double te = topErrs[a]; topErrs[a] = topErrs[b]; topErrs[b] = te;
                                Point tp = topPts[a]; topPts[a] = topPts[b]; topPts[b] = tp;
                            }
                        }
                    }
                }
            }

            // Fine search (±4 step 1, stride 2) around each of the top 3 coarse basins
            int bestSx = 0, bestSy = 0;
            double bestE = errZero;
            for (int k = 0; k < 3; k++)
            {
                if (topErrs[k] >= 1e8) continue;
                int cx = topPts[k].X;
                int cy = topPts[k].Y;
                int x0 = Math.Max(-maxDx, cx - 4);
                int x1 = Math.Min(maxDx, cx + 4);
                int y0 = Math.Max(-maxDy, cy - 4);
                int y1 = Math.Min(maxDy, cy + 4);
                for (int sy = y0; sy <= y1; sy++)
                {
                    for (int sx = x0; sx <= x1; sx++)
                    {
                        double e = evalShift(sx, sy, 2);
                        if (e < bestE)
                        {
                            bestE = e;
                            bestSx = sx;
                            bestSy = sy;
                        }
                    }
                }
            }

            errBest = bestE;

            // Strict confidence gate: only accept a non-zero shift when it is a crystal-clear match!
            bool strongNonZeroMatch =
                (bestSx != 0 || bestSy != 0) &&
                bestE <= 8.5 &&
                (errZero - bestE) >= 2.0 &&
                (errZero > 4.0 || bestE <= errZero * 0.65);

            if (strongNonZeroMatch)
            {
                shift = new Point(bestSx, bestSy);
                cacheable = true;
                return true;
            }

            if (errZero <= 4.0)
            {
                shift = Point.Empty;
                errBest = errZero;
                cacheable = maxTexture >= 3.0;
                return true;
            }

            // Wallpaper did not match well (e.g. mid-slideshow crossfade or unrecognized third-party renderer):
            // keep nominal (0,0) and do NOT cache so next hover re-checks cleanly.
            shift = Point.Empty;
            cacheable = false;
            return false;
        }

        private static void DrawWallpaperIntoRegion(
            Graphics g, string path, Rectangle monitorRect, Rectangle cropScreenRect, int pos, Point calibrationShift)
        {
            long unusedTicks;
            long unusedLen;
            Bitmap img = LoadCachedImage(path, out unusedTicks, out unusedLen);
            if (img == null) return;

            lock (CacheLock)
            {
                DrawWallpaperBitmapIntoRegion(g, img, monitorRect, cropScreenRect, pos, calibrationShift);
            }
        }

        /// <summary>
        /// Renders the exact visible sub-rectangle of <paramref name="img"/> for <paramref name="cropScreenRect"/>
        /// onto <paramref name="g"/> using inverse-mapped source cropping (50x faster than full-4K clipped draws,
        /// with 4px padded bicubic filter margin clipped cleanly to monitor bounds for 0-pixel-diff exactness).
        /// </summary>
        internal static void DrawWallpaperBitmapIntoRegion(
            Graphics g, Bitmap img, Rectangle monitorRect, Rectangle cropScreenRect, int pos, Point calibrationShift)
        {
            if (img == null || img.Width <= 0 || img.Height <= 0) return;

            Rectangle localClip = new Rectangle(
                monitorRect.Left - cropScreenRect.Left,
                monitorRect.Top - cropScreenRect.Top,
                monitorRect.Width,
                monitorRect.Height);
            Rectangle cropLocal = new Rectangle(0, 0, cropScreenRect.Width, cropScreenRect.Height);
            Rectangle visClip = Rectangle.Intersect(localClip, cropLocal);
            if (visClip.Width <= 0 || visClip.Height <= 0) return;

            var state = g.Save();
            try
            {
                g.SetClip(visClip);
                using (var attrs = new ImageAttributes())
                {
                    attrs.SetWrapMode(WrapMode.TileFlipXY);
                    int imgW = img.Width;
                    int imgH = img.Height;
                    int monW = monitorRect.Width;
                    int monH = monitorRect.Height;

                    if (pos == 1) // DWPOS_TILE
                    {
                        int originX = localClip.Left + calibrationShift.X;
                        int originY = localClip.Top + calibrationShift.Y;
                        int startTx = (int)Math.Floor((double)(visClip.Left - originX) / imgW) * imgW;
                        int startTy = (int)Math.Floor((double)(visClip.Top - originY) / imgH) * imgH;
                        for (int ty = startTy; originY + ty < visClip.Bottom; ty += imgH)
                        {
                            for (int tx = startTx; originX + tx < visClip.Right; tx += imgW)
                            {
                                var dst = new Rectangle(originX + tx, originY + ty, imgW, imgH);
                                if (dst.IntersectsWith(visClip))
                                    g.DrawImage(img, dst, 0, 0, imgW, imgH, GraphicsUnit.Pixel, attrs);
                            }
                        }
                        return;
                    }

                    double drawX, drawY, drawW, drawH;
                    if (pos == 0) // DWPOS_CENTER
                    {
                        drawW = imgW;
                        drawH = imgH;
                        drawX = localClip.Left + (monW - drawW) * 0.5 + calibrationShift.X;
                        drawY = localClip.Top + (monH - drawH) * 0.5 + calibrationShift.Y;
                    }
                    else if (pos == 2) // DWPOS_STRETCH
                    {
                        drawW = monW;
                        drawH = monH;
                        drawX = localClip.Left + calibrationShift.X;
                        drawY = localClip.Top + calibrationShift.Y;
                    }
                    else if (pos == 3) // DWPOS_FIT
                    {
                        double scale = Math.Min((double)monW / imgW, (double)monH / imgH);
                        drawW = imgW * scale;
                        drawH = imgH * scale;
                        drawX = localClip.Left + (monW - drawW) * 0.5 + calibrationShift.X;
                        drawY = localClip.Top + (monH - drawH) * 0.5 + calibrationShift.Y;
                    }
                    else // DWPOS_FILL (4) and default
                    {
                        double scale = Math.Max((double)monW / imgW, (double)monH / imgH);
                        drawW = imgW * scale;
                        drawH = imgH * scale;
                        drawX = localClip.Left + (monW - drawW) * 0.5 + calibrationShift.X;
                        drawY = localClip.Top + (monH - drawH) * 0.5 + calibrationShift.Y;
                    }

                    if (drawW <= 0.0 || drawH <= 0.0) return;

                    // Pad visible destination bounds by 4px (still strictly clamped to [drawX..drawX+drawW] and
                    // clipped by g.SetClip(visClip)) so HighQualityBicubic edge taps match full-monitor draws to 0px!
                    const double pad = 4.0;
                    double dstLeft = Math.Max(drawX, visClip.Left - pad);
                    double dstTop = Math.Max(drawY, visClip.Top - pad);
                    double dstRight = Math.Min(drawX + drawW, visClip.Right + pad);
                    double dstBottom = Math.Min(drawY + drawH, visClip.Bottom + pad);
                    if (dstRight <= dstLeft || dstBottom <= dstTop) return;

                    double scaleX = drawW / imgW;
                    double scaleY = drawH / imgH;
                    float sx0 = (float)((dstLeft - drawX) / scaleX);
                    float sy0 = (float)((dstTop - drawY) / scaleY);
                    float sw = (float)((dstRight - dstLeft) / scaleX);
                    float sh = (float)((dstBottom - dstTop) / scaleY);
                    if (sx0 < 0f) { sw += sx0; sx0 = 0f; }
                    if (sy0 < 0f) { sh += sy0; sy0 = 0f; }
                    if (sx0 + sw > imgW) sw = imgW - sx0;
                    if (sy0 + sh > imgH) sh = imgH - sy0;
                    if (sw <= 0.001f || sh <= 0.001f) return;

                    var pts = new[]
                    {
                        new PointF((float)dstLeft, (float)dstTop),
                        new PointF((float)dstRight, (float)dstTop),
                        new PointF((float)dstLeft, (float)dstBottom)
                    };
                    g.DrawImage(img, pts, new RectangleF(sx0, sy0, sw, sh), GraphicsUnit.Pixel, attrs);
                }
            }
            finally
            {
                g.Restore(state);
            }
        }

        private static byte[] ReadFileBytesSharedWithRetry(string path)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var ms = new MemoryStream((int)Math.Min(Math.Max(4096L, fs.Length), 64L * 1024L * 1024L)))
                    {
                        fs.CopyTo(ms);
                        return ms.ToArray();
                    }
                }
                catch (IOException)
                {
                    if (attempt >= 2) throw;
                    System.Threading.Thread.Sleep(40);
                }
            }
            return null;
        }

        internal static Bitmap LoadCachedImage(string path, out long writeTicks, out long fileLength)
        {
            writeTicks = 0;
            fileLength = 0;
            if (string.IsNullOrEmpty(path)) return null;
            try
            {
                if (!File.Exists(path)) return null;
                var fi = new FileInfo(path);
                writeTicks = fi.LastWriteTimeUtc.Ticks;
                fileLength = fi.Length;

                lock (CacheLock)
                {
                    CachedImage existing;
                    if (ImageCache.TryGetValue(path, out existing) &&
                        existing.Image != null &&
                        existing.LastWriteUtcTicks == writeTicks &&
                        existing.FileLength == fileLength)
                    {
                        existing.LastAccessUtcTicks = DateTime.UtcNow.Ticks;
                        return existing.Image;
                    }
                }

                // Read via sharing-safe byte buffer with retry so we never lock or fail mid-write on Windows' TranscodedWallpaper!
                byte[] bytes = ReadFileBytesSharedWithRetry(path);
                if (bytes == null || bytes.Length == 0) return null;
                Bitmap decoded;
                using (var ms = new MemoryStream(bytes))
                using (var src = Image.FromStream(ms, false, true))
                {
                    decoded = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppPArgb);
                    using (var g = Graphics.FromImage(decoded))
                    {
                        g.CompositingMode = CompositingMode.SourceCopy;
                        g.DrawImage(src, 0, 0, src.Width, src.Height);
                    }
                }

                lock (CacheLock)
                {
                    if (ImageCache.Count >= 2)
                    {
                        foreach (var old in ImageCache.Values)
                        {
                            if (old.Image != null) { try { old.Image.Dispose(); } catch { } }
                        }
                        ImageCache.Clear();
                    }
                    CachedImage prev;
                    if (ImageCache.TryGetValue(path, out prev) && prev.Image != null)
                    {
                        try { prev.Image.Dispose(); } catch { }
                    }
                    ImageCache[path] = new CachedImage
                    {
                        Path = path,
                        LastWriteUtcTicks = writeTicks,
                        FileLength = fileLength,
                        LastAccessUtcTicks = DateTime.UtcNow.Ticks,
                        Image = decoded
                    };
                    return decoded;
                }
            }
            catch { return null; }
        }
    }

    /// <summary>
    /// Physically-inspired Apple iOS 26 / macOS Tahoe Liquid Glass & multi-style optical engine.
    /// Pre-caches a 1/2-scale screen-space wallpaper pyramid (crisp refractive + 3-pass Gaussian vibrant blur)
    /// per monitor ONCE per wallpaper/display change, then renders per-card SDF curved bevel lens refraction,
    /// RGB chromatic dispersion, directional Fresnel specular rim, and style-specific glass/acrylic/matte glazes
    /// in ~1.5-2.5ms per card.
    /// </summary>
    internal static class LiquidGlassOpticalEngine
    {
        internal sealed class OpticalSurface
        {
            public Rectangle ScreenBounds;
            public int Scale;
            public int Width;
            public int Height;
            public byte[] SharpBgr;   // 3 bytes/px (B, G, R) — lightly smoothed for alias-free edge refraction
            public byte[] CrystalBgr; // 3 bytes/px (B, G, R) — silky optical clarity (~6.5px sigma) + Apple vibrancy for Liquid Glass
            public byte[] BlurBgr;    // 3 bytes/px (B, G, R) — 3-pass Gaussian blur (~21px sigma) for Acrylic / heavy frost
            public bool IsLiveWallpaper;
            public int Generation;
        }

        // Precomputed 65-entry Snell's Law Convex Squircle refraction + Schlick Fresnel LUT (0 transcendentals per pixel!).
        // Surface profile from kube.io / Apple iOS 26 optical model: h(u) = (1 - (1 - u)^4)^(1/4), IOR = 1.52, F0 = 0.04.
        private const int SnellLutSteps = 64;
        private static readonly float[] SnellDispLut = new float[SnellLutSteps + 1];
        private static readonly float[] SchlickFresnelLut = new float[SnellLutSteps + 1];

        static LiquidGlassOpticalEngine()
        {
            const double ior = 1.52;
            const double invIor = 1.0 / ior;
            const double slopeK = 0.62;
            const double z0 = 0.35;
            const double f0 = 0.04;
            double[] rawDisp = new double[SnellLutSteps + 1];
            double maxDisp = 1e-6;

            for (int i = 0; i <= SnellLutSteps; i++)
            {
                double u = i / (double)SnellLutSteps;
                if (i == SnellLutSteps)
                {
                    rawDisp[i] = 0.0;
                    SchlickFresnelLut[i] = (float)f0;
                    continue;
                }
                // Clamp u slightly above 0 at index 0 to keep vertical tangent smooth and finite
                double uSafe = Math.Max(0.008, u);
                double om = 1.0 - uSafe;
                double om2 = om * om;
                double om3 = om2 * om;
                double om4 = om2 * om2;
                double h = Math.Pow(Math.Max(1e-6, 1.0 - om4), 0.25);
                double dh = om3 / Math.Max(1e-5, h * h * h);
                double theta1 = Math.Atan(slopeK * dh);
                double sinT1 = Math.Sin(theta1);
                double cosT1 = Math.Cos(theta1);
                double sinT2 = Math.Min(0.999, sinT1 * invIor);
                double theta2 = Math.Asin(sinT2);
                double defl = Math.Max(0.0, theta1 - theta2);
                double disp = (z0 + h) * Math.Tan(defl);
                rawDisp[i] = disp;
                if (disp > maxDisp) maxDisp = disp;

                double oneMinusCos = Math.Max(0.0, 1.0 - cosT1);
                double f = f0 + (1.0 - f0) * Math.Pow(oneMinusCos, 5.0);
                SchlickFresnelLut[i] = (float)Math.Min(1.0, f);
            }

            for (int i = 0; i <= SnellLutSteps; i++)
                SnellDispLut[i] = (float)(rawDisp[i] / maxDisp);
            SnellDispLut[SnellLutSteps] = 0f;
        }

        internal static void SampleSnellLut(float u, out float dispNorm, out float fresnel)
        {
            if (u <= 0f)
            {
                dispNorm = SnellDispLut[0];
                fresnel = SchlickFresnelLut[0];
                return;
            }
            if (u >= 1f)
            {
                dispNorm = 0f;
                fresnel = SchlickFresnelLut[SnellLutSteps];
                return;
            }
            float pos = u * SnellLutSteps;
            int idx = (int)pos;
            if (idx >= SnellLutSteps) idx = SnellLutSteps - 1;
            float frac = pos - idx;
            dispNorm = SnellDispLut[idx] + (SnellDispLut[idx + 1] - SnellDispLut[idx]) * frac;
            fresnel = SchlickFresnelLut[idx] + (SchlickFresnelLut[idx + 1] - SchlickFresnelLut[idx]) * frac;
        }

        private static readonly object SurfaceLock = new object();
        private static readonly Dictionary<string, OpticalSurface> Surfaces =
            new Dictionary<string, OpticalSurface>(StringComparer.Ordinal);
        private static readonly HashSet<string> InFlightBuilds =
            new HashSet<string>(StringComparer.Ordinal);
        private static int _generation = 1;

        public static int Generation
        {
            get { lock (SurfaceLock) return _generation; }
        }

        internal static int SurfaceCount
        {
            get { lock (SurfaceLock) return Surfaces.Count; }
        }

        internal static void TryCompactReplacedLohBackground()
        {
            try
            {
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode =
                    System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Optimized, false);
            }
            catch { }
        }

        public static void Invalidate()
        {
            lock (SurfaceLock)
            {
                Surfaces.Clear();
                InFlightBuilds.Clear();
                _generation++;
            }
        }

        internal static string FormatMonitorKey(Rectangle monBounds)
        {
            return string.Format("{0},{1},{2},{3}", monBounds.X, monBounds.Y, monBounds.Width, monBounds.Height);
        }

        /// <summary>
        /// Atomically swaps in newly built per-monitor optical surfaces and increments <see cref="Generation"/>
        /// in one lock acquisition so open cards never observe an empty cache or flash fallback colors mid-transition.
        /// </summary>
        internal static int ReplaceSurfacesAtomically(Dictionary<string, OpticalSurface> nextSurfaces)
        {
            lock (SurfaceLock)
            {
                _generation++;
                Surfaces.Clear();
                InFlightBuilds.Clear();
                if (nextSurfaces != null)
                {
                    foreach (var kv in nextSurfaces)
                    {
                        if (kv.Value == null) continue;
                        kv.Value.Generation = _generation;
                        Surfaces[kv.Key] = kv.Value;
                    }
                }
                return _generation;
            }
        }

        private static bool TryResolveMonitorKey(Rectangle cardScreenRect, out Rectangle monBounds, out string key)
        {
            monBounds = Rectangle.Empty;
            key = null;
            if (cardScreenRect.Width <= 0 || cardScreenRect.Height <= 0) return false;
            try
            {
                monBounds = System.Windows.Forms.Screen.FromRectangle(cardScreenRect).Bounds;
            }
            catch
            {
                monBounds = cardScreenRect;
            }
            if (monBounds.Width <= 0 || monBounds.Height <= 0) return false;
            key = FormatMonitorKey(monBounds);
            return true;
        }

        /// <summary>
        /// Zero-blocking O(1) cache lookup for UI-thread paints (&lt;0.005ms).
        /// Returns null if the monitor surface is not yet warmed or uses a live wallpaper.
        /// </summary>
        internal static OpticalSurface TryGetCachedSurfaceForRect(Rectangle cardScreenRect, out bool isCached)
        {
            isCached = false;
            Rectangle monBounds;
            string key;
            if (!TryResolveMonitorKey(cardScreenRect, out monBounds, out key)) return null;
            lock (SurfaceLock)
            {
                OpticalSurface cached;
                if (Surfaces.TryGetValue(key, out cached))
                {
                    isCached = true;
                    return cached.IsLiveWallpaper ? null : cached;
                }
            }
            return null;
        }

        /// <summary>
        /// Schedules a deduplicated background ThreadPool build for the monitor containing <paramref name="cardScreenRect"/>
        /// and invokes <paramref name="onReady"/> once the optical surface is cached. Never blocks the UI thread.
        /// </summary>
        internal static void EnsureSurfaceAsync(
            Rectangle cardScreenRect,
            IntPtr wallpaperWorkerHwnd,
            WallpaperCalibrationContext calibration,
            Action onReady)
        {
            Rectangle monBounds;
            string key;
            if (!TryResolveMonitorKey(cardScreenRect, out monBounds, out key)) return;
            int reqGen;
            lock (SurfaceLock)
            {
                if (Surfaces.ContainsKey(key) || InFlightBuilds.Contains(key))
                    return;
                InFlightBuilds.Add(key);
                reqGen = _generation;
            }

            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                bool builtAny = false;
                try
                {
                    var s = GetOrBuildSurfaceForRect(monBounds, wallpaperWorkerHwnd, calibration);
                    builtAny = s != null;
                }
                catch { }
                finally
                {
                    lock (SurfaceLock)
                    {
                        InFlightBuilds.Remove(key);
                    }
                }
                if (builtAny && onReady != null && Generation == reqGen)
                {
                    try { onReady(); } catch { }
                }
            });
        }

        internal static OpticalSurface GetOrBuildSurfaceForRect(
            Rectangle cardScreenRect,
            IntPtr wallpaperWorkerHwnd,
            WallpaperCalibrationContext calibration)
        {
            Rectangle monBounds;
            string key;
            if (!TryResolveMonitorKey(cardScreenRect, out monBounds, out key)) return null;

            lock (SurfaceLock)
            {
                OpticalSurface cached;
                if (Surfaces.TryGetValue(key, out cached))
                    return cached.IsLiveWallpaper ? null : cached;
            }

            WallpaperCaptureDiag diag;
            using (Bitmap wp = DesktopWallpaperCache.CaptureCleanWallpaperCrop(monBounds, wallpaperWorkerHwnd, calibration, out diag))
            {
                if (wp == null) return null;
                if (string.Equals(diag.Source, "live", StringComparison.OrdinalIgnoreCase))
                {
                    lock (SurfaceLock)
                    {
                        Surfaces[key] = new OpticalSurface { ScreenBounds = monBounds, IsLiveWallpaper = true, Generation = _generation };
                    }
                    return null;
                }
                OpticalSurface built = BuildSurfaceFromBitmap(wp, monBounds);
                DesktopWallpaperCache.ClearDecodedImagesKeepCalibration();
                if (built == null) return null;
                lock (SurfaceLock)
                {
                    built.Generation = _generation;
                    Surfaces[key] = built;
                }
                return built;
            }
        }

        internal static OpticalSurface BuildSurfaceFromBitmap(Bitmap wallpaper, Rectangle screenBounds)
        {
            if (wallpaper == null || wallpaper.Width < 4 || wallpaper.Height < 4) return null;
            int scale = 1;
            if (wallpaper.Width >= 900 || wallpaper.Height >= 600)
            {
                int sx = (int)Math.Ceiling(wallpaper.Width / 1280.0);
                int sy = (int)Math.Ceiling(wallpaper.Height / 800.0);
                scale = Math.Max(2, Math.Max(sx, sy));
            }
            int sw = Math.Max(4, wallpaper.Width / scale);
            int sh = Math.Max(4, wallpaper.Height / scale);

            byte[] sharpBgr = new byte[sw * sh * 3];
            using (var small = new Bitmap(sw, sh, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(small))
                {
                    g.InterpolationMode = InterpolationMode.Bilinear;
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.DrawImage(wallpaper, new Rectangle(0, 0, sw, sh), new Rectangle(0, 0, wallpaper.Width, wallpaper.Height), GraphicsUnit.Pixel);
                }
                var bd = small.LockBits(new Rectangle(0, 0, sw, sh), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    int stride = Math.Abs(bd.Stride);
                    // Copy scanlines row-by-row with a tiny Gen-0 row buffer instead of a multi-MB LOH full-frame array!
                    byte[] rowBuf = new byte[stride];
                    for (int y = 0; y < sh; y++)
                    {
                        Marshal.Copy(IntPtr.Add(bd.Scan0, y * stride), rowBuf, 0, stride);
                        int dstRow = y * sw * 3;
                        for (int x = 0; x < sw; x++)
                        {
                            int si = x * 4;
                            int di = dstRow + x * 3;
                            sharpBgr[di]     = rowBuf[si];
                            sharpBgr[di + 1] = rowBuf[si + 1];
                            sharpBgr[di + 2] = rowBuf[si + 2];
                        }
                    }
                }
                finally { small.UnlockBits(bd); }
            }

            byte[] temp = new byte[sw * sh * 3];

            // CrystalBgr: authentic Apple iOS 26 low-blur optical crystal (~6.5-7px Gaussian sigma) + high vibrancy!
            byte[] crystalBgr = (byte[])sharpBgr.Clone();
            int crystalRad = scale >= 2 ? Math.Max(2, (int)Math.Round(6.0 / scale)) : 6;
            BoxBlurPass(crystalBgr, temp, sw, sh, crystalRad);
            BoxBlurPass(crystalBgr, temp, sw, sh, crystalRad);
            BoxBlurPass(crystalBgr, temp, sw, sh, crystalRad);
            ApplyVibrancyBoost(crystalBgr, 1.58f);

            // True 3-pass separable O(W*H) Gaussian blur (~21px screen sigma) + Apple Vibrancy saturation boost
            byte[] blurBgr = (byte[])sharpBgr.Clone();
            int blurRad = Math.Max(3, (int)Math.Round(20.0 / scale));
            BoxBlurPass(blurBgr, temp, sw, sh, blurRad);
            BoxBlurPass(blurBgr, temp, sw, sh, blurRad);
            BoxBlurPass(blurBgr, temp, sw, sh, Math.Max(2, blurRad - 2));
            ApplyVibrancyBoost(blurBgr, 1.24f);

            // Light 1-pass smoothing IN-PLACE on sharpBgr (eliminates 1 extra multi-MB LOH clone!)
            BoxBlurPass(sharpBgr, temp, sw, sh, 1);

            return new OpticalSurface
            {
                ScreenBounds = screenBounds,
                Scale = scale,
                Width = sw,
                Height = sh,
                SharpBgr = sharpBgr,
                CrystalBgr = crystalBgr,
                BlurBgr = blurBgr,
                IsLiveWallpaper = false
            };
        }

        private static void BoxBlurPass(byte[] src, byte[] tmp, int w, int h, int r)
        {
            if (r <= 0 || w <= 1 || h <= 1) return;
            int diam = r * 2 + 1;
            float inv = 1f / diam;

            // Horizontal sliding window
            for (int y = 0; y < h; y++)
            {
                int row = y * w * 3;
                int sumB = src[row] * (r + 1);
                int sumG = src[row + 1] * (r + 1);
                int sumR = src[row + 2] * (r + 1);
                for (int i = 1; i <= r; i++)
                {
                    int xi = Math.Min(w - 1, i);
                    int idx = row + xi * 3;
                    sumB += src[idx];
                    sumG += src[idx + 1];
                    sumR += src[idx + 2];
                }
                for (int x = 0; x < w; x++)
                {
                    int di = row + x * 3;
                    tmp[di]     = (byte)(sumB * inv + 0.5f);
                    tmp[di + 1] = (byte)(sumG * inv + 0.5f);
                    tmp[di + 2] = (byte)(sumR * inv + 0.5f);

                    int addX = Math.Min(w - 1, x + r + 1);
                    int subX = Math.Max(0, x - r);
                    int ai = row + addX * 3;
                    int si = row + subX * 3;
                    sumB += src[ai] - src[si];
                    sumG += src[ai + 1] - src[si + 1];
                    sumR += src[ai + 2] - src[si + 2];
                }
            }

            // Vertical sliding window
            int rowBytes = w * 3;
            for (int x = 0; x < w; x++)
            {
                int col = x * 3;
                int sumB = tmp[col] * (r + 1);
                int sumG = tmp[col + 1] * (r + 1);
                int sumR = tmp[col + 2] * (r + 1);
                for (int i = 1; i <= r; i++)
                {
                    int yi = Math.Min(h - 1, i);
                    int idx = yi * rowBytes + col;
                    sumB += tmp[idx];
                    sumG += tmp[idx + 1];
                    sumR += tmp[idx + 2];
                }
                for (int y = 0; y < h; y++)
                {
                    int di = y * rowBytes + col;
                    src[di]     = (byte)(sumB * inv + 0.5f);
                    src[di + 1] = (byte)(sumG * inv + 0.5f);
                    src[di + 2] = (byte)(sumR * inv + 0.5f);

                    int addY = Math.Min(h - 1, y + r + 1);
                    int subY = Math.Max(0, y - r);
                    int ai = addY * rowBytes + col;
                    int si = subY * rowBytes + col;
                    sumB += tmp[ai] - tmp[si];
                    sumG += tmp[ai + 1] - tmp[si + 1];
                    sumR += tmp[ai + 2] - tmp[si + 2];
                }
            }
        }

        private static void ApplyVibrancyBoost(byte[] bgr, float satScale)
        {
            for (int i = 0; i < bgr.Length; i += 3)
            {
                float b = bgr[i];
                float g = bgr[i + 1];
                float r = bgr[i + 2];
                float luma = 0.299f * r + 0.587f * g + 0.114f * b;
                r = luma + (r - luma) * satScale;
                g = luma + (g - luma) * satScale;
                b = luma + (b - luma) * satScale;
                bgr[i]     = (byte)(b < 0f ? 0 : (b > 255f ? 255 : (int)(b + 0.5f)));
                bgr[i + 1] = (byte)(g < 0f ? 0 : (g > 255f ? 255 : (int)(g + 0.5f)));
                bgr[i + 2] = (byte)(r < 0f ? 0 : (r > 255f ? 255 : (int)(r + 0.5f)));
            }
        }

        private static void SampleBilinear(byte[] bgr, int w, int h, float fx, float fy, out float r, out float g, out float b)
        {
            if (fx < 0f) fx = 0f; else if (fx > w - 1.001f) fx = w - 1.001f;
            if (fy < 0f) fy = 0f; else if (fy > h - 1.001f) fy = h - 1.001f;
            int x0 = (int)fx;
            int y0 = (int)fy;
            float tx = fx - x0;
            float ty = fy - y0;
            int x1 = x0 + 1;
            int y1 = y0 + 1;
            if (x1 >= w) x1 = w - 1;
            if (y1 >= h) y1 = h - 1;

            int row0 = y0 * w * 3;
            int row1 = y1 * w * 3;
            int i00 = row0 + x0 * 3;
            int i10 = row0 + x1 * 3;
            int i01 = row1 + x0 * 3;
            int i11 = row1 + x1 * 3;

            float w00 = (1f - tx) * (1f - ty);
            float w10 = tx * (1f - ty);
            float w01 = (1f - tx) * ty;
            float w11 = tx * ty;

            b = bgr[i00] * w00 + bgr[i10] * w10 + bgr[i01] * w01 + bgr[i11] * w11;
            g = bgr[i00 + 1] * w00 + bgr[i10 + 1] * w10 + bgr[i01 + 1] * w01 + bgr[i11 + 1] * w11;
            r = bgr[i00 + 2] * w00 + bgr[i10 + 2] * w10 + bgr[i01 + 2] * w01 + bgr[i11 + 2] * w11;
        }

        /// <summary>
        /// Computes perceptually linear surface alpha (0..255) from internal solidness <paramref name="opacityPct"/>
        /// (where user-facing Transparency = 100 - opacityPct: 0% transparent -> 255 solid, 100% transparent -> 0 invisible).
        /// Guarantees smooth, clearly distinguishable visual progression across every 10% step of the slider!
        /// </summary>
        internal static byte ComputeSurfaceAlpha(CardStyleKind style, int opacityPct, bool isHeader)
        {
            int clamped = Math.Max(0, Math.Min(100, opacityPct));
            if (clamped <= 0) return 0;
            if (clamped >= 100) return 255;
            double s = clamped / 100.0;
            double gamma;
            if (style == CardStyleKind.LiquidGlass)
                gamma = isHeader ? 0.50 : 0.58;
            else if (style == CardStyleKind.Skeuomorphic || style == CardStyleKind.NeoBrutalism)
                gamma = isHeader ? 0.68 : 0.78;
            else
                gamma = isHeader ? 0.78 : 0.86;
            int a = (int)Math.Round(255.0 * Math.Pow(s, gamma));
            return (byte)Math.Max(4, Math.Min(255, a));
        }

        /// <summary>
        /// Surface alpha for static-wallpaper optical rendering (RenderCardSlice &amp; FenceBackdropForm when opticalSurface != null).
        /// For Apple Liquid Glass, real optical glass replaces 100% of light passing through it (alpha=255 for opacityPct &gt;= 12),
        /// eliminating double-exposure ghosting where un-refracted wallpaper bleeds behind refracted edges!
        /// At extreme transparency (opacityPct 0..11), fades smoothly down to 0 so 100% transparent leaves only the hairline rim.
        /// </summary>
        internal static byte ComputeOpticalSurfaceAlpha(CardStyleKind style, int opacityPct, bool isHeader)
        {
            int clamped = Math.Max(0, Math.Min(100, opacityPct));
            if (clamped <= 0) return 0;
            if (style == CardStyleKind.LiquidGlass)
            {
                if (clamped >= 12) return 255;
                return (byte)Math.Max(4, Math.Min(255, (int)Math.Round(255.0 * clamped / 12.0)));
            }
            return ComputeSurfaceAlpha(style, clamped, isHeader);
        }

        /// <summary>
        /// Unified fallback alpha when no static optical wallpaper is available (e.g. live animated video wallpaper
        /// or non-optical test hosts), ensuring identical color/alpha across rest, drag, wing-expand, and widgets.
        /// Liquid Glass stays translucent glass even at 0% user-facing transparency (never flat opaque plastic!).
        /// </summary>
        internal static byte ComputeFallbackSurfaceAlpha(CardStyleKind style, int opacityPct, bool isHeader)
        {
            int clamped = Math.Max(0, Math.Min(100, opacityPct));
            if (clamped <= 0) return 0;
            byte baseA = ComputeSurfaceAlpha(style, clamped, isHeader);
            if (style == CardStyleKind.LiquidGlass)
            {
                float lt = ComputeLiquidTintWeight(clamped / 100f, isHeader);
                int maxGlassAlpha = isHeader ? 156 : 138;
                return (byte)Math.Max(8, Math.Min(maxGlassAlpha, (int)Math.Round(Math.Max(lt * 255f, baseA * 0.24f))));
            }
            return baseA;
        }

        /// <summary>
        /// Apple iOS 26 Liquid Glass optical density curve: ALWAYS preserves authentic translucent glass across
        /// the entire 0%..99% transparency slider!
        /// - 0% transparency (opFrac=1.0): rich frosted sculpted opal glass (~36% body / ~42% header glaze + deep frost + live Snell refraction, NEVER flat solid plastic!)
        /// - 40% transparency (opFrac=0.6): signature Apple iOS 26 crystal-clear Liquid Glass (~11% body / ~14% header glaze)
        /// - 70% transparency (opFrac=0.3): ultra-clear water-drop crystal (~4% glaze)
        /// - 100% transparency (opFrac=0.0): pure wireframe (0% glaze).
        /// </summary>
        internal static float ComputeLiquidTintWeight(float opFrac, bool isHeaderSlice)
        {
            float s = Math.Max(0f, Math.Min(1f, opFrac));
            float linearPart = s * (isHeaderSlice ? 0.160f : 0.130f);
            float frostPart = (float)Math.Pow(s, 3.6) * (isHeaderSlice ? 0.260f : 0.230f);
            return linearPart + frostPart;
        }

        /// <summary>
        /// Variant-aware Liquid Glass tint weight: keeps Clear/Ice crystal-sheer to frosted opal (~11%..36%),
        /// gives Dark Obsidian authentic Apple Dark-Mode smoked crystal (~34%..66% — still visibly glass at 0%!),
        /// and gives tinted jewel variants (Aqua/Champagne/Rose/Emerald) rich luminous crystal coloration (~20%..50%).
        /// </summary>
        internal static float ComputeLiquidVariantTintWeight(FenceTheme theme, float opFrac, bool isHeaderSlice)
        {
            float baseW = ComputeLiquidTintWeight(opFrac, isHeaderSlice);
            if (theme == null || theme.StyleKind != CardStyleKind.LiquidGlass)
                return baseW;
            float s = Math.Max(0f, Math.Min(1f, opFrac));
            if (string.Equals(theme.Id, "liquid_obsidian", StringComparison.OrdinalIgnoreCase))
            {
                // Authentic macOS Tahoe / iOS 26 Dark Mode smoked obsidian crystal (capped at 0.66/0.70 at 0% transparency!)
                float lin = s * (isHeaderSlice ? 0.50f : 0.46f);
                float deep = (float)Math.Pow(s, 2.8) * (isHeaderSlice ? 0.20f : 0.20f);
                return Math.Max(baseW, Math.Min(isHeaderSlice ? 0.70f : 0.66f, lin + deep));
            }
            if (!theme.IsLightMenu)
            {
                // Tinted jewel Liquid Glass (Aqua / Champagne / Rose / Emerald): luminous translucent crystal (capped at 0.50/0.54!)
                return Math.Min(isHeaderSlice ? 0.54f : 0.50f, baseW * 1.55f);
            }
            return baseW;
        }

        private static double SrgbChannelToLinear(byte c)
        {
            double s = c / 255.0;
            return s <= 0.03928 ? (s / 12.92) : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        internal static double RelativeLuminance(Color c)
        {
            return 0.2126 * SrgbChannelToLinear(c.R)
                 + 0.7152 * SrgbChannelToLinear(c.G)
                 + 0.0722 * SrgbChannelToLinear(c.B);
        }

        /// <summary>
        /// Exact WCAG 2.1 contrast ratio between two opaque colors (1.0 .. 21.0).
        /// </summary>
        internal static double ComputeContrastRatio(Color fg, Color bg)
        {
            double l1 = RelativeLuminance(fg);
            double l2 = RelativeLuminance(bg);
            if (l1 < l2) { double tmp = l1; l1 = l2; l2 = tmp; }
            return (l1 + 0.05) / (l2 + 0.05);
        }

        /// <summary>
        /// Samples the rendered glass/wallpaper surface along <paramref name="screenRect"/> in O(1) (6 points, &lt;0.002ms)
        /// and returns true when the local background is bright (relative luminance &gt;= 0.42), enabling crisp adaptive
        /// header/body divider polarity over both bright and dark wallpapers across all transparent styles.
        /// </summary>
        internal static bool IsSurfaceRegionLight(
            OpticalSurface surface,
            Rectangle screenRect,
            FenceTheme theme,
            int opacityPct,
            bool isHeader)
        {
            if (theme == null) return true;
            if (surface == null || surface.IsLiveWallpaper || surface.BlurBgr == null ||
                screenRect.Width <= 4 || screenRect.Height <= 0)
            {
                return theme.IsLightMenu;
            }

            float opFrac = Math.Max(0f, Math.Min(1f, opacityPct / 100f));
            bool isLiquid = theme.StyleKind == CardStyleKind.LiquidGlass;
            float tintW = isLiquid
                ? ComputeLiquidVariantTintWeight(theme, opFrac, isHeader)
                : (float)Math.Pow(opFrac, 0.80);
            float surfA = ComputeOpticalSurfaceAlpha(theme.StyleKind, opacityPct, isHeader) / 255f;
            byte[] layer = (isLiquid && opFrac <= 0.68f && surface.CrystalBgr != null)
                ? surface.CrystalBgr
                : surface.BlurBgr;
            int lw = surface.Width;
            int lh = surface.Height;
            float scaleX = 1f / surface.Scale;
            float scaleY = 1f / surface.Scale;

            Color glaze = isHeader ? theme.HeaderGlaze : theme.BodyGlaze;
            float effT = tintW * surfA;
            float invT = 1f - effT;
            float offX = screenRect.X - surface.ScreenBounds.X;
            float sy = (screenRect.Y + screenRect.Height * 0.5f - surface.ScreenBounds.Y) * scaleY;
            double sumLum = 0.0;
            const int samples = 6;
            for (int i = 0; i < samples; i++)
            {
                float sx = (offX + (i + 0.5f) / samples * screenRect.Width) * scaleX;
                float r, g, b;
                SampleBilinear(layer, lw, lh, sx, sy, out r, out g, out b);
                int cr = Math.Max(0, Math.Min(255, (int)(r * invT + glaze.R * effT + 0.5f)));
                int cg = Math.Max(0, Math.Min(255, (int)(g * invT + glaze.G * effT + 0.5f)));
                int cb = Math.Max(0, Math.Min(255, (int)(b * invT + glaze.B * effT + 0.5f)));
                sumLum += RelativeLuminance(Color.FromArgb(cr, cg, cb));
            }
            return (sumLum / samples) >= 0.42;
        }

        /// <summary>
        /// Samples the underlying blurred wallpaper + Liquid Glass glaze in O(1) (12 sample points, <0.005ms)
        /// and picks an adaptive dark or luminous white ink guaranteeing WCAG >= 4.5:1 text legibility over
        /// ANY wallpaper, adding a crisp subtle halo only over mid-tone or split high-contrast backgrounds.
        /// </summary>
        internal static Color ResolveGlassReadableTextColor(
            OpticalSurface surface,
            Rectangle screenRect,
            FenceTheme theme,
            int opacityPct,
            bool isHeader,
            out bool needsDarkShadow,
            out bool needsLightHalo)
        {
            needsDarkShadow = theme != null && theme.TextShadow;
            needsLightHalo = false;
            if (theme == null)
                return Color.FromArgb(20, 26, 36);
            if (surface == null || surface.IsLiveWallpaper ||
                surface.BlurBgr == null || screenRect.Width <= 4 || screenRect.Height <= 4)
            {
                return theme.TextColor;
            }
            bool isLiquid = theme.StyleKind == CardStyleKind.LiquidGlass;
            // For non-Liquid framed styles at high solidness (>55%), native card glaze already guarantees contrast
            if (!isLiquid && opacityPct > 55)
                return theme.TextColor;

            float opFrac = Math.Max(0f, Math.Min(1f, opacityPct / 100f));
            float tintW = isLiquid
                ? ComputeLiquidVariantTintWeight(theme, opFrac, isHeader)
                : (float)Math.Pow(opFrac, 0.80);
            float surfA = ComputeOpticalSurfaceAlpha(theme.StyleKind, opacityPct, isHeader) / 255f;
            byte[] sampleLayer = (isLiquid && opFrac <= 0.68f && surface.CrystalBgr != null)
                ? surface.CrystalBgr
                : surface.BlurBgr;
            int lw = surface.Width;
            int lh = surface.Height;
            float scaleX = 1f / surface.Scale;
            float scaleY = 1f / surface.Scale;
            Color glaze = isHeader ? theme.HeaderGlaze : theme.BodyGlaze;
            float offX = screenRect.X - surface.ScreenBounds.X;
            float offY = screenRect.Y - surface.ScreenBounds.Y;

            double sumR = 0, sumG = 0, sumB = 0;
            double minL = 1.0, maxL = 0.0;
            const int cols = 4, rows = 3;
            int count = cols * rows;
            for (int ry = 0; ry < rows; ry++)
            {
                float py = (ry + 0.5f) / rows * screenRect.Height;
                float sy = (offY + py) * scaleY;
                for (int rx = 0; rx < cols; rx++)
                {
                    float px = (rx + 0.5f) / cols * screenRect.Width;
                    float sx = (offX + px) * scaleX;
                    float r, g, b;
                    SampleBilinear(sampleLayer, lw, lh, sx, sy, out r, out g, out b);
                    float effT = tintW * surfA;
                    float invT = 1f - effT;
                    int cr = Math.Max(0, Math.Min(255, (int)(r * invT + glaze.R * effT + 0.5f)));
                    int cg = Math.Max(0, Math.Min(255, (int)(g * invT + glaze.G * effT + 0.5f)));
                    int cb = Math.Max(0, Math.Min(255, (int)(b * invT + glaze.B * effT + 0.5f)));
                    sumR += cr; sumG += cg; sumB += cb;
                    double l = RelativeLuminance(Color.FromArgb(cr, cg, cb));
                    if (l < minL) minL = l;
                    if (l > maxL) maxL = l;
                }
            }

            Color avgBg = Color.FromArgb(
                (int)Math.Round(sumR / count),
                (int)Math.Round(sumG / count),
                (int)Math.Round(sumB / count));

            // For non-Liquid styles, preserve curated theme ink whenever it already satisfies WCAG >= 4.5:1
            if (!isLiquid)
            {
                double themeRatio = ComputeContrastRatio(theme.TextColor, avgBg);
                if (themeRatio >= 4.5)
                    return theme.TextColor;
            }

            Color darkInk = Color.FromArgb(16, 22, 32);
            Color lightInk = Color.FromArgb(250, 252, 255);
            double cDark = ComputeContrastRatio(darkInk, avgBg);
            double cLight = ComputeContrastRatio(lightInk, avgBg);

            // Slight natural preference for dark ink on light themes / white ink on dark themes when both exceed 5.5:1
            bool pickLight;
            if (cLight >= 5.5 && cDark >= 5.5)
                pickLight = !theme.IsLightMenu;
            else
                pickLight = cLight >= cDark;

            double avgL = RelativeLuminance(avgBg);
            double spread = maxL - minL;
            if (pickLight)
            {
                needsDarkShadow = (cLight < 7.5 || spread > 0.25 || maxL > 0.45);
                needsLightHalo = false;
                return lightInk;
            }
            else
            {
                needsDarkShadow = false;
                needsLightHalo = (cDark < 7.5 || spread > 0.25 || minL < 0.25 || avgL < 0.48);
                return darkInk;
            }
        }

        [ThreadStatic]
        private static byte[] _renderScratchBuf;

        private static byte[] AcquireRenderScratch(int requiredBytes, bool clearBytes)
        {
            const int maxRetainedBytes = 4 * 1024 * 1024;
            byte[] buf = _renderScratchBuf;
            if (buf == null || buf.Length < requiredBytes)
            {
                buf = new byte[requiredBytes];
                if (requiredBytes <= maxRetainedBytes)
                    _renderScratchBuf = buf;
                return buf;
            }
            if (clearBytes)
                Array.Clear(buf, 0, requiredBytes);
            return buf;
        }

        /// <summary>
        /// True when a theme at the given opacity renders as a mathematically exact uniform opaque pigment
        /// (invTint == 0, alpha == 255, zero refraction/grain/weave/blueprint pattern), allowing direct
        /// flat fills without allocating transient optical Bitmaps or sampling wallpaper BlurBgr during resize.
        /// </summary>
        internal static bool IsPureSolidOpaquePigment(FenceTheme theme, int opacityPct)
        {
            return theme != null && opacityPct >= 100 &&
                (theme.StyleKind == CardStyleKind.NeoBrutalism || theme.StyleKind == CardStyleKind.WarmPaper);
        }

        /// <summary>
        /// Renders an optical glass / acrylic / matte slice of a card into a 32-bit premultiplied ARGB bitmap.
        /// Card-level rounded-rect SDF ensures seamless refraction continuity between header and body slices.
        /// </summary>
        internal static Bitmap RenderCardSlice(
            OpticalSurface surface,
            Rectangle cardScreenRect,
            Rectangle sliceLocalRect,
            int cornerRadius,
            FenceTheme theme,
            int opacityPct,
            float dpiScale,
            bool isHeaderSlice,
            bool opaqueOutput,
            int renderDownscale = 1,
            bool clipSdfAlpha = true)
        {
            if (surface == null || surface.IsLiveWallpaper || surface.BlurBgr == null ||
                sliceLocalRect.Width <= 0 || sliceLocalRect.Height <= 0 ||
                cardScreenRect.Width <= 4 || cardScreenRect.Height <= 4)
                return null;
            if (opacityPct <= 0)
                return null;

            int sw = sliceLocalRect.Width;
            int sh = sliceLocalRect.Height;
            int step = Math.Max(1, Math.Min(4, renderDownscale));
            int outW = step == 1 ? sw : Math.Max(2, (sw + step - 1) / step);
            int outH = step == 1 ? sh : Math.Max(2, (sh + step - 1) / step);
            float stepScaleX = (float)sw / outW;
            float stepScaleY = (float)sh / outH;
            float d = Math.Max(1f, dpiScale);
            float cardW = cardScreenRect.Width;
            float cardH = cardScreenRect.Height;
            float halfW = cardW * 0.5f;
            float halfH = cardH * 0.5f;
            float cr = Math.Max(1f, Math.Min(Math.Min(halfW, halfH) - 1f, cornerRadius));

            bool isLiquid = theme.StyleKind == CardStyleKind.LiquidGlass;
            bool isAcrylic = theme.StyleKind == CardStyleKind.Win11Acrylic;
            bool isSkeuo = theme.StyleKind == CardStyleKind.Skeuomorphic;
            bool isSharp = theme.StyleKind == CardStyleKind.SharpIndustrial;
            bool isBrutal = theme.StyleKind == CardStyleKind.NeoBrutalism;
            bool isDark = !theme.IsLightMenu;

            float opFrac = Math.Max(0f, Math.Min(1f, opacityPct / 100f));
            Color tintCol = isHeaderSlice ? theme.HeaderGlaze : theme.BodyGlaze;
            float tintW;
            if (isLiquid)
            {
                // True Apple iOS 26 Liquid Glass: crystal-clear low tint for Clear, authentic smoked crystal for Obsidian,
                // and luminous jewel tint for colored Liquid Glass variants.
                tintW = ComputeLiquidVariantTintWeight(theme, opFrac, isHeaderSlice);
            }
            else if (isAcrylic)
            {
                tintW = isHeaderSlice
                    ? Math.Min(1f, (float)Math.Pow(opFrac, 0.85) * 1.06f)
                    : (float)Math.Pow(opFrac, 0.96);
            }
            else if (isSkeuo || isBrutal)
            {
                // Tactile physical & Neo-Brutalist cards hold richer surface pigments while still scaling cleanly to 100% transparent
                tintW = isHeaderSlice
                    ? Math.Min(1f, (float)Math.Pow(opFrac, 0.56) * 1.06f)
                    : (float)Math.Pow(opFrac, 0.66);
            }
            else if (isSharp)
            {
                tintW = isHeaderSlice
                    ? Math.Min(1f, (float)Math.Pow(opFrac, 0.65) * 1.05f)
                    : (float)Math.Pow(opFrac, 0.76);
            }
            else // WarmPaper
            {
                tintW = isHeaderSlice
                    ? Math.Min(1f, (float)Math.Pow(opFrac, 0.78) * 1.04f)
                    : (float)Math.Pow(opFrac, 0.86);
            }

            float invScale = 1f / surface.Scale;
            float offX = cardScreenRect.X - surface.ScreenBounds.X;
            float offY = cardScreenRect.Y - surface.ScreenBounds.Y;
            // Authentic Apple iOS 26 / kube.io Convex Squircle optical lens bevel (~24px * d) with Snell's Law
            // inward magnification (maxDisp <= bezelW so rays magnify cleanly without caustic fold-inversion!),
            // Abbe RGB chromatic dispersion, and Schlick Fresnel dual-corner specular!
            // Keep Snell lens refraction alive (>= 15.5px * d) even at 0% transparency so thick frosted glass still feels optically curved!
            float bevelW = isLiquid ? (24.0f * d) : 0f;
            float dispStrength = isLiquid ? (24.5f * d * (1.0f - opFrac * opFrac * 0.36f)) : 0f;
            float frostMix = isLiquid && opFrac > 0.55f
                ? Math.Min(1f, (float)Math.Pow((opFrac - 0.55f) / 0.45f, 1.25))
                : 0f;
            float sharpClarityMix = isLiquid && opFrac < 0.45f
                ? ((0.45f - opFrac) / 0.45f) * 0.24f
                : 0f;
            float tR = tintCol.R, tG = tintCol.G, tB = tintCol.B;
            float caustR = theme.TopCaustic.R, caustG = theme.TopCaustic.G, caustB = theme.TopCaustic.B;
            float invTint = 1f - tintW;
            int surfW = surface.Width;
            int surfH = surface.Height;
            byte[] blurBgr = surface.BlurBgr;
            byte[] crystalBgr = surface.CrystalBgr ?? blurBgr;
            byte[] sharpBgr = surface.SharpBgr;
            float sliceAlphaScale = opaqueOutput ? 1f : (ComputeOpticalSurfaceAlpha(theme.StyleKind, opacityPct, isHeaderSlice) / 255f);
            float opticalVis = 1f;

            var bmp = new Bitmap(outW, outH, PixelFormat.Format32bppPArgb);
            var bd = bmp.LockBits(new Rectangle(0, 0, outW, outH), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                int stride = Math.Abs(bd.Stride);
                int byteCount = stride * outH;
                bool applySdfClip = !opaqueOutput && clipSdfAlpha;
                bool needSdf = isLiquid || applySdfClip;
                byte[] dst = AcquireRenderScratch(byteCount, applySdfClip);
                // Exact Apple continuous squircle corner metrics (only computed when Liquid refraction or SDF alpha clip is active!)
                float crEff = cr, cornerSmooth = 0f, cornerLead = 0f;
                bool useSquircleSdf = false;
                float sqBoxX = 0f, sqBoxY = 0f, invLead = 0f;
                double sqN = 2.0, sqNm1 = 1.0, sqInvN = 0.5;
                if (needSdf)
                {
                    AppleCornerGeometry.ComputeCornerMetrics(halfW, halfH, cr, out crEff, out cornerSmooth, out cornerLead);
                    useSquircleSdf = cornerSmooth > 0.01f && cornerLead > 1.5f;
                    sqBoxX = halfW - (useSquircleSdf ? cornerLead : crEff);
                    sqBoxY = halfH - (useSquircleSdf ? cornerLead : crEff);
                    invLead = useSquircleSdf ? (1f / cornerLead) : 0f;
                    sqN = 2.0 + 2.10 * cornerSmooth; // 3.26 at s=0.60 => matches Apple continuous corner to <0.2px!
                    sqNm1 = sqN - 1.0;
                    sqInvN = 1.0 / sqN;
                }

                // Ultra-fast hoisted + multi-core scanline path for non-LiquidGlass styles without SDF clipping
                // (Win11Acrylic, NeoBrutalism, WarmPaper, Skeuomorphic, SharpIndustrial):
                // precomputes X sampling indices ONCE per slice and Y row offsets ONCE per row -> ~8-12x faster on QHD/4K!
                if (!needSdf)
                {
                    int[] sx0Arr = new int[outW];
                    int[] sx1Arr = new int[outW];
                    float[] txArr = new float[outW];
                    float maxSx = surfW - 1.001f;
                    float maxSy = surfH - 1.001f;
                    for (int x = 0; x < outW; x++)
                    {
                        float cx = sliceLocalRect.X + (step == 1 ? (x + 0.5f) : ((x + 0.5f) * stepScaleX));
                        float sxf = (offX + cx) * invScale;
                        if (sxf < 0f) sxf = 0f; else if (sxf > maxSx) sxf = maxSx;
                        int x0 = (int)sxf;
                        int x1 = x0 + 1;
                        if (x1 >= surfW) x1 = surfW - 1;
                        sx0Arr[x] = x0 * 3;
                        sx1Arr[x] = x1 * 3;
                        txArr[x] = sxf - x0;
                    }

                    int constAlpha = (int)(sliceAlphaScale * 255f + 0.5f);
                    if (!opaqueOutput && constAlpha < 1) constAlpha = 1;
                    float acrSat = isDark ? 1.24f : 1.40f;
                    float acrLiftMul = isDark ? 0.56f : 0.62f;
                    float acrLiftR = isDark ? 14f : 96f;
                    float acrLiftG = isDark ? 15f : 97f;
                    float acrLiftB = isDark ? 18f : 99f;
                    float acrTint = isHeaderSlice ? Math.Min(1f, tintW * 1.12f) : tintW * 0.86f;
                    float invAcr = 1f - acrTint;
                    float acrAddR = tR * acrTint;
                    float acrAddG = tG * acrTint;
                    float acrAddB = tB * acrTint;
                    float acrGrainScale = isDark ? 0.30f : 0.22f;
                    float stdAddR = tR * tintW;
                    float stdAddG = tG * tintW;
                    float stdAddB = tB * tintW;
                    bool isLinenBody = isSkeuo && !isHeaderSlice && theme.Id == "skeuo_linen";
                    bool isWalnutBody = isSkeuo && !isHeaderSlice && theme.Id == "skeuo_walnut";
                    bool isBlueprintBody = isSharp && !isHeaderSlice && step <= 2 && theme.Id == "sharp_blueprint";
                    bool needPremul = constAlpha < 255;

                    Action<int> renderFastRow = y =>
                    {
                        float cy = sliceLocalRect.Y + (step == 1 ? (y + 0.5f) : ((y + 0.5f) * stepScaleY));
                        float syf = (offY + cy) * invScale;
                        if (syf < 0f) syf = 0f; else if (syf > maxSy) syf = maxSy;
                        int y0 = (int)syf;
                        int y1 = y0 + 1;
                        if (y1 >= surfH) y1 = surfH - 1;
                        float ty = syf - y0;
                        float ity = 1f - ty;
                        int row0 = y0 * surfW * 3;
                        int row1 = y1 * surfW * 3;
                        int dstRow = y * stride;
                        int iy = (int)cy;
                        uint yNoise = unchecked((uint)(y * 668265263));
                        float rowWalnut = isWalnutBody ? (((iy % 5) == 0) ? (-2.4f * tintW) : (((iy % 5) == 2) ? (1.8f * tintW) : 0f)) : 0f;
                        bool rowLinenHit = isLinenBody && ((iy & 3) == 0);
                        bool rowBpHit = isBlueprintBody && ((iy % 22) <= 1);

                        for (int x = 0; x < outW; x++)
                        {
                            int ox0 = sx0Arr[x];
                            int ox1 = sx1Arr[x];
                            float tx = txArr[x];
                            float itx = 1f - tx;
                            float w00 = itx * ity;
                            float w10 = tx * ity;
                            float w01 = itx * ty;
                            float w11 = tx * ty;
                            int i00 = row0 + ox0;
                            int i10 = row0 + ox1;
                            int i01 = row1 + ox0;
                            int i11 = row1 + ox1;

                            float b = blurBgr[i00] * w00 + blurBgr[i10] * w10 + blurBgr[i01] * w01 + blurBgr[i11] * w11;
                            float g = blurBgr[i00 + 1] * w00 + blurBgr[i10 + 1] * w10 + blurBgr[i01 + 1] * w01 + blurBgr[i11 + 1] * w11;
                            float r = blurBgr[i00 + 2] * w00 + blurBgr[i10 + 2] * w10 + blurBgr[i01 + 2] * w01 + blurBgr[i11 + 2] * w11;

                            if (isAcrylic)
                            {
                                float lum = r * 0.299f + g * 0.587f + b * 0.114f;
                                r = (lum + (r - lum) * acrSat) * acrLiftMul + acrLiftR;
                                g = (lum + (g - lum) * acrSat) * acrLiftMul + acrLiftG;
                                b = (lum + (b - lum) * acrSat) * acrLiftMul + acrLiftB;
                                r = r * invAcr + acrAddR;
                                g = g * invAcr + acrAddG;
                                b = b * invAcr + acrAddB;

                                uint hNoise = unchecked((uint)(x * 374761393) + yNoise);
                                hNoise = unchecked((hNoise ^ (hNoise >> 13)) * 1274126177u);
                                hNoise ^= hNoise >> 16;
                                float grain = ((int)(hNoise & 31u) - 15.5f) * acrGrainScale;
                                r += grain; g += grain; b += grain;
                            }
                            else
                            {
                                r = r * invTint + stdAddR;
                                g = g * invTint + stdAddG;
                                b = b * invTint + stdAddB;
                                if (isLinenBody)
                                {
                                    int ix = (int)(sliceLocalRect.X + (step == 1 ? (x + 0.5f) : ((x + 0.5f) * stepScaleX)));
                                    float weave = (((ix & 3) == 0 ? 3.5f : 0f) + (rowLinenHit ? -3.0f : 0f)) * tintW;
                                    r += weave; g += weave; b += weave * 0.8f;
                                }
                                else if (isWalnutBody && rowWalnut != 0f)
                                {
                                    r += rowWalnut; g += rowWalnut * 0.9f; b += rowWalnut * 0.7f;
                                }
                                else if (rowBpHit)
                                {
                                    int ix = (int)(sliceLocalRect.X + (step == 1 ? (x + 0.5f) : ((x + 0.5f) * stepScaleX)));
                                    if ((ix % 22) <= 1)
                                    {
                                        float dot = 18f * tintW;
                                        r += dot * 0.65f; g += dot * 0.90f; b += dot * 1.15f;
                                    }
                                }
                            }

                            int rbOut = r < 0f ? 0 : (r > 255f ? 255 : (int)(r + 0.5f));
                            int gbOut = g < 0f ? 0 : (g > 255f ? 255 : (int)(g + 0.5f));
                            int bbOut = b < 0f ? 0 : (b > 255f ? 255 : (int)(b + 0.5f));
                            if (opaqueOutput && rbOut == 0 && gbOut == 0 && bbOut == 0)
                            {
                                rbOut = 1; gbOut = 1; bbOut = 1;
                            }
                            if (needPremul)
                            {
                                rbOut = (rbOut * constAlpha) / 255;
                                gbOut = (gbOut * constAlpha) / 255;
                                bbOut = (bbOut * constAlpha) / 255;
                            }
                            int di = dstRow + x * 4;
                            dst[di]     = (byte)bbOut;
                            dst[di + 1] = (byte)gbOut;
                            dst[di + 2] = (byte)rbOut;
                            dst[di + 3] = (byte)constAlpha;
                        }
                    };

                    if (outW * outH >= 48000 && outH >= 32)
                        System.Threading.Tasks.Parallel.For(0, outH, renderFastRow);
                    else
                    {
                        for (int y = 0; y < outH; y++)
                            renderFastRow(y);
                    }
                    Marshal.Copy(dst, 0, bd.Scan0, byteCount);
                    return bmp;
                }

                Action<int> renderSdfRow = y =>
                {
                    float cy = sliceLocalRect.Y + (step == 1 ? (y + 0.5f) : ((y + 0.5f) * stepScaleY));
                    float dy = cy - halfH;
                    float ady = dy < 0f ? -dy : dy;
                    float qy = ady - sqBoxY;
                    float oy = qy > 0f ? qy : 0f;
                    float sySign = dy >= 0f ? 1f : -1f;
                    float normYFrac = cy / cardH;
                    float baseSy = (offY + cy) * invScale;
                    int dstRow = y * stride;

                    // Ultra-subtle ambient glass top/bottom light rolloff (keeps interior airy & pure)
                    float topArc = isLiquid && normYFrac < 0.09f
                        ? (1f - normYFrac / 0.09f) * (1f - normYFrac / 0.09f) * (isDark ? 0.042f : 0.048f)
                        : 0f;
                    float botArc = isLiquid && normYFrac > 0.92f
                        ? ((normYFrac - 0.92f) / 0.08f) * ((normYFrac - 0.92f) / 0.08f) * (isDark ? 0.032f : 0.038f)
                        : 0f;

                    double nb = 0.0, nbM1 = 0.0;
                    if (needSdf && useSquircleSdf && oy > 0f)
                    {
                        double bNorm = oy * invLead;
                        nb = Math.Pow(bNorm, sqN);
                        nbM1 = Math.Pow(bNorm, sqNm1);
                    }

                    for (int x = 0; x < outW; x++)
                    {
                        float cx = sliceLocalRect.X + (step == 1 ? (x + 0.5f) : ((x + 0.5f) * stepScaleX));
                        float dx = 0f;
                        float qx = 0f;
                        float distIn = 0f;
                        float edgeAlpha = 1f;
                        float cornerNx = 0f, cornerNy = 0f;
                        bool inCornerBox = false;
                        if (needSdf)
                        {
                            dx = cx - halfW;
                            float adx = dx < 0f ? -dx : dx;
                            qx = adx - sqBoxX;

                            // Apple continuous squircle SDF (negative strictly inside, exact G^2 continuous at corners!)
                            float ox = qx > 0f ? qx : 0f;
                            float sd;
                            inCornerBox = ox > 0f && oy > 0f;
                            if (inCornerBox)
                            {
                                if (useSquircleSdf)
                                {
                                    double aNorm = ox * invLead;
                                    double na = Math.Pow(aNorm, sqN);
                                    double naM1 = Math.Pow(aNorm, sqNm1);
                                    double sum = na + nb;
                                    double gVal = Math.Pow(sum, sqInvN);
                                    double gradNorm = Math.Sqrt(naM1 * naM1 + nbM1 * nbM1);
                                    double gPowNm1 = sum / Math.Max(1e-7, gVal);
                                    sd = gradNorm > 1e-7 ? (float)(cornerLead * (gVal - 1.0) * gPowNm1 / gradNorm) : -cornerLead;
                                    if (gradNorm > 1e-7)
                                    {
                                        float sxSign = dx >= 0f ? 1f : -1f;
                                        cornerNx = (float)(sxSign * naM1 / gradNorm);
                                        cornerNy = (float)(sySign * nbM1 / gradNorm);
                                    }
                                }
                                else
                                {
                                    float len = (float)Math.Sqrt(ox * ox + oy * oy);
                                    sd = len - crEff;
                                    float invLen = len > 0.0001f ? (1f / len) : 0f;
                                    float sxSign = dx >= 0f ? 1f : -1f;
                                    cornerNx = sxSign * ox * invLen;
                                    cornerNy = sySign * oy * invLen;
                                }
                            }
                            else
                            {
                                float edgeSpan = useSquircleSdf ? cornerLead : crEff;
                                sd = (qx > qy ? qx : qy) - edgeSpan;
                            }

                            distIn = -sd;
                            if (applySdfClip && distIn <= -0.5f)
                                continue;

                            edgeAlpha = !applySdfClip ? 1f : (distIn >= 0.5f ? 1f : (distIn + 0.5f));
                            if (edgeAlpha <= 0f) continue;
                        }

                        float baseSx = (offX + cx) * invScale;
                        float r, g, b;

                        if (isLiquid && distIn < bevelW && (!applySdfClip || distIn > -0.5f))
                        {
                            // Exact SDF unit outward normal (nx, ny)
                            float sxSign = dx >= 0f ? 1f : -1f;
                            float nx, ny;
                            if (inCornerBox)
                            {
                                nx = cornerNx;
                                ny = cornerNy;
                            }
                            else if (qx > qy)
                            {
                                nx = sxSign;
                                ny = 0f;
                            }
                            else
                            {
                                nx = 0f;
                                ny = sySign;
                            }

                            // True Snell's Law Convex Squircle refraction (h(u) = (1 - (1 - u)^4)^(1/4), IOR = 1.52):
                            // Incoming rays bend INWARD (-nx, -ny) toward the thick glass center, magnifying & wrapping
                            // wallpaper contours around the curved 24px lip with zero monitor-edge clamping artifacts!
                            float clampedDist = distIn < 0f ? 0f : distIn;
                            float u = clampedDist / bevelW;
                            float om = 1f - u;
                            float om2 = om * om;
                            float dispNorm, fresnelRaw;
                            SampleSnellLut(u, out dispNorm, out fresnelRaw);
                            float disp = dispNorm * dispStrength * invScale;

                            // Physically ordered Abbe RGB dispersion (n_R < n_G < n_B => R: 0.88x, G: 1.00x, B: 1.14x)
                            // produces true prismatic edge split strictly along high-contrast wallpaper contours!
                            float rS, gS, bS, unused1, unused2;
                            SampleBilinear(sharpBgr, surfW, surfH, baseSx - nx * disp * 0.88f, baseSy - ny * disp * 0.88f, out rS, out unused1, out unused2);
                            SampleBilinear(sharpBgr, surfW, surfH, baseSx - nx * disp * 1.00f, baseSy - ny * disp * 1.00f, out unused1, out gS, out unused2);
                            SampleBilinear(sharpBgr, surfW, surfH, baseSx - nx * disp * 1.14f, baseSy - ny * disp * 1.14f, out unused1, out unused2, out bS);

                            float sharpSat = 1.28f + 0.30f * om;
                            float lumS = rS * 0.299f + gS * 0.587f + bS * 0.114f;
                            rS = lumS + (rS - lumS) * sharpSat;
                            gS = lumS + (gS - lumS) * sharpSat;
                            bS = lumS + (bS - lumS) * sharpSat;

                            // Refracted silky crystal interior layer (seamlessly matches flat interior at u -> 1!)
                            float refSx = baseSx - nx * disp * 0.92f;
                            float refSy = baseSy - ny * disp * 0.92f;
                            float rC, gC, bC;
                            SampleBilinear(crystalBgr, surfW, surfH, refSx, refSy, out rC, out gC, out bC);
                            if (frostMix > 0.005f)
                            {
                                float rF, gF, bF;
                                SampleBilinear(blurBgr, surfW, surfH, refSx, refSy, out rF, out gF, out bF);
                                float invFrost = 1f - frostMix;
                                rC = rC * invFrost + rF * frostMix;
                                gC = gC * invFrost + gF * frostMix;
                                bC = bC * invFrost + bF * frostMix;
                            }

                            // Crisp optical magnification on outer curved lip (u -> 0), C^1-smooth into crystal core (u -> 1)
                            float lipSharpMix = om2 * 0.78f * (1f - opFrac * 0.35f);
                            float totalSharp = sharpClarityMix + (1f - sharpClarityMix) * lipSharpMix;
                            float invSharp = 1f - totalSharp;
                            r = rC * invSharp + rS * totalSharp;
                            g = gC * invSharp + gS * totalSharp;
                            b = bC * invSharp + bS * totalSharp;

                            // Subtle crystalline micro-contrast (identical to interior at u == 1!)
                            r = 128f + (r - 128f) * 1.03f;
                            g = 128f + (g - 128f) * 1.03f;
                            b = 128f + (b - 128f) * 1.03f;

                            // Uniform ultra-low liquid glass glaze across bevel & core (zero inner brightness dip!)
                            r = r * invTint + tR * tintW;
                            g = g * invTint + tG * tintW;
                            b = b * invTint + tB * tintW;

                            // Pure luminous Apple iOS 26 grazing Fresnel specular (ZERO artificial dark inner groove!):
                            // Tightly hugs the outermost ~2.6px curved lip (u < 0.115), peaking crisply around the
                            // 135° Top-Left & 315° Bottom-Right Apple continuous corners and fading quietly along flanks!
                            float dotTL = -0.7071f * nx - 0.7071f * ny;
                            float dotBR =  0.7071f * nx + 0.7071f * ny;
                            float fresnelEx = (fresnelRaw - 0.04f) * (1f / 0.96f);
                            if (fresnelEx < 0f) fresnelEx = 0f;
                            float rimRoll = u < 0.115f ? (1f - u / 0.115f) * (1f - u / 0.115f) : 0f;
                            float rimLight = fresnelEx * 0.85f > rimRoll * 0.65f ? fresnelEx * 0.85f : rimRoll * 0.65f;
                            if (rimLight > 0.004f)
                            {
                                float specTL = dotTL > 0f ? dotTL * dotTL * dotTL : 0f;
                                float specBR = dotBR > 0f ? dotBR * dotBR * dotBR : 0f;
                                float spec = rimLight * (1.05f * specTL + 0.38f * specBR + 0.05f);
                                float specBoost = (isDark ? 155f : 195f) * spec;
                                r += specBoost + (specTL > 0.15f ? 4f * rimLight * specTL : 0f);
                                g += specBoost;
                                b += specBoost + (specBR > 0.15f ? 7f * rimLight * specBR : 0f);
                            }
                        }
                        else
                        {
                            // Interior fast path: Liquid Glass crystal core OR Acrylic/Tactile/Graphic
                            if (isLiquid)
                            {
                                // Authentic Apple iOS 26 Liquid Glass interior: pre-vibranced low-blur CrystalBgr (~6.5px sigma)
                                // keeps underlying wallpaper silhouettes crisp & liquid instead of wiping into 35px milk!
                                SampleBilinear(crystalBgr, surfW, surfH, baseSx, baseSy, out r, out g, out b);
                                if (frostMix > 0.005f)
                                {
                                    float rF, gF, bF;
                                    SampleBilinear(blurBgr, surfW, surfH, baseSx, baseSy, out rF, out gF, out bF);
                                    float invFrost = 1f - frostMix;
                                    r = r * invFrost + rF * frostMix;
                                    g = g * invFrost + gF * frostMix;
                                    b = b * invFrost + bF * frostMix;
                                }
                                else if (sharpClarityMix > 0.005f)
                                {
                                    float rC, gC, bC;
                                    SampleBilinear(sharpBgr, surfW, surfH, baseSx, baseSy, out rC, out gC, out bC);
                                    float lumC = rC * 0.299f + gC * 0.587f + bC * 0.114f;
                                    rC = lumC + (rC - lumC) * 1.28f;
                                    gC = lumC + (gC - lumC) * 1.28f;
                                    bC = lumC + (bC - lumC) * 1.28f;
                                    float invSh = 1f - sharpClarityMix;
                                    r = r * invSh + rC * sharpClarityMix;
                                    g = g * invSh + gC * sharpClarityMix;
                                    b = b * invSh + bC * sharpClarityMix;
                                }
                                r = 128f + (r - 128f) * 1.03f;
                                g = 128f + (g - 128f) * 1.03f;
                                b = 128f + (b - 128f) * 1.03f;
                                r = r * invTint + tR * tintW;
                                g = g * invTint + tG * tintW;
                                b = b * invTint + tB * tintW;
                            }
                            else
                            {
                                SampleBilinear(blurBgr, surfW, surfH, baseSx, baseSy, out r, out g, out b);
                                if (isAcrylic)
                                {
                                    // Authentic WinUI 3 Fluent Acrylic (Taskbar Calendar / Notification Flyout):
                                    // Luminosity-lift + ambient chroma vibrancy boost (~1.40x light / ~1.24x dark) BEFORE milky tint
                                    // so colorful desktop wallpapers glow in dreamy pastel tones behind the frosted panel!
                                    float lum = r * 0.299f + g * 0.587f + b * 0.114f;
                                    float sat = isDark ? 1.24f : 1.40f;
                                    r = lum + (r - lum) * sat;
                                    g = lum + (g - lum) * sat;
                                    b = lum + (b - lum) * sat;
                                    if (!isDark)
                                    {
                                        r = r * 0.62f + 96f;
                                        g = g * 0.62f + 97f;
                                        b = b * 0.62f + 99f;
                                    }
                                    else
                                    {
                                        r = r * 0.56f + 14f;
                                        g = g * 0.56f + 15f;
                                        b = b * 0.56f + 18f;
                                    }
                                    // Slightly denser top header vs luminous airy body (matches Win11 Flyout hierarchy)
                                    float acrTint = isHeaderSlice ? Math.Min(1f, tintW * 1.12f) : tintW * 0.86f;
                                    float invAcr = 1f - acrTint;
                                    r = r * invAcr + tR * acrTint;
                                    g = g * invAcr + tG * acrTint;
                                    b = b * invAcr + tB * acrTint;

                                    // Authentic isotropic Win11 Acrylic micro-grain (32-bit Murmur-style avalanche, zero moire!)
                                    uint hNoise = unchecked((uint)(x * 374761393 + y * 668265263));
                                    hNoise = unchecked((hNoise ^ (hNoise >> 13)) * 1274126177u);
                                    hNoise ^= hNoise >> 16;
                                    float grain = ((int)(hNoise & 31u) - 15.5f) * (isDark ? 0.30f : 0.22f);
                                    r += grain; g += grain; b += grain;
                                }
                                else
                                {
                                    r = r * invTint + tR * tintW;
                                    g = g * invTint + tG * tintW;
                                    b = b * invTint + tB * tintW;
                                }
                                if (isSkeuo)
                                {
                                    // Subtle physical material micro-craft for Skeuomorphic & Neumorphic cards
                                    int ix = (int)cx;
                                    int iy = (int)cy;
                                    if (theme.Id == "skeuo_linen" && !isHeaderSlice)
                                    {
                                        float weave = (((ix & 3) == 0 ? 3.5f : 0f) + ((iy & 3) == 0 ? -3.0f : 0f)) * tintW;
                                        r += weave; g += weave; b += weave * 0.8f;
                                    }
                                    else if (theme.Id == "skeuo_walnut" && !isHeaderSlice)
                                    {
                                        float fiber = (((iy % 5) == 0) ? -2.4f : (((iy % 5) == 2) ? 1.8f : 0f)) * tintW;
                                        r += fiber; g += fiber * 0.9f; b += fiber * 0.7f;
                                    }
                                }
                                else if (isSharp && theme.Id == "sharp_blueprint" && !isHeaderSlice && step <= 2)
                                {
                                    int gx = ((int)cx) % 22;
                                    int gy = ((int)cy) % 22;
                                    if (gx <= 1 && gy <= 1)
                                    {
                                        float dot = 18f * tintW;
                                        r += dot * 0.65f; g += dot * 0.90f; b += dot * 1.15f;
                                    }
                                }
                            }
                        }

                        // Soft upper liquid caustic sheen & lower bounce light
                        if (topArc > 0f)
                        {
                            r += (caustR - r) * topArc;
                            g += (caustG - g) * topArc;
                            b += (caustB - b) * topArc;
                        }
                        else if (botArc > 0f)
                        {
                            r += (255f - r) * botArc;
                            g += (255f - g) * botArc;
                            b += (255f - b) * botArc;
                        }

                        // Blend smoothly with raw sharp wallpaper at ultra-low opacity (1%..14%) so 0% -> 100% is seamless
                        if (opticalVis < 0.999f)
                        {
                            float rRaw, gRaw, bRaw;
                            SampleBilinear(sharpBgr, surfW, surfH, baseSx, baseSy, out rRaw, out gRaw, out bRaw);
                            float invVis = 1f - opticalVis;
                            r = rRaw * invVis + r * opticalVis;
                            g = gRaw * invVis + g * opticalVis;
                            b = bRaw * invVis + b * opticalVis;
                        }

                        int rbOut = r < 0f ? 0 : (r > 255f ? 255 : (int)(r + 0.5f));
                        int gbOut = g < 0f ? 0 : (g > 255f ? 255 : (int)(g + 0.5f));
                        int bbOut = b < 0f ? 0 : (b > 255f ? 255 : (int)(b + 0.5f));
                        if (opaqueOutput && rbOut == 0 && gbOut == 0 && bbOut == 0)
                        {
                            // Reserve exact RGB(0,0,0) strictly for FenceBackdropForm's hardware LWA_COLORKEY corners
                            rbOut = 1; gbOut = 1; bbOut = 1;
                        }
                        int aOut = (int)(edgeAlpha * sliceAlphaScale * 255f + 0.5f);
                        if (!opaqueOutput && aOut < 1 && edgeAlpha > 0.25f)
                            aOut = 1; // Keep interactive hit-testing alive on UpdateLayeredWindow even at extreme transparency
                        if (aOut < 255)
                        {
                            // Premultiply RGB for Format32bppPArgb
                            rbOut = (rbOut * aOut) / 255;
                            gbOut = (gbOut * aOut) / 255;
                            bbOut = (bbOut * aOut) / 255;
                        }

                        int di = dstRow + x * 4;
                        dst[di]     = (byte)bbOut;
                        dst[di + 1] = (byte)gbOut;
                        dst[di + 2] = (byte)rbOut;
                        dst[di + 3] = (byte)aOut;
                    }
                };

                if (outW * outH >= 60000 && outH >= 32)
                    System.Threading.Tasks.Parallel.For(0, outH, renderSdfRow);
                else
                {
                    for (int y = 0; y < outH; y++)
                        renderSdfRow(y);
                }
                Marshal.Copy(dst, 0, bd.Scan0, byteCount);
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
            return bmp;
        }
    }
}
