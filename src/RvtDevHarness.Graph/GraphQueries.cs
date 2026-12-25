using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using RvtDevHarness.Core.Graph;

namespace RvtDevHarness.Graph
{
    /// <summary>
    /// The questions an agent asks of the model graph: filters over properties and relationships, grouping, distance, connectivity
    /// and "how are these two related". Written once against <see cref="IGraphView"/>, so every storage engine answers alike.
    /// One instance serves one request. A request that exceeds <see cref="MaxVisits"/> is refused with <c>too-much-work</c> rather
    /// than answered in part.
    /// </summary>
    public sealed class GraphQueries
    {
        public const int DefaultLimit = 50;
        public const int MaxLimit = 500;

        /// <summary>Filters nested through <see cref="GraphRelatedCondition.Filter"/>, the outermost included.</summary>
        public const int MaxFilterDepth = 4;

        /// <summary>Conditions (where + related) in one filter, nested ones included.</summary>
        public const int MaxFilterConditions = 20;

        public const int MaxGroupBy = 4;
        public const int MaxMeasures = 10;

        /// <summary>References (ids, without, start) one list may hold.</summary>
        public const int MaxReferences = 500;

        /// <summary>Hops <see cref="Relate"/> may search.</summary>
        public const int MaxRelateHops = 12;

        /// <summary>The work one request may do: rows scanned, edges followed and boxes compared.</summary>
        public const long MaxVisits = 20_000_000;

        /// <summary>The step name of a connector joint in <see cref="GraphStep.EdgeKind"/>.</summary>
        public const string ConnectedStep = "connected";

        private const double MaxNearDistance = 1e6;

        private readonly IGraphView _view;
        private readonly CancellationToken _ct;
        private readonly long _maxVisits;
        private long _visits;

        private Dictionary<string, string>? _titles;
        private readonly Dictionary<string, List<string>> _categories = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        public GraphQueries(IGraphView view, CancellationToken ct = default)
            : this(view, MaxVisits, ct)
        {
        }

        // The budget is a parameter so a test can reach it on a small graph.
        internal GraphQueries(IGraphView view, long maxVisits, CancellationToken ct)
        {
            _view = view ?? throw new ArgumentNullException(nameof(view));
            _maxVisits = maxVisits;
            _ct = ct;
            ct.ThrowIfCancellationRequested();
        }

        private void Visit(int count = 1)
        {
            var before = _visits;
            _visits += count;
            if (before >> 10 != _visits >> 10) _ct.ThrowIfCancellationRequested();
            if (_visits > _maxVisits)
                throw new GraphStoreException("too-much-work", "the request looks at too much of the model; narrow it by kind, category, level or system");
        }

        private static string Num(int n) => n.ToString(CultureInfo.InvariantCulture);

        // ---- fields ----------------------------------------------------------------------------------------

        /// <summary>The edge kind behind a relation field, or null for any other field.</summary>
        public static string? RelationOf(string field)
        {
            switch (field)
            {
                case "level": return GraphEdgeKinds.OnLevel;
                case "space": return GraphEdgeKinds.InSpace;
                case "system": return GraphEdgeKinds.InSystem;
                case "host": return GraphEdgeKinds.HostedOn;
                case "type": return GraphEdgeKinds.InstanceOf;
                default: return null;
            }
        }

        private static void CheckField(string? field, bool relationsAllowed)
        {
            if (string.IsNullOrEmpty(field)) throw new GraphStoreException("bad-field", "a field name is empty");
            if (!relationsAllowed && RelationOf(field!) != null)
                throw new GraphStoreException("bad-field", "'" + field + "' is a relationship and can be filtered on or grouped by, but not compared or measured");
        }

        /// <summary>The property a field name stands for, or null when it is a built-in field.</summary>
        public static string? PropertyOf(string field)
        {
            if (field.StartsWith(GraphFields.PropPrefix, StringComparison.Ordinal)) return field.Substring(GraphFields.PropPrefix.Length);
            return GraphFields.BuiltIn.Contains(field) || GraphFields.Relations.Contains(field) ? null : field;
        }

