using System;
using NUnit.Framework;
using RvtDevHarness.Core;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The overlay mesh accumulator. It is the Revit-free half of the capture path (its source is
    /// link-compiled into this project), so all of the arithmetic the DirectContext3D overlay actually
    /// draws — winding-independent face normals, bounds, the box fallback every budget degrades to —
    /// is pinned down here rather than only inside a live Revit.
    /// </summary>
    [TestFixture]
    public class PreviewMeshBuilderTests
    {
        private static double Length(float x, float y, float z) => Math.Sqrt(x * x + y * y + z * z);

        [Test]
        public void AddTriangle_ProducesThreeVerticesOneTriangleAndAUnitNormal()
        {
            var builder = new PreviewMeshBuilder();

            var count = builder.AddTriangle(
                new double[] { 0, 0, 0 },
                new double[] { 1, 0, 0 },
                new double[] { 0, 1, 0 });

            Assert.That(count, Is.EqualTo(1), "AddTriangle reports the count AFTER the add, for budgeting");
            Assert.That(builder.TriangleCount, Is.EqualTo(1));
            Assert.That(builder.VertexCount, Is.EqualTo(3));
            Assert.That(builder.IsEmpty, Is.False);

            var mesh = builder.ToMesh(PreviewOverlayModes.Drawn);
            Assert.That(mesh.Positions.Length, Is.EqualTo(9));
            Assert.That(mesh.Normals.Length, Is.EqualTo(9));
            Assert.That(mesh.Indices, Is.EqualTo(new[] { 0, 1, 2 }));
            Assert.That(mesh.TriangleCount, Is.EqualTo(1));
            Assert.That(mesh.OverlayMode, Is.EqualTo("drawn"));

            // (0,0,1) for this winding, and unit length for every vertex of the triangle.
            for (var v = 0; v < 3; v++)
            {
                var nx = mesh.Normals[v * 3];
                var ny = mesh.Normals[v * 3 + 1];
                var nz = mesh.Normals[v * 3 + 2];
                Assert.That(Length(nx, ny, nz), Is.EqualTo(1.0).Within(1e-6), "normals must be normalised");
                Assert.That(nz, Is.EqualTo(1.0f).Within(1e-6));
            }
        }

        [Test]
        public void AddTriangle_TracksBoundsAcrossEveryVertex()
        {
            var builder = new PreviewMeshBuilder();

            builder.AddTriangle(
                new double[] { -2, 1, 0 },
                new double[] { 5, 1, 0 },
                new double[] { -2, 7, 3 });

            var mesh = builder.ToMesh(PreviewOverlayModes.Drawn);
            Assert.That(mesh.BoundsMin, Is.EqualTo(new[] { -2.0, 1.0, 0.0 }));
            Assert.That(mesh.BoundsMax, Is.EqualTo(new[] { 5.0, 7.0, 3.0 }));
        }

        [Test]
        public void AddTriangle_Degenerate_GetsTheFallbackNormalNotNaN()
        {
            var builder = new PreviewMeshBuilder();

            // All three points collinear: the cross product is the zero vector, so normalising it
            // would emit NaNs into a buffer the renderer reads every frame.
            builder.AddTriangle(
                new double[] { 0, 0, 0 },
                new double[] { 1, 1, 1 },
                new double[] { 2, 2, 2 });

            var mesh = builder.ToMesh(PreviewOverlayModes.Drawn);
            Assert.That(mesh.TriangleCount, Is.EqualTo(1), "the vertices are kept; only the normal is faked");
            for (var v = 0; v < 3; v++)
            {
                Assert.That(mesh.Normals[v * 3], Is.EqualTo(0.0f));
                Assert.That(mesh.Normals[v * 3 + 1], Is.EqualTo(0.0f));
                Assert.That(mesh.Normals[v * 3 + 2], Is.EqualTo(1.0f));
            }

            foreach (var n in mesh.Normals)
            {
                Assert.That(float.IsNaN(n), Is.False);
            }
        }

        [Test]
        public void AddBox_IsTwelveTrianglesWithTheBoxsOwnBounds()
        {
            var builder = new PreviewMeshBuilder();

            builder.AddBox(new double[] { 1, 2, 3 }, new double[] { 4, 6, 9 });

            Assert.That(builder.TriangleCount, Is.EqualTo(12), "a closed box is 2 triangles on each of 6 faces");
            Assert.That(builder.VertexCount, Is.EqualTo(36));

            var mesh = builder.ToMesh(PreviewOverlayModes.BboxOnly);
            Assert.That(mesh.BoundsMin, Is.EqualTo(new[] { 1.0, 2.0, 3.0 }));
            Assert.That(mesh.BoundsMax, Is.EqualTo(new[] { 4.0, 6.0, 9.0 }));
            Assert.That(mesh.OverlayMode, Is.EqualTo("bbox-only"));
            Assert.That(mesh.Indices.Length, Is.EqualTo(36));

            // No degenerate faces: every one of the 12 triangles has a real, unit normal.
            for (var v = 0; v < mesh.Normals.Length; v += 3)
            {
                Assert.That(Length(mesh.Normals[v], mesh.Normals[v + 1], mesh.Normals[v + 2]),
                    Is.EqualTo(1.0).Within(1e-6));
            }
        }

        [Test]
        public void AddBox_AcceptsAnInvertedMinMaxWithoutInvertingTheBounds()
        {
            var builder = new PreviewMeshBuilder();

            builder.AddBox(new double[] { 4, 6, 9 }, new double[] { 1, 2, 3 });

            var mesh = builder.ToMesh(PreviewOverlayModes.BboxOnly);
            Assert.That(mesh.BoundsMin, Is.EqualTo(new[] { 1.0, 2.0, 3.0 }));
            Assert.That(mesh.BoundsMax, Is.EqualTo(new[] { 4.0, 6.0, 9.0 }));
        }

        [Test]
        public void ToMesh_OnAnEmptyBuilder_IsNoneWithZeroedBounds()
        {
            var mesh = new PreviewMeshBuilder().ToMesh(PreviewOverlayModes.Drawn);

            Assert.That(mesh.OverlayMode, Is.EqualTo("none"),
                "there is no such thing as a drawn overlay with no triangles in it");
            Assert.That(mesh.TriangleCount, Is.Zero);
            Assert.That(mesh.Positions, Is.Empty);
            Assert.That(mesh.Normals, Is.Empty);
            Assert.That(mesh.Indices, Is.Empty);
            Assert.That(mesh.BoundsMin, Is.EqualTo(new[] { 0.0, 0.0, 0.0 }));
            Assert.That(mesh.BoundsMax, Is.EqualTo(new[] { 0.0, 0.0, 0.0 }));
        }

        [Test]
        public void ToMesh_SnapshotsRatherThanSharingTheBuildersStorage()
        {
            var builder = new PreviewMeshBuilder();
            builder.AddTriangle(new double[] { 0, 0, 0 }, new double[] { 1, 0, 0 }, new double[] { 0, 1, 0 });

            var mesh = builder.ToMesh(PreviewOverlayModes.Drawn);
            builder.AddTriangle(new double[] { 0, 0, 1 }, new double[] { 1, 0, 1 }, new double[] { 0, 1, 1 });

            Assert.That(mesh.TriangleCount, Is.EqualTo(1),
                "the kernel retains the mesh; a later Add must not mutate what the overlay is drawing");
            Assert.That(mesh.Indices.Length, Is.EqualTo(3));
            Assert.That(builder.TriangleCount, Is.EqualTo(2));
        }

        [Test]
        public void Append_ConcatenatesTrianglesAndOffsetsTheIndices()
        {
            var first = new PreviewMeshBuilder();
            first.AddTriangle(new double[] { 0, 0, 0 }, new double[] { 1, 0, 0 }, new double[] { 0, 1, 0 });

            var second = new PreviewMeshBuilder();
            second.AddBox(new double[] { -1, -1, -1 }, new double[] { 0, 0, 0 });

            first.Append(second);

            Assert.That(first.TriangleCount, Is.EqualTo(13));
            var mesh = first.ToMesh(PreviewOverlayModes.Drawn);
            Assert.That(mesh.Indices.Length, Is.EqualTo(39));
            Assert.That(mesh.Indices[mesh.Indices.Length - 1], Is.EqualTo(mesh.Positions.Length / 3 - 1),
                "the appended indices must point at the appended vertices, not the first builder's");
            Assert.That(mesh.BoundsMin, Is.EqualTo(new[] { -1.0, -1.0, -1.0 }));
            Assert.That(mesh.BoundsMax, Is.EqualTo(new[] { 1.0, 1.0, 0.0 }));
        }

        [Test]
        public void Append_OfNothingIsANoOp()
        {
            var builder = new PreviewMeshBuilder();
            builder.AddTriangle(new double[] { 0, 0, 0 }, new double[] { 1, 0, 0 }, new double[] { 0, 1, 0 });

            builder.Append(new PreviewMeshBuilder());

            Assert.That(builder.TriangleCount, Is.EqualTo(1));
        }

        [TestCase(0)]
        [TestCase(2)]
        public void AddTriangle_WithMalformedPoints_IsARefusalNotASilentBadTriangle(int length)
        {
            var builder = new PreviewMeshBuilder();
            var shortPoint = new double[length];

            Assert.Throws<ArgumentException>(() =>
                builder.AddTriangle(shortPoint, new double[] { 1, 0, 0 }, new double[] { 0, 1, 0 }));
            Assert.That(builder.IsEmpty, Is.True);
        }
    }
}
