using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Core.Graph
{
    // The model-graph batch layout (WP-KG.1): one NDJSON node file per node kind, one NDJSON edge file per
    // (edge kind, from kind, to kind), a one-line manifest, and optional delta files. Revit-free on purpose:
    // it is link-compiled into the unit tests and is meant to be linked by the future net8 graph project too,
    // so it uses plain classes (nothing that needs newer-framework language support) and the hand-written
    // JsonCodec from RvtDevHarness.Protocol. It performs no I/O: it only handles TextReaders and file NAMES.
    // Every refusal in this file is a GraphFormatException; nothing returns an error result.

    /// <summary>
    /// The single refusal mechanism of the batch format: bad input to an encoder, decoder, key helper or
    /// reader. <see cref="LineNumber"/> is the 1-based physical line in a stream, or 0 when not applicable.
    /// </summary>
    public sealed class GraphFormatException : FormatException
    {
        public GraphFormatException(string message, int lineNumber = 0)
            : base(lineNumber > 0 ? "line " + lineNumber.ToString(CultureInfo.InvariantCulture) + ": " + message : message)
        {
            LineNumber = lineNumber;
        }

        public int LineNumber { get; }
    }

    /// <summary>The closed list of node kinds (case-sensitive wire strings).</summary>
    public static class GraphNodeKinds
    {
        public const string Document = "document";
        public const string LinkInstance = "link-instance";
        public const string Level = "level";
        public const string Space = "space";
        public const string System = "system";
        public const string ElementType = "element-type";
        public const string Element = "element";
        public const string Connector = "connector";

        public static readonly IReadOnlyList<string> All = Array.AsReadOnly(new[]
        {
            Document, LinkInstance, Level, Space, System, ElementType, Element, Connector,
        });

        public static bool IsValid(string? kind)
        {
            if (kind is null) return false;
            for (var i = 0; i < All.Count; i++)
            {
                if (string.Equals(All[i], kind, StringComparison.Ordinal)) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// The closed list of edge kinds. Only the kind string is validated by this file; whether a given
    /// (edge kind, from kind, to kind) combination makes sense is the producer's concern.
    /// </summary>
    public static class GraphEdgeKinds
    {
        public const string InModel = "in-model";
        public const string InstanceOf = "instance-of";
        public const string OnLevel = "on-level";
        public const string HostedOn = "hosted-on";
        public const string InSpace = "in-space";
        public const string InSystem = "in-system";
        public const string HasConnector = "has-connector";
        public const string ConnectsTo = "connects-to";
        public const string LinksTo = "links-to";

        public static readonly IReadOnlyList<string> All = Array.AsReadOnly(new[]
        {
            InModel, InstanceOf, OnLevel, HostedOn, InSpace, InSystem, HasConnector, ConnectsTo, LinksTo,
        });

        public static bool IsValid(string? kind)
        {
            if (kind is null) return false;
            for (var i = 0; i < All.Count; i++)
            {
                if (string.Equals(All[i], kind, StringComparison.Ordinal)) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Node key rules. INVARIANT (enforced on encode and decode, every kind): a node's
    /// <c>Key == Document + "|" + Uid</c>. A connector's Uid is <c>ownerUid + "#" + id</c>, so its key is
    /// <c>ownerKey + "#" + id</c>; the document node has Uid <see cref="DocumentUid"/>. Document keys never
    /// contain <see cref="DocumentSeparator"/>; Revit UniqueIds contain neither separator.
    /// </summary>
    public static class GraphKeys
    {
        public const char DocumentSeparator = '|';
        public const char ConnectorSeparator = '#';
        public const string DocumentUid = "$document";

        public static string NodeKey(string documentKey, string uniqueId)
        {
            if (string.IsNullOrEmpty(documentKey))
                throw new GraphFormatException("document key must not be empty");
            if (documentKey.IndexOf(DocumentSeparator) >= 0)
                throw new GraphFormatException("document key must not contain '" + DocumentSeparator + "'");
            if (string.IsNullOrEmpty(uniqueId))
                throw new GraphFormatException("unique id must not be empty");
            return documentKey + DocumentSeparator + uniqueId;
        }

        public static string ConnectorUid(string ownerUid, long connectorId)
        {
            if (string.IsNullOrEmpty(ownerUid))
                throw new GraphFormatException("owner uid must not be empty");
            return ownerUid + ConnectorSeparator + connectorId.ToString(CultureInfo.InvariantCulture);
        }

        public static string ConnectorKey(string ownerKey, long connectorId)
        {
            if (string.IsNullOrEmpty(ownerKey))
                throw new GraphFormatException("owner key must not be empty");
            return ownerKey + ConnectorSeparator + connectorId.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Axis-aligned bounding box in metres, in the host/shared frame. All six values are finite.</summary>
    public sealed class GraphBbox
    {
        public GraphBbox(double minX, double minY, double minZ, double maxX, double maxY, double maxZ)
        {
            GraphBatchFormat.RequireFinite(minX, "bbox.minX");
            GraphBatchFormat.RequireFinite(minY, "bbox.minY");
            GraphBatchFormat.RequireFinite(minZ, "bbox.minZ");
            GraphBatchFormat.RequireFinite(maxX, "bbox.maxX");
            GraphBatchFormat.RequireFinite(maxY, "bbox.maxY");
            GraphBatchFormat.RequireFinite(maxZ, "bbox.maxZ");
            MinX = minX;
            MinY = minY;
            MinZ = minZ;
            MaxX = maxX;
            MaxY = maxY;
            MaxZ = maxZ;
        }

        public double MinX { get; set; }
        public double MinY { get; set; }
        public double MinZ { get; set; }
        public double MaxX { get; set; }
        public double MaxY { get; set; }
        public double MaxZ { get; set; }
    }

    /// <summary>Encoder caps on <see cref="GraphNode.Props"/>.</summary>
    public static class GraphLimits
    {
        public const int MaxProps = 256;
        public const int MaxPropString = 256;

        /// <summary>Most keys one <c>prune-children</c> record may keep (bounds the keep set built by the store).</summary>
        public const int MaxPruneKeep = 1024;

        /// <summary>Most records <c>DeltaPump</c> puts in one delta file; a pump with more is split across consecutive files at group boundaries.</summary>
        public const int MaxDeltaRecords = 50_000;
    }

    /// <summary>
    /// One graph node. Everything kind-specific (level elevation, system type, connector domain, family name,
    /// ...) goes in <see cref="Props"/>; their names are not validated here. <see cref="Transform"/> is legal
    /// only on a <c>link-instance</c>: exactly 16 finite doubles, row-major 4x4, translation in metres at
    /// m03, m13, m23.
    /// </summary>
    public sealed class GraphNode
    {
        public string Key { get; set; } = "";
        public string Kind { get; set; } = "";
        public string Document { get; set; } = "";
        public string Uid { get; set; } = "";
        public string Name { get; set; } = "";
        public string? Category { get; set; }
        public string? IfcClass { get; set; }
        public GraphBbox? Bbox { get; set; }
        public double[]? Transform { get; set; }
        public IDictionary<string, object?> Props { get; set; } = new Dictionary<string, object?>();
    }

    public sealed class GraphEdge
    {
        public GraphEdge(string kind, string from, string to)
        {
            Kind = kind;
            From = from;
            To = to;
        }

        public string Kind { get; }
        public string From { get; }
        public string To { get; }
    }

    public sealed class GraphDocumentInfo
    {
        public GraphDocumentInfo(string key, string title, bool isLink)
        {
            Key = key;
            Title = title;
            IsLink = isLink;
        }

        public string Key { get; }
        public string Title { get; }
        public bool IsLink { get; }
    }

    /// <summary>The one-line manifest of a generation directory.</summary>
    public sealed class GraphManifest
    {
        public const int CurrentFormatVersion = 1;

        public int FormatVersion { get; set; } = CurrentFormatVersion;
        public long Generation { get; set; }

        /// <summary>UTC timestamp string of the form <c>yyyy-MM-ddTHH:mm:ssZ</c> (see <see cref="FormatCreatedUtc"/>).</summary>
        public string CreatedUtc { get; set; } = "";

        public List<GraphDocumentInfo> Documents { get; set; } = new List<GraphDocumentInfo>();

        /// <summary>Key = node kind.</summary>
        public Dictionary<string, long> NodeCounts { get; set; } = new Dictionary<string, long>();

        /// <summary>Key = edge FILE NAME, e.g. <c>edges.in-model.element.document.ndjson</c>.</summary>
        public Dictionary<string, long> EdgeCounts { get; set; } = new Dictionary<string, long>();

        public static string FormatCreatedUtc(DateTime utc)
        {
            if (utc.Kind != DateTimeKind.Utc)
                throw new ArgumentException("DateTime must have Kind == Utc.", nameof(utc));
            return utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        }
    }

    public static class GraphDeltaOps
    {
        public const string UpsertNode = "upsert-node";
        public const string ReplaceOutEdges = "replace-out-edges";
        public const string DeleteNode = "delete-node";
        public const string ReplaceDocument = "replace-document";
        public const string PruneChildren = "prune-children";
    }

    /// <summary>One line of a delta file. Build with the five factories; which members are set depends on <see cref="Op"/>.</summary>
    public sealed class GraphDeltaRecord
    {
        private GraphDeltaRecord(string op)
        {
            Op = op;
        }

        public string Op { get; private set; }
        public GraphNode? Node { get; private set; }
        public string? Key { get; private set; }
        public string? From { get; private set; }
        public List<GraphEdge>? Edges { get; private set; }
        public string? Document { get; private set; }

        /// <summary>The kept descendant keys of a <c>prune-children</c> record (set only for that op; may be empty).</summary>
        public List<string>? Keep { get; private set; }

        public static GraphDeltaRecord UpsertNode(GraphNode node)
        {
            if (node is null) throw new ArgumentNullException(nameof(node));
            return new GraphDeltaRecord(GraphDeltaOps.UpsertNode) { Node = node };
        }

        public static GraphDeltaRecord ReplaceOutEdges(string from, IEnumerable<GraphEdge> edges)
        {
            if (string.IsNullOrEmpty(from)) throw new GraphFormatException("replace-out-edges: 'from' must not be empty");
            if (edges is null) throw new ArgumentNullException(nameof(edges));
            var list = new List<GraphEdge>();
            foreach (var edge in edges)
            {
                if (edge is null) throw new GraphFormatException("replace-out-edges: edge must not be null");
                if (!string.Equals(edge.From, from, StringComparison.Ordinal))
                    throw new GraphFormatException("replace-out-edges: edge from '" + edge.From + "' does not match '" + from + "'");
                list.Add(edge);
            }
            return new GraphDeltaRecord(GraphDeltaOps.ReplaceOutEdges) { From = from, Edges = list };
        }

        public static GraphDeltaRecord DeleteNode(string key)
        {
            if (string.IsNullOrEmpty(key)) throw new GraphFormatException("delete-node: 'key' must not be empty");
            return new GraphDeltaRecord(GraphDeltaOps.DeleteNode) { Key = key };
        }

        public static GraphDeltaRecord ReplaceDocument(string documentKey)
        {
            if (string.IsNullOrEmpty(documentKey)) throw new GraphFormatException("replace-document: 'document' must not be empty");
            return new GraphDeltaRecord(GraphDeltaOps.ReplaceDocument) { Document = documentKey };
        }

        /// <summary>
        /// Removes every descendant (<c>key + "#" + ...</c>) of <paramref name="key"/> that is not in
        /// <paramref name="keep"/>; the owner itself is never touched. <paramref name="keep"/> may be empty (remove every
        /// descendant); it is bounded by <see cref="GraphLimits.MaxPruneKeep"/>, every entry must be a descendant of
        /// <paramref name="key"/> and entries must be unique. Order is preserved.
        /// </summary>
        public static GraphDeltaRecord PruneChildren(string key, IReadOnlyList<string> keep)
        {
            if (string.IsNullOrEmpty(key)) throw new GraphFormatException("prune-children: 'key' must not be empty");
            if (keep is null) throw new ArgumentNullException(nameof(keep));
            var list = GraphBatchFormat.ValidatedKeep(key, keep);
            return new GraphDeltaRecord(GraphDeltaOps.PruneChildren) { Key = key, Keep = list };
        }
    }

    /// <summary>File-name helpers and the line codec of the batch layout.</summary>
    public static class GraphBatchFormat
    {
        public const string ManifestFileName = "manifest.json";
        public const int FormatVersion = 1;

        private const string GenPrefix = "gen-";
        private const string NodesPrefix = "nodes.";
        private const string DeltaPrefix = "delta-";
        private const string NdjsonSuffix = ".ndjson";
        private const string CreatedUtcFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";
        private const string NanOrInfinity = "NaN or Infinity is not allowed";

        // ---- file names ---------------------------------------------------------------------------------

        public static string GenerationDirName(long generation)
        {
            if (generation < 0) throw new ArgumentOutOfRangeException(nameof(generation));
            return GenPrefix + generation.ToString(CultureInfo.InvariantCulture);
        }

        public static bool TryParseGenerationDirName(string name, out long generation)
        {
            generation = 0;
            if (name is null || !name.StartsWith(GenPrefix, StringComparison.Ordinal)) return false;
            var digits = name.Substring(GenPrefix.Length);
            if (!IsCanonicalDigits(digits)) return false;
            return long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out generation);
        }

        public static string NodeFileName(string kind)
        {
            if (!GraphNodeKinds.IsValid(kind)) throw new GraphFormatException("unknown node kind '" + kind + "'");
            return NodesPrefix + kind + NdjsonSuffix;
        }

        public static bool TryParseNodeFileName(string name, out string kind)
        {
            kind = "";
            if (name is null) return false;
            if (name.Length <= NodesPrefix.Length + NdjsonSuffix.Length) return false;
            if (!name.StartsWith(NodesPrefix, StringComparison.Ordinal)) return false;
            if (!name.EndsWith(NdjsonSuffix, StringComparison.Ordinal)) return false;
            var middle = name.Substring(NodesPrefix.Length, name.Length - NodesPrefix.Length - NdjsonSuffix.Length);
            if (!GraphNodeKinds.IsValid(middle)) return false;
            kind = middle;
            return true;
        }

        public static string EdgeFileName(string edgeKind, string fromKind, string toKind)
        {
            if (!GraphEdgeKinds.IsValid(edgeKind)) throw new GraphFormatException("unknown edge kind '" + edgeKind + "'");
            if (!GraphNodeKinds.IsValid(fromKind)) throw new GraphFormatException("unknown node kind '" + fromKind + "'");
            if (!GraphNodeKinds.IsValid(toKind)) throw new GraphFormatException("unknown node kind '" + toKind + "'");
            return "edges." + edgeKind + "." + fromKind + "." + toKind + NdjsonSuffix;
        }

        public static bool TryParseEdgeFileName(string name, out string edgeKind, out string fromKind, out string toKind)
        {
            edgeKind = "";
            fromKind = "";
            toKind = "";
            if (name is null) return false;
            var parts = name.Split('.');
            if (parts.Length != 5) return false;
            if (!string.Equals(parts[0], "edges", StringComparison.Ordinal)) return false;
            if (!string.Equals(parts[4], "ndjson", StringComparison.Ordinal)) return false;
            if (!GraphEdgeKinds.IsValid(parts[1])) return false;
            if (!GraphNodeKinds.IsValid(parts[2])) return false;
            if (!GraphNodeKinds.IsValid(parts[3])) return false;
            edgeKind = parts[1];
            fromKind = parts[2];
            toKind = parts[3];
            return true;
        }

        public static string DeltaFileName(long seq)
        {
            if (seq < 0 || seq > 99999999) throw new ArgumentOutOfRangeException(nameof(seq));
            return DeltaPrefix + seq.ToString("D8", CultureInfo.InvariantCulture) + NdjsonSuffix;
        }

        public static bool TryParseDeltaFileName(string name, out long seq)
        {
            seq = 0;
            if (name is null) return false;
            if (name.Length != DeltaPrefix.Length + 8 + NdjsonSuffix.Length) return false;
            if (!name.StartsWith(DeltaPrefix, StringComparison.Ordinal)) return false;
            if (!name.EndsWith(NdjsonSuffix, StringComparison.Ordinal)) return false;
            var digits = name.Substring(DeltaPrefix.Length, 8);
            for (var i = 0; i < digits.Length; i++)
            {
                if (digits[i] < '0' || digits[i] > '9') return false;
            }
            return long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out seq);
        }

        private static bool IsCanonicalDigits(string digits)
        {
            if (digits.Length == 0) return false;
            for (var i = 0; i < digits.Length; i++)
            {
                if (digits[i] < '0' || digits[i] > '9') return false;
            }
            return digits.Length == 1 || digits[0] != '0';
        }

        // ---- encoders -----------------------------------------------------------------------------------

        public static string EncodeNode(GraphNode node)
        {
            return Serialize(NodeToObject(node));
        }

        public static string EncodeEdge(GraphEdge edge)
        {
            return Serialize(EdgeToObject(edge));
        }

        public static string EncodeDelta(GraphDeltaRecord rec)
        {
            if (rec is null) throw new ArgumentNullException(nameof(rec));
            var obj = new Dictionary<string, object?>();
            switch (rec.Op)
            {
                case GraphDeltaOps.UpsertNode:
                    obj["op"] = rec.Op;
                    if (rec.Node is null) throw new GraphFormatException("upsert-node: node is missing");
                    foreach (var kv in NodeToObject(rec.Node))
                    {
                        obj[kv.Key] = kv.Value;
                    }
                    break;
                case GraphDeltaOps.ReplaceOutEdges:
                    obj["op"] = rec.Op;
                    if (string.IsNullOrEmpty(rec.From)) throw new GraphFormatException("replace-out-edges: 'from' must not be empty");
                    obj["from"] = rec.From;
                    if (rec.Edges is null) throw new GraphFormatException("replace-out-edges: edges are missing");
                    var edges = new List<object?>();
                    foreach (var edge in rec.Edges)
                    {
                        if (edge is null) throw new GraphFormatException("replace-out-edges: edge must not be null");
                        if (!string.Equals(edge.From, rec.From, StringComparison.Ordinal))
                            throw new GraphFormatException("replace-out-edges: edge from '" + edge.From + "' does not match '" + rec.From + "'");
                        edges.Add(EdgeToObject(edge));
                    }
                    obj["edges"] = edges;
                    break;
                case GraphDeltaOps.DeleteNode:
                    obj["op"] = rec.Op;
                    if (string.IsNullOrEmpty(rec.Key)) throw new GraphFormatException("delete-node: 'key' must not be empty");
                    obj["key"] = rec.Key;
                    break;
                case GraphDeltaOps.ReplaceDocument:
                    obj["op"] = rec.Op;
                    if (string.IsNullOrEmpty(rec.Document)) throw new GraphFormatException("replace-document: 'document' must not be empty");
                    obj["document"] = rec.Document;
                    break;
                case GraphDeltaOps.PruneChildren:
                {
                    obj["op"] = rec.Op;
                    if (string.IsNullOrEmpty(rec.Key)) throw new GraphFormatException("prune-children: 'key' must not be empty");
                    if (rec.Keep is null) throw new GraphFormatException("prune-children: 'keep' is missing");
                    var keepChecked = ValidatedKeep(rec.Key, rec.Keep);
                    obj["key"] = rec.Key;
                    var keepOut = new List<object?>(keepChecked.Count);
                    foreach (var k in keepChecked)
                    {
                        keepOut.Add(k);
                    }
                    obj["keep"] = keepOut;
                    break;
                }
                default:
                    throw new GraphFormatException("unknown op '" + rec.Op + "'");
            }
            return Serialize(obj);
        }

        /// <summary>
        /// The one place the <c>prune-children</c> keep rules live (factory and encoder share it): at most
        /// <see cref="GraphLimits.MaxPruneKeep"/> entries, each non-empty, each a strict descendant of
        /// <paramref name="key"/> (starts with <c>key + "#"</c> and is longer; ordinal, the store's cascade rule),
        /// no duplicates. Returns a fresh list in the given order.
        /// </summary>
        internal static List<string> ValidatedKeep(string key, IReadOnlyList<string> keep)
        {
            if (keep.Count > GraphLimits.MaxPruneKeep)
                throw new GraphFormatException("prune-children: 'keep' has more than " + GraphLimits.MaxPruneKeep.ToString(CultureInfo.InvariantCulture) + " entries");
            var prefix = key + GraphKeys.ConnectorSeparator;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var list = new List<string>(keep.Count);
            for (var i = 0; i < keep.Count; i++)
            {
                var k = keep[i];
                if (string.IsNullOrEmpty(k)) throw new GraphFormatException("prune-children: keep entry must not be empty");
                if (!k.StartsWith(prefix, StringComparison.Ordinal) || k.Length == prefix.Length)
                    throw new GraphFormatException("prune-children: keep entry '" + k + "' is not a descendant of '" + key + "'");
                if (!seen.Add(k)) throw new GraphFormatException("prune-children: duplicate keep entry '" + k + "'");
                list.Add(k);
            }
            return list;
        }

        public static string EncodeManifest(GraphManifest m)
        {
            if (m is null) throw new ArgumentNullException(nameof(m));
            if (m.FormatVersion != FormatVersion)
                throw new GraphFormatException("unsupported formatVersion " + m.FormatVersion.ToString(CultureInfo.InvariantCulture));
            if (m.Generation < 0) throw new GraphFormatException("generation must be >= 0");
            if (!IsValidCreatedUtc(m.CreatedUtc))
                throw new GraphFormatException("createdUtc must match " + CreatedUtcFormat);
            if (m.Documents is null) throw new GraphFormatException("documents must not be null");
            if (m.NodeCounts is null) throw new GraphFormatException("nodeCounts must not be null");
            if (m.EdgeCounts is null) throw new GraphFormatException("edgeCounts must not be null");

            var docs = new List<object?>();
            foreach (var doc in m.Documents)
            {
                if (doc is null) throw new GraphFormatException("document entry must not be null");
                if (string.IsNullOrEmpty(doc.Key)) throw new GraphFormatException("document key must not be empty");
                if (doc.Title is null) throw new GraphFormatException("document title must not be null");
                var d = new Dictionary<string, object?>();
                d["key"] = doc.Key;
                d["title"] = doc.Title;
                d["isLink"] = doc.IsLink;
                docs.Add(d);
            }

            var nodeCounts = new Dictionary<string, object?>();
            var nodeKeys = new List<string>(m.NodeCounts.Keys);
            nodeKeys.Sort(StringComparer.Ordinal);
            foreach (var k in nodeKeys)
            {
                if (!GraphNodeKinds.IsValid(k)) throw new GraphFormatException("unknown node kind '" + k + "' in nodeCounts");
                if (m.NodeCounts[k] < 0) throw new GraphFormatException("count for '" + k + "' must be >= 0");
                nodeCounts[k] = m.NodeCounts[k];
            }

            var edgeCounts = new Dictionary<string, object?>();
            var edgeKeys = new List<string>(m.EdgeCounts.Keys);
            edgeKeys.Sort(StringComparer.Ordinal);
            foreach (var k in edgeKeys)
            {
                string e, f, t;
                if (!TryParseEdgeFileName(k, out e, out f, out t))
                    throw new GraphFormatException("'" + k + "' in edgeCounts is not an edge file name");
                if (m.EdgeCounts[k] < 0) throw new GraphFormatException("count for '" + k + "' must be >= 0");
                edgeCounts[k] = m.EdgeCounts[k];
            }

            var obj = new Dictionary<string, object?>();
            obj["formatVersion"] = (long)m.FormatVersion;
            obj["generation"] = m.Generation;
            obj["createdUtc"] = m.CreatedUtc;
            obj["documents"] = docs;
            obj["nodeCounts"] = nodeCounts;
            obj["edgeCounts"] = edgeCounts;
            return Serialize(obj);
        }

        private static string Serialize(object? value)
        {
            try
            {
                return JsonCodec.Serialize(value);
            }
            catch (GraphFormatException)
            {
                throw;
            }
            catch (FormatException ex)
            {
                throw new GraphFormatException(ex.Message);
            }
        }

        private static Dictionary<string, object?> EdgeToObject(GraphEdge edge)
        {
            if (edge is null) throw new ArgumentNullException(nameof(edge));
            if (!GraphEdgeKinds.IsValid(edge.Kind)) throw new GraphFormatException("unknown edge kind '" + edge.Kind + "'");
            if (string.IsNullOrEmpty(edge.From)) throw new GraphFormatException("edge 'from' must not be empty");
            if (string.IsNullOrEmpty(edge.To)) throw new GraphFormatException("edge 'to' must not be empty");
            var obj = new Dictionary<string, object?>();
            obj["kind"] = edge.Kind;
            obj["from"] = edge.From;
            obj["to"] = edge.To;
            return obj;
        }

        private static Dictionary<string, object?> NodeToObject(GraphNode node)
        {
            if (node is null) throw new ArgumentNullException(nameof(node));
            if (!GraphNodeKinds.IsValid(node.Kind)) throw new GraphFormatException("unknown node kind '" + node.Kind + "'");
            if (string.IsNullOrEmpty(node.Document)) throw new GraphFormatException("node 'document' must not be empty");
            if (node.Document.IndexOf(GraphKeys.DocumentSeparator) >= 0)
                throw new GraphFormatException("node 'document' must not contain '" + GraphKeys.DocumentSeparator + "'");
            if (string.IsNullOrEmpty(node.Uid)) throw new GraphFormatException("node 'uid' must not be empty");
            if (!string.Equals(node.Key, node.Document + GraphKeys.DocumentSeparator + node.Uid, StringComparison.Ordinal))
                throw new GraphFormatException("node key '" + node.Key + "' must equal document + '|' + uid");
            if (node.Name is null) throw new GraphFormatException("node 'name' must not be null");
            if (node.Props is null) throw new GraphFormatException("node 'props' must not be null");

            var obj = new Dictionary<string, object?>();
            obj["key"] = node.Key;
            obj["kind"] = node.Kind;
            obj["document"] = node.Document;
            obj["uid"] = node.Uid;
            obj["name"] = node.Name;
            obj["category"] = node.Category;
            obj["ifcClass"] = node.IfcClass;

            if (node.Bbox is null)
            {
                obj["bbox"] = null;
            }
            else
            {
                var b = node.Bbox;
                RequireFinite(b.MinX, "bbox.minX");
                RequireFinite(b.MinY, "bbox.minY");
                RequireFinite(b.MinZ, "bbox.minZ");
                RequireFinite(b.MaxX, "bbox.maxX");
                RequireFinite(b.MaxY, "bbox.maxY");
                RequireFinite(b.MaxZ, "bbox.maxZ");
                var bb = new Dictionary<string, object?>();
                bb["minX"] = b.MinX;
                bb["minY"] = b.MinY;
                bb["minZ"] = b.MinZ;
                bb["maxX"] = b.MaxX;
                bb["maxY"] = b.MaxY;
                bb["maxZ"] = b.MaxZ;
                obj["bbox"] = bb;
            }

            if (node.Transform != null)
            {
                if (!string.Equals(node.Kind, GraphNodeKinds.LinkInstance, StringComparison.Ordinal))
                    throw new GraphFormatException("'transform' is only allowed on a link-instance node");
                if (node.Transform.Length != 16)
                    throw new GraphFormatException("'transform' must have exactly 16 numbers");
                var t = new List<object?>(16);
                for (var i = 0; i < node.Transform.Length; i++)
                {
                    RequireFinite(node.Transform[i], "transform[" + i.ToString(CultureInfo.InvariantCulture) + "]");
                    t.Add(node.Transform[i]);
                }
                obj["transform"] = t;
            }

            obj["props"] = PropsToObject(node.Props);
            return obj;
        }

        private static Dictionary<string, object?> PropsToObject(IDictionary<string, object?> props)
        {
            var keys = new List<string>(props.Keys);
            keys.Sort(StringComparer.Ordinal);

            var result = new Dictionary<string, object?>();
            foreach (var key in keys)
            {
                if (key.Length == 0) throw new GraphFormatException("prop key must not be empty");
                var value = props[key];
                if (value is null) continue; // null values are dropped

                object converted;
                switch (value)
                {
                    case string s:
                        converted = TruncateProp(s);
                        break;
                    case long l:
                        converted = l;
                        break;
                    case int i:
                        converted = (long)i;
                        break;
                    case double d:
                        RequireFinite(d, "prop '" + key + "'");
                        converted = d;
                        break;
                    case float f:
                        RequireFinite(f, "prop '" + key + "'");
                        converted = (double)f;
                        break;
                    case bool b:
                        converted = b;
                        break;
                    default:
                        throw new GraphFormatException("prop '" + key + "' has unsupported type " + value.GetType().FullName);
                }

                // Cap 1: only the first MaxProps entries in ordinal key order are written.
                if (result.Count < GraphLimits.MaxProps)
                {
                    result[key] = converted;
                }
            }
            return result;
        }

        private static string TruncateProp(string s)
        {
            if (s.Length <= GraphLimits.MaxPropString) return s;
            var n = GraphLimits.MaxPropString;
            // never leave a lone high surrogate at the cut
            if (char.IsHighSurrogate(s[n - 1])) n--;
            return s.Substring(0, n);
        }

        internal static void RequireFinite(double value, string what)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                throw new GraphFormatException(what + ": " + NanOrInfinity);
        }

        private static bool IsValidCreatedUtc(string? s)
        {
            if (s is null) return false;
            DateTime parsed;
            return DateTime.TryParseExact(
                s,
                CreatedUtcFormat,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out parsed);
        }

        // ---- decoders -----------------------------------------------------------------------------------

        public static GraphNode DecodeNode(string line)
        {
            return ObjectToNode(ParseObject(line));
        }

        public static GraphEdge DecodeEdge(string line)
        {
            return ObjectToEdge(ParseObject(line));
        }

        public static GraphDeltaRecord DecodeDelta(string line)
        {
            var obj = ParseObject(line);
            var op = RequireString(obj, "op", false);
            switch (op)
            {
                case GraphDeltaOps.UpsertNode:
                    return GraphDeltaRecord.UpsertNode(ObjectToNode(obj));
                case GraphDeltaOps.ReplaceOutEdges:
                {
                    var from = RequireString(obj, "from", false);
                    object? rawEdges;
                    if (!obj.TryGetValue("edges", out rawEdges) || rawEdges is null)
                        throw new GraphFormatException("missing 'edges'");
                    var list = rawEdges as List<object?>;
                    if (list is null) throw new GraphFormatException("'edges' must be an array");
                    var edges = new List<GraphEdge>(list.Count);
                    foreach (var item in list)
                    {
                        var eo = item as Dictionary<string, object?>;
                        if (eo is null) throw new GraphFormatException("'edges' entries must be objects");
                        edges.Add(ObjectToEdge(eo));
                    }
                    // the factory refuses an edge whose From differs from the op's from
                    return GraphDeltaRecord.ReplaceOutEdges(from, edges);
                }
                case GraphDeltaOps.DeleteNode:
                    return GraphDeltaRecord.DeleteNode(RequireString(obj, "key", false));
                case GraphDeltaOps.ReplaceDocument:
                    return GraphDeltaRecord.ReplaceDocument(RequireString(obj, "document", false));
                case GraphDeltaOps.PruneChildren:
                {
                    var key = RequireString(obj, "key", false);
                    object? rawKeep;
                    if (!obj.TryGetValue("keep", out rawKeep) || rawKeep is null)
                        throw new GraphFormatException("missing 'keep'");
                    var keepRaw = rawKeep as List<object?>;
                    if (keepRaw is null) throw new GraphFormatException("'keep' must be an array");
                    var keepList = new List<string>(keepRaw.Count);
                    foreach (var item in keepRaw)
                    {
                        var ks = item as string;
                        if (ks is null) throw new GraphFormatException("'keep' entries must be strings");
                        keepList.Add(ks);
                    }
                    // the factory enforces the cap, the descendant rule and uniqueness
                    return GraphDeltaRecord.PruneChildren(key, keepList);
                }
                default:
                    throw new GraphFormatException("unknown op '" + op + "'");
            }
        }

        public static GraphManifest DecodeManifest(string json)
        {
            var obj = ParseObject(json);

            object? rawVersion;
            if (!obj.TryGetValue("formatVersion", out rawVersion) || rawVersion is null)
                throw new GraphFormatException("missing 'formatVersion'");
            if (!(rawVersion is long))
                throw new GraphFormatException("'formatVersion' must be an integer");
            if ((long)rawVersion != FormatVersion)
                throw new GraphFormatException(
                    "unsupported formatVersion " + ((long)rawVersion).ToString(CultureInfo.InvariantCulture)
                    + " (expected " + FormatVersion.ToString(CultureInfo.InvariantCulture) + ")");

            var m = new GraphManifest();
            m.FormatVersion = FormatVersion;

            object? rawGen;
            if (!obj.TryGetValue("generation", out rawGen) || rawGen is null)
                throw new GraphFormatException("missing 'generation'");
            if (!(rawGen is long) || (long)rawGen < 0)
                throw new GraphFormatException("'generation' must be an integer >= 0");
            m.Generation = (long)rawGen;

            var created = RequireString(obj, "createdUtc", false);
            if (!IsValidCreatedUtc(created))
                throw new GraphFormatException("'createdUtc' must match " + CreatedUtcFormat);
            m.CreatedUtc = created;

            object? rawDocs;
            if (!obj.TryGetValue("documents", out rawDocs) || rawDocs is null)
                throw new GraphFormatException("missing 'documents'");
            var docList = rawDocs as List<object?>;
            if (docList is null) throw new GraphFormatException("'documents' must be an array");
            foreach (var item in docList)
            {
                var d = item as Dictionary<string, object?>;
                if (d is null) throw new GraphFormatException("'documents' entries must be objects");
                var key = RequireString(d, "key", false);
                var title = RequireString(d, "title", true);
                object? rawLink;
                if (!d.TryGetValue("isLink", out rawLink) || rawLink is null)
                    throw new GraphFormatException("missing 'isLink'");
                if (!(rawLink is bool)) throw new GraphFormatException("'isLink' must be a boolean");
                m.Documents.Add(new GraphDocumentInfo(key, title, (bool)rawLink));
            }

            foreach (var kv in RequireObject(obj, "nodeCounts"))
            {
                if (!GraphNodeKinds.IsValid(kv.Key))
                    throw new GraphFormatException("unknown node kind '" + kv.Key + "' in 'nodeCounts'");
                m.NodeCounts[kv.Key] = RequireCount(kv.Value, kv.Key);
            }

            foreach (var kv in RequireObject(obj, "edgeCounts"))
            {
                string e, f, t;
                if (!TryParseEdgeFileName(kv.Key, out e, out f, out t))
                    throw new GraphFormatException("'" + kv.Key + "' in 'edgeCounts' is not an edge file name");
                m.EdgeCounts[kv.Key] = RequireCount(kv.Value, kv.Key);
            }

            return m;
        }

        private static long RequireCount(object? value, string name)
        {
            if (!(value is long) || (long)value < 0)
                throw new GraphFormatException("count for '" + name + "' must be an integer >= 0");
            return (long)value;
        }

        private static Dictionary<string, object?> ParseObject(string line)
        {
            if (line is null) throw new GraphFormatException("input line is null");
            object? parsed;
            try
            {
                parsed = JsonCodec.Parse(line);
            }
            catch (OverflowException ex)
            {
                throw new GraphFormatException("number out of range (" + NanOrInfinity + "): " + ex.Message);
            }
            catch (FormatException ex)
            {
                throw new GraphFormatException(ex.Message);
            }
            var obj = parsed as Dictionary<string, object?>;
            if (obj is null) throw new GraphFormatException("expected a JSON object");
            return obj;
        }

        private static GraphEdge ObjectToEdge(Dictionary<string, object?> obj)
        {
            var kind = RequireString(obj, "kind", false);
            if (!GraphEdgeKinds.IsValid(kind)) throw new GraphFormatException("unknown edge kind '" + kind + "'");
            var from = RequireString(obj, "from", false);
            var to = RequireString(obj, "to", false);
            return new GraphEdge(kind, from, to);
        }

        private static GraphNode ObjectToNode(Dictionary<string, object?> obj)
        {
            var node = new GraphNode();
            node.Key = RequireString(obj, "key", false);

            object? rawKind;
            if (!obj.TryGetValue("kind", out rawKind) || rawKind is null) throw new GraphFormatException("missing 'kind'");
            var kind = rawKind as string;
            if (kind is null) throw new GraphFormatException("'kind' must be a string");
            if (!GraphNodeKinds.IsValid(kind)) throw new GraphFormatException("unknown node kind '" + kind + "'");
            node.Kind = kind;

            node.Document = RequireString(obj, "document", false);
            if (node.Document.IndexOf(GraphKeys.DocumentSeparator) >= 0)
                throw new GraphFormatException("'document' must not contain '" + GraphKeys.DocumentSeparator + "'");
            node.Uid = RequireString(obj, "uid", false);
            node.Name = RequireString(obj, "name", true);
            if (!string.Equals(node.Key, node.Document + GraphKeys.DocumentSeparator + node.Uid, StringComparison.Ordinal))
                throw new GraphFormatException("key '" + node.Key + "' must equal document + '|' + uid");

            node.Category = OptionalString(obj, "category");
            node.IfcClass = OptionalString(obj, "ifcClass");

            object? rawBbox;
            if (obj.TryGetValue("bbox", out rawBbox) && rawBbox != null)
            {
                var bo = rawBbox as Dictionary<string, object?>;
                if (bo is null) throw new GraphFormatException("'bbox' must be an object or null");
                node.Bbox = new GraphBbox(
                    RequireNumber(bo, "minX", "bbox.minX"),
                    RequireNumber(bo, "minY", "bbox.minY"),
                    RequireNumber(bo, "minZ", "bbox.minZ"),
                    RequireNumber(bo, "maxX", "bbox.maxX"),
                    RequireNumber(bo, "maxY", "bbox.maxY"),
                    RequireNumber(bo, "maxZ", "bbox.maxZ"));
            }

            object? rawTransform;
            if (obj.TryGetValue("transform", out rawTransform) && rawTransform != null)
            {
                if (!string.Equals(kind, GraphNodeKinds.LinkInstance, StringComparison.Ordinal))
                    throw new GraphFormatException("'transform' is only allowed on a link-instance node");
                var list = rawTransform as List<object?>;
                if (list is null) throw new GraphFormatException("'transform' must be an array");
                if (list.Count != 16) throw new GraphFormatException("'transform' must have exactly 16 numbers");
                var t = new double[16];
                for (var i = 0; i < 16; i++)
                {
                    t[i] = ToFinite(list[i], "transform[" + i.ToString(CultureInfo.InvariantCulture) + "]");
                }
                node.Transform = t;
            }

            object? rawProps;
            if (obj.TryGetValue("props", out rawProps))
            {
                var po = rawProps as Dictionary<string, object?>;
                if (po is null) throw new GraphFormatException("'props' must be an object");
                if (po.Count > GraphLimits.MaxProps)
                    throw new GraphFormatException("'props' has more than " + GraphLimits.MaxProps.ToString(CultureInfo.InvariantCulture) + " entries");
                var props = new Dictionary<string, object?>();
                foreach (var kv in po)
                {
                    if (kv.Key.Length == 0) throw new GraphFormatException("prop key must not be empty");
                    var v = kv.Value;
                    if (v is string s)
                    {
                        if (s.Length > GraphLimits.MaxPropString)
                            throw new GraphFormatException("prop '" + kv.Key + "' is longer than " + GraphLimits.MaxPropString.ToString(CultureInfo.InvariantCulture));
                        props[kv.Key] = s;
                    }
                    else if (v is long l)
                    {
                        props[kv.Key] = l;
                    }
                    else if (v is double d)
                    {
                        RequireFinite(d, "prop '" + kv.Key + "'");
                        props[kv.Key] = d;
                    }
                    else if (v is bool b)
                    {
                        props[kv.Key] = b;
                    }
                    else
                    {
                        throw new GraphFormatException("prop '" + kv.Key + "' must be a string, number or boolean");
                    }
                }
                node.Props = props;
            }

            return node;
        }

        private static string RequireString(Dictionary<string, object?> obj, string field, bool allowEmpty)
        {
            object? raw;
            if (!obj.TryGetValue(field, out raw) || raw is null) throw new GraphFormatException("missing '" + field + "'");
            var s = raw as string;
            if (s is null) throw new GraphFormatException("'" + field + "' must be a string");
            if (!allowEmpty && s.Length == 0) throw new GraphFormatException("'" + field + "' must not be empty");
            return s;
        }

        private static string? OptionalString(Dictionary<string, object?> obj, string field)
        {
            object? raw;
            if (!obj.TryGetValue(field, out raw) || raw is null) return null;
            var s = raw as string;
            if (s is null) throw new GraphFormatException("'" + field + "' must be a string or null");
            return s;
        }

        private static Dictionary<string, object?> RequireObject(Dictionary<string, object?> obj, string field)
        {
            object? raw;
            if (!obj.TryGetValue(field, out raw) || raw is null) throw new GraphFormatException("missing '" + field + "'");
            var o = raw as Dictionary<string, object?>;
            if (o is null) throw new GraphFormatException("'" + field + "' must be an object");
            return o;
        }

        private static double RequireNumber(Dictionary<string, object?> obj, string field, string what)
        {
            object? raw;
            if (!obj.TryGetValue(field, out raw) || raw is null) throw new GraphFormatException("missing '" + what + "'");
            return ToFinite(raw, what);
        }

        private static double ToFinite(object? raw, string what)
        {
            double d;
            if (raw is long l) d = l;
            else if (raw is double dd) d = dd;
            else throw new GraphFormatException("'" + what + "' must be a number");
            RequireFinite(d, what);
            return d;
        }
    }

    /// <summary>
    /// Lazy line readers over a caller-owned <see cref="TextReader"/> (never disposed here). Blank lines are
    /// skipped; a bad line is rethrown as a <see cref="GraphFormatException"/> carrying its 1-based physical
    /// line number (blank lines count).
    /// </summary>
    public static class GraphBatchReader
    {
        public static IEnumerable<GraphNode> ReadNodes(TextReader reader)
        {
            if (reader is null) throw new ArgumentNullException(nameof(reader));
            return ReadLines(reader, GraphBatchFormat.DecodeNode);
        }

        public static IEnumerable<GraphEdge> ReadEdges(TextReader reader, string? expectedEdgeKind = null)
        {
            if (reader is null) throw new ArgumentNullException(nameof(reader));
            return ReadLines(reader, line =>
            {
                var edge = GraphBatchFormat.DecodeEdge(line);
                if (expectedEdgeKind != null && !string.Equals(edge.Kind, expectedEdgeKind, StringComparison.Ordinal))
                    throw new GraphFormatException("edge kind '" + edge.Kind + "' does not match the expected '" + expectedEdgeKind + "'");
                return edge;
            });
        }

        public static IEnumerable<GraphDeltaRecord> ReadDeltas(TextReader reader)
        {
            if (reader is null) throw new ArgumentNullException(nameof(reader));
            return ReadLines(reader, GraphBatchFormat.DecodeDelta);
        }

        private static IEnumerable<T> ReadLines<T>(TextReader reader, Func<string, T> decode)
        {
            var number = 0;
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                number++;
                if (string.IsNullOrWhiteSpace(line)) continue;
                T item;
                try
                {
                    item = decode(line);
                }
                catch (GraphFormatException inner)
                {
                    throw new GraphFormatException(inner.Message, number);
                }
                yield return item;
            }
        }
    }
}
