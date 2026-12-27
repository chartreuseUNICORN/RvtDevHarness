using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Mcp;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The change-preview half of the MCP façade. What matters here is the routing decision - a closed
    /// transaction gate must turn an eval into a preview rather than into exit 8 - and that the text an
    /// agent reads back says a human, not the agent, now owns the change. Both are exercised through
    /// scripted <see cref="ICommand"/>s, so no Revit session or CLI verb is involved.
    /// </summary>
    [TestFixture]
    public class HarnessToolsPreviewTests
    {
        /// <summary>A CLI verb with a scripted answer that records every argument vector it was handed.</summary>
        private sealed class ScriptedCommand : ICommand
        {
            private readonly Queue<(int ExitCode, string Stdout, string Stderr)> _answers =
                new Queue<(int, string, string)>();

            public ScriptedCommand(string name)
            {
                Name = name;
            }

            public string Name { get; }

            public List<string[]> Calls { get; } = new List<string[]>();

            public ScriptedCommand Answer(int exitCode, string stdout, string stderr = "")
            {
                _answers.Enqueue((exitCode, stdout, stderr));
                return this;
            }

            public int Run(string[] args, CliEnvironment env)
            {
                Calls.Add(args);
                if (_answers.Count == 0)
                {
                    throw new InvalidOperationException($"'{Name}' was called more times than it was scripted for.");
                }

                var answer = _answers.Dequeue();
                env.Out.Write(answer.Stdout);
                env.Error.Write(answer.Stderr);
                return answer.ExitCode;
            }
        }

        private static CliToolRunner Runner()
        {
            return new CliToolRunner(
                repo => new CliEnvironment(
                    new FakeProcessLister(),
                    new FakePipeProber(),
                    new FakeFileHasher(),
                    new FakeShimLocator(),
                    new StringWriter(),
                    new StringWriter(),
                    repo ?? Path.GetTempPath()),
                null,
                auditLog: null);
        }

        private static string StatusPayload(bool? gateOpen)
        {
            var selected = gateOpen.HasValue
                ? $"{{\"pid\":123,\"gateOpen\":{(gateOpen.Value ? "true" : "false")}}}"
                : "null";
            return $"{{\"exitCode\":0,\"message\":null,\"sessions\":[],\"selected\":{selected}}}";
        }

        private static string PreviewJson(
            string state = "awaiting-human",
            string changeSetId = "cs01",
            string label = "eval",
            long optionIndex = 0,
            long optionCount = 1,
            long added = 2,
            string[]? failures = null)
        {
            var failureText = failures == null
                ? "[]"
                : "[" + string.Join(",", Array.ConvertAll(failures, f => JsonSerializer.Serialize(f))) + "]";

            return
                "{\"kind\":\"preview\",\"exitCode\":0," +
                $"\"changeSetId\":{JsonSerializer.Serialize(changeSetId)}," +
                $"\"state\":{JsonSerializer.Serialize(state)}," +
                $"\"label\":{JsonSerializer.Serialize(label)}," +
                $"\"optionIndex\":{optionIndex},\"optionCount\":{optionCount}," +
                $"\"added\":{added},\"modified\":0,\"deleted\":0," +
                $"\"failures\":{failureText}," +
                "\"overlay\":\"drawn\",\"triangles\":48," +
                "\"elements\":[],\"message\":\"created 2 walls\",\"stamp\":\"\",\"durationMs\":12,\"alcLeaks\":0}";
        }

        private static CallToolResult Eval(
            CliToolRunner runner, ScriptedCommand status, ScriptedCommand eval, ScriptedCommand preview, bool previewRequested)
        {
            return HarnessTools.EvalOrPreview(
                runner, status, eval, preview,
                snippet: "MakeWalls();",
                transaction: "Add walls",
                previewRequested: previewRequested,
                usings: null, timeoutSeconds: null, repo: null);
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

        [Test]
        public void EvalOrPreview_WithGateOpenAndNoPreviewRequested_AppliesTheChange()
        {
            var runner = Runner();
            var status = new ScriptedCommand("status").Answer(0, StatusPayload(true));
            var eval = new ScriptedCommand("eval").Answer(0, "{\"kind\":\"eval\",\"exitCode\":0,\"ok\":true}");
            var preview = new ScriptedCommand("preview");

            var result = Eval(runner, status, eval, preview, previewRequested: false);

            Assert.That(eval.Calls, Has.Count.EqualTo(1));
            Assert.That(preview.Calls, Is.Empty);
            Assert.That(Structured(result).GetProperty("previewed").GetBoolean(), Is.False);
            Assert.That(Structured(result).GetProperty("gateOpen").GetBoolean(), Is.True);
            Assert.That(Structured(result).GetProperty("exitCode").GetInt32(), Is.EqualTo(0));
            Assert.That(result.IsError, Is.False);
        }

        [Test]
        public void EvalOrPreview_AnAppliedChange_ReportsTheAnswerAndTheWarnings_InBothChannels()
        {
            const string json = "{\"kind\":\"eval\",\"pid\":123,\"exitCode\":0,\"ok\":true,\"output\":\"made it\",\"change\":\"kept\"," +
                "\"diagnostics\":[{\"stage\":\"revit\",\"severity\":\"warning\",\"message\":\"overlap\",\"count\":2}],\"total\":2,\"next\":\"Decide.\"}";
            var status = new ScriptedCommand("status").Answer(0, StatusPayload(true));
            var eval = new ScriptedCommand("eval").Answer(0, json);

            var result = Eval(Runner(), status, eval, new ScriptedCommand("preview"), previewRequested: false);

            Assert.That(Structured(result).GetProperty("output").GetString(), Is.EqualTo("made it"));
            Assert.That(Structured(result).GetProperty("change").GetString(), Is.EqualTo("kept"));
            Assert.That(Structured(result).GetProperty("diagnostics")[0].GetProperty("message").GetString(), Is.EqualTo("overlap"));
            Assert.That(Structured(result).GetProperty("next").GetString(), Is.EqualTo("Decide."));
            Assert.That(Text(result), Does.StartWith("made it").And.Contain("overlap").And.Contain("kept").And.Contain("Next: Decide."));
        }

        [Test]
        public void EvalOrPreview_AFailedChange_IsNamedByItsCodeAndKeepsItsOwnNextStep()
        {
            const string json = "{\"kind\":\"eval\",\"exitCode\":1,\"errorCode\":\"exception\",\"errorMessage\":\"boom\",\"errorStack\":null," +
                "\"change\":\"rolled_back\",\"diagnostics\":[{\"stage\":\"exception\",\"severity\":\"error\",\"message\":\"boom\"}],\"total\":1,\"next\":\"Fix it.\"}";
            var status = new ScriptedCommand("status").Answer(0, StatusPayload(true));
            var eval = new ScriptedCommand("eval").Answer(1, json);

            var result = Eval(Runner(), status, eval, new ScriptedCommand("preview"), previewRequested: false);

            Assert.That(result.IsError, Is.True);
            Assert.That(Structured(result).GetProperty("error").GetProperty("name").GetString(), Is.EqualTo("exception"));
            Assert.That(Structured(result).GetProperty("error").GetProperty("retry").GetString(), Is.EqualTo("after_fix"));
            Assert.That(Structured(result).GetProperty("next").GetString(), Is.EqualTo("Fix it."));
            Assert.That(Structured(result).GetProperty("output").GetString(), Is.EqualTo("boom"));
        }

        [Test]
        public void EvalOrPreview_WithGateClosed_PreviewsInsteadOfReturningExitEight()
        {
            var runner = Runner();
            var status = new ScriptedCommand("status").Answer(0, StatusPayload(false));
            var eval = new ScriptedCommand("eval");
            var preview = new ScriptedCommand("preview").Answer(0, PreviewJson());

            var result = Eval(runner, status, eval, preview, previewRequested: false);

            Assert.That(eval.Calls, Is.Empty);
            Assert.That(preview.Calls, Has.Count.EqualTo(1));
            Assert.That(preview.Calls[0], Is.EqualTo(new[]
            {
                "MakeWalls();", "--json", "--transaction", "Add walls", "--label", "eval",
            }));

            Assert.That(result.IsError, Is.False);
            Assert.That(Text(result), Does.Contain("PREVIEWED, not applied"));
            Assert.That(Text(result), Does.Contain("transaction gate is CLOSED"));
            Assert.That(Text(result), Does.Contain("options bar"));
            Assert.That(Text(result), Does.Contain("pendingChange.state"));
            Assert.That(Text(result), Does.Contain("State: awaiting-human"));
            Assert.That(Text(result), Does.Contain("created 2 walls"));

            Assert.That(Structured(result).GetProperty("previewed").GetBoolean(), Is.True);
            Assert.That(Structured(result).GetProperty("gateOpen").GetBoolean(), Is.False);
            Assert.That(Structured(result).GetProperty("changeSetId").GetString(), Is.EqualTo("cs01"));
            Assert.That(Structured(result).GetProperty("state").GetString(), Is.EqualTo("awaiting-human"));
            Assert.That(Structured(result).GetProperty("exitCode").GetInt32(), Is.EqualTo(0));
        }

        [Test]
        public void EvalOrPreview_WithGateOpenButPreviewRequested_StillPreviews()
        {
            var runner = Runner();
            var status = new ScriptedCommand("status").Answer(0, StatusPayload(true));
            var eval = new ScriptedCommand("eval");
            var preview = new ScriptedCommand("preview").Answer(0, PreviewJson());

            var result = Eval(runner, status, eval, preview, previewRequested: true);

            Assert.That(eval.Calls, Is.Empty);
            Assert.That(preview.Calls, Has.Count.EqualTo(1));
            Assert.That(Text(result), Does.Contain("a preview was explicitly requested"));
            Assert.That(Structured(result).GetProperty("previewed").GetBoolean(), Is.True);
            Assert.That(Structured(result).GetProperty("gateOpen").GetBoolean(), Is.True);
        }

        [Test]
        public void EvalOrPreview_WithNoSelectedSession_TreatsTheGateAsClosed()
        {
            var runner = Runner();
            var status = new ScriptedCommand("status").Answer(0, StatusPayload(null));
            var eval = new ScriptedCommand("eval");
            var preview = new ScriptedCommand("preview").Answer(0, PreviewJson());

            Eval(runner, status, eval, preview, previewRequested: false);

            Assert.That(eval.Calls, Is.Empty);
            Assert.That(preview.Calls, Has.Count.EqualTo(1));
        }

        [Test]
        public void EvalOrPreview_WhenStatusFails_PassesThatResultThroughAndRunsNothingElse()
        {
            var runner = Runner();
            var status = new ScriptedCommand("status").Answer(2, string.Empty, "no Revit process found");
            var eval = new ScriptedCommand("eval");
            var preview = new ScriptedCommand("preview");

            var result = Eval(runner, status, eval, preview, previewRequested: false);

            Assert.That(eval.Calls, Is.Empty);
            Assert.That(preview.Calls, Is.Empty);
            Assert.That(result.IsError, Is.True);
            Assert.That(Structured(result).GetProperty("exitCode").GetInt32(), Is.EqualTo(2));
            Assert.That(Text(result), Does.Contain("no Revit process found"));
        }

        [Test]
        public void EvalOrPreview_WhenThePreviewVerbFails_PassesItThroughWithoutClaimingAPreview()
        {
            var runner = Runner();
            var status = new ScriptedCommand("status").Answer(0, StatusPayload(false));
            var eval = new ScriptedCommand("eval");
            var preview = new ScriptedCommand("preview").Answer(7, string.Empty, "A preview needs a transaction name.");

            var result = Eval(runner, status, eval, preview, previewRequested: false);

            Assert.That(result.IsError, Is.True);
            Assert.That(Structured(result).GetProperty("exitCode").GetInt32(), Is.EqualTo(7));
            Assert.That(Structured(result).TryGetProperty("previewed", out _), Is.False);
        }

        [Test]
        public void EvalOrPreview_WithARefusedDryRun_ReportsTheFailuresAndAsksForNoHuman()
        {
            var runner = Runner();
            var status = new ScriptedCommand("status").Answer(0, StatusPayload(false));
            var eval = new ScriptedCommand("eval");
            var preview = new ScriptedCommand("preview").Answer(
                0, PreviewJson(state: "previewed-refused", changeSetId: string.Empty, added: 0,
                    failures: new[] { "Error: Wall is too short" }));

            var result = Eval(runner, status, eval, preview, previewRequested: false);

            Assert.That(Text(result), Does.Contain("REFUSED"));
            Assert.That(Text(result), Does.Contain("Wall is too short"));
            Assert.That(Text(result), Does.Not.Contain("options bar"));
            Assert.That(Structured(result).GetProperty("state").GetString(), Is.EqualTo("previewed-refused"));
        }

        [Test]
        public void PreviewOptions_WithTwoOptions_ReplacesThenAppends()
        {
            var runner = Runner();
            var preview = new ScriptedCommand("preview")
                .Answer(0, PreviewJson(changeSetId: "cs01", label: "narrow", optionIndex: 0, optionCount: 1))
                .Answer(0, PreviewJson(changeSetId: "cs02", label: "wide", optionIndex: 1, optionCount: 2, added: 3));

            var result = HarnessTools.PreviewOptions(
                runner,
                preview,
                new[]
                {
                    new PreviewOption { Label = "narrow", Snippet = "Narrow();" },
                    new PreviewOption { Label = "wide", Snippet = "Wide();" },
                },
                transaction: "Add duct",
                usings: null, timeoutSeconds: null, repo: null);

            Assert.That(preview.Calls, Has.Count.EqualTo(2));
            Assert.That(preview.Calls[0], Is.EqualTo(new[]
            {
                "Narrow();", "--json", "--transaction", "Add duct", "--label", "narrow",
            }));
            Assert.That(preview.Calls[1], Is.EqualTo(new[]
            {
                "Wide();", "--json", "--transaction", "Add duct", "--label", "wide", "--append",
            }));

            Assert.That(Text(result), Does.Contain("1/2 narrow: awaiting-human"));
            Assert.That(Text(result), Does.Contain("2/2 wide: awaiting-human"));
            Assert.That(Text(result), Does.Contain("options bar"));
            Assert.That(Text(result), Does.Contain("pendingChange.state"));

            var options = Structured(result).GetProperty("options");
            Assert.That(options.GetArrayLength(), Is.EqualTo(2));
            Assert.That(options[0].GetProperty("label").GetString(), Is.EqualTo("narrow"));
            Assert.That(options[1].GetProperty("changeSetId").GetString(), Is.EqualTo("cs02"));
            Assert.That(options[1].GetProperty("added").GetInt64(), Is.EqualTo(3));
            Assert.That(Structured(result).GetProperty("optionCount").GetInt32(), Is.EqualTo(2));
        }

        [Test]
        public void PreviewOptions_WithNoOptions_ReturnsUsageExitSevenWithoutRunningAnything()
        {
            var runner = Runner();
            var preview = new ScriptedCommand("preview");

            var result = HarnessTools.PreviewOptions(
                runner, preview, new PreviewOption[0], "T", null, null, null, null, null);

            Assert.That(preview.Calls, Is.Empty);
            Assert.That(result.IsError, Is.True);
            Assert.That(Structured(result).GetProperty("exitCode").GetInt32(), Is.EqualTo(7));
            Assert.That(Text(result), Does.Contain("at least one option"));
        }

        [Test]
        public void PreviewOptions_WithAnEmptySnippet_ReturnsUsageExitSevenWithoutRunningAnything()
        {
            var runner = Runner();
            var preview = new ScriptedCommand("preview");

            var result = HarnessTools.PreviewOptions(
                runner,
                preview,
                new[]
                {
                    new PreviewOption { Label = "ok", Snippet = "Fine();" },
                    new PreviewOption { Label = "bad", Snippet = "   " },
                },
                "T", null, null, null, null, null);

            Assert.That(preview.Calls, Is.Empty);
            Assert.That(Structured(result).GetProperty("exitCode").GetInt32(), Is.EqualTo(7));
            Assert.That(Text(result), Does.Contain("option 2"));
        }

        [Test]
        public void PreviewOptions_WhenAnOptionFails_StopsAndReportsWhichOne()
        {
            var runner = Runner();
            var preview = new ScriptedCommand("preview")
                .Answer(0, PreviewJson(label: "narrow"))
                .Answer(5, string.Empty, "timed out");

            var result = HarnessTools.PreviewOptions(
                runner,
                preview,
                new[]
                {
                    new PreviewOption { Label = "narrow", Snippet = "Narrow();" },
                    new PreviewOption { Label = "wide", Snippet = "Wide();" },
                    new PreviewOption { Label = "widest", Snippet = "Widest();" },
                },
                "T", null, null, null, null, null);

            Assert.That(preview.Calls, Has.Count.EqualTo(2), "the third option must not run after a failure");
            Assert.That(result.IsError, Is.True);
            Assert.That(Structured(result).GetProperty("exitCode").GetInt32(), Is.EqualTo(5));
            Assert.That(Structured(result).GetProperty("failedOption").GetInt32(), Is.EqualTo(2));
            Assert.That(Text(result), Does.Contain("2/3 wide: FAILED (exit 5)"));
        }

        [Test]
        public void PreviewOptions_WithARefusedOption_ListsItsFailuresOnTheOptionLine()
        {
            var runner = Runner();
            var preview = new ScriptedCommand("preview").Answer(
                0, PreviewJson(state: "previewed-refused", changeSetId: string.Empty, label: "narrow", added: 0,
                    failures: new[] { "Error: Duct has no connector" }));

            var result = HarnessTools.PreviewOptions(
                runner, preview, new[] { new PreviewOption { Label = "narrow", Snippet = "Narrow();" } },
                "T", null, null, null, null, null);

            Assert.That(Text(result), Does.Contain("1/1 narrow: previewed-refused"));
            Assert.That(Text(result), Does.Contain("failure: Error: Duct has no connector"));
        }

        [Test]
        public void PreviewOptions_WithAnUnlabelledOption_NamesItByPosition()
        {
            var runner = Runner();
            var preview = new ScriptedCommand("preview").Answer(0, PreviewJson());

            var result = HarnessTools.PreviewOptions(
                runner, preview, new[] { new PreviewOption { Snippet = "Only();" } },
                "T", null, null, null, null, null);

            Assert.That(preview.Calls[0], Is.EqualTo(new[]
            {
                "Only();", "--json", "--transaction", "T", "--label", "option 1",
            }));
            Assert.That(Text(result), Does.Contain("1/1 option 1"));
        }

        [Test]
        public void ReadGateOpen_WithAnUnreadablePayload_ReturnsNull()
        {
            Assert.That(StatusJson.ReadGateOpen("not json"), Is.Null);
            Assert.That(StatusJson.ReadGateOpen("{\"selected\":{}}"), Is.Null);
            Assert.That(StatusJson.ReadGateOpen(null), Is.Null);
            Assert.That(StatusJson.ReadGateOpen("{\"selected\":{\"gateOpen\":true}}"), Is.True);
        }

        [Test]
        public void Decide_AppliesOnlyWhenTheGateIsOpenAndNoPreviewWasAskedFor()
        {
            Assert.That(EvalPreviewDecision.Decide(gateOpen: true, previewRequested: false), Is.True);
            Assert.That(EvalPreviewDecision.Decide(gateOpen: true, previewRequested: true), Is.False);
            Assert.That(EvalPreviewDecision.Decide(gateOpen: false, previewRequested: false), Is.False);
            Assert.That(EvalPreviewDecision.Decide(gateOpen: false, previewRequested: true), Is.False);
        }

        [Test]
        public void PreviewSummary_WithANonPreviewPayload_ParsesAsNull()
        {
            Assert.That(PreviewSummary.Parse("{\"kind\":\"eval\",\"ok\":true}"), Is.Null);
            Assert.That(PreviewSummary.Parse("garbage"), Is.Null);
        }
    }
}
