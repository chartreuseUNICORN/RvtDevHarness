using System.Collections.Immutable;
using GreenDonut;
using HotChocolate;
using HotChocolate.Execution;
using HotChocolate.Execution.Configuration;
using HotChocolate.Resolvers;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;

namespace Bakeoff2;

/// <summary>
/// The read-only GraphQL surface: Query type only (no Mutation, no Subscription). Every edge is a field that resolves to
/// objects. List fields take <c>first</c> (default 50, max 500) and return a <c>{ totalCount results }</c> page, ordered
/// by the nodes' numeric id ascending. Edge fields go through <see cref="NeighborLoader"/>, which batches every parent
/// requested at one depth into one backend call per edge field.
/// </summary>
public static class GraphSchema
{
    public const int DefaultFirst = 50, MaxFirst = 500, MaxDepthArg = 10000;
    public const int MaxExecutionDepth = 12;
    public const double MaxFieldCost = 1_000_000, MaxTypeCost = 1_000_000;   // G4 costs 103,700 in the HC cost model

    public static async Task<IRequestExecutor> BuildAsync(IGraphBackend backend, TimeSpan timeout)
    {
        var services = new ServiceCollection();
        services.AddSingleton(backend);
        services
            .AddGraphQL()
            .AddQueryType<QueryGql>()
            .AddType<ElementGql>().AddType<ElementTypeGql>().AddType<LevelGql>().AddType<RoomGql>()
            .AddType<SystemGql>().AddType<ConnectorGql>().AddType<LinkInstanceGql>().AddType<DocumentGql>()
            .AddDataLoader<NeighborLoader>()
            .AddMaxExecutionDepthRule(MaxExecutionDepth)
            // plain AddGraphQL() (no ASP.NET Core server package) does not register the cost analyzer; without this line
            // the @cost/@listSize directives do not even resolve and ModifyCostOptions has no effect
            .AddCostAnalyzer()
            .ModifyCostOptions(o => { o.MaxFieldCost = MaxFieldCost; o.MaxTypeCost = MaxTypeCost; o.EnforceCostLimits = true; })
            .ModifyRequestOptions(o => { o.ExecutionTimeout = timeout; o.IncludeExceptionDetails = false; });
        var sp = services.BuildServiceProvider();
        return await sp.GetRequestExecutorAsync();
    }

    internal static IGraphBackend Backend(IResolverContext ctx) => ctx.RequestServices.GetRequiredService<IGraphBackend>();

    internal static int First(IResolverContext ctx, string arg = "first")
    {
        var first = ctx.ArgumentValue<int>(arg);
        if (first < 1 || first > MaxFirst)
            throw new GraphQLException($"Argument '{arg}' must be between 1 and {MaxFirst}; got {first}.");
        return first;
    }

    internal static Task<Page?> Neighbors(IResolverContext ctx, EdgeSpec spec) =>
        ctx.DataLoader<NeighborLoader>().LoadAsync(new NeighborKey(spec, ctx.Parent<NodeRec>().Key), ctx.RequestAborted);

    /// <summary>A single-object edge (type, level, room, host, owner, ...): the lowest-id neighbour, or null.</summary>
    internal static void One<T>(IObjectTypeDescriptor d, string field, string parentKind, string rel, bool @out, string nbrKind)
        where T : ObjectType
    {
        var spec = new EdgeSpec(parentKind, rel, @out, nbrKind, 1);
        d.Field(field).Type<T>().Resolve(async ctx =>
        {
            var p = await Neighbors(ctx, spec);
            return p is { Items.Count: > 0 } ? p.Items[0] : null;
        });
    }

    /// <summary>A list edge returning a page; cost analysis sizes it by <c>first</c>.</summary>
    internal static void Many<TPage>(IObjectTypeDescriptor d, string field, string parentKind, string rel, bool @out, string nbrKind)
        where TPage : ObjectType
    {
        d.Field(field)
            .Argument("first", a => a.Type<NonNullType<IntType>>().DefaultValue(DefaultFirst))
            .Type<NonNullType<TPage>>()
            .ListSize(assumedSize: MaxFirst, slicingArguments: ImmutableArray.Create("first"), sizedFields: ImmutableArray.Create("results"),
                requireOneSlicingArgument: false)
            .Resolve(async ctx =>
            {
                var first = First(ctx);
                var p = await Neighbors(ctx, new EdgeSpec(parentKind, rel, @out, nbrKind, first));
                return p ?? Page.Empty;
            });
    }

