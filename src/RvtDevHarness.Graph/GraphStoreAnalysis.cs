using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using RvtDevHarness.Core.Graph;

namespace RvtDevHarness.Graph
{
    /// <summary>
    /// The questions an agent asks that are more than one lookup: filters over relations and properties, grouping, distance and
    /// whole-network connectivity. Every method follows the store's lease, limit, cursor and cancellation rules, and a walk or scan
    /// that exceeds its work budget is refused with <c>too-much-work</c> rather than answered in part.
    /// </summary>
    public sealed partial class GraphStore
    {
        /// <summary>Filters nested through <see cref="GraphRelatedCondition.Filter"/>, the outermost included.</summary>
        public const int MaxFilterDepth = 4;

        /// <summary>Conditions (where + related) in one filter, nested ones included.</summary>
        public const int MaxFilterConditions = 20;

        public const int MaxGroupBy = 4;
        public const int MaxMeasures = 10;

        /// <summary>Elements that may be named in <see cref="GraphReachRequest.Without"/>.</summary>
        public const int MaxWithout = 500;

        /// <summary>Work budget of one filter over a whole call: one unit per adjacency entry examined.</summary>
        public const long MaxFilterVisits = 20_000_000;

        /// <summary>Pairs one <see cref="Near"/> call may hold; reaching it sets <c>Truncated</c>.</summary>
        public const int MaxNearPairs = 100_000;

        private const double MaxNearDistance = 1e6;

        private static readonly int RelLevel = EdgeKindIndex[GraphEdgeKinds.OnLevel];
        private static readonly int RelSpace = EdgeKindIndex[GraphEdgeKinds.InSpace];
        private static readonly int RelSystem = EdgeKindIndex[GraphEdgeKinds.InSystem];
        private static readonly int RelHost = EdgeKindIndex[GraphEdgeKinds.HostedOn];
        private static readonly int RelType = EdgeKindIndex[GraphEdgeKinds.InstanceOf];
        private static readonly int RelHasConnector = EdgeKindIndex[GraphEdgeKinds.HasConnector];
        private static readonly int RelConnectsTo = EdgeKindIndex[GraphEdgeKinds.ConnectsTo];

        // ---- fields ----------------------------------------------------------------------------------------

        private static void CheckField(string? field, bool relationsAllowed)
        {
            if (field != null)
            {
                if (field.Length > GraphFields.PropPrefix.Length && field.StartsWith(GraphFields.PropPrefix, StringComparison.Ordinal)) return;
                for (var i = 0; i < GraphFields.BuiltIn.Count; i++)
                {
                    if (string.Equals(GraphFields.BuiltIn[i], field, StringComparison.Ordinal)) return;
                }

                if (relationsAllowed && RelationOf(field) >= 0) return;
            }

            throw new GraphStoreException("bad-field", "unknown field '" + field + "'; use " + string.Join(", ", GraphFields.BuiltIn)
                + (relationsAllowed ? ", " + string.Join(", ", GraphFields.Relations) : "") + " or prop:<property name>");
        }

        private static int RelationOf(string field)
        {
            switch (field)
            {
                case "level": return RelLevel;
                case "space": return RelSpace;
                case "system": return RelSystem;
                case "host": return RelHost;
                case "type": return RelType;
                default: return -1;
            }
        }

        /// <summary>The value of a non-relation field: a string, bool, double, long, ... or null when the node does not have it.</summary>
        private static object? FieldValue(State st, int slot, string field)
        {
            var node = st.Nodes[slot]!;
            if (field.StartsWith(GraphFields.PropPrefix, StringComparison.Ordinal))
            {
                object? v = null;
                node.Props?.TryGetValue(field.Substring(GraphFields.PropPrefix.Length), out v);
                return v;
            }

            var box = node.Bbox;
            switch (field)
            {
                case "name": return node.Name;
                case "category": return node.Category;
                case "kind": return node.Kind;
                case "uid": return node.Uid;
                case "ifcClass": return node.IfcClass;
                case "document": return node.Document;
                case "minX": return box?.MinX;
                case "minY": return box?.MinY;
                case "minZ": return box?.MinZ;
                case "maxX": return box?.MaxX;
                case "maxY": return box?.MaxY;
                case "maxZ": return box?.MaxZ;
                case GraphFields.Connections: return Joined(st, slot).Count;
                default: return null;
            }
        }

