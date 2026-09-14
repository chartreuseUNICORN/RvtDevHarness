using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Holds the mesh currently drawn by the preview overlay's DirectContext3D server. Thread-safe: set
    /// from the UI thread (a preview run, or a ribbon Prev/Next/Accept/Reject), read from the server's
    /// per-frame render callback. Revit-free: it holds only the Protocol <see cref="PreviewMesh"/>
    /// arrays, never a Revit type.
    /// <para>
    /// <see cref="Version"/> increments on every <see cref="Set"/> and on a <see cref="Clear"/> that
    /// actually removed a mesh, so the render server can cheaply decide "does my cached vertex buffer
    /// still match?" without comparing mesh contents.
    /// </para>
    /// </summary>
    public sealed class PreviewOverlayStore
    {
        private readonly object _lock = new object();
        private PreviewMesh? _current;
        private long _version;

        /// <summary>The mesh currently drawn; null when nothing is pending or the pending option has no drawable geometry.</summary>
        public PreviewMesh? Current
        {
            get
            {
                lock (_lock)
                {
                    return _current;
                }
            }
        }

        /// <summary>Monotonically increasing counter bumped on every change; the render server's cache-invalidation signal.</summary>
        public long Version
        {
            get
            {
                lock (_lock)
                {
                    return _version;
                }
            }
        }

        /// <summary>Whether a mesh is currently set.</summary>
        public bool HasMesh
        {
            get
            {
                lock (_lock)
                {
                    return _current != null;
                }
            }
        }

        /// <summary>
        /// Reads the mesh AND its version under one lock acquisition, so a caller can never pair a mesh
        /// with a version that belongs to a different one. Reading <see cref="Current"/> and then
        /// <see cref="Version"/> separately can interleave with a <see cref="Set"/> between the two, which
        /// hands the render server the OLD mesh stamped with the NEW version — it would then cache stale
        /// geometry and never rebuild, because its cached version already matches. Returns the same answer
        /// as <see cref="HasMesh"/> would at that instant; <paramref name="version"/> is always set.
        /// </summary>
        public bool TryGet(out PreviewMesh? mesh, out long version)
        {
            lock (_lock)
            {
                mesh = _current;
                version = _version;
                return _current != null;
            }
        }

        /// <summary>Sets the drawn mesh and bumps <see cref="Version"/>. Passing null behaves like <see cref="Clear"/>.</summary>
        public void Set(PreviewMesh? mesh)
        {
            lock (_lock)
            {
                _current = mesh;
                _version++;
            }
        }

        /// <summary>Clears the drawn mesh. Bumps <see cref="Version"/> only when something was actually set.</summary>
        public void Clear()
        {
            lock (_lock)
            {
                if (_current == null)
                {
                    return;
                }

                _current = null;
                _version++;
            }
        }
    }

    /// <summary>Process-wide singleton holder, same shape as <c>RibbonState</c>/<c>McpServerState</c>.</summary>
    public static class PreviewOverlayState
    {
        /// <summary>The one preview overlay store for this Revit session.</summary>
        public static PreviewOverlayStore Store { get; } = new PreviewOverlayStore();
    }
}
