using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using RvtDevHarness.Core.Graph;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Graph
{
    /// <summary>
    /// The agent-facing surface of the model graph: a few tools that take a JSON object and answer with a JSON object of at most
    /// <see cref="MaxResultBytes"/>. Lists are tables ({"columns":[...],"rows":[[...]]}) because repeating the names in every row
    /// costs an agent several times the tokens. Everything except <c>sql</c> goes through <see cref="GraphQueries"/> and so works on
    /// any storage engine; <c>sql</c> is offered when the store is a <see cref="SqliteGraphStore"/>.
    /// </summary>
    public sealed class GraphToolbox
    {
        public const int MaxResultBytes = 16 * 1024;

        /// <summary>What an agent needs to know before its first call. <see cref="SqlGuide"/> is the part about the sql tool.</summary>
        public const string Guide = @"The Revit model as a graph: nodes (kinds: element, element-type, level, space, system, connector, document, link-instance) joined by directed edges (on-level, in-space, in-system, hosted-on, instance-of, in-model, has-connector, connects-to, links-to). Lengths are metres; other quantities have the unit in the property name (Area_m2, Flow_L_per_s), or end in @internal when they are in Revit's own units (feet-based).
Tools:
- overview {}: documents (the scanned model and its links), levels, element counts per category, systems, the most common property names per kind, and this guide. Start here. A type's properties (manufacturer, rated values) are on its element-type node.
- find {filter..., order_by?, desc?, fields?: [extra columns], limit?, offset?, group_by?: [fields], measures?: [""sum:Area_m2""]}: elements that match, or one row per group with its count and measures (sum, avg, min, max). Set kind to look at spaces, levels, systems or types.
- get {ids}: everything about each node: properties, box, level, space, systems, type, host, hosted elements, connected elements.
- trace {start, within?: filter, stop_at?: filter, without?: [ids], max_hops?, match?: filter, group_by?, farthest_first?, fields?, limit?}: every element reachable through connections, with its number of hops. within keeps the walk inside matching elements, match only selects what is listed.
- impact {source, removed: [ids], within?, match?, group_by?, fields?, limit?}: what can no longer be reached from source once the elements are removed.
- path {from, to, within?, without?}: the shortest connected route, with the elements strictly between.
- relate {a, b, via?: [edge kinds], max_hops?}: how two nodes are related: what they share, their connected route, and the shortest chain over any relationships.
- near {a: filter, b: filter, max_distance, nearest_only?, limit?}: pairs whose boxes are within a distance (0 = touching or overlapping), nearest first.
Filter: {kind?, document?, category?, name?, level?, space?, system?, connected?, ids?, where?: {field: value or {gt|ge|lt|le|ne|contains|exists: value}}, related?: [{edge, direction?: ""out""|""in"", none?: true, to?: filter}]}. Text matches the whole value ignoring case; * stands for anything, as in ""*Supply Air*"". Example, spaces without lighting: {""kind"":""space"",""related"":[{""edge"":""in-space"",""direction"":""in"",""none"":true,""to"":{""category"":""Lighting Fixtures""}}]}.
Fields: name, category, kind, uid, ifc_class, document, min_x..max_z, connections (number of directly connected elements), level, space, system, host, type, or any property name.
An id is an element's uid.";

        public const string SqlGuide = @"- sql {query, limit?}: one read-only SQLite SELECT, for anything the other tools do not cover. Tables:
  node(node_id, uid, key, document, kind, name, category, ifc_class, min_x..max_z, props JSON, transform). props ->> 'Area_m2' reads a property.
  edge(kind, from_node, to_node): on-level, in-space, in-system, instance-of, in-model go from the element to the level, space, system, type, document; hosted-on from the hosted element to its host; has-connector from the element to its connector; connects-to between connectors.
  view element(node_id, uid, name, category, ifc_class, document (its title; node.document is a key), level, space, space_uid, host_uid, min_x..max_z, props): one row per element.
  view connection(from_node, to_node): elements joined to each other, every joint once in either direction. For reachability use a recursive CTE with UNION (not UNION ALL) over it.
  box(node_id, min_x, max_x, min_y, max_y, min_z, max_z): R*Tree over all boxes, for spatial joins.";

        private const int MaxSharedRows = 100;

        private readonly IGraphViewSource _source;
        private readonly SqliteGraphStore? _sql;

        public GraphToolbox(IGraphViewSource source)
        {
            _source = source ?? throw new ArgumentNullException(nameof(source));
            _sql = source as SqliteGraphStore;
        }

        public IReadOnlyList<string> Tools => new[] { "overview", "find", "get", "trace", "impact", "path", "relate", "near" }
            .Concat(_sql is null ? Array.Empty<string>() : new[] { "sql" }).ToArray();

        /// <summary>
        /// Runs one tool. A refusal (bad arguments, unknown names, too much work) is an answer: {"error":{"code":...,"message":...}}.
        /// </summary>
        public string Call(string tool, string? argsJson, CancellationToken ct = default)
        {
            try
            {
                using (var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson!))
                {
                    var args = new Args(doc.RootElement, "the arguments");
                    return JsonCodec.Serialize(Run(tool, args, ct));
                }
            }
            catch (JsonException ex)
            {
                return Error("bad-args", "the arguments are not valid JSON: " + ex.Message);
            }
            catch (GraphStoreException ex)
            {
                return Error(ex.Code, ex.Message);
            }
        }

        private static string Error(string code, string message)
        {
            return JsonCodec.Serialize(new Dictionary<string, object?>
            {
                ["error"] = new Dictionary<string, object?> { ["code"] = code, ["message"] = message },
            });
        }

        private Dictionary<string, object?> Run(string tool, Args args, CancellationToken ct)
        {
            if (tool == "sql" && _sql != null) return Sql(args, ct);
            if (!Tools.Contains(tool)) throw Bad("unknown tool '" + tool + "'; use " + string.Join(", ", Tools));
            using (var view = _source.OpenView())
            {
                var call = new Request(view, ct);
                switch (tool)
                {
                    case "overview": return call.Overview(args);
                    case "find": return call.Find(args);
                    case "get": return call.Get(args);
                    case "trace": return call.Trace(args, lost: false);
                    case "impact": return call.Trace(args, lost: true);
                    case "path": return call.Path(args);
                    case "relate": return call.Relate(args);
                    default: return call.Near(args);
                }
            }
        }

        private Dictionary<string, object?> Sql(Args args, CancellationToken ct)
        {
            var query = args.Required("query");
            var limit = args.Int("limit") ?? GraphSql.MaxRows;
            args.Done();
            var result = GraphSql.Query(_sql!, query, limit, ct);
            var answer = new Dictionary<string, object?>();
            Table(answer, result.Columns, result.Rows.Select(r => r.ToArray()), result.Rows.Count, result.More ? "the query has more rows than the limit" : null);
            return answer;
        }

        private static GraphStoreException Bad(string message) => new GraphStoreException("bad-args", message);

        // Adds columns, rows and, when rows had to be left out, how many are shown and why.
        private static void Table(Dictionary<string, object?> answer, IReadOnlyList<string> columns, IEnumerable<object?[]> rows, int available, string? more = null)
        {
            var room = MaxResultBytes - 400 - Encoding.UTF8.GetByteCount(JsonCodec.Serialize(answer)) - Encoding.UTF8.GetByteCount(JsonCodec.Serialize(columns.ToArray()));
            var kept = new List<object?>();
            foreach (var row in rows)
            {
                room -= Encoding.UTF8.GetByteCount(JsonCodec.Serialize(row)) + 1;
                if (room < 0)
                {
                    more = "the answer is limited to 16 KB; ask for fewer rows or columns, or group";
                    break;
                }

                kept.Add(row);
            }

            answer["columns"] = columns.ToArray();
            answer["rows"] = kept.ToArray();
            if (more is null && kept.Count >= available) return;
            answer["shown"] = kept.Count;
            answer["more"] = more ?? "raise limit to see the rest";
        }

        /// <summary>One tool call over one view.</summary>
        private sealed class Request
        {
            private readonly IGraphView _view;
            private readonly GraphQueries _q;
            private readonly CancellationToken _ct;
            private readonly bool _oneDocument;

            public Request(IGraphView view, CancellationToken ct)
            {
                _view = view;
                _ct = ct;
                _q = new GraphQueries(view, ct);
                _oneDocument = _q.Nodes(new GraphFilter { Kind = GraphNodeKinds.Document }).Count <= 1;
            }

            // The short uid when it is unambiguous; the key when the graph also holds linked models.
            private string Id(GraphRow row) => _oneDocument ? row.Uid : row.Key;

            private string[] Names(GraphRow row, string edgeKind) => _q.Related(row.Id, edgeKind, EdgeDirection.Out).Select(r => r.Name).ToArray();

            private static object? One(string[] names) => names.Length == 0 ? null : names.Length == 1 ? names[0] : (object)names;

            private object? Cell(GraphRow row, string field)
            {
                var relation = GraphQueries.RelationOf(field);
                if (relation == GraphEdgeKinds.HostedOn)
                    return One(_q.Related(row.Id, relation, EdgeDirection.Out).Select(Id).ToArray());
                return relation != null ? One(Names(row, relation)) : _q.Value(row, field);
            }

            // The most entries of each list in an overview. A name that is left out still works in every tool.
            private const int MaxOverviewEntries = 60;
            private static readonly string[] Standard = { "id", "name", "category", "level", "space" };

            private object?[] Cells(GraphRow row, IReadOnlyList<string> fields)
            {
                return new object?[] { Id(row), row.Name, row.Category, One(Names(row, GraphEdgeKinds.OnLevel)), One(Names(row, GraphEdgeKinds.InSpace)) }
                    .Concat(fields.Select(f => Cell(row, f))).ToArray();
            }

            public Dictionary<string, object?> Overview(Args args)
            {
                args.Done();
                var counts = _view.Counts();
                var systems = _q.Nodes(new GraphFilter { Kind = GraphNodeKinds.System }, "name").Select(r => r.Name).Distinct().ToList();
                var levels = _q.Nodes(new GraphFilter { Kind = GraphNodeKinds.Level }, "name").Select(r => r.Name).ToList();
                var categories = _view.Categories(GraphNodeKinds.Element).OrderByDescending(p => p.Value).ToList();
                var properties = new[] { GraphNodeKinds.Element, GraphNodeKinds.Space, GraphNodeKinds.ElementType, GraphNodeKinds.System }
                    .Select(kind => (Kind: kind, Names: _view.PropertyNames(kind, _ct))).ToList();

                // The guide has to arrive whole, so the lists give way until the answer fits.
                for (var most = MaxOverviewEntries; ; most /= 2)
                {
                    var cut = false;
                    IEnumerable<T> Some<T>(IReadOnlyList<T> all)
                    {
                        cut |= all.Count > most;
                        return all.Take(most);
                    }

                    var answer = new Dictionary<string, object?>
                    {
                        ["guide"] = Guide + "\n" + SqlGuide,
                        ["documents"] = _q.Nodes(new GraphFilter { Kind = GraphNodeKinds.Document }).Select(r => _q.DocumentTitle(r.Document)).ToArray(),
                        ["levels"] = Some(levels).ToArray(),
                        ["nodes"] = counts.NodesByKind.Where(p => p.Value > 0).ToDictionary(p => p.Key, p => (object?)p.Value),
                        ["edges"] = counts.EdgesByKind.Where(p => p.Value > 0).ToDictionary(p => p.Key, p => (object?)p.Value),
                        ["elements_by_category"] = Some(categories).ToDictionary(p => p.Key.Length == 0 ? "(none)" : p.Key, p => (object?)p.Value),
                        ["system_names"] = Some(systems).ToArray(),
                    };
                    foreach (var (kind, names) in properties) answer[kind.Replace("element-type", "type") + "_properties"] = Some(names).ToArray();
                    if (cut)
                    {
                        answer["more"] = "lists stop after " + most.ToString(CultureInfo.InvariantCulture) + " entries. All categories: "
                            + "find {\"group_by\":[\"category\"]}; all systems: find {\"kind\":\"system\"}; a node's properties: get";
                    }

                    if (most == 0 || Encoding.UTF8.GetByteCount(JsonCodec.Serialize(answer)) <= MaxResultBytes - 400) return answer;
                }
            }

            public Dictionary<string, object?> Find(Args args)
            {
                var filter = args.Filter();
                filter.Kind ??= filter.Ids is null ? GraphNodeKinds.Element : null;
                var orderBy = args.Text("order_by");
                var descending = args.Flag("desc") ?? false;
                var fields = args.Texts("fields") ?? Array.Empty<string>();
                var limit = args.Int("limit") ?? GraphQueries.DefaultLimit;
                var offset = args.Int("offset") ?? 0;
                var groupBy = args.Texts("group_by");
                // The count is always given, so asking for it as a measure is not a mistake worth refusing.
                var measures = args.Texts("measures")?.Where(m => m != "count").ToArray();
                args.Done();
                CheckPage(limit, offset);

                if (groupBy != null || measures != null)
                {
                    if (orderBy != null && orderBy != "count" && (measures is null || !measures.Contains(orderBy)))
                        throw Bad("groups are ordered by \"count\" or by one of the measures");
                    var rows = _q.Nodes(filter);
                    var grouped = new Dictionary<string, object?> { ["total"] = rows.Count };
                    Groups(grouped, rows, groupBy, measures, orderBy, ascending: orderBy != null && !descending, limit);
                    Notes(grouped, rows, filter, (groupBy ?? Array.Empty<string>()).Concat((measures ?? Array.Empty<string>()).Select(m => Measure(m).Field)));
                    return grouped;
                }

                var found = _q.Nodes(filter, orderBy, descending);
                var answer = new Dictionary<string, object?> { ["total"] = found.Count };
                Notes(answer, found, filter, fields.Concat(orderBy is null ? Array.Empty<string>() : new[] { orderBy }));
                var page = found.Skip(offset).Take(limit).ToList();
                Table(answer, Standard.Concat(fields).ToArray(), page.Select(r => Cells(r, fields)), page.Count,
                    offset + page.Count < found.Count ? "raise limit or use offset to see the rest" : null);
                return answer;
            }

            private static void CheckPage(int limit, int offset)
            {
                if (limit < 1 || limit > GraphQueries.MaxLimit)
                    throw new GraphStoreException("bad-limit", "limit must be between 1 and " + GraphQueries.MaxLimit.ToString(CultureInfo.InvariantCulture));
                if (offset < 0) throw new GraphStoreException("bad-limit", "offset must not be negative");
            }

            // An unknown property gives empty cells or an empty answer, which reads like a fact about the model. Say so.
            private void Notes(Dictionary<string, object?> answer, IReadOnlyList<GraphRow> rows, GraphFilter filter, IEnumerable<string> fields)
            {
                var missing = new List<string>();
                foreach (var name in fields.Concat((filter.Where ?? Array.Empty<GraphFieldCondition>()).Select(w => w.Field)).Distinct())
                {
                    var property = GraphQueries.PropertyOf(name);
                    if (property is null || rows.Any(r => r.Props.ContainsKey(property))) continue;
                    if (_view.PropertyNames(filter.Kind, _ct).Contains(property)) continue;
                    missing.Add(property);
                }

                if (missing.Count > 0) answer["note"] = "the model data has no property named " + string.Join(", ", missing.Select(m => "'" + m + "'"));
            }

            private static GraphMeasure Measure(string text)
            {
                var colon = text.IndexOf(':');
                if (colon > 0 && Enum.TryParse<GraphMeasureOp>(text.Substring(0, colon), ignoreCase: true, out var op) && !char.IsDigit(text[0]))
                    return new GraphMeasure(op, text.Substring(colon + 1));
                throw Bad("a measure is written \"sum:<field>\", with sum, avg, min or max; '" + text + "' is not");
            }

            private void Groups(Dictionary<string, object?> answer, IReadOnlyList<GraphRow> rows, string[]? groupBy, string[]? measures,
                string? orderBy, bool ascending, int limit)
            {
                groupBy ??= Array.Empty<string>();
                measures ??= Array.Empty<string>();
                var by = orderBy is null || orderBy == "count" ? -1 : Array.IndexOf(measures, orderBy);
                var result = _q.Aggregate(new GraphAggregateRequest
                {
                    GroupBy = groupBy, Measures = measures.Select(Measure).ToList(), OrderByMeasure = by < 0 ? null : by, Ascending = ascending, Limit = limit,
                }, rows);
                answer["groups"] = result.GroupCount;

                // A related node is shown with its id: two spaces can have the same name.
                var columns = groupBy.SelectMany(f => GraphQueries.RelationOf(f) is null ? new[] { f } : new[] { f, f + "_id" });
                Table(answer, columns.Append("count").Concat(measures).ToArray(), result.Groups.Select(g =>
                    g.Keys.SelectMany(k => GraphQueries.RelationOf(k.Field) is null ? new object?[] { k.Value } : new object?[] { k.Value, ShortKey(k.NodeKey) })
                        .Append(g.Count).Concat(g.Measures.Select(m => m.Value is double v ? (object?)Math.Round(v, 6) : null)).ToArray()), result.GroupCount);
            }

            private string? ShortKey(string? key)
            {
                return key is null || !_oneDocument ? key : key.Substring(key.IndexOf(GraphKeys.DocumentSeparator) + 1);
            }

            public Dictionary<string, object?> Get(Args args)
            {
                var ids = args.Texts("ids") ?? throw Bad("'ids' is missing");
                args.Done();
                var nodes = new List<object?>();
                var answer = new Dictionary<string, object?>();
                var room = MaxResultBytes - 300;
                foreach (var id in ids)
                {
                    Dictionary<string, object?> one;
                    try
                    {
                        one = Describe(_q.Resolve(id));
                    }
                    catch (GraphStoreException ex) when (ex.Code == "unknown-key" || ex.Code == "ambiguous-key")
                    {
                        one = new Dictionary<string, object?> { ["id"] = id, ["error"] = ex.Message };
                    }

                    room -= Encoding.UTF8.GetByteCount(JsonCodec.Serialize(one)) + 1;
                    if (room < 0)
                    {
                        answer["more"] = "the answer is limited to 16 KB; " + (ids.Length - nodes.Count).ToString(CultureInfo.InvariantCulture)
                                         + " of the ids are left out, starting with '" + id + "'";
                        break;
                    }

                    nodes.Add(one);
                }

                answer["nodes"] = nodes.ToArray();
                return answer;
            }

            private Dictionary<string, object?> Describe(GraphRow row)
            {
                var d = new Dictionary<string, object?> { ["id"] = Id(row), ["kind"] = row.Kind, ["name"] = row.Name };
                if (row.Category != null) d["category"] = row.Category;
                if (row.IfcClass != null) d["ifc_class"] = row.IfcClass;
                foreach (var field in new[] { "level", "space", "system", "type", "host" })
                {
                    var value = Cell(row, field);
                    if (value != null) d[field] = value;
                }

                if (row.Box.IsSet) d["box"] = new object?[] { row.Box.MinX, row.Box.MinY, row.Box.MinZ, row.Box.MaxX, row.Box.MaxY, row.Box.MaxZ };
                if (row.Props.Count > 0) d["properties"] = row.Props;
                if (row.Kind == GraphNodeKinds.Element) Some(d, "connected", _q.Connected(row.Id));
                foreach (var incoming in _view.Links(row.Id, EdgeDirection.In).GroupBy(l => l.EdgeKind, StringComparer.Ordinal))
                {
                    // Members of a level, space or system can be thousands: say how many, and list hosted elements only.
                    if (incoming.Key == GraphEdgeKinds.HostedOn) Some(d, "hosts", incoming.Select(l => _view.Get(l.Other)).ToList());
                    else d["incoming_" + incoming.Key] = incoming.Count();
                }

                return d;
            }

            private void Some(Dictionary<string, object?> d, string name, IReadOnlyList<GraphRow> rows)
            {
                if (rows.Count == 0) return;
                d[name] = rows.Take(MaxSharedRows).Select(r => (object?)new object?[] { Id(r), r.Category, r.Name }).ToArray();
                if (rows.Count > MaxSharedRows) d[name + "_total"] = rows.Count;
            }

            public Dictionary<string, object?> Trace(Args args, bool lost)
            {
                var request = new GraphReachRequest
                {
                    Start = args.Required(lost ? "source" : "start"),
                    Without = args.Texts(lost ? "removed" : "without"),
                    LostOnly = lost,
                    Within = args.Filter("within"),
                    StopAt = lost ? null : args.Filter("stop_at"),
                    MaxHops = lost ? null : args.Int("max_hops"),
                    Match = args.Filter("match"),
                    FarthestFirst = !lost && (args.Flag("farthest_first") ?? false),
                };
                var groupBy = args.Texts("group_by");
                var fields = args.Texts("fields") ?? Array.Empty<string>();
                var limit = args.Int("limit") ?? GraphQueries.DefaultLimit;
                args.Done();
                CheckPage(limit, 0);

                var result = _q.Reach(request);
                var rows = result.Hits.Select(h => h.Row).ToList();
                var answer = new Dictionary<string, object?> { [lost ? "lost" : "reached"] = result.Reached, ["matched"] = rows.Count, ["by_category"] = ByCategory(rows) };
                if (groupBy != null)
                {
                    Groups(answer, rows, groupBy, null, null, ascending: false, limit);
                    return answer;
                }

                Table(answer, new[] { "hops" }.Concat(Standard).Concat(fields).ToArray(),
                    result.Hits.Take(limit).Select(h => new object?[] { h.Hops }.Concat(Cells(h.Row, fields)).ToArray()), rows.Count);
                return answer;
            }

            private static Dictionary<string, object?> ByCategory(IEnumerable<GraphRow> rows)
            {
                return rows.GroupBy(r => r.Category ?? "(none)", StringComparer.Ordinal).OrderByDescending(g => g.Count()).ToDictionary(g => g.Key, g => (object?)g.Count());
            }

            public Dictionary<string, object?> Path(Args args)
            {
                var from = args.Required("from");
                var to = args.Required("to");
                var within = args.Filter("within");
                var without = args.Texts("without");
                args.Done();
                return Route(_q.Path(from, to, within, without));
            }

            private Dictionary<string, object?> Route(IReadOnlyList<GraphRow>? route)
            {
                if (route is null) return new Dictionary<string, object?> { ["connected"] = false };
                var between = route.Skip(1).Take(route.Count - 2).ToList();
                var answer = new Dictionary<string, object?>
                {
                    ["connected"] = true, ["elements_between"] = between.Count, ["between_by_category"] = ByCategory(between),
                };
                Table(answer, new[] { "id", "category", "name", "level" },
                    route.Select(r => new object?[] { Id(r), r.Category, r.Name, One(Names(r, GraphEdgeKinds.OnLevel)) }), route.Count);
                return answer;
            }

            public Dictionary<string, object?> Relate(Args args)
            {
                var a = args.Required("a");
                var b = args.Required("b");
                var via = args.Texts("via");
                var maxHops = args.Int("max_hops") ?? 6;
                args.Done();
                var r = _q.Relate(a, b, via, maxHops);
                var answer = new Dictionary<string, object?>
                {
                    ["shared"] = r.Shared.Take(MaxSharedRows).Select(s => (object?)new object?[] { s.EdgeKind, Id(s.Node), s.Node.Name }).ToArray(),
                    ["connected"] = r.Route != null,
                };
                if (r.Route != null)
                {
                    var between = r.Route.Skip(1).Take(r.Route.Count - 2).ToList();
                    answer["connected_route"] = new Dictionary<string, object?>
                    {
                        ["elements_between"] = between.Count,
                        ["by_category"] = ByCategory(between),
                        ["equipment_on_the_way"] = between.Where(x => (x.Category ?? "").EndsWith("Equipment", StringComparison.Ordinal))
                            .Take(MaxSharedRows).Select(x => (object?)new object?[] { Id(x), x.Category, x.Name }).ToArray(),
                    };
                }

                if (r.Chain is null)
                {
                    answer["chain"] = null;
                    answer["note"] = "no chain of at most " + maxHops.ToString(CultureInfo.InvariantCulture) + " relationships";
                }
                else
                {
                    answer["chain"] = r.Chain.Select(s => (object?)new object?[]
                    {
                        s.EdgeKind is null ? null : s.Forward ? s.EdgeKind : s.EdgeKind + " (reversed)", Id(s.Node), s.Node.Kind, s.Node.Name,
                    }).ToArray();
                }

                return answer;
            }

            public Dictionary<string, object?> Near(Args args)
            {
                var a = args.Filter("a") ?? throw Bad("'a' is missing");
                var b = args.Filter("b") ?? throw Bad("'b' is missing");
                var distance = args.Number("max_distance") ?? throw Bad("'max_distance' is missing");
                var nearest = args.Flag("nearest_only") ?? false;
                var limit = args.Int("limit") ?? GraphQueries.DefaultLimit;
                args.Done();
                CheckPage(limit, 0);
                a.Kind ??= a.Ids is null ? GraphNodeKinds.Element : null;
                b.Kind ??= b.Ids is null ? GraphNodeKinds.Element : null;
                var pairs = _q.Near(a, b, distance, nearest);
                var answer = new Dictionary<string, object?> { ["total_pairs"] = pairs.Count };
                Table(answer, new[] { "distance", "a", "a_name", "b", "b_name" },
                    pairs.Take(limit).Select(p => new object?[] { Math.Round(p.Distance, 4), Id(p.A), p.A.Name, Id(p.B), p.B.Name }), pairs.Count);
                return answer;
            }
        }

        /// <summary>
        /// The arguments of a call, read strictly: a member of the wrong type or a name nobody asked for is refused, because an ignored
        /// filter gives a wrong answer that looks right.
        /// </summary>
        private sealed class Args
        {
            private readonly Dictionary<string, JsonElement> _left = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            private readonly List<string> _known = new List<string>();
            private readonly string _what;

            public Args(JsonElement e, string what)
            {
                _what = what;
                if (e.ValueKind != JsonValueKind.Object) throw Bad(what + " must be a JSON object");
                foreach (var p in e.EnumerateObject())
                {
                    if (p.Value.ValueKind != JsonValueKind.Null) _left[p.Name] = p.Value;
                }
            }

            private bool Take(string name, out JsonElement value)
            {
                _known.Add(name);
                return _left.Remove(name, out value);
            }

            public void Done()
            {
                if (_left.Count > 0) throw Bad(_what + " do not take '" + _left.Keys.First() + "'; use " + string.Join(", ", _known));
            }

            // Agents write ids as numbers as often as strings.
            private static string TextOf(JsonElement e, string name)
            {
                if (e.ValueKind == JsonValueKind.String) return e.GetString()!;
                if (e.ValueKind == JsonValueKind.Number) return e.GetRawText();
                if (e.ValueKind == JsonValueKind.True) return "true";
                if (e.ValueKind == JsonValueKind.False) return "false";
                throw Bad("'" + name + "' must be text");
            }

            public string? Text(string name) => Take(name, out var e) ? TextOf(e, name) : null;

            public string Required(string name) => Text(name) ?? throw Bad("'" + name + "' is missing");

            public string[]? Texts(string name)
            {
                if (!Take(name, out var e)) return null;
                return e.ValueKind == JsonValueKind.Array ? e.EnumerateArray().Select(x => TextOf(x, name)).ToArray() : new[] { TextOf(e, name) };
            }

            public int? Int(string name)
            {
                if (!Take(name, out var e)) return null;
                return e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var i) ? i : throw Bad("'" + name + "' must be a whole number");
            }

            public double? Number(string name)
            {
                if (!Take(name, out var e)) return null;
                return e.ValueKind == JsonValueKind.Number ? e.GetDouble() : throw Bad("'" + name + "' must be a number");
            }

            public bool? Flag(string name)
            {
                if (!Take(name, out var e)) return null;
                return e.ValueKind == JsonValueKind.True || e.ValueKind == JsonValueKind.False ? e.GetBoolean() : throw Bad("'" + name + "' must be true or false");
            }

            public GraphFilter? Filter(string name)
            {
                if (!Take(name, out var e)) return null;
                var inner = new Args(e, "the members of '" + name + "'");
                var filter = inner.Filter();
                inner.Done();
                return filter;
            }

            public GraphFilter Filter()
            {
                return new GraphFilter
                {
                    Kind = Text("kind"),
                    Document = Text("document"),
                    Category = Text("category"),
                    Name = Text("name"),
                    Level = Text("level"),
                    Space = Text("space"),
                    System = Text("system"),
                    Connected = Flag("connected"),
                    Ids = Texts("ids"),
                    Where = Conditions(),
                    Related = RelatedConditions(),
                };
            }

            private List<GraphFieldCondition>? Conditions()
            {
                if (!Take("where", out var e)) return null;
                if (e.ValueKind != JsonValueKind.Object) throw Bad("'where' must be an object of field names");
                var list = new List<GraphFieldCondition>();
                foreach (var p in e.EnumerateObject())
                {
                    if (p.Value.ValueKind == JsonValueKind.Null)
                    {
                        list.Add(new GraphFieldCondition { Field = p.Name, Op = GraphCompare.Missing });
                    }
                    else if (p.Value.ValueKind != JsonValueKind.Object)
                    {
                        list.Add(new GraphFieldCondition { Field = p.Name, Op = GraphCompare.Eq, Value = TextOf(p.Value, p.Name) });
                    }
                    else
                    {
                        foreach (var c in p.Value.EnumerateObject())
                        {
                            if (c.Name == "exists")
                            {
                                if (c.Value.ValueKind != JsonValueKind.True && c.Value.ValueKind != JsonValueKind.False) throw Bad("'exists' must be true or false");
                                list.Add(new GraphFieldCondition { Field = p.Name, Op = c.Value.GetBoolean() ? GraphCompare.Exists : GraphCompare.Missing });
                                continue;
                            }

                            list.Add(new GraphFieldCondition { Field = p.Name, Op = Compare(c.Name), Value = TextOf(c.Value, p.Name) });
                        }
                    }
                }

                return list;
            }

            private static GraphCompare Compare(string name)
            {
                switch (name)
                {
                    case "eq": return GraphCompare.Eq;
                    case "ne": return GraphCompare.Ne;
                    case "gt": return GraphCompare.Gt;
                    case "ge": return GraphCompare.Ge;
                    case "lt": return GraphCompare.Lt;
                    case "le": return GraphCompare.Le;
                    case "contains": return GraphCompare.Contains;
                    default: throw Bad("unknown comparison '" + name + "'; use eq, ne, gt, ge, lt, le, contains, exists");
                }
            }

            private List<GraphRelatedCondition>? RelatedConditions()
            {
                if (!Take("related", out var e)) return null;
                var items = e.ValueKind == JsonValueKind.Array ? e.EnumerateArray().ToArray() : new[] { e };
                var list = new List<GraphRelatedCondition>();
                foreach (var item in items)
                {
                    var r = new Args(item, "the members of 'related'");
                    var direction = r.Text("direction") ?? "out";
                    if (direction != "out" && direction != "in") throw Bad("'direction' must be \"out\" or \"in\"");
                    list.Add(new GraphRelatedCondition
                    {
                        EdgeKind = r.Required("edge"),
                        Direction = direction == "out" ? EdgeDirection.Out : EdgeDirection.In,
                        None = r.Flag("none") ?? false,
                        Filter = r.Filter("to"),
                    });
                    r.Done();
                }

                return list;
            }
        }
    }
}
