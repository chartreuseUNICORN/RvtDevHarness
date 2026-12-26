using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Cli.Snippets;
using RvtDevHarness.Mcp;
using RvtDevHarness.Mcp.Compile;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The compiler inside the MCP server and the API lookup that shares its references, against
    /// <see cref="FakeRevitApi"/> and with a stand-in for the one <c>dotnet build</c> a Revit year needs.
    /// </summary>
    [TestFixture]
    public class InProcessSnippetCompilerTests
    {
        private const string Year = "2025";

        private string _dir = string.Empty;
        private CliEnvironment _env = null!;
        private FirstBuild _firstBuild = null!;
        private InProcessSnippetCompiler _compiler = null!;

        /// <summary>Leaves behind what the scratch project's build does: its project file, output and reference list.</summary>
        private sealed class FirstBuild : ISnippetCompiler
        {
            private readonly string _api;

            public FirstBuild(string api) { _api = api; }

            public int Calls { get; private set; }
            public bool Fails { get; set; }

            public SnippetBuild Compile(string wrapperSource, string revitVersion, CliEnvironment env, out int exitCode)
            {
                Calls++;
                exitCode = Fails ? ExitCodes.Failure : ExitCodes.Ok;
                if (Fails)
                {
                    return new SnippetBuild { Log = "error NU1301: no network" };
                }

                var dir = DotnetBuildSnippetCompiler.ScratchDirFor(env, revitVersion);
                var output = DotnetBuildSnippetCompiler.AssemblyPathFor(dir, revitVersion);
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                File.WriteAllText(output, string.Empty);
                File.WriteAllText(Path.Combine(dir, DotnetBuildSnippetCompiler.ProjectFileName), DotnetBuildSnippetCompiler.SnippetProject);
                File.WriteAllLines(
                    Path.Combine(dir, DotnetBuildSnippetCompiler.ReferencesFileName),
                    new[] { "symbols:TRACE,R25" }.Append(_api).Concat(FakeRevitApi.FrameworkPaths));
                return new SnippetBuild { AssemblyPath = output };
            }
        }

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "rvth-inproc-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            var api = Path.Combine(_dir, "RevitAPI.dll");
            File.WriteAllBytes(api, FakeRevitApi.Assembly);
            File.WriteAllText(Path.ChangeExtension(api, ".xml"),
                "<doc><members><member name=\"M:Autodesk.Revit.DB.Document.Post(System.String,System.String,System.Int64)\">" +
                "<summary>\n Posts a failure. More.\n</summary><param name=\"severity\">warning or error</param>" +
                "<exception cref=\"T:System.ArgumentException\">When <paramref name=\"id\"/> is bad.</exception></member></members></doc>");
            _env = new CliEnvironment(
                new FakeProcessLister(), new FakePipeProber(), new FakeFileHasher(), new FakeShimLocator(),
                new StringWriter(), new StringWriter(), _dir, appDataRoot: _dir, localAppDataRoot: _dir);
            _firstBuild = new FirstBuild(api);
            _compiler = new InProcessSnippetCompiler(_firstBuild);
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(_dir, recursive: true);
        }

        private SnippetBuild Compile(string source, out int exitCode, string year = Year) =>
            _compiler.Compile(SnippetWrapper.Generate(source, SnippetKind.Eval, null, "T"), year, _env, out exitCode);

        [Test]
        public void Compile_BuildsOnceForAYear_ThenWritesEverythingTheShimLoads()
        {
            var first = Compile("result = 1;", out var exitCode);
            Assert.That(exitCode, Is.Zero, first.Log);
            Assert.That(File.ReadAllBytes(first.AssemblyPath), Is.Not.Empty);
            Assert.That(File.Exists(Path.ChangeExtension(first.AssemblyPath, ".pdb")), Is.True);
            Assert.That(File.ReadAllText(Path.ChangeExtension(first.AssemblyPath, ".stamp.json")), Does.Contain(first.SidecarStamp!));

            var second = Compile("result = 2;", out exitCode);
            Assert.That(exitCode, Is.Zero);
            Assert.That(second.SidecarStamp, Is.Not.EqualTo(first.SidecarStamp));
            Assert.That(_firstBuild.Calls, Is.EqualTo(1));
        }

        /// <summary>
        /// .NET Framework reads only Windows PDBs in stack traces by default; a portable one there means exceptions with no line.
        /// </summary>
        [TestCase("2023", true)]
        [TestCase("2024", true)]
        [TestCase("2025", false)]
        [TestCase("2027", false)]
        [Platform("Win")]
        public void Compile_WritesThePdbTheRevitYearCanRead(string year, bool windowsPdb)
        {
            var build = Compile("result = 1;", out var exitCode, year);
            Assert.That(exitCode, Is.Zero, build.Log);
            var pdb = File.ReadAllBytes(Path.ChangeExtension(build.AssemblyPath, ".pdb"));
            var expected = windowsPdb ? "Microsoft C/C++ MSF 7.00" : "BSJB";
            Assert.That(System.Text.Encoding.ASCII.GetString(pdb, 0, expected.Length), Is.EqualTo(expected));
        }

        [Test]
        public void Compile_WritesToAFolderOfThisProcess_AndRemovesThoseOfEndedOnes()
        {
            var dir = DotnetBuildSnippetCompiler.ScratchDirFor(_env, Year);
            var ended = Directory.CreateDirectory(Path.Combine(dir, "mcp-" + int.MaxValue)).FullName;
            var build = Compile("result = 1;", out _);
            Assert.That(Path.GetDirectoryName(build.AssemblyPath), Is.EqualTo(Path.Combine(dir, "mcp-" + Environment.ProcessId)));
            Assert.That(Directory.Exists(ended), Is.False);
        }

        [Test]
        public void Compile_AnError_HasTheAgentsLine_AndTheClosestRealMember()
        {
            const string source = "var a = 1;\ndoc.Psot(\"warning\", \"x\", 1);";
            var build = Compile(source, out var exitCode);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Failure));
            var error = build.Diagnostics.Single();
            Assert.That(error.Code, Is.EqualTo("CS1061"));
            Assert.That(error.Line, Is.EqualTo(2));
            Assert.That(error.Column, Is.EqualTo(5));
            Assert.That(error.Suggestions, Does.Contain("void Document.Post(string severity, string text, long id)"));
        }

        [TestCase("doc.Post(\"warning\");", "void Document.Post(string severity, string text, long id)")]
        [TestCase("var x = new FailuresProcessingEventArgs();", "Autodesk.Revit.DB.Events.FailuresProcessingEventArgs (add 'Autodesk.Revit.DB.Events' to usings)")]
        [TestCase("var x = new ElementID(1);", "Autodesk.Revit.DB.ElementId")]
        public void Compile_AWrongCallOrType_SuggestsTheRealOne(string source, string expected)
        {
            Assert.That(Compile(source, out _).Diagnostics.SelectMany(d => d.Suggestions), Does.Contain(expected));
        }

        [Test]
        public void Compile_AMissingVariable_SuggestsNothing()
        {
            Assert.That(Compile("w.Foo();", out _).Diagnostics.Single().Suggestions, Is.Empty);
        }

        [Test]
        public void Compile_WhenTheYearCannotBePrepared_KeepsTheLog_AndTriesAgainNextTime()
        {
            _firstBuild.Fails = true;
            var build = Compile("result = 1;", out var exitCode);
            Assert.That(exitCode, Is.EqualTo(ExitCodes.Failure));
            Assert.That(build.Log, Does.Contain("NU1301"));
            Assert.That(build.Diagnostics, Is.Empty, "it says nothing about the agent's code");

            _firstBuild.Fails = false;
            Compile("result = 1;", out exitCode);
            Assert.That(exitCode, Is.Zero);
        }

        // ---- revit_api ----

        private CallToolResult Look(string action, string? query = null, string? snippet = null, string? year = Year, int? offset = null, int? limit = null, SessionEntry[]? sessions = null)
        {
            var source = new FakeSessionSource();
            source.Set(sessions ?? new SessionEntry[0]);
            return new RevitApiLookup(() => _env, source, null, _compiler).Answer(action, query, snippet, null, year, offset, limit);
        }

        private static JsonElement Fields(CallToolResult result) => result.StructuredContent!.Value;

        private static string Output(CallToolResult result) => Fields(result).GetProperty("output").GetString()!;

        [Test]
        public void Search_FindsEveryWord_AndPages()
        {
            Assert.That(Output(Look("search", "document post")), Does.Contain("Document.Post(").And.Contain("Posts a failure."));

            var page = Look("search", "transaction", limit: 2);
            Assert.That(Fields(page).GetProperty("next_offset").GetInt32(), Is.EqualTo(2));
            var rest = Look("search", "transaction", offset: 2, limit: 200);
            Assert.That(Fields(rest).TryGetProperty("next_offset", out _), Is.False);
            Assert.That(Output(rest), Is.Not.EqualTo(Output(page)));
        }

        [Test]
        public void Member_ShowsItsDocumentation_ATypeShowsItsMembers()
        {
            var post = Output(Look("member", "Document.Post"));
            Assert.That(post, Does.Contain("severity: warning or error").And.Contain("throws ArgumentException"));
            Assert.That(Output(Look("member", "Autodesk.Revit.DB.ElementId")), Does.Contain("long ElementId.Value { get; }"));
            Assert.That(Output(Look("member", "ElementId.ElementId")), Does.Contain("ElementId.ElementId(long v)"));
        }

        [TestCase("Document.Titel", "Document.Title")]
        [TestCase("Documnet", "Autodesk.Revit.DB.Document")]
        [TestCase("Documnet.Title", "Autodesk.Revit.DB.Document")]
        public void Member_ThatDoesNotExist_FailsAndNamesTheClosest(string query, string expected)
        {
            var result = Look("member", query);
            Assert.That(result.IsError, Is.True);
            Assert.That(Fields(result).GetProperty("error").GetProperty("name").GetString(), Is.EqualTo("not-in-api"));
            Assert.That(Output(result), Does.Contain(expected));
        }

        [Test]
        public void Check_CompilesAndRunsNothing()
        {
            Assert.That(Look("check", snippet: "doc.Title").IsError, Is.False);

            var bad = Look("check", snippet: "doc.Titel");
            Assert.That(Fields(bad).GetProperty("diagnostics")[0].GetProperty("line").GetInt32(), Is.EqualTo(1));
            Assert.That(Fields(bad).GetProperty("change").GetString(), Is.EqualTo("none"));
        }

        [Test]
        public void Year_ComesFromTheOnlyYearRunning_AndIsAskedForOtherwise()
        {
            Assert.That(Look("check", snippet: "1", year: null).IsError, Is.True);
            Assert.That(Look("check", snippet: "1", year: null, sessions: new[] { FakeSessionSource.On(1, 7500, Year) }).IsError, Is.False);
            Assert.That(
                Look("check", snippet: "1", year: null, sessions: new[] { FakeSessionSource.On(1, 7500, "2024"), FakeSessionSource.On(2, 7501, Year) }).IsError,
                Is.True);
            Assert.That(Look("search", "x", year: "R25").IsError, Is.True);
        }

        [Test]
        public void BadArguments_AreNamed()
        {
            foreach (var result in new[] { Look("find", "x"), Look("search"), Look("check"), Look("search", "x", offset: -1), Look("search", "x", limit: 500) })
            {
                Assert.That(Fields(result).GetProperty("exitCode").GetInt32(), Is.EqualTo(ExitCodes.UsageOrConfig));
            }
        }
    }
}
