using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Core.Graph
{
    // The Revit-free build loop behind core.graph.build|status|cancel (WP-KG.5c). KG.6 supplies the real
    // IGraphSource; everything here is dogfooded from the unit tests with a fake source and a scripted
    // dispatcher, so it must stay free of Revit types.
    //
    // Threading: Build/Status/Cancel run on TRANSPORT threads, unbracketed, and never dispatch themselves.
    // Build starts ONE background thread ("rvtharness-graph-build"); that thread is the only caller of
    // IGraphDispatcher.Dispatch, one UI work item at a time (the dispatcher blocks until the item is done).
    // So IGraphSource.ExtractChunk always runs on the UI thread, one chunk at a time, in source order.
    // Extraction never starts a transaction and never shows a dialog.

    /// <summary>The one way the build loop reaches the Revit UI thread; a seam so tests need no kernel.</summary>
    internal interface IGraphDispatcher
    {
        /// <summary>
        /// Runs <paramref name="uiWork"/> on the UI thread and BLOCKS until it completed. Answers an
        /// <see cref="ErrorResponse"/> with <see cref="ErrorCodes.Busy"/> at once when the UI thread or the single
        /// slot is taken, <see cref="ErrorCodes.Denied"/> when the request was not accepted and
        /// <see cref="ErrorCodes.Timeout"/> when it did not finish in time (the abandoned item may still run later).
        /// </summary>
        PipeResponse Dispatch(string opLabel, string requestId, long timeoutMs, Func<object, PipeResponse> uiWork);
    }

    /// <summary><see cref="IGraphDispatcher"/> over the kernel's work-item dispatcher.</summary>
    internal sealed class KernelGraphDispatcher : IGraphDispatcher
    {
        private readonly IHarnessKernel _kernel;

        public KernelGraphDispatcher(IHarnessKernel kernel)
        {
            _kernel = kernel ?? throw new ArgumentNullException(nameof(kernel));
        }

        public PipeResponse Dispatch(string opLabel, string requestId, long timeoutMs, Func<object, PipeResponse> uiWork)
        {
            return _kernel.Dispatch(opLabel, requestId, timeoutMs, uiWork, null);
        }
    }

    internal sealed class GraphBuildOptions
    {
        /// <summary>Time budget handed to one <see cref="IGraphSource.ExtractChunk"/> call.</summary>
        public int ChunkBudgetMs = 150;

        /// <summary>
        /// Says whether somebody is working in Revit right now; null means never. Asked before every chunk, on the build thread.
        /// While it is true the scan takes shorter steps and leaves Revit alone between them.
        /// </summary>
        public Func<bool>? UserActive;

        /// <summary>The time budget of one chunk while the user is active.</summary>
        public int GentleChunkBudgetMs = 40;

        /// <summary>Pause (on the cancel event) before each chunk while the user is active.</summary>
        public int GentlePauseMs = 120;

        /// <summary>How long one dispatched work item may take before the kernel answers "timeout".</summary>
        public int ChunkTimeoutMs = 30000;

        /// <summary>Pause (on the cancel event, never a sleep) before re-dispatching after a "busy" answer.</summary>
        public int BusyBackoffMs = 250;

        /// <summary>Consecutive "busy" answers to ONE dispatch after which the build fails.</summary>
        public int MaxBusyAttempts = 40;

        public static GraphBuildOptions Default
        {
            get { return new GraphBuildOptions(); }
        }
    }

    internal sealed class GraphOps
    {
        private const string BuildOpLabel = "core.graph.build";
        private const string LockFileName = "build.lock";

        // A lock open refused with access-denied is retried (about 50 ms in all) before it counts as "busy": the
        // leftover of a core that is closing its lock right now is gone a moment later, a permanent refusal is not.
        private const int LockOpenAttempts = 3;
        private const int LockRetryDelayMs = 25;

        private const int StateIdle = 0;
        private const int StateBuilding = 1;
        private const int StateFailed = 2;
        private const int StateCancelled = 3;

        private enum Outcome
        {
            Ok,
            Done,
            Cancelled,
            Failed,
            Completed,
        }

        private sealed class Ticket
        {
            public volatile bool Abandoned;
        }

        private sealed class StepZero
        {
            public volatile ExtractionCursor? Cursor;
            public volatile IReadOnlyList<GraphDocumentInfo>? Documents;
        }

        private static readonly IReadOnlyList<GraphDocumentInfo> NoDocuments = new GraphDocumentInfo[0];

        private readonly IGraphDispatcher _dispatcher;
        private readonly Func<BatchWriter> _writerFactory;
        private readonly GraphBuildOptions _options;
        private readonly object _sync = new object();
        private readonly ManualResetEventSlim _cancel = new ManualResetEventSlim(false);

        // Guarded by _sync (written there; Status reads there).
        private BatchWriter? _writer;
        private string? _writerError;
        private GenerationWriter? _gen;
        private Thread? _thread;
        private Stopwatch? _stopwatch;
        private long _frozenElapsedMs;
        private long _buildGeneration;
        private long _completedGeneration = -1;
        private IReadOnlyList<GraphDocumentInfo> _documents = NoDocuments;
        private HashSet<string> _completedTracked = new HashSet<string>(StringComparer.Ordinal);
        private long _nodes;
        private long _edges;
        private string? _lastError;

        private volatile int _state = StateIdle;
        private volatile bool _stopped;
        private volatile DeltaPump? _pump;
        private volatile HashSet<string> _tracked = new HashSet<string>(StringComparer.Ordinal); // replaced, never mutated
        private IGraphSource? _source; // Volatile.Read/Write + Interlocked only

        /// <summary>All arguments are required. Performs no I/O and does not call <paramref name="writerFactory"/>.</summary>
        public GraphOps(IGraphDispatcher dispatcher, Func<BatchWriter> writerFactory, DeltaJournal journal, GraphBuildOptions options)
        {
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _writerFactory = writerFactory ?? throw new ArgumentNullException(nameof(writerFactory));
            Journal = journal ?? throw new ArgumentNullException(nameof(journal));
            _options = options ?? throw new ArgumentNullException(nameof(options));
        }

        /// <summary>The production wiring: the kernel's dispatcher and the per-process graph root (resolved lazily, inside Build).</summary>
        public static GraphOps ForKernel(IHarnessKernel kernel)
        {
            var dispatcher = new KernelGraphDispatcher(kernel);
            return new GraphOps(dispatcher, () => BatchWriter.ForProcess(kernel.ProcessId), new DeltaJournal(),
                new GraphBuildOptions { UserActive = UserActivity.InThisProcess });
        }

        /// <summary>The extraction source; null until KG.6 wires it. Set to null by <see cref="Shutdown"/>.</summary>
        public IGraphSource? Source
        {
            get { return Volatile.Read(ref _source); }
            set { Volatile.Write(ref _source, value); }
        }

        public DeltaJournal Journal { get; }

        /// <summary>Test seam: called on the build thread after the last chunk and before the final stop check and Complete.</summary>
        internal Action? BeforeComplete { get; set; }

        /// <summary>Test seam: called on the build thread right before a build that did not complete aborts its generation.</summary>
        internal Action? BeforeAbort { get; set; }

        /// <summary>Test seam: called on the Build caller's thread before each retry of a lock open that was refused with access-denied.</summary>
        internal Action? BeforeLockRetry { get; set; }

        /// <summary>Null until the first build got as far as opening its writer.</summary>
        public DeltaPump? Pump
        {
            get { return _pump; }
        }

        public bool IsBuilding
        {
            get { return _state == StateBuilding; }
        }

        /// <summary>
        /// True when <paramref name="documentKey"/> is in the document set of the last completed build, or of
        /// the build in progress once its first dispatch finished. Lock-free; used to keep edits in unrelated
        /// open documents away from the pump.
        /// </summary>
        public bool IsTrackedDocument(string documentKey)
        {
            if (documentKey == null) return false;
            return _tracked.Contains(documentKey);
        }

        // ---- Build --------------------------------------------------------------------------------------

        internal PipeResponse Build(string op)
        {
            lock (_sync)
            {
                try
                {
                    return BuildLocked(op);
                }
                catch (Exception ex)
                {
                    return Fail(ex.Message);
                }
            }
        }

        private PipeResponse BuildLocked(string op)
        {
            if (_stopped) return Fail("graph ops are stopped");
            if (_state == StateBuilding) return AlreadyBuilding("generation " + _buildGeneration.ToString(CultureInfo.InvariantCulture) + " is still being built");

            var source = Source;
            if (source == null) return Fail("graph extraction is not available in this core");

            BatchWriter writer;
            try
            {
                writer = EnsureWriter();
                _writerError = null;
            }
            catch (Exception ex)
            {
                _writerError = ex.Message;
                return Fail("graph store unavailable: " + ex.Message);
            }

            // Cross-instance build lock: a reloaded core is a fresh GraphOps that shares no managed state with
            // the old one, so the OS-level lock is the only owner both can see.
            try
            {
                Directory.CreateDirectory(writer.Root);
            }
            catch (Exception ex)
            {
                _writerError = ex.Message;
                return Fail("graph store unavailable: " + ex.Message);
            }

            FileStream? lockStream;
            var refused = OpenBuildLock(writer.Root, out lockStream);
            if (refused != null) return refused;
            if (lockStream == null) return Fail("graph store unavailable: the build lock was not opened");

            GenerationWriter gen;
            try
            {
                Journal.Clear();
                Journal.Enabled = true;
                gen = writer.BeginGeneration();
            }
            catch (Exception ex)
            {
                ReleaseLock(lockStream);
                Journal.Enabled = false;
                return Fail(ex.Message);
            }

            _cancel.Reset();
            _gen = gen;
            _buildGeneration = gen.Generation;
            _lastError = null;
            _stopwatch = Stopwatch.StartNew();
            _state = StateBuilding;

            try
            {
                var thread = new Thread(() => Loop(source, gen, lockStream))
                {
                    IsBackground = true,
                    Name = "rvtharness-graph-build",
                };
                _thread = thread;
                thread.Start();
            }
            catch (Exception ex)
            {
                // The loop never ran: undo what this call did and stay idle.
                _thread = null;
                _state = StateIdle;
                _gen = null;
                _stopwatch = null;
                try { gen.Abort(); } catch (Exception) { }
                ResetJournal();
                ReleaseLock(lockStream);
                return Fail(ex.Message);
            }

            var data = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["state"] = "started",
                ["generation"] = gen.Generation,
            };
            return Result(op, data);
        }

        /// <summary>Caller holds _sync. Creates the writer (once) and the pump over it (once).</summary>
        private BatchWriter EnsureWriter()
        {
            var writer = _writer;
            if (writer == null)
            {
                writer = _writerFactory();
                if (writer == null) throw new InvalidOperationException("the graph writer factory returned no writer");
                _writer = writer;
            }
            if (_pump == null)
            {
                _pump = new DeltaPump(Journal, writer, () => Source, () => IsBuilding);
            }
            return writer;
        }

        // ---- the loop (build thread) --------------------------------------------------------------------

        private void Loop(IGraphSource source, GenerationWriter gen, FileStream lockStream)
        {
            var outcome = Outcome.Failed;
            string? message = null;
            IReadOnlyList<GraphDocumentInfo> docs = NoDocuments;
            try
            {
                outcome = Extract(source, gen, out docs, out message);
                if (outcome == Outcome.Done)
                {
                    var beforeComplete = BeforeComplete;
                    if (beforeComplete != null) beforeComplete();

                    // Shutdown may have run (and its join may have timed out) since the last flag check: a stopped
                    // core publishes nothing, so this is a cancel and the generation is aborted below.
                    if (_stopped) outcome = Outcome.Cancelled;
                }
                if (outcome == Outcome.Done)
                {
                    try
                    {
                        gen.Complete(docs, DateTime.UtcNow);
                        outcome = Outcome.Completed;
                    }
                    catch (Exception ex)
                    {
                        outcome = Outcome.Failed;
                        message = "completing generation " + gen.Generation.ToString(CultureInfo.InvariantCulture) + " failed: " + ex.Message;
                    }
                }
            }
            catch (Exception ex)
            {
                outcome = Outcome.Failed;
                message = ex.Message + " (" + ex.GetType().Name + ")";
            }
            finally
            {
                // Order matters: finish the generation, free the build lock, THEN publish the final state, so a
                // Build that sees "idle" can never meet the old lock.
                if (outcome != Outcome.Completed)
                {
                    var beforeAbort = BeforeAbort;
                    if (beforeAbort != null)
                    {
                        try { beforeAbort(); } catch (Exception) { }
                    }
                    try { gen.Abort(); } catch (Exception) { }
                    ResetJournal();
                }
                ReleaseLock(lockStream);
                Finish(outcome, message, gen, docs);
            }
        }

        private void Finish(Outcome outcome, string? message, GenerationWriter gen, IReadOnlyList<GraphDocumentInfo> docs)
        {
            lock (_sync)
            {
                if (outcome == Outcome.Completed)
                {
                    _completedGeneration = gen.Generation;
                    _documents = docs;
                    _nodes = gen.NodesWritten;
                    _edges = gen.EdgesWritten;
                    _lastError = null;
                    _completedTracked = KeysOf(docs);
                    _state = StateIdle;
                }
                else if (outcome == Outcome.Cancelled)
                {
                    _state = StateCancelled;
                }
                else
                {
                    _lastError = string.IsNullOrEmpty(message) ? "graph build failed" : message;
                    _state = StateFailed;
                }

                _tracked = _completedTracked;
                var sw = _stopwatch;
                _frozenElapsedMs = sw == null ? 0 : sw.ElapsedMilliseconds;
                _gen = null;
            }
        }

        /// <summary>Step 0 (attach, list the documents, build the cursor), then one dispatch per chunk until the cursor is done.</summary>
        private Outcome Extract(IGraphSource source, GenerationWriter gen, out IReadOnlyList<GraphDocumentInfo> docs, out string? message)
        {
            docs = NoDocuments;
            message = null;
            var generation = gen.Generation.ToString(CultureInfo.InvariantCulture);

            if (CancelRequested()) return Outcome.Cancelled;

            StepZero? zero = null;
            PipeResponse? reply;
            var sent = Send(
                "graph-build-" + generation + "-0",
                ticket =>
                {
                    var holder = new StepZero();
                    zero = holder;
                    return app =>
                    {
                        try
                        {
                            if (ticket.Abandoned || _stopped) return NoOpReply();
                            source.Attach(app);
                            var list = new List<GraphDocumentInfo>(source.Documents());
                            holder.Documents = list;
                            holder.Cursor = new ExtractionCursor(list);
                            return OkReply("0");
                        }
                        catch (Exception ex)
                        {
                            return WorkError(ex);
                        }
                    };
                },
                out reply,
                out message);
            if (sent != Outcome.Ok) return sent;

            var cursor = zero?.Cursor;
            var documents = zero?.Documents;
            if (cursor == null || documents == null)
            {
                if (CancelRequested()) return Outcome.Cancelled;
                message = "extraction did not start";
                return Outcome.Failed;
            }

            docs = documents;
            _tracked = KeysOf(documents);

            var chunk = 0;
            var stalls = 0;
            while (true)
            {
                if (CancelRequested()) return Outcome.Cancelled;
                if (cursor.Done) return Outcome.Done;

                var gentle = UserActive();
                if (gentle && _cancel.Wait(_options.GentlePauseMs)) return Outcome.Cancelled;
                var budget = gentle ? _options.GentleChunkBudgetMs : _options.ChunkBudgetMs;

                chunk++;
                var documentIndex = cursor.DocumentIndex;
                var phase = cursor.Phase;
                var position = cursor.Position;

                sent = Send(
                    "graph-build-" + generation + "-" + chunk.ToString(CultureInfo.InvariantCulture),
                    ticket =>
                    {
                        // One sink per dispatch, bound to ITS ticket: an item that outlives its timeout (or the
                        // core) must not record uids into a journal that has been reset since.
                        var sink = new UidTrackingSink(gen, Journal, () => ticket.Abandoned || _stopped);
                        return app =>
                        {
                            try
                            {
                                if (ticket.Abandoned || _stopped) return NoOpReply();
                                source.Attach(app);
                                var n = source.ExtractChunk(cursor, sink, budget);
                                return OkReply(n.ToString(CultureInfo.InvariantCulture));
                            }
                            catch (Exception ex)
                            {
                                return WorkError(ex);
                            }
                        };
                    },
                    out reply,
                    out message);
                if (sent != Outcome.Ok) return sent;

                long written;
                var data = ((CoreResultResponse)reply!).Data;
                if (!long.TryParse(data, NumberStyles.Integer, CultureInfo.InvariantCulture, out written)) written = 0;

                if (written == 0 && cursor.DocumentIndex == documentIndex && cursor.Phase == phase && cursor.Position == position)
                {
                    stalls++;
                    if (stalls >= 3)
                    {
                        message = "extraction stalled at " + cursor.Describe();
                        return Outcome.Failed;
                    }
                }
                else
                {
                    stalls = 0;
                }
            }
        }

        /// <summary>
        /// One dispatch with its answer handling. A "busy" answer is retried (new ticket each time) after a
        /// wait on the cancel event; "timeout" abandons the ticket and fails at once, as does "denied" and any
        /// other error. Returns Ok (with the CoreResultResponse), Cancelled or Failed (with a message).
        /// </summary>
        private Outcome Send(string requestId, Func<Ticket, Func<object, PipeResponse>> workFactory, out PipeResponse? reply, out string? message)
        {
            reply = null;
            message = null;
            var busy = 0;
            while (true)
            {
                var ticket = new Ticket();
                var work = workFactory(ticket);
                PipeResponse response;
                try
                {
                    response = _dispatcher.Dispatch(BuildOpLabel, requestId, _options.ChunkTimeoutMs, work);
                }
                catch (Exception ex)
                {
                    ticket.Abandoned = true;
                    message = "dispatch failed: " + ex.Message;
                    return Outcome.Failed;
                }

                var result = response as CoreResultResponse;
                if (result != null)
                {
                    reply = result;
                    return Outcome.Ok;
                }

                var error = response as ErrorResponse;
                if (error == null)
                {
                    ticket.Abandoned = true;
                    message = "unexpected answer from the kernel: " + (response == null ? "null" : response.GetType().Name);
                    return Outcome.Failed;
                }

                if (string.Equals(error.Code, ErrorCodes.Busy, StringComparison.Ordinal))
                {
                    busy++;
                    if (busy >= _options.MaxBusyAttempts)
                    {
                        message = "kernel busy after " + busy.ToString(CultureInfo.InvariantCulture) + " attempts";
                        return Outcome.Failed;
                    }
                    if (_cancel.Wait(_options.BusyBackoffMs)) return Outcome.Cancelled;
                    continue;
                }

                // Timeout: the item may still run later. Denied/other: it should never run, but marking it
                // abandoned costs nothing and makes a late run a no-op either way.
                ticket.Abandoned = true;
                message = string.IsNullOrEmpty(error.Message) ? error.Code : error.Message;
                return Outcome.Failed;
            }
        }

        private bool UserActive()
        {
            try { return _options.UserActive?.Invoke() ?? false; }
            catch (Exception) { return false; }
        }

        private bool CancelRequested()
        {
            return _stopped || _cancel.IsSet;
        }

        /// <summary>Half-built sessions must not feed deltas into the previous generation with an emptied uid map.</summary>
        private void ResetJournal()
        {
            try
            {
                Journal.Enabled = false;
                Journal.Clear();
            }
            catch (Exception) { }
        }

        /// <summary>
        /// Opens the cross-instance build lock. Null (and a stream) on success, else the answer for the caller.
        /// A sharing or lock violation is a held lock and is answered at once. Access-denied is looked at first:
        /// a directory or read-only file at the lock path can never be opened, so it is a store problem; any
        /// other access-denied on an existing entry is retried (<see cref="LockOpenAttempts"/> opens,
        /// <see cref="LockRetryDelayMs"/> ms apart) and only a persisting refusal means "busy".
        /// </summary>
        private PipeResponse? OpenBuildLock(string root, out FileStream? lockStream)
        {
            lockStream = null;
            var lockPath = Path.Combine(root, LockFileName);
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    lockStream = new FileStream(
                        lockPath,
                        FileMode.OpenOrCreate,
                        FileAccess.ReadWrite,
                        FileShare.None,
                        1,
                        FileOptions.DeleteOnClose);
                    return null;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    if (!(ex is UnauthorizedAccessException)) return ClassifyLockOpenFailure(ex, false);
                    if (LockPathUnopenable(lockPath)) return Fail("graph store unavailable: " + LockFileName + " is a directory or a read-only file (" + ex.Message + ")");
                    var present = LockEntryPresent(root);
                    if (!present || attempt >= LockOpenAttempts) return ClassifyLockOpenFailure(ex, present);
                }

                var beforeRetry = BeforeLockRetry;
                if (beforeRetry != null)
                {
                    try { beforeRetry(); } catch (Exception) { }
                }
                Thread.Sleep(LockRetryDelayMs);
            }
        }

        /// <summary>True when the lock path is a directory or a read-only file: access-denied there is permanent. Unreadable attributes (a delete-pending entry) answer false.</summary>
        private static bool LockPathUnopenable(string lockPath)
        {
            try
            {
                var attributes = File.GetAttributes(lockPath);
                return (attributes & (FileAttributes.Directory | FileAttributes.ReadOnly)) != 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Maps a failure to open the build lock file. Only a sharing or lock violation (Win32 32 or 33), or an
        /// access-denied on a lock entry that exists (a delete-pending file whose last holder is closing), means
        /// another core instance owns the build. Anything else (missing directory, full disk, a real permission
        /// problem) is a store problem and must not be reported as a build in progress.
        /// </summary>
        internal static PipeResponse ClassifyLockOpenFailure(Exception ex, bool lockEntryPresent)
        {
            var io = ex as IOException;
            if (io != null)
            {
                var win32 = io.HResult & 0xFFFF;
                if (win32 == 32 || win32 == 33) return AlreadyBuilding("another core instance holds the build lock");
            }
            else if (ex is UnauthorizedAccessException && lockEntryPresent)
            {
                return AlreadyBuilding("another core instance holds the build lock");
            }
            return Fail("graph store unavailable: " + ex.Message);
        }

        /// <summary>True when the root lists the lock file. A delete-pending file answers File.Exists false, so the directory listing is asked too.</summary>
        private static bool LockEntryPresent(string root)
        {
            try
            {
                if (File.Exists(Path.Combine(root, LockFileName))) return true;
                foreach (var entry in Directory.EnumerateFileSystemEntries(root, LockFileName)) return entry != null;
            }
            catch (Exception) { }
            return false;
        }

        private static void ReleaseLock(FileStream lockStream)
        {
            try { lockStream.Dispose(); } catch (Exception) { }
        }

        private static HashSet<string> KeysOf(IReadOnlyList<GraphDocumentInfo> docs)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var doc in docs) set.Add(doc.Key);
            return set;
        }

        // ---- Status / Cancel ----------------------------------------------------------------------------

        /// <summary>Never dispatches and never waits on the loop: reads under _sync only.</summary>
        internal PipeResponse Status(string op)
        {
            try
            {
                int state;
                long generation;
                IReadOnlyList<GraphDocumentInfo> documents;
                long nodes, edges, elapsed;
                string? buildError;
                BatchWriter? writer;
                string? writerError;
                lock (_sync)
                {
                    state = _state;
                    var gen = _gen;
                    if (state == StateBuilding && gen != null)
                    {
                        generation = _buildGeneration;
                        nodes = gen.NodesWritten;
                        edges = gen.EdgesWritten;
                    }
                    else
                    {
                        generation = _completedGeneration;
                        nodes = _nodes;
                        edges = _edges;
                    }
                    documents = _documents;
                    var sw = _stopwatch;
                    elapsed = state == StateBuilding && sw != null ? sw.ElapsedMilliseconds : _frozenElapsedMs;
                    buildError = _lastError;
                    writer = _writer;
                    writerError = _writerError;
                }

                var pendingIds = (long)Journal.PendingIdCount;
                var pump = _pump;
                if (pump != null) pendingIds += pump.InFlightIds; // after the journal's count, see InFlightIds
                var pumpError = pump == null ? null : pump.LastError;
                var droppedForeignEdges = pump == null ? 0L : pump.DroppedForeignEdges;
                var droppedPrunedTargetEdges = pump == null ? 0L : pump.DroppedPrunedTargetEdges;

                var documentList = new List<object?>();
                foreach (var doc in documents)
                {
                    documentList.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["key"] = doc.Key,
                        ["title"] = doc.Title,
                        ["isLink"] = doc.IsLink,
                    });
                }

                var needsRebuild = new List<object?>();
                var rebuildKeys = Journal.NeedsRebuild;
                foreach (var key in rebuildKeys) needsRebuild.Add(key);

                var data = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["state"] = StateName(state),
                    ["generation"] = generation,
                    ["documents"] = documentList,
                    ["counts"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["nodes"] = nodes,
                        ["edges"] = edges,
                    },
                    ["lastDeltaSeq"] = writer == null ? 0L : writer.LastDeltaSeq,
                    ["lastError"] = buildError ?? pumpError ?? writerError,
                    ["pendingDeltaIds"] = pendingIds,
                    ["needsRebuild"] = needsRebuild,
                    ["stale"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["needsRebuild"] = rebuildKeys.Count > 0,
                        ["deltaFailing"] = pumpError != null,
                        ["journalOff"] = !Journal.Enabled,
                    },
                    ["droppedForeignEdges"] = droppedForeignEdges,
                    ["droppedPrunedTargetEdges"] = droppedPrunedTargetEdges,
                    ["elapsedMs"] = elapsed,
                };
                return Result(op, data);
            }
            catch (Exception ex)
            {
                return Fail(ex.Message);
            }
        }

        /// <summary>Asks a running build to stop at its next chunk boundary; otherwise reports the current state. Never throws.</summary>
        internal PipeResponse Cancel(string op)
        {
            try
            {
                string state;
                lock (_sync)
                {
                    if (_state == StateBuilding)
                    {
                        _cancel.Set();
                        state = "cancelling";
                    }
                    else
                    {
                        state = StateName(_state);
                    }
                }
                return Result(op, new Dictionary<string, object?>(StringComparer.Ordinal) { ["state"] = state });
            }
            catch (Exception ex)
            {
                return Fail(ex.Message);
            }
        }

        // ---- Shutdown -----------------------------------------------------------------------------------

        /// <summary>
        /// Stops the build (flag, bounded join), switches the journal off and detaches the source. A build
        /// thread still blocked inside a dispatch ends on its next flag check and frees its build lock then.
        /// Idempotent; never dispatches; never throws.
        /// </summary>
        public void Shutdown(int joinMs)
        {
            try
            {
                Thread? thread;
                lock (_sync)
                {
                    _stopped = true;
                    _cancel.Set();
                    thread = _thread;
                }
                if (thread != null && joinMs > 0 && thread != Thread.CurrentThread)
                {
                    thread.Join(joinMs);
                }
                Journal.Enabled = false;
                var source = Interlocked.Exchange(ref _source, null);
                try { source?.Detach(); } catch (Exception) { }
            }
            catch (Exception)
            {
                // Shutdown runs from HarnessCore.Stop; it must never take that down.
            }
        }

        // ---- response shaping ---------------------------------------------------------------------------

        private static string StateName(int state)
        {
            switch (state)
            {
                case StateBuilding: return "building";
                case StateFailed: return "failed";
                case StateCancelled: return "cancelled";
                default: return "idle";
            }
        }

        private static PipeResponse Result(string op, Dictionary<string, object?> data)
        {
            return new CoreResultResponse { Op = op, Ok = true, Data = JsonCodec.Serialize(data) };
        }

        private static ErrorResponse Fail(string message)
        {
            return new ErrorResponse { Code = ErrorCodes.Exception, Message = message };
        }

        private static ErrorResponse AlreadyBuilding(string detail)
        {
            return new ErrorResponse { Code = ErrorCodes.Busy, Message = "already-building: " + detail };
        }

        private static PipeResponse OkReply(string data)
        {
            return new CoreResultResponse { Op = BuildOpLabel, Ok = true, Data = data };
        }

        private static PipeResponse NoOpReply()
        {
            return OkReply("0");
        }

        private static PipeResponse WorkError(Exception ex)
        {
            return new ErrorResponse { Code = ErrorCodes.Exception, Message = ex.Message, Stack = ex.ToString() };
        }

        /// <summary>Forwards to the generation writer and remembers raw id -> uid for the delta pump's deletes.</summary>
        private sealed class UidTrackingSink : IGraphBatchSink
        {
            private readonly GenerationWriter _inner;
            private readonly DeltaJournal _journal;
            private readonly Func<bool> _isStale;

            public UidTrackingSink(GenerationWriter inner, DeltaJournal journal, Func<bool> isStale)
            {
                _inner = inner;
                _journal = journal;
                _isStale = isStale;
            }

            public void WriteNode(GraphNode node, long rawId)
            {
                _inner.WriteNode(node, rawId);
                // Re-checked AFTER the write: an abandoned or stopped item may have passed the writer's own
                // closed check just before the loop aborted the generation and reset the journal.
                if (rawId >= 0 && !_isStale()) _journal.SetUid(node.Document, rawId, node.Uid);
            }

            public void WriteEdge(GraphEdge edge, string fromKind, string toKind)
            {
                _inner.WriteEdge(edge, fromKind, toKind);
            }
        }
    }
}
