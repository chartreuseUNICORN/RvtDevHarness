using System.Diagnostics;
using System.Net.Sockets;
using Neo4j.Driver;

namespace Bakeoff2;

/// <summary>
/// The Neo4j Community server as a plain console JVM out of the work folder (no service, no installer). Started with the
/// exact command line `neo4j.bat console --verbose` prints (classpath, the conf file's server.jvm.additional options, main
/// class org.neo4j.server.Neo4jCommunity), so the harness owns the java PID and can kill it and read its working set.
/// Bolt only, on 127.0.0.1:7687 (conf: server.default_listen_address=127.0.0.1, server.http.enabled=false).
/// </summary>
public sealed class Neo4jServer : IDisposable
{
    public string Home { get; }
    public string JavaHome { get; }
    public const string Password = "bakeoff-local-pw";
    public const string Uri = "bolt://127.0.0.1:7687";
    Process? _p;
    StreamWriter? _log;

    public Neo4jServer(string work)
    {
        Home = Directory.GetDirectories(Path.Combine(work, "neo4j"), "neo4j-community-*").Single();
        JavaHome = Directory.GetDirectories(Path.Combine(work, "jdk"), "jdk-*").Single();
    }

    public int? Pid => _p is { HasExited: false } ? _p.Id : null;

    public long WorkingSet()
    {
        if (_p == null || _p.HasExited) return 0;
        _p.Refresh();
        return _p.WorkingSet64;
    }

    /// <summary>Starts the JVM and returns ms until Bolt accepts a TCP connection and the driver verifies connectivity.</summary>
    public double Start()
    {
        if (Pid != null) throw new InvalidOperationException("server already running");
        var sw = Stopwatch.StartNew();
        var conf = Path.Combine(Home, "conf");
        var psi = new ProcessStartInfo(Path.Combine(JavaHome, "bin", "java.exe"))
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Home,
        };
        psi.ArgumentList.Add("-cp");
        psi.ArgumentList.Add($"{Home}\\plugins\\*;{Home}\\conf\\*;{Home}\\lib\\*");
        foreach (var line in File.ReadLines(Path.Combine(conf, "neo4j.conf")))
            if (line.StartsWith("server.jvm.additional=")) psi.ArgumentList.Add(line["server.jvm.additional=".Length..].Trim());
        psi.ArgumentList.Add("-Dfile.encoding=UTF-8");
        psi.ArgumentList.Add("org.neo4j.server.Neo4jCommunity");
        psi.ArgumentList.Add($"--home-dir={Home}");
        psi.ArgumentList.Add($"--config-dir={conf}");
        psi.ArgumentList.Add("--console-mode");
        psi.Environment["JAVA_HOME"] = JavaHome;
        psi.Environment["NEO4J_HOME"] = Home;
        psi.Environment["NEO4J_CONF"] = conf;
        var log = _log = new StreamWriter(Path.Combine(Home, "logs", "bakeoff-console.log"), append: true) { AutoFlush = true };
        _p = Process.Start(psi)!;
        _p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (log) { try { log.WriteLine(e.Data); } catch (ObjectDisposedException) { } } };
        _p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (log) { try { log.WriteLine(e.Data); } catch (ObjectDisposedException) { } } };
        _p.BeginOutputReadLine(); _p.BeginErrorReadLine();
        var deadline = DateTime.UtcNow.AddMinutes(3);
        while (true)
        {
            if (_p.HasExited) throw new InvalidOperationException($"Neo4j exited during start-up with code {_p.ExitCode}; see logs/bakeoff-console.log");
            try
            {
                using var tcp = new TcpClient();
                tcp.Connect("127.0.0.1", 7687);
                using var d = GraphDatabase.Driver(Uri, AuthTokens.Basic("neo4j", Password));
                d.VerifyConnectivityAsync().GetAwaiter().GetResult();
                break;
            }
            catch when (DateTime.UtcNow < deadline) { Thread.Sleep(100); }
        }
        return sw.Elapsed.TotalMilliseconds;
    }

    public void Stop()
    {
        if (_p == null) return;
        if (!_p.HasExited) { _p.Kill(entireProcessTree: true); _p.WaitForExit(30000); }
        _p.Dispose(); _p = null;
        if (_log != null) lock (_log) { _log.Dispose(); _log = null; }
    }

    /// <summary>Removes the user database (store + transaction logs); the system database (and the password) stays.</summary>
    public void WipeUserDatabase()
    {
        if (Pid != null) throw new InvalidOperationException("stop the server first");
        foreach (var d in new[] { Path.Combine(Home, "data", "databases", "neo4j"), Path.Combine(Home, "data", "transactions", "neo4j") })
            if (Directory.Exists(d)) Directory.Delete(d, true);
    }

    public long UserDatabaseBytes() =>
        new[] { Path.Combine(Home, "data", "databases", "neo4j"), Path.Combine(Home, "data", "transactions", "neo4j") }
            .Where(Directory.Exists).Sum(d => new DirectoryInfo(d).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length));

    public void Dispose() => Stop();
}

