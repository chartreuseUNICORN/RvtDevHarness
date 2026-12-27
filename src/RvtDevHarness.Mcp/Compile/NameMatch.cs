using System;
using System.Collections.Generic;
using System.Linq;

namespace RvtDevHarness.Mcp.Compile
{
    /// <summary>Finds the names most like the one asked for: equal, starting with it, containing it, or a few letters off.</summary>
    internal static class NameMatch
    {
        public static IEnumerable<T> Closest<T>(string wanted, IEnumerable<T> items, Func<T, string> name)
        {
            return items
                .Select(item => (Item: item, Name: name(item), Score: Score(wanted, name(item))))
                .Where(x => x.Score < int.MaxValue)
                .OrderBy(x => x.Score).ThenBy(x => x.Name.Length).ThenBy(x => x.Name, StringComparer.Ordinal)
                .Select(x => x.Item);
        }

        /// <summary>Lower is closer; <see cref="int.MaxValue"/> means not alike.</summary>
        internal static int Score(string wanted, string name)
        {
            if (string.Equals(wanted, name, StringComparison.OrdinalIgnoreCase)) return 0;
            if (name.StartsWith(wanted, StringComparison.OrdinalIgnoreCase)) return 10;
            if (name.Contains(wanted, StringComparison.OrdinalIgnoreCase)) return 20;

            var allowed = wanted.Length < 4 ? 1 : Math.Max(2, wanted.Length / 4);
            var distance = Distance(wanted.ToLowerInvariant(), name.ToLowerInvariant(), allowed);
            if (distance <= allowed) return 30 + distance;

            // "GetWallArea" against "Area": a real name inside an invented one.
            return name.Length >= 4 && wanted.Contains(name, StringComparison.OrdinalIgnoreCase) ? 60 : int.MaxValue;
        }

        private static int Distance(string a, string b, int limit)
        {
            if (Math.Abs(a.Length - b.Length) > limit) return int.MaxValue;
            var row = Enumerable.Range(0, b.Length + 1).ToArray();
            for (var i = 1; i <= a.Length; i++)
            {
                var diagonal = row[0];
                row[0] = i;
                for (var j = 1; j <= b.Length; j++)
                {
                    var above = row[j];
                    row[j] = Math.Min(Math.Min(row[j], row[j - 1]) + 1, diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                    diagonal = above;
                }
            }
            return row[b.Length];
        }
    }
}
