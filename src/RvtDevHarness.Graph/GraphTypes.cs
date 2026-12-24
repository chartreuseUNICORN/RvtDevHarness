using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Threading.Tasks;
using HotChocolate;
using HotChocolate.Resolvers;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;
using RvtDevHarness.Core.Graph;

namespace RvtDevHarness.Graph
{
    // ---- parent values and inputs -----------------------------------------------------------------------------------

    /// <summary>The CLR shape of the <c>PaginationInput</c> input object. Absent or a null <c>limit</c> means the default page.</summary>
    internal sealed class PaginationInput
    {
        public string? Cursor { get; set; }

        public int? Limit { get; set; }
    }

    /// <summary>The CLR shape of the <c>NodeFilterInput</c> input object; maps 1:1 to <see cref="GraphNodeFilter"/>.</summary>
    internal sealed class NodeFilterInput
    {
        public string? Kind { get; set; }

        public string? Document { get; set; }

        public string? Category { get; set; }

        public string? NameContains { get; set; }
    }

    internal sealed class PaginationInfo
    {
        public PaginationInfo(string? cursor, int pageSize)
        {
            Cursor = cursor;
            PageSize = pageSize;
        }

        public string? Cursor { get; }

        public int PageSize { get; }
    }

    /// <summary>One page of nodes as the page types see it.</summary>
    internal sealed class NodePagePayload
    {
        public NodePagePayload(IReadOnlyList<GraphNode> items, int totalCount, string? nextCursor)
        {
            Items = items;
            TotalCount = totalCount;
            NextCursor = nextCursor;
        }

        public IReadOnlyList<GraphNode> Items { get; }

        public int TotalCount { get; }

        public string? NextCursor { get; }

        /// <summary>What a page resolver returns once the request's row budget has tripped.</summary>
        public static readonly NodePagePayload Empty = new NodePagePayload(Array.Empty<GraphNode>(), 0, null);

        public PaginationInfo Info => new PaginationInfo(NextCursor, Items.Count);
    }

    internal sealed class OverlapPagePayload
    {
        public OverlapPagePayload(IReadOnlyList<GraphOverlapPair> items, int totalCount, string? nextCursor, bool truncated)
        {
            Items = items;
            TotalCount = totalCount;
            NextCursor = nextCursor;
            Truncated = truncated;
        }

        public IReadOnlyList<GraphOverlapPair> Items { get; }

        public int TotalCount { get; }

        public string? NextCursor { get; }

        public bool Truncated { get; }

        public static readonly OverlapPagePayload Empty = new OverlapPagePayload(Array.Empty<GraphOverlapPair>(), 0, null, false);
    }

    internal sealed class TracePagePayload
    {
        public TracePagePayload(IReadOnlyList<GraphTraceHit> hits, bool truncated)
        {
            Hits = hits;
            Truncated = truncated;
        }

        public IReadOnlyList<GraphTraceHit> Hits { get; }

        public bool Truncated { get; }

        public static readonly TracePagePayload Empty = new TracePagePayload(Array.Empty<GraphTraceHit>(), false);
    }

    internal sealed class PropEntry
    {
        public PropEntry(string name, string? value, string valueType)
        {
            Name = name;
            Value = value;
            ValueType = valueType;
        }

        public string Name { get; }

        public string? Value { get; }

        public string ValueType { get; }
    }

    internal sealed class KindCountRow
    {
        public KindCountRow(string kind, int count)
        {
            Kind = kind;
            Count = count;
        }

        public string Kind { get; }

        public int Count { get; }
    }

    internal sealed class DocumentSummaryRow
    {
        public DocumentSummaryRow(string key, string title, bool isLink, bool stale)
        {
            Key = key;
            Title = title;
            IsLink = isLink;
            Stale = stale;
        }

        public string Key { get; }

        public string Title { get; }

        public bool IsLink { get; }

        public bool Stale { get; }
    }

    internal sealed class SummaryData
    {
        public SummaryData(int generation, IReadOnlyList<KindCountRow> nodeCounts, IReadOnlyList<KindCountRow> edgeCounts,
            IReadOnlyList<DocumentSummaryRow> documents, IReadOnlyList<string> staleDocuments, GraphFreshness? freshness)
        {
            Generation = generation;
            NodeCounts = nodeCounts;
            EdgeCounts = edgeCounts;
            Documents = documents;
            StaleDocuments = staleDocuments;
            Freshness = freshness;
        }

        public int Generation { get; }

        public IReadOnlyList<KindCountRow> NodeCounts { get; }

        public IReadOnlyList<KindCountRow> EdgeCounts { get; }

        public IReadOnlyList<DocumentSummaryRow> Documents { get; }

        public IReadOnlyList<string> StaleDocuments { get; }

        public GraphFreshness? Freshness { get; }

        public static readonly SummaryData Empty = new SummaryData(0, Array.Empty<KindCountRow>(), Array.Empty<KindCountRow>(),
            Array.Empty<DocumentSummaryRow>(), Array.Empty<string>(), null);
    }

    // ---- resolver helpers ---------------------------------------------------------------------------------------------

