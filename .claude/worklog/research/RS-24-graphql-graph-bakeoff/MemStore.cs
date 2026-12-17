using System.Diagnostics;

namespace Bakeoff2;

/// <summary>
/// Backend 1: an in-memory property graph in plain managed structures. Nodes in an array (dense index), a key -> index
/// dictionary, per-node outgoing and incoming adjacency lists tagged with the edge kind, and a uniform XY grid per
/// (document, category) for bounding boxes. Reads take a read lock; the delta takes the write lock.
/// </summary>
public sealed class MemStore : IGraphStore
{
    struct Adj { public byte Rel; public int Nbr; public Adj(byte r, int n) { Rel = r; Nbr = n; } }

    static readonly string[] Rels = { "ON_LEVEL", "INSTANCE_OF", "HAS_CONNECTOR", "IN_ROOM", "CONNECTED_TO", "MEMBER_OF", "HOSTED_BY", "LINKS" };
    static readonly Dictionary<string, byte> RelIx = Rels.Select((r, i) => (r, (byte)i)).ToDictionary(x => x.r, x => x.Item2);
    const double Cell = 5.0;
    const int GridN = 41; // 0..205 m

    readonly ReaderWriterLockSlim _lock = new(LockRecursionPolicy.NoRecursion);
    List<NodeRec> _nodes = new();
    Dictionary<string, int> _ix = new();
    List<List<Adj>?> _out = new(), _in = new();
    Dictionary<(string doc, string cat), List<int>[]> _grid = new();
    long _queries;

    public string Name => "inmemory";
    public string Version => $".NET {Environment.Version} managed structures";
    public long Queries => Interlocked.Read(ref _queries);
    public string? LoadedFrom { get; private set; }

    // ---------- load

    public double PrepareEmpty()
    {
        _lock.EnterWriteLock();
        try { Reset(); } finally { _lock.ExitWriteLock(); }
        GC.Collect();
        return 0;
    }

    public void BulkLoad(BatchSet b)
    {
        _lock.EnterWriteLock();
        try
        {
            Reset();
            foreach (var kind in b.NodeFiles.Keys.OrderBy(k => k))
                foreach (var line in File.ReadLines(b.NodePath(kind)).Skip(1))
                    AddNode(NodeRec.Parse(kind, line));
            foreach (var g in b.EdgeGroups)
            {
                var rel = RelIx[g.Rel];
                foreach (var line in File.ReadLines(b.EdgePath(g)).Skip(1))
                {
                    int c = line.IndexOf(',');
                    AddEdge(_ix[line[..c]], rel, _ix[line[(c + 1)..]]);
                }
            }
            BuildGrid();
            LoadedFrom = "csv";
        }
        finally { _lock.ExitWriteLock(); }
    }

    void Reset()
    {
        _nodes = new(); _ix = new(); _out = new(); _in = new(); _grid = new();
    }

    void AddNode(NodeRec n)
    {
        _ix[n.Key] = _nodes.Count;
        _nodes.Add(n); _out.Add(null); _in.Add(null);
    }

    void AddEdge(int s, byte rel, int d)
    {
        (_out[s] ??= new List<Adj>(2)).Add(new Adj(rel, d));
        (_in[d] ??= new List<Adj>(2)).Add(new Adj(rel, s));
    }

    static (int x0, int y0, int x1, int y1) Cells(NodeRec n) =>
        (Math.Clamp((int)(n.MinX / Cell), 0, GridN - 1), Math.Clamp((int)(n.MinY / Cell), 0, GridN - 1),
         Math.Clamp((int)(n.MaxX / Cell), 0, GridN - 1), Math.Clamp((int)(n.MaxY / Cell), 0, GridN - 1));

