using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using RvtDevHarness.Core;
using RvtDevHarness.Core.Graph;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// A scriptable <see cref="IGraphDispatcher"/> (WP-KG.5c). Counts every call, records every UI work
    /// delegate, and either answers from <see cref="Script"/> (k is the 1-based call number; a non-null
    /// result is returned WITHOUT running the work) or runs the work inline with an opaque object, like
    /// <see cref="FakeHarnessKernel"/> does.
    /// </summary>
    internal sealed class ScriptedDispatcher : IGraphDispatcher
    {
        private readonly object _lock = new object();
        private readonly List<Func<object, PipeResponse>> _works = new List<Func<object, PipeResponse>>();
        private readonly List<string> _labels = new List<string>();
        private readonly List<string> _ids = new List<string>();
        private int _calls;

        public Func<int, PipeResponse?>? Script;

        public int Calls
        {
            get { return Volatile.Read(ref _calls); }
        }

        public Func<object, PipeResponse> Work(int index)
        {
            lock (_lock) { return _works[index]; }
        }

        public string Label(int index)
        {
            lock (_lock) { return _labels[index]; }
        }

        public string RequestId(int index)
        {
            lock (_lock) { return _ids[index]; }
        }

        public PipeResponse Dispatch(string opLabel, string requestId, long timeoutMs, Func<object, PipeResponse> uiWork)
        {
            var k = Interlocked.Increment(ref _calls);
            lock (_lock)
            {
                _works.Add(uiWork);
                _labels.Add(opLabel);
                _ids.Add(requestId);
            }
            var scripted = Script?.Invoke(k);
            if (scripted != null) return scripted;
            return uiWork(new object());
        }
    }

    /// <summary>
    /// WP-KG.5c: <see cref="GraphOps"/> (core.graph.build|status|cancel) and its Core wiring. Everything is
    /// Revit-free: a <see cref="ScriptedDispatcher"/> stands in for the kernel's UI-thread dispatcher and a
    /// <see cref="FakeGraphSource"/> for the extraction. Every file test uses a fresh temp root; no test
    /// calls <see cref="BatchWriter.ForProcess"/>.
    /// </summary>
    [TestFixture]
    public class GraphOpsTests
    {
        private static readonly int ChunksPerDocument = (int)ExtractionPhase.Done;

        private string _root = "";
        private ManualResetEventSlim _release = null!;
        private readonly List<GraphOps> _started = new List<GraphOps>();

        private sealed class Rig
        {
            public GraphOps Ops = null!;
            public ScriptedDispatcher Dispatcher = null!;
            public FakeGraphSource Source = null!;
            public DeltaJournal Journal = null!;
            public int FactoryCalls;
        }

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "rvtharness-kg5c-" + Guid.NewGuid().ToString("N"));
            _release = new ManualResetEventSlim(false);
            _started.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            _release.Set(); // never leave a build thread parked on a test's gate
            foreach (var ops in _started)
            {
                ops.Shutdown(3000);
            }
            for (var attempt = 0; attempt < 20; attempt++)
            {
                try
                {
                    if (Directory.Exists(_root)) Directory.Delete(_root, true);
                    break;
                }
                catch (IOException) { Thread.Sleep(50); }
                catch (UnauthorizedAccessException) { Thread.Sleep(50); }
            }
        }

        // ---- helpers ------------------------------------------------------------------------------------

        /// <summary>One node in the Elements phase, then on to the next phase: 8 chunks per document.</summary>
        private static int WritingChunk(ExtractionCursor cursor, IGraphBatchSink sink, int budgetMs)
        {
            var n = 0;
            if (cursor.Phase == ExtractionPhase.Elements)
            {
                sink.WriteNode(FakeGraphSource.MakeNode("host", 7), 7);
                n = 1;
            }
            cursor.AdvancePhase();
            return n;
        }

        private Rig NewRig(Action<GraphBuildOptions>? tweak = null, bool withSource = true, Func<BatchWriter>? factory = null)
        {
            var rig = new Rig
            {
                Dispatcher = new ScriptedDispatcher(),
                Source = new FakeGraphSource { OnExtractChunk = WritingChunk },
                Journal = new DeltaJournal(),
            };
            var options = new GraphBuildOptions { BusyBackoffMs = 1 };
            if (tweak != null) tweak(options);
            var captured = rig;
            rig.Ops = new GraphOps(
                rig.Dispatcher,
                () =>
                {
                    Interlocked.Increment(ref captured.FactoryCalls);
                    return factory != null ? factory() : new BatchWriter(_root);
                },
                rig.Journal,
                options);
            if (withSource) rig.Ops.Source = rig.Source;
            _started.Add(rig.Ops);
            return rig;
        }

        private static Dictionary<string, object?> DataOf(PipeResponse response)
        {
            var result = response as CoreResultResponse;
            Assert.That(result, Is.Not.Null, "got: " + response.Encode());
            return (Dictionary<string, object?>)JsonCodec.Parse(result!.Data)!;
        }

        private static string StateOf(GraphOps ops)
        {
            return (string)DataOf(ops.Status("core.graph.status"))["state"]!;
        }

        private static string? LastErrorOf(GraphOps ops)
        {
            return (string?)DataOf(ops.Status("core.graph.status"))["lastError"];
        }

        private static void WaitFor(Func<bool> condition, string what)
        {
            var sw = Stopwatch.StartNew();
            while (!condition())
            {
                if (sw.ElapsedMilliseconds > 5000) Assert.Fail("timed out waiting for " + what);
                Thread.Sleep(5);
            }
        }

        private static void WaitForState(GraphOps ops, string state)
        {
            WaitFor(() => StateOf(ops) == state, "state '" + state + "' (now '" + StateOf(ops) + "')");
        }

        private string[] GenDirs()
        {
            if (!Directory.Exists(_root)) return new string[0];
            return Directory.GetDirectories(_root, "gen-*").Select(Path.GetFileName).OrderBy(s => s, StringComparer.Ordinal).ToArray()!;
        }

        private string GenPath(long generation)
        {
            return Path.Combine(_root, GraphBatchFormat.GenerationDirName(generation));
        }

        private static ErrorResponse Error(PipeResponse response)
        {
            var error = response as ErrorResponse;
            Assert.That(error, Is.Not.Null, "expected an error, got: " + response.Encode());
            return error!;
        }

        private static ErrorResponse BusyReply()
        {
            return new ErrorResponse { Code = ErrorCodes.Busy, Message = "the UI thread is busy" };
        }

        private ManualResetEventSlim Park(Rig rig, int parkOnCall = 1)
        {
            var entered = new ManualResetEventSlim(false);
            var calls = 0;
            rig.Source.OnExtractChunk = (cursor, sink, budget) =>
            {
                if (Interlocked.Increment(ref calls) == parkOnCall)
                {
                    entered.Set();
                    _release.Wait(10000);
                }
                return WritingChunk(cursor, sink, budget);
            };
            return entered;
        }

        // ---- construction -------------------------------------------------------------------------------

        [Test]
        public void Ctor_NullArguments_Throw_AndDoesNoIo()
        {
            var dispatcher = new ScriptedDispatcher();
            var journal = new DeltaJournal();
            var options = new GraphBuildOptions();
            Func<BatchWriter> factory = () => new BatchWriter(_root);

            Assert.Throws<ArgumentNullException>(() => new GraphOps(null!, factory, journal, options));
            Assert.Throws<ArgumentNullException>(() => new GraphOps(dispatcher, null!, journal, options));
            Assert.Throws<ArgumentNullException>(() => new GraphOps(dispatcher, factory, null!, options));
            Assert.Throws<ArgumentNullException>(() => new GraphOps(dispatcher, factory, journal, null!));
            Assert.Throws<ArgumentNullException>(() => new KernelGraphDispatcher(null!));

            var rig = NewRig();
            Assert.That(rig.FactoryCalls, Is.Zero, "the factory is lazy");
            Assert.That(Directory.Exists(_root), Is.False);
            Assert.That(rig.Ops.Pump, Is.Null);
            Assert.That(rig.Ops.IsBuilding, Is.False);
        }

        // ---- Build --------------------------------------------------------------------------------------

        [Test]
        public void Build_TakesShorterStepsWithPauses_OnlyWhileTheUserIsActive()
        {
            var asked = 0;
            var rig = NewRig(o =>
            {
                o.UserActive = () => ++asked <= 3;
                o.GentlePauseMs = 60;
            });
            var budgets = new List<int>();
            rig.Source.OnExtractChunk = (cursor, sink, budget) =>
            {
                budgets.Add(budget);
                return WritingChunk(cursor, sink, budget);
            };

            var watch = Stopwatch.StartNew();
            rig.Ops.Build("core.graph.build");
            WaitForState(rig.Ops, "idle");

            Assert.That(budgets.Take(4), Is.EqualTo(new[] { 40, 40, 40, 150 }));
            Assert.That(budgets.Skip(4), Is.All.EqualTo(150));
            Assert.That(watch.ElapsedMilliseconds, Is.GreaterThanOrEqualTo(150), "three pauses");
        }

        [Test]
        public void Build_CancelEndsAPause()
        {
            var rig = NewRig(o =>
            {
                o.UserActive = () => true;
                o.GentlePauseMs = 60000;
            });
            rig.Ops.Build("core.graph.build");
            rig.Ops.Cancel("core.graph.cancel");
            WaitForState(rig.Ops, "cancelled");
        }

        [Test]
        public void Build_AFailingActivityCheck_MeansNotActive()
        {
            var rig = NewRig(o => o.UserActive = () => throw new DllNotFoundException());
            rig.Ops.Build("core.graph.build");
            WaitForState(rig.Ops, "idle");
        }

        [TestCase(10_000u, 9_000u, true)]
        [TestCase(10_000u, 7_000u, false)]
        [TestCase(500u, uint.MaxValue - 500u, true)]
        public void UserActivity_IsRecent_AlsoWhenTheClockWraps(uint now, uint last, bool recent)
        {
            Assert.That(UserActivity.IsRecent(now, last), Is.EqualTo(recent));
        }

        [Test]
        public void Build_NoSource_ErrorAndNoIo()
        {
            var rig = NewRig(withSource: false);

            var error = Error(rig.Ops.Build("core.graph.build"));

            Assert.That(error.Code, Is.EqualTo(ErrorCodes.Exception));
            Assert.That(error.Message, Does.Contain("not available"));
            Assert.That(rig.FactoryCalls, Is.Zero);
            Assert.That(Directory.Exists(_root), Is.False);
            Assert.That(rig.Dispatcher.Calls, Is.Zero);
        }

        [Test]
        public void Build_FactoryThrows_StructuredError()
        {
            var rig = NewRig(factory: () => throw new ArgumentException("root must be an absolute path"));

            var error = Error(rig.Ops.Build("core.graph.build"));

            Assert.That(error.Code, Is.EqualTo(ErrorCodes.Exception));
            Assert.That(error.Message, Does.StartWith("graph store unavailable"));
            Assert.That(StateOf(rig.Ops), Is.EqualTo("idle"));
            Assert.That(LastErrorOf(rig.Ops), Does.Contain("root must be an absolute path"));
            Assert.That(rig.Ops.IsBuilding, Is.False);
            Assert.That(rig.Dispatcher.Calls, Is.Zero);
        }

        [Test]
        public void Build_Started_ThenIdleWithGeneration()
        {
            var rig = NewRig();
            Assert.That(rig.Ops.Pump, Is.Null, "no pump before the first build");

            var reply = DataOf(rig.Ops.Build("core.graph.build"));

            Assert.That(reply["state"], Is.EqualTo("started"));
            Assert.That(reply["generation"], Is.EqualTo(1L));
            WaitForState(rig.Ops, "idle");
            Assert.That(File.Exists(Path.Combine(GenPath(1), GraphBatchFormat.ManifestFileName)), Is.True);
            var counts = (Dictionary<string, object?>)DataOf(rig.Ops.Status("core.graph.status"))["counts"]!;
            Assert.That(counts["nodes"], Is.EqualTo(1L));
            Assert.That(rig.Journal.Enabled, Is.True);
            Assert.That(rig.Ops.Pump, Is.Not.Null);
            Assert.That(rig.Ops.IsBuilding, Is.False);
            Assert.That(File.Exists(Path.Combine(_root, "build.lock")), Is.False, "the build lock is released and deleted");

            Assert.That(rig.Dispatcher.Calls, Is.EqualTo(1 + ChunksPerDocument));
            Assert.That(rig.Dispatcher.Label(0), Is.EqualTo("core.graph.build"));
            Assert.That(rig.Dispatcher.RequestId(1), Is.EqualTo("graph-build-1-1"));
            Assert.That(rig.Source.AttachCount, Is.EqualTo(1 + ChunksPerDocument));
        }

        [Test]
        public void Build_UidsAreTrackedInTheJournal()
        {
            var rig = NewRig();

            rig.Ops.Build("core.graph.build");
            WaitForState(rig.Ops, "idle");

            string uid;
            Assert.That(rig.Journal.TryGetUid("host", 7, out uid), Is.True);
            Assert.That(uid, Is.EqualTo("u7"));
        }

        [Test]
        public void Build_Second_AlreadyBuilding()
        {
            var rig = NewRig();
            var entered = Park(rig);
            Assert.That(rig.Ops.Build("core.graph.build"), Is.InstanceOf<CoreResultResponse>());
            Assert.That(entered.Wait(5000), Is.True);
            Assert.That(rig.Ops.IsBuilding, Is.True);

            var error = Error(rig.Ops.Build("core.graph.build"));

            Assert.That(error.Code, Is.EqualTo(ErrorCodes.Busy));
            Assert.That(error.Message, Does.StartWith("already-building"));
            Assert.That(GenDirs(), Has.Length.EqualTo(1), "no second generation directory");
            Assert.That(rig.FactoryCalls, Is.EqualTo(1));

            _release.Set();
            WaitForState(rig.Ops, "idle");
            Assert.That(GenDirs(), Has.Length.EqualTo(1));
        }

        [Test]
        public void Build_OtherInstanceSameRoot_AlreadyBuilding()
        {
            var first = NewRig();
            var entered = Park(first);
            Assert.That(first.Ops.Build("core.graph.build"), Is.InstanceOf<CoreResultResponse>());
            Assert.That(entered.Wait(5000), Is.True);

            var second = NewRig();
            var error = Error(second.Ops.Build("core.graph.build"));

            Assert.That(error.Code, Is.EqualTo(ErrorCodes.Busy));
            Assert.That(error.Message, Does.StartWith("already-building"));
            Assert.That(error.Message, Does.Contain("another core instance"));
            Assert.That(GenDirs(), Has.Length.EqualTo(1), "the refused build created no generation");
            Assert.That(StateOf(second.Ops), Is.EqualTo("idle"));
            Assert.That(second.Journal.Enabled, Is.False, "a refused build must not switch the journal on");

            _release.Set();
            WaitForState(first.Ops, "idle");

            var third = NewRig();
            var reply = DataOf(third.Ops.Build("core.graph.build"));
            Assert.That(reply["state"], Is.EqualTo("started"));
            WaitForState(third.Ops, "idle");
            Assert.That(File.Exists(Path.Combine(GenPath(2), GraphBatchFormat.ManifestFileName)), Is.True);
        }

        [Test]
        public void Build_ForeignShareReadHolder_AlreadyBuilding()
        {
            Directory.CreateDirectory(_root);
            var lockPath = Path.Combine(_root, "build.lock");
            var rig = NewRig();
            using (new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read))
            {
                var error = Error(rig.Ops.Build("core.graph.build"));

                Assert.That(error.Code, Is.EqualTo(ErrorCodes.Busy));
                Assert.That(error.Message, Is.EqualTo("already-building: another core instance holds the build lock"));
                Assert.That(GenDirs(), Is.Empty, "the refused build created no generation");
                Assert.That(rig.Journal.Enabled, Is.False);
            }

            // The foreign holder is gone and left the file behind: an unheld leftover is reacquired.
            Assert.That(DataOf(rig.Ops.Build("core.graph.build"))["state"], Is.EqualTo("started"));
            WaitForState(rig.Ops, "idle");
        }

        // ---- build lock, through the real Build call (KG.5c-fix2 A1/A2) ---------------------------------

        private string LockPath
        {
            get { return Path.Combine(_root, "build.lock"); }
        }

        private static void AssertStoreUnavailable(ErrorResponse error)
        {
            Assert.That(error.Code, Is.EqualTo(ErrorCodes.Exception), error.Message);
            Assert.That(error.Message, Does.StartWith("graph store unavailable: "));
            Assert.That(error.Message, Does.Not.Contain("already-building"));
        }

        /// <summary>
        /// Holds the lock path as a real delete-pending file: the DeleteOnClose handle (what a build holds) closes
        /// while another handle is still open, which marks the entry delete-pending until that handle closes.
        /// File.Delete would not do: current Windows deletes with POSIX semantics and the name vanishes at once.
        /// </summary>
        private FileStream HoldDeletePendingLock()
        {
            Directory.CreateDirectory(_root);
            const FileShare all = FileShare.ReadWrite | FileShare.Delete;
            var closing = new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, all, 1, FileOptions.DeleteOnClose);
            var holder = new FileStream(LockPath, FileMode.Open, FileAccess.ReadWrite, all);
            closing.Dispose();
            return holder;
        }

        [Test]
        public void Build_LockPathIsADirectory_IsStoreUnavailable_NotBusy()
        {
            Directory.CreateDirectory(LockPath);
            var rig = NewRig();
            var retries = 0;
            rig.Ops.BeforeLockRetry = () => retries++;

            var error = Error(rig.Ops.Build("core.graph.build"));

            AssertStoreUnavailable(error);
            Assert.That(retries, Is.Zero, "a directory never becomes openable: no retry");
            Assert.That(GenDirs(), Is.Empty);
            Assert.That(rig.Journal.Enabled, Is.False);
            Assert.That(rig.Dispatcher.Calls, Is.Zero);
            Assert.That(StateOf(rig.Ops), Is.EqualTo("idle"));

            Directory.Delete(LockPath);
            Assert.That(DataOf(rig.Ops.Build("core.graph.build"))["state"], Is.EqualTo("started"), "fixing the path unblocks the build");
            WaitForState(rig.Ops, "idle");
        }

        [Test]
        public void Build_ReadOnlyLockLeftover_IsStoreUnavailable_NotBusy()
        {
            Directory.CreateDirectory(_root);
            File.WriteAllText(LockPath, "");
            File.SetAttributes(LockPath, FileAttributes.ReadOnly);
            var rig = NewRig();
            var retries = 0;
            rig.Ops.BeforeLockRetry = () => retries++;
            try
            {
                var error = Error(rig.Ops.Build("core.graph.build"));

                AssertStoreUnavailable(error);
                Assert.That(retries, Is.Zero, "a read-only file never becomes openable: no retry");
                Assert.That(GenDirs(), Is.Empty);
                Assert.That(rig.Journal.Enabled, Is.False);
                Assert.That(rig.Dispatcher.Calls, Is.Zero);
            }
            finally
            {
                File.SetAttributes(LockPath, FileAttributes.Normal);
            }

            Assert.That(DataOf(rig.Ops.Build("core.graph.build"))["state"], Is.EqualTo("started"), "clearing the attribute unblocks the build");
            WaitForState(rig.Ops, "idle");
        }

        [Test]
        public void Build_HeldLock_IsBusyAtOnce_WithoutRetry()
        {
            Directory.CreateDirectory(_root);
            var rig = NewRig();
            var retries = 0;
            rig.Ops.BeforeLockRetry = () => retries++;
            using (new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                var error = Error(rig.Ops.Build("core.graph.build"));

                Assert.That(error.Code, Is.EqualTo(ErrorCodes.Busy));
                Assert.That(error.Message, Is.EqualTo("already-building: another core instance holds the build lock"));
                Assert.That(retries, Is.Zero, "a sharing violation is a held lock, not a transient");
                Assert.That(GenDirs(), Is.Empty);
                Assert.That(rig.Journal.Enabled, Is.False);
            }
        }

        [Test]
        public void Build_DeleteMarkedLock_RetriesThenAnswersBusy()
        {
            var rig = NewRig();
            var retries = 0;
            rig.Ops.BeforeLockRetry = () => retries++;
            using (HoldDeletePendingLock())
            {
                var error = Error(rig.Ops.Build("core.graph.build"));

                Assert.That(error.Code, Is.EqualTo(ErrorCodes.Busy));
                Assert.That(error.Message, Is.EqualTo("already-building: another core instance holds the build lock"));
                Assert.That(retries, Is.EqualTo(2), "three opens, two retries, then busy");
                Assert.That(GenDirs(), Is.Empty);
                Assert.That(rig.Journal.Enabled, Is.False);
            }
        }

        [Test]
        public void Build_DeleteMarkedLock_ReleasedDuringTheRetry_Starts()
        {
            var rig = NewRig();
            var retries = 0;
            var holder = HoldDeletePendingLock();
            try
            {
                rig.Ops.BeforeLockRetry = () =>
                {
                    retries++;
                    holder.Dispose(); // the last holder closes: the delete completes
                };

                var reply = DataOf(rig.Ops.Build("core.graph.build"));

                Assert.That(reply["state"], Is.EqualTo("started"));
                Assert.That(retries, Is.EqualTo(1), "the first retry got the lock");
                WaitForState(rig.Ops, "idle");
            }
            finally
            {
                holder.Dispose();
            }
        }

        [TestCase(32)]
        [TestCase(33)]
        public void ClassifyLockOpenFailure_SharingOrLockViolation_IsAlreadyBuilding(int win32)
        {
            var io = new IOException("held", unchecked((int)(0x80070000u | (uint)win32)));

            var error = Error(GraphOps.ClassifyLockOpenFailure(io, false));

            Assert.That(error.Code, Is.EqualTo(ErrorCodes.Busy));
            Assert.That(error.Message, Is.EqualTo("already-building: another core instance holds the build lock"));
        }

        [Test]
        public void ClassifyLockOpenFailure_UnauthorizedOnExistingLockEntry_IsAlreadyBuilding()
        {
            var denied = new UnauthorizedAccessException("Access to the path is denied.");

            var present = Error(GraphOps.ClassifyLockOpenFailure(denied, true));
            var absent = Error(GraphOps.ClassifyLockOpenFailure(denied, false));

            Assert.That(present.Code, Is.EqualTo(ErrorCodes.Busy), "delete-pending: the other holder is closing");
            Assert.That(present.Message, Does.StartWith("already-building"));
            Assert.That(absent.Code, Is.EqualTo(ErrorCodes.Exception), "a genuine permission problem is not a held lock");
            Assert.That(absent.Message, Is.EqualTo("graph store unavailable: Access to the path is denied."));
        }

        [Test]
        public void ClassifyLockOpenFailure_OtherIoErrors_AreGraphStoreUnavailable()
        {
            var missing = Error(GraphOps.ClassifyLockOpenFailure(new DirectoryNotFoundException("Could not find a part of the path 'x'."), false));
            var full = Error(GraphOps.ClassifyLockOpenFailure(new IOException("There is not enough space on the disk.", unchecked((int)0x80070070)), false));
            var plain = Error(GraphOps.ClassifyLockOpenFailure(new IOException("plain"), true));

            Assert.That(missing.Code, Is.EqualTo(ErrorCodes.Exception));
            Assert.That(missing.Message, Is.EqualTo("graph store unavailable: Could not find a part of the path 'x'."));
            Assert.That(full.Code, Is.EqualTo(ErrorCodes.Exception));
            Assert.That(full.Message, Does.StartWith("graph store unavailable: "));
            Assert.That(plain.Code, Is.EqualTo(ErrorCodes.Exception));
            Assert.That(plain.Message, Is.EqualTo("graph store unavailable: plain"));
        }

        // ---- dispatch handling --------------------------------------------------------------------------

        [Test]
        public void Dispatch_BusyTwice_ThenOk()
        {
            var rig = NewRig();
            rig.Dispatcher.Script = k => (k == 2 || k == 3) ? BusyReply() : null; // call 1 is step 0

            rig.Ops.Build("core.graph.build");
            WaitForState(rig.Ops, "idle");

            Assert.That(rig.Source.ExtractCalls, Is.EqualTo(ChunksPerDocument), "the chunk that got busy was dispatched again, not skipped");
            Assert.That(rig.Dispatcher.Calls, Is.EqualTo(ChunksPerDocument + 1 + 2));
            Assert.That(File.Exists(Path.Combine(GenPath(1), GraphBatchFormat.ManifestFileName)), Is.True);
        }

        [Test]
        public void Dispatch_BusyForever_Fails()
        {
            // A complete generation 1 already on disk (the "previous generation").
            var seed = new BatchWriter(_root);
            using (var g = seed.BeginGeneration())
            {
                g.WriteNode(FakeGraphSource.MakeNode("host", 1), 1);
                g.Complete(new[] { new GraphDocumentInfo("host", "Host.rvt", false) }, new DateTime(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc));
            }
            var rig = NewRig(o => o.MaxBusyAttempts = 3);
            rig.Dispatcher.Script = k => k >= 2 ? BusyReply() : null;

            var reply = DataOf(rig.Ops.Build("core.graph.build"));
            Assert.That(reply["generation"], Is.EqualTo(2L));
            WaitForState(rig.Ops, "failed");

            Assert.That(LastErrorOf(rig.Ops), Does.Contain("busy"));
            Assert.That(rig.Dispatcher.Calls, Is.EqualTo(1 + 3), "step 0, then MaxBusyAttempts busy answers");
            Assert.That(Directory.Exists(GenPath(2)), Is.False, "the failed generation was aborted");
            Assert.That(File.Exists(Path.Combine(GenPath(1), GraphBatchFormat.ManifestFileName)), Is.True, "the previous generation is untouched");
            Assert.That(rig.Journal.Enabled, Is.False);
            var status = DataOf(rig.Ops.Status("core.graph.status"));
            Assert.That(status["generation"], Is.EqualTo(-1L), "no build of THIS instance completed");
        }

        [TestCase(ErrorCodes.Timeout)]
        [TestCase(ErrorCodes.Denied)]
        public void Dispatch_TimeoutOrDenied_FailsWithoutRetry(string code)
        {
            var rig = NewRig();
            rig.Dispatcher.Script = k => k == 2 ? new ErrorResponse { Code = code, Message = "scripted " + code } : null;

            rig.Ops.Build("core.graph.build");
            WaitForState(rig.Ops, "failed");

            Assert.That(LastErrorOf(rig.Ops), Does.Contain("scripted " + code));
            Thread.Sleep(200); // a retry (the bug) would show up as more calls
            Assert.That(rig.Dispatcher.Calls, Is.EqualTo(2));
            Assert.That(rig.Journal.Enabled, Is.False);
            Assert.That(GenDirs(), Is.Empty);

            // The abandoned UI work item, if the kernel ever ran it later, must be a no-op.
            var attachesBefore = rig.Source.AttachCount;
            var late = rig.Dispatcher.Work(1)(new object());
            Assert.That(late, Is.InstanceOf<CoreResultResponse>());
            Assert.That(rig.Source.ExtractCalls, Is.Zero);
            Assert.That(rig.Source.AttachCount, Is.EqualTo(attachesBefore));
        }

        [Test]
        public void Dispatch_WorkThatThrows_BecomesAFailedBuild()
        {
            var rig = NewRig();
            rig.Source.OnExtractChunk = (c, s, b) => throw new InvalidOperationException("boom in the source");

            rig.Ops.Build("core.graph.build");
            WaitForState(rig.Ops, "failed");

            Assert.That(LastErrorOf(rig.Ops), Does.Contain("boom in the source"));
            Assert.That(GenDirs(), Is.Empty);
        }

        [Test]
        public void Dispatch_DispatcherThrows_BecomesAFailedBuild()
        {
            var rig = NewRig();
            rig.Dispatcher.Script = k => throw new InvalidOperationException("dispatcher exploded");

            rig.Ops.Build("core.graph.build");
            WaitForState(rig.Ops, "failed");

            Assert.That(LastErrorOf(rig.Ops), Does.Contain("dispatcher exploded"));
            Assert.That(rig.Journal.Enabled, Is.False);
        }

        // ---- cancel / stall / shutdown ------------------------------------------------------------------

        [Test]
        public void Cancel_MidBuild()
        {
            var rig = NewRig();
            var entered = Park(rig, parkOnCall: 2);
            var idleReply = DataOf(NewRig().Ops.Cancel("core.graph.cancel"));
            Assert.That(idleReply["state"], Is.EqualTo("idle"), "cancel when idle is just the state");

            rig.Ops.Build("core.graph.build");
            Assert.That(entered.Wait(5000), Is.True);

            var cancelReply = DataOf(rig.Ops.Cancel("core.graph.cancel"));
            Assert.That(cancelReply["state"], Is.EqualTo("cancelling"));
            _release.Set();
            WaitForState(rig.Ops, "cancelled");

            Assert.That(GenDirs(), Is.Empty, "the cancelled generation directory is gone");
            Assert.That(rig.Source.ExtractCalls, Is.EqualTo(2), "the source is not called again after the cancel");
            Assert.That(rig.Journal.Enabled, Is.False);
            Assert.That(rig.Ops.IsBuilding, Is.False);
            Assert.That(DataOf(rig.Ops.Cancel("core.graph.cancel"))["state"], Is.EqualTo("cancelled"));
        }

        [Test]
        public void Cancel_ThenBuildAgain_Works()
        {
            var rig = NewRig();
            var entered = Park(rig);
            rig.Ops.Build("core.graph.build");
            Assert.That(entered.Wait(5000), Is.True);
            rig.Ops.Cancel("core.graph.cancel");
            _release.Set();
            WaitForState(rig.Ops, "cancelled");

            var reply = DataOf(rig.Ops.Build("core.graph.build"));

            Assert.That(reply["state"], Is.EqualTo("started"));
            WaitForState(rig.Ops, "idle");
            Assert.That(rig.Journal.Enabled, Is.True);
            Assert.That(File.Exists(Path.Combine(GenPath(1), GraphBatchFormat.ManifestFileName)), Is.True);
        }

        [Test]
        public void Stalled_Fails()
        {
            var rig = NewRig();
            rig.Source.OnExtractChunk = (c, s, b) => 0; // never advances the cursor

            rig.Ops.Build("core.graph.build");
            WaitForState(rig.Ops, "failed");

            Assert.That(LastErrorOf(rig.Ops), Does.Contain("stalled"));
            Assert.That(rig.Source.ExtractCalls, Is.EqualTo(3));
            Assert.That(GenDirs(), Is.Empty);
        }

        [Test]
        public void Shutdown_Joins_Detaches_NeverDispatches()
        {
            var rig = NewRig();
            var entered = Park(rig);
            rig.Ops.Build("core.graph.build");
            Assert.That(entered.Wait(5000), Is.True);
            var callsBefore = rig.Dispatcher.Calls;

            var sw = Stopwatch.StartNew();
            rig.Ops.Shutdown(300);
            sw.Stop();

            Assert.That(sw.ElapsedMilliseconds, Is.LessThan(1500), "the join is bounded");
            Assert.That(rig.Source.DetachCount, Is.EqualTo(1));
            Assert.That(rig.Ops.Source, Is.Null);
            Assert.That(rig.Dispatcher.Calls, Is.EqualTo(callsBefore), "Shutdown never dispatches");
            Assert.That(rig.Journal.Enabled, Is.False);

            rig.Ops.Shutdown(300);
            Assert.That(rig.Source.DetachCount, Is.EqualTo(1), "a second Shutdown is a no-op");
            Assert.That(Error(rig.Ops.Build("core.graph.build")).Message, Does.Contain("stopped"));

            // The old loop is still parked inside the source, so it still owns the OS-level lock.
            var fresh = NewRig();
            Assert.That(Error(fresh.Ops.Build("core.graph.build")).Message, Does.StartWith("already-building"));

            _release.Set();
            WaitFor(() => { var s = StateOf(rig.Ops); return s == "cancelled" || s == "failed"; }, "the old loop to end");
            Assert.That(GenDirs(), Is.Empty, "the old generation was aborted");
            Assert.That(rig.Source.DetachCount, Is.EqualTo(1), "the loop never re-detaches");

            var again = NewRig();
            Assert.That(DataOf(again.Ops.Build("core.graph.build"))["state"], Is.EqualTo("started"), "the lock was released");
            WaitForState(again.Ops, "idle");
        }

        [Test]
        public void Shutdown_NeverBuilt_StillDetachesAndIsIdempotent()
        {
            var rig = NewRig();

            rig.Ops.Shutdown(100);
            rig.Ops.Shutdown(100);

            Assert.That(rig.Source.DetachCount, Is.EqualTo(1));
            Assert.That(rig.Ops.Source, Is.Null);
            Assert.That(rig.Dispatcher.Calls, Is.Zero);
        }

        [Test]
        public void Shutdown_JoinsTheBuildThread_StateIsFinalWhenItReturns()
        {
            var rig = NewRig();
            var parked = new ManualResetEventSlim(false);
            var shutdownStarted = new ManualResetEventSlim(false);
            var unblock = new ManualResetEventSlim(false);
            // Call 1 is step 0; on call 2 the LOOP thread parks outside the work item (a transport waiting on the UI).
            rig.Dispatcher.Script = k =>
            {
                if (k == 2)
                {
                    parked.Set();
                    unblock.Wait(10000);
                }
                return null;
            };
            var helper = new Thread(() =>
            {
                shutdownStarted.Wait(5000);
                Thread.Sleep(200);
                unblock.Set();
            }) { IsBackground = true };
            helper.Start();
            try
            {
                rig.Ops.Build("core.graph.build");
                Assert.That(parked.Wait(5000), Is.True);
                Assert.That(StateOf(rig.Ops), Is.EqualTo("building"));

                var sw = Stopwatch.StartNew();
                shutdownStarted.Set();
                rig.Ops.Shutdown(3000);
                sw.Stop();

                Assert.That(StateOf(rig.Ops), Is.EqualTo("cancelled"), "Shutdown returned only after the loop ended");
                Assert.That(sw.ElapsedMilliseconds, Is.GreaterThanOrEqualTo(150).And.LessThan(2900), "it waited for the release, not for the whole join budget");
                Assert.That(GenDirs(), Is.Empty);
                Assert.That(rig.Source.ExtractCalls, Is.Zero, "the late item ran as a no-op");
            }
            finally
            {
                unblock.Set();
                helper.Join(2000);
            }
        }

        [Test]
        public void Shutdown_LateUiItem_IsANoOp_EvenThoughItWasNeverAbandoned()
        {
            var rig = NewRig();
            var parked = new ManualResetEventSlim(false);
            rig.Dispatcher.Script = k =>
            {
                if (k != 2) return null;
                parked.Set();
                _release.Wait(10000);
                return new ErrorResponse { Code = ErrorCodes.Timeout, Message = "scripted late timeout" };
            };
            rig.Ops.Build("core.graph.build");
            Assert.That(parked.Wait(5000), Is.True);
            var attachesBefore = rig.Source.AttachCount;

            rig.Ops.Shutdown(300);
            // The kernel finally gets to run the item while its ticket is NOT abandoned (the transport has not
            // answered yet): only the stopped flag keeps it off the source.
            var late = rig.Dispatcher.Work(1)(new object());

            Assert.That(late, Is.InstanceOf<CoreResultResponse>());
            Assert.That(rig.Source.ExtractCalls, Is.Zero, "a late item after Shutdown must not extract");
            Assert.That(rig.Source.AttachCount, Is.EqualTo(attachesBefore));

            _release.Set();
            WaitFor(() => { var s = StateOf(rig.Ops); return s == "cancelled" || s == "failed"; }, "the old loop to end");
        }

        [Test]
        public void Shutdown_ItemInFlight_DoesNotRecordUids()
        {
            var rig = NewRig();
            var entered = new ManualResetEventSlim(false);
            bool? tracked = null;
            var calls = 0;
            rig.Source.OnExtractChunk = (cursor, sink, budget) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    entered.Set();
                    _release.Wait(10000);
                    // The generation is still open (the loop waits for this item), but the core is stopping.
                    sink.WriteNode(FakeGraphSource.MakeNode("host", 7), 7);
                    string uid;
                    tracked = rig.Journal.TryGetUid("host", 7, out uid);
                    cursor.AdvancePhase();
                    return 1;
                }
                return WritingChunk(cursor, sink, budget);
            };
            rig.Ops.Build("core.graph.build");
            Assert.That(entered.Wait(5000), Is.True);

            rig.Ops.Shutdown(100);
            _release.Set();
            WaitFor(() => { var s = StateOf(rig.Ops); return s == "cancelled" || s == "failed"; }, "the old loop to end");

            Assert.That(tracked, Is.EqualTo(false), "no uid is recorded once the core is stopping");
        }

        [Test]
        public void Timeout_WhileItemParkedInExtract_LateWriteRecordsNoUid()
        {
            var rig = NewRig();
            var entered = new ManualResetEventSlim(false);
            var proceed = new ManualResetEventSlim(false);
            var calls = 0;
            var wrote = false;
            Exception? writeError = null;
            bool? tracked = null;
            Thread? item = null;
            rig.Source.OnExtractChunk = (cursor, sink, budget) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    entered.Set();
                    proceed.Wait(10000);
                    // The loop has already marked this item abandoned; its generation is still open (BeforeAbort
                    // holds the abort back), so the write itself succeeds and only the uid guard can refuse.
                    try
                    {
                        sink.WriteNode(FakeGraphSource.MakeNode("host", 7), 7);
                        wrote = true;
                    }
                    catch (Exception ex)
                    {
                        writeError = ex;
                    }
                    string uid;
                    tracked = rig.Journal.TryGetUid("host", 7, out uid);
                    cursor.AdvancePhase();
                    return 1;
                }
                return WritingChunk(cursor, sink, budget);
            };
            // Call 1 is step 0; on call 2 the work item runs on its own thread and parks inside the source while
            // the dispatcher answers "timeout" (the transport gave up waiting, the item is still on the UI thread).
            rig.Dispatcher.Script = k =>
            {
                if (k != 2) return null;
                var work = rig.Dispatcher.Work(1);
                item = new Thread(() => work(new object())) { IsBackground = true };
                item.Start();
                if (!entered.Wait(5000)) return new ErrorResponse { Code = ErrorCodes.Exception, Message = "the item never reached the source" };
                return new ErrorResponse { Code = ErrorCodes.Timeout, Message = "scripted chunk timeout" };
            };
            rig.Ops.BeforeAbort = () =>
            {
                proceed.Set();
                var t = item;
                if (t != null) t.Join(5000);
            };

            rig.Ops.Build("core.graph.build");
            WaitForState(rig.Ops, "failed");

            Assert.That(LastErrorOf(rig.Ops), Does.Contain("scripted chunk timeout"));
            Assert.That(writeError, Is.Null, "the late write reached an open generation (otherwise this test proves nothing)");
            Assert.That(wrote, Is.True);
            Assert.That(tracked, Is.EqualTo(false), "an abandoned item records no uid");
            Assert.That(rig.Journal.Enabled, Is.False);
            Assert.That(GenDirs(), Is.Empty);
        }

        [Test]
        public void Shutdown_JustBeforeComplete_CancelsInsteadOfPublishing()
        {
            var rig = NewRig();
            rig.Ops.BeforeComplete = () => rig.Ops.Shutdown(0);

            rig.Ops.Build("core.graph.build");
            WaitFor(() => !rig.Ops.IsBuilding, "the build to end");

            Assert.That(StateOf(rig.Ops), Is.EqualTo("cancelled"));
            Assert.That(GenDirs(), Is.Empty, "nothing was published after Shutdown");
            Assert.That(rig.Journal.Enabled, Is.False);
            Assert.That(File.Exists(Path.Combine(_root, "build.lock")), Is.False);
        }

        // ---- status -------------------------------------------------------------------------------------

        [Test]
        public void Status_Shape_Golden()
        {
            var rig = NewRig();

            var idle = DataOf(rig.Ops.Status("core.graph.status"));

            var keys = new[] { "state", "generation", "documents", "counts", "lastDeltaSeq", "lastError", "pendingDeltaIds", "needsRebuild", "stale", "droppedForeignEdges", "droppedPrunedTargetEdges", "elapsedMs" };
            Assert.That(idle.Keys, Is.EqualTo(keys), "key set and order");
            Assert.That(idle["state"], Is.EqualTo("idle"));
            Assert.That(idle["generation"], Is.EqualTo(-1L));
            Assert.That((List<object?>)idle["documents"]!, Is.Empty);
            var idleCounts = (Dictionary<string, object?>)idle["counts"]!;
            Assert.That(idleCounts.Keys, Is.EqualTo(new[] { "nodes", "edges" }));
            Assert.That(idleCounts["nodes"], Is.EqualTo(0L));
            Assert.That(idleCounts["edges"], Is.EqualTo(0L));
            Assert.That(idle["lastDeltaSeq"], Is.EqualTo(0L));
            Assert.That(idle["lastError"], Is.Null);
            Assert.That(idle["pendingDeltaIds"], Is.EqualTo(0L));
            Assert.That((List<object?>)idle["needsRebuild"]!, Is.Empty);
            var idleStale = (Dictionary<string, object?>)idle["stale"]!;
            Assert.That(idleStale.Keys, Is.EqualTo(new[] { "needsRebuild", "deltaFailing", "journalOff" }));
            Assert.That(idleStale["needsRebuild"], Is.EqualTo(false));
            Assert.That(idleStale["deltaFailing"], Is.EqualTo(false));
            Assert.That(idleStale["journalOff"], Is.EqualTo(true));
            Assert.That(idle["droppedForeignEdges"], Is.EqualTo(0L), "0 when no pump exists");
            Assert.That(idle["droppedPrunedTargetEdges"], Is.EqualTo(0L), "0 when no pump exists");
            Assert.That(idle["elapsedMs"], Is.EqualTo(0L));

            rig.Ops.Build("core.graph.build");
            WaitForState(rig.Ops, "idle");
            var built = DataOf(rig.Ops.Status("core.graph.status"));

            Assert.That(built.Keys, Is.EqualTo(keys));
            Assert.That(built["generation"], Is.EqualTo(1L));
            var docs = (List<object?>)built["documents"]!;
            Assert.That(docs, Has.Count.EqualTo(1));
            var doc = (Dictionary<string, object?>)docs[0]!;
            Assert.That(doc.Keys, Is.EqualTo(new[] { "key", "title", "isLink" }));
            Assert.That(doc["key"], Is.EqualTo("host"));
            Assert.That(doc["title"], Is.EqualTo("Host.rvt"));
            Assert.That(doc["isLink"], Is.EqualTo(false));
            var builtCounts = (Dictionary<string, object?>)built["counts"]!;
            Assert.That((long)builtCounts["nodes"]!, Is.GreaterThan(0));
            Assert.That(built["lastError"], Is.Null);
            Assert.That((long)built["elapsedMs"]!, Is.GreaterThanOrEqualTo(0));
            var builtStale = (Dictionary<string, object?>)built["stale"]!;
            Assert.That(builtStale["journalOff"], Is.EqualTo(false));
            Assert.That(built["droppedForeignEdges"], Is.EqualTo(0L));
            Assert.That(built["droppedPrunedTargetEdges"], Is.EqualTo(0L));
        }

        [Test]
        public void Status_DroppedPrunedTargetEdges_IsRightAfterDroppedForeignEdges()
        {
            var rig = NewRig();

            var keys = DataOf(rig.Ops.Status("core.graph.status")).Keys.ToList();

            var foreign = keys.IndexOf("droppedForeignEdges");
            Assert.That(foreign, Is.GreaterThan(0));
            Assert.That(keys.IndexOf("droppedPrunedTargetEdges"), Is.EqualTo(foreign + 1));
            Assert.That(keys[foreign + 2], Is.EqualTo("elapsedMs"));
        }

        [Test]
        public void Status_SurfacesDroppedPrunedTargetEdgesFromThePump()
        {
            var rig = NewRig();
            rig.Ops.Build("core.graph.build");
            WaitForState(rig.Ops, "idle");
            rig.Journal.RecordModified("host", new long[] { 1, 2 });
            rig.Source.OnRead = (doc, ids, sink) =>
            {
                // A#1 --connects-to--> B#2, but B's read no longer has B#2: the pump drops that edge.
                sink.WriteNode(DeltaNode(doc, GraphNodeKinds.Element, "uA"), 1);
                sink.WriteNode(DeltaNode(doc, GraphNodeKinds.Connector, GraphKeys.ConnectorUid("uA", 1)), -1);
                sink.WriteEdge(new GraphEdge(GraphEdgeKinds.HasConnector, "host|uA", "host|uA#1"), GraphNodeKinds.Element, GraphNodeKinds.Connector);
                sink.WriteEdge(new GraphEdge(GraphEdgeKinds.ConnectsTo, "host|uA#1", "host|uB#2"), GraphNodeKinds.Connector, GraphNodeKinds.Connector);
                sink.WriteNode(DeltaNode(doc, GraphNodeKinds.Element, "uB"), 2);
                sink.WriteNode(DeltaNode(doc, GraphNodeKinds.Connector, GraphKeys.ConnectorUid("uB", 1)), -1);
                sink.WriteEdge(new GraphEdge(GraphEdgeKinds.HasConnector, "host|uB", "host|uB#1"), GraphNodeKinds.Element, GraphNodeKinds.Connector);
            };
            Assert.That(rig.Ops.Pump!.Pump(1000), Is.GreaterThan(0));

            var status = DataOf(rig.Ops.Status("core.graph.status"));

            Assert.That(status["droppedPrunedTargetEdges"], Is.EqualTo(1L));
            Assert.That(status["droppedPrunedTargetEdges"], Is.EqualTo(rig.Ops.Pump.DroppedPrunedTargetEdges));
            Assert.That(status["droppedForeignEdges"], Is.EqualTo(0L), "the two counters are separate");
        }

        private static GraphNode DeltaNode(string doc, string kind, string uid)
        {
            return new GraphNode { Key = GraphKeys.NodeKey(doc, uid), Kind = kind, Document = doc, Uid = uid, Name = uid };
        }

        [Test]
        public void Status_SurfacesDroppedForeignEdgesFromThePump()
        {
            var rig = NewRig();
            rig.Ops.Build("core.graph.build");
            WaitForState(rig.Ops, "idle");
            rig.Journal.RecordModified("host", new long[] { 1 });
            rig.Source.OnRead = (doc, ids, sink) =>
            {
                var other = GraphKeys.NodeKey(doc, "other");
                sink.WriteEdge(new GraphEdge(GraphEdgeKinds.InModel, other, "host|u1"), GraphNodeKinds.Element, GraphNodeKinds.Element);
                sink.WriteNode(FakeGraphSource.MakeNode(doc, 1), 1);
            };
            Assert.That(rig.Ops.Pump!.Pump(1000), Is.GreaterThan(0));

            var status = DataOf(rig.Ops.Status("core.graph.status"));

            Assert.That(status["droppedForeignEdges"], Is.EqualTo(1L));
            Assert.That(status["droppedForeignEdges"], Is.EqualTo(rig.Ops.Pump.DroppedForeignEdges));
            Assert.That(status["droppedPrunedTargetEdges"], Is.EqualTo(0L), "the two counters are separate");
        }

        [Test]
        public void Status_ReflectsNeedsRebuildPendingAndPumpFailure()
        {
            var rig = NewRig();
            rig.Ops.Build("core.graph.build");
            WaitForState(rig.Ops, "idle");
            rig.Journal.MarkNeedsRebuild("host");
            rig.Journal.RecordModified("host", new long[] { 5, 6 });

            var status = DataOf(rig.Ops.Status("core.graph.status"));

            Assert.That(status["pendingDeltaIds"], Is.EqualTo(2L));
            Assert.That(((List<object?>)status["needsRebuild"]!).Cast<string>(), Is.EqualTo(new[] { "host" }));
            Assert.That(((Dictionary<string, object?>)status["stale"]!)["needsRebuild"], Is.EqualTo(true));

            rig.Source.ThrowOnRead = new InvalidOperationException("delta read failed");
            Assert.That(rig.Ops.Pump!.Pump(50), Is.Zero);
            var failing = DataOf(rig.Ops.Status("core.graph.status"));
            Assert.That(((Dictionary<string, object?>)failing["stale"]!)["deltaFailing"], Is.EqualTo(true));
            Assert.That(failing["lastError"], Is.EqualTo("delta read failed"));
        }

        [Test]
        public void Status_NeverDispatches_NeverBlocks()
        {
            var rig = NewRig();
            var entered = Park(rig);
            rig.Ops.Build("core.graph.build");
            Assert.That(entered.Wait(5000), Is.True);
            var callsBefore = rig.Dispatcher.Calls;
            var idle = NewRig();

            var sw = Stopwatch.StartNew();
            var building = DataOf(rig.Ops.Status("core.graph.status"));
            var cancelIdle = DataOf(idle.Ops.Cancel("core.graph.cancel"));
            sw.Stop();

            Assert.That(sw.ElapsedMilliseconds, Is.LessThan(200));
            Assert.That(building["state"], Is.EqualTo("building"));
            Assert.That(building["generation"], Is.EqualTo(1L), "the in-progress generation");
            Assert.That(cancelIdle["state"], Is.EqualTo("idle"));
            Assert.That(rig.Dispatcher.Calls, Is.EqualTo(callsBefore));
            Assert.That(idle.Dispatcher.Calls, Is.Zero);
            _release.Set();
        }

        [Test]
        public void IsTrackedDocument_AfterBuild()
        {
            var rig = NewRig();
            Assert.That(rig.Ops.IsTrackedDocument("host"), Is.False, "nothing is tracked before a build");

            rig.Ops.Build("core.graph.build");
            WaitForState(rig.Ops, "idle");

            Assert.That(rig.Ops.IsTrackedDocument("host"), Is.True);
            Assert.That(rig.Ops.IsTrackedDocument("other"), Is.False);
            Assert.That(rig.Ops.IsTrackedDocument(null!), Is.False);
        }

        [Test]
        public void IsTrackedDocument_WhileBuilding_AfterStepZero()
        {
            var rig = NewRig();
            var entered = Park(rig);

            rig.Ops.Build("core.graph.build");
            Assert.That(entered.Wait(5000), Is.True);

            Assert.That(rig.Ops.IsTrackedDocument("host"), Is.True);
            Assert.That(rig.Ops.IsTrackedDocument("other"), Is.False);
            _release.Set();
        }

        // ---- router / core wiring -----------------------------------------------------------------------

        [TestCase("core.Graph.build")]
        [TestCase("core.graph.")]
        [TestCase("core.graph.build ")]
        [TestCase("core.graph..build")]
        [TestCase("core-graph.build")]
        public void UnregisteredGraphShapes_AreUnknownOp(string op)
        {
            var kernel = new FakeHarnessKernel();
            var core = new HarnessCore();
            core.Start(kernel);

            var error = core.HandleRequest(op, "{}", null) as ErrorResponse;

            Assert.That(error, Is.Not.Null);
            Assert.That(error!.Message, Is.EqualTo("unknown op '" + op + "'"));
            Assert.That(kernel.DispatchCalls, Is.Zero);
            core.Stop();
        }

        [Test]
        public void NoPathParameter()
        {
            var rig = NewRig();
            var router = new CoreRouter(new FakeHarnessKernel(), new CoreStatus(), rig.Ops);
            var evil = @"C:\evil";
            var body = "{\"path\":\"C:\\\\evil\",\"root\":\"C:\\\\evil\",\"generation\":99}";

            var response = router.Route("core.graph.build", body, null);

            var reply = DataOf(response);
            Assert.That(reply["generation"], Is.EqualTo(1L), "the body is never read");
            WaitForState(rig.Ops, "idle");
            Assert.That(Directory.Exists(evil), Is.False);
            Assert.That(GenDirs(), Is.EqualTo(new[] { GraphBatchFormat.GenerationDirName(1) }));
        }

        [Test]
        public void Router_GraphOps_AreRegisteredAndAnswerCoreResults()
        {
            var rig = NewRig(withSource: false);
            var router = new CoreRouter(new FakeHarnessKernel(), new CoreStatus(), rig.Ops);

            var status = router.Route("core.graph.status", "{}", null) as CoreResultResponse;
            var cancel = router.Route("core.graph.cancel", "{}", null) as CoreResultResponse;
            var build = router.Route("core.graph.build", "{}", null) as ErrorResponse;

            Assert.That(status, Is.Not.Null);
            Assert.That(status!.Op, Is.EqualTo("core.graph.status"));
            Assert.That(cancel, Is.Not.Null);
            Assert.That(build, Is.Not.Null);
            Assert.That(build!.Message, Does.Contain("not available"));
        }

        [Test]
        public void HarnessCore_Stop_ShutsDownGraph()
        {
            var kernel = new FakeHarnessKernel();
            var core = new HarnessCore();
            core.Start(kernel);

            var build = core.HandleRequest("core.graph.build", "{}", null) as ErrorResponse;
            Assert.That(build, Is.Not.Null);
            Assert.That(build!.Code, Is.EqualTo(ErrorCodes.Exception));
            Assert.That(build.Message, Does.Contain("not available"));

            var status = core.HandleRequest("core.graph.status", "{}", null) as CoreResultResponse;
            Assert.That(status, Is.Not.Null);
            Assert.That(((Dictionary<string, object?>)JsonCodec.Parse(status!.Data)!)["state"], Is.EqualTo("idle"));

            Assert.DoesNotThrow(() => core.Stop());
            Assert.DoesNotThrow(() => core.Stop());
            Assert.That(kernel.DispatchCalls, Is.Zero);
        }

        [Test]
        public void HarnessCore_Stop_ShutsDownTheGraphOps()
        {
            var core = new HarnessCore();
            core.Start(new FakeHarnessKernel());
            var graph = core.Graph;
            Assert.That(graph, Is.Not.Null);
            var source = new FakeGraphSource();
            graph!.Source = source;

            core.Stop();

            Assert.That(source.DetachCount, Is.EqualTo(1), "Stop shut the graph ops down");
            Assert.That(graph.Source, Is.Null);
            Assert.That(core.Graph, Is.Null);
            Assert.That(Error(graph.Build("core.graph.build")).Message, Does.Contain("stopped"));
            core.Stop();
            Assert.That(source.DetachCount, Is.EqualTo(1), "a second Stop is a no-op");
        }
    }
}