    internal static class GraphResolve
    {
        /// <summary>
        /// The size every page list is costed at: the default page. Neither this number nor the cost bounds the real work, because
        /// HC cannot slice through an input-object field (RS-26 Q3) and so costs a limit-500 page like a limit-50 one. The work is
        /// bounded by the store's hard 500 limit per call plus the per-request row budget (<see cref="GraphQueryOptions.MaxRowsPerRequest"/>),
        /// which every list and page resolver charges through <see cref="Charge"/>.
        /// </summary>
        internal const int AssumedPageSize = 50;

        internal static IGraphReader Reader(IResolverContext ctx) => ctx.RequestServices.GetRequiredService<IGraphReader>();

        /// <summary>
        /// Checked by every resolver BEFORE its store call: true once this request has blown its row budget. The resolver then returns
        /// an empty payload (or null) with no store call and no error of its own, so a refused request carries exactly one
        /// <c>too-many-rows</c> error (WP-KG.3 section 15).
        /// </summary>
        internal static bool IsTripped(IResolverContext ctx) => ctx.RequestServices.GetRequiredService<GraphRowBudget>().IsTripped;

        /// <summary>
        /// Called by every list or page resolver with the number of rows it is about to return (WP-KG.3 section 13). The charge that
        /// passes <see cref="GraphQueryOptions.MaxRowsPerRequest"/> throws <c>too-many-rows</c>; false means another resolver already
        /// tripped the budget, and the caller returns its empty payload. A resolver that returns a list and does not call this is a
        /// bug; <c>GraphSchemaTests.RowBudget_EveryListField_Charges_ItsRows</c> covers every list field.
        /// </summary>
        internal static bool Charge(IResolverContext ctx, int rows) => ctx.RequestServices.GetRequiredService<GraphRowBudget>().TryCharge(rows);

        /// <summary>The test seam: runs before every root resolver, with the request's cancellation token.</summary>
        internal static async Task Hook(IResolverContext ctx)
        {
            var h = ctx.RequestServices.GetRequiredService<GraphQueryHooks>();
            if (h.BeforeResolve != null) await h.BeforeResolve(ctx.RequestAborted).ConfigureAwait(false);
        }

        /// <summary>Runs one store call; a store refusal becomes a coded GraphQL error. Cancellation is never caught.</summary>
        internal static T Guard<T>(Func<T> call)
        {
            try
            {
                return call();
            }
            catch (GraphStoreException e)
            {
                throw GraphSchemaBuilder.StoreError(e);
            }
        }

        /// <summary>Argument absent or <c>limit</c> null means the default page; the limit goes to the store UNCHANGED (it refuses outside 1..500).</summary>
        internal static void Pagination(IResolverContext ctx, out string? cursor, out int limit)
        {
            var p = ctx.ArgumentValue<PaginationInput?>("pagination");
            cursor = p?.Cursor;
            limit = p?.Limit ?? GraphStore.DefaultLimit;
        }

        internal static GraphNodeFilter ToFilter(NodeFilterInput? f)
        {
            return new GraphNodeFilter
            {
                Kind = f?.Kind,
                Document = f?.Document,
                Category = f?.Category,
                NameContains = f?.NameContains,
            };
        }

        internal static int ClampInt(long v) => v > int.MaxValue ? int.MaxValue : v < 0 ? 0 : (int)v;

        internal static GraphNode? FirstNeighbour(IResolverContext ctx, string edgeKind, EdgeDirection direction)
        {
            if (IsTripped(ctx)) return null;
            var node = ctx.Parent<GraphNode>();
            var page = Guard(() => Reader(ctx).Neighbours(node.Key, edgeKind, direction, null, 1, ctx.RequestAborted));
            return page.Items.Count > 0 ? page.Items[0] : null;
        }

        internal static NodePagePayload NeighbourPage(IResolverContext ctx, string? edgeKind, EdgeDirection direction)
        {
            if (IsTripped(ctx)) return NodePagePayload.Empty;
            Pagination(ctx, out var cursor, out var limit);
            var node = ctx.Parent<GraphNode>();
            var page = Guard(() => Reader(ctx).Neighbours(node.Key, edgeKind, direction, cursor, limit, ctx.RequestAborted));
            if (!Charge(ctx, page.Items.Count)) return NodePagePayload.Empty;
            return new NodePagePayload(page.Items, page.TotalCount, page.NextCursor);
        }

        /// <summary>A single-object edge: the first neighbour over one edge kind and direction, or null.</summary>
        internal static void One<T>(IObjectTypeDescriptor d, string field, string edgeKind, EdgeDirection direction)
            where T : ObjectType
        {
            d.Field(field).Type<T>().Resolve(ctx => FirstNeighbour(ctx, edgeKind, direction));
        }

        /// <summary>A list edge: a page of neighbours over one edge kind and direction.</summary>
        internal static void Many<TPage>(IObjectTypeDescriptor d, string field, string edgeKind, EdgeDirection direction)
            where TPage : ObjectType
        {
            d.Field(field)
                .Argument("pagination", a => a.Type<PaginationInputType>())
                .Type<NonNullType<TPage>>()
                .ListSize(assumedSize: AssumedPageSize, sizedFields: ImmutableArray.Create("results"), requireOneSlicingArgument: false)
                .Resolve(ctx => NeighbourPage(ctx, edgeKind, direction));
        }

