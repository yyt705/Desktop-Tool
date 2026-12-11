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
    internal static class WidgetCardTests
    {
        private const BindingFlags Instance = BindingFlags.NonPublic | BindingFlags.Instance;

        [DllImport("user32.dll")]
        private static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out uint crKey, out byte bAlpha, out uint dwFlags);

        private static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        private static void CheckPersistenceAndBackwardCompat(string dir)
        {
            // 1. Legacy JSON without CardKind or WidgetData must load cleanly as an icon fence!
            string legacyPath = Path.Combine(dir, "widget_legacy.json");
            File.WriteAllText(legacyPath, "{\"Fences\":[{\"Id\":\"old1\",\"Title\":\"常用\",\"OuterCol\":1,\"OuterRow\":0,\"OuterCols\":5,\"OuterRows\":4}]}");
            var legacy = AppConfig.Load(legacyPath);
            Check(legacy != null && legacy.Fences.Count == 1 &&
                  legacy.Fences[0].CardKind == CardKinds.Icons && !legacy.Fences[0].IsWidgetCard,
                "Legacy fences without CardKind must default to CardKinds.Icons.");

            // 2. Full round-trip of all 6 widget card kinds + data + member stripping guard
            var cfg = new AppConfig();
            foreach (var info in CardKinds.WidgetCatalog)
            {
                var fc = new FenceConfig
                {
                    Title = info.DefaultTitle,
                    CardKind = info.Kind,
                    OuterCol = 1,
                    OuterRow = 0,
                    OuterCols = info.DefaultGridSize.Width,
                    OuterRows = info.DefaultGridSize.Height,
                    WidgetData = WidgetCardData.CreateStarterData(info.Kind)
                };
                // Inject a stray MemberIconId to verify Load() strips icons from widget cards!
                fc.MemberIconIds.Add("stray-icon-id");
                if (info.Kind == CardKinds.Calendar)
                    fc.WidgetData.CalendarNotes["2026-11-30"] = "发布 v1.7.0";
                if (info.Kind == CardKinds.Clock)
                {
                    fc.WidgetData.ClockMode = "pomodoro";
                    fc.WidgetData.PomodoroCompletedToday = 3;
                }
                cfg.Fences.Add(fc);
            }

            string path = Path.Combine(dir, "widgets_roundtrip.json");
            cfg.Save(path);
            var reloaded = AppConfig.Load(path);
            Check(reloaded != null && reloaded.Fences.Count == CardKinds.WidgetCatalog.Length,
                "All widget cards must survive JSON save/load round-trip.");
            foreach (var f in reloaded.Fences)
            {
                Check(f.IsWidgetCard && f.MemberIconIds.Count == 0 && f.WidgetData != null,
                    "Reloaded widget card " + f.CardKind + " must be IsWidgetCard with 0 MemberIconIds and valid WidgetData.");
            }
            var cal = reloaded.Fences.Single(f => f.CardKind == CardKinds.Calendar);
            Check(cal.WidgetData.CalendarNotes.ContainsKey("2026-11-30") && cal.WidgetData.CalendarNotes["2026-11-30"] == "发布 v1.7.0",
                "Calendar notes must survive JSON round-trip.");
            var clk = reloaded.Fences.Single(f => f.CardKind == CardKinds.Clock);
            Check(clk.WidgetData.ClockMode == "pomodoro" && clk.WidgetData.PomodoroCompletedToday == 3,
                "Clock/Pomodoro mode and daily count must survive JSON round-trip.");
        }

        private static void CheckRenderingAndInteractions()
        {
            var mgr = (FenceManager)FormatterServices.GetUninitializedObject(typeof(FenceManager));
            typeof(FenceManager).GetField("<Config>k__BackingField", Instance).SetValue(mgr, new AppConfig());
            typeof(FenceManager).GetField("_forms", Instance).SetValue(mgr, new Dictionary<string, FenceChromeForm>());
            typeof(FenceManager).GetField("_knownIconCells", Instance).SetValue(mgr, new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase));
            typeof(FenceManager).GetField("_exiting", Instance).SetValue(mgr, true);

            // Render every widget kind across every Liquid Glass theme and both compact & wide sizes
            Size[] sizes = { new Size(100, 120), new Size(340, 320), new Size(480, 420) };
            foreach (var info in CardKinds.WidgetCatalog)
            {
                foreach (var themePreset in FenceTheme.PresetList)
                {
                    var fc = new FenceConfig
                    {
                        Title = info.DefaultTitle,
                        CardKind = info.Kind,
                        ThemeId = themePreset.Key,
                        BackdropOpacity = 1.0,
                        WidgetData = WidgetCardData.CreateStarterData(info.Kind)
                    };
                    if (info.Kind == CardKinds.Calendar)
                        fc.WidgetData.CalendarNotes[DateTime.Today.ToString("yyyy-MM-dd")] = "团队例会";
                    if (info.Kind == CardKinds.Countdown)
                        fc.WidgetData.CountdownItems.Add(new CountdownItemData { Title = "昨天", TargetDate = DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd") });

                    using (var form = new FenceChromeForm(mgr, fc))
                    {
                        foreach (Size sz in sizes)
                        {
                            form.Size = sz;
                            using (var bmp = new Bitmap(sz.Width, sz.Height, PixelFormat.Format32bppPArgb))
                            {
                                using (var g = Graphics.FromImage(bmp))
                                    form.DrawLayeredSurface(g);
                                // Widget body center pixel MUST have interactive alpha >= 24 (never click-through Alpha==0!)
                                Color center = bmp.GetPixel(sz.Width / 2, Math.Min(sz.Height - 4, form.HeaderHeight + (sz.Height - form.HeaderHeight) / 2));
                                Check(center.A >= 24,
                                    string.Format("Widget {0} ({1}, {2}) body must stay interactive (Alpha>=24), got {3}.",
                                        info.Kind, themePreset.Key, sz, center.A));
                            }
                        }
                    }
                }
            }

            // Interactive Calendar navigation & selection
            var calCfg = new FenceConfig { Title = "日历", CardKind = CardKinds.Calendar, WidgetData = WidgetCardData.CreateStarterData(CardKinds.Calendar) };
            using (var calForm = new FenceChromeForm(mgr, calCfg))
            {
                calForm.Size = new Size(340, 320);
                using (var bmp = new Bitmap(calForm.Width, calForm.Height, PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                    calForm.DrawLayeredSurface(g);

                int origMonth = calForm.WidgetState.CalendarMonth;
                int origYear = calForm.WidgetState.CalendarYear;
                Check(!calForm.WidgetState.HitRegions.Any(h => h.Action == "cal_today"),
                    "Calendar on Today must hide the '今天' button.");
                var nextHit = calForm.WidgetState.HitRegions.First(h => h.Action == "cal_next");
                Point nextPt = new Point(nextHit.Bounds.Left + nextHit.Bounds.Width / 2, nextHit.Bounds.Top + nextHit.Bounds.Height / 2);
                Check(DesktopWidgetRenderer.HandleClick(calForm, mgr, calForm.WidgetState, nextPt, false), "Clicking calendar next month must be handled.");
                DateTime expectedNext = new DateTime(origYear, origMonth, 1).AddMonths(1);
                Check(calForm.WidgetState.CalendarYear == expectedNext.Year && calForm.WidgetState.CalendarMonth == expectedNext.Month,
                    "Calendar next button must advance month.");

                using (var bmp2 = new Bitmap(calForm.Width, calForm.Height, PixelFormat.Format32bppPArgb))
                using (var g2 = Graphics.FromImage(bmp2))
                    calForm.DrawLayeredSurface(g2);

                var todayHit = calForm.WidgetState.HitRegions.First(h => h.Action == "cal_today");
                Point todayPt = new Point(todayHit.Bounds.Left + todayHit.Bounds.Width / 2, todayHit.Bounds.Top + todayHit.Bounds.Height / 2);
                DesktopWidgetRenderer.HandleClick(calForm, mgr, calForm.WidgetState, todayPt, false);
                Check(calForm.WidgetState.CalendarYear == DateTime.Today.Year && calForm.WidgetState.CalendarMonth == DateTime.Today.Month,
                    "Calendar today button must return to current month.");
            }

            // Interactive Todo toggle, priority cycle, and delete
            var todoCfg = new FenceConfig { Title = "待办", CardKind = CardKinds.Todo, WidgetData = WidgetCardData.CreateStarterData(CardKinds.Todo) };
            string firstId = todoCfg.WidgetData.TodoItems[0].Id;
            int initPrio = todoCfg.WidgetData.TodoItems[0].Priority;
            using (var todoForm = new FenceChromeForm(mgr, todoCfg))
            {
                todoForm.Size = new Size(340, 340);
                using (var bmp = new Bitmap(todoForm.Width, todoForm.Height, PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                    todoForm.DrawLayeredSurface(g);

                var toggleHit = todoForm.WidgetState.HitRegions.First(h => h.Action == "todo_toggle" && h.TargetId == firstId);
                DesktopWidgetRenderer.HandleClick(todoForm, mgr, todoForm.WidgetState,
                    new Point(toggleHit.Bounds.Left + toggleHit.Bounds.Width / 2, toggleHit.Bounds.Top + toggleHit.Bounds.Height / 2), false);
                Check(todoCfg.WidgetData.TodoItems.Single(x => x.Id == firstId).Done, "Clicking todo checkbox must toggle Done=true.");

                var prioHit = todoForm.WidgetState.HitRegions.First(h => h.Action == "todo_prio" && h.TargetId == firstId);
                DesktopWidgetRenderer.HandleClick(todoForm, mgr, todoForm.WidgetState,
                    new Point(prioHit.Bounds.Left + prioHit.Bounds.Width / 2, prioHit.Bounds.Top + prioHit.Bounds.Height / 2), false);
                Check(todoCfg.WidgetData.TodoItems.Single(x => x.Id == firstId).Priority == (initPrio + 1) % 3,
                    "Clicking todo priority dot must cycle priority.");

                var delHit = todoForm.WidgetState.HitRegions.First(h => h.Action == "todo_del" && h.TargetId == firstId);
                DesktopWidgetRenderer.HandleClick(todoForm, mgr, todoForm.WidgetState,
                    new Point(delHit.Bounds.Left + delHit.Bounds.Width / 2, delHit.Bounds.Top + delHit.Bounds.Height / 2), false);
                Check(!todoCfg.WidgetData.TodoItems.Any(x => x.Id == firstId), "Clicking todo delete button must remove the item.");
            }

            // Clock / Pomodoro tick to completion
            var clkCfg = new FenceConfig { Title = "时钟", CardKind = CardKinds.Clock, WidgetData = new WidgetCardData { ClockMode = "pomodoro" } };
            var clkState = new WidgetRuntimeState();
            clkState.EnsurePomodoroInitialized(clkCfg.WidgetData);
            clkState.PomodoroRunning = true;
            clkState.PomodoroRemainingSec = 1;
            string toastT, toastB;
            bool redraw = DesktopWidgetRenderer.TickOneSecond(clkCfg, clkState, out toastT, out toastB);
            Check(redraw && !clkState.PomodoroRunning && clkState.PomodoroIsBreak &&
                  clkCfg.WidgetData.PomodoroCompletedToday == 1 && !string.IsNullOrEmpty(toastT),
                "Completing a Pomodoro countdown must increment daily total, switch to break, and produce a toast.");

            // Countdown math & SysMon sampling
            Check(DesktopWidgetRenderer.ComputeCountdownDays("2026-12-10", new DateTime(2026, 11, 30)) == 10 &&
                  DesktopWidgetRenderer.ComputeCountdownDays("2026-11-30", new DateTime(2026, 11, 30)) == 0 &&
                  DesktopWidgetRenderer.ComputeCountdownDays("2026-11-25", new DateTime(2026, 11, 30)) == -5,
                "Countdown day calculation must handle future, today, and past dates accurately.");

            var snap = SystemTelemetrySampler.Sample(true);
            Check(snap != null && snap.CpuPercent >= 0f && snap.CpuPercent <= 100f &&
                  snap.RamPercent >= 0f && snap.RamPercent <= 100f && snap.RamTotalGb > 0.1,
                "System telemetry sampler must return bounded live CPU & RAM metrics.");
        }

        private static void CheckNativeDesktopIsolationAndDisplayProfile(string dir)
        {
            var paths = new[] { "W_IconA", "W_IconB", "W_Loose" }
                .Select(n => Path.Combine(dir, n + ".txt")).ToArray();
            foreach (string p in paths) File.WriteAllText(p, Path.GetFileName(p));

            PrivateDesktopView.OnPrivateDesktop(delegate
            {
                const int cell = 64;
                using (var host = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual,
                    Bounds = new Rectangle(0, 0, 1280, 520), AutoScaleMode = AutoScaleMode.None, ShowInTaskbar = false })
                using (var panel = new Panel { Dock = DockStyle.Fill })
                using (var view = new PrivateDesktopView(paths))
                using (var controller = new DesktopIconController())
                {
                    host.Controls.Add(panel);
                    panel.Controls.Add(view);
                    host.Show();
                    view.SetSnap(false);
                    NativeMethods.SendMessage(view.Handle, 0x1000 + 53, IntPtr.Zero, new IntPtr(cell | (cell << 16)));
                    view.SetWorkArea(new Rectangle(0, 0, 1280, 520));
                    view.Items[0].Position = new Point(cell * 2 + 8, cell * 1 + 8);
                    view.Items[1].Position = new Point(cell * 3 + 8, cell * 1 + 8);
                    view.Items[2].Position = new Point(cell * 0 + 8, cell * 0 + 8);
                    view.SetSnap(true);

                    Check(controller.BindHandles(host.Handle, panel.Handle, view.Handle), "Bind private ListView.");
                    typeof(DesktopIconController).GetField("_shellView", Instance).SetValue(controller, new DesktopShellView(view));
                    var icons = controller.GetAllIcons();
                    var grid = controller.GetGridMetrics(icons);

                    var cfg = new AppConfig();
                    var iconFence = new FenceConfig
                    {
                        Id = "ic-f", Title = "常用", OuterCol = 1, OuterRow = 0, OuterCols = 4, OuterRows = 3,
                        MemberIconIds = new List<string> { icons[0].Identity, icons[1].Identity }
                    };
                    cfg.Fences.Add(iconFence);

                    var mgr = (FenceManager)FormatterServices.GetUninitializedObject(typeof(FenceManager));
                    typeof(FenceManager).GetField("<Config>k__BackingField", Instance).SetValue(mgr, cfg);
                    typeof(FenceManager).GetField("_controller", Instance).SetValue(mgr, controller);
                    typeof(FenceManager).GetField("_attachedGeneration", Instance).SetValue(mgr, controller.HostGeneration);
                    typeof(FenceManager).GetField("_knownIconCells", Instance).SetValue(mgr, new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase));
                    typeof(FenceManager).GetField("_sessionClock", Instance).SetValue(mgr, System.Diagnostics.Stopwatch.StartNew());
                    typeof(FenceManager).GetField("_membership", Instance).SetValue(mgr, new DesktopMembership());
                    typeof(FenceManager).GetField("_desktopMenu", Instance).SetValue(mgr, new DesktopMenuPlacement());
                    typeof(FenceManager).GetField("_recentContextPlacements", Instance).SetValue(mgr,
                        Activator.CreateInstance(typeof(FenceManager).GetField("_recentContextPlacements", Instance).FieldType, true));
                    typeof(FenceManager).GetField("_forms", Instance).SetValue(mgr, new Dictionary<string, FenceChromeForm>());
                    typeof(FenceManager).GetField("_exiting", Instance).SetValue(mgr, true);

                    var area = new Rectangle(0, 0, 18, 7);
                    var calCard = mgr.CreateWidgetCard(CardKinds.Calendar, grid, new[] { area }, area, icons, 7, 0, 5, 4, false);
                    Check(calCard != null && calCard.IsWidgetCard && calCard.CardKind == CardKinds.Calendar &&
                          calCard.OuterCol == 7 && calCard.OuterRow == 0,
                        "CreateWidgetCard must place calendar card at clean icon-free spot.");

                    // Manually drag loose icon (0,0) directly onto calendar widget's interior (9, 2):
                    // Widget card MUST NEVER adopt the icon and MUST expel it outside!
                    var loose = icons[2];
                    var gesture = new DesktopDragGesture();
                    typeof(FenceManager).GetField("_desktopDrag", Instance).SetValue(mgr, gesture);
                    Point pressPt = new Point(loose.IconBounds.Left + 8, loose.IconBounds.Top + 8);
                    Point dropInsideWidget = new Point(grid.OriginX + 9 * cell + 20, grid.OriginY + 2 * cell + 20);
                    gesture.Begin(pressPt, icons);
                    gesture.Release(dropInsideWidget, true, new Size(4, 4), 100);
                    view.SetSnap(false);
                    view.Items[2].Position = new Point(cell * 9 + 8, cell * 2 + 8);
                    view.Items[2].Selected = true;
                    view.SetSnap(true);

                    typeof(FenceManager).GetField("_exiting", Instance).SetValue(mgr, false);
                    try
                    {
                        typeof(FenceManager).GetMethod("EnforceAllRules", Instance).Invoke(mgr, new object[] { true, false, false });
                    }
                    finally
                    {
                        typeof(FenceManager).GetField("_exiting", Instance).SetValue(mgr, true);
                        string cfgFile = AppConfig.GetConfigPath();
                        if (cfgFile.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase))
                        {
                            if (File.Exists(cfgFile)) File.Delete(cfgFile);
                            string bakFile = AppConfig.GetBackupPath(cfgFile);
                            if (File.Exists(bakFile)) File.Delete(bakFile);
                        }
                    }

                    Check(calCard.MemberIconIds.Count == 0,
                        "Dropping a desktop icon inside a widget card must NEVER absorb it into MemberIconIds!");
                    var looseAfter = controller.GetAllIcons().Single(x => x.Identity == loose.Identity);
                    Check(!calCard.IsInRequiredFootprint(looseAfter.GridCol(grid), looseAfter.GridRow(grid)),
                        "Desktop icon dropped onto a widget card must be expelled outside the widget's required footprint! Got (" +
                        looseAfter.GridCol(grid) + "," + looseAfter.GridRow(grid) + ")");

                    // Multi-screen display switch preserves widget CardKind & WidgetData intact
                    calCard.WidgetData.CalendarNotes["2026-12-01"] = "切换保留";
                    var largeAreas = new[] { new Rectangle(0, 0, 24, 12) };
                    var smallAreas = new[] { new Rectangle(0, 0, 14, 8) };
                    DisplayProfileManager.CaptureCurrentProfile(cfg, largeAreas, controller.GetAllIcons(), grid, true);
                    bool createdSmall;
                    DisplayProfileManager.SwitchOrAdaptProfile(cfg, smallAreas, grid, 1f, out createdSmall);
                    Check(createdSmall && calCard.IsWidgetCard && calCard.WidgetData.CalendarNotes["2026-12-01"] == "切换保留" &&
                          MonitorGrid.ContainsFence(smallAreas[0], new Rectangle(calCard.OuterCol, calCard.OuterRow, calCard.OuterCols, calCard.OuterRows)),
                        "Display profile switch must adapt widget card cleanly onto small screen while preserving WidgetData.");
                    bool createdLarge;
                    DisplayProfileManager.SwitchOrAdaptProfile(cfg, largeAreas, grid, 1f, out createdLarge);
                    Check(!createdLarge && calCard.OuterCol == 7 && calCard.OuterRow == 0,
                        "Returning to large screen must restore widget card's exact original position.");
                }
            });
        }

        private static void CheckInlineTextPopupGeometryAndStyle()
        {
            var lightTheme = FenceTheme.Resolve("liquid_clear");
            var darkTheme = FenceTheme.Resolve("liquid_obsidian");

            // Single-line rename pill requested at short height (26px, well below Win32 SM_CYMIN ~39-48px):
            // WM_GETMINMAXINFO override MUST preserve exact height (zero dangling bottom blank strip!)
            using (var font = new Font("Microsoft YaHei UI", 13.5f, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var popup = new InlineTextPopupForm(new Rectangle(120, 120, 260, 26), "工具", font, lightTheme, 1f, false))
            {
                popup.Show();
                Application.DoEvents();
                Check(popup.Height == 26 && popup.ClientSize.Height == 26,
                    "Single-line InlineTextPopupForm must keep exact requested height (26px) without Win32 SM_CYMIN inflation! Got H=" +
                    popup.Height + " ClientH=" + popup.ClientSize.Height);
                Check(popup.InputBox.BorderStyle == BorderStyle.None,
                    "InlineTextPopupForm InputBox must be borderless (no harsh black FixedSingle box).");
                Check(popup.InputBox.BackColor == popup.BackColor,
                    "InputBox BackColor must match pill fill seamlessly.");
                int centerErr = Math.Abs((popup.InputBox.Top + popup.InputBox.Bottom) - popup.ClientSize.Height);
                Check(popup.InputBox.Top >= 2 && popup.InputBox.Bottom <= popup.ClientSize.Height - 1 && centerErr <= 2,
                    "InputBox must be vertically centered inside the pill without leaving a bottom blank bar! Box=" +
                    popup.InputBox.Bounds + " Client=" + popup.ClientSize);
                Check(popup.InputBox.Left >= 8 && (popup.ClientSize.Width - popup.InputBox.Right) >= 8,
                    "InputBox must have comfortable horizontal inner padding inside the pill! Box=" + popup.InputBox.Bounds);
                popup.Close();
            }

            // Dark-theme multiline note popup
            using (var font = new Font("Microsoft YaHei UI", 12.5f, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var notePopup = new InlineTextPopupForm(new Rectangle(140, 140, 240, 96), "多行便签", font, darkTheme, 1f, true))
            {
                notePopup.Show();
                Application.DoEvents();
                Check(notePopup.Height == 96 && notePopup.InputBox.Multiline && notePopup.InputBox.BorderStyle == BorderStyle.None,
                    "Multiline InlineTextPopupForm must preserve exact height and borderless styling.");
                Check(notePopup.InputBox.ForeColor.R > 200 && notePopup.BackColor.R < 60,
                    "Dark theme inline popup must render high-contrast light text on dark frosted pill.");
                notePopup.Close();
            }
        }

        private static void CheckMinSizeProtectionAndCompactLayouts(string dir)
        {
            // 1. Per-widget minimum protected sizes (Note protected at 4x3 so double-flush width remains >= 128 DIP!)
            Check(CardKinds.GetMinGridSize(CardKinds.Calendar) == new Size(4, 4), "Calendar must require minimum 4x4 outer cells.");
            Check(CardKinds.GetMinGridSize(CardKinds.Todo) == new Size(4, 3), "Todo must require minimum 4x3 outer cells.");
            Check(CardKinds.GetMinGridSize(CardKinds.Note) == new Size(4, 3), "Note must require minimum 4x3 outer cells so double-flush stays readable.");
            Check(CardKinds.GetMinGridSize(CardKinds.Clock) == new Size(3, 3), "Clock must support compact 3x3.");
            Check(CardKinds.GetMinGridSize(CardKinds.Countdown) == new Size(3, 3), "Countdown must support compact 3x3.");
            Check(CardKinds.GetMinGridSize(CardKinds.SysMon) == new Size(3, 3), "SysMon must support compact 3x3.");
            Check(CardKinds.GetMinGridSize(CardKinds.Icons) == new Size(3, 3), "Icons fence must remain 3x3.");

            // 1b. Double-flush pixel-aware minimum size protection:
            // When sandwiched between left & right neighbors, sidePad disappears -> width = InnerCols * CellWidth!
            var stdGrid = new DesktopGridMetrics { OriginX = 0, OriginY = 0, CellWidth = 76, CellHeight = 100 };
            Check(CardKinds.GetEffectiveMinGridSize(CardKinds.Calendar, stdGrid, 1f, true, true) == new Size(4, 4),
                "At 76px cell width, double-flush 4x4 calendar (152px >= 144px) stays 4x4.");
            Check(CardKinds.GetEffectiveMinGridSize(CardKinds.Clock, stdGrid, 1f, true, true) == new Size(3, 3),
                "At 76px cell width, double-flush 3x3 clock (76px >= 68px) stays 3x3.");

            var tightGrid = new DesktopGridMetrics { OriginX = 0, OriginY = 0, CellWidth = 66, CellHeight = 96 };
            Check(CardKinds.GetEffectiveMinGridSize(CardKinds.Calendar, tightGrid, 1f, false, false) == new Size(4, 4),
                "At 66px cell width, spacious 4x4 calendar (174px >= 144px) allows 4x4.");
            Check(CardKinds.GetEffectiveMinGridSize(CardKinds.Calendar, tightGrid, 1f, true, true) == new Size(5, 4),
                "At 66px cell width, double-flush 4x4 calendar (132px < 144px) MUST protect at 5x4!");

            var ultraTightGrid = new DesktopGridMetrics { OriginX = 0, OriginY = 0, CellWidth = 60, CellHeight = 96 };
            Check(CardKinds.GetEffectiveMinGridSize(CardKinds.Clock, ultraTightGrid, 1f, false, false) == new Size(3, 3),
                "At 60px cell width, spacious 3x3 clock (98px >= 68px) allows 3x3.");
            Check(CardKinds.GetEffectiveMinGridSize(CardKinds.Clock, ultraTightGrid, 1f, true, true) == new Size(4, 3),
                "At 60px cell width, double-flush 3x3 clock (60px < 68px) MUST protect at 4x3!");

            // 2. MonitorGrid.Resize enforces minimum size on ALL edges & diagonals
            var area = new Rectangle(0, 0, 18, 9);
            var calStart = new Rectangle(2, 1, 5, 5);
            var calMin = CardKinds.GetMinGridSize(CardKinds.Calendar);
            var calShrunkBR = MonitorGrid.Resize(calStart, area, -4, -4, false, false, true, true, new[] { area }, calMin.Width, calMin.Height);
            Check(calShrunkBR.Width == 4 && calShrunkBR.Height == 4,
                "Calendar resize from bottom-right must clamp at 4x4! Got " + calShrunkBR);
            var calShrunkTL = MonitorGrid.Resize(calStart, area, 4, 4, true, true, false, false, new[] { area }, calMin.Width, calMin.Height);
            Check(calShrunkTL.Width == 4 && calShrunkTL.Height == 4 && calShrunkTL.Right == calStart.Right && calShrunkTL.Bottom == calStart.Bottom,
                "Calendar resize from top-left must clamp at 4x4 preserving opposite edges! Got " + calShrunkTL);

            var todoMin = CardKinds.GetMinGridSize(CardKinds.Todo);
            var todoShrunk = MonitorGrid.Resize(calStart, area, -4, -4, false, false, true, true, new[] { area }, todoMin.Width, todoMin.Height);
            Check(todoShrunk.Width == 4 && todoShrunk.Height == 3,
                "Todo resize must clamp width at 4 while allowing height down to 3! Got " + todoShrunk);

            var clockMin = CardKinds.GetMinGridSize(CardKinds.Clock);
            var clockShrunk = MonitorGrid.Resize(calStart, area, -4, -4, false, false, true, true, new[] { area }, clockMin.Width, clockMin.Height);
            Check(clockShrunk.Width == 3 && clockShrunk.Height == 3,
                "Clock resize must allow shrinking all the way to compact 3x3! Got " + clockShrunk);

            // 3. AppConfig.Load enforces minimum protection on undersized persisted widget configs
            string cfgPath = Path.Combine(dir, "widget_minsize_guard.json");
            var undersizedCfg = new AppConfig();
            undersizedCfg.Fences.Add(new FenceConfig { Id = "c1", CardKind = CardKinds.Calendar, OuterCols = 3, OuterRows = 3 });
            undersizedCfg.Fences.Add(new FenceConfig { Id = "t1", CardKind = CardKinds.Todo, OuterCols = 3, OuterRows = 3 });
            undersizedCfg.Fences.Add(new FenceConfig { Id = "k1", CardKind = CardKinds.Clock, OuterCols = 3, OuterRows = 3 });
            undersizedCfg.Save(cfgPath);
            var loadedGuard = AppConfig.Load(cfgPath);
            Check(loadedGuard.Fences[0].OuterCols == 4 && loadedGuard.Fences[0].OuterRows == 4,
                "AppConfig.Load must clamp undersized Calendar (3x3) up to minimum 4x4.");
            Check(loadedGuard.Fences[1].OuterCols == 4 && loadedGuard.Fences[1].OuterRows == 3,
                "AppConfig.Load must clamp undersized Todo (3x3) up to minimum 4x3.");
            Check(loadedGuard.Fences[2].OuterCols == 3 && loadedGuard.Fences[2].OuterRows == 3,
                "AppConfig.Load must keep valid compact Clock (3x3).");

            // 4. FindIconFreeFencePlacement respects widget minimum size (never squashes Calendar into a 3x3 hole)
            var tinyGrid = new DesktopGridMetrics { OriginX = 0, OriginY = 0, CellWidth = 90, CellHeight = 100 };
            var smallMonitor = new Rectangle(0, 0, 10, 6);
            var occupied = new HashSet<long>();
            // Leave ONLY an interior 3x3 outer hole free at col=2..4, row=1..3 (surrounded by icons on all 4 sides):
            // 3x3 compact cards fit cleanly at (2,1,3,3), whereas Todo (min 4x3) and Calendar (min 4x4) must NOT fit!
            for (int r = 0; r < 6; r++)
                for (int c = 0; c < 10; c++)
                    if (!(c >= 2 && c <= 4 && r >= 1 && r <= 3))
                        occupied.Add((((long)c) << 32) | (uint)r);
            var fitClock = FenceManager.FindIconFreeFencePlacement(
                new FenceConfig[0], occupied, new[] { smallMonitor }, smallMonitor, new Point(2, 1),
                CardKinds.GetDefaultGridSize(CardKinds.Clock), tinyGrid, 1f, CardKinds.GetMinGridSize(CardKinds.Clock));
            Check(!fitClock.IsEmpty && fitClock.Width == 3 && fitClock.Height == 3,
                "Compact 3x3 widget (Clock) must fit cleanly into a 3x3 icon-free slot. Got " + fitClock);
            var fitTodo = FenceManager.FindIconFreeFencePlacement(
                new FenceConfig[0], occupied, new[] { smallMonitor }, smallMonitor, new Point(2, 1),
                CardKinds.GetDefaultGridSize(CardKinds.Todo), tinyGrid, 1f, CardKinds.GetMinGridSize(CardKinds.Todo));
            Check(fitTodo.IsEmpty,
                "Todo (min 4x3) must NOT be squashed into a 3x3 hole! Got " + fitTodo);
            var fitCal = FenceManager.FindIconFreeFencePlacement(
                new FenceConfig[0], occupied, new[] { smallMonitor }, smallMonitor, new Point(2, 1),
                CardKinds.GetDefaultGridSize(CardKinds.Calendar), tinyGrid, 1f, CardKinds.GetMinGridSize(CardKinds.Calendar));
            Check(fitCal.IsEmpty,
                "Calendar (min 4x4) must NOT be squashed into a 3x3 hole! Got " + fitCal);

            // 5. DisplayProfileManager preserves minimum widget size when adapting onto crowded smaller screen
            var switchCfg = new AppConfig();
            switchCfg.Fences.Add(new FenceConfig { Id = "w-cal", CardKind = CardKinds.Calendar, OuterCol = 1, OuterRow = 0, OuterCols = 5, OuterRows = 4 });
            switchCfg.Fences.Add(new FenceConfig { Id = "w-todo", CardKind = CardKinds.Todo, OuterCol = 7, OuterRow = 0, OuterCols = 5, OuterRows = 4 });
            switchCfg.Fences.Add(new FenceConfig { Id = "w-fill", CardKind = CardKinds.Icons, OuterCol = 13, OuterRow = 0, OuterCols = 4, OuterRows = 4 });
            var bigArea = new[] { new Rectangle(0, 0, 20, 8) };
            var tightArea = new[] { new Rectangle(0, 0, 9, 5) };
            DisplayProfileManager.CaptureCurrentProfile(switchCfg, bigArea, new List<DesktopIconInfo>(), tinyGrid, true);
            bool createdTight;
            DisplayProfileManager.SwitchOrAdaptProfile(switchCfg, tightArea, tinyGrid, 1f, out createdTight);
            Check(switchCfg.Fences[0].OuterCols >= 4 && switchCfg.Fences[0].OuterRows >= 4,
                "Display profile adaptation must keep Calendar >= 4x4! Got " + switchCfg.Fences[0].OuterCols + "x" + switchCfg.Fences[0].OuterRows);
            Check(switchCfg.Fences[1].OuterCols >= 4 && switchCfg.Fences[1].OuterRows >= 3,
                "Display profile adaptation must keep Todo >= 4x3! Got " + switchCfg.Fences[1].OuterCols + "x" + switchCfg.Fences[1].OuterRows);

            // 6. Responsive compact rendering & hit-region bounds checks across small card sizes
            var theme = FenceTheme.Resolve("liquid_clear");
            Action<string, Size, Action<WidgetCardData>> assertCleanRender = (kind, bodySz, setup) =>
            {
                var fc = new FenceConfig { CardKind = kind, Title = CardKinds.GetDefaultTitle(kind), WidgetData = WidgetCardData.CreateStarterData(kind) };
                if (setup != null) setup(fc.WidgetData);
                var st = new WidgetRuntimeState();
                Rectangle bodyR = new Rectangle(0, 0, bodySz.Width, bodySz.Height);
                using (var bmp = new Bitmap(bodySz.Width, bodySz.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    DesktopWidgetRenderer.DrawWidgetBody(g, fc, bodyR, theme, 1f, st);
                    bool anyPixel = false;
                    for (int y = 0; y < bmp.Height && !anyPixel; y += 3)
                        for (int x = 0; x < bmp.Width; x += 3)
                            if (bmp.GetPixel(x, y).A > 0) { anyPixel = true; break; }
                    Check(anyPixel, "Compact render produced empty canvas for " + kind + " at " + bodySz);
                }
                foreach (var hit in st.HitRegions)
                {
                    Check(hit.Bounds.Width > 0 && hit.Bounds.Height > 0 &&
                          hit.Bounds.Left >= bodyR.Left - 6 && hit.Bounds.Right <= bodyR.Right + 6 &&
                          hit.Bounds.Top >= bodyR.Top - 6 && hit.Bounds.Bottom <= bodyR.Bottom + 6,
                        "Hit region escaped card bounds for " + kind + " at " + bodySz + ": " + hit.Action + " " + hit.Bounds);
                }
            };

            // Double-flush 3x3 (72x104 -> 64px inner!), single-flush 3x3 (96x104), 4x3 wide-short (176x104), 3x4 narrow-tall (72x204)
            Size[] compact3x3Sizes = new[] { new Size(72, 104), new Size(96, 104), new Size(176, 104), new Size(72, 204) };
            foreach (var sz in compact3x3Sizes)
            {
                assertCleanRender(CardKinds.Clock, sz, d => d.ClockMode = "clock");
                assertCleanRender(CardKinds.Clock, sz, d => d.ClockMode = "pomodoro");
                assertCleanRender(CardKinds.Countdown, sz, null);
                assertCleanRender(CardKinds.SysMon, sz, null);
            }
            // Note & Todo at double-flush minimum 4x3 (144x104)
            assertCleanRender(CardKinds.Note, new Size(144, 104), null);
            assertCleanRender(CardKinds.Todo, new Size(144, 104), null);
            // Calendar at double-flush minimum 4x4 (144x192): verify all 42 days & non-overlapping nav buttons (on Today & away from Today)
            {
                var calCfg = new FenceConfig { CardKind = CardKinds.Calendar, Title = "日历", WidgetData = new WidgetCardData() };
                var calSt = new WidgetRuntimeState();
                Rectangle calBody = new Rectangle(0, 0, 144, 192);
                using (var bmp = new Bitmap(calBody.Width, calBody.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                {
                    DesktopWidgetRenderer.DrawWidgetBody(g, calCfg, calBody, theme, 1f, calSt);
                }
                Check(calSt.HitRegions.Count(h => h.Action == "cal_day") == 42, "Double-flush 4x4 calendar must render all 42 day cells.");
                Check(!calSt.HitRegions.Any(h => h.Action == "cal_today"), "Double-flush 4x4 calendar on Today must hide '今天' button.");
                var prevOnToday = calSt.HitRegions.Single(h => h.Action == "cal_prev").Bounds;
                var nextOnToday = calSt.HitRegions.Single(h => h.Action == "cal_next").Bounds;
                Check(prevOnToday.Right <= nextOnToday.Left && nextOnToday.Right <= calBody.Right,
                    "Double-flush 4x4 calendar paired nav arrows must never overlap or clip!");

                // Away from Today: '今天' button appears in its own separate spot left of paired arrows without clipping
                calSt.SelectedDate = DateTime.Today.AddDays(1);
                using (var bmp = new Bitmap(calBody.Width, calBody.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                {
                    DesktopWidgetRenderer.DrawWidgetBody(g, calCfg, calBody, theme, 1f, calSt);
                }
                var todayH = calSt.HitRegions.Single(h => h.Action == "cal_today").Bounds;
                var prevH = calSt.HitRegions.Single(h => h.Action == "cal_prev").Bounds;
                var nextH = calSt.HitRegions.Single(h => h.Action == "cal_next").Bounds;
                Check(todayH.Left >= calBody.Left && todayH.Right < prevH.Left && prevH.Right <= nextH.Left && nextH.Right <= calBody.Right,
                    "Double-flush 4x4 calendar nav buttons ('今天' + paired arrows) must never overlap or clip!");
            }
        }

        private static void CheckAccentOpacityWinDAndInsertion(string dir)
        {
            // 1. Default follow-system accent color, formal preset names, & custom hex / persistence
            Color sysAccent = NativeMethods.GetSystemAccentColor();
            var defTheme = FenceTheme.Resolve("liquid_clear");
            Check(defTheme.AccentColor == sysAccent,
                "Default accent color must follow Windows system accent! Got " + defTheme.AccentColor + ", expected " + sysAccent);
            Check(FenceTheme.AccentPresetList.All(p => !p.Name.Contains("支付宝") && !string.Equals(p.Value, "#1677FF", StringComparison.OrdinalIgnoreCase)),
                "Alipay Blue (#1677FF) must be removed from preset accent colors.");
            Check(FenceTheme.NormalizeAccentSetting("system") == "",
                "Legacy 'system' accent token must normalize cleanly to '' (follow system default).");
            var coralTheme = FenceTheme.Resolve("liquid_clear", "#F97316");
            Check(coralTheme.AccentColor == Color.FromArgb(249, 115, 22),
                "Custom hex accent color must override default system accent.");
            var badFallback = FenceTheme.Resolve("liquid_obsidian", "not-a-color");
            Check(badFallback.AccentColor == sysAccent,
                "Invalid accent hex must safely fall back to Windows system accent.");

            // 2. Smooth 0%-100% opacity/transparency model, legacy migration, and zero-HWND inline Acrylic slider
            var legacyIcon = new FenceConfig { CardKind = CardKinds.Icons, BackdropOpacity = 1.0 };
            Check(legacyIcon.EffectiveOpacityPercent == 30 && legacyIcon.EffectiveTransparencyPercent == 70,
                "Legacy icon fence BackdropOpacity=1.0 must map to Opacity=30% / Transparency=70%.");
            var legacyWidget = new FenceConfig { CardKind = CardKinds.Calendar, BackdropOpacity = 1.0 };
            Check(legacyWidget.EffectiveOpacityPercent == 60 && legacyWidget.EffectiveTransparencyPercent == 40,
                "Legacy widget BackdropOpacity=1.0 must map to Opacity=60% / Transparency=40%.");
            legacyIcon.SetOpacityPercent(73);
            Check(legacyIcon.EffectiveOpacityPercent == 73 && legacyIcon.GlassOpacityPercent == 73 && legacyIcon.EffectiveTransparencyPercent == 27,
                "SetOpacityPercent must store exact 0-100% and report complementary EffectiveTransparencyPercent.");
            legacyIcon.SetTransparencyPercent(100);
            Check(legacyIcon.EffectiveTransparencyPercent == 100 && legacyIcon.EffectiveOpacityPercent == 0,
                "100% Transparency must mean completely transparent (Opacity=0).");
            legacyIcon.SetTransparencyPercent(0);
            Check(legacyIcon.EffectiveTransparencyPercent == 0 && legacyIcon.EffectiveOpacityPercent == 100,
                "0% Transparency must mean completely opaque/solid (Opacity=100).");
            legacyIcon.SetOpacityPercent(140);
            Check(legacyIcon.EffectiveOpacityPercent == 100, "SetOpacityPercent must clamp upper bound at 100%.");
            legacyIcon.SetOpacityPercent(-12);
            Check(legacyIcon.EffectiveOpacityPercent == 0, "SetOpacityPercent must clamp lower bound at 0%.");

            string prefPath = Path.Combine(dir, "accent_opacity_persist.json");
            var prefCfg = new AppConfig();
            var pf = new FenceConfig { Id = "p1", CardKind = CardKinds.Todo, AccentColorHex = "#6366F1" };
            pf.SetOpacityPercent(42);
            prefCfg.Fences.Add(pf);
            prefCfg.Save(prefPath);
            var prefLoaded = AppConfig.Load(prefPath);
            Check(prefLoaded.Fences[0].AccentColorHex == "#6366F1" && prefLoaded.Fences[0].EffectiveOpacityPercent == 42,
                "AccentColorHex and GlassOpacityPercent must persist cleanly across Save/Load.");

            // 2b. Unified global theme, accent color, and opacity apply to ALL fences/cards AND newly created cards!
            var champagneDef = FenceTheme.Resolve("liquid_champagne", "");
            Check(champagneDef.AccentColor == sysAccent,
                "Default accent color must consistently follow Windows system accent across all glass themes.");

            var uniCfg = new AppConfig();
            uniCfg.Fences.Add(new FenceConfig { Id = "u1", CardKind = CardKinds.Icons, OuterCol = 0, OuterRow = 0, OuterCols = 4, OuterRows = 4, ThemeId = "liquid_clear" });
            uniCfg.Fences.Add(new FenceConfig { Id = "u2", CardKind = CardKinds.Calendar, OuterCol = 5, OuterRow = 0, OuterCols = 5, OuterRows = 5, ThemeId = "liquid_aqua" });
            var uniMgr = (FenceManager)FormatterServices.GetUninitializedObject(typeof(FenceManager));
            typeof(FenceManager).GetField("<Config>k__BackingField", Instance).SetValue(uniMgr, uniCfg);
            typeof(FenceManager).GetField("_forms", Instance).SetValue(uniMgr, new Dictionary<string, FenceChromeForm>());
            typeof(FenceManager).GetField("_exiting", Instance).SetValue(uniMgr, true); // avoid touching real config path

            uniMgr.ApplyThemeToAll("liquid_obsidian");
            Check(uniMgr.GetGlobalTransparencyPercent() == FenceTheme.GetRecommendedTransparencyPercent("liquid_obsidian") &&
                  uniCfg.Fences.All(x => x.EffectiveTransparencyPercent == 35),
                "Switching theme to liquid_obsidian must automatically sync transparency to its recommended optimal value (35%)!");
            uniMgr.ApplyAccentColorToAll("#10B981");
            uniMgr.ApplyTransparencyPercentToAll(45, false);
            Check(uniCfg.GlobalThemeId == "liquid_obsidian" &&
                  uniCfg.GlobalAccentColorHex == "#10B981" &&
                  uniCfg.GlobalOpacityPercent == 55 &&
                  uniMgr.GetGlobalTransparencyPercent() == 45 &&
                  uniCfg.Fences.All(x => x.ThemeId == "liquid_obsidian" && x.AccentColorHex == "#10B981" && x.EffectiveOpacityPercent == 55 && x.EffectiveTransparencyPercent == 45),
                "Global ApplyThemeToAll / ApplyAccentColorToAll / ApplyTransparencyPercentToAll must unify every icon fence and widget card together!");

            // Newly created icon fences and widget cards must inherit the active global appearance automatically
            var uniGrid = new DesktopGridMetrics { OriginX = 0, OriginY = 0, CellWidth = 80, CellHeight = 100 };
            var uniAreas = new[] { new Rectangle(0, 0, 20, 10) };
            var newIconFence = uniMgr.CreateNewFence(uniGrid, uniAreas, uniAreas[0], new List<DesktopIconInfo>(), 11, 0, 4, 4, false);
            var newWidget = uniMgr.CreateWidgetCard(CardKinds.Todo, uniGrid, uniAreas, uniAreas[0], new List<DesktopIconInfo>(), 11, 5, 4, 4, false);
            Check(newIconFence != null && newIconFence.ThemeId == "liquid_obsidian" && newIconFence.AccentColorHex == "#10B981" && newIconFence.EffectiveOpacityPercent == 55,
                "Newly created icon fence must automatically inherit unified global theme, accent color, and opacity!");
            Check(newWidget != null && newWidget.ThemeId == "liquid_obsidian" && newWidget.AccentColorHex == "#10B981" && newWidget.EffectiveOpacityPercent == 55,
                "Newly created widget card must automatically inherit unified global theme, accent color, and opacity!");

            string uniPath = Path.Combine(dir, "global_appearance_persist.json");
            uniCfg.Save(uniPath);
            var uniLoaded = AppConfig.Load(uniPath);
            Check(uniLoaded.GlobalThemeId == "liquid_obsidian" &&
                  uniLoaded.GlobalAccentColorHex == "#10B981" &&
                  uniLoaded.GlobalOpacityPercent == 55 &&
                  uniLoaded.Fences.Count == 4 &&
                  uniLoaded.Fences.All(x => x.ThemeId == "liquid_obsidian" && x.AccentColorHex == "#10B981" && x.EffectiveOpacityPercent == 55),
                "Unified global appearance settings must persist cleanly across Save/Load for all cards!");

            // 2c. Win11 native MenuFlyout layout (full-row hit-test bounds, exact GDI+ width, 33 DIP rows, Acrylic glaze DIB paint) across 100%, 125%, 150% DPI
            foreach (float testDpi in new[] { 1.0f, 1.25f, 1.5f })
            {
                using (var trayMenu = uniMgr.BuildTrayContextMenu(testDpi, true, sysAccent))
                {
                    var acrylicMeta = trayMenu as IWin11AcrylicMenu;
                    Check(acrylicMeta != null && acrylicMeta.ShowCheckColumn,
                        "Tray menu must be a Win11AcrylicMenu using 2-column ([check][icon][label]) layout.");
                    trayMenu.CreateControl();
                    acrylicMeta.ApplyUnifiedLayout();
                    int textX = Win11MenuRenderer.GetTextStartX(true, testDpi);
                    int expRowH = (int)Math.Round(33 * testDpi);
                    foreach (ToolStripItem item in trayMenu.Items)
                    {
                        var mi = item as ToolStripMenuItem;
                        if (mi == null) continue;
                        int rightPad = Win11MenuRenderer.GetRightPadding(mi.HasDropDownItems, testDpi);
                        int gdiPlusW = Win11MenuSurfacePainter.MeasureItemTextWidthGdiPlus(mi.Text, trayMenu.Font);
                        Check(mi.Height == expRowH,
                            "Win11 menu row height must match 33 DIP at DPI=" + testDpi + ": got " + mi.Height + " expected " + expRowH);
                        Check(mi.Bounds.X == 0 && mi.Bounds.Width == trayMenu.ClientSize.Width,
                            "Every Win11MenuItem MUST span full menu width (no short hover/hit-test gaps!): " + mi.Text + " bounds=" + mi.Bounds + " menuW=" + trayMenu.ClientSize.Width);
                        var rightEdgeHit = trayMenu.GetItemAt(new Point(trayMenu.ClientSize.Width - 6, mi.Bounds.Top + mi.Bounds.Height / 2));
                        Check(rightEdgeHit == mi,
                            "Hovering/clicking far-right edge (over '>' chevron) must hit-test the exact item: " + mi.Text);
                        Check(mi.Width >= textX + gdiPlusW + rightPad,
                            "Tray menu item clipped under GDI+ at DPI=" + testDpi + ": " + mi.Text + " (w=" + mi.Width + ", need=" + (textX + gdiPlusW + rightPad) + ")");
                        if (mi.HasDropDownItems && mi.DropDown is IWin11AcrylicMenu)
                        {
                            var subDd = (ToolStripDropDownMenu)mi.DropDown;
                            var subMeta = (IWin11AcrylicMenu)mi.DropDown;
                            subDd.CreateControl();
                            subMeta.ApplyUnifiedLayout();
                            Check(subDd.ClientSize == subDd.Size,
                                "WM_NCCALCSIZE(0) must keep Win11AcrylicDropDown ClientSize == Size with zero NC inset.");
                            foreach (ToolStripItem subItem in subDd.Items)
                            {
                                var smi = subItem as ToolStripMenuItem;
                                if (smi == null) continue;
                                Check(smi.Bounds.X == 0 && smi.Bounds.Width == subDd.ClientSize.Width,
                                    "Submenu item must span full submenu width: " + smi.Text + " bounds=" + smi.Bounds + " subW=" + subDd.ClientSize.Width);
                                // Also verify 3rd-level nested submenus (e.g. 全局卡片风格 -> 液态玻璃 -> 7 colors)
                                if (smi.HasDropDownItems && smi.DropDown is IWin11AcrylicMenu)
                                {
                                    var deepDd = (ToolStripDropDownMenu)smi.DropDown;
                                    var deepMeta = (IWin11AcrylicMenu)smi.DropDown;
                                    deepDd.CreateControl();
                                    deepMeta.ApplyUnifiedLayout();
                                    Check(deepDd.ClientSize == deepDd.Size,
                                        "3rd-level nested Win11AcrylicDropDown must keep ClientSize == Size: " + smi.Text);
                                    foreach (ToolStripItem deepItem in deepDd.Items)
                                    {
                                        var dmi = deepItem as ToolStripMenuItem;
                                        if (dmi == null) continue;
                                        Check(dmi.Bounds.X == 0 && dmi.Bounds.Width == deepDd.ClientSize.Width,
                                            "3rd-level submenu item must span full width: " + dmi.Text);
                                    }
                                }
                            }
                        }
                    }
                    // Verify premultiplied ARGB menu painting writes luminous translucent acrylic glaze + opaque foreground text/icons
                    using (var dibBmp = new Bitmap(Math.Max(1, trayMenu.ClientSize.Width), Math.Max(1, trayMenu.ClientSize.Height), System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
                    using (var g = Graphics.FromImage(dibBmp))
                    using (var gf = new Font("Segoe Fluent Icons", 14f * testDpi, FontStyle.Regular, GraphicsUnit.Pixel))
                    {
                        g.Clear(Color.Transparent);
                        Win11MenuSurfacePainter.PaintMenu(g, trayMenu, true, sysAccent, testDpi, true, true, gf);
                        byte bgAlpha = dibBmp.GetPixel(0, 0).A;
                        Check(bgAlpha > 0 && bgAlpha < 210, "Acrylic menu background must keep luminous translucent glaze so live DWM Acrylic shines through! Got A=" + bgAlpha);
                        bool drewContent = false;
                        for (int y = 0; y < dibBmp.Height && !drewContent; y += 3)
                            for (int x = 0; x < dibBmp.Width; x += 3)
                                if (dibBmp.GetPixel(x, y).A > 235) { drewContent = true; break; }
                        Check(drewContent, "Win11MenuSurfacePainter must draw crisp opaque premultiplied text/icons onto the 32-bit DIB.");
                    }
                }
            }

            int lastSliderPct = -1;
            OpacitySliderMenuHost inlineHost;
            using (var hostMenu = Win11MenuRenderer.CreateWin11Menu(true, sysAccent, 1.25f))
            {
                var opSub = Win11MenuRenderer.CreateOpacitySubMenu(70, true, sysAccent, 1.25f, p => lastSliderPct = p, out inlineHost);
                hostMenu.Items.Add(opSub);
                hostMenu.CreateControl();
                ((IWin11AcrylicMenu)hostMenu).ApplyUnifiedLayout();
                // Zero-HWND Acrylic verification: submenu MUST NOT use ToolStripControlHost and must have zero visible child HWNDs!
                var sliderDd = opSub.DropDown as Win11AcrylicDropDown;
                Check(!typeof(ToolStripControlHost).IsAssignableFrom(inlineHost.GetType()),
                    "OpacitySliderMenuHost MUST be a windowless ToolStripItem (never ToolStripControlHost)!");
                Check(sliderDd != null && sliderDd.Controls.Cast<Control>().All(c => !c.Visible),
                    "Opacity slider submenu MUST have zero visible child HWNDs (windowless DIB paint prevents Win11 Acrylic edge gaps!).");
                sliderDd.CreateControl();
                sliderDd.ApplyUnifiedLayout();
                sliderDd.PerformLayout();
                var reqScrollProp = typeof(ToolStripDropDownMenu).GetProperty("RequiresScrollButtons", Instance);
                Check(reqScrollProp != null && !(bool)reqScrollProp.GetValue(sliderDd, null),
                    "Opacity slider submenu MUST NEVER activate RequiresScrollButtons (no spurious top/bottom ▲/▼ scroll arrows!).");
                Check(sliderDd.Controls.Cast<Control>().All(c => !c.Visible),
                    "Opacity slider submenu MUST keep all internal scroll controls hidden after PerformLayout.");
                Check(sliderDd.Size == inlineHost.SliderControl.Size,
                    "Opacity slider submenu must size edge-to-edge exactly to its windowless slider panel (got " + sliderDd.Size + " vs " + inlineHost.SliderControl.Size + ").");
                using (var testBmp = new Bitmap(sliderDd.Width, sliderDd.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
                using (var tg = Graphics.FromImage(testBmp))
                using (var gf = new Font("Segoe Fluent Icons", 14f * 1.25f, FontStyle.Regular, GraphicsUnit.Pixel))
                {
                    Win11MenuSurfacePainter.PaintMenu(tg, sliderDd, true, sysAccent, 1.25f, false, true, gf);
                    Color cornerPx = testBmp.GetPixel(0, 0);
                    Color innerTopPx = testBmp.GetPixel(10, 4);
                    Check(cornerPx.A == innerTopPx.A && cornerPx.R == innerTopPx.R && cornerPx.G == innerTopPx.G && cornerPx.B == innerTopPx.B,
                        "Acrylic slider submenu surface must be seamlessly uniform from edge (0,0) into interior (no exposed translucent border gap!).");
                }
                Rectangle initialOpBounds = opSub.Bounds;
                Size initialMenuSize = hostMenu.Size;
                var ctrl = inlineHost.SliderControl;
                Check(ctrl.CurrentPercent == 70 && ctrl.InputText == "70" && opSub.Text == "卡片透明度" && opSub.HintText == "70%",
                    "Inline transparency submenu must initialize slider, numeric input, and right-aligned hint badge in sync.");

                // v1.15.2: Commit-on-finish (NO live opacity jitter while typing!) + full cursor navigation (Left/Right/Home/End/Delete/Back/Insert/Escape)
                ctrl.SimulateNumericInput("78", false);
                Check(ctrl.IsEditingNumeric && ctrl.InputText == "78" && ctrl.CaretIndex == 2 &&
                      ctrl.CurrentPercent == 70 && lastSliderPct == -1 && (opSub.LiveHintText ?? opSub.HintText) == "70%",
                    "Typing digits in numeric box MUST edit buffer only without firing live opacity changes before finish!");
                Check(ctrl.HandleCommandKey(Keys.Left) && ctrl.CaretIndex == 1,
                    "Left arrow inside numeric input must move caret left (2 -> 1) and consume key.");
                Check(ctrl.HandleCommandKey(Keys.Left) && ctrl.CaretIndex == 0,
                    "Left arrow inside numeric input must move caret to start (1 -> 0).");
                Check(ctrl.HandleCommandKey(Keys.Right) && ctrl.CaretIndex == 1,
                    "Right arrow inside numeric input must move caret right (0 -> 1).");
                Check(ctrl.HandleCommandKey(Keys.Delete) && ctrl.InputText == "7" && ctrl.CaretIndex == 1 && ctrl.CurrentPercent == 70 && lastSliderPct == -1,
                    "Delete at caret must remove character to the right without firing live opacity changes.");
                Check(ctrl.HandleCommandKey(Keys.D5) && ctrl.InputText == "75" && ctrl.CaretIndex == 2 && ctrl.CurrentPercent == 70 && lastSliderPct == -1,
                    "Typing digit at caret must insert cleanly without firing live opacity changes.");
                Check(ctrl.HandleCommandKey(Keys.Home) && ctrl.CaretIndex == 0 && ctrl.HandleCommandKey(Keys.End) && ctrl.CaretIndex == 2,
                    "Home/End keys must move caret to start/end of input.");
                Check(ctrl.HandleCommandKey(Keys.Enter),
                    "Enter key must commit typed transparency value.");
                Check(!ctrl.IsEditingNumeric && ctrl.CurrentPercent == 75 && ctrl.InputText == "75" &&
                      lastSliderPct == 75 && opSub.LiveHintText == "75%" && opSub.Text == "卡片透明度",
                    "Committing numeric input on Enter MUST update opacity, LiveHintText, and keep opSub.Text untouched.");
                Check(opSub.Bounds == initialOpBounds && hostMenu.Size == initialMenuSize,
                    "Committing transparency MUST NEVER alter parent menu size or item Bounds while open!");

                // Escape cancels mid-edit without changing opacity
                ctrl.SimulateNumericInput("12", false);
                Check(ctrl.InputText == "12" && ctrl.CurrentPercent == 75 && lastSliderPct == 75,
                    "Uncommitted input '12' must not alter CurrentPercent.");
                Check(ctrl.HandleCommandKey(Keys.Escape) && !ctrl.IsEditingNumeric &&
                      ctrl.CurrentPercent == 75 && ctrl.InputText == "75" && lastSliderPct == 75,
                    "Escape must cancel numeric edit and restore previous value without firing callback.");

                // Mouse click inside NumBoxFrame: click 1 enters edit (select-all), click 2 on left/right places caret accurately, click blank area commits
                Rectangle nb = ctrl.NumBoxFrame;
                ctrl.HandleMouseDown(new MouseEventArgs(MouseButtons.Left, 1, nb.X + nb.Width / 2, nb.Y + nb.Height / 2, 0));
                Check(ctrl.IsEditingNumeric, "First click in numeric input box must enter numeric edit mode.");
                ctrl.HandleMouseDown(new MouseEventArgs(MouseButtons.Left, 1, nb.Left + 3, nb.Y + nb.Height / 2, 0));
                Check(ctrl.IsEditingNumeric && ctrl.CaretIndex == 0,
                    "Clicking left side of numeric input must position caret at index 0 (got " + ctrl.CaretIndex + ").");
                ctrl.HandleMouseDown(new MouseEventArgs(MouseButtons.Left, 1, nb.Right - 14, nb.Y + nb.Height / 2, 0));
                Check(ctrl.IsEditingNumeric && ctrl.CaretIndex == ctrl.InputText.Length,
                    "Clicking right side of digits must position caret at end (got " + ctrl.CaretIndex + ").");
                ctrl.HandleCommandKey(Keys.Back); // "75" -> "7"
                ctrl.HandleCommandKey(Keys.D2);   // "7" -> "72"
                Check(ctrl.InputText == "72" && ctrl.CurrentPercent == 75 && lastSliderPct == 75,
                    "Mouse-positioned Backspace+digit edit must still wait until finish to apply.");
                // Clicking empty space in slider panel commits cleanly!
                ctrl.HandleMouseDown(new MouseEventArgs(MouseButtons.Left, 1, 6, 6, 0));
                Check(!ctrl.IsEditingNumeric && ctrl.CurrentPercent == 72 && lastSliderPct == 72 && opSub.LiveHintText == "72%",
                    "Clicking outside input box on slider panel must commit typed transparency (72%).");

                // Closing dropdown commits pending numeric edit automatically
                ctrl.SimulateNumericInput("42", false);
                Check(ctrl.CurrentPercent == 72 && lastSliderPct == 72, "Pending '42' must not apply before blur/close.");
                ctrl.EndNumericEdit(true);
                Check(!ctrl.IsEditingNumeric && ctrl.CurrentPercent == 42 && lastSliderPct == 42 && opSub.LiveHintText == "42%",
                    "EndNumericEdit(true) on submenu close must commit typed transparency (42%).");

                ctrl.SetPercent(0, true);
                Check(ctrl.CurrentPercent == 0 && ctrl.InputText == "0" && lastSliderPct == 0 && opSub.LiveHintText == "0%",
                    "Setting submenu slider to 0% (solid opaque) must sync numeric input, callback, and LiveHintText.");
                ctrl.SetPercent(100, true);
                Check(ctrl.CurrentPercent == 100 && ctrl.InputText == "100" && lastSliderPct == 100 && opSub.LiveHintText == "100%",
                    "Setting submenu slider to 100% (pure transparent) must sync numeric input, callback, and LiveHintText.");
                Check(opSub.Bounds == initialOpBounds && hostMenu.Size == initialMenuSize,
                    "Full 0%..100% transparency sweep must preserve exact parent menu item Bounds and size!");

                // Verify outside-click hook lifecycle, menu-tree hit testing (root + open submenu), live Left/Right key routing, and WM_ACTIVATEAPP dismissal
                var acrylicMenu = (Win11AcrylicMenu)hostMenu;
                Check(!acrylicMenu.HasOutsideClickHook, "Outside-click hook must NOT be installed before menu opens.");
                acrylicMenu.Show(new Point(80, 80));
                Application.DoEvents();
                Check(acrylicMenu.Visible && acrylicMenu.HasOutsideClickHook,
                    "Open Win11AcrylicMenu must install its temporary outside-click dismissal hook.");
                Rectangle menuRect = acrylicMenu.Bounds;
                Check(Win11AcrylicMenu.IsPointInMenuTree(acrylicMenu, new Point(menuRect.Left + 10, menuRect.Top + 10)),
                    "IsPointInMenuTree must return true for clicks inside the root menu.");
                Check(!Win11AcrylicMenu.IsPointInMenuTree(acrylicMenu, new Point(menuRect.Right + 40, menuRect.Bottom + 40)),
                    "IsPointInMenuTree must return false for clicks outside the menu tree.");
                opSub.ShowDropDown();
                Application.DoEvents();
                Rectangle subRect = sliderDd.Bounds;
                Check(sliderDd.Visible && sliderDd.Controls.Cast<Control>().All(c => !c.Visible),
                    "Visible opacity slider submenu must STILL have zero visible scroll-arrow controls!");
                Check(Win11AcrylicMenu.IsPointInMenuTree(acrylicMenu, new Point(subRect.Left + 20, subRect.Top + 20)),
                    "IsPointInMenuTree must return true for clicks inside the open opacity submenu (so slider clicks never auto-dismiss!).");
                Check(!Win11AcrylicMenu.IsPointInMenuTree(acrylicMenu, new Point(subRect.Right + 50, subRect.Bottom + 50)),
                    "IsPointInMenuTree must return false outside both root menu and open submenu.");
                // Live ProcessCmdKey verification on open slider submenu: Left/Right must navigate caret without closing submenu!
                ctrl.SimulateNumericInput("35", false);
                var procCmd = typeof(Control).GetMethod("ProcessCmdKey", Instance);
                Message dummyMsg = new Message { HWnd = sliderDd.Handle, Msg = 0x0100 };
                object[] leftArgs = new object[] { dummyMsg, Keys.Left };
                bool handledLeft = (bool)procCmd.Invoke(sliderDd, leftArgs);
                Check(handledLeft && sliderDd.Visible && ctrl.CaretIndex == 1 && ctrl.CurrentPercent == 100,
                    "Live Win11AcrylicDropDown.ProcessCmdKey(Keys.Left) must move caret without closing submenu or applying mid-edit!");
                object[] rightArgs = new object[] { dummyMsg, Keys.Right };
                bool handledRight = (bool)procCmd.Invoke(sliderDd, rightArgs);
                Check(handledRight && sliderDd.Visible && ctrl.CaretIndex == 2,
                    "Live Win11AcrylicDropDown.ProcessCmdKey(Keys.Right) must move caret right without closing submenu!");
                // Simulate app deactivation (WM_ACTIVATEAPP wParam=0) -> menu closes AND commits pending '35'!
                NativeMethods.SendMessage(acrylicMenu.Handle, NativeMethods.WM_ACTIVATEAPP, IntPtr.Zero, IntPtr.Zero);
                Application.DoEvents();
                Check(!acrylicMenu.Visible && !acrylicMenu.HasOutsideClickHook,
                    "WM_ACTIVATEAPP(0) must close Win11AcrylicMenu and immediately unhook the temporary outside-click hook!");
                var mmfType = typeof(ToolStripManager).GetNestedType("ModalMenuFilter", BindingFlags.NonPublic);
                bool stillInMenuMode = mmfType != null && (bool)mmfType.GetProperty("InMenuMode", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).GetValue(null, null);
                Check(!stillInMenuMode,
                    "Closing the last Win11AcrylicMenu via WM_ACTIVATEAPP(0) must immediately exit WinForms ModalMenuFilter (no dangling WH_GETMESSAGE hook!).");
                Check(ctrl.CurrentPercent == 35 && lastSliderPct == 35,
                    "Dismissing open menu with pending numeric input '35' must automatically commit 35%!");
            }

            // 2c-curve. Smooth monotonic transparency response curve across 0%..100% (NO premature saturation above 10%!)
            foreach (CardStyleKind st in new[] { CardStyleKind.Win11Acrylic, CardStyleKind.LiquidGlass, CardStyleKind.Skeuomorphic, CardStyleKind.WarmPaper, CardStyleKind.NeoBrutalism, CardStyleKind.SharpIndustrial })
            {
                byte aSolid = LiquidGlassOpticalEngine.ComputeSurfaceAlpha(st, 100, false); // 0% transparency
                byte aPure = LiquidGlassOpticalEngine.ComputeSurfaceAlpha(st, 0, false);    // 100% transparency
                Check(aSolid == 255 && aPure == 0, "ComputeSurfaceAlpha must hit 255 at 0% transparency and 0 at 100% transparency for " + st);
                int prevAlpha = 256;
                for (int transp = 0; transp <= 100; transp += 10)
                {
                    int curAlpha = LiquidGlassOpticalEngine.ComputeSurfaceAlpha(st, 100 - transp, false);
                    Check(curAlpha < prevAlpha,
                        "Surface alpha must strictly decrease at every 10% transparency step (no flat saturation!) for " + st + " at T=" + transp + "%: cur=" + curAlpha + " prev=" + prevAlpha);
                    prevAlpha = curAlpha;
                }
                byte aMid = LiquidGlassOpticalEngine.ComputeSurfaceAlpha(st, 50, false);  // 50% transparency
                byte aSheer = LiquidGlassOpticalEngine.ComputeSurfaceAlpha(st, 20, false); // 80% transparency
                Check(aMid >= 100 && aMid <= 190,
                    "50% transparency must look genuinely translucent, not already opaque! Style=" + st + " alpha=" + aMid);
                Check(aSheer >= 25 && aSheer <= 115,
                    "80% transparency must look genuinely sheer! Style=" + st + " alpha=" + aSheer);
            }

            // 2d. Curated 4-category commercial Style Catalog (v1.17.1):
            //   Section 1: 液态玻璃 (6), 磨砂亚克力 (3)
            //   Section 2: 实体材质 (3), 平面设计 (4)
            string pickedStyleId = null;
            using (var styleMenuItem = Win11MenuRenderer.CreateStyleSubMenu("acrylic_auto", true, sysAccent, 1.25f, tid => pickedStyleId = tid))
            {
                Check(styleMenuItem.Text == "外观风格" && styleMenuItem.HintText == "自动亚克力" && styleMenuItem.HasDropDownItems,
                    "Style menu must be formally titled '外观风格' with right-aligned active style hint.");
                Check(FenceTheme.StyleCatalog.Length == 4 && FenceTheme.PresetList.Length == 16,
                    "Curated diverse style catalog must have exactly 4 categories and 16 distinct presets.");
                var liquidGroupItem = styleMenuItem.DropDownItems.OfType<Win11MenuItem>().FirstOrDefault(x => x.Text == "液态玻璃");
                Check(liquidGroupItem != null && liquidGroupItem.HasDropDownItems && liquidGroupItem.DropDownItems.Count == 6,
                    "Liquid Glass must expand into 6 distinct crystal colorways (ice duplicate removed).");
                Check(liquidGroupItem.DropDownItems.OfType<Win11MenuItem>().Any(x => x.Text == "深空黑曜") &&
                      !liquidGroupItem.DropDownItems.OfType<Win11MenuItem>().Any(x => x.Text.Contains("深曜黑曜")),
                    "Obsidian variant must use polished '深空黑曜' naming without duplicated '曜'.");
                var acrylicGroupItem = styleMenuItem.DropDownItems.OfType<Win11MenuItem>().FirstOrDefault(x => x.Text == "磨砂亚克力");
                Check(acrylicGroupItem != null && acrylicGroupItem.HasDropDownItems && acrylicGroupItem.DropDownItems.Count == 3 && acrylicGroupItem.Checked,
                    "Frosted Acrylic must expand into 3 variants (auto/light/dark) and show checked when active.");
                var tactileGroupItem = styleMenuItem.DropDownItems.OfType<Win11MenuItem>().FirstOrDefault(x => x.Text == "实体材质");
                Check(tactileGroupItem != null && tactileGroupItem.HasDropDownItems && tactileGroupItem.DropDownItems.Count == 3,
                    "Tactile Craft group must expand into 3 distinct material variants (metal-linen, walnut-leather, warm paper).");
                var graphicGroupItem = styleMenuItem.DropDownItems.OfType<Win11MenuItem>().FirstOrDefault(x => x.Text == "平面设计");
                Check(graphicGroupItem != null && graphicGroupItem.HasDropDownItems && graphicGroupItem.DropDownItems.Count == 4,
                    "Graphic Design group must expand into 4 distinct high-contrast variants (Pop Cream, Cyber Dark, Swiss, Blueprint).");
                Check(graphicGroupItem.DropDownItems.OfType<Win11MenuItem>().All(x => !x.Text.Contains("（直角）")),
                    "Graphic Design variant names must be clean commercial titles without clunky '(直角)' suffixes.");
                Check(styleMenuItem.DropDownItems.OfType<Win11MenuSeparator>().Count() == 1,
                    "Style menu must cleanly separate Section 1 (Glass) and Section 2 (Surface) with 1 separator.");

                // Clicking ANY level-2 style group item directly (via physical MouseUp OR PerformClick) must apply the
                // FIRST variant of its level-3 submenu cleanly!
                var styleDd = styleMenuItem.DropDown as Win11AcrylicDropDown;
                Check(styleDd != null, "Style submenu must use Win11AcrylicDropDown.");
                styleDd.CreateControl();
                styleDd.ApplyUnifiedLayout();
                var mDropMouseUp = typeof(Win11AcrylicDropDown).GetMethod("OnMouseUp", Instance);
                var mItemMouseUp = typeof(Win11MenuItem).GetMethod("OnMouseUp", Instance);
                foreach (var grp in FenceTheme.StyleCatalog)
                {
                    var grpItem = styleMenuItem.DropDownItems.OfType<Win11MenuItem>().FirstOrDefault(x => x.Text == grp.Name);
                    Check(grpItem != null, "Expected level-2 style group item: " + grp.Name);
                    pickedStyleId = null;
                    Point centerPt = new Point(grpItem.Bounds.Left + Math.Max(4, grpItem.Bounds.Width / 2),
                                               grpItem.Bounds.Top + Math.Max(4, grpItem.Bounds.Height / 2));
                    mDropMouseUp.Invoke(styleDd, new object[] { new MouseEventArgs(MouseButtons.Left, 1, centerPt.X, centerPt.Y, 0) });
                    Check(string.Equals(pickedStyleId, grp.Variants[0].Key, StringComparison.OrdinalIgnoreCase),
                        string.Format("Clicking level-2 style '{0}' directly must pick its first level-3 variant '{1}'! Got '{2}'",
                            grp.Name, grp.Variants[0].Key, pickedStyleId));
                    pickedStyleId = null;
                    mItemMouseUp.Invoke(grpItem, new object[] { new MouseEventArgs(MouseButtons.Left, 1, 6, 6, 0) });
                    Check(string.Equals(pickedStyleId, grp.Variants[0].Key, StringComparison.OrdinalIgnoreCase),
                        string.Format("Direct Win11MenuItem.OnMouseUp on '{0}' must also pick '{1}'! Got '{2}'",
                            grp.Name, grp.Variants[0].Key, pickedStyleId));
                }

                // WM_NCACTIVATE (0x0086) on Acrylic menus must return 1 without calling DefWindowProc (prevents classic Win32 blue title bar over top menu item!)
                using (var ncMenu = (Win11AcrylicMenu)Win11MenuRenderer.CreateWin11Menu(true, sysAccent, 1.25f))
                {
                    ncMenu.Items.Add(Win11MenuRenderer.CreateMenuItem("重命名分区", "\uE8AC", 1.25f));
                    ncMenu.CreateControl();
                    typeof(Win11AcrylicMenu).GetField("_acrylicActive", Instance).SetValue(ncMenu, true);
                    var mWndProc = typeof(Win11AcrylicMenu).GetMethod("WndProc", Instance);
                    Message ncMsg = Message.Create(ncMenu.Handle, 0x0086, IntPtr.Zero, IntPtr.Zero);
                    object[] mArgs = new object[] { ncMsg };
                    mWndProc.Invoke(ncMenu, mArgs);
                    ncMsg = (Message)mArgs[0];
                    Check(ncMsg.Result == new IntPtr(1),
                        "Win11AcrylicMenu must intercept WM_NCACTIVATE (0x0086) and return 1 so DefWindowProc never paints a classic Win32 caption bar!");
                }
                // Verify distinct per-style corner radius geometry (2 DIP sharp -> 4 DIP paper -> 6 DIP pop -> 8 DIP Acrylic -> 10 DIP Liquid Glass/walnut -> 12 DIP linen)
                Check(FenceTheme.Resolve("sharp_blueprint").CornerRadiusDip == 2 &&
                      FenceTheme.Resolve("paper_warm").CornerRadiusDip == 4 &&
                      FenceTheme.Resolve("brutal_cream").CornerRadiusDip == 6 &&
                      FenceTheme.Resolve("acrylic_light").CornerRadiusDip == 8 &&
                      FenceTheme.Resolve("skeuo_walnut").CornerRadiusDip == 10 &&
                      FenceTheme.Resolve("liquid_clear").CornerRadiusDip == 10 &&
                      FenceTheme.Resolve("liquid_obsidian").CornerRadiusDip == 10 &&
                      FenceTheme.Resolve("skeuo_linen").CornerRadiusDip == 12,
                    "Distinct card styles must provide consistent, non-oversized corner-radius geometry (Liquid Glass = 10 DIP with Apple G^2 continuity)!");
                Check(FenceTheme.Resolve("skeuo_walnut").EffectiveBodyTextColor.R < 80 &&
                      FenceTheme.Resolve("skeuo_walnut").TextColor.R > 220,
                    "Walnut Leather dual-polarity theme must use cream ink on dark header and dark espresso ink on cream body.");
                var roseVariantItem = liquidGroupItem.DropDownItems.OfType<Win11MenuItem>().FirstOrDefault(x => x.GlassPreviewThemeId == "liquid_rose");
                Check(roseVariantItem != null, "Liquid Rose variant must exist inside Liquid Glass submenu.");
                roseVariantItem.PerformClick();
                Check(pickedStyleId == "liquid_rose", "Clicking a nested style variant must invoke callback with exact theme ID.");
            }
            // Verify Win11MenuItem.Dispose recursively disposes custom Win11AcrylicDropDown submenus (zero HWND/font leak!)
            Win11AcrylicDropDown leakedProbeDd;
            using (var leakCheckItem = Win11MenuRenderer.CreateStyleSubMenu("acrylic_auto", true, sysAccent, 1.0f, null))
            {
                leakedProbeDd = leakCheckItem.DropDown as Win11AcrylicDropDown;
                leakedProbeDd.CreateControl();
            }
            Check(leakedProbeDd != null && leakedProbeDd.IsDisposed && !leakedProbeDd.IsHandleCreated,
                "Disposing Win11MenuItem must recursively dispose its custom Win11AcrylicDropDown submenu (zero HWND leak!).");
            // Retired look-alike presets must no longer appear in catalog/presets, while legacy configs migrate cleanly!
            var retiredExpectations = new[] {
                Tuple.Create("liquid_ice", "liquid_clear"),
                Tuple.Create("win11_mica_auto", "acrylic_auto"),
                Tuple.Create("win11_mica_tint", "acrylic_auto"),
                Tuple.Create("win11_mica_light", "acrylic_light"),
                Tuple.Create("minimal_light", "acrylic_light"),
                Tuple.Create("skeuo_neumorph", "acrylic_light"),
                Tuple.Create("frameless_clean", "acrylic_light"),
                Tuple.Create("win11_mica_dark", "acrylic_dark"),
                Tuple.Create("minimal_dark", "acrylic_dark"),
                Tuple.Create("skeuo_neumorph_dark", "acrylic_dark"),
            };
            foreach (var ret in retiredExpectations)
            {
                Check(!FenceTheme.IsValidThemeId(ret.Item1) &&
                      FenceTheme.NormalizeThemeId(ret.Item1) == ret.Item2 &&
                      FenceTheme.StyleCatalog.SelectMany(g => g.Variants).All(v => !string.Equals(v.Key, ret.Item1, StringComparison.OrdinalIgnoreCase)),
                    string.Format("Retired preset '{0}' must be removed from catalog and migrate cleanly to '{1}'.", ret.Item1, ret.Item2));
            }

            foreach (var kv in FenceTheme.PresetList)
            {
                string themeId = kv.Key;
                Check(FenceTheme.IsValidThemeId(themeId), "Theme ID must be recognized as valid: " + themeId);
                var resolvedTh = FenceTheme.Resolve(themeId);
                int expectedRec = FenceTheme.GetRecommendedTransparencyPercent(themeId);
                Check(resolvedTh != null && resolvedTh.Id == themeId && resolvedTh.RecommendedTransparencyPercent == expectedRec,
                    "Resolve must honor theme ID and RecommendedTransparencyPercent: " + themeId);
                uniMgr.ApplyThemeToAll(themeId);
                Check(uniCfg.GlobalThemeId == themeId &&
                      uniMgr.GetGlobalTransparencyPercent() == expectedRec &&
                      uniCfg.Fences.All(x => x.ThemeId == themeId && x.EffectiveTransparencyPercent == expectedRec),
                    "ApplyThemeToAll must sync both theme AND per-style recommended transparency for " + themeId + " (expected " + expectedRec + "%).");
            }
            // Spot-check distinct per-style recommended transparencies across all 4 style categories
            Check(FenceTheme.GetRecommendedTransparencyPercent("brutal_cream") == 0 &&
                  FenceTheme.GetRecommendedTransparencyPercent("skeuo_walnut") == 5 &&
                  FenceTheme.GetRecommendedTransparencyPercent("skeuo_linen") == 8 &&
                  FenceTheme.GetRecommendedTransparencyPercent("paper_warm") == 10 &&
                  FenceTheme.GetRecommendedTransparencyPercent("sharp_bauhaus") == 10 &&
                  FenceTheme.GetRecommendedTransparencyPercent("sharp_blueprint") == 12 &&
                  FenceTheme.GetRecommendedTransparencyPercent("liquid_clear") == 35 &&
                  FenceTheme.GetRecommendedTransparencyPercent("acrylic_auto") == 45,
                "Each style family must map to its calibrated optimal recommended transparency!");
            string multiStylePath = Path.Combine(dir, "multistyle_persist.json");
            uniMgr.ApplyThemeToAll("brutal_cream");
            uniCfg.Save(multiStylePath);
            var multiLoaded = AppConfig.Load(multiStylePath);
            Check(multiLoaded.GlobalThemeId == "brutal_cream" &&
                  multiLoaded.GlobalOpacityPercent == 100 &&
                  multiLoaded.Fences.All(x => x.ThemeId == "brutal_cream" && x.EffectiveTransparencyPercent == 0),
                "Pop Cream theme and its auto-synced 0% transparency must persist cleanly across Save/Load!");

            // 2d-textbox. Native Win11 Fluent 2 inline TextBox: zero outer white ring around blue border + bottom 2px accent underline
            using (var tbFont = new Font("Microsoft YaHei UI", 13.5f, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var popup = new InlineTextPopupForm(new Rectangle(40, 40, 180, 28), "工具", tbFont, FenceTheme.Resolve("acrylic_light", "#0078D4"), 1.0f, false, true))
            using (var tbBmp = new Bitmap(180, 28, PixelFormat.Format32bppArgb))
            {
                popup.CreateControl();
                popup.DrawToBitmap(tbBmp, new Rectangle(0, 0, 180, 28));
                Color bottomAccentPx = tbBmp.GetPixel(90, 27);
                Check(bottomAccentPx.R == 0 && bottomAccentPx.G == 120 && bottomAccentPx.B == 212,
                    "Native Win11 Fluent 2 inline TextBox must render the 2px accent focus underline flush at the bottom edge (got " + bottomAccentPx + ").");
                Color topInnerPx = tbBmp.GetPixel(90, 2);
                Check(topInnerPx.R > 240 && topInnerPx.G > 240 && topInnerPx.B > 240,
                    "Inline TextBox top edge must stay clean pure surface (no inset blue ring with white outer halo!).");
            }

            // 2d-backup. Automatic rolling backup recovery & duplicate FenceConfig.Id deduplication!
            Check(File.Exists(AppConfig.GetBackupPath(multiStylePath)),
                "AppConfig.Save must maintain a rolling .bak.json backup copy.");
            File.WriteAllText(multiStylePath, "{ corrupted");
            bool primaryThrew = false;
            try { AppConfig.Load(multiStylePath); } catch (InvalidDataException) { primaryThrew = true; }
            Check(primaryThrew, "Corrupted primary config must still throw InvalidDataException.");
            var recoveredBak = AppConfig.TryLoadBackup(multiStylePath);
            Check(recoveredBak != null && recoveredBak.Fences.Count == multiLoaded.Fences.Count && recoveredBak.GlobalThemeId == "brutal_cream",
                "TryLoadBackup must recover the complete last-known-good layout when primary config is damaged!");
            string dupPath = Path.Combine(dir, "dup_ids.json");
            File.WriteAllText(dupPath, "{\"Fences\":[{\"Id\":\"same\",\"Title\":\"A\"},{\"Id\":\"same\",\"Title\":\"B\"}]}");
            var dupLoaded = AppConfig.Load(dupPath);
            Check(dupLoaded.Fences.Count == 2 && !string.Equals(dupLoaded.Fences[0].Id, dupLoaded.Fences[1].Id, StringComparison.OrdinalIgnoreCase),
                "AppConfig.Load must deduplicate colliding FenceConfig IDs cleanly.");

            // 2e. Real iOS 26 Liquid Glass & Win11 Mica Optical Engine physics test
            using (var stripeWp = new Bitmap(320, 240, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                // Pure monochrome high-contrast vertical stripes (R==G==B everywhere in source!)
                for (int y = 0; y < 240; y++)
                    for (int x = 0; x < 320; x++)
                    {
                        byte v = ((x / 10) % 2 == 0) ? (byte)240 : (byte)20;
                        stripeWp.SetPixel(x, y, Color.FromArgb(255, v, v, v));
                    }
                var optSurface = LiquidGlassOpticalEngine.BuildSurfaceFromBitmap(stripeWp, new Rectangle(0, 0, 320, 240));
                Check(optSurface != null && optSurface.BlurBgr != null && optSurface.SharpBgr != null && optSurface.CrystalBgr != null,
                    "LiquidGlassOpticalEngine must build refractive, crystal, and Gaussian blur layers.");

                Rectangle cardRect = new Rectangle(40, 20, 220, 180);
                var clearTheme = FenceTheme.Resolve("liquid_clear");
                using (var glassBmp = LiquidGlassOpticalEngine.RenderCardSlice(
                    optSurface, cardRect, new Rectangle(0, 0, 220, 180), 18, clearTheme, 30, 1.0f, false, false))
                {
                    Check(glassBmp != null && glassBmp.Width == 220 && glassBmp.Height == 180,
                        "RenderCardSlice must produce exact-sized 32-bit premultiplied ARGB Liquid Glass bitmap.");
                    // Interior Gaussian blur check: adjacent stripe peaks/valleys (10px apart) must be heavily smoothed!
                    int minIntLuma = 255, maxIntLuma = 0;
                    for (int x = 60; x < 160; x++)
                    {
                        Color c = glassBmp.GetPixel(x, 90);
                        int luma = (c.R * 30 + c.G * 59 + c.B * 11) / 100;
                        if (luma < minIntLuma) minIntLuma = luma;
                        if (luma > maxIntLuma) maxIntLuma = luma;
                    }
                    Check((maxIntLuma - minIntLuma) < 75,
                        "Liquid Glass interior must genuinely Gaussian-blur underlying high-contrast stripes (raw range=220, got range=" + (maxIntLuma - minIntLuma) + ").");

                    // True RGB chromatic dispersion check along curved bevel edge on pure monochrome stripes!
                    int maxChromaticSplit = 0;
                    for (int x = 3; x <= 14; x++)
                    {
                        Color c = glassBmp.GetPixel(x, 90);
                        int split = Math.Abs(c.R - c.B);
                        if (split > maxChromaticSplit) maxChromaticSplit = split;
                    }
                    Check(maxChromaticSplit >= 6,
                        "Curved Liquid Glass bevel must produce genuine RGB chromatic dispersion on monochrome contrast edges! Got max |R-B|=" + maxChromaticSplit);

                    // Verify all active CardStyleKind styles render cleanly
                    foreach (string sid in new[] { "liquid_obsidian", "acrylic_light", "acrylic_dark", "skeuo_linen", "skeuo_walnut", "sharp_blueprint", "sharp_bauhaus", "brutal_cream", "brutal_dark", "paper_warm" })
                    {
                        using (var sb = LiquidGlassOpticalEngine.RenderCardSlice(
                            optSurface, cardRect, new Rectangle(0, 0, 220, 180), 18, FenceTheme.Resolve(sid), 45, 1.0f, false, true))
                        {
                            Check(sb != null, "Optical engine must render style cleanly: " + sid);
                        }
                    }
                    var pureTransparentSlice = LiquidGlassOpticalEngine.RenderCardSlice(
                        optSurface, cardRect, new Rectangle(0, 0, 220, 180), 18, FenceTheme.Resolve("acrylic_light"), 0, 1.0f, false, false);
                    Check(pureTransparentSlice == null, "100% transparency (internal opacityPct=0) must return null for pure transparency.");
                    using (var solidSlice = LiquidGlassOpticalEngine.RenderCardSlice(
                        optSurface, cardRect, new Rectangle(0, 0, 220, 180), 18, FenceTheme.Resolve("acrylic_light"), 100, 1.0f, false, false))
                    {
                        Check(solidSlice != null && solidSlice.GetPixel(110, 90).A == 255,
                            "0% transparency (internal opacityPct=100) must render fully opaque (Alpha=255) interior.");
                    }

                    // At 100% transparency (internal opacityPct=0), interior MUST remain pure transparent (Alpha==0 on icon fence)
                    // while the outer/inner rounded card border MUST stay clearly visible (Alpha >= 45) across all styles!
                    foreach (string borderThemeId in new[] { "acrylic_light", "acrylic_dark", "liquid_clear", "skeuo_linen", "skeuo_walnut", "paper_warm", "sharp_blueprint", "sharp_bauhaus", "brutal_cream", "brutal_dark" })
                    {
                        var transFc = new FenceConfig { Id = "t_border_" + borderThemeId, Title = "纯透明分区", CardKind = CardKinds.Icons, ThemeId = borderThemeId };
                        transFc.SetTransparencyPercent(100);
                        using (var tf = new FenceChromeForm(uniMgr, transFc))
                        {
                            tf.Size = new Size(220, 180);
                            using (var tbmp = new Bitmap(220, 180, PixelFormat.Format32bppPArgb))
                            {
                                using (var tg = Graphics.FromImage(tbmp))
                                    tf.DrawLayeredSurface(tg);
                                Color interiorPx = tbmp.GetPixel(110, 110);
                                Check(interiorPx.A == 0,
                                    "100% transparent icon fence interior must remain strictly Alpha==0 click-through for " + borderThemeId);
                                int maxBorderAlpha = Math.Max(
                                    Math.Max(tbmp.GetPixel(0, 90).A, tbmp.GetPixel(1, 90).A),
                                    Math.Max(tbmp.GetPixel(110, 179).A, tbmp.GetPixel(110, 178).A));
                                Check(maxBorderAlpha >= 45,
                                    "100% transparent card MUST still render a clearly visible boundary border (Alpha>=45) for " + borderThemeId + ", got " + maxBorderAlpha);
                            }
                        }
                    }
                }
            }

            // 2f. World-coordinate lock & zero-stretch verification during animated neighbor squeeze/expand (v1.9.1 regression gate)
            using (var gradWp = new Bitmap(400, 240, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                for (int y = 0; y < 240; y++)
                    for (int x = 0; x < 400; x++)
                    {
                        byte r = (byte)Math.Max(0, Math.Min(255, (x * 255) / 399));
                        byte b = (byte)(255 - r);
                        gradWp.SetPixel(x, y, Color.FromArgb(255, r, 110, b));
                    }
                var gradSurf = LiquidGlassOpticalEngine.BuildSurfaceFromBitmap(gradWp, new Rectangle(0, 0, 400, 240));
                var clearTh = FenceTheme.Resolve("liquid_clear");

                // Compare settled full-width card (X=40, W=260) vs right-edge-squeezed animating card (X=40, W=190, downscale=4)
                // and left-edge-squeezed animating card (X=100, W=200, downscale=4) at fixed screen point (screenX=150, screenY=120)!
                Rectangle fullCard = new Rectangle(40, 20, 260, 180);
                Rectangle rightSqCard = new Rectangle(40, 20, 190, 180);
                Rectangle leftSqCard = new Rectangle(100, 20, 200, 180);
                using (var fullBmp = LiquidGlassOpticalEngine.RenderCardSlice(gradSurf, fullCard, new Rectangle(0, 40, 260, 140), 18, clearTh, 30, 1.0f, false, true, 1))
                using (var rSqBmp = LiquidGlassOpticalEngine.RenderCardSlice(gradSurf, rightSqCard, new Rectangle(0, 40, 190, 140), 18, clearTh, 30, 1.0f, false, true, 4))
                using (var lSqBmp = LiquidGlassOpticalEngine.RenderCardSlice(gradSurf, leftSqCard, new Rectangle(0, 40, 200, 140), 18, clearTh, 30, 1.0f, false, true, 4))
                {
                    Check(rSqBmp.Width == 48 && rSqBmp.Height == 35, "Downscale=4 animated slice must render at 1/4 resolution for <1ms 120fps frames.");
                    // Sample fixed world coordinate (screenX=150, screenY=120 -> bodyY=60):
                    Color cFull = fullBmp.GetPixel(150 - 40, 60);
                    Color cRightSq = rSqBmp.GetPixel((150 - 40) / 4, 60 / 4);
                    Color cLeftSq = lSqBmp.GetPixel((150 - 100) / 4, 60 / 4);
                    int diffR = Math.Abs(cFull.R - cRightSq.R) + Math.Abs(cFull.B - cRightSq.B);
                    int diffL = Math.Abs(cFull.R - cLeftSq.R) + Math.Abs(cFull.B - cLeftSq.B);
                    Check(diffR <= 12 && diffL <= 12,
                        "Animated squeeze/expand MUST keep interior wallpaper locked to exact world coordinates (zero rubber-stretch!). diffR=" + diffR + " diffL=" + diffL);
                }

                // Verify ReusableLayeredDib zero-copy pixel integrity & capacity reuse across shrink/expand
                using (var dib = new NativeMethods.ReusableLayeredDib())
                {
                    Check(dib.Draw(320, 240, g =>
                    {
                        g.Clear(Color.FromArgb(0, 0, 0, 0));
                        using (var br = new SolidBrush(Color.FromArgb(200, 40, 140, 220)))
                            g.FillRectangle(br, 10, 10, 40, 40);
                    }), "ReusableLayeredDib must allocate and draw premultiplied ARGB pixels cleanly.");
                    int capW1 = dib.CapacityWidth;
                    int capH1 = dib.CapacityHeight;
                    IntPtr bits1 = dib.Bits;
                    Check(capW1 >= 320 && capH1 >= 240 && bits1 != IntPtr.Zero,
                        "ReusableLayeredDib must maintain valid top-down DIB backing bits.");
                    byte pxA = System.Runtime.InteropServices.Marshal.ReadByte(bits1, (20 * capW1 + 20) * 4 + 3);
                    Check(pxA == 200, "ReusableLayeredDib premultiplied alpha must match drawn alpha (expected 200, got " + pxA + ").");
                    // Shrinking then re-expanding within headroom MUST reuse exact same DIB without reallocation!
                    Check(dib.Draw(280, 210, g => g.Clear(Color.Transparent)), "ReusableLayeredDib shrink draw must succeed.");
                    Check(dib.Bits == bits1 && dib.CapacityWidth == capW1 && dib.CapacityHeight == capH1,
                        "ReusableLayeredDib must reuse capacity without reallocating during shrink/expand animation!");
                }

                // Exercise FenceBackdropForm animated shrink -> expand -> settle lifecycle & verify LWA_COLORKEY rounded corners (ZERO SetWindowRgn!)
                using (var bd = new FenceBackdropForm())
                {
                    bd.SyncVisuals(fullCard, new Rectangle(42, 60, 256, 138), clearTh, 30, 16, 1.0f, true, gradSurf);
                    int dsAnim = (int)typeof(FenceBackdropForm).GetField("_optDownscale", Instance).GetValue(bd);
                    var paintDib = (NativeMethods.ReusableLayeredDib)typeof(FenceBackdropForm).GetField("_paintDib", Instance).GetValue(bd);
                    Check(dsAnim == 4 && paintDib != null && paintDib.IsReady,
                        "Animating FenceBackdropForm must use ultra-fast 1/4-scale world-locked optical render uploaded to persistent _paintDib.");
                    // Verify bottom-left (0, h-1) & bottom-right (w-1, h-1) corners are exact 0x000000 hardware colorkey (transparent in DWM!)
                    // while top-left (0, 0) & center (128, 70) are strictly non-zero glass pixels!
                    int capW = paintDib.CapacityWidth;
                    int blCornerRgb = System.Runtime.InteropServices.Marshal.ReadInt32(paintDib.Bits, (137 * capW + 0) * 4) & 0x00FFFFFF;
                    int brCornerRgb = System.Runtime.InteropServices.Marshal.ReadInt32(paintDib.Bits, (137 * capW + 255) * 4) & 0x00FFFFFF;
                    int centerRgb = System.Runtime.InteropServices.Marshal.ReadInt32(paintDib.Bits, (70 * capW + 128) * 4) & 0x00FFFFFF;
                    Check(blCornerRgb == 0 && brCornerRgb == 0 && centerRgb != 0,
                        string.Format("FenceBackdropForm rounded bottom corners must be exact RGB(0,0,0) LWA_COLORKEY while interior is non-zero (BL={0:X6}, BR={1:X6}, C={2:X6}).", blCornerRgb, brCornerRgb, centerRgb));
                    bd.SyncVisuals(rightSqCard, new Rectangle(42, 60, 186, 138), clearTh, 30, 16, 1.0f, true, gradSurf);
                    int sqBrRgb = System.Runtime.InteropServices.Marshal.ReadInt32(paintDib.Bits, (137 * paintDib.CapacityWidth + 185) * 4) & 0x00FFFFFF;
                    Check(sqBrRgb == 0, "Shrunk FenceBackdropForm bottom-right corner must immediately stamp exact RGB(0,0,0) colorkey.");
                    bd.SyncVisuals(fullCard, new Rectangle(42, 60, 256, 138), clearTh, 30, 16, 1.0f, false, gradSurf);
                    int dsSettled = (int)typeof(FenceBackdropForm).GetField("_optDownscale", Instance).GetValue(bd);
                    Check(dsSettled == 1,
                        "Settled FenceBackdropForm must upgrade to crisp 1:1 optical render.");
                    bd.HideBackdrop();
                }
            }

            // 3. Win+D Z-order anchor invariant + post-Win+D drag sibling survival (OldSlotMaskForm must NEVER pull desktop above siblings!)
            using (var mockDesktop = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(10, 10, 80, 80) })
            using (var mockApp = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(20, 20, 80, 80) })
            using (var mockChrome = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(30, 30, 80, 80) })
            using (var mockSibling = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(120, 30, 80, 80) })
            using (var maskForm = new OldSlotMaskForm())
            using (var maskBmp = new Bitmap(60, 60, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
            {
                mockDesktop.Show();
                mockChrome.Show();
                mockSibling.Show();
                mockApp.Show();
                Application.DoEvents();

                NativeMethods.SetWindowLongPtr(mockChrome.Handle, NativeMethods.GWLP_HWNDPARENT, mockDesktop.Handle);
                NativeMethods.SetWindowLongPtr(mockSibling.Handle, NativeMethods.GWLP_HWNDPARENT, mockDesktop.Handle);
                Func<IntPtr, bool> isOwn = h => h == mockChrome.Handle || h == mockSibling.Handle || (maskForm.IsHandleCreated && h == maskForm.Handle);

                // Normal order: mockApp > mockChrome, mockSibling > mockDesktop
                NativeMethods.SetWindowPos(mockDesktop.Handle, NativeMethods.HWND_BOTTOM, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                NativeMethods.SetWindowPos(mockApp.Handle, NativeMethods.HWND_TOP, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                IntPtr normalAfter = FenceManager.ComputeChromeInsertAfterForOwner(mockDesktop.Handle, mockChrome.Handle, isOwn);
                Check(normalAfter != NativeMethods.HWND_BOTTOM && normalAfter != IntPtr.Zero,
                    "In normal desktop state, FenceChromeForm must anchor directly below the nearest window above DesktopOwner.");

                // Simulate Win+D: Desktop raises above mockApp, and fences anchor above raised desktop
                NativeMethods.SetWindowPos(mockDesktop.Handle, NativeMethods.HWND_TOP, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                NativeMethods.SetWindowPos(mockChrome.Handle, NativeMethods.HWND_TOP, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
                NativeMethods.SetWindowPos(mockSibling.Handle, mockChrome.Handle, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
                Check(!FenceManager.IsWindowBehindDesktop(mockChrome.Handle, mockDesktop.Handle) &&
                      !FenceManager.IsWindowBehindDesktop(mockSibling.Handle, mockDesktop.Handle),
                    "Both fences must sit strictly above raised desktop after Win+D.");

                // Critical regression check: Dragging mockChrome right after Win+D shows OldSlotMaskForm (owned by mockDesktop)
                // directly behind mockChrome. With SWP_NOOWNERZORDER, mockSibling MUST NEVER slip behind mockDesktop!
                maskForm.ShowMask(new Rectangle(30, 30, 60, 60), maskBmp, mockDesktop.Handle, mockChrome.Handle);
                Application.DoEvents();
                Check(!FenceManager.IsWindowBehindDesktop(mockChrome.Handle, mockDesktop.Handle),
                    "Dragged fence must remain above raised desktop after showing OldSlotMaskForm.");
                Check(!FenceManager.IsWindowBehindDesktop(mockSibling.Handle, mockDesktop.Handle),
                    "Showing OldSlotMaskForm while dragging a fence right after Win+D MUST NEVER pull DesktopOwner above sibling fences!");
                maskForm.HideMask();

                // Simulate returning from Win+D back to normal app (mockApp above mockDesktop): chrome must drop cleanly below mockApp!
                NativeMethods.SetWindowPos(mockDesktop.Handle, NativeMethods.HWND_BOTTOM, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                NativeMethods.SetWindowPos(mockApp.Handle, NativeMethods.HWND_TOP, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                IntPtr restoredAfter = FenceManager.ComputeChromeInsertAfterForOwner(mockDesktop.Handle, mockChrome.Handle, isOwn);
                Check(restoredAfter != NativeMethods.HWND_TOP && restoredAfter != NativeMethods.HWND_BOTTOM,
                    "After returning from Win+D to a normal app, FenceChromeForm must anchor below the lowest visible app rather than HWND_TOP.");
                NativeMethods.SetWindowPos(mockChrome.Handle, restoredAfter, 0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
                Check(!FenceManager.IsWindowMisplacedRelativeToDesktop(mockChrome.Handle, mockDesktop.Handle, isOwn),
                    "After re-anchoring on return from Win+D, FenceChromeForm must sit strictly between normal apps and DesktopOwner!");

                // Win+D anti-flash regression #1: Visible non-topmost WS_EX_TOOLWINDOW above raised desktop must NOT
                // hijack ComputeChromeInsertAfterForOwner (would break atomic BeginDeferWindowPos on Win11 Z-bands!).
                using (var mockToolWin = new Form { FormBorderStyle = FormBorderStyle.SizableToolWindow, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(40, 40, 80, 80) })
                {
                    mockToolWin.Show();
                    Application.DoEvents();
                    NativeMethods.SetWindowPos(mockApp.Handle, NativeMethods.HWND_BOTTOM, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                    NativeMethods.SetWindowPos(mockDesktop.Handle, NativeMethods.HWND_TOP, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                    NativeMethods.SetWindowPos(mockToolWin.Handle, NativeMethods.HWND_TOP, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                    Check(!FenceManager.IsExternalNormalAppWindow(mockToolWin.Handle, isOwn),
                        "WS_EX_TOOLWINDOW helpers must be excluded by IsExternalNormalAppWindow.");
                    IntPtr afterWithTool = FenceManager.ComputeChromeInsertAfterForOwner(mockDesktop.Handle, mockChrome.Handle, isOwn);
                    Check(afterWithTool != mockToolWin.Handle,
                        "ComputeChromeInsertAfterForOwner must skip WS_EX_TOOLWINDOW above raised desktop during Win+D!");
                }
            }

            // Win+D anti-flash regression #2: FenceBackdropForm embedded in Progman interlayer MUST NOT churn
            // SetWindowPos when already ordered directly behind SHELLDLL_DefView (zero Progman LWA_COLORKEY blink!).
            using (var mockProgman = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(20, 20, 320, 240) })
            using (var mockDefView = new Panel { Bounds = new Rectangle(0, 0, 320, 240) })
            using (var backdropWinD = new FenceBackdropForm())
            {
                mockProgman.Controls.Add(mockDefView);
                mockProgman.Show();
                Application.DoEvents();
                backdropWinD.AttachToInterlayer(mockProgman.Handle, mockDefView.Handle, mockProgman.Handle);
                Check(backdropWinD.IsEmbeddedInInterlayer && backdropWinD.IsOrderedInInterlayer(),
                    "FenceBackdropForm must embed behind mockDefView inside mockProgman.");
                int beforeSwp = backdropWinD.SendToBottomSetWindowPosCount;
                for (int k = 0; k < 5; k++)
                    backdropWinD.SendToDesktopBottom();
                Check(backdropWinD.SendToBottomSetWindowPosCount == beforeSwp,
                    "Already-ordered interlayer FenceBackdropForm must perform ZERO SetWindowPos calls on SendToDesktopBottom (prevents Win+D Progman flash)!");
            }

            // Win+D anti-flash regression #3: DWM peek/transition exclusion helper + WM_SHOWWINDOW guard + buffered Win+D telemetry
            using (var dwmProbe = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(10, 10, 60, 60) })
            {
                dwmProbe.CreateControl();
                bool dwmEnabled;
                bool dwmOk = NativeMethods.ApplyDesktopOverlayDwmAttributes(dwmProbe.Handle);
                if (NativeMethods.DwmIsCompositionEnabled(out dwmEnabled) == 0 && dwmEnabled)
                {
                    Check(dwmOk, "ApplyDesktopOverlayDwmAttributes must succeed on DWM-composited Windows desktops.");
                }
            }
            // Win+D anti-flash regression #4 (v1.17.3): Real FenceChromeForm.Show() & Hide()+Show() MUST preserve
            // true Win32 GW_OWNER == DesktopOwner (NOT WinForms' hidden ParkingWindow!), so Win32 kernel raises
            // cards atomically WITH Progman on Win+D (0.0ms behind-desktop gap!) AND cards stay strictly BELOW
            // open folders/apps!
            using (var mockOwnerHost = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(10, 10, 260, 200) })
            using (var mockDefHost = new Panel { Bounds = new Rectangle(0, 0, 260, 200) })
            using (var mockLvHost = new ListView { Bounds = new Rectangle(0, 0, 260, 200), View = View.LargeIcon })
            using (var mockFolderApp = new Form { FormBorderStyle = FormBorderStyle.Sizable, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(40, 40, 200, 160) })
            {
                mockDefHost.Controls.Add(mockLvHost);
                mockOwnerHost.Controls.Add(mockDefHost);
                mockOwnerHost.Show();
                mockFolderApp.Show();
                Application.DoEvents();

                var ownerMgr = (FenceManager)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(FenceManager));
                var ownerCtrl = new DesktopIconController();
                typeof(DesktopIconController).GetProperty("DesktopOwner").SetValue(ownerCtrl, mockOwnerHost.Handle, null);
                typeof(DesktopIconController).GetProperty("DefView").SetValue(ownerCtrl, mockDefHost.Handle, null);
                typeof(DesktopIconController).GetProperty("ListView").SetValue(ownerCtrl, mockLvHost.Handle, null);
                uint curPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
                typeof(DesktopIconController).GetField("_hostPid", Instance).SetValue(ownerCtrl, curPid);
                typeof(FenceManager).GetField("_controller", Instance).SetValue(ownerMgr, ownerCtrl);
                typeof(FenceManager).GetField("_sessionClock", Instance).SetValue(ownerMgr, System.Diagnostics.Stopwatch.StartNew());
                typeof(FenceManager).GetField("_winDDiagLines", Instance).SetValue(ownerMgr, new List<string>());
                typeof(FenceManager).GetField("_winDDiagLock", Instance).SetValue(ownerMgr, new object());
                typeof(FenceManager).GetField("_winDDiagUntilMs", Instance).SetValue(ownerMgr, -1.0);
                typeof(FenceManager).GetField("_attachedGeneration", Instance).SetValue(ownerMgr, ownerCtrl.HostGeneration);
                typeof(FenceManager).GetField("_lastDesktopVisible", Instance).SetValue(ownerMgr, true);
                typeof(FenceManager).GetField("_interlayerParent", Instance).SetValue(ownerMgr, mockOwnerHost.Handle);
                typeof(FenceManager).GetField("_interlayerInsertAfter", Instance).SetValue(ownerMgr, mockDefHost.Handle);
                var formDict = new Dictionary<string, FenceChromeForm>();
                typeof(FenceManager).GetField("_forms", Instance).SetValue(ownerMgr, formDict);
                var ownerCfg = new AppConfig();
                var cardCfg = new FenceConfig { Id = "c_owner", Title = "测试", CardKind = CardKinds.Icons, OuterCol = 0, OuterRow = 0, OuterCols = 4, OuterRows = 3, ThemeId = "liquid_clear" };
                ownerCfg.Fences.Add(cardCfg);
                typeof(FenceManager).GetProperty("Config").SetValue(ownerMgr, ownerCfg, null);

                using (var realChrome = new FenceChromeForm(ownerMgr, cardCfg))
                {
                    formDict[cardCfg.Id] = realChrome;
                    realChrome.Show();
                    Application.DoEvents();
                    Check(NativeMethods.GetWindow(realChrome.Handle, NativeMethods.GW_OWNER) == mockOwnerHost.Handle,
                        "FenceChromeForm.Show() MUST preserve true Win32 GW_OWNER == DesktopOwner (never WinForms ParkingWindow!).");

                    // Hide + Show cycle (SetDesktopVisibility) must ALSO preserve GW_OWNER == DesktopOwner!
                    realChrome.SetDesktopVisibility(false);
                    realChrome.SetDesktopVisibility(true);
                    Application.DoEvents();
                    Check(NativeMethods.GetWindow(realChrome.Handle, NativeMethods.GW_OWNER) == mockOwnerHost.Handle,
                        "SetDesktopVisibility(false -> true) MUST preserve true Win32 GW_OWNER == DesktopOwner!");

                    // Folder/app layer check: put mockOwnerHost at bottom, mockFolderApp at top, anchor chrome -> strictly BELOW folder!
                    NativeMethods.SetWindowPos(mockOwnerHost.Handle, NativeMethods.HWND_BOTTOM, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
                    NativeMethods.SetWindowPos(mockFolderApp.Handle, NativeMethods.HWND_TOP, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                    // Artificially lift chrome above folder, then verify EnsureChromeAboveDesktop drops it cleanly BELOW folder!
                    NativeMethods.SetWindowPos(realChrome.Handle, NativeMethods.HWND_TOP, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
                    ownerMgr.EnsureChromeAboveDesktop(false, "testFolder");
                    Check(!FenceManager.IsWindowMisplacedRelativeToDesktop(realChrome.Handle, mockOwnerHost.Handle, ownerMgr.IsOwnOverlayWindow),
                        "FenceChromeForm MUST stay strictly BELOW an open folder window and ABOVE desktop (never float over folders!).");

                    // Atomic Win+D raise test: raise mockOwnerHost to HWND_TOP WITHOUT calling EnsureChromeAboveDesktop!
                    // Because GW_OWNER == mockOwnerHost, Win32 kernel MUST keep realChrome above mockOwnerHost at 0.0ms!
                    NativeMethods.SetWindowPos(mockOwnerHost.Handle, NativeMethods.HWND_TOP, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                    Check(!FenceManager.IsWindowBehindDesktop(realChrome.Handle, mockOwnerHost.Handle),
                        "With true GW_OWNER == DesktopOwner, raising DesktopOwner on Win+D MUST atomically carry FenceChromeForm above DesktopOwner with ZERO behind-desktop gap!");
                }
            }

            var diagMgr = (FenceManager)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(FenceManager));
            typeof(FenceManager).GetField("_sessionClock", Instance).SetValue(diagMgr, System.Diagnostics.Stopwatch.StartNew());
            typeof(FenceManager).GetField("_winDDiagLines", Instance).SetValue(diagMgr, new List<string>());
            typeof(FenceManager).GetField("_winDDiagLock", Instance).SetValue(diagMgr, new object());
            typeof(FenceManager).GetField("_winDDiagUntilMs", Instance).SetValue(diagMgr, -1.0);
            Check(!diagMgr.IsWinDDiagActive, "Win+D diagnostic window must stay inactive during steady-state usage.");
            diagMgr.RecordWinDDiag("IGNORED_OUTSIDE_WINDOW");
            Check(diagMgr.DrainWinDDiagBuffer(true) == null, "Inactive Win+D diagnostic window must drop events with zero buffering.");
            diagMgr.OpenWinDDiagWindow("KEY_WIN_D", true);
            Check(diagMgr.IsWinDDiagActive, "Opening Win+D diagnostic window must activate capture window.");
            diagMgr.RecordWinDDiag("TEST_EVT");
            Check(diagMgr.DrainWinDDiagBuffer(false) == null, "Non-forced drain must wait until the 900ms burst window settles (zero mid-Win+D disk I/O).");
            string[] drained = diagMgr.DrainWinDDiagBuffer(true);
            Check(drained != null && drained.Length == 2 && drained[0].Contains("KEY_WIN_D") && drained[1].Contains("TEST_EVT"),
                "Forced drain must emit structured Win+D burst header and timestamped events.");

            // 4. Phone-style in-fence icon insertion & reflow planner (external drop, backward full-fence reorder, forward gap-closing reorder, empty cell no-op)
            var m = new DesktopGridMetrics { OriginX = 0, OriginY = 0, CellWidth = 100, CellHeight = 100 };
            var fence = new FenceConfig { Id = "f-ins", CardKind = CardKinds.Icons, OuterCol = 0, OuterRow = 0, OuterCols = 6, OuterRows = 3 }; // inner cols 1..4 (4 slots), row 1
            Func<string, int, int, DesktopIconInfo> mkIcon = (id, col, row) => new DesktopIconInfo
            {
                Identity = id,
                Name = id,
                ClientPosition = new Point(col * 100, row * 100),
                ScreenBounds = new Rectangle(col * 100, row * 100, 80, 90),
                IconBounds = new Rectangle(col * 100 + 16, row * 100 + 4, 48, 48),
                Selected = true
            };

            // 4a. External icon X dropped between A(1,1) and B(2,1) in [A, B, C, EMPTY] -> [A, X, B, C]
            var listA = new List<DesktopIconInfo> { mkIcon("A", 1, 1), mkIcon("B", 2, 1), mkIcon("C", 3, 1), mkIcon("X", 8, 1) };
            Point gapAB = new Point(195, 145); // right edge of col 1 approaching col 2
            var planExt = FenceManager.TryComputeInFenceInsertion(fence, "X", gapAB, listA, m, new Point(8, 1));
            Check(planExt != null &&
                  planExt.MovedCells["X"] == new Point(2, 1) &&
                  planExt.MovedCells["B"] == new Point(3, 1) &&
                  planExt.MovedCells["C"] == new Point(4, 1) &&
                  !planExt.MovedCells.ContainsKey("A"),
                "External icon dropped between A and B must insert at B's slot and shift B->3, C->4 without moving A.");

            // 4b. Intra-fence backward reorder in 100% FULL fence [A(1), B(2), C(3), D(4)]: drag C between A and B -> [A, C, B, D] (D untouched!)
            var listFull = new List<DesktopIconInfo> { mkIcon("A", 1, 1), mkIcon("B", 2, 1), mkIcon("C", 3, 1), mkIcon("D", 4, 1) };
            Point gapAB2 = new Point(205, 145); // left edge of col 2 right after col 1
            var planFull = FenceManager.TryComputeInFenceInsertion(fence, "C", gapAB2, listFull, m, new Point(3, 1));
            Check(planFull != null &&
                  planFull.MovedCells["C"] == new Point(2, 1) &&
                  planFull.MovedCells["B"] == new Point(3, 1) &&
                  !planFull.MovedCells.ContainsKey("A") &&
                  !planFull.MovedCells.ContainsKey("D"),
                "Full-fence backward insertion of C between A and B must shift only B->3 and place C->2 leaving A & D untouched.");

            // 4c. Intra-fence forward reorder [A(1), B(2), C(3), EMPTY(4)]: drag A between B and C -> closes col 1 gap cleanly into [B(1), A(2), C(3), EMPTY(4)]!
            Point gapBC = new Point(295, 145); // right edge of col 2 approaching col 3
            var planFwd = FenceManager.TryComputeInFenceInsertion(fence, "A", gapBC, listA, m, new Point(1, 1));
            Check(planFwd != null &&
                  planFwd.MovedCells["B"] == new Point(1, 1) &&
                  planFwd.MovedCells["A"] == new Point(2, 1) &&
                  !planFwd.MovedCells.ContainsKey("C"),
                "Forward insertion of A between B and C must close A's old slot cleanly (B->1, A->2, C stays at 3).");

            // 4d. Dropping onto genuinely empty cell (col 4) returns null (normal free-grid placement!)
            var planEmpty = FenceManager.TryComputeInFenceInsertion(fence, "X", new Point(450, 145), listA, m, new Point(8, 1));
            Check(planEmpty == null, "Dropping onto an empty cell must return null so normal free-grid drop leaves siblings untouched.");

            // 4e. End-to-end ComCtl v6 PrivateDesktopView test: Explorer bounces dragged C back to its own cell (dx=0,dy=0),
            //     EnforceAllRules detects the bounced insertion gesture and reflows [A, B, C, D] -> [A, C, B, D]!
            string insDir = Path.Combine(dir, "ins_e2e");
            Directory.CreateDirectory(insDir);
            string[] names = new[] { "A.txt", "B.txt", "C.txt", "D.txt" };
            var paths = names.Select(n => { string p = Path.Combine(insDir, n); File.WriteAllText(p, n); return p; }).ToArray();
            PrivateDesktopView.OnPrivateDesktop(delegate
            {
                const int cell = 64;
                using (var host = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual,
                    Bounds = new Rectangle(0, 0, 1280, 520), AutoScaleMode = AutoScaleMode.None, ShowInTaskbar = false })
                using (var panel = new Panel { Dock = DockStyle.Fill })
                using (var view = new PrivateDesktopView(paths))
                using (var controller = new DesktopIconController())
                {
                    host.Controls.Add(panel);
                    panel.Controls.Add(view);
                    host.Show();
                    view.SetSnap(false);
                    NativeMethods.SendMessage(view.Handle, 0x1000 + 53, IntPtr.Zero, new IntPtr(cell | (cell << 16)));
                    view.SetWorkArea(new Rectangle(0, 0, 1280, 520));
                    for (int i = 0; i < 4; i++) view.Items[i].Position = new Point((i + 1) * cell + 8, cell + 8);
                    view.SetSnap(true);

                    Check(controller.BindHandles(host.Handle, panel.Handle, view.Handle), "Bind private ListView for insertion test.");
                    typeof(DesktopIconController).GetField("_shellView", Instance).SetValue(controller, new DesktopShellView(view));
                    var icons = controller.GetAllIcons();
                    var grid = controller.GetGridMetrics(icons);

                    var cfg = new AppConfig();
                    var f = new FenceConfig
                    {
                        Id = "e2e-ins", Title = "工具", OuterCol = 0, OuterRow = 0, OuterCols = 6, OuterRows = 3,
                        MemberIconIds = icons.Select(x => x.Identity).ToList()
                    };
                    cfg.Fences.Add(f);

                    var mgr = (FenceManager)FormatterServices.GetUninitializedObject(typeof(FenceManager));
                    typeof(FenceManager).GetField("<Config>k__BackingField", Instance).SetValue(mgr, cfg);
                    typeof(FenceManager).GetField("_controller", Instance).SetValue(mgr, controller);
                    typeof(FenceManager).GetField("_attachedGeneration", Instance).SetValue(mgr, controller.HostGeneration);
                    var known = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
                    foreach (var ic in icons) known[ic.Identity] = new Point(ic.GridCol(grid), ic.GridRow(grid));
                    typeof(FenceManager).GetField("_knownIconCells", Instance).SetValue(mgr, known);
                    typeof(FenceManager).GetField("_sessionClock", Instance).SetValue(mgr, System.Diagnostics.Stopwatch.StartNew());
                    typeof(FenceManager).GetField("_membership", Instance).SetValue(mgr, new DesktopMembership());
                    typeof(FenceManager).GetField("_desktopMenu", Instance).SetValue(mgr, new DesktopMenuPlacement());
                    typeof(FenceManager).GetField("_recentContextPlacements", Instance).SetValue(mgr,
                        Activator.CreateInstance(typeof(FenceManager).GetField("_recentContextPlacements", Instance).FieldType, true));
                    typeof(FenceManager).GetField("_forms", Instance).SetValue(mgr, new Dictionary<string, FenceChromeForm>());
                    typeof(FenceManager).GetField("_exiting", Instance).SetValue(mgr, false);

                    // Simulate user grabbing C (col 3) and dropping right between A (col 1) and B (col 2),
                    // while Explorer bounces C back to col 3 (dx=0, dy=0) because col 1 & 2 are occupied!
                    var gesture = new DesktopDragGesture();
                    typeof(FenceManager).GetField("_desktopDrag", Instance).SetValue(mgr, gesture);
                    var icC = icons[2];
                    view.Items[2].Selected = true;
                    Point pressC = new Point(icC.IconBounds.Left + 8, icC.IconBounds.Top + 8);
                    Point dropBetweenAB = new Point(grid.OriginX + 2 * grid.CellWidth - 4, grid.OriginY + grid.CellHeight + grid.CellHeight / 2);
                    gesture.Begin(pressC, icons);
                    gesture.Release(dropBetweenAB, true, new Size(4, 4), 100);

                    try
                    {
                        typeof(FenceManager).GetMethod("EnforceAllRules", Instance).Invoke(mgr, new object[] { true, false, false });
                    }
                    finally
                    {
                        typeof(FenceManager).GetField("_exiting", Instance).SetValue(mgr, true);
                        string cfgFile = AppConfig.GetConfigPath();
                        if (cfgFile.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase))
                        {
                            if (File.Exists(cfgFile)) File.Delete(cfgFile);
                            string bakFile = AppConfig.GetBackupPath(cfgFile);
                            if (File.Exists(bakFile)) File.Delete(bakFile);
                        }
                    }

                    var after = controller.GetAllIcons();
                    Check(after.Single(x => x.Identity == icons[0].Identity).GridCol(grid) == 1 &&
                          after.Single(x => x.Identity == icons[2].Identity).GridCol(grid) == 2 &&
                          after.Single(x => x.Identity == icons[1].Identity).GridCol(grid) == 3 &&
                          after.Single(x => x.Identity == icons[3].Identity).GridCol(grid) == 4,
                        "End-to-end ComCtl v6 bounced insertion must reflow [A,B,C,D] -> [A,C,B,D] cleanly!");

                    // 4c. Full-fence last-slot right-edge insertion (move A from slot 0 -> right half of D at slot 3 -> [B,C,D,A])
                    var fullNow = controller.GetAllIcons();
                    Point dropRightOfLast = new Point(grid.OriginX + 4 * grid.CellWidth + (int)(grid.CellWidth * 0.78), grid.OriginY + grid.CellHeight + grid.CellHeight / 2);
                    var endPlan = FenceManager.FindInFenceInsertionPlanForDrop(cfg.Fences, icons[0].Identity, dropRightOfLast, fullNow, grid, new Point(1, 1));
                    Check(endPlan != null && endPlan.IsFullFence &&
                          endPlan.InsertCell == new Point(4, 1) &&
                          endPlan.MovedCells[icons[0].Identity] == new Point(4, 1) &&
                          endPlan.MovedCells[icons[3].Identity] == new Point(3, 1),
                        "Dragging first icon to right half of last slot in a 100% full fence must shift siblings left and insert at end!");

                    // 4d. Full-fence Explorer bounce outside fence + premature settle guard:
                    //     1) While unmoved (dx=0), real-Explorer minUnmovedSettleMs=90 must prevent premature firing at elapsed=10ms,
                    //        then fire cleanly at elapsed=100ms.
                    //     2) When Explorer bounces dropped icon OUTSIDE the full fence (col 8), TryPeekSingleInsertionDrag
                    //        must consume it IMMEDIATELY (anchorMoved=true) and EnforceAllRules must clamp its animation
                    //        StartPos strictly INSIDE the fence (ZERO fly-in from outside!).
                    var gGuard = new DesktopDragGesture();
                    var icM = fullNow.Single(x => x.Identity == icons[2].Identity); // currently at col 2
                    Point pressM = new Point(icM.IconBounds.Left + 8, icM.IconBounds.Top + 8);
                    Point dropAt4 = new Point(grid.OriginX + 4 * grid.CellWidth + (int)(grid.CellWidth * 0.75), grid.OriginY + grid.CellHeight + grid.CellHeight / 2);
                    gGuard.Begin(pressM, fullNow);
                    gGuard.Release(dropAt4, true, new Size(4, 4), 1000);
                    string pId; Point pDrop, pOrig; bool pMoved;
                    Check(!gGuard.TryPeekSingleInsertionDrag(fullNow, grid, 1010, out pId, out pDrop, out pOrig, out pMoved, 90),
                        "Unmoved drop at elapsed=10ms must wait for Explorer OLE drop settle (minUnmovedSettleMs=90)!");
                    Check(gGuard.TryPeekSingleInsertionDrag(fullNow, grid, 1100, out pId, out pDrop, out pOrig, out pMoved, 90) && !pMoved,
                        "Unmoved bounced drop must trigger cleanly once elapsed >= minUnmovedSettleMs!");

                    // Simulate Explorer bouncing icons[2] OUTSIDE the full fence to col 8 (5 cells outside!)
                    int idxM = fullNow.Single(x => x.Identity == icons[2].Identity).Index;
                    view.SetSnap(false);
                    view.Items[idxM].Position = new Point(grid.OriginX + 8 * grid.CellWidth + 10, grid.OriginY + grid.CellHeight + 10);
                    view.Items[idxM].Selected = true;
                    view.SetSnap(true);
                    var bouncedIcons = controller.GetAllIcons();
                    Check(gGuard.TryPeekSingleInsertionDrag(bouncedIcons, grid, 1010, out pId, out pDrop, out pOrig, out pMoved, 90) && pMoved,
                        "When Explorer already bounced dropped icon far outside full fence, wide-bounce peek must consume IMMEDIATELY!");

                    var animTimer = new Timer { Interval = 8 };
                    var animWatch = new System.Diagnostics.Stopwatch();
                    typeof(FenceManager).GetField("_iconAnimTimer", Instance).SetValue(mgr, animTimer);
                    typeof(FenceManager).GetField("_iconAnimWatch", Instance).SetValue(mgr, animWatch);
                    typeof(FenceManager).GetField("_desktopDrag", Instance).SetValue(mgr, gGuard);
                    known.Clear();
                    foreach (var ic in fullNow) known[ic.Identity] = new Point(ic.GridCol(grid), ic.GridRow(grid));
                    typeof(FenceManager).GetField("_exiting", Instance).SetValue(mgr, false);
                    try
                    {
                        typeof(FenceManager).GetMethod("EnforceAllRules", Instance).Invoke(mgr, new object[] { true, true, false });
                        var tracksObj = typeof(FenceManager).GetField("_iconAnimTracks", Instance).GetValue(mgr) as System.Collections.IEnumerable;
                        Check(tracksObj != null, "Bounced full-fence insertion must launch smooth in-fence reflow animation.");
                        bool checkedDraggedTrack = false;
                        int innerMinPx = grid.OriginX + 1 * grid.CellWidth - 8;
                        int innerMaxPx = grid.OriginX + 5 * grid.CellWidth + 8;
                        foreach (object tr in tracksObj)
                        {
                            var trInfo = (DesktopIconInfo)tr.GetType().GetField("IconInfo").GetValue(tr);
                            if (string.Equals(trInfo.Identity, icons[2].Identity, StringComparison.OrdinalIgnoreCase))
                            {
                                Point startPos = (Point)tr.GetType().GetField("StartPos").GetValue(tr);
                                Check(startPos.X >= innerMinPx && startPos.X <= innerMaxPx,
                                    string.Format("Full-fence bounced icon must clamp StartPos strictly INSIDE the fence (never fly back from col 8)! startPos={0} range=[{1},{2}]",
                                        startPos, innerMinPx, innerMaxPx));
                                checkedDraggedTrack = true;
                            }
                        }
                        Check(checkedDraggedTrack, "Expected animation track for full-fence dragged icon.");
                        typeof(FenceManager).GetMethod("FinishIconAnimationImmediately", Instance).Invoke(mgr, new object[] { true });
                    }
                    finally
                    {
                        animTimer.Stop();
                        animTimer.Dispose();
                        typeof(FenceManager).GetField("_exiting", Instance).SetValue(mgr, true);
                        string cfgFile = AppConfig.GetConfigPath();
                        if (cfgFile.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase))
                        {
                            if (File.Exists(cfgFile)) File.Delete(cfgFile);
                            string bakFile = AppConfig.GetBackupPath(cfgFile);
                            if (File.Exists(bakFile)) File.Delete(bakFile);
                        }
                    }

                    // 4e. Order-preserving Compact Arrange (FenceSortMode.CompactOrder):
                    //     Scatter 3 icons in non-alphabetical order with empty gaps:
                    //     icons[3] ("Delta") at (3,1), icons[0] ("Alpha") at (1,2), icons[2] ("Gamma") at (4,2) in a 4x2 fence
                    //     -> CompactOrder MUST preserve exact [Delta, Alpha, Gamma] reading order and pack into (1,1), (2,1), (3,1)!
                    var compactFence = new FenceConfig
                    {
                        Title = "紧凑测试",
                        OuterCol = 0, OuterRow = 0, OuterCols = 6, OuterRows = 4, // inner 4x2: cols 1..4, rows 1..2
                        MemberIconIds = new List<string> { icons[3].Identity, icons[0].Identity, icons[2].Identity }
                    };
                    view.SetSnap(false);
                    view.Items[icons[3].Index].Position = new Point(grid.OriginX + 3 * grid.CellWidth + 8, grid.OriginY + 1 * grid.CellHeight + 8);
                    view.Items[icons[0].Index].Position = new Point(grid.OriginX + 1 * grid.CellWidth + 8, grid.OriginY + 2 * grid.CellHeight + 8);
                    view.Items[icons[2].Index].Position = new Point(grid.OriginX + 4 * grid.CellWidth + 8, grid.OriginY + 2 * grid.CellHeight + 8);
                    view.SetSnap(true);
                    var scatteredAll = controller.GetAllIcons();
                    var scatteredMembers = scatteredAll.Where(x => compactFence.MemberIconIds.Contains(x.Identity)).ToList();
                    var compactOrdered = FenceManager.ComputeSortedMemberOrder(scatteredMembers, grid, FenceSortMode.CompactOrder);
                    Check(compactOrdered.Count == 3 &&
                          compactOrdered[0].Identity == icons[3].Identity &&
                          compactOrdered[1].Identity == icons[0].Identity &&
                          compactOrdered[2].Identity == icons[2].Identity,
                        "CompactOrder MUST preserve exact visual reading order (row-major) without re-sorting alphabetically!");
                    var nameOrdered = FenceManager.ComputeSortedMemberOrder(scatteredMembers, grid, FenceSortMode.Name);
                    Check(nameOrdered[0].Identity == icons[0].Identity,
                        "Name sort must still sort alphabetically (Alpha first), distinct from CompactOrder.");

                    // 4f. Win11 Fluent 2 insertion bar visual alignment (must align to icon artwork + first label line, NOT sag low!)
                    var sampleIcons = new List<DesktopIconInfo>
                    {
                        new DesktopIconInfo
                        {
                            Identity = "left",
                            ClientPosition = new Point(100, 100),
                            ScreenBounds = new Rectangle(100, 100, 96, 96),
                            IconBounds = new Rectangle(124, 104, 48, 48),
                            LabelBounds = new Rectangle(108, 156, 80, 18)
                        },
                        new DesktopIconInfo
                        {
                            Identity = "right",
                            ClientPosition = new Point(196, 100),
                            ScreenBounds = new Rectangle(196, 100, 96, 96),
                            IconBounds = new Rectangle(220, 104, 48, 48),
                            LabelBounds = new Rectangle(204, 156, 80, 18)
                        }
                    };
                    var alignMetrics = new DesktopGridMetrics { OriginX = 4, OriginY = 4, CellWidth = 96, CellHeight = 96 };
                    var alignFence = new FenceConfig { OuterCol = 0, OuterRow = 0, OuterCols = 5, OuterRows = 3 };
                    var alignPlan = new FenceManager.InFenceInsertionPlan { TargetFence = alignFence, DraggedId = "other", VisualSeamCol = 2, VisualSeamRow = 1 };
                    Rectangle formB = new Rectangle(80, 50, 320, 220);
                    Rectangle alignedBar = FenceManager.ComputeInsertionBarRect(alignFence, formB, 42, 8, 1.0f, alignPlan, sampleIcons, alignMetrics);
                    int barCenterScreenX = formB.Left + alignedBar.Left + alignedBar.Width / 2;
                    int barCenterScreenY = formB.Top + alignedBar.Top + alignedBar.Height / 2;
                    int expectedGapCenterX = (124 + 48 + 220) / 2; // midpoint between left IconBounds.Right (172) and right IconBounds.Left (220) = 196
                    int iconVisualCenterY = 104 + 48 / 2 + 8; // icon center (128) + slight bias toward first text line (~136)
                    Check(alignedBar.Width == 3 &&
                          Math.Abs(barCenterScreenX - expectedGapCenterX) <= 1 &&
                          Math.Abs(barCenterScreenY - iconVisualCenterY) <= 8 &&
                          (formB.Top + alignedBar.Top) <= 108,
                        string.Format("Win11 insertion bar must be 3px wide, horizontally centered in icon gap ({0}), and vertically aligned to icon+label (~{1}), NOT sagging low! Got rect={2} center=({3},{4})",
                            expectedGapCenterX, iconVisualCenterY, alignedBar, barCenterScreenX, barCenterScreenY));
                }
            });
        }

        private static void CheckLiquidGlassPhysicsAndReadability()
        {
            // 1. Always-Glass Liquid Glass tint curve:
            //    - 40% transparent (opFrac=0.60): airy crystal tint (~8-15%)
            //    - 0% transparent (opFrac=1.00): thick frosted opal glass (~34-44% body / ~40-48% header), NEVER flat opaque plastic!
            //    - 100%-refracted optical alpha (Alpha=255 for opacityPct>=12, zero double-exposure ghosting!)
            float t40 = LiquidGlassOpticalEngine.ComputeLiquidTintWeight(0.60f, false);
            float t40Hdr = LiquidGlassOpticalEngine.ComputeLiquidTintWeight(0.60f, true);
            float tSolid = LiquidGlassOpticalEngine.ComputeLiquidTintWeight(1.00f, false);
            float tSolidHdr = LiquidGlassOpticalEngine.ComputeLiquidTintWeight(1.00f, true);
            Check(t40 >= 0.08f && t40 <= 0.16f && t40Hdr > t40 && t40Hdr <= 0.20f &&
                  tSolid >= 0.32f && tSolid <= 0.44f && tSolidHdr > tSolid && tSolidHdr <= 0.48f,
                string.Format("Liquid Glass tint must stay crystal at 40% transparency and remain translucent frosted opal glass (~36%/42%) even at 0% transparency! Got body40={0:F3} hdr40={1:F3} body0={2:F3} hdr0={3:F3}",
                    t40, t40Hdr, tSolid, tSolidHdr));
            Check(LiquidGlassOpticalEngine.ComputeFallbackSurfaceAlpha(CardStyleKind.LiquidGlass, 100, false) <= 150 &&
                  LiquidGlassOpticalEngine.ComputeFallbackSurfaceAlpha(CardStyleKind.LiquidGlass, 100, true) <= 165,
                "Live-wallpaper fallback Liquid Glass must ALSO stay translucent frosted glass even at 0% transparency!");
            Check(LiquidGlassOpticalEngine.ComputeOpticalSurfaceAlpha(CardStyleKind.LiquidGlass, 60, false) == 255 &&
                  LiquidGlassOpticalEngine.ComputeOpticalSurfaceAlpha(CardStyleKind.LiquidGlass, 20, false) == 255 &&
                  LiquidGlassOpticalEngine.ComputeOpticalSurfaceAlpha(CardStyleKind.LiquidGlass, 0, false) == 0,
                "Static optical Liquid Glass must render at Alpha=255 (100%-refracted, zero double-exposure ghosting) and fade to 0 at 100% transparent.");

            // 1b. Snell's Law Convex Squircle LUT & Schlick Fresnel monotonicity
            float d0, f0, dMid, fMid, d1, f1;
            LiquidGlassOpticalEngine.SampleSnellLut(0f, out d0, out f0);
            LiquidGlassOpticalEngine.SampleSnellLut(0.25f, out dMid, out fMid);
            LiquidGlassOpticalEngine.SampleSnellLut(1f, out d1, out f1);
            Check(Math.Abs(d0 - 1.0f) < 0.01f && dMid > 0.05f && dMid < d0 && Math.Abs(d1) < 0.001f && f0 > fMid && fMid >= f1,
                string.Format("Snell Convex Squircle LUT must peak at outer lip and smoothly flatten to 0! d=({0:F3},{1:F3},{2:F3}) f=({3:F3},{4:F3},{5:F3})",
                    d0, dMid, d1, f0, fMid, f1));

            // 2. Apple iOS 26 dual-opposing-corner Fresnel specular (radiant 135° TL > subtle 315° BR > quiet 45°/225° flanks)
            var clearTheme = FenceTheme.Resolve("liquid_clear");
            Check(clearTheme.RimTopLeft.A >= 235 && clearTheme.RimBottomRight.A > clearTheme.RimMid.A && clearTheme.RimTopLeft.A > clearTheme.RimBottomRight.A + 100,
                string.Format("Liquid Glass rim must show Apple dual-corner Fresnel specular (TL >> BR > quiet mid). Got TL={0} Mid={1} BR={2}",
                    clearTheme.RimTopLeft.A, clearTheme.RimMid.A, clearTheme.RimBottomRight.A));

            Rectangle monRect = new Rectangle(0, 0, 320, 240);
            using (var vividWp = new Bitmap(monRect.Width, monRect.Height, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(vividWp))
                {
                    // Rich colorful gradient background so optical crystal vibrancy & live drag tracking are measurable
                    using (var lb = new System.Drawing.Drawing2D.LinearGradientBrush(
                        monRect, Color.FromArgb(46, 128, 212), Color.FromArgb(214, 92, 148), 35f))
                        g.FillRectangle(lb, monRect);
                }
                var surf = LiquidGlassOpticalEngine.BuildSurfaceFromBitmap(vividWp, monRect);
                Check(surf != null && surf.CrystalBgr != null && surf.BlurBgr != null,
                    "BuildSurfaceFromBitmap must build CrystalBgr (low-blur optical clarity) + BlurBgr layers.");
                Rectangle cardRect = new Rectangle(40, 30, 220, 160);
                Rectangle sliceRect = new Rectangle(0, 0, 220, 160);
                using (var rendered = LiquidGlassOpticalEngine.RenderCardSlice(
                    surf, cardRect, sliceRect, 20, clearTheme, 60, 1.0f, false, true, 1))
                {
                    Check(rendered != null, "RenderCardSlice must produce Liquid Glass bitmap.");
                    Color rawCenter = vividWp.GetPixel(cardRect.X + 110, cardRect.Y + 80);
                    Color glassCenter = rendered.GetPixel(110, 80);
                    int rawChroma = Math.Max(rawCenter.R, Math.Max(rawCenter.G, rawCenter.B)) - Math.Min(rawCenter.R, Math.Min(rawCenter.G, rawCenter.B));
                    int glassChroma = Math.Max(glassCenter.R, Math.Max(glassCenter.G, glassCenter.B)) - Math.Min(glassCenter.R, Math.Min(glassCenter.G, glassCenter.B));
                    Check(glassChroma > rawChroma,
                        string.Format("Liquid Glass CrystalBgr vibrancy must boost wallpaper chroma instead of washing it out! rawChroma={0} glassChroma={1}",
                            rawChroma, glassChroma));
                }

                // 2b. ZERO color shift during drag + LIVE optical wallpaper tracking (regression gate for v1.13.1!)
                var dragCfg = new FenceConfig { Id = "t_drag_color", Title = "液态卡片", CardKind = CardKinds.Icons, ThemeId = "liquid_clear" };
                dragCfg.SetTransparencyPercent(40); // internal opacityPct = 60
                using (var dragForm = new FenceChromeForm(null, dragCfg))
                {
                    dragForm.TestOpticalSurfaceOverride = surf;
                    Rectangle restBounds = new Rectangle(40, 30, 220, 160);
                    Rectangle movedBounds = new Rectangle(96, 56, 220, 160);
                    int hh = dragForm.HeaderHeight;
                    var fDragActive = typeof(FenceChromeForm).GetField("_isDragSurfaceActive", Instance);
                    var fOldMask = typeof(FenceChromeForm).GetField("_oldSlotMaskActive", Instance);
                    using (var restBmp = new Bitmap(restBounds.Width, restBounds.Height, PixelFormat.Format32bppPArgb))
                    using (var dragSamePosBmp = new Bitmap(restBounds.Width, restBounds.Height, PixelFormat.Format32bppPArgb))
                    using (var dragMovedBmp = new Bitmap(movedBounds.Width, movedBounds.Height, PixelFormat.Format32bppPArgb))
                    {
                        fDragActive.SetValue(dragForm, false);
                        fOldMask.SetValue(dragForm, false);
                        using (var g = Graphics.FromImage(restBmp))
                            dragForm.DrawLayeredSurface(g, restBounds, false);

                        fDragActive.SetValue(dragForm, true);
                        fOldMask.SetValue(dragForm, true);
                        using (var g = Graphics.FromImage(dragSamePosBmp))
                            dragForm.DrawLayeredSurface(g, restBounds, false);
                        using (var g = Graphics.FromImage(dragMovedBmp))
                            dragForm.DrawLayeredSurface(g, movedBounds, false);

                        // Header at pickup MUST match resting header pixel-for-pixel (zero color pop on drag start!)
                        Color restHdr = restBmp.GetPixel(110, Math.Max(4, hh / 2));
                        Color dragHdr = dragSamePosBmp.GetPixel(110, Math.Max(4, hh / 2));
                        int hdrDiff = Math.Abs(restHdr.A - dragHdr.A) + Math.Abs(restHdr.R - dragHdr.R) + Math.Abs(restHdr.G - dragHdr.G) + Math.Abs(restHdr.B - dragHdr.B);
                        Check(hdrDiff <= 4,
                            string.Format("Drag pickup header MUST match resting optical header with zero color jump! rest={0} drag={1} diff={2}",
                                restHdr, dragHdr, hdrDiff));

                        // Dragged body MUST match FenceBackdropForm's exact RenderCardSlice (zero chalky white flash!)
                        Rectangle bodyLocal = new Rectangle(1, hh, restBounds.Width - 2, restBounds.Height - hh - 1);
                        using (var expectedBody = LiquidGlassOpticalEngine.RenderCardSlice(
                            surf, restBounds, bodyLocal, clearTheme.GetCornerRadius(1.0f), clearTheme, 60, 1.0f, false, false, 1, false))
                        {
                            Color expPx = expectedBody.GetPixel(109, 40);
                            Color dragBodyPx = dragSamePosBmp.GetPixel(110, hh + 40);
                            int bodyDiff = Math.Abs(expPx.A - dragBodyPx.A) + Math.Abs(expPx.R - dragBodyPx.R) + Math.Abs(expPx.G - dragBodyPx.G) + Math.Abs(expPx.B - dragBodyPx.B);
                            Check(bodyDiff <= 6,
                                string.Format("Drag body MUST render exact optical glass matching FenceBackdropForm (zero white flash!). expected={0} drag={1} diff={2}",
                                    expPx, dragBodyPx, bodyDiff));
                        }

                        // Moving dragged card across blue->pink gradient wallpaper MUST live-refract the new underlying color!
                        Color dragStartBody = dragSamePosBmp.GetPixel(110, hh + 40);
                        Color dragMovedBody = dragMovedBmp.GetPixel(110, hh + 40);
                        Check(dragMovedBody.R > dragStartBody.R + 12 && dragMovedBody.B < dragStartBody.B - 8,
                            string.Format("Dragging optical card across wallpaper must live-refract underlying color! start={0} moved={1}",
                                dragStartBody, dragMovedBody));
                    }

                    // Live-wallpaper fallback (opticalSurface == null): drag body alpha must stay airy & match FenceBackdropForm!
                    dragForm.TestOpticalSurfaceOverride = null;
                    byte fbAlpha = LiquidGlassOpticalEngine.ComputeFallbackSurfaceAlpha(CardStyleKind.LiquidGlass, 60, false);
                    Check(fbAlpha <= 60,
                        string.Format("Live-wallpaper fallback Liquid Glass alpha at 40% transp must stay sheer (<=60), not chalky 190! Got {0}", fbAlpha));
                }
            }

            // 2c. True INWARD Snell's Law edge lensing verification on a sharp split wallpaper:
            //     Blue left half (x < 46) outside card edge, bright warm orange right half (x >= 46) inside card!
            //     At left rim (cardX = 40, localX = 2 -> screenX = 42, inside blue zone), INWARD Snell refraction (-nx = +1)
            //     must pull the warm orange interior color outward into the curved bevel lip!
            using (var splitWp = new Bitmap(monRect.Width, monRect.Height, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(splitWp))
                {
                    g.Clear(Color.FromArgb(20, 60, 210));
                    using (var ob = new SolidBrush(Color.FromArgb(245, 130, 30)))
                        g.FillRectangle(ob, 48, 0, monRect.Width - 48, monRect.Height);
                }
                var splitSurf = LiquidGlassOpticalEngine.BuildSurfaceFromBitmap(splitWp, monRect);
                Rectangle cardRect = new Rectangle(40, 30, 220, 160);
                using (var rendered = LiquidGlassOpticalEngine.RenderCardSlice(
                    splitSurf, cardRect, new Rectangle(0, 0, 220, 160), 20, clearTheme, 40, 1.0f, false, true, 1))
                {
                    // Raw wallpaper at screenX=42 is pure blue (R=20, B=210); inward Snell refraction pulls orange (R=245, B=30) from x>=48!
                    Color lipPx = rendered.GetPixel(2, 80);
                    Check(lipPx.R > lipPx.B + 40,
                        string.Format("Snell's Law convex squircle bezel must refract INWARD (-n), pulling warm interior orange into left lip! Got {0}", lipPx));
                }
                // Even at 0% transparency (internal opacityPct = 100), Liquid Glass must STILL transmit blurred
                // wallpaper warmth AND refract inward along the curved bevel lip (NEVER flat opaque plastic!).
                using (var renderedZeroTransp = LiquidGlassOpticalEngine.RenderCardSlice(
                    splitSurf, cardRect, new Rectangle(0, 0, 220, 160), 20, clearTheme, 100, 1.0f, false, true, 1))
                {
                    Color centerPx = renderedZeroTransp.GetPixel(110, 80);
                    Color lipPx = renderedZeroTransp.GetPixel(2, 80);
                    int diffFromOpaqueWhite = Math.Abs(centerPx.R - clearTheme.BodyGlaze.R)
                                            + Math.Abs(centerPx.G - clearTheme.BodyGlaze.G)
                                            + Math.Abs(centerPx.B - clearTheme.BodyGlaze.B);
                    Check(centerPx.R > centerPx.B + 40 && diffFromOpaqueWhite > 60,
                        string.Format("Liquid Glass at 0% transparency must remain frosted opal glass transmitting wallpaper color, NOT opaque white! Got {0}", centerPx));
                    Check(lipPx.R > lipPx.B + 15,
                        string.Format("Liquid Glass at 0% transparency must STILL preserve live Snell inward bezel refraction! Got {0}", lipPx));
                }
            }

            // 2d. Dual-opposing-corner Apple studio specular on uniform neutral wallpaper:
            //     Top-Left (135°) primary brightest > Bottom-Right (315°) secondary caustic > quiet Top-Right (45°) flank!
            using (var neutralWp = new Bitmap(monRect.Width, monRect.Height, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(neutralWp)) g.Clear(Color.FromArgb(120, 124, 132));
                var neutralSurf = LiquidGlassOpticalEngine.BuildSurfaceFromBitmap(neutralWp, monRect);
                Rectangle cardRect = new Rectangle(40, 30, 220, 160);
                using (var rendered = LiquidGlassOpticalEngine.RenderCardSlice(
                    neutralSurf, cardRect, new Rectangle(0, 0, 220, 160), 20, clearTheme, 60, 1.0f, false, true, 1))
                {
                    Color tlLip = rendered.GetPixel(6, 6);
                    Color brLip = rendered.GetPixel(cardRect.Width - 7, cardRect.Height - 7);
                    Color trLip = rendered.GetPixel(cardRect.Width - 7, 6);
                    double tlLuma = 0.299 * tlLip.R + 0.587 * tlLip.G + 0.114 * tlLip.B;
                    double brLuma = 0.299 * brLip.R + 0.587 * brLip.G + 0.114 * brLip.B;
                    double trLuma = 0.299 * trLip.R + 0.587 * trLip.G + 0.114 * trLip.B;
                    Check(tlLuma > brLuma + 25.0 && brLuma > trLuma + 10.0,
                        string.Format("Liquid Glass dual-corner Fresnel specular must satisfy TL > BR + 25 and BR > quiet TR + 10! TL={0:F1} BR={1:F1} TR={2:F1}",
                            tlLuma, brLuma, trLuma));

                    // 2e. ZERO dark inner shadow groove (regression gate for v1.13.2):
                    //     Pixels 4..12px inside the glass edge on a uniform wallpaper must NEVER dip darker than the interior!
                    Color centerPx = rendered.GetPixel(cardRect.Width / 2, cardRect.Height / 2);
                    double centerLuma = 0.299 * centerPx.R + 0.587 * centerPx.G + 0.114 * centerPx.B;
                    double minInnerBevelLuma = 255.0;
                    for (int dIn = 4; dIn <= 12; dIn++)
                    {
                        Color leftPx = rendered.GetPixel(dIn, cardRect.Height / 2);
                        Color rightPx = rendered.GetPixel(cardRect.Width - 1 - dIn, cardRect.Height / 2);
                        double lL = 0.299 * leftPx.R + 0.587 * leftPx.G + 0.114 * leftPx.B;
                        double lR = 0.299 * rightPx.R + 0.587 * rightPx.G + 0.114 * rightPx.B;
                        if (lL < minInnerBevelLuma) minInnerBevelLuma = lL;
                        if (lR < minInnerBevelLuma) minInnerBevelLuma = lR;
                    }
                    Check(minInnerBevelLuma >= centerLuma - 2.0,
                        string.Format("Liquid Glass must NOT paint a dark inner groove 4..12px inside the border! center={0:F1} minBevel={1:F1}",
                            centerLuma, minInnerBevelLuma));
                }
            }

            // 2f. Apple G^2 Continuous Corner ("squircle") geometry verification across all themes & masks
            {
                float rEff, smooth, leadIn;
                AppleCornerGeometry.ComputeCornerMetrics(110f, 80f, 20f, out rEff, out smooth, out leadIn);
                Check(Math.Abs(rEff - 20f) < 0.01f && Math.Abs(smooth - 0.60f) < 0.01f && leadIn > 29.5f && leadIn < 31.5f,
                    string.Format("Apple continuous corner lead-in must match iOS ~1.529*r! r={0:F2} s={1:F2} p={2:F2}", rEff, smooth, leadIn));

                // Smooth curvature starts curving BEFORE r (at v = 24px > r = 20px, inset > 0; at v = 32px > p, inset == 0!)
                float insetAt24 = AppleCornerGeometry.ComputeCornerEdgeInset(24f, rEff, smooth);
                float insetAt32 = AppleCornerGeometry.ComputeCornerEdgeInset(32f, rEff, smooth);
                float insetAtCrown = AppleCornerGeometry.ComputeCornerEdgeInset(20f * (1f - 0.70710678f), rEff, smooth);
                Check(insetAt24 > 0.01f && insetAt32 == 0f && Math.Abs(insetAtCrown - 20f * (1f - 0.70710678f)) < 0.15f,
                    string.Format("Apple continuous corner must lead-in smoothly beyond r and pass exact 45-deg crown! at24={0:F3} at32={1:F3} crown={2:F3}",
                        insetAt24, insetAt32, insetAtCrown));

                // Capsule pill (r == halfH) gracefully reduces to pure semicircle (s == 0, p == r)
                float pillR, pillS, pillP;
                AppleCornerGeometry.ComputeCornerMetrics(60f, 14f, 14f, out pillR, out pillS, out pillP);
                Check(Math.Abs(pillR - 14f) < 0.01f && pillS == 0f && Math.Abs(pillP - 14f) < 0.01f,
                    "Capsule pill corners (r == halfH) must cleanly preserve exact semicircular ends.");

                // Bottom corner mask row span covers full Apple continuous lead-in (> r)
                int rowSpan = NativeMethods.ReusableLayeredDib.ComputeBottomCornerRowSpan(220, 160, 20);
                Check(rowSpan >= 30 && rowSpan <= 34,
                    "ComputeBottomCornerRowSpan must cover full Apple continuous lead-in (~31px for r=20), got " + rowSpan);
            }

            // 3. WCAG >= 4.5:1 adaptive text contrast over BOTH bright and dark wallpapers on ultra-clear liquid_clear!
            using (var darkWp = new Bitmap(200, 120, PixelFormat.Format32bppArgb))
            using (var brightWp = new Bitmap(200, 120, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(darkWp)) g.Clear(Color.FromArgb(18, 22, 34));
                using (var g = Graphics.FromImage(brightWp)) g.Clear(Color.FromArgb(240, 244, 250));
                var darkSurf = LiquidGlassOpticalEngine.BuildSurfaceFromBitmap(darkWp, new Rectangle(0, 0, 200, 120));
                var brightSurf = LiquidGlassOpticalEngine.BuildSurfaceFromBitmap(brightWp, new Rectangle(0, 0, 200, 120));
                bool darkSh, lightHl;
                Color overDark = LiquidGlassOpticalEngine.ResolveGlassReadableTextColor(
                    darkSurf, new Rectangle(10, 10, 180, 40), clearTheme, 60, true, out darkSh, out lightHl);
                double darkRatio = LiquidGlassOpticalEngine.ComputeContrastRatio(overDark, Color.FromArgb(18, 22, 34));
                Check(overDark.R > 220 && darkRatio >= 4.5,
                    string.Format("Ultra-clear Liquid Glass over dark wallpaper must adapt to bright ink (>=4.5:1)! Got {0} ratio={1:F2}", overDark, darkRatio));

                Color overBright = LiquidGlassOpticalEngine.ResolveGlassReadableTextColor(
                    brightSurf, new Rectangle(10, 10, 180, 40), clearTheme, 60, true, out darkSh, out lightHl);
                double brightRatio = LiquidGlassOpticalEngine.ComputeContrastRatio(overBright, Color.FromArgb(240, 244, 250));
                Check(overBright.R < 40 && brightRatio >= 4.5,
                    string.Format("Ultra-clear Liquid Glass over bright wallpaper must adapt to dark ink (>=4.5:1)! Got {0} ratio={1:F2}", overBright, brightRatio));
            }

            // 4. Underdamped jelly spring physics: overshoots target slightly then settles cleanly!
            double sCur = 1.0, sVel = 0.0, sMax = 1.0;
            for (int step = 0; step < 60; step++)
            {
                FenceChromeForm.StepUnderdampedSpring(ref sCur, ref sVel, 1.12, 28.0, 0.58, 0.016);
                if (sCur > sMax) sMax = sCur;
            }
            Check(sMax > 1.125 && Math.Abs(sCur - 1.12) < 0.005,
                string.Format("Underdamped jelly spring must show subtle elastic overshoot and settle cleanly! max={0:F4} final={1:F4}", sMax, sCur));

            // 5. Liquid Glass popup menu paint smoke test (acrylic active + capsule hover pill)
            using (var liquidMenu = Win11MenuRenderer.CreateWin11Menu(true, Color.FromArgb(0, 120, 212), 1.25f, false, true))
            {
                liquidMenu.Items.Add(Win11MenuRenderer.CreateMenuItem("重命名分区", "\uE8AC", 1.25f));
                ((IWin11AcrylicMenu)liquidMenu).ApplyUnifiedLayout();
                using (var bmp = new Bitmap(Math.Max(160, liquidMenu.Width), Math.Max(48, liquidMenu.Height), PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                using (var gf = new Font("Segoe UI", 14f, GraphicsUnit.Pixel))
                {
                    Win11MenuSurfacePainter.PaintMenu(g, liquidMenu, true, Color.FromArgb(0, 120, 212), 1.25f, false, true, gf, true);
                    Check(bmp.GetPixel(2, 2).A > 0, "Liquid Glass popup menu must paint translucent surface and specular top rim.");
                }
            }

            // 6. Stationary 3-dots invariant during Liquid Glass capsule hover bloom (regression gate for v1.13.3):
            //    Hovering the '...' menu button must bloom ONLY the translucent pill while keeping all 3 dots rock-solid in place!
            var dotCfg = new FenceConfig { Id = "t_menu_dots", Title = "网络", CardKind = CardKinds.Icons, ThemeId = "liquid_clear" };
            dotCfg.SetTransparencyPercent(40);
            using (var dotForm = new FenceChromeForm(null, dotCfg))
            using (var brightBg = new Bitmap(260, 160, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(brightBg)) g.Clear(Color.FromArgb(236, 240, 246));
                dotForm.TestOpticalSurfaceOverride = LiquidGlassOpticalEngine.BuildSurfaceFromBitmap(brightBg, new Rectangle(0, 0, 260, 160));
                Rectangle cardR = new Rectangle(0, 0, 260, 160);
                var mGetMenuRect = typeof(FenceChromeForm).GetMethod("GetMenuButtonRect", Instance, null, new[] { typeof(int) }, null);
                Rectangle menuR = (Rectangle)mGetMenuRect.Invoke(dotForm, new object[] { cardR.Width });
                var fHover = typeof(FenceChromeForm).GetField("_hoverMenuBtn", Instance);
                var fScale = typeof(FenceChromeForm).GetField("_menuPillScale", Instance);

                Func<bool, double, PointF> measureDotCentroid = (hover, scale) =>
                {
                    fHover.SetValue(dotForm, hover);
                    fScale.SetValue(dotForm, scale);
                    using (var b = new Bitmap(cardR.Width, cardR.Height, PixelFormat.Format32bppPArgb))
                    using (var g = Graphics.FromImage(b))
                    {
                        dotForm.DrawLayeredSurface(g, cardR, false);
                        double sx = 0, sy = 0, sw = 0;
                        for (int y = menuR.Top + 2; y < menuR.Bottom - 2; y++)
                        {
                            for (int x = menuR.Left + 2; x < menuR.Right - 2; x++)
                            {
                                Color c = b.GetPixel(x, y);
                                double luma = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
                                double darkness = Math.Max(0.0, 200.0 - luma);
                                if (darkness > 25.0)
                                {
                                    sx += x * darkness;
                                    sy += y * darkness;
                                    sw += darkness;
                                }
                            }
                        }
                        Check(sw > 100.0, "Menu '...' dots must be clearly rendered over bright Liquid Glass header.");
                        return new PointF((float)(sx / sw), (float)(sy / sw));
                    }
                };

                PointF cRest = measureDotCentroid(false, 1.0);
                PointF cHovBase = measureDotCentroid(true, 1.035);
                foreach (double sc in new[] { 1.035, 1.06, 1.085 })
                {
                    PointF cHov = measureDotCentroid(true, sc);
                    double shiftFromRest = Math.Sqrt(Math.Pow(cHov.X - cRest.X, 2) + Math.Pow(cHov.Y - cRest.Y, 2));
                    double shiftDuringAnim = Math.Sqrt(Math.Pow(cHov.X - cHovBase.X, 2) + Math.Pow(cHov.Y - cHovBase.Y, 2));
                    Check(shiftFromRest < 0.25 && shiftDuringAnim < 0.05,
                        string.Format("Liquid Glass '...' menu dots must stay rock-solid stationary on hover (zero jitter)! scale={0:F3} rest=({1:F2},{2:F2}) hover=({3:F2},{4:F2}) restShift={5:F3} animShift={6:F3}",
                            sc, cRest.X, cRest.Y, cHov.X, cHov.Y, shiftFromRest, shiftDuringAnim));
                }
            }

            // 7. Adaptive header/body divider clarity across ALL styles + bright/dark wallpapers (regression gate for v1.13.4)
            using (var lightWp = new Bitmap(260, 160, PixelFormat.Format32bppArgb))
            using (var darkWp = new Bitmap(260, 160, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(lightWp)) g.Clear(Color.FromArgb(204, 212, 220));
                using (var g = Graphics.FromImage(darkWp)) g.Clear(Color.FromArgb(24, 30, 44));
                var lightSurf = LiquidGlassOpticalEngine.BuildSurfaceFromBitmap(lightWp, new Rectangle(0, 0, 260, 160));
                var darkSurf = LiquidGlassOpticalEngine.BuildSurfaceFromBitmap(darkWp, new Rectangle(0, 0, 260, 160));

                // Liquid Glass dual-etched divider MUST create unmistakable contrast on BOTH light and dark wallpapers!
                foreach (var pair in new[] { Tuple.Create("light", lightSurf), Tuple.Create("dark", darkSurf) })
                {
                    var lgCfg = new FenceConfig { Id = "t_div_lg_" + pair.Item1, Title = "网络", CardKind = CardKinds.Icons, ThemeId = "liquid_clear" };
                    lgCfg.SetTransparencyPercent(40);
                    using (var f = new FenceChromeForm(null, lgCfg))
                    {
                        f.TestOpticalSurfaceOverride = pair.Item2;
                        Rectangle cardR = new Rectangle(0, 0, 260, 160);
                        int hh = f.HeaderHeight;
                        using (var b = new Bitmap(260, 160, PixelFormat.Format32bppPArgb))
                        using (var g = Graphics.FromImage(b))
                        {
                            f.DrawLayeredSurface(g, cardR, false);
                            Color above = b.GetPixel(130, hh - 5);
                            Color rowGroove = b.GetPixel(130, hh - 2);
                            Color rowGleam = b.GetPixel(130, hh - 1);
                            double lAbove = 0.299 * above.R + 0.587 * above.G + 0.114 * above.B;
                            double lGroove = 0.299 * rowGroove.R + 0.587 * rowGroove.G + 0.114 * rowGroove.B;
                            double lGleam = 0.299 * rowGleam.R + 0.587 * rowGleam.G + 0.114 * rowGleam.B;
                            double contrast = Math.Max(Math.Abs(lGroove - lAbove), Math.Abs(lGleam - lGroove));
                            Check(contrast >= 18.0,
                                string.Format("Liquid Glass header/body divider must be clearly legible on {0} wallpaper! above={1:F1} groove={2:F1} gleam={3:F1}",
                                    pair.Item1, lAbove, lGroove, lGleam));
                            // v1.15.2 aesthetic subtlety guard: groove MUST stay light & refined (never a heavy dark charcoal bar!)
                            if (pair.Item1 == "light")
                            {
                                double grooveDrop = lAbove - lGroove;
                                Check(grooveDrop <= 26.0,
                                    string.Format("Liquid Glass divider groove on light wallpaper must stay delicate & refined (lumaDrop={0:F1} > 26 is too dark! above={1:F1} groove={2:F1})",
                                        grooveDrop, lAbove, lGroove));
                            }
                            // Edge-to-edge full-width verification (v1.15.1): divider must NOT fade out early near left/right sides!
                            foreach (int edgeX in new[] { 4, cardR.Width - 5 })
                            {
                                Color eAbove = b.GetPixel(edgeX, hh - 5);
                                Color eGroove = b.GetPixel(edgeX, hh - 2);
                                Color eGleam = b.GetPixel(edgeX, hh - 1);
                                double elAbove = 0.299 * eAbove.R + 0.587 * eAbove.G + 0.114 * eAbove.B;
                                double elGroove = 0.299 * eGroove.R + 0.587 * eGroove.G + 0.114 * eGroove.B;
                                double elGleam = 0.299 * eGleam.R + 0.587 * eGleam.G + 0.114 * eGleam.B;
                                double edgeContrast = Math.Max(Math.Abs(elGroove - elAbove), Math.Abs(elGleam - elGroove));
                                Check(edgeContrast >= 16.0,
                                    string.Format("Liquid Glass divider must run full-width to edgeX={0} (no early fade!) on {1} wallpaper! contrast={2:F1}",
                                        edgeX, pair.Item1, edgeContrast));
                            }
                            Check(b.GetPixel(130, hh + 4).A == 0,
                                "Icon fence divider must stay strictly inside y <= hh-1 so interior stays Alpha==0 click-through!");
                        }
                    }
                }

                // Every card style must render a clearly visible tailored divider strictly inside y <= hh-1
                foreach (string tid in new[] { "acrylic_light", "paper_warm", "skeuo_linen", "skeuo_walnut", "sharp_bauhaus", "sharp_blueprint", "brutal_cream", "brutal_dark" })
                {
                    var scfg = new FenceConfig { Id = "t_div_" + tid, Title = "分区", CardKind = CardKinds.Icons, ThemeId = tid };
                    scfg.SetTransparencyPercent(35);
                    using (var f = new FenceChromeForm(null, scfg))
                    {
                        f.TestOpticalSurfaceOverride = lightSurf;
                        Rectangle cardR = new Rectangle(0, 0, 260, 160);
                        int hh = f.HeaderHeight;
                        using (var b = new Bitmap(260, 160, PixelFormat.Format32bppPArgb))
                        using (var g = Graphics.FromImage(b))
                        {
                            f.DrawLayeredSurface(g, cardR, false);
                            Color hdrMid = b.GetPixel(130, hh - 6);
                            Color divP1 = b.GetPixel(130, hh - 1);
                            Color divP2 = b.GetPixel(130, hh - 2);
                            Color divP3 = b.GetPixel(130, hh - 3);
                            int maxDiff = Math.Max(
                                Math.Abs(divP1.R - hdrMid.R) + Math.Abs(divP1.G - hdrMid.G) + Math.Abs(divP1.B - hdrMid.B),
                                Math.Max(
                                    Math.Abs(divP2.R - hdrMid.R) + Math.Abs(divP2.G - hdrMid.G) + Math.Abs(divP2.B - hdrMid.B),
                                    Math.Abs(divP3.R - hdrMid.R) + Math.Abs(divP3.G - hdrMid.G) + Math.Abs(divP3.B - hdrMid.B)));
                            Check(maxDiff >= 18,
                                string.Format("Style '{0}' must render a clearly distinguishable header/body divider! maxRgbDiff={1}", tid, maxDiff));
                            // Full-width edge-to-edge verification near left & right inner edges (x=4 and x=faceW-5)
                            int styleFaceW = tid.StartsWith("brutal_") ? (cardR.Width - 3) : cardR.Width;
                            foreach (int edgeX in new[] { 4, styleFaceW - 5 })
                            {
                                Color eMid = b.GetPixel(edgeX, hh - 6);
                                Color e1 = b.GetPixel(edgeX, hh - 1);
                                Color e2 = b.GetPixel(edgeX, hh - 2);
                                Color e3 = b.GetPixel(edgeX, hh - 3);
                                int eDiff = Math.Max(
                                    Math.Abs(e1.R - eMid.R) + Math.Abs(e1.G - eMid.G) + Math.Abs(e1.B - eMid.B),
                                    Math.Max(
                                        Math.Abs(e2.R - eMid.R) + Math.Abs(e2.G - eMid.G) + Math.Abs(e2.B - eMid.B),
                                        Math.Abs(e3.R - eMid.R) + Math.Abs(e3.G - eMid.G) + Math.Abs(e3.B - eMid.B)));
                                Check(eDiff >= 16,
                                    string.Format("Style '{0}' divider must run full-width to edgeX={1} without stopping early! edgeDiff={2}", tid, edgeX, eDiff));
                            }
                            Check(b.GetPixel(130, hh + 4).A == 0,
                                "Style '" + tid + "' icon-fence divider must not leak into y >= hh interior.");
                        }
                    }
                }

                // High-transparency light style over dark wallpaper adapts text & divider cleanly
                bool ds, lh;
                Color acr85Dark = LiquidGlassOpticalEngine.ResolveGlassReadableTextColor(
                    darkSurf, new Rectangle(10, 10, 220, 34), FenceTheme.Resolve("acrylic_light"), 15, true, out ds, out lh);
                Check(acr85Dark.R > 220, "85% transparent acrylic_light over dark wallpaper must adapt header ink to luminous white! Got " + acr85Dark);
            }

            // 8. Top-corner single-contour continuity + ZERO '...' hover bleed outside card + Win11 Fluent insertion bar paint (v1.15.0)
            foreach (float testDpi in new[] { 1.0f, 1.25f })
            {
                var cornerCfg = new FenceConfig { Id = "t_corner_" + testDpi, Title = "网络", CardKind = CardKinds.Icons, ThemeId = "liquid_clear" };
                cornerCfg.SetTransparencyPercent(40);
                using (var cf = new FenceChromeForm(null, cornerCfg))
                using (var wp = new Bitmap(360, 240, PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(wp)) g.Clear(Color.FromArgb(148, 178, 198));
                    cf.TestOpticalSurfaceOverride = LiquidGlassOpticalEngine.BuildSurfaceFromBitmap(wp, new Rectangle(0, 0, 360, 240));
                    typeof(FenceChromeForm).GetProperty("DpiScale").SetValue(cf, testDpi);
                    int hh = (int)Math.Round(42 * testDpi);
                    typeof(FenceChromeForm).GetField("_headerHeight", Instance).SetValue(cf, hh);
                    Rectangle cardR = new Rectangle(0, 0, 360, 240);
                    int cr = FenceTheme.Resolve("liquid_clear").GetCornerRadius(testDpi);
                    var mGetMenuRect = typeof(FenceChromeForm).GetMethod("GetMenuButtonRect", Instance, null, new[] { typeof(int) }, null);
                    Rectangle menuR = (Rectangle)mGetMenuRect.Invoke(cf, new object[] { cardR.Width });

                    // Render resting baseline FIRST (no hover), then render full hover directly on '...' menu button!
                    using (var bRest = new Bitmap(cardR.Width, cardR.Height, PixelFormat.Format32bppPArgb))
                    using (var b = new Bitmap(cardR.Width, cardR.Height, PixelFormat.Format32bppPArgb))
                    {
                        using (var gRest = Graphics.FromImage(bRest))
                            cf.DrawLayeredSurface(gRest, cardR, false);

                        // Simulate full hover directly on '...' menu button (blooming pill + bright pointer sheen at right edge!)
                        typeof(FenceChromeForm).GetField("_hoverMenuBtn", Instance).SetValue(cf, true);
                        typeof(FenceChromeForm).GetField("_menuPillScale", Instance).SetValue(cf, 1.08);
                        typeof(FenceChromeForm).GetField("_hoverHeaderActive", Instance).SetValue(cf, true);
                        typeof(FenceChromeForm).GetField("_hoverSheenAlpha", Instance).SetValue(cf, 1.0);
                        typeof(FenceChromeForm).GetField("_hoverSheenX", Instance).SetValue(cf, (double)menuR.Right);
                        // Also enable Win11 Fluent insertion bar inside body to smoke-test its clean capsule rendering!
                        typeof(FenceChromeForm).GetField("_insertionBarRect", Instance).SetValue(cf, new Rectangle(120, hh + 12, Math.Max(3, (int)Math.Round(3 * testDpi)), 56));

                        using (var g = Graphics.FromImage(b))
                            cf.DrawLayeredSurface(g, cardR, false);

                        // a) ZERO 2px transparent moat between outer hairline (row 0 / col 0) and header fill (row 1 / col 1 / col w-2)
                        Check(b.GetPixel(cardR.Width / 2, 1).A >= 245 &&
                              b.GetPixel(1, hh - 4).A >= 245 &&
                              b.GetPixel(cardR.Width - 2, hh - 4).A >= 245,
                            string.Format("Header fill must sit flush at 1px inset (ZERO 2px gap moat!) at DPI={0}. Got topA={1} leftA={2} rightA={3}",
                                testDpi, b.GetPixel(cardR.Width / 2, 1).A, b.GetPixel(1, hh - 4).A, b.GetPixel(cardR.Width - 2, hh - 4).A));

                        // b) ZERO hover highlight or rim bleed strictly outside the Apple G^2 continuous top-left/top-right corners!
                        //    Check BOTH absolute transparency outside the 0.6px AA-padded outer contour AND exact zero delta
                        //    vs resting silhouette on every exterior pixel!
                        float rEff, sEff, pEff;
                        AppleCornerGeometry.ComputeCornerMetrics((cardR.Width - 1) * 0.5f, (cardR.Height - 1) * 0.5f, cr, out rEff, out sEff, out pEff);
                        int bleedPixels = 0;
                        int hoverExteriorDelta = 0;
                        int scanYMax = Math.Min(hh, (int)Math.Ceiling(pEff) + 2);
                        for (int y = 0; y < scanYMax; y++)
                        {
                            float insetOuter = AppleCornerGeometry.ComputeCornerEdgeInset(y + 0.65f, rEff, sEff);
                            int outLimit = (int)Math.Floor(insetOuter - 1.5f);
                            for (int x = 0; x < outLimit; x++)
                            {
                                if (b.GetPixel(x, y).A > 0) bleedPixels++;
                                if (b.GetPixel(cardR.Width - 1 - x, y).A > 0) bleedPixels++;
                            }
                            // Also verify hovering '...' NEVER brightens or increases alpha on ANY exterior/row-0 contact pixel!
                            for (int x = 0; x < cardR.Width; x++)
                            {
                                if (y == 0 || x == 0 || x == cardR.Width - 1)
                                {
                                    Color p0 = bRest.GetPixel(x, y);
                                    Color p1 = b.GetPixel(x, y);
                                    if (p1.A > p0.A + 2 || p1.R > p0.R + 4 || p1.G > p0.G + 4 || p1.B > p0.B + 4)
                                        hoverExteriorDelta++;
                                }
                            }
                        }
                        Check(bleedPixels == 0 && hoverExteriorDelta == 0,
                            string.Format("Hovering '...' menu button must produce ZERO overflow pixels outside the top rounded corners at DPI={0}! bleed={1} extDelta={2}",
                                testDpi, bleedPixels, hoverExteriorDelta));

                        // c) Win11 Fluent 2 insertion bar renders crisp accent core with ZERO chunky dumbbell blobs
                        Color barCore = b.GetPixel(121, hh + 38);
                        Check(barCore.A >= 240, "Win11 Fluent insertion bar core must render crisply.");
                    }
                }
            }
        }

        private static void CheckWallpaperAutoSyncAndAtomicRefresh(string dir)
        {
            // 1. WallpaperChangeTracker detects Slideshow / Spotlight / scaling / solid-color / live-WorkerW changes,
            //    while staying strictly silent on repeated identical polls (zero spurious refreshes!).
            var tracker = new DesktopWallpaperCache.WallpaperChangeTracker();
            string fpSlide1 = "com|4|0|0,0,1920,1200=C:\\Windows\\Web\\Wallpaper\\ThemeC\\img28.jpg#100#500000";
            string fpSlide2 = "com|4|0|0,0,1920,1200=C:\\Windows\\Web\\Wallpaper\\ThemeC\\img29.jpg#200#512000";
            string fpSamePathOverwritten = "com|4|0|0,0,1920,1200=C:\\Windows\\Web\\Wallpaper\\ThemeC\\img29.jpg#200#598765";
            string fpLiveEngine = "live|123456";
            Check(tracker.HasChanged(fpSlide1) && tracker.TryCommitIfChanged(fpSlide1),
                "First wallpaper fingerprint must register as changed and commit cleanly.");
            Check(!tracker.HasChanged(fpSlide1) && !tracker.TryCommitIfChanged(fpSlide1),
                "Repeated identical wallpaper fingerprint must NOT trigger false refreshes.");
            Check(tracker.HasChanged(fpSlide2) && tracker.TryCommitIfChanged(fpSlide2),
                "Windows 11 Slideshow slide advance (img28 -> img29) must be detected immediately.");
            Check(tracker.HasChanged(fpSamePathOverwritten) && tracker.TryCommitIfChanged(fpSamePathOverwritten),
                "In-place wallpaper file overwrite with changed size must be detected immediately.");
            Check(tracker.HasChanged(fpLiveEngine) && tracker.TryCommitIfChanged(fpLiveEngine),
                "Starting live WorkerW wallpaper host must be detected immediately.");
            Check(!tracker.HasChanged("") && !tracker.TryCommitIfChanged(null),
                "Empty/null transient fingerprint must not corrupt tracked state.");

            // 2. Theme filename filter accepts Windows Transcoded* / slideshow.ini / image files and rejects unrelated noise
            Check(FenceManager.IsWallpaperThemeFileName("TranscodedWallpaper"), "TranscodedWallpaper must trigger watcher.");
            Check(FenceManager.IsWallpaperThemeFileName("Transcoded_000"), "Transcoded_000 must trigger watcher.");
            Check(FenceManager.IsWallpaperThemeFileName("slideshow.ini"), "slideshow.ini must trigger watcher.");
            Check(!FenceManager.IsWallpaperThemeFileName("custom.theme"), "Unrelated .theme metadata file should not spam watcher.");

            // 2b. Own-process child windows inside WorkerW (e.g. FenceBackdropForm on Win10/Win11 23H2) must NEVER
            //     be misidentified as a third-party live wallpaper host (Wallpaper Engine)!
            using (var mockWorker = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(10, 10, 220, 160) })
            using (var mockOwnChild = new Panel { Bounds = new Rectangle(10, 10, 160, 120), Visible = true })
            {
                mockWorker.Controls.Add(mockOwnChild);
                mockWorker.Show();
                Application.DoEvents();
                Check(DesktopWallpaperCache.FindAnyLiveWorkerChild(mockWorker.Handle) == IntPtr.Zero,
                    "FindAnyLiveWorkerChild must exclude DeskFences' own process PID so interlayer backdrops never trigger false live-wallpaper mode!");
            }

            // 3. LoadCachedImage + BuildFileMetadataToken reload freshly overwritten image pixels (even on same path!)
            string tempWp = Path.Combine(dir, "live_overwrite_wp.png");
            try
            {
                using (var b1 = new Bitmap(64, 64, PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(b1)) g.Clear(Color.FromArgb(40, 140, 235));
                    b1.Save(tempWp, ImageFormat.Png);
                }
                string tok1 = DesktopWallpaperCache.BuildFileMetadataToken(tempWp);
                long t1, l1;
                Bitmap loaded1 = DesktopWallpaperCache.LoadCachedImage(tempWp, out t1, out l1);
                Check(loaded1 != null && loaded1.GetPixel(32, 32).B > loaded1.GetPixel(32, 32).R + 80,
                    "Initial cached wallpaper image must decode blue test pixels.");

                // Overwrite the SAME path in-place with a warm orange wallpaper of different byte length & timestamp
                using (var b2 = new Bitmap(72, 72, PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(b2))
                    {
                        g.Clear(Color.FromArgb(240, 130, 40));
                        using (var p = new Pen(Color.FromArgb(255, 210, 90), 3f))
                            g.DrawLine(p, 0, 0, 71, 71);
                    }
                    b2.Save(tempWp, ImageFormat.Png);
                }
                File.SetLastWriteTimeUtc(tempWp, new DateTime(t1, DateTimeKind.Utc).AddSeconds(2));
                string tok2 = DesktopWallpaperCache.BuildFileMetadataToken(tempWp);
                Check(!string.Equals(tok1, tok2, StringComparison.Ordinal),
                    "BuildFileMetadataToken must change when the same wallpaper file is overwritten in-place.");
                long t2, l2;
                Bitmap loaded2 = DesktopWallpaperCache.LoadCachedImage(tempWp, out t2, out l2);
                Check(loaded2 != null && loaded2.GetPixel(36, 12).R > loaded2.GetPixel(36, 12).B + 80,
                    "LoadCachedImage must reload fresh orange pixels instead of returning stale cached blue bitmap!");

                // 4. Atomic optical surface replacement updates Generation AND visibly updates BOTH Icon Fence
                //    (Chrome header + Backdrop body) AND Widget Card (Chrome body) with ZERO stale wallpaper residue!
                Rectangle monBounds = Screen.PrimaryScreen != null ? Screen.PrimaryScreen.Bounds : new Rectangle(0, 0, 1920, 1080);
                Rectangle cardRect = new Rectangle(monBounds.X + 40, monBounds.Y + 40, 260, 180);
                string monKey = LiquidGlassOpticalEngine.FormatMonitorKey(monBounds);

                using (var blueWp = new Bitmap(360, 260, PixelFormat.Format32bppArgb))
                using (var orangeWp = new Bitmap(360, 260, PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(blueWp)) g.Clear(Color.FromArgb(45, 145, 240));
                    using (var g = Graphics.FromImage(orangeWp)) g.Clear(Color.FromArgb(242, 132, 42));

                    var surfBlue = LiquidGlassOpticalEngine.BuildSurfaceFromBitmap(blueWp, new Rectangle(monBounds.X, monBounds.Y, 360, 260));
                    var surfOrange = LiquidGlassOpticalEngine.BuildSurfaceFromBitmap(orangeWp, new Rectangle(monBounds.X, monBounds.Y, 360, 260));

                    int genBlue = LiquidGlassOpticalEngine.ReplaceSurfacesAtomically(
                        new Dictionary<string, LiquidGlassOpticalEngine.OpticalSurface>(StringComparer.Ordinal) { { monKey, surfBlue } });
                    bool isCached;
                    var gotBlue = LiquidGlassOpticalEngine.TryGetCachedSurfaceForRect(cardRect, out isCached);
                    Check(isCached && gotBlue != null && gotBlue.Generation == genBlue,
                        "ReplaceSurfacesAtomically must atomically populate monitor surface with matching Generation.");

                    // Paint both an Icon Fence (header + backdrop) and a Widget Card (clock) on the blue wallpaper
                    var iconCfg = new FenceConfig { Id = "t_wp_icon", Title = "网络", CardKind = CardKinds.Icons, ThemeId = "liquid_clear" };
                    iconCfg.SetTransparencyPercent(40);
                    var widgetCfg = new FenceConfig
                    {
                        Id = "t_wp_clock",
                        Title = "时钟",
                        CardKind = CardKinds.Clock,
                        ThemeId = "liquid_clear",
                        WidgetData = WidgetCardData.CreateStarterData(CardKinds.Clock)
                    };
                    widgetCfg.SetTransparencyPercent(40);

                    using (var iconForm = new FenceChromeForm(null, iconCfg))
                    using (var widgetForm = new FenceChromeForm(null, widgetCfg))
                    using (var backdrop = new FenceBackdropForm())
                    {
                        iconForm.TestOpticalSurfaceOverride = gotBlue;
                        widgetForm.TestOpticalSurfaceOverride = gotBlue;
                        Color hdrBlue, widBlue, bdBlue;
                        using (var b = new Bitmap(cardRect.Width, cardRect.Height, PixelFormat.Format32bppPArgb))
                        using (var g = Graphics.FromImage(b))
                        {
                            iconForm.DrawLayeredSurface(g, cardRect, false);
                            hdrBlue = b.GetPixel(150, 12);
                        }
                        using (var b = new Bitmap(cardRect.Width, cardRect.Height, PixelFormat.Format32bppPArgb))
                        using (var g = Graphics.FromImage(b))
                        {
                            widgetForm.DrawLayeredSurface(g, cardRect, false);
                            widBlue = b.GetPixel(150, cardRect.Height - 24);
                        }
                        var theme = FenceTheme.Resolve(iconCfg);
                        Rectangle bodyRect = new Rectangle(cardRect.X + 1, cardRect.Y + iconForm.HeaderHeight, cardRect.Width - 2, cardRect.Height - iconForm.HeaderHeight - 1);
                        backdrop.SyncVisuals(cardRect, bodyRect, theme, iconCfg.EffectiveOpacityPercent, theme.GetCornerRadius(1f) - 1, 1f, false, gotBlue);
                        Check(typeof(FenceBackdropForm).GetField("_opticalBmp", Instance) == null,
                            "FenceBackdropForm must NOT keep a duplicate _opticalBmp alongside _paintDib.");
                        Check(backdrop.HasPaintDib && backdrop.PaintDibWidth > 0 && backdrop.PaintDibHeight > 0,
                            "FenceBackdropForm must render optical glass directly into _paintDib over blue wallpaper.");
                        bdBlue = backdrop.SamplePaintDibPixel(backdrop.PaintDibWidth / 2, backdrop.PaintDibHeight / 2);
                        Check(hdrBlue.B > hdrBlue.R + 20 && widBlue.B > widBlue.R + 20 && bdBlue.B > bdBlue.R + 20,
                            string.Format("Before wallpaper switch, header/widget/backdrop must reflect blue wallpaper! hdr={0} wid={1} bd={2}", hdrBlue, widBlue, bdBlue));

                        // Now atomically switch wallpaper to warm orange (simulating Slideshow / Spotlight change!)
                        int genOrange = LiquidGlassOpticalEngine.ReplaceSurfacesAtomically(
                            new Dictionary<string, LiquidGlassOpticalEngine.OpticalSurface>(StringComparer.Ordinal) { { monKey, surfOrange } });
                        Check(genOrange == genBlue + 1, "ReplaceSurfacesAtomically must increment OpticalSurface Generation.");
                        var gotOrange = LiquidGlassOpticalEngine.TryGetCachedSurfaceForRect(cardRect, out isCached);
                        Check(isCached && gotOrange != null && gotOrange.Generation == genOrange,
                            "After atomic swap, TryGetCachedSurfaceForRect must immediately return new orange surface.");

                        iconForm.TestOpticalSurfaceOverride = gotOrange;
                        widgetForm.TestOpticalSurfaceOverride = gotOrange;
                        Color hdrOrange, widOrange, bdOrange;
                        using (var b = new Bitmap(cardRect.Width, cardRect.Height, PixelFormat.Format32bppPArgb))
                        using (var g = Graphics.FromImage(b))
                        {
                            iconForm.DrawLayeredSurface(g, cardRect, false);
                            hdrOrange = b.GetPixel(150, 12);
                        }
                        using (var b = new Bitmap(cardRect.Width, cardRect.Height, PixelFormat.Format32bppPArgb))
                        using (var g = Graphics.FromImage(b))
                        {
                            widgetForm.DrawLayeredSurface(g, cardRect, false);
                            widOrange = b.GetPixel(150, cardRect.Height - 24);
                        }
                        backdrop.SyncVisuals(cardRect, bodyRect, theme, iconCfg.EffectiveOpacityPercent, theme.GetCornerRadius(1f) - 1, 1f, false, gotOrange);
                        Check(backdrop.HasPaintDib && backdrop.PaintDibWidth > 0 && backdrop.PaintDibHeight > 0,
                            "FenceBackdropForm must re-render optical glass into _paintDib after Generation bump.");
                        bdOrange = backdrop.SamplePaintDibPixel(backdrop.PaintDibWidth / 2, backdrop.PaintDibHeight / 2);
                        Check(hdrOrange.R > hdrOrange.B + 20 && widOrange.R > widOrange.B + 20 && bdOrange.R > bdOrange.B + 20,
                            string.Format("After wallpaper switch, header/widget/backdrop MUST reflect new orange wallpaper (ZERO stale blue cache)! hdr={0} wid={1} bd={2}",
                                hdrOrange, widOrange, bdOrange));
                    }
                }
            }
            finally
            {
                DesktopWallpaperCache.Invalidate();
                try { if (File.Exists(tempWp)) File.Delete(tempWp); } catch { }
            }
        }

        private static void CheckSettingsWindowAndStreamlinedTray(string dir)
        {
            // 1. New AppConfig flags default to true for legacy JSON and persist false cleanly
            string legPath = Path.Combine(dir, "settings_legacy_flags.json");
            File.WriteAllText(legPath, "{\"Fences\":[]}");
            var legCfg = AppConfig.Load(legPath);
            Check(legCfg.AutoSyncStyleTransparency && legCfg.AllowSqueezeOnCreate,
                "Legacy config without v1.18 flags must default AutoSyncStyleTransparency & AllowSqueezeOnCreate to true.");

            legCfg.AutoSyncStyleTransparency = false;
            legCfg.AllowSqueezeOnCreate = false;
            string flagPath = Path.Combine(dir, "settings_flags_roundtrip.json");
            legCfg.Save(flagPath);
            var flagLoaded = AppConfig.Load(flagPath);
            Check(!flagLoaded.AutoSyncStyleTransparency && !flagLoaded.AllowSqueezeOnCreate,
                "Explicit false values for AutoSyncStyleTransparency & AllowSqueezeOnCreate must persist across Save/Load.");

            // 2. AllowSqueezeOnCreate=false strictly forbids squeezed fallback placement when only squeezed slot fits
            var sqMetrics = new DesktopGridMetrics { OriginX = 0, OriginY = 0, CellWidth = 100, CellHeight = 100 };
            var sqArea = new Rectangle(0, 0, 4, 4); // width 4: existing 3-col fence at X=0..2 leaves only squeezed slots (X=1 flush-squeezed or X=2 bezel-squeezed)!
            var existingFence = new FenceConfig { Id = "f_exist", OuterCol = 0, OuterRow = 0, OuterCols = 3, OuterRows = 4 };
            Rectangle withSqueeze = FenceManager.FindIconFreeFencePlacement(
                new[] { existingFence }, new HashSet<long>(), new[] { sqArea }, sqArea,
                new Point(1, 0), new Size(3, 4), sqMetrics, 1.0f, new Size(3, 4), allowSqueezeFallback: true);
            Rectangle noSqueeze = FenceManager.FindIconFreeFencePlacement(
                new[] { existingFence }, new HashSet<long>(), new[] { sqArea }, sqArea,
                new Point(1, 0), new Size(3, 4), sqMetrics, 1.0f, new Size(3, 4), allowSqueezeFallback: false);
            Check(!withSqueeze.IsEmpty && noSqueeze.IsEmpty,
                "FindIconFreeFencePlacement must honor allowSqueezeFallback=false by refusing squeezed fallback placements.");

            // 3. Streamlined tray right-click menu: "打开设置" at top with NO "双击图标" hint text!
            var cfg = new AppConfig();
            cfg.Fences.Add(new FenceConfig { Id = "s_f1", Title = "工作文档", CardKind = CardKinds.Icons, OuterCol = 0, OuterRow = 0, OuterCols = 4, OuterRows = 4, ThemeId = "liquid_clear" });
            cfg.Fences.Add(new FenceConfig { Id = "s_f2", Title = "今日待办", CardKind = CardKinds.Todo, OuterCol = 5, OuterRow = 0, OuterCols = 4, OuterRows = 4, ThemeId = "liquid_clear", WidgetData = WidgetCardData.CreateStarterData(CardKinds.Todo) });
            cfg.ActiveProfileKey = "prof_active";
            cfg.DisplayProfiles["prof_active"] = new DisplayProfile { Key = "prof_active", Label = "当前主屏 2560×1440" };
            cfg.DisplayProfiles["prof_old"] = new DisplayProfile { Key = "prof_old", Label = "旧屏幕 1920×1080" };

            var mgr = (FenceManager)FormatterServices.GetUninitializedObject(typeof(FenceManager));
            typeof(FenceManager).GetField("<Config>k__BackingField", Instance).SetValue(mgr, cfg);
            typeof(FenceManager).GetField("_forms", Instance).SetValue(mgr, new Dictionary<string, FenceChromeForm>());
            typeof(FenceManager).GetField("_exiting", Instance).SetValue(mgr, true);

            using (var tray = mgr.BuildTrayContextMenu(1.0f, true, Color.FromArgb(0, 120, 212)))
            {
                var menuItems = tray.Items.OfType<Win11MenuItem>().ToList();
                Check(menuItems.Count > 0 && menuItems[0].Text == "打开设置",
                    "First tray menu item must be '打开设置'.");
                Check(string.IsNullOrEmpty(menuItems[0].HintText) || !menuItems[0].HintText.Contains("双击"),
                    "Tray menu '打开设置' must NOT show a '双击图标' hint label.");
                Check(menuItems.Any(i => i.Text == "框选区域新建分区") &&
                      menuItems.Any(i => i.Text == "新建空白分区") &&
                      menuItems.Any(i => i.Text == "新建功能卡片") &&
                      menuItems.Any(i => i.Text == "锁定位置与大小") &&
                      menuItems.Any(i => i.Text == "隐藏所有桌面卡片") &&
                      menuItems.Any(i => i.Text == "退出" + AppBrandIcon.BrandDisplayName),
                    "Streamlined tray menu must preserve all essential quick actions with 方糖桌面 branding.");
                Check(!menuItems.Any(i => i.Text == "开机自动启动" || i.Text == "外观风格" || i.Text == "关于 DeskFences" || i.Text == "关于方糖桌面"),
                    "Settings-owned options (Startup/Style/About) must be consolidated into SettingsForm rather than cluttering tray menu.");
            }

            // 3b. Brand Identity & Multi-Size Native Icon Verification (方糖桌面 · 白底暖橘小方糖)
            Check(AppBrandIcon.BrandDisplayName == "方糖桌面", "BrandDisplayName must be '方糖桌面'.");
            using (var trayIco1 = AppBrandIcon.CreateTrayIcon(1.0f))
            using (var trayIcoHi = AppBrandIcon.CreateTrayIcon(1.5f))
            using (var winIco = AppBrandIcon.CreateWindowIcon(1.25f))
            {
                Check(trayIco1 != null && trayIco1.Width >= 16 && trayIcoHi != null && trayIcoHi.Width >= 16 && winIco != null && winIco.Width >= 24,
                    "AppBrandIcon must generate crisp native tray and window icons across DPI scales.");
            }
            byte[] icoBytes = AppBrandIcon.BuildMultiSizeIcoBytes(new[] { 16, 20, 24, 32, 48, 64, 128, 256 });
            Check(icoBytes.Length > 4096 && icoBytes[0] == 0 && icoBytes[1] == 0 && icoBytes[2] == 1 && icoBytes[3] == 0 && icoBytes[4] == 8 && icoBytes[5] == 0,
                "Multi-size ICO generator must emit a valid 8-resolution Windows ICO header.");
            using (var bmpLogo = AppBrandIcon.RenderBitmap(48))
            {
                Check(bmpLogo.GetPixel(0, 0).A == 0 && bmpLogo.GetPixel(47, 47).A == 0 && bmpLogo.GetPixel(24, 24).A == 0,
                    "Borderless sugar-cube icon must keep outer corners and center Y-seam cleanly transparent (no white box!).");
                int whiteTilePx = 0, warmOrangeCubePx = 0;
                for (int ly = 1; ly < 47; ly++)
                {
                    for (int lx = 1; lx < 47; lx++)
                    {
                        Color p = bmpLogo.GetPixel(lx, ly);
                        if (p.A > 200 && p.R > 240 && p.G > 240 && p.B > 240) whiteTilePx++;
                        if (p.A > 240 && p.R > 215 && p.G >= 65 && p.G <= 225 && p.B < 140) warmOrangeCubePx++;
                    }
                }
                Check(whiteTilePx == 0 && warmOrangeCubePx >= 750,
                    string.Format("Borderless brand icon must have ZERO white tile pixels and bold warm tangerine 3-face cube! whitePx={0} orangePx={1}", whiteTilePx, warmOrangeCubePx));
            }

            // 4. SettingsForm full 5-tab render, dynamic accent color following, live appearance & card/profile/backup controls
            using (var sf = new SettingsForm(mgr, 0))
            using (var bmp = new Bitmap(920, 680, PixelFormat.Format32bppPArgb))
            {
                sf.Size = new Size(920, 680);
                // Render all 5 tabs cleanly with zero exceptions & verify live hit registration
                for (int tab = 0; tab < 5; tab++)
                {
                    sf.SelectTab(tab);
                    sf.RenderToBitmap(bmp);
                    Check(sf.SelectedTab == tab && sf.RegisteredHitCount >= 6,
                        "SettingsForm tab " + tab + " must render cleanly and register interactive hit regions.");
                }

                // Tab 0 (常规): lock & squeeze toggles work live (and no double-click setting row)
                sf.SelectTab(0);
                sf.RenderToBitmap(bmp);
                Check(sf.SimulateClickById("tgl_lock") && mgr.IsLocked,
                    "Clicking '锁定分区位置与大小' toggle in SettingsForm must update Config.Locked.");
                Check(sf.SimulateClickById("tgl_squeeze") && !mgr.AllowSqueezeOnCreate,
                    "Clicking '允许挤压邻近卡片' toggle in SettingsForm must update Config.AllowSqueezeOnCreate.");
                Check(!sf.SimulateClickById("cmb_tray_dblclick"),
                    "SettingsForm must NOT expose a redundant tray double-click setting control.");

                // Tab 1 (外观): dynamic accent color following + visual style gallery + calm studio mat (zero garish electric-blue wall!)
                sf.SelectTab(1);
                sf.RenderToBitmap(bmp);
                // Verify gallery studio mat stays calm low-chroma neutral (no saturated electric-blue B-R > 70 backdrop)
                int glaringBluePixels = 0;
                for (int gy = 220; gy < 490; gy += 6)
                {
                    for (int gx = 230; gx < 880; gx += 8)
                    {
                        Color px = bmp.GetPixel(gx, gy);
                        if (px.B > 210 && (px.B - px.R) > 95 && px.G < 165)
                            glaringBluePixels++;
                    }
                }
                Check(glaringBluePixels == 0,
                    "Appearance style gallery must use calm low-chroma studio mats instead of glaring electric-blue backdrops (found " + glaringBluePixels + " glaring blue pixels).");
                Check(sf.SimulateClickById("style_brutal_cream") &&
                      mgr.GetGlobalThemeId() == "brutal_cream" &&
                      mgr.GetGlobalTransparencyPercent() == 0,
                    "Clicking a style tile in SettingsForm must apply theme and auto-sync its recommended transparency.");
                sf.RenderToBitmap(bmp);
                Check(sf.SimulateClickById("cat_1"), "Clicking Liquid Glass category filter must succeed.");
                sf.RenderToBitmap(bmp);
                Check(sf.SimulateClickById("tgl_autosync") && !mgr.AutoSyncStyleTransparency,
                    "Disabling auto-sync recommended transparency must persist in Config.");
                sf.RenderToBitmap(bmp);
                Check(sf.SimulateClickById("style_liquid_clear") &&
                      mgr.GetGlobalThemeId() == "liquid_clear" &&
                      mgr.GetGlobalTransparencyPercent() == 0,
                    "When AutoSyncStyleTransparency is off, switching style must preserve the user's current transparency.");

                // Accent color sync: pick coral orange (#F97316) -> SettingsForm itself must live-tint its UI!
                sf.RenderToBitmap(bmp);
                Check(sf.SimulateClickById("acc_4") &&
                      mgr.GetGlobalAccentSetting() == "#F97316" &&
                      sf.ActiveAccentColor == Color.FromArgb(249, 115, 22),
                    "Picking an accent color swatch in SettingsForm must immediately update both global accent and SettingsForm.ActiveAccentColor!");
                sf.RenderToBitmap(bmp);
                // Verify orange accent pixel actually rendered onto the left nav active indicator bar!
                bool foundOrangeAccentPx = false;
                for (int y = 70; y < 220 && !foundOrangeAccentPx; y++)
                {
                    for (int x = 8; x < 30; x++)
                    {
                        Color px = bmp.GetPixel(x, y);
                        if (px.R > 220 && px.G > 80 && px.G < 150 && px.B < 60)
                        {
                            foundOrangeAccentPx = true;
                            break;
                        }
                    }
                }
                Check(foundOrangeAccentPx,
                    "SettingsForm navigation indicator & chrome must visually follow the active accent color (#F97316)!");

                // Tab 2 (卡片管理) & Tab 3 (屏幕与备份): rename, profile cleanup, export/import
                Check(mgr.RenameFence("s_f1", "项目资料") && cfg.Fences[0].Title == "项目资料",
                    "RenameFence must update card title cleanly.");
                Check(!mgr.DeleteSavedDisplayProfile("prof_active") && mgr.DeleteSavedDisplayProfile("prof_old") &&
                      cfg.DisplayProfiles.ContainsKey("prof_active") && !cfg.DisplayProfiles.ContainsKey("prof_old"),
                    "DeleteSavedDisplayProfile must remove inactive display profiles while protecting the active profile.");

                string expPath = Path.Combine(dir, "exported_backup.json");
                string ioErr;
                Check(mgr.ExportConfigToFile(expPath, out ioErr) && File.Exists(expPath),
                    "ExportConfigToFile must write a valid JSON backup file: " + ioErr);
                cfg.Fences[0].Title = "临时改动";
                Check(mgr.ImportConfigFromFile(expPath, out ioErr) &&
                      mgr.Config.Fences.Any(f => f.Title == "项目资料"),
                    "ImportConfigFromFile must restore the exported configuration cleanly: " + ioErr);

                // Tab 4 (关于): reset appearance back to default
                sf.SelectTab(4);
                sf.RenderToBitmap(bmp);
                Check(sf.SimulateClickById("ab_reset") &&
                      mgr.GetGlobalThemeId() == "liquid_clear" &&
                      mgr.GetGlobalAccentSetting() == "" &&
                      mgr.AutoSyncStyleTransparency &&
                      mgr.GetGlobalTransparencyPercent() == 35,
                    "ResetAppearanceToDefault in About tab must restore liquid_clear, system accent, and recommended 35% transparency.");
            }
        }

        private static void CheckTodoSchedulesAndCalendarIntegration(string dir)
        {
            DateTime today = new DateTime(2026, 12, 3);
            DateTime nowMidday = new DateTime(2026, 12, 3, 12, 0, 0);

            // 1. Optional Start Date/Time + Optional Due Date/Time permutations & normalization
            var undated = new TodoItemData { Text = "随手记录", StartTime = "09:00", DueTime = "18:00" };
            undated.NormalizeSchedule();
            Check(!undated.HasAnySchedule && undated.StartTime == null && undated.DueTime == null && !undated.IsOverdue(nowMidday),
                "Orphan times without a date must be cleared cleanly and undated tasks must never report overdue.");

            var startOnly = new TodoItemData { Text = "仅开始日期", StartDate = "2026-12-03" };
            startOnly.NormalizeSchedule();
            Check(startOnly.HasStartDate && !startOnly.HasDueDate && startOnly.StartTime == null &&
                  startOnly.OccursOnDate(today) && !startOnly.OccursOnDate(today.AddDays(1)) &&
                  !startOnly.IsOverdue(nowMidday),
                "Start-date-only todo must match its start day without requiring a time or due date.");

            var dueTimed = new TodoItemData { Text = "下午评审", DueDate = "2026-12-03", DueTime = "9:5" };
            dueTimed.NormalizeSchedule();
            Check(dueTimed.DueTime == "09:05" && dueTimed.IsOverdue(nowMidday),
                "Due time must normalize to HH:mm and trigger overdue once current time passes DueDate+DueTime.");
            dueTimed.Done = true;
            Check(!dueTimed.IsOverdue(nowMidday), "Completed todos must never report overdue.");

            var dueLater = new TodoItemData { Text = "傍晚提交", DueDate = "2026-12-03", DueTime = "18:00" };
            dueLater.NormalizeSchedule();
            Check(!dueLater.IsOverdue(nowMidday) && dueLater.FormatForDateAgenda(today).Contains("18:00"),
                "Future due time on same day must not be overdue and must format its time for Calendar agenda.");

            var spanTask = new TodoItemData
            {
                Text = "跨天冲刺",
                StartDate = "2026-12-03",
                StartTime = "10:00",
                DueDate = "2026-12-05",
                DueTime = "17:30",
                Priority = 1
            };
            spanTask.NormalizeSchedule();
            Check(spanTask.OccursOnDate(new DateTime(2026, 12, 3)) &&
                  spanTask.OccursOnDate(new DateTime(2026, 12, 4)) &&
                  spanTask.OccursOnDate(new DateTime(2026, 12, 5)) &&
                  !spanTask.OccursOnDate(new DateTime(2026, 12, 2)) &&
                  !spanTask.OccursOnDate(new DateTime(2026, 12, 6)),
                "Multi-day start-to-due todo must appear on every day within [StartDate, DueDate] inclusive.");

            // 2. JSON round-trip persistence for optional start/due fields
            var cfg = new AppConfig();
            DateTime realToday = DateTime.Today;
            var todoCfg = new FenceConfig
            {
                Id = "sync_todo",
                Title = "待办",
                CardKind = CardKinds.Todo,
                ThemeId = "acrylic_dark",
                WidgetData = new WidgetCardData
                {
                    TodoItems = new List<TodoItemData>
                    {
                        new TodoItemData
                        {
                            Id = "td_today",
                            Text = "今日联动评审",
                            Priority = 2,
                            StartDate = realToday.ToString("yyyy-MM-dd"),
                            StartTime = "10:00",
                            DueDate = realToday.ToString("yyyy-MM-dd"),
                            DueTime = "11:30"
                        },
                        new TodoItemData
                        {
                            Id = "td_undated",
                            Text = "无日期灵感",
                            Priority = 0
                        },
                        new TodoItemData
                        {
                            Id = "td_done",
                            Text = "已完成事项",
                            Done = true
                        }
                    }
                }
            };
            var calCfg = new FenceConfig
            {
                Id = "sync_cal",
                Title = "日历",
                CardKind = CardKinds.Calendar,
                ThemeId = "acrylic_dark",
                WidgetData = new WidgetCardData()
            };
            cfg.Fences.Add(todoCfg);
            cfg.Fences.Add(calCfg);

            string schedPath = Path.Combine(dir, "todo_schedule_roundtrip.json");
            cfg.Save(schedPath);
            var reloaded = AppConfig.Load(schedPath);
            var rTodo = reloaded.Fences.Single(f => f.Id == "sync_todo").WidgetData.TodoItems.Single(x => x.Id == "td_today");
            Check(rTodo.StartDate == realToday.ToString("yyyy-MM-dd") && rTodo.StartTime == "10:00" &&
                  rTodo.DueDate == realToday.ToString("yyyy-MM-dd") && rTodo.DueTime == "11:30",
                "Optional StartDate/StartTime/DueDate/DueTime must survive JSON save/load round-trip.");

            // 3. Calendar <-> Todo live rendering & direct checkbox toggle from Calendar agenda
            var mgr = (FenceManager)FormatterServices.GetUninitializedObject(typeof(FenceManager));
            typeof(FenceManager).GetField("<Config>k__BackingField", Instance).SetValue(mgr, cfg);
            typeof(FenceManager).GetField("_forms", Instance).SetValue(mgr, new Dictionary<string, FenceChromeForm>());
            typeof(FenceManager).GetField("_knownIconCells", Instance).SetValue(mgr, new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase));
            typeof(FenceManager).GetField("_exiting", Instance).SetValue(mgr, true);

            var linkedToday = DesktopWidgetRenderer.CollectLinkedTodosForDate(cfg.Fences, realToday);
            Check(linkedToday.Count == 1 && linkedToday[0].Item.Id == "td_today",
                "Calendar date collector must match scheduled Todo items for today and ignore undated items.");

            // Verify Calendar renders linked agenda items in both stacked (340x310) and wide split (540x310) layouts
            Size[] calSizes = { new Size(340, 310), new Size(540, 310) };
            using (var calForm = new FenceChromeForm(mgr, calCfg))
            {
                foreach (Size sz in calSizes)
                {
                    calForm.Size = sz;
                    using (var bmp = new Bitmap(sz.Width, sz.Height, PixelFormat.Format32bppPArgb))
                    using (var g = Graphics.FromImage(bmp))
                        calForm.DrawLayeredSurface(g);

                    Check(calForm.WidgetState.HitRegions.Any(h => h.Action == "cal_add_todo"),
                        "Calendar agenda at " + sz + " must expose '+ 待办' quick-add action when a Todo card exists.");
                    Check(calForm.WidgetState.HitRegions.Any(h => h.Action == "cal_todo_toggle" && h.TargetId == "sync_todo|td_today"),
                        "Calendar agenda at " + sz + " must expose interactive todo checkbox toggle.");
                    Check(calForm.WidgetState.HitRegions.Any(h => h.Action == "cal_todo_edit" && h.TargetId == "sync_todo|td_today"),
                        "Calendar agenda at " + sz + " must expose interactive todo edit hit region.");
                }

                // Toggle the linked Todo checkbox directly from inside the Calendar card!
                var calToggle = calForm.WidgetState.HitRegions.First(h => h.Action == "cal_todo_toggle" && h.TargetId == "sync_todo|td_today");
                Point pt = new Point(calToggle.Bounds.Left + calToggle.Bounds.Width / 2, calToggle.Bounds.Top + calToggle.Bounds.Height / 2);
                Check(DesktopWidgetRenderer.HandleClick(calForm, mgr, calForm.WidgetState, pt, false),
                    "Clicking a linked Todo checkbox inside Calendar must be handled.");
                Check(todoCfg.WidgetData.TodoItems.Single(x => x.Id == "td_today").Done,
                    "Toggling a linked Todo from Calendar must mark the Todo item Done=true in the Todo card!");
            }

            // 4. Todo filter toggle & strict non-overlap between todo_prio and todo_del
            using (var todoForm = new FenceChromeForm(mgr, todoCfg))
            {
                todoForm.Size = new Size(340, 310);
                using (var bmp = new Bitmap(todoForm.Width, todoForm.Height, PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                    todoForm.DrawLayeredSurface(g);

                var prioHit = todoForm.WidgetState.HitRegions.First(h => h.Action == "todo_prio" && h.TargetId == "td_undated");
                var delHit = todoForm.WidgetState.HitRegions.First(h => h.Action == "todo_del" && h.TargetId == "td_undated");
                Check(!prioHit.Bounds.IntersectsWith(delHit.Bounds),
                    "Todo priority hit box and delete hit box must remain strictly disjoint even when unhovered!");

                var filterHit = todoForm.WidgetState.HitRegions.First(h => h.Action == "todo_filter");
                Point fPt = new Point(filterHit.Bounds.Left + filterHit.Bounds.Width / 2, filterHit.Bounds.Top + filterHit.Bounds.Height / 2);
                Check(DesktopWidgetRenderer.HandleClick(todoForm, mgr, todoForm.WidgetState, fPt, false) && todoForm.WidgetState.TodoHideCompleted,
                    "Clicking Todo filter pill must toggle TodoHideCompleted=true.");
                using (var bmp = new Bitmap(todoForm.Width, todoForm.Height, PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                    todoForm.DrawLayeredSurface(g);
                Check(!todoForm.WidgetState.HitRegions.Any(h => h.TargetId == "td_done"),
                    "When TodoHideCompleted is active, completed Todo items must be hidden from the list.");
            }
        }

        private static void CheckUnifiedStoreTransitionsAndResponsiveFixes(string dir)
        {
            DateTime today = DateTime.Today;
            string todayKey = today.ToString("yyyy-MM-dd");

            // 1. Unified WidgetStoreData: deleting ALL widget cards & restarting MUST NOT lose ANY user data!
            var cfg = new AppConfig();
            var fTodo = new FenceConfig { Id = "u_todo", Title = "待办", CardKind = CardKinds.Todo, WidgetData = cfg.CreateOrRestoreWidgetData(CardKinds.Todo) };
            fTodo.WidgetData.TodoItems.Clear();
            fTodo.WidgetData.TodoItems.Add(new TodoItemData { Id = "keep_td", Text = "删卡也要保留的待办", Priority = 2, DueDate = todayKey, DueTime = "16:30" });

            var fCal = new FenceConfig { Id = "u_cal", Title = "日历", CardKind = CardKinds.Calendar, WidgetData = cfg.CreateOrRestoreWidgetData(CardKinds.Calendar) };
            fCal.WidgetData.CalendarNotes[todayKey] = "删卡也要保留的备忘";

            var fCd = new FenceConfig { Id = "u_cd", Title = "倒数日", CardKind = CardKinds.Countdown, WidgetData = cfg.CreateOrRestoreWidgetData(CardKinds.Countdown) };
            fCd.WidgetData.CountdownItems.Clear();
            fCd.WidgetData.CountdownItems.Add(new CountdownItemData { Id = "keep_cd", Title = "重要里程碑", TargetDate = today.AddDays(45).ToString("yyyy-MM-dd") });

            var fNote = new FenceConfig { Id = "u_note", Title = "便签", CardKind = CardKinds.Note, WidgetData = cfg.CreateOrRestoreWidgetData(CardKinds.Note) };
            fNote.WidgetData.NoteText = "统一保存的重要便签内容";

            var fClk = new FenceConfig { Id = "u_clk", Title = "时钟", CardKind = CardKinds.Clock, WidgetData = cfg.CreateOrRestoreWidgetData(CardKinds.Clock) };
            fClk.WidgetData.ClockMode = "pomodoro";
            fClk.WidgetData.PomodoroCompletedToday = 4;

            cfg.Fences.AddRange(new[] { fTodo, fCal, fCd, fNote, fClk });

            // Simulate deleting ALL 5 widget cards cleanly
            foreach (var f in cfg.Fences.ToArray())
            {
                cfg.CaptureFenceIntoWidgetStore(f);
                cfg.Fences.Remove(f);
            }
            Check(cfg.Fences.Count == 0, "All widget cards must be removed before persistence check.");

            string storePath = Path.Combine(dir, "unified_widget_store.json");
            cfg.Save(storePath);
            var reloaded = AppConfig.Load(storePath);
            Check(reloaded != null && reloaded.Fences.Count == 0 && reloaded.WidgetStore != null,
                "Reloaded config with 0 cards must still contain unified WidgetStore.");

            // Re-creating cards MUST automatically restore ALL previously entered user data!
            var restoredTodo = reloaded.CreateOrRestoreWidgetData(CardKinds.Todo);
            var restoredCal = reloaded.CreateOrRestoreWidgetData(CardKinds.Calendar);
            var restoredCd = reloaded.CreateOrRestoreWidgetData(CardKinds.Countdown);
            var restoredNote = reloaded.CreateOrRestoreWidgetData(CardKinds.Note);
            var restoredClk = reloaded.CreateOrRestoreWidgetData(CardKinds.Clock);

            Check(restoredTodo.TodoItems.Count == 1 && restoredTodo.TodoItems[0].Id == "keep_td",
                "Recreating Todo card after deletion must restore saved Todo items from WidgetStore.");
            Check(restoredCal.CalendarNotes.ContainsKey(todayKey) && restoredCal.CalendarNotes[todayKey] == "删卡也要保留的备忘",
                "Recreating Calendar card after deletion must restore saved Calendar notes from WidgetStore.");
            Check(restoredCd.CountdownItems.Count == 1 && restoredCd.CountdownItems[0].Title == "重要里程碑",
                "Recreating Countdown card after deletion must restore saved Countdown items from WidgetStore.");
            Check(restoredNote.NoteText != "统一保存的重要便签内容",
                "Sticky Note cards must bind strictly to their individual card (deleting a Note card clears that note rather than restoring it on new Note cards).");
            Check(restoredClk.ClockMode == "pomodoro" && restoredClk.PomodoroCompletedToday == 4,
                "Recreating Clock card after deletion must restore saved Pomodoro mode and daily count.");

            // Calendar <-> Unified Store works even with ZERO Todo cards in reloaded.Fences!
            var calOnly = new FenceConfig { Id = "u_cal_only", Title = "日历", CardKind = CardKinds.Calendar, WidgetData = restoredCal };
            reloaded.Fences.Add(calOnly);
            var mgr = (FenceManager)FormatterServices.GetUninitializedObject(typeof(FenceManager));
            typeof(FenceManager).GetField("<Config>k__BackingField", Instance).SetValue(mgr, reloaded);
            typeof(FenceManager).GetField("_forms", Instance).SetValue(mgr, new Dictionary<string, FenceChromeForm>());
            typeof(FenceManager).GetField("_knownIconCells", Instance).SetValue(mgr, new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase));
            typeof(FenceManager).GetField("_exiting", Instance).SetValue(mgr, true);

            var linkedWithoutTodoCard = DesktopWidgetRenderer.CollectLinkedTodosForDate(reloaded.Fences, today, reloaded.WidgetStore);
            Check(linkedWithoutTodoCard.Count == 1 && linkedWithoutTodoCard[0].Item.Id == "keep_td",
                "Calendar must stay linked to scheduled Todo items via unified WidgetStore even when no Todo card is on desktop.");

            // 2. Calendar dynamic agenda height: empty date uses compact strip, populated date expands!
            using (var calForm = new FenceChromeForm(mgr, calOnly))
            {
                calForm.Size = new Size(340, 320);
                // Render on an empty day (+5 days has no todos & no note)
                calForm.WidgetState.SelectedDate = today.AddDays(5);
                using (var bmp = new Bitmap(calForm.Width, calForm.Height, PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                    calForm.DrawLayeredSurface(g);
                int emptyAgendaH = calForm.WidgetState.CalendarAgendaRect.Height;
                Check(emptyAgendaH > 0 && emptyAgendaH <= (int)Math.Round(40 * calForm.DpiScale),
                    "Calendar empty date must keep a compact action strip instead of hogging bottom space! Got H=" + emptyAgendaH);

                // Render on today (1 todo + 1 note = 2 items -> expanded agenda!)
                calForm.WidgetState.SelectedDate = today;
                using (var bmp = new Bitmap(calForm.Width, calForm.Height, PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                    calForm.DrawLayeredSurface(g);
                int busyAgendaH = calForm.WidgetState.CalendarAgendaRect.Height;
                Check(busyAgendaH > emptyAgendaH + 20,
                    "Calendar populated date must expand agenda panel cleanly above compact empty-day height! empty=" + emptyAgendaH + " busy=" + busyAgendaH);

                // Toggle the store-backed todo directly from Calendar (with 0 Todo cards open!)
                var storeToggle = calForm.WidgetState.HitRegions.First(h => h.Action == "cal_todo_toggle" && h.TargetId == "__store__|keep_td");
                Point pt = new Point(storeToggle.Bounds.Left + storeToggle.Bounds.Width / 2, storeToggle.Bounds.Top + storeToggle.Bounds.Height / 2);
                Check(DesktopWidgetRenderer.HandleClick(calForm, mgr, calForm.WidgetState, pt, false) &&
                      reloaded.WidgetStore.TodoItems.Single(x => x.Id == "keep_td").Done,
                    "Toggling a unified-store Todo directly from Calendar must update WidgetStore.TodoItems even with no Todo card open.");

                // Clicking an empty date must start smooth CalendarAgendaAnimating glide rather than snapping!
                string emptyDayKey = today.AddDays(5).ToString("yyyy-MM-dd");
                var emptyDayHit = calForm.WidgetState.HitRegions.FirstOrDefault(h => h.Action == "cal_day" && h.TargetId == emptyDayKey);
                if (emptyDayHit != null)
                {
                    Point dayPt = new Point(emptyDayHit.Bounds.Left + emptyDayHit.Bounds.Width / 2, emptyDayHit.Bounds.Top + emptyDayHit.Bounds.Height / 2);
                    DesktopWidgetRenderer.HandleClick(calForm, mgr, calForm.WidgetState, dayPt, false);
                    using (var bmp = new Bitmap(calForm.Width, calForm.Height, PixelFormat.Format32bppPArgb))
                    using (var g = Graphics.FromImage(bmp))
                        calForm.DrawLayeredSurface(g);
                    Check(calForm.WidgetState.CalendarAgendaAnimating && calForm.WidgetState.CalendarAgendaTargetH < busyAgendaH,
                        "Switching from a populated date to an empty date must initiate smooth CalendarAgendaAnimating height transition.");
                }
            }

            // 3. Clock <-> Pomodoro smooth capsule & content slide animation + live running state
            var clkCfg = new FenceConfig { Id = "u_clk_anim", Title = "时钟", CardKind = CardKinds.Clock, WidgetData = new WidgetCardData { ClockMode = "clock" } };
            using (var clkForm = new FenceChromeForm(mgr, clkCfg))
            {
                clkForm.Size = new Size(340, 340);
                using (var bmp = new Bitmap(clkForm.Width, clkForm.Height, PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                    clkForm.DrawLayeredSurface(g);
                Check(Math.Abs(clkForm.WidgetState.ClockTabAnimPos - 0f) < 0.01f, "Clock tab animation must initialize at 0.0 for clock mode.");

                var pomoTab = clkForm.WidgetState.HitRegions.First(h => h.Action == "clock_mode" && h.TargetId == "pomodoro");
                Point pt = new Point(pomoTab.Bounds.Left + pomoTab.Bounds.Width / 2, pomoTab.Bounds.Top + pomoTab.Bounds.Height / 2);
                Check(DesktopWidgetRenderer.HandleClick(clkForm, mgr, clkForm.WidgetState, pt, false) &&
                      clkForm.WidgetState.ClockTabAnimating && Math.Abs(clkForm.WidgetState.ClockTabAnimTarget - 1f) < 0.01f,
                    "Switching to Pomodoro mode must start smooth ClockTabAnim transition toward 1.0.");

                // Render mid-transition slide frame (t = 0.45) to verify simultaneous Clock + Pomodoro slide renders cleanly
                clkForm.WidgetState.ClockTabAnimPos = 0.45f;
                using (var bmp = new Bitmap(clkForm.Width, clkForm.Height, PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                    clkForm.DrawLayeredSurface(g);

                // Settled Pomodoro running state replaces idle preset buttons with live finish-time banner
                clkForm.WidgetState.ClockTabAnimating = false;
                clkForm.WidgetState.ClockTabAnimPos = 1f;
                clkForm.WidgetState.PomodoroRunning = true;
                using (var bmp = new Bitmap(clkForm.Width, clkForm.Height, PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                    clkForm.DrawLayeredSurface(g);
                Check(!clkForm.WidgetState.HitRegions.Any(h => h.Action == "pomo_preset"),
                    "Active running Pomodoro must show live finish-time status banner instead of idle preset buttons.");
            }

            // 4. Note seamless in-place geometry & editing state
            var noteCfg = new FenceConfig { Id = "u_note_edit", Title = "便签", CardKind = CardKinds.Note, WidgetData = new WidgetCardData { NoteText = "就地编辑验证" } };
            using (var noteForm = new FenceChromeForm(mgr, noteCfg))
            {
                noteForm.Size = new Size(320, 260);
                using (var bmp = new Bitmap(noteForm.Width, noteForm.Height, PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                    noteForm.DrawLayeredSurface(g);
                Check(noteForm.WidgetState.NoteBoxRect.Contains(noteForm.WidgetState.NoteTextRect) &&
                      noteForm.WidgetState.NoteTextRect.Width > 80 && noteForm.WidgetState.NoteTextRect.Height > 60 &&
                      noteForm.WidgetState.NoteFontPx >= 10.5f,
                    "Note widget must expose exact in-place NoteTextRect nested cleanly inside NoteBoxRect.");

                noteForm.WidgetState.IsEditingNote = true;
                using (var bmp = new Bitmap(noteForm.Width, noteForm.Height, PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                    noteForm.DrawLayeredSurface(g);
            }

            // 5. Countdown responsive rendering across compact, exact-user-bug 240x210, medium, and wide sizes
            var cdCfg = new FenceConfig { Id = "u_cd_resp", Title = "倒数日", CardKind = CardKinds.Countdown, WidgetData = restoredCd };
            Size[] cdSizes = { new Size(170, 170), new Size(240, 210), new Size(240, 250), new Size(360, 250) };
            using (var cdForm = new FenceChromeForm(mgr, cdCfg))
            {
                foreach (Size sz in cdSizes)
                {
                    cdForm.Size = sz;
                    using (var bmp = new Bitmap(sz.Width, sz.Height, PixelFormat.Format32bppPArgb))
                    using (var g = Graphics.FromImage(bmp))
                        cdForm.DrawLayeredSurface(g);
                    Check(cdForm.WidgetState.HitRegions.Any(h => h.Action == "cd_edit"),
                        "Countdown at " + sz + " must render interactive hero card cleanly.");
                }
            }

            // 6. Unified Win11 Fluent 2 Dialogs build & render cleanly in Light and Dark modes
            var dlgTheme = FenceTheme.Resolve("acrylic_light");
            foreach (bool isLight in new[] { true, false })
            {
                using (var dTodo = FluentWidgetDialogs.BuildTodoDialog(new Rectangle(0, 0, 412, 380), dlgTheme, 1f, null, today, null, null, null, isLight))
                using (var dCd = FluentWidgetDialogs.BuildCountdownDialog(new Rectangle(0, 0, 380, 222), dlgTheme, 1f, null, null, null, null, isLight))
                using (var dCal = FluentWidgetDialogs.BuildCalendarNoteDialog(new Rectangle(0, 0, 348, 206), dlgTheme, 1f, "12月3日 周四 · 日程备忘", "例会", null, null, null, isLight))
                {
                    Check(dTodo.Controls.Count >= 5 && dCd.Controls.Count >= 4 && dCal.Controls.Count >= 3,
                        "All three unified Win11 Fluent 2 dialogs must construct complete control trees cleanly.");
                }
            }
        }

        private static void CheckNoteZOrderMenuDismissConfirmAndAnimations(string dir)
        {
            const BindingFlags Inst = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

            // 1. Real Win32 Desktop Z-order regression test: Note editor must stay strictly ABOVE hostCard
            //    and strictly BELOW normal application windows (NEVER TopMost, NEVER covering overlapping apps!).
            PrivateDesktopView.OnPrivateDesktop(delegate
            {
                using (var hostCard = new Form
                {
                    FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual,
                    Bounds = new Rectangle(120, 100, 300, 260), ShowInTaskbar = false, TopMost = false
                })
                using (var normalApp = new Form
                {
                    FormBorderStyle = FormBorderStyle.Sizable, StartPosition = FormStartPosition.Manual,
                    Bounds = new Rectangle(40, 80, 260, 280), ShowInTaskbar = false, TopMost = false, Text = "NormalApp"
                })
                {
                    hostCard.Show();
                    normalApp.Show();
                    normalApp.Activate();
                    // Place hostCard strictly below normalApp (simulating desktop layer)
                    NativeMethods.SetWindowPos(hostCard.Handle, normalApp.Handle, 0, 0, 0, 0,
                        NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                    Application.DoEvents();

                    using (var noteEd = new DesktopWidgetRenderer.DesktopAnchoredNoteEditorForm(
                        hostCard.Handle, new Rectangle(140, 150, 240, 140), Color.Ivory, Color.Black))
                    {
                        noteEd.Show();
                        noteEd.Activate();
                        noteEd.AnchorAboveHostCard();
                        Application.DoEvents();

                        int exStyle = NativeMethods.GetWindowLong(noteEd.Handle, NativeMethods.GWL_EXSTYLE);
                        Check(!noteEd.TopMost && (exStyle & NativeMethods.WS_EX_TOPMOST) == 0,
                            "DesktopAnchoredNoteEditorForm must NEVER have TopMost / WS_EX_TOPMOST.");

                        // Measure real Win32 Z-order ranks (lower rank = closer to viewer / higher on screen)
                        int rankNormal = -1, rankEditor = -1, rankHost = -1, idx = 0;
                        for (IntPtr cur = NativeMethods.GetWindow(normalApp.Handle, 0 /* GW_HWNDFIRST */);
                             cur != IntPtr.Zero && idx < 512;
                             cur = NativeMethods.GetWindow(cur, NativeMethods.GW_HWNDNEXT), idx++)
                        {
                            if (cur == normalApp.Handle && rankNormal < 0) rankNormal = idx;
                            if (cur == noteEd.Handle && rankEditor < 0) rankEditor = idx;
                            if (cur == hostCard.Handle && rankHost < 0) rankHost = idx;
                        }
                        Check(rankNormal >= 0 && rankEditor >= 0 && rankHost >= 0 &&
                              rankNormal < rankEditor && rankEditor < rankHost,
                            string.Format("Note editor must stay strictly BELOW normal app window and strictly ABOVE host card! ranks: normal={0} editor={1} host={2}",
                                rankNormal, rankEditor, rankHost));
                    }
                }
            });

            // 2. Explorer context-menu class classifier + cross-card menu dismissal
            Check(FenceManager.IsExplorerContextMenuClass("#32768") &&
                  FenceManager.IsExplorerContextMenuClass("XamlExplorerHostIslandWindow") &&
                  FenceManager.IsExplorerContextMenuClass("Microsoft.UI.Content.PopupWindowSiteBridge") &&
                  FenceManager.IsExplorerContextMenuClass("Windows.UI.Core.CoreWindow") &&
                  !FenceManager.IsExplorerContextMenuClass("CabinetWClass") &&
                  !FenceManager.IsExplorerContextMenuClass("Progman") &&
                  !FenceManager.IsExplorerContextMenuClass("Shell_TrayWnd"),
                "Explorer context menu class filter must match Win11 XAML & classic #32768 menus without matching Explorer folders or Taskbar.");

            // 3. Redesigned Win11 Fluent 2 Note Delete ContentDialog (Light & Dark, with & without preview excerpt)
            foreach (bool isLight in new[] { true, false })
            {
                bool confirmed = false, canceled = false;
                using (var dNote = FluentWidgetDialogs.BuildConfirmDialog(
                    new Rectangle(0, 0, 396, 244), Color.FromArgb(0, 120, 212), 1f,
                    "移除便签卡片", "「便签」移除后其中的文字内容将被永久清除。", "确认移除", "取消",
                    true, CardKinds.Note, "测试便签正文内容", () => confirmed = true, () => canceled = true, isLight))
                {
                    Check(dNote.Controls.Count == 4, "Win11 Note ConfirmDialog with excerpt must include message, preview card, cancel and confirm buttons.");
                    var buttons = dNote.Controls.OfType<FluentRoundButton>().ToList();
                    Check(buttons.Count == 2, "ConfirmDialog must have exactly 2 FluentRoundButtons.");
                    buttons.Single(b => b.Text == "确认移除").PerformClick();
                    Check(confirmed && !canceled, "Clicking Confirm CTA must invoke onConfirm.");
                    buttons.Single(b => b.Text == "取消").PerformClick();
                    Check(canceled, "Clicking Cancel CTA must invoke onCancel.");
                }
            }

            // 4. 60 FPS Transition Animations for Switches & Selectors (Dialogs, SettingsForm, Pomodoro, Calendar)
            var pal = FluentDialogPalette.Resolve(Color.FromArgb(0, 120, 212), true);
            using (var sw = new FluentToggleSwitch(pal, 1f, false) { Size = new Size(40, 22) })
            {
                Check(!sw.IsAnimating && Math.Abs(sw.AnimProgress - 0f) < 0.01f, "Toggle switch must start settled at 0.");
                sw.Checked = true;
                Check(sw.IsAnimating, "Toggling FluentToggleSwitch must start smooth 60 FPS transition animation.");
            }
            using (var fSmall = new Font("Microsoft YaHei UI", 11f, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var pp = new FluentPriorityPicker(pal, 1f, fSmall, 0) { Size = new Size(260, 32) })
            {
                Check(!pp.IsAnimating && Math.Abs(pp.AnimPos - 0f) < 0.01f, "Priority picker must start settled at index 0.");
                pp.SelectedIndex = 2;
                Check(pp.IsAnimating, "Changing FluentPriorityPicker segment must start smooth sliding transition.");
            }

            var cfg = new AppConfig { CompactFenceIcons = false };
            var mgr = (FenceManager)FormatterServices.GetUninitializedObject(typeof(FenceManager));
            typeof(FenceManager).GetField("<Config>k__BackingField", Inst).SetValue(mgr, cfg);
            typeof(FenceManager).GetField("_exiting", Inst).SetValue(mgr, true);

            // 4b. Sticky Note starter must be truly empty (placeholder is visual-only!) and legacy starter text normalizes to ""
            var freshNoteData = WidgetCardData.CreateStarterData(CardKinds.Note);
            Check(string.IsNullOrEmpty(freshNoteData.NoteText),
                "New Sticky Note card must have empty NoteText so clicking to edit starts blank without pre-filled text.");
            var legacyNoteData = new WidgetCardData { NoteText = "点击此处直接编辑桌面便签…\r\n支持多行速记与滚轮浏览。" };
            legacyNoteData.Normalize();
            Check(string.IsNullOrEmpty(legacyNoteData.NoteText),
                "Legacy pre-filled starter note text must automatically normalize to empty string.");

            // SettingsForm switch + tab indicator + transparency slider animations
            using (var sf = new SettingsForm(mgr, 0))
            {
                using (var bmp = new Bitmap(920, 668, PixelFormat.Format32bppArgb))
                {
                    sf.RenderToBitmap(bmp);
                    Check(!sf.HasActiveUiAnimation, "Initial SettingsForm paint must settle without initial jump animation.");
                    sf.SimulateClickById("tgl_compact");
                    sf.RenderToBitmap(bmp);
                    Check(sf.HasActiveUiAnimation, "Toggling a SettingsForm switch must trigger smooth toggle animation.");
                    sf.SelectTab(1);
                    sf.RenderToBitmap(bmp);
                    Check(sf.HasActiveUiAnimation, "Switching SettingsForm tabs must trigger smooth navigation indicator glide.");
                }
            }

            // Pomodoro discrete preset buttons (25m / 5m / 15m) switch duration cleanly without sliding selector track
            var clkCfg = new FenceConfig { Id = "anim_pomo", Title = "时钟", CardKind = CardKinds.Clock, WidgetData = new WidgetCardData { ClockMode = "pomodoro" } };
            using (var clkForm = new FenceChromeForm(mgr, clkCfg))
            {
                clkForm.Size = new Size(340, 360);
                clkForm.WidgetState.ClockTabAnimInitialized = true;
                clkForm.WidgetState.ClockTabAnimPos = 1f;
                using (var bmp = new Bitmap(clkForm.Width, clkForm.Height, PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                    clkForm.DrawLayeredSurface(g);

                var p5Hit = clkForm.WidgetState.HitRegions.First(h => h.Action == "pomo_preset" && h.TargetId == "5");
                Point p5Pt = new Point(p5Hit.Bounds.Left + p5Hit.Bounds.Width / 2, p5Hit.Bounds.Top + p5Hit.Bounds.Height / 2);
                Check(DesktopWidgetRenderer.HandleClick(clkForm, mgr, clkForm.WidgetState, p5Pt, false) &&
                      clkForm.WidgetState.PomodoroTotalSec == 300 && clkForm.WidgetState.PomodoroRemainingSec == 300,
                    "Clicking discrete Pomodoro 5m preset button must switch duration cleanly to 5:00.");
            }

            var calCfg = new FenceConfig { Id = "anim_cal", Title = "日历", CardKind = CardKinds.Calendar, WidgetData = new WidgetCardData() };
            using (var calForm = new FenceChromeForm(mgr, calCfg))
            {
                calForm.Size = new Size(360, 320);
                calForm.WidgetState.CalendarYear = 2026;
                calForm.WidgetState.CalendarMonth = 12;
                calForm.WidgetState.SelectedDate = new DateTime(2026, 12, 3);
                using (var bmp = new Bitmap(calForm.Width, calForm.Height, PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                    calForm.DrawLayeredSurface(g);

                var day15Hit = calForm.WidgetState.HitRegions.First(h => h.Action == "cal_day" && h.TargetId == "2026-12-15");
                Point d15Pt = new Point(day15Hit.Bounds.Left + day15Hit.Bounds.Width / 2, day15Hit.Bounds.Top + day15Hit.Bounds.Height / 2);
                DesktopWidgetRenderer.HandleClick(calForm, mgr, calForm.WidgetState, d15Pt, false);
                using (var bmp = new Bitmap(calForm.Width, calForm.Height, PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                    calForm.DrawLayeredSurface(g);
                Check(calForm.WidgetState.CalSelAnimating,
                    "Selecting a different date in the same Calendar month must initiate smooth CalSelAnimating highlight glide.");
            }
        }

        private static void CheckPerformanceAndBackdropStability()
        {
            // 1. FenceBackdropForm AttachToInterlayer idempotency, alpha preservation, and external hide guard
            using (var mockProgman = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(20, 20, 420, 320) })
            using (var mockDefView = new Panel { Bounds = new Rectangle(0, 0, 420, 320) })
            using (var backdrop = new FenceBackdropForm())
            {
                mockProgman.Controls.Add(mockDefView);
                mockProgman.Show();
                Application.DoEvents();

                backdrop.AttachToInterlayer(mockProgman.Handle, mockDefView.Handle, mockProgman.Handle);
                Check(backdrop.AttachCount == 1 && backdrop.IsEmbeddedInInterlayer && backdrop.IsOrderedInInterlayer(),
                    "Initial AttachToInterlayer must embed backdrop behind DefView inside Progman.");

                // Sync visuals at high alpha (255) so backdrop becomes visible
                var theme = FenceTheme.Resolve("acrylic_auto");
                using (var wpBmp = new Bitmap(420, 320, PixelFormat.Format32bppPArgb))
                {
                    using (var g = Graphics.FromImage(wpBmp))
                        g.Clear(Color.FromArgb(255, 72, 132, 198));
                    var surf = LiquidGlassOpticalEngine.BuildSurfaceFromBitmap(wpBmp, new Rectangle(20, 20, 420, 320));
                    surf.Generation = 1;
                    backdrop.SyncVisuals(new Rectangle(40, 40, 220, 180), new Rectangle(41, 80, 218, 139), theme, 55, 10, 1.0f, false, surf);
                    Check(NativeMethods.IsWindowVisible(backdrop.Handle), "Synced backdrop must be visible.");

                    // Repeated AttachToInterlayer with identical (parent, insertAfter) MUST be an idempotent no-op!
                    int attachBefore = backdrop.AttachCount;
                    int swpBefore = backdrop.SyncSetWindowPosCount;
                    backdrop.AttachToInterlayer(mockProgman.Handle, mockDefView.Handle, mockProgman.Handle);
                    backdrop.AttachToInterlayer(mockProgman.Handle, mockDefView.Handle, mockProgman.Handle);
                    Check(backdrop.AttachCount == attachBefore && backdrop.SyncSetWindowPosCount == swpBefore,
                        "Idempotent AttachToInterlayer must perform ZERO reparent/SetWindowPos churn (prevents alpha=52 flash!).");
                    Check(NativeMethods.IsWindowVisible(backdrop.Handle),
                        "Idempotent AttachToInterlayer must never hide an already-visible backdrop.");

                    // Spurious external SWP_HIDEWINDOW / WM_SHOWWINDOW(FALSE) MUST be blocked while visible!
                    NativeMethods.SetWindowPos(backdrop.Handle, IntPtr.Zero, 0, 0, 0, 0,
                        NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER |
                        NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_HIDEWINDOW);
                    Check(NativeMethods.IsWindowVisible(backdrop.Handle),
                        "FenceBackdropForm must block spurious external SWP_HIDEWINDOW while intentionally visible.");

                    // Intentional HideBackdrop() MUST still hide cleanly
                    backdrop.HideBackdrop();
                    Check(!NativeMethods.IsWindowVisible(backdrop.Handle),
                        "Intentional HideBackdrop() must still hide FenceBackdropForm cleanly.");

                    // Win11 24H2/26H2 (Build 26100+/26300) Progman Raised Desktop regression:
                    // WS_CHILD | WS_EX_LAYERED inside Progman MUST NEVER pass bAlpha == 255 to SetLayeredWindowAttributes
                    // (otherwise DWM optimizes away the translucent child sprite and the entire icon fence body vanishes!).
                    Check(FenceBackdropForm.ClampInterlayerLayeredAlpha(255) == 254 &&
                          FenceBackdropForm.ClampInterlayerLayeredAlpha(254) == 254 &&
                          FenceBackdropForm.ClampInterlayerLayeredAlpha(128) == 128 &&
                          FenceBackdropForm.ClampInterlayerLayeredAlpha(0) == 0,
                        "ClampInterlayerLayeredAlpha must clamp 255 -> 254 while preserving 0..254.");

                    var brutalCream = FenceTheme.Resolve("brutal_cream");
                    var liquidClear = FenceTheme.Resolve("liquid_clear");
                    var acrylicLight = FenceTheme.Resolve("acrylic_light");
                    Rectangle cardR = new Rectangle(40, 40, 220, 180);
                    Rectangle bodyR = new Rectangle(41, 80, 218, 139);

                    // 1) brutal_cream at 0% transparency (opacityPercent == 100) WITH optical wallpaper -> solid cream pixels + LWA bAlpha == 254
                    backdrop.SyncVisuals(cardR, bodyR, brutalCream, 100, 8, 1.0f, false, surf);
                    uint crKey = 0, lwaFlags = 0;
                    byte lwaAlpha = 0;
                    Check(NativeMethods.IsWindowVisible(backdrop.Handle) &&
                          GetLayeredWindowAttributes(backdrop.Handle, out crKey, out lwaAlpha, out lwaFlags) &&
                          lwaAlpha == 254 && backdrop.LastLayeredAlpha == 254 && crKey == 0 &&
                          (lwaFlags & (NativeMethods.LWA_ALPHA | NativeMethods.LWA_COLORKEY)) == (NativeMethods.LWA_ALPHA | NativeMethods.LWA_COLORKEY),
                        string.Format("brutal_cream at 0% transparency must re-show with LWA bAlpha=254 (<255) & LWA_COLORKEY! alpha={0} cr=0x{1:X} flags=0x{2:X}",
                            lwaAlpha, crKey, lwaFlags));
                    Color creamCenter = backdrop.SamplePaintDibPixel(100, 60);
                    Color creamCorner = backdrop.SamplePaintDibPixel(0, bodyR.Height - 1);
                    Check(creamCenter.R >= 250 && creamCenter.G >= 246 && creamCenter.B >= 235 &&
                          creamCorner.R == 0 && creamCorner.G == 0 && creamCorner.B == 0,
                        string.Format("brutal_cream 0% transparency _paintDib must be solid cream interior + RGB(0,0,0) corner! center={0} corner={1}",
                            creamCenter, creamCorner));

                    // 2) brutal_cream at 0% transparency WITHOUT optical wallpaper (fallback gradient) -> also bAlpha == 254
                    backdrop.SyncVisuals(cardR, bodyR, brutalCream, 100, 8, 1.0f, false, null);
                    Check(GetLayeredWindowAttributes(backdrop.Handle, out crKey, out lwaAlpha, out lwaFlags) && lwaAlpha == 254,
                        "brutal_cream fallback gradient at 0% transparency must also clamp LWA bAlpha to 254 (never 255).");

                    // 3) liquid_clear at 35% transparency (opacityPercent == 65) -> optical alpha 255 must also clamp to 254
                    backdrop.SyncVisuals(cardR, bodyR, liquidClear, 65, 16, 1.0f, false, surf);
                    Check(GetLayeredWindowAttributes(backdrop.Handle, out crKey, out lwaAlpha, out lwaFlags) && lwaAlpha == 254,
                        "liquid_clear optical backdrop must clamp LWA bAlpha to 254 so Win11 26300 Progman never drops the glass sprite.");

                    // 4) acrylic_light at 0% transparency -> bAlpha == 254
                    backdrop.SyncVisuals(cardR, bodyR, acrylicLight, 100, 12, 1.0f, false, surf);
                    Check(GetLayeredWindowAttributes(backdrop.Handle, out crKey, out lwaAlpha, out lwaFlags) && lwaAlpha == 254,
                        "acrylic_light at 0% transparency must clamp LWA bAlpha to 254 (never 255).");
                }
            }

            // 2. Header optical slice caching on FenceChromeForm (0 redundant RenderCardSlice calls on steady-state redraws!)
            var mgr = (FenceManager)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(FenceManager));
            var cfg = new AppConfig();
            typeof(FenceManager).GetProperty("Config").SetValue(mgr, cfg, null);
            var clockCfg = new FenceConfig { Id = "perf_clk", Title = "时钟", CardKind = CardKinds.Clock, OuterCol = 1, OuterRow = 1, OuterCols = 4, OuterRows = 4, ThemeId = "acrylic_auto", GlassOpacityPercent = 55 };
            var iconCfg = new FenceConfig { Id = "perf_ico", Title = "工具", CardKind = CardKinds.Icons, OuterCol = 5, OuterRow = 1, OuterCols = 6, OuterRows = 4, ThemeId = "acrylic_auto", GlassOpacityPercent = 55 };
            cfg.Fences.Add(clockCfg);
            cfg.Fences.Add(iconCfg);

            using (var wpBmp = new Bitmap(1024, 640, PixelFormat.Format32bppPArgb))
            {
                using (var g = Graphics.FromImage(wpBmp))
                    g.Clear(Color.FromArgb(255, 84, 146, 206));
                var surf1 = LiquidGlassOpticalEngine.BuildSurfaceFromBitmap(wpBmp, new Rectangle(0, 0, 1024, 640));
                surf1.Generation = 10;

                using (var clkForm = new FenceChromeForm(mgr, clockCfg))
                {
                    clkForm.Bounds = new Rectangle(40, 40, 320, 300);
                    clkForm.TestOpticalSurfaceOverride = surf1;
                    using (var bmp = new Bitmap(clkForm.Width, clkForm.Height, PixelFormat.Format32bppPArgb))
                    using (var g = Graphics.FromImage(bmp))
                    {
                        for (int k = 0; k < 8; k++)
                            clkForm.DrawLayeredSurface(g);
                    }
                    Check(clkForm.HeaderOpticalRenderCount == 1,
                        "Repeated steady-state widget redraws (Clock/SysMon ticks) must reuse cached _headerOpticalBmp (got " + clkForm.HeaderOpticalRenderCount + " renders).");

                    // Wallpaper generation bump MUST invalidate and re-render header slice cleanly
                    var surf2 = LiquidGlassOpticalEngine.BuildSurfaceFromBitmap(wpBmp, new Rectangle(0, 0, 1024, 640));
                    surf2.Generation = 11;
                    clkForm.TestOpticalSurfaceOverride = surf2;
                    using (var bmp = new Bitmap(clkForm.Width, clkForm.Height, PixelFormat.Format32bppPArgb))
                    using (var g = Graphics.FromImage(bmp))
                    {
                        clkForm.DrawLayeredSurface(g);
                        clkForm.DrawLayeredSurface(g);
                    }
                    Check(clkForm.HeaderOpticalRenderCount == 2,
                        "OpticalSurface generation bump must invalidate header cache once and reuse on subsequent paints (got " + clkForm.HeaderOpticalRenderCount + ").");
                }

                // 3. Pooled scratch buffer + non-Liquid SDF-skip fast path across large -> small -> large sizes
                var acrylicTh = FenceTheme.Resolve("acrylic_auto");
                var skeuoTh = FenceTheme.Resolve("skeuo_linen");
                using (var big = LiquidGlassOpticalEngine.RenderCardSlice(surf1, new Rectangle(40, 40, 640, 400), new Rectangle(0, 40, 638, 358), 10, acrylicTh, 55, 1.0f, false, true, 1, false))
                using (var small = LiquidGlassOpticalEngine.RenderCardSlice(surf1, new Rectangle(40, 40, 220, 160), new Rectangle(0, 0, 220, 38), 10, acrylicTh, 55, 1.0f, true, false, 1, false))
                using (var skeuo = LiquidGlassOpticalEngine.RenderCardSlice(surf1, new Rectangle(40, 40, 420, 280), new Rectangle(0, 40, 418, 238), 10, skeuoTh, 75, 1.0f, false, true, 1, false))
                {
                    Check(big != null && big.Width == 638 && big.Height == 358 && big.GetPixel(300, 180).A == 255,
                        "Non-Liquid opaque RenderCardSlice fast path must produce exact full-size opaque bitmap.");
                    Check(small != null && small.Width == 220 && small.Height == 38 && small.GetPixel(100, 18).A > 0,
                        "Smaller slice after larger slice must safely reuse ThreadStatic scratch buffer copying exact byteCount.");
                    Check(skeuo != null && skeuo.Width == 418 && skeuo.Height == 238 && skeuo.GetPixel(200, 120).A == 255,
                        "Skeuomorphic non-Liquid fast path must preserve surface shading.");
                }
            }

            // 4. Single-pass EnsureChromeAboveDesktop + EnsureBackdropVisibleAndOrdered + Widget backdrop skip
            using (var mockDesktop = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(10, 10, 300, 220) })
            using (var mockDef = new Panel { Bounds = new Rectangle(0, 0, 300, 220) })
            using (var mockLv = new ListView { Bounds = new Rectangle(0, 0, 300, 220), View = View.LargeIcon })
            using (var mockApp = new Form { FormBorderStyle = FormBorderStyle.Sizable, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(50, 50, 220, 160) })
            {
                mockDef.Controls.Add(mockLv);
                mockDesktop.Controls.Add(mockDef);
                mockDesktop.Show();
                mockApp.Show();
                Application.DoEvents();

                var zMgr = (FenceManager)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(FenceManager));
                var zCtrl = new DesktopIconController();
                typeof(DesktopIconController).GetProperty("DesktopOwner").SetValue(zCtrl, mockDesktop.Handle, null);
                typeof(DesktopIconController).GetProperty("DefView").SetValue(zCtrl, mockDef.Handle, null);
                typeof(DesktopIconController).GetProperty("ListView").SetValue(zCtrl, mockLv.Handle, null);
                uint curPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
                typeof(DesktopIconController).GetField("_hostPid", Instance).SetValue(zCtrl, curPid);
                typeof(FenceManager).GetField("_controller", Instance).SetValue(zMgr, zCtrl);
                typeof(FenceManager).GetField("_sessionClock", Instance).SetValue(zMgr, System.Diagnostics.Stopwatch.StartNew());
                typeof(FenceManager).GetField("_winDDiagLines", Instance).SetValue(zMgr, new List<string>());
                typeof(FenceManager).GetField("_winDDiagLock", Instance).SetValue(zMgr, new object());
                typeof(FenceManager).GetField("_winDDiagUntilMs", Instance).SetValue(zMgr, -1.0);
                typeof(FenceManager).GetField("_attachedGeneration", Instance).SetValue(zMgr, zCtrl.HostGeneration);
                typeof(FenceManager).GetField("_lastDesktopVisible", Instance).SetValue(zMgr, true);
                typeof(FenceManager).GetField("_interlayerParent", Instance).SetValue(zMgr, mockDesktop.Handle);
                typeof(FenceManager).GetField("_interlayerInsertAfter", Instance).SetValue(zMgr, mockDef.Handle);
                var zForms = new Dictionary<string, FenceChromeForm>();
                typeof(FenceManager).GetField("_forms", Instance).SetValue(zMgr, zForms);
                var zCfg = new AppConfig();
                var fIcon = new FenceConfig { Id = "z_ico", Title = "分区", CardKind = CardKinds.Icons, OuterCol = 0, OuterRow = 0, OuterCols = 4, OuterRows = 3, ThemeId = "acrylic_auto", GlassOpacityPercent = 55 };
                var fSys = new FenceConfig { Id = "z_sys", Title = "系统", CardKind = CardKinds.SysMon, OuterCol = 4, OuterRow = 0, OuterCols = 4, OuterRows = 3, ThemeId = "acrylic_auto", GlassOpacityPercent = 55 };
                zCfg.Fences.Add(fIcon);
                zCfg.Fences.Add(fSys);
                typeof(FenceManager).GetProperty("Config").SetValue(zMgr, zCfg, null);

                using (var icoForm = new FenceChromeForm(zMgr, fIcon))
                using (var sysForm = new FenceChromeForm(zMgr, fSys))
                {
                    zForms[fIcon.Id] = icoForm;
                    zForms[fSys.Id] = sysForm;
                    icoForm.Bounds = new Rectangle(20, 20, 160, 120);
                    sysForm.Bounds = new Rectangle(190, 20, 160, 120);
                    icoForm.Show();
                    sysForm.Show();
                    icoForm.SyncBackdrop();
                    sysForm.SyncBackdrop();
                    Application.DoEvents();

                    Check(NativeMethods.IsWindowVisible(icoForm.Backdrop.Handle), "Icon fence backdrop must be visible.");
                    Check(!NativeMethods.IsWindowVisible(sysForm.Backdrop.Handle), "Widget card backdrop must stay hidden.");
                    Check(!sysForm.EnsureBackdropVisibleAndOrdered(),
                        "EnsureBackdropVisibleAndOrdered must be a no-op for widget cards (never show widget backdrop!).");

                    // Force icon backdrop hidden externally via HideBackdrop, then confirm EnsureChromeAboveDesktop auto-restores it!
                    icoForm.Backdrop.HideBackdrop();
                    Check(!NativeMethods.IsWindowVisible(icoForm.Backdrop.Handle), "Precondition: backdrop hidden.");
                    zMgr.EnsureChromeAboveDesktop(false, "testRestoreBd");
                    Check(NativeMethods.IsWindowVisible(icoForm.Backdrop.Handle),
                        "EnsureChromeAboveDesktop must immediately restore an icon fence backdrop that became hidden.");

                    // Verify single-pass above-app detection drops BOTH cards cleanly below mockApp
                    NativeMethods.SetWindowPos(mockDesktop.Handle, NativeMethods.HWND_BOTTOM, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
                    NativeMethods.SetWindowPos(mockApp.Handle, NativeMethods.HWND_TOP, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                    NativeMethods.SetWindowPos(icoForm.Handle, NativeMethods.HWND_TOP, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
                    NativeMethods.SetWindowPos(sysForm.Handle, NativeMethods.HWND_TOP, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
                    zMgr.EnsureChromeAboveDesktop(false, "testSinglePass");
                    Check(!FenceManager.IsWindowMisplacedRelativeToDesktop(icoForm.Handle, mockDesktop.Handle, zMgr.IsOwnOverlayWindow) &&
                          !FenceManager.IsWindowMisplacedRelativeToDesktop(sysForm.Handle, mockDesktop.Handle, zMgr.IsOwnOverlayWindow),
                        "Single-pass EnsureChromeAboveDesktop must keep all cards strictly below open apps and above DesktopOwner.");

                    // 4b. Modern Standby / Session Unlock Interlayer Recovery & Self-Healing (v1.28.4 regression)
                    // Switch icon fence to 100% opaque Brutal Cream (the exact real-world failure config)
                    fIcon.ThemeId = "brutal_cream";
                    fIcon.GlassOpacityPercent = 100;
                    icoForm.SyncBackdrop(false);
                    Application.DoEvents();
                    IntPtr origBdHwnd = icoForm.Backdrop.Handle;
                    var origBdRef = icoForm.Backdrop;
                    Check(icoForm.Backdrop.IsLayeredStateHealthy(),
                        "Precondition: 100% opaque icon backdrop must start with healthy WS_EX_LAYERED + LWA_ALPHA<=254.");

                    // Force recovery pass (simulating Modern Standby disp_wake / SessionUnlock):
                    // must replace backdrop with a brand-new HWND embedded in mockDesktop behind mockDef,
                    // dispose old HWND cleanly, keep bAlpha==254, and leave widget card backdrop hidden!
                    int rebuilt1 = zMgr.ExecuteInterlayerRecovery("test_disp_wake", true);
                    Application.DoEvents();
                    Check(rebuilt1 == 1, "Force interlayer recovery must rebuild exactly the 1 active icon fence backdrop (not widget cards).");
                    Check(origBdRef.IsDisposed, "Old pre-standby FenceBackdropForm must be disposed cleanly after replacement.");
                    Check(icoForm.Backdrop.Handle != origBdHwnd && icoForm.Backdrop.IsEmbeddedInInterlayer &&
                          NativeMethods.GetParent(icoForm.Backdrop.Handle) == mockDesktop.Handle &&
                          NativeMethods.IsWindowVisible(icoForm.Backdrop.Handle) &&
                          icoForm.Backdrop.IsLayeredStateHealthy(),
                        "Recovered FenceBackdropForm must have a brand-new visible WS_CHILD|WS_EX_LAYERED HWND embedded in mockDesktop.");
                    uint recCrKey, recLwaFlags;
                    byte recLwaAlpha;
                    Check(NativeMethods.GetLayeredWindowAttributes(icoForm.Backdrop.Handle, out recCrKey, out recLwaAlpha, out recLwaFlags) &&
                          recCrKey == 0 && recLwaAlpha == 254 &&
                          (recLwaFlags & (NativeMethods.LWA_ALPHA | NativeMethods.LWA_COLORKEY)) == (NativeMethods.LWA_ALPHA | NativeMethods.LWA_COLORKEY),
                        "Recovered 100% opaque backdrop must retain LWA_ALPHA==254 + LWA_COLORKEY(0).");
                    Check(!NativeMethods.IsWindowVisible(sysForm.Backdrop.Handle),
                        "Interlayer recovery must never make a widget card backdrop visible.");

                    // Verification pass (forceRecreate=false) when healthy MUST be a zero-churn no-op!
                    IntPtr healthyHwnd = icoForm.Backdrop.Handle;
                    int rebuiltVerifyOk = zMgr.ExecuteInterlayerRecovery("test_disp_wake_verify", false);
                    Check(rebuiltVerifyOk == 0 && icoForm.Backdrop.Handle == healthyHwnd,
                        "Verification pass must perform ZERO HWND recreation when all backdrops are healthy.");

                    // Simulate DWM/Explorer stripping WS_EX_LAYERED across standby/GPU TDR:
                    // IsLayeredStateHealthy must detect it immediately, and EnsureBackdropVisibleAndOrdered must self-heal!
                    int strippedEx = NativeMethods.GetWindowLong(icoForm.Backdrop.Handle, NativeMethods.GWL_EXSTYLE) & ~NativeMethods.WS_EX_LAYERED;
                    NativeMethods.SetWindowLongPtr(icoForm.Backdrop.Handle, NativeMethods.GWL_EXSTYLE, new IntPtr(strippedEx));
                    Check(!icoForm.Backdrop.IsLayeredStateHealthy(),
                        "IsLayeredStateHealthy must immediately detect externally stripped WS_EX_LAYERED.");
                    Check(icoForm.EnsureBackdropVisibleAndOrdered(),
                        "EnsureBackdropVisibleAndOrdered must report touch and self-heal when WS_EX_LAYERED is stripped.");
                    Check(icoForm.Backdrop.Handle != healthyHwnd &&
                          icoForm.Backdrop.IsLayeredStateHealthy() &&
                          icoForm.Backdrop.IsEmbeddedInInterlayer &&
                          NativeMethods.IsWindowVisible(icoForm.Backdrop.Handle),
                        "Self-heal must restore a fresh healthy visible WS_EX_LAYERED backdrop inside mockDesktop.");

                    // Verify DesktopPowerMessageControl Modern Standby display-state transition (0->1) & DWM reset messages
                    Type pwrCtrlType = typeof(FenceManager).GetNestedType("DesktopPowerMessageControl", BindingFlags.NonPublic);
                    Check(pwrCtrlType != null, "FenceManager must define DesktopPowerMessageControl for Modern Standby wake signals.");
                    var wakeReasons = new List<string>();
                    using (var pwrCtrl = (Control)Activator.CreateInstance(pwrCtrlType, new Action<string>(r => wakeReasons.Add(r))))
                    {
                        var hPwr = pwrCtrl.Handle;
                        Check(hPwr != IntPtr.Zero && NativeMethods.IsWindow(hPwr), "DesktopPowerMessageControl must create a live top-level HWND.");
                        var wndProcMethod = pwrCtrlType.GetMethod("WndProc", BindingFlags.NonPublic | BindingFlags.Instance);
                        IntPtr buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(24);
                        try
                        {
                            byte[] gb = NativeMethods.GUID_SESSION_DISPLAY_STATUS.ToByteArray();
                            System.Runtime.InteropServices.Marshal.Copy(gb, 0, buf, 16);
                            System.Runtime.InteropServices.Marshal.WriteInt32(buf, 16, 4);

                            // Initial registration broadcast (state=1 On) without prior Off must NOT trigger spurious wake!
                            System.Runtime.InteropServices.Marshal.WriteInt32(buf, 20, 1);
                            object[] args1 = new object[] { Message.Create(hPwr, NativeMethods.WM_POWERBROADCAST, new IntPtr(NativeMethods.PBT_POWERSETTINGCHANGE), buf) };
                            wndProcMethod.Invoke(pwrCtrl, args1);
                            Check(wakeReasons.Count == 0, "Initial display-On power broadcast on startup must NOT fire spurious wake recovery.");

                            // Display turns OFF (state=0) -> then wakes ON (state=1) -> MUST fire disp_wake!
                            System.Runtime.InteropServices.Marshal.WriteInt32(buf, 20, 0);
                            object[] argsOff = new object[] { Message.Create(hPwr, NativeMethods.WM_POWERBROADCAST, new IntPtr(NativeMethods.PBT_POWERSETTINGCHANGE), buf) };
                            wndProcMethod.Invoke(pwrCtrl, argsOff);
                            Check(wakeReasons.Count == 0, "Display-Off state must arm wake latch without firing early recovery.");

                            System.Runtime.InteropServices.Marshal.WriteInt32(buf, 20, 1);
                            object[] argsOn = new object[] { Message.Create(hPwr, NativeMethods.WM_POWERBROADCAST, new IntPtr(NativeMethods.PBT_POWERSETTINGCHANGE), buf) };
                            wndProcMethod.Invoke(pwrCtrl, argsOn);
                            Check(wakeReasons.Count == 1 && wakeReasons[0] == "disp_wake",
                                "Modern Standby display Off->On transition MUST trigger disp_wake interlayer recovery.");

                            // Suspend-resume & DWM composition changed broadcasts must also trigger recovery
                            object[] argsRes = new object[] { Message.Create(hPwr, NativeMethods.WM_POWERBROADCAST, new IntPtr(NativeMethods.PBT_APMRESUMESUSPEND), IntPtr.Zero) };
                            wndProcMethod.Invoke(pwrCtrl, argsRes);
                            object[] argsDwm = new object[] { Message.Create(hPwr, NativeMethods.WM_DWMCOMPOSITIONCHANGED, IntPtr.Zero, IntPtr.Zero) };
                            wndProcMethod.Invoke(pwrCtrl, argsDwm);
                            Check(wakeReasons.Count == 3 && wakeReasons[1] == "pwr_resume" && wakeReasons[2] == "dwm_comp",
                                "PBT_APMRESUMESUSPEND and WM_DWMCOMPOSITIONCHANGED must trigger interlayer recovery.");
                        }
                        finally
                        {
                            System.Runtime.InteropServices.Marshal.FreeHGlobal(buf);
                        }
                    }
                }

                // 5. DesktopIconController.TryRefreshSelectionInPlace (O(selected) zero-FullScan refresh!)
                mockLv.Items.Add(new ListViewItem("A") { Position = new Point(10, 10) });
                mockLv.Items.Add(new ListViewItem("B") { Position = new Point(110, 10) });
                mockLv.Items.Add(new ListViewItem("C") { Position = new Point(210, 10) });
                Application.DoEvents();
                var snap = new List<DesktopIconInfo>
                {
                    new DesktopIconInfo { Index = 0, Identity = "idA", ClientPosition = mockLv.Items[0].Position, Selected = false },
                    new DesktopIconInfo { Index = 1, Identity = "idB", ClientPosition = mockLv.Items[1].Position, Selected = false },
                    new DesktopIconInfo { Index = 2, Identity = "idC", ClientPosition = mockLv.Items[2].Position, Selected = false }
                };
                mockLv.Items[1].Selected = true;
                mockLv.Items[2].Selected = true;
                int fullScansBefore = zCtrl.FullScanCount;
                Check(zCtrl.TryRefreshSelectionInPlace(snap), "TryRefreshSelectionInPlace must succeed when count and positions are unchanged.");
                Check(!snap[0].Selected && snap[1].Selected && snap[2].Selected && zCtrl.FullScanCount == fullScansBefore,
                    "TryRefreshSelectionInPlace must accurately update Selected flags with ZERO FullScanCount increment.");

                // 6. v1.22.4 4K Optical Surface Downscale + LOH Cap + Decoded Image Cache Trim
                using (var wp4k = new Bitmap(3840, 2400, PixelFormat.Format24bppRgb))
                {
                    using (var g4k = Graphics.FromImage(wp4k))
                        g4k.Clear(Color.FromArgb(255, 62, 132, 208));
                    var surf4k = LiquidGlassOpticalEngine.BuildSurfaceFromBitmap(wp4k, new Rectangle(0, 0, 1536, 960));
                    Check(surf4k != null && surf4k.Scale >= 3 && surf4k.Width <= 1280 && surf4k.Height <= 800,
                        string.Format("4K wallpaper optical surface must downscale to <=1280x800 (got scale={0}, {1}x{2}).",
                            surf4k != null ? surf4k.Scale : 0, surf4k != null ? surf4k.Width : 0, surf4k != null ? surf4k.Height : 0));
                    long totalOpticalBytes = (long)surf4k.SharpBgr.Length + surf4k.CrystalBgr.Length + surf4k.BlurBgr.Length;
                    Check(totalOpticalBytes < 10 * 1024 * 1024,
                        "4K optical pyramid total LOH footprint must stay under 10 MB (got " + totalOpticalBytes + " bytes).");
                    Check(surf4k.SharpBgr[0] > 180 && surf4k.BlurBgr[0] > 180,
                        "In-place sharpBgr & downscaled blurBgr must preserve exact BGR wallpaper color.");
                }
                DesktopWallpaperCache.ClearDecodedImagesKeepCalibration();
                Check(DesktopWallpaperCache.CachedImageCount == 0,
                    "ClearDecodedImagesKeepCalibration must leave zero decoded wallpaper bitmaps in cache.");
                Check(DesktopWallpaperCache.TrimIdleDecodedImageCache(0) == 0 && DesktopWallpaperCache.CachedImageCount == 0,
                    "TrimIdleDecodedImageCache must safely evict idle decoded bitmaps.");

                // 7. v1.22.4 Exact-Size ReusableLayeredDib (eliminates +64..+127px backdrop DIB bloat)
                using (var exactDib = new NativeMethods.ReusableLayeredDib())
                {
                    Check(exactDib.EnsureCapacity(320, 240, true) &&
                          exactDib.CapacityWidth == 320 && exactDib.CapacityHeight == 240,
                        "Exact-size ReusableLayeredDib must allocate exact requested dimensions with zero over-allocation.");
                    Check(exactDib.EnsureCapacity(160, 120, true) &&
                          exactDib.CapacityWidth == 160 && exactDib.CapacityHeight == 120,
                        "Exact-size ReusableLayeredDib must shrink when resized down by >64px.");
                }

                // 8. v1.22.4 Idle Memory Trimmer (evicts expired >12s _dragPreWarm & >15s stationary icon _layeredDib)
                var fClk = new FenceConfig { Id = "z_clk", Title = "时钟", CardKind = CardKinds.Clock, OuterCol = 0, OuterRow = 4, OuterCols = 4, OuterRows = 3, ThemeId = "acrylic_auto", GlassOpacityPercent = 55 };
                zCfg.Fences.Add(fClk);
                using (var icoTrim = new FenceChromeForm(zMgr, fIcon))
                using (var clkTrim = new FenceChromeForm(zMgr, fClk))
                using (var sysTrim = new FenceChromeForm(zMgr, fSys))
                {
                    icoTrim.Bounds = new Rectangle(40, 40, 260, 200);
                    clkTrim.Bounds = new Rectangle(320, 40, 260, 200);
                    sysTrim.Bounds = new Rectangle(600, 40, 260, 200);
                    icoTrim.Show();
                    clkTrim.Show();
                    sysTrim.Show();
                    icoTrim.RedrawLayeredSurface();
                    clkTrim.RedrawLayeredSurface();
                    sysTrim.RedrawLayeredSurface();
                    Application.DoEvents();

                    // Inject stale DragPreWarm (age > 12s) and old _lastLayeredDrawMs (> 15s ago)
                    var preWarmType = typeof(FenceChromeForm).GetNestedType("DragPreWarm", Instance);
                    object preWarm = Activator.CreateInstance(preWarmType);
                    preWarmType.GetField("CapturedAtMs").SetValue(preWarm, 1000L);
                    preWarmType.GetField("Layer").SetValue(preWarm, new Bitmap(32, 32, PixelFormat.Format32bppPArgb));
                    typeof(FenceChromeForm).GetField("_dragPreWarm", Instance).SetValue(icoTrim, preWarm);
                    typeof(FenceChromeForm).GetField("_lastLayeredDrawMs", Instance).SetValue(icoTrim, 1000L);
                    typeof(FenceChromeForm).GetField("_lastLayeredDrawMs", Instance).SetValue(clkTrim, 1000L);
                    typeof(FenceChromeForm).GetField("_lastLayeredDrawMs", Instance).SetValue(sysTrim, 1000L);

                    Check(icoTrim.HasLayeredDib && icoTrim.HasDragPreWarm, "Precondition: icon fence has layered DIB and stale pre-warm.");
                    int trimmedIcon = icoTrim.TrimIdleMemory(25000L);
                    Check(trimmedIcon >= 2 && !icoTrim.HasDragPreWarm && !icoTrim.HasLayeredDib,
                        "TrimIdleMemory must dispose stale >12s _dragPreWarm and idle >15s stationary icon _layeredDib.");
                    Check(clkTrim.TrimIdleMemory(25000L) == 0 && clkTrim.HasLayeredDib,
                        "TrimIdleMemory must keep live ticking Clock _layeredDib allocated to avoid per-second GDI churn.");
                    Check(sysTrim.TrimIdleMemory(25000L) == 0 && sysTrim.HasLayeredDib,
                        "TrimIdleMemory must keep live ticking SysMon _layeredDib allocated to avoid per-2s GDI churn.");

                    // 9. v1.22.4 Occlusion-Aware Widget Pausing + Pomodoro Continuity + Reveal Refresh
                    Check(FenceManager.IsRectOccludedByForegroundRect(new Rectangle(40, 40, 300, 220), new Rectangle(0, 0, 1536, 912)),
                        "Maximized foreground window must mark covered desktop widget occluded.");
                    Check(!FenceManager.IsRectOccludedByForegroundRect(new Rectangle(40, 40, 300, 220), new Rectangle(240, 0, 1296, 912)),
                        "Partially overlapping foreground window must NOT falsely mark visible widget occluded.");

                    sysTrim.NeedsWidgetRefreshOnReveal = false;
                    sysTrim.OnWidgetTick(true);
                    Check(sysTrim.NeedsWidgetRefreshOnReveal,
                        "Occluded SysMon tick must defer DWM redraw and flag NeedsWidgetRefreshOnReveal.");
                    sysTrim.RefreshWidgetOnRevealIfNeeded();
                    Check(!sysTrim.NeedsWidgetRefreshOnReveal,
                        "RefreshWidgetOnRevealIfNeeded must immediately redraw and clear pending reveal flag.");

                    clkTrim.WidgetState.PomodoroInitialized = true;
                    clkTrim.WidgetState.PomodoroRunning = true;
                    clkTrim.WidgetState.PomodoroTotalSec = 1500;
                    clkTrim.WidgetState.PomodoroRemainingSec = 120;
                    clkTrim.NeedsWidgetRefreshOnReveal = false;
                    clkTrim.OnWidgetTick(true);
                    Check(clkTrim.WidgetState.PomodoroRemainingSec == 119 && clkTrim.NeedsWidgetRefreshOnReveal,
                        "Occluded Clock with running Pomodoro must keep counting down accurately while deferring DWM redraw.");
                }

                // 10. v1.22.4 Adaptive Idle Watch Timer + Removed 199-Thread Explorer Reorder Hook
                Check(typeof(FenceManager).GetField("_reorderWinEventHook", Instance) == null,
                    "Unused cross-thread Explorer _reorderWinEventHook must stay removed.");
                using (var testWatchTimer = new Timer { Interval = 350 })
                {
                    typeof(FenceManager).GetField("_watchTimer", Instance).SetValue(zMgr, testWatchTimer);
                    zMgr.SyncWatchTimerInterval(false);
                    Check(testWatchTimer.Interval == 1500,
                        "Background idle desktop must relax _watchTimer to 1500ms.");
                    zMgr.SyncWatchTimerInterval(true);
                    Check(testWatchTimer.Interval == 350,
                        "Active desktop / user interaction must snap _watchTimer immediately back to 350ms.");
                }
            }
        }

        private static void CheckCalendarV123Enhancements()
        {
            var cfg = new AppConfig { GlobalThemeId = "brutal_cream", GlobalOpacityPercent = 0 };
            DateTime today = DateTime.Today;
            cfg.WidgetStore.HasTodoStore = true;
            cfg.WidgetStore.TodoItems = new List<TodoItemData>
            {
                new TodoItemData { Id = "td_dated", Text = "定时任务", ScheduleKind = TodoItemData.ScheduleKindSingleDay, StartDate = "2026-12-20", DueDate = "2026-12-20", Priority = 0, Done = false },
                new TodoItemData { Id = "td_undated_hi", Text = "未定高优待办", Priority = 1, Done = false },
                new TodoItemData { Id = "td_undated_lo", Text = "未定普通待办", Priority = 0, Done = false }
            };
            var calCfg = new FenceConfig
            {
                Id = "cal_v123",
                Title = "日历",
                CardKind = CardKinds.Calendar,
                ThemeId = "brutal_cream",
                GlassOpacityPercent = 0,
                WidgetData = new WidgetCardData()
            };
            cfg.Fences.Add(calCfg);

            var mgr = (FenceManager)FormatterServices.GetUninitializedObject(typeof(FenceManager));
            typeof(FenceManager).GetField("<Config>k__BackingField", Instance).SetValue(mgr, cfg);
            typeof(FenceManager).GetField("_forms", Instance).SetValue(mgr, new Dictionary<string, FenceChromeForm>());
            typeof(FenceManager).GetField("_knownIconCells", Instance).SetValue(mgr, new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase));
            typeof(FenceManager).GetField("_exiting", Instance).SetValue(mgr, true);

            // 1. CollectUndatedTodos returns ONLY unscheduled todos sorted active-first & priority-desc
            var undated = DesktopWidgetRenderer.CollectUndatedTodos(cfg.Fences, cfg.WidgetStore);
            Check(undated.Count == 2 && undated[0].Item.Id == "td_undated_hi" && undated[1].Item.Id == "td_undated_lo",
                "CollectUndatedTodos must collect only unscheduled todos in priority order (got " + undated.Count + ").");

            // 2. Sunday-to-Saturday layout, centered vector chevron nav arrows, and zero-shift bold day numbers!
            using (var calForm = new FenceChromeForm(mgr, calCfg))
            {
                calForm.Size = new Size(340, 340);
                calForm.WidgetState.CalendarYear = 2026;
                calForm.WidgetState.CalendarMonth = 12;
                calForm.WidgetState.SelectedDate = new DateTime(2026, 12, 10);

                Bitmap bmpUnsel = new Bitmap(calForm.Width, calForm.Height, PixelFormat.Format32bppPArgb);
                Bitmap bmpSel = new Bitmap(calForm.Width, calForm.Height, PixelFormat.Format32bppPArgb);
                try
                {
                    using (var g = Graphics.FromImage(bmpUnsel))
                        calForm.DrawLayeredSurface(g);

                    // Sunday-to-Saturday verification: 2026-12-01 is Tuesday (col 2), 2026-12-06 is Sunday (col 0), 2026-12-12 is Saturday (col 6)
                    var hitSun06 = calForm.WidgetState.HitRegions.First(h => h.Action == "cal_day" && h.TargetId == "2026-12-06");
                    var hitTue01 = calForm.WidgetState.HitRegions.First(h => h.Action == "cal_day" && h.TargetId == "2026-12-01");
                    var hitSat12 = calForm.WidgetState.HitRegions.First(h => h.Action == "cal_day" && h.TargetId == "2026-12-12");
                    var hitPrevSun = calForm.WidgetState.HitRegions.First(h => h.Action == "cal_day" && h.TargetId == "2026-11-29");
                    Check(hitSun06.Bounds.X == hitPrevSun.Bounds.X && hitSun06.Bounds.X < hitTue01.Bounds.X && hitTue01.Bounds.X < hitSat12.Bounds.X,
                        string.Format("Calendar must order Sunday(col 0)..Saturday(col 6)! Sun={0} Tue={1} Sat={2}",
                            hitSun06.Bounds.X, hitTue01.Bounds.X, hitSat12.Bounds.X));
                    Check(hitSun06.Bounds.Y == hitSat12.Bounds.Y && hitPrevSun.Bounds.Y == hitTue01.Bounds.Y,
                        "Sunday 12/06 and Saturday 12/12 must share the exact same week row (and 11/29 Sun shares week row 0 with 12/01 Tue).");

                    // FluentMiniCalendarPopup must also start on Sunday (2026-11-29 for 2026-12)
                    var pal = FluentDialogPalette.Resolve(FenceTheme.Resolve("brutal_cream").AccentColor, true);
                    using (var miniCal = new FluentMiniCalendarPopup(pal, 1f, new DateTime(2026, 12, 10), null))
                    {
                        DateTime miniStart = (DateTime)typeof(FluentMiniCalendarPopup).GetMethod("GridStart", Instance).Invoke(miniCal, null);
                        Check(miniStart == new DateTime(2026, 11, 29),
                            "FluentMiniCalendarPopup must also use Sunday-to-Saturday week order (expected 2026-11-29, got " + miniStart.ToString("yyyy-MM-dd") + ").");
                    }

                    // Vector chevron nav buttons: exact square bounds + exact optical centering inside interior
                    var prevHit = calForm.WidgetState.HitRegions.First(h => h.Action == "cal_prev");
                    var nextHit = calForm.WidgetState.HitRegions.First(h => h.Action == "cal_next");
                    Check(prevHit.Bounds.Width == prevHit.Bounds.Height && nextHit.Bounds.Width == nextHit.Bounds.Height,
                        "Calendar prev/next arrow buttons must be exact squares.");
                    Action<Rectangle, string> checkChevronCentered = (btnR, label) =>
                    {
                        // Sample interior pixels (inset 3px from rounded border) and find dark chevron ink bounding box
                        int minX = int.MaxValue, maxX = -1, minY = int.MaxValue, maxY = -1;
                        for (int y = btnR.Top + 3; y <= btnR.Bottom - 4; y++)
                        {
                            for (int x = btnR.Left + 3; x <= btnR.Right - 4; x++)
                            {
                                Color px = bmpUnsel.GetPixel(x, y);
                                int lum = (px.R * 30 + px.G * 59 + px.B * 11) / 100;
                                if (lum < 155)
                                {
                                    if (x < minX) minX = x;
                                    if (x > maxX) maxX = x;
                                    if (y < minY) minY = y;
                                    if (y > maxY) maxY = y;
                                }
                            }
                        }
                        Check(maxX > minX && maxY > minY, label + " chevron vector ink must be visibly rendered.");
                        float inkCx = (minX + maxX) * 0.5f;
                        float inkCy = (minY + maxY) * 0.5f;
                        float btnCx = btnR.X + (btnR.Width - 1) * 0.5f;
                        float btnCy = btnR.Y + (btnR.Height - 1) * 0.5f;
                        Check(Math.Abs(inkCx - btnCx) <= 0.85f && Math.Abs(inkCy - btnCy) <= 0.85f,
                            string.Format("{0} chevron must be geometrically centered! ink=({1:F2},{2:F2}) btn=({3:F2},{4:F2})",
                                label, inkCx, inkCy, btnCx, btnCy));
                    };
                    checkChevronCentered(prevHit.Bounds, "cal_prev");
                    checkChevronCentered(nextHit.Bounds, "cal_next");

                    // Zero-shift selected day number: compare day 15 ink centroid Regular (unselected) vs Bold (selected)
                    var hitDay15 = calForm.WidgetState.HitRegions.First(h => h.Action == "cal_day" && h.TargetId == "2026-12-15");
                    calForm.WidgetState.SelectedDate = new DateTime(2026, 12, 15);
                    calForm.WidgetState.CalSelAnimating = false;
                    calForm.WidgetState.CalSelAnimInitialized = false;
                    using (var g = Graphics.FromImage(bmpSel))
                        calForm.DrawLayeredSurface(g);

                    Func<Bitmap, Rectangle, Tuple<PointF, double>> measureDayInkCentroid = (bmp, cellR) =>
                    {
                        // Sample clear cell background strictly left of the digit (inside selection fill, clear of border)
                        Color bgPx = bmp.GetPixel(cellR.Left + 5, cellR.Top + cellR.Height / 2);
                        int bgLum = (bgPx.R * 30 + bgPx.G * 59 + bgPx.B * 11) / 100;
                        double sumW = 0, sumX = 0, sumY = 0;
                        int x0 = cellR.Left + Math.Max(9, cellR.Width / 4);
                        int x1 = cellR.Right - Math.Max(9, cellR.Width / 4);
                        int y0 = cellR.Top + 3;
                        int y1 = cellR.Bottom - 3;
                        for (int y = y0; y <= y1; y++)
                        {
                            for (int x = x0; x <= x1; x++)
                            {
                                Color px = bmp.GetPixel(x, y);
                                int lum = (px.R * 30 + px.G * 59 + px.B * 11) / 100;
                                double contrast = Math.Min(1.0, (bgLum - lum) / (double)Math.Max(1, bgLum - 22));
                                if (contrast > 0.25)
                                {
                                    sumW += contrast;
                                    sumX += x * contrast;
                                    sumY += y * contrast;
                                }
                            }
                        }
                        PointF pt = sumW > 0 ? new PointF((float)(sumX / sumW), (float)(sumY / sumW)) : PointF.Empty;
                        return Tuple.Create(pt, sumW);
                    };
                    var mReg = measureDayInkCentroid(bmpUnsel, hitDay15.Bounds);
                    var mBold = measureDayInkCentroid(bmpSel, hitDay15.Bounds);
                    PointF cReg = mReg.Item1;
                    PointF cBold = mBold.Item1;
                    Check(!cReg.IsEmpty && !cBold.IsEmpty && mBold.Item2 > mReg.Item2 &&
                          Math.Abs(cBold.X - cReg.X) <= 0.45f && Math.Abs(cBold.Y - cReg.Y) <= 0.45f,
                        string.Format("Selected day number bolding must NOT shift its visual center! reg=({0:F2},{1:F2},w={2:F0}) bold=({3:F2},{4:F2},w={5:F0})",
                            cReg.X, cReg.Y, mReg.Item2, cBold.X, cBold.Y, mBold.Item2));
                    float cellMidY = hitDay15.Bounds.Top + hitDay15.Bounds.Height * 0.5f;
                    Check(Math.Abs(cReg.Y - cellMidY) <= 2.5f * calForm.DpiScale,
                        string.Format("Day number must sit near the vertical middle of its cell (not pushed too high)! inkY={0:F2} cellMidY={1:F2} cellH={2}",
                            cReg.Y, cellMidY, hitDay15.Bounds.Height));
                }
                finally
                {
                    bmpUnsel.Dispose();
                    bmpSel.Dispose();
                }

                // 3. Calendar agenda simplification (no 备忘 button, no 未定 header button, larger +待办 button)
                //    while undated todos remain cleanly visible inline on Today and in Wide Split mode!
                calForm.WidgetState.CalendarYear = today.Year;
                calForm.WidgetState.CalendarMonth = today.Month;
                calForm.WidgetState.SelectedDate = today.AddDays(5);
                calForm.WidgetState.CalendarAgendaAnimInitialized = false;
                using (var bmp = new Bitmap(calForm.Width, calForm.Height, PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                    calForm.DrawLayeredSurface(g);
                int compactH = calForm.WidgetState.CalendarAgendaRect.Height;
                Check(compactH > 0 && compactH <= (int)Math.Round(40 * calForm.DpiScale),
                    "Empty non-Today date must keep compact strip even when undated todos exist. Got H=" + compactH);
                Check(!calForm.WidgetState.HitRegions.Any(h => h.Action == "cal_edit_note"),
                    "Calendar must NOT display the removed '备忘' button.");
                Check(!calForm.WidgetState.HitRegions.Any(h => h.Action == "cal_undated_toggle"),
                    "Calendar must NOT display the removed '未定' header toggle button.");
                var compactAddBtn = calForm.WidgetState.HitRegions.FirstOrDefault(h => h.Action == "cal_add_todo");
                Check(compactAddBtn != null && compactAddBtn.Bounds.Height >= (int)Math.Floor(22 * calForm.DpiScale) &&
                      compactAddBtn.Bounds.Width >= (int)Math.Floor(50 * calForm.DpiScale),
                    "Calendar '+ 待办' button must be generously sized for comfortable clicking! Got " + (compactAddBtn != null ? compactAddBtn.Bounds.ToString() : "null"));

                // Today in stacked mode auto-surfaces active undated todos inline (and lets user toggle them directly!)
                var todayHit = calForm.WidgetState.HitRegions.First(h => h.Action == "cal_today");
                Point tPt = new Point(todayHit.Bounds.Left + todayHit.Bounds.Width / 2, todayHit.Bounds.Top + todayHit.Bounds.Height / 2);
                DesktopWidgetRenderer.HandleClick(calForm, mgr, calForm.WidgetState, tPt, false);
                calForm.WidgetState.CalendarAgendaAnimInitialized = false;
                using (var bmp = new Bitmap(calForm.Width, calForm.Height, PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                    calForm.DrawLayeredSurface(g);
                Check(calForm.WidgetState.CalendarAgendaRect.Height > compactH + 20,
                    "Today with active undated todos must expand agenda panel cleanly above compact strip.");
                Check(!calForm.WidgetState.HitRegions.Any(h => h.Action == "cal_edit_note") &&
                      !calForm.WidgetState.HitRegions.Any(h => h.Action == "cal_undated_toggle"),
                    "Expanded Calendar agenda header must also omit removed '备忘' and '未定' buttons.");
                var uToggle = calForm.WidgetState.HitRegions.FirstOrDefault(h => h.Action == "cal_todo_toggle" && h.TargetId == "__store__|td_undated_hi");
                Check(uToggle != null, "Today agenda must render interactive checkboxes for inline undated todos.");
                Point chkPt = new Point(uToggle.Bounds.Left + uToggle.Bounds.Width / 2, uToggle.Bounds.Top + uToggle.Bounds.Height / 2);
                Check(DesktopWidgetRenderer.HandleClick(calForm, mgr, calForm.WidgetState, chkPt, false) &&
                      cfg.WidgetStore.TodoItems.Single(x => x.Id == "td_undated_hi").Done,
                    "Toggling an undated todo inside Calendar must immediately persist Done=true in WidgetStore.");
                // Even when Today ALSO has a dated task, remaining active undated todos stay visible inline!
                cfg.WidgetStore.TodoItems.Add(new TodoItemData
                {
                    Id = "td_today_real",
                    Text = "今日例会",
                    ScheduleKind = TodoItemData.ScheduleKindSingleDay,
                    StartDate = today.ToString("yyyy-MM-dd"),
                    DueDate = today.ToString("yyyy-MM-dd")
                });
                calForm.WidgetState.CalendarAgendaAnimInitialized = false;
                calForm.WidgetState.CalendarAgendaScrollPx = 0;
                using (var bmp = new Bitmap(calForm.Width, calForm.Height, PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                    calForm.DrawLayeredSurface(g);
                bool hasTodayTask = calForm.WidgetState.HitRegions.Any(h => h.Action == "cal_todo_toggle" && h.TargetId == "__store__|td_today_real");
                bool hasUndatedInline = calForm.WidgetState.HitRegions.Any(h => h.Action == "cal_todo_toggle" && h.TargetId == "__store__|td_undated_lo");
                if (!hasUndatedInline && calForm.WidgetState.CalendarAgendaMaxScrollPx > 0)
                {
                    calForm.WidgetState.CalendarAgendaScrollPx = calForm.WidgetState.CalendarAgendaMaxScrollPx;
                    using (var bmp = new Bitmap(calForm.Width, calForm.Height, PixelFormat.Format32bppPArgb))
                    using (var g = Graphics.FromImage(bmp))
                        calForm.DrawLayeredSurface(g);
                    hasUndatedInline = calForm.WidgetState.HitRegions.Any(h => h.Action == "cal_todo_toggle" && h.TargetId == "__store__|td_undated_lo");
                    calForm.WidgetState.CalendarAgendaScrollPx = 0;
                }
                Check(hasTodayTask && hasUndatedInline,
                    "Today in stacked mode must show BOTH Today's dated tasks and inline undated todos together.");

                // 4. Wide Split mode always displays undated todos inline even on an empty non-Today date!
                calForm.Size = new Size((int)Math.Ceiling(460 * calForm.DpiScale), (int)Math.Ceiling(280 * calForm.DpiScale));
                calForm.WidgetState.SelectedDate = today.AddDays(5);
                calForm.WidgetState.CalendarShowUndated = false;
                using (var bmp = new Bitmap(calForm.Width, calForm.Height, PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                    calForm.DrawLayeredSurface(g);
                Check(calForm.WidgetState.HitRegions.Any(h => h.Action == "cal_todo_toggle" && h.TargetId == "__store__|td_undated_lo"),
                    "Wide Split Calendar must always show undated todos inline in the right-hand agenda panel.");
            }
        }

        private static void CheckCalendarTwoTodoKindsAndHeaderLayout(string dir)
        {
            // 1. Two distinct Todo schedule categories: single_day ("仅当日") vs deadline ("截止前完成")
            var singleTimed = new TodoItemData
            {
                Id = "sd_timed",
                Text = "当日评审会",
                ScheduleKind = TodoItemData.ScheduleKindSingleDay,
                StartDate = "2026-12-10",
                StartTime = "14:00",
                DueTime = "15:30",
                Priority = 1
            };
            singleTimed.NormalizeSchedule();
            Check(singleTimed.IsSingleDaySchedule && !singleTimed.IsDeadlineSchedule &&
                  singleTimed.StartDate == "2026-12-10" && singleTimed.DueDate == "2026-12-10" &&
                  singleTimed.StartTime == "14:00" && singleTimed.DueTime == "15:30",
                "Single-day todo must normalize StartDate==DueDate while keeping optional start/end times.");
            Check(!singleTimed.OccursOnDate(new DateTime(2026, 12, 6)) &&
                  !singleTimed.OccursOnDate(new DateTime(2026, 12, 9)) &&
                  singleTimed.OccursOnDate(new DateTime(2026, 12, 10)) &&
                  !singleTimed.OccursOnDate(new DateTime(2026, 12, 11)) &&
                  !singleTimed.IsUpcomingDeadlineOnDate(new DateTime(2026, 12, 10)) &&
                  singleTimed.FormatForDateAgenda(new DateTime(2026, 12, 10)) == "14:00-15:30",
                "Single-day todo must appear ONLY on its exact day and format its single-day time range.");

            var singleAllDay = new TodoItemData
            {
                Id = "sd_allday",
                Text = "当日体检",
                ScheduleKind = TodoItemData.ScheduleKindSingleDay,
                DueDate = "2026-12-10"
            };
            singleAllDay.NormalizeSchedule();
            Check(singleAllDay.IsSingleDaySchedule && singleAllDay.FormatForDateAgenda(new DateTime(2026, 12, 10)) == "当日",
                "All-day single-day todo must display '当日' agenda badge.");

            var deadlineOpen = new TodoItemData
            {
                Id = "dl_open",
                Text = "提交季度汇报",
                ScheduleKind = TodoItemData.ScheduleKindDeadline,
                DueDate = "2026-12-15",
                Priority = 0
            };
            deadlineOpen.NormalizeSchedule();
            Check(deadlineOpen.IsDeadlineSchedule && !deadlineOpen.IsSingleDaySchedule && !deadlineOpen.HasStartDate,
                "Open-start deadline todo must resolve to deadline schedule with no StartDate.");
            Check(deadlineOpen.OccursOnDate(new DateTime(2026, 12, 6)) &&
                  deadlineOpen.IsUpcomingDeadlineOnDate(new DateTime(2026, 12, 6)) &&
                  deadlineOpen.FormatForDateAgenda(new DateTime(2026, 12, 6)) == "12/15 止",
                "Deadline todo without StartDate must appear on earlier dates as an upcoming deadline ('12/15 止').");
            Check(deadlineOpen.OccursOnDate(new DateTime(2026, 12, 14)) &&
                  deadlineOpen.IsUpcomingDeadlineOnDate(new DateTime(2026, 12, 14)) &&
                  deadlineOpen.FormatForDateAgenda(new DateTime(2026, 12, 14)) == "明天止",
                "Deadline todo one day before DueDate must show '明天止'.");
            Check(deadlineOpen.OccursOnDate(new DateTime(2026, 12, 15)) &&
                  !deadlineOpen.IsUpcomingDeadlineOnDate(new DateTime(2026, 12, 15)) &&
                  deadlineOpen.FormatForDateAgenda(new DateTime(2026, 12, 15)) == "当日截止",
                "Deadline todo on its DueDate must appear as due-today ('当日截止'), not upcoming.");
            Check(!deadlineOpen.OccursOnDate(new DateTime(2026, 12, 16)),
                "Deadline todo must NOT appear on dates strictly after its DueDate.");

            var deadlineFutureStart = new TodoItemData
            {
                Id = "dl_future_start",
                Text = "十号后开始准备发布",
                ScheduleKind = TodoItemData.ScheduleKindDeadline,
                StartDate = "2026-12-10",
                DueDate = "2026-12-15",
                DueTime = "18:00",
                Priority = 2
            };
            deadlineFutureStart.NormalizeSchedule();
            Check(!deadlineFutureStart.OccursOnDate(new DateTime(2026, 12, 6)) &&
                  !deadlineFutureStart.OccursOnDate(new DateTime(2026, 12, 9)),
                "Deadline todo whose StartDate is later than the viewed date MUST be hidden on earlier dates.");
            Check(deadlineFutureStart.OccursOnDate(new DateTime(2026, 12, 10)) &&
                  deadlineFutureStart.IsUpcomingDeadlineOnDate(new DateTime(2026, 12, 10)) &&
                  deadlineFutureStart.OccursOnDate(new DateTime(2026, 12, 15)) &&
                  !deadlineFutureStart.IsUpcomingDeadlineOnDate(new DateTime(2026, 12, 15)) &&
                  deadlineFutureStart.FormatForDateAgenda(new DateTime(2026, 12, 15)) == "18:00 止" &&
                  !deadlineFutureStart.OccursOnDate(new DateTime(2026, 12, 16)),
                "Deadline todo with StartDate must appear across [StartDate..DueDate] and hide after DueDate.");

            // Legacy backward compatibility (ScheduleKind == null)
            var legacyDueOnly = new TodoItemData { Id = "leg_due", Text = "旧版截止", DueDate = "2026-12-15" };
            var legacySameDay = new TodoItemData { Id = "leg_day", Text = "旧版当日", StartDate = "2026-12-10", DueDate = "2026-12-10" };
            Check(legacyDueOnly.IsDeadlineSchedule && legacyDueOnly.OccursOnDate(new DateTime(2026, 12, 6)),
                "Legacy DueDate-only todo must infer deadline behavior cleanly.");
            Check(legacySameDay.IsSingleDaySchedule && legacySameDay.OccursOnDate(new DateTime(2026, 12, 10)) && !legacySameDay.OccursOnDate(new DateTime(2026, 12, 6)),
                "Legacy StartDate==DueDate todo must infer single-day behavior cleanly.");

            // 2. JSON round-trip persistence for explicit ScheduleKind
            var cfg = new AppConfig { GlobalThemeId = "acrylic_light", GlobalOpacityPercent = 15 };
            cfg.WidgetStore.HasTodoStore = true;
            cfg.WidgetStore.TodoItems = new List<TodoItemData> { singleTimed, deadlineOpen, deadlineFutureStart };
            var calCfg = new FenceConfig
            {
                Id = "cal_v124",
                Title = "日历",
                CardKind = CardKinds.Calendar,
                ThemeId = "acrylic_light",
                GlassOpacityPercent = 15,
                WidgetData = new WidgetCardData()
            };
            cfg.Fences.Add(calCfg);

            string p = Path.Combine(dir, "todo_two_kinds_v124.json");
            cfg.Save(p);
            var reloaded = AppConfig.Load(p);
            var rSingle = reloaded.WidgetStore.TodoItems.Single(x => x.Id == "sd_timed");
            var rDl = reloaded.WidgetStore.TodoItems.Single(x => x.Id == "dl_open");
            Check(rSingle.ScheduleKind == TodoItemData.ScheduleKindSingleDay && rDl.ScheduleKind == TodoItemData.ScheduleKindDeadline,
                "Explicit ScheduleKind must survive JSON save/load round-trip intact.");

            // 3. Calendar collector ordering + live agenda rendering for both on-day & upcoming deadlines
            var dec06List = DesktopWidgetRenderer.CollectLinkedTodosForDate(cfg.Fences, new DateTime(2026, 12, 6), cfg.WidgetStore);
            Check(dec06List.Count == 1 && dec06List[0].Item.Id == "dl_open",
                "On 12/06 only open-start deadline due later should show (single-day 12/10 and future-start 12/10..15 must be hidden). Got " + dec06List.Count);

            var dec10List = DesktopWidgetRenderer.CollectLinkedTodosForDate(cfg.Fences, new DateTime(2026, 12, 10), cfg.WidgetStore);
            Check(dec10List.Count == 3 && dec10List[0].Item.Id == "sd_timed",
                "On 12/10 on-day task must come first followed by both active upcoming deadlines. Got " + dec10List.Count);

            var mgr = (FenceManager)FormatterServices.GetUninitializedObject(typeof(FenceManager));
            typeof(FenceManager).GetField("<Config>k__BackingField", Instance).SetValue(mgr, cfg);
            typeof(FenceManager).GetField("_forms", Instance).SetValue(mgr, new Dictionary<string, FenceChromeForm>());
            typeof(FenceManager).GetField("_knownIconCells", Instance).SetValue(mgr, new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase));
            typeof(FenceManager).GetField("_exiting", Instance).SetValue(mgr, true);

            using (var calForm = new FenceChromeForm(mgr, calCfg))
            {
                float dpi = calForm.DpiScale;
                Action redrawCal = () =>
                {
                    using (var bmp = new Bitmap(calForm.Width, calForm.Height, PixelFormat.Format32bppPArgb))
                    using (var g = Graphics.FromImage(bmp))
                        calForm.DrawLayeredSurface(g);
                };

                // Wide split rendering of 12/10 shows BOTH single-day AND upcoming deadline interactive toggles
                calForm.Size = new Size((int)Math.Ceiling(470 * dpi), (int)Math.Ceiling(310 * dpi));
                calForm.WidgetState.CalendarYear = 2026;
                calForm.WidgetState.CalendarMonth = 12;
                calForm.WidgetState.SelectedDate = new DateTime(2026, 12, 10);
                calForm.WidgetState.CalendarShowUndated = false;
                redrawCal();
                Check(calForm.WidgetState.HitRegions.Any(h => h.Action == "cal_todo_toggle" && h.TargetId == "__store__|sd_timed") &&
                      calForm.WidgetState.HitRegions.Any(h => h.Action == "cal_todo_toggle" && h.TargetId == "__store__|dl_open") &&
                      calForm.WidgetState.HitRegions.Any(h => h.Action == "cal_todo_toggle" && h.TargetId == "__store__|dl_future_start"),
                    "Calendar agenda on 12/10 must render interactive toggles for both on-day single-day task and upcoming deadlines.");

                // Toggle upcoming deadline directly from Calendar agenda
                var dlToggle = calForm.WidgetState.HitRegions.First(h => h.Action == "cal_todo_toggle" && h.TargetId == "__store__|dl_open");
                Point dlPt = new Point(dlToggle.Bounds.Left + dlToggle.Bounds.Width / 2, dlToggle.Bounds.Top + dlToggle.Bounds.Height / 2);
                Check(DesktopWidgetRenderer.HandleClick(calForm, mgr, calForm.WidgetState, dlPt, false) && deadlineOpen.Done,
                    "Toggling an upcoming deadline item inside Calendar agenda must persist Done=true.");

                // 4. Calendar Header Navigation Layout:
                //    - '今天', '<', and '>' have strictly equal spacing between adjacent buttons
                //    - '今天' button appears ONLY when NOT on today!
                DateTime today = DateTime.Today;
                calForm.Size = new Size((int)Math.Ceiling(340 * dpi), (int)Math.Ceiling(340 * dpi));
                calForm.WidgetState.CalendarYear = today.Year;
                calForm.WidgetState.CalendarMonth = today.Month;
                calForm.WidgetState.SelectedDate = today;
                calForm.WidgetState.CalendarShowUndated = false;
                redrawCal();

                var prevOnToday = calForm.WidgetState.HitRegions.First(h => h.Action == "cal_prev");
                var nextOnToday = calForm.WidgetState.HitRegions.First(h => h.Action == "cal_next");
                var todayOnToday = calForm.WidgetState.HitRegions.FirstOrDefault(h => h.Action == "cal_today");
                int arrowGap = nextOnToday.Bounds.Left - prevOnToday.Bounds.Right;
                Check(todayOnToday == null,
                    "Calendar header MUST hide '今天' button when already viewing & selecting Today.");
                Check(prevOnToday.Bounds.Y == nextOnToday.Bounds.Y && arrowGap >= 3 && arrowGap <= (int)Math.Ceiling(6 * dpi) &&
                      prevOnToday.Bounds.Height >= (int)Math.Floor(19 * dpi) && prevOnToday.Bounds.Height <= (int)Math.Ceiling(23 * dpi),
                    string.Format("Prev and Next arrows must have sleek height and clean spacing! arrowGap={0} prev={1} next={2}",
                        arrowGap, prevOnToday.Bounds, nextOnToday.Bounds));

                // Select a different date in the SAME month -> '今天' button MUST appear with EXACTLY equal gap as prev<->next!
                calForm.WidgetState.SelectedDate = today.Day == 1 ? today.AddDays(1) : today.AddDays(-1);
                redrawCal();
                var prevAway = calForm.WidgetState.HitRegions.First(h => h.Action == "cal_prev");
                var nextAway = calForm.WidgetState.HitRegions.First(h => h.Action == "cal_next");
                var todayAway = calForm.WidgetState.HitRegions.FirstOrDefault(h => h.Action == "cal_today");
                Check(todayAway != null,
                    "Calendar header MUST show '今天' button when another date is selected.");
                int arrowGapAway = nextAway.Bounds.Left - prevAway.Bounds.Right;
                int todayGapAway = prevAway.Bounds.Left - todayAway.Bounds.Right;
                Check(todayAway.Bounds.Y == prevAway.Bounds.Y &&
                      todayGapAway == arrowGapAway && arrowGapAway >= 3,
                    string.Format("'今天', '<', and '>' must have strictly equal spacing! todayGap={0} arrowGap={1}",
                        todayGapAway, arrowGapAway));

                // Click '今天' -> returns to Today and hides '今天' button again!
                Point tPt = new Point(todayAway.Bounds.Left + todayAway.Bounds.Width / 2, todayAway.Bounds.Top + todayAway.Bounds.Height / 2);
                Check(DesktopWidgetRenderer.HandleClick(calForm, mgr, calForm.WidgetState, tPt, false) &&
                      calForm.WidgetState.SelectedDate.Date == today,
                    "Clicking '今天' must jump back to Today.");
                redrawCal();
                Check(!calForm.WidgetState.HitRegions.Any(h => h.Action == "cal_today"),
                    "After returning to Today, '今天' button must disappear again.");
                // Settle the fade-out to Today (0.0) before navigating to next month
                calForm.WidgetState.CalTodayStartTicks = System.Diagnostics.Stopwatch.GetTimestamp() - (long)(0.60 * System.Diagnostics.Stopwatch.Frequency);
                DesktopWidgetRenderer.StepWidgetAnimations(calForm.WidgetState);
                Check(!calForm.WidgetState.CalTodayAnimating && calForm.WidgetState.CalTodayAlpha <= 0.001f,
                    "'今天' button fade-out must settle to 0 after returning to Today.");

                // Navigating to another month also brings back '今天' button with equal spacing
                var nextBtnHit = calForm.WidgetState.HitRegions.First(h => h.Action == "cal_next");
                DesktopWidgetRenderer.HandleClick(calForm, mgr, calForm.WidgetState,
                    new Point(nextBtnHit.Bounds.Left + nextBtnHit.Bounds.Width / 2, nextBtnHit.Bounds.Top + nextBtnHit.Bounds.Height / 2), false);
                redrawCal();
                var todayNextMo = calForm.WidgetState.HitRegions.FirstOrDefault(h => h.Action == "cal_today");
                var prevNextMo = calForm.WidgetState.HitRegions.First(h => h.Action == "cal_prev");
                var nextNextMo = calForm.WidgetState.HitRegions.First(h => h.Action == "cal_next");
                Check(todayNextMo != null && (prevNextMo.Bounds.Left - todayNextMo.Bounds.Right) == (nextNextMo.Bounds.Left - prevNextMo.Bounds.Right),
                    "Viewing a different month must display '今天' button with exact equal gap to '<' and '>'.");

                // '今天' button fades in smoothly and settles to the exact same solid theme-accent fill style as '+ 待办'
                Check(calForm.WidgetState.CalTodayAnimating && Math.Abs(calForm.WidgetState.CalTodayTargetAlpha - 1f) < 0.01f,
                    "Navigating away from Today must start smooth fade-in animation for the '今天' button.");
                long settledTicks = System.Diagnostics.Stopwatch.GetTimestamp() - (long)(0.60 * System.Diagnostics.Stopwatch.Frequency);
                calForm.WidgetState.CalTodayStartTicks = settledTicks;
                calForm.WidgetState.CalAgendaSlideStartTicks = settledTicks;
                calForm.WidgetState.CalMonthSlideStartTicks = settledTicks;
                DesktopWidgetRenderer.StepWidgetAnimations(calForm.WidgetState);
                Check(!calForm.WidgetState.CalTodayAnimating && Math.Abs(calForm.WidgetState.CalTodayAlpha - 1f) < 0.01f,
                    "'今天' button fade-in must settle cleanly to full opacity.");
                using (var bmpAccent = new Bitmap(calForm.Width, calForm.Height, PixelFormat.Format32bppPArgb))
                {
                    using (var gA = Graphics.FromImage(bmpAccent))
                        calForm.DrawLayeredSurface(gA);
                    var addBtnA = calForm.WidgetState.HitRegions.First(h => h.Action == "cal_add_todo");
                    Color todayFillPx = bmpAccent.GetPixel(todayNextMo.Bounds.Left + 5, todayNextMo.Bounds.Top + 4);
                    Color addFillPx = bmpAccent.GetPixel(addBtnA.Bounds.Left + 5, addBtnA.Bounds.Top + 4);
                    Check(Math.Abs(todayFillPx.R - addFillPx.R) <= 24 &&
                          Math.Abs(todayFillPx.G - addFillPx.G) <= 24 &&
                          Math.Abs(todayFillPx.B - addFillPx.B) <= 24 &&
                          todayFillPx.A >= 210 && addFillPx.A >= 210,
                        string.Format("'今天' button must match '+ 待办' solid theme-accent fill! today={0} add={1}", todayFillPx, addFillPx));
                }

                // Mouse wheel in Calendar MUST NEVER switch months — ONLY scroll the agenda list when it overflows!
                int wheelYearBefore = calForm.WidgetState.CalendarYear;
                int wheelMonthBefore = calForm.WidgetState.CalendarMonth;
                Point gridPt = new Point(calForm.Width / 2, calForm.HeaderHeight + (int)(80 * dpi));
                Check(!DesktopWidgetRenderer.HandleWheelAt(calForm, calForm.WidgetState, -120, gridPt) &&
                      calForm.WidgetState.CalendarYear == wheelYearBefore &&
                      calForm.WidgetState.CalendarMonth == wheelMonthBefore,
                    "Scrolling mouse wheel over Calendar month grid must NOT switch months!");

                // When agenda overflows, scrolling over CalendarAgendaRect scrolls the agenda (without switching months)
                calForm.WidgetState.CalendarYear = 2026;
                calForm.WidgetState.CalendarMonth = 12;
                calForm.WidgetState.SelectedDate = new DateTime(2026, 12, 10);
                for (int k = 0; k < 5; k++)
                {
                    cfg.WidgetStore.TodoItems.Add(new TodoItemData
                    {
                        Id = "ovf_" + k,
                        Text = "溢出滚动任务 " + k,
                        ScheduleKind = TodoItemData.ScheduleKindSingleDay,
                        StartDate = "2026-12-10",
                        DueDate = "2026-12-10"
                    });
                }
                calForm.WidgetState.CalendarAgendaAnimInitialized = false;
                calForm.WidgetState.CalendarAgendaScrollPx = 0;
                redrawCal();
                Check(calForm.WidgetState.CalendarAgendaMaxScrollPx > 0, "Precondition: 8 items in stacked agenda must overflow.");
                Point agendaCenter = new Point(
                    calForm.WidgetState.CalendarAgendaRect.Left + calForm.WidgetState.CalendarAgendaRect.Width / 2,
                    calForm.WidgetState.CalendarAgendaRect.Top + calForm.WidgetState.CalendarAgendaRect.Height / 2);
                Check(DesktopWidgetRenderer.HandleWheelAt(calForm, calForm.WidgetState, -120, agendaCenter) &&
                      calForm.WidgetState.CalendarAgendaScrollPx > 0 &&
                      calForm.WidgetState.CalendarYear == 2026 && calForm.WidgetState.CalendarMonth == 12,
                    "Scrolling wheel over overflowing Calendar agenda must scroll the todo list without changing month!");
                Check(!DesktopWidgetRenderer.HandleWheelAt(calForm, calForm.WidgetState, -120, gridPt) &&
                      calForm.WidgetState.CalendarYear == 2026 && calForm.WidgetState.CalendarMonth == 12,
                    "Scrolling wheel outside agenda panel must still NEVER switch months!");

                // 5. Overdue unfinished todos MUST surface cleanly in Calendar on Today (and in Wide Split) so nothing is forgotten!
                var overdueCfg = new AppConfig { GlobalThemeId = "acrylic_light", GlobalOpacityPercent = 15 };
                overdueCfg.WidgetStore.HasTodoStore = true;
                var ovPastSingle = new TodoItemData
                {
                    Id = "ov_past_single",
                    Text = "前天忘记做的事",
                    ScheduleKind = TodoItemData.ScheduleKindSingleDay,
                    StartDate = today.AddDays(-2).ToString("yyyy-MM-dd"),
                    DueDate = today.AddDays(-2).ToString("yyyy-MM-dd"),
                    Priority = 1,
                    Done = false
                };
                var ovPastDeadline = new TodoItemData
                {
                    Id = "ov_past_deadline",
                    Text = "昨天截止未交报告",
                    ScheduleKind = TodoItemData.ScheduleKindDeadline,
                    DueDate = today.AddDays(-1).ToString("yyyy-MM-dd"),
                    Priority = 2,
                    Done = false
                };
                var ovPastDone = new TodoItemData
                {
                    Id = "ov_past_done",
                    Text = "前天已完成事项",
                    ScheduleKind = TodoItemData.ScheduleKindSingleDay,
                    StartDate = today.AddDays(-2).ToString("yyyy-MM-dd"),
                    DueDate = today.AddDays(-2).ToString("yyyy-MM-dd"),
                    Done = true
                };
                overdueCfg.WidgetStore.TodoItems = new List<TodoItemData> { ovPastSingle, ovPastDeadline, ovPastDone };
                Check(ovPastSingle.IsPastDayOverdue(today) && ovPastSingle.FormatOverdueAgendaBadge(today) == "逾期2天" &&
                      ovPastDeadline.IsPastDayOverdue(today) && ovPastDeadline.FormatOverdueAgendaBadge(today) == "逾期1天" &&
                      !ovPastDone.IsPastDayOverdue(today),
                    "IsPastDayOverdue & FormatOverdueAgendaBadge must accurately identify unfinished past-day tasks.");

                var ovCollected = DesktopWidgetRenderer.CollectOverdueTodos(overdueCfg.Fences, today, overdueCfg.WidgetStore);
                Check(ovCollected.Count == 2 && ovCollected[0].Item.Id == "ov_past_deadline" && ovCollected[1].Item.Id == "ov_past_single",
                    "CollectOverdueTodos must return only unfinished past-day tasks ordered by priority desc.");

                var ovCalCfg = new FenceConfig { Id = "ov_cal", Title = "日历", CardKind = CardKinds.Calendar, ThemeId = "acrylic_light", WidgetData = new WidgetCardData() };
                overdueCfg.Fences.Add(ovCalCfg);
                var ovMgr = (FenceManager)FormatterServices.GetUninitializedObject(typeof(FenceManager));
                typeof(FenceManager).GetField("<Config>k__BackingField", Instance).SetValue(ovMgr, overdueCfg);
                typeof(FenceManager).GetField("_forms", Instance).SetValue(ovMgr, new Dictionary<string, FenceChromeForm>());
                typeof(FenceManager).GetField("_knownIconCells", Instance).SetValue(ovMgr, new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase));
                typeof(FenceManager).GetField("_exiting", Instance).SetValue(ovMgr, true);

                using (var ovForm = new FenceChromeForm(ovMgr, ovCalCfg))
                {
                    float odpi = ovForm.DpiScale;
                    ovForm.Size = new Size((int)Math.Ceiling(340 * odpi), (int)Math.Ceiling(340 * odpi));
                    ovForm.WidgetState.CalendarYear = today.Year;
                    ovForm.WidgetState.CalendarMonth = today.Month;
                    ovForm.WidgetState.SelectedDate = today;
                    using (var bmp = new Bitmap(ovForm.Width, ovForm.Height, PixelFormat.Format32bppPArgb))
                    using (var g = Graphics.FromImage(bmp))
                        ovForm.DrawLayeredSurface(g);

                    Check(ovForm.WidgetState.CalendarAgendaRect.Height > (int)Math.Round(55 * odpi),
                        "Today with overdue unfinished todos must expand agenda automatically even when Today has 0 own tasks.");
                    Check(ovForm.WidgetState.HitRegions.Any(h => h.Action == "cal_todo_toggle" && h.TargetId == "__store__|ov_past_deadline") &&
                          ovForm.WidgetState.HitRegions.Any(h => h.Action == "cal_todo_toggle" && h.TargetId == "__store__|ov_past_single") &&
                          !ovForm.WidgetState.HitRegions.Any(h => h.Action == "cal_todo_toggle" && h.TargetId == "__store__|ov_past_done"),
                        "Today agenda must display interactive checkboxes for both unfinished overdue todos and exclude completed past todos.");

                    // Checking off an overdue todo directly in Calendar clears it from overdue list!
                    var ovChk = ovForm.WidgetState.HitRegions.First(h => h.Action == "cal_todo_toggle" && h.TargetId == "__store__|ov_past_deadline");
                    Point ovPt = new Point(ovChk.Bounds.Left + ovChk.Bounds.Width / 2, ovChk.Bounds.Top + ovChk.Bounds.Height / 2);
                    Check(DesktopWidgetRenderer.HandleClick(ovForm, ovMgr, ovForm.WidgetState, ovPt, false) && ovPastDeadline.Done,
                        "Toggling an overdue task inside Calendar must persist Done=true.");
                    Check(DesktopWidgetRenderer.CollectOverdueTodos(overdueCfg.Fences, today, overdueCfg.WidgetStore).Count == 1,
                        "Completed overdue task must disappear from CollectOverdueTodos immediately.");

                    // Past date renders its own task ONCE (zero duplicate with overdue section!)
                    ovForm.Size = new Size((int)Math.Ceiling(470 * odpi), (int)Math.Ceiling(300 * odpi));
                    ovForm.WidgetState.SelectedDate = today.AddDays(-2);
                    using (var bmp = new Bitmap(ovForm.Width, ovForm.Height, PixelFormat.Format32bppPArgb))
                    using (var g = Graphics.FromImage(bmp))
                        ovForm.DrawLayeredSurface(g);
                    Check(ovForm.WidgetState.HitRegions.Count(h => h.Action == "cal_todo_toggle" && h.TargetId == "__store__|ov_past_single") == 1,
                        "Viewing the past date itself must display the overdue task exactly ONCE (no duplicate).");

                    // Wide Split on a future date keeps remaining overdue unfinished task visible
                    ovForm.WidgetState.SelectedDate = today.AddDays(3);
                    using (var bmp = new Bitmap(ovForm.Width, ovForm.Height, PixelFormat.Format32bppPArgb))
                    using (var g = Graphics.FromImage(bmp))
                        ovForm.DrawLayeredSurface(g);
                    Check(ovForm.WidgetState.HitRegions.Any(h => h.Action == "cal_todo_toggle" && h.TargetId == "__store__|ov_past_single"),
                        "Wide Split Calendar must keep remaining unfinished overdue tasks visible when browsing upcoming dates.");

                    // 6. Distance-proportional synchronized calendar transitions:
                    //    - Adjacent 1-cell clicks feel crisp & snappy (~175ms)
                    //    - Distant cross-grid moves glide smoothly (~360-620ms, >= 1.9x adjacent duration)
                    //    - Day highlight glide, '今天' fade-in/out, and directional agenda slide ALWAYS share the EXACT same duration!
                    double curve1 = DesktopWidgetRenderer.ComputeCalendarDistanceDurationMs(1.0);
                    double curve3 = DesktopWidgetRenderer.ComputeCalendarDistanceDurationMs(3.0);
                    double curve6 = DesktopWidgetRenderer.ComputeCalendarDistanceDurationMs(6.0);
                    Check(curve1 >= 160.0 && curve1 <= 190.0 &&
                          curve3 >= 300.0 && curve3 <= 350.0 &&
                          curve6 >= 480.0 && curve6 <= 560.0 &&
                          curve6 >= curve1 * 2.5,
                        string.Format("Calendar distance duration curve must scale crisply from adjacent (~175ms) to far (~516ms)! d1={0:F0} d3={1:F0} d6={2:F0}",
                            curve1, curve3, curve6));

                    // 6a. Adjacent 1-cell move from Today -> crisp ~175ms synchronized transition that settles by 200ms!
                    DateTime adjDay = ((int)today.DayOfWeek < 6 && today.AddDays(1).Month == today.Month)
                        ? today.AddDays(1)
                        : today.AddDays(-1);
                    ovForm.WidgetState.CalendarYear = today.Year;
                    ovForm.WidgetState.CalendarMonth = today.Month;
                    ovForm.WidgetState.SelectedDate = today;
                    ovForm.WidgetState.CalSelAnimInitialized = false;
                    ovForm.WidgetState.CalTodayAnimInitialized = false;
                    ovForm.WidgetState.CalAgendaSlideAnimating = false;
                    using (var bmp = new Bitmap(ovForm.Width, ovForm.Height, PixelFormat.Format32bppPArgb))
                    using (var g = Graphics.FromImage(bmp))
                        ovForm.DrawLayeredSurface(g);
                    var adjHit = ovForm.WidgetState.HitRegions.First(h => h.Action == "cal_day" && h.TargetId == adjDay.ToString("yyyy-MM-dd"));
                    DesktopWidgetRenderer.HandleClick(ovForm, ovMgr, ovForm.WidgetState,
                        new Point(adjHit.Bounds.Left + adjHit.Bounds.Width / 2, adjHit.Bounds.Top + adjHit.Bounds.Height / 2), false);
                    using (var bmp = new Bitmap(ovForm.Width, ovForm.Height, PixelFormat.Format32bppPArgb))
                    using (var g = Graphics.FromImage(bmp))
                        ovForm.DrawLayeredSurface(g);
                    double nearDur = ovForm.WidgetState.CalSelDurationMs;
                    Check(ovForm.WidgetState.CalSelAnimating && nearDur >= 160.0 && nearDur <= 195.0 &&
                          Math.Abs(ovForm.WidgetState.CalTodayDurationMs - nearDur) < 0.5 &&
                          Math.Abs(ovForm.WidgetState.CalAgendaSlideDurationMs - nearDur) < 0.5,
                        string.Format("Adjacent 1-cell click must use crisp ~175ms duration across all 3 animations! sel={0:F1} today={1:F1} slide={2:F1}",
                            nearDur, ovForm.WidgetState.CalTodayDurationMs, ovForm.WidgetState.CalAgendaSlideDurationMs));
                    long afterNearTicks = System.Diagnostics.Stopwatch.GetTimestamp() - (long)(0.21 * System.Diagnostics.Stopwatch.Frequency);
                    ovForm.WidgetState.CalSelStartTicks = afterNearTicks;
                    ovForm.WidgetState.CalTodayStartTicks = afterNearTicks;
                    ovForm.WidgetState.CalAgendaSlideStartTicks = afterNearTicks;
                    DesktopWidgetRenderer.StepWidgetAnimations(ovForm.WidgetState);
                    Check(!ovForm.WidgetState.CalSelAnimating && !ovForm.WidgetState.CalTodayAnimating && !ovForm.WidgetState.CalAgendaSlideAnimating,
                        "Adjacent 1-cell Calendar transition must finish briskly by 210ms (never sluggish!).");

                    // 6b. Distant cross-grid return to Today -> noticeably longer relaxed glide (>= 1.95x adjacent!)
                    DateTime firstOfCurMo = new DateTime(today.Year, today.Month, 1);
                    DateTime curGridStart = firstOfCurMo.AddDays(-(int)firstOfCurMo.DayOfWeek);
                    int todayOff = (int)(today - curGridStart).TotalDays;
                    int todayCol = todayOff % 7, todayRow = todayOff / 7;
                    DateTime farSameMonth = firstOfCurMo;
                    double bestFarDist = -1.0;
                    int daysInCurMo = DateTime.DaysInMonth(today.Year, today.Month);
                    for (int candDay = 1; candDay <= daysInCurMo; candDay++)
                    {
                        DateTime cand = new DateTime(today.Year, today.Month, candDay);
                        int cOff = (int)(cand - curGridStart).TotalDays;
                        double dist = Math.Sqrt(Math.Pow((cOff % 7) - todayCol, 2) + Math.Pow((cOff / 7) - todayRow, 2));
                        if (dist > bestFarDist) { bestFarDist = dist; farSameMonth = cand; }
                    }
                    int expectedReturnDir = today > farSameMonth ? 1 : -1;
                    ovForm.WidgetState.CalendarYear = today.Year;
                    ovForm.WidgetState.CalendarMonth = today.Month;
                    ovForm.WidgetState.SelectedDate = farSameMonth;
                    ovForm.WidgetState.CalSelAnimInitialized = false;
                    ovForm.WidgetState.CalTodayAnimInitialized = false;
                    ovForm.WidgetState.CalAgendaSlideAnimating = false;
                    using (var bmp = new Bitmap(ovForm.Width, ovForm.Height, PixelFormat.Format32bppPArgb))
                    using (var g = Graphics.FromImage(bmp))
                        ovForm.DrawLayeredSurface(g);
                    Check(Math.Abs(ovForm.WidgetState.CalTodayAlpha - 1f) < 0.01f, "Precondition: '今天' starts fully opaque away from Today.");

                    var todayReturnBtn = ovForm.WidgetState.HitRegions.First(h => h.Action == "cal_today");
                    DesktopWidgetRenderer.HandleClick(ovForm, ovMgr, ovForm.WidgetState,
                        new Point(todayReturnBtn.Bounds.Left + todayReturnBtn.Bounds.Width / 2, todayReturnBtn.Bounds.Top + todayReturnBtn.Bounds.Height / 2), false);
                    using (var bmp = new Bitmap(ovForm.Width, ovForm.Height, PixelFormat.Format32bppPArgb))
                    using (var g = Graphics.FromImage(bmp))
                        ovForm.DrawLayeredSurface(g);

                    double farDur = ovForm.WidgetState.CalSelDurationMs;
                    Check(ovForm.WidgetState.CalSelAnimating && farDur >= 355.0 && farDur >= nearDur * 1.95 &&
                          ovForm.WidgetState.CalTodayAnimating && Math.Abs(ovForm.WidgetState.CalTodayTargetAlpha - 0f) < 0.01f &&
                          ovForm.WidgetState.CalAgendaSlideAnimating && ovForm.WidgetState.CalAgendaSlideDir == expectedReturnDir,
                        string.Format("Distant return to Today must use relaxed distance-proportional duration (>=1.95x adjacent) and synchronize all 3 animations! near={0:F0}ms far={1:F0}ms dist={2:F2} todayFade={3} slide={4}(dir={5})",
                            nearDur, farDur, bestFarDist, ovForm.WidgetState.CalTodayAnimating, ovForm.WidgetState.CalAgendaSlideAnimating, ovForm.WidgetState.CalAgendaSlideDir));
                    Check(Math.Abs(ovForm.WidgetState.CalTodayDurationMs - farDur) < 0.5 &&
                          Math.Abs(ovForm.WidgetState.CalAgendaSlideDurationMs - farDur) < 0.5,
                        string.Format("All three Calendar animations must share the exact same duration! sel={0:F1} today={1:F1} slide={2:F1}",
                            farDur, ovForm.WidgetState.CalTodayDurationMs, ovForm.WidgetState.CalAgendaSlideDurationMs));

                    // Simulate 55% of farDur elapsed -> all three smoothly mid-flight!
                    long midTicks = System.Diagnostics.Stopwatch.GetTimestamp() - (long)((farDur * 0.55 / 1000.0) * System.Diagnostics.Stopwatch.Frequency);
                    ovForm.WidgetState.CalSelStartTicks = midTicks;
                    ovForm.WidgetState.CalTodayStartTicks = midTicks;
                    ovForm.WidgetState.CalAgendaSlideStartTicks = midTicks;
                    Check(DesktopWidgetRenderer.StepWidgetAnimations(ovForm.WidgetState) &&
                          ovForm.WidgetState.CalSelAnimating && ovForm.WidgetState.CalTodayAnimating && ovForm.WidgetState.CalAgendaSlideAnimating &&
                          ovForm.WidgetState.CalSelAnimProgress > 0.40f && ovForm.WidgetState.CalSelAnimProgress < 0.75f &&
                          ovForm.WidgetState.CalTodayAlpha > 0.05f && ovForm.WidgetState.CalTodayAlpha < 0.95f &&
                          ovForm.WidgetState.CalAgendaSlideProgress > 0.40f && ovForm.WidgetState.CalAgendaSlideProgress < 0.75f,
                        "At 55% of far duration, day glide, Today fade-out, and agenda slide must ALL remain smoothly mid-flight.");
                    // Render mid-flight dual-pane slide & fading Today button cleanly AND verify "+ 待办" glides together with the agenda sheet!
                    Bitmap bmpMidSlide = new Bitmap(ovForm.Width, ovForm.Height, PixelFormat.Format32bppPArgb);
                    Bitmap bmpSettled = new Bitmap(ovForm.Width, ovForm.Height, PixelFormat.Format32bppPArgb);
                    try
                    {
                        using (var g = Graphics.FromImage(bmpMidSlide))
                            ovForm.DrawLayeredSurface(g);
                        var addHitMid = ovForm.WidgetState.HitRegions.First(h => h.Action == "cal_add_todo");

                        // Advance past farDur -> all three settle simultaneously!
                        long doneTicks = System.Diagnostics.Stopwatch.GetTimestamp() - (long)(((farDur + 50.0) / 1000.0) * System.Diagnostics.Stopwatch.Frequency);
                        ovForm.WidgetState.CalSelStartTicks = doneTicks;
                        ovForm.WidgetState.CalTodayStartTicks = doneTicks;
                        ovForm.WidgetState.CalAgendaSlideStartTicks = doneTicks;
                        DesktopWidgetRenderer.StepWidgetAnimations(ovForm.WidgetState);
                        Check(!ovForm.WidgetState.CalSelAnimating && !ovForm.WidgetState.CalTodayAnimating && !ovForm.WidgetState.CalAgendaSlideAnimating &&
                              ovForm.WidgetState.CalTodayAlpha <= 0.001f && ovForm.WidgetState.CalSelAnimProgress >= 0.99f,
                            "All three Calendar animations must settle cleanly together.");

                        using (var g = Graphics.FromImage(bmpSettled))
                            ovForm.DrawLayeredSurface(g);

                        int maxAddBtnDiff = 0;
                        Rectangle addR = addHitMid.Bounds;
                        for (int py = addR.Top + 2; py < addR.Bottom - 2; py++)
                        {
                            for (int px = addR.Left + 2; px < addR.Right - 2; px++)
                            {
                                Color c1 = bmpMidSlide.GetPixel(px, py);
                                Color c2 = bmpSettled.GetPixel(px, py);
                                int diff = Math.Max(Math.Max(Math.Abs(c1.R - c2.R), Math.Abs(c1.G - c2.G)),
                                                    Math.Max(Math.Abs(c1.B - c2.B), Math.Abs(c1.A - c2.A)));
                                if (diff > maxAddBtnDiff) maxAddBtnDiff = diff;
                            }
                        }
                        Check(maxAddBtnDiff > 10,
                            "'+ 待办' button must slide together with the unified agenda pane during transition! maxDiff=" + maxAddBtnDiff);
                    }
                    finally
                    {
                        bmpMidSlide.Dispose();
                        bmpSettled.Dispose();
                    }

                    // 6c. Month-switching directional slide (<, >, and cross-month '今天')
                    int baseYear = ovForm.WidgetState.CalendarYear;
                    int baseMonth = ovForm.WidgetState.CalendarMonth;
                    var nextMoHit = ovForm.WidgetState.HitRegions.First(h => h.Action == "cal_next");
                    DesktopWidgetRenderer.HandleClick(ovForm, ovMgr, ovForm.WidgetState,
                        new Point(nextMoHit.Bounds.Left + nextMoHit.Bounds.Width / 2, nextMoHit.Bounds.Top + nextMoHit.Bounds.Height / 2), false);
                    Check(ovForm.WidgetState.CalMonthSlideAnimating && ovForm.WidgetState.CalMonthSlideDir == 1 &&
                          ovForm.WidgetState.CalMonthPrevYear == baseYear && ovForm.WidgetState.CalMonthPrevMonth == baseMonth,
                        "Clicking '>' next month must start forward (+1) month slide animation preserving previous month.");
                    using (var bmp = new Bitmap(ovForm.Width, ovForm.Height, PixelFormat.Format32bppPArgb))
                    using (var g = Graphics.FromImage(bmp))
                        ovForm.DrawLayeredSurface(g);
                    Check(ovForm.WidgetState.CalTodayAnimating &&
                          Math.Abs(ovForm.WidgetState.CalTodayDurationMs - ovForm.WidgetState.CalMonthSlideDurationMs) < 0.5,
                        "Next-month slide and '今天' button fade-in must share the exact same duration.");

                    // Mid-flight month slide step & render
                    ovForm.WidgetState.CalMonthSlideStartTicks = System.Diagnostics.Stopwatch.GetTimestamp() - (long)(0.16 * System.Diagnostics.Stopwatch.Frequency);
                    Check(DesktopWidgetRenderer.StepWidgetAnimations(ovForm.WidgetState) && ovForm.WidgetState.CalMonthSlideAnimating &&
                          ovForm.WidgetState.CalMonthSlideProgress > 0.30f && ovForm.WidgetState.CalMonthSlideProgress < 0.75f,
                        "Month slide must smoothly interpolate mid-flight.");
                    using (var bmp = new Bitmap(ovForm.Width, ovForm.Height, PixelFormat.Format32bppPArgb))
                    using (var g = Graphics.FromImage(bmp))
                        ovForm.DrawLayeredSurface(g);

                    // Clicking '<' flips month slide direction to -1 (slides right, previous month enters from left) and fades '今天' back out
                    var prevMoHit = ovForm.WidgetState.HitRegions.First(h => h.Action == "cal_prev");
                    DesktopWidgetRenderer.HandleClick(ovForm, ovMgr, ovForm.WidgetState,
                        new Point(prevMoHit.Bounds.Left + prevMoHit.Bounds.Width / 2, prevMoHit.Bounds.Top + prevMoHit.Bounds.Height / 2), false);
                    using (var bmp = new Bitmap(ovForm.Width, ovForm.Height, PixelFormat.Format32bppPArgb))
                    using (var g = Graphics.FromImage(bmp))
                        ovForm.DrawLayeredSurface(g);
                    Check(ovForm.WidgetState.CalMonthSlideAnimating && ovForm.WidgetState.CalMonthSlideDir == -1 &&
                          ovForm.WidgetState.CalTodayAnimating && Math.Abs(ovForm.WidgetState.CalTodayTargetAlpha - 0f) < 0.01f,
                        "Clicking '<' back to Today's month must start backward (-1) month slide and fade '今天' back out.");
                    long settleMoTicks = System.Diagnostics.Stopwatch.GetTimestamp() - (long)(0.50 * System.Diagnostics.Stopwatch.Frequency);
                    ovForm.WidgetState.CalMonthSlideStartTicks = settleMoTicks;
                    ovForm.WidgetState.CalTodayStartTicks = settleMoTicks;
                    DesktopWidgetRenderer.StepWidgetAnimations(ovForm.WidgetState);
                    Check(!ovForm.WidgetState.CalMonthSlideAnimating && !ovForm.WidgetState.CalMonthHasPrev &&
                          !ovForm.WidgetState.CalTodayAnimating && ovForm.WidgetState.CalTodayAlpha <= 0.001f,
                        "Month slide and Today fade-out must settle cleanly back to Today.");

                    // Clicking a date in the OPPOSITE chronological direction flips CalAgendaSlideDir cleanly & fades '今天' back IN!
                    using (var bmp = new Bitmap(ovForm.Width, ovForm.Height, PixelFormat.Format32bppPArgb))
                    using (var g = Graphics.FromImage(bmp))
                        ovForm.DrawLayeredSurface(g);
                    var farDayHit = ovForm.WidgetState.HitRegions.First(h => h.Action == "cal_day" && h.TargetId == farSameMonth.ToString("yyyy-MM-dd"));
                    DesktopWidgetRenderer.HandleClick(ovForm, ovMgr, ovForm.WidgetState,
                        new Point(farDayHit.Bounds.Left + farDayHit.Bounds.Width / 2, farDayHit.Bounds.Top + farDayHit.Bounds.Height / 2), false);
                    using (var bmp = new Bitmap(ovForm.Width, ovForm.Height, PixelFormat.Format32bppPArgb))
                    using (var g = Graphics.FromImage(bmp))
                        ovForm.DrawLayeredSurface(g);
                    Check(ovForm.WidgetState.CalAgendaSlideAnimating && ovForm.WidgetState.CalAgendaSlideDir == -expectedReturnDir &&
                          ovForm.WidgetState.CalTodayAnimating && Math.Abs(ovForm.WidgetState.CalTodayTargetAlpha - 1f) < 0.01f &&
                          Math.Abs(ovForm.WidgetState.CalAgendaSlideDurationMs - ovForm.WidgetState.CalSelDurationMs) < 0.5,
                        "Clicking a date in the opposite chronological direction must reverse agenda slide direction and fade '今天' back in over the exact same duration.");

                    // 7. Translucent glass text legibility: WCAG-deepened ReadableAccent + Windows-style soft feathered glass halo
                    var lightGlass = FenceTheme.Resolve("liquid_clear");
                    var darkGlass = FenceTheme.Resolve("liquid_obsidian");
                    var opaqueCream = FenceTheme.Resolve("brutal_cream");
                    Check(DesktopWidgetRenderer.UsesGlassTextHalo(lightGlass) &&
                          DesktopWidgetRenderer.UsesGlassTextHalo(darkGlass) &&
                          !DesktopWidgetRenderer.UsesGlassTextHalo(opaqueCream),
                        "Soft adaptive text halo must activate on translucent glass themes and stay disabled on opaque solid themes.");

                    Func<Color, double> calcLum = c => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
                    Color deepAmber = DesktopWidgetRenderer.ReadableAccent(Color.FromArgb(234, 154, 28), lightGlass);
                    Color deepTeal = DesktopWidgetRenderer.ReadableAccent(Color.FromArgb(74, 166, 178), lightGlass);
                    Color keepBlue = DesktopWidgetRenderer.ReadableAccent(Color.FromArgb(0, 120, 212), lightGlass);
                    Color darkLiftAmber = DesktopWidgetRenderer.ReadableAccent(Color.FromArgb(234, 154, 28), darkGlass);
                    Check(calcLum(deepAmber) <= 105.0 && deepAmber.R > deepAmber.G && deepAmber.G > deepAmber.B,
                        string.Format("HighAmber on light glass must deepen to crisp readable burnt-amber (lum<=105)! Got {0} lum={1:F1}", deepAmber, calcLum(deepAmber)));
                    Check(calcLum(deepTeal) <= 105.0 && keepBlue == Color.FromArgb(255, 0, 120, 212) && calcLum(darkLiftAmber) >= 180.0,
                        string.Format("ReadableAccent must deepen bright teal on light glass, preserve deep blue, and lift on dark glass! teal={0}(lum={1:F1}) blue={2} darkAmber={3}",
                            deepTeal, calcLum(deepTeal), keepBlue, darkLiftAmber));

                    // Pixel verification: dark text over dark ocean band gets luminous frosted halo on LiquidGlass, zero halo on opaque BrutalCream
                    Color darkOceanBg = Color.FromArgb(255, 36, 52, 72);
                    double oceanLum = calcLum(darkOceanBg);
                    int glassBrightHaloPx = 0, opaqueBrightHaloPx = 0;
                    using (var fSample = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var sfSample = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    {
                        using (var bmpGlass = new Bitmap(96, 36, PixelFormat.Format32bppPArgb))
                        using (var gGlass = Graphics.FromImage(bmpGlass))
                        {
                            gGlass.Clear(darkOceanBg);
                            gGlass.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                            DesktopWidgetRenderer.DrawGlassText(gGlass, "2026年 12月", fSample, Color.FromArgb(255, 18, 22, 30), new RectangleF(0, 0, 96, 36), sfSample, lightGlass, 1f);
                            for (int py = 0; py < 36; py++)
                                for (int px = 0; px < 96; px++)
                                    if (calcLum(bmpGlass.GetPixel(px, py)) > oceanLum + 12.0) glassBrightHaloPx++;
                        }
                        using (var bmpOpaque = new Bitmap(96, 36, PixelFormat.Format32bppPArgb))
                        using (var gOpaque = Graphics.FromImage(bmpOpaque))
                        {
                            gOpaque.Clear(darkOceanBg);
                            gOpaque.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                            DesktopWidgetRenderer.DrawGlassText(gOpaque, "2026年 12月", fSample, Color.FromArgb(255, 18, 22, 30), new RectangleF(0, 0, 96, 36), sfSample, opaqueCream, 1f);
                            for (int py = 0; py < 36; py++)
                                for (int px = 0; px < 96; px++)
                                    if (calcLum(bmpOpaque.GetPixel(px, py)) > oceanLum + 12.0) opaqueBrightHaloPx++;
                        }
                        // White text on dark glass over bright sky band gets Windows-style soft dark shadow pixels
                        Color brightSkyBg = Color.FromArgb(255, 226, 232, 238);
                        double skyLum = calcLum(brightSkyBg);
                        int darkShadowPx = 0;
                        using (var bmpDarkGlass = new Bitmap(96, 36, PixelFormat.Format32bppPArgb))
                        using (var gDark = Graphics.FromImage(bmpDarkGlass))
                        {
                            gDark.Clear(brightSkyBg);
                            gDark.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                            DesktopWidgetRenderer.DrawGlassText(gDark, "2026年 12月", fSample, Color.White, new RectangleF(0, 0, 96, 36), sfSample, darkGlass, 1f);
                            for (int py = 0; py < 36; py++)
                                for (int px = 0; px < 96; px++)
                                    if (calcLum(bmpDarkGlass.GetPixel(px, py)) < skyLum - 18.0) darkShadowPx++;
                        }
                        Check(glassBrightHaloPx >= 40 && opaqueBrightHaloPx == 0 && darkShadowPx >= 40,
                            string.Format("Translucent glass text must emit soft adaptive contrast halo (light halo on dark bg, dark shadow on bright bg) while opaque themes emit zero halo! lightHaloPx={0} opaquePx={1} darkShadowPx={2}",
                                glassBrightHaloPx, opaqueBrightHaloPx, darkShadowPx));
                    }

                    // 7b. Weekend headers "日"/"六" contrast over matching dark-teal ocean wallpaper (exact regression from screenshot!)
                    var oceanTealTheme = FenceTheme.Resolve("liquid_clear", "#4AA6B2");
                    using (var bmpOceanCal = new Bitmap(480, 270, PixelFormat.Format32bppPArgb))
                    using (var gOcean = Graphics.FromImage(bmpOceanCal))
                    {
                        Color oceanBg = Color.FromArgb(255, 65, 97, 122);
                        gOcean.Clear(oceanBg);
                        gOcean.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                        gOcean.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                        var oceanCalCfg = new FenceConfig { Id = "ocean_cal", Title = "日历", CardKind = CardKinds.Calendar, ThemeId = "liquid_clear", AccentColorHex = "#4AA6B2", WidgetData = new WidgetCardData() };
                        var oceanState = new WidgetRuntimeState { CalendarYear = 2026, CalendarMonth = 12, SelectedDate = new DateTime(2026, 12, 6) };
                        Rectangle calBody = new Rectangle(12, 8, 456, 250);
                        DesktopWidgetRenderer.DrawWidgetBody(gOcean, oceanCalCfg, calBody, oceanTealTheme, 1f, oceanState, null, null);

                        // Sample col 0 ("日") and col 6 ("六") in the weekday header strip (split calArea width = round(456 * 0.515) = 235)
                        int calW = (int)Math.Round(calBody.Width * 0.515);
                        float wColW = calW / 7f;
                        int wTop = calBody.Y + 21 + 3; // navH(21) + 3
                        int wH = 17;
                        foreach (int wkCol in new[] { 0, 6 })
                        {
                            int rx0 = calBody.X + (int)Math.Floor(wkCol * wColW) + 1;
                            int rx1 = calBody.X + (int)Math.Ceiling((wkCol + 1) * wColW) - 1;
                            double minL = 999.0, maxL = -1.0;
                            for (int py = wTop; py < wTop + wH; py++)
                            {
                                for (int px = rx0; px < rx1; px++)
                                {
                                    double l = calcLum(bmpOceanCal.GetPixel(px, py));
                                    if (l < minL) minL = l;
                                    if (l > maxL) maxL = l;
                                }
                            }
                            Check(maxL >= 165.0 && (maxL - minL) >= 70.0,
                                string.Format("Weekend header col {0} ('日'/'六') over matching teal ocean MUST have crisp high contrast (frosted pill >=165 & delta>=70)! minLum={1:F1} maxLum={2:F1} delta={3:F1}",
                                    wkCol, minL, maxL, maxL - minL));
                        }
                    }
                }
            }

            // 5. BuildTodoDialog renders all 3 schedule modes cleanly in Light and Dark themes
            var dlgTheme = FenceTheme.Resolve("acrylic_light");
            TodoItemData[] samples = { null, singleTimed, deadlineOpen, deadlineFutureStart };
            foreach (bool isLight in new[] { true, false })
            {
                foreach (var sample in samples)
                {
                    using (var dlg = FluentWidgetDialogs.BuildTodoDialog(new Rectangle(0, 0, 412, 380), dlgTheme, 1f, sample, new DateTime(2026, 12, 10), null, null, null, isLight))
                    {
                        Check(dlg.Controls.Count >= 6,
                            "BuildTodoDialog must construct full 3-mode schedule UI cleanly for every schedule kind.");
                    }
                }
            }
        }

        private static void CheckLargeScreenScalingAndDisplaySwitchPerf()
        {
            // 1. Disciplined subtle desktop typography lift (NEVER bloated 1.5x browser zoom!) + responsive large-card layouts!
            float compactCalScale = DesktopWidgetRenderer.ComputeWidgetUiScale(new Rectangle(0, 0, 260, 220), 1f, CardKinds.Calendar);
            float laptopSplitCalScale = DesktopWidgetRenderer.ComputeWidgetUiScale(new Rectangle(0, 0, 460, 260), 1f, CardKinds.Calendar);
            float qhdCalScale = DesktopWidgetRenderer.ComputeWidgetUiScale(new Rectangle(0, 0, 940, 510), 1f, CardKinds.Calendar);
            float qhdTodoScale = DesktopWidgetRenderer.ComputeWidgetUiScale(new Rectangle(0, 0, 620, 420), 1f, CardKinds.Todo);
            Check(Math.Abs(compactCalScale - 1.0f) < 0.001f && Math.Abs(laptopSplitCalScale - 1.0f) < 0.001f,
                string.Format("Compact/laptop widget cards must remain 1.0x unchanged (got {0:F2}, {1:F2}).", compactCalScale, laptopSplitCalScale));
            Check(qhdCalScale >= 1.06f && qhdCalScale <= 1.15f,
                string.Format("QHD 940x510 Calendar must apply only a disciplined subtle typography lift 1.06-1.15x (got {0:F2}).", qhdCalScale));
            Check(qhdTodoScale >= 1.04f && qhdTodoScale <= 1.15f,
                string.Format("QHD 620x420 Todo must apply only a disciplined subtle typography lift 1.04-1.15x (got {0:F2}).", qhdTodoScale));

            var theme = FenceTheme.Resolve("acrylic_light");

            // 1a. Calendar Month Planner layout on QHD 940x510 (inline event chips inside cells + 58/42 split!)
            var calCfg = new FenceConfig { Id = "qhd_cal", Title = "日历", CardKind = CardKinds.Calendar, ThemeId = "acrylic_light", GlassOpacityPercent = 55 };
            string todayKey = DateTime.Today.ToString("yyyy-MM-dd");
            calCfg.EnsureWidgetData().CalendarNotes[todayKey] = "大屏评审";
            var store = new WidgetStoreData();
            store.TodoItems.Add(new TodoItemData { Id = "t1", Text = "阿尔派QA", ScheduleKind = TodoItemData.ScheduleKindSingleDay, StartDate = todayKey, Priority = 1 });
            store.TodoItems.Add(new TodoItemData { Id = "t2", Text = "发布v1.29", ScheduleKind = TodoItemData.ScheduleKindDeadline, DueDate = todayKey, Priority = 2 });
            var calSt = new WidgetRuntimeState();
            using (var bmp = new Bitmap(940, 510, PixelFormat.Format32bppPArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                DesktopWidgetRenderer.DrawWidgetBody(g, calCfg, new Rectangle(0, 0, 940, 510), theme, 1f, calSt, null, store);
            }
            Check(calSt.LastLayoutMode == "cal_planner",
                "QHD 940x510 Calendar must switch into full Month Planner mode ('cal_planner'), got: " + calSt.LastLayoutMode);
            Check(calSt.LastUiScale >= 1.06f && calSt.LastUiScale <= 1.15f, "QHD Calendar must keep refined desktop font scale.");
            Check(!calSt.CalendarAgendaRect.IsEmpty && calSt.CalendarAgendaRect.Left >= 500,
                "QHD 940x510 Calendar must allocate ~58% width to the Month Planner Grid and ~42% to Agenda.");
            Check(calSt.HitRegions.Count(h => h.Action == "cal_day") == 42,
                "QHD Calendar must register all 42 day hit cells cleanly.");

            // 1b. Todo responsive 2-column & 3-column task card grid on wide screens (vs 1-column list on compact)
            var todoCfg = new FenceConfig { Id = "qhd_todo", Title = "待办", CardKind = CardKinds.Todo, ThemeId = "acrylic_light", GlassOpacityPercent = 55 };
            for (int ti = 1; ti <= 6; ti++)
                todoCfg.EnsureWidgetData().TodoItems.Add(new TodoItemData { Id = "td" + ti, Text = "大屏任务 " + ti, Priority = ti % 3 });
            var todoSt2 = new WidgetRuntimeState();
            var todoSt3 = new WidgetRuntimeState();
            var todoSt1 = new WidgetRuntimeState();
            using (var b2 = new Bitmap(620, 420, PixelFormat.Format32bppPArgb))
            using (var g2 = Graphics.FromImage(b2))
                DesktopWidgetRenderer.DrawWidgetBody(g2, todoCfg, new Rectangle(0, 0, 620, 420), theme, 1f, todoSt2);
            using (var b3 = new Bitmap(840, 420, PixelFormat.Format32bppPArgb))
            using (var g3 = Graphics.FromImage(b3))
                DesktopWidgetRenderer.DrawWidgetBody(g3, todoCfg, new Rectangle(0, 0, 840, 420), theme, 1f, todoSt3);
            using (var b1 = new Bitmap(300, 320, PixelFormat.Format32bppPArgb))
            using (var g1 = Graphics.FromImage(b1))
                DesktopWidgetRenderer.DrawWidgetBody(g1, todoCfg, new Rectangle(0, 0, 300, 320), theme, 1f, todoSt1);
            Check(todoSt2.LastLayoutMode == "todo_grid_2" && todoSt3.LastLayoutMode == "todo_grid_3" && todoSt1.LastLayoutMode == "todo_list",
                string.Format("Todo must adapt 1->2->3 columns by card width (got {0}, {1}, {2}).", todoSt1.LastLayoutMode, todoSt2.LastLayoutMode, todoSt3.LastLayoutMode));
            var editHits2 = todoSt2.HitRegions.Where(h => h.Action == "todo_edit").ToList();
            Check(editHits2.Count == 6 && editHits2.Select(h => h.Bounds.X).Distinct().Count() == 2,
                "2-column Todo grid must place tasks across 2 distinct horizontal columns with live hit regions.");

            // 1c. Note automatic 2-column magazine flow when long text overflows on wide card (1-col when short)
            var noteCfg = new FenceConfig { Id = "qhd_note", Title = "便签", CardKind = CardKinds.Note, ThemeId = "acrylic_light", GlassOpacityPercent = 55 };
            noteCfg.EnsureWidgetData().NoteText = string.Join("\n", Enumerable.Range(1, 24).Select(i => "第" + i + "条大屏多栏便签记录内容示例"));
            var noteStLong = new WidgetRuntimeState();
            using (var bmp = new Bitmap(640, 360, PixelFormat.Format32bppPArgb))
            using (var g = Graphics.FromImage(bmp))
                DesktopWidgetRenderer.DrawWidgetBody(g, noteCfg, new Rectangle(0, 0, 640, 360), theme, 1f, noteStLong);
            Check(noteStLong.LastLayoutMode == "note_2col", "Wide overflowing Note card must flow into 2 editorial columns ('note_2col').");
            Check(noteStLong.NoteFontPx >= 13.0f && noteStLong.NoteFontPx <= 15.5f,
                string.Format("QHD Note font must stay crisp desktop scale 13-15.5px (got {0:F1}px).", noteStLong.NoteFontPx));
            noteCfg.WidgetData.NoteText = "简短便签";
            var noteStShort = new WidgetRuntimeState();
            using (var bmp = new Bitmap(640, 360, PixelFormat.Format32bppPArgb))
            using (var g = Graphics.FromImage(bmp))
                DesktopWidgetRenderer.DrawWidgetBody(g, noteCfg, new Rectangle(0, 0, 640, 360), theme, 1f, noteStShort);
            Check(noteStShort.LastLayoutMode == "note_1col", "Short Note must remain clean 1-column layout.");

            // 1d. Clock Wide Dual-Pane Studio (Live Clock + Pomodoro side-by-side simultaneously!)
            var clkCfg = new FenceConfig { Id = "qhd_clk", Title = "时钟", CardKind = CardKinds.Clock, ThemeId = "acrylic_light", GlassOpacityPercent = 55 };
            var clkStWide = new WidgetRuntimeState();
            var clkStCompact = new WidgetRuntimeState();
            using (var bw = new Bitmap(600, 300, PixelFormat.Format32bppPArgb))
            using (var gw = Graphics.FromImage(bw))
                DesktopWidgetRenderer.DrawWidgetBody(gw, clkCfg, new Rectangle(0, 0, 600, 300), theme, 1f, clkStWide);
            using (var bc = new Bitmap(300, 260, PixelFormat.Format32bppPArgb))
            using (var gc = Graphics.FromImage(bc))
                DesktopWidgetRenderer.DrawWidgetBody(gc, clkCfg, new Rectangle(0, 0, 300, 260), theme, 1f, clkStCompact);
            Check(clkStWide.LastLayoutMode == "clock_dual" && clkStCompact.LastLayoutMode == "clock_tabbed",
                string.Format("Clock must show dual Clock+Pomodoro studio on wide cards and tabbed switcher on compact (got {0}, {1}).", clkStWide.LastLayoutMode, clkStCompact.LastLayoutMode));
            Check(clkStWide.HitRegions.Any(h => h.Action == "pomo_toggle") && clkStWide.HitRegions.Any(h => h.Action == "pomo_reset"),
                "Dual-pane Clock studio must expose live Pomodoro controls simultaneously without tab switching.");

            // 1e. Countdown Wide Master-Detail Split (Left Spotlight Hero + Right Upcoming Multi-Card Grid)
            var cdCfg = new FenceConfig { Id = "qhd_cd", Title = "倒数日", CardKind = CardKinds.Countdown, ThemeId = "acrylic_light", GlassOpacityPercent = 55 };
            cdCfg.EnsureWidgetData().CountdownItems.Add(new CountdownItemData { Id = "c1", Title = "产品发布", TargetDate = DateTime.Today.AddDays(12).ToString("yyyy-MM-dd") });
            cdCfg.WidgetData.CountdownItems.Add(new CountdownItemData { Id = "c2", Title = "版本冻结", TargetDate = DateTime.Today.AddDays(5).ToString("yyyy-MM-dd") });
            cdCfg.WidgetData.CountdownItems.Add(new CountdownItemData { Id = "c3", Title = "季度复盘", TargetDate = DateTime.Today.AddDays(30).ToString("yyyy-MM-dd") });
            var cdStWide = new WidgetRuntimeState();
            var cdStCompact = new WidgetRuntimeState();
            using (var bw = new Bitmap(620, 340, PixelFormat.Format32bppPArgb))
            using (var gw = Graphics.FromImage(bw))
                DesktopWidgetRenderer.DrawWidgetBody(gw, cdCfg, new Rectangle(0, 0, 620, 340), theme, 1f, cdStWide);
            using (var bc = new Bitmap(280, 260, PixelFormat.Format32bppPArgb))
            using (var gc = Graphics.FromImage(bc))
                DesktopWidgetRenderer.DrawWidgetBody(gc, cdCfg, new Rectangle(0, 0, 280, 260), theme, 1f, cdStCompact);
            Check(cdStWide.LastLayoutMode == "cd_split" && cdStCompact.LastLayoutMode == "cd_stacked",
                string.Format("Countdown must switch to split master-detail on wide cards (got {0}, {1}).", cdStWide.LastLayoutMode, cdStCompact.LastLayoutMode));
            Check(cdStWide.HitRegions.Any(h => h.Action == "cd_edit") && cdStWide.HitRegions.Count(h => h.Action == "cd_promote") == 2,
                "Wide Countdown split must register both Spotlight Hero edit and right-pane promote hits.");

            // 1f. SysMon Wide 2-Column Asymmetric Bento with Radial Gauges
            var sysCfg = new FenceConfig { Id = "qhd_sys", Title = "系统", CardKind = CardKinds.SysMon, ThemeId = "acrylic_light", GlassOpacityPercent = 55 };
            var sysStWide = new WidgetRuntimeState();
            var sysStCompact = new WidgetRuntimeState();
            using (var bw = new Bitmap(620, 360, PixelFormat.Format32bppPArgb))
            using (var gw = Graphics.FromImage(bw))
                DesktopWidgetRenderer.DrawWidgetBody(gw, sysCfg, new Rectangle(0, 0, 620, 360), theme, 1f, sysStWide);
            using (var bc = new Bitmap(300, 260, PixelFormat.Format32bppPArgb))
            using (var gc = Graphics.FromImage(bc))
                DesktopWidgetRenderer.DrawWidgetBody(gc, sysCfg, new Rectangle(0, 0, 300, 260), theme, 1f, sysStCompact);
            Check(sysStWide.LastLayoutMode == "sysmon_wide_bento" && sysStCompact.LastLayoutMode == "sysmon_bento",
                string.Format("SysMon must switch to 2-column radial Bento on wide cards (got {0}, {1}).", sysStWide.LastLayoutMode, sysStCompact.LastLayoutMode));

            // 2. Header typography scaling: 1080p stays 1.0x, 2560x1440 @ 100% gets subtle disciplined lift (~1.08-1.13x)
            float fhdHdr = FenceChromeForm.ComputeHeaderTypographyScale(1f, new Rectangle(0, 0, 1920, 1040), new Rectangle(0, 0, 420, 280), false);
            float qhdFenceHdr = FenceChromeForm.ComputeHeaderTypographyScale(1f, new Rectangle(0, 0, 2560, 1392), new Rectangle(0, 0, 650, 480), false);
            float qhdWidgetHdr = FenceChromeForm.ComputeHeaderTypographyScale(1f, new Rectangle(0, 0, 2560, 1392), new Rectangle(0, 0, 950, 560), true);
            Check(Math.Abs(fhdHdr - 1.0f) < 0.001f, "1920x1080 header typography scale must stay 1.0x.");
            Check(qhdFenceHdr >= 1.06f && qhdFenceHdr <= 1.13f,
                string.Format("2560x1440 @ 100% fence header must receive subtle 1.06-1.13x lift (got {0:F2}).", qhdFenceHdr));
            Check(qhdWidgetHdr >= 1.08f && qhdWidgetHdr <= 1.14f,
                string.Format("2560x1440 large 950x560 widget header must stay refined at 1.08-1.14x (got {0:F2}).", qhdWidgetHdr));

            int qhdHh;
            var qhdMetrics = new DesktopGridMetrics { CellWidth = 75, CellHeight = 98, OriginX = 2, OriginY = 2 };
            FenceChromeForm.ComputeGridBounds(19, 7, 14, 7, qhdMetrics, 1f, new Rectangle(0, 0, 2560, 1392), out qhdHh, false, false);
            Check(qhdHh >= 38 && (13.5f * qhdWidgetHdr) <= qhdHh - 16f,
                string.Format("2560x1440 scaled header title ({0:F1}px) must sit comfortably inside header bar ({1}px).", 13.5f * qhdWidgetHdr, qhdHh));

            // 3. Parallel hoisted RenderCardSlice fast-path on QHD 950x560 Win11Acrylic card (must be fast & pixel-valid!)
            using (var wp = new Bitmap(1280, 720, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(wp))
                using (var br = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, 1280, 720), Color.FromArgb(255, 42, 118, 178), Color.FromArgb(255, 224, 172, 120), 35f))
                    g.FillRectangle(br, 0, 0, 1280, 720);
                var surf = LiquidGlassOpticalEngine.BuildSurfaceFromBitmap(wp, new Rectangle(0, 0, 2560, 1440));
                Check(surf != null, "QHD optical surface must build cleanly.");
                // Warm JIT once, then measure 1:1 950x560 Win11Acrylic render
                using (var warm = LiquidGlassOpticalEngine.RenderCardSlice(surf, new Rectangle(1500, 720, 950, 560), new Rectangle(0, 48, 950, 512), 14, theme, 55, 1f, false, false, 1, false))
                {
                    Check(warm != null && warm.Width == 950 && warm.Height == 512, "Fast-path RenderCardSlice must produce exact 1:1 dimensions.");
                }
                var sw = System.Diagnostics.Stopwatch.StartNew();
                using (var slice = LiquidGlassOpticalEngine.RenderCardSlice(surf, new Rectangle(1500, 720, 950, 560), new Rectangle(0, 48, 950, 512), 14, theme, 55, 1f, false, false, 1, false))
                {
                    sw.Stop();
                    Check(slice != null, "Measured fast-path slice must succeed.");
                    Color midPx = slice.GetPixel(475, 256);
                    Check(midPx.A > 100 && (midPx.R + midPx.G + midPx.B) > 60,
                        string.Format("Fast-path Win11Acrylic slice must produce valid luminous premultiplied pixels (got ARGB={0},{1},{2},{3}).", midPx.A, midPx.R, midPx.G, midPx.B));
                    Check(sw.ElapsedMilliseconds < 120,
                        string.Format("Parallel hoisted 950x560 Win11Acrylic 1:1 render must complete rapidly (<120ms, got {0}ms).", sw.ElapsedMilliseconds));
                }
            }

            // 4. Zero-FullScan GetCachedOrCurrentGridMetrics & RefreshSnapshotPositionsInPlace
            using (var host = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, Bounds = new Rectangle(0, 0, 400, 300) })
            using (var dv = new Panel { Bounds = new Rectangle(0, 0, 400, 300) })
            using (var lv = new ListView { Bounds = new Rectangle(0, 0, 400, 300), View = View.LargeIcon })
            {
                dv.Controls.Add(lv);
                host.Controls.Add(dv);
                lv.Items.Add(new ListViewItem("A") { Position = new Point(10, 10) });
                lv.Items.Add(new ListViewItem("B") { Position = new Point(90, 10) });
                host.Show();
                Application.DoEvents();

                var ctrl = new DesktopIconController();
                Check(ctrl.BindHandles(host.Handle, dv.Handle, lv.Handle), "Mock desktop hierarchy must bind cleanly.");
                Point initPos0 = lv.Items[0].Position;
                Point initPos1 = lv.Items[1].Position;
                var snap = new List<DesktopIconInfo>
                {
                    new DesktopIconInfo { Index = 0, Identity = "idA", ClientPosition = initPos0, ScreenBounds = new Rectangle(initPos0.X, initPos0.Y, 70, 90) },
                    new DesktopIconInfo { Index = 1, Identity = "idB", ClientPosition = initPos1, ScreenBounds = new Rectangle(initPos1.X, initPos1.Y, 70, 90) }
                };
                lv.Items[0].Position = new Point(170, 110);
                Application.DoEvents();
                Point movedPos0 = lv.Items[0].Position;
                int scansBefore = ctrl.FullScanCount;
                Check(ctrl.RefreshSnapshotPositionsInPlace(snap), "RefreshSnapshotPositionsInPlace must succeed when item count matches.");
                Check(ctrl.FullScanCount == scansBefore, "RefreshSnapshotPositionsInPlace must perform ZERO full GetAllIcons scans.");
                Check(snap[0].ClientPosition == movedPos0 && snap[0].ScreenBounds.X == movedPos0.X && snap[0].ScreenBounds.Y == movedPos0.Y,
                    "RefreshSnapshotPositionsInPlace must update both ClientPosition and ScreenBounds in-place.");

                var mgr = (FenceManager)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(FenceManager));
                typeof(FenceManager).GetField("_controller", Instance).SetValue(mgr, ctrl);
                typeof(FenceManager).GetField("_lastGridMetrics", Instance).SetValue(mgr, qhdMetrics);
                var cached = mgr.GetCachedOrCurrentGridMetrics();
                Check(cached.CellWidth == 75 && cached.CellHeight == 98 && ctrl.FullScanCount == scansBefore,
                    "GetCachedOrCurrentGridMetrics must return cached metrics with ZERO GetAllIcons() scans.");
            }
        }

        private static void CheckResizeSyncAndSmoothness()
        {
            // Regression gate for v1.29.1:
            // 1. FenceBackdropForm MUST ALWAYS flush RDW_UPDATENOW even during active resize animation
            //    (omitting RDW_UPDATENOW starves WM_PAINT behind WM_MOUSEMOVE/WM_TIMER and visibly desyncs border & background!).
            // 2. Growing FenceBackdropForm across 12 consecutive animated resize frames must reuse pooled DIB capacity
            //    (exactSize: !isAnimating -> <= 3 reallocs instead of 12!).
            // 3. Pure solid opaque pigment fast-path (brutal_cream @ 100%) must match exact cream pixels, RGB(0,0,0) corners,
            //    and LWA bAlpha==254 with zero optical Bitmap churn.
            // 4. Two-phase PrepareVisuals + CommitVisuals and 60Hz Progman/widget resize frame pacing must hold.
            var brutalCream = FenceTheme.Resolve("brutal_cream");
            var paperCream = FenceTheme.Resolve("paper_warm");
            var liquidClear = FenceTheme.Resolve("liquid_clear");
            var acrylicLight = FenceTheme.Resolve("acrylic_light");
            Check(LiquidGlassOpticalEngine.IsPureSolidOpaquePigment(brutalCream, 100) &&
                  LiquidGlassOpticalEngine.IsPureSolidOpaquePigment(paperCream, 100) &&
                  !LiquidGlassOpticalEngine.IsPureSolidOpaquePigment(brutalCream, 80) &&
                  !LiquidGlassOpticalEngine.IsPureSolidOpaquePigment(liquidClear, 100) &&
                  !LiquidGlassOpticalEngine.IsPureSolidOpaquePigment(acrylicLight, 100),
                "IsPureSolidOpaquePigment must match ONLY NeoBrutalism/WarmPaper at 100% opacity.");

            using (var mockParent = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, Bounds = new Rectangle(0, 0, 1000, 700) })
            using (var mockDefView = new Panel { Bounds = new Rectangle(0, 0, 1000, 700) })
            using (var bd = new FenceBackdropForm())
            {
                mockParent.Controls.Add(mockDefView);
                mockParent.Show();
                Application.DoEvents();
                bd.AttachToInterlayer(mockParent.Handle, mockDefView.Handle, mockParent.Handle);

                // Simulate 12 consecutive animated expand frames (width growing 500 -> 632px by +12px/frame)
                int redrawBefore = bd.SyncRedrawCount;
                for (int i = 0; i < 12; i++)
                {
                    int w = 500 + i * 12;
                    Rectangle cardR = new Rectangle(40, 40, w, 420);
                    Rectangle bodyR = new Rectangle(41, 78, w - 5, 378);
                    bd.PrepareVisuals(cardR, bodyR, brutalCream, 100, 7, 1.0f, true, null);
                    bd.CommitVisuals();
                    Check((bd.LastRedrawFlags & NativeMethods.RDW_UPDATENOW) != 0,
                        "Animated resize CommitVisuals MUST flush synchronously with RDW_UPDATENOW so inner background never lags behind border lines!");
                    Check(bd.VisibleScreenBodyRect == bodyR,
                        "Two-phase PrepareVisuals+CommitVisuals must match exact animated body rect.");
                }
                Check(bd.SyncRedrawCount - redrawBefore == 12,
                    "Every animated resize frame must synchronously flush backdrop pixels.");
                Check(bd.PaintDibReallocCount <= 3,
                    string.Format("Growing backdrop across 12 animated frames must reuse pooled DIB capacity (<=3 reallocs, got {0}).", bd.PaintDibReallocCount));
                Check(bd.LastLayeredAlpha == 254,
                    "brutal_cream pure-pigment backdrop must keep LWA bAlpha == 254 on Win11 Progman.");
                Color centerPx = bd.SamplePaintDibPixel(200, 150);
                Color cornerPx = bd.SamplePaintDibPixel(0, 377);
                Check(centerPx.R >= 250 && centerPx.G >= 246 && centerPx.B >= 235 &&
                      cornerPx.R == 0 && cornerPx.G == 0 && cornerPx.B == 0,
                    string.Format("Pure-pigment animated backdrop must paint exact cream interior + RGB(0,0,0) rounded corner (center={0}, corner={1}).", centerPx, cornerPx));

                // Final settled frame must still flush RDW_UPDATENOW cleanly
                Rectangle finalCard = new Rectangle(40, 40, 640, 420);
                Rectangle finalBody = new Rectangle(41, 78, 635, 378);
                bd.SyncVisuals(finalCard, finalBody, brutalCream, 100, 7, 1.0f, false, null);
                Check((bd.LastRedrawFlags & NativeMethods.RDW_UPDATENOW) != 0 && bd.PaintDibWidth == 635 && bd.PaintDibHeight == 378,
                    "Settled final frame must flush synchronously at exact final dimensions.");
            }

            // 4. Verify adaptive 60Hz vs 120Hz frame pacing for Progman backdrop resize vs in-process drag
            var mgr = (FenceManager)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(FenceManager));
            typeof(FenceManager).GetProperty("Config").SetValue(mgr, new AppConfig(), null);
            var iconCfg = new FenceConfig { Id = "pace_icon", Title = "工具", CardKind = CardKinds.Icons, OuterCol = 1, OuterRow = 1, OuterCols = 6, OuterRows = 5, ThemeId = "brutal_cream", GlassOpacityPercent = 100 };
            var calCfg = new FenceConfig { Id = "pace_cal", Title = "日历", CardKind = CardKinds.Calendar, OuterCol = 8, OuterRow = 1, OuterCols = 10, OuterRows = 6, ThemeId = "brutal_cream", GlassOpacityPercent = 100 };
            using (var iconChrome = new FenceChromeForm(mgr, iconCfg))
            using (var calChrome = new FenceChromeForm(mgr, calCfg))
            {
                Check(iconChrome.GetMinAnimFrameIntervalMs() >= 14.0,
                    "Icon fence moving Progman WS_CHILD backdrop must pace to ~60Hz (>=14ms) to avoid Explorer IPC flooding.");
                typeof(FenceChromeForm).GetField("_oldSlotMaskActive", Instance).SetValue(iconChrome, true);
                Check(iconChrome.GetMinAnimFrameIntervalMs() <= 8.0,
                    "In-process icon fence drag (OldSlotMask active, zero Progman SWP) must stay at high-refresh 120Hz pacing.");
                typeof(FenceChromeForm).GetField("_oldSlotMaskActive", Instance).SetValue(iconChrome, false);
                typeof(FenceChromeForm).GetField("_backdropCoreScreenRect", Instance).SetValue(iconChrome, new Rectangle(10, 40, 200, 200));
                Check(iconChrome.GetMinAnimFrameIntervalMs() <= 8.0,
                    "Wing-on-Chrome adaptive animation (zero Progman SWP) must stay at high-refresh 120Hz pacing.");

                Check(calChrome.GetMinAnimFrameIntervalMs() <= 8.0,
                    "Widget card drag (cached body, zero Progman SWP) must stay at high-refresh 120Hz pacing.");
                typeof(FenceChromeForm).GetField("_releasePending", Instance).SetValue(calChrome, true);
                Check(calChrome.GetMinAnimFrameIntervalMs() >= 14.0,
                    "Active widget card resize (full responsive re-layout) must pace to ~60Hz (>=14ms).");
                typeof(FenceChromeForm).GetField("_releasePending", Instance).SetValue(calChrome, false);
            }

            // 5. Drag overlap Z-order & anti-bleed-through regression gate (v1.29.2):
            //    Dragging a Widget Card (e.g. Calendar) or Empty Icon Fence that started BELOW a stationary
            //    sibling Icon Fence MUST immediately lift the dragged card strictly ABOVE all sibling chromes
            //    (and render empty icon fence body opaquely on Chrome) so sibling borders/headers NEVER slice through!
            using (var mockOwner = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(40, 40, 600, 400) })
            using (var mockDef = new Panel { Bounds = new Rectangle(0, 0, 600, 400) })
            using (var mockLv = new ListView { Bounds = new Rectangle(0, 0, 600, 400), View = View.LargeIcon })
            {
                mockDef.Controls.Add(mockLv);
                mockOwner.Controls.Add(mockDef);
                mockOwner.Show();
                Application.DoEvents();
                var zMgr = (FenceManager)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(FenceManager));
                var zAppCfg = new AppConfig();
                typeof(FenceManager).GetProperty("Config").SetValue(zMgr, zAppCfg, null);
                var zCtrl = new DesktopIconController();
                zCtrl.BindHandles(mockOwner.Handle, mockDef.Handle, mockLv.Handle);
                typeof(FenceManager).GetField("_controller", Instance).SetValue(zMgr, zCtrl);
                typeof(FenceManager).GetField("_sessionClock", Instance).SetValue(zMgr, System.Diagnostics.Stopwatch.StartNew());
                typeof(FenceManager).GetField("_winDDiagLines", Instance).SetValue(zMgr, new List<string>());
                typeof(FenceManager).GetField("_winDDiagLock", Instance).SetValue(zMgr, new object());
                typeof(FenceManager).GetField("_winDDiagUntilMs", Instance).SetValue(zMgr, -1.0);
                typeof(FenceManager).GetField("_attachedGeneration", Instance).SetValue(zMgr, zCtrl.HostGeneration);
                typeof(FenceManager).GetField("_lastDesktopVisible", Instance).SetValue(zMgr, true);
                typeof(FenceManager).GetField("_interlayerParent", Instance).SetValue(zMgr, mockOwner.Handle);
                typeof(FenceManager).GetField("_interlayerInsertAfter", Instance).SetValue(zMgr, mockDef.Handle);
                typeof(FenceManager).GetField("_lastGridMetrics", Instance).SetValue(zMgr, new DesktopGridMetrics { OriginX = 40, OriginY = 40, CellWidth = 75, CellHeight = 98 });
                var zForms = new Dictionary<string, FenceChromeForm>(StringComparer.Ordinal);
                typeof(FenceManager).GetField("_forms", Instance).SetValue(zMgr, zForms);

                var aiCfg = new FenceConfig { Id = "z_ai", Title = "AI开发项目", CardKind = CardKinds.Icons, OuterCol = 1, OuterRow = 1, OuterCols = 5, OuterRows = 4, ThemeId = "brutal_cream", GlassOpacityPercent = 100 };
                var widCfg = new FenceConfig { Id = "z_cal", Title = "日历", CardKind = CardKinds.Calendar, OuterCol = 4, OuterRow = 1, OuterCols = 6, OuterRows = 4, ThemeId = "brutal_cream", GlassOpacityPercent = 100 };
                var empCfg = new FenceConfig { Id = "z_emp", Title = "空分区", CardKind = CardKinds.Icons, OuterCol = 2, OuterRow = 2, OuterCols = 4, OuterRows = 3, ThemeId = "brutal_cream", GlassOpacityPercent = 100 };
                zAppCfg.Fences.Add(aiCfg);
                zAppCfg.Fences.Add(widCfg);
                zAppCfg.Fences.Add(empCfg);

                using (var aiForm = new FenceChromeForm(zMgr, aiCfg))
                using (var calForm = new FenceChromeForm(zMgr, widCfg))
                using (var empForm = new FenceChromeForm(zMgr, empCfg))
                {
                    zForms[aiCfg.Id] = aiForm;
                    zForms[widCfg.Id] = calForm;
                    zForms[empCfg.Id] = empForm;
                    aiForm.Bounds = new Rectangle(60, 60, 260, 220);
                    calForm.Bounds = new Rectangle(180, 60, 320, 220);
                    empForm.Bounds = new Rectangle(120, 100, 220, 180);
                    aiForm.Show();
                    calForm.Show();
                    empForm.Show();
                    Application.DoEvents();

                    // Force initial Z-order where stationary aiForm sits strictly ABOVE calForm and empForm
                    aiForm.SetApplyingZOrderAnchor(true);
                    calForm.SetApplyingZOrderAnchor(true);
                    empForm.SetApplyingZOrderAnchor(true);
                    try
                    {
                        const uint zSwp = NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER;
                        NativeMethods.SetWindowPos(aiForm.Handle, NativeMethods.HWND_TOP, 0, 0, 0, 0, zSwp);
                        NativeMethods.SetWindowPos(calForm.Handle, aiForm.Handle, 0, 0, 0, 0, zSwp);
                        NativeMethods.SetWindowPos(empForm.Handle, calForm.Handle, 0, 0, 0, 0, zSwp);
                    }
                    finally
                    {
                        aiForm.SetApplyingZOrderAnchor(false);
                        calForm.SetApplyingZOrderAnchor(false);
                        empForm.SetApplyingZOrderAnchor(false);
                    }
                    Check(FenceManager.IsWindowAbove(aiForm.Handle, calForm.Handle),
                        "Test precondition: stationary aiForm must start above calForm.");

                    var mEnterDrag = typeof(FenceChromeForm).GetMethod("EnterRigidDragSurface", Instance);
                    var mExitDrag = typeof(FenceChromeForm).GetMethod("ExitRigidDragSurface", Instance);
                    var fIsDragging = typeof(FenceChromeForm).GetField("_isDragging", Instance);
                    var fChromeDrawsBody = typeof(FenceChromeForm).GetField("_dragChromeDrawsBody", Instance);

                    // 5a. Dragging Calendar widget card must immediately lift it strictly ABOVE aiForm and empForm!
                    fIsDragging.SetValue(calForm, true);
                    mEnterDrag.Invoke(calForm, null);
                    Check(FenceManager.IsWindowAbove(calForm.Handle, aiForm.Handle) &&
                          FenceManager.IsWindowAbove(calForm.Handle, empForm.Handle),
                        "Dragged widget card (Calendar) MUST sit strictly ABOVE stationary sibling icon fences so borders never slice through!");
                    Check(zMgr.GetDesktopChromeInsertAfter(aiForm.Handle) == calForm.Handle,
                        "GetDesktopChromeInsertAfter must anchor siblings strictly below an actively dragged widget card.");
                    aiForm.SendToDesktopBottom();
                    Check(FenceManager.IsWindowAbove(calForm.Handle, aiForm.Handle),
                        "Sibling re-anchoring during widget drag must NEVER lift sibling above dragged widget card.");
                    fIsDragging.SetValue(calForm, false);
                    mExitDrag.Invoke(calForm, null);

                    // 5b. Dragging an empty icon fence must lift it ABOVE all siblings AND paint its solid body on Chrome!
                    fIsDragging.SetValue(empForm, true);
                    mEnterDrag.Invoke(empForm, null);
                    Check(FenceManager.IsWindowAbove(empForm.Handle, aiForm.Handle) &&
                          FenceManager.IsWindowAbove(empForm.Handle, calForm.Handle),
                        "Dragged empty icon fence MUST sit strictly ABOVE all sibling cards.");
                    Check((bool)fChromeDrawsBody.GetValue(empForm),
                        "Dragged empty icon fence must enable _dragChromeDrawsBody so its solid/glass body covers overlapped cards cleanly.");
                    using (var dragBmp = new Bitmap(220, 180, PixelFormat.Format32bppPArgb))
                    using (var dg = Graphics.FromImage(dragBmp))
                    {
                        empForm.DrawLayeredSurface(dg, new Rectangle(120, 100, 220, 180), false);
                        Color bodyPx = dragBmp.GetPixel(110, 110);
                        Check(bodyPx.A == 255 && bodyPx.R >= 250 && bodyPx.G >= 246 && bodyPx.B >= 235,
                            string.Format("Dragged empty brutal_cream@100% fence must render 100% opaque cream body on Chrome (got {0}).", bodyPx));
                    }
                    fIsDragging.SetValue(empForm, false);
                    mExitDrag.Invoke(empForm, null);
                    Check(!(bool)fChromeDrawsBody.GetValue(empForm),
                        "ExitRigidDragSurface must clear _dragChromeDrawsBody cleanly.");
                }
            }
        }

        internal static void Run(string dir)
        {
            CheckPersistenceAndBackwardCompat(dir);
            CheckRenderingAndInteractions();
            CheckTodoSchedulesAndCalendarIntegration(dir);
            CheckUnifiedStoreTransitionsAndResponsiveFixes(dir);
            CheckNoteZOrderMenuDismissConfirmAndAnimations(dir);
            CheckPerformanceAndBackdropStability();
            CheckCalendarV123Enhancements();
            CheckCalendarTwoTodoKindsAndHeaderLayout(dir);
            CheckInlineTextPopupGeometryAndStyle();
            CheckLiquidGlassPhysicsAndReadability();
            CheckMinSizeProtectionAndCompactLayouts(dir);
            CheckAccentOpacityWinDAndInsertion(dir);
            CheckNativeDesktopIsolationAndDisplayProfile(dir);
            CheckWallpaperAutoSyncAndAtomicRefresh(dir);
            CheckSettingsWindowAndStreamlinedTray(dir);
            CheckLargeScreenScalingAndDisplaySwitchPerf();
            CheckResizeSyncAndSmoothness();
        }
    }
}
