using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RvtDevHarness.Core.Graph;

namespace RvtDevHarness.Graph
{
    /// <summary>The outcome of one <see cref="GraphLoader.CatchUpAsync"/> call.</summary>
    public sealed class CatchUpResult
    {
        public CatchUpResult(long generation, int appliedDeltas, bool loadedFullGeneration, bool loadedFromSnapshot,
            string? error, IReadOnlyList<string> staleDocuments, bool moreDeltasPending = false)
        {
            Generation = generation;
            AppliedDeltas = appliedDeltas;
            LoadedFullGeneration = loadedFullGeneration;
            LoadedFromSnapshot = loadedFromSnapshot;
            Error = error;
            StaleDocuments = staleDocuments;
            MoreDeltasPending = moreDeltasPending;
        }

        /// <summary>The batch generation now in the store, or -1 when none has been loaded.</summary>
        public long Generation { get; }

        public int AppliedDeltas { get; }

        public bool LoadedFullGeneration { get; }

        public bool LoadedFromSnapshot { get; }

        /// <summary>Why the call could not finish its work (the store keeps whatever it already had); null when it did.</summary>
        public string? Error { get; }

        public IReadOnlyList<string> StaleDocuments { get; }

        /// <summary>True when the delta read budget ended this call early and more delta files are waiting; call again.</summary>
        public bool MoreDeltasPending { get; }
    }

    /// <summary>
    /// Catch-up from the Core batch directory into a <see cref="GraphStore"/> or a <see cref="SqliteGraphStore"/> (WP-KG.2b): the newest complete
    /// generation (manifest.json present) is loaded in full, then its delta files are applied in order. It is
    /// the only holder of the store's write lease path. All file reading and decoding happens WITHOUT a lease;
    /// the write lease is taken only to run BulkLoad/ApplyDelta, and never when there is nothing to do, so an
    /// idle catch-up never waits for a query. Calls are serialised, so two concurrent callers load once.
    ///
    /// A SQLite store needs no lease and no snapshot. It keeps its own position in the file, which is read at the start of every
    /// call, because another process may have moved it on; the store refuses a write planned from an older position, and the call
    /// then plans again.
    /// </summary>
    public sealed class GraphLoader
    {
        private const long MaxManifestBytes = 16L * 1024 * 1024;
        private const long MaxDeltaSeq = 99999999;

        // Exactly one of the two is set.
        private readonly GraphStore? _store;
        private readonly SqliteGraphStore? _file;
        private readonly string _notBefore = "";
        private readonly SemaphoreSlim _serial = new SemaphoreSlim(1, 1);

        // State, touched only inside _serial (the public getters read it unlocked).
        private long _loadedGen = -1;
        private string _loadedCreated = "";
        private long _lastSeq;
        private long _refusedGen = -1;
        private string _refusedCreated = "";
        private string? _refusedError;
        private IReadOnlyList<string> _lastStale = new List<string>();
        private volatile string? _lastSnapshotError;

        /// <param name="batchRoot">An absolute directory holding the gen-N directories. Nothing is read or created here.</param>
        /// <param name="snapshotPath">Where the fast-start snapshot lives, or null for none. Must be absolute.</param>
        public GraphLoader(string batchRoot, GraphStore store, string? snapshotPath)
        {
            if (string.IsNullOrEmpty(batchRoot)) throw new ArgumentException("batchRoot must not be empty", nameof(batchRoot));
            if (!Path.IsPathRooted(batchRoot)) throw new ArgumentException("batchRoot must be an absolute path", nameof(batchRoot));
            if (store is null) throw new ArgumentNullException(nameof(store));
            if (snapshotPath != null && (snapshotPath.Length == 0 || !Path.IsPathRooted(snapshotPath)))
                throw new ArgumentException("snapshotPath must be an absolute path", nameof(snapshotPath));
            BatchRoot = batchRoot;
            _store = store;
            SnapshotPath = snapshotPath;
        }

        /// <param name="batchRoot">An absolute directory holding the gen-N directories. Nothing is read or created here.</param>
        /// <param name="notBefore">
        /// UTC start of the Revit session. A generation written earlier belongs to an older Revit process that had the same id, and is ignored.
        /// </param>
        public GraphLoader(string batchRoot, SqliteGraphStore store, DateTime? notBefore = null)
        {
            if (string.IsNullOrEmpty(batchRoot)) throw new ArgumentException("batchRoot must not be empty", nameof(batchRoot));
            if (!Path.IsPathRooted(batchRoot)) throw new ArgumentException("batchRoot must be an absolute path", nameof(batchRoot));
            BatchRoot = batchRoot;
            _file = store ?? throw new ArgumentNullException(nameof(store));
            if (notBefore != null) _notBefore = GraphManifest.FormatCreatedUtc(notBefore.Value);
        }

