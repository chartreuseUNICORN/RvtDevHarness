using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Cli.Commands;
using RvtDevHarness.Core.Viz;
using RvtDevHarness.Mcp;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary><c>rvtharness viz</c> against a real pipe, and the MCP tools that build its arguments.</summary>
    [TestFixture]
    public class VizCommandTests
    {
        private string _tempDir = string.Empty;
        private string? _originalSessionBaseDir;
        private Func<string, string?>? _originalTokenEnv;
        private StringWriter _out = new StringWriter();
        private StringWriter _err = new StringWriter();
        private CliEnvironment _env = null!;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessVizCommandTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            _originalSessionBaseDir = SessionStamp.BaseDirOverride;
            _originalTokenEnv = SessionToken.EnvOverride;
            SessionStamp.BaseDirOverride = Path.Combine(_tempDir, "sessions");
            SessionToken.EnvOverride = _ => null;
            _out = new StringWriter();
            _err = new StringWriter();
            _env = new CliEnvironment(new FakeProcessLister(), new FakePipeProber(), new FakeFileHasher(),
                new FakeShimLocator(), _out, _err, _tempDir);
        }

        [TearDown]
        public void TearDown()
        {
            SessionStamp.BaseDirOverride = _originalSessionBaseDir;
            SessionToken.EnvOverride = _originalTokenEnv;
            try { Directory.Delete(_tempDir, recursive: true); } catch (Exception) { /* best effort */ }
        }

        private int RunViz(params string[] args) => Cli.Program.Run(new[] { "viz" }.Concat(args).ToArray(), _env);

        [Test]
        public void TheCommandAndTheCore_KnowTheSameActions() =>
            Assert.That(VizCommand.Actions, Is.EquivalentTo(VizOps.Verbs));

        [TestCase("")]
        [TestCase("frobnicate")]
        [TestCase("hide|--ids|1")]
        [TestCase("hide|--spec|[1]")]
        [TestCase("hide|--spec|{")]
        [TestCase("hide|--spec|{}|--file|a.json")]
        [TestCase("hide|--file|missing.json")]
        [TestCase("hide|--timeout|0")]
        public void UsageErrors_Exit7(string args)
        {
            Assert.That(RunViz(args.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries)), Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_err.ToString(), Is.Not.Empty);
            Assert.That(_out.ToString(), Is.Empty);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Request_CarriesTheSpecAsAnObject(bool fromFile)
        {
            const string spec = "{\"ids\":[1,2],\"model\":\"M\"}";
            File.WriteAllText(Path.Combine(_tempDir, "s.json"), spec);
            using var server = DocCliFakeServer.Core(true, "{\"elements\":2}");

            var exit = RunViz("hide", fromFile ? "--file" : "--spec", fromFile ? "s.json" : spec, "--pipe", server.PipeName, "--timeout", "5");

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok), _err.ToString());
            var sent = (Dictionary<string, object?>)JsonCodec.Parse(server.ReceivedLine!)!;
            Assert.That(sent["op"], Is.EqualTo("core.viz.hide"));
            Assert.That(sent["timeoutMs"], Is.EqualTo(5000L));
            Assert.That(JsonCodec.Serialize(sent["spec"]), Is.EqualTo(spec));
            Assert.That(_out.ToString().Trim(), Is.EqualTo("{\"elements\":2}"));
        }

        [Test]
        public void ARefusal_Exits1WithItsCode_AndAClosedGate8()
        {
            using (var server = DocCliFakeServer.Core(false, "{\"code\":\"nothing-matched\",\"message\":\"none\"}"))
            {
                Assert.That(RunViz("hide", "--json", "--pipe", server.PipeName), Is.EqualTo(1));
                Assert.That(_out.ToString(), Does.Contain("nothing-matched"));
            }
            using (var server = DocCliFakeServer.Error(ErrorCodes.GateClosed, "closed"))
            {
                Assert.That(RunViz("hide", "--json", "--pipe", server.PipeName), Is.EqualTo(ExitCodes.GateClosed));
            }
        }

        // ---- MCP ----------------------------------------------------------------------------------------------

        [Test]
        public void ToolArguments_LeaveOutWhatWasNotGiven_AndTheCoreAcceptsThem()
        {
            var args = VisualizationTools.Args("overlay", new Dictionary<string, object?>
            {
                ["model"] = "Claude Opus",
                ["color"] = null,
                ["shapes"] = new[] { new ShapeArgument { Type = "point", Points = new[] { new[] { 1, 2.5, 3 } }, Value = 4 } },
            }, " s1 ", 9);

            Assert.That(args.Take(4), Is.EqualTo(new[] { "viz", "overlay", "--json", "--spec" }));
            Assert.That(args.Skip(5), Is.EqualTo(new[] { "--timeout", "9", "--session", "s1" }));
            Assert.That(args[4], Is.EqualTo("{\"model\":\"Claude Opus\",\"shapes\":[{\"type\":\"point\",\"points\":[[1,2.5,3]],\"value\":4}]}"));

            var parsed = VizRequest.Parse("overlay", "{\"spec\":" + args[4] + "}");
            Assert.That(parsed.Shapes.Single().Points[0], Is.EqualTo(new[] { 1, 2.5, 3 }));
        }

        [Test]
        public void ElementValues_KeepNumbersAndText()
        {
            var values = JsonSerializer.Deserialize<ElementValueArgument[]>("[{\"id\":1,\"value\":2.5},{\"id\":2,\"value\":\"A\"}]")!;
            var spec = VisualizationTools.Args("color", new Dictionary<string, object?> { ["values"] = values, ["model"] = "M" }, null, null)[4];

            var parsed = VizRequest.Parse("color", "{\"spec\":" + spec + "}");

            Assert.That(parsed.Values.Select(v => v.Id + ":" + v.Number + v.Text), Is.EqualTo(new[] { "1:" + 2.5, "2:A" }));
        }

        [Test]
        public void AnUnknownAction_IsRefusedBeforeTheCommandRuns()
        {
            var runner = new CliToolRunner(_ => throw new InvalidOperationException("must not run"), null, auditLog: null);
            foreach (var result in new[]
                     {
                         VisualizationTools.RevitShow(runner, "explode"),
                         VisualizationTools.RevitOverlay(runner, "overlay"),
                         VisualizationTools.RevitAnalysis(runner, "list"),
                     })
            {
                Assert.That(result.StructuredContent!.Value.GetProperty("exitCode").GetInt32(), Is.EqualTo(7));
            }
        }

        [Test]
        public void TheAuditLog_DoesNotRecordTheSpec()
        {
            var redacted = McpAuditLog.Redact(new[] { "viz", "color", "--spec", "{\"parameter\":\"Secret\"}" });
            Assert.That(string.Join(" ", redacted), Does.Not.Contain("Secret"));
        }
    }
}