        /// <summary>The fields every kind type and <c>Node</c> share.</summary>
        internal static void Common(IObjectTypeDescriptor d)
        {
            d.Field("key").Type<NonNullType<StringType>>().Resolve(ctx => ctx.Parent<GraphNode>().Key);
            d.Field("uid").Type<NonNullType<StringType>>().Resolve(ctx => ctx.Parent<GraphNode>().Uid);
            d.Field("document").Type<NonNullType<StringType>>().Resolve(ctx => ctx.Parent<GraphNode>().Document);
            d.Field("name").Type<NonNullType<StringType>>().Resolve(ctx => ctx.Parent<GraphNode>().Name);
            d.Field("category").Type<StringType>().Resolve(ctx => ctx.Parent<GraphNode>().Category);
            d.Field("ifcClass").Type<StringType>().Resolve(ctx => ctx.Parent<GraphNode>().IfcClass);
            d.Field("boundingBox").Type<BoundingBoxGql>().Resolve(ctx => ctx.Parent<GraphNode>().Bbox);
            d.Field("props")
                .Type<NonNullType<ListType<NonNullType<PropGql>>>>()
                .ListSize(assumedSize: GraphLimits.MaxProps, requireOneSlicingArgument: false)
                .Resolve(ctx =>
                {
                    if (IsTripped(ctx)) return Array.Empty<PropEntry>();
                    var entries = PropEntries(ctx.Parent<GraphNode>());
                    return Charge(ctx, entries.Count) ? entries : Array.Empty<PropEntry>();
                });
        }

        internal static IReadOnlyList<PropEntry> PropEntries(GraphNode node)
        {
            var result = new List<PropEntry>();
            if (node.Props is null) return result;
            var names = new List<string>(node.Props.Keys);
            names.Sort(StringComparer.Ordinal);
            foreach (var name in names)
            {
                var (value, type) = Render(node.Props[name]);
                result.Add(new PropEntry(name, value, type));
            }

            return result;
        }

        private static (string? Value, string ValueType) Render(object? v)
        {
            switch (v)
            {
                case null:
                    return (null, "null");
                case string s:
                    return (s, "string");
                case bool b:
                    return (b ? "true" : "false", "bool");
                case long or int or short or byte or sbyte or ushort or uint:
                    return (Convert.ToInt64(v, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture), "long");
                case double dbl:
                    return (dbl.ToString("R", CultureInfo.InvariantCulture), "double");
                case float f:
                    return (((double)f).ToString("R", CultureInfo.InvariantCulture), "double");
                case IFormattable fmt:
                    return (fmt.ToString(null, CultureInfo.InvariantCulture), "string");
                default:
                    return (v.ToString(), "string");
            }
        }
    }

    // ---- input object types -------------------------------------------------------------------------------------------

    internal sealed class PaginationInputType : InputObjectType<PaginationInput>
    {
        protected override void Configure(IInputObjectTypeDescriptor<PaginationInput> d)
        {
            d.Name("PaginationInput");
            d.Field(x => x.Cursor).Type<StringType>();
            d.Field(x => x.Limit).Type<IntType>().DefaultValue(GraphStore.DefaultLimit);
        }
    }

    internal sealed class NodeFilterInputType : InputObjectType<NodeFilterInput>
    {
        protected override void Configure(IInputObjectTypeDescriptor<NodeFilterInput> d)
        {
            d.Name("NodeFilterInput");
            d.Field(x => x.Kind).Type<StringType>();
            d.Field(x => x.Document).Type<StringType>();
            d.Field(x => x.Category).Type<StringType>();
            d.Field(x => x.NameContains).Type<StringType>();
        }
    }

    // ---- query root ---------------------------------------------------------------------------------------------------

