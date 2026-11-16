using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using NUnit.Framework;
using RvtDevHarness.Protocol;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// WP-1.14: <c>RequestDispatcher.Dispatch</c> refuses with <c>busy</c> when called on the recorded Revit UI
    /// thread. <c>RequestDispatcher</c> itself uses <c>UIApplication</c>/<c>ExternalEvent</c> and cannot be
    /// link-compiled, so the decision lives in the Revit-free <see cref="PythonBridge.RefuseDispatchOnUiThread"/>
    /// (tested here on real threads, same pattern as <see cref="PythonBridgeTests"/>) and the wiring in
    /// <c>RequestDispatcher.cs</c> is pinned by source pins. Also pins the corrected <c>InvokePython</c> doc comment.
    /// Process-wide static state (liveness, the UI thread id), so SetUp/TearDown reset the bridge.
    /// </summary>
    [TestFixture]
    public class RequestDispatcherUiThreadTests
    {
        [SetUp]
        public void SetUp() => PythonBridge.ResetForTests();

        [TearDown]
        public void TearDown() => PythonBridge.ResetForTests();

        [Test]
        public void Refuse_OnTheRecordedUiThread_IsBusy_ConstantMessage_CarriesId()
        {
            ErrorResponse? fromUi = null;
            Exception? uiError = null;
            using var done = new ManualResetEventSlim(false);

            var ui = new Thread(() =>
            {
                try
                {
                    PythonBridge.MarkLive();
                    fromUi = PythonBridge.RefuseDispatchOnUiThread(Environment.CurrentManagedThreadId, "req-1");
                }
                catch (Exception ex)
                {
                    uiError = ex;
                }
                finally
                {
                    done.Set();
                }
            });
            ui.IsBackground = true;
            ui.Start();
            Assert.That(done.Wait(TimeSpan.FromSeconds(30)), Is.True, "the UI thread did not finish");
            Assert.That(ui.Join(TimeSpan.FromSeconds(30)), Is.True);
            Assert.That(uiError, Is.Null);

            Assert.That(fromUi, Is.Not.Null);
            Assert.That(fromUi!.Code, Is.EqualTo(ErrorCodes.Busy));
            Assert.That(fromUi.Message, Is.EqualTo(PythonBridge.DispatchUiThreadRefusal));
            Assert.That(fromUi.Message, Is.EqualTo("Dispatch must not be called on the Revit UI thread"));
            Assert.That(fromUi.Id, Is.EqualTo("req-1"));
        }

        [Test]
        public void Refuse_OnTheTestThread_WhenAnotherThreadIsTheUiThread_ReturnsNull()
        {
            // A dedicated "UI" thread runs MarkLive and stays alive (a dead thread's id may be reused) until the
            // other callers are done. Kills "compare to the wrong id" and "always refuse".
            using var marked = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            var uiId = 0;
            Exception? uiError = null;

            var ui = new Thread(() =>
            {
                try
                {
                    PythonBridge.MarkLive();
                    uiId = Environment.CurrentManagedThreadId;
                    marked.Set();
                    release.Wait(TimeSpan.FromSeconds(30));
                }
                catch (Exception ex)
                {
                    uiError = ex;
                    marked.Set();
                }
            });
            ui.IsBackground = true;
            ui.Start();
            Assert.That(marked.Wait(TimeSpan.FromSeconds(30)), Is.True, "the UI thread did not mark live");
            Assert.That(uiError, Is.Null);
            Assert.That(PythonBridge.UiThreadId, Is.EqualTo(uiId));
            Assert.That(uiId, Is.Not.EqualTo(Environment.CurrentManagedThreadId), "the test thread must not be the recorded UI thread");

            var fromTest = PythonBridge.RefuseDispatchOnUiThread(Environment.CurrentManagedThreadId, "req-2");

            ErrorResponse? fromOther = new ErrorResponse();
            var other = new Thread(() => fromOther = PythonBridge.RefuseDispatchOnUiThread(Environment.CurrentManagedThreadId, "req-3"));
            other.Start();
            Assert.That(other.Join(TimeSpan.FromSeconds(30)), Is.True);

            release.Set();
            Assert.That(ui.Join(TimeSpan.FromSeconds(30)), Is.True);

            Assert.That(fromTest, Is.Null, "a transport thread must not be refused");
            Assert.That(fromOther, Is.Null, "a third thread must not be refused");
        }

        [Test]
        public void Refuse_NotLive_ReturnsNull_ForAnyThread()
        {
            PythonBridge.ResetForTests();
            Assert.That(PythonBridge.UiThreadId, Is.EqualTo(0));

            Assert.That(PythonBridge.RefuseDispatchOnUiThread(Environment.CurrentManagedThreadId, "r"), Is.Null);
            Assert.That(PythonBridge.RefuseDispatchOnUiThread(0, "r"), Is.Null);
            Assert.That(PythonBridge.RefuseDispatchOnUiThread(1, "r"), Is.Null);
        }

        [Test]
        public void Refuse_AfterMarkStopped_ReturnsNull()
        {
            PythonBridge.MarkLive();
            var refused = PythonBridge.RefuseDispatchOnUiThread(Environment.CurrentManagedThreadId, "r");
            Assert.That(refused, Is.Not.Null);
            Assert.That(refused!.Code, Is.EqualTo(ErrorCodes.Busy));

            PythonBridge.MarkStopped();
            Assert.That(PythonBridge.RefuseDispatchOnUiThread(Environment.CurrentManagedThreadId, "r"), Is.Null);
        }

        [Test]
        public void Refuse_NullRequestId_StillRefuses_NoThrow()
        {
            PythonBridge.MarkLive();

            ErrorResponse? refused = null;
            Assert.DoesNotThrow(() => refused = PythonBridge.RefuseDispatchOnUiThread(Environment.CurrentManagedThreadId, null));

            Assert.That(refused, Is.Not.Null);
            Assert.That(refused!.Code, Is.EqualTo(ErrorCodes.Busy));
            Assert.That(refused.Message, Is.EqualTo(PythonBridge.DispatchUiThreadRefusal));
            Assert.That(refused.Id, Is.Not.Null);
        }

        // ---- Source pins: the wiring in RequestDispatcher.cs (Revit-bound, cannot be linked) ----------------

        [Test]
        public void RequestDispatcher_CallsTheRefusalWithTheCallersOwnThreadId_Once()
        {
            var source = RepoSource.ReadShim("RequestDispatcher.cs");

            Assert.That(
                RepoSource.Count(source, @"PythonBridge\.RefuseDispatchOnUiThread\(Environment\.CurrentManagedThreadId, requestId\)"),
                Is.EqualTo(1));
            Assert.That(
                RepoSource.Count(source, @"PythonBridge\.UiThreadId"),
                Is.EqualTo(0),
                "passing the recorded id instead of the caller's own would refuse every caller");
        }

        [Test]
        public void RequestDispatcher_Refusal_PrecedesTheClaimTheRaiseAndTheWait()
        {
            var source = RepoSource.ReadShim("RequestDispatcher.cs");

            var call = source.IndexOf("PythonBridge.RefuseDispatchOnUiThread(", StringComparison.Ordinal);
            Assert.That(call, Is.GreaterThan(0));

            foreach (var later in new[] { "new WorkItem(", "TryClaim(", ".Raise()", ".Wait(" })
            {
                var index = source.IndexOf(later, StringComparison.Ordinal);
                Assert.That(index, Is.GreaterThan(call), "the UI-thread refusal must come before '" + later + "'");
            }
        }

        [Test]
        public void RequestDispatcher_WaitAndOnQueued_AreUnchanged()
        {
            var source = RepoSource.ReadShim("RequestDispatcher.cs");

            Assert.That(RepoSource.Count(source, @"\.Wait\("), Is.EqualTo(1));
            Assert.That(RepoSource.Count(source, @"onQueued\?\.Invoke\(\)"), Is.EqualTo(1));
        }

        // ---- The InvokePython doc comment (comment-only change, ContractVersion stays 3) --------------------

        [Test]
        public void HarnessContract_InvokePythonDoc_NamesBothResponseTypes()
        {
            var path = Path.Combine(RepoSource.RepoRoot, "src", "RvtDevHarness.Protocol", "HarnessContract.cs");
            var source = File.ReadAllText(path);

            var lines = new[]
            {
                "/// Forwards a request to the registered Python host and returns JSON that is either an",
                "/// <see cref=\"ErrorResponse\"/> or a <see cref=\"CoreResultResponse\"/> (the host's keys sit under the result's",
                "/// <c>Data</c>). Never throws: any failure (including no host registered, or a call on the Revit UI thread,",
                "/// which is refused with <c>busy</c>) comes back as an <see cref=\"ErrorResponse\"/> JSON.",
            };

            var from = 0;
            foreach (var line in lines)
            {
                Assert.That(source, Does.Contain(line), "missing doc line: " + line);
                var index = source.IndexOf(line, from, StringComparison.Ordinal);
                Assert.That(index, Is.GreaterThanOrEqualTo(from), "doc line out of order: " + line);
                from = index + line.Length;
            }

            Assert.That(RepoSource.Count(source, Regex.Escape("returns the host's RESPONSE JSON")), Is.EqualTo(0));
            // ContractVersion is declared in Messages.cs (ProtocolConstants), not HarnessContract.cs: pin it there.
            var messages = File.ReadAllText(Path.Combine(RepoSource.RepoRoot, "src", "RvtDevHarness.Protocol", "Messages.cs"));
            Assert.That(RepoSource.Count(messages, @"ContractVersion\s*=\s*3"), Is.EqualTo(1));
            Assert.That(
                RepoSource.Count(source, @"string InvokePython\(string op, string requestJson, string\? runId, long timeoutMs\);"),
                Is.EqualTo(1));
        }
    }
}
