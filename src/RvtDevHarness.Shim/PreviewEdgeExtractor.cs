using System.Collections.Generic;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Turns the change-preview mesh's triangle list into the UNIQUE undirected edges that
    /// <c>PreviewOverlayServer</c> draws as a <c>PrimitiveType.LineList</c> overlay.
    ///
    /// WHY: the surface alone renders as a flat translucent blob — two live runs proved that a shaded
    /// surface is not enough to read a shape against the model. RevitLookup's servers always pair a
    /// surface buffer with a separate edge buffer for exactly this reason
    /// (<c>...\Core\Visualization\BoundingBoxVisualizationServer.cs</c> draws <c>_surfaceBuffer</c> and
    /// <c>_edgeBuffer</c> as <c>TriangleList</c> + <c>LineList</c>).
    ///
    /// SCOPE (v1): every triangle edge is emitted, which for a triangulated quad face includes that
    /// face's DIAGONAL. A triangulated box therefore yields 18 lines, not the 12 a human would draw.
    /// Filtering diagonals needs a feature-edge pass (coplanar-neighbour detection with a tolerance) and
    /// is deliberately out of scope here; the diagonals are cosmetic, not wrong.
    ///
    /// Kernel rules honoured: Revit-free (link-compiled into the unit tests), zero dependencies, pure,
    /// and never throws — malformed input degrades to fewer edges or none, exactly like
    /// <c>PreviewOverlayServer.Chunk</c>.
    /// </summary>
    public static class PreviewEdgeExtractor
    {
        /// <summary>
        /// Hard ceiling on unique edges. Past this the extractor gives up entirely rather than spend a
        /// render pass (and a large GPU allocation) on a wire cage nobody can read: a mesh this dense
        /// draws as solid colour anyway. The surface still renders.
        /// </summary>
        public const int MaxEdges = 300000;

        /// <summary>
        /// The unique undirected edges of <paramref name="indices"/>, as pairs of vertex indices.
        ///
        /// Each triangle contributes its three sides; a side is keyed by its SORTED endpoints so the two
        /// triangles sharing an edge emit it once. Triangles that index outside
        /// <paramref name="positions"/> are dropped (mirroring the surface chunker), and degenerate sides
        /// whose endpoints are equal are skipped — a zero-length line is not drawable.
        ///
        /// Returns an empty array with <paramref name="truncated"/> true once more than
        /// <see cref="MaxEdges"/> unique edges have been found; otherwise <paramref name="truncated"/> is
        /// false. Null or too-short input yields an empty array and false.
        /// </summary>
        public static int[] Extract(float[] positions, int[] indices, out bool truncated)
        {
            truncated = false;
            if (positions == null || indices == null || positions.Length < 3 || indices.Length < 3)
            {
                return new int[0];
            }

            var vertexCount = positions.Length / 3;
            var triangleCount = indices.Length / 3;
            var seen = new HashSet<long>();
            var edges = new List<int>();

            for (var t = 0; t < triangleCount; t++)
            {
                var a = indices[t * 3];
                var b = indices[(t * 3) + 1];
                var c = indices[(t * 3) + 2];
                if (a < 0 || b < 0 || c < 0 || a >= vertexCount || b >= vertexCount || c >= vertexCount)
                {
                    continue;
                }

                if (!AddEdge(seen, edges, a, b) ||
                    !AddEdge(seen, edges, b, c) ||
                    !AddEdge(seen, edges, c, a))
                {
                    truncated = true;
                    return new int[0];
                }
            }

            return edges.ToArray();
        }

        /// <summary>
        /// Splits an edge list into chunks of at most <paramref name="maxVerticesPerChunk"/> vertices,
        /// re-indexing each chunk from zero — the same 16-bit index-buffer constraint that forces
        /// <c>PreviewOverlayServer.Chunk</c> to do it for triangles. Pairs that index outside
        /// <paramref name="positions"/> are dropped rather than throwing.
        /// </summary>
        public static List<EdgeChunk> Chunk(float[] positions, int[] edges, int maxVerticesPerChunk)
        {
            var chunks = new List<EdgeChunk>();
            if (positions == null || edges == null || positions.Length < 3 || edges.Length < 2)
            {
                return chunks;
            }

            if (maxVerticesPerChunk < 2)
            {
                maxVerticesPerChunk = 2;
            }

            var vertexCount = positions.Length / 3;
            var map = new Dictionary<int, int>();
            var chunkPositions = new List<float>();
            var chunkIndices = new List<int>();

            void Flush()
            {
                if (chunkIndices.Count >= 2)
                {
                    chunks.Add(new EdgeChunk(chunkPositions.ToArray(), chunkIndices.ToArray()));
                }

                map.Clear();
                chunkPositions.Clear();
                chunkIndices.Clear();
            }

            var lineCount = edges.Length / 2;
            for (var l = 0; l < lineCount; l++)
            {
                var a = edges[l * 2];
                var b = edges[(l * 2) + 1];
                if (a < 0 || b < 0 || a >= vertexCount || b >= vertexCount)
                {
                    continue;
                }

                // Worst case this line adds two new vertices; flush first so a chunk never exceeds the cap.
                if (map.Count + 2 > maxVerticesPerChunk)
                {
                    Flush();
                }

                chunkIndices.Add(MapVertex(a));
                chunkIndices.Add(MapVertex(b));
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
                map[original] = local;
                return local;
            }
        }

        /// <summary>
        /// Records one undirected edge. Returns false when the cap would be exceeded, which the caller
        /// turns into "no edges at all for this mesh".
        /// </summary>
        private static bool AddEdge(HashSet<long> seen, List<int> edges, int first, int second)
        {
            if (first == second)
            {
                return true;
            }

            var low = first < second ? first : second;
            var high = first < second ? second : first;

            // Both endpoints are non-negative ints, so the low half can be packed unsigned without the
            // sign extension that would make two different edges collide on one key.
            var key = ((long)low << 32) | (uint)high;
            if (!seen.Add(key))
            {
                return true;
            }

            if (seen.Count > MaxEdges)
            {
                return false;
            }

            edges.Add(low);
            edges.Add(high);
            return true;
        }

        /// <summary>One re-indexed slice of an edge list, small enough for a short-based index buffer.</summary>
        public sealed class EdgeChunk
        {
            /// <summary>Creates a chunk from its (already re-indexed) arrays.</summary>
            public EdgeChunk(float[] positions, int[] indices)
            {
                Positions = positions;
                Indices = indices;
            }

            /// <summary>Vertex positions as xyz triplets, in decimal feet.</summary>
            public float[] Positions { get; }

            /// <summary>Vertex indices, two per line, local to this chunk.</summary>
            public int[] Indices { get; }
        }
    }
}
