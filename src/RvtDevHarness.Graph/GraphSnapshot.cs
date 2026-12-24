using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using RvtDevHarness.Core.Graph;

namespace RvtDevHarness.Graph
{
    /// <summary>A snapshot read back by <see cref="GraphSnapshot.TryRead"/>.</summary>
    public sealed class SnapshotData
    {
        public SnapshotData(long generation, long lastDeltaSeq, string createdUtc, IReadOnlyList<GraphNode> nodes, IReadOnlyList<GraphEdge> edges)
        {
            Generation = generation;
            LastDeltaSeq = lastDeltaSeq;
            CreatedUtc = createdUtc;
            Nodes = nodes;
            Edges = edges;
        }

        public long Generation { get; }

        public long LastDeltaSeq { get; }

        public string CreatedUtc { get; }

        public IReadOnlyList<GraphNode> Nodes { get; }

        public IReadOnlyList<GraphEdge> Edges { get; }
    }

    /// <summary>
    /// The binary fast-start cache of one loaded generation (WP-KG.2b). It is only ever an optimisation: the
    /// NDJSON generation stays the source of truth, so <see cref="TryRead"/> never throws for bad data (it
    /// returns null and a reason) and checks every count and length against the bytes actually left in the
    /// file before allocating anything from it.
    ///
    /// Layout, little-endian, no compression: magic "RVGS"; int32 FormatVersion; int64 generation; int64
    /// lastDeltaSeq; string createdUtc; int64 nodeCount; int64 edgeCount; nodes; edges; string "END". A string
    /// is an int32 byte length followed by strict UTF-8 bytes. A node is key, kind, document, uid, name
    /// (strings); category and ifcClass (bool present + string); bbox (bool + 6 doubles); transform (bool + 16
    /// doubles); props (int32 n, then name, a tag byte 0 string / 1 long / 2 double / 3 bool, and the value). An
    /// edge is kind, from, to.
    /// </summary>
    public static class GraphSnapshot
    {
        public const int FormatVersion = 1;
        public const long MaxNodes = 50_000_000;
        public const long MaxEdges = 200_000_000;
        public const int MaxStringBytes = 1048576;

        private const string EndMarker = "END";
        private const int BufferSize = 65536;

        // Smallest possible encoded sizes, from the layout: a node is five 4-byte string lengths, the two
        // category/ifcClass flags, the bbox and transform flags and the 4-byte props count; an edge is three
        // 4-byte string lengths.
        private const long MinNodeBytes = 5 * 4 + 2 + 1 + 1 + 4;
        private const long MinEdgeBytes = 3 * 4;

        private static readonly byte[] Magic = { (byte)'R', (byte)'V', (byte)'G', (byte)'S' };
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        private const byte TagString = 0;
        private const byte TagLong = 1;
        private const byte TagDouble = 2;
        private const byte TagBool = 3;

        // ---- write -----------------------------------------------------------------------------------------

        /// <summary>Writes the snapshot to <c>path + ".tmp"</c>, then renames it over <paramref name="path"/>. Throws on IO errors or bad data.</summary>
        public static void Write(string path, long generation, long lastDeltaSeq, string createdUtc,
            IReadOnlyList<GraphNode> nodes, IReadOnlyList<GraphEdge> edges)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("path must not be empty", nameof(path));
            if (nodes is null) throw new ArgumentNullException(nameof(nodes));
            if (edges is null) throw new ArgumentNullException(nameof(edges));
            if (lastDeltaSeq != 0) throw new GraphFormatException("snapshot lastDeltaSeq must be 0");
            if (nodes.Count > MaxNodes) throw new GraphFormatException("too many nodes for a snapshot");
            if (edges.Count > MaxEdges) throw new GraphFormatException("too many edges for a snapshot");

