using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using Microsoft.Data.Sqlite;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Graph
{
    /// <summary>What one graph request produced.</summary>
    public sealed class GraphAnswer
    {
        public GraphAnswer(string json, bool ok, string? note = null)
        {
            Json = json;
            Ok = ok;
            Note = note;
        }

        /// <summary>The tool's answer, or {"error":{"code":...,"message":...}}.</summary>
        public string Json { get; }

        public bool Ok { get; }

        /// <summary>Why the graph behind the answer may lag the model; null when nothing suggests that.</summary>
        public string? Note { get; }
    }

    /// <summary>
    /// The model graph of one Revit session: brings the session's graph file up to date with what the extraction wrote, then runs a
    /// tool on it. Reads files only and never contacts Revit, so it answers while Revit is busy.
    /// </summary>
    public sealed class GraphService
    {
        public const string FileName = "model.db";
        public const string NotScanned = "not-scanned";

        private readonly string _root;
        private readonly DateTime? _sessionStartUtc;

        /// <param name="root">The session's graph directory, see <see cref="SessionRoot"/>. It need not exist.</param>
        /// <param name="sessionStartUtc">When the Revit session started; older files in the directory are from an earlier process with the same id.</param>
        public GraphService(string root, DateTime? sessionStartUtc)
        {
            _root = root ?? throw new ArgumentNullException(nameof(root));
            _sessionStartUtc = sessionStartUtc;
        }

        /// <summary>Mirror of BatchWriter.ForProcess, which writes there.</summary>
        public static string SessionRoot(string localAppData, int pid)
        {
            return Path.Combine(AllSessionsRoot(localAppData), pid.ToString(CultureInfo.InvariantCulture));
        }

        private static string AllSessionsRoot(string localAppData) => Path.Combine(localAppData, "RvtDevHarness", "graph");

        /// <summary>
        /// Deletes the graph directories of Revit processes that have ended: they hold model data nobody can ask for any more.
        /// What cannot be deleted now is left for the next time.
        /// </summary>
        public static void DeleteEndedSessions(string localAppData, Func<IReadOnlyList<int>> runningPids)
        {
            try
            {
                var root = AllSessionsRoot(localAppData);
                if (!Directory.Exists(root)) return;
                var directories = new DirectoryInfo(root).GetDirectories();

                // Read after the listing, so a Revit that started in between is not taken for an ended one.
                var running = new HashSet<int>(runningPids());
                foreach (var directory in directories)
                {
                    if (!int.TryParse(directory.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || running.Contains(pid)) continue;
                    if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    try
                    {
                        directory.Delete(recursive: true);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
            }
        }

        public GraphAnswer Call(string tool, string? argsJson, CancellationToken ct = default)
        {
            return WithStore(store =>
            {
                var json = new GraphToolbox(store).Call(tool, argsJson, ct);
                return new GraphAnswer(json, !json.StartsWith("{\"error\":", StringComparison.Ordinal));
            }, ct);
        }

        /// <summary>Only brings the file up to date, so that the first question after a scan does not have to wait for it.</summary>
        public GraphAnswer CatchUp(CancellationToken ct = default)
        {
            return WithStore(_ => new GraphAnswer("{}", true), ct);
        }

        private GraphAnswer WithStore(Func<SqliteGraphStore, GraphAnswer> body, CancellationToken ct)
        {
            // Nothing is created for a session that was never scanned.
            if (!Directory.Exists(_root)) return Refuse(NotScanned, "this Revit session has not been scanned");
            try
            {
                using (var store = OpenStore())
                {
                    var loader = new GraphLoader(_root, store, _sessionStartUtc);
                    CatchUpResult result;
                    do
                    {
                        result = loader.CatchUpAsync(ct).GetAwaiter().GetResult();
                    }
                    while (result.MoreDeltasPending);

                    if (result.Generation < 0)
                    {
                        return result.Error is null
                            ? Refuse(NotScanned, "this Revit session has not been scanned")
                            : Refuse("bad-scan", "the scan cannot be loaded, scan again: " + result.Error);
                    }

                    var note = result.Error != null
                        ? "The latest changes could not be loaded, scan again: " + result.Error
                        : result.StaleDocuments.Count > 0 ? "A scanned document changed too much to follow; scan again." : null;
                    var answer = body(store);
                    return new GraphAnswer(answer.Json, answer.Ok, note);
                }
            }
            catch (Exception ex) when (ex is SqliteException || ex is GraphStoreException || ex is IOException || ex is UnauthorizedAccessException)
            {
                return Refuse("graph-file", "the graph file cannot be used: " + ex.Message);
            }
            catch (OperationCanceledException)
            {
                return Refuse("too-much-work", "the request took too long and was stopped");
            }
        }

        // The file is only a copy of the scan, so one that cannot be read (damaged, or from another version) is made again.
        private SqliteGraphStore OpenStore()
        {
            var path = Path.Combine(_root, FileName);
            try
            {
                return new SqliteGraphStore(path);
            }
            catch (GraphStoreException ex) when (ex.Code == "bad-store")
            {
                foreach (var suffix in new[] { "", "-wal", "-shm" }) File.Delete(path + suffix);
                return new SqliteGraphStore(path);
            }
        }

        private static GraphAnswer Refuse(string code, string message)
        {
            return new GraphAnswer(JsonCodec.Serialize(new Dictionary<string, object?>
            {
                ["error"] = new Dictionary<string, object?> { ["code"] = code, ["message"] = message },
            }), false);
        }
    }
}
