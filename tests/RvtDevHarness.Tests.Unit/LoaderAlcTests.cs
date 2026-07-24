using System;
using System.IO;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Revit-free coverage of the .NET 8 collectible-ALC loader (link-compiled into this net8 project, so
    /// its <c>#if NET</c> body is active). Exercises the real hot-reload guarantees against a minimal
    /// standalone target (RvtDevHarness.Tests.HotLoadTarget) that is referenced only to copy its DLL into
    /// the test bin — its types are touched by REFLECTION ONLY, so the assembly is never loaded into the
    /// test's default context and each load lands in a fresh per-invocation collectible ALC.
    /// </summary>
    [TestFixture]
    public class LoaderAlcTests
    {
        private const string HotTargetTypeName = "RvtDevHarness.Tests.HotLoadTarget.HotTarget";
        private const string HotTargetDllName = "RvtDevHarness.Tests.HotLoadTarget.dll";
        private const string HotTargetPdbName = "RvtDevHarness.Tests.HotLoadTarget.pdb";

        private string _scratchDir = string.Empty;
        private string _scratchDll = string.Empty;

        [SetUp]
        public void SetUp()
        {
            _scratchDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessAlcTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_scratchDir);

            var binDir = AppContext.BaseDirectory;
            var srcDll = Path.Combine(binDir, HotTargetDllName);
            Assert.That(File.Exists(srcDll), Is.True, $"Hot-load target DLL not found in test bin: {srcDll}");

            _scratchDll = Path.Combine(_scratchDir, HotTargetDllName);
            File.Copy(srcDll, _scratchDll, overwrite: true);

            var srcPdb = Path.Combine(binDir, HotTargetPdbName);
            if (File.Exists(srcPdb))
            {
                File.Copy(srcPdb, Path.Combine(_scratchDir, HotTargetPdbName), overwrite: true);
            }
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_scratchDir))
            {
                Directory.Delete(_scratchDir, recursive: true);
            }
        }

        [Test]
        public void Load_ReflectsAndInvokesTarget_FreshStatic()
        {
            Assert.That(LoadInvokePing(_scratchDll), Is.EqualTo("counter=1"));
        }

        [Test]
        public void Reload_SameDll_GetsFreshStatics()
        {
            // Two independent loads of the SAME on-disk DLL. Because each invocation gets its own fresh
            // collectible ALC, the static Counter starts at 0 both times — the core hot-reload guarantee.
            Assert.That(LoadInvokePing(_scratchDll), Is.EqualTo("counter=1"));
            Assert.That(LoadInvokePing(_scratchDll), Is.EqualTo("counter=1"));
        }

        [Test]
        public void Load_TakesNoFileLock_DllDeletableAfterDispose()
        {
            var pinged = LoadInvokePing(_scratchDll);
            Assert.That(pinged, Is.EqualTo("counter=1"));

            // LoadFromStream reads the bytes into memory and closes the file handle, so the build output is
            // never locked — the scratch DLL can be deleted immediately after the load is disposed.
            Assert.DoesNotThrow(() => File.Delete(_scratchDll),
                "The stream-loaded DLL must hold no file lock after Dispose.");
            Assert.That(File.Exists(_scratchDll), Is.False);
        }

        [Test]
        public void Dispose_UnloadsCollectibleContext_NoLiveContextsAfterGc()
        {
            // Load + invoke + dispose inside a NoInlining helper so no ALC-referencing local survives into
            // this frame; then pump GC until the unloaded context is collected. A bounded retry avoids
            // flakiness from delayed collection; if the runtime genuinely will not collect, fail loudly.
            LoadInvokePingAndDrop(_scratchDll);

            var alive = -1;
            for (var i = 0; i < 20; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                alive = LoaderAlc.CountAliveUnloadedContexts();
                if (alive == 0)
                {
                    break;
                }
            }

            Assert.That(alive, Is.EqualTo(0),
                $"Collectible ALC(s) were not collected after 20 GC passes (still alive: {alive}); a genuine leak would pin stale memory.");
        }

        // NB: test (e) from the spec — proving a type from an EXCLUDED assembly resolves to the SAME Type
        // instance across the boundary — is intentionally omitted. Arranging it would require the hot-load
        // target to reference an excluded assembly (e.g. RvtDevHarness.Protocol) and hand a type back, but
        // the HotLoadTarget project is specified to have ZERO references (no shared contracts), so there is
        // no non-contorted way to set it up. The exclusion deferral itself is covered by
        // LoaderNet48Tests.IsExcluded_MatchesPrefixesCaseInsensitively (LoaderAlc reuses that helper).

        /// <summary>
        /// Loads <paramref name="dll"/> in a fresh collectible ALC, reflects the hot-target, invokes Ping(),
        /// and disposes the load — returning only the plain string result so no ALC-referencing local escapes.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string LoadInvokePing(string dll)
        {
            using var impl = ImplLoader.Load(dll, null);
            var type = impl.LoadedAssembly.GetType(HotTargetTypeName, throwOnError: true)!;
            var instance = Activator.CreateInstance(type)!;
            var ping = type.GetMethod("Ping")!;
            return (string)ping.Invoke(instance, null)!;
        }

        /// <summary>Same as <see cref="LoadInvokePing"/> but returns nothing, so the collectibility test's frame retains no reference.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void LoadInvokePingAndDrop(string dll)
        {
            _ = LoadInvokePing(dll);
        }
    }
}
