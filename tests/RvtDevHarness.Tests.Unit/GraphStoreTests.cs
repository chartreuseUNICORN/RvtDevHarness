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
    /// The in-memory graph store (WP-KG.2a): typed reads over the KG.1 records, the lease rule, cursor and
    /// limit discipline, and the atomic delta apply. Every store call here happens under a lease the test
    /// takes (that is the store's contract: it does no locking of its own).
    /// </summary>
    [TestFixture]
    public class GraphStoreTests
    {
        private const string Doc = "d1";

        private static readonly string DocKey = GraphKeys.NodeKey(Doc, GraphKeys.DocumentUid);
        private static readonly string LevelKey = GraphKeys.NodeKey(Doc, "L1");
        private static readonly string TypeKey = GraphKeys.NodeKey(Doc, "T1");
        private static readonly string E1 = GraphKeys.NodeKey(Doc, "E1");
        private static readonly string E2 = GraphKeys.NodeKey(Doc, "E2");
        private static readonly string E3 = GraphKeys.NodeKey(Doc, "E3");

        // ---- builders ----------------------------------------------------------------------------------

        private static GraphBbox Box(double x0, double y0, double z0, double x1, double y1, double z1) =>
            new GraphBbox(x0, y0, z0, x1, y1, z1);

        private static GraphNode Node(string doc, string uid, string kind, string name,
            string? category = null, GraphBbox? bbox = null, IDictionary<string, object?>? props = null)
        {
            return new GraphNode
            {
                Key = GraphKeys.NodeKey(doc, uid),
                Kind = kind,
                Document = doc,
                Uid = uid,
                Name = name,
                Category = category,
                Bbox = bbox,
                Props = props ?? new Dictionary<string, object?>(),
            };
        }

        private static GraphEdge Edge(string kind, string from, string to) => new GraphEdge(kind, from, to);

        private sealed class Fixture
        {
            public readonly List<GraphNode> Nodes = new List<GraphNode>();
            public readonly List<GraphEdge> Edges = new List<GraphEdge>();
        }

        /// <summary>
        /// Document d1: document node, level L1, type T1, elements E1..E3 (E1 and E2 overlap, E3 is apart),
        /// two connectors per element (key = element key + "#1"/"#2"), and one connects-to edge E1#2 -> E2#1.
        /// 12 nodes; 3 in-model, 3 on-level, 3 instance-of, 6 has-connector, 1 connects-to edges.
        /// </summary>
        private static Fixture Basic()
        {
            var f = new Fixture();
            f.Nodes.Add(Node(Doc, GraphKeys.DocumentUid, GraphNodeKinds.Document, "Doc One"));
            f.Nodes.Add(Node(Doc, "L1", GraphNodeKinds.Level, "Level 1"));
            f.Nodes.Add(Node(Doc, "T1", GraphNodeKinds.ElementType, "Round Duct"));
            f.Nodes.Add(Node(Doc, "E1", GraphNodeKinds.Element, "Duct One", "Ducts", Box(0, 0, 0, 2, 2, 2)));
            f.Nodes.Add(Node(Doc, "E2", GraphNodeKinds.Element, "Duct Two", "Ducts", Box(1, 1, 1, 3, 3, 3)));
            f.Nodes.Add(Node(Doc, "E3", GraphNodeKinds.Element, "Pipe Three", "Pipes", Box(10, 10, 10, 12, 12, 12)));
            foreach (var e in new[] { E1, E2, E3 })
            {
                var uid = e.Substring(e.IndexOf('|') + 1);
                for (var c = 1; c <= 2; c++)
                {
                    f.Nodes.Add(Node(Doc, GraphKeys.ConnectorUid(uid, c), GraphNodeKinds.Connector, "Conn " + uid + "/" + c));
                    f.Edges.Add(Edge(GraphEdgeKinds.HasConnector, e, GraphKeys.ConnectorKey(e, c)));
                }

                f.Edges.Add(Edge(GraphEdgeKinds.InModel, e, DocKey));
                f.Edges.Add(Edge(GraphEdgeKinds.OnLevel, e, LevelKey));
                f.Edges.Add(Edge(GraphEdgeKinds.InstanceOf, e, TypeKey));
            }

            f.Edges.Add(Edge(GraphEdgeKinds.ConnectsTo, GraphKeys.ConnectorKey(E1, 2), GraphKeys.ConnectorKey(E2, 1)));
            return f;
        }

        private static async Task<GraphStore> LoadedAsync(Fixture f)
        {
            var store = new GraphStore();
            await WithWrite(store, () => store.BulkLoad(f.Nodes, f.Edges));
            return store;
        }

        private static async Task<T> WithRead<T>(GraphStore s, Func<T> body)
        {
            using (await s.Lease.AcquireReadAsync())
            {
                return body();
            }
        }

        private static async Task WithRead(GraphStore s, Action body)
        {
            using (await s.Lease.AcquireReadAsync())
            {
                body();
            }
        }

        private static async Task WithWrite(GraphStore s, Action body)
        {
            using (await s.Lease.AcquireWriteAsync())
            {
                body();
            }
        }

        private static GraphStoreException Refusal(Action act, string code)
        {
            var ex = Assert.Throws<GraphStoreException>(act)!;
            Assert.That(ex.Code, Is.EqualTo(code), ex.Message);
            return ex;
        }

        private static List<string> Keys(GraphPage<GraphNode> page) => page.Items.Select(n => n.Key).ToList();

        /// <summary>
        /// Everything a refused call must leave alone: generation, every node key in slot order, the kind
        /// counts, and the stale set. Call it under a lease.
        /// </summary>
        private static string Snapshot(GraphStore s)
        {
            var counts = s.CountsByKind();
            return "gen=" + s.Generation
                + "|nodes=" + string.Join(",", s.Nodes(new GraphNodeFilter(), null, GraphStore.MaxLimit).Items.Select(n => n.Key))
                + "|total=" + s.Nodes(new GraphNodeFilter()).TotalCount
                + "|nk=" + string.Join(",", counts.NodesByKind.Select(kv => kv.Key + ":" + kv.Value))
                + "|ek=" + string.Join(",", counts.EdgesByKind.Select(kv => kv.Key + ":" + kv.Value))
                + "|stale=" + string.Join(",", s.StaleDocuments());
        }

        // ---- lease ----------------------------------------------------------------------------------------

        [Test]
        public void ReadWithoutLease_Throws_NoLease()
        {
            var s = new GraphStore();
            Refusal(() => s.GetByKey(E1), "no-lease");
            Refusal(() => s.GetByDocumentAndUid(Doc, "E1"), "no-lease");
            Refusal(() => s.Neighbours(E1, null, EdgeDirection.Out), "no-lease");
            Refusal(() => s.Nodes(new GraphNodeFilter()), "no-lease");
            Refusal(() => s.Trace(E1, 1, null), "no-lease");
            Refusal(() => s.Overlaps(new GraphNodeFilter(), new GraphNodeFilter()), "no-lease");
            Refusal(() => s.CountsByKind(), "no-lease");
            Refusal(() => s.Documents(), "no-lease");
            Refusal(() => s.IsDocumentStale(Doc), "no-lease");
            Refusal(() => s.StaleDocuments(), "no-lease");
            Refusal(() => s.BulkLoad(new GraphNode[0], new GraphEdge[0]), "no-lease");
            Refusal(() => s.ApplyDelta(new GraphDeltaRecord[0]), "no-lease");
            Refusal(() => s.Clear(), "no-lease");
        }

        [Test]
        public async Task WriteWithReadLeaseOnly_Throws()
        {
            var s = new GraphStore();
            using (await s.Lease.AcquireReadAsync())
            {
                Refusal(() => s.BulkLoad(new GraphNode[0], new GraphEdge[0]), "no-lease");
                Refusal(() => s.ApplyDelta(new GraphDeltaRecord[0]), "no-lease");
                Refusal(() => s.Clear(), "no-lease");
                Assert.That(s.GetByKey("nope"), Is.Null, "reads are fine under the read lease");
            }

            Assert.That(s.Generation, Is.EqualTo(0));
        }

        // ---- bulk load ------------------------------------------------------------------------------------

        [Test]
        public async Task BulkLoad_CountsAndGeneration()
        {
            var f = Basic();
            var s = await LoadedAsync(f);
            Assert.That(s.Generation, Is.EqualTo(1));

            var counts = await WithRead(s, () => s.CountsByKind());
            Assert.That(counts.Generation, Is.EqualTo(1));
            Assert.That(counts.NodesByKind.Keys, Is.EquivalentTo(GraphNodeKinds.All));
            Assert.That(counts.EdgesByKind.Keys, Is.EquivalentTo(GraphEdgeKinds.All));
            Assert.That(counts.NodesByKind[GraphNodeKinds.Document], Is.EqualTo(1));
            Assert.That(counts.NodesByKind[GraphNodeKinds.Level], Is.EqualTo(1));
            Assert.That(counts.NodesByKind[GraphNodeKinds.ElementType], Is.EqualTo(1));
            Assert.That(counts.NodesByKind[GraphNodeKinds.Element], Is.EqualTo(3));
            Assert.That(counts.NodesByKind[GraphNodeKinds.Connector], Is.EqualTo(6));
            Assert.That(counts.NodesByKind[GraphNodeKinds.Space], Is.EqualTo(0));
            Assert.That(counts.NodesByKind[GraphNodeKinds.LinkInstance], Is.EqualTo(0));
            Assert.That(counts.EdgesByKind[GraphEdgeKinds.InModel], Is.EqualTo(3));
            Assert.That(counts.EdgesByKind[GraphEdgeKinds.OnLevel], Is.EqualTo(3));
            Assert.That(counts.EdgesByKind[GraphEdgeKinds.InstanceOf], Is.EqualTo(3));
            Assert.That(counts.EdgesByKind[GraphEdgeKinds.HasConnector], Is.EqualTo(6));
            Assert.That(counts.EdgesByKind[GraphEdgeKinds.ConnectsTo], Is.EqualTo(1));
            Assert.That(counts.EdgesByKind[GraphEdgeKinds.LinksTo], Is.EqualTo(0));

            // A second BulkLoad replaces everything and bumps the generation.
            var second = new Fixture();
            second.Nodes.Add(Node("d9", GraphKeys.DocumentUid, GraphNodeKinds.Document, "Nine"));
            await WithWrite(s, () => s.BulkLoad(second.Nodes, second.Edges));
            Assert.That(s.Generation, Is.EqualTo(2));
            var counts2 = await WithRead(s, () => s.CountsByKind());
            Assert.That(counts2.NodesByKind[GraphNodeKinds.Element], Is.EqualTo(0));
            Assert.That(counts2.NodesByKind[GraphNodeKinds.Document], Is.EqualTo(1));

            // A refused BulkLoad leaves data and generation alone.
            var bad = Basic();
            bad.Nodes.Add(bad.Nodes[0]);
            using (await s.Lease.AcquireWriteAsync())
            {
                Refusal(() => s.BulkLoad(bad.Nodes, bad.Edges), "duplicate-key");
            }

            Assert.That(s.Generation, Is.EqualTo(2));
            var counts3 = await WithRead(s, () => s.CountsByKind());
            Assert.That(counts3.NodesByKind[GraphNodeKinds.Document], Is.EqualTo(1));
            Assert.That(await WithRead(s, () => s.GetByKey(E1)), Is.Null);
            Assert.That(await WithRead(s, () => s.GetByKey("d9|$document")), Is.Not.Null);
        }

        [Test]
        public async Task BulkLoad_Refuses()
        {
            var s = new GraphStore();
            using (await s.Lease.AcquireWriteAsync())
            {
                var dup = Basic();
                dup.Nodes.Add(Node(Doc, "E1", GraphNodeKinds.Element, "again"));
                Refusal(() => s.BulkLoad(dup.Nodes, dup.Edges), "duplicate-key");

                var dangling = Basic();
                dangling.Edges.Add(Edge(GraphEdgeKinds.OnLevel, E1, GraphKeys.NodeKey(Doc, "NOPE")));
                Refusal(() => s.BulkLoad(dangling.Nodes, dangling.Edges), "dangling-edge");

                var danglingFrom = Basic();
                danglingFrom.Edges.Add(Edge(GraphEdgeKinds.OnLevel, GraphKeys.NodeKey(Doc, "NOPE"), LevelKey));
                Refusal(() => s.BulkLoad(danglingFrom.Nodes, danglingFrom.Edges), "dangling-edge");

                var inverted = Basic();
                inverted.Nodes.Add(Node(Doc, "E9", GraphNodeKinds.Element, "Inverted", "Ducts", Box(5, 0, 0, 1, 1, 1)));
                Refusal(() => s.BulkLoad(inverted.Nodes, inverted.Edges), "invalid-node");

                var badKind = Basic();
                badKind.Nodes.Add(Node(Doc, "E9", "gizmo", "Bad kind"));
                Refusal(() => s.BulkLoad(badKind.Nodes, badKind.Edges), "invalid-node");

                var emptyKey = Basic();
                emptyKey.Nodes.Add(new GraphNode { Key = "", Kind = GraphNodeKinds.Element, Document = Doc, Uid = "x", Name = "n" });
                Refusal(() => s.BulkLoad(emptyKey.Nodes, emptyKey.Edges), "invalid-node");

                var badEdge = Basic();
                badEdge.Edges.Add(Edge("friends-with", E1, E2));
                Refusal(() => s.BulkLoad(badEdge.Nodes, badEdge.Edges), "invalid-edge");
            }

            Assert.That(s.Generation, Is.EqualTo(0));
        }

        [Test]
        public async Task BulkLoad_RefusesCoordinatesBeyondMaxCoordinate()
        {
            var s = new GraphStore();
            var max = GraphStore.MaxCoordinate;
            var tooBig = new[]
            {
                Box(0, 0, 0, max + 1, 1, 1),
                Box(-max - 1, 0, 0, 0, 1, 1),
                Box(0, 0, 0, 1, max * 2, 1),
                Box(0, -max * 2, 0, 1, 1, 1),
                Box(0, 0, -max - 1, 1, 1, 1),
                Box(0, 0, 0, 1, 1, max + 1),
                Box(-1e308, -1e308, 0, -9e307, -9e307, 1),
            };

            using (await s.Lease.AcquireWriteAsync())
            {
                foreach (var box in tooBig)
                {
                    var f = Basic();
                    f.Nodes.Add(Node(Doc, "E9", GraphNodeKinds.Element, "Far", "Ducts", box));
                    Refusal(() => s.BulkLoad(f.Nodes, f.Edges), "invalid-node");
                }

                Assert.That(s.Generation, Is.EqualTo(0));

                // The bound itself is allowed, on either side.
                var edge = Basic();
                edge.Nodes.Add(Node(Doc, "E9", GraphNodeKinds.Element, "Edge", "Ducts", Box(-max, -max, -max, max, max, max)));
                Assert.DoesNotThrow(() => s.BulkLoad(edge.Nodes, edge.Edges));
                Assert.That(s.GetByKey(GraphKeys.NodeKey(Doc, "E9")), Is.Not.Null);
            }
        }

        [Test]
        public async Task SharedCoordinates_ZonePrefixedEastings_LoadAndOverlap()
        {
            // Zone-prefixed eastings are real model coordinates: German ETRS89/UTM (EPSG:4647) is about
            // 3.25e7 m, Chinese CGCS2000 3-degree GK about 3.95e7 m. MaxCoordinate is a grid-overflow guard, not
            // a plausibility check, so these must load and be queryable.
            Assert.That(GraphStore.MaxCoordinate, Is.GreaterThan(3.95e7 * 10));
            foreach (var (easting, northing) in new[] { (32_500_000.0, 5_800_000.0), (39_500_000.0, 4_300_000.0) })
            {
                var f = new Fixture();
                f.Nodes.Add(Node("d1", "A1", GraphNodeKinds.Element, "A1", "Ducts", Box(easting, northing, 10, easting + 2, northing + 2, 12)));
                f.Nodes.Add(Node("d1", "A2", GraphNodeKinds.Element, "A2", "Ducts", Box(easting + 100, northing + 100, 10, easting + 102, northing + 102, 12)));
                f.Nodes.Add(Node("d2", "P1", GraphNodeKinds.Element, "P1", "Pipes", Box(easting + 1, northing + 1, 11, easting + 3, northing + 3, 11.5)));
                f.Nodes.Add(Node("d2", "P2", GraphNodeKinds.Element, "P2", "Pipes", Box(easting + 50, northing + 50, 11, easting + 51, northing + 51, 11.5)));
                var s = await LoadedAsync(f);
                var ducts = new GraphNodeFilter { Category = "Ducts" };
                var pipes = new GraphNodeFilter { Category = "Pipes" };

                await WithRead(s, () =>
                {
                    var page = s.Overlaps(ducts, pipes);
                    Assert.That(page.Items.Select(p => p.A.Name + "-" + p.B.Name), Is.EqualTo(new[] { "A1-P1" }), "easting " + easting);
                    Assert.That(page.Truncated, Is.False);
                    Assert.That(s.Overlaps(pipes, ducts).Items.Select(p => p.A.Name + "-" + p.B.Name), Is.EqualTo(new[] { "P1-A1" }));
                });

                // A delta at the same coordinates moves P2 onto A2.
                await WithWrite(s, () => s.ApplyDelta(new[]
                {
                    GraphDeltaRecord.UpsertNode(Node("d2", "P2", GraphNodeKinds.Element, "P2", "Pipes", Box(easting + 101, northing + 101, 11, easting + 103, northing + 103, 11.5))),
                }));
                await WithRead(s, () =>
                    Assert.That(s.Overlaps(ducts, pipes).Items.Select(p => p.A.Name + "-" + p.B.Name), Is.EqualTo(new[] { "A1-P1", "A2-P2" })));
            }
        }

        [Test]
        public async Task DocumentIsDefinedByUid_BothDirectionsRefused()
        {
            var s = await LoadedAsync(Basic());
            var gen = s.Generation;

            // A document-kind node must be the "$document" node.
            var docKindWrongUid = Node("d3", "X1", GraphNodeKinds.Document, "not the document node");
            // The "$document" uid belongs to nodes of kind document only.
            var docUidWrongKind = Node("d3", GraphKeys.DocumentUid, GraphNodeKinds.Element, "impostor", "Ducts");

            using (await s.Lease.AcquireWriteAsync())
            {
                var before = Snapshot(s);
                foreach (var bad in new[] { docKindWrongUid, docUidWrongKind })
                {
                    var f = Basic();
                    f.Nodes.Add(bad);
                    Refusal(() => s.BulkLoad(f.Nodes, f.Edges), "invalid-node");

                    var ex = Refusal(() => s.ApplyDelta(new[]
                    {
                        GraphDeltaRecord.UpsertNode(Node(Doc, "E9", GraphNodeKinds.Element, "ok", "Ducts")),
                        GraphDeltaRecord.UpsertNode(bad),
                    }), "invalid-node");
                    Assert.That(ex.Message, Does.Contain("record 1"));
                    Assert.That(Snapshot(s), Is.EqualTo(before));
                    Assert.That(s.GetByKey(GraphKeys.NodeKey(Doc, "E9")), Is.Null);
                }

                Assert.That(s.Generation, Is.EqualTo(gen));

                // Turning an existing element into the document node (same key) is refused too.
                Refusal(() => s.ApplyDelta(new[]
                {
                    GraphDeltaRecord.UpsertNode(Node(Doc, "E1", GraphNodeKinds.Document, "now a document?")),
                }), "invalid-node");
                Assert.That(Snapshot(s), Is.EqualTo(before));
            }
        }

        [Test]
        public async Task NodeKey_MustEqualDocumentBarUid_Refused()
        {
            // Mirrors GraphBatchFormat.ObjectToNode: key == document + "|" + uid, and the document has no '|'.
            GraphNode Raw(string key, string kind, string doc, string uid) =>
                new GraphNode { Key = key, Kind = kind, Document = doc, Uid = uid, Name = "n", Props = new Dictionary<string, object?>() };

            var probes = new Dictionary<string, GraphNode>
            {
                ["P6b document kind, uid $document, key d|other"] = Raw("d|other", GraphNodeKinds.Document, "d", GraphKeys.DocumentUid),
                ["P6c element kind, uid X, key d|$document"] = Raw("d|" + GraphKeys.DocumentUid, GraphNodeKinds.Element, "d", "X"),
                ["P6d document B, key A|$document"] = Raw("A|" + GraphKeys.DocumentUid, GraphNodeKinds.Document, "B", GraphKeys.DocumentUid),
                ["document containing '|'"] = Raw("a|b|x", GraphNodeKinds.Element, "a|b", "x"),
                ["null document"] = Raw("a|x", GraphNodeKinds.Element, null!, "x"),
                ["null uid"] = Raw("a|x", GraphNodeKinds.Element, "a", null!),
            };

            var s = await LoadedAsync(Basic());
            using (await s.Lease.AcquireWriteAsync())
            {
                var before = Snapshot(s);
                foreach (var probe in probes)
                {
                    var f = Basic();
                    f.Nodes.Add(probe.Value);
                    Refusal(() => s.BulkLoad(f.Nodes, f.Edges), "invalid-node");

                    var ex = Refusal(() => s.ApplyDelta(new[]
                    {
                        GraphDeltaRecord.UpsertNode(Node(Doc, "E9", GraphNodeKinds.Element, "ok", "Ducts")),
                        GraphDeltaRecord.UpsertNode(probe.Value),
                    }), "invalid-node");
                    Assert.That(ex.Message, Does.Contain("record 1"), probe.Key);
                    Assert.That(Snapshot(s), Is.EqualTo(before), probe.Key);
                    Assert.That(s.GetByKey(GraphKeys.NodeKey(Doc, "E9")), Is.Null, probe.Key);
                }

                // A consistent node is fine: the rule is the key, nothing else.
                Assert.DoesNotThrow(() => s.ApplyDelta(new[] { GraphDeltaRecord.UpsertNode(Raw("d|X1", GraphNodeKinds.Element, "d", "X1")) }));
            }
        }

        [Test]
        public async Task BulkLoad_IgnoresDuplicateEdges()
        {
            var f = Basic();
            f.Edges.Add(Edge(GraphEdgeKinds.OnLevel, E1, LevelKey));
            f.Edges.Add(Edge(GraphEdgeKinds.OnLevel, E1, LevelKey));
            var s = await LoadedAsync(f);
            var counts = await WithRead(s, () => s.CountsByKind());
            Assert.That(counts.EdgesByKind[GraphEdgeKinds.OnLevel], Is.EqualTo(3));
            Assert.That(await WithRead(s, () => s.Neighbours(LevelKey, GraphEdgeKinds.OnLevel, EdgeDirection.In).TotalCount), Is.EqualTo(3));
        }

        // ---- point lookups --------------------------------------------------------------------------------

        [Test]
        public async Task GetByKey_And_ByDocumentAndUid()
        {
            var s = await LoadedAsync(Basic());
            await WithRead(s, () =>
            {
                Assert.That(s.GetByKey(E1)!.Name, Is.EqualTo("Duct One"));
                Assert.That(s.GetByKey("d1|nope"), Is.Null);
                Assert.That(s.GetByKey(""), Is.Null);
                Assert.That(s.GetByKey("D1|E1"), Is.Null, "lookups are ordinal");

                Assert.That(s.GetByDocumentAndUid("d1", "E2")!.Key, Is.EqualTo(E2));
                Assert.That(s.GetByDocumentAndUid("d1", "missing"), Is.Null);
                Assert.That(s.GetByDocumentAndUid("d1", ""), Is.Null);
                Assert.That(s.GetByDocumentAndUid("", "E1"), Is.Null);
                Assert.That(s.GetByDocumentAndUid("d1|x", "E1"), Is.Null);
                Assert.That(s.GetByDocumentAndUid("D1", "E1"), Is.Null);
            });
        }

        // ---- neighbours -----------------------------------------------------------------------------------

        [Test]
        public async Task Adjacency_BothWays()
        {
            var s = await LoadedAsync(Basic());
            await WithRead(s, () =>
            {
                var c1 = GraphKeys.ConnectorKey(E1, 1);
                var c2 = GraphKeys.ConnectorKey(E1, 2);

                var outs = s.Neighbours(E1, GraphEdgeKinds.HasConnector, EdgeDirection.Out);
                Assert.That(Keys(outs), Is.EquivalentTo(new[] { c1, c2 }));
                Assert.That(outs.TotalCount, Is.EqualTo(2));
                Assert.That(outs.NextCursor, Is.Null);

                var ins = s.Neighbours(c1, GraphEdgeKinds.HasConnector, EdgeDirection.In);
                Assert.That(Keys(ins), Is.EqualTo(new[] { E1 }));

                var all = s.Neighbours(E1, null, EdgeDirection.Out);
                Assert.That(all.TotalCount, Is.EqualTo(5), "in-model, on-level, instance-of and two connectors");
                Assert.That(Keys(all), Is.EquivalentTo(new[] { DocKey, LevelKey, TypeKey, c1, c2 }));

                var levelIn = s.Neighbours(LevelKey, null, EdgeDirection.In);
                Assert.That(Keys(levelIn), Is.EquivalentTo(new[] { E1, E2, E3 }));

                var connectsIn = s.Neighbours(GraphKeys.ConnectorKey(E2, 1), GraphEdgeKinds.ConnectsTo, EdgeDirection.In);
                Assert.That(Keys(connectsIn), Is.EqualTo(new[] { c2 }));

                Assert.That(s.Neighbours("d1|nope", null, EdgeDirection.Out).TotalCount, Is.EqualTo(0));
                Assert.That(s.Neighbours("d1|nope", null, EdgeDirection.Out).Items, Is.Empty);

                Refusal(() => s.Neighbours(E1, "friends-with", EdgeDirection.Out), "invalid-edge");
            });
        }

        [Test]
        public async Task Neighbours_Paginated_CompleteAndStable()
        {
            var f = new Fixture();
            f.Nodes.Add(Node(Doc, GraphKeys.DocumentUid, GraphNodeKinds.Document, "Doc"));
            f.Nodes.Add(Node(Doc, "L1", GraphNodeKinds.Level, "Level 1"));
            for (var i = 0; i < 1200; i++)
            {
                f.Nodes.Add(Node(Doc, "E" + i, GraphNodeKinds.Element, "El " + i));
                f.Edges.Add(Edge(GraphEdgeKinds.OnLevel, GraphKeys.NodeKey(Doc, "E" + i), LevelKey));
            }

            var s = await LoadedAsync(f);
            await WithRead(s, () =>
            {
                var walked = new List<string>();
                string? cursor = null;
                var pages = 0;
                do
                {
                    var page = s.Neighbours(LevelKey, GraphEdgeKinds.OnLevel, EdgeDirection.In, cursor, 500);
                    Assert.That(page.TotalCount, Is.EqualTo(1200));
                    walked.AddRange(Keys(page));
                    cursor = page.NextCursor;
                    pages++;
                    if (cursor == null) Assert.That(walked, Has.Count.EqualTo(1200));
                    else Assert.That(page.Items, Has.Count.EqualTo(500));
                } while (cursor != null && pages < 10);

                Assert.That(pages, Is.EqualTo(3));
                Assert.That(walked.Distinct().Count(), Is.EqualTo(1200));

                // Same pass again gives the same order.
                var again = new List<string>();
                cursor = null;
                do
                {
                    var page = s.Neighbours(LevelKey, GraphEdgeKinds.OnLevel, EdgeDirection.In, cursor, 500);
                    again.AddRange(Keys(page));
                    cursor = page.NextCursor;
                } while (cursor != null);

                Assert.That(again, Is.EqualTo(walked));

                // Different page sizes still walk the same sequence.
                var small = new List<string>();
                cursor = null;
                do
                {
                    var page = s.Neighbours(LevelKey, null, EdgeDirection.In, cursor, 77);
                    small.AddRange(Keys(page));
                    cursor = page.NextCursor;
                } while (cursor != null);

                Assert.That(small, Is.EqualTo(walked));
            });
        }

        [Test]
        public async Task Limit_Enforced()
        {
            var s = await LoadedAsync(Basic());
            await WithRead(s, () =>
            {
                foreach (var bad in new[] { 0, 501, -1, int.MinValue, int.MaxValue })
                {
                    var limit = bad;
                    Refusal(() => s.Neighbours(E1, null, EdgeDirection.Out, null, limit), "bad-limit");
                    Refusal(() => s.Nodes(new GraphNodeFilter(), null, limit), "bad-limit");
                    Refusal(() => s.Overlaps(new GraphNodeFilter(), new GraphNodeFilter(), null, limit), "bad-limit");
                    Refusal(() => s.Trace(E1, 2, null, limit), "bad-limit");
                }

                Assert.DoesNotThrow(() => s.Neighbours(E1, null, EdgeDirection.Out, null, 500));
                Assert.DoesNotThrow(() => s.Nodes(new GraphNodeFilter(), null, 500));
                Assert.DoesNotThrow(() => s.Overlaps(new GraphNodeFilter(), new GraphNodeFilter(), null, 500));
                Assert.DoesNotThrow(() => s.Trace(E1, 2, null, 500));
                Assert.DoesNotThrow(() => s.Neighbours(E1, null, EdgeDirection.Out, null, 1));
            });
        }

        [Test]
        public async Task Cursor_LeadingZeros_Refused()
        {
            var s = await LoadedAsync(Basic()); // generation 1
            await WithRead(s, () =>
            {
                Assert.DoesNotThrow(() => s.Nodes(new GraphNodeFilter(), "l1.0", 10), "a plain zero offset is fine");
                Refusal(() => s.Nodes(new GraphNodeFilter(), "l01.0", 10), "bad-cursor");
                Refusal(() => s.Nodes(new GraphNodeFilter(), "l1.00", 10), "bad-cursor");
                Refusal(() => s.Nodes(new GraphNodeFilter(), "l1.01", 10), "bad-cursor");
                Refusal(() => s.Nodes(new GraphNodeFilter(), "l001.0", 10), "bad-cursor");
                Refusal(() => s.Neighbours(LevelKey, null, EdgeDirection.In, "n01.0", 10), "bad-cursor");
                Refusal(() => s.Overlaps(new GraphNodeFilter(), new GraphNodeFilter(), "o1.00", 10), "bad-cursor");
            });

            // "0" itself is a valid generation (a store that was never written) and a valid offset.
            var fresh = new GraphStore();
            await WithRead(fresh, () =>
            {
                Assert.DoesNotThrow(() => fresh.Nodes(new GraphNodeFilter(), "l0.0", 10));
                Refusal(() => fresh.Nodes(new GraphNodeFilter(), "l00.0", 10), "bad-cursor");
            });
        }

        [Test]
        public async Task Cursor_Stale_Refused()
        {
            var f = Basic();
            var s = await LoadedAsync(f);
            var elements = new GraphNodeFilter { Kind = "element" };
            string nodesCursor = "";
            string neighboursCursor = "";
            string overlapsCursor = "";
            await WithRead(s, () =>
            {
                var np = s.Nodes(new GraphNodeFilter(), null, 2);
                Assert.That(np.NextCursor, Is.Not.Null);
                nodesCursor = np.NextCursor!;
                var nb = s.Neighbours(LevelKey, null, EdgeDirection.In, null, 1);
                Assert.That(nb.NextCursor, Is.Not.Null);
                neighboursCursor = nb.NextCursor!;
                var ov = s.Overlaps(elements, elements, null, 1);
                // E1<->E2 overlap in both orders: two pairs, so a one-item page has a next cursor.
                Assert.That(ov.TotalCount, Is.EqualTo(2));
                Assert.That(ov.NextCursor, Is.Not.Null);
                overlapsCursor = ov.NextCursor!;

                // Garbage and wrong-tag cursors.
                foreach (var garbage in new[] { "x", "n1.", "", "n", "n.1", "n1.x", "n-1.0", "n1.-1", "n1.0.0", " n1.0",
                                                "n99999999999999999999.0", "n1.99999999999999999999", "n1.2147483648" })
                {
                    var c = garbage;
                    Refusal(() => s.Neighbours(LevelKey, null, EdgeDirection.In, c, 10), "bad-cursor");
                }

                Refusal(() => s.Neighbours(LevelKey, null, EdgeDirection.In, nodesCursor, 10), "bad-cursor");
                Refusal(() => s.Nodes(new GraphNodeFilter(), neighboursCursor, 10), "bad-cursor");
                Refusal(() => s.Overlaps(new GraphNodeFilter(), new GraphNodeFilter(), nodesCursor, 10), "bad-cursor");

                // Valid ones are accepted before the delta.
                Assert.DoesNotThrow(() => s.Nodes(new GraphNodeFilter(), nodesCursor, 2));
                Assert.DoesNotThrow(() => s.Neighbours(LevelKey, null, EdgeDirection.In, neighboursCursor, 1));
                Assert.DoesNotThrow(() => s.Overlaps(elements, elements, overlapsCursor, 1));
            });

            await WithWrite(s, () => s.ApplyDelta(new[]
            {
                GraphDeltaRecord.UpsertNode(Node(Doc, "E9", GraphNodeKinds.Element, "New", "Ducts")),
            }));

            await WithRead(s, () =>
            {
                Refusal(() => s.Nodes(new GraphNodeFilter(), nodesCursor, 2), "stale-cursor");
                Refusal(() => s.Neighbours(LevelKey, null, EdgeDirection.In, neighboursCursor, 1), "stale-cursor");
                Refusal(() => s.Overlaps(elements, elements, overlapsCursor, 1), "stale-cursor");
                // A cursor from the new generation works.
                var fresh = s.Nodes(new GraphNodeFilter(), null, 2).NextCursor;
                Assert.DoesNotThrow(() => s.Nodes(new GraphNodeFilter(), fresh, 2));
            });
        }

        // ---- trace ----------------------------------------------------------------------------------------

        private static Fixture ConnectorChain(int length)
        {
            // E1 -has-connector-> C1 -connects-to-> C2 -> ... -> C<length>
            var f = new Fixture();
            f.Nodes.Add(Node(Doc, "E1", GraphNodeKinds.Element, "Start", "Ducts"));
            for (var i = 1; i <= length; i++)
            {
                f.Nodes.Add(Node(Doc, GraphKeys.ConnectorUid("E1", i), GraphNodeKinds.Connector, "C" + i));
            }

            f.Edges.Add(Edge(GraphEdgeKinds.HasConnector, E1, GraphKeys.ConnectorKey(E1, 1)));
            for (var i = 1; i < length; i++)
            {
                f.Edges.Add(Edge(GraphEdgeKinds.ConnectsTo, GraphKeys.ConnectorKey(E1, i), GraphKeys.ConnectorKey(E1, i + 1)));
            }

            return f;
        }

        [Test]
        public async Task Trace_DepthLimit()
        {
            var s = await LoadedAsync(ConnectorChain(4));
            await WithRead(s, () =>
            {
                Func<int, string> c = i => GraphKeys.ConnectorKey(E1, i);

                var d0 = s.Trace(E1, 0, null);
                Assert.That(d0.Hits, Is.Empty);
                Assert.That(d0.Truncated, Is.False);

                var d1 = s.Trace(E1, 1, null);
                Assert.That(d1.Hits.Select(h => h.Node.Key), Is.EqualTo(new[] { c(1) }));
                Assert.That(d1.Hits[0].Depth, Is.EqualTo(1));
                Assert.That(d1.Hits[0].ViaEdgeKind, Is.EqualTo(GraphEdgeKinds.HasConnector));
                Assert.That(d1.Hits[0].ParentKey, Is.EqualTo(E1));

                var d3 = s.Trace(E1, 3, null);
                Assert.That(d3.Hits.Select(h => h.Node.Key), Is.EqualTo(new[] { c(1), c(2), c(3) }));
                Assert.That(d3.Hits.Select(h => h.Depth), Is.EqualTo(new[] { 1, 2, 3 }));
                Assert.That(d3.Hits[1].ViaEdgeKind, Is.EqualTo(GraphEdgeKinds.ConnectsTo));
                Assert.That(d3.Hits[1].ParentKey, Is.EqualTo(c(1)));
                Assert.That(d3.Hits.Select(h => h.Node.Key), Does.Not.Contain(E1), "the start node is excluded");

                var d32 = s.Trace(E1, GraphStore.MaxTraceDepth, null);
                Assert.That(d32.Hits.Select(h => h.Node.Key), Is.EqualTo(new[] { c(1), c(2), c(3), c(4) }));
                Assert.That(d32.Truncated, Is.False);

                // Explicit kind lists: connects-to alone cannot leave the element at all.
                Assert.That(s.Trace(E1, 5, new[] { GraphEdgeKinds.ConnectsTo }).Hits, Is.Empty);
                Assert.That(s.Trace(c(2), 5, new[] { GraphEdgeKinds.ConnectsTo }).Hits.Select(h => h.Node.Key),
                    Is.EqualTo(new[] { c(3), c(4) }));
                Refusal(() => s.Trace(E1, 2, new[] { "friends-with" }), "invalid-edge");

                // Unknown start is an empty result, not an error.
                Assert.That(s.Trace("d1|nope", 3, null).Hits, Is.Empty);
            });
        }

        [Test]
        public async Task Trace_Loop_Terminates()
        {
            var f = new Fixture();
            f.Nodes.Add(Node(Doc, "E1", GraphNodeKinds.Element, "Owner", "Ducts"));
            f.Nodes.Add(Node(Doc, "E1#1", GraphNodeKinds.Connector, "A"));
            f.Nodes.Add(Node(Doc, "E1#2", GraphNodeKinds.Connector, "B"));
            f.Edges.Add(Edge(GraphEdgeKinds.ConnectsTo, GraphKeys.ConnectorKey(E1, 1), GraphKeys.ConnectorKey(E1, 2)));
            f.Edges.Add(Edge(GraphEdgeKinds.ConnectsTo, GraphKeys.ConnectorKey(E1, 2), GraphKeys.ConnectorKey(E1, 1)));
            var s = await LoadedAsync(f);
            await WithRead(s, () =>
            {
                var r = s.Trace(GraphKeys.ConnectorKey(E1, 1), GraphStore.MaxTraceDepth, null);
                Assert.That(r.Hits.Select(h => h.Node.Key), Is.EqualTo(new[] { GraphKeys.ConnectorKey(E1, 2) }),
                    "B once; the start A is excluded even though B points back at it");
                Assert.That(r.Truncated, Is.False);
            });
        }

        [Test]
        public async Task Trace_LimitTruncates()
        {
            var f = new Fixture();
            f.Nodes.Add(Node(Doc, "E1", GraphNodeKinds.Element, "Hub", "Ducts"));
            for (var i = 1; i <= 10; i++)
            {
                f.Nodes.Add(Node(Doc, GraphKeys.ConnectorUid("E1", i), GraphNodeKinds.Connector, "C" + i));
                f.Edges.Add(Edge(GraphEdgeKinds.HasConnector, E1, GraphKeys.ConnectorKey(E1, i)));
            }

            var s = await LoadedAsync(f);
            await WithRead(s, () =>
            {
                var r = s.Trace(E1, 3, null, 2);
                Assert.That(r.Hits, Has.Count.EqualTo(2));
                Assert.That(r.Truncated, Is.True);

                var exact = s.Trace(E1, 3, null, 10);
                Assert.That(exact.Hits, Has.Count.EqualTo(10));
                Assert.That(exact.Truncated, Is.False);

                var more = s.Trace(E1, 3, null, 500);
                Assert.That(more.Hits, Has.Count.EqualTo(10));
                Assert.That(more.Truncated, Is.False);
            });
        }

        [Test]
        public async Task Trace_Cancelled_Throws()
        {
            var s = await LoadedAsync(ConnectorChain(3000));
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                await WithRead(s, () =>
                {
                    Assert.Throws<OperationCanceledException>(() => s.Trace(E1, GraphStore.MaxTraceDepth, null, 500, cts.Token));
                });
            }

            // Without cancellation the same chain is walked up to the depth cap.
            await WithRead(s, () =>
            {
                var r = s.Trace(E1, GraphStore.MaxTraceDepth, null, 500);
                Assert.That(r.Hits, Has.Count.EqualTo(GraphStore.MaxTraceDepth));
            });
        }

        [Test]
        public async Task Overlaps_Cancelled_Throws()
        {
            var s = await LoadedAsync(Basic());
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                await WithRead(s, () =>
                {
                    Assert.Throws<OperationCanceledException>(() =>
                        s.Overlaps(new GraphNodeFilter(), new GraphNodeFilter(), null, 50, cts.Token));
                    Assert.Throws<OperationCanceledException>(() => s.GetByKey(E1, cts.Token));
                    Assert.Throws<OperationCanceledException>(() => s.Nodes(new GraphNodeFilter(), null, 50, cts.Token));
                    Assert.Throws<OperationCanceledException>(() => s.Neighbours(E1, null, EdgeDirection.Out, null, 50, cts.Token));
                });
            }
        }

        [Test]
        public async Task Trace_DepthOutOfRange_Throws()
        {
            var s = await LoadedAsync(Basic());
            await WithRead(s, () =>
            {
                Assert.Throws<ArgumentOutOfRangeException>(() => s.Trace(E1, 33, null));
                Assert.Throws<ArgumentOutOfRangeException>(() => s.Trace(E1, -1, null));
                Assert.DoesNotThrow(() => s.Trace(E1, 32, null));
                Assert.DoesNotThrow(() => s.Trace(E1, 0, null));
            });
        }

        // ---- overlaps -------------------------------------------------------------------------------------

        [Test]
        public async Task Overlaps_FindsPairs_RealCoordinates()
        {
            const double X = 350000, Y = 4500000;
            var f = new Fixture();
            // Slot order is load order: A1, A2, P1, P2, N1, N2, NB.
            f.Nodes.Add(Node("d1", "A1", GraphNodeKinds.Element, "A1", "Ducts", Box(X, Y, 10, X + 2, Y + 2, 12)));
            f.Nodes.Add(Node("d1", "A2", GraphNodeKinds.Element, "A2", "Ducts", Box(X + 1, Y + 1, 10, X + 3, Y + 3, 12)));
            f.Nodes.Add(Node("d2", "P1", GraphNodeKinds.Element, "P1", "Pipes", Box(X + 1.5, Y + 1.5, 11, X + 2.5, Y + 2.5, 11.5)));
            f.Nodes.Add(Node("d2", "P2", GraphNodeKinds.Element, "P2", "Pipes", Box(X, Y, 20, X + 2, Y + 2, 22))); // overlaps A1 in XY, not in Z
            f.Nodes.Add(Node("d1", "N1", GraphNodeKinds.Element, "N1", "Ducts", Box(-2000, -2000, 0, -1990, -1990, 3)));
            f.Nodes.Add(Node("d2", "N2", GraphNodeKinds.Element, "N2", "Pipes", Box(-1995, -1995, 1, -1985, -1985, 2)));
            f.Nodes.Add(Node("d1", "NB", GraphNodeKinds.Element, "no box", "Ducts"));
            var s = await LoadedAsync(f);

            var ducts = new GraphNodeFilter { Category = "Ducts" };
            var pipes = new GraphNodeFilter { Category = "Pipes" };
            Func<GraphOverlapPair, string> label = p => p.A.Name + "-" + p.B.Name;

            await WithRead(s, () =>
            {
                var page = s.Overlaps(ducts, pipes);
                Assert.That(page.TotalCount, Is.EqualTo(3));
                Assert.That(page.Truncated, Is.False);
                Assert.That(page.NextCursor, Is.Null);
                Assert.That(page.Items.Select(label), Is.EqualTo(new[] { "A1-P1", "A2-P1", "N1-N2" }),
                    "pair order is (A slot, B slot); P2 is disjoint in Z and so is not reported");

                // Document filters narrow.
                var d1Ducts = new GraphNodeFilter { Document = "d1", Category = "Ducts" };
                var d2 = new GraphNodeFilter { Document = "d2" };
                Assert.That(s.Overlaps(d1Ducts, d2).TotalCount, Is.EqualTo(3));
                var onlyN1 = s.Overlaps(new GraphNodeFilter { Document = "d1", NameContains = "n1" }, d2);
                Assert.That(onlyN1.Items.Select(label), Is.EqualTo(new[] { "N1-N2" }));
                Assert.That(s.Overlaps(new GraphNodeFilter { Document = "d9" }, d2).TotalCount, Is.EqualTo(0));

                // Reverse direction gives (A slot, B slot) in the other order.
                var rev = s.Overlaps(pipes, ducts);
                Assert.That(rev.Items.Select(label), Is.EqualTo(new[] { "P1-A1", "P1-A2", "N2-N1" }));

                // A pair shows up in both orders when both filters match both nodes.
                var all = s.Overlaps(new GraphNodeFilter { Document = "d1" }, new GraphNodeFilter { Document = "d1" });
                Assert.That(all.Items.Select(label), Is.EqualTo(new[] { "A1-A2", "A2-A1" }));

                // Paging by cursor is complete and consistent.
                var walked = new List<string>();
                string? cursor = null;
                var pages = 0;
                do
                {
                    var p = s.Overlaps(ducts, pipes, cursor, 2);
                    Assert.That(p.TotalCount, Is.EqualTo(3));
                    walked.AddRange(p.Items.Select(label));
                    cursor = p.NextCursor;
                    pages++;
                } while (cursor != null && pages < 5);

                Assert.That(pages, Is.EqualTo(2));
                Assert.That(walked, Is.EqualTo(new[] { "A1-P1", "A2-P1", "N1-N2" }));
            });
        }

        // ---- nodes ----------------------------------------------------------------------------------------

        [Test]
        public async Task Nodes_Filter()
        {
            var s = await LoadedAsync(Basic());
            await WithRead(s, () =>
            {
                Assert.That(s.Nodes(new GraphNodeFilter()).TotalCount, Is.EqualTo(12));
                Assert.That(s.Nodes(new GraphNodeFilter { Kind = "element" }).Items.Select(n => n.Key), Is.EquivalentTo(new[] { E1, E2, E3 }));
                Assert.That(s.Nodes(new GraphNodeFilter { Document = "d1" }).TotalCount, Is.EqualTo(12));
                Assert.That(s.Nodes(new GraphNodeFilter { Document = "D1" }).TotalCount, Is.EqualTo(0), "exact ordinal");
                Assert.That(s.Nodes(new GraphNodeFilter { Category = "Ducts" }).Items.Select(n => n.Key), Is.EquivalentTo(new[] { E1, E2 }));
                Assert.That(s.Nodes(new GraphNodeFilter { Category = "ducts" }).TotalCount, Is.EqualTo(0), "category is exact ordinal");
                Assert.That(s.Nodes(new GraphNodeFilter { NameContains = "PIPE" }).Items.Select(n => n.Key), Is.EqualTo(new[] { E3 }));
                Assert.That(s.Nodes(new GraphNodeFilter { NameContains = "duct" }).TotalCount, Is.EqualTo(3), "Duct One, Duct Two, Round Duct");
                Assert.That(s.Nodes(new GraphNodeFilter { Kind = "element", NameContains = "duct", Category = "Ducts" }).TotalCount, Is.EqualTo(2));

                var walked = new List<string>();
                string? cursor = null;
                var pages = 0;
                do
                {
                    var p = s.Nodes(new GraphNodeFilter { Kind = "connector" }, cursor, 2);
                    Assert.That(p.TotalCount, Is.EqualTo(6));
                    walked.AddRange(Keys(p));
                    cursor = p.NextCursor;
                    pages++;
                } while (cursor != null && pages < 10);

                Assert.That(pages, Is.EqualTo(3));
                Assert.That(walked.Distinct().Count(), Is.EqualTo(6));
            });
        }

        // ---- deltas ---------------------------------------------------------------------------------------

        [Test]
        public async Task Delta_Upsert_NewAndReplace()
        {
            var s = await LoadedAsync(Basic());
            var ducts = new GraphNodeFilter { Kind = "element", Category = "Ducts" };
            var pipes = new GraphNodeFilter { Kind = "element", Category = "Pipes" };

            await WithRead(s, () =>
            {
                Assert.That(s.Overlaps(ducts, ducts).TotalCount, Is.EqualTo(2), "E1<->E2 overlap, both orders");
                Assert.That(s.Overlaps(ducts, pipes).TotalCount, Is.EqualTo(0));
            });

            var gen = s.Generation;
            await WithWrite(s, () => s.ApplyDelta(new[]
            {
                // New node.
                GraphDeltaRecord.UpsertNode(Node(Doc, "E4", GraphNodeKinds.Element, "Duct Four", "Ducts", Box(20, 20, 20, 22, 22, 22))),
                // Replacement of E1: new name, moved box (now overlaps E3, no longer E2).
                GraphDeltaRecord.UpsertNode(Node(Doc, "E1", GraphNodeKinds.Element, "Renamed", "Ducts", Box(11, 11, 11, 13, 13, 13))),
            }));
            Assert.That(s.Generation, Is.EqualTo(gen + 1));

            await WithRead(s, () =>
            {
                var counts = s.CountsByKind();
                Assert.That(counts.NodesByKind[GraphNodeKinds.Element], Is.EqualTo(4));
                Assert.That(s.GetByKey(GraphKeys.NodeKey(Doc, "E4"))!.Name, Is.EqualTo("Duct Four"));
                Assert.That(s.GetByKey(E1)!.Name, Is.EqualTo("Renamed"));

                // Edges are kept across the replacement.
                var out1 = s.Neighbours(E1, null, EdgeDirection.Out);
                Assert.That(out1.TotalCount, Is.EqualTo(5));
                Assert.That(counts.EdgesByKind[GraphEdgeKinds.HasConnector], Is.EqualTo(6));

                // The grid follows the move: old position no longer overlaps, new does.
                var renamed = new GraphNodeFilter { NameContains = "Renamed" };
                var overlapsPipes = s.Overlaps(renamed, pipes);
                Assert.That(overlapsPipes.Items.Select(p => p.A.Key + ">" + p.B.Key), Is.EqualTo(new[] { E1 + ">" + E3 }));
                var overlapsDucts = s.Overlaps(renamed, new GraphNodeFilter { NameContains = "Duct Two" });
                Assert.That(overlapsDucts.TotalCount, Is.EqualTo(0), "E1 left E2's position");

                // The B side: querying FROM the pipe at E1's new position must find E1 through the grid, which
                // only works if the grid box moved with the upsert (the A side above is a query from E1's new box).
                var fromPipe = s.Overlaps(pipes, renamed);
                Assert.That(fromPipe.Items.Select(p => p.A.Key + ">" + p.B.Key), Is.EqualTo(new[] { E3 + ">" + E1 }));
                var fromOldNeighbour = s.Overlaps(new GraphNodeFilter { NameContains = "Duct Two" }, renamed);
                Assert.That(fromOldNeighbour.TotalCount, Is.EqualTo(0), "E2 no longer reaches E1 from the other side either");
                Assert.That(s.Overlaps(ducts, ducts).TotalCount, Is.EqualTo(0));
            });

            // An invalid record refuses the whole call and names its index.
            using (await s.Lease.AcquireWriteAsync())
            {
                var before = s.Generation;
                var ex = Refusal(() => s.ApplyDelta(new[]
                {
                    GraphDeltaRecord.UpsertNode(Node(Doc, "E5", GraphNodeKinds.Element, "ok", "Ducts")),
                    GraphDeltaRecord.UpsertNode(Node(Doc, "E6", GraphNodeKinds.Element, "bad", "Ducts", Box(5, 0, 0, 1, 1, 1))),
                }), "invalid-node");
                Assert.That(ex.Message, Does.Contain("record 1"), "names the record index");
                Assert.That(s.Generation, Is.EqualTo(before));
                Assert.That(s.GetByKey(GraphKeys.NodeKey(Doc, "E5")), Is.Null);
            }
        }

        [Test]
        public async Task Delta_CoordinateBeyondMax_RefusedAtomically()
        {
            var s = await LoadedAsync(Basic());
            var ducts = new GraphNodeFilter { Kind = "element", Category = "Ducts" };

            var recs = new List<GraphDeltaRecord>();
            for (var i = 0; i < 1100; i++)
            {
                var x = 100.0 + i * 3;
                recs.Add(GraphDeltaRecord.UpsertNode(Node(Doc, "V" + i, GraphNodeKinds.Element, "V" + i, "Ducts", Box(x, 0, 0, x + 2, 2, 2))));
            }

            // Finite, but its extent (2e308) is not: the original audit failure was a throw from the grid
            // rebuild AFTER the earlier records had been applied.
            recs.Add(GraphDeltaRecord.UpsertNode(Node(Doc, "FAR", GraphNodeKinds.Element, "far", "Ducts", Box(-1e308, -1e308, 0, 1e308, 1e308, 1))));

            string before;
            using (await s.Lease.AcquireWriteAsync())
            {
                before = Snapshot(s);
                var overlapsBefore = s.Overlaps(ducts, ducts).TotalCount;
                var ex = Refusal(() => s.ApplyDelta(recs), "invalid-node");
                Assert.That(ex.Message, Does.Contain("record 1100"));
                Assert.That(Snapshot(s), Is.EqualTo(before), "nothing applied, generation unchanged");
                Assert.That(s.GetByKey(GraphKeys.NodeKey(Doc, "V0")), Is.Null);
                Assert.That(s.GetByKey(GraphKeys.NodeKey(Doc, "FAR")), Is.Null);
                Assert.That(s.Overlaps(ducts, ducts).TotalCount, Is.EqualTo(overlapsBefore));
                Assert.That(overlapsBefore, Is.EqualTo(2), "E1<->E2, both orders");
            }

            // The same delta without the far node applies fine, so the 1100 records were valid on their own.
            recs.RemoveAt(recs.Count - 1);
            await WithWrite(s, () => s.ApplyDelta(recs));
            Assert.That(await WithRead(s, () => s.GetByKey(GraphKeys.NodeKey(Doc, "V1099"))), Is.Not.Null);
        }

        [Test]
        public async Task Delta_ReplaceOutEdges()
        {
            var s = await LoadedAsync(Basic());
            var c1 = GraphKeys.ConnectorKey(E1, 1);
            await WithWrite(s, () => s.ApplyDelta(new[]
            {
                GraphDeltaRecord.ReplaceOutEdges(E1, new[]
                {
                    Edge(GraphEdgeKinds.OnLevel, E1, LevelKey),
                    Edge(GraphEdgeKinds.OnLevel, E1, LevelKey), // duplicate
                    Edge(GraphEdgeKinds.InstanceOf, E1, TypeKey),
                }),
            }));

            await WithRead(s, () =>
            {
                var outs = s.Neighbours(E1, null, EdgeDirection.Out);
                Assert.That(outs.TotalCount, Is.EqualTo(2), "deduped; the connectors and in-model edge are gone");
                Assert.That(Keys(outs), Is.EquivalentTo(new[] { LevelKey, TypeKey }));

                // Mirrored In lists.
                Assert.That(s.Neighbours(c1, GraphEdgeKinds.HasConnector, EdgeDirection.In).TotalCount, Is.EqualTo(0));
                Assert.That(s.Neighbours(DocKey, GraphEdgeKinds.InModel, EdgeDirection.In).TotalCount, Is.EqualTo(2));
                Assert.That(s.Neighbours(LevelKey, GraphEdgeKinds.OnLevel, EdgeDirection.In).TotalCount, Is.EqualTo(3));

                var counts = s.CountsByKind();
                Assert.That(counts.EdgesByKind[GraphEdgeKinds.HasConnector], Is.EqualTo(4));
                Assert.That(counts.EdgesByKind[GraphEdgeKinds.InModel], Is.EqualTo(2));
                Assert.That(counts.EdgesByKind[GraphEdgeKinds.OnLevel], Is.EqualTo(3));
                Assert.That(counts.EdgesByKind[GraphEdgeKinds.ConnectsTo], Is.EqualTo(1), "an edge from another node is untouched");
            });

            // Refusals leave everything unchanged.
            using (await s.Lease.AcquireWriteAsync())
            {
                var gen = s.Generation;
                Refusal(() => s.ApplyDelta(new[]
                {
                    GraphDeltaRecord.UpsertNode(Node(Doc, "E7", GraphNodeKinds.Element, "partial?", "Ducts")),
                    GraphDeltaRecord.ReplaceOutEdges(GraphKeys.NodeKey(Doc, "ghost"), new[]
                    {
                        Edge(GraphEdgeKinds.OnLevel, GraphKeys.NodeKey(Doc, "ghost"), LevelKey),
                    }),
                }), "unknown-key");
                Refusal(() => s.ApplyDelta(new[]
                {
                    GraphDeltaRecord.UpsertNode(Node(Doc, "E7", GraphNodeKinds.Element, "partial?", "Ducts")),
                    GraphDeltaRecord.ReplaceOutEdges(E2, new[]
                    {
                        Edge(GraphEdgeKinds.OnLevel, E2, GraphKeys.NodeKey(Doc, "missing")),
                    }),
                }), "dangling-edge");
                Refusal(() => s.ApplyDelta(new[]
                {
                    GraphDeltaRecord.ReplaceOutEdges(E2, new[] { Edge("friends-with", E2, LevelKey) }),
                }), "invalid-edge");

                Assert.That(s.Generation, Is.EqualTo(gen));
                Assert.That(s.GetByKey(GraphKeys.NodeKey(Doc, "E7")), Is.Null, "a single-pass apply would have kept E7");
                Assert.That(s.Neighbours(E2, null, EdgeDirection.Out).TotalCount, Is.EqualTo(5), "E2's edges are intact");
            }

            // A node upserted earlier in the same call is a valid target.
            await WithWrite(s, () => s.ApplyDelta(new[]
            {
                GraphDeltaRecord.UpsertNode(Node(Doc, "E8", GraphNodeKinds.Element, "new target", "Ducts")),
                GraphDeltaRecord.ReplaceOutEdges(E2, new[] { Edge(GraphEdgeKinds.HostedOn, E2, GraphKeys.NodeKey(Doc, "E8")) }),
            }));
            Assert.That(await WithRead(s, () => s.Neighbours(E2, GraphEdgeKinds.HostedOn, EdgeDirection.Out).TotalCount), Is.EqualTo(1));
        }

        [Test]
        public async Task Delta_ReplaceOutEdges_EdgeFromMustMatchRecordFrom()
        {
            var s = await LoadedAsync(Basic());
            using (await s.Lease.AcquireWriteAsync())
            {
                var before = Snapshot(s);
                // The factory refuses a mismatched edge, but Edges is a live list: a record can still reach
                // the store carrying an edge that starts elsewhere, and the store must not write E1's adjacency.
                var mismatched = GraphDeltaRecord.ReplaceOutEdges(E2, new[] { Edge(GraphEdgeKinds.OnLevel, E2, LevelKey) });
                mismatched.Edges!.Add(Edge(GraphEdgeKinds.OnLevel, E1, LevelKey));
                var ex = Refusal(() => s.ApplyDelta(new[]
                {
                    GraphDeltaRecord.UpsertNode(Node(Doc, "E7", GraphNodeKinds.Element, "partial?", "Ducts")),
                    mismatched,
                }), "invalid-edge");
                Assert.That(ex.Message, Does.Contain("record 1"));
                Assert.That(Snapshot(s), Is.EqualTo(before));
                Assert.That(s.GetByKey(GraphKeys.NodeKey(Doc, "E7")), Is.Null);
                Assert.That(s.Neighbours(E1, null, EdgeDirection.Out).TotalCount, Is.EqualTo(5));
                Assert.That(s.Neighbours(E2, null, EdgeDirection.Out).TotalCount, Is.EqualTo(5));
            }
        }

        [Test]
        public async Task Delta_UpsertConnector_DeleteOwner_EdgeToConnector_Dangling()
        {
            var s = await LoadedAsync(Basic());
            var fresh = GraphKeys.ConnectorKey(E3, 9); // a connector of E3 that is NOT in the store yet
            using (await s.Lease.AcquireWriteAsync())
            {
                var before = Snapshot(s);
                var ex = Refusal(() => s.ApplyDelta(new[]
                {
                    GraphDeltaRecord.UpsertNode(Node(Doc, GraphKeys.ConnectorUid("E3", 9), GraphNodeKinds.Connector, "new connector")),
                    GraphDeltaRecord.DeleteNode(E3), // takes E3#9 (added earlier in this call) with it
                    GraphDeltaRecord.ReplaceOutEdges(E2, new[] { Edge(GraphEdgeKinds.ConnectsTo, E2, fresh) }),
                }), "dangling-edge");
                Assert.That(ex.Message, Does.Contain("record 2"));
                Assert.That(Snapshot(s), Is.EqualTo(before));
                Assert.That(s.GetByKey(E3), Is.Not.Null);
                Assert.That(s.GetByKey(fresh), Is.Null);
            }
        }

        [Test]
        public async Task Delta_DeleteNode()
        {
            var s = await LoadedAsync(Basic());

            // T1 has three incoming instance-of edges and no connector descendants.
            await WithWrite(s, () => s.ApplyDelta(new[] { GraphDeltaRecord.DeleteNode(TypeKey) }));

            await WithRead(s, () =>
            {
                Assert.That(s.GetByKey(TypeKey), Is.Null);
                Assert.That(s.Neighbours(E1, GraphEdgeKinds.InstanceOf, EdgeDirection.Out).TotalCount, Is.EqualTo(0));
                var counts = s.CountsByKind();
                Assert.That(counts.NodesByKind[GraphNodeKinds.ElementType], Is.EqualTo(0));
                Assert.That(counts.EdgesByKind[GraphEdgeKinds.InstanceOf], Is.EqualTo(0));
                Assert.That(s.Nodes(new GraphNodeFilter()).TotalCount, Is.EqualTo(11));
            });

            // Deleting E2 removes its edges in both directions (its own connectors follow, see the cascade test).
            await WithWrite(s, () => s.ApplyDelta(new[] { GraphDeltaRecord.DeleteNode(E2) }));
            await WithRead(s, () =>
            {
                Assert.That(s.GetByKey(E2), Is.Null);
                Assert.That(s.Neighbours(LevelKey, GraphEdgeKinds.OnLevel, EdgeDirection.In).TotalCount, Is.EqualTo(2));
                Assert.That(s.Neighbours(DocKey, GraphEdgeKinds.InModel, EdgeDirection.In).TotalCount, Is.EqualTo(2));
                Assert.That(s.CountsByKind().NodesByKind[GraphNodeKinds.Element], Is.EqualTo(2));
            });

            // Absent key: no-op, but the generation still moves (a successful ApplyDelta).
            var gen = s.Generation;
            var nodesBefore = await WithRead(s, () => s.Nodes(new GraphNodeFilter()).TotalCount);
            await WithWrite(s, () => s.ApplyDelta(new[] { GraphDeltaRecord.DeleteNode("d1|never-existed") }));
            Assert.That(s.Generation, Is.EqualTo(gen + 1));
            Assert.That(await WithRead(s, () => s.Nodes(new GraphNodeFilter()).TotalCount), Is.EqualTo(nodesBefore));

            // A later upsert reuses a freed slot rather than appending: Nodes() lists in slot order, so a
            // reused hole shows up before the last original slot.
            await WithWrite(s, () => s.ApplyDelta(new[]
            {
                GraphDeltaRecord.UpsertNode(Node(Doc, "T2", GraphNodeKinds.ElementType, "Replacement type")),
            }));
            var after = await WithRead(s, () => s.Nodes(new GraphNodeFilter()).Items.Select(n => n.Key).ToList());
            var newIndex = after.IndexOf(GraphKeys.NodeKey(Doc, "T2"));
            Assert.That(newIndex, Is.GreaterThanOrEqualTo(0));
            Assert.That(newIndex, Is.LessThan(after.Count - 1), "reused a hole instead of appending at the end");
        }

        [Test]
        public async Task Delta_DeleteNode_CascadesConnectors()
        {
            var f = Basic();
            // E10 shares the textual prefix "d1|E1" with E1 but is NOT one of its connector descendants.
            var e10 = GraphKeys.NodeKey(Doc, "E10");
            f.Nodes.Add(Node(Doc, "E10", GraphNodeKinds.Element, "Ten", "Ducts"));
            f.Nodes.Add(Node(Doc, GraphKeys.ConnectorUid("E10", 1), GraphNodeKinds.Connector, "Ten/1"));
            f.Edges.Add(Edge(GraphEdgeKinds.HasConnector, e10, GraphKeys.ConnectorKey(e10, 1)));
            var s = await LoadedAsync(f);
            var e1c1 = GraphKeys.ConnectorKey(E1, 1);
            var e1c2 = GraphKeys.ConnectorKey(E1, 2);
            var e2c1 = GraphKeys.ConnectorKey(E2, 1);

            await WithWrite(s, () => s.ApplyDelta(new[] { GraphDeltaRecord.DeleteNode(E1) }));

            await WithRead(s, () =>
            {
                Assert.That(s.GetByKey(E1), Is.Null);
                Assert.That(s.GetByKey(e1c1), Is.Null, "connector nodes follow their owner");
                Assert.That(s.GetByKey(e1c2), Is.Null);
                Assert.That(s.GetByKey(e10), Is.Not.Null, "'d1|E10' does not start with 'd1|E1#'");
                Assert.That(s.GetByKey(GraphKeys.ConnectorKey(e10, 1)), Is.Not.Null);
                Assert.That(s.GetByKey(GraphKeys.ConnectorKey(E2, 2)), Is.Not.Null);

                // The edge from the deleted connector E1#2 into E2#1 went with it.
                Assert.That(s.Neighbours(e2c1, GraphEdgeKinds.ConnectsTo, EdgeDirection.In).TotalCount, Is.EqualTo(0));
                Assert.That(s.Neighbours(e2c1, GraphEdgeKinds.HasConnector, EdgeDirection.In).TotalCount, Is.EqualTo(1));

                var counts = s.CountsByKind();
                Assert.That(counts.NodesByKind[GraphNodeKinds.Element], Is.EqualTo(3), "E2, E3, E10");
                Assert.That(counts.NodesByKind[GraphNodeKinds.Connector], Is.EqualTo(5), "E2x2, E3x2, E10x1");
                Assert.That(counts.EdgesByKind[GraphEdgeKinds.ConnectsTo], Is.EqualTo(0));
                Assert.That(counts.EdgesByKind[GraphEdgeKinds.HasConnector], Is.EqualTo(5));
                Assert.That(counts.EdgesByKind[GraphEdgeKinds.InModel], Is.EqualTo(2));
            });

            // The cascade is part of the all-or-nothing pass: after "delete E2", an edge to E2's connector
            // is dangling, and the whole call is refused with nothing applied.
            using (await s.Lease.AcquireWriteAsync())
            {
                var gen = s.Generation;
                Refusal(() => s.ApplyDelta(new[]
                {
                    GraphDeltaRecord.DeleteNode(E2),
                    GraphDeltaRecord.ReplaceOutEdges(E3, new[] { Edge(GraphEdgeKinds.ConnectsTo, E3, GraphKeys.ConnectorKey(E2, 2)) }),
                }), "dangling-edge");
                Assert.That(s.Generation, Is.EqualTo(gen));
                Assert.That(s.GetByKey(E2), Is.Not.Null);
                Assert.That(s.GetByKey(GraphKeys.ConnectorKey(E2, 2)), Is.Not.Null);
            }

            // Delete-then-reupsert of a connector in one call is valid.
            await WithWrite(s, () => s.ApplyDelta(new[]
            {
                GraphDeltaRecord.DeleteNode(E3),
                GraphDeltaRecord.UpsertNode(Node(Doc, GraphKeys.ConnectorUid("E3", 1), GraphNodeKinds.Connector, "reborn")),
            }));
            Assert.That(await WithRead(s, () => s.GetByKey(GraphKeys.ConnectorKey(E3, 1))!.Name), Is.EqualTo("reborn"));
            Assert.That(await WithRead(s, () => s.GetByKey(GraphKeys.ConnectorKey(E3, 2))), Is.Null);
        }

        private static Fixture TwoDocuments()
        {
            var f = Basic();
            f.Nodes.Add(Node("d2", GraphKeys.DocumentUid, GraphNodeKinds.Document, "Doc Two"));
            f.Nodes.Add(Node("d2", "X1", GraphNodeKinds.Element, "Other", "Pipes", Box(100, 100, 0, 101, 101, 1)));
            f.Edges.Add(Edge(GraphEdgeKinds.InModel, GraphKeys.NodeKey("d2", "X1"), GraphKeys.NodeKey("d2", GraphKeys.DocumentUid)));
            // A cross-document edge into d1 (what a link would produce).
            f.Edges.Add(Edge(GraphEdgeKinds.OnLevel, GraphKeys.NodeKey("d2", "X1"), LevelKey));
            return f;
        }

        [Test]
        public async Task Delta_ReplaceDocument_MarksStale()
        {
            var f = TwoDocuments();
            var s = await LoadedAsync(f);
            var genBefore = s.Generation;
            var nodesBefore = await WithRead(s, () => s.Nodes(new GraphNodeFilter()).Items.Select(n => n.Key).ToList());
            var countsBefore = await WithRead(s, () => s.CountsByKind());

            await WithRead(s, () =>
            {
                Assert.That(s.IsDocumentStale("d1"), Is.False);
                Assert.That(s.IsDocumentStale("d2"), Is.False);
                Assert.That(s.StaleDocuments(), Is.Empty);
            });

            await WithWrite(s, () => s.ApplyDelta(new[] { GraphDeltaRecord.ReplaceDocument("d1") }));
            Assert.That(s.Generation, Is.EqualTo(genBefore + 1));

            await WithRead(s, () =>
            {
                // Nodes and edges are all still there.
                var nodesAfter = s.Nodes(new GraphNodeFilter()).Items.Select(n => n.Key).ToList();
                Assert.That(nodesAfter, Is.EqualTo(nodesBefore));
                Assert.That(s.GetByKey(DocKey), Is.Not.Null, "the $document node stays");
                Assert.That(s.GetByKey(E1), Is.Not.Null);
                Assert.That(s.Neighbours(LevelKey, GraphEdgeKinds.OnLevel, EdgeDirection.In).TotalCount, Is.EqualTo(4), "including the cross-document edge");
                var countsAfter = s.CountsByKind();
                foreach (var kind in GraphNodeKinds.All) Assert.That(countsAfter.NodesByKind[kind], Is.EqualTo(countsBefore.NodesByKind[kind]), kind);
                foreach (var kind in GraphEdgeKinds.All) Assert.That(countsAfter.EdgesByKind[kind], Is.EqualTo(countsBefore.EdgesByKind[kind]), kind);

                // Only d1 is flagged.
                Assert.That(s.IsDocumentStale("d1"), Is.True);
                Assert.That(s.IsDocumentStale("d2"), Is.False);
                Assert.That(s.IsDocumentStale("D1"), Is.False, "ordinal");
                Assert.That(s.StaleDocuments(), Is.EqualTo(new[] { "d1" }));
            });

            // The flag survives later deltas; a second document joins the sorted list; re-flagging is idempotent.
            await WithWrite(s, () => s.ApplyDelta(new[]
            {
                GraphDeltaRecord.UpsertNode(Node("d1", "E1", GraphNodeKinds.Element, "Still there", "Ducts")),
                GraphDeltaRecord.ReplaceDocument("d2"),
                GraphDeltaRecord.ReplaceDocument("d1"),
            }));
            await WithRead(s, () =>
            {
                Assert.That(s.StaleDocuments(), Is.EqualTo(new[] { "d1", "d2" }));
                Assert.That(s.GetByKey(E1)!.Name, Is.EqualTo("Still there"));
            });

            // An unknown document is refused as a whole.
            using (await s.Lease.AcquireWriteAsync())
            {
                var gen = s.Generation;
                Refusal(() => s.ApplyDelta(new[]
                {
                    GraphDeltaRecord.UpsertNode(Node("d1", "E77", GraphNodeKinds.Element, "x", "Ducts")),
                    GraphDeltaRecord.ReplaceDocument("nope"),
                }), "unknown-key");
                Assert.That(s.Generation, Is.EqualTo(gen));
                Assert.That(s.GetByKey(GraphKeys.NodeKey("d1", "E77")), Is.Null);
            }

            // BulkLoad starts from a clean stale set; so does Clear.
            await WithWrite(s, () => s.BulkLoad(f.Nodes, f.Edges));
            await WithRead(s, () =>
            {
                Assert.That(s.IsDocumentStale("d1"), Is.False);
                Assert.That(s.StaleDocuments(), Is.Empty);
            });

            await WithWrite(s, () => s.ApplyDelta(new[] { GraphDeltaRecord.ReplaceDocument("d2") }));
            Assert.That(await WithRead(s, () => s.IsDocumentStale("d2")), Is.True);
            await WithWrite(s, () => s.Clear());
            await WithRead(s, () =>
            {
                Assert.That(s.IsDocumentStale("d2"), Is.False);
                Assert.That(s.StaleDocuments(), Is.Empty);
                Assert.That(s.Nodes(new GraphNodeFilter()).TotalCount, Is.EqualTo(0));
            });
        }

        [Test]
        public async Task Delta_DeleteDocumentNode_ClearsStaleMark()
        {
            var s = await LoadedAsync(TwoDocuments());
            await WithWrite(s, () => s.ApplyDelta(new[]
            {
                GraphDeltaRecord.ReplaceDocument("d1"),
                GraphDeltaRecord.ReplaceDocument("d2"),
            }));
            Assert.That(await WithRead(s, () => s.StaleDocuments()), Is.EqualTo(new[] { "d1", "d2" }));

            // Removing a node that is not the document node (E1 and, by the cascade, its connectors) leaves the mark.
            await WithWrite(s, () => s.ApplyDelta(new[] { GraphDeltaRecord.DeleteNode(E1) }));
            await WithRead(s, () =>
            {
                Assert.That(s.GetByKey(E1), Is.Null);
                Assert.That(s.GetByKey(GraphKeys.ConnectorKey(E1, 1)), Is.Null, "the cascade ran");
                Assert.That(s.IsDocumentStale("d1"), Is.True, "only removing the $document node clears the mark");
                Assert.That(s.StaleDocuments(), Is.EqualTo(new[] { "d1", "d2" }));
            });

            await WithWrite(s, () => s.ApplyDelta(new[] { GraphDeltaRecord.DeleteNode(DocKey) }));
            await WithRead(s, () =>
            {
                Assert.That(s.GetByKey(DocKey), Is.Null);
                Assert.That(s.IsDocumentStale("d1"), Is.False, "the document is gone, so is its stale mark");
                Assert.That(s.IsDocumentStale("d2"), Is.True, "another document's mark is untouched");
                Assert.That(s.StaleDocuments(), Is.EqualTo(new[] { "d2" }));
            });

            // Re-adding the document node does not resurrect the mark, and a delete after a flag in one call clears it.
            await WithWrite(s, () => s.ApplyDelta(new[]
            {
                GraphDeltaRecord.UpsertNode(Node(Doc, GraphKeys.DocumentUid, GraphNodeKinds.Document, "Doc One again")),
            }));
            Assert.That(await WithRead(s, () => s.IsDocumentStale("d1")), Is.False);

            var d2Key = GraphKeys.NodeKey("d2", GraphKeys.DocumentUid);
            await WithWrite(s, () => s.ApplyDelta(new[]
            {
                GraphDeltaRecord.ReplaceDocument("d1"),
                GraphDeltaRecord.DeleteNode(DocKey),
                GraphDeltaRecord.DeleteNode(d2Key),
            }));
            await WithRead(s, () =>
            {
                Assert.That(s.StaleDocuments(), Is.Empty);
                Assert.That(s.Documents(), Is.Empty);
            });
        }

        [Test]
        public async Task Clear_EmptiesAndBumpsGeneration()
        {
            var s = await LoadedAsync(Basic());
            await WithWrite(s, () => s.Clear());
            Assert.That(s.Generation, Is.EqualTo(2));
            await WithRead(s, () =>
            {
                var counts = s.CountsByKind();
                Assert.That(counts.NodesByKind.Values.Sum(), Is.EqualTo(0));
                Assert.That(counts.EdgesByKind.Values.Sum(), Is.EqualTo(0));
                Assert.That(s.GetByKey(E1), Is.Null);
                Assert.That(s.Overlaps(new GraphNodeFilter(), new GraphNodeFilter()).TotalCount, Is.EqualTo(0));
            });

            // The store is usable again after Clear.
            await WithWrite(s, () => s.ApplyDelta(new[]
            {
                GraphDeltaRecord.UpsertNode(Node(Doc, "E1", GraphNodeKinds.Element, "back", "Ducts", Box(0, 0, 0, 1, 1, 1))),
            }));
            Assert.That(await WithRead(s, () => s.GetByKey(E1)!.Name), Is.EqualTo("back"));
        }

        [Test]
        public async Task Delta_ManyBoxes_StillFindsOverlaps()
        {
            // From an EMPTY store every added box lands in the overflow list (past the rebuild threshold the
            // end-of-delta rebuild may kick in; this test cannot observe which, only that Overlaps is right
            // either way).
            var s = new GraphStore();
            await WithWrite(s, () => s.BulkLoad(new GraphNode[0], new GraphEdge[0]));
            var recs = new List<GraphDeltaRecord>();
            for (var i = 0; i < 2000; i++)
            {
                var x = 350000.0 + i * 3;
                recs.Add(GraphDeltaRecord.UpsertNode(Node(Doc, "B" + i, GraphNodeKinds.Element, "B" + i, i % 2 == 0 ? "Ducts" : "Pipes",
                    Box(x, 4500000, 0, x + 2, 4500002, 2))));
            }

            // One extra pipe straddling B10 (x 350030..350032) and B11 (350033..350035).
            recs.Add(GraphDeltaRecord.UpsertNode(Node(Doc, "BX", GraphNodeKinds.Element, "BX", "Pipes",
                Box(350031, 4500001, 1, 350034, 4500003, 3))));
            await WithWrite(s, () => s.ApplyDelta(recs));

            await WithRead(s, () =>
            {
                var ducts = s.Overlaps(new GraphNodeFilter { Category = "Ducts" }, new GraphNodeFilter { NameContains = "BX" });
                Assert.That(ducts.Items.Select(p => p.A.Name), Is.EqualTo(new[] { "B10" }));
                var pipes = s.Overlaps(new GraphNodeFilter { Category = "Pipes" }, new GraphNodeFilter { NameContains = "BX" });
                Assert.That(pipes.Items.Select(p => p.A.Name), Is.EqualTo(new[] { "B11" }));
            });
        }

        [Test]
        public async Task Overlaps_VisitCap_StopsScanAndTruncates()
        {
            // 300 boxes stacked in one grid cell (half-metre boxes, 1 m cells), and one matching B target in
            // the LAST slot. The budget is charged one unit per grid cell visited, per cell entry examined and
            // per candidate: a scan of the first A alone costs 1 + 300 + 300.
            const int n = 300;
            var f = new Fixture();
            for (var i = 0; i < n - 1; i++)
                f.Nodes.Add(Node(Doc, "S" + i, GraphNodeKinds.Element, "S" + i, "Ducts", Box(0, 0, 0, 0.5, 0.5, 1)));
            f.Nodes.Add(Node(Doc, "LAST", GraphNodeKinds.Element, "LAST", "Pipes", Box(0, 0, 0, 0.5, 0.5, 1)));
            var s = await LoadedAsync(f);
            var any = new GraphNodeFilter();
            var wantsLast = new GraphNodeFilter { Category = "Pipes" };
            var wantsNothing = new GraphNodeFilter { Category = "Nope" };
            const long ample = 10L * n * n;

            await WithRead(s, () =>
            {
                // Non-matching filter: every candidate is visited and rejected, no pair is ever found.
                var full = s.OverlapsCore(any, wantsNothing, null, 50, ample);
                Assert.That(full.TotalCount, Is.EqualTo(0));
                Assert.That(full.Truncated, Is.False, "the whole scan fits under the cap");

                var capped = s.OverlapsCore(any, wantsNothing, null, 50, 1000);
                Assert.That(capped.TotalCount, Is.EqualTo(0));
                Assert.That(capped.Truncated, Is.True);

                // The scan really stops at the cap: the only matching node is the 300th candidate of the
                // first A. A cap of 450 runs out in that candidate loop (301 spent on the cell walk), a cap
                // of 100 runs out inside the cell walk itself; neither reaches it. An ample cap finds all 299 pairs.
                foreach (var cap in new long[] { 450, 100 })
                {
                    var early = s.OverlapsCore(any, wantsLast, null, 50, cap);
                    Assert.That(early.TotalCount, Is.EqualTo(0), "stopped before the matching candidate, cap " + cap);
                    Assert.That(early.Truncated, Is.True, "cap " + cap);
                }

                var all = s.OverlapsCore(any, wantsLast, null, 50, ample);
                Assert.That(all.TotalCount, Is.EqualTo(n - 1));
                Assert.That(all.Truncated, Is.False);

                // The public call uses the real cap.
                Assert.That(s.Overlaps(any, wantsLast).TotalCount, Is.EqualTo(n - 1));
                Assert.That(s.Overlaps(any, wantsLast).Truncated, Is.False);
                Assert.That(GraphStore.MaxOverlapVisits, Is.EqualTo(10_000_000L));
            });
        }

        [Test]
        public async Task Overlaps_VisitCap_ChargesGridCellWalk()
        {
            // 100 boxes, each 32 x 32 cells (the 1024-cell storage maximum), stacked. Only 100 candidates per
            // query, but every query walks 1024 cells holding 100 entries each: 100 x 102,400 entry visits for the
            // whole scan. A cap that counted candidates alone (100 x 100 = 10,000) would never trip at 50,000.
            const int n = 100;
            var f = new Fixture();
            for (var i = 0; i < n - 1; i++)
                f.Nodes.Add(Node(Doc, "W" + i, GraphNodeKinds.Element, "W" + i, "Ducts", Box(0, 0, 0, 31.5, 31.5, 1)));
            f.Nodes.Add(Node(Doc, "LAST", GraphNodeKinds.Element, "LAST", "Pipes", Box(0, 0, 0, 31.5, 31.5, 1)));
            var s = await LoadedAsync(f);
            var any = new GraphNodeFilter();
            var wantsLast = new GraphNodeFilter { Category = "Pipes" };
            var wantsNothing = new GraphNodeFilter { Category = "Nope" };

            await WithRead(s, () =>
            {
                var capped = s.OverlapsCore(any, wantsNothing, null, 50, 50_000);
                Assert.That(capped.TotalCount, Is.EqualTo(0));
                Assert.That(capped.Truncated, Is.True, "the cell walk alone exceeds the cap");

                // Early stop: the matching node is a candidate of the first A, but the first A's cell walk
                // already costs more than the cap, so nothing is reported.
                var early = s.OverlapsCore(any, wantsLast, null, 50, 50_000);
                Assert.That(early.TotalCount, Is.EqualTo(0));
                Assert.That(early.Truncated, Is.True);

                // With room for the whole walk the same query is complete.
                var all = s.OverlapsCore(any, wantsLast, null, 50, 100_000_000);
                Assert.That(all.TotalCount, Is.EqualTo(n - 1));
                Assert.That(all.Truncated, Is.False);
            });
        }

        [Test]
        public async Task Overlaps_SiteSpanningBox_DoesNotMakeEveryQueryLinearInStoreSize()
        {
            // One site-spanning box in slot 0 is the first A and gathers a candidate list as long as the store.
            // Whatever scratch state the dedupe keeps must not then cost O(that size) for every later query
            // (HashSet.Clear() is O(capacity): 400k boxes took 13.8 s, the same model without the site box 0.6 s).
            const int cols = 600, rows = 500; // 300,000 small boxes
            var small = new List<GraphNode>(cols * rows);
            for (var r = 0; r < rows; r++)
            {
                for (var c = 0; c < cols; c++)
                {
                    var x = c * 10.0;
                    var y = r * 10.0;
                    small.Add(Node(Doc, "B" + r + "_" + c, GraphNodeKinds.Element, "b", "Ducts", Box(x, y, 0, x + 1, y + 1, 1)));
                }
            }

            var withSite = new Fixture();
            withSite.Nodes.Add(Node(Doc, "SITE", GraphNodeKinds.Element, "site", "Site", Box(-5, -5, 0, cols * 10.0, rows * 10.0, 1)));
            withSite.Nodes.AddRange(small);
            var withoutSite = new Fixture();
            withoutSite.Nodes.AddRange(small);

            var any = new GraphNodeFilter();
            var never = new GraphNodeFilter { Category = "Nope" };

            var plain = await LoadedAsync(withoutSite);
            var expected = await WithRead(plain, () => plain.Overlaps(any, never));
            Assert.That(expected.TotalCount, Is.EqualTo(0));
            Assert.That(expected.Truncated, Is.False);

            var s = await LoadedAsync(withSite);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var actual = await WithRead(s, () => s.Overlaps(any, never));
            sw.Stop();
            Assert.That(actual.Truncated, Is.EqualTo(expected.Truncated), "same result as the model without the site box");
            Assert.That(actual.TotalCount, Is.EqualTo(expected.TotalCount));
            Assert.That(actual.Items, Is.Empty);
            Assert.That(sw.Elapsed.TotalSeconds, Is.LessThan(3), "took " + sw.Elapsed.TotalSeconds.ToString("F2") + " s");

            // And it still finds pairs through the site box when the B filter can match it.
            var found = await WithRead(s, () => s.Overlaps(new GraphNodeFilter { Category = "Site" }, new GraphNodeFilter { Category = "Ducts" }, null, 3));
            Assert.That(found.Items.Count, Is.EqualTo(3));
            Assert.That(found.TotalCount, Is.GreaterThanOrEqualTo(3));
        }

        [Test]
        public async Task Overlaps_PublicPath_UsesTheRealVisitCap()
        {
            // 4,000 stacked boxes of 1,024 cells each: one query walks about 4.1 M cell entries, so the real
            // 10 M cap is reached during the third A. A public path that passed no cap would grind through
            // 16 G entry visits; the token turns that into a failure after 20 s instead of a hang.
            const int n = 4000;
            var f = new Fixture();
            for (var i = 0; i < n; i++)
                f.Nodes.Add(Node(Doc, "H" + i, GraphNodeKinds.Element, "H" + i, "Ducts", Box(0, 0, 0, 31.5, 31.5, 1)));
            var s = await LoadedAsync(f);

            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
            {
                var page = await WithRead(s, () => s.Overlaps(new GraphNodeFilter(), new GraphNodeFilter { Category = "Nope" }, null, 50, cts.Token));
                Assert.That(page.TotalCount, Is.EqualTo(0));
                Assert.That(page.Truncated, Is.True);
            }
        }

        [Test]
        public async Task Overlaps_BudgetSpentOnEmptyCells_BeforeAnyCandidate_Truncates()
        {
            // BIG covers the whole 257 x 257 cell grid (it is in the overflow list); the two small boxes sit in
            // the middle. BIG's cell walk crosses about 120 empty rows before it meets a single entry, so a
            // 1,000 budget runs out on empty-cell visits with no candidate gathered yet.
            var f = new Fixture();
            f.Nodes.Add(Node(Doc, "BIG", GraphNodeKinds.Element, "BIG", "Site", Box(0, 0, 0, 2560, 2560, 1)));
            f.Nodes.Add(Node(Doc, "M1", GraphNodeKinds.Element, "M1", "Ducts", Box(1200, 1200, 0, 1201, 1201, 1)));
            f.Nodes.Add(Node(Doc, "M2", GraphNodeKinds.Element, "M2", "Ducts", Box(1800, 1800, 0, 1801, 1801, 1)));
            var s = await LoadedAsync(f);
            var big = new GraphNodeFilter { NameContains = "BIG" };
            var any = new GraphNodeFilter();

            await WithRead(s, () =>
            {
                var starved = s.OverlapsCore(big, any, null, 50, 1000);
                Assert.That(starved.TotalCount, Is.EqualTo(0), "no candidate was gathered");
                Assert.That(starved.Truncated, Is.True, "running out inside the cell walk is truncation, not an empty result");

                var full = s.OverlapsCore(big, any, null, 50, 1_000_000);
                Assert.That(full.Truncated, Is.False);
                Assert.That(full.Items.Select(p => p.B.Name), Is.EquivalentTo(new[] { "M1", "M2" }));
            });
        }

        // ---- documents ------------------------------------------------------------------------------------

        [Test]
        public async Task Documents_ListsDocumentNodes()
        {
            var f = new Fixture();
            f.Nodes.Add(Node("d1", GraphKeys.DocumentUid, GraphNodeKinds.Document, "Main model"));
            f.Nodes.Add(Node("a-link", GraphKeys.DocumentUid, GraphNodeKinds.Document, "Linked arch",
                props: new Dictionary<string, object?> { ["isLink"] = true }));
            f.Nodes.Add(Node("c-str", GraphKeys.DocumentUid, GraphNodeKinds.Document, "Stringly",
                props: new Dictionary<string, object?> { ["isLink"] = "true" }));
            f.Nodes.Add(Node("b-false", GraphKeys.DocumentUid, GraphNodeKinds.Document, "Explicit false",
                props: new Dictionary<string, object?> { ["isLink"] = false }));
            f.Nodes.Add(Node("d1", "E1", GraphNodeKinds.Element, "not a document", "Ducts"));
            var s = await LoadedAsync(f);

            var docs = await WithRead(s, () => s.Documents());
            Assert.That(docs.Select(d => d.Key), Is.EqualTo(new[] { "a-link", "b-false", "c-str", "d1" }),
                "sorted ordinally by document key (the key the manifest and replace-document use)");
            Assert.That(docs.Select(d => d.Title), Is.EqualTo(new[] { "Linked arch", "Explicit false", "Stringly", "Main model" }));
            Assert.That(docs.Select(d => d.IsLink), Is.EqualTo(new[] { true, false, false, false }));
        }

        // ---- prune-children (WP-KG.2d) ---------------------------------------------------------------------

        private static string C(string owner, int n) => GraphKeys.ConnectorKey(owner, n);

        [Test]
        public async Task Prune_RemovesNonKept_KeepsKept()
        {
            var s = await LoadedAsync(Basic());
            var e1c1 = C(E1, 1);
            var e1c2 = C(E1, 2);
            var e2c1 = C(E2, 1);
            long conn0 = 0, hasConn0 = 0, connTo0 = 0, edges0 = 0;
            await WithRead(s, () =>
            {
                var c = s.CountsByKind();
                conn0 = c.NodesByKind[GraphNodeKinds.Connector];
                hasConn0 = c.EdgesByKind[GraphEdgeKinds.HasConnector];
                connTo0 = c.EdgesByKind[GraphEdgeKinds.ConnectsTo];
                edges0 = c.EdgesByKind.Values.Sum();
            });
            var gen = s.Generation;

            await WithWrite(s, () => s.ApplyDelta(new[] { GraphDeltaRecord.PruneChildren(E1, new[] { e1c1 }) }));

            Assert.That(s.Generation, Is.EqualTo(gen + 1));
            await WithRead(s, () =>
            {
                Assert.That(s.GetByKey(e1c2), Is.Null, "the non-kept connector is gone");
                Assert.That(s.GetByKey(e1c1), Is.Not.Null);
                Assert.That(s.GetByKey(E1), Is.Not.Null, "the owner is never touched");
                Assert.That(s.Neighbours(E1, GraphEdgeKinds.HasConnector, EdgeDirection.Out).Items.Select(n => n.Key),
                    Is.EqualTo(new[] { e1c1 }), "its has-connector edge went with it, the kept one stays");
                Assert.That(s.Neighbours(e2c1, GraphEdgeKinds.ConnectsTo, EdgeDirection.In).TotalCount, Is.EqualTo(0),
                    "E1#2 -> E2#1 went with E1#2");
                Assert.That(s.Neighbours(e2c1, GraphEdgeKinds.HasConnector, EdgeDirection.In).TotalCount, Is.EqualTo(1));

                var c = s.CountsByKind();
                Assert.That(c.NodesByKind[GraphNodeKinds.Connector], Is.EqualTo(conn0 - 1));
                Assert.That(c.EdgesByKind[GraphEdgeKinds.HasConnector], Is.EqualTo(hasConn0 - 1));
                Assert.That(c.EdgesByKind[GraphEdgeKinds.ConnectsTo], Is.EqualTo(connTo0 - 1));
                Assert.That(c.EdgesByKind.Values.Sum(), Is.EqualTo(edges0 - 2), "exactly two edges drop");
            });
        }

        [Test]
        public async Task Prune_EmptyKeep_RemovesAllChildren_NotTheOwner()
        {
            var s = await LoadedAsync(Basic());
            await WithWrite(s, () => s.ApplyDelta(new[] { GraphDeltaRecord.PruneChildren(E1, new string[0]) }));
            await WithRead(s, () =>
            {
                Assert.That(s.GetByKey(E1), Is.Not.Null);
                Assert.That(s.GetByKey(C(E1, 1)), Is.Null);
                Assert.That(s.GetByKey(C(E1, 2)), Is.Null);
                Assert.That(s.Neighbours(E1, GraphEdgeKinds.HasConnector, EdgeDirection.Out).TotalCount, Is.EqualTo(0));
                Assert.That(s.Neighbours(E1, GraphEdgeKinds.InModel, EdgeDirection.Out).TotalCount, Is.EqualTo(1), "the owner's own edges stay");
                Assert.That(s.CountsByKind().NodesByKind[GraphNodeKinds.Connector], Is.EqualTo(4));
            });
        }

        [Test]
        public async Task Prune_CascadesToGrandchildren()
        {
            var grand = GraphKeys.NodeKey(Doc, "E1#2#9");
            var grandNode = Node(Doc, "E1#2#9", GraphNodeKinds.Connector, "grandchild");

            var s = await LoadedAsync(Basic());
            await WithWrite(s, () => s.ApplyDelta(new[] { GraphDeltaRecord.UpsertNode(grandNode) }));
            await WithRead(s, () => Assert.That(s.GetByKey(grand), Is.Not.Null));
            await WithWrite(s, () => s.ApplyDelta(new[] { GraphDeltaRecord.PruneChildren(E1, new string[0]) }));
            await WithRead(s, () =>
            {
                Assert.That(s.GetByKey(grand), Is.Null);
                Assert.That(s.GetByKey(C(E1, 2)), Is.Null);
                Assert.That(s.GetByKey(C(E1, 1)), Is.Null);
            });

            // Variant: keeping only the grandchild does not save it when its parent E1#2 is not kept (rule: the cascade).
            var s2 = await LoadedAsync(Basic());
            await WithWrite(s2, () => s2.ApplyDelta(new[] { GraphDeltaRecord.UpsertNode(grandNode) }));
            await WithWrite(s2, () => s2.ApplyDelta(new[] { GraphDeltaRecord.PruneChildren(E1, new[] { grand }) }));
            await WithRead(s2, () =>
            {
                Assert.That(s2.GetByKey(grand), Is.Null, "its existing ancestor E1#2 is not kept, so it goes with it");
                Assert.That(s2.GetByKey(C(E1, 2)), Is.Null);
                Assert.That(s2.GetByKey(C(E1, 1)), Is.Null);
            });

            // Keeping the parent AND the grandchild keeps both; E1#1 goes.
            var s3 = await LoadedAsync(Basic());
            await WithWrite(s3, () => s3.ApplyDelta(new[] { GraphDeltaRecord.UpsertNode(grandNode) }));
            await WithWrite(s3, () => s3.ApplyDelta(new[] { GraphDeltaRecord.PruneChildren(E1, new[] { C(E1, 2), grand }) }));
            await WithRead(s3, () =>
            {
                Assert.That(s3.GetByKey(grand), Is.Not.Null);
                Assert.That(s3.GetByKey(C(E1, 2)), Is.Not.Null);
                Assert.That(s3.GetByKey(C(E1, 1)), Is.Null);
            });
        }

        [Test]
        public async Task Prune_OtherOwners_Untouched()
        {
            var f = Basic();
            // E10 shares the textual prefix "d1|E1" with E1 but is NOT its owner (no '#').
            var e10 = GraphKeys.NodeKey(Doc, "E10");
            f.Nodes.Add(Node(Doc, "E10", GraphNodeKinds.Element, "Ten", "Ducts"));
            f.Nodes.Add(Node(Doc, GraphKeys.ConnectorUid("E10", 1), GraphNodeKinds.Connector, "Ten/1"));
            f.Edges.Add(Edge(GraphEdgeKinds.HasConnector, e10, C(e10, 1)));
            var s = await LoadedAsync(f);

            await WithWrite(s, () => s.ApplyDelta(new[] { GraphDeltaRecord.PruneChildren(E1, new string[0]) }));

            await WithRead(s, () =>
            {
                Assert.That(s.GetByKey(C(E1, 1)), Is.Null);
                Assert.That(s.GetByKey(C(E1, 2)), Is.Null);
                Assert.That(s.GetByKey(e10), Is.Not.Null);
                Assert.That(s.GetByKey(C(e10, 1)), Is.Not.Null, "d1|E10#1 does not start with 'd1|E1#'");
                Assert.That(s.GetByKey(C(E2, 1)), Is.Not.Null);
                Assert.That(s.GetByKey(C(E2, 2)), Is.Not.Null);
                Assert.That(s.GetByKey(C(E3, 1)), Is.Not.Null);
                Assert.That(s.Neighbours(e10, GraphEdgeKinds.HasConnector, EdgeDirection.Out).TotalCount, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task Prune_AbsentOwner_IsNoOp_ButBumpsGeneration()
        {
            var s = await LoadedAsync(Basic());
            var gen = s.Generation;

            var beforeNoop = "";
            await WithRead(s, () => beforeNoop = Snapshot(s));
            await WithWrite(s, () => s.ApplyDelta(new[] { GraphDeltaRecord.PruneChildren("d1|NOPE", new string[0]) }));
            await WithRead(s, () => Assert.That(Snapshot(s).Replace("gen=" + s.Generation, ""), Is.EqualTo(beforeNoop.Replace("gen=" + gen, "")),
                "an absent owner changes nothing but the generation"));
            // A kept key that is not in the store is ignored and never creates a node.
            await WithWrite(s, () => s.ApplyDelta(new[] { GraphDeltaRecord.PruneChildren(E3, new[] { C(E3, 1), C(E3, 77) }) }));

            Assert.That(s.Generation, Is.EqualTo(gen + 2));
            await WithRead(s, () =>
            {
                Assert.That(s.GetByKey(C(E3, 77)), Is.Null);
                Assert.That(s.GetByKey(C(E3, 2)), Is.Null, "E3#2 was not kept");
                Assert.That(s.GetByKey(C(E3, 1)), Is.Not.Null);
                Assert.That(s.GetByKey(E3), Is.Not.Null);
                Assert.That(s.Nodes(new GraphNodeFilter()).TotalCount, Is.EqualTo(11));
            });
        }

        // The factory cannot build an invalid record, so the store's own re-check is exercised with records built
        // through the private constructor (what a hostile in-process caller could do).
        private static GraphDeltaRecord ForgedPrune(string? key, List<string>? keep)
        {
            var ctor = typeof(GraphDeltaRecord).GetConstructor(
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, new[] { typeof(string) }, null)!;
            var rec = (GraphDeltaRecord)ctor.Invoke(new object[] { GraphDeltaOps.PruneChildren });
            typeof(GraphDeltaRecord).GetProperty("Key")!.SetValue(rec, key);
            typeof(GraphDeltaRecord).GetProperty("Keep")!.SetValue(rec, keep);
            return rec;
        }

        [Test]
        public async Task Prune_StoreRevalidates_ForgedRecords()
        {
            var s = await LoadedAsync(Basic());
            var tooMany = new List<string>();
            for (var i = 1; i <= GraphLimits.MaxPruneKeep + 1; i++) tooMany.Add(E1 + "#" + i);
            var bad = new[]
            {
                ForgedPrune(null, new List<string>()),
                ForgedPrune("", new List<string>()),
                ForgedPrune(E1, null),
                ForgedPrune(E1, new List<string> { E1 }),
                ForgedPrune(E1, new List<string> { E1 + "#" }),
                ForgedPrune(E1, new List<string> { GraphKeys.NodeKey(Doc, "E10") + "#1" }),
                ForgedPrune(E1, new List<string> { GraphKeys.NodeKey("d2", "E1") + "#1" }),
                ForgedPrune(E1, new List<string> { GraphKeys.NodeKey(Doc, "e1") + "#1" }),
                ForgedPrune(E1, new List<string> { "" }),
                ForgedPrune(E1, new List<string> { C(E1, 1), C(E1, 1) }),
                ForgedPrune(E1, tooMany),
            };

            using (await s.Lease.AcquireWriteAsync())
            {
                var before = Snapshot(s);
                for (var i = 0; i < bad.Length; i++)
                {
                    var rec = bad[i];
                    // preceded by a harmless valid record so the refusal also proves "nothing applied"
                    var ex = Refusal(() => s.ApplyDelta(new[] { GraphDeltaRecord.DeleteNode(E3), rec }), "invalid-node");
                    Assert.That(ex.Message, Does.Contain("record 1"), "case " + i);
                    Assert.That(Snapshot(s), Is.EqualTo(before), "case " + i);
                }
            }
        }

        [Test]
        public async Task Prune_UnderDelta_SimulationMirrors()
        {
            var s = await LoadedAsync(Basic());
            using (await s.Lease.AcquireWriteAsync())
            {
                var before = Snapshot(s);

                // 1. a pruned child can no longer be the source of replace-out-edges
                var ex = Refusal(() => s.ApplyDelta(new[]
                {
                    GraphDeltaRecord.PruneChildren(E1, new[] { C(E1, 1) }),
                    GraphDeltaRecord.ReplaceOutEdges(C(E1, 2), new[] { Edge(GraphEdgeKinds.ConnectsTo, C(E1, 2), C(E2, 2)) }),
                }), "unknown-key");
                Assert.That(ex.Message, Does.Contain("record 1"));
                Assert.That(Snapshot(s), Is.EqualTo(before));
                Assert.That(s.GetByKey(C(E1, 2)), Is.Not.Null);

                // 2. ... nor the target of an edge
                ex = Refusal(() => s.ApplyDelta(new[]
                {
                    GraphDeltaRecord.PruneChildren(E1, new[] { C(E1, 1) }),
                    GraphDeltaRecord.ReplaceOutEdges(E1, new[] { Edge(GraphEdgeKinds.HasConnector, E1, C(E1, 2)) }),
                }), "dangling-edge");
                Assert.That(ex.Message, Does.Contain("record 1"));
                Assert.That(Snapshot(s), Is.EqualTo(before));

                // 3. the kept child stays a valid source and target in the same call
                s.ApplyDelta(new[]
                {
                    GraphDeltaRecord.PruneChildren(E1, new[] { C(E1, 1) }),
                    GraphDeltaRecord.ReplaceOutEdges(E1, new[] { Edge(GraphEdgeKinds.HasConnector, E1, C(E1, 1)) }),
                    GraphDeltaRecord.ReplaceOutEdges(C(E1, 1), new[] { Edge(GraphEdgeKinds.ConnectsTo, C(E1, 1), C(E2, 2)) }),
                });
                Assert.That(s.GetByKey(C(E1, 2)), Is.Null);
                Assert.That(s.Neighbours(C(E1, 1), GraphEdgeKinds.ConnectsTo, EdgeDirection.Out).Items.Select(n => n.Key),
                    Is.EqualTo(new[] { C(E2, 2) }));
            }
        }

        [Test]
        public async Task Prune_UpsertThenPrune_SameDelta()
        {
            var e1c3 = C(E1, 3);
            var c3 = Node(Doc, GraphKeys.ConnectorUid("E1", 3), GraphNodeKinds.Connector, "fresh");

            var s = await LoadedAsync(Basic());
            await WithWrite(s, () => s.ApplyDelta(new[]
            {
                GraphDeltaRecord.UpsertNode(c3),
                GraphDeltaRecord.PruneChildren(E1, new[] { e1c3 }),
            }));
            await WithRead(s, () =>
            {
                Assert.That(s.GetByKey(e1c3), Is.Not.Null);
                Assert.That(s.GetByKey(C(E1, 1)), Is.Null);
                Assert.That(s.GetByKey(C(E1, 2)), Is.Null);
            });

            var s2 = await LoadedAsync(Basic());
            await WithWrite(s2, () => s2.ApplyDelta(new[]
            {
                GraphDeltaRecord.UpsertNode(c3),
                GraphDeltaRecord.PruneChildren(E1, new string[0]),
            }));
            await WithRead(s2, () =>
            {
                Assert.That(s2.GetByKey(e1c3), Is.Null, "an upsert earlier in the same delta is pruned too");
                Assert.That(s2.GetByKey(C(E1, 1)), Is.Null);
            });

            var s3 = await LoadedAsync(Basic());
            var again = Node(Doc, GraphKeys.ConnectorUid("E1", 1), GraphNodeKinds.Connector, "back");
            await WithWrite(s3, () => s3.ApplyDelta(new[]
            {
                GraphDeltaRecord.PruneChildren(E1, new string[0]),
                GraphDeltaRecord.UpsertNode(again),
                GraphDeltaRecord.ReplaceOutEdges(E1, new[] { Edge(GraphEdgeKinds.HasConnector, E1, C(E1, 1)) }),
            }));
            await WithRead(s3, () =>
            {
                Assert.That(s3.GetByKey(C(E1, 1))!.Name, Is.EqualTo("back"), "an upsert after the prune re-adds the key");
                Assert.That(s3.GetByKey(C(E1, 2)), Is.Null);
            });
        }

        [Test]
        public async Task Prune_Interop_BatchWriterDelta_AppliedByStore()
        {
            var root = Path.Combine(Path.GetTempPath(), "rvtharness-kg2d-" + Guid.NewGuid().ToString("N"));
            try
            {
                var w = new BatchWriter(root);
                using (var g = w.BeginGeneration())
                {
                    g.WriteNode(Node(Doc, "E1", GraphNodeKinds.Element, "Duct One", "Ducts", Box(0, 0, 0, 2, 2, 2)), 1);
                    g.Complete(new[] { new GraphDocumentInfo(Doc, "D1.rvt", false) }, new DateTime(2026, 12, 17, 10, 30, 0, DateTimeKind.Utc));
                }

                var seq = w.WriteDelta(new[]
                {
                    GraphDeltaRecord.UpsertNode(Node(Doc, "E1", GraphNodeKinds.Element, "Duct One (re-read)", "Ducts", Box(0, 0, 0, 2, 2, 2))),
                    GraphDeltaRecord.PruneChildren(E1, new[] { C(E1, 1) }),
                    GraphDeltaRecord.ReplaceOutEdges(E1, new GraphEdge[0]),
                });

                var path = Path.Combine(root, GraphBatchFormat.GenerationDirName(w.CurrentGeneration()), GraphBatchFormat.DeltaFileName(seq));
                List<GraphDeltaRecord> records;
                using (var reader = File.OpenText(path))
                {
                    records = new List<GraphDeltaRecord>(GraphBatchReader.ReadDeltas(reader));
                }

                Assert.That(records.Select(r => r.Op), Is.EqualTo(new[] { GraphDeltaOps.UpsertNode, GraphDeltaOps.PruneChildren, GraphDeltaOps.ReplaceOutEdges }));
                Assert.That(records[1].Keep, Is.EqualTo(new[] { C(E1, 1) }));

                var s = await LoadedAsync(Basic());
                await WithWrite(s, () => s.ApplyDelta(records));
                await WithRead(s, () =>
                {
                    Assert.That(s.GetByKey(C(E1, 2)), Is.Null);
                    Assert.That(s.GetByKey(C(E1, 1)), Is.Not.Null);
                    Assert.That(s.GetByKey(E1)!.Name, Is.EqualTo("Duct One (re-read)"));
                });
            }
            finally
            {
                try
                {
                    if (Directory.Exists(root)) Directory.Delete(root, true);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        // R3-1 (KG.2c audit round 3): the overlap dedupe stamp and epoch are PER CALL. Many readers hold one read
        // lease each and scan the same store at once; every result must equal the serial baseline.
        [Test]
        public async Task Overlaps_ConcurrentReaders_EqualSerialBaseline()
        {
            const int columns = 55;
            const int elements = 3000;
            var f = new Fixture();
            f.Nodes.Add(Node(Doc, "SITE", GraphNodeKinds.Element, "Site", "Site", Box(0, 0, 0, 1000, 1000, 10)));
            for (var i = 0; i < elements; i++)
            {
                var x = (i % columns) * 10.0;
                var y = (i / columns) * 10.0;
                // 12 m boxes on a 10 m pitch: each overlaps its neighbours
                f.Nodes.Add(Node(Doc, "G" + i, GraphNodeKinds.Element, "G" + i, i % 2 == 0 ? "Ducts" : "Pipes",
                    Box(x, y, 0, x + 12, y + 12, 2)));
            }

            var s = await LoadedAsync(f);
            var ducts = new GraphNodeFilter { Category = "Ducts" };
            var pipes = new GraphNodeFilter { Category = "Pipes" };
            var site = new GraphNodeFilter { Category = "Site" };
            var any = new GraphNodeFilter();
            var pairs = new[]
            {
                Tuple.Create(site, any),
                Tuple.Create(ducts, pipes),
                Tuple.Create(pipes, ducts),
                Tuple.Create(ducts, any),
            };

            Func<string> runAll = () =>
            {
                var sb = new System.Text.StringBuilder();
                foreach (var p in pairs)
                {
                    var page = s.Overlaps(p.Item1, p.Item2, null, 500);
                    sb.Append(page.TotalCount).Append(page.Truncated ? "T" : "F").Append(':');
                    foreach (var pair in page.Items) sb.Append(pair.A.Key).Append('|').Append(pair.B.Key).Append(';');
                    sb.Append('\n');
                }

                return sb.ToString();
            };

            string baseline;
            using (await s.Lease.AcquireReadAsync())
            {
                baseline = runAll();
                foreach (var p in pairs) Assert.That(s.Overlaps(p.Item1, p.Item2, null, 500).TotalCount, Is.GreaterThan(0), "non-trivial");
            }

            const int taskCount = 12;
            const int reps = 20;
            var barrier = new ManualResetEventSlim(false);
            var tasks = new List<Task<List<string>>>();
            using (await s.Lease.AcquireReadAsync())
            {
                for (var t = 0; t < taskCount; t++)
                {
                    // LongRunning gives each task its own thread, so all twelve really run at once.
                    tasks.Add(Task.Factory.StartNew(() =>
                    {
                        barrier.Wait();
                        var mismatches = new List<string>();
                        for (var r = 0; r < reps; r++)
                        {
                            var got = runAll();
                            if (!string.Equals(got, baseline, StringComparison.Ordinal)) mismatches.Add(got);
                        }

                        return mismatches;
                    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default));
                }

                barrier.Set();
                var results = await Task.WhenAll(tasks);
                var wrong = results.Sum(m => m.Count);
                Assert.That(wrong, Is.EqualTo(0), "every concurrent result equals the serial baseline");
            }
        }

        // R3-2 (KG.2c audit round 3): an empty document or uid is refused (the old `is null` check let "|u" through).
        [Test]
        public async Task ValidateNode_EmptyDocumentOrUid_Refused()
        {
            var emptyDoc = new GraphNode { Key = "|u", Kind = GraphNodeKinds.Element, Document = "", Uid = "u", Name = "n" };
            var emptyUid = new GraphNode { Key = "d1|", Kind = GraphNodeKinds.Element, Document = "d1", Uid = "", Name = "n" };

            var s = await LoadedAsync(Basic());
            using (await s.Lease.AcquireWriteAsync())
            {
                var before = Snapshot(s);
                foreach (var bad in new[] { emptyDoc, emptyUid })
                {
                    var f = Basic();
                    f.Nodes.Add(bad);
                    Refusal(() => s.BulkLoad(f.Nodes, f.Edges), "invalid-node");
                    Refusal(() => s.ApplyDelta(new[] { GraphDeltaRecord.UpsertNode(bad) }), "invalid-node");
                    Assert.That(Snapshot(s), Is.EqualTo(before));
                }
            }

            var fresh = new GraphStore();
            using (await fresh.Lease.AcquireWriteAsync())
            {
                Refusal(() => fresh.BulkLoad(new[] { emptyDoc }, new GraphEdge[0]), "invalid-node");
                Refusal(() => fresh.BulkLoad(new[] { emptyUid }, new GraphEdge[0]), "invalid-node");
                Assert.That(fresh.Generation, Is.EqualTo(0));
            }
        }
    }
}
