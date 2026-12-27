using System;
using System.Collections.Generic;
using System.Globalization;

namespace RvtDevHarness.Core.Viz
{
    /// <summary>The elements or shapes that share one color, and what the color means.</summary>
    internal sealed class ColorGroup
    {
        internal Rgb Color { get; set; }

        internal string Label { get; set; } = string.Empty;

        /// <summary>Positions in the list the plan was made from.</summary>
        internal List<int> Members { get; } = new List<int>();
    }

    /// <summary>Turns values into a small number of colors with a legend.</summary>
    internal static class VizPalette
    {
        internal const int DefaultSteps = 7;

        internal static readonly string[] Names = { "viridis", "heat", "diverging", "gray" };

        internal static readonly Rgb Other = new Rgb(0x99, 0x99, 0x99);

        private static readonly Dictionary<string, Rgb[]> Ramps = new Dictionary<string, Rgb[]>(StringComparer.Ordinal)
        {
            ["viridis"] = Hex("440154", "3B528B", "21918C", "5EC962", "FDE725"),
            ["heat"] = Hex("2C7BB6", "ABD9E9", "FFFFBF", "FDAE61", "D7191C"),
            ["diverging"] = Hex("2166AC", "92C5DE", "F7F7F7", "F4A582", "B2182B"),
            ["gray"] = Hex("F0F0F0", "BDBDBD", "8A8A8A", "575757", "252525"),
        };

        /// <summary>For text values: distinct hues, chosen to stay apart for color-blind readers.</summary>
        private static readonly Rgb[] Categories = Hex("0072B2", "E69F00", "009E73", "CC79A7", "56B4E9", "D55E00", "F0E442", "332288", "AA4499", "117733");

        /// <summary>The ramp's own colors, first to last.</summary>
        internal static IReadOnlyList<Rgb> Stops(string palette) => Ramps[palette.Length == 0 ? "viridis" : palette];

        /// <param name="t">From 0 to 1.</param>
        internal static Rgb At(string palette, double t)
        {
            var stops = Stops(palette);
            var position = Math.Max(0, Math.Min(1, t)) * (stops.Count - 1);
            var i = Math.Min((int)position, stops.Count - 2);
            var part = position - i;
            byte Mix(byte a, byte b) => (byte)Math.Round(a + ((b - a) * part));
            return new Rgb(Mix(stops[i].R, stops[i + 1].R), Mix(stops[i].G, stops[i + 1].G), Mix(stops[i].B, stops[i + 1].B));
        }

        /// <summary>The scale's ends: as asked for, else from the data; even on both sides of the center for a diverging one.</summary>
        internal static void Range(VizRequest request, IEnumerable<double> values, out double min, out double max)
        {
            min = double.MaxValue;
            max = double.MinValue;
            foreach (var value in values)
            {
                min = Math.Min(min, value);
                max = Math.Max(max, value);
            }

            if (request.Palette == "diverging")
            {
                var center = request.Center ?? 0;
                var reach = Math.Max(Math.Abs(max - center), Math.Abs(center - min));
                min = center - reach;
                max = center + reach;
            }

            min = request.Min ?? min;
            max = request.Max ?? max;
            if (min > max)
            {
                throw new VizArgumentException("min and max leave out all of the data; change them");
            }
        }

        internal static List<ColorGroup> Plan(VizRequest request, IReadOnlyList<ElementValue> values)
        {
            foreach (var value in values)
            {
                if (!value.Number.HasValue)
                {
                    return ByText(values);
                }
            }
            return ByNumber(request, values);
        }

        private static List<ColorGroup> ByNumber(VizRequest request, IReadOnlyList<ElementValue> values)
        {
            var numbers = new List<double>();
            foreach (var value in values)
            {
                numbers.Add(value.Number!.Value);
            }

            var groups = new List<ColorGroup>();
            if (numbers.Count == 0)
            {
                return groups;
            }

            Range(request, numbers, out var min, out var max);
            var steps = min < max ? request.Steps ?? DefaultSteps : 1;
            var width = (max - min) / steps;
            for (var i = 0; i < steps; i++)
            {
                groups.Add(new ColorGroup
                {
                    Color = At(request.Palette, steps == 1 ? 0.5 : i / (double)(steps - 1)),
                    Label = steps == 1 ? Text(min) : Text(min + (width * i)) + " to " + Text(i == steps - 1 ? max : min + (width * (i + 1))),
                });
            }

            for (var i = 0; i < numbers.Count; i++)
            {
                // Values outside an explicit range take the end colors.
                var step = width > 0 ? (int)Math.Max(0, Math.Min(steps - 1, Math.Floor((numbers[i] - min) / width))) : 0;
                groups[step].Members.Add(i);
            }
            return groups;
        }

        private static List<ColorGroup> ByText(IReadOnlyList<ElementValue> values)
        {
            var byLabel = new Dictionary<string, ColorGroup>(StringComparer.Ordinal);
            for (var i = 0; i < values.Count; i++)
            {
                var label = values[i].Text ?? Text(values[i].Number ?? 0);
                if (!byLabel.TryGetValue(label, out var group))
                {
                    group = new ColorGroup { Label = label };
                    byLabel[label] = group;
                }
                group.Members.Add(i);
            }

            // Most common first, then by name, so the same data always gets the same colors.
            var groups = new List<ColorGroup>(byLabel.Values);
            groups.Sort((a, b) => a.Members.Count != b.Members.Count
                ? b.Members.Count.CompareTo(a.Members.Count)
                : string.CompareOrdinal(a.Label, b.Label));

            if (groups.Count > Categories.Length)
            {
                var other = new ColorGroup { Label = "other (" + (groups.Count - Categories.Length).ToString(CultureInfo.InvariantCulture) + " values)" };
                for (var i = Categories.Length; i < groups.Count; i++)
                {
                    other.Members.AddRange(groups[i].Members);
                }
                groups.RemoveRange(Categories.Length, groups.Count - Categories.Length);
                groups.Add(other);
            }
            for (var i = 0; i < groups.Count; i++)
            {
                groups[i].Color = i < Categories.Length ? Categories[i] : Other;
            }
            return groups;
        }

        internal static List<object?> Legend(IEnumerable<ColorGroup> groups)
        {
            var legend = new List<object?>();
            foreach (var group in groups)
            {
                legend.Add(new Dictionary<string, object?>
                {
                    ["color"] = group.Color.Hex,
                    ["label"] = group.Label,
                    ["count"] = (long)group.Members.Count,
                });
            }
            return legend;
        }

        internal static string Text(double value) => value.ToString("G6", CultureInfo.InvariantCulture);

        private static Rgb[] Hex(params string[] values)
        {
            var colors = new Rgb[values.Length];
            for (var i = 0; i < values.Length; i++)
            {
                Rgb.TryParse(values[i], out colors[i]);
            }
            return colors;
        }
    }
}