        private static string? Text(object? v)
        {
            switch (v)
            {
                case null: return null;
                case string s: return s;
                case bool b: return b ? "true" : "false";
                case double d: return d.ToString("R", CultureInfo.InvariantCulture);
                case IFormattable f: return f.ToString(null, CultureInfo.InvariantCulture);
                default: return v.ToString();
            }
        }

        private static bool TryNumber(object? v, out double number)
        {
            number = 0;
            switch (v)
            {
                case null:
                case bool:
                    return false;
                case string s:
                    return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);
                case IConvertible c:
                    try
                    {
                        number = c.ToDouble(CultureInfo.InvariantCulture);
                        return double.IsFinite(number);
                    }
                    catch (Exception e) when (e is InvalidCastException || e is FormatException || e is OverflowException)
                    {
                        return false;
                    }

                default:
                    return false;
            }
        }

        // ---- connectivity primitives -----------------------------------------------------------------------

        /// <summary>
        /// The elements joined to an element: out has-connector, out connects-to, then in has-connector (the owner). Distinct, the
        /// element itself excluded, ascending slot order.
        /// </summary>
        private static List<int> Joined(State st, int slot)
        {
            var found = new List<int>();
            var outs = st.Out[slot];
            if (outs is null) return found;
            foreach (var own in outs)
            {
                if (own.Rel != RelHasConnector) continue;
                var links = st.Out[own.Nbr];
                if (links is null) continue;
                foreach (var link in links)
                {
                    if (link.Rel != RelConnectsTo) continue;
                    var owners = st.In[link.Nbr];
                    if (owners is null) continue;
                    foreach (var owner in owners)
                    {
                        if (owner.Rel == RelHasConnector && owner.Nbr != slot && !found.Contains(owner.Nbr)) found.Add(owner.Nbr);
                    }
                }
            }

            found.Sort();
            return found;
        }

        /// <summary>A node by key, or by uid when exactly one document has it.</summary>
        private static int Resolve(State st, string? reference)
        {
            if (!string.IsNullOrEmpty(reference))
            {
                if (st.Index.TryGetValue(reference!, out var slot)) return slot;
                if (reference!.IndexOf(GraphKeys.DocumentSeparator) < 0)
                {
                    var found = -1;
                    foreach (var doc in st.DocumentSlots)
                    {
                        if (!st.Index.TryGetValue(GraphKeys.NodeKey(st.Nodes[doc]!.Document, reference), out slot)) continue;
                        if (found >= 0)
                            throw new GraphStoreException("ambiguous-key", "more than one document has '" + reference + "'; use the key '<document>|<uid>'");
                        found = slot;
                    }

                    if (found >= 0) return found;
                }
            }

            throw new GraphStoreException("unknown-key", "no node '" + reference + "'");
        }

        // ---- filters ---------------------------------------------------------------------------------------

        /// <summary>A checked filter bound to one state. The work budget covers every test made through it in one call.</summary>
        private sealed class Matcher
        {
            private readonly State _st;
            private readonly GraphNodeFilter? _filter;
            private readonly CancellationToken _ct;
            private long _visits;

            public Matcher(State st, GraphNodeFilter? filter, CancellationToken ct)
            {
                _st = st;
                _filter = filter;
                _ct = ct;
                var conditions = 0;
                Check(filter, 1, ref conditions);
            }

            public bool Test(int slot) => Test(slot, _filter);

