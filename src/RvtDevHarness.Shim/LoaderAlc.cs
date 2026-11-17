#if NET
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Per-invocation .NET 8 (Revit 2025+) impl loader (design doc §8). Adapts the blueprint's
    /// collectible <c>AssemblyLoadContext</c> load path with the harness hygiene fixes: a FRESH
    /// collectible ALC every invocation (never a long-lived swapped ALC, so a pinned/leaked ALC
    /// degrades to a memory warning, never stale code); <see cref="AssemblyLoadContext.LoadFromStream(Stream)"/>
    /// of the DLL (+ PDB) bytes so NO file lock is ever taken on the build output; and an
    /// assembly-name-PREFIX exclusion list (reusing <see cref="LoaderNet48.IsExcluded"/>) in place of the
    /// blueprint's path-substring test, so RevitAPI*/Serilog/shim/protocol names defer to the default
    /// context and their types unify across the boundary.
    ///
    /// Entirely wrapped in <c>#if NET</c> (the SDK defines NET on net5.0+, never on net48) so the file can
    /// be link-compiled everywhere — the net48 shim build sees an empty file, the net8 unit-test project
    /// exercises the real thing Revit-free (the LoaderNet48 link-compile pattern). Deliberately Revit-free
    /// (System.* only); logging is an injected delegate rather than a direct dependency for the same reason.
    ///
    /// The "fresh ALC per invocation, never a long-lived swapped one" rule now has ONE deliberate exception:
    /// the harness CORE, which is long-lived by construction (the kernel holds its <c>IHarnessCore</c> until
    /// the next reload). The core host surfaces <see cref="CountAliveUnloadedCoreContexts"/> after every
    /// swap. Requests route only to the CURRENT core, so a pinned OLD core is retained memory, not stale
    /// code (live E3-X1, 2026-11-16: the pin was not the harness's); the core-only figure exists so snippet
    /// and impl contexts do not inflate that report. Impls keep the original rule unchanged.
    /// </summary>
    public sealed class LoaderAlc : IDisposable
    {
        /// <summary>
        /// Registry of <see cref="WeakReference"/>s to every collectible ALC that has been unloaded. A
        /// still-alive entry means the runtime has not yet collected an unloaded context (delayed
        /// collection — never stale code, since each invocation gets a fresh context regardless).
        /// </summary>
        private static readonly object RegistryGate = new object();
        private static readonly List<WeakReference> UnloadedContexts = new List<WeakReference>();

        /// <summary>
        /// The same registry, for CORE contexts only (same <see cref="RegistryGate"/>). A context lives in
        /// exactly one of the two lists, chosen once in <see cref="Dispose"/> by <c>_isCore</c>.
        /// </summary>
        private static readonly List<WeakReference> UnloadedCoreContexts = new List<WeakReference>();

        private readonly Action<string, Exception?>? _log;
        private readonly bool _isCore;
        private ImplAlc? _context;
        private readonly string? _priorImplDir;
        private bool _disposed;

        /// <summary>The source directory the impl + its (non-excluded) siblings load from. No temp copy on this path.</summary>
        public string ImplDir { get; }

        /// <summary>
        /// The loaded impl assembly (stream-loaded from the on-disk target — <see cref="Assembly.Location"/>
        /// is empty). CLEARED by <see cref="Dispose"/>: any reachable reference to the assembly pins the
        /// collectible context, so holding it here through the Dispose-time GC passes would make the leak
        /// count read ≥1 forever. Do not touch after Dispose.
        /// </summary>
        public Assembly LoadedAssembly { get; private set; }

        /// <summary>
        /// The IL bytes this loader stream-loaded, retained so a previewed change can later be replayed
        /// from exactly the code that ran (design §2/§9). Never null after a successful construction.
        /// A plain byte[]: retaining it pins nothing.
        /// </summary>
        public byte[] DllBytes { get; private set; } = new byte[0];

        /// <summary>The matching PDB bytes when one was present/supplied; null otherwise.</summary>
        public byte[]? PdbBytes { get; private set; }

        /// <summary>
        /// Creates a fresh collectible ALC named after the target, stream-loads the target DLL (+ its .pdb
        /// if present) into it with ZERO file locks, and sets <see cref="LoaderNet48.ImplDirEnvVar"/> to the
        /// target's directory for the load's duration. Throws if the target does not exist or cannot be
        /// loaded (the caller maps this to a load-failed error). <paramref name="isCore"/> is REQUIRED (no
        /// default) so a future caller cannot silently under-report: true only for the harness core.
        /// </summary>
        public LoaderAlc(string targetDllPath, Action<string, Exception?>? log, bool isCore)
        {
            if (string.IsNullOrEmpty(targetDllPath)) throw new ArgumentException("Target DLL path is required.", nameof(targetDllPath));
            if (!File.Exists(targetDllPath)) throw new FileNotFoundException("Impl assembly not found.", targetDllPath);

            _log = log;
            _isCore = isCore;

            var full = Path.GetFullPath(targetDllPath);
            ImplDir = Path.GetDirectoryName(full) ?? string.Empty;

            var contextName = "RvtDevHarness-" + Path.GetFileNameWithoutExtension(full) +
                              "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            _context = new ImplAlc(contextName, ImplDir);

            // Scope the env var BEFORE loading so any impl code that reads the on-disk directory during the
            // load (Assembly.Location is empty for stream-loaded assemblies) sees this run's folder.
            _priorImplDir = Environment.GetEnvironmentVariable(LoaderNet48.ImplDirEnvVar);
            Environment.SetEnvironmentVariable(LoaderNet48.ImplDirEnvVar, ImplDir);

            try
            {
                DllBytes = File.ReadAllBytes(full);
                var pdbPath = Path.Combine(ImplDir, Path.GetFileNameWithoutExtension(full) + ".pdb");
                if (File.Exists(pdbPath))
                {
                    PdbBytes = File.ReadAllBytes(pdbPath);
                }

                LoadedAssembly = LoadFromBytesInto(_context, DllBytes, PdbBytes);
            }
            catch
            {
                // Undo the env/context side effects before propagating the load failure.
                Dispose();
                throw;
            }
        }

        /// <summary>
        /// The from-bytes load path (change-preview replay, design §2/§9): stream-loads bytes already held
        /// in memory into a FRESH collectible ALC, so a human-accepted replay runs exactly the code whose
        /// SHA-256 they accepted rather than whatever now sits in the CLI's shared scratch folder.
        ///
        /// <paramref name="originalDllPath"/> is never read from disk and need not exist: its DIRECTORY
        /// becomes <see cref="ImplDir"/>, used only as the dependency-resolution fallback and the scoped
        /// <see cref="LoaderNet48.ImplDirEnvVar"/> value, and its file name only names the context.
        /// </summary>
        public LoaderAlc(byte[] dllBytes, byte[]? pdbBytes, string originalDllPath, Action<string, Exception?>? log = null)
        {
            if (dllBytes == null || dllBytes.Length == 0)
            {
                throw new ArgumentException("Impl assembly bytes are required.", nameof(dllBytes));
            }

            _log = log;

            var simpleName = "impl";
            ImplDir = string.Empty;
            if (!string.IsNullOrEmpty(originalDllPath))
            {
                try
                {
                    var full = Path.GetFullPath(originalDllPath);
                    ImplDir = Path.GetDirectoryName(full) ?? string.Empty;
                    var leaf = Path.GetFileNameWithoutExtension(full);
                    if (!string.IsNullOrEmpty(leaf))
                    {
                        simpleName = leaf;
                    }
                }
                catch
                {
                    // A malformed original path costs us only the resolve fallback and a nicer context name.
                    ImplDir = string.Empty;
                }
            }

            var contextName = "RvtDevHarness-" + simpleName + "-replay-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            _context = new ImplAlc(contextName, ImplDir);

            _priorImplDir = Environment.GetEnvironmentVariable(LoaderNet48.ImplDirEnvVar);
            Environment.SetEnvironmentVariable(LoaderNet48.ImplDirEnvVar, ImplDir);

            try
            {
                DllBytes = dllBytes;
                PdbBytes = pdbBytes != null && pdbBytes.Length > 0 ? pdbBytes : null;
                LoadedAssembly = LoadFromBytesInto(_context, DllBytes, PdbBytes);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <summary>Stream-loads in-memory IL (+ optional PDB) into <paramref name="ctx"/>. Takes no file lock, by construction.</summary>
        private static Assembly LoadFromBytesInto(AssemblyLoadContext ctx, byte[] dllBytes, byte[]? pdbBytes)
        {
            using var dllStream = new MemoryStream(dllBytes);
            if (pdbBytes != null && pdbBytes.Length > 0)
            {
                using var pdbStream = new MemoryStream(pdbBytes);
                return ctx.LoadFromStream(dllStream, pdbStream);
            }

            return ctx.LoadFromStream(dllStream);
        }

        /// <summary>
        /// Reads <paramref name="dllPath"/> (and its sibling <c>.pdb</c> if present) fully into memory and
        /// stream-loads it into <paramref name="ctx"/>. Reading the bytes up front and closing the file
        /// handles before load is what guarantees ZERO file locks on the build output.
        /// </summary>
        private static Assembly LoadFromDisk(AssemblyLoadContext ctx, string dllPath)
        {
            var dllBytes = File.ReadAllBytes(dllPath);
            var pdbPath = Path.Combine(
                Path.GetDirectoryName(dllPath) ?? string.Empty,
                Path.GetFileNameWithoutExtension(dllPath) + ".pdb");

            using var dllStream = new MemoryStream(dllBytes);
            if (File.Exists(pdbPath))
            {
                var pdbBytes = File.ReadAllBytes(pdbPath);
                using var pdbStream = new MemoryStream(pdbBytes);
                return ctx.LoadFromStream(dllStream, pdbStream);
            }

            return ctx.LoadFromStream(dllStream);
        }

        /// <summary>
        /// Prunes dead entries from BOTH unloaded-context registries and returns how many unloaded contexts
        /// (core + snippet + impl + replay together) are still alive (the per-run <c>alcLeaks</c> number
        /// reported in a run result). Informational: a non-zero count flags delayed collection /
        /// accumulating memory across a long session, never stale code.
        /// </summary>
        public static int CountAliveUnloadedContexts()
        {
            lock (RegistryGate)
            {
                UnloadedContexts.RemoveAll(w => !w.IsAlive);
                UnloadedCoreContexts.RemoveAll(w => !w.IsAlive);
                return UnloadedContexts.Count + UnloadedCoreContexts.Count;
            }
        }

        /// <summary>
        /// Like <see cref="CountAliveUnloadedContexts"/> but counts only unloaded CORE contexts (the figure
        /// <c>CoreHost</c> reports after a swap). Prunes both lists so neither grows unobserved.
        /// </summary>
        public static int CountAliveUnloadedCoreContexts()
        {
            lock (RegistryGate)
            {
                UnloadedContexts.RemoveAll(w => !w.IsAlive);
                UnloadedCoreContexts.RemoveAll(w => !w.IsAlive);
                return UnloadedCoreContexts.Count;
            }
        }

        /// <summary>
        /// Restores <see cref="LoaderNet48.ImplDirEnvVar"/>, CLEARS this loader's own references to the
        /// assembly and context (a reachable reference to either pins the collectible context), unloads
        /// the context, and pumps GC (2 passes) to drive its collection. Registers a
        /// <see cref="WeakReference"/> so the context's collection can be tracked by
        /// <see cref="CountAliveUnloadedContexts"/>; if it is still alive after the GC passes it is a
        /// logged warning (delayed collection — never an error). Idempotent.
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;

            Environment.SetEnvironmentVariable(LoaderNet48.ImplDirEnvVar, _priorImplDir);

            var context = _context;
            if (context == null)
            {
                return;
            }

            var contextName = context.Name ?? "impl";
            var weak = new WeakReference(context, trackResurrection: true);

            context.Unload();

            // Drop every strong reference THIS object holds before pumping GC — otherwise the context can
            // never be collected while the loader itself is still reachable, and alcLeaks would read ≥1 on
            // every run. (The caller must have dropped its own assembly references too; LoadedImpl does.)
            LoadedAssembly = null!;
            _context = null;
            context = null;

            for (var i = 0; i < 2; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            lock (RegistryGate)
            {
                (_isCore ? UnloadedCoreContexts : UnloadedContexts).Add(weak);
            }

            if (weak.IsAlive)
            {
                // Expected only while some OTHER reference to this invocation's assembly is still reachable.
                // It becomes collectible once those references drop; the registry prunes it then.
                _log?.Invoke(
                    "LoaderAlc: unloaded context '" + contextName + "' is still alive after GC (delayed collection, not stale code).",
                    null);
            }
        }

        /// <summary>
        /// The collectible ALC itself. Its <see cref="Load(AssemblyName)"/> override resolves the impl's
        /// non-excluded dependencies out of the target's directory by stream-loading them (zero file locks);
        /// excluded names (RevitAPI*/Serilog/shim/protocol — see <see cref="LoaderNet48.IsExcluded"/>) return
        /// <c>null</c> so they defer to the default context and unify across the boundary.
        /// </summary>
        private sealed class ImplAlc : AssemblyLoadContext
        {
            private readonly string _implDir;

            public ImplAlc(string name, string implDir) : base(name, isCollectible: true)
            {
                _implDir = implDir;
            }

            protected override Assembly? Load(AssemblyName assemblyName)
            {
                var name = assemblyName.Name;
                if (string.IsNullOrEmpty(name))
                {
                    return null;
                }

                // RvtDevHarness.Protocol is the ONE excluded name answered EXPLICITLY rather than deferred,
                // so the binding is deterministic and identical on both TFMs: the core's IHarnessCore is the
                // kernel's IHarnessCore. Handing back the already-loaded assembly (never a fresh load into
                // this context, which would mint a second identity) is the whole point.
                var protocol = ProtocolBinderLogic.Resolve(name);
                if (protocol != null)
                {
                    return protocol;
                }

                // Never answer for the other excluded names (incl. RvtDevHarness.Shim, which must stay
                // unresolvable): defer to the default context so those types unify.
                if (LoaderNet48.IsExcluded(name))
                {
                    return null;
                }

                var candidate = Path.Combine(_implDir, name + ".dll");
                if (File.Exists(candidate))
                {
                    return LoadFromDisk(this, candidate);
                }

                return null;
            }
        }
    }
}
#endif
