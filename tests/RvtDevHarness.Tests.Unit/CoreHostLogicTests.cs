using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using RvtDevHarness.Protocol;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The Revit-free half of the core host (link-compiled into this project, design §13/§19). These are
    /// security assertions, not conveniences:
    /// <list type="bullet">
    /// <item><see cref="CoreHostLogic.RecordMatchesDisk"/> gates the ONE unattended assembly load the shim
    /// performs — autoload at OnStartup. If it ever returned true for a file whose bytes changed, anything
    /// able to write that path would get code into Revit with no human in the loop.</item>
    /// <item><see cref="CoreHostLogic.FindSingleCoreType"/> must refuse ambiguity rather than pick a
    /// winner: "whichever type reflection returned first" is not reviewable.</item>
    /// <item><see cref="CoreHostLogic.CheckContract"/> must produce the exact operator-facing message the
    /// CLI maps to exit 9.</item>
    /// <item><see cref="CoreHostLogic.SanitizeStatus"/> must never hand a core's own object out into a
    /// long-lived ping payload (net8 pinning = stale code), and must never leave behind a value
    /// <see cref="JsonCodec"/> would refuse to serialize — that throw would happen while answering the one
    /// call a human uses to diagnose the session.</item>
    /// </list>
    /// </summary>
    [TestFixture]
    public class CoreHostLogicTests
    {
        private string _scratch = string.Empty;

        [SetUp]
        public void SetUp()
        {
            _scratch = Path.Combine(Path.GetTempPath(), "RvtDevHarnessCoreHostTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_scratch);
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                if (Directory.Exists(_scratch))
                {
                    Directory.Delete(_scratch, recursive: true);
                }
            }
            catch (IOException)
            {
                // A LoadFile'd copy stays locked for the life of the process; leaking a temp folder is
                // not worth failing a test over.
            }
            catch (UnauthorizedAccessException)
            {
                // as above
            }
        }

        // ---------------------------------------------------------------- paths

        [Test]
        public void LastCoreFilePath_IsPerRevitVersionUnderTheCoreFolder()
        {
            var path = CoreHostLogic.LastCoreFilePath(@"C:\Users\x\AppData\Local", "2024");

            Assert.That(path, Is.EqualTo(@"C:\Users\x\AppData\Local\RvtDevHarness\core\2024\last-core.json"));
        }

        [Test]
        public void InstalledDefaultCorePath_SitsNextToTheInstalledShim()
        {
            var path = CoreHostLogic.InstalledDefaultCorePath(@"C:\Users\x\AppData\Local", "2025");

            Assert.That(path, Is.EqualTo(@"C:\Users\x\AppData\Local\RvtDevHarness\shim\2025\RvtDevHarness.Core.dll"));
        }

        // ---------------------------------------------------------------- last-core.json

        [Test]
        public void LastCoreRecord_RoundTripsThroughDisk()
        {
            var dll = WriteFile("Core.dll", "core bytes");
            var path = Path.Combine(_scratch, "last-core.json");

            var saved = new LastCoreRecord
            {
                AssemblyPath = dll,
                Sha256 = CoreHostLogic.Sha256OfFile(dll)!,
                Stamp = "stamp-42",
                WrittenUtcTicks = 638_000_000_000_000_000L,
            };
            saved.Save(path);

            var loaded = LastCoreRecord.TryLoad(path);

            Assert.That(loaded, Is.Not.Null);
            Assert.That(loaded!.AssemblyPath, Is.EqualTo(saved.AssemblyPath));
            Assert.That(loaded.Sha256, Is.EqualTo(saved.Sha256));
            Assert.That(loaded.Stamp, Is.EqualTo("stamp-42"));
            Assert.That(loaded.WrittenUtcTicks, Is.EqualTo(saved.WrittenUtcTicks));
        }

        [Test]
        public void LastCoreRecord_Save_CreatesMissingDirectories()
        {
            var path = Path.Combine(_scratch, "core", "2024", "last-core.json");

            new LastCoreRecord { AssemblyPath = @"C:\x\Core.dll", Sha256 = "abc" }.Save(path);

            Assert.That(File.Exists(path), Is.True);
        }

        [Test]
        public void LastCoreRecord_TryLoad_ReturnsNullForAMissingFile()
        {
            Assert.That(LastCoreRecord.TryLoad(Path.Combine(_scratch, "nope.json")), Is.Null);
        }

        [TestCase("")]
        [TestCase("{not json")]
        [TestCase("[1,2,3]")]
        [TestCase("\"a string\"")]
        public void LastCoreRecord_TryLoad_ReturnsNullForACorruptFile(string content)
        {
            var path = WriteFile("last-core.json", content);

            Assert.That(LastCoreRecord.TryLoad(path), Is.Null);
        }

        // ---------------------------------------------------------------- hash verification

        [Test]
        public void Sha256OfFile_IsLowercaseHex_AndNullForAMissingFile()
        {
            var file = WriteFile("payload.bin", "hello");

            var hash = CoreHostLogic.Sha256OfFile(file);

            Assert.That(hash, Is.Not.Null);
            Assert.That(hash!.Length, Is.EqualTo(64));
            Assert.That(hash, Is.EqualTo(hash.ToLowerInvariant()));
            Assert.That(CoreHostLogic.Sha256OfFile(Path.Combine(_scratch, "absent.bin")), Is.Null);
        }

        [Test]
        public void RecordMatchesDisk_TrueOnlyWhenTheFileStillHashesTheSame()
        {
            var dll = WriteFile("Core.dll", "v1");
            var record = new LastCoreRecord { AssemblyPath = dll, Sha256 = CoreHostLogic.Sha256OfFile(dll)! };

            Assert.That(CoreHostLogic.RecordMatchesDisk(record, out var reason), Is.True, reason);
            Assert.That(reason, Is.Empty);
        }

        [Test]
        public void RecordMatchesDisk_FalseWhenTheFileWasRebuiltUnderTheRecordedPath()
        {
            // The attack this closes: the record names a path whose CONTENT changed since a human
            // approved it. Same path, same length even — different bytes must not autoload.
            var dll = WriteFile("Core.dll", "v1");
            var record = new LastCoreRecord { AssemblyPath = dll, Sha256 = CoreHostLogic.Sha256OfFile(dll)! };

            File.WriteAllText(dll, "v2");

            Assert.That(CoreHostLogic.RecordMatchesDisk(record, out var reason), Is.False);
            Assert.That(reason, Does.Contain("changed since it was recorded"));
        }

        [Test]
        public void RecordMatchesDisk_FalseWhenTheRecordedFileIsGone()
        {
            var record = new LastCoreRecord
            {
                AssemblyPath = Path.Combine(_scratch, "gone.dll"),
                Sha256 = new string('a', 64),
            };

            Assert.That(CoreHostLogic.RecordMatchesDisk(record, out var reason), Is.False);
            Assert.That(reason, Does.Contain("no longer exists"));
        }

        [Test]
        public void RecordMatchesDisk_FailsClosedForNullEmptyAndUnhashedRecords()
        {
            Assert.That(CoreHostLogic.RecordMatchesDisk(null, out var noRecord), Is.False);
            Assert.That(noRecord, Is.Not.Empty);

            Assert.That(CoreHostLogic.RecordMatchesDisk(new LastCoreRecord(), out var noPath), Is.False);
            Assert.That(noPath, Does.Contain("assemblyPath"));

            var dll = WriteFile("Core.dll", "v1");
            Assert.That(
                CoreHostLogic.RecordMatchesDisk(new LastCoreRecord { AssemblyPath = dll, Sha256 = string.Empty }, out var noHash),
                Is.False);
            Assert.That(noHash, Does.Contain("sha256"));
        }

        // ---------------------------------------------------------------- core type discovery

        [Test]
        public void FindSingleCoreType_FindsTheOneIHarnessCoreInAHotLoadedAssembly()
        {
            // LoadFile of a copy OUTSIDE the test bin: the copy's RvtDevHarness.Protocol reference still
            // binds to this process's already-loaded Protocol, which is the whole reason a real
            // IsAssignableFrom check works across the hot-load boundary. A second Protocol identity would
            // show up here as "found 0 candidates" — the safe answer, and a failing test.
            var srcDll = Path.Combine(AppContext.BaseDirectory, "RvtDevHarness.Tests.HotLoadTarget.dll");
            Assert.That(File.Exists(srcDll), Is.True, $"Hot-load target DLL not found in test bin: {srcDll}");

            var target = Path.Combine(_scratch, Path.GetFileName(srcDll));
            File.Copy(srcDll, target, overwrite: true);

            var assembly = Assembly.LoadFile(target);

            var type = CoreHostLogic.FindSingleCoreType(assembly, out var problem);

            Assert.That(type, Is.Not.Null, problem);
            Assert.That(type!.FullName, Is.EqualTo("RvtDevHarness.Tests.HotLoadTarget.CoreTargetStub"));
            Assert.That(problem, Is.Empty);
            Assert.That(typeof(IHarnessCore).IsAssignableFrom(type), Is.True);
        }

        [Test]
        public void FindSingleCoreType_RefusesAnAssemblyWithNoCoreType()
        {
            var type = CoreHostLogic.FindSingleCoreType(typeof(object).Assembly, out var problem);

            Assert.That(type, Is.Null);
            Assert.That(problem, Does.Contain("no public non-abstract type implementing"));
            Assert.That(problem, Does.Contain(typeof(IHarnessCore).FullName!));
        }

        [Test]
        public void FindSingleCoreType_RefusesANullAssembly()
        {
            Assert.That(CoreHostLogic.FindSingleCoreType(null, out var problem), Is.Null);
            Assert.That(problem, Is.Not.Empty);
        }

        // ---------------------------------------------------------------- contract check

        [Test]
        public void CheckContract_AcceptsOnlyTheShimsOwnContractVersion()
        {
            Assert.That(CoreHostLogic.CheckContract(ProtocolConstants.ContractVersion), Is.Null);
        }

        [Test]
        public void CheckContract_ProducesTheExactOperatorFacingMessage()
        {
            var coreVersion = ProtocolConstants.ContractVersion + 1;

            var message = CoreHostLogic.CheckContract(coreVersion);

            Assert.That(message, Is.EqualTo(
                "core built against contract v" + coreVersion +
                ", shim has v" + ProtocolConstants.ContractVersion +
                " \u2014 reinstall shim"));
        }

        [Test]
        public void CheckContract_RefusesAZeroOrNegativeContractVersion()
        {
            Assert.That(CoreHostLogic.CheckContract(0), Is.Not.Null);
            Assert.That(CoreHostLogic.CheckContract(-1), Is.Not.Null);
        }

        // ---------------------------------------------------------------- pinned-core message (WP-1.15)

        [TestCase(0)]
        [TestCase(-1)]
        public void CorePinnedMessage_ZeroOrNegative_IsNull(int count)
        {
            Assert.That(CoreHostLogic.CorePinnedMessage(count), Is.Null);
        }

        [TestCase(1)]
        [TestCase(7)]
        public void CorePinnedMessage_Positive_NamesCoreOnly_AndIsNotStaleCodeClaim(int count)
        {
            var message = CoreHostLogic.CorePinnedMessage(count);

            Assert.That(message, Is.Not.Null);
            Assert.That(message, Does.Contain(count + " unloaded CORE load context(s)"));
            Assert.That(message, Does.Contain("CORE"));
            Assert.That(message, Does.Contain("retained memory"));
            Assert.That(message, Does.Contain("H1-E3"));
            Assert.That(message, Does.Contain("not stale code"));
            Assert.That(message, Does.Not.Contain("stale code risk"));
            Assert.That(message, Does.Not.Contain("stale harness code"));
            Assert.That(message, Does.Contain("Snippet and impl contexts are not counted here"));
        }

        [TestCase(1)]
        [TestCase(7)]
        public void CorePinnedMessage_DoesNotOverclaimTheHolderOrTheCore(int count)
        {
            var message = CoreHostLogic.CorePinnedMessage(count);

            Assert.That(message, Is.Not.Null);
            // A reload-core core pinned too (E3-X1 variant V2), so it is not only the startup core.
            Assert.That(message, Does.Not.Contain("startup core"));
            // E3-X3 is still pending, so the message must not tell the operator the harness is cleared.
            Assert.That(message, Does.Not.Contain("no reference to release"));
            Assert.That(message, Does.Contain("a core that was current during a document event"));
            // E3-X1 ruled out one candidate (the core's app-event subscription); it did not clear the harness.
            Assert.That(message, Does.Contain("E3-X1 ruled out the core's app-event subscription (E3-X3 pending)"));
            Assert.That(message, Does.Not.Contain("found no harness-side holder"));
        }

        [Test]
        public void CorePinnedMessage_IsAsciiOnly()
        {
            foreach (var ch in CoreHostLogic.CorePinnedMessage(3)!)
            {
                Assert.That((int)ch, Is.LessThan(128), "ASCII only: '" + ch + "'");
            }
        }

        // Source pins: how CoreHost USES the count (the live R25 behaviour needs a human, section 7.5).

        [Test]
        public void CoreHost_CountsCoreContextsOnly()
        {
            var text = RepoSource.ReadShim("CoreHost.cs");

            Assert.That(RepoSource.Count(text, @"LoaderAlc\.CountAliveUnloadedCoreContexts\(\)"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(text, @"LoaderAlc\.CountAliveUnloadedContexts"), Is.EqualTo(0),
                "CoreHost must never read the total (it includes snippet/impl contexts)");
            Assert.That(RepoSource.Count(text, @"CoreHostLogic\.CorePinnedMessage\(alcLeaks\)"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(text, @"stale code risk"), Is.EqualTo(0));
            Assert.That(RepoSource.Count(text, @"unloaded load context\(s\)"), Is.EqualTo(0));
        }

        [Test]
        public void CoreHost_CoreOnlyCountReachesEveryConsumer()
        {
            var text = RepoSource.ReadShim("CoreHost.cs");

            // The helper returns the core-only counter result unchanged (no arithmetic on it).
            Assert.That(RepoSource.Count(text, @"return LoaderAlc\.CountAliveUnloadedCoreContexts\(\);"), Is.EqualTo(1));
            // The count is stored, reported in the reload summary and returned in the response as-is.
            Assert.That(RepoSource.Count(text, @"_alcLeaks = alcLeaks;"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(text, @"\[""alcLeaks""\] = \(long\)alcLeaks,"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(text, @"AlcLeaks = alcLeaks,"), Is.EqualTo(1));
        }

        [Test]
        public void CoreHost_StatusConsumer_ReadsTheStoredCount()
        {
            // The fifth consumer: status/ping.coreAlcLeaks reads CoreHost.AlcLeaks, which returns the stored count.
            var coreHost = RepoSource.ReadShim("CoreHost.cs");
            var shimApp = RepoSource.ReadShim("ShimApp.cs");

            Assert.That(RepoSource.Count(coreHost, @"get \{ lock \(_gate\) \{ return _alcLeaks; \} \}"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(shimApp, @"CoreAlcLeaks = _coreHost\?\.AlcLeaks \?\? 0,"), Is.EqualTo(1));
        }

        [Test]
        public void CoreHost_AlcLeaksSummary_SaysCoreContextsOnly()
        {
            var text = RepoSource.ReadShim("CoreHost.cs");

            Assert.That(
                RepoSource.Count(text, @"Alive-but-unloaded CORE load contexts measured after the last swap \(net8 only; 0 on net48\)"),
                Is.EqualTo(1));
        }

        [Test]
        public void CoreHost_CountsAfterTheOldCoreIsDisposed_ThenBuildsTheMessage()
        {
            var text = RepoSource.ReadShim("CoreHost.cs");

            var dispose = text.IndexOf(@"DisposeQuietly(oldImpl, ""previous core"")", StringComparison.Ordinal);
            var count = text.IndexOf("var alcLeaks = CountAliveUnloadedCoreContexts();", StringComparison.Ordinal);
            var message = text.IndexOf("CorePinnedMessage(", StringComparison.Ordinal);

            Assert.That(dispose, Is.GreaterThanOrEqualTo(0));
            Assert.That(count, Is.GreaterThan(dispose), "the count must come AFTER the old context is disposed");
            Assert.That(message, Is.GreaterThan(count));
        }

        [Test]
        public void CoreHost_LogsTheMessageItBuilt()
        {
            var text = RepoSource.ReadShim("CoreHost.cs");

            Assert.That(
                RepoSource.Count(text, @"var pinned = CoreHostLogic\.CorePinnedMessage\(alcLeaks\);\s*if \(pinned != null\)\s*\{\s*SafeError\(pinned, null\);"),
                Is.EqualTo(1));
        }

        [Test]
        public void ImplLoader_TagsOnlyTheCoreEntryAsCore()
        {
            var text = RepoSource.ReadShim("ImplLoader.cs");

            Assert.That(RepoSource.Count(text, @"new LoaderAlc\(dllPath, log, coreEntry\)"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(text, @"coreEntry \? \(Func<int>\)LoaderAlc\.CountAliveUnloadedCoreContexts"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(text, @"new LoaderAlc\(dllBytes, pdbBytes, originalDllPath, log\)"), Is.EqualTo(1),
                "replay is never tagged core");
        }

        [Test]
        public void LoaderAlc_HasOneTaggingPoint()
        {
            var text = RepoSource.ReadShim("LoaderAlc.cs");

            Assert.That(RepoSource.Count(text, @"_isCore \? UnloadedCoreContexts : UnloadedContexts"), Is.EqualTo(1));
        }

        [Test]
        public void ContractVersion_StaysThree()
        {
            // The WP-1.15 spec names HarnessContract.cs, but the constant lives in Protocol\Messages.cs.
            var text = File.ReadAllText(Path.Combine(RepoSource.RepoRoot, "src", "RvtDevHarness.Protocol", "Messages.cs"));

            Assert.That(RepoSource.Count(text, @"ContractVersion\s*=\s*3\b"), Is.EqualTo(1));
        }

        // ---------------------------------------------------------------- status sanitising

        [Test]
        public void SanitizeStatus_ReturnsAnEmptyBagForNull()
        {
            Assert.That(CoreHostLogic.SanitizeStatus(null), Is.Empty);
        }

        [Test]
        public void SanitizeStatus_CopiesNestedContainersRatherThanReferencingThem()
        {
            var innerList = new List<object?> { 1L, "two", null };
            var innerDict = new Dictionary<string, object?> { ["deep"] = innerList };
            var raw = new Dictionary<string, object?> { ["nested"] = innerDict, ["flag"] = true };

            var copy = CoreHostLogic.SanitizeStatus(raw);

            Assert.That(copy, Is.Not.SameAs(raw));
            Assert.That(copy["flag"], Is.EqualTo(true));

            var copiedDict = copy["nested"] as Dictionary<string, object?>;
            Assert.That(copiedDict, Is.Not.Null);
            Assert.That(copiedDict, Is.Not.SameAs(innerDict));

            var copiedList = copiedDict!["deep"] as List<object?>;
            Assert.That(copiedList, Is.Not.Null);
            Assert.That(copiedList, Is.Not.SameAs(innerList));
            Assert.That(copiedList, Is.EqualTo(new List<object?> { 1L, "two", null }));

            // Mutating the core's originals afterwards must not change what the kernel kept.
            innerList.Add("late");
            innerDict["added"] = "late";
            Assert.That(copiedList!.Count, Is.EqualTo(3));
            Assert.That(copiedDict.ContainsKey("added"), Is.False);
        }

        [Test]
        public void SanitizeStatus_FlattensTypesJsonCodecCannotSerialize()
        {
            var raw = new Dictionary<string, object?>
            {
                ["guid"] = Guid.Empty,
                ["when"] = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
                ["nan"] = double.NaN,
                ["infinity"] = double.PositiveInfinity,
                ["kept"] = 3.5d,
            };

            var copy = CoreHostLogic.SanitizeStatus(raw);

            Assert.That(copy["guid"], Is.InstanceOf<string>());
            Assert.That(copy["when"], Is.InstanceOf<string>());
            Assert.That(copy["nan"], Is.InstanceOf<string>());
            Assert.That(copy["infinity"], Is.InstanceOf<string>());
            Assert.That(copy["kept"], Is.EqualTo(3.5d));

            // The property that actually matters: ping can always encode the result.
            Assert.DoesNotThrow(() => JsonCodec.Serialize(copy));
        }

        [Test]
        public void SanitizeStatus_TruncatesWideContainers()
        {
            var raw = new Dictionary<string, object?>();
            for (var i = 0; i < 200; i++)
            {
                raw["k" + i] = (long)i;
            }
            raw["list"] = BuildList(200);

            var copy = CoreHostLogic.SanitizeStatus(raw, maxEntries: 8);

            Assert.That(copy.Count, Is.LessThanOrEqualTo(9), "8 entries plus the truncation marker");
            Assert.That(copy.ContainsKey(CoreHostLogic.TruncatedMarker), Is.True);
            Assert.DoesNotThrow(() => JsonCodec.Serialize(copy));
        }

        [Test]
        public void SanitizeStatus_TruncatesLongLists()
        {
            var raw = new Dictionary<string, object?> { ["list"] = BuildList(50) };

            var copy = CoreHostLogic.SanitizeStatus(raw, maxEntries: 5);

            var list = copy["list"] as List<object?>;
            Assert.That(list, Is.Not.Null);
            Assert.That(list!.Count, Is.EqualTo(6), "5 items plus the truncation marker");
            Assert.That(list[5], Is.EqualTo(CoreHostLogic.TruncatedMarker));
        }

        [Test]
        public void SanitizeStatus_StopsRecursingAtTheDepthLimit()
        {
            // A core that hands over a deeply nested (or self-referential) bag must not send the kernel
            // into unbounded recursion on a transport thread.
            var root = new Dictionary<string, object?>();
            root["self"] = root;

            var copy = CoreHostLogic.SanitizeStatus(root, maxEntries: 8, maxDepth: 3);

            Assert.DoesNotThrow(() => JsonCodec.Serialize(copy));

            var level1 = copy["self"] as Dictionary<string, object?>;
            var level2 = level1?["self"] as Dictionary<string, object?>;
            Assert.That(level1, Is.Not.Null);
            Assert.That(level2, Is.Not.Null);
            Assert.That(level2!["self"], Is.InstanceOf<string>(), "the fourth level must be flattened, not recursed");
        }

        [Test]
        public void SanitizeStatus_SurvivesAThrowingEnumeratorAndReportsIt()
        {
            var copy = CoreHostLogic.SanitizeStatus(new ThrowingDictionary());

            Assert.That(copy.ContainsKey(CoreHostLogic.ErrorMarker), Is.True);
            Assert.That(copy[CoreHostLogic.ErrorMarker], Is.EqualTo("status enumeration exploded"));
            Assert.DoesNotThrow(() => JsonCodec.Serialize(copy));
        }

        [Test]
        public void SanitizeStatus_SurvivesAThrowingToString()
        {
            var copy = CoreHostLogic.SanitizeStatus(new Dictionary<string, object?> { ["bad"] = new ThrowingToString() });

            Assert.That(copy["bad"], Is.InstanceOf<string>());
            Assert.That((string)copy["bad"]!, Does.Contain("ToString failed"));
            Assert.DoesNotThrow(() => JsonCodec.Serialize(copy));
        }

        // ---------------------------------------------------------------- helpers

        private string WriteFile(string name, string content)
        {
            var path = Path.Combine(_scratch, name);
            File.WriteAllText(path, content);
            return path;
        }

        private static List<object?> BuildList(int count)
        {
            var list = new List<object?>();
            for (var i = 0; i < count; i++)
            {
                list.Add("item" + i);
            }
            return list;
        }

        /// <summary>A status bag whose enumerator throws, standing in for a buggy or hostile core.</summary>
        private sealed class ThrowingDictionary : IDictionary<string, object?>
        {
            public IEnumerator<KeyValuePair<string, object?>> GetEnumerator()
                => throw new InvalidOperationException("status enumeration exploded");

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

            public object? this[string key]
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public ICollection<string> Keys => throw new NotSupportedException();
            public ICollection<object?> Values => throw new NotSupportedException();
            public int Count => throw new NotSupportedException();
            public bool IsReadOnly => true;

            public void Add(string key, object? value) => throw new NotSupportedException();
            public void Add(KeyValuePair<string, object?> item) => throw new NotSupportedException();
            public void Clear() => throw new NotSupportedException();
            public bool Contains(KeyValuePair<string, object?> item) => throw new NotSupportedException();
            public bool ContainsKey(string key) => throw new NotSupportedException();
            public void CopyTo(KeyValuePair<string, object?>[] array, int arrayIndex) => throw new NotSupportedException();
            public bool Remove(string key) => throw new NotSupportedException();
            public bool Remove(KeyValuePair<string, object?> item) => throw new NotSupportedException();
            public bool TryGetValue(string key, out object? value) => throw new NotSupportedException();
        }

        /// <summary>A value whose <see cref="object.ToString"/> throws — the last resort must still hold.</summary>
        private sealed class ThrowingToString
        {
            public override string ToString() => throw new InvalidOperationException("no string for you");
        }
    }
}