            private static void Check(GraphNodeFilter? f, int depth, ref int conditions)
            {
                if (f is null) return;
                if (depth > MaxFilterDepth)
                    throw new GraphStoreException("bad-filter", "related filters nest at most " + MaxFilterDepth.ToString(CultureInfo.InvariantCulture) + " deep");
                conditions += (f.Where?.Count ?? 0) + (f.Related?.Count ?? 0);
                if (conditions > MaxFilterConditions)
                    throw new GraphStoreException("bad-filter", "a filter has at most " + MaxFilterConditions.ToString(CultureInfo.InvariantCulture) + " conditions");
                if (f.Where != null)
                {
                    foreach (var w in f.Where)
                    {
                        if (w is null) throw new GraphStoreException("bad-filter", "a condition is null");
                        CheckField(w.Field, relationsAllowed: false);
                        if (w.Value is null && w.Op != GraphCompare.Exists && w.Op != GraphCompare.Missing)
                            throw new GraphStoreException("bad-filter", "the condition on '" + w.Field + "' needs a value");
                    }
                }

                if (f.Related != null)
                {
                    foreach (var r in f.Related)
                    {
                        if (r is null) throw new GraphStoreException("bad-filter", "a related condition is null");
                        if (!EdgeKindIndex.ContainsKey(r.EdgeKind ?? ""))
                            throw new GraphStoreException("invalid-edge", "unknown edge kind '" + r.EdgeKind + "'; use " + string.Join(", ", GraphEdgeKinds.All));
                        Check(r.Filter, depth + 1, ref conditions);
                    }
                }
            }

            private void Visit()
            {
                if ((++_visits & 4095) == 0) _ct.ThrowIfCancellationRequested();
                if (_visits > MaxFilterVisits)
                    throw new GraphStoreException("too-much-work", "the filter follows too many relationships; narrow it by kind or category");
            }

            private bool Test(int slot, GraphNodeFilter? f)
            {
                if (f is null) return true;
                var n = _st.Nodes[slot]!;
                if (f.Kind != null && !string.Equals(n.Kind, f.Kind, StringComparison.Ordinal)) return false;
                if (f.Document != null && !string.Equals(n.Document, f.Document, StringComparison.Ordinal)) return false;
                if (f.Category != null && !string.Equals(n.Category, f.Category, StringComparison.Ordinal)) return false;
                if (f.Name != null && !string.Equals(n.Name, f.Name, StringComparison.Ordinal)) return false;
                if (!string.IsNullOrEmpty(f.NameContains)
                    && (n.Name is null || n.Name.IndexOf(f.NameContains, StringComparison.OrdinalIgnoreCase) < 0)) return false;
                if (!string.IsNullOrEmpty(f.NameStartsWith)
                    && (n.Name is null || !n.Name.StartsWith(f.NameStartsWith, StringComparison.OrdinalIgnoreCase))) return false;
                if (f.Level != null && !RelatedNamed(slot, RelLevel, f.Level)) return false;
                if (f.Space != null && !RelatedNamed(slot, RelSpace, f.Space)) return false;
                if (f.System != null && !RelatedNamed(slot, RelSystem, f.System)) return false;
                if (f.Where != null)
                {
                    foreach (var w in f.Where)
                    {
                        if (!Compare(FieldValue(_st, slot, w.Field), w)) return false;
                    }
                }

                if (f.Connected != null)
                {
                    Visit();
                    if (Joined(_st, slot).Count > 0 != f.Connected.Value) return false;
                }

                if (f.Related != null)
                {
                    foreach (var r in f.Related)
                    {
                        if (HasRelated(slot, r) == r.None) return false;
                    }
                }

                return true;
            }

            private bool RelatedNamed(int slot, int rel, string wanted)
            {
                var outs = _st.Out[slot];
                if (outs is null) return false;
                foreach (var adj in outs)
                {
                    Visit();
                    if (adj.Rel != rel) continue;
                    var other = _st.Nodes[adj.Nbr]!;
                    if (string.Equals(other.Name, wanted, StringComparison.Ordinal) || string.Equals(other.Key, wanted, StringComparison.Ordinal)
                        || string.Equals(other.Uid, wanted, StringComparison.Ordinal)) return true;
                }

                return false;
            }

            private bool HasRelated(int slot, GraphRelatedCondition r)
            {
                var rel = EdgeKindIndex[r.EdgeKind];
                var list = r.Direction == EdgeDirection.Out ? _st.Out[slot] : _st.In[slot];
                if (list is null) return false;
                foreach (var adj in list)
                {
                    Visit();
                    if (adj.Rel == rel && Test(adj.Nbr, r.Filter)) return true;
                }

                return false;
            }

