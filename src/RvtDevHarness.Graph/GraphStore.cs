using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using RvtDevHarness.Core.Graph;

namespace RvtDevHarness.Graph
{
    public enum EdgeDirection
    {
        Out,
        In,
    }

    /// <summary>
    /// The single refusal mechanism of the store. <see cref="Code"/> is one of: bad-cursor, stale-cursor,
    /// bad-limit, no-lease, duplicate-key, dangling-edge, unknown-key, invalid-node, invalid-edge, bad-filter, bad-field,
    /// ambiguous-key, too-much-work.
    /// </summary>
    public sealed class GraphStoreException : Exception
    {
        public GraphStoreException(string code, string message)
            : base(message)
        {
            Code = code;
        }

        public string Code { get; }
    }

    public sealed class GraphPage<T>
    {
        public GraphPage(IReadOnlyList<T> items, int totalCount, string? nextCursor, bool truncated)
        {
            Items = items;
            TotalCount = totalCount;
            NextCursor = nextCursor;
            Truncated = truncated;
        }

        public IReadOnlyList<T> Items { get; }

        public int TotalCount { get; }

        public string? NextCursor { get; }

        /// <summary>
        /// True when a scan cap ended the query early, so <see cref="TotalCount"/> is a lower bound on the true
        /// count. It can also be true when the scan stopped on exactly the cap without anything being left out.
        /// </summary>
        public bool Truncated { get; }
    }

    /// <summary>
    /// All members optional and combined with AND. Kind, Document, Category and Name match exactly (ordinal); NameContains and
    /// NameStartsWith are case-insensitive. Level, Space and System match the related node by name, key or uid.
    /// </summary>
    public sealed class GraphNodeFilter
    {
        public string? Kind { get; set; }

        public string? Document { get; set; }

        public string? Category { get; set; }

        public string? NameContains { get; set; }

        public string? Name { get; set; }

        public string? NameStartsWith { get; set; }

        /// <summary>The level the node is on.</summary>
        public string? Level { get; set; }

        /// <summary>The space the node is in.</summary>
        public string? Space { get; set; }

        /// <summary>A system the node is a member of.</summary>
        public string? System { get; set; }

        /// <summary>True: joined to at least one other element through connectors. False: joined to none.</summary>
        public bool? Connected { get; set; }

        public IReadOnlyList<GraphFieldCondition>? Where { get; set; }

        public IReadOnlyList<GraphRelatedCondition>? Related { get; set; }
    }

    public sealed class GraphTraceHit
    {
        public GraphTraceHit(GraphNode node, int depth, string viaEdgeKind, string parentKey)
        {
            Node = node;
            Depth = depth;
            ViaEdgeKind = viaEdgeKind;
            ParentKey = parentKey;
        }

        public GraphNode Node { get; }

        public int Depth { get; }

        public string ViaEdgeKind { get; }

        public string ParentKey { get; }
    }

    public sealed class GraphTraceResult
    {
        public GraphTraceResult(IReadOnlyList<GraphTraceHit> hits, bool truncated)
        {
            Hits = hits;
            Truncated = truncated;
        }

        public IReadOnlyList<GraphTraceHit> Hits { get; }

        public bool Truncated { get; }
    }

    public sealed class GraphOverlapPair
    {
        public GraphOverlapPair(GraphNode a, GraphNode b)
        {
            A = a;
            B = b;
        }

        public GraphNode A { get; }

        public GraphNode B { get; }
    }

    public sealed class GraphCounts
    {
        public GraphCounts(IReadOnlyDictionary<string, long> nodesByKind, IReadOnlyDictionary<string, long> edgesByKind, long generation)
        {
            NodesByKind = nodesByKind;
            EdgesByKind = edgesByKind;
            Generation = generation;
        }

        public IReadOnlyDictionary<string, long> NodesByKind { get; }

        public IReadOnlyDictionary<string, long> EdgesByKind { get; }

        public long Generation { get; }
    }

    /// <summary>
    /// The read-only surface. This is the ONLY store type the query layer is meant to see: it has no write
    /// member. Every method requires the caller to hold a lease from <see cref="GraphStore.Lease"/> (a read
    /// lease, or the write lease) for the whole request, and refuses with <c>no-lease</c> otherwise.
    /// </summary>
    public interface IGraphReader
    {
        long Generation { get; }

        GraphNode? GetByKey(string key, CancellationToken ct = default);

        GraphNode? GetByDocumentAndUid(string document, string uid, CancellationToken ct = default);

        GraphPage<GraphNode> Neighbours(string key, string? edgeKind, EdgeDirection direction, string? cursor = null, int limit = 50, CancellationToken ct = default);

        GraphPage<GraphNode> Nodes(GraphNodeFilter filter, string? cursor = null, int limit = 50, CancellationToken ct = default);

        GraphTraceResult Trace(string startKey, int maxDepth, IReadOnlyList<string>? edgeKinds, int limit = 50, CancellationToken ct = default);

        GraphPage<GraphOverlapPair> Overlaps(GraphNodeFilter a, GraphNodeFilter b, string? cursor = null, int limit = 50, CancellationToken ct = default);

        /// <summary>
        /// Like <see cref="Nodes"/>, ordered by a field (see <see cref="GraphFields"/>). Nodes without the field come last in both
        /// directions; ties keep store order.
        /// </summary>
        GraphPage<GraphNode> NodesOrdered(GraphNodeFilter filter, string orderBy, bool descending, string? cursor = null, int limit = 50, CancellationToken ct = default);

        /// <summary>Counts and numeric measures over the matching nodes, optionally per group.</summary>
        GraphAggregateResult Aggregate(GraphAggregateRequest request, CancellationToken ct = default);

        /// <summary>Pairs of matching nodes whose boxes are within a distance of each other, nearest first.</summary>
        GraphPage<GraphNearPair> Near(GraphNodeFilter a, GraphNodeFilter b, double maxDistance, bool nearestOnly = false, string? cursor = null, int limit = 50, CancellationToken ct = default);