    internal static void Common(IObjectTypeDescriptor d)
    {
        d.Field("uid").Type<NonNullType<StringType>>().Resolve(ctx => ctx.Parent<NodeRec>().Uid);
        d.Field("document").Type<NonNullType<StringType>>().Resolve(ctx => ctx.Parent<NodeRec>().Doc);
        d.Field("name").Type<NonNullType<StringType>>().Resolve(ctx => ctx.Parent<NodeRec>().Name);
        d.Field("category").Type<NonNullType<StringType>>().Resolve(ctx => ctx.Parent<NodeRec>().Cat);
    }

    internal static void Box(IObjectTypeDescriptor d) =>
        d.Field("boundingBox").Type<NonNullType<BoundingBoxGql>>().Resolve(ctx => ctx.Parent<NodeRec>());
}

public readonly record struct NeighborKey(EdgeSpec Spec, string ParentKey);

/// <summary>One DataLoader for every edge field: keys are grouped by edge spec and each group is one backend call.</summary>
public sealed class NeighborLoader : BatchDataLoader<NeighborKey, Page>
{
    readonly IGraphBackend _b;
    public NeighborLoader(IGraphBackend backend, IBatchScheduler batchScheduler, DataLoaderOptions options)
        : base(batchScheduler, options) => _b = backend;

    protected override async Task<IReadOnlyDictionary<NeighborKey, Page>> LoadBatchAsync(
        IReadOnlyList<NeighborKey> keys, CancellationToken cancellationToken)
    {
        var result = new Dictionary<NeighborKey, Page>();
        foreach (var g in keys.GroupBy(k => k.Spec))
        {
            var parents = g.Select(k => k.ParentKey).Distinct().ToList();
            var pages = await _b.NeighborsAsync(g.Key, parents);
            foreach (var k in g) result[k] = pages.TryGetValue(k.ParentKey, out var p) ? p : Page.Empty;
        }
        return result;
    }
}

public sealed class QueryGql : ObjectType
{
    protected override void Configure(IObjectTypeDescriptor d)
    {
        d.Name("Query");
        NodeRoot<ElementGql>(d, "element", "Element");
        NodeRoot<LevelGql>(d, "level", "Level");
        NodeRoot<RoomGql>(d, "room", "Room");
        NodeRoot<SystemGql>(d, "system", "System");
        d.Field("document").Argument("name", a => a.Type<NonNullType<StringType>>()).Type<DocumentGql>()
            .Resolve(async ctx =>
            {
                var name = ctx.ArgumentValue<string>("name");
                return await GraphSchema.Backend(ctx).FindAsync("Document", NodeRec.MakeKey(name, DocumentUid(name)));
            });
        d.Field("roomCategoryCounts")
            .Description("Elements on the level that are in a room, counted per (room, category); ordered by room id, category.")
            .Argument("levelDocument", a => a.Type<NonNullType<StringType>>())
            .Argument("levelUid", a => a.Type<NonNullType<StringType>>())
            .Type<NonNullType<ListType<NonNullType<RoomCategoryCountGql>>>>()
            .ListSize(assumedSize: 1000, requireOneSlicingArgument: false)
            .Resolve(async ctx => await GraphSchema.Backend(ctx).RoomCategoryCountsAsync(
                NodeRec.MakeKey(ctx.ArgumentValue<string>("levelDocument"), ctx.ArgumentValue<string>("levelUid"))));
        d.Field("overlaps")
            .Description("Pairs (element of `category` on the level, element of `otherCategory` in `otherDocument`) whose bounding boxes intersect; ordered by (element id, other id).")
            .Argument("levelDocument", a => a.Type<NonNullType<StringType>>())
            .Argument("levelUid", a => a.Type<NonNullType<StringType>>())
            .Argument("category", a => a.Type<NonNullType<StringType>>())
            .Argument("otherDocument", a => a.Type<NonNullType<StringType>>())
            .Argument("otherCategory", a => a.Type<NonNullType<StringType>>())
            .Argument("first", a => a.Type<NonNullType<IntType>>().DefaultValue(GraphSchema.DefaultFirst))
            .Type<NonNullType<OverlapPageGql>>()
            .ListSize(assumedSize: GraphSchema.MaxFirst, slicingArguments: ImmutableArray.Create("first"), sizedFields: ImmutableArray.Create("results"),
                requireOneSlicingArgument: false)
            .Resolve(async ctx => await GraphSchema.Backend(ctx).OverlapsAsync(
                NodeRec.MakeKey(ctx.ArgumentValue<string>("levelDocument"), ctx.ArgumentValue<string>("levelUid")),
                ctx.ArgumentValue<string>("category"), ctx.ArgumentValue<string>("otherDocument"),
                ctx.ArgumentValue<string>("otherCategory"), GraphSchema.First(ctx)));
    }