            private static bool Compare(object? actual, GraphFieldCondition w)
            {
                if (w.Op == GraphCompare.Missing) return actual is null;
                if (actual is null) return false;
                if (w.Op == GraphCompare.Exists) return true;
                var text = Text(actual)!;
                if (w.Op == GraphCompare.Contains) return text.IndexOf(w.Value!, StringComparison.OrdinalIgnoreCase) >= 0;
                var c = TryNumber(actual, out var x) && TryNumber(w.Value, out var y)
                    ? x.CompareTo(y)
                    : actual is bool ? string.Compare(text, w.Value, StringComparison.OrdinalIgnoreCase) : string.CompareOrdinal(text, w.Value);
                switch (w.Op)
                {
                    case GraphCompare.Eq: return c == 0;
                    case GraphCompare.Ne: return c != 0;
                    case GraphCompare.Gt: return c > 0;
                    case GraphCompare.Ge: return c >= 0;
                    case GraphCompare.Lt: return c < 0;
                    default: return c <= 0;
                }
            }
        }

        private static List<int> Matching(State st, GraphNodeFilter? filter, CancellationToken ct)
        {
            var match = new Matcher(st, filter, ct);
            var slots = new List<int>();
            for (var slot = 0; slot < st.SlotCount; slot++)
            {
                if ((slot & 1023) == 1023) ct.ThrowIfCancellationRequested();
                if (st.Alive[slot] && match.Test(slot)) slots.Add(slot);
            }

            return slots;
        }

        // ---- ordered nodes ---------------------------------------------------------------------------------

        public GraphPage<GraphNode> NodesOrdered(GraphNodeFilter filter, string orderBy, bool descending, string? cursor = null, int limit = DefaultLimit, CancellationToken ct = default)
        {
            RequireRead();
            ct.ThrowIfCancellationRequested();
            CheckLimit(limit);
            CheckField(orderBy, relationsAllowed: false);
            var offset = DecodeCursor(cursor, 's');
            var st = _state;
            var rows = new List<SortRow>();
            foreach (var slot in Matching(st, filter, ct)) rows.Add(new SortRow(slot, FieldValue(st, slot, orderBy)));
            rows.Sort((x, y) => SortRow.Compare(x, y, descending));

            var items = new List<GraphNode>();
            for (var i = offset; i < rows.Count && items.Count < limit; i++) items.Add(st.Nodes[rows[i].Slot]!);
            var next = offset + items.Count < rows.Count ? EncodeCursor('s', Generation, offset + items.Count) : null;
            return new GraphPage<GraphNode>(items, rows.Count, next, false);
        }

        private readonly struct SortRow
        {
            public readonly int Slot;
            private readonly int _class; // 0 number, 1 text, 2 missing
            private readonly double _number;
            private readonly string? _text;

            public SortRow(int slot, object? value)
            {
                Slot = slot;
                _text = null;
                if (TryNumber(value, out _number))
                {
                    _class = 0;
                    return;
                }

                _text = Text(value);
                _class = _text is null ? 2 : 1;
            }

            public static int Compare(SortRow x, SortRow y, bool descending)
            {
                // Numbers, then text, then nodes without the field, whichever way the values themselves are ordered.
                if (x._class != y._class) return x._class.CompareTo(y._class);
                var c = x._class == 0 ? x._number.CompareTo(y._number) : string.CompareOrdinal(x._text, y._text);
                if (c != 0) return descending ? -c : c;
                return x.Slot.CompareTo(y.Slot);
            }
        }

        // ---- aggregation -----------------------------------------------------------------------------------

        private sealed class GroupState
        {
            public readonly GraphGroupKey[] Keys;
            public readonly string Order;
            public readonly double[] Sum;
            public readonly double[] Min;
            public readonly double[] Max;
            public readonly int[] Values;
            public int Count;

            public GroupState(GraphGroupKey[] keys, string order, int measures)
            {
                Keys = keys;
                Order = order;
                Sum = new double[measures];
                Min = new double[measures];
                Max = new double[measures];
                Values = new int[measures];
            }

