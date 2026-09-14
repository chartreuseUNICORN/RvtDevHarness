using NUnit.Framework;
using RvtDevHarness.Core;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The "what may the overlay draw" rules. Their source is link-compiled into this project, so the
    /// behaviour that stopped a one-wall preview from drawing the Spaces it bounded — plus their tags,
    /// the connected equipment, a schedule and "System Data" — is pinned down here rather than only
    /// inside a live Revit.
    /// </summary>
    [TestFixture]
    public class PreviewGeometryPolicyTests
    {
        private const int Model = PreviewGeometryPolicy.CategoryTypeModel;

        [Test]
        public void IsExcludedCategory_KeepsAnOrdinaryModelCategory()
        {
            Assert.That(
                PreviewGeometryPolicy.IsExcludedCategory("Walls", -2000011L, Model),
                Is.False,
                "a wall is exactly what the overlay exists to draw");
        }

        [TestCase(PreviewGeometryPolicy.CategoryTypeAnnotation, TestName = "Annotation")]
        [TestCase(PreviewGeometryPolicy.CategoryTypeInternal, TestName = "Internal")]
        [TestCase(PreviewGeometryPolicy.CategoryTypeAnalyticalModel, TestName = "AnalyticalModel")]
        [TestCase(PreviewGeometryPolicy.CategoryTypeInvalid, TestName = "Invalid")]
        public void IsExcludedCategory_ExcludesEveryNonModelCategoryType(int ordinal)
        {
            Assert.That(
                PreviewGeometryPolicy.IsExcludedCategory("Space Tags", -2000480L, ordinal),
                Is.True);
        }

        [TestCase(PreviewGeometryPolicy.RoomsCategoryId, "Rooms")]
        [TestCase(PreviewGeometryPolicy.MepSpacesCategoryId, "Spaces")]
        [TestCase(PreviewGeometryPolicy.AreasCategoryId, "Areas")]
        public void IsExcludedCategory_ExcludesRoomLikeVolumesEvenThoughTheyAreModelCategories(
            long builtInId, string name)
        {
            Assert.That(
                PreviewGeometryPolicy.IsExcludedCategory(name, builtInId, Model),
                Is.True,
                name + " is an invisible bounded volume; drawing it hides the real change");
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        public void IsExcludedCategory_ExcludesAnElementWithNoCategory(string? name)
        {
            // "System Data" and friends come back from DocumentChanged with no usable category.
            Assert.That(PreviewGeometryPolicy.IsExcludedCategory(name, null, Model), Is.True);
        }

        [Test]
        public void IsExcludedCategory_ExcludesAnUnreadableCategoryType()
        {
            Assert.That(
                PreviewGeometryPolicy.IsExcludedCategory("Walls", -2000011L, null),
                Is.True,
                "unreadable is treated as not-model: drawing too little beats drawing phantoms");
        }

        [Test]
        public void IsExcludedCategory_KeepsAModelCategoryWithNoReadableId()
        {
            Assert.That(PreviewGeometryPolicy.IsExcludedCategory("Walls", null, Model), Is.False);
        }

        [Test]
        public void GeometryChanged_IsFalseForIdenticalGeometry()
        {
            var min = new double[] { 0, 0, 0 };
            var max = new double[] { 10, 1, 8 };

            Assert.That(
                PreviewGeometryPolicy.GeometryChanged(min, max, Copy(min), Copy(max), 240, 240),
                Is.False,
                "a parameter-only side effect must not reach the overlay");
        }

        [Test]
        public void GeometryChanged_IgnoresSubToleranceNoise()
        {
            var beforeMin = new double[] { 0, 0, 0 };
            var beforeMax = new double[] { 10, 1, 8 };
            var afterMin = new double[] { 1e-9, 0, -1e-9 };
            var afterMax = new double[] { 10 + 1e-9, 1, 8 };

            Assert.That(
                PreviewGeometryPolicy.GeometryChanged(beforeMin, beforeMax, afterMin, afterMax, 240, 240),
                Is.False);
        }

        [Test]
        public void GeometryChanged_IsTrueWhenTheElementMoved()
        {
            var beforeMin = new double[] { 0, 0, 0 };
            var beforeMax = new double[] { 10, 1, 8 };
            var afterMin = new double[] { 0, 3, 0 };
            var afterMax = new double[] { 10, 4, 8 };

            Assert.That(
                PreviewGeometryPolicy.GeometryChanged(beforeMin, beforeMax, afterMin, afterMax, 240, 240),
                Is.True);
        }

        [Test]
        public void GeometryChanged_IsTrueWhenOneCoordinateMovedPastTolerance()
        {
            var beforeMin = new double[] { 0, 0, 0 };
            var beforeMax = new double[] { 10, 1, 8 };
            var afterMax = new double[] { 10, 1, 8.001 };

            Assert.That(
                PreviewGeometryPolicy.GeometryChanged(beforeMin, beforeMax, Copy(beforeMin), afterMax, 240, 240),
                Is.True);
        }

        [Test]
        public void GeometryChanged_IsTrueWhenOneSideHasNoBoundingBox()
        {
            var min = new double[] { 0, 0, 0 };
            var max = new double[] { 10, 1, 8 };

            Assert.That(
                PreviewGeometryPolicy.GeometryChanged(null, null, min, max, 240, 240),
                Is.True,
                "the element gained drawable geometry");
            Assert.That(
                PreviewGeometryPolicy.GeometryChanged(min, max, null, null, 240, 240),
                Is.True,
                "the element lost drawable geometry");
        }

        [Test]
        public void GeometryChanged_IsFalseWhenNeitherSideHasABoundingBoxOrTriangles()
        {
            Assert.That(PreviewGeometryPolicy.GeometryChanged(null, null, null, null, 0, 0), Is.False);
        }

        [Test]
        public void GeometryChanged_IsTrueWhenTheTriangleCountsDiffer()
        {
            var min = new double[] { 0, 0, 0 };
            var max = new double[] { 10, 1, 8 };

            Assert.That(
                PreviewGeometryPolicy.GeometryChanged(min, max, Copy(min), Copy(max), 240, 312),
                Is.True,
                "same envelope, different surface: a joined/cut wall still moved");
        }

        [Test]
        public void GeometryChanged_TreatsAShortBoundingBoxArrayAsMissing()
        {
            var min = new double[] { 0, 0, 0 };
            var max = new double[] { 10, 1, 8 };

            Assert.That(
                PreviewGeometryPolicy.GeometryChanged(new double[] { 0, 0 }, max, min, Copy(max), 240, 240),
                Is.True);
        }

        private static double[] Copy(double[] source) => (double[])source.Clone();
    }
}
