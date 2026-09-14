using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using RvtDevHarness.Cli;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Mcp
{
    /// <summary>
    /// Where the stdio bridge should dial, or why it cannot. <see cref="McpPort"/> is only meaningful when
    /// <see cref="Found"/> is true, and is always a validated 1..65535 port.
    /// </summary>
    public sealed class SessionLocation
    {
        public bool Found { get; }
        public int Pid { get; }
        public int McpPort { get; }
        public string? Problem { get; }

        private SessionLocation(bool found, int pid, int mcpPort, string? problem)
        {
            Found = found;
            Pid = pid;
            McpPort = mcpPort;
            Problem = problem;
        }

        public static SessionLocation Active(int pid, int mcpPort) => new SessionLocation(true, pid, mcpPort, null);

        public static SessionLocation NotActive(string problem) => new SessionLocation(false, 0, 0, problem);
    }

    /// <summary>Finds the live Revit session whose ribbon-launched MCP server the bridge should talk to.</summary>
    public interface ISessionLocator
    {
        SessionLocation Locate(int? preferredPid);
    }

    /// <summary>
    /// Production <see cref="ISessionLocator"/>. A candidate must clear three independent checks: the pid
    /// belongs to a process the OS reports as Revit, a session stamp for that pid parses, and that stamp
    /// carries a plausible loopback port. The pid used downstream is the one the process lister reported -
    /// never the <c>pid</c> field inside the stamp file - so a tampered stamp cannot point the bridge at a
    /// process that is not Revit, and the port is range-checked before it is ever turned into a URI.
    /// </summary>
    public sealed class SessionLocator : ISessionLocator
    {
        private readonly IProcessLister _lister;
        private readonly Func<int, SessionStamp?> _loadStamp;
        private readonly Func<IEnumerable<int>> _listStampPids;

        public SessionLocator(IProcessLister lister, Func<int, SessionStamp?> loadStamp, Func<IEnumerable<int>> listStampPids)
        {
            _lister = lister ?? throw new ArgumentNullException(nameof(lister));
            _loadStamp = loadStamp ?? throw new ArgumentNullException(nameof(loadStamp));
            _listStampPids = listStampPids ?? throw new ArgumentNullException(nameof(listStampPids));
        }

        /// <summary>The message the bridge reports when nothing is listening.</summary>
        public const string NothingActive =
            "no active RvtDevHarness MCP server (Revit not running, or the ribbon 'MCP Server' button is OFF)";

        public SessionLocation Locate(int? preferredPid)
        {
            var candidates = Candidates();

            if (preferredPid.HasValue)
            {
                var match = candidates.FirstOrDefault(c => c.Pid == preferredPid.Value);
                if (match != null)
                {
                    return SessionLocation.Active(match.Pid, match.McpPort);
                }

                return SessionLocation.NotActive(
                    $"Revit pid {preferredPid.Value.ToString(CultureInfo.InvariantCulture)} has no active MCP server " +
                    $"({NothingActive})");
            }

            if (candidates.Count == 1)
            {
                return SessionLocation.Active(candidates[0].Pid, candidates[0].McpPort);
            }

            if (candidates.Count == 0)
            {
                return SessionLocation.NotActive(NothingActive);
            }

            var pids = string.Join(", ", candidates.Select(c => c.Pid.ToString(CultureInfo.InvariantCulture)));
            return SessionLocation.NotActive(
                $"several Revit sessions are running an MCP server ({pids}); relaunch this bridge with --pid <pid> to pick one");
        }

        private List<SessionLocation> Candidates()
        {
            var live = new HashSet<int>(_lister.GetRevitPids());
            var results = new List<SessionLocation>();
            var seen = new HashSet<int>();

            foreach (var pid in _listStampPids())
            {
                if (!live.Contains(pid) || !seen.Add(pid))
                {
                    continue;
                }

                SessionStamp? stamp;
                try
                {
                    stamp = _loadStamp(pid);
                }
                catch (IOException)
                {
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }

                if (stamp == null || !IsUsablePort(stamp.McpPort))
                {
                    continue;
                }

                results.Add(SessionLocation.Active(pid, stamp.McpPort));
            }

            results.Sort((a, b) => a.Pid.CompareTo(b.Pid));
            return results;
        }

        private static bool IsUsablePort(int port) => port >= 1 && port <= 65535;
    }

    /// <summary>
    /// Enumerates the pids that have a session stamp on disk. The pid comes from the file NAME (which the
    /// shim controls) and must parse as a positive integer; nothing inside the file is trusted here.
    /// </summary>
    public static class SessionStampFiles
    {
        public static IEnumerable<int> ListPids()
        {
            return ListPids(SessionStamp.SessionDir);
        }

        public static IEnumerable<int> ListPids(string sessionDir)
        {
            var pids = new List<int>();

            string[] files;
            try
            {
                if (!Directory.Exists(sessionDir))
                {
                    return pids;
                }
                files = Directory.GetFiles(sessionDir, "*.json");
            }
            catch (IOException)
            {
                return pids;
            }
            catch (UnauthorizedAccessException)
            {
                return pids;
            }

            foreach (var file in files)
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var pid) && pid > 0)
                {
                    pids.Add(pid);
                }
            }

            return pids;
        }
    }
}
