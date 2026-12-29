using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Cli.Commands;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// <c>rvtharness doc &lt;verb&gt;</c> (WP-DOC §1): target-option validation before any pipe contact, the request
    /// fields actually written to the pipe, and the outcome mapping (0 ok, 1 refusal / failure / no-core, 8 gate closed)
    /// in both human and <c>--json</c> output. Every exchange runs against a real named pipe (<see cref="DocCliFakeServer"/>).
    /// </summary>
    [TestFixture]
    public class DocCommandTests
    {
        private const string DocA =
            "{\"title\":\"a\",\"path\":\"C:\\\\m\\\\a.rvt\",\"active\":true,\"workshared\":true,\"detached\":false," +
            "\"centralPath\":\"\\\\\\\\srv\\\\a.rvt\",\"modified\":true,\"linked\":false,\"family\":false,\"readOnlyFile\":false}";

        private const string DocB =
            "{\"title\":\"b\",\"path\":\"\",\"active\":false,\"workshared\":false,\"detached\":false," +
            "\"centralPath\":null,\"modified\":false,\"linked\":false,\"family\":true,\"readOnlyFile\":true}";

        private string _tempDir = string.Empty;
        private string? _originalSessionBaseDir;
        private Func<string, string?>? _originalTokenEnv;
        private StringWriter _out = new StringWriter();
        private StringWriter _err = new StringWriter();
        private CliEnvironment _env = null!;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessDocCommandTests", Guid.NewGuid().ToString("N"));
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

        private int RunDoc(params string[] args) => Program.Run(new[] { "doc" }.Concat(args).ToArray(), _env);

        private static Dictionary<string, object?> ParseObject(string json) => (Dictionary<string, object?>)JsonCodec.Parse(json)!;

        // ---- argument validation: exit 7, pipe never opened -------------------------------------------------------

        [TestCase("")]
        [TestCase("frobnicate")]
        [TestCase("list|--path|a.rvt")]
        [TestCase("list|--title|a")]
        [TestCase("recent|--index|1")]
        [TestCase("open")]
        [TestCase("open|--path|a.rvt|--index|1")]
        [TestCase("open|--title|a")]
        [TestCase("open|--index|0")]
        [TestCase("open|--index|-3")]
        [TestCase("open|--index|two")]
        [TestCase("open|--path|")]
        [TestCase("switch")]
        [TestCase("switch|--path|a.rvt|--title|a")]
        [TestCase("switch|--index|1")]
        [TestCase("close")]
        [TestCase("close|--index|1")]
        [TestCase("close|--title|")]
        [TestCase("list|--timeout|0")]
        [TestCase("list|--bogus")]
        [TestCase("open|--path")]
        public void BadArguments_Exit7_WithoutContactingThePipe(string joined)
        {
            // '|'-joined so an empty value ("open|--path|") survives; "" means no verb at all.
            var args = joined.Length == 0 ? new string[0] : joined.Split('|');
            var original = PipeClient.PipeFactory;
            var opened = 0;
            try
            {
                PipeClient.PipeFactory = (name, options) =>
                {
                    opened++;
                    return original(name, options);
                };

                var exit = RunDoc(args.Concat(new[] { "--pipe", "rvtharness-doctest-never" }).ToArray());

                Assert.That(exit, Is.EqualTo(ExitCodes.UsageOrConfig));
                Assert.That(opened, Is.Zero, "no pipe may be opened for a usage error");
                var errLines = _err.ToString().Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
                Assert.That(errLines, Has.Length.EqualTo(1), "one-line error: " + _err);
                Assert.That(_out.ToString(), Is.Empty);
            }
            finally
            {
                PipeClient.PipeFactory = original;
            }
        }

        [Test]
        public void Help_PrintsUsage_Exit0()
        {
            Assert.That(RunDoc("--help"), Is.EqualTo(ExitCodes.Ok));
            Assert.That(_out.ToString(), Does.Contain("doc <list|recent|open|switch|close>"));
        }

        [Test]
        public void TopLevelUsage_ListsTheDocVerb()
        {
            Assert.That(Program.Run(new[] { "--help" }, _env), Is.EqualTo(ExitCodes.Ok));
            Assert.That(_out.ToString(), Does.Contain("rvtharness doc <list|recent|open|switch|close>"));
            Assert.That(_out.ToString(), Does.Contain("  doc"));
        }

        // ---- request shape -----------------------------------------------------------------------------------------

        [Test]
        public void List_Request_CarriesOnlyTheEnvelopeAndTimeout()
        {
            using var server = DocCliFakeServer.Core(true, "{\"count\":0,\"documents\":[]}");

            Assert.That(RunDoc("list", "--pipe", server.PipeName), Is.EqualTo(ExitCodes.Ok));

            var sent = ParseObject(server.ReceivedLine!);
            Assert.That(sent.Keys, Is.EquivalentTo(new[] { "v", "op", "id", "timeoutMs" }));
            Assert.That(sent["op"], Is.EqualTo("core.doc.list"));
            Assert.That(sent["timeoutMs"], Is.EqualTo(60000L));
            Assert.That((string)sent["id"]!, Does.Match("^[0-9a-f]{8}$"));
        }

        [Test]
        public void Recent_Request_CarriesNoTargetField()
        {
            using var server = DocCliFakeServer.Core(true, "{\"files\":[]}");

            RunDoc("recent", "--pipe", server.PipeName, "--timeout", "5");

            var sent = ParseObject(server.ReceivedLine!);
            Assert.That(sent.Keys, Is.EquivalentTo(new[] { "v", "op", "id", "timeoutMs" }));
            Assert.That(sent["op"], Is.EqualTo("core.doc.recent"));
            Assert.That(sent["timeoutMs"], Is.EqualTo(5000L));
        }

        [Test]
        public void OpenByIndex_Request_CarriesIndexAndTheOpenDefaultTimeout()
        {
            using var server = DocCliFakeServer.Core(true, "{\"document\":" + DocA + ",\"alreadyOpen\":false,\"resolvedFrom\":\"recent\",\"recentIndex\":2,\"upgradedFrom\":null}");

            Assert.That(RunDoc("open", "--index", "2", "--pipe", server.PipeName), Is.EqualTo(ExitCodes.Ok));

            var sent = ParseObject(server.ReceivedLine!);
            Assert.That(sent.Keys, Is.EquivalentTo(new[] { "v", "op", "id", "timeoutMs", "index" }));
            Assert.That(sent["op"], Is.EqualTo("core.doc.open"));
            Assert.That(sent["index"], Is.EqualTo(2L));
            Assert.That(sent["timeoutMs"], Is.EqualTo(300000L));
        }

        [Test]
        public void OpenByRelativePath_IsMadeAbsoluteAgainstTheWorkingDirectory()
        {
            using var server = DocCliFakeServer.Core(true, "{\"document\":" + DocA + ",\"alreadyOpen\":false,\"resolvedFrom\":\"path\",\"recentIndex\":null,\"upgradedFrom\":null}");

            RunDoc("open", "--path", Path.Combine("sub", "..", "models", "a.rvt"), "--pipe", server.PipeName);

            var sent = ParseObject(server.ReceivedLine!);
            Assert.That(sent.Keys, Is.EquivalentTo(new[] { "v", "op", "id", "timeoutMs", "path" }));
            Assert.That(sent["path"], Is.EqualTo(Path.Combine(_tempDir, "models", "a.rvt")));
        }

        [Test]
        public void SwitchByTitle_Request_CarriesTitleOnly()
        {
            using var server = DocCliFakeServer.Core(true, "{\"document\":" + DocA + ",\"changed\":true}");

            RunDoc("switch", "--title", "a", "--pipe", server.PipeName);

            var sent = ParseObject(server.ReceivedLine!);
            Assert.That(sent.Keys, Is.EquivalentTo(new[] { "v", "op", "id", "timeoutMs", "title" }));
            Assert.That(sent["op"], Is.EqualTo("core.doc.switch"));
            Assert.That(sent["title"], Is.EqualTo("a"));
        }

        [Test]
        public void CloseByAbsolutePath_Request_CarriesThePathUnchanged()
        {
            using var server = DocCliFakeServer.Core(true, "{\"closed\":{\"title\":\"b\",\"path\":\"C:\\\\m\\\\b.rvt\"},\"remaining\":1}");

            RunDoc("close", "--path", @"C:\m\b.rvt", "--pipe", server.PipeName);

            var sent = ParseObject(server.ReceivedLine!);
            Assert.That(sent.Keys, Is.EquivalentTo(new[] { "v", "op", "id", "timeoutMs", "path" }));
            Assert.That(sent["op"], Is.EqualTo("core.doc.close"));
            Assert.That(sent["path"], Is.EqualTo(@"C:\m\b.rvt"));
        }

        // ---- success output ----------------------------------------------------------------------------------------

        [Test]
        public void List_Human()
        {
            using var server = DocCliFakeServer.Core(true, "{\"count\":2,\"documents\":[" + DocA + "," + DocB + "]}");

            Assert.That(RunDoc("list", "--pipe", server.PipeName), Is.EqualTo(ExitCodes.Ok));

            TestContext.Out.WriteLine(_out.ToString());
            Assert.That(_out.ToString(), Is.EqualTo(
                "* a  C:\\m\\a.rvt  [workshared, modified]" + Environment.NewLine +
                "  b  (unsaved)  [family, read-only file]" + Environment.NewLine +
                "2 documents open." + Environment.NewLine));
            Assert.That(_err.ToString(), Is.Empty);
        }

        [Test]
        public void List_Json()
        {
            using var server = DocCliFakeServer.Core(true, "{\"count\":1,\"documents\":[" + DocA + "]}");

            Assert.That(RunDoc("list", "--json", "--pipe", server.PipeName), Is.EqualTo(ExitCodes.Ok));

            TestContext.Out.WriteLine(_out.ToString());
            var obj = ParseObject(_out.ToString().Trim());
            Assert.That(obj.Keys, Is.EquivalentTo(new[] { "exitCode", "op", "ok", "data", "error" }));
            Assert.That(obj["exitCode"], Is.EqualTo(0L));
            Assert.That(obj["op"], Is.EqualTo("core.doc.list"));
            Assert.That(obj["ok"], Is.EqualTo(true));
            Assert.That(obj["error"], Is.Null);
            var data = (Dictionary<string, object?>)obj["data"]!;
            Assert.That(data["count"], Is.EqualTo(1L));
            var doc = (Dictionary<string, object?>)((List<object?>)data["documents"]!)[0]!;
            Assert.That(doc["path"], Is.EqualTo(@"C:\m\a.rvt"));
        }

        [Test]
        public void Recent_Human()
        {
            using var server = DocCliFakeServer.Core(true,
                "{\"revitVersion\":\"2024\",\"iniPath\":\"C:\\\\u\\\\Revit.ini\",\"iniFound\":true,\"iniLastWriteUtc\":\"2026-12-23T23:25:46Z\"," +
                "\"files\":[{\"index\":1,\"path\":\"C:\\\\m\\\\a.rvt\",\"exists\":true},{\"index\":2,\"path\":\"C:\\\\m\\\\gone.rvt\",\"exists\":false}]," +
                "\"note\":\"list as of the last Revit exit\"}");

            Assert.That(RunDoc("recent", "--pipe", server.PipeName), Is.EqualTo(ExitCodes.Ok));

            TestContext.Out.WriteLine(_out.ToString());
            Assert.That(_out.ToString(), Is.EqualTo(
                "  1  C:\\m\\a.rvt" + Environment.NewLine +
                "  2  C:\\m\\gone.rvt  (missing)" + Environment.NewLine +
                "Recent list (Revit 2024): C:\\u\\Revit.ini  last written 2026-12-23T23:25:46Z" + Environment.NewLine +
                "Note: list as of the last Revit exit" + Environment.NewLine));
        }

        [Test]
        public void Recent_Human_NullExists_PrintsNotChecked()
        {
            // Audit M3: the Core reports exists:null for a UNC path (never probed on the transport thread).
            using var server = DocCliFakeServer.Core(true,
                "{\"revitVersion\":\"2024\",\"iniPath\":\"C:\\\\u\\\\Revit.ini\",\"iniFound\":true,\"iniLastWriteUtc\":\"2026-12-23T23:25:46Z\"," +
                "\"files\":[{\"index\":1,\"path\":\"\\\\\\\\srv\\\\share\\\\a.rvt\",\"exists\":null},{\"index\":2,\"path\":\"C:\\\\m\\\\b.rvt\",\"exists\":true}]," +
                "\"note\":null}");

            Assert.That(RunDoc("recent", "--pipe", server.PipeName), Is.EqualTo(ExitCodes.Ok));

            Assert.That(_out.ToString(), Is.EqualTo(
                "  1  \\\\srv\\share\\a.rvt  (not checked)" + Environment.NewLine +
                "  2  C:\\m\\b.rvt" + Environment.NewLine +
                "Recent list (Revit 2024): C:\\u\\Revit.ini  last written 2026-12-23T23:25:46Z" + Environment.NewLine));
        }

        [Test]
        public void Open_Human_FromRecentWithUpgrade()
        {
            using var server = DocCliFakeServer.Core(true,
                "{\"document\":" + DocA + ",\"alreadyOpen\":false,\"resolvedFrom\":\"recent\",\"recentIndex\":2,\"upgradedFrom\":\"2023\"}");

            Assert.That(RunDoc("open", "--index", "2", "--pipe", server.PipeName), Is.EqualTo(ExitCodes.Ok));

            TestContext.Out.WriteLine(_out.ToString());
            Assert.That(_out.ToString().TrimEnd(), Is.EqualTo("Opened 'a' (C:\\m\\a.rvt) from recent file 2, upgraded from Revit 2023."));
        }

        [Test]
        public void Open_Human_AlreadyOpen()
        {
            using var server = DocCliFakeServer.Core(true,
                "{\"document\":" + DocA + ",\"alreadyOpen\":true,\"resolvedFrom\":\"path\",\"recentIndex\":null,\"upgradedFrom\":null}");

            RunDoc("open", "--path", @"C:\m\a.rvt", "--pipe", server.PipeName);

            Assert.That(_out.ToString().TrimEnd(), Is.EqualTo("Already open: 'a' (C:\\m\\a.rvt)."));
        }

        [Test]
        public void Switch_Human_ChangedAndUnchanged()
        {
            using (var server = DocCliFakeServer.Core(true, "{\"document\":" + DocA + ",\"changed\":true}"))
            {
                RunDoc("switch", "--title", "a", "--pipe", server.PipeName);
            }
            using (var server = DocCliFakeServer.Core(true, "{\"document\":" + DocA + ",\"changed\":false}"))
            {
                RunDoc("switch", "--title", "a", "--pipe", server.PipeName);
            }

            TestContext.Out.WriteLine(_out.ToString());
            Assert.That(_out.ToString(), Is.EqualTo(
                "Switched to 'a' (C:\\m\\a.rvt)." + Environment.NewLine +
                "'a' (C:\\m\\a.rvt) is already the active document." + Environment.NewLine));
        }

        [Test]
        public void Close_Human_And_Json()
        {
            const string data = "{\"closed\":{\"title\":\"b\",\"path\":\"C:\\\\m\\\\b.rvt\"},\"remaining\":1}";
            using (var server = DocCliFakeServer.Core(true, data))
            {
                Assert.That(RunDoc("close", "--title", "b", "--pipe", server.PipeName), Is.EqualTo(ExitCodes.Ok));
            }
            Assert.That(_out.ToString().TrimEnd(), Is.EqualTo("Closed 'b' (C:\\m\\b.rvt); 1 document remains open."));
            TestContext.Out.WriteLine(_out.ToString());

            _out.GetStringBuilder().Clear();
            using (var server = DocCliFakeServer.Core(true, data))
            {
                Assert.That(RunDoc("close", "--title", "b", "--json", "--pipe", server.PipeName), Is.EqualTo(ExitCodes.Ok));
            }
            TestContext.Out.WriteLine(_out.ToString());
            var obj = ParseObject(_out.ToString().Trim());
            Assert.That(obj["op"], Is.EqualTo("core.doc.close"));
            Assert.That(((Dictionary<string, object?>)obj["data"]!)["remaining"], Is.EqualTo(1L));
        }

        // ---- failure mapping ---------------------------------------------------------------------------------------

        [Test]
        public void Refusal_Exit1_WithRefusedLine()
        {
            using var server = DocCliFakeServer.Core(false,
                "{\"refused\":\"active-document\",\"message\":\"cannot close the active document; switch to another document first\"}");

            var exit = RunDoc("close", "--title", "a", "--pipe", server.PipeName);

            TestContext.Out.WriteLine(_err.ToString());
            Assert.That(exit, Is.EqualTo(ExitCodes.Failure));
            Assert.That(_err.ToString().TrimEnd(), Is.EqualTo(
                "Refused (active-document): cannot close the active document; switch to another document first"));
            Assert.That(_out.ToString(), Is.Empty);
        }

        [Test]
        public void Refusal_Json_CarriesDataAndError()
        {
            using var server = DocCliFakeServer.Core(false, "{\"refused\":\"not-found\",\"message\":\"no open document titled 'z'\"}");

            var exit = RunDoc("switch", "--title", "z", "--json", "--pipe", server.PipeName);

            TestContext.Out.WriteLine(_out.ToString());
            Assert.That(exit, Is.EqualTo(ExitCodes.Failure));
            var obj = ParseObject(_out.ToString().Trim());
            Assert.That(obj["exitCode"], Is.EqualTo(1L));
            Assert.That(obj["ok"], Is.EqualTo(false));
            Assert.That(((Dictionary<string, object?>)obj["data"]!)["refused"], Is.EqualTo("not-found"));
            var error = (Dictionary<string, object?>)obj["error"]!;
            Assert.That(error["code"], Is.EqualTo("not-found"));
            Assert.That(error["message"], Is.EqualTo("no open document titled 'z'"));
        }

        [Test]
        public void GateClosed_Exit8_WithRibbonHint()
        {
            using var server = DocCliFakeServer.Error(ErrorCodes.GateClosed,
                "the transaction gate is closed; a human must open it on the RvtDevHarness ribbon (click 'Gate CLOSED')");

            var exit = RunDoc("open", "--path", @"C:\m\a.rvt", "--pipe", server.PipeName);

            TestContext.Out.WriteLine(_err.ToString());
            Assert.That(exit, Is.EqualTo(ExitCodes.GateClosed));
            Assert.That(_err.ToString(), Does.Contain("Error [gate-closed]"));
            Assert.That(_err.ToString(), Does.Contain("RvtDevHarness ribbon gate toggle ('Gate CLOSED')"));
        }

        [Test]
        public void GateClosed_Json()
        {
            using var server = DocCliFakeServer.Error(ErrorCodes.GateClosed, "the transaction gate is closed");

            var exit = RunDoc("switch", "--title", "a", "--json", "--pipe", server.PipeName);

            Assert.That(exit, Is.EqualTo(ExitCodes.GateClosed));
            var obj = ParseObject(_out.ToString().Trim());
            Assert.That(obj["exitCode"], Is.EqualTo(8L));
            Assert.That(obj["data"], Is.Null);
            Assert.That(((Dictionary<string, object?>)obj["error"]!)["code"], Is.EqualTo(ErrorCodes.GateClosed));
        }

        [Test]
        public void NoCore_Exit1_WithReloadCoreHint()
        {
            using var server = DocCliFakeServer.Error(ErrorCodes.NoCore, "no core is loaded");

            var exit = RunDoc("list", "--pipe", server.PipeName);

            Assert.That(exit, Is.EqualTo(ExitCodes.Failure));
            Assert.That(_err.ToString(), Does.Contain("Error [no-core]: no core is loaded"));
            Assert.That(_err.ToString(), Does.Contain("rvtharness reload-core"));
        }

        [Test]
        public void Exception_Exit1()
        {
            using var server = DocCliFakeServer.Error(ErrorCodes.Exception, "boom");

            Assert.That(RunDoc("list", "--pipe", server.PipeName), Is.EqualTo(ExitCodes.Failure));
            Assert.That(_err.ToString(), Does.Contain("Error [exception]: boom"));
        }

        [Test]
        public void NoPipeListening_Exit3_TransportMessageOnStderr()
        {
            var exit = RunDoc("list", "--pipe", "rvtharness-doctest-" + Guid.NewGuid().ToString("N"));

            Assert.That(exit, Is.EqualTo(ExitCodes.NoShimPipe));
            Assert.That(_err.ToString(), Does.Contain("Could not connect to pipe"));
        }

        [Test]
        public void NoRevitRunning_ReportsDiscoveryExitCode()
        {
            var exit = RunDoc("list");

            Assert.That(exit, Is.EqualTo(ExitCodes.NoRevit));
            Assert.That(_err.ToString(), Is.Not.Empty);
        }
    }
}
