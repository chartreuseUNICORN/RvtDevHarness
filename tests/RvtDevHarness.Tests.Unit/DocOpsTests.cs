using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using RvtDevHarness.Core.Docs;
using RvtDevHarness.Protocol;

namespace Autodesk.Revit.Exceptions
{
    // Test-only stand-ins that live in the Revit exception namespace, so the namespace-based classifier and the
    // revit-refused mapping can be exercised without Revit. Never referenced outside this test project.
    internal class FakeRevitApiException : Exception
    {
        public FakeRevitApiException(string message) : base(message) { }
    }
}

namespace RvtDevHarness.Tests.Unit
{
    internal sealed class DerivedFakeRevitApiException : Autodesk.Revit.Exceptions.FakeRevitApiException
    {
        public DerivedFakeRevitApiException(string message) : base(message) { }
    }

    /// <summary>
    /// The five <c>core.doc.*</c> ops (WP-DOC), driven Revit-free through <see cref="DocOps"/>'s injectable seams:
    /// argument rules, the gate rail (checked inside the work item, before ANY session or file call), targeting,
    /// the close/switch/open policies, response shapes, and the revit-refused vs exception mapping.
    /// </summary>
    [TestFixture]
    public class DocOpsTests
    {
        private const string ListOp = "core.doc.list";
        private const string RecentOp = "core.doc.recent";
        private const string OpenOp = "core.doc.open";
        private const string SwitchOp = "core.doc.switch";
        private const string CloseOp = "core.doc.close";

        private string _temp = string.Empty;
        private DocFakeKernel _kernel = null!;
        private DocFakeSession _session = null!;
        private int _factoryCalls;
        private int _recentCalls;
        private RecentFileSnapshot _recent = null!;

        [SetUp]
        public void SetUp()
        {
            _temp = Path.Combine(Path.GetTempPath(), "rvth-docops-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_temp);
            _kernel = new DocFakeKernel { GateOpen = true };
            _session = new DocFakeSession();
            _factoryCalls = 0;
            _recentCalls = 0;
            _recent = new RecentFileSnapshot { RevitVersion = "2024", IniFound = true, SectionFound = true };
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                Directory.Delete(_temp, true);
            }
            catch (IOException)
            {
            }
        }

        // --- helpers -----------------------------------------------------------------------------------------------

        private IDocSession Factory(object app)
        {
            _factoryCalls++;
            Assert.That(app, Is.SameAs(_kernel.UiApp), "the session must be built from the work item's own app object");
            return _session;
        }

        private RecentFileSnapshot Reader(string version)
        {
            _recentCalls++;
            Assert.That(version, Is.EqualTo(_kernel.RevitVersion));
            return _recent;
        }

        private static string Body(string op, Dictionary<string, object?>? fields = null, string id = "id1")
        {
            var obj = new Dictionary<string, object?> { ["v"] = 2L, ["op"] = op, ["id"] = id };
            if (fields != null)
            {
                foreach (var pair in fields)
                {
                    obj[pair.Key] = pair.Value;
                }
            }
            return JsonCodec.Serialize(obj);
        }

        private static Dictionary<string, object?> F(params object?[] pairs)
        {
            var d = new Dictionary<string, object?>();
            for (var i = 0; i < pairs.Length; i += 2)
            {
                d[(string)pairs[i]!] = pairs[i + 1];
            }
            return d;
        }

        private PipeResponse List(string body) => DocOps.List(_kernel, ListOp, body, null, Factory);
        private PipeResponse Recent(string body) => DocOps.Recent(_kernel, RecentOp, body, Reader);
        private PipeResponse Open(string body) => DocOps.Open(_kernel, OpenOp, body, null, Factory, Reader);
        private PipeResponse Switch(string body) => DocOps.Switch(_kernel, SwitchOp, body, null, Factory);
        private PipeResponse Close(string body) => DocOps.Close(_kernel, CloseOp, body, null, Factory);

        private static Dictionary<string, object?> Data(PipeResponse response, string op)
        {
            Assert.That(response, Is.InstanceOf<CoreResultResponse>(), Describe(response));
            var result = (CoreResultResponse)response;
            Assert.That(result.Op, Is.EqualTo(op));
            return (Dictionary<string, object?>)JsonCodec.Parse(result.Data)!;
        }

        private static Dictionary<string, object?> Ok(PipeResponse response, string op)
        {
            var data = Data(response, op);
            Assert.That(((CoreResultResponse)response).Ok, Is.True, JsonCodec.Serialize(data));
            Assert.That(data.ContainsKey("refused"), Is.False);
            return data;
        }

        private static string AssertRefused(PipeResponse response, string op, string code)
        {
            var data = Data(response, op);
            Assert.That(((CoreResultResponse)response).Ok, Is.False);
            Assert.That(data["refused"], Is.EqualTo(code), JsonCodec.Serialize(data));
            Assert.That(data["message"], Is.InstanceOf<string>().And.Not.Empty);
            return (string)data["message"]!;
        }

        private static string Describe(PipeResponse response) =>
            response is ErrorResponse e ? "error " + e.Code + ": " + e.Message : response.GetType().Name;

        private string TempFile(string name)
        {
            var path = Path.Combine(_temp, name);
            File.WriteAllText(path, "not really a Revit file");
            return path;
        }

        private void AssertNoSessionUse()
        {
            Assert.That(_factoryCalls, Is.Zero, "no session may be created");
            Assert.That(_session.Calls, Is.Empty, "no session call may be made");
        }

        // --- argument rules ----------------------------------------------------------------------------------------

        [TestCase("path", @"C:\m\a.rvt")]
        [TestCase("index", 1L)]
        [TestCase("title", "a")]
        public void ListAndRecent_RefuseAnyTargetField(string key, object value)
        {
            AssertRefused(List(Body(ListOp, F(key, value))), ListOp, DocOps.BadArguments);
            AssertRefused(Recent(Body(RecentOp, F(key, value))), RecentOp, DocOps.BadArguments);
            Assert.That(_kernel.DispatchCalls, Is.Zero);
            Assert.That(_recentCalls, Is.Zero);
        }

        [Test]
        public void Open_NeedsExactlyOneOfPathOrIndex_AndNoTitle()
        {
            AssertRefused(Open(Body(OpenOp)), OpenOp, DocOps.BadArguments);
            AssertRefused(Open(Body(OpenOp, F("path", @"C:\m\a.rvt", "index", 1L))), OpenOp, DocOps.BadArguments);
            AssertRefused(Open(Body(OpenOp, F("title", "a"))), OpenOp, DocOps.BadArguments);
            AssertRefused(Open(Body(OpenOp, F("path", @"C:\m\a.rvt", "title", "a"))), OpenOp, DocOps.BadArguments);
            Assert.That(_kernel.DispatchCalls, Is.Zero);
        }

