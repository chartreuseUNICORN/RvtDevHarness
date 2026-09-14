using System;
using System.IO;
using NUnit.Framework;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Dogfoods the live overlay style override (<c>%LOCALAPPDATA%\RvtDevHarness\preview-overlay.json</c>)
    /// Revit-free, the same way <c>McpLauncherConfigTests</c> dogfoods <c>mcp.json</c>. What matters here
    /// is that a human editing the file by hand mid-session can never break the render: every bad shape —
    /// wrong JSON, wrong type, out of range — must degrade to a documented default rather than throw.
    /// </summary>
    [TestFixture]
    public sealed class PreviewOverlayStyleTests
    {
        private static readonly string FullOverride = @"{
  ""red"": 10,
  ""green"": 20,
  ""blue"": 30,
  ""vertexTransparency"": 128,
  ""applyEffectColor"": true,
  ""applyEffectTransparency"": true,
  ""effectTransparency"": 0.25,
  ""drawInOpaquePass"": true,
  ""drawInTransparentPass"": false,
  ""flipNormals"": true,
  ""useEffectColorOnly"": true
}";

        [Test]
        public void Default_IsLightBlueEightyPercentTransparentOnTheVertexPathOnly()
        {
            var style = PreviewOverlayStyle.Default;

            Assert.Multiple(() =>
            {
                Assert.That(style.Red, Is.EqualTo(173));
                Assert.That(style.Green, Is.EqualTo(216));
                Assert.That(style.Blue, Is.EqualTo(230));

                // ColorWithTransparency's fourth argument is transparency, 0 = opaque, so 80% transparent
                // is 204 and NOT the 51 the first (black, opaque) live run used.
                Assert.That(style.VertexTransparency, Is.EqualTo(204));

                // The leading hypothesis for the black render: SetColor must not be called on an effect
                // built for a *Colored vertex format.
                Assert.That(style.ApplyEffectColor, Is.False);
                Assert.That(style.ApplyEffectTransparency, Is.False);
                Assert.That(style.EffectTransparency, Is.EqualTo(0.8).Within(1e-9));

                Assert.That(style.DrawInOpaquePass, Is.False);
                Assert.That(style.DrawInTransparentPass, Is.True);
                Assert.That(style.FlipNormals, Is.False);
                Assert.That(style.UseEffectColorOnly, Is.False);
                Assert.That(style.Source, Is.EqualTo("default"));
            });
        }

        [Test]
        public void Default_DescribeIsTheDocumentedLogRow()
        {
            Assert.That(
                PreviewOverlayStyle.Default.Describe(),
                Is.EqualTo("rgb=173,216,230 vertexTransparency=204 vertexColor=rgb effectColor=off " +
                           "effectTransparency=off passes=transparent normals=normal source=default"));
        }

        [Test]
        public void Parse_FullOverrideRoundTripsEveryKey()
        {
            var style = PreviewOverlayStyle.Parse(FullOverride, out var diagnostic);

            Assert.Multiple(() =>
            {
                Assert.That(diagnostic, Is.Null);
                Assert.That(style.Red, Is.EqualTo(10));
                Assert.That(style.Green, Is.EqualTo(20));
                Assert.That(style.Blue, Is.EqualTo(30));
                Assert.That(style.VertexTransparency, Is.EqualTo(128));
                Assert.That(style.ApplyEffectColor, Is.True);
                Assert.That(style.ApplyEffectTransparency, Is.True);
                Assert.That(style.EffectTransparency, Is.EqualTo(0.25).Within(1e-9));
                Assert.That(style.DrawInOpaquePass, Is.True);
                Assert.That(style.DrawInTransparentPass, Is.False);
                Assert.That(style.FlipNormals, Is.True);
                Assert.That(style.UseEffectColorOnly, Is.True);
                Assert.That(style.Source, Is.EqualTo("file"));
            });
        }

        [Test]
        public void Parse_MalformedJsonFallsBackToDefaultsWithADiagnostic()
        {
            var style = PreviewOverlayStyle.Parse("{ \"red\": ", out var diagnostic);

            Assert.Multiple(() =>
            {
                Assert.That(diagnostic, Is.Not.Null);
                Assert.That(style.Red, Is.EqualTo(173));
                Assert.That(style.VertexTransparency, Is.EqualTo(204));
                Assert.That(style.Source, Is.EqualTo("default"));
            });
        }

        [Test]
        public void Parse_NonObjectDocumentFallsBackToDefaults()
        {
            var style = PreviewOverlayStyle.Parse("[1,2,3]", out var diagnostic);

            Assert.That(diagnostic, Is.Not.Null);
            Assert.That(style.Source, Is.EqualTo("default"));
        }

        [Test]
        public void Parse_PartialFileKeepsEveryOtherDefault()
        {
            var style = PreviewOverlayStyle.Parse("{ \"vertexTransparency\": 120 }", out var diagnostic);

            Assert.Multiple(() =>
            {
                Assert.That(diagnostic, Is.Null);
                Assert.That(style.VertexTransparency, Is.EqualTo(120));
                Assert.That(style.Red, Is.EqualTo(173));
                Assert.That(style.Green, Is.EqualTo(216));
                Assert.That(style.Blue, Is.EqualTo(230));
                Assert.That(style.ApplyEffectColor, Is.False);
                Assert.That(style.DrawInTransparentPass, Is.True);
                Assert.That(style.Source, Is.EqualTo("file"));
            });
        }

        [Test]
        public void Parse_OutOfRangeChannelsAreClampedAndReported()
        {
            var style = PreviewOverlayStyle.Parse(
                "{ \"red\": 900, \"green\": -4, \"vertexTransparency\": 1000, \"effectTransparency\": 7.5 }",
                out var diagnostic);

            Assert.Multiple(() =>
            {
                Assert.That(style.Red, Is.EqualTo(255));
                Assert.That(style.Green, Is.EqualTo(0));
                Assert.That(style.VertexTransparency, Is.EqualTo(255));
                Assert.That(style.EffectTransparency, Is.EqualTo(1d).Within(1e-9));
                Assert.That(diagnostic, Does.Contain("clamped"));
            });
        }

        [Test]
        public void Parse_WrongTypedValuesKeepTheirDefaultsAndAreReported()
        {
            var style = PreviewOverlayStyle.Parse(
                "{ \"red\": \"blue\", \"applyEffectColor\": 1, \"drawInTransparentPass\": \"yes\" }",
                out var diagnostic);

            Assert.Multiple(() =>
            {
                Assert.That(style.Red, Is.EqualTo(173));
                Assert.That(style.ApplyEffectColor, Is.False);
                Assert.That(style.DrawInTransparentPass, Is.True);
                Assert.That(diagnostic, Is.Not.Null);
            });
        }

        [Test]
        public void LoadOrDefault_MissingFileIsTheNormalCaseAndIsNotADiagnostic()
        {
            var path = Path.Combine(Path.GetTempPath(), "rvtharness-overlay-" + Guid.NewGuid().ToString("N") + ".json");

            var style = PreviewOverlayStyle.LoadOrDefault(path, out var diagnostic);

            Assert.That(diagnostic, Is.Null);
            Assert.That(style.Source, Is.EqualTo("default"));
            Assert.That(style.VertexTransparency, Is.EqualTo(204));
        }

        [Test]
        public void LoadOrDefault_ReadsAnOverrideFileFromDisk()
        {
            var path = Path.Combine(Path.GetTempPath(), "rvtharness-overlay-" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(path, FullOverride);
            try
            {
                var style = PreviewOverlayStyle.LoadOrDefault(path, out var diagnostic);

                Assert.That(diagnostic, Is.Null);
                Assert.That(style.Source, Is.EqualTo("file"));
                Assert.That(style.Red, Is.EqualTo(10));
                Assert.That(style.FlipNormals, Is.True);
                Assert.That(
                    style.Describe(),
                    Is.EqualTo("rgb=10,20,30 vertexTransparency=128 vertexColor=neutral effectColor=on " +
                               "effectTransparency=0.25 passes=opaque normals=flipped source=file"));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Test]
        public void LoadOrDefault_MalformedFileOnDiskDegradesToDefaultsWithADiagnostic()
        {
            var path = Path.Combine(Path.GetTempPath(), "rvtharness-overlay-" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(path, "not json at all");
            try
            {
                var style = PreviewOverlayStyle.LoadOrDefault(path, out var diagnostic);

                Assert.That(diagnostic, Is.Not.Null);
                Assert.That(diagnostic, Does.Contain(path));
                Assert.That(style.Source, Is.EqualTo("default"));
                Assert.That(style.Red, Is.EqualTo(173));
            }
            finally
            {
                File.Delete(path);
            }
        }

        /// <summary>
        /// Regression: a channel was narrowed double-to-int BEFORE the 0-255 range test, and that cast
        /// is unchecked — anything past int.MaxValue (or +Infinity, which is what 1e309 parses to on
        /// net8) wraps to int.MinValue and took the "&lt; 0" branch, clamping a huge value to 0. The
        /// overlay then rendered at the opposite end of the range from what the human typed.
        /// </summary>
        [Test]
        public void Parse_HugeChannelValuesClampToTheTopOfTheRangeNotTheBottom()
        {
            var style = PreviewOverlayStyle.Parse(
                "{ \"blue\": 1e309, \"vertexTransparency\": 1.79e308, \"red\": 1e30 }",
                out var diagnostic);

            Assert.Multiple(() =>
            {
                Assert.That(style.Blue, Is.EqualTo(255));
                Assert.That(style.VertexTransparency, Is.EqualTo(255));
                Assert.That(style.Red, Is.EqualTo(255));
                Assert.That(diagnostic, Does.Contain("clamped to 255"));
            });
        }

        /// <summary>
        /// Very negative values must clamp to 0 for the same reason, and must not wrap into range.
        /// </summary>
        [Test]
        public void Parse_HugeNegativeChannelValuesClampToZero()
        {
            var style = PreviewOverlayStyle.Parse("{ \"green\": -1e309 }", out var diagnostic);

            Assert.That(style.Green, Is.EqualTo(0));
            Assert.That(diagnostic, Does.Contain("clamped to 0"));
        }

        [Test]
        public void PathFor_LandsUnderTheSharedHarnessFolder()
        {
            var path = PreviewOverlayStyle.PathFor(@"C:\Users\someone\AppData\Local");

            Assert.That(path, Is.EqualTo(Path.Combine(@"C:\Users\someone\AppData\Local", "RvtDevHarness", "preview-overlay.json")));
        }
    }
}
