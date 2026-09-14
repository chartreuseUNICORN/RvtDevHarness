using System;
using System.Collections.Generic;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Core
{
    /// <summary>
    /// Accumulates triangles into the flat position/normal/index arrays a <see cref="PreviewMesh"/>
    /// carries, tracking the bounding box as it goes.
    ///
    /// Deliberately Revit-free: it takes plain xyz doubles, so the whole budgeting and box-fallback
    /// arithmetic behind the overlay is link-compiled into the Revit-free unit tests (the same pattern
    /// the shim's Revit-free helpers use). <see cref="ChangeSetCapture"/> is the only caller that knows
    /// what a Revit <c>Solid</c> is.
    ///
    /// Vertices are NOT shared between triangles: each triangle contributes three fresh vertices with
    /// the triangle's own face normal. That is what makes a flat-shaded overlay look like the solid it
    /// came from, and it keeps <see cref="Append"/> a pure concatenation with an index offset.
    /// </summary>
    public sealed class PreviewMeshBuilder
    {
        private readonly List<float> _positions = new List<float>();
        private readonly List<float> _normals = new List<float>();
        private readonly List<int> _indices = new List<int>();

        private double _minX = double.MaxValue, _minY = double.MaxValue, _minZ = double.MaxValue;
        private double _maxX = double.MinValue, _maxY = double.MinValue, _maxZ = double.MinValue;

        /// <summary>Triangles accumulated so far.</summary>
        public int TriangleCount => _indices.Count / 3;

        /// <summary>Vertices accumulated so far (three per triangle; no sharing).</summary>
        public int VertexCount => _positions.Count / 3;

        /// <summary>True while nothing has been added.</summary>
        public bool IsEmpty => _indices.Count == 0;

        /// <summary>
        /// Adds one triangle from three xyz points, computing its unit face normal by cross product.
        /// A degenerate triangle (zero-length or non-finite cross product) keeps its vertices but is
        /// given the fallback normal (0,0,1) rather than NaNs, which would poison the whole buffer.
        /// Returns the triangle count AFTER the add, so a caller can budget-check in one step.
        /// </summary>
        public int AddTriangle(double[] a, double[] b, double[] c)
        {
            if (a == null || b == null || c == null || a.Length < 3 || b.Length < 3 || c.Length < 3)
            {
                throw new ArgumentException("a preview triangle needs three xyz points");
            }

            return AddTriangle(a[0], a[1], a[2], b[0], b[1], b[2], c[0], c[1], c[2]);
        }

        /// <summary>Component-wise overload of <see cref="AddTriangle(double[], double[], double[])"/>.</summary>
        public int AddTriangle(
            double ax, double ay, double az,
            double bx, double by, double bz,
            double cx, double cy, double cz)
        {
            // (b - a) x (c - a), normalised.
            var ux = bx - ax; var uy = by - ay; var uz = bz - az;
            var vx = cx - ax; var vy = cy - ay; var vz = cz - az;

            var nx = uy * vz - uz * vy;
            var ny = uz * vx - ux * vz;
            var nz = ux * vy - uy * vx;

            var length = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            if (length <= 1e-12 || double.IsNaN(length) || double.IsInfinity(length))
            {
                nx = 0.0; ny = 0.0; nz = 1.0;
            }
            else
            {
                nx /= length; ny /= length; nz /= length;
            }

            AddVertex(ax, ay, az, nx, ny, nz);
            AddVertex(bx, by, bz, nx, ny, nz);
            AddVertex(cx, cy, cz, nx, ny, nz);

            return TriangleCount;
        }

        /// <summary>
        /// Adds the 12 triangles of an axis-aligned box. This is the coarse fallback every budget in
        /// <see cref="ChangeSetCapture"/> falls back to, so the human still sees WHERE a change lands
        /// even when its real geometry was too large to draw.
        /// </summary>
        public void AddBox(double[] min, double[] max)
        {
            if (min == null || max == null || min.Length < 3 || max.Length < 3)
            {
                throw new ArgumentException("a preview box needs an xyz min and an xyz max");
            }

            double x0 = Math.Min(min[0], max[0]), x1 = Math.Max(min[0], max[0]);
            double y0 = Math.Min(min[1], max[1]), y1 = Math.Max(min[1], max[1]);
            double z0 = Math.Min(min[2], max[2]), z1 = Math.Max(min[2], max[2]);

            // Bottom (-Z) and top (+Z).
            AddTriangle(x0, y0, z0, x1, y1, z0, x1, y0, z0);
            AddTriangle(x0, y0, z0, x0, y1, z0, x1, y1, z0);
            AddTriangle(x0, y0, z1, x1, y0, z1, x1, y1, z1);
            AddTriangle(x0, y0, z1, x1, y1, z1, x0, y1, z1);

            // Front (-Y) and back (+Y).
            AddTriangle(x0, y0, z0, x1, y0, z1, x0, y0, z1);
            AddTriangle(x0, y0, z0, x1, y0, z0, x1, y0, z1);
            AddTriangle(x0, y1, z0, x0, y1, z1, x1, y1, z1);
            AddTriangle(x0, y1, z0, x1, y1, z1, x1, y1, z0);

            // Left (-X) and right (+X).
            AddTriangle(x0, y0, z0, x0, y1, z1, x0, y1, z0);
            AddTriangle(x0, y0, z0, x0, y0, z1, x0, y1, z1);
            AddTriangle(x1, y0, z0, x1, y1, z0, x1, y1, z1);
            AddTriangle(x1, y0, z0, x1, y1, z1, x1, y0, z1);
        }

        /// <summary>
        /// Concatenates another builder's triangles onto this one, offsetting its indices. Used to fold
        /// a per-element builder into the change set's total once it has passed its own budget check —
        /// an element over the per-element cap is simply never appended, and its box goes on instead.
        /// </summary>
        public void Append(PreviewMeshBuilder other)
        {
            if (other == null || other.IsEmpty)
            {
                return;
            }

            var offset = VertexCount;
            _positions.AddRange(other._positions);
            _normals.AddRange(other._normals);
            for (var i = 0; i < other._indices.Count; i++)
            {
                _indices.Add(other._indices[i] + offset);
            }

            if (other._minX < _minX) _minX = other._minX;
            if (other._minY < _minY) _minY = other._minY;
            if (other._minZ < _minZ) _minZ = other._minZ;
            if (other._maxX > _maxX) _maxX = other._maxX;
            if (other._maxY > _maxY) _maxY = other._maxY;
            if (other._maxZ > _maxZ) _maxZ = other._maxZ;
        }

        /// <summary>
        /// Snapshots the accumulated geometry as the wire mesh. Fresh arrays every call: the kernel
        /// retains what comes back, and handing it the builder's own storage would let a later Add
        /// mutate a mesh the overlay is already drawing.
        ///
        /// An empty builder is reported as <c>"none"</c> with zeroed bounds regardless of the mode
        /// asked for — there is no such thing as a "drawn" overlay with no triangles in it.
        /// </summary>
        public PreviewMesh ToMesh(string overlayMode)
        {
            if (IsEmpty)
            {
                return new PreviewMesh
                {
                    Positions = new float[0],
                    Normals = new float[0],
                    Indices = new int[0],
                    BoundsMin = new double[3],
                    BoundsMax = new double[3],
                    TriangleCount = 0,
                    OverlayMode = PreviewOverlayModes.None,
                };
            }

            return new PreviewMesh
            {
                Positions = _positions.ToArray(),
                Normals = _normals.ToArray(),
                Indices = _indices.ToArray(),
                BoundsMin = new[] { _minX, _minY, _minZ },
                BoundsMax = new[] { _maxX, _maxY, _maxZ },
                TriangleCount = TriangleCount,
                OverlayMode = string.IsNullOrEmpty(overlayMode) ? PreviewOverlayModes.None : overlayMode,
            };
        }

        private void AddVertex(double x, double y, double z, double nx, double ny, double nz)
        {
            _indices.Add(VertexCount);

            _positions.Add((float)x);
            _positions.Add((float)y);
            _positions.Add((float)z);

            _normals.Add((float)nx);
            _normals.Add((float)ny);
            _normals.Add((float)nz);

            if (x < _minX) _minX = x;
            if (y < _minY) _minY = y;
            if (z < _minZ) _minZ = z;
            if (x > _maxX) _maxX = x;
            if (y > _maxY) _maxY = y;
            if (z > _maxZ) _maxZ = z;
        }
    }

    /// <summary>
    /// The four overlay modes the wire carries, as named constants so the capturer, the handler and the
    /// tests cannot drift on a spelling. Mirrors the doc comment on <see cref="PreviewMesh.OverlayMode"/>.
    /// </summary>
    public static class PreviewOverlayModes
    {
        /// <summary>Real triangulated geometry was drawn.</summary>
        public const string Drawn = "drawn";

        /// <summary>The total triangle budget was exceeded, so every element is drawn as its box.</summary>
        public const string BboxOnly = "bbox-only";

        /// <summary>Too many elements to draw at all; the textual summary still stands.</summary>
        public const string Skipped = "skipped";

        /// <summary>Nothing drawable.</summary>
        public const string None = "none";
    }
}