        [Test]
        public void SwitchAndClose_NeedExactlyOneOfPathOrTitle_AndNoIndex()
        {
            foreach (var (call, op) in new (Func<string, PipeResponse>, string)[] { (Switch, SwitchOp), (Close, CloseOp) })
            {
                AssertRefused(call(Body(op)), op, DocOps.BadArguments);
                AssertRefused(call(Body(op, F("path", @"C:\m\a.rvt", "title", "a"))), op, DocOps.BadArguments);
                AssertRefused(call(Body(op, F("index", 1L))), op, DocOps.BadArguments);
                AssertRefused(call(Body(op, F("title", "a", "index", 1L))), op, DocOps.BadArguments);
            }
            Assert.That(_kernel.DispatchCalls, Is.Zero);
        }

        [TestCase("a.rvt")]
        [TestCase(@"m\a.rvt")]
        [TestCase(@"C:a.rvt")]
        [TestCase(@"\m\a.rvt")]
        [TestCase(@".\a.rvt")]
        [TestCase(@"..\a.rvt")]
        public void RelativePath_IsBadArguments(string path)
        {
            AssertRefused(Open(Body(OpenOp, F("path", path))), OpenOp, DocOps.BadArguments);
            AssertRefused(Switch(Body(SwitchOp, F("path", path))), SwitchOp, DocOps.BadArguments);
            AssertRefused(Close(Body(CloseOp, F("path", path))), CloseOp, DocOps.BadArguments);
            Assert.That(_kernel.DispatchCalls, Is.Zero);
        }

        [TestCase(@"\\?\C:\a.rvt")]
        [TestCase(@"\\.\C:\a.rvt")]
        public void DevicePrefixedPath_IsBadArguments(string path)
        {
            // Audit M2: the Win32 extended-length / device prefixes are refused before anything is dispatched.
            AssertRefused(Open(Body(OpenOp, F("path", path))), OpenOp, DocOps.BadArguments);
            AssertRefused(Switch(Body(SwitchOp, F("path", path))), SwitchOp, DocOps.BadArguments);
            AssertRefused(Close(Body(CloseOp, F("path", path))), CloseOp, DocOps.BadArguments);
            Assert.That(_kernel.DispatchCalls, Is.Zero);
        }

        [TestCase(0L)]
        [TestCase(-1L)]
        public void IndexBelowOne_IsBadArguments(long index)
        {
            AssertRefused(Open(Body(OpenOp, F("index", index))), OpenOp, DocOps.BadArguments);
            Assert.That(_kernel.DispatchCalls, Is.Zero);
        }

        [Test]
        public void WrongJsonTypes_AreBadArguments()
        {
            AssertRefused(Open(Body(OpenOp, F("index", "2"))), OpenOp, DocOps.BadArguments);
            AssertRefused(Open(Body(OpenOp, F("index", 2.5))), OpenOp, DocOps.BadArguments);
            AssertRefused(Open(Body(OpenOp, F("index", null))), OpenOp, DocOps.BadArguments);
            AssertRefused(Open(Body(OpenOp, F("path", 5L))), OpenOp, DocOps.BadArguments);
            AssertRefused(Open(Body(OpenOp, F("path", ""))), OpenOp, DocOps.BadArguments);
            AssertRefused(Open(Body(OpenOp, F("path", new List<object?> { @"C:\a.rvt" }))), OpenOp, DocOps.BadArguments);
            AssertRefused(Switch(Body(SwitchOp, F("title", true))), SwitchOp, DocOps.BadArguments);
            AssertRefused(Switch(Body(SwitchOp, F("title", ""))), SwitchOp, DocOps.BadArguments);
            AssertRefused(Close(Body(CloseOp, F("title", null))), CloseOp, DocOps.BadArguments);
            AssertRefused(List(Body(ListOp, F("timeoutMs", "60000"))), ListOp, DocOps.BadArguments);
            Assert.That(_kernel.DispatchCalls, Is.Zero);
        }

        [Test]
        public void BadArguments_EchoesTheRequestId()
        {
            var response = Open(Body(OpenOp, id: "abc123"));

            Assert.That(response.Id, Is.EqualTo("abc123"));
        }

        [TestCase("not json")]
        [TestCase("[1,2]")]
        [TestCase("")]
        public void MalformedBody_IsAnExceptionError(string body)
        {
            var response = Switch(body);

            Assert.That(response, Is.InstanceOf<ErrorResponse>());
            Assert.That(((ErrorResponse)response).Code, Is.EqualTo(ErrorCodes.Exception));
            Assert.That(((ErrorResponse)response).Message, Does.StartWith("malformed request"));
            Assert.That(_kernel.DispatchCalls, Is.Zero);
        }

        [Test]
        public void IdAndTimeout_ArePassedToDispatchUnchanged()
        {
            _session.Add("a", @"C:\m\a.rvt", active: true);

            List(Body(ListOp, F("timeoutMs", 300000L), id: "req-7"));
            Assert.That(_kernel.LastRequestId, Is.EqualTo("req-7"));
            Assert.That(_kernel.LastTimeoutMs, Is.EqualTo(300000L));
            Assert.That(_kernel.LastOpLabel, Is.EqualTo(ListOp));

            List(Body(ListOp));
            Assert.That(_kernel.LastTimeoutMs, Is.Zero, "absent -> 0, so the dispatcher applies its default");

            List(Body(ListOp, F("timeoutMs", -5L)));
            Assert.That(_kernel.LastTimeoutMs, Is.EqualTo(-5L), "<= 0 is passed through; the dispatcher defaults it");
        }

        [Test]
        public void OnQueued_IsForwardedToDispatch()
        {
            var queued = 0;
            DocOps.List(_kernel, ListOp, Body(ListOp), () => queued++, Factory);

            Assert.That(queued, Is.EqualTo(1));
        }

        // --- gate rail ---------------------------------------------------------------------------------------------

