using System;
using System.Text.RegularExpressions;
using NUnit.Framework;
using RvtDevHarness.Core.Graph;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The Revit-free rules behind <c>GraphExtractor</c> (WP-KG.6a): document keys, feet to metres, the
    /// row-major 4x4 from a Revit basis, and the transformed axis-aligned box. The Revit-facing extractor itself
    /// cannot be unit-tested (no Revit); its gates are the matrix build and the live rows.
    /// </summary>
    [TestFixture]
    public sealed class GraphExtractionMathTests
    {
        private const double Tol = 1e-9;

        // ---- document keys -----------------------------------------------------------------------------

        [Test]
        public void KeyFromGuid_LowercaseD_EmptyIsNull()
        {
            Assert.That(GraphExtractionMath.DocumentKeyFromGuid(Guid.Empty), Is.Null);

            var g = new Guid("ABCDEF01-2345-6789-ABCD-EF0123456789");
            var key = GraphExtractionMath.DocumentKeyFromGuid(g);
            Assert.That(key, Is.EqualTo("abcdef01-2345-6789-abcd-ef0123456789"));
            Assert.That(key, Does.Not.Contain("|"));
        }

        [Test]
        public void KeyFromPath_NormalizesCaseSlashWhitespace()
        {
            var a = GraphExtractionMath.DocumentKeyFromPath(@"C:\Proj\A.rvt", "ignored title");
            var b = GraphExtractionMath.DocumentKeyFromPath("c:/proj/a.rvt ", "another title");
            Assert.That(b, Is.EqualTo(a));
        }

        [Test]
        public void KeyFromPath_DifferentPathsDiffer()
        {
            var a = GraphExtractionMath.DocumentKeyFromPath(@"C:\Proj\A.rvt", "T");
            var b = GraphExtractionMath.DocumentKeyFromPath(@"C:\Proj\B.rvt", "T");
            Assert.That(b, Is.Not.EqualTo(a));
        }

        [Test]
        public void KeyFromPath_UnsavedUsesTitle_CaseInsensitive()
        {
            var a = GraphExtractionMath.DocumentKeyFromPath(null, "Project1");
            var b = GraphExtractionMath.DocumentKeyFromPath("   ", " PROJECT1 ");
            var c = GraphExtractionMath.DocumentKeyFromPath("", "project1");
            Assert.That(b, Is.EqualTo(a));
            Assert.That(c, Is.EqualTo(a));
            Assert.That(GraphExtractionMath.DocumentKeyFromPath(null, "Project2"), Is.Not.EqualTo(a));
            Assert.DoesNotThrow(() => GraphExtractionMath.DocumentKeyFromPath(null, null));
        }

        [Test]
        public void KeyFromPath_PathAndSameTextTitleDiffer()
        {
            // "path:" and "title:" prefixes keep a title that spells a path from colliding with that path.
            var byPath = GraphExtractionMath.DocumentKeyFromPath("Project1", "x");
            var byTitle = GraphExtractionMath.DocumentKeyFromPath(null, "Project1");
            Assert.That(byTitle, Is.Not.EqualTo(byPath));
        }

        [Test]
        public void KeyFromPath_Format()
        {
            var key = GraphExtractionMath.DocumentKeyFromPath(@"C:\Proj\A.rvt", "T");
            Assert.That(key, Does.Match("^p[0-9a-f]{32}$"));
            Assert.That(key, Does.Not.Contain("|"));
            Assert.That(Regex.IsMatch(GraphExtractionMath.DocumentKeyFromPath(null, "T"), "^p[0-9a-f]{32}$"), Is.True);
        }

        // ---- units -------------------------------------------------------------------------------------

        [Test]
        public void ToMetres_OneFoot()
        {
            Assert.That(GraphExtractionMath.ToMetres(1.0), Is.EqualTo(0.3048).Within(Tol));
            Assert.That(GraphExtractionMath.FeetToMetres, Is.EqualTo(0.3048));
        }

        // ---- row-major matrix --------------------------------------------------------------------------

        [Test]
        public void RowMajor_TranslationAtM03M13M23_InMetres()
        {
            var m = GraphExtractionMath.RowMajor(
                new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 }, new[] { 10.0, 0, 0 });
            Assert.That(m.Length, Is.EqualTo(16));
            Assert.That(m[3], Is.EqualTo(3.048).Within(Tol));
            Assert.That(m[7], Is.EqualTo(0.0).Within(Tol));
            Assert.That(m[11], Is.EqualTo(0.0).Within(Tol));
            Assert.That(m[12], Is.EqualTo(0.0));
            Assert.That(m[13], Is.EqualTo(0.0));
            Assert.That(m[14], Is.EqualTo(0.0));
            Assert.That(m[15], Is.EqualTo(1.0));
            // identity linear part
            Assert.That(m[0], Is.EqualTo(1.0));
            Assert.That(m[5], Is.EqualTo(1.0));
            Assert.That(m[10], Is.EqualTo(1.0));
        }

        [Test]
        public void RowMajor_ColumnsAreTheBases()
        {
            var m = GraphExtractionMath.RowMajor(
                new[] { 1.0, 2.0, 3.0 }, new[] { 4.0, 5.0, 6.0 }, new[] { 7.0, 8.0, 9.0 }, new[] { 0.0, 0, 0 });
            // column 0 = bx, column 1 = by, column 2 = bz
            Assert.That(new[] { m[0], m[4], m[8] }, Is.EqualTo(new[] { 1.0, 2.0, 3.0 }));
            Assert.That(new[] { m[1], m[5], m[9] }, Is.EqualTo(new[] { 4.0, 5.0, 6.0 }));
            Assert.That(new[] { m[2], m[6], m[10] }, Is.EqualTo(new[] { 7.0, 8.0, 9.0 }));
        }

        [Test]
        public void RowMajor_BadLength_Throws()
        {
            var ok = new[] { 1.0, 0, 0 };
            var bad = new[] { 1.0, 0 };
            Assert.Throws<ArgumentException>(() => GraphExtractionMath.RowMajor(bad, ok, ok, ok));
            Assert.Throws<ArgumentException>(() => GraphExtractionMath.RowMajor(ok, bad, ok, ok));
            Assert.Throws<ArgumentException>(() => GraphExtractionMath.RowMajor(ok, ok, bad, ok));
            Assert.Throws<ArgumentException>(() => GraphExtractionMath.RowMajor(ok, ok, ok, bad));
            Assert.Throws<ArgumentException>(() => GraphExtractionMath.RowMajor(ok, ok, ok, null!));
        }

        // ---- box transform -----------------------------------------------------------------------------

        [Test]
        public void TryTransformBox_NullMatrix_Identity()
        {
            GraphBbox? box;
            Assert.That(GraphExtractionMath.TryTransformBox(null, 1, 2, 3, 4, 5, 6, out box), Is.True);
            Assert.That(box, Is.Not.Null);
            AssertBox(box!, 1, 2, 3, 4, 5, 6);
        }

        [Test]
        public void TryTransformBox_Rot90Z_Translate()
        {
            // bx = (0,1,0), by = (-1,0,0), bz = (0,0,1); origin 10 ft in X = 3.048 m.
            // (x,y,z) -> (-y + 3.048, x, z): box (0,0,0)-(1,2,3) -> (1.048,0,0)-(3.048,1,3).
            var m = GraphExtractionMath.RowMajor(
                new[] { 0.0, 1.0, 0.0 }, new[] { -1.0, 0.0, 0.0 }, new[] { 0.0, 0.0, 1.0 }, new[] { 10.0, 0, 0 });
            GraphBbox? box;
            Assert.That(GraphExtractionMath.TryTransformBox(m, 0, 0, 0, 1, 2, 3, out box), Is.True);
            AssertBox(box!, 1.048, 0, 0, 3.048, 1, 3);
        }

        [Test]
        public void TryTransformBox_ReversedMinMax_Normalised()
        {
            GraphBbox? box;
            Assert.That(GraphExtractionMath.TryTransformBox(null, 4, 5, 6, 1, 2, 3, out box), Is.True);
            AssertBox(box!, 1, 2, 3, 4, 5, 6);

            var m = GraphExtractionMath.RowMajor(
                new[] { 0.0, 1.0, 0.0 }, new[] { -1.0, 0.0, 0.0 }, new[] { 0.0, 0.0, 1.0 }, new[] { 10.0, 0, 0 });
            Assert.That(GraphExtractionMath.TryTransformBox(m, 1, 2, 3, 0, 0, 0, out box), Is.True);
            AssertBox(box!, 1.048, 0, 0, 3.048, 1, 3);
        }

        [Test]
        public void TryTransformBox_NonFinite_ReturnsFalse()
        {
            GraphBbox? box;
            var nan = double.NaN;
            var inf = double.PositiveInfinity;

            Assert.That(GraphExtractionMath.TryTransformBox(null, nan, 0, 0, 1, 1, 1, out box), Is.False);
            Assert.That(box, Is.Null);
            Assert.That(GraphExtractionMath.TryTransformBox(null, 0, 0, 0, inf, 1, 1, out box), Is.False);
            Assert.That(box, Is.Null);
            Assert.That(GraphExtractionMath.TryTransformBox(null, 0, 0, double.NegativeInfinity, 1, 1, 1, out box), Is.False);
            Assert.That(box, Is.Null);

            var ident = GraphExtractionMath.RowMajor(
                new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 }, new[] { 0.0, 0, 0 });
            Assert.That(GraphExtractionMath.TryTransformBox(ident, nan, 0, 0, 1, 1, 1, out box), Is.False);
            Assert.That(box, Is.Null);

            var badMatrix = (double[])ident.Clone();
            badMatrix[0] = nan;
            Assert.That(GraphExtractionMath.TryTransformBox(badMatrix, 0, 0, 0, 1, 1, 1, out box), Is.False);
            Assert.That(box, Is.Null);

            badMatrix = (double[])ident.Clone();
            badMatrix[3] = inf;
            Assert.That(GraphExtractionMath.TryTransformBox(badMatrix, 0, 0, 0, 1, 1, 1, out box), Is.False);
            Assert.That(box, Is.Null);

            // a finite matrix whose product overflows to infinity must not throw either
            var huge = (double[])ident.Clone();
            huge[0] = double.MaxValue;
            Assert.DoesNotThrow(() => GraphExtractionMath.TryTransformBox(huge, double.MaxValue, 0, 0, double.MaxValue, 1, 1, out box));
            Assert.That(box, Is.Null);
        }

        [Test]
        public void TryTransformBox_WrongLengthMatrix_ReturnsFalse_NeverThrows()
        {
            GraphBbox? box;
            Assert.DoesNotThrow(() => GraphExtractionMath.TryTransformBox(new double[3], 0, 0, 0, 1, 1, 1, out box));
            Assert.That(GraphExtractionMath.TryTransformBox(new double[3], 0, 0, 0, 1, 1, 1, out box), Is.False);
            Assert.That(box, Is.Null);
        }

        // ---- coordinate bound (KG.6a audit M2) -------------------------------------------------------------------

        [Test]
        public void MaxCoordinateMetres_MirrorsTheStoresBound()
        {
            // The store refuses a bbox coordinate beyond GraphStore.MaxCoordinate and a refused node refuses the
            // whole generation; the extractor must drop such a box first, so the two constants must agree.
            Assert.That(GraphExtractionMath.MaxCoordinateMetres, Is.EqualTo(RvtDevHarness.Graph.GraphStore.MaxCoordinate));
        }

        [Test]
        public void TryTransformBox_CoordinateBeyondBound_ReturnsFalse_Within_ReturnsTrue()
        {
            GraphBbox? box;

            // identity path: 2e9 m is beyond the bound, 9e8 m is not
            Assert.That(GraphExtractionMath.TryTransformBox(null, 0, 0, 0, 2e9, 1, 1, out box), Is.False);
            Assert.That(box, Is.Null);
            Assert.That(GraphExtractionMath.TryTransformBox(null, 0, 0, 0, 9e8, 1, 1, out box), Is.True);
            AssertBox(box!, 0, 0, 0, 9e8, 1, 1);

            // each axis and the negative side are bounded too
            Assert.That(GraphExtractionMath.TryTransformBox(null, 0, -2e9, 0, 1, 1, 1, out box), Is.False);
            Assert.That(GraphExtractionMath.TryTransformBox(null, 0, 0, 0, 1, 1, 2e9, out box), Is.False);
            Assert.That(GraphExtractionMath.TryTransformBox(null, -9e8, 0, 0, 1, 1, 1, out box), Is.True);

            // the bound itself is allowed (the store refuses only abs > bound)
            Assert.That(GraphExtractionMath.TryTransformBox(null, 0, 0, 0, GraphExtractionMath.MaxCoordinateMetres, 1, 1, out box), Is.True);
            Assert.That(GraphExtractionMath.TryTransformBox(null, 0, 0, 0, GraphExtractionMath.MaxCoordinateMetres * 1.0000001, 1, 1, out box), Is.False);
        }

        [Test]
        public void TryTransformBox_ResultBeyondBound_AfterTransform_ReturnsFalse()
        {
            // the inputs are small; the TRANSFORMED corners are what the store sees (a link placed far away)
            var far = GraphExtractionMath.RowMajor(
                new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 }, new[] { 2e9 / GraphExtractionMath.FeetToMetres, 0, 0 });
            GraphBbox? box;

            Assert.That(GraphExtractionMath.TryTransformBox(far, 0, 0, 0, 1, 1, 1, out box), Is.False);
            Assert.That(box, Is.Null);

            var near = GraphExtractionMath.RowMajor(
                new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 }, new[] { 9e8 / GraphExtractionMath.FeetToMetres, 0, 0 });
            Assert.That(GraphExtractionMath.TryTransformBox(near, 0, 0, 0, 1, 1, 1, out box), Is.True);
            Assert.That(box!.MinX, Is.EqualTo(9e8).Within(1e-3), "feet round trip at 9e8 m is exact to well under a millimetre");
            Assert.That(box.MaxX, Is.EqualTo(9e8 + 1).Within(1e-3));
        }

        private static void AssertBox(GraphBbox b, double minX, double minY, double minZ, double maxX, double maxY, double maxZ)
        {
            Assert.That(b.MinX, Is.EqualTo(minX).Within(Tol), "minX");
            Assert.That(b.MinY, Is.EqualTo(minY).Within(Tol), "minY");
            Assert.That(b.MinZ, Is.EqualTo(minZ).Within(Tol), "minZ");
            Assert.That(b.MaxX, Is.EqualTo(maxX).Within(Tol), "maxX");
            Assert.That(b.MaxY, Is.EqualTo(maxY).Within(Tol), "maxY");
            Assert.That(b.MaxZ, Is.EqualTo(maxZ).Within(Tol), "maxZ");
        }
    }
}