    internal sealed class QueryGql : ObjectType
    {
        protected override void Configure(IObjectTypeDescriptor d)
        {
            d.Name("Query");

            d.Field("node")
                .Description("One node by its key ('<document>|<uid>'), or null.")
                .Argument("key", a => a.Type<NonNullType<StringType>>())
                .Type<NodeGql>()
                .Resolve(async ctx =>
                {
                    await GraphResolve.Hook(ctx).ConfigureAwait(false);
                    if (GraphResolve.IsTripped(ctx)) return null;
                    var key = ctx.ArgumentValue<string>("key");
                    return GraphResolve.Guard(() => GraphResolve.Reader(ctx).GetByKey(key, ctx.RequestAborted));
                });

            Lookup<ElementGql>(d, "element", GraphNodeKinds.Element);
            Lookup<LevelGql>(d, "level", GraphNodeKinds.Level);
            Lookup<SpaceGql>(d, "space", GraphNodeKinds.Space);
            Lookup<SystemGql>(d, "system", GraphNodeKinds.System);
            Lookup<ElementTypeGql>(d, "elementType", GraphNodeKinds.ElementType);
            Lookup<ConnectorGql>(d, "connector", GraphNodeKinds.Connector);
            Lookup<LinkInstanceGql>(d, "linkInstance", GraphNodeKinds.LinkInstance);

            d.Field("document")
                .Description("A document node by its document key.")
                .Argument("key", a => a.Type<NonNullType<StringType>>())
                .Type<DocumentGql>()
                .Resolve(async ctx =>
                {
                    await GraphResolve.Hook(ctx).ConfigureAwait(false);
                    if (GraphResolve.IsTripped(ctx)) return null;
                    var key = ctx.ArgumentValue<string>("key");
                    var node = GraphResolve.Guard(() => GraphResolve.Reader(ctx).GetByDocumentAndUid(key, GraphKeys.DocumentUid, ctx.RequestAborted));
                    return node != null && node.Kind == GraphNodeKinds.Document ? node : null;
                });

            d.Field("nodes")
                .Description("Nodes matching a filter, in store order. 'kind' is shorthand for filter.kind; the two must agree.")
                .Argument("kind", a => a.Type<StringType>())
                .Argument("filter", a => a.Type<NodeFilterInputType>())
                .Argument("pagination", a => a.Type<PaginationInputType>())
                .Type<NonNullType<NodePageGql>>()
                .ListSize(assumedSize: GraphResolve.AssumedPageSize, sizedFields: ImmutableArray.Create("results"), requireOneSlicingArgument: false)
                .Cost(1000)
                .Resolve(async ctx =>
                {
                    await GraphResolve.Hook(ctx).ConfigureAwait(false);
                    var kind = ctx.ArgumentValue<string?>("kind");
                    var input = ctx.ArgumentValue<NodeFilterInput?>("filter");
                    if (kind != null && input?.Kind != null && !string.Equals(kind, input.Kind, StringComparison.Ordinal))
                        throw GraphSchemaBuilder.Error("bad-filter", "kind and filter.kind are both set and differ");
                    var filter = GraphResolve.ToFilter(input);
                    filter.Kind = kind ?? filter.Kind;
                    if (GraphResolve.IsTripped(ctx)) return NodePagePayload.Empty;
                    GraphResolve.Pagination(ctx, out var cursor, out var limit);
                    var page = GraphResolve.Guard(() => GraphResolve.Reader(ctx).Nodes(filter, cursor, limit, ctx.RequestAborted));
                    if (!GraphResolve.Charge(ctx, page.Items.Count)) return NodePagePayload.Empty;
                    return new NodePagePayload(page.Items, page.TotalCount, page.NextCursor);
                });

            d.Field("overlaps")
                .Description("Pairs (a, b) whose bounding boxes intersect, a matching filter a and b matching filter b. 'truncated' means a scan cap ended the search early.")
                .Argument("a", x => x.Type<NonNullType<NodeFilterInputType>>())
                .Argument("b", x => x.Type<NonNullType<NodeFilterInputType>>())
                .Argument("pagination", x => x.Type<PaginationInputType>())
                .Type<NonNullType<OverlapPageGql>>()
                .ListSize(assumedSize: GraphResolve.AssumedPageSize, sizedFields: ImmutableArray.Create("results"), requireOneSlicingArgument: false)
                .Cost(20000)
                .Resolve(async ctx =>
                {
                    await GraphResolve.Hook(ctx).ConfigureAwait(false);
                    var a = GraphResolve.ToFilter(ctx.ArgumentValue<NodeFilterInput?>("a"));
                    var b = GraphResolve.ToFilter(ctx.ArgumentValue<NodeFilterInput?>("b"));
                    if (GraphResolve.IsTripped(ctx)) return OverlapPagePayload.Empty;
                    GraphResolve.Pagination(ctx, out var cursor, out var limit);
                    var page = GraphResolve.Guard(() => GraphResolve.Reader(ctx).Overlaps(a, b, cursor, limit, ctx.RequestAborted));
                    if (!GraphResolve.Charge(ctx, page.Items.Count)) return OverlapPagePayload.Empty;
                    return new OverlapPagePayload(page.Items, page.TotalCount, page.NextCursor, page.Truncated);
                });

            d.Field("summary")
                .Description("Counts per node and edge kind, the documents with their stale flag, and how fresh the graph is.")
                .Type<NonNullType<SummaryGql>>()
                .Resolve(async ctx =>
                {
                    await GraphResolve.Hook(ctx).ConfigureAwait(false);
                    if (GraphResolve.IsTripped(ctx)) return SummaryData.Empty;
                    var reader = GraphResolve.Reader(ctx);
                    var ct = ctx.RequestAborted;
                    var counts = GraphResolve.Guard(() => reader.CountsByKind(ct));
                    var nodeCounts = new List<KindCountRow>();
                    foreach (var kind in GraphNodeKinds.All)
                        nodeCounts.Add(new KindCountRow(kind, counts.NodesByKind.TryGetValue(kind, out var n) ? GraphResolve.ClampInt(n) : 0));
                    var edgeCounts = new List<KindCountRow>();
                    foreach (var kind in GraphEdgeKinds.All)
                        edgeCounts.Add(new KindCountRow(kind, counts.EdgesByKind.TryGetValue(kind, out var n) ? GraphResolve.ClampInt(n) : 0));
                    var docs = new List<DocumentSummaryRow>();
                    foreach (var info in GraphResolve.Guard(() => reader.Documents(ct)))
                    {
                        var stale = GraphResolve.Guard(() => reader.IsDocumentStale(info.Key, ct));
                        docs.Add(new DocumentSummaryRow(info.Key, info.Title, info.IsLink, stale));
                    }

                    var staleDocuments = GraphResolve.Guard(() => reader.StaleDocuments(ct));
                    // The four summary lists are built here, selected or not, so they are charged here: one charge for the lot.
                    if (!GraphResolve.Charge(ctx, nodeCounts.Count + edgeCounts.Count + docs.Count + staleDocuments.Count)) return SummaryData.Empty;
                    var freshness = ctx.RequestServices.GetRequiredService<GraphFreshnessHolder>().Current;
                    return new SummaryData(GraphResolve.ClampInt(counts.Generation), nodeCounts, edgeCounts, docs, staleDocuments, freshness);
                });
        }