        [Test]
        public void GateClosed_RefusesOpenSwitchClose_WithZeroSessionOrFileUse()
        {
            _kernel.GateOpen = false;
            _session.Add("a", @"C:\m\a.rvt", active: true).Add("b", @"C:\m\b.rvt");

            var responses = new[]
            {
                Open(Body(OpenOp, F("path", @"C:\m\c.rvt"))),
                Open(Body(OpenOp, F("index", 1L))),
                Switch(Body(SwitchOp, F("title", "b"))),
                Close(Body(CloseOp, F("title", "b"))),
            };

            foreach (var response in responses)
            {
                Assert.That(response, Is.InstanceOf<ErrorResponse>(), Describe(response));
                var error = (ErrorResponse)response;
                Assert.That(error.Code, Is.EqualTo(ErrorCodes.GateClosed));
                Assert.That(error.Message, Is.EqualTo(DocOps.GateClosedMessage));
            }

            Assert.That(_kernel.DispatchCalls, Is.EqualTo(4), "the gate is read inside the dispatched work item");
            AssertNoSessionUse();
            Assert.That(_recentCalls, Is.Zero, "the recent list is a file probe; it comes after the gate");
            Assert.That(_session.Docs.Count, Is.EqualTo(2));
        }

        [Test]
        public void GateClosed_ListAndRecentStillWork()
        {
            _kernel.GateOpen = false;
            _session.Add("a", @"C:\m\a.rvt", active: true);

            Ok(List(Body(ListOp)), ListOp);
            Ok(Recent(Body(RecentOp)), RecentOp);
        }

        // --- list --------------------------------------------------------------------------------------------------

        [Test]
        public void List_ShapesEveryDocWithEveryKey_InApplicationOrder()
        {
            _session.Add("a", @"C:\m\a.rvt", active: true, workshared: true, centralPath: @"\\srv\c\a.rvt")
                .Add("Untitled", "", modified: true)
                .Add("link", @"C:\m\link.rvt", linked: true, centralPath: @"\\ignored.rvt");

            var data = Ok(List(Body(ListOp)), ListOp);

            Assert.That(data["count"], Is.EqualTo(3L));
            var docs = (List<object?>)data["documents"]!;
            Assert.That(docs.Count, Is.EqualTo(3));

            var first = (Dictionary<string, object?>)docs[0]!;
            Assert.That(first.Keys, Is.EqualTo(new[]
            {
                "title", "path", "active", "workshared", "detached", "centralPath", "modified", "linked", "family", "readOnlyFile",
            }));
            Assert.That(first["title"], Is.EqualTo("a"));
            Assert.That(first["active"], Is.EqualTo(true));
            Assert.That(first["centralPath"], Is.EqualTo(@"\\srv\c\a.rvt"));

            var second = (Dictionary<string, object?>)docs[1]!;
            Assert.That(second["path"], Is.EqualTo(""));
            Assert.That(second["modified"], Is.EqualTo(true));
            Assert.That(second["centralPath"], Is.Null);

            var third = (Dictionary<string, object?>)docs[2]!;
            Assert.That(third["linked"], Is.EqualTo(true));
            Assert.That(third["centralPath"], Is.Null, "centralPath is a string only when workshared");

            Assert.That(_session.Calls, Is.EqualTo(new[] { "ListDocuments" }), "list only reads");
        }

        // --- recent ------------------------------------------------------------------------------------------------

        [Test]
        public void Recent_RunsOnTheTransportThread_AndShapesTheSnapshot()
        {
            _kernel.GateOpen = false;
            _recent.IniPath = @"C:\u\Revit.ini";
            _recent.IniLastWriteUtc = new DateTime(2026, 12, 23, 23, 25, 46, DateTimeKind.Utc);
            _recent.Files.Add(new RecentFileEntry { Index = 1, Path = @"C:\m\a.rvt", Exists = true });
            _recent.Files.Add(new RecentFileEntry { Index = 3, Path = @"C:\m\c.rvt", Exists = false });

            var response = Recent(Body(RecentOp, id: "r9"));
            var data = Ok(response, RecentOp);

            Assert.That(_kernel.DispatchCalls, Is.Zero, "recent never dispatches");
            Assert.That(response.Id, Is.EqualTo("r9"));
            Assert.That(data.Keys, Is.EqualTo(new[] { "revitVersion", "iniPath", "iniFound", "iniLastWriteUtc", "files", "note" }));
            Assert.That(data["revitVersion"], Is.EqualTo("2024"));
            Assert.That(data["iniPath"], Is.EqualTo(@"C:\u\Revit.ini"));
            Assert.That(data["iniFound"], Is.EqualTo(true));
            Assert.That(data["iniLastWriteUtc"], Is.EqualTo("2026-12-23T23:25:46Z"));
            Assert.That(data["note"], Is.Null);
            var files = (List<object?>)data["files"]!;
            var second = (Dictionary<string, object?>)files[1]!;
            Assert.That(second["index"], Is.EqualTo(3L));
            Assert.That(second["path"], Is.EqualTo(@"C:\m\c.rvt"));
            Assert.That(second["exists"], Is.EqualTo(false));
        }

        [Test]
        public void Recent_UncEntry_ReportsExistsAsJsonNull()
        {
            // Audit M3: the reader leaves exists null for a UNC path; the wire shape carries a JSON null.
            _recent.Files.Add(new RecentFileEntry { Index = 1, Path = @"\\srv\share\a.rvt", Exists = null });

            var data = Ok(Recent(Body(RecentOp)), RecentOp);

            var first = (Dictionary<string, object?>)((List<object?>)data["files"]!)[0]!;
            Assert.That(first.ContainsKey("exists"), Is.True);
            Assert.That(first["exists"], Is.Null);
        }

        [Test]
        public void Recent_Unavailable_IsStillOk_WithNullsAndANote()
        {
            _recent = new RecentFileSnapshot { RevitVersion = "2024", Note = "no Revit.ini at X" };

            var data = Ok(Recent(Body(RecentOp)), RecentOp);

            Assert.That(data["iniFound"], Is.EqualTo(false));
            Assert.That(data["iniPath"], Is.Null);
            Assert.That(data["iniLastWriteUtc"], Is.Null);
            Assert.That((List<object?>)data["files"]!, Is.Empty);
            Assert.That(data["note"], Is.EqualTo("no Revit.ini at X"));
        }

        // --- targeting ---------------------------------------------------------------------------------------------

        [Test]
        public void Target_PathMatchIsCaseInsensitiveAfterGetFullPath()
        {
            _session.Add("a", @"C:\M\Models\A.rvt", active: true).Add("b", @"C:\M\Models\B.rvt");

            var data = Ok(Switch(Body(SwitchOp, F("path", @"c:\m\models\sub\..\b.RVT"))), SwitchOp);

            Assert.That(_session.LastActivateTarget!.Title, Is.EqualTo("b"));
            Assert.That(data["changed"], Is.EqualTo(true));
        }