            public double? Result(GraphMeasureOp op, int i)
            {
                if (Values[i] == 0) return null;
                switch (op)
                {
                    case GraphMeasureOp.Sum: return Sum[i];
                    case GraphMeasureOp.Avg: return Sum[i] / Values[i];
                    case GraphMeasureOp.Min: return Min[i];
                    default: return Max[i];
                }
            }
        }

        public GraphAggregateResult Aggregate(GraphAggregateRequest request, CancellationToken ct = default)
        {
            RequireRead();
            if (request is null) throw new ArgumentNullException(nameof(request));
            ct.ThrowIfCancellationRequested();
            CheckLimit(request.Limit);
            var groupBy = request.GroupBy ?? Array.Empty<string>();
            var measures = request.Measures ?? Array.Empty<GraphMeasure>();
            if (groupBy.Count > MaxGroupBy)
                throw new GraphStoreException("bad-field", "groupBy takes at most " + MaxGroupBy.ToString(CultureInfo.InvariantCulture) + " fields");
            if (measures.Count > MaxMeasures)
                throw new GraphStoreException("bad-field", "at most " + MaxMeasures.ToString(CultureInfo.InvariantCulture) + " measures");
            foreach (var field in groupBy) CheckField(field, relationsAllowed: true);
            foreach (var m in measures) CheckField(m.Field, relationsAllowed: false);
            if (request.OrderByMeasure is int by && (by < 0 || by >= measures.Count))
                throw new GraphStoreException("bad-field", "orderByMeasure is not the index of a measure");

            var st = _state;
            var slots = Matching(st, request.Filter, ct);
            var groups = new Dictionary<string, GroupState>(StringComparer.Ordinal);
            var iter = 0;
            foreach (var slot in slots)
            {
                if ((++iter & 1023) == 0) ct.ThrowIfCancellationRequested();
                foreach (var keys in GroupKeys(st, slot, groupBy))
                {
                    var id = GroupId(keys);
                    if (!groups.TryGetValue(id, out var g)) groups[id] = g = new GroupState(keys, id, measures.Count);
                    g.Count++;
                    for (var i = 0; i < measures.Count; i++)
                    {
                        if (!TryNumber(FieldValue(st, slot, measures[i].Field), out var v)) continue;
                        g.Min[i] = g.Values[i] == 0 ? v : Math.Min(g.Min[i], v);
                        g.Max[i] = g.Values[i] == 0 ? v : Math.Max(g.Max[i], v);
                        g.Sum[i] += v;
                        g.Values[i]++;
                    }
                }
            }

            // Without a grouping there is always one row, so a count of nothing reads 0 and not "no answer".
            if (groupBy.Count == 0 && groups.Count == 0) groups[""] = new GroupState(Array.Empty<GraphGroupKey>(), "", measures.Count);

            var order = new List<GroupState>(groups.Values);
            order.Sort((x, y) =>
            {
                double? a = x.Count, b = y.Count;
                if (request.OrderByMeasure is int m)
                {
                    a = x.Result(measures[m].Op, m);
                    b = y.Result(measures[m].Op, m);
                }

                if (a.HasValue != b.HasValue) return a.HasValue ? -1 : 1;
                var c = a.HasValue ? a.Value.CompareTo(b!.Value) : 0;
                if (c != 0) return request.Ascending ? c : -c;
                return string.CompareOrdinal(x.Order, y.Order);
            });

            var rows = new List<GraphGroup>();
            for (var i = 0; i < order.Count && i < request.Limit; i++)
            {
                var g = order[i];
                var values = new List<GraphMeasureValue>();
                for (var k = 0; k < measures.Count; k++) values.Add(new GraphMeasureValue(measures[k], g.Result(measures[k].Op, k), g.Values[k]));
                rows.Add(new GraphGroup(g.Keys, g.Count, values));
            }

            return new GraphAggregateResult(slots.Count, order.Count, rows);
        }

