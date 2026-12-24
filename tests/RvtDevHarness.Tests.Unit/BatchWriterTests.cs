using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using RvtDevHarness.Core.Graph;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// WP-KG.5a: the generation/delta file writer. Every test writes under its own temp root (never the
    /// real %LOCALAPPDATA% graph root; only <c>ForProcess_RootUnderLocalAppData</c> touches
    /// <see cref="BatchWriter.ForProcess"/> and it asserts the string without creating anything). What
    /// these pin down: a generation is invisible to readers until its manifest.json is the last thing
    /// published, files are UTF-8 without BOM with LF only, pruning keeps two complete generations and
    /// never touches anything else under the root, and a finished or aborted writer refuses further writes.
    /// </summary>
    [TestFixture]
    public class BatchWriterTests
    {
        private string _root = "";

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "rvtharness-kg5a-" + Guid.NewGuid().ToString("N"));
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

        private static readonly DateTime Now = new DateTime(2026, 12, 17, 10, 30, 0, DateTimeKind.Utc);

        private static GraphNode Node(string kind, string doc, string uid, string name = "n")
        {
            return new GraphNode { Key = doc + "|" + uid, Kind = kind, Document = doc, Uid = uid, Name = name };
        }

        private static readonly IReadOnlyList<GraphDocumentInfo> Docs = new[] { new GraphDocumentInfo("host", "Host.rvt", false) };

        private BatchWriter NewWriter()
        {
            return new BatchWriter(_root);
        }

        private static void CompleteSimple(BatchWriter w, int nodes = 1)
        {
            using (var g = w.BeginGeneration())
            {
                for (var i = 0; i < nodes; i++) g.WriteNode(Node("element", "host", "e" + i), 100 + i);
                g.Complete(Docs, Now);
            }
        }

        /// <summary>Creates a complete-looking generation directly on disk (no BatchWriter involved).</summary>
        private void MakeCompleteGenOnDisk(long n)
        {
            var dir = Path.Combine(_root, "gen-" + n);
            Directory.CreateDirectory(dir);
            var m = new GraphManifest { Generation = n, CreatedUtc = GraphManifest.FormatCreatedUtc(Now) };
            File.WriteAllText(Path.Combine(dir, GraphBatchFormat.ManifestFileName), GraphBatchFormat.EncodeManifest(m) + "\n");
        }

        private string[] GenDirNames()
        {
            return Directory.Exists(_root)
                ? Directory.GetDirectories(_root).Select(d => Path.GetFileName(d)).Where(x => x.StartsWith("gen-", StringComparison.Ordinal)).OrderBy(x => x, StringComparer.Ordinal).ToArray()
                : new string[0];
        }

        // ---- construction -------------------------------------------------------------------------------

        [Test]
        public void Ctor_RequiresRootedPath()
        {
            Assert.Throws<ArgumentException>(() => new BatchWriter(null!));
            Assert.Throws<ArgumentException>(() => new BatchWriter(""));
            Assert.Throws<ArgumentException>(() => new BatchWriter("rel"));
            Assert.Throws<ArgumentException>(() => new BatchWriter(Path.Combine("rel", "deeper")));

            var w = new BatchWriter(_root);
            Assert.That(w.Root, Is.EqualTo(_root));
            Assert.That(Directory.Exists(_root), Is.False, "the constructor does no I/O");
        }

        [Test]
        public void ForProcess_RootUnderLocalAppData()
        {
            var w = BatchWriter.ForProcess(123);

            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            Assert.That(w.Root, Does.EndWith(Path.Combine("RvtDevHarness", "graph", "123")));
            Assert.That(w.Root, Does.StartWith(local));
            Assert.Throws<ArgumentOutOfRangeException>(() => BatchWriter.ForProcess(0));
            Assert.Throws<ArgumentOutOfRangeException>(() => BatchWriter.ForProcess(-5));
        }

        // ---- generation numbering -----------------------------------------------------------------------

        [Test]
        public void Generation_IsMaxPlusOne()
        {
            var empty = NewWriter();
            using (var g = empty.BeginGeneration())
            {
                Assert.That(g.Generation, Is.EqualTo(1));
                Assert.That(Directory.Exists(Path.Combine(_root, "gen-1")), Is.True);
            }
            Directory.Delete(_root, true);

            MakeCompleteGenOnDisk(2);
            Directory.CreateDirectory(Path.Combine(_root, "gen-3")); // no manifest: still counts
            Directory.CreateDirectory(Path.Combine(_root, "gen-x"));  // not a generation name
            Directory.CreateDirectory(Path.Combine(_root, "gen-007")); // not canonical
            Directory.CreateDirectory(Path.Combine(_root, "other"));
            var w = NewWriter();

            Assert.That(w.CurrentGeneration(), Is.EqualTo(2), "highest dir WITH a manifest");
            using (var g = w.BeginGeneration())
            {
                Assert.That(g.Generation, Is.EqualTo(4));
                Assert.That(Directory.Exists(Path.Combine(_root, "gen-4")), Is.True);
            }
        }

        [Test]
        public void CurrentGeneration_NoRoot_NoManifest_IsMinusOne()
        {
            var w = NewWriter();
            Assert.That(w.CurrentGeneration(), Is.EqualTo(-1));
            Directory.CreateDirectory(Path.Combine(_root, "gen-1"));
            Assert.That(w.CurrentGeneration(), Is.EqualTo(-1));
        }

        // ---- file bytes ---------------------------------------------------------------------------------

        [Test]
        public void Files_Utf8NoBom_LfOnly()
        {
            var w = NewWriter();
            using (var g = w.BeginGeneration())
            {
                g.WriteNode(Node("element", "host", "e1", "Café 中文\r\nline"), 1);
                g.WriteNode(Node("element", "host", "e2"), 2);
                g.WriteEdge(new GraphEdge("in-model", "host|e1", "host|$document"), "element", "document");
                g.Complete(Docs, Now);
            }

            var dir = Path.Combine(_root, "gen-1");
            foreach (var name in new[] { "nodes.element.ndjson", "edges.in-model.element.document.ndjson", "manifest.json" })
            {
                var bytes = File.ReadAllBytes(Path.Combine(dir, name));
                Assert.That(bytes[0], Is.EqualTo((byte)'{'), name + " must start with '{' (no BOM)");
                Assert.That(bytes, Does.Not.Contain((byte)'\r'), name + " must contain no CR");
                Assert.That(bytes[bytes.Length - 1], Is.EqualTo((byte)'\n'), name + " must end with LF");
                Assert.DoesNotThrow(() => new UTF8Encoding(false, true).GetString(bytes), name + " must be valid UTF-8");
            }

            var lines = File.ReadAllText(Path.Combine(dir, "nodes.element.ndjson")).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            Assert.That(lines, Has.Length.EqualTo(2));
            Assert.That(GraphBatchFormat.DecodeNode(lines[0]).Name, Is.EqualTo("Café 中文\r\nline"), "a CR/LF inside a string is escaped, not written raw");
        }

        // ---- lone surrogates (audit note F8) ------------------------------------------------------------

        [Test]
        public void LoneSurrogates_ReplacedWithFffd_PairsKept_FileIsValidUtf8()
        {
            var w = NewWriter();
            var emoji = "\U0001F600";
            using (var g = w.BeginGeneration())
            {
                g.WriteNode(Node("element", "host", "e1", "a\ud800b\udc00c" + emoji + "\ud83d"), 1);
                g.Complete(Docs, Now);
            }

            var path = Path.Combine(_root, "gen-1", "nodes.element.ndjson");
            string text = null!;
            Assert.DoesNotThrow(() => text = new UTF8Encoding(false, true).GetString(File.ReadAllBytes(path)));
            var node = GraphBatchFormat.DecodeNode(text.TrimEnd('\n'));
            Assert.That(node.Name, Is.EqualTo("a�b�c" + emoji + "�"));
        }

        [Test]
        public void LoneSurrogates_AlsoReplacedInEdgesAndDeltas()
        {
            var w = NewWriter();
            using (var g = w.BeginGeneration())
            {
                g.WriteEdge(new GraphEdge("in-model", "host|e\ud800", "host|$document"), "element", "document");
                g.Complete(Docs, Now);
            }
            var edgeText = File.ReadAllText(Path.Combine(_root, "gen-1", "edges.in-model.element.document.ndjson"), new UTF8Encoding(false, true));
            Assert.That(GraphBatchFormat.DecodeEdge(edgeText.TrimEnd('\n')).From, Is.EqualTo("host|e�"));

            var seq = w.WriteDelta(new[] { GraphDeltaRecord.DeleteNode("host|x\udfff") });
            var deltaText = File.ReadAllText(Path.Combine(_root, "gen-1", GraphBatchFormat.DeltaFileName(seq)), new UTF8Encoding(false, true));
            Assert.That(GraphBatchFormat.DecodeDelta(deltaText.TrimEnd('\n')).Key, Is.EqualTo("host|x�"));
        }

        // (string literals with lone surrogates cannot be attribute arguments, so the cases are a table)
        [Test]
        public void ReplaceLoneSurrogates_Cases()
        {
            var cases = new[]
            {
                new[] { "plain", "plain" },
                new[] { "", "" },
                new[] { "\ud800", "�" },
                new[] { "\udc00", "�" },
                new[] { "\udc00\ud800", "��" },
                new[] { "\ud800𐀀", "�𐀀" },
                new[] { "x😀y", "x😀y" },
            };
            foreach (var c in cases)
            {
                Assert.That(BatchWriter.ReplaceLoneSurrogates(c[0]), Is.EqualTo(c[1]));
            }
            var untouched = "no surrogates";
            Assert.That(BatchWriter.ReplaceLoneSurrogates(untouched), Is.SameAs(untouched));
        }

        // ---- publish order ------------------------------------------------------------------------------

        [Test]
        public void Manifest_Last_AllFilesExistBeforePublish()
        {
            var w = NewWriter();
            var hookCalls = 0;
            using (var g = w.BeginGeneration())
            {
                g.WriteNode(Node("element", "host", "e1"), 1);
                g.WriteNode(Node("element", "host", "e2"), 2);
                g.WriteNode(Node("level", "host", "l1"), 3);
                g.WriteEdge(new GraphEdge("on-level", "host|e1", "host|l1"), "element", "level");
                g.BeforePublish = dir =>
                {
                    hookCalls++;
                    Assert.That(dir, Is.EqualTo(Path.Combine(_root, "gen-1")));
                    Assert.That(File.Exists(Path.Combine(dir, "nodes.element.ndjson")), Is.True);
                    Assert.That(File.Exists(Path.Combine(dir, "nodes.level.ndjson")), Is.True);
                    Assert.That(File.Exists(Path.Combine(dir, "edges.on-level.element.level.ndjson")), Is.True);
                    Assert.That(File.Exists(Path.Combine(dir, "manifest.json")), Is.False, "manifest.json is published last");
                    Assert.That(w.CurrentGeneration(), Is.EqualTo(-1), "readers cannot see the generation yet");
                };
                g.Complete(Docs, Now);
            }

            Assert.That(hookCalls, Is.EqualTo(1));
            var dirPath = Path.Combine(_root, "gen-1");
            Assert.That(File.Exists(Path.Combine(dirPath, "manifest.json")), Is.True);
            Assert.That(File.Exists(Path.Combine(dirPath, "manifest.json.tmp")), Is.False);
            Assert.That(w.CurrentGeneration(), Is.EqualTo(1));
            var m = GraphBatchFormat.DecodeManifest(File.ReadAllText(Path.Combine(dirPath, "manifest.json")));
            Assert.That(m.Generation, Is.EqualTo(1));
            Assert.That(m.CreatedUtc, Is.EqualTo("2026-12-17T10:30:00Z"));
            Assert.That(m.NodeCounts["element"], Is.EqualTo(2));
            Assert.That(m.NodeCounts["level"], Is.EqualTo(1));
            Assert.That(m.EdgeCounts["edges.on-level.element.level.ndjson"], Is.EqualTo(1));
        }

        [Test]
        public void NoManifest_WhenAborted_OrOnFailure()
        {
            var w = NewWriter();

            // a failure before publish leaves no manifest; the caller aborts
            var g = w.BeginGeneration();
            g.WriteNode(Node("element", "host", "e1"), 1);
            g.BeforePublish = _ => throw new InvalidOperationException("boom");
            Assert.Throws<InvalidOperationException>(() => g.Complete(Docs, Now));
            Assert.That(File.Exists(Path.Combine(_root, "gen-1", "manifest.json")), Is.False);
            Assert.That(File.Exists(Path.Combine(_root, "gen-1", "manifest.json.tmp")), Is.False);
            Assert.That(w.CurrentGeneration(), Is.EqualTo(-1));
            Assert.Throws<InvalidOperationException>(() => g.WriteNode(Node("element", "host", "e2"), 2), "a failed Complete also closes the writer");
            g.Abort();
            Assert.That(Directory.Exists(Path.Combine(_root, "gen-1")), Is.False);

            // an explicit Abort, then Abort again (idempotent)
            var g2 = w.BeginGeneration();
            g2.WriteNode(Node("element", "host", "e1"), 1);
            g2.Abort();
            g2.Abort();
            Assert.That(Directory.Exists(Path.Combine(_root, "gen-" + g2.Generation)), Is.False);
            Assert.That(w.CurrentGeneration(), Is.EqualTo(-1));

            // Dispose without Complete aborts
            long n;
            using (var g3 = w.BeginGeneration())
            {
                n = g3.Generation;
                g3.WriteNode(Node("element", "host", "e1"), 1);
            }
            Assert.That(Directory.Exists(Path.Combine(_root, "gen-" + n)), Is.False);
            Assert.That(w.CurrentGeneration(), Is.EqualTo(-1));
        }

        [Test]
        public void Complete_BadUtcKind_LeavesNoManifest()
        {
            var w = NewWriter();
            var g = w.BeginGeneration();
            g.WriteNode(Node("element", "host", "e1"), 1);

            Assert.Throws<ArgumentException>(() => g.Complete(Docs, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Local)));

            Assert.That(w.CurrentGeneration(), Is.EqualTo(-1));
            g.Abort();
        }

        [Test]
        public void EncodeFailure_Propagates_NothingWritten()
        {
            // Encode/validation failures do not poison the writer (KG.5a-fix2); a fresh generation per case keeps each case isolated anyway.
            var w = NewWriter();
            var bad = Node("element", "host", "e1");
            bad.Key = "wrong";
            var failures = new Action<GenerationWriter>[]
            {
                g => g.WriteNode(bad, 1),
                g => g.WriteEdge(new GraphEdge("nope", "a", "b"), "element", "document"),
                g => g.WriteEdge(new GraphEdge("in-model", "a", "b"), "bogus", "document"),
            };
            foreach (var fail in failures)
            {
                using (var g = w.BeginGeneration())
                {
                    Assert.Throws<GraphFormatException>(() => fail(g));
                    Assert.That(g.NodesWritten, Is.EqualTo(0));
                    Assert.That(g.EdgesWritten, Is.EqualTo(0));
                }
            }
        }

        // ---- pruning ------------------------------------------------------------------------------------

        [Test]
        public void Prune_KeepsTwo()
        {
            var w = NewWriter();
            Directory.CreateDirectory(Path.Combine(_root, "unrelated"));
            File.WriteAllText(Path.Combine(_root, "notes.txt"), "keep");
            File.WriteAllText(Path.Combine(_root, "unrelated", "f.txt"), "keep");
            Directory.CreateDirectory(Path.Combine(_root, "gen-abc"));   // not a generation name
            Directory.CreateDirectory(Path.Combine(_root, "genx"));

            for (var i = 0; i < 4; i++) CompleteSimple(w);

            Assert.That(GenDirNames(), Is.EqualTo(new[] { "gen-3", "gen-4", "gen-abc" }));
            Assert.That(Directory.Exists(Path.Combine(_root, "unrelated")), Is.True);
            Assert.That(File.Exists(Path.Combine(_root, "notes.txt")), Is.True);
            Assert.That(File.Exists(Path.Combine(_root, "unrelated", "f.txt")), Is.True);
            Assert.That(Directory.Exists(Path.Combine(_root, "genx")), Is.True);
            Assert.That(w.LastPruneError, Is.Null);
            Assert.That(w.CurrentGeneration(), Is.EqualTo(4));
        }

        [Test]
        public void Prune_DeletesIncompleteLeftovers()
        {
            Directory.CreateDirectory(Path.Combine(_root, "gen-1")); // a crashed build: no manifest
            var w = NewWriter();

            CompleteSimple(w);

            Assert.That(GenDirNames(), Is.EqualTo(new[] { "gen-2" }));
        }

        [Test]
        public void Prune_NeverDeletesOpenWriter()
        {
            var w = NewWriter();
            var open = w.BeginGeneration();          // gen-1, no manifest, still open
            MakeCompleteGenOnDisk(2);
            MakeCompleteGenOnDisk(3);
            MakeCompleteGenOnDisk(4);
            Directory.CreateDirectory(Path.Combine(_root, "unrelated"));

            w.Prune();

            Assert.That(GenDirNames(), Is.EqualTo(new[] { "gen-1", "gen-3", "gen-4" }), "the open writer's dir survives; the oldest complete one goes");
            Assert.That(Directory.Exists(Path.Combine(_root, "unrelated")), Is.True);
            open.Abort();
            Assert.That(Directory.Exists(Path.Combine(_root, "gen-1")), Is.False);
        }

        // ---- lifecycle ----------------------------------------------------------------------------------

        [Test]
        public void SecondBeginGeneration_Throws()
        {
            var w = NewWriter();
            var g = w.BeginGeneration();

            Assert.Throws<InvalidOperationException>(() => w.BeginGeneration());
            Assert.That(GenDirNames(), Is.EqualTo(new[] { "gen-1" }), "the refused call created nothing");

            g.Complete(Docs, Now);
            using (var g2 = w.BeginGeneration()) Assert.That(g2.Generation, Is.EqualTo(2), "a completed writer frees the slot");
            using (var g3 = w.BeginGeneration()) Assert.That(g3.Generation, Is.EqualTo(2), "an aborted writer frees the slot (and its deleted dir no longer counts toward max)");
        }

        [Test]
        public void WriteAfterComplete_Throws()
        {
            var w = NewWriter();
            var g = w.BeginGeneration();
            g.WriteNode(Node("element", "host", "e1"), 1);
            g.Complete(Docs, Now);

            Assert.Throws<InvalidOperationException>(() => g.WriteNode(Node("element", "host", "e2"), 2));
            Assert.Throws<InvalidOperationException>(() => g.WriteEdge(new GraphEdge("in-model", "a|b", "a|c"), "element", "document"));
            Assert.Throws<InvalidOperationException>(() => g.Complete(Docs, Now));
            g.Abort(); // after a published generation Abort must not delete it
            Assert.That(File.Exists(Path.Combine(_root, "gen-1", "manifest.json")), Is.True);
            g.Dispose();
            Assert.That(File.Exists(Path.Combine(_root, "gen-1", "manifest.json")), Is.True);
        }

        [Test]
        public void WriteAfterAbort_Throws()
        {
            var w = NewWriter();
            var g = w.BeginGeneration();
            g.Abort();

            Assert.Throws<InvalidOperationException>(() => g.WriteNode(Node("element", "host", "e1"), 1));
            Assert.Throws<InvalidOperationException>(() => g.Complete(Docs, Now));
            Assert.That(Directory.Exists(Path.Combine(_root, "gen-1")), Is.False, "a late write must not recreate the deleted dir");
        }

        [Test]
        public void Counts_InManifest()
        {
            var w = NewWriter();
            GenerationWriter g;
            using (g = w.BeginGeneration())
            {
                g.WriteNode(Node("document", "host", "$document"), -1);
                g.WriteNode(Node("element", "host", "e1"), 1);
                g.WriteNode(Node("element", "host", "e2"), 2);
                g.WriteNode(Node("element", "host", "e3"), 3);
                g.WriteEdge(new GraphEdge("in-model", "host|e1", "host|$document"), "element", "document");
                g.WriteEdge(new GraphEdge("in-model", "host|e2", "host|$document"), "element", "document");
                g.WriteEdge(new GraphEdge("instance-of", "host|e1", "host|t1"), "element", "element-type");
                Assert.That(g.NodesWritten, Is.EqualTo(4));
                Assert.That(g.EdgesWritten, Is.EqualTo(3));
                g.Complete(new[] { new GraphDocumentInfo("host", "Host.rvt", false), new GraphDocumentInfo("link1", "Link.rvt", true) }, Now);
            }

            var m = GraphBatchFormat.DecodeManifest(File.ReadAllText(Path.Combine(_root, "gen-1", "manifest.json")));
            Assert.That(m.NodeCounts, Is.EquivalentTo(new Dictionary<string, long> { { "document", 1 }, { "element", 3 } }));
            Assert.That(m.EdgeCounts, Is.EquivalentTo(new Dictionary<string, long>
            {
                { "edges.in-model.element.document.ndjson", 2 },
                { "edges.instance-of.element.element-type.ndjson", 1 },
            }));
            Assert.That(m.Documents.Select(d => d.Key + "/" + d.IsLink), Is.EqualTo(new[] { "host/False", "link1/True" }));
            Assert.That(g.NodesWritten, Is.EqualTo(4));
            Assert.That(g.EdgesWritten, Is.EqualTo(3));
        }

        // ---- deltas -------------------------------------------------------------------------------------

        [Test]
        public void Delta_SeqIncrements_AtomicName()
        {
            var w = NewWriter();
            Assert.That(w.LastDeltaSeq, Is.EqualTo(0));
            CompleteSimple(w);
            var gen = Path.Combine(_root, "gen-1");

            var recs1 = new[] { GraphDeltaRecord.ReplaceDocument("host"), GraphDeltaRecord.DeleteNode("host|x") };
            var recs2 = new[] { GraphDeltaRecord.UpsertNode(Node("element", "host", "e9")), GraphDeltaRecord.ReplaceOutEdges("host|e9", new[] { new GraphEdge("in-model", "host|e9", "host|$document") }) };
            var recs3 = new[] { GraphDeltaRecord.DeleteNode("host|y") };

            Assert.That(w.WriteDelta(recs1), Is.EqualTo(1));
            Assert.That(w.LastDeltaSeq, Is.EqualTo(1));
            Assert.That(w.WriteDelta(recs2), Is.EqualTo(2));
            Assert.That(w.WriteDelta(recs3), Is.EqualTo(3));
            Assert.That(w.LastDeltaSeq, Is.EqualTo(3));

            Assert.That(Directory.GetFiles(gen, "delta-*").Select(f => Path.GetFileName(f)).OrderBy(x => x, StringComparer.Ordinal),
                Is.EqualTo(new[] { "delta-00000001.ndjson", "delta-00000002.ndjson", "delta-00000003.ndjson" }));
            Assert.That(Directory.GetFiles(gen, "*.tmp"), Is.Empty, "no temp file left behind");

            var bytes = File.ReadAllBytes(Path.Combine(gen, "delta-00000002.ndjson"));
            Assert.That(bytes[0], Is.EqualTo((byte)'{'));
            Assert.That(bytes, Does.Not.Contain((byte)'\r'));
            Assert.That(bytes[bytes.Length - 1], Is.EqualTo((byte)'\n'));
            using (var r = new StreamReader(Path.Combine(gen, "delta-00000002.ndjson"), new UTF8Encoding(false, true)))
            {
                var back = GraphBatchReader.ReadDeltas(r).ToList();
                Assert.That(back.Select(x => x.Op), Is.EqualTo(new[] { "upsert-node", "replace-out-edges" }));
                Assert.That(back[0].Node!.Key, Is.EqualTo("host|e9"));
                Assert.That(back[1].Edges, Has.Count.EqualTo(1));
            }
        }

        [Test]
        public void Delta_Seq_ContinuesAfterExistingFiles_IgnoresTemps()
        {
            var w = NewWriter();
            CompleteSimple(w);
            var gen = Path.Combine(_root, "gen-1");
            File.WriteAllText(Path.Combine(gen, "delta-00000007.ndjson"), "\n");
            File.WriteAllText(Path.Combine(gen, "delta-00000009.ndjson.tmp"), "junk");

            Assert.That(w.WriteDelta(new[] { GraphDeltaRecord.DeleteNode("host|x") }), Is.EqualTo(8));
        }

        [Test]
        public void Delta_Refusals()
        {
            var w = NewWriter();
            var one = new[] { GraphDeltaRecord.DeleteNode("host|x") };

            Assert.Throws<InvalidOperationException>(() => w.WriteDelta(one), "no generation");
            Directory.CreateDirectory(Path.Combine(_root, "gen-1")); // present but unpublished: still no generation
            Assert.Throws<InvalidOperationException>(() => w.WriteDelta(one));

            CompleteSimple(w);
            Assert.Throws<InvalidOperationException>(() => w.WriteDelta(new GraphDeltaRecord[0]), "empty records");
            Assert.Throws<ArgumentNullException>(() => w.WriteDelta(null!));
            Assert.That(Directory.GetFiles(Path.Combine(_root, GenDirNames().Last()), "delta-*"), Is.Empty);
        }

        [Test]
        public void Delta_EncodeFailure_LeavesNoFile()
        {
            var w = NewWriter();
            CompleteSimple(w);
            var bad = Node("element", "host", "e1");
            bad.Key = "wrong";

            Assert.Throws<GraphFormatException>(() => w.WriteDelta(new[] { GraphDeltaRecord.DeleteNode("host|x"), GraphDeltaRecord.UpsertNode(bad) }));

            var gen = Path.Combine(_root, "gen-1");
            Assert.That(Directory.GetFiles(gen, "delta-*"), Is.Empty);
            Assert.That(Directory.GetFiles(gen, "*.tmp"), Is.Empty);
            Assert.That(w.LastDeltaSeq, Is.EqualTo(0));
        }

        [Test]
        public void LastDeltaSeq_ResetsWhenANewGenerationIsPublished()
        {
            var w = NewWriter();
            CompleteSimple(w);
            w.WriteDelta(new[] { GraphDeltaRecord.DeleteNode("host|x") });
            Assert.That(w.LastDeltaSeq, Is.EqualTo(1));

            var g = w.BeginGeneration();
            Assert.That(w.LastDeltaSeq, Is.EqualTo(1), "still the old generation until publish");
            g.Complete(Docs, Now);

            Assert.That(w.LastDeltaSeq, Is.EqualTo(0));
            Assert.That(w.WriteDelta(new[] { GraphDeltaRecord.DeleteNode("host|x") }), Is.EqualTo(1), "seq restarts in the new generation");
        }

        // ---- KG.5a audit fixes (F1, F3, F8) -------------------------------------------------------------

        [Test]
        public void Prune_HeldManifest_NeverLeavesManifestWithoutData_ThenRetries()
        {
            var w = NewWriter();
            CompleteSimple(w);                                  // gen-1
            var gen1 = Path.Combine(_root, "gen-1");
            var manifest1 = Path.Combine(gen1, GraphBatchFormat.ManifestFileName);
            var dataFiles = Directory.GetFiles(gen1, "nodes.*").Select(p => Path.GetFileName(p)!).ToArray();
            Assert.That(dataFiles, Is.Not.Empty);

            using (new FileStream(manifest1, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                CompleteSimple(w);                              // gen-2
                CompleteSimple(w);                              // gen-3: prune wants gen-1 gone, but cannot delete its manifest

                // opened without FileShare.Delete, so the manifest delete must have failed (audit N4: unconditional)
                Assert.That(File.Exists(manifest1), Is.True, "a held manifest cannot be deleted");
                foreach (var f in dataFiles)
                    Assert.That(File.Exists(Path.Combine(gen1, f)), Is.True, "manifest present, so data must be too: " + f);
                Assert.That(w.LastPruneError, Is.Not.Null);
            }

            w.Prune();
            Assert.That(Directory.Exists(gen1), Is.False, "retried on the next prune once the handle is released");
            Assert.That(w.LastPruneError, Is.Null);
        }

        [Test]
        public void LastDeltaSeq_NewInstanceOnSameRoot_ReportsHighestDeltaOfCurrentGeneration()
        {
            var a = NewWriter();
            CompleteSimple(a);
            a.WriteDelta(new[] { GraphDeltaRecord.DeleteNode("host|x") });
            a.WriteDelta(new[] { GraphDeltaRecord.DeleteNode("host|y") });
            Assert.That(a.LastDeltaSeq, Is.EqualTo(2));

            var b = NewWriter();
            Assert.That(b.LastDeltaSeq, Is.EqualTo(2));
            Assert.That(b.WriteDelta(new[] { GraphDeltaRecord.DeleteNode("host|z") }), Is.EqualTo(3));
            Assert.That(b.LastDeltaSeq, Is.EqualTo(3));
        }

        [Test]
        public void LastDeltaSeq_NewInstanceWithNoGeneration_IsZero()
        {
            Assert.That(NewWriter().LastDeltaSeq, Is.EqualTo(0));
        }

        // ---- KG.5a-fix2: poison only once I/O has started (audit N1, F1, F2) -----------------------------

        [Test]
        public void WriteNode_EncodeOrValidationFailure_DoesNotPoison_ValidWriteAndCompleteStillWork()
        {
            var w = NewWriter();
            var g = w.BeginGeneration();
            var badKey = Node("element", "host", "bad");
            badKey.Key = "wrong";

            Assert.Throws<GraphFormatException>(() => g.WriteNode(badKey, 1), "encode failure");
            Assert.Throws<GraphFormatException>(() => g.WriteNode(Node("no-such-kind", "host", "bad"), 2), "unknown kind");
            Assert.That(g.NodesWritten, Is.EqualTo(0));

            g.WriteNode(Node("element", "host", "ok1"), 3);
            g.Complete(Docs, Now);

            Assert.That(g.NodesWritten, Is.EqualTo(1));
            Assert.That(w.CurrentGeneration(), Is.EqualTo(1));
            var m = GraphBatchFormat.DecodeManifest(File.ReadAllText(Path.Combine(_root, "gen-1", "manifest.json")));
            Assert.That(m.NodeCounts["element"], Is.EqualTo(1));
            var lines = File.ReadAllText(Path.Combine(_root, "gen-1", "nodes.element.ndjson")).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            Assert.That(lines, Has.Length.EqualTo(1));
        }

        [Test]
        public void WriteEdge_EncodeOrValidationFailure_DoesNotPoison_ValidWriteAndCompleteStillWork()
        {
            var w = NewWriter();
            var g = w.BeginGeneration();

            Assert.Throws<GraphFormatException>(() => g.WriteEdge(new GraphEdge("nope", "a", "b"), "element", "document"), "encode failure");
            Assert.Throws<GraphFormatException>(() => g.WriteEdge(new GraphEdge("in-model", "a|b", "a|c"), "bogus", "document"), "unknown kind");
            Assert.That(g.EdgesWritten, Is.EqualTo(0));

            g.WriteEdge(new GraphEdge("in-model", "host|e1", "host|$document"), "element", "document");
            g.Complete(Docs, Now);

            Assert.That(g.EdgesWritten, Is.EqualTo(1));
            Assert.That(w.CurrentGeneration(), Is.EqualTo(1));
            var m = GraphBatchFormat.DecodeManifest(File.ReadAllText(Path.Combine(_root, "gen-1", "manifest.json")));
            Assert.That(m.EdgeCounts["edges.in-model.element.document.ndjson"], Is.EqualTo(1));
        }

        [Test]
        public void WriteNode_IoFailureDuringAppend_PoisonsTheWriter()
        {
            var w = NewWriter();
            var g = w.BeginGeneration();
            g.WriteNode(Node("element", "host", "ok1"), 1);
            // a squatter on the target name makes the CreateNew inside Append fail with an IOException
            File.WriteAllText(Path.Combine(_root, "gen-1", "nodes.level.ndjson"), "squatter");

            Assert.Throws<IOException>(() => g.WriteNode(Node("level", "host", "l1"), 2));

            Assert.That(g.NodesWritten, Is.EqualTo(1), "the failed write was not counted");
            Assert.Throws<InvalidOperationException>(() => g.WriteNode(Node("element", "host", "ok2"), 3));
            Assert.Throws<InvalidOperationException>(() => g.WriteEdge(new GraphEdge("in-model", "host|e1", "host|$document"), "element", "document"));
            Assert.Throws<InvalidOperationException>(() => g.Complete(Docs, Now));
            Assert.That(File.Exists(Path.Combine(_root, "gen-1", GraphBatchFormat.ManifestFileName)), Is.False);

            g.Abort();
            Assert.That(Directory.Exists(Path.Combine(_root, "gen-1")), Is.False, "Abort still cleans up");
            using (var next = w.BeginGeneration()) Assert.That(next, Is.Not.Null, "owner released the poisoned writer");
        }

        [Test]
        public void WriteEdge_IoFailureDuringAppend_PoisonsTheWriter()
        {
            var w = NewWriter();
            var g = w.BeginGeneration();
            g.WriteEdge(new GraphEdge("in-model", "host|e1", "host|$document"), "element", "document");
            File.WriteAllText(Path.Combine(_root, "gen-1", "edges.on-level.element.level.ndjson"), "squatter");

            Assert.Throws<IOException>(() => g.WriteEdge(new GraphEdge("on-level", "host|e1", "host|l1"), "element", "level"));

            Assert.That(g.EdgesWritten, Is.EqualTo(1), "the failed write was not counted");
            Assert.Throws<InvalidOperationException>(() => g.WriteEdge(new GraphEdge("in-model", "host|e2", "host|$document"), "element", "document"));
            Assert.Throws<InvalidOperationException>(() => g.WriteNode(Node("element", "host", "ok1"), 1));
            Assert.Throws<InvalidOperationException>(() => g.Complete(Docs, Now));
            Assert.That(File.Exists(Path.Combine(_root, "gen-1", GraphBatchFormat.ManifestFileName)), Is.False);

            g.Abort();
            Assert.That(Directory.Exists(Path.Combine(_root, "gen-1")), Is.False, "Abort still cleans up");
            using (var next = w.BeginGeneration()) Assert.That(next, Is.Not.Null, "owner released the poisoned writer");
        }

        [Test]
        public void Prune_HoldsTheOwnerLock_BeginGenerationWaitsAndItsDirectorySurvives()
        {
            var w = NewWriter();
            MakeCompleteGenOnDisk(1);
            MakeCompleteGenOnDisk(2);
            MakeCompleteGenOnDisk(3);

            var entered = new ManualResetEventSlim(false);
            var release = new ManualResetEventSlim(false);
            // the seam sits before the enumeration, after Prune read which generation the open writer protects
            w.BeforePruneEnumerate = _ =>
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(20));
            };

            GenerationWriter? opened = null;
            try
            {
                var prune = Task.Run(() => w.Prune());
                Assert.That(entered.Wait(TimeSpan.FromSeconds(10)), Is.True, "Prune reached the seam");

                var begin = Task.Run(() => w.BeginGeneration());
                Assert.That(begin.Wait(TimeSpan.FromMilliseconds(500)), Is.False, "BeginGeneration must wait while Prune holds the lock");

                release.Set();
                Assert.That(prune.Wait(TimeSpan.FromSeconds(10)), Is.True);
                Assert.That(begin.Wait(TimeSpan.FromSeconds(10)), Is.True);
                opened = begin.Result;

                Assert.That(opened.Generation, Is.EqualTo(4));
                Assert.That(Directory.Exists(Path.Combine(_root, "gen-4")), Is.True, "the new generation's directory was not pruned as stale");
                Assert.That(Directory.Exists(Path.Combine(_root, "gen-1")), Is.False, "the stale generation was pruned");
                Assert.That(w.LastPruneError, Is.Null);
            }
            finally
            {
                release.Set();
                if (opened != null) opened.Abort();
            }
        }
    }
}
