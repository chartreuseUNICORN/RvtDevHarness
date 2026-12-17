using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using NUnit.Framework;
using RvtDevHarness.Core.Graph;
using RvtDevHarness.Graph;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The binary fast-start snapshot (WP-KG.2b): a faithful round trip, and a reader that never throws for bad
    /// data and never allocates from an unvalidated count or length.
    /// </summary>
    [TestFixture]
    public class GraphSnapshotTests
    {
        private const string Created = "2026-01-01T00:00:01Z";

        private string _tmp = "";
        private string _path = "";

        [SetUp]
        public void SetUp()
        {
            _tmp = Path.Combine(Path.GetTempPath(), "rvtgraph-" + Guid.NewGuid());
            Directory.CreateDirectory(_tmp);
            _path = Path.Combine(_tmp, "snapshot.bin");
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

        private static GraphNode Node(string uid, string kind, string name, string? category = null, string? ifc = null,
            GraphBbox? bbox = null, double[]? transform = null, IDictionary<string, object?>? props = null)
        {
            return new GraphNode
            {
                Key = GraphKeys.NodeKey("d1", uid),
                Kind = kind,
                Document = "d1",
                Uid = uid,
                Name = name,
                Category = category,
                IfcClass = ifc,
                Bbox = bbox,
                Transform = transform,
                Props = props ?? new Dictionary<string, object?>(),
            };
        }

        private static List<GraphNode> SampleNodes()
        {
            var transform = new double[16];
            for (var i = 0; i < 16; i++) transform[i] = i * 0.5 - 3.25;
            return new List<GraphNode>
            {
                Node(GraphKeys.DocumentUid, GraphNodeKinds.Document, "Doc One", props: new Dictionary<string, object?> { ["isLink"] = false }),
                Node("LI1", GraphNodeKinds.LinkInstance, "Link One", bbox: new GraphBbox(-5, -4, -3, 5, 4, 3), transform: transform,
                    props: new Dictionary<string, object?>
                    {
                        ["s"] = "str",
                        ["l"] = long.MaxValue,
                        ["neg"] = -7L,
                        ["d"] = 1.5,
                        ["b"] = true,
                    }),
                Node("E1", GraphNodeKinds.Element, "Duct One", "Ducts", "IfcDuctSegment", new GraphBbox(-1.5, 0, 0, 2, 3, 4),
                    props: new Dictionary<string, object?> { ["unicode"] = "héllo ☃ \U0001F600" }),
                Node("E2", GraphNodeKinds.Element, "", null, null),
            };
        }

        private static List<GraphEdge> SampleEdges()
        {
            return new List<GraphEdge>
            {
                new GraphEdge(GraphEdgeKinds.InModel, "d1|E1", "d1|$document"),
                new GraphEdge(GraphEdgeKinds.OnLevel, "d1|E2", "d1|E1"),
                new GraphEdge(GraphEdgeKinds.LinksTo, "d1|LI1", "d1|$document"),
            };
        }

        private void WriteSample(long generation = 5, long lastSeq = 0)
        {
            GraphSnapshot.Write(_path, generation, lastSeq, Created, SampleNodes(), SampleEdges());
        }

        private static long CountsOffset()
        {
            // magic(4) + version(4) + generation(8) + lastDeltaSeq(8) + createdUtc (int32 length + bytes)
            return 4 + 4 + 8 + 8 + 4 + Created.Length;
        }

        private static void AssertNode(GraphNode expected, GraphNode actual)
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
                Assert.That(actual.Props.ContainsKey(kv.Key), Is.True, "prop " + kv.Key);
                Assert.That(actual.Props[kv.Key], Is.EqualTo(kv.Value), "prop " + kv.Key);
                Assert.That(actual.Props[kv.Key]!.GetType(), Is.EqualTo(kv.Value!.GetType()), "prop type " + kv.Key);
            }
        }

        // ---- tests -------------------------------------------------------------------------------------

        [Test]
        public void RoundTrip_AllFields()
        {
            var nodes = SampleNodes();
            var edges = SampleEdges();
            GraphSnapshot.Write(_path, 5, 0, Created, nodes, edges);

            var data = GraphSnapshot.TryRead(_path, 5, Created, out var reason);

            Assert.That(data, Is.Not.Null, reason);
            Assert.That(reason, Is.Null);
            Assert.That(data!.Generation, Is.EqualTo(5));
            Assert.That(data.LastDeltaSeq, Is.EqualTo(0));
            Assert.That(data.CreatedUtc, Is.EqualTo(Created));
            Assert.That(data.Nodes.Count, Is.EqualTo(nodes.Count));
            Assert.That(data.Edges.Count, Is.EqualTo(edges.Count));
            for (var i = 0; i < nodes.Count; i++) AssertNode(nodes[i], data.Nodes[i]);
            for (var i = 0; i < edges.Count; i++)
            {
                Assert.That(data.Edges[i].Kind, Is.EqualTo(edges[i].Kind));
                Assert.That(data.Edges[i].From, Is.EqualTo(edges[i].From));
                Assert.That(data.Edges[i].To, Is.EqualTo(edges[i].To));
            }

            Assert.That(File.Exists(_path + ".tmp"), Is.False);
        }

        [Test]
        public void Write_Twice_Overwrites()
        {
            GraphSnapshot.Write(_path, 1, 0, Created, SampleNodes(), SampleEdges());
            var fewer = new List<GraphNode> { SampleNodes()[0] };
            GraphSnapshot.Write(_path, 2, 0, Created, fewer, new List<GraphEdge>());

            Assert.That(GraphSnapshot.TryRead(_path, 1, Created, out _), Is.Null);
            var data = GraphSnapshot.TryRead(_path, 2, Created, out var reason);
            Assert.That(data, Is.Not.Null, reason);
            Assert.That(data!.Nodes.Count, Is.EqualTo(1));
            Assert.That(data.Edges.Count, Is.EqualTo(0));
            Assert.That(data.LastDeltaSeq, Is.EqualTo(0));
            Assert.That(File.Exists(_path + ".tmp"), Is.False);
        }

        [Test]
        public void GenerationMismatch_Null()
        {
            WriteSample();
            var data = GraphSnapshot.TryRead(_path, 6, Created, out var reason);
            Assert.That(data, Is.Null);
            Assert.That(reason, Is.Not.Null.And.Not.Empty);
        }

        [Test]
        public void CreatedUtcMismatch_Null()
        {
            WriteSample();
            var data = GraphSnapshot.TryRead(_path, 5, "2026-01-01T00:00:02Z", out var reason);
            Assert.That(data, Is.Null);
            Assert.That(reason, Is.Not.Null.And.Not.Empty);
        }

        [Test]
        public void WrongVersion_Null()
        {
            WriteSample();
            var bytes = File.ReadAllBytes(_path);
            bytes[4] = 9;
            File.WriteAllBytes(_path, bytes);
            Assert.That(GraphSnapshot.TryRead(_path, 5, Created, out var reason), Is.Null);
            Assert.That(reason, Is.Not.Null);
        }

        [Test]
        public void WrongMagic_Null()
        {
            WriteSample();
            var bytes = File.ReadAllBytes(_path);
            bytes[0] ^= 0xFF;
            File.WriteAllBytes(_path, bytes);
            Assert.That(GraphSnapshot.TryRead(_path, 5, Created, out var reason), Is.Null);
            Assert.That(reason, Is.Not.Null);
        }

        [Test]
        public void Truncated_Null()
        {
            WriteSample();
            var bytes = File.ReadAllBytes(_path);
            var lengths = new[] { 0, 1, 7, bytes.Length / 2, bytes.Length - 1 };
            foreach (var len in lengths)
            {
                var cut = new byte[len];
                Array.Copy(bytes, cut, len);
                File.WriteAllBytes(_path, cut);
                SnapshotData? data = null;
                string? reason = null;
                Assert.DoesNotThrow(() => data = GraphSnapshot.TryRead(_path, 5, Created, out reason), "length " + len);
                Assert.That(data, Is.Null, "length " + len);
                Assert.That(reason, Is.Not.Null, "length " + len);
            }

            var extra = new byte[bytes.Length + 1];
            Array.Copy(bytes, extra, bytes.Length);
            extra[bytes.Length] = 0x42;
            File.WriteAllBytes(_path, extra);
            Assert.That(GraphSnapshot.TryRead(_path, 5, Created, out var trailingReason), Is.Null);
            Assert.That(trailingReason, Is.Not.Null);
        }

        [Test]
        public void RandomBytes_Null()
        {
            var rng = new Random(1234);
            for (var i = 0; i < 20; i++)
            {
                var buf = new byte[rng.Next(0, 4097)];
                rng.NextBytes(buf);
                File.WriteAllBytes(_path, buf);
                SnapshotData? data = null;
                Assert.DoesNotThrow(() => data = GraphSnapshot.TryRead(_path, 5, Created, out _), "buffer " + i);
                Assert.That(data, Is.Null, "buffer " + i);
            }
        }

        [Test]
        public void HugeCounts_Null_NoAllocation()
        {
            WriteSample();
            var valid = File.ReadAllBytes(_path);
            var off = (int)CountsOffset();

            byte[] Patched(long nodeCount, long edgeCount, int? truncateTo = null)
            {
                var b = (byte[])valid.Clone();
                BitConverter.GetBytes(nodeCount).CopyTo(b, off);
                BitConverter.GetBytes(edgeCount).CopyTo(b, off + 8);
                if (truncateTo.HasValue) Array.Resize(ref b, truncateTo.Value);
                return b;
            }

            var cases = new[]
            {
                Patched(long.MaxValue, 0),
                Patched(40_000_000, 0, 100),
                Patched(4, -1),
                Patched(-1, 3),
                Patched(0, long.MaxValue),
                Patched(GraphSnapshot.MaxNodes + 1, 0),
            };

            for (var i = 0; i < cases.Length; i++)
            {
                File.WriteAllBytes(_path, cases[i]);
                var before = GC.GetAllocatedBytesForCurrentThread();
                var data = GraphSnapshot.TryRead(_path, 5, Created, out var reason);
                var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(data, Is.Null, "case " + i);
                Assert.That(reason, Is.Not.Null, "case " + i);
                Assert.That(allocated, Is.LessThan(10_000_000), "case " + i);
            }
        }

        [Test]
        public void HugeStringLength_Null()
        {
            WriteSample();
            var valid = File.ReadAllBytes(_path);
            var keyLengthOffset = (int)CountsOffset() + 16; // first node, first string

            foreach (var length in new[] { int.MaxValue, -1, GraphSnapshot.MaxStringBytes + 1 })
            {
                var b = (byte[])valid.Clone();
                BitConverter.GetBytes(length).CopyTo(b, keyLengthOffset);
                File.WriteAllBytes(_path, b);
                var before = GC.GetAllocatedBytesForCurrentThread();
                var data = GraphSnapshot.TryRead(_path, 5, Created, out var reason);
                var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(data, Is.Null, "length " + length);
                Assert.That(reason, Is.Not.Null, "length " + length);
                Assert.That(allocated, Is.LessThan(10_000_000), "length " + length);
            }
        }

        [Test]
        public void InvalidNode_Null()
        {
            var mutations = new Dictionary<string, Action<List<GraphNode>>>
            {
                ["bad kind"] = n => n[2].Kind = "bogus",
                ["key mismatch"] = n => n[2].Key = "d1|zzz",
                ["nan bbox"] = n => n[2].Bbox!.MaxX = double.NaN,
                ["infinite bbox"] = n => n[2].Bbox!.MinY = double.NegativeInfinity,
                ["transform on element"] = n => n[2].Transform = new double[16],
                ["nan transform"] = n => n[1].Transform![3] = double.NaN,
                ["document with separator"] = n => n[2].Document = "d|1",
                ["empty uid"] = n => n[3].Uid = "",
            };

            foreach (var m in mutations)
            {
                var nodes = SampleNodes();
                m.Value(nodes);
                GraphSnapshot.Write(_path, 5, 0, Created, nodes, SampleEdges());
                Assert.That(GraphSnapshot.TryRead(_path, 5, Created, out var reason), Is.Null, m.Key);
                Assert.That(reason, Is.Not.Null, m.Key);
            }

            var badEdges = new List<GraphEdge> { new GraphEdge("bogus-kind", "d1|E1", "d1|E2") };
            GraphSnapshot.Write(_path, 5, 0, Created, SampleNodes(), badEdges);
            Assert.That(GraphSnapshot.TryRead(_path, 5, Created, out _), Is.Null);
        }

        [Test]
        public void MissingFile_Null()
        {
            var data = GraphSnapshot.TryRead(Path.Combine(_tmp, "nope.bin"), 1, Created, out var reason);
            Assert.That(data, Is.Null);
            Assert.That(reason, Is.EqualTo("missing"));
        }

        [Test]
        public void Write_StringTooLong_Throws_AndLeavesNoTmp()
        {
            var nodes = SampleNodes();
            nodes[2].Name = new string('x', GraphSnapshot.MaxStringBytes + 1);
            Assert.Throws<GraphFormatException>(() => GraphSnapshot.Write(_path, 1, 0, Created, nodes, SampleEdges()));
            Assert.That(File.Exists(_path), Is.False);
            Assert.That(File.Exists(_path + ".tmp"), Is.False);
        }

        [Test]
        public void Write_PropConversions_AndUnsupportedType()
        {
            var nodes = new List<GraphNode>
            {
                Node("E1", GraphNodeKinds.Element, "n", props: new Dictionary<string, object?>
                {
                    ["i"] = 7,
                    ["f"] = 1.25f,
                    ["gone"] = null,
                }),
            };
            GraphSnapshot.Write(_path, 1, 0, Created, nodes, new List<GraphEdge>());
            var data = GraphSnapshot.TryRead(_path, 1, Created, out var reason);
            Assert.That(data, Is.Not.Null, reason);
            var props = data!.Nodes[0].Props;
            Assert.That(props.Count, Is.EqualTo(2));
            Assert.That(props["i"], Is.EqualTo(7L));
            Assert.That(props["f"], Is.EqualTo(1.25));
            Assert.That(props.ContainsKey("gone"), Is.False);

            nodes[0].Props["weird"] = new object();
            Assert.Throws<GraphFormatException>(() => GraphSnapshot.Write(_path, 1, 0, Created, nodes, new List<GraphEdge>()));
            Assert.That(File.Exists(_path + ".tmp"), Is.False);
        }

        [Test]
        public void Cancelled_Throws()
        {
            var nodes = new List<GraphNode>();
            for (var i = 0; i < 2500; i++) nodes.Add(Node("E" + i, GraphNodeKinds.Element, "n" + i));
            GraphSnapshot.Write(_path, 1, 0, Created, nodes, new List<GraphEdge>());

            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                Assert.Throws<OperationCanceledException>(() => GraphSnapshot.TryRead(_path, 1, Created, out _, cts.Token));
            }

            Assert.That(GraphSnapshot.TryRead(_path, 1, Created, out _), Is.Not.Null);
        }

        // ---- KG.2b audit round 1 (F4, F6) ----------------------------------------------------------------

        [Test]
        public void ForgedLastDeltaSeq_Null()
        {
            // Production always writes 0; a snapshot that claims it covers deltas is not trusted.
            foreach (var seq in new long[] { 1, 3, 99999999, -1, 100000000 })
            {
                // Write refuses a non-zero value, so the claim is patched into the file (offset 16: after magic, version, generation).
                GraphSnapshot.Write(_path, 5, 0, Created, SampleNodes(), SampleEdges());
                var forged = File.ReadAllBytes(_path);
                BitConverter.GetBytes(seq).CopyTo(forged, 16);
                File.WriteAllBytes(_path, forged);
                var data = GraphSnapshot.TryRead(_path, 5, Created, out var reason);
                Assert.That(data, Is.Null, "seq " + seq);
                Assert.That(reason, Does.Contain("lastDeltaSeq"), "seq " + seq);
            }

            GraphSnapshot.Write(_path, 5, 0, Created, SampleNodes(), SampleEdges());
            Assert.That(GraphSnapshot.TryRead(_path, 5, Created, out _), Is.Not.Null);
        }

        [Test]
        public void Write_NonZeroLastDeltaSeq_Throws_AndWritesNothing()
        {
            foreach (var seq in new long[] { 1, -1, long.MaxValue })
            {
                var ex = Assert.Throws<GraphFormatException>(() => GraphSnapshot.Write(_path, 5, seq, Created, SampleNodes(), SampleEdges()));
                Assert.That(ex!.Message, Does.Contain("snapshot lastDeltaSeq must be 0"), "seq " + seq);
                Assert.That(File.Exists(_path), Is.False, "seq " + seq);
                Assert.That(File.Exists(_path + ".tmp"), Is.False, "seq " + seq);
            }
        }

        [Test]
        public void PlausibleNodeCount_ShortFile_DoNotFit()
        {
            WriteSample();
            var b = File.ReadAllBytes(_path);
            var off = (int)CountsOffset();
            BitConverter.GetBytes(1000L).CopyTo(b, off); // within MaxNodes, but 1000 nodes cannot fit in this file
            File.WriteAllBytes(_path, b);

            var data = GraphSnapshot.TryRead(_path, 5, Created, out var reason);

            Assert.That(data, Is.Null);
            Assert.That(reason, Does.Contain("do not fit"));
        }

        [Test]
        public void CountRanges_AreCheckedOnTheirOwn()
        {
            WriteSample();
            var valid = File.ReadAllBytes(_path);
            var off = (int)CountsOffset();

            string? ReasonFor(long nodeCount, long edgeCount)
            {
                var b = (byte[])valid.Clone();
                BitConverter.GetBytes(nodeCount).CopyTo(b, off);
                BitConverter.GetBytes(edgeCount).CopyTo(b, off + 8);
                File.WriteAllBytes(_path, b);
                Assert.That(GraphSnapshot.TryRead(_path, 5, Created, out var reason), Is.Null);
                return reason;
            }

            Assert.That(ReasonFor(GraphSnapshot.MaxNodes + 1, 0), Does.Contain("node count out of range"));
            Assert.That(ReasonFor(-1, 0), Does.Contain("node count out of range"));
            Assert.That(ReasonFor(0, GraphSnapshot.MaxEdges + 1), Does.Contain("edge count out of range"));
            Assert.That(ReasonFor(0, -1), Does.Contain("edge count out of range"));

            // exactly at the limits the range checks pass, and it is the size check that refuses
            Assert.That(ReasonFor(GraphSnapshot.MaxNodes, 0), Does.Contain("do not fit"));
            Assert.That(ReasonFor(0, GraphSnapshot.MaxEdges), Does.Contain("do not fit"));
        }
    }
}
