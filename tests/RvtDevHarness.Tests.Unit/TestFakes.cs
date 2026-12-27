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

    /// <summary>A session directory listing under the test's control.</summary>
    internal sealed class FakeSessionSource : ISessionSource
    {
        private volatile IReadOnlyList<SessionEntry> _entries = new SessionEntry[0];

        public void Set(params SessionEntry[] entries) => _entries = entries;

        public IReadOnlyList<SessionEntry> List() => _entries;

        public static SessionEntry On(int pid, int mcpPort, string revitVersion = "2024", string? title = null, long started = 1) =>
            new SessionEntry(
                pid,
                new SessionStamp { Pid = pid, RevitVersion = revitVersion, McpPort = mcpPort, StartedUtcTicks = started },
                title);

        public static SessionEntry Off(int pid, string revitVersion = "2024", string? title = null) =>
            On(pid, 0, revitVersion, title);
    }

    /// <summary>Scripted <see cref="IRevitProcessInspector"/>; an unknown pid reads as "nothing known".</summary>
    internal sealed class FakeProcessInspector : IRevitProcessInspector
    {
        public Dictionary<int, RevitProcessInfo> Infos { get; } = new Dictionary<int, RevitProcessInfo>();

        public RevitProcessInfo Inspect(int pid) => Infos.TryGetValue(pid, out var info) ? info : RevitProcessInfo.Unknown;
    }

    /// <summary>Scripted <see cref="IProcessFinder"/>: only the names put in <see cref="PidsByName"/> exist.</summary>
    internal sealed class FakeProcessFinder : IProcessFinder
    {
        public Dictionary<string, List<int>> PidsByName { get; } =
            new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<int> GetPidsByName(string processName) =>
            PidsByName.TryGetValue(processName, out var pids) ? pids : new List<int>();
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
        public List<RvtDevHarness.Cli.Snippets.SnippetDiagnostic> Diagnostics { get; } = new List<RvtDevHarness.Cli.Snippets.SnippetDiagnostic>();

        public int Calls { get; private set; }
        public string? LastWrapperSource { get; private set; }
        public string? LastRevitVersion { get; private set; }

        public SnippetBuild Compile(string wrapperSource, string revitVersion, CliEnvironment env, out int exitCode)
        {
            Calls++;
            LastWrapperSource = wrapperSource;
            LastRevitVersion = revitVersion;
            exitCode = ExitCode;
            var build = new SnippetBuild
            {
                AssemblyPath = AssemblyPath,
                SidecarStamp = SidecarStamp,
                ScratchDir = @"C:\scratch",
            };
            build.Diagnostics.AddRange(Diagnostics);
            return build;
        }
    }

    /// <summary>
    /// Scriptable <see cref="IHarnessKernel"/>. Two jobs:
    /// <list type="bullet">
    /// <item>the loader unification tests need a real instance of the Protocol interface that a hot-loaded
    /// core can accept and call back into (they only use <see cref="Log"/>);</item>
    /// <item><c>CoreRouterTests</c>/<c>RunHandlerTests</c> drive the core Revit-free, so
    /// <see cref="Dispatch"/> runs the UI work SYNCHRONOUSLY with a stand-in "UIApplication" object and
    /// <see cref="InvokeHotLoaded"/> returns a canned <see cref="HotLoadOutcome"/>.</item>
    /// </list>
    /// Every call is recorded so a test can assert what the core asked the kernel for.
    /// </summary>
    internal sealed class FakeHarnessKernel : IHarnessKernel
    {
        public List<string> LogCalls { get; } = new List<string>();

        public string RevitVersion => "2025";
        public int ProcessId => 4242;
        public bool GateOpen => false;
        public bool SaveGuardActive => true;

        // --- Dispatch scripting -------------------------------------------------------------------

        /// <summary>Stand-in for the UIApplication handed to the work item. Deliberately a plain object:
        /// the contract says it crosses as <see cref="object"/> and the core must never cast it.</summary>
        public object UiApp { get; set; } = new object();

        /// <summary>When true, <see cref="Dispatch"/> invokes the transport's onQueued callback once.</summary>
        public bool InvokeOnQueued { get; set; }

        /// <summary>When set, <see cref="Dispatch"/> throws it instead of running the work.</summary>
        public Exception? DispatchThrows { get; set; }

        /// <summary>When set, <see cref="Dispatch"/> returns this without running the work at all.</summary>
        public PipeResponse? DispatchResponse { get; set; }

        public int DispatchCalls { get; private set; }
        public string? LastOpLabel { get; private set; }
        public string? LastRequestId { get; private set; }
        public long LastTimeoutMs { get; private set; }
        public int OnQueuedCalls { get; private set; }

        public PipeResponse Dispatch(string opLabel, string requestId, long timeoutMs, Func<object, PipeResponse> uiWork, Action? onQueued)
        {
            DispatchCalls++;
            LastOpLabel = opLabel;
            LastRequestId = requestId;
            LastTimeoutMs = timeoutMs;

            if (DispatchThrows != null)
            {
                throw DispatchThrows;
            }

            if (InvokeOnQueued && onQueued != null)
            {
                OnQueuedCalls++;
                onQueued();
            }

            if (DispatchResponse != null)
            {
                return DispatchResponse;
            }

            // The real dispatcher runs the work on the UI thread; running it inline is what makes the
            // core's shaping observable without Revit.
            return uiWork(UiApp);
        }

        // --- InvokeHotLoaded scripting ------------------------------------------------------------

        /// <summary>The outcome handed back to the core; default is a plain success.</summary>
        public HotLoadOutcome? HotLoadResult { get; set; } = new HotLoadOutcome { Success = true };

        /// <summary>When set, <see cref="InvokeHotLoaded"/> throws it.</summary>
        public Exception? InvokeThrows { get; set; }

        public int InvokeCalls { get; private set; }
        public string? LastAssemblyPath { get; private set; }
        public string? LastFullClassName { get; private set; }
        public object? LastUiApp { get; private set; }
        public Func<object?, string>? LastFormatReturned { get; private set; }
        public bool LastFormatReturnedWasNull { get; private set; }

        public HotLoadOutcome InvokeHotLoaded(string assemblyPath, string fullClassName, object uiApp, Func<object?, string>? formatReturned)
        {
            InvokeCalls++;
            LastAssemblyPath = assemblyPath;
            LastFullClassName = fullClassName;
            LastUiApp = uiApp;
            LastFormatReturned = formatReturned;
            LastFormatReturnedWasNull = formatReturned == null;

            if (InvokeThrows != null)
            {
                throw InvokeThrows;
            }

            return HotLoadResult!;
        }

        // --- Preview (contract v2) ----------------------------------------------------------------

        /// <summary>The outcome handed back to the core; default is a plain awaiting-human success.</summary>
        public PreviewOutcome? PreviewResult { get; set; } = new PreviewOutcome
        {
            Invocation = new HotLoadOutcome { Success = true, Ok = true },
            State = "awaiting-human",
        };

        /// <summary>When set, <see cref="InvokePreview"/> throws it.</summary>
        public Exception? PreviewThrows { get; set; }

        /// <summary>What <see cref="ClearPendingChange"/> reports: whether anything was pending.</summary>
        public bool ClearResult { get; set; } = true;

        public int PreviewCalls { get; private set; }
        public int ClearCalls { get; private set; }
        public string? LastPreviewLabel { get; private set; }
        public bool LastPreviewAppend { get; private set; }

        /// <summary>The capturer the core handed down; the kernel documents that it is never retained.</summary>
        public IPreviewCapturer? LastCapturer { get; private set; }

        public PreviewOutcome InvokePreview(string assemblyPath, string fullClassName, object uiApp, IPreviewCapturer capturer, string label, bool append)
        {
            PreviewCalls++;
            LastAssemblyPath = assemblyPath;
            LastFullClassName = fullClassName;
            LastUiApp = uiApp;
            LastCapturer = capturer;
            LastPreviewLabel = label;
            LastPreviewAppend = append;

            if (PreviewThrows != null)
            {
                throw PreviewThrows;
            }

            return PreviewResult!;
        }

        public bool ClearPendingChange(object uiApp)
        {
            ClearCalls++;
            LastUiApp = uiApp;
            return ClearResult;
        }

        public string FormatResult(object? value) => value?.ToString() ?? "null";

        public void Log(string level, string message, Exception? ex)
        {
            LogCalls.Add(level + ":" + message);
        }

        // --- Protocol v3 (contract v3) ------------------------------------------------------------

        /// <summary>Every sink handed to <see cref="SubscribeAppEvents"/>, in order.</summary>
        public List<IHarnessAppEventSink> Subscribed { get; } = new List<IHarnessAppEventSink>();

        /// <summary>Every registration <see cref="SubscribeAppEvents"/> returned, in order.</summary>
        public List<CountingRegistration> Registrations { get; } = new List<CountingRegistration>();

        /// <summary>When set, <see cref="SubscribeAppEvents"/> throws it (defence-in-depth tests).</summary>
        public Exception? SubscribeThrows { get; set; }

        public IDisposable SubscribeAppEvents(IHarnessAppEventSink sink)
        {
            if (SubscribeThrows != null)
            {
                throw SubscribeThrows;
            }

            Subscribed.Add(sink);
            var registration = new CountingRegistration();
            Registrations.Add(registration);
            return registration;
        }

        /// <summary>What <see cref="InvokePython"/> returns; default is the "no Python host" error JSON.</summary>
        public string InvokePythonResult { get; set; } = new ErrorResponse
        {
            Code = ErrorCodes.PyHostUnavailable,
            Message = "no Python host is registered",
        }.Encode();

        public string? LastPythonOp { get; private set; }
        public string? LastPythonRunId { get; private set; }

        public string InvokePython(string op, string requestJson, string? runId, long timeoutMs)
        {
            LastPythonOp = op;
            LastPythonRunId = runId;
            return InvokePythonResult;
        }

        public string? SetOverlayLayer(object uiApp, OverlayLayer layer) => throw new NotSupportedException("no overlays in this fake");

        public int ClearOverlayLayers(object uiApp, long viewId, string? name) => throw new NotSupportedException("no overlays in this fake");

        public IList<OverlayLayerInfo> DescribeOverlayLayers(object uiApp) => throw new NotSupportedException("no overlays in this fake");

        public PythonHostIdentity? PythonHost { get; set; }

        /// <summary>A registration that counts its Dispose calls.</summary>
        public sealed class CountingRegistration : IDisposable
        {
            public int DisposeCalls { get; private set; }

            public void Dispose()
            {
                DisposeCalls++;
            }
        }
    }
}