/// <summary>
/// Backend 3: Neo4j Community over Bolt with the official .NET driver. Labels per node kind, relationship types per edge
/// kind, a uniqueness constraint on key per label (lookup by (doc, uid) is an index seek), one extra composite range
/// index on :Element(doc, cat). Bulk load is server-side LOAD CSV ... CALL { } IN TRANSACTIONS from the same batch files.
/// </summary>
public sealed class Neo4jStore : IGraphStore
{
    readonly Neo4jServer? _server;   // null in the cold child: it only connects
    readonly string _dataRoot;       // = the server's import directory
    IDriver? _driver;
    long _queries;
    static readonly QueryConfig Cfg = new(database: "neo4j");
    /// <summary>Reads only: server-side transaction timeout, equal to the GraphQL execution timeout. Hot Chocolate's timeout
    /// does not interrupt a backend call that is already running, so without this a runaway Cypher query blocks forever.</summary>
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(30);
    static readonly QueryConfig ReadCfg = new(database: "neo4j", transactionConfig: new TransactionConfig(timeout: ReadTimeout));
    public static string? LastError;

    public string Name => "neo4j";
    public string Version { get; private set; } = "Neo4j Community";
    public long Queries => Interlocked.Read(ref _queries);

    public Neo4jStore(Neo4jServer? server, string dataRoot) { _server = server; _dataRoot = dataRoot; }

    public void Connect()
    {
        _driver ??= GraphDatabase.Driver(new Uri(Neo4jServer.Uri), AuthTokens.Basic("neo4j", Neo4jServer.Password),
            o => o.WithMaxConnectionPoolSize(64));
        var r = _driver.ExecutableQuery("CALL dbms.components() YIELD name, versions, edition RETURN name, versions[0], edition")
            .WithConfig(Cfg).ExecuteAsync().GetAwaiter().GetResult();
        Version = $"{r.Result[0][0]} {r.Result[0][1]} {r.Result[0][2]}; Neo4j.Driver 6.5.1";
    }

    string FileUrl(string path) => "file:///" + Path.GetRelativePath(_dataRoot, path).Replace('\\', '/');
    static string Cols(string v) => string.Join(", ", NodeRec.Columns.Select(c => $"{v}.{c}"));
    const string Props = "key: r.key, id: toInteger(r.id), doc: r.doc, uid: r.uid, cat: r.cat, name: r.name, " +
        "minx: toFloat(r.minx), miny: toFloat(r.miny), minz: toFloat(r.minz), maxx: toFloat(r.maxx), maxy: toFloat(r.maxy), maxz: toFloat(r.maxz), " +
        "p1: toFloat(r.p1), p2: toFloat(r.p2), p3: toFloat(r.p3), p4: toFloat(r.p4), p5: toInteger(r.p5), p6: r.p6";

    async Task<IReadOnlyList<IRecord>> Read(string q, Dictionary<string, object>? p = null)
    {
        Interlocked.Increment(ref _queries);
        var eq = _driver!.ExecutableQuery(q).WithConfig(ReadCfg);
        if (p != null) eq = eq.WithParameters(p);
        try { return (await eq.ExecuteAsync()).Result; }
        catch (Exception x) { LastError = $"{x.GetType().Name}: {x.Message}"; throw; }
    }

