using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Bakeoff;

/// <summary>SQLite via Microsoft.Data.Sqlite: nodes/edges tables, B-tree indexes, recursive CTEs, R*Tree for M7.</summary>
public sealed class SqliteStore : IStore
{
    SqliteConnection? _c;
    public string Name => "sqlite";
    public string Version { get; private set; } = "Microsoft.Data.Sqlite 10.0.15";
    public string DbDir { get; }
    string DbPath => Path.Combine(DbDir, "graph.sqlite");
    public bool HasRtree { get; private set; }

    public SqliteStore(string root) { DbDir = Path.Combine(root, "sqlite"); }

    void Open(string mode)
    {
        Close();
        _c = new SqliteConnection($"Data Source={DbPath};Mode={mode};Pooling=False");
        _c.Open();
        Exec("PRAGMA cache_size=-262144"); // 256 MB page cache, comparable to the other engines' buffer pools
        Version = $"Microsoft.Data.Sqlite 10.0.15 / SQLite {Scalar("SELECT sqlite_version()")}";
    }

    public void OpenReadWrite() => Open("ReadWrite");
    public void OpenReadOnly() => Open("ReadOnly");
    public void Close() { _c?.Dispose(); _c = null; }
    public void Dispose() => Close();

    void Exec(string sql) { using var cmd = _c!.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
    object? Scalar(string sql) { using var cmd = _c!.CreateCommand(); cmd.CommandText = sql; return cmd.ExecuteScalar(); }
    long Long(string sql) => Convert.ToInt64(Scalar(sql), CultureInfo.InvariantCulture);

    public void CreateAndLoad(DataMeta meta)
    {
        Close();
        if (Directory.Exists(DbDir)) Directory.Delete(DbDir, true);
        Directory.CreateDirectory(DbDir);
        Open("ReadWriteCreate");
        Exec("PRAGMA journal_mode=WAL");
        Exec("PRAGMA synchronous=NORMAL");
        Exec(@"CREATE TABLE nodes(id INTEGER PRIMARY KEY, kind TEXT NOT NULL, doc TEXT NOT NULL, uid TEXT NOT NULL, cat TEXT, name TEXT,
            type_id INTEGER, level_id INTEGER, minx REAL, miny REAL, minz REAL, maxx REAL, maxy REAL, maxz REAL,
            p1 REAL, p2 REAL, p3 REAL, p4 REAL, p5 INTEGER, p6 TEXT)");
        Exec("CREATE TABLE edges(src INTEGER NOT NULL, dst INTEGER NOT NULL, kind TEXT NOT NULL)");
        using (var tx = _c!.BeginTransaction())
        {
            using var cmd = _c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO nodes VALUES($id,$kind,$doc,$uid,$cat,$name,$t,$l,$a,$b,$c,$d,$e,$f,$p1,$p2,$p3,$p4,$p5,$p6)";
            var ps = new[] { "$id", "$kind", "$doc", "$uid", "$cat", "$name", "$t", "$l", "$a", "$b", "$c", "$d", "$e", "$f", "$p1", "$p2", "$p3", "$p4", "$p5", "$p6" }
                .Select(n => cmd.Parameters.Add(new SqliteParameter(n, null))).ToArray();
            cmd.Prepare();
            foreach (var line in File.ReadLines(meta.NodesCsv).Skip(1))
            {
                BindNode(ps, NodeRow.Parse(line));
                cmd.ExecuteNonQuery();
            }
            using var ecmd = _c.CreateCommand();
            ecmd.Transaction = tx;
            ecmd.CommandText = "INSERT INTO edges VALUES($s,$d,$k)";
            var es = ecmd.Parameters.Add(new SqliteParameter("$s", 0L));
            var ed = ecmd.Parameters.Add(new SqliteParameter("$d", 0L));
            var ek = ecmd.Parameters.Add(new SqliteParameter("$k", ""));
            ecmd.Prepare();
            foreach (var line in File.ReadLines(meta.EdgesCsv).Skip(1))
            {
                var f = line.Split(',');
                es.Value = long.Parse(f[0], CultureInfo.InvariantCulture);
                ed.Value = long.Parse(f[1], CultureInfo.InvariantCulture);
                ek.Value = f[2];
                ecmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
        Exec("CREATE UNIQUE INDEX ix_nodes_doc_uid ON nodes(doc, uid)");
        Exec("CREATE INDEX ix_nodes_doc_cat_level ON nodes(doc, cat, level_id)");
        Exec("CREATE INDEX ix_edges_src ON edges(src, kind, dst)");
        Exec("CREATE INDEX ix_edges_dst ON edges(dst, kind, src)");
        try
        {
            Exec("CREATE VIRTUAL TABLE el_rtree USING rtree(id, minx, maxx, miny, maxy, minz, maxz)");
            Exec("INSERT INTO el_rtree SELECT id, minx, maxx, miny, maxy, minz, maxz FROM nodes WHERE kind='Element'");
            HasRtree = true;
        }
        catch (SqliteException) { HasRtree = false; }
        Exec("ANALYZE");
        Exec("PRAGMA wal_checkpoint(TRUNCATE)");
    }

    static void BindNode(SqliteParameter[] p, NodeRow n)
    {
        p[0].Value = n.Id; p[1].Value = n.Kind; p[2].Value = n.Doc; p[3].Value = n.Uid; p[4].Value = n.Cat; p[5].Value = n.Name;
        p[6].Value = n.TypeId; p[7].Value = n.LevelId; p[8].Value = n.MinX; p[9].Value = n.MinY; p[10].Value = n.MinZ;
        p[11].Value = n.MaxX; p[12].Value = n.MaxY; p[13].Value = n.MaxZ; p[14].Value = n.P1; p[15].Value = n.P2;
        p[16].Value = n.P3; p[17].Value = n.P4; p[18].Value = n.P5; p[19].Value = n.P6;
    }

    public (long nodes, long edges) Counts() => (Long("SELECT count(*) FROM nodes"), Long("SELECT count(*) FROM edges"));

    public long ApplyDelta(DataMeta meta)
    {
        HasRtree = Long("SELECT count(*) FROM sqlite_master WHERE name='el_rtree'") > 0;
        long inserted = 0;
        using var tx = _c!.BeginTransaction();
        using var up = _c.CreateCommand();
        up.Transaction = tx;
        up.CommandText = @"INSERT INTO nodes VALUES($id,$kind,$doc,$uid,$cat,$name,$t,$l,$a,$b,$c,$d,$e,$f,$p1,$p2,$p3,$p4,$p5,$p6)
            ON CONFLICT(id) DO UPDATE SET kind=excluded.kind, doc=excluded.doc, uid=excluded.uid, cat=excluded.cat, name=excluded.name,
            type_id=excluded.type_id, level_id=excluded.level_id, minx=excluded.minx, miny=excluded.miny, minz=excluded.minz,
            maxx=excluded.maxx, maxy=excluded.maxy, maxz=excluded.maxz, p1=excluded.p1, p2=excluded.p2, p3=excluded.p3,
            p4=excluded.p4, p5=excluded.p5, p6=excluded.p6";
        var ps = new[] { "$id", "$kind", "$doc", "$uid", "$cat", "$name", "$t", "$l", "$a", "$b", "$c", "$d", "$e", "$f", "$p1", "$p2", "$p3", "$p4", "$p5", "$p6" }
            .Select(n => up.Parameters.Add(new SqliteParameter(n, null))).ToArray();
        using var del = _c.CreateCommand();
        del.Transaction = tx;
        del.CommandText = "DELETE FROM edges WHERE src=$id";
        var delId = del.Parameters.Add(new SqliteParameter("$id", 0L));
        using var rt = _c.CreateCommand();
        rt.Transaction = tx;
        rt.CommandText = "INSERT OR REPLACE INTO el_rtree VALUES($id,$a,$b,$c,$d,$e,$f)";
        var rp = new[] { "$id", "$a", "$b", "$c", "$d", "$e", "$f" }.Select(n => rt.Parameters.Add(new SqliteParameter(n, null))).ToArray();
        foreach (var line in File.ReadLines(meta.DeltaNodesCsv).Skip(1))
        {
            var n = NodeRow.Parse(line);
            BindNode(ps, n);
            up.ExecuteNonQuery();
            delId.Value = n.Id;
            del.ExecuteNonQuery();
            if (HasRtree)
            {
                rp[0].Value = n.Id; rp[1].Value = n.MinX; rp[2].Value = n.MaxX; rp[3].Value = n.MinY; rp[4].Value = n.MaxY; rp[5].Value = n.MinZ; rp[6].Value = n.MaxZ;
                rt.ExecuteNonQuery();
            }
        }
        using var ins = _c.CreateCommand();
        ins.Transaction = tx;
        ins.CommandText = "INSERT INTO edges VALUES($s,$d,$k)";
        var es = ins.Parameters.Add(new SqliteParameter("$s", 0L));
        var ed = ins.Parameters.Add(new SqliteParameter("$d", 0L));
        var ek = ins.Parameters.Add(new SqliteParameter("$k", ""));
        foreach (var line in File.ReadLines(meta.DeltaEdgesCsv).Skip(1))
        {
            var f = line.Split(',');
            es.Value = long.Parse(f[0], CultureInfo.InvariantCulture);
            ed.Value = long.Parse(f[1], CultureInfo.InvariantCulture);
            ek.Value = f[2];
            inserted += ins.ExecuteNonQuery();
        }
        tx.Commit();
        return inserted;
    }

    public long PointLookup(string doc, string uid)
    {
        using var cmd = _c!.CreateCommand();
        cmd.CommandText = "SELECT * FROM nodes WHERE doc=$d AND uid=$u";
        cmd.Parameters.AddWithValue("$d", doc);
        cmd.Parameters.AddWithValue("$u", uid);
        using var r = cmd.ExecuteReader();
        long rows = 0;
        var vals = new object[r.FieldCount];
        while (r.Read()) { r.GetValues(vals); rows++; }
        return rows;
    }

    public long ThreeHop(long s) => Long($@"WITH RECURSIVE r(id, d) AS (
            SELECT {s}, 0
            UNION
            SELECT e.dst, r.d + 1 FROM r JOIN edges e ON e.src = r.id WHERE r.d < 3)
        SELECT count(DISTINCT id) FROM r WHERE id <> {s}");

    public long SystemTrace(long s) => Long($@"WITH RECURSIVE r(id) AS (
            SELECT {s}
            UNION
            SELECT e.dst FROM r JOIN edges e ON e.src = r.id WHERE e.kind IN ('HAS_CONNECTOR','CONNECTED_TO')
            UNION
            SELECT e.src FROM r JOIN edges e ON e.dst = r.id WHERE e.kind IN ('HAS_CONNECTOR','CONNECTED_TO'))
        SELECT count(*) FROM r JOIN nodes n ON n.id = r.id WHERE n.kind = 'Element' AND r.id <> {s}");

    public (long groups, long total) PerRoomCategory(long level)
    {
        using var cmd = _c!.CreateCommand();
        cmd.CommandText = $@"SELECT count(*), coalesce(sum(c), 0) FROM (
            SELECT ir.dst AS room, n.cat, count(*) AS c
            FROM edges ol JOIN nodes n ON n.id = ol.src
            JOIN edges ir ON ir.src = n.id AND ir.kind = 'IN_ROOM'
            WHERE ol.dst = {level} AND ol.kind = 'ON_LEVEL' AND n.kind = 'Element'
            GROUP BY ir.dst, n.cat)";
        using var r = cmd.ExecuteReader();
        r.Read();
        return (r.GetInt64(0), r.GetInt64(1));
    }

    public long SpatialJoin(long level) => HasRtree || Long("SELECT count(*) FROM sqlite_master WHERE name='el_rtree'") > 0
        // CROSS JOIN pins the join order d -> R*Tree -> f. With plain JOIN, at full scale (after ANALYZE) the
        // planner put f (automatic index on kind) before the R*Tree, i.e. ducts x all elements: minutes, not ms.
        ? Long($@"SELECT count(*) FROM nodes d
            CROSS JOIN el_rtree t ON t.minx <= d.maxx AND t.maxx >= d.minx AND t.miny <= d.maxy AND t.maxy >= d.miny AND t.minz <= d.maxz AND t.maxz >= d.minz
            CROSS JOIN nodes f ON f.id = t.id
            WHERE d.doc = 'H' AND d.cat = 'Ducts' AND d.level_id = {level} AND d.kind = 'Element'
              AND f.doc <> 'H' AND f.cat = 'Structural Framing' AND f.kind = 'Element'
              AND f.minx <= d.maxx AND f.maxx >= d.minx AND f.miny <= d.maxy AND f.maxy >= d.miny AND f.minz <= d.maxz AND f.maxz >= d.minz")
        : Long($@"SELECT count(*) FROM nodes d JOIN nodes f
            ON f.minx <= d.maxx AND f.maxx >= d.minx AND f.miny <= d.maxy AND f.maxy >= d.miny AND f.minz <= d.maxz AND f.maxz >= d.minz
            WHERE d.doc = 'H' AND d.cat = 'Ducts' AND d.level_id = {level} AND d.kind = 'Element'
              AND f.doc <> 'H' AND f.cat = 'Structural Framing' AND f.kind = 'Element'");

    public List<(string, bool, string)> TryWrites(string scratchDir)
    {
        var res = new List<(string, bool, string)>();
        void Try(string label, string sql)
        {
            try { Exec(sql); res.Add((label, false, "accepted")); }
            catch (Exception ex) { res.Add((label, true, ex.Message)); }
        }
        Try("insert-node", "INSERT INTO nodes(id, kind, doc, uid) VALUES(999999999, 'Element', 'H', 'ro-test')");
        var outside = Path.Combine(scratchDir, "sqlite-ro-attach.sqlite").Replace('\\', '/');
        Try("write-other-file", $"ATTACH DATABASE '{outside}' AS x; CREATE TABLE x.t(a);");
        return res;
    }
}
