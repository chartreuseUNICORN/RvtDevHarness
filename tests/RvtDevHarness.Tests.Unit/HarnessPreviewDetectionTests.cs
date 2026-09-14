using System;
using NUnit.Framework;
using RvtDevHarness.Shim;

namespace RvtDevHarness
{
    /// <summary>
    /// Stands in for the marker attribute a hot-loaded (generated) assembly declares FOR ITSELF: the shim
    /// never ships a shared attribute type, it matches on the full name
    /// <c>RvtDevHarness.HarnessPreviewAttribute</c> only. Declaring it here, in the test assembly, is
    /// exactly the situation the detection has to handle - a same-named type from a different assembly.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class HarnessPreviewAttribute : Attribute
    {
    }
}

namespace RvtDevHarness.Tests.Unit.PreviewDecoys
{
    /// <summary>A different type that merely shares the simple name; it must NOT grant the exemption.</summary>
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class HarnessPreviewAttribute : Attribute
    {
    }
}

namespace RvtDevHarness.Tests.Unit
{
    [global::RvtDevHarness.HarnessPreview]
    public class DecoratedPreviewType
    {
    }

    public class UndecoratedPreviewType
    {
    }

    [global::RvtDevHarness.Tests.Unit.PreviewDecoys.HarnessPreview]
    public class DecoyDecoratedPreviewType
    {
    }

    /// <summary>Inherits a (by-default inheritable) marker from its base; own-attribute-only matching must still say no.</summary>
    public class DerivedFromDecoratedPreviewType : DecoratedPreviewType
    {
    }

    [global::RvtDevHarness.HarnessQuery]
    public class DecoratedQueryOnlyType
    {
    }

    [TestFixture]
    public class HarnessPreviewDetectionTests
    {
        [Test]
        public void AttributeFullName_IsTheNameGeneratedSnippetsDeclare()
        {
            Assert.That(HarnessPreviewDetection.AttributeFullName, Is.EqualTo("RvtDevHarness.HarnessPreviewAttribute"));
        }

        [Test]
        public void IsPreviewType_IsTrue_ForADecoratedType()
        {
            Assert.That(HarnessPreviewDetection.IsPreviewType(typeof(DecoratedPreviewType)), Is.True);
        }

        [Test]
        public void IsPreviewType_IsFalse_ForAnUndecoratedType()
        {
            Assert.That(HarnessPreviewDetection.IsPreviewType(typeof(UndecoratedPreviewType)), Is.False);
        }

        [Test]
        public void IsPreviewType_IsFalse_ForASameSimpleNameAttributeInAnotherNamespace()
        {
            Assert.That(HarnessPreviewDetection.IsPreviewType(typeof(DecoyDecoratedPreviewType)), Is.False);
        }

        [Test]
        public void IsPreviewType_IsFalse_WhenTheMarkerIsOnlyOnTheBaseType()
        {
            Assert.That(HarnessPreviewDetection.IsPreviewType(typeof(DerivedFromDecoratedPreviewType)), Is.False);
        }

        [Test]
        public void IsPreviewType_IsFalse_ForNull()
        {
            Assert.That(HarnessPreviewDetection.IsPreviewType(null!), Is.False);
        }

        [Test]
        public void IsPreviewType_IsFalse_ForAQueryOnlyMarkedType()
        {
            Assert.That(HarnessPreviewDetection.IsPreviewType(typeof(DecoratedQueryOnlyType)), Is.False);
        }
    }
}
