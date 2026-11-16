using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using NUnit.Framework;
using RvtDevHarness.Protocol;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// WP-1.4b: the facade's pre-load refusal of harness-reserved assembly simple names (exact set, not a
    /// prefix rule), judged by the METADATA name — never the file name. Fixtures are made by patching the
    /// assembly-name entry in the string heap of RvtDevHarness.Tests.HotLoadTarget.dll (no emitter exists on
    /// the net8 host); <see cref="WritePatched"/> asserts the patch took before any test relies on it.
    /// Every successful load happens in a NoInlining helper that returns a plain string so no collectible
    /// ALC reference leaks into a test frame.
    /// </summary>
    [TestFixture]
    public class ImplLoaderReservedNameTests
    {
        private const string HotTargetName = "RvtDevHarness.Tests.HotLoadTarget";
        private const string HotTargetDllName = HotTargetName + ".dll";
        private const string HotTargetTypeName = HotTargetName + ".HotTarget";
        private const string CoreStubTypeName = HotTargetName + ".CoreTargetStub";

        private string _scratchDir = string.Empty;
        private string _pristineDll = string.Empty;

        [SetUp]
        public void SetUp()
        {
            _scratchDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessReservedNameTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_scratchDir);

            var srcDll = Path.Combine(AppContext.BaseDirectory, HotTargetDllName);
            Assert.That(File.Exists(srcDll), Is.True, $"Hot-load target DLL not found in test bin: {srcDll}");

            _pristineDll = Path.Combine(_scratchDir, HotTargetDllName);
            File.Copy(srcDll, _pristineDll, overwrite: true);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_scratchDir))
            {
                Directory.Delete(_scratchDir, recursive: true);
            }
        }

        // ---- fixture helpers -------------------------------------------------------------------------

        /// <summary>
        /// Copies the pristine HotLoadTarget bytes and overwrites the FIRST occurrence of its name followed
        /// by a NUL (the string-heap entry the Assembly row points at; "...HotLoadTarget.dll" is followed by
        /// '.', so it is skipped) with <paramref name="newName"/> + NUL.
        /// </summary>
        private static byte[] PatchName(byte[] src, string newName)
        {
            var pattern = Encoding.UTF8.GetBytes(HotTargetName).Concat(new byte[] { 0 }).ToArray();
            var replacement = Encoding.UTF8.GetBytes(newName).Concat(new byte[] { 0 }).ToArray();
            Assert.That(replacement.Length, Is.LessThanOrEqualTo(pattern.Length), "the new name must fit in the old heap entry");

            var at = -1;
            for (var i = 0; i + pattern.Length <= src.Length; i++)
            {
                var match = true;
                for (var j = 0; j < pattern.Length; j++)
                {
                    if (src[i + j] != pattern[j]) { match = false; break; }
                }
                if (match) { at = i; break; }
            }
            Assert.That(at, Is.GreaterThanOrEqualTo(0), "the assembly-name string-heap entry was not found in the HotLoadTarget bytes");

            var copy = (byte[])src.Clone();
            Array.Copy(replacement, 0, copy, at, replacement.Length);
            return copy;
        }

        private byte[] PatchedBytes(string newName)
        {
            var patched = PatchName(File.ReadAllBytes(_pristineDll), newName);
            var probe = Path.Combine(_scratchDir, "probe-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".bin");
            File.WriteAllBytes(probe, patched);
            try
            {
                Assert.That(AssemblyName.GetAssemblyName(probe).Name, Is.EqualTo(newName),
                    "fixture precondition: the metadata-heap patch must change the assembly's simple name");
            }
            finally
            {
                File.Delete(probe);
            }
            return patched;
        }

        /// <summary>Writes a patched copy to <paramref name="fileName"/> in the scratch dir and returns its path.</summary>
        private string WritePatched(string newName, string fileName)
        {
            var path = Path.Combine(_scratchDir, fileName);
            File.WriteAllBytes(path, PatchedBytes(newName));
            Assert.That(AssemblyName.GetAssemblyName(path).Name, Is.EqualTo(newName),
                "fixture precondition: the patched file's metadata simple name");
            return path;
        }

        private static int NameCheckFileCount()
        {
            var dir = Path.Combine(Path.GetTempPath(), "RvtDevHarness");
            return Directory.Exists(dir) ? Directory.GetFiles(dir, "namecheck-*.dll").Length : 0;
        }

        // ---- policy ----------------------------------------------------------------------------------

        [TestCase("RvtDevHarness.Shim")]
        [TestCase("RvtDevHarness.Protocol")]
        [TestCase("RvtDevHarness.Core")]
        [TestCase("rvtdevharness.protocol")]
        [TestCase("RVTDEVHARNESS.SHIM")]
        [TestCase("RvtDevHarness.Shim ")]
        [TestCase("RvtDevHarness.Core.")]
        public void ReservedNameViolation_ImplEntry_Refuses(string name)
        {
            var reserved = ImplLoader.ReservedNameViolation(name, coreEntry: false);
            Assert.That(reserved, Is.Not.Null);
            Assert.That(string.Equals(reserved, name.TrimEnd(' ', '.'), StringComparison.OrdinalIgnoreCase), Is.True);
        }

        [TestCase("RvtDevHarness.SampleAddin")]
        [TestCase("RvtDevHarness.Tests.HotLoadTarget")]
        [TestCase("RvtSnippet")]
        [TestCase("YourAddin")]
        [TestCase("RvtDevHarness.Mcp")]
        [TestCase("RvtDevHarness.ShimX")]
        [TestCase("rvtharness")]
        public void ReservedNameViolation_ImplEntry_Accepts(string name)
        {
            Assert.That(ImplLoader.ReservedNameViolation(name, coreEntry: false), Is.Null);
        }

        [Test]
        public void ReservedNameViolation_CoreEntry()
        {
            Assert.That(ImplLoader.ReservedNameViolation("Core", coreEntry: true), Is.Null);
            Assert.That(ImplLoader.ReservedNameViolation("RvtDevHarness.Core", coreEntry: true), Is.Null);
            Assert.That(ImplLoader.ReservedNameViolation("RvtDevHarness.Shim", coreEntry: true), Is.Not.Null);
            Assert.That(ImplLoader.ReservedNameViolation("rvtdevharness.protocol", coreEntry: true), Is.Not.Null);
        }

        // ---- path entry ------------------------------------------------------------------------------

        [TestCase("RvtDevHarness.Shim")]
        [TestCase("rvtdevharness.protocol")]
        [TestCase("RvtDevHarness.Core")]
        public void Load_Path_RefusesReservedMetadataName(string reservedName)
        {
            var path = WritePatched(reservedName, reservedName + ".dll");
            var priorEnv = Environment.GetEnvironmentVariable(LoaderNet48.ImplDirEnvVar);
            var logged = new List<(string Message, Exception? Error)>();

            var ex = Assert.Throws<ReservedAssemblyNameException>(() => ImplLoader.Load(path, (m, e) => logged.Add((m, e))));

            Assert.That(ex!.Message, Does.Contain(reservedName));
            Assert.That(ex.Message, Does.Contain("reserved"));
            Assert.That(logged, Has.Count.EqualTo(1));
            Assert.That(logged[0].Message, Does.StartWith("SECURITY:"));
            Assert.That(logged[0].Error, Is.Not.Null);
            Assert.That(Environment.GetEnvironmentVariable(LoaderNet48.ImplDirEnvVar), Is.EqualTo(priorEnv));
        }

        [Test]
        public void Load_Path_RenamedFile_StillRefused()
        {
            var path = WritePatched("RvtDevHarness.Shim", "Benign.dll");
            Assert.Throws<ReservedAssemblyNameException>(() => ImplLoader.Load(path, null));
        }

        [TestCase(null)]
        [TestCase("RvtDevHarness.SampleAddin")]
        public void Load_Path_AcceptsNonReservedNames(string? patchedName)
        {
            if (patchedName == null)
            {
                Assert.That(LoadAndReportName(_pristineDll, coreEntry: false), Is.EqualTo(HotTargetName));
            }
            else
            {
                var path = WritePatched(patchedName, "Sample.dll");
                Assert.That(LoadAndReportName(path, coreEntry: false), Is.EqualTo(patchedName));
            }
        }

        [Test]
        public void Load_Path_NotAnAssembly_ThrowsBadImageFormat_NothingLoaded()
        {
            var path = Path.Combine(_scratchDir, "garbage.dll");
            File.WriteAllText(path, "x");
            var priorEnv = Environment.GetEnvironmentVariable(LoaderNet48.ImplDirEnvVar);

            Assert.Throws<BadImageFormatException>(() => ImplLoader.Load(path, null));

            Assert.That(Environment.GetEnvironmentVariable(LoaderNet48.ImplDirEnvVar), Is.EqualTo(priorEnv));
        }

        // ---- bytes entry -----------------------------------------------------------------------------

        [TestCase("RvtDevHarness.Shim")]
        [TestCase("rvtdevharness.protocol")]
        public void LoadFromBytes_RefusesReservedMetadataName(string reservedName)
        {
            var bytes = PatchedBytes(reservedName);
            var before = NameCheckFileCount();

            Assert.Throws<ReservedAssemblyNameException>(() => ImplLoader.LoadFromBytes(bytes, null, Path.Combine(_scratchDir, "x.dll"), null));

            Assert.That(NameCheckFileCount(), Is.EqualTo(before), "the namecheck temp file must be deleted");
        }

        [Test]
        public void LoadFromBytes_AcceptsPristineHotLoadTarget()
        {
            Assert.That(LoadBytesInvokePing(File.ReadAllBytes(_pristineDll), _pristineDll), Is.EqualTo("counter=1"));
        }

        // ---- Core entry ------------------------------------------------------------------------------

        [Test]
        public void LoadCore_LoadsCoreNamedAssembly()
        {
            var path = WritePatched("RvtDevHarness.Core", "CoreNamed.dll");
            Assert.That(LoadAndReportName(path, coreEntry: true), Is.EqualTo("RvtDevHarness.Core"));
        }

        [Test]
        public void LoadCore_LoadsCoreStub()
        {
            Assert.That(LoadCoreStubAndProbe(_pristineDll),
                Is.EqualTo("assignable=True;cast=True;kernel=same;contract=" + ProtocolConstants.ContractVersion + ";stopped=True"));
        }

        [TestCase("RvtDevHarness.Shim")]
        [TestCase("rvtdevharness.protocol")]
        public void LoadCore_RefusesShimAndProtocol(string reservedName)
        {
            var path = WritePatched(reservedName, "Benign.dll");
            Assert.Throws<ReservedAssemblyNameException>(() => ImplLoader.LoadCore(path, null));
        }

        // ---- NoInlining load helpers (return plain strings only) -------------------------------------

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string LoadAndReportName(string dll, bool coreEntry)
        {
            using var impl = coreEntry ? ImplLoader.LoadCore(dll, null) : ImplLoader.Load(dll, null);
            return impl.LoadedAssembly.GetName().Name ?? string.Empty;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string LoadBytesInvokePing(byte[] dllBytes, string originalDllPath)
        {
            using var impl = ImplLoader.LoadFromBytes(dllBytes, null, originalDllPath, null);
            var type = impl.LoadedAssembly.GetType(HotTargetTypeName, throwOnError: true)!;
            var instance = Activator.CreateInstance(type)!;
            return (string)type.GetMethod("Ping")!.Invoke(instance, null)!;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string LoadCoreStubAndProbe(string dll)
        {
            using var impl = ImplLoader.LoadCore(dll, null);
            var type = impl.LoadedAssembly.GetType(CoreStubTypeName, throwOnError: true)!;

            var assignable = typeof(IHarnessCore).IsAssignableFrom(type);
            var instance = Activator.CreateInstance(type)!;
            var core = instance as IHarnessCore;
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
    }
}