        [Test]
        public void Target_TitleMatchIsExact()
        {
            _session.Add("a", @"C:\m\a.rvt", active: true).Add("B", @"C:\m\b.rvt");

            AssertRefused(Switch(Body(SwitchOp, F("title", "b"))), SwitchOp, DocOps.NotFound);
            AssertRefused(Switch(Body(SwitchOp, F("title", "B "))), SwitchOp, DocOps.NotFound);
            Ok(Switch(Body(SwitchOp, F("title", "B"))), SwitchOp);
        }

        [Test]
        public void Target_AmbiguousTitle_ListsThePaths()
        {
            _session.Add("a", @"C:\m\a.rvt", active: true).Add("x", @"C:\one\x.rvt").Add("x", @"D:\two\x.rvt");

            var message = AssertRefused(Close(Body(CloseOp, F("title", "x"))), CloseOp, DocOps.AmbiguousTitle);

            Assert.That(message, Does.Contain(@"C:\one\x.rvt").And.Contain(@"D:\two\x.rvt"));
            Assert.That(_session.CountOf("CloseUnmodified"), Is.Zero);
        }

        [Test]
        public void Target_AmbiguityIgnoresLinkedDocs()
        {
            _session.Add("a", @"C:\m\a.rvt", active: true).Add("x", @"C:\one\x.rvt").Add("x", @"D:\link\x.rvt", linked: true);

            Ok(Close(Body(CloseOp, F("title", "x"))), CloseOp);
            Assert.That(_session.LastCloseTarget!.Path, Is.EqualTo(@"C:\one\x.rvt"));
        }

        [Test]
        public void Target_LinkedMatch_IsRefusedAsLinked()
        {
            _session.Add("a", @"C:\m\a.rvt", active: true).Add("lnk", @"C:\m\lnk.rvt", linked: true);

            AssertRefused(Switch(Body(SwitchOp, F("title", "lnk"))), SwitchOp, DocOps.Linked);
            AssertRefused(Close(Body(CloseOp, F("path", @"C:\m\lnk.rvt"))), CloseOp, DocOps.Linked);
            Assert.That(_session.CountOf("Activate"), Is.Zero);
            Assert.That(_session.CountOf("CloseUnmodified"), Is.Zero);
        }

        [Test]
        public void Target_NotFound()
        {
            _session.Add("a", @"C:\m\a.rvt", active: true);

            AssertRefused(Switch(Body(SwitchOp, F("path", @"C:\m\zzz.rvt"))), SwitchOp, DocOps.NotFound);
            AssertRefused(Close(Body(CloseOp, F("title", "zzz"))), CloseOp, DocOps.NotFound);
        }

        // --- close -------------------------------------------------------------------------------------------------

        [Test]
        public void Close_ActiveDocument_IsRefused_NoCloseCall()
        {
            _session.Add("a", @"C:\m\a.rvt", active: true).Add("b", @"C:\m\b.rvt");

            var message = AssertRefused(Close(Body(CloseOp, F("title", "a"))), CloseOp, DocOps.ActiveDocument);

            Assert.That(message, Does.Contain("switch to another document first"));
            Assert.That(_session.CountOf("CloseUnmodified"), Is.Zero);
        }

        [Test]
        public void Close_ModifiedDocument_IsRefused_NoCloseCall()
        {
            _session.Add("a", @"C:\m\a.rvt", active: true).Add("b", @"C:\m\b.rvt", modified: true);

            AssertRefused(Close(Body(CloseOp, F("title", "b"))), CloseOp, DocOps.Modified);

            Assert.That(_session.CountOf("CloseUnmodified"), Is.Zero);
            Assert.That(_session.Docs.Count, Is.EqualTo(2));
        }

        [Test]
        public void Close_UnmodifiedNonActive_ClosesWithoutSaving_AndReportsRemaining()
        {
            _session.Add("a", @"C:\m\a.rvt", active: true).Add("b", @"C:\m\b.rvt").Add("c", @"C:\m\c.rvt");

            var data = Ok(Close(Body(CloseOp, F("path", @"C:\m\b.rvt"))), CloseOp);

            Assert.That(_session.CountOf("CloseUnmodified"), Is.EqualTo(1));
            Assert.That(_session.LastCloseTarget!.Title, Is.EqualTo("b"));
            Assert.That(_session.LastCloseTarget.Modified, Is.False);
            Assert.That(_session.LastCloseTarget.Active, Is.False);
            var closed = (Dictionary<string, object?>)data["closed"]!;
            Assert.That(closed["title"], Is.EqualTo("b"));
            Assert.That(closed["path"], Is.EqualTo(@"C:\m\b.rvt"));
            Assert.That(data["remaining"], Is.EqualTo(2L));
        }

        [Test]
        public void Close_Cancelled_IsCloseCancelled()
        {
            _session.Add("a", @"C:\m\a.rvt", active: true).Add("b", @"C:\m\b.rvt");
            _session.CloseResult = DocCloseOutcome.Cancelled;

            AssertRefused(Close(Body(CloseOp, F("title", "b"))), CloseOp, DocOps.CloseCancelled);
        }

        [TestCase(DocCloseOutcome.RefusedModified, DocOps.Modified)]
        [TestCase(DocCloseOutcome.RefusedActive, DocOps.ActiveDocument)]
        [TestCase(DocCloseOutcome.RefusedLinked, DocOps.Linked)]
        public void Close_AdapterLastMomentRefusal_IsMapped(object outcome, string code)
        {
            _session.Add("a", @"C:\m\a.rvt", active: true).Add("b", @"C:\m\b.rvt");
            _session.CloseResult = (DocCloseOutcome)outcome;

            AssertRefused(Close(Body(CloseOp, F("title", "b"))), CloseOp, code);
        }

        [Test]
        public void Close_NeverSavedUnmodifiedDoc_CanBeClosed()
        {
            _session.Add("a", @"C:\m\a.rvt", active: true).Add("Project1", "");

            var data = Ok(Close(Body(CloseOp, F("title", "Project1"))), CloseOp);

            Assert.That(((Dictionary<string, object?>)data["closed"]!)["path"], Is.EqualTo(""));
        }

        // --- switch ------------------------------------------------------------------------------------------------

