using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using RvtDevHarness.Protocol;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Revit-free coverage of the net48 loader (link-compiled into this project, design §13): copy-set
    /// correctness incl. exclusion prefixes, and the resolve-hook / HOTRELOAD_IMPL_DIR lifecycle.
    ///
    /// Chosen observable for the hook (there is no public AppDomain API to count AssemblyResolve handlers):
    /// <see cref="LoaderNet48.IsResolveHooked"/>, which is set immediately adjacent to the add/remove of the
    /// handler, plus the env-var restore — together these prove the scoped hook is applied and torn down.
    /// </summary>
    [TestFixture]
    public class LoaderNet48Tests
    {
        private string _srcDir = string.Empty;

        [SetUp]
        public void SetUp()
        {
            _srcDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessLoaderTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_srcDir);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_srcDir))
            {
                Directory.Delete(_srcDir, recursive: true);
            }
        }

        [Test]
        public void ComputeCopyList_IncludesTargetAndPdb_ExcludesPrefixedSiblings()
        {
            var foo = Path.Combine(_srcDir, "Foo.dll");
            File.WriteAllText(foo, "x");
            File.WriteAllText(Path.Combine(_srcDir, "Foo.pdb"), "x");
            File.WriteAllText(Path.Combine(_srcDir, "Serilog.Sinks.X.dll"), "x");
            File.WriteAllText(Path.Combine(_srcDir, "RevitAPIUI.dll"), "x");
            File.WriteAllText(Path.Combine(_srcDir, "AdWindows.dll"), "x");
            File.WriteAllText(Path.Combine(_srcDir, "RvtDevHarness.Protocol.dll"), "x");
            File.WriteAllText(Path.Combine(_srcDir, "Bar.dll"), "x"); // a non-excluded extra dependency

            var copyNames = LoaderNet48.ComputeCopyList(foo).Select(Path.GetFileName).ToList();

            Assert.That(copyNames, Does.Contain("Foo.dll"));
            Assert.That(copyNames, Does.Contain("Foo.pdb"));
            Assert.That(copyNames, Does.Contain("Bar.dll"));
            Assert.That(copyNames, Does.Not.Contain("Serilog.Sinks.X.dll"));
            Assert.That(copyNames, Does.Not.Contain("RevitAPIUI.dll"));
            Assert.That(copyNames, Does.Not.Contain("AdWindows.dll"));
            Assert.That(copyNames, Does.Not.Contain("RvtDevHarness.Protocol.dll"));
            // Target appears exactly once (not duplicated by the sibling scan).
            Assert.That(copyNames.Count(n => string.Equals(n, "Foo.dll", StringComparison.OrdinalIgnoreCase)), Is.EqualTo(1));
        }

        [Test]
        public void ComputeCopyList_NeverIncludesProtocol_EvenWhenItSitsNextToTheTarget()
        {
            // Protocol must NEVER be copied into the temp folder: a second Assembly.LoadFile of it would
            // mint a SECOND identity and IHarnessCore/IHarnessKernel would stop unifying across the
            // boundary. The loader answers that name from the already-loaded copy instead (ProtocolBinderLogic),
            // which is why it stays in ExclusionPrefixes forever.
            var foo = Path.Combine(_srcDir, "Foo.dll");
            File.WriteAllText(foo, "x");
            File.WriteAllText(Path.Combine(_srcDir, "RvtDevHarness.Protocol.dll"), "x");
            File.WriteAllText(Path.Combine(_srcDir, "RvtDevHarness.Protocol.pdb"), "x");
            File.WriteAllText(Path.Combine(_srcDir, "RvtDevHarness.Shim.dll"), "x");

            var copyNames = LoaderNet48.ComputeCopyList(foo).Select(Path.GetFileName).ToList();

            Assert.That(copyNames, Does.Not.Contain("RvtDevHarness.Protocol.dll"));
            Assert.That(copyNames, Does.Not.Contain("RvtDevHarness.Shim.dll"));
            Assert.That(copyNames, Does.Contain("Foo.dll"));
        }

        [Test]
        public void DetachResolveHook_UnhooksWithoutTearingDownTheLoad_AndDisposeStillCleansUp()
        {
            // The ONE long-lived holder of a loader (the core host) detaches the per-run resolve hook right
            // after the load so it can never hijack a later impl's resolution, while keeping the loaded
            // assembly and its temp folder alive for the session.
            var protocolDll = typeof(BuildStamp).Assembly.Location;
            var target = Path.Combine(_srcDir, Path.GetFileName(protocolDll));
            File.Copy(protocolDll, target, overwrite: true);

            const string sentinel = @"C:\some\prior\impl\dir";
            var prior = Environment.GetEnvironmentVariable(LoaderNet48.ImplDirEnvVar);
            Environment.SetEnvironmentVariable(LoaderNet48.ImplDirEnvVar, sentinel);
            try
            {
                var loader = new LoaderNet48(target);
                Assert.That(loader.IsResolveHooked, Is.True);

                loader.DetachResolveHook();

                Assert.That(loader.IsResolveHooked, Is.False);
                Assert.That(loader.LoadedAssembly, Is.Not.Null, "Detaching the hook must not tear down the load.");
                Assert.That(Directory.Exists(loader.TempDir), Is.True, "Detaching the hook must not delete the temp folder.");
                Assert.That(Environment.GetEnvironmentVariable(LoaderNet48.ImplDirEnvVar), Is.EqualTo(loader.TempDir),
                    "Detaching the hook must not restore HOTRELOAD_IMPL_DIR.");

                // Idempotent, and a later Dispose is still correct (unhook is a no-op, env restore happens).
                Assert.DoesNotThrow(() => loader.DetachResolveHook());
                Assert.DoesNotThrow(() => loader.Dispose());
                Assert.That(loader.IsResolveHooked, Is.False);
                Assert.That(Environment.GetEnvironmentVariable(LoaderNet48.ImplDirEnvVar), Is.EqualTo(sentinel));
            }
            finally
            {
                Environment.SetEnvironmentVariable(LoaderNet48.ImplDirEnvVar, prior);
            }
        }

        [Test]
        public void Load_CoreStub_ViaLoadFile_InterfaceUnifies()
        {
            // The LoadFile path (net48 in production, but the loader is TFM-agnostic so it runs here too):
            // copy ONLY the stub DLL to scratch — no RvtDevHarness.Protocol.dll — then load and cast to
            // IHarnessCore. What this proves on the net8 test host is copy-list exclusion + type identity:
            // Protocol also resolves here by ordinary app-base probing, since the test bin holds it. The
            // net48-specific AssemblyResolve branch (where app-base probing CANNOT find Protocol, because it
            // lives in the shim install folder) is proven by ProtocolBinderLogicTests plus live verification.
            var binDir = AppContext.BaseDirectory;
            var srcDll = Path.Combine(binDir, "RvtDevHarness.Tests.HotLoadTarget.dll");
            Assert.That(File.Exists(srcDll), Is.True, $"Hot-load target DLL not found in test bin: {srcDll}");

            var target = Path.Combine(_srcDir, Path.GetFileName(srcDll));
            File.Copy(srcDll, target, overwrite: true);
            Assert.That(File.Exists(Path.Combine(_srcDir, "RvtDevHarness.Protocol.dll")), Is.False,
                "The scratch folder must not carry its own Protocol.dll.");

            var prior = Environment.GetEnvironmentVariable(LoaderNet48.ImplDirEnvVar);
            try
            {
                Assert.That(LoadCoreStubAndProbe(target),
                    Is.EqualTo("assignable=True;cast=True;kernel=same;contract=" + ProtocolConstants.ContractVersion + ";stopped=True"));
            }
            finally
            {
                Environment.SetEnvironmentVariable(LoaderNet48.ImplDirEnvVar, prior);
            }
        }

        /// <summary>
        /// Loads <paramref name="dll"/> through <see cref="LoaderNet48"/>, casts the stub to
        /// <see cref="IHarnessCore"/> (a real cast — null would mean two Protocol identities), drives
        /// Start/Stop with a fake kernel, and returns only a plain string.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string LoadCoreStubAndProbe(string dll)
        {
            using var loader = new LoaderNet48(dll);
            var type = loader.LoadedAssembly.GetType("RvtDevHarness.Tests.HotLoadTarget.CoreTargetStub", throwOnError: true)!;

            var assignable = typeof(IHarnessCore).IsAssignableFrom(type);
            var core = Activator.CreateInstance(type) as IHarnessCore;
            if (core == null)
            {
                return $"assignable={assignable};cast=False";
            }

            var kernel = new FakeHarnessKernel();
            core.Start(kernel);
            var field = type.GetField("LastKernel", BindingFlags.Public | BindingFlags.Static)!;
            var same = ReferenceEquals(field.GetValue(null), kernel) ? "same" : "different";
            var contract = core.ContractVersion;

            core.Stop();
            var stopped = field.GetValue(null) == null;

            return $"assignable={assignable};cast=True;kernel={same};contract={contract};stopped={stopped}";
        }

        /// <summary>
        /// The net48 replay path (change preview, design §2/§9): the retained bytes are written into a
        /// FRESH temp folder and LoadFile'd from there, with no read of the original path — proven by
        /// pointing <c>originalDllPath</c> at a file that does not exist.
        /// </summary>
        [Test]
        public void LoadFromBytes_WritesAFreshTempCopy_AndNeverReadsTheOriginalPath()
        {
            var srcDll = Path.Combine(AppContext.BaseDirectory, "RvtDevHarness.Tests.HotLoadTarget.dll");
            Assert.That(File.Exists(srcDll), Is.True, $"Hot-load target DLL not found in test bin: {srcDll}");
            var bytes = File.ReadAllBytes(srcDll);

            var vanishedPath = Path.Combine(_srcDir, "RvtDevHarness.Tests.HotLoadTarget.dll");
            Assert.That(File.Exists(vanishedPath), Is.False, "the previewed DLL is gone, exactly as it would be on a real replay");

            var prior = Environment.GetEnvironmentVariable(LoaderNet48.ImplDirEnvVar);
            try
            {
                using var loader = new LoaderNet48(bytes, null, vanishedPath);

                Assert.That(loader.LoadedAssembly, Is.Not.Null);
                Assert.That(loader.DllBytes, Is.SameAs(bytes), "the loader must retain exactly the bytes it was handed");
                Assert.That(loader.IsResolveHooked, Is.True, "the from-bytes path keeps the same scoped resolve hook");
                Assert.That(Environment.GetEnvironmentVariable(LoaderNet48.ImplDirEnvVar), Is.EqualTo(loader.TempDir));

                var copied = Path.Combine(loader.TempDir, "RvtDevHarness.Tests.HotLoadTarget.dll");
                Assert.That(File.Exists(copied), Is.True, "the bytes must be materialised in this run's own temp folder");
                Assert.That(File.ReadAllBytes(copied), Is.EqualTo(bytes));
                Assert.That(File.Exists(vanishedPath), Is.False, "nothing may be written back to the original location");

                var type = loader.LoadedAssembly.GetType("RvtDevHarness.Tests.HotLoadTarget.HotTarget", throwOnError: true)!;
                Assert.That(type.GetMethod("Ping")!.Invoke(Activator.CreateInstance(type), null), Is.EqualTo("counter=1"));
            }
            finally
            {
                Environment.SetEnvironmentVariable(LoaderNet48.ImplDirEnvVar, prior);
            }
        }

        [Test]
        public void LoadFromBytes_RejectsEmptyBytes()
        {
            Assert.Throws<ArgumentException>(() => new LoaderNet48(new byte[0], null, "x.dll"));
            Assert.Throws<ArgumentException>(() => new LoaderNet48(null!, null, "x.dll"));
        }

        [Test]
        public void IsExcluded_MatchesPrefixesCaseInsensitively()
        {
            Assert.That(LoaderNet48.IsExcluded("RevitAPI.dll"), Is.True);
            Assert.That(LoaderNet48.IsExcluded("revitapiui.dll"), Is.True);
            Assert.That(LoaderNet48.IsExcluded("Serilog.Sinks.File.dll"), Is.True);
            Assert.That(LoaderNet48.IsExcluded("RvtDevHarness.Shim.dll"), Is.True);
            Assert.That(LoaderNet48.IsExcluded("RvtDevHarness.Protocol.dll"), Is.True);
            Assert.That(LoaderNet48.IsExcluded("MyAddin.dll"), Is.False);
            Assert.That(LoaderNet48.IsExcluded("Bar.dll"), Is.False);
        }

        [Test]
        public void IsExcluded_BareDottedHarnessNames_AreExcluded()
        {
            Assert.That(LoaderNet48.IsExcluded("RvtDevHarness.Shim"), Is.True);
            Assert.That(LoaderNet48.IsExcluded("RvtDevHarness.Protocol"), Is.True);
            Assert.That(LoaderNet48.IsExcluded("rvtdevharness.shim"), Is.True);
            Assert.That(LoaderNet48.IsExcluded("RVTDEVHARNESS.PROTOCOL"), Is.True);
        }

        [Test]
        public void IsExcluded_EveryResolverForm_IsExcluded()
        {
            Assert.That(LoaderNet48.IsExcluded("RvtDevHarness.Shim.exe"), Is.True);
            Assert.That(LoaderNet48.IsExcluded(@"C:\x\y\RvtDevHarness.Shim.dll"), Is.True);
            Assert.That(LoaderNet48.IsExcluded(@"C:\a,b\RvtDevHarness.Shim.dll"), Is.True);
            Assert.That(LoaderNet48.IsExcluded("C:/x/RvtDevHarness.Protocol.dll"), Is.True);
            Assert.That(LoaderNet48.IsExcluded("RvtDevHarness.Shim, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null"), Is.True);
            Assert.That(LoaderNet48.IsExcluded("RvtDevHarness.Shim."), Is.True);
            Assert.That(LoaderNet48.IsExcluded("RvtDevHarness.Shim .dll"), Is.True);
            Assert.That(LoaderNet48.IsExcluded("RvtDevHarness.Protocol, Version=1.0.0.0"), Is.True);
        }

        [Test]
        public void IsExcluded_OtherBareNames_AreNotExcluded()
        {
            Assert.That(LoaderNet48.IsExcluded("RvtDevHarness.SampleAddin"), Is.False);
            Assert.That(LoaderNet48.IsExcluded("RvtDevHarness.Tests.HotLoadTarget"), Is.False);
            Assert.That(LoaderNet48.IsExcluded("RvtSnippet"), Is.False);
            Assert.That(LoaderNet48.IsExcluded("YourAddin"), Is.False);
            Assert.That(LoaderNet48.IsExcluded("Foo.Bar"), Is.False);
            Assert.That(LoaderNet48.IsExcluded(""), Is.False);
            Assert.That(LoaderNet48.IsExcluded("Serilog.Sinks.File"), Is.True);
            Assert.That(LoaderNet48.IsExcluded("RevitAPI"), Is.True);
            Assert.That(LoaderNet48.IsExcluded("AdWindows"), Is.True);
        }

        [Test]
        public void Lifecycle_HooksAndSetsEnvDuringScope_RestoresAfterDispose()
        {
            // Use a real, loadable netstandard assembly (the Protocol dll) as the target.
            var protocolDll = typeof(BuildStamp).Assembly.Location;
            Assert.That(File.Exists(protocolDll), Is.True, "Protocol assembly should have an on-disk location.");

            var target = Path.Combine(_srcDir, Path.GetFileName(protocolDll));
            File.Copy(protocolDll, target, overwrite: true);

            const string sentinel = @"C:\some\prior\impl\dir";
            var prior = Environment.GetEnvironmentVariable(LoaderNet48.ImplDirEnvVar);
            Environment.SetEnvironmentVariable(LoaderNet48.ImplDirEnvVar, sentinel);

            string tempDir;
            try
            {
                using (var loader = new LoaderNet48(target))
                {
                    tempDir = loader.TempDir;
                    Assert.That(loader.IsResolveHooked, Is.True);
                    Assert.That(loader.LoadedAssembly, Is.Not.Null);
                    Assert.That(Environment.GetEnvironmentVariable(LoaderNet48.ImplDirEnvVar), Is.EqualTo(tempDir));
                    Assert.That(Directory.Exists(tempDir), Is.True);
                    Assert.That(File.Exists(Path.Combine(tempDir, Path.GetFileName(target))), Is.True);

                    // Dispose runs at the end of the using; capture the flag afterwards below.
                }

                Assert.That(Environment.GetEnvironmentVariable(LoaderNet48.ImplDirEnvVar), Is.EqualTo(sentinel),
                    "HOTRELOAD_IMPL_DIR must be restored to its prior value after Dispose.");
                // NB: the temp dir's copied DLL is locked by the loaded assembly (net48 cannot unload; the
                // net8 default ALC also holds LoadFile'd files), so best-effort deletion is expected to be a
                // no-op here — accumulation is documented net48 behavior (design §7). Dispose must not throw.
            }
            finally
            {
                Environment.SetEnvironmentVariable(LoaderNet48.ImplDirEnvVar, prior);
            }
        }

        [Test]
        public void Lifecycle_DisposeClearsHookFlag()
        {
            var protocolDll = typeof(BuildStamp).Assembly.Location;
            var target = Path.Combine(_srcDir, Path.GetFileName(protocolDll));
            File.Copy(protocolDll, target, overwrite: true);

            var prior = Environment.GetEnvironmentVariable(LoaderNet48.ImplDirEnvVar);
            try
            {
                var loader = new LoaderNet48(target);
                Assert.That(loader.IsResolveHooked, Is.True);
                loader.Dispose();
                Assert.That(loader.IsResolveHooked, Is.False);
                // Idempotent.
                Assert.DoesNotThrow(() => loader.Dispose());
            }
            finally
            {
                Environment.SetEnvironmentVariable(LoaderNet48.ImplDirEnvVar, prior);
            }
        }
    }
}
