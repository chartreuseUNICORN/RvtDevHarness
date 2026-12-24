using System.Collections.Concurrent;
using LadybugDB;

namespace Bakeoff2;

/// <summary>
/// Backend 2: LadybugDB (Kuzu successor) through the official .NET binding, graph-native schema: one node table per node
/// kind with PRIMARY KEY key (= doc:uid, so lookup by (doc, uid) is a primary-key lookup) and one relationship table per
/// edge kind (multiple FROM/TO pairs where the data has them). Cypher for every read; a pool of connections on one
/// READ_WRITE Database lets readers run in parallel.
/// </summary>
public sealed class LadybugStore : IGraphStore
{
    Database? _db;
    readonly ConcurrentBag<Connection> _pool = new();
    long _queries;
    readonly string _root;
    // element hops x 3 edges per hop, at the schema's maxDepth cap
    const int VarLenMax = GraphSchema.MaxDepthArg * 3;

    public string Name => "ladybug";
    public string Version { get; private set; } = "LadybugDB 0.22.3";
    public long Queries => Interlocked.Read(ref _queries);
    public string DbDir => Path.Combine(_root, "ladybug");
    string DbPath => Path.Combine(DbDir, "graph.lbug");

    public LadybugStore(string root) { _root = root; }

    static string P(string path) => path.Replace('\\', '/');
    static string Cols(string v) => string.Join(", ", NodeRec.Columns.Select(c => $"{v}.{c}"));
    const string ColDecl = "key STRING, id INT64, doc STRING, uid STRING, cat STRING, name STRING, minx DOUBLE, miny DOUBLE, minz DOUBLE, maxx DOUBLE, maxy DOUBLE, maxz DOUBLE, p1 DOUBLE, p2 DOUBLE, p3 DOUBLE, p4 DOUBLE, p5 INT64, p6 STRING";

    public void Open()
    {
        Close();
        _db = new Database(DbPath, new SystemConfig());
        Version = $"LadybugDB 0.22.3 (engine {LadybugVersion.Version})";
    }

    Connection Rent()
    {
        if (_pool.TryTake(out var c)) return c;
        c = new Connection(_db!);
        using (c.Query($"CALL var_length_extend_max_depth={VarLenMax}")) { }
        return c;
    }

    T With<T>(Func<Connection, T> f)
    {
        var c = Rent();
        try { return f(c); }
        finally { _pool.Add(c); }
    }

    List<object?[]> Rows(string q, IReadOnlyDictionary<string, object?>? p = null)
    {
        Interlocked.Increment(ref _queries);
        return With(c =>
        {
            using var r = p == null ? c.Query(q) : c.Execute(q, p);
            return r.Rows().ToList();
        });
    }

    static void Exec(Connection c, string q) { using var r = c.Query(q); }

    public void Close()
    {
        while (_pool.TryTake(out var c)) c.Dispose();
        _db?.Dispose(); _db = null;
    }
    public void Dispose() => Close();

    public double PrepareEmpty()
    {
        Close();
        if (Directory.Exists(DbDir)) Directory.Delete(DbDir, true);
        Directory.CreateDirectory(DbDir);
        return 0;
    }

    public void BulkLoad(BatchSet b)
    {
        Open();
        With(c =>
        {
            foreach (var kind in b.NodeFiles.Keys.OrderBy(k => k))
                Exec(c, $"CREATE NODE TABLE {kind}({ColDecl}, PRIMARY KEY(key))");
            foreach (var rel in b.EdgeGroups.GroupBy(g => g.Rel))
                Exec(c, $"CREATE REL TABLE {rel.Key}({string.Join(", ", rel.Select(g => $"FROM {g.From} TO {g.To}"))})");
            foreach (var kind in b.NodeFiles.Keys.OrderBy(k => k))
                Exec(c, $"COPY {kind} FROM \"{P(b.NodePath(kind))}\" (header=true)");
            foreach (var rel in b.EdgeGroups.GroupBy(g => g.Rel))
            {
                bool multi = rel.Count() > 1;
                foreach (var g in rel)
                    Exec(c, $"COPY {g.Rel} FROM \"{P(b.EdgePath(g))}\" (header=true{(multi ? $", from='{g.From}', to='{g.To}'" : "")})");
            }
            Exec(c, "CHECKPOINT");
            return 0;
        });
    }

    public (long nodes, long edges) Counts()
    {
        var n = Convert.ToInt64(Rows("MATCH (n) RETURN count(n)")[0][0]);
        var e = Convert.ToInt64(Rows("MATCH ()-[e]->() RETURN count(e)")[0][0]);
        return (n, e);
    }

