using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using RvtDevHarness.Core.Graph;
using RvtDevHarness.Graph;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// A scriptable <see cref="IGraphSource"/> for the Revit-free tests (WP-KG.5b; WP-KG.5c reuses it). By
    /// default <see cref="ReadElements"/> writes one "element" node per requested id (uid "u&lt;id&gt;", raw
    /// id = id, key "&lt;doc&gt;|u&lt;id&gt;") plus <see cref="EdgesPerNode"/> in-model edges per node, except
    /// for ids in <see cref="Missing"/> which are simply not written (the element no longer exists).
    /// Attach/Detach calls are recorded.
    /// </summary>
    internal sealed class FakeGraphSource : IGraphSource
    {
        public int AttachCount;
        public int DetachCount;
        public object? Attached;
        public int DocumentsCalls;
        public int ExtractCalls;
        public int ReadCalls;
        public readonly List<KeyValuePair<string, long[]>> ReadBatches = new List<KeyValuePair<string, long[]>>();
        public readonly HashSet<long> Missing = new HashSet<long>();
        public int EdgesPerNode;
        public int SleepPerReadMs;
        public Exception? ThrowOnRead;
        public Action<string, IReadOnlyCollection<long>, IGraphBatchSink>? OnRead;
        public Func<ExtractionCursor, IGraphBatchSink, int, int>? OnExtractChunk;
        public IReadOnlyList<GraphDocumentInfo> DocumentList = new[] { new GraphDocumentInfo("host", "Host.rvt", false) };

        public int TotalCalls
        {
            get { return DocumentsCalls + ExtractCalls + ReadCalls; }
        }

        public void Attach(object uiApplication)
        {
            AttachCount++;
            Attached = uiApplication;
        }

        public void Detach()
        {
            DetachCount++;
            Attached = null;
        }

        public IReadOnlyList<GraphDocumentInfo> Documents()
        {
            DocumentsCalls++;
            return DocumentList;
        }

        public int ExtractChunk(ExtractionCursor cursor, IGraphBatchSink sink, int budgetMs)
        {
            ExtractCalls++;
            if (OnExtractChunk != null) return OnExtractChunk(cursor, sink, budgetMs);
            cursor.AdvancePhase();
            return 0;
        }

        public void ReadElements(string documentKey, IReadOnlyCollection<long> elementIds, IGraphBatchSink sink)
        {
            ReadCalls++;
            ReadBatches.Add(new KeyValuePair<string, long[]>(documentKey, elementIds.ToArray()));
            if (SleepPerReadMs > 0) Thread.Sleep(SleepPerReadMs);
            if (ThrowOnRead != null) throw ThrowOnRead;
            if (OnRead != null)
            {
                OnRead(documentKey, elementIds, sink);
                return;
            }
            foreach (var id in elementIds)
            {
                if (Missing.Contains(id)) continue;
                var node = MakeNode(documentKey, id);
                sink.WriteNode(node, id);
                for (var i = 0; i < EdgesPerNode; i++)
                {
                    sink.WriteEdge(new GraphEdge(GraphEdgeKinds.InModel, node.Key, GraphKeys.NodeKey(documentKey, GraphKeys.DocumentUid)), GraphNodeKinds.Element, GraphNodeKinds.Document);
                }
            }
        }

        public static GraphNode MakeNode(string documentKey, long id)
        {
            var uid = "u" + id;
            return new GraphNode { Key = GraphKeys.NodeKey(documentKey, uid), Kind = GraphNodeKinds.Element, Document = documentKey, Uid = uid, Name = "n" + id };
        }
    }

    /// <summary>
    /// WP-KG.5b: <see cref="ExtractionCursor"/> and <see cref="DeltaPump"/>. The pump drains the
    /// <see cref="DeltaJournal"/>, reads the changed elements through a (fake) <see cref="IGraphSource"/> and
    /// writes ONE delta file per pump through the real <see cref="BatchWriter"/> under a temp root (never
    /// the real %LOCALAPPDATA% root). What these pin down: the record order in the file, deletes taken from
    /// the uid map (the element key only), a missing element becoming a delete, the time budget requeueing
    /// what was not read, and that no failure ever escapes onto the UI thread.
    /// </summary>
    [TestFixture]
    public class DeltaPumpTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 17, 10, 30, 0, DateTimeKind.Utc);
        private static readonly IReadOnlyList<GraphDocumentInfo> HostDocs = new[] { new GraphDocumentInfo("host", "Host.rvt", false) };

        private string _root = "";
        private BatchWriter _writer = null!;
        private DeltaJournal _journal = null!;
        private FakeGraphSource _source = null!;
        private bool _buildRunning;
        private bool _sourceAvailable;
        private DeltaPump _pump = null!;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "rvtharness-kg5b-" + Guid.NewGuid().ToString("N"));
            _writer = new BatchWriter(_root);
            _journal = new DeltaJournal { Enabled = true };
            _source = new FakeGraphSource();
            _buildRunning = false;
            _sourceAvailable = true;
            _pump = new DeltaPump(_journal, _writer, () => _sourceAvailable ? _source : null, () => _buildRunning);
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                if (Directory.Exists(_root)) Directory.Delete(_root, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private void PublishGeneration()
        {
            using (var g = _writer.BeginGeneration())
            {
                g.WriteNode(FakeGraphSource.MakeNode("host", 1), 1);
                g.Complete(HostDocs, Now);
            }
        }

        private string[] DeltaFiles()
        {
            var gen = _writer.CurrentGeneration();
            if (gen < 0) return new string[0];
            var dir = Path.Combine(_root, GraphBatchFormat.GenerationDirName(gen));
            return Directory.GetFiles(dir, "delta-*").Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray()!;
        }

        private List<GraphDeltaRecord> ReadDelta(long seq)
        {
            var gen = _writer.CurrentGeneration();
            var path = Path.Combine(_root, GraphBatchFormat.GenerationDirName(gen), GraphBatchFormat.DeltaFileName(seq));
            using (var r = new StreamReader(path))
            {
                return GraphBatchReader.ReadDeltas(r).ToList();
            }
        }

        // ---- ExtractionCursor ----------------------------------------------------------------------

        [Test]
        public void Cursor_PhaseOrder_AndDone()
        {
            var docs = new[] { new GraphDocumentInfo("host", "Host.rvt", false), new GraphDocumentInfo("link1", "Link.rvt", true) };
            var cursor = new ExtractionCursor(docs);
            var expected = new[]
            {
                ExtractionPhase.Document, ExtractionPhase.Levels, ExtractionPhase.Spaces, ExtractionPhase.Systems,
                ExtractionPhase.Types, ExtractionPhase.Elements, ExtractionPhase.Connectors, ExtractionPhase.Links,
            };

            foreach (var doc in docs)
            {
                foreach (var phase in expected)
                {
                    Assert.That(cursor.Done, Is.False);
                    Assert.That(cursor.CurrentDocumentKey, Is.EqualTo(doc.Key));
                    Assert.That(cursor.Documents[cursor.DocumentIndex].Key, Is.EqualTo(doc.Key));
                    Assert.That(cursor.Phase, Is.EqualTo(phase));
                    Assert.That(cursor.Position, Is.EqualTo(0));
                    cursor.Position = 42;
                    Assert.That(cursor.Describe(), Is.EqualTo(doc.Key + "/" + phase + "/42"));
                    cursor.AdvancePhase();
                }
            }

            Assert.That(cursor.Done, Is.True);
            Assert.That(cursor.Phase, Is.EqualTo(ExtractionPhase.Done));
            Assert.That(cursor.CurrentDocumentKey, Is.Null);
            Assert.That(cursor.Describe(), Is.EqualTo("done"));
            Assert.That(cursor.Position, Is.EqualTo(0));

            cursor.AdvancePhase(); // a no-op once done
            Assert.That(cursor.Done, Is.True);
            Assert.That(cursor.DocumentIndex, Is.EqualTo(2));
        }

        [Test]
        public void Cursor_EmptyDocumentList_IsDoneAtOnce()
        {
            var cursor = new ExtractionCursor(new GraphDocumentInfo[0]);
            Assert.That(cursor.Done, Is.True);
            Assert.That(cursor.Phase, Is.EqualTo(ExtractionPhase.Done));
            Assert.That(cursor.CurrentDocumentKey, Is.Null);
            Assert.That(cursor.Describe(), Is.EqualTo("done"));
        }

        [Test]
        public void Cursor_NullDocuments_Throws()
        {
            Assert.Throws<ArgumentNullException>(() => new ExtractionCursor(null!));
        }

        [Test]
        public void Cursor_AdvancePhase_ResetsPosition_AndDocumentsAreACopy()
        {
            var list = new List<GraphDocumentInfo> { new GraphDocumentInfo("host", "Host.rvt", false) };
            var cursor = new ExtractionCursor(list);
            list.Clear(); // the caller's list must not change the cursor
            Assert.That(cursor.Documents.Count, Is.EqualTo(1));
            cursor.Position = 99;
            cursor.AdvancePhase();
            Assert.That(cursor.Position, Is.EqualTo(0));
            Assert.That(cursor.Phase, Is.EqualTo(ExtractionPhase.Levels));
        }

        // ---- DeltaPump: skips -----------------------------------------------------------------------

        [Test]
        public void Pump_SkipsWhen_Disabled_Empty_BuildRunning_NoSource_NoGeneration()
        {
            // no generation yet: nothing may be read or written, and no directory is created
            _journal.RecordModified("host", new long[] { 1, 2 });
            Assert.That(_pump.Pump(1000), Is.EqualTo(0), "no generation");
            Assert.That(_source.TotalCalls, Is.EqualTo(0));
            Assert.That(Directory.Exists(_root), Is.False);
            Assert.That(_journal.PendingIdCount, Is.EqualTo(2), "a skipped pump drains nothing");

            PublishGeneration();

            _buildRunning = true;
            Assert.That(_pump.Pump(1000), Is.EqualTo(0), "build running");
            _buildRunning = false;

            _sourceAvailable = false;
            Assert.That(_pump.Pump(1000), Is.EqualTo(0), "no source");
            _sourceAvailable = true;

            _journal.Enabled = false;
            Assert.That(_pump.Pump(1000), Is.EqualTo(0), "disabled");
            _journal.Enabled = true;

            Assert.That(_source.TotalCalls, Is.EqualTo(0));
            Assert.That(DeltaFiles(), Is.Empty);
            Assert.That(_journal.PendingIdCount, Is.EqualTo(2), "a skipped pump drains nothing");

            var empty = new DeltaPump(new DeltaJournal { Enabled = true }, _writer, () => _source, () => false);
            Assert.That(empty.Pump(1000), Is.EqualTo(0), "empty journal");
            Assert.That(_source.TotalCalls, Is.EqualTo(0));
            Assert.That(DeltaFiles(), Is.Empty);
            Assert.That(_pump.LastError, Is.Null, "a skip is not an error");
        }

        // ---- DeltaPump: records ---------------------------------------------------------------------

        [Test]
        public void InFlightIds_CountsWhatThePumpHoldsUntilItIsWritten()
        {
            PublishGeneration();
            _journal.RecordModified("host", new long[] { 11, 12 });
            var during = -1;
            var pending = -1;
            _source.OnRead = (_, __, ___) =>
            {
                pending = _journal.PendingIdCount;
                during = _pump.InFlightIds;
            };

            _pump.Pump(1000);

            Assert.That(pending, Is.Zero, "the journal alone would say that nothing is waiting");
            Assert.That(during, Is.EqualTo(2));
            Assert.That(_pump.InFlightIds, Is.Zero);
        }

        [Test]
        public void Pump_UpsertsAndEdges_OneFile()
        {
            PublishGeneration();
            _source.EdgesPerNode = 1;
            _journal.RecordModified("host", new long[] { 11, 12 });

            var written = _pump.Pump(1000);

            Assert.That(DeltaFiles(), Is.EqualTo(new[] { "delta-00000001.ndjson" }));
            var recs = ReadDelta(1);
            Assert.That(recs.Select(r => r.Op), Is.EqualTo(new[]
            {
                GraphDeltaOps.UpsertNode, GraphDeltaOps.UpsertNode,
                GraphDeltaOps.PruneChildren, GraphDeltaOps.PruneChildren,
                GraphDeltaOps.ReplaceOutEdges, GraphDeltaOps.ReplaceOutEdges,
            }));
            Assert.That(written, Is.EqualTo(6));
            Assert.That(recs[0].Node!.Key, Is.EqualTo("host|u11"));
            Assert.That(recs[1].Node!.Key, Is.EqualTo("host|u12"));
            Assert.That(recs[2].Key, Is.EqualTo("host|u11"));
            Assert.That(recs[3].Key, Is.EqualTo("host|u12"));
            Assert.That(recs[4].From, Is.EqualTo("host|u11"));
            Assert.That(recs[4].Edges!.Count, Is.EqualTo(1));
            Assert.That(recs[5].From, Is.EqualTo("host|u12"));
            Assert.That(_journal.PendingIdCount, Is.EqualTo(0));
            Assert.That(_pump.LastError, Is.Null);
            Assert.That(_writer.LastDeltaSeq, Is.EqualTo(1));

            string uid;
            Assert.That(_journal.TryGetUid("host", 11, out uid), Is.True, "the uid map is filled from the written nodes");
            Assert.That(uid, Is.EqualTo("u11"));

            Assert.That(_source.AttachCount, Is.EqualTo(0), "the caller owns Attach; the pump never touches the Revit reference");
            Assert.That(_source.DetachCount, Is.EqualTo(0));
        }

        [Test]
        public void Pump_NodeWithoutEdges_GetsEmptyReplaceOutEdges()
        {
            PublishGeneration();
            _journal.RecordModified("host", new long[] { 5 });

            Assert.That(_pump.Pump(1000), Is.EqualTo(3));

            var recs = ReadDelta(1);
            Assert.That(recs.Select(r => r.Op), Is.EqualTo(new[] { GraphDeltaOps.UpsertNode, GraphDeltaOps.PruneChildren, GraphDeltaOps.ReplaceOutEdges }));
            Assert.That(recs[2].Edges, Is.Empty);
        }

        [Test]
        public void Pump_RecordOrder_ReplaceDocument_Deletes_Upserts_Prune_ReplaceOutEdges()
        {
            PublishGeneration();
            _journal.SetUid("host", 7, "u7");
            _journal.RecordDeleted("host", new long[] { 7 });
            _journal.RecordModified("host", new long[] { 3 });
            _journal.RecordModified("other", new long[] { 1 });
            // collapse "zzz" to a replace marker
            _journal.RecordAdded("zzz", Enumerable.Range(0, DeltaJournal.MaxPendingPerDocument + 1).Select(i => (long)i));

            // 500-id cap: "host" (2 ids) + "other" (1 id) + "zzz" (1) all fit in one pump
            Assert.That(_pump.Pump(1000), Is.GreaterThan(0));

            var ops = ReadDelta(1).Select(r => r.Op).ToList();
            var order = new[] { GraphDeltaOps.ReplaceDocument, GraphDeltaOps.DeleteNode, GraphDeltaOps.UpsertNode, GraphDeltaOps.PruneChildren, GraphDeltaOps.ReplaceOutEdges };
            var ranks = ops.Select(o => Array.IndexOf(order, o)).ToList();
            Assert.That(ranks.All(r => r >= 0), Is.True);
            Assert.That(ranks, Is.Ordered, "records must be grouped replace-document, deletes, upserts, prune-children, replace-out-edges: " + string.Join(",", ops));
            Assert.That(ops.Count(o => o == GraphDeltaOps.ReplaceDocument), Is.EqualTo(1));
            Assert.That(ops.Count(o => o == GraphDeltaOps.DeleteNode), Is.EqualTo(1));
            Assert.That(ops.Count(o => o == GraphDeltaOps.UpsertNode), Is.EqualTo(2));
            Assert.That(ops.Count(o => o == GraphDeltaOps.PruneChildren), Is.EqualTo(2), "one per written element");
            Assert.That(ops.Count(o => o == GraphDeltaOps.ReplaceOutEdges), Is.EqualTo(2));
        }

        [Test]
        public void Pump_DuplicateNodeKey_LastWriteWins()
        {
            PublishGeneration();
            _journal.RecordModified("host", new long[] { 1 });
            _source.OnRead = (doc, ids, sink) =>
            {
                var first = FakeGraphSource.MakeNode(doc, 1);
                first.Name = "first";
                var second = FakeGraphSource.MakeNode(doc, 1);
                second.Name = "second";
                sink.WriteNode(first, 1);
                sink.WriteNode(second, 1);
            };

            Assert.That(_pump.Pump(1000), Is.EqualTo(3));

            var recs = ReadDelta(1);
            Assert.That(recs.Count(r => r.Op == GraphDeltaOps.UpsertNode), Is.EqualTo(1), "one upsert per key");
            Assert.That(recs.Count(r => r.Op == GraphDeltaOps.PruneChildren), Is.EqualTo(1), "one prune per key");
            Assert.That(recs.Single(r => r.Op == GraphDeltaOps.UpsertNode).Node!.Name, Is.EqualTo("second"), "the last write of a key wins");
            Assert.That(recs.Count(r => r.Op == GraphDeltaOps.ReplaceOutEdges && r.From == "host|u1"), Is.EqualTo(1));
        }

        [Test]
        public void Pump_EdgeWithForeignFrom_IsDroppedAndCounted()
        {
            PublishGeneration();
            _journal.RecordModified("host", new long[] { 1 });
            _source.OnRead = (doc, ids, sink) =>
            {
                // the foreign edges come BEFORE the node they would belong to: order must not matter
                var other = GraphKeys.NodeKey(doc, "other");
                sink.WriteEdge(new GraphEdge(GraphEdgeKinds.InModel, other, "host|u1"), GraphNodeKinds.Element, GraphNodeKinds.Element);
                sink.WriteEdge(new GraphEdge(GraphEdgeKinds.InModel, other, "host|u2"), GraphNodeKinds.Element, GraphNodeKinds.Element);
                var node = FakeGraphSource.MakeNode(doc, 1);
                sink.WriteNode(node, 1);
                sink.WriteEdge(new GraphEdge(GraphEdgeKinds.InModel, node.Key, other), GraphNodeKinds.Element, GraphNodeKinds.Element);
            };
            Assert.That(_pump.DroppedForeignEdges, Is.EqualTo(0));

            int written = -1;
            Assert.That(() => written = _pump.Pump(1000), Throws.Nothing);

            Assert.That(written, Is.EqualTo(3));
            Assert.That(_pump.DroppedForeignEdges, Is.EqualTo(2), "only the two edges whose From is not a written node");
            Assert.That(_pump.LastError, Is.Null, "a dropped edge is counted, not an error");
            var recs = ReadDelta(1);
            Assert.That(recs.Single(r => r.Op == GraphDeltaOps.ReplaceOutEdges).Edges!.Count, Is.EqualTo(1));
        }

        // ---- DeltaPump: deletes ---------------------------------------------------------------------

        [Test]
        public void Pump_DeleteUsesUidMap()
        {
            PublishGeneration();
            // the map is filled by a prior read
            _journal.RecordModified("host", new long[] { 21 });
            _pump.Pump(1000);
            Assert.That(DeltaFiles().Length, Is.EqualTo(1));

            _journal.RecordDeleted("host", new long[] { 21, 22 }); // 22 never read: its uid is unknown
            var written = _pump.Pump(1000);

            Assert.That(written, Is.EqualTo(1), "an unknown uid writes nothing and counts for nothing");
            var recs = ReadDelta(2);
            Assert.That(recs.Count, Is.EqualTo(1));
            Assert.That(recs[0].Op, Is.EqualTo(GraphDeltaOps.DeleteNode));
            Assert.That(recs[0].Key, Is.EqualTo("host|u21"), "the element key only: connector keys (key#*) are cascaded by the store");

            string uid;
            Assert.That(_journal.TryGetUid("host", 21, out uid), Is.False, "ForgetIds ran after the delete was written");
            Assert.That(_journal.PendingIdCount, Is.EqualTo(0));
            Assert.That(_source.ReadCalls, Is.EqualTo(1), "deletes need no reads");
        }

        [Test]
        public void Pump_OnlyUnknownUidDeletes_WritesNoFile()
        {
            PublishGeneration();
            _journal.RecordDeleted("host", new long[] { 30, 31 });

            Assert.That(_pump.Pump(1000), Is.EqualTo(0));

            Assert.That(DeltaFiles(), Is.Empty);
            Assert.That(_journal.PendingIdCount, Is.EqualTo(0), "the ids were consumed");
            Assert.That(_pump.LastError, Is.Null);
        }

        [Test]
        public void Pump_MissingElement_BecomesDelete()
        {
            PublishGeneration();
            _journal.RecordModified("host", new long[] { 41, 42 });
            _pump.Pump(1000);

            _source.Missing.Add(41); // element 41 no longer exists when it is read again
            _journal.RecordModified("host", new long[] { 41, 42, 43 });
            _journal.SetUid("host", 99, "never-written"); // a map entry for an id that is NOT requested must stay untouched
            _source.Missing.Add(43); // 43 has no uid in the map: nothing is written for it

            var written = _pump.Pump(1000);

            var recs = ReadDelta(2);
            Assert.That(recs.Select(r => r.Op), Is.EqualTo(new[]
            {
                GraphDeltaOps.DeleteNode, GraphDeltaOps.UpsertNode, GraphDeltaOps.PruneChildren, GraphDeltaOps.ReplaceOutEdges,
            }));
            Assert.That(written, Is.EqualTo(4));
            Assert.That(recs[0].Key, Is.EqualTo("host|u41"));
            Assert.That(recs[1].Node!.Key, Is.EqualTo("host|u42"));

            string uid;
            Assert.That(_journal.TryGetUid("host", 41, out uid), Is.False, "the deleted id was forgotten");
            Assert.That(_journal.TryGetUid("host", 42, out uid), Is.True);
            Assert.That(_journal.TryGetUid("host", 99, out uid), Is.True);
        }

        // ---- DeltaPump: budget ----------------------------------------------------------------------

        [Test]
        public void Pump_Budget_RequeuesUnread()
        {
            PublishGeneration();
            var ids = Enumerable.Range(1, DeltaPump.ReadBatch * 3).Select(i => (long)i).ToList(); // three sub-batches
            _journal.RecordModified("host", ids);
            _source.SleepPerReadMs = 20;

            var written = _pump.Pump(10);

            Assert.That(_source.ReadCalls, Is.EqualTo(1), "after the first sub-batch the 10 ms budget is spent");
            Assert.That(_source.ReadBatches[0].Value.Length, Is.EqualTo(DeltaPump.ReadBatch));
            Assert.That(_journal.PendingIdCount, Is.EqualTo(DeltaPump.ReadBatch * 2), "the unread ids are pending again");
            Assert.That(written, Is.EqualTo(DeltaPump.ReadBatch * 3), "100 upserts + 100 prunes + 100 empty replace-out-edges");
            Assert.That(_pump.LastError, Is.Null);
            Assert.That(ReadDelta(1).Count, Is.EqualTo(DeltaPump.ReadBatch * 3));

            // a roomy budget then drains the rest
            _source.SleepPerReadMs = 0;
            _pump.Pump(5000);
            Assert.That(_journal.PendingIdCount, Is.EqualTo(0));
        }

        [Test]
        public void Pump_Budget_AlwaysReadsOneSubBatch()
        {
            PublishGeneration();
            var ids = Enumerable.Range(1, DeltaPump.ReadBatch * 3).Select(i => (long)i).ToList();
            _journal.RecordModified("host", ids);
            // a clock that jumps 100 ms per call: the 1 ms budget is spent before ANY read (audit N1)
            long now = 0;
            var pump = new DeltaPump(_journal, _writer, () => _source, () => false, () => now += 100);

            var written = pump.Pump(1);

            Assert.That(_source.ReadCalls, Is.EqualTo(1), "progress guarantee: the first sub-batch is read even when the budget is already spent");
            Assert.That(_source.ReadBatches[0].Value.Length, Is.EqualTo(DeltaPump.ReadBatch));
            Assert.That(_journal.PendingIdCount, Is.EqualTo(DeltaPump.ReadBatch * 2), "the rest is pending again");
            Assert.That(written, Is.EqualTo(DeltaPump.ReadBatch * 3));
        }

        [Test]
        public void Pump_Budget_GuaranteeIsPerPump_NotPerDocument()
        {
            PublishGeneration();
            _journal.RecordModified("a", new long[] { 1 });
            _journal.RecordModified("b", new long[] { 2 });
            long now = 0;
            var pump = new DeltaPump(_journal, _writer, () => _source, () => false, () => now += 100);

            pump.Pump(1);

            Assert.That(_source.ReadBatches.Select(b => b.Key), Is.EqualTo(new[] { "a" }), "only the first sub-batch of the whole pump is exempt");
            Assert.That(_journal.PendingIdCount, Is.EqualTo(1), "document b is pending again");
        }

        [Test]
        public void Pump_Budget0_ReadsNothing_EvenWithUpserts()
        {
            PublishGeneration();
            _journal.RecordModified("host", new long[] { 1, 2 });

            Assert.That(_pump.Pump(0), Is.EqualTo(0));

            Assert.That(_source.ReadCalls, Is.EqualTo(0), "a budget of 0 is the explicit off switch");
            Assert.That(_journal.PendingIdCount, Is.EqualTo(2));
        }

        [Test]
        public void Pump_DrainCap_LeavesTheRestPending()
        {
            PublishGeneration();
            _journal.RecordModified("host", Enumerable.Range(1, DeltaPump.MaxIdsPerPump + 25).Select(i => (long)i));

            _pump.Pump(60000);

            Assert.That(_journal.PendingIdCount, Is.EqualTo(25));
            Assert.That(_source.ReadBatches.Sum(b => b.Value.Length), Is.EqualTo(DeltaPump.MaxIdsPerPump));
            Assert.That(_source.ReadBatches.All(b => b.Value.Length <= DeltaPump.ReadBatch), Is.True);
        }

        [Test]
        public void Pump_Budget_StillWritesDeletesAndReplace()
        {
            PublishGeneration();
            _journal.SetUid("host", 1, "u1");
            _journal.RecordDeleted("host", new long[] { 1 });
            _journal.RecordModified("host", new long[] { 2 });

            Assert.That(_pump.Pump(0), Is.EqualTo(1), "budget 0 reads nothing but the delete needs no read");

            Assert.That(_source.ReadCalls, Is.EqualTo(0));
            Assert.That(ReadDelta(1).Select(r => r.Op), Is.EqualTo(new[] { GraphDeltaOps.DeleteNode }));
            Assert.That(_journal.PendingIdCount, Is.EqualTo(1), "id 2 is pending again");
        }

        // ---- DeltaPump: replace-document ------------------------------------------------------------

        [Test]
        public void Pump_Replace_WritesReplaceDocumentRecord()
        {
            PublishGeneration();
            _journal.RecordAdded("host", Enumerable.Range(0, DeltaJournal.MaxPendingPerDocument + 1).Select(i => (long)i));
            Assert.That(_journal.PendingIdCount, Is.EqualTo(1));

            var written = _pump.Pump(1000);

            Assert.That(written, Is.EqualTo(1));
            var recs = ReadDelta(1);
            Assert.That(recs.Count, Is.EqualTo(1));
            Assert.That(recs[0].Op, Is.EqualTo(GraphDeltaOps.ReplaceDocument));
            Assert.That(recs[0].Document, Is.EqualTo("host"));
            Assert.That(_source.ReadCalls, Is.EqualTo(0));
            Assert.That(_journal.NeedsRebuild, Is.EqualTo(new[] { "host" }), "the pump flags the document for a rebuild (decision 3)");
            Assert.That(_journal.PendingIdCount, Is.EqualTo(0));
        }

        // ---- DeltaPump: failures --------------------------------------------------------------------

        [Test]
        public void Pump_Failure_Requeues_ThenNeedsRebuild()
        {
            PublishGeneration();
            _journal.RecordModified("host", new long[] { 1, 2, 3 });
            _source.ThrowOnRead = new InvalidOperationException("boom");

            for (var i = 1; i < DeltaPump.MaxConsecutiveFailures; i++)
            {
                Assert.That(() => _pump.Pump(1000), Throws.Nothing);
                Assert.That(_pump.LastError, Does.Contain("boom"));
                Assert.That(_journal.PendingIdCount, Is.EqualTo(3), "the drained batch was requeued");
                Assert.That(_journal.NeedsRebuild, Is.Empty);
            }

            int result = -1;
            Assert.That(() => result = _pump.Pump(1000), Throws.Nothing);
            Assert.That(result, Is.EqualTo(0));
            Assert.That(_journal.NeedsRebuild, Is.EqualTo(new[] { "host" }), "the failing document goes to needs-rebuild at the third failure");
            Assert.That(_journal.PendingIdCount, Is.EqualTo(0), "needs-rebuild drops that document's pending ids");
            Assert.That(DeltaFiles(), Is.Empty);
        }

        [Test]
        public void Pump_FailureOnOneDocument_OnlyFlagsThatDocument()
        {
            PublishGeneration();
            _journal.RecordModified("a", new long[] { 1 });
            _journal.RecordModified("b", new long[] { 2 });
            _source.OnRead = (doc, ids, sink) =>
            {
                if (doc == "b") throw new InvalidOperationException("b fails");
                foreach (var id in ids) sink.WriteNode(FakeGraphSource.MakeNode(doc, id), id);
            };

            for (var i = 0; i < DeltaPump.MaxConsecutiveFailures; i++) _pump.Pump(1000);

            Assert.That(_journal.NeedsRebuild, Is.EqualTo(new[] { "b" }));
            Assert.That(_pump.LastError, Does.Contain("b fails"));
            Assert.That(_journal.PendingIdCount, Is.EqualTo(1), "document a's id is still pending");
        }

        [Test]
        public void Pump_Success_ClearsErrorAndFailureCounter()
        {
            PublishGeneration();
            _journal.RecordModified("host", new long[] { 1 });
            _source.ThrowOnRead = new InvalidOperationException("transient");

            _pump.Pump(1000);
            _pump.Pump(1000);
            Assert.That(_pump.LastError, Is.Not.Null);

            _source.ThrowOnRead = null;
            _pump.Pump(1000);
            Assert.That(_pump.LastError, Is.Null);

            // the counter was reset by the success: two more failures must NOT reach the rebuild threshold
            _journal.RecordModified("host", new long[] { 2 });
            _source.ThrowOnRead = new InvalidOperationException("again");
            _pump.Pump(1000);
            _pump.Pump(1000);
            Assert.That(_journal.NeedsRebuild, Is.Empty);
        }

        [Test]
        public void Pump_WriterFailure_RequeuesAndNeverThrows()
        {
            PublishGeneration();
            _journal.RecordModified("host", new long[] { 1, 2 });
            // a known-uid delete: its uid-map entry must survive a failed write (audit F2)
            _journal.SetUid("host", 9, "u9");
            _journal.RecordDeleted("host", new long[] { 9 });
            // a DIRECTORY where the temp delta file must go makes BatchWriter.WriteDelta throw
            var gen = _writer.CurrentGeneration();
            var tmp = Path.Combine(_root, GraphBatchFormat.GenerationDirName(gen), GraphBatchFormat.DeltaFileName(1) + ".tmp");
            Directory.CreateDirectory(tmp);

            int result = -1;
            Assert.That(() => result = _pump.Pump(1000), Throws.Nothing);

            Assert.That(result, Is.EqualTo(0));
            Assert.That(_pump.LastError, Is.Not.Null.And.Not.Empty);
            Assert.That(_journal.PendingIdCount, Is.EqualTo(3), "the drained batch was requeued");
            Assert.That(DeltaFiles().Where(n => !n.EndsWith(".tmp", StringComparison.Ordinal)), Is.Empty);
            string uid;
            Assert.That(_journal.TryGetUid("host", 9, out uid), Is.True, "ForgetIds must run only AFTER the delta was written");

            // once the obstacle is gone the same ids go through, including the delete
            Directory.Delete(tmp);
            Assert.That(_pump.Pump(1000), Is.GreaterThan(0));
            Assert.That(_pump.LastError, Is.Null);
            Assert.That(_journal.PendingIdCount, Is.EqualTo(0));
            var recs = ReadDelta(1);
            Assert.That(recs.Where(r => r.Op == GraphDeltaOps.DeleteNode).Select(r => r.Key), Is.EqualTo(new[] { "host|u9" }));
            Assert.That(_journal.TryGetUid("host", 9, out uid), Is.False, "forgotten once the delete was written");
        }

        [Test]
        public void Pump_CollapsedDocument_NotFlaggedUntilTheWriteSucceeds()
        {
            PublishGeneration();
            _journal.RecordAdded("host", Enumerable.Range(0, DeltaJournal.MaxPendingPerDocument + 1).Select(i => (long)i));
            var gen = _writer.CurrentGeneration();
            var tmp = Path.Combine(_root, GraphBatchFormat.GenerationDirName(gen), GraphBatchFormat.DeltaFileName(1) + ".tmp");
            Directory.CreateDirectory(tmp);

            Assert.That(() => _pump.Pump(1000), Throws.Nothing);

            Assert.That(_pump.LastError, Is.Not.Null.And.Not.Empty);
            Assert.That(_journal.NeedsRebuild, Is.Empty, "a failed write must not flag the document (audit F3)");
            Assert.That(_journal.PendingIdCount, Is.EqualTo(1), "the replace marker was requeued");
        }

        [Test]
        public void Pump_FailureCounter_ResetsAfterFlagging()
        {
            PublishGeneration();
            _source.ThrowOnRead = new InvalidOperationException("boom");
            _journal.RecordModified("a", new long[] { 1 });
            for (var i = 0; i < DeltaPump.MaxConsecutiveFailures; i++) _pump.Pump(1000);
            Assert.That(_journal.NeedsRebuild, Is.EqualTo(new[] { "a" }));

            // a new document: it gets a full fresh allowance, so two failures must not flag it (audit F3)
            _journal.RecordModified("b", new long[] { 2 });
            for (var i = 1; i < DeltaPump.MaxConsecutiveFailures; i++) _pump.Pump(1000);

            Assert.That(_journal.NeedsRebuild, Is.EqualTo(new[] { "a" }), "b is not flagged after only MaxConsecutiveFailures-1 failures");
            Assert.That(_journal.PendingIdCount, Is.EqualTo(1));
        }

        [Test]
        public void Pump_SourceDelegateThrows_NeverThrows()
        {
            PublishGeneration();
            _journal.RecordModified("host", new long[] { 1 });
            var pump = new DeltaPump(_journal, _writer, () => throw new InvalidOperationException("no source"), () => false);

            Assert.That(() => pump.Pump(1000), Throws.Nothing);

            Assert.That(pump.LastError, Does.Contain("no source"));
            Assert.That(_journal.PendingIdCount, Is.EqualTo(1));
        }

        [Test]
        public void Pump_RequeueIsNewerEventWins()
        {
            PublishGeneration();
            _journal.RecordModified("host", new long[] { 1 });
            _source.OnRead = (doc, ids, sink) =>
            {
                // while the UI thread is reading, a newer event arrives for the same id: it was deleted
                _journal.RecordDeleted("host", new long[] { 1 });
                throw new InvalidOperationException("read failed");
            };

            _pump.Pump(1000);

            var batch = _journal.Drain(10);
            Assert.That(batch.Documents.Count, Is.EqualTo(1));
            Assert.That(batch.Documents[0].Upserts, Is.Empty, "the requeued modify must not override the newer delete");
            Assert.That(batch.Documents[0].Deletes.Select(d => d.Key), Is.EqualTo(new long[] { 1 }));
        }

        // ---- DeltaPump: prune-children (WP-KG.2d) ---------------------------------------------------

        private static GraphNode Elem(string doc, string uid)
        {
            return new GraphNode { Key = GraphKeys.NodeKey(doc, uid), Kind = GraphNodeKinds.Element, Document = doc, Uid = uid, Name = uid };
        }

        private static GraphNode Conn(string doc, string ownerUid, int n)
        {
            var uid = GraphKeys.ConnectorUid(ownerUid, n);
            return new GraphNode { Key = GraphKeys.NodeKey(doc, uid), Kind = GraphNodeKinds.Connector, Document = doc, Uid = uid, Name = uid };
        }

        private static GraphEdge Edge(string kind, string from, string to)
        {
            return new GraphEdge(kind, from, to);
        }

        private static List<GraphDeltaRecord> AllDeltaRecords(BatchWriter writer, string root)
        {
            var all = new List<GraphDeltaRecord>();
            var dir = Path.Combine(root, GraphBatchFormat.GenerationDirName(writer.CurrentGeneration()));
            for (long seq = 1; seq <= writer.LastDeltaSeq; seq++)
            {
                using (var r = new StreamReader(Path.Combine(dir, GraphBatchFormat.DeltaFileName(seq))))
                {
                    all.AddRange(GraphBatchReader.ReadDeltas(r));
                }
            }
            return all;
        }

        private static async Task ApplyAsync(GraphStore store, IEnumerable<GraphDeltaRecord> records)
        {
            using (await store.Lease.AcquireWriteAsync())
            {
                store.ApplyDelta(records);
            }
        }

        private static T Read<T>(GraphStore store, Func<GraphStore, T> body)
        {
            using (store.Lease.AcquireReadAsync().GetAwaiter().GetResult())
            {
                return body(store);
            }
        }

        private static bool Has(GraphStore store, string key)
        {
            return Read(store, s => s.GetByKey(key) != null);
        }

        [Test]
        public void Pump_Element_EmitsPruneWithItsConnectors()
        {
            PublishGeneration();
            _journal.RecordModified("host", new long[] { 1, 2 });
            _source.OnRead = (doc, ids, sink) =>
            {
                sink.WriteNode(Elem(doc, "u1"), 1);
                sink.WriteNode(Conn(doc, "u1", 1), -1);
                sink.WriteNode(Conn(doc, "u1", 2), -1);
                sink.WriteNode(Elem(doc, "u2"), 2);
                sink.WriteNode(Conn(doc, "u2", 1), -1);
            };

            Assert.That(_pump.Pump(1000), Is.EqualTo(12), "5 upserts, 2 prunes, 5 replace-out-edges");

            var prunes = ReadDelta(1).Where(r => r.Op == GraphDeltaOps.PruneChildren).ToList();
            Assert.That(prunes.Select(p => p.Key), Is.EqualTo(new[] { "host|u1", "host|u2" }));
            Assert.That(prunes[0].Keep, Is.EqualTo(new[] { "host|u1#1", "host|u1#2" }));
            Assert.That(prunes[1].Keep, Is.EqualTo(new[] { "host|u2#1" }), "u1's connectors are not u2's");
        }

        [Test]
        public void Pump_ConnectorsOfAnElementWithSharedPrefix_AreNotMixedUp()
        {
            PublishGeneration();
            _journal.RecordModified("host", new long[] { 1, 10 });
            _source.OnRead = (doc, ids, sink) =>
            {
                sink.WriteNode(Elem(doc, "u1"), 1);
                sink.WriteNode(Elem(doc, "u10"), 10);
                sink.WriteNode(Conn(doc, "u10", 1), -1);
            };

            Assert.That(_pump.Pump(1000), Is.GreaterThan(0));

            var prunes = ReadDelta(1).Where(r => r.Op == GraphDeltaOps.PruneChildren).ToDictionary(p => p.Key!, p => p.Keep!);
            Assert.That(prunes["host|u1"], Is.Empty, "host|u10#1 starts with host|u1 but not with host|u1#");
            Assert.That(prunes["host|u10"], Is.EqualTo(new[] { "host|u10#1" }));
        }

        [Test]
        public void Pump_ElementWithNoConnectors_EmitsEmptyKeep()
        {
            PublishGeneration();
            _journal.RecordModified("host", new long[] { 5 });

            Assert.That(_pump.Pump(1000), Is.EqualTo(3));

            var prune = ReadDelta(1).Single(r => r.Op == GraphDeltaOps.PruneChildren);
            Assert.That(prune.Key, Is.EqualTo("host|u5"));
            Assert.That(prune.Keep, Is.Empty, "an element re-read with no connectors must clear its stale ones");
        }

        [Test]
        public void Pump_NonElementNodes_GetNoPrune()
        {
            PublishGeneration();
            _journal.RecordModified("host", new long[] { 1 });
            _source.OnRead = (doc, ids, sink) =>
            {
                sink.WriteNode(new GraphNode { Key = GraphKeys.NodeKey(doc, "L1"), Kind = GraphNodeKinds.Level, Document = doc, Uid = "L1", Name = "Level 1" }, -1);
                sink.WriteNode(Conn(doc, "orphan", 1), -1); // a connector whose element is not part of this read
            };

            Assert.That(_pump.Pump(1000), Is.EqualTo(4), "2 upserts + 2 replace-out-edges");

            var ops = ReadDelta(1).Select(r => r.Op).ToList();
            Assert.That(ops, Does.Not.Contain(GraphDeltaOps.PruneChildren));
        }

        [Test]
        public void Pump_PruneIsOnePerElementPerKey()
        {
            PublishGeneration();
            _journal.RecordModified("host", new long[] { 1 });
            _source.OnRead = (doc, ids, sink) =>
            {
                sink.WriteNode(Elem(doc, "u1"), 1);
                sink.WriteNode(Conn(doc, "u1", 1), -1);
                sink.WriteNode(Elem(doc, "u1"), 1); // the same element key written again: last write wins
                sink.WriteNode(Conn(doc, "u1", 1), -1);
            };

            Assert.That(_pump.Pump(1000), Is.EqualTo(5));

            var prunes = ReadDelta(1).Where(r => r.Op == GraphDeltaOps.PruneChildren).ToList();
            Assert.That(prunes.Count, Is.EqualTo(1));
            Assert.That(prunes[0].Keep, Is.EqualTo(new[] { "host|u1#1" }), "the keep list has no duplicate either");
        }

        [Test]
        public void Pump_1024Connectors_StillPrune_1025_SkipsPruneAndDoesNotFail()
        {
            PublishGeneration();
            _journal.RecordModified("host", new long[] { 1, 2 });
            _source.OnRead = (doc, ids, sink) =>
            {
                sink.WriteNode(Elem(doc, "u1"), 1);
                for (var c = 1; c <= GraphLimits.MaxPruneKeep; c++) sink.WriteNode(Conn(doc, "u1", c), -1);
                sink.WriteNode(Elem(doc, "u2"), 2);
                for (var c = 1; c <= GraphLimits.MaxPruneKeep + 1; c++) sink.WriteNode(Conn(doc, "u2", c), -1);
            };

            int written = -1;
            Assert.That(() => written = _pump.Pump(1000), Throws.Nothing);

            Assert.That(written, Is.GreaterThan(0));
            Assert.That(_pump.LastError, Is.Null);
            var prunes = ReadDelta(1).Where(r => r.Op == GraphDeltaOps.PruneChildren).ToList();
            Assert.That(prunes.Select(p => p.Key), Is.EqualTo(new[] { "host|u1" }), "exactly 1024 keeps; 1025 skips the prune for that element only");
            Assert.That(prunes[0].Keep!.Count, Is.EqualTo(GraphLimits.MaxPruneKeep));
        }

        // ---- DeltaPump: store and loader end to end -------------------------------------------------

        private static GraphStoreFixture HostElementWithConnectors(string uid, int connectors)
        {
            var f = new GraphStoreFixture();
            f.Nodes.Add(Elem("host", uid));
            for (var c = 1; c <= connectors; c++)
            {
                f.Nodes.Add(Conn("host", uid, c));
                f.Edges.Add(Edge(GraphEdgeKinds.HasConnector, "host|" + uid, "host|" + GraphKeys.ConnectorUid(uid, c)));
            }
            return f;
        }

        private sealed class GraphStoreFixture
        {
            public readonly List<GraphNode> Nodes = new List<GraphNode>();
            public readonly List<GraphEdge> Edges = new List<GraphEdge>();
        }

        [Test]
        public async Task Pump_PrunedDelta_AppliedByStore_RemovesStaleConnector()
        {
            PublishGeneration();
            var f = HostElementWithConnectors("u1", 2);
            var store = new GraphStore();
            using (await store.Lease.AcquireWriteAsync())
            {
                store.BulkLoad(f.Nodes, f.Edges);
            }
            _journal.RecordModified("host", new long[] { 1 });
            _source.OnRead = (doc, ids, sink) =>
            {
                sink.WriteNode(Elem(doc, "u1"), 1);
                sink.WriteNode(Conn(doc, "u1", 1), -1);
                sink.WriteEdge(Edge(GraphEdgeKinds.HasConnector, "host|u1", "host|u1#1"), GraphNodeKinds.Element, GraphNodeKinds.Connector);
            };

            Assert.That(_pump.Pump(1000), Is.GreaterThan(0));
            await ApplyAsync(store, ReadDelta(1));

            Assert.That(Has(store, "host|u1#2"), Is.False, "the connector that is gone from the model is pruned");
            Assert.That(Has(store, "host|u1#1"), Is.True);
            Assert.That(Has(store, "host|u1"), Is.True, "the owner stays");
            Assert.That(Read(store, s => s.Neighbours("host|u1", GraphEdgeKinds.HasConnector, EdgeDirection.Out).TotalCount), Is.EqualTo(1));
        }

        [Test]
        public async Task Pump_PrunedDelta_AppliedByLoader_RemovesStaleConnector()
        {
            using (var g = _writer.BeginGeneration())
            {
                var f = HostElementWithConnectors("u1", 2);
                foreach (var n in f.Nodes) g.WriteNode(n, -1);
                foreach (var e in f.Edges) g.WriteEdge(e, GraphNodeKinds.Element, GraphNodeKinds.Connector);
                g.Complete(HostDocs, Now);
            }
            var store = new GraphStore();
            var loader = new GraphLoader(_root, store, null);
            Assert.That((await loader.CatchUpAsync()).LoadedFullGeneration, Is.True);
            Assert.That(Has(store, "host|u1#2"), Is.True);

            _journal.RecordModified("host", new long[] { 1 });
            _source.OnRead = (doc, ids, sink) =>
            {
                sink.WriteNode(Elem(doc, "u1"), 1);
                sink.WriteNode(Conn(doc, "u1", 1), -1);
                sink.WriteEdge(Edge(GraphEdgeKinds.HasConnector, "host|u1", "host|u1#1"), GraphNodeKinds.Element, GraphNodeKinds.Connector);
            };
            Assert.That(_pump.Pump(1000), Is.GreaterThan(0));

            var r = await loader.CatchUpAsync();

            Assert.That(r.Error, Is.Null);
            Assert.That(r.AppliedDeltas, Is.EqualTo(1));
            Assert.That(Has(store, "host|u1#2"), Is.False);
            Assert.That(Has(store, "host|u1#1"), Is.True);
        }

        // ---- DeltaPump: edges toward pruned connectors (addendum 1) --------------------------------

        private static void WriteElementsAandB(string doc, IGraphBatchSink sink)
        {
            // A#1 --connects-to--> B#2, but B's read no longer has B#2
            sink.WriteNode(Elem(doc, "uA"), 1);
            sink.WriteNode(Conn(doc, "uA", 1), -1);
            sink.WriteEdge(Edge(GraphEdgeKinds.HasConnector, "host|uA", "host|uA#1"), GraphNodeKinds.Element, GraphNodeKinds.Connector);
            sink.WriteEdge(Edge(GraphEdgeKinds.ConnectsTo, "host|uA#1", "host|uB#2"), GraphNodeKinds.Connector, GraphNodeKinds.Connector);
            sink.WriteEdge(Edge(GraphEdgeKinds.ConnectsTo, "host|uA#1", "host|uB#1"), GraphNodeKinds.Connector, GraphNodeKinds.Connector);
            sink.WriteNode(Elem(doc, "uB"), 2);
            sink.WriteNode(Conn(doc, "uB", 1), -1);
            sink.WriteEdge(Edge(GraphEdgeKinds.HasConnector, "host|uB", "host|uB#1"), GraphNodeKinds.Element, GraphNodeKinds.Connector);
        }

        private static GraphStoreFixture StoreWithAandB()
        {
            var f = HostElementWithConnectors("uA", 1);
            var b = HostElementWithConnectors("uB", 2);
            f.Nodes.AddRange(b.Nodes);
            f.Edges.AddRange(b.Edges);
            f.Edges.Add(Edge(GraphEdgeKinds.ConnectsTo, "host|uA#1", "host|uB#2"));
            return f;
        }

        [Test]
        public async Task Pump_EdgeToConnectorPrunedInTheSameFile_IsDropped_DeltaApplies()
        {
            PublishGeneration();
            var f = StoreWithAandB();
            var store = new GraphStore();
            using (await store.Lease.AcquireWriteAsync())
            {
                store.BulkLoad(f.Nodes, f.Edges);
            }
            _journal.RecordModified("host", new long[] { 1, 2 });
            _source.OnRead = (doc, ids, sink) => WriteElementsAandB(doc, sink);
            Assert.That(_pump.DroppedPrunedTargetEdges, Is.EqualTo(0));

            Assert.That(_pump.Pump(1000), Is.GreaterThan(0));
            await ApplyAsync(store, ReadDelta(1)); // without the filter the store refuses this file: dangling-edge

            Assert.That(_pump.DroppedPrunedTargetEdges, Is.EqualTo(1), "only the edge toward B#2; the one toward B#1 is kept");
            Assert.That(_pump.DroppedForeignEdges, Is.EqualTo(0));
            var recs = ReadDelta(1);
            var aOut = recs.Single(r => r.Op == GraphDeltaOps.ReplaceOutEdges && r.From == "host|uA#1");
            Assert.That(aOut.Edges!.Select(e => e.To), Is.EqualTo(new[] { "host|uB#1" }));

            Assert.That(Has(store, "host|uB#2"), Is.False);
            Assert.That(Has(store, "host|uB#1"), Is.True);
            Assert.That(Read(store, s => s.Neighbours("host|uA#1", GraphEdgeKinds.ConnectsTo, EdgeDirection.Out).Items.Select(n => n.Key).ToList()),
                Is.EqualTo(new[] { "host|uB#1" }));
        }

        [Test]
        public async Task Pump_EdgeToPrunedConnector_AcrossSubBatches_IsDropped()
        {
            PublishGeneration();
            var f = StoreWithAandB();
            var store = new GraphStore();
            using (await store.Lease.AcquireWriteAsync())
            {
                store.BulkLoad(f.Nodes, f.Edges);
            }
            // ids 1..100 are the first sub-batch (element A), id 101 is the second (element B)
            _journal.RecordModified("host", Enumerable.Range(1, DeltaPump.ReadBatch + 1).Select(i => (long)i));
            _source.OnRead = (doc, ids, sink) =>
            {
                if (ids.Contains(1))
                {
                    sink.WriteNode(Elem(doc, "uA"), 1);
                    sink.WriteNode(Conn(doc, "uA", 1), -1);
                    sink.WriteEdge(Edge(GraphEdgeKinds.HasConnector, "host|uA", "host|uA#1"), GraphNodeKinds.Element, GraphNodeKinds.Connector);
                    sink.WriteEdge(Edge(GraphEdgeKinds.ConnectsTo, "host|uA#1", "host|uB#2"), GraphNodeKinds.Connector, GraphNodeKinds.Connector);
                }
                else
                {
                    sink.WriteNode(Elem(doc, "uB"), 101);
                    sink.WriteNode(Conn(doc, "uB", 1), -1);
                    sink.WriteEdge(Edge(GraphEdgeKinds.HasConnector, "host|uB", "host|uB#1"), GraphNodeKinds.Element, GraphNodeKinds.Connector);
                }
            };

            Assert.That(_pump.Pump(5000), Is.GreaterThan(0));

            Assert.That(_source.ReadCalls, Is.EqualTo(2));
            Assert.That(_pump.DroppedPrunedTargetEdges, Is.EqualTo(1));
            await ApplyAsync(store, ReadDelta(1));
            Assert.That(Has(store, "host|uB#2"), Is.False);
        }

        [Test]
        public void Pump_DroppedPrunedTargetEdges_CountedOnSuccessOnly_AndAccumulate()
        {
            PublishGeneration();
            _journal.RecordModified("host", new long[] { 1, 2 });
            _source.OnRead = (doc, ids, sink) => WriteElementsAandB(doc, sink);
            var gen = _writer.CurrentGeneration();
            var tmp = Path.Combine(_root, GraphBatchFormat.GenerationDirName(gen), GraphBatchFormat.DeltaFileName(1) + ".tmp");
            Directory.CreateDirectory(tmp);

            Assert.That(_pump.Pump(1000), Is.EqualTo(0));
            Assert.That(_pump.LastError, Is.Not.Null);
            Assert.That(_pump.DroppedPrunedTargetEdges, Is.EqualTo(0), "a failed pump counts nothing (kills: count in the read loop)");

            Directory.Delete(tmp);
            Assert.That(_pump.Pump(1000), Is.GreaterThan(0));
            Assert.That(_pump.DroppedPrunedTargetEdges, Is.EqualTo(1), "the retried batch counts once");

            _journal.RecordModified("host", new long[] { 1, 2 });
            Assert.That(_pump.Pump(1000), Is.GreaterThan(0));
            Assert.That(_pump.DroppedPrunedTargetEdges, Is.EqualTo(2), "the counter accumulates (kills: Exchange instead of Add)");
        }

        // ---- DeltaPump: KG.5b-fix audit gaps m1-m3 --------------------------------------------------

        [Test]
        public void Pump_DroppedForeignEdges_CountedOnSuccessOnly_AndAccumulate()
        {
            PublishGeneration();
            _journal.RecordModified("host", new long[] { 1 });
            _source.OnRead = (doc, ids, sink) =>
            {
                var other = GraphKeys.NodeKey(doc, "other");
                sink.WriteEdge(new GraphEdge(GraphEdgeKinds.InModel, other, "host|u1"), GraphNodeKinds.Element, GraphNodeKinds.Element);
                sink.WriteEdge(new GraphEdge(GraphEdgeKinds.InModel, other, "host|u2"), GraphNodeKinds.Element, GraphNodeKinds.Element);
                foreach (var id in ids) sink.WriteNode(FakeGraphSource.MakeNode(doc, id), id);
            };
            var gen = _writer.CurrentGeneration();
            var tmp = Path.Combine(_root, GraphBatchFormat.GenerationDirName(gen), GraphBatchFormat.DeltaFileName(1) + ".tmp");
            Directory.CreateDirectory(tmp);

            Assert.That(_pump.Pump(1000), Is.EqualTo(0));
            Assert.That(_pump.LastError, Is.Not.Null);
            Assert.That(_pump.DroppedForeignEdges, Is.EqualTo(0), "a failed write counts nothing (kills: count in the read loop)");

            Directory.Delete(tmp);
            Assert.That(_pump.Pump(1000), Is.GreaterThan(0));
            Assert.That(_pump.DroppedForeignEdges, Is.EqualTo(2));

            _journal.RecordModified("host", new long[] { 2 });
            Assert.That(_pump.Pump(1000), Is.GreaterThan(0));
            Assert.That(_pump.DroppedForeignEdges, Is.EqualTo(4), "the counter accumulates (kills: Exchange instead of Add)");
        }

        [Test]
        public void Pump_Budget_IsMeasuredFromPumpEntry_NotFromClockZero()
        {
            PublishGeneration();
            _journal.RecordModified("host", Enumerable.Range(1, DeltaPump.ReadBatch * 3).Select(i => (long)i));
            long now = 10000; // a clock far from zero, +1 per call
            var pump = new DeltaPump(_journal, _writer, () => _source, () => false, () => now++);

            pump.Pump(25);

            Assert.That(_source.ReadCalls, Is.EqualTo(3), "a few ms elapsed since entry, well inside 25 (kills: startMs = 0)");
            Assert.That(_journal.PendingIdCount, Is.EqualTo(0));
        }

        // ---- DeltaPump: the 50,000-record file cap (addendum 2) -------------------------------------

        [Test]
        public void Pump_60kUpserts_AreSplitAcrossConsecutiveFiles_InOrder()
        {
            PublishGeneration();
            _journal.RecordModified("host", new long[] { 1 });
            const int nodes = 60000;
            _source.OnRead = (doc, ids, sink) =>
            {
                for (var i = 0; i < nodes; i++)
                {
                    var uid = "l" + i;
                    sink.WriteNode(new GraphNode { Key = GraphKeys.NodeKey(doc, uid), Kind = GraphNodeKinds.Level, Document = doc, Uid = uid, Name = uid }, -1);
                }
            };

            var written = _pump.Pump(5000);

            Assert.That(written, Is.EqualTo(nodes * 2), "an upsert and a replace-out-edges per node");
            Assert.That(_writer.LastDeltaSeq, Is.EqualTo(3), "120,000 records at a cap of 50,000");
            var sizes = new[] { ReadDelta(1), ReadDelta(2), ReadDelta(3) }.Select(d => d.Count).ToArray();
            Assert.That(sizes, Is.EqualTo(new[] { GraphLimits.MaxDeltaRecords, GraphLimits.MaxDeltaRecords, 2 * nodes - 2 * GraphLimits.MaxDeltaRecords }));
            var upserts = AllDeltaRecords(_writer, _root).Where(r => r.Op == GraphDeltaOps.UpsertNode).Select(r => r.Node!.Uid).ToList();
            Assert.That(upserts, Is.EqualTo(Enumerable.Range(0, nodes).Select(i => "l" + i).ToList()), "the nodes keep their order across files");
            Assert.That(ReadDelta(1).Select(r => r.Op).Distinct(), Is.EqualTo(new[] { GraphDeltaOps.UpsertNode, GraphDeltaOps.ReplaceOutEdges }), "each file keeps the op order");
        }

        [Test]
        public async Task Pump_Split_KeepsElementGroupsWhole_CatchUpAppliesEveryFileInOrder()
        {
            PublishGeneration();
            _journal.RecordModified("host", new long[] { 1 });
            const int elements = 20000; // element (3 records) + one connector (2) = 5 records each, after a level (2): 100,002 records
            _source.OnRead = (doc, ids, sink) =>
            {
                sink.WriteNode(new GraphNode { Key = GraphKeys.NodeKey(doc, "L1"), Kind = GraphNodeKinds.Level, Document = doc, Uid = "L1", Name = "L1" }, -1);
                // the level shifts every cut by 2 records: a cut by size alone would fall between an element and its connector
                for (var i = 0; i < elements; i++)
                {
                    var uid = "e" + i;
                    sink.WriteNode(Elem(doc, uid), -1);
                    sink.WriteNode(Conn(doc, uid, 1), -1);
                }
            };
            var store = new GraphStore();
            var loader = new GraphLoader(_root, store, null);
            Assert.That((await loader.CatchUpAsync()).LoadedFullGeneration, Is.True);

            Assert.That(_pump.Pump(5000), Is.EqualTo(elements * 5 + 2));

            Assert.That(_writer.LastDeltaSeq, Is.EqualTo(3));
            var fileOf = new Dictionary<string, long>(StringComparer.Ordinal);
            for (long seq = 1; seq <= 3; seq++)
            {
                var recs = ReadDelta(seq);
                Assert.That(recs.Count, Is.LessThanOrEqualTo(GraphLimits.MaxDeltaRecords));
                var ranks = recs.Select(r => Array.IndexOf(new[] { GraphDeltaOps.UpsertNode, GraphDeltaOps.PruneChildren, GraphDeltaOps.ReplaceOutEdges }, r.Op)).ToList();
                Assert.That(ranks, Is.Ordered, "each file keeps upserts, prunes, replace-out-edges");
                foreach (var r in recs.Where(x => x.Op == GraphDeltaOps.UpsertNode)) fileOf[r.Node!.Key] = seq;
                foreach (var p in recs.Where(x => x.Op == GraphDeltaOps.PruneChildren))
                {
                    Assert.That(fileOf[p.Key!], Is.EqualTo(seq), "the prune is in the file of its element");
                    foreach (var k in p.Keep!) Assert.That(fileOf[k], Is.EqualTo(seq), "and so is every connector it keeps");
                }
            }

            var result = await loader.CatchUpAsync();
            Assert.That(result.Error, Is.Null);
            Assert.That(result.AppliedDeltas, Is.EqualTo(3));
            Assert.That(loader.LastAppliedSeq, Is.EqualTo(3));
            Assert.That(Read(store, s => s.CountsByKind().NodesByKind[GraphNodeKinds.Connector]), Is.EqualTo(elements));
        }

        [Test]
        public async Task Pump_Split_NeverSeparatesGroupsLinkedByAnEdge()
        {
            PublishGeneration();
            _journal.RecordModified("host", new long[] { 1 });
            const int pairs = 7000;
            // a level (2 records), then pairs a_k (element + connector = 5 records) and b_k (element = 3) with a_k -> b_k:
            // 6249 pairs end at 49,994 records, so a plain cut by size would fall between a_6249 and b_6249
            _source.OnRead = (doc, ids, sink) =>
            {
                sink.WriteNode(new GraphNode { Key = GraphKeys.NodeKey(doc, "L1"), Kind = GraphNodeKinds.Level, Document = doc, Uid = "L1", Name = "L1" }, -1);
                for (var k = 0; k < pairs; k++)
                {
                    sink.WriteNode(Elem(doc, "a" + k), -1);
                    sink.WriteNode(Conn(doc, "a" + k, 1), -1);
                    sink.WriteNode(Elem(doc, "b" + k), -1);
                    sink.WriteEdge(Edge(GraphEdgeKinds.HostedOn, GraphKeys.NodeKey(doc, "a" + k), GraphKeys.NodeKey(doc, "b" + k)), GraphNodeKinds.Element, GraphNodeKinds.Element);
                }
            };

            Assert.That(_pump.Pump(5000), Is.EqualTo(2 + pairs * 8));

            Assert.That(_writer.LastDeltaSeq, Is.EqualTo(2));
            var fileOf = new Dictionary<string, long>(StringComparer.Ordinal);
            for (long seq = 1; seq <= 2; seq++)
            {
                foreach (var r in ReadDelta(seq).Where(x => x.Op == GraphDeltaOps.UpsertNode)) fileOf[r.Node!.Key] = seq;
            }
            for (var k = 0; k < pairs; k++)
            {
                Assert.That(fileOf["host|b" + k], Is.EqualTo(fileOf["host|a" + k]), "pair " + k + " was split across files");
            }
            Assert.That(fileOf["host|a" + (pairs - 1)], Is.EqualTo(2L));
            Assert.That(ReadDelta(1).Count, Is.LessThanOrEqualTo(GraphLimits.MaxDeltaRecords));

            var store = new GraphStore();
            await ApplyAsync(store, ReadDelta(1)); // the store refuses an edge toward a node that does not exist yet
            await ApplyAsync(store, ReadDelta(2));
            Assert.That(Read(store, s => s.CountsByKind().EdgesByKind[GraphEdgeKinds.HostedOn]), Is.EqualTo(pairs));
        }

        [Test]
        public void Ctor_NullArguments_Throw()
        {
            Assert.Throws<ArgumentNullException>(() => new DeltaPump(null!, _writer, () => _source, () => false));
            Assert.Throws<ArgumentNullException>(() => new DeltaPump(_journal, null!, () => _source, () => false));
            Assert.Throws<ArgumentNullException>(() => new DeltaPump(_journal, _writer, null!, () => false));
            Assert.Throws<ArgumentNullException>(() => new DeltaPump(_journal, _writer, () => _source, null!));
        }
    }
}