        // One key set per combination of related nodes: a node in two systems belongs to both groups.
        private static List<GraphGroupKey[]> GroupKeys(State st, int slot, IReadOnlyList<string> groupBy)
        {
            var sets = new List<GraphGroupKey[]> { new GraphGroupKey[groupBy.Count] };
            for (var i = 0; i < groupBy.Count; i++)
            {
                var options = new List<GraphGroupKey>();
                var rel = RelationOf(groupBy[i]);
                if (rel < 0)
                {
                    options.Add(new GraphGroupKey(groupBy[i], Text(FieldValue(st, slot, groupBy[i])), null));
                }
                else
                {
                    var outs = st.Out[slot];
                    if (outs != null)
                    {
                        foreach (var adj in outs)
                        {
                            if (adj.Rel != rel) continue;
                            var other = st.Nodes[adj.Nbr]!;
                            options.Add(new GraphGroupKey(groupBy[i], other.Name, other.Key));
                        }
                    }

                    if (options.Count == 0) options.Add(new GraphGroupKey(groupBy[i], null, null));
                }

                var next = new List<GraphGroupKey[]>();
                foreach (var set in sets)
                {
                    foreach (var option in options)
                    {
                        var copy = (GraphGroupKey[])set.Clone();
                        copy[i] = option;
                        next.Add(copy);
                    }
                }

                sets = next;
            }

            return sets;
        }

        // Length-prefixed, so no value can be mistaken for a separator. The text comes first: it is also the tie-break order.
        private static string GroupId(GraphGroupKey[] keys)
        {
            var sb = new StringBuilder();
            foreach (var k in keys)
            {
                Part(sb, k.Value);
                Part(sb, k.NodeKey);
            }

            return sb.ToString();

            static void Part(StringBuilder b, string? s)
            {
                if (s is null) b.Append("-;");
                else b.Append(s).Append(':').Append(s.Length.ToString(CultureInfo.InvariantCulture)).Append(';');
            }
        }

        // ---- distance --------------------------------------------------------------------------------------

        private static double Gap(in Aabb a, in Aabb b)
        {
            var x = Math.Max(0, Math.Max(a.MinX - b.MaxX, b.MinX - a.MaxX));
            var y = Math.Max(0, Math.Max(a.MinY - b.MaxY, b.MinY - a.MaxY));
            var z = Math.Max(0, Math.Max(a.MinZ - b.MaxZ, b.MinZ - a.MaxZ));
            return Math.Sqrt(x * x + y * y + z * z);
        }

