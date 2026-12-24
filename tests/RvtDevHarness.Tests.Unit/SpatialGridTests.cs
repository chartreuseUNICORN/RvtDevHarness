using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using RvtDevHarness.Graph;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The XY uniform grid behind <see cref="GraphStore.Overlaps"/> (WP-KG.2a). The grid only proposes
    /// candidates; the exact <see cref="Aabb.Intersects"/> test is the caller's, so these tests assert the
    /// candidate set (must contain every true intersection) and the Aabb predicate separately.
    /// </summary>
    [TestFixture]
    public class SpatialGridTests
    {
        private static Aabb Box(double x0, double y0, double z0, double x1, double y1, double z1) =>
            new Aabb(x0, y0, z0, x1, y1, z1);

        private static List<int> Candidates(SpatialGrid grid, Aabb q)
        {
            var slots = new List<int>();
            grid.Query(q, slots);
            slots.Sort();
            return slots;
        }

        private static List<int> Hits(SpatialGrid grid, IReadOnlyList<Aabb> boxes, Aabb q) =>
            Candidates(grid, q).Where(s => boxes[s].Intersects(q)).ToList();

        [Test]
        public void Finds_Overlap_AtSiteCoordinates()
        {
            var boxes = new List<Aabb>
            {
                Box(350000, 4500000, 0, 350002, 4500002, 3),
                Box(350010, 4500010, 0, 350012, 4500012, 3),
                Box(350100, 4500100, 0, 350102, 4500102, 3),
            };
            var grid = new SpatialGrid();
            grid.Rebuild(boxes);

            // Placement, not just hits: an origin fixed at 0 would push every site-coordinate box into the
            // overflow list, which still finds them.
            Assert.That(grid.OverflowCount, Is.EqualTo(0));
            Assert.That(grid.Count, Is.EqualTo(3));

            Assert.That(Hits(grid, boxes, Box(350001, 4500001, 1, 350005, 4500005, 2)), Is.EqualTo(new[] { 0 }));
            Assert.That(Hits(grid, boxes, Box(350011, 4500011, 1, 350011.5, 4500011.5, 2)), Is.EqualTo(new[] { 1 }));
            Assert.That(Hits(grid, boxes, Box(350050, 4500050, 0, 350051, 4500051, 3)), Is.Empty);
            Assert.That(Hits(grid, boxes, Box(349000, 4499000, 0, 351000, 4501000, 3)), Is.EqualTo(new[] { 0, 1, 2 }));
        }

        [Test]
        public void Finds_Overlap_NegativeCoordinates()
        {
            var boxes = new List<Aabb>
            {
                Box(-2000, -2000, -1, -1990, -1990, 1),
                Box(-1950, -1950, -1, -1940, -1940, 1),
                Box(-1905, -1905, -1, -1900, -1900, 1),
            };
            var grid = new SpatialGrid();
            grid.Rebuild(boxes);

            Assert.That(grid.OverflowCount, Is.EqualTo(0));
            Assert.That(grid.Count, Is.EqualTo(3));

            Assert.That(Hits(grid, boxes, Box(-1995, -1995, 0, -1992, -1992, 0.5)), Is.EqualTo(new[] { 0 }));
            Assert.That(Hits(grid, boxes, Box(-1948, -1948, 0, -1945, -1945, 0.5)), Is.EqualTo(new[] { 1 }));
            Assert.That(Hits(grid, boxes, Box(-1980, -1980, 0, -1960, -1960, 0.5)), Is.Empty);
        }

        [Test]
        public void Touching_CountsAsOverlap_Z_Separates()
        {
            var a = Box(0, 0, 0, 1, 1, 1);
            var touchingXy = Box(1, 0, 0, 2, 1, 1);
            Assert.That(a.Intersects(touchingXy), Is.True, "faces touching in XY intersect (inclusive)");
            Assert.That(touchingXy.Intersects(a), Is.True);

            var sameXyDisjointZ = Box(0, 0, 2, 1, 1, 3);
            Assert.That(a.Intersects(sameXyDisjointZ), Is.False, "equal XY but disjoint Z does not intersect");

            var touchingZ = Box(0, 0, 1, 1, 1, 2);
            Assert.That(a.Intersects(touchingZ), Is.True);

            Assert.That(new Aabb().IsSet, Is.False);
            Assert.That(new Aabb().Intersects(a), Is.False);
            Assert.That(a.Intersects(new Aabb()), Is.False);
        }

        [Test]
        public void CellSize_IsMax1m_ExtentOver256()
        {
            var small = new SpatialGrid();
            small.Rebuild(new List<Aabb> { Box(0, 0, 0, 1, 1, 1), Box(99, 99, 0, 100, 100, 1) });
            Assert.That(small.CellSizeX, Is.EqualTo(1.0));
            Assert.That(small.CellSizeY, Is.EqualTo(1.0));

            var big = new SpatialGrid();
            big.Rebuild(new List<Aabb> { Box(0, 0, 0, 1, 1, 1), Box(51199, 51199, 0, 51200, 51200, 1) });
            Assert.That(big.CellSizeX, Is.EqualTo(200.0));
            Assert.That(big.CellSizeY, Is.EqualTo(200.0));
        }

        [Test]
        public void OutOfExtent_Add_GoesToOverflow_StillFound()
        {
            var boxes = new List<Aabb> { Box(0, 0, 0, 10, 10, 10), Box(50, 50, 0, 60, 60, 10) };
            var grid = new SpatialGrid();
            grid.Rebuild(boxes);
            Assert.That(grid.OverflowCount, Is.EqualTo(0));

            var far = Box(10000, 10000, 0, 10005, 10005, 10);
            grid.Add(2, far);
            Assert.That(grid.OverflowCount, Is.EqualTo(1));
            Assert.That(grid.Count, Is.EqualTo(3));

            // Found by a query out there (not clamped into an edge cell), and a query near the data still
            // only reports the candidates the exact test accepts.
            Assert.That(Candidates(grid, Box(10001, 10001, 0, 10002, 10002, 1)), Does.Contain(2));
            var all = new List<Aabb>(boxes) { far };
            Assert.That(Hits(grid, all, Box(10001, 10001, 0, 10002, 10002, 1)), Is.EqualTo(new[] { 2 }));
            Assert.That(Hits(grid, all, Box(5, 5, 0, 6, 6, 1)), Is.EqualTo(new[] { 0 }));
        }

        [Test]
        public void Remove_Then_Query_Absent()
        {
            var boxes = new List<Aabb> { Box(0, 0, 0, 10, 10, 10), Box(50, 50, 0, 60, 60, 10) };
            var grid = new SpatialGrid();
            grid.Rebuild(boxes);
            Assert.That(Candidates(grid, Box(1, 1, 0, 2, 2, 1)), Does.Contain(0));

            grid.Remove(0, boxes[0]);
            Assert.That(grid.Count, Is.EqualTo(1));
            Assert.That(Candidates(grid, Box(1, 1, 0, 2, 2, 1)), Does.Not.Contain(0));
            Assert.That(Candidates(grid, Box(51, 51, 0, 52, 52, 1)), Does.Contain(1));

            // An overflow slot is removed through the same placement decision.
            var far = Box(9000, 9000, 0, 9001, 9001, 1);
            grid.Add(7, far);
            Assert.That(grid.OverflowCount, Is.EqualTo(1));
            grid.Remove(7, far);
            Assert.That(grid.OverflowCount, Is.EqualTo(0));
            Assert.That(Candidates(grid, far), Does.Not.Contain(7));
        }

        [Test]
        public void NeedsRebuild_TriggersAfterManyOverflow()
        {
            var boxes = new List<Aabb> { Box(0, 0, 0, 10, 10, 10), Box(50, 50, 0, 60, 60, 10) };
            var grid = new SpatialGrid();
            grid.Rebuild(boxes);
            Assert.That(grid.NeedsRebuild, Is.False);

            for (var i = 0; i < 1100; i++)
            {
                var x = 10000 + i;
                var b = Box(x, 10000, 0, x + 0.5, 10001, 1);
                boxes.Add(b);
                grid.Add(boxes.Count - 1, b);
            }

            Assert.That(grid.OverflowCount, Is.EqualTo(1100));
            Assert.That(grid.NeedsRebuild, Is.True);

            grid.Rebuild(boxes);
            Assert.That(grid.OverflowCount, Is.EqualTo(0), "the new extent covers every box, so nothing overflows");
            Assert.That(grid.NeedsRebuild, Is.False);
            Assert.That(grid.Count, Is.EqualTo(boxes.Count));
            Assert.That(Hits(grid, boxes, Box(10500.1, 10000.2, 0.2, 10500.2, 10000.3, 0.4)), Has.Count.EqualTo(1));
        }

        [Test]
        public void HugeBox_UsesOverflow()
        {
            var boxes = new List<Aabb>
            {
                Box(0, 0, 0, 1, 1, 1),
                Box(255, 255, 0, 256, 256, 1),
                Box(-10, -10, -10, 300, 300, 10), // spans the whole extent: more than 1024 cells
            };
            var grid = new SpatialGrid();
            grid.Rebuild(boxes);
            Assert.That(grid.OverflowCount, Is.EqualTo(1));

            Assert.That(Candidates(grid, Box(128, 128, 0, 129, 129, 1)), Does.Contain(2));
            Assert.That(Candidates(grid, Box(0.5, 0.5, 0, 0.6, 0.6, 1)), Does.Contain(2).And.Contain(0));
            Assert.That(Candidates(grid, Box(255.5, 255.5, 0, 255.6, 255.6, 1)), Does.Contain(2).And.Contain(1));
        }

        [Test]
        public void Rebuild_NonFiniteExtent_AllOverflow_NoThrow()
        {
            // Finite boxes whose union extent is not finite (1e308 - -1e308 is +Infinity): on X only, with a
            // flat Y extent (the NaN cell count then makes the cell array size negative: the audit's
            // OverflowException), and on both axes.
            foreach (var (yFar, h) in new[] { (0.0, 0.0), (9e307, 1.0) })
            {
                var boxes = new List<Aabb>
                {
                    Box(-1e308, -yFar, 0, -9e307, -yFar + h, 1),
                    Box(9e307, yFar, 0, 1e308, yFar + h, 1),
                };
                var grid = new SpatialGrid();
                Assert.DoesNotThrow(() => grid.Rebuild(boxes), "yFar=" + yFar);

                Assert.That(grid.Count, Is.EqualTo(2));
                Assert.That(grid.OverflowCount, Is.EqualTo(2), "no usable cell layout, so every box is in the overflow list");
                Assert.That(Hits(grid, boxes, Box(9.5e307, yFar, 0.2, 9.6e307, yFar + 0.5, 0.7)), Is.EqualTo(new[] { 1 }));
                Assert.That(Hits(grid, boxes, Box(-9.9e307, -yFar, 0.2, -9.5e307, -yFar + 0.5, 0.7)), Is.EqualTo(new[] { 0 }));

                // The grid is usable afterwards: Add/Remove go through the same overflow decision.
                var extra = Box(0, 0, 0, 1, 1, 1);
                grid.Add(2, extra);
                Assert.That(Candidates(grid, extra), Does.Contain(2));
                grid.Remove(2, extra);
                Assert.That(grid.Count, Is.EqualTo(2));

                // A later rebuild over sane boxes recovers a real grid.
                var sane = new List<Aabb> { Box(0, 0, 0, 1, 1, 1), Box(5, 5, 0, 6, 6, 1) };
                grid.Rebuild(sane);
                Assert.That(grid.OverflowCount, Is.EqualTo(0));
                Assert.That(grid.Count, Is.EqualTo(2));
            }
        }

        [Test]
        public void Query_SharedStamp_MatchesPlainQuery_AndEpochWraps()
        {
            var boxes = new List<Aabb> { Box(0, 0, 0, 10, 10, 10), Box(50, 50, 0, 60, 60, 10), Box(5, 5, 0, 55, 55, 10) };
            var grid = new SpatialGrid();
            grid.Rebuild(boxes);

            // One stamp array across queries: nothing from an earlier query leaks into the next, and a box that
            // sits in several cells is reported once.
            var stamp = new int[boxes.Count];
            var epoch = 0;
            long budget = long.MaxValue;
            foreach (var q in new[] { Box(1, 1, 0, 2, 2, 1), Box(51, 51, 0, 52, 52, 1), Box(0, 0, 0, 60, 60, 1), Box(1, 1, 0, 2, 2, 1) })
            {
                var got = new List<int>();
                Assert.That(grid.Query(q, got, stamp, ref epoch, ref budget), Is.True);
                got.Sort();
                Assert.That(got, Is.EqualTo(Candidates(grid, q)));
                Assert.That(got.Distinct().Count(), Is.EqualTo(got.Count), "no duplicates");
            }

            Assert.That(epoch, Is.EqualTo(4), "one epoch per query");

            // At int.MaxValue the array is cleared and the epoch restarts at 1 (stale marks must not hide slots).
            epoch = int.MaxValue;
            for (var i = 0; i < stamp.Length; i++) stamp[i] = 1;
            var afterWrap = new List<int>();
            Assert.That(grid.Query(Box(1, 1, 0, 2, 2, 1), afterWrap, stamp, ref epoch, ref budget), Is.True);
            Assert.That(epoch, Is.EqualTo(1));
            afterWrap.Sort();
            Assert.That(afterWrap, Is.EqualTo(Candidates(grid, Box(1, 1, 0, 2, 2, 1))));
            Assert.That(afterWrap, Is.Not.Empty);

            // A stamp array shorter than the largest slot is refused rather than indexed out of range.
            var shortStamp = new int[1];
            var e2 = 0;
            Assert.Throws<ArgumentException>(() => grid.Query(Box(1, 1, 0, 2, 2, 1), new List<int>(), shortStamp, ref e2, ref budget));
        }

        [Test]
        public void Query_Budget_ChargesCellsAndEntries_StopsWhenExhausted()
        {
            // Three boxes stacked in ONE 1 m cell (0.5 m boxes; a 1 m extent would make the grid 2 x 2 cells).
            var boxes = new List<Aabb> { Box(0, 0, 0, 0.5, 0.5, 1), Box(0, 0, 0, 0.5, 0.5, 1), Box(0, 0, 0, 0.5, 0.5, 1) };
            var grid = new SpatialGrid();
            grid.Rebuild(boxes);
            var stamp = new int[8];
            var epoch = 0;

            // 1 cell + 3 entries = 4 units; a complete walk leaves the rest of the budget.
            var slots = new List<int>();
            long budget = 100;
            Assert.That(grid.Query(boxes[0], slots, stamp, ref epoch, ref budget), Is.True);
            Assert.That(budget, Is.EqualTo(96));
            Assert.That(slots.OrderBy(x => x), Is.EqualTo(new[] { 0, 1, 2 }));

            // Exhausted mid-walk (4 units are needed to finish and the budget reaches 0 first): false, early.
            foreach (var start in new long[] { 1, 2, 3, 4 })
            {
                slots.Clear();
                budget = start;
                Assert.That(grid.Query(boxes[0], slots, stamp, ref epoch, ref budget), Is.False, "budget " + start);
                Assert.That(slots.Count, Is.LessThan(3), "budget " + start);
            }

            // The overflow list is charged too.
            var far = Box(1000, 1000, 0, 1001, 1001, 1);
            grid.Add(3, far);
            slots.Clear();
            budget = 5; // 1 cell + 3 entries, then the overflow entry would take it to 0
            Assert.That(grid.Query(boxes[0], slots, stamp, ref epoch, ref budget), Is.False);

            // The plain overload is unlimited and sizes its own stamp.
            slots.Clear();
            grid.Query(boxes[0], slots);
            Assert.That(slots.OrderBy(x => x), Is.EqualTo(new[] { 0, 1, 2, 3 }));
        }

        [Test]
        public void Empty_Grid_Query_ReturnsNothing()
        {
            var grid = new SpatialGrid();
            Assert.That(Candidates(grid, Box(0, 0, 0, 1, 1, 1)), Is.Empty);

            grid.Rebuild(new List<Aabb>());
            Assert.That(Candidates(grid, Box(0, 0, 0, 1, 1, 1)), Is.Empty);

            // Slots without a box never enter the grid.
            grid.Rebuild(new List<Aabb> { new Aabb(), new Aabb() });
            Assert.That(grid.Count, Is.EqualTo(0));
            Assert.That(Candidates(grid, Box(0, 0, 0, 1, 1, 1)), Is.Empty);
            Assert.That(grid.OverflowCount, Is.EqualTo(0));
        }
    }
}
