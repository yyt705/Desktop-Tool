using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Windows.Automation;
using Microsoft.Win32;

namespace DeskFences
{
    internal sealed class DesktopDragGesture
    {
        private readonly Dictionary<string, Point> _origins = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
        private string _anchor;
        private Point _press, _drop, _delta;
        private long _released = -1;
        private bool _anchorMoved;
        public bool Pressed { get { return _anchor != null && _released < 0; } }
        public bool HasPendingRelease { get { return _released >= 0 && _origins.Count > 0; } }
        public Point DropPoint { get { return _drop; } }
        public Point PressPoint { get { return _press; } }
        public string SingleAnchorId { get { return _origins.Count == 1 ? _anchor : null; } }
        public string AnchorId { get { return _anchor; } }
        public int OriginCount { get { return _origins.Count; } }

        public List<string> GetOriginIds()
        {
            return new List<string>(_origins.Keys);
        }

        public Dictionary<string, Point> CopyOrigins()
        {
            return new Dictionary<string, Point>(_origins, StringComparer.OrdinalIgnoreCase);
        }

        public bool TryGetOriginPosition(string identity, out Point origin)
        {
            origin = Point.Empty;
            return !string.IsNullOrEmpty(identity) && _origins.TryGetValue(identity, out origin);
        }

        public bool TryPeekGroupInsertionDrag(
            IEnumerable<DesktopIconInfo> icons,
            DesktopGridMetrics metrics,
            long now,
            out List<string> groupIds,
            out string anchorId,
            out Point dropPt,
            out Dictionary<string, Point> originClientPositions,
            out bool allMoved,
            out bool waitingForSettle,
            long minUnmovedSettleMs = 0)
        {
            groupIds = null;
            anchorId = null;
            dropPt = Point.Empty;
            originClientPositions = null;
            allMoved = false;
            waitingForSettle = false;
            if (_released < 0 || _origins.Count == 0 || string.IsNullOrEmpty(_anchor)) return false;
            if (now - _released > 1200) { Cancel(); return false; }

            int minDragPx = Math.Max(16, Math.Min(metrics.CellWidth, metrics.CellHeight) / 3);
            if (Math.Abs(_delta.X) < minDragPx && Math.Abs(_delta.Y) < minDragPx)
                return false;

            bool anchorFoundAndSelected = false;
            var matchedIds = new List<string>(_origins.Count);
            var matchedOrigins = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
            int movedCount = 0;

            foreach (var ic in icons)
            {
                if (string.IsNullOrEmpty(ic.Identity)) continue;
                Point orig;
                if (!_origins.TryGetValue(ic.Identity, out orig)) continue;
                if (!ic.Selected)
                {
                    if (string.Equals(ic.Identity, _anchor, StringComparison.OrdinalIgnoreCase))
                        return false;
                    continue;
                }
                if (string.Equals(ic.Identity, _anchor, StringComparison.OrdinalIgnoreCase))
                    anchorFoundAndSelected = true;
                matchedIds.Add(ic.Identity);
                matchedOrigins[ic.Identity] = orig;
                if (ic.ClientPosition != orig)
                    movedCount++;
            }

            if (!anchorFoundAndSelected || matchedIds.Count == 0)
                return false;

            allMoved = (movedCount == matchedIds.Count);
            if (!allMoved && minUnmovedSettleMs > 0 && now >= _released && (now - _released) < minUnmovedSettleMs)
            {
                waitingForSettle = true;
                return false;
            }

            groupIds = matchedIds;
            anchorId = _anchor;
            dropPt = _drop;
            originClientPositions = matchedOrigins;
            return true;
        }

        public bool TryPeekSingleInsertionDrag(
            IEnumerable<DesktopIconInfo> icons,
            DesktopGridMetrics metrics,
            long now,
            out string anchorId,
            out Point dropPt,
            out Point originClientPos,
            out bool anchorMoved,
            long minUnmovedSettleMs = 0)
        {
            anchorId = null;
            dropPt = Point.Empty;
            originClientPos = Point.Empty;
            anchorMoved = false;
            if (_released < 0 || _origins.Count != 1 || string.IsNullOrEmpty(_anchor)) return false;
            if (now - _released > 1200) { Cancel(); return false; }

            int minDragPx = Math.Max(16, Math.Min(metrics.CellWidth, metrics.CellHeight) / 3);
            if (Math.Abs(_delta.X) < minDragPx && Math.Abs(_delta.Y) < minDragPx)
                return false;

            foreach (var ic in icons)
            {
                if (!string.Equals(ic.Identity, _anchor, StringComparison.OrdinalIgnoreCase)) continue;
                if (!ic.Selected) return false;
                Point orig = _origins[_anchor];
                bool moved = ic.ClientPosition != orig;
                // On real Windows Explorer, OLE DoDragDrop commits ~15-70ms AFTER WM_LBUTTONUP:
                // wait minUnmovedSettleMs before assuming dx==0 means Explorer bounced back to origin,
                // so we NEVER fire reflow prematurely and race with Explorer's own drop!
                // If Explorer already moved/bounced the icon (moved == true), consume it immediately!
                if (!moved && minUnmovedSettleMs > 0 && now >= _released && (now - _released) < minUnmovedSettleMs)
                    return false;
                anchorId = _anchor;
                dropPt = _drop;
                originClientPos = orig;
                anchorMoved = moved;
                return true;
            }
            return false;
        }

        public bool WaitingForItem(string identity)
        {
            return _released >= 0 && _origins.ContainsKey(identity);
        }

        public DesktopDragGesture DetachPendingRelease()
        {
            if (!HasPendingRelease) return null;
            var copy = new DesktopDragGesture
            {
                _anchor = _anchor,
                _press = _press,
                _drop = _drop,
                _delta = _delta,
                _released = _released,
                _anchorMoved = _anchorMoved
            };
            foreach (var kv in _origins)
                copy._origins[kv.Key] = kv.Value;
            Cancel();
            return copy;
        }

        public void Cancel()
        {
            _origins.Clear();
            _anchor = null;
            _released = -1;
            _anchorMoved = false;
        }

        public void Begin(Point press, IEnumerable<DesktopIconInfo> icons)
        {
            Cancel();
            _press = press;
            DesktopIconInfo hit = new DesktopIconInfo();
            int bestPriority = -1;
            double bestDistSq = double.MaxValue;
            foreach (var icon in icons)
            {
                if (string.IsNullOrEmpty(icon.Identity)) continue;
                bool directHit = icon.IconBounds.Contains(press) || icon.LabelBounds.Contains(press);
                bool boxHit = !directHit && icon.ScreenBounds.Contains(press);
                bool haloHit = !directHit && !boxHit && icon.ScreenBounds.Width > 0 && icon.ScreenBounds.Height > 0 &&
                               Rectangle.Inflate(icon.ScreenBounds, 6, 6).Contains(press);
                if (!directHit && !boxHit && !haloHit) continue;

                int priority = (directHit ? 3 : (boxHit ? 2 : 0)) + (icon.Selected ? 2 : 0);
                Rectangle refRect = directHit ? (icon.IconBounds.Contains(press) ? icon.IconBounds : icon.LabelBounds) : icon.ScreenBounds;
                double cx = refRect.Left + refRect.Width * 0.5;
                double cy = refRect.Top + refRect.Height * 0.5;
                double distSq = (press.X - cx) * (press.X - cx) + (press.Y - cy) * (press.Y - cy);

                if (priority > bestPriority || (priority == bestPriority && distSq < bestDistSq))
                {
                    bestPriority = priority;
                    bestDistSq = distSq;
                    hit = icon;
                }
            }
            if (string.IsNullOrEmpty(hit.Identity)) return;
            _anchor = hit.Identity;
            foreach (var icon in icons)
                if (!string.IsNullOrEmpty(icon.Identity) && (icon.Identity == _anchor || (hit.Selected && icon.Selected)))
                    _origins[icon.Identity] = icon.ClientPosition;
        }

        public void Release(Point point, bool onDesktop, Size dragThreshold, long now)
        {
            _drop = point;
            _delta = new Point(point.X - _press.X, point.Y - _press.Y);
            if (_anchor == null || !onDesktop ||
                (Math.Abs(_delta.X) < Math.Max(1, dragThreshold.Width / 2) &&
                 Math.Abs(_delta.Y) < Math.Max(1, dragThreshold.Height / 2)))
            {
                Cancel();
                return;
            }
            _released = now;
        }

        public HashSet<string> MovedItems(IEnumerable<DesktopIconInfo> icons, DesktopGridMetrics metrics, long now)
        {
            var moved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (_released < 0) return moved;
            if (now - _released > 1200) { Cancel(); return moved; }
            // Allow up to ~2.25 cells of slack so Explorer's snap-to-grid collision bump
            // (when dropping onto occupied slots or multi-selecting into a crowded fence) is
            // still recognized, while large unrelated Explorer reflows remain rejected.
            int tolX = Math.Max(3, metrics.CellWidth * 2 + metrics.CellWidth / 4 + 2);
            int tolY = Math.Max(3, metrics.CellHeight * 2 + metrics.CellHeight / 4 + 2);
            foreach (var icon in icons)
            {
                Point origin;
                if (!icon.Selected || string.IsNullOrEmpty(icon.Identity) || !_origins.TryGetValue(icon.Identity, out origin)) continue;
                int dx = icon.ClientPosition.X - origin.X, dy = icon.ClientPosition.Y - origin.Y;
                if ((dx != 0 || dy != 0) &&
                    Math.Abs(dx - _delta.X) <= tolX &&
                    Math.Abs(dy - _delta.Y) <= tolY)
                    moved.Add(icon.Identity);
            }
            _anchorMoved |= moved.Contains(_anchor);
            if (!_anchorMoved) moved.Clear();
            foreach (string id in moved) _origins.Remove(id);
            if (_origins.Count == 0) Cancel();
            return moved;
        }
    }

    public enum FenceSortMode { CompactOrder, Name, Type, ModifiedTime }

    internal enum DesktopMenuCommand { None, NewItem, Paste }

    internal sealed class DesktopMenuPlacement
    {
        public string FenceId { get; private set; }
        public Point Click { get; private set; }
        public DesktopMenuCommand Command { get; private set; }
        private HashSet<string> _existing, _pastePaths;
        private long _confirmed;

        public void Cancel()
        {
            FenceId = null;
            Command = DesktopMenuCommand.None;
            _existing = null;
            _pastePaths = null;
        }

        public void Open(string fenceId, Point click)
        {
            Cancel();
            FenceId = fenceId;
            Click = click;
        }

        public bool ShouldCancelOnKey(Keys key, bool releasedPopup)
        {
            if (key == Keys.Escape) return true;
            if (FenceId == null || Command != DesktopMenuCommand.None || releasedPopup) return false;
            switch (key)
            {
                case Keys.Up: case Keys.Down: case Keys.Left: case Keys.Right:
                case Keys.Home: case Keys.End: case Keys.Return:
                    return false;
                default:
                    return true;
            }
        }

        public void Confirm(DesktopMenuCommand command, IEnumerable<string> existing, IEnumerable<string> pastePaths, long now)
        {
            if (FenceId == null) return;
            _existing = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
            _pastePaths = new HashSet<string>(pastePaths ?? new string[0], StringComparer.OrdinalIgnoreCase);
            Command = command;
            _confirmed = now;
        }

        public bool Take(DesktopIconInfo icon, bool isBeingEdited, long now)
        {
            if (Command == DesktopMenuCommand.None) return false;
            if (now - _confirmed > 2000) { Cancel(); return false; }
            if (!icon.Selected || string.IsNullOrEmpty(icon.Identity) || _existing.Contains(icon.Identity)) return false;
            if (Command == DesktopMenuCommand.NewItem && isBeingEdited) { Cancel(); return true; }
            if (Command != DesktopMenuCommand.Paste) return false;
            if (!ConsumePasteMatch(icon.ParsingName)) return false;
            if (_pastePaths.Count == 0) Cancel();
            return true;
        }

        private bool ConsumePasteMatch(string actualPath)
        {
            if (_pastePaths == null || string.IsNullOrEmpty(actualPath)) return false;
            if (_pastePaths.Remove(actualPath)) return true;

            // Handle desktop-to-desktop duplicate paste (e.g. "file - 副本.txt", "file - Copy (2).txt")
            string actualDir = Path.GetDirectoryName(actualPath);
            string actualExt = Path.GetExtension(actualPath);
            string actualStem = Path.GetFileNameWithoutExtension(actualPath);
            if (string.IsNullOrEmpty(actualStem)) return false;

            string matchedExpected = null;
            foreach (string expected in _pastePaths)
            {
                string expDir = Path.GetDirectoryName(expected);
                string expExt = Path.GetExtension(expected);
                string expStem = Path.GetFileNameWithoutExtension(expected);
                if (!string.Equals(actualDir, expDir, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(actualExt, expExt, StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrEmpty(expStem))
                    continue;
                if (actualStem.StartsWith(expStem + " - 副本", StringComparison.OrdinalIgnoreCase) ||
                    actualStem.StartsWith(expStem + " - Copy", StringComparison.OrdinalIgnoreCase) ||
                    actualStem.StartsWith(expStem + " (", StringComparison.OrdinalIgnoreCase))
                {
                    matchedExpected = expected;
                    break;
                }
            }
            if (matchedExpected != null)
            {
                _pastePaths.Remove(matchedExpected);
                return true;
            }
            return false;
        }

        public bool AwaitingInlineEdit(DesktopIconInfo icon)
        {
            return Command == DesktopMenuCommand.NewItem && icon.Selected && !_existing.Contains(icon.Identity);
        }
    }

    public class FenceManager : ApplicationContext
    {
        private const string StartupRegKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AppName = "DeskFences";

        public AppConfig Config { get; private set; }
        private readonly DesktopMembership _membership = new DesktopMembership();
        private readonly DesktopIconController _controller = new DesktopIconController();
        private readonly Dictionary<string, FenceChromeForm> _forms = new Dictionary<string, FenceChromeForm>();
        private readonly Dictionary<string, Point> _knownIconCells = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);

        private readonly NotifyIcon _trayIcon;
        private ContextMenuStrip _trayMenu;
        private Icon _trayAppIcon;
        private SettingsForm _settingsForm;
        private readonly Timer _watchTimer;
        private readonly Timer _burstWatchTimer;
        private readonly Timer _iconAnimTimer;
        private readonly Timer _displayChangeTimer;
        private readonly Timer _interlayerRecoveryTimer;
        private readonly Timer _widgetTimer;
        private readonly Stopwatch _iconAnimWatch = new Stopwatch();
        private readonly Stopwatch _sessionClock = Stopwatch.StartNew();
        private readonly Control _uiInvoker;
        private NativeMethods.LowLevelMouseProc _mouseHookProc;
        private IntPtr _mouseHook = IntPtr.Zero;
        private NativeMethods.WinEventDelegate _winEventProc;
        private IntPtr _winEventHook = IntPtr.Zero;
        private IntPtr _createWinEventHook = IntPtr.Zero;
        private IntPtr _menuWinEventHook = IntPtr.Zero;
        private IntPtr _burstWinEventHook = IntPtr.Zero;
        private uint _desktopHookPid;
        private uint _desktopHookTid;
        private NativeMethods.WinEventDelegate _fgWinEventProc;
        private IntPtr _fgWinEventHook = IntPtr.Zero;
        private NativeMethods.WinEventDelegate _minWinEventProc;
        private IntPtr _minWinEventHook = IntPtr.Zero;
        private readonly Dictionary<IntPtr, FenceChromeForm> _zOrderCheckScratch = new Dictionary<IntPtr, FenceChromeForm>(16);
        private long _lastIdleTrimMs;
        private Timer _zOrderRepairTimer;
        private Timer _winDBurstTimer;
        private double _winDBurstUntilMs = -1;
        private bool _winDBurstHighResHeld;
        private FileSystemWatcher _desktopWatcher;
        private FileSystemWatcher _commonDesktopWatcher;
        private long _burstUntilMs = -1;
        private bool _desktopDirty = true;
        private DesktopGridMetrics _lastGridMetrics;
        private int _lastRawItemSpacing;
        private bool _lastDropClean;
        private long _lastSnapshotRefreshMs = -10000;
        internal bool LastBeginDragUsedFastPath { get; private set; }
        internal string LastBeginDragNote { get; private set; }
        private long _lastFullScanMs = -10000;
        private long _lastTopologyCheckMs = -10000;
        private int _lastItemCount = -1;
        private bool _fencesHiddenByUser;
        private bool _lastDesktopVisible = true;

        private readonly DesktopDragGesture _desktopDrag = new DesktopDragGesture();
        private readonly List<DesktopDragGesture> _pendingCompletedDrags = new List<DesktopDragGesture>();
        private Timer _dragPreviewTimer;
        private Point _lastDesktopPressPt;
        private bool _desktopMarqueePending;
        private readonly DesktopMenuPlacement _desktopMenu = new DesktopMenuPlacement();
        private bool _nonDesktopPressActive;
        private string _externalDropFenceId;
        private Point _externalDropPt;
        private long _externalDropMs = -1;
        private List<DesktopIconInfo> _inputSnapshot = new List<DesktopIconInfo>();
        private int _pressSequence;
        private NativeMethods.LowLevelMouseProc _keyboardHookProc;
        private IntPtr _keyboardHook;
        private PopupPress _popupPress;
        private NativeMethods.HighlightedMenuItem _highlightedItem;
        private bool _readingMenuHighlight;

        private sealed class PopupPress
        {
            public IntPtr Window;
            public Point Start, End;
            public string[] Existing;
            public uint ClipboardSequence;
            public bool Released, Inspected, MenuEnded;
            public Rectangle Bounds;
            public DesktopMenuCommand Command;
            public long ReleasedAt;
        }

        private class RecentContextPlacement
        {
            public string TargetFenceId;
            public Point TargetCell;
            public long PlacedAtMs;
        }
        private readonly Dictionary<string, RecentContextPlacement> _recentContextPlacements =
            new Dictionary<string, RecentContextPlacement>(StringComparer.OrdinalIgnoreCase);

        // Fallback window for Win11 XAML right-click -> New (strictly cleared on Escape, click-away,
        // or confirmed non-creation menu commands so unrelated background files are never adopted).
        private string _recentRightClickFenceId;
        private Point _recentRightClickPt;
        private long _recentRightClickMs = -1;
        private long _recentRightClickConsumedMs = -1;

        private double _iconAnimDurationMs = 260.0;
        private double _iconAnimLastMs;
        private bool _iconAnimHighResHeld;
        private bool _iconAnimDirectValid;
        private int _iconAnimExpectedCount;
        private List<IconSlideTrack> _iconAnimTracks;
        private bool _isAnimatingIcons;
        private List<IconSlideTrack> _pendingDropOutsiderTracks;
        private bool _pendingDropSnapEnabled;
        private bool _insertionPreviewSnapSuspended;

        // Real-time live outsider icon evasion & automatic return-to-home during card drag (120 FPS LVM_SETITEMPOSITION32 springs)
        private sealed class LiveOutsiderTrack
        {
            public DesktopIconInfo OriginalInfo;
            public int Index;
            public int HomeCol;
            public int HomeRow;
            public Point HomeClientPos;
            public int TargetCol;
            public int TargetRow;
            public Point TargetClientPos;
            public double CurX;
            public double CurY;
            public double VelX;
            public double VelY;
            public Point LastSentClientPos;
            public bool EverMoved;
        }
        private Dictionary<string, LiveOutsiderTrack> _liveOutsiderTracks;
        private List<LiveOutsiderTrack> _liveOutsiderOrder;
        private Timer _liveOutsiderTimer;
        private Stopwatch _liveOutsiderWatch;
        private double _liveOutsiderLastMs;
        private bool _liveOutsiderHighResHeld;
        private bool _liveOutsiderDirectValid;
        private int _liveOutsiderExpectedItemCount;
        private bool _liveOutsiderSnapSuspended;
        private bool _liveOutsiderBlocked;
        private HashSet<long> _liveOutsiderMemberHomeCells;
        private HashSet<string> _liveOutsiderExcludedIds;

        private IntPtr _interlayerParent = IntPtr.Zero;
        private IntPtr _interlayerInsertAfter = IntPtr.Zero;
        private int _interlayerMissCount;
        private long _nextInterlayerSpawnRetryMs;
        private string _pendingInterlayerRecoveryReason;
        private bool _interlayerRecoveryVerifyPass;
        private bool _warnedAutoArrange;
        private bool _isMutatingFence;
        private bool _canMoveMembers;
        private bool _resizeIndicesValid;
        private int _resizeExpectedItemCount;
        private List<DesktopIconInfo> _dragDesktop;
        private bool _isEnforcing;
        private bool _isDrawingRegion;
        private int _attachedGeneration = -1;
        private bool _needsInitialFence;
        private bool _layoutPending;
        private bool _rebindingDesktop;
        private bool _deferredDisplayChange;
        private bool _displaySwitchPending;
        private long _displaySwitchFirstQueuedMs = -1;
        internal bool IsDisplaySwitchPending { get { return _displaySwitchPending || _rebindingDesktop; } }
        private string _lastAppliedProfileKey;
        private long _postSwitchGuardUntilMs = -1;
        private Dictionary<string, Point> _expectedSwitchCells;
        private bool _exiting;
        private bool _exitAfterInteraction;
        private long _nextLayerCheckMs;
        private FileSystemWatcher _themesWatcher;
        private Timer _wallpaperDebounceTimer;
        private bool _wallpaperDebounceForceRebuild;
        private long _lastWallpaperProbeMs = -10000;
        private long _wallpaperRecalibrateAtMs = -1;
        private int _wallpaperRecalibrateAttempts;
        private bool _wallpaperCalibrationPending;
        private int _wallpaperCheckInFlight;
        private readonly DesktopWallpaperCache.WallpaperChangeTracker _wallpaperTracker =
            new DesktopWallpaperCache.WallpaperChangeTracker();

        // Lightweight memory-buffered Win+D diagnostic telemetry (0 disk I/O during Win+D; flushed off-thread after settle)
        private double _winDDiagAnchorMs;
        private double _winDDiagUntilMs = -1;
        private int _winDDiagSeq;
        private readonly List<string> _winDDiagLines = new List<string>(128);
        private readonly object _winDDiagLock = new object();

        internal bool IsWinDDiagActive
        {
            get { return _winDDiagUntilMs > 0 && _sessionClock.Elapsed.TotalMilliseconds <= _winDDiagUntilMs; }
        }

        internal void OpenWinDDiagWindow(string trigger, bool resetAnchor = false)
        {
            double now = _sessionClock.Elapsed.TotalMilliseconds;
            lock (_winDDiagLock)
            {
                if (resetAnchor || now > _winDDiagUntilMs)
                {
                    _winDDiagSeq++;
                    _winDDiagAnchorMs = now;
                    _winDDiagLines.Add(string.Format("=== WinD#{0} [{1:HH:mm:ss.fff}] trigger={2} ===",
                        _winDDiagSeq, DateTime.Now, trigger));
                }
                _winDDiagUntilMs = Math.Max(_winDDiagUntilMs, now + 900.0);
            }
        }

        internal void RecordWinDDiag(string evt)
        {
            double now = _sessionClock.Elapsed.TotalMilliseconds;
            if (now > _winDDiagUntilMs) return;
            lock (_winDDiagLock)
            {
                if (_winDDiagLines.Count >= 400) return;
                double rel = now - _winDDiagAnchorMs;
                _winDDiagLines.Add(string.Format("  +{0,6:F1}ms | {1}", rel, evt));
            }
        }

        internal string[] DrainWinDDiagBuffer(bool force)
        {
            double now = _sessionClock.Elapsed.TotalMilliseconds;
            if (!force && now <= _winDDiagUntilMs) return null;
            lock (_winDDiagLock)
            {
                if (_winDDiagLines.Count == 0) return null;
                string[] snapshot = _winDDiagLines.ToArray();
                _winDDiagLines.Clear();
                return snapshot;
            }
        }

        private void FlushWinDDiagIfDue(bool force = false)
        {
            if (!_controller.IsOutOfProcessHost()) return;
            string[] batch = DrainWinDDiagBuffer(force);
            if (batch == null || batch.Length == 0) return;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    string logPath = Path.Combine(Path.GetTempPath(), "DeskFences_wind_diag.log");
                    if (File.Exists(logPath) && new FileInfo(logPath).Length > 131072)
                        File.WriteAllText(logPath, "");
                    File.AppendAllLines(logPath, batch);
                }
                catch { }
            });
        }

        internal string DescribeWindowBrief(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return "HWND_TOP(0)";
            if (hwnd == NativeMethods.HWND_BOTTOM) return "HWND_BOTTOM(1)";
            if (hwnd == NativeMethods.HWND_NOTOPMOST) return "HWND_NOTOPMOST(-2)";
            if (_forms != null)
            {
                foreach (var f in _forms.Values)
                {
                    if (f.IsHandleCreated && f.Handle == hwnd) return "OWN_CHROME(" + (f.Config != null ? f.Config.Title : "?") + ")";
                    if (f.Backdrop != null && f.Backdrop.IsHandleCreated && f.Backdrop.Handle == hwnd) return "OWN_BD(" + (f.Config != null ? f.Config.Title : "?") + ")";
                    if (f.OldSlotMaskHandle == hwnd) return "OWN_MASK";
                }
            }
            var sb = new System.Text.StringBuilder(64);
            string cls = NativeMethods.GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "?";
            bool vis = NativeMethods.IsWindowVisible(hwnd);
            bool ic = NativeMethods.IsIconic(hwnd);
            bool clk = NativeMethods.IsWindowCloaked(hwnd);
            int ex = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
            return string.Format("0x{0:X}({1},v={2},i={3},c={4},ex=0x{5:X})",
                hwnd.ToInt64(), cls, vis ? 1 : 0, ic ? 1 : 0, clk ? 1 : 0, ex);
        }

        private class IconSlideTrack
        {
            public DesktopIconInfo IconInfo;
            public Point StartPos;
            public Point TargetPos;
            public Point LastSentPos;
            public double CurX;
            public double CurY;
            public double VelX;
            public double VelY;
            public bool UseSpring;
        }

        private ToolStripMenuItem _miLock;
        private ToolStripMenuItem _miHideAll;

        /// <summary>
        /// Hidden top-level message window that receives Modern Standby display wake notifications
        /// (GUID_SESSION_DISPLAY_STATUS / GUID_CONSOLE_DISPLAY_STATE), S0/S3 suspend-resume broadcasts
        /// (RegisterSuspendResumeNotification), DWM composition resets, and Explorer TaskbarCreated broadcasts.
        /// </summary>
        private sealed class DesktopPowerMessageControl : Control
        {
            private readonly Action<string> _onWakeEvent;
            private IntPtr _consoleDisplayNotify;
            private IntPtr _sessionDisplayNotify;
            private IntPtr _suspendResumeNotify;
            private uint _taskbarCreatedMsg;
            private bool _displayWasOff;

            public DesktopPowerMessageControl(Action<string> onWakeEvent)
            {
                _onWakeEvent = onWakeEvent;
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                try { _taskbarCreatedMsg = NativeMethods.RegisterWindowMessage("TaskbarCreated"); }
                catch { _taskbarCreatedMsg = 0; }
                try
                {
                    Guid gSession = NativeMethods.GUID_SESSION_DISPLAY_STATUS;
                    _sessionDisplayNotify = NativeMethods.RegisterPowerSettingNotification(
                        Handle, ref gSession, NativeMethods.DEVICE_NOTIFY_WINDOW_HANDLE);
                }
                catch { _sessionDisplayNotify = IntPtr.Zero; }
                try
                {
                    Guid gConsole = NativeMethods.GUID_CONSOLE_DISPLAY_STATE;
                    _consoleDisplayNotify = NativeMethods.RegisterPowerSettingNotification(
                        Handle, ref gConsole, NativeMethods.DEVICE_NOTIFY_WINDOW_HANDLE);
                }
                catch { _consoleDisplayNotify = IntPtr.Zero; }
                try
                {
                    _suspendResumeNotify = NativeMethods.RegisterSuspendResumeNotification(
                        Handle, NativeMethods.DEVICE_NOTIFY_WINDOW_HANDLE);
                }
                catch { _suspendResumeNotify = IntPtr.Zero; }
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == NativeMethods.WM_POWERBROADCAST)
                {
                    int wp = unchecked((int)m.WParam.ToInt64());
                    if (wp == NativeMethods.PBT_APMRESUMESUSPEND || wp == NativeMethods.PBT_APMRESUMEAUTOMATIC)
                    {
                        if (_onWakeEvent != null)
                            _onWakeEvent(wp == NativeMethods.PBT_APMRESUMESUSPEND ? "pwr_resume" : "pwr_resume_auto");
                    }
                    else if (wp == NativeMethods.PBT_POWERSETTINGCHANGE && m.LParam != IntPtr.Zero)
                    {
                        try
                        {
                            byte[] guidBytes = new byte[16];
                            System.Runtime.InteropServices.Marshal.Copy(m.LParam, guidBytes, 0, 16);
                            Guid settingGuid = new Guid(guidBytes);
                            if (settingGuid == NativeMethods.GUID_CONSOLE_DISPLAY_STATE ||
                                settingGuid == NativeMethods.GUID_SESSION_DISPLAY_STATUS)
                            {
                                int dataLen = System.Runtime.InteropServices.Marshal.ReadInt32(m.LParam, 16);
                                int state = dataLen >= 4
                                    ? System.Runtime.InteropServices.Marshal.ReadInt32(m.LParam, 20)
                                    : (dataLen >= 1 ? System.Runtime.InteropServices.Marshal.ReadByte(m.LParam, 20) : -1);
                                if (state == 0)
                                {
                                    _displayWasOff = true;
                                }
                                else if ((state == 1 || state == 2) && _displayWasOff)
                                {
                                    _displayWasOff = false;
                                    if (_onWakeEvent != null)
                                        _onWakeEvent("disp_wake");
                                }
                            }
                        }
                        catch { }
                    }
                }
                else if (m.Msg == NativeMethods.WM_DWMCOMPOSITIONCHANGED)
                {
                    if (_onWakeEvent != null)
                        _onWakeEvent("dwm_comp");
                }
                else if (_taskbarCreatedMsg != 0 && unchecked((uint)m.Msg) == _taskbarCreatedMsg)
                {
                    if (_onWakeEvent != null)
                        _onWakeEvent("taskbar_created");
                }
                base.WndProc(ref m);
            }

            protected override void Dispose(bool disposing)
            {
                if (_sessionDisplayNotify != IntPtr.Zero)
                {
                    try { NativeMethods.UnregisterPowerSettingNotification(_sessionDisplayNotify); } catch { }
                    _sessionDisplayNotify = IntPtr.Zero;
                }
                if (_consoleDisplayNotify != IntPtr.Zero)
                {
                    try { NativeMethods.UnregisterPowerSettingNotification(_consoleDisplayNotify); } catch { }
                    _consoleDisplayNotify = IntPtr.Zero;
                }
                if (_suspendResumeNotify != IntPtr.Zero)
                {
                    try { NativeMethods.UnregisterSuspendResumeNotification(_suspendResumeNotify); } catch { }
                    _suspendResumeNotify = IntPtr.Zero;
                }
                base.Dispose(disposing);
            }
        }

        public FenceManager() : this(AppConfig.Load()) { }

        public FenceManager(AppConfig loadedConfig)
        {
            _uiInvoker = new DesktopPowerMessageControl(ScheduleInterlayerRecovery);
            var ensureInvokerHandle = _uiInvoker.Handle;

            Config = loadedConfig;
            bool firstRun = Config == null;
            _needsInitialFence = firstRun;
            if (Config == null) Config = new AppConfig();

            _trayIcon = CreateTrayIcon();

            UpdateTrayStates();

            _iconAnimTimer = new Timer { Interval = 16 };
            _iconAnimTimer.Tick += OnIconAnimTimerTick;

            _burstWatchTimer = new Timer { Interval = 8 };
            _burstWatchTimer.Tick += OnBurstWatchTimerTick;

            _displayChangeTimer = new Timer { Interval = 350 };
            _displayChangeTimer.Tick += OnDisplayChangeTimerTick;

            _interlayerRecoveryTimer = new Timer { Interval = 450 };
            _interlayerRecoveryTimer.Tick += OnInterlayerRecoveryTimerTick;

            _wallpaperDebounceTimer = new Timer { Interval = 320 };
            _wallpaperDebounceTimer.Tick += OnWallpaperDebounceTimerTick;

            _widgetTimer = new Timer { Interval = 1000 };
            _widgetTimer.Tick += OnWidgetTimerTick;

            _watchTimer = new Timer { Interval = 350 };
            _watchTimer.Tick += OnWatchTimerTick;
            _lastWallpaperProbeMs = _sessionClock.ElapsedMilliseconds;
            RefreshDesktopHostHandles(false);
            if (DesktopReady && _controller.IsOutOfProcessHost())
                DesktopWallpaperCache.WarmAsync(CaptureWallpaperCalibrationContext(Rectangle.Empty), _wallpaperTracker, () => PostDesktopUpdate(RefreshAllOpticalVisuals));
            _watchTimer.Start();
            SyncWidgetTimerState();

            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.SessionEnding += OnSessionEnding;
            InstallPassiveMouseHook();
            InstallDesktopFileWatcher();
            InstallWallpaperFileWatcher();

            if (firstRun)
            {
                _trayIcon.ShowBalloonTip(
                    4500,
                    AppBrandIcon.BrandDisplayName + "已启动",
                    "分区四边均保留独立图标位；仅手动拖入/拖出可进出分区，拖动分区时碰撞图标会自动挤开。右键托盘可新建更多桌面分区。",
                    ToolTipIcon.Info);
            }
        }

        private void InstallPassiveMouseHook()
        {
            try
            {
                _mouseHookProc = PassiveMouseHookCallback;
                IntPtr hMod = NativeMethods.GetModuleHandle(null);
                _mouseHook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _mouseHookProc, hMod, 0);
                _keyboardHookProc = PassiveKeyboardHookCallback;
                _keyboardHook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, _keyboardHookProc, hMod, 0);
            }
            catch (System.Runtime.InteropServices.ExternalException) { }
        }

        private void UninstallPassiveMouseHook()
        {
            if (_keyboardHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_keyboardHook);
                _keyboardHook = IntPtr.Zero;
            }
            if (_mouseHook != IntPtr.Zero)
            {
                try { NativeMethods.UnhookWindowsHookEx(_mouseHook); } catch { }
                _mouseHook = IntPtr.Zero;
            }
        }

        private IntPtr PassiveMouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            int message = (int)wParam;
            if (nCode >= 0 && (message == NativeMethods.WM_LBUTTONDOWN || message == NativeMethods.WM_LBUTTONUP ||
                               message == NativeMethods.WM_RBUTTONDOWN || message == NativeMethods.WM_RBUTTONUP))
            {
                try
                {
                    var info = (NativeMethods.MSLLHOOKSTRUCT)System.Runtime.InteropServices.Marshal.PtrToStructure(
                        lParam, typeof(NativeMethods.MSLLHOOKSTRUCT));
                    TrackDesktopInput(message, info.pt, (info.flags & 1) == 0); // LLMHF_INJECTED
                }
                catch { ResetDesktopInput(); }
            }
            return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        private IntPtr PassiveKeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && ((int)wParam == 0x0100 || (int)wParam == 0x0104))
            {
                var key = (Keys)System.Runtime.InteropServices.Marshal.ReadInt32(lParam);
                if ((key == Keys.D || key == Keys.M) &&
                    ((NativeMethods.GetAsyncKeyState(0x5B) & 0x8000) != 0 ||
                     (NativeMethods.GetAsyncKeyState(0x5C) & 0x8000) != 0))
                {
                    OpenWinDDiagWindow("KEY_WIN_" + key, true);
                    IntPtr fgNow = NativeMethods.GetForegroundWindow();
                    RecordWinDDiag("HOOK key=Win+" + key + " fg=" + DescribeWindowBrief(fgNow));
                    if (_uiInvoker != null && _uiInvoker.IsHandleCreated && !_exiting)
                    {
                        try
                        {
                            _uiInvoker.BeginInvoke((Action)(() =>
                            {
                                RecordWinDDiag("KEY_UI fg=" + DescribeWindowBrief(NativeMethods.GetForegroundWindow()));
                                if (DesktopReady && !_isMutatingFence && !_isDrawingRegion)
                                {
                                    EnsureChromeAboveDesktop(false, "key");
                                    StartWinDBurstWatch(110.0);
                                }
                                ScheduleZOrderRepairFollowUp(true);
                            }));
                        }
                        catch { }
                    }
                }
                if (_desktopDrag.Pressed || _desktopMenu.FenceId != null)
                {
                    bool releasedPopup = _popupPress != null && _popupPress.Released;
                    if (_desktopMenu.ShouldCancelOnKey(key, releasedPopup))
                        ResetDesktopInput();
                    else if (_desktopMenu.FenceId != null && _desktopMenu.Command == DesktopMenuCommand.None && !releasedPopup)
                    {
                        if (key == Keys.Return && _highlightedItem != null && _highlightedItem.IsActive())
                            ConfirmMenuCommand(_highlightedItem.Command, _knownIconCells.Keys.ToArray(), _sessionClock.ElapsedMilliseconds,
                                NativeMethods.GetClipboardSequenceNumber());
                        else
                            QueueMenuHighlightRead();
                    }
                }
            }
            return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }

        private void ClearRightClickFallback()
        {
            _recentRightClickFenceId = null;
            _recentRightClickMs = -1;
            _recentRightClickConsumedMs = -1;
        }

        private void ClearExternalDrop()
        {
            _nonDesktopPressActive = false;
            _externalDropFenceId = null;
            _externalDropMs = -1;
        }

        private void ResetDesktopInput(bool clearCompletedDrags = true)
        {
            ++_pressSequence;
            _desktopDrag.Cancel();
            if (clearCompletedDrags && _pendingCompletedDrags != null)
                _pendingCompletedDrags.Clear();
            _desktopMarqueePending = false;
            _desktopMenu.Cancel();
            _popupPress = null;
            _highlightedItem = null;
            ClearRightClickFallback();
            ClearExternalDrop();
            SyncBurstWinEventHook(false);
        }

        private void QueueMenuHighlightRead()
        {
            if (_readingMenuHighlight) return;
            uint pid;
            uint thread = NativeMethods.GetWindowThreadProcessId(_controller.ListView, out pid);
            if (thread == 0) return;
            int sequence = _pressSequence;
            _readingMenuHighlight = true;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                NativeMethods.HighlightedMenuItem item = null;
                try { item = NativeMethods.ReadHighlightedMenuItem(thread); }
                catch (System.Runtime.InteropServices.ExternalException) { }
                try
                {
                    _uiInvoker.BeginInvoke((Action)(() =>
                    {
                        _readingMenuHighlight = false;
                        if (sequence == _pressSequence && _desktopMenu.FenceId != null)
                            _highlightedItem = item;
                    }));
                }
                catch (InvalidOperationException) { }
            });
        }

        private void TrackDesktopInput(int message, NativeMethods.POINT nativePoint, bool physicalMouse)
        {
            if (_isMutatingFence || _isDrawingRegion || _forms.Count == 0 || _controller.ListView == IntPtr.Zero)
            {
                ResetDesktopInput();
                return;
            }
            Point point = new Point(nativePoint.X, nativePoint.Y);
            if (message == NativeMethods.WM_RBUTTONDOWN)
            {
                ResetDesktopInput();
                if (IsExposedDesktopPoint(point.X, point.Y))
                {
                    RecordDesktopBackgroundClick(point);
                }
                return;
            }
            if (message == NativeMethods.WM_RBUTTONUP)
            {
                if (_desktopMenu.FenceId != null && (!IsExposedDesktopPoint(point.X, point.Y) ||
                    Math.Abs(point.X - _desktopMenu.Click.X) > SystemInformation.DragSize.Width ||
                    Math.Abs(point.Y - _desktopMenu.Click.Y) > SystemInformation.DragSize.Height))
                    ResetDesktopInput();
                return;
            }

            if (_desktopMenu.FenceId != null && _desktopMenu.Command == DesktopMenuCommand.None &&
                TrackPopupInput(message, nativePoint, point)) return;

            bool desktop = IsExposedDesktopPoint(point.X, point.Y);
            if (message == NativeMethods.WM_LBUTTONDOWN)
            {
                // Preserve any just-released desktop icon drag so rapid back-to-back icon drags
                // into a fence NEVER cancel the previous icon's attribution before Explorer delivers it!
                var completed = _desktopDrag.DetachPendingRelease();
                if (completed != null && _pendingCompletedDrags != null)
                {
                    _pendingCompletedDrags.Add(completed);
                    if (_pendingCompletedDrags.Count > 6)
                        _pendingCompletedDrags.RemoveAt(0);
                }
                ResetDesktopInput(false);
                ClearPostSwitchGuard();
                if (!physicalMouse) return;
                if (!desktop)
                {
                    // Remember presses starting in external windows (e.g. File Explorer folder)
                    // so dragging a file from outside directly into a fence can be attributed.
                    _nonDesktopPressActive = true;
                    return;
                }
                _lastDesktopPressPt = point;
                _desktopDrag.Begin(point, _inputSnapshot);
                _desktopMarqueePending = !_desktopDrag.Pressed;
                if (_desktopDrag.Pressed && (_desktopDrag.SingleAnchorId != null || CompactFenceIcons))
                    _uiInvoker.BeginInvoke((Action)StartDragInsertionPreview);
                // Only refresh icon selection on mouse-down when an icon was actually clicked (or snapshot is empty):
                // clicking empty desktop wallpaper must NEVER stall the UI/WH_MOUSE_LL thread with a 200ms GetAllIcons()!
                if (_desktopDrag.Pressed || _inputSnapshot.Count == 0)
                {
                    int sequence = _pressSequence;
                    _uiInvoker.BeginInvoke((Action)(() =>
                    {
                        // Refresh selection after Explorer processes the press. Keep the cached pre-drop
                        // geometry for fast gestures that finished before this callback ran.
                        if (sequence != _pressSequence || (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON) & 0x8000) == 0) return;
                        if (_inputSnapshot.Count > 0 && _controller.IsOutOfProcessHost() &&
                            _controller.TryRefreshSelectionInPlace(_inputSnapshot))
                        {
                            if (sequence == _pressSequence)
                            {
                                _desktopDrag.Begin(point, _inputSnapshot);
                                if (_desktopDrag.Pressed && (_desktopDrag.SingleAnchorId != null || CompactFenceIcons))
                                    StartDragInsertionPreview();
                                else
                                    StopDragInsertionPreview();
                            }
                            return;
                        }
                        var icons = _controller.GetAllIcons();
                        if (sequence == _pressSequence && _controller.SnapshotComplete)
                        {
                            _inputSnapshot = icons;
                            _desktopDrag.Begin(point, icons);
                            if (_desktopDrag.Pressed && (_desktopDrag.SingleAnchorId != null || CompactFenceIcons))
                                StartDragInsertionPreview();
                            else
                                StopDragInsertionPreview();
                        }
                    }));
                }
            }
            else
            {
                ++_pressSequence;
                _uiInvoker.BeginInvoke((Action)StopDragInsertionPreview);
                bool externalDrag = _nonDesktopPressActive;
                _nonDesktopPressActive = false;
                bool wasMarquee = _desktopMarqueePending;
                _desktopMarqueePending = false;
                if (externalDrag && desktop && physicalMouse)
                {
                    FenceConfig dropZone = FindFenceVisualBodyAt(point);
                    if (dropZone != null)
                    {
                        _externalDropFenceId = dropZone.Id;
                        _externalDropPt = point;
                        _externalDropMs = _sessionClock.ElapsedMilliseconds;
                        _uiInvoker.BeginInvoke((Action)TriggerSubFrameBurstCheck);
                    }
                    return;
                }
                bool pressed = _desktopDrag.Pressed;
                // When already dragging a desktop icon, releasing over our own FenceChromeForm border/header,
                // desktop WorkerW, or Explorer's SysDragImage preview window is still a valid desktop drop!
                bool dropOnDesktop = desktop || (pressed && IsDesktopOrOverlayDropPoint(point.X, point.Y));
                _desktopDrag.Release(point, dropOnDesktop && physicalMouse, SystemInformation.DragSize, _sessionClock.ElapsedMilliseconds);
                if (pressed && dropOnDesktop)
                {
                    _uiInvoker.BeginInvoke((Action)TriggerSubFrameBurstCheck);
                }
                else if (wasMarquee && desktop && physicalMouse &&
                         (Math.Abs(point.X - _lastDesktopPressPt.X) >= SystemInformation.DragSize.Width ||
                          Math.Abs(point.Y - _lastDesktopPressPt.Y) >= SystemInformation.DragSize.Height))
                {
                    // User just finished a desktop marquee selection: refresh _inputSnapshot immediately
                    // so a rapid subsequent multi-icon drag sees fresh Selected=true flags!
                    _uiInvoker.BeginInvoke((Action)(() =>
                    {
                        if (!DesktopReady || _isMutatingFence || _isEnforcing) return;
                        var icons = _controller.GetAllIcons(false);
                        if (_controller.SnapshotComplete) _inputSnapshot = icons;
                    }));
                }
            }
        }

        private void ConfirmMenuCommand(DesktopMenuCommand command, string[] existing, long now, uint clipboard)
        {
            _desktopMenu.Confirm(command, existing, null, now);
            if (command != DesktopMenuCommand.Paste) return;
            int sequence = _pressSequence;
            var reader = new System.Threading.Thread(delegate()
            {
                try
                {
                    if (clipboard == 0 || clipboard != NativeMethods.GetClipboardSequenceNumber()) return;
                    string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                    var paths = Clipboard.GetFileDropList().Cast<string>()
                        .Select(p => Path.GetFileName(p))
                        .Where(n => !string.IsNullOrEmpty(n))
                        .Select(n => Path.Combine(desktop, n)).ToArray();
                    if (clipboard != NativeMethods.GetClipboardSequenceNumber()) return;
                    _uiInvoker.BeginInvoke((Action)(() =>
                    {
                        if (sequence == _pressSequence && _desktopMenu.Command == DesktopMenuCommand.Paste)
                            _desktopMenu.Confirm(command, existing, paths, now);
                    }));
                }
                catch (System.Runtime.InteropServices.ExternalException) { }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
            });
            reader.IsBackground = true;
            reader.SetApartmentState(System.Threading.ApartmentState.STA);
            reader.Start();
        }

        internal static bool IsExplorerContextMenuClass(string className)
        {
            if (string.IsNullOrEmpty(className)) return false;
            if (className == "#32768") return true;
            if (className.IndexOf("Xaml", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (className.StartsWith("Microsoft.UI.", StringComparison.OrdinalIgnoreCase)) return true;
            if (className == "Windows.UI.Core.CoreWindow" || className == "PopupHost") return true;
            return false;
        }

        private static bool IsExplorerContextMenuWindow(IntPtr hwnd, uint desktopPid)
        {
            if (hwnd == IntPtr.Zero || desktopPid == 0 || !NativeMethods.IsWindow(hwnd) || !NativeMethods.IsWindowVisible(hwnd))
                return false;
            NativeMethods.RECT rc;
            if (!NativeMethods.GetWindowRect(hwnd, out rc) || (rc.Right - rc.Left) <= 20 || (rc.Bottom - rc.Top) <= 20)
                return false;
            uint pid;
            NativeMethods.GetWindowThreadProcessId(hwnd, out pid);
            if (pid != desktopPid) return false;
            var sb = new System.Text.StringBuilder(128);
            NativeMethods.GetClassName(hwnd, sb, sb.Capacity);
            return IsExplorerContextMenuClass(sb.ToString());
        }

        /// <summary>
        /// Cleanly dismisses any open Windows Explorer desktop right-click menu (both modern Win11 XAML
        /// XamlExplorerHostIslandWindow and classic #32768 menus), any open DeskFences Win11 context menu,
        /// and any sibling card's active inline editor whenever the user clicks a non-activating FenceChromeForm.
        /// </summary>
        internal bool DismissOpenContextMenus(FenceChromeForm activeForm, bool closeActiveFormMenu = true)
        {
            bool dismissedAny = false;

            // 1. Close DeskFences tray menu & any open card context menus / sibling inline popups
            if (_trayMenu != null && !_trayMenu.IsDisposed && _trayMenu.Visible)
            {
                try { _trayMenu.Close(ToolStripDropDownCloseReason.AppClicked); dismissedAny = true; } catch { }
            }
            if (_forms != null)
            {
                foreach (var form in _forms.Values.ToArray())
                {
                    if (form == null || form.IsDisposed) continue;
                    bool isSelf = ReferenceEquals(form, activeForm);
                    if (!isSelf || closeActiveFormMenu)
                    {
                        if (form.DismissActiveContextMenu())
                            dismissedAny = true;
                    }
                    if (!isSelf && form.HasActiveInlinePopup)
                    {
                        form.CloseActiveInlinePopup();
                        dismissedAny = true;
                    }
                }
            }

            // 2. Dismiss Windows Explorer's native desktop right-click menu (Win11 XAML & classic #32768)
            if (DesktopReady && _controller != null && _controller.ListView != IntPtr.Zero)
            {
                uint desktopPid = 0;
                NativeMethods.GetWindowThreadProcessId(_controller.ListView, out desktopPid);
                if (desktopPid != 0)
                {
                    IntPtr fg = NativeMethods.GetForegroundWindow();
                    bool fgIsMenu = IsExplorerContextMenuWindow(fg, desktopPid);
                    var menuWindows = new List<IntPtr>();
                    if (fgIsMenu) menuWindows.Add(fg);

                    IntPtr classicMenu = NativeMethods.FindWindow("#32768", null);
                    if (classicMenu != IntPtr.Zero && IsExplorerContextMenuWindow(classicMenu, desktopPid) && !menuWindows.Contains(classicMenu))
                        menuWindows.Add(classicMenu);

                    NativeMethods.EnumWindows((h, lp) =>
                    {
                        if (h != IntPtr.Zero && !menuWindows.Contains(h) && IsExplorerContextMenuWindow(h, desktopPid))
                            menuWindows.Add(h);
                        return true;
                    }, IntPtr.Zero);

                    if (menuWindows.Count > 0 || _desktopMenu.FenceId != null)
                    {
                        foreach (IntPtr mh in menuWindows)
                        {
                            NativeMethods.PostMessage(mh, NativeMethods.WM_CANCELMODE, IntPtr.Zero, IntPtr.Zero);
                            NativeMethods.PostMessage(mh, NativeMethods.WM_KEYDOWN, (IntPtr)NativeMethods.VK_ESCAPE, IntPtr.Zero);
                            NativeMethods.PostMessage(mh, NativeMethods.WM_KEYUP, (IntPtr)NativeMethods.VK_ESCAPE, IntPtr.Zero);
                        }
                        if (_controller.ListView != IntPtr.Zero)
                            NativeMethods.PostMessage(_controller.ListView, NativeMethods.WM_CANCELMODE, IntPtr.Zero, IntPtr.Zero);
                        if (_controller.DefView != IntPtr.Zero)
                            NativeMethods.PostMessage(_controller.DefView, NativeMethods.WM_CANCELMODE, IntPtr.Zero, IntPtr.Zero);
                        if ((fgIsMenu || menuWindows.Count > 0) && _controller.DesktopOwner != IntPtr.Zero && NativeMethods.IsWindow(_controller.DesktopOwner))
                            NativeMethods.SetForegroundWindow(_controller.DesktopOwner);

                        ResetDesktopInput();
                        dismissedAny = true;
                    }
                }
            }

            return dismissedAny;
        }

        private bool TrackPopupInput(int message, NativeMethods.POINT nativePoint, Point point)
        {
            IntPtr hwnd = NativeMethods.WindowFromPoint(nativePoint);
            IntPtr root = NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT);
            var name = new System.Text.StringBuilder(100);
            NativeMethods.GetClassName(root, name, name.Capacity);
            string cls = name.ToString();
            bool classic = cls == "#32768";
            if (!classic && cls.IndexOf("Xaml", StringComparison.OrdinalIgnoreCase) < 0 &&
                cls.IndexOf("Microsoft.UI.", StringComparison.OrdinalIgnoreCase) < 0 &&
                cls != "Windows.UI.Core.CoreWindow") return false;
            uint pid, desktopPid;
            uint tid = NativeMethods.GetWindowThreadProcessId(root, out pid);
            uint desktopTid = NativeMethods.GetWindowThreadProcessId(_controller.ListView, out desktopPid);
            if (pid != desktopPid || tid == 0 || (tid != desktopTid &&
                NativeMethods.GetAncestor(root, 3) != NativeMethods.GetAncestor(_controller.ListView, 3))) return false;

            if (message == NativeMethods.WM_LBUTTONDOWN)
            {
                var press = new PopupPress { Window = root, Start = point, Existing = _knownIconCells.Keys.ToArray(),
                    ClipboardSequence = NativeMethods.GetClipboardSequenceNumber() };
                _popupPress = press;
                System.Threading.ThreadPool.QueueUserWorkItem(delegate
                {
                    // UI Automation providers can take time and must never block the input hook.
                    Rectangle bounds = Rectangle.Empty;
                    DesktopMenuCommand command = DesktopMenuCommand.None;
                    try
                    {
                        if (NativeMethods.GetAncestor(NativeMethods.WindowFromPoint(nativePoint), NativeMethods.GA_ROOT) == press.Window)
                        {
                            if (classic) command = NativeMethods.ReadClassicMenuItem(press.Window, nativePoint, out bounds);
                            if (command == DesktopMenuCommand.None)
                                command = ReadAutomationMenuCommand(press.Start, pid, out bounds);
                        }
                    }
                    catch (Exception)
                    {
                        // Explorer may dismiss the menu between any two provider calls.
                        command = DesktopMenuCommand.None;
                    }
                    try
                    {
                        _uiInvoker.BeginInvoke((Action)(() =>
                        {
                            if (_popupPress != press) return;
                            press.Bounds = bounds;
                            press.Command = command;
                            press.Inspected = true;
                            FinishAutomationPopup(press);
                        }));
                    }
                    catch (InvalidOperationException) { /* The manager is shutting down. */ }
                });
            }
            else if (_popupPress != null && root == _popupPress.Window)
            {
                _popupPress.End = point;
                _popupPress.Released = true;
                _popupPress.ReleasedAt = _sessionClock.ElapsedMilliseconds;
                FinishAutomationPopup(_popupPress);
            }
            return true;
        }

        private static string NormalizeMenuCaption(string name)
        {
            name = (name ?? "").Split('\t')[0].Replace("&", "").Trim();
            return System.Text.RegularExpressions.Regex.Replace(name,
                @"\s*[（(](?:[a-zA-Z]|Ctrl\s*\+\s*V)[)）]$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
        }

        internal static bool IsNewSubmenu(string name)
        {
            string caption = NormalizeMenuCaption(name);
            return string.Equals(caption, "New", StringComparison.OrdinalIgnoreCase) || caption == "新建" || caption == "新增";
        }

        internal static DesktopMenuCommand ClassifyMenuItem(string name, bool inNewMenu)
        {
            name = NormalizeMenuCaption(name);
            if (string.Equals(name, "Paste", StringComparison.OrdinalIgnoreCase) || name == "粘贴" || name == "貼上")
                return DesktopMenuCommand.Paste;
            if (inNewMenu || string.Equals(name, "New folder", StringComparison.OrdinalIgnoreCase) || name == "新建文件夹")
                return DesktopMenuCommand.NewItem;
            return DesktopMenuCommand.None;
        }

        private static DesktopMenuCommand ReadAutomationMenuCommand(Point point, uint pid, out Rectangle bounds)
        {
            bounds = Rectangle.Empty;
            var walker = TreeWalker.ControlViewWalker;
            var element = AutomationElement.FromPoint(new System.Windows.Point(point.X, point.Y));
            string leaf = null;
            bool inNewMenu = false;
            for (int depth = 0; element != null && depth < 12; depth++, element = walker.GetParent(element))
            {
                var current = element.Current;
                if (current.ProcessId != pid) break;
                string label = current.Name == null ? "" : current.Name.Replace("&", "").Trim();
                var type = current.ControlType;
                if (leaf == null && (type == ControlType.MenuItem || type == ControlType.Button))
                {
                    if (!current.IsEnabled) return DesktopMenuCommand.None;
                    var rect = current.BoundingRectangle;
                    if (rect.IsEmpty) return DesktopMenuCommand.None;
                    bounds = Rectangle.FromLTRB((int)rect.Left, (int)rect.Top, (int)Math.Ceiling(rect.Right), (int)Math.Ceiling(rect.Bottom));
                    leaf = label;
                    DesktopMenuCommand direct = ClassifyMenuItem(leaf, false);
                    if (direct != DesktopMenuCommand.None) return direct;
                }
                else if (leaf != null && (type == ControlType.Menu || type == ControlType.MenuItem) && IsNewSubmenu(label))
                {
                    inNewMenu = true;
                    break;
                }
            }
            return leaf == null ? DesktopMenuCommand.None : ClassifyMenuItem(leaf, inNewMenu);
        }

        private void FinishAutomationPopup(PopupPress press)
        {
            if (!press.Released || !press.Inspected) return;
            _popupPress = null;
            if (press.Command != DesktopMenuCommand.None && press.Bounds.Contains(press.Start) && press.Bounds.Contains(press.End))
                ConfirmMenuCommand(press.Command, press.Existing, press.ReleasedAt, press.ClipboardSequence);
            else if (press.MenuEnded)
            {
                _desktopMenu.Cancel();
                // If UIA/classic inspection cleanly resolved a non-creation menu item (e.g. Refresh/Properties),
                // disarm the fallback window immediately so unrelated background files aren't sucked into the fence.
                if (press.Command == DesktopMenuCommand.None && !press.Bounds.IsEmpty)
                    ClearRightClickFallback();
            }
        }

        private bool IsDesktopOrOverlayDropPoint(int screenX, int screenY)
        {
            if (IsExposedDesktopPoint(screenX, screenY)) return true;
            if (!DesktopReady) return false;
            IntPtr hwnd = NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = screenX, Y = screenY });
            if (hwnd == IntPtr.Zero) return false;

            // Any part of our own fence overlay windows (including title bar or 7px resize rim) sits on the desktop
            foreach (var form in _forms.Values)
            {
                if (form.IsHandleCreated && hwnd == form.Handle) return true;
                if (form.Backdrop != null && form.Backdrop.IsHandleCreated && hwnd == form.Backdrop.Handle) return true;
            }

            // Desktop WorkerW (e.g. Wallpaper Engine) or Explorer's SysDragImage drag ghost window
            uint pid, deskPid;
            if (NativeMethods.GetWindowThreadProcessId(hwnd, out pid) != 0 &&
                NativeMethods.GetWindowThreadProcessId(_controller.ListView, out deskPid) != 0 &&
                pid == deskPid)
            {
                var sb = new System.Text.StringBuilder(64);
                NativeMethods.GetClassName(hwnd, sb, sb.Capacity);
                string cls = sb.ToString();
                if (cls == "WorkerW" || cls == "Progman" || cls == "SysDragImage" || cls == "SHELLDLL_DefView")
                    return true;
            }
            return false;
        }

        private bool IsExposedDesktopPoint(int screenX, int screenY)
        {
            IntPtr hwnd = NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = screenX, Y = screenY });
            if (hwnd == IntPtr.Zero) return false;

            if (!DesktopReady) return false;
            if (hwnd == _controller.ListView || hwnd == _controller.DefView || hwnd == _controller.DesktopOwner)
                return true;

            // Check if WindowFromPoint landed on our own transparent interior of a FenceChromeForm / Backdrop
            foreach (var form in _forms.Values)
            {
                if (form.IsHandleCreated && hwnd == form.Handle)
                {
                    if (form.Config.IsWidgetCard) return false;
                    Point local = new Point(screenX - form.Left, screenY - form.Top);
                    int bt = form.RegionBorderThickness + 3;
                    // Right-clicking title bar or resize border opens DeskFences' own menu, NOT desktop menu
                    bool onChrome = local.Y <= form.HeaderHeight || local.X <= bt || local.X >= form.Width - bt || local.Y >= form.Height - bt;
                    return !onChrome;
                }
                if (form.Backdrop != null && form.Backdrop.IsHandleCreated && hwnd == form.Backdrop.Handle)
                    return !form.Config.IsWidgetCard;
            }

            return false;
        }

        private FenceConfig FindFenceVisualBodyAt(Point point)
        {
            if (_forms == null) return null;
            foreach (var form in _forms.Values)
            {
                if (!form.IsHandleCreated || form.IsDisposed || !form.Visible || form.Config.IsWidgetCard) continue;
                int bt = form.RegionBorderThickness + 2;
                Rectangle visualBody = new Rectangle(
                    form.Left + bt,
                    form.Top + form.HeaderHeight,
                    Math.Max(0, form.Width - bt * 2),
                    Math.Max(0, form.Height - form.HeaderHeight - bt));
                if (visualBody.Contains(point))
                    return form.Config;
            }
            return null;
        }

        private void RecordDesktopBackgroundClick(Point point)
        {
            FenceConfig hitZone = FindFenceVisualBodyAt(point);
            if (hitZone != null)
            {
                _desktopMenu.Open(hitZone.Id, point);
                _recentRightClickFenceId = hitZone.Id;
                _recentRightClickPt = point;
                _recentRightClickMs = _sessionClock.ElapsedMilliseconds;
                _recentRightClickConsumedMs = -1;
                PostDesktopUpdate(() => SyncBurstWinEventHook(true));
            }
            else
            {
                ClearRightClickFallback();
            }
        }

        private bool IsDesktopOrExplorerForeground()
        {
            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg == IntPtr.Zero) return true;
            if (!DesktopReady) return false;
            if (fg == _controller.DesktopOwner || fg == _controller.DefView || fg == _controller.ListView)
                return true;

            var sb = new System.Text.StringBuilder(64);
            NativeMethods.GetClassName(fg, sb, sb.Capacity);
            string cls = sb.ToString();
            // Explicitly exclude CabinetWClass (File Explorer folder windows) so files created
            // while using a folder window cannot trigger a stale desktop right-click fallback.
            return cls == "Progman" || cls == "WorkerW" || cls == "XamlExplorerHostIslandWindow" ||
                   cls == "#32768" || cls == "Windows.UI.Core.CoreWindow";
        }

        public static bool ShouldAdoptNewIconInZone(
            string hitFenceId,
            string pendingRightClickFenceId,
            long elapsedSinceRightClickMs,
            long elapsedSinceFirstConsumedMs,
            bool isDesktopOrExplorerForeground)
        {
            if (string.IsNullOrEmpty(hitFenceId) || string.IsNullOrEmpty(pendingRightClickFenceId))
                return false;
            if (!string.Equals(hitFenceId, pendingRightClickFenceId, StringComparison.Ordinal))
                return false;
            if (elapsedSinceRightClickMs < 0 || elapsedSinceRightClickMs > 12000)
                return false;
            if (elapsedSinceFirstConsumedMs >= 0 && elapsedSinceFirstConsumedMs > 2000)
                return false;
            if (!isDesktopOrExplorerForeground)
                return false;
            return true;
        }

        private void StartDragInsertionPreview()
        {
            if (_exiting || !DesktopReady || _forms == null || _forms.Count == 0) return;
            if (_dragPreviewTimer == null)
            {
                _dragPreviewTimer = new Timer { Interval = 30 };
                _dragPreviewTimer.Tick += OnDragPreviewTimerTick;
            }
            if (!_dragPreviewTimer.Enabled)
                _dragPreviewTimer.Start();
        }

        private void StopDragInsertionPreview()
        {
            if (_dragPreviewTimer != null && _dragPreviewTimer.Enabled)
                _dragPreviewTimer.Stop();
            ClearAllInsertionIndicators();
        }

        private void ClearAllInsertionIndicators(string exceptFenceId = null)
        {
            if (_forms == null) return;
            foreach (var kv in _forms)
            {
                if (exceptFenceId != null && string.Equals(kv.Key, exceptFenceId, StringComparison.Ordinal))
                    continue;
                kv.Value.ClearInsertionIndicator();
            }
        }

        private void OnDragPreviewTimerTick(object sender, EventArgs e)
        {
            bool allowPreview = _desktopDrag.Pressed &&
                (!string.IsNullOrEmpty(_desktopDrag.SingleAnchorId) || (CompactFenceIcons && _desktopDrag.OriginCount >= 1));
            if (_exiting || !DesktopReady || _isMutatingFence || _isDrawingRegion ||
                !allowPreview ||
                (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON) & 0x8000) == 0)
            {
                StopDragInsertionPreview();
                return;
            }
            if (_inputSnapshot == null || _inputSnapshot.Count == 0 || _lastGridMetrics.CellWidth <= 0 || _lastGridMetrics.CellHeight <= 0)
            {
                ClearAllInsertionIndicators();
                return;
            }

            Point cur = Cursor.Position;
            Point press = _desktopDrag.PressPoint;
            if (Math.Abs(cur.X - press.X) < 12 && Math.Abs(cur.Y - press.Y) < 12)
            {
                ClearAllInsertionIndicators();
                return;
            }

            InFenceInsertionPlan plan;
            if (CompactFenceIcons)
            {
                var dragIds = _desktopDrag.GetOriginIds();
                var activeFences = DisplayProfileManager.GetActiveFences(Config.Fences);
                var previewOwners = new Dictionary<string, FenceConfig>(StringComparer.OrdinalIgnoreCase);
                foreach (var fc in activeFences)
                {
                    if (fc == null || fc.IsWidgetCard || fc.MemberIconIds == null) continue;
                    foreach (string mid in fc.MemberIconIds)
                        if (!string.IsNullOrEmpty(mid)) previewOwners[mid] = fc;
                }
                plan = FindCompactGroupInsertionPlanForDrop(
                    activeFences,
                    dragIds,
                    cur,
                    _inputSnapshot,
                    _lastGridMetrics,
                    _knownIconCells,
                    _desktopDrag.AnchorId,
                    FindFenceVisualBodyAt(cur),
                    previewOwners);
                if (plan == null || !plan.HasOrderOrSlotChange || plan.TargetFence == null)
                {
                    ClearAllInsertionIndicators();
                    return;
                }
            }
            else
            {
                string anchorId = _desktopDrag.SingleAnchorId;
                Point? originCell = null;
                Point originKnown;
                if (_knownIconCells.TryGetValue(anchorId, out originKnown))
                    originCell = originKnown;

                plan = FindInFenceInsertionPlanForDrop(Config.Fences, anchorId, cur, _inputSnapshot, _lastGridMetrics, originCell);
                if (plan == null || plan.MovedCells.Count == 0 || plan.TargetFence == null)
                {
                    ClearAllInsertionIndicators();
                    return;
                }
            }

            FenceChromeForm form;
            if (!_forms.TryGetValue(plan.TargetFence.Id, out form) || form.IsDisposed || !form.IsHandleCreated)
            {
                ClearAllInsertionIndicators();
                return;
            }

            // Full-fence zero-bounce guard: when dragging an icon over an insertion seam in a 100% FULL fence,
            // suspend LVS_EX_SNAPTOGRID ONCE so on mouse-up Explorer drops the icon right at the cursor pixel
            // INSIDE the fence instead of bouncing it outside the fence first! Restored cleanly after drop settles.
            if (plan.IsFullFence && !_insertionPreviewSnapSuspended && _lastGridMetrics.SnapToGridEnabled && CanCommitToCurrentDesktop())
            {
                _controller.SuspendSnapToGrid();
                _insertionPreviewSnapSuspended = true;
            }

            ClearAllInsertionIndicators(plan.TargetFence.Id);
            Rectangle barLocal = ComputeInsertionBarRect(
                plan.TargetFence,
                form.Bounds,
                form.HeaderHeight,
                form.RegionBorderThickness,
                form.DpiScale,
                plan,
                _inputSnapshot,
                _lastGridMetrics);
            form.SetInsertionIndicator(barLocal);
        }

        private void RestoreInsertionPreviewSnapIfIdle()
        {
            if (!_insertionPreviewSnapSuspended) return;
            if (_isMutatingFence || _isAnimatingIcons) return;
            bool leftDown = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON) & 0x8000) != 0;
            bool dragActive = _desktopDrag != null && (_desktopDrag.Pressed || _desktopDrag.HasPendingRelease);
            if (leftDown || dragActive) return;
            _insertionPreviewSnapSuspended = false;
            ReleaseFreeIconMoveModeIfIdle();
        }

        /// <summary>
        /// Computes the native Windows 11 Fluent 2 vertical insertion pill bounds in fence-local coordinates,
        /// aligned directly to the live visual icon artwork + first label line of the target row (never sagging
        /// into bottom cell padding) and centered horizontally in the exact gap between flanking neighbor icons.
        /// </summary>
        internal static Rectangle ComputeInsertionBarRect(
            FenceConfig fence,
            Rectangle formBounds,
            int headerHeight,
            int borderThickness,
            float dpiScale,
            InFenceInsertionPlan plan,
            List<DesktopIconInfo> icons,
            DesktopGridMetrics m)
        {
            float d = Math.Max(1f, dpiScale);
            int barW = Math.Max(3, (int)Math.Round(3.0f * d));
            int seamCol = plan.VisualSeamCol;
            int seamRow = plan.VisualSeamRow;
            int innerLeftCol = fence.OuterCol + 1;
            int innerRightCol = fence.OuterCol + fence.OuterCols - 2;

            DesktopIconInfo? leftNeighbor = null;
            DesktopIconInfo? rightNeighbor = null;
            var rowIconTops = new List<int>();
            var rowIconBots = new List<int>();
            var fallbackIconTops = new List<int>();
            var fallbackIconBots = new List<int>();

            if (icons != null && m.CellWidth > 0 && m.CellHeight > 0)
            {
                foreach (var ic in icons)
                {
                    if (ic.IconBounds.Width <= 0 || ic.IconBounds.Height <= 0) continue;
                    int c = ic.GridCol(m);
                    int r = ic.GridRow(m);
                    if (!fence.IsInInnerRect(c, r)) continue;

                    if (r == seamRow)
                    {
                        rowIconTops.Add(ic.IconBounds.Top);
                        rowIconBots.Add(ic.IconBounds.Bottom);
                        bool isDragged = (!string.IsNullOrEmpty(plan.DraggedId) &&
                            string.Equals(ic.Identity, plan.DraggedId, StringComparison.OrdinalIgnoreCase)) ||
                            (plan.DraggedIds != null && plan.DraggedIds.Contains(ic.Identity));
                        if (!isDragged)
                        {
                            if (c == seamCol - 1) leftNeighbor = ic;
                            else if (c == seamCol) rightNeighbor = ic;
                        }
                    }
                    else
                    {
                        int rowShiftY = (seamRow - r) * m.CellHeight;
                        fallbackIconTops.Add(ic.IconBounds.Top + rowShiftY);
                        fallbackIconBots.Add(ic.IconBounds.Bottom + rowShiftY);
                    }
                }
            }

            // Horizontal X: exact visual midpoint between flanking neighbors' IconBounds when available
            int screenX = m.OriginX + seamCol * m.CellWidth;
            if (leftNeighbor.HasValue && rightNeighbor.HasValue)
            {
                screenX = (leftNeighbor.Value.IconBounds.Right + rightNeighbor.Value.IconBounds.Left) / 2;
            }
            else if (leftNeighbor.HasValue && (seamCol > innerRightCol || plan.IsCompactPlan))
            {
                int halfGap = Math.Max(6, (m.CellWidth - leftNeighbor.Value.IconBounds.Width) / 2);
                screenX = leftNeighbor.Value.IconBounds.Right + halfGap;
            }
            else if (rightNeighbor.HasValue && seamCol <= innerLeftCol)
            {
                int halfGap = Math.Max(6, (m.CellWidth - rightNeighbor.Value.IconBounds.Width) / 2);
                screenX = rightNeighbor.Value.IconBounds.Left - halfGap;
            }

            int localX = screenX - formBounds.Left - barW / 2;
            int minX = borderThickness + Math.Max(3, (int)Math.Round(4f * d));
            int maxX = Math.Max(minX, formBounds.Width - borderThickness - barW - Math.Max(3, (int)Math.Round(4f * d)));
            localX = Math.Max(minX, Math.Min(maxX, localX));

            // Vertical Y & height: align cleanly with the visual icon artwork + first label line (NEVER sagging low!)
            int cellTop = m.OriginY + seamRow * m.CellHeight;
            int barTopScreen;
            int barBotScreen;
            var useTops = rowIconTops.Count > 0 ? rowIconTops : fallbackIconTops;
            var useBots = rowIconBots.Count > 0 ? rowIconBots : fallbackIconBots;
            if (useTops.Count > 0 && useBots.Count > 0)
            {
                useTops.Sort();
                useBots.Sort();
                int medTop = useTops[useTops.Count / 2];
                int medBot = useBots[useBots.Count / 2];
                int iconH = Math.Max(20, medBot - medTop);
                // Span from ~2px below top of icon graphic down to the optical midpoint of the first text line below the icon
                barTopScreen = medTop + Math.Max(1, (int)Math.Round(2f * d));
                int labelSpan = Math.Max(11, Math.Min((int)Math.Round(16f * d), Math.Max(11, m.CellHeight - iconH - (int)Math.Round(12f * d))));
                barBotScreen = medBot + labelSpan;
            }
            else
            {
                // Fallback when IconBounds are unavailable: Windows 11 icons sit in the upper ~68% of CellHeight
                barTopScreen = cellTop + Math.Max(3, (int)Math.Round(m.CellHeight * 0.05));
                barBotScreen = cellTop + Math.Max(30, (int)Math.Round(m.CellHeight * 0.68));
            }

            int localTop = barTopScreen - formBounds.Top;
            int barH = Math.Max(Math.Max(24, (int)Math.Round(36f * d)), barBotScreen - barTopScreen);
            int maxAllowedH = Math.Max(16, formBounds.Height - headerHeight - borderThickness - 8);
            if (barH > maxAllowedH) barH = maxAllowedH;
            int minY = headerHeight + Math.Max(3, (int)Math.Round(4f * d));
            int maxY = Math.Max(minY, formBounds.Height - borderThickness - barH - Math.Max(3, (int)Math.Round(4f * d)));
            localTop = Math.Max(minY, Math.Min(maxY, localTop));
            return new Rectangle(localX, localTop, barW, barH);
        }

        internal sealed class InFenceInsertionPlan
        {
            public FenceConfig TargetFence;
            public string DraggedId;
            public HashSet<string> DraggedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public List<string> AdoptedDraggedIds = new List<string>();
            public List<string> OverflowDraggedIds = new List<string>();
            public List<string> FinalOrderedMemberIds = new List<string>();
            public Point InsertCell;
            public int VisualSeamCol;
            public int VisualSeamRow;
            public bool IsFullFence;
            public bool IsCompactPlan;
            public bool HasOrderOrSlotChange;
            public Dictionary<string, Point> MovedCells = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
        }

        internal static FenceConfig FindCompactTargetFenceForDrop(
            IEnumerable<FenceConfig> fences,
            Point dropPt,
            DesktopGridMetrics m,
            FenceConfig dropBodyFence = null)
        {
            if (fences == null || m.CellWidth <= 0 || m.CellHeight <= 0)
                return null;
            if (dropBodyFence != null && !dropBodyFence.IsWidgetCard && !dropBodyFence.IsParkedOnCurrentDisplay)
                return dropBodyFence;
            foreach (var f in fences)
            {
                if (f == null || f.IsWidgetCard || f.IsParkedOnCurrentDisplay) continue;
                int innerLeftCol = f.OuterCol + 1;
                int innerTopRow = f.OuterRow + 1;
                int innerCols = Math.Max(1, f.OuterCols - 2);
                int innerRows = Math.Max(1, f.OuterRows - 2);
                double fx = (dropPt.X - (m.OriginX + innerLeftCol * m.CellWidth)) / (double)m.CellWidth;
                double fy = (dropPt.Y - (m.OriginY + innerTopRow * m.CellHeight)) / (double)m.CellHeight;
                if (fx >= -0.25 && fx <= innerCols + 0.25 && fy >= -0.15 && fy <= innerRows + 0.15)
                    return f;
            }
            return null;
        }

        internal static InFenceInsertionPlan FindCompactGroupInsertionPlanForDrop(
            IEnumerable<FenceConfig> fences,
            IList<string> draggedIds,
            Point dropPt,
            List<DesktopIconInfo> allIcons,
            DesktopGridMetrics m,
            Dictionary<string, Point> originCells = null,
            string anchorId = null,
            FenceConfig dropBodyFence = null,
            Dictionary<string, FenceConfig> ownerMap = null)
        {
            if (fences == null || draggedIds == null || draggedIds.Count == 0 ||
                allIcons == null || m.CellWidth <= 0 || m.CellHeight <= 0)
                return null;
            FenceConfig target = FindCompactTargetFenceForDrop(fences, dropPt, m, dropBodyFence);
            if (target == null) return null;
            return TryComputeCompactGroupInsertion(target, draggedIds, dropPt, allIcons, m, originCells, anchorId, dropBodyFence, ownerMap);
        }

        private sealed class CompactStationaryEntry
        {
            public DesktopIconInfo Icon;
            public int SlotIdx;
            public int Row;
            public int Col;
            public int MemberIndex;
        }

        /// <summary>
        /// Phone-folder always-compact single/multi-icon insertion & group reorder planner:
        /// Treats all dragged icons (1 or multiple selected icons) as ONE ordered contiguous block
        /// (preserving pre-drag row-major reading order), closes all vacated gaps in the fence,
        /// and inserts the entire block contiguously at the cursor's target insertion index.
        /// Works for intra-fence reorder (even 100% full fences), empty-fence drop, append-at-end,
        /// and multi-icon drag-in from loose desktop or another fence.
        /// </summary>
        internal static InFenceInsertionPlan TryComputeCompactGroupInsertion(
            FenceConfig fence,
            IList<string> draggedIds,
            Point dropPt,
            List<DesktopIconInfo> allIcons,
            DesktopGridMetrics m,
            Dictionary<string, Point> originCells = null,
            string anchorId = null,
            FenceConfig dropBodyFence = null,
            Dictionary<string, FenceConfig> ownerMap = null)
        {
            if (fence == null || fence.IsWidgetCard || fence.IsParkedOnCurrentDisplay ||
                draggedIds == null || draggedIds.Count == 0 || allIcons == null ||
                m.CellWidth <= 0 || m.CellHeight <= 0)
                return null;

            int innerLeftCol = fence.OuterCol + 1;
            int innerTopRow = fence.OuterRow + 1;
            int innerCols = Math.Max(1, fence.OuterCols - 2);
            int innerRows = Math.Max(1, fence.OuterRows - 2);
            int cap = innerCols * innerRows;
            if (cap < 1) return null;

            double fx = (dropPt.X - (m.OriginX + innerLeftCol * m.CellWidth)) / (double)m.CellWidth;
            double fy = (dropPt.Y - (m.OriginY + innerTopRow * m.CellHeight)) / (double)m.CellHeight;
            bool inBody = (dropBodyFence != null && string.Equals(dropBodyFence.Id, fence.Id, StringComparison.Ordinal));
            bool inMargin = (fx >= -0.25 && fx <= innerCols + 0.25 && fy >= -0.15 && fy <= innerRows + 0.15);
            if (!inBody && !inMargin) return null;

            int relRow = Math.Max(0, Math.Min(innerRows - 1, (int)Math.Floor(fy)));
            double clampedFx = Math.Max(0.0, Math.Min(innerCols - 0.0001, fx));
            int rawCol = Math.Max(0, Math.Min(innerCols - 1, (int)Math.Floor(clampedFx)));
            double frac = clampedFx - rawCol;

            var draggedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string id in draggedIds)
            {
                if (!string.IsNullOrEmpty(id))
                    draggedSet.Add(id);
            }
            if (draggedSet.Count == 0) return null;

            // Member list reading order tie-breaker
            var memberIndexMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (fence.MemberIconIds != null)
            {
                for (int i = 0; i < fence.MemberIconIds.Count; i++)
                {
                    if (!string.IsNullOrEmpty(fence.MemberIconIds[i]) && !memberIndexMap.ContainsKey(fence.MemberIconIds[i]))
                        memberIndexMap[fence.MemberIconIds[i]] = i;
                }
            }

            var draggedIcons = new List<DesktopIconInfo>(draggedSet.Count);
            var stationaryList = new List<CompactStationaryEntry>();
            var slotVisuallyOccupied = new bool[cap];
            int lastVisOccIdx = -1;

            foreach (var ic in allIcons)
            {
                if (string.IsNullOrEmpty(ic.Identity)) continue;
                if (draggedSet.Contains(ic.Identity))
                {
                    draggedIcons.Add(ic);
                    Point preCell;
                    int pc, pr;
                    if (originCells != null && originCells.TryGetValue(ic.Identity, out preCell))
                    {
                        pc = preCell.X;
                        pr = preCell.Y;
                    }
                    else
                    {
                        pc = ic.GridCol(m);
                        pr = ic.GridRow(m);
                    }
                    int drc = pc - innerLeftCol;
                    int drr = pr - innerTopRow;
                    if (drc >= 0 && drc < innerCols && drr >= 0 && drr < innerRows)
                    {
                        int preIdx = drr * innerCols + drc;
                        slotVisuallyOccupied[preIdx] = true;
                        if (preIdx > lastVisOccIdx) lastVisOccIdx = preIdx;
                    }
                    continue;
                }

                bool belongsToFence;
                int c = ic.GridCol(m);
                int r = ic.GridRow(m);
                int rc = c - innerLeftCol;
                int rr = r - innerTopRow;
                bool inInner = (rc >= 0 && rc < innerCols && rr >= 0 && rr < innerRows);
                if (ownerMap != null)
                {
                    FenceConfig ow;
                    belongsToFence = ownerMap.TryGetValue(ic.Identity, out ow) && ow == fence;
                }
                else
                {
                    belongsToFence = inInner;
                }
                if (!belongsToFence) continue;

                int slotIdx = inInner ? (rr * innerCols + rc) : cap;
                if (inInner)
                {
                    slotVisuallyOccupied[slotIdx] = true;
                    if (slotIdx > lastVisOccIdx) lastVisOccIdx = slotIdx;
                }
                int mIdx;
                if (!memberIndexMap.TryGetValue(ic.Identity, out mIdx)) mIdx = int.MaxValue;
                stationaryList.Add(new CompactStationaryEntry
                {
                    Icon = ic,
                    SlotIdx = slotIdx,
                    Row = r,
                    Col = c,
                    MemberIndex = mIdx
                });
            }

            if (draggedIcons.Count == 0) return null;

            stationaryList.Sort((a, b) =>
            {
                int cmp = a.SlotIdx.CompareTo(b.SlotIdx);
                if (cmp != 0) return cmp;
                cmp = a.Row.CompareTo(b.Row);
                if (cmp != 0) return cmp;
                cmp = a.Col.CompareTo(b.Col);
                if (cmp != 0) return cmp;
                cmp = a.MemberIndex.CompareTo(b.MemberIndex);
                if (cmp != 0) return cmp;
                return StringComparer.OrdinalIgnoreCase.Compare(a.Icon.Identity, b.Icon.Identity);
            });

            // Sort dragged group in exact pre-drag row-major reading order (top-to-bottom, left-to-right)
            Func<DesktopIconInfo, Point> getPreCell = ic =>
            {
                Point oc;
                if (originCells != null && originCells.TryGetValue(ic.Identity, out oc))
                    return oc;
                return new Point(ic.GridCol(m), ic.GridRow(m));
            };
            draggedIcons.Sort((a, b) =>
            {
                Point pa = getPreCell(a);
                Point pb = getPreCell(b);
                int cmp = pa.Y.CompareTo(pb.Y);
                if (cmp != 0) return cmp;
                cmp = pa.X.CompareTo(pb.X);
                if (cmp != 0) return cmp;
                cmp = a.ClientPosition.Y.CompareTo(b.ClientPosition.Y);
                if (cmp != 0) return cmp;
                cmp = a.ClientPosition.X.CompareTo(b.ClientPosition.X);
                if (cmp != 0) return cmp;
                return StringComparer.OrdinalIgnoreCase.Compare(a.Identity, b.Identity);
            });

            // Enforce fence inner capacity: existing stationary members are never evicted
            int fitCount = Math.Max(0, cap - stationaryList.Count);
            if (fitCount == 0) return null;

            List<DesktopIconInfo> adoptedGroup;
            var overflowIds = new List<string>();
            if (draggedIcons.Count <= fitCount)
            {
                adoptedGroup = draggedIcons;
            }
            else
            {
                // Prioritize the anchor icon the user grabbed, plus earliest reading-order peers up to fitCount,
                // then keep the adopted subset in strict reading order.
                var chosenSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (!string.IsNullOrEmpty(anchorId) &&
                    draggedIcons.Any(x => string.Equals(x.Identity, anchorId, StringComparison.OrdinalIgnoreCase)))
                {
                    chosenSet.Add(anchorId);
                }
                for (int i = 0; i < draggedIcons.Count && chosenSet.Count < fitCount; i++)
                    chosenSet.Add(draggedIcons[i].Identity);

                adoptedGroup = new List<DesktopIconInfo>(fitCount);
                for (int i = 0; i < draggedIcons.Count; i++)
                {
                    if (chosenSet.Contains(draggedIcons[i].Identity))
                        adoptedGroup.Add(draggedIcons[i]);
                    else
                        overflowIds.Add(draggedIcons[i].Identity);
                }
            }

            // Determine raw insertion index & crisp visual seam position from cursor location
            int curIdx = relRow * innerCols + rawCol;
            int rawInsertBeforeIdx;
            int seamCol;
            int seamRow;
            if (slotVisuallyOccupied[curIdx])
            {
                if (frac < 0.50)
                {
                    rawInsertBeforeIdx = curIdx;
                    seamCol = innerLeftCol + rawCol;
                    seamRow = innerTopRow + relRow;
                }
                else
                {
                    rawInsertBeforeIdx = curIdx + 1;
                    seamCol = innerLeftCol + rawCol + 1;
                    seamRow = innerTopRow + relRow;
                }
            }
            else
            {
                rawInsertBeforeIdx = curIdx;
                if (curIdx > lastVisOccIdx)
                {
                    if (lastVisOccIdx < 0)
                    {
                        seamCol = innerLeftCol;
                        seamRow = innerTopRow;
                    }
                    else if (lastVisOccIdx + 1 < cap)
                    {
                        int appendIdx = lastVisOccIdx + 1;
                        seamCol = innerLeftCol + (appendIdx % innerCols);
                        seamRow = innerTopRow + (appendIdx / innerCols);
                    }
                    else
                    {
                        seamCol = innerLeftCol + innerCols;
                        seamRow = innerTopRow + innerRows - 1;
                    }
                }
                else
                {
                    seamCol = innerLeftCol + rawCol;
                    seamRow = innerTopRow + relRow;
                }
            }

            // Count stationary members strictly before rawInsertBeforeIdx -> exact compact insertion index!
            int compactInsertIdx = 0;
            for (int i = 0; i < stationaryList.Count; i++)
            {
                if (stationaryList[i].SlotIdx < rawInsertBeforeIdx)
                    compactInsertIdx++;
            }
            compactInsertIdx = Math.Max(0, Math.Min(stationaryList.Count, compactInsertIdx));

            // Assemble final compacted reading-order sequence with the entire adopted group contiguous!
            var finalOrder = new List<DesktopIconInfo>(stationaryList.Count + adoptedGroup.Count);
            for (int i = 0; i < compactInsertIdx; i++)
                finalOrder.Add(stationaryList[i].Icon);
            for (int i = 0; i < adoptedGroup.Count; i++)
                finalOrder.Add(adoptedGroup[i]);
            for (int i = compactInsertIdx; i < stationaryList.Count; i++)
                finalOrder.Add(stationaryList[i].Icon);

            string effectiveAnchor = !string.IsNullOrEmpty(anchorId) &&
                adoptedGroup.Any(x => string.Equals(x.Identity, anchorId, StringComparison.OrdinalIgnoreCase))
                ? anchorId
                : adoptedGroup[0].Identity;

            int firstAdoptedSlot = Math.Min(cap - 1, compactInsertIdx);
            var plan = new InFenceInsertionPlan
            {
                TargetFence = fence,
                DraggedId = effectiveAnchor,
                InsertCell = new Point(innerLeftCol + (firstAdoptedSlot % innerCols), innerTopRow + (firstAdoptedSlot / innerCols)),
                VisualSeamCol = seamCol,
                VisualSeamRow = seamRow,
                IsFullFence = (stationaryList.Count + adoptedGroup.Count >= cap),
                IsCompactPlan = true
            };
            foreach (var ic in adoptedGroup)
            {
                plan.DraggedIds.Add(ic.Identity);
                plan.AdoptedDraggedIds.Add(ic.Identity);
            }
            plan.OverflowDraggedIds.AddRange(overflowIds);

            bool hasChange = false;
            var adoptedSet = new HashSet<string>(plan.AdoptedDraggedIds, StringComparer.OrdinalIgnoreCase);
            for (int k = 0; k < Math.Min(finalOrder.Count, cap); k++)
            {
                var ic = finalOrder[k];
                Point dest = new Point(innerLeftCol + (k % innerCols), innerTopRow + (k / innerCols));
                plan.FinalOrderedMemberIds.Add(ic.Identity);

                Point preCell = adoptedSet.Contains(ic.Identity) ? getPreCell(ic) : new Point(ic.GridCol(m), ic.GridRow(m));
                if (!fence.IsInInnerRect(preCell.X, preCell.Y) || preCell.X != dest.X || preCell.Y != dest.Y)
                    hasChange = true;

                // Always include adopted dragged icons in MovedCells so off-grid drops snap cleanly onto the exact grid,
                // and include every stationary icon whose slot shifted.
                if (adoptedSet.Contains(ic.Identity) || ic.GridCol(m) != dest.X || ic.GridRow(m) != dest.Y)
                    plan.MovedCells[ic.Identity] = dest;
            }
            plan.HasOrderOrSlotChange = hasChange;
            return plan;
        }

        internal static InFenceInsertionPlan FindInFenceInsertionPlanForDrop(
            IEnumerable<FenceConfig> fences,
            string draggedId,
            Point dropPt,
            List<DesktopIconInfo> allIcons,
            DesktopGridMetrics m,
            Point? originCell = null)
        {
            if (fences == null || string.IsNullOrEmpty(draggedId) || allIcons == null || m.CellWidth <= 0 || m.CellHeight <= 0)
                return null;
            foreach (var f in fences)
            {
                if (f == null || f.IsWidgetCard || f.IsParkedOnCurrentDisplay) continue;
                var plan = TryComputeInFenceInsertion(f, draggedId, dropPt, allIcons, m, originCell);
                if (plan != null) return plan;
            }
            return null;
        }

        /// <summary>
        /// Phone home-screen style in-fence icon insertion & reflow planner:
        /// When dragging a single icon into the gap between two adjacent icons (or onto an occupied icon)
        /// inside an icon fence, computes the exact insertion cell and minimal contiguous sibling shifts
        /// (closing the dragged icon's vacated slot cleanly for intra-fence reorders, or pushing forward
        /// to the first empty slot for drag-ins — even inside a 100% full fence!).
        /// Returns null when dropped into a genuinely empty cell so free-grid positioning is untouched.
        /// </summary>
        internal static InFenceInsertionPlan TryComputeInFenceInsertion(
            FenceConfig fence,
            string draggedId,
            Point dropPt,
            List<DesktopIconInfo> allIcons,
            DesktopGridMetrics m,
            Point? originCell = null)
        {
            if (fence == null || fence.IsWidgetCard || string.IsNullOrEmpty(draggedId) ||
                allIcons == null || m.CellWidth <= 0 || m.CellHeight <= 0)
                return null;

            int innerLeftCol = fence.OuterCol + 1;
            int innerTopRow = fence.OuterRow + 1;
            int innerCols = Math.Max(1, fence.OuterCols - 2);
            int innerRows = Math.Max(1, fence.OuterRows - 2);
            int cap = innerCols * innerRows;
            if (cap < 2) return null;

            double fx = (dropPt.X - (m.OriginX + innerLeftCol * m.CellWidth)) / (double)m.CellWidth;
            double fy = (dropPt.Y - (m.OriginY + innerTopRow * m.CellHeight)) / (double)m.CellHeight;
            if (fx < -0.25 || fx > innerCols + 0.25 || fy < -0.15 || fy > innerRows + 0.15)
                return null;

            int relRow = Math.Max(0, Math.Min(innerRows - 1, (int)Math.Floor(fy)));
            double clampedFx = Math.Max(0.0, Math.Min(innerCols - 0.0001, fx));
            int rawCol = Math.Max(0, Math.Min(innerCols - 1, (int)Math.Floor(clampedFx)));
            double frac = clampedFx - rawCol;

            // Map every OTHER icon inside this fence's inner grid into row-major linear slots 0..cap-1
            var slotToIcon = new DesktopIconInfo?[cap];
            int otherCount = 0;
            DesktopIconInfo? draggedInfo = null;
            foreach (var ic in allIcons)
            {
                if (string.IsNullOrEmpty(ic.Identity)) continue;
                if (string.Equals(ic.Identity, draggedId, StringComparison.OrdinalIgnoreCase))
                {
                    draggedInfo = ic;
                    continue;
                }
                int rc = ic.GridCol(m) - innerLeftCol;
                int rr = ic.GridRow(m) - innerTopRow;
                if (rc >= 0 && rc < innerCols && rr >= 0 && rr < innerRows)
                {
                    int idx = rr * innerCols + rc;
                    if (!slotToIcon[idx].HasValue)
                    {
                        slotToIcon[idx] = ic;
                        otherCount++;
                    }
                }
            }
            if (otherCount == 0 || otherCount >= cap) return null;

            int curIdx = relRow * innerCols + rawCol;
            bool occCur = slotToIcon[curIdx].HasValue;
            bool occLeft = rawCol > 0 && slotToIcon[curIdx - 1].HasValue;
            bool occRight = (rawCol + 1 < innerCols) && slotToIcon[curIdx + 1].HasValue;

            int insertBeforeIdx = -1;
            int seamCol = innerLeftCol + rawCol;
            int seamRow = innerTopRow + relRow;

            if (occCur && occRight && frac >= 0.52)
            {
                // Gap between rawCol and rawCol + 1
                insertBeforeIdx = curIdx + 1;
                seamCol = innerLeftCol + rawCol + 1;
            }
            else if (occCur && occLeft && frac <= 0.48)
            {
                // Gap between rawCol - 1 and rawCol
                insertBeforeIdx = curIdx;
                seamCol = innerLeftCol + rawCol;
            }
            else if (occCur)
            {
                if (frac < 0.50)
                {
                    insertBeforeIdx = curIdx;
                    seamCol = innerLeftCol + rawCol;
                }
                else if (rawCol + 1 < innerCols)
                {
                    insertBeforeIdx = curIdx + 1;
                    seamCol = innerLeftCol + rawCol + 1;
                }
                else if (curIdx + 1 < cap && slotToIcon[curIdx + 1].HasValue)
                {
                    insertBeforeIdx = curIdx + 1;
                    seamCol = innerLeftCol + innerCols;
                }
                else if (curIdx + 1 == cap)
                {
                    // Right half of the very last slot of the fence: allow inserting at the end (cap)
                    // when a free slot exists earlier (e.g. moving an earlier icon to the end of a 100% FULL fence!)
                    bool hasFreeEarlier = false;
                    for (int k = curIdx - 1; k >= 0; k--)
                    {
                        if (!slotToIcon[k].HasValue) { hasFreeEarlier = true; break; }
                    }
                    if (hasFreeEarlier)
                    {
                        insertBeforeIdx = cap;
                        seamCol = innerLeftCol + innerCols;
                    }
                    else
                    {
                        insertBeforeIdx = curIdx;
                        seamCol = innerLeftCol + rawCol;
                    }
                }
                else
                {
                    insertBeforeIdx = curIdx;
                    seamCol = innerLeftCol + rawCol;
                }
            }
            else
            {
                // Genuinely empty cell: let normal free-grid placement handle it without moving siblings!
                return null;
            }

            // Locate dragged icon's vacated slot inside this fence (if it was an intra-fence drag)
            int oldIdx = -1;
            if (originCell.HasValue)
            {
                int oc = originCell.Value.X - innerLeftCol;
                int orow = originCell.Value.Y - innerTopRow;
                if (oc >= 0 && oc < innerCols && orow >= 0 && orow < innerRows)
                    oldIdx = orow * innerCols + oc;
            }
            else if (draggedInfo.HasValue)
            {
                int dc = draggedInfo.Value.GridCol(m) - innerLeftCol;
                int drow = draggedInfo.Value.GridRow(m) - innerTopRow;
                if (dc >= 0 && dc < innerCols && drow >= 0 && drow < innerRows)
                    oldIdx = drow * innerCols + dc;
            }

            // Compute minimal contiguous shift:
            // - Intra-fence forward drag (oldIdx < insertBeforeIdx): prefer backward shift to close oldIdx cleanly!
            // - Intra-fence backward drag OR drag-in from outside: prefer forward shift from insertBeforeIdx!
            int finalDraggedIdx = -1;
            var shifted = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            bool preferBackward = (oldIdx >= 0 && oldIdx < insertBeforeIdx);
            if (preferBackward)
            {
                if (oldIdx == insertBeforeIdx - 1)
                {
                    // Already sitting immediately before insertBeforeIdx -> return no-op or restore to oldIdx if bounced
                    finalDraggedIdx = oldIdx;
                }
                else
                {
                    int freeBack = -1;
                    for (int k = insertBeforeIdx - 1; k >= 0; k--)
                    {
                        if (!slotToIcon[k].HasValue) { freeBack = k; break; }
                    }
                    if (freeBack >= 0)
                    {
                        for (int k = freeBack + 1; k <= insertBeforeIdx - 1; k++)
                        {
                            if (slotToIcon[k].HasValue)
                                shifted[slotToIcon[k].Value.Identity] = k - 1;
                        }
                        finalDraggedIdx = insertBeforeIdx - 1;
                    }
                }
            }

            if (finalDraggedIdx < 0)
            {
                // Forward shift: push contiguous icons from insertBeforeIdx to first free slot >= insertBeforeIdx
                int freeFwd = -1;
                for (int k = insertBeforeIdx; k < cap; k++)
                {
                    if (!slotToIcon[k].HasValue) { freeFwd = k; break; }
                }
                if (freeFwd >= 0)
                {
                    for (int k = freeFwd - 1; k >= insertBeforeIdx; k--)
                    {
                        if (slotToIcon[k].HasValue)
                            shifted[slotToIcon[k].Value.Identity] = k + 1;
                    }
                    finalDraggedIdx = insertBeforeIdx;
                }
                else
                {
                    // Tail is 100% full -> fall back to backward shift into nearest free slot < insertBeforeIdx
                    int freeBack = -1;
                    for (int k = insertBeforeIdx - 1; k >= 0; k--)
                    {
                        if (!slotToIcon[k].HasValue) { freeBack = k; break; }
                    }
                    if (freeBack < 0) return null;
                    for (int k = freeBack + 1; k <= insertBeforeIdx - 1; k++)
                    {
                        if (slotToIcon[k].HasValue)
                            shifted[slotToIcon[k].Value.Identity] = k - 1;
                    }
                    finalDraggedIdx = insertBeforeIdx - 1;
                }
            }

            var plan = new InFenceInsertionPlan
            {
                TargetFence = fence,
                DraggedId = draggedId,
                InsertCell = new Point(innerLeftCol + (finalDraggedIdx % innerCols), innerTopRow + (finalDraggedIdx / innerCols)),
                VisualSeamCol = seamCol,
                VisualSeamRow = seamRow,
                IsFullFence = (otherCount >= cap - 1)
            };

            foreach (var kv in shifted)
            {
                int slot = kv.Value;
                plan.MovedCells[kv.Key] = new Point(innerLeftCol + (slot % innerCols), innerTopRow + (slot / innerCols));
            }
            // Include dragged icon if it actually changes slot relative to its current live cell (or if any sibling shifted)
            if (shifted.Count > 0 || !draggedInfo.HasValue ||
                draggedInfo.Value.GridCol(m) != plan.InsertCell.X ||
                draggedInfo.Value.GridRow(m) != plan.InsertCell.Y)
            {
                plan.MovedCells[draggedId] = plan.InsertCell;
            }
            return plan;
        }

        public static bool FindFirstFreeInnerCellRowMajor(
            FenceConfig fence,
            HashSet<long> occupied,
            out Point bestCell)
        {
            bestCell = Point.Empty;
            if (fence == null) return false;
            Func<int, int, long> keyOf = (c, r) => (((long)c) << 32) | (uint)r;
            for (int r = fence.OuterRow + 1; r < fence.OuterRow + fence.OuterRows - 1; r++)
            {
                for (int c = fence.OuterCol + 1; c < fence.OuterCol + fence.OuterCols - 1; c++)
                {
                    if (occupied != null && occupied.Contains(keyOf(c, r))) continue;
                    bestCell = new Point(c, r);
                    return true;
                }
            }
            return false;
        }

        private static bool SyncFenceMemberOrder(FenceConfig fence, IList<string> orderedPresentIds)
        {
            if (fence == null || orderedPresentIds == null) return false;
            if (fence.MemberIconIds == null) fence.MemberIconIds = new List<string>();
            var newList = new List<string>(Math.Max(orderedPresentIds.Count, fence.MemberIconIds.Count));
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < orderedPresentIds.Count; i++)
            {
                string id = orderedPresentIds[i];
                if (!string.IsNullOrEmpty(id) && seen.Add(id))
                    newList.Add(id);
            }
            // Preserve any absent/transiently-missing member IDs still protected by DesktopMembership
            for (int i = 0; i < fence.MemberIconIds.Count; i++)
            {
                string id = fence.MemberIconIds[i];
                if (!string.IsNullOrEmpty(id) && seen.Add(id))
                    newList.Add(id);
            }
            if (newList.Count == fence.MemberIconIds.Count)
            {
                bool same = true;
                for (int i = 0; i < newList.Count; i++)
                {
                    if (!string.Equals(newList[i], fence.MemberIconIds[i], StringComparison.OrdinalIgnoreCase))
                    {
                        same = false;
                        break;
                    }
                }
                if (same) return false;
            }
            fence.MemberIconIds.Clear();
            fence.MemberIconIds.AddRange(newList);
            return true;
        }

        private static void UpsertCompactedIconTrack(
            List<IconSlideTrack> immediateTracks,
            List<IconSlideTrack> animTracks,
            DesktopIconInfo ic,
            Point destCell,
            DesktopGridMetrics m)
        {
            int curCol = ic.GridCol(m);
            int curRow = ic.GridRow(m);
            Point targetPos = new Point(
                ic.ClientPosition.X + (destCell.X - curCol) * m.CellWidth,
                ic.ClientPosition.Y + (destCell.Y - curRow) * m.CellHeight);

            for (int i = 0; i < immediateTracks.Count; i++)
            {
                if (string.Equals(immediateTracks[i].IconInfo.Identity, ic.Identity, StringComparison.OrdinalIgnoreCase))
                {
                    if (targetPos == immediateTracks[i].StartPos)
                        immediateTracks.RemoveAt(i);
                    else
                        immediateTracks[i].TargetPos = targetPos;
                    return;
                }
            }
            for (int i = 0; i < animTracks.Count; i++)
            {
                if (string.Equals(animTracks[i].IconInfo.Identity, ic.Identity, StringComparison.OrdinalIgnoreCase))
                {
                    if (targetPos == animTracks[i].StartPos)
                        animTracks.RemoveAt(i);
                    else
                        animTracks[i].TargetPos = targetPos;
                    return;
                }
            }
            if (destCell.X != curCol || destCell.Y != curRow)
            {
                animTracks.Add(new IconSlideTrack
                {
                    IconInfo = ic,
                    StartPos = ic.ClientPosition,
                    TargetPos = targetPos,
                    LastSentPos = ic.ClientPosition
                });
            }
        }

        public static bool FindNearestFreeInnerCell(
            FenceConfig fence,
            Point refScreenPt,
            DesktopGridMetrics m,
            HashSet<long> occupied,
            out Point bestCell)
        {
            bestCell = Point.Empty;
            if (fence == null) return false;
            Func<int, int, long> keyOf = (c, r) => (((long)c) << 32) | (uint)r;
            int cw = Math.Max(1, m.CellWidth);
            int ch = Math.Max(1, m.CellHeight);

            bool found = false;
            double bestDistSq = double.MaxValue;
            for (int r = fence.OuterRow + 1; r < fence.OuterRow + fence.OuterRows - 1; r++)
            {
                double cy = m.OriginY + (r + 0.5) * ch;
                double dy = cy - refScreenPt.Y;
                for (int c = fence.OuterCol + 1; c < fence.OuterCol + fence.OuterCols - 1; c++)
                {
                    if (occupied != null && occupied.Contains(keyOf(c, r))) continue;
                    double cx = m.OriginX + (c + 0.5) * cw;
                    double dx = cx - refScreenPt.X;
                    double distSq = dx * dx + dy * dy;
                    if (!found || distSq < bestDistSq)
                    {
                        found = true;
                        bestDistSq = distSq;
                        bestCell = new Point(c, r);
                    }
                }
            }
            return found;
        }

        public static bool FindNearestFreeOutsideCell(
            IEnumerable<FenceConfig> fences,
            Point refScreenPt,
            int maxCols, int maxRows,
            DesktopGridMetrics m,
            HashSet<long> occupied,
            out Point bestCell)
        {
            return FindNearestFreeOutsideCell(fences, refScreenPt, new[] { new Rectangle(0, 0, maxCols, maxRows) },
                m, occupied, out bestCell);
        }

        internal static bool FindNearestFreeOutsideCell(
            IEnumerable<FenceConfig> fences, Point refScreenPt, Rectangle[] areas,
            DesktopGridMetrics m, HashSet<long> occupied, out Point bestCell)
        {
            var fenceList = fences != null ? fences.ToList() : new List<FenceConfig>();
            // Prefer cells outside every fence's full OuterRect first so fences stay spacious when room exists;
            // on densely packed desktops, fall back to cells outside every fence's required footprint (adaptive side cols).
            if (FindNearestFreeOutsideCellCore(fenceList, false, refScreenPt, areas, m, occupied, out bestCell))
                return true;
            return FindNearestFreeOutsideCellCore(fenceList, true, refScreenPt, areas, m, occupied, out bestCell);
        }

        private static bool FindNearestFreeOutsideCellCore(
            List<FenceConfig> fenceList, bool allowSideColumns,
            Point refScreenPt, Rectangle[] areas,
            DesktopGridMetrics m, HashSet<long> occupied, out Point bestCell)
        {
            bestCell = Point.Empty;
            Func<int, int, long> keyOf = (c, r) => (((long)c) << 32) | (uint)r;
            int cw = Math.Max(1, m.CellWidth);
            int ch = Math.Max(1, m.CellHeight);

            bool found = false;
            double bestDistSq = double.MaxValue;

            foreach (Rectangle area in areas)
            {
                for (int r = area.Top; r < area.Bottom; r++)
                {
                    double cy = m.OriginY + (r + 0.5) * ch;
                    double dy = cy - refScreenPt.Y;
                    double dySq = dy * dy;
                    if (dySq > bestDistSq) continue;

                    for (int c = area.Left; c < area.Right; c++)
                    {
                        if (occupied != null && occupied.Contains(keyOf(c, r))) continue;

                        bool inAny = false;
                        foreach (var f in fenceList)
                        {
                            if (f == null || f.IsParkedOnCurrentDisplay) continue;
                            if (allowSideColumns ? f.IsInRequiredFootprint(c, r) : f.IsInOuterRect(c, r))
                            {
                                inAny = true;
                                break;
                            }
                        }
                        if (inAny) continue;

                        double cx = m.OriginX + (c + 0.5) * cw;
                        double dx = cx - refScreenPt.X;
                        double distSq = dx * dx + dySq;
                        if (!found || distSq < bestDistSq)
                        {
                            found = true;
                            bestDistSq = distSq;
                            bestCell = new Point(c, r);
                        }
                    }
                }
            }
            return found;
        }

        private void InstallDesktopWinEventHook()
        {
            UninstallDesktopWinEventHook();
            try
            {
                if (!_controller.HasCurrentHandles()) return;

                uint pid;
                uint tid = NativeMethods.GetWindowThreadProcessId(_controller.ListView, out pid);
                if (pid == 0 || tid == 0) return;
                _desktopHookPid = pid;
                _desktopHookTid = tid;

                _winEventProc = OnDesktopWinEvent;
                // Ultra-narrow permanent Explorer desktop hooks (ONLY MENUEND..MENUPOPUPSTART, OBJECT_CREATE,
                // and OBJECT_REORDER on the desktop thread — zero idle DESTROY/SHOW/HIDE/LOCATIONCHANGE wakeups
                // and zero cross-199-thread Explorer reorder storms!).
                _menuWinEventHook = NativeMethods.SetWinEventHook(
                    NativeMethods.EVENT_SYSTEM_MENUEND,
                    NativeMethods.EVENT_SYSTEM_MENUPOPUPSTART,
                    IntPtr.Zero,
                    _winEventProc,
                    pid,
                    tid,
                    NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

                _createWinEventHook = NativeMethods.SetWinEventHook(
                    NativeMethods.EVENT_OBJECT_CREATE,
                    NativeMethods.EVENT_OBJECT_CREATE,
                    IntPtr.Zero,
                    _winEventProc,
                    pid,
                    tid,
                    NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

                _winEventHook = NativeMethods.SetWinEventHook(
                    NativeMethods.EVENT_OBJECT_REORDER,
                    NativeMethods.EVENT_OBJECT_REORDER,
                    IntPtr.Zero,
                    _winEventProc,
                    pid,
                    tid,
                    NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

                // Global foreground change hook (zero-polling): fires immediately on Win+D (Show Desktop)
                // and app switches so FenceChromeForm stays strictly above DesktopOwner and below normal apps!
                _fgWinEventProc = OnForegroundWinEvent;
                _fgWinEventHook = NativeMethods.SetWinEventHook(
                    NativeMethods.EVENT_SYSTEM_FOREGROUND,
                    NativeMethods.EVENT_SYSTEM_FOREGROUND,
                    IntPtr.Zero,
                    _fgWinEventProc,
                    0,
                    0,
                    NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

                // Minimize start/end hook: catches Win+D / Win+M transitions before Explorer finishes raising DesktopOwner!
                _minWinEventProc = OnMinimizeWinEvent;
                _minWinEventHook = NativeMethods.SetWinEventHook(
                    NativeMethods.EVENT_SYSTEM_MINIMIZESTART,
                    NativeMethods.EVENT_SYSTEM_MINIMIZEEND,
                    IntPtr.Zero,
                    _minWinEventProc,
                    0,
                    0,
                    NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
            }
            catch { _winEventHook = IntPtr.Zero; }
        }

        private void SyncBurstWinEventHook(bool active)
        {
            if (active)
            {
                if (_burstWinEventHook != IntPtr.Zero || _exiting || _winEventProc == null ||
                    _desktopHookPid == 0 || _desktopHookTid == 0)
                    return;
                try
                {
                    _burstWinEventHook = NativeMethods.SetWinEventHook(
                        NativeMethods.EVENT_OBJECT_SHOW,
                        NativeMethods.EVENT_OBJECT_LOCATIONCHANGE,
                        IntPtr.Zero,
                        _winEventProc,
                        _desktopHookPid,
                        _desktopHookTid,
                        NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
                }
                catch { _burstWinEventHook = IntPtr.Zero; }
            }
            else if (_burstWinEventHook != IntPtr.Zero)
            {
                try { NativeMethods.UnhookWinEvent(_burstWinEventHook); } catch { }
                _burstWinEventHook = IntPtr.Zero;
            }
        }

        private void UninstallDesktopWinEventHook()
        {
            SyncBurstWinEventHook(false);
            if (_menuWinEventHook != IntPtr.Zero)
            {
                try { NativeMethods.UnhookWinEvent(_menuWinEventHook); } catch { }
                _menuWinEventHook = IntPtr.Zero;
            }
            if (_createWinEventHook != IntPtr.Zero)
            {
                try { NativeMethods.UnhookWinEvent(_createWinEventHook); } catch { }
                _createWinEventHook = IntPtr.Zero;
            }
            if (_winEventHook != IntPtr.Zero)
            {
                try { NativeMethods.UnhookWinEvent(_winEventHook); } catch { }
                _winEventHook = IntPtr.Zero;
            }
            _desktopHookPid = 0;
            _desktopHookTid = 0;
            if (_fgWinEventHook != IntPtr.Zero)
            {
                try { NativeMethods.UnhookWinEvent(_fgWinEventHook); } catch { }
                _fgWinEventHook = IntPtr.Zero;
            }
            if (_minWinEventHook != IntPtr.Zero)
            {
                try { NativeMethods.UnhookWinEvent(_minWinEventHook); } catch { }
                _minWinEventHook = IntPtr.Zero;
            }
            StopWinDBurstWatch();
            if (_winDBurstTimer != null)
            {
                try { _winDBurstTimer.Dispose(); } catch { }
                _winDBurstTimer = null;
            }
            if (_zOrderRepairTimer != null)
            {
                try { _zOrderRepairTimer.Stop(); _zOrderRepairTimer.Dispose(); } catch { }
                _zOrderRepairTimer = null;
            }
        }

        private void StartWinDBurstWatch(double durationMs)
        {
            if (_exiting || _forms == null || _forms.Count == 0) return;
            double now = _sessionClock.Elapsed.TotalMilliseconds;
            _winDBurstUntilMs = Math.Max(_winDBurstUntilMs, now + durationMs);
            if (!_winDBurstHighResHeld)
            {
                NativeMethods.AcquireHighResTimer();
                _winDBurstHighResHeld = true;
            }
            if (_winDBurstTimer == null)
            {
                _winDBurstTimer = new Timer { Interval = 8 };
                _winDBurstTimer.Tick += OnWinDBurstTimerTick;
            }
            if (!_winDBurstTimer.Enabled)
                _winDBurstTimer.Start();
        }

        private void StopWinDBurstWatch()
        {
            _winDBurstUntilMs = -1;
            if (_winDBurstTimer != null && _winDBurstTimer.Enabled)
            {
                try { _winDBurstTimer.Stop(); } catch { }
            }
            if (_winDBurstHighResHeld)
            {
                _winDBurstHighResHeld = false;
                NativeMethods.ReleaseHighResTimer();
            }
        }

        private void OnWinDBurstTimerTick(object sender, EventArgs e)
        {
            if (_exiting || !DesktopReady || _isMutatingFence || _isDrawingRegion || _forms.Count == 0 ||
                _sessionClock.Elapsed.TotalMilliseconds > _winDBurstUntilMs)
            {
                StopWinDBurstWatch();
                return;
            }
            IntPtr owner = GetDesktopOwner();
            if (owner == IntPtr.Zero || !NativeMethods.IsWindow(owner))
            {
                StopWinDBurstWatch();
                return;
            }
            // Single downward walk from DesktopOwner (O(windows_below_desktop) instead of O(F * total_windows)!)
            HashSet<IntPtr> activeHandles = null;
            foreach (var form in _forms.Values)
            {
                if (form.IsDisposed || !form.IsHandleCreated || form.IsInteracting) continue;
                if (activeHandles == null) activeHandles = new HashSet<IntPtr>();
                activeHandles.Add(form.Handle);
            }
            bool anyBehind = false;
            if (activeHandles != null && activeHandles.Count > 0)
            {
                IntPtr down = NativeMethods.GetWindow(owner, NativeMethods.GW_HWNDNEXT);
                int steps = 0;
                while (down != IntPtr.Zero && steps++ < 16384)
                {
                    if (activeHandles.Contains(down))
                    {
                        anyBehind = true;
                        break;
                    }
                    down = NativeMethods.GetWindow(down, NativeMethods.GW_HWNDNEXT);
                }
            }
            if (anyBehind)
            {
                EnsureChromeAboveDesktop(false, "burst8ms");
                StopWinDBurstWatch();
            }
        }

        private void OnMinimizeWinEvent(
            IntPtr hWinEventHook,
            uint eventType,
            IntPtr hwnd,
            int idObject,
            int idChild,
            uint dwEventThread,
            uint dwmsEventTime)
        {
            if (hWinEventHook != _minWinEventHook || _exiting || !DesktopReady || _forms.Count == 0)
                return;
            if (_isMutatingFence || _isDrawingRegion) return;
            if (IsWinDDiagActive)
                RecordWinDDiag("MIN evt=" + (eventType == NativeMethods.EVENT_SYSTEM_MINIMIZESTART ? "START" : "END") + " hwnd=" + DescribeWindowBrief(hwnd));
            SyncWatchTimerInterval(true);
            EnsureChromeAboveDesktop(false, "min");
            RefreshRevealedWidgetsIfNeeded();
            ScheduleZOrderRepairFollowUp(false);
        }

        private void OnForegroundWinEvent(
            IntPtr hWinEventHook,
            uint eventType,
            IntPtr hwnd,
            int idObject,
            int idChild,
            uint dwEventThread,
            uint dwmsEventTime)
        {
            if (hWinEventHook != _fgWinEventHook || _exiting || !DesktopReady || _forms.Count == 0)
                return;
            if (_isMutatingFence || _isDrawingRegion) return;

            bool isDesktopFg = (hwnd == _controller.DesktopOwner || hwnd == _controller.DefView || hwnd == _controller.ListView);
            if (!isDesktopFg && hwnd != IntPtr.Zero)
            {
                var sb = new System.Text.StringBuilder(64);
                NativeMethods.GetClassName(hwnd, sb, sb.Capacity);
                string cls = sb.ToString();
                isDesktopFg = cls == "WorkerW" || cls == "Progman";
            }

            if (isDesktopFg)
                OpenWinDDiagWindow("FG_DESKTOP", false);
            if (IsWinDDiagActive)
                RecordWinDDiag("FG hwnd=" + DescribeWindowBrief(hwnd) + " isDesk=" + (isDesktopFg ? 1 : 0));

            if (isDesktopFg)
                SyncWatchTimerInterval(true);

            // Repair ONLY windows that actually slipped out of Z-order (never force-churn already-aligned
            // fences, avoiding any 1-frame flicker during Win+D's atomic owned-window raise).
            EnsureChromeAboveDesktop(false, isDesktopFg ? "fgDesk" : "fgApp");
            if (isDesktopFg)
            {
                StartWinDBurstWatch(95.0);
                RefreshRevealedWidgetsIfNeeded();
            }
            ScheduleZOrderRepairFollowUp(isDesktopFg);
        }

        private int _zOrderRepairPassesRemaining;

        private void ScheduleZOrderRepairFollowUp(bool multiPass = false)
        {
            if (_exiting) return;
            _zOrderRepairPassesRemaining = Math.Max(_zOrderRepairPassesRemaining, multiPass ? 3 : 1);
            if (_zOrderRepairTimer == null)
            {
                _zOrderRepairTimer = new Timer { Interval = 12 };
                _zOrderRepairTimer.Tick += (s, e) =>
                {
                    if (_zOrderRepairTimer != null) _zOrderRepairTimer.Stop();
                    if (_exiting) { _zOrderRepairPassesRemaining = 0; return; }
                    if (DesktopReady && !_isMutatingFence && !_isDrawingRegion)
                        EnsureChromeAboveDesktop(false, "timer" + _zOrderRepairPassesRemaining);
                    if (--_zOrderRepairPassesRemaining > 0 && _zOrderRepairTimer != null)
                    {
                        _zOrderRepairTimer.Interval = _zOrderRepairPassesRemaining == 1 ? 90 : 36;
                        _zOrderRepairTimer.Start();
                    }
                };
            }
            _zOrderRepairTimer.Stop();
            _zOrderRepairTimer.Interval = multiPass ? 12 : 36;
            _zOrderRepairTimer.Start();
        }

        internal bool IsOwnOverlayWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || _forms == null) return false;
            foreach (var form in _forms.Values)
            {
                if (form.IsHandleCreated && hwnd == form.Handle) return true;
                if (form.Backdrop != null && form.Backdrop.IsHandleCreated && hwnd == form.Backdrop.Handle) return true;
                IntPtr maskHwnd = form.OldSlotMaskHandle;
                if (maskHwnd != IntPtr.Zero && hwnd == maskHwnd) return true;
            }
            return false;
        }

        /// <summary>
        /// Computes the exact Win32 SetWindowPos hwndInsertAfter anchor that keeps FenceChromeForm
        /// strictly ABOVE DesktopOwner (Progman/WorkerW) and strictly BELOW all normal app windows —
        /// in BOTH normal state AND after Win+D (Show Desktop, which raises DesktopOwner above apps!).
        /// </summary>
        internal IntPtr GetDesktopChromeInsertAfter(IntPtr selfHwnd)
        {
            if (selfHwnd != IntPtr.Zero && _forms != null && _forms.Count > 1)
            {
                foreach (var form in _forms.Values)
                {
                    if (form != null && !form.IsDisposed && form.IsHandleCreated &&
                        form.Handle != selfHwnd && form.IsActivelyDragging)
                    {
                        return form.Handle;
                    }
                }
            }
            IntPtr owner = GetDesktopOwner();
            return ComputeChromeInsertAfterForOwner(owner, selfHwnd, IsOwnOverlayWindow);
        }

        /// <summary>
        /// Atomically orders the desktop overlay band so the dragged card sits on top, every visible
        /// sibling FenceChromeForm sits directly beneath it, and OldSlotMaskForm anchors strictly beneath
        /// ALL FenceChromeForms (and strictly above DesktopOwner / SysListView32).
        /// This lets stationary sibling cards (both widget cards and icon fences) expand smoothly in real
        /// time into the vacated margin with zero mask occlusion.
        /// </summary>
        internal void AnchorDragChromeAndSiblingsAboveMask(FenceChromeForm draggingForm, out IntPtr maskInsertAfter)
        {
            maskInsertAfter = (draggingForm != null && draggingForm.IsHandleCreated)
                ? draggingForm.Handle
                : NativeMethods.HWND_BOTTOM;
            if (draggingForm == null || draggingForm.IsDisposed || !draggingForm.IsHandleCreated)
                return;

            var chain = new List<FenceChromeForm>(_forms != null ? _forms.Count : 1);
            chain.Add(draggingForm);
            if (_forms != null && _forms.Count > 1)
            {
                foreach (var f in _forms.Values)
                {
                    if (f == null || f == draggingForm || f.IsDisposed || !f.IsHandleCreated)
                        continue;
                    if (NativeMethods.IsWindowVisible(f.Handle))
                        chain.Add(f);
                }
            }

            IntPtr owner = GetDesktopOwner();
            IntPtr after = ComputeChromeInsertAfterForOwner(owner, draggingForm.Handle, IsOwnOverlayWindow);
            const uint swpFlags = NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE |
                                  NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER;

            for (int i = 0; i < chain.Count; i++)
                chain[i].SetApplyingZOrderAnchor(true);
            try
            {
                // Commit chain[0] (the actively dragged card) FIRST so its final top-of-overlay Z-order
                // is already live in USER32 before ordering sibling chromes strictly beneath it!
                NativeMethods.SetWindowPos(chain[0].Handle, after, 0, 0, 0, 0, swpFlags);
                if (chain.Count > 1)
                {
                    IntPtr hdwp = NativeMethods.BeginDeferWindowPos(chain.Count - 1);
                    if (hdwp != IntPtr.Zero)
                    {
                        IntPtr prevAnchor = chain[0].Handle;
                        for (int i = 1; i < chain.Count; i++)
                        {
                            hdwp = NativeMethods.DeferWindowPos(hdwp, chain[i].Handle, prevAnchor, 0, 0, 0, 0, swpFlags);
                            if (hdwp == IntPtr.Zero) break;
                            prevAnchor = chain[i].Handle;
                        }
                        if (hdwp != IntPtr.Zero)
                            NativeMethods.EndDeferWindowPos(hdwp);
                    }
                    else
                    {
                        IntPtr prevAnchor = chain[0].Handle;
                        for (int i = 1; i < chain.Count; i++)
                        {
                            NativeMethods.SetWindowPos(chain[i].Handle, prevAnchor, 0, 0, 0, 0, swpFlags);
                            prevAnchor = chain[i].Handle;
                        }
                    }

                    // Strict Win32 post-check: guarantee no sibling chrome remains above the dragged card
                    // (even when the dragged card originally sat strictly beneath that sibling!).
                    IntPtr dragHwnd = chain[0].Handle;
                    for (int i = 1; i < chain.Count; i++)
                    {
                        IntPtr sibHwnd = chain[i].Handle;
                        if (IsWindowAbove(sibHwnd, dragHwnd))
                            NativeMethods.SetWindowPos(sibHwnd, dragHwnd, 0, 0, 0, 0, swpFlags);
                    }
                }

                if (owner != IntPtr.Zero && NativeMethods.IsWindow(owner))
                {
                    for (int i = 0; i < chain.Count; i++)
                    {
                        if (IsWindowBehindDesktop(chain[i].Handle, owner))
                            NativeMethods.SetWindowPos(chain[i].Handle, i == 0 ? NativeMethods.HWND_TOP : chain[i - 1].Handle, 0, 0, 0, 0, swpFlags);
                    }
                }
            }
            finally
            {
                for (int i = 0; i < chain.Count; i++)
                    chain[i].SetApplyingZOrderAnchor(false);
            }

            maskInsertAfter = chain[chain.Count - 1].Handle;
        }

        internal List<Rectangle> CollectOverlappingOldSlotMaskRects(string selfFenceId, Rectangle cardBounds, Rectangle bodyLocalRect)
        {
            if (_forms == null || _forms.Count <= 1 || bodyLocalRect.Width <= 0 || bodyLocalRect.Height <= 0)
                return null;

            Rectangle bodyScreenRect = new Rectangle(
                cardBounds.X + bodyLocalRect.X,
                cardBounds.Y + bodyLocalRect.Y,
                bodyLocalRect.Width,
                bodyLocalRect.Height);

            List<Rectangle> result = null;
            foreach (var kv in _forms)
            {
                if (!string.IsNullOrEmpty(selfFenceId) && string.Equals(kv.Key, selfFenceId, StringComparison.Ordinal))
                    continue;
                var other = kv.Value;
                if (other == null || other.IsDisposed || !other.HasActiveOldSlotMask)
                    continue;
                var mask = other.OldSlotMask;
                if (mask == null || !mask.MaskBounds.IntersectsWith(bodyScreenRect))
                    continue;
                Rectangle[] rects = mask.MaskedScreenRects;
                if (rects == null || rects.Length == 0)
                    continue;
                for (int i = 0; i < rects.Length; i++)
                {
                    Rectangle hit = Rectangle.Intersect(rects[i], bodyScreenRect);
                    if (hit.Width <= 0 || hit.Height <= 0) continue;
                    if (result == null) result = new List<Rectangle>(4);
                    result.Add(new Rectangle(hit.X - cardBounds.X, hit.Y - cardBounds.Y, hit.Width, hit.Height));
                }
            }
            return result;
        }

        internal void RefreshSiblingsOverlappingMask(string draggingFenceId, Rectangle maskBounds)
        {
            if (_forms == null || _forms.Count <= 1 || maskBounds.IsEmpty) return;
            foreach (var kv in _forms)
            {
                if (!string.IsNullOrEmpty(draggingFenceId) && string.Equals(kv.Key, draggingFenceId, StringComparison.Ordinal))
                    continue;
                var sibling = kv.Value;
                if (sibling == null || sibling.IsDisposed || !sibling.IsHandleCreated || sibling.Config.IsWidgetCard)
                    continue;
                if (sibling.Bounds.IntersectsWith(maskBounds))
                    sibling.RedrawLayeredSurface();
            }
        }

        internal bool HasAnyOldSlotMaskOverlapping(string selfFenceId, Rectangle cardScreenBounds)
        {
            if (_forms == null || _forms.Count <= 1 || cardScreenBounds.IsEmpty) return false;
            foreach (var kv in _forms)
            {
                if (!string.IsNullOrEmpty(selfFenceId) && string.Equals(kv.Key, selfFenceId, StringComparison.Ordinal))
                    continue;
                var other = kv.Value;
                if (other == null || other.IsDisposed || !other.HasActiveOldSlotMask)
                    continue;
                var mask = other.OldSlotMask;
                if (mask != null && mask.MaskBounds.IntersectsWith(cardScreenBounds))
                    return true;
            }
            return false;
        }

        internal bool HasAnyActivelyDraggingOrResizingSibling(string selfFenceId)
        {
            if (_forms == null || _forms.Count <= 1) return false;
            foreach (var kv in _forms)
            {
                if (!string.IsNullOrEmpty(selfFenceId) && string.Equals(kv.Key, selfFenceId, StringComparison.Ordinal))
                    continue;
                var other = kv.Value;
                if (other != null && !other.IsDisposed && (other.IsActivelyDragging || other.IsActivelyResizing))
                    return true;
            }
            return false;
        }

        internal void ClearSiblingOldSlotGlassBridges(string draggingFenceId)
        {
            if (_forms == null || _forms.Count <= 1) return;
            foreach (var kv in _forms)
            {
                if (!string.IsNullOrEmpty(draggingFenceId) && string.Equals(kv.Key, draggingFenceId, StringComparison.Ordinal))
                    continue;
                var sibling = kv.Value;
                if (sibling == null || sibling.IsDisposed || !sibling.IsHandleCreated)
                    continue;
                if (sibling.HasBackdropWingMode)
                    sibling.ExitBackdropWingModeAndSync();
                else if (sibling.HasOldSlotGlassBridge)
                    sibling.RedrawLayeredSurface();
            }
        }

        internal static bool IsExternalNormalAppWindow(IntPtr hwnd, Func<IntPtr, bool> isOwnOverlay)
        {
            if (hwnd == IntPtr.Zero || (isOwnOverlay != null && isOwnOverlay(hwnd)))
                return false;
            if (!NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd))
                return false;
            // Check cheap local styles, rect, and class name BEFORE cross-process DwmGetWindowAttribute(DWMWA_CLOAKED)
            // ALPC IPC to dwm.exe -> cuts DWM IPC roundtrips by >90%!
            int ex = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
            if ((ex & NativeMethods.WS_EX_TOPMOST) != 0 || (ex & NativeMethods.WS_EX_TOOLWINDOW) != 0)
                return false;
            if ((ex & NativeMethods.WS_EX_LAYERED) != 0 &&
                (ex & NativeMethods.WS_EX_TRANSPARENT) != 0 &&
                (ex & NativeMethods.WS_EX_NOACTIVATE) != 0)
                return false;
            NativeMethods.RECT rc;
            if (!NativeMethods.GetWindowRect(hwnd, out rc) || rc.Right <= rc.Left || rc.Bottom <= rc.Top)
                return false;
            var sb = new System.Text.StringBuilder(64);
            if (NativeMethods.GetClassName(hwnd, sb, sb.Capacity) > 0)
            {
                string cls = sb.ToString();
                if (cls == "Progman" || cls == "WorkerW" || cls == "SHELLDLL_DefView" ||
                    cls == "SysListView32" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd" ||
                    cls == "Windows.UI.Core.CoreWindow" || cls == "XamlExplorerHostIslandWindow" ||
                    cls == "ApplicationManager_ImmersiveShellWindow" || cls == "ForegroundStaging" ||
                    cls == "EdgeUiInputTopWndClass" || cls == "DummyDWMListenerWindow")
                    return false;
            }
            return !NativeMethods.IsWindowCloaked(hwnd);
        }

        internal static IntPtr ComputeChromeInsertAfterForOwner(
            IntPtr desktopOwner,
            IntPtr selfHwnd,
            Func<IntPtr, bool> isOwnOverlay)
        {
            if (desktopOwner == IntPtr.Zero || !NativeMethods.IsWindow(desktopOwner))
                return NativeMethods.HWND_BOTTOM;

            // Real Windows 11 desktops with Chrome/Electron/IDE/Office often hold 800-2500 hidden/tool/iconic
            // top-level HWNDs between Progman and visible apps: use a generous 16384 cycle guard so we NEVER
            // truncate early and falsely return HWND_TOP above an open Explorer/app window!
            IntPtr cur = NativeMethods.GetWindow(desktopOwner, NativeMethods.GW_HWNDPREV);
            int steps = 0;
            while (cur != IntPtr.Zero && steps++ < 16384)
            {
                if (cur != selfHwnd && IsExternalNormalAppWindow(cur, isOwnOverlay))
                    return cur;
                cur = NativeMethods.GetWindow(cur, NativeMethods.GW_HWNDPREV);
            }
            // No visible non-topmost external app window sits above DesktopOwner (e.g. Win+D raised desktop
            // or all normal apps are minimized): HWND_TOP lifts a non-topmost window to the top of the
            // non-topmost band (strictly above raised desktop, strictly below topmost Taskbar/Start).
            // NOTE: HWND_NOTOPMOST is a Win32 no-op when the window is already non-topmost!
            return NativeMethods.HWND_TOP;
        }

        internal static bool IsWindowAbove(IntPtr candidateHwnd, IntPtr referenceHwnd)
        {
            if (candidateHwnd == IntPtr.Zero || referenceHwnd == IntPtr.Zero || candidateHwnd == referenceHwnd)
                return false;
            IntPtr down = NativeMethods.GetWindow(candidateHwnd, NativeMethods.GW_HWNDNEXT);
            int steps = 0;
            while (down != IntPtr.Zero && steps++ < 4096)
            {
                if (down == referenceHwnd) return true;
                down = NativeMethods.GetWindow(down, NativeMethods.GW_HWNDNEXT);
            }
            return false;
        }

        internal static bool IsWindowBehindDesktop(IntPtr chromeHwnd, IntPtr desktopOwner)
        {
            if (chromeHwnd == IntPtr.Zero || desktopOwner == IntPtr.Zero ||
                !NativeMethods.IsWindow(chromeHwnd) || !NativeMethods.IsWindow(desktopOwner))
                return false;

            // Walk DOWNWARD (GW_HWNDNEXT) from desktopOwner instead of UPWARD from chromeHwnd:
            // In normal desktop state Progman sits at the very bottom of the Z-order (~0-5 windows below it)
            // instead of walking upward past ~1,500 top-level HWNDs!
            IntPtr down = NativeMethods.GetWindow(desktopOwner, NativeMethods.GW_HWNDNEXT);
            int steps = 0;
            while (down != IntPtr.Zero && steps++ < 16384)
            {
                if (down == chromeHwnd) return true;
                down = NativeMethods.GetWindow(down, NativeMethods.GW_HWNDNEXT);
            }
            return false;
        }

        internal static bool IsWindowMisplacedRelativeToDesktop(
            IntPtr chromeHwnd,
            IntPtr desktopOwner,
            Func<IntPtr, bool> isOwnOverlay)
        {
            bool behind;
            IntPtr blocker;
            return CheckWindowPlacementRelativeToDesktop(chromeHwnd, desktopOwner, isOwnOverlay, out behind, out blocker);
        }

        internal static bool CheckWindowPlacementRelativeToDesktop(
            IntPtr chromeHwnd,
            IntPtr desktopOwner,
            Func<IntPtr, bool> isOwnOverlay,
            out bool behindDesktop,
            out IntPtr blockingAppBetween)
        {
            behindDesktop = false;
            blockingAppBetween = IntPtr.Zero;
            if (chromeHwnd == IntPtr.Zero || desktopOwner == IntPtr.Zero ||
                !NativeMethods.IsWindow(chromeHwnd) || !NativeMethods.IsWindow(desktopOwner))
                return false;

            // Walk upward (GW_HWNDPREV) from chromeHwnd: if we encounter desktopOwner ABOVE chromeHwnd,
            // then chromeHwnd slipped BEHIND the desktop (classic Win+D bug!).
            if (IsWindowBehindDesktop(chromeHwnd, desktopOwner))
            {
                behindDesktop = true;
                return true;
            }

            // Walk downward (GW_HWNDNEXT) from chromeHwnd until desktopOwner: if a visible non-topmost
            // normal app window sits BETWEEN chromeHwnd and desktopOwner, chromeHwnd drifted above an app!
            IntPtr down = NativeMethods.GetWindow(chromeHwnd, NativeMethods.GW_HWNDNEXT);
            int steps = 0;
            while (down != IntPtr.Zero && down != desktopOwner && steps++ < 16384)
            {
                if (IsExternalNormalAppWindow(down, isOwnOverlay))
                {
                    blockingAppBetween = down;
                    return true;
                }
                down = NativeMethods.GetWindow(down, NativeMethods.GW_HWNDNEXT);
            }
            return false;
        }

        private static void BatchOrderWindowsAtomically(List<FenceChromeForm> forms, IntPtr firstInsertAfter, uint swpFlags)
        {
            if (forms == null || forms.Count == 0) return;
            IntPtr hdwp = NativeMethods.BeginDeferWindowPos(forms.Count);
            if (hdwp != IntPtr.Zero)
            {
                IntPtr prevAnchor = firstInsertAfter;
                for (int i = 0; i < forms.Count; i++)
                {
                    var f = forms[i];
                    if (f == null || f.IsDisposed || !f.IsHandleCreated) continue;
                    hdwp = NativeMethods.DeferWindowPos(hdwp, f.Handle, prevAnchor, 0, 0, 0, 0, swpFlags);
                    if (hdwp == IntPtr.Zero) break;
                    prevAnchor = f.Handle;
                }
                if (hdwp != IntPtr.Zero)
                {
                    NativeMethods.EndDeferWindowPos(hdwp);
                    return;
                }
            }

            IntPtr fallbackAnchor = firstInsertAfter;
            for (int i = 0; i < forms.Count; i++)
            {
                var f = forms[i];
                if (f == null || f.IsDisposed || !f.IsHandleCreated) continue;
                NativeMethods.SetWindowPos(f.Handle, fallbackAnchor, 0, 0, 0, 0, swpFlags);
                fallbackAnchor = f.Handle;
            }
        }

        internal void EnsureChromeAboveDesktop(bool force, string source = "other")
        {
            if (_exiting || !DesktopReady || _fencesHiddenByUser || !_lastDesktopVisible || _forms.Count == 0)
                return;

            IntPtr owner = GetDesktopOwner();
            if (owner == IntPtr.Zero || !NativeMethods.IsWindow(owner))
                return;

            double t0 = IsWinDDiagActive ? _sessionClock.Elapsed.TotalMilliseconds : 0;
            int behindCnt = 0, aboveAppCnt = 0, minCnt = 0, hidCnt = 0, ownOkCnt = 0, bdTouch = 0;
            IntPtr firstBlocker = IntPtr.Zero;
            List<FenceChromeForm> batchLift = null;
            var remaining = _zOrderCheckScratch ?? new Dictionary<IntPtr, FenceChromeForm>(_forms.Count);
            remaining.Clear();
            foreach (var form in _forms.Values)
            {
                if (form.IsDisposed || !form.IsHandleCreated || form.IsInteracting)
                    continue;
                if (form.EnsureDesktopOwnership())
                    ownOkCnt++;
                bool minimized = NativeMethods.IsIconic(form.Handle);
                bool hidden = !NativeMethods.IsWindowVisible(form.Handle);
                if (minimized || hidden)
                {
                    if (minimized) minCnt++;
                    if (hidden) hidCnt++;
                    NativeMethods.ShowWindow(form.Handle, NativeMethods.SW_SHOWNOACTIVATE);
                    form.EnsureDesktopOwnership();
                    form.RedrawLayeredSurface();
                    form.SyncBackdrop();
                    if (batchLift == null) batchLift = new List<FenceChromeForm>(_forms.Count);
                    batchLift.Add(form);
                    continue;
                }
                if (force)
                {
                    if (batchLift == null) batchLift = new List<FenceChromeForm>(_forms.Count);
                    batchLift.Add(form);
                }
                else
                {
                    remaining[form.Handle] = form;
                }
            }

            // Single-pass O(local_distance) Z-order verification around DesktopOwner for ALL forms at once:
            // replaces O(F * 1500) redundant GetWindow + DWM ALPC IPC walks!
            if (remaining.Count > 0)
            {
                // Pass 1: Walk DOWNWARD from owner (usually 0-5 windows at bottom of Z-order) -> catch behind-desktop cards!
                IntPtr down = NativeMethods.GetWindow(owner, NativeMethods.GW_HWNDNEXT);
                int downSteps = 0;
                while (down != IntPtr.Zero && remaining.Count > 0 && downSteps++ < 16384)
                {
                    FenceChromeForm matched;
                    if (remaining.TryGetValue(down, out matched))
                    {
                        remaining.Remove(down);
                        behindCnt++;
                        if (batchLift == null) batchLift = new List<FenceChromeForm>(_forms.Count);
                        batchLift.Add(matched);
                    }
                    down = NativeMethods.GetWindow(down, NativeMethods.GW_HWNDNEXT);
                }

                // Pass 2: Walk UPWARD from owner ONCE, stopping immediately as soon as all remaining forms are found!
                if (remaining.Count > 0)
                {
                    IntPtr lowestExternalApp = IntPtr.Zero;
                    IntPtr up = NativeMethods.GetWindow(owner, NativeMethods.GW_HWNDPREV);
                    int upSteps = 0;
                    while (up != IntPtr.Zero && remaining.Count > 0 && upSteps++ < 16384)
                    {
                        FenceChromeForm matched;
                        if (remaining.TryGetValue(up, out matched))
                        {
                            remaining.Remove(up);
                            if (lowestExternalApp != IntPtr.Zero)
                            {
                                aboveAppCnt++;
                                if (firstBlocker == IntPtr.Zero) firstBlocker = lowestExternalApp;
                                if (batchLift == null) batchLift = new List<FenceChromeForm>(_forms.Count);
                                batchLift.Add(matched);
                            }
                        }
                        else if (lowestExternalApp == IntPtr.Zero && IsExternalNormalAppWindow(up, IsOwnOverlayWindow))
                        {
                            lowestExternalApp = up;
                        }
                        up = NativeMethods.GetWindow(up, NativeMethods.GW_HWNDPREV);
                    }
                }
            }

            // Always verify interlayer backdrops cheaply (<0.01ms) even when Chrome Z-order is spotless:
            // immediately re-seats backdrops if Windows 11 Slideshow / WorkerW slipped in front of them,
            // or recreates the HWND if WS_EX_LAYERED was stripped across standby/DWM reset!
            int bdIconCount = 0;
            int bdEmbCount = 0;
            foreach (var form in _forms.Values)
            {
                if (form.EnsureBackdropVisibleAndOrdered())
                    bdTouch++;
                if (form.Config != null && !form.Config.IsWidgetCard && !form.IsDisposed)
                {
                    bdIconCount++;
                    if (form.Backdrop != null && !form.Backdrop.IsDisposed && form.Backdrop.IsEmbeddedInInterlayer)
                        bdEmbCount++;
                }
            }

            if (batchLift == null || batchLift.Count == 0)
            {
                if (IsWinDDiagActive)
                    RecordWinDDiag(string.Format("ENSURE src={0} lift=0/{1} ownOk={2} bdTouch={3} bdEmb={4}/{5} inter=0x{6:X}",
                        source, _forms.Count, ownOkCnt, bdTouch, bdEmbCount, bdIconCount, _interlayerParent.ToInt64()));
                return;
            }

            // Lift ALL misplaced fence headers atomically in ONE DWM transaction via BeginDeferWindowPos
            // so Win+D transitions never flash individual headers sequentially across frames!
            IntPtr after = ComputeChromeInsertAfterForOwner(owner, IntPtr.Zero, IsOwnOverlayWindow);
            // Mathematical anti-float guard: if cards drifted ABOVE a visible normal app window (behindCnt==0),
            // NEVER lift them back to HWND_TOP — anchor strictly below that app window!
            if (behindCnt == 0 && aboveAppCnt > 0 && after == NativeMethods.HWND_TOP && firstBlocker != IntPtr.Zero)
                after = firstBlocker;
            // Never raise repaired siblings above an actively dragged card (widget card OR icon fence)!
            foreach (var f in _forms.Values)
            {
                if (f != null && !f.IsDisposed && f.IsHandleCreated && f.IsActivelyDragging && NativeMethods.IsWindowVisible(f.Handle))
                {
                    after = f.Handle;
                    break;
                }
            }

            const uint swpFlags = NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE |
                                  NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER;

            for (int i = 0; i < batchLift.Count; i++)
                batchLift[i].SetApplyingZOrderAnchor(true);
            int stillBehindCnt = 0;
            try
            {
                BatchOrderWindowsAtomically(batchLift, after, swpFlags);

                // Fallback verification: if any window is still behind DesktopOwner (e.g. transient anchor vanished
                // or sat in a restricted Win11 Z-band), lift ALL remaining ones atomically to HWND_TOP in ONE batch!
                List<FenceChromeForm> stillBehind = null;
                for (int i = 0; i < batchLift.Count; i++)
                {
                    var f = batchLift[i];
                    if (f.IsDisposed || !f.IsHandleCreated) continue;
                    if (IsWindowBehindDesktop(f.Handle, owner))
                    {
                        if (stillBehind == null) stillBehind = new List<FenceChromeForm>(batchLift.Count);
                        stillBehind.Add(f);
                    }
                }
                if (stillBehind != null && stillBehind.Count > 0)
                {
                    stillBehindCnt = stillBehind.Count;
                    BatchOrderWindowsAtomically(stillBehind, NativeMethods.HWND_TOP, swpFlags);
                }
            }
            finally
            {
                for (int i = 0; i < batchLift.Count; i++)
                    batchLift[i].SetApplyingZOrderAnchor(false);
            }

            // Re-verify any lifted card's interlayer backdrop if it slipped during Z-order repair.
            for (int i = 0; i < batchLift.Count; i++)
            {
                if (batchLift[i].EnsureBackdropVisibleAndOrdered())
                    bdTouch++;
            }

            if (IsWinDDiagActive)
            {
                double dur = t0 > 0 ? (_sessionClock.Elapsed.TotalMilliseconds - t0) : 0;
                RecordWinDDiag(string.Format(
                    "ENSURE src={0} lift={1}/{2} ownOk={3} (behind={4} aboveApp={5}{6} min={7} hid={8}) after={9} stillBehind={10} bdTouch={11} bdEmb={12}/{13} inter=0x{14:X} dur={15:F2}ms",
                    source, batchLift.Count, _forms.Count, ownOkCnt, behindCnt, aboveAppCnt,
                    firstBlocker != IntPtr.Zero ? "[" + DescribeWindowBrief(firstBlocker) + "]" : "",
                    minCnt, hidCnt, DescribeWindowBrief(after), stillBehindCnt, bdTouch, bdEmbCount, bdIconCount, _interlayerParent.ToInt64(), dur));
            }
        }

        internal void EnsureSiblingChromesAboveDesktop(IntPtr interactingHwnd)
        {
            if (_exiting || !DesktopReady || _fencesHiddenByUser || !_lastDesktopVisible || _forms == null || _forms.Count == 0)
                return;
            IntPtr owner = GetDesktopOwner();
            if (owner == IntPtr.Zero || !NativeMethods.IsWindow(owner))
                return;
            foreach (var form in _forms.Values)
            {
                if (form.IsDisposed || !form.IsHandleCreated || form.Handle == interactingHwnd || form.IsInteracting)
                    continue;
                if (IsWindowBehindDesktop(form.Handle, owner))
                    form.SendToDesktopBottom();
            }
        }

        private void OnDesktopWinEvent(
            IntPtr hWinEventHook,
            uint eventType,
            IntPtr hwnd,
            int idObject,
            int idChild,
            uint dwEventThread,
            uint dwmsEventTime)
        {
            if (hWinEventHook != _winEventHook && hWinEventHook != _createWinEventHook && hWinEventHook != _menuWinEventHook && hWinEventHook != _burstWinEventHook) return;
            if (eventType == NativeMethods.EVENT_SYSTEM_MENUEND)
            {
                _highlightedItem = null;
                if (_popupPress != null && _popupPress.Released) _popupPress.MenuEnded = true;
                else if (_desktopMenu.Command == DesktopMenuCommand.None) _desktopMenu.Cancel();
                return;
            }
            if (_desktopMenu.FenceId != null && _desktopMenu.Command == DesktopMenuCommand.None &&
                (eventType == 0x0006 || eventType == NativeMethods.EVENT_OBJECT_FOCUS || eventType == 0x8006))
                QueueMenuHighlightRead(); // MENUPOPUPSTART, FOCUS, SELECTION
            if (eventType < NativeMethods.EVENT_OBJECT_CREATE || !DesktopReady ||
                _isMutatingFence || _isEnforcing || _isAnimatingIcons || _isDrawingRegion || _forms.Count == 0)
                return;
            if ((NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON) & 0x8000) != 0)
                return;

            long nowMs = _sessionClock.ElapsedMilliseconds;
            bool inContextOrBurst = _desktopMenu.Command != DesktopMenuCommand.None
                || (!string.IsNullOrEmpty(_recentRightClickFenceId) && _recentRightClickMs >= 0 && (nowMs - _recentRightClickMs) <= 12000)
                || (!string.IsNullOrEmpty(_externalDropFenceId) && _externalDropMs >= 0 && (nowMs - _externalDropMs) <= 1800)
                || _recentContextPlacements.Count > 0
                || nowMs <= _burstUntilMs;

            // React within <1ms (sub-frame!) whenever SysListView32 inserts/reorders an item
            // or opens/focuses its inline rename Edit control!
            bool relevant = (hwnd == _controller.ListView &&
                             (eventType == NativeMethods.EVENT_OBJECT_CREATE || eventType == NativeMethods.EVENT_OBJECT_REORDER))
                         || (inContextOrBurst &&
                             (eventType == NativeMethods.EVENT_OBJECT_CREATE ||
                              eventType == NativeMethods.EVENT_OBJECT_SHOW ||
                              eventType == NativeMethods.EVENT_OBJECT_FOCUS ||
                              eventType == NativeMethods.EVENT_OBJECT_LOCATIONCHANGE));
            if (!relevant) return;

            _desktopDirty = true;
            _lastSnapshotRefreshMs = -10000;
            EnforceAllRules(true, true);
        }

        private FileSystemWatcher CreateDesktopDirWatcher(string dir)
        {
            try
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return null;
                var watcher = new FileSystemWatcher(dir)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                    EnableRaisingEvents = true
                };
                watcher.Created += OnDesktopFileChanged;
                watcher.Renamed += OnDesktopFileChanged;
                watcher.Deleted += OnDesktopFileChanged;
                return watcher;
            }
            catch { return null; }
        }

        private void InstallDesktopFileWatcher()
        {
            string userDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            _desktopWatcher = CreateDesktopDirWatcher(userDesktop);
            string commonDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
            if (!string.Equals(commonDesktop, userDesktop, StringComparison.OrdinalIgnoreCase))
                _commonDesktopWatcher = CreateDesktopDirWatcher(commonDesktop);
        }

        private void InstallWallpaperFileWatcher()
        {
            if (!_controller.IsOutOfProcessHost()) return;
            try
            {
                string themesDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    @"Microsoft\Windows\Themes");
                if (!Directory.Exists(themesDir)) return;
                var w = new FileSystemWatcher(themesDir)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.Size
                };
                w.Changed += OnThemesFileChanged;
                w.Created += OnThemesFileChanged;
                w.Renamed += OnThemesFileChanged;
                w.EnableRaisingEvents = true;
                _themesWatcher = w;
            }
            catch { }
        }

        internal static bool IsWallpaperThemeFileName(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return true;
            string name = Path.GetFileName(fileName);
            if (string.IsNullOrEmpty(name)) return true;
            if (name.StartsWith("Transcoded", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(name, "slideshow.ini", StringComparison.OrdinalIgnoreCase)) return true;
            string ext = Path.GetExtension(name);
            return string.Equals(ext, ".jpg", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(ext, ".jpeg", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(ext, ".bmp", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(ext, ".webp", StringComparison.OrdinalIgnoreCase);
        }

        private void OnThemesFileChanged(object sender, FileSystemEventArgs e)
        {
            if (_exiting || !IsWallpaperThemeFileName(e != null ? e.Name : null)) return;
            PostDesktopUpdate(() => ScheduleWallpaperCheck(false, 320));
        }

        private void ScheduleWallpaperCheck(bool forceRebuild, int delayMs = 320)
        {
            if (_exiting || !DesktopReady || !_controller.IsOutOfProcessHost() || _wallpaperDebounceTimer == null)
                return;
            if (forceRebuild) _wallpaperDebounceForceRebuild = true;
            _wallpaperDebounceTimer.Stop();
            _wallpaperDebounceTimer.Interval = Math.Max(80, delayMs);
            _wallpaperDebounceTimer.Start();
        }

        private void OnWallpaperDebounceTimerTick(object sender, EventArgs e)
        {
            if (_wallpaperDebounceTimer != null) _wallpaperDebounceTimer.Stop();
            bool force = _wallpaperDebounceForceRebuild;
            _wallpaperDebounceForceRebuild = false;
            if (_exiting || !DesktopReady || !_controller.IsOutOfProcessHost()) return;
            RunWallpaperCheckAsync(force);
        }

        private void RunWallpaperCheckAsync(bool forceRebuild)
        {
            if (_exiting || !DesktopReady || !_controller.IsOutOfProcessHost()) return;
            if (System.Threading.Interlocked.CompareExchange(ref _wallpaperCheckInFlight, 1, 0) != 0)
                return;

            WallpaperCalibrationContext preCapturedCalib = forceRebuild ? CaptureWallpaperCalibrationContext(Rectangle.Empty) : null;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                bool handedOff = false;
                try
                {
                    if (_exiting) return;
                    IntPtr wpWorker = NativeMethods.FindDesktopWallpaperWorker();
                    string fp = DesktopWallpaperCache.ComputeWallpaperStateFingerprint(wpWorker);
                    bool changed = forceRebuild || _wallpaperTracker.HasChanged(fp);
                    if (!changed) return;

                    if (preCapturedCalib != null)
                    {
                        ExecuteWallpaperRebuildOnPool(wpWorker, fp, preCapturedCalib);
                        return;
                    }

                    // Wallpaper genuinely changed! Grab a fresh excluded-rect calibration snapshot on UI thread,
                    // then run the atomic off-thread optical surface rebuild without blocking UI.
                    if (_uiInvoker != null && !_uiInvoker.IsDisposed && _uiInvoker.IsHandleCreated)
                    {
                        handedOff = true;
                        try
                        {
                            _uiInvoker.BeginInvoke((Action)(() =>
                            {
                                if (_exiting || !DesktopReady || !_controller.IsOutOfProcessHost())
                                {
                                    System.Threading.Interlocked.Exchange(ref _wallpaperCheckInFlight, 0);
                                    return;
                                }
                                WallpaperCalibrationContext calib = CaptureWallpaperCalibrationContext(Rectangle.Empty);
                                System.Threading.ThreadPool.QueueUserWorkItem(delegate
                                {
                                    try
                                    {
                                        if (_exiting) return;
                                        ExecuteWallpaperRebuildOnPool(NativeMethods.FindDesktopWallpaperWorker(), fp, calib);
                                    }
                                    catch { }
                                    finally
                                    {
                                        System.Threading.Interlocked.Exchange(ref _wallpaperCheckInFlight, 0);
                                    }
                                });
                            }));
                        }
                        catch
                        {
                            handedOff = false;
                        }
                    }
                }
                catch { }
                finally
                {
                    if (!handedOff)
                        System.Threading.Interlocked.Exchange(ref _wallpaperCheckInFlight, 0);
                }
            });
        }

        private void ExecuteWallpaperRebuildOnPool(IntPtr wpWorker, string fp, WallpaperCalibrationContext calib)
        {
            bool anyUncalibrated;
            bool rebuilt = DesktopWallpaperCache.RebuildOpticalSurfacesAtomically(wpWorker, calib, out anyUncalibrated);
            if (!rebuilt) return;

            if (!string.IsNullOrEmpty(fp))
                _wallpaperTracker.Commit(fp);

            PostDesktopUpdate(() =>
            {
                if (_exiting) return;
                _wallpaperCalibrationPending = anyUncalibrated;
                _wallpaperRecalibrateAttempts = 0;
                _wallpaperRecalibrateAtMs = anyUncalibrated ? (_sessionClock.ElapsedMilliseconds + 1600) : -1;
                RefreshAllOpticalVisuals();
            });
        }

        private void RunWallpaperRecalibrationAsync()
        {
            if (_exiting || !DesktopReady || !_controller.IsOutOfProcessHost()) return;
            if (System.Threading.Interlocked.CompareExchange(ref _wallpaperCheckInFlight, 1, 0) != 0)
                return;

            _wallpaperRecalibrateAtMs = -1;
            _wallpaperRecalibrateAttempts++;
            WallpaperCalibrationContext calib = CaptureWallpaperCalibrationContext(Rectangle.Empty);
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    if (_exiting) return;
                    IntPtr wpWorker = NativeMethods.FindDesktopWallpaperWorker();
                    bool calibratedAll;
                    bool swapped = DesktopWallpaperCache.TryRecalibrateOpticalSurfacesAtomically(wpWorker, calib, out calibratedAll);
                    PostDesktopUpdate(() =>
                    {
                        if (_exiting) return;
                        if (calibratedAll || _wallpaperRecalibrateAttempts >= 2)
                            _wallpaperCalibrationPending = false;
                        if (swapped)
                            RefreshAllOpticalVisuals();
                    });
                }
                catch { }
                finally
                {
                    System.Threading.Interlocked.Exchange(ref _wallpaperCheckInFlight, 0);
                }
            });
        }

        private void OnDesktopFileChanged(object sender, FileSystemEventArgs e)
        {
            try
            {
                if (_uiInvoker != null && !_uiInvoker.IsDisposed && _uiInvoker.IsHandleCreated)
                {
                    _uiInvoker.BeginInvoke((Action)(() =>
                    {
                        _controller.InvalidateIdentityCache();
                        _desktopDirty = true;
                        _lastSnapshotRefreshMs = -10000;
                        foreach (var form in _forms.Values) form.ClearDragPreWarm();
                        TriggerSubFrameBurstCheck();
                    }));
                }
            }
            catch { }
        }

        private void TriggerSubFrameBurstCheck()
        {
            if (!DesktopReady || _isMutatingFence || _isDrawingRegion || _forms.Count == 0) return;
            _desktopDirty = true;
            _burstUntilMs = _sessionClock.ElapsedMilliseconds + 450;
            SyncWatchTimerInterval(true);
            SyncBurstWinEventHook(true);
            if (!_burstWatchTimer.Enabled)
                _burstWatchTimer.Start();

            if (!_isEnforcing && !_isAnimatingIcons && (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON) & 0x8000) == 0)
                EnforceAllRules(true, true);
        }

        private void OnBurstWatchTimerTick(object sender, EventArgs e)
        {
            long nowMs = _sessionClock.ElapsedMilliseconds;
            if (nowMs > _burstUntilMs)
            {
                _burstWatchTimer.Stop();
                RestoreInsertionPreviewSnapIfIdle();
                if (_desktopMenu.FenceId == null && string.IsNullOrEmpty(_recentRightClickFenceId) &&
                    string.IsNullOrEmpty(_externalDropFenceId) && _recentContextPlacements.Count == 0)
                    SyncBurstWinEventHook(false);
                return;
            }
            if (_isMutatingFence || _isEnforcing || _isAnimatingIcons || _isDrawingRegion || _forms.Count == 0)
                return;
            if ((NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON) & 0x8000) != 0)
                return;

            EnforceAllRules(true, true);
        }

        internal bool CanCommitToCurrentDesktop()
        {
            return _attachedGeneration == _controller.HostGeneration && _controller.HasCurrentHandles();
        }

        internal bool DesktopReady
        {
            get { return !_exiting && !_rebindingDesktop && !_layoutPending &&
                _attachedGeneration == _controller.HostGeneration && _controller.HasCurrentHandles(); }
        }

        private void RefreshDesktopHostHandles(bool displayChanged)
        {
            if (_exiting) return;
            if (_rebindingDesktop || _isEnforcing || _forms.Values.Any(form => form.CompletingInteraction))
            {
                _deferredDisplayChange |= displayChanged;
                return;
            }
            displayChanged |= _deferredDisplayChange;
            _deferredDisplayChange = false;
            bool available = _controller.RefreshHandles();
            bool hostChanged = _attachedGeneration != _controller.HostGeneration;
            if (!available && !hostChanged) return;

            bool missingWindow = available && _forms.Values.Any(f =>
                f.IsDisposed || !f.IsHandleCreated || !NativeMethods.IsWindow(f.Handle) ||
                f.Backdrop.IsDisposed || !f.Backdrop.IsHandleCreated || !NativeMethods.IsWindow(f.Backdrop.Handle));
            bool interacting = _isMutatingFence || _forms.Values.Any(f => f.IsInteracting);
            bool layerChanged = false;
            bool recreateBackdrops = false;
            if (available && (hostChanged || displayChanged || (!interacting && _sessionClock.ElapsedMilliseconds >= _nextLayerCheckMs)))
            {
                IntPtr parent, after;
                bool allowSpawn = hostChanged || displayChanged;
                bool foundLayer = NativeMethods.FindDesktopInterlayerHost(out parent, out after, allowSpawn, false);
                bool existingValid = !hostChanged && !displayChanged &&
                    _interlayerParent != IntPtr.Zero &&
                    NativeMethods.IsWindow(_interlayerParent) &&
                    (_interlayerInsertAfter == NativeMethods.HWND_TOP ||
                     (NativeMethods.IsWindow(_interlayerInsertAfter) && NativeMethods.GetParent(_interlayerInsertAfter) == _interlayerParent));
                if (!foundLayer && existingValid && ++_interlayerMissCount < 3)
                {
                    // Guard against transient WorkerW replacement during Windows 11 Slideshow crossfades:
                    // keep the valid Progman/DefView interlayer intact instead of detaching & flashing backdrops!
                    parent = _interlayerParent;
                    after = _interlayerInsertAfter;
                }
                else if (!foundLayer && !allowSpawn && _controller.IsOutOfProcessHost() &&
                         _sessionClock.ElapsedMilliseconds >= _nextInterlayerSpawnRetryMs)
                {
                    // Windows 11 24H2/26H2 Modern Standby / lock-screen / wallpaper resets can tear down Progman's
                    // WorkerW while keeping the SAME Progman & DefView HWNDs (hostChanged==false).
                    // Never silently wipe _interlayerParent to IntPtr.Zero (which evicts icon backdrops to HWND_BOTTOM
                    // behind Progman!); send ONE rate-limited WM_SPAWN_WORKER (0x052C) to restore Raised Desktop!
                    _nextInterlayerSpawnRetryMs = _sessionClock.ElapsedMilliseconds + 4000;
                    foundLayer = NativeMethods.FindDesktopInterlayerHost(out parent, out after, true, false);
                    if (foundLayer)
                    {
                        _interlayerMissCount = 0;
                        recreateBackdrops = true;
                        OpenWinDDiagWindow("INTERLAYER_RESPAWN", true);
                        RecordWinDDiag(string.Format("RESPAWN_OK parent=0x{0:X} after=0x{1:X}", parent.ToInt64(), after.ToInt64()));
                    }
                    else if (existingValid)
                    {
                        parent = _interlayerParent;
                        after = _interlayerInsertAfter;
                    }
                }
                else if (foundLayer)
                {
                    _interlayerMissCount = 0;
                }
                layerChanged = parent != _interlayerParent || after != _interlayerInsertAfter;
                _interlayerParent = parent;
                _interlayerInsertAfter = after;
                _nextLayerCheckMs = _sessionClock.ElapsedMilliseconds + 2000;
                if (!hostChanged && !_layoutPending && _winEventHook == IntPtr.Zero) InstallDesktopWinEventHook();
                // Re-seat any visible icon-fence backdrop whose WorkerW slipped in front of it without touching Chrome.
                if (!layerChanged && !hostChanged && !displayChanged && _interlayerParent != IntPtr.Zero)
                {
                    if (recreateBackdrops)
                    {
                        foreach (var form in _forms.Values)
                            form.RecreateBackdropForInterlayer();
                    }
                    else
                    {
                        foreach (var form in _forms.Values)
                            form.EnsureBackdropVisibleAndOrdered();
                    }
                }
            }
            if (!hostChanged && !layerChanged && !displayChanged && !missingWindow && !_layoutPending) return;

            _rebindingDesktop = true;
            try
            {
                bool sameView = available && !hostChanged;
                FinishIconAnimationImmediately(sameView);
                foreach (var form in _forms.Values.ToList())
                {
                    form.ClearDragPreWarm();
                    form.SettleInteraction(sameView, false);
                }
                _burstWatchTimer.Stop();
                _burstUntilMs = -1;
                ResetDesktopInput();
                _recentContextPlacements.Clear();
                _inputSnapshot = new List<DesktopIconInfo>();
                _knownIconCells.Clear();
                _attachedGeneration = _controller.HostGeneration;
                if (hostChanged)
                {
                    _membership.ResetObservations();
                    UninstallDesktopWinEventHook();
                }
                if (!available)
                {
                    _layoutPending = false;
                    _interlayerParent = _interlayerInsertAfter = IntPtr.Zero;
                    CloseFenceForms();
                    return;
                }
                long swStartMs = displayChanged ? _sessionClock.ElapsedMilliseconds : 0;
                var icons = _controller.GetAllIcons();
                if (!_controller.SnapshotComplete)
                {
                    _layoutPending = true;
                    CloseFenceForms();
                    return;
                }
                bool rebuild = hostChanged || missingWindow || _layoutPending;
                _layoutPending = false;
                var metrics = _controller.GetGridMetrics(icons);
                _lastGridMetrics = metrics;
                _inputSnapshot = icons;
                _lastItemCount = icons.Count;
                bool restoredByProfile = false;
                if (_needsInitialFence)
                {
                    CreateDefaultInitialFence(metrics, icons);
                    _needsInitialFence = false;
                    DisplayProfileManager.CaptureCurrentProfile(Config, MonitorGrid.GetAreas(metrics), icons, metrics, true);
                    _lastAppliedProfileKey = Config.ActiveProfileKey;
                    SaveConfig();
                    UpdateTrayStates();
                }
                else
                {
                    restoredByProfile = ApplyDisplayProfileOnHostRefresh(icons, metrics, displayChanged, rebuild, recreateBackdrops);
                }
                if (displayChanged)
                {
                    long swDur = _sessionClock.ElapsedMilliseconds - swStartMs;
                    OpenWinDDiagWindow("DISPLAY_SWITCH", true);
                    RecordWinDDiag(string.Format("DISPLAY_SWITCH dur={0}ms icons={1} cell={2}x{3} prof={4}",
                        swDur, icons.Count, metrics.CellWidth, metrics.CellHeight, _lastAppliedProfileKey ?? "?"));
                }
                if (_winEventHook == IntPtr.Zero) InstallDesktopWinEventHook();
                if (restoredByProfile) return;
            }
            finally { _rebindingDesktop = false; }
            InitializeKnownIconsAndEnforce();
        }

        private bool ApplyDisplayProfileOnHostRefresh(
            List<DesktopIconInfo> icons,
            DesktopGridMetrics metrics,
            bool displayChanged,
            bool rebuild,
            bool recreateBackdrops = false)
        {
            Rectangle[] areas = MonitorGrid.GetAreas(metrics);
            float dpi = Config.Fences.Count > 0
                ? MonitorGrid.GetDpiScaleForCell(Config.Fences[0].OuterCol, Config.Fences[0].OuterRow, metrics)
                : NativeMethods.GetWindowDpiScale(IntPtr.Zero);

            bool hasSavedProfiles = Config.DisplayProfiles != null && Config.DisplayProfiles.Count > 0;
            bool shouldRestoreIcons = false;
            DisplayProfile activeProfile = null;

            bool createdNewProfile = false;
            int prevParkedCount = DisplayProfileManager.GetParkedFences(Config.Fences).Count;
            if (!hasSavedProfiles)
            {
                // First run after upgrading from v1.0.x: keep current desktop layout untouched and capture it as baseline profile.
                ResolveExistingOverlaps(metrics);
                DisplayProfileManager.CaptureCurrentProfile(Config, areas, icons, metrics, true);
                _lastAppliedProfileKey = Config.ActiveProfileKey;
                SaveConfig();
            }
            else
            {
                activeProfile = DisplayProfileManager.SwitchOrAdaptProfile(Config, areas, metrics, dpi, out createdNewProfile);
                if (activeProfile != null)
                {
                    bool topologyChanged = displayChanged ||
                        !string.Equals(activeProfile.Key, _lastAppliedProfileKey, StringComparison.OrdinalIgnoreCase);
                    _lastAppliedProfileKey = activeProfile.Key;
                    shouldRestoreIcons = topologyChanged;
                    SaveConfig();
                }
                else
                {
                    ResolveExistingOverlaps(metrics);
                }
            }

            if (rebuild)
                RebuildAllForms(metrics);
            else
                SyncFormsWithActiveFences(metrics, displayChanged || recreateBackdrops);

            int curParkedCount = DisplayProfileManager.GetParkedFences(Config.Fences).Count;
            if (curParkedCount != prevParkedCount)
                RefreshTrayVisuals();
            else
                UpdateTrayStates();

            if (curParkedCount > 0 && (createdNewProfile || displayChanged) && _trayIcon != null && !_exiting)
            {
                try
                {
                    _trayIcon.ShowBalloonTip(
                        5500,
                        "已自动适配当前屏幕布局",
                        string.Format("当前屏幕空间有限，已自动紧凑排布，并将 {0} 个暂放不下的卡片无损收纳至托盘「已暂存卡片」菜单；切回大屏后将自动完整恢复。", curParkedCount),
                        ToolTipIcon.Info);
                }
                catch { }
            }

            if (shouldRestoreIcons && activeProfile != null && !metrics.AutoArrangeEnabled)
            {
                RestoreIconsForProfileAtomic(activeProfile, icons, areas, metrics, true);
                return true;
            }
            return false;
        }

        internal void RestoreIconsForProfileAtomic(
            DisplayProfile profile,
            List<DesktopIconInfo> icons,
            Rectangle[] areas,
            DesktopGridMetrics metrics,
            bool armGuard)
        {
            Dictionary<string, Point> targetCells;
            var moves = DisplayProfileManager.PlanIconRestoration(Config, profile, icons, areas, metrics, out targetCells);

            if (moves.Count > 0 && CanCommitToCurrentDesktop())
            {
                var knownLivePositions = new Dictionary<string, Point>(icons.Count, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < icons.Count; i++)
                {
                    if (!string.IsNullOrEmpty(icons[i].Identity))
                        knownLivePositions[icons[i].Identity] = icons[i].ClientPosition;
                }
                _controller.SetListViewRedraw(false);
                try
                {
                    if (metrics.SnapToGridEnabled)
                        _controller.SuspendSnapToGrid();
                    _controller.MoveIconsBatch(moves, metrics, null, knownLivePositions, true);
                    _controller.RestoreSnapToGrid();
                }
                finally
                {
                    _controller.SetListViewRedraw(true);
                }
                _controller.FlushDesktopPaint();
            }

            _knownIconCells.Clear();
            foreach (var kv in targetCells)
                _knownIconCells[kv.Key] = kv.Value;
            SyncAllFenceAdaptiveBounds(metrics, false);

            // Fast O(N) position-only snapshot update (~2-3ms, zero COM / zero CreateFile);
            // falls back to full GetAllIcons only if the desktop item count changed mid-switch.
            if (moves.Count == 0 || _controller.RefreshSnapshotPositionsInPlace(icons))
            {
                _inputSnapshot = icons;
                _lastItemCount = icons.Count;
            }
            else
            {
                var postIcons = _controller.GetAllIcons(false);
                if (_controller.SnapshotComplete)
                {
                    _inputSnapshot = postIcons;
                    _lastItemCount = postIcons.Count;
                }
                else
                {
                    _inputSnapshot = icons;
                    _lastItemCount = icons.Count;
                }
            }
            _lastGridMetrics = metrics;
            _lastRawItemSpacing = _controller.GetRawItemSpacing();
            _lastSnapshotRefreshMs = _sessionClock != null ? _sessionClock.ElapsedMilliseconds : 0;
            _lastFullScanMs = _lastSnapshotRefreshMs;
            _desktopDirty = false;

            if (armGuard && _sessionClock != null && targetCells.Count > 0)
            {
                _expectedSwitchCells = new Dictionary<string, Point>(targetCells, StringComparer.OrdinalIgnoreCase);
                _postSwitchGuardUntilMs = _sessionClock.ElapsedMilliseconds + 2500;
            }

            if (SyncActiveProfileFromFinalCells(_inputSnapshot, targetCells, metrics, false) && !_exiting)
                SaveConfig();
        }

        private void ScheduleDebouncedDisplaySwitch()
        {
            if (_exiting || _displayChangeTimer == null) return;
            long nowMs = _sessionClock != null ? _sessionClock.ElapsedMilliseconds : 0;
            if (!_displaySwitchPending || _displaySwitchFirstQueuedMs < 0)
                _displaySwitchFirstQueuedMs = nowMs;
            _displaySwitchPending = true;
            // Responsive 350ms settle debounce with a 900ms max-wait ceiling so bursty multi-monitor
            // connect broadcasts never starve desktop re-layout for several seconds!
            long elapsed = nowMs - _displaySwitchFirstQueuedMs;
            int nextDelay = elapsed >= 900 ? 60 : Math.Max(120, Math.Min(350, (int)(900 - elapsed)));
            _displayChangeTimer.Stop();
            _displayChangeTimer.Interval = nextDelay;
            _displayChangeTimer.Start();
        }

        private void OnDisplayChangeTimerTick(object sender, EventArgs e)
        {
            if (_displayChangeTimer != null) _displayChangeTimer.Stop();
            _displaySwitchPending = false;
            _displaySwitchFirstQueuedMs = -1;
            if (_exiting) return;
            RefreshDesktopHostHandles(true);
        }

        public void ReapplyCurrentDisplayProfile()
        {
            if (!PrepareFenceInteraction()) return;
            var icons = _controller.GetAllIcons(false);
            if (!_controller.SnapshotComplete) return;
            var metrics = _controller.GetGridMetrics(icons);
            if (metrics.AutoArrangeEnabled)
            {
                if (_trayIcon != null)
                {
                    try
                    {
                        _trayIcon.ShowBalloonTip(
                            4500,
                            "请先关闭桌面「自动排列图标」",
                            "当前 Windows 桌面开启了自动排列图标，无法自由定位分区图标。请在桌面空白处右键 → 查看 → 取消勾选「自动排列图标」后重试。",
                            ToolTipIcon.Info);
                    }
                    catch { }
                }
                return;
            }
            Rectangle[] areas = MonitorGrid.GetAreas(metrics);
            float dpi = Config.Fences.Count > 0
                ? MonitorGrid.GetDpiScaleForCell(Config.Fences[0].OuterCol, Config.Fences[0].OuterRow, metrics)
                : NativeMethods.GetWindowDpiScale(IntPtr.Zero);
            bool createdNew;
            var profile = DisplayProfileManager.SwitchOrAdaptProfile(Config, areas, metrics, dpi, out createdNew);
            if (profile == null) return;
            _lastAppliedProfileKey = profile.Key;
            SyncFormsWithActiveFences(metrics);
            RestoreIconsForProfileAtomic(profile, icons, areas, metrics, true);
            RefreshTrayVisuals();
            SaveConfig();
        }

        public void CompactRelayoutCurrentScreen()
        {
            if (!PrepareFenceInteraction()) return;
            var icons = _controller.GetAllIcons(false);
            if (!_controller.SnapshotComplete) return;
            var metrics = _controller.GetGridMetrics(icons);
            Rectangle[] areas = MonitorGrid.GetAreas(metrics);
            if (areas.Length == 0) return;
            float dpi = NativeMethods.GetWindowDpiScale(IntPtr.Zero);
            int parked = DisplayProfileManager.CompactRepackFences(Config, areas, metrics, dpi);
            SyncFormsWithActiveFences(metrics);
            DisplayProfileManager.CaptureCurrentProfile(Config, areas, icons, metrics, true);
            _lastAppliedProfileKey = Config.ActiveProfileKey;
            DisplayProfile activeProf = null;
            if (!string.IsNullOrEmpty(Config.ActiveProfileKey) && Config.DisplayProfiles != null)
                Config.DisplayProfiles.TryGetValue(Config.ActiveProfileKey, out activeProf);
            if (activeProf != null && !metrics.AutoArrangeEnabled)
                RestoreIconsForProfileAtomic(activeProf, icons, areas, metrics, true);
            RefreshTrayVisuals();
            SaveConfig();
            if (_trayIcon != null && !_exiting)
            {
                string msg = parked > 0
                    ? string.Format("已紧凑排布当前屏幕卡片，仍有 {0} 个卡片因屏幕空间不足暂存于托盘菜单。", parked)
                    : "已将全部卡片紧凑整齐地排布到当前屏幕，无重叠冲突。";
                try { _trayIcon.ShowBalloonTip(4000, "紧凑整理完成", msg, ToolTipIcon.Info); } catch { }
            }
        }

        public bool RestoreParkedFence(string fenceId)
        {
            if (string.IsNullOrEmpty(fenceId) || Config == null) return false;
            var target = Config.Fences.FirstOrDefault(f => string.Equals(f.Id, fenceId, StringComparison.Ordinal));
            if (target == null || !target.IsParkedOnCurrentDisplay) return false;
            if (!PrepareFenceInteraction()) return false;

            var icons = _controller.GetAllIcons(false);
            if (!_controller.SnapshotComplete) return false;
            var metrics = _controller.GetGridMetrics(icons);
            Rectangle[] areas = MonitorGrid.GetAreas(metrics);
            if (areas.Length == 0) return false;
            float dpi = NativeMethods.GetWindowDpiScale(IntPtr.Zero);

            bool restored = TryPlaceParkedFenceIntoCurrentAreas(Config, target, areas, metrics, dpi);
            if (!restored) return false;

            SyncFormsWithActiveFences(metrics);
            DisplayProfileManager.CaptureCurrentProfile(Config, areas, icons, metrics, true);
            _lastAppliedProfileKey = Config.ActiveProfileKey;
            DisplayProfile activeProf = null;
            if (!string.IsNullOrEmpty(Config.ActiveProfileKey) && Config.DisplayProfiles != null)
                Config.DisplayProfiles.TryGetValue(Config.ActiveProfileKey, out activeProf);
            if (activeProf != null && !metrics.AutoArrangeEnabled)
                RestoreIconsForProfileAtomic(activeProf, icons, areas, metrics, true);
            RefreshTrayVisuals();
            SaveConfig();
            return true;
        }

        internal static bool TryPlaceParkedFenceIntoCurrentAreas(
            AppConfig config,
            FenceConfig target,
            Rectangle[] areas,
            DesktopGridMetrics metrics,
            float dpi)
        {
            if (config == null || target == null || areas == null || areas.Length == 0) return false;
            var activeOthers = config.Fences.Where(f => f != null && f != target && !f.IsParkedOnCurrentDisplay).ToList();
            Rectangle primaryFb = MonitorGrid.FenceOuterBounds(areas[0], areas);
            Size effMin = target.IsWidgetCard
                ? CardKinds.GetEffectiveMinGridSize(target.CardKind, metrics, dpi, true, true)
                : new Size(target.MinOuterCols, target.MinOuterRows);
            int maxW = Math.Max(3, areas.Max(a => MonitorGrid.FenceOuterBounds(a, areas).Width));
            int maxH = Math.Max(3, areas.Max(a => MonitorGrid.FenceOuterBounds(a, areas).Height));
            int tryW = Math.Max(3, Math.Min(maxW, Math.Max(effMin.Width, target.OuterCols)));
            int tryH = Math.Max(3, Math.Min(maxH, Math.Max(effMin.Height, target.OuterRows)));
            int minW = Math.Min(maxW, Math.Max(3, effMin.Width));
            int minH = Math.Min(maxH, Math.Max(3, effMin.Height));

            Func<List<FenceConfig>, Rectangle> findSpot = (existing) =>
            {
                bool ok;
                Point org = FindNearestNonOverlappingOrigin(existing, target.Id, primaryFb.Left, primaryFb.Top,
                    tryW, tryH, primaryFb.Left, primaryFb.Top, areas, metrics, dpi, out ok);
                if (ok) return new Rectangle(org.X, org.Y, tryW, tryH);
                org = FindNearestNonOverlappingOrigin(existing, target.Id, primaryFb.Left, primaryFb.Top,
                    minW, minH, primaryFb.Left, primaryFb.Top, areas, metrics, dpi, out ok);
                if (ok) return new Rectangle(org.X, org.Y, minW, minH);
                return Rectangle.Empty;
            };

            Rectangle spot = findSpot(activeOthers);
            // If current small screen is 100% full, gracefully park lowest-priority active card(s) to swap in requested card
            if (spot.IsEmpty && activeOthers.Count > 0)
            {
                var swapCandidates = activeOthers
                    .OrderBy(f => (!f.IsWidgetCard && f.MemberIconIds.Count == 0) ? 0 : (f.IsWidgetCard ? 1 : 2))
                    .ThenBy(f => f.MemberIconIds.Count)
                    .ToList();
                var remaining = new List<FenceConfig>(activeOthers);
                foreach (var victim in swapCandidates)
                {
                    victim.IsParkedOnCurrentDisplay = true;
                    remaining.Remove(victim);
                    spot = findSpot(remaining);
                    if (!spot.IsEmpty) break;
                }
            }

            if (spot.IsEmpty) return false;
            target.OuterCol = spot.X;
            target.OuterRow = spot.Y;
            target.OuterCols = spot.Width;
            target.OuterRows = spot.Height;
            target.IsParkedOnCurrentDisplay = false;
            return true;
        }

        internal void RequestDeleteFenceFromUi(string fenceId)
        {
            var fc = Config != null ? Config.Fences.FirstOrDefault(f => string.Equals(f.Id, fenceId, StringComparison.Ordinal)) : null;
            if (fc == null) return;
            // Todo/Calendar/Countdown/Clock data is automatically persisted in unified WidgetStore -> remove directly without nagging!
            // Sticky Notes are bound directly to their individual card -> confirm ONLY if the user wrote content!
            if (string.Equals(CardKinds.Normalize(fc.CardKind), CardKinds.Note, StringComparison.OrdinalIgnoreCase))
            {
                string txt = fc.WidgetData != null ? (fc.WidgetData.NoteText ?? "").Trim() : "";
                if (!string.IsNullOrEmpty(txt) && !WidgetCardData.IsLegacyStarterNoteText(txt))
                {
                    string cardTitle = string.IsNullOrWhiteSpace(fc.Title) ? CardKinds.GetDefaultTitle(fc.CardKind) : fc.Title;
                    Rectangle? anchorRect = null;
                    float dpi = NativeMethods.GetWindowDpiScale(IntPtr.Zero);
                    IWin32Window dialogOwner = null;
                    if (_settingsForm != null && !_settingsForm.IsDisposed && _settingsForm.Visible)
                    {
                        dialogOwner = _settingsForm;
                        anchorRect = _settingsForm.Bounds;
                        dpi = NativeMethods.GetWindowDpiScale(_settingsForm.Handle);
                    }
                    else
                    {
                        FenceChromeForm noteForm;
                        if (_forms != null && _forms.TryGetValue(fenceId, out noteForm) && noteForm != null && !noteForm.IsDisposed && noteForm.IsHandleCreated)
                        {
                            anchorRect = noteForm.Bounds;
                            dpi = noteForm.DpiScale;
                        }
                    }

                    bool confirmed = FluentWidgetDialogs.ShowConfirmDialog(
                        dialogOwner,
                        anchorRect,
                        GetGlobalAccentColor(),
                        dpi,
                        "移除便签卡片",
                        string.Format("「{0}」为独立便签卡片，移除后其中的文字内容将被永久清除，无法恢复。", cardTitle),
                        "确认移除",
                        "取消",
                        true,
                        CardKinds.Note,
                        txt);
                    if (!confirmed) return;
                }
            }
            DeleteFence(fenceId);
        }

        private static void OpenConfigFolder()
        {
            try
            {
                string path = AppConfig.GetConfigPath();
                if (File.Exists(path))
                    Process.Start("explorer.exe", "/select,\"" + path + "\"");
                else
                    Process.Start("explorer.exe", "\"" + Path.GetDirectoryName(path) + "\"");
            }
            catch { }
        }

        private bool SyncActiveProfileFromFinalCells(
            IEnumerable<DesktopIconInfo> icons,
            Dictionary<string, Point> finalCells,
            DesktopGridMetrics metrics,
            bool markUserEdited)
        {
            if (Config == null || _displaySwitchPending || metrics.CellWidth <= 0 || metrics.CellHeight <= 0)
                return false;
            Rectangle[] areas = MonitorGrid.GetAreas(metrics);
            if (areas.Length == 0) return false;
            // Construct lightweight projected icon list using post-move finalCells so animated/moved icons record final targets
            List<DesktopIconInfo> projected = null;
            if (icons != null && finalCells != null)
            {
                projected = new List<DesktopIconInfo>();
                foreach (var ic in icons)
                {
                    var copy = ic;
                    Point dst;
                    if (!string.IsNullOrEmpty(ic.Identity) && finalCells.TryGetValue(ic.Identity, out dst))
                    {
                        int curCol = ic.GridCol(metrics);
                        int curRow = ic.GridRow(metrics);
                        int dx = (dst.X - curCol) * metrics.CellWidth;
                        int dy = (dst.Y - curRow) * metrics.CellHeight;
                        if (dx != 0 || dy != 0)
                        {
                            copy.ClientPosition.Offset(dx, dy);
                            copy.ScreenBounds.Offset(dx, dy);
                            copy.IconBounds.Offset(dx, dy);
                            copy.LabelBounds.Offset(dx, dy);
                        }
                    }
                    projected.Add(copy);
                }
            }
            bool changed = DisplayProfileManager.CaptureCurrentProfile(Config, areas, projected ?? icons, metrics, markUserEdited);
            if (!string.IsNullOrEmpty(Config.ActiveProfileKey))
                _lastAppliedProfileKey = Config.ActiveProfileKey;
            UpdateTrayStates();
            return changed;
        }

        private void ClearPostSwitchGuard()
        {
            _expectedSwitchCells = null;
            _postSwitchGuardUntilMs = -1;
        }

        internal bool PrepareFenceInteraction()
        {
            if (!DesktopReady || _forms.Values.Any(form => form.CompletingInteraction)) return false;
            foreach (var form in _forms.Values.ToList())
                form.SettleInteraction(true, true);
            // A nested input message during a Shell call must not replace the in-flight drop.
            return DesktopReady && !_isMutatingFence;
        }

        public void GetInterlayerHost(out IntPtr parentHwnd, out IntPtr insertAfterHwnd)
        {
            parentHwnd = _interlayerParent;
            insertAfterHwnd = _interlayerInsertAfter;
        }

        internal bool HasDisplayTopologyChanged()
        {
            if (_lastGridMetrics.CellWidth <= 0 || string.IsNullOrEmpty(_lastAppliedProfileKey))
                return false;
            var curAreas = MonitorGrid.GetAreas(_lastGridMetrics);
            var matched = DisplayProfileManager.FindMatchingProfile(Config, curAreas);
            return matched == null || !string.Equals(matched.Key, _lastAppliedProfileKey, StringComparison.OrdinalIgnoreCase);
        }

        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            _wallpaperTracker.Reset();
            // Clear decoded source bitmaps only (keep live OpticalSurfaces intact until atomic off-thread swap
            // completes, preventing fallback-color flash across all fence backdrops during display updates!).
            DesktopWallpaperCache.ClearDecodedCachesOnly();
            PostDesktopUpdate(() =>
            {
                ScheduleDebouncedDisplaySwitch();
                ScheduleWallpaperCheck(true, 850);
            });
        }

        private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category == UserPreferenceCategory.Desktop)
            {
                PostDesktopUpdate(() =>
                {
                    ScheduleWallpaperCheck(true, 260);
                    // Windows 11 Wallpaper Slideshow fires UserPreferenceCategory.Desktop on EVERY rotation:
                    // only trigger a display-profile rebind if monitor/work-area topology actually changed
                    // and no display switch is already pending!
                    if (!_displaySwitchPending && HasDisplayTopologyChanged())
                        ScheduleDebouncedDisplaySwitch();
                });
            }
            else if (e.Category == UserPreferenceCategory.General || e.Category == UserPreferenceCategory.Color)
            {
                PostDesktopUpdate(() =>
                {
                    RefreshTrayVisuals();
                    foreach (var form in _forms.Values) form.RefreshVisuals();
                    RefreshSettingsWindowIfOpen();
                    ScheduleWallpaperCheck(false, 320);
                });
            }
        }

        private void RefreshAllOpticalVisuals()
        {
            if (_exiting || _forms == null) return;
            if (IsWinDDiagActive)
                RecordWinDDiag("OPTICAL_REFRESH forms=" + _forms.Count);
            foreach (var form in _forms.Values)
            {
                if (form == null || form.IsDisposed || !form.IsHandleCreated) continue;
                form.ClearDragPreWarm();
                if (!form.IsInteracting)
                    form.RefreshVisuals();
            }
            RefreshSettingsWindowIfOpen();
        }

        internal LiquidGlassOpticalEngine.OpticalSurface GetOpticalWallpaperSurface(Rectangle cardScreenRect)
        {
            if (!DesktopReady || _controller == null || !_controller.IsOutOfProcessHost()) return null;
            bool isCached;
            var surface = LiquidGlassOpticalEngine.TryGetCachedSurfaceForRect(cardScreenRect, out isCached);
            if (isCached) return surface;
            // Never block UI thread decoding/blurring wallpaper: build once off-thread & repaint when ready!
            LiquidGlassOpticalEngine.EnsureSurfaceAsync(
                cardScreenRect,
                NativeMethods.FindDesktopWallpaperWorker(),
                CaptureWallpaperCalibrationContext(cardScreenRect),
                () => PostDesktopUpdate(RefreshAllOpticalVisuals));
            return null;
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (_exiting || e == null) return;
            if (e.Reason == SessionSwitchReason.SessionUnlock ||
                e.Reason == SessionSwitchReason.ConsoleConnect ||
                e.Reason == SessionSwitchReason.RemoteConnect)
            {
                string reason = "session_" + e.Reason.ToString();
                PostDesktopUpdate(() => ScheduleInterlayerRecovery(reason));
            }
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (_exiting || e == null) return;
            if (e.Mode == PowerModes.Resume)
            {
                PostDesktopUpdate(() => ScheduleInterlayerRecovery("power_resume"));
            }
        }

        internal void ScheduleInterlayerRecovery(string reason)
        {
            if (_exiting || _interlayerRecoveryTimer == null) return;
            _pendingInterlayerRecoveryReason = string.IsNullOrEmpty(reason) ? "wake" : reason;
            _interlayerRecoveryVerifyPass = false;
            _interlayerRecoveryTimer.Stop();
            _interlayerRecoveryTimer.Interval = 450;
            _interlayerRecoveryTimer.Start();
        }

        private void OnInterlayerRecoveryTimerTick(object sender, EventArgs e)
        {
            if (_interlayerRecoveryTimer != null)
                _interlayerRecoveryTimer.Stop();
            if (_exiting) return;
            string reason = _pendingInterlayerRecoveryReason ?? "wake";
            bool isVerify = _interlayerRecoveryVerifyPass;
            if (!isVerify)
            {
                if (_rebindingDesktop || _isEnforcing || _isMutatingFence ||
                    _forms.Values.Any(f => f != null && !f.IsDisposed && f.IsInteracting))
                {
                    if (_interlayerRecoveryTimer != null)
                    {
                        _interlayerRecoveryTimer.Interval = 400;
                        _interlayerRecoveryTimer.Start();
                    }
                    return;
                }
                ExecuteInterlayerRecovery(reason, true);
                if (!_exiting && _interlayerRecoveryTimer != null)
                {
                    _interlayerRecoveryVerifyPass = true;
                    _interlayerRecoveryTimer.Interval = 2000;
                    _interlayerRecoveryTimer.Start();
                }
            }
            else
            {
                _interlayerRecoveryVerifyPass = false;
                if (_rebindingDesktop || _isEnforcing || _isMutatingFence ||
                    _forms.Values.Any(f => f != null && !f.IsDisposed && f.IsInteracting))
                {
                    return;
                }
                ExecuteInterlayerRecovery(reason + "_verify", false);
            }
        }

        /// <summary>
        /// Recovers the Windows 11 Raised Desktop interlayer (Progman -> SHELLDLL_DefView -> Backdrops -> WorkerW)
        /// after Modern Standby, S3 sleep, lock-screen unlock, display wake, or DWM/Explorer composition resets.
        /// When <paramref name="forceRecreate"/> is true, guarantees Progman is in Raised Desktop mode (0x052C)
        /// and replaces each icon fence's FenceBackdropForm with a fresh HWND so DWM creates a new child sprite.
        /// When false (verification pass), only intervenes if any backdrop or WorkerW anomaly is detected.
        /// </summary>
        internal int ExecuteInterlayerRecovery(string reason, bool forceRecreate)
        {
            if (_exiting || _controller == null || _forms == null) return 0;
            if (_controller.IsOutOfProcessHost())
            {
                bool avail = _controller.RefreshHandles();
                if (!avail || _attachedGeneration != _controller.HostGeneration)
                {
                    RefreshDesktopHostHandles(false);
                    return 0;
                }
            }
            if (!DesktopReady) return 0;

            bool needRecreate = forceRecreate;
            if (_controller.IsOutOfProcessHost())
            {
                IntPtr parent, after;
                bool found = NativeMethods.FindDesktopInterlayerHost(out parent, out after, true, forceRecreate);
                if (!found && !forceRecreate)
                {
                    found = NativeMethods.FindDesktopInterlayerHost(out parent, out after, true, true);
                    if (found) needRecreate = true;
                }
                if (found)
                {
                    if (parent != _interlayerParent || after != _interlayerInsertAfter)
                        needRecreate = true;
                    _interlayerParent = parent;
                    _interlayerInsertAfter = after;
                    _interlayerMissCount = 0;
                }
                else
                {
                    needRecreate = false;
                }
            }

            if (!needRecreate && _lastDesktopVisible && !_fencesHiddenByUser)
            {
                foreach (var form in _forms.Values)
                {
                    if (form == null || form.IsDisposed || !form.IsHandleCreated || form.Config == null ||
                        form.Config.IsWidgetCard || form.Config.EffectiveOpacityPercent <= 0 || form.IsInteracting)
                        continue;
                    if (form.Backdrop == null || form.Backdrop.IsDisposed || !form.Backdrop.IsHandleCreated ||
                        !form.Backdrop.IsLayeredStateHealthy() || !form.Backdrop.IsEmbeddedInInterlayer ||
                        !NativeMethods.IsWindowVisible(form.Backdrop.Handle))
                    {
                        needRecreate = true;
                        break;
                    }
                }
            }

            int recreated = 0;
            int iconTotal = 0;
            if (needRecreate)
            {
                foreach (var form in _forms.Values)
                {
                    if (form == null || form.IsDisposed || !form.IsHandleCreated || form.Config == null || form.Config.IsWidgetCard)
                        continue;
                    iconTotal++;
                    if (form.RecreateBackdropForInterlayer())
                        recreated++;
                }
                OpenWinDDiagWindow("INTERLAYER_RECOVER:" + reason, true);
                RecordWinDDiag(string.Format("RECOVER reason={0} force={1} parent=0x{2:X} after=0x{3:X} rebuilt={4}/{5}",
                    reason, forceRecreate ? 1 : 0, _interlayerParent.ToInt64(), _interlayerInsertAfter.ToInt64(), recreated, iconTotal));
            }

            if (_lastDesktopVisible && !_fencesHiddenByUser)
                EnsureChromeAboveDesktop(false, "recover:" + reason);

            return recreated;
        }

        private void OnSessionEnding(object sender, SessionEndingEventArgs e)
        {
            SettleBeforeExit();
            if (!_needsInitialFence) SaveConfig();
        }

        private void PostDesktopUpdate(Action update)
        {
            try
            {
                if (!_exiting && _uiInvoker.IsHandleCreated)
                    _uiInvoker.BeginInvoke((Action)(() => { if (!_exiting) update(); }));
            }
            catch (InvalidOperationException) { } // Shutdown can dispose the invoker between the check and post.
        }

        public IntPtr GetDesktopOwner()
        {
            return _controller.HasCurrentHandles() ? _controller.DesktopOwner : IntPtr.Zero;
        }

        public string GetGlobalThemeId()
        {
            if (Config != null)
            {
                if (FenceTheme.IsValidThemeId(Config.GlobalThemeId))
                    return FenceTheme.NormalizeThemeId(Config.GlobalThemeId);
                if (Config.Fences != null && Config.Fences.Count > 0 &&
                    FenceTheme.IsValidThemeId(Config.Fences[0].ThemeId))
                    return FenceTheme.NormalizeThemeId(Config.Fences[0].ThemeId);
            }
            return "liquid_clear";
        }

        public string GetGlobalAccentSetting()
        {
            if (Config != null)
            {
                if (Config.GlobalAccentColorHex != null)
                    return FenceTheme.NormalizeAccentSetting(Config.GlobalAccentColorHex);
                if (Config.Fences != null)
                {
                    foreach (var fc in Config.Fences)
                    {
                        string norm = FenceTheme.NormalizeAccentSetting(fc.AccentColorHex);
                        if (!string.IsNullOrEmpty(norm)) return norm;
                    }
                }
            }
            return "";
        }

        public Color GetGlobalAccentColor()
        {
            return FenceTheme.ResolveAccentColor(GetGlobalThemeId(), GetGlobalAccentSetting());
        }

        public int GetGlobalOpacityPercent(FenceConfig referenceCard = null)
        {
            if (Config != null && Config.GlobalOpacityPercent.HasValue)
                return Math.Max(0, Math.Min(100, Config.GlobalOpacityPercent.Value));
            if (referenceCard != null)
                return referenceCard.EffectiveOpacityPercent;
            if (Config != null && Config.Fences != null && Config.Fences.Count > 0)
                return Config.Fences[0].EffectiveOpacityPercent;
            return 100 - FenceTheme.GetRecommendedTransparencyPercent(GetGlobalThemeId());
        }

        /// <summary>
        /// User-facing Transparency percentage (0% = completely opaque/solid, 100% = completely transparent).
        /// Backed by backward-compatible internal OpacityPercent = 100 - TransparencyPercent.
        /// </summary>
        public int GetGlobalTransparencyPercent(FenceConfig referenceCard = null)
        {
            return 100 - GetGlobalOpacityPercent(referenceCard);
        }

        internal void ApplyGlobalAppearanceToNewCard(FenceConfig fc)
        {
            if (fc == null) return;
            fc.ThemeId = GetGlobalThemeId();
            fc.AccentColorHex = GetGlobalAccentSetting();
            fc.SetOpacityPercent(GetGlobalOpacityPercent());
        }

        public void ApplyThemeToAll(string themeId)
        {
            string norm = FenceTheme.NormalizeThemeId(themeId);
            bool autoSync = Config == null || Config.AutoSyncStyleTransparency;
            int recTransp = FenceTheme.GetRecommendedTransparencyPercent(norm);
            int recOpacity = Math.Max(0, Math.Min(100, 100 - recTransp));
            Config.GlobalThemeId = norm;
            if (autoSync)
                Config.GlobalOpacityPercent = recOpacity;
            if (Config.Fences != null)
            {
                foreach (var fc in Config.Fences)
                {
                    fc.ThemeId = norm;
                    if (autoSync)
                        fc.SetOpacityPercent(recOpacity);
                }
            }
            if (!_exiting) SaveConfig();
            if (_forms != null)
            {
                foreach (var form in _forms.Values)
                    form.RefreshVisuals();
            }
            RefreshTrayVisuals();
            RefreshSettingsWindowIfOpen();
        }

        public void ApplyAccentColorToAll(string accentColorHex)
        {
            string norm = FenceTheme.NormalizeAccentSetting(accentColorHex);
            Config.GlobalAccentColorHex = norm;
            if (Config.Fences != null)
            {
                foreach (var fc in Config.Fences)
                    fc.AccentColorHex = norm;
            }
            if (!_exiting) SaveConfig();
            if (_forms != null)
            {
                foreach (var form in _forms.Values)
                    form.RefreshVisuals();
            }
            RefreshTrayVisuals();
            RefreshSettingsWindowIfOpen();
        }

        public void ApplyOpacityPercentToAll(int percent, bool save = true)
        {
            int clamped = Math.Max(0, Math.Min(100, percent));
            Config.GlobalOpacityPercent = clamped;
            if (Config.Fences != null)
            {
                foreach (var fc in Config.Fences)
                    fc.SetOpacityPercent(clamped);
            }
            if (save && !_exiting) SaveConfig();
            if (_forms != null)
            {
                foreach (var form in _forms.Values)
                    form.RefreshVisuals();
            }
            if (save) RefreshTrayVisuals();
            RefreshSettingsWindowIfOpen();
        }

        public void ApplyTransparencyPercentToAll(int transparencyPercent, bool save = true)
        {
            int clamped = Math.Max(0, Math.Min(100, transparencyPercent));
            ApplyOpacityPercentToAll(100 - clamped, save);
        }

        public void PickGlobalCustomAccentColor()
        {
            if (_forms != null)
            {
                foreach (var form in _forms.Values)
                    form.ClearDragPreWarm();
            }
            using (var dlg = new ColorDialog
            {
                Color = GetGlobalAccentColor(),
                FullOpen = true,
                AnyColor = true
            })
            {
                if (dlg.ShowDialog() == DialogResult.OK)
                    ApplyAccentColorToAll(FenceTheme.ColorToHex(dlg.Color));
            }
            if (_forms != null)
            {
                foreach (var form in _forms.Values)
                    form.SendToDesktopBottom();
            }
        }

        public DesktopGridMetrics GetGridMetrics()
        {
            return _controller.GetGridMetrics();
        }

        /// <summary>
        /// Zero-full-scan grid metrics accessor for WM_DPICHANGED / OnHandleCreated / layout sync:
        /// returns cached _lastGridMetrics when valid, avoiding 9x redundant GetAllIcons() storms!
        /// </summary>
        internal DesktopGridMetrics GetCachedOrCurrentGridMetrics()
        {
            if (_lastGridMetrics.CellWidth > 0 && _lastGridMetrics.CellHeight > 0)
                return _lastGridMetrics;
            if (_inputSnapshot != null && _inputSnapshot.Count > 0)
                return _controller.GetGridMetrics(_inputSnapshot);
            return _controller.GetGridMetrics();
        }

        internal ContextMenuStrip BuildTrayContextMenu(float dpiScale, bool sysLight, Color accent)
        {
            // Streamlined Win11 Fluent 2 tray menu: primary "打开设置" entry on top (no redundant double-click hint),
            // quick create + lock/hide actions, and dynamic parked-card shelter when needed.
            var menu = Win11MenuRenderer.CreateWin11Menu(sysLight, accent, dpiScale, true);
            menu.Items.Add(Win11MenuRenderer.CreateMenuItem("打开设置", "\uE713", dpiScale, (s, e) => ShowSettingsWindow(0)));
            menu.Items.Add(Win11MenuRenderer.CreateSeparator(dpiScale));

            menu.Items.Add(Win11MenuRenderer.CreateMenuItem("框选区域新建分区", "\uE7A8", dpiScale, (s, e) => StartRegionDrawNewFence()));
            menu.Items.Add(Win11MenuRenderer.CreateMenuItem("新建空白分区", "\uE710", dpiScale, (s, e) => CreateNewFence()));
            var widgetSub = Win11MenuRenderer.CreateMenuItem("新建功能卡片", "\uF0E2", dpiScale);
            Win11MenuRenderer.StyleSubMenu(widgetSub, sysLight, accent, dpiScale, false);
            foreach (var winfo in CardKinds.WidgetCatalog)
            {
                string kind = winfo.Kind;
                widgetSub.DropDownItems.Add(Win11MenuRenderer.CreateMenuItem(winfo.MenuLabel, winfo.FluentGlyph, dpiScale, (s, e) => CreateWidgetCard(kind)));
            }
            menu.Items.Add(widgetSub);
            menu.Items.Add(Win11MenuRenderer.CreateSeparator(dpiScale));

            // Small-screen overflow shelter: shown dynamically whenever cards are parked on a constrained display
            var parkedCards = Config != null ? DisplayProfileManager.GetParkedFences(Config.Fences) : new List<FenceConfig>();
            if (parkedCards.Count > 0)
            {
                var parkedSub = Win11MenuRenderer.CreateMenuItem("已暂存卡片", "\uE8F1", dpiScale);
                parkedSub.HintText = string.Format("{0} 个", parkedCards.Count);
                Win11MenuRenderer.StyleSubMenu(parkedSub, sysLight, accent, dpiScale, false);
                foreach (var pc in parkedCards)
                {
                    string pid = pc.Id;
                    string pTitle = string.IsNullOrWhiteSpace(pc.Title)
                        ? (pc.IsWidgetCard ? CardKinds.GetDefaultTitle(pc.CardKind) : "未命名分区")
                        : pc.Title;
                    string pGlyph = pc.IsWidgetCard ? CardKinds.GetMenuGlyph(pc.CardKind) : "\uF0E2";
                    var pMi = Win11MenuRenderer.CreateMenuItem(pTitle, pGlyph, dpiScale, (s, e) => RestoreParkedFence(pid));
                    pMi.HintText = pc.IsWidgetCard ? "点击恢复" : string.Format("{0} 个图标", pc.MemberIconIds.Count);
                    parkedSub.DropDownItems.Add(pMi);
                }
                parkedSub.DropDownItems.Add(Win11MenuRenderer.CreateSeparator(dpiScale));
                parkedSub.DropDownItems.Add(Win11MenuRenderer.CreateMenuItem("尝试紧凑排布全部卡片", "\uE72C", dpiScale, (s, e) => CompactRelayoutCurrentScreen()));
                menu.Items.Add(parkedSub);
            }

            _miLock = Win11MenuRenderer.CreateMenuItem("锁定位置与大小", "\uE72E", dpiScale, (s, e) => SetLocked(!IsLocked));
            menu.Items.Add(_miLock);

            _miHideAll = Win11MenuRenderer.CreateMenuItem("隐藏所有桌面卡片", "\uED1A", dpiScale, (s, e) => SetHiddenByUser(!IsHiddenByUser));
            menu.Items.Add(_miHideAll);

            menu.Items.Add(Win11MenuRenderer.CreateSeparator(dpiScale));

            var exitMi = Win11MenuRenderer.CreateMenuItem("退出" + AppBrandIcon.BrandDisplayName, "\uE7E8", dpiScale, (s, e) => ExitApplication());
            exitMi.IsDestructive = true;
            menu.Items.Add(exitMi);
            return menu;
        }

        internal static string GetAppVersion()
        {
            var attrs = typeof(FenceManager).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false);
            if (attrs != null && attrs.Length > 0)
            {
                string ver = ((System.Reflection.AssemblyInformationalVersionAttribute)attrs[0]).InformationalVersion;
                if (!string.IsNullOrEmpty(ver)) return ver;
            }
            var v = typeof(FenceManager).Assembly.GetName().Version;
            return v != null ? string.Format("{0}.{1}.{2}", v.Major, v.Minor, v.Build) : "1.0.0";
        }

        internal bool IsLocked { get { return Config != null && Config.Locked; } }
        internal bool IsHiddenByUser { get { return _fencesHiddenByUser; } }
        internal bool AutoSyncStyleTransparency { get { return Config == null || Config.AutoSyncStyleTransparency; } }
        internal bool AllowSqueezeOnCreate { get { return Config == null || Config.AllowSqueezeOnCreate; } }
        internal bool CompactFenceIcons { get { return Config != null && Config.CompactFenceIcons; } }
        internal bool IsStartupEnabledPublic() { return IsStartupEnabled(); }
        internal void OpenConfigFolderPublic() { OpenConfigFolder(); }

        internal void SetLocked(bool locked)
        {
            if (Config == null) return;
            if (Config.Locked == locked) return;
            Config.Locked = locked;
            if (!_exiting) SaveConfig();
            UpdateTrayStates();
            RefreshSettingsWindowIfOpen();
        }

        internal void SetHiddenByUser(bool hidden)
        {
            if (_fencesHiddenByUser == hidden) return;
            _fencesHiddenByUser = hidden;
            SyncDesktopVisibility();
            UpdateTrayStates();
            RefreshSettingsWindowIfOpen();
        }

        internal void SetAutoSyncStyleTransparency(bool enabled)
        {
            if (Config == null) return;
            if (Config.AutoSyncStyleTransparency == enabled) return;
            Config.AutoSyncStyleTransparency = enabled;
            if (!_exiting) SaveConfig();
            RefreshSettingsWindowIfOpen();
        }

        internal void SetAllowSqueezeOnCreate(bool enabled)
        {
            if (Config == null) return;
            if (Config.AllowSqueezeOnCreate == enabled) return;
            Config.AllowSqueezeOnCreate = enabled;
            if (!_exiting) SaveConfig();
            RefreshSettingsWindowIfOpen();
        }

        internal void SetCompactFenceIcons(bool enabled)
        {
            if (Config == null) return;
            if (Config.CompactFenceIcons == enabled) return;
            Config.CompactFenceIcons = enabled;
            if (!_exiting) SaveConfig();
            RefreshSettingsWindowIfOpen();
            if (enabled && DesktopReady && !_isMutatingFence && !_isEnforcing)
            {
                EnforceAllRules(false, true);
            }
        }

        internal bool SetStartupEnabled(bool enabled)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(StartupRegKey, true))
                {
                    if (key == null) return IsStartupEnabled();
                    if (enabled)
                        key.SetValue(AppName, "\"" + Application.ExecutablePath + "\"");
                    else
                        key.DeleteValue(AppName, false);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("设置开机自启动失败：\n" + ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            UpdateTrayStates();
            RefreshSettingsWindowIfOpen();
            return IsStartupEnabled();
        }

        internal void RefreshWallpaperSamplingNow()
        {
            if (_exiting) return;
            DesktopWallpaperCache.Invalidate();
            ScheduleWallpaperCheck(true, 10);
        }

        internal void LocateFenceOnDesktop(string fenceId)
        {
            if (string.IsNullOrEmpty(fenceId) || _forms == null) return;
            if (_fencesHiddenByUser)
                SetHiddenByUser(false);
            FenceChromeForm form;
            if (_forms.TryGetValue(fenceId, out form) && form != null && !form.IsDisposed && form.IsHandleCreated)
            {
                form.TriggerLocatePulse();
            }
        }

        internal bool RenameFence(string fenceId, string newTitle)
        {
            if (string.IsNullOrEmpty(fenceId) || string.IsNullOrWhiteSpace(newTitle) || Config == null)
                return false;
            var fc = Config.Fences.FirstOrDefault(f => string.Equals(f.Id, fenceId, StringComparison.Ordinal));
            if (fc == null) return false;
            fc.Title = newTitle.Trim();
            if (!_exiting) SaveConfig();
            FenceChromeForm form;
            if (_forms != null && _forms.TryGetValue(fenceId, out form) && form != null && !form.IsDisposed && form.IsHandleCreated)
                form.RedrawLayeredSurface();
            RefreshTrayVisuals();
            RefreshSettingsWindowIfOpen();
            return true;
        }

        internal bool DeleteSavedDisplayProfile(string profileKey)
        {
            if (string.IsNullOrEmpty(profileKey) || Config == null || Config.DisplayProfiles == null)
                return false;
            if (string.Equals(Config.ActiveProfileKey, profileKey, StringComparison.OrdinalIgnoreCase))
                return false;
            if (!Config.DisplayProfiles.Remove(profileKey))
                return false;
            if (!_exiting) SaveConfig();
            RefreshSettingsWindowIfOpen();
            return true;
        }

        internal bool ExportConfigToFile(string destPath, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(destPath) || Config == null)
            {
                error = "导出路径无效。";
                return false;
            }
            try
            {
                Config.Save(destPath);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        internal bool ImportConfigFromFile(string srcPath, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(srcPath) || !File.Exists(srcPath))
            {
                error = "未找到指定的配置文件。";
                return false;
            }
            try
            {
                AppConfig imported = AppConfig.Load(srcPath);
                if (imported == null)
                {
                    error = "配置文件内容为空。";
                    return false;
                }
                Config = imported;
                if (!_exiting) SaveConfig();
                if (DesktopReady && _controller != null && _controller.ListView != IntPtr.Zero)
                {
                    var icons = _controller.GetAllIcons(false);
                    var m = _controller.GetGridMetrics(icons);
                    ApplyDisplayProfileOnHostRefresh(icons, m, true, true);
                    RebuildAllForms(m);
                    SyncWidgetTimerState();
                }
                RefreshTrayVisuals();
                RefreshSettingsWindowIfOpen();
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        internal void ResetAppearanceToDefault()
        {
            if (Config == null) return;
            Config.AutoSyncStyleTransparency = true;
            Config.GlobalAccentColorHex = "";
            if (Config.Fences != null)
            {
                foreach (var fc in Config.Fences)
                    fc.AccentColorHex = "";
            }
            ApplyThemeToAll("liquid_clear");
        }

        internal string GetCurrentDisplaySummary()
        {
            try
            {
                Screen[] screens = Screen.AllScreens;
                if (screens == null || screens.Length == 0) return "单屏模式";
                var parts = new List<string>(screens.Length);
                for (int i = 0; i < screens.Length; i++)
                {
                    Screen s = screens[i];
                    Rectangle b = s.Bounds;
                    int dpiPct = (int)Math.Round(NativeMethods.GetDpiScaleForPoint(new Point(b.Left + b.Width / 2, b.Top + b.Height / 2)) * 100f);
                    string tag = s.Primary ? "主屏" : ("副屏" + (i + 1));
                    parts.Add(string.Format("{0} {1}×{2} ({3}%)", tag, b.Width, b.Height, dpiPct));
                }
                string prefix = screens.Length == 1 ? "单屏模式" : (screens.Length == 2 ? "双屏模式" : (screens.Length + " 屏模式"));
                return prefix + " · " + string.Join(" + ", parts);
            }
            catch { return "单屏模式"; }
        }

        internal string GetWinDDiagLogPath()
        {
            try
            {
                string path = Path.Combine(Path.GetTempPath(), "DeskFences_wind_diag.log");
                return File.Exists(path) ? path : null;
            }
            catch { return null; }
        }

        internal void ShowSettingsWindow(int initialTab = 0)
        {
            if (_exiting) return;
            if (_settingsForm != null && !_settingsForm.IsDisposed)
            {
                _settingsForm.SelectTab(initialTab);
                _settingsForm.RefreshFromManager();
                if (_settingsForm.WindowState == FormWindowState.Minimized)
                    _settingsForm.WindowState = FormWindowState.Normal;
                if (!_settingsForm.Visible)
                    _settingsForm.Show();
                _settingsForm.BringToFront();
                _settingsForm.Activate();
                return;
            }
            _settingsForm = new SettingsForm(this, initialTab);
            _settingsForm.FormClosed += (s, e) =>
            {
                if (ReferenceEquals(_settingsForm, s))
                    _settingsForm = null;
            };
            _settingsForm.Show();
            _settingsForm.Activate();
        }

        internal void RefreshSettingsWindowIfOpen()
        {
            if (_exiting || _settingsForm == null || _settingsForm.IsDisposed) return;
            try
            {
                if (_settingsForm.InvokeRequired)
                    _settingsForm.BeginInvoke((Action)(() => { if (_settingsForm != null && !_settingsForm.IsDisposed) _settingsForm.RefreshFromManager(); }));
                else
                    _settingsForm.RefreshFromManager();
            }
            catch { }
        }

        /// <summary>
        /// Synchronizes all open Calendar and Todo widget cards whenever any Todo item or Calendar note changes,
        /// so scheduled Todos immediately appear on every Calendar card and checking off a Todo from Calendar
        /// immediately updates the source Todo card.
        /// </summary>
        internal void RedrawAllScheduleWidgets()
        {
            if (_exiting) return;
            if (_forms != null)
            {
                foreach (var form in _forms.Values)
                {
                    if (form == null || form.IsDisposed || !form.IsHandleCreated || form.Config == null)
                        continue;
                    if (form.Config.IsWidgetCard)
                        form.RedrawLayeredSurface();
                }
            }
            RefreshSettingsWindowIfOpen();
        }

        internal FenceConfig FindPrimaryTodoFence()
        {
            if (Config == null || Config.Fences == null) return null;
            return Config.Fences.FirstOrDefault(f => f != null && string.Equals(CardKinds.Normalize(f.CardKind), CardKinds.Todo, StringComparison.OrdinalIgnoreCase));
        }

        private NotifyIcon CreateTrayIcon()
        {
            float dpiScale = NativeMethods.GetWindowDpiScale(IntPtr.Zero);
            bool sysLight = NativeMethods.IsSystemLightTheme();
            Color accent = GetGlobalAccentColor();

            _trayMenu = BuildTrayContextMenu(dpiScale, sysLight, accent);
            _trayAppIcon = AppBrandIcon.CreateTrayIcon(dpiScale);

            string trayText = string.Format("{0} v{1} - 轻量液态玻璃桌面分区", AppBrandIcon.BrandDisplayName, GetAppVersion());
            if (trayText.Length > 63) trayText = trayText.Substring(0, 63);
            var icon = new NotifyIcon
            {
                Icon = _trayAppIcon,
                Text = trayText,
                ContextMenuStrip = _trayMenu,
                Visible = true
            };
            icon.DoubleClick += (s, e) => ShowSettingsWindow(0);
            return icon;
        }

        internal void RefreshTrayVisualsIfReady()
        {
            RefreshTrayVisuals();
        }

        private void RefreshTrayVisuals()
        {
            if (_trayIcon == null) return;
            float dpiScale = NativeMethods.GetWindowDpiScale(IntPtr.Zero);
            bool sysLight = NativeMethods.IsSystemLightTheme();
            Color accent = GetGlobalAccentColor();

            var oldMenu = _trayMenu;
            var oldIcon = _trayAppIcon;
            _trayMenu = BuildTrayContextMenu(dpiScale, sysLight, accent);
            _trayAppIcon = AppBrandIcon.CreateTrayIcon(dpiScale);
            _trayIcon.ContextMenuStrip = _trayMenu;
            _trayIcon.Icon = _trayAppIcon;
            UpdateTrayStates();
            RefreshSettingsWindowIfOpen();
            if (oldMenu != null)
            {
                if (_uiInvoker != null && _uiInvoker.IsHandleCreated && !_exiting)
                    PostDesktopUpdate(() => { try { if (!oldMenu.IsDisposed) oldMenu.Dispose(); } catch { } });
                else
                    try { oldMenu.Dispose(); } catch { }
            }
            if (oldIcon != null) oldIcon.Dispose();
        }

        private void SyncDesktopVisibility()
        {
            bool wasVisible = _lastDesktopVisible;
            bool visible = !_fencesHiddenByUser && _controller.IsDesktopVisible();
            if (IsWinDDiagActive || wasVisible != visible)
                RecordWinDDiag(string.Format("SYNC_VIS {0}->{1} hiddenByUser={2}", wasVisible ? 1 : 0, visible ? 1 : 0, _fencesHiddenByUser ? 1 : 0));
            _lastDesktopVisible = visible;
            foreach (var form in _forms.Values)
                form.SetDesktopVisibility(visible);
            if (!wasVisible && visible && _wallpaperCalibrationPending && _wallpaperRecalibrateAttempts < 2)
                _wallpaperRecalibrateAtMs = _sessionClock.ElapsedMilliseconds + 350;
        }

        private void UpdateTrayStates()
        {
            if (_miLock != null && Config != null) _miLock.Checked = Config.Locked;
            if (_miHideAll != null) _miHideAll.Checked = _fencesHiddenByUser;
            RefreshSettingsWindowIfOpen();
        }

        private void CreateDefaultInitialFence(DesktopGridMetrics m, List<DesktopIconInfo> icons = null)
        {
            Rectangle primary = MonitorGrid.FromWorkArea(Screen.PrimaryScreen.WorkingArea, m);
            var areas = MonitorGrid.GetAreas(m);
            var desired = new Point(primary.Left + 2, primary.Top);
            float dpi = MonitorGrid.GetDpiScaleForCell(desired.X, desired.Y, m);
            var iconCells = BuildOccupiedIconCells(icons, m);
            Rectangle fitted = FindIconFreeFencePlacement(Config.Fences, iconCells, areas, primary, desired, new Size(5, 4), m, dpi);
            if (fitted.IsEmpty)
            {
                Rectangle area = primary.Width >= 3 && primary.Height >= 3 ? primary :
                    MonitorGrid.BestArea(areas, desired, new Size(5, 4), m);
                if (area.IsEmpty) return;
                int outerCols = Math.Min(5, area.Width);
                int outerRows = Math.Min(4, area.Height);
                Point origin = MonitorGrid.ClampOrigin(area, desired, new Size(outerCols, outerRows));
                fitted = new Rectangle(origin.X, origin.Y, outerCols, outerRows);
            }

            var fc = new FenceConfig
            {
                Title = "常用工具",
                OuterCol = fitted.X,
                OuterRow = fitted.Y,
                OuterCols = fitted.Width,
                OuterRows = fitted.Height,
                BackdropOpacity = 1.0,
                HeaderOpacity = 1.0
            };
            ApplyGlobalAppearanceToNewCard(fc);
            Config.Fences.Add(fc);
            ClearPostSwitchGuard();
            DisplayProfileManager.CaptureCurrentProfile(Config, MonitorGrid.GetAreas(m), null, m, true);
            _lastAppliedProfileKey = Config.ActiveProfileKey;
            UpdateTrayStates();
            SaveConfig();
            RebuildAllForms(m);
        }

        private void CloseFenceForms()
        {
            foreach (var form in _forms.Values)
            {
                try { form.Close(); form.Dispose(); } catch { }
            }
            _forms.Clear();
        }

        private void RebuildAllForms(DesktopGridMetrics m)
        {
            CloseFenceForms();
            bool visible = !_fencesHiddenByUser && _controller.IsDesktopVisible();
            _lastDesktopVisible = visible;
            foreach (var fc in Config.Fences)
            {
                if (fc.IsParkedOnCurrentDisplay) continue;
                var form = new FenceChromeForm(this, fc);
                _forms[fc.Id] = form;
                if (visible)
                {
                    form.Show();
                    form.SyncBoundsFromGrid(m);
                    form.SendToDesktopBottom();
                }
                else
                {
                    var ensure = form.Handle;
                    form.SyncBoundsFromGrid(m);
                    form.SetDesktopVisibility(false);
                }
            }
            SyncWidgetTimerState();
        }

        private void SyncFormsWithActiveFences(DesktopGridMetrics m, bool recreateBackdrops = false)
        {
            bool visible = !_fencesHiddenByUser && _controller.IsDesktopVisible();
            _lastDesktopVisible = visible;
            var activeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var fc in Config.Fences)
            {
                if (!fc.IsParkedOnCurrentDisplay)
                    activeIds.Add(fc.Id);
            }
            foreach (string id in _forms.Keys.Where(k => !activeIds.Contains(k)).ToArray())
            {
                var form = _forms[id];
                _forms.Remove(id);
                try { form.Close(); form.Dispose(); } catch { }
            }
            foreach (var fc in Config.Fences)
            {
                if (fc.IsParkedOnCurrentDisplay) continue;
                FenceChromeForm form;
                if (_forms.TryGetValue(fc.Id, out form) && form != null && !form.IsDisposed)
                {
                    bool needRecreateBd = recreateBackdrops && !fc.IsWidgetCard;
                    if (needRecreateBd)
                        form.EnsureDesktopOwnership();
                    else
                        form.AttachToDesktopLayer();
                    // Compute target monitor DPI + final bounds FIRST, then recreate backdrop & redraw ONCE
                    // (eliminates 3x redundant full-resolution QHD/4K optical redraws per card on display switch!).
                    form.SyncBoundsFromGrid(m, needRecreateBd);
                    form.SetDesktopVisibility(visible);
                    if (needRecreateBd)
                        form.SendToDesktopBottom();
                }
                else
                {
                    form = new FenceChromeForm(this, fc);
                    _forms[fc.Id] = form;
                    if (visible)
                    {
                        form.Show();
                        form.SyncBoundsFromGrid(m);
                        form.SendToDesktopBottom();
                    }
                    else
                    {
                        var ensure = form.Handle;
                        form.SyncBoundsFromGrid(m);
                        form.SetDesktopVisibility(false);
                    }
                }
            }
            SyncWidgetTimerState();
        }

        private void SyncWidgetTimerState()
        {
            if (_widgetTimer == null || _exiting) return;
            bool needTimer = Config != null && Config.Fences != null &&
                Config.Fences.Any(f => f != null && !f.IsParkedOnCurrentDisplay && f.IsWidgetCard &&
                    (f.CardKind == CardKinds.Clock || f.CardKind == CardKinds.SysMon ||
                     f.CardKind == CardKinds.Calendar || f.CardKind == CardKinds.Countdown));
            if (needTimer && !_widgetTimer.Enabled)
                _widgetTimer.Start();
            else if (!needTimer && _widgetTimer.Enabled)
                _widgetTimer.Stop();
        }

        internal static bool IsRectOccludedByForegroundRect(Rectangle cardBounds, Rectangle fgRect)
        {
            if (cardBounds.Width <= 0 || cardBounds.Height <= 0 || fgRect.Width <= 0 || fgRect.Height <= 0)
                return false;
            // Shrink card check by 2px margin for subtle window shadow tolerance
            return fgRect.Left <= cardBounds.Left + 2 &&
                   fgRect.Top <= cardBounds.Top + 2 &&
                   fgRect.Right >= cardBounds.Right - 2 &&
                   fgRect.Bottom >= cardBounds.Bottom - 2;
        }

        private bool TryGetForegroundOccluderRect(out Rectangle fgRect)
        {
            fgRect = Rectangle.Empty;
            if (!_controller.IsOutOfProcessHost()) return false;
            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == _controller.DesktopOwner || fg == _controller.DefView || fg == _controller.ListView)
                return false;
            if (!IsExternalNormalAppWindow(fg, IsOwnOverlayWindow))
                return false;
            NativeMethods.RECT rc;
            if (!NativeMethods.GetWindowRect(fg, out rc) || rc.Right <= rc.Left || rc.Bottom <= rc.Top)
                return false;
            // Shrink by 8px horizontally / bottom for Win11 invisible DWM resize borders so non-maximized
            // windows right near a card edge never falsely mark it occluded.
            fgRect = Rectangle.FromLTRB(rc.Left + 8, rc.Top + 2, rc.Right - 8, rc.Bottom - 8);
            return fgRect.Width > 0 && fgRect.Height > 0;
        }

        private void RefreshRevealedWidgetsIfNeeded()
        {
            if (_exiting || !DesktopReady || _fencesHiddenByUser || !_lastDesktopVisible || _forms == null || _forms.Count == 0)
                return;
            Rectangle fgRect;
            bool hasOccluder = TryGetForegroundOccluderRect(out fgRect);
            foreach (var form in _forms.Values)
            {
                if (form == null || form.IsDisposed || !form.Config.IsWidgetCard || !form.NeedsWidgetRefreshOnReveal)
                    continue;
                if (!hasOccluder || !IsRectOccludedByForegroundRect(form.Bounds, fgRect))
                    form.RefreshWidgetOnRevealIfNeeded();
            }
        }

        private void OnWidgetTimerTick(object sender, EventArgs e)
        {
            if (_exiting || !DesktopReady || _fencesHiddenByUser || !_lastDesktopVisible || _isMutatingFence || _isEnforcing)
                return;
            Rectangle fgRect;
            bool hasOccluder = TryGetForegroundOccluderRect(out fgRect);
            foreach (var form in _forms.Values.ToList())
            {
                if (form == null || form.IsDisposed || !form.Config.IsWidgetCard)
                    continue;
                bool occluded = hasOccluder && IsRectOccludedByForegroundRect(form.Bounds, fgRect);
                bool wasPendingReveal = !occluded && form.NeedsWidgetRefreshOnReveal;
                if (wasPendingReveal && CardKinds.Normalize(form.Config.CardKind) == CardKinds.SysMon)
                    SystemTelemetrySampler.Sample(true);
                form.OnWidgetTick(occluded);
                if (wasPendingReveal && form.NeedsWidgetRefreshOnReveal)
                    form.RefreshWidgetOnRevealIfNeeded();
            }
        }

        internal void ShowWidgetToast(string title, string body)
        {
            if (_trayIcon != null && !_exiting)
            {
                try { _trayIcon.ShowBalloonTip(4500, title, body, ToolTipIcon.Info); }
                catch { }
            }
        }

        private void AcquireFreeIconMoveMode(bool snapCurrentlyEnabled)
        {
            if (snapCurrentlyEnabled) _controller.SuspendSnapToGrid();
        }

        private void ReleaseFreeIconMoveModeIfIdle()
        {
            if (_isMutatingFence || _isAnimatingIcons || _insertionPreviewSnapSuspended) return;
            _controller.RestoreSnapToGrid();
        }

        public static double EaseOutCubic(double t)
        {
            if (t <= 0.0) return 0.0;
            if (t >= 1.0) return 1.0;
            double inv = 1.0 - t;
            return 1.0 - inv * inv * inv;
        }

        public static Point InterpolateIconPoint(Point start, Point target, double progress)
        {
            double u = EaseOutCubic(progress);
            int x = (int)Math.Round(start.X + (target.X - start.X) * u);
            int y = (int)Math.Round(start.Y + (target.Y - start.Y) * u);
            return new Point(x, y);
        }

        private void StopIconAnimHighRes()
        {
            if (_iconAnimHighResHeld)
            {
                _iconAnimHighResHeld = false;
                NativeMethods.ReleaseHighResTimer();
            }
        }

        private void StartIconSlideAnimation(List<IconSlideTrack> tracks, bool snapCurrentlyEnabled)
        {
            if (tracks == null || tracks.Count == 0) return;

            FinishIconAnimationImmediately();

            double maxDist = 0;
            var infos = new List<DesktopIconInfo>(tracks.Count);
            foreach (var tr in tracks)
            {
                if (!tr.UseSpring)
                {
                    tr.CurX = tr.StartPos.X;
                    tr.CurY = tr.StartPos.Y;
                    tr.VelX = 0;
                    tr.VelY = 0;
                }
                double dx = tr.TargetPos.X - tr.CurX;
                double dy = tr.TargetPos.Y - tr.CurY;
                double d = Math.Sqrt(dx * dx + dy * dy);
                if (d > maxDist) maxDist = d;
                infos.Add(tr.IconInfo);
            }

            // Verify live ListView indices ONCE at animation start so every intermediate frame uses
            // ultra-fast direct LVM_SETITEMPOSITION32 (~0.15ms/icon instead of ~40ms COM SelectAndPositionItems)!
            _iconAnimExpectedCount = _controller.GetDesktopItemCount();
            _iconAnimDirectValid = _controller.VerifyMemberIndices(infos);
            _iconAnimDurationMs = Math.Max(220.0, Math.Min(420.0, 185.0 + maxDist * 0.28));
            _iconAnimTracks = tracks;
            _isAnimatingIcons = true;

            AcquireFreeIconMoveMode(snapCurrentlyEnabled);
            if (!_iconAnimHighResHeld)
            {
                NativeMethods.AcquireHighResTimer();
                _iconAnimHighResHeld = true;
            }
            _iconAnimWatch.Restart();
            _iconAnimLastMs = 0;
            _iconAnimTimer.Start();
            StepIconSlideFrame(0.016, false);
        }

        private void OnIconAnimTimerTick(object sender, EventArgs e)
        {
            if (!DesktopReady || !_isAnimatingIcons || _iconAnimTracks == null || _iconAnimTracks.Count == 0)
            {
                FinishIconAnimationImmediately(false);
                return;
            }

            double nowMs = _iconAnimWatch.Elapsed.TotalMilliseconds;
            double dt = Math.Min(0.04, Math.Max(0.004, (nowMs - _iconAnimLastMs) / 1000.0));
            _iconAnimLastMs = nowMs;
            bool forceDone = nowMs >= 520.0;
            StepIconSlideFrame(dt, forceDone);
        }

        private static void AddIconDirtyClientRects(List<Rectangle> dirtyRects, Point prevPos, Point nextPos, DesktopGridMetrics grid)
        {
            if (dirtyRects == null) return;
            int cw = grid.CellWidth > 0 ? grid.CellWidth : 96;
            int ch = grid.CellHeight > 0 ? grid.CellHeight : 112;
            int padLeft = cw / 2 + 20;
            int padRight = cw + 24;
            const int padTop = 16;
            int padBot = ch + 32;
            dirtyRects.Add(new Rectangle(prevPos.X - padLeft, prevPos.Y - padTop, padLeft + padRight, padTop + padBot));
            if (nextPos != prevPos)
                dirtyRects.Add(new Rectangle(nextPos.X - padLeft, nextPos.Y - padTop, padLeft + padRight, padTop + padBot));
        }

        private void StepIconSlideFrame(double dt, bool forceDone)
        {
            if (!_isAnimatingIcons || _iconAnimTracks == null || _iconAnimTracks.Count == 0) return;
            const double omega = 26.0;
            bool allSettled = true;
            var directBatch = new List<KeyValuePair<int, Point>>(_iconAnimTracks.Count);
            var pidlBatch = new List<KeyValuePair<string, Point>>(_iconAnimTracks.Count);
            var dirtyRects = new List<Rectangle>(_iconAnimTracks.Count * 2);

            foreach (var tr in _iconAnimTracks)
            {
                if (!forceDone)
                {
                    FenceChromeForm.StepCriticallyDampedSpring(ref tr.CurX, ref tr.VelX, tr.TargetPos.X, omega, dt);
                    FenceChromeForm.StepCriticallyDampedSpring(ref tr.CurY, ref tr.VelY, tr.TargetPos.Y, omega, dt);
                }
                bool trackDone = forceDone || (
                    Math.Abs(tr.TargetPos.X - tr.CurX) < 1.0 && Math.Abs(tr.VelX) < 16.0 &&
                    Math.Abs(tr.TargetPos.Y - tr.CurY) < 1.0 && Math.Abs(tr.VelY) < 16.0);
                if (!trackDone) allSettled = false;

                Point next = trackDone ? tr.TargetPos : new Point((int)Math.Round(tr.CurX), (int)Math.Round(tr.CurY));
                if (trackDone)
                {
                    tr.CurX = tr.TargetPos.X;
                    tr.CurY = tr.TargetPos.Y;
                    tr.VelX = 0;
                    tr.VelY = 0;
                }
                if (next != tr.LastSentPos || trackDone)
                {
                    Point prev = tr.LastSentPos;
                    tr.LastSentPos = next;
                    if (tr.IconInfo.Index >= 0)
                        directBatch.Add(new KeyValuePair<int, Point>(tr.IconInfo.Index, next));
                    pidlBatch.Add(new KeyValuePair<string, Point>(tr.IconInfo.Identity, next));
                    AddIconDirtyClientRects(dirtyRects, prev, next, _lastGridMetrics);
                }
            }

            if (allSettled)
            {
                var finishedTracks = _iconAnimTracks;
                _iconAnimTimer.Stop();
                _iconAnimWatch.Stop();
                StopIconAnimHighRes();
                _iconAnimTracks = null;
                _isAnimatingIcons = false;

                var finalPidl = new List<KeyValuePair<string, Point>>(finishedTracks.Count);
                var logicalStarts = new Dictionary<string, Point>(finishedTracks.Count, StringComparer.OrdinalIgnoreCase);
                foreach (var tr in finishedTracks)
                {
                    finalPidl.Add(new KeyValuePair<string, Point>(tr.IconInfo.Identity, tr.TargetPos));
                    logicalStarts[tr.IconInfo.Identity] = tr.StartPos;
                }
                DesktopGridMetrics? commitGrid = _lastGridMetrics.CellWidth > 0 ? (DesktopGridMetrics?)_lastGridMetrics : null;
                _controller.SetListViewRedraw(false);
                try
                {
                    // Commit ONCE via collision-free topological COM IShellView so Explorer persists exact final icon coordinates!
                    if (finalPidl.Count > 0)
                        _controller.MoveIconsBatch(finalPidl, commitGrid, logicalStarts);
                }
                finally
                {
                    _controller.SetListViewRedraw(true);
                    _controller.FlushDesktopPaint();
                }
                ApplyTracksToInputSnapshot(finishedTracks);
                if (_sessionClock != null)
                    _lastSnapshotRefreshMs = _sessionClock.ElapsedMilliseconds;
                ReleaseFreeIconMoveModeIfIdle();
            }
            else if (directBatch.Count > 0 || pidlBatch.Count > 0)
            {
                if (_iconAnimDirectValid && directBatch.Count > 0 && _controller.GetDesktopItemCount() == _iconAnimExpectedCount)
                    _controller.MoveIconsDirectByIndex(directBatch, dirtyRects);
                else if (pidlBatch.Count > 0)
                    _controller.MoveIconsBatch(pidlBatch, _lastGridMetrics.CellWidth > 0 ? (DesktopGridMetrics?)_lastGridMetrics : null);
            }
        }

        private void ApplyTracksToInputSnapshot(List<IconSlideTrack> tracks)
        {
            if (tracks == null || tracks.Count == 0 || _inputSnapshot == null || _inputSnapshot.Count == 0)
                return;
            // Use absolute TargetPos (idempotent even if CommitRigidDragDrop already applied the shift).
            var targets = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
            foreach (var tr in tracks)
            {
                if (!string.IsNullOrEmpty(tr.IconInfo.Identity))
                    targets[tr.IconInfo.Identity] = tr.TargetPos;
            }
            if (targets.Count == 0) return;
            for (int i = 0; i < _inputSnapshot.Count; i++)
            {
                var ic = _inputSnapshot[i];
                Point targetPos;
                if (!string.IsNullOrEmpty(ic.Identity) && targets.TryGetValue(ic.Identity, out targetPos))
                {
                    int dx = targetPos.X - ic.ClientPosition.X;
                    int dy = targetPos.Y - ic.ClientPosition.Y;
                    if (dx != 0 || dy != 0)
                    {
                        ic.ClientPosition = targetPos;
                        ic.ScreenBounds.Offset(dx, dy);
                        ic.IconBounds.Offset(dx, dy);
                        ic.LabelBounds.Offset(dx, dy);
                        _inputSnapshot[i] = ic;
                    }
                }
            }
        }

        private void FinishIconAnimationImmediately(bool applyIconPositions = true)
        {
            if (!_isAnimatingIcons) return;

            var tracks = _iconAnimTracks;
            _iconAnimTimer.Stop();
            _iconAnimWatch.Stop();
            StopIconAnimHighRes();

            try
            {
                if (!applyIconPositions || !_controller.HasCurrentHandles() ||
                    _attachedGeneration != _controller.HostGeneration || tracks == null) return;
                var finalBatch = new List<KeyValuePair<string, Point>>(tracks.Count);
                var logicalStarts = new Dictionary<string, Point>(tracks.Count, StringComparer.OrdinalIgnoreCase);
                foreach (var tr in tracks)
                {
                    finalBatch.Add(new KeyValuePair<string, Point>(tr.IconInfo.Identity, tr.TargetPos));
                    logicalStarts[tr.IconInfo.Identity] = tr.StartPos;
                }
                _controller.MoveIconsBatch(finalBatch, _lastGridMetrics.CellWidth > 0 ? (DesktopGridMetrics?)_lastGridMetrics : null, logicalStarts);
                ApplyTracksToInputSnapshot(tracks);
            }
            finally
            {
                _iconAnimTracks = null;
                _isAnimatingIcons = false;
                ReleaseFreeIconMoveModeIfIdle();
            }
        }

        public List<DesktopIconInfo> BeginFenceResize(FenceChromeForm form, out DesktopGridMetrics metrics)
        {
            return BeginFenceMutation(form, false, out metrics);
        }

        public void MoveIconsToClientPositions(List<KeyValuePair<string, Point>> moves)
        {
            if (_canMoveMembers && _attachedGeneration == _controller.HostGeneration && _controller.HasCurrentHandles())
                _controller.MoveIconsBatch(moves);
        }

        /// <summary>
        /// Ultra-fast live animation frame move for squeezed/compact resize members: uses atomic single-syscall
        /// LVM_SETITEMPOSITION32 with tight region invalidation (~0.5ms per batch vs ~40ms COM SelectAndPositionItems)
        /// when indices are verified; final settlement commits once via collision-free topological MoveIconsBatch.
        /// </summary>
        internal void MoveResizeIconsLiveFrame(
            List<KeyValuePair<int, Point>> directMoves,
            List<KeyValuePair<string, Point>> pidlMoves,
            List<Rectangle> dirtyClientRects = null)
        {
            if (!_canMoveMembers || _attachedGeneration != _controller.HostGeneration || !_controller.HasCurrentHandles())
                return;
            if (_resizeIndicesValid && directMoves != null && directMoves.Count > 0 &&
                _controller.GetDesktopItemCount() == _resizeExpectedItemCount)
            {
                _controller.MoveIconsDirectByIndex(directMoves, dirtyClientRects);
                return;
            }
            if (pidlMoves != null && pidlMoves.Count > 0)
                _controller.MoveIconsBatch(pidlMoves, _lastGridMetrics.CellWidth > 0 ? (DesktopGridMetrics?)_lastGridMetrics : null);
        }

        internal void CommitResizeIconsFinal(
            List<KeyValuePair<int, Point>> directMoves,
            List<KeyValuePair<string, Point>> pidlMoves,
            Dictionary<string, Point> finalCells,
            bool insideRedrawBatch = false,
            Dictionary<string, Point> logicalStartPositions = null)
        {
            if (!_canMoveMembers || _attachedGeneration != _controller.HostGeneration || !_controller.HasCurrentHandles())
                return;
            DesktopGridMetrics? commitGrid = _lastGridMetrics.CellWidth > 0 ? (DesktopGridMetrics?)_lastGridMetrics : null;
            if (!insideRedrawBatch)
                _controller.SetListViewRedraw(false);
            try
            {
                if (pidlMoves != null && pidlMoves.Count > 0)
                {
                    _controller.MoveIconsBatch(pidlMoves, commitGrid, logicalStartPositions);
                }
                else if (_resizeIndicesValid && directMoves != null && directMoves.Count > 0 &&
                    _controller.GetDesktopItemCount() == _resizeExpectedItemCount)
                {
                    _controller.MoveIconsDirectByIndex(directMoves);
                }
            }
            finally
            {
                if (!insideRedrawBatch)
                {
                    _controller.SetListViewRedraw(true);
                    _controller.FlushDesktopPaint();
                }
            }
            ApplyResizeCommittedPositions(pidlMoves, finalCells);
        }

        private void ApplyResizeCommittedPositions(
            List<KeyValuePair<string, Point>> pidlMoves,
            Dictionary<string, Point> finalCells)
        {
            if (pidlMoves != null && pidlMoves.Count > 0)
            {
                var movedPos = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in pidlMoves) movedPos[kv.Key] = kv.Value;
                if (_inputSnapshot != null && _inputSnapshot.Count > 0)
                {
                    for (int i = 0; i < _inputSnapshot.Count; i++)
                    {
                        var ic = _inputSnapshot[i];
                        Point targetPt;
                        if (!string.IsNullOrEmpty(ic.Identity) && movedPos.TryGetValue(ic.Identity, out targetPt))
                        {
                            int dx = targetPt.X - ic.ClientPosition.X;
                            int dy = targetPt.Y - ic.ClientPosition.Y;
                            if (dx != 0 || dy != 0)
                            {
                                ic.ClientPosition = targetPt;
                                ic.ScreenBounds.Offset(dx, dy);
                                ic.IconBounds.Offset(dx, dy);
                                ic.LabelBounds.Offset(dx, dy);
                                _inputSnapshot[i] = ic;
                            }
                        }
                    }
                }
            }
            if (finalCells != null)
            {
                foreach (var kv in finalCells)
                    _knownIconCells[kv.Key] = kv.Value;
            }
        }

        internal bool IsBusy
        {
            get { return _isMutatingFence || _isEnforcing || _isAnimatingIcons || _isDrawingRegion || _rebindingDesktop; }
        }

        internal int CurrentHostGeneration { get { return _controller.HostGeneration; } }
        internal long SessionElapsedMs { get { return _sessionClock.ElapsedMilliseconds; } }
        internal int GetDesktopItemCount() { return _controller.GetDesktopItemCount(); }
        internal bool IsOutOfProcessDesktopHost() { return _controller != null && _controller.IsOutOfProcessHost(); }
        internal int ControllerFullScanCount { get { return _controller.FullScanCount; } }

        internal bool IsDesktopListViewForeground()
        {
            if (!DesktopReady) return false;
            IntPtr fg = NativeMethods.GetForegroundWindow();
            return fg != IntPtr.Zero &&
                   (fg == _controller.DesktopOwner || fg == _controller.DefView || fg == _controller.ListView);
        }

        /// <summary>
        /// Strictly non-blocking fast member-only lookup for drag pre-warming.
        /// NEVER runs a full desktop GetAllIcons() scan on hover or mouse-down so 130+ icon desktops never freeze.
        /// </summary>
        internal bool TryGetLiveMembersForPreWarm(
            FenceChromeForm form,
            out List<DesktopIconInfo> members,
            out int hostGen,
            out int itemCount,
            out bool usedFastPath)
        {
            members = null;
            hostGen = _controller.HostGeneration;
            itemCount = -1;
            usedFastPath = false;
            if (!DesktopReady || IsBusy || form == null || form.Config.MemberIconIds.Count == 0)
                return false;

            int generation = _controller.HostGeneration;
            IntPtr view = _controller.ListView;
            var memberSet = new HashSet<string>(form.Config.MemberIconIds, StringComparer.OrdinalIgnoreCase);

            int liveCount = _controller.GetDesktopItemCount();
            if (_inputSnapshot != null && _inputSnapshot.Count > 0 &&
                _lastGridMetrics.CellWidth > 0 && _lastGridMetrics.CellHeight > 0 &&
                form.Config.MemberIconNames.Count == 0 &&
                liveCount == _inputSnapshot.Count &&
                _controller.HasShellItemCount(liveCount) &&
                _controller.GetRawItemSpacing() == _lastRawItemSpacing)
            {
                var metrics = _controller.GetLiveStyleMetrics(_lastGridMetrics);
                if (metrics.AutoArrangeEnabled) return false;
                var candidates = _inputSnapshot.FindAll(item => memberSet.Contains(item.Identity));
                if (candidates.Count == 0) return false;
                if (_desktopDirty && candidates.Count < memberSet.Count) return false;
                List<DesktopIconInfo> fresh;
                if (_controller.TryRefreshIconsLive(candidates, out fresh, true) &&
                    DesktopReady && _controller.HostGeneration == generation && _controller.ListView == view)
                {
                    UpdateInputSnapshotSubset(fresh);
                    members = fresh.FindAll(item => form.Config.IsInInnerRect(item.GridCol(metrics), item.GridRow(metrics)));
                    hostGen = generation;
                    itemCount = liveCount;
                    usedFastPath = true;
                    return members.Count > 0;
                }
            }
            return false;
        }

        private void UpdateInputSnapshotSubset(List<DesktopIconInfo> refreshed)
        {
            if (_inputSnapshot == null || _inputSnapshot.Count == 0 || refreshed == null || refreshed.Count == 0)
                return;
            foreach (var ic in refreshed)
            {
                if (ic.Index >= 0 && ic.Index < _inputSnapshot.Count &&
                    StringComparer.OrdinalIgnoreCase.Equals(_inputSnapshot[ic.Index].Identity, ic.Identity))
                {
                    _inputSnapshot[ic.Index] = ic;
                }
            }
        }

        public List<DesktopIconInfo> BeginFenceDrag(FenceChromeForm form, out DesktopGridMetrics metrics)
        {
            return BeginFenceMutation(form, true, false, out metrics);
        }

        internal List<DesktopIconInfo> BeginFenceDrag(FenceChromeForm form, bool trustedRecentPreWarm, out DesktopGridMetrics metrics)
        {
            return BeginFenceMutation(form, true, trustedRecentPreWarm, out metrics);
        }

        private List<DesktopIconInfo> BeginFenceMutation(FenceChromeForm form, bool dragging, out DesktopGridMetrics metrics)
        {
            return BeginFenceMutation(form, dragging, false, out metrics);
        }

        private List<DesktopIconInfo> BeginFenceMutation(FenceChromeForm form, bool dragging, bool trustedRecentPreWarm, out DesktopGridMetrics metrics)
        {
            metrics = new DesktopGridMetrics();
            if (!DesktopReady || _isMutatingFence) return null;
            int generation = _controller.HostGeneration;
            IntPtr view = _controller.ListView;
            bool started = false;
            _isMutatingFence = true;
            _lastDropClean = false;
            try
            {
                FinishIconAnimationImmediately();
                // A preceding resize/collision animation may have temporarily suspended snap.
                // Finish it before inspecting the user's grid settings for a new interaction.
                _controller.RestoreSnapToGrid();

                var memberSet = new HashSet<string>(form.Config.MemberIconIds, StringComparer.OrdinalIgnoreCase);
                LastBeginDragUsedFastPath = false;
                LastBeginDragNote = "full";
                _resizeIndicesValid = false;

                // Fast member-only live path on BOTH drag AND resize pickup: skips scanning all 100+ non-member
                // desktop icons while reading live ClientPosition / Selected (~2-3ms vs ~150ms full scan!).
                if (_inputSnapshot == null || _inputSnapshot.Count == 0) LastBeginDragNote = "noSnap";
                else if (_lastGridMetrics.CellWidth <= 0 || _lastGridMetrics.CellHeight <= 0) LastBeginDragNote = "noGrid";
                else if (form.Config.MemberIconNames.Count != 0) LastBeginDragNote = "legacyNames";
                else if (_controller.GetDesktopItemCount() != _inputSnapshot.Count) LastBeginDragNote = "lvCount";
                else if (!_controller.HasShellItemCount(_inputSnapshot.Count)) LastBeginDragNote = "shellCount";
                else if (_controller.GetRawItemSpacing() != _lastRawItemSpacing) LastBeginDragNote = "spacing";
                else
                {
                    metrics = _controller.GetLiveStyleMetrics(_lastGridMetrics);
                    if (metrics.AutoArrangeEnabled)
                    {
                        if (!_warnedAutoArrange)
                        {
                            _warnedAutoArrange = true;
                            _trayIcon.ShowBalloonTip(
                                5000,
                                "检测到 Windows 开启了“自动排列图标”",
                                "请在桌面空白处右键 → 查看 → 取消勾选“自动排列图标”，分区才能正常带动图标与自动避让。",
                                ToolTipIcon.Warning);
                        }
                        if (dragging) return null;
                    }

                    var candidates = _inputSnapshot.FindAll(item => memberSet.Contains(item.Identity));
                    if (_desktopDirty && candidates.Count < memberSet.Count)
                    {
                        LastBeginDragNote = "missingMember";
                    }
                    else
                    {
                        List<DesktopIconInfo> freshMembers;
                        bool verifyPidlOnFastPath = !dragging || !trustedRecentPreWarm;
                        if (_controller.TryRefreshIconsLive(candidates, out freshMembers, verifyPidlOnFastPath) &&
                            DesktopReady && _controller.HostGeneration == generation && _controller.ListView == view)
                        {
                            UpdateInputSnapshotSubset(freshMembers);
                            var fastGrid = metrics;
                            var fastCaptured = dragging
                                ? freshMembers.FindAll(item => form.Config.IsInInnerRect(item.GridCol(fastGrid), item.GridRow(fastGrid)))
                                : freshMembers;
                            _dragDesktop = _inputSnapshot;
                            _canMoveMembers = !metrics.AutoArrangeEnabled;
                            if (!dragging && _canMoveMembers && fastCaptured.Count > 0)
                            {
                                AcquireFreeIconMoveMode(metrics.SnapToGridEnabled);
                                // TryRefreshIconsLive with verifyPidl=true ALREADY verified every member's
                                // live ListView index + PIDL identity via _identityCache in a single pass!
                                _resizeIndicesValid = true;
                                _resizeExpectedItemCount = _inputSnapshot.Count;
                                _lastItemCount = _inputSnapshot.Count;
                            }
                            LastBeginDragUsedFastPath = true;
                            LastBeginDragNote = trustedRecentPreWarm ? "fastWarm" : "fast";
                            started = true;
                            return fastCaptured;
                        }
                        LastBeginDragNote = "verifyFail";
                    }
                }

                // Full live scan fallback (dirty desktop, item-count/spacing change, or index shift)
                var all = _controller.GetAllIcons(false);
                metrics = _controller.GetGridMetrics(all);
                if (!_controller.SnapshotComplete || !DesktopReady ||
                    _controller.HostGeneration != generation || _controller.ListView != view) return null;
                _inputSnapshot = all;
                _lastGridMetrics = metrics;
                _lastRawItemSpacing = _controller.GetRawItemSpacing();
                _lastItemCount = all.Count;
                _lastSnapshotRefreshMs = _sessionClock.ElapsedMilliseconds;
                if (_knownIconCells.Count == 0 && all.Count > 0)
                {
                    foreach (var ic in all)
                    {
                        if (!string.IsNullOrEmpty(ic.Identity))
                            _knownIconCells[ic.Identity] = new Point(ic.GridCol(metrics), ic.GridRow(metrics));
                    }
                }

                if (metrics.AutoArrangeEnabled && !_warnedAutoArrange)
                {
                    _warnedAutoArrange = true;
                    _trayIcon.ShowBalloonTip(
                        5000,
                        "检测到 Windows 开启了“自动排列图标”",
                        "请在桌面空白处右键 → 查看 → 取消勾选“自动排列图标”，分区才能正常带动图标与自动避让。",
                        ToolTipIcon.Warning);
                }
                if (dragging && metrics.AutoArrangeEnabled) return null;
                if (dragging && form.Config.MemberIconNames.Count > 0)
                {
                    if (_membership.Reconcile(Config.Fences, all, metrics, _sessionClock.ElapsedMilliseconds))
                        SaveConfig();
                }
                var gridSnapshot = metrics;
                var captured = all.FindAll(item =>
                    memberSet.Contains(item.Identity) &&
                    (!dragging || form.Config.IsInInnerRect(item.GridCol(gridSnapshot), item.GridRow(gridSnapshot))));
                _dragDesktop = all;
                _canMoveMembers = !metrics.AutoArrangeEnabled;
                if (!dragging && _canMoveMembers && captured.Count > 0)
                {
                    AcquireFreeIconMoveMode(metrics.SnapToGridEnabled);
                    _resizeIndicesValid = _controller.VerifyMemberIndices(captured);
                    _resizeExpectedItemCount = all.Count;
                }
                started = true;
                return captured;
            }
            finally
            {
                if (!started)
                {
                    _isMutatingFence = false;
                    _canMoveMembers = false;
                    ReleaseFreeIconMoveModeIfIdle();
                }
            }
        }

        internal IntPtr GetDesktopListViewHandle()
        {
            return DesktopReady ? _controller.ListView : IntPtr.Zero;
        }

        internal IntPtr GetWallpaperWorkerHandle()
        {
            if (!DesktopReady || !_controller.IsOutOfProcessHost()) return IntPtr.Zero;
            return NativeMethods.FindDesktopWallpaperWorker();
        }

        internal WallpaperCalibrationContext CaptureWallpaperCalibrationContext(Rectangle hintScreenRect)
        {
            if (!DesktopReady || !_controller.IsOutOfProcessHost()) return null;
            var excluded = new List<Rectangle>(_forms.Count + (_inputSnapshot != null ? _inputSnapshot.Count : 0));
            foreach (var form in _forms.Values)
            {
                if (form != null && !form.IsDisposed && form.Visible)
                {
                    Rectangle r = form.Bounds;
                    r.Inflate(10, 10);
                    excluded.Add(r);
                }
            }
            if (_inputSnapshot != null)
            {
                for (int i = 0; i < _inputSnapshot.Count; i++)
                {
                    var ic = _inputSnapshot[i];
                    Rectangle u = Rectangle.Union(ic.ScreenBounds, Rectangle.Union(ic.IconBounds, ic.LabelBounds));
                    if (u.Width > 0 && u.Height > 0)
                    {
                        u.Inflate(10, 8);
                        excluded.Add(u);
                    }
                }
            }
            IntPtr worker = NativeMethods.FindDesktopWallpaperWorker();
            return new WallpaperCalibrationContext
            {
                HintScreenRect = hintScreenRect,
                ExcludedRects = excluded,
                DesktopShellHwnds = new[] { _controller.DesktopOwner, _controller.DefView, _controller.ListView, worker }
            };
        }

        internal Color? GetInProcessDesktopBackColor()
        {
            if (!DesktopReady || _controller.IsOutOfProcessHost()) return null;
            var ctrl = Control.FromHandle(_controller.ListView);
            return ctrl != null ? ctrl.BackColor : (Color?)SystemColors.Window;
        }

        private void StopLiveOutsiderTimer()
        {
            if (_liveOutsiderTimer != null && _liveOutsiderTimer.Enabled)
                _liveOutsiderTimer.Stop();
            if (_liveOutsiderWatch != null)
                _liveOutsiderWatch.Stop();
            if (_liveOutsiderHighResHeld)
            {
                _liveOutsiderHighResHeld = false;
                NativeMethods.ReleaseHighResTimer();
            }
        }

        private void ClearLiveDragOutsidersState()
        {
            StopLiveOutsiderTimer();
            if (_liveOutsiderTracks != null) _liveOutsiderTracks.Clear();
            if (_liveOutsiderOrder != null) _liveOutsiderOrder.Clear();
            _liveOutsiderMemberHomeCells = null;
            _liveOutsiderExcludedIds = null;
            _liveOutsiderDirectValid = false;
            _liveOutsiderExpectedItemCount = 0;
            _liveOutsiderSnapSuspended = false;
            _liveOutsiderBlocked = false;
        }

        private void EnsureLiveDragOutsiderContext(FenceChromeForm form, List<DesktopIconInfo> capturedMembers, DesktopGridMetrics grid)
        {
            if (_liveOutsiderTracks == null)
                _liveOutsiderTracks = new Dictionary<string, LiveOutsiderTrack>(StringComparer.OrdinalIgnoreCase);
            if (_liveOutsiderOrder == null)
                _liveOutsiderOrder = new List<LiveOutsiderTrack>();
            if (_liveOutsiderWatch == null)
                _liveOutsiderWatch = new Stopwatch();
            if (_liveOutsiderMemberHomeCells == null)
            {
                _liveOutsiderMemberHomeCells = new HashSet<long>();
                if (capturedMembers != null)
                {
                    foreach (var mem in capturedMembers)
                        _liveOutsiderMemberHomeCells.Add((((long)mem.GridCol(grid)) << 32) | (uint)mem.GridRow(grid));
                }
            }
            if (_liveOutsiderExcludedIds == null)
            {
                _liveOutsiderExcludedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (capturedMembers != null)
                {
                    foreach (var mem in capturedMembers)
                        if (!string.IsNullOrEmpty(mem.Identity)) _liveOutsiderExcludedIds.Add(mem.Identity);
                }
                foreach (var f in Config.Fences)
                {
                    if (string.Equals(f.Id, form.Config.Id, StringComparison.Ordinal)) continue;
                    foreach (string mid in f.MemberIconIds)
                        if (!string.IsNullOrEmpty(mid)) _liveOutsiderExcludedIds.Add(mid);
                }
            }
        }

        /// <summary>
        /// Real-time live outsider icon evasion &amp; automatic return-to-home during card drag:
        /// - Any loose icon covered by the dragged card's candidate footprint smoothly glides out via 120 FPS
        ///   critically damped springs (direct LVM_SETITEMPOSITION32, ~0.15ms/icon, zero COM stall).
        /// - The instant the card moves away and vacates a previously evicted icon's original Home cell,
        ///   that icon smoothly glides RIGHT BACK to its exact original Home position!
        /// - Stationary member cells covered by OldSlotMaskForm and unrelated desktop icons are strictly protected.
        /// </summary>
        internal void UpdateLiveDragOutsiders(
            FenceChromeForm form,
            List<DesktopIconInfo> capturedMembers,
            int targetCol, int targetRow,
            Rectangle[] workAreas,
            DesktopGridMetrics grid,
            bool startTimer = true)
        {
            if (form == null) return;
            UpdateLiveDragOutsiders(
                form, capturedMembers, targetCol, targetRow,
                form.Config.OuterCols, form.Config.OuterRows,
                workAreas, grid, startTimer);
        }

        internal void UpdateLiveDragOutsiders(
            FenceChromeForm form,
            List<DesktopIconInfo> capturedMembers,
            int targetCol, int targetRow,
            int targetCols, int targetRows,
            Rectangle[] workAreas,
            DesktopGridMetrics grid,
            bool startTimer = true,
            bool isResize = false)
        {
            if (!CanCommitToCurrentDesktop() || !_isMutatingFence || !_canMoveMembers ||
                form == null || _dragDesktop == null || grid.CellWidth <= 0 || grid.CellHeight <= 0)
                return;

            EnsureLiveDragOutsiderContext(form, capturedMembers, grid);
            _liveOutsiderBlocked = false;

            var proposed = new FenceConfig
            {
                Id = form.Config.Id,
                OuterCol = targetCol,
                OuterRow = targetRow,
                OuterCols = targetCols,
                OuterRows = targetRows
            };
            var proposedFences = new List<FenceConfig>(Config.Fences.Count);
            var otherFences = new List<FenceConfig>(Config.Fences.Count);
            foreach (var f in Config.Fences)
            {
                if (string.Equals(f.Id, form.Config.Id, StringComparison.Ordinal))
                    proposedFences.Add(proposed);
                else
                {
                    proposedFences.Add(f);
                    otherFences.Add(f);
                }
            }

            Func<int, int, long> keyOf = (c, r) => (((long)c) << 32) | (uint)r;
            // During rigid drag, stationary originals remain parked under OldSlotMaskForm at their Home cells until drop;
            // during resize, members move live inside `proposed` (already protected by proposed.IsInRequiredFootprint),
            // so vacated old resize-start cells of THIS fence's members MUST remain open for returning outsiders!
            var blockedCells = isResize ? new HashSet<long>() : new HashSet<long>(_liveOutsiderMemberHomeCells);
            HashSet<string> ownMemberIds = null;
            if (isResize && capturedMembers != null && capturedMembers.Count > 0)
            {
                ownMemberIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var mem in capturedMembers)
                    if (!string.IsNullOrEmpty(mem.Identity)) ownMemberIds.Add(mem.Identity);
            }
            var newlyCovered = new List<DesktopIconInfo>();

            foreach (var ic in _dragDesktop)
            {
                if (string.IsNullOrEmpty(ic.Identity)) continue;
                if (_liveOutsiderTracks.ContainsKey(ic.Identity)) continue;
                if (ownMemberIds != null && ownMemberIds.Contains(ic.Identity)) continue;
                int c = ic.GridCol(grid);
                int r = ic.GridRow(grid);
                bool insideOtherInner = otherFences.Any(o => o.IsInInnerRect(c, r));
                bool excluded = _liveOutsiderExcludedIds.Contains(ic.Identity);
                if (!excluded && !insideOtherInner && proposed.IsInRequiredFootprint(c, r))
                    newlyCovered.Add(ic);
                else
                    blockedCells.Add(keyOf(c, r));
            }

            // PHASE A: Restore any previously evicted outsider whose Home cell is now free!
            // Keep still-covered outsiders stably parked at their displaced cell unless newly covered.
            var needNewDest = new List<LiveOutsiderTrack>();
            foreach (var tr in _liveOutsiderOrder)
            {
                long homeKey = keyOf(tr.HomeCol, tr.HomeRow);
                bool homeCovered = proposed.IsInRequiredFootprint(tr.HomeCol, tr.HomeRow);
                if (!homeCovered && !blockedCells.Contains(homeKey))
                {
                    tr.TargetCol = tr.HomeCol;
                    tr.TargetRow = tr.HomeRow;
                    tr.TargetClientPos = tr.HomeClientPos;
                    blockedCells.Add(homeKey);
                }
                else
                {
                    long curTargetKey = keyOf(tr.TargetCol, tr.TargetRow);
                    bool curStillValid = (tr.TargetCol != tr.HomeCol || tr.TargetRow != tr.HomeRow) &&
                        !proposed.IsInRequiredFootprint(tr.TargetCol, tr.TargetRow) &&
                        !otherFences.Any(o => o.IsInRequiredFootprint(tr.TargetCol, tr.TargetRow)) &&
                        !blockedCells.Contains(curTargetKey);
                    if (curStillValid)
                        blockedCells.Add(curTargetKey);
                    else
                        needNewDest.Add(tr);
                }
            }

            // PHASE B: Verify and register any newly collided loose outsiders
            var newlyAddedInfos = new List<DesktopIconInfo>();
            foreach (var ic in newlyCovered)
            {
                Point livePos;
                var updated = ic;
                if (_controller.TryGetLiveIconPosition(ic.Identity, out livePos))
                {
                    int shiftX = livePos.X - ic.ClientPosition.X;
                    int shiftY = livePos.Y - ic.ClientPosition.Y;
                    if (shiftX != 0 || shiftY != 0)
                    {
                        updated.ClientPosition = livePos;
                        updated.ScreenBounds.Offset(shiftX, shiftY);
                        updated.IconBounds.Offset(shiftX, shiftY);
                        updated.LabelBounds.Offset(shiftX, shiftY);
                    }
                }
                int hc = updated.GridCol(grid);
                int hr = updated.GridRow(grid);
                if (!proposed.IsInRequiredFootprint(hc, hr))
                {
                    blockedCells.Add(keyOf(hc, hr));
                    continue;
                }
                var tr = new LiveOutsiderTrack
                {
                    OriginalInfo = updated,
                    Index = updated.Index,
                    HomeCol = hc,
                    HomeRow = hr,
                    HomeClientPos = updated.ClientPosition,
                    TargetCol = hc,
                    TargetRow = hr,
                    TargetClientPos = updated.ClientPosition,
                    CurX = updated.ClientPosition.X,
                    CurY = updated.ClientPosition.Y,
                    LastSentClientPos = updated.ClientPosition
                };
                _liveOutsiderTracks[updated.Identity] = tr;
                _liveOutsiderOrder.Add(tr);
                needNewDest.Add(tr);
                newlyAddedInfos.Add(updated);
            }

            if (needNewDest.Count > 0)
            {
                Rectangle[] areas = workAreas != null && workAreas.Length > 0 ? workAreas : MonitorGrid.GetAreas(grid);
                foreach (var tr in needNewDest)
                {
                    Point refPt = new Point(
                        tr.OriginalInfo.ScreenBounds.Left + tr.OriginalInfo.ScreenBounds.Width / 2,
                        tr.OriginalInfo.ScreenBounds.Top + tr.OriginalInfo.ScreenBounds.Height / 2);
                    Point destCell;
                    if (FindNearestFreeOutsideCell(proposedFences, refPt, areas, grid, blockedCells, out destCell))
                    {
                        blockedCells.Add(keyOf(destCell.X, destCell.Y));
                        tr.TargetCol = destCell.X;
                        tr.TargetRow = destCell.Y;
                        tr.TargetClientPos = new Point(
                            tr.HomeClientPos.X + (destCell.X - tr.HomeCol) * grid.CellWidth,
                            tr.HomeClientPos.Y + (destCell.Y - tr.HomeRow) * grid.CellHeight);
                    }
                    else
                    {
                        _liveOutsiderBlocked = true;
                    }
                }
            }

            if (_liveOutsiderOrder.Count == 0 || !startTimer)
                return;

            bool anyNeedMove = false;
            foreach (var tr in _liveOutsiderOrder)
            {
                if (tr.LastSentClientPos != tr.TargetClientPos ||
                    Math.Abs(tr.TargetClientPos.X - tr.CurX) >= 1.0 ||
                    Math.Abs(tr.TargetClientPos.Y - tr.CurY) >= 1.0 ||
                    Math.Abs(tr.VelX) >= 16.0 || Math.Abs(tr.VelY) >= 16.0)
                {
                    anyNeedMove = true;
                    break;
                }
            }
            if (!anyNeedMove) return;

            if (!_liveOutsiderSnapSuspended)
            {
                AcquireFreeIconMoveMode(grid.SnapToGridEnabled);
                _liveOutsiderSnapSuspended = true;
            }
            // Verify ONLY newly added tracks in O(1) when previously verified tracks remain valid!
            int curLvCount = _controller.GetDesktopItemCount();
            if (!_liveOutsiderDirectValid || curLvCount != _liveOutsiderExpectedItemCount)
            {
                var allInfos = new List<DesktopIconInfo>(_liveOutsiderOrder.Count);
                foreach (var tr in _liveOutsiderOrder) allInfos.Add(tr.OriginalInfo);
                _liveOutsiderExpectedItemCount = curLvCount;
                _liveOutsiderDirectValid = _controller.VerifyMemberIndices(allInfos);
            }
            else if (newlyAddedInfos.Count > 0)
            {
                if (!_controller.VerifyMemberIndices(newlyAddedInfos))
                    _liveOutsiderDirectValid = false;
            }

            if (_liveOutsiderTimer == null)
            {
                _liveOutsiderTimer = new Timer { Interval = 16 };
                _liveOutsiderTimer.Tick += OnLiveOutsiderTimerTick;
            }
            if (!_liveOutsiderHighResHeld)
            {
                NativeMethods.AcquireHighResTimer();
                _liveOutsiderHighResHeld = true;
            }
            if (!_liveOutsiderTimer.Enabled)
            {
                _liveOutsiderWatch.Restart();
                _liveOutsiderLastMs = 0;
                _liveOutsiderTimer.Start();
                // Immediate frame-0 launch so conflicting icons begin gliding aside on the exact grid-step event!
                StepLiveDragOutsiders(0.016);
            }
            else
            {
                PumpLiveDragOutsiderAnimation();
            }
        }

        internal void PumpLiveDragOutsiderAnimation()
        {
            if (_liveOutsiderTimer == null || !_liveOutsiderTimer.Enabled || _liveOutsiderWatch == null) return;
            double nowMs = _liveOutsiderWatch.Elapsed.TotalMilliseconds;
            double elapsedMs = nowMs - _liveOutsiderLastMs;
            if (elapsedMs < 15.0) return;
            _liveOutsiderLastMs = nowMs;
            StepLiveDragOutsiders(Math.Min(0.04, elapsedMs / 1000.0));
        }

        private void OnLiveOutsiderTimerTick(object sender, EventArgs e)
        {
            if (!DesktopReady || !_isMutatingFence || _liveOutsiderOrder == null || _liveOutsiderOrder.Count == 0)
            {
                StopLiveOutsiderTimer();
                return;
            }
            double nowMs = _liveOutsiderWatch.Elapsed.TotalMilliseconds;
            double dt = Math.Min(0.04, Math.Max(0.004, (nowMs - _liveOutsiderLastMs) / 1000.0));
            _liveOutsiderLastMs = nowMs;
            StepLiveDragOutsiders(dt);
        }

        internal void StepLiveDragOutsiders(double dt)
        {
            if (_liveOutsiderOrder == null || _liveOutsiderOrder.Count == 0 || !CanCommitToCurrentDesktop())
            {
                StopLiveOutsiderTimer();
                return;
            }
            const double omega = 28.0; // Crisp, slightly faster than card drag omega=20.0 so icons part smoothly ahead of the card!
            bool allSettled = true;
            var directMoves = new List<KeyValuePair<int, Point>>(_liveOutsiderOrder.Count);
            var pidlMoves = new List<KeyValuePair<string, Point>>(_liveOutsiderOrder.Count);
            var dirtyRects = new List<Rectangle>(_liveOutsiderOrder.Count * 2);

            foreach (var tr in _liveOutsiderOrder)
            {
                FenceChromeForm.StepCriticallyDampedSpring(ref tr.CurX, ref tr.VelX, tr.TargetClientPos.X, omega, dt);
                FenceChromeForm.StepCriticallyDampedSpring(ref tr.CurY, ref tr.VelY, tr.TargetClientPos.Y, omega, dt);

                bool settled =
                    Math.Abs(tr.TargetClientPos.X - tr.CurX) < 1.0 && Math.Abs(tr.VelX) < 16.0 &&
                    Math.Abs(tr.TargetClientPos.Y - tr.CurY) < 1.0 && Math.Abs(tr.VelY) < 16.0;
                if (!settled) allSettled = false;

                Point next = settled ? tr.TargetClientPos : new Point((int)Math.Round(tr.CurX), (int)Math.Round(tr.CurY));
                if (settled)
                {
                    tr.CurX = tr.TargetClientPos.X;
                    tr.CurY = tr.TargetClientPos.Y;
                    tr.VelX = 0;
                    tr.VelY = 0;
                }
                if (next != tr.LastSentClientPos)
                {
                    Point prev = tr.LastSentClientPos;
                    tr.LastSentClientPos = next;
                    tr.EverMoved = true;
                    if (tr.Index >= 0)
                        directMoves.Add(new KeyValuePair<int, Point>(tr.Index, next));
                    pidlMoves.Add(new KeyValuePair<string, Point>(tr.OriginalInfo.Identity, next));
                    AddIconDirtyClientRects(dirtyRects, prev, next, _lastGridMetrics);
                }
            }

            if (directMoves.Count > 0 || pidlMoves.Count > 0)
            {
                if (_liveOutsiderDirectValid && directMoves.Count > 0 && _controller.GetDesktopItemCount() == _liveOutsiderExpectedItemCount)
                    _controller.MoveIconsDirectByIndex(directMoves, dirtyRects);
                else if (pidlMoves.Count > 0)
                    _controller.MoveIconsBatch(pidlMoves, _lastGridMetrics.CellWidth > 0 ? (DesktopGridMetrics?)_lastGridMetrics : null);
            }

            if (allSettled)
                StopLiveOutsiderTimer();
        }

        internal void RollbackLiveDragOutsiders(bool animateReturn = false)
        {
            StopLiveOutsiderTimer();
            if (_liveOutsiderOrder == null || _liveOutsiderOrder.Count == 0)
            {
                ClearLiveDragOutsidersState();
                return;
            }
            var movedTracks = new List<LiveOutsiderTrack>();
            foreach (var tr in _liveOutsiderOrder)
            {
                if (tr.EverMoved || tr.LastSentClientPos != tr.HomeClientPos)
                    movedTracks.Add(tr);
            }
            if (movedTracks.Count > 0 && CanCommitToCurrentDesktop())
            {
                if (animateReturn && !_exiting)
                {
                    var returnTracks = new List<IconSlideTrack>();
                    var settledHome = new List<KeyValuePair<string, Point>>();
                    foreach (var tr in movedTracks)
                    {
                        bool alreadyHome = Math.Abs(tr.HomeClientPos.X - tr.CurX) < 1.5 &&
                            Math.Abs(tr.HomeClientPos.Y - tr.CurY) < 1.5 &&
                            tr.LastSentClientPos == tr.HomeClientPos;
                        if (alreadyHome)
                        {
                            settledHome.Add(new KeyValuePair<string, Point>(tr.OriginalInfo.Identity, tr.HomeClientPos));
                        }
                        else
                        {
                            returnTracks.Add(new IconSlideTrack
                            {
                                IconInfo = tr.OriginalInfo,
                                StartPos = tr.LastSentClientPos,
                                TargetPos = tr.HomeClientPos,
                                LastSentPos = tr.LastSentClientPos,
                                CurX = tr.CurX,
                                CurY = tr.CurY,
                                VelX = tr.VelX,
                                VelY = tr.VelY,
                                UseSpring = true
                            });
                        }
                    }
                    if (settledHome.Count > 0)
                        _controller.MoveIconsBatch(settledHome);
                    if (returnTracks.Count > 0)
                    {
                        _pendingDropOutsiderTracks = returnTracks;
                        _pendingDropSnapEnabled = _lastGridMetrics.SnapToGridEnabled;
                    }
                }
                else
                {
                    var directHome = new List<KeyValuePair<int, Point>>(movedTracks.Count);
                    var pidlHome = new List<KeyValuePair<string, Point>>(movedTracks.Count);
                    foreach (var tr in movedTracks)
                    {
                        if (tr.Index >= 0) directHome.Add(new KeyValuePair<int, Point>(tr.Index, tr.HomeClientPos));
                        pidlHome.Add(new KeyValuePair<string, Point>(tr.OriginalInfo.Identity, tr.HomeClientPos));
                    }
                    if (_liveOutsiderDirectValid && directHome.Count > 0 && _controller.GetDesktopItemCount() == _liveOutsiderExpectedItemCount)
                        _controller.MoveIconsDirectByIndex(directHome);
                    if (pidlHome.Count > 0)
                        _controller.MoveIconsBatch(pidlHome);
                }
            }
            ClearLiveDragOutsidersState();
        }

        /// <summary>
        /// Unified collision-free atomic commit at the end of a card resize (eliminates ALL member <-> outsider
        /// and member <-> member CDefView collisions, including fast expand/shrink zigzag &amp; cyclic swaps!):
        ///   1. Combines ALL moved fence members + ALL moved outsiders (settled AND still-gliding!) into ONE
        ///      topologically sorted, self-healing MoveIconsBatch(unifiedPidlMoves, grid, unifiedStarts) inside WM_SETREDRAW(0).
        ///   2. Restores live visual spring pixels for still-gliding outsiders before WM_SETREDRAW(1) so they finish
        ///      gliding smoothly with zero visual jump while CDefView already holds mutually disjoint slots!
        /// Returns false (and rolls back) if the desktop has zero free outside slots for a covered icon.
        /// </summary>
        internal bool CommitLiveResizeOutsiders(
            FenceChromeForm form,
            List<DesktopIconInfo> capturedMembers,
            DesktopGridMetrics grid,
            Rectangle[] workAreas,
            bool allowSlideHandoff,
            out bool usedLivePlan,
            List<KeyValuePair<string, Point>> memberPidlMoves = null,
            Dictionary<string, Point> memberLogicalStarts = null,
            Dictionary<string, Point> memberFinalCells = null)
        {
            usedLivePlan = false;
            _pendingDropOutsiderTracks = null;
            _pendingDropSnapEnabled = false;
            StopLiveOutsiderTimer();
            if (!CanCommitToCurrentDesktop() || !_isMutatingFence || !_canMoveMembers || form == null)
            {
                RollbackLiveDragOutsiders(false);
                if (memberPidlMoves != null && memberPidlMoves.Count > 0)
                    CommitResizeIconsFinal(null, memberPidlMoves, memberFinalCells, false, memberLogicalStarts);
                return true;
            }

            if (_dragDesktop == null || !_controller.HasShellItemCount(_dragDesktop.Count))
            {
                RollbackLiveDragOutsiders(false);
                if (memberPidlMoves != null && memberPidlMoves.Count > 0)
                    CommitResizeIconsFinal(null, memberPidlMoves, memberFinalCells, false, memberLogicalStarts);
                return true;
            }

            UpdateLiveDragOutsiders(
                form, capturedMembers,
                form.Config.OuterCol, form.Config.OuterRow,
                form.Config.OuterCols, form.Config.OuterRows,
                workAreas, grid, false, true);

            if (_liveOutsiderBlocked)
            {
                RollbackLiveDragOutsiders(false);
                return false;
            }

            usedLivePlan = true;
            var outsiderTracks = new List<IconSlideTrack>();
            var unifiedPidlMoves = new List<KeyValuePair<string, Point>>();
            var unifiedLogicalStarts = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
            var glidingVisualRestore = new List<KeyValuePair<int, Point>>();
            var expelledUpdates = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);

            if (_liveOutsiderOrder != null && _liveOutsiderOrder.Count > 0)
            {
                foreach (var tr in _liveOutsiderOrder)
                {
                    _knownIconCells[tr.OriginalInfo.Identity] = new Point(tr.TargetCol, tr.TargetRow);
                    int sx = tr.TargetClientPos.X - tr.HomeClientPos.X;
                    int sy = tr.TargetClientPos.Y - tr.HomeClientPos.Y;
                    expelledUpdates[tr.OriginalInfo.Identity] = new Point(sx, sy);

                    bool alreadySettled =
                        Math.Abs(tr.TargetClientPos.X - tr.CurX) < 1.5 &&
                        Math.Abs(tr.TargetClientPos.Y - tr.CurY) < 1.5 &&
                        tr.LastSentClientPos == tr.TargetClientPos;
                    if (tr.EverMoved || sx != 0 || sy != 0)
                    {
                        unifiedPidlMoves.Add(new KeyValuePair<string, Point>(tr.OriginalInfo.Identity, tr.TargetClientPos));
                        unifiedLogicalStarts[tr.OriginalInfo.Identity] = tr.HomeClientPos;
                    }
                    if (!alreadySettled && allowSlideHandoff && !_exiting)
                    {
                        if (tr.Index >= 0)
                            glidingVisualRestore.Add(new KeyValuePair<int, Point>(tr.Index, tr.LastSentClientPos));
                        outsiderTracks.Add(new IconSlideTrack
                        {
                            IconInfo = tr.OriginalInfo,
                            StartPos = tr.LastSentClientPos,
                            TargetPos = tr.TargetClientPos,
                            LastSentPos = tr.LastSentClientPos,
                            CurX = tr.CurX,
                            CurY = tr.CurY,
                            VelX = tr.VelX,
                            VelY = tr.VelY,
                            UseSpring = true
                        });
                    }
                }
            }

            if (memberPidlMoves != null && memberPidlMoves.Count > 0)
            {
                for (int i = 0; i < memberPidlMoves.Count; i++)
                    unifiedPidlMoves.Add(memberPidlMoves[i]);
                if (memberLogicalStarts != null)
                {
                    foreach (var kv in memberLogicalStarts)
                        unifiedLogicalStarts[kv.Key] = kv.Value;
                }
            }

            if (unifiedPidlMoves.Count > 0)
            {
                bool directOk = _liveOutsiderDirectValid && _controller.GetDesktopItemCount() == _liveOutsiderExpectedItemCount;
                _controller.SetListViewRedraw(false);
                try
                {
                    if (glidingVisualRestore.Count > 0 && grid.SnapToGridEnabled)
                        _controller.SuspendSnapToGrid();
                    _controller.MoveIconsBatch(unifiedPidlMoves, grid, unifiedLogicalStarts);
                    if (directOk && glidingVisualRestore.Count > 0)
                        _controller.MoveIconsDirectByIndex(glidingVisualRestore);
                }
                finally
                {
                    _controller.SetListViewRedraw(true);
                    _controller.FlushDesktopPaint();
                }
            }

            ApplyResizeCommittedPositions(memberPidlMoves, memberFinalCells);

            if (_inputSnapshot != null && _inputSnapshot.Count > 0 && expelledUpdates.Count > 0)
            {
                for (int i = 0; i < _inputSnapshot.Count; i++)
                {
                    var ic = _inputSnapshot[i];
                    Point shift;
                    if (!string.IsNullOrEmpty(ic.Identity) && expelledUpdates.TryGetValue(ic.Identity, out shift) &&
                        (shift.X != 0 || shift.Y != 0))
                    {
                        ic.ClientPosition.Offset(shift);
                        ic.ScreenBounds.Offset(shift);
                        ic.IconBounds.Offset(shift);
                        ic.LabelBounds.Offset(shift);
                        _inputSnapshot[i] = ic;
                    }
                }
            }

            if (outsiderTracks.Count > 0 && !_exiting)
            {
                _pendingDropOutsiderTracks = outsiderTracks;
                _pendingDropSnapEnabled = grid.SnapToGridEnabled;
            }

            ClearLiveDragOutsidersState();
            _lastDropClean = true;
            return true;
        }

        internal bool CommitRigidDragDrop(
            FenceChromeForm form,
            List<DesktopIconInfo> capturedMembers,
            DesktopGridMetrics grid,
            Rectangle[] workAreas,
            int startCol, int startRow,
            int targetCol, int targetRow,
            bool clearOutsiders,
            Rectangle oldFenceBounds,
            out bool snapRestored)
        {
            snapRestored = false;
            _pendingDropOutsiderTracks = null;
            _pendingDropSnapEnabled = false;
            StopLiveOutsiderTimer();
            if (!CanCommitToCurrentDesktop() || !_isMutatingFence || !_canMoveMembers || form == null)
            {
                RollbackLiveDragOutsiders(false);
                return false;
            }

            int dCol = targetCol - startCol;
            int dRow = targetRow - startRow;
            int dx = dCol * grid.CellWidth;
            int dy = dRow * grid.CellHeight;

            bool committed = true;
            bool plannedOutsidersFromSnapshot = false;
            var outsiderTracks = new List<IconSlideTrack>();
            var unifiedPidlMoves = new List<KeyValuePair<string, Point>>();
            var unifiedLogicalStarts = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
            var glidingVisualRestore = new List<KeyValuePair<int, Point>>();
            var expelledUpdates = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);

            _controller.SetListViewRedraw(false);
            try
            {
                // 1. Reconcile any live-evicted outsiders with the exact final drop spot:
                //    - Commit ALL moved outsiders + fence members in ONE collision-free topological COM batch
                //      so no still-gliding outsider can bounce a landing member or another outsider in CDefView!
                //    - Restore live spring pixels for still-gliding outsiders before WM_SETREDRAW(1) so they
                //      seamlessly finish gliding via StartIconSlideAnimation with zero visual jump.
                bool usedLiveOutsiderPlan = false;
                if (clearOutsiders && (dCol != 0 || dRow != 0) &&
                    _dragDesktop != null && _controller.HasShellItemCount(_dragDesktop.Count))
                {
                    UpdateLiveDragOutsiders(form, capturedMembers, targetCol, targetRow, workAreas, grid, false);
                    if (_liveOutsiderBlocked)
                    {
                        committed = false;
                        dCol = 0; dRow = 0; dx = 0; dy = 0;
                    }
                    else
                    {
                        usedLiveOutsiderPlan = true;
                        plannedOutsidersFromSnapshot = true;
                        if (_liveOutsiderOrder != null && _liveOutsiderOrder.Count > 0)
                        {
                            foreach (var tr in _liveOutsiderOrder)
                            {
                                _knownIconCells[tr.OriginalInfo.Identity] = new Point(tr.TargetCol, tr.TargetRow);
                                int sx = tr.TargetClientPos.X - tr.HomeClientPos.X;
                                int sy = tr.TargetClientPos.Y - tr.HomeClientPos.Y;
                                expelledUpdates[tr.OriginalInfo.Identity] = new Point(sx, sy);

                                bool alreadySettled =
                                    Math.Abs(tr.TargetClientPos.X - tr.CurX) < 1.5 &&
                                    Math.Abs(tr.TargetClientPos.Y - tr.CurY) < 1.5 &&
                                    tr.LastSentClientPos == tr.TargetClientPos;
                                if (tr.EverMoved || sx != 0 || sy != 0)
                                {
                                    unifiedPidlMoves.Add(new KeyValuePair<string, Point>(tr.OriginalInfo.Identity, tr.TargetClientPos));
                                    unifiedLogicalStarts[tr.OriginalInfo.Identity] = tr.HomeClientPos;
                                }
                                if (!alreadySettled)
                                {
                                    if (tr.Index >= 0)
                                        glidingVisualRestore.Add(new KeyValuePair<int, Point>(tr.Index, tr.LastSentClientPos));
                                    outsiderTracks.Add(new IconSlideTrack
                                    {
                                        IconInfo = tr.OriginalInfo,
                                        StartPos = tr.LastSentClientPos,
                                        TargetPos = tr.TargetClientPos,
                                        LastSentPos = tr.LastSentClientPos,
                                        CurX = tr.CurX,
                                        CurY = tr.CurY,
                                        VelX = tr.VelX,
                                        VelY = tr.VelY,
                                        UseSpring = true
                                    });
                                }
                            }
                        }
                    }
                }

                if (!committed)
                {
                    RollbackLiveDragOutsiders(false);
                    outsiderTracks.Clear();
                    unifiedPidlMoves.Clear();
                    unifiedLogicalStarts.Clear();
                    glidingVisualRestore.Clear();
                    expelledUpdates.Clear();
                }
                else if (clearOutsiders && (dCol != 0 || dRow != 0) && !usedLiveOutsiderPlan)
                {
                    // Fallback outsider check if desktop item count changed mid-drag (e.g., file created during drag)
                    RollbackLiveDragOutsiders(false);
                    var all = _controller.GetAllIcons(true);
                    if (_controller.SnapshotComplete)
                    {
                        bool blocked;
                        PlanLandingOutsiders(form, capturedMembers, all, grid, workAreas, targetCol, targetRow, dCol, dRow,
                            outsiderTracks, expelledUpdates, out blocked);
                        if (blocked)
                        {
                            committed = false;
                            outsiderTracks.Clear();
                            expelledUpdates.Clear();
                            dCol = 0; dRow = 0; dx = 0; dy = 0;
                        }
                        else if (outsiderTracks.Count > 0)
                        {
                            var fallbackInfos = new List<DesktopIconInfo>(outsiderTracks.Count);
                            foreach (var tr in outsiderTracks)
                            {
                                unifiedPidlMoves.Add(new KeyValuePair<string, Point>(tr.IconInfo.Identity, tr.TargetPos));
                                unifiedLogicalStarts[tr.IconInfo.Identity] = tr.StartPos;
                                fallbackInfos.Add(tr.IconInfo);
                                if (tr.IconInfo.Index >= 0)
                                    glidingVisualRestore.Add(new KeyValuePair<int, Point>(tr.IconInfo.Index, tr.StartPos));
                            }
                            if (!_controller.VerifyMemberIndices(fallbackInfos))
                                glidingVisualRestore.Clear();
                        }
                    }
                }

                // 2. Append fence members into the SAME unified topological batch ONLY when the fence actually moved!
                if (capturedMembers != null && capturedMembers.Count > 0 && (dCol != 0 || dRow != 0))
                {
                    var ordered = capturedMembers.Count > 1
                        ? capturedMembers.OrderByDescending(m => (long)m.ClientPosition.X * dx + (long)m.ClientPosition.Y * dy).ToList()
                        : capturedMembers;
                    foreach (var mem in ordered)
                    {
                        Point targetPt = new Point(mem.ClientPosition.X + dx, mem.ClientPosition.Y + dy);
                        unifiedPidlMoves.Add(new KeyValuePair<string, Point>(mem.Identity, targetPt));
                        unifiedLogicalStarts[mem.Identity] = mem.ClientPosition;
                    }
                }

                if (outsiderTracks.Count > 0 && !_exiting && grid.SnapToGridEnabled)
                    _controller.SuspendSnapToGrid();

                if (unifiedPidlMoves.Count > 0)
                {
                    _controller.MoveIconsBatch(unifiedPidlMoves, grid, unifiedLogicalStarts);
                    bool restoreOk = glidingVisualRestore.Count > 0 && !_exiting &&
                        (!usedLiveOutsiderPlan || (_liveOutsiderDirectValid && _controller.GetDesktopItemCount() == _liveOutsiderExpectedItemCount));
                    if (restoreOk)
                        _controller.MoveIconsDirectByIndex(glidingVisualRestore);
                }

                // 3. Hand off any still-gliding outsiders to smooth 60 Hz StartIconSlideAnimation; otherwise restore SnapToGrid!
                if (outsiderTracks.Count > 0 && !_exiting)
                {
                    _pendingDropOutsiderTracks = outsiderTracks;
                    _pendingDropSnapEnabled = grid.SnapToGridEnabled;
                }
                else
                {
                    snapRestored = _controller.RestoreSnapToGrid();
                }
            }
            finally
            {
                ClearLiveDragOutsidersState();
                _controller.SetListViewRedraw(true);
            }

            // Update known cells AND _inputSnapshot so an immediate follow-up drag sees exact updated coordinates
            // for BOTH members AND any live-evicted outsiders (works for both Icon Fences and Widget Cards!).
            if (committed && (dCol != 0 || dRow != 0))
            {
                var movedMap = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
                if (capturedMembers != null)
                {
                    foreach (var mem in capturedMembers)
                    {
                        _knownIconCells[mem.Identity] = new Point(mem.GridCol(grid) + dCol, mem.GridRow(grid) + dRow);
                        movedMap[mem.Identity] = new Point(dx, dy);
                    }
                }
                if (_inputSnapshot != null && _inputSnapshot.Count > 0 && (movedMap.Count > 0 || expelledUpdates.Count > 0))
                {
                    for (int i = 0; i < _inputSnapshot.Count; i++)
                    {
                        var ic = _inputSnapshot[i];
                        Point shift;
                        if (movedMap.TryGetValue(ic.Identity, out shift))
                        {
                            ic.ClientPosition.Offset(shift);
                            ic.ScreenBounds.Offset(shift);
                            ic.IconBounds.Offset(shift);
                            ic.LabelBounds.Offset(shift);
                            _inputSnapshot[i] = ic;
                        }
                        else if (expelledUpdates.TryGetValue(ic.Identity, out shift))
                        {
                            ic.ClientPosition.Offset(shift);
                            ic.ScreenBounds.Offset(shift);
                            ic.IconBounds.Offset(shift);
                            ic.LabelBounds.Offset(shift);
                            _inputSnapshot[i] = ic;
                        }
                    }
                }
            }

            if (committed && (dCol != 0 || dRow != 0))
                _controller.FlushDesktopPaint(form.Bounds, oldFenceBounds.IsEmpty ? null : new[] { oldFenceBounds });

            _lastDropClean = committed && ((dCol == 0 && dRow == 0) || plannedOutsidersFromSnapshot);
            return committed;
        }

        private bool TryPlanLandingOutsidersFromSnapshot(
            FenceChromeForm form,
            List<DesktopIconInfo> capturedMembers,
            List<DesktopIconInfo> desktopSnapshot,
            DesktopGridMetrics grid,
            Rectangle[] workAreas,
            int targetCol, int targetRow,
            int dCol, int dRow,
            List<IconSlideTrack> outsiderTracks,
            Dictionary<string, Point> expelledUpdates,
            out bool blocked)
        {
            blocked = false;
            var memberIds = new HashSet<string>(
                capturedMembers != null ? capturedMembers.Select(c => c.Identity) : Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);

            var liveDesktop = new List<DesktopIconInfo>(desktopSnapshot.Count);
            foreach (var ic in desktopSnapshot)
            {
                if (memberIds.Contains(ic.Identity)) continue;
                Point livePos;
                if (!_controller.TryGetLiveIconPosition(ic.Identity, out livePos))
                    return false;
                var updated = ic;
                int shiftX = livePos.X - ic.ClientPosition.X;
                int shiftY = livePos.Y - ic.ClientPosition.Y;
                if (shiftX != 0 || shiftY != 0)
                {
                    updated.ClientPosition = livePos;
                    updated.ScreenBounds.Offset(shiftX, shiftY);
                    updated.IconBounds.Offset(shiftX, shiftY);
                    updated.LabelBounds.Offset(shiftX, shiftY);
                }
                liveDesktop.Add(updated);
            }

            PlanLandingOutsiders(form, capturedMembers, liveDesktop, grid, workAreas, targetCol, targetRow, dCol, dRow,
                outsiderTracks, expelledUpdates, out blocked);
            return true;
        }

        private void PlanLandingOutsiders(
            FenceChromeForm form,
            List<DesktopIconInfo> capturedMembers,
            List<DesktopIconInfo> desktopItems,
            DesktopGridMetrics grid,
            Rectangle[] workAreas,
            int targetCol, int targetRow,
            int dCol, int dRow,
            List<IconSlideTrack> outsiderTracks,
            Dictionary<string, Point> expelledUpdates,
            out bool blocked)
        {
            blocked = false;
            var memberIds = new HashSet<string>(
                capturedMembers != null ? capturedMembers.Select(c => c.Identity) : Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);

            var proposed = new FenceConfig
            {
                Id = form.Config.Id,
                OuterCol = targetCol,
                OuterRow = targetRow,
                OuterCols = form.Config.OuterCols,
                OuterRows = form.Config.OuterRows
            };
            var proposedFences = new List<FenceConfig>(Config.Fences.Count);
            var otherFences = new List<FenceConfig>(Config.Fences.Count);
            var otherMemberIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in Config.Fences)
            {
                if (string.Equals(f.Id, form.Config.Id, StringComparison.Ordinal))
                {
                    proposedFences.Add(proposed);
                }
                else
                {
                    proposedFences.Add(f);
                    otherFences.Add(f);
                    foreach (string mid in f.MemberIconIds)
                        otherMemberIds.Add(mid);
                }
            }

            Func<int, int, long> keyOf = (c, r) => (((long)c) << 32) | (uint)r;
            var occupied = new HashSet<long>();
            var memberDestCells = new HashSet<long>();
            if (capturedMembers != null)
            {
                foreach (var mem in capturedMembers)
                {
                    long k = keyOf(mem.GridCol(grid) + dCol, mem.GridRow(grid) + dRow);
                    occupied.Add(k);
                    memberDestCells.Add(k);
                }
            }

            var outsiders = new List<DesktopIconInfo>();
            foreach (var ic in desktopItems)
            {
                if (memberIds.Contains(ic.Identity)) continue;
                int c = ic.GridCol(grid);
                int r = ic.GridRow(grid);
                // Only icons inside this fence's required footprint (InnerRect + top title bar + bottom rim)
                // conflict with the drop; icons sitting in the adaptive left/right side columns (whether loose
                // desktop icons or flush neighbor members) stay calmly in place as our side border adapts to compact!
                bool insideOtherInner = otherFences.Any(o => o.IsInInnerRect(c, r));
                bool ownedByOther = !string.IsNullOrEmpty(ic.Identity) && otherMemberIds.Contains(ic.Identity);
                if (proposed.IsInRequiredFootprint(c, r) && !insideOtherInner && !ownedByOther)
                    outsiders.Add(ic);
                else
                    occupied.Add(keyOf(c, r));
            }

            if (outsiders.Count == 0) return;

            Rectangle[] areas = workAreas != null && workAreas.Length > 0 ? workAreas : MonitorGrid.GetAreas(grid);
            var plannedTracks = new List<IconSlideTrack>(outsiders.Count);
            var plannedCells = new List<KeyValuePair<string, Point>>(outsiders.Count);
            var plannedShifts = new List<KeyValuePair<string, Point>>(outsiders.Count);
            foreach (var ic in outsiders)
            {
                int curCol = ic.GridCol(grid);
                int curRow = ic.GridRow(grid);
                Point refPt = new Point(
                    ic.ScreenBounds.Left + ic.ScreenBounds.Width / 2,
                    ic.ScreenBounds.Top + ic.ScreenBounds.Height / 2);
                Point destCell;
                if (FindNearestFreeOutsideCell(proposedFences, refPt, areas, grid, occupied, out destCell))
                {
                    occupied.Add(keyOf(destCell.X, destCell.Y));
                    int sx = (destCell.X - curCol) * grid.CellWidth;
                    int sy = (destCell.Y - curRow) * grid.CellHeight;
                    Point targetPt = new Point(ic.ClientPosition.X + sx, ic.ClientPosition.Y + sy);
                    plannedTracks.Add(new IconSlideTrack
                    {
                        IconInfo = ic,
                        StartPos = ic.ClientPosition,
                        TargetPos = targetPt,
                        LastSentPos = ic.ClientPosition
                    });
                    plannedCells.Add(new KeyValuePair<string, Point>(ic.Identity, destCell));
                    plannedShifts.Add(new KeyValuePair<string, Point>(ic.Identity, new Point(sx, sy)));
                }
                else if (memberDestCells.Contains(keyOf(curCol, curRow)))
                {
                    // Desktop has zero free outside slots to move an outsider off a member's cell -> abort safely!
                    blocked = true;
                    return;
                }
            }
            if (plannedTracks.Count > 0)
            {
                outsiderTracks.AddRange(plannedTracks);
                foreach (var kv in plannedCells) _knownIconCells[kv.Key] = kv.Value;
                foreach (var kv in plannedShifts) expelledUpdates[kv.Key] = kv.Value;
            }
        }

        public void EndFenceMutation(FenceChromeForm mutatedForm, bool enforce = true, bool gridDrop = false)
        {
            if (_liveOutsiderOrder != null && _liveOutsiderOrder.Count > 0)
                RollbackLiveDragOutsiders(false);
            else
                ClearLiveDragOutsidersState();
            var pendingTracks = _pendingDropOutsiderTracks;
            bool pendingSnap = _pendingDropSnapEnabled;
            _pendingDropOutsiderTracks = null;
            _pendingDropSnapEnabled = false;
            try
            {
                if (!_exiting)
                {
                    ClearPostSwitchGuard();
                    if (mutatedForm != null && _lastGridMetrics.CellWidth > 0)
                        SyncActiveProfileFromFinalCells(_inputSnapshot, _knownIconCells, _lastGridMetrics, true);
                    SaveConfig();
                }
                if (enforce && DesktopReady)
                    EnforceAllRules(false, true, gridDrop);
            }
            finally
            {
                _dragDesktop = null;
                _canMoveMembers = false;
                _resizeIndicesValid = false;
                _isMutatingFence = false;
                bool cleanDrop = _lastDropClean && !enforce;
                _lastDropClean = false;
                if (!cleanDrop)
                    _desktopDirty = true;
                else if (_sessionClock != null)
                    _lastSnapshotRefreshMs = _sessionClock.ElapsedMilliseconds;
                if (pendingTracks != null && pendingTracks.Count > 0 && CanCommitToCurrentDesktop())
                {
                    if (!_exiting)
                    {
                        StartIconSlideAnimation(pendingTracks, pendingSnap);
                    }
                    else
                    {
                        var immediate = new List<KeyValuePair<string, Point>>(pendingTracks.Count);
                        foreach (var tr in pendingTracks)
                            immediate.Add(new KeyValuePair<string, Point>(tr.IconInfo.Identity, tr.TargetPos));
                        _controller.MoveIconsBatch(immediate);
                        ReleaseFreeIconMoveModeIfIdle();
                    }
                }
                else
                {
                    ReleaseFreeIconMoveModeIfIdle();
                }
                EnsureChromeAboveDesktop(false);
            }
        }

        private void InitializeKnownIconsAndEnforce()
        {
            var icons = _controller.GetAllIcons();
            if (!_controller.SnapshotComplete) return;
            var m = _controller.GetGridMetrics(icons);
            _knownIconCells.Clear();
            foreach (var ic in icons)
            {
                _knownIconCells[ic.Identity] = new Point(ic.GridCol(m), ic.GridRow(m));
            }
            EnforceAllRules(false, false);
        }

        internal void SyncWatchTimerInterval(bool activeDesktop)
        {
            if (_watchTimer == null || _exiting) return;
            int desired = activeDesktop ? 350 : 1500;
            if (_watchTimer.Interval != desired)
                _watchTimer.Interval = desired;
        }

        private bool IsForegroundDesktopShell()
        {
            if (!_controller.IsOutOfProcessHost()) return true;
            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg == IntPtr.Zero) return true;
            if (fg == _controller.DesktopOwner || fg == _controller.DefView || fg == _controller.ListView)
                return true;
            if (IsOwnOverlayWindow(fg)) return true;
            var sb = new System.Text.StringBuilder(64);
            if (NativeMethods.GetClassName(fg, sb, sb.Capacity) > 0)
            {
                string cls = sb.ToString();
                return cls == "Progman" || cls == "WorkerW" || cls == "SHELLDLL_DefView" ||
                       cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd";
            }
            return false;
        }

        private void OnWatchTimerTick(object sender, EventArgs e)
        {
            if (_exiting) return;
            if (_exitAfterInteraction)
            {
                ExitApplication();
                return;
            }
            RetryPendingSave();
            FlushWinDDiagIfDue(false);
            RefreshDesktopHostHandles(false);
            bool anyInteracting = false;
            foreach (var form in _forms.Values)
            {
                if (form != null && !form.IsDisposed && form.IsInteracting)
                {
                    anyInteracting = true;
                    break;
                }
            }
            if (anyInteracting)
            {
                foreach (var form in _forms.Values.ToList()) form.RecoverMissedMouseUp();
            }
            if (_displaySwitchPending) return;
            if (!DesktopReady || _isMutatingFence || _isEnforcing || _isAnimatingIcons || _isDrawingRegion || _forms.Count == 0)
                return;

            bool shouldBeVisible = !_fencesHiddenByUser && _controller.IsDesktopVisible();
            if (shouldBeVisible != _lastDesktopVisible)
                SyncDesktopVisibility();
            else if (shouldBeVisible)
                EnsureChromeAboveDesktop(false, "watch");

            // Do not interfere while left mouse button is held down (user is actively dragging icons or a fence)
            if ((NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON) & 0x8000) != 0)
                return;
            RestoreInsertionPreviewSnapIfIdle();

            long nowMs = _sessionClock.ElapsedMilliseconds;
            int curCount = _controller.GetDesktopItemCount();
            if (curCount != _lastItemCount)
            {
                _lastItemCount = curCount;
                _desktopDirty = true;
                _controller.InvalidateIdentityCache();
            }

            if ((nowMs - _lastTopologyCheckMs) >= 3000)
            {
                _lastTopologyCheckMs = nowMs;
                if (_lastGridMetrics.CellWidth > 0 && !string.IsNullOrEmpty(_lastAppliedProfileKey))
                {
                    // Catch silent monitor/work-area/RDP topology changes even if SystemEvents didn't fire.
                    var curAreas = MonitorGrid.GetAreas(_lastGridMetrics);
                    var matched = DisplayProfileManager.FindMatchingProfile(Config, curAreas);
                    if (matched == null || !string.Equals(matched.Key, _lastAppliedProfileKey, StringComparison.OrdinalIgnoreCase))
                    {
                        ScheduleDebouncedDisplaySwitch();
                        return;
                    }
                }
            }

            // Off-thread wallpaper change detection safety net (real changes are caught in ~300ms by
            // _themesWatcher + UserPreferenceChanged; 12s COM fallback keeps Explorer RPC traffic minimal!)
            if (_controller.IsOutOfProcessHost())
            {
                if ((nowMs - _lastWallpaperProbeMs) >= 12000)
                {
                    _lastWallpaperProbeMs = nowMs;
                    RunWallpaperCheckAsync(false);
                }
                else if (_wallpaperCalibrationPending && _lastDesktopVisible &&
                         _wallpaperRecalibrateAtMs >= 0 && nowMs >= _wallpaperRecalibrateAtMs)
                {
                    RunWallpaperRecalibrationAsync();
                }
            }

            // Periodic idle memory trimmer: evicts expired >12s hover pre-warm bitmaps, idle stationary
            // chrome DIB sections (>15s), and idle decoded 4K wallpaper bitmaps (>30s) -> keeps RAM ultra-lean!
            if ((nowMs - _lastIdleTrimMs) >= 25000)
            {
                _lastIdleTrimMs = nowMs;
                foreach (var form in _forms.Values)
                {
                    if (form != null && !form.IsDisposed)
                        form.TrimIdleMemory(nowMs);
                }
                if (_controller.IsOutOfProcessHost())
                    DesktopWallpaperCache.TrimIdleDecodedImageCache(30);
            }

            bool guardActive = _expectedSwitchCells != null && nowMs <= _postSwitchGuardUntilMs;
            bool otherActiveTracking = _desktopMenu.FenceId != null
                || _recentContextPlacements.Count > 0
                || (!string.IsNullOrEmpty(_externalDropFenceId) && _externalDropMs >= 0 && (nowMs - _externalDropMs) <= 2000)
                || (!string.IsNullOrEmpty(_recentRightClickFenceId) && _recentRightClickMs >= 0 && (nowMs - _recentRightClickMs) <= 12000);
            bool activeTracking = guardActive || otherActiveTracking;
            bool needBurstHook = _desktopMenu.FenceId != null
                || _recentContextPlacements.Count > 0
                || (!string.IsNullOrEmpty(_externalDropFenceId) && _externalDropMs >= 0 && (nowMs - _externalDropMs) <= 2000)
                || (!string.IsNullOrEmpty(_recentRightClickFenceId) && _recentRightClickMs >= 0 && (nowMs - _recentRightClickMs) <= 12000)
                || nowMs <= _burstUntilMs;
            SyncBurstWinEventHook(needBurstHook);

            bool desktopFg = IsForegroundDesktopShell();
            SyncWatchTimerInterval(desktopFg || activeTracking || needBurstHook || _desktopDirty);

            long driftIntervalMs = desktopFg ? 10000 : 30000;
            bool periodicCheck = (nowMs - _lastFullScanMs) >= driftIntervalMs;
            if (!_desktopDirty && !otherActiveTracking)
            {
                if (!guardActive && !periodicCheck) return;
                // Cheap O(N) position-only probe (~2ms, zero COM / zero CreateFile): during both steady state
                // AND the 2.5s post-display-switch guard, ONLY run a full GetAllIcons()+EnforceAllRules scan
                // if spacing changed or at least one icon actually moved/rebounded!
                if (!HasPeriodicDesktopDrift())
                {
                    if (!guardActive)
                        _lastFullScanMs = nowMs;
                    return;
                }
            }

            EnforceAllRules(true, true);
        }

        internal bool HasPeriodicDesktopDrift()
        {
            if (_inputSnapshot == null || _inputSnapshot.Count == 0) return true;
            if (_controller.GetRawItemSpacing() != _lastRawItemSpacing) return true;
            return _controller.HasAnyItemPositionChanged(_inputSnapshot);
        }

        /// <summary>
        /// Core rule engine guaranteeing ALL user invariants:
        /// 1. 4-edge border ring of every fence is strictly forbidden for icons -> pushed outside all fences.
        /// 2. Only manual user drag-in/drag-out (1 or multiple icons) can change folder membership.
        /// 3. Moving/resizing/creating a fence over existing icons squeezes them outside instead of adopting them.
        /// 4. Brand-new desktop icons spawning inside any fence (border or interior) are illegal -> pushed outside.
        /// </summary>
        private void EnforceAllRules(bool allowManualMembershipChange, bool animateMoves = true, bool gridDrop = false)
        {
            if (!DesktopReady || _isEnforcing || _displaySwitchPending || Config.Fences.Count == 0) return;
            FinishIconAnimationImmediately();
            _isEnforcing = true;
            try
            {
                var icons = _controller.GetAllIcons();
                if (!_controller.SnapshotComplete) return;
                _desktopDirty = false;
                _lastFullScanMs = _sessionClock.ElapsedMilliseconds;
                _lastItemCount = icons.Count;
                _inputSnapshot = icons;
                var m = _controller.GetGridMetrics(icons);
                _lastGridMetrics = m;
                _lastRawItemSpacing = _controller.GetRawItemSpacing();
                bool configDirty = _membership.Reconcile(Config.Fences, icons, m, _sessionClock.ElapsedMilliseconds);
                if (configDirty) SaveConfig();
                if (icons.Count == 0)
                {
                    _knownIconCells.Clear();
                    return;
                }
                if (m.AutoArrangeEnabled) return;
                configDirty = false;

                // Each Shell item can belong to one fence; parked fences retain membership intact
                // without occupying active desktop footprints on constrained small screens.
                var activeFences = DisplayProfileManager.GetActiveFences(Config.Fences);
                var ownerMap = new Dictionary<string, FenceConfig>(StringComparer.OrdinalIgnoreCase);
                var parkedOwnerMap = new Dictionary<string, FenceConfig>(StringComparer.OrdinalIgnoreCase);
                foreach (var fc in Config.Fences)
                {
                    if (fc.IsParkedOnCurrentDisplay)
                    {
                        foreach (string name in fc.MemberIconIds)
                            parkedOwnerMap[name] = fc;
                    }
                    else
                    {
                        foreach (string name in fc.MemberIconIds)
                            ownerMap[name] = fc;
                    }
                }

                long nowMs = _sessionClock.ElapsedMilliseconds;

                // Purge expired recent context placements (> 650ms)
                if (_recentContextPlacements.Count > 0)
                {
                    var expired = new List<string>();
                    foreach (var kv in _recentContextPlacements)
                    {
                        if (nowMs - kv.Value.PlacedAtMs > 650)
                            expired.Add(kv.Key);
                    }
                    foreach (string k in expired)
                        _recentContextPlacements.Remove(k);
                }

                var dragged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var dragDropPoints = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
                var dragOriginPositions = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
                InFenceInsertionPlan activeInsertionPlan = null;
                var compactMovedGroups = new List<Tuple<List<string>, string, Point>>();
                var waitingCompactGestures = new HashSet<DesktopDragGesture>();

                if (allowManualMembershipChange)
                {
                    long minUnmovedSettleMs = _controller.IsOutOfProcessHost() ? 90 : 0;

                    // When always-compact mode is ON and a pending drag drop targets an icon fence,
                    // consume the entire selected icon group atomically BEFORE MovedItems so that
                    // even if Explorer bounces 1 or all items in a multi-icon drag, the entire group
                    // moves together contiguously in exact reading order!
                    if (Config.CompactFenceIcons)
                    {
                        Func<DesktopDragGesture, bool> tryConsumeCompactGroup = g =>
                        {
                            if (g == null || !g.HasPendingRelease || activeInsertionPlan != null) return false;
                            FenceConfig targetFence = FindCompactTargetFenceForDrop(activeFences, g.DropPoint, m, FindFenceVisualBodyAt(g.DropPoint));
                            if (targetFence == null) return false;

                            List<string> gIds;
                            string gAnchor;
                            Point gDrop;
                            Dictionary<string, Point> gOrigins;
                            bool gAllMoved;
                            bool gWaiting;
                            if (!g.TryPeekGroupInsertionDrag(icons, m, nowMs, out gIds, out gAnchor, out gDrop, out gOrigins, out gAllMoved, out gWaiting, minUnmovedSettleMs))
                            {
                                if (gWaiting) waitingCompactGestures.Add(g);
                                return false;
                            }

                            var originCells = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
                            foreach (string id in gIds)
                            {
                                Point knownCell;
                                if (_knownIconCells.TryGetValue(id, out knownCell))
                                {
                                    originCells[id] = knownCell;
                                }
                                else
                                {
                                    Point origClient;
                                    var draggedIc = icons.FirstOrDefault(x => string.Equals(x.Identity, id, StringComparison.OrdinalIgnoreCase));
                                    if (!string.IsNullOrEmpty(draggedIc.Identity) && gOrigins != null && gOrigins.TryGetValue(id, out origClient))
                                    {
                                        int ddx = origClient.X - draggedIc.ClientPosition.X;
                                        int ddy = origClient.Y - draggedIc.ClientPosition.Y;
                                        var origMock = draggedIc;
                                        origMock.ScreenBounds.Offset(ddx, ddy);
                                        originCells[id] = new Point(origMock.GridCol(m), origMock.GridRow(m));
                                    }
                                }
                            }

                            var probePlan = TryComputeCompactGroupInsertion(
                                targetFence, gIds, gDrop, icons, m, originCells, gAnchor, FindFenceVisualBodyAt(gDrop), ownerMap);
                            if (probePlan == null) return false;

                            g.Cancel();
                            foreach (string id in gIds)
                            {
                                dragged.Add(id);
                                dragDropPoints[id] = gDrop;
                                Point oc;
                                if (gOrigins != null && gOrigins.TryGetValue(id, out oc))
                                    dragOriginPositions[id] = oc;
                            }
                            activeInsertionPlan = probePlan;
                            return true;
                        };

                        if (_pendingCompletedDrags != null && _pendingCompletedDrags.Count > 0)
                        {
                            for (int gi = _pendingCompletedDrags.Count - 1; gi >= 0 && activeInsertionPlan == null; gi--)
                            {
                                var g = _pendingCompletedDrags[gi];
                                tryConsumeCompactGroup(g);
                                if (!g.HasPendingRelease)
                                    _pendingCompletedDrags.RemoveAt(gi);
                            }
                        }
                        if (activeInsertionPlan == null && _desktopDrag != null)
                            tryConsumeCompactGroup(_desktopDrag);
                    }

                    if (_pendingCompletedDrags != null && _pendingCompletedDrags.Count > 0)
                    {
                        for (int gi = _pendingCompletedDrags.Count - 1; gi >= 0; gi--)
                        {
                            var g = _pendingCompletedDrags[gi];
                            if (waitingCompactGestures.Contains(g)) continue;
                            Point gp = g.DropPoint;
                            string gAnchorBefore = g.AnchorId;
                            var gOriginsBefore = g.CopyOrigins();
                            var movedHere = g.MovedItems(icons, m, nowMs);
                            if (movedHere.Count > 0)
                            {
                                var groupList = new List<string>(movedHere.Count);
                                foreach (string id in movedHere)
                                {
                                    dragged.Add(id);
                                    dragDropPoints[id] = gp;
                                    groupList.Add(id);
                                    Point origPos;
                                    if (gOriginsBefore.TryGetValue(id, out origPos))
                                        dragOriginPositions[id] = origPos;
                                }
                                compactMovedGroups.Add(Tuple.Create(groupList, gAnchorBefore, gp));
                            }
                            if (!g.HasPendingRelease)
                                _pendingCompletedDrags.RemoveAt(gi);
                        }
                    }
                    if (_desktopDrag != null && !waitingCompactGestures.Contains(_desktopDrag))
                    {
                        Point curDropPt = _desktopDrag.DropPoint;
                        string gAnchorBefore = _desktopDrag.AnchorId;
                        var gOriginsBefore = _desktopDrag.CopyOrigins();
                        var movedHere = _desktopDrag.MovedItems(icons, m, nowMs);
                        if (movedHere.Count > 0)
                        {
                            var groupList = new List<string>(movedHere.Count);
                            foreach (string id in movedHere)
                            {
                                dragged.Add(id);
                                dragDropPoints[id] = curDropPt;
                                groupList.Add(id);
                                Point origPos;
                                if (gOriginsBefore.TryGetValue(id, out origPos))
                                    dragOriginPositions[id] = origPos;
                            }
                            compactMovedGroups.Add(Tuple.Create(groupList, gAnchorBefore, curDropPt));
                        }
                    }

                    // If Explorer's SnapToGrid bounced a single dragged icon back to its origin cell (dx=0,dy=0)
                    // OR bounced it far outside a crowded/full fence (>2.25 cells, exceeding MovedItems's normal slack),
                    // detect and honor the in-fence insertion cleanly!
                    // On real out-of-process Explorer, wait 90ms before treating an UNMOVED icon as bounced so we NEVER
                    // fire reflow at t=1ms BEFORE Explorer's OLE DoDragDrop commits and kicks the icon outside the fence!
                    if (!Config.CompactFenceIcons && dragged.Count == 0)
                    {
                        Action<DesktopDragGesture> tryConsumeBounced = g =>
                        {
                            if (g == null || dragged.Count > 0) return;
                            string bId;
                            Point bDrop, bOrigin;
                            bool bMoved;
                            if (!g.TryPeekSingleInsertionDrag(icons, m, nowMs, out bId, out bDrop, out bOrigin, out bMoved, minUnmovedSettleMs))
                                return;
                            Point? bOriginCell = null;
                            Point knownCell;
                            if (_knownIconCells.TryGetValue(bId, out knownCell)) bOriginCell = knownCell;
                            var probePlan = FindInFenceInsertionPlanForDrop(Config.Fences, bId, bDrop, icons, m, bOriginCell);
                            if (probePlan != null && probePlan.MovedCells.Count > 0)
                            {
                                g.Cancel();
                                dragged.Add(bId);
                                dragDropPoints[bId] = bDrop;
                                dragOriginPositions[bId] = bOrigin;
                            }
                        };
                        if (_pendingCompletedDrags != null)
                        {
                            for (int gi = _pendingCompletedDrags.Count - 1; gi >= 0 && dragged.Count == 0; gi--)
                            {
                                tryConsumeBounced(_pendingCompletedDrags[gi]);
                                if (!_pendingCompletedDrags[gi].HasPendingRelease)
                                    _pendingCompletedDrags.RemoveAt(gi);
                            }
                        }
                        if (dragged.Count == 0 && _desktopDrag != null)
                            tryConsumeBounced(_desktopDrag);
                    }
                }

                // Compact mode fallback for short drags (< minDragPx) that Explorer still moved into a compact fence
                if (allowManualMembershipChange && Config.CompactFenceIcons && activeInsertionPlan == null && compactMovedGroups.Count > 0)
                {
                    foreach (var grp in compactMovedGroups)
                    {
                        var originCells = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
                        foreach (string id in grp.Item1)
                        {
                            Point knownCell;
                            if (_knownIconCells.TryGetValue(id, out knownCell))
                                originCells[id] = knownCell;
                        }
                        var plan = FindCompactGroupInsertionPlanForDrop(
                            activeFences, grp.Item1, grp.Item3, icons, m, originCells, grp.Item2, FindFenceVisualBodyAt(grp.Item3), ownerMap);
                        if (plan != null)
                        {
                            activeInsertionPlan = plan;
                            break;
                        }
                    }
                }

                // Apply membership & exact reading-order updates for an active compact group insertion plan
                if (activeInsertionPlan != null && activeInsertionPlan.IsCompactPlan && activeInsertionPlan.TargetFence != null)
                {
                    foreach (string adoptedId in activeInsertionPlan.AdoptedDraggedIds)
                    {
                        FenceConfig parkedPrev;
                        if (parkedOwnerMap.TryGetValue(adoptedId, out parkedPrev) && parkedPrev != activeInsertionPlan.TargetFence)
                        {
                            parkedPrev.MemberIconIds.RemoveAll(n => string.Equals(n, adoptedId, StringComparison.OrdinalIgnoreCase));
                            parkedOwnerMap.Remove(adoptedId);
                            configDirty = true;
                        }
                        FenceConfig prevOwner;
                        ownerMap.TryGetValue(adoptedId, out prevOwner);
                        if (prevOwner != activeInsertionPlan.TargetFence)
                        {
                            if (prevOwner != null)
                                prevOwner.MemberIconIds.RemoveAll(n => string.Equals(n, adoptedId, StringComparison.OrdinalIgnoreCase));
                            ownerMap[adoptedId] = activeInsertionPlan.TargetFence;
                            configDirty = true;
                        }
                    }
                    if (SyncFenceMemberOrder(activeInsertionPlan.TargetFence, activeInsertionPlan.FinalOrderedMemberIds))
                        configDirty = true;
                }

                // Free-grid mode: phone-style single-icon insertion & reflow inside a fence (e.g. dropping between two adjacent icons)
                if (allowManualMembershipChange && !Config.CompactFenceIcons && activeInsertionPlan == null && dragged.Count == 1)
                {
                    string singleId = dragged.First();
                    Point singleDrop;
                    if (dragDropPoints.TryGetValue(singleId, out singleDrop))
                    {
                        Point? origCell = null;
                        Point knownOrig;
                        if (_knownIconCells.TryGetValue(singleId, out knownOrig))
                        {
                            origCell = knownOrig;
                        }
                        else
                        {
                            Point origClient;
                            var draggedIc = icons.FirstOrDefault(x => string.Equals(x.Identity, singleId, StringComparison.OrdinalIgnoreCase));
                            if (!string.IsNullOrEmpty(draggedIc.Identity) && dragOriginPositions.TryGetValue(singleId, out origClient))
                            {
                                int ddx = origClient.X - draggedIc.ClientPosition.X;
                                int ddy = origClient.Y - draggedIc.ClientPosition.Y;
                                var origMock = draggedIc;
                                origMock.ScreenBounds.Offset(ddx, ddy);
                                origCell = new Point(origMock.GridCol(m), origMock.GridRow(m));
                            }
                        }
                        var plan = FindInFenceInsertionPlanForDrop(Config.Fences, singleId, singleDrop, icons, m, origCell);
                        if (plan != null && plan.MovedCells.Count > 0)
                        {
                            activeInsertionPlan = plan;
                            // Update fence membership immediately if dragged in from outside or another fence
                            FenceConfig prevOwner;
                            ownerMap.TryGetValue(singleId, out prevOwner);
                            if (prevOwner != plan.TargetFence)
                            {
                                if (prevOwner != null)
                                    prevOwner.MemberIconIds.RemoveAll(n => string.Equals(n, singleId, StringComparison.OrdinalIgnoreCase));
                                if (!plan.TargetFence.MemberIconIds.Any(n => string.Equals(n, singleId, StringComparison.OrdinalIgnoreCase)))
                                    plan.TargetFence.MemberIconIds.Add(singleId);
                                ownerMap[singleId] = plan.TargetFence;
                                configDirty = true;
                            }
                        }
                    }
                }
                bool anyDragPending = (_desktopDrag != null && (_desktopDrag.Pressed || _desktopDrag.HasPendingRelease)) ||
                    (_pendingCompletedDrags != null && _pendingCompletedDrags.Count > 0);
                Func<string, bool> isWaitingForDragItem = id =>
                {
                    if (_desktopDrag != null && _desktopDrag.WaitingForItem(id)) return true;
                    if (_pendingCompletedDrags != null)
                    {
                        foreach (var g in _pendingCompletedDrags)
                            if (g.WaitingForItem(id)) return true;
                    }
                    return false;
                };
                var contextFence = allowManualMembershipChange && _desktopMenu.Command != DesktopMenuCommand.None ?
                    Config.Fences.FirstOrDefault(f => f.Id == _desktopMenu.FenceId) : null;
                FenceConfig externalDropFence = null;
                if (allowManualMembershipChange && !string.IsNullOrEmpty(_externalDropFenceId))
                {
                    if (_externalDropMs >= 0 && (nowMs - _externalDropMs) <= 1800)
                        externalDropFence = Config.Fences.FirstOrDefault(f => string.Equals(f.Id, _externalDropFenceId, StringComparison.Ordinal));
                    else
                        ClearExternalDrop();
                }
                Point contextClick = contextFence != null ? _desktopMenu.Click : (externalDropFence != null ? _externalDropPt : _recentRightClickPt);
                FenceConfig fallbackContextFence = null;
                bool fgExplorer = false;
                if (allowManualMembershipChange && !string.IsNullOrEmpty(_recentRightClickFenceId))
                {
                    long elapsedClick = _recentRightClickMs >= 0 ? (nowMs - _recentRightClickMs) : -1;
                    long elapsedConsumed = _recentRightClickConsumedMs >= 0 ? (nowMs - _recentRightClickConsumedMs) : -1;
                    if (elapsedClick >= 0 && elapsedClick <= 12000 && (elapsedConsumed < 0 || elapsedConsumed <= 2000))
                    {
                        fgExplorer = IsDesktopOrExplorerForeground();
                        if (fgExplorer)
                            fallbackContextFence = Config.Fences.FirstOrDefault(f => string.Equals(f.Id, _recentRightClickFenceId, StringComparison.Ordinal));
                    }
                    else
                    {
                        ClearRightClickFallback();
                    }
                }

                // Anti-Explorer-rebound guard right after a display switch: if Explorer's delayed IconLayouts
                // restore scrambles icons within 2.5s while the user is NOT manually dragging, silently restore
                // them back to the profile's target cells without polluting the saved profile!
                if (dragged.Count > 0 || anyDragPending || contextFence != null || externalDropFence != null || fallbackContextFence != null)
                {
                    ClearPostSwitchGuard();
                }
                else if (_expectedSwitchCells != null)
                {
                    if (nowMs <= _postSwitchGuardUntilMs)
                    {
                        var reboundMoves = new List<KeyValuePair<string, Point>>();
                        foreach (var ic in icons)
                        {
                            Point expected;
                            if (string.IsNullOrEmpty(ic.Identity) || !_expectedSwitchCells.TryGetValue(ic.Identity, out expected))
                                continue;
                            int curCol = ic.GridCol(m);
                            int curRow = ic.GridRow(m);
                            if (curCol != expected.X || curRow != expected.Y)
                            {
                                int tx = ic.ClientPosition.X + (expected.X - curCol) * m.CellWidth;
                                int ty = ic.ClientPosition.Y + (expected.Y - curRow) * m.CellHeight;
                                reboundMoves.Add(new KeyValuePair<string, Point>(ic.Identity, new Point(tx, ty)));
                            }
                        }
                        if (reboundMoves.Count > 0)
                        {
                            _controller.SetListViewRedraw(false);
                            try
                            {
                                if (m.SnapToGridEnabled) _controller.SuspendSnapToGrid();
                                _controller.MoveIconsBatch(reboundMoves, m);
                                _controller.RestoreSnapToGrid();
                            }
                            finally
                            {
                                _controller.SetListViewRedraw(true);
                            }
                            _controller.FlushDesktopPaint();
                        }
                        return;
                    }
                    ClearPostSwitchGuard();
                }

                int editingIndex = -1;
                if ((contextFence != null || fallbackContextFence != null) &&
                    _controller.GetActiveEditControl() != IntPtr.Zero)
                    editingIndex = (int)NativeMethods.SendMessage(_controller.ListView, NativeMethods.LVM_GETNEXTITEM,
                        new IntPtr(-1), new IntPtr(NativeMethods.LVNI_FOCUSED));
                var toExpel = new List<DesktopIconInfo>();
                var toKeepInside = new List<KeyValuePair<DesktopIconInfo, FenceConfig>>();
                var toAdoptDragIn = new List<Tuple<DesktopIconInfo, FenceConfig, Point>>();
                var toPlaceInContextZone = new List<KeyValuePair<DesktopIconInfo, FenceConfig>>();
                var toRestoreRecentContext = new List<KeyValuePair<DesktopIconInfo, RecentContextPlacement>>();

                foreach (var ic in icons)
                {
                    if (activeInsertionPlan != null && activeInsertionPlan.MovedCells.ContainsKey(ic.Identity))
                        continue;

                    int col = ic.GridCol(m);
                    int row = ic.GridRow(m);

                    // Capacity overflow icon from a multi-icon compact drag: keep cleanly outside all fences
                    // without stealing ownership or displacing existing members.
                    if (activeInsertionPlan != null && activeInsertionPlan.IsCompactPlan &&
                        activeInsertionPlan.OverflowDraggedIds != null &&
                        activeInsertionPlan.OverflowDraggedIds.Any(id => string.Equals(id, ic.Identity, StringComparison.OrdinalIgnoreCase)))
                    {
                        FenceConfig ovOwner;
                        if (ownerMap.TryGetValue(ic.Identity, out ovOwner) && ovOwner != null)
                        {
                            ovOwner.MemberIconIds.RemoveAll(n => string.Equals(n, ic.Identity, StringComparison.OrdinalIgnoreCase));
                            ownerMap.Remove(ic.Identity);
                            configDirty = true;
                        }
                        if (activeFences.Any(f => f.IsInRequiredFootprint(col, row)))
                            toExpel.Add(ic);
                        continue;
                    }

                    bool wasKnown = _knownIconCells.ContainsKey(ic.Identity);
                    bool userMoved = wasKnown && (_knownIconCells[ic.Identity].X != col || _knownIconCells[ic.Identity].Y != row);

                    FenceConfig hitOuter = activeFences.FirstOrDefault(f => f.IsInOuterRect(col, row));
                    // Widget cards (calendar/todo/note/clock/countdown/sysmon) NEVER adopt desktop icons!
                    FenceConfig hitInner = activeFences.FirstOrDefault(f => !f.IsWidgetCard && f.IsInInnerRect(col, row));
                    FenceConfig hitRequired = activeFences.FirstOrDefault(f => f.IsInRequiredFootprint(col, row));
                    FenceConfig hitRequiredBorder = (hitRequired != null && hitInner == null) ? hitRequired : null;
                    FenceConfig hitSideBorder = (hitOuter != null && hitInner == null && hitRequired == null) ? hitOuter : null;

                    FenceConfig currentOwner;
                    ownerMap.TryGetValue(ic.Identity, out currentOwner);
                    FenceConfig parkedOwner;
                    parkedOwnerMap.TryGetValue(ic.Identity, out parkedOwner);

                    // A verified physical drag-drop must be honored even for newly created desktop files not yet in _knownIconCells!
                    bool manualDrop = dragged.Contains(ic.Identity);
                    if (allowManualMembershipChange && !manualDrop && isWaitingForDragItem(ic.Identity))
                        continue;
                    if (currentOwner == null && contextFence != null && _desktopMenu.Take(ic, ic.Index == editingIndex, nowMs))
                    {
                        if (hitInner == contextFence)
                        {
                            contextFence.MemberIconIds.Add(ic.Identity);
                            ownerMap[ic.Identity] = contextFence;
                            configDirty = true;
                        }
                        else
                            toPlaceInContextZone.Add(new KeyValuePair<DesktopIconInfo, FenceConfig>(ic, contextFence));
                        if (_recentRightClickConsumedMs < 0) _recentRightClickConsumedMs = nowMs;
                        continue;
                    }
                    if (currentOwner == null && !wasKnown && externalDropFence != null &&
                        (externalDropFence.IsInOuterRect(col, row) || ic.Selected))
                    {
                        if (hitInner == externalDropFence)
                        {
                            if (!externalDropFence.MemberIconIds.Any(n => string.Equals(n, ic.Identity, StringComparison.OrdinalIgnoreCase)))
                                externalDropFence.MemberIconIds.Add(ic.Identity);
                            ownerMap[ic.Identity] = externalDropFence;
                            configDirty = true;
                        }
                        else
                        {
                            toPlaceInContextZone.Add(new KeyValuePair<DesktopIconInfo, FenceConfig>(ic, externalDropFence));
                        }
                        continue;
                    }
                    if (currentOwner == null && !wasKnown && fallbackContextFence != null)
                    {
                        long elapsedClick = _recentRightClickMs >= 0 ? (nowMs - _recentRightClickMs) : -1;
                        long elapsedConsumed = _recentRightClickConsumedMs >= 0 ? (nowMs - _recentRightClickConsumedMs) : -1;
                        if (ShouldAdoptNewIconInZone(fallbackContextFence.Id, _recentRightClickFenceId, elapsedClick, elapsedConsumed, fgExplorer))
                        {
                            if (_recentRightClickConsumedMs < 0) _recentRightClickConsumedMs = nowMs;
                            if (hitInner == fallbackContextFence)
                            {
                                if (!fallbackContextFence.MemberIconIds.Any(n => string.Equals(n, ic.Identity, StringComparison.OrdinalIgnoreCase)))
                                    fallbackContextFence.MemberIconIds.Add(ic.Identity);
                                ownerMap[ic.Identity] = fallbackContextFence;
                                configDirty = true;
                            }
                            else
                            {
                                toPlaceInContextZone.Add(new KeyValuePair<DesktopIconInfo, FenceConfig>(ic, fallbackContextFence));
                            }
                            continue;
                        }
                    }
                    if (currentOwner == null && contextFence != null && _desktopMenu.AwaitingInlineEdit(ic))
                        continue;

                    RecentContextPlacement recent;
                    if (!manualDrop && userMoved && _recentContextPlacements.TryGetValue(ic.Identity, out recent) &&
                        (col != recent.TargetCell.X || row != recent.TargetCell.Y))
                    {
                        toRestoreRecentContext.Add(new KeyValuePair<DesktopIconInfo, RecentContextPlacement>(ic, recent));
                        continue;
                    }

                    if (manualDrop)
                    {
                        _recentContextPlacements.Remove(ic.Identity);
                        Point dropPt;
                        bool hasDropPt = dragDropPoints.TryGetValue(ic.Identity, out dropPt);
                        FenceConfig dropBodyFence = hasDropPt ? FindFenceVisualBodyAt(dropPt) : null;

                        // User manually dragged this icon (works for single or multi-icon drags!)
                        if (hitRequiredBorder != null)
                        {
                            // Icon landed on a fence's top title bar or bottom rim:
                            // if the cursor actually released INSIDE a fence's visual glass body or inner grid
                            // (e.g. Explorer bounced it off an occupied inner slot), adopt into nearest free inner cell!
                            int dropCol = hasDropPt ? (int)Math.Floor((dropPt.X - m.OriginX) / (double)Math.Max(1, m.CellWidth)) : int.MinValue;
                            int dropRow = hasDropPt ? (int)Math.Floor((dropPt.Y - m.OriginY) / (double)Math.Max(1, m.CellHeight)) : int.MinValue;
                            FenceConfig intendedFence = null;
                            if (hasDropPt)
                            {
                                if (dropBodyFence != null && !dropBodyFence.IsWidgetCard && dropBodyFence.IsInOuterRect(col, row))
                                    intendedFence = dropBodyFence;
                                else
                                    intendedFence = Config.Fences.FirstOrDefault(f => !f.IsWidgetCard && f.IsInOuterRect(col, row) && f.IsInInnerRect(dropCol, dropRow));
                            }
                            if (intendedFence != null)
                            {
                                toAdoptDragIn.Add(Tuple.Create(ic, intendedFence, dropPt));
                            }
                            else
                            {
                                // Truly dropped onto title bar / bottom rim -> expel outside & remove membership
                                if (currentOwner != null)
                                {
                                    currentOwner.MemberIconIds.RemoveAll(n => string.Equals(n, ic.Identity, StringComparison.OrdinalIgnoreCase));
                                    ownerMap.Remove(ic.Identity);
                                    configDirty = true;
                                }
                                toExpel.Add(ic);
                            }
                        }
                        else if (hitInner != null)
                        {
                            // Legal manual drag-in to hitInner!
                            if (parkedOwner != null && parkedOwner != hitInner)
                            {
                                parkedOwner.MemberIconIds.RemoveAll(n => string.Equals(n, ic.Identity, StringComparison.OrdinalIgnoreCase));
                                parkedOwnerMap.Remove(ic.Identity);
                                configDirty = true;
                            }
                            if (currentOwner != hitInner)
                            {
                                if (currentOwner != null)
                                    currentOwner.MemberIconIds.RemoveAll(n => string.Equals(n, ic.Identity, StringComparison.OrdinalIgnoreCase));
                                if (!hitInner.MemberIconIds.Any(n => string.Equals(n, ic.Identity, StringComparison.OrdinalIgnoreCase)))
                                    hitInner.MemberIconIds.Add(ic.Identity);
                                ownerMap[ic.Identity] = hitInner;
                                configDirty = true;
                            }
                        }
                        else if (hitSideBorder != null)
                        {
                            // Icon landed in an adaptive left/right side column beside a fence:
                            // - If the user intended to drop INTO a fence (non-member released inside its glass body/inner grid,
                            //   or existing member bounced off an occupied inner grid slot), adopt into that fence!
                            // - Otherwise, leave the icon right here as a loose desktop icon — the adjacent fence's
                            //   side border will smoothly adapt to compact without expelling it!
                            int dropCol = hasDropPt ? (int)Math.Floor((dropPt.X - m.OriginX) / (double)Math.Max(1, m.CellWidth)) : int.MinValue;
                            int dropRow = hasDropPt ? (int)Math.Floor((dropPt.Y - m.OriginY) / (double)Math.Max(1, m.CellHeight)) : int.MinValue;
                            FenceConfig intendedFence = null;
                            if (hasDropPt)
                            {
                                if (dropBodyFence != null && !dropBodyFence.IsWidgetCard && dropBodyFence != currentOwner && dropBodyFence.IsInOuterRect(col, row))
                                    intendedFence = dropBodyFence;
                                else
                                    intendedFence = Config.Fences.FirstOrDefault(f => !f.IsWidgetCard && f.IsInOuterRect(col, row) && f.IsInInnerRect(dropCol, dropRow));
                            }
                            if (intendedFence != null)
                            {
                                toAdoptDragIn.Add(Tuple.Create(ic, intendedFence, dropPt));
                            }
                            else if (currentOwner != null)
                            {
                                currentOwner.MemberIconIds.RemoveAll(n => string.Equals(n, ic.Identity, StringComparison.OrdinalIgnoreCase));
                                ownerMap.Remove(ic.Identity);
                                configDirty = true;
                            }
                        }
                        else if (dropBodyFence != null && dropBodyFence != currentOwner)
                        {
                            // Cursor released strictly inside another fence's visual glass body, but Explorer bounced
                            // the icon outside its outer ring because the targeted inner slot was occupied -> adopt & glide inside!
                            toAdoptDragIn.Add(Tuple.Create(ic, dropBodyFence, dropPt));
                        }
                        else
                        {
                            // Legal manual drag-out outside all fences!
                            if (currentOwner != null)
                            {
                                currentOwner.MemberIconIds.RemoveAll(n => string.Equals(n, ic.Identity, StringComparison.OrdinalIgnoreCase));
                                ownerMap.Remove(ic.Identity);
                                configDirty = true;
                            }
                        }
                    }
                    else
                    {
                        // Fence moved/resized or icon stationary:
                        // 1. Existing member icons MUST stay inside their owner fence (never forced out by resizing!).
                        // 2. Non-member icons overlapped by a fence's required footprint (inner + title/bottom) MUST be expelled;
                        //    loose icons in adaptive left/right side columns stay peacefully in place as the fence adapts to compact!
                        if (currentOwner != null)
                        {
                            if (!currentOwner.IsInInnerRect(col, row))
                            {
                                toKeepInside.Add(new KeyValuePair<DesktopIconInfo, FenceConfig>(ic, currentOwner));
                            }
                        }
                        else if (hitRequired != null)
                        {
                            toExpel.Add(ic);
                        }
                    }
                }

                // Resolve placements
                var finalCells = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
                foreach (var ic in icons)
                    finalCells[ic.Identity] = new Point(ic.GridCol(m), ic.GridRow(m));

                if (activeInsertionPlan != null || toKeepInside.Count > 0 || toAdoptDragIn.Count > 0 || toPlaceInContextZone.Count > 0 || toRestoreRecentContext.Count > 0 || toExpel.Count > 0 || Config.CompactFenceIcons)
                {
                    var occupied = new HashSet<long>();
                    Func<int, int, long> keyOf = (c, r) => (((long)c) << 32) | (uint)r;
                    foreach (var kv in finalCells)
                        occupied.Add(keyOf(kv.Value.X, kv.Value.Y));

                    Rectangle[] workAreas = MonitorGrid.GetAreas(m);

                    var immediateTracks = new List<IconSlideTrack>();
                    var animTracks = new List<IconSlideTrack>();

                    // 0. Phone-style in-fence insertion & contiguous sibling reflow (single or compact multi-icon group)
                    if (activeInsertionPlan != null && activeInsertionPlan.MovedCells.Count > 0)
                    {
                        var iconById = new Dictionary<string, DesktopIconInfo>(StringComparer.OrdinalIgnoreCase);
                        DesktopIconInfo? gridRefIcon = null;
                        foreach (var ic in icons)
                        {
                            if (!string.IsNullOrEmpty(ic.Identity)) iconById[ic.Identity] = ic;
                            bool isPlanDragged = (!string.IsNullOrEmpty(activeInsertionPlan.DraggedId) &&
                                string.Equals(ic.Identity, activeInsertionPlan.DraggedId, StringComparison.OrdinalIgnoreCase)) ||
                                (activeInsertionPlan.DraggedIds != null && activeInsertionPlan.DraggedIds.Contains(ic.Identity));
                            if (!gridRefIcon.HasValue && !isPlanDragged)
                            {
                                gridRefIcon = ic;
                            }
                        }

                        // Release old occupied cells for all participating icons first, then claim their new cells
                        foreach (var kv in activeInsertionPlan.MovedCells)
                        {
                            Point curCell;
                            if (finalCells.TryGetValue(kv.Key, out curCell))
                                occupied.Remove(keyOf(curCell.X, curCell.Y));
                        }
                        foreach (var kv in activeInsertionPlan.MovedCells)
                        {
                            DesktopIconInfo ic;
                            if (!iconById.TryGetValue(kv.Key, out ic)) continue;
                            int curCol = ic.GridCol(m);
                            int curRow = ic.GridRow(m);
                            Point destCell = kv.Value;
                            occupied.Add(keyOf(destCell.X, destCell.Y));
                            finalCells[ic.Identity] = destCell;

                            bool isDragged = (!string.IsNullOrEmpty(activeInsertionPlan.DraggedId) &&
                                string.Equals(ic.Identity, activeInsertionPlan.DraggedId, StringComparison.OrdinalIgnoreCase)) ||
                                (activeInsertionPlan.DraggedIds != null && activeInsertionPlan.DraggedIds.Contains(ic.Identity));
                            int targetClientX = ic.ClientPosition.X + (destCell.X - curCol) * m.CellWidth;
                            int targetClientY = ic.ClientPosition.Y + (destCell.Y - curRow) * m.CellHeight;
                            if (isDragged)
                            {
                                // Compute EXACT grid-snapped target ClientPosition from a stationary grid-aligned
                                // icon (or pre-drag origin) so full-fence off-grid drops land on the exact pixel grid!
                                Point origClient;
                                Point knownOrigCell;
                                if (dragOriginPositions.TryGetValue(ic.Identity, out origClient) &&
                                    _knownIconCells.TryGetValue(ic.Identity, out knownOrigCell))
                                {
                                    targetClientX = origClient.X + (destCell.X - knownOrigCell.X) * m.CellWidth;
                                    targetClientY = origClient.Y + (destCell.Y - knownOrigCell.Y) * m.CellHeight;
                                }
                                else if (gridRefIcon.HasValue)
                                {
                                    int refCol = gridRefIcon.Value.GridCol(m);
                                    int refRow = gridRefIcon.Value.GridRow(m);
                                    targetClientX = gridRefIcon.Value.ClientPosition.X + (destCell.X - refCol) * m.CellWidth;
                                    targetClientY = gridRefIcon.Value.ClientPosition.Y + (destCell.Y - refRow) * m.CellHeight;
                                }
                            }

                            Point targetPos = new Point(targetClientX, targetClientY);
                            if (destCell.X != curCol || destCell.Y != curRow || ic.ClientPosition != targetPos)
                            {
                                Point startPos = ic.ClientPosition;
                                // Full-fence zero-fly-out guard: if Explorer bounced the dropped icon OUTSIDE the fence
                                // because every inner slot was occupied, NEVER animate it flying back across the desktop
                                // from outside! Start its settle spring right inside the fence at the user's release point!
                                if (isDragged &&
                                    activeInsertionPlan.TargetFence != null &&
                                    !activeInsertionPlan.TargetFence.IsInInnerRect(curCol, curRow))
                                {
                                    Point relDropPt;
                                    if (dragDropPoints.TryGetValue(ic.Identity, out relDropPt))
                                    {
                                        int destCenterX = m.OriginX + destCell.X * m.CellWidth + m.CellWidth / 2;
                                        int destCenterY = m.OriginY + destCell.Y * m.CellHeight + m.CellHeight / 2;
                                        int maxOffX = Math.Max(8, m.CellWidth / 2);
                                        int maxOffY = Math.Max(8, m.CellHeight / 2);
                                        int clampedOffX = Math.Max(-maxOffX, Math.Min(maxOffX, relDropPt.X - destCenterX));
                                        int clampedOffY = Math.Max(-maxOffY, Math.Min(maxOffY, relDropPt.Y - destCenterY));
                                        var tf = activeInsertionPlan.TargetFence;
                                        int innerMinX = targetClientX - (destCell.X - (tf.OuterCol + 1)) * m.CellWidth;
                                        int innerMaxX = targetClientX + ((tf.OuterCol + tf.OuterCols - 2) - destCell.X) * m.CellWidth;
                                        int innerMinY = targetClientY - (destCell.Y - (tf.OuterRow + 1)) * m.CellHeight;
                                        int innerMaxY = targetClientY + ((tf.OuterRow + tf.OuterRows - 2) - destCell.Y) * m.CellHeight;
                                        int sx = Math.Max(innerMinX, Math.Min(innerMaxX, targetClientX + clampedOffX));
                                        int sy = Math.Max(innerMinY, Math.Min(innerMaxY, targetClientY + clampedOffY));
                                        startPos = new Point(sx, sy);
                                    }
                                    else
                                    {
                                        startPos = targetPos;
                                    }
                                }
                                animTracks.Add(new IconSlideTrack
                                {
                                    IconInfo = ic,
                                    StartPos = startPos,
                                    TargetPos = targetPos,
                                    LastSentPos = ic.ClientPosition
                                });
                            }
                        }
                    }

                    // 0c. Manual drag-in that landed on a fence's border ring (or bounced off an occupied slot):
                    //     adopt into the target fence's nearest free inner cell; only expel if the fence is 100% full!
                    foreach (var triple in toAdoptDragIn)
                    {
                        DesktopIconInfo ic = triple.Item1;
                        FenceConfig targetFence = triple.Item2;
                        Point refDropPt = triple.Item3;
                        int curCol = ic.GridCol(m);
                        int curRow = ic.GridRow(m);
                        occupied.Remove(keyOf(curCol, curRow));

                        FenceConfig prevOwner;
                        ownerMap.TryGetValue(ic.Identity, out prevOwner);

                        Point destCell;
                        bool placedInside = FindNearestFreeInnerCell(targetFence, refDropPt, m, occupied, out destCell);
                        if (placedInside)
                        {
                            if (prevOwner != targetFence)
                            {
                                if (prevOwner != null)
                                    prevOwner.MemberIconIds.RemoveAll(n => string.Equals(n, ic.Identity, StringComparison.OrdinalIgnoreCase));
                                if (!targetFence.MemberIconIds.Any(n => string.Equals(n, ic.Identity, StringComparison.OrdinalIgnoreCase)))
                                    targetFence.MemberIconIds.Add(ic.Identity);
                                ownerMap[ic.Identity] = targetFence;
                                configDirty = true;
                            }
                        }
                        else
                        {
                            // Target fence is 100% full: keep icon outside all fences cleanly
                            if (prevOwner != null)
                            {
                                prevOwner.MemberIconIds.RemoveAll(n => string.Equals(n, ic.Identity, StringComparison.OrdinalIgnoreCase));
                                ownerMap.Remove(ic.Identity);
                                configDirty = true;
                            }
                            if (Config.Fences.Any(f => f.IsInRequiredFootprint(curCol, curRow)))
                            {
                                if (!FindNearestFreeOutsideCell(Config.Fences, refDropPt, workAreas, m, occupied, out destCell))
                                    destCell = new Point(curCol, curRow);
                            }
                            else
                            {
                                destCell = new Point(curCol, curRow);
                            }
                        }

                        occupied.Add(keyOf(destCell.X, destCell.Y));
                        finalCells[ic.Identity] = destCell;
                        if (destCell.X != curCol || destCell.Y != curRow)
                        {
                            int targetClientX = ic.ClientPosition.X + (destCell.X - curCol) * m.CellWidth;
                            int targetClientY = ic.ClientPosition.Y + (destCell.Y - curRow) * m.CellHeight;
                            animTracks.Add(new IconSlideTrack
                            {
                                IconInfo = ic,
                                StartPos = ic.ClientPosition,
                                TargetPos = new Point(targetClientX, targetClientY),
                                LastSentPos = ic.ClientPosition
                            });
                        }
                    }

                    // 0a. Re-assert any newly created context icon if Explorer's delayed post-insert layout tried to move it back
                    foreach (var pair in toRestoreRecentContext)
                    {
                        DesktopIconInfo ic = pair.Key;
                        RecentContextPlacement rec = pair.Value;
                        int curCol = ic.GridCol(m);
                        int curRow = ic.GridRow(m);
                        occupied.Remove(keyOf(curCol, curRow));
                        occupied.Add(keyOf(rec.TargetCell.X, rec.TargetCell.Y));
                        finalCells[ic.Identity] = rec.TargetCell;
                        int targetClientX = ic.ClientPosition.X + (rec.TargetCell.X - curCol) * m.CellWidth;
                        int targetClientY = ic.ClientPosition.Y + (rec.TargetCell.Y - curRow) * m.CellHeight;
                        immediateTracks.Add(new IconSlideTrack
                        {
                            IconInfo = ic,
                            StartPos = ic.ClientPosition,
                            TargetPos = new Point(targetClientX, targetClientY),
                            LastSentPos = ic.ClientPosition
                        });
                    }

                    // 0b. Right-click newly created icons inside a zone's visual box margin (or full zone):
                    //     ALWAYS move synchronously in 1 instant sub-frame step (never 220ms slide / never toggle SnapToGrid!)
                    //     so it lands directly at the target cell BEFORE or WITH Explorer's inline rename Edit box.
                    foreach (var pair in toPlaceInContextZone)
                    {
                        DesktopIconInfo ic = pair.Key;
                        FenceConfig targetFence = pair.Value;
                        int curCol = ic.GridCol(m);
                        int curRow = ic.GridRow(m);
                        occupied.Remove(keyOf(curCol, curRow));

                        Point destCell;
                        bool placedInside = Config.CompactFenceIcons
                            ? FindFirstFreeInnerCellRowMajor(targetFence, occupied, out destCell)
                            : FindNearestFreeInnerCell(targetFence, contextClick, m, occupied, out destCell);
                        if (placedInside)
                        {
                            if (!targetFence.MemberIconIds.Any(n => string.Equals(n, ic.Identity, StringComparison.OrdinalIgnoreCase)))
                                targetFence.MemberIconIds.Add(ic.Identity);
                            ownerMap[ic.Identity] = targetFence;
                            configDirty = true;
                        }
                        else if (!FindNearestFreeOutsideCell(Config.Fences, contextClick, workAreas, m, occupied, out destCell))
                        {
                            destCell = new Point(curCol, curRow);
                        }

                        occupied.Add(keyOf(destCell.X, destCell.Y));
                        finalCells[ic.Identity] = destCell;
                        _recentContextPlacements[ic.Identity] = new RecentContextPlacement
                        {
                            TargetFenceId = placedInside ? targetFence.Id : null,
                            TargetCell = destCell,
                            PlacedAtMs = nowMs
                        };

                        if (destCell.X != curCol || destCell.Y != curRow)
                        {
                            int targetClientX = ic.ClientPosition.X + (destCell.X - curCol) * m.CellWidth;
                            int targetClientY = ic.ClientPosition.Y + (destCell.Y - curRow) * m.CellHeight;
                            immediateTracks.Add(new IconSlideTrack
                            {
                                IconInfo = ic,
                                StartPos = ic.ClientPosition,
                                TargetPos = new Point(targetClientX, targetClientY),
                                LastSentPos = ic.ClientPosition
                            });
                        }
                    }

                    // 1. Pull displaced member icons back into the nearest free inner slot of their owner fence
                    foreach (var pair in toKeepInside)
                    {
                        DesktopIconInfo ic = pair.Key;
                        FenceConfig fc = pair.Value;
                        int curCol = ic.GridCol(m);
                        int curRow = ic.GridRow(m);
                        occupied.Remove(keyOf(curCol, curRow));

                        Point refPt = new Point(
                            ic.ScreenBounds.Left + ic.ScreenBounds.Width / 2,
                            ic.ScreenBounds.Top + ic.ScreenBounds.Height / 2);
                        Point bestCell;
                        bool foundInner = FindNearestFreeInnerCell(fc, refPt, m, occupied, out bestCell);
                        bool movedOverflow = false;
                        if (!foundInner)
                        {
                            // Extreme tiny-screen overflow: keep membership intact, only step outside any fence if needed
                            if (Config.Fences.Any(f => f.IsInOuterRect(curCol, curRow)) &&
                                FindNearestFreeOutsideCell(Config.Fences, refPt, workAreas, m, occupied, out bestCell))
                            {
                                movedOverflow = true;
                            }
                            else
                            {
                                bestCell = new Point(curCol, curRow);
                            }
                        }

                        occupied.Add(keyOf(bestCell.X, bestCell.Y));
                        finalCells[ic.Identity] = bestCell;
                        if ((foundInner || movedOverflow) && (bestCell.X != curCol || bestCell.Y != curRow))
                        {
                            int targetClientX = ic.ClientPosition.X + (bestCell.X - curCol) * m.CellWidth;
                            int targetClientY = ic.ClientPosition.Y + (bestCell.Y - curRow) * m.CellHeight;
                            animTracks.Add(new IconSlideTrack
                            {
                                IconInfo = ic,
                                StartPos = ic.ClientPosition,
                                TargetPos = new Point(targetClientX, targetClientY),
                                LastSentPos = ic.ClientPosition
                            });
                        }
                    }

                    // 2. Expel all illegal / overlapped non-member icons outside ALL fences
                    // Toggling Explorer's snap style repaints the whole ListView. A snapped
                    // fence drop can put its displaced outsiders straight onto the target cells.
                    var expelledTracks = gridDrop && m.SnapToGridEnabled ? immediateTracks : animTracks;
                    foreach (var ic in toExpel)
                    {
                        int curCol = ic.GridCol(m);
                        int curRow = ic.GridRow(m);
                        occupied.Remove(keyOf(curCol, curRow));

                        Point refPt = new Point(
                            ic.ScreenBounds.Left + ic.ScreenBounds.Width / 2,
                            ic.ScreenBounds.Top + ic.ScreenBounds.Height / 2);
                        Point bestCell;
                        bool found = FindNearestFreeOutsideCell(Config.Fences, refPt, workAreas, m, occupied, out bestCell);
                        if (!found) bestCell = new Point(curCol, curRow);

                        occupied.Add(keyOf(bestCell.X, bestCell.Y));
                        finalCells[ic.Identity] = bestCell;
                        if (found && (bestCell.X != curCol || bestCell.Y != curRow))
                        {
                            int targetClientX = ic.ClientPosition.X + (bestCell.X - curCol) * m.CellWidth;
                            int targetClientY = ic.ClientPosition.Y + (bestCell.Y - curRow) * m.CellHeight;
                            expelledTracks.Add(new IconSlideTrack
                            {
                                IconInfo = ic,
                                StartPos = ic.ClientPosition,
                                TargetPos = new Point(targetClientX, targetClientY),
                                LastSentPos = ic.ClientPosition
                            });
                        }
                    }

                    // 2b. Phone-folder always-compact enforcement: whenever CompactFenceIcons is enabled,
                    //     keep every active icon fence tightly packed in row-major reading order with ZERO empty holes
                    //     (auto-backfills on drag-out, deletion, cross-fence transfer, toggle-on, or new file creation).
                    if (Config.CompactFenceIcons && waitingCompactGestures.Count == 0)
                    {
                        var iconLookup = new Dictionary<string, DesktopIconInfo>(icons.Count, StringComparer.OrdinalIgnoreCase);
                        foreach (var ic in icons)
                            if (!string.IsNullOrEmpty(ic.Identity)) iconLookup[ic.Identity] = ic;

                        foreach (var fc in activeFences)
                        {
                            if (fc == null || fc.IsWidgetCard || fc.IsParkedOnCurrentDisplay) continue;
                            if (activeInsertionPlan != null && activeInsertionPlan.IsCompactPlan && activeInsertionPlan.TargetFence == fc)
                                continue;
                            if (anyDragPending && fc.MemberIconIds.Any(id => isWaitingForDragItem(id)))
                                continue;

                            int innerCols = Math.Max(1, fc.OuterCols - 2);
                            int innerRows = Math.Max(1, fc.OuterRows - 2);
                            int cap = innerCols * innerRows;
                            if (cap < 1) continue;

                            var memberOrder = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                            for (int i = 0; i < fc.MemberIconIds.Count; i++)
                            {
                                if (!string.IsNullOrEmpty(fc.MemberIconIds[i]) && !memberOrder.ContainsKey(fc.MemberIconIds[i]))
                                    memberOrder[fc.MemberIconIds[i]] = i;
                            }

                            var innerMembers = new List<DesktopIconInfo>();
                            foreach (var kv in ownerMap)
                            {
                                if (kv.Value != fc) continue;
                                DesktopIconInfo ic;
                                Point fcCell;
                                if (!iconLookup.TryGetValue(kv.Key, out ic) || !finalCells.TryGetValue(kv.Key, out fcCell))
                                    continue;
                                if (fc.IsInInnerRect(fcCell.X, fcCell.Y))
                                    innerMembers.Add(ic);
                            }

                            if (innerMembers.Count == 0) continue;

                            innerMembers.Sort((a, b) =>
                            {
                                Point pa = finalCells[a.Identity];
                                Point pb = finalCells[b.Identity];
                                int cmp = pa.Y.CompareTo(pb.Y);
                                if (cmp != 0) return cmp;
                                cmp = pa.X.CompareTo(pb.X);
                                if (cmp != 0) return cmp;
                                int oa, ob;
                                if (!memberOrder.TryGetValue(a.Identity, out oa)) oa = int.MaxValue;
                                if (!memberOrder.TryGetValue(b.Identity, out ob)) ob = int.MaxValue;
                                cmp = oa.CompareTo(ob);
                                if (cmp != 0) return cmp;
                                return StringComparer.OrdinalIgnoreCase.Compare(a.Identity, b.Identity);
                            });

                            // Release all inner member cells first so forward/backward shifts never collide with themselves
                            foreach (var ic in innerMembers)
                            {
                                Point curCell = finalCells[ic.Identity];
                                occupied.Remove(keyOf(curCell.X, curCell.Y));
                            }

                            var compactedOrderIds = new List<string>(innerMembers.Count);
                            int nextSlot = 0;
                            foreach (var ic in innerMembers)
                            {
                                Point curCell = finalCells[ic.Identity];
                                Point destCell = curCell;
                                while (nextSlot < cap)
                                {
                                    int c = fc.OuterCol + 1 + (nextSlot % innerCols);
                                    int r = fc.OuterRow + 1 + (nextSlot / innerCols);
                                    nextSlot++;
                                    if (!occupied.Contains(keyOf(c, r)))
                                    {
                                        destCell = new Point(c, r);
                                        break;
                                    }
                                }
                                occupied.Add(keyOf(destCell.X, destCell.Y));
                                finalCells[ic.Identity] = destCell;
                                compactedOrderIds.Add(ic.Identity);

                                if (destCell != curCell)
                                {
                                    UpsertCompactedIconTrack(immediateTracks, animTracks, ic, destCell, m);
                                    RecentContextPlacement rec;
                                    if (_recentContextPlacements.TryGetValue(ic.Identity, out rec) && rec != null)
                                        rec.TargetCell = destCell;
                                }
                            }

                            if (SyncFenceMemberOrder(fc, compactedOrderIds))
                                configDirty = true;
                        }
                    }

                    // 3. Synchronize any icon currently in Explorer's inline-rename Edit box so icon & rename box
                    //    move together in lockstep (and never toggle LVS_EX_SNAPTOGRID while renaming!).
                    IntPtr editHwnd = (immediateTracks.Count > 0 || animTracks.Count > 0)
                        ? _controller.GetActiveEditControl()
                        : IntPtr.Zero;
                    Rectangle editScreenRect = Rectangle.Empty;
                    bool hasEditRect = false;
                    int focusedEditIndex = -1;
                    if (editHwnd != IntPtr.Zero)
                    {
                        focusedEditIndex = (int)NativeMethods.SendMessage(_controller.ListView, NativeMethods.LVM_GETNEXTITEM,
                            new IntPtr(-1), new IntPtr(NativeMethods.LVNI_FOCUSED));
                        NativeMethods.RECT editRc;
                        if (NativeMethods.GetWindowRect(editHwnd, out editRc))
                        {
                            editScreenRect = Rectangle.FromLTRB(editRc.Left, editRc.Top, editRc.Right, editRc.Bottom);
                            hasEditRect = true;
                        }
                    }

                    if (hasEditRect && animTracks.Count > 0)
                    {
                        var editedAnim = animTracks.FirstOrDefault(tr => tr.IconInfo.Index == focusedEditIndex);

                        if (editedAnim != null)
                        {
                            animTracks.Remove(editedAnim);
                            immediateTracks.Add(editedAnim);
                        }
                    }

                    if (immediateTracks.Count > 0)
                    {
                        var immediateMoves = new List<KeyValuePair<string, Point>>(immediateTracks.Count);
                        foreach (var tr in immediateTracks)
                            immediateMoves.Add(new KeyValuePair<string, Point>(tr.IconInfo.Identity, tr.TargetPos));
                        _controller.MoveIconsBatch(immediateMoves, m);
                        ApplyTracksToInputSnapshot(immediateTracks);

                        if (hasEditRect)
                        {
                            var matchedEdit = immediateTracks.FirstOrDefault(tr => tr.IconInfo.Index == focusedEditIndex);

                            if (matchedEdit != null)
                            {
                                _controller.MoveActiveEditControlWithIcon(
                                    editHwnd,
                                    editScreenRect,
                                    matchedEdit.IconInfo.LabelBounds,
                                    matchedEdit.IconInfo.Index,
                                    new Point(matchedEdit.TargetPos.X - matchedEdit.StartPos.X, matchedEdit.TargetPos.Y - matchedEdit.StartPos.Y));
                            }
                        }
                    }

                    if (animTracks.Count > 0)
                    {
                        bool snapWasSuspended = _insertionPreviewSnapSuspended;
                        _insertionPreviewSnapSuspended = false;
                        if (animateMoves)
                        {
                            StartIconSlideAnimation(animTracks, m.SnapToGridEnabled || snapWasSuspended);
                        }
                        else
                        {
                            var moves = new List<KeyValuePair<string, Point>>(animTracks.Count);
                            foreach (var tr in animTracks)
                                moves.Add(new KeyValuePair<string, Point>(tr.IconInfo.Identity, tr.TargetPos));
                            bool suspendSnap = animTracks.Count > 1 && m.SnapToGridEnabled;
                            if (suspendSnap) _controller.SuspendSnapToGrid();
                            try
                            {
                                _controller.MoveIconsBatch(moves, m);
                            }
                            finally
                            {
                                if (suspendSnap || snapWasSuspended) _controller.RestoreSnapToGrid();
                            }
                            ApplyTracksToInputSnapshot(animTracks);
                        }
                    }
                    else
                    {
                        RestoreInsertionPreviewSnapIfIdle();
                    }
                }
                else if (_recentContextPlacements.Count > 0)
                {
                    // Edge case: icon was already moved BEFORE Explorer opened its Edit box, and Explorer opened
                    // the Edit box slightly misaligned -> snap Edit box directly onto the icon's LabelBounds!
                    IntPtr editHwnd = _controller.GetActiveEditControl();
                    if (editHwnd != IntPtr.Zero)
                    {
                        int focusedEditIndex = (int)NativeMethods.SendMessage(_controller.ListView, NativeMethods.LVM_GETNEXTITEM,
                            new IntPtr(-1), new IntPtr(NativeMethods.LVNI_FOCUSED));
                        NativeMethods.RECT editRc;
                        if (NativeMethods.GetWindowRect(editHwnd, out editRc))
                        {
                            Rectangle editScreenRect = Rectangle.FromLTRB(editRc.Left, editRc.Top, editRc.Right, editRc.Bottom);
                            foreach (var ic in icons)
                            {
                                if (ic.Index != focusedEditIndex || !_recentContextPlacements.ContainsKey(ic.Identity)) continue;
                                int dx = ic.LabelBounds.Left - editScreenRect.Left;
                                int dy = ic.LabelBounds.Top - editScreenRect.Top;
                                if (Math.Abs(dx) > m.CellWidth / 2 || Math.Abs(dy) > m.CellHeight / 2)
                                {
                                    var targetClient = new NativeMethods.POINT { X = ic.LabelBounds.Left, Y = ic.LabelBounds.Top };
                                    if (NativeMethods.ScreenToClient(_controller.ListView, ref targetClient))
                                    {
                                        NativeMethods.SetWindowPos(
                                            editHwnd,
                                            IntPtr.Zero,
                                            targetClient.X,
                                            targetClient.Y,
                                            0, 0,
                                            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
                                        NativeMethods.UpdateWindow(editHwnd);
                                    }
                                    break;
                                }
                            }
                        }
                    }
                }

                RestoreInsertionPreviewSnapIfIdle();

                // Update known icon positions snapshot, preserving pre-drag origin cells for icons
                // whose pending drag gesture is still settling across staggered Explorer updates.
                Dictionary<string, Point> preservedWaitingCells = null;
                if (anyDragPending)
                {
                    preservedWaitingCells = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
                    foreach (var kv in _knownIconCells)
                    {
                        if (isWaitingForDragItem(kv.Key))
                            preservedWaitingCells[kv.Key] = kv.Value;
                    }
                }
                _knownIconCells.Clear();
                foreach (var kv in finalCells)
                    _knownIconCells[kv.Key] = kv.Value;
                if (preservedWaitingCells != null)
                {
                    foreach (var kv in preservedWaitingCells)
                        _knownIconCells[kv.Key] = kv.Value;
                }

                // Adapt every fence's left/right border immediately whenever icons move in/out of side columns!
                SyncAllFenceAdaptiveBounds(m, animateMoves);

                bool profileChanged = SyncActiveProfileFromFinalCells(icons, finalCells, m, dragged.Count > 0);
                if (configDirty || profileChanged) SaveConfig();
            }
            finally
            {
                _isEnforcing = false;
            }
        }

        public static bool ZonesOverlap(
            int colA, int rowA, int colsA, int rowsA,
            int colB, int rowB, int colsB, int rowsB,
            DesktopGridMetrics metrics, float dpiScale)
        {
            if (FenceConfig.GridRectsOverlap(colA, rowA, colsA, rowsA, colB, rowB, colsB, rowsB))
                return true;

            if (metrics.CellWidth > 0 && metrics.CellHeight > 0)
            {
                bool aIsLeftOfB;
                bool horizFlush = FenceConfig.AreHorizontallyFlush(
                    colA, rowA, colsA, rowsA,
                    colB, rowB, colsB, rowsB,
                    out aIsLeftOfB);
                int hhA, hhB;
                Rectangle rectA = FenceChromeForm.ComputeGridBounds(
                    colA, rowA, colsA, rowsA, metrics, dpiScale, null, out hhA,
                    horizFlush && !aIsLeftOfB, horizFlush && aIsLeftOfB);
                Rectangle rectB = FenceChromeForm.ComputeGridBounds(
                    colB, rowB, colsB, rowsB, metrics, dpiScale, null, out hhB,
                    horizFlush && aIsLeftOfB, horizFlush && !aIsLeftOfB);
                if (horizFlush)
                {
                    // Flush side-by-side fences adapt to compact at seamX (zero window overlap).
                    if (rectA.IntersectsWith(rectB))
                        return true;
                }
                else
                {
                    int minGap = Math.Max(6, (int)Math.Round(6 * Math.Max(1f, dpiScale)));
                    if (Rectangle.Inflate(rectA, minGap, minGap).IntersectsWith(rectB))
                        return true;
                }
            }
            return false;
        }

        private static bool IsCellInsideAnyOtherFenceInner(
            IEnumerable<FenceConfig> fences,
            string excludeFenceId,
            int col, int row)
        {
            if (fences == null) return false;
            foreach (var other in fences)
            {
                if (other == null || other.IsParkedOnCurrentDisplay) continue;
                if (!string.IsNullOrEmpty(excludeFenceId) && string.Equals(other.Id, excludeFenceId, StringComparison.Ordinal))
                    continue;
                if (other.IsInInnerRect(col, row))
                    return true;
            }
            return false;
        }

        internal static void GetAdaptiveHorizontalCompact(
            IEnumerable<FenceConfig> fences,
            string excludeFenceId,
            int outerCol, int outerRow, int outerCols, int outerRows,
            Rectangle[] workAreas,
            DesktopGridMetrics metrics,
            IEnumerable<Point> otherIconCells,
            out bool compactLeft, out bool compactRight)
        {
            compactLeft = false;
            compactRight = false;

            int leftSideCol = outerCol;
            int rightSideCol = outerCol + outerCols - 1;

            // 1. Monitor bezel check: no adjacent column exists off the monitor edge -> compact!
            if (workAreas != null && workAreas.Length > 0 && metrics.CellWidth > 0 && metrics.CellHeight > 0)
            {
                Rectangle area = MonitorGrid.BestArea(workAreas, new Point(outerCol, outerRow), new Size(outerCols, outerRows), metrics);
                if (!area.IsEmpty)
                {
                    if (leftSideCol < area.Left) compactLeft = true;
                    if (rightSideCol >= area.Right) compactRight = true;
                }
            }

            // 2. Strictly horizontally FLUSH neighbor fence check (ZERO overlap!):
            //    Only compact the touching side when another fence sits directly side-by-side
            //    (0 empty columns between their inner icon columns) and shares vertical visual span.
            //    An OVERLAPPING fence (e.g. a card being dragged over another card) must NEVER
            //    falsely squeeze either card's overlapped or opposite side!
            if (fences != null && (!compactLeft || !compactRight))
            {
                foreach (var other in fences)
                {
                    if (other == null || other.IsParkedOnCurrentDisplay) continue;
                    if (!string.IsNullOrEmpty(excludeFenceId) && string.Equals(other.Id, excludeFenceId, StringComparison.Ordinal))
                        continue;
                    bool selfIsLeftOfOther;
                    if (!FenceConfig.AreHorizontallyFlush(
                        outerCol, outerRow, outerCols, outerRows,
                        other.OuterCol, other.OuterRow, other.OuterCols, other.OuterRows,
                        out selfIsLeftOfOther))
                        continue;
                    if (selfIsLeftOfOther)
                        compactRight = true;
                    else
                        compactLeft = true;
                    if (compactLeft && compactRight) break;
                }
            }

            // 3. Adjacent LOOSE desktop icon check: only unowned desktop icons occupying our left/right
            //    side column trigger compaction. Icons inside any active fence's inner grid are already
            //    governed by Step 2's strict flush check, so overlapping a neighbor's member icons never
            //    falsely squeezes an edge.
            if (otherIconCells != null && (!compactLeft || !compactRight))
            {
                int rowMin = outerRow;
                int rowMaxExcl = outerRow + outerRows;
                foreach (var cell in otherIconCells)
                {
                    if (cell.Y < rowMin || cell.Y >= rowMaxExcl) continue;
                    if (cell.X != leftSideCol && cell.X != rightSideCol) continue;
                    if (IsCellInsideAnyOtherFenceInner(fences, excludeFenceId, cell.X, cell.Y))
                        continue;
                    if (!compactLeft && cell.X == leftSideCol) compactLeft = true;
                    if (!compactRight && cell.X == rightSideCol) compactRight = true;
                    if (compactLeft && compactRight) break;
                }
            }
        }

        internal void GetAdaptiveHorizontalCompact(
            string fenceId,
            int outerCol, int outerRow, int outerCols, int outerRows,
            DesktopGridMetrics metrics,
            out bool compactLeft, out bool compactRight)
        {
            Rectangle[] workAreas = (IsOutOfProcessDesktopHost() && metrics.CellWidth > 0 && metrics.CellHeight > 0)
                ? MonitorGrid.GetAreas(metrics)
                : null;

            // Exclude member icons of ALL active (non-parked) fences from Step 3: every active fence's
            // footprint is already evaluated as a whole via Step 2's strict AreHorizontallyFlush check,
            // so neither stationary nor moving fence members can falsely squeeze an overlapping card!
            HashSet<string> excludedMemberIds = null;
            if (Config != null && Config.Fences != null)
            {
                foreach (var fc in Config.Fences)
                {
                    if (fc == null || fc.IsParkedOnCurrentDisplay || fc.MemberIconIds == null || fc.MemberIconIds.Count == 0)
                        continue;
                    if (excludedMemberIds == null)
                        excludedMemberIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < fc.MemberIconIds.Count; i++)
                    {
                        string mid = fc.MemberIconIds[i];
                        if (!string.IsNullOrEmpty(mid))
                            excludedMemberIds.Add(mid);
                    }
                }
            }

            IEnumerable<Point> otherCells = null;
            if (_knownIconCells != null && _knownIconCells.Count > 0)
            {
                var pts = new List<Point>(_knownIconCells.Count);
                foreach (var kv in _knownIconCells)
                {
                    if (excludedMemberIds != null && excludedMemberIds.Contains(kv.Key))
                        continue;
                    LiveOutsiderTrack tr;
                    if (_liveOutsiderTracks != null && _liveOutsiderTracks.TryGetValue(kv.Key, out tr) && tr != null)
                        pts.Add(new Point(tr.TargetCol, tr.TargetRow));
                    else
                        pts.Add(kv.Value);
                }
                otherCells = pts;
            }
            else
            {
                var fallbackList = _dragDesktop ?? _inputSnapshot;
                if (fallbackList != null && fallbackList.Count > 0 && metrics.CellWidth > 0 && metrics.CellHeight > 0)
                {
                    var pts = new List<Point>(fallbackList.Count);
                    foreach (var ic in fallbackList)
                    {
                        if (excludedMemberIds != null && !string.IsNullOrEmpty(ic.Identity) && excludedMemberIds.Contains(ic.Identity))
                            continue;
                        LiveOutsiderTrack tr;
                        if (_liveOutsiderTracks != null && !string.IsNullOrEmpty(ic.Identity) &&
                            _liveOutsiderTracks.TryGetValue(ic.Identity, out tr) && tr != null)
                            pts.Add(new Point(tr.TargetCol, tr.TargetRow));
                        else
                            pts.Add(new Point(ic.GridCol(metrics), ic.GridRow(metrics)));
                    }
                    otherCells = pts;
                }
            }

            GetAdaptiveHorizontalCompact(
                Config != null ? Config.Fences : null, fenceId,
                outerCol, outerRow, outerCols, outerRows,
                workAreas, metrics, otherCells,
                out compactLeft, out compactRight);
        }

        internal void PumpActiveSiblingAnimations(string excludeFenceId)
        {
            if (_forms == null || _forms.Count <= 1 || _exiting) return;
            foreach (var kv in _forms)
            {
                if (!string.IsNullOrEmpty(excludeFenceId) && string.Equals(kv.Key, excludeFenceId, StringComparison.Ordinal))
                    continue;
                var sibling = kv.Value;
                if (sibling != null && sibling.IsAnimating && !sibling.IsInteracting)
                    sibling.PumpAnimationIfDueFromPeer();
            }
        }

        internal void SyncAllFenceAdaptiveBounds(DesktopGridMetrics metrics, bool animate, string excludeFenceId = null)
        {
            if (_forms == null || _forms.Count == 0 || metrics.CellWidth <= 0 || metrics.CellHeight <= 0)
                return;
            foreach (var kv in _forms.ToList())
            {
                if (!string.IsNullOrEmpty(excludeFenceId) && string.Equals(kv.Key, excludeFenceId, StringComparison.Ordinal))
                    continue;
                var otherForm = kv.Value;
                if (otherForm == null || otherForm.IsDisposed || !otherForm.IsHandleCreated)
                    continue;
                if (animate && !_exiting)
                    otherForm.SyncAdaptiveBoundsAnimated(metrics);
                else
                    otherForm.SyncAdaptiveBoundsImmediate(metrics);
            }
        }

        public bool WouldOverlapAnyOtherFence(
            string excludeFenceId,
            int col, int row, int cols, int rows,
            DesktopGridMetrics metrics, float dpiScale)
        {
            foreach (var other in Config.Fences)
            {
                if (other == null || other.IsParkedOnCurrentDisplay) continue;
                if (!string.IsNullOrEmpty(excludeFenceId) && string.Equals(other.Id, excludeFenceId, StringComparison.Ordinal))
                    continue;
                if (ZonesOverlap(col, row, cols, rows, other.OuterCol, other.OuterRow, other.OuterCols, other.OuterRows, metrics, dpiScale))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Finds the nearest non-overlapping grid origin (OuterCol, OuterRow) for a zone of size (cols, rows)
        /// within the desktop working area. Prefers minimum pixel Euclidean distance to (desiredCol, desiredRow),
        /// with a tie-breaker favoring the direction toward (fallbackCol, fallbackRow).
        /// </summary>
        public static Point FindNearestNonOverlappingOrigin(
            IEnumerable<FenceConfig> existingFences,
            string excludeFenceId,
            int desiredCol, int desiredRow,
            int cols, int rows,
            int fallbackCol, int fallbackRow,
            int maxCols, int maxRows,
            DesktopGridMetrics metrics, float dpiScale,
            out bool foundValid)
        {
            return FindNearestNonOverlappingOrigin(existingFences, excludeFenceId, desiredCol, desiredRow, cols, rows,
                fallbackCol, fallbackRow, new[] { new Rectangle(0, 0, maxCols, maxRows) }, metrics, dpiScale, out foundValid);
        }

        internal static Point FindNearestNonOverlappingOrigin(
            IEnumerable<FenceConfig> existingFences, string excludeFenceId, int desiredCol, int desiredRow,
            int cols, int rows, int fallbackCol, int fallbackRow, Rectangle[] areas,
            DesktopGridMetrics metrics, float dpiScale, out bool foundValid, Rectangle[] seamAreas = null)
        {
            Rectangle[] contextAreas = (seamAreas != null && seamAreas.Length > 0) ? seamAreas : areas;
            var size = new Size(cols, rows);
            var desired = new Point(desiredCol, desiredRow);
            var fallback = new Point(fallbackCol, fallbackRow);
            Rectangle nearest = MonitorGrid.BestArea(areas, desired, size, metrics);
            Rectangle nearestFb = MonitorGrid.FenceOuterBounds(nearest, contextAreas);
            foundValid = false;
            if (nearestFb.Width < cols || nearestFb.Height < rows || nearest.IsEmpty) return fallback;

            var others = new List<FenceConfig>();
            if (existingFences != null)
            {
                foreach (var f in existingFences)
                {
                    if (f == null || f.IsParkedOnCurrentDisplay) continue;
                    if (!string.IsNullOrEmpty(excludeFenceId) && string.Equals(f.Id, excludeFenceId, StringComparison.Ordinal))
                        continue;
                    others.Add(f);
                }
            }

            Func<int, int, bool> isFree = (c, r) =>
            {
                foreach (var o in others)
                {
                    if (ZonesOverlap(c, r, cols, rows, o.OuterCol, o.OuterRow, o.OuterCols, o.OuterRows, metrics, dpiScale))
                        return false;
                }
                return true;
            };

            if (MonitorGrid.ContainsFence(nearest, new Rectangle(desired, size), contextAreas) && isFree(desiredCol, desiredRow))
            {
                foundValid = true;
                return desired;
            }

            double cw = metrics.CellWidth > 0 ? metrics.CellWidth : 100.0;
            double ch = metrics.CellHeight > 0 ? metrics.CellHeight : 100.0;

            bool found = false;
            Point best = MonitorGrid.ClampOrigin(MonitorGrid.BestArea(areas, fallback, size, metrics), fallback, size, contextAreas);
            double bestDistSq = double.MaxValue;
            double bestFallbackDistSq = double.MaxValue;

            foreach (Rectangle area in areas)
            {
                Rectangle fb = MonitorGrid.FenceOuterBounds(area, contextAreas);
                for (int r = fb.Top; r <= fb.Bottom - rows; r++)
                {
                    double dy = (r - (double)desiredRow) * ch;
                    double dySq = dy * dy;
                    if (dySq > bestDistSq + 1.0) continue;

                    for (int c = fb.Left; c <= fb.Right - cols; c++)
                    {
                        double dx = (c - (double)desiredCol) * cw;
                        double distSq = dx * dx + dySq;
                        if (distSq > bestDistSq + 1.0) continue;

                        if (!isFree(c, r)) continue;

                        double fdx = (c - (double)fallbackCol) * cw;
                        double fdy = (r - (double)fallbackRow) * ch;
                        double fbDistSq = fdx * fdx + fdy * fdy;

                        bool better = !found
                            || (distSq < bestDistSq - 1.0)
                            || (Math.Abs(distSq - bestDistSq) <= 1.0 && fbDistSq < bestFallbackDistSq - 1.0);

                        if (better)
                        {
                            found = true;
                            best = new Point(c, r);
                            bestDistSq = distSq;
                            bestFallbackDistSq = fbDistSq;
                        }
                    }
                }
            }

            foundValid = found;
            return best;
        }

        public Point FindNearestNonOverlappingOrigin(
            FenceConfig movingFence,
            int desiredCol, int desiredRow,
            int fallbackCol, int fallbackRow,
            DesktopGridMetrics metrics, float dpiScale,
            out bool foundValid)
        {
            return FindNearestNonOverlappingOrigin(
                Config.Fences,
                movingFence != null ? movingFence.Id : null,
                desiredCol, desiredRow,
                movingFence.OuterCols, movingFence.OuterRows,
                fallbackCol, fallbackRow,
                MonitorGrid.GetAreas(metrics),
                metrics, dpiScale,
                out foundValid);
        }

        private void ResolveExistingOverlaps(DesktopGridMetrics metrics)
        {
            if (Config == null || Config.Fences.Count == 0) return;
            float dpi = Config.Fences.Count > 0
                ? MonitorGrid.GetDpiScaleForCell(Config.Fences[0].OuterCol, Config.Fences[0].OuterRow, metrics)
                : NativeMethods.GetWindowDpiScale(IntPtr.Zero);
            if (FitExistingFences(Config.Fences, MonitorGrid.GetAreas(metrics), metrics, dpi))
                SaveConfig();
        }

        internal static bool FitExistingFences(IEnumerable<FenceConfig> fences, Rectangle[] areas, DesktopGridMetrics metrics, float dpi)
        {
            var placed = new List<FenceConfig>();
            var displaced = new List<FenceConfig>();
            foreach (var fc in fences)
            {
                var bounds = new Rectangle(fc.OuterCol, fc.OuterRow, fc.OuterCols, fc.OuterRows);
                if (areas.Any(a => MonitorGrid.ContainsFence(a, bounds, areas)) && !placed.Any(p => ZonesOverlap(
                    fc.OuterCol, fc.OuterRow, fc.OuterCols, fc.OuterRows, p.OuterCol, p.OuterRow, p.OuterCols, p.OuterRows, metrics, dpi)))
                    placed.Add(fc);
                else
                    displaced.Add(fc);
            }

            bool changed = false;
            foreach (var fc in displaced)
            {
                var origin = new Point(fc.OuterCol, fc.OuterRow);
                var size = new Size(fc.OuterCols, fc.OuterRows);
                int members = fc.MemberIconNames.Count + fc.MemberIconIds.Count;
                Rectangle[] possible = areas.Where(a =>
                {
                    Rectangle fb = MonitorGrid.FenceOuterBounds(a, areas);
                    return fb.Width >= 3 && fb.Height >= 3 && (long)(fb.Width - 2) * (fb.Height - 2) >= members;
                }).ToArray();
                Rectangle area = MonitorGrid.BestArea(possible.Length > 0 ? possible : areas, origin, size, metrics);
                if (area.IsEmpty) continue;
                Rectangle areaFb = MonitorGrid.FenceOuterBounds(area, areas);
                size.Width = Math.Min(size.Width, areaFb.Width);
                size.Height = Math.Min(size.Height, areaFb.Height);
                if ((long)(size.Width - 2) * (size.Height - 2) < members && possible.Length > 0)
                {
                    // A portrait/landscape change can require more rows or columns for the same members.
                    size.Height = Math.Min(areaFb.Height, 2 + (int)Math.Ceiling((double)members / (size.Width - 2)));
                    size.Width = Math.Max(size.Width, 2 + (int)Math.Ceiling((double)members / (size.Height - 2)));
                }
                Rectangle fitted = FindFittingFence(placed, areas, origin, size, metrics, dpi, members);
                if (fitted.IsEmpty)
                    fitted = new Rectangle(MonitorGrid.ClampOrigin(area, origin, size, areas), size);
                if (fitted.X != fc.OuterCol || fitted.Y != fc.OuterRow || fitted.Width != fc.OuterCols || fitted.Height != fc.OuterRows)
                {
                    fc.OuterCol = fitted.X;
                    fc.OuterRow = fitted.Y;
                    fc.OuterCols = fitted.Width;
                    fc.OuterRows = fitted.Height;
                    changed = true;
                }
                placed.Add(fc);
            }
            return changed;
        }

        private static Rectangle FindFittingFence(IEnumerable<FenceConfig> fences, Rectangle[] areas, Point desired,
            Size size, DesktopGridMetrics metrics, float dpi, int memberCount)
        {
            if (size.Width < 3 || size.Height < 3) return Rectangle.Empty;
            bool found;
            Point origin = FindNearestNonOverlappingOrigin(fences, null, desired.X, desired.Y, size.Width, size.Height,
                desired.X, desired.Y, areas, metrics, dpi, out found);
            if (found) return new Rectangle(origin, size);

            // For each width, find its tallest free rectangle. Reducing height at a fixed
            // origin cannot cause an overlap. Keep the option retaining the most slots.
            Rectangle best = Rectangle.Empty;
            int bestCapacity = -1;
            for (int width = size.Width; width >= 3; width--)
            {
                int requiredSlots = Math.Max(memberCount, bestCapacity + 1);
                int low = Math.Max(3, 2 + (int)Math.Ceiling((double)requiredSlots / (width - 2)));
                int high = size.Height;
                if (low > high) break;
                while (low <= high)
                {
                    int height = low + (high - low) / 2;
                    origin = FindNearestNonOverlappingOrigin(fences, null, desired.X, desired.Y, width, height,
                        desired.X, desired.Y, areas, metrics, dpi, out found);
                    if (found)
                    {
                        best = new Rectangle(origin.X, origin.Y, width, height);
                        bestCapacity = (width - 2) * (height - 2);
                        low = height + 1;
                    }
                    else high = height - 1;
                }
            }
            return best;
        }

        internal sealed class IconWrapPlan
        {
            public bool HasSelection;
            public Rectangle OuterRect;
            public int ShiftCol;
            public int ShiftRow;
            public bool OverlapsExistingFence;
            public bool FitsInMonitor;
            public List<DesktopIconInfo> WrappedIcons = new List<DesktopIconInfo>();
            public List<DesktopIconInfo> BorderConflictIcons = new List<DesktopIconInfo>();
        }

        internal static HashSet<long> BuildOccupiedIconCells(IEnumerable<DesktopIconInfo> icons, DesktopGridMetrics m)
        {
            var occupied = new HashSet<long>();
            if (icons == null || m.CellWidth <= 0 || m.CellHeight <= 0) return occupied;
            foreach (var ic in icons)
            {
                int col = ic.GridCol(m);
                int row = ic.GridRow(m);
                occupied.Add((((long)col) << 32) | (uint)row);
            }
            return occupied;
        }

        internal static bool IsRectIconAndFenceFree(
            int col, int row, int cols, int rows,
            Rectangle area,
            List<FenceConfig> existingFences,
            HashSet<long> occupiedIconCells,
            DesktopGridMetrics metrics,
            float dpi,
            Rectangle[] allAreas = null)
        {
            if (cols < 3 || rows < 3) return false;
            if (!MonitorGrid.ContainsFence(area, new Rectangle(col, row, cols, rows), allAreas)) return false;
            if (existingFences != null)
            {
                foreach (var other in existingFences)
                {
                    if (other == null || other.IsParkedOnCurrentDisplay) continue;
                    if (ZonesOverlap(col, row, cols, rows,
                        other.OuterCol, other.OuterRow, other.OuterCols, other.OuterRows, metrics, dpi))
                        return false;
                }
            }
            if (occupiedIconCells != null && occupiedIconCells.Count > 0)
            {
                for (int r = row; r < row + rows; r++)
                {
                    for (int c = col; c < col + cols; c++)
                    {
                        if (!occupiedIconCells.Contains((((long)c) << 32) | (uint)r))
                            continue;
                        // Cells lying strictly on a tucked horizontal flush seam inside a flush neighbor's
                        // InnerRect are never touched or displaced by this fence's tucked rim.
                        if ((c == col || c == col + cols - 1) && existingFences != null &&
                            existingFences.Any(o => o != null && !o.IsParkedOnCurrentDisplay && o.IsInInnerRect(c, r)))
                            continue;
                        return false;
                    }
                }
            }
            return true;
        }

        /// <summary>
        /// Evaluates whether placing a card at (col, row, cols, rows) inside <paramref name="area"/>
        /// would horizontally squeeze the new card's own edges or any existing neighbor card's edges.
        /// </summary>
        internal static void EvaluatePlacementSqueeze(
            int col, int row, int cols, int rows,
            Rectangle area,
            List<FenceConfig> existingFences,
            out int squeezedSides,
            out bool squeezesExistingFence)
        {
            bool compactLeft = (col < area.Left);
            bool compactRight = (col + cols - 1 >= area.Right);
            squeezesExistingFence = false;
            if (existingFences != null)
            {
                foreach (var other in existingFences)
                {
                    if (other == null || other.IsParkedOnCurrentDisplay) continue;
                    bool newIsLeftOfOther;
                    if (FenceConfig.AreHorizontallyFlush(
                        col, row, cols, rows,
                        other.OuterCol, other.OuterRow, other.OuterCols, other.OuterRows,
                        out newIsLeftOfOther))
                    {
                        squeezesExistingFence = true;
                        if (newIsLeftOfOther) compactRight = true;
                        else compactLeft = true;
                    }
                }
            }
            squeezedSides = (compactLeft ? 1 : 0) + (compactRight ? 1 : 0);
        }

        /// <summary>
        /// Finds a fence placement whose ENTIRE OuterRect contains ZERO desktop icons and overlaps ZERO existing fences.
        /// Three-tier placement priority per monitor:
        /// 1. Unsqueezed first: neither the new card nor any existing neighbor card gets horizontally squeezed
        ///    (trying largest inner capacity down to minSize).
        /// 2. Squeezed fallback: only when NO unsqueezed placement of any valid size fits on the monitor,
        ///    allow squeezed placements (preferring fewer squeezed sides and bezel-only squeeze over squeezing an existing card).
        /// 3. Refuse creation (Rectangle.Empty) when even squeezed placement cannot fit minSize on any monitor.
        /// </summary>
        internal static Rectangle FindIconFreeFencePlacement(
            IEnumerable<FenceConfig> existingFences,
            HashSet<long> occupiedIconCells,
            Rectangle[] areas,
            Rectangle preferredArea,
            Point desiredOrigin,
            Size preferredSize,
            DesktopGridMetrics metrics,
            float dpi,
            Size? minSize = null,
            bool allowSqueezeFallback = true)
        {
            if (areas == null || areas.Length == 0) return Rectangle.Empty;
            var others = existingFences != null ? existingFences.ToList() : new List<FenceConfig>();
            int minW = Math.Max(3, minSize.HasValue ? minSize.Value.Width : 3);
            int minH = Math.Max(3, minSize.HasValue ? minSize.Value.Height : 3);
            int maxW = Math.Max(minW, preferredSize.Width);
            int maxH = Math.Max(minH, preferredSize.Height);

            // Order candidate sizes from largest usable inner capacity down to minimum minW x minH
            var candidateSizes = new List<Size>();
            for (int w = maxW; w >= minW; w--)
            {
                for (int h = maxH; h >= minH; h--)
                    candidateSizes.Add(new Size(w, h));
            }
            double prefAspect = (double)maxW / maxH;
            candidateSizes = candidateSizes
                .OrderByDescending(s => (s.Width - 2) * (s.Height - 2))
                .ThenBy(s => Math.Abs((double)s.Width / s.Height - prefAspect))
                .ThenByDescending(s => s.Width)
                .ToList();

            // Search preferred monitor first, then other connected monitors
            var orderedAreas = new List<Rectangle>();
            Rectangle prefFb = MonitorGrid.FenceOuterBounds(preferredArea, areas);
            if (prefFb.Width >= minW && prefFb.Height >= minH)
                orderedAreas.Add(preferredArea);
            foreach (var a in areas)
            {
                Rectangle aFb = MonitorGrid.FenceOuterBounds(a, areas);
                if (aFb.Width >= minW && aFb.Height >= minH && !orderedAreas.Contains(a))
                    orderedAreas.Add(a);
            }

            double cw = metrics.CellWidth > 0 ? metrics.CellWidth : 100.0;
            double ch = metrics.CellHeight > 0 ? metrics.CellHeight : 100.0;

            foreach (var area in orderedAreas)
            {
                Rectangle fb = MonitorGrid.FenceOuterBounds(area, areas);

                // Pass 0: strictly unsqueezed placements (squeezedSides == 0, neither new nor existing cards squeezed).
                // Pass 1: squeezed fallback ONLY when allowed and no unsqueezed placement of any valid size fits on this monitor.
                int passCount = allowSqueezeFallback ? 2 : 1;
                for (int pass = 0; pass < passCount; pass++)
                {
                    bool allowSqueeze = (pass == 1);
                    foreach (var sz in candidateSizes)
                    {
                        if (sz.Width > fb.Width || sz.Height > fb.Height) continue;
                        int cMin = allowSqueeze ? fb.Left : area.Left;
                        int cMax = (allowSqueeze ? fb.Right : area.Right) - sz.Width;
                        if (cMin > cMax) continue;

                        bool found = false;
                        Point bestOrigin = Point.Empty;
                        int bestSqueezeScore = int.MaxValue;
                        double bestDistSq = double.MaxValue;

                        for (int r = fb.Top; r <= fb.Bottom - sz.Height; r++)
                        {
                            double dy = (r - (double)desiredOrigin.Y) * ch;
                            double dySq = dy * dy;
                            if (!allowSqueeze && dySq > bestDistSq + 1.0) continue;

                            for (int c = cMin; c <= cMax; c++)
                            {
                                double dx = (c - (double)desiredOrigin.X) * cw;
                                double distSq = dx * dx + dySq;
                                if (!allowSqueeze && distSq >= bestDistSq - 0.5) continue;

                                if (!IsRectIconAndFenceFree(c, r, sz.Width, sz.Height, area, others, occupiedIconCells, metrics, dpi, areas))
                                    continue;

                                int squeezedSides;
                                bool squeezesFence;
                                EvaluatePlacementSqueeze(c, r, sz.Width, sz.Height, area, others, out squeezedSides, out squeezesFence);
                                if (!allowSqueeze && squeezedSides > 0)
                                    continue;

                                // Rank squeezed fallbacks: fewer squeezed sides first, then prefer bezel-only over squeezing an existing card!
                                int squeezeScore = squeezedSides * 4 + (squeezesFence ? 1 : 0);
                                if (squeezeScore < bestSqueezeScore ||
                                    (squeezeScore == bestSqueezeScore && distSq < bestDistSq - 0.5))
                                {
                                    found = true;
                                    bestOrigin = new Point(c, r);
                                    bestSqueezeScore = squeezeScore;
                                    bestDistSq = distSq;
                                }
                            }
                        }

                        if (found)
                            return new Rectangle(bestOrigin, sz);
                    }
                }
            }

            return Rectangle.Empty;
        }

        /// <summary>
        /// Computes the smallest valid fence that wraps all loose (non-fence) desktop icons touched by
        /// <paramref name="selectionScreenRect"/> without moving them (unless they sit flush against
        /// a monitor edge where a 1-cell shift is required to keep the title bar on-screen).
        /// </summary>
        internal static IconWrapPlan ComputeMinimalWrappingFence(
            Rectangle selectionScreenRect,
            Rectangle monitorArea,
            List<DesktopIconInfo> looseIcons,
            IEnumerable<FenceConfig> existingFences,
            DesktopGridMetrics metrics,
            float dpi,
            Rectangle[] allAreas = null)
        {
            var plan = new IconWrapPlan();
            Rectangle fenceBounds = MonitorGrid.FenceOuterBounds(monitorArea, allAreas);
            if (looseIcons == null || looseIcons.Count == 0 ||
                metrics.CellWidth <= 0 || metrics.CellHeight <= 0 ||
                fenceBounds.Width < 3 || fenceBounds.Height < 3)
                return plan;

            // 1. Collect all loose icons on monitorArea whose visual bounds intersect the drag selection box
            var touched = new List<DesktopIconInfo>();
            foreach (var ic in looseIcons)
            {
                int c = ic.GridCol(metrics);
                int r = ic.GridRow(metrics);
                if (!monitorArea.Contains(c, r)) continue;
                Rectangle hitRect = Rectangle.Union(ic.ScreenBounds, Rectangle.Union(ic.IconBounds, ic.LabelBounds));
                if (hitRect.IntersectsWith(selectionScreenRect))
                    touched.Add(ic);
            }
            if (touched.Count == 0) return plan;

            int minCol = touched.Min(ic => ic.GridCol(metrics));
            int maxCol = touched.Max(ic => ic.GridCol(metrics));
            int minRow = touched.Min(ic => ic.GridRow(metrics));
            int maxRow = touched.Max(ic => ic.GridRow(metrics));

            int innerCols = maxCol - minCol + 1;
            int innerRows = maxRow - minRow + 1;
            int rawOuterCol = minCol - 1;
            int rawOuterRow = minRow - 1;
            int outerCols = innerCols + 2;
            int outerRows = innerRows + 2;

            plan.HasSelection = true;
            plan.FitsInMonitor = outerCols <= fenceBounds.Width && outerRows <= fenceBounds.Height;

            int clampedCol = plan.FitsInMonitor
                ? Math.Max(fenceBounds.Left, Math.Min(fenceBounds.Right - outerCols, rawOuterCol))
                : rawOuterCol;
            int clampedRow = plan.FitsInMonitor
                ? Math.Max(fenceBounds.Top, Math.Min(fenceBounds.Bottom - outerRows, rawOuterRow))
                : rawOuterRow;

            plan.OuterRect = new Rectangle(clampedCol, clampedRow, outerCols, outerRows);
            plan.ShiftCol = clampedCol - rawOuterCol;
            plan.ShiftRow = clampedRow - rawOuterRow;

            // 2. Include every loose icon whose grid cell sits inside [minCol..maxCol] x [minRow..maxRow]
            //    so WYSIWYG preview & final members match 100%, and identify any unselected border-ring neighbors.
            var wrappedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var ic in looseIcons)
            {
                int c = ic.GridCol(metrics);
                int r = ic.GridRow(metrics);
                if (c >= minCol && c <= maxCol && r >= minRow && r <= maxRow)
                {
                    plan.WrappedIcons.Add(ic);
                    if (!string.IsNullOrEmpty(ic.Identity)) wrappedIds.Add(ic.Identity);
                }
            }

            var existingList = existingFences != null ? existingFences.ToList() : null;
            var planFootprint = new FenceConfig
            {
                OuterCol = plan.OuterRect.X,
                OuterRow = plan.OuterRect.Y,
                OuterCols = plan.OuterRect.Width,
                OuterRows = plan.OuterRect.Height
            };
            foreach (var ic in looseIcons)
            {
                if (!string.IsNullOrEmpty(ic.Identity) && wrappedIds.Contains(ic.Identity)) continue;
                int c = ic.GridCol(metrics);
                int r = ic.GridRow(metrics);
                // Only icons inside the required top title-bar / bottom-rim footprint conflict;
                // icons in the adaptive left/right side columns stay peacefully untouched as the rim adapts to compact!
                if (planFootprint.IsInRequiredFootprint(c, r))
                    plan.BorderConflictIcons.Add(ic);
            }

            if (existingList != null)
            {
                foreach (var other in existingList)
                {
                    if (ZonesOverlap(plan.OuterRect.X, plan.OuterRect.Y, plan.OuterRect.Width, plan.OuterRect.Height,
                        other.OuterCol, other.OuterRow, other.OuterCols, other.OuterRows, metrics, dpi))
                    {
                        plan.OverlapsExistingFence = true;
                        break;
                    }
                }
            }

            return plan;
        }

        private List<DesktopIconInfo> GetLooseIcons(List<DesktopIconInfo> allIcons)
        {
            if (allIcons == null || allIcons.Count == 0) return new List<DesktopIconInfo>();
            var owned = new HashSet<string>(
                Config.Fences.SelectMany(f => f.MemberIconIds),
                StringComparer.OrdinalIgnoreCase);
            return allIcons.Where(ic => !string.IsNullOrEmpty(ic.Identity) && !owned.Contains(ic.Identity)).ToList();
        }

        public void CreateNewFence(int? explicitCol = null, int? explicitRow = null, int? explicitCols = null, int? explicitRows = null)
        {
            if (!PrepareFenceInteraction()) return;
            var icons = _controller.GetAllIcons(false);
            if (!_controller.SnapshotComplete) return;
            var m = _controller.GetGridMetrics(icons);
            Rectangle preferred = MonitorGrid.FromWorkArea(Screen.FromPoint(Cursor.Position).WorkingArea, m);
            CreateNewFence(m, MonitorGrid.GetAreas(m), preferred, icons, explicitCol, explicitRow, explicitCols, explicitRows);
        }

        internal FenceConfig CreateNewFence(DesktopGridMetrics m, Rectangle[] areas, Rectangle preferred,
            List<DesktopIconInfo> icons,
            int? explicitCol, int? explicitRow, int? explicitCols, int? explicitRows,
            bool showUi = true)
        {
            int idx = Config.Fences.Count;
            var size = new Size(Math.Max(3, explicitCols ?? 5), Math.Max(3, explicitRows ?? 4));
            var desired = new Point(explicitCol ?? (preferred.Left + (idx * 2 + 1) % Math.Max(1, preferred.Width - size.Width + 1)),
                                    explicitRow ?? (preferred.Top + (idx * 2) % Math.Max(1, preferred.Height - size.Height + 1)));
            float dpi = MonitorGrid.GetDpiScaleForCell(desired.X, desired.Y, m);
            var occupiedIconCells = BuildOccupiedIconCells(icons, m);

            Rectangle fitted = FindIconFreeFencePlacement(
                Config.Fences, occupiedIconCells, areas, preferred, desired, size, m, dpi, null, AllowSqueezeOnCreate);

            if (fitted.IsEmpty)
            {
                if (showUi && _trayIcon != null)
                {
                    _trayIcon.ShowBalloonTip(
                        4500,
                        "桌面暂无不影响图标的空闲空间",
                        "当前桌面没有足够大的空白区域可放置新分区（最小 3×3 格）。请先腾出少量空白，或使用「框选图标 / 区域新建分区」直接包裹现有图标。",
                        ToolTipIcon.Info);
                }
                return null;
            }

            var fc = new FenceConfig
            {
                Title = "分区 " + (idx + 1),
                OuterCol = fitted.X,
                OuterRow = fitted.Y,
                OuterCols = fitted.Width,
                OuterRows = fitted.Height,
                BackdropOpacity = 1.0,
                HeaderOpacity = 1.0
            };
            ApplyGlobalAppearanceToNewCard(fc);
            Config.Fences.Add(fc);
            ClearPostSwitchGuard();
            DisplayProfileManager.CaptureCurrentProfile(Config, MonitorGrid.GetAreas(m), icons, m, true);
            _lastAppliedProfileKey = Config.ActiveProfileKey;
            UpdateTrayStates();
            if (!_exiting) SaveConfig();

            if (showUi)
            {
                if (_knownIconCells.Count == 0 && icons != null && icons.Count > 0)
                {
                    foreach (var ic in icons)
                        if (!string.IsNullOrEmpty(ic.Identity))
                            _knownIconCells[ic.Identity] = new Point(ic.GridCol(m), ic.GridRow(m));
                }
                var form = new FenceChromeForm(this, fc);
                _forms[fc.Id] = form;
                if (_fencesHiddenByUser)
                {
                    _fencesHiddenByUser = false;
                    SyncDesktopVisibility();
                    UpdateTrayStates();
                }
                form.Show();
                form.SyncBoundsFromGrid(m);
                form.SendToDesktopBottom();
                SyncAllFenceAdaptiveBounds(m, true, fc.Id);
                form.BeginInlineRename();
            }
            return fc;
        }

        public void CreateWidgetCard(string cardKind, int? explicitCol = null, int? explicitRow = null, int? explicitCols = null, int? explicitRows = null)
        {
            if (!PrepareFenceInteraction()) return;
            var icons = _controller.GetAllIcons(false);
            if (!_controller.SnapshotComplete) return;
            var m = _controller.GetGridMetrics(icons);
            Rectangle preferred = MonitorGrid.FromWorkArea(Screen.FromPoint(Cursor.Position).WorkingArea, m);
            CreateWidgetCard(cardKind, m, MonitorGrid.GetAreas(m), preferred, icons, explicitCol, explicitRow, explicitCols, explicitRows, true);
        }

        internal FenceConfig CreateWidgetCard(string cardKind, DesktopGridMetrics m, Rectangle[] areas, Rectangle preferred,
            List<DesktopIconInfo> icons,
            int? explicitCol, int? explicitRow, int? explicitCols, int? explicitRows,
            bool showUi = true)
        {
            string normKind = CardKinds.Normalize(cardKind);
            if (normKind == CardKinds.Icons)
                return CreateNewFence(m, areas, preferred, icons, explicitCol, explicitRow, explicitCols, explicitRows, showUi);

            Size defSize = CardKinds.GetDefaultGridSize(normKind);
            int idx = Config.Fences.Count;
            var approxDesired = new Point(
                explicitCol ?? (preferred.Left + (idx * 2 + 1) % Math.Max(1, preferred.Width - defSize.Width + 1)),
                explicitRow ?? (preferred.Top + (idx * 2) % Math.Max(1, preferred.Height - defSize.Height + 1)));
            float dpi = MonitorGrid.GetDpiScaleForCell(approxDesired.X, approxDesired.Y, m);
            // Worst-case double-flush minimum protection clamped safely to the monitor's max outer capacity
            // so small high-DPI screens can still place cards cleanly without impossible size demands!
            Size rawMin = CardKinds.GetEffectiveMinGridSize(normKind, m, dpi, true, true);
            Rectangle prefFb = MonitorGrid.FenceOuterBounds(preferred, areas);
            Size minSize = prefFb.Width >= 3 && prefFb.Height >= 3
                ? new Size(Math.Min(prefFb.Width, rawMin.Width), Math.Min(prefFb.Height, rawMin.Height))
                : rawMin;
            var size = new Size(
                Math.Max(minSize.Width, explicitCols ?? defSize.Width),
                Math.Max(minSize.Height, explicitRows ?? defSize.Height));
            var desired = new Point(
                explicitCol ?? (preferred.Left + (idx * 2 + 1) % Math.Max(1, preferred.Width - size.Width + 1)),
                explicitRow ?? (preferred.Top + (idx * 2) % Math.Max(1, preferred.Height - size.Height + 1)));
            var occupiedIconCells = BuildOccupiedIconCells(icons, m);

            Rectangle fitted = FindIconFreeFencePlacement(
                Config.Fences, occupiedIconCells, areas, preferred, desired, size, m, dpi, minSize, AllowSqueezeOnCreate);

            if (fitted.IsEmpty)
            {
                if (showUi && _trayIcon != null)
                {
                    _trayIcon.ShowBalloonTip(
                        4500,
                        "桌面暂无不影响图标的空闲空间",
                        string.Format("当前桌面没有足够大的空白区域可放置「{0}」（最小 {1}×{2} 格）。请先腾出少量空白后再添加。",
                            CardKinds.GetDefaultTitle(normKind), minSize.Width, minSize.Height),
                        ToolTipIcon.Info);
                }
                return null;
            }

            var fc = new FenceConfig
            {
                Title = CardKinds.GetDefaultTitle(normKind),
                CardKind = normKind,
                OuterCol = fitted.X,
                OuterRow = fitted.Y,
                OuterCols = fitted.Width,
                OuterRows = fitted.Height,
                BackdropOpacity = 1.0,
                HeaderOpacity = 1.0,
                WidgetData = Config.CreateOrRestoreWidgetData(normKind)
            };
            ApplyGlobalAppearanceToNewCard(fc);
            Config.Fences.Add(fc);
            ClearPostSwitchGuard();
            DisplayProfileManager.CaptureCurrentProfile(Config, MonitorGrid.GetAreas(m), icons, m, true);
            _lastAppliedProfileKey = Config.ActiveProfileKey;
            UpdateTrayStates();
            if (!_exiting) SaveConfig();

            if (showUi)
            {
                if (_knownIconCells.Count == 0 && icons != null && icons.Count > 0)
                {
                    foreach (var ic in icons)
                        if (!string.IsNullOrEmpty(ic.Identity))
                            _knownIconCells[ic.Identity] = new Point(ic.GridCol(m), ic.GridRow(m));
                }
                var form = new FenceChromeForm(this, fc);
                _forms[fc.Id] = form;
                if (_fencesHiddenByUser)
                {
                    _fencesHiddenByUser = false;
                    SyncDesktopVisibility();
                    UpdateTrayStates();
                }
                form.Show();
                form.SyncBoundsFromGrid(m);
                form.SendToDesktopBottom();
                SyncAllFenceAdaptiveBounds(m, true, fc.Id);
                SyncWidgetTimerState();
            }
            return fc;
        }

        internal FenceConfig CreateFenceWrappingIcons(
            IconWrapPlan plan,
            List<DesktopIconInfo> allIcons,
            DesktopGridMetrics m,
            bool showUi = true)
        {
            if (plan == null || !plan.HasSelection || plan.WrappedIcons.Count == 0)
                return null;
            if (!plan.FitsInMonitor || plan.OverlapsExistingFence)
            {
                if (showUi && _trayIcon != null)
                {
                    _trayIcon.ShowBalloonTip(
                        3800,
                        "无法在所选图标处创建分区",
                        plan.OverlapsExistingFence
                            ? "生成的最小包裹分区会与现有分区重叠，请调整框选范围。"
                            : "所选图标跨度过大，留出分区外框后超出当前屏幕工作区。",
                        ToolTipIcon.Warning);
                }
                return null;
            }

            int idx = Config.Fences.Count;
            var fc = new FenceConfig
            {
                Title = "分区 " + (idx + 1),
                OuterCol = plan.OuterRect.X,
                OuterRow = plan.OuterRect.Y,
                OuterCols = plan.OuterRect.Width,
                OuterRows = plan.OuterRect.Height,
                BackdropOpacity = 1.0,
                HeaderOpacity = 1.0
            };
            ApplyGlobalAppearanceToNewCard(fc);

            foreach (var ic in plan.WrappedIcons)
            {
                if (string.IsNullOrEmpty(ic.Identity)) continue;
                if (!fc.MemberIconIds.Any(id => string.Equals(id, ic.Identity, StringComparison.OrdinalIgnoreCase)))
                    fc.MemberIconIds.Add(ic.Identity);
                if (!string.IsNullOrEmpty(ic.ParsingName))
                    fc.MemberParsingNames[ic.Identity] = ic.ParsingName;
            }

            Config.Fences.Add(fc);
            ClearPostSwitchGuard();

            // If wrapped icons were flush on a monitor edge (e.g. row 0 / col 0), shift them together in
            // lockstep by (ShiftCol, ShiftRow) so their exact relative arrangement stays intact;
            // when ShiftCol == 0 && ShiftRow == 0, ZERO wrapped icons move a single pixel!
            var shiftedFinalCells = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
            if (allIcons != null)
            {
                foreach (var ic in allIcons)
                    if (!string.IsNullOrEmpty(ic.Identity))
                        shiftedFinalCells[ic.Identity] = new Point(ic.GridCol(m), ic.GridRow(m));
            }
            bool compactNewFence = Config.CompactFenceIcons;
            if ((plan.ShiftCol != 0 || plan.ShiftRow != 0 || compactNewFence) && !m.AutoArrangeEnabled)
            {
                var shiftTracks = new List<IconSlideTrack>(plan.WrappedIcons.Count);
                if (compactNewFence)
                {
                    var orderedWrapped = ComputeSortedMemberOrder(plan.WrappedIcons, m, FenceSortMode.CompactOrder);
                    SyncFenceMemberOrder(fc, orderedWrapped.Select(x => x.Identity).ToList());
                    int innerCols = Math.Max(1, fc.OuterCols - 2);
                    int maxSlots = innerCols * Math.Max(1, fc.OuterRows - 2);
                    for (int i = 0; i < Math.Min(orderedWrapped.Count, maxSlots); i++)
                    {
                        var ic = orderedWrapped[i];
                        int curCol = ic.GridCol(m);
                        int curRow = ic.GridRow(m);
                        int dstCol = fc.OuterCol + 1 + (i % innerCols);
                        int dstRow = fc.OuterRow + 1 + (i / innerCols);
                        shiftedFinalCells[ic.Identity] = new Point(dstCol, dstRow);
                        _knownIconCells[ic.Identity] = new Point(dstCol, dstRow);
                        if (dstCol != curCol || dstRow != curRow)
                        {
                            shiftTracks.Add(new IconSlideTrack
                            {
                                IconInfo = ic,
                                StartPos = ic.ClientPosition,
                                TargetPos = new Point(
                                    ic.ClientPosition.X + (dstCol - curCol) * m.CellWidth,
                                    ic.ClientPosition.Y + (dstRow - curRow) * m.CellHeight),
                                LastSentPos = ic.ClientPosition
                            });
                        }
                    }
                }
                else
                {
                    int dx = plan.ShiftCol * m.CellWidth;
                    int dy = plan.ShiftRow * m.CellHeight;
                    foreach (var ic in plan.WrappedIcons)
                    {
                        int dstCol = ic.GridCol(m) + plan.ShiftCol;
                        int dstRow = ic.GridRow(m) + plan.ShiftRow;
                        shiftedFinalCells[ic.Identity] = new Point(dstCol, dstRow);
                        _knownIconCells[ic.Identity] = new Point(dstCol, dstRow);
                        shiftTracks.Add(new IconSlideTrack
                        {
                            IconInfo = ic,
                            StartPos = ic.ClientPosition,
                            TargetPos = new Point(ic.ClientPosition.X + dx, ic.ClientPosition.Y + dy),
                            LastSentPos = ic.ClientPosition
                        });
                    }
                }
                if (shiftTracks.Count > 0)
                {
                    if (showUi)
                        StartIconSlideAnimation(shiftTracks, m.SnapToGridEnabled);
                    else
                    {
                        var immediate = shiftTracks.Select(tr => new KeyValuePair<string, Point>(tr.IconInfo.Identity, tr.TargetPos)).ToList();
                        _controller.MoveIconsBatch(immediate);
                    }
                }
            }

            SyncActiveProfileFromFinalCells(allIcons, shiftedFinalCells, m, true);
            if (!_exiting) SaveConfig();

            if (showUi)
            {
                var form = new FenceChromeForm(this, fc);
                _forms[fc.Id] = form;
                if (_fencesHiddenByUser)
                {
                    _fencesHiddenByUser = false;
                    SyncDesktopVisibility();
                    UpdateTrayStates();
                }
                foreach (var kv in shiftedFinalCells)
                    _knownIconCells[kv.Key] = kv.Value;
                form.Show();
                form.SyncBoundsFromGrid(m);
                form.SendToDesktopBottom();
                SyncAllFenceAdaptiveBounds(m, true, fc.Id);

                // Only run enforcement if unselected icons sit on the top title-bar / bottom-rim footprint;
                // when zero conflicts exist, NOT A SINGLE ICON on the desktop is touched!
                if (plan.BorderConflictIcons.Count > 0 || plan.ShiftCol != 0 || plan.ShiftRow != 0)
                    _desktopDirty = true;
                if (plan.BorderConflictIcons.Count > 0 && plan.ShiftCol == 0 && plan.ShiftRow == 0)
                    EnforceAllRules(false, true);

                form.BeginInlineRename();
            }
            return fc;
        }

        public void SortFenceIcons(string fenceId, FenceSortMode mode)
        {
            if (!PrepareFenceInteraction()) return;
            var fence = Config.Fences.FirstOrDefault(f => string.Equals(f.Id, fenceId, StringComparison.Ordinal));
            if (fence == null || fence.MemberIconIds.Count == 0) return;

            var icons = _controller.GetAllIcons(true);
            if (!_controller.SnapshotComplete) return;
            var m = _controller.GetGridMetrics(icons);
            if (m.AutoArrangeEnabled) return;

            var memberSet = new HashSet<string>(fence.MemberIconIds, StringComparer.OrdinalIgnoreCase);
            var members = icons.Where(ic => memberSet.Contains(ic.Identity)).ToList();
            if (members.Count == 0) return;

            List<DesktopIconInfo> sorted = ComputeSortedMemberOrder(members, m, mode);

            var tracks = new List<IconSlideTrack>();
            int innerCols = Math.Max(1, fence.OuterCols - 2);
            int innerRows = Math.Max(1, fence.OuterRows - 2);
            int maxSlots = innerCols * innerRows;
            for (int i = 0; i < Math.Min(sorted.Count, maxSlots); i++)
            {
                var ic = sorted[i];
                int dstCol = fence.OuterCol + 1 + (i % innerCols);
                int dstRow = fence.OuterRow + 1 + (i / innerCols);
                int curCol = ic.GridCol(m);
                int curRow = ic.GridRow(m);
                if (dstCol == curCol && dstRow == curRow) continue;
                int tx = ic.ClientPosition.X + (dstCol - curCol) * m.CellWidth;
                int ty = ic.ClientPosition.Y + (dstRow - curRow) * m.CellHeight;
                tracks.Add(new IconSlideTrack
                {
                    IconInfo = ic,
                    StartPos = ic.ClientPosition,
                    TargetPos = new Point(tx, ty),
                    LastSentPos = ic.ClientPosition
                });
                _knownIconCells[ic.Identity] = new Point(dstCol, dstRow);
            }
            if (tracks.Count > 0)
            {
                SyncFenceMemberOrder(fence, sorted.Select(ic => ic.Identity).ToList());
                ClearPostSwitchGuard();
                SyncActiveProfileFromFinalCells(icons, _knownIconCells, m, true);
                SaveConfig();
                StartIconSlideAnimation(tracks, m.SnapToGridEnabled);
            }
            else if (SyncFenceMemberOrder(fence, sorted.Select(ic => ic.Identity).ToList()))
            {
                SaveConfig();
            }
        }

        internal static List<DesktopIconInfo> ComputeSortedMemberOrder(
            List<DesktopIconInfo> members,
            DesktopGridMetrics m,
            FenceSortMode mode)
        {
            if (members == null || members.Count <= 1)
                return members != null ? new List<DesktopIconInfo>(members) : new List<DesktopIconInfo>();

            if (mode == FenceSortMode.CompactOrder)
            {
                // Preserve exact current reading order (row-major: top-to-bottom, left-to-right), removing all gaps!
                return members
                    .OrderBy(ic => ic.GridRow(m))
                    .ThenBy(ic => ic.GridCol(m))
                    .ThenBy(ic => ic.ClientPosition.Y)
                    .ThenBy(ic => ic.ClientPosition.X)
                    .ToList();
            }

            Func<DesktopIconInfo, bool> isDir = ic =>
            {
                try { return !string.IsNullOrEmpty(ic.ParsingName) && Directory.Exists(ic.ParsingName); }
                catch { return false; }
            };
            Func<DesktopIconInfo, DateTime> modTime = ic =>
            {
                try
                {
                    if (string.IsNullOrEmpty(ic.ParsingName)) return DateTime.MinValue;
                    if (Directory.Exists(ic.ParsingName)) return Directory.GetLastWriteTimeUtc(ic.ParsingName);
                    if (File.Exists(ic.ParsingName)) return File.GetLastWriteTimeUtc(ic.ParsingName);
                }
                catch { }
                return DateTime.MinValue;
            };
            Func<DesktopIconInfo, string> extOf = ic =>
            {
                if (isDir(ic)) return "";
                try { return Path.GetExtension(ic.ParsingName ?? "") ?? ""; }
                catch { return ""; }
            };

            switch (mode)
            {
                case FenceSortMode.Type:
                    return members.OrderByDescending(isDir)
                        .ThenBy(extOf, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(ic => ic.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                case FenceSortMode.ModifiedTime:
                    return members.OrderByDescending(modTime)
                        .ThenBy(ic => ic.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                case FenceSortMode.Name:
                default:
                    return members.OrderByDescending(isDir)
                        .ThenBy(ic => ic.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            }
        }

        public void StartRegionDrawNewFence()
        {
            if (_isDrawingRegion || !PrepareFenceInteraction()) return;
            var previewIcons = _controller.GetAllIcons(false);
            if (!_controller.SnapshotComplete) return;
            var previewMetrics = _controller.GetGridMetrics(previewIcons);
            var previewLoose = GetLooseIcons(previewIcons);
            var previewOccupied = BuildOccupiedIconCells(previewIcons, previewMetrics);
            Rectangle selection;
            _isDrawingRegion = true;
            try
            {
                using (var picker = new RegionDrawOverlayForm(previewMetrics, Config.Fences, previewLoose, previewOccupied, GetGlobalAccentColor()))
                {
                    if (picker.ShowDialog() != DialogResult.OK) return;
                    selection = picker.SelectedRect;
                }
            }
            finally { _isDrawingRegion = false; }
            if (!PrepareFenceInteraction()) return;

            var icons = _controller.GetAllIcons(false);
            if (!_controller.SnapshotComplete) return;
            var m = _controller.GetGridMetrics(icons);
            var looseIcons = GetLooseIcons(icons);
            Rectangle work = Screen.FromRectangle(selection).WorkingArea;
            Rectangle r = Rectangle.Intersect(selection, work);
            if (r.Width < 8 && r.Height < 8) return;

            Rectangle area = MonitorGrid.FromWorkArea(work, m);
            Rectangle[] allAreas = MonitorGrid.GetAreas(m);
            float localDpi = MonitorGrid.GetDpiScaleForCell(area.Left, area.Top, m);

            // Mode 1: Box touched >= 1 loose desktop icon -> create minimal wrapping fence without moving those icons!
            var wrapPlan = ComputeMinimalWrappingFence(r, area, looseIcons, Config.Fences, m, localDpi, allAreas);
            if (wrapPlan.HasSelection)
            {
                CreateFenceWrappingIcons(wrapPlan, icons, m, true);
                return;
            }

            // Mode 2: Empty desktop box -> create an icon-free fence inside/near the drawn area without disturbing icons!
            if (r.Width < 40 || r.Height < 40) return;
            int innerCol = (int)Math.Round((r.Left - (double)m.OriginX) / Math.Max(1, m.CellWidth));
            int innerRow = (int)Math.Round((r.Top - (double)m.OriginY) / Math.Max(1, m.CellHeight));
            int innerCols = Math.Max(1, (int)Math.Round((double)r.Width / Math.Max(1, m.CellWidth)));
            int innerRows = Math.Max(1, (int)Math.Round((double)r.Height / Math.Max(1, m.CellHeight)));
            CreateNewFence(m, allAreas, area, icons, innerCol - 1, innerRow - 1, innerCols + 2, innerRows + 2, true);
        }

        public void DeleteFence(string fenceId)
        {
            if (!_exiting) PrepareFenceInteraction();
            var fc = Config.Fences.FirstOrDefault(f => f.Id == fenceId);
            if (fc != null)
            {
                if (fc.IsWidgetCard)
                    Config.CaptureFenceIntoWidgetStore(fc);
                Config.Fences.Remove(fc);
            }

            if (string.Equals(_recentRightClickFenceId, fenceId, StringComparison.Ordinal))
                ClearRightClickFallback();
            if (string.Equals(_desktopMenu.FenceId, fenceId, StringComparison.Ordinal))
                _desktopMenu.Cancel();
            if (string.Equals(_externalDropFenceId, fenceId, StringComparison.Ordinal))
                ClearExternalDrop();
            foreach (string k in _recentContextPlacements.Where(kv => string.Equals(kv.Value.TargetFenceId, fenceId, StringComparison.Ordinal)).Select(kv => kv.Key).ToArray())
                _recentContextPlacements.Remove(k);

            FenceChromeForm form;
            if (_forms.TryGetValue(fenceId, out form))
            {
                _forms.Remove(fenceId);
                form.Close();
                form.Dispose();
            }
            if (_lastGridMetrics.CellWidth > 0)
                SyncAllFenceAdaptiveBounds(_lastGridMetrics, true, null);
            SyncWidgetTimerState();
            _desktopDirty = true;
            ClearPostSwitchGuard();
            if (_lastGridMetrics.CellWidth > 0)
                DisplayProfileManager.CaptureCurrentProfile(Config, MonitorGrid.GetAreas(_lastGridMetrics), null, _lastGridMetrics, true);
            SaveConfig();
            RefreshSettingsWindowIfOpen();
        }

        private bool _savePending;
        private long _nextSaveAttempt;

        public bool SaveConfig()
        {
            try
            {
                Config.Save();
                _savePending = false;
                return true;
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException ||
                      ex is System.Security.SecurityException)) throw;
                if (!_savePending && _trayIcon != null)
                    _trayIcon.ShowBalloonTip(6000, "分区布局尚未保存",
                        "请检查配置文件的写入权限和可用空间。程序会自动重试。\n" + ex.Message, ToolTipIcon.Warning);
                _savePending = true;
                _nextSaveAttempt = _sessionClock.ElapsedMilliseconds + 5000;
                return false;
            }
        }

        private void RetryPendingSave()
        {
            if (_savePending && _sessionClock.ElapsedMilliseconds >= _nextSaveAttempt) SaveConfig();
        }

        private static bool IsStartupEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(StartupRegKey, false))
                {
                    if (key == null) return false;
                    string val = key.GetValue(AppName) as string;
                    if (string.IsNullOrEmpty(val)) return false;
                    string trimmed = val.Trim().Trim('"');
                    return string.Equals(trimmed, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { return false; }
        }

        public void ExitApplication()
        {
            if (_exiting) return;
            FlushWinDDiagIfDue(true);
            _exitAfterInteraction = _forms.Values.Any(form => form.CompletingInteraction);
            if (_exitAfterInteraction) return;
            SettleBeforeExit();
            if (!_needsInitialFence && !SaveConfig() &&
                MessageBox.Show("无法保存当前布局。仍然退出并放弃未保存的更改？", AppName,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                _exiting = false;
                if (DesktopReady) InitializeKnownIconsAndEnforce();
                return;
            }
            StopDesktopServices();
            ExitThread();
        }

        private void SettleBeforeExit()
        {
            bool canMove = DesktopReady;
            _exiting = true;
            foreach (var form in _forms.Values.ToList())
                form.SettleInteraction(canMove, false);
            FinishIconAnimationImmediately(canMove);
            _insertionPreviewSnapSuspended = false;
            ReleaseFreeIconMoveModeIfIdle();
        }

        private void StopDesktopServices()
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.SessionEnding -= OnSessionEnding;
            _watchTimer.Stop();
            _burstWatchTimer.Stop();
            _iconAnimTimer.Stop();
            StopIconAnimHighRes();
            StopLiveOutsiderTimer();
            if (_liveOutsiderTimer != null) { try { _liveOutsiderTimer.Dispose(); } catch { } _liveOutsiderTimer = null; }
            if (_displayChangeTimer != null) _displayChangeTimer.Stop();
            if (_interlayerRecoveryTimer != null) _interlayerRecoveryTimer.Stop();
            if (_wallpaperDebounceTimer != null) _wallpaperDebounceTimer.Stop();
            if (_widgetTimer != null) _widgetTimer.Stop();
            StopDragInsertionPreview();
            _insertionPreviewSnapSuspended = false;
            if (_controller != null) _controller.RestoreSnapToGrid();
            if (_dragPreviewTimer != null) { try { _dragPreviewTimer.Dispose(); } catch { } _dragPreviewTimer = null; }
            UninstallPassiveMouseHook();
            UninstallDesktopWinEventHook();
            if (_themesWatcher != null)
            {
                try { _themesWatcher.EnableRaisingEvents = false; _themesWatcher.Dispose(); } catch { }
                _themesWatcher = null;
            }
            if (_desktopWatcher != null)
            {
                try { _desktopWatcher.EnableRaisingEvents = false; _desktopWatcher.Dispose(); } catch { }
                _desktopWatcher = null;
            }
            if (_commonDesktopWatcher != null)
            {
                try { _commonDesktopWatcher.EnableRaisingEvents = false; _commonDesktopWatcher.Dispose(); } catch { }
                _commonDesktopWatcher = null;
            }
            CloseFenceForms();
            if (_settingsForm != null && !_settingsForm.IsDisposed)
            {
                try { _settingsForm.Close(); _settingsForm.Dispose(); } catch { }
                _settingsForm = null;
            }
            _burstWatchTimer.Dispose();
            _iconAnimTimer.Dispose();
            if (_displayChangeTimer != null) _displayChangeTimer.Dispose();
            if (_interlayerRecoveryTimer != null) _interlayerRecoveryTimer.Dispose();
            if (_wallpaperDebounceTimer != null) _wallpaperDebounceTimer.Dispose();
            if (_widgetTimer != null) _widgetTimer.Dispose();
            _watchTimer.Dispose();
            _controller.Dispose();
            if (_uiInvoker != null && !_uiInvoker.IsDisposed)
                _uiInvoker.Dispose();
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.ContextMenuStrip = null;
                _trayIcon.Icon = null;
                _trayIcon.Dispose();
            }
            if (_trayMenu != null)
            {
                _trayMenu.Dispose();
                _trayMenu = null;
            }
            if (_trayAppIcon != null)
            {
                _trayAppIcon.Dispose();
                _trayAppIcon = null;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_exiting)
            {
                SettleBeforeExit();
                if (!_needsInitialFence) SaveConfig();
                StopDesktopServices();
            }
            base.Dispose(disposing);
        }
    }

    internal class RegionDrawOverlayForm : Form
    {
        private readonly DesktopGridMetrics _metrics;
        private readonly List<FenceConfig> _existingFences;
        private readonly List<DesktopIconInfo> _looseIcons;
        private readonly HashSet<long> _occupiedIconCells;
        private readonly Rectangle _tipMonitorBounds;
        private readonly Color _accentColor;
        private bool _dragging;
        private Point _startPt;
        private Point _curPt;
        public Rectangle SelectedRect { get; private set; }

        public RegionDrawOverlayForm(
            DesktopGridMetrics metrics,
            List<FenceConfig> existingFences,
            List<DesktopIconInfo> looseIcons = null,
            HashSet<long> occupiedIconCells = null,
            Color? accentColor = null)
        {
            _metrics = metrics;
            _existingFences = existingFences ?? new List<FenceConfig>();
            _looseIcons = looseIcons ?? new List<DesktopIconInfo>();
            _occupiedIconCells = occupiedIconCells ?? new HashSet<long>();
            _tipMonitorBounds = Screen.FromPoint(Cursor.Position).Bounds;
            _accentColor = (accentColor.HasValue && !accentColor.Value.IsEmpty)
                ? accentColor.Value
                : FenceTheme.DefaultAccentColor;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Bounds = SystemInformation.VirtualScreen;
            BackColor = Color.FromArgb(240, 245, 252);
            Opacity = 0.34;
            Cursor = Cursors.Cross;
            DoubleBuffered = true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape)
            {
                DialogResult = DialogResult.Cancel;
                Close();
            }
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (!IsDisposed && DialogResult == DialogResult.None)
            {
                DialogResult = DialogResult.Cancel;
                Close();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right)
            {
                DialogResult = DialogResult.Cancel;
                Close();
                return;
            }
            if (e.Button == MouseButtons.Left)
            {
                _dragging = true;
                _startPt = e.Location;
                _curPt = e.Location;
                Capture = true;
                Invalidate();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging)
            {
                _curPt = e.Location;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_dragging && e.Button == MouseButtons.Left)
            {
                _dragging = false;
                if (Capture) Capture = false;
                Rectangle localRect = GetCurrentRect();
                SelectedRect = new Rectangle(
                    localRect.X + Bounds.X,
                    localRect.Y + Bounds.Y,
                    localRect.Width,
                    localRect.Height);
                DialogResult = DialogResult.OK;
                Close();
            }
        }

        private Rectangle GetCurrentRect()
        {
            int x = Math.Min(_startPt.X, _curPt.X);
            int y = Math.Min(_startPt.Y, _curPt.Y);
            int w = Math.Abs(_curPt.X - _startPt.X);
            int h = Math.Abs(_curPt.Y - _startPt.Y);
            return new Rectangle(x, y, w, h);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            float tipDpi = NativeMethods.GetDpiScaleForPoint(new Point(_tipMonitorBounds.Left + _tipMonitorBounds.Width / 2, _tipMonitorBounds.Top + 40));
            Color accent = _accentColor;
            using (Font f = new Font("Microsoft YaHei UI", 16f * tipDpi, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Brush b = new SolidBrush(Color.FromArgb(20, 28, 40)))
            {
                string tip = "按住左键框选图标直接生成最小包裹分区，或在空白处框选新建空分区（Esc 或右键取消）";
                SizeF sz = e.Graphics.MeasureString(tip, f);
                float tipX = (_tipMonitorBounds.Left - Bounds.X) + (_tipMonitorBounds.Width - sz.Width) / 2f;
                float tipY = (_tipMonitorBounds.Top - Bounds.Y) + 40f * tipDpi;
                e.Graphics.DrawString(tip, f, b, tipX, tipY);
            }

            if (_dragging)
            {
                Rectangle localRect = GetCurrentRect();
                Rectangle screenRect = new Rectangle(localRect.X + Bounds.X, localRect.Y + Bounds.Y, localRect.Width, localRect.Height);
                Rectangle work = Screen.FromRectangle(screenRect).WorkingArea;
                Rectangle clipped = Rectangle.Intersect(screenRect, work);
                Rectangle area = MonitorGrid.FromWorkArea(work, _metrics);

                // Always draw the raw selection marquee subtly so drag extent is clear
                if (localRect.Width > 2 || localRect.Height > 2)
                {
                    using (Pen marquee = new Pen(Color.FromArgb(140, accent), 1.5f) { DashStyle = DashStyle.Dot })
                        e.Graphics.DrawRectangle(marquee, localRect);
                }

                bool drewSnapped = false;
                if ((clipped.Width >= 8 || clipped.Height >= 8) && _metrics.CellWidth > 0 && _metrics.CellHeight > 0 &&
                    area.Width >= 1 && area.Height >= 2)
                {
                    Rectangle[] allAreas = MonitorGrid.GetAreas(_metrics);
                    float localDpi = MonitorGrid.GetDpiScaleForCell(area.Left, area.Top, _metrics);
                    var wrapPlan = FenceManager.ComputeMinimalWrappingFence(clipped, area, _looseIcons, _existingFences, _metrics, localDpi, allAreas);

                    if (wrapPlan.HasSelection)
                    {
                        bool blocked = !wrapPlan.FitsInMonitor || wrapPlan.OverlapsExistingFence;
                        Color frameColor = blocked
                            ? Color.FromArgb(225, 70, 50)
                            : ((wrapPlan.BorderConflictIcons.Count > 0 || wrapPlan.ShiftCol != 0 || wrapPlan.ShiftRow != 0)
                                ? Color.FromArgb(230, 145, 35)
                                : Color.FromArgb(28, 160, 96));

                        // Highlight every selected loose icon to be wrapped
                        foreach (var ic in wrapPlan.WrappedIcons)
                        {
                            Rectangle ir = new Rectangle(
                                ic.ScreenBounds.X - Bounds.X - 2,
                                ic.ScreenBounds.Y - Bounds.Y - 2,
                                ic.ScreenBounds.Width + 4,
                                ic.ScreenBounds.Height + 4);
                            using (Brush ib = new SolidBrush(Color.FromArgb(90, frameColor)))
                            using (Pen ip = new Pen(frameColor, 2.0f * localDpi))
                            {
                                e.Graphics.FillRectangle(ib, ir);
                                e.Graphics.DrawRectangle(ip, ir);
                            }
                        }

                        // Highlight any unselected border-ring neighbor icons in amber
                        foreach (var ic in wrapPlan.BorderConflictIcons)
                        {
                            Rectangle ir = new Rectangle(
                                ic.ScreenBounds.X - Bounds.X - 2,
                                ic.ScreenBounds.Y - Bounds.Y - 2,
                                ic.ScreenBounds.Width + 4,
                                ic.ScreenBounds.Height + 4);
                            using (Pen ip = new Pen(Color.FromArgb(230, 140, 30), 2.0f * localDpi) { DashStyle = DashStyle.Dash })
                                e.Graphics.DrawRectangle(ip, ir);
                        }

                        Rectangle outer = wrapPlan.OuterRect;
                        var wrappedCellSet = new HashSet<long>();
                        foreach (var wic in wrapPlan.WrappedIcons)
                            wrappedCellSet.Add((((long)wic.GridCol(_metrics)) << 32) | (uint)wic.GridRow(_metrics));
                        var previewOtherCells = new List<Point>(_occupiedIconCells.Count);
                        foreach (long k in _occupiedIconCells)
                        {
                            if (wrappedCellSet.Contains(k)) continue;
                            previewOtherCells.Add(new Point((int)(k >> 32), (int)(k & 0xFFFFFFFFL)));
                        }
                        bool previewCompactLeft, previewCompactRight;
                        FenceManager.GetAdaptiveHorizontalCompact(
                            _existingFences, null, outer.X, outer.Y, outer.Width, outer.Height,
                            allAreas, _metrics, previewOtherCells,
                            out previewCompactLeft, out previewCompactRight);
                        int hh;
                        Rectangle snappedScreen = FenceChromeForm.ComputeGridBounds(
                            outer.X, outer.Y, outer.Width, outer.Height, _metrics, localDpi, work, out hh,
                            previewCompactLeft, previewCompactRight);
                        Rectangle snappedLocal = new Rectangle(
                            snappedScreen.X - Bounds.X, snappedScreen.Y - Bounds.Y,
                            snappedScreen.Width, snappedScreen.Height);

                        using (Brush fill = new SolidBrush(Color.FromArgb(55, frameColor)))
                        using (Pen pen = new Pen(frameColor, 2.5f * localDpi))
                        {
                            e.Graphics.FillRectangle(fill, snappedLocal);
                            e.Graphics.DrawRectangle(pen, snappedLocal);
                        }

                        Rectangle innerLocal = new Rectangle(
                            _metrics.OriginX + (outer.X + 1) * _metrics.CellWidth - Bounds.X,
                            _metrics.OriginY + (outer.Y + 1) * _metrics.CellHeight - Bounds.Y,
                            (outer.Width - 2) * _metrics.CellWidth,
                            (outer.Height - 2) * _metrics.CellHeight);
                        using (Pen dashPen = new Pen(Color.FromArgb(190, frameColor), 1.5f) { DashStyle = DashStyle.Dash })
                            e.Graphics.DrawRectangle(dashPen, innerLocal);

                        string badge;
                        if (wrapPlan.OverlapsExistingFence)
                            badge = string.Format("选中 {0} 个图标（与现有分区重叠，无法生成）", wrapPlan.WrappedIcons.Count);
                        else if (!wrapPlan.FitsInMonitor)
                            badge = string.Format("选中 {0} 个图标（超出屏幕可用范围）", wrapPlan.WrappedIcons.Count);
                        else if (wrapPlan.ShiftCol != 0 || wrapPlan.ShiftRow != 0)
                            badge = string.Format("最小分区包裹 {0} 个图标（贴近屏幕边缘，将整体内移留出标题栏）", wrapPlan.WrappedIcons.Count);
                        else if (wrapPlan.BorderConflictIcons.Count > 0)
                            badge = string.Format("原地包裹 {0} 个图标（所选不动，外圈 {1} 个相邻图标平滑让位）",
                                wrapPlan.WrappedIcons.Count, wrapPlan.BorderConflictIcons.Count);
                        else
                            badge = string.Format("原地包裹 {0} 个图标（{1}×{2} 最小分区，不移动任何图标）",
                                wrapPlan.WrappedIcons.Count, outer.Width - 2, outer.Height - 2);

                        DrawPreviewBadge(e.Graphics, badge, snappedLocal, frameColor, localDpi);
                        drewSnapped = true;
                    }
                    else if (clipped.Width >= 40 && clipped.Height >= 40)
                    {
                        int innerCol = (int)Math.Round((clipped.Left - (double)_metrics.OriginX) / _metrics.CellWidth);
                        int innerRow = (int)Math.Round((clipped.Top - (double)_metrics.OriginY) / _metrics.CellHeight);
                        int innerCols = Math.Max(1, (int)Math.Round((double)clipped.Width / _metrics.CellWidth));
                        int innerRows = Math.Max(1, (int)Math.Round((double)clipped.Height / _metrics.CellHeight));
                        int outerCol = innerCol - 1, outerRow = innerRow - 1;
                        int outerCols = innerCols + 2, outerRows = innerRows + 2;

                        Rectangle fitted = FenceManager.FindIconFreeFencePlacement(
                            _existingFences, _occupiedIconCells, allAreas, area,
                            new Point(outerCol, outerRow), new Size(outerCols, outerRows), _metrics, localDpi);

                        bool exactFit = !fitted.IsEmpty && fitted.X == outerCol && fitted.Y == outerRow &&
                                        fitted.Width == outerCols && fitted.Height == outerRows;
                        Rectangle previewOuter = fitted.IsEmpty ? new Rectangle(outerCol, outerRow, outerCols, outerRows) : fitted;
                        Color frameColor = fitted.IsEmpty
                            ? Color.FromArgb(225, 70, 50)
                            : (exactFit ? accent : Color.FromArgb(230, 145, 35));

                        var blankOtherCells = new List<Point>(_occupiedIconCells.Count);
                        foreach (long k in _occupiedIconCells)
                            blankOtherCells.Add(new Point((int)(k >> 32), (int)(k & 0xFFFFFFFFL)));
                        bool blankCompactLeft, blankCompactRight;
                        FenceManager.GetAdaptiveHorizontalCompact(
                            _existingFences, null, previewOuter.X, previewOuter.Y, previewOuter.Width, previewOuter.Height,
                            allAreas, _metrics, blankOtherCells,
                            out blankCompactLeft, out blankCompactRight);
                        int hh;
                        Rectangle snappedScreen = FenceChromeForm.ComputeGridBounds(
                            previewOuter.X, previewOuter.Y, previewOuter.Width, previewOuter.Height, _metrics, localDpi, work, out hh,
                            blankCompactLeft, blankCompactRight);
                        Rectangle snappedLocal = new Rectangle(
                            snappedScreen.X - Bounds.X, snappedScreen.Y - Bounds.Y,
                            snappedScreen.Width, snappedScreen.Height);

                        using (Brush fill = new SolidBrush(Color.FromArgb(60, frameColor)))
                        using (Pen pen = new Pen(frameColor, 2.5f * localDpi))
                        {
                            e.Graphics.FillRectangle(fill, snappedLocal);
                            e.Graphics.DrawRectangle(pen, snappedLocal);
                        }
                        Rectangle innerLocal = new Rectangle(
                            _metrics.OriginX + (previewOuter.X + 1) * _metrics.CellWidth - Bounds.X,
                            _metrics.OriginY + (previewOuter.Y + 1) * _metrics.CellHeight - Bounds.Y,
                            (previewOuter.Width - 2) * _metrics.CellWidth,
                            (previewOuter.Height - 2) * _metrics.CellHeight);
                        using (Pen dashPen = new Pen(Color.FromArgb(180, frameColor), 1.5f) { DashStyle = DashStyle.Dash })
                            e.Graphics.DrawRectangle(dashPen, innerLocal);

                        string badge = fitted.IsEmpty
                            ? "该区域无不影响图标的空闲空间"
                            : (exactFit
                                ? string.Format("新建空白分区（{0}×{1} 格，不影响任何图标）", previewOuter.Width - 2, previewOuter.Height - 2)
                                : string.Format("已自动避开图标调整为 {0}×{1} 格", previewOuter.Width - 2, previewOuter.Height - 2));
                        DrawPreviewBadge(e.Graphics, badge, snappedLocal, frameColor, localDpi);
                        drewSnapped = true;
                    }
                }

                if (!drewSnapped)
                {
                    using (Brush fill = new SolidBrush(Color.FromArgb(70, accent)))
                    using (Pen pen = new Pen(accent, 2.2f * tipDpi))
                    {
                        e.Graphics.FillRectangle(fill, localRect);
                        e.Graphics.DrawRectangle(pen, localRect);
                    }
                }
            }
        }

        private void DrawPreviewBadge(Graphics g, string text, Rectangle box, Color badgeColor, float dpi)
        {
            using (Font bf = new Font("Microsoft YaHei UI", 13f * dpi, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                SizeF sz = g.MeasureString(text, bf);
                int padX = (int)Math.Round(10 * dpi);
                int padY = (int)Math.Round(5 * dpi);
                int bw = (int)Math.Ceiling(sz.Width) + padX * 2;
                int bh = (int)Math.Ceiling(sz.Height) + padY * 2;
                int bx = Math.Max(8, Math.Min(Width - bw - 8, box.Left + (box.Width - bw) / 2));
                int by = box.Top - bh - (int)Math.Round(8 * dpi);
                if (by < 8) by = box.Bottom + (int)Math.Round(8 * dpi);
                Rectangle br = new Rectangle(bx, by, bw, bh);
                using (Brush bg = new SolidBrush(Color.FromArgb(255, 22, 28, 40)))
                using (Pen border = new Pen(badgeColor, Math.Max(1.5f, 2f * dpi)))
                using (Brush fg = new SolidBrush(Color.White))
                {
                    g.FillRectangle(bg, br);
                    g.DrawRectangle(border, br);
                    g.DrawString(text, bf, fg, bx + padX, by + padY);
                }
            }
        }
    }
}
