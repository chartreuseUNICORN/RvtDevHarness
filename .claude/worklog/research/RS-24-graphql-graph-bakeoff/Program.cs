using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bakeoff;
using Bakeoff2;
using HotChocolate.Execution;
using Path = System.IO.Path;
using ExecutionResultExtensions = HotChocolate.ExecutionResultExtensions;

// Usage (from the work folder):
//   dotnet run -c Release -- run [--smoke] [--backends inmemory,ladybug,neo4j] [--load-runs 3]
//   bakeoff2.exe bench <backend> <resultsFile> [--smoke] [--load-runs N]   (one child process per backend)
//   bakeoff2.exe cold <backend> [--smoke] [snapshot]                       (G8 child)
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

var work = FindWorkDir();
var a = args.ToList();
string verb = a.Count > 0 && !a[0].StartsWith("--") ? a[0] : "run";
bool smoke = a.Contains("--smoke");
string Opt(string name, string def) { int i = a.IndexOf(name); return i >= 0 && i + 1 < a.Count ? a[i + 1] : def; }

var dataDir = Path.Combine(work, "data", smoke ? "smoke" : "full");
DataMeta meta;
if (!File.Exists(Path.Combine(dataDir, "meta.json")))
{
    meta = DataGen.Generate(dataDir, smoke ? 0.1 : 1.0, 20261203);   // round 1's generator and seed
    Console.WriteLine($"generated {meta.NodeCount:N0} nodes, {meta.EdgeCount:N0} edges -> {dataDir}");
}
else meta = DataMeta.Load(dataDir);
meta.Dir = dataDir;
var batch = BatchSet.LoadOrCreate(meta, dataDir);
DocumentUids.Load(batch);
var ctx = new BenchContext(work, dataDir, batch, smoke);

return verb switch
{
    "bench" => await Bench.RunChild(ctx, a[1], a[2], int.Parse(Opt("--load-runs", "3"))),
    "cold" => await Bench.Cold(ctx, a[1], a.Contains("snapshot")),
    _ => Orchestrator.Run(ctx, Opt("--backends", "inmemory,ladybug,neo4j").Split(',', StringSplitOptions.RemoveEmptyEntries),
        int.Parse(Opt("--load-runs", "3"))),
};

static string FindWorkDir()
{
    var d = new DirectoryInfo(AppContext.BaseDirectory);
    while (d != null && !File.Exists(Path.Combine(d.FullName, "bakeoff2.csproj"))) d = d.Parent;
    return d?.FullName ?? Directory.GetCurrentDirectory();
}

namespace Bakeoff2
{
    public sealed record BenchContext(string Work, string DataDir, BatchSet Batch, bool Smoke)
    {
        public string DbRoot => Path.Combine(Work, "db", Smoke ? "smoke" : "full");
        public string SnapshotPath => Path.Combine(DbRoot, "inmemory-snapshot.bin");
        public string OpsDir => Path.Combine(AppContext.BaseDirectory, "ops");
        public string Op(string name) => File.ReadAllText(Path.Combine(OpsDir, name + ".graphql"));
        public string[] ChildFlags => Smoke ? new[] { "--smoke" } : Array.Empty<string>();
    }

    public sealed record Result(string Backend, string Version, string Measure, double MedianMs, double MaxMs, string Rows,
        string BackendQueries, string Notes, string JsonHash = "")
    {
        public static readonly JsonSerializerOptions Json = new() { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };
    }

    /// <summary>Result fingerprint: number of uid fields, sum of totalCount/count fields, hash of the sorted uid list.</summary>
    public sealed record Fingerprint(int Uids, long Totals, string UidHash, string JsonHash)
    {
        public string Rows => $"{Uids} uids/{Totals} #{UidHash}";

