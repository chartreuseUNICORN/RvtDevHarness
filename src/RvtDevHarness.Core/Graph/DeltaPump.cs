using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace RvtDevHarness.Core.Graph
{
    // Turns the pending-change journal into delta files per pump (WP-KG.5b). KG.6 calls Pump from the
    // Revit OnIdle handler, so everything here runs on the UI thread inside a time budget and must never
    // throw, never start a transaction, never show a dialog and never call kernel.Dispatch (the pump is
    // already on the UI thread; a Dispatch from there would only answer "busy").
    //
    // One pump = drain at most MaxIdsPerPump ids, read the changed elements through IGraphSource in
    // sub-batches of ReadBatch, collect the records and write them with BatchWriter.WriteDelta. Any failure
    // (the source, the writer, anything) requeues the drained batch (newer events win, see
    // DeltaJournal.Requeue) and is recorded in LastError; after MaxConsecutiveFailures in a row the failing
    // document(s) are flagged for a full rebuild instead of being retried forever.
    //
    // Record order inside every delta file: replace-document, deletes, upserts, prune-children, replace-out-edges
    // (WP-KG.2d). Each written element gets one prune-children whose keep list is the connectors of THAT read, so a
    // connector that vanished from the model leaves the store. An edge whose target the same pump prunes is dropped
    // (counted in DroppedPrunedTargetEdges): the store refuses a dangling edge, and the loader stops applying deltas
    // after a refusal. A pump with more than GraphLimits.MaxDeltaRecords records is cut into consecutive files at
    // group boundaries. A group (an element, its connectors, and every group an edge links it to) is never split, so
    // a file never holds an edge toward a node that a later file creates. A single group above the cap is written
    // whole as an oversize file rather than cut.

    internal sealed class DeltaPump
    {
        public const int MaxIdsPerPump = 500;
        public const int ReadBatch = 100;
        public const int MaxConsecutiveFailures = 3;

        private readonly DeltaJournal _journal;
        private readonly BatchWriter _writer;
        private readonly Func<IGraphSource?> _source;
        private readonly Func<bool> _isBuildRunning;
        private readonly Func<long> _clockMs;
        private volatile string? _lastError;
        private int _failures; // UI thread only
        private volatile int _inFlight;
        private long _droppedForeignEdges; // Interlocked
        private long _droppedPrunedTargetEdges; // Interlocked

        /// <param name="clockMs">Test seam: a monotonic millisecond clock. Null = a Stopwatch started at construction.</param>
        public DeltaPump(DeltaJournal journal, BatchWriter writer, Func<IGraphSource?> source, Func<bool> isBuildRunning, Func<long>? clockMs = null)
        {
            if (journal is null) throw new ArgumentNullException(nameof(journal));
            if (writer is null) throw new ArgumentNullException(nameof(writer));
            if (source is null) throw new ArgumentNullException(nameof(source));
            if (isBuildRunning is null) throw new ArgumentNullException(nameof(isBuildRunning));
            _journal = journal;
            _writer = writer;
            _source = source;
            _isBuildRunning = isBuildRunning;
            if (clockMs is null)
            {
                var stopwatch = Stopwatch.StartNew();
                clockMs = () => stopwatch.ElapsedMilliseconds;
            }
            _clockMs = clockMs;
        }

        /// <summary>The message of the last failed pump; null after a pump that succeeded (or was skipped, which is not an error). Safe to read from any thread.</summary>
        public string? LastError
        {
            get { return _lastError; }
        }

        /// <summary>
        /// Pending ids the running pump has taken from the journal and not yet written to a file; 0 when no pump runs. Read it AFTER
        /// <see cref="DeltaJournal.PendingIdCount"/>: an id is then never missed, only sometimes counted in both. Safe from any thread.
        /// </summary>
        public int InFlightIds
        {
            get { return _inFlight; }
        }

        /// <summary>
        /// Edges the source wrote whose From key was not a node written in the same ReadElements call, summed
        /// over every successful pump. Such an edge is dropped (the pump only replaces the out-edges of the
        /// nodes it writes), so a non-zero value means the delta graph can diverge from the build graph.
        /// Safe to read from any thread.
        /// </summary>
        public long DroppedForeignEdges
        {
            get { return Interlocked.Read(ref _droppedForeignEdges); }
        }

        /// <summary>
        /// Edges the source wrote whose To key is a connector of an element written in the same pump but absent
        /// from that element's connector list, so this pump's prune-children removes it; summed over every
        /// successful pump. Such an edge is dropped before the file is written, because the store refuses an edge
        /// toward a pruned node and the loader then stops applying deltas for the generation. Safe to read from
        /// any thread.
        /// </summary>
        public long DroppedPrunedTargetEdges
        {
            get { return Interlocked.Read(ref _droppedPrunedTargetEdges); }
        }

        /// <summary>
        /// Drains the journal, reads, and writes the delta file(s). Returns the number of delta records written
        /// (0 = nothing to do, skipped, out of budget before anything could be written, or failed). More than
        /// GraphLimits.MaxDeltaRecords records are written as consecutive files; a failure after the first file
        /// requeues the whole batch and the retry rewrites it (every op is idempotent). Never throws. UI thread only.
        /// </summary>
        /// <param name="budgetMs">Stop starting new element reads once this many ms have elapsed since entry (deletes and replace markers need no read and are always written). At least one sub-batch is read per call when there are upserts, however small the budget; 0 (or less) reads nothing.</param>
        public int Pump(int budgetMs)
        {
            JournalBatch? batch = null;
            string? currentDoc = null;
            try
            {
                if (!_journal.Enabled || _journal.PendingIdCount == 0 || _isBuildRunning()) return 0;
                var source = _source();
                if (source is null) return 0;
                if (_writer.CurrentGeneration() < 0) return 0;

                var startMs = _clockMs();
                var readAny = false; // the first sub-batch of a pump is exempt from the budget check (progress guarantee)
                var dropped = 0;     // foreign-From edges seen in this pump; counted only once the pump succeeds
                _inFlight = _journal.PendingIdCount; // before the drain, so a status request never sees neither
                batch = _journal.Drain(MaxIdsPerPump);

                // The file order is fixed: replace-document, deletes, upserts, prune-children, replace-out-edges.
                var replaceRecords = new List<GraphDeltaRecord>();
                var deleteRecords = new List<GraphDeltaRecord>();
                var entries = new List<Entry>();
                var replacedDocs = new List<string>();
                var deletedIds = new List<KeyValuePair<string, List<long>>>();

                foreach (var doc in batch.Documents)
                {
                    currentDoc = doc.DocumentKey;
                    var forget = new List<long>();

                    if (doc.ReplaceDocument)
                    {
                        replaceRecords.Add(GraphDeltaRecord.ReplaceDocument(doc.DocumentKey));
                        replacedDocs.Add(doc.DocumentKey);
                    }

                    // Only the element key: the store cascades its connector nodes (key#*).
                    foreach (var del in doc.Deletes)
                    {
                        if (del.Value is null) continue; // uid never seen: nothing to delete
                        deleteRecords.Add(GraphDeltaRecord.DeleteNode(GraphKeys.NodeKey(doc.DocumentKey, del.Value)));
                        forget.Add(del.Key);
                    }

                    for (var start = 0; start < doc.Upserts.Count; start += ReadBatch)
                    {
                        // budgetMs <= 0 is the explicit off switch: read nothing. Otherwise at least ONE sub-batch is
                        // read per pump, so a Drain that alone spends the budget cannot starve the journal forever.
                        if (budgetMs <= 0 || (readAny && _clockMs() - startMs >= budgetMs))
                        {
                            // out of time: everything not yet read stays pending for the next pump
                            _journal.RecordModified(doc.DocumentKey, doc.Upserts.GetRange(start, doc.Upserts.Count - start));
                            break;
                        }
                        var slice = doc.Upserts.GetRange(start, Math.Min(ReadBatch, doc.Upserts.Count - start));
                        readAny = true;
                        dropped += ReadSlice(source, doc.DocumentKey, slice, entries, deleteRecords, forget);
                    }

                    if (forget.Count > 0) deletedIds.Add(new KeyValuePair<string, List<long>>(doc.DocumentKey, forget));
                    currentDoc = null;
                }

                // Every element's keep list is known only now, so the prune-target filter and the file split run
                // once over the whole pump.
                var prunedDrops = DropPrunedTargetEdges(entries);
                var chunks = BuildChunks(replaceRecords, deleteRecords, entries);

                var total = 0;
                foreach (var chunk in chunks)
                {
                    var records = chunk.ToRecords();
                    if (records.Count == 0) continue;
                    _writer.WriteDelta(records);
                    total += records.Count;
                }

                if (total > 0)
                {
                    foreach (var pair in deletedIds) _journal.ForgetIds(pair.Key, pair.Value);
                    // A collapsed document was replaced in the file; the consumer keeps its stale data until
                    // the next full build, so the document is also flagged for that rebuild.
                    foreach (var key in replacedDocs) _journal.MarkNeedsRebuild(key);
                }

                if (dropped > 0) Interlocked.Add(ref _droppedForeignEdges, dropped);
                if (prunedDrops > 0) Interlocked.Add(ref _droppedPrunedTargetEdges, prunedDrops);
                _lastError = null;
                _failures = 0;
                return total;
            }
            catch (Exception ex)
            {
                RecordFailure(ex, batch, currentDoc);
                return 0;
            }
            finally
            {
                _inFlight = 0;
            }
        }

        /// <summary>Reads one sub-batch into <paramref name="entries"/>; returns the number of edges dropped because their From key was not a node written in this call.</summary>
        private int ReadSlice(
            IGraphSource source,
            string documentKey,
            List<long> ids,
            List<Entry> entries,
            List<GraphDeltaRecord> deleteRecords,
            List<long> forget)
        {
            var collector = new CollectorSink(_journal);
            source.ReadElements(documentKey, ids, collector);

            var writtenKeys = new HashSet<string>(StringComparer.Ordinal);
            var elements = new Dictionary<string, Entry>(StringComparer.Ordinal);
            var first = entries.Count;
            foreach (var node in collector.Nodes)
            {
                writtenKeys.Add(node.Key);
                List<GraphEdge>? edges;
                if (!collector.EdgesByFrom.TryGetValue(node.Key, out edges)) edges = new List<GraphEdge>();
                var entry = new Entry(node, edges, entries.Count);
                entries.Add(entry);
                if (string.Equals(node.Kind, GraphNodeKinds.Element, StringComparison.Ordinal))
                {
                    entry.Keep = new List<string>();
                    elements[node.Key] = entry;
                }
            }

            // keep list = the connectors of this same read whose key is owner + "#" + more. The first owner also
            // takes the connector into its group, so the pair is never split across files.
            if (elements.Count > 0)
            {
                for (var n = first; n < entries.Count; n++)
                {
                    var connector = entries[n];
                    if (!string.Equals(connector.Node.Kind, GraphNodeKinds.Connector, StringComparison.Ordinal)) continue;
                    var key = connector.Node.Key;
                    var grouped = false;
                    for (var at = key.IndexOf(GraphKeys.ConnectorSeparator); at > 0 && at < key.Length - 1; at = key.IndexOf(GraphKeys.ConnectorSeparator, at + 1))
                    {
                        Entry? owner;
                        if (!elements.TryGetValue(key.Substring(0, at), out owner)) continue;
                        owner.Keep!.Add(key);
                        if (!grouped)
                        {
                            connector.Group = owner.Group;
                            grouped = true;
                        }
                    }
                }

                // More than MaxPruneKeep connectors is not realistic: skip the prune so the pump never throws;
                // the stale nodes stay until the next full build.
                foreach (var owner in elements.Values)
                {
                    if (owner.Keep!.Count > GraphLimits.MaxPruneKeep) owner.Keep = null;
                }
            }

            // A requested element that was not written back is gone; delete it if we ever knew its uid.
            foreach (var id in ids)
            {
                if (collector.WrittenRawIds.Contains(id)) continue;
                string uid;
                if (!_journal.TryGetUid(documentKey, id, out uid)) continue;
                deleteRecords.Add(GraphDeltaRecord.DeleteNode(GraphKeys.NodeKey(documentKey, uid)));
                forget.Add(id);
            }

            // Only the out-edges of written nodes are replaced; an edge from any other node has no record to go in.
            var dropped = 0;
            foreach (var pair in collector.EdgesByFrom)
            {
                if (!writtenKeys.Contains(pair.Key)) dropped += pair.Value.Count;
            }
            return dropped;
        }

        /// <summary>
        /// Removes, from every written node's out-edges, the edges whose To is a connector of an element written in
        /// this pump that the element's keep list does not contain (this pump's prune-children deletes it). Returns
        /// the number removed. A key nested deeper than owner#n is judged by its own membership in the keep list only.
        /// </summary>
        private static int DropPrunedTargetEdges(List<Entry> entries)
        {
            Dictionary<string, HashSet<string>>? keepByOwner = null;
            foreach (var entry in entries)
            {
                if (entry.Keep is null) continue;
                if (keepByOwner is null) keepByOwner = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                keepByOwner[entry.Node.Key] = new HashSet<string>(entry.Keep, StringComparer.Ordinal);
            }
            if (keepByOwner is null) return 0;

            var dropped = 0;
            foreach (var entry in entries)
            {
                List<GraphEdge>? kept = null;
                for (var i = 0; i < entry.Edges.Count; i++)
                {
                    var edge = entry.Edges[i];
                    if (IsPrunedTarget(edge.To, keepByOwner))
                    {
                        dropped++;
                        if (kept is null) kept = entry.Edges.GetRange(0, i);
                    }
                    else if (kept != null)
                    {
                        kept.Add(edge);
                    }
                }
                if (kept != null) entry.Edges = kept;
            }
            return dropped;
        }

        private static bool IsPrunedTarget(string? to, Dictionary<string, HashSet<string>> keepByOwner)
        {
            if (string.IsNullOrEmpty(to)) return false;
            var target = to!;
            for (var at = target.IndexOf(GraphKeys.ConnectorSeparator); at > 0 && at < target.Length - 1; at = target.IndexOf(GraphKeys.ConnectorSeparator, at + 1))
            {
                HashSet<string>? keep;
                if (keepByOwner.TryGetValue(target.Substring(0, at), out keep) && !keep.Contains(target)) return true;
            }
            return false;
        }

        /// <summary>
        /// Cuts the pump's records into files of at most GraphLimits.MaxDeltaRecords records without splitting a group.
        /// Replace-document and delete records come first (one record each, so they fit anywhere); then the groups in
        /// order of first appearance. A group is an element with its connectors, merged with every group an edge links
        /// it to (an edge in one file toward a node created in a later file would be refused by the store). One group
        /// above the cap gets a file of its own. Inside each file the records keep the pump's order.
        /// </summary>
        private static List<Chunk> BuildChunks(List<GraphDeltaRecord> replaceRecords, List<GraphDeltaRecord> deleteRecords, List<Entry> entries)
        {
            var chunks = new List<Chunk>();
            var current = new Chunk();
            chunks.Add(current);

            foreach (var rec in replaceRecords)
            {
                if (current.Count >= GraphLimits.MaxDeltaRecords) chunks.Add(current = new Chunk());
                current.Replace.Add(rec);
                current.Count++;
            }
            foreach (var rec in deleteRecords)
            {
                if (current.Count >= GraphLimits.MaxDeltaRecords) chunks.Add(current = new Chunk());
                current.Deletes.Add(rec);
                current.Count++;
            }
            if (entries.Count == 0) return chunks;

            // union-find over the group ids (a group id is the Seq of its owner entry)
            var parent = new int[entries.Count];
            for (var i = 0; i < parent.Length; i++) parent[i] = i;
            var byKey = new Dictionary<string, Entry>(StringComparer.Ordinal);
            foreach (var entry in entries) byKey[entry.Node.Key] = entry;
            foreach (var entry in entries)
            {
                foreach (var edge in entry.Edges)
                {
                    Entry? target;
                    if (string.IsNullOrEmpty(edge.To) || !byKey.TryGetValue(edge.To, out target)) continue;
                    var a = Find(parent, entry.Group);
                    var b = Find(parent, target.Group);
                    if (a == b) continue;
                    if (a < b) parent[b] = a; else parent[a] = b;
                }
            }

            var members = new Dictionary<int, List<Entry>>();
            var order = new List<int>();
            foreach (var entry in entries)
            {
                var root = Find(parent, entry.Group);
                List<Entry>? list;
                if (!members.TryGetValue(root, out list))
                {
                    list = new List<Entry>();
                    members[root] = list;
                    order.Add(root);
                }
                list.Add(entry);
            }

            foreach (var root in order)
            {
                var group = members[root];
                var size = 0;
                foreach (var entry in group) size += entry.RecordCount;
                if (current.Count > 0 && current.Count + size > GraphLimits.MaxDeltaRecords) chunks.Add(current = new Chunk());
                current.Entries.AddRange(group);
                current.Count += size;
            }
            return chunks;
        }

        private static int Find(int[] parent, int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }

        private void RecordFailure(Exception ex, JournalBatch? batch, string? failingDocument)
        {
            var message = ex.Message;
            _lastError = string.IsNullOrEmpty(message) ? ex.GetType().Name : message;

            try
            {
                if (batch != null) _journal.Requeue(batch);
            }
            catch (Exception) { }

            _failures++;
            if (_failures < MaxConsecutiveFailures) return;
            _failures = 0;
            try
            {
                if (batch == null) return;
                if (failingDocument != null)
                {
                    _journal.MarkNeedsRebuild(failingDocument);
                }
                else
                {
                    // the failure was not tied to one document (e.g. the file write): all of them
                    foreach (var doc in batch.Documents) _journal.MarkNeedsRebuild(doc.DocumentKey);
                }
            }
            catch (Exception) { }
        }

        /// <summary>One node written by a read, with its out-edges and (elements only) its connector keep list.</summary>
        private sealed class Entry
        {
            public Entry(GraphNode node, List<GraphEdge> edges, int seq)
            {
                Node = node;
                Edges = edges;
                Seq = seq;
                Group = seq;
            }

            public readonly GraphNode Node;
            public List<GraphEdge> Edges;
            public readonly int Seq;
            public int Group;

            /// <summary>Null for a non-element, and for an element whose prune was skipped (more than MaxPruneKeep connectors).</summary>
            public List<string>? Keep;

            /// <summary>Upsert + replace-out-edges, plus the prune-children of an element.</summary>
            public int RecordCount
            {
                get { return Keep is null ? 2 : 3; }
            }
        }

        /// <summary>The records of one delta file, in file order.</summary>
        private sealed class Chunk
        {
            public readonly List<GraphDeltaRecord> Replace = new List<GraphDeltaRecord>();
            public readonly List<GraphDeltaRecord> Deletes = new List<GraphDeltaRecord>();
            public readonly List<Entry> Entries = new List<Entry>();
            public int Count;

            public List<GraphDeltaRecord> ToRecords()
            {
                Entries.Sort((x, y) => x.Seq.CompareTo(y.Seq));
                var records = new List<GraphDeltaRecord>(Count);
                records.AddRange(Replace);
                records.AddRange(Deletes);
                foreach (var entry in Entries) records.Add(GraphDeltaRecord.UpsertNode(entry.Node));
                foreach (var entry in Entries)
                {
                    if (entry.Keep != null) records.Add(GraphDeltaRecord.PruneChildren(entry.Node.Key, entry.Keep));
                }
                foreach (var entry in Entries) records.Add(GraphDeltaRecord.ReplaceOutEdges(entry.Node.Key, entry.Edges));
                return records;
            }
        }

        /// <summary>Collects one ReadElements call: nodes in write order (the last write of a key wins), edges grouped by their From key, and the raw ids that were written.</summary>
        private sealed class CollectorSink : IGraphBatchSink
        {
            private readonly DeltaJournal _journal;
            private readonly Dictionary<string, int> _index = new Dictionary<string, int>(StringComparer.Ordinal);

            public CollectorSink(DeltaJournal journal)
            {
                _journal = journal;
            }

            public readonly List<GraphNode> Nodes = new List<GraphNode>();
            public readonly Dictionary<string, List<GraphEdge>> EdgesByFrom = new Dictionary<string, List<GraphEdge>>(StringComparer.Ordinal);
            public readonly HashSet<long> WrittenRawIds = new HashSet<long>();

            public void WriteNode(GraphNode node, long rawId)
            {
                if (node is null) throw new ArgumentNullException(nameof(node));
                int at;
                if (_index.TryGetValue(node.Key, out at))
                {
                    Nodes[at] = node;
                }
                else
                {
                    _index[node.Key] = Nodes.Count;
                    Nodes.Add(node);
                }
                if (rawId >= 0)
                {
                    _journal.SetUid(node.Document, rawId, node.Uid);
                    WrittenRawIds.Add(rawId);
                }
            }

            public void WriteEdge(GraphEdge edge, string fromKind, string toKind)
            {
                if (edge is null) throw new ArgumentNullException(nameof(edge));
                List<GraphEdge>? list;
                if (!EdgesByFrom.TryGetValue(edge.From, out list))
                {
                    list = new List<GraphEdge>();
                    EdgesByFrom[edge.From] = list;
                }
                list.Add(edge);
            }
        }
    }
}
