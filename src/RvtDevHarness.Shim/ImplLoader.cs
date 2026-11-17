using System;
using System.IO;
using System.Reflection;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// A hot-loaded impl and the handle that owns its underlying loader. Uniform across TFMs so callers
    /// (the handler / ribbon) are <c>#if</c>-free: <see cref="ImplFolder"/> is the folder the impl was
    /// loaded from (net48: the per-run temp copy; net8: the source directory), and
    /// <see cref="AlcLeaksAfterDispose"/> is the collectible-ALC leak count, meaningful only AFTER
    /// <see cref="Dispose"/> (always 0 on net48, which cannot unload).
    /// </summary>
    public sealed class LoadedImpl : IDisposable
    {
        private readonly IDisposable _inner;
        private readonly Func<int> _measureLeaks;
        private readonly Action _detachResolveHook;
        private bool _disposed;

        internal LoadedImpl(
            Assembly loadedAssembly,
            string implFolder,
            IDisposable inner,
            Func<int> measureLeaks,
            Action detachResolveHook,
            byte[] bytes,
            byte[]? pdbBytes)
        {
            LoadedAssembly = loadedAssembly;
            ImplFolder = implFolder;
            _inner = inner;
            _measureLeaks = measureLeaks;
            _detachResolveHook = detachResolveHook;
            Bytes = bytes ?? new byte[0];
            PdbBytes = pdbBytes;
        }

        /// <summary>
        /// The exact IL bytes this impl was loaded from, read once at load time on both TFMs (net8 already
        /// stream-loads from them; net48 reads its temp copy before the LoadFile). They are what makes a
        /// human-accepted change-preview replay honest: the replay re-loads THESE bytes, and the change-set
        /// id the human accepted is their SHA-256, so the CLI's shared scratch folder being overwritten by
        /// the next build cannot swap the code under the consent. Never empty on a successful load.
        /// <para>Retaining them does NOT pin a collectible load context — they are a plain byte[].</para>
        /// </summary>
        public byte[] Bytes { get; }

        /// <summary>The matching PDB bytes when one was present at load time; null otherwise.</summary>
        public byte[]? PdbBytes { get; }

        /// <summary>
        /// The hot-loaded impl assembly. CLEARED by <see cref="Dispose"/> — on .NET 8 any reachable
        /// reference to the assembly pins the collectible ALC, so holding it here through the inner
        /// loader's Dispose-time GC passes would make <see cref="AlcLeaksAfterDispose"/> read ≥1 on every
        /// run. Do not touch after Dispose.
        /// </summary>
        public Assembly LoadedAssembly { get; private set; }

        /// <summary>The folder the impl loaded from (net48: per-run temp copy; net8: source directory).</summary>
        public string ImplFolder { get; }

        /// <summary>Collectible-ALC leak count measured during <see cref="Dispose"/>; 0 until disposed, and always 0 on net48.</summary>
        public int AlcLeaksAfterDispose { get; private set; }

        /// <summary>
        /// Unhooks the loader's per-load <c>AssemblyResolve</c> handler WITHOUT tearing down the load
        /// (net48: <see cref="LoaderNet48.DetachResolveHook"/>; a no-op on net8, whose collectible ALC has
        /// no global hook). For the ONE long-lived holder of a loader — <c>CoreHost</c>, which must
        /// keep the core's assembly alive for the session — so that loader never lingers to answer a later
        /// impl's dependency resolution out of the core's folder. Idempotent; <see cref="Dispose"/> stays
        /// correct afterwards.
        /// </summary>
        public void DetachResolveHook() => _detachResolveHook();

        /// <summary>
        /// Clears this handle's assembly reference, disposes the underlying loader (net48: unhook + temp
        /// cleanup; net8: unload + GC), then records <see cref="AlcLeaksAfterDispose"/>. The clear must
        /// come FIRST so the inner loader's GC passes can actually collect the context. Idempotent.
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;

            LoadedAssembly = null!;
            _inner.Dispose();
            AlcLeaksAfterDispose = _measureLeaks();
        }
    }

    /// <summary>
    /// The single, TFM-uniform entry point for hot-loading an impl assembly. Selects the per-invocation
    /// collectible-ALC loader on .NET 8 (<see cref="LoaderAlc"/>) and the temp-copy + LoadFile loader on
    /// net48 (<see cref="LoaderNet48"/>) behind one facade, so no call site needs an <c>#if</c>.
    /// </summary>
    public static class ImplLoader
    {
        /// <summary>
        /// Hot-loads <paramref name="dllPath"/>. Throws if the target does not exist or cannot be loaded
        /// (the caller maps this to a load-failed error), exactly as the underlying loaders do.
        /// </summary>
        public static LoadedImpl Load(string dllPath, Action<string, Exception?>? log)
        {
            return LoadChecked(dllPath, log, coreEntry: false);
        }

        /// <summary>
        /// Harness assembly simple names (exact, case-insensitive; NOT a prefix rule) that a hot-loaded
        /// impl may not carry. Each is loaded in the Revit process or is the core identity.
        /// </summary>
        private static readonly string[] ImplReserved = { "RvtDevHarness.Shim", "RvtDevHarness.Protocol", "RvtDevHarness.Core" };

        /// <summary>The Core entry may carry the Core name, but never the kernel or contract identity.</summary>
        private static readonly string[] CoreEntryReserved = { "RvtDevHarness.Shim", "RvtDevHarness.Protocol" };

        /// <summary>
        /// Returns the canonical reserved name that <paramref name="simpleName"/> equals (ordinal,
        /// case-insensitive, after trimming trailing dots/spaces), or null when it is not reserved.
        /// <paramref name="coreEntry"/> selects the smaller Core-entry set.
        /// </summary>
        internal static string? ReservedNameViolation(string? simpleName, bool coreEntry)
        {
            if (string.IsNullOrEmpty(simpleName)) return null;
            var n = simpleName!.TrimEnd(' ', '.');
            foreach (var r in coreEntry ? CoreEntryReserved : ImplReserved)
            {
                if (string.Equals(n, r, StringComparison.OrdinalIgnoreCase))
                {
                    return r;
                }
            }
            return null;
        }

        /// <summary>
        /// The Core load path: identical to <see cref="Load"/> except the metadata-name check allows
        /// <c>RvtDevHarness.Core</c>. Chosen ONLY by which static method the kernel calls; the sole source
        /// caller is <c>CoreHost</c>.
        /// </summary>
        internal static LoadedImpl LoadCore(string dllPath, Action<string, Exception?>? log)
        {
            return LoadChecked(dllPath, log, coreEntry: true);
        }

        private static LoadedImpl LoadChecked(string dllPath, Action<string, Exception?>? log, bool coreEntry)
        {
            CheckPath(dllPath, coreEntry, log);
#if NET
            // The core tag is chosen by which static method the kernel called (LoadCore), never by a name or path.
            var alc = new LoaderAlc(dllPath, log, coreEntry);
            // No global resolve hook on this path (the collectible ALC resolves for itself), so detaching
            // is a no-op that exists only to keep the facade #if-free for callers.
            return new LoadedImpl(alc.LoadedAssembly, alc.ImplDir, alc,
                coreEntry ? (Func<int>)LoaderAlc.CountAliveUnloadedCoreContexts : LoaderAlc.CountAliveUnloadedContexts,
                () => { }, alc.DllBytes, alc.PdbBytes);
#else
            var net48 = new LoaderNet48(dllPath, log);
            return new LoadedImpl(net48.LoadedAssembly, net48.TempDir, net48, () => 0, net48.DetachResolveHook, net48.DllBytes, net48.PdbBytes);
#endif
        }

        /// <summary>
        /// Hot-loads an impl from IL bytes already held in memory rather than from whatever is on disk now
        /// — the replay half of the change-preview loop (design §2/§9). The human accepted a specific
        /// change-set id, which is the SHA-256 of exactly these bytes; the CLI's scratch project path is
        /// shared per Revit version and will have been overwritten by the next build, so replaying from a
        /// path would replay different code under the same consent.
        ///
        /// <paramref name="originalDllPath"/> is NOT read: it supplies the file name (net48's temp copy)
        /// and the directory used as the dependency-resolution fallback (net8's ALC), and may point at a
        /// file that no longer exists. Snippet assemblies reference only the Revit API + BCL, so nothing
        /// is copied alongside; the resolve hook is kept for uniformity with <see cref="Load"/>.
        ///
        /// Throws if the bytes are missing or cannot be loaded, exactly as <see cref="Load"/> does.
        /// </summary>
        public static LoadedImpl LoadFromBytes(byte[] dllBytes, byte[]? pdbBytes, string originalDllPath, Action<string, Exception?>? log)
        {
            CheckBytes(dllBytes, originalDllPath, log);
#if NET
            var alc = new LoaderAlc(dllBytes, pdbBytes, originalDllPath, log);
            return new LoadedImpl(alc.LoadedAssembly, alc.ImplDir, alc, LoaderAlc.CountAliveUnloadedContexts, () => { }, alc.DllBytes, alc.PdbBytes);
#else
            var net48 = new LoaderNet48(dllBytes, pdbBytes, originalDllPath, log);
            return new LoadedImpl(net48.LoadedAssembly, net48.TempDir, net48, () => 0, net48.DetachResolveHook, net48.DllBytes, net48.PdbBytes);
#endif
        }

        /// <summary>
        /// Pre-load refusal by METADATA simple name (never the file name). Runs before anything is copied
        /// or loaded. Missing/empty paths fall through so the loaders raise their own exceptions.
        /// </summary>
        private static void CheckPath(string dllPath, bool coreEntry, Action<string, Exception?>? log)
        {
            if (string.IsNullOrEmpty(dllPath) || !File.Exists(dllPath))
            {
                return;
            }

            var name = AssemblyName.GetAssemblyName(dllPath).Name;
            RefuseIfReserved(name, dllPath, coreEntry, log);
        }

        /// <summary>
        /// Same refusal for the replay bytes. <see cref="AssemblyName.GetAssemblyName"/> takes a path only
        /// (and System.Reflection.Metadata is unavailable on net48), so the very bytes about to be loaded
        /// are written to a unique temp file, named, and the file deleted again.
        /// </summary>
        private static void CheckBytes(byte[] dllBytes, string originalDllPath, Action<string, Exception?>? log)
        {
            if (dllBytes == null || dllBytes.Length == 0)
            {
                return;
            }

            var tmp = Path.Combine(Path.GetTempPath(), "RvtDevHarness", "namecheck-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".dll");
            Directory.CreateDirectory(Path.GetDirectoryName(tmp)!);
            File.WriteAllBytes(tmp, dllBytes);

            string? name;
            try
            {
                name = AssemblyName.GetAssemblyName(tmp).Name;
            }
            finally
            {
                try { File.Delete(tmp); } catch { }
            }

            RefuseIfReserved(name, "<bytes of " + (originalDllPath ?? "") + ">", coreEntry: false, log);
        }

        private static void RefuseIfReserved(string? name, string source, bool coreEntry, Action<string, Exception?>? log)
        {
            if (string.IsNullOrEmpty(name))
            {
                throw new BadImageFormatException("Refused to load '" + source + "': the assembly has no simple name.");
            }

            var reserved = ReservedNameViolation(name, coreEntry);
            if (reserved != null)
            {
                var ex = new ReservedAssemblyNameException(reserved, name!, source);
                log?.Invoke("SECURITY: refused to hot-load '" + source + "': metadata name '" + name + "' is harness-reserved (" + reserved + ").", ex);
                throw ex;
            }
        }
    }

    /// <summary>
    /// Thrown before any load when a hot-loaded assembly's metadata simple name is harness-reserved.
    /// Callers map it to <c>load-failed</c> like any other load exception.
    /// </summary>
    public sealed class ReservedAssemblyNameException : InvalidOperationException
    {
        public ReservedAssemblyNameException(string reservedName, string actualName, string source)
            : base("Refused to load '" + source + "': its assembly simple name '" + actualName + "' is reserved by the harness (" + reservedName + ").")
        {
        }
    }
}
