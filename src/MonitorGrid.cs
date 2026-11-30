using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace DeskFences
{
    internal static class MonitorGrid
    {
        internal static Rectangle FromWorkArea(Rectangle work, DesktopGridMetrics metrics)
        {
            int cw = Math.Max(1, metrics.CellWidth);
            int ch = Math.Max(1, metrics.CellHeight);
            int left = (int)Math.Ceiling((work.Left - (double)metrics.OriginX) / cw);
            int top = (int)Math.Ceiling((work.Top - (double)metrics.OriginY) / ch);
            int right = (int)Math.Floor((work.Right - (double)metrics.OriginX) / cw);
            int bottom = (int)Math.Floor((work.Bottom - (double)metrics.OriginY) / ch);
            return new Rectangle(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
        }

        internal static Rectangle[] GetAreas(DesktopGridMetrics metrics)
        {
            return Screen.AllScreens.Select(s => FromWorkArea(s.WorkingArea, metrics)).ToArray();
        }

        /// <summary>
        /// Valid outer-grid bounds for a fence on monitor <paramref name="area"/>:
        /// - Left/Right may extend 1 virtual border column into the screen edge margin when no adjacent
        ///   monitor directly abuts that grid seam with zero gap column, freeing col 0 and the last column.
        /// - Bottom may extend 1 virtual border row into the blank margin below the last icon row when no
        ///   monitor directly abuts below with zero gap row, freeing the bottom-most icon row.
        /// - Top stays strictly at <c>area.Top</c> so the title bar always stays inside the working area.
        /// Every inner icon cell of a valid fence still remains strictly inside <paramref name="area"/>.
        /// </summary>
        internal static Rectangle FenceOuterBounds(Rectangle area, Rectangle[] allAreas = null)
        {
            if (area.Width <= 0 || area.Height <= 0) return Rectangle.Empty;
            bool flushLeftNeighbor = false;
            bool flushRightNeighbor = false;
            bool flushBottomNeighbor = false;
            if (allAreas != null && allAreas.Length > 1)
            {
                foreach (Rectangle other in allAreas)
                {
                    if (other == area || other.Width <= 0 || other.Height <= 0) continue;
                    bool shareY = other.Top < area.Bottom && area.Top < other.Bottom;
                    bool shareX = other.Left < area.Right && area.Left < other.Right;
                    if (shareY && other.Right == area.Left) flushLeftNeighbor = true;
                    if (shareY && other.Left == area.Right) flushRightNeighbor = true;
                    if (shareX && other.Top == area.Bottom) flushBottomNeighbor = true;
                }
            }
            int left = flushLeftNeighbor ? area.Left : area.Left - 1;
            int right = flushRightNeighbor ? area.Right : area.Right + 1;
            int bottom = flushBottomNeighbor ? area.Bottom : area.Bottom + 1;
            return Rectangle.FromLTRB(left, area.Top, right, bottom);
        }

        internal static bool ContainsFence(Rectangle area, Rectangle fenceOuter, Rectangle[] allAreas = null)
        {
            if (fenceOuter.Width < 3 || fenceOuter.Height < 3) return false;
            return FenceOuterBounds(area, allAreas).Contains(fenceOuter);
        }

        internal static Point ClampOrigin(Rectangle area, Point desired, Size size, Rectangle[] allAreas = null)
        {
            Rectangle fb = FenceOuterBounds(area, allAreas);
            return new Point(Math.Max(fb.Left, Math.Min(fb.Right - size.Width, desired.X)),
                             Math.Max(fb.Top, Math.Min(fb.Bottom - size.Height, desired.Y)));
        }

        internal static Rectangle Resize(Rectangle start, Rectangle area, int dx, int dy,
            bool moveLeft, bool moveTop, bool moveRight, bool moveBottom, Rectangle[] allAreas = null,
            int minCols = 3, int minRows = 3)
        {
            Rectangle fb = FenceOuterBounds(area, allAreas);
            int targetMinW = Math.Min(Math.Max(3, fb.Width), Math.Max(3, minCols));
            int targetMinH = Math.Min(Math.Max(3, fb.Height), Math.Max(3, minRows));
            int minW = start.Width >= targetMinW ? targetMinW : Math.Max(3, start.Width);
            int minH = start.Height >= targetMinH ? targetMinH : Math.Max(3, start.Height);
            int left = moveLeft ? Math.Max(fb.Left, Math.Min(start.Right - minW, start.Left + dx)) : start.Left;
            int top = moveTop ? Math.Max(fb.Top, Math.Min(start.Bottom - minH, start.Top + dy)) : start.Top;
            int right = moveRight ? Math.Min(fb.Right, Math.Max(start.Left + minW, start.Right + dx)) : start.Right;
            int bottom = moveBottom ? Math.Min(fb.Bottom, Math.Max(start.Top + minH, start.Bottom + dy)) : start.Bottom;
            return Rectangle.FromLTRB(left, top, right, bottom);
        }

        internal static float GetDpiScaleForCell(int col, int row, DesktopGridMetrics metrics)
        {
            int px = metrics.OriginX + col * Math.Max(1, metrics.CellWidth);
            int py = metrics.OriginY + row * Math.Max(1, metrics.CellHeight);
            return NativeMethods.GetDpiScaleForPoint(new Point(px, py));
        }

        // Prefer a monitor where the requested size fits, then the closest position in pixels.
        // When the requested size exceeds every monitor, retain as much of the fence as possible.
        internal static Rectangle BestArea(Rectangle[] areas, Point desired, Size size, DesktopGridMetrics metrics)
        {
            Rectangle best = Rectangle.Empty;
            long bestCells = -1;
            double bestDistance = double.MaxValue;
            foreach (Rectangle area in areas)
            {
                Rectangle fb = FenceOuterBounds(area, areas);
                if (fb.Width < 3 || fb.Height < 3) continue;
                var fitted = new Size(Math.Min(fb.Width, size.Width), Math.Min(fb.Height, size.Height));
                long cells = (long)fitted.Width * fitted.Height;
                Point origin = ClampOrigin(area, desired, fitted, areas);
                double dx = (origin.X - (double)desired.X) * Math.Max(1, metrics.CellWidth);
                double dy = (origin.Y - (double)desired.Y) * Math.Max(1, metrics.CellHeight);
                double distance = dx * dx + dy * dy;
                if (cells > bestCells || (cells == bestCells && distance < bestDistance))
                {
                    best = area;
                    bestCells = cells;
                    bestDistance = distance;
                }
            }
            return best;
        }
    }
}