        [Test]
        public void Switch_AlreadyActive_IsUnchanged_WithNoRevitCall()
        {
            _session.Add("a", @"C:\m\a.rvt", active: true).Add("b", @"C:\m\b.rvt");

            var data = Ok(Switch(Body(SwitchOp, F("title", "a"))), SwitchOp);

            Assert.That(data["changed"], Is.EqualTo(false));
            Assert.That(((Dictionary<string, object?>)data["document"]!)["title"], Is.EqualTo("a"));
            Assert.That(_session.Calls, Is.EqualTo(new[] { "ListDocuments" }));
        }

        [Test]
        public void Switch_ActivatesTheTarget_AndReportsTheNowActiveDoc()
        {
            _session.Add("a", @"C:\m\a.rvt", active: true).Add("b", @"C:\m\b.rvt");

            var data = Ok(Switch(Body(SwitchOp, F("title", "b"))), SwitchOp);

            Assert.That(data["changed"], Is.EqualTo(true));
            var doc = (Dictionary<string, object?>)data["document"]!;
            Assert.That(doc["title"], Is.EqualTo("b"));
            Assert.That(doc["active"], Is.EqualTo(true));
            Assert.That(_session.CountOf("Activate"), Is.EqualTo(1));
            Assert.That(_session.CountOf("OpenFile"), Is.Zero);
        }

        [TestCase(2, 3, true)]
        [TestCase(2, 2, false)]
        [TestCase(2, 1, true)]
        public void Switch_PostCheckMismatch_IsRefused(int before, int after, bool activeIsTarget)
        {
            _session.Add("a", @"C:\m\a.rvt", active: true).Add("b", @"C:\m\b.rvt");
            _session.ActivateResult = new DocActivateOutcome { CountBefore = before, CountAfter = after, ActiveIsTarget = activeIsTarget };

            AssertRefused(Switch(Body(SwitchOp, F("title", "b"))), SwitchOp, DocOps.SwitchMismatch);
        }

        [Test]
        public void Switch_NeverSavedTarget_IsNoPath()
        {
            _session.Add("a", @"C:\m\a.rvt", active: true).Add("Project1", "");

            AssertRefused(Switch(Body(SwitchOp, F("title", "Project1"))), SwitchOp, DocOps.NoPath);
            Assert.That(_session.CountOf("Activate"), Is.Zero);
        }

        // --- open --------------------------------------------------------------------------------------------------

        [Test]
        public void Open_ByPath_OpensAFreshFile()
        {
            _session.Add("a", @"C:\m\a.rvt", active: true);
            var file = TempFile("New Model.rvt");

            var data = Ok(Open(Body(OpenOp, F("path", file))), OpenOp);

            Assert.That(_session.LastOpenPath, Is.EqualTo(file));
            Assert.That(_session.CountOf("ProbeFile"), Is.EqualTo(1));
            Assert.That(data.Keys, Is.EqualTo(new[] { "document", "alreadyOpen", "resolvedFrom", "recentIndex", "upgradedFrom" }));
            Assert.That(data["alreadyOpen"], Is.EqualTo(false));
            Assert.That(data["resolvedFrom"], Is.EqualTo("path"));
            Assert.That(data["recentIndex"], Is.Null);
            Assert.That(data["upgradedFrom"], Is.Null);
            var doc = (Dictionary<string, object?>)data["document"]!;
            Assert.That(doc["path"], Is.EqualTo(file));
            Assert.That(doc["active"], Is.EqualTo(true));
        }

        [Test]
        public void Open_PostCheck_CountUnchanged_IsOpenMismatch()
        {
            // Revit "opened" the file by replacing the active doc's identity: the path matches and it is active, but
            // the count did not grow by one.
            _session.Add("a", @"C:\m\a.rvt", active: true);
            var file = TempFile("swap.rvt");
            _session.OpenBehavior = (docs, path) => docs[0].Path = path;

            var message = AssertRefused(Open(Body(OpenOp, F("path", file))), OpenOp, DocOps.OpenMismatch);

            Assert.That(_session.CountOf("OpenFile"), Is.EqualTo(1));
            Assert.That(message, Does.Contain(file));
            Assert.That(message, Does.Contain("from 1 to 1"));
        }

        [Test]
        public void Open_PostCheck_NothingOpened_IsOpenMismatch_NotTheOldActiveDoc()
        {
            _session.Add("a", @"C:\m\a.rvt", active: true);
            var file = TempFile("ghost.rvt");
            _session.OpenBehavior = (docs, path) => { };

            var message = AssertRefused(Open(Body(OpenOp, F("path", file))), OpenOp, DocOps.OpenMismatch);

            Assert.That(message, Does.Contain(file));
            Assert.That(message, Does.Contain(@"'a' (C:\m\a.rvt)"), "names what is active now");
            Assert.That(message, Does.Contain("The file may now be open in Revit; run `rvtharness doc list` (revit_doc_list) before retrying"));
        }

        [Test]
        public void Open_PostCheck_DifferentSpelling_SingleNewActiveNonLinked_IsOk_WithRequestedPath()
        {
            // Audit R1: Revit may report the PathName under another spelling (8.3 short name, mapped drive vs UNC).
            // The single new, active, non-linked document is accepted and reported as Revit sees it.
            _session.Add("a", @"C:\m\a.rvt", active: true);
            var file = TempFile("wanted.rvt");
            const string revitSpelling = @"\\srv\share\WANTED~1.RVT";
            _session.OpenBehavior = (docs, path) =>
            {
                docs[0].Active = false;
                docs.Add(new DocInfo { Title = "wanted", Path = revitSpelling, Active = true });
            };

            var data = Ok(Open(Body(OpenOp, F("path", file))), OpenOp);

            Assert.That(data.Keys, Is.EqualTo(new[] { "document", "alreadyOpen", "resolvedFrom", "recentIndex", "upgradedFrom", "requestedPath" }));
            Assert.That(((Dictionary<string, object?>)data["document"]!)["path"], Is.EqualTo(revitSpelling));
            Assert.That(data["requestedPath"], Is.EqualTo(file));
            Assert.That(data["alreadyOpen"], Is.EqualTo(false));
        }

        [Test]
        public void Open_PostCheck_HostWithTwoLinks_IsOk_WithoutRequestedPath()
        {
            // Audit R1: the host's Revit links are loaded too and appear in Application.Documents; only non-linked
            // documents count.
            _session.Add("a", @"C:\m\a.rvt", active: true);
            var file = TempFile("host.rvt");
            _session.OpenBehavior = (docs, path) =>
            {
                docs[0].Active = false;
                docs.Add(new DocInfo { Title = "host", Path = path, Active = true });
                docs.Add(new DocInfo { Title = "link1", Path = @"C:\m\link1.rvt", Linked = true });
                docs.Add(new DocInfo { Title = "link2", Path = @"C:\m\link2.rvt", Linked = true });
            };

            var data = Ok(Open(Body(OpenOp, F("path", file))), OpenOp);

            Assert.That(data.ContainsKey("requestedPath"), Is.False, "same spelling: no requestedPath");
            Assert.That(((Dictionary<string, object?>)data["document"]!)["path"], Is.EqualTo(file));
        }

