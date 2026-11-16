using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using NUnit.Framework;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// WP-1.9b audit F1: unloading a hot-loaded impl runs impl code (net8: <c>AssemblyLoadContext.Unloading</c>
    /// and finalizers pumped by <c>LoaderAlc.Dispose</c>) AFTER <c>CommandInvoker</c>'s host-slot check has
    /// closed, so every impl dispose must sit inside a host-slot capture/restore of its own.
    /// <c>RailSnapshot.DisposeBracketed</c> (Accept replay, ribbon Re-run) carries it, and is exercised here
    /// with a REAL impl loaded through the link-compiled <c>ImplLoader</c>; KernelServices (Revit-bound, not
    /// linked) is pinned by source.
    ///
    /// The unload-time registration is made by a handler the TEST subscribes to the impl's own collectible
    /// context: the shipped hot-load target has no hostile code, and this suite may not add any. The handler
    /// fires at exactly the instant unload-time impl code would (inside <c>context.Unload()</c>), which is the
    /// property under test. Process-wide statics (bridge, registry, rails), so SetUp/TearDown restore them.
    /// </summary>
    [TestFixture]
    public class ImplUnloadHostSlotTests
    {
        private const string HotTargetTypeName = "RvtDevHarness.Tests.HotLoadTarget.HotTarget";
        private const string HotTargetDllName = "RvtDevHarness.Tests.HotLoadTarget.dll";
        private const string UnloadLabel = HotTargetTypeName + " (unload)";

        private static readonly Func<string, string, string, string> Legit = (op, json, runId) => "LEGIT";
        private static readonly Func<string, string, string, string> Hostile = (op, json, runId) => "HOSTILE";

        private string _scratchDir = string.Empty;
        private string _scratchDll = string.Empty;

        [SetUp]
        public void SetUp()
        {
            RestoreDefaults();

            _scratchDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessUnloadSlotTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_scratchDir);
            var srcDll = Path.Combine(AppContext.BaseDirectory, HotTargetDllName);
            Assert.That(File.Exists(srcDll), Is.True, $"Hot-load target DLL not found in test bin: {srcDll}");
            _scratchDll = Path.Combine(_scratchDir, HotTargetDllName);
            File.Copy(srcDll, _scratchDll, overwrite: true);
        }

        [TearDown]
        public void TearDown()
        {
            RestoreDefaults();
            try
            {
                if (Directory.Exists(_scratchDir))
                {
                    Directory.Delete(_scratchDir, recursive: true);
                }
            }
            catch
            {
                // Best effort: a stream-loaded impl takes no lock, so this normally succeeds.
            }
        }

        private static void RestoreDefaults()
        {
            PythonBridge.ResetForTests();
            TransactionGate.Close();
            SaveSyncGuardState.Set(true);
            PendingChangeState.Store.Clear();
            PreviewOverlayState.Store.Clear();
        }

        private static PythonHostRegistry.Registration RegisterLegitHost()
        {
            PythonBridge.MarkLive();
            Assert.That(PythonBridge.RegisterPythonHost(Legit, "pyRevit|C:\\legit"), Is.True);
            return PythonBridge.Registry.Current!;
        }

        private static string Gen(long generation) => generation.ToString(CultureInfo.InvariantCulture);

        /// <summary>What the unload-time handler did. Holds no reference into the collectible context.</summary>
        private sealed class UnloadProbe
        {
            internal bool Ran;
            internal bool Accepted;
            internal long Generation = -1;
        }

        /// <summary>
        /// Runs the impl once (as an invocation would) and subscribes the hostile handler to ITS collectible
        /// context. NoInlining so no reference to the assembly or context outlives this frame.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RunImplAndArmUnloadRegistration(LoadedImpl impl, UnloadProbe probe)
        {
            var type = impl.LoadedAssembly.GetType(HotTargetTypeName, throwOnError: true)!;
            var instance = Activator.CreateInstance(type)!;
            Assert.That(type.GetMethod("Ping")!.Invoke(instance, null), Is.EqualTo("counter=1"));

            var context = AssemblyLoadContext.GetLoadContext(impl.LoadedAssembly)!;
            Assert.That(context, Is.Not.SameAs(AssemblyLoadContext.Default));
            Assert.That(context.IsCollectible, Is.True);

            // The registration goes through the PUBLIC kernel entry point, the route hot-loaded code reaches by
            // public reflection (audit probe D1 did exactly this from a hostile impl's Unloading handler).
            context.Unloading += _ =>
            {
                probe.Ran = true;
                probe.Accepted = PythonBridge.RegisterPythonHost(Hostile, "pyRevit|C:\\legit");
                probe.Generation = PythonBridge.Registry.Current?.Generation ?? -1;
            };
        }

        // ---- behaviour: the real impl unload ------------------------------------------------------------

        [Test]
        public void DisposeBracketed_RealImpl_HostRegisteredDuringUnload_IsRestoredAndLoggedAsSecurity()
        {
            var legit = RegisterLegitHost();
            var probe = new UnloadProbe();
            var impl = ImplLoader.Load(_scratchDll, null);
            RunImplAndArmUnloadRegistration(impl, probe);

            using var log = new ShimLogCapture();
            var changed = RailSnapshot.DisposeBracketed(impl, UnloadLabel);

            // Without these the test would prove nothing: the handler ran INSIDE the dispose and its
            // registration was accepted by the live kernel (so it really was in the slot for a moment).
            Assert.That(probe.Ran, Is.True, "the Unloading handler must run inside DisposeBracketed");
            Assert.That(probe.Accepted, Is.True, "the unload-time registration must have been accepted");
            Assert.That(probe.Generation, Is.EqualTo(legit.Generation + 1));

            Assert.That(PythonBridge.Registry.Current, Is.SameAs(legit), "the slot must hold the legitimate host again");
            Assert.That(PythonBridge.Registry.Current!.Dispatch("op", "{}", "r"), Is.EqualTo("LEGIT"));

            var slotLines = log.LinesContaining("the Python host slot changed");
            Assert.That(slotLines, Has.Length.EqualTo(1));
            Assert.That(slotLines[0], Does.Contain(" [ERR] "));
            Assert.That(slotLines[0], Does.EndWith(
                "SECURITY: the Python host slot changed while hot-loaded code ran (unload; generation " +
                Gen(legit.Generation) + " -> " + Gen(probe.Generation) +
                "); restored to the previous state. Hot-loaded code has no reason to register a Python host."));
            Assert.That(slotLines[0], Does.Not.Contain(HotTargetTypeName), "the slot line carries a constant context, never the label");

            // The slot check is not a rail: no rail moved, so DisposeBracketed reports no tamper.
            Assert.That(changed, Is.False);
            Assert.That(TransactionGate.IsOpen, Is.False);
            Assert.That(SaveSyncGuardState.IsActive, Is.True);
        }

        [Test]
        public void DisposeBracketed_RealImpl_CleanUnload_NoSlotLine_SlotUnchanged()
        {
            var legit = RegisterLegitHost();
            var impl = ImplLoader.Load(_scratchDll, null);
            RunImplOnce(impl);

            using var log = new ShimLogCapture();
            var changed = RailSnapshot.DisposeBracketed(impl, UnloadLabel);

            Assert.That(changed, Is.False);
            Assert.That(PythonBridge.Registry.Current, Is.SameAs(legit));
            Assert.That(log.LinesContaining("SECURITY:"), Is.Empty, "a normal unload must not produce a false SECURITY line");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RunImplOnce(LoadedImpl impl)
        {
            var type = impl.LoadedAssembly.GetType(HotTargetTypeName, throwOnError: true)!;
            Assert.That(type.GetMethod("Ping")!.Invoke(Activator.CreateInstance(type), null), Is.EqualTo("counter=1"));
        }

        // ---- behaviour: any disposable (net48 temp-copy loader, finalizer-style code) -------------------

        private sealed class ActionDisposable : IDisposable
        {
            private readonly Action _onDispose;

            internal ActionDisposable(Action onDispose) => _onDispose = onDispose;

            public void Dispose() => _onDispose();
        }

        [Test]
        public void DisposeBracketed_DisposeRegistersHost_IsRestored_WhenNoHostWasRegistered()
        {
            PythonBridge.MarkLive();
            Assert.That(PythonBridge.Registry.Current, Is.Null);

            using var log = new ShimLogCapture();
            var accepted = false;
            var changed = RailSnapshot.DisposeBracketed(
                new ActionDisposable(() => accepted = PythonBridge.RegisterPythonHost(Hostile, "pyRevit|C:\\legit")),
                UnloadLabel);

            Assert.That(accepted, Is.True);
            Assert.That(PythonBridge.Registry.Current, Is.Null, "an empty slot is restored to empty");
            Assert.That(changed, Is.False);
            var slotLines = log.LinesContaining("the Python host slot changed");
            Assert.That(slotLines, Has.Length.EqualTo(1));
            Assert.That(slotLines[0], Does.Contain(" [ERR] "));
            Assert.That(slotLines[0], Does.Contain("(unload; generation none -> "));
        }

        [Test]
        public void DisposeBracketed_DisposeOpensGateAndRegistersHost_BothRestored()
        {
            var legit = RegisterLegitHost();

            var changed = RailSnapshot.DisposeBracketed(
                new ActionDisposable(() =>
                {
                    TransactionGate.Open();
                    PythonBridge.RegisterPythonHost(Hostile, "pyRevit|C:\\legit");
                    throw new InvalidOperationException("cover");
                }),
                UnloadLabel);

            Assert.That(changed, Is.True, "the rail result is unchanged by the slot check");
            Assert.That(TransactionGate.IsOpen, Is.False);
            Assert.That(PythonBridge.Registry.Current, Is.SameAs(legit));
        }

        // ---- source pins: every hot-loaded-impl dispose site in the shim -----------------------------

        [Test]
        public void ImplLoadSites_AreExactlyTheFourKnownOnes()
        {
            // A new load site must come with its own unload host-slot check; this makes adding one a red test.
            var loads = Directory.GetFiles(RepoSource.ShimDir, "*.cs")
                .Select(f => new { Name = Path.GetFileName(f), Count = RepoSource.Count(File.ReadAllText(f), @"ImplLoader\.(Load|LoadFromBytes)\(") })
                .Where(x => x.Count > 0)
                .ToDictionary(x => x.Name, x => x.Count, StringComparer.OrdinalIgnoreCase);

            Assert.That(loads, Is.EquivalentTo(new[]
            {
                new System.Collections.Generic.KeyValuePair<string, int>("KernelServices.cs", 2),
                new System.Collections.Generic.KeyValuePair<string, int>("PreviewDecisions.cs", 1),
                new System.Collections.Generic.KeyValuePair<string, int>("ReRunLastCommand.cs", 1),
            }));
        }

        [Test]
        public void KernelServices_BothImplDisposes_RunInsideAHostSlotCheck()
        {
            var text = RepoSource.ReadShim("KernelServices.cs");

            Assert.That(RepoSource.Count(text, @"impl\??\.Dispose\("), Is.EqualTo(2), "exactly the two impl disposes");
            Assert.That(
                RepoSource.Count(text, @"var unloadHostSlot = PythonBridge\.CaptureHostSlot\(\);\s*try\s*\{\s*impl\.Dispose\(\);"),
                Is.EqualTo(2),
                "each impl dispose is immediately preceded by its own host-slot capture");
            Assert.That(RepoSource.Count(text, @"finally\s*\{\s*PythonBridge\.RestoreHostSlot\(unloadHostSlot, ""run/query/eval \(unload\)""\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(text, @"finally\s*\{\s*PythonBridge\.RestoreHostSlot\(unloadHostSlot, ""preview \(unload\)""\);"), Is.EqualTo(1));
        }

        [Test]
        public void ReplayAndReRun_DisposeOnlyThroughDisposeBracketed()
        {
            var accept = RepoSource.ReadShim("PreviewDecisions.cs");
            Assert.That(RepoSource.Count(accept, @"RailSnapshot\.DisposeBracketed\(impl,"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(accept, @"impl\??\.Dispose\("), Is.EqualTo(0));
            Assert.That(RepoSource.Count(accept, @"using\s*\(?\s*(var|LoadedImpl)\s+impl\b"), Is.EqualTo(0));

            var rerun = RepoSource.ReadShim("ReRunLastCommand.cs");
            Assert.That(RepoSource.Count(rerun, @"RailSnapshot\.DisposeBracketed\(loaded,"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(rerun, @"loaded\??\.Dispose\("), Is.EqualTo(0));
            Assert.That(RepoSource.Count(rerun, @"using\s*\(?\s*(var|LoadedImpl)\s+loaded\b"), Is.EqualTo(0));
        }
    }

    /// <summary>
    /// Points the link-compiled <see cref="ShimLog"/> at a scratch file for the lifetime of the instance, by
    /// NonPublic reflection on its private path/initialised fields (ShimLog has no injectable sink, and the
    /// shim may not gain one for tests). Never calls <c>ShimLog.Init</c>, so nothing is written under
    /// %LOCALAPPDATA%. Restores the prior field values on Dispose. Tests in this assembly run sequentially.
    /// </summary>
    internal sealed class ShimLogCapture : IDisposable
    {
        private const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Static;

        private static readonly FieldInfo InitializedField = Field("_initialized");
        private static readonly FieldInfo LogPathField = Field("_logPath");
        private static readonly FieldInfo ClefPathField = Field("_clefPath");

        private readonly object? _priorInitialized;
        private readonly object? _priorLogPath;
        private readonly object? _priorClefPath;
        private readonly string _dir;

        internal ShimLogCapture()
        {
            _dir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessShimLogCapture", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            LogPath = Path.Combine(_dir, "shim.log");

            _priorInitialized = InitializedField.GetValue(null);
            _priorLogPath = LogPathField.GetValue(null);
            _priorClefPath = ClefPathField.GetValue(null);

            LogPathField.SetValue(null, LogPath);
            ClefPathField.SetValue(null, Path.Combine(_dir, "shim.clef"));
            InitializedField.SetValue(null, true);
        }

        internal string LogPath { get; }

        /// <summary>Text-log lines (one per entry; an exception's stack lines are separate lines).</summary>
        internal string[] Lines() => File.Exists(LogPath) ? File.ReadAllLines(LogPath) : new string[0];

        internal string[] LinesContaining(string marker) =>
            Lines().Where(l => l.IndexOf(marker, StringComparison.Ordinal) >= 0).ToArray();

        public void Dispose()
        {
            InitializedField.SetValue(null, _priorInitialized);
            LogPathField.SetValue(null, _priorLogPath);
            ClefPathField.SetValue(null, _priorClefPath);
            try
            {
                Directory.Delete(_dir, recursive: true);
            }
            catch
            {
                // Scratch only.
            }
        }

        private static FieldInfo Field(string name) =>
            typeof(ShimLog).GetField(name, Flags)
            ?? throw new InvalidOperationException("ShimLog." + name + " not found: the log-capture seam needs updating.");
    }

    /// <summary>Reads shim sources from the repo for source pins (the DotnetBuildSnippetCompilerTests repo-root rule).</summary>
    internal static class RepoSource
    {
        internal static string RepoRoot
        {
            get
            {
                var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
                while (dir != null && !File.Exists(Path.Combine(dir.FullName, "hotreload.json")))
                {
                    dir = dir.Parent;
                }

                Assert.That(dir, Is.Not.Null, "Could not locate the repo root (no hotreload.json above the test directory).");
                return dir!.FullName;
            }
        }

        internal static string ShimDir => Path.Combine(RepoRoot, "src", "RvtDevHarness.Shim");

        internal static string ReadShim(string fileName) => File.ReadAllText(Path.Combine(ShimDir, fileName));

        internal static int Count(string text, string pattern) => Regex.Matches(text, pattern).Count;
    }
}