        /// <summary>The production root of one Revit process: <c>%LOCALAPPDATA%\RvtDevHarness\graph\&lt;pid&gt;</c> (mirror of BatchWriter.ForProcess). Creates nothing.</summary>
        public static string RootForPid(int pid)
        {
            if (pid <= 0) throw new ArgumentOutOfRangeException(nameof(pid));
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(local, "RvtDevHarness", "graph", pid.ToString(CultureInfo.InvariantCulture));
        }

        public string BatchRoot { get; }

        public string? SnapshotPath { get; }

        /// <summary>The batch generation in the store; -1 until a full load succeeded.</summary>
        public long LoadedGeneration => Volatile.Read(ref _loadedGen);

        /// <summary>The seq of the last delta applied to the loaded generation; 0 right after a full load.</summary>
        public long LastAppliedSeq => Volatile.Read(ref _lastSeq);

        /// <summary>The last swallowed snapshot write failure; null when the last write worked (or none was tried).</summary>
        public string? LastSnapshotError => _lastSnapshotError;

        /// <summary>
        /// Test seam, internal: called with the generation number once per full-load attempt, after the manifest
        /// decoded and before any data file is opened. Production leaves it null.
        /// </summary>
        internal Action<long>? BeforeDataRead { get; set; }

        /// <summary>Test seams: the read budget for pending deltas (see <see cref="ReadDeltas"/>). Internal so a test can shrink them.</summary>
        internal long DeltaByteBudget = 64L * 1024 * 1024;

        internal long DeltaRecordBudget = 1_000_000;

        public async Task<CatchUpResult> CatchUpAsync(CancellationToken ct = default)
        {
            await _serial.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return await CatchUpCoreAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                _serial.Release();
            }
        }

        // ---- the routine -----------------------------------------------------------------------------------

        private async Task<CatchUpResult> CatchUpCoreAsync(CancellationToken ct)
        {
            var allowSnapshot = true;
            while (true)
            {
                var from = GraphPosition.None;
                if (_file != null)
                {
                    from = _file.ReadPosition();
                    var usable = !IsTooOld(from.CreatedUtc);
                    Volatile.Write(ref _loadedGen, usable ? from.BatchGeneration : -1);
                    _loadedCreated = usable ? from.CreatedUtc : "";
                    Volatile.Write(ref _lastSeq, usable ? from.DeltaSeq : 0);
                    _lastStale = _file.StaleDocuments();
                }

                var plan = await PlanWithPruneRetryAsync(allowSnapshot, ct).ConfigureAwait(false);
                if (plan.Error != null || !plan.HasWork)
                {
                    if (plan.Error != null && plan.Remember)
                    {
                        _refusedGen = plan.Generation;
                        _refusedCreated = plan.CreatedUtc;
                        _refusedError = plan.Error;
                    }

                    // No lease for a refusal, an idle call, or a delta that could not even be decoded.
                    return Result(0, false, false, plan.Error ?? plan.PendingError);
                }

                ct.ThrowIfCancellationRequested();
                var applied = 0;
                string? error = null;
                var loadedFull = false;
                var redoWithoutSnapshot = false;

                // PHASE B: the only place the write lease is taken.
                using (_store is null ? null : await _store.Lease.AcquireWriteAsync(ct).ConfigureAwait(false))
                {
                    try
                    {
                        if (plan.Full)
                        {
                            try
                            {
                                var to = new GraphPosition(plan.Generation, plan.CreatedUtc, plan.BaseSeq);
                                if (_file != null) _file.LoadAt(plan.Nodes!, plan.Edges!, from, to, ct);
                                else _store!.BulkLoad(plan.Nodes!, plan.Edges!, ct);
                                from = to;
                                loadedFull = true;
                                Volatile.Write(ref _loadedGen, plan.Generation);
                                _loadedCreated = plan.CreatedUtc;
                                Volatile.Write(ref _lastSeq, plan.BaseSeq);
                                _refusedGen = -1;
                                _refusedCreated = "";
                                _refusedError = null;
                            }
                            catch (GraphStoreException ex)
                            {
                                if (plan.FromSnapshot)
                                {
                                    redoWithoutSnapshot = true;
                                }
                                else
                                {
                                    error = "load refused: " + ex.Code + ": " + ex.Message;
                                    _refusedGen = plan.Generation;
                                    _refusedCreated = plan.CreatedUtc;
                                    _refusedError = error;
                                }
                            }
                        }

                        if (!redoWithoutSnapshot && error == null)
                        {
                            foreach (var delta in plan.Deltas)
                            {
                                try
                                {
                                    var to = new GraphPosition(plan.Generation, plan.CreatedUtc, delta.Seq);
                                    if (_file != null) _file.ApplyAt(delta.Records, from, to, ct);
                                    else _store!.ApplyDelta(delta.Records, ct);
                                    from = to;
                                }
                                catch (GraphStoreException ex)
                                {
                                    error = "delta " + delta.Seq.ToString(CultureInfo.InvariantCulture) + " refused: " + ex.Code + ": " + ex.Message;
                                    break;
                                }

                                Volatile.Write(ref _lastSeq, delta.Seq);
                                applied++;
                            }

                            if (error == null && plan.PendingError != null) error = plan.PendingError;
                        }
                    }
                    catch (GraphPositionChangedException)
                    {
                        // Another process got here first; what this call had already written stays valid.
                        continue;
                    }
                    finally
                    {
                        // The write lease satisfies the store's read check, so the stale list is read before it is released.
                        if (loadedFull || applied > 0) _lastStale = _file != null ? _file.StaleDocuments() : _store!.StaleDocuments();
                    }
                }

                if (redoWithoutSnapshot)
                {
                    // The snapshot passed its own checks but the store refuses it: rebuild from the NDJSON, once.
                    allowSnapshot = false;
                    continue;
                }

                if (loadedFull && !plan.FromSnapshot && SnapshotPath != null)
                {
                    await WriteSnapshotAsync(plan).ConfigureAwait(false);
                }

                return Result(applied, loadedFull, loadedFull && plan.FromSnapshot, error, plan.MoreDeltasPending && error == null);
            }
        }

