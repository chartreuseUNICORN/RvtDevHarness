using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Bakeoff;

namespace Bakeoff2;

public sealed record EdgeGroup(string Rel, string From, string To, string File, long Count);

/// <summary>
/// The batch files every backend loads: one node file per kind (key-first, see <see cref="NodeRec.Header"/>) and one
/// edge file per (relationship, from-kind, to-kind) with columns src,dst holding node keys. They are derived once from
/// round 1's generic nodes.csv/edges.csv (same generator, same seed) so that every backend reads identical files and no
/// backend has to translate numeric ids. The delta set has the same layout under delta\.
/// </summary>
public sealed class BatchSet
{
    public string Dir { get; set; } = "";
    public Dictionary<string, long> NodeFiles { get; set; } = new();   // kind -> rows
    public List<EdgeGroup> EdgeGroups { get; set; } = new();
    public List<EdgeGroup> DeltaEdgeGroups { get; set; } = new();
    public long NodeCount { get; set; }
    public long EdgeCount { get; set; }
    public int DeltaNodes { get; set; }
    public long DeltaEdges { get; set; }
    public double SplitMs { get; set; }
    // query parameters, as keys
    public string G3Doc { get; set; } = "";
    public string G3Uid { get; set; } = "";
    public string G5EquipDoc { get; set; } = "";
    public string G5EquipUid { get; set; } = "";
    public string LevelDoc { get; set; } = "";
    public string LevelUid { get; set; } = "";

    public string NodePath(string kind) => Path.Combine(Dir, $"nodes_{kind}.csv");
    public string EdgePath(EdgeGroup g) => Path.Combine(Dir, g.File);
    public string DeltaDir => Path.Combine(Dir, "delta");
    public string DeltaNodePath => Path.Combine(DeltaDir, "nodes_Element.csv");
    public string DeltaKeysPath => Path.Combine(DeltaDir, "keys.csv");
    public string DeltaEdgePath(EdgeGroup g) => Path.Combine(DeltaDir, g.File);

    public static BatchSet LoadOrCreate(DataMeta meta, string dataDir)
    {
        var dir = Path.Combine(dataDir, "batch");
        var mf = Path.Combine(dir, "manifest.json");
        if (File.Exists(mf))
        {
            var b = JsonSerializer.Deserialize<BatchSet>(File.ReadAllText(mf))!;
            b.Dir = dir;
            return b;
        }
        var sw = Stopwatch.StartNew();
        var r = Split(meta, dir);
        r.SplitMs = sw.Elapsed.TotalMilliseconds;
        File.WriteAllText(mf, JsonSerializer.Serialize(r, new JsonSerializerOptions { WriteIndented = true }));
        r.Dir = dir;
        return r;
    }

    static BatchSet Split(DataMeta meta, string dir)
    {
        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(Path.Combine(dir, "delta"));
        var utf8 = new UTF8Encoding(false);
        var b = new BatchSet { Dir = dir };
        var kindOf = new Dictionary<long, (string kind, string key, string doc, string uid)>();
        var writers = new Dictionary<string, StreamWriter>();
        StreamWriter W(Dictionary<string, StreamWriter> ws, string path, string header)
        {
            if (!ws.TryGetValue(path, out var w))
            {
                w = new StreamWriter(path, false, utf8, 1 << 20) { NewLine = "\n" };
                w.WriteLine(header);
                ws[path] = w;
            }
            return w;
        }
        string NodeLine(NodeRow n) =>
            string.Join(',', NodeRec.MakeKey(n.Doc, n.Uid), n.Id.ToString(), n.Doc, n.Uid, n.Cat, n.Name,
                NodeRow.F(n.MinX), NodeRow.F(n.MinY), NodeRow.F(n.MinZ), NodeRow.F(n.MaxX), NodeRow.F(n.MaxY), NodeRow.F(n.MaxZ),
                NodeRow.F(n.P1), NodeRow.F(n.P2), NodeRow.F(n.P3), NodeRow.F(n.P4), n.P5.ToString(), n.P6);

        foreach (var line in File.ReadLines(meta.NodesCsv).Skip(1))
        {
            var n = NodeRow.Parse(line);
            var key = NodeRec.MakeKey(n.Doc, n.Uid);
            kindOf[n.Id] = (n.Kind, key, n.Doc, n.Uid);
            W(writers, Path.Combine(dir, $"nodes_{n.Kind}.csv"), NodeRec.Header).WriteLine(NodeLine(n));
            b.NodeFiles[n.Kind] = b.NodeFiles.GetValueOrDefault(n.Kind) + 1;
            b.NodeCount++;
        }
        var groups = new Dictionary<(string, string, string), long>();
        foreach (var line in File.ReadLines(meta.EdgesCsv).Skip(1))
        {
            var f = line.Split(',');
            var s = kindOf[long.Parse(f[0])]; var d = kindOf[long.Parse(f[1])];
            var g = (f[2], s.kind, d.kind);
            W(writers, Path.Combine(dir, $"edges_{f[2]}_{s.kind}_{d.kind}.csv"), "src,dst").WriteLine($"{s.key},{d.key}");
            groups[g] = groups.GetValueOrDefault(g) + 1;
            b.EdgeCount++;
        }
        foreach (var w in writers.Values) w.Dispose();
        writers.Clear();
        b.EdgeGroups = groups.OrderBy(g => g.Key).Select(g => new EdgeGroup(g.Key.Item1, g.Key.Item2, g.Key.Item3, $"edges_{g.Key.Item1}_{g.Key.Item2}_{g.Key.Item3}.csv", g.Value)).ToList();

        // delta: same Elements, same edges as round 1's delta_*.csv, keyed
        var dws = new Dictionary<string, StreamWriter>();
        foreach (var line in File.ReadLines(meta.DeltaNodesCsv).Skip(1))
        {
            var n = NodeRow.Parse(line);
            W(dws, Path.Combine(dir, "delta", "nodes_Element.csv"), NodeRec.Header).WriteLine(NodeLine(n));
            W(dws, Path.Combine(dir, "delta", "keys.csv"), "key").WriteLine(NodeRec.MakeKey(n.Doc, n.Uid));
            b.DeltaNodes++;
        }
        var dgroups = new Dictionary<(string, string, string), long>();
        foreach (var line in File.ReadLines(meta.DeltaEdgesCsv).Skip(1))
        {
            var f = line.Split(',');
            var s = kindOf[long.Parse(f[0])]; var d = kindOf[long.Parse(f[1])];
            var g = (f[2], s.kind, d.kind);
            W(dws, Path.Combine(dir, "delta", $"edges_{f[2]}_{s.kind}_{d.kind}.csv"), "src,dst").WriteLine($"{s.key},{d.key}");
            dgroups[g] = dgroups.GetValueOrDefault(g) + 1;
            b.DeltaEdges++;
        }
        foreach (var w in dws.Values) w.Dispose();
        b.DeltaEdgeGroups = dgroups.OrderBy(g => g.Key).Select(g => new EdgeGroup(g.Key.Item1, g.Key.Item2, g.Key.Item3, $"edges_{g.Key.Item1}_{g.Key.Item2}_{g.Key.Item3}.csv", g.Value)).ToList();

        b.G3Doc = meta.M3Doc; b.G3Uid = meta.M3Uid;
        (b.G5EquipDoc, b.G5EquipUid) = (kindOf[meta.M5Equipment].doc, kindOf[meta.M5Equipment].uid);
        (b.LevelDoc, b.LevelUid) = (kindOf[meta.M7Level].doc, kindOf[meta.M7Level].uid);
        return b;
    }
}
