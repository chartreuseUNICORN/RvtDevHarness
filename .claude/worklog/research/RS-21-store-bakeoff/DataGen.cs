using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Bakeoff;

/// <summary>Query parameters and shape facts produced by the generator (written to meta.json).</summary>
public sealed class DataMeta
{
    public double Scale { get; set; }
    public int Seed { get; set; }
    public string Dir { get; set; } = "";
    public long NodeCount { get; set; }
    public long EdgeCount { get; set; }
    public Dictionary<string, long> NodesByKind { get; set; } = new();
    public Dictionary<string, long> EdgesByKind { get; set; } = new();
    public Dictionary<string, long> ElementsByDocCategory { get; set; } = new();
    public int Systems { get; set; }
    public int LargestSystemSize { get; set; }
    // query parameters
    public string M3Doc { get; set; } = "";
    public string M3Uid { get; set; } = "";
    public long M4Start { get; set; }
    public long M5Equipment { get; set; }
    public long M6Level { get; set; }
    public long M7Level { get; set; }
    public int DeltaNodes { get; set; }
    public int DeltaEdgesNew { get; set; }
    public int DeltaEdgesOld { get; set; }

    public string NodesCsv => Path.Combine(Dir, "nodes.csv");
    public string EdgesCsv => Path.Combine(Dir, "edges.csv");
    public string DeltaNodesCsv => Path.Combine(Dir, "delta_nodes.csv");
    public string DeltaEdgesCsv => Path.Combine(Dir, "delta_edges.csv");
    public string DeltaIdsCsv => Path.Combine(Dir, "delta_ids.csv");

    public static DataMeta Load(string dir) =>
        JsonSerializer.Deserialize<DataMeta>(File.ReadAllText(Path.Combine(dir, "meta.json")))!;
}

/// <summary>One node row; every column is always populated (no NULLs) so all three CSV readers agree.</summary>
public sealed class NodeRow
{
    public long Id; public string Kind = ""; public string Doc = ""; public string Uid = ""; public string Cat = "";
    public string Name = ""; public long TypeId = -1; public long LevelId = -1;
    public double MinX, MinY, MinZ, MaxX, MaxY, MaxZ;
    public double P1, P2, P3, P4; public long P5; public string P6 = "-";

    public const string Header = "id,kind,doc,uid,cat,name,type_id,level_id,minx,miny,minz,maxx,maxy,maxz,p1,p2,p3,p4,p5,p6";

    public string ToCsv()
    {
        var c = CultureInfo.InvariantCulture;
        return string.Join(',', Id.ToString(c), Kind, Doc, Uid, Cat, Name, TypeId.ToString(c), LevelId.ToString(c),
            F(MinX), F(MinY), F(MinZ), F(MaxX), F(MaxY), F(MaxZ), F(P1), F(P2), F(P3), F(P4), P5.ToString(c), P6);
    }

    public static string F(double v) => Math.Round(v, 3).ToString("0.###", CultureInfo.InvariantCulture);

    public static NodeRow Parse(string line)
    {
        var f = line.Split(',');
        var c = CultureInfo.InvariantCulture;
        return new NodeRow
        {
            Id = long.Parse(f[0], c), Kind = f[1], Doc = f[2], Uid = f[3], Cat = f[4], Name = f[5],
            TypeId = long.Parse(f[6], c), LevelId = long.Parse(f[7], c),
            MinX = double.Parse(f[8], c), MinY = double.Parse(f[9], c), MinZ = double.Parse(f[10], c),
            MaxX = double.Parse(f[11], c), MaxY = double.Parse(f[12], c), MaxZ = double.Parse(f[13], c),
            P1 = double.Parse(f[14], c), P2 = double.Parse(f[15], c), P3 = double.Parse(f[16], c), P4 = double.Parse(f[17], c),
            P5 = long.Parse(f[18], c), P6 = f[19],
        };
    }
}