    void GridAdd(int i)
    {
        var n = _nodes[i];
        if (n.Kind != "Element") return;
        if (!_grid.TryGetValue((n.Doc, n.Cat), out var g)) _grid[(n.Doc, n.Cat)] = g = new List<int>[GridN * GridN];
        var (x0, y0, x1, y1) = Cells(n);
        for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) (g[x * GridN + y] ??= new List<int>()).Add(i);
    }

    void GridRemove(int i, NodeRec old)
    {
        if (old.Kind != "Element" || !_grid.TryGetValue((old.Doc, old.Cat), out var g)) return;
        var (x0, y0, x1, y1) = Cells(old);
        for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) g[x * GridN + y]?.Remove(i);
    }

    void BuildGrid() { for (int i = 0; i < _nodes.Count; i++) GridAdd(i); }

    // ---------- binary snapshot (G8 alternative)

    public void WriteSnapshot(string path)
    {
        _lock.EnterReadLock();
        try
        {
            using var w = new BinaryWriter(new BufferedStream(File.Create(path), 1 << 20));
            w.Write(_nodes.Count);
            foreach (var n in _nodes)
            {
                w.Write(n.Kind); w.Write(n.Key); w.Write(n.Id); w.Write(n.Doc); w.Write(n.Uid); w.Write(n.Cat); w.Write(n.Name);
                w.Write(n.MinX); w.Write(n.MinY); w.Write(n.MinZ); w.Write(n.MaxX); w.Write(n.MaxY); w.Write(n.MaxZ);
                w.Write(n.P1); w.Write(n.P2); w.Write(n.P3); w.Write(n.P4); w.Write(n.P5); w.Write(n.P6);
            }
            for (int i = 0; i < _nodes.Count; i++)
            {
                var o = _out[i];
                w.Write(o?.Count ?? 0);
                if (o != null) foreach (var a in o) { w.Write(a.Rel); w.Write(a.Nbr); }
            }
        }
        finally { _lock.ExitReadLock(); }
    }

    public void LoadSnapshot(string path)
    {
        _lock.EnterWriteLock();
        try
        {
            Reset();
            using var r = new BinaryReader(new BufferedStream(File.OpenRead(path), 1 << 20));
            int count = r.ReadInt32();
            _nodes.Capacity = count; _out.Capacity = count; _in.Capacity = count;
            for (int i = 0; i < count; i++)
            {
                AddNode(new NodeRec
                {
                    Kind = string.Intern(r.ReadString()), Key = r.ReadString(), Id = r.ReadInt64(), Doc = string.Intern(r.ReadString()), Uid = r.ReadString(),
                    Cat = string.Intern(r.ReadString()), Name = r.ReadString(),
                    MinX = r.ReadDouble(), MinY = r.ReadDouble(), MinZ = r.ReadDouble(), MaxX = r.ReadDouble(), MaxY = r.ReadDouble(), MaxZ = r.ReadDouble(),
                    P1 = r.ReadDouble(), P2 = r.ReadDouble(), P3 = r.ReadDouble(), P4 = r.ReadDouble(), P5 = r.ReadInt64(), P6 = r.ReadString(),
                });
            }
            for (int i = 0; i < count; i++)
            {
                int k = r.ReadInt32();
                for (int j = 0; j < k; j++) { var rel = r.ReadByte(); var d = r.ReadInt32(); AddEdge(i, rel, d); }
            }
            BuildGrid();
            LoadedFrom = "snapshot";
        }
        finally { _lock.ExitWriteLock(); }
    }

    // ---------- write path

    public long ApplyDelta(BatchSet b)
    {
        Interlocked.Increment(ref _queries);
        // parse outside the lock; apply under the write lock
        var nodes = File.ReadLines(b.DeltaNodePath).Skip(1).Select(l => NodeRec.Parse("Element", l)).ToList();
        var keys = File.ReadLines(b.DeltaKeysPath).Skip(1).ToList();
        var edges = new List<(string s, byte rel, string d)>();
        foreach (var g in b.DeltaEdgeGroups)
            foreach (var line in File.ReadLines(b.DeltaEdgePath(g)).Skip(1))
            {
                int c = line.IndexOf(',');
                edges.Add((line[..c], RelIx[g.Rel], line[(c + 1)..]));
            }
        _lock.EnterWriteLock();
        try
        {
            foreach (var n in nodes)
            {
                if (_ix.TryGetValue(n.Key, out var i))
                {
                    GridRemove(i, _nodes[i]);
                    _nodes[i] = n; // replace, never mutate: readers may still hold the old object
                    GridAdd(i);
                }
                else { AddNode(n); GridAdd(_nodes.Count - 1); }
            }
            foreach (var k in keys)
            {
                var s = _ix[k];
                var o = _out[s];
                if (o == null) continue;
                foreach (var a in o)
                {
                    var inl = _in[a.Nbr]!;
                    int at = inl.FindIndex(x => x.Nbr == s && x.Rel == a.Rel);
                    if (at >= 0) inl.RemoveAt(at);
                }
                o.Clear();
            }
            foreach (var (s, rel, d) in edges) AddEdge(_ix[s], rel, _ix[d]);
            return edges.Count;
        }
        finally { _lock.ExitWriteLock(); }
    }

    public (long nodes, long edges) Counts()
    {
        _lock.EnterReadLock();
        try { return (_nodes.Count, _out.Sum(o => (long)(o?.Count ?? 0))); }
        finally { _lock.ExitReadLock(); }
    }

    public long SizeOnDiskBytes() => 0;
    public void Close() { }
    public void Dispose() { }

    // ---------- reads

    public Task<NodeRec?> FindAsync(string kind, string key)
    {
        Interlocked.Increment(ref _queries);
        _lock.EnterReadLock();
        try { return Task.FromResult(_ix.TryGetValue(key, out var i) && _nodes[i].Kind == kind ? _nodes[i] : null); }
        finally { _lock.ExitReadLock(); }
    }

    public Task<IReadOnlyDictionary<string, Page>> NeighborsAsync(EdgeSpec spec, IReadOnlyList<string> parentKeys)
    {
        Interlocked.Increment(ref _queries);
        var rel = RelIx[spec.Rel];
        var res = new Dictionary<string, Page>();
        _lock.EnterReadLock();
        try
        {
            foreach (var k in parentKeys)
            {
                if (!_ix.TryGetValue(k, out var p) || _nodes[p].Kind != spec.ParentKind) continue;
                var adj = spec.Out ? _out[p] : _in[p];
                if (adj == null) continue;
                var list = new List<NodeRec>();
                foreach (var a in adj)
                    if (a.Rel == rel && _nodes[a.Nbr].Kind == spec.NbrKind) list.Add(_nodes[a.Nbr]);
                if (list.Count == 0) continue;
                list.Sort((x, y) => x.Id.CompareTo(y.Id));
                res[k] = new Page(list.Count, list.Count > spec.First ? list.GetRange(0, spec.First) : list);
            }
        }
        finally { _lock.ExitReadLock(); }
        return Task.FromResult<IReadOnlyDictionary<string, Page>>(res);
    }

    public Task<Page> ConnectedElementsAsync(string elementKey, int maxDepth, int first)
    {
        Interlocked.Increment(ref _queries);
        byte hc = RelIx["HAS_CONNECTOR"], ct = RelIx["CONNECTED_TO"];
        _lock.EnterReadLock();
        try
        {
            if (!_ix.TryGetValue(elementKey, out var start)) return Task.FromResult(Page.Empty);
            var seen = new HashSet<int> { start };
            var frontier = new List<int> { start };
            var found = new List<NodeRec>();
            for (int depth = 0; depth < maxDepth && frontier.Count > 0; depth++)
            {
                var next = new List<int>();
                foreach (var e in frontier)
                {
                    var eo = _out[e]; if (eo == null) continue;
                    foreach (var c in eo)
                    {
                        if (c.Rel != hc) continue;
                        var co = _out[c.Nbr]; if (co == null) continue;
                        foreach (var p in co)
                        {
                            if (p.Rel != ct) continue;
                            var pi = _in[p.Nbr]; if (pi == null) continue;
                            foreach (var owner in pi)
                                if (owner.Rel == hc && _nodes[owner.Nbr].Kind == "Element" && seen.Add(owner.Nbr))
                                { next.Add(owner.Nbr); found.Add(_nodes[owner.Nbr]); }
                        }
                    }
                }
                frontier = next;
            }
            found.Sort((x, y) => x.Id.CompareTo(y.Id));
            return Task.FromResult(new Page(found.Count, found.Count > first ? found.GetRange(0, first) : found));
        }
        finally { _lock.ExitReadLock(); }
    }

    public Task<IReadOnlyList<RoomCategoryCount>> RoomCategoryCountsAsync(string levelKey)
    {
        Interlocked.Increment(ref _queries);
        byte ol = RelIx["ON_LEVEL"], ir = RelIx["IN_ROOM"];
        _lock.EnterReadLock();
        try
        {
            var counts = new Dictionary<(int room, string cat), int>();
            if (_ix.TryGetValue(levelKey, out var l) && _in[l] is { } li)
                foreach (var a in li)
                {
                    if (a.Rel != ol || _nodes[a.Nbr].Kind != "Element" || _out[a.Nbr] is not { } eo) continue;
                    var cat = _nodes[a.Nbr].Cat;
                    foreach (var r in eo)
                        if (r.Rel == ir && _nodes[r.Nbr].Kind == "Room")
                            counts[(r.Nbr, cat)] = counts.GetValueOrDefault((r.Nbr, cat)) + 1;
                }
            IReadOnlyList<RoomCategoryCount> res = counts
                .Select(kv => new RoomCategoryCount(_nodes[kv.Key.room], kv.Key.cat, kv.Value))
                .OrderBy(x => x.Room.Id).ThenBy(x => x.Category, StringComparer.Ordinal).ToList();
            return Task.FromResult(res);
        }
        finally { _lock.ExitReadLock(); }
    }

    public Task<OverlapPage> OverlapsAsync(string levelKey, string category, string otherDoc, string otherCategory, int first)
    {
        Interlocked.Increment(ref _queries);
        byte ol = RelIx["ON_LEVEL"];
        _lock.EnterReadLock();
        try
        {
            var pairs = new List<(NodeRec a, NodeRec b)>();
            if (_ix.TryGetValue(levelKey, out var l) && _in[l] is { } li && _grid.TryGetValue((otherDoc, otherCategory), out var g))
            {
                var seen = new HashSet<int>();
                foreach (var a in li)
                {
                    var d = _nodes[a.Nbr];
                    if (a.Rel != ol || d.Kind != "Element" || d.Cat != category) continue;
                    seen.Clear();
                    var (x0, y0, x1, y1) = Cells(d);
                    for (int x = x0; x <= x1; x++)
                        for (int y = y0; y <= y1; y++)
                            if (g[x * GridN + y] is { } cell)
                                foreach (var fi in cell)
                                    if (seen.Add(fi) && d.Intersects(_nodes[fi])) pairs.Add((d, _nodes[fi]));
                }
            }
            pairs.Sort((p, q) => p.a.Id != q.a.Id ? p.a.Id.CompareTo(q.a.Id) : p.b.Id.CompareTo(q.b.Id));
            var page = pairs.Take(first).Select(p => new OverlapPair(p.a, p.b)).ToList();
            return Task.FromResult(new OverlapPage(pairs.Count, page));
        }
        finally { _lock.ExitReadLock(); }
    }
}
