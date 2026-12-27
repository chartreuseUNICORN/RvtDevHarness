using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using RvtDevHarness.Cli.Commands;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Mcp
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed class ElementValueArgument
    {
        [JsonPropertyName("id"), JsonRequired, Description("Element id.")]
        public long Id { get; set; }

        [JsonPropertyName("value"), JsonRequired, Description("A number, or text to color by category.")]
        public JsonElement Value { get; set; }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed class ShapeArgument
    {
        [JsonPropertyName("type"), JsonRequired, Description("point (a marker at each point), line (one polyline), box (2 opposite corners) or triangles (3 points each).")]
        public string Type { get; set; } = string.Empty;

        [JsonPropertyName("points"), JsonRequired, Description("[[x,y,z], ...] in model coordinates.")]
        public double[][] Points { get; set; } = Array.Empty<double[]>();

        [JsonPropertyName("color"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Description("#RRGGBB.")]
        public string? Color { get; set; }

        [JsonPropertyName("value"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Description("Colors the shape by the palette when it has no color.")]
        public double? Value { get; set; }

        [JsonPropertyName("size"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Description("Marker width in length_unit (default 1 ft).")]
        public double? Size { get; set; }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed class SampleArgument
    {
        [JsonPropertyName("point"), JsonRequired, Description("[x,y,z] in model coordinates.")]
        public double[] Point { get; set; } = Array.Empty<double>();

        [JsonPropertyName("value"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? Value { get; set; }

        [JsonPropertyName("vector"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Description("[x,y,z], for style vectors only.")]
        public double[]? Vector { get; set; }
    }

    /// <summary>
    /// Ready-made visual steps for the active view, so that an agent does not write code for them: thin façades over
    /// <c>rvtharness viz</c>. Only the action name is checked here; the core checks everything else and owns the gate.
    /// </summary>
    [McpServerToolType]
    public sealed class VisualizationTools
    {
        private const string Gate = " Needs the transaction gate open, which only the user can do.";
        private const string Frame =
            " The view gets a frame titled 'RvtDevHarness - {model}'; everything in it is temporary and goes when revit_show reset, or the user, closes it.";

        private const string IdsText = "Element ids.";
        private const string CategoriesText = "Category names as Revit shows them, or OST_ names. Takes what the active view shows; isolate looks in the whole model.";
        private const string ModelText = "Your own model name, such as 'Claude Opus'. Shown on the frame.";
        private const string ValuesText = "One value per element, instead of ids, categories and parameter.";
        private const string ParameterText = "Color by this parameter of the elements or their types, in the project's units.";
        private const string PaletteText = "viridis (default), heat, diverging or gray. Text values get distinct colors instead.";
        private const string CenterText = "Middle of the diverging palette (default 0).";
        private const string StepsText = "Number of color steps, 2 to 12 (default 7).";
        private const string UnitText = "Unit of the coordinates you send: ft (default), in, m, cm or mm.";
        private const string TimeoutText = "Timeout in seconds (default 60).";

        [McpServerTool(Name = "revit_show", Destructive = false, OpenWorld = false,
            UseStructuredContent = true, OutputSchemaType = typeof(ToolEnvelope))]
        [Description("Quick temporary changes to what the active Revit view shows. Use this instead of writing code. Actions: " +
                     "isolate or hide elements; color elements, either all in one color or by a value or parameter, and get the legend back; " +
                     "(rooms show better with revit_overlay or revit_analysis); select; zoom; reset, which removes all temporary graphics from the view. Name elements by ids or categories. " +
                     "color replaces earlier colors unless add is true." + Frame +
                     " isolate, hide, color and reset need the transaction gate open, which only the user can do; select and zoom do not. " +
                     "These edits discard a change that is waiting for the user's Accept.")]
        public static CallToolResult RevitShow(
            CliToolRunner runner,
            [Description("isolate, hide, color, select, zoom or reset.")] string action,
            [Description(IdsText)] long[]? ids = null,
            [Description(CategoriesText)] string[]? categories = null,
            [Description(ModelText + " Required for color.")] string? model = null,
            [Description("For color: one #RRGGBB for all of the elements.")] string? color = null,
            [Description(ValuesText)] ElementValueArgument[]? values = null,
            [Description(ParameterText)] string? parameter = null,
            [Description(PaletteText)] string? palette = null,
            [Description("Low end of the color scale (default: from the data).")] double? min = null,
            [Description("High end of the color scale (default: from the data).")] double? max = null,
            [Description(CenterText)] double? center = null,
            [Description(StepsText)] int? steps = null,
            [Description("Percent, 0 to 95 (default 0).")] int? transparency = null,
            [Description("For color: keep the colors already shown.")] bool? add = null,
            [Description(HarnessTools.SessionParameter)] string? session = null,
            [Description(TimeoutText)] int? timeoutSeconds = null)
        {
            var spec = Spec(ids, categories, model, color, values, parameter, palette, min, max, center, steps, transparency);
            spec["add"] = add;
            return Run(runner, "revit_show", action, new[] { "isolate", "hide", "color", "select", "zoom", "reset" }, string.Empty, spec, session, timeoutSeconds);
        }

        [McpServerTool(Name = "revit_overlay", Destructive = false, OpenWorld = false,
            UseStructuredContent = true, OutputSchemaType = typeof(ToolEnvelope))]
        [Description("Draws temporary 3D graphics over the active Revit view (3D, plan or section) without adding elements: markers, lines, " +
                     "boxes and triangles at coordinates you give, or the translucent volume of elements, which also works for rooms and spaces. " +
                     "Colors can follow values, and the legend comes back in the result. Actions: show, which replaces the overlay of the same " +
                     "name; list; clear, for one name or all. To color the elements themselves, revit_show color is simpler." + Frame +
                     " show needs the transaction gate open, which only the user can do, and discards a change that is waiting for the user's Accept.")]
        public static CallToolResult RevitOverlay(
            CliToolRunner runner,
            [Description("show, list or clear.")] string action,
            [Description(ModelText + " Required for show.")] string? model = null,
            [Description("Names the overlay, so that several can be shown together (default 'overlay').")] string? name = null,
            [Description("What it shows, for list.")] string? title = null,
            [Description("Shapes to draw.")] ShapeArgument[]? shapes = null,
            [Description(UnitText)] string? length_unit = null,
            [Description(IdsText)] long[]? ids = null,
            [Description(CategoriesText)] string[]? categories = null,
            [Description("#RRGGBB for whatever has no color of its own.")] string? color = null,
            [Description(ValuesText)] ElementValueArgument[]? values = null,
            [Description(ParameterText)] string? parameter = null,
            [Description(PaletteText)] string? palette = null,
            [Description("Low end of the color scale (default: from the data).")] double? min = null,
            [Description("High end of the color scale (default: from the data).")] double? max = null,
            [Description(CenterText)] double? center = null,
            [Description(StepsText)] int? steps = null,
            [Description("Percent, 0 to 95 (default 50). Lines stay opaque.")] int? transparency = null,
            [Description(HarnessTools.SessionParameter)] string? session = null,
            [Description(TimeoutText)] int? timeoutSeconds = null)
        {
            var spec = Spec(ids, categories, model, color, values, parameter, palette, min, max, center, steps, transparency);
            spec["name"] = name;
            spec["title"] = title;
            spec["shapes"] = shapes;
            spec["length_unit"] = length_unit;
            return Run(runner, "revit_overlay", action, new[] { "show", "list", "clear" }, "overlay", spec, session, timeoutSeconds);
        }

        [McpServerTool(Name = "revit_analysis", Destructive = false, OpenWorld = false,
            UseStructuredContent = true, OutputSchemaType = typeof(ToolEnvelope))]
        [Description("Shows numbers in the active Revit view with Revit's own analysis display, including its legend in the view. It sets up the " +
                     "results, the display style and the color scale. Styles: surface (smooth colors on faces), bands (color steps), markers " +
                     "(points with their values as text), vectors (arrows). Data: one value per element (values, or parameter with ids or " +
                     "categories), or samples at points. Samples with surface or bands are painted on the nearest faces of the elements in ids " +
                     "or categories. Actions: show, which replaces the display already there; clear. While shown, the model holds one extra " +
                     "display style, which clear and revit_show reset delete. The view gets a frame titled 'RvtDevHarness - {model}'. If the user closes that frame, the " +
                     "results stay until clear or reset." + Gate +
                     " Discards a change that is waiting for the user's Accept.")]
        public static CallToolResult RevitAnalysis(
            CliToolRunner runner,
            [Description("show or clear.")] string action,
            [Description(ModelText + " Required for show.")] string? model = null,
            [Description("surface (default), bands, markers or vectors.")] string? style = null,
            [Description("Heading of the legend.")] string? title = null,
            [Description("Unit shown in the legend (default: the parameter's).")] string? unit = null,
            [Description(IdsText)] long[]? ids = null,
            [Description(CategoriesText)] string[]? categories = null,
            [Description(ValuesText + " Numbers only.")] ElementValueArgument[]? values = null,
            [Description("Show this numeric parameter of the elements or their types.")] string? parameter = null,
            [Description("Points with a value each, or a vector each for style vectors.")] SampleArgument[]? samples = null,
            [Description(UnitText)] string? length_unit = null,
            [Description("Faces to paint: auto (default: the floor of rooms, the top of slabs, all sides of the rest), top, bottom or all.")] string? faces = null,
            [Description("viridis (default), heat, diverging or gray.")] string? palette = null,
            [Description("Low end of the color scale (default: from the data).")] double? min = null,
            [Description("High end of the color scale (default: from the data).")] double? max = null,
            [Description(CenterText)] double? center = null,
            [Description(StepsText)] int? steps = null,
            [Description("Percent, 0 to 95 (default 0).")] int? transparency = null,
            [Description(HarnessTools.SessionParameter)] string? session = null,
            [Description(TimeoutText)] int? timeoutSeconds = null)
        {
            var spec = Spec(ids, categories, model, null, values, parameter, palette, min, max, center, steps, transparency);
            spec["style"] = style;
            spec["title"] = title;
            spec["unit"] = unit;
            spec["samples"] = samples;
            spec["length_unit"] = length_unit;
            spec["faces"] = faces;
            return Run(runner, "revit_analysis", action, new[] { "show", "clear" }, "analysis", spec, session, timeoutSeconds);
        }

        private static Dictionary<string, object?> Spec(
            long[]? ids, string[]? categories, string? model, string? color, ElementValueArgument[]? values, string? parameter,
            string? palette, double? min, double? max, double? center, int? steps, int? transparency) => new Dictionary<string, object?>
        {
            ["ids"] = ids,
            ["categories"] = categories,
            ["model"] = model,
            ["color"] = color,
            ["values"] = values,
            ["parameter"] = parameter,
            ["palette"] = palette,
            ["min"] = min,
            ["max"] = max,
            ["center"] = center,
            ["steps"] = steps,
            ["transparency"] = transparency,
        };

        /// <param name="family">Prefix of the CLI action: "overlay" makes show "overlay" and clear "overlay-clear".</param>
        private static CallToolResult Run(
            CliToolRunner runner, string tool, string action, string[] actions, string family, Dictionary<string, object?> spec, string? session, int? timeoutSeconds)
        {
            if (Array.IndexOf(actions, action) < 0)
            {
                return CliToolRunner.ToCallToolResult(new ToolOutcome(ExitCodes.UsageOrConfig, string.Empty,
                    tool + ": action must be one of " + string.Join(", ", actions) + "."));
            }

            var verb = family.Length == 0 ? action : action == "show" ? family : family + "-" + action;
            return CliToolRunner.ToCallToolResult(runner.Run(new VizCommand(), Args(verb, spec, session, timeoutSeconds), null, toolName: tool));
        }

        /// <summary>The <c>viz</c> argument vector; arguments the caller left out are not sent.</summary>
        internal static string[] Args(string verb, Dictionary<string, object?> spec, string? session, int? timeoutSeconds)
        {
            var given = spec.Where(p => p.Value != null).ToDictionary(p => p.Key, p => p.Value);
            var args = new List<string> { "viz", verb, "--json" };
            if (given.Count > 0)
            {
                args.Add("--spec");
                args.Add(JsonSerializer.Serialize(given));
            }
            if (timeoutSeconds.HasValue)
            {
                args.Add("--timeout");
                args.Add(timeoutSeconds.Value.ToString(CultureInfo.InvariantCulture));
            }
            if (!string.IsNullOrWhiteSpace(session))
            {
                args.Add("--session");
                args.Add(session.Trim());
            }
            return args.ToArray();
        }
    }
}
