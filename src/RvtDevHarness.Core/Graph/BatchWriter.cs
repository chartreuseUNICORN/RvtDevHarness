using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace RvtDevHarness.Core.Graph
{
    // The file side of the model-graph extraction (WP-KG.5a): turns nodes and edges into a "gen-<n>"
    // generation directory (NDJSON data files first, manifest.json LAST so a reader never sees a torn
    // generation) and delta records into "delta-<seq>.ndjson" files. Revit-free: it consumes the plain record
    // types of GraphBatchFormat and performs only file I/O under ONE root directory that the caller hands in.
    // The root is a REQUIRED constructor argument; BatchWriter.ForProcess is the single place in Core that
    // names a user location (LocalApplicationData). No protocol op can reach either.
    //
    // Never overwrite a file: every destination name is fresh, so a plain File.Move(tmp, final) (which throws
    // IOException if the target exists) is correct on both net48 and net8 - no overwrite overload is used.

    /// <summary>Where extraction writes records; implemented by <see cref="GenerationWriter"/>.</summary>
    internal interface IGraphBatchSink
    {
        /// <summary>rawId is -1 when the node has no ElementId (document, connector). A link instance is a real element and passes its own ElementId.</summary>
        void WriteNode(GraphNode node, long rawId);

        /// <summary>The kinds of the two end nodes pick the edges.&lt;edge&gt;.&lt;from&gt;.&lt;to&gt;.ndjson file.</summary>
        void WriteEdge(GraphEdge edge, string fromKind, string toKind);
    }

    internal sealed class BatchWriter
    {
        public const int KeepGenerations = 2;

        private const string ManifestTempName = GraphBatchFormat.ManifestFileName + ".tmp";
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false, true);

        private readonly object _sync = new object();        // guards _open
        private readonly object _deltaSync = new object();   // serialises WriteDelta and the manifest publish
        private GenerationWriter? _open;
        private long _lastDeltaSeq;                          // guarded by _deltaSync
        private bool _deltaSeqKnown;                         // guarded by _deltaSync; false = not yet written or scanned
        private volatile string? _lastPruneError;

        /// <param name="root">An absolute directory. Nothing is created or read until a method is called.</param>
        public BatchWriter(string root)
        {
            if (string.IsNullOrEmpty(root)) throw new ArgumentException("root must not be empty", nameof(root));
            if (!Path.IsPathRooted(root)) throw new ArgumentException("root must be an absolute path", nameof(root));
            Root = root;
        }

        /// <summary>The production root: <c>%LOCALAPPDATA%\RvtDevHarness\graph\&lt;pid&gt;</c>. The ONLY place that names a user location.</summary>
        public static BatchWriter ForProcess(int pid)
        {
            if (pid <= 0) throw new ArgumentOutOfRangeException(nameof(pid));
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return new BatchWriter(Path.Combine(local, "RvtDevHarness", "graph", pid.ToString(CultureInfo.InvariantCulture)));
        }

        public string Root { get; }

        /// <summary>Test seam: called with Root inside Prune's lock, after the open writer was read and before Root is enumerated.</summary>
        internal Action<string>? BeforePruneEnumerate { get; set; }

        /// <summary>Last swallowed error of a prune after a publish; null when the last prune was clean.</summary>
        public string? LastPruneError
        {
            get { return _lastPruneError; }
        }

        /// <summary>
        /// The seq of the last delta written since the current generation was published; 0 = none. An instance
        /// that has written nothing yet (e.g. after reload-core) reads the highest delta-*.ndjson of the current
        /// generation from disk on first use (audit F3).
        /// </summary>
        public long LastDeltaSeq
        {
            get
            {
                lock (_deltaSync)
                {
                    if (!_deltaSeqKnown)
                    {
                        long found = 0;
                        try
                        {
                            var generation = CurrentGeneration();
                            if (generation >= 0)
                            {
                                var dir = Path.Combine(Root, GraphBatchFormat.GenerationDirName(generation));
                                foreach (var file in Directory.GetFiles(dir, "delta-*.ndjson"))
                                {
                                    long s;
                                    if (GraphBatchFormat.TryParseDeltaFileName(Path.GetFileName(file), out s) && s > found) found = s;
                                }
                                _lastDeltaSeq = found;
                                _deltaSeqKnown = true;
                            }
                        }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                    return _lastDeltaSeq;
                }
            }
        }

        /// <summary>
        /// Creates Root and the next "gen-&lt;n&gt;" directory; n = (highest numeric gen-* name, complete or not) + 1.
        /// At most one writer is open at a time.
        /// </summary>
        public GenerationWriter BeginGeneration()
        {
            lock (_sync)
            {
                if (_open != null) throw new InvalidOperationException("a generation writer is already open");
                Directory.CreateDirectory(Root);
                long max = 0;
                foreach (var dir in Directory.GetDirectories(Root))
                {
                    long n;
                    if (GraphBatchFormat.TryParseGenerationDirName(Path.GetFileName(dir), out n) && n > max) max = n;
                }
                var generation = max + 1;
                var path = Path.Combine(Root, GraphBatchFormat.GenerationDirName(generation));
                Directory.CreateDirectory(path);
                var writer = new GenerationWriter(this, generation, path);
                _open = writer;
                return writer;
            }
        }

        /// <summary>The highest "gen-*" directory that contains manifest.json, or -1.</summary>
        public long CurrentGeneration()
        {
            try
            {
                if (!Directory.Exists(Root)) return -1;
                long best = -1;
                foreach (var dir in Directory.GetDirectories(Root))
                {
                    long n;
                    if (!GraphBatchFormat.TryParseGenerationDirName(Path.GetFileName(dir), out n)) continue;
                    if (n > best && File.Exists(Path.Combine(dir, GraphBatchFormat.ManifestFileName))) best = n;
                }
                return best;
            }
            catch (DirectoryNotFoundException)
            {
                return -1;
            }
        }

        /// <summary>
        /// Writes one delta file into the current generation and returns its seq (max existing + 1, first = 1).
        /// The file appears under its final name only once complete (temp file, then rename).
        /// </summary>
        public long WriteDelta(IReadOnlyList<GraphDeltaRecord> records)
        {
            if (records is null) throw new ArgumentNullException(nameof(records));
            if (records.Count == 0) throw new InvalidOperationException("a delta needs at least one record");
            lock (_deltaSync)
            {
                var generation = CurrentGeneration();
                if (generation < 0) throw new InvalidOperationException("no complete generation to write a delta into");
                var dir = Path.Combine(Root, GraphBatchFormat.GenerationDirName(generation));

                long max = 0;
                foreach (var file in Directory.GetFiles(dir, "delta-*.ndjson"))
                {
                    long s;
                    if (GraphBatchFormat.TryParseDeltaFileName(Path.GetFileName(file), out s) && s > max) max = s;
                }
                var seq = max + 1;
                var finalPath = Path.Combine(dir, GraphBatchFormat.DeltaFileName(seq));
                var tempPath = finalPath + ".tmp";

                // Encode everything first: an encode failure must leave no file behind.
                var sb = new StringBuilder();
                foreach (var rec in records)
                {
                    sb.Append(ReplaceLoneSurrogates(GraphBatchFormat.EncodeDelta(rec))).Append('\n');
                }

                try
                {
                    File.WriteAllText(tempPath, sb.ToString(), Utf8NoBom);
                    File.Move(tempPath, finalPath);
                }
                catch (Exception)
                {
                    TryDelete(tempPath);
                    throw;
                }
                _lastDeltaSeq = seq;
                _deltaSeqKnown = true;
                return seq;
            }
        }

        /// <summary>
        /// Keeps the <see cref="KeepGenerations"/> highest-numbered generations that have a manifest and deletes
        /// every other gen-* directory (never the open writer's); anything else under Root is left alone. Errors
        /// are swallowed into <see cref="LastPruneError"/>.
        /// </summary>
        internal void Prune()
        {
            try
            {
                // Held for the whole enumerate-and-delete (audit F4): a concurrent BeginGeneration (which takes
                // _sync) can no longer create a fresh dir that this prune then enumerates as stale. Lock order
                // is GenerationWriter._lock -> _deltaSync -> _sync; nothing is acquired while _sync is held here.
                lock (_sync)
                {
                    var protectedGeneration = _open != null ? _open.Generation : -1;

                    var hook = BeforePruneEnumerate;
                    if (hook != null) hook(Root);

                    var withManifest = new List<long>();
                    var all = new Dictionary<long, string>();
                    if (!Directory.Exists(Root))
                    {
                        _lastPruneError = null;
                        return;
                    }
                    foreach (var dir in Directory.GetDirectories(Root))
                    {
                        long n;
                        if (!GraphBatchFormat.TryParseGenerationDirName(Path.GetFileName(dir), out n)) continue;
                        all[n] = dir;
                        if (File.Exists(Path.Combine(dir, GraphBatchFormat.ManifestFileName))) withManifest.Add(n);
                    }
                    withManifest.Sort();
                    withManifest.Reverse();

                    var keep = new HashSet<long>();
                    for (var i = 0; i < withManifest.Count && i < KeepGenerations; i++) keep.Add(withManifest[i]);

                    string? error = null;
                    foreach (var pair in all)
                    {
                        if (keep.Contains(pair.Key) || pair.Key == protectedGeneration) continue;
                        try
                        {
                            // Audit F1: the manifest goes FIRST. A reader that holds it open WITHOUT FileShare.Delete
                            // makes this fail, and the directory is then skipped whole (retried next prune), so such a
                            // reader can see a generation complete or manifest-less, never a manifest without its data
                            // files. GraphLoader opens with FileShare.ReadWrite|Delete, so it does NOT block this
                            // delete; for the graph loader the guard is its own prune-race retry, not this safeguard.
                            var manifest = Path.Combine(pair.Value, GraphBatchFormat.ManifestFileName);
                            if (File.Exists(manifest))
                            {
                                try
                                {
                                    File.Delete(manifest);
                                }
                                catch (IOException ex)
                                {
                                    error = ex.Message;
                                    continue;
                                }
                                catch (UnauthorizedAccessException ex)
                                {
                                    error = ex.Message;
                                    continue;
                                }
                            }
                            Directory.Delete(pair.Value, true);
                        }
                        catch (Exception ex)
                        {
                            error = ex.Message;
                        }
                    }
                    _lastPruneError = error;
                }
            }
            catch (Exception ex)
            {
                _lastPruneError = ex.Message;
            }
        }

        // ---- callbacks from GenerationWriter ------------------------------------------------------------

        /// <summary>Runs the manifest rename under the delta lock and resets the delta seq with it, atomically with WriteDelta.</summary>
        internal void Publish(Action moveManifest)
        {
            lock (_deltaSync)
            {
                moveManifest();
                _lastDeltaSeq = 0;
                _deltaSeqKnown = true;
            }
        }

        internal void WriterFinished(GenerationWriter writer)
        {
            lock (_sync)
            {
                if (ReferenceEquals(_open, writer)) _open = null;
            }
        }

        internal static string ManifestTempFileName
        {
            get { return ManifestTempName; }
        }

        internal static UTF8Encoding Utf8
        {
            get { return Utf8NoBom; }
        }

        internal static void TryDelete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>
        /// Audit note F8: a lone UTF-16 surrogate cannot be represented in UTF-8, and the default encoder would
        /// swap it for U+FFFD without anyone noticing. This does the same swap EXPLICITLY, on every encoded
        /// line, so the written files are always valid UTF-8 and the strict encoder used for the write never
        /// throws on the data. Valid surrogate pairs are kept. Returns the same instance when there is nothing to do.
        /// </summary>
        internal static string ReplaceLoneSurrogates(string s)
        {
            if (s is null) throw new ArgumentNullException(nameof(s));
            StringBuilder? sb = null;
            for (var i = 0; i < s.Length; i++)
            {
                var c = s[i];
                var lone = false;
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                    {
                        if (sb != null) sb.Append(c).Append(s[i + 1]);
                        i++;
                        continue;
                    }
                    lone = true;
                }
                else if (char.IsLowSurrogate(c))
                {
                    lone = true;
                }

                if (lone)
                {
                    if (sb == null)
                    {
                        sb = new StringBuilder(s.Length);
                        sb.Append(s, 0, i);
                    }
                    sb.Append('�');
                }
                else if (sb != null)
                {
                    sb.Append(c);
                }
            }
            return sb == null ? s : sb.ToString();
        }
    }

    /// <summary>
    /// One generation being written. All state is under one private lock; after <see cref="Complete"/> (even a
    /// failed one) or <see cref="Abort"/> every Write* throws <see cref="InvalidOperationException"/>, so a
    /// timed-out UI work item that runs late can never write into a finished or deleted generation.
    /// </summary>
    internal sealed class GenerationWriter : IGraphBatchSink, IDisposable
    {
        private readonly BatchWriter _owner;
        private readonly string _dir;
        private readonly object _lock = new object();
        private readonly Dictionary<string, StreamWriter> _writers = new Dictionary<string, StreamWriter>(StringComparer.Ordinal);
        private readonly Dictionary<string, long> _nodeCounts = new Dictionary<string, long>(StringComparer.Ordinal);   // key = node kind
        private readonly Dictionary<string, long> _edgeCounts = new Dictionary<string, long>(StringComparer.Ordinal);   // key = edge file name
        private bool _closed;
        private bool _published;
        private bool _aborted;
        private long _nodes;
        private long _edges;

        internal GenerationWriter(BatchWriter owner, long generation, string directory)
        {
            _owner = owner;
            Generation = generation;
            _dir = directory;
        }

        public long Generation { get; }

        public long NodesWritten
        {
            get { return Interlocked.Read(ref _nodes); }
        }

        public long EdgesWritten
        {
            get { return Interlocked.Read(ref _edges); }
        }

        /// <summary>Test seam: called with the generation directory just before the manifest is published.</summary>
        internal Action<string>? BeforePublish { get; set; }

        public void WriteNode(GraphNode node, long rawId)
        {
            if (node is null) throw new ArgumentNullException(nameof(node));
            lock (_lock)
            {
                ThrowIfClosed();
                // Encode and name the file BEFORE any byte is written (KG.5a-fix2, audit N1): a validation or
                // encode failure here throws and leaves the writer usable.
                var line = BatchWriter.ReplaceLoneSurrogates(GraphBatchFormat.EncodeNode(node));
                var file = GraphBatchFormat.NodeFileName(node.Kind);
                try
                {
                    Append(file, line);
                    Increment(_nodeCounts, node.Kind);
                    Interlocked.Increment(ref _nodes);
                }
                catch (Exception)
                {
                    _closed = true; // poisoned (audit F8): once I/O has started a partly written line must never be followed by more
                    throw;
                }
            }
        }

        public void WriteEdge(GraphEdge edge, string fromKind, string toKind)
        {
            if (edge is null) throw new ArgumentNullException(nameof(edge));
            lock (_lock)
            {
                ThrowIfClosed();
                // Encode and name the file BEFORE any byte is written (KG.5a-fix2, audit N1), as in WriteNode.
                var line = BatchWriter.ReplaceLoneSurrogates(GraphBatchFormat.EncodeEdge(edge));
                var file = GraphBatchFormat.EdgeFileName(edge.Kind, fromKind, toKind);
                try
                {
                    Append(file, line);
                    Increment(_edgeCounts, file);
                    Interlocked.Increment(ref _edges);
                }
                catch (Exception)
                {
                    _closed = true; // poisoned (audit F8): once I/O has started
                    throw;
                }
            }
        }

        /// <summary>
        /// Closes the data files, then publishes manifest.json as the very last file, then prunes old
        /// generations. A failure leaves no manifest.json; the caller then calls <see cref="Abort"/>.
        /// </summary>
        public void Complete(IReadOnlyList<GraphDocumentInfo> documents, DateTime utcNow)
        {
            if (documents is null) throw new ArgumentNullException(nameof(documents));
            var createdUtc = GraphManifest.FormatCreatedUtc(utcNow); // argument errors before anything is closed
            lock (_lock)
            {
                ThrowIfClosed();
                _closed = true; // from here on nothing more can be written, even if publishing fails

                CloseWriters();
                foreach (var kind in _nodeCounts.Keys) RequireFile(GraphBatchFormat.NodeFileName(kind));
                foreach (var file in _edgeCounts.Keys) RequireFile(file);

                var hook = BeforePublish;
                if (hook != null) hook(_dir);

                var manifest = new GraphManifest
                {
                    Generation = Generation,
                    CreatedUtc = createdUtc,
                    Documents = new List<GraphDocumentInfo>(documents),
                    NodeCounts = new Dictionary<string, long>(_nodeCounts),
                    EdgeCounts = new Dictionary<string, long>(_edgeCounts),
                };
                var tempPath = Path.Combine(_dir, BatchWriter.ManifestTempFileName);
                var finalPath = Path.Combine(_dir, GraphBatchFormat.ManifestFileName);
                try
                {
                    File.WriteAllText(tempPath, GraphBatchFormat.EncodeManifest(manifest) + "\n", BatchWriter.Utf8);
                    _owner.Publish(() => File.Move(tempPath, finalPath));
                }
                catch (Exception)
                {
                    BatchWriter.TryDelete(tempPath);
                    throw;
                }
                _published = true;
                _owner.WriterFinished(this);
            }
            _owner.Prune();
        }

        /// <summary>Closes the writers and deletes the generation directory (IO errors swallowed). Idempotent; a no-op after a successful Complete.</summary>
        public void Abort()
        {
            lock (_lock)
            {
                if (_published || _aborted) return;
                _aborted = true;
                _closed = true;
                try
                {
                    CloseWriters();
                }
                catch (Exception) { }
                try
                {
                    Directory.Delete(_dir, true);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                _owner.WriterFinished(this);
            }
        }

        /// <summary>Aborts unless the generation was published.</summary>
        public void Dispose()
        {
            Abort();
        }

        // ---- internals (callers hold _lock) -------------------------------------------------------------

        private void ThrowIfClosed()
        {
            if (_closed) throw new InvalidOperationException("the generation writer is closed (completed or aborted)");
        }

        private void Append(string fileName, string line)
        {
            StreamWriter? writer;
            if (!_writers.TryGetValue(fileName, out writer))
            {
                var stream = new FileStream(Path.Combine(_dir, fileName), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                writer = new StreamWriter(stream, BatchWriter.Utf8);
                _writers[fileName] = writer;
            }
            writer.Write(line);
            writer.Write('\n');
        }

        private static void Increment(Dictionary<string, long> counts, string key)
        {
            long current;
            counts.TryGetValue(key, out current);
            counts[key] = current + 1;
        }

        private void CloseWriters()
        {
            Exception? first = null;
            foreach (var writer in _writers.Values)
            {
                try
                {
                    writer.Flush();
                    writer.Dispose();
                }
                catch (Exception ex)
                {
                    if (first == null) first = ex;
                }
            }
            _writers.Clear();
            if (first != null) throw first;
        }

        private void RequireFile(string fileName)
        {
            var path = Path.Combine(_dir, fileName);
            if (!File.Exists(path)) throw new IOException("expected generation file is missing: " + path);
        }
    }
}