        /// <summary>Elements reachable from an element through connectors, counted in element hops (WP-KG.3 section 12).</summary>
        GraphTraceResult TraceElements(string startKey, int maxDepth, int limit = 50, CancellationToken ct = default);

        /// <summary>The whole connected network around an element, with optional restrictions. Not limited by <see cref="GraphStore.MaxTraceDepth"/>.</summary>
        GraphReachResult Reach(GraphReachRequest request, CancellationToken ct = default);

        /// <summary>The shortest route between two elements through connectors, both ends included; null when there is none.</summary>
        IReadOnlyList<GraphNode>? Path(string from, string to, GraphNodeFilter? within = null, IReadOnlyList<string>? without = null, CancellationToken ct = default);

        GraphCounts CountsByKind(CancellationToken ct = default);

        IReadOnlyList<GraphDocumentInfo> Documents(CancellationToken ct = default);

        /// <summary>True when a <c>replace-document</c> delta flagged the document as needing a rebuild.</summary>
        bool IsDocumentStale(string documentKey, CancellationToken ct = default);

        /// <summary>The documents currently flagged stale, ordinal-sorted.</summary>
        IReadOnlyList<string> StaleDocuments(CancellationToken ct = default);
    }

    /// <summary>The write surface, for the host loader only. Every member requires the WRITE lease.</summary>
    public interface IGraphWriter
    {
        void BulkLoad(IEnumerable<GraphNode> nodes, IEnumerable<GraphEdge> edges, CancellationToken ct = default);

        void ApplyDelta(IEnumerable<GraphDeltaRecord> records, CancellationToken ct = default);

        void Clear();
    }

    /// <summary>
    /// The in-memory model graph (WP-KG.2a): dense slot arrays, a key index, per-node out/in adjacency lists
    /// (sorted by neighbour slot then edge kind) and an XY spatial grid.
    ///
    /// LOCKING: the store does no locking of its own. A caller takes ONE lease from <see cref="Lease"/> for a
    /// whole request (this is what gives a request one consistent view), and every method refuses with
    /// <c>no-lease</c> when none is held. The check is an existence check (a lease is held by somebody), not
    /// an ownership proof. Reads need a read lease or the write lease; writes need the write lease.
    ///
    /// GENERATION: bumped once at the end of every successful BulkLoad, ApplyDelta (even an empty one) and
    /// Clear; a failing call changes neither state nor generation. Page cursors embed the generation, so a
    /// cursor taken before a write is refused as stale afterwards.
    ///
    /// Stored <see cref="GraphNode"/> objects are treated as immutable: an upsert replaces the object.
    /// </summary>
    public sealed partial class GraphStore : IGraphReader, IGraphWriter
    {
        public const int DefaultLimit = 50;
        public const int MaxLimit = 500;
        public const int MaxTraceDepth = 32;
        public const int MaxOverlapScan = 100000;

        /// <summary>
        /// Work budget of one <see cref="Overlaps"/> call: one unit per grid cell visited, per cell entry examined and per
        /// candidate slot checked (matching or not). Exhausting it stops the scan and sets <c>Truncated</c>.
        /// </summary>
        public const long MaxOverlapVisits = 10_000_000;

        /// <summary>
        /// Largest absolute bbox coordinate (metres) a node may carry; a node beyond it is refused as <c>invalid-node</c>.
        /// This guards the spatial grid against overflow (an extent that is infinite or NaN); it is NOT a plausibility
        /// check. Real shared-coordinate models sit far out: zone-prefixed eastings are about 3.25e7 m in German ETRS89/UTM
        /// (EPSG:4647) and about 3.95e7 m in Chinese CGCS2000 3-degree GK, and all of those must load.
        /// </summary>
        public const double MaxCoordinate = 1e9;

        private const string DocumentKind = GraphNodeKinds.Document;
        private const string IsLinkProp = "isLink";

        private static readonly Dictionary<string, int> NodeKindIndex = BuildIndex(GraphNodeKinds.All);
        private static readonly Dictionary<string, int> EdgeKindIndex = BuildIndex(GraphEdgeKinds.All);
        private static readonly AdjComparer AdjOrder = new AdjComparer();

        private State _state = new State();
        private long _generation;

        public GraphStore()
        {
        }

        public AsyncReadWriteLease Lease { get; } = new AsyncReadWriteLease();

        public long Generation => Volatile.Read(ref _generation);

        // ---- storage ---------------------------------------------------------------------------------------

        private struct Adj
        {
            public byte Rel;
            public int Nbr;
        }

        private sealed class AdjComparer : IComparer<Adj>
        {
            public int Compare(Adj x, Adj y)
            {
                var c = x.Nbr.CompareTo(y.Nbr);
                return c != 0 ? c : x.Rel.CompareTo(y.Rel);
            }
        }

        private sealed class State
        {
            public GraphNode?[] Nodes = new GraphNode?[16];
            public Aabb[] Boxes = new Aabb[16];
            public bool[] Alive = new bool[16];
            public List<Adj>?[] Out = new List<Adj>?[16];
            public List<Adj>?[] In = new List<Adj>?[16];
            public int SlotCount;
            public readonly Dictionary<string, int> Index = new Dictionary<string, int>(StringComparer.Ordinal);

            // owner key -> slots of the nodes whose key starts with ownerKey + "#" (connector nodes), so a
            // delete cascade does not scan every key.
            public readonly Dictionary<string, HashSet<int>> Descendants = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
            public readonly HashSet<int> DocumentSlots = new HashSet<int>();
            public readonly HashSet<string> Stale = new HashSet<string>(StringComparer.Ordinal);
            public readonly long[] NodeKindCount = new long[GraphNodeKinds.All.Count];
            public readonly long[] EdgeKindCount = new long[GraphEdgeKinds.All.Count];
            public readonly Stack<int> Free = new Stack<int>();
            public readonly SpatialGrid Grid = new SpatialGrid();

            public IReadOnlyList<Aabb> BoxView => new ArraySegment<Aabb>(Boxes, 0, SlotCount);
        }