    async Task AutoCommit(string q)
    {
        await using var s = _driver!.AsyncSession(o => o.WithDatabase("neo4j"));
        var c = await s.RunAsync(q);
        await c.ConsumeAsync();
    }

    /// <summary>Stop the server, delete the user database, start the server (start-up time is returned, not part of G1).</summary>
    public double PrepareEmpty()
    {
        _driver?.Dispose(); _driver = null;
        _server!.Stop();
        _server.WipeUserDatabase();
        var ms = _server.Start();
        Connect();
        return ms;
    }

    public void BulkLoad(BatchSet b) => BulkLoadAsync(b).GetAwaiter().GetResult();

    async Task BulkLoadAsync(BatchSet b)
    {
        foreach (var kind in b.NodeFiles.Keys.OrderBy(k => k))
            await AutoCommit($"CREATE CONSTRAINT {kind.ToLowerInvariant()}_key IF NOT EXISTS FOR (n:{kind}) REQUIRE n.key IS UNIQUE");
        await AutoCommit("CREATE INDEX element_doc_cat IF NOT EXISTS FOR (n:Element) ON (n.doc, n.cat)");
        await AutoCommit("CALL db.awaitIndexes(600)");
        foreach (var kind in b.NodeFiles.Keys.OrderBy(k => k))
            await AutoCommit($"LOAD CSV WITH HEADERS FROM '{FileUrl(b.NodePath(kind))}' AS r " +
                             $"CALL (r) {{ CREATE (:{kind} {{{Props}}}) }} IN TRANSACTIONS OF 50000 ROWS");
        foreach (var g in b.EdgeGroups)
            await AutoCommit($"LOAD CSV WITH HEADERS FROM '{FileUrl(b.EdgePath(g))}' AS r " +
                             $"CALL (r) {{ MATCH (a:{g.From} {{key: r.src}}) MATCH (t:{g.To} {{key: r.dst}}) CREATE (a)-[:{g.Rel}]->(t) }} IN TRANSACTIONS OF 50000 ROWS");
        await AutoCommit("CALL db.awaitIndexes(600)");
    }

    public (long nodes, long edges) Counts()
    {
        var n = (long)Read("MATCH (n) RETURN count(n)").GetAwaiter().GetResult()[0][0];
        var e = (long)Read("MATCH ()-[r]->() RETURN count(r)").GetAwaiter().GetResult()[0][0];
        return (n, e);
    }

    public long SizeOnDiskBytes() => _server?.UserDatabaseBytes() ?? 0;

    public long ApplyDelta(BatchSet b) => ApplyDeltaAsync(b).GetAwaiter().GetResult();

