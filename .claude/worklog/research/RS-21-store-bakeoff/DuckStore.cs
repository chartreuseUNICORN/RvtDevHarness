using System.Globalization;
using DuckDB.NET.Data;

namespace Bakeoff;

/// <summary>DuckDB via DuckDB.NET.Data.Full: nodes/edges tables loaded with COPY, recursive CTEs, plain range join for M7.</summary>
public sealed class DuckStore : IStore
{
    DuckDBConnection? _c;
    public string Name => "duckdb";
    public string Version { get; private set; } = "DuckDB.NET.Data.Full 1.5.6.1";
    public string DbDir { get; }
    string DbPath => Path.Combine(DbDir, "graph.duckdb");
    public string ExtDir { get; }

    const string NodeDdl = @"(id BIGINT PRIMARY KEY, kind VARCHAR NOT NULL, doc VARCHAR NOT NULL, uid VARCHAR NOT NULL, cat VARCHAR, name VARCHAR,
            type_id BIGINT, level_id BIGINT, minx DOUBLE, miny DOUBLE, minz DOUBLE, maxx DOUBLE, maxy DOUBLE, maxz DOUBLE,
            p1 DOUBLE, p2 DOUBLE, p3 DOUBLE, p4 DOUBLE, p5 BIGINT, p6 VARCHAR)";

    public DuckStore(string root, string extDir) { DbDir = Path.Combine(root, "duckdb"); ExtDir = extDir; }

    void Open(string extra)
    {
        Close();
        _c = new DuckDBConnection($"Data Source={DbPath};{extra}");
        _c.Open();
        Version = $"DuckDB.NET.Data.Full 1.5.6.1 / DuckDB {Scalar("SELECT version()")}";
    }

    public void OpenReadWrite() => Open("");
    /// <summary>Strongest documented read-only mode: access_mode=READ_ONLY plus external access off and configuration locked.</summary>
    public void OpenReadOnly() => Open("access_mode=READ_ONLY;enable_external_access=false;autoinstall_known_extensions=false;lock_configuration=true");
    public void Close() { _c?.Dispose(); _c = null; }
    public void Dispose() => Close();

    public DuckDBConnection Conn => _c!;
    public void Exec(string sql) { using var cmd = _c!.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
    public object? Scalar(string sql) { using var cmd = _c!.CreateCommand(); cmd.CommandText = sql; return cmd.ExecuteScalar(); }
    long Long(string sql) => Num.ToLong(Scalar(sql));
    static string P(string path) => path.Replace('\\', '/');

    public void CreateAndLoad(DataMeta meta)
    {
        Close();
        if (Directory.Exists(DbDir)) Directory.Delete(DbDir, true);
        Directory.CreateDirectory(DbDir);
        OpenReadWrite();
        Exec("CREATE TABLE nodes " + NodeDdl);
        Exec("CREATE TABLE edges(src BIGINT NOT NULL, dst BIGINT NOT NULL, kind VARCHAR NOT NULL)");
        Exec($"COPY nodes FROM '{P(meta.NodesCsv)}' (HEADER)");
        Exec($"COPY edges FROM '{P(meta.EdgesCsv)}' (HEADER)");
        Exec("CREATE UNIQUE INDEX ix_nodes_doc_uid ON nodes(doc, uid)");
        Exec("CREATE INDEX ix_edges_src ON edges(src)");
        Exec("CREATE INDEX ix_edges_dst ON edges(dst)");
        Exec("CHECKPOINT");
    }

    public (long nodes, long edges) Counts() => (Long("SELECT count(*) FROM nodes"), Long("SELECT count(*) FROM edges"));

    public long ApplyDelta(DataMeta meta)
    {
        Exec("BEGIN TRANSACTION");
        try
        {
            Exec("CREATE OR REPLACE TEMP TABLE dn " + NodeDdl.Replace(" PRIMARY KEY", ""));
            Exec($"COPY dn FROM '{P(meta.DeltaNodesCsv)}' (HEADER)");
            Exec(@"INSERT INTO nodes SELECT * FROM dn ON CONFLICT (id) DO UPDATE SET kind=excluded.kind, doc=excluded.doc, uid=excluded.uid,
                cat=excluded.cat, name=excluded.name, type_id=excluded.type_id, level_id=excluded.level_id, minx=excluded.minx,
                miny=excluded.miny, minz=excluded.minz, maxx=excluded.maxx, maxy=excluded.maxy, maxz=excluded.maxz, p1=excluded.p1,
                p2=excluded.p2, p3=excluded.p3, p4=excluded.p4, p5=excluded.p5, p6=excluded.p6");
            Exec("DELETE FROM edges WHERE src IN (SELECT id FROM dn)");
            Exec("CREATE OR REPLACE TEMP TABLE de(src BIGINT, dst BIGINT, kind VARCHAR)");
            Exec($"COPY de FROM '{P(meta.DeltaEdgesCsv)}' (HEADER)");
            long n;
            using (var cmd = _c!.CreateCommand()) { cmd.CommandText = "INSERT INTO edges SELECT * FROM de"; n = cmd.ExecuteNonQuery(); }
            Exec("COMMIT");
            Exec("DROP TABLE IF EXISTS dn; DROP TABLE IF EXISTS de;");
            return n;
        }
        catch
        {
            try { Exec("ROLLBACK"); } catch { /* already aborted */ }
            throw;
        }
    }

    public long PointLookup(string doc, string uid)
    {
        using var cmd = _c!.CreateCommand();
        cmd.CommandText = $"SELECT * FROM nodes WHERE doc='{doc}' AND uid='{uid}'";
        using var r = cmd.ExecuteReader();
        long rows = 0;
        var vals = new object[r.FieldCount];
        while (r.Read()) { r.GetValues(vals); rows++; }
        return rows;
    }

    public long ThreeHop(long s) => Long($@"WITH RECURSIVE r(id, d) AS (
            SELECT {s}::BIGINT, 0
            UNION
            SELECT e.dst, r.d + 1 FROM r JOIN edges e ON e.src = r.id WHERE r.d < 3)
        SELECT count(DISTINCT id) FROM r WHERE id <> {s}");

    public long SystemTrace(long s) => Long($@"WITH RECURSIVE
          u(a, b) AS (
            SELECT src, dst FROM edges WHERE kind IN ('HAS_CONNECTOR','CONNECTED_TO')
            UNION ALL
            SELECT dst, src FROM edges WHERE kind IN ('HAS_CONNECTOR','CONNECTED_TO')),
          r(id) AS (
            SELECT {s}::BIGINT
            UNION
            SELECT u.b FROM r JOIN u ON u.a = r.id)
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
        return (Num.ToLong(r.GetValue(0)), Num.ToLong(r.GetValue(1)));
    }

    public long SpatialJoin(long level) => Long($@"SELECT count(*) FROM nodes d JOIN nodes f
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
        Try("write-other-file", $"COPY (SELECT 1 AS a) TO '{P(Path.Combine(scratchDir, "duckdb-ro-copy.csv"))}'");
        Try("unlock-config", "SET access_mode='READ_WRITE'");
        return res;
    }

    /// <summary>Optional DuckPGQ attempt for M5-style traversal. Returns (ok, note, elementCount or -1).</summary>
    public (bool ok, string note, long count, double ms) TryDuckPgq(long equipmentId)
    {
        try
        {
            Directory.CreateDirectory(ExtDir);
            Exec($"SET extension_directory='{P(ExtDir)}'");
            Exec("INSTALL duckpgq FROM community");
            Exec("LOAD duckpgq");
            return (true, "loaded", -1, 0);
        }
        catch (Exception ex) { return (false, ex.Message.Replace('\n', ' ').Replace('\r', ' '), -1, 0); }
    }
}
