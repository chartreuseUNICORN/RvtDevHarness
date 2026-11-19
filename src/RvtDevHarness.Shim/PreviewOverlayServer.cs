using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
    /// transparent triangles in 3D, plan and section views (see <see cref="CanExecute"/>; A1 still open).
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
    ///
    /// Appearance is NOT hard-coded: every colour, transparency, pass and normal decision comes from
    /// <see cref="PreviewOverlayStyle"/>, which a human can override live through
    /// <c>%LOCALAPPDATA%\RvtDevHarness\preview-overlay.json</c> while Revit stays open. Read that class
    /// first — it carries the research behind the defaults and the instruction to bake the winning
    /// values back in (and delete the file) once the live log row settles.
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

        /// <summary>
        /// How often the overlay style override file is re-stat'ed, in milliseconds. Revit calls
        /// <see cref="RenderScene"/> many times a second, so a <see cref="File.Exists(string)"/> +
        /// <see cref="File.GetLastWriteTimeUtc(string)"/> on every single frame would be gratuitous;
        /// twice a second is still instant to a human editing the file.
        /// </summary>
        private const int StyleRecheckMillis = 500;

        /// <summary>
        /// Maximum vertices per buffer pair. DirectContext3D index buffers are SHORT-based, so a single
        /// buffer cannot address more than 65535 vertices; meshes above this are split into chunks that
        /// are re-indexed independently.
        /// </summary>
        internal const int MaxVerticesPerChunk = 65000;

        private readonly object _lock = new object();

        private readonly List<BufferSet> _buffers = new List<BufferSet>();

        /// <summary>The <c>PrimitiveType.LineList</c> buffers for the mesh's triangle edges; empty when edges are off.</summary>
        private readonly List<BufferSet> _edgeBuffers = new List<BufferSet>();

        private long _rebuiltForVersion = -1;

        private VertexFormat? _vertexFormat;

        private EffectInstance? _effect;

        /// <summary>Always <c>VertexFormatBits.Position</c>: an edge is a line, it carries no normal or vertex colour.</summary>
        private VertexFormat? _edgeVertexFormat;

        private EffectInstance? _edgeEffect;

        /// <summary>Mesh version whose edge extraction already reported a truncation; keeps that to one line.</summary>
        private long _edgeTruncatedVersion = -1;

        /// <summary>Version whose edge-buffer rebuild already logged a failure; keeps that to one line per mesh.</summary>
        private long _lastEdgeFailureVersion = -1;

        /// <summary>
        /// Version whose render already logged a failure; keeps the log to one line per mesh.
        /// long.MinValue rather than -1: a mesh version genuinely defaults to -1 (see <see cref="RenderScene"/>)
        /// when a failure is thrown before the store read assigns it, and -1 == -1 would then look
        /// already-logged and suppress the very first failure line.
        /// </summary>
        private long _lastFailedVersion = long.MinValue;

        /// <summary>Absolute path of the optional live style override; empty when it could not be resolved.</summary>
        private readonly string _stylePath;

        /// <summary>The effective style. Replaced wholesale (never mutated) so a reader under the lock sees a consistent snapshot.</summary>
        private PreviewOverlayStyle _style = PreviewOverlayStyle.Default;

        /// <summary><see cref="PreviewOverlayStyle.Describe"/> of <see cref="_style"/>; the change stamp and the logged text.</summary>
        private string _styleStamp = PreviewOverlayStyle.Default.Describe();

        /// <summary>Last-write ticks of the override file, or -1 when it does not exist.</summary>
        private long _styleFileTicks = -1;

        /// <summary>False until the override file has been stat'ed once, so the first frame always reads it.</summary>
        private bool _styleChecked;

        /// <summary><see cref="Environment.TickCount"/> of the last stat, to throttle to <see cref="StyleRecheckMillis"/>.</summary>
        private int _lastStyleCheckTick;

        /// <summary>Last style diagnostic logged; keeps a permanently malformed file to one error line.</summary>
        private string? _lastStyleDiagnostic;

        /// <summary>Set when the style changed, to force a rebuild even though the mesh version did not move.</summary>
        private bool _styleDirty;

        /// <summary>"version|style stamp" already logged, so the effective style is reported once per combination.</summary>
        private string _loggedStyleKey = string.Empty;

        /// <summary>
        /// Resolves the live style override path once. A failure here is not fatal: an empty path simply
        /// means the built-in <see cref="PreviewOverlayStyle.Default"/> is used for the whole session.
        /// </summary>
        internal PreviewOverlayServer()
        {
            var path = string.Empty;
            try
            {
                path = PreviewOverlayStyle.PathFor(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            }
            catch (Exception ex)
            {
                ShimLog.Debug("preview overlay: could not resolve the style override path; using built-in defaults.", ex);
            }

            _stylePath = path;
        }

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
        /// 3D views, plans (<see cref="ViewPlan"/>: floor, ceiling, area and structural plans) and
        /// sections (<see cref="ViewSection"/>: sections, elevations, details and callouts of them). Whether
        /// DirectContext3D geometry actually draws in the projected views, and how view range, crop and far
        /// clip treat it, is still design assumption A1 (§12): a live observable, open until the "UI cleanup
        /// live checks" rows in §13 pass. Deliberately NOT <c>=&gt; true</c>: sheets, drafting views and
        /// schedules (none of which is a <see cref="View3D"/>, <see cref="ViewPlan"/> or
        /// <see cref="ViewSection"/>) are untested and stay excluded.
        /// </summary>
        public bool CanExecute(View view) => view is View3D || view is ViewPlan || view is ViewSection;

        /// <summary>
        /// True while the overlay is translucent, so it is submitted during Revit's transparent pass —
        /// matching RevitLookup's production servers, which gate this on "am I actually transparent"
        /// (<c>...\Core\Visualization\SolidVisualizationServer.cs:52</c>). <see cref="RenderScene"/>
        /// independently refuses to draw in a pass the style has turned off.
        ///
        /// The style is refreshed here as well as in <see cref="RenderScene"/>: Revit asks this question
        /// first, so a human who has just edited the override file to switch passes sees it take effect
        /// on the same frame rather than the next one.
        ///
        /// ORed with <see cref="PreviewOverlayStyle.NeedsTransparentPass"/>: the surface's own pass
        /// decision (<see cref="PreviewOverlayStyle.DrawInTransparentPass"/>) says nothing about the
        /// edges, so an opaque-pass-only surface whose <c>edgePass</c> is "transparent" or "both" must
        /// still get a transparent-pass callback or its edges would never be submitted there.
        /// </summary>
        public bool UseInTransparentPass(View view)
        {
            lock (_lock)
            {
                RefreshStyle();
                return _style.DrawInTransparentPass || _style.NeedsTransparentPass();
            }
        }

        /// <summary>
        /// The mesh's bounding box, so Revit culls correctly and zoom-to-fit behaves. Returns null when
        /// nothing is pending.
        /// </summary>
        // Partly verified: the return type Outline is confirmed by RevitLookup's servers, which build one
        // from the geometry's bounding box and never return null
        // (C:\Users\mattycakes\source\repos\PowerBuilder\RevitLookup\source\RevitLookup\Core\Visualization\
        // SolidVisualizationServer.cs GetBoundingBox). What a NULL return means is still unverified — no
        // sample on this machine returns one; "no bounds / do not cull me" remains the assumption.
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
        // Verified: RevitLookup's servers return string.Empty from both GetApplicationId and GetSourceId
        // (C:\Users\mattycakes\source\repos\PowerBuilder\RevitLookup\source\RevitLookup\Core\Visualization\
        // SolidVisualizationServer.cs, the GetApplicationId/GetSourceId expression members).
        public string GetApplicationId() => string.Empty;

        /// <summary>Empty: the overlay has no source element.</summary>
        // Verified — see GetApplicationId.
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
                lock (_lock)
                {
                    RefreshStyle();
                    var style = _style;

                    // Which passes the overlay participates in is a style decision, so that a black or
                    // invisible render can be diagnosed live. The SURFACE defaults follow RevitLookup's
                    // rule (transparent pass while it is actually translucent). The EDGES' pass is its own
                    // knob, style.EdgePass: "opaque" (the default — RevitLookup flushes its edge buffer
                    // unconditionally, i.e. in both passes, but that double-draws every line and lets a
                    // translucent surface wash the lines out, so opaque-only keeps them crisp and is why
                    // the wireframe is readable at all when the surface is 80% transparent), "transparent",
                    // or "both".
                    var isTransparentPass = DrawContext.IsTransparentPass();
                    var drawSurface = isTransparentPass ? style.DrawInTransparentPass : style.DrawInOpaquePass;

                    bool drawEdges;
                    if (!style.Edges)
                    {
                        drawEdges = false;
                    }
                    else if (string.Equals(style.EdgePass, PreviewOverlayStyle.EdgePassTransparent, StringComparison.Ordinal))
                    {
                        drawEdges = isTransparentPass;
                    }
                    else if (string.Equals(style.EdgePass, PreviewOverlayStyle.EdgePassBoth, StringComparison.Ordinal))
                    {
                        drawEdges = true;
                    }
                    else
                    {
                        drawEdges = !isTransparentPass;
                    }

                    if (!drawSurface && !drawEdges)
                    {
                        return;
                    }

                    // One lock acquisition in the store: reading Current and Version separately can
                    // interleave with a Set between the two and pair the OLD mesh with the NEW version,
                    // which would then be cached as up to date and never rebuilt.
                    if (!PreviewOverlayState.Store.TryGet(out var mesh, out version) ||
                        mesh == null || mesh.Indices.Length < 3 || mesh.Positions.Length < 3)
                    {
                        return;
                    }

                    // Keyed on "which version did Rebuild last run for", NOT on "do I hold usable buffers":
                    // a mesh whose triangles all index out of range legitimately produces ZERO chunks, and
                    // BuffersUsable() is false for an empty set — so keying on it alone would re-run
                    // Rebuild (and its allocation + log line) on every single frame for such a mesh.
                    // _styleDirty is the third trigger: an edited override file must take effect even
                    // though the mesh version has not moved.
                    if (version != _rebuiltForVersion || _styleDirty || (_buffers.Count > 0 && !BuffersUsable()))
                    {
                        Rebuild(mesh, version, style);
                    }

                    if (drawSurface && _vertexFormat != null && _effect != null)
                    {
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
                                set.PrimitiveCount);
                        }
                    }

                    if (drawEdges && _edgeVertexFormat != null && _edgeEffect != null)
                    {
                        foreach (var set in _edgeBuffers)
                        {
                            DrawContext.FlushBuffer(
                                set.Vertices,
                                set.VertexCount,
                                set.Indices,
                                set.IndexCount,
                                _edgeVertexFormat,
                                _edgeEffect,
                                PrimitiveType.LineList,
                                0,
                                set.PrimitiveCount);
                        }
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
                Dispose(_edgeEffect);
                Dispose(_edgeVertexFormat);
                _effect = null;
                _vertexFormat = null;
                _edgeEffect = null;
                _edgeVertexFormat = null;
                _rebuiltForVersion = -1;
                _edgeTruncatedVersion = -1;

                // Force the next frame to re-stat the override file and re-log the effective style,
                // so a re-registered server does not silently reuse a stale snapshot.
                _styleChecked = false;
                _styleFileTicks = -1;
                _styleDirty = false;
                _loggedStyleKey = string.Empty;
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

            foreach (var set in _edgeBuffers)
            {
                if (!set.Vertices.IsValid() || !set.Indices.IsValid())
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Re-stats the live style override file (throttled to <see cref="StyleRecheckMillis"/>) and
        /// swaps in a changed style, marking the buffers dirty. Caller must hold <see cref="_lock"/>.
        /// Never throws: a stat or parse failure leaves whatever style is already in effect.
        /// </summary>
        private void RefreshStyle()
        {
            try
            {
                if (_stylePath.Length == 0)
                {
                    return;
                }

                // Unchecked so the comparison stays correct across Environment.TickCount's 32-bit wrap.
                var now = Environment.TickCount;
                if (_styleChecked && unchecked(now - _lastStyleCheckTick) < StyleRecheckMillis)
                {
                    return;
                }

                _lastStyleCheckTick = now;

                var ticks = File.Exists(_stylePath) ? File.GetLastWriteTimeUtc(_stylePath).Ticks : -1L;
                if (_styleChecked && ticks == _styleFileTicks)
                {
                    return;
                }

                _styleChecked = true;
                _styleFileTicks = ticks;

                var style = PreviewOverlayStyle.LoadOrDefault(_stylePath, out var diagnostic);
                if (diagnostic != null && !string.Equals(diagnostic, _lastStyleDiagnostic, StringComparison.Ordinal))
                {
                    ShimLog.Error(diagnostic);
                }

                _lastStyleDiagnostic = diagnostic;

                var stamp = style.Describe();
                if (string.Equals(stamp, _styleStamp, StringComparison.Ordinal))
                {
                    // The file was touched but says the same thing; nothing to rebuild.
                    return;
                }

                _style = style;
                _styleStamp = stamp;
                _styleDirty = true;
            }
            catch (Exception ex)
            {
                ShimLog.Debug("preview overlay: could not refresh the style override; keeping the style in effect.", ex);
            }
        }

        private void Rebuild(PreviewMesh mesh, long version, PreviewOverlayStyle style)
        {
            DropBuffers();

            // THE recipe, per PreviewOverlayStyle.Default: position-only vertices, colour and
            // transparency on the EffectInstance. RevitLookup builds every surface this way
            // (C:\Users\mattycakes\source\repos\PowerBuilder\RevitLookup\source\RevitLookup\Core\
            // Visualization\Helpers\RenderHelper.cs, MapSurfaceBuffer: FormatBits = VertexFormatBits.
            // Position, GetVertexStreamPosition, VertexPosition(XYZ); and BoundingBoxVisualizationServer.cs
            // UpdateEffects: SetColor + SetTransparency on an EffectInstance built from those same bits).
            // The PositionNormalColored branch below is kept only so the refuted experiments can be
            // re-run from the override file without a rebuild — both rendered the wrong colour live.
            var positionOnly = style.IsPositionOnly;
            var formatBits = positionOnly ? VertexFormatBits.Position : VertexFormatBits.PositionNormalColored;

            // Rebuilt unconditionally rather than cached: both the format bits and the effect's colour /
            // transparency come from the style, and a rebuild is exactly when those may have just changed.
            Dispose(_vertexFormat);
            _vertexFormat = new VertexFormat(formatBits);

            Dispose(_effect);
            var effect = new EffectInstance(formatBits);

            if (style.ApplyEffectColor)
            {
                effect.SetColor(new Color((byte)style.Red, (byte)style.Green, (byte)style.Blue));
            }

            // Verified 0..1 with 0 = opaque: RevitLookup feeds this from a 0..100 UI percentage as
            // value / 100 (ViewModels\Visualization\FaceVisualizationViewModel.cs:137) and treats
            // transparency > 0 as "this object belongs in the transparent pass".
            if (style.ApplyEffectTransparency)
            {
                effect.SetTransparency(style.EffectTransparency);
            }

            _effect = effect;

            // The fourth argument is TRANSPARENCY, not alpha: the local API index lists the matching
            // accessors as ColorWithTransparency.GetTransparency / SetTransparency(UInt32)
            // (...\.claude\skills\revit-api\references\2024\Autodesk.Revit.DB.2.B-D.md:4053-4063), so
            // 0 = opaque and 255 = fully transparent. Unused on the position-only (default) path.
            var colour = style.UseEffectColorOnly
                ? new ColorWithTransparency(255, 255, 255, 0)
                : new ColorWithTransparency(
                    (uint)style.Red,
                    (uint)style.Green,
                    (uint)style.Blue,
                    (uint)style.VertexTransparency);

            // Verified static: RevitLookup calls all of these with no receiver —
            // VertexPosition.GetSizeInFloats(), IndexTriangle.GetSizeInShortInts(),
            // IndexLine.GetSizeInShortInts() (…\Core\Visualization\Helpers\RenderHelper.cs,
            // MapSurfaceBuffer / MapBoundingBoxEdgeBuffer).
            var floatsPerVertex = positionOnly
                ? VertexPosition.GetSizeInFloats()
                : VertexPositionNormalColored.GetSizeInFloats();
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
                if (positionOnly)
                {
                    var vertexStream = vertexBuffer.GetVertexStreamPosition();
                    for (var v = 0; v < vertexCount; v++)
                    {
                        var i = v * 3;
                        vertexStream.AddVertex(new VertexPosition(
                            new XYZ(chunk.Positions[i], chunk.Positions[i + 1], chunk.Positions[i + 2])));
                    }
                }
                else
                {
                    var vertexStream = vertexBuffer.GetVertexStreamPositionNormalColored();
                    for (var v = 0; v < vertexCount; v++)
                    {
                        var i = v * 3;
                        var position = new XYZ(chunk.Positions[i], chunk.Positions[i + 1], chunk.Positions[i + 2]);
                        var normal = NormalAt(chunk.Normals, i, style.FlipNormals);
                        vertexStream.AddVertex(new VertexPositionNormalColored(position, normal, colour));
                    }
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

            try
            {
                RebuildEdges(mesh, version, style);
            }
            catch (Exception ex)
            {
                // An edge-buffer failure must not discard a good surface or start a per-frame rebuild
                // loop (verifier 2026-09-14): drop whatever edge state got partially built and continue,
                // so _rebuiltForVersion below still commits and the surface keeps rendering.
                foreach (var set in _edgeBuffers)
                {
                    Dispose(set.Vertices);
                    Dispose(set.Indices);
                }

                _edgeBuffers.Clear();
                Dispose(_edgeEffect);
                Dispose(_edgeVertexFormat);
                _edgeEffect = null;
                _edgeVertexFormat = null;

                if (version != _lastEdgeFailureVersion)
                {
                    _lastEdgeFailureVersion = version;
                    ShimLog.Error(
                        string.Format(
                            CultureInfo.InvariantCulture,
                            "preview overlay: edge rebuild failed for mesh version {0}; drawing the surface without edges.",
                            version),
                        ex);
                }
            }

            _rebuiltForVersion = version;
            _styleDirty = false;

            ShimLog.Debug(string.Format(
                CultureInfo.InvariantCulture,
                "preview overlay: built {0} surface + {1} edge buffer set(s) for mesh version {2} ({3} triangles, mode={4}).",
                _buffers.Count,
                _edgeBuffers.Count,
                version,
                mesh.TriangleCount,
                mesh.OverlayMode));

            // One INFO line per (mesh version, style stamp): this is the row a human reads back while
            // tuning preview-overlay.json, so it must appear whenever either half changes and never
            // repeat on an unchanged frame.
            var styleKey = version.ToString(CultureInfo.InvariantCulture) + "|" + _styleStamp;
            if (!string.Equals(styleKey, _loggedStyleKey, StringComparison.Ordinal))
            {
                _loggedStyleKey = styleKey;
                ShimLog.Info("preview overlay style: " + _styleStamp);
            }
        }

        /// <summary>
        /// Builds the <c>PrimitiveType.LineList</c> buffers for the mesh's unique triangle edges. Caller
        /// must hold <see cref="_lock"/> and must already have dropped the previous buffers.
        ///
        /// The edge buffer is ALWAYS position-only with its own <c>EffectInstance</c>, independently of
        /// what the surface format is — RevitLookup does the same
        /// (<c>...\Core\Visualization\BoundingBoxVisualizationServer.cs</c> <c>UpdateEffects</c> gives
        /// <c>_edgeBuffer</c> its own effect with only <c>SetColor</c>), and a line has no normal or
        /// vertex colour to carry anyway.
        /// </summary>
        private void RebuildEdges(PreviewMesh mesh, long version, PreviewOverlayStyle style)
        {
            Dispose(_edgeEffect);
            _edgeEffect = null;
            Dispose(_edgeVertexFormat);
            _edgeVertexFormat = null;

            if (!style.Edges)
            {
                return;
            }

            var edges = PreviewEdgeExtractor.Extract(mesh.Positions, mesh.Indices, out var truncated);
            if (truncated)
            {
                // Once per mesh version: a dense mesh must not print this on every rebuild.
                if (version != _edgeTruncatedVersion)
                {
                    _edgeTruncatedVersion = version;
                    ShimLog.Info(string.Format(
                        CultureInfo.InvariantCulture,
                        "preview overlay: mesh version {0} has more than {1} unique edges; drawing the surface without edges.",
                        version,
                        PreviewEdgeExtractor.MaxEdges));
                }

                return;
            }

            if (edges.Length < 2)
            {
                return;
            }

            _edgeVertexFormat = new VertexFormat(VertexFormatBits.Position);
            var edgeEffect = new EffectInstance(VertexFormatBits.Position);
            edgeEffect.SetColor(new Color((byte)style.EdgeRed, (byte)style.EdgeGreen, (byte)style.EdgeBlue));

            // RevitLookup's edge effects get SetColor only; guarding SetTransparency keeps the recipe
            // identical to that at the default (fully opaque) edge transparency.
            if (style.EdgeTransparency > 0)
            {
                edgeEffect.SetTransparency(style.EdgeTransparency);
            }

            _edgeEffect = edgeEffect;

            var floatsPerVertex = VertexPosition.GetSizeInFloats();
            var shortsPerLine = IndexLine.GetSizeInShortInts();

            foreach (var chunk in PreviewEdgeExtractor.Chunk(mesh.Positions, edges, MaxVerticesPerChunk))
            {
                var vertexCount = chunk.Positions.Length / 3;
                var lineCount = chunk.Indices.Length / 2;
                if (vertexCount == 0 || lineCount == 0)
                {
                    continue;
                }

                var vertexBuffer = new VertexBuffer(vertexCount * floatsPerVertex);
                vertexBuffer.Map(vertexCount * floatsPerVertex);
                var vertexStream = vertexBuffer.GetVertexStreamPosition();
                for (var v = 0; v < vertexCount; v++)
                {
                    var i = v * 3;
                    vertexStream.AddVertex(new VertexPosition(
                        new XYZ(chunk.Positions[i], chunk.Positions[i + 1], chunk.Positions[i + 2])));
                }

                vertexBuffer.Unmap();

                var indexCount = lineCount * shortsPerLine;
                var indexBuffer = new IndexBuffer(indexCount);
                indexBuffer.Map(indexCount);
                var indexStream = indexBuffer.GetIndexStreamLine();
                for (var l = 0; l < lineCount; l++)
                {
                    var i = l * 2;
                    indexStream.AddLine(new IndexLine(chunk.Indices[i], chunk.Indices[i + 1]));
                }

                indexBuffer.Unmap();

                _edgeBuffers.Add(new BufferSet(vertexBuffer, vertexCount, indexBuffer, indexCount, lineCount));
            }
        }

        private static XYZ NormalAt(float[] normals, int offset, bool flip)
        {
            if (normals.Length < offset + 3)
            {
                return flip ? -XYZ.BasisZ : XYZ.BasisZ;
            }

            double x = normals[offset];
            double y = normals[offset + 1];
            double z = normals[offset + 2];
            var length = Math.Sqrt((x * x) + (y * y) + (z * z));
            if (length < 1e-9)
            {
                // Degenerate normal (a zero-area triangle, or a capture that could not compute one).
                // Any unit vector keeps the buffer well-formed; Z-up is the least surprising.
                return flip ? -XYZ.BasisZ : XYZ.BasisZ;
            }

            if (flip)
            {
                length = -length;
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

            foreach (var set in _edgeBuffers)
            {
                Dispose(set.Vertices);
                Dispose(set.Indices);
            }

            _edgeBuffers.Clear();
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
            public BufferSet(VertexBuffer vertices, int vertexCount, IndexBuffer indices, int indexCount, int primitiveCount)
            {
                Vertices = vertices;
                VertexCount = vertexCount;
                Indices = indices;
                IndexCount = indexCount;
                PrimitiveCount = primitiveCount;
            }

            public VertexBuffer Vertices { get; }

            public int VertexCount { get; }

            public IndexBuffer Indices { get; }

            public int IndexCount { get; }

            /// <summary>Triangles for a surface buffer, line segments for an edge buffer.</summary>
            public int PrimitiveCount { get; }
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