        private CatchUpResult Result(int applied, bool loadedFull, bool fromSnapshot, string? error, bool moreDeltasPending = false)
        {
            return new CatchUpResult(Volatile.Read(ref _loadedGen), applied, loadedFull, fromSnapshot, error, _lastStale, moreDeltasPending);
        }

        private async Task WriteSnapshotAsync(Plan plan)
        {
            try
            {
                var path = SnapshotPath!;
                var nodes = plan.Nodes!;
                var edges = plan.Edges!;
                var generation = plan.Generation;
                var created = plan.CreatedUtc;
                // lastDeltaSeq is 0: the deltas are applied again from their files at the next start.
                await Task.Run(() => GraphSnapshot.Write(path, generation, 0, created, nodes, edges)).ConfigureAwait(false);
                _lastSnapshotError = null;
            }
            catch (Exception ex)
            {
                _lastSnapshotError = ex.GetType().Name + ": " + ex.Message;
            }
        }

        // PRUNE RACE: the writer may delete the generation while it is being read; redo probe + read once.
        private async Task<Plan> PlanWithPruneRetryAsync(bool allowSnapshot, CancellationToken ct)
        {
            try
            {
                return await Task.Run(() => BuildPlan(allowSnapshot, ct), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is DirectoryNotFoundException || ex is FileNotFoundException)
            {
            }

            Plan second;
            try
            {
                second = await Task.Run(() => BuildPlan(allowSnapshot, ct), ct).ConfigureAwait(false);
            }
            catch (MissingDataFileException ex) when (Directory.Exists(ex.Dir) && File.Exists(Path.Combine(ex.Dir, GraphBatchFormat.ManifestFileName)))
            {
                // The generation (and its manifest, which a prune deletes first) still stands, yet a listed file is
                // gone: it is damaged, not pruned. Remember the refusal like any other.
                return Plan.Failure("missing file: " + ex.MissingName, true, ex.Generation, ex.CreatedUtc);
            }
            catch (Exception ex) when (ex is DirectoryNotFoundException || ex is FileNotFoundException)
            {
                return Plan.Failure("generation pruned while loading", false, -1, "");
            }

            if (second.Nothing) return Plan.Failure("generation pruned while loading", false, -1, "");
            return second;
        }

        // ---- plan: probe, decide and phase A (no lease) ------------------------------------------------------

        private sealed class DeltaFile
        {
            public DeltaFile(long seq, List<GraphDeltaRecord> records)
            {
                Seq = seq;
                Records = records;
            }

            public long Seq { get; }

            public List<GraphDeltaRecord> Records { get; }
        }

        private sealed class Plan
        {
            public bool Nothing;
            public string? Error;
            public bool Remember;
            public long Generation;
            public string CreatedUtc = "";
            public bool Full;
            public bool FromSnapshot;
            public List<GraphNode>? Nodes;
            public List<GraphEdge>? Edges;
            public long BaseSeq;
            public readonly List<DeltaFile> Deltas = new List<DeltaFile>();
            public string? PendingError;
            public bool MoreDeltasPending;

            public bool HasWork => Full || Deltas.Count > 0;

            public static Plan NothingToDo()
            {
                return new Plan { Nothing = true };
            }

            public static Plan Failure(string error, bool remember, long generation, string createdUtc)
            {
                return new Plan { Error = error, Remember = remember, Generation = generation, CreatedUtc = createdUtc };
            }
        }

        // A file the manifest lists could not be opened; a prune race or a damaged generation, told apart by the caller.
        private sealed class MissingDataFileException : FileNotFoundException
        {
            public MissingDataFileException(string missingName, string dir, long generation, string createdUtc)
                : base("missing file: " + missingName)
            {
                MissingName = missingName;
                Dir = dir;
                Generation = generation;
                CreatedUtc = createdUtc;
            }

            public string MissingName { get; }

            public string Dir { get; }

            public long Generation { get; }

            public string CreatedUtc { get; }
        }

        // A data file disagrees with its manifest or is malformed: the whole generation is refused.
        private sealed class RefusedException : Exception
        {
            public RefusedException(string message)
                : base(message)
            {
            }
        }

        private sealed class Probed
        {
            public string? Error;
            public string Dir = "";
            public long Number;
            public GraphManifest? Manifest;
        }

        private Plan BuildPlan(bool allowSnapshot, CancellationToken ct)
        {
            try
            {
                return BuildPlanCore(allowSnapshot, ct);
            }
            catch (DirectoryNotFoundException)
            {
                throw;
            }
            catch (FileNotFoundException)
            {
                throw;
            }
            catch (IOException ex)
            {
                return Plan.Failure("io: " + ex.Message, false, -1, "");
            }
            catch (UnauthorizedAccessException ex)
            {
                return Plan.Failure("io: " + ex.Message, false, -1, "");
            }
        }

        private Plan BuildPlanCore(bool allowSnapshot, CancellationToken ct)
        {
            var probed = Probe();
            if (probed is null) return Plan.NothingToDo();
            if (probed.Error != null) return Plan.Failure(probed.Error, false, -1, "");

            var manifest = probed.Manifest!;
            var generation = probed.Number;
            var created = manifest.CreatedUtc;

            // DECIDE: identity is (generation, createdUtc).
            if (generation == _refusedGen && string.Equals(created, _refusedCreated, StringComparison.Ordinal))
                return Plan.Failure(_refusedError ?? "generation refused", false, generation, created);

            var plan = new Plan { Generation = generation, CreatedUtc = created };
            long lastSeq;
            if (generation == Volatile.Read(ref _loadedGen) && string.Equals(created, _loadedCreated, StringComparison.Ordinal))
            {
                lastSeq = Volatile.Read(ref _lastSeq);
                var next = lastSeq + 1;
                if (next > MaxDeltaSeq || !File.Exists(Path.Combine(probed.Dir, GraphBatchFormat.DeltaFileName(next))))
                    return Plan.NothingToDo();
            }
            else
            {
                plan.Full = true;
                lastSeq = 0;
                try
                {
                    ReadFullGeneration(plan, probed, manifest, allowSnapshot, ct);
                }
                catch (RefusedException ex)
                {
                    return Plan.Failure(ex.Message, true, generation, created);
                }
                catch (FileNotFoundException ex) when (!(ex is MissingDataFileException))
                {
                    var name = string.IsNullOrEmpty(ex.FileName) ? "(unknown)" : Path.GetFileName(ex.FileName);
                    throw new MissingDataFileException(name, probed.Dir, generation, created);
                }

                lastSeq = plan.BaseSeq;
            }

            ReadDeltas(plan, probed.Dir, lastSeq, ct);
            return plan;
        }

        // Both are "yyyy-MM-ddTHH:mm:ssZ", so ordinal order is time order.
        private bool IsTooOld(string createdUtc) => string.CompareOrdinal(createdUtc, _notBefore) < 0;

        /// <summary>The newest generation directory that holds a manifest, with the manifest decoded; null when none.</summary>
        private Probed? Probe()
        {
            if (!Directory.Exists(BatchRoot)) return null;
            string[] dirs;
            try
            {
                dirs = Directory.GetDirectories(BatchRoot);
            }
            catch (DirectoryNotFoundException)
            {
                return null;
            }

            var candidates = new List<KeyValuePair<long, string>>();
            foreach (var dir in dirs)
            {
                long number;
                if (!GraphBatchFormat.TryParseGenerationDirName(Path.GetFileName(dir), out number)) continue;
                try
                {
                    if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue;
                    if (!File.Exists(Path.Combine(dir, GraphBatchFormat.ManifestFileName))) continue;
                }
                catch (IOException)
                {
                    continue; // removed while we looked
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }

                candidates.Add(new KeyValuePair<long, string>(number, dir));
            }

            candidates.Sort((a, b) => b.Key.CompareTo(a.Key));
            foreach (var candidate in candidates)
            {
                string line;
                try
                {
                    var path = Path.Combine(candidate.Value, GraphBatchFormat.ManifestFileName);
                    using (var reader = new BoundedLineReader(OpenRead(path), (int)MaxManifestBytes))
                    {
                        string? first;
                        do
                        {
                            first = reader.ReadLine();
                        }
                        while (first != null && string.IsNullOrWhiteSpace(first));
                        if (first is null) throw new GraphFormatException("manifest is empty");
                        line = first;
                    }

                    var manifest = GraphBatchFormat.DecodeManifest(line);
                    if (manifest.Generation != candidate.Key)
                        throw new GraphFormatException("generation " + manifest.Generation.ToString(CultureInfo.InvariantCulture)
                            + " does not match directory gen-" + candidate.Key.ToString(CultureInfo.InvariantCulture));
                    if (IsTooOld(manifest.CreatedUtc)) return null;
                    return new Probed { Dir = candidate.Value, Number = candidate.Key, Manifest = manifest };
                }
                catch (GraphFormatException ex)
                {
                    // Torn, invalid or wrong-version: no fallback to an older generation.
                    return new Probed { Error = "manifest invalid: " + ex.Message };
                }
                catch (FileNotFoundException)
                {
                    continue; // pruned between the existence check and the open
                }
                catch (DirectoryNotFoundException)
                {
                    continue;
                }
            }

            return null;
        }

        private void ReadFullGeneration(Plan plan, Probed probed, GraphManifest manifest, bool allowSnapshot, CancellationToken ct)
        {
            long nodeTotal = 0;
            foreach (var count in manifest.NodeCounts.Values)
            {
                if (count > GraphSnapshot.MaxNodes - nodeTotal) throw new RefusedException("counts exceed the node limit of " + GraphSnapshot.MaxNodes.ToString(CultureInfo.InvariantCulture));
                nodeTotal += count;
            }

            long edgeTotal = 0;
            foreach (var count in manifest.EdgeCounts.Values)
            {
                if (count > GraphSnapshot.MaxEdges - edgeTotal) throw new RefusedException("counts exceed the edge limit of " + GraphSnapshot.MaxEdges.ToString(CultureInfo.InvariantCulture));
                edgeTotal += count;
            }

            var hook = BeforeDataRead;
            if (hook != null) hook(probed.Number);

            if (allowSnapshot && SnapshotPath != null)
            {
                string? reason;
                var snap = GraphSnapshot.TryRead(SnapshotPath, probed.Number, manifest.CreatedUtc, out reason, ct);
                if (snap != null && snap.Nodes.Count == nodeTotal && snap.Edges.Count == edgeTotal)
                {
                    plan.Nodes = ToList(snap.Nodes);
                    plan.Edges = ToList(snap.Edges);
                    plan.BaseSeq = snap.LastDeltaSeq;
                    plan.FromSnapshot = true;
                    return;
                }
            }

            var nodes = new List<GraphNode>();
            var kinds = new List<string>(manifest.NodeCounts.Keys);
            kinds.Sort(StringComparer.Ordinal);
            foreach (var kind in kinds)
            {
                var expected = manifest.NodeCounts[kind];
                if (expected == 0) continue;
                var file = GraphBatchFormat.NodeFileName(kind);
                long seen = 0;
                try
                {
                    using (var reader = new BoundedLineReader(OpenRead(Path.Combine(probed.Dir, file))))
                    {
                        foreach (var node in GraphBatchReader.ReadNodes(reader))
                        {
                            if (!string.Equals(node.Kind, kind, StringComparison.Ordinal))
                                throw new GraphFormatException("node kind '" + node.Kind + "' does not belong in " + file);
                            if (++seen > expected) throw new RefusedException(CountMismatch(file, expected, "more than " + expected.ToString(CultureInfo.InvariantCulture)));
                            nodes.Add(node);
                            if ((seen & 1023) == 0) ct.ThrowIfCancellationRequested();
                        }
                    }
                }
                catch (GraphFormatException ex)
                {
                    throw new RefusedException(file + ": " + ex.Message);
                }

                if (seen < expected) throw new RefusedException(CountMismatch(file, expected, seen.ToString(CultureInfo.InvariantCulture)));
            }

            var edges = new List<GraphEdge>();
            var files = new List<string>(manifest.EdgeCounts.Keys);
            files.Sort(StringComparer.Ordinal);
            foreach (var file in files)
            {
                var expected = manifest.EdgeCounts[file];
                if (expected == 0) continue;
                string edgeKind, fromKind, toKind;
                if (!GraphBatchFormat.TryParseEdgeFileName(file, out edgeKind, out fromKind, out toKind))
                    throw new RefusedException(file + ": not an edge file name");
                long seen = 0;
                try
                {
                    using (var reader = new BoundedLineReader(OpenRead(Path.Combine(probed.Dir, file))))
                    {
                        foreach (var edge in GraphBatchReader.ReadEdges(reader, edgeKind))
                        {
                            if (++seen > expected) throw new RefusedException(CountMismatch(file, expected, "more than " + expected.ToString(CultureInfo.InvariantCulture)));
                            edges.Add(edge);
                            if ((seen & 1023) == 0) ct.ThrowIfCancellationRequested();
                        }
                    }
                }
                catch (GraphFormatException ex)
                {
                    throw new RefusedException(file + ": " + ex.Message);
                }

                if (seen < expected) throw new RefusedException(CountMismatch(file, expected, seen.ToString(CultureInfo.InvariantCulture)));
            }

            plan.Nodes = nodes;
            plan.Edges = edges;
            plan.BaseSeq = 0;
        }

        private static string CountMismatch(string file, long expected, string found)
        {
            return "count mismatch: " + file + " manifest " + expected.ToString(CultureInfo.InvariantCulture) + ", found " + found;
        }

        private static List<T> ToList<T>(IReadOnlyList<T> source)
        {
            var list = source as List<T>;
            return list ?? new List<T>(source);
        }

        // Deltas follow the loaded state one file at a time; a gap ends the list, an undecodable file ends it
        // with a pending error (earlier files are still applied). The read stops once the decoded total passes
        // a budget (file bytes or records) and another file waits: the current file is always finished, so a file
        // is never split, and the next call carries on in order.
        private void ReadDeltas(Plan plan, string dir, long lastSeq, CancellationToken ct)
        {
            long bytes = 0;
            long recordTotal = 0;
            for (var seq = lastSeq + 1; seq <= MaxDeltaSeq; seq++)
            {
                var name = GraphBatchFormat.DeltaFileName(seq);
                var path = Path.Combine(dir, name);
                if (!File.Exists(path)) break;
                var records = new List<GraphDeltaRecord>();
                try
                {
                    using (var stream = OpenRead(path))
                    {
                        bytes += stream.Length;
                        using (var reader = new BoundedLineReader(stream))
                        {
                            foreach (var rec in GraphBatchReader.ReadDeltas(reader))
                            {
                                records.Add(rec);
                                if ((records.Count & 1023) == 0) ct.ThrowIfCancellationRequested();
                            }
                        }
                    }
                }
                catch (GraphFormatException ex)
                {
                    plan.PendingError = name + ": " + ex.Message;
                    break;
                }

                plan.Deltas.Add(new DeltaFile(seq, records));
                recordTotal += records.Count;
                if ((bytes > DeltaByteBudget || recordTotal > DeltaRecordBudget)
                    && seq < MaxDeltaSeq
                    && File.Exists(Path.Combine(dir, GraphBatchFormat.DeltaFileName(seq + 1))))
                {
                    plan.MoreDeltasPending = true;
                    break;
                }
            }
        }

        private static FileStream OpenRead(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan);
        }
    }
}