    /// <summary>Document nodes carry a generated uid; the generator gives each document exactly one node, so the
    /// root field looks it up by document name through the backends' uid map built at load (see DocumentUids).</summary>
    static string DocumentUid(string doc) => DocumentUids.Get(doc);

    static void NodeRoot<T>(IObjectTypeDescriptor d, string field, string kind) where T : ObjectType =>
        d.Field(field)
            .Argument("document", a => a.Type<NonNullType<StringType>>())
            .Argument("uid", a => a.Type<NonNullType<StringType>>())
            .Type<T>()
            .Resolve(async ctx => await GraphSchema.Backend(ctx).FindAsync(kind,
                NodeRec.MakeKey(ctx.ArgumentValue<string>("document"), ctx.ArgumentValue<string>("uid"))));
}

/// <summary>Document name -> uid, read from nodes_Document.csv at start (3 rows). Same for every backend.</summary>
public static class DocumentUids
{
    static Dictionary<string, string> _map = new();
    public static void Load(BatchSet b) =>
        _map = File.ReadLines(b.NodePath("Document")).Skip(1).Select(l => l.Split(',')).ToDictionary(f => f[2], f => f[3]);
    public static string Get(string doc) => _map.TryGetValue(doc, out var u) ? u : "";
}

public sealed class BoundingBoxGql : ObjectType
{
    protected override void Configure(IObjectTypeDescriptor d)
    {
        d.Name("BoundingBox");
        d.Field("minX").Type<NonNullType<FloatType>>().Resolve(ctx => ctx.Parent<NodeRec>().MinX);
        d.Field("minY").Type<NonNullType<FloatType>>().Resolve(ctx => ctx.Parent<NodeRec>().MinY);
        d.Field("minZ").Type<NonNullType<FloatType>>().Resolve(ctx => ctx.Parent<NodeRec>().MinZ);
        d.Field("maxX").Type<NonNullType<FloatType>>().Resolve(ctx => ctx.Parent<NodeRec>().MaxX);
        d.Field("maxY").Type<NonNullType<FloatType>>().Resolve(ctx => ctx.Parent<NodeRec>().MaxY);
        d.Field("maxZ").Type<NonNullType<FloatType>>().Resolve(ctx => ctx.Parent<NodeRec>().MaxZ);
    }
}

