using System.Collections.Generic;
using NUnit.Framework;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    public enum SampleKind
    {
        Wall,
        Floor,
    }

    public class PlainObject
    {
        public override string ToString() => "plain-object";
    }

    public class ThrowingObject
    {
        public override string ToString() => throw new System.InvalidOperationException("hostile ToString");
    }

    /// <summary>
    /// The value under test comes from a hot-loaded assembly, so these cover both the happy shapes a
    /// query snippet returns and the hostile ones (a throwing ToString, a self-referencing graph) that
    /// must degrade instead of throwing into the invoke path.
    /// </summary>
    [TestFixture]
    public class ResultSerializerTests
    {
        [Test]
        public void Null_BecomesEmptyString()
        {
            Assert.That(ResultSerializer.ToMessage(null), Is.EqualTo(string.Empty));
        }

        [Test]
        public void String_PassesThroughUnquoted()
        {
            Assert.That(ResultSerializer.ToMessage("Level 1"), Is.EqualTo("Level 1"));
        }

        [Test]
        public void Int_BecomesJsonNumber()
        {
            Assert.That(ResultSerializer.ToMessage(42), Is.EqualTo("42"));
        }

        [Test]
        public void Bool_BecomesJsonBoolean()
        {
            Assert.That(ResultSerializer.ToMessage(true), Is.EqualTo("true"));
        }

        [Test]
        public void Double_BecomesJsonNumber()
        {
            Assert.That(ResultSerializer.ToMessage(2.5), Is.EqualTo("2.5"));
        }

        [Test]
        public void Decimal_BecomesJsonNumber()
        {
            Assert.That(ResultSerializer.ToMessage(2.5m), Is.EqualTo("2.5"));
        }

        [Test]
        public void NonFiniteDouble_BecomesAJsonString_NotInvalidJson()
        {
            Assert.That(ResultSerializer.ToMessage(double.NaN), Is.EqualTo("\"NaN\""));
        }

        [Test]
        public void Dictionary_BecomesJsonObject()
        {
            var value = new Dictionary<string, object?>
            {
                ["title"] = "Project1",
                ["walls"] = 3,
            };

            Assert.That(ResultSerializer.ToMessage(value), Is.EqualTo("{\"title\":\"Project1\",\"walls\":3}"));
        }

        [Test]
        public void NestedDictionary_BecomesNestedJson()
        {
            var value = new Dictionary<string, object?>
            {
                ["doc"] = new Dictionary<string, object?>
                {
                    ["title"] = "Project1",
                    ["levels"] = new List<int> { 1, 2 },
                },
                ["ok"] = true,
            };

            Assert.That(
                ResultSerializer.ToMessage(value),
                Is.EqualTo("{\"doc\":{\"title\":\"Project1\",\"levels\":[1,2]},\"ok\":true}"));
        }

        [Test]
        public void NonStringKeyedDictionary_KeysBecomeStrings()
        {
            var value = new Dictionary<int, string> { [7] = "seven" };

            Assert.That(ResultSerializer.ToMessage(value), Is.EqualTo("{\"7\":\"seven\"}"));
        }

        [Test]
        public void ListOfInt_BecomesJsonArray()
        {
            Assert.That(ResultSerializer.ToMessage(new List<int> { 1, 2, 3 }), Is.EqualTo("[1,2,3]"));
        }

        [Test]
        public void ListOfString_BecomesJsonArrayOfStrings()
        {
            Assert.That(ResultSerializer.ToMessage(new List<string> { "a", "b" }), Is.EqualTo("[\"a\",\"b\"]"));
        }

        [Test]
        public void Enum_BecomesItsName()
        {
            Assert.That(ResultSerializer.ToMessage(SampleKind.Floor), Is.EqualTo("\"Floor\""));
        }

        [Test]
        public void PlainObject_FallsBackToToString()
        {
            Assert.That(ResultSerializer.ToMessage(new PlainObject()), Is.EqualTo("\"plain-object\""));
        }

        [Test]
        public void ObjectWithThrowingToString_DegradesToEmptyStringInsteadOfThrowing()
        {
            Assert.That(ResultSerializer.ToMessage(new ThrowingObject()), Is.EqualTo("\"\""));
        }

        [Test]
        public void SelfReferencingGraph_IsDepthLimited_AndDoesNotThrow()
        {
            var list = new List<object?>();
            list.Add(list);

            var json = ResultSerializer.ToMessage(list);

            Assert.That(json, Does.StartWith("["));
            Assert.That(json, Does.EndWith("]"));
        }
    }
}