    async Task<long> ApplyDeltaAsync(BatchSet b)
    {
        Interlocked.Add(ref _queries, 2 + b.DeltaEdgeGroups.Count);
        await using var s = _driver!.AsyncSession(o => o.WithDatabase("neo4j"));
        var tx = await s.BeginTransactionAsync();
        try
        {
            var set = string.Join(", ", NodeRec.Columns.Skip(1).Select(c => $"n.{c} = {(c is "id" or "p5" ? $"toInteger(r.{c})" : c is "doc" or "uid" or "cat" or "name" or "p6" ? $"r.{c}" : $"toFloat(r.{c})")}"));
            await (await tx.RunAsync($"LOAD CSV WITH HEADERS FROM '{FileUrl(b.DeltaNodePath)}' AS r MERGE (n:Element {{key: r.key}}) SET {set}")).ConsumeAsync();
            await (await tx.RunAsync($"LOAD CSV WITH HEADERS FROM '{FileUrl(b.DeltaKeysPath)}' AS r MATCH (a:Element {{key: r.key}})-[e]->() DELETE e")).ConsumeAsync();
            long inserted = 0;
            foreach (var g in b.DeltaEdgeGroups)
            {
                var c = await tx.RunAsync($"LOAD CSV WITH HEADERS FROM '{FileUrl(b.DeltaEdgePath(g))}' AS r " +
                                          $"MATCH (a:{g.From} {{key: r.src}}) MATCH (t:{g.To} {{key: r.dst}}) CREATE (a)-[:{g.Rel}]->(t) RETURN count(*) AS c");
                var rows = await c.ToListAsync();
                inserted += (long)rows[0][0];
            }
            await tx.CommitAsync();
            return inserted;
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    public void Close() { _driver?.Dispose(); _driver = null; }
    public void Dispose() => Close();

    // ---------- reads

    public async Task<NodeRec?> FindAsync(string kind, string key)
    {
        var rows = await Read($"MATCH (n:{kind} {{key: $k}}) RETURN {Cols("n")}", new() { ["k"] = key });
        return rows.Count == 0 ? null : NodeRec.FromValues(kind, Values(rows[0]));
    }

    static object?[] Values(IRecord r)
    {
        var v = new object?[r.Keys.Count];
        for (int i = 0; i < v.Length; i++) v[i] = r[i];
        return v;
    }

    public async Task<IReadOnlyDictionary<string, Page>> NeighborsAsync(EdgeSpec s, IReadOnlyList<string> parentKeys)
    {
        var pat = s.Out ? $"(p:{s.ParentKind} {{key: k}})-[:{s.Rel}]->(n:{s.NbrKind})" : $"(p:{s.ParentKind} {{key: k}})<-[:{s.Rel}]-(n:{s.NbrKind})";
        var rows = await Read($"UNWIND $keys AS k MATCH {pat} RETURN k, {Cols("n")} ORDER BY k, n.id",
            new() { ["keys"] = parentKeys.ToList() });
        return LadybugStore.Group(rows.Select(Values).ToList(), s);
    }

    public async Task<Page> ConnectedElementsAsync(string elementKey, int maxDepth, int first)
    {
        var rows = await Read($@"MATCH (a:Element {{key: $k}})
                                MATCH ANY SHORTEST (a)-[:HAS_CONNECTOR|CONNECTED_TO]-{{1,{maxDepth * 3}}}(b:Element)
                                WITH DISTINCT b WHERE b.key <> $k
                                RETURN {Cols("b")} ORDER BY b.id", new() { ["k"] = elementKey });
        return new Page(rows.Count, rows.Take(first).Select(r => NodeRec.FromValues("Element", Values(r))).ToList());
    }

    public async Task<IReadOnlyList<RoomCategoryCount>> RoomCategoryCountsAsync(string levelKey)
    {
        var rows = await Read($@"MATCH (l:Level {{key: $k}})<-[:ON_LEVEL]-(n:Element)-[:IN_ROOM]->(r:Room)
                                WITH r, n.cat AS cat, count(*) AS c
                                RETURN {Cols("r")}, cat, c ORDER BY r.id, cat", new() { ["k"] = levelKey });
        return rows.Select(r => { var v = Values(r); return new RoomCategoryCount(NodeRec.FromValues("Room", v), (string)v[18]!, Convert.ToInt32(v[19])); }).ToList();
    }

    public async Task<OverlapPage> OverlapsAsync(string levelKey, string category, string otherDoc, string otherCategory, int first)
    {
        var pairs = await Read(@"MATCH (l:Level {key: $lk})<-[:ON_LEVEL]-(d:Element) WHERE d.cat = $cat
                                MATCH (f:Element) WHERE f.doc = $odoc AND f.cat = $ocat
                                  AND f.minx <= d.maxx AND f.maxx >= d.minx AND f.miny <= d.maxy AND f.maxy >= d.miny
                                  AND f.minz <= d.maxz AND f.maxz >= d.minz
                                RETURN d.id, d.key, f.id, f.key ORDER BY d.id, f.id",
            new() { ["lk"] = levelKey, ["cat"] = category, ["odoc"] = otherDoc, ["ocat"] = otherCategory });
        var page = pairs.Take(first).ToList();
        var keys = page.SelectMany(r => new[] { (string)r[1], (string)r[3] }).Distinct().ToList();
        var nodes = keys.Count == 0 ? new Dictionary<string, NodeRec>() :
            (await Read($"UNWIND $keys AS k MATCH (n:Element {{key: k}}) RETURN {Cols("n")}", new() { ["keys"] = keys }))
                .Select(r => NodeRec.FromValues("Element", Values(r))).ToDictionary(n => n.Key);
        return new OverlapPage(pairs.Count, page.Select(r => new OverlapPair(nodes[(string)r[1]], nodes[(string)r[3]])).ToList());
    }
}
