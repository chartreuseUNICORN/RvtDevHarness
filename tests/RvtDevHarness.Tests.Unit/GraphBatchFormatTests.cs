using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using RvtDevHarness.Core.Graph;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The model-graph batch layout (WP-KG.1), driven Revit-free: GraphBatchFormat.cs is link-compiled into
    /// this project. What these tests pin down: the closed kind lists and key rules, the exact wire line (field
    /// order is part of the contract), the encoder caps, and that every malformed or hostile input is refused
    /// with GraphFormatException and nothing else.
    /// </summary>
    [TestFixture]
    public class GraphBatchFormatTests
    {
        private static readonly string[] NodeKinds =
        {
            "document", "link-instance", "level", "space", "system", "element-type", "element", "connector",
        };

        private static readonly string[] EdgeKinds =
        {
            "in-model", "instance-of", "on-level", "hosted-on", "in-space", "in-system", "has-connector",
            "connects-to", "links-to",
        };

        private static GraphNode MakeNode(string kind, string doc = "d1", string? uid = null)
        {
            if (uid is null)
            {
                uid = kind == "document" ? GraphKeys.DocumentUid : kind == "connector" ? "u#3" : "u1";
            }
            return new GraphNode
            {
                Key = doc + "|" + uid,
                Kind = kind,
                Document = doc,
                Uid = uid,
                Name = "Name of " + kind,
            };
        }

        private static string NodeJson(string extra = "", string key = "d1|u1", string uid = "u1", string kind = "element")
        {
            return "{\"key\":\"" + key + "\",\"kind\":\"" + kind + "\",\"document\":\"d1\",\"uid\":\"" + uid
                   + "\",\"name\":\"n\"" + extra + "}";
        }

        private static void AssertNodesEqual(GraphNode expected, GraphNode actual)
        {
            Assert.That(actual.Key, Is.EqualTo(expected.Key));
            Assert.That(actual.Kind, Is.EqualTo(expected.Kind));
            Assert.That(actual.Document, Is.EqualTo(expected.Document));
            Assert.That(actual.Uid, Is.EqualTo(expected.Uid));
            Assert.That(actual.Name, Is.EqualTo(expected.Name));
            Assert.That(actual.Category, Is.EqualTo(expected.Category));
            Assert.That(actual.IfcClass, Is.EqualTo(expected.IfcClass));
            if (expected.Bbox is null)
            {
                Assert.That(actual.Bbox, Is.Null);
            }
            else
            {
                Assert.That(actual.Bbox, Is.Not.Null);
                Assert.That(actual.Bbox!.MinX, Is.EqualTo(expected.Bbox.MinX));
                Assert.That(actual.Bbox.MinY, Is.EqualTo(expected.Bbox.MinY));
                Assert.That(actual.Bbox.MinZ, Is.EqualTo(expected.Bbox.MinZ));
                Assert.That(actual.Bbox.MaxX, Is.EqualTo(expected.Bbox.MaxX));
                Assert.That(actual.Bbox.MaxY, Is.EqualTo(expected.Bbox.MaxY));
                Assert.That(actual.Bbox.MaxZ, Is.EqualTo(expected.Bbox.MaxZ));
            }
            if (expected.Transform is null)
            {
                Assert.That(actual.Transform, Is.Null);
            }
            else
            {
                Assert.That(actual.Transform, Is.EqualTo(expected.Transform));
            }
            Assert.That(actual.Props.Count, Is.EqualTo(expected.Props.Count));
            foreach (var kv in expected.Props)
            {
                Assert.That(actual.Props.ContainsKey(kv.Key), Is.True, kv.Key);
                Assert.That(actual.Props[kv.Key], Is.EqualTo(kv.Value), kv.Key);
            }
        }

        private static string ManifestJson(
            string formatVersion = "1",
            string generation = "5",
            string created = "\"2026-12-17T01:02:03Z\"",
            string nodeCounts = "{}",
            string edgeCounts = "{}",
            string extra = "")
        {
            return "{\"formatVersion\":" + formatVersion + ",\"generation\":" + generation + ",\"createdUtc\":" + created
                   + ",\"documents\":[{\"key\":\"d1\",\"title\":\"T\",\"isLink\":false}],\"nodeCounts\":" + nodeCounts
                   + ",\"edgeCounts\":" + edgeCounts + extra + "}";
        }

        // 1
        [Test]
        public void Kinds_AreExactStrings()
        {
            Assert.That(GraphNodeKinds.All, Is.EqualTo(NodeKinds));
            Assert.That(GraphEdgeKinds.All, Is.EqualTo(EdgeKinds));
            Assert.That(GraphNodeKinds.Document, Is.EqualTo("document"));
            Assert.That(GraphNodeKinds.LinkInstance, Is.EqualTo("link-instance"));
            Assert.That(GraphNodeKinds.ElementType, Is.EqualTo("element-type"));
            Assert.That(GraphEdgeKinds.InModel, Is.EqualTo("in-model"));
            Assert.That(GraphEdgeKinds.LinksTo, Is.EqualTo("links-to"));
            Assert.That(GraphNodeKinds.IsValid("Element"), Is.False);
            Assert.That(GraphNodeKinds.IsValid(null), Is.False);
            Assert.That(GraphNodeKinds.IsValid("element"), Is.True);
            Assert.That(GraphEdgeKinds.IsValid("In-Model"), Is.False);
            Assert.That(GraphEdgeKinds.IsValid(null), Is.False);
            Assert.That(GraphEdgeKinds.IsValid("links-to"), Is.True);
        }

        // 2
        [Test]
        public void Keys_NodeAndConnector()
        {
            Assert.That(GraphKeys.NodeKey("d1", "u1"), Is.EqualTo("d1|u1"));
            Assert.That(GraphKeys.ConnectorKey("d1|u1", 7), Is.EqualTo("d1|u1#7"));
            Assert.That(GraphKeys.ConnectorUid("u1", 7), Is.EqualTo("u1#7"));
            Assert.That(GraphKeys.DocumentUid, Is.EqualTo("$document"));
            Assert.Throws<GraphFormatException>(() => GraphKeys.NodeKey("d|1", "u1"));
            Assert.Throws<GraphFormatException>(() => GraphKeys.NodeKey("", "u1"));
            Assert.Throws<GraphFormatException>(() => GraphKeys.NodeKey("d1", ""));
        }

        // 3
        [TestCase("document", false)]
        [TestCase("link-instance", false)]
        [TestCase("link-instance", true)]
        [TestCase("level", false)]
        [TestCase("space", false)]
        [TestCase("system", false)]
        [TestCase("element-type", false)]
        [TestCase("element", false)]
        [TestCase("connector", false)]
        public void Node_RoundTrip_AllKinds(string kind, bool withTransform)
        {
            foreach (var withOptionals in new[] { false, true })
            {
                var node = MakeNode(kind);
                if (withOptionals)
                {
                    node.Category = "Walls";
                    node.IfcClass = "IfcWall";
                    node.Bbox = new GraphBbox(-1.5, 2, 0, 10.25, 20, 3.5);
                }
                if (withTransform)
                {
                    node.Transform = new double[] { 1, 0, 0, 12.5, 0, 1, 0, -3.25, 0, 0, 1, 0.5, 0, 0, 0, 1 };
                }
                node.Props["s"] = "text";
                node.Props["l"] = 42L;
                node.Props["d"] = 2.5;
                node.Props["b"] = true;

                var line = GraphBatchFormat.EncodeNode(node);
                var back = GraphBatchFormat.DecodeNode(line);
                AssertNodesEqual(node, back);
            }
        }

        // 4
        [Test]
        public void Node_Encode_ExactLine()
        {
            var node = MakeNode("element", "d1", "u1");
            node.Name = "Wall";
            var line = GraphBatchFormat.EncodeNode(node);
            Assert.That(line, Is.EqualTo(
                "{\"key\":\"d1|u1\",\"kind\":\"element\",\"document\":\"d1\",\"uid\":\"u1\",\"name\":\"Wall\","
                + "\"category\":null,\"ifcClass\":null,\"bbox\":null,\"props\":{}}"));
            Assert.That(line.Contains("\n"), Is.False);

            node.Bbox = new GraphBbox(0, 1, 2, 3, 4, 5);
            node.Props["b"] = 1L;
            node.Props["a"] = "x";
            Assert.That(GraphBatchFormat.EncodeNode(node), Is.EqualTo(
                "{\"key\":\"d1|u1\",\"kind\":\"element\",\"document\":\"d1\",\"uid\":\"u1\",\"name\":\"Wall\","
                + "\"category\":null,\"ifcClass\":null,"
                + "\"bbox\":{\"minX\":0,\"minY\":1,\"minZ\":2,\"maxX\":3,\"maxY\":4,\"maxZ\":5},"
                + "\"props\":{\"a\":\"x\",\"b\":1}}"));

            var link = MakeNode("link-instance");
            link.Transform = new double[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
            var linkLine = GraphBatchFormat.EncodeNode(link);
            Assert.That(linkLine, Does.Contain(",\"bbox\":null,\"transform\":[1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1],\"props\":{}}"));
        }

        // 5
        [Test]
        public void Node_Escaping_RoundTrip()
        {
            var nasty = "q\" b\\ n\n r\r t\t \u0001 \u001F 😀 </script>";
            var node = MakeNode("element");
            node.Name = nasty;
            node.Category = nasty;
            node.Props["p"] = nasty;

            var line = GraphBatchFormat.EncodeNode(node);
            foreach (var c in line)
            {
                Assert.That(c < 0x20, Is.False, "raw control character 0x" + ((int)c).ToString("x2"));
            }

            var back = GraphBatchFormat.DecodeNode(line);
            Assert.That(back.Name, Is.EqualTo(nasty));
            Assert.That(back.Category, Is.EqualTo(nasty));
            Assert.That(back.Props["p"], Is.EqualTo(nasty));

            var nodes = new List<GraphNode>(GraphBatchReader.ReadNodes(new StringReader(line + "\n" + line)));
            Assert.That(nodes.Count, Is.EqualTo(2));
            Assert.That(nodes[1].Name, Is.EqualTo(nasty));
        }

        // 6
        [Test]
        public void Props_Caps_Enforced()
        {
            var node = MakeNode("element");
            for (var i = GraphLimits.MaxProps + 35; i >= 0; i--)
            {
                node.Props["k" + i.ToString("D3")] = "v" + i;
            }
            var back = GraphBatchFormat.DecodeNode(GraphBatchFormat.EncodeNode(node));
            Assert.That(back.Props.Count, Is.EqualTo(GraphLimits.MaxProps));
            for (var i = 0; i < GraphLimits.MaxProps; i++)
            {
                Assert.That(back.Props.ContainsKey("k" + i.ToString("D3")), Is.True, "k" + i);
            }
            Assert.That(back.Props.ContainsKey("k" + GraphLimits.MaxProps.ToString("D3")), Is.False);

            var node2 = MakeNode("element");
            node2.Props["long"] = new string('x', 1000);
            node2.Props["surrogate"] = new string('a', 255) + "😀";
            node2.Props["exact"] = new string('y', 256);
            node2.Props["gone"] = null;
            var back2 = GraphBatchFormat.DecodeNode(GraphBatchFormat.EncodeNode(node2));
            Assert.That(((string)back2.Props["long"]!).Length, Is.EqualTo(256));
            var sur = (string)back2.Props["surrogate"]!;
            Assert.That(sur.Length, Is.EqualTo(255));
            Assert.That(char.IsHighSurrogate(sur[sur.Length - 1]), Is.False);
            Assert.That(((string)back2.Props["exact"]!).Length, Is.EqualTo(256));
            Assert.That(back2.Props.ContainsKey("gone"), Is.False);
            Assert.That(back2.Props.Count, Is.EqualTo(3));
        }

        // 7
        [Test]
        public void Props_BadType_Refused()
        {
            var a = MakeNode("element");
            a.Props["x"] = new List<object?>();
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.EncodeNode(a));

            var b = MakeNode("element");
            b.Props["x"] = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.EncodeNode(b));

            var c = MakeNode("element");
            c.Props[""] = "empty key";
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.EncodeNode(c));

            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeNode(NodeJson(",\"props\":{\"x\":null}")));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeNode(NodeJson(",\"props\":{\"x\":[1]}")));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeNode(NodeJson(",\"props\":{\"x\":{\"y\":1}}")));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeNode(NodeJson(",\"props\":[1]")));

            var sb = new System.Text.StringBuilder(",\"props\":{");
            for (var i = 0; i < GraphLimits.MaxProps + 1; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append("\"k").Append(i).Append("\":1");
            }
            sb.Append('}');
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeNode(NodeJson(sb.ToString())));

            var ok = new System.Text.StringBuilder(",\"props\":{");
            for (var i = 0; i < GraphLimits.MaxProps; i++)
            {
                if (i > 0) ok.Append(',');
                ok.Append("\"k").Append(i).Append("\":1");
            }
            ok.Append('}');
            Assert.That(GraphBatchFormat.DecodeNode(NodeJson(ok.ToString())).Props.Count, Is.EqualTo(GraphLimits.MaxProps));

            Assert.Throws<GraphFormatException>(
                () => GraphBatchFormat.DecodeNode(NodeJson(",\"props\":{\"x\":\"" + new string('z', 257) + "\"}")));
            Assert.That(
                GraphBatchFormat.DecodeNode(NodeJson(",\"props\":{\"x\":\"" + new string('z', 256) + "\"}")).Props.Count,
                Is.EqualTo(1));
        }

        // 8
        [Test]
        public void Props_IntegralDouble_ComesBackAsLong()
        {
            var node = MakeNode("element");
            node.Props["whole"] = 3.0;
            node.Props["frac"] = 2.5;
            node.Props["i"] = 7;
            var back = GraphBatchFormat.DecodeNode(GraphBatchFormat.EncodeNode(node));
            Assert.That(back.Props["whole"], Is.TypeOf<long>());
            Assert.That(back.Props["whole"], Is.EqualTo(3L));
            Assert.That(back.Props["frac"], Is.TypeOf<double>());
            Assert.That(back.Props["frac"], Is.EqualTo(2.5));
            Assert.That(back.Props["i"], Is.TypeOf<long>());
            Assert.That(back.Props["i"], Is.EqualTo(7L));
        }

        // 9
        [TestCase(double.NaN)]
        [TestCase(double.PositiveInfinity)]
        [TestCase(double.NegativeInfinity)]
        public void NaN_Infinity_Refused(double bad)
        {
            var bboxNode = MakeNode("element");
            bboxNode.Bbox = new GraphBbox(0, 0, 0, 1, 1, 1);
            bboxNode.Bbox.MaxZ = bad;
            var ex1 = Assert.Throws<GraphFormatException>(() => GraphBatchFormat.EncodeNode(bboxNode))!;
            Assert.That(ex1.Message, Does.Contain("NaN or Infinity"));

            var ctorEx = Assert.Throws<GraphFormatException>(() => new GraphBbox(bad, 0, 0, 1, 1, 1))!;
            Assert.That(ctorEx.Message, Does.Contain("NaN or Infinity"));

            var link = MakeNode("link-instance");
            var t = new double[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
            t[3] = bad;
            link.Transform = t;
            var ex2 = Assert.Throws<GraphFormatException>(() => GraphBatchFormat.EncodeNode(link))!;
            Assert.That(ex2.Message, Does.Contain("NaN or Infinity"));

            var propNode = MakeNode("element");
            propNode.Props["x"] = bad;
            var ex3 = Assert.Throws<GraphFormatException>(() => GraphBatchFormat.EncodeNode(propNode))!;
            Assert.That(ex3.Message, Does.Contain("NaN or Infinity"));

            var floatNode = MakeNode("element");
            floatNode.Props["x"] = (float)bad;
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.EncodeNode(floatNode));

            var decodeEx = Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeNode(NodeJson(
                ",\"bbox\":{\"minX\":1e999,\"minY\":0,\"minZ\":0,\"maxX\":1,\"maxY\":1,\"maxZ\":1}")))!;
            Assert.That(decodeEx.Message, Does.Contain("NaN or Infinity"));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeNode(NodeJson(",\"props\":{\"x\":1e999}")));
        }

        // 10
        [Test]
        public void UnknownKind_Refused()
        {
            var nodeEx = Assert.Throws<GraphFormatException>(
                () => GraphBatchFormat.DecodeNode(NodeJson(kind: "wall")))!;
            Assert.That(nodeEx.Message, Does.Contain("unknown node kind"));

            var edgeEx = Assert.Throws<GraphFormatException>(
                () => GraphBatchFormat.DecodeEdge("{\"kind\":\"foo\",\"from\":\"a\",\"to\":\"b\"}"))!;
            Assert.That(edgeEx.Message, Does.Contain("unknown edge kind"));

            var opEx = Assert.Throws<GraphFormatException>(
                () => GraphBatchFormat.DecodeDelta("{\"op\":\"explode\"}"))!;
            Assert.That(opEx.Message, Does.Contain("unknown op"));

            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.EdgeFileName("in-model", "element", "wall"));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.EdgeFileName("foo", "element", "document"));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.NodeFileName("wall"));

            var bad = MakeNode("element");
            bad.Kind = "wall";
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.EncodeNode(bad));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.EncodeEdge(new GraphEdge("foo", "a", "b")));
        }

        // 11
        [Test]
        public void MissingFields_Refused()
        {
            var noKey = "{\"kind\":\"element\",\"document\":\"d1\",\"uid\":\"u1\",\"name\":\"n\"}";
            var ex = Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeNode(noKey))!;
            Assert.That(ex.Message, Does.Contain("missing 'key'"));

            var noUid = "{\"key\":\"d1|u1\",\"kind\":\"element\",\"document\":\"d1\",\"name\":\"n\"}";
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeNode(noUid));

            var noName = "{\"key\":\"d1|u1\",\"kind\":\"element\",\"document\":\"d1\",\"uid\":\"u1\"}";
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeNode(noName));

            // an empty name is legal
            Assert.That(
                GraphBatchFormat.DecodeNode(
                    "{\"key\":\"d1|u1\",\"kind\":\"element\",\"document\":\"d1\",\"uid\":\"u1\",\"name\":\"\"}").Name,
                Is.EqualTo(""));

            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeEdge("{\"kind\":\"in-model\",\"from\":\"a\"}"));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeNode("{}"));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeEdge("{}"));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeDelta("{}"));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeNode("[]"));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeNode("\"x\""));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeEdge("[]"));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeDelta("\"x\""));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeManifest("[]"));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeNode("{\"key\":"));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeNode(""));

            // wrong JSON type
            var typeEx = Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeNode(
                "{\"key\":5,\"kind\":\"element\",\"document\":\"d1\",\"uid\":\"u1\",\"name\":\"n\"}"))!;
            Assert.That(typeEx.Message, Does.Contain("must be a string"));

            // key must equal document|uid
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeNode(NodeJson(key: "d1|other")));
            var wrongKey = MakeNode("element");
            wrongKey.Key = "d1|other";
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.EncodeNode(wrongKey));

            // transform only on link-instance, exactly 16 numbers
            var t16 = "[1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1]";
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeNode(NodeJson(",\"transform\":" + t16)));
            var onElement = MakeNode("element");
            onElement.Transform = new double[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.EncodeNode(onElement));

            var t15 = "[1,0,0,0,0,1,0,0,0,0,1,0,0,0,0]";
            Assert.Throws<GraphFormatException>(
                () => GraphBatchFormat.DecodeNode(NodeJson(",\"transform\":" + t15, "d1|u1", "u1", "link-instance")));
            Assert.That(
                GraphBatchFormat.DecodeNode(NodeJson(",\"transform\":" + t16, "d1|u1", "u1", "link-instance")).Transform,
                Has.Length.EqualTo(16));
            var short15 = MakeNode("link-instance");
            short15.Transform = new double[15];
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.EncodeNode(short15));
        }

        // 12
        [Test]
        public void Edge_RoundTrip()
        {
            foreach (var kind in EdgeKinds)
            {
                var edge = new GraphEdge(kind, "d1|a", "d1|b#2");
                var line = GraphBatchFormat.EncodeEdge(edge);
                Assert.That(line, Is.EqualTo("{\"kind\":\"" + kind + "\",\"from\":\"d1|a\",\"to\":\"d1|b#2\"}"));
                var back = GraphBatchFormat.DecodeEdge(line);
                Assert.That(back.Kind, Is.EqualTo(kind));
                Assert.That(back.From, Is.EqualTo("d1|a"));
                Assert.That(back.To, Is.EqualTo("d1|b#2"));
            }
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.EncodeEdge(new GraphEdge("in-model", "", "b")));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.EncodeEdge(new GraphEdge("in-model", "a", "")));
        }

        // 13
        [Test]
        public void FileNames_RoundTrip()
        {
            Assert.That(GraphBatchFormat.ManifestFileName, Is.EqualTo("manifest.json"));
            Assert.That(GraphBatchFormat.GenerationDirName(12), Is.EqualTo("gen-12"));
            long g;
            Assert.That(GraphBatchFormat.TryParseGenerationDirName("gen-0", out g), Is.True);
            Assert.That(g, Is.EqualTo(0L));
            Assert.That(GraphBatchFormat.TryParseGenerationDirName("gen-12", out g), Is.True);
            Assert.That(g, Is.EqualTo(12L));
            foreach (var bad in new[]
                     {
                         "gen-012", "gen--1", "gen-", "gen-1x", "GEN-1", "gen-+1", "gen-99999999999999999999",
                         "gen-1/", "..\\gen-1", "gen-1\\x", "",
                     })
            {
                Assert.That(GraphBatchFormat.TryParseGenerationDirName(bad, out _), Is.False, bad);
            }
            Assert.Throws<ArgumentOutOfRangeException>(() => GraphBatchFormat.GenerationDirName(-1));

            Assert.That(GraphBatchFormat.NodeFileName("element-type"), Is.EqualTo("nodes.element-type.ndjson"));
            string kind;
            Assert.That(GraphBatchFormat.TryParseNodeFileName("nodes.element-type.ndjson", out kind), Is.True);
            Assert.That(kind, Is.EqualTo("element-type"));
            Assert.That(GraphBatchFormat.TryParseNodeFileName("nodes.Element.ndjson", out _), Is.False);
            Assert.That(GraphBatchFormat.TryParseNodeFileName("nodes.wall.ndjson", out _), Is.False);
            Assert.That(GraphBatchFormat.TryParseNodeFileName("nodes.element.json", out _), Is.False);
            Assert.That(GraphBatchFormat.TryParseNodeFileName("..\\nodes.element.ndjson", out _), Is.False);
            Assert.That(GraphBatchFormat.TryParseNodeFileName("sub/nodes.element.ndjson", out _), Is.False);

            var edgeName = GraphBatchFormat.EdgeFileName("connects-to", "connector", "connector");
            Assert.That(edgeName, Is.EqualTo("edges.connects-to.connector.connector.ndjson"));
            string e, f, t;
            Assert.That(GraphBatchFormat.TryParseEdgeFileName(edgeName, out e, out f, out t), Is.True);
            Assert.That(e, Is.EqualTo("connects-to"));
            Assert.That(f, Is.EqualTo("connector"));
            Assert.That(t, Is.EqualTo("connector"));
            Assert.That(GraphBatchFormat.TryParseEdgeFileName("edges.in-model.element.ndjson", out _, out _, out _), Is.False);
            Assert.That(GraphBatchFormat.TryParseEdgeFileName("edges.in-model.element.wall.ndjson", out _, out _, out _), Is.False);
            Assert.That(GraphBatchFormat.TryParseEdgeFileName("edges.bogus.element.document.ndjson", out _, out _, out _), Is.False);
            Assert.That(GraphBatchFormat.TryParseEdgeFileName("edges.in-model.element.document.json", out _, out _, out _), Is.False);
            Assert.That(GraphBatchFormat.TryParseEdgeFileName("edges.in-model.element.document.ndjson.x", out _, out _, out _), Is.False);

            Assert.That(GraphBatchFormat.DeltaFileName(42), Is.EqualTo("delta-00000042.ndjson"));
            Assert.That(GraphBatchFormat.DeltaFileName(99999999), Is.EqualTo("delta-99999999.ndjson"));
            Assert.Throws<ArgumentOutOfRangeException>(() => GraphBatchFormat.DeltaFileName(100000000));
            Assert.Throws<ArgumentOutOfRangeException>(() => GraphBatchFormat.DeltaFileName(-1));
            long seq;
            Assert.That(GraphBatchFormat.TryParseDeltaFileName("delta-00000042.ndjson", out seq), Is.True);
            Assert.That(seq, Is.EqualTo(42L));
            Assert.That(GraphBatchFormat.TryParseDeltaFileName("delta-42.ndjson", out _), Is.False);
            Assert.That(GraphBatchFormat.TryParseDeltaFileName("delta-000000042.ndjson", out _), Is.False);
            Assert.That(GraphBatchFormat.TryParseDeltaFileName("delta-0000004x.ndjson", out _), Is.False);
            Assert.That(GraphBatchFormat.TryParseDeltaFileName("delta--0000042.ndjson", out _), Is.False);
            Assert.That(GraphBatchFormat.TryParseDeltaFileName("delta-00000042.json", out _), Is.False);
        }

        // 14
        [Test]
        public void Manifest_RoundTrip()
        {
            var created = GraphManifest.FormatCreatedUtc(new DateTime(2026, 12, 17, 1, 2, 3, DateTimeKind.Utc));
            Assert.That(created, Is.EqualTo("2026-12-17T01:02:03Z"));

            var m = new GraphManifest { Generation = 5, CreatedUtc = created };
            Assert.That(m.FormatVersion, Is.EqualTo(1));
            Assert.That(GraphManifest.CurrentFormatVersion, Is.EqualTo(1));
            m.Documents.Add(new GraphDocumentInfo("d1", "Main \"model\"", false));
            m.Documents.Add(new GraphDocumentInfo("d2", "Link", true));
            m.NodeCounts["element"] = 1234;
            m.NodeCounts["level"] = 3;
            m.EdgeCounts[GraphBatchFormat.EdgeFileName("in-model", "element", "document")] = 99;

            var line = GraphBatchFormat.EncodeManifest(m);
            Assert.That(line.Contains("\n"), Is.False);
            Assert.That(line, Does.StartWith("{\"formatVersion\":1,\"generation\":5,\"createdUtc\":\"2026-12-17T01:02:03Z\",\"documents\":["));

            var back = GraphBatchFormat.DecodeManifest(line);
            Assert.That(back.FormatVersion, Is.EqualTo(1));
            Assert.That(back.Generation, Is.EqualTo(5L));
            Assert.That(back.CreatedUtc, Is.EqualTo("2026-12-17T01:02:03Z"));
            Assert.That(back.Documents.Count, Is.EqualTo(2));
            Assert.That(back.Documents[0].Key, Is.EqualTo("d1"));
            Assert.That(back.Documents[0].Title, Is.EqualTo("Main \"model\""));
            Assert.That(back.Documents[0].IsLink, Is.False);
            Assert.That(back.Documents[1].Key, Is.EqualTo("d2"));
            Assert.That(back.Documents[1].IsLink, Is.True);
            Assert.That(back.NodeCounts, Is.EquivalentTo(m.NodeCounts));
            Assert.That(back.EdgeCounts, Is.EquivalentTo(m.EdgeCounts));

            Assert.Throws<ArgumentException>(
                () => GraphManifest.FormatCreatedUtc(new DateTime(2026, 12, 17, 1, 2, 3, DateTimeKind.Local)));
            Assert.Throws<ArgumentException>(
                () => GraphManifest.FormatCreatedUtc(new DateTime(2026, 12, 17, 1, 2, 3, DateTimeKind.Unspecified)));
        }

        // 15
        [Test]
        public void Manifest_Refused()
        {
            Assert.That(GraphBatchFormat.DecodeManifest(ManifestJson()).Generation, Is.EqualTo(5L));

            foreach (var v in new[] { "2", "0", "\"1\"" })
            {
                var ex = Assert.Throws<GraphFormatException>(
                    () => GraphBatchFormat.DecodeManifest(ManifestJson(formatVersion: v)), v)!;
                Assert.That(ex.Message, Does.Contain("formatVersion"), v);
            }
            var absent = "{\"generation\":5,\"createdUtc\":\"2026-12-17T01:02:03Z\",\"documents\":[],\"nodeCounts\":{},\"edgeCounts\":{}}";
            var absentEx = Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeManifest(absent))!;
            Assert.That(absentEx.Message, Does.Contain("formatVersion"));

            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeManifest(ManifestJson(created: "\"yesterday\"")));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeManifest(ManifestJson(created: "\"2026-12-17 01:02:03\"")));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeManifest(ManifestJson(created: "5")));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeManifest(ManifestJson(nodeCounts: "{\"wall\":1}")));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeManifest(ManifestJson(edgeCounts: "{\"bogus\":1}")));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeManifest(ManifestJson(nodeCounts: "{\"element\":-1}")));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeManifest(ManifestJson(
                edgeCounts: "{\"edges.in-model.element.document.ndjson\":-1}")));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeManifest(ManifestJson(nodeCounts: "{\"element\":1.5}")));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeManifest(ManifestJson(generation: "-1")));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeManifest(ManifestJson(generation: "\"5\"")));

            var badDoc = "{\"formatVersion\":1,\"generation\":1,\"createdUtc\":\"2026-12-17T01:02:03Z\","
                         + "\"documents\":[{\"key\":\"d1\",\"title\":\"T\",\"isLink\":\"no\"}],\"nodeCounts\":{},\"edgeCounts\":{}}";
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeManifest(badDoc));
        }

        // 16
        [Test]
        public void Manifest_UnknownExtraField_Ignored()
        {
            var m = GraphBatchFormat.DecodeManifest(ManifestJson(extra: ",\"futureField\":{\"a\":[1,2]}"));
            Assert.That(m.Generation, Is.EqualTo(5L));
            Assert.That(m.Documents.Count, Is.EqualTo(1));

            var node = GraphBatchFormat.DecodeNode(NodeJson(",\"future\":[1,2,3]"));
            Assert.That(node.Key, Is.EqualTo("d1|u1"));
            var edge = GraphBatchFormat.DecodeEdge("{\"kind\":\"in-model\",\"from\":\"a\",\"to\":\"b\",\"extra\":1}");
            Assert.That(edge.To, Is.EqualTo("b"));
            var del = GraphBatchFormat.DecodeDelta("{\"op\":\"delete-node\",\"key\":\"d1|u1\",\"extra\":true}");
            Assert.That(del.Key, Is.EqualTo("d1|u1"));
        }

        // 17
        [Test]
        public void Delta_RoundTrip_AllOps()
        {
            var node = MakeNode("element");
            node.Props["a"] = 1L;
            var upsert = GraphBatchFormat.EncodeDelta(GraphDeltaRecord.UpsertNode(node));
            Assert.That(upsert, Does.StartWith("{\"op\":\"upsert-node\",\"key\":"));
            var upBack = GraphBatchFormat.DecodeDelta(upsert);
            Assert.That(upBack.Op, Is.EqualTo(GraphDeltaOps.UpsertNode));
            Assert.That(upBack.Node, Is.Not.Null);
            AssertNodesEqual(node, upBack.Node!);

            var edges = new[]
            {
                new GraphEdge("on-level", "d1|u1", "d1|lv1"),
                new GraphEdge("in-space", "d1|u1", "d1|sp1"),
            };
            var roe = GraphBatchFormat.EncodeDelta(GraphDeltaRecord.ReplaceOutEdges("d1|u1", edges));
            Assert.That(roe, Is.EqualTo(
                "{\"op\":\"replace-out-edges\",\"from\":\"d1|u1\",\"edges\":["
                + "{\"kind\":\"on-level\",\"from\":\"d1|u1\",\"to\":\"d1|lv1\"},"
                + "{\"kind\":\"in-space\",\"from\":\"d1|u1\",\"to\":\"d1|sp1\"}]}"));
            var roeBack = GraphBatchFormat.DecodeDelta(roe);
            Assert.That(roeBack.Op, Is.EqualTo(GraphDeltaOps.ReplaceOutEdges));
            Assert.That(roeBack.From, Is.EqualTo("d1|u1"));
            Assert.That(roeBack.Edges!.Count, Is.EqualTo(2));
            Assert.That(roeBack.Edges[1].Kind, Is.EqualTo("in-space"));
            Assert.That(roeBack.Edges[1].To, Is.EqualTo("d1|sp1"));

            var empty = GraphBatchFormat.EncodeDelta(GraphDeltaRecord.ReplaceOutEdges("d1|u1", new GraphEdge[0]));
            Assert.That(empty, Is.EqualTo("{\"op\":\"replace-out-edges\",\"from\":\"d1|u1\",\"edges\":[]}"));
            var emptyBack = GraphBatchFormat.DecodeDelta(empty);
            Assert.That(emptyBack.Edges, Is.Not.Null);
            Assert.That(emptyBack.Edges!.Count, Is.EqualTo(0));

            var del = GraphBatchFormat.EncodeDelta(GraphDeltaRecord.DeleteNode("d1|u1"));
            Assert.That(del, Is.EqualTo("{\"op\":\"delete-node\",\"key\":\"d1|u1\"}"));
            var delBack = GraphBatchFormat.DecodeDelta(del);
            Assert.That(delBack.Op, Is.EqualTo(GraphDeltaOps.DeleteNode));
            Assert.That(delBack.Key, Is.EqualTo("d1|u1"));

            var rd = GraphBatchFormat.EncodeDelta(GraphDeltaRecord.ReplaceDocument("d1"));
            Assert.That(rd, Is.EqualTo("{\"op\":\"replace-document\",\"document\":\"d1\"}"));
            var rdBack = GraphBatchFormat.DecodeDelta(rd);
            Assert.That(rdBack.Op, Is.EqualTo(GraphDeltaOps.ReplaceDocument));
            Assert.That(rdBack.Document, Is.EqualTo("d1"));

            // an edge whose From differs from the op's from is refused, by the factory and by the decoder
            Assert.Throws<GraphFormatException>(() => GraphDeltaRecord.ReplaceOutEdges(
                "d1|u1", new[] { new GraphEdge("on-level", "d1|other", "d1|lv1") }));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeDelta(
                "{\"op\":\"replace-out-edges\",\"from\":\"d1|u1\",\"edges\":[{\"kind\":\"on-level\",\"from\":\"d1|other\",\"to\":\"x\"}]}"));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeDelta("{\"op\":\"delete-node\"}"));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeDelta("{\"op\":\"replace-document\"}"));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeDelta("{\"op\":\"replace-out-edges\",\"from\":\"a\"}"));
        }

        // 18
        [Test]
        public void Delta_Reader_Streams()
        {
            var a = GraphBatchFormat.EncodeDelta(GraphDeltaRecord.DeleteNode("d1|a"));
            var b = GraphBatchFormat.EncodeDelta(GraphDeltaRecord.DeleteNode("d1|b"));
            var c = GraphBatchFormat.EncodeDelta(GraphDeltaRecord.ReplaceDocument("d1"));
            var d = GraphBatchFormat.EncodeDelta(GraphDeltaRecord.UpsertNode(MakeNode("element")));

            var text = a + "\n\n" + b + "\n   \n" + c + "\n" + d + "\n";
            var all = new List<GraphDeltaRecord>(GraphBatchReader.ReadDeltas(new StringReader(text)));
            Assert.That(all.Count, Is.EqualTo(4));
            Assert.That(all[0].Key, Is.EqualTo("d1|a"));
            Assert.That(all[3].Node, Is.Not.Null);

            var bad = a + "\n" + b + "\n{\"op\":\"explode\"}\n" + d + "\n";
            using (var e = GraphBatchReader.ReadDeltas(new StringReader(bad)).GetEnumerator())
            {
                Assert.That(e.MoveNext(), Is.True);
                Assert.That(e.MoveNext(), Is.True);
                var ex = Assert.Throws<GraphFormatException>(() => e.MoveNext())!;
                Assert.That(ex.LineNumber, Is.EqualTo(3));
                Assert.That(ex.Message, Does.StartWith("line 3:"));
            }

            // blank lines count toward the physical line number
            var withBlank = a + "\n\n{not json}\n";
            var ex2 = Assert.Throws<GraphFormatException>(
                () => new List<GraphDeltaRecord>(GraphBatchReader.ReadDeltas(new StringReader(withBlank))))!;
            Assert.That(ex2.LineNumber, Is.EqualTo(3));
            Assert.That(ex2.Message, Does.StartWith("line 3:"));

            Assert.Throws<ArgumentNullException>(() => GraphBatchReader.ReadDeltas(null!).GetEnumerator().MoveNext());
            Assert.Throws<ArgumentNullException>(() => GraphBatchReader.ReadNodes(null!).GetEnumerator().MoveNext());
            Assert.Throws<ArgumentNullException>(() => GraphBatchReader.ReadEdges(null!).GetEnumerator().MoveNext());
        }

        // 19
        [Test]
        public void EdgeReader_ExpectedKind()
        {
            var line = GraphBatchFormat.EncodeEdge(new GraphEdge("links-to", "d1|a", "d2|b"));
            var ex = Assert.Throws<GraphFormatException>(
                () => new List<GraphEdge>(GraphBatchReader.ReadEdges(new StringReader(line + "\n"), "in-model")))!;
            Assert.That(ex.LineNumber, Is.EqualTo(1));

            var ok = new List<GraphEdge>(GraphBatchReader.ReadEdges(new StringReader(line + "\n\n" + line), "links-to"));
            Assert.That(ok.Count, Is.EqualTo(2));
            var any = new List<GraphEdge>(GraphBatchReader.ReadEdges(new StringReader(line)));
            Assert.That(any.Count, Is.EqualTo(1));
        }

        // 20 (audit F1): a transform of 17 numbers is refused on encode and on decode
        [Test]
        public void Transform_SeventeenNumbers_Refused()
        {
            var long17 = MakeNode("link-instance");
            long17.Transform = new double[17];
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.EncodeNode(long17));

            var t17 = "[1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1,0]";
            Assert.Throws<GraphFormatException>(
                () => GraphBatchFormat.DecodeNode(NodeJson(",\"transform\":" + t17, "d1|u1", "u1", "link-instance")));
        }

        // 21 (audit F2): a non-finite transform entry is refused on decode
        [Test]
        public void Transform_NonFiniteOnDecode_Refused()
        {
            var bad = "[1,0,0,1e999,0,1,0,0,0,0,1,0,0,0,0,1]";
            Assert.Throws<GraphFormatException>(
                () => GraphBatchFormat.DecodeNode(NodeJson(",\"transform\":" + bad, "d1|u1", "u1", "link-instance")));
        }

        // 22 (audit F3): props are written in ordinal key order ("B" sorts before "a")
        [Test]
        public void Props_OrdinalKeyOrder()
        {
            var node = MakeNode("element");
            node.Props["a"] = 1L;
            node.Props["B"] = 2L;
            var line = GraphBatchFormat.EncodeNode(node);
            var iB = line.IndexOf("\"B\":", StringComparison.Ordinal);
            var ia = line.IndexOf("\"a\":", StringComparison.Ordinal);
            Assert.That(iB, Is.GreaterThanOrEqualTo(0));
            Assert.That(ia, Is.GreaterThanOrEqualTo(0));
            Assert.That(iB, Is.LessThan(ia));
        }

        // 23 (audit F4): the exact manifest line; count keys inserted out of ordinal order
        [Test]
        public void Manifest_Encode_ExactLine()
        {
            var created = GraphManifest.FormatCreatedUtc(new DateTime(2026, 12, 17, 1, 2, 3, DateTimeKind.Utc));
            var m = new GraphManifest { Generation = 5, CreatedUtc = created };
            m.Documents.Add(new GraphDocumentInfo("d1", "Main \"model\"", false));
            m.Documents.Add(new GraphDocumentInfo("d2", "Link", true));
            m.NodeCounts["level"] = 3;
            m.NodeCounts["element"] = 1234;
            m.EdgeCounts[GraphBatchFormat.EdgeFileName("on-level", "element", "level")] = 7;
            m.EdgeCounts[GraphBatchFormat.EdgeFileName("in-model", "element", "document")] = 99;

            Assert.That(GraphBatchFormat.EncodeManifest(m), Is.EqualTo(
                "{\"formatVersion\":1,\"generation\":5,\"createdUtc\":\"2026-12-17T01:02:03Z\","
                + "\"documents\":[{\"key\":\"d1\",\"title\":\"Main \\\"model\\\"\",\"isLink\":false},"
                + "{\"key\":\"d2\",\"title\":\"Link\",\"isLink\":true}],"
                + "\"nodeCounts\":{\"element\":1234,\"level\":3},"
                + "\"edgeCounts\":{\"edges.in-model.element.document.ndjson\":99,"
                + "\"edges.on-level.element.level.ndjson\":7}}"));
        }

        // 24 (audit F5): a float prop round-trips as a double
        [Test]
        public void Props_Float_ComesBackAsDouble()
        {
            var node = MakeNode("element");
            node.Props["f"] = 1.5f;
            var back = GraphBatchFormat.DecodeNode(GraphBatchFormat.EncodeNode(node));
            Assert.That(back.Props["f"], Is.TypeOf<double>());
            Assert.That(back.Props["f"], Is.EqualTo(1.5));
        }

        // 25 (audit F7): a document containing '|' is refused on decode even when key == document|uid
        [Test]
        public void Decode_DocumentWithSeparator_Refused()
        {
            var line = "{\"key\":\"a|b|c\",\"kind\":\"element\",\"document\":\"a|b\",\"uid\":\"c\",\"name\":\"n\"}";
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeNode(line));
        }

        // ---- prune-children (WP-KG.2d) ---------------------------------------------------------------------

        [Test]
        public void PruneChildren_RoundTrip()
        {
            var rec = GraphDeltaRecord.PruneChildren("d1|E1", new[] { "d1|E1#2", "d1|E1#1" });
            var line = GraphBatchFormat.EncodeDelta(rec);
            Assert.That(line, Is.EqualTo("{\"op\":\"prune-children\",\"key\":\"d1|E1\",\"keep\":[\"d1|E1#2\",\"d1|E1#1\"]}"));

            var back = GraphBatchFormat.DecodeDelta(line);
            Assert.That(back.Op, Is.EqualTo(GraphDeltaOps.PruneChildren));
            Assert.That(back.Key, Is.EqualTo("d1|E1"));
            Assert.That(back.Keep, Is.Not.Null);
            Assert.That(back.Keep, Is.EqualTo(new[] { "d1|E1#2", "d1|E1#1" }), "order is preserved");
            Assert.That(GraphBatchFormat.EncodeDelta(back), Is.EqualTo(line), "decode then encode is the same line");
        }

        [Test]
        public void PruneChildren_EmptyKeep_RoundTrips()
        {
            var line = GraphBatchFormat.EncodeDelta(GraphDeltaRecord.PruneChildren("d1|E1", new string[0]));
            Assert.That(line, Is.EqualTo("{\"op\":\"prune-children\",\"key\":\"d1|E1\",\"keep\":[]}"));
            var back = GraphBatchFormat.DecodeDelta(line);
            Assert.That(back.Keep, Is.Not.Null);
            Assert.That(back.Keep!.Count, Is.EqualTo(0));
        }

        [Test]
        public void PruneChildren_Factory_Refuses()
        {
            // 1024 entries is the cap and passes; 1025 does not
            var atCap = new List<string>();
            for (var i = 1; i <= GraphLimits.MaxPruneKeep; i++) atCap.Add("d1|E1#" + i);
            Assert.That(GraphLimits.MaxPruneKeep, Is.EqualTo(1024));
            Assert.That(GraphDeltaRecord.PruneChildren("d1|E1", atCap).Keep!.Count, Is.EqualTo(1024));
            var over = new List<string>(atCap) { "d1|E1#1025" };
            Assert.Throws<GraphFormatException>(() => GraphDeltaRecord.PruneChildren("d1|E1", over));

            Assert.Throws<GraphFormatException>(() => GraphDeltaRecord.PruneChildren("", new[] { "d1|E1#1" }));
            Assert.Throws<ArgumentNullException>(() => GraphDeltaRecord.PruneChildren("d1|E1", null!));
            // the owner key itself, the bare prefix, a shared prefix without '#', another document, another case
            Assert.Throws<GraphFormatException>(() => GraphDeltaRecord.PruneChildren("d1|E1", new[] { "d1|E1" }));
            Assert.Throws<GraphFormatException>(() => GraphDeltaRecord.PruneChildren("d1|E1", new[] { "d1|E10#1" }));
            Assert.Throws<GraphFormatException>(() => GraphDeltaRecord.PruneChildren("d1|E1", new[] { "d1|E1#" }));
            Assert.Throws<GraphFormatException>(() => GraphDeltaRecord.PruneChildren("d1|E1", new[] { "d2|E1#1" }));
            Assert.Throws<GraphFormatException>(() => GraphDeltaRecord.PruneChildren("d1|E1", new[] { "d1|e1#1" }));
            Assert.Throws<GraphFormatException>(() => GraphDeltaRecord.PruneChildren("d1|E1", new[] { "" }));
            Assert.Throws<GraphFormatException>(() => GraphDeltaRecord.PruneChildren("d1|E1", new string[] { null! }));
            Assert.Throws<GraphFormatException>(() => GraphDeltaRecord.PruneChildren("d1|E1", new[] { "d1|E1#1", "d1|E1#1" }));
            // a grandchild is a descendant (the store's cascade rule is by prefix)
            Assert.That(GraphDeltaRecord.PruneChildren("d1|E1", new[] { "d1|E1#2#9" }).Keep!.Count, Is.EqualTo(1));
        }

        [Test]
        public void PruneChildren_Decode_Refuses()
        {
            const string ok = "\"key\":\"d1|E1\",\"keep\":[\"d1|E1#1\"]";
            Assert.That(GraphBatchFormat.DecodeDelta("{\"op\":\"prune-children\"," + ok + "}").Keep!.Count, Is.EqualTo(1));

            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeDelta("{\"op\":\"prune-children\",\"key\":\"d1|E1\"}"));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeDelta("{\"op\":\"prune-children\",\"key\":\"d1|E1\",\"keep\":null}"));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeDelta("{\"op\":\"prune-children\",\"key\":\"d1|E1\",\"keep\":\"x\"}"));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeDelta("{\"op\":\"prune-children\",\"key\":\"d1|E1\",\"keep\":[1]}"));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeDelta("{\"op\":\"prune-children\",\"key\":\"d1|E1\",\"keep\":[null]}"));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeDelta("{\"op\":\"prune-children\",\"keep\":[]}"));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeDelta("{\"op\":\"prune-children\",\"key\":\"\",\"keep\":[]}"));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeDelta("{\"op\":\"prune-children\",\"key\":\"d1|E1\",\"keep\":[\"d1|E10#1\"]}"));
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeDelta("{\"op\":\"prune-children\",\"key\":\"d1|E1\",\"keep\":[\"d1|E1#1\",\"d1|E1#1\"]}"));

            // more than 1024 entries is refused by the decoder too (the factory enforces the cap)
            var sb = new System.Text.StringBuilder("{\"op\":\"prune-children\",\"key\":\"d1|E1\",\"keep\":[");
            for (var i = 1; i <= GraphLimits.MaxPruneKeep + 1; i++)
            {
                if (i > 1) sb.Append(',');
                sb.Append("\"d1|E1#").Append(i).Append('"');
            }

            sb.Append("]}");
            Assert.Throws<GraphFormatException>(() => GraphBatchFormat.DecodeDelta(sb.ToString()));
        }

        [Test]
        public void PruneChildren_ReaderLineNumber()
        {
            var good = GraphBatchFormat.EncodeDelta(GraphDeltaRecord.PruneChildren("d1|E1", new[] { "d1|E1#1" }));
            var bad = "{\"op\":\"prune-children\",\"key\":\"d1|E1\",\"keep\":[\"d1|E10#1\"]}";
            var ex = Assert.Throws<GraphFormatException>(
                () => new List<GraphDeltaRecord>(GraphBatchReader.ReadDeltas(new StringReader(good + "\n" + bad + "\n"))))!;
            Assert.That(ex.LineNumber, Is.EqualTo(2));
            Assert.That(ex.Message, Does.StartWith("line 2:"));
        }
    }
}
