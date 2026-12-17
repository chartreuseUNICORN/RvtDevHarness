using System;
using System.Collections.Generic;
using RvtDevHarness.Core.Graph;

namespace RvtDevHarness.Graph
{
    /// <summary>
    /// An axis-aligned box in metres. The default value is "no box" (<see cref="IsSet"/> is false); a box
    /// built through the constructor is set. <see cref="Intersects"/> is inclusive in X, Y and Z.
    /// </summary>
    public readonly struct Aabb
    {
        public readonly double MinX;
        public readonly double MinY;
        public readonly double MinZ;
        public readonly double MaxX;
        public readonly double MaxY;
        public readonly double MaxZ;
        public readonly bool IsSet;

        public Aabb(double minX, double minY, double minZ, double maxX, double maxY, double maxZ)
        {
            MinX = minX;
            MinY = minY;
            MinZ = minZ;
            MaxX = maxX;
            MaxY = maxY;
            MaxZ = maxZ;
            IsSet = true;
        }

        public bool Intersects(in Aabb o)
        {
            if (!IsSet || !o.IsSet) return false;
            return MinX <= o.MaxX && MaxX >= o.MinX
                && MinY <= o.MaxY && MaxY >= o.MinY
                && MinZ <= o.MaxZ && MaxZ >= o.MinZ;
        }

        /// <summary>The box of a node, or the unset box for a node without one.</summary>
        public static Aabb From(GraphBbox? b)
        {
            if (b is null) return default;
            return new Aabb(b.MinX, b.MinY, b.MinZ, b.MaxX, b.MaxY, b.MaxZ);
        }
    }

    /// <summary>
    /// A uniform XY grid over slot indices, used to prune overlap candidates (Z is left to the exact
    /// <see cref="Aabb.Intersects"/> test). The grid is relative to the extent origin set by
    /// <see cref="Rebuild"/>, so real site coordinates (x around 350000) cost nothing. A box that is not
    /// wholly inside the grid, or would cover more than <see cref="MaxCellsPerBox"/> cells, is kept in a
    /// small overflow list that every query includes: no coordinate is ever clamped into the grid, which is
    /// what would silently lose or mis-bucket a box. <see cref="Query"/> returns CANDIDATES; the caller does
    /// the exact test. Not thread-safe: the store calls it under its write/read lease.
    /// </summary>
    public sealed class SpatialGrid
    {
        public const int MaxCellsPerBox = 1024;
        private const double MaxCellsPerAxis = 256.0;
        private const int RebuildOverflowFloor = 1024;

        private double _originX;
        private double _originY;
        private double _cellX = 1.0;
        private double _cellY = 1.0;
        private int _nx;
        private int _ny;
        private List<int>?[] _cells = new List<int>?[0];
        private readonly List<int> _overflow = new List<int>();
        private int _count;

        public int OverflowCount => _overflow.Count;

        /// <summary>The number of slots held (in cells or in the overflow list).</summary>
        public int Count => _count;

        public double CellSizeX => _cellX;

        public double CellSizeY => _cellY;

        public bool NeedsRebuild => OverflowCount > RebuildOverflowFloor && OverflowCount > Count / 10;

        /// <summary>
        /// Resets the grid to the union extent of every set box and re-adds each of them; the slot of a box is
        /// its index in <paramref name="boxesBySlot"/>. No set box at all gives an empty grid (everything
        /// added later goes to the overflow list until the next rebuild).
        /// </summary>
        public void Rebuild(IReadOnlyList<Aabb> boxesBySlot)
        {
            _overflow.Clear();
            _count = 0;

            var any = false;
            double minX = 0, minY = 0, maxX = 0, maxY = 0;
            for (var i = 0; i < boxesBySlot.Count; i++)
            {
                var b = boxesBySlot[i];
                if (!b.IsSet) continue;
                if (!any)
                {
                    minX = b.MinX; maxX = b.MaxX; minY = b.MinY; maxY = b.MaxY;
                    any = true;
                    continue;
                }

                if (b.MinX < minX) minX = b.MinX;
                if (b.MaxX > maxX) maxX = b.MaxX;
                if (b.MinY < minY) minY = b.MinY;
                if (b.MaxY > maxY) maxY = b.MaxY;
            }

            if (!any)
            {
                _nx = 0;
                _ny = 0;
                _cells = new List<int>?[0];
                _cellX = 1.0;
                _cellY = 1.0;
                _originX = 0;
                _originY = 0;
                return;
            }

            _originX = minX;
            _originY = minY;
            _cellX = Math.Max(1.0, (maxX - minX) / MaxCellsPerAxis);
            _cellY = Math.Max(1.0, (maxY - minY) / MaxCellsPerAxis);
            _nx = (int)Math.Floor((maxX - minX) / _cellX) + 1;
            _ny = (int)Math.Floor((maxY - minY) / _cellY) + 1;
            _cells = new List<int>?[_nx * _ny];

            for (var i = 0; i < boxesBySlot.Count; i++)
            {
                var b = boxesBySlot[i];
                if (b.IsSet) Add(i, b);
            }
        }

