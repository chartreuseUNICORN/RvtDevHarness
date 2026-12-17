using System;
using System.Collections.Generic;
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
        public async Task Delta_ManyBoxes_RebuildsGridAndStillFindsOverlaps()
        {
            // From an EMPTY store every added box lands in the overflow list; once it grows past the rebuild
            // threshold ApplyDelta rebuilds the grid. Overlaps must be right either way.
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
    }
}