        private static Dictionary<string, int> BuildIndex(IReadOnlyList<string> all)
        {
            var d = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < all.Count; i++) d[all[i]] = i;
            return d;
        }

        // ---- guards ----------------------------------------------------------------------------------------

        private void RequireRead()
        {
            if (Lease.ReadersHeld > 0 || Lease.WriterHeld) return;
            throw new GraphStoreException("no-lease", "a read lease (or the write lease) must be held to read the graph");
        }

        private void RequireWrite()
        {
            if (Lease.WriterHeld) return;
            throw new GraphStoreException("no-lease", "the write lease must be held to change the graph");
        }

        private static void CheckLimit(int limit)
        {
            if (limit < 1 || limit > MaxLimit)
                throw new GraphStoreException("bad-limit", "limit must be between 1 and " + MaxLimit.ToString(CultureInfo.InvariantCulture));
        }

        private static string EncodeCursor(char tag, long generation, int offset)
        {
            return tag.ToString() + generation.ToString(CultureInfo.InvariantCulture) + "." + offset.ToString(CultureInfo.InvariantCulture);
        }

        private int DecodeCursor(string? cursor, char tag)
        {
            if (cursor is null) return 0;
            var dot = cursor.IndexOf('.');
            if (cursor.Length < 4 || cursor[0] != tag || dot < 2 || dot >= cursor.Length - 1)
                throw new GraphStoreException("bad-cursor", "the cursor is not valid for this query");
            if (!AllDigits(cursor, 1, dot) || !AllDigits(cursor, dot + 1, cursor.Length))
                throw new GraphStoreException("bad-cursor", "the cursor is not valid for this query");
            // Canonical decimal only: "0" is fine, "01" and "00" are not (one cursor, one spelling).
            if ((dot - 1 > 1 && cursor[1] == '0') || (cursor.Length - dot - 1 > 1 && cursor[dot + 1] == '0'))
                throw new GraphStoreException("bad-cursor", "the cursor is not valid for this query");
            if (!long.TryParse(cursor.Substring(1, dot - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var generation)
                || !int.TryParse(cursor.Substring(dot + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var offset))
                throw new GraphStoreException("bad-cursor", "the cursor is not valid for this query");
            if (generation != Generation)
                throw new GraphStoreException("stale-cursor", "the graph changed since this cursor was issued");
            return offset;
        }

        private static bool AllDigits(string s, int start, int end)
        {
            if (end <= start) return false;
            for (var i = start; i < end; i++)
            {
                if (s[i] < '0' || s[i] > '9') return false;
            }

            return true;
        }

        // ---- reads -----------------------------------------------------------------------------------------

        public GraphNode? GetByKey(string key, CancellationToken ct = default)
        {
            RequireRead();
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(key)) return null;
            var st = _state;
            return st.Index.TryGetValue(key, out var slot) ? st.Nodes[slot] : null;
        }

        public GraphNode? GetByDocumentAndUid(string document, string uid, CancellationToken ct = default)
        {
            RequireRead();
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(document) || document.IndexOf(GraphKeys.DocumentSeparator) >= 0 || string.IsNullOrEmpty(uid))
                return null;
            return GetByKey(GraphKeys.NodeKey(document, uid), ct);
        }

        public GraphPage<GraphNode> Neighbours(string key, string? edgeKind, EdgeDirection direction, string? cursor = null, int limit = DefaultLimit, CancellationToken ct = default)
        {
            RequireRead();
            ct.ThrowIfCancellationRequested();
            CheckLimit(limit);
            var rel = -1;
            if (edgeKind != null)
            {
                if (!EdgeKindIndex.TryGetValue(edgeKind, out rel))
                    throw new GraphStoreException("invalid-edge", "unknown edge kind '" + edgeKind + "'");
            }

            var offset = DecodeCursor(cursor, 'n');
            var st = _state;
            var items = new List<GraphNode>();
            if (string.IsNullOrEmpty(key) || !st.Index.TryGetValue(key, out var slot))
                return new GraphPage<GraphNode>(items, 0, null, false);

            var list = direction == EdgeDirection.Out ? st.Out[slot] : st.In[slot];
            var matched = 0;
            if (list != null)
            {
                for (var i = 0; i < list.Count; i++)
                {
                    if ((i & 1023) == 1023) ct.ThrowIfCancellationRequested();
                    var adj = list[i];
                    if (rel >= 0 && adj.Rel != rel) continue;
                    if (matched >= offset && items.Count < limit) items.Add(st.Nodes[adj.Nbr]!);
                    matched++;
                }
            }

            var next = offset + items.Count < matched ? EncodeCursor('n', Generation, offset + items.Count) : null;
            return new GraphPage<GraphNode>(items, matched, next, false);
        }

        public GraphPage<GraphNode> Nodes(GraphNodeFilter filter, string? cursor = null, int limit = DefaultLimit, CancellationToken ct = default)
        {
            RequireRead();
            ct.ThrowIfCancellationRequested();
            CheckLimit(limit);
            var offset = DecodeCursor(cursor, 'l');
            var st = _state;
            var match = new Matcher(st, filter, ct);
            var items = new List<GraphNode>();
            var matched = 0;
            for (var slot = 0; slot < st.SlotCount; slot++)
            {
                if ((slot & 1023) == 1023) ct.ThrowIfCancellationRequested();
                if (!st.Alive[slot]) continue;
                var node = st.Nodes[slot]!;
                if (!match.Test(slot)) continue;
                if (matched >= offset && items.Count < limit) items.Add(node);
                matched++;
            }

            var next = offset + items.Count < matched ? EncodeCursor('l', Generation, offset + items.Count) : null;
            return new GraphPage<GraphNode>(items, matched, next, false);
        }

