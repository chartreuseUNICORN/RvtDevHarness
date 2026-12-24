using System;
using System.Security.Cryptography;
using System.Text;

namespace RvtDevHarness.Core.Graph
{
    // The Revit-free rules behind GraphExtractor (WP-KG.6a): document-key derivation, feet to metres, a row-major
    // 4x4 built from a Revit transform's basis vectors, and the axis-aligned box of a transformed box. Plain
    // doubles and strings only, so the rules are unit-tested without Revit and link-compiled into Tests.Unit.

    internal static class GraphExtractionMath
    {
        /// <summary>Revit's internal length unit is the international foot.</summary>
        public const double FeetToMetres = 0.3048;

        /// <summary>
        /// The largest absolute bbox coordinate (metres) the graph store accepts: mirrors
        /// <c>RvtDevHarness.Graph.GraphStore.MaxCoordinate</c> (the Core assembly does not reference the Graph
        /// library, so the value is repeated here and pinned by a unit test). The store refuses a node beyond it as
        /// <c>invalid-node</c>, and a refused node refuses the whole generation, so the extractor drops such a box.
        /// </summary>
        public const double MaxCoordinateMetres = 1e9;

        public static double ToMetres(double feet)
        {
            return feet * FeetToMetres;
        }

        /// <summary>The key of a document that has a creation GUID: its lowercase "D" form. <see cref="Guid.Empty"/> = no identity = null.</summary>
        public static string? DocumentKeyFromGuid(Guid g)
        {
            if (g == Guid.Empty) return null;
            return g.ToString("D");
        }

        /// <summary>
        /// The key of a document identified by its file path (or, unsaved, its title): "p" plus 32 lowercase hex
        /// chars of SHA-256 over the normalised text. Never contains the '|' document separator.
        /// </summary>
        public static string DocumentKeyFromPath(string? pathName, string? title)
        {
            string normalized;
            if (!string.IsNullOrWhiteSpace(pathName))
            {
                normalized = "path:" + pathName!.Trim().Replace('/', '\\').ToUpperInvariant();
            }
            else
            {
                normalized = "title:" + (title ?? "").Trim().ToUpperInvariant();
            }

            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(normalized));
                var sb = new StringBuilder(33);
                sb.Append('p');
                // 16 bytes = 32 hex chars
                for (var i = 0; i < 16; i++)
                {
                    sb.Append(hash[i].ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
                }
                return sb.ToString();
            }
        }

        /// <summary>
        /// Row-major 4x4 (<c>M[r*4+c]</c>, <c>p' = M * p</c>) from a Revit transform: column 0 is <paramref name="bx"/>,
        /// column 1 <paramref name="by"/>, column 2 <paramref name="bz"/> (Revit's <c>Origin + BasisX*x + BasisY*y +
        /// BasisZ*z</c>); the linear part is unit-free, the translation <paramref name="originFeet"/> is converted to
        /// metres at [3], [7], [11]; [12..14] = 0 and [15] = 1. Every argument must have length 3.
        /// </summary>
        public static double[] RowMajor(double[] bx, double[] by, double[] bz, double[] originFeet)
        {
            RequireLength3(bx, nameof(bx));
            RequireLength3(by, nameof(by));
            RequireLength3(bz, nameof(bz));
            RequireLength3(originFeet, nameof(originFeet));

            return new[]
            {
                bx[0], by[0], bz[0], originFeet[0] * FeetToMetres,
                bx[1], by[1], bz[1], originFeet[1] * FeetToMetres,
                bx[2], by[2], bz[2], originFeet[2] * FeetToMetres,
                0.0, 0.0, 0.0, 1.0,
            };
        }

        /// <summary>
        /// The axis-aligned box of the box (min..max, METRES, source frame) after <paramref name="m16"/> is applied
        /// to its eight corners. Reversed min/max are normalised. <c>m16 == null</c> = the box of the inputs. Returns
        /// false (and a null box) for any NaN/Infinity in the inputs or the result, a result coordinate whose
        /// absolute value exceeds <see cref="MaxCoordinateMetres"/>, or a matrix that is not 16 long; never throws.
        /// </summary>
        public static bool TryTransformBox(
            double[]? m16,
            double minX, double minY, double minZ,
            double maxX, double maxY, double maxZ,
            out GraphBbox? box)
        {
            box = null;
            try
            {
                if (!IsFinite(minX) || !IsFinite(minY) || !IsFinite(minZ) || !IsFinite(maxX) || !IsFinite(maxY) || !IsFinite(maxZ))
                    return false;

                double loX = Math.Min(minX, maxX), hiX = Math.Max(minX, maxX);
                double loY = Math.Min(minY, maxY), hiY = Math.Max(minY, maxY);
                double loZ = Math.Min(minZ, maxZ), hiZ = Math.Max(minZ, maxZ);

                if (m16 == null)
                {
                    if (!WithinBound(loX) || !WithinBound(loY) || !WithinBound(loZ) || !WithinBound(hiX) || !WithinBound(hiY) || !WithinBound(hiZ))
                        return false;
                    box = new GraphBbox(loX, loY, loZ, hiX, hiY, hiZ);
                    return true;
                }

                if (m16.Length != 16) return false;
                for (var i = 0; i < 16; i++)
                {
                    if (!IsFinite(m16[i])) return false;
                }

                var rx0 = double.PositiveInfinity;
                var ry0 = double.PositiveInfinity;
                var rz0 = double.PositiveInfinity;
                var rx1 = double.NegativeInfinity;
                var ry1 = double.NegativeInfinity;
                var rz1 = double.NegativeInfinity;

                for (var corner = 0; corner < 8; corner++)
                {
                    var x = (corner & 1) == 0 ? loX : hiX;
                    var y = (corner & 2) == 0 ? loY : hiY;
                    var z = (corner & 4) == 0 ? loZ : hiZ;

                    var tx = m16[0] * x + m16[1] * y + m16[2] * z + m16[3];
                    var ty = m16[4] * x + m16[5] * y + m16[6] * z + m16[7];
                    var tz = m16[8] * x + m16[9] * y + m16[10] * z + m16[11];
                    if (!IsFinite(tx) || !IsFinite(ty) || !IsFinite(tz)) return false;

                    if (tx < rx0) rx0 = tx;
                    if (ty < ry0) ry0 = ty;
                    if (tz < rz0) rz0 = tz;
                    if (tx > rx1) rx1 = tx;
                    if (ty > ry1) ry1 = ty;
                    if (tz > rz1) rz1 = tz;
                }

                if (!WithinBound(rx0) || !WithinBound(ry0) || !WithinBound(rz0) || !WithinBound(rx1) || !WithinBound(ry1) || !WithinBound(rz1))
                    return false;
                box = new GraphBbox(rx0, ry0, rz0, rx1, ry1, rz1);
                return true;
            }
            catch (Exception)
            {
                box = null;
                return false;
            }
        }

        private static bool IsFinite(double v)
        {
            return !double.IsNaN(v) && !double.IsInfinity(v);
        }

        /// <summary>The store accepts abs(v) &lt;= its bound (GraphStore.WithinBound); a NaN fails here too.</summary>
        private static bool WithinBound(double v)
        {
            return Math.Abs(v) <= MaxCoordinateMetres;
        }

        private static void RequireLength3(double[] v, string name)
        {
            if (v == null || v.Length != 3)
                throw new ArgumentException(name + " must have exactly 3 elements", name);
        }
    }
}