        /// <summary>A typed lookup by (document, uid); a node of another kind resolves to null.</summary>
        private static void Lookup<T>(IObjectTypeDescriptor d, string field, string kind)
            where T : ObjectType
        {
            d.Field(field)
                .Argument("document", a => a.Type<NonNullType<StringType>>())
                .Argument("uid", a => a.Type<NonNullType<StringType>>())
                .Type<T>()
                .Resolve(async ctx =>
                {
                    await GraphResolve.Hook(ctx).ConfigureAwait(false);
                    if (GraphResolve.IsTripped(ctx)) return null;
                    var document = ctx.ArgumentValue<string>("document");
                    var uid = ctx.ArgumentValue<string>("uid");
                    var node = GraphResolve.Guard(() => GraphResolve.Reader(ctx).GetByDocumentAndUid(document, uid, ctx.RequestAborted));
                    return node != null && string.Equals(node.Kind, kind, StringComparison.Ordinal) ? node : null;
                });
        }
    }

    // ---- the node kinds -----------------------------------------------------------------------------------------------

    internal sealed class NodeGql : ObjectType
    {
        protected override void Configure(IObjectTypeDescriptor d)
        {
            d.Name("Node");
            GraphResolve.Common(d);
            d.Field("kind").Type<NonNullType<StringType>>().Resolve(ctx => ctx.Parent<GraphNode>().Kind);
            d.Field("neighbours")
                .Description("Neighbouring nodes over one edge kind (or all), following the edges out (default) or in.")
                .Argument("edgeKind", a => a.Type<StringType>())
                .Argument("outgoing", a => a.Type<NonNullType<BooleanType>>().DefaultValue(true))
                .Argument("pagination", a => a.Type<PaginationInputType>())
                .Type<NonNullType<NodePageGql>>()
                .ListSize(assumedSize: GraphResolve.AssumedPageSize, sizedFields: ImmutableArray.Create("results"), requireOneSlicingArgument: false)
                .Resolve(ctx =>
                {
                    var edgeKind = ctx.ArgumentValue<string?>("edgeKind");
                    var outgoing = ctx.ArgumentValue<bool>("outgoing");
                    return GraphResolve.NeighbourPage(ctx, edgeKind, outgoing ? EdgeDirection.Out : EdgeDirection.In);
                });
        }
    }

    internal sealed class DocumentGql : ObjectType
    {
        protected override void Configure(IObjectTypeDescriptor d)
        {
            d.Name("Document");
            GraphResolve.Common(d);
            d.Field("title").Type<NonNullType<StringType>>().Resolve(ctx => Info(ctx)?.Title ?? ctx.Parent<GraphNode>().Name);
            d.Field("isLink").Type<NonNullType<BooleanType>>().Resolve(ctx => Info(ctx)?.IsLink ?? false);
            d.Field("stale").Type<NonNullType<BooleanType>>().Resolve(ctx =>
            {
                if (GraphResolve.IsTripped(ctx)) return false;
                var node = ctx.Parent<GraphNode>();
                return GraphResolve.Guard(() => GraphResolve.Reader(ctx).IsDocumentStale(node.Document, ctx.RequestAborted));
            });
            GraphResolve.Many<LinkInstancePageGql>(d, "links", GraphEdgeKinds.LinksTo, EdgeDirection.In);
        }

        private static GraphDocumentInfo? Info(IResolverContext ctx)
        {
            if (GraphResolve.IsTripped(ctx)) return null;
            var node = ctx.Parent<GraphNode>();
            foreach (var info in GraphResolve.Guard(() => GraphResolve.Reader(ctx).Documents(ctx.RequestAborted)))
            {
                if (string.Equals(info.Key, node.Document, StringComparison.Ordinal)) return info;
            }

            return null;
        }
    }

    internal sealed class LinkInstanceGql : ObjectType
    {
        protected override void Configure(IObjectTypeDescriptor d)
        {
            d.Name("LinkInstance");
            GraphResolve.Common(d);
            d.Field("transform").Type<ListType<NonNullType<FloatType>>>().Resolve(ctx =>
            {
                if (GraphResolve.IsTripped(ctx)) return null;
                var transform = ctx.Parent<GraphNode>().Transform;
                return transform != null && GraphResolve.Charge(ctx, transform.Length) ? transform : null;
            });
            GraphResolve.One<DocumentGql>(d, "linkedDocument", GraphEdgeKinds.LinksTo, EdgeDirection.Out);
        }
    }

    internal sealed class LevelGql : ObjectType
    {
        protected override void Configure(IObjectTypeDescriptor d)
        {
            d.Name("Level");
            GraphResolve.Common(d);
            GraphResolve.Many<NodePageGql>(d, "members", GraphEdgeKinds.OnLevel, EdgeDirection.In);
        }
    }

    internal sealed class SpaceGql : ObjectType
    {
        protected override void Configure(IObjectTypeDescriptor d)
        {
            d.Name("Space");
            GraphResolve.Common(d);
            GraphResolve.One<LevelGql>(d, "level", GraphEdgeKinds.OnLevel, EdgeDirection.Out);
            GraphResolve.Many<ElementPageGql>(d, "elements", GraphEdgeKinds.InSpace, EdgeDirection.In);
        }
    }