        public GraphTraceResult Trace(string startKey, int maxDepth, IReadOnlyList<string>? edgeKinds, int limit = DefaultLimit, CancellationToken ct = default)
        {
            RequireRead();
            ct.ThrowIfCancellationRequested();
            CheckLimit(limit);
            if (maxDepth < 0 || maxDepth > MaxTraceDepth)
                throw new ArgumentOutOfRangeException(nameof(maxDepth), maxDepth, "maxDepth must be between 0 and " + MaxTraceDepth.ToString(CultureInfo.InvariantCulture));

            var allowed = new bool[GraphEdgeKinds.All.Count];
            if (edgeKinds is null || edgeKinds.Count == 0)
            {
                allowed[EdgeKindIndex[GraphEdgeKinds.HasConnector]] = true;
                allowed[EdgeKindIndex[GraphEdgeKinds.ConnectsTo]] = true;
            }
            else
            {
                for (var i = 0; i < edgeKinds.Count; i++)
                {
                    var kind = edgeKinds[i];
                    if (kind is null || !EdgeKindIndex.TryGetValue(kind, out var idx))
                        throw new GraphStoreException("invalid-edge", "unknown edge kind '" + kind + "'");
                    allowed[idx] = true;
                }
            }

            var st = _state;
            var hits = new List<GraphTraceHit>();
            if (maxDepth == 0 || string.IsNullOrEmpty(startKey) || !st.Index.TryGetValue(startKey, out var start))
                return new GraphTraceResult(hits, false);

            var visited = new HashSet<int> { start };
            var queue = new Queue<KeyValuePair<int, int>>(); // slot -> depth of that slot
            queue.Enqueue(new KeyValuePair<int, int>(start, 0));
            var iter = 0;
            var truncated = false;
            while (queue.Count > 0 && !truncated)
            {
                var cur = queue.Dequeue();
                var outs = st.Out[cur.Key];
                if (outs is null) continue;
                for (var i = 0; i < outs.Count; i++)
                {
                    if ((++iter & 1023) == 0) ct.ThrowIfCancellationRequested();
                    var adj = outs[i];
                    if (!allowed[adj.Rel]) continue;
                    if (!visited.Add(adj.Nbr)) continue;
                    if (hits.Count >= limit)
                    {
                        truncated = true;
                        break;
                    }

                    var depth = cur.Value + 1;
                    hits.Add(new GraphTraceHit(st.Nodes[adj.Nbr]!, depth, GraphEdgeKinds.All[adj.Rel], st.Nodes[cur.Key]!.Key));
                    if (depth < maxDepth) queue.Enqueue(new KeyValuePair<int, int>(adj.Nbr, depth));
                }
            }

            return new GraphTraceResult(hits, truncated);
        }

        public GraphPage<GraphOverlapPair> Overlaps(GraphNodeFilter a, GraphNodeFilter b, string? cursor = null, int limit = DefaultLimit, CancellationToken ct = default)
        {
            return OverlapsCore(a, b, cursor, limit, MaxOverlapVisits, ct);
        }

        // The cap is a parameter so a test can reach it with a few boxes; the public surface always passes MaxOverlapVisits.
        internal GraphPage<GraphOverlapPair> OverlapsCore(GraphNodeFilter a, GraphNodeFilter b, string? cursor, int limit, long maxVisits, CancellationToken ct = default)
        {
            RequireRead();
            ct.ThrowIfCancellationRequested();
            CheckLimit(limit);
            var offset = DecodeCursor(cursor, 'o');
            var st = _state;
            var matchA = new Matcher(st, a, ct);
            var matchB = new Matcher(st, b, ct);
            var items = new List<GraphOverlapPair>();
            var candidates = new List<int>();
            int[]? stamp = null; // the grid's dedupe scratch, one array per call, allocated at the first grid query
            var epoch = 0;
            var total = 0;
            var iter = 0;
            var budget = maxVisits;
            var truncated = false;
            for (var slotA = 0; slotA < st.SlotCount && !truncated; slotA++)
            {
                if ((++iter & 1023) == 0) ct.ThrowIfCancellationRequested();
                if (!st.Alive[slotA]) continue;
                var boxA = st.Boxes[slotA];
                if (!boxA.IsSet) continue;
                var nodeA = st.Nodes[slotA]!;
                if (!matchA.Test(slotA)) continue;

                candidates.Clear();
                stamp ??= new int[st.SlotCount];
                if (!st.Grid.Query(boxA, candidates, stamp, ref epoch, ref budget))
                {
                    truncated = true;
                    break;
                }

                candidates.Sort();
                for (var k = 0; k < candidates.Count; k++)
                {
                    if ((++iter & 1023) == 0) ct.ThrowIfCancellationRequested();

                    // Every candidate counts too, matching or not: MaxOverlapScan bounds the pairs found, the budget
                    // (shared with the grid's cell walk) bounds the work. Reaching it ends the whole scan.
                    if (--budget <= 0)
                    {
                        truncated = true;
                        break;
                    }

                    var slotB = candidates[k];
                    if (slotB == slotA || !st.Alive[slotB]) continue;
                    var boxB = st.Boxes[slotB];
                    if (!boxB.IsSet || !boxA.Intersects(boxB)) continue;
                    var nodeB = st.Nodes[slotB]!;
                    if (!matchB.Test(slotB)) continue;

                    if (total >= offset && items.Count < limit) items.Add(new GraphOverlapPair(nodeA, nodeB));
                    total++;
                    if (total >= MaxOverlapScan)
                    {
                        truncated = true;
                        break;
                    }
                }
            }

            var next = offset + items.Count < total ? EncodeCursor('o', Generation, offset + items.Count) : null;
            return new GraphPage<GraphOverlapPair>(items, total, next, truncated);
        }

        public GraphCounts CountsByKind(CancellationToken ct = default)
        {
            RequireRead();
            ct.ThrowIfCancellationRequested();
            var st = _state;
            var nodes = new Dictionary<string, long>(StringComparer.Ordinal);
            for (var i = 0; i < GraphNodeKinds.All.Count; i++) nodes[GraphNodeKinds.All[i]] = st.NodeKindCount[i];
            var edges = new Dictionary<string, long>(StringComparer.Ordinal);
            for (var i = 0; i < GraphEdgeKinds.All.Count; i++) edges[GraphEdgeKinds.All[i]] = st.EdgeKindCount[i];
            return new GraphCounts(nodes, edges, Generation);
        }

