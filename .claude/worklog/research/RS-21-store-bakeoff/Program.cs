using System.Diagnostics;
using System.Globalization;
using System.Text;
using Bakeoff;

// Usage:
//   dotnet run -c Release -- run [--smoke] [--stores ladybug,duckdb,sqlite] [--load-runs 3] [--regen]
//   dotnet run -c Release -- gen [--smoke]
//   bakeoff.exe cold <store> <dbRoot> <doc> <uid>      (child process used by M8)
//   bakeoff.exe pgq postdelta|fresh [--smoke]          (child process for the optional DuckPGQ attempt)
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

var work = AppContext.GetData("BakeoffWorkDir") as string ?? FindWorkDir();
var argList = args.ToList();
string verb = argList.Count > 0 && !argList[0].StartsWith("--") ? argList[0] : "run";
bool smoke = argList.Contains("--smoke");
string Opt(string name, string def) { int i = argList.IndexOf(name); return i >= 0 && i + 1 < argList.Count ? argList[i + 1] : def; }

if (verb == "cold") return Bench.Cold(argList[1], argList[2], argList[3], argList[4]);

var dataDir = Path.Combine(work, "data", smoke ? "smoke" : "full");
double scale = smoke ? 0.1 : 1.0;
const int Seed = 20261203;
DataMeta meta;
if (argList.Contains("--regen") || !File.Exists(Path.Combine(dataDir, "meta.json")) || verb == "gen")
{
    var sw = Stopwatch.StartNew();
    meta = DataGen.Generate(dataDir, scale, Seed);
    Console.WriteLine($"generated {meta.NodeCount:N0} nodes, {meta.EdgeCount:N0} edges in {sw.Elapsed.TotalSeconds:F1}s -> {dataDir}");
}
else meta = DataMeta.Load(dataDir);
meta.Dir = dataDir;
if (verb == "gen") return 0;
var stores = Opt("--stores", "ladybug,duckdb,sqlite").Split(',', StringSplitOptions.RemoveEmptyEntries);
int loadRuns = int.Parse(Opt("--load-runs", "3"));
var dbRoot = Path.Combine(work, "db", smoke ? "smoke" : "full");
var outCsv = Path.Combine(work, smoke ? "results-smoke.csv" : "results.csv");
var extDir = Path.Combine(work, "duckdb-ext");
if (verb == "pgq") return Bench.PgqChild(meta, dbRoot, extDir, argList[1]);
return new Bench(meta, dbRoot, Path.Combine(work, "scratch"), extDir, loadRuns) { ChildArgs = smoke ? new[] { "--smoke" } : Array.Empty<string>() }
    .Run(stores, outCsv);

static string FindWorkDir()
{
    var d = new DirectoryInfo(AppContext.BaseDirectory);
    while (d != null && !File.Exists(Path.Combine(d.FullName, "bakeoff.csproj"))) d = d.Parent;
    return d?.FullName ?? Directory.GetCurrentDirectory();
}

namespace Bakeoff
{
    public sealed record Result(string Store, string Version, string Measure, double MedianMs, double MaxMs, string Rows, string Notes);

    public sealed class Bench
    {
        readonly DataMeta _m;
        readonly string _dbRoot, _scratch, _extDir;
        readonly int _loadRuns;
        readonly List<Result> _results = new();

        public Bench(DataMeta m, string dbRoot, string scratch, string extDir, int loadRuns)
        {
            _m = m; _dbRoot = dbRoot; _scratch = scratch; _extDir = extDir; _loadRuns = loadRuns;
            Directory.CreateDirectory(dbRoot); Directory.CreateDirectory(scratch);
        }

        IStore Make(string name) => name switch
        {
            "ladybug" => new LadybugStore(_dbRoot),
            "duckdb" => new DuckStore(_dbRoot, _extDir),
            "sqlite" => new SqliteStore(_dbRoot),
            _ => throw new ArgumentException(name),
        };

        static (double median, double max, string rows) Time(Func<string> f, int warm = 1, int runs = 5)
        {
            for (int i = 0; i < warm; i++) f();
            var times = new List<double>();
            string? rows = null;
            for (int i = 0; i < runs; i++)
            {
                var sw = Stopwatch.StartNew();
                var r = f();
                sw.Stop();
                times.Add(sw.Elapsed.TotalMilliseconds);
                if (rows != null && rows != r) throw new InvalidOperationException($"row count changed between runs: {rows} vs {r}");
                rows = r;
            }
            times.Sort();
            return (times[times.Count / 2], times[^1], rows!);
        }

