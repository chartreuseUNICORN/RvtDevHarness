using System.Collections.Generic;
using NUnit.Framework;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Dogfoods the change-preview wireframe's edge extraction Revit-free. What matters here is that the
    /// dedupe is correct (a shared edge is drawn once, not twice), that malformed capture data degrades to
    /// fewer lines rather than an exception inside a render pass, and that a pathological mesh gives up
    /// instead of allocating a wire cage nobody can read.
    /// </summary>
    [TestFixture]
    public sealed class PreviewEdgeExtractorTests
    {
        /// <summary>Three vertices spread over a plane; the actual coordinates never matter to the extractor.</summary>
        private static float[] Positions(int vertexCount)
        {
            var positions = new float[vertexCount * 3];
            for (var v = 0; v < vertexCount; v++)
            {
                positions[v * 3] = v;
                positions[(v * 3) + 1] = v * 2;
                positions[(v * 3) + 2] = v * 3;
            }

            return positions;
        }

        private static HashSet<string> EdgeKeys(int[] edges)
        {
            var keys = new HashSet<string>();
            for (var i = 0; i < edges.Length; i += 2)
            {
                keys.Add(edges[i] + "-" + edges[i + 1]);
            }

            return keys;
        }

        [Test]
        public void Extract_SingleTriangleYieldsItsThreeSides()
        {
            var edges = PreviewEdgeExtractor.Extract(Positions(3), new[] { 0, 1, 2 }, out var truncated);

            Assert.Multiple(() =>
            {
                Assert.That(truncated, Is.False);
                Assert.That(edges.Length, Is.EqualTo(6));
                Assert.That(EdgeKeys(edges), Is.EquivalentTo(new[] { "0-1", "1-2", "0-2" }));
            });
        }

        [Test]
        public void Extract_TwoTrianglesSharingAnEdgeYieldFiveNotSix()
        {
            // A quad split into 0-1-2 and 0-2-3: the diagonal 0-2 belongs to both and must appear once.
            var edges = PreviewEdgeExtractor.Extract(
                Positions(4),
                new[] { 0, 1, 2, 0, 2, 3 },
                out var truncated);

            Assert.Multiple(() =>
            {
                Assert.That(truncated, Is.False);
                Assert.That(edges.Length / 2, Is.EqualTo(5));
                Assert.That(EdgeKeys(edges), Is.EquivalentTo(new[] { "0-1", "1-2", "0-2", "2-3", "0-3" }));
            });
        }

        /// <summary>
        /// A triangulated box has 8 corners and 12 triangles. It yields EIGHTEEN unique edges, not twelve:
        /// the 12 box edges plus one DIAGONAL across each of the 6 faces, because each quad face is drawn
        /// as two triangles and the extractor emits every triangle side. That is accepted for v1 — see the
        /// SCOPE note on PreviewEdgeExtractor; filtering diagonals would need a coplanar-neighbour pass.
        /// </summary>
        [Test]
        public void Extract_TriangulatedBoxYieldsTwelveBoxEdgesPlusSixFaceDiagonals()
        {
            // Corners 0-3 on the bottom (ccw), 4-7 directly above them. The triangle list is RevitLookup's
            // own box triangulation (Core\Visualization\Helpers\RenderHelper.cs MapBoundingBoxSurfaceBuffer).
            var corners = new float[]
            {
                0, 0, 0,
                1, 0, 0,
                1, 1, 0,
                0, 1, 0,
                0, 0, 1,
                1, 0, 1,
                1, 1, 1,
                0, 1, 1
            };

            var triangles = new[]
            {
                0, 1, 2, 2, 3, 0, // bottom
                4, 5, 6, 6, 7, 4, // top
                0, 4, 5, 5, 1, 0, // front
                1, 5, 6, 6, 2, 1, // right
                2, 6, 7, 7, 3, 2, // back
                3, 7, 4, 4, 0, 3  // left
            };

            var edges = PreviewEdgeExtractor.Extract(corners, triangles, out var truncated);
            var keys = EdgeKeys(edges);

            Assert.Multiple(() =>
            {
                Assert.That(truncated, Is.False);
                Assert.That(triangles.Length / 3, Is.EqualTo(12), "the fixture must really be 12 triangles");
                Assert.That(edges.Length / 2, Is.EqualTo(18));

                // The 12 real box edges are all present...
                Assert.That(keys, Is.SupersetOf(new[]
                {
                    "0-1", "1-2", "2-3", "0-3", // bottom
                    "4-5", "5-6", "6-7", "4-7", // top
                    "0-4", "1-5", "2-6", "3-7"  // verticals
                }));

                // ...and the extra six are exactly one diagonal per face.
                Assert.That(keys, Is.SupersetOf(new[] { "0-2", "4-6", "0-5", "1-6", "2-7", "3-4" }));
            });
        }

        [Test]
        public void Extract_EveryEdgeIsStoredLowIndexFirst()
        {
            var edges = PreviewEdgeExtractor.Extract(Positions(3), new[] { 2, 1, 0 }, out _);

            for (var i = 0; i < edges.Length; i += 2)
            {
                Assert.That(edges[i], Is.LessThan(edges[i + 1]));
            }
        }

        [Test]
        public void Extract_TrianglesIndexingOutsideThePositionsAreDropped()
        {
            var edges = PreviewEdgeExtractor.Extract(
                Positions(3),
                new[] { 0, 1, 2, 0, 1, 99, 0, -1, 2 },
                out var truncated);

            Assert.That(truncated, Is.False);
            Assert.That(edges.Length / 2, Is.EqualTo(3));
        }

        [Test]
        public void Extract_DegenerateTriangleSidesAreSkipped()
        {
            // 0-0 is a zero-length line and not drawable; 0-1 is emitted once.
            var edges = PreviewEdgeExtractor.Extract(Positions(2), new[] { 0, 0, 1 }, out _);

            Assert.That(EdgeKeys(edges), Is.EquivalentTo(new[] { "0-1" }));
        }

        [Test]
        public void Extract_NullInputIsEmptyAndNotTruncated()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PreviewEdgeExtractor.Extract(null!, new[] { 0, 1, 2 }, out var t1), Is.Empty);
                Assert.That(t1, Is.False);
                Assert.That(PreviewEdgeExtractor.Extract(Positions(3), null!, out var t2), Is.Empty);
                Assert.That(t2, Is.False);
            });
        }

        [Test]
        public void Extract_EmptyAndOddLengthInputIsEmptyAndNotTruncated()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PreviewEdgeExtractor.Extract(new float[0], new int[0], out var t1), Is.Empty);
                Assert.That(t1, Is.False);

                // Two indices are not a triangle.
                Assert.That(PreviewEdgeExtractor.Extract(Positions(3), new[] { 0, 1 }, out var t2), Is.Empty);
                Assert.That(t2, Is.False);

                // A trailing partial triangle is ignored, the complete one is still extracted.
                var edges = PreviewEdgeExtractor.Extract(Positions(4), new[] { 0, 1, 2, 3 }, out var t3);
                Assert.That(edges.Length / 2, Is.EqualTo(3));
                Assert.That(t3, Is.False);

                // Positions that are not whole xyz triplets still work: the trailing floats are unusable
                // vertices and any triangle referencing them is dropped.
                Assert.That(PreviewEdgeExtractor.Extract(new float[] { 0, 0 }, new[] { 0, 1, 2 }, out var t4), Is.Empty);
                Assert.That(t4, Is.False);
            });
        }

        /// <summary>
        /// Past the cap the extractor returns NOTHING and says so, rather than half a wireframe: a mesh
        /// this dense draws as solid colour anyway, and the surface still renders.
        /// </summary>
        [Test]
        public void Extract_AMeshPastTheCapReturnsNoEdgesAndReportsTruncation()
        {
            // A triangle fan over a strip: each new triangle contributes two brand-new edges, so the cap
            // is crossed well before the vertex budget becomes interesting.
            var vertexCount = PreviewEdgeExtractor.MaxEdges + 10;
            var triangles = new List<int>();
            for (var v = 2; v < vertexCount; v++)
            {
                triangles.Add(v - 2);
                triangles.Add(v - 1);
                triangles.Add(v);
            }

            var edges = PreviewEdgeExtractor.Extract(Positions(vertexCount), triangles.ToArray(), out var truncated);

            Assert.That(truncated, Is.True);
            Assert.That(edges, Is.Empty);
        }

        [Test]
        public void Extract_AMeshJustUnderTheCapIsNotTruncated()
        {
            // A fan of n vertices yields 2n - 3 unique edges, so stay comfortably under the cap.
            var vertexCount = 1000;
            var triangles = new List<int>();
            for (var v = 2; v < vertexCount; v++)
            {
                triangles.Add(v - 2);
                triangles.Add(v - 1);
                triangles.Add(v);
            }

            var edges = PreviewEdgeExtractor.Extract(Positions(vertexCount), triangles.ToArray(), out var truncated);

            Assert.That(truncated, Is.False);
            Assert.That(edges.Length / 2, Is.EqualTo((2 * vertexCount) - 3));
        }

        [Test]
        public void Chunk_SmallEdgeListIsASingleChunkIndexedFromZero()
        {
            var edges = new[] { 0, 1, 1, 2 };

            var chunks = PreviewEdgeExtractor.Chunk(Positions(3), edges, 65000);

            Assert.That(chunks, Has.Count.EqualTo(1));
            Assert.That(chunks[0].Indices, Is.EqualTo(new[] { 0, 1, 1, 2 }));
            Assert.That(chunks[0].Positions.Length, Is.EqualTo(9));
        }

        [Test]
        public void Chunk_SplitsOnTheVertexCapAndReindexesEachChunkFromZero()
        {
            // Four disjoint lines, capped at two vertices per chunk: one line per chunk, each re-indexed
            // to 0-1 so a 16-bit index buffer can address it.
            var edges = new[] { 0, 1, 2, 3, 4, 5, 6, 7 };

            var chunks = PreviewEdgeExtractor.Chunk(Positions(8), edges, 2);

            Assert.That(chunks, Has.Count.EqualTo(4));
            foreach (var chunk in chunks)
            {
                Assert.That(chunk.Indices, Is.EqualTo(new[] { 0, 1 }));
                Assert.That(chunk.Positions.Length, Is.EqualTo(6));
            }
        }

        [Test]
        public void Chunk_SharedVerticesAreEmittedOncePerChunk()
        {
            var chunks = PreviewEdgeExtractor.Chunk(Positions(3), new[] { 0, 1, 1, 2, 0, 2 }, 65000);

            Assert.That(chunks, Has.Count.EqualTo(1));
            Assert.That(chunks[0].Positions.Length, Is.EqualTo(9), "three vertices, not six");
        }

        [Test]
        public void Chunk_OutOfRangeAndEmptyInputProduceNoChunks()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PreviewEdgeExtractor.Chunk(Positions(2), new[] { 0, 9 }, 65000), Is.Empty);
                Assert.That(PreviewEdgeExtractor.Chunk(Positions(2), new int[0], 65000), Is.Empty);
                Assert.That(PreviewEdgeExtractor.Chunk(new float[0], new[] { 0, 1 }, 65000), Is.Empty);
                Assert.That(PreviewEdgeExtractor.Chunk(null!, new[] { 0, 1 }, 65000), Is.Empty);
                Assert.That(PreviewEdgeExtractor.Chunk(Positions(2), null!, 65000), Is.Empty);
            });
        }

        [Test]
        public void Chunk_AnAbsurdlySmallCapIsRaisedToOneLine()
        {
            var chunks = PreviewEdgeExtractor.Chunk(Positions(2), new[] { 0, 1 }, 0);

            Assert.That(chunks, Has.Count.EqualTo(1));
            Assert.That(chunks[0].Indices, Is.EqualTo(new[] { 0, 1 }));
        }
    }
}