        /// <summary>The title of a document, which is what agents and people know it by; its key when two documents share the title.</summary>
        public string DocumentTitle(string key) => Titles.TryGetValue(key, out var title) ? title : key;

        private IEnumerable<string> Categories(string kind)
        {
            if (!_categories.TryGetValue(kind, out var names)) _categories[kind] = names = _view.Categories(kind).Keys.ToList();
            return names;
        }

        private Dictionary<string, string> Titles
        {
            get
            {
                if (_titles is null)
                {
                    var documents = _view.Scan(new GraphScan(GraphNodeKinds.Document, null), _ct).ToList();
                    _titles = documents.ToDictionary(d => d.Document, d => documents.Count(o => o.Name == d.Name) == 1 ? d.Name : d.Document, StringComparer.Ordinal);
                }

                return _titles;
            }
        }

        /// <summary>The value of a field that is not a relation; null when the node does not have it.</summary>
        public object? Value(GraphRow row, string field)
        {
            var property = PropertyOf(field);
            if (property != null) return row.Props.TryGetValue(property, out var v) ? v : null;
            var box = row.Box;
            switch (field)
            {
                case "name": return row.Name;
                case "category": return row.Category;
                case "kind": return row.Kind;
                case "uid": return row.Uid;
                case "ifc_class": return row.IfcClass;
                case "document": return DocumentTitle(row.Document);
                case GraphFields.Connections: return Joined(row.Id).Count;
            }

            if (!box.IsSet) return null;
            switch (field)
            {
                case "min_x": return box.MinX;
                case "min_y": return box.MinY;
                case "min_z": return box.MinZ;
                case "max_x": return box.MaxX;
                case "max_y": return box.MaxY;
                case "max_z": return box.MaxZ;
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
                case double d:
                    number = d;
                    break;
                case int i:
                    number = i;
                    break;
                case long l:
                    number = l;
                    break;
                case string s:
                    if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out number)) return false;
                    break;
                default:
                    return false;
            }

