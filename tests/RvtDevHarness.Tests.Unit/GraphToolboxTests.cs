using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using RvtDevHarness.Core.Graph;
using RvtDevHarness.Graph;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// A small building shared by the query and store tests. Two pumps feed terminals through ducts:
    ///   P1 - D1 - T(ee) - D2 - A1        (system "Supply 1": all of them; A1 in R1, A2 in R2)
    ///                   \ D3 - A2
    ///   P1 - W1 - TW - W2 - P2           (system "Water": P1, W1, TW, W2, P2)
    ///   A3 is joined to nothing; L3 is a ring of three (C1, C2, C3) for the cycle case.
    /// Doors DR1 and DR2 are hosted by wall WL. Two spaces are called "Hall".
    /// </summary>
    internal static class GraphModel
    {
        public const string Doc = "m";

        public static string Key(string uid) => GraphKeys.NodeKey(Doc, uid);

        public static (List<GraphNode> Nodes, List<GraphEdge> Edges) Build()
        {
            var nodes = new List<GraphNode>();
            var edges = new List<GraphEdge>();

            void Node(string uid, string kind, string name, string? category = null, GraphBbox? box = null, params (string, object?)[] props)
            {
                nodes.Add(new GraphNode
                {
                    Key = Key(uid), Kind = kind, Document = Doc, Uid = uid, Name = name, Category = category, Bbox = box,
                    Props = props.ToDictionary(p => p.Item1, p => p.Item2),
                });
            }

            void Edge(string kind, string from, string to) => edges.Add(new GraphEdge(kind, Key(from), Key(to)));

            void Element(string uid, string name, string category, string level, double x, string? space = null, string? system = null, params (string, object?)[] props)
            {
                Node(uid, GraphNodeKinds.Element, name, category, new GraphBbox(x, 0, 0, x + 1, 1, 1), props);
                Edge(GraphEdgeKinds.InModel, uid, GraphKeys.DocumentUid);
                Edge(GraphEdgeKinds.OnLevel, uid, level);
                if (space != null) Edge(GraphEdgeKinds.InSpace, uid, space);
                if (system != null) Edge(GraphEdgeKinds.InSystem, uid, system);
            }

            var ports = new Dictionary<string, int>();
            string Port(string uid)
            {
                ports[uid] = ports.TryGetValue(uid, out var n) ? n + 1 : 1;
                var port = GraphKeys.ConnectorUid(uid, ports[uid]);
                Node(port, GraphNodeKinds.Connector, "port");
                Edge(GraphEdgeKinds.HasConnector, uid, port);
                return port;
            }

            // Only one direction is stored, so the tests also show that a joint is followed both ways.
            void Join(string a, string b) => Edge(GraphEdgeKinds.ConnectsTo, Port(a), Port(b));

            Node(GraphKeys.DocumentUid, GraphNodeKinds.Document, "Model");
            Node("L1", GraphNodeKinds.Level, "Level 1");
            Node("L2", GraphNodeKinds.Level, "Level 2");
            Node("S1", GraphNodeKinds.System, "Supply 1");
            Node("SW", GraphNodeKinds.System, "Water");
            Node("R1", GraphNodeKinds.Space, "Hall", null, new GraphBbox(0, 0, 0, 9, 9, 3), ("Area_m2", 20.5));
            Node("R2", GraphNodeKinds.Space, "Hall", null, new GraphBbox(9, 0, 0, 20, 9, 3), ("Area_m2", 30.0));
            Node("R3", GraphNodeKinds.Space, "Office", null, null, ("Area_m2", 10.0));
            foreach (var r in new[] { "R1", "R2" }) Edge(GraphEdgeKinds.OnLevel, r, "L1");
            Edge(GraphEdgeKinds.OnLevel, "R3", "L2");

            Element("P1", "Pump:A", "Mechanical Equipment", "L1", 0, "R1", "S1", ("Flow", 5));
            Edge(GraphEdgeKinds.InSystem, "P1", "SW");
            Element("P2", "Pump:B", "Mechanical Equipment", "L2", 100, "R3", "SW", ("Flow", 7.5));
            Element("D1", "Duct", "Ducts", "L1", 2, "R1", "S1");
            Element("T", "Tee", "Duct Fittings", "L1", 4, null, "S1");
            Element("D2", "Duct", "Ducts", "L1", 6, null, "S1");
            Element("D3", "Duct", "Ducts", "L1", 8, null, "S1");
            Element("A1", "Diffuser", "Air Terminals", "L1", 10, "R1", "S1");
            Element("A2", "Diffuser", "Air Terminals", "L1", 12, "R2", "S1", ("Mark", "10"));
            Element("A3", "Diffuser", "Air Terminals", "L2", 14, "R3", null, ("Mark", "x\"y"));
            Element("W1", "Pipe", "Pipes", "L1", 40, null, "SW");
            Element("TW", "Pipe Tee", "Pipe Fittings", "L1", 50, null, "SW");
            Element("W2", "Pipe", "Pipes", "L2", 60, null, "SW");
            foreach (var c in new[] { "C1", "C2", "C3" }) Element(c, "Ring", "Pipes", "L2", 200 + c[1], null, null);
            Element("WL", "Wall", "Walls", "L1", 300);
            Element("DR1", "Door:Single", "Doors", "L1", 300.2);
            Element("DR2", "Door:Double", "Doors", "L1", 300.4);
            Edge(GraphEdgeKinds.HostedOn, "DR1", "WL");
            Edge(GraphEdgeKinds.HostedOn, "DR2", "WL");

            Join("P1", "D1");
            Join("D1", "T");
            Join("T", "D2");
            Join("D3", "T");
            Join("D2", "A1");
            Join("D3", "A2");
            Join("P1", "W1");
            Join("W1", "TW");
            Join("TW", "W2");
            Join("P2", "W2");
            Join("C1", "C2");
            Join("C2", "C3");
            Join("C3", "C1");
            return (nodes, edges);
        }

        /// <summary>The whole content as text: nodes by key, edges, counts and stale documents. Equal text means equal graphs.</summary>
        public static string Dump(IGraphView view)
        {
            var sb = new StringBuilder();
            foreach (var n in view.Scan(default, default).OrderBy(n => n.Key, StringComparer.Ordinal))
            {
                sb.Append(n.Key).Append(' ').Append(n.Kind).Append(' ').Append(n.Name).Append(' ').Append(n.Category).Append(' ')
                    .Append(n.Box.IsSet ? n.Box.MinX + "," + n.Box.MaxZ : "-").Append(' ')
                    .Append(JsonCodec.Serialize(new SortedDictionary<string, object?>(n.Props, StringComparer.Ordinal))).Append('\n');
                foreach (var direction in new[] { EdgeDirection.Out, EdgeDirection.In })
                {
                    foreach (var l in view.Links(n.Id, direction).Select(l => l.EdgeKind + " " + view.Get(l.Other).Key).OrderBy(x => x, StringComparer.Ordinal))
                        sb.Append("  ").Append(direction).Append(' ').Append(l).Append('\n');
                }

                sb.Append("  joined ").Append(string.Join(",", view.Joined(n.Id).Select(j => view.Get(j).Key).OrderBy(x => x, StringComparer.Ordinal))).Append('\n');
            }

            var c = view.Counts();
            foreach (var p in c.NodesByKind.Concat(c.EdgesByKind).OrderBy(p => p.Key, StringComparer.Ordinal)) sb.Append(p.Key).Append('=').Append(p.Value).Append('\n');
            return sb.ToString();
        }
    }

    /// <summary>The query layer and the tools, run over both storage engines: the answers must not depend on the engine.</summary>
    [TestFixture("memory")]
    [TestFixture("sqlite")]
    public class GraphToolboxTests
    {
        private readonly string _engine;
        private string _dir = "";
        private IGraphViewSource _source = null!;
        private IDisposable? _lease;
        private GraphToolbox _tools = null!;

        public GraphToolboxTests(string engine)
        {
            _engine = engine;
        }

        [OneTimeSetUp]
        public async Task Load()
        {
            var (nodes, edges) = GraphModel.Build();
            if (_engine == "memory")
            {
                var store = new GraphStore();
                using (await store.Lease.AcquireWriteAsync()) store.BulkLoad(nodes, edges);
                _lease = await store.Lease.AcquireReadAsync();
                _source = store;
            }
            else
            {
                _dir = Path.Combine(Path.GetTempPath(), "rvtgraph-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(_dir);
                var store = new SqliteGraphStore(Path.Combine(_dir, "g.db"));
                store.BulkLoad(nodes, edges);
                _source = store;
            }

            _tools = new GraphToolbox(_source);
        }

        [OneTimeTearDown]
        public void Unload()
        {
            _lease?.Dispose();
            (_source as IDisposable)?.Dispose();
            if (_dir.Length > 0) Directory.Delete(_dir, true);
        }

        private Dictionary<string, object?> Call(string tool, string args)
        {
            var text = _tools.Call(tool, args);
            Assert.That(Encoding.UTF8.GetByteCount(text), Is.LessThanOrEqualTo(GraphToolbox.MaxResultBytes));
            return (Dictionary<string, object?>)JsonCodec.Parse(text)!;
        }

        private Dictionary<string, object?> Ok(string tool, string args)
        {
            var answer = Call(tool, args);
            Assert.That(answer.ContainsKey("error"), Is.False, () => JsonCodec.Serialize(answer));
            return answer;
        }

        private string Refused(string tool, string args)
        {
            var answer = Call(tool, args);
            Assert.That(answer.ContainsKey("error"), Is.True, () => JsonCodec.Serialize(answer));
            return (string)((Dictionary<string, object?>)answer["error"]!)["code"]!;
        }

        private static string Json(object? value) => JsonCodec.Serialize(value);

        /// <summary>One column of the answer's table, joined with commas.</summary>
        private static string Column(Dictionary<string, object?> answer, string name)
        {
            var at = ((System.Collections.IEnumerable)answer["columns"]!).Cast<object?>().ToList().IndexOf(name);
            Assert.That(at, Is.GreaterThanOrEqualTo(0), "no column " + name);
            return string.Join(",", ((System.Collections.IEnumerable)answer["rows"]!).Cast<object?>()
                .Select(r => ((System.Collections.IEnumerable)r!).Cast<object?>().ElementAt(at)).Select(v => v is string s ? s : Json(v)));
        }

        private string Found(string args) => Column(Ok("find", args), "id");

        [Test]
        public void Document_IsKnownByItsTitle_AndAnUnknownOneIsRefused()
        {
            Assert.That(Json(Ok("overview", "{}")["documents"]), Is.EqualTo("[\"Model\"]"));
            Assert.That(Column(Ok("find", "{\"name\":\"Wall\",\"fields\":[\"document\"]}"), "document"), Is.EqualTo("Model"));
            Assert.That(Refused("find", "{\"document\":\"Other\"}"), Is.EqualTo("unknown-name"));
        }

        // ---- find --------------------------------------------------------------------------------------

        [TestCase("{\"category\":\"air terminals\"}", "A1,A2,A3")]
        [TestCase("{\"category\":\"*Duct*\"}", "D1,T,D2,D3")]
        [TestCase("{\"name\":\"Pump:*\"}", "P1,P2")]
        [TestCase("{\"name\":\"pump:b\"}", "P2")]
        [TestCase("{\"name\":\"*i*e\",\"level\":\"Level 1\",\"category\":\"Pipe*\"}", "W1,TW")]
        [TestCase("{\"document\":\"mod*\",\"category\":\"Mechanical Equipment\"}", "P1,P2")]
        [TestCase("{\"document\":\"m\",\"name\":\"Wall\"}", "WL")]
        [TestCase("{\"where\":{\"document\":\"Model\"},\"name\":\"Wall\"}", "WL")]
        [TestCase("{\"space\":\"Hall\"}", "P1,D1,A1,A2")]
        [TestCase("{\"space\":\"R2\"}", "A2")]
        [TestCase("{\"system\":\"Water\",\"level\":\"L2\"}", "P2,W2")]
        [TestCase("{\"system\":\"*\",\"category\":\"Mechanical Equipment\"}", "P1,P2")]
        [TestCase("{\"connected\":false,\"category\":\"Air Terminals\"}", "A3")]
        [TestCase("{\"connected\":true,\"category\":\"Air Terminals\"}", "A1,A2")]
        [TestCase("{\"ids\":[\"P2\",\"m|P1\",\"P2\"]}", "P1,P2")]
        [TestCase("{\"where\":{\"Flow\":{\"gt\":5}}}", "P2")]
        [TestCase("{\"where\":{\"Flow\":{\"ge\":5,\"lt\":7}}}", "P1")]
        [TestCase("{\"where\":{\"Mark\":10}}", "A2")]
        [TestCase("{\"where\":{\"Mark\":\"x\\\"y\"}}", "A3")]
        [TestCase("{\"where\":{\"Mark\":{\"exists\":true}}}", "A2,A3")]
        [TestCase("{\"where\":{\"Mark\":null},\"category\":\"Air Terminals\"}", "A1")]
        [TestCase("{\"where\":{\"connections\":{\"ge\":3}}}", "T")]
        [TestCase("{\"kind\":\"space\",\"where\":{\"Area_m2\":{\"lt\":25}}}", "R1,R3")]
        [TestCase("{\"kind\":\"space\",\"related\":[{\"edge\":\"in-space\",\"direction\":\"in\",\"none\":true,\"to\":{\"category\":\"Ducts\"}}]}", "R2,R3")]
        [TestCase("{\"category\":\"Walls\",\"related\":{\"edge\":\"hosted-on\",\"direction\":\"in\",\"to\":{\"name\":\"*Double\"}}}", "WL")]
        [TestCase("{\"category\":\"Air Terminals\",\"related\":[{\"edge\":\"in-system\",\"to\":{\"related\":[{\"edge\":\"in-system\",\"direction\":\"in\",\"to\":{\"name\":\"Pump:A\"}}]}}]}", "A1,A2")]
        [TestCase("{\"category\":\"Mechanical Equipment\",\"order_by\":\"Flow\",\"desc\":true}", "P2,P1")]
        [TestCase("{\"category\":\"Mechanical Equipment\",\"order_by\":\"max_x\"}", "P1,P2")]
        [TestCase("{\"order_by\":\"Flow\",\"limit\":3}", "P1,P2,D1")]
        [TestCase("{\"category\":\"Air Terminals\",\"limit\":1,\"offset\":1}", "A2")]
        public void Find(string args, string expected) => Assert.That(Found(args), Is.EqualTo(expected));

        [Test]
        public void Find_SaysHowManyThereAre_AndThatRowsAreLeftOut()
        {
            var a = Ok("find", "{\"category\":\"Air Terminals\",\"limit\":2,\"fields\":[\"system\",\"max_x\",\"Mark\"]}");
            Assert.That(a["total"], Is.EqualTo(3));
            Assert.That(a.ContainsKey("more"), Is.True);
            Assert.That(Json(a["rows"]), Is.EqualTo("[[\"A1\",\"Diffuser\",\"Air Terminals\",\"Level 1\",\"Hall\",\"Supply 1\",11,null],[\"A2\",\"Diffuser\",\"Air Terminals\",\"Level 1\",\"Hall\",\"Supply 1\",13,\"10\"]]"));
        }

        [TestCase("{\"where\":{\"Airflow\":{\"gt\":1}}}")]
        [TestCase("{\"fields\":[\"Airflow\"]}")]
        [TestCase("{\"measures\":[\"sum:Airflow\"]}")]
        public void Find_SaysWhenNoNodeHasTheProperty(string args)
        {
            Assert.That(Ok("find", args)["note"], Does.Contain("'Airflow'"));
        }

        [Test]
        public void Find_GroupsKeepSpacesWithTheSameNameApart()
        {
            var a = Ok("find", "{\"category\":\"Air Terminals\",\"group_by\":\"space\"}");
            Assert.That(a["total"], Is.EqualTo(3));
            Assert.That(Json(a["rows"]), Is.EqualTo("[[\"Hall\",\"R1\",1],[\"Hall\",\"R2\",1],[\"Office\",\"R3\",1]]"));
        }

        [Test]
        public void Find_AMemberOfTwoSystemsCountsInBothGroups_AndOnceInTheTotal()
        {
            var a = Ok("find", "{\"category\":\"Mechanical Equipment\",\"group_by\":[\"system\"]}");
            Assert.That(a["total"], Is.EqualTo(2));
            Assert.That(Json(a["rows"]), Is.EqualTo("[[\"Water\",\"SW\",2],[\"Supply 1\",\"S1\",1]]"));
        }

        [Test]
        public void Find_Measures()
        {
            var a = Ok("find", "{\"kind\":\"space\",\"group_by\":[\"level\"],\"measures\":[\"sum:Area_m2\",\"avg:Area_m2\",\"min:Area_m2\",\"max:Area_m2\"],\"order_by\":\"sum:Area_m2\"}");
            Assert.That(Json(a["rows"]), Is.EqualTo("[[\"Level 2\",\"L2\",1,10,10,10,10],[\"Level 1\",\"L1\",2,50.5,25.25,20.5,30]]"));
            Assert.That(Json(Ok("find", "{\"category\":\"Ducts\",\"measures\":[\"count\"]}")["rows"]), Is.EqualTo("[[3]]"));
            var none = Ok("find", "{\"category\":\"Ducts\",\"name\":\"no such duct\",\"measures\":[\"sum:Flow\"]}");
            Assert.That(Json(none["rows"]), Is.EqualTo("[[0,null]]"));
        }

        [TestCase("{\"category\":\"Roofs\"}")]
        [TestCase("{\"category\":\"OST_DuctCurves\"}")]
        [TestCase("{\"kind\":\"space\",\"category\":\"Ducts\"}")]
        [TestCase("{\"kind\":\"space\",\"related\":[{\"edge\":\"in-space\",\"direction\":\"in\",\"to\":{\"category\":\"Roofs\"}}]}")]
        public void Find_RefusesACategoryTheModelDoesNotHave(string args)
        {
            Assert.That(Refused("find", args), Is.EqualTo("unknown-name"));
        }

        // ---- connectivity ------------------------------------------------------------------------------

        [Test]
        public void Trace_ReachesTheWholeNetwork_InHopOrder()
        {
            var a = Ok("trace", "{\"start\":\"P1\"}");
            Assert.That(a["reached"], Is.EqualTo(10));
            Assert.That(Column(a, "id"), Is.EqualTo("D1,W1,T,TW,D2,D3,W2,A1,A2,P2"));
            Assert.That(Column(a, "hops"), Is.EqualTo("1,1,2,2,3,3,3,4,4,4"));
        }

        [TestCase("{\"start\":\"P1\",\"within\":{\"system\":\"Water\"}}", "W1,TW,W2,P2")]
        [TestCase("{\"start\":\"A1\",\"stop_at\":{\"category\":\"Mechanical Equipment\"},\"match\":{\"category\":\"Mechanical Equipment\"}}", "P1")]
        [TestCase("{\"start\":\"P1\",\"without\":[\"T\",\"TW\"]}", "D1,W1")]
        [TestCase("{\"start\":\"P1\",\"max_hops\":1}", "D1,W1")]
        [TestCase("{\"start\":\"P1\",\"max_hops\":0}", "")]
        [TestCase("{\"start\":\"C1\"}", "C2,C3")]
        [TestCase("{\"start\":\"A3\"}", "")]
        [TestCase("{\"start\":\"P1\",\"farthest_first\":true,\"limit\":1}", "P2")]
        public void Trace(string args, string expected) => Assert.That(Column(Ok("trace", args), "id"), Is.EqualTo(expected));

        [Test]
        public void Trace_MatchSelectsWithoutStoppingTheWalk_AndGroups()
        {
            var a = Ok("trace", "{\"start\":\"P1\",\"match\":{\"category\":\"Air Terminals\"},\"group_by\":[\"space\"]}");
            Assert.That(a["reached"], Is.EqualTo(10));
            Assert.That(a["matched"], Is.EqualTo(2));
            Assert.That(Json(a["rows"]), Is.EqualTo("[[\"Hall\",\"R1\",1],[\"Hall\",\"R2\",1]]"));
        }

        [TestCase("{\"source\":\"P1\",\"removed\":[\"T\"]}", "D2,D3,A1,A2")]
        [TestCase("{\"source\":\"P1\",\"removed\":[\"D3\"],\"match\":{\"category\":\"Air Terminals\"}}", "A2")]
        [TestCase("{\"source\":\"C1\",\"removed\":[\"C2\"]}", "")]
        public void Impact(string args, string expected) => Assert.That(Column(Ok("impact", args), "id"), Is.EqualTo(expected));

        [Test]
        public void Path_CountsWhatLiesBetween()
        {
            var a = Ok("path", "{\"from\":\"A1\",\"to\":\"P2\"}");
            Assert.That(Column(a, "id"), Is.EqualTo("A1,D2,T,D1,P1,W1,TW,W2,P2"));
            Assert.That(a["elements_between"], Is.EqualTo(7));
            Assert.That(Ok("path", "{\"from\":\"A1\",\"to\":\"A3\"}")["connected"], Is.EqualTo(false));
            Assert.That(Ok("path", "{\"from\":\"A1\",\"to\":\"P2\",\"without\":[\"P1\"]}")["connected"], Is.EqualTo(false));
            Assert.That(Ok("path", "{\"from\":\"D1\",\"to\":\"T\"}")["elements_between"], Is.EqualTo(0));
        }

        // ---- relate ------------------------------------------------------------------------------------

        [Test]
        public void Relate_SharedNodes_Route_AndChain()
        {
            var a = Ok("relate", "{\"a\":\"A1\",\"b\":\"A2\"}");
            Assert.That(Json(a["shared"]), Is.EqualTo("[[\"in-model\",\"$document\",\"Model\"],[\"on-level\",\"L1\",\"Level 1\"],[\"in-system\",\"S1\",\"Supply 1\"]]"));
            Assert.That(((Dictionary<string, object?>)a["connected_route"]!)["elements_between"], Is.EqualTo(3));
            Assert.That(Json(a["chain"]), Is.EqualTo("[[null,\"A1\",\"element\",\"Diffuser\"],[\"in-system\",\"S1\",\"system\",\"Supply 1\"],[\"in-system (reversed)\",\"A2\",\"element\",\"Diffuser\"]]"));
        }

        [Test]
        public void Relate_ThroughOnlyTheEdgesAskedFor()
        {
            var doors = Ok("relate", "{\"a\":\"DR1\",\"b\":\"DR2\",\"via\":[\"hosted-on\"]}");
            Assert.That(doors["connected"], Is.EqualTo(false));
            Assert.That(Json(doors["chain"]), Does.Contain("\"WL\""));
            var far = Ok("relate", "{\"a\":\"A1\",\"b\":\"DR1\"}");
            Assert.That(far["chain"], Is.Null);
            Assert.That(far.ContainsKey("note"), Is.True);
            var joints = Ok("relate", "{\"a\":\"D1\",\"b\":\"T\",\"via\":[\"hosted-on\"]}");
            Assert.That(Json(joints["chain"]), Is.EqualTo("[[null,\"D1\",\"element\",\"Duct\"],[\"connected\",\"T\",\"element\",\"Tee\"]]"));
        }

        // ---- near, get, overview -----------------------------------------------------------------------

        [Test]
        public void Near_NearestFirst_AndNearestOnly()
        {
            var a = Ok("near", "{\"a\":{\"category\":\"Air Terminals\"},\"b\":{\"category\":\"Ducts\"},\"max_distance\":3}");
            Assert.That(Json(a["rows"]), Is.EqualTo("[[1,\"A1\",\"Diffuser\",\"D3\",\"Duct\"],[3,\"A1\",\"Diffuser\",\"D2\",\"Duct\"],[3,\"A2\",\"Diffuser\",\"D3\",\"Duct\"]]"));
            Assert.That(a["total_pairs"], Is.EqualTo(3));
            var nearest = Ok("near", "{\"a\":{\"category\":\"Air Terminals\"},\"b\":{\"category\":\"Ducts\"},\"max_distance\":100,\"nearest_only\":true}");
            Assert.That(Column(nearest, "a") + ":" + Column(nearest, "b"), Is.EqualTo("A1,A2,A3:D3,D3,D3"));
            Assert.That(Column(Ok("near", "{\"a\":{\"ids\":[\"WL\"]},\"b\":{\"category\":\"Doors\"},\"max_distance\":0}"), "b"), Is.EqualTo("DR1,DR2"));
        }

        [Test]
        public void Near_TheSpatialIndexGivesTheSameAnswerAsComparingAll()
        {
            using (var view = _source.OpenView())
            {
                foreach (var row in view.Scan(default, default).Where(r => r.Box.IsSet))
                {
                    var box = row.Box;
                    var expected = view.Scan(default, default).Where(r => r.Box.Intersects(box)).Select(r => r.Id);
                    Assert.That(view.BoxCandidates(box), Is.SupersetOf(expected), row.Key);
                }
            }
        }

        [Test]
        public void Get_Everything_AndAnUnknownIdDoesNotSpoilTheOthers()
        {
            var a = Ok("get", "{\"ids\":[\"P1\",\"nope\",\"WL\",\"R1\"]}");
            var nodes = ((System.Collections.IEnumerable)a["nodes"]!).Cast<Dictionary<string, object?>>().ToList();
            Assert.That(Json(nodes[0]["system"]), Is.EqualTo("[\"Supply 1\",\"Water\"]"));
            Assert.That(Json(nodes[0]["connected"]), Is.EqualTo("[[\"D1\",\"Ducts\",\"Duct\"],[\"W1\",\"Pipes\",\"Pipe\"]]"));
            Assert.That(Json(nodes[0]["properties"]), Is.EqualTo("{\"Flow\":5}"));
            Assert.That(nodes[1].ContainsKey("error"), Is.True);
            Assert.That(Json(nodes[2]["hosts"]), Does.Contain("DR1").And.Contain("DR2"));
            Assert.That(nodes[3]["incoming_in-space"], Is.EqualTo(3));
        }

        [Test]
        public void Overview()
        {
            var a = Ok("overview", "{}");
            Assert.That(Json(a["levels"]), Is.EqualTo("[\"Level 1\",\"Level 2\"]"));
            Assert.That(((Dictionary<string, object?>)a["elements_by_category"]!)["Pipes"], Is.EqualTo(5));
            Assert.That(Json(a["element_properties"]), Is.EqualTo("[\"Flow\",\"Mark\"]"));
            Assert.That(a["guide"], Is.EqualTo(GraphToolbox.Guide + "\n" + GraphToolbox.SqlGuide));
            Assert.That(a.ContainsKey("more"), Is.False);
        }

        // ---- refusals ----------------------------------------------------------------------------------

        [TestCase("find", "{\"level\":\"Level 9\"}", "unknown-name")]
        [TestCase("find", "{\"catgory\":\"Ducts\"}", "bad-args")]
        [TestCase("find", "{\"where\":{\"Flow\":{\"above\":1}}}", "bad-args")]
        [TestCase("find", "{\"limit\":0}", "bad-limit")]
        [TestCase("find", "{\"limit\":501}", "bad-limit")]
        [TestCase("find", "{\"limit\":\"ten\"}", "bad-args")]
        [TestCase("find", "{\"kind\":\"wall\"}", "bad-filter")]
        [TestCase("find", "{\"where\":{\"level\":\"Level 1\"}}", "bad-field")]
        [TestCase("find", "{\"measures\":[\"median:Flow\"]}", "bad-args")]
        [TestCase("find", "{\"group_by\":[\"level\"],\"order_by\":\"sum:Flow\"}", "bad-args")]
        [TestCase("find", "{\"related\":[{\"edge\":\"inside\"}]}", "invalid-edge")]
        [TestCase("find", "[]", "bad-args")]
        [TestCase("find", "{", "bad-args")]
        [TestCase("trace", "{}", "bad-args")]
        [TestCase("trace", "{\"start\":\"nope\"}", "unknown-key")]
        [TestCase("trace", "{\"start\":\"P1\",\"without\":[\"P1\"]}", "bad-filter")]
        [TestCase("impact", "{\"source\":\"P1\"}", "bad-filter")]
        [TestCase("relate", "{\"a\":\"P1\",\"b\":\"P2\",\"max_hops\":13}", "bad-limit")]
        [TestCase("near", "{\"a\":{},\"b\":{},\"max_distance\":-1}", "bad-filter")]
        [TestCase("drop", "{}", "bad-args")]
        public void Refusals(string tool, string args, string code) => Assert.That(Refused(tool, args), Is.EqualTo(code));

        [Test]
        public void Filter_NestingAndConditionLimits()
        {
            string Nest(int depth) => depth == 0 ? "{}" : "{\"related\":[{\"edge\":\"in-space\",\"to\":" + Nest(depth - 1) + "}]}";
            Ok("find", Nest(GraphQueries.MaxFilterDepth - 1));
            Assert.That(Refused("find", Nest(GraphQueries.MaxFilterDepth)), Is.EqualTo("bad-filter"));
            string Many(int n) => "{\"where\":{" + string.Join(",", Enumerable.Range(0, n).Select(i => "\"p" + i + "\":null")) + "}}";
            Ok("find", Many(GraphQueries.MaxFilterConditions));
            Assert.That(Refused("find", Many(GraphQueries.MaxFilterConditions + 1)), Is.EqualTo("bad-filter"));
        }

        [Test]
        public void TooMuchWork_IsRefused_NotCutShort()
        {
            using (var view = _source.OpenView())
            {
                Assert.That(new GraphQueries(view, 200, default).Reach(new GraphReachRequest { Start = "P1" }).Reached, Is.EqualTo(10));
                var ex = Assert.Throws<GraphStoreException>(() => new GraphQueries(view, 20, default).Reach(new GraphReachRequest { Start = "P1" }))!;
                Assert.That(ex.Code, Is.EqualTo("too-much-work"));
            }
        }

        [Test]
        public void Cancellation()
        {
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                Assert.Throws<OperationCanceledException>(() => _tools.Call("overview", "{}", cts.Token));
            }
        }

        [Test]
        public void ResultStaysUnder16Kb_AndSaysSo()
        {
            // 23 fields of the same long name per row.
            var fields = string.Join(",", Enumerable.Repeat("\"name\",\"uid\",\"category\"", 60));
            var a = Ok("find", "{\"fields\":[" + fields + "]}");
            Assert.That(a["more"], Does.Contain("16 KB"));
            Assert.That(Convert.ToInt32(a["shown"]), Is.GreaterThan(0));
        }

        [TestCase("abc", "abc", true)]
        [TestCase("ABC", "abc", true)]
        [TestCase("abcd", "abc", false)]
        [TestCase("abcabc", "*abc", true)]
        [TestCase("abab", "ab*ab", true)]
        [TestCase("aba", "ab*ba", false)]
        [TestCase("a-b-c", "a*b*c", true)]
        [TestCase("a-c-b", "a*b*c", false)]
        [TestCase("", "*", true)]
        public void Like(string text, string pattern, bool expected) => Assert.That(GraphQueries.Like(text, pattern), Is.EqualTo(expected));
    }

    /// <summary>What only the SQLite store does: the file, the writes, and SQL written by an agent.</summary>
    [TestFixture]
    public class SqliteGraphStoreTests
    {
        private string _dir = "";
        private SqliteGraphStore _store = null!;

        private string File1 => Path.Combine(_dir, "g.db");

        [SetUp]
        public void Open()
        {
            _dir = Path.Combine(Path.GetTempPath(), "rvtgraph-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _store = new SqliteGraphStore(File1);
            var (nodes, edges) = GraphModel.Build();
            _store.BulkLoad(nodes, edges);
        }

        [TearDown]
        public void Close()
        {
            _store.Dispose();
            Directory.Delete(_dir, true);
        }

        private string Dump()
        {
            using (var view = _store.OpenView()) return GraphModel.Dump(view);
        }

        private static string Code(Action act) => Assert.Throws<GraphStoreException>(act)!.Code;

        private string First(string sql) => Convert.ToString(GraphSql.Query(_store, sql).Rows[0][0], System.Globalization.CultureInfo.InvariantCulture)!;

        // ---- writes ------------------------------------------------------------------------------------

        [Test]
        public async Task SameContentAsTheMemoryStore_AfterLoadAndAfterRandomDeltas()
        {
            var memory = new GraphStore();
            var (nodes, edges) = GraphModel.Build();
            using (await memory.Lease.AcquireWriteAsync())
            {
                memory.BulkLoad(nodes, edges);
                Compare("load");
                for (var seed = 0; seed < 60; seed++)
                {
                    var random = new Random(seed);
                    var records = Enumerable.Range(0, 6).Select(_ => RandomRecord(random)).ToList();
                    string? a = null, b = null;
                    try
                    {
                        memory.ApplyDelta(records);
                    }
                    catch (GraphStoreException ex)
                    {
                        a = ex.Code;
                    }

                    try
                    {
                        _store.ApplyDelta(records);
                    }
                    catch (GraphStoreException ex)
                    {
                        b = ex.Code;
                    }

                    Assert.That(b, Is.EqualTo(a), "seed " + seed);
                    Compare("seed " + seed);
                }
            }

            void Compare(string when)
            {
                using (var view = memory.OpenView()) Assert.That(Dump(), Is.EqualTo(GraphModel.Dump(view)), when);
                Assert.That(_store.StaleDocuments(), Is.EqualTo(memory.StaleDocuments()), when);
                Assert.That(_store.Generation, Is.EqualTo(memory.Generation), when);
            }
        }

        private static readonly string[] Uids = { "P1", "D1", "T", "D2", "A1", "X1", "X2", "T#1", "T#2", "X1#1", "X1#2", GraphKeys.DocumentUid };

        private static GraphDeltaRecord RandomRecord(Random r)
        {
            string Any() => Uids[r.Next(Uids.Length)];
            string Owner() => Uids[r.Next(7)];
            switch (r.Next(10))
            {
                case 0: return GraphDeltaRecord.DeleteNode(GraphModel.Key(Owner()));
                case 1: return GraphDeltaRecord.ReplaceDocument(GraphModel.Doc);
                case 2:
                    var owner = Owner();
                    return GraphDeltaRecord.PruneChildren(GraphModel.Key(owner), r.Next(2) == 0 ? new string[0] : new[] { GraphModel.Key(owner + "#1") });
                case 3:
                case 4:
                case 5:
                    var from = Any();
                    var kinds = new[] { GraphEdgeKinds.HasConnector, GraphEdgeKinds.ConnectsTo, GraphEdgeKinds.HostedOn };
                    return GraphDeltaRecord.ReplaceOutEdges(GraphModel.Key(from), Enumerable.Range(0, r.Next(4))
                        .Select(_ => new GraphEdge(kinds[r.Next(3)], GraphModel.Key(from), GraphModel.Key(Any()))).ToList());
                default:
                    var uid = Any();
                    var x = r.Next(50);
                    return GraphDeltaRecord.UpsertNode(new GraphNode
                    {
                        Key = GraphModel.Key(uid), Document = GraphModel.Doc, Uid = uid, Name = "n" + x, Category = x % 2 == 0 ? "Ducts" : null,
                        Kind = uid == GraphKeys.DocumentUid ? GraphNodeKinds.Document : uid.Contains('#') ? GraphNodeKinds.Connector : GraphNodeKinds.Element,
                        Bbox = x % 3 == 0 ? null : new GraphBbox(x, 0, 0, x + 1, 1, 1), Props = new Dictionary<string, object?> { ["v"] = x },
                    });
            }
        }

        [Test]
        public void ARefusedOrCancelledWriteChangesNothing()
        {
            var before = Dump();
            var generation = _store.Generation;
            var delete = GraphDeltaRecord.DeleteNode(GraphModel.Key("P1"));
            var dangling = GraphDeltaRecord.ReplaceOutEdges(GraphModel.Key("D1"), new[] { new GraphEdge(GraphEdgeKinds.HostedOn, GraphModel.Key("D1"), GraphModel.Key("P1")) });
            Assert.That(Code(() => _store.ApplyDelta(new[] { delete, dangling })), Is.EqualTo("dangling-edge"));
            var (nodes, edges) = GraphModel.Build();
            Assert.That(Code(() => _store.BulkLoad(nodes.Concat(nodes), edges)), Is.EqualTo("duplicate-key"));
            Assert.That(Code(() => _store.BulkLoad(nodes.Take(3), edges)), Is.EqualTo("dangling-edge"));
            using (var cts = new CancellationTokenSource())
            {
                IEnumerable<GraphDeltaRecord> ThenCancel()
                {
                    yield return delete;
                    cts.Cancel();
                }

                Assert.Throws<OperationCanceledException>(() => _store.ApplyDelta(ThenCancel(), cts.Token));
            }

            Assert.That(Dump(), Is.EqualTo(before));
            Assert.That(_store.Generation, Is.EqualTo(generation));
        }

        [Test]
        public void SurvivesReopening()
        {
            var before = Dump();
            var generation = _store.Generation;
            _store.Dispose();
            _store = new SqliteGraphStore(File1);
            Assert.That(Dump(), Is.EqualTo(before));
            Assert.That(_store.Generation, Is.EqualTo(generation));
        }

        [Test]
        public void AViewKeepsSeeingTheGraphItOpened()
        {
            using (var view = _store.OpenView())
            {
                Assert.That(view.Find(GraphModel.Key("P1")), Is.Not.Null);
                _store.Clear();
                Assert.That(view.Counts().NodesByKind[GraphNodeKinds.Element], Is.EqualTo(18));
            }

            using (var view = _store.OpenView()) Assert.That(view.Counts().NodesByKind[GraphNodeKinds.Element], Is.EqualTo(0));
        }

        [Test]
        public void OtherTablesInTheFileSurviveARebuild()
        {
            // Room for what is not read from Revit (visited context, codes and standards): a rebuild replaces only the model's tables.
            using (var c = _store.Connect(Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite))
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "create table clause(id text primary key, body text); insert into clause values('x', 'y')";
                cmd.ExecuteNonQuery();
            }

            var (nodes, edges) = GraphModel.Build();
            _store.BulkLoad(nodes, edges);
            Assert.That(First("select body from clause"), Is.EqualTo("y"));
        }

        [Test]
        public void RefusesAFileThatIsNotAGraph()
        {
            var text = Path.Combine(_dir, "text.db");
            System.IO.File.WriteAllText(text, new string('x', 5000));
            Assert.That(Code(() => new SqliteGraphStore(text)), Is.EqualTo("bad-store"));
            var other = Path.Combine(_dir, "other.db");
            using (var c = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + other + ";Pooling=false"))
            {
                c.Open();
                using (var cmd = c.CreateCommand())
                {
                    cmd.CommandText = "create table t(a)";
                    cmd.ExecuteNonQuery();
                }
            }

            Assert.That(Code(() => new SqliteGraphStore(other)), Is.EqualTo("bad-store"));
        }

        // ---- SQL ---------------------------------------------------------------------------------------

        [Test]
        public void Sql_TheViewsAndTheDocumentedPatterns()
        {
            Assert.That(First("select count(*) from element"), Is.EqualTo("18"));
            Assert.That(First("select level || '/' || space || '/' || space_uid from element where uid = 'A2'"), Is.EqualTo("Level 1/Hall/R2"));
            Assert.That(First("select group_concat(uid, ',' order by uid) from element where host_uid = 'WL';"), Is.EqualTo("DR1,DR2"));
            Assert.That(First("select sum(props ->> 'Area_m2') from node where kind = 'space'"), Is.EqualTo("60.5"));
            Assert.That(First(@"with recursive r(id) as (select node_id from node where uid = 'A1' union select to_node from r join connection on from_node = r.id)
                select count(*) from r"), Is.EqualTo("11"));
            Assert.That(First("select count(*) from box b join node n using(node_id) where n.kind = 'element' and b.min_x < 5"), Is.EqualTo("3"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Sql_AConnectionIsListedOnceEachWay_HoweverItIsStored(bool bothWays)
        {
            GraphNode Node(string uid, string kind) => new GraphNode { Key = "m|" + uid, Kind = kind, Document = "m", Uid = uid, Name = uid, Props = new Dictionary<string, object?>() };
            var edges = new List<GraphEdge>
            {
                new GraphEdge(GraphEdgeKinds.HasConnector, "m|A", "m|A#1"), new GraphEdge(GraphEdgeKinds.HasConnector, "m|B", "m|B#1"),
                new GraphEdge(GraphEdgeKinds.ConnectsTo, "m|A#1", "m|B#1"),
            };
            if (bothWays) edges.Add(new GraphEdge(GraphEdgeKinds.ConnectsTo, "m|B#1", "m|A#1"));
            using (var store = new SqliteGraphStore(Path.Combine(_dir, "ways" + bothWays + ".db")))
            {
                store.BulkLoad(new[] { Node("A", GraphNodeKinds.Element), Node("B", GraphNodeKinds.Element), Node("A#1", GraphNodeKinds.Connector), Node("B#1", GraphNodeKinds.Connector) }, edges);
                var rows = GraphSql.Query(store, "select f.uid || t.uid from connection join node f on f.node_id = from_node join node t on t.node_id = to_node order by 1").Rows;
                Assert.That(rows.Select(r => r[0]), Is.EqualTo(new[] { "AB", "BA" }));
            }
        }

        [TestCase("delete from node")]
        [TestCase("insert into node(uid) values('x')")]
        [TestCase("with x as (select 1) update node set name = ''")]
        [TestCase("drop table node")]
        [TestCase("create temp table t(a)")]
        [TestCase("attach database 'other.db' as o")]
        [TestCase("vacuum into 'copy.db'")]
        [TestCase("pragma query_only = off")]
        [TestCase("begin")]
        [TestCase("select load_extension('x')")]
        [TestCase("select 1; select 2")]
        [TestCase("select 1; drop table node")]
        [TestCase("explain")]
        [TestCase("select nope from node")]
        [TestCase("select * from pragma_database_list")]
        [TestCase(";")]
        [TestCase("-- nothing")]
        [TestCase(" ")]
        public void Sql_RefusesEverythingButOneSelect(string sql)
        {
            var before = Dump();
            Assert.That(Code(() => GraphSql.Query(_store, sql)), Is.EqualTo("bad-query"));
            Assert.That(Dump(), Is.EqualTo(before));
            Assert.That(Directory.GetFiles(_dir).Select(Path.GetFileName).Where(f => !f!.StartsWith("g.db")), Is.Empty);
        }

        [Test]
        public void Overview_OfALargeModel_KeepsTheWholeGuide_AndSaysWhatItLeftOut()
        {
            var nodes = new List<GraphNode>();
            foreach (var kind in new[] { GraphNodeKinds.Element, GraphNodeKinds.Space, GraphNodeKinds.ElementType, GraphNodeKinds.System })
            {
                for (var i = 0; i < 300; i++)
                {
                    var uid = kind + i;
                    nodes.Add(new GraphNode
                    {
                        Key = GraphModel.Key(uid), Kind = kind, Document = GraphModel.Doc, Uid = uid, Name = "A rather long name of a node, " + uid, Category = "Category " + i,
                        Props = new Dictionary<string, object?> { ["A property with a rather long name, number " + i] = 1L, ["Common"] = 1L },
                    });
                }
            }

            _store.BulkLoad(nodes, new List<GraphEdge>());
            var text = new GraphToolbox(_store).Call("overview", null);
            Assert.That(System.Text.Encoding.UTF8.GetByteCount(text), Is.LessThan(GraphToolbox.MaxResultBytes));
            var answer = (Dictionary<string, object?>)JsonCodec.Parse(text)!;
            Assert.That(answer["guide"], Is.EqualTo(GraphToolbox.Guide + "\n" + GraphToolbox.SqlGuide));
            Assert.That((string)answer["more"]!, Does.StartWith("lists stop after "));
            Assert.That(((List<object?>)answer["element_properties"]!)[0], Is.EqualTo("Common"));
        }

        [TestCase("select 1 as a;  ")]
        [TestCase("select 1 as a; -- done")]
        [TestCase("/* one */ select 1 as a")]
        public void Sql_ATrailingSemicolonOrCommentIsFine(string sql)
        {
            var r = GraphSql.Query(_store, sql);
            Assert.That(r.Columns, Is.EqualTo(new[] { "a" }));
            Assert.That(r.Rows.Single().Single(), Is.EqualTo(1L));
        }

        [Test]
        public void Sql_RowLimit_TimeLimit_AndCancellation()
        {
            const string endless = "with recursive r(n) as (select 1 union all select n + 1 from r) select count(*) from r";
            var some = GraphSql.Query(_store, "select uid from node", 3);
            Assert.That((some.Rows.Count, some.More), Is.EqualTo((3, true)));
            Assert.That(GraphSql.Query(_store, "select uid from element where uid = 'P1'", 1).More, Is.False);
            var ex = Assert.Throws<GraphStoreException>(() => GraphSql.Query(_store, endless, 10, TimeSpan.FromMilliseconds(100), default))!;
            Assert.That(ex.Code, Is.EqualTo("too-much-work"));
            using (var cts = new CancellationTokenSource(100))
                Assert.Throws<OperationCanceledException>(() => GraphSql.Query(_store, endless, 10, TimeSpan.FromSeconds(30), cts.Token));
        }

        [Test]
        public void Sql_ThroughTheTool()
        {
            var tools = new GraphToolbox(_store);
            Assert.That(tools.Call("sql", "{\"query\":\"select uid, name from node where uid = 'P1'\"}"), Is.EqualTo("{\"columns\":[\"uid\",\"name\"],\"rows\":[[\"P1\",\"Pump:A\"]]}"));
            Assert.That(tools.Call("sql", "{\"query\":\"delete from node\"}"), Does.Contain("bad-query"));
            Assert.That(new GraphToolbox(new GraphStore()).Tools, Does.Not.Contain("sql"));
        }
    }
}