        void Add(IStore s, string measure, (double median, double max, string rows) t, string notes = "")
        {
            var r = new Result(s.Name, s.Version, measure, Math.Round(t.median, 2), Math.Round(t.max, 2), t.rows, notes);
            _results.Add(r);
            Console.WriteLine($"  {s.Name,-8} {measure,-4} median {r.MedianMs,10:F2} ms  max {r.MaxMs,10:F2} ms  rows {r.Rows,-14} {notes}");
        }

        void AddSkip(string store, string version, string measure, string why)
        {
            _results.Add(new Result(store, version, measure, double.NaN, double.NaN, "", why));
            Console.WriteLine($"  {store,-8} {measure,-4} NOT RUN: {why}");
        }

        static long DirSize(string dir) => Directory.Exists(dir) ? new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0;

        public int Run(string[] storeNames, string outCsv)
        {
            Console.WriteLine($"data: {_m.NodeCount:N0} nodes, {_m.EdgeCount:N0} edges ({_m.Dir})");
            Console.WriteLine($"params: M3 {_m.M3Doc}/{_m.M3Uid}  M4 {_m.M4Start}  M5 {_m.M5Equipment} (system of {_m.LargestSystemSize})  M6/M7 level {_m.M6Level}");
            foreach (var name in storeNames)
            {
                Console.WriteLine($"== {name}");
                IStore? s = null;
                string stage = "construct";
                try
                {
                    s = Make(name);
                    RunStore(s, ref stage);
                }
                catch (Exception ex)
                {
                    var msg = $"failed at {stage}: {ex.GetType().Name}: {ex.Message}".Replace('\n', ' ').Replace('\r', ' ');
                    Console.WriteLine("  ERROR " + msg);
                    foreach (var m in new[] { "M1", "M2", "M3", "M4", "M5", "M6", "M7", "M8", "M9" })
                        if (!_results.Any(r => r.Store == name && r.Measure == m))
                            AddSkip(name, s?.Version ?? "", m, msg);
                }
                finally { s?.Dispose(); }
            }

            if (storeNames.Contains("duckdb")) DuckPgq();

            WriteCsv(outCsv);
            return Assert(storeNames);
        }

        void RunStore(IStore s, ref string stage)
        {
            stage = "M1";
            var loadTimes = new List<double>();
            for (int i = 0; i < _loadRuns; i++)
            {
                var sw = Stopwatch.StartNew();
                s.CreateAndLoad(_m);
                sw.Stop();
                loadTimes.Add(sw.Elapsed.TotalMilliseconds);
                Console.WriteLine($"  {s.Name} load run {i + 1}: {sw.Elapsed.TotalMilliseconds:F0} ms");
            }
            var (n, e) = s.Counts();
            s.Close();
            long size = DirSize(s.DbDir);
            loadTimes.Sort();
            string extra = s is SqliteStore sq ? $"; R*Tree available={sq.HasRtree}" : "";
            Add(s, "M1", (loadTimes[loadTimes.Count / 2], loadTimes[^1], $"{n}/{e}"),
                $"size_on_disk={size} bytes ({size / 1048576.0:F1} MiB); {_loadRuns} runs no warm-up; rows=nodes/edges{extra}");
            if (n != _m.NodeCount || e != _m.EdgeCount)
                throw new InvalidOperationException($"loaded counts {n}/{e} != generated {_m.NodeCount}/{_m.EdgeCount}");

            s.OpenReadWrite();
            stage = "M3"; Add(s, "M3", Time(() => s.PointLookup(_m.M3Doc, _m.M3Uid).ToString()));
            stage = "M4"; Add(s, "M4", Time(() => s.ThreeHop(_m.M4Start).ToString()));
            stage = "M5"; Add(s, "M5", Time(() => s.SystemTrace(_m.M5Equipment).ToString()));
            stage = "M6"; Add(s, "M6", Time(() => { var (g, t) = s.PerRoomCategory(_m.M6Level); return $"{g}/{t}"; }), "rows=groups/elements");
            stage = "M7"; Add(s, "M7", Time(() => s.SpatialJoin(_m.M7Level).ToString()), s is SqliteStore ? "R*Tree join" : "plain range join, no spatial index");

            stage = "M2";
            Add(s, "M2", Time(() => s.ApplyDelta(_m).ToString()), $"{_m.DeltaNodes} nodes upserted, {_m.DeltaEdgesOld} edges deleted+{_m.DeltaEdgesNew} inserted per run; rows=edges inserted");
            var (n2, e2) = s.Counts();
            if (n2 != _m.NodeCount || e2 != _m.EdgeCount - _m.DeltaEdgesOld + _m.DeltaEdgesNew)
                throw new InvalidOperationException($"post-delta counts {n2}/{e2} unexpected");
            if (s.PointLookup(_m.M3Doc, _m.M3Uid) != 1) throw new InvalidOperationException("M3 after delta lost the row");
            s.Close();

            stage = "M8";
            var exe = Environment.ProcessPath!;
            Add(s, "M8", Time(() => RunChild(exe, s.Name)), "new process: open read-only + M3 + exit; wall clock incl. .NET startup");

            stage = "M9";
            s.OpenReadOnly();
            var ro = s.PointLookup(_m.M3Doc, _m.M3Uid);
            foreach (var f in Directory.GetFiles(_scratch)) File.Delete(f);
            var attempts = s.TryWrites(_scratch);
            s.Close();
            var written = Directory.GetFiles(_scratch).Select(Path.GetFileName).ToList();
            attempts.Add(("files-in-scratch-after", false, written.Count == 0 ? "none" : string.Join(" ", written)));
            var refused = attempts.First(a => a.attempt == "insert-node").refused;
            var note = string.Join(" | ", attempts.Select(a => a.attempt.StartsWith("files") ? $"{a.attempt}: {a.message}" : $"{a.attempt}: {(a.refused ? "REFUSED" : "ACCEPTED")}: {a.message}"));
            Add(s, "M9", (double.NaN, double.NaN, refused ? "refused" : "ACCEPTED"), $"read-only M3 rows={ro}; " + note.Replace('\n', ' ').Replace('\r', ' '));
        }

