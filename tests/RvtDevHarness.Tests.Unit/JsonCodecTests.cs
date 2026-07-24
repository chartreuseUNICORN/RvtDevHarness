using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using NUnit.Framework;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    [TestFixture]
    public class JsonCodecTests
    {
        [Test]
        public void RoundTrip_NestedObjectAndArray_AllScalarTypes()
        {
            var original = new Dictionary<string, object?>
            {
                ["str"] = "hello",
                ["int"] = 42L,
                ["negInt"] = -7L,
                ["dbl"] = 1.5,
                ["boolTrue"] = true,
                ["boolFalse"] = false,
                ["nul"] = null,
                ["arr"] = new List<object?> { 1L, "two", 3.0, false, null },
                ["nested"] = new Dictionary<string, object?>
                {
                    ["inner"] = "value",
                    ["innerArr"] = new List<object?> { new Dictionary<string, object?> { ["k"] = "v" } },
                },
            };

            var json = JsonCodec.Serialize(original);
            var parsed = JsonCodec.Parse(json) as Dictionary<string, object?>;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!["str"], Is.EqualTo("hello"));
            Assert.That(parsed["int"], Is.EqualTo(42L));
            Assert.That(parsed["negInt"], Is.EqualTo(-7L));
            Assert.That(parsed["dbl"], Is.EqualTo(1.5));
            Assert.That(parsed["boolTrue"], Is.EqualTo(true));
            Assert.That(parsed["boolFalse"], Is.EqualTo(false));
            Assert.That(parsed["nul"], Is.Null);

            var arr = parsed["arr"] as List<object?>;
            Assert.That(arr, Is.Not.Null);
            Assert.That(arr!.Count, Is.EqualTo(5));
            Assert.That(arr[0], Is.EqualTo(1L));
            Assert.That(arr[1], Is.EqualTo("two"));
            Assert.That(arr[2], Is.EqualTo(3.0));
            Assert.That(arr[3], Is.EqualTo(false));
            Assert.That(arr[4], Is.Null);

            var nested = parsed["nested"] as Dictionary<string, object?>;
            Assert.That(nested, Is.Not.Null);
            Assert.That(nested!["inner"], Is.EqualTo("value"));
            var innerArr = nested["innerArr"] as List<object?>;
            Assert.That(innerArr, Is.Not.Null);
            var innerObj = innerArr![0] as Dictionary<string, object?>;
            Assert.That(innerObj, Is.Not.Null);
            Assert.That(innerObj!["k"], Is.EqualTo("v"));
        }

        // Built programmatically (rather than as literal source text) to keep the exact
        // code points unambiguous: quote, backslash, newline, tab, a control char (0x01),
        // an emoji as a UTF-16 surrogate pair, and a literal NUL (0x00).
        public static IEnumerable<string> StringEscapingCases()
        {
            yield return "simple " + '"' + "quoted" + '"' + " text";
            yield return "back" + '\\' + "slash";
            yield return "line" + '\n' + "break";
            yield return "tab" + '\t' + "tab";
            yield return "control" + (char)0x01 + "char";
            yield return "emoji " + char.ConvertFromUtf32(0x1F600) + " face";
            yield return "nul" + (char)0x00 + "char";
        }

        [TestCaseSource(nameof(StringEscapingCases))]
        public void RoundTrip_StringEscaping(string value)
        {
            var json = JsonCodec.Serialize(value);
            var parsed = JsonCodec.Parse(json);
            Assert.That(parsed, Is.EqualTo(value));
        }

        [Test]
        public void Parse_IntegerWithoutDotOrExponent_IsLong()
        {
            var parsed = JsonCodec.Parse("42");
            Assert.That(parsed, Is.TypeOf<long>());
            Assert.That(parsed, Is.EqualTo(42L));
        }

        [Test]
        public void Parse_NegativeInteger_IsLong()
        {
            var parsed = JsonCodec.Parse("-42");
            Assert.That(parsed, Is.TypeOf<long>());
            Assert.That(parsed, Is.EqualTo(-42L));
        }

        [Test]
        public void Parse_NumberWithDot_IsDouble()
        {
            var parsed = JsonCodec.Parse("1.5");
            Assert.That(parsed, Is.TypeOf<double>());
            Assert.That(parsed, Is.EqualTo(1.5));
        }

        [Test]
        public void Parse_NumberWithExponent_IsDouble()
        {
            var parsed = JsonCodec.Parse("1e3");
            Assert.That(parsed, Is.TypeOf<double>());
            Assert.That(parsed, Is.EqualTo(1000.0));
        }

        [Test]
        public void Serialize_UsesInvariantCulture_EvenUnderCommaDecimalCulture()
        {
            var original = CultureInfo.CurrentCulture;
            try
            {
                Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
                var json = JsonCodec.Serialize(1.5);
                Assert.That(json, Is.EqualTo("1.5"));
                Assert.That(json, Does.Not.Contain(","));
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = original;
            }
        }

        [Test]
        public void Parse_TruncatedObject_ThrowsFormatException()
        {
            Assert.Throws<FormatException>(() => JsonCodec.Parse("{\"a\":1"));
        }

        [Test]
        public void Parse_BareWord_ThrowsFormatException()
        {
            Assert.Throws<FormatException>(() => JsonCodec.Parse("notavalue"));
        }

        [Test]
        public void Parse_TrailingGarbage_ThrowsFormatException()
        {
            Assert.Throws<FormatException>(() => JsonCodec.Parse("{\"a\":1} garbage"));
        }

        [Test]
        public void Parse_EmptyString_ThrowsFormatException()
        {
            Assert.Throws<FormatException>(() => JsonCodec.Parse(""));
        }

        [Test]
        public void Parse_UnterminatedString_ThrowsFormatException()
        {
            Assert.Throws<FormatException>(() => JsonCodec.Parse("\"unterminated"));
        }

        [Test]
        public void Parse_WhitespaceIsIgnored()
        {
            var parsed = JsonCodec.Parse(" \t\r\n{ \"a\" : 1 } \n") as Dictionary<string, object?>;
            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!["a"], Is.EqualTo(1L));
        }
    }
}