        [Test]
        public void Open_PostCheck_TwoNewNonLinked_IsOpenMismatch()
        {
            _session.Add("a", @"C:\m\a.rvt", active: true);
            var file = TempFile("twin.rvt");
            _session.OpenBehavior = (docs, path) =>
            {
                docs[0].Active = false;
                docs.Add(new DocInfo { Title = "twin", Path = path, Active = true });
                docs.Add(new DocInfo { Title = "extra", Path = @"C:\m\extra.rvt" });
            };

            var message = AssertRefused(Open(Body(OpenOp, F("path", file))), OpenOp, DocOps.OpenMismatch);

            Assert.That(message, Does.Contain("from 1 to 3"));
            Assert.That(message, Does.Contain("may now be open"));
        }

        [Test]
        public void Open_PostCheck_OpenedButNotActive_IsOpenMismatch()
        {
            _session.Add("a", @"C:\m\a.rvt", active: true);
            var file = TempFile("background.rvt");
            _session.OpenBehavior = (docs, path) => docs.Add(new DocInfo { Title = "background", Path = path, Active = false });

            var message = AssertRefused(Open(Body(OpenOp, F("path", file))), OpenOp, DocOps.OpenMismatch);

            Assert.That(message, Does.Contain("the requested path is open"));
            Assert.That(message, Does.Contain("'a'"));
        }

        [Test]
        public void Open_PostCheck_LinkedAtThePath_IsOpenMismatch()
        {
            _session.Add("a", @"C:\m\a.rvt", active: true);
            var file = TempFile("linkonly.rvt");
            _session.OpenBehavior = (docs, path) =>
            {
                docs[0].Active = false;
                docs.Add(new DocInfo { Title = "linkonly", Path = path, Active = true, Linked = true });
            };

            AssertRefused(Open(Body(OpenOp, F("path", file))), OpenOp, DocOps.OpenMismatch);
        }

        [Test]
        public void Open_OlderFile_ReportsUpgradedFrom()
        {
            var file = TempFile("old.rvt");
            _session.Probe = new DocFileProbe { IsSavedInCurrentVersion = false, Format = "2023" };

            var data = Ok(Open(Body(OpenOp, F("path", file))), OpenOp);

            Assert.That(data["upgradedFrom"], Is.EqualTo("2023"));
        }

        [Test]
        public void Open_MissingFile_IsFileMissing_NoSessionUse()
        {
            var missing = Path.Combine(_temp, "nope.rvt");

            AssertRefused(Open(Body(OpenOp, F("path", missing))), OpenOp, DocOps.FileMissing);
            AssertNoSessionUse();
        }

        [TestCase("notes.txt")]
        [TestCase("model.rvt.bak")]
        [TestCase("noext")]
        public void Open_WrongExtension_IsBadExtension_NoSessionUse(string name)
        {
            var file = TempFile(name);

            AssertRefused(Open(Body(OpenOp, F("path", file))), OpenOp, DocOps.BadExtension);
            AssertNoSessionUse();
        }

        [TestCase("family.RFA")]
        [TestCase("template.rte")]
        [TestCase("famtemplate.Rft")]
        public void Open_AcceptsEveryRevitExtension_CaseInsensitively(string name)
        {
            Ok(Open(Body(OpenOp, F("path", TempFile(name)))), OpenOp);
        }

        [Test]
        public void Open_CentralModel_IsRefused_NoOpenCall()
        {
            var file = TempFile("central.rvt");
            _session.Probe = new DocFileProbe { IsWorkshared = true, CentralPath = file, IsSavedInCurrentVersion = true };

            var message = AssertRefused(Open(Body(OpenOp, F("path", file))), OpenOp, DocOps.CentralModel);

            Assert.That(message, Does.Contain("local copy"));
            Assert.That(_session.CountOf("OpenFile"), Is.Zero);
        }

        [Test]
        public void Open_CentralModel_CentralPathSpelledDifferently_IsRefused()
        {
            var file = TempFile("central.rvt");
            var respelled = file.ToUpperInvariant().Replace('\\', '/');
            Assert.That(respelled, Is.Not.EqualTo(file));
            _session.Probe = new DocFileProbe { IsWorkshared = true, CentralPath = respelled, IsSavedInCurrentVersion = true };

            AssertRefused(Open(Body(OpenOp, F("path", file))), OpenOp, DocOps.CentralModel);
            Assert.That(_session.CountOf("OpenFile"), Is.Zero);
        }

        [Test]
        public void Open_WorksharedWithEmptyCentralPath_IsRefusedAsCentral()
        {
            var file = TempFile("central.rvt");
            _session.Probe = new DocFileProbe { IsWorkshared = true, CentralPath = string.Empty, IsSavedInCurrentVersion = true };

            AssertRefused(Open(Body(OpenOp, F("path", file))), OpenOp, DocOps.CentralModel);
            Assert.That(_session.CountOf("OpenFile"), Is.Zero);
        }

        [Test]
        public void Open_WorksharedLocalCopy_CentralPathNamesAnotherFile_Opens()
        {
            // Live Revit 2024: BasicFileInfo.IsCentral is TRUE for a local copy; only CentralPath tells them apart.
            var file = TempFile("model_user.rvt");
            var central = Path.Combine(Path.GetDirectoryName(file)!, "central", "model.rvt");
            _session.Probe = new DocFileProbe
            {
                IsWorkshared = true, CentralPath = central, CentralIdentity = FileIdentityResult.DifferentFile,
                IsSavedInCurrentVersion = true,
            };

            Ok(Open(Body(OpenOp, F("path", file))), OpenOp);
            Assert.That(_session.CountOf("OpenFile"), Is.EqualTo(1));
        }

        [Test]
        public void Open_CentralReachedThroughAlias_IdentitySame_IsRefusedAsCentral()
        {
            // Paths differ textually (UNC alias of the same file); identity says same file.
            var file = TempFile("central.rvt");
            var alias = @"\\fileserver\proj\central.rvt";
            Assert.That(PathRules.SamePath(alias, file), Is.False);
            _session.Probe = new DocFileProbe
            {
                IsWorkshared = true, CentralPath = alias, CentralIdentity = FileIdentityResult.SameFile,
                IsSavedInCurrentVersion = true,
            };

            var message = AssertRefused(Open(Body(OpenOp, F("path", file))), OpenOp, DocOps.CentralModel);

            Assert.That(message, Does.Contain("local copy instead"));
            Assert.That(_session.CountOf("OpenFile"), Is.Zero);
        }