    internal sealed class SystemGql : ObjectType
    {
        protected override void Configure(IObjectTypeDescriptor d)
        {
            d.Name("System");
            GraphResolve.Common(d);
            GraphResolve.Many<ElementPageGql>(d, "members", GraphEdgeKinds.InSystem, EdgeDirection.In);
        }
    }

    internal sealed class ElementTypeGql : ObjectType
    {
        protected override void Configure(IObjectTypeDescriptor d)
        {
            d.Name("ElementType");
            GraphResolve.Common(d);
            GraphResolve.Many<ElementPageGql>(d, "instances", GraphEdgeKinds.InstanceOf, EdgeDirection.In);
        }
    }

    internal sealed class ElementGql : ObjectType
    {
        protected override void Configure(IObjectTypeDescriptor d)
        {
            d.Name("Element");
            GraphResolve.Common(d);
            GraphResolve.One<ElementTypeGql>(d, "type", GraphEdgeKinds.InstanceOf, EdgeDirection.Out);
            GraphResolve.One<LevelGql>(d, "level", GraphEdgeKinds.OnLevel, EdgeDirection.Out);
            GraphResolve.One<SpaceGql>(d, "space", GraphEdgeKinds.InSpace, EdgeDirection.Out);
            GraphResolve.One<ElementGql>(d, "host", GraphEdgeKinds.HostedOn, EdgeDirection.Out);
            GraphResolve.One<DocumentGql>(d, "model", GraphEdgeKinds.InModel, EdgeDirection.Out);
            GraphResolve.Many<ElementPageGql>(d, "hostedElements", GraphEdgeKinds.HostedOn, EdgeDirection.In);
            GraphResolve.Many<ConnectorPageGql>(d, "connectors", GraphEdgeKinds.HasConnector, EdgeDirection.Out);
            GraphResolve.Many<SystemPageGql>(d, "systems", GraphEdgeKinds.InSystem, EdgeDirection.Out);
            d.Field("connectedElements")
                .Description("Nodes reachable over out-edges (default has-connector and connects-to), breadth first, start excluded; "
                    + "each hit records its depth, the edge kind it was reached by and its parent. Has no cursor: raise the limit instead.")
                .Argument("maxDepth", a => a.Type<NonNullType<IntType>>())
                .Argument("edgeKinds", a => a.Type<ListType<NonNullType<StringType>>>())
                .Argument("pagination", a => a.Type<PaginationInputType>())
                .Type<NonNullType<TracePageGql>>()
                .ListSize(assumedSize: GraphResolve.AssumedPageSize, sizedFields: ImmutableArray.Create("results"), requireOneSlicingArgument: false)
                .Cost(100)
                .Resolve(ctx =>
                {
                    if (GraphResolve.IsTripped(ctx)) return TracePagePayload.Empty;
                    var maxDepth = ctx.ArgumentValue<int>("maxDepth");
                    var edgeKinds = ctx.ArgumentValue<List<string>?>("edgeKinds");
                    GraphResolve.Pagination(ctx, out var cursor, out var limit);
                    if (cursor != null)
                        throw GraphSchemaBuilder.Error("bad-cursor", "connectedElements has no cursor; raise limit");
                    if (maxDepth < 1 || maxDepth > GraphStore.MaxTraceDepth)
                        throw GraphSchemaBuilder.Error("bad-depth", "maxDepth must be between 1 and " + GraphStore.MaxTraceDepth.ToString(CultureInfo.InvariantCulture));
                    var node = ctx.Parent<GraphNode>();
                    var result = GraphResolve.Guard(() => GraphResolve.Reader(ctx).Trace(node.Key, maxDepth, edgeKinds, limit, ctx.RequestAborted));
                    if (!GraphResolve.Charge(ctx, result.Hits.Count)) return TracePagePayload.Empty;
                    return new TracePagePayload(result.Hits, result.Truncated);
                });
        }
    }

    internal sealed class ConnectorGql : ObjectType
    {
        protected override void Configure(IObjectTypeDescriptor d)
        {
            d.Name("Connector");
            GraphResolve.Common(d);
            GraphResolve.One<ElementGql>(d, "owner", GraphEdgeKinds.HasConnector, EdgeDirection.In);
            GraphResolve.Many<ConnectorPageGql>(d, "connectedTo", GraphEdgeKinds.ConnectsTo, EdgeDirection.Out);
        }
    }

    // ---- helper object types ------------------------------------------------------------------------------------------

    internal sealed class BoundingBoxGql : ObjectType
    {
        protected override void Configure(IObjectTypeDescriptor d)
        {
            d.Name("BoundingBox");
            d.Field("minX").Type<NonNullType<FloatType>>().Resolve(ctx => ctx.Parent<GraphBbox>().MinX);
            d.Field("minY").Type<NonNullType<FloatType>>().Resolve(ctx => ctx.Parent<GraphBbox>().MinY);
            d.Field("minZ").Type<NonNullType<FloatType>>().Resolve(ctx => ctx.Parent<GraphBbox>().MinZ);
            d.Field("maxX").Type<NonNullType<FloatType>>().Resolve(ctx => ctx.Parent<GraphBbox>().MaxX);
            d.Field("maxY").Type<NonNullType<FloatType>>().Resolve(ctx => ctx.Parent<GraphBbox>().MaxY);
            d.Field("maxZ").Type<NonNullType<FloatType>>().Resolve(ctx => ctx.Parent<GraphBbox>().MaxZ);
        }
    }

