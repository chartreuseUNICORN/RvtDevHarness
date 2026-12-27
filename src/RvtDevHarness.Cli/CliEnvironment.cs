using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli
{
    /// <summary>Enumerates running Revit processes. Injectable so tests never touch the real process table.</summary>
    public interface IProcessLister
    {
        IReadOnlyList<int> GetRevitPids();
    }

    /// <summary>Production <see cref="IProcessLister"/>: enumerates real "Revit" processes by name.</summary>
    public sealed class ProcessLister : IProcessLister
    {
        public IReadOnlyList<int> GetRevitPids()
        {
            var processes = Process.GetProcessesByName("Revit");
            try
            {
                return processes.Select(p => p.Id).ToList();
            }
            finally
            {
                foreach (var p in processes)
                {
                    p.Dispose();
                }
            }
        }
    }

    /// <summary>
    /// Enumerates running processes by executable name — the general form of <see cref="IProcessLister"/>,
    /// which only knows about Revit. Injectable so tests never touch the real process table.
    /// </summary>
    public interface IProcessFinder
    {
        /// <summary>Pids of running processes named <paramref name="processName"/> (no <c>.exe</c> suffix).</summary>
        IReadOnlyList<int> GetPidsByName(string processName);
    }

    /// <summary>Production <see cref="IProcessFinder"/> over <see cref="Process.GetProcessesByName(string)"/>.</summary>
    public sealed class ProcessFinder : IProcessFinder
    {
        public IReadOnlyList<int> GetPidsByName(string processName)
        {
            var processes = Process.GetProcessesByName(processName);
            try
            {
                return processes.Select(p => p.Id).ToList();
            }
            finally
            {
                foreach (var p in processes)
                {
                    p.Dispose();
                }
            }
        }
    }

    /// <summary>Probes whether a given Revit process's shim pipe exists. Injectable for tests.</summary>
    public interface IPipeProber
    {
        bool ShimPipeExists(int pid);
    }

    /// <summary>Production <see cref="IPipeProber"/>: delegates to <see cref="PipeNaming.PipeExists(int)"/>.</summary>
    public sealed class PipeProber : IPipeProber
    {
        public bool ShimPipeExists(int pid) => PipeNaming.PipeExists(pid);
    }

    /// <summary>Computes a file's content hash for staleness comparisons. Injectable for tests.</summary>
    public interface IFileHasher
    {
        string? Sha256OfFile(string path);
    }

    /// <summary>Production <see cref="IFileHasher"/>: lowercase-hex SHA256, null if the file is missing.</summary>
    public sealed class FileHasher : IFileHasher
    {
        public string? Sha256OfFile(string path)
        {
            if (!File.Exists(path))
            {
                return null;
            }

            using var sha256 = SHA256.Create();
            using var stream = File.OpenRead(path);
            var hash = sha256.ComputeHash(stream);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
    }

    /// <summary>Runs an external process (e.g. <c>dotnet build</c>), streaming its output. Injectable for tests.</summary>
    public interface IProcessRunner
    {
        /// <summary>Runs <paramref name="fileName"/> with <paramref name="arguments"/>, writing merged stdout+stderr to <paramref name="output"/>. Returns the process exit code.</summary>
        int Run(string fileName, string arguments, string? workingDirectory, TextWriter output);
    }

    /// <summary>
    /// Production <see cref="IProcessRunner"/>: launches a real process and streams both output streams.
    /// Every child it spawns has <c>RVTHARNESS_TOKEN</c> removed from its environment (the scrub below
    /// runs on every start), so the session token this process may hold never reaches
    /// <c>dotnet build</c>/<c>dotnet test</c>, MSBuild tasks or test code.
    /// </summary>
    public sealed class ProcessRunner : IProcessRunner
    {
        /// <summary>
        /// Gives the child an empty stdin instead of this process's own. Set by a host whose stdin is a protocol channel
        /// (the MCP stdio bridge), where a child reading it would swallow requests.
        /// </summary>
        public bool DetachInput { get; set; }

        public int Run(string fileName, string arguments, string? workingDirectory, TextWriter output)
        {
            var psi = CreateStartInfo(fileName, arguments, workingDirectory);

            using var process = new Process { StartInfo = psi };
            process.OutputDataReceived += (_, e) => { if (e.Data != null) { lock (output) { output.WriteLine(e.Data); } } };
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) { lock (output) { output.WriteLine(e.Data); } } };

            psi.RedirectStandardInput = DetachInput;
            process.Start();
            if (DetachInput)
            {
                process.StandardInput.Close();
            }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            process.WaitForExit();
            return process.ExitCode;
        }

        /// <summary>
        /// Builds the start info <see cref="Run"/> launches: no shell (so the explicit environment block is the
        /// one the child gets), both output streams redirected, no window, and the session token variable
        /// scrubbed from the child environment. Spawns nothing, so a unit test can pin the scrub.
        /// </summary>
        internal static ProcessStartInfo CreateStartInfo(string fileName, string arguments, string? workingDirectory)
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            ScrubChildEnvironment(psi.Environment);
            return psi;
        }

        /// <summary>
        /// Removes every <see cref="SessionToken.EnvVarName"/> entry (any casing) from a child's
        /// environment block. This process keeps the variable - it is its own fallback token source and,
        /// under <c>serve</c>, the MCP bearer - but no process it spawns inherits it (WP-1.3c-i).
        /// </summary>
        internal static void ScrubChildEnvironment(IDictionary<string, string?> environment)
        {
            if (environment == null)
            {
                throw new ArgumentNullException(nameof(environment));
            }

            var doomed = new List<string>();
            foreach (var key in environment.Keys)
            {
                if (string.Equals(key, SessionToken.EnvVarName, StringComparison.OrdinalIgnoreCase))
                {
                    doomed.Add(key);
                }
            }

            foreach (var key in doomed)
            {
                environment.Remove(key);
            }
        }
    }

    /// <summary>Locates the deployed shim DLL for a given Revit version. Injectable for tests.</summary>
    public interface IShimLocator
    {
        string? DeployedShimDllPath(string revitVersion);
    }

    /// <summary>
    /// Production <see cref="IShimLocator"/>: looks under
    /// <c>%LOCALAPPDATA%\RvtDevHarness\shim\&lt;revitVersion&gt;\RvtDevHarness.Shim.dll</c>.
    /// </summary>
    public sealed class ShimLocator : IShimLocator
    {
        public string? DeployedShimDllPath(string revitVersion)
        {
            var path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RvtDevHarness",
                "shim",
                revitVersion,
                "RvtDevHarness.Shim.dll");

            return File.Exists(path) ? path : null;
        }
    }

    /// <summary>Aggregates the CLI's injectable seams plus I/O streams and working directory.</summary>
    public sealed class CliEnvironment
    {
        public IProcessLister ProcessLister { get; }
        public IPipeProber PipeProber { get; }
        public IFileHasher FileHasher { get; }
        public IShimLocator ShimLocator { get; }

        /// <summary>External-process runner for <c>build</c>/<c>reload-run</c>. Defaults to the real runner; tests override it.</summary>
        public IProcessRunner ProcessRunner { get; set; } = new ProcessRunner();

        /// <summary>Transport to the shim's loopback HTTP listener (<c>query</c>/<c>eval</c>, <c>status</c>'s
        /// gate/guard probe). Defaults to the real HTTP client; tests override it.</summary>
        public IHttpTransport HttpTransport { get; set; } = new HttpTransport();

        /// <summary>Process lookup by name (<c>install-mcp</c>'s "is the MCP server running?" check).
        /// Defaults to the real process table; tests override it.</summary>
        public IProcessFinder ProcessFinder { get; set; } = new ProcessFinder();

        /// <summary>Start time and window title of a Revit process, for the session directory. Defaults to the
        /// real process table; tests override it.</summary>
        public IRevitProcessInspector ProcessInspector { get; set; } = new RevitProcessInspector();

        public TextWriter Out { get; }
        public TextWriter Error { get; }
        public string WorkingDirectory { get; }

        /// <summary>%APPDATA% root (Revit Addins live under here). Injectable so tests never touch real folders.</summary>
        public string AppDataRoot { get; }

        /// <summary>%LOCALAPPDATA% root (shim deploy lives under here). Injectable so tests never touch real folders.</summary>
        public string LocalAppDataRoot { get; }

        public CliEnvironment(
            IProcessLister processLister,
            IPipeProber pipeProber,
            IFileHasher fileHasher,
            IShimLocator shimLocator,
            TextWriter @out,
            TextWriter error,
            string workingDirectory)
            : this(
                processLister,
                pipeProber,
                fileHasher,
                shimLocator,
                @out,
                error,
                workingDirectory,
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))
        {
        }

        public CliEnvironment(
            IProcessLister processLister,
            IPipeProber pipeProber,
            IFileHasher fileHasher,
            IShimLocator shimLocator,
            TextWriter @out,
            TextWriter error,
            string workingDirectory,
            string appDataRoot,
            string localAppDataRoot)
        {
            ProcessLister = processLister;
            PipeProber = pipeProber;
            FileHasher = fileHasher;
            ShimLocator = shimLocator;
            Out = @out;
            Error = error;
            WorkingDirectory = workingDirectory;
            AppDataRoot = appDataRoot;
            LocalAppDataRoot = localAppDataRoot;
        }

        /// <summary>Builds the production environment: real process table, pipes, file hashing, and console I/O.</summary>
        public static CliEnvironment CreateDefault()
        {
            return new CliEnvironment(
                new ProcessLister(),
                new PipeProber(),
                new FileHasher(),
                new ShimLocator(),
                Console.Out,
                Console.Error,
                Environment.CurrentDirectory);
        }
    }
}
