using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using RvtDevHarness.Core.Graph;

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
                GraphDeltaOps.ReplaceOutEdges, GraphDeltaOps.ReplaceOutEdges,
            }));
            Assert.That(written, Is.EqualTo(4));
            Assert.That(recs[0].Node!.Key, Is.EqualTo("host|u11"));
            Assert.That(recs[1].Node!.Key, Is.EqualTo("host|u12"));
            Assert.That(recs[2].From, Is.EqualTo("host|u11"));
            Assert.That(recs[2].Edges!.Count, Is.EqualTo(1));
            Assert.That(recs[3].From, Is.EqualTo("host|u12"));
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

            Assert.That(_pump.Pump(1000), Is.EqualTo(2));

            var recs = ReadDelta(1);
            Assert.That(recs.Select(r => r.Op), Is.EqualTo(new[] { GraphDeltaOps.UpsertNode, GraphDeltaOps.ReplaceOutEdges }));
            Assert.That(recs[1].Edges, Is.Empty);
        }

        [Test]
        public void Pump_RecordOrder_ReplaceDocument_Deletes_Upserts_ReplaceOutEdges()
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
            var order = new[] { GraphDeltaOps.ReplaceDocument, GraphDeltaOps.DeleteNode, GraphDeltaOps.UpsertNode, GraphDeltaOps.ReplaceOutEdges };
            var ranks = ops.Select(o => Array.IndexOf(order, o)).ToList();
            Assert.That(ranks.All(r => r >= 0), Is.True);
            Assert.That(ranks, Is.Ordered, "records must be grouped replace-document, deletes, upserts, replace-out-edges: " + string.Join(",", ops));
            Assert.That(ops.Count(o => o == GraphDeltaOps.ReplaceDocument), Is.EqualTo(1));
            Assert.That(ops.Count(o => o == GraphDeltaOps.DeleteNode), Is.EqualTo(1));
            Assert.That(ops.Count(o => o == GraphDeltaOps.UpsertNode), Is.EqualTo(2));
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

            Assert.That(_pump.Pump(1000), Is.EqualTo(2));

            var recs = ReadDelta(1);
            Assert.That(recs.Count(r => r.Op == GraphDeltaOps.UpsertNode), Is.EqualTo(1), "one upsert per key");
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

            Assert.That(written, Is.EqualTo(2));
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
                GraphDeltaOps.DeleteNode, GraphDeltaOps.UpsertNode, GraphDeltaOps.ReplaceOutEdges,
            }));
            Assert.That(written, Is.EqualTo(3));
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
            Assert.That(written, Is.EqualTo(DeltaPump.ReadBatch * 2), "100 upserts + 100 empty replace-out-edges");
            Assert.That(_pump.LastError, Is.Null);
            Assert.That(ReadDelta(1).Count, Is.EqualTo(DeltaPump.ReadBatch * 2));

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
            Assert.That(written, Is.EqualTo(DeltaPump.ReadBatch * 2));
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