            var tmp = path + ".tmp";
            try
            {
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize))
                {
                    using (var w = new BinaryWriter(fs, StrictUtf8, leaveOpen: true))
                    {
                        w.Write(Magic);
                        w.Write(FormatVersion);
                        w.Write(generation);
                        w.Write(lastDeltaSeq);
                        WriteString(w, createdUtc);
                        w.Write((long)nodes.Count);
                        w.Write((long)edges.Count);
                        for (var i = 0; i < nodes.Count; i++) WriteNode(w, nodes[i]);
                        for (var i = 0; i < edges.Count; i++) WriteEdge(w, edges[i]);
                        WriteString(w, EndMarker);
                        w.Flush();
                    }

                    fs.Flush(true);
                }

                File.Move(tmp, path, true);
            }
            catch (Exception)
            {
                try
                {
                    File.Delete(tmp);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }

                throw;
            }
        }

        private static void WriteString(BinaryWriter w, string? value)
        {
            if (value is null) throw new GraphFormatException("a snapshot string must not be null");
            byte[] bytes;
            try
            {
                bytes = StrictUtf8.GetBytes(value);
            }
            catch (EncoderFallbackException)
            {
                throw new GraphFormatException("a snapshot string is not valid UTF-16 text");
            }

            if (bytes.Length > MaxStringBytes)
                throw new GraphFormatException("a snapshot string is longer than " + MaxStringBytes.ToString(CultureInfo.InvariantCulture) + " bytes");
            w.Write(bytes.Length);
            w.Write(bytes);
        }

        private static void WriteOptionalString(BinaryWriter w, string? value)
        {
            w.Write(value != null);
            if (value != null) WriteString(w, value);
        }

        private static void WriteNode(BinaryWriter w, GraphNode node)
        {
            if (node is null) throw new GraphFormatException("a snapshot node must not be null");
            WriteString(w, node.Key);
            WriteString(w, node.Kind);
            WriteString(w, node.Document);
            WriteString(w, node.Uid);
            WriteString(w, node.Name);
            WriteOptionalString(w, node.Category);
            WriteOptionalString(w, node.IfcClass);

            var b = node.Bbox;
            w.Write(b != null);
            if (b != null)
            {
                w.Write(b.MinX);
                w.Write(b.MinY);
                w.Write(b.MinZ);
                w.Write(b.MaxX);
                w.Write(b.MaxY);
                w.Write(b.MaxZ);
            }

            var t = node.Transform;
            w.Write(t != null);
            if (t != null)
            {
                if (t.Length != 16) throw new GraphFormatException("'transform' must have exactly 16 numbers");
                for (var i = 0; i < 16; i++) w.Write(t[i]);
            }

            if (node.Props is null) throw new GraphFormatException("node 'props' must not be null");
            var keys = new List<string>();
            foreach (var kv in node.Props)
            {
                if (kv.Value != null) keys.Add(kv.Key); // null-valued props are not written, as in the NDJSON encoder
            }

            if (keys.Count > GraphLimits.MaxProps)
                throw new GraphFormatException("a node has more than " + GraphLimits.MaxProps.ToString(CultureInfo.InvariantCulture) + " props");
            keys.Sort(StringComparer.Ordinal);
            w.Write(keys.Count);
            foreach (var key in keys)
            {
                WriteString(w, key);
                switch (node.Props[key])
                {
                    case string s:
                        w.Write(TagString);
                        WriteString(w, s);
                        break;
                    case long l:
                        w.Write(TagLong);
                        w.Write(l);
                        break;
                    case int i:
                        w.Write(TagLong);
                        w.Write((long)i);
                        break;
                    case double d:
                        w.Write(TagDouble);
                        w.Write(d);
                        break;
                    case float f:
                        w.Write(TagDouble);
                        w.Write((double)f);
                        break;
                    case bool flag:
                        w.Write(TagBool);
                        w.Write(flag);
                        break;
                    default:
                        throw new GraphFormatException("prop '" + key + "' has unsupported type " + node.Props[key]!.GetType().FullName);
                }
            }
        }

        private static void WriteEdge(BinaryWriter w, GraphEdge edge)
        {
            if (edge is null) throw new GraphFormatException("a snapshot edge must not be null");
            WriteString(w, edge.Kind);
            WriteString(w, edge.From);
            WriteString(w, edge.To);
        }

        // ---- read ------------------------------------------------------------------------------------------

        /// <summary>
        /// Reads a snapshot, or returns null with <paramref name="reason"/> set when the file is missing, belongs to another
        /// generation or creation time, or is damaged in any way. Only cancellation escapes as an exception.
        /// </summary>
        public static SnapshotData? TryRead(string path, long expectedGeneration, string expectedCreatedUtc,
            out string? reason, CancellationToken ct = default)
        {
            reason = null;
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    reason = "missing";
                    return null;
                }

                return ReadCore(path, expectedGeneration, expectedCreatedUtc, ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (OutOfMemoryException)
            {
                throw;
            }
            catch (Exception ex)
            {
                reason = ex is Rejected ? ex.Message : ex.GetType().Name + ": " + ex.Message;
                return null;
            }
        }

        // A rule of the layout failed; the message is the reason.
        private sealed class Rejected : Exception
        {
            public Rejected(string message)
                : base(message)
            {
            }
        }

        private static SnapshotData ReadCore(string path, long expectedGeneration, string expectedCreatedUtc, CancellationToken ct)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, BufferSize, FileOptions.SequentialScan))
            using (var r = new BinaryReader(stream, StrictUtf8, leaveOpen: true))
            {
                // The length is read ONCE: asking a shared-access FileStream for it is a system call, and the
                // size checks below run for every string in the file.
                var fs = new Sized(stream, stream.Length);
                var magic = r.ReadBytes(Magic.Length);
                if (magic.Length != Magic.Length) throw new Rejected("truncated header");
                for (var i = 0; i < Magic.Length; i++)
                {
                    if (magic[i] != Magic[i]) throw new Rejected("bad magic");
                }

                var version = r.ReadInt32();
                if (version != FormatVersion) throw new Rejected("unsupported snapshot version " + version.ToString(CultureInfo.InvariantCulture));

                var generation = r.ReadInt64();
                if (generation != expectedGeneration) throw new Rejected("snapshot is for generation " + generation.ToString(CultureInfo.InvariantCulture));
                var lastDeltaSeq = r.ReadInt64();
                // Production always writes 0 (the deltas are replayed from their files); anything else is not ours.
                if (lastDeltaSeq != 0) throw new Rejected("lastDeltaSeq must be 0");
                var createdUtc = ReadString(r, fs);
                if (!string.Equals(createdUtc, expectedCreatedUtc, StringComparison.Ordinal)) throw new Rejected("snapshot is for another createdUtc");

                var nodeCount = r.ReadInt64();
                var edgeCount = r.ReadInt64();
                if (nodeCount < 0 || nodeCount > MaxNodes) throw new Rejected("node count out of range");
                if (edgeCount < 0 || edgeCount > MaxEdges) throw new Rejected("edge count out of range");
                if (nodeCount * MinNodeBytes + edgeCount * MinEdgeBytes > fs.Remaining)
                    throw new Rejected("counts do not fit in the file");

                // Grown normally: the count is plausible against the file size but not trusted for a capacity.
                var nodes = new List<GraphNode>();
                for (long i = 0; i < nodeCount; i++)
                {
                    if ((i & 1023) == 1023) ct.ThrowIfCancellationRequested();
                    nodes.Add(ReadNode(r, fs));
                }

                var edges = new List<GraphEdge>();
                for (long i = 0; i < edgeCount; i++)
                {
                    if ((i & 1023) == 1023) ct.ThrowIfCancellationRequested();
                    edges.Add(ReadEdge(r, fs));
                }

                if (!string.Equals(ReadString(r, fs), EndMarker, StringComparison.Ordinal)) throw new Rejected("missing end marker");
                if (fs.Remaining != 0) throw new Rejected("trailing bytes after the end marker");
                return new SnapshotData(generation, lastDeltaSeq, createdUtc, nodes, edges);
            }
        }

        // A stream and its length, taken once.
        private sealed class Sized
        {
            private readonly FileStream _stream;
            private readonly long _length;

            public Sized(FileStream stream, long length)
            {
                _stream = stream;
                _length = length;
            }

            public long Remaining => _length - _stream.Position;
        }

        private static string ReadString(BinaryReader r, Sized fs)
        {
            var length = r.ReadInt32();
            if (length < 0 || length > MaxStringBytes) throw new Rejected("string length out of range");
            if (length > fs.Remaining) throw new Rejected("string runs past the end of the file");
            var bytes = r.ReadBytes(length);
            if (bytes.Length != length) throw new EndOfStreamException();
            return StrictUtf8.GetString(bytes);
        }

        private static string? ReadOptionalString(BinaryReader r, Sized fs)
        {
            return ReadBool(r) ? ReadString(r, fs) : null;
        }

        private static bool ReadBool(BinaryReader r)
        {
            var b = r.ReadByte();
            if (b > 1) throw new Rejected("bad boolean byte");
            return b == 1;
        }

        private static double ReadFinite(BinaryReader r, string what)
        {
            var d = r.ReadDouble();
            if (double.IsNaN(d) || double.IsInfinity(d)) throw new Rejected(what + " is not finite");
            return d;
        }

        private static GraphNode ReadNode(BinaryReader r, Sized fs)
        {
            var node = new GraphNode();
            node.Key = ReadString(r, fs);
            var kind = ReadString(r, fs);
            if (!GraphNodeKinds.IsValid(kind)) throw new Rejected("unknown node kind");
            node.Kind = kind;
            node.Document = ReadString(r, fs);
            node.Uid = ReadString(r, fs);
            node.Name = ReadString(r, fs);
            if (node.Document.Length == 0 || node.Uid.Length == 0) throw new Rejected("empty document or uid");
            if (node.Document.IndexOf(GraphKeys.DocumentSeparator) >= 0) throw new Rejected("document contains the key separator");
            if (!string.Equals(node.Key, node.Document + GraphKeys.DocumentSeparator + node.Uid, StringComparison.Ordinal))
                throw new Rejected("node key does not equal document|uid");
            node.Category = ReadOptionalString(r, fs);
            node.IfcClass = ReadOptionalString(r, fs);

            if (ReadBool(r))
            {
                // the GraphBbox constructor refuses non-finite values (a GraphFormatException, which TryRead turns into null)
                node.Bbox = new GraphBbox(r.ReadDouble(), r.ReadDouble(), r.ReadDouble(), r.ReadDouble(), r.ReadDouble(), r.ReadDouble());
            }

            if (ReadBool(r))
            {
                if (!string.Equals(kind, GraphNodeKinds.LinkInstance, StringComparison.Ordinal))
                    throw new Rejected("transform on a node that is not a link-instance");
                var t = new double[16];
                for (var i = 0; i < 16; i++) t[i] = ReadFinite(r, "transform");
                node.Transform = t;
            }

            var propCount = r.ReadInt32();
            if (propCount < 0 || propCount > GraphLimits.MaxProps) throw new Rejected("prop count out of range");
            var props = new Dictionary<string, object?>();
            for (var i = 0; i < propCount; i++)
            {
                var name = ReadString(r, fs);
                if (name.Length == 0) throw new Rejected("empty prop name");
                var tag = r.ReadByte();
                object value;
                switch (tag)
                {
                    case TagString:
                        value = ReadString(r, fs);
                        if (((string)value).Length > GraphLimits.MaxPropString) throw new Rejected("prop string too long");
                        break;
                    case TagLong:
                        value = r.ReadInt64();
                        break;
                    case TagDouble:
                        value = ReadFinite(r, "prop");
                        break;
                    case TagBool:
                        value = ReadBool(r);
                        break;
                    default:
                        throw new Rejected("unknown prop tag");
                }

                if (!props.TryAdd(name, value)) throw new Rejected("duplicate prop name");
            }

            node.Props = props;
            return node;
        }

        private static GraphEdge ReadEdge(BinaryReader r, Sized fs)
        {
            var kind = ReadString(r, fs);
            if (!GraphEdgeKinds.IsValid(kind)) throw new Rejected("unknown edge kind");
            var from = ReadString(r, fs);
            var to = ReadString(r, fs);
            if (from.Length == 0 || to.Length == 0) throw new Rejected("edge endpoint is empty");
            return new GraphEdge(kind, from, to);
        }
    }
}