public sealed class ElementGql : ObjectType
{
    protected override void Configure(IObjectTypeDescriptor d)
    {
        d.Name("Element");
        GraphSchema.Common(d);
        GraphSchema.Box(d);
        d.Field("p1").Type<NonNullType<FloatType>>().Resolve(ctx => ctx.Parent<NodeRec>().P1);
        d.Field("p2").Type<NonNullType<FloatType>>().Resolve(ctx => ctx.Parent<NodeRec>().P2);
        d.Field("p3").Type<NonNullType<FloatType>>().Resolve(ctx => ctx.Parent<NodeRec>().P3);
        d.Field("p4").Type<NonNullType<FloatType>>().Resolve(ctx => ctx.Parent<NodeRec>().P4);
        d.Field("p5").Type<NonNullType<IntType>>().Resolve(ctx => (int)ctx.Parent<NodeRec>().P5);
        d.Field("p6").Type<NonNullType<StringType>>().Resolve(ctx => ctx.Parent<NodeRec>().P6);
        GraphSchema.One<ElementTypeGql>(d, "type", "Element", "INSTANCE_OF", true, "ElementType");
        GraphSchema.One<LevelGql>(d, "level", "Element", "ON_LEVEL", true, "Level");
        GraphSchema.One<RoomGql>(d, "room", "Element", "IN_ROOM", true, "Room");
        GraphSchema.One<ElementGql>(d, "host", "Element", "HOSTED_BY", true, "Element");
        GraphSchema.Many<ElementPageGql>(d, "hostedElements", "Element", "HOSTED_BY", false, "Element");
        GraphSchema.Many<ConnectorPageGql>(d, "connectors", "Element", "HAS_CONNECTOR", true, "Connector");
        GraphSchema.Many<SystemPageGql>(d, "systems", "Element", "MEMBER_OF", true, "System");
        d.Field("connectedElements")
            .Description("Elements reachable through connectors (element -> connector -> connected connector -> owner), at most maxDepth element hops, cycle-safe, start excluded; ordered by id.")
            .Argument("maxDepth", a => a.Type<NonNullType<IntType>>())
            .Argument("first", a => a.Type<NonNullType<IntType>>().DefaultValue(GraphSchema.DefaultFirst))
            .Type<NonNullType<ElementPageGql>>()
            .ListSize(assumedSize: GraphSchema.MaxFirst, slicingArguments: ImmutableArray.Create("first"), sizedFields: ImmutableArray.Create("results"),
                requireOneSlicingArgument: false)
            .Cost(100)
            .Resolve(async ctx =>
            {
                var depth = ctx.ArgumentValue<int>("maxDepth");
                if (depth < 1 || depth > GraphSchema.MaxDepthArg)
                    throw new GraphQLException($"Argument 'maxDepth' must be between 1 and {GraphSchema.MaxDepthArg}; got {depth}.");
                return await GraphSchema.Backend(ctx).ConnectedElementsAsync(ctx.Parent<NodeRec>().Key, depth, GraphSchema.First(ctx));
            });
    }
}

public sealed class ElementTypeGql : ObjectType
{
    protected override void Configure(IObjectTypeDescriptor d) { d.Name("ElementType"); GraphSchema.Common(d); }
}

public sealed class LevelGql : ObjectType
{
    protected override void Configure(IObjectTypeDescriptor d)
    {
        d.Name("Level");
        GraphSchema.Common(d);
        d.Field("elevation").Type<NonNullType<FloatType>>().Resolve(ctx => ctx.Parent<NodeRec>().P1);
        GraphSchema.Many<RoomPageGql>(d, "rooms", "Level", "ON_LEVEL", false, "Room");
    }
}

public sealed class RoomGql : ObjectType
{
    protected override void Configure(IObjectTypeDescriptor d)
    {
        d.Name("Room");
        GraphSchema.Common(d);
        GraphSchema.Box(d);
        GraphSchema.One<LevelGql>(d, "level", "Room", "ON_LEVEL", true, "Level");
        GraphSchema.Many<ElementPageGql>(d, "elements", "Room", "IN_ROOM", false, "Element");
    }
}

public sealed class SystemGql : ObjectType
{
    protected override void Configure(IObjectTypeDescriptor d)
    {
        d.Name("System");
        GraphSchema.Common(d);
        GraphSchema.Many<ElementPageGql>(d, "elements", "System", "MEMBER_OF", false, "Element");
    }
}