        string RunChild(string exe, string store)
        {
            var psi = new ProcessStartInfo(exe)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            };
            foreach (var a in new[] { "cold", store, _dbRoot, _m.M3Doc, _m.M3Uid }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEnd();
            var stderr = p.StandardError.ReadToEnd();
            p.WaitForExit();
            if (p.ExitCode != 0) throw new InvalidOperationException($"cold child exit {p.ExitCode}: {stderr} {stdout}");
            return stdout.Trim();
        }

        public static int Cold(string store, string dbRoot, string doc, string uid)
        {
            IStore s = store switch
            {
                "ladybug" => new LadybugStore(dbRoot),
                "duckdb" => new DuckStore(dbRoot, ""),
                "sqlite" => new SqliteStore(dbRoot),
                _ => throw new ArgumentException(store),
            };
            s.OpenReadOnly();
            Console.WriteLine(s.PointLookup(doc, uid));
            s.Dispose();
            return 0;
        }

        public string[] ChildArgs { get; init; } = Array.Empty<string>();
        /// <summary>Time cap per DuckPGQ child: the brief timeboxes DuckPGQ, and at full scale the fresh-load attempt
        /// had not finished its warm-up after ~29 minutes of CPU-bound work.</summary>
        public int PgqTimeoutMs { get; init; } = 10 * 60 * 1000;

