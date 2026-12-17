namespace Bakeoff;

/// <summary>
/// Optional DuckPGQ attempt for M5 (connector trace) through SQL/PGQ. Syntax follows the extension's
/// community-extensions description.yml (CREATE PROPERTY GRAPH ... / FROM GRAPH_TABLE ... ANY SHORTEST).
/// The trace edges are materialised both ways into a table so a directed pattern covers the undirected trace.
/// </summary>
public static class DuckPgqRunner
{
    public static List<Result> Run(DuckStore d, DataMeta m, Func<Func<string>, int, int, (double, double, string)> time)
    {
        var res = new List<Result>();
        var setup = d.TryDuckPgq(m.M5Equipment);
        if (!setup.ok) throw new InvalidOperationException("INSTALL/LOAD duckpgq failed: " + setup.note);
        try { d.Exec("SET active_grammar_extensions = ['duckpgq']"); } catch { /* setting only exists on DuckDB 2.0 */ }

        d.Exec(@"CREATE OR REPLACE TABLE pgq_te AS
                 SELECT src, dst FROM edges WHERE kind IN ('HAS_CONNECTOR','CONNECTED_TO')
                 UNION ALL SELECT dst, src FROM edges WHERE kind IN ('HAS_CONNECTOR','CONNECTED_TO')");
        try { d.Exec("DROP PROPERTY GRAPH pgq_g"); } catch { /* not there yet */ }
        d.Exec(@"CREATE PROPERTY GRAPH pgq_g
                 VERTEX TABLES (nodes)
                 EDGE TABLES (pgq_te SOURCE KEY (src) REFERENCES nodes (id)
                                     DESTINATION KEY (dst) REFERENCES nodes (id)
                              LABEL te)");
        long s = m.M5Equipment;
        string q = $@"SELECT count(DISTINCT bid) FROM GRAPH_TABLE (pgq_g
                        MATCH p = ANY SHORTEST (a:nodes WHERE a.id = {s})-[t:te]->{{1,3000}}(b:nodes WHERE b.kind = 'Element')
                        COLUMNS (b.id AS bid)) WHERE bid <> {s}";
        var t = time(() => Convert.ToInt64(d.Scalar(q)).ToString(), 1, 5);
        res.Add(new Result("duckdb+duckpgq", "", "M5", Math.Round(t.Item1, 2), Math.Round(t.Item2, 2), t.Item3,
            "SQL/PGQ ANY SHORTEST {1,3000} over a materialised bidirectional trace-edge table (table build not timed)"));
        return res;
    }
}
