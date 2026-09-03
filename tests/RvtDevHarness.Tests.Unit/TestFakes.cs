using System;
using System.Collections.Generic;
using System.IO;
using RvtDevHarness.Cli;
using RvtDevHarness.Cli.Snippets;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>Scripted <see cref="IProcessRunner"/>: returns a configured exit code and optionally echoes a line.</summary>
    internal sealed class FakeProcessRunner : IProcessRunner
    {
        public int ExitCode { get; set; }
        public string? OutputLine { get; set; }
        public int Calls { get; private set; }
        public string? LastFileName { get; private set; }
        public string? LastArguments { get; private set; }
        public string? LastWorkingDirectory { get; private set; }

        public int Run(string fileName, string arguments, string? workingDirectory, TextWriter output)
        {
            Calls++;
            LastFileName = fileName;
            LastArguments = arguments;
            LastWorkingDirectory = workingDirectory;
            if (OutputLine != null)
            {
                output.WriteLine(OutputLine);
            }
            return ExitCode;
        }
    }

    // Shared CliEnvironment-seam fakes, used across RevitDiscoveryTests, StatusCommandTests,
    // ConfigCommandTests, and RunCommandTests.

    internal sealed class FakeProcessLister : IProcessLister
    {
        public List<int> Pids { get; } = new List<int>();
        public IReadOnlyList<int> GetRevitPids() => Pids;
    }

    internal sealed class FakePipeProber : IPipeProber
    {
        public HashSet<int> PidsWithPipe { get; } = new HashSet<int>();
        public bool ShimPipeExists(int pid) => PidsWithPipe.Contains(pid);
    }

    internal sealed class FakeFileHasher : IFileHasher
    {
        public Dictionary<string, string?> HashesByPath { get; } = new Dictionary<string, string?>();
        public string? Sha256OfFile(string path) => HashesByPath.TryGetValue(path, out var hash) ? hash : null;
    }

    internal sealed class FakeShimLocator : IShimLocator
    {
        public Dictionary<string, string?> PathsByVersion { get; } = new Dictionary<string, string?>();
        public string? DeployedShimDllPath(string revitVersion) => PathsByVersion.TryGetValue(revitVersion, out var path) ? path : null;
    }

    /// <summary>
    /// Scripted <see cref="IHttpTransport"/>: hands back canned ping/execute outcomes and records what the
    /// caller asked for, so <c>query</c>/<c>eval</c>/<c>status</c> can be driven without a real listener.
    /// </summary>
    internal sealed class FakeHttpTransport : IHttpTransport
    {
        public PingResultResponse? PingResult { get; set; }
        public string? PingProblem { get; set; }
        public PipeClientResult ExecuteResult { get; set; } = new PipeClientResult();

        public int PingCalls { get; private set; }
        public int ExecuteCalls { get; private set; }
        public int LastPort { get; private set; }
        public string? LastPath { get; private set; }
        public RunRequest? LastRequest { get; private set; }
        public TimeSpan LastTimeout { get; private set; }

        public PingResultResponse? Ping(int port, TimeSpan timeout, out string? problem)
        {
            PingCalls++;
            LastPort = port;
            LastTimeout = timeout;
            problem = PingResult == null ? PingProblem : null;
            return PingResult;
        }

        public PipeClientResult Execute(int port, string path, RunRequest request, TimeSpan timeout)
        {
            ExecuteCalls++;
            LastPort = port;
            LastPath = path;
            LastRequest = request;
            LastTimeout = timeout;
            return ExecuteResult;
        }
    }

    /// <summary>Scripted <see cref="ISnippetCompiler"/>: records the wrapper it was handed, returns a canned build.</summary>
    internal sealed class FakeSnippetCompiler : ISnippetCompiler
    {
        public int ExitCode { get; set; } = ExitCodes.Ok;
        public string AssemblyPath { get; set; } = @"C:\scratch\RvtSnippet.dll";
        public string? SidecarStamp { get; set; } = "stamp-1";

        public int Calls { get; private set; }
        public string? LastWrapperSource { get; private set; }
        public string? LastRevitVersion { get; private set; }

        public SnippetBuild Compile(string wrapperSource, string revitVersion, CliEnvironment env, out int exitCode)
        {
            Calls++;
            LastWrapperSource = wrapperSource;
            LastRevitVersion = revitVersion;
            exitCode = ExitCode;
            return new SnippetBuild
            {
                AssemblyPath = AssemblyPath,
                SidecarStamp = SidecarStamp,
                ScratchDir = @"C:\scratch",
            };
        }
    }
}