            return double.IsFinite(number);
        }

        // ---- lookups ---------------------------------------------------------------------------------------

        /// <summary>A node by key, or by uid when only one document has it.</summary>
        public GraphRow Resolve(string? reference)
        {
            if (!string.IsNullOrEmpty(reference))
            {
                Visit();
                var row = _view.Find(reference!);
                if (row != null) return row;
                var matches = _view.FindByUid(reference!);
                if (matches.Count == 1) return matches[0];
                if (matches.Count > 1)
                    throw new GraphStoreException("ambiguous-key", "more than one document has '" + reference + "'; use '<document>|<uid>'");
            }

            throw new GraphStoreException("unknown-key", "there is no node '" + reference + "' in the graph");
        }

        private List<GraphRow> ResolveAll(IReadOnlyList<string> references, string what)
        {
            if (references.Count > MaxReferences)
                throw new GraphStoreException("bad-filter", what + " takes at most " + Num(MaxReferences) + " ids");
            var rows = new List<GraphRow>();
            var seen = new HashSet<long>();
            foreach (var r in references)
            {
                var row = Resolve(r);
                if (seen.Add(row.Id)) rows.Add(row);
            }

            return rows;
        }

        private IReadOnlyList<long> Joined(long id)
        {
            var joined = _view.Joined(id);
            Visit(1 + joined.Count);
            return joined;
        }

        /// <summary>The nodes at the other end of one edge kind.</summary>
        public IReadOnlyList<GraphRow> Related(long id, string edgeKind, EdgeDirection direction)
        {
            var rows = new List<GraphRow>();
            foreach (var link in _view.Links(id, direction))
            {
                Visit();
                if (string.Equals(link.EdgeKind, edgeKind, StringComparison.Ordinal)) rows.Add(_view.Get(link.Other));
            }

            return rows;
        }

        /// <summary>The elements directly joined to an element.</summary>
        public IReadOnlyList<GraphRow> Connected(long id) => Joined(id).Select(_view.Get).ToList();

        // ---- filters ---------------------------------------------------------------------------------------

        /// <summary>A checked filter; relation names are resolved to nodes once.</summary>
        private sealed class Matcher
        {
            private readonly GraphQueries _q;
            private readonly GraphFilter _f;
            private readonly HashSet<long>? _ids;
            private readonly HashSet<string>? _documents;
            private readonly HashSet<long>? _levels;
            private readonly HashSet<long>? _spaces;
            private readonly HashSet<long>? _systems;
            private readonly List<(GraphRelatedCondition Condition, Matcher? Match)> _related = new List<(GraphRelatedCondition, Matcher?)>();

            public Matcher(GraphQueries q, GraphFilter? filter)
                : this(q, filter ?? new GraphFilter(), 1, new int[1])
            {
            }

            private Matcher(GraphQueries q, GraphFilter f, int depth, int[] conditions)
            {
                _q = q;
                _f = f;
                if (depth > MaxFilterDepth) throw new GraphStoreException("bad-filter", "related filters nest at most " + Num(MaxFilterDepth) + " deep");
                conditions[0] += (f.Where?.Count ?? 0) + (f.Related?.Count ?? 0);
                if (conditions[0] > MaxFilterConditions)
                    throw new GraphStoreException("bad-filter", "a filter has at most " + Num(MaxFilterConditions) + " conditions");
                if (f.Kind != null && !GraphNodeKinds.IsValid(f.Kind))
                    throw new GraphStoreException("bad-filter", "unknown kind '" + f.Kind + "'; use " + string.Join(", ", GraphNodeKinds.All));
                foreach (var w in f.Where ?? Array.Empty<GraphFieldCondition>())
                {
                    CheckField(w.Field, relationsAllowed: false);
                    if (w.Value is null && w.Op != GraphCompare.Exists && w.Op != GraphCompare.Missing)
                        throw new GraphStoreException("bad-filter", "the condition on '" + w.Field + "' needs a value");
                }

                foreach (var r in f.Related ?? Array.Empty<GraphRelatedCondition>())
                {
                    if (!GraphEdgeKinds.IsValid(r.EdgeKind))
                        throw new GraphStoreException("invalid-edge", "unknown edge kind '" + r.EdgeKind + "'; use " + string.Join(", ", GraphEdgeKinds.All));
                    _related.Add((r, r.Filter is null ? null : new Matcher(q, r.Filter, depth + 1, conditions)));
                }

                if (f.Ids != null) _ids = new HashSet<long>(q.ResolveAll(f.Ids, "ids").Select(r => r.Id));
                if (f.Document != null)
                {
                    _documents = new HashSet<string>(q.Titles.Where(t => t.Key == f.Document || Like(t.Value, f.Document)).Select(t => t.Key), StringComparer.Ordinal);
                    if (_documents.Count == 0)
                        throw new GraphStoreException("unknown-name", "no document is named '" + f.Document + "'; the graph holds " + string.Join(", ", q.Titles.Values.Select(t => "'" + t + "'")));
                }

                if (f.Category != null)
                {
                    var kinds = f.Kind is null ? GraphNodeKinds.All : new[] { f.Kind };
                    if (!kinds.Any(k => q.Categories(k).Any(c => Like(c, f.Category))))
                        throw new GraphStoreException("unknown-name", "the model has no " + (f.Kind ?? "node") + " of category '" + f.Category + "'; overview lists the categories it has");
                }

                _levels = Named(GraphNodeKinds.Level, f.Level);
                _spaces = Named(GraphNodeKinds.Space, f.Space);
                _systems = Named(GraphNodeKinds.System, f.System);
            }

            // A name that matches nothing is refused: an empty answer to a misspelt level reads like a fact about the model.
            private HashSet<long>? Named(string kind, string? wanted)
            {
                if (wanted is null) return null;
                var found = new HashSet<long>();
                foreach (var row in _q._view.Scan(new GraphScan(kind, null), _q._ct))
                {
                    _q.Visit();
                    if (Like(row.Name, wanted) || string.Equals(row.Key, wanted, StringComparison.Ordinal) || string.Equals(row.Uid, wanted, StringComparison.Ordinal))
                        found.Add(row.Id);
                }

                if (found.Count == 0) throw new GraphStoreException("unknown-name", "no " + kind + " is named '" + wanted + "'");
                return found;
            }

            /// <summary>The nodes that can match, from the narrowest index at hand. Ascending.</summary>
            public IEnumerable<GraphRow> Candidates()
            {
                var from = _ids;
                if (from is null && (_spaces ?? _systems ?? _levels) is HashSet<long> owners)
                {
                    var kind = _spaces != null ? GraphEdgeKinds.InSpace : _systems != null ? GraphEdgeKinds.InSystem : GraphEdgeKinds.OnLevel;
                    from = new HashSet<long>();
                    foreach (var owner in owners)
                    {
                        foreach (var link in _q._view.Links(owner, EdgeDirection.In))
                        {
                            _q.Visit();
                            if (string.Equals(link.EdgeKind, kind, StringComparison.Ordinal)) from.Add(link.Other);
                        }
                    }
                }

                return from is null
                    ? _q._view.Scan(new GraphScan(_f.Kind, _f.Category != null && _f.Category.All(c => c < 128 && c != '*') ? _f.Category : null,
                        (_f.Where ?? Array.Empty<GraphFieldCondition>()).Any(w => PropertyOf(w.Field) != null)), _q._ct)
                    : from.OrderBy(id => id).Select(_q._view.Get);
            }

            public bool Test(GraphRow n)
            {
                _q.Visit();
                if (_ids != null && !_ids.Contains(n.Id)) return false;
                if (_f.Kind != null && !string.Equals(n.Kind, _f.Kind, StringComparison.Ordinal)) return false;
                if (_documents != null && !_documents.Contains(n.Document)) return false;
                if (_f.Category != null && !Like(n.Category, _f.Category)) return false;
                if (_f.Name != null && !Like(n.Name, _f.Name)) return false;
                if (_levels != null || _spaces != null || _systems != null || _related.Count > 0)
                {
                    if (!TestLinks(n)) return false;
                }

                foreach (var w in _f.Where ?? Array.Empty<GraphFieldCondition>())
                {
                    if (!Compare(_q.Value(n, w.Field), w)) return false;
                }

                return _f.Connected is null || _q.Joined(n.Id).Count > 0 == _f.Connected.Value;
            }

            private bool TestLinks(GraphRow n)
            {
                var outs = _q._view.Links(n.Id, EdgeDirection.Out);
                if (!Any(outs, GraphEdgeKinds.OnLevel, _levels) || !Any(outs, GraphEdgeKinds.InSpace, _spaces) || !Any(outs, GraphEdgeKinds.InSystem, _systems))
                    return false;
                foreach (var (condition, match) in _related)
                {
                    var links = condition.Direction == EdgeDirection.Out ? outs : _q._view.Links(n.Id, EdgeDirection.In);
                    var found = false;
                    foreach (var link in links)
                    {
                        _q.Visit();
                        if (!string.Equals(link.EdgeKind, condition.EdgeKind, StringComparison.Ordinal)) continue;
                        if (match != null && !match.Test(_q._view.Get(link.Other))) continue;
                        found = true;
                        break;
                    }

                    if (found == condition.None) return false;
                }

                return true;
            }

            private bool Any(IReadOnlyList<GraphLink> links, string kind, HashSet<long>? wanted)
            {
                if (wanted is null) return true;
                foreach (var link in links)
                {
                    _q.Visit();
                    if (string.Equals(link.EdgeKind, kind, StringComparison.Ordinal) && wanted.Contains(link.Other)) return true;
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
                    : string.Compare(text, w.Value, StringComparison.OrdinalIgnoreCase);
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

        /// <summary>Whole-value match ignoring case; <c>*</c> stands for any run of characters.</summary>
        internal static bool Like(string? text, string pattern)
        {
            if (text is null) return false;
            if (pattern.IndexOf('*') < 0) return string.Equals(text, pattern, StringComparison.OrdinalIgnoreCase);
            var parts = pattern.Split('*');
            var first = parts[0];
            var last = parts[parts.Length - 1];
            if (text.Length < first.Length + last.Length) return false;
            if (!text.StartsWith(first, StringComparison.OrdinalIgnoreCase) || !text.EndsWith(last, StringComparison.OrdinalIgnoreCase)) return false;
            var at = first.Length;
            var end = text.Length - last.Length;
            for (var i = 1; i < parts.Length - 1; i++)
            {
                var found = text.IndexOf(parts[i], at, end - at, StringComparison.OrdinalIgnoreCase);
                if (found < 0) return false;
                at = found + parts[i].Length;
            }

            return true;
        }

        private List<GraphRow> Matching(GraphFilter? filter)
        {
            var match = new Matcher(this, filter);
            var rows = new List<GraphRow>();
            foreach (var row in match.Candidates())
            {
                if (match.Test(row)) rows.Add(row);
            }

            return rows;
        }

        // ---- nodes -----------------------------------------------------------------------------------------

        /// <summary>
        /// The matching nodes, all of them. With <paramref name="orderBy"/>, numbers come before text and nodes without the field
        /// come last in both directions; ties keep store order.
        /// </summary>
        public IReadOnlyList<GraphRow> Nodes(GraphFilter? filter, string? orderBy = null, bool descending = false)
        {
            if (orderBy != null) CheckField(orderBy, relationsAllowed: false);
            var rows = Matching(filter);
            if (orderBy is null) return rows;
            var keyed = rows.Select(r => new SortKey(r, Value(r, orderBy))).ToList();
            keyed.Sort((x, y) => SortKey.Compare(x, y, descending));
            return keyed.Select(k => k.Row).ToList();
        }

        private readonly struct SortKey
        {
            public readonly GraphRow Row;
            private readonly int _class; // 0 number, 1 text, 2 missing
            private readonly double _number;
            private readonly string? _text;

            public SortKey(GraphRow row, object? value)
            {
                Row = row;
                _text = TryNumber(value, out _number) ? null : Text(value);
                _class = value is null ? 2 : _text is null ? 0 : 1;
            }

            public static int Compare(SortKey x, SortKey y, bool descending)
            {
                if (x._class != y._class) return x._class.CompareTo(y._class);
                var c = x._class == 0 ? x._number.CompareTo(y._number) : string.CompareOrdinal(x._text, y._text);
                if (c != 0) return descending ? -c : c;
                return x.Row.Id.CompareTo(y.Row.Id);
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

        public GraphAggregateResult Aggregate(GraphAggregateRequest request)
        {
            if (request is null) throw new ArgumentNullException(nameof(request));
            return Aggregate(request, null);
        }

        /// <summary>The same over rows a caller already has, such as the elements a trace reached (the request's filter is not applied).</summary>
        public GraphAggregateResult Aggregate(GraphAggregateRequest request, IReadOnlyList<GraphRow>? rows)
        {
            var groupBy = request.GroupBy ?? Array.Empty<string>();
            var measures = request.Measures ?? Array.Empty<GraphMeasure>();
            CheckLimit(request.Limit);
            if (groupBy.Count > MaxGroupBy) throw new GraphStoreException("bad-field", "group_by takes at most " + Num(MaxGroupBy) + " fields");
            if (measures.Count > MaxMeasures) throw new GraphStoreException("bad-field", "at most " + Num(MaxMeasures) + " measures");
            foreach (var field in groupBy) CheckField(field, relationsAllowed: true);
            foreach (var m in measures) CheckField(m.Field, relationsAllowed: false);
            if (request.OrderByMeasure is int by && (by < 0 || by >= measures.Count))
                throw new GraphStoreException("bad-field", "the ordering does not name one of the measures");

            rows ??= Matching(request.Filter);
            var groups = new Dictionary<string, GroupState>(StringComparer.Ordinal);
            foreach (var row in rows)
            {
                foreach (var keys in GroupKeys(row, groupBy))
                {
                    Visit();
                    var id = GroupId(keys);
                    if (!groups.TryGetValue(id, out var g)) groups[id] = g = new GroupState(keys, id, measures.Count);
                    g.Count++;
                    for (var i = 0; i < measures.Count; i++)
                    {
                        if (!TryNumber(Value(row, measures[i].Field), out var v)) continue;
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

            var result = order.Take(request.Limit).Select(g => new GraphGroup(g.Keys, g.Count,
                measures.Select((m, i) => new GraphMeasureValue(m, g.Result(m.Op, i), g.Values[i])).ToList())).ToList();
            return new GraphAggregateResult(rows.Count, order.Count, result);
        }

        private static void CheckLimit(int limit)
        {
            if (limit < 1 || limit > MaxLimit) throw new GraphStoreException("bad-limit", "limit must be between 1 and " + Num(MaxLimit));
        }

        // One key set per combination of related nodes: a node in two systems belongs to both groups.
        private List<GraphGroupKey[]> GroupKeys(GraphRow row, IReadOnlyList<string> groupBy)
        {
            var sets = new List<GraphGroupKey[]> { new GraphGroupKey[groupBy.Count] };
            for (var i = 0; i < groupBy.Count; i++)
            {
                var field = groupBy[i];
                var rel = RelationOf(field);
                var options = rel is null
                    ? new List<GraphGroupKey> { new GraphGroupKey(field, Text(Value(row, field)), null) }
                    : Related(row.Id, rel, EdgeDirection.Out).Select(o => new GraphGroupKey(field, o.Name, o.Key)).ToList();
                if (options.Count == 0) options.Add(new GraphGroupKey(field, null, null));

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

        // Length-suffixed, so no value can be mistaken for a separator. The text comes first: it is also the tie-break order.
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
                else b.Append(s).Append(':').Append(Num(s.Length)).Append(';');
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

        /// <summary>
        /// Pairs of matching nodes whose boxes are within a distance of each other, nearest first. When both filters match both
        /// nodes of a pair it is returned once in each order.
        /// </summary>
        public IReadOnlyList<GraphNearPair> Near(GraphFilter? a, GraphFilter? b, double maxDistance, bool nearestOnly = false)
        {
            if (!(maxDistance >= 0 && maxDistance <= MaxNearDistance))
                throw new GraphStoreException("bad-filter", "max_distance must be between 0 and 1000000 metres");
            var listA = Matching(a).Where(r => r.Box.IsSet).ToList();
            var listB = Matching(b).Where(r => r.Box.IsSet).ToList();
            var byId = listB.ToDictionary(r => r.Id);

            // Few enough pairs: compare them all. Otherwise ask the spatial index for the candidates around each A.
            var all = (long)listA.Count * listB.Count <= 1_000_000;
            var pairs = new List<GraphNearPair>();
            foreach (var rowA in listA)
            {
                IEnumerable<GraphRow> candidates = listB;
                if (!all)
                {
                    var box = rowA.Box;
                    candidates = _view.BoxCandidates(new Aabb(box.MinX - maxDistance, box.MinY - maxDistance, box.MinZ - maxDistance,
                            box.MaxX + maxDistance, box.MaxY + maxDistance, box.MaxZ + maxDistance))
                        .Where(byId.ContainsKey).OrderBy(id => id).Select(id => byId[id]);
                }

                GraphNearPair? best = null;
                foreach (var rowB in candidates)
                {
                    Visit();
                    if (rowB.Id == rowA.Id) continue;
                    var distance = Gap(rowA.Box, rowB.Box);
                    if (distance > maxDistance) continue;
                    if (!nearestOnly) pairs.Add(new GraphNearPair(rowA, rowB, distance));
                    else if (best is null || distance < best.Distance) best = new GraphNearPair(rowA, rowB, distance);
                }

                if (best != null) pairs.Add(best);
            }

            return pairs.OrderBy(p => p.Distance).ThenBy(p => p.A.Id).ThenBy(p => p.B.Id).ToList();
        }

        // ---- connectivity ----------------------------------------------------------------------------------

        private sealed class Walk
        {
            /// <summary>Reached nodes in breadth-first order, the start first.</summary>
            public readonly List<long> Order = new List<long>();

            public readonly Dictionary<long, (int Hops, long Previous)> Seen = new Dictionary<long, (int Hops, long Previous)>();
        }

        // Breadth first over joined elements: every element and joint is visited once.
        private Walk WalkFrom(long start, Matcher? within, Matcher? stopAt, HashSet<long> without, int maxHops, long until)
        {
            var walk = new Walk();
            walk.Order.Add(start);
            walk.Seen[start] = (0, start);
            for (var i = 0; i < walk.Order.Count; i++)
            {
                var cur = walk.Order[i];
                if (cur == until) break;
                var hops = walk.Seen[cur].Hops + 1;
                if (hops > maxHops) break;
                if (i > 0 && stopAt != null && stopAt.Test(_view.Get(cur))) continue;
                foreach (var next in Joined(cur))
                {
                    if (walk.Seen.ContainsKey(next) || without.Contains(next)) continue;
                    if (within != null && !within.Test(_view.Get(next))) continue;
                    walk.Seen[next] = (hops, cur);
                    walk.Order.Add(next);
                }
            }

            return walk;
        }

        private HashSet<long> Without(IReadOnlyList<string>? references)
        {
            return references is null ? new HashSet<long>() : new HashSet<long>(ResolveAll(references, "without").Select(r => r.Id));
        }

        private Matcher? Optional(GraphFilter? filter) => filter is null ? null : new Matcher(this, filter);

        /// <summary>The connected network around an element, or what is lost from it.</summary>
        public GraphReachResult Reach(GraphReachRequest request)
        {
            if (request is null) throw new ArgumentNullException(nameof(request));
            var start = Resolve(request.Start);
            var without = Without(request.Without);
            if (without.Contains(start.Id)) throw new GraphStoreException("bad-filter", "the start element is also in without");
            if (request.LostOnly && without.Count == 0) throw new GraphStoreException("bad-filter", "say which elements are removed");
            if (request.MaxHops is int hops && hops < 0) throw new GraphStoreException("bad-limit", "max_hops must not be negative");
            var within = Optional(request.Within);
            var stopAt = Optional(request.StopAt);
            var match = Optional(request.Match);
            var maxHops = request.MaxHops ?? int.MaxValue;

            var walk = WalkFrom(start.Id, within, stopAt, without, maxHops, -1);
            Walk? left = null;
            if (request.LostOnly)
            {
                left = walk;
                walk = WalkFrom(start.Id, within, stopAt, new HashSet<long>(), maxHops, -1);
            }

            var reached = 0;
            var hits = new List<GraphReachHit>();
            foreach (var id in walk.Order.Skip(1))
            {
                if (left != null && (left.Seen.ContainsKey(id) || without.Contains(id))) continue;
                reached++;
                var row = _view.Get(id);
                if (match != null && !match.Test(row)) continue;
                hits.Add(new GraphReachHit(row, walk.Seen[id].Hops, _view.Get(walk.Seen[id].Previous)));
            }

            if (request.FarthestFirst) hits.Reverse();
            return new GraphReachResult(reached, hits);
        }

        /// <summary>The shortest route between two elements through connectors, both ends included; null when there is none.</summary>
        public IReadOnlyList<GraphRow>? Path(string from, string to, GraphFilter? within = null, IReadOnlyList<string>? without = null)
        {
            return Route(Resolve(from), Resolve(to), Optional(within), Without(without));
        }

        private IReadOnlyList<GraphRow>? Route(GraphRow start, GraphRow end, Matcher? within, HashSet<long> without)
        {
            var walk = WalkFrom(start.Id, within, null, without, int.MaxValue, end.Id);
            if (!walk.Seen.ContainsKey(end.Id)) return null;
            var route = new List<GraphRow>();
            for (var id = end.Id; ; id = walk.Seen[id].Previous)
            {
                route.Add(_view.Get(id));
                if (id == start.Id) break;
            }

            route.Reverse();
            return route;
        }

        // ---- how are these two related ---------------------------------------------------------------------

        /// <summary>
        /// What two nodes have in common, whether they are connected, and the shortest chain of relationships between them.
        /// </summary>
        /// <param name="edgeKinds">
        /// The relationships the chain may use, either way round; null for all except in-model, on-level and instance-of, through
        /// which nearly everything is related to everything. Connector joints are always allowed and count as one hop.
        /// </param>
        public GraphRelation Relate(string a, string b, IReadOnlyList<string>? edgeKinds = null, int maxHops = 6)
        {
            if (maxHops < 1 || maxHops > MaxRelateHops)
                throw new GraphStoreException("bad-limit", "max_hops must be between 1 and " + Num(MaxRelateHops));
            var allowed = new HashSet<string>(edgeKinds ?? new[]
            {
                GraphEdgeKinds.HostedOn, GraphEdgeKinds.InSpace, GraphEdgeKinds.InSystem, GraphEdgeKinds.LinksTo,
            }, StringComparer.Ordinal);
            foreach (var kind in allowed)
            {
                if (!GraphEdgeKinds.IsValid(kind))
                    throw new GraphStoreException("invalid-edge", "unknown edge kind '" + kind + "'; use " + string.Join(", ", GraphEdgeKinds.All));
            }

            // Connectors are plumbing: a joint is one step from element to element.
            allowed.Remove(GraphEdgeKinds.HasConnector);
            allowed.Remove(GraphEdgeKinds.ConnectsTo);

            var rowA = Resolve(a);
            var rowB = Resolve(b);
            var ofB = new HashSet<(string, long)>();
            foreach (var link in _view.Links(rowB.Id, EdgeDirection.Out)) ofB.Add((link.EdgeKind, link.Other));
            var shared = new List<GraphShared>();
            foreach (var link in _view.Links(rowA.Id, EdgeDirection.Out))
            {
                Visit();
                if (rowA.Id != rowB.Id && ofB.Contains((link.EdgeKind, link.Other))) shared.Add(new GraphShared(link.EdgeKind, _view.Get(link.Other)));
            }

            return new GraphRelation(shared, Route(rowA, rowB, null, new HashSet<long>()), Chain(rowA, rowB, allowed, maxHops));
        }

        private IReadOnlyList<GraphStep>? Chain(GraphRow start, GraphRow end, HashSet<string> allowed, int maxHops)
        {
            var seen = new Dictionary<long, (int Hops, long Previous, string? Kind, bool Forward)> { [start.Id] = (0, start.Id, null, true) };
            var queue = new Queue<long>();
            queue.Enqueue(start.Id);
            while (queue.Count > 0 && !seen.ContainsKey(end.Id))
            {
                var cur = queue.Dequeue();
                var hops = seen[cur].Hops + 1;
                if (hops > maxHops) break;
                foreach (var next in Joined(cur)) Step(next, ConnectedStep, true);
                foreach (var direction in new[] { EdgeDirection.Out, EdgeDirection.In })
                {
                    foreach (var link in _view.Links(cur, direction))
                    {
                        Visit();
                        if (allowed.Contains(link.EdgeKind)) Step(link.Other, link.EdgeKind, direction == EdgeDirection.Out);
                    }
                }

                void Step(long next, string kind, bool forward)
                {
                    if (seen.ContainsKey(next)) return;
                    seen[next] = (hops, cur, kind, forward);
                    queue.Enqueue(next);
                }
            }

            if (!seen.ContainsKey(end.Id)) return null;
            var steps = new List<GraphStep>();
            for (var id = end.Id; ; id = seen[id].Previous)
            {
                var (_, _, kind, forward) = seen[id];
                steps.Add(new GraphStep(kind, forward, _view.Get(id)));
                if (id == start.Id) break;
            }

            steps.Reverse();
            return steps;
        }
    }
}
