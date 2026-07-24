using System;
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
        private bool _disposed;

        internal LoadedImpl(Assembly loadedAssembly, string implFolder, IDisposable inner, Func<int> measureLeaks)
        {
            LoadedAssembly = loadedAssembly;
            ImplFolder = implFolder;
            _inner = inner;
            _measureLeaks = measureLeaks;
        }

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
#if NET
            var alc = new LoaderAlc(dllPath, log);
            return new LoadedImpl(alc.LoadedAssembly, alc.ImplDir, alc, LoaderAlc.CountAliveUnloadedContexts);
#else
            var net48 = new LoaderNet48(dllPath, log);
            return new LoadedImpl(net48.LoadedAssembly, net48.TempDir, net48, () => 0);
#endif
        }
    }
}
