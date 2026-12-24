using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli
{
    /// <summary>A discovered Revit process: its PID and its session stamp, if a usable one could be loaded.</summary>
    public sealed class DiscoveredSession
    {
        public int Pid { get; }
        public SessionStamp? Stamp { get; }

        public DiscoveredSession(int pid, SessionStamp? stamp)
        {
            Pid = pid;
            Stamp = stamp;
            Entry = new SessionEntry(pid, stamp);
        }

        public DiscoveredSession(SessionEntry entry)
        {
            Pid = entry.Pid;
            Stamp = entry.Stamp;
            Entry = entry;
        }

        /// <summary>The session directory's view of this session (id, window title).</summary>
        public SessionEntry Entry { get; }
    }

    /// <summary>The outcome of a <see cref="RevitDiscovery.Discover(int?, string?, string?)"/> call.</summary>
    public sealed class DiscoveryResult
    {
        public int ExitCode { get; }
        public DiscoveredSession? Session { get; }
        public IReadOnlyList<DiscoveredSession> Candidates { get; }
        public string Message { get; }

        public DiscoveryResult(int exitCode, DiscoveredSession? session, IReadOnlyList<DiscoveredSession> candidates, string message)
        {
            ExitCode = exitCode;
            Session = session;
            Candidates = candidates;
            Message = message;
        }
    }

    /// <summary>
    /// Discovers candidate Revit sessions (running process + live shim pipe), selects one per the
    /// caller's disambiguation args, and checks the selection for shim staleness. Pure given a
    /// <see cref="CliEnvironment"/> — no direct process/file/pipe access, so it is fully testable.
    /// </summary>
    public sealed class RevitDiscovery
    {
        private readonly CliEnvironment _env;

        public RevitDiscovery(CliEnvironment env)
        {
            _env = env;
        }

        public DiscoveryResult Discover(int? pidArg, string? revitVersionArg, string? sessionArg = null)
        {
            var revitPids = _env.ProcessLister.GetRevitPids();
            var revitPidSet = new HashSet<int>(revitPids);

            // Housekeeping: drop session stamps for PIDs that are no longer running Revit processes.
            // A stamp another process is rewriting right now cannot be read; that only postpones the cleanup.
            try
            {
                foreach (var stamp in SessionStamp.ListAll())
                {
                    if (!revitPidSet.Contains(stamp.Pid))
                    {
                        SessionStamp.Delete(stamp.Pid);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
            }

            if (revitPids.Count == 0)
            {
                return new DiscoveryResult(
                    ExitCodes.NoRevit,
                    null,
                    Array.Empty<DiscoveredSession>(),
                    "No running Revit process found. Start Revit and try again.");
            }

            var directory = SessionDirectory.For(_env);
            var candidates = new List<DiscoveredSession>();
            foreach (var pid in revitPids)
            {
                if (_env.PipeProber.ShimPipeExists(pid))
                {
                    var entry = directory.Find(pid);
                    if (entry != null)
                    {
                        candidates.Add(new DiscoveredSession(entry));
                    }
                }
            }

            if (candidates.Count == 0)
            {
                return new DiscoveryResult(
                    ExitCodes.NoShimPipe,
                    null,
                    candidates,
                    "Revit is running, but no shim pipe was found (shim not installed or not loaded). " +
                    "Run 'rvtharness install-shim' to install it.");
            }

            var selection = Select(candidates, pidArg, revitVersionArg, sessionArg);
            if (selection.Selected == null)
            {
                return new DiscoveryResult(ExitCodes.UsageOrConfig, null, candidates, selection.Error!);
            }

            var selected = selection.Selected;
            var stalenessMessage = CheckStaleness(selected, out var isStale);
            if (isStale)
            {
                return new DiscoveryResult(ExitCodes.ShimStale, selected, candidates, stalenessMessage);
            }

            return new DiscoveryResult(
                ExitCodes.Ok,
                selected,
                candidates,
                $"Selected session pid {selected.Pid}. {stalenessMessage}");
        }

        private static (DiscoveredSession? Selected, string? Error) Select(
            List<DiscoveredSession> candidates, int? pidArg, string? revitVersionArg, string? sessionArg)
        {
            if (sessionArg != null)
            {
                var match = candidates.FirstOrDefault(
                    c => c.Entry.Id != null && string.Equals(c.Entry.Id, sessionArg, StringComparison.OrdinalIgnoreCase));
                if (match == null)
                {
                    return (null, $"Session '{SessionId.Echo(sessionArg)}' is not running (it was closed or restarted). " +
                        $"Candidates: {DescribeCandidates(candidates)}.");
                }
                if (pidArg.HasValue && pidArg.Value != match.Pid)
                {
                    return (null, $"--session {match.Entry.Id} is pid {match.Pid}, but --pid {pidArg.Value} was also given. " +
                        "Pass only --session.");
                }
                if (!string.IsNullOrEmpty(revitVersionArg) && revitVersionArg != match.Entry.RevitVersion)
                {
                    return (null, $"--session {match.Entry.Id} is Revit {match.Entry.RevitVersion}, but --revit-version " +
                        $"{SessionId.Echo(revitVersionArg!)} was also given. Pass only --session.");
                }
                return (match, null);
            }

            if (pidArg.HasValue)
            {
                var match = candidates.FirstOrDefault(c => c.Pid == pidArg.Value);
                if (match == null)
                {
                    return (null, $"PID {pidArg.Value} is not a discovered rvtharness session. " +
                        $"Candidates: {DescribeCandidates(candidates)}.");
                }
                return (match, null);
            }

            if (!string.IsNullOrEmpty(revitVersionArg))
            {
                var matches = candidates.Where(c => c.Stamp != null && c.Stamp.RevitVersion == revitVersionArg).ToList();
                if (matches.Count == 1)
                {
                    return (matches[0], null);
                }
                if (matches.Count == 0)
                {
                    return (null, $"No candidate session matches Revit version '{revitVersionArg}'. " +
                        $"Candidates: {DescribeCandidates(candidates)}.");
                }
                return (null, $"Multiple candidate sessions match Revit version '{revitVersionArg}': " +
                    $"{DescribeCandidates(matches)}. Pass --session <id> (or --pid) to choose one.");
            }

            if (candidates.Count == 1)
            {
                return (candidates[0], null);
            }

            return (null, $"Multiple Revit sessions found: {DescribeCandidates(candidates)}. Pass --session <id> (or --pid) to select one.");
        }

        private string CheckStaleness(DiscoveredSession selected, out bool isStale)
        {
            isStale = false;
            var stamp = selected.Stamp;

            if (stamp == null)
            {
                return "No session stamp found for this session; staleness could not be checked.";
            }

            if (string.IsNullOrEmpty(stamp.RevitVersion))
            {
                return "Session stamp has no Revit version recorded; staleness could not be checked.";
            }

            var deployedPath = _env.ShimLocator.DeployedShimDllPath(stamp.RevitVersion);
            if (deployedPath == null)
            {
                return $"No deployed shim found for Revit {stamp.RevitVersion}; staleness could not be checked.";
            }

            var hash = _env.FileHasher.Sha256OfFile(deployedPath);
            if (hash == null)
            {
                return "Deployed shim hash could not be computed; staleness could not be checked.";
            }

            if (string.IsNullOrEmpty(stamp.ShimHash))
            {
                return "Session stamp has no shim hash recorded; staleness could not be checked.";
            }

            if (!string.Equals(hash, stamp.ShimHash, StringComparison.OrdinalIgnoreCase))
            {
                isStale = true;
                return "The shim was rebuilt/redeployed since this Revit session started — restart Revit.";
            }

            return "Shim hash matches the deployed shim; not stale.";
        }

        private static string DescribeCandidates(IReadOnlyList<DiscoveredSession> candidates)
        {
            return string.Join(", ", candidates.Select(c =>
                $"{c.Entry.Id ?? "(no id)"} (pid {c.Pid}, Revit {c.Entry.RevitVersion ?? "unknown"}" +
                $"{(c.Entry.WindowTitle != null ? ", \"" + c.Entry.WindowTitle + "\"" : string.Empty)})"));
        }
    }
}
