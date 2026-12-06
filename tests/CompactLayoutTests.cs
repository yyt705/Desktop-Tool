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
    internal static class CompactLayoutTests
    {
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static DesktopIconInfo MakeIcon(string id, int col, int row, int cell = 100, bool selected = false)
        {
            return new DesktopIconInfo
            {
                Identity = id,
                Name = id,
                ClientPosition = new Point(col * cell, row * cell),
                ScreenBounds = new Rectangle(col * cell, row * cell, cell - 16, cell - 10),
                IconBounds = new Rectangle(col * cell + 16, row * cell + 4, 48, 48),
                Selected = selected
            };
        }

        private static void CheckConfigAndSettingsToggle(string dir)
        {
            var defCfg = new AppConfig();
            Check(!defCfg.CompactFenceIcons, "CompactFenceIcons must default to false to preserve existing free-grid layouts.");

            string path = Path.Combine(dir, "compact_cfg.json");
            defCfg.CompactFenceIcons = true;
            defCfg.Save(path);
            var loaded = AppConfig.Load(path);
            Check(loaded != null && loaded.CompactFenceIcons, "CompactFenceIcons=true must survive JSON Save/Load round-trip.");

            string legacyPath = Path.Combine(dir, "compact_legacy.json");
            File.WriteAllText(legacyPath, "{\"Fences\":[],\"Locked\":false}");
            var legacyLoaded = AppConfig.Load(legacyPath);
            Check(legacyLoaded != null && !legacyLoaded.CompactFenceIcons, "Legacy config without CompactFenceIcons must default to false.");

            // SettingsForm Tab 0 toggle click wiring
            var cfg = new AppConfig { CompactFenceIcons = false };
            var mgr = (FenceManager)FormatterServices.GetUninitializedObject(typeof(FenceManager));
            typeof(FenceManager).GetField("<Config>k__BackingField", Instance).SetValue(mgr, cfg);
            typeof(FenceManager).GetField("_exiting", Instance).SetValue(mgr, true);

            using (var form = new SettingsForm(mgr, 0))
            {
                using (var bmp = new Bitmap(920, 668, PixelFormat.Format32bppArgb))
                    form.RenderToBitmap(bmp);
                Check(form.SimulateClickById("tgl_compact"), "SettingsForm General tab must register interactive tgl_compact hit region.");
                Check(mgr.CompactFenceIcons && cfg.CompactFenceIcons, "Clicking tgl_compact must turn CompactFenceIcons ON.");
                using (var bmp = new Bitmap(920, 668, PixelFormat.Format32bppArgb))
                    form.RenderToBitmap(bmp);
                Check(form.SimulateClickById("tgl_compact"), "Clicking tgl_compact again must work cleanly.");
                Check(!mgr.CompactFenceIcons && !cfg.CompactFenceIcons, "Clicking tgl_compact a second time must turn CompactFenceIcons OFF.");
            }
        }

        private static void CheckCompactGroupPlannerUnitCases()
        {
            var m = new DesktopGridMetrics { OriginX = 0, OriginY = 0, CellWidth = 100, CellHeight = 100 };
            // Inner 4x2: cols 1..4, rows 1..2 (slots 0..7)
            var fence = new FenceConfig
            {
                Id = "f-compact",
                CardKind = CardKinds.Icons,
                OuterCol = 0,
                OuterRow = 0,
                OuterCols = 6,
                OuterRows = 4
            };

            // 1. Non-contiguous multi-icon forward reorder: [A@0, B@1, C@2, D@3, E@4, F@5]
            //    Drag [A, C] to seam between E(col1,row2) and F(col2,row2) -> [B, D, E, A, C, F]
            var icons6 = new List<DesktopIconInfo>
            {
                MakeIcon("A", 1, 1, 100, true),
                MakeIcon("B", 2, 1),
                MakeIcon("C", 3, 1, 100, true),
                MakeIcon("D", 4, 1),
                MakeIcon("E", 1, 2),
                MakeIcon("F", 2, 2)
            };
            var origins6 = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase)
            {
                { "A", new Point(1, 1) },
                { "C", new Point(3, 1) }
            };
            Point betweenEF = new Point(195, 245); // right half of E(1,2)
            var planFwd = FenceManager.TryComputeCompactGroupInsertion(fence, new[] { "C", "A" }, betweenEF, icons6, m, origins6, "C");
            Check(planFwd != null && planFwd.IsCompactPlan && planFwd.HasOrderOrSlotChange,
                "Non-contiguous multi-icon forward drag must produce a valid compact insertion plan.");
            Check(planFwd.FinalOrderedMemberIds.SequenceEqual(new[] { "B", "D", "E", "A", "C", "F" }),
                "Dragged [A, C] dropped between E and F must land contiguously in pre-drag reading order: [B,D,E,A,C,F], got " +
                string.Join(",", planFwd.FinalOrderedMemberIds));
            Check(planFwd.MovedCells["B"] == new Point(1, 1) &&
                  planFwd.MovedCells["D"] == new Point(2, 1) &&
                  planFwd.MovedCells["E"] == new Point(3, 1) &&
                  planFwd.MovedCells["A"] == new Point(4, 1) &&
                  planFwd.MovedCells["C"] == new Point(1, 2),
                "Multi-icon compact reorder must map every moved icon to exact contiguous row-major cells.");

            // 2. Contiguous multi-icon backward reorder: drag [D, E] between A and B -> [A, D, E, B, C, F]
            var originsDE = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase)
            {
                { "D", new Point(4, 1) },
                { "E", new Point(1, 2) }
            };
            Point betweenAB = new Point(205, 145); // left half of B(2,1)
            var planBack = FenceManager.TryComputeCompactGroupInsertion(fence, new[] { "E", "D" }, betweenAB, icons6, m, originsDE, "E");
            Check(planBack != null && planBack.FinalOrderedMemberIds.SequenceEqual(new[] { "A", "D", "E", "B", "C", "F" }),
                "Backward multi-icon drag [D, E] between A and B must produce [A,D,E,B,C,F], got " +
                (planBack == null ? "null" : string.Join(",", planBack.FinalOrderedMemberIds)));

            // 3. 100% FULL fence multi-icon reorder: 4x1 fence [A, B, C, D], drag [A, C] to right half of D -> [B, D, A, C]
            var fullFence = new FenceConfig { Id = "f-full", CardKind = CardKinds.Icons, OuterCol = 0, OuterRow = 0, OuterCols = 6, OuterRows = 3 };
            var icons4 = new List<DesktopIconInfo>
            {
                MakeIcon("A", 1, 1, 100, true),
                MakeIcon("B", 2, 1),
                MakeIcon("C", 3, 1, 100, true),
                MakeIcon("D", 4, 1)
            };
            Point rightOfD = new Point(480, 145);
            var planFull = FenceManager.TryComputeCompactGroupInsertion(fullFence, new[] { "A", "C" }, rightOfD, icons4, m, origins6, "A");
            Check(planFull != null && planFull.IsFullFence &&
                  planFull.FinalOrderedMemberIds.SequenceEqual(new[] { "B", "D", "A", "C" }),
                "100% full fence multi-icon drag [A,C] to right of D must produce [B,D,A,C].");

            // 4. Drop onto empty area past last icon inside compact fence appends at end and places seam right after last icon
            var icons3 = new List<DesktopIconInfo> { MakeIcon("A", 1, 1, 100, true), MakeIcon("B", 2, 1), MakeIcon("C", 3, 1) };
            var planAppend = FenceManager.TryComputeCompactGroupInsertion(
                fence, new[] { "A" }, new Point(350, 250), icons3, m,
                new Dictionary<string, Point> { { "A", new Point(1, 1) } }, "A");
            Check(planAppend != null &&
                  planAppend.FinalOrderedMemberIds.SequenceEqual(new[] { "B", "C", "A" }) &&
                  planAppend.VisualSeamCol == 4 && planAppend.VisualSeamRow == 1,
                "Dropping onto empty bottom-right space of compact fence must append at end and show seam right after C.");

            // 5. Multi-icon drop into EMPTY compact fence packs top-left in pre-drag reading order
            var loose3 = new List<DesktopIconInfo>
            {
                MakeIcon("Z", 8, 3, 100, true),
                MakeIcon("X", 8, 1, 100, true),
                MakeIcon("Y", 10, 1, 100, true)
            };
            var originsLoose = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase)
            {
                { "X", new Point(8, 1) },
                { "Y", new Point(10, 1) },
                { "Z", new Point(8, 3) }
            };
            var planEmpty = FenceManager.TryComputeCompactGroupInsertion(fence, new[] { "Z", "Y", "X" }, new Point(450, 250), loose3, m, originsLoose, "Z");
            Check(planEmpty != null &&
                  planEmpty.FinalOrderedMemberIds.SequenceEqual(new[] { "X", "Y", "Z" }) &&
                  planEmpty.MovedCells["X"] == new Point(1, 1) &&
                  planEmpty.MovedCells["Y"] == new Point(2, 1) &&
                  planEmpty.MovedCells["Z"] == new Point(3, 1),
                "Dropping 3 loose icons into an empty compact fence must pack them at (1,1),(2,1),(3,1) in reading order [X,Y,Z].");

            // 6. Capacity overflow: 4x1 fence holding 3 icons [A, B, C] (1 free slot), drag 2 loose icons [X, Y] -> adopts 1, overflows 1, evicts 0
            var iconsCap = new List<DesktopIconInfo>
            {
                MakeIcon("A", 1, 1), MakeIcon("B", 2, 1), MakeIcon("C", 3, 1),
                MakeIcon("X", 8, 1, 100, true), MakeIcon("Y", 9, 1, 100, true)
            };
            var planCap = FenceManager.TryComputeCompactGroupInsertion(
                fullFence, new[] { "X", "Y" }, new Point(205, 145), iconsCap, m,
                new Dictionary<string, Point> { { "X", new Point(8, 1) }, { "Y", new Point(9, 1) } }, "X");
            Check(planCap != null &&
                  planCap.AdoptedDraggedIds.Count == 1 && planCap.AdoptedDraggedIds[0] == "X" &&
                  planCap.OverflowDraggedIds.Count == 1 && planCap.OverflowDraggedIds[0] == "Y" &&
                  planCap.FinalOrderedMemberIds.SequenceEqual(new[] { "A", "X", "B", "C" }),
                "Nearly-full compact fence must adopt only what fits (prioritizing anchor) and keep overflow outside without evicting members.");
        }

        private static void CheckEndToEndNativeCompactAndMultiDrag(string dir)
        {
            string testDir = Path.Combine(dir, "compact_e2e");
            Directory.CreateDirectory(testDir);
            string[] names = new[]
            {
                "I0.txt", "I1.txt", "I2.txt", "I3.txt", "I4.txt", "I5.txt",
                "J0.txt", "J1.txt",
                "Out1.txt", "Out2.txt"
            };
            var paths = names.Select(n => { string p = Path.Combine(testDir, n); File.WriteAllText(p, n); return p; }).ToArray();

            PrivateDesktopView.OnPrivateDesktop(delegate
            {
                const int cell = 64;
                using (var host = new Form
                {
                    FormBorderStyle = FormBorderStyle.None,
                    StartPosition = FormStartPosition.Manual,
                    Bounds = new Rectangle(0, 0, 1280, 640),
                    AutoScaleMode = AutoScaleMode.None,
                    ShowInTaskbar = false
                })
                using (var panel = new Panel { Dock = DockStyle.Fill })
                using (var view = new PrivateDesktopView(paths))
                using (var controller = new DesktopIconController())
                {
                    host.Controls.Add(panel);
                    panel.Controls.Add(view);
                    host.Show();
                    view.SetSnap(false);
                    NativeMethods.SendMessage(view.Handle, 0x1000 + 53, IntPtr.Zero, new IntPtr(cell | (cell << 16)));
                    view.SetWorkArea(new Rectangle(0, 0, 1280, 640));

                    // Place Fence 1 members SPARSELY (with empty gaps!):
                    // I0@(1,1), I1@(3,1), I2@(2,2), I3@(4,2); leave I4,I5 outside initially; J0@(8,1), J1@(9,1) in Fence 2; Out1@(0,5), Out2@(1,5)
                    Action<int, int, int> put = (idx, c, r) => view.Items[idx].Position = new Point(c * cell + 8, r * cell + 8);
                    put(0, 1, 1); // I0
                    put(1, 3, 1); // I1 (gap at 2,1)
                    put(2, 2, 2); // I2 (gaps at 4,1 and 1,2)
                    put(3, 4, 2); // I3 (gap at 3,2)
                    put(4, 15, 1); // I4 (loose for now)
                    put(5, 16, 1); // I5 (loose for now)
                    put(6, 8, 1); // J0 in Fence 2
                    put(7, 9, 1); // J1 in Fence 2
                    put(8, 0, 5); // Out1 (unrelated outsider)
                    put(9, 1, 5); // Out2 (unrelated outsider)
                    view.SetSnap(true);

                    Check(controller.BindHandles(host.Handle, panel.Handle, view.Handle), "Bind ComCtl v6 ListView for compact tests.");
                    typeof(DesktopIconController).GetField("_shellView", Instance).SetValue(controller, new DesktopShellView(view));

                    var icons0 = controller.GetAllIcons();
                    var grid = controller.GetGridMetrics(icons0);
                    Func<string, Point> cellOf = id =>
                    {
                        var ic = controller.GetAllIcons().Single(x => string.Equals(x.Identity, id, StringComparison.OrdinalIgnoreCase));
                        return new Point(ic.GridCol(grid), ic.GridRow(grid));
                    };

                    string idI0 = icons0[0].Identity, idI1 = icons0[1].Identity, idI2 = icons0[2].Identity, idI3 = icons0[3].Identity;
                    string idI4 = icons0[4].Identity, idI5 = icons0[5].Identity;
                    string idJ0 = icons0[6].Identity, idJ1 = icons0[7].Identity;
                    string idOut1 = icons0[8].Identity, idOut2 = icons0[9].Identity;

                    var f1 = new FenceConfig
                    {
                        Id = "f1", Title = "常用", OuterCol = 0, OuterRow = 0, OuterCols = 6, OuterRows = 4, // inner 4x2: cols 1..4, rows 1..2
                        MemberIconIds = new List<string> { idI0, idI1, idI2, idI3 }
                    };
                    var f2 = new FenceConfig
                    {
                        Id = "f2", Title = "工具", OuterCol = 7, OuterRow = 0, OuterCols = 6, OuterRows = 4, // inner 4x2: cols 8..11, rows 1..2
                        MemberIconIds = new List<string> { idJ0, idJ1 }
                    };
                    var cfg = new AppConfig { CompactFenceIcons = false };
                    cfg.Fences.Add(f1);
                    cfg.Fences.Add(f2);

                    var mgr = (FenceManager)FormatterServices.GetUninitializedObject(typeof(FenceManager));
                    typeof(FenceManager).GetField("<Config>k__BackingField", Instance).SetValue(mgr, cfg);
                    typeof(FenceManager).GetField("_controller", Instance).SetValue(mgr, controller);
                    typeof(FenceManager).GetField("_attachedGeneration", Instance).SetValue(mgr, controller.HostGeneration);
                    var known = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
                    foreach (var ic in icons0) known[ic.Identity] = new Point(ic.GridCol(grid), ic.GridRow(grid));
                    typeof(FenceManager).GetField("_knownIconCells", Instance).SetValue(mgr, known);
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    typeof(FenceManager).GetField("_sessionClock", Instance).SetValue(mgr, clock);
                    typeof(FenceManager).GetField("_membership", Instance).SetValue(mgr, new DesktopMembership());
                    typeof(FenceManager).GetField("_desktopMenu", Instance).SetValue(mgr, new DesktopMenuPlacement());
                    typeof(FenceManager).GetField("_recentContextPlacements", Instance).SetValue(mgr,
                        Activator.CreateInstance(typeof(FenceManager).GetField("_recentContextPlacements", Instance).FieldType, true));
                    typeof(FenceManager).GetField("_forms", Instance).SetValue(mgr, new Dictionary<string, FenceChromeForm>());
                    typeof(FenceManager).GetField("_exiting", Instance).SetValue(mgr, false);

                    var enforceMi = typeof(FenceManager).GetMethod("EnforceAllRules", Instance);
                    Action<bool> enforce = allowManual => enforceMi.Invoke(mgr, new object[] { allowManual, false, false });
                    Action checkOutsiders = () =>
                    {
                        Check(cellOf(idOut1) == new Point(0, 5) && cellOf(idOut2) == new Point(1, 5),
                            "Unrelated loose desktop icons must NEVER be displaced during compact operations!");
                    };

                    try
                    {
                        // Step A: With CompactFenceIcons=false, sparse slots in Fence 1 remain untouched
                        enforce(false);
                        Check(cellOf(idI0) == new Point(1, 1) && cellOf(idI1) == new Point(3, 1) &&
                              cellOf(idI2) == new Point(2, 2) && cellOf(idI3) == new Point(4, 2),
                            "When CompactFenceIcons is OFF, sparse icons inside a fence must stay in their custom slots.");
                        checkOutsiders();

                        // Step B: Turn CompactFenceIcons=true -> immediately compacts sparse [I0,I1,I2,I3] to (1,1)..(4,1)
                        cfg.CompactFenceIcons = true;
                        enforce(false);
                        Check(cellOf(idI0) == new Point(1, 1) && cellOf(idI1) == new Point(2, 1) &&
                              cellOf(idI2) == new Point(3, 1) && cellOf(idI3) == new Point(4, 1),
                            "Enabling CompactFenceIcons must immediately pack sparse members into contiguous row-major slots (1,1)..(4,1).");
                        checkOutsiders();

                        // Step C: Multi-icon drag-in from loose desktop [I4, I5] dropped between I1 and I2 -> [I0, I1, I4, I5, I2, I3]
                        var snapC = controller.GetAllIcons();
                        var gIn = new DesktopDragGesture();
                        typeof(FenceManager).GetField("_desktopDrag", Instance).SetValue(mgr, gIn);
                        for (int i = 0; i < view.Items.Count; i++) view.Items[i].Selected = (i == 4 || i == 5);
                        var ic4 = snapC.Single(x => x.Identity == idI4);
                        var snapCSel = controller.GetAllIcons();
                        Point press4 = new Point(ic4.IconBounds.Left + 8, ic4.IconBounds.Top + 8);
                        Point dropBetweenI1I2 = new Point(grid.OriginX + 3 * grid.CellWidth - 4, grid.OriginY + 1 * grid.CellHeight + grid.CellHeight / 2);
                        gIn.Begin(press4, snapCSel);
                        // Simulate Explorer dropping I4 inside Fence 1 at (3,1) and bouncing I5 outside to (12,3)
                        view.SetSnap(false);
                        put(4, 3, 1);
                        put(5, 12, 3);
                        view.SetSnap(true);
                        gIn.Release(dropBetweenI1I2, true, new Size(4, 4), clock.ElapsedMilliseconds);
                        enforce(true);

                        Check(cellOf(idI0) == new Point(1, 1) &&
                              cellOf(idI1) == new Point(2, 1) &&
                              cellOf(idI4) == new Point(3, 1) &&
                              cellOf(idI5) == new Point(4, 1) &&
                              cellOf(idI2) == new Point(1, 2) &&
                              cellOf(idI3) == new Point(2, 2),
                            string.Format("Multi-icon loose drag-in [I4,I5] between I1 and I2 must place them contiguously -> [I0,I1,I4,I5,I2,I3]! Got I0={0} I1={1} I4={2} I5={3} I2={4} I3={5}",
                                cellOf(idI0), cellOf(idI1), cellOf(idI4), cellOf(idI5), cellOf(idI2), cellOf(idI3)));
                        Check(f1.MemberIconIds.Count == 6, "Fence 1 must own all 6 members after multi-icon drag-in.");
                        checkOutsiders();

                        // Step D: Multi-icon intra-fence reorder with Explorer bounce (dx=0, dy=0)!
                        // Fence 1 currently has [I0@0, I1@1, I4@2, I5@3, I2@4, I3@5].
                        // Select non-contiguous [I0@0, I4@2, I2@4] and drop right after I3@5 (empty slot 6) -> [I1, I5, I3, I0, I4, I2]!
                        var gReorder = new DesktopDragGesture();
                        typeof(FenceManager).GetField("_desktopDrag", Instance).SetValue(mgr, gReorder);
                        for (int i = 0; i < view.Items.Count; i++) view.Items[i].Selected = (i == 0 || i == 4 || i == 2);
                        var snapD = controller.GetAllIcons();
                        var ic0 = snapD.Single(x => x.Identity == idI0);
                        Point press0 = new Point(ic0.IconBounds.Left + 8, ic0.IconBounds.Top + 8);
                        Point dropEmptyEnd = new Point(grid.OriginX + 3 * grid.CellWidth + 20, grid.OriginY + 2 * grid.CellHeight + 20);
                        gReorder.Begin(press0, snapD);
                        // Explorer bounces all 3 back to origin (zero movement)
                        gReorder.Release(dropEmptyEnd, true, new Size(4, 4), clock.ElapsedMilliseconds);
                        enforce(true);

                        Check(cellOf(idI1) == new Point(1, 1) &&
                              cellOf(idI5) == new Point(2, 1) &&
                              cellOf(idI3) == new Point(3, 1) &&
                              cellOf(idI0) == new Point(4, 1) &&
                              cellOf(idI4) == new Point(1, 2) &&
                              cellOf(idI2) == new Point(2, 2),
                            string.Format("Multi-icon intra-fence reorder [I0,I4,I2] to end must move all 3 together contiguously -> [I1,I5,I3,I0,I4,I2]! Got I1={0} I5={1} I3={2} I0={3} I4={4} I2={5}",
                                cellOf(idI1), cellOf(idI5), cellOf(idI3), cellOf(idI0), cellOf(idI4), cellOf(idI2)));
                        checkOutsiders();

                        // Step E: Multi-icon cross-fence drag: drag [I1@0, I3@2] from Fence 1 between J0 and J1 in Fence 2!
                        // -> Fence 2 becomes [J0, I1, I3, J1] AND Fence 1 automatically backfills [I5, I0, I4, I2] to (1,1)..(4,1)!
                        var gCross = new DesktopDragGesture();
                        typeof(FenceManager).GetField("_desktopDrag", Instance).SetValue(mgr, gCross);
                        for (int i = 0; i < view.Items.Count; i++) view.Items[i].Selected = (i == 1 || i == 3);
                        var snapE = controller.GetAllIcons();
                        var ic1 = snapE.Single(x => x.Identity == idI1);
                        Point press1 = new Point(ic1.IconBounds.Left + 8, ic1.IconBounds.Top + 8);
                        Point dropBetweenJ0J1 = new Point(grid.OriginX + 9 * grid.CellWidth - 4, grid.OriginY + 1 * grid.CellHeight + grid.CellHeight / 2);
                        gCross.Begin(press1, snapE);
                        view.SetSnap(false);
                        put(1, 9, 1);
                        put(3, 10, 1);
                        view.SetSnap(true);
                        gCross.Release(dropBetweenJ0J1, true, new Size(4, 4), clock.ElapsedMilliseconds);
                        enforce(true);

                        Check(cellOf(idJ0) == new Point(8, 1) &&
                              cellOf(idI1) == new Point(9, 1) &&
                              cellOf(idI3) == new Point(10, 1) &&
                              cellOf(idJ1) == new Point(11, 1),
                            "Cross-fence multi-icon drag [I1,I3] into Fence 2 must insert them contiguously between J0 and J1 -> [J0,I1,I3,J1].");
                        Check(cellOf(idI5) == new Point(1, 1) &&
                              cellOf(idI0) == new Point(2, 1) &&
                              cellOf(idI4) == new Point(3, 1) &&
                              cellOf(idI2) == new Point(4, 1),
                            "Source Fence 1 must automatically backfill remaining [I5,I0,I4,I2] into (1,1)..(4,1) with zero gaps.");
                        checkOutsiders();

                        // Step F: Drag single icon I0 out of Fence 1 onto loose desktop (15, 4) -> Fence 1 backfills [I5, I4, I2]
                        var gOut = new DesktopDragGesture();
                        typeof(FenceManager).GetField("_desktopDrag", Instance).SetValue(mgr, gOut);
                        for (int i = 0; i < view.Items.Count; i++) view.Items[i].Selected = (i == 0);
                        var snapF = controller.GetAllIcons();
                        var ic0Out = snapF.Single(x => x.Identity == idI0);
                        Point pressOut = new Point(ic0Out.IconBounds.Left + 8, ic0Out.IconBounds.Top + 8);
                        Point dropLoose = new Point(grid.OriginX + 15 * grid.CellWidth + 16, grid.OriginY + 4 * grid.CellHeight + 16);
                        gOut.Begin(pressOut, snapF);
                        view.SetSnap(false);
                        put(0, 15, 4);
                        view.SetSnap(true);
                        gOut.Release(dropLoose, true, new Size(4, 4), clock.ElapsedMilliseconds);
                        enforce(true);

                        Check(cellOf(idI0) == new Point(15, 4) && !f1.MemberIconIds.Contains(idI0),
                            "Dragged-out icon I0 must leave Fence 1 and stay at its dropped loose cell.");
                        Check(cellOf(idI5) == new Point(1, 1) &&
                              cellOf(idI4) == new Point(2, 1) &&
                              cellOf(idI2) == new Point(3, 1),
                            "Dragging I0 out of Fence 1 must automatically backfill [I5,I4,I2] into (1,1),(2,1),(3,1).");
                        checkOutsiders();

                        // Step G: Deleting middle icon I4 from ListView immediately backfills [I5, I2] to (1,1),(2,1)
                        int delIdx = view.Items.Cast<ListViewItem>().ToList().FindIndex(it => string.Equals(it.Text, "I4", StringComparison.OrdinalIgnoreCase));
                        Check(delIdx >= 0, "Expected I4 in ListView before deletion test.");
                        view.Items.RemoveAt(delIdx);
                        view.Folder.Files = view.Folder.Files.Where((p, idx) => idx != delIdx).ToArray();
                        controller.InvalidateIdentityCache();
                        enforce(true);

                        Check(cellOf(idI5) == new Point(1, 1) && cellOf(idI2) == new Point(2, 1),
                            "Deleting middle icon I4 from Fence 1 must immediately backfill trailing I2 into (2,1).");
                        checkOutsiders();

                        // Step H: DisplayProfile restoration with CompactFenceIcons=true closes saved MemberSlots gaps
                        var sparseProfile = new DisplayProfile
                        {
                            Key = "test_compact_prof",
                            Fences = new Dictionary<string, FenceProfileLayout>(StringComparer.OrdinalIgnoreCase)
                            {
                                {
                                    "f1",
                                    new FenceProfileLayout
                                    {
                                        OuterCol = 0, OuterRow = 0, OuterCols = 6, OuterRows = 4,
                                        MemberSlots = new Dictionary<string, CellOffset>(StringComparer.OrdinalIgnoreCase)
                                        {
                                            { idI5, new CellOffset { Col = 0, Row = 0 } },
                                            { idI2, new CellOffset { Col = 3, Row = 1 } }
                                        }
                                    }
                                }
                            }
                        };
                        Dictionary<string, Point> restoredCells;
                        DisplayProfileManager.PlanIconRestoration(
                            cfg, sparseProfile, controller.GetAllIcons(), new[] { new Rectangle(0, 0, 20, 10) }, grid, out restoredCells);
                        Check(restoredCells[idI5] == new Point(1, 1) && restoredCells[idI2] == new Point(2, 1),
                            "DisplayProfile restoration in CompactFenceIcons mode must pack members sequentially without sparse gaps.");

                        // Step I: Turning CompactFenceIcons OFF restores free sparse positioning inside Fence 1
                        cfg.CompactFenceIcons = false;
                        int idxI2 = controller.GetAllIcons().Single(x => x.Identity == idI2).Index;
                        view.SetSnap(false);
                        view.Items[idxI2].Position = new Point(4 * cell + 8, 2 * cell + 8);
                        view.SetSnap(true);
                        enforce(false);
                        Check(cellOf(idI2) == new Point(4, 2),
                            "When CompactFenceIcons is turned OFF, icons can once again sit at sparse inner cells like (4,2).");
                        checkOutsiders();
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
                }
            });
        }

        private sealed class ResizeTestChrome : FenceChromeForm
        {
            internal ResizeTestChrome(FenceManager manager, FenceConfig config) : base(manager, config) { }
            internal bool BeginResizeBottomRight()
            {
                var edgeType = typeof(FenceChromeForm).GetNestedType("ResizeEdge", BindingFlags.NonPublic);
                object br = Enum.Parse(edgeType, "BottomRight");
                var mi = typeof(FenceChromeForm).GetMethod("StartActualResize", Instance);
                return (bool)mi.Invoke(this, new object[] { br });
            }
            internal void DragResizeDelta(int dx, int dy)
            {
                Point cursor = Cursor.Position;
                typeof(FenceChromeForm).GetField("_resizeStartMouse", Instance).SetValue(this, new Point(cursor.X - dx, cursor.Y - dy));
                OnMouseMove(new MouseEventArgs(MouseButtons.Left, 0, 10, 10, 0));
            }
            internal bool StepMemberSprings(double dt, bool forcePush = false)
            {
                var mi = typeof(FenceChromeForm).GetMethod("StepResizeIconSprings", Instance);
                return (bool)mi.Invoke(this, new object[] { dt, forcePush });
            }
            internal void FinishResizeNow(bool apply = true, bool enforce = true, bool animateNeighbors = true)
            {
                var mi = typeof(FenceChromeForm).GetMethod("CompleteResize", Instance);
                mi.Invoke(this, new object[] { apply, enforce, animateNeighbors });
            }
        }

        private static void CheckFastCompactResizeAndLiveOutsidersStress(string dir)
        {
            string testDir = Path.Combine(dir, "compact_fast_resize");
            Directory.CreateDirectory(testDir);
            // 17 compact members + 3 right-edge outsiders + 3 bottom-edge outsiders + 2 unrelated icons = 25 files
            var paths = new List<string>(25);
            for (int i = 0; i < 17; i++) paths.Add(Path.Combine(testDir, "M" + i.ToString("D2") + ".txt"));
            for (int i = 0; i < 3; i++) paths.Add(Path.Combine(testDir, "R" + i + ".txt"));
            for (int i = 0; i < 3; i++) paths.Add(Path.Combine(testDir, "B" + i + ".txt"));
            paths.Add(Path.Combine(testDir, "Innocent0.txt"));
            paths.Add(Path.Combine(testDir, "Innocent1.txt"));
            foreach (string p in paths) File.WriteAllText(p, Path.GetFileName(p));

            PrivateDesktopView.OnPrivateDesktop(delegate
            {
                const int cell = 64;
                using (var host = new Form
                {
                    FormBorderStyle = FormBorderStyle.None,
                    StartPosition = FormStartPosition.Manual,
                    Bounds = new Rectangle(0, 0, 1280, 640),
                    AutoScaleMode = AutoScaleMode.None,
                    ShowInTaskbar = false
                })
                using (var panel = new Panel { Dock = DockStyle.Fill })
                using (var view = new PrivateDesktopView(paths.ToArray()))
                using (var controller = new DesktopIconController())
                using (var animTimer = new Timer { Interval = 16 })
                {
                    host.Controls.Add(panel);
                    panel.Controls.Add(view);
                    host.Show();
                    view.SetSnap(false);
                    NativeMethods.SendMessage(view.Handle, 0x1000 + 53, IntPtr.Zero, new IntPtr(cell | (cell << 16)));
                    view.SetWorkArea(new Rectangle(0, 0, 1280, 640));

                    Action<int, int, int> put = (idx, c, r) => view.Items[idx].Position = new Point(c * cell + 8, r * cell + 8);
                    // Fence starts at OuterCol=1, OuterRow=1, OuterCols=8, OuterRows=5 (inner 6x3: cols 2..7, rows 2..4)
                    for (int i = 0; i < 17; i++)
                        put(i, 2 + (i % 6), 2 + (i / 6));
                    // Right-edge outsiders adjacent at col 8 (rows 2..4) — immediately outside 8x5 border (which ends at col 8 exclusive -> wait: border cols 1..8 means col 8 IS border!)
                    // Fence OuterCol=1, OuterCols=8 covers cols 1..8 (inner cols 2..7, border col 1 and col 8) and rows 1..5 (inner rows 2..4, border row 1 and row 5).
                    // Place R0..R2 right outside right edge at col 9, rows 2..4; B0..B2 right outside bottom edge at cols 2..4, row 6.
                    put(17, 9, 2); // R0
                    put(18, 9, 3); // R1
                    put(19, 9, 4); // R2
                    put(20, 2, 6); // B0
                    put(21, 3, 6); // B1
                    put(22, 4, 6); // B2
                    put(23, 0, 0); // Innocent0 at top-left
                    put(24, 16, 0); // Innocent1 far right
                    view.SetSnap(true);

                    Check(controller.BindHandles(host.Handle, panel.Handle, view.Handle), "Bind ComCtl v6 ListView for fast resize stress.");
                    typeof(DesktopIconController).GetField("_shellView", Instance).SetValue(controller, new DesktopShellView(view));

                    var icons0 = controller.GetAllIcons();
                    var grid = controller.GetGridMetrics(icons0);
                    Check(grid.SnapToGridEnabled, "Fast resize stress test must start with SnapToGrid enabled.");

                    Point innocent0Start = view.Items[23].Position;
                    Point innocent1Start = view.Items[24].Position;
                    var memberIds = icons0.Take(17).Select(ic => ic.Identity).ToList();
                    var fence = new FenceConfig
                    {
                        Id = "f-fast",
                        Title = "工具",
                        OuterCol = 1,
                        OuterRow = 1,
                        OuterCols = 8,
                        OuterRows = 5,
                        MemberIconIds = memberIds
                    };
                    var cfg = new AppConfig { CompactFenceIcons = true };
                    cfg.Fences.Add(fence);

                    var forms = new Dictionary<string, FenceChromeForm>();
                    var mgr = (FenceManager)FormatterServices.GetUninitializedObject(typeof(FenceManager));
                    typeof(FenceManager).GetField("<Config>k__BackingField", Instance).SetValue(mgr, cfg);
                    typeof(FenceManager).GetField("_controller", Instance).SetValue(mgr, controller);
                    typeof(FenceManager).GetField("_forms", Instance).SetValue(mgr, forms);
                    typeof(FenceManager).GetField("_attachedGeneration", Instance).SetValue(mgr, controller.HostGeneration);
                    typeof(FenceManager).GetField("_interlayerParent", Instance).SetValue(mgr, panel.Handle);
                    typeof(FenceManager).GetField("_interlayerInsertAfter", Instance).SetValue(mgr, NativeMethods.HWND_BOTTOM);
                    typeof(FenceManager).GetField("_iconAnimTimer", Instance).SetValue(mgr, animTimer);
                    typeof(FenceManager).GetField("_iconAnimWatch", Instance).SetValue(mgr, new System.Diagnostics.Stopwatch());
                    typeof(FenceManager).GetField("_sessionClock", Instance).SetValue(mgr, System.Diagnostics.Stopwatch.StartNew());
                    typeof(FenceManager).GetField("_membership", Instance).SetValue(mgr, new DesktopMembership());
                    typeof(FenceManager).GetField("_desktopMenu", Instance).SetValue(mgr, new DesktopMenuPlacement());
                    typeof(FenceManager).GetField("_recentContextPlacements", Instance).SetValue(mgr,
                        Activator.CreateInstance(typeof(FenceManager).GetField("_recentContextPlacements", Instance).FieldType, true));
                    var known = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
                    foreach (var ic in icons0) known[ic.Identity] = new Point(ic.GridCol(grid), ic.GridRow(grid));
                    typeof(FenceManager).GetField("_knownIconCells", Instance).SetValue(mgr, known);
                    typeof(FenceManager).GetField("_inputSnapshot", Instance).SetValue(mgr, icons0);
                    typeof(FenceManager).GetField("_lastGridMetrics", Instance).SetValue(mgr, grid);
                    typeof(FenceManager).GetField("_lastRawItemSpacing", Instance).SetValue(mgr, controller.GetRawItemSpacing());
                    typeof(FenceManager).GetField("_lastItemCount", Instance).SetValue(mgr, icons0.Count);
                    typeof(FenceManager).GetField("_exiting", Instance).SetValue(mgr, false);

                    using (var chrome = new ResizeTestChrome(mgr, fence))
                    {
                        forms.Add(fence.Id, chrome);
                        chrome.Show();
                        try
                        {
                            Check(chrome.BeginResizeBottomRight(), "Must start live compact resize cleanly.");

                            // 1. Expand to 9x6 (+1 col, +1 row) -> covers R0..R2 AND B0..B2!
                            chrome.DragResizeDelta(cell, cell);
                            Check(fence.OuterCols == 9 && fence.OuterRows == 6,
                                "Step 1 must expand fence to 9x6, got " + fence.OuterCols + "x" + fence.OuterRows);

                            // Verify 60 Hz Explorer push pacing: rapid consecutive calls within <15ms must NOT push every call!
                            int directBefore = view.DirectPositions.Count;
                            chrome.StepMemberSprings(0.005, false);
                            int directAfterBurst1 = view.DirectPositions.Count;
                            chrome.StepMemberSprings(0.005, false);
                            int directAfterBurst2 = view.DirectPositions.Count;
                            Check(directAfterBurst1 == directBefore && directAfterBurst2 == directBefore,
                                "StepResizeIconSprings must throttle rapid <15ms ticks instead of flooding Explorer at 120-166 Hz!");

                            // Step live outsiders partially (mid-flight!)
                            mgr.StepLiveDragOutsiders(0.016);

                            // 2. Rapidly zigzag shrink width to 7x6 (-1 col from start, +1 row from start -> inner 5x4 = 20 slots)!
                            //    Triggers full 17-icon compact reflow (6->5 cols) AND vacates col 9 so R0..R2 start returning home!
                            chrome.DragResizeDelta(-cell, cell);
                            Check(fence.OuterCols == 7 && fence.OuterRows == 6,
                                "Step 2 must reshape fence to 7x6, got " + fence.OuterCols + "x" + fence.OuterRows);
                            chrome.StepMemberSprings(0.016, true);
                            mgr.StepLiveDragOutsiders(0.016);

                            // 3. Rapidly zigzag expand width back to 9x5 (+1 col, 0 row -> inner 7x3 = 21 slots)!
                            //    Reflows 5->7 cols AND re-evicts R0..R2 while vacating B0..B2!
                            chrome.DragResizeDelta(cell, 0);
                            Check(fence.OuterCols == 9 && fence.OuterRows == 5,
                                "Step 3 must reshape fence to 9x5, got " + fence.OuterCols + "x" + fence.OuterRows);
                            chrome.StepMemberSprings(0.016, true);
                            mgr.StepLiveDragOutsiders(0.016);

                            // 4. Rapidly whip back to 7x6 (-1 col, +1 row -> inner 5x4 = 20 slots) and RELEASE MID-FLIGHT!
                            chrome.DragResizeDelta(-cell, cell);
                            Check(fence.OuterCols == 7 && fence.OuterRows == 6,
                                "Step 4 must reshape fence to 7x6, got " + fence.OuterCols + "x" + fence.OuterRows);
                            chrome.StepMemberSprings(0.016, true);
                            mgr.StepLiveDragOutsiders(0.016);

                            // Release immediately while both members and outsiders are mid-glide!
                            chrome.FinishResizeNow(true, true, true);
                            // Settle any handed-off post-resize outsider slide animation cleanly
                            var finishAnimMi = typeof(FenceManager).GetMethod("FinishIconAnimationImmediately", Instance);
                            finishAnimMi.Invoke(mgr, new object[] { true });

                            var iconsFinal = controller.GetAllIcons();
                            var byId = iconsFinal.ToDictionary(ic => ic.Identity, StringComparer.OrdinalIgnoreCase);

                            // Assert ALL 17 compact members sit in EXACT row-major 5-column cells with ZERO scrambling!
                            var occupiedCells = new HashSet<Point>();
                            for (int i = 0; i < 17; i++)
                            {
                                var ic = byId[memberIds[i]];
                                Point got = new Point(ic.GridCol(grid), ic.GridRow(grid));
                                Point expected = new Point(fence.OuterCol + 1 + (i % 5), fence.OuterRow + 1 + (i / 5));
                                Check(got == expected,
                                    string.Format("Fast zigzag compact resize scrambled member M{0:D2}: expected {1}, got {2}",
                                        i, expected, got));
                                Check(occupiedCells.Add(got), "Duplicate member cell detected at " + got);
                            }

                            // Assert right-edge outsiders R0..R2 returned cleanly to exact original Home cells (9,2)..(9,4)!
                            for (int k = 0; k < 3; k++)
                            {
                                var ic = byId[icons0[17 + k].Identity];
                                Point got = new Point(ic.GridCol(grid), ic.GridRow(grid));
                                Point expected = new Point(9, 2 + k);
                                Check(got == expected,
                                    string.Format("Vacated right-edge outsider R{0} must return to exact Home {1}, got {2}",
                                        k, expected, got));
                                Check(occupiedCells.Add(got), "Right-edge outsider overlapped another icon at " + got);
                            }

                            // Assert bottom-edge outsiders B0..B2 sit cleanly OUTSIDE the final 7x6 footprint with ZERO overlap!
                            for (int k = 0; k < 3; k++)
                            {
                                var ic = byId[icons0[20 + k].Identity];
                                Point got = new Point(ic.GridCol(grid), ic.GridRow(grid));
                                Check(!fence.IsInRequiredFootprint(got.X, got.Y),
                                    string.Format("Covered bottom-edge outsider B{0} remained inside final fence footprint at {1}!",
                                        k, got));
                                Check(occupiedCells.Add(got), "Bottom-edge outsider overlapped another icon at " + got);
                            }

                            // Assert innocent unrelated icons moved ZERO pixels!
                            Check(view.Items[23].Position == innocent0Start && view.Items[24].Position == innocent1Start,
                                "Fast compact resize + outsider evasion MUST NEVER displace unrelated desktop icons!");

                            // Assert LVS_EX_SNAPTOGRID is cleanly restored at rest!
                            Check(controller.GetGridMetrics(iconsFinal).SnapToGridEnabled,
                                "LVS_EX_SNAPTOGRID must be cleanly restored after fast resize settles!");
                        }
                        finally
                        {
                            typeof(FenceManager).GetField("_exiting", Instance).SetValue(mgr, true);
                            var liveTimer = typeof(FenceManager).GetField("_liveOutsiderTimer", Instance).GetValue(mgr) as Timer;
                            if (liveTimer != null) { liveTimer.Stop(); liveTimer.Dispose(); }
                            string cfgFile = AppConfig.GetConfigPath();
                            if (cfgFile.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase))
                            {
                                if (File.Exists(cfgFile)) File.Delete(cfgFile);
                                string bakFile = AppConfig.GetBackupPath(cfgFile);
                                if (File.Exists(bakFile)) File.Delete(bakFile);
                            }
                        }
                    }
                }
            });
        }

        internal static void Run(string dir)
        {
            CheckConfigAndSettingsToggle(dir);
            CheckCompactGroupPlannerUnitCases();
            CheckEndToEndNativeCompactAndMultiDrag(dir);
            CheckFastCompactResizeAndLiveOutsidersStress(dir);
        }
    }
}
