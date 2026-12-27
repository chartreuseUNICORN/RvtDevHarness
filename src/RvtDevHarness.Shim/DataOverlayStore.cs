using System;
using System.Collections.Generic;
using System.Globalization;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>One layer as the kernel retains it. Immutable once stored.</summary>
    internal sealed class StoredOverlayLayer
    {
        internal StoredOverlayLayer(int documentKey, OverlayLayer layer, long version, DateTime createdUtc)
        {
            DocumentKey = documentKey;
            Layer = layer;
            Version = version;
            CreatedUtc = createdUtc;
            BoundsMin = new[] { double.MaxValue, double.MaxValue, double.MaxValue };
            BoundsMax = new[] { double.MinValue, double.MinValue, double.MinValue };

            foreach (var batch in layer.Batches)
            {
                for (var i = 0; i < batch.Positions.Length; i++)
                {
                    BoundsMin[i % 3] = Math.Min(BoundsMin[i % 3], batch.Positions[i]);
                    BoundsMax[i % 3] = Math.Max(BoundsMax[i % 3], batch.Positions[i]);
                }
            }
        }

        internal int DocumentKey { get; }

        internal OverlayLayer Layer { get; }

        /// <summary>Unique per stored layer, so a renderer can key its buffers on it.</summary>
        internal long Version { get; }

        internal DateTime CreatedUtc { get; }

        internal double[] BoundsMin { get; }

        internal double[] BoundsMax { get; }

        internal bool DrawsIn(int documentKey, long viewId) =>
            DocumentKey == documentKey && Layer.ViewId == viewId;
    }

    /// <summary>
    /// The data overlays being drawn, separate from the pending change preview so that neither can replace or clear
    /// the other. Thread-safe and Revit-free: a document is known only by a key the caller supplies.
    /// </summary>
    internal sealed class DataOverlayStore
    {
        internal const int MaxLayers = 16;

        /// <summary>Across all layers; about 400,000 triangles.</summary>
        internal const int MaxFloats = 3600000;

        internal const int MaxBatchesPerLayer = 512;

        internal const int MaxNameLength = 64;

        private readonly object _lock = new object();

        // Never mutated in place: a frame can go on using the list it read.
        private IReadOnlyList<StoredOverlayLayer> _layers = new StoredOverlayLayer[0];

        private long _lastVersion;

        internal IReadOnlyList<StoredOverlayLayer> Layers
        {
            get
            {
                lock (_lock)
                {
                    return _layers;
                }
            }
        }

        /// <summary>Stores a copy of <paramref name="layer"/>. Returns null, or why it was refused.</summary>
        internal string? Set(int documentKey, OverlayLayer? layer, DateTime nowUtc)
        {
            var copy = Copy(layer, out var problem);
            if (copy == null)
            {
                return problem;
            }

            lock (_lock)
            {
                var next = new List<StoredOverlayLayer>();
                long floats = Floats(copy);
                foreach (var existing in _layers)
                {
                    if (existing.DrawsIn(documentKey, copy.ViewId) && existing.Layer.Name == copy.Name)
                    {
                        continue;
                    }
                    next.Add(existing);
                    floats += Floats(existing.Layer);
                }

                if (next.Count >= MaxLayers)
                {
                    return "there are already " + Text(MaxLayers) + " overlay layers in the open documents; clear one first, with its view active";
                }
                if (floats > MaxFloats)
                {
                    return "the overlay is too large: all layers together may hold " + Text(MaxFloats / 9) + " triangles";
                }

                next.Add(new StoredOverlayLayer(documentKey, copy, ++_lastVersion, nowUtc));
                _layers = next;
                return null;
            }
        }

        /// <summary>Removes one document's layers: of one view or, for 0, of all; by name or, for null, all of them.</summary>
        internal int Clear(int documentKey, long viewId, string? name) => Remove(l =>
            l.DocumentKey == documentKey && (viewId == 0 || l.Layer.ViewId == viewId) && (name == null || l.Layer.Name == name));

        internal int ClearAll() => Remove(_ => true);

        internal IList<OverlayLayerInfo> Describe(int documentKey)
        {
            var list = new List<OverlayLayerInfo>();
            foreach (var stored in Layers)
            {
                if (stored.DocumentKey != documentKey)
                {
                    continue;
                }

                var info = new OverlayLayerInfo
                {
                    Name = stored.Layer.Name,
                    Title = stored.Layer.Title,
                    ViewId = stored.Layer.ViewId,
                    CreatedUtc = stored.CreatedUtc,
                };
                foreach (var batch in stored.Layer.Batches)
                {
                    if (batch.Kind == OverlayBatchKinds.Lines)
                    {
                        info.Segments += batch.Positions.Length / 6;
                    }
                    else
                    {
                        info.Triangles += batch.Positions.Length / 9;
                    }
                }
                list.Add(info);
            }
            return list;
        }

        private int Remove(Predicate<StoredOverlayLayer> match)
        {
            lock (_lock)
            {
                var next = new List<StoredOverlayLayer>(_layers);
                var removed = next.RemoveAll(match);
                if (removed > 0)
                {
                    _layers = next;
                }
                return removed;
            }
        }

        /// <summary>Checks and copies in one pass, so what is drawn cannot be changed after it was checked.</summary>
        private static OverlayLayer? Copy(OverlayLayer? layer, out string? problem)
        {
            problem = null;
            if (layer == null || string.IsNullOrEmpty(layer.Name) || layer.Name.Length > MaxNameLength)
            {
                problem = "an overlay layer needs a name of 1 to " + Text(MaxNameLength) + " characters";
                return null;
            }
            if (layer.ViewId <= 0)
            {
                problem = "an overlay layer needs the view it draws in";
                return null;
            }
            if (layer.Batches == null || layer.Batches.Count == 0 || layer.Batches.Count > MaxBatchesPerLayer)
            {
                problem = "an overlay layer needs 1 to " + Text(MaxBatchesPerLayer) + " batches";
                return null;
            }

            var copy = new OverlayLayer { Name = layer.Name, Title = layer.Title ?? string.Empty, ViewId = layer.ViewId };
            foreach (var batch in layer.Batches)
            {
                var size = batch?.Kind == OverlayBatchKinds.Triangles ? 9 : batch?.Kind == OverlayBatchKinds.Lines ? 6 : 0;
                if (size == 0 || batch!.Positions == null || batch.Positions.Length == 0 || batch.Positions.Length % size != 0)
                {
                    problem = "an overlay batch is not a whole number of triangles or lines";
                    return null;
                }
                if (batch.Positions.Length > MaxFloats)
                {
                    problem = "the overlay is too large";
                    return null;
                }
                if (!(batch.Transparency >= 0 && batch.Transparency <= 1))
                {
                    problem = "overlay transparency must be from 0 to 1";
                    return null;
                }

                var positions = (float[])batch.Positions.Clone();
                foreach (var value in positions)
                {
                    if (float.IsNaN(value) || float.IsInfinity(value))
                    {
                        problem = "an overlay position is not a finite number";
                        return null;
                    }
                }

                copy.Batches.Add(new OverlayBatch
                {
                    Kind = batch.Kind,
                    Positions = positions,
                    Red = batch.Red,
                    Green = batch.Green,
                    Blue = batch.Blue,
                    Transparency = batch.Transparency,
                });
            }
            return copy;
        }

        private static long Floats(OverlayLayer layer)
        {
            long total = 0;
            foreach (var batch in layer.Batches)
            {
                total += batch.Positions.Length;
            }
            return total;
        }

        private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Process-wide holder, same shape as <see cref="PreviewOverlayState"/>.</summary>
    internal static class DataOverlayState
    {
        internal static DataOverlayStore Store { get; } = new DataOverlayStore();
    }
}