        public IReadOnlyList<GraphDocumentInfo> Documents(CancellationToken ct = default)
        {
            RequireRead();
            ct.ThrowIfCancellationRequested();
            var st = _state;
            var docs = new List<GraphDocumentInfo>();
            foreach (var slot in st.DocumentSlots)
            {
                var node = st.Nodes[slot]!;
                var isLink = node.Props != null && node.Props.TryGetValue(IsLinkProp, out var v) && v is bool flag && flag;
                // The document key (the one the manifest, replace-document and the stale set use), not the
                // "<doc>|$document" node key.
                docs.Add(new GraphDocumentInfo(node.Document, node.Name, isLink));
            }

            docs.Sort((x, y) => string.CompareOrdinal(x.Key, y.Key));
            return docs;
        }

        public bool IsDocumentStale(string documentKey, CancellationToken ct = default)
        {
            RequireRead();
            ct.ThrowIfCancellationRequested();
            return documentKey != null && _state.Stale.Contains(documentKey);
        }

        public IReadOnlyList<string> StaleDocuments(CancellationToken ct = default)
        {
            RequireRead();
            ct.ThrowIfCancellationRequested();
            var list = new List<string>(_state.Stale);
            list.Sort(StringComparer.Ordinal);
            return list;
        }

        // ---- writes ----------------------------------------------------------------------------------------

        public void BulkLoad(IEnumerable<GraphNode> nodes, IEnumerable<GraphEdge> edges, CancellationToken ct = default)
        {
            RequireWrite();
            if (nodes is null) throw new ArgumentNullException(nameof(nodes));
            if (edges is null) throw new ArgumentNullException(nameof(edges));
            ct.ThrowIfCancellationRequested();

            var st = new State();
            var n = 0;
            foreach (var node in nodes)
            {
                if ((++n & 1023) == 0) ct.ThrowIfCancellationRequested();
                ValidateNode(node, "node " + n.ToString(CultureInfo.InvariantCulture));
                if (st.Index.ContainsKey(node.Key))
                    throw new GraphStoreException("duplicate-key", "duplicate node key '" + node.Key + "'");
                AddNode(st, node, addToGrid: false);
            }

            var e = 0;
            foreach (var edge in edges)
            {
                if ((++e & 1023) == 0) ct.ThrowIfCancellationRequested();
                if (edge is null || !EdgeKindIndex.TryGetValue(edge.Kind ?? "", out var rel))
                    throw new GraphStoreException("invalid-edge", "edge " + e.ToString(CultureInfo.InvariantCulture) + " has an invalid kind");
                if (edge.From is null || !st.Index.TryGetValue(edge.From, out var from))
                    throw new GraphStoreException("dangling-edge", "edge " + e.ToString(CultureInfo.InvariantCulture) + " starts at an unknown node '" + edge.From + "'");
                if (edge.To is null || !st.Index.TryGetValue(edge.To, out var to))
                    throw new GraphStoreException("dangling-edge", "edge " + e.ToString(CultureInfo.InvariantCulture) + " ends at an unknown node '" + edge.To + "'");

                var outs = st.Out[from] ??= new List<Adj>();
                var dup = false;
                for (var i = 0; i < outs.Count; i++)
                {
                    if (outs[i].Rel == rel && outs[i].Nbr == to)
                    {
                        dup = true;
                        break;
                    }
                }

                if (dup) continue;
                outs.Add(new Adj { Rel = (byte)rel, Nbr = to });
                (st.In[to] ??= new List<Adj>()).Add(new Adj { Rel = (byte)rel, Nbr = from });
                st.EdgeKindCount[rel]++;
            }

            for (var slot = 0; slot < st.SlotCount; slot++)
            {
                st.Out[slot]?.Sort(AdjOrder);
                st.In[slot]?.Sort(AdjOrder);
            }

            st.Grid.Rebuild(st.BoxView);
            _state = st;
            Interlocked.Increment(ref _generation);
        }

        public void Clear()
        {
            RequireWrite();
            _state = new State();
            Interlocked.Increment(ref _generation);
        }

