using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Per-invocation net48 impl loader (design doc §7). Adapts the blueprint's
    /// <c>AssemLoader</c> temp-copy + <see cref="Assembly.LoadFile(string)"/> mechanism, with the
    /// harness hygiene fixes: a resolve handler SCOPED to this run's temp folder only, hooked in the
    /// constructor and unhooked in <see cref="Dispose"/> (finally-safe); no write-back; no dialogs.
    ///
    /// Deliberately Revit-free so it can be link-compiled into the net8 unit-test project and exercised
    /// without Revit (the FamilyDiff link-compile pattern). Logging is an injected delegate rather than a
    /// direct dependency for the same reason; the shim passes a <see cref="ShimLog"/>-backed one, tests
    /// pass null.
    ///
    /// One deliberate exception to "scoped to this run": the resolve handler answers the simple name
    /// <c>RvtDevHarness.Protocol</c> with the shim's ALREADY-LOADED copy (see
    /// <see cref="ProtocolBinderLogic"/>) instead of deferring, because a LoadFile'd assembly cannot bind it
    /// any other way. A long-lived holder (the core host, whose loader must outlive the load) calls
    /// <see cref="DetachResolveHook"/> right after the load so the per-run handler never lingers to hijack a
    /// later impl's resolution; the session-wide <c>ProtocolBinder</c> keeps answering for Protocol.
    /// </summary>
    public sealed class LoaderNet48 : IDisposable
    {
        /// <summary>Env var the shim sets to this run's temp dir (design §8; covers empty Assembly.Location).</summary>
        public const string ImplDirEnvVar = "HOTRELOAD_IMPL_DIR";

        /// <summary>
        /// Assembly-name prefixes (case-insensitive) NEVER copied to the temp folder and NEVER answered by
        /// the scoped resolve handler — they must unify against the default load context so Revit API,
        /// Serilog, and the shim/protocol types are the same types on both sides of the boundary (design §8).
        /// </summary>
        public static readonly string[] ExclusionPrefixes =
        {
            "RevitAPI",
            "AdWindows",
            "UIFramework",
            "Serilog",
            "RvtDevHarness.Shim",
            "RvtDevHarness.Protocol",
        };

        private readonly Action<string, Exception?>? _log;
        private readonly ResolveEventHandler _resolveHandler;
        private readonly string? _priorImplDir;
        private bool _disposed;

        /// <summary>The unique per-run temp folder the impl + its (non-excluded) siblings were copied to.</summary>
        public string TempDir { get; }

        /// <summary>The loaded impl assembly (the copy in <see cref="TempDir"/>).</summary>
        public Assembly LoadedAssembly { get; }

        /// <summary>
        /// The IL bytes that were loaded, read once from the temp copy BEFORE the LoadFile (so no file
        /// lock is involved) or supplied directly on the from-bytes path. Retained so a previewed change
        /// can be replayed from exactly the code that ran. Never null after a successful construction.
        /// </summary>
        public byte[] DllBytes { get; } = new byte[0];

        /// <summary>The matching PDB bytes when one was present/supplied; null otherwise.</summary>
        public byte[]? PdbBytes { get; }

        /// <summary>True while this run's scoped resolve handler is hooked; observable for tests.</summary>
        public bool IsResolveHooked { get; private set; }

        /// <summary>
        /// Copies the target DLL (+ its .pdb + non-excluded sibling *.dll) into a fresh temp folder,
        /// hooks the scoped resolve handler, sets <see cref="ImplDirEnvVar"/>, and LoadFile-loads the copy.
        /// Throws if the target does not exist or cannot be loaded (the caller maps this to a load-failed error).
        /// </summary>
        public LoaderNet48(string targetDllPath, Action<string, Exception?>? log = null)
        {
            if (string.IsNullOrEmpty(targetDllPath)) throw new ArgumentException("Target DLL path is required.", nameof(targetDllPath));
            if (!File.Exists(targetDllPath)) throw new FileNotFoundException("Impl assembly not found.", targetDllPath);

            _log = log;

            TempDir = NewTempDir();
            Directory.CreateDirectory(TempDir);

            var copyList = ComputeCopyList(targetDllPath);
            foreach (var src in copyList)
            {
                var dest = Path.Combine(TempDir, Path.GetFileName(src));
                File.Copy(src, dest, overwrite: true);
            }

            // Scope the env var and the resolve handler BEFORE loading so the impl's dependencies resolve
            // out of this run's temp folder during the LoadFile.
            _priorImplDir = Environment.GetEnvironmentVariable(ImplDirEnvVar);
            Environment.SetEnvironmentVariable(ImplDirEnvVar, TempDir);

            _resolveHandler = ResolveFromTemp;
            AppDomain.CurrentDomain.AssemblyResolve += _resolveHandler;
            IsResolveHooked = true;

            try
            {
                var copiedTarget = Path.Combine(TempDir, Path.GetFileName(targetDllPath));

                // Read the retained bytes BEFORE the LoadFile: afterwards the copy is locked by the load
                // (net48 cannot unload), and these bytes are what a later human-accepted replay re-loads.
                DllBytes = File.ReadAllBytes(copiedTarget);
                var copiedPdb = Path.Combine(TempDir, Path.GetFileNameWithoutExtension(copiedTarget) + ".pdb");
                if (File.Exists(copiedPdb))
                {
                    PdbBytes = File.ReadAllBytes(copiedPdb);
                }

                LoadedAssembly = Assembly.LoadFile(copiedTarget);
            }
            catch
            {
                // Undo the hook/env/temp side effects before propagating the load failure.
                Dispose();
                throw;
            }
        }

        /// <summary>
        /// The from-bytes load path (change-preview replay, design §2/§9): writes <paramref name="dllBytes"/>
        /// (and <paramref name="pdbBytes"/> when supplied) into a FRESH temp folder under the same temp root
        /// as the path-based constructor and LoadFile-loads that copy, with the same scoped resolve handler,
        /// the same exclusion rules and the same <see cref="ImplDirEnvVar"/> scoping.
        ///
        /// <paramref name="originalDllPath"/> is never read from disk — it only supplies the file name, so
        /// the replayed assembly keeps the identity it had when it was previewed. No sibling dependencies
        /// are copied: a CLI-generated snippet assembly references only the Revit API + the BCL, both of
        /// which are excluded from the temp folder anyway and must unify against the default context.
        /// </summary>
        public LoaderNet48(byte[] dllBytes, byte[]? pdbBytes, string originalDllPath, Action<string, Exception?>? log = null)
        {
            if (dllBytes == null || dllBytes.Length == 0)
            {
                throw new ArgumentException("Impl assembly bytes are required.", nameof(dllBytes));
            }

            _log = log;

            TempDir = NewTempDir();
            Directory.CreateDirectory(TempDir);

            var copiedTarget = Path.Combine(TempDir, FileNameFor(originalDllPath));
            File.WriteAllBytes(copiedTarget, dllBytes);
            DllBytes = dllBytes;

            if (pdbBytes != null && pdbBytes.Length > 0)
            {
                File.WriteAllBytes(Path.Combine(TempDir, Path.GetFileNameWithoutExtension(copiedTarget) + ".pdb"), pdbBytes);
                PdbBytes = pdbBytes;
            }

            _priorImplDir = Environment.GetEnvironmentVariable(ImplDirEnvVar);
            Environment.SetEnvironmentVariable(ImplDirEnvVar, TempDir);

            _resolveHandler = ResolveFromTemp;
            AppDomain.CurrentDomain.AssemblyResolve += _resolveHandler;
            IsResolveHooked = true;

            try
            {
                LoadedAssembly = Assembly.LoadFile(copiedTarget);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private static string NewTempDir() =>
            Path.Combine(Path.GetTempPath(), "RvtDevHarness", "run-" + Guid.NewGuid().ToString("N").Substring(0, 8));

        /// <summary>
        /// The file name to write the retained bytes under. Deliberately takes only the LEAF name of
        /// <paramref name="originalDllPath"/> (never its directory, so nothing can be written outside the
        /// fresh temp folder) and falls back to a fixed name when it is empty or not a <c>.dll</c>.
        /// </summary>
        private static string FileNameFor(string originalDllPath)
        {
            const string Fallback = "rvtharness-impl.dll";

            if (string.IsNullOrEmpty(originalDllPath))
            {
                return Fallback;
            }

            string leaf;
            try
            {
                leaf = Path.GetFileName(originalDllPath);
            }
            catch
            {
                return Fallback;
            }

            if (string.IsNullOrEmpty(leaf) ||
                !leaf.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                leaf.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                return Fallback;
            }

            return leaf;
        }

        /// <summary>
        /// True if <paramref name="fileNameOrSimpleName"/> starts with any exclusion prefix (case-insensitive).
        /// Accepts every form the resolvers pass: a bare simple name (<c>RvtDevHarness.Shim</c>), a file name
        /// (<c>x.dll</c>/<c>x.exe</c>), a full path with either separator, or an assembly display name
        /// (<c>x, Version=...</c>). It is reduced to the simple name by hand — never via
        /// <see cref="Path.GetFileNameWithoutExtension"/>, which cuts a dotted simple name at its last dot.
        /// </summary>
        public static bool IsExcluded(string fileNameOrSimpleName)
        {
            if (string.IsNullOrEmpty(fileNameOrSimpleName)) return false;
            var name = fileNameOrSimpleName;

            // Directory first (a path may contain a comma), then the display-name tail.
            var sep = name.LastIndexOfAny(new[] { '\\', '/' });
            if (sep >= 0) name = name.Substring(sep + 1);

            var comma = name.IndexOf(',');
            if (comma >= 0) name = name.Substring(0, comma);

            name = name.TrimEnd(' ', '.');
            if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                name = name.Substring(0, name.Length - 4);
            }
            name = name.TrimEnd(' ', '.');

            foreach (var prefix in ExclusionPrefixes)
            {
                if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Pure helper: the set of SOURCE file paths to copy for <paramref name="targetDllPath"/> — the
        /// target itself, its <c>.pdb</c> if present, and every sibling <c>*.dll</c> whose name does not
        /// start with an exclusion prefix. Independently unit-testable (no side effects).
        /// </summary>
        public static List<string> ComputeCopyList(string targetDllPath)
        {
            var result = new List<string>();
            var full = Path.GetFullPath(targetDllPath);
            var dir = Path.GetDirectoryName(full) ?? string.Empty;
            var targetName = Path.GetFileName(full);

            result.Add(full);

            var pdb = Path.Combine(dir, Path.GetFileNameWithoutExtension(full) + ".pdb");
            if (File.Exists(pdb))
            {
                result.Add(pdb);
            }

            if (Directory.Exists(dir))
            {
                foreach (var dll in Directory.GetFiles(dir, "*.dll"))
                {
                    var name = Path.GetFileName(dll);
                    if (string.Equals(name, targetName, StringComparison.OrdinalIgnoreCase))
                    {
                        continue; // target already added
                    }
                    if (IsExcluded(name))
                    {
                        continue;
                    }
                    result.Add(dll);
                }
            }

            return result;
        }

        private Assembly? ResolveFromTemp(object? sender, ResolveEventArgs args)
        {
            var simpleName = new AssemblyName(args.Name).Name;
            if (string.IsNullOrEmpty(simpleName))
            {
                return null;
            }

            // RvtDevHarness.Protocol is the ONE excluded name we answer EXPLICITLY rather than deferring:
            // a LoadFile'd assembly probes only the default context (Revit's dir + GAC), and Protocol.dll
            // lives in the shim install folder, on neither path. Handing back the already-loaded copy (never
            // a second LoadFile, which would mint a second identity) is what unifies IHarnessCore/IHarnessKernel
            // across the boundary. It stays in ExclusionPrefixes so ComputeCopyList never copies it.
            var protocol = ProtocolBinderLogic.Resolve(simpleName);
            if (protocol != null)
            {
                return protocol;
            }

            // Never answer for the other excluded names (incl. RvtDevHarness.Shim, which must stay
            // unresolvable): defer to default resolution so those types unify.
            if (IsExcluded(simpleName))
            {
                return null;
            }

            foreach (var ext in new[] { ".dll", ".exe" })
            {
                var candidate = Path.Combine(TempDir, simpleName + ext);
                if (File.Exists(candidate))
                {
                    try
                    {
                        return Assembly.LoadFile(candidate);
                    }
                    catch (Exception ex)
                    {
                        _log?.Invoke("LoaderNet48: failed to resolve '" + simpleName + "' from temp folder.", ex);
                        return null;
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// Unhooks this run's scoped resolve handler WITHOUT tearing down the rest of the load (the temp
        /// folder stays, <see cref="ImplDirEnvVar"/> keeps its scoped value). For the ONE long-lived holder
        /// of a loader — the core host, which must keep its loaded assembly alive for the session — so the
        /// handler never lingers to hijack a later impl's resolution (design §7 hygiene: no global hook
        /// survives the call it was made for). Idempotent, and <see cref="Dispose"/> stays correct after it.
        /// </summary>
        public void DetachResolveHook()
        {
            if (!IsResolveHooked)
            {
                return;
            }

            AppDomain.CurrentDomain.AssemblyResolve -= _resolveHandler;
            IsResolveHooked = false;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;

            DetachResolveHook();

            Environment.SetEnvironmentVariable(ImplDirEnvVar, _priorImplDir);

            // Best-effort cleanup of THIS run's temp dir. Locked copies (net48 cannot unload) are expected
            // to accumulate for the session; swallow and log.
            try
            {
                if (Directory.Exists(TempDir))
                {
                    Directory.Delete(TempDir, recursive: true);
                }
            }
            catch (Exception ex)
            {
                _log?.Invoke("LoaderNet48: could not delete temp folder '" + TempDir + "' (locked files accumulate; expected).", ex);
            }
        }
    }
}