/// <summary>
/// Deterministic Revit-shaped graph generator. Strings never contain commas or quotes, so the CSV needs
/// no quoting and the three engines' CSV readers and the hand-rolled SQLite loader see identical values.
/// </summary>
public sealed class DataGen
{
    const double Footprint = 200.0, RoomSize = 25.0, LevelHeight = 4.0;
    const int LevelsPerDoc = 10, TypesPerCategory = 40;

    readonly Random _r;
    readonly double _s;
    long _next;
    readonly List<NodeRow> _nodes = new();
    readonly List<(long s, long d, string k)> _edges = new();
    readonly Dictionary<string, long> _docNode = new();
    readonly Dictionary<string, long[]> _levels = new();
    readonly Dictionary<(string doc, int lvl, int ix, int iy), long> _rooms = new();
    readonly Dictionary<(string doc, string cat), long[]> _types = new();
    readonly Dictionary<(string doc, string cat), List<long>> _elems = new();
    readonly Dictionary<long, NodeRow> _byId = new();

    DataGen(double scale, int seed) { _s = scale; _r = new Random(seed); }

    public static DataMeta Generate(string dir, double scale, int seed)
    {
        Directory.CreateDirectory(dir);
        var g = new DataGen(scale, seed);
        var meta = g.Build();
        meta.Dir = dir; meta.Scale = scale; meta.Seed = seed;
        g.WriteFiles(meta);
        File.WriteAllText(Path.Combine(dir, "meta.json"), JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = true }));
        return meta;
    }

    int N(int full) => Math.Max(1, (int)Math.Round(full * _s));
    double U(double a, double b) => a + _r.NextDouble() * (b - a);
    string Guid8() => _r.NextInt64(0, long.MaxValue).ToString("x16");

    NodeRow AddNode(string kind, string doc, string cat, string name)
    {
        var n = new NodeRow { Id = _next++, Kind = kind, Doc = doc, Cat = cat, Name = name };
        n.Uid = $"{Guid8()}-{n.Id:x8}";
        _nodes.Add(n); _byId[n.Id] = n;
        return n;
    }

    void Edge(long s, long d, string k) => _edges.Add((s, d, k));

    long RoomAt(string doc, int lvl, double x, double y)
    {
        int ix = Math.Clamp((int)(x / RoomSize), 0, 7), iy = Math.Clamp((int)(y / RoomSize), 0, 7);
        return _rooms.TryGetValue((doc, lvl, ix, iy), out var id) ? id : -1;
    }

    NodeRow AddElement(string doc, string cat, int lvl, double x0, double y0, double z0, double x1, double y1, double z1,
        long hostId = -1, bool twoRooms = false)
    {
        var types = _types[(doc, cat)];
        var typeId = types[_r.Next(types.Length)];
        var e = AddNode("Element", doc, cat, $"{cat.Replace(' ', '_')}-{_next}");
        e.TypeId = typeId; e.LevelId = _levels[doc][lvl];
        e.MinX = Math.Min(x0, x1); e.MaxX = Math.Max(x0, x1);
        e.MinY = Math.Min(y0, y1); e.MaxY = Math.Max(y0, y1);
        e.MinZ = Math.Min(z0, z1); e.MaxZ = Math.Max(z0, z1);
        e.P1 = U(0, 100); e.P2 = U(0, 10); e.P3 = U(-5, 5); e.P4 = U(0, 1000); e.P5 = _r.Next(0, 50);
        e.P6 = "mark" + _r.Next(0, 5000);
        Edge(e.Id, typeId, "INSTANCE_OF");
        Edge(e.Id, e.LevelId, "ON_LEVEL");
        double cx = (e.MinX + e.MaxX) / 2, cy = (e.MinY + e.MaxY) / 2;
        var room = RoomAt(doc, lvl, cx, cy);
        if (room >= 0)
        {
            Edge(e.Id, room, "IN_ROOM");
            if (twoRooms)
            {
                var other = RoomAt(doc, lvl, cx + RoomSize, cy);
                if (other < 0 || other == room) other = RoomAt(doc, lvl, cx - RoomSize, cy);
                if (other >= 0 && other != room) Edge(e.Id, other, "IN_ROOM");
            }
        }
        if (hostId >= 0) Edge(e.Id, hostId, "HOSTED_BY");
        if (!_elems.TryGetValue((doc, cat), out var list)) _elems[(doc, cat)] = list = new List<long>();
        list.Add(e.Id);
        return e;
    }

    DataMeta Build()
    {
        var meta = new DataMeta();
        string[] docs = { "H", "L1", "L2" };
        var docCats = new Dictionary<string, string[]>
        {
            ["H"] = new[] { "Walls", "Doors", "Windows", "Furniture", "Lighting Fixtures", "Mechanical Equipment", "Ducts", "Duct Fittings", "Air Terminals" },
            ["L1"] = new[] { "Structural Framing", "Structural Columns", "Floors", "Structural Foundations" },
            ["L2"] = new[] { "Plumbing Fixtures", "Mechanical Equipment", "Pipes", "Pipe Fittings" },
        };
        foreach (var d in docs)
        {
            var dn = AddNode("Document", d, "Document", $"Doc-{d}");
            _docNode[d] = dn.Id;
            var lv = new long[LevelsPerDoc];
            for (int i = 0; i < LevelsPerDoc; i++)
            {
                var l = AddNode("Level", d, "Levels", $"Level-{i:00}");
                l.MinX = 0; l.MinY = 0; l.MinZ = i * LevelHeight; l.MaxX = Footprint; l.MaxY = Footprint; l.MaxZ = (i + 1) * LevelHeight;
                l.P1 = i * LevelHeight;
                lv[i] = l.Id;
            }
            _levels[d] = lv;
            if (d != "L1")
            {
                for (int i = 0; i < LevelsPerDoc; i++)
                for (int ix = 0; ix < 8; ix++)
                for (int iy = 0; iy < 8; iy++)
                {
                    var rm = AddNode("Room", d, "Rooms", $"Room-{i}{ix}{iy}");
                    rm.LevelId = lv[i];
                    rm.MinX = ix * RoomSize; rm.MinY = iy * RoomSize; rm.MinZ = i * LevelHeight;
                    rm.MaxX = rm.MinX + RoomSize; rm.MaxY = rm.MinY + RoomSize; rm.MaxZ = rm.MinZ + LevelHeight;
                    _rooms[(d, i, ix, iy)] = rm.Id;
                    Edge(rm.Id, lv[i], "ON_LEVEL");
                }
            }
            foreach (var cat in docCats[d])
            {
                var t = new long[TypesPerCategory];
                for (int i = 0; i < TypesPerCategory; i++)
                {
                    var tn = AddNode("ElementType", d, cat, $"{cat.Replace(' ', '_')}-Type-{i}");
                    t[i] = tn.Id;
                }
                _types[(d, cat)] = t;
            }
        }
        // links: host doc -> link instance -> linked doc
        foreach (var ld in new[] { "L1", "L2" })
        {
            var li = AddNode("LinkInstance", "H", "RVT Links", $"Link-{ld}");
            Edge(_docNode["H"], li.Id, "LINKS");
            Edge(li.Id, _docNode[ld], "LINKS");
        }

        int Lvl() => _r.Next(LevelsPerDoc);
        double Z(int lvl) => lvl * LevelHeight;

        // ---- host architecture
        var walls = new List<NodeRow>();
        for (int i = 0; i < N(30000); i++)
        {
            int l = Lvl(); double x = U(1, 190), y = U(1, 190), len = U(3, 10);
            bool alongX = _r.Next(2) == 0;
            var w = alongX ? AddElement("H", "Walls", l, x, y, Z(l), x + len, y + 0.2, Z(l) + LevelHeight, twoRooms: _r.NextDouble() < 0.7)
                           : AddElement("H", "Walls", l, x, y, Z(l), x + 0.2, y + len, Z(l) + LevelHeight, twoRooms: _r.NextDouble() < 0.7);
            walls.Add(w);
        }
        void Hosted(string cat, int count, double h0, double h1)
        {
            for (int i = 0; i < count; i++)
            {
                var w = walls[_r.Next(walls.Count)];
                int l = Array.IndexOf(_levels["H"], w.LevelId);
                double x = U(w.MinX, w.MaxX), y = U(w.MinY, w.MaxY);
                AddElement("H", cat, l, x, y, Z(l) + h0, Math.Min(x + 0.9, w.MaxX + 0.9), y + 0.2, Z(l) + h1, hostId: w.Id);
            }
        }
        Hosted("Doors", N(10000), 0, 2.1);
        Hosted("Windows", N(8000), 0.9, 2.1);
        for (int i = 0; i < N(25000); i++)
        {
            int l = Lvl(); double x = U(0, 199), y = U(0, 199);
            AddElement("H", "Furniture", l, x, y, Z(l), x + 1, y + 1, Z(l) + 1);
        }
        for (int i = 0; i < N(15000); i++)
        {
            int l = Lvl(); double x = U(0, 199), y = U(0, 199);
            AddElement("H", "Lighting Fixtures", l, x, y, Z(l) + 3.3, x + 0.6, y + 0.6, Z(l) + 3.4);
        }

        // ---- linked structure (L1): beams in the ceiling band, columns, slabs, foundations
        for (int i = 0; i < N(40000); i++)
        {
            int l = Lvl(); double x = U(0, 190), y = U(0, 190), len = U(6, 12);
            if (_r.Next(2) == 0) AddElement("L1", "Structural Framing", l, x, y, Z(l) + 3.4, Math.Min(x + len, Footprint), y + 0.3, Z(l) + 4.0);
            else AddElement("L1", "Structural Framing", l, x, y, Z(l) + 3.4, x + 0.3, Math.Min(y + len, Footprint), Z(l) + 4.0);
        }
        for (int i = 0; i < N(8000); i++)
        {
            int l = Lvl(); double x = _r.Next(0, 26) * 8.0, y = _r.Next(0, 26) * 8.0;
            AddElement("L1", "Structural Columns", l, x, y, Z(l), x + 0.5, y + 0.5, Z(l) + LevelHeight);
        }
        for (int i = 0; i < N(2000); i++)
        {
            int l = Lvl(); double x = _r.Next(0, 8) * RoomSize, y = _r.Next(0, 8) * RoomSize;
            AddElement("L1", "Floors", l, x, y, Z(l), x + RoomSize, y + RoomSize, Z(l) + 0.3);
        }
        for (int i = 0; i < N(2000); i++)
        {
            double x = U(0, 198), y = U(0, 198);
            AddElement("L1", "Structural Foundations", 0, x, y, -1.0, x + 2, y + 2, 0);
        }
        // ---- linked MEP (L2) fixtures
        for (int i = 0; i < N(8000); i++)
        {
            int l = Lvl(); double x = U(0, 199), y = U(0, 199);
            AddElement("L2", "Plumbing Fixtures", l, x, y, Z(l), x + 0.6, y + 0.5, Z(l) + 0.9);
        }

        // ---- MEP systems (host ducts, linked pipes)
        long largestEquip = -1; int largestSize = 0; int systems = 0;
        void Systems(string doc, int count, string segCat, string fitCat, string? termCat, double zLo, double zHi, double cross, string prefix)
        {
            for (int sIdx = 0; sIdx < count; sIdx++)
            {
                int size = _r.Next(50, 501);
                int l = Lvl();
                var sys = AddNode("System", doc, "Systems", $"{prefix}-{sIdx}");
                sys.LevelId = _levels[doc][l];
                systems++;
                var open = new List<(long conn, NodeRow elem)>();
                var members = new List<NodeRow>();
                NodeRow MakeConnectors(NodeRow e, int k, out long first)
                {
                    first = -1;
                    for (int c = 0; c < k; c++)
                    {
                        var cn = AddNode("Connector", doc, "Connectors", $"C{c}");
                        cn.LevelId = e.LevelId;
                        cn.MinX = cn.MaxX = (e.MinX + e.MaxX) / 2; cn.MinY = cn.MaxY = (e.MinY + e.MaxY) / 2; cn.MinZ = cn.MaxZ = (e.MinZ + e.MaxZ) / 2;
                        Edge(e.Id, cn.Id, "HAS_CONNECTOR");
                        if (c == 0) first = cn.Id; else open.Add((cn.Id, e));
                    }
                    return e;
                }
                void Pair(long a, long b) { Edge(a, b, "CONNECTED_TO"); Edge(b, a, "CONNECTED_TO"); }

                double ex = U(10, 180), ey = U(10, 180);
                var equip = AddElement(doc, "Mechanical Equipment", l, ex, ey, Z(l) + 2.5, ex + 2, ey + 2, Z(l) + 3.6);
                Edge(equip.Id, sys.Id, "MEMBER_OF");
                members.Add(equip);
                MakeConnectors(equip, _r.Next(2, 5), out var eqFirst);
                open.Add((eqFirst, equip));
                for (int k = 1; k < size && open.Count > 0; k++)
                {
                    int pick = _r.NextDouble() < 0.6 ? open.Count - 1 : _r.Next(open.Count);
                    var (pc, pe) = open[pick];
                    open.RemoveAt(pick);
                    double px = (pe.MinX + pe.MaxX) / 2, py = (pe.MinY + pe.MaxY) / 2;
                    double roll = _r.NextDouble();
                    NodeRow e;
                    int conns;
                    if (roll < 0.70)
                    {
                        double len = U(2, 6); int dir = _r.Next(4);
                        double nx = Math.Clamp(px + (dir == 0 ? len : dir == 1 ? -len : 0), 0.5, Footprint - 0.5);
                        double ny = Math.Clamp(py + (dir == 2 ? len : dir == 3 ? -len : 0), 0.5, Footprint - 0.5);
                        e = AddElement(doc, segCat, l, Math.Min(px, nx) - cross / 2, Math.Min(py, ny) - cross / 2, Z(l) + zLo,
                            Math.Max(px, nx) + cross / 2, Math.Max(py, ny) + cross / 2, Z(l) + zHi);
                        conns = 2;
                    }
                    else if (roll < 0.95 || termCat is null)
                    {
                        e = AddElement(doc, fitCat, l, px - 0.4, py - 0.4, Z(l) + zLo, px + 0.4, py + 0.4, Z(l) + zHi);
                        conns = _r.Next(3, 5);
                    }
                    else
                    {
                        e = AddElement(doc, termCat, l, px - 0.3, py - 0.3, Z(l) + zLo - 0.3, px + 0.3, py + 0.3, Z(l) + zLo);
                        conns = 2;
                    }
                    Edge(e.Id, sys.Id, "MEMBER_OF");
                    members.Add(e);
                    MakeConnectors(e, conns, out var first);
                    Pair(pc, first);
                }
                // a few loops so traversals must be cycle-safe
                for (int lp = 0; lp < 3 && open.Count >= 2; lp++)
                {
                    int a = _r.Next(open.Count);
                    var ca = open[a]; open.RemoveAt(a);
                    int b = _r.Next(open.Count);
                    var cb = open[b];
                    if (cb.elem.Id == ca.elem.Id) continue;
                    open.RemoveAt(b);
                    Pair(ca.conn, cb.conn);
                }
                if (doc == "H" && members.Count > largestSize) { largestSize = members.Count; largestEquip = equip.Id; }
            }
        }
        Systems("H", N(220), "Ducts", "Duct Fittings", "Air Terminals", 3.0, 3.6, 0.6, "M-Supply");
        Systems("L2", N(120), "Pipes", "Pipe Fittings", null, 2.6, 3.5, 0.15, "P-DomesticCold");

        // ---- query parameters
        var ducts = _elems[("H", "Ducts")];
        var m3 = _byId[ducts[ducts.Count / 3]];
        meta.M3Doc = m3.Doc; meta.M3Uid = m3.Uid;
        meta.M4Start = ducts[ducts.Count / 2];
        meta.M5Equipment = largestEquip;
        meta.LargestSystemSize = largestSize;
        // M6/M7 use the level of the largest host system, so the level is guaranteed to carry ducts.
        meta.M6Level = _byId[largestEquip].LevelId;
        meta.M7Level = _byId[largestEquip].LevelId;
        meta.Systems = systems;

        meta.NodeCount = _nodes.Count;
        meta.EdgeCount = _edges.Count;
        foreach (var g in _nodes.GroupBy(n => n.Kind)) meta.NodesByKind[g.Key] = g.LongCount();
        foreach (var g in _edges.GroupBy(e => e.k)) meta.EdgesByKind[g.Key] = g.LongCount();
        foreach (var kv in _elems.OrderBy(k => k.Key.doc).ThenBy(k => k.Key.cat)) meta.ElementsByDocCategory[$"{kv.Key.doc}/{kv.Key.cat}"] = kv.Value.Count;
        return meta;
    }

    void WriteFiles(DataMeta meta)
    {
        var utf8 = new UTF8Encoding(false);
        using (var w = new StreamWriter(meta.NodesCsv, false, utf8, 1 << 20))
        {
            w.NewLine = "\n";
            w.WriteLine(NodeRow.Header);
            foreach (var n in _nodes) w.WriteLine(n.ToCsv());
        }
        using (var w = new StreamWriter(meta.EdgesCsv, false, utf8, 1 << 20))
        {
            w.NewLine = "\n";
            w.WriteLine("src,dst,kind");
            foreach (var (s, d, k) in _edges) w.WriteLine($"{s},{d},{k}");
        }

        // Delta: 1,000 host Elements (every k-th host element), type swap + new name/params + bbox nudge, all
        // their outgoing edges replaced (same set with the new type). Applying it repeatedly is idempotent.
        var hostElems = _nodes.Where(n => n.Kind == "Element" && n.Doc == "H").ToList();
        int want = Math.Min(1000, hostElems.Count);
        int step = Math.Max(1, hostElems.Count / want);
        var chosen = new List<NodeRow>();
        for (int i = 0; i < hostElems.Count && chosen.Count < want; i += step) chosen.Add(hostElems[i]);
        var chosenIds = chosen.Select(c => c.Id).ToHashSet();
        var outgoing = _edges.Where(e => chosenIds.Contains(e.s)).ToLookup(e => e.s);
        int newEdges = 0, oldEdges = 0;
        using (var wn = new StreamWriter(meta.DeltaNodesCsv, false, utf8))
        using (var we = new StreamWriter(meta.DeltaEdgesCsv, false, utf8))
        using (var wi = new StreamWriter(meta.DeltaIdsCsv, false, utf8))
        {
            wn.NewLine = we.NewLine = wi.NewLine = "\n";
            wn.WriteLine(NodeRow.Header); we.WriteLine("src,dst,kind"); wi.WriteLine("id");
            foreach (var c in chosen)
            {
                var types = _types[(c.Doc, c.Cat)];
                var newType = types[(Array.IndexOf(types, c.TypeId) + 1) % types.Length];
                var u = new NodeRow
                {
                    Id = c.Id, Kind = c.Kind, Doc = c.Doc, Uid = c.Uid, Cat = c.Cat, Name = c.Name + "-v2", TypeId = newType,
                    LevelId = c.LevelId, MinX = c.MinX + 0.1, MinY = c.MinY, MinZ = c.MinZ, MaxX = c.MaxX + 0.1, MaxY = c.MaxY, MaxZ = c.MaxZ,
                    P1 = c.P1 + 1, P2 = c.P2, P3 = c.P3, P4 = c.P4, P5 = c.P5 + 1, P6 = c.P6 + "x",
                };
                wn.WriteLine(u.ToCsv());
                wi.WriteLine(c.Id);
                foreach (var e in outgoing[c.Id])
                {
                    oldEdges++;
                    var dst = e.k == "INSTANCE_OF" ? newType : e.d;
                    we.WriteLine($"{e.s},{dst},{e.k}");
                    newEdges++;
                }
            }
        }
        meta.DeltaNodes = chosen.Count; meta.DeltaEdgesNew = newEdges; meta.DeltaEdgesOld = oldEdges;
    }
}
