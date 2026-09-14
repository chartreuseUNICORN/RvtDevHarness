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
  ""vertexFormat"": ""positionNormalColored"",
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
  ""useEffectColorOnly"": true,
  ""edges"": false,
  ""edgeRed"": 1,
  ""edgeGreen"": 2,
  ""edgeBlue"": 3,
  ""edgeTransparency"": 0.5
}";

        /// <summary>
        /// The defaults ARE RevitLookup's recipe now: a position-only buffer with colour and transparency
        /// on the EffectInstance, plus opaque edges. Both PositionNormalColored experiments were run live
        /// and rendered the wrong colour (grey with a vertex colour, black with an effect colour), so a
        /// change to any of these values is a deliberate re-run of a refuted hypothesis, not a tidy-up.
        /// </summary>
        [Test]
        public void Default_IsRevitLookupsPositionOnlyRecipeWithEdges()
        {
            var style = PreviewOverlayStyle.Default;

            Assert.Multiple(() =>
            {
                Assert.That(style.VertexFormat, Is.EqualTo("position"));
                Assert.That(style.IsPositionOnly, Is.True);

                Assert.That(style.Red, Is.EqualTo(173));
                Assert.That(style.Green, Is.EqualTo(216));
                Assert.That(style.Blue, Is.EqualTo(230));

                // Colour and transparency now come from the effect, which is the only path observed to
                // work; the per-vertex channel below is dead on this path but kept for the other format.
                Assert.That(style.ApplyEffectColor, Is.True);
                Assert.That(style.ApplyEffectTransparency, Is.True);
                Assert.That(style.EffectTransparency, Is.EqualTo(0.8).Within(1e-9));
                Assert.That(style.VertexTransparency, Is.EqualTo(204));

                // Derived from the transparency, not hard-coded: 0.8 > 0 means the transparent pass.
                Assert.That(style.DrawInOpaquePass, Is.False);
                Assert.That(style.DrawInTransparentPass, Is.True);

                Assert.That(style.Edges, Is.True);
                Assert.That(style.EdgePass, Is.EqualTo("opaque"));
                Assert.That(style.EdgeRed, Is.EqualTo(70));
                Assert.That(style.EdgeGreen, Is.EqualTo(130));
                Assert.That(style.EdgeBlue, Is.EqualTo(180));
                Assert.That(style.EdgeTransparency, Is.EqualTo(0d).Within(1e-9));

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
                Is.EqualTo("format=position rgb=173,216,230 vertexTransparency=204 vertexColor=rgb " +
                           "effectColor=on effectTransparency=0.8 passes=transparent normals=normal " +
                           "edges=on edgePass=opaque edgeRgb=70,130,180 edgeTransparency=0 source=default"));
        }

        /// <summary>
        /// The pass flags are DERIVED from the effective transparency unless the file states them, so
        /// dropping the transparency to 0 moves the surface into the opaque pass instead of leaving it in
        /// the transparent pass, where it would simply vanish.
        /// </summary>
        [Test]
        public void Parse_OpaqueSurfaceMovesItselfIntoTheOpaquePass()
        {
            var style = PreviewOverlayStyle.Parse("{ \"effectTransparency\": 0 }", out var diagnostic);

            Assert.Multiple(() =>
            {
                Assert.That(diagnostic, Is.Null);
                Assert.That(style.EffectiveTransparency, Is.EqualTo(0d).Within(1e-9));
                Assert.That(style.DrawInOpaquePass, Is.True);
                Assert.That(style.DrawInTransparentPass, Is.False);
            });
        }

        [Test]
        public void Parse_TurningOffEffectTransparencyAlsoMovesItIntoTheOpaquePass()
        {
            var style = PreviewOverlayStyle.Parse("{ \"applyEffectTransparency\": false }", out _);

            Assert.That(style.DrawInOpaquePass, Is.True);
            Assert.That(style.DrawInTransparentPass, Is.False);
        }

        /// <summary>An explicitly written pass flag still wins over the derived default.</summary>
        [Test]
        public void Parse_ExplicitPassFlagsOverrideTheDerivedDefault()
        {
            var style = PreviewOverlayStyle.Parse(
                "{ \"effectTransparency\": 0, \"drawInTransparentPass\": true, \"drawInOpaquePass\": false }",
                out _);

            Assert.That(style.DrawInTransparentPass, Is.True);
            Assert.That(style.DrawInOpaquePass, Is.False);
        }

        [Test]
        public void Parse_VertexFormatSelectsTheLegacyColouredBuffer()
        {
            var style = PreviewOverlayStyle.Parse("{ \"vertexFormat\": \"positionNormalColored\" }", out var diagnostic);

            Assert.Multiple(() =>
            {
                Assert.That(diagnostic, Is.Null);
                Assert.That(style.VertexFormat, Is.EqualTo("positionNormalColored"));
                Assert.That(style.IsPositionOnly, Is.False);
                Assert.That(style.Describe(), Does.StartWith("format=positionNormalColored "));
            });
        }

        [Test]
        public void Parse_VertexFormatIsCaseInsensitiveAndNormalised()
        {
            var style = PreviewOverlayStyle.Parse("{ \"vertexFormat\": \"POSITIONNORMALCOLORED\" }", out var diagnostic);

            Assert.That(diagnostic, Is.Null);
            Assert.That(style.VertexFormat, Is.EqualTo("positionNormalColored"));
        }

        [TestCase("\"positionNormal\"")]
        [TestCase("\"\"")]
        [TestCase("7")]
        [TestCase("null")]
        public void Parse_UnknownVertexFormatFallsBackToPositionWithADiagnostic(string value)
        {
            var style = PreviewOverlayStyle.Parse("{ \"vertexFormat\": " + value + " }", out var diagnostic);

            Assert.Multiple(() =>
            {
                Assert.That(style.VertexFormat, Is.EqualTo("position"));
                Assert.That(style.IsPositionOnly, Is.True);
                Assert.That(diagnostic, Does.Contain("vertexFormat"));
            });
        }

        [Test]
        public void Parse_EdgeKeysRoundTrip()
        {
            var style = PreviewOverlayStyle.Parse(
                "{ \"edges\": true, \"edgeRed\": 9, \"edgeGreen\": 99, \"edgeBlue\": 199, \"edgeTransparency\": 0.4 }",
                out var diagnostic);

            Assert.Multiple(() =>
            {
                Assert.That(diagnostic, Is.Null);
                Assert.That(style.Edges, Is.True);
                Assert.That(style.EdgeRed, Is.EqualTo(9));
                Assert.That(style.EdgeGreen, Is.EqualTo(99));
                Assert.That(style.EdgeBlue, Is.EqualTo(199));
                Assert.That(style.EdgeTransparency, Is.EqualTo(0.4).Within(1e-9));
                Assert.That(style.Describe(), Does.Contain("edges=on edgePass=opaque edgeRgb=9,99,199 edgeTransparency=0.4"));
            });
        }

        [Test]
        public void Parse_EdgesOffIsReportedInTheLogRow()
        {
            var style = PreviewOverlayStyle.Parse("{ \"edges\": false }", out _);

            Assert.That(style.Edges, Is.False);
            Assert.That(style.Describe(), Does.Contain("edges=off"));
        }

        [TestCase("opaque")]
        [TestCase("transparent")]
        [TestCase("both")]
        public void Parse_EdgePassAcceptsAllThreeValues(string value)
        {
            var style = PreviewOverlayStyle.Parse("{ \"edgePass\": \"" + value + "\" }", out var diagnostic);

            Assert.Multiple(() =>
            {
                Assert.That(diagnostic, Is.Null);
                Assert.That(style.EdgePass, Is.EqualTo(value));
            });
        }

        [Test]
        public void Parse_UnknownEdgePassFallsBackToOpaqueWithADiagnostic()
        {
            var style = PreviewOverlayStyle.Parse("{ \"edgePass\": \"sideways\" }", out var diagnostic);

            Assert.Multiple(() =>
            {
                Assert.That(style.EdgePass, Is.EqualTo("opaque"));
                Assert.That(diagnostic, Does.Contain("edgePass"));
            });
        }

        /// <summary>
        /// The surface's own pass decision says nothing about the edges: with the surface pinned to the
        /// opaque pass (effectTransparency 0) but edgePass "both", the edges still need the transparent
        /// pass, which is exactly what <c>PreviewOverlayServer.UseInTransparentPass</c> ORs in.
        /// </summary>
        [Test]
        public void NeedsTransparentPass_TrueForBothEvenWhenTheSurfaceIsOpaqueOnly()
        {
            var style = PreviewOverlayStyle.Parse("{ \"edgePass\": \"both\", \"effectTransparency\": 0 }", out _);

            Assert.Multiple(() =>
            {
                Assert.That(style.DrawInTransparentPass, Is.False);
                Assert.That(style.NeedsTransparentPass(), Is.True);
            });
        }

        [Test]
        public void NeedsTransparentPass_FalseForOpaqueEdgePass()
        {
            var style = PreviewOverlayStyle.Default;

            Assert.That(style.NeedsTransparentPass(), Is.False);
        }

        [Test]
        public void NeedsTransparentPass_FalseWhenEdgesAreOffEvenIfEdgePassIsBoth()
        {
            var style = PreviewOverlayStyle.Parse("{ \"edgePass\": \"both\", \"edges\": false }", out _);

            Assert.That(style.NeedsTransparentPass(), Is.False);
        }

        [Test]
        public void Parse_OutOfRangeEdgeValuesAreClampedAndReported()
        {
            var style = PreviewOverlayStyle.Parse(
                "{ \"edgeRed\": -3, \"edgeBlue\": 4000, \"edgeTransparency\": 9 }",
                out var diagnostic);

            Assert.Multiple(() =>
            {
                Assert.That(style.EdgeRed, Is.EqualTo(0));
                Assert.That(style.EdgeBlue, Is.EqualTo(255));
                Assert.That(style.EdgeTransparency, Is.EqualTo(1d).Within(1e-9));
                Assert.That(diagnostic, Does.Contain("clamped"));
            });
        }

        [Test]
        public void Parse_FullOverrideRoundTripsEveryKey()
        {
            var style = PreviewOverlayStyle.Parse(FullOverride, out var diagnostic);

            Assert.Multiple(() =>
            {
                Assert.That(diagnostic, Is.Null);
                Assert.That(style.VertexFormat, Is.EqualTo("positionNormalColored"));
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
                Assert.That(style.Edges, Is.False);
                Assert.That(style.EdgeRed, Is.EqualTo(1));
                Assert.That(style.EdgeGreen, Is.EqualTo(2));
                Assert.That(style.EdgeBlue, Is.EqualTo(3));
                Assert.That(style.EdgeTransparency, Is.EqualTo(0.5).Within(1e-9));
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
                Assert.That(style.VertexFormat, Is.EqualTo("position"));
                Assert.That(style.ApplyEffectColor, Is.True);
                Assert.That(style.DrawInTransparentPass, Is.True);
                Assert.That(style.Edges, Is.True);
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
                "{ \"red\": \"blue\", \"applyEffectColor\": 1, \"drawInTransparentPass\": \"yes\", \"edges\": 0 }",
                out var diagnostic);

            Assert.Multiple(() =>
            {
                Assert.That(style.Red, Is.EqualTo(173));
                Assert.That(style.ApplyEffectColor, Is.True);
                Assert.That(style.Edges, Is.True);

                // A wrong-typed pass flag is treated as absent, so the derived default still applies.
                Assert.That(style.DrawInTransparentPass, Is.True);
                Assert.That(style.DrawInOpaquePass, Is.False);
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
                    Is.EqualTo("format=positionNormalColored rgb=10,20,30 vertexTransparency=128 " +
                               "vertexColor=neutral effectColor=on effectTransparency=0.25 passes=opaque " +
                               "normals=flipped edges=off edgePass=opaque edgeRgb=1,2,3 edgeTransparency=0.5 source=file"));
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