    internal sealed class PropGql : ObjectType
    {
        protected override void Configure(IObjectTypeDescriptor d)
        {
            d.Name("Prop");
            d.Field("name").Type<NonNullType<StringType>>().Resolve(ctx => ctx.Parent<PropEntry>().Name);
            d.Field("value").Type<StringType>().Resolve(ctx => ctx.Parent<PropEntry>().Value);
            d.Field("valueType").Type<NonNullType<StringType>>().Resolve(ctx => ctx.Parent<PropEntry>().ValueType);
        }
    }

    internal sealed class PaginationGql : ObjectType
    {
        protected override void Configure(IObjectTypeDescriptor d)
        {
            d.Name("Pagination");
            d.Field("cursor").Description("Pass as pagination.cursor for the next page; null on the last page.")
                .Type<StringType>().Resolve(ctx => ctx.Parent<PaginationInfo>().Cursor);
            d.Field("pageSize").Description("The number of results in this page.")
                .Type<NonNullType<IntType>>().Resolve(ctx => ctx.Parent<PaginationInfo>().PageSize);
        }
    }

    internal sealed class KindCountGql : ObjectType
    {
        protected override void Configure(IObjectTypeDescriptor d)
        {
            d.Name("KindCount");
            d.Field("kind").Type<NonNullType<StringType>>().Resolve(ctx => ctx.Parent<KindCountRow>().Kind);
            d.Field("count").Type<NonNullType<IntType>>().Resolve(ctx => ctx.Parent<KindCountRow>().Count);
        }
    }

    internal sealed class DocumentSummaryGql : ObjectType
    {
        protected override void Configure(IObjectTypeDescriptor d)
        {
            d.Name("DocumentSummary");
            d.Field("key").Type<NonNullType<StringType>>().Resolve(ctx => ctx.Parent<DocumentSummaryRow>().Key);
            d.Field("title").Type<NonNullType<StringType>>().Resolve(ctx => ctx.Parent<DocumentSummaryRow>().Title);
            d.Field("isLink").Type<NonNullType<BooleanType>>().Resolve(ctx => ctx.Parent<DocumentSummaryRow>().IsLink);
            d.Field("stale").Type<NonNullType<BooleanType>>().Resolve(ctx => ctx.Parent<DocumentSummaryRow>().Stale);
        }
    }

    internal sealed class FreshnessGql : ObjectType
    {
        protected override void Configure(IObjectTypeDescriptor d)
        {
            d.Name("Freshness");
            d.Field("batchGeneration").Type<NonNullType<IntType>>().Resolve(ctx => GraphResolve.ClampInt(ctx.Parent<GraphFreshness>().BatchGeneration));
            d.Field("appliedDeltas").Type<NonNullType<IntType>>().Resolve(ctx => ctx.Parent<GraphFreshness>().AppliedDeltas);
            d.Field("loadedFromSnapshot").Type<NonNullType<BooleanType>>().Resolve(ctx => ctx.Parent<GraphFreshness>().LoadedFromSnapshot);
            d.Field("error").Type<StringType>().Resolve(ctx => ctx.Parent<GraphFreshness>().Error);
            d.Field("observedUtc").Type<NonNullType<StringType>>().Resolve(ctx => ctx.Parent<GraphFreshness>().ObservedUtc);
        }
    }

    internal sealed class SummaryGql : ObjectType
    {
        protected override void Configure(IObjectTypeDescriptor d)
        {
            d.Name("Summary");
            d.Field("generation").Type<NonNullType<IntType>>().Resolve(ctx => ctx.Parent<SummaryData>().Generation);
            d.Field("nodeCounts")
                .Type<NonNullType<ListType<NonNullType<KindCountGql>>>>()
                .ListSize(assumedSize: GraphNodeKinds.All.Count, requireOneSlicingArgument: false)
                .Resolve(ctx => ctx.Parent<SummaryData>().NodeCounts);
            d.Field("edgeCounts")
                .Type<NonNullType<ListType<NonNullType<KindCountGql>>>>()
                .ListSize(assumedSize: GraphEdgeKinds.All.Count, requireOneSlicingArgument: false)
                .Resolve(ctx => ctx.Parent<SummaryData>().EdgeCounts);
            d.Field("documents")
                .Type<NonNullType<ListType<NonNullType<DocumentSummaryGql>>>>()
                .ListSize(assumedSize: 100, requireOneSlicingArgument: false)
                .Resolve(ctx => ctx.Parent<SummaryData>().Documents);
            d.Field("staleDocuments")
                .Type<NonNullType<ListType<NonNullType<StringType>>>>()
                .Resolve(ctx => ctx.Parent<SummaryData>().StaleDocuments);
            d.Field("freshness").Type<FreshnessGql>().Resolve(ctx => ctx.Parent<SummaryData>().Freshness);
        }
    }

