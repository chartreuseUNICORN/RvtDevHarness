using System.Collections.Generic;
using System.IO;
using RvtDevHarness.Cli;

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
}
