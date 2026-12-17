using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace RvtDevHarness.Core.Graph
{
    // Turns the pending-change journal into ONE delta file per pump (WP-KG.5b). KG.6 calls Pump from the
    // Revit OnIdle handler, so everything here runs on the UI thread inside a time budget and must never
    // throw, never start a transaction, never show a dialog and never call kernel.Dispatch (the pump is
    // already on the UI thread; a Dispatch from there would only answer "busy").
    //
    // One pump = drain at most MaxIdsPerPump ids, read the changed elements through IGraphSource in
    // sub-batches of ReadBatch, collect the records and write them with BatchWriter.WriteDelta. Any failure
    // (the source, the writer, anything) requeues the drained batch (newer events win, see
    // DeltaJournal.Requeue) and is recorded in LastError; after MaxConsecutiveFailures in a row the failing
    // document(s) are flagged for a full rebuild instead of being retried forever.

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
        private long _droppedForeignEdges; // Interlocked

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
        /// Drains the journal, reads, and writes one delta file. Returns the number of delta records written
        /// (0 = nothing to do, skipped, out of budget before anything could be written, or failed). Never
        /// throws. UI thread only.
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
                batch = _journal.Drain(MaxIdsPerPump);

                // The file order is fixed: replace-document, deletes, upserts, replace-out-edges.
                var replaceRecords = new List<GraphDeltaRecord>();
                var deleteRecords = new List<GraphDeltaRecord>();
                var upsertRecords = new List<GraphDeltaRecord>();
                var edgeRecords = new List<GraphDeltaRecord>();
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
                        dropped += ReadSlice(source, doc.DocumentKey, slice, upsertRecords, edgeRecords, deleteRecords, forget);
                    }

                    if (forget.Count > 0) deletedIds.Add(new KeyValuePair<string, List<long>>(doc.DocumentKey, forget));
                    currentDoc = null;
                }

                var records = new List<GraphDeltaRecord>(replaceRecords.Count + deleteRecords.Count + upsertRecords.Count + edgeRecords.Count);
                records.AddRange(replaceRecords);
                records.AddRange(deleteRecords);
                records.AddRange(upsertRecords);
                records.AddRange(edgeRecords);

                if (records.Count > 0)
                {
                    _writer.WriteDelta(records);
                    foreach (var pair in deletedIds) _journal.ForgetIds(pair.Key, pair.Value);
                    // A collapsed document was replaced in the file; the consumer keeps its stale data until
                    // the next full build, so the document is also flagged for that rebuild.
                    foreach (var key in replacedDocs) _journal.MarkNeedsRebuild(key);
                }

                if (dropped > 0) Interlocked.Add(ref _droppedForeignEdges, dropped);
                _lastError = null;
                _failures = 0;
                return records.Count;
            }
            catch (Exception ex)
            {
                RecordFailure(ex, batch, currentDoc);
                return 0;
            }
        }

        /// <summary>Reads one sub-batch; returns the number of edges dropped because their From key was not a node written in this call.</summary>
        private int ReadSlice(
            IGraphSource source,
            string documentKey,
            List<long> ids,
            List<GraphDeltaRecord> upsertRecords,
            List<GraphDeltaRecord> edgeRecords,
            List<GraphDeltaRecord> deleteRecords,
            List<long> forget)
        {
            var collector = new CollectorSink(_journal);
            source.ReadElements(documentKey, ids, collector);

            var writtenKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in collector.Nodes)
            {
                writtenKeys.Add(node.Key);
                upsertRecords.Add(GraphDeltaRecord.UpsertNode(node));
                List<GraphEdge>? edges;
                if (!collector.EdgesByFrom.TryGetValue(node.Key, out edges)) edges = new List<GraphEdge>();
                edgeRecords.Add(GraphDeltaRecord.ReplaceOutEdges(node.Key, edges));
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
