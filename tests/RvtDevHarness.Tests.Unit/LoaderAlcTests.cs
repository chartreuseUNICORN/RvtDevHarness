using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using RvtDevHarness.Protocol;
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
        private const string CoreStubTypeName = "RvtDevHarness.Tests.HotLoadTarget.CoreTargetStub";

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
            // Nothing from a collectible context may be held in a field of this fixture (NUnit keeps the
            // fixture instance alive across the run) — every load above happens inside a NoInlining helper
            // that returns only a string, and the fake kernel it hands the core never leaves that helper.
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

        /// <summary>
        /// The replay half of change preview (design §2/§9): a human accepts a change-set id that is the
        /// SHA-256 of specific bytes, and the CLI's scratch path will have been overwritten by then. Proven
        /// by DELETING the DLL before loading — if the loader still reached disk this could not pass.
        /// </summary>
        [Test]
        public void LoadFromBytes_LoadsRetainedBytes_WithTheOriginalDllGone()
        {
            var bytes = File.ReadAllBytes(_scratchDll);
            File.Delete(_scratchDll);
            Assert.That(File.Exists(_scratchDll), Is.False, "the previewed DLL is gone, exactly as it would be on a real replay");

            Assert.That(LoadFromBytesInvokePing(bytes, _scratchDll), Is.EqualTo("ping=counter=1;retained=True"));
        }

        [Test]
        public void Load_RetainsTheBytesItLoaded()
        {
            Assert.That(LoadAndDescribeBytes(_scratchDll), Is.EqualTo("bytes=True;pdb=True"));
        }

        // ---------------------------------------------------------------- core vs other registry (WP-1.15)
        // The registries are process-static, so every assertion is a DELTA against a baseline taken in the
        // same test, and every test releases what it pinned (the existing collectibility test asserts the
        // TOTAL reaches 0 and runs in the same process).

        private enum LoadKind { Core, Other, Replay }

        /// <summary>Holds the loaded assembly strongly so the UNLOADED context stays alive (the pinned case).</summary>
        private sealed class Pin
        {
            public Assembly? Asm;
            public int LeaksAfterDispose;
        }

        /// <summary>Loads, keeps the assembly, disposes the load. Returns only the holder.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private Pin LoadPinnedAndDispose(LoadKind kind)
        {
            LoadedImpl impl;
            switch (kind)
            {
                case LoadKind.Core:
                    impl = ImplLoader.LoadCore(_scratchDll, null);
                    break;
                case LoadKind.Replay:
                    impl = ImplLoader.LoadFromBytes(File.ReadAllBytes(_scratchDll), null, _scratchDll, null);
                    break;
                default:
                    impl = ImplLoader.Load(_scratchDll, null);
                    break;
            }

            var pin = new Pin { Asm = impl.LoadedAssembly };
            impl.Dispose();
            pin.LeaksAfterDispose = impl.AlcLeaksAfterDispose;
            return pin;
        }

        /// <summary>Counts after letting any already-released context finish collecting.</summary>
        private static (int Core, int All) Settled()
        {
            for (var i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            return (LoaderAlc.CountAliveUnloadedCoreContexts(), LoaderAlc.CountAliveUnloadedContexts());
        }

        /// <summary>Drops the pins and pumps GC until both counts are back at the baseline (or 20 passes).</summary>
        private static (int Core, int All) ReleaseAndSettle(int core0, int all0, params Pin[] pins)
        {
            foreach (var pin in pins)
            {
                pin.Asm = null;
            }

            // Read the TOTAL alone until it settles, so a total that fails to prune the core list is seen
            // (a core-count read in the same loop would prune that list as a side effect and hide it).
            var all = -1;
            for (var i = 0; i < 20; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                all = LoaderAlc.CountAliveUnloadedContexts();
                if (all <= all0)
                {
                    break;
                }
            }

            var core = -1;
            for (var i = 0; i < 20; i++)
            {
                core = LoaderAlc.CountAliveUnloadedCoreContexts();
                if (core <= core0)
                {
                    break;
                }

                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            return (core, all);
        }

        [Test]
        public void PinnedCoreContext_CountsInCoreAndTotal()
        {
            var (core0, all0) = Settled();
            var pin = LoadPinnedAndDispose(LoadKind.Core);
            try
            {
                Assert.That(LoaderAlc.CountAliveUnloadedCoreContexts(), Is.EqualTo(core0 + 1));
                Assert.That(LoaderAlc.CountAliveUnloadedContexts(), Is.EqualTo(all0 + 1));
            }
            finally
            {
                ReleaseAndSettle(core0, all0, pin);
            }
        }

        [Test]
        public void PinnedOtherContext_CountsInTotalNotCore()
        {
            var (core0, all0) = Settled();
            var pin = LoadPinnedAndDispose(LoadKind.Other);
            try
            {
                Assert.That(LoaderAlc.CountAliveUnloadedCoreContexts(), Is.EqualTo(core0), "an impl context is not a core context");
                Assert.That(LoaderAlc.CountAliveUnloadedContexts(), Is.EqualTo(all0 + 1));
            }
            finally
            {
                ReleaseAndSettle(core0, all0, pin);
            }
        }

        [Test]
        public void PinnedReplayContext_CountsInTotalNotCore()
        {
            var (core0, all0) = Settled();
            var pin = LoadPinnedAndDispose(LoadKind.Replay);
            try
            {
                Assert.That(LoaderAlc.CountAliveUnloadedCoreContexts(), Is.EqualTo(core0), "a replay context is never a core");
                Assert.That(LoaderAlc.CountAliveUnloadedContexts(), Is.EqualTo(all0 + 1));
            }
            finally
            {
                ReleaseAndSettle(core0, all0, pin);
            }
        }

        [Test]
        public void Mixed_CoreCountIgnoresOthers()
        {
            var (core0, all0) = Settled();
            var a = LoadPinnedAndDispose(LoadKind.Other);
            var b = LoadPinnedAndDispose(LoadKind.Core);
            var c = LoadPinnedAndDispose(LoadKind.Replay);
            try
            {
                Assert.That(LoaderAlc.CountAliveUnloadedCoreContexts(), Is.EqualTo(core0 + 1));
                Assert.That(LoaderAlc.CountAliveUnloadedContexts(), Is.EqualTo(all0 + 3));
            }
            finally
            {
                ReleaseAndSettle(core0, all0, a, b, c);
            }
        }

        [Test]
        public void ReleasedCoreContext_LeavesBothCounts()
        {
            var (core0, all0) = Settled();
            var pin = LoadPinnedAndDispose(LoadKind.Core);
            Assert.That(LoaderAlc.CountAliveUnloadedCoreContexts(), Is.EqualTo(core0 + 1), "precondition: it was pinned");

            var after = ReleaseAndSettle(core0, all0, pin);

            Assert.That(after.Core, Is.EqualTo(core0), "the core registry is pruned once the context is collected");
            Assert.That(after.All, Is.EqualTo(all0), "the total is pruned too");
        }

        [Test]
        public void ReleasedCoreContext_IsPrunedByTheCoreCounterAlone()
        {
            // Only the core counter is read while waiting: it must prune the core list itself.
            var (core0, all0) = Settled();
            var pin = LoadPinnedAndDispose(LoadKind.Core);
            pin.Asm = null;

            var core = -1;
            for (var i = 0; i < 20; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                core = LoaderAlc.CountAliveUnloadedCoreContexts();
                if (core == core0)
                {
                    break;
                }
            }

            Assert.That(core, Is.EqualTo(core0));
            ReleaseAndSettle(core0, all0);
        }

        [Test]
        public void ReleasedOtherContext_DoesNotDisturbAPinnedCore()
        {
            // Hold a core pin, release an "other" one, and ask for the CORE count first: the pruning in the
            // core counter must not drop a still-alive core entry.
            var (core0, all0) = Settled();
            var core = LoadPinnedAndDispose(LoadKind.Core);
            var other = LoadPinnedAndDispose(LoadKind.Other);
            try
            {
                other.Asm = null;
                var allNow = -1;
                for (var i = 0; i < 20; i++)
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    LoaderAlc.CountAliveUnloadedCoreContexts();
                    allNow = LoaderAlc.CountAliveUnloadedContexts();
                    if (allNow == all0 + 1)
                    {
                        break;
                    }
                }

                Assert.That(allNow, Is.EqualTo(all0 + 1), "only the core pin remains in the total");
                Assert.That(LoaderAlc.CountAliveUnloadedCoreContexts(), Is.EqualTo(core0 + 1));
            }
            finally
            {
                ReleaseAndSettle(core0, all0, core, other);
            }
        }

        [Test]
        public void LoadedImpl_FromLoadCore_MeasuresCoreCount()
        {
            var (core0, all0) = Settled();
            // A pinned NON-core context first, so the total and the core-only figure differ.
            var other = LoadPinnedAndDispose(LoadKind.Other);
            var core = LoadPinnedAndDispose(LoadKind.Core);
            try
            {
                Assert.That(core.LeaksAfterDispose, Is.EqualTo(core0 + 1), "a core load measures the core-only count");
                Assert.That(core.LeaksAfterDispose, Is.Not.EqualTo(all0 + 2), "...not the total");
            }
            finally
            {
                ReleaseAndSettle(core0, all0, other, core);
            }
        }

        [Test]
        public void LoadedImpl_FromLoad_MeasuresTotalCount()
        {
            var (core0, all0) = Settled();
            var core = LoadPinnedAndDispose(LoadKind.Core);
            var other = LoadPinnedAndDispose(LoadKind.Other);
            try
            {
                Assert.That(other.LeaksAfterDispose, Is.EqualTo(all0 + 2), "an impl load measures the cumulative total");
            }
            finally
            {
                ReleaseAndSettle(core0, all0, core, other);
            }
        }

        /// <summary>Loads from memory in a fresh collectible ALC and returns only a plain string (no ALC reference escapes).</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string LoadFromBytesInvokePing(byte[] dllBytes, string originalDllPath)
        {
            using var impl = ImplLoader.LoadFromBytes(dllBytes, null, originalDllPath, null);
            var retained = ReferenceEquals(impl.Bytes, dllBytes);
            var type = impl.LoadedAssembly.GetType(HotTargetTypeName, throwOnError: true)!;
            var instance = Activator.CreateInstance(type)!;
            var ping = (string)type.GetMethod("Ping")!.Invoke(instance, null)!;
            return $"ping={ping};retained={retained}";
        }

        /// <summary>Path-based load; reports whether the DLL and PDB bytes were retained, as plain strings.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string LoadAndDescribeBytes(string dll)
        {
            using var impl = ImplLoader.Load(dll, null);
            var expectedPdb = File.Exists(Path.ChangeExtension(dll, ".pdb"));
            return $"bytes={impl.Bytes.Length > 0};pdb={(impl.PdbBytes != null) == expectedPdb}";
        }

        [Test]
        public void Scratch_DoesNotContainProtocolDll()
        {
            // Load-bearing precondition for the unification test below: RvtDevHarness.Protocol.dll must NOT
            // sit next to the hot-load target, so binding it can ONLY succeed via the loader's explicit
            // Protocol special-case (ProtocolBinderLogic) resolving to the DEFAULT context's copy. If it
            // were present the ALC would happily load a SECOND identity and the cast below would fail.
            Assert.That(File.Exists(Path.Combine(_scratchDir, "RvtDevHarness.Protocol.dll")), Is.False,
                "The hot-load scratch folder must not carry its own Protocol.dll (the HotLoadTarget project references it with Private=false).");
        }

        [Test]
        public void Load_CoreStub_InterfaceUnifiesWithDefaultContextProtocol()
        {
            // Test (e): a type from an EXCLUDED assembly must be the SAME type on both sides of the
            // boundary. The proof is a real cast to IHarnessCore (not reflection over a same-named type)
            // plus a callback that hands the loaded core an IHarnessKernel instance from THIS context and
            // gets the very same instance back.
            Assert.That(LoadCoreStubAndProbe(_scratchDll), Is.EqualTo("assignable=True;cast=True;kernel=same;contract=" + ProtocolConstants.ContractVersion + ";stopped=True"));
        }

        /// <summary>
        /// Loads the hot-load target, casts its <see cref="RvtDevHarness.Protocol.IHarnessCore"/> stub, drives
        /// Start/Stop with a fake kernel, and returns ONLY a plain string — so no reference to the collectible
        /// context (assembly, type, or instance) survives into the caller's frame and
        /// <see cref="Dispose_UnloadsCollectibleContext_NoLiveContextsAfterGc"/> stays green.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string LoadCoreStubAndProbe(string dll)
        {
            using var impl = ImplLoader.Load(dll, null);
            var type = impl.LoadedAssembly.GetType(CoreStubTypeName, throwOnError: true)!;

            var assignable = typeof(IHarnessCore).IsAssignableFrom(type);
            var instance = Activator.CreateInstance(type)!;
            var core = instance as IHarnessCore;   // a REAL cast: null here means two Protocol identities
            if (core == null)
            {
                return $"assignable={assignable};cast=False";
            }

            var kernel = new FakeHarnessKernel();
            core.Start(kernel);

            var lastKernel = type.GetField("LastKernel", BindingFlags.Public | BindingFlags.Static)!.GetValue(null);
            var same = ReferenceEquals(lastKernel, kernel) ? "same" : "different";
            var contract = core.ContractVersion;

            core.Stop();
            var stopped = type.GetField("LastKernel", BindingFlags.Public | BindingFlags.Static)!.GetValue(null) == null;

            return $"assignable={assignable};cast=True;kernel={same};contract={contract};stopped={stopped}";
        }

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
