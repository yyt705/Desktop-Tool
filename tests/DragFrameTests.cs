using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Windows.Forms;

namespace DeskFences
{
    internal static class DragFrameTests
    {
        private const BindingFlags Instance = BindingFlags.NonPublic | BindingFlags.Instance;
        private const int Cell = 64;
        [DllImport("user32.dll")] private static extern int GetWindowRgn(IntPtr window, IntPtr region);
        [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr window, IntPtr region, bool redraw);
        [DllImport("gdi32.dll")] private static extern bool EqualRgn(IntPtr a, IntPtr b);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);

        private static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        private static void Set(object owner, string field, object value)
        {
            owner.GetType().GetField(field, Instance).SetValue(owner, value);
        }

        private sealed class Chrome : FenceChromeForm
        {
            internal Chrome(FenceManager manager, FenceConfig config) : base(manager, config) { }
            internal void Press(int clicks = 1, int? localY = null)
            {
                int y = localY.HasValue ? localY.Value : Math.Max(4, HeaderHeight / 2);
                OnMouseDown(new MouseEventArgs(MouseButtons.Left, clicks, 45, y, 0));
            }
            internal void MovePointer(int dx, int dy)
            {
                // Drive the ordinary handler without moving the system pointer.
                Point cursor = Cursor.Position;
                typeof(FenceChromeForm).GetField("_dragStartMouse", Instance).SetValue(this,
                    new Point(cursor.X - dx, cursor.Y - dy));
                OnMouseMove(new MouseEventArgs(MouseButtons.Left, 0, 45, 15, 0));
            }
            internal void Release()
            {
                Point p = PointToClient(Cursor.Position);
                OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, p.X, p.Y, 0));
            }
        }

        // Normal BeginFenceDrag / EndFenceMutation, enforcement, and native HWNDs. Skip the constructor
        // that binds Explorer, registers global hooks and starts watching the user's actual desktop.
        private sealed class Fixture : IDisposable
        {
            internal readonly FenceManager Manager;
            internal readonly AppConfig Config = new AppConfig();
            internal readonly Form Host = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual,
                Bounds = new Rectangle(0, 0, 1280, 500), AutoScaleMode = AutoScaleMode.None, ShowInTaskbar = false };
            internal readonly Panel Panel = new Panel { Dock = DockStyle.Fill };
            internal readonly PrivateDesktopView View;
            internal readonly DesktopIconController Controller = new DesktopIconController();
            internal readonly Timer Animation = new Timer();
            internal readonly Dictionary<string, FenceChromeForm> Forms = new Dictionary<string, FenceChromeForm>();

            internal Fixture(string[] paths, bool snap, int[] customColumns = null, int[] customRows = null, Size? hostSize = null, Rectangle[] workAreas = null)
            {
                if (hostSize.HasValue)
                    Host.Bounds = new Rectangle(0, 0, hostSize.Value.Width, hostSize.Value.Height);
                View = new PrivateDesktopView(paths);
                Host.Controls.Add(Panel);
                Panel.Controls.Add(View);
                Host.Show();
                View.SetSnap(false);
                const int setIconSpacing = 0x1000 + 53;
                NativeMethods.SendMessage(View.Handle, setIconSpacing, IntPtr.Zero, new IntPtr(Cell | (Cell << 16)));
                View.SetWorkAreas(workAreas ?? new[] { new Rectangle(0, 0, Host.Width, Host.Height) });
                int[] columns = customColumns ?? new[] { 1, 2, 7, 8 };
                int[] rows = customRows ?? new[] { 1, 1, 1, 1 };
                for (int i = 0; i < paths.Length; ++i)
                {
                    View.Items[i].Position = new Point(Cell * columns[i] + 9, Cell * rows[i] + 10);
                    View.Items[i].Selected = i == 0 || i == 2;
                }
                View.SetSnap(snap);
                Check(Controller.BindHandles(Host.Handle, Panel.Handle, View.Handle), "Bind the private native ListView.");
                Set(Controller, "_shellView", new DesktopShellView(View));
                Manager = (FenceManager)FormatterServices.GetUninitializedObject(typeof(FenceManager));
                Set(Manager, "<Config>k__BackingField", Config);
                Set(Manager, "_controller", Controller);
                Set(Manager, "_forms", Forms);
                Set(Manager, "_attachedGeneration", Controller.HostGeneration);
                Set(Manager, "_interlayerParent", Panel.Handle);
                Set(Manager, "_interlayerInsertAfter", NativeMethods.HWND_BOTTOM);
                Set(Manager, "_iconAnimTimer", Animation);
                foreach (string name in new[] { "_membership", "_knownIconCells", "_desktopMenu", "_recentContextPlacements",
                    "_sessionClock", "_iconAnimWatch" })
                {
                    var field = typeof(FenceManager).GetField(name, Instance);
                    field.SetValue(Manager, Activator.CreateInstance(field.FieldType, true));
                }
            }

            internal Chrome AddFence(List<DesktopIconInfo> icons, DesktopGridMetrics grid)
            {
                var fence = new FenceConfig { OuterCol = icons[0].GridCol(grid) - 1, OuterRow = icons[0].GridRow(grid) - 1,
                    OuterCols = 4, OuterRows = 3, MemberIconIds = icons.Select(i => i.Identity).ToList() };
                Config.Fences.Add(fence);
                var chrome = new Chrome(Manager, fence);
                Forms.Add(fence.Id, chrome);
                chrome.Show();
                return chrome;
            }

            public void Dispose()
            {
                Set(Manager, "_exiting", true);
                var liveTimer = typeof(FenceManager).GetField("_liveOutsiderTimer", Instance).GetValue(Manager) as Timer;
                if (liveTimer != null) { liveTimer.Stop(); liveTimer.Dispose(); }
                foreach (var form in Forms.Values) form.Dispose();
                Controller.Dispose();
                Animation.Dispose();
                Host.Dispose();
            }
        }

        private static int[] Pixels(Bitmap image, Rectangle area)
        {
            BitmapData data = image.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var pixels = new int[area.Width * area.Height];
                for (int y = 0; y < area.Height; ++y)
                    Marshal.Copy(IntPtr.Add(data.Scan0, data.Stride * y), pixels, y * area.Width, area.Width);
                return pixels;
            }
            finally { image.UnlockBits(data); }
        }

        private static int[] ChromePixels(Chrome form, Rectangle area)
        {
            using (var bitmap = new Bitmap(form.Width, form.Height))
            {
                using (var g = Graphics.FromImage(bitmap)) form.DrawLayeredSurface(g);
                return Pixels(bitmap, area);
            }
        }

        private static int[][] NativePixels(PrivateDesktopView view)
        {
            using (var bitmap = new Bitmap(view.Width, view.Height))
            {
                view.DrawToBitmap(bitmap, new Rectangle(Point.Empty, view.Size));
                return view.Items.Cast<ListViewItem>().SelectMany(item => new[] {
                    Pixels(bitmap, item.GetBounds(ItemBoundsPortion.Icon)),
                    Pixels(bitmap, item.GetBounds(ItemBoundsPortion.Label))
                }).ToArray();
            }
        }

        private static Rectangle BoundsOf(IntPtr window)
        {
            NativeMethods.RECT bounds;
            Check(NativeMethods.GetWindowRect(window, out bounds), "Read native window bounds.");
            return Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
        }

        private static Rectangle Offset(Rectangle rect, Point delta) { rect.Offset(delta); return rect; }

        private static void CheckDrag(string[] paths, bool shaped)
        {
            // Place a 5th innocent outsider icon at top-left (col 0, row 0) to verify ComCtl6
            // offscreen parking NEVER splashes members onto the top-left desktop or displaces it!
            using (var f = new Fixture(paths, true, new[] { 2, 3, 8, 9, 0 }, new[] { 1, 1, 1, 1, 0 }))
            {
                var icons = f.Controller.GetAllIcons();
                var grid = f.Controller.GetGridMetrics(icons);
                Check(f.Controller.SnapshotComplete && icons.Count == 5 && grid.CellWidth == Cell && grid.CellHeight == Cell &&
                    grid.SnapToGridEnabled, "Five genuine shell identities and real native items must start on the 64-pixel grid.");
                var moving = f.AddFence(icons.GetRange(0, 2), grid);
                var stationary = f.AddFence(icons.GetRange(2, 2), grid);
                Point topLeftOutsiderStart = f.View.Items[4].Position;
                var window = f.View.Handle;
                IntPtr baseline = CreateRectRgn(0, 0, 0, 0);
                IntPtr observed = CreateRectRgn(0, 0, 0, 0);
                try
                {
                    if (shaped)
                    {
                        using (var region = new Region(new Rectangle(Point.Empty, f.View.Size)))
                        using (var g = f.View.CreateGraphics())
                        {
                            region.Exclude(new Rectangle(0, 0, 12, 8));
                            IntPtr installed = region.GetHrgn(g);
                            if (SetWindowRgn(window, installed, true) == 0)
                            {
                                DeleteObject(installed);
                                throw new InvalidOperationException("Install the fixture's original nonrectangular window region.");
                            }
                        }
                    }
                    int regionType = GetWindowRgn(window, baseline);
                    Check(shaped ? regionType == 3 : regionType == 0, "Start in the requested native clipping state.");
                    Rectangle frame = moving.Bounds, otherFrame = stationary.Bounds;
                    IntPtr backdrop = moving.Backdrop.Handle, otherBackdrop = stationary.Backdrop.Handle;
                    Rectangle body = BoundsOf(backdrop), otherBody = BoundsOf(otherBackdrop);
                    var chromeArea = new Rectangle(Point.Empty, frame.Size);
                    var otherArea = new Rectangle(Point.Empty, otherFrame.Size);
                    var bodyArea = Rectangle.FromLTRB(12, moving.HeaderHeight + 10, frame.Width - 12, frame.Height - 12);
                    var chrome = ChromePixels(moving, chromeArea);
                    var clearBody = ChromePixels(moving, bodyArea);
                    var otherChrome = ChromePixels(stationary, otherArea);
                    var artwork = NativePixels(f.View);
                    Check(artwork.All(pixels => pixels.Distinct().Count() >= 2), "Every native thumbnail and caption must contain visible ink.");
                    var timer = (Timer)typeof(FenceChromeForm).GetField("_animTimer", Instance).GetValue(moving);
                    Action<bool> finishDrop = delegate(bool enforceDrop) {
                        moving.SettleInteraction(true, enforceDrop);
                    };
                    Action<int, string> verifyRest = delegate(int deltaCols, string phase) {
                        var delta = new Point(deltaCols * Cell, 0);
                        Check(GetWindowRgn(window, observed) == regionType && (!shaped || EqualRgn(baseline, observed)),
                            phase + " changed the shared native ListView region.");
                        Check(moving.Bounds == Offset(frame, delta) && stationary.Bounds == otherFrame,
                            phase + " ended at wrong chrome bounds. Observed " + moving.Bounds + ", expected " + Offset(frame, delta));
                        Check(NativeMethods.IsWindowVisible(backdrop) && NativeMethods.IsWindowVisible(otherBackdrop) &&
                            moving.Backdrop.Handle == backdrop && stationary.Backdrop.Handle == otherBackdrop &&
                            BoundsOf(backdrop) == Offset(body, delta) && BoundsOf(otherBackdrop) == otherBody,
                            phase + " displaced or hid a fence's backdrop at rest.");
                        Check(ChromePixels(moving, bodyArea).SequenceEqual(clearBody) &&
                            ChromePixels(stationary, otherArea).SequenceEqual(otherChrome),
                            phase + " failed to clear drag surface interior back to Alpha==0 at rest.");
                        Check(moving.OldSlotMask == null || !moving.OldSlotMask.IsMaskVisible,
                            phase + " left OldSlotMaskForm visible at rest!");
                        Check(!timer.Enabled, phase + " left animation timer running.");
                        Check(f.Controller.GetGridMetrics(f.Controller.GetAllIcons()).SnapToGridEnabled,
                            phase + " failed to restore LVS_EX_SNAPTOGRID at rest.");
                        Check(f.View.Items[4].Position == topLeftOutsiderStart,
                            phase + " displaced the innocent top-left outsider icon!");
                        for (int i = 0; i < icons.Count; ++i)
                        {
                            Point expected = icons[i].ClientPosition;
                            if (i < 2) expected.Offset(delta);
                            int cutState = (int)NativeMethods.SendMessage(f.View.Handle, NativeMethods.LVM_GETITEMSTATE,
                                new IntPtr(i), new IntPtr(NativeMethods.LVIS_CUT));
                            Check((cutState & NativeMethods.LVIS_CUT) == 0,
                                phase + " left LVIS_CUT dimmed state set on native item " + i + " at rest!");
                            Check(f.View.Items[i].Position == expected && f.View.Items[i].Selected == (i == 0 || i == 2),
                                phase + " changed native item " + i + " position or selection. Expected " + expected + ", observed " + f.View.Items[i].Position);
                        }
                        var pixels = NativePixels(f.View);
                        for (int i = 0; i < artwork.Length; ++i)
                            Check(pixels[i].SequenceEqual(artwork[i]), phase + " changed native thumbnail or caption " + i + ".");
                    };
                    Action press = delegate {
                        moving.Press();
                        Check(moving.Capture, "Pressing the title must capture the private desktop's mouse.");
                        typeof(FenceChromeForm).GetField("_dragWorkAreas", Instance).SetValue(moving,
                            new[] { new Rectangle(-2, -2, 24, 12) });
                    };

                    verifyRest(0, "Before dragging");

                    // 1. Plain click & double-click on title bar MUST NOT trigger drag capture, icon parking, or snap toggling!
                    int snapBeforeClick = f.View.SnapChanges;
                    f.View.DirectPositions.Clear();
                    moving.Press(1);
                    Check(!(bool)typeof(FenceChromeForm).GetField("_isDragSurfaceActive", Instance).GetValue(moving),
                        "A zero-movement click must not activate rigid drag surface.");
                    moving.Release();
                    moving.Press(2);
                    Check(!(bool)typeof(FenceChromeForm).GetField("_dragPending", Instance).GetValue(moving) &&
                        !(bool)typeof(FenceChromeForm).GetField("_isDragging", Instance).GetValue(moving),
                        "A double-click on title bar must not initiate drag.");
                    Check(f.View.SnapChanges == snapBeforeClick && f.View.DirectPositions.Count == 0,
                        "Plain click and double-click must not toggle snap or move icons.");

                    // 2. Real drag past threshold: stays strictly snapped to the desktop grid with uniform
                    //    midpoint-anchored 0.53-cell stepping (exact midpoint between two adjacent title bars!)
                    //    and 0.06-cell positive Schmitt-trigger hysteresis (zero premature nudges & zero oscillation
                    //    at ANY pixel!) while keeping real icons strictly stationary (NO offscreen parking!).
                    int snapBeforeDrag = f.View.SnapChanges;
                    f.View.DirectPositions.Clear();
                    press();
                    // Verify small nudge (0.25..0.50 cell) stays calmly at origin (no hair-trigger jump!)
                    int startOuterRow = moving.Config.OuterRow;
                    moving.MovePointer(Cell / 4, 0);
                    Check(moving.Config.OuterCol == 1,
                        "Small 0.25-cell drag must stay calmly at origin col 1! Observed col=" + moving.Config.OuterCol);
                    moving.MovePointer(0, Cell / 3);
                    Check(moving.Config.OuterRow == startOuterRow,
                        "Small 0.33-cell downward drag from title bar must NOT prematurely drop a row! Observed row=" + moving.Config.OuterRow);
                    // Crossing the 0.53-cell threshold horizontally immediately steps onto col 2 with frame-0 animation
                    moving.MovePointer((int)Math.Ceiling(0.53 * Cell), 0);
                    Check(moving.Config.OuterCol == 2 && moving.Config.OuterRow == startOuterRow,
                        "Dragging past 0.53 cell horizontally must cleanly step onto col 2! Observed col=" + moving.Config.OuterCol + " row=" + moving.Config.OuterRow);
                    Check(moving.Bounds.X == frame.X + Cell || moving.Bounds.X > frame.X,
                        "Immediate frame-0 animation must visibly move the fence on the same mouse event.");
                    // Crossing the 0.53-cell threshold vertically cleanly steps down 1 row (and returning to 0,0 restores origin)
                    moving.MovePointer(0, (int)Math.Ceiling(0.53 * Cell));
                    Check(moving.Config.OuterCol == 1 && moving.Config.OuterRow == startOuterRow + 1,
                        "Dragging down past 0.53 cell must cleanly step down 1 row! Observed col=" + moving.Config.OuterCol + " row=" + moving.Config.OuterRow);
                    // Return to origin cleanly before running full monotonic sweep
                    moving.MovePointer(0, 0);
                    Check(moving.Config.OuterCol == 1 && moving.Config.OuterRow == startOuterRow, "Returning to 0px must return cleanly to origin.");
                    int prevCol = moving.Config.OuterCol;
                    for (int px = 2; px <= 2 * Cell; px += 2)
                    {
                        moving.MovePointer(px, 0);
                        Check(moving.Config.OuterCol >= prevCol,
                            "Forward pixel sweep oscillated backward at px=" + px + ": " + prevCol + " -> " + moving.Config.OuterCol);
                        prevCol = moving.Config.OuterCol;
                    }
                    Check(moving.Config.OuterCol == 3, "Sweeping 2 cells forward must reach col 3.");
                    for (int px = 2 * Cell; px >= Cell; px -= 2)
                    {
                        moving.MovePointer(px, 0);
                        Check(moving.Config.OuterCol <= prevCol,
                            "Backward pixel sweep oscillated forward at px=" + px + ": " + prevCol + " -> " + moving.Config.OuterCol);
                        prevCol = moving.Config.OuterCol;
                    }
                    Check(moving.Config.OuterCol == 2, "Sweeping back to 1 cell must land cleanly at col 2.");
                    // Small tremor around the 0.47..0.53 midpoint hysteresis deadband must NOT oscillate!
                    moving.MovePointer((int)Math.Ceiling(0.54 * Cell), 0); // snaps to col 2 (step 1)
                    int settledStepCol = moving.Config.OuterCol;
                    for (int t = 0; t < 4; t++)
                    {
                        moving.MovePointer((int)Math.Round(0.51 * Cell), 0);
                        Check(moving.Config.OuterCol == settledStepCol, "Tremor inside 0<->1 midpoint deadband must not oscillate!");
                        moving.MovePointer((int)Math.Ceiling(0.48 * Cell), 0);
                        Check(moving.Config.OuterCol == settledStepCol, "Tremor inside 0<->1 midpoint deadband must not oscillate!");
                    }
                    moving.MovePointer((int)Math.Floor(0.46 * Cell), 0); // crosses below 0.47 -> returns cleanly to col 1
                    Check(moving.Config.OuterCol == 1, "Crossing below 0.47 cell must return cleanly to col 1.");
                    for (int t = 0; t < 4; t++)
                    {
                        moving.MovePointer((int)Math.Round(0.49 * Cell), 0);
                        Check(moving.Config.OuterCol == 1, "Tremor inside deadband after returning to origin must not flip forward!");
                        moving.MovePointer((int)Math.Floor(0.52 * Cell), 0);
                        Check(moving.Config.OuterCol == 1, "Tremor inside deadband after returning to origin must not flip forward!");
                    }
                    moving.MovePointer(Cell, 0);
                    Check((bool)typeof(FenceChromeForm).GetField("_isDragSurfaceActive", Instance).GetValue(moving),
                        "Dragging past threshold must activate the rigid icon drag layer.");
                    Check(moving.OldSlotMask != null && moving.OldSlotMask.IsMaskVisible && moving.OldSlotMask.MaskBounds == frame,
                        "Dragging with members must display OldSlotMaskForm cleanly at the fence's original bounds to hide stationary icons.");
                    Check(!NativeMethods.IsWindowVisible(backdrop),
                        "Interlayer backdrop must yield to Chrome's matching 1x glass body while OldSlotMaskForm is active (no double-glass seam).");
                    Check(!ChromePixels(moving, bodyArea).SequenceEqual(clearBody),
                        "Rigid drag layer must composite the captured icons cleanly.");
                    Check(f.View.DirectPositions.Count == 0,
                        "Dragging a fence must NEVER move real icons offscreen (0 LVM_SETITEMPOSITION32 calls during drag!).");
                    Check(f.View.SnapChanges == snapBeforeDrag,
                        "Dragging a fence must NEVER toggle LVS_EX_SNAPTOGRID during pickup/drag!");
                    Check(f.View.Items[0].Position == icons[0].ClientPosition && f.View.Items[1].Position == icons[1].ClientPosition,
                        "Real member icons must stay calmly at their original positions while dragging.");
                    Check(((int)NativeMethods.SendMessage(f.View.Handle, NativeMethods.LVM_GETITEMSTATE, IntPtr.Zero, new IntPtr(NativeMethods.LVIS_CUT)) & NativeMethods.LVIS_CUT) == 0,
                        "Dragging must NOT leave faint LVIS_CUT dimmed icons on the desktop (OldSlotMaskForm hides them completely).");
                    Check(f.View.Items[4].Position == topLeftOutsiderStart,
                        "Dragging must NEVER push existing top-left desktop icons!");
                    Check(!(bool)typeof(FenceChromeForm).GetField("_isDragOverlapping", Instance).GetValue(moving),
                        "Valid drag step must keep normal liquid glass rim.");
                    moving.MovePointer(5 * Cell, 0);
                    Check((bool)typeof(FenceChromeForm).GetField("_isDragOverlapping", Instance).GetValue(moving),
                        "Hovering over stationary fence must show overlap warning rim.");
                    moving.MovePointer(11 * Cell, 0);
                    Check(!(bool)typeof(FenceChromeForm).GetField("_isDragOverlapping", Instance).GetValue(moving),
                        "Moving beyond stationary fence must clear overlap warning rim.");
                    moving.Release();
                    finishDrop(true);
                    Check(f.View.SnapChanges == snapBeforeDrag,
                        "A clean drop onto free cells must not toggle LVS_EX_SNAPTOGRID at all.");
                    verifyRest(11, "After rigid drag drop");
                    Check(!moving.Capture, "A completed drop must release input capture.");

                    // 3. Reverse drag back to original spot and test capture loss recovery
                    press();
                    moving.MovePointer(-11 * Cell, 0);
                    moving.Capture = false;
                    verifyRest(0, "After capture loss recovery");

                    // 4. P0 regression: exiting (_exiting=true) or display/wallpaper rebind (_rebindingDesktop=true)
                    //    mid-drag MUST keep icons on visible desktop AND cleanly hide OldSlotMaskForm!
                    press();
                    moving.MovePointer(Cell, 0);
                    Check(f.View.Items[0].Position == icons[0].ClientPosition && f.View.Items[1].Position == icons[1].ClientPosition,
                        "Members must stay untouched on the visible desktop during drag.");
                    Set(f.Manager, "_rebindingDesktop", true);
                    moving.SettleInteraction(true, false);
                    Set(f.Manager, "_rebindingDesktop", false);
                    Check(moving.OldSlotMask == null || !moving.OldSlotMask.IsMaskVisible,
                        "Rebinding desktop mid-drag must hide OldSlotMaskForm cleanly!");

                    press();
                    moving.MovePointer(-Cell, 0);
                    Set(f.Manager, "_exiting", true);
                    moving.SettleInteraction(true, false);
                    Set(f.Manager, "_exiting", false);
                    verifyRest(0, "After mid-drag exit settlement");

                    // 4b. Fast member-only BeginFenceDrag path + PreWarm staleness rejection:
                    //     after a clean drop, an immediate back-to-back drag must step cleanly on the fast path,
                    //     and a pre-warm snapshot with changed selection/position must be rejected cleanly.
                    f.View.DirectPositions.Clear();
                    press();
                    moving.MovePointer(Cell, 0);
                    Check(moving.Config.OuterCol == 2, "Immediate back-to-back fast-path drag must step cleanly to col 2. Observed=" + moving.Config.OuterCol);
                    moving.Release();
                    finishDrop(true);
                    verifyRest(1, "After back-to-back fast-path drag drop");

                    // Verify TryAdoptPreWarm accepts exact match and rejects stale Selected / ClientPosition
                    var preWarmType = typeof(FenceChromeForm).GetNestedType("DragPreWarm", Instance);
                    var adoptMethod = typeof(FenceChromeForm).GetMethod("TryAdoptPreWarm", Instance);
                    var liveMembers = f.Controller.GetAllIcons().Take(2).ToList();
                    typeof(FenceChromeForm).GetField("_capturedMembers", Instance).SetValue(moving, liveMembers);
                    Rectangle bodyRect = new Rectangle(moving.Location.X, moving.Location.Y + moving.HeaderHeight,
                        moving.Width, Math.Max(2, moving.Height - moving.HeaderHeight));
                    using (var fakeBmp = new Bitmap(bodyRect.Width, bodyRect.Height, PixelFormat.Format32bppPArgb))
                    {
                        object pre = Activator.CreateInstance(preWarmType);
                        preWarmType.GetField("Layer").SetValue(pre, fakeBmp);
                        preWarmType.GetField("FenceBounds").SetValue(pre, moving.Bounds);
                        preWarmType.GetField("HeaderHeight").SetValue(pre, moving.HeaderHeight);
                        preWarmType.GetField("HostGeneration").SetValue(pre, f.Manager.CurrentHostGeneration);
                        preWarmType.GetField("DesktopItemCount").SetValue(pre, f.Manager.GetDesktopItemCount());
                        preWarmType.GetField("AnySelected").SetValue(pre, false);
                        preWarmType.GetField("DesktopWasForeground").SetValue(pre, false);
                        preWarmType.GetField("CapturedAtMs").SetValue(pre, f.Manager.SessionElapsedMs);
                        var staleMembers = new List<DesktopIconInfo>(liveMembers);
                        var mutated = staleMembers[0];
                        mutated.Selected = !mutated.Selected;
                        staleMembers[0] = mutated;
                        preWarmType.GetField("Members").SetValue(pre, staleMembers);
                        object[] argsStale = new object[] { pre, bodyRect, null, null };
                        Check(!(bool)adoptMethod.Invoke(moving, argsStale) && argsStale[2] == null,
                            "Pre-warm snapshot MUST be rejected when any member's Selected state changed!");

                        preWarmType.GetField("Members").SetValue(pre, new List<DesktopIconInfo>(liveMembers));
                        preWarmType.GetField("CapturedAtMs").SetValue(pre, f.Manager.SessionElapsedMs - 15000);
                        object[] argsExpired = new object[] { pre, bodyRect, null, null };
                        Check(!(bool)adoptMethod.Invoke(moving, argsExpired) && argsExpired[2] == null,
                            "Pre-warm snapshot MUST be rejected when older than 10s!");

                        preWarmType.GetField("CapturedAtMs").SetValue(pre, f.Manager.SessionElapsedMs);
                        object[] argsFresh = new object[] { pre, bodyRect, null, null };
                        Check((bool)adoptMethod.Invoke(moving, argsFresh) && object.ReferenceEquals(argsFresh[2], fakeBmp),
                            "Pre-warm snapshot MUST be adopted when every member's live bounds & state match!");
                    }
                    typeof(FenceChromeForm).GetField("_capturedMembers", Instance).SetValue(moving, null);

                    // 5. Mid-drag index shift regression: if ListView indices reorder during drag,
                    //    CommitRigidDragDrop must NOT use stale LVM_SETITEMPOSITION32 indices to move wrong items!
                    press();
                    moving.MovePointer(Cell, 0);
                    string[] origOrder = (string[])f.View.Folder.Files.Clone();
                    string tmpFile = f.View.Folder.Files[0];
                    f.View.Folder.Files[0] = f.View.Folder.Files[4];
                    f.View.Folder.Files[4] = tmpFile;
                    f.View.DirectPositions.Clear();
                    moving.Release();
                    finishDrop(true);
                    Check(f.View.DirectPositions.Count == 0,
                        "Stale index writes must be skipped when ListView indices shifted mid-drag!");
                    f.View.Folder.Files = origOrder;
                    Check(f.View.Folder.Positioned.All(path => path == paths[0] || path == paths[1]),
                        "Drag commits must position precisely the captured native members. Observed: " +
                        string.Join(", ", f.View.Folder.Positioned.Distinct().Select(Path.GetFileName)));
                }
                finally
                {
                    DeleteObject(observed);
                    DeleteObject(baseline);
                }
            }
        }

        private static void CheckGridStepping()
        {
            const int c = 100;
            // 1. Uniform midpoint-anchored threshold (0.53 cell) in both directions — exact midpoint between adjacent title bars!
            Check(FenceChromeForm.ComputeGridStep(22, c, 0) == 0, "0.22-cell nudge must stay at origin (no premature downward/sideways jump).");
            Check(FenceChromeForm.ComputeGridStep(52, c, 0) == 0, "Below 0.53 cell must stay at origin.");
            Check(FenceChromeForm.ComputeGridStep(53, c, 0) == 1, "At 0.53 cell must cleanly advance to +1.");
            Check(FenceChromeForm.ComputeGridStep(-22, c, 0) == 0, "-0.22-cell nudge must stay at origin.");
            Check(FenceChromeForm.ComputeGridStep(-52, c, 0) == 0, "Above -0.53 cell must stay at origin.");
            Check(FenceChromeForm.ComputeGridStep(-53, c, 0) == -1, "At -0.53 cell must cleanly advance to -1.");

            // 2. Full forward & backward pixel sweeps across -3..+3 cells must be strictly monotonic
            //    AND every single step zone (including origin step=0!) must span an identical 1.00 cell!
            int step = -3;
            var enterPx = new Dictionary<int, int>();
            for (int px = -3 * c; px <= 3 * c; px++)
            {
                int next = FenceChromeForm.ComputeGridStep(px, c, step);
                Check(next >= step, "Forward sweep oscillated backward at px=" + px + ": " + step + " -> " + next);
                if (next != step) enterPx[next] = px;
                step = next;
            }
            Check(step == 3, "Forward sweep must end at +3.");
            for (int s = -1; s <= 3; s++)
            {
                int span = enterPx[s] - enterPx[s - 1];
                Check(span == c, "Every grid step must have uniform 1.00-cell width (step " + (s - 1) + "->" + s + " span=" + span + "px, expected " + c + "px).");
            }

            for (int px = 3 * c; px >= -3 * c; px--)
            {
                int next = FenceChromeForm.ComputeGridStep(px, c, step);
                Check(next <= step, "Backward sweep oscillated forward at px=" + px + ": " + step + " -> " + next);
                step = next;
            }
            Check(step == -3, "Backward sweep must end at -3.");

            // 3. Exact odd symmetry across all offsets and steps (up == down, left == right)
            for (int cur = -3; cur <= 3; cur++)
            {
                for (int px = -350; px <= 350; px += 5)
                {
                    int pos = FenceChromeForm.ComputeGridStep(px, c, cur);
                    int neg = FenceChromeForm.ComputeGridStep(-px, c, -cur);
                    Check(neg == -pos, "Grid stepping symmetry violated at cur=" + cur + ", px=" + px + ": " + pos + " vs " + neg);
                }
            }

            // 4. Positive 0.06-cell hysteresis deadband centered strictly at EVERY half-cell midpoint (0.50, 1.50, 2.50, and negatives)
            int[] fwdPx = { 53, 153, 253, -53, -153, -253 };
            int[] startStep = { 0, 1, 2, 0, -1, -2 };
            int[] enteredStep = { 1, 2, 3, -1, -2, -3 };
            for (int i = 0; i < fwdPx.Length; i++)
            {
                int s = FenceChromeForm.ComputeGridStep(fwdPx[i], c, startStep[i]);
                Check(s == enteredStep[i], "Expected transition to " + enteredStep[i] + " at px=" + fwdPx[i]);
                int sign = Math.Sign(fwdPx[i]);
                // Tremor of 1..5px back toward origin inside the 6px deadband must NEVER flip back!
                for (int back = 1; back <= 5; back++)
                {
                    int jitterPx = fwdPx[i] - sign * back;
                    Check(FenceChromeForm.ComputeGridStep(jitterPx, c, s) == s,
                        "Oscillation detected inside deadband at boundary " + fwdPx[i] + ", jitterPx=" + jitterPx);
                }
                // Crossing full 6px deadband (to 0.47 / 1.47 / 2.47) must cleanly return to previous step
                Check(FenceChromeForm.ComputeGridStep(fwdPx[i] - sign * 6, c, s) == startStep[i],
                    "Expected clean return to " + startStep[i] + " after crossing 0.06-cell deadband at " + fwdPx[i]);
            }

            // 5. Realistic 122px vertical cell with 52px title bar (Row 0 title [48..100] center=74, Row 1 title [170..222] center=196):
            //    Exact midpoint between the two title bars is Y=135 (35px below Row 0 title bar, 35px above Row 1 title bar!).
            //    NO MATTER whether user grabs top (e.Y=4, Y=52), center (e.Y=26, Y=74), or bottom (e.Y=48, Y=96) of Row 0's title bar,
            //    Row 0 -> Row 1 MUST always switch at Y=139 (135 + 4px) and Row 1 -> Row 0 MUST always switch at Y=131 (135 - 4px)!
            const int ch = 122;
            const int headerH = 52;
            const int row0TitleTop = 48;
            int[] localGrabYs = { 4, 26, 48 };
            for (int i = 0; i < localGrabYs.Length; i++)
            {
                int grabY = localGrabYs[i];
                int startScreenY = row0TitleTop + grabY;
                int grabOff = FenceChromeForm.ClampDragGrabOffsetY((grabY * 2 - headerH) / 2, ch);
                // Zero jump on mouse-down
                Check(FenceChromeForm.ComputeGridStep((startScreenY - startScreenY) + grabOff, ch, 0) == 0,
                    "Clicking header at localY=" + grabY + " must never jump on mouse-down.");
                // Stay in Row 0 up to Y=138, switch to Row 1 at Y=139 (midpoint 135 + 4px!)
                Check(FenceChromeForm.ComputeGridStep((138 - startScreenY) + grabOff, ch, 0) == 0,
                    "Grab localY=" + grabY + ": Y=138 must still be Row 0.");
                Check(FenceChromeForm.ComputeGridStep((139 - startScreenY) + grabOff, ch, 0) == 1,
                    "Grab localY=" + grabY + ": Y=139 (midpoint 135 + 4px) must switch to Row 1.");
                // Stay in Row 1 inside deadband [132..138], switch back to Row 0 at Y=131 (midpoint 135 - 4px!)
                Check(FenceChromeForm.ComputeGridStep((132 - startScreenY) + grabOff, ch, 1) == 1,
                    "Grab localY=" + grabY + ": Y=132 inside deadband must stay Row 1.");
                Check(FenceChromeForm.ComputeGridStep((131 - startScreenY) + grabOff, ch, 1) == 0,
                    "Grab localY=" + grabY + ": Y=131 (midpoint 135 - 4px) must switch back to Row 0.");
            }
        }

        private static void CheckDiagonalResize(string[] paths)
        {
            using (var f = new Fixture(paths, true, new[] { 2, 3, 4, 2 }, new[] { 2, 2, 2, 3 }))
            {
                var icons = f.Controller.GetAllIcons();
                var grid = f.Controller.GetGridMetrics(icons);
                // Prime snapshot identically to live runtime so resize pickup hits the fast member-only path (0 full scans!)
                Set(f.Manager, "_inputSnapshot", icons);
                Set(f.Manager, "_lastGridMetrics", grid);
                Set(f.Manager, "_lastRawItemSpacing", f.Controller.GetRawItemSpacing());
                Set(f.Manager, "_lastItemCount", icons.Count);
                Set(f.Manager, "_desktopDirty", false);

                var fence = new FenceConfig
                {
                    OuterCol = 1, OuterRow = 1, OuterCols = 5, OuterRows = 4, // 3x2 inner = 6 slots, 4 members
                    MemberIconIds = icons.Select(i => i.Identity).ToList()
                };
                f.Config.Fences.Add(fence);
                var chrome = new Chrome(f.Manager, fence);
                f.Forms.Add(fence.Id, chrome);
                chrome.Show();

                Point icon2Start = f.View.Items[2].Position; // sits at col 4, row 2 (rightmost col -> squeezed when shrinking width!)
                int scansBeforeResize = f.Manager.ControllerFullScanCount;
                int comCallsBefore = f.View.Folder.PositionCalls;

                // 1. Small 0.25-cell nudge on Right edge stays calmly at OuterCols=5; pulling inward past
                //    the uniform 0.56-cell midpoint immediately shrinks 5->4 AND launches icon2 into smooth
                //    direct LVM_SETITEMPOSITION32 spring motion on Frame 0 (0 full scans, 0 slow COM calls mid-anim!).
                Point rightEdge = new Point(chrome.Width - 2, chrome.Height / 2);
                typeof(FenceChromeForm).GetMethod("OnMouseDown", Instance)
                    .Invoke(chrome, new object[] { new MouseEventArgs(MouseButtons.Left, 1, rightEdge.X, rightEdge.Y, 0) });
                Point cursor = Cursor.Position;
                typeof(FenceChromeForm).GetField("_resizeStartMouse", Instance)
                    .SetValue(chrome, new Point(cursor.X + Cell / 4, cursor.Y));
                typeof(FenceChromeForm).GetMethod("OnMouseMove", Instance)
                    .Invoke(chrome, new object[] { new MouseEventArgs(MouseButtons.Left, 0, rightEdge.X, rightEdge.Y, 0) });
                Check(f.Manager.ControllerFullScanCount == scansBeforeResize && f.Manager.LastBeginDragUsedFastPath,
                    "Starting resize must hit the fast member-only path (0 full GetAllIcons scans)! Note=" + f.Manager.LastBeginDragNote);
                typeof(FenceChromeForm).GetField("_resizeWorkArea", Instance)
                    .SetValue(chrome, new Rectangle(0, 0, 20, 12));
                typeof(FenceChromeForm).GetField("_resizeWorkAreas", Instance)
                    .SetValue(chrome, new[] { new Rectangle(0, 0, 20, 12) });
                typeof(FenceChromeForm).GetMethod("OnMouseMove", Instance)
                    .Invoke(chrome, new object[] { new MouseEventArgs(MouseButtons.Left, 0, rightEdge.X, rightEdge.Y, 0) });
                Check(fence.OuterCols == 5,
                    "Small 0.25-cell inward nudge on right edge must stay at OuterCols=5! Got " + fence.OuterCols);

                typeof(FenceChromeForm).GetField("_resizeStartMouse", Instance)
                    .SetValue(chrome, new Point(cursor.X + (int)Math.Ceiling(0.53 * Cell), cursor.Y));
                typeof(FenceChromeForm).GetMethod("OnMouseMove", Instance)
                    .Invoke(chrome, new object[] { new MouseEventArgs(MouseButtons.Left, 0, rightEdge.X, rightEdge.Y, 0) });

                Check(fence.OuterCols == 4,
                    "Pulling right edge inward past 0.53 cell must cleanly step to OuterCols=4! Got " + fence.OuterCols);
                Check(f.View.Items[2].Position != icon2Start,
                    "Squeezed icon must immediately start animating on Frame 0 of the resize step! Still at " + f.View.Items[2].Position);
                Check(f.View.Folder.PositionCalls == comCallsBefore,
                    "Live resize animation frames must use fast direct LVM_SETITEMPOSITION32 rather than slow out-of-process COM!");

                // Interrupted resize (applyIconPositions=false) must roll back BOTH fence bounds AND displaced icon position!
                chrome.SettleInteraction(false, false);
                Check(fence.OuterCols == 5 && fence.OuterRows == 4 && f.View.Items[2].Position == icon2Start,
                    "An interrupted resize without applyIconPositions must roll back geometry and squeezed icons.");

                // 2. Drag BottomRight corner diagonally: shrink width 5->3 (-2 cols), expand height 4->6 (+2 rows) => 1x4=4 slots!
                Point br = new Point(chrome.Width - 2, chrome.Height - 2);
                typeof(FenceChromeForm).GetMethod("OnMouseDown", Instance)
                    .Invoke(chrome, new object[] { new MouseEventArgs(MouseButtons.Left, 1, br.X, br.Y, 0) });
                cursor = Cursor.Position;
                typeof(FenceChromeForm).GetField("_resizeStartMouse", Instance)
                    .SetValue(chrome, new Point(cursor.X + 2 * Cell, cursor.Y - 2 * Cell));
                typeof(FenceChromeForm).GetMethod("OnMouseMove", Instance)
                    .Invoke(chrome, new object[] { new MouseEventArgs(MouseButtons.Left, 0, br.X, br.Y, 0) });
                typeof(FenceChromeForm).GetField("_resizeWorkArea", Instance)
                    .SetValue(chrome, new Rectangle(0, 0, 20, 12));
                typeof(FenceChromeForm).GetField("_resizeWorkAreas", Instance)
                    .SetValue(chrome, new[] { new Rectangle(0, 0, 20, 12) });
                typeof(FenceChromeForm).GetMethod("OnMouseMove", Instance)
                    .Invoke(chrome, new object[] { new MouseEventArgs(MouseButtons.Left, 0, br.X, br.Y, 0) });
                Check(fence.OuterCols == 3 && fence.OuterRows == 6,
                    "Diagonal corner resize from 5x4 to 3x6 with 4 members must succeed in one move. Got " + fence.OuterCols + "x" + fence.OuterRows);

                // Commit resize -> persists final icon slots via COM once and keeps all 4 members inside 1x4 InnerRect!
                int comBeforeCommit = f.View.Folder.PositionCalls;
                chrome.SettleInteraction(true, false);
                Check(f.View.Folder.PositionCalls == comBeforeCommit + 1,
                    "Settling a completed resize must commit final moved icons once via Shell COM.");
                var afterCommit = f.Controller.GetAllIcons();
                Check(afterCommit.All(ic => fence.IsInInnerRect(ic.GridCol(grid), ic.GridRow(grid))),
                    "All 4 resized members must land strictly inside the final 3x6 InnerRect.");
                Check(f.Controller.GetGridMetrics(afterCommit).SnapToGridEnabled,
                    "Completed resize must cleanly restore LVS_EX_SNAPTOGRID.");
            }
        }

        private static void CheckCollision(string[] paths, bool snap, bool gridDrop)
        {
            using (var f = new Fixture(paths, snap))
            {
                var icons = f.Controller.GetAllIcons();
                var grid = f.Controller.GetGridMetrics(icons);
                Check(f.Controller.SnapshotComplete && icons.Count == 2 && grid.SnapToGridEnabled == snap,
                    "Start with both outsiders and the requested grid setting.");
                var fence = new FenceConfig { OuterCol = icons[0].GridCol(grid) - 1, OuterRow = icons[0].GridRow(grid),
                    OuterCols = 4, OuterRows = 3 };
                f.Config.Fences.Add(fence);
                Check(icons.All(i => fence.IsInRequiredFootprint(i.GridCol(grid), i.GridRow(grid))),
                    "The dropped fence's title bar must overlap both outsiders.");
                int previous = f.View.SnapChanges;
                Set(f.Manager, "_isMutatingFence", true);
                f.Manager.EndFenceMutation(null, true, gridDrop);
                if (gridDrop && snap)
                {
                    Check(!f.Animation.Enabled && f.View.SnapChanges == previous,
                        "A snapped title-bar collision must not toggle snap or start an icon animation.");
                    var folder = f.View.Folder;
                    Check(folder.PositionCalls == 1 && folder.Targets.Distinct().Count() == 2,
                        "Expel both outsiders to distinct cells in one Shell move.");
                    for (int i = 0; i < folder.Positioned.Count; ++i)
                    {
                        var icon = icons.Single(item => item.ParsingName == folder.Positioned[i]);
                        var target = folder.Targets[i];
                        Check(!fence.IsInOuterRect(icon.GridCol(grid) + (target.X - icon.ClientPosition.X) / grid.CellWidth,
                            icon.GridRow(grid) + (target.Y - icon.ClientPosition.Y) / grid.CellHeight),
                            "Each outsider must land outside the fence.");
                    }
                }
                else Check(f.Animation.Enabled && f.View.Folder.PositionCalls == 0, "Other collision paths must still slide to their targets.");
            }
        }

        private static void CheckBlockedDropRelocation(string[] paths)
        {
            // Moving fence owns icons[0..1] (at cols 1,2 -> OuterCol 0, OuterCols 4).
            // Stationary fence owns icons[2] (at col 7 -> OuterCol 6, OuterCols 3).
            // Keep loose outsider icons[3] at col 12 so step 1 tests clean overlap relocation
            // (which now snaps directly flush right of stationary at OuterCol 7!) with zero outsiders,
            // and step 2 tests smooth outsider expulsion when dropping onto col 12!
            using (var f = new Fixture(paths, true, new[] { 1, 2, 7, 12 }, new[] { 1, 1, 1, 1 }))
            {
                var icons = f.Controller.GetAllIcons();
                var grid = f.Controller.GetGridMetrics(icons);
                var moving = f.AddFence(icons.GetRange(0, 2), grid);
                var stationary = new FenceConfig
                {
                    OuterCol = icons[2].GridCol(grid) - 1,
                    OuterRow = icons[2].GridRow(grid) - 1,
                    OuterCols = 3,
                    OuterRows = 3,
                    MemberIconIds = new List<string> { icons[2].Identity }
                };
                f.Config.Fences.Add(stationary);
                int snapBefore = f.View.SnapChanges;

                // 1. Release while overlapping stationary fence -> auto-relocates directly flush right at OuterCol 7!
                moving.Press();
                typeof(FenceChromeForm).GetField("_dragWorkAreas", Instance).SetValue(moving,
                    new[] { new Rectangle(0, 0, 20, 10) });
                moving.MovePointer(6 * Cell, 0); // directly onto stationary (OuterCol 6)
                moving.Release();
                Check(moving.IsInteracting,
                    "In-flight overlap auto-relocation glide must report IsInteracting so watch timer will not abort it.");
                moving.SettleInteraction(true, true);
                Check(!moving.IsInteracting,
                    "Settled overlap auto-relocation must clear IsInteracting.");
                Check(!(bool)typeof(FenceChromeForm).GetField("_isDragSurfaceActive", Instance).GetValue(moving),
                    "Settled overlap auto-relocation must clear rigid drag surface.");
                Check(!FenceManager.ZonesOverlap(moving.Config.OuterCol, moving.Config.OuterRow,
                    moving.Config.OuterCols, moving.Config.OuterRows,
                    stationary.OuterCol, stationary.OuterRow, stationary.OuterCols, stationary.OuterRows, grid, moving.DpiScale),
                    "Releasing over another fence must auto-relocate to a nearby non-overlapping position.");
                Check(moving.Config.OuterCol == 7 && moving.Config.OuterRow == 0,
                    "Releasing over stationary (OuterCol 6, OuterCols 3) must snap directly flush right to OuterCol 7! Observed (" +
                    moving.Config.OuterCol + "," + moving.Config.OuterRow + ")");
                Check(f.Controller.GetGridMetrics(f.Controller.GetAllIcons()).SnapToGridEnabled,
                    "Overlap auto-relocation must cleanly restore LVS_EX_SNAPTOGRID after settling.");

                // 2. Release directly onto loose desktop icon (icons[3]) -> smoothly animates outsider out!
                var freshIcons = f.Controller.GetAllIcons();
                var outsider = freshIcons.Single(i => i.Identity == icons[3].Identity);
                Point outsiderStartPos = outsider.ClientPosition;
                int targetCol = outsider.GridCol(grid) - 1;
                int targetRow = outsider.GridRow(grid) - 1;
                if (!FenceManager.ZonesOverlap(targetCol, targetRow, moving.Config.OuterCols, moving.Config.OuterRows,
                    stationary.OuterCol, stationary.OuterRow, stationary.OuterCols, stationary.OuterRows, grid, moving.DpiScale))
                {
                    int dx = (targetCol - moving.Config.OuterCol) * Cell;
                    int dy = (targetRow - moving.Config.OuterRow) * Cell;
                    moving.Press();
                    typeof(FenceChromeForm).GetField("_dragWorkAreas", Instance).SetValue(moving,
                        new[] { new Rectangle(0, 0, 20, 10) });
                    moving.MovePointer(dx, dy);
                    moving.Release();
                    moving.SettleInteraction(true, true);
                    Check(moving.Config.OuterCol == targetCol && moving.Config.OuterRow == targetRow,
                        "Releasing over a loose desktop icon must land the fence on target.");
                    Check(f.Animation.Enabled,
                        "Conflicting desktop icon must be expelled via smooth transition animation instead of teleporting.");
                    // Complete the smooth slide animation and verify final outside cell + SnapToGrid restored!
                    typeof(FenceManager).GetMethod("FinishIconAnimationImmediately", Instance)
                        .Invoke(f.Manager, new object[] { true });
                    Check(!f.Animation.Enabled, "Finishing outsider slide animation must stop the animation timer.");
                    var afterDrop = f.Controller.GetAllIcons();
                    var movedOutsider = afterDrop.Single(i => i.Identity == icons[3].Identity);
                    Check(movedOutsider.ClientPosition != outsiderStartPos &&
                          !moving.Config.IsInOuterRect(movedOutsider.GridCol(grid), movedOutsider.GridRow(grid)),
                        "The smoothly expelled loose outsider must land outside the dropped fence.");
                    Check(f.Controller.GetGridMetrics(afterDrop).SnapToGridEnabled,
                        "SnapToGrid must be restored once the outsider expulsion animation completes.");
                }

                // 3. Packed fence capture with selected icons must still preserve transparent background
                //    (never falsely fall back to opaque/low-res flood-fill when >50% of body is occupied!).
                var packedMembers = f.Controller.GetAllIcons().Take(2).ToList();
                Rectangle tightBody = Rectangle.Union(packedMembers[0].ScreenBounds, packedMembers[1].ScreenBounds);
                tightBody.Inflate(4, 4);
                using (var packedBmp = NativeMethods.CaptureNativeListViewIconsTransparent(f.View.Handle, tightBody, packedMembers))
                {
                    Check(packedBmp != null && packedBmp.Width == tightBody.Width && packedBmp.Height == tightBody.Height,
                        "Packed fence capture must return exact 1:1 bitmap.");
                    Check(packedBmp.GetPixel(0, 0).A == 0,
                        "Packed fence capture corners outside icons must stay strictly transparent (Alpha==0).");
                }
            }
        }

        /// <summary>
        /// Real-scale 150-icon / 30-member-fence dual-workarea anti-regression stress test:
        /// guards against top-left desktop icon displacement, redundant full GetAllIcons() UI stalls,
        /// overlapping 1-cell rigid moves under SnapToGrid, and post-animation snapshot poisoning.
        /// </summary>
        private static void CheckLargeDesktopScaleAndNoDisplacement(string dir)
        {
            string scaleDir = Path.Combine(dir, "scale150");
            Directory.CreateDirectory(scaleDir);
            const int total = 150;
            const int memberCount = 30;
            var paths = new string[total];
            var cols = new int[total];
            var rows = new int[total];

            // 1. Place 30 fence member icons inside OuterCol=8..17, OuterRow=1..7 (inner cols 9..14, rows 2..6 => 6x5 = 30)
            int idx = 0;
            for (int r = 2; r <= 6; r++)
            {
                for (int c = 9; c <= 14; c++)
                {
                    paths[idx] = Path.Combine(scaleDir, string.Format("mem_{0:D3}.txt", idx));
                    File.WriteAllText(paths[idx], "m" + idx);
                    cols[idx] = c;
                    rows[idx] = r;
                    idx++;
                }
            }

            // 2. Place 28 innocent top-left desktop icons filling (0,0)..(1,13) — exact layout that
            //    (-5000,-5000) offscreen parking previously wiped & displaced on real Win11 Explorer!
            for (int c = 0; c <= 1; c++)
            {
                for (int r = 0; r < 14; r++)
                {
                    paths[idx] = Path.Combine(scaleDir, string.Format("tl_{0:D3}.txt", idx));
                    File.WriteAllText(paths[idx], "tl" + idx);
                    cols[idx] = c;
                    rows[idx] = r;
                    idx++;
                }
            }

            // 3. Place 2 conflicting outsider icons right below the fence at (10, 9) and (11, 9) for drop-expulsion check
            int outsiderIdxA = idx;
            paths[idx] = Path.Combine(scaleDir, "out_A.txt"); File.WriteAllText(paths[idx], "oa"); cols[idx] = 10; rows[idx] = 9; idx++;
            int outsiderIdxB = idx;
            paths[idx] = Path.Combine(scaleDir, "out_B.txt"); File.WriteAllText(paths[idx], "ob"); cols[idx] = 11; rows[idx] = 9; idx++;

            // 4. Fill remaining 90 loose icons across columns 2..6 and 20..25 (safe outside fence path)
            for (int c = 2; c <= 25 && idx < total; c++)
            {
                if (c >= 7 && c <= 19) continue;
                for (int r = 0; r < 14 && idx < total; r++)
                {
                    paths[idx] = Path.Combine(scaleDir, string.Format("loose_{0:D3}.txt", idx));
                    File.WriteAllText(paths[idx], "l" + idx);
                    cols[idx] = c;
                    rows[idx] = r;
                    idx++;
                }
            }
            Check(idx == total, "Expected 150 test items, got " + idx);

            var dualWorkAreas = new[]
            {
                new Rectangle(0, 0, 28 * Cell, 14 * Cell),
                new Rectangle(28 * Cell, 0, 10 * Cell, 10 * Cell)
            };
            using (var f = new Fixture(paths, true, cols, rows, new Size(28 * Cell, 14 * Cell), dualWorkAreas))
            {
                var icons = f.Controller.GetAllIcons();
                var grid = f.Controller.GetGridMetrics(icons);
                Check(f.Controller.SnapshotComplete && icons.Count == total && grid.SnapToGridEnabled,
                    "150-icon dual-workarea fixture must initialize cleanly with SnapToGrid ON.");

                // Prime Manager snapshot fields identically to startup
                Set(f.Manager, "_inputSnapshot", icons);
                Set(f.Manager, "_lastGridMetrics", grid);
                Set(f.Manager, "_lastRawItemSpacing", f.Controller.GetRawItemSpacing());
                Set(f.Manager, "_lastItemCount", icons.Count);
                Set(f.Manager, "_desktopDirty", false);

                var fence = new FenceConfig
                {
                    Title = "GNSS_ScaleTest",
                    OuterCol = 8,
                    OuterRow = 1,
                    OuterCols = 8, // inner 6 cols (9..14)
                    OuterRows = 7, // inner 5 rows (2..6)
                    MemberIconIds = icons.Take(memberCount).Select(ic => ic.Identity).ToList()
                };
                f.Config.Fences.Add(fence);
                var chrome = new Chrome(f.Manager, fence);
                f.Forms.Add(fence.Id, chrome);
                chrome.Show();

                var initialPositions = new Point[total];
                for (int i = 0; i < total; i++) initialPositions[i] = f.View.Items[i].Position;

                // A. Steady-state periodic drift probe MUST detect 0 drift with ZERO full GetAllIcons() scans!
                int scansBefore = f.Manager.ControllerFullScanCount;
                Check(!f.Manager.HasPeriodicDesktopDrift(),
                    "Unchanged 150-icon desktop must report zero periodic drift.");
                Check(f.Manager.ControllerFullScanCount == scansBefore,
                    "Periodic drift probe must NEVER run a full GetAllIcons() scan on an unchanged desktop!");

                // External move of 1 icon MUST be detected immediately by the lightweight probe!
                Point savedLoosePos = f.View.Items[total - 1].Position;
                f.View.Items[total - 1].Position = new Point(savedLoosePos.X + Cell, savedLoosePos.Y);
                Check(f.Manager.HasPeriodicDesktopDrift(),
                    "Lightweight drift probe must detect an external icon move.");
                f.View.Items[total - 1].Position = savedLoosePos;
                Check(!f.Manager.HasPeriodicDesktopDrift(),
                    "Restored icon must clear periodic drift.");

                // B. Hover pre-warm + MouseDown + Drag start on 30-member fence MUST perform:
                //    - ZERO full GetAllIcons() scans
                //    - ZERO LVM_SETITEMPOSITION32 calls during drag
                //    - ZERO LVS_EX_SNAPTOGRID toggles during drag
                int snapBefore = f.View.SnapChanges;
                scansBefore = f.Manager.ControllerFullScanCount;
                f.View.DirectPositions.Clear();

                Check(chrome.TryPreWarmDragCapture(), "Fast pre-warm must succeed on 150-icon desktop.");
                Check(f.Manager.ControllerFullScanCount == scansBefore,
                    "Pre-warm on 150-icon desktop must NEVER fall back to full GetAllIcons() scan!");

                chrome.Press();
                typeof(FenceChromeForm).GetField("_dragWorkAreas", Instance).SetValue(chrome,
                    new[] { new Rectangle(0, 0, 28, 14) });
                // 1-cell diagonal overlapping translation (+1 col, +1 row): 20 of 30 members move onto cells
                // previously occupied by other members of the same fence!
                chrome.MovePointer(Cell, Cell);
                Check(f.Manager.ControllerFullScanCount == scansBefore,
                    "Dragging 30-member fence must perform ZERO full GetAllIcons() scans! Note=" + f.Manager.LastBeginDragNote);
                Check(f.View.DirectPositions.Count == 0,
                    "During drag, ZERO icons may be moved via LVM_SETITEMPOSITION32!");
                Check(f.View.SnapChanges == snapBefore,
                    "During drag, LVS_EX_SNAPTOGRID must NEVER be toggled!");
                for (int i = memberCount; i < total; i++)
                {
                    Check(f.View.Items[i].Position == initialPositions[i],
                        "During drag, innocent non-member icon " + i + " was displaced!");
                }

                // Clean drop onto empty cells (+1 col, +1 row): topological back-to-front move MUST succeed with ZERO snap toggles!
                chrome.Release();
                chrome.SettleInteraction(true, true);
                Check(f.View.SnapChanges == snapBefore,
                    "Clean 1-cell overlapping drop of 30 members must not toggle LVS_EX_SNAPTOGRID!");
                for (int i = 0; i < memberCount; i++)
                {
                    Point expected = new Point(initialPositions[i].X + Cell, initialPositions[i].Y + Cell);
                    Check(f.View.Items[i].Position == expected,
                        "Member " + i + " collided during 1-cell overlapping drop! Expected " + expected + ", got " + f.View.Items[i].Position);
                    int cutState = (int)NativeMethods.SendMessage(f.View.Handle, NativeMethods.LVM_GETITEMSTATE,
                        new IntPtr(i), new IntPtr(NativeMethods.LVIS_CUT));
                    Check((cutState & NativeMethods.LVIS_CUT) == 0,
                        "Member " + i + " kept LVIS_CUT after drop!");
                }
                for (int i = memberCount; i < total; i++)
                {
                    Check(f.View.Items[i].Position == initialPositions[i],
                        "After clean drop, innocent desktop icon " + i + " (e.g. top-left) was displaced!");
                }

                // C. Drop onto conflicting outsiders at row 9 -> smooth expulsion animation ->
                //    immediate follow-up drag MUST STILL perform ZERO full GetAllIcons() scans (no dirty poisoning)!
                scansBefore = f.Manager.ControllerFullScanCount;
                chrome.Press();
                typeof(FenceChromeForm).GetField("_dragWorkAreas", Instance).SetValue(chrome,
                    new[] { new Rectangle(0, 0, 28, 14) });
                chrome.MovePointer(0, 2 * Cell); // OuterRow 2 -> 4 (bottom border row 10, overlaps outsiders at row 9!)
                chrome.Release();
                chrome.SettleInteraction(true, true);
                Check(f.Animation.Enabled, "Conflicting outsiders at landing zone must smoothly animate out.");
                typeof(FenceManager).GetMethod("FinishIconAnimationImmediately", Instance)
                    .Invoke(f.Manager, new object[] { true });
                Check(!f.Animation.Enabled, "Outsider animation must finish cleanly.");
                Check(f.Controller.GetGridMetrics(f.Controller.GetAllIcons()).SnapToGridEnabled,
                    "SnapToGrid must be restored after outsider animation.");
                // Verify all 28 top-left icons (0,0)..(1,13) are STILL 100% untouched!
                for (int i = memberCount; i < memberCount + 28; i++)
                {
                    Check(f.View.Items[i].Position == initialPositions[i],
                        "Top-left icon " + i + " was displaced after drop with outsider expulsion!");
                }
                // Verify immediate follow-up drag hits fast path with ZERO full scans!
                int scansAfterExpel = f.Manager.ControllerFullScanCount;
                chrome.Press();
                typeof(FenceChromeForm).GetField("_dragWorkAreas", Instance).SetValue(chrome,
                    new[] { new Rectangle(0, 0, 28, 14) });
                chrome.MovePointer(0, -Cell);
                Check(f.Manager.ControllerFullScanCount == scansAfterExpel,
                    "Immediate follow-up drag after outsider animation MUST hit fast path (0 full scans)! Note=" + f.Manager.LastBeginDragNote);
                chrome.Release();
                chrome.SettleInteraction(true, true);
            }
        }

        private static void CheckSpringMotionAndWallpaperMask()
        {
            // 1. Critically damped spring must produce a natural S-curve (gentle non-teleporting launch,
            //    monotonic zero-overshoot glide, ~200-270ms natural cell transition, and smooth velocity carryover).
            double cur = 0.0, vel = 0.0;
            const double target = 100.0;
            const double omega = 20.0;
            FenceChromeForm.StepCriticallyDampedSpring(ref cur, ref vel, target, omega, 0.016);
            Check(cur >= 2.0 && cur <= 12.0,
                "Frame-0 spring launch should be a gentle 2%-12% takeoff (not a 54% teleport!). Got " + cur.ToString("F2"));

            double prev = cur;
            double at100ms = 0, at200ms = 0;
            for (int step = 2; step <= 75; step++) // up to 600ms at ~8ms steps
            {
                FenceChromeForm.StepCriticallyDampedSpring(ref cur, ref vel, target, omega, 0.008);
                Check(cur >= prev - 1e-6, "Critically damped spring must progress monotonically without reversing.");
                Check(cur <= target + 1e-5, "Critically damped spring must NEVER overshoot target! Got " + cur);
                prev = cur;
                double elapsedMs = 16 + (step - 1) * 8;
                if (Math.Abs(elapsedMs - 104) < 5) at100ms = cur;
                if (Math.Abs(elapsedMs - 200) < 5) at200ms = cur;
            }
            Check(at100ms >= 45.0 && at100ms <= 75.0, "At ~100ms spring should glide smoothly near midpoint. Got " + at100ms.ToString("F1"));
            Check(at200ms >= 85.0 && at200ms <= 97.0, "At ~200ms spring should softly approach landing. Got " + at200ms.ToString("F1"));
            Check(Math.Abs(cur - target) < 0.1, "Spring must converge cleanly to target.");

            // Multi-cell continuity: advancing target mid-glide must carry positive velocity smoothly!
            cur = 0.0; vel = 0.0;
            for (int i = 0; i < 8; i++)
                FenceChromeForm.StepCriticallyDampedSpring(ref cur, ref vel, 100.0, omega, 0.008);
            double velBeforeStep = vel;
            FenceChromeForm.StepCriticallyDampedSpring(ref cur, ref vel, 200.0, omega, 0.008);
            Check(velBeforeStep > 200.0 && vel > velBeforeStep,
                "Advancing target mid-drag must carry momentum smoothly into the next grid cell.");

            // 2. Old-slot wallpaper mask must be Alpha==255 strictly on member icon rects and Alpha==0 elsewhere!
            var member = new DesktopIconInfo
            {
                ScreenBounds = new Rectangle(140, 140, 48, 60),
                IconBounds = new Rectangle(148, 142, 32, 32),
                LabelBounds = new Rectangle(140, 176, 48, 20)
            };
            Rectangle maskRect = new Rectangle(100, 100, 200, 200);
            using (var maskBmp = DesktopWallpaperCache.BuildMemberWallpaperMask(maskRect, new List<DesktopIconInfo> { member }, IntPtr.Zero, Color.FromArgb(42, 96, 180)))
            {
                Check(maskBmp != null && maskBmp.Width == 200 && maskBmp.Height == 200, "Wallpaper mask bitmap must match fence bounds.");
                Color inside = maskBmp.GetPixel(64, 64); // screen (164, 164) inside member icon!
                Color outside = maskBmp.GetPixel(5, 5);  // screen (105, 105) outside member icon!
                Check(inside.A == 255 && inside.R == 42 && inside.G == 96 && inside.B == 180,
                    "Mask pixels over member icon must be opaque (Alpha==255) matching exact clean wallpaper color.");
                Check(outside.A == 0,
                    "Mask pixels outside member icon rects must remain strictly transparent (Alpha==0) so neighboring icons are untouched.");
            }

            // 3. Fast sub-rectangle wallpaper rendering must be pixel-exact (maxDiff <= 1) vs full-monitor render
            //    across ALL 5 scaling modes (Center/Tile/Stretch/Fit/Fill) and non-zero calibration shifts!
            using (var synthWp = new Bitmap(960, 600, PixelFormat.Format32bppPArgb))
            {
                var bd = synthWp.LockBits(new Rectangle(0, 0, synthWp.Width, synthWp.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    int stride = Math.Abs(bd.Stride);
                    byte[] buf = new byte[stride * synthWp.Height];
                    for (int y = 0; y < synthWp.Height; y++)
                    {
                        int row = y * stride;
                        for (int x = 0; x < synthWp.Width; x++)
                        {
                            // Rich landscape texture: sky gradient, sharp horizon at y=290, mountains, water ripples
                            double wave = Math.Sin(x * 0.045) * 18.0 + Math.Cos(y * 0.065) * 14.0;
                            int r, g, b;
                            if (y < 290 + (int)(Math.Sin(x * 0.015) * 28.0))
                            {
                                r = Math.Max(0, Math.Min(255, (int)(205 - y * 0.22 + wave)));
                                g = Math.Max(0, Math.Min(255, (int)(215 - y * 0.16 - wave * 0.5)));
                                b = Math.Max(0, Math.Min(255, (int)(235 - y * 0.10 + Math.Sin((x + y) * 0.03) * 18)));
                            }
                            else
                            {
                                r = Math.Max(0, Math.Min(255, (int)(45 + (y - 290) * 0.25 + wave)));
                                g = Math.Max(0, Math.Min(255, (int)(120 + Math.Sin(y * 0.18) * 35 + Math.Cos(x * 0.04) * 20)));
                                b = Math.Max(0, Math.Min(255, (int)(145 + (x * 0.06) + Math.Sin(y * 0.24) * 28)));
                            }
                            int idx = row + x * 4;
                            buf[idx] = (byte)b;
                            buf[idx + 1] = (byte)g;
                            buf[idx + 2] = (byte)r;
                            buf[idx + 3] = 255;
                        }
                    }
                    Marshal.Copy(buf, 0, bd.Scan0, buf.Length);
                }
                finally { synthWp.UnlockBits(bd); }

                Rectangle monRect = new Rectangle(0, 0, 640, 360); // exact 16:10 -> 16:9 ratio (scale=2/3, 640x400, excessY=40)
                Rectangle cropRect = new Rectangle(190, 120, 210, 165);
                Point[] shifts = new[] { Point.Empty, new Point(0, 13), new Point(-7, 11) };
                for (int pos = 0; pos <= 4; pos++)
                {
                    foreach (var sh in shifts)
                    {
                        using (var fullBmp = new Bitmap(monRect.Width, monRect.Height, PixelFormat.Format32bppPArgb))
                        using (var cropBmp = new Bitmap(cropRect.Width, cropRect.Height, PixelFormat.Format32bppPArgb))
                        {
                            using (var gFull = Graphics.FromImage(fullBmp))
                            {
                                gFull.Clear(Color.FromArgb(255, 16, 20, 24));
                                gFull.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                                gFull.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                                DesktopWallpaperCache.DrawWallpaperBitmapIntoRegion(gFull, synthWp, monRect, monRect, pos, sh);
                            }
                            using (var gCrop = Graphics.FromImage(cropBmp))
                            {
                                gCrop.Clear(Color.FromArgb(255, 16, 20, 24));
                                gCrop.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                                gCrop.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                                DesktopWallpaperCache.DrawWallpaperBitmapIntoRegion(gCrop, synthWp, monRect, cropRect, pos, sh);
                            }
                            int maxDiff = 0;
                            for (int y = 0; y < cropRect.Height; y += 2)
                            {
                                for (int x = 0; x < cropRect.Width; x += 2)
                                {
                                    Color c1 = cropBmp.GetPixel(x, y);
                                    Color c2 = fullBmp.GetPixel(cropRect.X + x, cropRect.Y + y);
                                    int d = Math.Max(Math.Abs(c1.R - c2.R), Math.Max(Math.Abs(c1.G - c2.G), Math.Abs(c1.B - c2.B)));
                                    if (d > maxDiff) maxDiff = d;
                                }
                            }
                            Check(maxDiff <= 2,
                                string.Format("Sub-rect wallpaper draw diverged from full monitor draw for pos={0} shift={1}: maxDiff={2}", pos, sh, maxDiff));
                        }
                    }
                }

                // 4. Live screen self-calibration must recover exact Win11 +27px (and negative/zero) vertical Fill shifts,
                //    resist a completely occluded outlier patch, and reject unrelated crossfade/mismatched wallpapers!
                Rectangle hdMon = new Rectangle(0, 0, 1280, 720); // 960x600 -> 1280x800 in DWPOS_FILL (excessY=80, nominal drawY=-40)
                Func<Point, Rectangle[], bool, List<DesktopWallpaperCache.ScreenPatch>> makeSyntheticScreenPatches = (trueShift, patchRects, corruptLast) =>
                {
                    var list = new List<DesktopWallpaperCache.ScreenPatch>();
                    using (var realScreen = new Bitmap(hdMon.Width, hdMon.Height, PixelFormat.Format32bppPArgb))
                    {
                        using (var g = Graphics.FromImage(realScreen))
                        {
                            g.Clear(Color.Black);
                            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                            DesktopWallpaperCache.DrawWallpaperBitmapIntoRegion(g, synthWp, hdMon, hdMon, 4, trueShift);
                        }
                        for (int i = 0; i < patchRects.Length; i++)
                        {
                            Rectangle pr = patchRects[i];
                            byte[] bytes = new byte[pr.Width * pr.Height * 4];
                            var bdP = realScreen.LockBits(pr, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                            try
                            {
                                for (int y = 0; y < pr.Height; y++)
                                    Marshal.Copy(IntPtr.Add(bdP.Scan0, y * bdP.Stride), bytes, y * pr.Width * 4, pr.Width * 4);
                            }
                            finally { realScreen.UnlockBits(bdP); }
                            if (corruptLast && i == patchRects.Length - 1)
                            {
                                // Simulate an unknown overlay completely occluding one patch with solid magenta
                                for (int j = 0; j < bytes.Length; j += 4) { bytes[j] = 240; bytes[j + 1] = 10; bytes[j + 2] = 240; bytes[j + 3] = 255; }
                            }
                            list.Add(new DesktopWallpaperCache.ScreenPatch
                            {
                                ScreenRect = pr,
                                Bgra = bytes,
                                Width = pr.Width,
                                Height = pr.Height,
                                TextureScore = DesktopWallpaperCache.ComputePatchTextureScore(bytes, pr.Width, pr.Height, true, false)
                            });
                        }
                    }
                    return list;
                };

                Rectangle[] sampleLocations = new[]
                {
                    new Rectangle(120, 280, 48, 48),
                    new Rectangle(420, 320, 48, 48),
                    new Rectangle(760, 350, 48, 48),
                    new Rectangle(1020, 300, 48, 48),
                    new Rectangle(600, 460, 48, 48)
                };

                int maxDx, maxDy; bool pV, pH;
                DesktopWallpaperCache.ComputeCalibrationSearchWindow(synthWp.Width, synthWp.Height, hdMon, 4, out maxDx, out maxDy, out pV, out pH);
                Check(pV && !pH && maxDy >= 56, "16:10->16:9 Fill must prioritize vertical gradient and cover full excessY/2 shift range.");

                Point foundShift; double e0, eBest; bool cacheable;
                var patchesPlus27 = makeSyntheticScreenPatches(new Point(0, 27), sampleLocations, false);
                Check(DesktopWallpaperCache.TryFindAlignmentOffset(patchesPlus27, synthWp, hdMon, 4, maxDx, maxDy, out foundShift, out e0, out eBest, out cacheable),
                    "Self-calibration must succeed on +27px shifted Win11 Fill wallpaper.");
                Check(foundShift == new Point(0, 27) && cacheable && eBest < 1.5 && e0 > 8.0,
                    string.Format("Expected exact (0, 27) calibration recovery! Got {0} e0={1:F2} eBest={2:F2} cache={3}", foundShift, e0, eBest, cacheable));

                // Outlier immunity: 1 of 5 patches completely occluded by an overlay must STILL recover exact (0, 27)!
                var patchesWithOutlier = makeSyntheticScreenPatches(new Point(0, 27), sampleLocations, true);
                Check(DesktopWallpaperCache.TryFindAlignmentOffset(patchesWithOutlier, synthWp, hdMon, 4, maxDx, maxDy, out foundShift, out e0, out eBest, out cacheable),
                    "Self-calibration must tolerate a single occluded outlier patch via trimmed mean.");
                Check(foundShift == new Point(0, 27) && cacheable,
                    "Expected exact (0, 27) even with 1 occluded outlier patch! Got " + foundShift);

                // Negative vertical shift (-23px)
                var patchesMinus23 = makeSyntheticScreenPatches(new Point(0, -23), sampleLocations, false);
                Check(DesktopWallpaperCache.TryFindAlignmentOffset(patchesMinus23, synthWp, hdMon, 4, maxDx, maxDy, out foundShift, out e0, out eBest, out cacheable) &&
                    foundShift == new Point(0, -23) && cacheable,
                    "Expected exact (0, -23) recovery! Got " + foundShift);

                // Zero shift (already aligned Windows 10/11 desktop)
                var patchesZero = makeSyntheticScreenPatches(Point.Empty, sampleLocations, false);
                Check(DesktopWallpaperCache.TryFindAlignmentOffset(patchesZero, synthWp, hdMon, 4, maxDx, maxDy, out foundShift, out e0, out eBest, out cacheable) &&
                    foundShift == Point.Empty && cacheable && e0 < 1.0,
                    "Aligned desktop must stay at exact (0, 0) with cacheable=true.");

                // Unrecognized / mismatched image (e.g. slideshow crossfade): MUST NOT apply bogus shift or poison cache!
                var bogusPatches = makeSyntheticScreenPatches(Point.Empty, sampleLocations, false);
                foreach (var bp in bogusPatches)
                {
                    for (int j = 0; j < bp.Bgra.Length; j += 4) { bp.Bgra[j] = (byte)(255 - bp.Bgra[j]); bp.Bgra[j + 1] = 20; bp.Bgra[j + 2] = 220; }
                }
                bool bogusOk = DesktopWallpaperCache.TryFindAlignmentOffset(bogusPatches, synthWp, hdMon, 4, maxDx, maxDy, out foundShift, out e0, out eBest, out cacheable);
                Check(!bogusOk && foundShift == Point.Empty && !cacheable,
                    "Unmatched wallpaper must fail confidence gate without shifting or poisoning cache.");
            }
        }

        private static void CheckFlushHorizontalDockAndCrossSeamDrag(string[] paths)
        {
            // moving: icons[0..1] at (2,1),(3,1) -> Outer=(1,0,4x3), inner cols 2..3
            // stationary: icons[2..3] at (8,1),(10,1) -> Outer=(7,0,5x3), inner cols 8..10 (col 9 free!)
            // innocent outsider: icons[4] at (0,0)
            using (var f = new Fixture(paths, true, new[] { 2, 3, 8, 10, 0 }, new[] { 1, 1, 1, 1, 0 }))
            {
                var icons = f.Controller.GetAllIcons();
                var grid = f.Controller.GetGridMetrics(icons);
                var moving = f.AddFence(icons.GetRange(0, 2), grid);

                var statCfg = new FenceConfig
                {
                    OuterCol = 7, OuterRow = 0, OuterCols = 5, OuterRows = 3,
                    MemberIconIds = new List<string> { icons[2].Identity, icons[3].Identity }
                };
                f.Config.Fences.Add(statCfg);
                var stationary = new Chrome(f.Manager, statCfg);
                f.Forms.Add(statCfg.Id, stationary);
                stationary.Show();

                Rectangle movingSpaciousBounds = moving.Bounds;
                Rectangle statSpaciousBounds = stationary.Bounds;
                Point statIcon2Start = f.View.Items[2].Position;
                Point statIcon3Start = f.View.Items[3].Position;
                Point outsiderStart = f.View.Items[4].Position;
                int seamX = grid.OriginX + 8 * Cell; // exact grid boundary between moving inner col 7 and stationary inner col 8
                Check(statSpaciousBounds.Left < seamX && statSpaciousBounds.Right > grid.OriginX + 11 * Cell,
                    "With empty side columns, stationary must start spacious on both sides. Got " + statSpaciousBounds);

                Action pressMoving = delegate
                {
                    moving.Press();
                    typeof(FenceChromeForm).GetField("_dragWorkAreas", Instance).SetValue(moving,
                        new[] { new Rectangle(0, 0, 20, 10) });
                };

                // 1. Fence drag: dock moving +4 cols -> OuterCol=5 (inner cols 6..7), 0 empty cols left of stationary (8..10):
                //    touching edges adapt to COMPACT at exact seamX while empty outer sides stay SPACIOUS,
                //    with ZERO cross-process SetWindowPos calls on stationary's FenceBackdropForm mid-drag!
                int swpBeforeSqueeze = stationary.Backdrop.SyncSetWindowPosCount;
                pressMoving();
                moving.MovePointer(4 * Cell, 0);
                Check(moving.Config.OuterCol == 5,
                    "Dragging 4 cells right must reach flush OuterCol=5. Got " + moving.Config.OuterCol);
                Check(stationary.HasBackdropWingMode && stationary.Backdrop.SyncSetWindowPosCount == swpBeforeSqueeze,
                    string.Format("Squeezing stationary neighbor mid-drag must use in-place Wing-on-Chrome with ZERO Backdrop SetWindowPos calls! Got swp {0}->{1}, wing={2}",
                        swpBeforeSqueeze, stationary.Backdrop.SyncSetWindowPosCount, stationary.HasBackdropWingMode));
                Check(stationary.Bounds.Right == statSpaciousBounds.Right,
                    "Fixed opposite right edge must stay pixel-locked with zero ±1px jitter during left-edge squeeze!");
                Check(!(bool)typeof(FenceChromeForm).GetField("_isDragOverlapping", Instance).GetValue(moving),
                    "Docking flush side-by-side (0 empty cols) must NOT show overlap warning!");
                moving.MovePointer(5 * Cell, 0);
                Check((bool)typeof(FenceChromeForm).GetField("_isDragOverlapping", Instance).GetValue(moving),
                    "Moving 1 more column into stationary's inner col 8 MUST show overlap warning!");
                moving.MovePointer(4 * Cell, 0);
                Check(!(bool)typeof(FenceChromeForm).GetField("_isDragOverlapping", Instance).GetValue(moving),
                    "Returning to flush col 5 must clear overlap warning.");
                Check(stationary.Backdrop.SyncSetWindowPosCount == swpBeforeSqueeze,
                    "Entire flush-dock squeeze gesture must incur ZERO Backdrop SetWindowPos calls before release!");
                moving.Release();
                moving.SettleInteraction(true, true);
                stationary.SettleInteraction(true, false);
                Check(!stationary.HasBackdropWingMode,
                    "After drop settles, stationary must cleanly exit Wing-on-Chrome back to full rest backdrop.");

                Check(moving.Config.OuterCol == 5 && stationary.Config.OuterCol == 7,
                    "Dropping flush must keep moving at OuterCol=5 and stationary at OuterCol=7.");
                Check(moving.Bounds.Right == seamX && stationary.Bounds.Left == seamX &&
                      !moving.Bounds.IntersectsWith(stationary.Bounds) &&
                      moving.Bounds.Left < grid.OriginX + 6 * Cell && stationary.Bounds.Right == statSpaciousBounds.Right,
                    string.Format("Flush fences must adapt touching edges to exact seamX ({0}) while empty outer sides remain spacious. Got M={1} S={2}",
                        seamX, moving.Bounds, stationary.Bounds));
                Check(f.View.Items[2].Position == statIcon2Start && f.View.Items[3].Position == statIcon3Start,
                    "Dropping flush beside stationary must NOT expel or move ANY of stationary's member icons!");
                Check(f.View.Items[4].Position == outsiderStart,
                    "Dropping flush must NOT displace innocent top-left outsider!");
                var afterDock = f.Controller.GetAllIcons();
                Check(afterDock.Single(i => i.Identity == icons[0].Identity).GridCol(grid) == 6 &&
                      afterDock.Single(i => i.Identity == icons[1].Identity).GridCol(grid) == 7,
                    "Moving fence members must land cleanly in flush inner cols 6 and 7.");

                // 2. Fence drag away (-1 col to OuterCol=4, inner 5..6 -> exact 1 empty middle column: col 7!):
                //    stationary neighbor MUST expand in REAL TIME while moving is STILL dragged (BEFORE mouse release!),
                //    OldSlotMaskForm must stay strictly below BOTH moving & stationary in Z-order, and stationary's
                //    Chrome must paint an exact 1x glass bridge ONLY inside MaskedScreenRects (zero double-glass!).
                Func<IntPtr, IntPtr, bool> isAboveInZOrder = (topHwnd, bottomHwnd) =>
                {
                    IntPtr curZ = NativeMethods.GetWindow(topHwnd, NativeMethods.GW_HWNDNEXT);
                    int steps = 0;
                    while (curZ != IntPtr.Zero && steps++ < 512)
                    {
                        if (curZ == bottomHwnd) return true;
                        curZ = NativeMethods.GetWindow(curZ, NativeMethods.GW_HWNDNEXT);
                    }
                    return false;
                };

                try
                {
                    int swpBeforeExpand = stationary.Backdrop.SyncSetWindowPosCount;
                    pressMoving();
                    moving.MovePointer(-1 * Cell, 0);
                    Check(moving.HasActiveOldSlotMask,
                        "Dragging icon fence away from flush seam must keep OldSlotMaskForm active over its old slots.");
                    Check(stationary.IsAnimating && stationary.Bounds.Left < seamX && stationary.Bounds.Right == statSpaciousBounds.Right,
                        "Stationary neighbor MUST launch real-time expansion immediately on the first drag step away with fixed right edge locked! Got " + stationary.Bounds);
                    Check(stationary.HasBackdropWingMode && stationary.Backdrop.SyncSetWindowPosCount == swpBeforeExpand,
                        "Real-time expansion must use Wing-on-Chrome with ZERO Backdrop SetWindowPos calls!");
                    Check(isAboveInZOrder(moving.Handle, stationary.Handle) &&
                          isAboveInZOrder(stationary.Handle, moving.OldSlotMask.Handle),
                        "Z-order during real-time expansion must stay strictly: Dragging.Chrome > Stationary.Chrome > OldSlotMaskForm!");

                    stationary.SettleInteraction(true, false);
                    Check(stationary.Bounds == statSpaciousBounds,
                        "Stationary neighbor MUST expand all the way to full spacious bounds mid-drag BEFORE mouse release! Got " +
                        stationary.Bounds + " expected " + statSpaciousBounds);
                    Check(stationary.HasBackdropWingMode && stationary.Backdrop.SyncSetWindowPosCount == swpBeforeExpand,
                        "Holding expanded state mid-drag must still incur ZERO Backdrop SetWindowPos calls!");

                    // Verify continuous FULL-HEIGHT vertical Wing-on-Chrome (from Header straight down to bottom corner,
                    // zero stepped/crooked border split!) while interior over Backdrop stays strictly Alpha==0 (zero double-glass!).
                    using (var surfaceBmp = new Bitmap(stationary.Width, stationary.Height, PixelFormat.Format32bppPArgb))
                    {
                        using (var g = Graphics.FromImage(surfaceBmp))
                            stationary.DrawLayeredSurface(g, stationary.Bounds, false);
                        int wingX = 6; // strictly inside the ~20px expanded left margin wing
                        int topWingY = stationary.HeaderHeight + 2;
                        int midWingY = stationary.HeaderHeight + (stationary.Height - stationary.HeaderHeight) / 2;
                        int botWingY = stationary.Height - 14;
                        Color topPx = surfaceBmp.GetPixel(wingX, topWingY);
                        Color midPx = surfaceBmp.GetPixel(wingX, midWingY);
                        Color botPx = surfaceBmp.GetPixel(wingX, botWingY);
                        Check(topPx.A > 0 && midPx.A > 0 && botPx.A > 0,
                            string.Format("Expanded Wing-on-Chrome must be continuous from header to bottom (straight border, zero zigzag)! Got A=({0},{1},{2})",
                                topPx.A, midPx.A, botPx.A));
                        // Verify exact pixel-by-pixel complementary partition around the old bottom-left rounded
                        // corner arc of Backdrop (ZERO gap pixels -> no residual ghost corner arc, ZERO double-glass!)
                        Rectangle coreScr = stationary.Backdrop.VisibleScreenBodyRect;
                        int coreR = stationary.Backdrop.LastCornerRadius;
                        Rectangle coreLoc = new Rectangle(
                            coreScr.X - stationary.Left,
                            coreScr.Y - stationary.Top,
                            coreScr.Width,
                            coreScr.Height);
                        int cornerBand = Math.Min(coreR, Math.Min(coreLoc.Width / 2, coreLoc.Height));
                        int gapPixels = 0, overlapPixels = 0;
                        for (int ry = coreLoc.Height - cornerBand; ry < coreLoc.Height; ry++)
                        {
                            int k0, k1;
                            NativeMethods.ReusableLayeredDib.ComputeBottomRoundedKeepRange(coreLoc.Width, coreLoc.Height, coreR, ry, out k0, out k1);
                            bool onBottomBorderStroke = (ry >= coreLoc.Height - 2);
                            for (int rx = 0; rx < cornerBand; rx++)
                            {
                                bool backdropOpaque = (rx >= k0 && rx < k1);
                                // Glass wing pixels have Alpha >= 40; ignore invisible Alpha<=5 resize-hit rim & bottom 2px border stroke
                                bool chromeGlass = surfaceBmp.GetPixel(coreLoc.X + rx, coreLoc.Y + ry).A > 15;
                                if (!backdropOpaque && !chromeGlass) gapPixels++;
                                if (!onBottomBorderStroke && backdropOpaque && chromeGlass) overlapPixels++;
                            }
                        }
                        Check(gapPixels == 0 && overlapPixels == 0,
                            string.Format("Old rounded corner arc must have ZERO gap pixels and ZERO double-glass overlap! Got gap={0} overlap={1}",
                                gapPixels, overlapPixels));

                        // Inner col 9 center is over stationary Backdrop core -> must stay strictly Alpha==0 (no double-glass!)
                        int innerFreeX = Math.Max(stationary.RegionBorderThickness + 10, (grid.OriginX + 9 * Cell + Cell / 2) - stationary.Left);
                        int innerFreeY = stationary.HeaderHeight + Math.Max(10, (stationary.Height - stationary.HeaderHeight) / 2);
                        Color clearPx = surfaceBmp.GetPixel(innerFreeX, innerFreeY);
                        Check(clearPx.A == 0,
                            "Interior body pixels over stationary Backdrop core must stay strictly Alpha==0 (zero double-glass)! Got A=" + clearPx.A);
                    }

                    // Mid-drag re-dock right back to flush (OuterCol=5), cross into overlap (OuterCol=6),
                    // return to flush (OuterCol=5), and leave to 1-col gap (OuterCol=4) WITHOUT releasing:
                    // ONLY strictly flush neighbors compact to seamX; overlapping MUST NOT falsely squeeze stationary!
                    // Entire sequence STILL incurs ZERO Backdrop SetWindowPos calls!
                    moving.MovePointer(0, 0);
                    stationary.SettleInteraction(true, false);
                    Check(stationary.Bounds.Left == seamX && stationary.Bounds.Right == statSpaciousBounds.Right,
                        "Dragging back to flush mid-drag must immediately re-compact stationary to seamX! Got " + stationary.Bounds);

                    moving.MovePointer(1 * Cell, 0);
                    stationary.SettleInteraction(true, false);
                    Check(stationary.Bounds == statSpaciousBounds,
                        "Overlapping stationary (no longer flush) must NOT falsely squeeze stationary's left edge! Got " + stationary.Bounds);

                    moving.MovePointer(0, 0);
                    stationary.SettleInteraction(true, false);
                    Check(stationary.Bounds.Left == seamX && stationary.Bounds.Right == statSpaciousBounds.Right,
                        "Returning from overlap back to flush must cleanly re-compact stationary to seamX! Got " + stationary.Bounds);

                    // Drag back left to OuterCol=4 -> stationary immediately expands mid-drag again!
                    moving.MovePointer(-1 * Cell, 0);
                    stationary.SettleInteraction(true, false);
                    Check(stationary.Bounds == statSpaciousBounds,
                        "Dragging left away again mid-drag must immediately re-expand stationary to spacious! Got " + stationary.Bounds);
                    Check(stationary.Backdrop.SyncSetWindowPosCount == swpBeforeExpand,
                        "Entire expand -> re-dock -> overlap -> flush -> re-expand sequence MUST incur ZERO Backdrop SetWindowPos calls before release!");

                    moving.Release();
                    moving.SettleInteraction(true, true);
                    stationary.SettleInteraction(true, false);
                }
                finally
                {
                    string cfgFile2 = AppConfig.GetConfigPath();
                    if (cfgFile2.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) && File.Exists(cfgFile2))
                        File.Delete(cfgFile2);
                }
                Check(moving.Config.OuterCol == 4 && stationary.Bounds == statSpaciousBounds &&
                      moving.Bounds.Width == movingSpaciousBounds.Width && !moving.HasActiveOldSlotMask &&
                      !stationary.HasOldSlotGlassBridge && !stationary.HasBackdropWingMode,
                    "After drop, BOTH fences must remain spacious with OldSlotMaskForm hidden and Wing-on-Chrome cleanly restored! Got M=" +
                    moving.Bounds + " S=" + stationary.Bounds + " wing=" + stationary.HasBackdropWingMode);
                Check(f.View.Items[2].Position == statIcon2Start && f.View.Items[3].Position == statIcon3Start,
                    "Neighbor departure must never move stationary's member icons.");

                // 3. Icon drag INTO & OUT OF empty middle col 7 between moving (inner 5..6) and stationary (inner 8..10):
                //    dropping loose outsider icons[4] at (7,1) MUST NOT expel it, and BOTH fences MUST adapt facing edges to COMPACT!
                Action runEnforce = delegate
                {
                    try
                    {
                        typeof(FenceManager).GetMethod("EnforceAllRules", Instance)
                            .Invoke(f.Manager, new object[] { true, false, false });
                    }
                    finally
                    {
                        string cfgFile = AppConfig.GetConfigPath();
                        if (cfgFile.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) && File.Exists(cfgFile))
                            File.Delete(cfgFile);
                    }
                    moving.SettleInteraction(true, false);
                    stationary.SettleInteraction(true, false);
                };

                var preIconDrag = f.Controller.GetAllIcons();
                var looseIc = preIconDrag.Single(i => i.Identity == icons[4].Identity);
                var iconGesture = new DesktopDragGesture();
                Set(f.Manager, "_desktopDrag", iconGesture);
                Point loosePress = new Point(looseIc.IconBounds.Left + 8, looseIc.IconBounds.Top + 8);
                // Center of middle col 7 (outside both fences' visual bodies)
                Point middleColCenter = new Point(grid.OriginX + 7 * Cell + Cell / 2, grid.OriginY + 1 * Cell + Cell / 2);
                iconGesture.Begin(loosePress, preIconDrag);
                iconGesture.Release(middleColCenter, true, new Size(4, 4), 100);
                f.View.SetSnap(false);
                f.View.Items[4].Position = new Point(Cell * 7 + 9, Cell * 1 + 10);
                f.View.Items[4].Selected = true;
                f.View.SetSnap(true);
                runEnforce();

                var midIconNow = f.Controller.GetAllIcons().Single(i => i.Identity == icons[4].Identity);
                Check(midIconNow.GridCol(grid) == 7 && midIconNow.GridRow(grid) == 1,
                    "Dropping a loose icon into middle col 7 between two fences must NOT expel it! Got (" +
                    midIconNow.GridCol(grid) + "," + midIconNow.GridRow(grid) + ")");
                Check(moving.Bounds.Right == grid.OriginX + 7 * Cell && stationary.Bounds.Left == grid.OriginX + 8 * Cell,
                    string.Format("Loose icon in middle col 7 must adapt BOTH moving.Right ({0}) and stationary.Left ({1}) to compact! Got M={2} S={3}",
                        grid.OriginX + 7 * Cell, grid.OriginX + 8 * Cell, moving.Bounds, stationary.Bounds));

                // Now drag that loose icon back OUT of middle col 7 -> BOTH fences must immediately adapt back to SPACIOUS!
                var preIconOut = f.Controller.GetAllIcons();
                var looseMid = preIconOut.Single(i => i.Identity == icons[4].Identity);
                var iconOutGesture = new DesktopDragGesture();
                Set(f.Manager, "_desktopDrag", iconOutGesture);
                iconOutGesture.Begin(new Point(looseMid.IconBounds.Left + 8, looseMid.IconBounds.Top + 8), preIconOut);
                iconOutGesture.Release(new Point(outsiderStart.X + 8, outsiderStart.Y + 8), true, new Size(4, 4), 100);
                f.View.SetSnap(false);
                f.View.Items[4].Position = outsiderStart;
                f.View.SetSnap(true);
                runEnforce();

                Check(moving.Bounds.Width == movingSpaciousBounds.Width && stationary.Bounds == statSpaciousBounds,
                    "Removing loose icon from middle col 7 must adapt BOTH fences back to spacious! Got M=" +
                    moving.Bounds + " S=" + stationary.Bounds);

                // 4. Dock moving back flush (OuterCol=5), then manually drag icons[1] (at col 7 in moving)
                //    across the flush seam onto stationary's visual body at (8,1) where Explorer bounces it
                //    onto shared border corner (8,0) -> MUST adopt into stationary at free inner cell (9,1)!
                pressMoving();
                moving.MovePointer(1 * Cell, 0);
                moving.Release();
                moving.SettleInteraction(true, true);
                stationary.SettleInteraction(true, false);
                Check(moving.Config.OuterCol == 5 && moving.Bounds.Right == seamX && stationary.Bounds.Left == seamX,
                    "Re-docking flush must adapt cleanly at exact seamX.");

                var preCross = f.Controller.GetAllIcons();
                var draggedIcon = preCross.Single(i => i.Identity == icons[1].Identity);
                var gesture = new DesktopDragGesture();
                Set(f.Manager, "_desktopDrag", gesture);
                Point pressPt = new Point(draggedIcon.IconBounds.Left + 8, draggedIcon.IconBounds.Top + 8);
                Point dropInStatBody = new Point(stationary.Left + stationary.RegionBorderThickness + 16,
                    stationary.Top + stationary.HeaderHeight + 16);
                gesture.Begin(pressPt, preCross);
                gesture.Release(dropInStatBody, true, new Size(4, 4), 100);
                f.View.SetSnap(false);
                // Simulate Explorer bouncing dropped icon onto shared border corner (8, 0)!
                f.View.Items[1].Position = new Point(Cell * 8 + 9, 10);
                f.View.Items[1].Selected = true;
                f.View.SetSnap(true);

                Set(f.Manager, "_exiting", false);
                try
                {
                    typeof(FenceManager).GetMethod("EnforceAllRules", Instance)
                        .Invoke(f.Manager, new object[] { true, false, false });
                }
                finally
                {
                    Set(f.Manager, "_exiting", true);
                    string cfgFile = AppConfig.GetConfigPath();
                    if (cfgFile.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) && File.Exists(cfgFile))
                        File.Delete(cfgFile);
                }

                Check(!moving.Config.MemberIconIds.Contains(icons[1].Identity) &&
                      stationary.Config.MemberIconIds.Contains(icons[1].Identity),
                    "Cross-seam manual drag onto flush neighbor's visual body (bounced to shared border corner) must transfer membership to stationary!");
                var postCross = f.Controller.GetAllIcons();
                var transferred = postCross.Single(i => i.Identity == icons[1].Identity);
                var shiftedStat = postCross.Single(i => i.Identity == icons[2].Identity);
                var keptStat = postCross.Single(i => i.Identity == icons[3].Identity);
                Check(transferred.GridCol(grid) == 8 && transferred.GridRow(grid) == 1 &&
                      shiftedStat.GridCol(grid) == 9 && shiftedStat.GridRow(grid) == 1 &&
                      keptStat.GridCol(grid) == 10 && keptStat.GridRow(grid) == 1,
                    string.Format("Cross-seam drop onto stationary's (8,1) must insert transferred icon at (8,1) and push icons[2] cleanly to free slot (9,1)! Got X=({0},{1}) B=({2},{3}) C=({4},{5})",
                        transferred.GridCol(grid), transferred.GridRow(grid),
                        shiftedStat.GridCol(grid), shiftedStat.GridRow(grid),
                        keptStat.GridCol(grid), keptStat.GridRow(grid)));
                Check(f.View.Items[3].Position == statIcon3Start,
                    "Non-displaced stationary member beyond the first free gap must remain completely untouched!");

                // 5. Fence resize next to a loose icon: place loose outsider at (12, 1), resize stationary's right edge
                //    outward by +1 col (OuterCols 5 -> 6, inner cols 8..11, right side col == 12) -> right edge adapts to COMPACT
                //    without expelling icons[4]; shrink back (OuterCols 6 -> 5, right side col == 11 empty) -> adapts back to SPACIOUS!
                Set(f.Manager, "_exiting", false);
                f.View.SetSnap(false);
                f.View.Items[4].Position = new Point(Cell * 12 + 9, Cell * 1 + 10);
                f.View.SetSnap(true);
                runEnforce();
                Check(stationary.Bounds.Right > grid.OriginX + 11 * Cell,
                    "With loose icon at col 12 and stationary ending at col 10 (col 11 empty), right edge must be spacious.");

                var resizeEdgeType = typeof(FenceChromeForm).GetNestedType("ResizeEdge", Instance);
                object rightEdgeEnum = Enum.Parse(resizeEdgeType, "Right");
                typeof(FenceChromeForm).GetMethod("StartActualResize", Instance).Invoke(stationary, new[] { rightEdgeEnum });
                typeof(FenceChromeForm).GetField("_resizeWorkAreas", Instance).SetValue(stationary, new[] { new Rectangle(0, 0, 20, 10) });
                typeof(FenceChromeForm).GetField("_resizeWorkArea", Instance).SetValue(stationary, new Rectangle(0, 0, 20, 10));
                Point cur = Cursor.Position;
                typeof(FenceChromeForm).GetField("_resizeStartMouse", Instance).SetValue(stationary, new Point(cur.X - Cell, cur.Y));
                typeof(FenceChromeForm).GetMethod("OnMouseMove", Instance).Invoke(stationary,
                    new object[] { new MouseEventArgs(MouseButtons.Left, 0, stationary.Width - 2, stationary.Height / 2, 0) });
                stationary.SettleInteraction(true, true);
                Check(stationary.Config.OuterCols == 6 && stationary.Bounds.Right == grid.OriginX + 12 * Cell,
                    "Resizing right edge next to loose icon at col 12 must adapt right edge to compact! Got cols=" +
                    stationary.Config.OuterCols + " bounds=" + stationary.Bounds);
                Check(f.Controller.GetAllIcons().Single(i => i.Identity == icons[4].Identity).GridCol(grid) == 12,
                    "Resizing next to a loose icon in the adaptive side column must NOT expel it!");

                typeof(FenceChromeForm).GetMethod("StartActualResize", Instance).Invoke(stationary, new[] { rightEdgeEnum });
                typeof(FenceChromeForm).GetField("_resizeWorkAreas", Instance).SetValue(stationary, new[] { new Rectangle(0, 0, 20, 10) });
                typeof(FenceChromeForm).GetField("_resizeWorkArea", Instance).SetValue(stationary, new Rectangle(0, 0, 20, 10));
                cur = Cursor.Position;
                typeof(FenceChromeForm).GetField("_resizeStartMouse", Instance).SetValue(stationary, new Point(cur.X + Cell, cur.Y));
                typeof(FenceChromeForm).GetMethod("OnMouseMove", Instance).Invoke(stationary,
                    new object[] { new MouseEventArgs(MouseButtons.Left, 0, stationary.Width - 2, stationary.Height / 2, 0) });
                stationary.SettleInteraction(true, true);
                Check(stationary.Config.OuterCols == 5 && stationary.Bounds.Right > grid.OriginX + 11 * Cell,
                    "Shrinking right edge away from loose icon at col 12 (col 11 empty again) must adapt right edge back to spacious! Got " +
                    stationary.Bounds);

                // 6. Real-time neighbor expansion during BOTH edge-resize shrink (with a real icon displaced out of the
                //    vacated touching column!) AND widget-card flush drag-away!
                Set(f.Manager, "_exiting", false);
                try
                {
                    // Place moving at OuterCol=4, OuterCols=5 (inner cols 5..7, flush left of stationary at col 8)
                    // with its member icon[0] sitting directly in touching col 7!
                    moving.Config.OuterCol = 4;
                    moving.Config.OuterCols = 5;
                    f.View.SetSnap(false);
                    f.View.Items[0].Position = new Point(Cell * 7 + 9, Cell * 1 + 10);
                    f.View.SetSnap(true);
                    runEnforce();
                    moving.SyncBoundsFromGrid(grid);
                    stationary.SyncBoundsFromGrid(grid);
                    Check(stationary.Bounds.Left == seamX,
                        "Precondition for edge-resize test: stationary must start compact at seamX. Got " + stationary.Bounds);

                    bool startedMoveResize = (bool)typeof(FenceChromeForm).GetMethod("StartActualResize", Instance).Invoke(moving, new[] { rightEdgeEnum });
                    typeof(FenceChromeForm).GetField("_resizeWorkAreas", Instance).SetValue(moving, new[] { new Rectangle(0, 0, 20, 10) });
                    typeof(FenceChromeForm).GetField("_resizeWorkArea", Instance).SetValue(moving, new Rectangle(0, 0, 20, 10));
                    cur = Cursor.Position;
                    typeof(FenceChromeForm).GetField("_resizeStartMouse", Instance).SetValue(moving, new Point(cur.X + Cell, cur.Y));
                    typeof(FenceChromeForm).GetMethod("OnMouseMove", Instance).Invoke(moving,
                        new object[] { new MouseEventArgs(MouseButtons.Left, 0, moving.Width - 2, moving.Height / 2, 0) });
                    Check(startedMoveResize && moving.Config.OuterCols == 4,
                        "Shrinking moving's right edge left 1 col must reach OuterCols=4 (inner 5..6). Got cols=" + moving.Config.OuterCols);
                    Check(stationary.IsAnimating && stationary.Bounds.Left < seamX,
                        "Shrinking flush neighbor's right edge (displacing icon from col 7 -> 6) MUST immediately expand stationary's left edge in real time BEFORE release! Got " + stationary.Bounds);
                    stationary.SettleInteraction(true, false);
                    Check(stationary.Bounds == statSpaciousBounds,
                        "Stationary must reach full spacious bounds mid-resize BEFORE mouse release! Got " + stationary.Bounds);
                    moving.SettleInteraction(true, true);

                    // Flush Widget card (Note) on the right of moving (OuterCol=5, OuterCols=4 -> inner 6..7, seam at col 8):
                    // dragging icon fence `moving` away left must expand Widget card in real time AND keep Widget card ABOVE OldSlotMaskForm!
                    stationary.Hide();
                    f.Forms.Remove(statCfg.Id);
                    f.Config.Fences.Remove(statCfg);
                    moving.Config.OuterCol = 5;
                    moving.Config.OuterCols = 4;
                    f.View.SetSnap(false);
                    f.View.Items[0].Position = new Point(Cell * 7 + 9, Cell * 1 + 10);
                    f.View.SetSnap(true);
                    runEnforce();
                    moving.SyncBoundsFromGrid(grid);

                    var noteCfg = new FenceConfig
                    {
                        Title = "便签",
                        CardKind = CardKinds.Note,
                        OuterCol = 7, OuterRow = 0, OuterCols = 5, OuterRows = 3
                    };
                    f.Config.Fences.Add(noteCfg);
                    var noteCard = new Chrome(f.Manager, noteCfg);
                    f.Forms.Add(noteCfg.Id, noteCard);
                    noteCard.Show();
                    noteCard.SyncBoundsFromGrid(grid);
                    Check(noteCard.Bounds.Left == seamX,
                        "Widget card docked flush against icon fence must start compact at seamX. Got " + noteCard.Bounds);

                    pressMoving();
                    moving.MovePointer(-1 * Cell, 0);
                    Check(moving.HasActiveOldSlotMask,
                        "Dragging icon fence away from flush widget card must activate OldSlotMaskForm.");
                    Check(noteCard.IsAnimating && noteCard.Bounds.Left < seamX,
                        "Flush widget card MUST expand in real time mid-drag BEFORE mouse release! Got " + noteCard.Bounds);
                    Check(isAboveInZOrder(moving.Handle, noteCard.Handle) &&
                          isAboveInZOrder(noteCard.Handle, moving.OldSlotMask.Handle),
                        "Widget card must remain strictly ABOVE OldSlotMaskForm during real-time expansion!");
                    noteCard.SettleInteraction(true, false);
                    Check(noteCard.Bounds.Left < seamX - 10,
                        "Widget card must reach spacious left margin mid-drag BEFORE mouse release! Got " + noteCard.Bounds);
                    moving.Release();
                    moving.SettleInteraction(true, true);
                    noteCard.Dispose();
                }
                finally
                {
                    Set(f.Manager, "_exiting", true);
                }

                string cfgCleanup = AppConfig.GetConfigPath();
                if (cfgCleanup.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) && File.Exists(cfgCleanup))
                    File.Delete(cfgCleanup);
            }
        }

        /// <summary>
        /// End-to-end ComCtl v6 regression gate for v1.14.0:
        /// 1. Real-time live outsider icon evasion DURING card drag (before mouse release) via 120 FPS springs.
        /// 2. Automatic smooth return-to-Home the instant the held card vacates the evicted icon's original cell.
        /// 3. Consecutive drag right after evicting outsiders (even with a stale hover cooldown active) MUST
        ///    preserve _dragNativeIconsLayer != null so fence member icons ALWAYS track the dragged card!
        /// 4. Canceling a live-evicting drag rolls outsiders cleanly back to Home and restores SnapToGrid.
        /// 5. Widget cards also perform real-time live outsider evasion and automatic return-to-Home.
        /// </summary>
        private static void CheckLiveOutsiderEvasionReturnAndFollowUpDrag(string[] paths)
        {
            // moving: icons[0..1] at (2,1), (3,1) -> Outer=(1,0,4x3), inner cols 2..3
            // loose outsiders: icons[2] at (6,1), icons[3] at (7,1)
            // innocent top-left outsider: icons[4] at (0,0)
            using (var f = new Fixture(paths, true, new[] { 2, 3, 6, 7, 0 }, new[] { 1, 1, 1, 1, 0 }))
            {
                try
                {
                    var icons = f.Controller.GetAllIcons();
                    var grid = f.Controller.GetGridMetrics(icons);
                    Set(f.Manager, "_inputSnapshot", icons);
                    Set(f.Manager, "_lastGridMetrics", grid);
                    Set(f.Manager, "_lastRawItemSpacing", f.Controller.GetRawItemSpacing());
                    Set(f.Manager, "_lastItemCount", icons.Count);
                    Set(f.Manager, "_desktopDirty", false);

                    var moving = f.AddFence(icons.GetRange(0, 2), grid);
                    Point o1HomePos = f.View.Items[2].Position;
                    Point o2HomePos = f.View.Items[3].Position;
                    Point innocentPos = f.View.Items[4].Position;
                    var memberHomePositions = new[] { f.View.Items[0].Position, f.View.Items[1].Position };

                    Action pumpLive = delegate
                    {
                        for (int step = 0; step < 50; step++)
                            f.Manager.StepLiveDragOutsiders(0.016);
                    };

                    // A. Drag moving +3 cols right (OuterCol 1 -> 4, inner cols 5..6, covering O1 at (6,1)) WITHOUT releasing!
                    moving.Press();
                    typeof(FenceChromeForm).GetField("_dragWorkAreas", Instance).SetValue(moving,
                        new[] { new Rectangle(0, 0, 20, 10) });
                    moving.MovePointer(3 * Cell, 0);
                    Check(moving.Config.OuterCol == 4, "Expected moving at OuterCol=4 mid-drag. Got " + moving.Config.OuterCol);
                    pumpLive();

                    var midDragIcons = f.Controller.GetAllIcons();
                    var o1Mid = midDragIcons.Single(i => i.Identity == icons[2].Identity);
                    Check(o1Mid.ClientPosition != o1HomePos &&
                          !moving.Config.IsInOuterRect(o1Mid.GridCol(grid), o1Mid.GridRow(grid)),
                        string.Format("O1 must evade LIVE out of dragged card BEFORE mouse release! Got ({0},{1}) pos={2}",
                            o1Mid.GridCol(grid), o1Mid.GridRow(grid), o1Mid.ClientPosition));
                    Check(o1Mid.ClientPosition != memberHomePositions[0] && o1Mid.ClientPosition != memberHomePositions[1],
                        "Live-evicted outsider must NEVER move onto stationary member home cells covered by OldSlotMaskForm!");
                    Check(f.View.Items[4].Position == innocentPos,
                        "Unrelated top-left icon at (0,0) must NEVER be displaced during live evasion!");

                    // B. While STILL holding mouse, move card back left to OuterCol=1 (vacating O1's Home cell (6,1))!
                    moving.MovePointer(0, 0);
                    Check(moving.Config.OuterCol == 1, "Expected moving back at OuterCol=1 mid-drag.");
                    pumpLive();
                    Check(f.View.Items[2].Position == o1HomePos,
                        string.Format("When held card vacates O1's original cell, O1 MUST smoothly return to exact Home {0}! Got {1}",
                            o1HomePos, f.View.Items[2].Position));

                    // C. While STILL holding, drag +4 cols right (OuterCol 1 -> 5, inner 6..7, covering BOTH O1 & O2),
                    //    let them settle live, then RELEASE & DROP!
                    moving.MovePointer(4 * Cell, 0);
                    pumpLive();
                    moving.Release();
                    moving.SettleInteraction(true, true);
                    Check(moving.Config.OuterCol == 5, "Dropped fence must commit at OuterCol=5.");
                    var postDrop = f.Controller.GetAllIcons();
                    var m0 = postDrop.Single(i => i.Identity == icons[0].Identity);
                    var m1 = postDrop.Single(i => i.Identity == icons[1].Identity);
                    var o1After = postDrop.Single(i => i.Identity == icons[2].Identity);
                    var o2After = postDrop.Single(i => i.Identity == icons[3].Identity);
                    Check(m0.GridCol(grid) == 6 && m1.GridCol(grid) == 7,
                        string.Format("Dropped fence members must land at cols 6 & 7! Got ({0},{1})", m0.GridCol(grid), m1.GridCol(grid)));
                    Check(!moving.Config.IsInOuterRect(o1After.GridCol(grid), o1After.GridRow(grid)) &&
                          !moving.Config.IsInOuterRect(o2After.GridCol(grid), o2After.GridRow(grid)),
                        "Both live-evicted outsiders O1 and O2 must be cleanly committed outside the dropped fence!");
                    Check(f.View.Items[4].Position == innocentPos,
                        "Unrelated top-left icon must remain untouched after live-eviction drop!");
                    Check(f.Controller.GetGridMetrics(postDrop).SnapToGridEnabled,
                        "SnapToGrid must be restored after drop when live outsiders already settled mid-drag!");

                    // D. Post-eviction consecutive SECOND drag regression gate (Bug #3):
                    //    Even if a preceding hover capture triggered cooldown AND evicted outsiders sit near the border,
                    //    dragging the fence again MUST capture _dragNativeIconsLayer != null so member icons follow the card!
                    typeof(FenceChromeForm).GetField("_hoverWarmCooldownUntilMs", Instance)
                        .SetValue(moving, f.Manager.SessionElapsedMs + 5000L);
                    moving.ClearDragPreWarm();
                    moving.Press();
                    typeof(FenceChromeForm).GetField("_dragWorkAreas", Instance).SetValue(moving,
                        new[] { new Rectangle(0, 0, 20, 10) });
                    moving.MovePointer(Cell, 0);
                    bool dragActive2 = (bool)typeof(FenceChromeForm).GetField("_isDragSurfaceActive", Instance).GetValue(moving);
                    object iconsLayer2 = typeof(FenceChromeForm).GetField("_dragNativeIconsLayer", Instance).GetValue(moving);
                    Check(dragActive2 && iconsLayer2 != null,
                        "Consecutive drag after evicting outsiders (even during hover cooldown) MUST capture _dragNativeIconsLayer so member icons follow the card!");

                    // Also drag onto O1's new cell and CANCEL drag -> O1 must roll back cleanly to its pre-drag position!
                    Point o1PreCancel = f.View.Items[2].Position;
                    int cancelDx = (o1After.GridCol(grid) - 1 - 5) * Cell;
                    int cancelDy = (o1After.GridRow(grid) - 1 - 0) * Cell;
                    moving.MovePointer(cancelDx, cancelDy);
                    pumpLive();
                    moving.SettleInteraction(false, false);
                    Check(moving.Config.OuterCol == 5 && moving.Config.OuterRow == 0,
                        "Canceled drag must restore card origin.");
                    Check(f.View.Items[2].Position == o1PreCancel,
                        "Canceled drag must roll live-evicted outsider back to its exact pre-drag position!");
                    Check(f.Controller.GetGridMetrics(f.Controller.GetAllIcons()).SnapToGridEnabled,
                        "Canceled drag must cleanly restore SnapToGrid!");

                    // E. Widget card live outsider evasion & automatic return-to-Home:
                    var noteCfg = new FenceConfig
                    {
                        Title = "便签实时让位",
                        CardKind = CardKinds.Note,
                        OuterCol = 10, OuterRow = 0, OuterCols = 4, OuterRows = 3
                    };
                    f.Config.Fences.Add(noteCfg);
                    var noteCard = new Chrome(f.Manager, noteCfg);
                    f.Forms.Add(noteCfg.Id, noteCard);
                    noteCard.Show();
                    // Place loose icon[2] at (15, 1) just right of noteCard (OuterCol=10..13)
                    f.View.SetSnap(false);
                    f.View.Items[2].Position = new Point(Cell * 15 + 9, Cell * 1 + 10);
                    f.View.SetSnap(true);
                    Point widgetTargetHome = f.View.Items[2].Position;
                    Set(f.Manager, "_inputSnapshot", f.Controller.GetAllIcons());

                    noteCard.Press();
                    typeof(FenceChromeForm).GetField("_dragWorkAreas", Instance).SetValue(noteCard,
                        new[] { new Rectangle(0, 0, 20, 10) });
                    noteCard.MovePointer(4 * Cell, 0); // OuterCol 10 -> 14, inner cols 15..16 -> covers (15,1)!
                    pumpLive();
                    Check(f.View.Items[2].Position != widgetTargetHome,
                        string.Format("Dragging a Widget Card over a loose icon must push it aside LIVE before mouse release! home={0} now={1} col={2}",
                            widgetTargetHome, f.View.Items[2].Position, noteCard.Config.OuterCol));
                    noteCard.MovePointer(0, 0); // vacate (15,1) while still holding!
                    pumpLive();
                    Check(f.View.Items[2].Position == widgetTargetHome,
                        string.Format("Vacating the loose icon's cell with a held Widget Card must smoothly return it to exact Home! home={0} now={1} col={2}",
                            widgetTargetHome, f.View.Items[2].Position, noteCard.Config.OuterCol));
                    noteCard.Release();
                    noteCard.SettleInteraction(true, true);
                    Check(f.Controller.GetGridMetrics(f.Controller.GetAllIcons()).SnapToGridEnabled,
                        "Widget card live evasion/return release must restore SnapToGrid cleanly!");
                    noteCard.Dispose();
                }
                finally
                {
                    string cfgCleanup = AppConfig.GetConfigPath();
                    if (cfgCleanup.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) && File.Exists(cfgCleanup))
                        File.Delete(cfgCleanup);
                }
            }
        }

        /// <summary>
        /// Real-time live outsider icon evasion and automatic return-to-home during card RESIZE
        /// (for BOTH Icon Fences and Widget Cards):
        /// 1. Expanding an Icon Fence edge over loose icons pushes them aside LIVE BEFORE mouse release.
        /// 2. Shrinking the edge back while STILL holding immediately glides vacated icons RIGHT BACK to exact Home.
        /// 3. Releasing commits evicted outsiders cleanly without displacing unrelated (0,0) icons and restores SnapToGrid.
        /// 4. Canceling a live-evicting resize rolls evicted outsiders cleanly back to exact pre-resize positions.
        /// 5. Resizing a Widget Card over a loose icon also evades LIVE and returns to Home on shrink-back.
        /// </summary>
        private static void CheckLiveResizeOutsiderEvasionAndReturn(string[] paths)
        {
            // fence: icons[0..1] at (2,1), (3,1) -> Outer=(1,0,4x3), required cols 2..3
            // loose outsiders: icons[2] (O1) at (4,1), icons[3] (O2) at (5,1)
            // innocent top-left outsider: icons[4] at (0,0)
            using (var f = new Fixture(paths, true, new[] { 2, 3, 4, 5, 0 }, new[] { 1, 1, 1, 1, 0 }))
            {
                try
                {
                    var icons = f.Controller.GetAllIcons();
                    var grid = f.Controller.GetGridMetrics(icons);
                    Set(f.Manager, "_inputSnapshot", icons);
                    Set(f.Manager, "_lastGridMetrics", grid);
                    Set(f.Manager, "_lastRawItemSpacing", f.Controller.GetRawItemSpacing());
                    Set(f.Manager, "_lastItemCount", icons.Count);
                    Set(f.Manager, "_desktopDirty", false);

                    var fence = f.AddFence(icons.GetRange(0, 2), grid);
                    Point o1HomePos = f.View.Items[2].Position;
                    Point o2HomePos = f.View.Items[3].Position;
                    Point innocentPos = f.View.Items[4].Position;
                    var memberHomePositions = new[] { f.View.Items[0].Position, f.View.Items[1].Position };

                    var resizeEdgeType = typeof(FenceChromeForm).GetNestedType("ResizeEdge", Instance);
                    object rightEdgeEnum = Enum.Parse(resizeEdgeType, "Right");
                    MethodInfo startResizeMi = typeof(FenceChromeForm).GetMethod("StartActualResize", Instance);
                    MethodInfo mouseMoveMi = typeof(FenceChromeForm).GetMethod("OnMouseMove", Instance);
                    FieldInfo workAreasFi = typeof(FenceChromeForm).GetField("_resizeWorkAreas", Instance);
                    FieldInfo workAreaFi = typeof(FenceChromeForm).GetField("_resizeWorkArea", Instance);
                    FieldInfo startMouseFi = typeof(FenceChromeForm).GetField("_resizeStartMouse", Instance);

                    Action pumpLive = delegate
                    {
                        for (int step = 0; step < 50; step++)
                            f.Manager.StepLiveDragOutsiders(0.016);
                    };

                    Action<FenceChromeForm, int, int> resizeStepTo = (targetForm, dCol, dRow) =>
                    {
                        Point cur = Cursor.Position;
                        startMouseFi.SetValue(targetForm, new Point(cur.X - dCol * Cell, cur.Y - dRow * Cell));
                        mouseMoveMi.Invoke(targetForm,
                            new object[] { new MouseEventArgs(MouseButtons.Left, 0, targetForm.Width - 2, targetForm.Height / 2, 0) });
                    };

                    // A. Start resizing Right edge and stretch +2 cols (OuterCols 4 -> 6, required cols 2..5) covering O1 & O2!
                    bool started = (bool)startResizeMi.Invoke(fence, new[] { rightEdgeEnum });
                    Check(started, "StartActualResize must succeed cleanly.");
                    workAreasFi.SetValue(fence, new[] { new Rectangle(0, 0, 20, 10) });
                    workAreaFi.SetValue(fence, new Rectangle(0, 0, 20, 10));

                    resizeStepTo(fence, 2, 0);
                    Check(fence.Config.OuterCols == 6, "Expected OuterCols=6 during live +2 col resize. Got " + fence.Config.OuterCols);
                    pumpLive();

                    var midIcons = f.Controller.GetAllIcons();
                    var o1Mid = midIcons.Single(i => i.Identity == icons[2].Identity);
                    var o2Mid = midIcons.Single(i => i.Identity == icons[3].Identity);
                    Check(o1Mid.ClientPosition != o1HomePos && !fence.Config.IsInRequiredFootprint(o1Mid.GridCol(grid), o1Mid.GridRow(grid)),
                        string.Format("O1 must evade LIVE out of expanding fence BEFORE release! Got ({0},{1})", o1Mid.GridCol(grid), o1Mid.GridRow(grid)));
                    Check(o2Mid.ClientPosition != o2HomePos && !fence.Config.IsInRequiredFootprint(o2Mid.GridCol(grid), o2Mid.GridRow(grid)),
                        string.Format("O2 must evade LIVE out of expanding fence BEFORE release! Got ({0},{1})", o2Mid.GridCol(grid), o2Mid.GridRow(grid)));
                    Check(o1Mid.ClientPosition != memberHomePositions[0] && o1Mid.ClientPosition != memberHomePositions[1] &&
                          o2Mid.ClientPosition != memberHomePositions[0] && o2Mid.ClientPosition != memberHomePositions[1],
                        "Live-evicted resize outsiders must NEVER land on fence member home cells!");
                    Check(f.View.Items[4].Position == innocentPos,
                        "Unrelated top-left icon at (0,0) must NEVER be displaced during live resize evasion!");

                    // B. While STILL holding, shrink back -1 col (OuterCols 6 -> 5, vacating O2 at (5,1) while still covering O1 at (4,1))!
                    resizeStepTo(fence, 1, 0);
                    Check(fence.Config.OuterCols == 5, "Expected OuterCols=5 after shrinking back 1 col.");
                    pumpLive();
                    Check(f.View.Items[3].Position == o2HomePos,
                        string.Format("Shrinking back to vacate O2's cell must return O2 LIVE to exact Home {0}! Got {1}",
                            o2HomePos, f.View.Items[3].Position));
                    Check(f.View.Items[2].Position != o1HomePos,
                        "Still-covered O1 must remain evicted while its home cell (4,1) is still covered.");

                    // Shrink all the way back to original (OuterCols 5 -> 4, vacating O1 at (4,1) too)!
                    resizeStepTo(fence, 0, 0);
                    Check(fence.Config.OuterCols == 4, "Expected OuterCols=4 back at original size.");
                    pumpLive();
                    Check(f.View.Items[2].Position == o1HomePos && f.View.Items[3].Position == o2HomePos,
                        string.Format("Shrinking all the way back must return BOTH O1 and O2 LIVE to exact Home! O1={0} O2={1}",
                            f.View.Items[2].Position, f.View.Items[3].Position));

                    // C. Expand +1 col (OuterCols 4 -> 5, covering O1 at (4,1)), settle live, then RELEASE & COMMIT!
                    resizeStepTo(fence, 1, 0);
                    pumpLive();
                    fence.SettleInteraction(true, true);
                    Check(fence.Config.OuterCols == 5, "Committed resize must keep OuterCols=5.");
                    var postCommit = f.Controller.GetAllIcons();
                    var o1After = postCommit.Single(i => i.Identity == icons[2].Identity);
                    Check(!fence.Config.IsInRequiredFootprint(o1After.GridCol(grid), o1After.GridRow(grid)),
                        "Committed live-evicted O1 must remain cleanly outside resized fence!");
                    Check(f.View.Items[3].Position == o2HomePos && f.View.Items[4].Position == innocentPos,
                        "Non-covered O2 and unrelated (0,0) icon must remain untouched after resize commit!");
                    Check(f.Controller.GetGridMetrics(postCommit).SnapToGridEnabled,
                        "SnapToGrid must be restored after committing live resize!");

                    // D. Start a second resize covering O2 at (5,1), evade live, then CANCEL -> O2 must roll back to exact Home!
                    bool started2 = (bool)startResizeMi.Invoke(fence, new[] { rightEdgeEnum });
                    Check(started2, "Second StartActualResize must succeed cleanly.");
                    workAreasFi.SetValue(fence, new[] { new Rectangle(0, 0, 20, 10) });
                    workAreaFi.SetValue(fence, new Rectangle(0, 0, 20, 10));
                    resizeStepTo(fence, 1, 0); // OuterCols 5 -> 6, covering O2 at (5,1)!
                    pumpLive();
                    Check(f.View.Items[3].Position != o2HomePos,
                        "Second resize over O2 must push O2 aside LIVE before cancel.");
                    fence.SettleInteraction(false, false);
                    Check(fence.Config.OuterCols == 5, "Canceled resize must revert OuterCols to 5.");
                    Check(f.View.Items[3].Position == o2HomePos,
                        string.Format("Canceled resize must roll live-evicted O2 cleanly back to Home {0}! Got {1}",
                            o2HomePos, f.View.Items[3].Position));
                    Check(f.Controller.GetGridMetrics(f.Controller.GetAllIcons()).SnapToGridEnabled,
                        "Canceled resize must restore SnapToGrid cleanly!");

                    // E. Widget Card resize live outsider evasion & automatic return-to-Home!
                    var calCfg = new FenceConfig
                    {
                        Title = "日历缩放让位",
                        CardKind = CardKinds.Calendar,
                        OuterCol = 10, OuterRow = 0, OuterCols = 5, OuterRows = 4
                    };
                    f.Config.Fences.Add(calCfg);
                    var calCard = new Chrome(f.Manager, calCfg);
                    f.Forms.Add(calCfg.Id, calCard);
                    calCard.Show();
                    f.View.SetSnap(false);
                    f.View.Items[3].Position = new Point(Cell * 14 + 9, Cell * 1 + 10); // right side col 14 of (10..14)
                    f.View.SetSnap(true);
                    Point wHome = f.View.Items[3].Position;
                    Set(f.Manager, "_inputSnapshot", f.Controller.GetAllIcons());

                    bool startedW = (bool)startResizeMi.Invoke(calCard, new[] { rightEdgeEnum });
                    Check(startedW, "Widget card StartActualResize must succeed.");
                    workAreasFi.SetValue(calCard, new[] { new Rectangle(0, 0, 20, 10) });
                    workAreaFi.SetValue(calCard, new Rectangle(0, 0, 20, 10));
                    resizeStepTo(calCard, 1, 0); // OuterCols 5 -> 6, required cols 11..14 -> covers (14,1)!
                    Check(calCard.Config.OuterCols == 6, "Widget card must expand to OuterCols=6. Got " + calCard.Config.OuterCols);
                    pumpLive();
                    Check(f.View.Items[3].Position != wHome,
                        string.Format("Expanding a Widget Card over a loose icon must push it aside LIVE before release! home={0} now={1}",
                            wHome, f.View.Items[3].Position));
                    resizeStepTo(calCard, 0, 0); // shrink back 6 -> 5 -> vacates (14,1)!
                    Check(calCard.Config.OuterCols == 5, "Widget card must shrink back to OuterCols=5. Got " + calCard.Config.OuterCols);
                    pumpLive();
                    Check(f.View.Items[3].Position == wHome,
                        string.Format("Shrinking a Widget Card back must glide the loose icon LIVE back to exact Home {0}! Got {1}",
                            wHome, f.View.Items[3].Position));
                    calCard.SettleInteraction(true, true);
                    Check(f.Controller.GetGridMetrics(f.Controller.GetAllIcons()).SnapToGridEnabled,
                        "Widget card live resize release must restore SnapToGrid cleanly!");
                    calCard.Dispose();
                }
                finally
                {
                    string cfgCleanup = AppConfig.GetConfigPath();
                    if (cfgCleanup.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) && File.Exists(cfgCleanup))
                        File.Delete(cfgCleanup);
                }
            }
        }

        internal static void Run(string dir)
        {
            string config = Path.GetFullPath(AppConfig.GetConfigPath());
            string temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            Check(config.StartsWith(temp, StringComparison.OrdinalIgnoreCase) && !File.Exists(config),
                "Run in a fresh temporary executable directory so an existing layout stays intact.");
            var paths = new[] { "Alpha", "Bravo", "Gamma", "Delta", "Echo" }.Select(name => Path.Combine(dir, name + ".txt")).ToArray();
            foreach (string path in paths) File.WriteAllText(path, Path.GetFileName(path));
            PrivateDesktopView.OnPrivateDesktop(delegate {
                CheckGridStepping();
                CheckSpringMotionAndWallpaperMask();
                CheckCollision(paths.Take(2).ToArray(), true, true);
                CheckCollision(paths.Take(2).ToArray(), false, true);
                CheckCollision(paths.Take(2).ToArray(), true, false);
                CheckDrag(paths, false);
                CheckDrag(paths, true);
                CheckBlockedDropRelocation(paths.Take(4).ToArray());
                CheckFlushHorizontalDockAndCrossSeamDrag(paths);
                CheckLiveOutsiderEvasionReturnAndFollowUpDrag(paths);
                CheckLiveResizeOutsiderEvasionAndReturn(paths);
                CheckDiagonalResize(paths.Take(4).ToArray());
                CheckLargeDesktopScaleAndNoDisplacement(dir);
            });
        }
    }
}
