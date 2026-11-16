using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using Autodesk.Revit.UI;
using NUnit.Framework;
using RvtDevHarness.Protocol;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Revit
{
    /// <summary>
    /// Dogfoods the harness loader/invoker machinery INSIDE a live Revit session via
    /// ricaun.RevitTest: each test hot-loads the freshly-built sample impl DLL through
    /// <see cref="ImplLoader"/> (the LoaderNet48 path on Revit 2024) and drives it through
    /// <see cref="CommandInvoker"/> against the injected <see cref="UIApplication"/> — the same
    /// code path the shim uses, but exercised from a real Revit AppDomain rather than Revit-free.
    ///
    /// The final test proves the harness shim's named pipe and the ricaun listener coexist in one
    /// Revit process. No test requires an open document, and none shows a dialog.
    /// </summary>
    public class DogfoodTests
    {
        private UIApplication _uiapp = null!;

        // Context injection: the adapter injects the live Revit context into a [OneTimeSetUp]
        // parameter. The signature must match EXACTLY (a mismatch yields "no suitable constructor"
        // / a null context). Mirrors FamilyDiff's SmokeTests.Setup(UIApplication).
        [OneTimeSetUp]
        public void Setup(UIApplication uiapp) => _uiapp = uiapp;

        // The hot-load tests below call CommandInvoker.Invoke DIRECTLY on unmarked sample commands, and
        // CommandInvoker is where the transaction gate (design §2) is enforced — so with the gate at its
        // closed default every one of them would come back error{gate-closed}. Opening it here is NOT a
        // weakening of the live control:
        //   * This project link-compiles TransactionGate.cs rather than referencing the shim assembly, so
        //     RvtDevHarness.Shim.TransactionGate here is a DISTINCT type from the one inside the loaded
        //     shim. Its static state is this test assembly's own; the running shim's gate is untouched and
        //     stays closed, so nothing arriving over the pipe or HTTP gains anything from this.
        //   * The gate exists to stop an LLM opening it for itself over a transport. This run is started
        //     by a human at a console, and the state is restored in TearDown either way.
        // The gate's real enforcement (closed by default, type-based, fail-closed) is asserted Revit-free
        // in tests\RvtDevHarness.Tests.Unit\TransactionGateTests.cs — never relax it there.
        [SetUp]
        public void OpenGateForDirectInvokes() => TransactionGate.Open();

        [TearDown]
        public void CloseGateAfterDirectInvokes() => TransactionGate.Close();

        [Test]
        public void HotLoad_HelloCommand_ExecutesFreshBuild()
        {
            var dll = RequireSampleDll();

            using var impl = ImplLoader.Load(dll, null);
            var outcome = CommandInvoker.Invoke(
                impl.LoadedAssembly, "RvtDevHarness.SampleAddin.HelloCommand", _uiapp, suppliedCommandData: null);

            Assert.That(outcome.Success, Is.True, "Invoke failed: " + outcome.ErrorCode + " / " + outcome.Message);
            Assert.That(outcome.RevitResultName, Is.EqualTo("Succeeded"));
            Assert.That(outcome.Message, Does.Contain("Hello from SampleAddin"));
        }

        [Test]
        public void HotLoad_StaticState_FreshPerLoad()
        {
            var dll = RequireSampleDll();

            // Two independent Load/Invoke cycles. Each ImplLoader.Load takes a fresh temp copy and
            // LoadFile-loads a NEW assembly identity, so StaticStateCommand's static counter must
            // read 1 BOTH times (net48 never unloads, but distinct copies never share statics).
            for (var cycle = 1; cycle <= 2; cycle++)
            {
                using var impl = ImplLoader.Load(dll, null);
                var outcome = CommandInvoker.Invoke(
                    impl.LoadedAssembly, "RvtDevHarness.SampleAddin.StaticStateCommand", _uiapp, suppliedCommandData: null);

                Assert.That(outcome.Success, Is.True, "cycle " + cycle + " failed: " + outcome.Message);
                Assert.That(outcome.Message, Is.EqualTo("counter=1"), "cycle " + cycle + " did not get a fresh static state");
            }
        }

        [Test]
        public void HotLoad_ThrowCommand_SurfacesException()
        {
            var dll = RequireSampleDll();

            using var impl = ImplLoader.Load(dll, null);
            var outcome = CommandInvoker.Invoke(
                impl.LoadedAssembly, "RvtDevHarness.SampleAddin.ThrowCommand", _uiapp, suppliedCommandData: null);

            Assert.That(outcome.Success, Is.False, "ThrowCommand should surface as a failure outcome");
            Assert.That(outcome.ErrorCode, Is.EqualTo(ErrorCodes.Exception));
            Assert.That(outcome.Stack, Is.Not.Null.And.Contains("ThrowCommand"));
        }

        [Test]
        public void HotLoad_Canary_StampMatchesSidecar()
        {
            var dll = RequireSampleDll();

            using var impl = ImplLoader.Load(dll, null);
            var outcome = CommandInvoker.Invoke(
                impl.LoadedAssembly, "RvtDevHarness.SampleAddin.HelloCommand", _uiapp, suppliedCommandData: null);

            var sidecar = BuildStamp.TryReadSidecar(dll);
            Assert.That(sidecar, Is.Not.Null.And.Not.Empty, "no .stamp.json sidecar next to the sample DLL");
            Assert.That(outcome.Stamp, Is.EqualTo(sidecar),
                "loaded-assembly stamp does not match the sidecar — stale (non-hot-reloaded) load");
            Assert.That(BuildStamp.IsMatch(sidecar, outcome.Stamp), Is.True);
        }

        [Test]
        public void ShimCoexistence_HarnessPipeExists()
        {
            // Proves the harness shim (loaded in THIS Revit) and the ricaun listener coexist: the
            // shim publishes a named pipe "rvtharness.<pid>" for this process.
            //
            // Existence ONLY — deliberately NEVER connect and send a run request from a test. This
            // test holds Revit's UI thread; the shim dispatches actual runs via an ExternalEvent that
            // can only fire when the UI thread is free, so a connect+run from here would deadlock.
            var pid = Process.GetCurrentProcess().Id;
            var expected = PipeNaming.ForPid(pid); // "rvtharness.<pid>"

            var pipeNames = Directory.GetFiles(@"\\.\pipe\")
                .Select(Path.GetFileName)
                .ToArray();

            Assert.That(pipeNames, Has.Some.EqualTo(expected),
                "Harness shim pipe '" + expected + "' not found — the RvtDevHarness shim is not loaded in " +
                "this Revit session (install it for this Revit version and restart Revit).");
        }

        [Test]
        public void ShimCoexistence_HttpPingReachable()
        {
            // Proves the shim's loopback HTTP transport (design §4) is up alongside the pipe and the
            // ricaun listener, and that the port it advertises in the session stamp is the one it
            // actually answers on.
            //
            // Unlike ShimCoexistence_HarnessPipeExists — existence-only because a dispatched run from
            // here would DEADLOCK (this test holds Revit's UI thread; the shim dispatches runs through
            // an ExternalEvent that can only fire once the UI thread is free) — a real round trip is
            // safe here: GET /ping never claims the work-item slot, never raises the ExternalEvent, and
            // is answered entirely on the listener's own thread-pool thread. Never send a
            // run/query/eval from an in-Revit test.
            var pid = Process.GetCurrentProcess().Id;
            var stamp = SessionStamp.TryLoad(pid);
            if (stamp == null)
                Assert.Ignore("No session stamp for pid " + pid + " - the RvtDevHarness shim is not loaded in this Revit session.");

            if (stamp!.HttpPort == 0)
                Assert.Ignore("shim has no HTTP port");

            // The token is read from the owner-only file the shim wrote for THIS pid, so no other session's token is touched.
            var tokenPath = SessionSecret.PathFor(SessionStamp.SessionDir, pid);
            Assert.That(File.Exists(tokenPath), Is.True,
                "the shim advertises an HTTP port but wrote no session token file at '" + tokenPath + "'");
            var token = File.ReadAllText(tokenPath, Encoding.ASCII);

            var url = "http://127.0.0.1:" + stamp.HttpPort + "/ping";
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "GET";
            request.Timeout = 5000;
            request.ReadWriteTimeout = 5000;
            // Never send a loopback probe through a configured system proxy.
            request.Proxy = null;
            request.Headers[SessionSecret.HeaderName] = token;

            string body;
            using (var response = (HttpWebResponse)request.GetResponse())
            {
                Assert.That((int)response.StatusCode, Is.EqualTo(200), "GET " + url + " did not answer 200");
                using (var responseStream = response.GetResponseStream())
                using (var reader = new StreamReader(responseStream, new UTF8Encoding(false)))
                {
                    body = reader.ReadToEnd();
                }
            }

            var parsed = PipeResponse.Parse(body) as PingResultResponse;
            Assert.That(parsed, Is.Not.Null, "GET /ping did not return a ping result. Body: " + body);
            Assert.That(parsed.Ok, Is.True, "GET /ping returned ok:false. Body: " + body);
            Assert.That(parsed.HttpPort, Is.EqualTo((long)stamp.HttpPort),
                "the port /ping reports does not match the session stamp's httpPort");
        }

        /// <summary>
        /// Absolute path to the freshly-built sample impl DLL under
        /// &lt;repoRoot&gt;\samples\RvtDevHarness.SampleAddin\bin\Debug R24\net48\, resolving repoRoot by
        /// walking up from the test assembly directory to the folder containing RvtDevHarness.sln.
        /// <see cref="Assert.Ignore(string)"/> with a build hint if the DLL is missing.
        /// </summary>
        private static string RequireSampleDll()
        {
            var repoRoot = FindRepoRoot();
            if (repoRoot == null)
                Assert.Ignore("Could not locate RvtDevHarness.sln by walking up from the test assembly directory.");

            var dll = Path.Combine(
                repoRoot!, "samples", "RvtDevHarness.SampleAddin", "bin", "Debug R24", "net48",
                "RvtDevHarness.SampleAddin.dll");

            if (!File.Exists(dll))
                Assert.Ignore("Sample impl not found at '" + dll +
                    "'. Build it first: dotnet build samples\\RvtDevHarness.SampleAddin\\RvtDevHarness.SampleAddin.csproj -c \"Debug R24\"");

            return dll;
        }

        /// <summary>
        /// Finds the repo root (the folder containing RvtDevHarness.sln). The ricaun console runs the
        /// test assembly from a SHADOW-COPY location outside the repo, so walking up from
        /// TestContext.TestDirectory fails in-Revit (live finding: all hot-load tests skipped). Primary
        /// strategy is therefore the compile-time source path of THIS file ([CallerFilePath] bakes the
        /// absolute path in at build time — valid because the test DLL is always built locally from this
        /// repo); the assembly-directory walk-up remains as a fallback for exotic layouts.
        /// </summary>
        private static string? FindRepoRoot([CallerFilePath] string sourceFilePath = "")
        {
            var fromSource = WalkUpToSln(Path.GetDirectoryName(sourceFilePath));
            if (fromSource != null)
                return fromSource;

            return WalkUpToSln(TestContext.CurrentContext.TestDirectory);
        }

        private static string? WalkUpToSln(string? startDir)
        {
            if (string.IsNullOrEmpty(startDir))
                return null;

            var dir = new DirectoryInfo(startDir);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "RvtDevHarness.sln")))
                    return dir.FullName;
                dir = dir.Parent;
            }
            return null;
        }
    }
}
