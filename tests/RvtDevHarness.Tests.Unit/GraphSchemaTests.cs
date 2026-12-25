using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HotChocolate.Execution;
using NUnit.Framework;
using RvtDevHarness.Core.Graph;
using RvtDevHarness.Graph;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The shared fixture for the GraphQL schema (WP-KG.3a) and the query service (WP-KG.3b) tests. Every call builds its own
    /// store; nothing is shared and nothing touches a file.
    /// </summary>
    internal static class GraphQueryFixture
    {
        public const string Host = "d1";
        public const string Link = "l1";

        public static string Key(string doc, string uid) => GraphKeys.NodeKey(doc, uid);

        private static GraphNode Node(string doc, string uid, string kind, string name, string? category = null,
            GraphBbox? bbox = null, IDictionary<string, object?>? props = null, double[]? transform = null)
        {
            return new GraphNode
            {
                Key = GraphKeys.NodeKey(doc, uid),
                Kind = kind,
                Document = doc,
                Uid = uid,
                Name = name,
                Category = category,
                IfcClass = category == "Ducts" ? "IfcDuctSegment" : null,
                Bbox = bbox,
                Transform = transform,
                Props = props ?? new Dictionary<string, object?>(),
            };
        }

        /// <summary>
        /// Documents d1 (host) and l1 (link, isLink prop true); link instance LI1 (transform) -> l1; level L1; spaces S1, S2;
        /// type T1; system SYS1; Ducts E1..E5 in d1 (E1 and E2 overlap the Structural Framing element F1 in l1); one connector
        /// per element E1..E4 (E1#1 -connects-to-> E2#1 -> E3#1 -> E4#1); hosted-on E2 -> E1 and E3 -> E1; in-space E1/E2 -> S1,
        /// E3 -> S2; in-system E1/E2 -> SYS1; plus <paramref name="extraElements"/> generic elements X1..Xn in d1.
        /// </summary>
        public static async Task<GraphStore> BuildAsync(int extraElements = 0)
        {
            var nodes = new List<GraphNode>
            {
                Node(Host, GraphKeys.DocumentUid, GraphNodeKinds.Document, "Host Model"),
                Node(Link, GraphKeys.DocumentUid, GraphNodeKinds.Document, "Link Model",
                    props: new Dictionary<string, object?> { ["isLink"] = true }),
                Node(Host, "LI1", GraphNodeKinds.LinkInstance, "Link Instance",
                    transform: new double[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 5, 6, 7, 1 }),
                Node(Host, "L1", GraphNodeKinds.Level, "Level 1"),
                Node(Host, "S1", GraphNodeKinds.Space, "Space One"),
                Node(Host, "S2", GraphNodeKinds.Space, "Space Two"),
                Node(Host, "T1", GraphNodeKinds.ElementType, "Round Duct"),
                Node(Host, "SYS1", GraphNodeKinds.System, "Supply Air"),
                Node(Host, "E1", GraphNodeKinds.Element, "Duct One", "Ducts", new GraphBbox(0, 0, 0, 2, 2, 2),
                    new Dictionary<string, object?>
                    {
                        ["flow"] = 12.5,
                        ["count"] = 3L,
                        ["locked"] = true,
                        ["note"] = "hello",
                        ["nothing"] = null,
                    }),
                Node(Host, "E2", GraphNodeKinds.Element, "Duct Two", "Ducts", new GraphBbox(1, 1, 1, 3, 3, 3)),
                Node(Host, "E3", GraphNodeKinds.Element, "Duct Three", "Ducts", new GraphBbox(10, 10, 10, 12, 12, 12)),
                Node(Host, "E4", GraphNodeKinds.Element, "Duct Four", "Ducts", new GraphBbox(20, 20, 20, 22, 22, 22)),
                Node(Host, "E5", GraphNodeKinds.Element, "Duct Five", "Ducts", new GraphBbox(30, 30, 30, 32, 32, 32)),
                Node(Link, "F1", GraphNodeKinds.Element, "Beam One", "Structural Framing", new GraphBbox(0.5, 0.5, 0.5, 1.5, 1.5, 1.5)),
            };
            var edges = new List<GraphEdge>();
            var docKey = Key(Host, GraphKeys.DocumentUid);
            var linkKey = Key(Link, GraphKeys.DocumentUid);

            for (var i = 1; i <= 5; i++)
            {
                var e = Key(Host, "E" + i.ToString(CultureInfo.InvariantCulture));
                edges.Add(new GraphEdge(GraphEdgeKinds.InModel, e, docKey));
                edges.Add(new GraphEdge(GraphEdgeKinds.InstanceOf, e, Key(Host, "T1")));
                edges.Add(new GraphEdge(GraphEdgeKinds.OnLevel, e, Key(Host, "L1")));
            }

            edges.Add(new GraphEdge(GraphEdgeKinds.InModel, Key(Link, "F1"), linkKey));
            edges.Add(new GraphEdge(GraphEdgeKinds.OnLevel, Key(Host, "S1"), Key(Host, "L1")));
            edges.Add(new GraphEdge(GraphEdgeKinds.OnLevel, Key(Host, "S2"), Key(Host, "L1")));
            edges.Add(new GraphEdge(GraphEdgeKinds.LinksTo, Key(Host, "LI1"), linkKey));
            edges.Add(new GraphEdge(GraphEdgeKinds.HostedOn, Key(Host, "E2"), Key(Host, "E1")));
            edges.Add(new GraphEdge(GraphEdgeKinds.HostedOn, Key(Host, "E3"), Key(Host, "E1")));
            edges.Add(new GraphEdge(GraphEdgeKinds.InSpace, Key(Host, "E1"), Key(Host, "S1")));
            edges.Add(new GraphEdge(GraphEdgeKinds.InSpace, Key(Host, "E2"), Key(Host, "S1")));
            edges.Add(new GraphEdge(GraphEdgeKinds.InSpace, Key(Host, "E3"), Key(Host, "S2")));
            edges.Add(new GraphEdge(GraphEdgeKinds.InSystem, Key(Host, "E1"), Key(Host, "SYS1")));
            edges.Add(new GraphEdge(GraphEdgeKinds.InSystem, Key(Host, "E2"), Key(Host, "SYS1")));

            for (var i = 1; i <= 4; i++)
            {
                var uid = "E" + i.ToString(CultureInfo.InvariantCulture);
                nodes.Add(Node(Host, GraphKeys.ConnectorUid(uid, 1), GraphNodeKinds.Connector, "Connector " + uid));
                edges.Add(new GraphEdge(GraphEdgeKinds.HasConnector, Key(Host, uid), GraphKeys.ConnectorKey(Key(Host, uid), 1)));
                if (i < 4)
                {
                    var next = "E" + (i + 1).ToString(CultureInfo.InvariantCulture);
                    edges.Add(new GraphEdge(GraphEdgeKinds.ConnectsTo, GraphKeys.ConnectorKey(Key(Host, uid), 1),
                        GraphKeys.ConnectorKey(Key(Host, next), 1)));
                }
            }

            for (var i = 1; i <= extraElements; i++)
            {
                nodes.Add(Node(Host, "X" + i.ToString(CultureInfo.InvariantCulture), GraphNodeKinds.Element,
                    "Generic " + i.ToString(CultureInfo.InvariantCulture), "Generic"));
            }

            var store = new GraphStore();
            using (await store.Lease.AcquireWriteAsync())
            {
                store.BulkLoad(nodes, edges);
            }

            return store;
        }

        /// <summary>Takes a read lease, executes one query and returns the compact JSON of the result.</summary>
        public static async Task<string> RunAsync(IRequestExecutor ex, GraphStore store, string query, Dictionary<string, object?>? vars = null)
        {
            using (await store.Lease.AcquireReadAsync())
            {
                var builder = OperationRequestBuilder.New().SetDocument(query);
                if (vars != null) builder.SetVariableValues(vars);
                var result = await ex.ExecuteAsync(builder.Build(), CancellationToken.None);
                var json = HotChocolate.ExecutionResultExtensions.ToJson(result, false);
                if (result is IAsyncDisposable ad) await ad.DisposeAsync();
                else if (result is IDisposable d) d.Dispose();
                return json;
            }
        }
    }

    /// <summary>
    /// The read-only GraphQL schema (WP-KG.3a): Query type only, depth / cost / timeout / pagination limits, the error codes the
    /// store raises, and the cost calibration behind <see cref="GraphQueryOptions.DefaultMaxFieldCost"/>.
    /// </summary>
    [TestFixture]
    public class GraphSchemaTests
    {
        // ---- the real operations (cost calibration, WP-KG.3 5.5 rule 1) ---------------------------------------------

        private const string G3 = "{ element(document:\"d1\", uid:\"E1\") { uid document name category ifcClass key "
            + "boundingBox { minX minY minZ maxX maxY maxZ } props { name value valueType } } }";

        private const string G4 = "{ element(document:\"d1\", uid:\"E1\") { uid name category type { name } level { uid name } "
            + "space { uid name elements(pagination:{limit:50}) { totalCount results { uid type { name } } } } host { uid } "
            + "connectors { totalCount results { uid connectedTo { totalCount results { uid owner { uid category } } } } } } }";

        private const string G5 = "{ element(document:\"d1\", uid:\"E1\") { uid "
            + "connectedElements(maxDepth: 32, pagination:{limit:500}) { totalCount truncated results { depth viaEdgeKind element { uid category } } } } }";

        private const string G6 = "{ nodes(kind:\"element\", filter:{document:\"d1\"}, pagination:{limit:500}) { totalCount results { uid category } } "
            + "summary { generation nodeCounts { kind count } edgeCounts { kind count } documents { key title isLink stale } staleDocuments "
            + "freshness { batchGeneration appliedDeltas loadedFromSnapshot error observedUtc } } }";

        private const string G7 = "{ overlaps(a:{kind:\"element\",document:\"d1\",category:\"Ducts\"}, "
            + "b:{kind:\"element\",document:\"l1\",category:\"Structural Framing\"}, pagination:{limit:50}) "
            + "{ totalCount truncated results { a { uid } b { uid } } } }";

        // level.members > neighbours > neighbours > neighbours: four nested pages at limit 500.
        private const string G11Cost = "{ level(document:\"d1\", uid:\"L1\") { members(pagination:{limit:500}) { results { "
            + "neighbours(pagination:{limit:500}) { results { neighbours(pagination:{limit:500}) { results { "
            + "neighbours(pagination:{limit:500}) { totalCount } } } } } } } } }";

        // 15 levels: node, then 6 x (neighbours, results), then neighbours, totalCount.
        private const string G11Depth = "{ node(key:\"d1|E1\") { neighbours { results { neighbours { results { neighbours { results { "
            + "neighbours { results { neighbours { results { neighbours { results { neighbours { totalCount } } } } } } } } } } } } } } }";

        private static readonly (string Name, string Query)[] RealOps =
        {
            ("G3", G3), ("G4", G4), ("G5", G5), ("G6", G6), ("G7", G7),
        };

        // ---- helpers --------------------------------------------------------------------------------------------

        private static Task<HotChocolate.Execution.IRequestExecutor> ExecutorAsync(IGraphReader reader,
            Action<GraphQueryOptions>? tweak = null, GraphQueryHooks? hooks = null, GraphFreshnessHolder? freshness = null)
        {
            var options = new GraphQueryOptions();
            tweak?.Invoke(options);
            return GraphSchemaBuilder.BuildAsync(reader, options, hooks ?? new GraphQueryHooks(), freshness ?? new GraphFreshnessHolder());
        }

        private static async Task<string> RunAsync(GraphStore store, string query, Action<GraphQueryOptions>? tweak = null,
            GraphQueryHooks? hooks = null, Dictionary<string, object?>? vars = null, IGraphReader? reader = null)
        {
            var ex = await ExecutorAsync(reader ?? store, tweak, hooks);
            return await GraphQueryFixture.RunAsync(ex, store, query, vars);
        }

        private static JsonElement Root(string json) => JsonDocument.Parse(json).RootElement.Clone();

        private static JsonElement Data(string json) => Root(json).GetProperty("data");

        private static bool HasErrors(string json) => Root(json).TryGetProperty("errors", out _);

        private static string? ErrorCode(string json, int index = 0)
        {
            var root = Root(json);
            if (!root.TryGetProperty("errors", out var errors) || errors.GetArrayLength() <= index) return null;
            var e = errors[index];
            return e.TryGetProperty("extensions", out var x) && x.TryGetProperty("code", out var c) ? c.GetString() : null;
        }

        private static string ErrorText(string json)
        {
            var root = Root(json);
            return root.TryGetProperty("errors", out var errors) ? errors.GetRawText() : "";
        }

        private static bool IsNullData(string json)
        {
            var root = Root(json);
            return !root.TryGetProperty("data", out var d) || d.ValueKind == JsonValueKind.Null;
        }

        private static List<string> Strings(JsonElement array, string field) =>
            array.EnumerateArray().Select(e => e.GetProperty(field).GetString()!).ToList();

        // ---- 1-3: schema shape, mutation, depth -------------------------------------------------------------------

        [Test]
        public async Task Schema_HasQueryOnly()
        {
            var store = await GraphQueryFixture.BuildAsync();
            var json = await RunAsync(store, "{ __schema { queryType { name } mutationType { name } subscriptionType { name } } }");
            var s = Data(json).GetProperty("__schema");
            Assert.That(s.GetProperty("queryType").GetProperty("name").GetString(), Is.EqualTo("Query"), json);
            Assert.That(s.GetProperty("mutationType").ValueKind, Is.EqualTo(JsonValueKind.Null), json);
            Assert.That(s.GetProperty("subscriptionType").ValueKind, Is.EqualTo(JsonValueKind.Null), json);
        }

        [Test]
        public async Task Mutation_Refused()
        {
            var store = await GraphQueryFixture.BuildAsync();
            var json = await RunAsync(store, "mutation { x }");
            Assert.That(ErrorText(json), Does.Contain("This GraphQL schema does not support `Mutation` operations."), json);
        }

        [Test]
        public async Task Depth15_Refused()
        {
            var store = await GraphQueryFixture.BuildAsync();
            var json = await RunAsync(store, G11Depth);
            Assert.That(ErrorText(json), Does.Contain("execution depth of 15 which exceeds the max allowed execution depth of 12"), json);
            Assert.That(IsNullData(json), Is.True, json);
        }

        [Test]
        public async Task FragmentCycle_IsAnError_NotAHang()
        {
            var store = await GraphQueryFixture.BuildAsync();
            var sw = Stopwatch.StartNew();
            var json = await RunAsync(store,
                "fragment A on Node { neighbours { results { ...A } } } { node(key:\"d1|E1\") { ...A } }");
            Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)));
            Assert.That(HasErrors(json), Is.True, json);
            Assert.That(IsNullData(json), Is.True, json);
        }

        // ---- 4: cost and limits ---------------------------------------------------------------------------------

        [Test]
        public async Task CostOverLimit_Refused()
        {
            var store = await GraphQueryFixture.BuildAsync();
            var json = await RunAsync(store, G11Cost);
            Assert.That(ErrorCode(json), Is.EqualTo("HC0047"), json);
            Assert.That(IsNullData(json), Is.True, json);
        }

        [Test]
        public async Task Limit100000_Refused()
        {
            var store = await GraphQueryFixture.BuildAsync();
            var json = await RunAsync(store,
                "{ element(document:\"d1\", uid:\"E1\") { connectors(pagination:{limit:100000}) { totalCount results { uid } } } }");
            Assert.That(HasErrors(json), Is.True, json);
            Assert.That(ErrorCode(json), Is.AnyOf("HC0047", "bad-limit"), json);
            Assert.That(json, Does.Not.Contain("\"results\":["), "no rows");
            // connectors is non-null, so the failure nulls the nullable element above it.
            if (!IsNullData(json))
                Assert.That(Data(json).GetProperty("element").ValueKind, Is.EqualTo(JsonValueKind.Null), json);
        }

        [TestCase(0)]
        [TestCase(-1)]
        [TestCase(501)]
        public async Task Limit_OutsideStoreRange_BadLimit(int limit)
        {
            var store = await GraphQueryFixture.BuildAsync();
            var json = await RunAsync(store,
                "{ nodes(pagination:{limit:" + limit.ToString(CultureInfo.InvariantCulture) + "}) { totalCount } }");
            Assert.That(ErrorCode(json), Is.EqualTo("bad-limit"), json);
            Assert.That(IsNullData(json), Is.True, json);
        }

        [Test]
        public async Task Pagination_LimitNull_AndAbsent_Mean50()
        {
            var store = await GraphQueryFixture.BuildAsync(extraElements: 80);
            var absent = await RunAsync(store, "{ nodes(kind:\"element\") { pagination { pageSize } results { uid } } }");
            Assert.That(Data(absent).GetProperty("nodes").GetProperty("pagination").GetProperty("pageSize").GetInt32(), Is.EqualTo(50), absent);

            var literal = await RunAsync(store, "{ nodes(kind:\"element\", pagination:{limit:null}) { pagination { pageSize } } }");
            Assert.That(Data(literal).GetProperty("nodes").GetProperty("pagination").GetProperty("pageSize").GetInt32(), Is.EqualTo(50), literal);

            var viaVariable = await RunAsync(store,
                "query($p: PaginationInput) { nodes(kind:\"element\", pagination:$p) { pagination { pageSize } } }",
                vars: new Dictionary<string, object?> { ["p"] = new Dictionary<string, object?> { ["limit"] = null } });
            Assert.That(Data(viaVariable).GetProperty("nodes").GetProperty("pagination").GetProperty("pageSize").GetInt32(), Is.EqualTo(50), viaVariable);

            var noLimitField = await RunAsync(store, "{ nodes(kind:\"element\", pagination:{}) { pagination { pageSize } } }");
            Assert.That(Data(noLimitField).GetProperty("nodes").GetProperty("pagination").GetProperty("pageSize").GetInt32(), Is.EqualTo(50), noLimitField);

            var five = await RunAsync(store,
                "query($p: PaginationInput) { nodes(kind:\"element\", pagination:$p) { pagination { pageSize } } }",
                vars: new Dictionary<string, object?> { ["p"] = new Dictionary<string, object?> { ["limit"] = 5L } });
            Assert.That(Data(five).GetProperty("nodes").GetProperty("pagination").GetProperty("pageSize").GetInt32(), Is.EqualTo(5), five);
        }

        // ---- 5: timeout -----------------------------------------------------------------------------------------

        [Test]
        public async Task Timeout_HonouredByResolver()
        {
            var store = await GraphQueryFixture.BuildAsync();
            var hooks = new GraphQueryHooks { BeforeResolve = ct => Task.Delay(8000, ct) };
            var sw = Stopwatch.StartNew();
            var json = await RunAsync(store, "{ node(key:\"d1|E1\") { key } }",
                o => o.ExecutionTimeout = TimeSpan.FromMilliseconds(300), hooks);
            sw.Stop();
            Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(5)), json);
            Assert.That(ErrorCode(json) == "HC0045" || ErrorText(json).Contains("timeout", StringComparison.OrdinalIgnoreCase), Is.True, json);
        }

        // ---- 6: pagination --------------------------------------------------------------------------------------

        [Test]
        public async Task PaginationRoundTrip()
        {
            var store = await GraphQueryFixture.BuildAsync(extraElements: 4);
            var ex = await ExecutorAsync(store);
            var all = Data(await GraphQueryFixture.RunAsync(ex, store,
                "{ nodes(kind:\"element\", pagination:{limit:500}) { totalCount results { key } } }")).GetProperty("nodes");
            var expected = Strings(all.GetProperty("results"), "key");
            Assert.That(expected, Has.Count.EqualTo(10), "E1..E5, F1, X1..X4");

            var union = new List<string>();
            string? cursor = null;
            var pages = 0;
            var lastSize = 0;
            do
            {
                var p = cursor == null ? "{limit:3}" : "{limit:3, cursor:\"" + cursor + "\"}";
                var json = await GraphQueryFixture.RunAsync(ex, store,
                    "{ nodes(kind:\"element\", pagination:" + p + ") { totalCount pagination { cursor pageSize } results { key } } }");
                var page = Data(json).GetProperty("nodes");
                Assert.That(page.GetProperty("totalCount").GetInt32(), Is.EqualTo(10), json);
                union.AddRange(Strings(page.GetProperty("results"), "key"));
                var c = page.GetProperty("pagination").GetProperty("cursor");
                cursor = c.ValueKind == JsonValueKind.Null ? null : c.GetString();
                lastSize = page.GetProperty("pagination").GetProperty("pageSize").GetInt32();
                pages++;
                Assert.That(pages, Is.LessThan(20));
            }
            while (cursor != null);

            Assert.That(union, Is.EqualTo(expected));
            Assert.That(pages, Is.EqualTo(4));
            Assert.That(lastSize, Is.LessThanOrEqualTo(3));
        }

        [Test]
        public async Task StaleCursor_AfterDelta()
        {
            var store = await GraphQueryFixture.BuildAsync(extraElements: 4);
            var ex = await ExecutorAsync(store);
            var first = await GraphQueryFixture.RunAsync(ex, store,
                "{ nodes(kind:\"element\", pagination:{limit:2}) { pagination { cursor } } }");
            var cursor = Data(first).GetProperty("nodes").GetProperty("pagination").GetProperty("cursor").GetString();
            Assert.That(cursor, Is.Not.Null, first);

            using (await store.Lease.AcquireWriteAsync())
            {
                store.ApplyDelta(new[]
                {
                    GraphDeltaRecord.UpsertNode(new GraphNode
                    {
                        Key = GraphKeys.NodeKey("d1", "E5"), Kind = GraphNodeKinds.Element, Document = "d1", Uid = "E5", Name = "Renamed",
                    }),
                });
            }

            var json = await GraphQueryFixture.RunAsync(ex, store,
                "{ nodes(kind:\"element\", pagination:{limit:2, cursor:\"" + cursor + "\"}) { totalCount } }");
            Assert.That(ErrorCode(json), Is.EqualTo("stale-cursor"), json);
            Assert.That(IsNullData(json), Is.True, json);
        }

        [Test]
        public async Task BadCursor()
        {
            var store = await GraphQueryFixture.BuildAsync();
            var json = await RunAsync(store, "{ nodes(pagination:{cursor:\"zzz\"}) { totalCount } }");
            Assert.That(ErrorCode(json), Is.EqualTo("bad-cursor"), json);
        }

        [Test]
        public async Task StoreErrorMessage_And_ExceptionDetails_AreNotLeaked()
        {
            var store = await GraphQueryFixture.BuildAsync();
            var hooks = new GraphQueryHooks { BeforeResolve = _ => throw new InvalidOperationException("boom-secret") };
            var json = await RunAsync(store, "{ node(key:\"d1|E1\") { key } }", hooks: hooks);
            Assert.That(HasErrors(json), Is.True, json);
            Assert.That(json, Does.Not.Contain("boom-secret"));
            Assert.That(json, Does.Not.Contain("at RvtDevHarness"));
        }

        // ---- 7: connectedElements -------------------------------------------------------------------------------

        private static string Trace(string depth, string pagination = "{limit:50}", string edgeKinds = "") =>
            "{ element(document:\"d1\", uid:\"E1\") { connectedElements(maxDepth: " + depth + (edgeKinds.Length == 0 ? "" : ", edgeKinds: " + edgeKinds)
            + ", pagination:" + pagination + ") { totalCount truncated pagination { cursor pageSize } results { depth viaEdgeKind parentKey node { key kind } element { uid } } } } }";

        [Test]
        public async Task ConnectedElements_Depth()
        {
            // The store traces OUT edges only, from the start node: element -has-connector-> connector -connects-to-> connector.
            // So the hits are connector nodes (the owner element is only reachable through an inbound has-connector).
            var store = await GraphQueryFixture.BuildAsync();
            var ex = await ExecutorAsync(store);

            var d1 = Data(await GraphQueryFixture.RunAsync(ex, store, Trace("1"))).GetProperty("element").GetProperty("connectedElements");
            Assert.That(Strings(d1.GetProperty("results"), "parentKey"), Is.EqualTo(new[] { "d1|E1" }));
            Assert.That(d1.GetProperty("results").EnumerateArray().Select(h => h.GetProperty("node").GetProperty("key").GetString()),
                Is.EqualTo(new[] { "d1|E1#1" }));
            Assert.That(d1.GetProperty("truncated").GetBoolean(), Is.False);
            Assert.That(d1.GetProperty("pagination").GetProperty("cursor").ValueKind, Is.EqualTo(JsonValueKind.Null));

            var d3 = Data(await GraphQueryFixture.RunAsync(ex, store, Trace("3"))).GetProperty("element").GetProperty("connectedElements");
            var hits = d3.GetProperty("results").EnumerateArray().ToList();
            Assert.That(hits.Select(h => h.GetProperty("node").GetProperty("key").GetString()),
                Is.EqualTo(new[] { "d1|E1#1", "d1|E2#1", "d1|E3#1" }));
            Assert.That(hits.Select(h => h.GetProperty("depth").GetInt32()), Is.EqualTo(new[] { 1, 2, 3 }));
            Assert.That(hits.Select(h => h.GetProperty("viaEdgeKind").GetString()),
                Is.EqualTo(new[] { "has-connector", "connects-to", "connects-to" }));
            Assert.That(hits.Select(h => h.GetProperty("node").GetProperty("kind").GetString()), Is.All.EqualTo("connector"));
            Assert.That(d3.GetProperty("totalCount").GetInt32(), Is.EqualTo(3));
            Assert.That(d3.GetProperty("pagination").GetProperty("pageSize").GetInt32(), Is.EqualTo(3));

            foreach (var bad in new[] { "0", "33" })
            {
                var json = await GraphQueryFixture.RunAsync(ex, store, Trace(bad));
                Assert.That(ErrorCode(json), Is.EqualTo("bad-depth"), json);
            }

            var withCursor = await GraphQueryFixture.RunAsync(ex, store, Trace("3", "{limit:5, cursor:\"n1.1\"}"));
            Assert.That(ErrorCode(withCursor), Is.EqualTo("bad-cursor"), withCursor);

            var cut = Data(await GraphQueryFixture.RunAsync(ex, store, Trace("5", "{limit:1}"))).GetProperty("element").GetProperty("connectedElements");
            Assert.That(cut.GetProperty("truncated").GetBoolean(), Is.True);
            Assert.That(cut.GetProperty("results").GetArrayLength(), Is.EqualTo(1));

            var nope = await GraphQueryFixture.RunAsync(ex, store, Trace("3", edgeKinds: "[\"nope\"]"));
            Assert.That(ErrorCode(nope), Is.EqualTo("invalid-edge"), nope);
        }

        // ---- 8: overlaps ----------------------------------------------------------------------------------------

        /// <summary>A reader that forwards every call to an inner reader; a test overrides the one member it wants to intercept.</summary>
        private class DelegatingReader : IGraphReader
        {
            private readonly IGraphReader _inner;

            public DelegatingReader(IGraphReader inner)
            {
                _inner = inner;
            }

            public long Generation => _inner.Generation;

            public virtual GraphNode? GetByKey(string key, CancellationToken ct = default) => _inner.GetByKey(key, ct);

            public virtual GraphNode? GetByDocumentAndUid(string document, string uid, CancellationToken ct = default) => _inner.GetByDocumentAndUid(document, uid, ct);

            public virtual GraphPage<GraphNode> Neighbours(string key, string? edgeKind, EdgeDirection direction, string? cursor = null, int limit = 50, CancellationToken ct = default) =>
                _inner.Neighbours(key, edgeKind, direction, cursor, limit, ct);

            public virtual GraphPage<GraphNode> Nodes(GraphNodeFilter filter, string? cursor = null, int limit = 50, CancellationToken ct = default) =>
                _inner.Nodes(filter, cursor, limit, ct);

            public virtual GraphTraceResult Trace(string startKey, int maxDepth, IReadOnlyList<string>? edgeKinds, int limit = 50, CancellationToken ct = default) =>
                _inner.Trace(startKey, maxDepth, edgeKinds, limit, ct);

            public virtual GraphPage<GraphOverlapPair> Overlaps(GraphNodeFilter a, GraphNodeFilter b, string? cursor = null, int limit = 50, CancellationToken ct = default) =>
                _inner.Overlaps(a, b, cursor, limit, ct);

            public virtual GraphCounts CountsByKind(CancellationToken ct = default) => _inner.CountsByKind(ct);

            public virtual IReadOnlyList<GraphDocumentInfo> Documents(CancellationToken ct = default) => _inner.Documents(ct);

            public virtual bool IsDocumentStale(string documentKey, CancellationToken ct = default) => _inner.IsDocumentStale(documentKey, ct);

            public virtual IReadOnlyList<string> StaleDocuments(CancellationToken ct = default) => _inner.StaleDocuments(ct);
        }

        private sealed class TruncatingReader : DelegatingReader
        {
            public TruncatingReader(IGraphReader inner)
                : base(inner)
            {
            }

            public override GraphPage<GraphOverlapPair> Overlaps(GraphNodeFilter a, GraphNodeFilter b, string? cursor = null, int limit = 50, CancellationToken ct = default)
            {
                var page = base.Overlaps(a, b, cursor, limit, ct);
                return new GraphPage<GraphOverlapPair>(page.Items, page.TotalCount, page.NextCursor, true);
            }
        }

        [Test]
        public async Task Overlaps_TruncatedFlag()
        {
            var store = await GraphQueryFixture.BuildAsync();
            var plain = await RunAsync(store, G7);
            var o = Data(plain).GetProperty("overlaps");
            Assert.That(o.GetProperty("totalCount").GetInt32(), Is.EqualTo(2), plain);
            Assert.That(o.GetProperty("truncated").GetBoolean(), Is.False, plain);
            Assert.That(o.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("a").GetProperty("uid").GetString()),
                Is.EqualTo(new[] { "E1", "E2" }), plain);

            var forced = await RunAsync(store, G7, reader: new TruncatingReader(store));
            Assert.That(Data(forced).GetProperty("overlaps").GetProperty("truncated").GetBoolean(), Is.True, forced);
        }

        // ---- 9: summary -----------------------------------------------------------------------------------------

        [Test]
        public async Task Summary_WithStaleDocuments()
        {
            var store = await GraphQueryFixture.BuildAsync();
            var holder = new GraphFreshnessHolder();
            var ex = await ExecutorAsync(store, freshness: holder);
            const string q = "{ summary { generation nodeCounts { kind count } edgeCounts { kind count } "
                + "documents { key title isLink stale } staleDocuments freshness { batchGeneration appliedDeltas loadedFromSnapshot error observedUtc } } }";

            var before = Data(await GraphQueryFixture.RunAsync(ex, store, q)).GetProperty("summary");
            Assert.That(before.GetProperty("freshness").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(before.GetProperty("staleDocuments").GetArrayLength(), Is.EqualTo(0));

            using (await store.Lease.AcquireWriteAsync())
            {
                store.ApplyDelta(new[] { GraphDeltaRecord.ReplaceDocument("l1") });
            }

            holder.Current = new GraphFreshness(7, 3, true, null, "2026-12-17T10:00:00Z");
            var json = await GraphQueryFixture.RunAsync(ex, store, q);
            var s = Data(json).GetProperty("summary");

            var docs = s.GetProperty("documents").EnumerateArray().ToList();
            Assert.That(docs.Select(d => d.GetProperty("key").GetString()), Is.EqualTo(new[] { "d1", "l1" }), json);
            Assert.That(docs.Select(d => d.GetProperty("stale").GetBoolean()), Is.EqualTo(new[] { false, true }), json);
            Assert.That(docs.Select(d => d.GetProperty("isLink").GetBoolean()), Is.EqualTo(new[] { false, true }), json);
            Assert.That(docs.Select(d => d.GetProperty("title").GetString()), Is.EqualTo(new[] { "Host Model", "Link Model" }), json);
            Assert.That(s.GetProperty("staleDocuments").EnumerateArray().Select(x => x.GetString()), Is.EqualTo(new[] { "l1" }), json);

            GraphCounts counts;
            using (await store.Lease.AcquireReadAsync())
            {
                counts = store.CountsByKind();
            }

            Assert.That(s.GetProperty("generation").GetInt32(), Is.EqualTo((int)store.Generation), json);
            Assert.That(s.GetProperty("nodeCounts").EnumerateArray().Select(c => c.GetProperty("kind").GetString()), Is.EqualTo(GraphNodeKinds.All), json);
            Assert.That(s.GetProperty("edgeCounts").EnumerateArray().Select(c => c.GetProperty("kind").GetString()), Is.EqualTo(GraphEdgeKinds.All), json);
            foreach (var c in s.GetProperty("nodeCounts").EnumerateArray())
                Assert.That(c.GetProperty("count").GetInt32(), Is.EqualTo((int)counts.NodesByKind[c.GetProperty("kind").GetString()!]));
            foreach (var c in s.GetProperty("edgeCounts").EnumerateArray())
                Assert.That(c.GetProperty("count").GetInt32(), Is.EqualTo((int)counts.EdgesByKind[c.GetProperty("kind").GetString()!]));

            var f = s.GetProperty("freshness");
            Assert.That(f.GetProperty("batchGeneration").GetInt32(), Is.EqualTo(7));
            Assert.That(f.GetProperty("appliedDeltas").GetInt32(), Is.EqualTo(3));
            Assert.That(f.GetProperty("loadedFromSnapshot").GetBoolean(), Is.True);
            Assert.That(f.GetProperty("error").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(f.GetProperty("observedUtc").GetString(), Is.EqualTo("2026-12-17T10:00:00Z"));
        }

        // ---- 10: typed lookups, props, transform ----------------------------------------------------------------

        [Test]
        public async Task TypedLookup_KindMismatch_Null()
        {
            var store = await GraphQueryFixture.BuildAsync();
            var json = await RunAsync(store,
                "{ wrong: level(document:\"d1\", uid:\"E1\") { uid } right: level(document:\"d1\", uid:\"L1\") { uid name } "
                + "space(document:\"d1\", uid:\"S1\") { name } system(document:\"d1\", uid:\"SYS1\") { name } elementType(document:\"d1\", uid:\"T1\") { name } "
                + "connector(document:\"d1\", uid:\"E1#1\") { name } linkInstance(document:\"d1\", uid:\"LI1\") { name } "
                + "missing: element(document:\"d1\", uid:\"nope\") { uid } document(key:\"l1\") { key title isLink stale } "
                + "nodeKey: node(key:\"d1|E2\") { key kind uid } }");
            var d = Data(json);
            Assert.That(d.GetProperty("wrong").ValueKind, Is.EqualTo(JsonValueKind.Null), json);
            Assert.That(d.GetProperty("missing").ValueKind, Is.EqualTo(JsonValueKind.Null), json);
            Assert.That(d.GetProperty("right").GetProperty("name").GetString(), Is.EqualTo("Level 1"), json);
            Assert.That(d.GetProperty("space").GetProperty("name").GetString(), Is.EqualTo("Space One"), json);
            Assert.That(d.GetProperty("system").GetProperty("name").GetString(), Is.EqualTo("Supply Air"), json);
            Assert.That(d.GetProperty("elementType").GetProperty("name").GetString(), Is.EqualTo("Round Duct"), json);
            Assert.That(d.GetProperty("connector").GetProperty("name").GetString(), Is.EqualTo("Connector E1"), json);
            Assert.That(d.GetProperty("linkInstance").GetProperty("name").GetString(), Is.EqualTo("Link Instance"), json);
            Assert.That(d.GetProperty("document").GetProperty("title").GetString(), Is.EqualTo("Link Model"), json);
            Assert.That(d.GetProperty("document").GetProperty("isLink").GetBoolean(), Is.True, json);
            Assert.That(d.GetProperty("document").GetProperty("stale").GetBoolean(), Is.False, json);
            Assert.That(d.GetProperty("nodeKey").GetProperty("kind").GetString(), Is.EqualTo("element"), json);
        }

        [Test]
        public async Task Node_Props_And_Transform()
        {
            var store = await GraphQueryFixture.BuildAsync();
            var json = await RunAsync(store,
                "{ element(document:\"d1\", uid:\"E1\") { props { name value valueType } ifcClass boundingBox { minX minY minZ maxX maxY maxZ } } "
                + "linkInstance(document:\"d1\", uid:\"LI1\") { transform linkedDocument { document title } } "
                + "element2: element(document:\"d1\", uid:\"E2\") { transform: category boundingBox { maxZ } } }");
            var d = Data(json);
            var props = d.GetProperty("element").GetProperty("props").EnumerateArray()
                .Select(p => (p.GetProperty("name").GetString(), p.GetProperty("value").ValueKind == JsonValueKind.Null ? null : p.GetProperty("value").GetString(),
                    p.GetProperty("valueType").GetString())).ToList();
            Assert.That(props, Is.EqualTo(new List<(string?, string?, string?)>
            {
                ("count", "3", "long"), ("flow", "12.5", "double"), ("locked", "true", "bool"), ("note", "hello", "string"), ("nothing", null, "null"),
            }), json);
            Assert.That(d.GetProperty("element").GetProperty("ifcClass").GetString(), Is.EqualTo("IfcDuctSegment"), json);
            Assert.That(d.GetProperty("element").GetProperty("boundingBox").GetProperty("maxZ").GetDouble(), Is.EqualTo(2.0), json);
            Assert.That(d.GetProperty("element2").GetProperty("boundingBox").GetProperty("maxZ").GetDouble(), Is.EqualTo(3.0), json);

            var t = d.GetProperty("linkInstance").GetProperty("transform").EnumerateArray().Select(x => x.GetDouble()).ToArray();
            Assert.That(t, Is.EqualTo(new double[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 5, 6, 7, 1 }), json);
            Assert.That(d.GetProperty("linkInstance").GetProperty("linkedDocument").GetProperty("document").GetString(), Is.EqualTo("l1"), json);

            var noBox = await RunAsync(store, "{ level(document:\"d1\", uid:\"L1\") { boundingBox { minX } props { name } } }");
            Assert.That(Data(noBox).GetProperty("level").GetProperty("boundingBox").ValueKind, Is.EqualTo(JsonValueKind.Null), noBox);
            Assert.That(Data(noBox).GetProperty("level").GetProperty("props").GetArrayLength(), Is.EqualTo(0), noBox);
        }

        [Test]
        public async Task EdgeFields_ResolveToObjects()
        {
            var store = await GraphQueryFixture.BuildAsync();
            var json = await RunAsync(store,
                "{ element(document:\"d1\", uid:\"E2\") { type { uid } level { uid } space { uid } host { uid } model { document } "
                + "systems { totalCount results { uid } } connectors { results { uid owner { uid } connectedTo { results { uid } } } } "
                + "hostedElements { totalCount } } "
                + "e1: element(document:\"d1\", uid:\"E1\") { hostedElements { totalCount results { uid } } } "
                + "elementType(document:\"d1\", uid:\"T1\") { instances { totalCount } } "
                + "level(document:\"d1\", uid:\"L1\") { members { totalCount results { kind } } } "
                + "space(document:\"d1\", uid:\"S1\") { level { uid } elements { totalCount } } "
                + "system(document:\"d1\", uid:\"SYS1\") { members { totalCount } } "
                + "document(key:\"l1\") { links { results { uid linkedDocument { document } } } } "
                + "node(key:\"d1|E1\") { neighbours(edgeKind:\"hosted-on\", outgoing:false) { totalCount results { key } } } }");
            var d = Data(json);
            var e2 = d.GetProperty("element");
            Assert.That(e2.GetProperty("type").GetProperty("uid").GetString(), Is.EqualTo("T1"), json);
            Assert.That(e2.GetProperty("level").GetProperty("uid").GetString(), Is.EqualTo("L1"), json);
            Assert.That(e2.GetProperty("space").GetProperty("uid").GetString(), Is.EqualTo("S1"), json);
            Assert.That(e2.GetProperty("host").GetProperty("uid").GetString(), Is.EqualTo("E1"), json);
            Assert.That(e2.GetProperty("model").GetProperty("document").GetString(), Is.EqualTo("d1"), json);
            Assert.That(e2.GetProperty("systems").GetProperty("totalCount").GetInt32(), Is.EqualTo(1), json);
            var conn = e2.GetProperty("connectors").GetProperty("results")[0];
            Assert.That(conn.GetProperty("uid").GetString(), Is.EqualTo("E2#1"), json);
            Assert.That(conn.GetProperty("owner").GetProperty("uid").GetString(), Is.EqualTo("E2"), json);
            Assert.That(Strings(conn.GetProperty("connectedTo").GetProperty("results"), "uid"), Is.EqualTo(new[] { "E3#1" }), json);
            Assert.That(e2.GetProperty("hostedElements").GetProperty("totalCount").GetInt32(), Is.EqualTo(0), json);
            Assert.That(Strings(d.GetProperty("e1").GetProperty("hostedElements").GetProperty("results"), "uid"), Is.EqualTo(new[] { "E2", "E3" }), json);
            Assert.That(d.GetProperty("elementType").GetProperty("instances").GetProperty("totalCount").GetInt32(), Is.EqualTo(5), json);
            Assert.That(d.GetProperty("level").GetProperty("members").GetProperty("totalCount").GetInt32(), Is.EqualTo(7), json);
            Assert.That(d.GetProperty("space").GetProperty("level").GetProperty("uid").GetString(), Is.EqualTo("L1"), json);
            Assert.That(d.GetProperty("space").GetProperty("elements").GetProperty("totalCount").GetInt32(), Is.EqualTo(2), json);
            Assert.That(d.GetProperty("system").GetProperty("members").GetProperty("totalCount").GetInt32(), Is.EqualTo(2), json);
            var link = d.GetProperty("document").GetProperty("links").GetProperty("results")[0];
            Assert.That(link.GetProperty("uid").GetString(), Is.EqualTo("LI1"), json);
            Assert.That(link.GetProperty("linkedDocument").GetProperty("document").GetString(), Is.EqualTo("l1"), json);
            Assert.That(d.GetProperty("node").GetProperty("neighbours").GetProperty("totalCount").GetInt32(), Is.EqualTo(2), json);
        }

        [Test]
        public async Task NodesFilter_KindConflict_BadFilter()
        {
            var store = await GraphQueryFixture.BuildAsync();
            var conflict = await RunAsync(store, "{ nodes(kind:\"element\", filter:{kind:\"level\"}) { totalCount } }");
            Assert.That(ErrorCode(conflict), Is.EqualTo("bad-filter"), conflict);

            var agree = await RunAsync(store, "{ nodes(kind:\"element\", filter:{kind:\"element\", category:\"Ducts\", nameContains:\"DUCT\"}) { totalCount } }");
            Assert.That(Data(agree).GetProperty("nodes").GetProperty("totalCount").GetInt32(), Is.EqualTo(5), agree);

            var kindOnly = await RunAsync(store, "{ nodes(filter:{kind:\"level\"}) { totalCount } }");
            Assert.That(Data(kindOnly).GetProperty("nodes").GetProperty("totalCount").GetInt32(), Is.EqualTo(1), kindOnly);
        }

        // ---- 11: no write surface -------------------------------------------------------------------------------

        [Test]
        public void NoWriteSurface()
        {
            var asm = typeof(GraphSchemaBuilder).Assembly;
            var schemaTypes = asm.GetTypes().Where(t => t.Namespace == "RvtDevHarness.Graph"
                && (t.Name.EndsWith("Gql", StringComparison.Ordinal) || t.Name.EndsWith("Payload", StringComparison.Ordinal)
                    || t.Name.EndsWith("Input", StringComparison.Ordinal) || t.Name.StartsWith("GraphSchema", StringComparison.Ordinal)
                    || t.Name.StartsWith("GraphQuery", StringComparison.Ordinal) || t.Name.StartsWith("GraphFreshness", StringComparison.Ordinal)))
                .ToList();
            Assert.That(schemaTypes.Count, Is.GreaterThan(20), "the schema classes were found");

            const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            bool Forbidden(Type t) => t == typeof(IGraphWriter) || t == typeof(GraphStore);
            foreach (var t in schemaTypes)
            {
                foreach (var f in t.GetFields(all)) Assert.That(Forbidden(f.FieldType), Is.False, t.Name + "." + f.Name);
                foreach (var p in t.GetProperties(all)) Assert.That(Forbidden(p.PropertyType), Is.False, t.Name + "." + p.Name);
                foreach (var m in t.GetMethods(all))
                {
                    Assert.That(Forbidden(m.ReturnType), Is.False, t.Name + "." + m.Name);
                    foreach (var p in m.GetParameters()) Assert.That(Forbidden(p.ParameterType), Is.False, t.Name + "." + m.Name + "(" + p.Name + ")");
                }

                foreach (var c in t.GetConstructors(all))
                    foreach (var p in c.GetParameters()) Assert.That(Forbidden(p.ParameterType), Is.False, t.Name + " ctor " + p.Name);
            }

            var build = typeof(GraphSchemaBuilder).GetMethod("BuildAsync", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
            Assert.That(build.GetParameters()[0].ParameterType, Is.EqualTo(typeof(IGraphReader)));
        }

        // ---- 12: cost calibration -------------------------------------------------------------------------------

        private const long Huge = 1L << 40;

        private static async Task<bool> PassesAsync(GraphStore store, string query, double field, double type)
        {
            var json = await RunAsync(store, query, o => { o.MaxFieldCost = field; o.MaxTypeCost = type; });
            return !HasErrors(json);
        }

        private static async Task<long> MinPassingAsync(GraphStore store, string query, bool field)
        {
            Assert.That(await PassesAsync(store, query, Huge, Huge), Is.True, "the operation must succeed with unlimited cost");
            long lo = 1, hi = Huge;
            while (lo < hi)
            {
                var mid = lo + (hi - lo) / 2;
                var ok = field ? await PassesAsync(store, query, mid, Huge) : await PassesAsync(store, query, Huge, mid);
                if (ok) hi = mid;
                else lo = mid + 1;
            }

            return lo;
        }

        [Test]
        public async Task CostCalibration_MeasuresRealOps()
        {
            var store = await GraphQueryFixture.BuildAsync();
            long maxField = 0, maxType = 0;
            foreach (var (name, query) in RealOps)
            {
                var f = await MinPassingAsync(store, query, field: true);
                var t = await MinPassingAsync(store, query, field: false);
                maxField = Math.Max(maxField, f);
                maxType = Math.Max(maxType, t);
                TestContext.Out.WriteLine("calibration " + name + " field=" + f.ToString(CultureInfo.InvariantCulture)
                    + " type=" + t.ToString(CultureInfo.InvariantCulture));
            }

            // The G11 probe, for the record (it is refused by the defaults; its own cost is what the limits must stay under).
            var probeField = await MinPassingAsync(store, G11Cost, field: true);
            var probeType = await MinPassingAsync(store, G11Cost, field: false);
            TestContext.Out.WriteLine("calibration G11-cost field=" + probeField.ToString(CultureInfo.InvariantCulture)
                + " type=" + probeType.ToString(CultureInfo.InvariantCulture));
            TestContext.Out.WriteLine("calibration max field=" + maxField.ToString(CultureInfo.InvariantCulture)
                + " type=" + maxType.ToString(CultureInfo.InvariantCulture));
            Assert.That(maxField, Is.GreaterThan(0));
            Assert.That(maxType, Is.GreaterThan(0));
        }

        [Test]
        public async Task TypeCostLimit_IsEnforced_WithAnHcCode()
        {
            var store = await GraphQueryFixture.BuildAsync();
            var json = await RunAsync(store, G4, o => { o.MaxFieldCost = Huge; o.MaxTypeCost = 100; });
            TestContext.Out.WriteLine("type cost refusal: " + json);
            Assert.That(HasErrors(json), Is.True, json);
            Assert.That(ErrorCode(json), Is.EqualTo("HC0047"), json);
            var field = await RunAsync(store, G4, o => { o.MaxFieldCost = 100; o.MaxTypeCost = Huge; });
            TestContext.Out.WriteLine("field cost refusal: " + field);
            Assert.That(ErrorCode(field), Is.EqualTo("HC0047"), field);
        }

        [Test]
        public async Task CostLimits_AreCalibrated()
        {
            var store = await GraphQueryFixture.BuildAsync();
            long maxField = 0, maxType = 0;
            foreach (var (name, query) in RealOps)
            {
                maxField = Math.Max(maxField, await MinPassingAsync(store, query, field: true));
                maxType = Math.Max(maxType, await MinPassingAsync(store, query, field: false));

                var json = await RunAsync(store, query);
                Assert.That(HasErrors(json), Is.False, name + " must pass under the default options: " + json);
            }

            Assert.That(GraphQueryOptions.DefaultMaxFieldCost, Is.InRange(1.5 * maxField, 3.0 * maxField), "field limit is neither tight nor loose");
            Assert.That(GraphQueryOptions.DefaultMaxTypeCost, Is.InRange(1.5 * maxType, 3.0 * maxType), "type limit is neither tight nor loose");

            var probe = await RunAsync(store, G11Cost);
            Assert.That(HasErrors(probe), Is.True, "the G11 cost probe must be refused under the defaults: " + probe);
            Assert.That(ErrorCode(probe), Is.EqualTo("HC0047"), probe);
        }

        // ---- 13: bounded work (WP-KG.3 section 13, KG.3a-fix) ---------------------------------------------------

        private static string Aliases(string body, int n)
        {
            var sb = new StringBuilder("{");
            for (var i = 0; i < n; i++) sb.Append('a').Append(i.ToString(CultureInfo.InvariantCulture)).Append(':').Append(body).Append(' ');
            return sb.Append('}').ToString();
        }

        /// <summary>One host document, <paramref name="levels"/> levels, <paramref name="perLevel"/> elements on each (with 4 props), every element in-model and on-level.</summary>
        private static async Task<GraphStore> HubStoreAsync(int levels, int perLevel)
        {
            var nodes = new List<GraphNode>();
            var edges = new List<GraphEdge>();
            var docKey = GraphKeys.NodeKey("d1", GraphKeys.DocumentUid);
            nodes.Add(new GraphNode { Key = docKey, Kind = GraphNodeKinds.Document, Document = "d1", Uid = GraphKeys.DocumentUid, Name = "Host" });
            for (var l = 0; l < levels; l++)
            {
                var uid = "L" + l.ToString(CultureInfo.InvariantCulture);
                nodes.Add(new GraphNode { Key = GraphKeys.NodeKey("d1", uid), Kind = GraphNodeKinds.Level, Document = "d1", Uid = uid, Name = "Level " + uid });
            }

            for (var l = 0; l < levels; l++)
            {
                var levelKey = GraphKeys.NodeKey("d1", "L" + l.ToString(CultureInfo.InvariantCulture));
                for (var j = 0; j < perLevel; j++)
                {
                    var uid = "E" + l.ToString(CultureInfo.InvariantCulture) + "_" + j.ToString(CultureInfo.InvariantCulture);
                    var key = GraphKeys.NodeKey("d1", uid);
                    var props = new Dictionary<string, object?>();
                    for (var p = 0; p < 4; p++) props["p" + p.ToString(CultureInfo.InvariantCulture)] = "value-" + p.ToString(CultureInfo.InvariantCulture) + "-" + uid;
                    nodes.Add(new GraphNode
                    {
                        Key = key, Kind = GraphNodeKinds.Element, Document = "d1", Uid = uid, Name = "Element " + uid, Category = "Ducts", Props = props,
                    });
                    edges.Add(new GraphEdge(GraphEdgeKinds.InModel, key, docKey));
                    edges.Add(new GraphEdge(GraphEdgeKinds.OnLevel, key, levelKey));
                }
            }

            var store = new GraphStore();
            using (await store.Lease.AcquireWriteAsync())
            {
                store.BulkLoad(nodes, edges);
            }

            return store;
        }

        // The auditor's worst admitted shape (W5): every level, and for each level all its members. Two aliases.
        private const string TwoLevelPage = "nodes(kind:\"level\", pagination:{limit:500}) { results { "
            + "neighbours(outgoing:false, edgeKind:\"on-level\", pagination:{limit:500}) { results { key name category } } } }";

        [Test]
        public async Task RowBudget_TwoLevel500x500Shape_RefusedFast_AndSmall()
        {
            var store = await HubStoreAsync(levels: 300, perLevel: 300);
            var ex = await ExecutorAsync(store);
            var query = "{ a0: " + TwoLevelPage + " a1: " + TwoLevelPage + " }";

            // Warm the JIT and the executor on the same shape with one row, so the measurement is the request and not first-use set-up.
            var warm = await GraphQueryFixture.RunAsync(ex, store,
                "{ summary { generation } nodes(kind:\"level\", pagination:{limit:1}) { results { neighbours(outgoing:false, edgeKind:\"on-level\", pagination:{limit:1}) { results { key category } } } } }");
            Assert.That(HasErrors(warm), Is.False, warm);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            var before = GC.GetTotalAllocatedBytes(true);
            var sw = Stopwatch.StartNew();
            var json = await GraphQueryFixture.RunAsync(ex, store, query);
            sw.Stop();
            var allocated = GC.GetTotalAllocatedBytes(true) - before;
            TestContext.Out.WriteLine("rowbudget two-level: ms=" + sw.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture)
                + " allocatedMB=" + (allocated / 1048576.0).ToString("F1", CultureInfo.InvariantCulture)
                + " resultChars=" + json.Length.ToString(CultureInfo.InvariantCulture));

            Assert.That(ErrorCode(json), Is.EqualTo("too-many-rows"), json.Length > 600 ? json.Substring(0, 600) : json);
            Assert.That(ErrorText(json), Does.Contain("more than 5000 rows"));
            Assert.That(IsNullData(json), Is.True);
            Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(1)), "refused in under a second");
            Assert.That(allocated, Is.LessThan(100L * 1024 * 1024), "and the refused request allocated under 100 MB");
        }

        [Test]
        public async Task RowBudget_OnePageOf500_Passes()
        {
            var store = await HubStoreAsync(levels: 1, perLevel: 600);
            var json = await RunAsync(store, "{ nodes(kind:\"element\", pagination:{limit:500}) { totalCount pagination { pageSize } results { key name props { name } } } }");
            Assert.That(HasErrors(json), Is.False, json.Length > 600 ? json.Substring(0, 600) : json);
            var page = Data(json).GetProperty("nodes");
            Assert.That(page.GetProperty("pagination").GetProperty("pageSize").GetInt32(), Is.EqualTo(500));
            Assert.That(page.GetProperty("results").GetArrayLength(), Is.EqualTo(500));
        }

        [TestCase(100, true)]
        [TestCase(99, false)]
        public async Task RowBudget_Boundary_IsInclusive(int budget, bool passes)
        {
            var store = await GraphQueryFixture.BuildAsync(extraElements: 150);
            var json = await RunAsync(store, "{ nodes(kind:\"element\", pagination:{limit:100}) { totalCount } }", o => o.MaxRowsPerRequest = budget);
            if (passes)
            {
                Assert.That(HasErrors(json), Is.False, json);
            }
            else
            {
                Assert.That(ErrorCode(json), Is.EqualTo("too-many-rows"), json);
                Assert.That(IsNullData(json), Is.True, json);
            }
        }

        [Test]
        public void RowBudget_DefaultIs5000()
        {
            Assert.That(GraphQueryOptions.DefaultMaxRowsPerRequest, Is.EqualTo(5000));
            Assert.That(new GraphQueryOptions().MaxRowsPerRequest, Is.EqualTo(5000));
        }

        // Every list or page field of GraphTypes.cs, with a query that makes only that field produce rows, and the row count it charges.
        // The three groups: page fields (the page's item count), list fields (the list's length) and the summary lists (built together).
        private static IEnumerable<TestCaseData> ListFieldCases()
        {
            yield return new TestCaseData("Query.nodes", "{ nodes(kind:\"element\", filter:{document:\"d1\"}) { totalCount } }", 5);
            yield return new TestCaseData("Query.overlaps", "{ overlaps(a:{kind:\"element\",document:\"d1\",category:\"Ducts\"}, b:{kind:\"element\",document:\"l1\"}) { totalCount } }", 2);
            yield return new TestCaseData("Node.neighbours", "{ node(key:\"d1|E1\") { neighbours { totalCount } } }", 6);
            yield return new TestCaseData("Document.links", "{ document(key:\"l1\") { links { totalCount } } }", 1);
            yield return new TestCaseData("Level.members", "{ level(document:\"d1\", uid:\"L1\") { members { totalCount } } }", 7);
            yield return new TestCaseData("Space.elements", "{ space(document:\"d1\", uid:\"S1\") { elements { totalCount } } }", 2);
            yield return new TestCaseData("System.members", "{ system(document:\"d1\", uid:\"SYS1\") { members { totalCount } } }", 2);
            yield return new TestCaseData("ElementType.instances", "{ elementType(document:\"d1\", uid:\"T1\") { instances { totalCount } } }", 5);
            yield return new TestCaseData("Element.hostedElements", "{ element(document:\"d1\", uid:\"E1\") { hostedElements { totalCount } } }", 2);
            yield return new TestCaseData("Element.connectors", "{ element(document:\"d1\", uid:\"E1\") { connectors { totalCount } } }", 1);
            yield return new TestCaseData("Element.systems", "{ element(document:\"d1\", uid:\"E1\") { systems { totalCount } } }", 1);
            yield return new TestCaseData("Connector.connectedTo", "{ connector(document:\"d1\", uid:\"E1#1\") { connectedTo { totalCount } } }", 1);
            yield return new TestCaseData("Element.connectedElements", "{ element(document:\"d1\", uid:\"E1\") { connectedElements(maxDepth: 3) { totalCount } } }", 3);
            yield return new TestCaseData("props", "{ element(document:\"d1\", uid:\"E1\") { props { name } } }", 5);
            yield return new TestCaseData("LinkInstance.transform", "{ linkInstance(document:\"d1\", uid:\"LI1\") { transform } }", 16);
            yield return new TestCaseData("Query.summary (nodeCounts, edgeCounts, documents, staleDocuments)", "{ summary { generation } }",
                GraphNodeKinds.All.Count + GraphEdgeKinds.All.Count + 2 + 0);
        }

        [TestCaseSource(nameof(ListFieldCases))]
        public async Task RowBudget_EveryListField_Charges_ItsRows(string field, string query, int rows)
        {
            var store = await GraphQueryFixture.BuildAsync();
            var fits = await RunAsync(store, query, o => o.MaxRowsPerRequest = rows);
            Assert.That(HasErrors(fits), Is.False, field + " at exactly its row count: " + fits);

            var over = await RunAsync(store, query, o => o.MaxRowsPerRequest = rows - 1);
            Assert.That(ErrorCode(over), Is.EqualTo("too-many-rows"), field + " one row over: " + over);
        }

        [Test]
        public async Task RowBudget_SingleObjectFields_AreNotRows()
        {
            var store = await GraphQueryFixture.BuildAsync();
            var json = await RunAsync(store,
                "{ element(document:\"d1\", uid:\"E2\") { uid type { uid } level { uid } space { uid } host { uid } model { document } boundingBox { minX } } "
                + "level(document:\"d1\", uid:\"L1\") { name } node(key:\"d1|E1\") { key } }",
                o => o.MaxRowsPerRequest = 0);
            Assert.That(HasErrors(json), Is.False, json);
        }

        [Test]
        public async Task RowBudget_IsPerRequest_NotSharedAcrossRequests()
        {
            var store = await GraphQueryFixture.BuildAsync(extraElements: 20);
            var arrived = 0;
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var hooks = new GraphQueryHooks
            {
                BeforeResolve = async ct =>
                {
                    if (Interlocked.Increment(ref arrived) >= 2) gate.TrySetResult(true);
                    await gate.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                },
            };
            var ex = await ExecutorAsync(store, o => o.MaxRowsPerRequest = 10, hooks);
            const string six = "{ nodes(kind:\"element\", pagination:{limit:6}) { totalCount } }";

            // Two requests in flight at the same time (the hook holds each until both have arrived), 6 rows each: 12 in total over a
            // budget of 10. Each has its own counter, so both pass; one shared counter would refuse the second.
            var both = await Task.WhenAll(GraphQueryFixture.RunAsync(ex, store, six), GraphQueryFixture.RunAsync(ex, store, six));
            Assert.That(HasErrors(both[0]), Is.False, both[0]);
            Assert.That(HasErrors(both[1]), Is.False, both[1]);

            // And one after the other: a counter that outlived its request would be at 12 here.
            for (var i = 0; i < 3; i++)
                Assert.That(HasErrors(await GraphQueryFixture.RunAsync(ex, store, six)), Is.False, "request " + i.ToString(CultureInfo.InvariantCulture));

            // A refused request does not poison the next one.
            var refused = await GraphQueryFixture.RunAsync(ex, store, "{ nodes(kind:\"element\", pagination:{limit:12}) { totalCount } }");
            Assert.That(ErrorCode(refused), Is.EqualTo("too-many-rows"), refused);
            Assert.That(HasErrors(await GraphQueryFixture.RunAsync(ex, store, six)), Is.False);
        }

        [Test]
        public async Task RowBudget_ConcurrentRequests_EachRefuseOnTheirOwnBudget()
        {
            var store = await GraphQueryFixture.BuildAsync(extraElements: 20);
            var ex = await ExecutorAsync(store, o => o.MaxRowsPerRequest = 10);
            const string six = "{ a: nodes(kind:\"element\", pagination:{limit:6}) { totalCount } }";
            const string twelve = "{ a: nodes(kind:\"element\", pagination:{limit:6}) { totalCount } b: nodes(kind:\"element\", pagination:{limit:6}) { totalCount } }";
            var tasks = new List<Task<string>>();
            for (var i = 0; i < 20; i++) tasks.Add(GraphQueryFixture.RunAsync(ex, store, i % 2 == 0 ? six : twelve));
            var results = await Task.WhenAll(tasks);
            for (var i = 0; i < results.Length; i++)
            {
                if (i % 2 == 0) Assert.That(HasErrors(results[i]), Is.False, "request " + i.ToString(CultureInfo.InvariantCulture) + ": " + results[i]);
                else Assert.That(ErrorCode(results[i]), Is.EqualTo("too-many-rows"), "request " + i.ToString(CultureInfo.InvariantCulture) + ": " + results[i]);
            }
        }

        private sealed class CountingNeighboursReader : DelegatingReader
        {
            private int _calls;

            public CountingNeighboursReader(IGraphReader inner)
                : base(inner)
            {
            }

            public int Calls => Volatile.Read(ref _calls);

            public override GraphPage<GraphNode> Neighbours(string key, string? edgeKind, EdgeDirection direction, string? cursor = null, int limit = 50, CancellationToken ct = default)
            {
                Interlocked.Increment(ref _calls);
                return base.Neighbours(key, edgeKind, direction, cursor, limit, ct);
            }
        }

        [Test]
        public async Task RowBudget_RefusedRequest_StopsDoingStoreWork()
        {
            // 300 levels of 300 members each: unbounded, the two aliases make 600 store calls of 300 rows. Once the budget (5,000 rows,
            // about 17 members pages) is blown, the remaining resolvers must refuse before touching the store.
            var store = await HubStoreAsync(levels: 300, perLevel: 300);
            var reader = new CountingNeighboursReader(store);
            var json = await RunAsync(store, "{ a0: " + TwoLevelPage + " a1: " + TwoLevelPage + " }", reader: reader);
            Assert.That(ErrorCode(json), Is.EqualTo("too-many-rows"));
            TestContext.Out.WriteLine("rowbudget store calls after refusal: " + reader.Calls.ToString(CultureInfo.InvariantCulture) + " of 600");
            Assert.That(reader.Calls, Is.LessThan(120), "of 600 possible members-page calls");
        }

        // ---- 15: one refusal per request (WP-KG.3 section 15, KG.3a-fix2) ---------------------------------------

        private static int ErrorCount(string json)
        {
            var root = Root(json);
            return root.TryGetProperty("errors", out var errors) ? errors.GetArrayLength() : 0;
        }

        [Test]
        public async Task RowBudget_Tripped_ReportsOneError_HoweverManyResolversRemain()
        {
            // The re-audit's N-F1 shape: 500 rows with 208 pages each, 104,000 resolvers, nearly all of them after the trip.
            var store = await HubStoreAsync(levels: 10, perLevel: 2000);
            var ex = await ExecutorAsync(store);
            var sb = new StringBuilder("{ nodes(kind:\"element\", pagination:{limit:500}) { results {");
            for (var i = 0; i < 208; i++)
                sb.Append(' ').Append(("z" + i.ToString(CultureInfo.InvariantCulture)).PadRight(200, '_')).Append(": neighbours { totalCount }");
            var query = sb.Append(" } } }").ToString();
            Assert.That(Encoding.UTF8.GetByteCount(query), Is.LessThanOrEqualTo(65536), "fits the query cap");

            var warm = await GraphQueryFixture.RunAsync(ex, store, "{ nodes(kind:\"element\", pagination:{limit:1}) { results { neighbours { totalCount } } } }");
            Assert.That(HasErrors(warm), Is.False, warm);

            var before = GC.GetTotalAllocatedBytes(true);
            var sw = Stopwatch.StartNew();
            var json = await GraphQueryFixture.RunAsync(ex, store, query);
            sw.Stop();
            var allocated = GC.GetTotalAllocatedBytes(true) - before;
            TestContext.Out.WriteLine("one refusal: ms=" + sw.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture)
                + " allocatedMB=" + (allocated / 1048576.0).ToString("F1", CultureInfo.InvariantCulture)
                + " resultChars=" + json.Length.ToString(CultureInfo.InvariantCulture));

            Assert.That(ErrorCode(json), Is.EqualTo("too-many-rows"), json.Length > 600 ? json.Substring(0, 600) : json);
            Assert.That(ErrorCount(json), Is.EqualTo(1));
            Assert.That(allocated, Is.LessThan(250L * 1024 * 1024));
            Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)));
        }

        /// <summary>Counts every store call.</summary>
        private sealed class CallCountingReader : DelegatingReader
        {
            private int _calls;

            public CallCountingReader(IGraphReader inner)
                : base(inner)
            {
            }

            public int Calls => Volatile.Read(ref _calls);

            private T Count<T>(T result)
            {
                Interlocked.Increment(ref _calls);
                return result;
            }

            public override GraphNode? GetByKey(string key, CancellationToken ct = default) => Count(base.GetByKey(key, ct));

            public override GraphNode? GetByDocumentAndUid(string document, string uid, CancellationToken ct = default) => Count(base.GetByDocumentAndUid(document, uid, ct));

            public override GraphPage<GraphNode> Neighbours(string key, string? edgeKind, EdgeDirection direction, string? cursor = null, int limit = 50, CancellationToken ct = default) =>
                Count(base.Neighbours(key, edgeKind, direction, cursor, limit, ct));

            public override GraphPage<GraphNode> Nodes(GraphNodeFilter filter, string? cursor = null, int limit = 50, CancellationToken ct = default) =>
                Count(base.Nodes(filter, cursor, limit, ct));

            public override GraphPage<GraphOverlapPair> Overlaps(GraphNodeFilter a, GraphNodeFilter b, string? cursor = null, int limit = 50, CancellationToken ct = default) =>
                Count(base.Overlaps(a, b, cursor, limit, ct));

            public override GraphCounts CountsByKind(CancellationToken ct = default) => Count(base.CountsByKind(ct));

            public override IReadOnlyList<GraphDocumentInfo> Documents(CancellationToken ct = default) => Count(base.Documents(ct));
        }

        // "trip" blows the budget; the hook holds the other root back until it has, so the sibling always runs after the trip.
        [TestCase("nodes(kind:\"element\") { totalCount }")]
        [TestCase("overlaps(a:{kind:\"element\"}, b:{kind:\"element\"}) { totalCount }")]
        [TestCase("summary { generation }")]
        [TestCase("node(key:\"d1|E1\") { key }")]
        [TestCase("element(document:\"d1\", uid:\"E1\") { uid }")]
        [TestCase("document(key:\"d1\") { title }")]
        public async Task RowBudget_Tripped_SiblingRootMakesNoStoreCall(string sibling)
        {
            var store = await GraphQueryFixture.BuildAsync();
            var reader = new CallCountingReader(store);
            var roots = 0;
            // The first root to arrive runs at once; the others wait until it has made its (refused) store call.
            var hooks = new GraphQueryHooks
            {
                BeforeResolve = async ct =>
                {
                    if (Interlocked.Increment(ref roots) == 1) return;
                    var deadline = Stopwatch.StartNew();
                    while (reader.Calls == 0 && deadline.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(5, ct);
                    await Task.Delay(50, ct); // the call has returned; let its charge trip the budget
                },
            };
            var json = await RunAsync(store, "{ trip: nodes(kind:\"element\") { totalCount } after: " + sibling + " }",
                o => o.MaxRowsPerRequest = 1, hooks, reader: reader);
            Assert.That(ErrorCount(json), Is.EqualTo(1), json);
            Assert.That(ErrorCode(json), Is.EqualTo("too-many-rows"), json);
            Assert.That(roots, Is.EqualTo(2), "both roots ran");
            Assert.That(reader.Calls, Is.EqualTo(1), "only the root that tripped the budget reached the store");
        }

        [Test]
        public async Task RowBudget_Tripped_SingleObjectFieldsMakeNoStoreCall()
        {
            // The page of 5 fits a budget of 5; the first element's connector page trips it, and every later single-object field
            // (5 elements x 5 fields) must return null without reaching the store.
            var store = await GraphQueryFixture.BuildAsync();
            var reader = new CountingNeighboursReader(store);
            var json = await RunAsync(store, "{ elementType(document:\"d1\", uid:\"T1\") { instances { results { "
                + "connectors { totalCount } type { uid } level { uid } host { uid } space { uid } model { uid } } } } }",
                o => o.MaxRowsPerRequest = 5, reader: reader);
            Assert.That(ErrorCount(json), Is.EqualTo(1), json);
            Assert.That(ErrorCode(json), Is.EqualTo("too-many-rows"), json);
            Assert.That(reader.Calls, Is.EqualTo(2), "the instances page and the connectors page that tripped");
        }

        [Test]
        public async Task OverlapsAliases_RefusedByCost_BeforeAnyResolverRuns()
        {
            var store = await GraphQueryFixture.BuildAsync();
            var calls = 0;
            var hooks = new GraphQueryHooks { BeforeResolve = _ => { Interlocked.Increment(ref calls); return Task.CompletedTask; } };
            const string ov = "overlaps(a:{kind:\"element\"},b:{kind:\"element\"},pagination:{limit:1}){totalCount truncated}";

            // The most aliases that fit the 64 KiB query cap and the parser's 2,048-field cap (3 fields per alias: 682, the audit's number).
            var n = 1;
            while (n < 682 && Encoding.UTF8.GetByteCount(Aliases(ov, n + 1)) <= 65536) n++;
            TestContext.Out.WriteLine("overlaps aliases (64 KiB and field cap): " + n.ToString(CultureInfo.InvariantCulture));
            Assert.That(n, Is.GreaterThan(600), "the audit's shape");

            var json = await RunAsync(store, Aliases(ov, n), hooks: hooks);
            Assert.That(ErrorCode(json), Is.EqualTo("HC0047"), json.Length > 400 ? json.Substring(0, 400) : json);
            Assert.That(calls, Is.EqualTo(0), "refused before execution");

            // At 20,000 each, the 210,000 field limit admits a handful and no more than ten.
            Assert.That(HasErrors(await RunAsync(store, Aliases(ov, 5))), Is.False, "5 overlaps calls are admitted");
            Assert.That(ErrorCode(await RunAsync(store, Aliases(ov, 11))), Is.EqualTo("HC0047"), "11 overlaps calls are refused");
        }

        [Test]
        public async Task NodesAliases_RefusedByCost_BeforeAnyResolverRuns()
        {
            var store = await GraphQueryFixture.BuildAsync();
            var calls = 0;
            var hooks = new GraphQueryHooks { BeforeResolve = _ => { Interlocked.Increment(ref calls); return Task.CompletedTask; } };
            const string nd = "nodes(filter:{nameContains:\"zz\"}){totalCount}";

            var json = await RunAsync(store, Aliases(nd, 1024), hooks: hooks);
            Assert.That(ErrorCode(json), Is.EqualTo("HC0047"), json.Length > 400 ? json.Substring(0, 400) : json);
            Assert.That(calls, Is.EqualTo(0), "refused before execution");

            Assert.That(HasErrors(await RunAsync(store, Aliases(nd, 50))), Is.False, "50 node scans are admitted");
        }

        private sealed class GateReader : DelegatingReader
        {
            private readonly string _member;

            public GateReader(IGraphReader inner, string member)
                : base(inner)
            {
                _member = member;
            }

            // Waits on the token the resolver passed in. A resolver that passed CancellationToken.None would sit here for the whole 8 s.
            private void Gate(string member, CancellationToken ct)
            {
                if (!string.Equals(member, _member, StringComparison.Ordinal)) return;
                if (ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(8))) ct.ThrowIfCancellationRequested();
            }

            public override GraphNode? GetByKey(string key, CancellationToken ct = default)
            {
                Gate(nameof(GetByKey), ct);
                return base.GetByKey(key, ct);
            }

            public override GraphNode? GetByDocumentAndUid(string document, string uid, CancellationToken ct = default)
            {
                Gate(nameof(GetByDocumentAndUid), ct);
                return base.GetByDocumentAndUid(document, uid, ct);
            }

            public override GraphPage<GraphNode> Neighbours(string key, string? edgeKind, EdgeDirection direction, string? cursor = null, int limit = 50, CancellationToken ct = default)
            {
                Gate(nameof(Neighbours), ct);
                return base.Neighbours(key, edgeKind, direction, cursor, limit, ct);
            }

            public override GraphPage<GraphNode> Nodes(GraphNodeFilter filter, string? cursor = null, int limit = 50, CancellationToken ct = default)
            {
                Gate(nameof(Nodes), ct);
                return base.Nodes(filter, cursor, limit, ct);
            }

            public override GraphTraceResult Trace(string startKey, int maxDepth, IReadOnlyList<string>? edgeKinds, int limit = 50, CancellationToken ct = default)
            {
                Gate(nameof(Trace), ct);
                return base.Trace(startKey, maxDepth, edgeKinds, limit, ct);
            }

            public override GraphPage<GraphOverlapPair> Overlaps(GraphNodeFilter a, GraphNodeFilter b, string? cursor = null, int limit = 50, CancellationToken ct = default)
            {
                Gate(nameof(Overlaps), ct);
                return base.Overlaps(a, b, cursor, limit, ct);
            }

            public override GraphCounts CountsByKind(CancellationToken ct = default)
            {
                Gate(nameof(CountsByKind), ct);
                return base.CountsByKind(ct);
            }

            public override IReadOnlyList<GraphDocumentInfo> Documents(CancellationToken ct = default)
            {
                Gate(nameof(Documents), ct);
                return base.Documents(ct);
            }

            public override bool IsDocumentStale(string documentKey, CancellationToken ct = default)
            {
                Gate(nameof(IsDocumentStale), ct);
                return base.IsDocumentStale(documentKey, ct);
            }

            public override IReadOnlyList<string> StaleDocuments(CancellationToken ct = default)
            {
                Gate(nameof(StaleDocuments), ct);
                return base.StaleDocuments(ct);
            }
        }

        // One query per store member the schema calls; each blocks inside that member until the request token fires.
        private static IEnumerable<TestCaseData> StoreCallCases()
        {
            yield return new TestCaseData("GetByKey", "{ node(key:\"d1|E1\") { key } }");
            yield return new TestCaseData("GetByDocumentAndUid", "{ element(document:\"d1\", uid:\"E1\") { key } }");
            yield return new TestCaseData("Neighbours", "{ node(key:\"d1|E1\") { neighbours { totalCount } } }");
            yield return new TestCaseData("Nodes", "{ nodes(kind:\"element\") { totalCount } }");
            yield return new TestCaseData("Trace", "{ element(document:\"d1\", uid:\"E1\") { connectedElements(maxDepth: 3) { totalCount } } }");
            yield return new TestCaseData("Overlaps", G7);
            yield return new TestCaseData("CountsByKind", "{ summary { generation } }");
            yield return new TestCaseData("Documents", "{ summary { documents { key } } }");
            yield return new TestCaseData("IsDocumentStale", "{ document(key:\"d1\") { stale } }");
            yield return new TestCaseData("StaleDocuments", "{ summary { staleDocuments } }");
        }

        [TestCaseSource(nameof(StoreCallCases))]
        public async Task StoreCalls_ReceiveTheRequestToken_SoATimeoutEndsThem(string member, string query)
        {
            var store = await GraphQueryFixture.BuildAsync();
            var sw = Stopwatch.StartNew();
            var json = await RunAsync(store, query, o => o.ExecutionTimeout = TimeSpan.FromMilliseconds(300), reader: new GateReader(store, member));
            sw.Stop();
            Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(5)), member + ": " + json);
            Assert.That(ErrorCode(json) == "HC0045" || ErrorText(json).Contains("timeout", StringComparison.OrdinalIgnoreCase), Is.True, member + ": " + json);
        }

        [Test]
        public async Task ParserFieldCap_Pinned_Hc0014()
        {
            var store = await GraphQueryFixture.BuildAsync();
            string Fields(int n)
            {
                var sb = new StringBuilder("{");
                for (var i = 0; i < n; i++) sb.Append('f').Append(i.ToString(CultureInfo.InvariantCulture)).Append(":__typename ");
                return sb.Append('}').ToString();
            }

            var ok = await RunAsync(store, Fields(2048));
            Assert.That(HasErrors(ok), Is.False, "2,048 fields are parsed");

            var over = await RunAsync(store, Fields(2049));
            Assert.That(ErrorCode(over), Is.EqualTo("HC0014"), over);
            Assert.That(IsNullData(over), Is.True);
        }

        [Test]
        public async Task IntrospectionDepth_Pinned_Hc0086()
        {
            var store = await GraphQueryFixture.BuildAsync();
            var deep = "{ __schema { types { fields { type { fields { type { fields { type { fields { type { name } } } } } } } } } } }";
            var json = await RunAsync(store, deep);
            Assert.That(ErrorCode(json), Is.EqualTo("HC0086"), json);
            Assert.That(IsNullData(json), Is.True);

            var shallow = await RunAsync(store, "{ __type(name:\"Element\") { name fields { name type { name kind } } } }");
            Assert.That(HasErrors(shallow), Is.False, shallow);
        }
    }
}
