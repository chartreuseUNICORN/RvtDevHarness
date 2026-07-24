using System;
using System.IO;
using System.Linq;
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