        public GraphPage<GraphNearPair> Near(GraphNodeFilter a, GraphNodeFilter b, double maxDistance, bool nearestOnly = false, string? cursor = null, int limit = DefaultLimit, CancellationToken ct = default)
        {
            RequireRead();
            ct.ThrowIfCancellationRequested();
            CheckLimit(limit);
            if (!(maxDistance >= 0 && maxDistance <= MaxNearDistance))
                throw new GraphStoreException("bad-filter", "maxDistance must be between 0 and " + MaxNearDistance.ToString("F0", CultureInfo.InvariantCulture) + " metres");
            var offset = DecodeCursor(cursor, 'd');
            var st = _state;
            var listA = Boxed(st, Matching(st, a, ct));
            var listB = Boxed(st, Matching(st, b, ct));
            var pairs = new List<(double Distance, int A, int B)>();
            var truncated = false;

            // Few enough pairs: compare them all. Otherwise ask the grid for the candidates around each A.
            var all = (long)listA.Count * listB.Count <= MaxOverlapVisits;
            HashSet<int>? wanted = all ? null : new HashSet<int>(listB);
            int[]? stamp = all ? null : new int[st.SlotCount];
            var candidates = all ? listB : new List<int>();
            var epoch = 0;
            var budget = MaxOverlapVisits;
            var iter = 0;
            foreach (var slotA in listA)
            {
                var boxA = st.Boxes[slotA];
                if (!all)
                {
                    candidates.Clear();
                    var reach = new Aabb(boxA.MinX - maxDistance, boxA.MinY - maxDistance, boxA.MinZ - maxDistance,
                        boxA.MaxX + maxDistance, boxA.MaxY + maxDistance, boxA.MaxZ + maxDistance);
                    if (!st.Grid.Query(reach, candidates, stamp!, ref epoch, ref budget))
                        throw new GraphStoreException("too-much-work", "too many boxes to compare; narrow the filters or lower maxDistance");
                    candidates.Sort();
                }

                var best = (Distance: double.MaxValue, B: -1);
                foreach (var slotB in candidates)
                {
                    if ((++iter & 4095) == 0) ct.ThrowIfCancellationRequested();
                    if (slotB == slotA || (wanted != null && !wanted.Contains(slotB))) continue;
                    var distance = Gap(boxA, st.Boxes[slotB]);
                    if (distance > maxDistance) continue;
                    if (nearestOnly)
                    {
                        if (distance < best.Distance) best = (distance, slotB);
                        continue;
                    }

                    if (pairs.Count >= MaxNearPairs)
                    {
                        truncated = true;
                        break;
                    }

                    pairs.Add((distance, slotA, slotB));
                }

                if (best.B >= 0) pairs.Add((best.Distance, slotA, best.B));
                if (truncated) break;
            }

            pairs.Sort((x, y) =>
            {
                var c = x.Distance.CompareTo(y.Distance);
                if (c == 0) c = x.A.CompareTo(y.A);
                return c != 0 ? c : x.B.CompareTo(y.B);
            });

            var items = new List<GraphNearPair>();
            for (var i = offset; i < pairs.Count && items.Count < limit; i++)
                items.Add(new GraphNearPair(st.Nodes[pairs[i].A]!, st.Nodes[pairs[i].B]!, pairs[i].Distance));
            var next = offset + items.Count < pairs.Count ? EncodeCursor('d', Generation, offset + items.Count) : null;
            return new GraphPage<GraphNearPair>(items, pairs.Count, next, truncated);
        }

        private static List<int> Boxed(State st, List<int> slots)
        {
            slots.RemoveAll(s => !st.Boxes[s].IsSet);
            return slots;
        }

        // ---- connectivity ----------------------------------------------------------------------------------

        private sealed class Walk
        {
            /// <summary>Reached slots in breadth-first order, the start first.</summary>
            public readonly List<int> Order = new List<int>();

            public readonly Dictionary<int, (int Depth, int Parent)> Seen = new Dictionary<int, (int Depth, int Parent)>();
        }

        // Breadth first over joined elements. Linear in the network's size: every element and connection is visited once.
        private static Walk WalkFrom(State st, int start, Matcher? within, Matcher? stopAt, HashSet<int> without, int until, CancellationToken ct)
        {
            var walk = new Walk();
            walk.Order.Add(start);
            walk.Seen[start] = (0, -1);
            for (var i = 0; i < walk.Order.Count; i++)
            {
                if ((i & 255) == 255) ct.ThrowIfCancellationRequested();
                var cur = walk.Order[i];
                if (cur == until) break;
                if (i > 0 && stopAt != null && stopAt.Test(cur)) continue;
                var depth = walk.Seen[cur].Depth + 1;
                foreach (var next in Joined(st, cur))
                {
                    if (walk.Seen.ContainsKey(next) || without.Contains(next)) continue;
                    if (within != null && !within.Test(next)) continue;
                    walk.Seen[next] = (depth, cur);
                    walk.Order.Add(next);
                }
            }

            return walk;
        }

        private static HashSet<int> ResolveAll(State st, IReadOnlyList<string>? references)
        {
            var set = new HashSet<int>();
            if (references is null) return set;
            if (references.Count > MaxWithout)
                throw new GraphStoreException("bad-filter", "without takes at most " + MaxWithout.ToString(CultureInfo.InvariantCulture) + " elements");
            foreach (var r in references) set.Add(Resolve(st, r));
            return set;
        }

        private static Matcher? Optional(State st, GraphNodeFilter? filter, CancellationToken ct) => filter is null ? null : new Matcher(st, filter, ct);

        private static GraphTraceHit Hit(State st, Walk walk, int slot)
        {
            var (depth, parent) = walk.Seen[slot];
            return new GraphTraceHit(st.Nodes[slot]!, depth, GraphEdgeKinds.ConnectsTo, st.Nodes[parent]!.Key);
        }

