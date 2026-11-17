using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// What the kernel remembers about the core it last loaded, persisted as
    /// <c>%LOCALAPPDATA%\RvtDevHarness\core\&lt;revitVersion&gt;\last-core.json</c> so the next Revit
    /// session can bring the same core back without a human step.
    ///
    /// SECURITY: this file is the ONE input that makes the shim load an assembly nobody asked for in
    /// this session, so it records the SHA-256 of the DLL it was written for and
    /// <see cref="CoreHostLogic.RecordMatchesDisk"/> re-verifies that hash before the autoload touches
    /// the file. A file that was swapped, rebuilt, or truncated since the record was written is NOT
    /// autoloaded (the human's <c>rvtharness reload-core</c> is then the only way in) — the record is a
    /// convenience cache, never an authority.
    /// </summary>
    public sealed class LastCoreRecord
    {
        /// <summary>Absolute path of the core DLL that was loaded.</summary>
        public string AssemblyPath { get; set; } = string.Empty;

        /// <summary>Lowercase-hex SHA-256 of that file at the moment it was loaded.</summary>
        public string Sha256 { get; set; } = string.Empty;

        /// <summary>The core's build stamp (freshness canary); null when the assembly carried none.</summary>
        public string? Stamp { get; set; }

        /// <summary>When the record was written (UTC ticks); diagnostic only.</summary>
        public long WrittenUtcTicks { get; set; }

        /// <summary>
        /// Writes the record to <paramref name="path"/> (creating the folder). Throws on I/O failure —
        /// the caller decides whether a failed write is worth more than a log line.
        /// </summary>
        public void Save(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                throw new ArgumentException("A last-core.json path is required.", nameof(path));
            }

            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir!);
            }

            var obj = new Dictionary<string, object?>
            {
                ["assemblyPath"] = AssemblyPath,
                ["sha256"] = Sha256,
                ["stamp"] = Stamp,
                ["writtenUtcTicks"] = WrittenUtcTicks,
            };

            File.WriteAllText(path, JsonCodec.Serialize(obj), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        /// <summary>
        /// Reads the record at <paramref name="path"/>; <c>null</c> when the file is missing, unreadable,
        /// not JSON, or not a JSON object. Never throws: a corrupt cache must degrade to "no autoload",
        /// never to a failed startup.
        /// </summary>
        public static LastCoreRecord? TryLoad(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    return null;
                }

                if (!(JsonCodec.Parse(File.ReadAllText(path)) is Dictionary<string, object?> raw))
                {
                    return null;
                }

                return new LastCoreRecord
                {
                    AssemblyPath = CoreHostLogic.ReadString(raw, "assemblyPath") ?? string.Empty,
                    Sha256 = CoreHostLogic.ReadString(raw, "sha256") ?? string.Empty,
                    Stamp = CoreHostLogic.ReadString(raw, "stamp"),
                    WrittenUtcTicks = CoreHostLogic.ReadLong(raw, "writtenUtcTicks"),
                };
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// The Revit-free half of <c>CoreHost</c> (design §19): where the core's bookkeeping files live, the
    /// SHA-256 re-verification the autoload depends on, the single-<see cref="IHarnessCore"/>-type
    /// discovery, the contract-version check, and the sanitising copy of the core's status bag.
    ///
    /// Deliberately <c>System.*</c> + Protocol only (no Revit, no <c>#if</c>) so it is link-compiled into
    /// <c>tests\RvtDevHarness.Tests.Unit</c> and its security-relevant decisions are dogfooded without
    /// Revit, exactly like <see cref="LoaderNet48"/> / <see cref="RailSnapshot"/> / <see cref="HttpRouting"/>.
    /// Nothing here loads an assembly, runs core code, or touches a rail; it only decides.
    /// </summary>
    public static class CoreHostLogic
    {
        /// <summary>Folder name under <c>%LOCALAPPDATA%</c> shared by every harness artefact.</summary>
        private const string RootFolderName = "RvtDevHarness";

        /// <summary>Name of the autoload record written after every successful core swap.</summary>
        public const string LastCoreFileName = "last-core.json";

        /// <summary>File name <c>install-shim</c> deploys the default core under.</summary>
        public const string DefaultCoreFileName = "RvtDevHarness.Core.dll";

        /// <summary>
        /// <c>&lt;localAppDataRoot&gt;\RvtDevHarness\core\&lt;revitVersion&gt;\last-core.json</c> — the
        /// per-Revit-version autoload record. Separate from the shim install folder on purpose: the
        /// record is session bookkeeping the CLI rewrites often, the install folder is deployed content.
        /// </summary>
        public static string LastCoreFilePath(string localAppDataRoot, string revitVersion) =>
            Path.Combine(localAppDataRoot ?? string.Empty, RootFolderName, "core", revitVersion ?? string.Empty, LastCoreFileName);

        /// <summary>
        /// <c>&lt;localAppDataRoot&gt;\RvtDevHarness\shim\&lt;revitVersion&gt;\RvtDevHarness.Core.dll</c> —
        /// the core <c>install-shim</c> deploys next to the shim, used when there is no usable last-core record.
        /// </summary>
        public static string InstalledDefaultCorePath(string localAppDataRoot, string revitVersion) =>
            Path.Combine(localAppDataRoot ?? string.Empty, RootFolderName, "shim", revitVersion ?? string.Empty, DefaultCoreFileName);

        /// <summary>
        /// Lowercase-hex SHA-256 of <paramref name="path"/>; <c>null</c> when the file is missing or
        /// unreadable. Mirrors <c>ShimApp.SafeOwnHash</c> (net48 has no <c>Convert.ToHexString</c>) and the
        /// CLI's hasher, so the two sides compare like for like. Never throws.
        /// </summary>
        public static string? Sha256OfFile(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    return null;
                }

                using (var sha = SHA256.Create())
                using (var fs = File.OpenRead(path))
                {
                    var hash = sha.ComputeHash(fs);
                    return BitConverter.ToString(hash).Replace("-", string.Empty).ToLowerInvariant();
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// True only when <paramref name="record"/> names a file that still exists AND still hashes to the
        /// recorded SHA-256. <paramref name="reason"/> carries the refusal for the log (empty on success).
        ///
        /// This is the gate on the ONE unattended load path the shim has: without it, anything that could
        /// overwrite the recorded DLL would get its code loaded into Revit at the next start with no human
        /// in the loop. Fails closed on every doubt (no record, no path, missing file, unhashable file,
        /// empty recorded hash, differing hash).
        /// </summary>
        public static bool RecordMatchesDisk(LastCoreRecord? record, out string reason)
        {
            if (record == null)
            {
                reason = "no " + LastCoreFileName + " record";
                return false;
            }

            if (string.IsNullOrEmpty(record.AssemblyPath))
            {
                reason = LastCoreFileName + " records no assemblyPath";
                return false;
            }

            if (!File.Exists(record.AssemblyPath))
            {
                reason = "recorded core '" + record.AssemblyPath + "' no longer exists";
                return false;
            }

            if (string.IsNullOrEmpty(record.Sha256))
            {
                reason = LastCoreFileName + " records no sha256 for '" + record.AssemblyPath + "'";
                return false;
            }

            var actual = Sha256OfFile(record.AssemblyPath);
            if (actual == null)
            {
                reason = "could not hash '" + record.AssemblyPath + "'";
                return false;
            }

            if (!string.Equals(actual, record.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                reason = "sha256 of '" + record.AssemblyPath + "' changed since it was recorded (recorded " +
                    Short(record.Sha256) + ", found " + Short(actual) + ")";
                return false;
            }

            reason = string.Empty;
            return true;
        }

        /// <summary>
        /// The single public, non-abstract, parameterless-constructible <see cref="IHarnessCore"/>
        /// implementation in <paramref name="assembly"/>; <c>null</c> with a message in
        /// <paramref name="problem"/> when there are none or more than one.
        ///
        /// Ambiguity is refused rather than resolved by an ordering rule: "the first type that happens to
        /// come back from reflection" is not something a human can reason about, and the core is harness
        /// code that runs unsandboxed. Assignability is a real type check, which only holds because both
        /// sides bound the SAME <c>RvtDevHarness.Protocol</c> (see <see cref="ProtocolBinderLogic"/>) — a
        /// second Protocol identity shows up here as "found 0 candidates", which is the safe answer.
        /// Never throws: a partially loadable assembly degrades to the types that did load.
        /// </summary>
        public static Type? FindSingleCoreType(Assembly? assembly, out string problem)
        {
            if (assembly == null)
            {
                problem = "no assembly to search";
                return null;
            }

            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = (ex.Types ?? new Type[0]).Where(t => t != null).ToArray()!;
            }
            catch (Exception ex)
            {
                problem = "could not enumerate types in '" + SafeName(assembly) + "': " + ex.Message;
                return null;
            }

            var candidates = new List<Type>();
            foreach (var type in types)
            {
                try
                {
                    if (type == null || !type.IsPublic || type.IsAbstract || type.IsInterface)
                    {
                        continue;
                    }

                    if (!typeof(IHarnessCore).IsAssignableFrom(type))
                    {
                        continue;
                    }

                    if (type.GetConstructor(Type.EmptyTypes) == null)
                    {
                        continue;
                    }

                    candidates.Add(type);
                }
                catch (Exception)
                {
                    // A single unloadable type must not hide the rest.
                }
            }

            if (candidates.Count == 1)
            {
                problem = string.Empty;
                return candidates[0];
            }

            if (candidates.Count == 0)
            {
                problem = "'" + SafeName(assembly) + "' contains no public non-abstract type implementing " +
                    typeof(IHarnessCore).FullName + " with a public parameterless constructor";
                return null;
            }

            problem = "'" + SafeName(assembly) + "' contains " + candidates.Count.ToString(CultureInfo.InvariantCulture) +
                " types implementing " + typeof(IHarnessCore).FullName + "; exactly one is required: " +
                string.Join(", ", candidates.Select(t => t.FullName).ToArray());
            return null;
        }

        /// <summary>
        /// <c>null</c> when <paramref name="coreContractVersion"/> equals the shim's compiled-in
        /// <see cref="ProtocolConstants.ContractVersion"/>; otherwise the exact refusal message the CLI
        /// surfaces (mapped to exit 9). The check exists because Protocol's assembly version is pinned
        /// forever: a mismatched contract would otherwise bind successfully and then fail as a missing
        /// member deep inside a call, instead of here with an actionable instruction.
        /// </summary>
        public static string? CheckContract(int coreContractVersion)
        {
            if (coreContractVersion == ProtocolConstants.ContractVersion)
            {
                return null;
            }

            return "core built against contract v" + coreContractVersion.ToString(CultureInfo.InvariantCulture) +
                ", shim has v" + ProtocolConstants.ContractVersion.ToString(CultureInfo.InvariantCulture) +
                " — reinstall shim";
        }

        /// <summary>
        /// The log line for "unloaded CORE load contexts are still alive after a core swap"; <c>null</c> when
        /// <paramref name="aliveCoreContexts"/> is zero or negative. Requests route only to the current core,
        /// so a pinned old core is retained memory, not stale code; the text says so and points at the open
        /// H1-E3 item without claiming more than live E3-X1 proved (it ruled out the core's app-event
        /// subscription, not the harness as a whole; a reload-core core can pin too; E3-X3 is pending).
        /// Pure: no I/O, no throw, ASCII only.
        /// </summary>
        public static string? CorePinnedMessage(int aliveCoreContexts)
        {
            if (aliveCoreContexts <= 0)
            {
                return null;
            }

            return "CoreHost: " + aliveCoreContexts.ToString(CultureInfo.InvariantCulture) +
                " unloaded CORE load context(s) still alive after the core swap. " +
                "Requests route only to the current core, so a pinned old core is retained memory, not stale code. " +
                "Snippet and impl contexts are not counted here. " +
                "Known open item H1-E3 (docs\\agent-loop-design.md): Revit itself, or another add-in, " +
                "can hold a core that was current during a document event; " +
                "E3-X1 ruled out the core's app-event subscription (E3-X3 pending).";
        }

        /// <summary>
        /// A defensive copy of the core's status bag for <c>ping.coreStatus</c>. The result contains ONLY
        /// fresh <see cref="Dictionary{TKey,TValue}"/>/<see cref="List{T}"/> instances and
        /// string/bool/long/double/int/null leaves — never an instance the core handed over.
        ///
        /// Three reasons this is not just <c>new Dictionary(raw)</c>:
        /// (1) PINNING — on net8 a retained object from the core's collectible load context keeps the OLD
        ///     core's code alive after a swap, which is stale code, not merely memory; the ping payload is
        ///     long-lived enough to matter, so nothing from that graph is kept.
        /// (2) SERIALIZATION — <see cref="JsonCodec"/> throws on a type it cannot write (and on NaN /
        ///     Infinity). A throw here happens on a transport thread while answering <c>ping</c>, i.e. it
        ///     would take out the one call the CLI uses to diagnose the session. Everything unknown is
        ///     flattened to its <c>ToString()</c> instead.
        /// (3) SIZE — <paramref name="maxEntries"/> per container and <paramref name="maxDepth"/> levels
        ///     cap what a buggy core can push into every ping.
        /// Never throws: a core whose enumerator or <c>ToString()</c> blows up yields a partial bag with an
        /// <c>_error</c> entry.
        /// </summary>
        public static Dictionary<string, object?> SanitizeStatus(IDictionary<string, object?>? raw, int maxEntries = 64, int maxDepth = 4)
        {
            var entryLimit = maxEntries < 1 ? 1 : maxEntries;
            var depthLimit = maxDepth < 1 ? 1 : maxDepth;

            var result = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (raw == null)
            {
                return result;
            }

            CopyDictionary(raw, result, entryLimit, depthLimit, depth: 1);
            return result;
        }

        /// <summary>Marker key/element added when a container was cut short by the entry cap.</summary>
        public const string TruncatedMarker = "_truncated";

        /// <summary>Key added when the core's own bag threw while it was being read.</summary>
        public const string ErrorMarker = "_error";

        private static void CopyDictionary(
            IDictionary<string, object?> source,
            Dictionary<string, object?> target,
            int maxEntries,
            int maxDepth,
            int depth)
        {
            try
            {
                var copied = 0;
                foreach (var kvp in source)
                {
                    if (kvp.Key == null)
                    {
                        continue;
                    }

                    if (copied >= maxEntries)
                    {
                        target[TruncatedMarker] = true;
                        return;
                    }

                    target[kvp.Key] = CopyValue(kvp.Value, maxEntries, maxDepth, depth);
                    copied++;
                }
            }
            catch (Exception ex)
            {
                // Partial data plus the reason beats no ping at all.
                target[ErrorMarker] = SafeMessage(ex);
            }
        }

        private static object? CopyValue(object? value, int maxEntries, int maxDepth, int depth)
        {
            switch (value)
            {
                case null:
                    return null;
                case string s:
                    return s;
                case bool b:
                    return b;
                case long l:
                    return l;
                case int i:
                    return i;
                case double d:
                    // JsonCodec refuses NaN/Infinity; flatten rather than let ping fail to encode.
                    return double.IsNaN(d) || double.IsInfinity(d) ? (object)SafeToString(value) : d;
            }

            if (value is IDictionary<string, object?> nested)
            {
                if (depth >= maxDepth)
                {
                    return SafeToString(value);
                }

                var copy = new Dictionary<string, object?>(StringComparer.Ordinal);
                CopyDictionary(nested, copy, maxEntries, maxDepth, depth + 1);
                return copy;
            }

            if (value is IEnumerable enumerable)
            {
                if (depth >= maxDepth)
                {
                    return SafeToString(value);
                }

                var list = new List<object?>();
                try
                {
                    var copied = 0;
                    foreach (var item in enumerable)
                    {
                        if (copied >= maxEntries)
                        {
                            list.Add(TruncatedMarker);
                            break;
                        }

                        list.Add(CopyValue(item, maxEntries, maxDepth, depth + 1));
                        copied++;
                    }
                }
                catch (Exception ex)
                {
                    list.Add(ErrorMarker + ":" + SafeMessage(ex));
                }

                return list;
            }

            return SafeToString(value);
        }

        /// <summary>Reads a string field out of a parsed JSON object (Protocol's own getters are internal to it).</summary>
        internal static string? ReadString(Dictionary<string, object?> raw, string key) =>
            raw.TryGetValue(key, out var value) ? value as string : null;

        /// <summary>Reads a numeric field out of a parsed JSON object; 0 when absent or not a number.</summary>
        internal static long ReadLong(Dictionary<string, object?> raw, string key)
        {
            if (!raw.TryGetValue(key, out var value))
            {
                return 0;
            }

            switch (value)
            {
                case long l: return l;
                case int i: return i;
                case double d: return (long)d;
                default: return 0;
            }
        }

        private static string SafeToString(object? value)
        {
            try
            {
                return value?.ToString() ?? string.Empty;
            }
            catch (Exception ex)
            {
                return "(ToString failed: " + SafeMessage(ex) + ")";
            }
        }

        private static string SafeMessage(Exception ex)
        {
            try
            {
                return ex.Message ?? ex.GetType().Name;
            }
            catch (Exception)
            {
                return "unreadable exception";
            }
        }

        private static string SafeName(Assembly assembly)
        {
            try
            {
                return assembly.GetName().Name ?? assembly.FullName ?? "(unnamed assembly)";
            }
            catch (Exception)
            {
                return "(unnamed assembly)";
            }
        }

        private static string Short(string hash) =>
            string.IsNullOrEmpty(hash) || hash.Length <= 12 ? hash : hash.Substring(0, 12) + "…";
    }
}