        public void Add(int slot, in Aabb box)
        {
            if (!box.IsSet) return;
            _count++;
            if (TryCellRange(box, out var ix0, out var iy0, out var ix1, out var iy1))
            {
                for (var iy = iy0; iy <= iy1; iy++)
                {
                    for (var ix = ix0; ix <= ix1; ix++)
                    {
                        var idx = iy * _nx + ix;
                        var cell = _cells[idx];
                        if (cell is null)
                        {
                            cell = new List<int>(4);
                            _cells[idx] = cell;
                        }

                        cell.Add(slot);
                    }
                }
            }
            else
            {
                _overflow.Add(slot);
            }
        }

        /// <summary>Mirror of <see cref="Add"/>: <paramref name="oldBox"/> must be the box the slot was added with.</summary>
        public void Remove(int slot, in Aabb oldBox)
        {
            if (!oldBox.IsSet) return;
            var removed = false;
            if (TryCellRange(oldBox, out var ix0, out var iy0, out var ix1, out var iy1))
            {
                for (var iy = iy0; iy <= iy1; iy++)
                {
                    for (var ix = ix0; ix <= ix1; ix++)
                    {
                        var cell = _cells[iy * _nx + ix];
                        if (cell != null && cell.Remove(slot)) removed = true;
                    }
                }
            }
            else
            {
                removed = _overflow.Remove(slot);
            }

            if (removed) _count--;
        }

        /// <summary>
        /// Appends the distinct candidate slots for <paramref name="q"/> to <paramref name="slots"/>: every
        /// slot in a covered cell plus every overflow slot. The order is unspecified.
        /// </summary>
        public void Query(in Aabb q, List<int> slots)
        {
            if (!q.IsSet) return;
            var seen = new HashSet<int>();

            if (_nx > 0 && _ny > 0
                && q.MaxX >= _originX && q.MinX < _originX + _nx * _cellX
                && q.MaxY >= _originY && q.MinY < _originY + _ny * _cellY)
            {
                // Clipping the READ range to the grid is safe: anything outside the grid is in _overflow.
                var ix0 = ClampCell((q.MinX - _originX) / _cellX, _nx);
                var ix1 = ClampCell((q.MaxX - _originX) / _cellX, _nx);
                var iy0 = ClampCell((q.MinY - _originY) / _cellY, _ny);
                var iy1 = ClampCell((q.MaxY - _originY) / _cellY, _ny);
                for (var iy = iy0; iy <= iy1; iy++)
                {
                    for (var ix = ix0; ix <= ix1; ix++)
                    {
                        var cell = _cells[iy * _nx + ix];
                        if (cell is null) continue;
                        for (var k = 0; k < cell.Count; k++)
                        {
                            if (seen.Add(cell[k])) slots.Add(cell[k]);
                        }
                    }
                }
            }

            for (var k = 0; k < _overflow.Count; k++)
            {
                if (seen.Add(_overflow[k])) slots.Add(_overflow[k]);
            }
        }

        // The placement decision shared by Add and Remove. True (with the covered cell range) only when the
        // box lies wholly inside the grid and covers at most MaxCellsPerBox cells; the coordinates are never
        // clamped, a box that does not fit is placed in the overflow list instead.
        private bool TryCellRange(in Aabb box, out int ix0, out int iy0, out int ix1, out int iy1)
        {
            ix0 = iy0 = ix1 = iy1 = 0;
            if (_nx == 0 || _ny == 0) return false;
            if (box.MinX < _originX || box.MinY < _originY) return false;
            if (box.MaxX >= _originX + _nx * _cellX || box.MaxY >= _originY + _ny * _cellY) return false;

            var fx0 = Math.Floor((box.MinX - _originX) / _cellX);
            var fx1 = Math.Floor((box.MaxX - _originX) / _cellX);
            var fy0 = Math.Floor((box.MinY - _originY) / _cellY);
            var fy1 = Math.Floor((box.MaxY - _originY) / _cellY);
            if (fx1 >= _nx || fy1 >= _ny) return false; // floating-point edge: treat as not wholly inside

            var cells = (fx1 - fx0 + 1.0) * (fy1 - fy0 + 1.0);
            if (cells > MaxCellsPerBox) return false;

            ix0 = (int)fx0;
            ix1 = (int)fx1;
            iy0 = (int)fy0;
            iy1 = (int)fy1;
            return true;
        }

        private static int ClampCell(double cell, int n)
        {
            var f = Math.Floor(cell);
            if (f < 0) return 0;
            if (f > n - 1) return n - 1;
            return (int)f;
        }
    }
}