        public GraphTraceResult TraceElements(string startKey, int maxDepth, int limit = DefaultLimit, CancellationToken ct = default)
        {
            RequireRead();
            ct.ThrowIfCancellationRequested();
            CheckLimit(limit);
            if (maxDepth < 0 || maxDepth > MaxTraceDepth)
                throw new ArgumentOutOfRangeException(nameof(maxDepth), maxDepth, "maxDepth must be between 0 and " + MaxTraceDepth.ToString(CultureInfo.InvariantCulture));
            var st = _state;
            var start = Resolve(st, startKey);
            var hits = new List<GraphTraceHit>();
            var seen = new HashSet<int> { start };
            var queue = new Queue<(int Slot, int Depth)>();
            queue.Enqueue((start, 0));
            while (queue.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var (cur, depth) = queue.Dequeue();
                if (depth >= maxDepth) break;
                foreach (var next in Joined(st, cur))
                {
                    if (!seen.Add(next)) continue;
                    if (hits.Count >= limit) return new GraphTraceResult(hits, true);
                    hits.Add(new GraphTraceHit(st.Nodes[next]!, depth + 1, GraphEdgeKinds.ConnectsTo, st.Nodes[cur]!.Key));
                    queue.Enqueue((next, depth + 1));
                }
            }

            return new GraphTraceResult(hits, false);
        }

        public GraphReachResult Reach(GraphReachRequest request, CancellationToken ct = default)
        {
            RequireRead();
            if (request is null) throw new ArgumentNullException(nameof(request));
            ct.ThrowIfCancellationRequested();
            CheckLimit(request.Limit);
            var offset = DecodeCursor(request.Cursor, 'r');
            var st = _state;
            var start = Resolve(st, request.Start);
            var without = ResolveAll(st, request.Without);
            if (without.Contains(start)) throw new GraphStoreException("bad-filter", "the start element is also in without");
            if (request.LostOnly && without.Count == 0) throw new GraphStoreException("bad-filter", "lostOnly needs without");
            var within = Optional(st, request.Within, ct);
            var stopAt = Optional(st, request.StopAt, ct);
            var match = new Matcher(st, request.Match, ct);

            var walk = WalkFrom(st, start, within, stopAt, without, -1, ct);
            Walk? left = null;
            if (request.LostOnly)
            {
                left = walk;
                walk = WalkFrom(st, start, within, stopAt, new HashSet<int>(), -1, ct);
            }

            var reached = 0;
            var matched = new List<int>();
            for (var i = 1; i < walk.Order.Count; i++)
            {
                var slot = walk.Order[i];
                if (left != null && (left.Seen.ContainsKey(slot) || without.Contains(slot))) continue;
                reached++;
                if (match.Test(slot)) matched.Add(slot);
            }

            if (request.FarthestFirst) matched.Reverse();
            var items = new List<GraphTraceHit>();
            for (var i = offset; i < matched.Count && items.Count < request.Limit; i++) items.Add(Hit(st, walk, matched[i]));
            var next = offset + items.Count < matched.Count ? EncodeCursor('r', Generation, offset + items.Count) : null;
            return new GraphReachResult(reached, new GraphPage<GraphTraceHit>(items, matched.Count, next, false));
        }

        public IReadOnlyList<GraphNode>? Path(string from, string to, GraphNodeFilter? within = null, IReadOnlyList<string>? without = null, CancellationToken ct = default)
        {
            RequireRead();
            ct.ThrowIfCancellationRequested();
            var st = _state;
            var start = Resolve(st, from);
            var end = Resolve(st, to);
            var walk = WalkFrom(st, start, Optional(st, within, ct), null, ResolveAll(st, without), end, ct);
            if (!walk.Seen.ContainsKey(end)) return null;
            var path = new List<GraphNode>();
            for (var slot = end; slot >= 0; slot = walk.Seen[slot].Parent) path.Add(st.Nodes[slot]!);
            path.Reverse();
            return path;
        }
    }
}