        // Atomic two-pass apply. Ops: upsert-node, replace-out-edges, delete-node, replace-document, prune-children.
        // The producer (DeltaPump) orders a file: replace-document, deletes, upserts, prune-children, replace-out-edges.
        // Prune runs after the upserts so the element's own re-read connectors exist and are kept, and before
        // replace-out-edges so no edge is rebuilt toward a connector the prune is about to remove (pass 1 simulates the
        // prune and refuses such an edge as dangling-edge, leaving the store untouched).
        public void ApplyDelta(IEnumerable<GraphDeltaRecord> records, CancellationToken ct = default)
        {
            RequireWrite();
            if (records is null) throw new ArgumentNullException(nameof(records));
            ct.ThrowIfCancellationRequested();

            var list = new List<GraphDeltaRecord>(records);
            var st = _state;

            // Pass 1: validate every record against the state as it will be when the record is reached,
            // before anything is touched. Cancellation is only honoured here, so the apply pass below is
            // never half done.
            var sim = new DeltaSimulation(st);
            for (var i = 0; i < list.Count; i++)
            {
                if ((i & 1023) == 1023) ct.ThrowIfCancellationRequested();
                var rec = list[i];
                var where = "record " + i.ToString(CultureInfo.InvariantCulture) + ": ";
                if (rec is null) throw new GraphStoreException("invalid-node", where + "record is null");
                switch (rec.Op)
                {
                    case GraphDeltaOps.UpsertNode:
                        ValidateNode(rec.Node, where + "upsert-node");
                        sim.Add(rec.Node!.Key);
                        break;

                    case GraphDeltaOps.ReplaceOutEdges:
                        if (string.IsNullOrEmpty(rec.From) || !sim.Exists(rec.From!))
                            throw new GraphStoreException("unknown-key", where + "replace-out-edges from unknown node '" + rec.From + "'");
                        foreach (var edge in rec.Edges ?? new List<GraphEdge>())
                        {
                            if (edge is null || !EdgeKindIndex.ContainsKey(edge.Kind ?? ""))
                                throw new GraphStoreException("invalid-edge", where + "replace-out-edges has an invalid edge kind");
                            if (!string.Equals(edge.From, rec.From, StringComparison.Ordinal))
                                throw new GraphStoreException("invalid-edge", where + "replace-out-edges edge does not start at '" + rec.From + "'");
                            if (edge.To is null || !sim.Exists(edge.To))
                                throw new GraphStoreException("dangling-edge", where + "replace-out-edges targets unknown node '" + edge.To + "'");
                        }

                        break;

                    case GraphDeltaOps.DeleteNode:
                        if (string.IsNullOrEmpty(rec.Key))
                            throw new GraphStoreException("unknown-key", where + "delete-node has no key");
                        sim.Delete(rec.Key!);
                        break;

                    case GraphDeltaOps.PruneChildren:
                        if (string.IsNullOrEmpty(rec.Key) || rec.Keep is null)
                            throw new GraphStoreException("invalid-node", where + "prune-children needs a key and a keep list");
                        var keepSet = ValidatedKeepSet(rec.Key!, rec.Keep, where);
                        sim.Prune(rec.Key!, keepSet);
                        break;

                    case GraphDeltaOps.ReplaceDocument:
                        if (string.IsNullOrEmpty(rec.Document)
                            || !sim.Exists(rec.Document + GraphKeys.DocumentSeparator + GraphKeys.DocumentUid))
                            throw new GraphStoreException("unknown-key", where + "replace-document of unknown document '" + rec.Document + "'");
                        break;

                    default:
                        throw new GraphStoreException("invalid-node", where + "unknown delta op '" + rec.Op + "'");
                }
            }

            // Pass 2: apply in order. Everything it needs was proven present by pass 1.
            for (var i = 0; i < list.Count; i++)
            {
                var rec = list[i];
                switch (rec.Op)
                {
                    case GraphDeltaOps.UpsertNode:
                        Upsert(st, rec.Node!);
                        break;
                    case GraphDeltaOps.ReplaceOutEdges:
                        ReplaceOutEdges(st, rec.From!, rec.Edges ?? new List<GraphEdge>());
                        break;
                    case GraphDeltaOps.DeleteNode:
                        DeleteWithCascade(st, rec.Key!);
                        break;
                    case GraphDeltaOps.PruneChildren:
                        PruneChildren(st, rec.Key!, new HashSet<string>(rec.Keep!, StringComparer.Ordinal));
                        break;
                    case GraphDeltaOps.ReplaceDocument:
                        // The document's data stays queryable; it is only flagged as needing a rebuild.
                        st.Stale.Add(rec.Document!);
                        break;
                }
            }

            if (st.Grid.NeedsRebuild) st.Grid.Rebuild(st.BoxView);
            Interlocked.Increment(ref _generation);
        }

        // Pass 1's re-check of a prune-children record (the same rules as GraphDeltaRecord.PruneChildren, which a hand-built
        // or decoded record has already passed; the store does not trust that): at most MaxPruneKeep entries, each a
        // strict descendant of the key (key + "#" + something, ordinal), no duplicates.
        private static HashSet<string> ValidatedKeepSet(string key, List<string> keep, string where)
        {
            if (keep.Count > GraphLimits.MaxPruneKeep)
                throw new GraphStoreException("invalid-node", where + "prune-children 'keep' has more than " + GraphLimits.MaxPruneKeep.ToString(CultureInfo.InvariantCulture) + " entries");
            var prefix = key + GraphKeys.ConnectorSeparator;
            var set = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < keep.Count; i++)
            {
                var k = keep[i];
                if (string.IsNullOrEmpty(k))
                    throw new GraphStoreException("invalid-node", where + "prune-children keep entry is empty");
                if (!k.StartsWith(prefix, StringComparison.Ordinal) || k.Length == prefix.Length)
                    throw new GraphStoreException("invalid-node", where + "prune-children keep entry '" + k + "' is not a descendant of '" + key + "'");
                if (!set.Add(k))
                    throw new GraphStoreException("invalid-node", where + "prune-children duplicate keep entry '" + k + "'");
            }

