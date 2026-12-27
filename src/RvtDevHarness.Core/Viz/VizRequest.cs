using System;
using System.Collections.Generic;
using System.Globalization;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Core.Viz
{
    /// <summary>An argument the caller has to correct; the message names it.</summary>
    internal sealed class VizArgumentException : Exception
    {
        internal VizArgumentException(string message)
            : base(message)
        {
        }
    }

    internal struct Rgb : IEquatable<Rgb>
    {
        internal Rgb(byte r, byte g, byte b)
        {
            R = r;
            G = g;
            B = b;
        }

        internal byte R { get; }

        internal byte G { get; }

        internal byte B { get; }

        internal string Hex => "#" + R.ToString("X2", CultureInfo.InvariantCulture) +
            G.ToString("X2", CultureInfo.InvariantCulture) + B.ToString("X2", CultureInfo.InvariantCulture);

        internal static bool TryParse(string? text, out Rgb color)
        {
            color = default(Rgb);
            var hex = (text ?? string.Empty).TrimStart('#');
            if (hex.Length != 6 || !int.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
            {
                return false;
            }
            color = new Rgb((byte)(value >> 16), (byte)((value >> 8) & 255), (byte)(value & 255));
            return true;
        }

        public bool Equals(Rgb other) => R == other.R && G == other.G && B == other.B;

        public override bool Equals(object? obj) => obj is Rgb other && Equals(other);

        public override int GetHashCode() => (R << 16) | (G << 8) | B;
    }

    /// <summary>One element's value: a number, or text for a category-like parameter.</summary>
    internal sealed class ElementValue
    {
        internal long Id { get; set; }

        internal double? Number { get; set; }

        internal string? Text { get; set; }
    }

    internal sealed class VizShape
    {
        internal string Type { get; set; } = string.Empty;

        /// <summary>In feet, whatever unit the request used.</summary>
        internal List<double[]> Points { get; } = new List<double[]>();

        internal Rgb? Color { get; set; }

        internal double? Value { get; set; }

        /// <summary>Marker width in feet.</summary>
        internal double Size { get; set; }
    }

    internal sealed class VizSample
    {
        /// <summary>In feet.</summary>
        internal double[] Point { get; set; } = new double[3];

        internal double? Value { get; set; }

        internal double[]? Vector { get; set; }
    }

    /// <summary>
    /// The arguments of every <c>core.viz.*</c> op. One shape for all of them, with each op declaring which fields it
    /// takes, so that a field an op would ignore is refused instead.
    /// </summary>
    internal sealed class VizRequest
    {
        internal const int MaxIds = 20000;
        internal const int MaxShapes = 5000;
        internal const int MaxPoints = 200000;
        internal const int MaxSamples = 5000;
        internal const int MaxModelNameLength = 60;

        /// <summary>Feet; far beyond the 20 miles that Revit itself can model.</summary>
        internal const double MaxCoordinate = 1e7;

        private const string Targets = "ids categories";
        private const string Data = " values parameter palette min max center steps";

        /// <summary>The fields each op takes.</summary>
        internal static readonly IReadOnlyDictionary<string, string> Fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["isolate"] = Targets,
            ["hide"] = Targets,
            ["select"] = Targets,
            ["zoom"] = Targets,
            ["reset"] = string.Empty,
            ["color"] = Targets + Data + " model color transparency add",
            ["overlay"] = Targets + Data + " model color transparency name title shapes length_unit",
            ["overlay-list"] = string.Empty,
            ["overlay-clear"] = "name",
            ["analysis"] = Targets + Data + " model style title unit transparency samples faces length_unit",
            ["analysis-clear"] = string.Empty,
        };

        internal string Id { get; private set; } = string.Empty;

        internal long TimeoutMs { get; private set; }

        internal List<long> Ids { get; } = new List<long>();

        internal List<string> Categories { get; } = new List<string>();

        internal List<ElementValue> Values { get; } = new List<ElementValue>();

        internal string? Parameter { get; private set; }

        /// <summary>The AI model doing the work, as it names itself.</summary>
        internal string Model { get; private set; } = string.Empty;

        internal string FrameTitle => VisualizationFrame.TitlePrefix + Model;

        internal Rgb? Color { get; private set; }

        internal string Palette { get; private set; } = string.Empty;

        internal double? Min { get; private set; }

        internal double? Max { get; private set; }

        internal double? Center { get; private set; }

        internal int? Steps { get; private set; }

        /// <summary>Percent.</summary>
        internal int? Transparency { get; private set; }

        internal bool Add { get; private set; }

        internal string? Name { get; private set; }

        internal string Title { get; private set; } = string.Empty;

        internal string Unit { get; private set; } = string.Empty;

        internal string Style { get; private set; } = string.Empty;

        internal string Faces { get; private set; } = string.Empty;

        internal List<VizShape> Shapes { get; } = new List<VizShape>();

        internal List<VizSample> Samples { get; } = new List<VizSample>();

        internal bool HasTargets => Ids.Count > 0 || Categories.Count > 0;

        internal bool HasData => Values.Count > 0 || Parameter != null;

        /// <exception cref="VizArgumentException">Something in the request is wrong.</exception>
        internal static VizRequest Parse(string verb, string requestJson)
        {
            Dictionary<string, object?>? envelope;
            try
            {
                envelope = JsonCodec.Parse(requestJson ?? string.Empty) as Dictionary<string, object?>;
            }
            catch (FormatException ex)
            {
                throw new VizArgumentException("malformed request: " + ex.Message);
            }
            if (envelope == null)
            {
                throw new VizArgumentException("malformed request: expected an object");
            }

            var request = new VizRequest
            {
                Id = envelope.TryGetValue("id", out var id) && id is string text ? text : string.Empty,
                TimeoutMs = envelope.TryGetValue("timeoutMs", out var timeout) && timeout is long ms && ms > 0 ? ms : 60000,
            };

            var spec = new Dictionary<string, object?>();
            if (envelope.TryGetValue("spec", out var raw) && raw != null)
            {
                spec = raw as Dictionary<string, object?> ?? throw new VizArgumentException("spec must be an object");
            }

            request.Read(verb, spec);
            request.Check(verb);
            return request;
        }

        private void Read(string verb, Dictionary<string, object?> spec)
        {
            var allowed = Fields[verb].Split(' ');
            foreach (var key in spec.Keys)
            {
                // model is harmless where no frame is opened, and callers tend to send it every time.
                if (Array.IndexOf(allowed, key) < 0 && key != "model")
                {
                    throw new VizArgumentException("'" + key + "' does not apply to " + verb +
                        (Fields[verb].Length == 0 ? ", which takes no arguments" : "; it takes " + string.Join(", ", allowed)));
                }
            }

            foreach (var item in List(spec, "ids", MaxIds))
            {
                Ids.Add(ElementId(item, "ids"));
            }
            foreach (var item in List(spec, "categories", 50))
            {
                Categories.Add(item is string name && name.Trim().Length > 0
                    ? name.Trim()
                    : throw new VizArgumentException("categories must be a list of category names"));
            }

            var seen = new HashSet<long>();
            foreach (var item in List(spec, "values", MaxIds))
            {
                var bag = Object(item, "values", "id", "value");
                bag.TryGetValue("value", out var value);
                var entry = new ElementValue
                {
                    Id = ElementId(bag.TryGetValue("id", out var elementId) ? elementId : null, "values"),
                    Number = value is string ? (double?)null : Number(value, "values: value"),
                    Text = value as string,
                };
                if (!seen.Add(entry.Id))
                {
                    throw new VizArgumentException("values names element " + entry.Id.ToString(CultureInfo.InvariantCulture) + " twice");
                }
                Values.Add(entry);
            }

            Parameter = Text(spec, "parameter", 200);
            Model = Text(spec, "model", MaxModelNameLength) ?? string.Empty;
            Name = Text(spec, "name", 64);
            Title = Text(spec, "title", 200) ?? string.Empty;
            Unit = Text(spec, "unit", 40) ?? string.Empty;
            Palette = Choice(spec, "palette", string.Empty, VizPalette.Names);
            Style = Choice(spec, "style", "surface", "surface", "bands", "markers", "vectors");
            Faces = Choice(spec, "faces", "auto", "auto", "top", "bottom", "all");
            Min = OptionalNumber(spec, "min");
            Max = OptionalNumber(spec, "max");
            Center = OptionalNumber(spec, "center");
            Steps = OptionalInt(spec, "steps", 2, 12);
            Transparency = OptionalInt(spec, "transparency", 0, 95);
            Add = spec.TryGetValue("add", out var add) && add != null &&
                (add is bool flag ? flag : throw new VizArgumentException("add must be true or false"));

            if (spec.TryGetValue("color", out var color) && color != null)
            {
                Color = ParseColor(color, "color");
            }

            ReadShapesAndSamples(spec);
        }

        private void ReadShapesAndSamples(Dictionary<string, object?> spec)
        {
            var feet = 1.0;
            switch (Choice(spec, "length_unit", "ft", "ft", "in", "m", "cm", "mm"))
            {
                case "in": feet = 1 / 12.0; break;
                case "m": feet = 1 / 0.3048; break;
                case "cm": feet = 1 / 30.48; break;
                case "mm": feet = 1 / 304.8; break;
            }

            var total = 0;
            foreach (var item in List(spec, "shapes", MaxShapes))
            {
                var bag = Object(item, "shapes", "type", "points", "color", "value", "size");
                var shape = new VizShape
                {
                    Type = Choice(bag, "type", string.Empty, "point", "line", "box", "triangles"),
                    Value = OptionalNumber(bag, "value"),
                    Size = (OptionalNumber(bag, "size") ?? 1 / feet) * feet,
                };
                if (bag.TryGetValue("color", out var color) && color != null)
                {
                    shape.Color = ParseColor(color, "shapes: color");
                }
                foreach (var point in List(bag, "points", MaxPoints))
                {
                    shape.Points.Add(Triple(point, "shapes: points", feet));
                }

                total += shape.Points.Count;
                var n = shape.Points.Count;
                var problem =
                    shape.Type.Length == 0 ? "a shape needs a type: point, line, box or triangles"
                    : shape.Type == "point" && n < 1 ? "a point shape needs at least one point"
                    : shape.Type == "line" && n < 2 ? "a line shape needs at least two points"
                    : shape.Type == "box" && n != 2 ? "a box shape needs exactly two points, its opposite corners"
                    : shape.Type == "triangles" && (n < 3 || n % 3 != 0) ? "a triangles shape needs three points per triangle"
                    : total > MaxPoints ? "shapes hold too many points; the limit is " + MaxPoints.ToString(CultureInfo.InvariantCulture)
                    : !(shape.Size > 0) ? "shapes: size must be above 0"
                    : null;
                if (problem != null)
                {
                    throw new VizArgumentException(problem);
                }
                Shapes.Add(shape);
            }

            foreach (var item in List(spec, "samples", MaxSamples))
            {
                var bag = Object(item, "samples", "point", "value", "vector");
                var sample = new VizSample
                {
                    Point = Triple(bag.TryGetValue("point", out var point) ? point : null, "samples: point", feet),
                    Value = OptionalNumber(bag, "value"),
                };
                if (bag.TryGetValue("vector", out var vector) && vector != null)
                {
                    sample.Vector = Triple(vector, "samples: vector", 1);
                }
                Samples.Add(sample);
            }
        }

        /// <summary>The rules that involve more than one field.</summary>
        private void Check(string verb)
        {
            if (Min.HasValue && Max.HasValue && !(Min < Max))
            {
                throw new VizArgumentException("min must be below max");
            }
            if (Values.Count > 0 && (Parameter != null || HasTargets))
            {
                throw new VizArgumentException("values already names its elements; leave out parameter, ids and categories");
            }
            if (Parameter != null && !HasTargets)
            {
                throw new VizArgumentException("parameter needs ids or categories to read it from");
            }
            if (Center.HasValue && Palette != "diverging")
            {
                throw new VizArgumentException("center applies only to the diverging palette");
            }

            var scaled = HasData || Samples.Count > 0 || Shapes.Exists(s => s.Value.HasValue && !s.Color.HasValue);
            Need(scaled || (Palette.Length == 0 && !Min.HasValue && !Max.HasValue && !Steps.HasValue),
                "palette, min, max and steps need data to color by: values, parameter, samples or shapes with a value");

            switch (verb)
            {
                case "isolate":
                case "hide":
                case "select":
                case "zoom":
                    Need(HasTargets, verb + " needs ids or categories");
                    break;

                case "color":
                    NeedModel();
                    Need(HasTargets || HasData, "color needs ids, categories or values");
                    Need(HasData || Color.HasValue, "color needs a color, or data to color by: values or parameter");
                    Need(!(HasData && Color.HasValue), "give either a color or data to color by, not both");
                    break;

                case "overlay":
                    NeedModel();
                    Need(HasTargets || HasData || Shapes.Count > 0, "overlay needs something to draw: ids, categories, values or shapes");
                    Need(!(HasData && Color.HasValue && Shapes.Count == 0), "give either a color or data to color by, not both");
                    Need(!(HasData && Shapes.Exists(s => s.Value.HasValue)),
                        "element data and shape values would share one color scale; send them as two overlays with different names");
                    break;

                case "analysis":
                    NeedModel();
                    Need(Style == "surface" || Style == "bands" || (Faces == "auto" && !Transparency.HasValue),
                        "faces and transparency apply only to the styles surface and bands");
                    if (Style == "vectors")
                    {
                        Need(Samples.Count > 0 && !HasTargets && !HasData, "vectors needs samples, each with a point and a vector, and nothing else to show");
                        Need(Samples.TrueForAll(s => s.Vector != null && !s.Value.HasValue), "with style vectors every sample needs a vector and no value");
                    }
                    else if (Samples.Count > 0)
                    {
                        Need(!HasData, "give either samples or element data (values, parameter), not both");
                        Need(Samples.TrueForAll(s => s.Value.HasValue && s.Vector == null), "every sample needs a value; vector is for style vectors");
                        Need(Style == "markers" || HasTargets, "samples on a surface need ids or categories, the elements whose faces to paint");
                        Need(Style != "markers" || !HasTargets, "markers are placed at the sample points; leave out ids and categories");
                    }
                    else
                    {
                        Need(HasData, "analysis needs data: values, parameter or samples");
                        Need(Values.TrueForAll(v => v.Number.HasValue), "an analysis display shows numbers only; use revit_show color for text values");
                    }
                    break;
            }
        }

        private void NeedModel() =>
            Need(Model.Length > 0, "model is required: your own model name, for example 'Claude Opus'. It is shown on the view's frame");

        private static void Need(bool condition, string message)
        {
            if (!condition)
            {
                throw new VizArgumentException(message);
            }
        }

        private static List<object?> List(Dictionary<string, object?> bag, string key, int max)
        {
            if (!bag.TryGetValue(key, out var value) || value == null)
            {
                return new List<object?>();
            }
            var list = value as List<object?> ?? throw new VizArgumentException(key + " must be a list");
            if (list.Count > max)
            {
                throw new VizArgumentException(key + " has " + list.Count.ToString(CultureInfo.InvariantCulture) +
                    " entries; the limit is " + max.ToString(CultureInfo.InvariantCulture));
            }
            return list;
        }

        private static Dictionary<string, object?> Object(object? item, string list, params string[] keys)
        {
            var bag = item as Dictionary<string, object?> ??
                throw new VizArgumentException("each entry of " + list + " must be an object with " + string.Join(", ", keys));
            foreach (var key in bag.Keys)
            {
                if (Array.IndexOf(keys, key) < 0)
                {
                    throw new VizArgumentException(list + " entries have no field '" + key + "'; they take " + string.Join(", ", keys));
                }
            }
            return bag;
        }

        private static string? Text(Dictionary<string, object?> bag, string key, int max)
        {
            if (!bag.TryGetValue(key, out var value) || value == null)
            {
                return null;
            }
            var text = (value as string)?.Trim();
            if (string.IsNullOrEmpty(text) || text!.Length > max)
            {
                throw new VizArgumentException(key + " must be text of 1 to " + max.ToString(CultureInfo.InvariantCulture) + " characters");
            }
            foreach (var c in text)
            {
                if (char.IsControl(c))
                {
                    throw new VizArgumentException(key + " must not contain control characters");
                }
            }
            return text;
        }

        private static string Choice(Dictionary<string, object?> bag, string key, string fallback, params string[] choices)
        {
            if (!bag.TryGetValue(key, out var value) || value == null)
            {
                return fallback;
            }
            return value is string text && Array.IndexOf(choices, text) >= 0
                ? text
                : throw new VizArgumentException(key + " must be one of " + string.Join(", ", choices));
        }

        private static double? OptionalNumber(Dictionary<string, object?> bag, string key) =>
            bag.TryGetValue(key, out var value) && value != null ? Number(value, key) : (double?)null;

        private static int? OptionalInt(Dictionary<string, object?> bag, string key, int min, int max)
        {
            if (!bag.TryGetValue(key, out var value) || value == null)
            {
                return null;
            }
            return value is long number && number >= min && number <= max
                ? (int)number
                : throw new VizArgumentException(key + " must be a whole number from " + min.ToString(CultureInfo.InvariantCulture) +
                    " to " + max.ToString(CultureInfo.InvariantCulture));
        }

        private static double Number(object? value, string name)
        {
            var number = value is long whole ? whole : value is double fraction ? fraction : double.NaN;
            if (double.IsNaN(number) || double.IsInfinity(number))
            {
                throw new VizArgumentException(name + " must be a number");
            }
            return number;
        }

        private static long ElementId(object? value, string name) =>
            value is long id && id > 0 ? id : throw new VizArgumentException(name + " must hold element ids, which are positive whole numbers");

        private static double[] Triple(object? value, string name, double scale)
        {
            if (!(value is List<object?> list) || list.Count != 3)
            {
                throw new VizArgumentException(name + " must be [x, y, z]");
            }
            var result = new double[3];
            for (var i = 0; i < 3; i++)
            {
                result[i] = Number(list[i], name) * scale;
                if (Math.Abs(result[i]) > MaxCoordinate)
                {
                    throw new VizArgumentException(name + " is too large; check length_unit");
                }
            }
            return result;
        }

        private static Rgb ParseColor(object? value, string name) =>
            Rgb.TryParse(value as string, out var color) ? color : throw new VizArgumentException(name + " must look like #FF8800");
    }
}