        /// <summary>
        /// DuckPGQ runs in child processes: on the full-size, post-delta database it crashed the whole process with an
        /// access violation (0xC0000005) instead of throwing, so it is isolated from the main run.
        /// Attempt 1: the database as the DuckDB run left it (after the M2 upserts).
        /// Attempt 2: a freshly loaded database (dense rowids); this is what the timing row reports.
        /// </summary>
        void DuckPgq()
        {
            Console.WriteLine("== duckdb + duckpgq (optional, child processes)");
            var (code1, out1) = RunPgqChild("postdelta");
            var line1 = out1.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("RESULT|") || l.StartsWith("FAIL|"));
            string postDelta = line1 switch
            {
                null => $"after M2 delta: process died, exit code {code1} (0x{code1:X8}); stderr/stdout tail: {Tail(out1)}",
                _ when line1.StartsWith("FAIL|") => "after M2 delta: FAILED: " + line1[5..],
                _ => "after M2 delta: OK rows=" + line1.Split('|')[3],
            };
            Console.WriteLine("  duckpgq " + postDelta);
            var (code2, out2) = RunPgqChild("fresh");
            var line2 = out2.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("RESULT|") || l.StartsWith("FAIL|"));
            if (line2 != null && line2.StartsWith("RESULT|"))
            {
                var f = line2.Split('|');
                var row = new Result("duckdb+duckpgq", f[4], "M5", double.Parse(f[1], CultureInfo.InvariantCulture), double.Parse(f[2], CultureInfo.InvariantCulture), f[3],
                    "SQL/PGQ ANY SHORTEST {1,3000} over a materialised bidirectional trace-edge table (table build not timed); fresh load (pre-delta); " + postDelta);
                _results.Add(row);
                Console.WriteLine($"  duckpgq  M5   median {row.MedianMs,10:F2} ms  max {row.MaxMs,10:F2} ms  rows {row.Rows,-14} {row.Notes}");
            }
            else
            {
                var why = line2 != null ? line2[5..] : $"process died, exit code {code2} (0x{code2:X8}); {Tail(out2)}";
                _results.Add(new Result("duckdb+duckpgq", "", "M5", double.NaN, double.NaN, "", "not run: " + why + "; " + postDelta));
                Console.WriteLine("  duckpgq NOT RUN: " + why);
            }
        }

        static string Tail(string s) { s = s.Replace('\r', ' ').Replace('\n', ' ').Trim(); return s.Length > 300 ? s[^300..] : s; }

        (int code, string output) RunPgqChild(string mode)
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add("pgq"); psi.ArgumentList.Add(mode);
            foreach (var a in ChildArgs) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            var errTask = p.StandardError.ReadToEndAsync();
            var outTask = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(PgqTimeoutMs))
            {
                p.Kill(entireProcessTree: true);
                p.WaitForExit();
                return (p.ExitCode, $"FAIL|timed out: killed after {PgqTimeoutMs / 1000} s without finishing (fresh load + 1 warm-up + 5 runs requested)");
            }
            return (p.ExitCode, outTask.Result + "\n" + errTask.Result);
        }

        public static int PgqChild(DataMeta m, string dbRoot, string extDir, string mode)
        {
            using var d = new DuckStore(dbRoot, extDir);
            try
            {
                if (mode == "fresh") d.CreateAndLoad(m); else d.OpenReadWrite();
                var r = DuckPgqRunner.Run(d, m, mode == "fresh" ? Time : (f, w, n) => Time(f, 0, 1));
                Console.WriteLine($"RESULT|{r[0].MedianMs.ToString(CultureInfo.InvariantCulture)}|{r[0].MaxMs.ToString(CultureInfo.InvariantCulture)}|{r[0].Rows}|{d.Version}");
            }
            catch (Exception ex) { Console.WriteLine("FAIL|" + ex.Message.Replace('\n', ' ').Replace('\r', ' ')); }
            return 0;
        }

        void WriteCsv(string path)
        {
            var sb = new StringBuilder("store,version,measure,median_ms,max_ms,rows,notes\n");
            static string Q(string v) => v.Contains(',') || v.Contains('"') ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
            static string N(double v) => double.IsNaN(v) ? "" : v.ToString("0.##", CultureInfo.InvariantCulture);
            var work = Path.GetDirectoryName(_scratch)!;
            foreach (var r0 in _results)
            {
                var r = r0 with { Notes = r0.Notes.Replace(work, "<work>").Replace(work.Replace('\\', '/'), "<work>") };
                sb.Append($"{Q(r.Store)},{Q(r.Version)},{r.Measure},{N(r.MedianMs)},{N(r.MaxMs)},{Q(r.Rows)},{Q(r.Notes)}\n");
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            Console.WriteLine($"wrote {path}");
        }

        int Assert(string[] storeNames)
        {
            int failures = 0;
            foreach (var measure in new[] { "M1", "M2", "M3", "M4", "M5", "M6", "M7", "M8", "M9" })
            {
                var rows = _results.Where(r => r.Measure == measure && storeNames.Contains(r.Store)).ToList();
                var distinct = rows.Select(r => r.Rows).Distinct().ToList();
                var missing = rows.Count < storeNames.Length || rows.Any(r => r.Rows == "");
                if (distinct.Count == 1 && !missing)
                    Console.WriteLine($"ASSERT {measure}: rows match across {rows.Count} stores ({distinct[0]})");
                else
                {
                    failures++;
                    Console.WriteLine($"ASSERT FAILED {measure}: " + string.Join("; ", rows.Select(r => $"{r.Store}={(r.Rows == "" ? "<not run>" : r.Rows)}")));
                }
            }
            var pgq = _results.FirstOrDefault(r => r.Store == "duckdb+duckpgq" && r.Measure == "M5" && r.Rows != "");
            var m5 = _results.FirstOrDefault(r => r.Store == "duckdb" && r.Measure == "M5");
            if (pgq != null && m5 != null)
            {
                if (pgq.Rows == m5.Rows) Console.WriteLine($"ASSERT M5 duckpgq matches duckdb CTE ({pgq.Rows})");
                else { failures++; Console.WriteLine($"ASSERT FAILED M5 duckpgq={pgq.Rows} duckdb={m5.Rows}"); }
            }
            Console.WriteLine(failures == 0 ? "ALL CROSS-STORE ASSERTIONS PASSED" : $"{failures} ASSERTION(S) FAILED");
            return failures == 0 ? 0 : 1;
        }
    }
}
