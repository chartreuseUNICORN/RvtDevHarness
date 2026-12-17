using System.Globalization;
using LadybugDB;

namespace Bakeoff;

/// <summary>LadybugDB (Kuzu successor) via the official LadybugDB .NET binding: one node table N, one rel table E, Cypher.</summary>
public sealed class LadybugStore : IStore
{
    Database? _db;
    Connection? _c;
    public string Name => "ladybug";
    public string Version { get; private set; } = "LadybugDB 0.22.3";
    public string DbDir { get; }
    string DbPath => Path.Combine(DbDir, "graph.lbug");
    // Large enough for the deepest connector walk in the generated systems (BFS stops when the frontier empties).
    const int MaxDepth = 3000;

    public LadybugStore(string root) { DbDir = Path.Combine(root, "ladybug"); }

    void Open(bool readOnly)
    {
        Close();
        _db = new Database(DbPath, new SystemConfig { ReadOnly = readOnly });
        _c = new Connection(_db);
        Version = $"LadybugDB 0.22.3 / engine {LadybugVersion.Version}";
        Exec($"CALL var_length_extend_max_depth={MaxDepth}");
    }

    public void OpenReadWrite() => Open(false);
    public void OpenReadOnly() => Open(true);
    public void Close() { _c?.Dispose(); _c = null; _db?.Dispose(); _db = null; }
    public void Dispose() => Close();

    public void Exec(string q) { using var r = _c!.Query(q); }
    long Long(string q)
    {
        using var r = _c!.Query(q);
        var row = r.Rows().First();
        return Num.ToLong(row[0]);
    }
    static string P(string path) => path.Replace('\\', '/');

    public void CreateAndLoad(DataMeta meta)
    {
        Close();
        if (Directory.Exists(DbDir)) Directory.Delete(DbDir, true);
        Directory.CreateDirectory(DbDir);
        OpenReadWrite();
        Exec(@"CREATE NODE TABLE N(id INT64 PRIMARY KEY, kind STRING, doc STRING, uid STRING, cat STRING, name STRING,
            type_id INT64, level_id INT64, minx DOUBLE, miny DOUBLE, minz DOUBLE, maxx DOUBLE, maxy DOUBLE, maxz DOUBLE,
            p1 DOUBLE, p2 DOUBLE, p3 DOUBLE, p4 DOUBLE, p5 INT64, p6 STRING)");
        Exec("CREATE REL TABLE E(FROM N TO N, kind STRING)");
        Exec($"COPY N FROM \"{P(meta.NodesCsv)}\" (header=true)");
        Exec($"COPY E FROM \"{P(meta.EdgesCsv)}\" (header=true)");
        Exec("CHECKPOINT");
    }

    public (long nodes, long edges) Counts() => (Long("MATCH (n:N) RETURN count(n)"), Long("MATCH ()-[e:E]->() RETURN count(e)"));

