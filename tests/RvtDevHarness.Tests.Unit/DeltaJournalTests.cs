using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using RvtDevHarness.Core.Graph;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// WP-KG.5a: the pending-change journal. Revit-free (plain ids and uid strings); the Core source is
    /// link-compiled into this project. What these pin down: the per-(document,id) coalescing table, the
    /// 50,000-id collapse, that a failed pump can put a drained batch back without clobbering newer
    /// events, and that a status reader on another thread never sees a torn state.
    /// </summary>
    [TestFixture]
    public class DeltaJournalTests
    {
        private const string Doc = "docA";

        private static DeltaJournal Enabled()
        {
            return new DeltaJournal { Enabled = true };
        }

        private static void Apply(DeltaJournal j, string doc, string what, long id)
        {
            switch (what)
            {
                case "none": break;
                case "added": j.RecordAdded(doc, new[] { id }); break;
                case "modified": j.RecordModified(doc, new[] { id }); break;
                case "deleted": j.RecordDeleted(doc, new[] { id }); break;
                default: throw new ArgumentException(what);
            }
        }

        // current state is reached by one event from "none": A = added, M = modified, D = deleted.
        private static string FirstEventFor(string state)
        {
            switch (state)
            {
                case "none": return "none";
                case "A": return "added";
                case "M": return "modified";
                case "D": return "deleted";
                default: throw new ArgumentException(state);
            }
        }

        private static string Outcome(JournalBatch b, long id)
        {
            var d = b.Documents.SingleOrDefault(x => x.DocumentKey == Doc);
            if (d == null) return "none";
            if (d.Upserts.Contains(id)) return "upsert";
            if (d.Deletes.Any(x => x.Key == id)) return "delete";
            return "none";
        }

        // ---- the table ----------------------------------------------------------------------------------

        [TestCase("none", "added", "upsert")]
        [TestCase("none", "modified", "upsert")]
        [TestCase("none", "deleted", "delete")]
        [TestCase("A", "added", "upsert")]
        [TestCase("A", "modified", "upsert")]
        [TestCase("A", "deleted", "none")]
        [TestCase("M", "added", "upsert")]
        [TestCase("M", "modified", "upsert")]
        [TestCase("M", "deleted", "delete")]
        [TestCase("D", "added", "upsert")]
        [TestCase("D", "modified", "delete")]
        [TestCase("D", "deleted", "delete")]
        public void Coalescing_Table(string current, string evt, string expected)
        {
            var j = Enabled();
            Apply(j, Doc, FirstEventFor(current), 7);
            Apply(j, Doc, evt, 7);

            var batch = j.Drain(100);

            Assert.That(Outcome(batch, 7), Is.EqualTo(expected));
            if (expected == "none")
            {
                Assert.That(batch.Documents, Is.Empty, "A + deleted must drain nothing at all");
                Assert.That(j.PendingIdCount, Is.EqualTo(0));
            }
        }

        // The table cells whose result is "A" or "M" both drain as an upsert; a follow-up delete tells them
        // apart (A + deleted = drop, M + deleted = delete).
        [TestCase("none", "added", false)]
        [TestCase("none", "modified", true)]
        [TestCase("A", "added", false)]
        [TestCase("A", "modified", false)]
        [TestCase("M", "added", true)]
        [TestCase("M", "modified", true)]
        [TestCase("D", "added", true)]
        public void Coalescing_AddedStaysDistinctFromModified(string current, string evt, bool deleteSurvives)
        {
            var j = Enabled();
            Apply(j, Doc, FirstEventFor(current), 7);
            Apply(j, Doc, evt, 7);
            j.RecordDeleted(Doc, new long[] { 7 });

            var batch = j.Drain(100);

            Assert.That(Outcome(batch, 7), Is.EqualTo(deleteSurvives ? "delete" : "none"));
        }

        [Test]
        public void Drain_UidFromMap_NullWhenUnknown()
        {
            var j = Enabled();
            j.SetUid(Doc, 5, "uid-5");
            j.RecordDeleted(Doc, new long[] { 5, 6 });
            j.RecordAdded(Doc, new long[] { 9 });
            j.RecordModified(Doc, new long[] { 8 });

            Assert.That(j.TryGetUid(Doc, 5, out var uid), Is.True);
            Assert.That(uid, Is.EqualTo("uid-5"));
            Assert.That(j.TryGetUid(Doc, 6, out _), Is.False);
            Assert.That(j.TryGetUid("other", 5, out _), Is.False);

            var batch = j.Drain(100);

            Assert.That(batch.Documents, Has.Count.EqualTo(1));
            var d = batch.Documents[0];
            Assert.That(d.ReplaceDocument, Is.False);
            Assert.That(d.Upserts, Is.EqualTo(new long[] { 8, 9 }), "ascending within a document");
            Assert.That(d.Deletes.Select(x => x.Key), Is.EqualTo(new long[] { 5, 6 }));
            Assert.That(d.Deletes[0].Value, Is.EqualTo("uid-5"));
            Assert.That(d.Deletes[1].Value, Is.Null);
        }

        [Test]
        public void Drain_IsDestructive_AndOrdersDocumentsOrdinally()
        {
            var j = Enabled();
            j.RecordModified("b", new long[] { 1 });
            j.RecordModified("B", new long[] { 1 });
            j.RecordModified("a", new long[] { 1 });

            var batch = j.Drain(100);

            Assert.That(batch.Documents.Select(x => x.DocumentKey), Is.EqualTo(new[] { "B", "a", "b" }));
            Assert.That(j.PendingIdCount, Is.EqualTo(0));
            Assert.That(j.Drain(100).Documents, Is.Empty);
        }

        [Test]
        public void Drain_HonoursMaxIds_LeavesTheRest()
        {
            var j = Enabled();
            j.RecordModified(Doc, new long[] { 1, 2, 3, 4, 5 });

            var first = j.Drain(2);
            Assert.That(first.Documents.Single().Upserts, Is.EqualTo(new long[] { 1, 2 }));
            Assert.That(j.PendingIdCount, Is.EqualTo(3));

            var rest = j.Drain(100);
            Assert.That(rest.Documents.Single().Upserts, Is.EqualTo(new long[] { 3, 4, 5 }));
        }

        [Test]
        public void Drain_NonPositiveMax_Throws()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => Enabled().Drain(0));
        }

        // ---- bound --------------------------------------------------------------------------------------

        [Test]
        public void Bound_CollapsesToReplaceDocument()
        {
            var j = Enabled();
            j.SetUid(Doc, 1, "keep-me");

            j.RecordAdded(Doc, Distinct(DeltaJournal.MaxPendingPerDocument + 1));

            Assert.That(j.PendingIdCount, Is.EqualTo(1), "a collapsed document counts 1");
            // further records for it are ignored until drained
            j.RecordModified(Doc, new long[] { 999999 });
            Assert.That(j.PendingIdCount, Is.EqualTo(1));

            var batch = j.Drain(10);
            var d = batch.Documents.Single();
            Assert.That(d.ReplaceDocument, Is.True);
            Assert.That(d.Upserts, Is.Empty);
            Assert.That(d.Deletes, Is.Empty);
            Assert.That(j.PendingIdCount, Is.EqualTo(0));
            Assert.That(j.TryGetUid(Doc, 1, out var uid), Is.True, "the uid map of a collapsed document is kept");
            Assert.That(uid, Is.EqualTo("keep-me"));

            // draining clears the state: recording works again
            j.RecordModified(Doc, new long[] { 5 });
            Assert.That(j.Drain(10).Documents.Single().Upserts, Is.EqualTo(new long[] { 5 }));
        }

        [Test]
        public void Bound_ExactlyMax_DoesNotCollapse()
        {
            var j = Enabled();

            j.RecordAdded(Doc, Distinct(DeltaJournal.MaxPendingPerDocument));

            Assert.That(j.PendingIdCount, Is.EqualTo(DeltaJournal.MaxPendingPerDocument));
            // an existing id re-recorded does not grow the set
            j.RecordModified(Doc, new long[] { 1 });
            Assert.That(j.PendingIdCount, Is.EqualTo(DeltaJournal.MaxPendingPerDocument));
            var d = j.Drain(DeltaJournal.MaxPendingPerDocument + 10).Documents.Single();
            Assert.That(d.ReplaceDocument, Is.False);
            Assert.That(d.Upserts, Has.Count.EqualTo(DeltaJournal.MaxPendingPerDocument));
        }

        [Test]
        public void Bound_PerDocument()
        {
            var j = Enabled();
            j.RecordAdded("big", Distinct(DeltaJournal.MaxPendingPerDocument + 1));
            j.RecordAdded("small", new long[] { 1, 2, 3 });

            Assert.That(j.PendingIdCount, Is.EqualTo(1 + 3));
            var batch = j.Drain(100);

            var big = batch.Documents.Single(x => x.DocumentKey == "big");
            var small = batch.Documents.Single(x => x.DocumentKey == "small");
            Assert.That(big.ReplaceDocument, Is.True);
            Assert.That(small.ReplaceDocument, Is.False);
            Assert.That(small.Upserts, Is.EqualTo(new long[] { 1, 2, 3 }));
        }

        private static IEnumerable<long> Distinct(int count)
        {
            for (long i = 1; i <= count; i++) yield return i;
        }

        // ---- enabled flag -------------------------------------------------------------------------------

        [Test]
        public void Disabled_RecordsNothing()
        {
            var j = new DeltaJournal();
            Assert.That(j.Enabled, Is.False);

            j.RecordAdded(Doc, new long[] { 1 });
            j.RecordModified(Doc, new long[] { 2 });
            j.RecordDeleted(Doc, new long[] { 3 });

            Assert.That(j.PendingIdCount, Is.EqualTo(0));
            Assert.That(j.Drain(10).Documents, Is.Empty);

            j.Enabled = true;
            j.RecordAdded(Doc, new long[] { 1 });
            Assert.That(j.PendingIdCount, Is.EqualTo(1));
        }

        // ---- requeue / rebuild flag ---------------------------------------------------------------------

        [Test]
        public void Requeue_RestoresBatch()
        {
            var j = Enabled();
            j.SetUid(Doc, 3, "u3");
            j.RecordAdded(Doc, new long[] { 1 });
            j.RecordModified(Doc, new long[] { 2 });
            j.RecordDeleted(Doc, new long[] { 3 });
            j.RecordAdded("collapsed", Distinct(DeltaJournal.MaxPendingPerDocument + 1));
            var batch = j.Drain(1000);
            Assert.That(j.PendingIdCount, Is.EqualTo(0));

            j.Requeue(batch);

            Assert.That(j.PendingIdCount, Is.EqualTo(3 + 1));
            var again = j.Drain(1000);
            var d = again.Documents.Single(x => x.DocumentKey == Doc);
            Assert.That(d.Upserts, Is.EqualTo(new long[] { 1, 2 }));
            Assert.That(d.Deletes.Single().Key, Is.EqualTo(3));
            Assert.That(d.Deletes.Single().Value, Is.EqualTo("u3"));
            Assert.That(again.Documents.Single(x => x.DocumentKey == "collapsed").ReplaceDocument, Is.True);
        }

        [Test]
        public void Requeue_NeverOverridesANewerEvent()
        {
            var j = Enabled();
            j.RecordDeleted(Doc, new long[] { 1 });
            j.RecordModified(Doc, new long[] { 2 });
            var batch = j.Drain(100);

            // after the drain: id 1 comes back (undo), id 2 is deleted
            j.RecordModified(Doc, new long[] { 1 });
            j.RecordDeleted(Doc, new long[] { 2 });
            j.Requeue(batch);

            var d = j.Drain(100).Documents.Single();
            Assert.That(d.Upserts, Is.EqualTo(new long[] { 1 }), "the older delete of 1 must not beat the newer modify");
            Assert.That(d.Deletes.Select(x => x.Key), Is.EqualTo(new long[] { 2 }), "the older modify of 2 must not beat the newer delete");
        }

        [Test]
        public void MarkNeedsRebuild_DropsPendingAndFlags()
        {
            var j = Enabled();
            j.SetUid(Doc, 1, "u1");
            j.RecordModified(Doc, new long[] { 1, 2 });
            j.RecordModified("other", new long[] { 1 });

            j.MarkNeedsRebuild(Doc);

            Assert.That(j.NeedsRebuild, Is.EqualTo(new[] { Doc }));
            Assert.That(j.PendingIdCount, Is.EqualTo(1));
            var batch = j.Drain(100);
            Assert.That(batch.Documents.Select(x => x.DocumentKey), Is.EqualTo(new[] { "other" }));

            // the returned list is a snapshot copy
            var snapshot = j.NeedsRebuild;
            j.MarkNeedsRebuild("zzz");
            Assert.That(snapshot, Has.Count.EqualTo(1));
            Assert.That(j.NeedsRebuild, Is.EqualTo(new[] { Doc, "zzz" }));
        }

        [Test]
        public void ForgetIds_ForgetDocument_Clear()
        {
            var j = Enabled();
            j.SetUid(Doc, 1, "u1");
            j.SetUid(Doc, 2, "u2");
            j.SetUid("b", 1, "bu1");

            j.ForgetIds(Doc, new long[] { 1 });
            Assert.That(j.TryGetUid(Doc, 1, out _), Is.False);
            Assert.That(j.TryGetUid(Doc, 2, out _), Is.True);

            j.RecordModified(Doc, new long[] { 5 });
            j.MarkNeedsRebuild(Doc);
            j.RecordModified(Doc, new long[] { 6 });
            j.ForgetDocument(Doc);
            Assert.That(j.TryGetUid(Doc, 2, out _), Is.False);
            Assert.That(j.TryGetUid("b", 1, out _), Is.True);
            Assert.That(j.PendingIdCount, Is.EqualTo(0));
            Assert.That(j.NeedsRebuild, Is.Empty);

            j.RecordModified("b", new long[] { 1 });
            j.MarkNeedsRebuild("c");
            j.Clear();
            Assert.That(j.PendingIdCount, Is.EqualTo(0));
            Assert.That(j.NeedsRebuild, Is.Empty);
            Assert.That(j.TryGetUid("b", 1, out _), Is.False);
        }

        [Test]
        public void EmptyDocumentKey_Throws()
        {
            var j = Enabled();
            Assert.Throws<ArgumentException>(() => j.RecordAdded("", new long[] { 1 }));
            Assert.Throws<ArgumentException>(() => j.RecordModified(null!, new long[] { 1 }));
            Assert.Throws<ArgumentException>(() => j.RecordDeleted("", new long[] { 1 }));
            Assert.Throws<ArgumentException>(() => j.SetUid("", 1, "u"));
            Assert.Throws<ArgumentException>(() => j.TryGetUid("", 1, out _));
            Assert.Throws<ArgumentException>(() => j.ForgetIds("", new long[] { 1 }));
            Assert.Throws<ArgumentException>(() => j.MarkNeedsRebuild(""));
            Assert.Throws<ArgumentException>(() => j.ForgetDocument(""));
        }

        // ---- concurrency --------------------------------------------------------------------------------

        [Test]
        public void Concurrent_RecordDrainStatus_NoException()
        {
            const int threads = 4;
            const int perThread = 10000;
            var j = Enabled();
            var drained = new List<long>();
            var stop = false;
            var errors = new List<Exception>();

            var reader = new Thread(() =>
            {
                try
                {
                    while (!Volatile.Read(ref stop))
                    {
                        var n = j.PendingIdCount;
                        var r = j.NeedsRebuild;
                        if (n < 0 || r == null) throw new InvalidOperationException("torn read");
                    }
                }
                catch (Exception ex) { lock (errors) errors.Add(ex); }
            });
            var drainer = new Thread(() =>
            {
                try
                {
                    while (!Volatile.Read(ref stop))
                    {
                        var b = j.Drain(500);
                        foreach (var d in b.Documents)
                        {
                            Assert.That(d.ReplaceDocument, Is.False);
                            lock (drained) drained.AddRange(d.Upserts);
                        }
                    }
                }
                catch (Exception ex) { lock (errors) errors.Add(ex); }
            });
            reader.Start();
            drainer.Start();

            var writers = new Task[threads];
            for (var t = 0; t < threads; t++)
            {
                var offset = (long)t * perThread;
                writers[t] = Task.Factory.StartNew(() =>
                {
                    for (var i = 1; i <= perThread; i++)
                    {
                        // one id at a time, mixing the two upsert events: all of them end as upserts
                        if (i % 2 == 0) j.RecordModified(Doc, new[] { offset + i });
                        else j.RecordAdded(Doc, new[] { offset + i });
                    }
                }, TaskCreationOptions.LongRunning);
            }
            Task.WaitAll(writers);
            Volatile.Write(ref stop, true);
            reader.Join();
            drainer.Join();

            Assert.That(errors, Is.Empty);
            JournalBatch last;
            while ((last = j.Drain(500)).Documents.Count > 0)
            {
                foreach (var d in last.Documents)
                {
                    Assert.That(d.ReplaceDocument, Is.False);
                    drained.AddRange(d.Upserts);
                }
            }

            var expected = new HashSet<long>();
            for (var t = 0; t < threads; t++)
                for (var i = 1; i <= perThread; i++)
                    expected.Add((long)t * perThread + i);
            Assert.That(drained, Has.Count.EqualTo(expected.Count), "no id drained twice or lost");
            Assert.That(new HashSet<long>(drained).SetEquals(expected), Is.True);
            Assert.That(j.PendingIdCount, Is.EqualTo(0));
        }

        // ---- KG.5a audit fix F2: caller enumerables are copied before the lock --------------------------

        private static IEnumerable<long> LazyIdsThatReadStatusOnAnotherThread(DeltaJournal j, Action<bool> report)
        {
            var task = Task.Run(() => j.PendingIdCount);
            report(task.Wait(2000));
            yield return 1;
        }

        [Test]
        public void RecordAdded_LazyEnumerable_IsNotEnumeratedUnderTheLock()
        {
            var j = Enabled();
            bool completed = false;
            j.RecordAdded(Doc, LazyIdsThatReadStatusOnAnotherThread(j, ok => completed = ok));
            Assert.That(completed, Is.True, "status read on another thread must not wait on the journal lock held by Record*");
            Assert.That(j.PendingIdCount, Is.EqualTo(1));
        }

        [Test]
        public void ForgetIds_LazyEnumerable_IsNotEnumeratedUnderTheLock()
        {
            var j = Enabled();
            j.SetUid(Doc, 1, "u1");
            bool completed = false;
            j.ForgetIds(Doc, LazyIdsThatReadStatusOnAnotherThread(j, ok => completed = ok));
            Assert.That(completed, Is.True);
            string uid;
            Assert.That(j.TryGetUid(Doc, 1, out uid), Is.False);
        }
    }
}
