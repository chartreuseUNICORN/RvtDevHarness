using System;
using System.Collections.Generic;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Mcp;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The MCP-boundary validation of <c>harness_test</c>'s <c>filter</c>/<c>project</c> and
    /// <c>harness_logs</c>'s <c>file</c> must refuse a bad value BEFORE any CLI verb runs (WP-0.2b §5.2
    /// rule 1). The runner here is built over an environment factory that throws if it is ever invoked, so
    /// a regression that calls the CLI first and validates later fails loudly instead of passing.
    /// </summary>
    [TestFixture]
    public class HarnessToolsArgValidationTests
    {
        private int _factoryCalls;

        private CliToolRunner Runner()
        {
            _factoryCalls = 0;
            return new CliToolRunner(
                repo =>
                {
                    _factoryCalls++;
                    throw new InvalidOperationException("runner must not be called");
                },
                null,
                auditLog: null);
        }

        private static string Text(CallToolResult result)
        {
            var parts = new List<string>();
            foreach (var block in result.Content)
            {
                if (block is TextContentBlock text)
                {
                    parts.Add(text.Text);
                }
            }
            return string.Join(string.Empty, parts);
        }

        private static JsonElement Structured(CallToolResult result) => result.StructuredContent!.Value;

        private void AssertRefusedWithoutRunning(CallToolResult result, string expectedMessage)
        {
            Assert.That(_factoryCalls, Is.EqualTo(0), "the CLI environment factory must never be invoked");
            Assert.That(result.IsError, Is.True);
            Assert.That(Structured(result).GetProperty("exitCode").GetInt32(), Is.EqualTo(7));
            Assert.That(Structured(result).GetProperty("stderr").GetString(), Does.Contain(expectedMessage));
            Assert.That(Text(result), Does.Contain(expectedMessage));
        }

        [Test]
        public void HarnessTest_WithAShellMetacharacterFilter_ReturnsExitSevenWithoutRunning()
        {
            var runner = Runner();

            var result = HarnessTools.HarnessTest(runner, "x;y", null);

            AssertRefusedWithoutRunning(result, "harness_test 'filter' contains characters outside");
        }

        [Test]
        public void HarnessTest_WithAParentTraversalProject_ReturnsExitSevenWithoutRunning()
        {
            var runner = Runner();

            var result = HarnessTools.HarnessTest(runner, null, "..\\x");

            AssertRefusedWithoutRunning(result, "harness_test 'project' escapes its base directory");
        }

        [Test]
        public void HarnessTest_WithALeadingDashFilter_ReturnsExitSevenWithoutRunning()
        {
            var runner = Runner();

            var result = HarnessTools.HarnessTest(runner, "-project", null);

            AssertRefusedWithoutRunning(result, "harness_test 'filter' must not start with '-'");
        }

        [Test]
        public void HarnessLogs_WithAnUnknownFile_ReturnsExitSevenWithoutRunning()
        {
            var runner = Runner();

            var result = HarnessTools.HarnessLogs(runner, file: "SHIM");

            AssertRefusedWithoutRunning(result, "harness_logs 'file' must be one of: shim, clef, cli");
        }

        [Test]
        public void HarnessTest_WithValidArguments_DoesReachTheRunner()
        {
            // Control case: proves the throwing factory is actually wired, so the zero-call assertions above
            // are meaningful. CliToolRunner turns the factory's exception into exit 1.
            var runner = Runner();

            var result = HarnessTools.HarnessTest(runner, "FullyQualifiedName~Foo", "tests\\Foo\\");

            Assert.That(_factoryCalls, Is.EqualTo(1));
            Assert.That(Structured(result).GetProperty("exitCode").GetInt32(), Is.EqualTo(1));
            Assert.That(Text(result), Does.Contain("runner must not be called"));
        }
    }
}