        public static Fingerprint Of(string json)
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("errors", out var errs))
                throw new InvalidOperationException("GraphQL errors: " + errs.GetRawText());
            var uids = new List<string>();
            long totals = 0;
            void Walk(JsonElement e)
            {
                switch (e.ValueKind)
                {
                    case JsonValueKind.Object:
                        foreach (var p in e.EnumerateObject())
                        {
                            if (p.Name == "uid" && p.Value.ValueKind == JsonValueKind.String) uids.Add(p.Value.GetString()!);
                            else if ((p.Name == "totalCount" || p.Name == "count") && p.Value.ValueKind == JsonValueKind.Number) totals += p.Value.GetInt64();
                            else Walk(p.Value);
                        }
                        break;
                    case JsonValueKind.Array:
                        foreach (var x in e.EnumerateArray()) Walk(x);
                        break;
                }
            }
            Walk(doc.RootElement);
            uids.Sort(StringComparer.Ordinal);
            return new Fingerprint(uids.Count, totals, Hash(string.Join("\n", uids)), Hash(json));
        }

        public static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..12].ToLowerInvariant();
    }

    public static class Bench
    {
        static IGraphStore Make(BenchContext c, string name, Neo4jServer? server) => name switch
        {
            "inmemory" => new MemStore(),
            "ladybug" => new LadybugStore(c.DbRoot),
            "neo4j" => new Neo4jStore(server, Path.Combine(c.Work, "data")),
            _ => throw new ArgumentException(name),
        };

        public static async Task<(string json, long queries)> Exec(IRequestExecutor ex, IGraphBackend b, string doc, Dictionary<string, object?> vars)
        {
            var q0 = b.Queries;
            var r = await ex.ExecuteAsync(doc, vars);
            var json = ExecutionResultExtensions.ToJson(r, false);
            if (r is IAsyncDisposable ad) await ad.DisposeAsync(); else if (r is IDisposable d) d.Dispose();
            return (json, b.Queries - q0);
        }

        /// <summary>Budget: when the warm-up alone takes longer than this, one timed run is taken instead of five (noted).</summary>
        const double SlowWarmupMs = 30_000;

        static async Task<(double median, double max, Fingerprint fp, long queries, string budget)> Time(Func<Task<(string json, long queries)>> f, int warm = 1, int runs = 5)
        {
            string budget = "";
            for (int i = 0; i < warm; i++)
            {
                var ws = Stopwatch.StartNew();
                Fingerprint.Of((await f()).json);
                if (ws.Elapsed.TotalMilliseconds > SlowWarmupMs)
                {
                    budget = $"warm-up took {ws.Elapsed.TotalMilliseconds:F0} ms > {SlowWarmupMs:F0} ms budget, so 1 timed run instead of {runs} (median = max)";
                    runs = 1;
                }
            }
            var times = new List<double>();
            Fingerprint? fp = null; long q = 0;
            for (int i = 0; i < runs; i++)
            {
                var sw = Stopwatch.StartNew();
                var (json, queries) = await f();
                sw.Stop();
                times.Add(sw.Elapsed.TotalMilliseconds);
                var f2 = Fingerprint.Of(json);
                if (fp != null && fp != f2) throw new InvalidOperationException($"result changed between runs: {fp} vs {f2}");
                fp = f2; q = queries;
            }
            times.Sort();
            return (times[times.Count / 2], times[^1], fp!, q, budget);
        }

        static (long ws, long heap) Mem()
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            var heap = GC.GetTotalMemory(true);
            using var p = Process.GetCurrentProcess();
            p.Refresh();
            return (p.WorkingSet64, heap);
        }
        static string MiB(long b) => (b / 1048576.0).ToString("F1", CultureInfo.InvariantCulture) + " MiB";

        public static async Task<int> RunChild(BenchContext c, string name, string resultsFile, int loadRuns)
        {
            var results = new List<Result>();
            void Add(Result r)
            {
                results.Add(r);
                File.AppendAllText(resultsFile, JsonSerializer.Serialize(r, Result.Json) + "\n");
                Console.WriteLine($"  {r.Backend,-8} {r.Measure,-26} median {r.MedianMs,10:F2} ms  max {r.MaxMs,10:F2} ms  rows {r.Rows,-30} q={r.BackendQueries,-4} {r.Notes}");
            }
            Neo4jServer? server = null;
            var b = c.Batch;
            var vars3 = new Dictionary<string, object?> { ["doc"] = b.G3Doc, ["uid"] = b.G3Uid };
            var varsLevel = new Dictionary<string, object?> { ["levelDoc"] = b.LevelDoc, ["levelUid"] = b.LevelUid };
            Directory.CreateDirectory(c.DbRoot);
            try
            {
                if (name == "neo4j")
                {
                    server = new Neo4jServer(c.Work);
                    File.WriteAllText(Path.Combine(c.DbRoot, "neo4j.pid"), "");
                }
                using var store = Make(c, name, server);
                var (ws0, heap0) = Mem();

                // ---- G1
                var loads = new List<double>(); var starts = new List<double>();
                for (int i = 0; i < loadRuns; i++)
                {
                    var startMs = store.PrepareEmpty();
                    if (server?.Pid is int pid) File.WriteAllText(Path.Combine(c.DbRoot, "neo4j.pid"), pid.ToString());
                    if (startMs > 0) starts.Add(startMs);
                    var sw = Stopwatch.StartNew();
                    store.BulkLoad(b);
                    sw.Stop();
                    loads.Add(sw.Elapsed.TotalMilliseconds);
                    Console.WriteLine($"  {name} load run {i + 1}: {sw.Elapsed.TotalMilliseconds:F0} ms{(startMs > 0 ? $" (server start before it: {startMs:F0} ms, not included)" : "")}");
                }
                var (n, e) = store.Counts();
                if (n != b.NodeCount || e != b.EdgeCount) throw new InvalidOperationException($"loaded counts {n}/{e} != batch {b.NodeCount}/{b.EdgeCount}");
                loads.Sort();
                var (ws1, heap1) = Mem();
                var size = store.SizeOnDiskBytes();
                Add(new Result(name, store.Version, "G1 bulk load", loads[loads.Count / 2], loads[^1], $"{n}/{e}", "",
                    $"{loadRuns} runs no warm-up; rows=nodes/edges; " +
                    (name == "inmemory" ? $"no disk; working-set growth {MiB(ws1 - ws0)}, managed heap growth {MiB(heap1 - heap0)}"
                                        : $"size on disk {size} bytes ({MiB(size)})") +
                    (starts.Count > 0 ? $"; server restarted+wiped before each run (start-up {string.Join("/", starts.Select(s => s.ToString("F0")))} ms, excluded)" : "") +
                    $"; batch split from round-1 CSVs took {b.SplitMs:F0} ms once (excluded)"));
                Add(new Result(name, store.Version, "G9 memory after load", double.NaN, double.NaN, "", "",
                    $"process working set {MiB(ws1)}, managed heap {MiB(heap1)}" + (server != null ? $"; Neo4j server JVM working set {MiB(server.WorkingSet())}" : "")));

                // ---- GraphQL executor
                var ex = await GraphSchema.BuildAsync(store, TimeSpan.FromSeconds(30));
                if (name == "inmemory") File.WriteAllText(Path.Combine(c.Work, "schema.graphql"), ex.Schema.ToString() + "\n");

                async Task<Fingerprint?> Op(string measure, string doc, Dictionary<string, object?> vars, string notes = "")
                {
                    var sw = Stopwatch.StartNew();
                    try
                    {
                        var t = await Time(() => Exec(ex, store, c.Op(doc), vars));
                        Add(new Result(name, store.Version, measure, t.median, t.max, t.fp.Rows, t.queries.ToString(), string.Join("; ", new[] { notes, t.budget }.Where(x => x != "")), t.fp.JsonHash));
                        return t.fp;
                    }
                    catch (InvalidOperationException x) when (x.Message.StartsWith("GraphQL errors"))
                    {
                        // an explicit row instead of aborting the backend: the measure did not complete
                        Add(new Result(name, store.Version, measure, double.NaN, double.NaN, "", "",
                            $"not completed: first attempt failed after {sw.Elapsed.TotalMilliseconds:F0} ms with {x.Message}" +
                            (Neo4jStore.LastError != null ? $"; backend error: {Neo4jStore.LastError}" : "")));
                        Neo4jStore.LastError = null;
                        return null;
                    }
                }
                var g3 = await Op("G3 point lookup", "G3", vars3);
                var g4 = await Op("G4 nested traversal", "G4", vars3);
                var eq = new Dictionary<string, object?> { ["doc"] = b.G5EquipDoc, ["uid"] = b.G5EquipUid };
                await Op("G5 trace maxDepth 3000", "G5", new(eq) { ["maxDepth"] = 3000 }, "rows: uids include the start element");
                await Op("G5 trace maxDepth 5", "G5", new(eq) { ["maxDepth"] = 5 }, "rows: uids include the start element");
                await Op("G6 roomCategoryCounts", "G6", varsLevel, "rows: uids = groups, totals = sum of counts");
                await Op("G7 overlaps", "G7", varsLevel, "rows: uids = 2 x page, totals = pair count");
                var (ws2, heap2) = Mem();
                Add(new Result(name, store.Version, "G9 memory after G3-G7", double.NaN, double.NaN, "", "",
                    $"process working set {MiB(ws2)}, managed heap {MiB(heap2)}" + (server != null ? $"; Neo4j server JVM working set {MiB(server.WorkingSet())}" : "")));

                // ---- G11 safety probes
                async Task Probe(string measure, string doc, Dictionary<string, object?> vars, IRequestExecutor? exec = null, IGraphBackend? backend = null)
                {
                    var sw = Stopwatch.StartNew();
                    var (json, q) = await Exec(exec ?? ex, backend ?? store, c.Op(doc), vars);
                    sw.Stop();
                    using var d = JsonDocument.Parse(json);
                    var refused = d.RootElement.TryGetProperty("errors", out var errs);
                    var text = refused ? string.Join(" | ", errs.EnumerateArray().Select(x => x.GetProperty("message").GetString() +
                        (x.TryGetProperty("extensions", out var ext) && ext.TryGetProperty("code", out var code) ? $" [{code.GetString()}]" : ""))) : json;
                    Add(new Result(name, store.Version, measure, sw.Elapsed.TotalMilliseconds, double.NaN, refused ? "refused" : "accepted", q.ToString(),
                        text.Length > 600 ? text[..600] + "..." : text));
                }
                await Probe("G11 mutation document", "G11-mutation", new());
                await Probe("G11 introspect mutationType", "G11-introspect-mutation", new());
                await Probe("G11 depth 15 > max 12", "G11-depth", vars3);
                await Probe("G11 cost over limit", "G11-cost", varsLevel);
                await Probe("G11 first: 100000", "G11-first", vars3);
                var slow = new SlowBackend(store, 1000);
                var exSlow = await GraphSchema.BuildAsync(slow, TimeSpan.FromMilliseconds(100));
                await Probe("G11 execution timeout", "G3", vars3, exSlow, slow);

                // ---- G2 delta (after the read measures: the delta changes names, types and boxes)
                var q0 = store.Queries;
                var dt = new List<double>(); long inserted = 0;
                for (int i = 0; i < 6; i++)
                {
                    var sw = Stopwatch.StartNew();
                    inserted = store.ApplyDelta(b);
                    sw.Stop();
                    if (i > 0) dt.Add(sw.Elapsed.TotalMilliseconds);
                }
                var dq = (store.Queries - q0) / 6;
                dt.Sort();
                var (n2, e2) = store.Counts();
                if (n2 != b.NodeCount || e2 != b.EdgeCount) throw new InvalidOperationException($"post-delta counts {n2}/{e2} unexpected");
                Add(new Result(name, store.Version, "G2 delta", dt[dt.Count / 2], dt[^1], inserted.ToString(), dq.ToString(),
                    $"{b.DeltaNodes} Elements upserted, all their outgoing edges deleted and {b.DeltaEdges} re-inserted per run, one transaction; internal write path (not GraphQL); 1 warm-up + 5; rows=edges inserted; counts after = {n2}/{e2}"));

                // ---- G10 concurrency
                var g4post = Fingerprint.Of((await Exec(ex, store, c.Op("G4"), vars3)).json);
                var stopAt = DateTime.UtcNow.AddSeconds(10);
                var readerTimes = new System.Collections.Concurrent.ConcurrentBag<double>();
                int errors = 0, inconsistent = 0; string? firstError = null;
                var readers = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
                {
                    while (DateTime.UtcNow < stopAt)
                    {
                        var sw = Stopwatch.StartNew();
                        try
                        {
                            var fp = Fingerprint.Of((await Exec(ex, store, c.Op("G4"), vars3)).json);
                            readerTimes.Add(sw.Elapsed.TotalMilliseconds);
                            if (fp != g4post) Interlocked.Increment(ref inconsistent);
                        }
                        catch (Exception x) { Interlocked.Increment(ref errors); firstError ??= x.Message; }
                    }
                })).ToArray();
                var writerTimes = new List<double>(); int writerErrors = 0; string? writerError = null;
                var writer = Task.Run(() =>
                {
                    while (DateTime.UtcNow < stopAt)
                    {
                        var sw = Stopwatch.StartNew();
                        try { store.ApplyDelta(b); writerTimes.Add(sw.Elapsed.TotalMilliseconds); }
                        catch (Exception x) { writerErrors++; writerError ??= x.Message; }
                    }
                });
                await Task.WhenAll(readers.Append(writer));
                var rt = readerTimes.OrderBy(x => x).ToList();
                writerTimes.Sort();
                Add(new Result(name, store.Version, "G10 concurrency", rt.Count > 0 ? rt[rt.Count / 2] : double.NaN, rt.Count > 0 ? rt[^1] : double.NaN,
                    $"{rt.Count} reads", "",
                    $"8 readers x G4 for 10 s while 1 writer loops G2: reader throughput {rt.Count / 10.0:F1} ops/s, reader errors {errors}" +
                    (firstError != null ? $" (first: {firstError})" : "") + $", reads differing from the steady-state G4 result {inconsistent}; " +
                    $"writer {writerTimes.Count} deltas, median {(writerTimes.Count > 0 ? writerTimes[writerTimes.Count / 2] : double.NaN):F1} ms, max {(writerTimes.Count > 0 ? writerTimes[^1] : double.NaN):F1} ms, writer errors {writerErrors}" +
                    (writerError != null ? $" (first: {writerError})" : "") + "; median/max = reader G4 latency"));

                if (store is MemStore mem)
                {
                    var sw = Stopwatch.StartNew();
                    mem.WriteSnapshot(c.SnapshotPath);
                    Console.WriteLine($"  wrote snapshot {new FileInfo(c.SnapshotPath).Length:N0} bytes in {sw.ElapsedMilliseconds} ms (post-delta state)");
                }
                store.Close();

                // ---- G8 cold start (new process)
                async Task Cold(string measure, string extra, string notes)
                {
                    var exe = Environment.ProcessPath!;
                    var t = await Time(() =>
                    {
                        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
                        foreach (var x in new[] { "cold", name }.Concat(c.ChildFlags).Concat(extra == "" ? Array.Empty<string>() : new[] { extra })) psi.ArgumentList.Add(x);
                        using var p = Process.Start(psi)!;
                        var so = p.StandardOutput.ReadToEndAsync(); var se = p.StandardError.ReadToEndAsync();
                        p.WaitForExit();
                        if (p.ExitCode != 0) throw new InvalidOperationException($"cold child exit {p.ExitCode}: {se.Result} {so.Result}");
                        var line = so.Result.Split('\n').Select(l => l.Trim()).Last(l => l.StartsWith("JSON|"));
                        return Task.FromResult((line[5..], 1L));
                    });
                    if (g3 == null || t.fp.Uids != g3.Uids || t.fp.UidHash != g3.UidHash) throw new InvalidOperationException($"cold G3 {t.fp} != G3 {g3}");
                    Add(new Result(name, store.Version, measure, t.median, t.max, t.fp.Rows, "", notes));
                }
                if (name == "inmemory")
                {
                    await Cold("G8 cold start (batch files)", "", "new process: load full graph from the batch files + build executor + G3 + exit; wall clock incl. .NET start-up");
                    await Cold("G8 cold start (snapshot)", "snapshot", $"new process: load the binary snapshot ({new FileInfo(c.SnapshotPath).Length} bytes, post-delta) + build executor + G3 + exit");
                }
                else if (name == "ladybug")
                    await Cold("G8 cold start", "", "new process: open the existing database + build executor + G3 + exit; wall clock incl. .NET start-up");
                else
                {
                    await Cold("G8 cold start", "", "new process with the server already running: driver connect + build executor + G3 + exit; wall clock incl. .NET start-up");
                    starts.Sort();
                    Add(new Result(name, store.Version, "G8 server start-up", starts[starts.Count / 2], starts[^1], "", "",
                        $"JVM launch to Bolt accepting + driver VerifyConnectivity; {starts.Count} starts (each before a G1 run, empty user database)"));
                }
                return 0;
            }
            catch (Exception x)
            {
                Console.WriteLine($"  ERROR {name}: {x.GetType().Name}: {x.Message}".Replace('\r', ' '));
                Console.WriteLine(x.StackTrace);
                return 2;
            }
            finally
            {
                server?.Stop();
            }
        }

        public static async Task<int> Cold(BenchContext c, string name, bool snapshot)
        {
            IGraphStore store;
            switch (name)
            {
                case "inmemory":
                    var m = new MemStore();
                    if (snapshot) m.LoadSnapshot(c.SnapshotPath); else m.BulkLoad(c.Batch);
                    store = m;
                    break;
                case "ladybug":
                    var l = new LadybugStore(c.DbRoot); l.Open(); store = l;
                    break;
                default:
                    var n = new Neo4jStore(null, Path.Combine(c.Work, "data")); n.Connect(); store = n;
                    break;
            }
            var ex = await GraphSchema.BuildAsync(store, TimeSpan.FromSeconds(30));
            var (json, _) = await Exec(ex, store, c.Op("G3"), new() { ["doc"] = c.Batch.G3Doc, ["uid"] = c.Batch.G3Uid });
            Console.WriteLine("JSON|" + json);
            store.Dispose();
            return 0;
        }
    }

    /// <summary>G11 timeout probe: delays every point lookup by a fixed time; everything else passes through.</summary>
    public sealed class SlowBackend : IGraphBackend
    {
        readonly IGraphBackend _i; readonly int _ms;
        public SlowBackend(IGraphBackend inner, int ms) { _i = inner; _ms = ms; }
        public string Name => _i.Name; public string Version => _i.Version; public long Queries => _i.Queries;
        public async Task<NodeRec?> FindAsync(string kind, string key) { await Task.Delay(_ms); return await _i.FindAsync(kind, key); }
        public Task<IReadOnlyDictionary<string, Page>> NeighborsAsync(EdgeSpec s, IReadOnlyList<string> k) => _i.NeighborsAsync(s, k);
        public Task<Page> ConnectedElementsAsync(string k, int d, int f) => _i.ConnectedElementsAsync(k, d, f);
        public Task<IReadOnlyList<RoomCategoryCount>> RoomCategoryCountsAsync(string k) => _i.RoomCategoryCountsAsync(k);
        public Task<OverlapPage> OverlapsAsync(string l, string c, string od, string oc, int f) => _i.OverlapsAsync(l, c, od, oc, f);
    }

    public static class Orchestrator
    {
        public static readonly string[] Measures =
        {
            "G1 bulk load", "G2 delta", "G3 point lookup", "G4 nested traversal", "G5 trace maxDepth 3000", "G5 trace maxDepth 5",
            "G6 roomCategoryCounts", "G7 overlaps", "G8 cold start", "G9 memory after load", "G9 memory after G3-G7", "G10 concurrency",
            "G11 mutation document", "G11 introspect mutationType", "G11 depth 15 > max 12", "G11 cost over limit", "G11 first: 100000", "G11 execution timeout",
        };

        public static int Run(BenchContext c, string[] backends, int loadRuns)
        {
            var b = c.Batch;
            Console.WriteLine($"data: {b.NodeCount:N0} nodes, {b.EdgeCount:N0} edges in {b.NodeFiles.Count} node files and {b.EdgeGroups.Count} edge files ({b.Dir})");
            Console.WriteLine($"params: G3/G4 {b.G3Doc}:{b.G3Uid}  G5 {b.G5EquipDoc}:{b.G5EquipUid}  G6/G7 level {b.LevelDoc}:{b.LevelUid}");
            var all = new List<Result>();
            Directory.CreateDirectory(c.DbRoot);
            foreach (var name in backends)
            {
                Console.WriteLine($"== {name}");
                var rf = Path.Combine(c.DbRoot, $"results-{name}.jsonl");
                if (File.Exists(rf)) File.Delete(rf);
                var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var x in new[] { "bench", name, rf, "--load-runs", loadRuns.ToString() }.Concat(c.ChildFlags)) psi.ArgumentList.Add(x);
                var tail = new Queue<string>();
                using (var p = Process.Start(psi)!)
                {
                    p.OutputDataReceived += (_, e) => { if (e.Data == null) return; Console.WriteLine(e.Data); lock (tail) { tail.Enqueue(e.Data); if (tail.Count > 5) tail.Dequeue(); } };
                    p.ErrorDataReceived += (_, e) => { if (e.Data != null) Console.WriteLine("  stderr: " + e.Data); };
                    p.BeginOutputReadLine(); p.BeginErrorReadLine();
                    p.WaitForExit();
                    var got = File.Exists(rf) ? File.ReadAllLines(rf).Select(l => JsonSerializer.Deserialize<Result>(l, Result.Json)!).ToList() : new();
                    all.AddRange(got);
                    if (p.ExitCode != 0)
                    {
                        var why = string.Join(" ", tail.Where(l => l.Contains("ERROR"))).Trim();
                        if (why == "") why = $"child exit code {p.ExitCode}";
                        foreach (var m in Measures)
                            if (!got.Any(r => r.Measure.StartsWith(m)))
                                all.Add(new Result(name, got.FirstOrDefault()?.Version ?? "", m, double.NaN, double.NaN, "", "", "not run: " + why));
                    }
                }
                KillLeftoverNeo4j(c);
            }
            WriteCsv(c, all, Path.Combine(c.Work, c.Smoke ? "results-smoke.csv" : "results.csv"));
            return Assert(all, backends);
        }

        static void KillLeftoverNeo4j(BenchContext c)
        {
            var pf = Path.Combine(c.DbRoot, "neo4j.pid");
            if (!File.Exists(pf) || !int.TryParse(File.ReadAllText(pf), out var pid)) return;
            try
            {
                using var p = Process.GetProcessById(pid);
                if (p.ProcessName.Equals("java", StringComparison.OrdinalIgnoreCase)) { p.Kill(true); Console.WriteLine($"killed leftover Neo4j java pid {pid}"); }
            }
            catch (ArgumentException) { /* not running */ }
        }

        static void WriteCsv(BenchContext c, List<Result> all, string path)
        {
            static string Q(string v) => v.Contains(',') || v.Contains('"') || v.Contains('\n') ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
            static string N(double v) => double.IsNaN(v) ? "" : v.ToString("0.##", CultureInfo.InvariantCulture);
            var sb = new StringBuilder("backend,version,measure,median_ms,max_ms,rows,backend_queries,notes\n");
            var work = c.Work.TrimEnd('\\');
            foreach (var r in all)
            {
                var notes = r.Notes.Replace(work, "<work>").Replace(work.Replace('\\', '/'), "<work>").Replace('\n', ' ').Replace('\r', ' ');
                if (r.JsonHash != "") notes = (notes == "" ? "" : notes + "; ") + "json#" + r.JsonHash;
                sb.Append($"{Q(r.Backend)},{Q(r.Version)},{Q(r.Measure)},{N(r.MedianMs)},{N(r.MaxMs)},{Q(r.Rows)},{Q(r.BackendQueries)},{Q(notes)}\n");
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            Console.WriteLine($"wrote {path}");
        }

        static int Assert(List<Result> all, string[] backends)
        {
            int failures = 0;
            var ran = backends.Where(bk => all.Any(r => r.Backend == bk && r.Measure == "G3 point lookup" && r.Rows != "")).ToList();
            foreach (var m in Measures.Where(m => !m.StartsWith("G9") && !m.StartsWith("G10")))
            {
                var rows = all.Where(r => r.Measure.StartsWith(m) && ran.Contains(r.Backend) && r.Rows != "").ToList();
                foreach (var g in rows.GroupBy(r => r.Measure))
                {
                    var distinct = g.Select(r => r.Rows).Distinct().ToList();
                    var json = g.Where(r => r.JsonHash != "").Select(r => r.JsonHash).Distinct().ToList();
                    var compared = g.Select(r => r.Backend).Distinct().Count();
                    if (distinct.Count == 1 && json.Count <= 1)
                        Console.WriteLine($"ASSERT {g.Key}: identical across {compared} backend(s) ({distinct[0]}{(json.Count == 1 ? $", json#{json[0]}" : "")})");
                    else
                    {
                        failures++;
                        Console.WriteLine($"ASSERT FAILED {g.Key}: " + string.Join("; ", g.Select(r => $"{r.Backend}={r.Rows} json#{r.JsonHash}")));
                    }
                }
                var missing = ran.Where(bk => !all.Any(r => r.Backend == bk && r.Measure.StartsWith(m))).ToList();
                foreach (var nc in all.Where(r => r.Measure.StartsWith(m) && r.Notes.StartsWith("not completed")))
                    Console.WriteLine($"NOT COMPLETED {nc.Measure} on {nc.Backend} (explicit row, excluded from the comparison)");
                if (missing.Count > 0 && m != "G8 cold start") { failures++; Console.WriteLine($"ASSERT FAILED {m}: no result from {string.Join(",", missing)}"); }
            }
            foreach (var bk in backends.Except(ran)) Console.WriteLine($"NOTE {bk} did not run; its rows say why");
            if (ran.Count == 0) { Console.WriteLine("ASSERT FAILED: no backend completed G3"); failures++; }
            Console.WriteLine(failures == 0 ? $"ALL CROSS-BACKEND ASSERTIONS PASSED ({string.Join(", ", ran)})" : $"{failures} ASSERTION(S) FAILED");
            return failures == 0 ? 0 : 1;
        }
    }
}
