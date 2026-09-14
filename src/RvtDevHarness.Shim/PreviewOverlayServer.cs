using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.DirectContext3D;
using Autodesk.Revit.DB.ExternalService;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The kernel-owned DirectContext3D server that draws the pending change preview (design
    /// <c>docs\change-preview-design.md</c> §6). It reads <see cref="PreviewOverlayState.Store"/> —
    /// plain Protocol arrays, never a Revit object — and submits the mesh as light-blue, mostly
    /// transparent triangles in the active 3D view.
    ///
    /// Why the kernel and not the core: the server object is registered ONCE with
    /// <see cref="ExternalServiceRegistry"/> at startup and is called back by Revit for the life of the
    /// session. A server registered from hot-loaded code would dangle the moment that code's load
    /// context unloads (net8) or pin every temp copy forever (net48) — the same reasoning §12/§19.2
    /// already give for keeping the one long-lived <c>ExternalEvent</c> kernel-side.
    ///
    /// Kernel rules honoured here: zero dependencies (Revit API + <c>RvtDevHarness.Protocol</c> only),
    /// no dialogs, and every failure degrades to "no overlay this frame" and is logged. Nothing in this
    /// class touches the document, the transaction gate or the save guard — it only draws.
    ///
    /// Threading: Revit calls every member of this class on the UI thread during its own render pass.
    /// The store is thread-safe, so a preview run or a ribbon click on another thread can swap the mesh
    /// between frames; the version counter is how this class notices.
    /// </summary>
    internal sealed class PreviewOverlayServer : IDirectContext3DServer
    {
        /// <summary>
        /// Fixed server id. Stable across sessions so a stale registration from a previous shim build is
        /// recognisable in the registry rather than accumulating as a second, duplicate server.
        /// </summary>
        internal static readonly Guid ServerId = new Guid("c1f4a2e6-9b3d-4a17-8e5c-6d2f70b4a913");

        /// <summary>Fixed vendor id for the server (the DirectContext3D vendor string, not the manifest's <c>VendorId</c>).</summary>
        internal const string VendorIdString = "RvtDevHarness";

        /// <summary>Server name shown in Revit's external-service diagnostics.</summary>
        internal const string ServerName = "RvtDevHarness change preview";

        /// <summary>Server description shown in Revit's external-service diagnostics.</summary>
        internal const string ServerDescription =
            "Draws the pending rvtharness change preview (proposed geometry) as a translucent light-blue overlay.";

        /// <summary>Overlay colour: light blue (RGB 173, 216, 230), per the plan's single-colour v1 decision.</summary>
        internal const byte OverlayRed = 173;

        /// <summary>Overlay colour green channel.</summary>
        internal const byte OverlayGreen = 216;

        /// <summary>Overlay colour blue channel.</summary>
        internal const byte OverlayBlue = 230;

        /// <summary>
        /// Intended transparency of the overlay: 80%. Passed to
        /// <see cref="EffectInstance.SetTransparency(double)"/>, whose accepted range and direction
        /// (0 = opaque vs 0 = invisible) are NOT documented in the local API index.
        /// </summary>
        // unverified: EffectInstance.SetTransparency's range/direction (assumed 0..1 with 0 = opaque).
        // The live verification row in docs\change-preview-design.md §13 settles it: if the overlay
        // reads as nearly invisible, the correct value is 0.2; if opaque, the API wants 0..100.
        internal const double OverlayTransparency = 0.8;

        /// <summary>
        /// Per-vertex alpha for <see cref="ColorWithTransparency"/>. 255 * (1 - 0.8) = 51 encodes "80%
        /// transparent" IF the fourth constructor argument is an alpha channel where 0 = fully
        /// transparent.
        /// </summary>
        // unverified: ColorWithTransparency's fourth argument. The index calls the matching getter
        // GetTransparency(), which suggests the opposite convention (0 = opaque, 255 = invisible) — in
        // which case the value that expresses 80% transparency is 204, not 51. The effect instance's
        // SetTransparency is what actually governs the drawn result for PositionNormalColored geometry,
        // so this value is belt-and-braces; the live check records which reading is right.
        internal const uint OverlayVertexAlpha = 51;

        /// <summary>
        /// Maximum vertices per buffer pair. DirectContext3D index buffers are SHORT-based, so a single
        /// buffer cannot address more than 65535 vertices; meshes above this are split into chunks that
        /// are re-indexed independently.
        /// </summary>
        internal const int MaxVerticesPerChunk = 65000;

        private readonly object _lock = new object();

        private readonly List<BufferSet> _buffers = new List<BufferSet>();

        private long _rebuiltForVersion = -1;

        private VertexFormat? _vertexFormat;

        private EffectInstance? _effect;

        /// <summary>Version whose render already logged a failure; keeps the log to one line per mesh.</summary>
        private long _lastFailedVersion = -1;

        // ---- IExternalServer ----------------------------------------------------------------

        /// <inheritdoc />
        public string GetName() => ServerName;

        /// <inheritdoc />
        public string GetDescription() => ServerDescription;

        /// <inheritdoc />
        public string GetVendorId() => VendorIdString;

        /// <inheritdoc />
        public Guid GetServerId() => ServerId;

        /// <inheritdoc />
        public ExternalServiceId GetServiceId() => ExternalServices.BuiltInExternalServices.DirectContext3DService;

        // ---- IDirectContext3DServer ---------------------------------------------------------

        /// <summary>
        /// False: handles persist external geometry as document elements. The overlay must leave the
        /// document completely untouched (design §6).
        /// </summary>
        public bool UsesHandles() => false;

        /// <summary>
        /// 3D views only in v1. Whether plan/section views can host a DirectContext3D server at all is
        /// design assumption A1 (§12) and is a live observable; until it is answered, drawing is
        /// restricted to <see cref="View3D"/>.
        /// </summary>
        public bool CanExecute(View view) => view is View3D;

        /// <summary>
        /// True: the overlay is translucent, so it is submitted during Revit's transparent pass.
        /// <see cref="RenderScene"/> additionally refuses to draw in any other pass.
        /// </summary>
        public bool UseInTransparentPass(View view) => true;

        /// <summary>
        /// The mesh's bounding box, so Revit culls correctly and zoom-to-fit behaves. Returns null when
        /// nothing is pending.
        /// </summary>
        // unverified: return type (Outline) and the meaning of a null return. The local index records no
        // return types; the published DirectContext3D samples return null to mean "no bounds / do not
        // cull me", which is the behaviour assumed here.
        public Outline? GetBoundingBox(View view)
        {
            try
            {
                var mesh = PreviewOverlayState.Store.Current;
                if (mesh == null || mesh.BoundsMin.Length < 3 || mesh.BoundsMax.Length < 3)
                {
                    return null;
                }

                return new Outline(
                    new XYZ(mesh.BoundsMin[0], mesh.BoundsMin[1], mesh.BoundsMin[2]),
                    new XYZ(mesh.BoundsMax[0], mesh.BoundsMax[1], mesh.BoundsMax[2]));
            }
            catch (Exception ex)
            {
                ShimLog.Debug("preview overlay: GetBoundingBox failed; reporting no bounds.", ex);
                return null;
            }
        }

        /// <summary>Empty: the overlay is not associated with any document element.</summary>
        // unverified: return type (string). Not recorded in the local index; the published samples
        // return an empty string for both GetApplicationId and GetSourceId.
        public string GetApplicationId() => string.Empty;

        /// <summary>Empty: the overlay has no source element.</summary>
        // unverified: return type (string) — see GetApplicationId.
        public string GetSourceId() => string.Empty;

        /// <summary>
        /// Submits the pending mesh. Draws only during the transparent pass and only when a mesh is
        /// set; rebuilds its buffers when the store's version changed or a cached buffer went invalid,
        /// and otherwise resubmits what it already has. Never throws: an exception is logged once per
        /// mesh version and that version then draws nothing.
        /// </summary>
        public void RenderScene(View view, DisplayStyle displayStyle)
        {
            long version = -1;
            try
            {
                if (!DrawContext.IsTransparentPass())
                {
                    return;
                }

                // One lock acquisition in the store: reading Current and Version separately can interleave
                // with a Set between the two and pair the OLD mesh with the NEW version, which would then
                // be cached as up to date and never rebuilt.
                if (!PreviewOverlayState.Store.TryGet(out var mesh, out version) ||
                    mesh == null || mesh.Indices.Length < 3 || mesh.Positions.Length < 3)
                {
                    return;
                }

                lock (_lock)
                {
                    // Keyed on "which version did Rebuild last run for", NOT on "do I hold usable buffers":
                    // a mesh whose triangles all index out of range legitimately produces ZERO chunks, and
                    // BuffersUsable() is false for an empty set — so keying on it alone would re-run
                    // Rebuild (and its allocation + log line) on every single frame for such a mesh.
                    if (version != _rebuiltForVersion || (_buffers.Count > 0 && !BuffersUsable()))
                    {
                        Rebuild(mesh, version);
                    }

                    if (_buffers.Count == 0)
                    {
                        // Nothing drawable for this version; Rebuild has recorded it, so the next frame is a
                        // cheap version compare rather than another rebuild.
                        return;
                    }

                    if (_vertexFormat == null || _effect == null)
                    {
                        return;
                    }

                    foreach (var set in _buffers)
                    {
                        DrawContext.FlushBuffer(
                            set.Vertices,
                            set.VertexCount,
                            set.Indices,
                            set.IndexCount,
                            _vertexFormat,
                            _effect,
                            PrimitiveType.TriangleList,
                            0,
                            set.TriangleCount);
                    }
                }
            }
            catch (Exception ex)
            {
                // A render callback that throws would surface as a Revit-level failure on every frame,
                // so swallow, drop the cached buffers, and log exactly once for this mesh version.
                try
                {
                    bool shouldLog;
                    lock (_lock)
                    {
                        DropBuffers();
                        _rebuiltForVersion = -1;

                        // Compared AND assigned under the same lock as every other field of this class:
                        // read/modify/write outside it would let two threads both decide "not logged yet"
                        // and duplicate the line, or tear the 64-bit read on a 32-bit runtime (net48).
                        shouldLog = version != _lastFailedVersion;
                        if (shouldLog)
                        {
                            _lastFailedVersion = version;
                        }
                    }

                    if (shouldLog)
                    {
                        ShimLog.Error(
                            string.Format(
                                CultureInfo.InvariantCulture,
                                "preview overlay: render failed for mesh version {0}; overlay suppressed for this mesh.",
                                version),
                            ex);
                    }
                }
                catch
                {
                    // Nothing left to do — never throw out of RenderScene.
                }
            }
        }

        /// <summary>
        /// Releases the cached GPU buffers and effect. Called from the registration helper at shutdown;
        /// safe to call more than once.
        /// </summary>
        internal void Reset()
        {
            lock (_lock)
            {
                DropBuffers();
                Dispose(_effect);
                Dispose(_vertexFormat);
                _effect = null;
                _vertexFormat = null;
                _rebuiltForVersion = -1;
            }
        }

        // ---- internals ----------------------------------------------------------------------

        private bool BuffersUsable()
        {
            if (_buffers.Count == 0)
            {
                return false;
            }

            foreach (var set in _buffers)
            {
                if (!set.Vertices.IsValid() || !set.Indices.IsValid())
                {
                    return false;
                }
            }

            return true;
        }

        private void Rebuild(PreviewMesh mesh, long version)
        {
            DropBuffers();

            if (_vertexFormat == null)
            {
                _vertexFormat = new VertexFormat(VertexFormatBits.PositionNormalColored);
            }

            if (_effect == null)
            {
                var effect = new EffectInstance(VertexFormatBits.PositionNormalColored);
                effect.SetColor(new Color(OverlayRed, OverlayGreen, OverlayBlue));
                effect.SetTransparency(OverlayTransparency);
                _effect = effect;
            }

            var colour = new ColorWithTransparency(OverlayRed, OverlayGreen, OverlayBlue, OverlayVertexAlpha);

            // unverified: GetSizeInFloats / GetSizeInShortInts are called as statics. The local index
            // records them as members with no parameter list and does not say whether they are static or
            // instance; the static form is what compiles against the shipped assemblies.
            var floatsPerVertex = VertexPositionNormalColored.GetSizeInFloats();
            var shortsPerTriangle = IndexTriangle.GetSizeInShortInts();

            foreach (var chunk in Chunk(mesh.Positions, mesh.Normals, mesh.Indices, MaxVerticesPerChunk))
            {
                var vertexCount = chunk.Positions.Length / 3;
                var triangleCount = chunk.Indices.Length / 3;
                if (vertexCount == 0 || triangleCount == 0)
                {
                    continue;
                }

                var vertexBuffer = new VertexBuffer(vertexCount * floatsPerVertex);
                vertexBuffer.Map(vertexCount * floatsPerVertex);
                var vertexStream = vertexBuffer.GetVertexStreamPositionNormalColored();
                for (var v = 0; v < vertexCount; v++)
                {
                    var i = v * 3;
                    var position = new XYZ(chunk.Positions[i], chunk.Positions[i + 1], chunk.Positions[i + 2]);
                    var normal = NormalAt(chunk.Normals, i);
                    vertexStream.AddVertex(new VertexPositionNormalColored(position, normal, colour));
                }

                vertexBuffer.Unmap();

                var indexCount = triangleCount * shortsPerTriangle;
                var indexBuffer = new IndexBuffer(indexCount);
                indexBuffer.Map(indexCount);
                var indexStream = indexBuffer.GetIndexStreamTriangle();
                for (var t = 0; t < triangleCount; t++)
                {
                    var i = t * 3;
                    indexStream.AddTriangle(new IndexTriangle(chunk.Indices[i], chunk.Indices[i + 1], chunk.Indices[i + 2]));
                }

                indexBuffer.Unmap();

                _buffers.Add(new BufferSet(vertexBuffer, vertexCount, indexBuffer, indexCount, triangleCount));
            }

            _rebuiltForVersion = version;
            ShimLog.Debug(string.Format(
                CultureInfo.InvariantCulture,
                "preview overlay: built {0} buffer set(s) for mesh version {1} ({2} triangles, mode={3}).",
                _buffers.Count,
                version,
                mesh.TriangleCount,
                mesh.OverlayMode));
        }

        private static XYZ NormalAt(float[] normals, int offset)
        {
            if (normals.Length < offset + 3)
            {
                return XYZ.BasisZ;
            }

            double x = normals[offset];
            double y = normals[offset + 1];
            double z = normals[offset + 2];
            var length = Math.Sqrt((x * x) + (y * y) + (z * z));
            if (length < 1e-9)
            {
                // Degenerate normal (a zero-area triangle, or a capture that could not compute one).
                // Any unit vector keeps the buffer well-formed; Z-up is the least surprising.
                return XYZ.BasisZ;
            }

            return new XYZ(x / length, y / length, z / length);
        }

        private void DropBuffers()
        {
            foreach (var set in _buffers)
            {
                Dispose(set.Vertices);
                Dispose(set.Indices);
            }

            _buffers.Clear();
        }

        // unverified: whether VertexBuffer/IndexBuffer/VertexFormat/EffectInstance implement IDisposable.
        // The local index records IsValidObject (the usual marker of a Revit API object that does) but no
        // Dispose member. The cast goes through `object` so this compiles either way: if the type is not
        // disposable the reference is simply dropped for the GC, which is the documented fallback.
        private static void Dispose(object? candidate)
        {
            try
            {
                if (candidate is IDisposable disposable)
                {
                    disposable.Dispose();
                }
            }
            catch
            {
                // Releasing a buffer must never break a render pass.
            }
        }

        /// <summary>
        /// Splits a mesh into chunks of at most <paramref name="maxVerticesPerChunk"/> vertices,
        /// re-indexing each chunk from zero, because DirectContext3D index buffers are short-based and
        /// cannot address more than 65535 vertices. Pure and Revit-free so it can be unit-tested.
        /// Triangles whose indices fall outside <paramref name="positions"/> are dropped rather than
        /// throwing — a malformed capture degrades to fewer triangles, never to a broken render pass.
        /// </summary>
        internal static List<MeshChunk> Chunk(float[] positions, float[] normals, int[] indices, int maxVerticesPerChunk)
        {
            var chunks = new List<MeshChunk>();
            if (positions == null || indices == null || positions.Length < 3 || indices.Length < 3)
            {
                return chunks;
            }

            normals ??= new float[0];
            if (maxVerticesPerChunk < 3)
            {
                maxVerticesPerChunk = 3;
            }

            var vertexCount = positions.Length / 3;
            var map = new Dictionary<int, int>();
            var chunkPositions = new List<float>();
            var chunkNormals = new List<float>();
            var chunkIndices = new List<int>();

            void Flush()
            {
                if (chunkIndices.Count >= 3)
                {
                    chunks.Add(new MeshChunk(chunkPositions.ToArray(), chunkNormals.ToArray(), chunkIndices.ToArray()));
                }

                map.Clear();
                chunkPositions.Clear();
                chunkNormals.Clear();
                chunkIndices.Clear();
            }

            var triangleCount = indices.Length / 3;
            for (var t = 0; t < triangleCount; t++)
            {
                var a = indices[t * 3];
                var b = indices[(t * 3) + 1];
                var c = indices[(t * 3) + 2];
                if (a < 0 || b < 0 || c < 0 || a >= vertexCount || b >= vertexCount || c >= vertexCount)
                {
                    continue;
                }

                // Worst case this triangle adds three new vertices; flush first so a chunk never
                // exceeds the cap.
                if (map.Count + 3 > maxVerticesPerChunk)
                {
                    Flush();
                }

                chunkIndices.Add(MapVertex(a));
                chunkIndices.Add(MapVertex(b));
                chunkIndices.Add(MapVertex(c));
            }

            Flush();
            return chunks;

            int MapVertex(int original)
            {
                if (map.TryGetValue(original, out var local))
                {
                    return local;
                }

                local = chunkPositions.Count / 3;
                var i = original * 3;
                chunkPositions.Add(positions[i]);
                chunkPositions.Add(positions[i + 1]);
                chunkPositions.Add(positions[i + 2]);
                if (normals.Length >= i + 3)
                {
                    chunkNormals.Add(normals[i]);
                    chunkNormals.Add(normals[i + 1]);
                    chunkNormals.Add(normals[i + 2]);
                }
                else
                {
                    chunkNormals.Add(0f);
                    chunkNormals.Add(0f);
                    chunkNormals.Add(1f);
                }

                map[original] = local;
                return local;
            }
        }

        /// <summary>One re-indexed slice of a mesh, small enough for a short-based index buffer.</summary>
        internal sealed class MeshChunk
        {
            /// <summary>Creates a chunk from its (already re-indexed) arrays.</summary>
            public MeshChunk(float[] positions, float[] normals, int[] indices)
            {
                Positions = positions;
                Normals = normals;
                Indices = indices;
            }

            /// <summary>Vertex positions as xyz triplets, in decimal feet.</summary>
            public float[] Positions { get; }

            /// <summary>Per-vertex normals as xyz triplets, parallel to <see cref="Positions"/>.</summary>
            public float[] Normals { get; }

            /// <summary>Vertex indices, three per triangle, local to this chunk.</summary>
            public int[] Indices { get; }
        }

        private sealed class BufferSet
        {
            public BufferSet(VertexBuffer vertices, int vertexCount, IndexBuffer indices, int indexCount, int triangleCount)
            {
                Vertices = vertices;
                VertexCount = vertexCount;
                Indices = indices;
                IndexCount = indexCount;
                TriangleCount = triangleCount;
            }

            public VertexBuffer Vertices { get; }

            public int VertexCount { get; }

            public IndexBuffer Indices { get; }

            public int IndexCount { get; }

            public int TriangleCount { get; }
        }
    }

    /// <summary>
    /// Registers and unregisters the single <see cref="PreviewOverlayServer"/> instance with Revit's
    /// built-in DirectContext3D service.
    ///
    /// BOTH methods must be called on the UI thread in a valid Revit API context —
    /// <c>ShimApp.OnStartup</c> and <c>ShimApp.OnShutdown</c>. Wiring them into <c>ShimApp</c> is a
    /// separate step; nothing here calls itself.
    ///
    /// Failure is never fatal: a registration that throws degrades to "no overlay" and is logged, in
    /// keeping with the kernel rule that startup stages fail soft.
    /// </summary>
    internal static class PreviewOverlayRegistration
    {
        private static readonly object Gate = new object();

        private static PreviewOverlayServer? _server;

        /// <summary>The registered server instance, or null when registration never succeeded.</summary>
        internal static PreviewOverlayServer? Server
        {
            get
            {
                lock (Gate)
                {
                    return _server;
                }
            }
        }

        /// <summary>
        /// Adds the overlay server to the built-in DirectContext3D service and activates it alongside
        /// whatever servers are already active. Returns false (logged, never throws) when the service is
        /// unavailable or registration fails. Idempotent: a second call with a server already registered
        /// just re-activates it.
        /// </summary>
        internal static bool TryRegister()
        {
            lock (Gate)
            {
                try
                {
                    var service = ExternalServiceRegistry.GetService(
                        ExternalServices.BuiltInExternalServices.DirectContext3DService) as MultiServerService;
                    if (service == null)
                    {
                        ShimLog.Error("preview overlay unavailable: the DirectContext3D service is not a MultiServerService.");
                        return false;
                    }

                    if (_server == null)
                    {
                        var server = new PreviewOverlayServer();
                        service.AddServer(server);
                        _server = server;
                    }

                    // There is no AddActiveServer: the whole active list must be re-set, preserving the
                    // servers other add-ins already activated.
                    var active = new List<Guid>(service.GetActiveServerIds());
                    if (!active.Contains(PreviewOverlayServer.ServerId))
                    {
                        active.Add(PreviewOverlayServer.ServerId);
                        service.SetActiveServers(active);
                    }

                    ShimLog.Info(string.Format(
                        CultureInfo.InvariantCulture,
                        "preview overlay server registered (id={0}).",
                        PreviewOverlayServer.ServerId));
                    return true;
                }
                catch (Exception ex)
                {
                    ShimLog.Error("preview overlay unavailable: " + ex.Message, ex);
                    return false;
                }
            }
        }

        /// <summary>
        /// Deactivates the overlay server by re-setting the active list without it, and releases its
        /// cached buffers. Never throws; a failure is logged and ignored. The server object itself stays
        /// registered with the service — Revit owns that list for the life of the session.
        /// </summary>
        internal static void TryUnregister()
        {
            lock (Gate)
            {
                try
                {
                    var service = ExternalServiceRegistry.GetService(
                        ExternalServices.BuiltInExternalServices.DirectContext3DService) as MultiServerService;
                    if (service != null)
                    {
                        var remaining = new List<Guid>();
                        foreach (var id in service.GetActiveServerIds())
                        {
                            if (id != PreviewOverlayServer.ServerId)
                            {
                                remaining.Add(id);
                            }
                        }

                        service.SetActiveServers(remaining);
                    }

                    _server?.Reset();
                    ShimLog.Info("preview overlay server deactivated.");
                }
                catch (Exception ex)
                {
                    ShimLog.Error("preview overlay deactivation failed: " + ex.Message, ex);
                }
            }
        }
    }
}
