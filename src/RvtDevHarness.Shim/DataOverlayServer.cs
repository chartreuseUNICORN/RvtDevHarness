using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.DirectContext3D;
using Autodesk.Revit.DB.ExternalService;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The DirectContext3D server that draws the data overlays in <see cref="DataOverlayState"/>. It is a second server
    /// beside <see cref="PreviewOverlayServer"/>, so an agent's data overlay never changes what a pending preview shows
    /// the human. Kernel-side for the same reason as that one: Revit holds the server for the whole session.
    ///
    /// A layer draws only while its view shows the <see cref="VisualizationFrame"/>, so a person who closes that frame in
    /// Revit has also removed the overlay.
    ///
    /// The rendering recipe (position-only vertices, colour and transparency on the effect) is the one established
    /// live for the preview; see <see cref="PreviewOverlayStyle"/>. Revit calls every member on the UI thread.
    /// </summary>
    internal sealed class DataOverlayServer : IDirectContext3DServer
    {
        internal static readonly Guid ServerId = new Guid("7e0b5f0c-52c6-4b0a-9d5e-3f1c8a64d2b7");

        /// <summary>Whole triangles and whole lines both, and within the 16-bit index range.</summary>
        internal const int VerticesPerChunk = 64998;

        private readonly Dictionary<long, List<Buffers>> _buffers = new Dictionary<long, List<Buffers>>();

        /// <summary>Layers that failed once and get a second try with new buffers, and those that failed again.</summary>
        private readonly HashSet<long> _retried = new HashSet<long>();

        private readonly HashSet<long> _failed = new HashSet<long>();

        public string GetName() => "RvtDevHarness data overlay";

        public string GetDescription() => "Draws temporary data overlays requested through rvtharness.";

        public string GetVendorId() => PreviewOverlayServer.VendorIdString;

        public Guid GetServerId() => ServerId;

        public ExternalServiceId GetServiceId() => ExternalServices.BuiltInExternalServices.DirectContext3DService;

        public string GetApplicationId() => string.Empty;

        public string GetSourceId() => string.Empty;

        public bool UsesHandles() => false;

        public bool CanExecute(View view)
        {
            try
            {
                // Buffers alone are a reason too: RenderScene releases those of the last cleared layer.
                return (view is View3D || view is ViewPlan || view is ViewSection) && (_buffers.Count > 0 || For(view).Count > 0);
            }
            catch (Exception ex)
            {
                ShimLog.Debug("data overlay: CanExecute failed; not drawing.", ex);
                return false;
            }
        }

        public bool UseInTransparentPass(View view) => true;

        public Outline? GetBoundingBox(View? view)
        {
            try
            {
                if (view == null || For(view).Count == 0 || !ShowsFrame(view))
                {
                    return null;
                }

                Outline? all = null;
                foreach (var stored in For(view))
                {
                    var min = new XYZ(stored.BoundsMin[0], stored.BoundsMin[1], stored.BoundsMin[2]);
                    var max = new XYZ(stored.BoundsMax[0], stored.BoundsMax[1], stored.BoundsMax[2]);
                    if (all == null)
                    {
                        all = new Outline(min, max);
                    }
                    else
                    {
                        all.AddPoint(min);
                        all.AddPoint(max);
                    }
                }
                return all;
            }
            catch (Exception ex)
            {
                ShimLog.Debug("data overlay: GetBoundingBox failed; reporting no bounds.", ex);
                return null;
            }
        }

        public void RenderScene(View view, DisplayStyle displayStyle)
        {
            try
            {
                DropStale();
                var layers = For(view);
                if (layers.Count == 0 || !ShowsFrame(view))
                {
                    return;
                }

                var transparentPass = DrawContext.IsTransparentPass();
                foreach (var stored in layers)
                {
                    if (!_failed.Contains(stored.Version))
                    {
                        Draw(stored, transparentPass);
                    }
                }
            }
            catch (Exception ex)
            {
                ShimLog.Debug("data overlay: a frame was not drawn.", ex);
            }
        }

        internal void Reset()
        {
            foreach (var list in _buffers.Values)
            {
                DisposeAll(list);
            }
            _buffers.Clear();
            _retried.Clear();
            _failed.Clear();
        }

        /// <summary>The key a document's layers are stored under; Revit defines it as the same for every instance of one open document.</summary>
        internal static int KeyOf(Document document) => document.GetHashCode();

        private static bool ShowsFrame(View view) =>
            view.IsTemporaryViewPropertiesModeEnabled() &&
            (view.TemporaryViewModes?.CustomTitle ?? string.Empty).StartsWith(VisualizationFrame.TitlePrefix, StringComparison.Ordinal);

        private static List<StoredOverlayLayer> For(View view)
        {
            var found = new List<StoredOverlayLayer>();
            var layers = DataOverlayState.Store.Layers;
            if (layers.Count == 0)
            {
                return found;
            }

            var key = KeyOf(view.Document);
#if R23
            long viewId = view.Id.IntegerValue;
#else
            var viewId = view.Id.Value;
#endif
            foreach (var stored in layers)
            {
                if (stored.DrawsIn(key, viewId))
                {
                    found.Add(stored);
                }
            }
            return found;
        }

        private void Draw(StoredOverlayLayer stored, bool transparentPass)
        {
            try
            {
                if (!_buffers.TryGetValue(stored.Version, out var list) || !list.TrueForAll(b => b.Usable))
                {
                    if (list != null)
                    {
                        DisposeAll(list);
                    }
                    list = new List<Buffers>();
                    _buffers[stored.Version] = list;
                    foreach (var batch in stored.Layer.Batches)
                    {
                        AddBuffers(batch, list);
                    }
                }

                foreach (var buffers in list)
                {
                    if (buffers.Transparent == transparentPass)
                    {
                        buffers.Flush();
                    }
                }
            }
            catch (Exception ex)
            {
                if (_buffers.TryGetValue(stored.Version, out var broken))
                {
                    DisposeAll(broken);
                    _buffers.Remove(stored.Version);
                }
                if (_retried.Add(stored.Version))
                {
                    // Graphics resources can become invalid between the check and the draw; the next frame rebuilds them.
                    ShimLog.Debug("data overlay: a layer was not drawn; trying again.", ex);
                    return;
                }

                // Once per layer: Revit asks again on every frame.
                _failed.Add(stored.Version);
                ShimLog.Error("data overlay: layer '" + stored.Layer.Name + "' could not be drawn and is skipped.", ex);
            }
        }

        /// <summary>Releases the buffers of layers that were cleared or replaced.</summary>
        private void DropStale()
        {
            var live = new HashSet<long>();
            foreach (var stored in DataOverlayState.Store.Layers)
            {
                live.Add(stored.Version);
            }

            foreach (var version in new List<long>(_buffers.Keys))
            {
                if (!live.Contains(version))
                {
                    DisposeAll(_buffers[version]);
                    _buffers.Remove(version);
                }
            }
            _retried.IntersectWith(live);
            _failed.IntersectWith(live);
        }

        private static void AddBuffers(OverlayBatch batch, List<Buffers> into)
        {
            var total = batch.Positions.Length / 3;
            for (var first = 0; first < total; first += VerticesPerChunk)
            {
                into.Add(new Buffers(batch, first, Math.Min(VerticesPerChunk, total - first)));
            }
        }

        private static void DisposeAll(List<Buffers> list)
        {
            foreach (var buffers in list)
            {
                buffers.Dispose();
            }
        }

        private sealed class Buffers : IDisposable
        {
            private readonly VertexBuffer _vertices;
            private readonly IndexBuffer _indices;
            private readonly VertexFormat _format;
            private readonly EffectInstance _effect;
            private readonly PrimitiveType _primitive;
            private readonly int _vertexCount;
            private readonly int _indexCount;
            private readonly int _primitiveCount;

            internal Buffers(OverlayBatch batch, int first, int count)
            {
                var lines = batch.Kind == OverlayBatchKinds.Lines;
                Transparent = batch.Transparency > 0;
                _primitive = lines ? PrimitiveType.LineList : PrimitiveType.TriangleList;
                _vertexCount = count;
                _primitiveCount = count / (lines ? 2 : 3);
                _indexCount = _primitiveCount * (lines ? IndexLine.GetSizeInShortInts() : IndexTriangle.GetSizeInShortInts());

                var floats = count * VertexPosition.GetSizeInFloats();
                _vertices = new VertexBuffer(floats);
                _vertices.Map(floats);
                var vertexStream = _vertices.GetVertexStreamPosition();
                for (var v = first; v < first + count; v++)
                {
                    vertexStream.AddVertex(new VertexPosition(
                        new XYZ(batch.Positions[v * 3], batch.Positions[(v * 3) + 1], batch.Positions[(v * 3) + 2])));
                }
                _vertices.Unmap();

                _indices = new IndexBuffer(_indexCount);
                _indices.Map(_indexCount);
                if (lines)
                {
                    var stream = _indices.GetIndexStreamLine();
                    for (var i = 0; i < count; i += 2)
                    {
                        stream.AddLine(new IndexLine(i, i + 1));
                    }
                }
                else
                {
                    var stream = _indices.GetIndexStreamTriangle();
                    for (var i = 0; i < count; i += 3)
                    {
                        stream.AddTriangle(new IndexTriangle(i, i + 1, i + 2));
                    }
                }
                _indices.Unmap();

                _format = new VertexFormat(VertexFormatBits.Position);
                _effect = new EffectInstance(VertexFormatBits.Position);
                _effect.SetColor(new Color(batch.Red, batch.Green, batch.Blue));
                if (Transparent)
                {
                    _effect.SetTransparency(batch.Transparency);
                }
            }

            internal bool Transparent { get; }

            internal bool Usable => _vertices.IsValid() && _indices.IsValid() && _format.IsValid() && _effect.IsValid();

            internal void Flush() => DrawContext.FlushBuffer(
                _vertices, _vertexCount, _indices, _indexCount, _format, _effect, _primitive, 0, _primitiveCount);

            public void Dispose()
            {
                _effect.Dispose();
                _format.Dispose();
                _indices.Dispose();
                _vertices.Dispose();
            }
        }
    }

    /// <summary>
    /// Adds and removes the one <see cref="DataOverlayServer"/>. Both methods need a valid Revit API context on the UI
    /// thread, and neither throws: without the server, overlays are refused and everything else works.
    /// </summary>
    internal static class DataOverlayRegistration
    {
        private static DataOverlayServer? _server;

        internal static bool Active { get; private set; }

        internal static bool TryRegister()
        {
            try
            {
                var service = Service();
                if (service == null)
                {
                    return false;
                }

                if (_server == null)
                {
                    var server = new DataOverlayServer();
                    service.AddServer(server);
                    _server = server;
                }

                // The active list is set as a whole, so other add-ins' servers have to be passed back in.
                var active = new List<Guid>(service.GetActiveServerIds());
                if (!active.Contains(DataOverlayServer.ServerId))
                {
                    active.Add(DataOverlayServer.ServerId);
                    service.SetActiveServers(active);
                }
                Active = true;
                return true;
            }
            catch (Exception ex)
            {
                ShimLog.Error("data overlay server not registered; overlays are unavailable.", ex);
                return false;
            }
        }

        internal static void TryUnregister()
        {
            Active = false;
            try
            {
                DataOverlayState.Store.ClearAll();
                var service = Service();
                if (service != null)
                {
                    var active = new List<Guid>(service.GetActiveServerIds());
                    if (active.Remove(DataOverlayServer.ServerId))
                    {
                        service.SetActiveServers(active);
                    }
                }
                _server?.Reset();
            }
            catch (Exception ex)
            {
                ShimLog.Error("data overlay server could not be removed.", ex);
            }
        }

        private static MultiServerService? Service() => ExternalServiceRegistry.GetService(
            ExternalServices.BuiltInExternalServices.DirectContext3DService) as MultiServerService;
    }
}
