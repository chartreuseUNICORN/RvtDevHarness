using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using RvtDevHarness.Core.Graph;
using RvtDevHarness.Graph;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// WP-KG.6b: <see cref="GraphChangeRelay"/> (the Revit-free half of the change sink),
    /// <see cref="CompositeAppEventSink"/> and <see cref="SwitchableAppEventSink"/>. The relay runs over a real
    /// <see cref="GraphOps"/> with a <see cref="ScriptedDispatcher"/> and a <see cref="FakeGraphSource"/> (both
    /// from the KG.5 tests), after a build ran to idle so the journal is enabled, the host document is tracked
    /// and a generation exists. Every file test uses a fresh temp root. The Revit adapter
    /// (GraphAppEventSink) and the HarnessCore wiring cannot be unit-tested: they need Revit.
    /// </summary>
    [TestFixture]
    public class GraphChangeRelayTests
    {
        private string _root = "";
        private ManualResetEventSlim _release = null!;
        private readonly List<GraphOps> _started = new List<GraphOps>();

        private sealed class Rig
        {
            public GraphOps Ops = null!;
            public ScriptedDispatcher Dispatcher = null!;
            public FakeGraphSource Source = null!;
            public DeltaJournal Journal = null!;
            public BatchWriter? Writer;
            public GraphChangeRelay Relay = null!;
        }

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "rvtharness-kg6b-" + Guid.NewGuid().ToString("N"));
            _release = new ManualResetEventSlim(false);
            _started.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            _release.Set();
            foreach (var ops in _started) ops.Shutdown(3000);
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

        private Rig NewRig(bool built)
        {
            var rig = new Rig
            {
                Dispatcher = new ScriptedDispatcher(),
                Source = new FakeGraphSource { OnExtractChunk = WritingChunk },
                Journal = new DeltaJournal(),
            };
            var captured = rig;
            rig.Ops = new GraphOps(
                rig.Dispatcher,
                () =>
                {
                    captured.Writer = new BatchWriter(_root);
                    return captured.Writer;
                },
                rig.Journal,
                new GraphBuildOptions { BusyBackoffMs = 1 });
            rig.Ops.Source = rig.Source;
            _started.Add(rig.Ops);
            rig.Relay = new GraphChangeRelay(rig.Ops);
            if (built) BuildToIdle(rig);
            return rig;
        }

        private static void BuildToIdle(Rig rig)
        {
            rig.Ops.Build("core.graph.build");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (rig.Ops.IsBuilding || rig.Ops.Pump == null)
            {
                if (sw.ElapsedMilliseconds > 5000) Assert.Fail("the build did not reach idle");
                Thread.Sleep(5);
            }
        }

        private static long[] Ids(params long[] ids)
        {
            return ids;
        }

        private List<GraphDeltaRecord> ReadDelta(Rig rig, long seq)
        {
            var path = Path.Combine(_root, GraphBatchFormat.GenerationDirName(rig.Writer!.CurrentGeneration()), GraphBatchFormat.DeltaFileName(seq));
            using (var r = new StreamReader(path))
            {
                return GraphBatchReader.ReadDeltas(r).ToList();
            }
        }

        private sealed class RecordingSink : IHarnessAppEventSink
        {
            public int Opened, Closing, Changed, Idle, WantsReads;
            public bool Wants;
            public bool ThrowAll;

            public bool WantsIdle
            {
                get
                {
                    WantsReads++;
                    if (ThrowAll) throw new InvalidOperationException("wants");
                    return Wants;
                }
            }

            public void OnDocumentOpened(object document)
            {
                Opened++;
                if (ThrowAll) throw new InvalidOperationException("opened");
            }

            public void OnDocumentClosing(object document)
            {
                Closing++;
                if (ThrowAll) throw new InvalidOperationException("closing");
            }

            public void OnDocumentChanged(object document, object eventArgs)
            {
                Changed++;
                if (ThrowAll) throw new InvalidOperationException("changed");
            }

            public void OnIdle(int budgetMs)
            {
                Idle++;
                if (ThrowAll) throw new InvalidOperationException("idle");
            }
        }

        // ---- construction -------------------------------------------------------------------------------

        [Test]
        public void Ctor_Null_Throws()
        {
            Assert.Throws<ArgumentNullException>(() => new GraphChangeRelay(null!));
        }

        // ---- Record ---------------------------------------------------------------------------------------

        [Test]
        public void Record_Committed_MapsToJournal()
        {
            var rig = NewRig(true);
            rig.Journal.SetUid("host", 3, "u3");
            Assert.That(rig.Relay.Enabled, Is.True);

            rig.Relay.Record("host", GraphChangeKind.Committed, Ids(1), Ids(2), Ids(3));

            var batch = rig.Journal.Drain(100);
            Assert.That(batch.Documents, Has.Count.EqualTo(1));
            var doc = batch.Documents[0];
            Assert.That(doc.DocumentKey, Is.EqualTo("host"));
            Assert.That(doc.Upserts, Is.EqualTo(new long[] { 1, 2 }), "added and modified drain as upserts");
            Assert.That(doc.Deletes, Has.Count.EqualTo(1));
            Assert.That(doc.Deletes[0].Key, Is.EqualTo(3));
            Assert.That(doc.Deletes[0].Value, Is.EqualTo("u3"), "a delete carries the uid the map knew");
        }

        [Test]
        public void Record_Undone_And_Redone_AreRereads()
        {
            var rig = NewRig(true);
            rig.Journal.SetUid("host", 5, "u5");
            rig.Journal.RecordDeleted("host", Ids(5));

            // An undo of the delete re-adds the element: Revit reports it as ADDED. D + added = modified: a re-read.
            rig.Relay.Record("host", GraphChangeKind.Undone, Ids(5, 6), new long[0], new long[0]);

            var first = rig.Journal.Drain(100).Documents[0];
            Assert.That(first.Upserts, Is.EqualTo(new long[] { 5, 6 }), "the pending delete became an upsert, the unseen id too");
            Assert.That(first.Deletes, Is.Empty);

            // Redo of an add-then-delete history: ALL three sets are re-reads, even the deleted one.
            rig.Relay.Record("host", GraphChangeKind.Redone, Ids(7), Ids(8), Ids(9));
            var second = rig.Journal.Drain(100).Documents[0];
            Assert.That(second.Upserts, Is.EqualTo(new long[] { 7, 8, 9 }));
            Assert.That(second.Deletes, Is.Empty, "a redo never records a delete directly; the pump turns a missing element into one");
        }

        [Test]
        public void Record_RolledBack_IsReread_NeverADelete()
        {
            // KG.6b audit F1: a dry run (PreviewSandbox, PySandbox) lets the inner transaction COMMIT inside a
            // kernel group and then rolls the group back. The commit deleted 7 and added 100; the rollback event
            // reports 7 as ADDED and 100 as DELETED. The rollback is a re-read, never a delete.
            var rig = NewRig(true);
            rig.Journal.SetUid("host", 7, "u7");
            rig.Source.Missing.Add(100);

            rig.Relay.Record("host", GraphChangeKind.Committed, Ids(100), Ids(), Ids(7));
            rig.Relay.Record("host", GraphChangeKind.RolledBack, Ids(7), Ids(), Ids(100));

            var written = rig.Relay.Idle(25);

            Assert.That(written, Is.GreaterThan(0));
            var recs = ReadDelta(rig, 1);
            Assert.That(recs.Any(r => r.Op == GraphDeltaOps.DeleteNode), Is.False, "element 7 still exists: no delete-node");
            Assert.That(recs.Where(r => r.Op == GraphDeltaOps.UpsertNode).Select(r => r.Node!.Key), Is.EqualTo(new[] { "host|u7" }), "7 is re-read; 100 is gone and was never written");
        }

        [Test]
        public void Record_RolledBack_PendingDeleteBecomesUpsert()
        {
            // Journal level: a pending delete plus a rollback that reports the id as added is a re-read, like Undone.
            var rig = NewRig(true);
            rig.Journal.SetUid("host", 7, "u7");
            rig.Relay.Record("host", GraphChangeKind.Committed, Ids(), Ids(), Ids(7));

            rig.Relay.Record("host", GraphChangeKind.RolledBack, Ids(7), Ids(8), Ids(9));

            var doc = rig.Journal.Drain(100).Documents[0];
            Assert.That(doc.Upserts, Is.EqualTo(new long[] { 7, 8, 9 }), "all three sets are re-reads");
            Assert.That(doc.Deletes, Is.Empty);
        }

        [Test]
        public void Record_RolledBack_AddedThenMissing_WritesNothing()
        {
            // Committed{added 100} then a rollback that makes 100 vanish: the source reports it missing and the
            // pump has no uid for it, so there is nothing to write and nothing to delete.
            var rig = NewRig(true);
            rig.Source.Missing.Add(100);

            rig.Relay.Record("host", GraphChangeKind.Committed, Ids(100), Ids(), Ids());
            rig.Relay.Record("host", GraphChangeKind.RolledBack, Ids(), Ids(), Ids(100));

            var written = rig.Relay.Idle(25);

            Assert.That(written, Is.Zero);
            var gen = Path.Combine(_root, GraphBatchFormat.GenerationDirName(rig.Writer!.CurrentGeneration()));
            Assert.That(Directory.GetFiles(gen, "delta-*"), Is.Empty, "no delta file for a pump with nothing to write");
            Assert.That(rig.Journal.PendingIdCount, Is.Zero);
        }

        [Test]
        public void KindFromOperationName_Table()
        {
            Assert.That(GraphChangeRelay.KindFromOperationName("TransactionCommitted"), Is.EqualTo(GraphChangeKind.Committed));
            Assert.That(GraphChangeRelay.KindFromOperationName("TransactionUndone"), Is.EqualTo(GraphChangeKind.Undone));
            Assert.That(GraphChangeRelay.KindFromOperationName("TransactionRedone"), Is.EqualTo(GraphChangeKind.Redone));
            Assert.That(GraphChangeRelay.KindFromOperationName("TransactionRolledBack"), Is.EqualTo(GraphChangeKind.RolledBack));
            Assert.That(GraphChangeRelay.KindFromOperationName("TransactionGroupRolledBack"), Is.EqualTo(GraphChangeKind.RolledBack));

            Assert.That(GraphChangeRelay.KindFromOperationName(null), Is.Null);
            Assert.That(GraphChangeRelay.KindFromOperationName(""), Is.Null);
            Assert.That(GraphChangeRelay.KindFromOperationName("TransactionGroupCommitted"), Is.Null, "an unknown (newer) operation is not a model change");
            Assert.That(GraphChangeRelay.KindFromOperationName("transactioncommitted"), Is.Null, "exact and case-sensitive: it is an enum member name");
            Assert.That(GraphChangeRelay.KindFromOperationName(" TransactionCommitted"), Is.Null);
            Assert.That(GraphChangeRelay.KindFromOperationName("99"), Is.Null, "an undefined enum value prints as a number");
        }

        [Test]
        public void IsTracked_TruthTable_NeverThrows()
        {
            var built = NewRig(true);
            Assert.That(built.Relay.IsTracked("host"), Is.True);
            Assert.That(built.Relay.IsTracked("other"), Is.False, "an unrelated open document");
            Assert.That(built.Relay.IsTracked(null!), Is.False);
            Assert.That(built.Relay.IsTracked(""), Is.False);

            var notBuilt = NewRig(false);
            Assert.That(notBuilt.Relay.IsTracked("host"), Is.False, "nothing is tracked before a build");
        }

        [Test]
        public void SwallowedFaults_RelayCountsNotedFaults()
        {
            var rig = NewRig(true);
            Assert.That(rig.Relay.SwallowedFaults, Is.Zero);

            // The Revit adapter reports its own swallowed faults here (it cannot be unit-tested); a clean call counts none.
            rig.Relay.Record("host", GraphChangeKind.Committed, Ids(1), Ids(), Ids());
            Assert.That(rig.Relay.Idle(25), Is.GreaterThan(0));
            Assert.That(rig.Relay.SwallowedFaults, Is.Zero, "no fault, no count");

            rig.Relay.NoteFault();
            rig.Relay.NoteFault();

            Assert.That(rig.Relay.SwallowedFaults, Is.EqualTo(2));
        }

        [Test]
        public void Record_UntrackedDocument_Ignored()
        {
            var rig = NewRig(true);

            rig.Relay.Record("other", GraphChangeKind.Committed, Ids(1), Ids(2), Ids(3));

            Assert.That(rig.Journal.PendingIdCount, Is.Zero);
        }

        [Test]
        public void Record_Disabled_NoOp()
        {
            var rig = NewRig(false);
            Assert.That(rig.Journal.Enabled, Is.False);
            Assert.That(rig.Relay.Enabled, Is.False);

            Assert.DoesNotThrow(() => rig.Relay.Record("host", GraphChangeKind.Committed, Ids(1), Ids(2), Ids(3)));

            Assert.That(rig.Journal.PendingIdCount, Is.Zero);
        }

        [Test]
        public void Record_NegativeIds_Skipped()
        {
            var rig = NewRig(true);

            rig.Relay.Record("host", GraphChangeKind.Committed, Ids(-1, 4), Ids(-2), Ids(-3, 5));

            var doc = rig.Journal.Drain(100).Documents[0];
            Assert.That(doc.Upserts, Is.EqualTo(new long[] { 4 }));
            Assert.That(doc.Deletes.Select(d => d.Key), Is.EqualTo(new long[] { 5 }));
        }

        [Test]
        public void Record_NullArguments_NeverThrow()
        {
            var rig = NewRig(true);

            Assert.DoesNotThrow(() => rig.Relay.Record(null!, GraphChangeKind.Committed, Ids(1), Ids(2), Ids(3)));
            Assert.DoesNotThrow(() => rig.Relay.Record("", GraphChangeKind.Committed, Ids(1), Ids(2), Ids(3)));
            Assert.DoesNotThrow(() => rig.Relay.Record("host", GraphChangeKind.Committed, null!, null!, null!));
            Assert.DoesNotThrow(() => rig.Relay.Record("host", (GraphChangeKind)99, Ids(1), Ids(2), Ids(3)));
            Assert.That(rig.Journal.PendingIdCount, Is.Zero, "nothing valid was recorded");
        }

        // ---- DocumentClosing ------------------------------------------------------------------------------

        [Test]
        public void DocumentClosing_FlagsNeedsRebuild()
        {
            var rig = NewRig(true);
            rig.Relay.Record("host", GraphChangeKind.Committed, Ids(1), Ids(2), Ids(3));
            Assert.That(rig.Journal.PendingIdCount, Is.EqualTo(3));

            rig.Relay.DocumentClosing("other");
            Assert.That(rig.Journal.NeedsRebuild, Is.Empty, "an untracked document is ignored");

            rig.Relay.DocumentClosing("host");

            Assert.That(rig.Journal.NeedsRebuild, Is.EqualTo(new[] { "host" }));
            Assert.That(rig.Journal.PendingIdCount, Is.Zero, "its pending ids are dropped");
        }

        [Test]
        public void DocumentClosing_NullOrDisabled_NoOp()
        {
            var rig = NewRig(false);

            Assert.DoesNotThrow(() => rig.Relay.DocumentClosing("host"));
            Assert.DoesNotThrow(() => rig.Relay.DocumentClosing(null!));
            Assert.DoesNotThrow(() => rig.Relay.DocumentClosing(""));

            Assert.That(rig.Journal.NeedsRebuild, Is.Empty);
        }

        // ---- WantsIdle / PumpBudget -------------------------------------------------------------------------

        [Test]
        public void WantsIdle_TruthTable()
        {
            var disabled = NewRig(false);
            disabled.Journal.RecordModified("host", Ids(1)); // a no-op while disabled
            Assert.That(disabled.Relay.WantsIdle, Is.False, "disabled");

            var empty = NewRig(true);
            Assert.That(empty.Relay.WantsIdle, Is.False, "nothing pending");

            var ready = NewRig(true);
            ready.Relay.Record("host", GraphChangeKind.Committed, Ids(1), Ids(), Ids());
            Assert.That(ready.Relay.WantsIdle, Is.True, "pending, built, source attached");

            ready.Ops.Source = null;
            Assert.That(ready.Relay.WantsIdle, Is.False, "no source");

            var building = NewRig(false);
            var entered = new ManualResetEventSlim(false);
            building.Source.OnExtractChunk = (cursor, sink, budget) =>
            {
                entered.Set();
                _release.Wait(10000);
                return WritingChunk(cursor, sink, budget);
            };
            building.Ops.Build("core.graph.build");
            Assert.That(entered.Wait(5000), Is.True);
            building.Relay.Record("host", GraphChangeKind.Committed, Ids(1), Ids(), Ids());
            Assert.That(building.Journal.PendingIdCount, Is.EqualTo(1));
            Assert.That(building.Ops.IsBuilding, Is.True);
            Assert.That(building.Relay.WantsIdle, Is.False, "a build is running");
            _release.Set();
        }

        [Test]
        public void PumpBudget_Table()
        {
            Assert.That(GraphChangeRelay.PumpBudget(25), Is.EqualTo(20));
            Assert.That(GraphChangeRelay.PumpBudget(10), Is.EqualTo(5));
            Assert.That(GraphChangeRelay.PumpBudget(6), Is.EqualTo(1));
            Assert.That(GraphChangeRelay.PumpBudget(5), Is.EqualTo(1));
            Assert.That(GraphChangeRelay.PumpBudget(0), Is.EqualTo(1));
            Assert.That(GraphChangeRelay.PumpBudget(-3), Is.EqualTo(1));
            Assert.That(GraphChangeRelay.PumpBudget(100), Is.EqualTo(20));
        }

        // ---- Idle ------------------------------------------------------------------------------------------

        [Test]
        public void Idle_WritesDeltaFile()
        {
            var rig = NewRig(true);
            rig.Relay.Record("host", GraphChangeKind.Committed, Ids(11), Ids(12), Ids());

            var written = rig.Relay.Idle(25);

            Assert.That(written, Is.GreaterThan(0));
            var gen = Path.Combine(_root, GraphBatchFormat.GenerationDirName(rig.Writer!.CurrentGeneration()));
            var files = Directory.GetFiles(gen, "delta-*").Select(Path.GetFileName).ToArray();
            Assert.That(files, Is.EqualTo(new[] { "delta-00000001.ndjson" }));
            var recs = ReadDelta(rig, 1);
            Assert.That(recs.Count, Is.EqualTo(written));
            Assert.That(recs.Where(r => r.Op == GraphDeltaOps.UpsertNode).Select(r => r.Node!.Key), Is.EqualTo(new[] { "host|u11", "host|u12" }));
            Assert.That(rig.Journal.PendingIdCount, Is.Zero);
        }

        [Test]
        public void Idle_NoPump_ReturnsZero()
        {
            var rig = NewRig(false);
            Assert.That(rig.Ops.Pump, Is.Null);

            Assert.That(rig.Relay.Idle(25), Is.Zero);
        }

        [Test]
        public void Idle_NeverThrows_WhenSourceThrows()
        {
            var rig = NewRig(true);
            rig.Source.ThrowOnRead = new InvalidOperationException("boom");
            rig.Relay.Record("host", GraphChangeKind.Committed, Ids(11), Ids(), Ids());

            var written = 0;
            Assert.DoesNotThrow(() => written = rig.Relay.Idle(25));

            Assert.That(written, Is.Zero);
            Assert.That(rig.Ops.Pump!.LastError, Is.EqualTo("boom"));
        }

        [Test]
        public void Idle_AfterSourceDetached_ReadsNothing()
        {
            // KG.5b audit decision: once the source is detached (GraphOps.Shutdown clears it) the pump's source
            // delegate yields null, so a late idle slot reads no Revit object and writes no file.
            var rig = NewRig(true);
            rig.Relay.Record("host", GraphChangeKind.Committed, Ids(11), Ids(), Ids());
            rig.Ops.Source = null;

            Assert.That(rig.Relay.WantsIdle, Is.False);
            Assert.That(rig.Relay.Idle(25), Is.Zero);
            Assert.That(rig.Source.ReadCalls, Is.Zero);
        }

        // ---- CompositeAppEventSink ----------------------------------------------------------------------------

        [Test]
        public void Composite_ForwardsEveryChild_SwallowsChildThrow()
        {
            var bad = new RecordingSink { ThrowAll = true, Wants = true };
            var good = new RecordingSink { Wants = true };
            var composite = new CompositeAppEventSink(bad, good);
            var doc = new object();

            Assert.DoesNotThrow(() => composite.OnDocumentOpened(doc));
            Assert.DoesNotThrow(() => composite.OnDocumentClosing(doc));
            Assert.DoesNotThrow(() => composite.OnDocumentChanged(doc, new object()));
            Assert.DoesNotThrow(() => composite.OnIdle(10));

            Assert.That(good.Opened, Is.EqualTo(1));
            Assert.That(good.Closing, Is.EqualTo(1));
            Assert.That(good.Changed, Is.EqualTo(1));
            Assert.That(good.Idle, Is.EqualTo(1), "the failing child did not block the next one");
            Assert.That(bad.Opened, Is.EqualTo(1));
            Assert.That(bad.Closing, Is.EqualTo(1));
            Assert.That(bad.Changed, Is.EqualTo(1));
        }

        [Test]
        public void Composite_CountsSwallowedFaults()
        {
            var composite = new CompositeAppEventSink(new RecordingSink { ThrowAll = true, Wants = true }, new RecordingSink());
            Assert.That(composite.SwallowedFaults, Is.Zero);

            composite.OnDocumentOpened(new object());
            Assert.That(composite.SwallowedFaults, Is.EqualTo(1));
            composite.OnDocumentClosing(new object());
            composite.OnDocumentChanged(new object(), new object());
            Assert.That(composite.SwallowedFaults, Is.EqualTo(3));

            // The throwing child's WantsIdle read throws: one swallow, and its OnIdle is then not called.
            composite.OnIdle(10);
            Assert.That(composite.SwallowedFaults, Is.EqualTo(4));
            Assert.That(composite.WantsIdle, Is.False);
            Assert.That(composite.SwallowedFaults, Is.EqualTo(5));
        }

        [Test]
        public void Composite_WantsIdle_Any_And_OnIdle_OnlyWanting()
        {
            var quiet = new RecordingSink { Wants = false };
            var wanting = new RecordingSink { Wants = true };
            var bad = new RecordingSink { ThrowAll = true };

            Assert.That(new CompositeAppEventSink().WantsIdle, Is.False, "no children");
            Assert.That(new CompositeAppEventSink(quiet).WantsIdle, Is.False);
            Assert.That(new CompositeAppEventSink(bad).WantsIdle, Is.False, "a throwing child counts as not wanting");
            Assert.That(new CompositeAppEventSink(quiet, bad, wanting).WantsIdle, Is.True);

            var composite = new CompositeAppEventSink(quiet, bad, wanting);
            composite.OnIdle(10);

            Assert.That(quiet.Idle, Is.Zero, "OnIdle only to children that want it");
            Assert.That(bad.Idle, Is.Zero);
            Assert.That(wanting.Idle, Is.EqualTo(1));
        }

        [Test]
        public void Composite_NullChildren_Tolerated()
        {
            var good = new RecordingSink { Wants = true };
            var composite = new CompositeAppEventSink(null!, good);

            Assert.DoesNotThrow(() => composite.OnDocumentOpened(new object()));
            Assert.That(composite.WantsIdle, Is.True);
            Assert.That(good.Opened, Is.EqualTo(1));
            Assert.DoesNotThrow(() => new CompositeAppEventSink((IHarnessAppEventSink[])null!).OnIdle(1));
        }

        // ---- SwitchableAppEventSink ----------------------------------------------------------------------------

        [Test]
        public void Switchable_NullTarget_NoOp_Then_Forwards()
        {
            var slot = new SwitchableAppEventSink();
            var target = new RecordingSink { Wants = true };

            Assert.That(slot.Target, Is.Null);
            Assert.That(slot.WantsIdle, Is.False);
            Assert.DoesNotThrow(() => slot.OnDocumentOpened(new object()));
            Assert.DoesNotThrow(() => slot.OnDocumentClosing(new object()));
            Assert.DoesNotThrow(() => slot.OnDocumentChanged(new object(), new object()));
            Assert.DoesNotThrow(() => slot.OnIdle(10));

            slot.Target = target;
            Assert.That(slot.WantsIdle, Is.True);
            slot.OnDocumentOpened(new object());
            slot.OnDocumentClosing(new object());
            slot.OnDocumentChanged(new object(), new object());
            slot.OnIdle(10);
            Assert.That(target.Opened, Is.EqualTo(1));
            Assert.That(target.Closing, Is.EqualTo(1));
            Assert.That(target.Changed, Is.EqualTo(1));
            Assert.That(target.Idle, Is.EqualTo(1));

            slot.Target = null;
            slot.OnIdle(10);
            Assert.That(target.Idle, Is.EqualTo(1), "a cleared slot forwards nothing");
            Assert.That(slot.WantsIdle, Is.False);
        }

        [Test]
        public void Switchable_TargetThrows_Swallowed()
        {
            var slot = new SwitchableAppEventSink { Target = new RecordingSink { ThrowAll = true } };

            Assert.That(slot.WantsIdle, Is.False);
            Assert.DoesNotThrow(() => slot.OnDocumentOpened(new object()));
            Assert.DoesNotThrow(() => slot.OnDocumentClosing(new object()));
            Assert.DoesNotThrow(() => slot.OnDocumentChanged(new object(), new object()));
            Assert.DoesNotThrow(() => slot.OnIdle(10));
        }

        [Test]
        public void Switchable_CountsSwallowedFaults()
        {
            var slot = new SwitchableAppEventSink();
            slot.OnIdle(10);
            Assert.That(slot.SwallowedFaults, Is.Zero, "a null target is a no-op, not a fault");

            slot.Target = new RecordingSink { ThrowAll = true };
            slot.OnDocumentOpened(new object());
            slot.OnDocumentClosing(new object());
            slot.OnDocumentChanged(new object(), new object());
            slot.OnIdle(10);
            Assert.That(slot.WantsIdle, Is.False);

            Assert.That(slot.SwallowedFaults, Is.EqualTo(5));
        }
    }
}