    public long SizeOnDiskBytes() =>
        Directory.Exists(DbDir) ? new DirectoryInfo(DbDir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0;

    public long ApplyDelta(BatchSet b)
    {
        // statements sent: node upsert, edge delete, one insert per edge group (BEGIN/COMMIT not counted)
        Interlocked.Add(ref _queries, 2 + b.DeltaEdgeGroups.Count);
        return With(c =>
        {
            Exec(c, "BEGIN TRANSACTION");
            try
            {
                var set = string.Join(", ", NodeRec.Columns.Skip(1).Select(x => $"n.{x} = {x}"));
                Exec(c, $@"LOAD WITH HEADERS ({ColDecl}) FROM ""{P(b.DeltaNodePath)}"" (header=true)
                           MERGE (n:Element {{key: key}}) SET {set}");
                Exec(c, $@"LOAD WITH HEADERS (key STRING) FROM ""{P(b.DeltaKeysPath)}"" (header=true)
                           MATCH (a:Element {{key: key}})-[e]->() DELETE e");
                long inserted = 0;
                foreach (var g in b.DeltaEdgeGroups)
                {
                    // chained MATCH, not the comma form (RS-21: the comma form after LOAD FROM exhausted the buffer pool)
                    using var r = c.Query($@"LOAD WITH HEADERS (src STRING, dst STRING) FROM ""{P(b.DeltaEdgePath(g))}"" (header=true)
                           MATCH (a:{g.From} {{key: src}}) MATCH (t:{g.To} {{key: dst}})
                           CREATE (a)-[:{g.Rel}]->(t) RETURN count(*)");
                    inserted += Convert.ToInt64(r.Rows().First()[0]);
                }
                Exec(c, "COMMIT");
                return inserted;
            }
            catch
            {
                try { Exec(c, "ROLLBACK"); } catch { /* no active transaction */ }
                throw;
            }
        });
    }

    // ---------- reads

    public Task<NodeRec?> FindAsync(string kind, string key)
    {
        var rows = Rows($"MATCH (n:{kind} {{key: $k}}) RETURN {Cols("n")}", new Dictionary<string, object?> { ["k"] = key });
        return Task.FromResult(rows.Count == 0 ? null : NodeRec.FromValues(kind, rows[0]));
    }

    public Task<IReadOnlyDictionary<string, Page>> NeighborsAsync(EdgeSpec s, IReadOnlyList<string> parentKeys)
    {
        var pat = s.Out ? $"(p:{s.ParentKind} {{key: k}})-[:{s.Rel}]->(n:{s.NbrKind})" : $"(p:{s.ParentKind} {{key: k}})<-[:{s.Rel}]-(n:{s.NbrKind})";
        var rows = Rows($"UNWIND $keys AS k MATCH {pat} RETURN k, {Cols("n")} ORDER BY k, n.id",
            new Dictionary<string, object?> { ["keys"] = parentKeys.ToList() });
        return Task.FromResult(Group(rows, s));
    }

    internal static IReadOnlyDictionary<string, Page> Group(List<object?[]> rows, EdgeSpec s)
    {
        var res = new Dictionary<string, Page>();
        foreach (var g in rows.GroupBy(r => (string)r[0]!))
        {
            var all = g.ToList();
            res[g.Key] = new Page(all.Count, all.Take(s.First).Select(r => NodeRec.FromValues(s.NbrKind, r, 1)).ToList());
        }
        return res;
    }

    public Task<Page> ConnectedElementsAsync(string elementKey, int maxDepth, int first)
    {
        var rows = Rows($@"MATCH (a:Element {{key: $k}})-[:HAS_CONNECTOR|CONNECTED_TO* SHORTEST 1..{maxDepth * 3}]-(b:Element)
                          WHERE b.key <> $k RETURN DISTINCT {Cols("b")} ORDER BY b.id",
            new Dictionary<string, object?> { ["k"] = elementKey });
        return Task.FromResult(new Page(rows.Count, rows.Take(first).Select(r => NodeRec.FromValues("Element", r)).ToList()));
    }

    public Task<IReadOnlyList<RoomCategoryCount>> RoomCategoryCountsAsync(string levelKey)
    {
        var rows = Rows($@"MATCH (l:Level {{key: $k}})<-[:ON_LEVEL]-(n:Element)-[:IN_ROOM]->(r:Room)
                          RETURN {Cols("r")}, n.cat AS cat, count(*) AS c ORDER BY r.id, cat",
            new Dictionary<string, object?> { ["k"] = levelKey });
        IReadOnlyList<RoomCategoryCount> res = rows.Select(r => new RoomCategoryCount(NodeRec.FromValues("Room", r), (string)r[18]!, Convert.ToInt32(r[19]))).ToList();
        return Task.FromResult(res);
    }

    public Task<OverlapPage> OverlapsAsync(string levelKey, string category, string otherDoc, string otherCategory, int first)
    {
        var pairs = Rows(@"MATCH (l:Level {key: $lk})<-[:ON_LEVEL]-(d:Element) WHERE d.cat = $cat
                          MATCH (f:Element) WHERE f.doc = $odoc AND f.cat = $ocat
                            AND f.minx <= d.maxx AND f.maxx >= d.minx AND f.miny <= d.maxy AND f.maxy >= d.miny
                            AND f.minz <= d.maxz AND f.maxz >= d.minz
                          RETURN d.id, d.key, f.id, f.key ORDER BY d.id, f.id",
            new Dictionary<string, object?> { ["lk"] = levelKey, ["cat"] = category, ["odoc"] = otherDoc, ["ocat"] = otherCategory });
        var page = pairs.Take(first).ToList();
        var keys = page.SelectMany(r => new[] { (string)r[1]!, (string)r[3]! }).Distinct().ToList();
        var nodes = keys.Count == 0 ? new Dictionary<string, NodeRec>() :
            Rows($"UNWIND $keys AS k MATCH (n:Element {{key: k}}) RETURN {Cols("n")}", new Dictionary<string, object?> { ["keys"] = keys })
                .Select(r => NodeRec.FromValues("Element", r)).ToDictionary(n => n.Key);
        return Task.FromResult(new OverlapPage(pairs.Count, page.Select(r => new OverlapPair(nodes[(string)r[1]!], nodes[(string)r[3]!])).ToList()));
    }
}
