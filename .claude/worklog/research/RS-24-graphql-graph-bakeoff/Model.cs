using System.Globalization;

namespace Bakeoff2;

/// <summary>One node as every backend returns it. Identity is <see cref="Key"/> = doc + ":" + uid; <see cref="Id"/> is the
/// generator's numeric id, kept as a property only so every backend can order lists the same way.</summary>
public sealed class NodeRec
{
    public string Kind = "", Key = "", Doc = "", Uid = "", Cat = "", Name = "", P6 = "";
    public long Id, P5;
    public double MinX, MinY, MinZ, MaxX, MaxY, MaxZ, P1, P2, P3, P4;

    /// <summary>Column order of every per-kind node batch file (and of every backend's node projection).</summary>
    public const string Header = "key,id,doc,uid,cat,name,minx,miny,minz,maxx,maxy,maxz,p1,p2,p3,p4,p5,p6";
    public static readonly string[] Columns = Header.Split(',');

    public static string MakeKey(string doc, string uid) => doc + ":" + uid;

    public static NodeRec Parse(string kind, string line)
    {
        var f = line.Split(',');
        var c = CultureInfo.InvariantCulture;
        return new NodeRec
        {
            Kind = kind, Key = f[0], Id = long.Parse(f[1], c), Doc = f[2], Uid = f[3], Cat = f[4], Name = f[5],
            MinX = double.Parse(f[6], c), MinY = double.Parse(f[7], c), MinZ = double.Parse(f[8], c),
            MaxX = double.Parse(f[9], c), MaxY = double.Parse(f[10], c), MaxZ = double.Parse(f[11], c),
            P1 = double.Parse(f[12], c), P2 = double.Parse(f[13], c), P3 = double.Parse(f[14], c), P4 = double.Parse(f[15], c),
            P5 = long.Parse(f[16], c), P6 = f[17],
        };
    }

    /// <summary>Builds a node from a column-ordered value row (Ladybug and Neo4j projections return these 18 values).</summary>
    public static NodeRec FromValues(string kind, IReadOnlyList<object?> v, int o = 0)
    {
        static double D(object? x) => Convert.ToDouble(x, CultureInfo.InvariantCulture);
        static long L(object? x) => Convert.ToInt64(x, CultureInfo.InvariantCulture);
        return new NodeRec
        {
            Kind = kind, Key = (string)v[o]!, Id = L(v[o + 1]), Doc = (string)v[o + 2]!, Uid = (string)v[o + 3]!, Cat = (string)v[o + 4]!,
            Name = (string)v[o + 5]!, MinX = D(v[o + 6]), MinY = D(v[o + 7]), MinZ = D(v[o + 8]), MaxX = D(v[o + 9]), MaxY = D(v[o + 10]),
            MaxZ = D(v[o + 11]), P1 = D(v[o + 12]), P2 = D(v[o + 13]), P3 = D(v[o + 14]), P4 = D(v[o + 15]), P5 = L(v[o + 16]), P6 = (string)v[o + 17]!,
        };
    }

    public bool Intersects(NodeRec o) =>
        MinX <= o.MaxX && MaxX >= o.MinX && MinY <= o.MaxY && MaxY >= o.MinY && MinZ <= o.MaxZ && MaxZ >= o.MinZ;
}

/// <summary>An edge field: from a parent of <see cref="ParentKind"/> over <see cref="Rel"/> (outgoing when <see cref="Out"/>)
/// to neighbours of <see cref="NbrKind"/>. Neighbours are ordered by id ascending; <see cref="First"/> slices the page.</summary>
public sealed record EdgeSpec(string ParentKind, string Rel, bool Out, string NbrKind, int First);

public sealed record Page(int Total, IReadOnlyList<NodeRec> Items)
{
    public static readonly Page Empty = new(0, Array.Empty<NodeRec>());
}

public sealed record RoomCategoryCount(NodeRec Room, string Category, int Count);
public sealed record OverlapPair(NodeRec Element, NodeRec Other);
public sealed record OverlapPage(int Total, IReadOnlyList<OverlapPair> Items);

/// <summary>The read surface the GraphQL resolvers call. Every method is one logical request; implementations count the
/// backend round trips they issue in <see cref="Queries"/>.</summary>
public interface IGraphBackend
{
    string Name { get; }
    string Version { get; }
    long Queries { get; }
    Task<NodeRec?> FindAsync(string kind, string key);
    Task<IReadOnlyDictionary<string, Page>> NeighborsAsync(EdgeSpec spec, IReadOnlyList<string> parentKeys);
    /// <summary>Elements reachable from the element over connectors (Element-HAS_CONNECTOR-Connector-CONNECTED_TO-Connector-
    /// HAS_CONNECTOR-Element), at most <paramref name="maxDepth"/> element hops, start excluded, cycle-safe.</summary>
    Task<Page> ConnectedElementsAsync(string elementKey, int maxDepth, int first);
    Task<IReadOnlyList<RoomCategoryCount>> RoomCategoryCountsAsync(string levelKey);
    Task<OverlapPage> OverlapsAsync(string levelKey, string category, string otherDoc, string otherCategory, int first);
}

/// <summary>Write/lifecycle side used by the benchmark (internal write path; never reachable from GraphQL).</summary>
public interface IGraphStore : IGraphBackend, IDisposable
{
    /// <summary>Untimed: make the backend empty (Neo4j: stop, wipe, restart; returns the server start-up ms, else 0).</summary>
    double PrepareEmpty();
    /// <summary>G1: from empty, load the batch set and make it query-ready (indexes included).</summary>
    void BulkLoad(BatchSet b);
    /// <summary>G2: upsert the delta Elements and replace all their outgoing edges, one transaction. Returns edges inserted.</summary>
    long ApplyDelta(BatchSet b);
    (long nodes, long edges) Counts();
    long SizeOnDiskBytes();
    void Close();
}

public static class Counter
{
    public static long Inc(ref long field) => Interlocked.Increment(ref field);
}
