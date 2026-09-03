using System;
using NUnit.Framework;
using RvtDevHarness.Shim;

namespace RvtDevHarness
{
    /// <summary>
    /// Stands in for the marker attribute a hot-loaded (generated) assembly declares FOR ITSELF: the shim
    /// never ships a shared attribute type, it matches on the full name
    /// <c>RvtDevHarness.HarnessQueryAttribute</c> only. Declaring it here, in the test assembly, is exactly
    /// the situation the detection has to handle - a same-named type from a different assembly.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class HarnessQueryAttribute : Attribute
    {
    }
}

namespace RvtDevHarness.Tests.Unit.QueryDecoys
{
    /// <summary>A different type that merely shares the simple name; it must NOT grant the exemption.</summary>
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class HarnessQueryAttribute : Attribute
    {
    }
}

namespace RvtDevHarness.Tests.Unit
{
    [global::RvtDevHarness.HarnessQuery]
    public class DecoratedQueryType
    {
    }

    public class UndecoratedType
    {
    }

    [global::RvtDevHarness.Tests.Unit.QueryDecoys.HarnessQuery]
    public class DecoyDecoratedType
    {
    }

    /// <summary>Inherits a (by-default inheritable) marker from its base; own-attribute-only matching must still say no.</summary>
    public class DerivedFromDecoratedType : DecoratedQueryType
    {
    }

    [TestFixture]
    public class HarnessQueryDetectionTests
    {
        [Test]
        public void AttributeFullName_IsTheNameGeneratedSnippetsDeclare()
        {
            Assert.That(HarnessQueryDetection.AttributeFullName, Is.EqualTo("RvtDevHarness.HarnessQueryAttribute"));
        }

        [Test]
        public void IsQueryType_IsTrue_ForADecoratedType()
        {
            Assert.That(HarnessQueryDetection.IsQueryType(typeof(DecoratedQueryType)), Is.True);
        }

        [Test]
        public void IsQueryType_IsFalse_ForAnUndecoratedType()
        {
            Assert.That(HarnessQueryDetection.IsQueryType(typeof(UndecoratedType)), Is.False);
        }

        [Test]
        public void IsQueryType_IsFalse_ForASameSimpleNameAttributeInAnotherNamespace()
        {
            Assert.That(HarnessQueryDetection.IsQueryType(typeof(DecoyDecoratedType)), Is.False);
        }

        [Test]
        public void IsQueryType_IsFalse_WhenTheMarkerIsOnlyOnTheBaseType()
        {
            Assert.That(HarnessQueryDetection.IsQueryType(typeof(DerivedFromDecoratedType)), Is.False);
        }

        [Test]
        public void IsQueryType_IsFalse_ForNull()
        {
            Assert.That(HarnessQueryDetection.IsQueryType(null!), Is.False);
        }
    }
}
