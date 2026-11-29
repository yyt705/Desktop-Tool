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

            // ComputeGridBounds must be 100% uniform everywhere (mid-screen, monitor left/right/bottom edges,
            // and flush side-by-side neighbors) — NEVER wide when standalone and squished only when squeezed!
            var realMetrics = new DesktopGridMetrics { CellWidth = 75, CellHeight = 98, OriginX = 2, OriginY = 6 };
            var realWork = new Rectangle(0, 0, 2560, 1392); // 2560x1440 monitor with 48px taskbar (34 cols: 0..33, 14 rows: 0..13)
            int hhMid, hhBot, hhNoClamp, hhLeft, hhRight, hhCorner;
            Rectangle midBounds = FenceChromeForm.ComputeGridBounds(14, 5, 7, 5, realMetrics, 1f, realWork, out hhMid);
            Rectangle midNoClamp = FenceChromeForm.ComputeGridBounds(14, 5, 7, 5, realMetrics, 1f, out hhNoClamp);
            Check(midBounds == midNoClamp && midBounds.Width == 5 * realMetrics.CellWidth,
                "Mid-screen fence bounds must align strictly to its inner columns with identical width. Got " + midBounds);
            Rectangle leftBounds = FenceChromeForm.ComputeGridBounds(-1, 5, 7, 5, realMetrics, 1f, realWork, out hhLeft);
            Check(leftBounds.Left == realMetrics.OriginX && leftBounds.Width == midBounds.Width,
                "Left-edge fence must keep exact identical width without squishing. Got " + leftBounds);
            Rectangle rightBounds = FenceChromeForm.ComputeGridBounds(28, 5, 7, 5, realMetrics, 1f, realWork, out hhRight);
            Check(rightBounds.Right == realMetrics.OriginX + 34 * realMetrics.CellWidth && rightBounds.Right <= realWork.Right - 2 &&
                  rightBounds.Width == midBounds.Width,
                "Right-edge fence must keep exact identical width without squishing. Got " + rightBounds);
            Rectangle botBounds = FenceChromeForm.ComputeGridBounds(14, 10, 7, 5, realMetrics, 1f, realWork, out hhBot);
            Check(botBounds.Bottom == realWork.Bottom - 2 && botBounds.Height == midBounds.Height &&
                  botBounds.Bottom > realMetrics.OriginY + 14 * realMetrics.CellHeight,
                "Bottom-row fence must fit above the taskbar with exact identical height (no bottom squishing). Got " + botBounds);
            Rectangle cornerBounds = FenceChromeForm.ComputeGridBounds(-1, 10, 3, 3, realMetrics, 1f, realWork, out hhCorner);
            Check(cornerBounds.Left == realMetrics.OriginX && cornerBounds.Width == realMetrics.CellWidth && cornerBounds.Bottom <= realWork.Bottom - 2,
                "A 3x3 corner fence must stay strictly 1 cell wide without bleeding into neighboring columns. Got " + cornerBounds);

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

            int seamX = realMetrics.OriginX + 7 * realMetrics.CellWidth;
            int hhFlushA, hhFlushB, hhSandwiched;
            Rectangle flushA = FenceChromeForm.ComputeGridBounds(1, 0, 7, 4, realMetrics, 1f, realWork, out hhFlushA);
            Rectangle flushB = FenceChromeForm.ComputeGridBounds(6, 0, 6, 4, realMetrics, 1f, realWork, out hhFlushB);
            Check(flushA.Right == seamX && flushB.Left == seamX && !flushA.IntersectsWith(flushB) &&
                  flushA.Width == 5 * realMetrics.CellWidth && flushB.Width == 4 * realMetrics.CellWidth,
                "Flush side-by-side frames must meet cleanly at exact seamX with zero overlap and unchanged widths. Got A=" + flushA + " B=" + flushB);
            Rectangle sandwiched = FenceChromeForm.ComputeGridBounds(6, 0, 3, 3, realMetrics, 1f, realWork, out hhSandwiched);
            Check(sandwiched.Left == seamX && sandwiched.Right == seamX + realMetrics.CellWidth,
                "A 3x3 fence must always span exactly [seamL, seamR] whether alone or sandwiched. Got " + sandwiched);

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
