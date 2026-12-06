using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace DeskFences
{
    internal static class NativeMoveTests
    {
        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        // Genuine disposable PIDLs, independently controlled Explorer positions and batch results.
        private sealed class Folder : DesktopShellView.IFolderView
        {
            [DllImport("shell32.dll")]
            private static extern int SHGetNameFromIDList(IntPtr pidl, uint format, out IntPtr name);

            internal readonly MembershipTests.Folder ItemsByIndex = new MembershipTests.Folder();
            internal readonly Dictionary<string, Point> Locations = new Dictionary<string, Point>();
            internal readonly List<string[]> Batches = new List<string[]>();
            internal int ApplyCount = int.MaxValue;
            internal Action AfterBatch;

            private static string Name(IntPtr pidl)
            {
                IntPtr name;
                Marshal.ThrowExceptionForHR(SHGetNameFromIDList(pidl, 0x80028000, out name));
                try { return Marshal.PtrToStringUni(name); }
                finally { Marshal.FreeCoTaskMem(name); }
            }

            public int Item(int index, out IntPtr pidl) { return ItemsByIndex.Item(index, out pidl); }
            public int ItemCount(uint flags, out int count) { return ItemsByIndex.ItemCount(flags, out count); }
            public int GetItemPosition(IntPtr pidl, out NativeMethods.POINT point)
            {
                var pos = Locations[Name(pidl)];
                point = new NativeMethods.POINT { X = pos.X, Y = pos.Y };
                return 0;
            }
            public int SelectAndPositionItems(uint count, IntPtr[] ids, NativeMethods.POINT[] points, uint flags)
            {
                Check(flags == 0x80000080u && ids.Length == points.Length, "Preserve selection in group moves.");
                string[] names = ids.Select(Name).ToArray();
                Batches.Add(names);
                for (int i = 0; i < Math.Min(names.Length, ApplyCount); i++)
                    Locations[names[i]] = new Point(points[i].X, points[i].Y);
                ApplyCount = int.MaxValue;
                if (AfterBatch != null) AfterBatch();
                return 0;
            }
            public void GetCurrentViewMode() { throw new NotSupportedException(); }
            public void SetCurrentViewMode() { throw new NotSupportedException(); }
            public void GetFolder() { throw new NotSupportedException(); }
            public void Items() { throw new NotSupportedException(); }
            public void GetSelectionMarkedItem() { throw new NotSupportedException(); }
            public void GetFocusedItem() { throw new NotSupportedException(); }
            public void GetSpacing() { throw new NotSupportedException(); }
            public void GetDefaultSpacing() { throw new NotSupportedException(); }
            public void GetAutoArrange() { throw new NotSupportedException(); }
            public void SelectItem() { throw new NotSupportedException(); }
        }

        internal static void Run(string dir)
        {
            var files = new[] { "moving-1", "moving-2", "stationary" }
                .Select(name => Path.Combine(dir, name + ".txt")).ToArray();
            var positions = new[] { new Point(10, 10), new Point(10, 90), new Point(330, 90) };
            var folder = new Folder();
            folder.ItemsByIndex.Files = (string[])files.Clone();
            var all = new List<DesktopIconInfo>();
            var grid = new DesktopGridMetrics { CellWidth = 80, CellHeight = 80 };
            using (var view = new DesktopShellView(folder))
            {
                for (int i = 0; i < files.Length; i++)
                {
                    File.WriteAllText(files[i], "drag test");
                    folder.Locations[files[i]] = positions[i];
                    string id, path;
                    Check(view.ReadItem(i, positions[i], out id, out path), "Read original Shell identities.");
                    all.Add(new DesktopIconInfo { Identity = id, ClientPosition = positions[i],
                        ScreenBounds = new Rectangle(positions[i], new Size(48, 60)) });
                }
                var members = all.Take(2).ToList();
                bool current = true;
                Func<int, int, bool> step = (previous, next) => view.TryMoveFenceMembers(all,
                    members, grid, new Point(previous, 0), new Point(next, 0), () => current);

                Array.Reverse(folder.ItemsByIndex.Files);
                Check(step(0, 80) && folder.Batches.Count == 1 && folder.Batches[0].SequenceEqual(files.Take(2)),
                    "A complete group must move in one PIDL batch after index reordering.");
                // Verify ±2px DPI grid-snap rounding by Explorer is accepted without rolling back.
                folder.Locations[files[0]] = new Point(92, 11);
                Check(step(80, 160) && folder.Batches.Count == 2 && folder.Locations[files[0]] == new Point(170, 10),
                    "A small Explorer snap-to-grid rounding adjustment must not roll back a valid step.");
                Check(step(160, 80) && folder.Batches.Count == 3, "Returning from the rounded step must succeed.");
                Check(!step(0, 160) && folder.Batches.Count == 3, "A stale source reference must prevent a write.");
                folder.Locations[files[2]] = new Point(170, 90);
                Check(!step(80, 160) && folder.Batches.Count == 3, "Check an outsider's live occupied cell before dispatch.");
                var unusualLabel = all[2];
                unusualLabel.ScreenBounds.Offset(-60, 0);
                all[2] = unusualLabel;
                Check(!step(80, 160) && folder.Batches.Count == 3,
                    "An outsider with an unusually wide label must still protect its exact native position.");
                folder.Locations[files[2]] = positions[2];
                folder.ApplyCount = 1;
                Check(!step(80, 160) && folder.Locations[files[0]] == new Point(90, 10) &&
                    folder.Locations[files[1]] == new Point(90, 90), "A partial move must restore the last confirmed step.");
                Check(folder.Batches.All(batch => batch.All(name => files.Take(2).Contains(name))) &&
                    folder.Locations[files[2]] == positions[2], "Compensation must preserve every nonmember.");
                folder.ApplyCount = 0;
                int before = folder.Batches.Count;
                Check(!step(80, 160) && folder.Batches.Count == before + 2,
                    "An accepted but deferred batch requires a compensating request for its old positions.");
                folder.AfterBatch = () => current = false;
                folder.ApplyCount = 1;
                before = folder.Batches.Count;
                Check(!step(80, 160) && folder.Batches.Count == before + 1,
                    "A replaced Explorer view must receive no rollback or further writes.");
                folder.AfterBatch = null;
                current = true;
                folder.Locations[files[0]] = new Point(90, 10);
                folder.AfterBatch = delegate
                {
                    folder.AfterBatch = null;
                    File.Move(files[1], Path.Combine(dir, "native-replaced-original.txt"));
                    File.WriteAllText(files[1], "new file in old location");
                };
                before = folder.Batches.Count;
                Check(!step(80, 160) && folder.Locations[files[0]] == new Point(90, 10) &&
                    folder.Batches.Skip(before + 1).All(batch => !batch.Contains(files[1])),
                    "A file replaced during dispatch cannot confirm a move or receive a rollback.");
                folder.Locations[files[1]] = new Point(90, 90);
                before = folder.Batches.Count;
                Check(!step(80, 160) && folder.Batches.Count == before,
                    "A replacement member must prevent the entire native batch, including earlier valid members.");
            }

            CheckCollisionFreeOrderingAndSelfHealing(dir);
        }

        // Simulates Windows 11 Explorer CDefView's sequential collision-bouncing behavior inside
        // IFolderView::SelectAndPositionItems: if an item is moved onto a cell currently occupied
        // by another item (or in CDefView's persisted slot map), CDefView bounces it to a nearby free cell!
        private sealed class CollisionBouncingFolder : DesktopShellView.IFolderView
        {
            [DllImport("shell32.dll")]
            private static extern int SHGetNameFromIDList(IntPtr pidl, uint format, out IntPtr name);

            internal readonly MembershipTests.Folder ItemsByIndex = new MembershipTests.Folder();
            internal readonly Dictionary<string, Point> Locations = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
            internal readonly Dictionary<string, Point> PersistedSlots = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
            internal int DispatchCount;
            internal int BounceCount;
            internal DesktopGridMetrics Grid;

            private static string Name(IntPtr pidl)
            {
                IntPtr name;
                Marshal.ThrowExceptionForHR(SHGetNameFromIDList(pidl, 0x80028000, out name));
                try { return Marshal.PtrToStringUni(name); }
                finally { Marshal.FreeCoTaskMem(name); }
            }

            private Point CellOf(Point pt)
            {
                int col = (int)Math.Floor((pt.X - Grid.OriginX + Grid.CellWidth * 0.5) / Grid.CellWidth);
                int row = (int)Math.Floor((pt.Y - Grid.OriginY + Grid.CellHeight * 0.5) / Grid.CellHeight);
                return new Point(col, row);
            }

            private Point FindFreeBouncePoint(string movingName)
            {
                var used = new HashSet<Point>();
                foreach (var kv in Locations)
                    if (!string.Equals(kv.Key, movingName, StringComparison.OrdinalIgnoreCase))
                        used.Add(CellOf(kv.Value));
                for (int r = 0; r < 12; r++)
                {
                    for (int c = 12; c < 24; c++)
                    {
                        var cell = new Point(c, r);
                        if (!used.Contains(cell))
                            return new Point(Grid.OriginX + c * Grid.CellWidth + 8, Grid.OriginY + r * Grid.CellHeight + 8);
                    }
                }
                return new Point(Grid.OriginX + 18 * Grid.CellWidth + 8, Grid.OriginY + 8);
            }

            public int Item(int index, out IntPtr pidl) { return ItemsByIndex.Item(index, out pidl); }
            public int ItemCount(uint flags, out int count) { return ItemsByIndex.ItemCount(flags, out count); }
            public int GetItemPosition(IntPtr pidl, out NativeMethods.POINT point)
            {
                var pos = Locations[Name(pidl)];
                point = new NativeMethods.POINT { X = pos.X, Y = pos.Y };
                return 0;
            }
            public int SelectAndPositionItems(uint count, IntPtr[] ids, NativeMethods.POINT[] points, uint flags)
            {
                DispatchCount++;
                for (int i = 0; i < count; i++)
                {
                    string name = Name(ids[i]);
                    Point dst = new Point(points[i].X, points[i].Y);
                    Point dstCell = CellOf(dst);
                    bool occupied = false;
                    foreach (var kv in Locations)
                    {
                        if (!string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase) && CellOf(kv.Value) == dstCell)
                        {
                            occupied = true;
                            break;
                        }
                    }
                    if (!occupied && PersistedSlots.Count > 0)
                    {
                        foreach (var kv in PersistedSlots)
                        {
                            if (!string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase) && CellOf(kv.Value) == dstCell)
                            {
                                occupied = true;
                                break;
                            }
                        }
                    }
                    if (occupied)
                    {
                        BounceCount++;
                        Point bounced = FindFreeBouncePoint(name);
                        Locations[name] = bounced;
                        if (PersistedSlots.Count > 0) PersistedSlots[name] = bounced;
                    }
                    else
                    {
                        Locations[name] = dst;
                        if (PersistedSlots.Count > 0) PersistedSlots[name] = dst;
                    }
                }
                return 0;
            }
            public void GetCurrentViewMode() { throw new NotSupportedException(); }
            public void SetCurrentViewMode() { throw new NotSupportedException(); }
            public void GetFolder() { throw new NotSupportedException(); }
            public void Items() { throw new NotSupportedException(); }
            public void GetSelectionMarkedItem() { throw new NotSupportedException(); }
            public void GetFocusedItem() { throw new NotSupportedException(); }
            public void GetSpacing() { throw new NotSupportedException(); }
            public void GetDefaultSpacing() { throw new NotSupportedException(); }
            public void GetAutoArrange() { throw new NotSupportedException(); }
            public void SelectItem() { throw new NotSupportedException(); }
        }

        private static void CheckCollisionFreeOrderingAndSelfHealing(string dir)
        {
            string subDir = Path.Combine(dir, "collision_free");
            Directory.CreateDirectory(subDir);
            const int cell = 80;
            var grid = new DesktopGridMetrics { OriginX = 0, OriginY = 0, CellWidth = cell, CellHeight = cell };
            Func<int, int, Point> ptOf = (c, r) => new Point(c * cell + 8, r * cell + 8);

            // 17 compact members + 3 outsiders = 20 real files
            var files = new string[20];
            for (int i = 0; i < files.Length; i++)
            {
                files[i] = Path.Combine(subDir, "cf_" + i.ToString("D2") + ".txt");
                File.WriteAllText(files[i], "cf-" + i);
            }

            var folder = new CollisionBouncingFolder { Grid = grid };
            folder.ItemsByIndex.Files = (string[])files.Clone();
            var ids = new string[files.Length];

            // Initial layout: 17 members in 6x3 compact inner (cols 1..6, rows 1..3), outsiders at (7,1), (8,1), (9,1)
            for (int i = 0; i < 17; i++)
                folder.Locations[files[i]] = ptOf(1 + (i % 6), 1 + (i / 6));
            folder.Locations[files[17]] = ptOf(7, 1);
            folder.Locations[files[18]] = ptOf(8, 1);
            folder.Locations[files[19]] = ptOf(9, 1);

            using (var view = new DesktopShellView(folder))
            {
                for (int i = 0; i < files.Length; i++)
                {
                    string id, path;
                    Check(view.ReadItem(i, folder.Locations[files[i]], out id, out path), "Read shell identity for cf_" + i);
                    ids[i] = id;
                }

                // Case 1: 17-icon compact SHRINK (6 cols -> 5 cols): forward input order 5..16 would collide every icon in CDefView!
                var shrinkMoves = new List<KeyValuePair<string, Point>>();
                for (int i = 5; i < 17; i++)
                    shrinkMoves.Add(new KeyValuePair<string, Point>(ids[i], ptOf(1 + (i % 5), 1 + (i / 5))));
                folder.DispatchCount = 0;
                folder.BounceCount = 0;
                view.Move(shrinkMoves, grid);
                Check(folder.DispatchCount == 1 && folder.BounceCount == 0,
                    string.Format("Compact 6->5 shrink must land in 1 pass with ZERO bounces! dispatches={0} bounces={1}",
                        folder.DispatchCount, folder.BounceCount));
                for (int i = 0; i < 17; i++)
                    Check(folder.Locations[files[i]] == ptOf(1 + (i % 5), 1 + (i / 5)),
                        "Member " + i + " landed at wrong cell after compact shrink: " + folder.Locations[files[i]]);

                // Case 2: 17-icon compact EXPAND (5 cols -> 6 cols) with stale CDefView PersistedSlots
                // (simulates LVM_SETITEMPOSITION32 having moved live coordinates while CDefView still holds pre-animation slots!)
                folder.PersistedSlots.Clear();
                var expandLogicalStarts = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
                var expandMoves = new List<KeyValuePair<string, Point>>();
                for (int i = 5; i < 17; i++)
                {
                    Point startPt = folder.Locations[files[i]];
                    folder.PersistedSlots[files[i]] = startPt;
                    expandLogicalStarts[ids[i]] = startPt;
                    Point dstPt = ptOf(1 + (i % 6), 1 + (i / 6));
                    // Simulate live SysListView32 already having slid icons directly to dstPt before COM commit
                    folder.Locations[files[i]] = dstPt;
                    expandMoves.Add(new KeyValuePair<string, Point>(ids[i], dstPt));
                }
                // Feed moves in REVERSE order (which would collide head-on against PersistedSlots on expand!)
                expandMoves.Reverse();
                folder.DispatchCount = 0;
                folder.BounceCount = 0;
                view.Move(expandMoves, grid, expandLogicalStarts);
                Check(folder.DispatchCount == 1 && folder.BounceCount == 0,
                    string.Format("Compact 5->6 expand with stale persisted CDefView slots must land in 1 pass with ZERO bounces! dispatches={0} bounces={1}",
                        folder.DispatchCount, folder.BounceCount));
                for (int i = 0; i < 17; i++)
                    Check(folder.Locations[files[i]] == ptOf(1 + (i % 6), 1 + (i / 6)),
                        "Member " + i + " landed at wrong cell after compact expand: " + folder.Locations[files[i]]);
                folder.PersistedSlots.Clear();

                // Case 3: Multi-outsider chain (O0@(7,1)->(8,1), O1@(8,1)->(9,1), O2@(9,1)->(10,1))
                // + simultaneous member move into (7,1) in worst-case input order!
                var chainMoves = new List<KeyValuePair<string, Point>>
                {
                    new KeyValuePair<string, Point>(ids[16], ptOf(7, 1)),
                    new KeyValuePair<string, Point>(ids[17], ptOf(8, 1)),
                    new KeyValuePair<string, Point>(ids[18], ptOf(9, 1)),
                    new KeyValuePair<string, Point>(ids[19], ptOf(10, 1))
                };
                folder.DispatchCount = 0;
                folder.BounceCount = 0;
                view.Move(chainMoves, grid);
                Check(folder.DispatchCount == 1 && folder.BounceCount == 0 &&
                      folder.Locations[files[16]] == ptOf(7, 1) &&
                      folder.Locations[files[17]] == ptOf(8, 1) &&
                      folder.Locations[files[18]] == ptOf(9, 1) &&
                      folder.Locations[files[19]] == ptOf(10, 1),
                    "Multi-outsider shift chain + member move must topologically vacate in 1 pass with ZERO bounces!");

                // Case 4: True cyclic swaps (2-cycle A<->B and 3-cycle X->Y->Z->X) MUST self-heal automatically!
                var swap2 = new List<KeyValuePair<string, Point>>
                {
                    new KeyValuePair<string, Point>(ids[17], ptOf(9, 1)),
                    new KeyValuePair<string, Point>(ids[18], ptOf(8, 1))
                };
                view.Move(swap2, grid);
                Check(folder.Locations[files[17]] == ptOf(9, 1) && folder.Locations[files[18]] == ptOf(8, 1),
                    "2-icon cyclic swap must self-heal to exact target cells!");

                var cycle3 = new List<KeyValuePair<string, Point>>
                {
                    new KeyValuePair<string, Point>(ids[17], ptOf(8, 1)),
                    new KeyValuePair<string, Point>(ids[18], ptOf(10, 1)),
                    new KeyValuePair<string, Point>(ids[19], ptOf(9, 1))
                };
                view.Move(cycle3, grid);
                Check(folder.Locations[files[17]] == ptOf(8, 1) &&
                      folder.Locations[files[18]] == ptOf(10, 1) &&
                      folder.Locations[files[19]] == ptOf(9, 1),
                    "3-icon cyclic permutation must self-heal cleanly to exact target cells!");
            }
        }
    }
}
