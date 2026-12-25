using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using RvtDevHarness.Core.Graph;
using RvtDevHarness.Graph;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The graph loader (WP-KG.2b): catch-up from real BatchWriter generations and deltas into a GraphStore,
    /// plus the bounded line reader it reads every batch file through. Every test uses its own temp root.
    /// </summary>
    [TestFixture]
    public class GraphLoaderTests
    {
        private string _tmp = "";
        private string _root = "";
        private string _snap = "";

        [SetUp]
        public void SetUp()
        {
            _tmp = Path.Combine(Path.GetTempPath(), "rvtgraph-" + Guid.NewGuid());
            Directory.CreateDirectory(_tmp);
            _root = Path.Combine(_tmp, "graph");
            _snap = Path.Combine(_tmp, "snapshot.bin");
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                Directory.Delete(_tmp, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        // ---- fixtures ----------------------------------------------------------------------------------

        private static string Key(string uid) => GraphKeys.NodeKey("d1", uid);

        private static GraphNode N(string uid, string kind, string name, string? category = null, GraphBbox? bbox = null)
        {
            return new GraphNode
            {
                Key = Key(uid),
                Kind = kind,
                Document = "d1",
                Uid = uid,
                Name = name,
                Category = category,
                Bbox = bbox,
                Props = new Dictionary<string, object?>(),
            };
        }

        private sealed class Built
        {
            public readonly List<GraphNode> Nodes = new List<GraphNode>();
            public readonly List<(GraphEdge Edge, string FromKind, string ToKind)> Edges = new List<(GraphEdge, string, string)>();
            public IReadOnlyList<GraphEdge> EdgeList => Edges.Select(e => e.Edge).ToList();
        }

        /// <summary>
        /// document d1, level L1, then per prefix i in 1..3: element, one connector, and the in-model, on-level and
        /// has-connector edges. 8 nodes (1 document, 1 level, 3 element, 3 connector) and 9 edges.
        /// </summary>
        private static Built Build(string prefix = "E", string name = "Duct")
        {
            var b = new Built();
            b.Nodes.Add(N(GraphKeys.DocumentUid, GraphNodeKinds.Document, "Doc One"));
            b.Nodes.Add(N("L1", GraphNodeKinds.Level, "Level 1"));
            for (var i = 1; i <= 3; i++)
            {
                var uid = prefix + i;
                var conn = GraphKeys.ConnectorUid(uid, 1);
                b.Nodes.Add(N(uid, GraphNodeKinds.Element, name + " " + i, "Ducts", new GraphBbox(i, i, i, i + 1, i + 1, i + 1)));
                b.Nodes.Add(N(conn, GraphNodeKinds.Connector, "Conn " + uid));
                b.Edges.Add((new GraphEdge(GraphEdgeKinds.InModel, Key(uid), Key(GraphKeys.DocumentUid)), GraphNodeKinds.Element, GraphNodeKinds.Document));
                b.Edges.Add((new GraphEdge(GraphEdgeKinds.OnLevel, Key(uid), Key("L1")), GraphNodeKinds.Element, GraphNodeKinds.Level));
                b.Edges.Add((new GraphEdge(GraphEdgeKinds.HasConnector, Key(uid), Key(conn)), GraphNodeKinds.Element, GraphNodeKinds.Connector));
            }

            return b;
        }

        private static long Publish(BatchWriter w, int second, string prefix = "E", string name = "Duct", Action<Built>? tweak = null)
        {
            var b = Build(prefix, name);
            tweak?.Invoke(b);
            using (var g = w.BeginGeneration())
            {
                foreach (var n in b.Nodes) g.WriteNode(n, -1);
                foreach (var e in b.Edges) g.WriteEdge(e.Edge, e.FromKind, e.ToKind);
                g.Complete(new List<GraphDocumentInfo> { new GraphDocumentInfo("d1", "Doc One", false) },
                    new DateTime(2026, 1, 1, 0, 0, second, DateTimeKind.Utc));
                return g.Generation;
            }
        }

        private static GraphDeltaRecord Up(string uid, string name = "n") =>
            GraphDeltaRecord.UpsertNode(N(uid, GraphNodeKinds.Element, name, "Ducts"));

        private static long Delta(BatchWriter w, params GraphDeltaRecord[] records) => w.WriteDelta(records);

        private GraphLoader NewLoader(GraphStore store, bool snapshot = false) =>
            new GraphLoader(_root, store, snapshot ? _snap : null);

        // magic(4) + version(4) + generation(8) precede lastDeltaSeq.
        private static void ForgeLastDeltaSeq(string snapshotPath, long seq)
        {
            var bytes = File.ReadAllBytes(snapshotPath);
            BitConverter.GetBytes(seq).CopyTo(bytes, 16);
            File.WriteAllBytes(snapshotPath, bytes);
        }

        private string GenDir(long gen) => Path.Combine(_root, "gen-" + gen);

        private static T Read<T>(GraphStore s, Func<GraphStore, T> f)
        {
            using (s.Lease.AcquireReadAsync().GetAwaiter().GetResult())
            {
                return f(s);
            }
        }

        private static bool Has(GraphStore s, string uid) => Read(s, st => st.GetByKey(Key(uid)) != null);

        private static string? NameOf(GraphStore s, string uid) => Read(s, st => st.GetByKey(Key(uid))?.Name);

        private static long Count(GraphStore s, string kind) => Read(s, st => st.CountsByKind().NodesByKind[kind]);

        private static long EdgeCount(GraphStore s, string kind) => Read(s, st => st.CountsByKind().EdgesByKind[kind]);

        private string ManifestPath(long gen) => Path.Combine(GenDir(gen), GraphBatchFormat.ManifestFileName);

        private GraphManifest ReadManifest(long gen) => GraphBatchFormat.DecodeManifest(File.ReadAllText(ManifestPath(gen)));

        private void WriteManifest(long gen, GraphManifest m) =>
            File.WriteAllText(ManifestPath(gen), GraphBatchFormat.EncodeManifest(m) + "\n");

        // ---- loader ------------------------------------------------------------------------------------

        [Test]
        public async Task FullLoad_CountsMatchManifest()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            var store = new GraphStore();
            var loader = NewLoader(store);

            var r = await loader.CatchUpAsync();

            Assert.That(r.Error, Is.Null);
            Assert.That(r.LoadedFullGeneration, Is.True);
            Assert.That(r.LoadedFromSnapshot, Is.False);
            Assert.That(r.MoreDeltasPending, Is.False);
            Assert.That(r.Generation, Is.EqualTo(1));
            Assert.That(r.AppliedDeltas, Is.EqualTo(0));
            Assert.That(loader.LoadedGeneration, Is.EqualTo(1));
            Assert.That(loader.LastAppliedSeq, Is.EqualTo(0));
            Assert.That(Count(store, GraphNodeKinds.Document), Is.EqualTo(1));
            Assert.That(Count(store, GraphNodeKinds.Level), Is.EqualTo(1));
            Assert.That(Count(store, GraphNodeKinds.Element), Is.EqualTo(3));
            Assert.That(Count(store, GraphNodeKinds.Connector), Is.EqualTo(3));
            Assert.That(EdgeCount(store, GraphEdgeKinds.InModel), Is.EqualTo(3));
            Assert.That(EdgeCount(store, GraphEdgeKinds.OnLevel), Is.EqualTo(3));
            Assert.That(EdgeCount(store, GraphEdgeKinds.HasConnector), Is.EqualTo(3));
            Assert.That(NameOf(store, "E2"), Is.EqualTo("Duct 2"));
            Assert.That(store.Generation, Is.EqualTo(1));
        }

        [Test]
        public async Task NoRoot_NothingToDo()
        {
            var store = new GraphStore();
            var loader = NewLoader(store);

            var r = await loader.CatchUpAsync();

            Assert.That(r.Error, Is.Null);
            Assert.That(r.Generation, Is.EqualTo(-1));
            Assert.That(r.LoadedFullGeneration, Is.False);
            Assert.That(store.Generation, Is.EqualTo(0));
            Assert.That(Directory.Exists(_root), Is.False, "the loader must not create the root");
        }

        [Test]
        public async Task TornManifest_Ignored_StoreUntouched()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            var store = new GraphStore();
            var loader = NewLoader(store);
            Assert.That((await loader.CatchUpAsync()).Error, Is.Null);
            var storeGen = store.Generation;

            Publish(w, 2, "F");
            var text = File.ReadAllText(ManifestPath(2));
            File.WriteAllText(ManifestPath(2), text.Substring(0, text.Length / 2));

            var r = await loader.CatchUpAsync();

            Assert.That(r.Error, Does.StartWith("manifest invalid"));
            Assert.That(r.LoadedFullGeneration, Is.False);
            Assert.That(store.Generation, Is.EqualTo(storeGen));
            Assert.That(loader.LoadedGeneration, Is.EqualTo(1));
            Assert.That(Has(store, "E1"), Is.True, "no fallback and no change: gen-1 data stays");
            Assert.That(Has(store, "F1"), Is.False);
        }

        [Test]
        public async Task GenWithoutManifest_SkippedForOlder()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            var w2 = new BatchWriter(_root);
            var open = w2.BeginGeneration(); // gen-2, no manifest yet
            try
            {
                File.WriteAllText(Path.Combine(GenDir(2), "manifest.json.tmp"), "{}");
                File.WriteAllText(Path.Combine(GenDir(1), "delta-00000001.ndjson.tmp"), "garbage");
                foreach (var name in new[] { "gen-007", "GEN-9", "gen-x", "gen-" })
                {
                    var dir = Path.Combine(_root, name);
                    Directory.CreateDirectory(dir);
                    File.Copy(ManifestPath(1), Path.Combine(dir, "manifest.json"));
                }

                var store = new GraphStore();
                var r = await NewLoader(store).CatchUpAsync();

                Assert.That(r.Error, Is.Null);
                Assert.That(r.LoadedFullGeneration, Is.True);
                Assert.That(r.Generation, Is.EqualTo(1));
                Assert.That(r.AppliedDeltas, Is.EqualTo(0));
                Assert.That(Has(store, "E1"), Is.True);
            }
            finally
            {
                open.Dispose();
            }
        }

        [Test]
        public async Task CountMismatch_Refused_Remembered()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            var m = ReadManifest(1);
            m.NodeCounts[GraphNodeKinds.Element] += 1;
            WriteManifest(1, m);

            var store = new GraphStore();
            var loader = NewLoader(store);
            var reads = new List<long>();
            loader.BeforeDataRead = g => reads.Add(g);

            var r1 = await loader.CatchUpAsync();
            Assert.That(r1.Error, Does.Contain("count mismatch"));
            Assert.That(r1.LoadedFullGeneration, Is.False);
            Assert.That(store.Generation, Is.EqualTo(0));
            Assert.That(reads.Count, Is.EqualTo(1));

            var r2 = await loader.CatchUpAsync();
            Assert.That(r2.Error, Is.EqualTo(r1.Error));
            Assert.That(reads.Count, Is.EqualTo(1), "a remembered refusal is not reread");
            Assert.That(store.Generation, Is.EqualTo(0));

            // a newer valid generation loads
            Publish(w, 2, "F");
            var r3 = await loader.CatchUpAsync();
            Assert.That(r3.Error, Is.Null);
            Assert.That(r3.LoadedFullGeneration, Is.True);
            Assert.That(r3.Generation, Is.EqualTo(2));
            Assert.That(reads.Count, Is.EqualTo(2));
            Assert.That(Has(store, "F1"), Is.True);

            // a node file that lost a line (manifest says 3, file has 2)
            Publish(w, 3, "G");
            var nodesFile = Path.Combine(GenDir(3), "nodes.element.ndjson");
            var lines = File.ReadAllLines(nodesFile);
            File.WriteAllLines(nodesFile, lines.Take(lines.Length - 1));
            var storeGen = store.Generation;

            var r4 = await loader.CatchUpAsync();
            Assert.That(r4.Error, Does.Contain("count mismatch"));
            Assert.That(r4.Error, Does.Contain("nodes.element.ndjson"));
            Assert.That(store.Generation, Is.EqualTo(storeGen));
            Assert.That(Has(store, "F1"), Is.True);
            Assert.That(Has(store, "G1"), Is.False);
        }

        [Test]
        public async Task CountMismatch_MoreThanManifest_Refused()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            var m = ReadManifest(1);
            m.NodeCounts[GraphNodeKinds.Element] -= 1;
            m.EdgeCounts["edges.in-model.element.document.ndjson"] += 1; // and an edge file with too few lines
            WriteManifest(1, m);

            var store = new GraphStore();
            var r = await NewLoader(store).CatchUpAsync();

            Assert.That(r.Error, Does.Contain("count mismatch"));
            Assert.That(r.Error, Does.Contain("nodes.element.ndjson"));
            Assert.That(store.Generation, Is.EqualTo(0));
        }

        [TestCase("dup")]
        [TestCase("dangling")]
        public async Task StoreRefusesLoad_SurfacedAsError_AndRemembered(string variant)
        {
            var w = new BatchWriter(_root);
            Publish(w, 1, tweak: b =>
            {
                if (variant == "dup")
                    b.Nodes.Add(N("E1", GraphNodeKinds.Element, "again", "Ducts"));
                else
                    b.Edges.Add((new GraphEdge(GraphEdgeKinds.InModel, Key("E1"), Key("nope")), GraphNodeKinds.Element, GraphNodeKinds.Document));
            });
            var store = new GraphStore();
            var loader = NewLoader(store);
            var reads = 0;
            loader.BeforeDataRead = _ => reads++;

            var r1 = await loader.CatchUpAsync();
            Assert.That(r1.Error, Does.StartWith("load refused: "));
            Assert.That(r1.Error, Does.Contain(variant == "dup" ? "duplicate-key" : "dangling-edge"));
            Assert.That(r1.LoadedFullGeneration, Is.False);
            Assert.That(store.Generation, Is.EqualTo(0));
            Assert.That(loader.LoadedGeneration, Is.EqualTo(-1));

            var r2 = await loader.CatchUpAsync();
            Assert.That(r2.Error, Is.EqualTo(r1.Error));
            Assert.That(reads, Is.EqualTo(1));
        }

        [Test]
        public async Task Deltas_ApplyInOrder()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            var store = new GraphStore();
            var loader = NewLoader(store);
            Assert.That((await loader.CatchUpAsync()).LoadedFullGeneration, Is.True);

            Delta(w, Up("E4", "Duct Four"));
            Delta(w, GraphDeltaRecord.ReplaceOutEdges(Key("E1"),
                new[] { new GraphEdge(GraphEdgeKinds.InModel, Key("E1"), Key(GraphKeys.DocumentUid)) }));
            Delta(w, GraphDeltaRecord.DeleteNode(Key("E2")));

            var r = await loader.CatchUpAsync();

            Assert.That(r.Error, Is.Null);
            Assert.That(r.AppliedDeltas, Is.EqualTo(3));
            Assert.That(r.LoadedFullGeneration, Is.False);
            Assert.That(loader.LastAppliedSeq, Is.EqualTo(3));
            Assert.That(NameOf(store, "E4"), Is.EqualTo("Duct Four"));
            Assert.That(Read(store, s => s.Neighbours(Key("E1"), null, EdgeDirection.Out).TotalCount), Is.EqualTo(1));
            Assert.That(Has(store, "E2"), Is.False);
            Assert.That(Has(store, GraphKeys.ConnectorUid("E2", 1)), Is.False, "delete cascades to the connector");

            var idle = await loader.CatchUpAsync();
            Assert.That(idle.AppliedDeltas, Is.EqualTo(0));
            Assert.That(idle.Error, Is.Null);
            Assert.That(loader.LastAppliedSeq, Is.EqualTo(3));
        }

        [Test]
        public async Task Delta_Gap_StopsThenContinues()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            Delta(w, Up("N1"));
            Delta(w, Up("N2"));
            Delta(w, Up("N3"));
            var held = Path.Combine(_tmp, "held.ndjson");
            File.Move(Path.Combine(GenDir(1), "delta-00000002.ndjson"), held);

            var store = new GraphStore();
            var loader = NewLoader(store);
            var r1 = await loader.CatchUpAsync();

            Assert.That(r1.Error, Is.Null);
            Assert.That(r1.AppliedDeltas, Is.EqualTo(1));
            Assert.That(loader.LastAppliedSeq, Is.EqualTo(1));
            Assert.That(Has(store, "N1"), Is.True);
            Assert.That(Has(store, "N3"), Is.False, "a gap is never skipped");

            File.Move(held, Path.Combine(GenDir(1), "delta-00000002.ndjson"));
            var r2 = await loader.CatchUpAsync();

            Assert.That(r2.Error, Is.Null);
            Assert.That(r2.AppliedDeltas, Is.EqualTo(2));
            Assert.That(loader.LastAppliedSeq, Is.EqualTo(3));
            Assert.That(Has(store, "N2"), Is.True);
            Assert.That(Has(store, "N3"), Is.True);
        }

        [Test]
        public async Task Delta_Refused_DoesNotAdvance()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            Delta(w, Up("N1"));
            Delta(w, GraphDeltaRecord.ReplaceOutEdges("d1|nope", new List<GraphEdge>()));
            Delta(w, Up("N3"));

            var store = new GraphStore();
            var loader = NewLoader(store);
            var r1 = await loader.CatchUpAsync();

            Assert.That(r1.LoadedFullGeneration, Is.True);
            Assert.That(r1.AppliedDeltas, Is.EqualTo(1));
            Assert.That(r1.Error, Does.Contain("delta 2 refused"));
            Assert.That(r1.Error, Does.Contain("unknown-key"));
            Assert.That(loader.LastAppliedSeq, Is.EqualTo(1));
            Assert.That(Has(store, "N1"), Is.True);
            Assert.That(Has(store, "N3"), Is.False);

            var r2 = await loader.CatchUpAsync();
            Assert.That(r2.Error, Is.EqualTo(r1.Error));
            Assert.That(r2.AppliedDeltas, Is.EqualTo(0));
            Assert.That(loader.LastAppliedSeq, Is.EqualTo(1));
            Assert.That(Has(store, "N3"), Is.False);
        }

        [Test]
        public async Task Delta_Undecodable_StopsAtIt()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            Delta(w, Up("N1"));
            Delta(w, Up("N2"));
            Delta(w, Up("N3"));
            File.WriteAllText(Path.Combine(GenDir(1), "delta-00000002.ndjson"), "this is not json\n");

            var store = new GraphStore();
            var loader = NewLoader(store);
            var r = await loader.CatchUpAsync();

            Assert.That(r.AppliedDeltas, Is.EqualTo(1));
            Assert.That(r.Error, Is.Not.Null);
            Assert.That(r.Error, Does.Contain("delta-00000002.ndjson"));
            Assert.That(loader.LastAppliedSeq, Is.EqualTo(1));
            Assert.That(Has(store, "N1"), Is.True);
            Assert.That(Has(store, "N2"), Is.False);
            Assert.That(Has(store, "N3"), Is.False);
        }

        [Test]
        public async Task NewGeneration_ResetsSeq()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            Delta(w, Up("N1"));
            Delta(w, Up("N2"));
            var store = new GraphStore();
            var loader = NewLoader(store);
            var r1 = await loader.CatchUpAsync();
            Assert.That(r1.AppliedDeltas, Is.EqualTo(2));
            Assert.That(loader.LastAppliedSeq, Is.EqualTo(2));

            Publish(w, 2, "F");
            Delta(w, Up("G1"));
            var r2 = await loader.CatchUpAsync();

            Assert.That(r2.Error, Is.Null);
            Assert.That(r2.LoadedFullGeneration, Is.True);
            Assert.That(r2.Generation, Is.EqualTo(2));
            Assert.That(r2.AppliedDeltas, Is.EqualTo(1));
            Assert.That(loader.LastAppliedSeq, Is.EqualTo(1));
            Assert.That(Has(store, "E1"), Is.False, "old-only node is gone");
            Assert.That(Has(store, "N1"), Is.False, "gen-1's deltas are not replayed");
            Assert.That(Has(store, "N2"), Is.False);
            Assert.That(Has(store, "F1"), Is.True);
            Assert.That(Has(store, "G1"), Is.True);
        }

        [Test]
        public async Task ReplaceDocument_ExposesStale()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            Delta(w, GraphDeltaRecord.ReplaceDocument("d1"));
            var store = new GraphStore();
            var loader = NewLoader(store);

            var r = await loader.CatchUpAsync();

            Assert.That(r.Error, Is.Null);
            Assert.That(r.AppliedDeltas, Is.EqualTo(1));
            Assert.That(r.StaleDocuments, Does.Contain("d1"));
            Assert.That(Read(store, s => s.IsDocumentStale("d1")), Is.True);

            var idle = await loader.CatchUpAsync();
            Assert.That(idle.AppliedDeltas, Is.EqualTo(0));
            Assert.That(idle.StaleDocuments, Does.Contain("d1"));
        }

        [Test]
        public async Task PrunedMidRead_RetriesOnce()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            Publish(w, 2, "F");
            var store = new GraphStore();
            var loader = NewLoader(store);
            var first = true;
            loader.BeforeDataRead = g =>
            {
                if (!first) return;
                first = false;
                Publish(w, 3, "H"); // prunes gen-1
                Directory.Delete(GenDir(g), true); // and the writer then removes the generation being loaded
            };

            var r = await loader.CatchUpAsync();

            Assert.That(r.Error, Is.Null);
            Assert.That(r.Generation, Is.EqualTo(3));
            Assert.That(r.LoadedFullGeneration, Is.True);
            Assert.That(Has(store, "H1"), Is.True);
            Assert.That(Has(store, "F1"), Is.False);
            Assert.That(Has(store, "E1"), Is.False);
        }

        [Test]
        public async Task PrunedMidRead_NoOtherGeneration_ReportsPruned()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            var store = new GraphStore();
            var loader = NewLoader(store);
            loader.BeforeDataRead = g =>
            {
                if (Directory.Exists(GenDir(g))) Directory.Delete(GenDir(g), true);
            };

            var r = await loader.CatchUpAsync();

            Assert.That(r.Error, Does.Contain("pruned"));
            Assert.That(r.LoadedFullGeneration, Is.False);
            Assert.That(store.Generation, Is.EqualTo(0));

            // not remembered as a refusal: with nothing left the next call is simply idle
            var r2 = await loader.CatchUpAsync();
            Assert.That(r2.Error, Is.Null);
        }

        // KG.2b round 2, R2-1: a prune deletes the manifest first and leaves the directory for a moment. A missing
        // data file in that state is a prune in progress, not damage, and must not be remembered as a refusal.
        [Test]
        public async Task PrunedMidRead_ManifestGoneDirectoryKept_ReportsPruned_NotRemembered()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            var store = new GraphStore();
            var loader = NewLoader(store);
            var attempt = 0;
            loader.BeforeDataRead = g =>
            {
                attempt++;
                // The retry's probe needs the manifest, so the first attempt only loses a data file;
                // the second attempt then loses the manifest as well, with the directory still there.
                if (attempt == 1)
                {
                    File.Delete(Path.Combine(GenDir(g), GraphBatchFormat.NodeFileName(GraphNodeKinds.Element)));
                }
                else
                {
                    File.Delete(ManifestPath(g));
                }
            };

            var r = await loader.CatchUpAsync();

            Assert.That(attempt, Is.EqualTo(2));
            Assert.That(Directory.Exists(GenDir(1)), Is.True);
            Assert.That(r.Error, Does.Contain("pruned"));
            Assert.That(r.Error, Does.Not.Contain("missing file"));
            Assert.That(r.LoadedFullGeneration, Is.False);

            // not remembered: a fresh valid generation loads
            loader.BeforeDataRead = null;
            Publish(w, 2, "F");
            var r2 = await loader.CatchUpAsync();
            Assert.That(r2.Error, Is.Null);
            Assert.That(r2.Generation, Is.EqualTo(2));
            Assert.That(r2.LoadedFullGeneration, Is.True);
            Assert.That(Has(store, "F1"), Is.True);
        }

        // R2-2: a refused delta suppresses MoreDeltasPending, so a pump never spins on a refusal.
        [Test]
        public async Task DeltaBudget_RefusedDelta_NoMoreDeltasPending()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            Delta(w, Up("N1"));
            Delta(w, GraphDeltaRecord.ReplaceOutEdges("d1|nope", new List<GraphEdge>()));
            Delta(w, Up("N3"));
            var store = new GraphStore();
            var loader = NewLoader(store);
            loader.DeltaRecordBudget = 1; // files 1 and 2 are read, and file 3 exists: pending before the refusal

            var r = await loader.CatchUpAsync();

            Assert.That(r.Error, Does.Contain("delta 2 refused"));
            Assert.That(r.AppliedDeltas, Is.EqualTo(1));
            Assert.That(r.MoreDeltasPending, Is.False);
        }

        [Test]
        public async Task OverLongLine_Refused_NoOom()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            File.WriteAllText(Path.Combine(GenDir(1), "nodes.element.ndjson"), new string('x', 2 * 1024 * 1024) + "\n");
            var store = new GraphStore();
            var loader = NewLoader(store);

            var r = await loader.CatchUpAsync();

            Assert.That(r.Error, Does.Contain("line exceeds"));
            Assert.That(r.Error, Does.Contain("nodes.element.ndjson"));
            Assert.That(r.LoadedFullGeneration, Is.False);
            Assert.That(store.Generation, Is.EqualTo(0));
        }

        private sealed class InfiniteStream : Stream
        {
            public long Served;

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public override void Flush()
            {
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                for (var i = 0; i < count; i++) buffer[offset + i] = (byte)'x';
                Served += count;
                return count;
            }

            public override int Read(Span<byte> buffer)
            {
                buffer.Fill((byte)'x');
                Served += buffer.Length;
                return buffer.Length;
            }

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        [Test]
        public void BoundedLineReader_InfiniteLine_ThrowsWithBoundedRead()
        {
            var stream = new InfiniteStream();
            using (var reader = new BoundedLineReader(stream))
            {
                var ex = Assert.Throws<GraphFormatException>(() => reader.ReadLine())!;
                Assert.That(ex.Message, Does.Contain("line exceeds 1048576 bytes"));
                Assert.That(ex.LineNumber, Is.EqualTo(1));
            }

            Assert.That(stream.Served, Is.LessThanOrEqualTo(1024 * 1024 + 64 * 1024 + 4096));
        }

        [Test]
        public void BoundedLineReader_Behaviour()
        {
            BoundedLineReader Reader(byte[] bytes, int max = 100) => new BoundedLineReader(new MemoryStream(bytes), max);
            byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s);

            // \n and \r\n endings, blank lines count, unterminated tail returned, then null
            using (var r = Reader(Ascii("a\r\n\nb\nc")))
            {
                Assert.That(r.ReadLine(), Is.EqualTo("a"));
                Assert.That(r.LineNumber, Is.EqualTo(1));
                Assert.That(r.ReadLine(), Is.EqualTo(""));
                Assert.That(r.LineNumber, Is.EqualTo(2));
                Assert.That(r.ReadLine(), Is.EqualTo("b"));
                Assert.That(r.LineNumber, Is.EqualTo(3));
                Assert.That(r.ReadLine(), Is.EqualTo("c"));
                Assert.That(r.LineNumber, Is.EqualTo(4));
                Assert.That(r.ReadLine(), Is.Null);
                Assert.That(r.ReadLine(), Is.Null);
            }

            using (var r = Reader(new byte[0])) Assert.That(r.ReadLine(), Is.Null);
            using (var r = Reader(Ascii("only\n"))) { Assert.That(r.ReadLine(), Is.EqualTo("only")); Assert.That(r.ReadLine(), Is.Null); }

            // the cap: exactly the cap accepted (terminator not counted, \r\n included), cap + 1 refused
            using (var r = Reader(Ascii("12345\n12345\r\n12345"), 5))
            {
                Assert.That(r.ReadLine(), Is.EqualTo("12345"));
                Assert.That(r.ReadLine(), Is.EqualTo("12345"));
                Assert.That(r.ReadLine(), Is.EqualTo("12345"));
                Assert.That(r.ReadLine(), Is.Null);
            }

            foreach (var over in new[] { "123456\n", "123456\r\n", "123456" })
            {
                using (var r = Reader(Ascii("ok\n" + over), 5))
                {
                    Assert.That(r.ReadLine(), Is.EqualTo("ok"));
                    var ex = Assert.Throws<GraphFormatException>(() => r.ReadLine(), over)!;
                    Assert.That(ex.LineNumber, Is.EqualTo(2), over);
                    Assert.Throws<GraphFormatException>(() => r.ReadLine(), "the reader stays unusable");
                }
            }

            // F5: one trailing carriage return of an unterminated last line is stripped too
            using (var r = Reader(Ascii("a\r"))) { Assert.That(r.ReadLine(), Is.EqualTo("a")); Assert.That(r.ReadLine(), Is.Null); }
            using (var r = Reader(Ascii("x\ny\r"))) { Assert.That(r.ReadLine(), Is.EqualTo("x")); Assert.That(r.ReadLine(), Is.EqualTo("y")); }
            using (var r = Reader(Ascii("12345\r"), 5)) Assert.That(r.ReadLine(), Is.EqualTo("12345"));
            using (var r = Reader(Ascii("123456\r"), 5)) Assert.Throws<GraphFormatException>(() => r.ReadLine());

            // invalid UTF-8
            using (var r = Reader(new byte[] { 0x61, 0xFF, 0x0A }))
            {
                var ex = Assert.Throws<GraphFormatException>(() => r.ReadLine())!;
                Assert.That(ex.Message, Does.Contain("invalid UTF-8"));
            }

            // a line longer than one 64 KiB chunk, and a multi-byte character straddling the chunk boundary
            var longLine = new string('x', 70000);
            using (var r = Reader(Ascii(longLine + "\nafter\n"), 100000))
            {
                Assert.That(r.ReadLine(), Is.EqualTo(longLine));
                Assert.That(r.ReadLine(), Is.EqualTo("after"));
            }

            var straddle = new string('a', 65535) + "é☃z";
            using (var r = Reader(Encoding.UTF8.GetBytes(straddle + "\n"), 100000))
            {
                Assert.That(r.ReadLine(), Is.EqualTo(straddle));
            }

            // ctor guards, no sync reads, leaveOpen
            Assert.Throws<ArgumentNullException>(() => new BoundedLineReader(null!));
            Assert.Throws<ArgumentOutOfRangeException>(() => new BoundedLineReader(new MemoryStream(), 0));
            var ms = new MemoryStream(Ascii("x\n"));
            using (var r = new BoundedLineReader(ms, 10, leaveOpen: true))
            {
                Assert.Throws<NotSupportedException>(() => r.Read());
                Assert.Throws<NotSupportedException>(() => r.Peek());
                Assert.Throws<NotSupportedException>(() => r.ReadToEnd());
            }

            Assert.That(ms.CanRead, Is.True, "leaveOpen keeps the stream");
            var owned = new MemoryStream(Ascii("x\n"));
            new BoundedLineReader(owned).Dispose();
            Assert.That(owned.CanRead, Is.False, "otherwise Dispose closes it");
        }

        // ---- snapshot integration ----------------------------------------------------------------------

        [Test]
        public async Task Snapshot_WrittenAfterFullLoad_AndUsed()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            var store1 = new GraphStore();
            var r1 = await NewLoader(store1, snapshot: true).CatchUpAsync();
            Assert.That(r1.Error, Is.Null);
            Assert.That(r1.LoadedFromSnapshot, Is.False);
            Assert.That(File.Exists(_snap), Is.True);
            Assert.That(File.Exists(_snap + ".tmp"), Is.False);

            foreach (var f in Directory.GetFiles(GenDir(1), "nodes.*.ndjson")) File.Delete(f);
            foreach (var f in Directory.GetFiles(GenDir(1), "edges.*.ndjson")) File.Delete(f);

            var store2 = new GraphStore();
            var r2 = await NewLoader(store2, snapshot: true).CatchUpAsync();

            Assert.That(r2.Error, Is.Null);
            Assert.That(r2.LoadedFullGeneration, Is.True);
            Assert.That(r2.LoadedFromSnapshot, Is.True);
            Assert.That(Count(store2, GraphNodeKinds.Element), Is.EqualTo(3));
            Assert.That(Count(store2, GraphNodeKinds.Connector), Is.EqualTo(3));
            Assert.That(EdgeCount(store2, GraphEdgeKinds.HasConnector), Is.EqualTo(3));
            Assert.That(NameOf(store2, "E3"), Is.EqualTo("Duct 3"));
        }

        [Test]
        public async Task Snapshot_GenerationMismatch_Ignored()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            Assert.That((await NewLoader(new GraphStore(), snapshot: true).CatchUpAsync()).Error, Is.Null);
            Publish(w, 2, "F");

            var store = new GraphStore();
            var r = await NewLoader(store, snapshot: true).CatchUpAsync();

            Assert.That(r.Error, Is.Null);
            Assert.That(r.Generation, Is.EqualTo(2));
            Assert.That(r.LoadedFromSnapshot, Is.False);
            Assert.That(Has(store, "F1"), Is.True);
            var snap = GraphSnapshot.TryRead(_snap, 2, ReadManifest(2).CreatedUtc, out var reason);
            Assert.That(snap, Is.Not.Null, reason);
            Assert.That(snap!.Nodes.Count, Is.EqualTo(8));
        }

        [Test]
        public async Task Snapshot_CreatedUtcMismatch_Ignored()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            Assert.That((await NewLoader(new GraphStore(), snapshot: true).CatchUpAsync()).Error, Is.Null);
            var m = ReadManifest(1);
            m.CreatedUtc = "2026-02-02T00:00:00Z";
            WriteManifest(1, m);

            var store = new GraphStore();
            var r = await NewLoader(store, snapshot: true).CatchUpAsync();

            Assert.That(r.Error, Is.Null);
            Assert.That(r.LoadedFullGeneration, Is.True);
            Assert.That(r.LoadedFromSnapshot, Is.False);
            Assert.That(GraphSnapshot.TryRead(_snap, 1, "2026-02-02T00:00:00Z", out _), Is.Not.Null);
        }

        [TestCase("random")]
        [TestCase("truncated")]
        [TestCase("empty")]
        public async Task Snapshot_Corrupt_FallsBack(string variant)
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            Assert.That((await NewLoader(new GraphStore(), snapshot: true).CatchUpAsync()).Error, Is.Null);
            var bytes = File.ReadAllBytes(_snap);
            switch (variant)
            {
                case "random":
                    var junk = new byte[1000];
                    new Random(7).NextBytes(junk);
                    File.WriteAllBytes(_snap, junk);
                    break;
                case "truncated":
                    File.WriteAllBytes(_snap, bytes.Take(bytes.Length / 2).ToArray());
                    break;
                default:
                    File.WriteAllBytes(_snap, new byte[0]);
                    break;
            }

            var store = new GraphStore();
            var r = await NewLoader(store, snapshot: true).CatchUpAsync();

            Assert.That(r.Error, Is.Null);
            Assert.That(r.LoadedFullGeneration, Is.True);
            Assert.That(r.LoadedFromSnapshot, Is.False);
            Assert.That(Count(store, GraphNodeKinds.Element), Is.EqualTo(3));
        }

        [Test]
        public async Task Snapshot_ForgedLastSeq_FallsBackToNdjson()
        {
            // Production writes lastDeltaSeq 0. A snapshot claiming to cover delta 1 is not trusted at all.
            var w = new BatchWriter(_root);
            Publish(w, 1);
            var b = Build();
            b.Nodes.First(n => n.Key == Key("E1")).Name = "snap";
            GraphSnapshot.Write(_snap, 1, 0, ReadManifest(1).CreatedUtc, b.Nodes, b.EdgeList);
            ForgeLastDeltaSeq(_snap, 1); // Write refuses a non-zero value, so the claim is patched into the file
            Delta(w, Up("E1", "delta"));
            Delta(w, Up("Y", "why"));

            var store = new GraphStore();
            var loader = NewLoader(store, snapshot: true);
            var r = await loader.CatchUpAsync();

            Assert.That(r.Error, Is.Null);
            Assert.That(r.LoadedFullGeneration, Is.True);
            Assert.That(r.LoadedFromSnapshot, Is.False);
            Assert.That(r.AppliedDeltas, Is.EqualTo(2), "both deltas are replayed on top of the NDJSON");
            Assert.That(loader.LastAppliedSeq, Is.EqualTo(2));
            Assert.That(NameOf(store, "E1"), Is.EqualTo("delta"), "the forged snapshot's node is never used");
            Assert.That(Has(store, "Y"), Is.True);
        }

        [Test]
        public async Task Snapshot_LastSeqZero_IsUsed_AndDeltasReplayed()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            var b = Build();
            b.Nodes.First(n => n.Key == Key("E1")).Name = "snap";
            GraphSnapshot.Write(_snap, 1, 0, ReadManifest(1).CreatedUtc, b.Nodes, b.EdgeList);
            Delta(w, Up("E1", "delta"));
            Delta(w, Up("Y", "why"));

            var store = new GraphStore();
            var loader = NewLoader(store, snapshot: true);
            var r = await loader.CatchUpAsync();

            Assert.That(r.Error, Is.Null);
            Assert.That(r.LoadedFromSnapshot, Is.True);
            Assert.That(r.AppliedDeltas, Is.EqualTo(2));
            Assert.That(NameOf(store, "E1"), Is.EqualTo("delta"));
            Assert.That(Has(store, "Y"), Is.True);
        }

        [TestCase("duplicate")]
        [TestCase("short")]
        public async Task Snapshot_UnusableForTheStore_FallsBackToNdjson(string variant)
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            var b = Build();
            if (variant == "duplicate")
            {
                // same node count as the manifest, but E2 replaced by a second E1: the store refuses it
                var e1 = b.Nodes.First(n => n.Key == Key("E1"));
                var idx = b.Nodes.FindIndex(n => n.Key == Key("E2"));
                b.Nodes[idx] = e1;
            }
            else
            {
                b.Nodes.RemoveAt(b.Nodes.Count - 1);
            }

            var snapEdges = variant == "duplicate" ? b.EdgeList.ToList() : b.EdgeList.Take(1).ToList();
            GraphSnapshot.Write(_snap, 1, 0, ReadManifest(1).CreatedUtc, b.Nodes, snapEdges);

            var store = new GraphStore();
            var r = await NewLoader(store, snapshot: true).CatchUpAsync();

            Assert.That(r.Error, Is.Null);
            Assert.That(r.LoadedFullGeneration, Is.True);
            Assert.That(r.LoadedFromSnapshot, Is.False);
            Assert.That(Has(store, "E2"), Is.True);
            Assert.That(Count(store, GraphNodeKinds.Connector), Is.EqualTo(3));
        }

        [Test]
        public async Task SnapshotWriteFailure_NotFatal()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            Directory.CreateDirectory(_snap); // the snapshot path is an existing directory
            var store = new GraphStore();
            var loader = NewLoader(store, snapshot: true);

            var r = await loader.CatchUpAsync();

            Assert.That(r.Error, Is.Null);
            Assert.That(r.LoadedFullGeneration, Is.True);
            Assert.That(loader.LastSnapshotError, Is.Not.Null);
            Assert.That(Count(store, GraphNodeKinds.Element), Is.EqualTo(3));
            Assert.That(File.Exists(_snap + ".tmp"), Is.False);
        }

        // ---- KG.2b audit round 1 -----------------------------------------------------------------------

        // F1: the snapshot only earns its keep when reading it beats parsing the NDJSON it caches.
        [Test]
        public void Snapshot_Read_NotSlowerThanNdjson()
        {
            const int n = 50000;
            var nodes = new List<GraphNode>
            {
                N(GraphKeys.DocumentUid, GraphNodeKinds.Document, "Doc One"),
                N("L1", GraphNodeKinds.Level, "Level 1"),
            };
            var edges = new List<GraphEdge>();
            using (var g = new BatchWriter(_root).BeginGeneration())
            {
                var edgeRows = new List<(GraphEdge, string, string)>();
                for (var i = 1; i <= n; i++)
                {
                    var uid = "E" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    nodes.Add(N(uid, GraphNodeKinds.Element, "Duct " + uid, "Ducts", new GraphBbox(i, i, i, i + 1, i + 1, i + 1)));
                    edgeRows.Add((new GraphEdge(GraphEdgeKinds.InModel, Key(uid), Key(GraphKeys.DocumentUid)), GraphNodeKinds.Element, GraphNodeKinds.Document));
                    edgeRows.Add((new GraphEdge(GraphEdgeKinds.OnLevel, Key(uid), Key("L1")), GraphNodeKinds.Element, GraphNodeKinds.Level));
                }

                foreach (var node in nodes) g.WriteNode(node, -1);
                foreach (var row in edgeRows)
                {
                    g.WriteEdge(row.Item1, row.Item2, row.Item3);
                    edges.Add(row.Item1);
                }

                g.Complete(new List<GraphDocumentInfo> { new GraphDocumentInfo("d1", "Doc One", false) },
                    new DateTime(2026, 1, 1, 0, 0, 1, DateTimeKind.Utc));
            }

            var manifest = ReadManifest(1);
            GraphSnapshot.Write(_snap, 1, 0, manifest.CreatedUtc, nodes, edges);

            double Best(Func<int> run)
            {
                var best = double.MaxValue;
                for (var i = 0; i < 3; i++)
                {
                    var sw = Stopwatch.StartNew();
                    var count = run();
                    sw.Stop();
                    Assert.That(count, Is.EqualTo(nodes.Count + edges.Count));
                    best = Math.Min(best, sw.Elapsed.TotalMilliseconds);
                }

                return best;
            }

            var snapshotMs = Best(() =>
            {
                var data = GraphSnapshot.TryRead(_snap, 1, manifest.CreatedUtc, out var reason);
                Assert.That(data, Is.Not.Null, reason);
                return data!.Nodes.Count + data.Edges.Count;
            });

            var ndjsonMs = Best(() =>
            {
                var count = 0;
                foreach (var kind in manifest.NodeCounts.Keys)
                {
                    using (var r = new BoundedLineReader(File.OpenRead(Path.Combine(GenDir(1), GraphBatchFormat.NodeFileName(kind)))))
                    {
                        foreach (var node in GraphBatchReader.ReadNodes(r)) count++;
                    }
                }

                foreach (var file in manifest.EdgeCounts.Keys)
                {
                    using (var r = new BoundedLineReader(File.OpenRead(Path.Combine(GenDir(1), file))))
                    {
                        foreach (var edge in GraphBatchReader.ReadEdges(r)) count++;
                    }
                }

                return count;
            });

            TestContext.Progress.WriteLine("snapshot " + snapshotMs.ToString("F0") + " ms, NDJSON " + ndjsonMs.ToString("F0") + " ms");
            Assert.That(snapshotMs, Is.LessThanOrEqualTo(ndjsonMs), "snapshot " + snapshotMs.ToString("F0") + " ms vs NDJSON " + ndjsonMs.ToString("F0") + " ms");
        }

        // F2: a listed data file that is gone while its generation still stands is a damaged generation, not a prune race.
        [Test]
        public async Task MissingDataFile_ReportedAsMissing_AndRemembered()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            var store = new GraphStore();
            var loader = NewLoader(store);
            var reads = 0;
            loader.BeforeDataRead = _ => Interlocked.Increment(ref reads);
            Assert.That((await loader.CatchUpAsync()).LoadedFullGeneration, Is.True);

            Publish(w, 2, "F");
            File.Delete(Path.Combine(GenDir(2), "nodes.level.ndjson"));
            var storeGen = store.Generation;

            var r1 = await loader.CatchUpAsync();

            Assert.That(r1.Error, Does.Contain("missing file: nodes.level.ndjson"));
            Assert.That(r1.Error, Does.Not.Contain("pruned"));
            Assert.That(r1.LoadedFullGeneration, Is.False);
            Assert.That(store.Generation, Is.EqualTo(storeGen));
            Assert.That(loader.LoadedGeneration, Is.EqualTo(1));
            Assert.That(Has(store, "E1"), Is.True, "the store keeps gen-1");
            Assert.That(Has(store, "F1"), Is.False);

            var readsAfterFirst = Volatile.Read(ref reads);
            var r2 = await loader.CatchUpAsync();
            Assert.That(r2.Error, Is.EqualTo(r1.Error));
            Assert.That(Volatile.Read(ref reads), Is.EqualTo(readsAfterFirst), "a remembered refusal is not reread");

            Publish(w, 3, "H");
            var r3 = await loader.CatchUpAsync();
            Assert.That(r3.Error, Is.Null);
            Assert.That(r3.Generation, Is.EqualTo(3));
        }

        // F3: pending deltas are read under a budget; a file is never split and the order never skips.
        [Test]
        public async Task DeltaBudget_Records_SplitsAcrossCalls()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            Delta(w, Up("N1"));
            Delta(w, Up("N2"));
            Delta(w, Up("N3"));
            var store = new GraphStore();
            var loader = NewLoader(store);
            loader.DeltaRecordBudget = 1;

            var r1 = await loader.CatchUpAsync();
            Assert.That(r1.Error, Is.Null);
            Assert.That(r1.LoadedFullGeneration, Is.True);
            Assert.That(r1.AppliedDeltas, Is.EqualTo(2), "the total passes the budget at the second file");
            Assert.That(r1.MoreDeltasPending, Is.True);
            Assert.That(loader.LastAppliedSeq, Is.EqualTo(2));
            Assert.That(Has(store, "N1"), Is.True);
            Assert.That(Has(store, "N2"), Is.True);
            Assert.That(Has(store, "N3"), Is.False);

            var r2 = await loader.CatchUpAsync();
            Assert.That(r2.Error, Is.Null);
            Assert.That(r2.AppliedDeltas, Is.EqualTo(1));
            Assert.That(r2.MoreDeltasPending, Is.False);
            Assert.That(loader.LastAppliedSeq, Is.EqualTo(3));
            Assert.That(Has(store, "N3"), Is.True);

            var r3 = await loader.CatchUpAsync();
            Assert.That(r3.AppliedDeltas, Is.EqualTo(0));
            Assert.That(r3.MoreDeltasPending, Is.False);
        }

        [Test]
        public async Task DeltaBudget_Bytes_OneFilePerCall_AndNeverSplitsAFile()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            Delta(w, Up("A1"), Up("A2"), Up("A3")); // one file, three records
            Delta(w, Up("B1"));
            Delta(w, Up("C1"));
            var store = new GraphStore();
            var loader = NewLoader(store);
            loader.DeltaByteBudget = 1;

            var r1 = await loader.CatchUpAsync();
            Assert.That(r1.AppliedDeltas, Is.EqualTo(1));
            Assert.That(r1.MoreDeltasPending, Is.True);
            Assert.That(Has(store, "A1") && Has(store, "A2") && Has(store, "A3"), Is.True, "the whole first file is applied");
            Assert.That(Has(store, "B1"), Is.False);

            var r2 = await loader.CatchUpAsync();
            Assert.That(r2.AppliedDeltas, Is.EqualTo(1));
            Assert.That(r2.MoreDeltasPending, Is.True);
            Assert.That(Has(store, "B1"), Is.True);
            Assert.That(Has(store, "C1"), Is.False);

            var r3 = await loader.CatchUpAsync();
            Assert.That(r3.AppliedDeltas, Is.EqualTo(1));
            Assert.That(r3.MoreDeltasPending, Is.False, "nothing is left after the last file");
            Assert.That(loader.LastAppliedSeq, Is.EqualTo(3));
        }

        // F4: mutants that survived the first round.
        [Test]
        public async Task NodeOfAnotherKind_InsideAFile_Refused()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            var file = Path.Combine(GenDir(1), "nodes.element.ndjson");
            var text = File.ReadAllText(file);
            var changed = System.Text.RegularExpressions.Regex.Replace(text, "\"kind\"\\s*:\\s*\"element\"", "\"kind\":\"level\"");
            Assert.That(changed, Is.Not.EqualTo(text), "the fixture edit must change something");
            File.WriteAllText(file, changed);
            var store = new GraphStore();

            var r = await NewLoader(store).CatchUpAsync();

            Assert.That(r.Error, Does.Contain("nodes.element.ndjson"));
            Assert.That(r.Error, Does.Contain("does not belong"));
            Assert.That(r.LoadedFullGeneration, Is.False);
            Assert.That(store.Generation, Is.EqualTo(0));
        }

        [Test]
        public async Task ManifestGenerationDiffersFromDirectory_Invalid()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            Directory.Move(GenDir(1), GenDir(7)); // its manifest still says generation 1
            var store = new GraphStore();

            var r = await NewLoader(store).CatchUpAsync();

            Assert.That(r.Error, Does.StartWith("manifest invalid"));
            Assert.That(r.Error, Does.Contain("does not match"));
            Assert.That(store.Generation, Is.EqualTo(0));
        }

        [TestCase("node")]
        [TestCase("edge")]
        public async Task ManifestCountsOverTheLimit_Refused(string which)
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            var m = ReadManifest(1);
            if (which == "node") m.NodeCounts[GraphNodeKinds.Element] = 1_000_000_000_000L;
            else m.EdgeCounts["edges.in-model.element.document.ndjson"] = 1_000_000_000_000L;
            WriteManifest(1, m);
            var store = new GraphStore();

            var r = await NewLoader(store).CatchUpAsync();

            Assert.That(r.Error, Does.Contain("counts exceed"));
            Assert.That(r.Error, Does.Contain(which));
            Assert.That(store.Generation, Is.EqualTo(0));
        }

        [Test]
        public async Task JunctionGeneration_Skipped()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);

            // a complete-looking "generation 9" with other data, reachable only through a junction
            var otherRoot = Path.Combine(_tmp, "other");
            Publish(new BatchWriter(otherRoot), 1, "F");
            var target = Path.Combine(_tmp, "target9");
            Directory.CreateDirectory(target);
            foreach (var file in Directory.GetFiles(Path.Combine(otherRoot, "gen-1"))) File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
            var m9 = GraphBatchFormat.DecodeManifest(File.ReadAllText(Path.Combine(target, "manifest.json")));
            m9.Generation = 9;
            File.WriteAllText(Path.Combine(target, "manifest.json"), GraphBatchFormat.EncodeManifest(m9) + "\n");

            var link = GenDir(9);
            var psi = new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using (var p = Process.Start(psi)!)
            {
                p.StandardOutput.ReadToEnd();
                p.StandardError.ReadToEnd();
                p.WaitForExit();
                if (p.ExitCode != 0 || !Directory.Exists(link)) Assert.Inconclusive("could not create a junction here (mklink exit " + p.ExitCode + ")");
            }

            try
            {
                Assert.That((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0, Is.True, "fixture: gen-9 is a reparse point");
                var store = new GraphStore();

                var r = await NewLoader(store).CatchUpAsync();

                Assert.That(r.Error, Is.Null);
                Assert.That(r.Generation, Is.EqualTo(1), "the junction is not a generation");
                Assert.That(Has(store, "E1"), Is.True);
                Assert.That(Has(store, "F1"), Is.False);
            }
            finally
            {
                try
                {
                    Directory.Delete(link); // removes the link only, never the target
                }
                catch (IOException)
                {
                }
            }
        }

        // ---- concurrency, leases, cancellation ---------------------------------------------------------

        [Test]
        public async Task ConcurrentCatchUp_LoadsOnce()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            var store = new GraphStore();
            var loader = NewLoader(store);
            using (var gate = new ManualResetEventSlim(false))
            {
                loader.BeforeDataRead = _ => gate.Wait(TimeSpan.FromSeconds(5));
                var t1 = loader.CatchUpAsync();
                var t2 = loader.CatchUpAsync();
                await Task.Delay(100);
                gate.Set();
                var results = await Task.WhenAll(t1, t2).WaitAsync(TimeSpan.FromSeconds(10));

                Assert.That(results.Count(r => r.LoadedFullGeneration), Is.EqualTo(1));
                Assert.That(results.All(r => r.Error == null), Is.True);
                Assert.That(store.Generation, Is.EqualTo(1), "exactly one BulkLoad");
            }
        }

        [Test]
        public async Task NothingToDo_TakesNoLease()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            var store = new GraphStore();
            var loader = NewLoader(store);
            Assert.That((await loader.CatchUpAsync()).LoadedFullGeneration, Is.True);

            var read = await store.Lease.AcquireReadAsync();
            try
            {
                var idle = await loader.CatchUpAsync().WaitAsync(TimeSpan.FromSeconds(2));
                Assert.That(idle.AppliedDeltas, Is.EqualTo(0));
                Assert.That(idle.Error, Is.Null);

                var noRoot = new GraphLoader(Path.Combine(_tmp, "absent"), store, null);
                var none = await noRoot.CatchUpAsync().WaitAsync(TimeSpan.FromSeconds(2));
                Assert.That(none.AppliedDeltas, Is.EqualTo(0));

                // counter-case: real work needs the write lease, so it waits for the read lease
                Delta(w, Up("N1"));
                var pending = loader.CatchUpAsync();
                await Task.Delay(200);
                Assert.That(pending.IsCompleted, Is.False, "work exists, so the catch-up waits for the reader");
                read.Dispose();
                read = null!;
                var done = await pending.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.That(done.AppliedDeltas, Is.EqualTo(1));
            }
            finally
            {
                read?.Dispose();
            }
        }

        [Test]
        public async Task Cancelled_Throws()
        {
            var w = new BatchWriter(_root);
            Publish(w, 1);
            var store = new GraphStore();
            var loader = NewLoader(store);

            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                Assert.CatchAsync<OperationCanceledException>(async () => await loader.CatchUpAsync(cts.Token));
            }

            Assert.That(store.Generation, Is.EqualTo(0));

            // cancelled after the load was planned but before the store was touched: still nothing changed
            using (var cts2 = new CancellationTokenSource())
            {
                loader.BeforeDataRead = _ => cts2.Cancel();
                Assert.CatchAsync<OperationCanceledException>(async () => await loader.CatchUpAsync(cts2.Token));
            }

            Assert.That(store.Generation, Is.EqualTo(0));

            loader.BeforeDataRead = null;
            var r = await loader.CatchUpAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(r.Error, Is.Null);
            Assert.That(r.LoadedFullGeneration, Is.True, "the serialising semaphore was released");
        }

        [Test]
        public void Ctor_Guards_And_RootForPid()
        {
            var store = new GraphStore();
            Assert.Throws<ArgumentException>(() => new GraphLoader("", store, null));
            Assert.Throws<ArgumentException>(() => new GraphLoader(@"relative\dir", store, null));
            Assert.Throws<ArgumentNullException>(() => new GraphLoader(_root, (GraphStore)null!, null));
            Assert.Throws<ArgumentException>(() => new GraphLoader(_root, store, @"relative\snapshot.bin"));

            var ok = new GraphLoader(_root, store, _snap);
            Assert.That(ok.BatchRoot, Is.EqualTo(_root));
            Assert.That(ok.SnapshotPath, Is.EqualTo(_snap));
            Assert.That(ok.LoadedGeneration, Is.EqualTo(-1));
            Assert.That(ok.LastAppliedSeq, Is.EqualTo(0));
            Assert.That(ok.LastSnapshotError, Is.Null);
            Assert.That(Directory.Exists(_root), Is.False, "no I/O in the constructor");

            Assert.Throws<ArgumentOutOfRangeException>(() => GraphLoader.RootForPid(0));
            Assert.Throws<ArgumentOutOfRangeException>(() => GraphLoader.RootForPid(-5));
            var existedBefore = Directory.Exists(GraphLoader.RootForPid(4242));
            var root = GraphLoader.RootForPid(4242);
            Assert.That(root, Does.EndWith(Path.Combine("RvtDevHarness", "graph", "4242")));
            Assert.That(Path.IsPathRooted(root), Is.True);
            Assert.That(Directory.Exists(root), Is.EqualTo(existedBefore), "RootForPid must not create anything");
        }
    }
}