            return set;
        }

        // ---- node / edge mechanics -------------------------------------------------------------------------

        private static void ValidateNode(GraphNode? node, string where)
        {
            if (node is null) throw new GraphStoreException("invalid-node", where + ": node is null");
            if (string.IsNullOrEmpty(node.Key)) throw new GraphStoreException("invalid-node", where + ": node key is empty");
            if (!GraphNodeKinds.IsValid(node.Kind))
                throw new GraphStoreException("invalid-node", where + ": invalid node kind '" + node.Kind + "' for '" + node.Key + "'");
            var b = node.Bbox;
            if (b != null && !(b.MinX <= b.MaxX && b.MinY <= b.MaxY && b.MinZ <= b.MaxZ))
                throw new GraphStoreException("invalid-node", where + ": bbox of '" + node.Key + "' has a Min greater than its Max");
            // The key is exactly "<document>|<uid>" and the document has no '|' (what the batch format enforces on read).
            if (string.IsNullOrEmpty(node.Document) || string.IsNullOrEmpty(node.Uid)
                || node.Document.IndexOf(GraphKeys.DocumentSeparator) >= 0
                || !string.Equals(node.Key, node.Document + GraphKeys.DocumentSeparator + node.Uid, StringComparison.Ordinal))
                throw new GraphStoreException("invalid-node", where + ": key '" + node.Key + "' is not '<document>|<uid>' of a document without '|'");
            var isDocumentKind = string.Equals(node.Kind, DocumentKind, StringComparison.Ordinal);
            var hasDocumentUid = string.Equals(node.Uid, GraphKeys.DocumentUid, StringComparison.Ordinal);
            if (isDocumentKind && !hasDocumentUid)
                throw new GraphStoreException("invalid-node", where + ": '" + node.Key + "' is a document node but its uid is not '" + GraphKeys.DocumentUid + "'");
            if (hasDocumentUid && !isDocumentKind)
                throw new GraphStoreException("invalid-node", where + ": '" + node.Key + "' has the document uid '" + GraphKeys.DocumentUid + "' but is not a document node");
            if (b != null && !(WithinBound(b.MinX) && WithinBound(b.MinY) && WithinBound(b.MinZ)
                               && WithinBound(b.MaxX) && WithinBound(b.MaxY) && WithinBound(b.MaxZ)))
                throw new GraphStoreException("invalid-node", where + ": bbox of '" + node.Key + "' has a coordinate beyond +-" + MaxCoordinate.ToString("R", CultureInfo.InvariantCulture) + " m");
        }

        // False for NaN too.
        private static bool WithinBound(double v) => Math.Abs(v) <= MaxCoordinate;

        private static void EnsureCapacity(State st, int needed)
        {
            if (needed <= st.Nodes.Length) return;
            var size = st.Nodes.Length;
            while (size < needed) size *= 2;
            Array.Resize(ref st.Nodes, size);
            Array.Resize(ref st.Boxes, size);
            Array.Resize(ref st.Alive, size);
            Array.Resize(ref st.Out, size);
            Array.Resize(ref st.In, size);
        }

        private static int AddNode(State st, GraphNode node, bool addToGrid)
        {
            int slot;
            if (st.Free.Count > 0)
            {
                slot = st.Free.Pop();
            }
            else
            {
                EnsureCapacity(st, st.SlotCount + 1);
                slot = st.SlotCount++;
            }

            var box = Aabb.From(node.Bbox);
            st.Nodes[slot] = node;
            st.Boxes[slot] = box;
            st.Alive[slot] = true;
            st.Index[node.Key] = slot;
            st.NodeKindCount[NodeKindIndex[node.Kind]]++;
            if (string.Equals(node.Kind, DocumentKind, StringComparison.Ordinal)) st.DocumentSlots.Add(slot);
            foreach (var prefix in OwnerPrefixes(node.Key))
            {
                if (!st.Descendants.TryGetValue(prefix, out var set))
                {
                    set = new HashSet<int>();
                    st.Descendants[prefix] = set;
                }

                set.Add(slot);
            }

            if (addToGrid) st.Grid.Add(slot, box);
            return slot;
        }

        private static void Upsert(State st, GraphNode node)
        {
            if (!st.Index.TryGetValue(node.Key, out var slot))
            {
                AddNode(st, node, addToGrid: true);
                return;
            }

            // Replace in place: the slot and its edges stay; kind counts and the grid box follow the new object.
            var old = st.Nodes[slot]!;
            var oldBox = st.Boxes[slot];
            var newBox = Aabb.From(node.Bbox);
            st.NodeKindCount[NodeKindIndex[old.Kind]]--;
            st.NodeKindCount[NodeKindIndex[node.Kind]]++;
            if (string.Equals(old.Kind, DocumentKind, StringComparison.Ordinal)) st.DocumentSlots.Remove(slot);
            if (string.Equals(node.Kind, DocumentKind, StringComparison.Ordinal)) st.DocumentSlots.Add(slot);
            st.Grid.Remove(slot, oldBox);
            st.Nodes[slot] = node;
            st.Boxes[slot] = newBox;
            st.Grid.Add(slot, newBox);
        }

        private static void ReplaceOutEdges(State st, string fromKey, List<GraphEdge> edges)
        {
            var from = st.Index[fromKey];
            var old = st.Out[from];
            if (old != null)
            {
                for (var i = 0; i < old.Count; i++)
                {
                    RemoveAdj(st.In[old[i].Nbr], from, old[i].Rel);
                    st.EdgeKindCount[old[i].Rel]--;
                }
            }

            var fresh = new List<Adj>(edges.Count);
            for (var i = 0; i < edges.Count; i++)
            {
                fresh.Add(new Adj { Rel = (byte)EdgeKindIndex[edges[i].Kind], Nbr = st.Index[edges[i].To] });
            }

            fresh.Sort(AdjOrder);
            var unique = new List<Adj>(fresh.Count);
            for (var i = 0; i < fresh.Count; i++)
            {
                if (i > 0 && fresh[i].Nbr == fresh[i - 1].Nbr && fresh[i].Rel == fresh[i - 1].Rel) continue;
                unique.Add(fresh[i]);
            }

            st.Out[from] = unique.Count == 0 ? null : unique;
            for (var i = 0; i < unique.Count; i++)
            {
                InsertAdj(st.In[unique[i].Nbr] ??= new List<Adj>(), from, unique[i].Rel);
                st.EdgeKindCount[unique[i].Rel]++;
            }
        }

        private static void InsertAdj(List<Adj> list, int nbr, byte rel)
        {
            var probe = new Adj { Rel = rel, Nbr = nbr };
            var at = list.BinarySearch(probe, AdjOrder);
            if (at < 0) list.Insert(~at, probe);
        }

        private static void RemoveAdj(List<Adj>? list, int nbr, byte rel)
        {
            if (list is null) return;
            var at = list.BinarySearch(new Adj { Rel = rel, Nbr = nbr }, AdjOrder);
            if (at >= 0) list.RemoveAt(at);
        }

        private static void DeleteWithCascade(State st, string key)
        {
            // The node itself, then every node whose key starts with key + "#" (its connector nodes).
            var slots = new List<int>();
            if (st.Index.TryGetValue(key, out var self)) slots.Add(self);
            if (st.Descendants.TryGetValue(key, out var set))
            {
                var descendants = new List<int>(set);
                descendants.Sort();
                slots.AddRange(descendants);
            }

            for (var i = 0; i < slots.Count; i++) RemoveSlot(st, slots[i]);
        }

        // prune-children: delete-node on the filtered set of the key's descendants. Removes every stored descendant of
        // `key` (key + "#" + ...) whose key is not in `keep`, with the usual cascade (a doomed node takes ITS descendants
        // with it). The owner itself is never touched and need not exist; an absent or childless owner is a no-op. Cascade
        // consequence: a kept key whose EXISTING ancestor under `key` is not kept goes with that ancestor; a kept key that
        // is not in the store is ignored. Kept keys keep their slot, edges and box untouched. The doomed keys are
        // snapshotted before anything is removed because RemoveSlot edits st.Descendants; a key a previous cascade already
        // removed is a no-op in DeleteWithCascade. Never throws.
        private static void PruneChildren(State st, string key, HashSet<string> keep)
        {
            if (!st.Descendants.TryGetValue(key, out var set)) return;
            var doomed = new List<string>();
            foreach (var slot in set)
            {
                var k = st.Nodes[slot]!.Key;
                if (!keep.Contains(k)) doomed.Add(k);
            }

            doomed.Sort(StringComparer.Ordinal);
            for (var i = 0; i < doomed.Count; i++) DeleteWithCascade(st, doomed[i]);
        }

        private static void RemoveSlot(State st, int slot)
        {
            var node = st.Nodes[slot]!;

            // Out edges first (this also removes a self loop's In entry), then the remaining In edges.
            var outs = st.Out[slot];
            if (outs != null)
            {
                for (var i = 0; i < outs.Count; i++)
                {
                    RemoveAdj(st.In[outs[i].Nbr], slot, outs[i].Rel);
                    st.EdgeKindCount[outs[i].Rel]--;
                }
            }

            st.Out[slot] = null;
            var ins = st.In[slot];
            if (ins != null)
            {
                for (var i = 0; i < ins.Count; i++)
                {
                    RemoveAdj(st.Out[ins[i].Nbr], slot, ins[i].Rel);
                    st.EdgeKindCount[ins[i].Rel]--;
                }
            }

            st.In[slot] = null;

            st.Grid.Remove(slot, st.Boxes[slot]);
            st.Boxes[slot] = default;
            st.Index.Remove(node.Key);
            st.NodeKindCount[NodeKindIndex[node.Kind]]--;
            st.DocumentSlots.Remove(slot);
            // A document is its KEY ("<doc>|$document"); only removing that node drops the document's stale mark.
            // (Built by hand: GraphKeys.NodeKey throws on a document key containing '|', and this runs mid-apply.)
            if (string.Equals(node.Key, node.Document + GraphKeys.DocumentSeparator + GraphKeys.DocumentUid, StringComparison.Ordinal))
                st.Stale.Remove(node.Document);
            foreach (var prefix in OwnerPrefixes(node.Key))
            {
                if (st.Descendants.TryGetValue(prefix, out var set))
                {
                    set.Remove(slot);
                    if (set.Count == 0) st.Descendants.Remove(prefix);
                }
            }

            st.Nodes[slot] = null;
            st.Alive[slot] = false;
            st.Free.Push(slot);
        }

        // Every proper prefix of a node key that ends right before a '#' and looks like a node key itself
        // (contains the document separator): the owners a connector-style key belongs to.
        private static IEnumerable<string> OwnerPrefixes(string key)
        {
            var at = key.IndexOf(GraphKeys.ConnectorSeparator);
            while (at >= 0)
            {
                var prefix = key.Substring(0, at);
                if (prefix.IndexOf(GraphKeys.DocumentSeparator) >= 0) yield return prefix;
                at = key.IndexOf(GraphKeys.ConnectorSeparator, at + 1);
            }
        }

        // The key set as it will be while pass 1 walks a delta: the store's keys, plus keys upserted earlier
        // in the call, minus keys deleted earlier (a delete takes the key's connector descendants with it).
        private sealed class DeltaSimulation
        {
            private readonly State _st;
            private readonly HashSet<string> _added = new HashSet<string>(StringComparer.Ordinal);
            private readonly HashSet<string> _removed = new HashSet<string>(StringComparer.Ordinal);
            private readonly Dictionary<string, HashSet<string>> _addedDescendants = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

            public DeltaSimulation(State st)
            {
                _st = st;
            }

            public bool Exists(string key)
            {
                return _added.Contains(key) || (_st.Index.ContainsKey(key) && !_removed.Contains(key));
            }

            public void Add(string key)
            {
                if (!_added.Add(key)) return;
                foreach (var prefix in OwnerPrefixes(key))
                {
                    if (!_addedDescendants.TryGetValue(prefix, out var set))
                    {
                        set = new HashSet<string>(StringComparer.Ordinal);
                        _addedDescendants[prefix] = set;
                    }

                    set.Add(key);
                }
            }

            public void Delete(string key)
            {
                Kill(key);
                if (_addedDescendants.TryGetValue(key, out var added))
                {
                    foreach (var d in new List<string>(added)) Kill(d);
                }

                if (_st.Descendants.TryGetValue(key, out var stored))
                {
                    foreach (var slot in stored) _removed.Add(_st.Nodes[slot]!.Key);
                }
            }

            // Mirrors PruneChildren over the simulated key set: every stored or added-in-this-delta descendant of `key`
            // that is not kept is deleted (with its own descendants). Collect first: Delete mutates the sets.
            public void Prune(string key, HashSet<string> keep)
            {
                var doomed = new List<string>();
                if (_st.Descendants.TryGetValue(key, out var stored))
                {
                    foreach (var slot in stored)
                    {
                        var k = _st.Nodes[slot]!.Key;
                        if (!_removed.Contains(k) && !keep.Contains(k)) doomed.Add(k);
                    }
                }

                if (_addedDescendants.TryGetValue(key, out var added))
                {
                    foreach (var k in added)
                    {
                        if (!keep.Contains(k)) doomed.Add(k);
                    }
                }

                foreach (var k in doomed) Delete(k);
            }

            private void Kill(string key)
            {
                if (_added.Remove(key))
                {
                    foreach (var prefix in OwnerPrefixes(key))
                    {
                        if (_addedDescendants.TryGetValue(prefix, out var set)) set.Remove(key);
                    }
                }

                if (_st.Index.ContainsKey(key)) _removed.Add(key);
            }
        }
    }
}
