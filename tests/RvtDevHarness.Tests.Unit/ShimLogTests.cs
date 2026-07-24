using System;
using System.Collections.Generic;
using NUnit.Framework;
using RvtDevHarness.Protocol;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Revit-free coverage of <see cref="ShimLog.BuildClefLine"/> (link-compiled into this project,
    /// design §13, mirrors <see cref="LoaderNet48Tests"/>): the pure CLEF-compact JSON builder, tested
    /// without touching <see cref="ShimLog.Init"/>/disk so these tests never write under
    /// %LOCALAPPDATA%\RvtDevHarness.
    /// </summary>
    [TestFixture]
    public class ShimLogTests
    {
        [Test]
        public void BuildClefLine_InformationLevel_ParsesAndOmitsAtLKey()
        {
            var json = ShimLog.BuildClefLine("hello world", "Information", null, 4242, "abcd1234");

            var parsed = JsonCodec.Parse(json) as Dictionary<string, object?>;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!["@mt"], Is.EqualTo("hello world"));
            Assert.That(parsed.ContainsKey("@l"), Is.False, "CLEF omits @l at Information level.");
            Assert.That(parsed.ContainsKey("@x"), Is.False);
            Assert.That(parsed["Session"], Is.EqualTo(4242));
            Assert.That(parsed["RunId"], Is.EqualTo("abcd1234"));
            Assert.That(parsed["@t"], Is.TypeOf<string>());
        }

        [Test]
        public void BuildClefLine_ErrorLevel_ParsesWithAtLAndAtXKeys()
        {
            var ex = new InvalidOperationException("boom");

            var json = ShimLog.BuildClefLine("it broke", "Error", ex, 99, "runrun01");

            var parsed = JsonCodec.Parse(json) as Dictionary<string, object?>;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!["@mt"], Is.EqualTo("it broke"));
            Assert.That(parsed["@l"], Is.EqualTo("Error"));
            Assert.That(parsed["@x"] as string, Does.Contain("boom"));
            Assert.That(parsed["Session"], Is.EqualTo(99));
            Assert.That(parsed["RunId"], Is.EqualTo("runrun01"));
        }
    }
}