    public long ApplyDelta(DataMeta meta)
    {
        Exec("BEGIN TRANSACTION");
        try
        {
            // LOAD FROM sniffs CSV types from the first rows (it typed minz as INT64 and then failed on "28.9"),
            // so the column types are declared with LOAD WITH HEADERS.
            Exec($@"LOAD WITH HEADERS (id INT64, kind STRING, doc STRING, uid STRING, cat STRING, name STRING, type_id INT64,
                    level_id INT64, minx DOUBLE, miny DOUBLE, minz DOUBLE, maxx DOUBLE, maxy DOUBLE, maxz DOUBLE,
                    p1 DOUBLE, p2 DOUBLE, p3 DOUBLE, p4 DOUBLE, p5 INT64, p6 STRING)
                FROM ""{P(meta.DeltaNodesCsv)}"" (header=true)
                MERGE (n:N {{id: id}})
                SET n.kind = kind, n.doc = doc, n.uid = uid, n.cat = cat, n.name = name,
                    n.type_id = type_id, n.level_id = level_id,
                    n.minx = minx, n.miny = miny, n.minz = minz, n.maxx = maxx, n.maxy = maxy, n.maxz = maxz,
                    n.p1 = p1, n.p2 = p2, n.p3 = p3, n.p4 = p4, n.p5 = p5, n.p6 = p6");
            Exec($@"LOAD WITH HEADERS (id INT64) FROM ""{P(meta.DeltaIdsCsv)}"" (header=true)
                MATCH (a:N {{id: id}})-[e:E]->() DELETE e");
            // Two chained MATCH clauses: the comma form "MATCH (a:N {id: src}), (b:N {id: dst})" after LOAD FROM
            // failed with "Buffer manager exception: Unable to allocate memory! The buffer pool is full" even on the
            // 48k-node smoke set (see README), while the chained form returns at once.
            long n = Long($@"LOAD WITH HEADERS (src INT64, dst INT64, kind STRING) FROM ""{P(meta.DeltaEdgesCsv)}"" (header=true)
                MATCH (a:N {{id: src}}) MATCH (b:N {{id: dst}})
                CREATE (a)-[:E {{kind: kind}}]->(b)
                RETURN count(*)");
            Exec("COMMIT");
            return n;
        }
        catch
        {
            try { Exec("ROLLBACK"); } catch { /* no active transaction */ }
            throw;
        }
    }

    public long PointLookup(string doc, string uid)
    {
        using var r = _c!.Query($"MATCH (n:N) WHERE n.doc = '{doc}' AND n.uid = '{uid}' RETURN n.*");
        long rows = 0;
        foreach (var _ in r.Rows()) rows++;
        return rows;
    }

    public long ThreeHop(long s) =>
        Long($"MATCH (a:N {{id: {s}}})-[:E*1..3]->(b:N) WHERE b.id <> {s} RETURN count(DISTINCT b.id)");

    public long SystemTrace(long s) =>
        Long($@"MATCH (a:N {{id: {s}}})-[:E* SHORTEST 1..{MaxDepth} (r, n | WHERE r.kind IN ['HAS_CONNECTOR','CONNECTED_TO'])]-(b:N)
                WHERE b.kind = 'Element' AND b.id <> {s} RETURN count(DISTINCT b.id)");

    public (long groups, long total) PerRoomCategory(long level)
    {
        using var r = _c!.Query($@"MATCH (l:N {{id: {level}}})<-[:E {{kind: 'ON_LEVEL'}}]-(n:N)-[:E {{kind: 'IN_ROOM'}}]->(rm:N)
            WHERE n.kind = 'Element'
            WITH rm.id AS room, n.cat AS cat, count(*) AS c
            RETURN count(*), sum(c)");
        var row = r.Rows().First();
        return (Num.ToLong(row[0]), Num.ToLong(row[1]));
    }

    public long SpatialJoin(long level) => Long($@"MATCH (d:N), (f:N)
        WHERE d.doc = 'H' AND d.cat = 'Ducts' AND d.level_id = {level} AND d.kind = 'Element'
          AND f.doc <> 'H' AND f.cat = 'Structural Framing' AND f.kind = 'Element'
          AND f.minx <= d.maxx AND f.maxx >= d.minx AND f.miny <= d.maxy AND f.maxy >= d.miny AND f.minz <= d.maxz AND f.maxz >= d.minz
        RETURN count(*)");

    public List<(string, bool, string)> TryWrites(string scratchDir)
    {
        var res = new List<(string, bool, string)>();
        void Try(string label, string q)
        {
            try { Exec(q); res.Add((label, false, "accepted")); }
            catch (Exception ex) { res.Add((label, true, ex.Message)); }
        }
        Try("insert-node", "CREATE (:N {id: 999999999, kind: 'Element', doc: 'H', uid: 'ro-test'})");
        Try("write-other-file", $"COPY (MATCH (n:N) RETURN n.id LIMIT 1) TO \"{P(Path.Combine(scratchDir, "ladybug-ro-copy.csv"))}\"");
        return res;
    }
}