        [Test]
        public void Open_WorksharedCentralIdentityUnknown_IsRefusedAsUnconfirmed()
        {
            var file = TempFile("model_user.rvt");
            var central = @"\\unreachable\proj\model.rvt";
            _session.Probe = new DocFileProbe
            {
                IsWorkshared = true, CentralPath = central, CentralIdentity = FileIdentityResult.Unknown,
                IsSavedInCurrentVersion = true,
            };

            var message = AssertRefused(Open(Body(OpenOp, F("path", file))), OpenOp, DocOps.CentralModel);

            Assert.That(message, Does.Contain("could not be confirmed as a different file"));
            Assert.That(message, Does.Contain("open it in Revit yourself"));
            Assert.That(_session.CountOf("OpenFile"), Is.Zero);
        }

        // Enum values as ints: the enums are internal and NUnit test methods must be public.
        [TestCase((int)FileIdentityResult.DifferentFile, (int)CentralCheck.NotCentral)]
        [TestCase((int)FileIdentityResult.SameFile, (int)CentralCheck.Central)]
        [TestCase((int)FileIdentityResult.Unknown, (int)CentralCheck.Unconfirmed)]
        public void PathRules_ClassifyCentral_ByIdentity(int identity, int expected)
        {
            var probe = new DocFileProbe
            {
                IsWorkshared = true, CentralPath = @"C:\central\model.rvt", CentralIdentity = (FileIdentityResult)identity,
            };

            Assert.That(PathRules.ClassifyCentral(probe, @"C:\local\model_user.rvt"), Is.EqualTo((CentralCheck)expected));
        }

        [Test]
        public void PathRules_ClassifyCentral_EmptyOrSamePathIsCentral_EvenIfIdentitySaysDifferent()
        {
            var path = @"C:\proj\model.rvt";
            Assert.That(PathRules.ClassifyCentral(new DocFileProbe { IsWorkshared = true, CentralPath = "", CentralIdentity = FileIdentityResult.DifferentFile }, path),
                Is.EqualTo(CentralCheck.Central));
            Assert.That(PathRules.ClassifyCentral(new DocFileProbe { IsWorkshared = true, CentralPath = null, CentralIdentity = FileIdentityResult.DifferentFile }, path),
                Is.EqualTo(CentralCheck.Central));
            Assert.That(PathRules.ClassifyCentral(new DocFileProbe { IsWorkshared = true, CentralPath = @"c:/PROJ/model.rvt", CentralIdentity = FileIdentityResult.DifferentFile }, path),
                Is.EqualTo(CentralCheck.Central));
            Assert.That(PathRules.ClassifyCentral(new DocFileProbe { IsWorkshared = false, CentralPath = path, CentralIdentity = FileIdentityResult.SameFile }, path),
                Is.EqualTo(CentralCheck.NotCentral));
        }

        [Test]
        public void Open_NotWorkshared_IsNotRefusedAsCentral()
        {
            var file = TempFile("plain.rvt");
            _session.Probe = new DocFileProbe { IsWorkshared = false, CentralPath = file, IsSavedInCurrentVersion = true };

            Ok(Open(Body(OpenOp, F("path", file))), OpenOp);
            Assert.That(_session.CountOf("OpenFile"), Is.EqualTo(1));
        }

        [Test]
        public void Open_LaterVersion_IsRefused_NoOpenCall()
        {
            var file = TempFile("future.rvt");
            _session.Probe = new DocFileProbe { IsSavedInLaterVersion = true, Format = "2026" };

            AssertRefused(Open(Body(OpenOp, F("path", file))), OpenOp, DocOps.LaterVersion);
            Assert.That(_session.CountOf("OpenFile"), Is.Zero);
        }

        [Test]
        public void Open_ByRecentIndex_InRange()
        {
            var file = TempFile("second.rvt");
            _recent.Files.Add(new RecentFileEntry { Index = 1, Path = TempFile("first.rvt"), Exists = true });
            _recent.Files.Add(new RecentFileEntry { Index = 2, Path = file, Exists = true });

            var data = Ok(Open(Body(OpenOp, F("index", 2L))), OpenOp);

            Assert.That(_session.LastOpenPath, Is.EqualTo(file));
            Assert.That(data["resolvedFrom"], Is.EqualTo("recent"));
            Assert.That(data["recentIndex"], Is.EqualTo(2L));
            Assert.That(_recentCalls, Is.EqualTo(1), "the list is re-read at call time");
        }

        [Test]
        public void Open_ByRecentIndex_OutOfRange()
        {
            _recent.Files.Add(new RecentFileEntry { Index = 1, Path = TempFile("first.rvt"), Exists = true });

            AssertRefused(Open(Body(OpenOp, F("index", 2L))), OpenOp, DocOps.RecentIndexOutOfRange);
            AssertNoSessionUse();
        }

        [Test]
        public void Open_ByRecentIndex_Unavailable()
        {
            _recent = new RecentFileSnapshot { RevitVersion = "2024", Note = "no Revit.ini at X" };

            var message = AssertRefused(Open(Body(OpenOp, F("index", 1L))), OpenOp, DocOps.RecentUnavailable);

            Assert.That(message, Does.Contain("no Revit.ini at X"));
            AssertNoSessionUse();
        }

        [Test]
        public void Open_ByRecentIndex_MissingSection_IsUnavailable()
        {
            _recent = new RecentFileSnapshot { RevitVersion = "2024", IniFound = true, SectionFound = false };

            AssertRefused(Open(Body(OpenOp, F("index", 1L))), OpenOp, DocOps.RecentUnavailable);
        }

        [TestCase("relative.rvt")]
        [TestCase(@"C:relative.rvt")]
        [TestCase(@"\\?\C:\a.rvt")]
        [TestCase(@"\\.\C:\a.rvt")]
        public void Open_ByRecentIndex_RelativeEntry_IsNotAbsolute(string entry)
        {
            _recent.Files.Add(new RecentFileEntry { Index = 1, Path = entry });

            AssertRefused(Open(Body(OpenOp, F("index", 1L))), OpenOp, DocOps.NotAbsolute);
            AssertNoSessionUse();
        }

