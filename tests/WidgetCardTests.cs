using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Windows.Forms;

namespace DeskFences
{
    internal static class WidgetCardTests
    {
        private const BindingFlags Instance = BindingFlags.NonPublic | BindingFlags.Instance;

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
                var nextHit = calForm.WidgetState.HitRegions.First(h => h.Action == "cal_next");
                Point nextPt = new Point(nextHit.Bounds.Left + nextHit.Bounds.Width / 2, nextHit.Bounds.Top + nextHit.Bounds.Height / 2);
                Check(DesktopWidgetRenderer.HandleClick(calForm, mgr, calForm.WidgetState, nextPt, false), "Clicking calendar next month must be handled.");
                DateTime expectedNext = new DateTime(origYear, origMonth, 1).AddMonths(1);
                Check(calForm.WidgetState.CalendarYear == expectedNext.Year && calForm.WidgetState.CalendarMonth == expectedNext.Month,
                    "Calendar next button must advance month.");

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
                        if (cfgFile.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) && File.Exists(cfgFile))
                            File.Delete(cfgFile);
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

        internal static void Run(string dir)
        {
            CheckPersistenceAndBackwardCompat(dir);
            CheckRenderingAndInteractions();
            CheckInlineTextPopupGeometryAndStyle();
            CheckNativeDesktopIsolationAndDisplayProfile(dir);
        }
    }
}
