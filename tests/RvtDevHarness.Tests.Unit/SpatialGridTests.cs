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
