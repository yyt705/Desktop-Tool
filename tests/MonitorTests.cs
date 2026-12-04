using System;
using System.Collections.Generic;
using System.Drawing;

namespace DeskFences
{
    internal static class MonitorTests
    {
        private static void Check(bool result, string message)
        {
            if (!result) throw new InvalidOperationException(message);
        }

        public static void Run()
        {
            int emptyOrigin = DesktopIconController.InferGridOrigin(new int[0], 76, -1920);
            int populatedOrigin = DesktopIconController.InferGridOrigin(new[] { -1920 + 76, -1920 + 152 }, 76, -1920);
            Check(emptyOrigin == populatedOrigin && emptyOrigin >= 0 && emptyOrigin < 76, "An empty Explorer view must retain the same signed grid numbering when the first icon arrives.");
            var metrics = new DesktopGridMetrics { CellWidth = 100, CellHeight = 80, OriginX = 7, OriginY = 9 };
            Rectangle left = MonitorGrid.FromWorkArea(new Rectangle(-819, -239, 824, 708), metrics);
            Rectangle right = MonitorGrid.FromWorkArea(new Rectangle(207, 89, 700, 560), metrics);
            Check(left == Rectangle.FromLTRB(-8, -3, -1, 5), "Whole cells on the negative monitor must exclude partial edge cells.");
            Check(right == new Rectangle(2, 1, 7, 7), "A taskbar inset must shift the first available row and column.");
            var areas = new[] { left, right };
            var start = new Rectangle(-6, -2, 4, 4);
            Rectangle resized = MonitorGrid.Resize(start, left, -20, -20, true, true, false, false, areas);
            Check(resized == Rectangle.FromLTRB(left.Left - 1, left.Top, start.Right, start.Bottom),
                "Dragging a negative top-left resize handle must tuck left edge 1 col into left bezel while preserving top title row and opposite corner.");
            resized = MonitorGrid.Resize(start, left, 20, 20, false, false, true, true, areas);
            Check(resized == Rectangle.FromLTRB(start.Left, start.Top, left.Right + 1, left.Bottom + 1),
                "A resize may extend right and bottom border lines 1 cell into the edge margins so the rightmost col and bottom-most row are usable.");
            resized = MonitorGrid.Resize(start, left, -20, -20, false, false, true, true, areas);
            Check(resized.Size == new Size(3, 3), "Shrinking across the opposite edge must retain the 3x3 minimum.");

            // Edge tucking clamp (left, right, bottom): inner icons reach col 0, last col, and last row while never exceeding them!
            Point leftClamped = MonitorGrid.ClampOrigin(right, new Point(-50, 2), new Size(4, 4), areas);
            Check(leftClamped == new Point(right.Left - 1, 2),
                "Dragging left must let inner icons reach the leftmost column of the monitor. Got " + leftClamped);
            Point rightBottomClamped = MonitorGrid.ClampOrigin(right, new Point(100, 100), new Size(4, 4), areas);
            Check(rightBottomClamped == new Point(right.Right + 1 - 4, right.Bottom + 1 - 4),
                "Dragging bottom-right must let inner icons reach both rightmost col and bottom-most row. Got " + rightBottomClamped);
            var edgeFence = new FenceConfig { OuterCol = right.Left - 1, OuterRow = right.Bottom + 1 - 4, OuterCols = 4, OuterRows = 4 };
            Check(edgeFence.IsInInnerRect(right.Left, right.Bottom - 1) && !edgeFence.IsInInnerRect(right.Left - 1, right.Bottom - 1) && !edgeFence.IsInInnerRect(right.Left, right.Bottom),
                "Edge-tucked fence must include leftmost col & bottom-most row in InnerRect and stop before off-screen cells.");
            Check(!FenceManager.FitExistingFences(new[] { edgeFence }, new[] { right }, metrics, 1f),
                "A valid edge-tucked fence (left + bottom) must remain stable without being pushed inward.");

            // Multi-monitor zero-gap seam protection vs gapped dual-monitor full tucking!
            var abutA = new Rectangle(0, 0, 14, 8);
            var abutB = new Rectangle(14, 0, 20, 8);
            var abutBoth = new[] { abutA, abutB };
            Check(MonitorGrid.FenceOuterBounds(abutA, abutBoth) == Rectangle.FromLTRB(-1, 0, 14, 9),
                "Zero-gap abutting monitors must protect shared interior seam (abutA.Right stays 14) while tucking outer edges.");
            Check(MonitorGrid.FenceOuterBounds(abutB, abutBoth) == Rectangle.FromLTRB(14, 0, 35, 9),
                "Zero-gap abutting monitors must protect shared interior seam (abutB.Left stays 14) while tucking outer edges.");
            var realGapA = new Rectangle(0, 0, 34, 14);
            var realGapB = new Rectangle(35, 3, 24, 10);
            var realGapBoth = new[] { realGapA, realGapB };
            Check(MonitorGrid.FenceOuterBounds(realGapA, realGapBoth) == Rectangle.FromLTRB(-1, 0, 35, 15) &&
                  MonitorGrid.FenceOuterBounds(realGapB, realGapBoth) == Rectangle.FromLTRB(34, 3, 60, 14),
                "Monitors separated by a 1-col bezel gap must both get full left/right/bottom edge tucking.");

            // ComputeGridBounds adapts left/right margins: spacious (sidePad=24 on 75px cell) when the adjacent
            // column is empty, and compact ([innerLeft, innerRight]) when occupied by a monitor edge, flush neighbor, or icon!
            var realMetrics = new DesktopGridMetrics { CellWidth = 75, CellHeight = 98, OriginX = 2, OriginY = 6 };
            var realWork = new Rectangle(0, 0, 2560, 1392); // 2560x1440 monitor with 48px taskbar (34 cols: 0..33, 14 rows: 0..13)
            int hhMid, hhBot, hhNoClamp, hhLeft, hhRight, hhCorner;
            Rectangle midBounds = FenceChromeForm.ComputeGridBounds(14, 5, 7, 5, realMetrics, 1f, realWork, out hhMid);
            Rectangle midNoClamp = FenceChromeForm.ComputeGridBounds(14, 5, 7, 5, realMetrics, 1f, out hhNoClamp);
            Check(midBounds == midNoClamp && midBounds.Width == 5 * realMetrics.CellWidth + 48,
                "Mid-screen fence with empty side columns must stay spacious (+24px each side). Got " + midBounds);
            Rectangle leftBounds = FenceChromeForm.ComputeGridBounds(-1, 5, 7, 5, realMetrics, 1f, realWork, out hhLeft);
            Check(leftBounds.Left == realMetrics.OriginX && leftBounds.Right == realMetrics.OriginX + 5 * realMetrics.CellWidth + 24,
                "Left-edge fence must compact left edge cleanly at OriginX while keeping open right edge spacious. Got " + leftBounds);
            Rectangle rightBounds = FenceChromeForm.ComputeGridBounds(28, 5, 7, 5, realMetrics, 1f, realWork, out hhRight);
            Check(rightBounds.Right == realMetrics.OriginX + 34 * realMetrics.CellWidth &&
                  rightBounds.Left == realMetrics.OriginX + 29 * realMetrics.CellWidth - 24,
                "Right-edge fence must compact right edge cleanly at innerRight while keeping open left edge spacious. Got " + rightBounds);
            Rectangle botBounds = FenceChromeForm.ComputeGridBounds(14, 10, 7, 5, realMetrics, 1f, realWork, out hhBot);
            Check(botBounds.Bottom == realWork.Bottom - 2 && botBounds.Bottom > realMetrics.OriginY + 14 * realMetrics.CellHeight,
                "Bottom-row fence must tuck cleanly into the blank margin below row 13 and 2px above the taskbar. Got " + botBounds);
            Rectangle cornerBounds = FenceChromeForm.ComputeGridBounds(-1, 10, 3, 3, realMetrics, 1f, realWork, out hhCorner);
            Check(cornerBounds.Left == realMetrics.OriginX && cornerBounds.Bottom <= realWork.Bottom - 2 &&
                  cornerBounds.Right == realMetrics.OriginX + realMetrics.CellWidth + 24,
                "A 3x3 left-edge fence must compact left cleanly without colliding with a 1-col-gap neighbor. Got " + cornerBounds);

            // Horizontally flush side-by-side fences (0 empty columns between inner icons) vs vertical 1-row rule!
            bool aLeftOfB;
            Check(!FenceConfig.GridRectsOverlap(1, 0, 7, 4, 6, 0, 6, 4) &&
                  FenceConfig.AreHorizontallyFlush(1, 0, 7, 4, 6, 0, 6, 4, out aLeftOfB) && aLeftOfB &&
                  !FenceManager.ZonesOverlap(1, 0, 7, 4, 6, 0, 6, 4, realMetrics, 1f),
                "Horizontally flush fences (inner cols 2..6 & 7..10, 0 empty cols) must be allowed with zero overlap.");
            Check(FenceConfig.GridRectsOverlap(1, 0, 7, 4, 5, 0, 6, 4) &&
                  FenceManager.ZonesOverlap(1, 0, 7, 4, 5, 0, 6, 4, realMetrics, 1f),
                "Overlapping by 1 inner column (col 6 shared) must still be strictly forbidden.");
            Check(FenceConfig.AreHorizontallyFlush(1, 0, 7, 4, 6, 2, 6, 4, out aLeftOfB) && aLeftOfB &&
                  !FenceManager.ZonesOverlap(1, 0, 7, 4, 6, 2, 6, 4, realMetrics, 1f),
                "Vertically staggered flush fences must be allowed without overlap.");
            Check(!FenceConfig.AreHorizontallyFlush(1, 0, 7, 4, 6, 3, 6, 4, out aLeftOfB) &&
                  !FenceManager.ZonesOverlap(1, 0, 7, 4, 6, 3, 6, 4, realMetrics, 1f),
                "Diagonally separated fences must be allowed without overlap.");
            Check(FenceConfig.GridRectsOverlap(1, 0, 7, 4, 1, 2, 7, 4) &&
                  FenceManager.ZonesOverlap(1, 0, 7, 4, 1, 2, 7, 4, realMetrics, 1f),
                "Vertically stacked fences with 0 empty rows must remain strictly forbidden (title bar protection).");
            Check(!FenceConfig.GridRectsOverlap(1, 0, 7, 4, 1, 3, 7, 4) &&
                  !FenceManager.ZonesOverlap(1, 0, 7, 4, 1, 3, 7, 4, realMetrics, 1f),
                "Vertically stacked fences sharing 1 row for the lower title bar must remain allowed.");

            // Adaptive spacious/compact decision across empty col, flush neighbor, loose icon, and monitor edge!
            var fA = new FenceConfig { Id = "A", OuterCol = 1, OuterRow = 0, OuterCols = 7, OuterRows = 4 }; // inner 2..6, side cols 1 & 7
            var fB = new FenceConfig { Id = "B", OuterCol = 7, OuterRow = 0, OuterCols = 6, OuterRows = 4 }; // inner 8..11, 1 empty col (col 7)
            var realAreas = new[] { new Rectangle(0, 0, 34, 14) };
            bool cL, cR;
            FenceManager.GetAdaptiveHorizontalCompact(new[] { fA, fB }, fA.Id, fA.OuterCol, fA.OuterRow, fA.OuterCols, fA.OuterRows,
                realAreas, realMetrics, new Point[0], out cL, out cR);
            Check(!cL && !cR, "When middle col 7 is empty, fence A must be spacious on both sides.");
            FenceManager.GetAdaptiveHorizontalCompact(new[] { fA, fB }, fA.Id, fA.OuterCol, fA.OuterRow, fA.OuterCols, fA.OuterRows,
                realAreas, realMetrics, new[] { new Point(7, 1) }, out cL, out cR);
            Check(!cL && cR, "When a loose desktop icon sits in middle col 7, fence A's right edge must adapt to compact.");
            FenceManager.GetAdaptiveHorizontalCompact(new[] { fA, fB }, fB.Id, fB.OuterCol, fB.OuterRow, fB.OuterCols, fB.OuterRows,
                realAreas, realMetrics, new[] { new Point(7, 1) }, out cL, out cR);
            Check(cL && !cR, "When a loose desktop icon sits in middle col 7, fence B's left edge must also adapt to compact.");

            // Overlapping fences must NEVER falsely squeeze each other!
            // Reproduces real screenshot layout:
            //   net (1,0,6x4), office (1,3,6x4), dragged tools (5,1,8x5 -> flush with net/office, overlapping AI!),
            //   bottom-right AI (6,4,8x3 -> inner cols 7..12, row 5), right dev (13,4,6x3 -> inner cols 14..18, row 5).
            var fNet = new FenceConfig { Id = "net", OuterCol = 1, OuterRow = 0, OuterCols = 6, OuterRows = 4 };
            var fOffice = new FenceConfig { Id = "office", OuterCol = 1, OuterRow = 3, OuterCols = 6, OuterRows = 4 };
            var fTools = new FenceConfig { Id = "tools", OuterCol = 5, OuterRow = 1, OuterCols = 8, OuterRows = 5 };
            var fAi = new FenceConfig { Id = "ai", OuterCol = 6, OuterRow = 4, OuterCols = 8, OuterRows = 3 };
            var fDev = new FenceConfig { Id = "dev", OuterCol = 13, OuterRow = 4, OuterCols = 6, OuterRows = 3 };
            var layout = new[] { fNet, fOffice, fTools, fAi, fDev };
            // Include member icons of AI (12,5) and tools (6,2) in otherIconCells to confirm fence members never leak into loose-icon compaction!
            var memberIconPts = new[] { new Point(6, 2), new Point(12, 5) };
            FenceManager.GetAdaptiveHorizontalCompact(layout, fNet.Id, fNet.OuterCol, fNet.OuterRow, fNet.OuterCols, fNet.OuterRows,
                realAreas, realMetrics, memberIconPts, out cL, out cR);
            Check(!cL && cR, "Left-top fence flush with dragged tools must compact its right edge.");
            FenceManager.GetAdaptiveHorizontalCompact(layout, fOffice.Id, fOffice.OuterCol, fOffice.OuterRow, fOffice.OuterCols, fOffice.OuterRows,
                realAreas, realMetrics, memberIconPts, out cL, out cR);
            Check(!cL && cR, "Left-bottom fence flush with dragged tools must compact its right edge.");
            FenceManager.GetAdaptiveHorizontalCompact(layout, fAi.Id, fAi.OuterCol, fAi.OuterRow, fAi.OuterCols, fAi.OuterRows,
                realAreas, realMetrics, memberIconPts, out cL, out cR);
            Check(!cL && !cR, "Bottom-right AI overlapped by dragged tools must NOT falsely squeeze its left edge!");
            FenceManager.GetAdaptiveHorizontalCompact(layout, fTools.Id, fTools.OuterCol, fTools.OuterRow, fTools.OuterCols, fTools.OuterRows,
                realAreas, realMetrics, memberIconPts, out cL, out cR);
            Check(cL && !cR, "Dragged tools must compact left (flush with net/office) but MUST NOT falsely compact right due to overlapping AI or AI's member icon!");

            // Mirror case: tools dragged 1 col right (7,1,8x5 -> overlapping AI on left, flush with dev on right!)
            var fToolsRight = new FenceConfig { Id = "tools", OuterCol = 7, OuterRow = 1, OuterCols = 8, OuterRows = 5 };
            var layoutRight = new[] { fNet, fOffice, fToolsRight, fAi, fDev };
            var aiLeftMember = new[] { new Point(7, 5) };
            FenceManager.GetAdaptiveHorizontalCompact(layoutRight, fAi.Id, fAi.OuterCol, fAi.OuterRow, fAi.OuterCols, fAi.OuterRows,
                realAreas, realMetrics, aiLeftMember, out cL, out cR);
            Check(!cL && !cR, "Overlapped AI must NOT falsely squeeze its right edge when tools overlaps cols 8..12.");
            FenceManager.GetAdaptiveHorizontalCompact(layoutRight, fToolsRight.Id, fToolsRight.OuterCol, fToolsRight.OuterRow, fToolsRight.OuterCols, fToolsRight.OuterRows,
                realAreas, realMetrics, aiLeftMember, out cL, out cR);
            Check(!cL && cR, "Dragged tools overlapping AI on left & flush with dev on right must compact ONLY its right edge.");
            FenceManager.GetAdaptiveHorizontalCompact(layoutRight, fDev.Id, fDev.OuterCol, fDev.OuterRow, fDev.OuterCols, fDev.OuterRows,
                realAreas, realMetrics, aiLeftMember, out cL, out cR);
            Check(cL && !cR, "Dev fence strictly flush on right of tools must compact its left edge.");

            // Fully overlapped left neighbors: tools dragged to col 4 (inner 5..10) overlaps net/office AND AI -> NONE compact!
            var fToolsOverlapAll = new FenceConfig { Id = "tools", OuterCol = 4, OuterRow = 1, OuterCols = 8, OuterRows = 5 };
            var layoutAll = new[] { fNet, fOffice, fToolsOverlapAll, fAi };
            FenceManager.GetAdaptiveHorizontalCompact(layoutAll, fNet.Id, fNet.OuterCol, fNet.OuterRow, fNet.OuterCols, fNet.OuterRows,
                realAreas, realMetrics, new Point[0], out cL, out cR);
            Check(!cL && !cR, "Overlapping net by 1 inner col must NOT compact net's right edge.");
            FenceManager.GetAdaptiveHorizontalCompact(layoutAll, fToolsOverlapAll.Id, fToolsOverlapAll.OuterCol, fToolsOverlapAll.OuterRow, fToolsOverlapAll.OuterCols, fToolsOverlapAll.OuterRows,
                realAreas, realMetrics, new Point[0], out cL, out cR);
            Check(!cL && !cR, "Card overlapping neighbors on both sides must NOT falsely compact either side.");

            // Genuine loose desktop icon at (6, 5) next to AI (when tools is not covering col 6) MUST still compact AI's left edge!
            FenceManager.GetAdaptiveHorizontalCompact(new[] { fNet, fOffice, fAi }, fAi.Id, fAi.OuterCol, fAi.OuterRow, fAi.OuterCols, fAi.OuterRows,
                realAreas, realMetrics, new[] { new Point(6, 5) }, out cL, out cR);
            Check(cL && !cR, "Genuine loose unowned desktop icon in col 6 beside AI must still trigger AI compactLeft.");

            int seamX = realMetrics.OriginX + 7 * realMetrics.CellWidth;
            int hhFlushA, hhFlushB, hhSandwiched;
            Rectangle flushA = FenceChromeForm.ComputeGridBounds(1, 0, 7, 4, realMetrics, 1f, realWork, out hhFlushA, false, true);
            Rectangle flushB = FenceChromeForm.ComputeGridBounds(6, 0, 6, 4, realMetrics, 1f, realWork, out hhFlushB, true, false);
            Check(flushA.Right == seamX && flushB.Left == seamX && !flushA.IntersectsWith(flushB) &&
                  flushA.Left == realMetrics.OriginX + 2 * realMetrics.CellWidth - 24 &&
                  flushB.Right == realMetrics.OriginX + 11 * realMetrics.CellWidth + 24,
                "Flush side-by-side frames must compact at seamX (zero overlap) while keeping empty outer sides spacious. Got A=" + flushA + " B=" + flushB);
            Rectangle sandwiched = FenceChromeForm.ComputeGridBounds(6, 0, 3, 3, realMetrics, 1f, realWork, out hhSandwiched, true, true);
            Check(sandwiched.Left == seamX && sandwiched.Right == seamX + realMetrics.CellWidth,
                "A 3x3 fence compacted on both sides must stay strictly within [seamL, seamR]. Got " + sandwiched);

            bool found;
            Point origin = FenceManager.FindNearestNonOverlappingOrigin(null, null, -6, -2, 3, 3, 4, 2, areas, metrics, 1f, out found);
            Check(found && origin == new Point(-6, -2), "A negative grid position must survive placement.");
            origin = FenceManager.FindNearestNonOverlappingOrigin(null, null, 0, 0, 3, 3, -6, -2, areas, metrics, 1f, out found);
            Check(found && origin == new Point(1, 1), "Dragging to a gap must clamp to the nearest working area (tucked at left edge col 1 -> inner col 2). Got " + origin);
            var blocker = new FenceConfig { OuterCol = 1, OuterRow = 1, OuterCols = 9, OuterRows = 7 };
            origin = FenceManager.FindNearestNonOverlappingOrigin(new[] { blocker }, null, 2, 1, 3, 3, 2, 1, areas, metrics, 1f, out found);
            Check(found && MonitorGrid.ContainsFence(left, new Rectangle(origin, new Size(3, 3)), areas), "Placement must continue on another monitor when a monitor is full.");

            Point cell;
            var used = new HashSet<long>();
            bool free = FenceManager.FindNearestFreeOutsideCell(new[] { blocker }, new Point(17, 129), areas, metrics, used, out cell);
            Check(free && cell == new Point(-2, 1), "Outside icon placement must skip the gap and all occupied fences.");
            used.Add(((long)cell.X << 32) | (uint)cell.Y);
            free = FenceManager.FindNearestFreeOutsideCell(new[] { blocker }, new Point(17, 129), areas, metrics, used, out cell);
            Check(free && left.Contains(cell) && cell != new Point(-2, 1), "Outside placement must skip occupied negative cells.");

            var offscreen = new FenceConfig { OuterCol = 100, OuterRow = -100, OuterCols = 10, OuterRows = 5 };
            var placed = new FenceConfig { OuterCol = 2, OuterRow = 1, OuterCols = 3, OuterRows = 3 };
            bool changed = FenceManager.FitExistingFences(new[] { offscreen, placed }, new[] { right }, metrics, 1f);
            Check(changed && MonitorGrid.ContainsFence(right, new Rectangle(offscreen.OuterCol, offscreen.OuterRow, offscreen.OuterCols, offscreen.OuterRows)),
                "A disconnected monitor must bring even an oversized fence into a real work area.");
            Check(placed.OuterCol == 2 && placed.OuterRow == 1, "Repair must retain valid fences already on a connected monitor.");
            Check(!FenceManager.ZonesOverlap(offscreen.OuterCol, offscreen.OuterRow, offscreen.OuterCols, offscreen.OuterRows,
                placed.OuterCol, placed.OuterRow, placed.OuterCols, placed.OuterRows, metrics, 1f), "Repaired fences must use available free space.");
            Check(!FenceManager.FitExistingFences(new[] { offscreen, placed }, new[] { right }, metrics, 1f), "A stable layout must not dirty the settings file.");
            var lone = new FenceConfig { OuterCol = -50, OuterRow = 0, OuterCols = 4, OuterRows = 4 };
            Check(FenceManager.FitExistingFences(new[] { lone }, new[] { right }, metrics, 1f) &&
                MonitorGrid.ContainsFence(right, new Rectangle(lone.OuterCol, lone.OuterRow, lone.OuterCols, lone.OuterRows)), "A single disconnected fence must be repaired.");

            var wide = new FenceConfig { OuterCol = 20, OuterRow = 2, OuterCols = 10, OuterRows = 4 };
            for (int i = 0; i < 16; i++) wide.MemberIconIds.Add("item-" + i);
            var portrait = new Rectangle(-8, -6, 5, 12);
            FenceManager.FitExistingFences(new[] { wide }, new[] { portrait }, metrics, 1f);
            Check(MonitorGrid.ContainsFence(portrait, new Rectangle(wide.OuterCol, wide.OuterRow, wide.OuterCols, wide.OuterRows)) &&
                (wide.OuterRows - 2) * (wide.OuterCols - 2) >= 16, "Rotating a monitor must preserve member capacity when space is available.");
            int headerHeight;
            Rectangle frame = FenceChromeForm.ComputeGridBounds(-4, -2, 3, 3,
                new DesktopGridMetrics { CellWidth = 40, CellHeight = 40 }, 2f, out headerHeight);
            Check(new Rectangle(-160, -80, 120, 120).Contains(frame), "The rendered frame must stay in its reserved cells on small grids.");
        }
    }
}