    internal sealed class OverlapPairGql : ObjectType
    {
        protected override void Configure(IObjectTypeDescriptor d)
        {
            d.Name("OverlapPair");
            d.Field("a").Type<NonNullType<NodeGql>>().Resolve(ctx => ctx.Parent<GraphOverlapPair>().A);
            d.Field("b").Type<NonNullType<NodeGql>>().Resolve(ctx => ctx.Parent<GraphOverlapPair>().B);
        }
    }

    internal sealed class TraceHitGql : ObjectType
    {
        protected override void Configure(IObjectTypeDescriptor d)
        {
            d.Name("TraceHit");
            d.Field("element").Description("The reached node typed as an Element; with the default edge kinds the hits are connector nodes, see 'node'.")
                .Type<NonNullType<ElementGql>>().Resolve(ctx => ctx.Parent<GraphTraceHit>().Node);
            d.Field("node").Description("The reached node, with its kind.")
                .Type<NonNullType<NodeGql>>().Resolve(ctx => ctx.Parent<GraphTraceHit>().Node);
            d.Field("depth").Type<NonNullType<IntType>>().Resolve(ctx => ctx.Parent<GraphTraceHit>().Depth);
            d.Field("viaEdgeKind").Type<NonNullType<StringType>>().Resolve(ctx => ctx.Parent<GraphTraceHit>().ViaEdgeKind);
            d.Field("parentKey").Type<NonNullType<StringType>>().Resolve(ctx => ctx.Parent<GraphTraceHit>().ParentKey);
        }
    }

    // ---- page types ---------------------------------------------------------------------------------------------------

    /// <summary>A page of nodes: <c>{ results, pagination, totalCount }</c>.</summary>
    internal abstract class PageGql<TItem> : ObjectType
        where TItem : ObjectType
    {
        protected abstract string TypeName { get; }

        protected override void Configure(IObjectTypeDescriptor d)
        {
            d.Name(TypeName);
            d.Field("results").Type<NonNullType<ListType<NonNullType<TItem>>>>().Resolve(ctx => ctx.Parent<NodePagePayload>().Items);
            d.Field("pagination").Type<NonNullType<PaginationGql>>().Resolve(ctx => ctx.Parent<NodePagePayload>().Info);
            d.Field("totalCount").Type<NonNullType<IntType>>().Resolve(ctx => ctx.Parent<NodePagePayload>().TotalCount);
        }
    }

    internal sealed class ElementPageGql : PageGql<ElementGql>
    {
        protected override string TypeName => "ElementPage";
    }

    internal sealed class ElementTypePageGql : PageGql<ElementTypeGql>
    {
        protected override string TypeName => "ElementTypePage";
    }

    internal sealed class LevelPageGql : PageGql<LevelGql>
    {
        protected override string TypeName => "LevelPage";
    }

    internal sealed class SpacePageGql : PageGql<SpaceGql>
    {
        protected override string TypeName => "SpacePage";
    }

    internal sealed class SystemPageGql : PageGql<SystemGql>
    {
        protected override string TypeName => "SystemPage";
    }

    internal sealed class ConnectorPageGql : PageGql<ConnectorGql>
    {
        protected override string TypeName => "ConnectorPage";
    }

    internal sealed class LinkInstancePageGql : PageGql<LinkInstanceGql>
    {
        protected override string TypeName => "LinkInstancePage";
    }

    internal sealed class DocumentPageGql : PageGql<DocumentGql>
    {
        protected override string TypeName => "DocumentPage";
    }

    internal sealed class NodePageGql : PageGql<NodeGql>
    {
        protected override string TypeName => "NodePage";
    }

    internal sealed class OverlapPageGql : ObjectType
    {
        protected override void Configure(IObjectTypeDescriptor d)
        {
            d.Name("OverlapPage");
            d.Field("results").Type<NonNullType<ListType<NonNullType<OverlapPairGql>>>>().Resolve(ctx => ctx.Parent<OverlapPagePayload>().Items);
            d.Field("pagination").Type<NonNullType<PaginationGql>>()
                .Resolve(ctx => new PaginationInfo(ctx.Parent<OverlapPagePayload>().NextCursor, ctx.Parent<OverlapPagePayload>().Items.Count));
            d.Field("totalCount").Type<NonNullType<IntType>>().Resolve(ctx => ctx.Parent<OverlapPagePayload>().TotalCount);
            d.Field("truncated").Description("True when a scan cap ended the search early; totalCount is then a lower bound.")
                .Type<NonNullType<BooleanType>>().Resolve(ctx => ctx.Parent<OverlapPagePayload>().Truncated);
        }
    }

    internal sealed class TracePageGql : ObjectType
    {
        protected override void Configure(IObjectTypeDescriptor d)
        {
            d.Name("TracePage");
            d.Field("results").Type<NonNullType<ListType<NonNullType<TraceHitGql>>>>().Resolve(ctx => ctx.Parent<TracePagePayload>().Hits);
            d.Field("pagination").Type<NonNullType<PaginationGql>>()
                .Resolve(ctx => new PaginationInfo(null, ctx.Parent<TracePagePayload>().Hits.Count));
            d.Field("totalCount").Type<NonNullType<IntType>>().Resolve(ctx => ctx.Parent<TracePagePayload>().Hits.Count);
            d.Field("truncated").Description("True when more hits existed than the limit allowed.")
                .Type<NonNullType<BooleanType>>().Resolve(ctx => ctx.Parent<TracePagePayload>().Truncated);
        }
    }
}
