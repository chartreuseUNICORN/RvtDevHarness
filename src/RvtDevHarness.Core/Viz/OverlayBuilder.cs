using System;
using System.Collections.Generic;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Core.Viz
{
    /// <summary>Collects triangles and lines by color and hands them over as overlay batches.</summary>
    internal sealed class OverlayBuilder
    {
        private readonly Dictionary<Rgb, List<float>> _triangles = new Dictionary<Rgb, List<float>>();

        private readonly Dictionary<Rgb, List<float>> _lines = new Dictionary<Rgb, List<float>>();

        internal int TriangleCount { get; private set; }

        internal void AddTriangles(Rgb color, IReadOnlyList<float> positions)
        {
            Get(_triangles, color).AddRange(positions);
            TriangleCount += positions.Count / 9;
        }

        internal void AddShape(VizShape shape, Rgb color)
        {
            switch (shape.Type)
            {
                case "point":
                    foreach (var point in shape.Points)
                    {
                        AddMarker(color, point, shape.Size / 2);
                    }
                    break;

                case "line":
                    var line = Get(_lines, color);
                    for (var i = 1; i < shape.Points.Count; i++)
                    {
                        Put(line, shape.Points[i - 1]);
                        Put(line, shape.Points[i]);
                    }
                    break;

                case "box":
                    AddBox(color, shape.Points[0], shape.Points[1]);
                    break;

                default:
                    var triangles = Get(_triangles, color);
                    foreach (var point in shape.Points)
                    {
                        Put(triangles, point);
                    }
                    TriangleCount += shape.Points.Count / 3;
                    break;
            }
        }

        /// <param name="transparency">Percent; lines are always opaque, so that they stay readable.</param>
        internal List<OverlayBatch> Build(int transparency)
        {
            var batches = new List<OverlayBatch>();
            Emit(batches, _triangles, OverlayBatchKinds.Triangles, transparency / 100.0);
            Emit(batches, _lines, OverlayBatchKinds.Lines, 0);
            return batches;
        }

        /// <summary>An octahedron: reads as a dot from every side, in plan as well as in 3D.</summary>
        private void AddMarker(Rgb color, double[] center, double radius)
        {
            var into = Get(_triangles, color);
            for (var octant = 0; octant < 8; octant++)
            {
                var x = (octant & 1) == 0 ? radius : -radius;
                var y = (octant & 2) == 0 ? radius : -radius;
                var z = (octant & 4) == 0 ? radius : -radius;
                Put(into, new[] { center[0] + x, center[1], center[2] });
                Put(into, new[] { center[0], center[1] + y, center[2] });
                Put(into, new[] { center[0], center[1], center[2] + z });
            }
            TriangleCount += 8;
        }

        private void AddBox(Rgb color, double[] a, double[] b)
        {
            double[] Corner(int i) => new[] { (i & 1) == 0 ? a[0] : b[0], (i & 2) == 0 ? a[1] : b[1], (i & 4) == 0 ? a[2] : b[2] };

            var faces = Get(_triangles, color);
            foreach (var quad in new[]
                     {
                         new[] { 0, 1, 3, 2 }, new[] { 4, 5, 7, 6 }, new[] { 0, 1, 5, 4 },
                         new[] { 2, 3, 7, 6 }, new[] { 0, 2, 6, 4 }, new[] { 1, 3, 7, 5 },
                     })
            {
                foreach (var i in new[] { quad[0], quad[1], quad[2], quad[0], quad[2], quad[3] })
                {
                    Put(faces, Corner(i));
                }
            }
            TriangleCount += 12;

            var edges = Get(_lines, color);
            for (var i = 0; i < 8; i++)
            {
                for (var bit = 1; bit < 8; bit <<= 1)
                {
                    if ((i & bit) == 0)
                    {
                        Put(edges, Corner(i));
                        Put(edges, Corner(i | bit));
                    }
                }
            }
        }

        private static List<float> Get(Dictionary<Rgb, List<float>> from, Rgb color)
        {
            if (!from.TryGetValue(color, out var list))
            {
                list = new List<float>();
                from[color] = list;
            }
            return list;
        }

        private static void Put(List<float> into, double[] point)
        {
            into.Add((float)point[0]);
            into.Add((float)point[1]);
            into.Add((float)point[2]);
        }

        private static void Emit(List<OverlayBatch> into, Dictionary<Rgb, List<float>> from, string kind, double transparency)
        {
            foreach (var pair in from)
            {
                if (pair.Value.Count > 0)
                {
                    into.Add(new OverlayBatch
                    {
                        Kind = kind,
                        Positions = pair.Value.ToArray(),
                        Red = pair.Key.R,
                        Green = pair.Key.G,
                        Blue = pair.Key.B,
                        Transparency = transparency,
                    });
                }
            }
        }
    }
}