        [Test]
        public void Open_AlreadyOpenAndActive_ReportsAlreadyOpen_WithNoRevitCall()
        {
            var file = TempFile("a.rvt");
            _session.Add("a", file.ToUpperInvariant(), active: true);

            var data = Ok(Open(Body(OpenOp, F("path", file))), OpenOp);

            Assert.That(data["alreadyOpen"], Is.EqualTo(true));
            Assert.That(_session.Calls, Is.EqualTo(new[] { "ListDocuments" }));
        }

        [Test]
        public void Open_AlreadyOpenNotActive_ActivatesIt_WithThePostCheck()
        {
            var file = TempFile("b.rvt");
            _session.Add("a", @"C:\m\a.rvt", active: true).Add("b", file);

            var data = Ok(Open(Body(OpenOp, F("path", file))), OpenOp);

            Assert.That(data["alreadyOpen"], Is.EqualTo(true));
            Assert.That(((Dictionary<string, object?>)data["document"]!)["title"], Is.EqualTo("b"));
            Assert.That(_session.CountOf("Activate"), Is.EqualTo(1));
            Assert.That(_session.CountOf("OpenFile"), Is.Zero);
            Assert.That(_session.CountOf("ProbeFile"), Is.Zero);

            _session.Docs[0].Active = true;
            _session.Docs[1].Active = false;
            _session.ActivateResult = new DocActivateOutcome { CountBefore = 2, CountAfter = 3, ActiveIsTarget = true };
            AssertRefused(Open(Body(OpenOp, F("path", file))), OpenOp, DocOps.SwitchMismatch);
        }

        [Test]
        public void Open_FileLoadedAsALink_IsRefusedAsLinked()
        {
            var file = TempFile("lnk.rvt");
            _session.Add("a", @"C:\m\a.rvt", active: true).Add("lnk", file, linked: true);

            AssertRefused(Open(Body(OpenOp, F("path", file))), OpenOp, DocOps.Linked);
            Assert.That(_session.CountOf("OpenFile"), Is.Zero);
            Assert.That(_session.CountOf("Activate"), Is.Zero);
        }

        // --- exception mapping -------------------------------------------------------------------------------------

        [Test]
        public void AdapterMappedRevitException_IsRevitRefused_WithTheMessage()
        {
            _session.Add("a", @"C:\m\a.rvt", active: true).Add("b", @"C:\m\b.rvt");
            _session.ThrowOn = "Activate";
            _session.ThrowWith = new DocSessionRefusedException("The active document is modifiable.", null);

            var message = AssertRefused(Switch(Body(SwitchOp, F("title", "b"))), SwitchOp, DocOps.RevitRefused);

            Assert.That(message, Does.Contain("The active document is modifiable."));
        }

        [Test]
        public void AdapterMappedRevitException_OnOpen_IsRevitRefused()
        {
            var file = TempFile("x.rvt");
            _session.ThrowOn = "OpenFile";
            _session.ThrowWith = new DocSessionRefusedException("cannot open", null);

            AssertRefused(Open(Body(OpenOp, F("path", file))), OpenOp, DocOps.RevitRefused);
        }

        [Test]
        public void AnyOtherException_IsAnExceptionError_NotARefusal()
        {
            _session.Add("a", @"C:\m\a.rvt", active: true).Add("b", @"C:\m\b.rvt");
            _session.ThrowOn = "CloseUnmodified";
            _session.ThrowWith = new InvalidOperationException("boom");

            var response = Close(Body(CloseOp, F("title", "b")));

            Assert.That(response, Is.InstanceOf<ErrorResponse>());
            var error = (ErrorResponse)response;
            Assert.That(error.Code, Is.EqualTo(ErrorCodes.Exception));
            Assert.That(error.Message, Is.EqualTo("boom"));
            Assert.That(_kernel.LogCalls, Has.Some.StartsWith("ERROR:"));
        }

        [Test]
        public void AnUnmappedRevitException_ReachingDocOps_IsStillAnExceptionError()
        {
            // Only the adapter maps; a raw Revit exception that escaped it is a bug, not a refusal.
            _session.ThrowOn = "ListDocuments";
            _session.ThrowWith = new Autodesk.Revit.Exceptions.FakeRevitApiException("raw");

            var response = List(Body(ListOp));

            Assert.That(response, Is.InstanceOf<ErrorResponse>());
            Assert.That(((ErrorResponse)response).Code, Is.EqualTo(ErrorCodes.Exception));
        }

        [Test]
        public void RevitExceptionClassifier_MatchesTheRevitNamespaceAndItsSubclasses_Only()
        {
            Assert.That(RevitExceptionClassifier.IsRevitApiException(new Autodesk.Revit.Exceptions.FakeRevitApiException("x")), Is.True);
            Assert.That(RevitExceptionClassifier.IsRevitApiException(new DerivedFakeRevitApiException("x")), Is.True);
            Assert.That(RevitExceptionClassifier.IsRevitApiException(new InvalidOperationException("x")), Is.False);
            Assert.That(RevitExceptionClassifier.IsRevitApiException(new DocSessionRefusedException("x", null)), Is.False);
            Assert.That(RevitExceptionClassifier.IsRevitApiException(null), Is.False);
        }

        // --- pure helpers ------------------------------------------------------------------------------------------

        [TestCase(@"C:\m\a.rvt", true)]
        [TestCase(@"c:/m/a.rvt", true)]
        [TestCase(@"\\srv\share\a.rvt", true)]
        [TestCase(@"C:a.rvt", false)]
        [TestCase(@"\a.rvt", false)]
        [TestCase(@"\\", false)]
        [TestCase(@"\\\x\a.rvt", false)]
        [TestCase(@"\\?\C:\a.rvt", false)]
        [TestCase(@"\\.\C:\a.rvt", false)]
        [TestCase(@"//?/C:/a.rvt", false)]
        [TestCase(@"\\.\pipe\x", false)]
        [TestCase(@"\\.srv\share\a.rvt", true)]
        [TestCase("a.rvt", false)]
        [TestCase("C:\\m\0\\a.rvt", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void PathRules_IsAbsolute(string? path, bool expected)
        {
            Assert.That(PathRules.IsAbsolute(path), Is.EqualTo(expected));
        }

        [Test]
        public void PathRules_SamePath_NeverMatchesAnEmptyPath()
        {
            Assert.That(PathRules.SamePath("", @"C:\a.rvt"), Is.False);
            Assert.That(PathRules.SamePath("", ""), Is.False);
            Assert.That(PathRules.SamePath(@"C:\A.RVT", @"c:\a.rvt"), Is.True);
        }
    }
}