public sealed class ConnectorGql : ObjectType
{
    protected override void Configure(IObjectTypeDescriptor d)
    {
        d.Name("Connector");
        d.Field("uid").Type<NonNullType<StringType>>().Resolve(ctx => ctx.Parent<NodeRec>().Uid);
        d.Field("document").Type<NonNullType<StringType>>().Resolve(ctx => ctx.Parent<NodeRec>().Doc);
        d.Field("name").Type<NonNullType<StringType>>().Resolve(ctx => ctx.Parent<NodeRec>().Name);
        GraphSchema.One<ElementGql>(d, "owner", "Connector", "HAS_CONNECTOR", false, "Element");
        GraphSchema.Many<ConnectorPageGql>(d, "connectedTo", "Connector", "CONNECTED_TO", true, "Connector");
    }
}

public sealed class LinkInstanceGql : ObjectType
{
    protected override void Configure(IObjectTypeDescriptor d)
    {
        d.Name("LinkInstance");
        GraphSchema.Common(d);
        GraphSchema.One<DocumentGql>(d, "linkedDocument", "LinkInstance", "LINKS", true, "Document");
    }
}

public sealed class DocumentGql : ObjectType
{
    protected override void Configure(IObjectTypeDescriptor d)
    {
        d.Name("Document");
        d.Field("uid").Type<NonNullType<StringType>>().Resolve(ctx => ctx.Parent<NodeRec>().Uid);
        d.Field("name").Type<NonNullType<StringType>>().Resolve(ctx => ctx.Parent<NodeRec>().Doc);
        GraphSchema.Many<LinkInstancePageGql>(d, "links", "Document", "LINKS", true, "LinkInstance");
    }
}

public abstract class PageGql<TItem> : ObjectType where TItem : ObjectType
{
    protected abstract string TypeName { get; }
    protected override void Configure(IObjectTypeDescriptor d)
    {
        d.Name(TypeName);
        d.Field("totalCount").Type<NonNullType<IntType>>().Resolve(ctx => ctx.Parent<Page>().Total);
        d.Field("results").Type<NonNullType<ListType<NonNullType<TItem>>>>().Resolve(ctx => ctx.Parent<Page>().Items);
    }
}
public sealed class ElementPageGql : PageGql<ElementGql> { protected override string TypeName => "ElementPage"; }
public sealed class ConnectorPageGql : PageGql<ConnectorGql> { protected override string TypeName => "ConnectorPage"; }
public sealed class RoomPageGql : PageGql<RoomGql> { protected override string TypeName => "RoomPage"; }
public sealed class SystemPageGql : PageGql<SystemGql> { protected override string TypeName => "SystemPage"; }
public sealed class LinkInstancePageGql : PageGql<LinkInstanceGql> { protected override string TypeName => "LinkInstancePage"; }

public sealed class RoomCategoryCountGql : ObjectType
{
    protected override void Configure(IObjectTypeDescriptor d)
    {
        d.Name("RoomCategoryCount");
        d.Field("room").Type<NonNullType<RoomGql>>().Resolve(ctx => ctx.Parent<RoomCategoryCount>().Room);
        d.Field("category").Type<NonNullType<StringType>>().Resolve(ctx => ctx.Parent<RoomCategoryCount>().Category);
        d.Field("count").Type<NonNullType<IntType>>().Resolve(ctx => ctx.Parent<RoomCategoryCount>().Count);
    }
}

public sealed class OverlapPairGql : ObjectType
{
    protected override void Configure(IObjectTypeDescriptor d)
    {
        d.Name("OverlapPair");
        d.Field("element").Type<NonNullType<ElementGql>>().Resolve(ctx => ctx.Parent<OverlapPair>().Element);
        d.Field("other").Type<NonNullType<ElementGql>>().Resolve(ctx => ctx.Parent<OverlapPair>().Other);
    }
}

public sealed class OverlapPageGql : ObjectType
{
    protected override void Configure(IObjectTypeDescriptor d)
    {
        d.Name("OverlapPage");
        d.Field("totalCount").Type<NonNullType<IntType>>().Resolve(ctx => ctx.Parent<OverlapPage>().Total);
        d.Field("results").Type<NonNullType<ListType<NonNullType<OverlapPairGql>>>>().Resolve(ctx => ctx.Parent<OverlapPage>().Items);
    }
}
