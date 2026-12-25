using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Mcp;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The two rules that keep a call on the Revit it was meant for: <see cref="SessionRouter"/> in the bridge and
    /// <see cref="SessionPin"/> in the server.
    /// </summary>
    [TestFixture]
    public class SessionRoutingTests
    {
        private static readonly SessionEntry A = FakeSessionSource.On(100, 7500);
        private static readonly SessionEntry B = FakeSessionSource.On(200, 7600, "2025");
        private static readonly SessionEntry Off = FakeSessionSource.Off(300, "2026");

        private static SessionChoice Choose(
            SessionEntry[] all, string? session = null, int? pid = null, string? version = null,
            int? pin = null, bool mayChange = true, params string[] used) =>
            SessionRouter.Choose(all, new SessionSelector(session, pid, version), pin, mayChange, used);

        // ---- router ------------------------------------------------------------------------------

        [Test]
        public void Router_NothingNamed()
        {
            Assert.That(Choose(new SessionEntry[0]).Code, Is.EqualTo("no-revit"));
            Assert.That(Choose(new SessionEntry[0]).ExitCode, Is.EqualTo(ExitCodes.NoRevit));
            Assert.That(Choose(new[] { Off }).Code, Is.EqualTo("mcp-off"));
            Assert.That(Choose(new[] { A, Off }).Entry, Is.SameAs(A));
            Assert.That(Choose(new[] { A, B }).Code, Is.EqualTo("ambiguous-session"));
            Assert.That(Choose(new[] { A, B }, mayChange: false).Code, Is.EqualTo("ambiguous-session"));
        }

        [Test]
        public void Router_SessionNamed()
        {
            var all = new[] { A, B, Off };
            Assert.That(Choose(all, B.Id).Entry, Is.SameAs(B));
            Assert.That(Choose(all, " " + B.Id!.ToUpperInvariant() + " ").Entry, Is.SameAs(B));
            Assert.That(Choose(all, "2024-100-ffff").Code, Is.EqualTo("session-gone"));
            Assert.That(Choose(new[] { A }, B.Id).Code, Is.EqualTo("session-gone"), "never the one session that is left");
            Assert.That(Choose(all, Off.Id).Code, Is.EqualTo("mcp-off"));
            Assert.That(Choose(all, B.Id, pid: 100).Code, Is.EqualTo("session-mismatch"));
            Assert.That(Choose(all, B.Id, version: "2024").Code, Is.EqualTo("session-mismatch"));
            Assert.That(Choose(all, B.Id, used: A.Id!).Entry, Is.SameAs(B), "naming it is the confirmation");
        }

        [Test]
        public void Router_PidOrVersionNamed()
        {
            var all = new[] { A, B, Off };
            Assert.That(Choose(all, pid: 200).Entry, Is.SameAs(B));
            Assert.That(Choose(all, pid: 300).Code, Is.EqualTo("mcp-off"));
            Assert.That(Choose(all, pid: 999).Code, Is.EqualTo("session-gone"));
            Assert.That(Choose(all, version: "2025").Entry, Is.SameAs(B));
            Assert.That(Choose(all, version: "2026").Code, Is.EqualTo("mcp-off"));
            Assert.That(Choose(all, version: "2023").Code, Is.EqualTo("mcp-off"));
            Assert.That(
                Choose(new[] { A, FakeSessionSource.On(101, 7501) }, version: "2024").Code, Is.EqualTo("ambiguous-session"));
        }

        [Test]
        public void Router_OneLeftAfterAnotherWasUsed()
        {
            Assert.That(Choose(new[] { B }, used: new[] { A.Id! }).Code, Is.EqualTo("session-changed"));
            Assert.That(Choose(new[] { B }, used: new[] { A.Id!, B.Id! }).Code, Is.EqualTo("session-changed"));
            Assert.That(Choose(new[] { B }, version: "2025", used: new[] { A.Id! }).Code, Is.EqualTo("session-changed"));
            Assert.That(Choose(new[] { B }, mayChange: false, used: new[] { A.Id! }).Entry, Is.SameAs(B));
            Assert.That(Choose(new[] { B }, used: new[] { B.Id! }).Entry, Is.SameAs(B));
        }

        [Test]
        public void Router_ASessionWhoseStateIsUnknown_BlocksAnUnnamedWriteOnly()
        {
            var all = new[] { A, new SessionEntry(200, null, null, "x", unreadable: true) };
            Assert.That(Choose(all).Code, Is.EqualTo("ambiguous-session"));
            Assert.That(Choose(all, version: "2024").Code, Is.EqualTo("ambiguous-session"));
            Assert.That(Choose(all, mayChange: false).Entry, Is.SameAs(A));
            Assert.That(Choose(all, A.Id).Entry, Is.SameAs(A));
            Assert.That(Choose(all, pin: 100).Entry, Is.SameAs(A));
            Assert.That(Choose(new[] { A, new SessionEntry(200, null, null, "no session file") }).Entry, Is.SameAs(A));
        }

        [Test]
        public void Router_Pinned()
        {
            Assert.That(Choose(new[] { A, B }, pin: 200).Entry, Is.SameAs(B));
            Assert.That(Choose(new[] { A, B }, A.Id, pin: 200).Code, Is.EqualTo("session-mismatch"));
            Assert.That(Choose(new[] { A, B }, pid: 100, pin: 200).Code, Is.EqualTo("session-mismatch"));
            Assert.That(Choose(new[] { A }, pin: 200).Code, Is.EqualTo("mcp-off"));
        }

        [Test]
        public void Router_NoMessageShowsTheTitleOfASessionWithMcpOff()
        {
            var all = new[] { A, B, FakeSessionSource.Off(300, title: "Secret.rvt") };
            foreach (var choice in new[]
            {
                Choose(all), Choose(all, "2024-1-0000"), Choose(all, pid: 300), Choose(all, pid: 300, version: "2023"),
            })
            {
                Assert.That(choice.Message, Is.Not.Null.And.Not.Contains("Secret"));
            }
        }

        // ---- pin ---------------------------------------------------------------------------------

        private sealed class RecordingCommand : ICommand
        {
            public RecordingCommand(string name) { Name = name; }
            public string Name { get; }
            public string[]? Args { get; private set; }

            public int Run(string[] args, CliEnvironment env)
            {
                Args = args;
                env.Out.Write("{}");
                return 0;
            }
        }

        private static CliToolRunner Runner(SessionEntry? own, McpAuditLog? audit = null) => new CliToolRunner(
            _ => new CliEnvironment(new FakeProcessLister(), new FakePipeProber(), new FakeFileHasher(), new FakeShimLocator(),
                new StringWriter(), new StringWriter(), Path.GetTempPath()),
            null, audit, new SessionPin(100, () => own));

        [Test]
        public void Pin_AVerbThatTargetsASession_AlwaysEndsWithTheServersOwnPid()
        {
            foreach (var verb in new[] { "status", "query", "eval", "preview", "run", "reload-run", "reload-core", "doc" })
            {
                var command = new RecordingCommand(verb);
                Runner(A).Run(command, new[] { verb, "--json" }, null);
                Assert.That(command.Args, Is.EqualTo(new[] { "--json", "--pid", "100" }), verb);
            }

            foreach (var verb in new[] { "build", "config", "logs", "test" })
            {
                var command = new RecordingCommand(verb);
                var outcome = Runner(A).Run(command, new[] { verb }, null);
                Assert.That(command.Args, Is.Empty, verb);
                Assert.That(outcome.Session, Is.Null, verb);
            }
        }

        [Test]
        public void Pin_ACallNamingAnotherSession_IsRefusedWithoutRunning()
        {
            foreach (var selector in new[]
            {
                new[] { "--pid", "200" }, new[] { "--session", B.Id! }, new[] { "--session", "junk" }, new[] { "--revit-version", "2025" },
            })
            {
                var command = new RecordingCommand("eval");
                var outcome = Runner(A).Run(command, new[] { "eval", "x", "--json" }.Concat(selector).ToArray(), null);

                Assert.That(command.Args, Is.Null, selector[0]);
                Assert.That(outcome.ExitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
                Assert.That(outcome.ErrorCode, Is.EqualTo("session-mismatch"));
            }
        }

        [Test]
        public void Pin_ADocumentToolNamingAnotherSession_IsRefused()
        {
            foreach (var result in new[]
            {
                DocumentTools.RevitDocList(Runner(A), session: B.Id),
                DocumentTools.RevitDocOpen(Runner(A), index: 1, pid: 200),
                DocumentTools.RevitDocClose(Runner(A), title: "x", session: B.Id),
            })
            {
                Assert.That(
                    result.StructuredContent!.Value.GetProperty("errorCode").GetString(), Is.EqualTo("session-mismatch"));
            }
        }

        [Test]
        public void Pin_AnEndpointOptionInTheVector_IsRefusedWithoutRunning()
        {
            foreach (var option in new[] { "--pipe", "--port" })
            {
                var command = new RecordingCommand("run");
                var outcome = Runner(A).Run(command, new[] { "run", option, "--json" }, null);
                Assert.That(command.Args, Is.Null, option);
                Assert.That(outcome.ExitCode, Is.EqualTo(ExitCodes.UsageOrConfig), option);
            }
        }

        [TestCase("--pipe")]
        [TestCase(" --pipe")]
        [TestCase("--timeout")]
        [TestCase("-x")]
        public void Tools_ACommandNameThatIsAnOption_IsRefused(string name)
        {
            foreach (var runner in new[] { Runner(A), Unpinned() })
            {
                foreach (var result in new[]
                {
                    HarnessTools.RevitRun(runner, name), HarnessTools.RevitRun(runner, name, rebuild: true), HarnessTools.HarnessBuild(runner, name),
                })
                {
                    Assert.That(result.StructuredContent!.Value.GetProperty("exitCode").GetInt32(), Is.EqualTo(ExitCodes.UsageOrConfig));
                    Assert.That(result.StructuredContent!.Value.GetProperty("stderr").GetString(), Does.Contain("not an option"));
                }
            }
        }

        private static CliToolRunner Unpinned() => new CliToolRunner(
            _ => throw new InvalidOperationException("nothing may run"), null, null);

        [Test]
        public void Tools_AnErrorThatListsOtherSessions_ShowsNoWindowTitle()
        {
            var inspector = new FakeProcessInspector();
            inspector.Infos[200] = new RevitProcessInfo(null, "Secret.rvt");
            var runner = new CliToolRunner(
                _ => new CliEnvironment(
                    new FakeProcessLister { Pids = { 100, 200 } }, new FakePipeProber { PidsWithPipe = { 200 } }, new FakeFileHasher(),
                    new FakeShimLocator(), new StringWriter(), new StringWriter(), Path.GetTempPath()) { ProcessInspector = inspector },
                null, null, new SessionPin(100, () => A));

            var result = HarnessTools.HarnessStatus(runner);

            Assert.That(result.IsError, Is.True);
            var all = result.StructuredContent!.Value.GetRawText();
            Assert.That(all, Does.Contain("200").And.Not.Contain("Secret"));
        }

        [Test]
        public void Pin_ACallNamingItsOwnSession_Runs()
        {
            var command = new RecordingCommand("eval");
            var outcome = Runner(A).Run(
                command, new[] { "eval", "x", "--session", A.Id!, "--pid", "100", "--revit-version", "2024" }, null);

            Assert.That(outcome.ExitCode, Is.Zero);
            Assert.That(outcome.Session, Is.EqualTo(A.Id));
        }

        [Test]
        public void Pin_WhenItsRevitIsGoneOrUnreadable_StillNeverTargetsAnother()
        {
            var command = new RecordingCommand("status");
            Runner(null).Run(command, new[] { "status" }, null);
            Assert.That(command.Args, Is.EqualTo(new[] { "--pid", "100" }));
        }

        [Test]
        public void Pin_ServerStartedWithoutAPid_HasNone()
        {
            Assert.That(SessionPin.ForServer(0), Is.Null);
            Assert.That(SessionPin.ForServer(5)!.Pid, Is.EqualTo(5));
        }

        [Test]
        public void Result_NamesTheSession_WithoutTouchingTheVerbsOutput()
        {
            var result = CliToolRunner.ToCallToolResult(
                Runner(A).Run(new RecordingCommand("status"), new[] { "status" }, null));

            var structured = result.StructuredContent!.Value;
            Assert.That(structured.GetProperty("session").GetString(), Is.EqualTo(A.Id));
            Assert.That(structured.GetProperty("revitVersion").GetString(), Is.EqualTo("2024"));
            var text = result.Content.OfType<TextContentBlock>().Select(t => t.Text).ToList();
            Assert.That(text[0], Is.EqualTo("{}"));
            Assert.That(text[1], Is.EqualTo($"Session: {A.Id} (Revit 2024)"));
        }

        [Test]
        public void Audit_RecordsTheSession_AndNeverRawTextPassedAsOne()
        {
            var line = McpAuditLog.BuildLine("revit_query", new[] { "query", "x", "--session", "my secret" }, 7, 1, A.Id);
            Assert.That(line, Does.Not.Contain("my secret"));
            Assert.That(JsonDocument.Parse(line).RootElement.GetProperty("session").GetString(), Is.EqualTo(A.Id));

            Assert.That(McpAuditLog.Redact(new[] { "status", "--session", A.Id! })[2], Is.EqualTo(A.Id));
        }

        // ---- catalog -----------------------------------------------------------------------------

        [Test]
        public void Catalog_ToolsThatTouchRevit_TakeASession_AndTheRestDoNot()
        {
            var catalog = new StaticCatalog();
            Assert.That(
                catalog.Tools().Where(t => catalog.TargetsSession(t.Name)).Select(t => t.Name),
                Is.EquivalentTo(new[]
                {
                    "harness_status", "harness_reload_core", "revit_doc_close", "revit_doc_list", "revit_doc_open", "revit_doc_recent",
                    "revit_doc_switch", "revit_eval", "revit_graph", "revit_graph_scan", "revit_preview", "revit_preview_clear", "revit_query", "revit_run",
                }));
            foreach (var tool in catalog.Tools().Where(t => catalog.TargetsSession(t.Name)))
            {
                Assert.That(tool.InputSchema.GetProperty("properties").TryGetProperty("session", out _), Is.True, tool.Name);
            }
            Assert.That(catalog.TargetsSession("future_tool") && catalog.MayChange("future_tool"), Is.True);
            Assert.That(catalog.MayChange("revit_query"), Is.False);
            Assert.That(catalog.MayChange("revit_eval"), Is.True);
        }

        [Test]
        public void Catalog_NoTool_TakesAnEndpoint()
        {
            foreach (var tool in new StaticCatalog().Tools())
            {
                var names = tool.InputSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name.ToLowerInvariant());
                Assert.That(names.Any(n => n.Contains("port") || n.Contains("pipe") || n.Contains("url") || n.Contains("host")), Is.False, tool.Name);
            }
        }

        [Test]
        public void ToolArgs_Session_IsEmittedForEveryTargetingVerb()
        {
            var vectors = new List<string[]>
            {
                HarnessToolArgs.Status(null, null, "S"),
                HarnessToolArgs.Query("x", null, null, null, null, "S"),
                HarnessToolArgs.Eval("x", null, null, null, null, null, "S"),
                HarnessToolArgs.Preview("x", null, null, false, null, null, null, null, "S"),
                HarnessToolArgs.PreviewClear(null, null, null, "S"),
                HarnessToolArgs.Run(null, false, null, null, null, "S"),
                HarnessToolArgs.ReloadCore(null, null, null, "S"),
                DocumentToolArgs.List(null, null, "S"),
                DocumentToolArgs.Recent(null, null, "S"),
                DocumentToolArgs.Open(null, 1, null, null, "S"),
                DocumentToolArgs.Switch(null, "t", null, null, "S"),
                DocumentToolArgs.Close(null, "t", null, null, "S"),
            };
            foreach (var args in vectors)
            {
                var at = Array.IndexOf(args, "--session");
                Assert.That(at, Is.GreaterThan(0), args[0]);
                Assert.That(args[at + 1], Is.EqualTo("S"), args[0]);
            }
        }
    }
}
