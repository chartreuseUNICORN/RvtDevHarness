using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// How <see cref="PreviewOverlayServer"/> colours and submits the change-preview mesh, and the
    /// optional per-machine override file that lets a human retune it LIVE — no rebuild, no shim
    /// reinstall, no Revit restart.
    ///
    /// WHY THIS EXISTS (and when it should go away): the DirectContext3D colour/transparency contract for
    /// the <c>PositionNormalColored</c> vertex format is not documented in the local API index, and the
    /// first live run rendered the overlay BLACK and OPAQUE rather than light blue at 80% transparency.
    /// The defaults below encode the best-evidenced reading (see <see cref="Default"/>), but the
    /// remaining unknowns are only answerable by looking at a real Revit frame. So the server re-reads
    /// <c>%LOCALAPPDATA%\RvtDevHarness\preview-overlay.json</c> on every frame (a cheap
    /// <see cref="File.GetLastWriteTimeUtc(string)"/> compare) and rebuilds when it changes: the human
    /// edits the file, saves, spins the view, and reads the effective style back off the shim log.
    ///
    /// THIS IS A DEV KNOB, NOT A FEATURE. Once the live log row in
    /// <c>docs\change-preview-design.md</c> §13 settles on a winning combination, bake those values into
    /// the constants below as the new defaults and DELETE the override file from the machine. Leaving a
    /// stale file behind means the next session silently renders with last week's experiment.
    ///
    /// Kernel rules honoured: Revit-free (link-compiled into the unit tests), zero dependencies beyond
    /// <c>RvtDevHarness.Protocol</c>'s hand-rolled <see cref="JsonCodec"/>, no dialogs, and never throws —
    /// a missing, unreadable, malformed or out-of-range file degrades to <see cref="Default"/> and a
    /// logged diagnostic. It is read-only state that reaches nothing but the renderer: there is no
    /// protocol op that writes it, and nothing here touches the document, the transaction gate or the
    /// save guard.
    /// </summary>
    public sealed class PreviewOverlayStyle
    {
        /// <summary>Folder name under <c>%LOCALAPPDATA%</c> shared by every harness artefact.</summary>
        public const string RootFolderName = "RvtDevHarness";

        /// <summary>Name of the optional per-machine overlay style override.</summary>
        public const string StyleFileName = "preview-overlay.json";

        /// <summary>Default overlay colour: light blue (RGB 173, 216, 230), per the plan's single-colour v1 decision.</summary>
        public const int DefaultRed = 173;

        /// <summary>Default overlay colour, green channel.</summary>
        public const int DefaultGreen = 216;

        /// <summary>Default overlay colour, blue channel.</summary>
        public const int DefaultBlue = 230;

        /// <summary>
        /// Default per-vertex transparency: 204 of 255, i.e. 80% transparent.
        ///
        /// VERIFIED (member names only, no ranges): the local API index lists
        /// <c>ColorWithTransparency.GetTransparency</c> / <c>SetTransparency(System.UInt32)</c> as the
        /// accessors matching the fourth constructor argument of
        /// <c>ColorWithTransparency(UInt32,UInt32,UInt32,UInt32)</c> —
        /// <c>C:\Users\mattycakes\.claude\skills\revit-api\references\2024\Autodesk.Revit.DB.2.B-D.md</c>
        /// lines 4053-4063. The channel is therefore TRANSPARENCY, not alpha: 0 = fully opaque,
        /// 255 = fully transparent. The previous value 51 expressed "20% transparent", which is exactly
        /// the near-opaque result the first live run showed.
        /// </summary>
        public const int DefaultVertexTransparency = 204;

        /// <summary>
        /// Default effect transparency, used only when <see cref="ApplyEffectTransparency"/> is on.
        /// 0.8 on a 0..1 scale where 0 = opaque.
        ///
        /// VERIFIED (range and direction): RevitLookup's production visualization servers drive
        /// <c>EffectInstance.SetTransparency</c> from a 0..100 UI percentage as <c>value / 100</c> and
        /// treat <c>_transparency &gt; 0</c> as "this is a transparent object" —
        /// <c>C:\Users\mattycakes\source\repos\PowerBuilder\RevitLookup\source\RevitLookup\ViewModels\Visualization\FaceVisualizationViewModel.cs:137</c>
        /// and <c>...\Core\Visualization\SolidVisualizationServer.cs:52</c>. So the parameter is 0..1 with
        /// 0 = opaque, and the original 0.8 was already the right scale and direction. This was hypothesis
        /// H3 ("SetTransparency wanted 0..100") and it is REFUTED.
        /// </summary>
        public const double DefaultEffectTransparency = 0.8;

        /// <summary>Red channel of the vertex colour, 0-255.</summary>
        public int Red { get; set; } = DefaultRed;

        /// <summary>Green channel of the vertex colour, 0-255.</summary>
        public int Green { get; set; } = DefaultGreen;

        /// <summary>Blue channel of the vertex colour, 0-255.</summary>
        public int Blue { get; set; } = DefaultBlue;

        /// <summary>
        /// Per-vertex transparency, 0-255, meaning <c>ColorWithTransparency</c>'s fourth argument:
        /// 0 = fully opaque, 255 = fully transparent.
        /// </summary>
        public int VertexTransparency { get; set; } = DefaultVertexTransparency;

        /// <summary>
        /// Whether to call <c>EffectInstance.SetColor</c>. Off by default — see <see cref="Default"/> for
        /// why calling it on a <c>PositionNormalColored</c> effect is the leading suspect for the black
        /// render.
        /// </summary>
        public bool ApplyEffectColor { get; set; }

        /// <summary>Whether to call <c>EffectInstance.SetTransparency</c>. Off by default; see <see cref="ApplyEffectColor"/>.</summary>
        public bool ApplyEffectTransparency { get; set; }

        /// <summary>Value handed to <c>EffectInstance.SetTransparency</c> when <see cref="ApplyEffectTransparency"/> is on. 0..1, 0 = opaque.</summary>
        public double EffectTransparency { get; set; } = DefaultEffectTransparency;

        /// <summary>Whether to submit the mesh during Revit's opaque pass. Off by default: a translucent overlay belongs in the transparent pass.</summary>
        public bool DrawInOpaquePass { get; set; }

        /// <summary>Whether to submit the mesh during Revit's transparent pass, and what <c>UseInTransparentPass</c> returns. On by default.</summary>
        public bool DrawInTransparentPass { get; set; } = true;

        /// <summary>
        /// Negate every vertex normal at buffer-build time. Off by default. The knob exists for
        /// hypothesis H5: if the mesh builder's triangle winding is the opposite handedness to what Revit
        /// lights against, every face is lit from behind and renders dark.
        /// </summary>
        public bool FlipNormals { get; set; }

        /// <summary>
        /// Build the vertex colours as opaque neutral white and rely on the effect instance for colour
        /// and transparency instead. Off by default. The knob exists to test the inverse of
        /// <see cref="ApplyEffectColor"/>: if the effect path is the one that governs for this vertex
        /// format, a neutral vertex colour lets it through unmodulated.
        /// </summary>
        public bool UseEffectColorOnly { get; set; }

        /// <summary>Where the values came from: <c>"file"</c> when the override file supplied at least the object, <c>"default"</c> otherwise.</summary>
        public string Source { get; set; } = "default";

        /// <summary>
        /// The built-in style, which encodes the ranked hypotheses the research supports:
        ///
        /// H1 (leading) — for the <c>*Colored</c> vertex formats the PER-VERTEX colour governs and
        /// <c>EffectInstance.SetColor</c> must not be called. Evidence: RevitLookup, the only working
        /// DirectContext3D implementation found on this machine, renders every translucent SURFACE with
        /// <c>VertexFormatBits.Position</c> — positions only, no vertex colour — and drives colour and
        /// transparency entirely through <c>EffectInstance.SetColor</c>/<c>SetTransparency</c>
        /// (<c>...\Core\Visualization\Helpers\RenderHelper.cs</c> <c>MapSurfaceBuffer</c>, and
        /// <c>...\Core\Visualization\SolidVisualizationServer.cs:174-176</c>). It never mixes the two: it
        /// never calls <c>SetColor</c> on an effect built for a <c>*Colored</c> format. The current code
        /// mixes both, and the live result was black — consistent with the effect's colour parameters
        /// (diffuse/ambient default to black) modulating the vertex colour to zero.
        ///
        /// H2 (confirmed) — <c>ColorWithTransparency</c>'s fourth argument is TRANSPARENCY, 0 = opaque.
        /// See <see cref="DefaultVertexTransparency"/>. The old value 51 meant "20% transparent", which
        /// is the observed near-opaque result.
        ///
        /// H3 (refuted) — <c>EffectInstance.SetTransparency</c> is 0..1 with 0 = opaque, so the old 0.8
        /// was already correct. See <see cref="DefaultEffectTransparency"/>.
        ///
        /// Black AND opaque together are explained by H1 + H2, which is what these defaults encode:
        /// vertex colour only, light blue, 80% transparent, transparent pass only, normals as built.
        /// </summary>
        public static PreviewOverlayStyle Default => new PreviewOverlayStyle();

        /// <summary>
        /// The overlay style file for <paramref name="localAppDataRoot"/>:
        /// <c>&lt;localAppDataRoot&gt;\RvtDevHarness\preview-overlay.json</c>.
        /// </summary>
        public static string PathFor(string localAppDataRoot)
        {
            return Path.Combine(localAppDataRoot ?? string.Empty, RootFolderName, StyleFileName);
        }

        /// <summary>
        /// Parses an override document, ignoring anything absent, of the wrong JSON type, or out of
        /// range. Malformed JSON yields <see cref="Default"/>. Never throws.
        /// </summary>
        public static PreviewOverlayStyle Parse(string json)
        {
            return Parse(json, out _);
        }

        /// <summary>
        /// Parses an override document and reports why anything was ignored. <paramref name="diagnostic"/>
        /// is null when every key was accepted (or the document was an empty object); malformed JSON
        /// yields <see cref="Default"/> plus an error string. Never throws.
        /// </summary>
        public static PreviewOverlayStyle Parse(string json, out string? diagnostic)
        {
            var style = new PreviewOverlayStyle();
            var problems = new List<string>();

            Dictionary<string, object?>? raw;
            try
            {
                raw = JsonCodec.Parse(json ?? string.Empty) as Dictionary<string, object?>;
            }
            catch (Exception ex)
            {
                diagnostic = "not valid JSON (" + ex.Message + "); using defaults.";
                return new PreviewOverlayStyle();
            }

            if (raw == null)
            {
                diagnostic = "not a JSON object; using defaults.";
                return new PreviewOverlayStyle();
            }

            style.Red = ReadByteChannel(raw, "red", style.Red, problems);
            style.Green = ReadByteChannel(raw, "green", style.Green, problems);
            style.Blue = ReadByteChannel(raw, "blue", style.Blue, problems);
            style.VertexTransparency = ReadByteChannel(raw, "vertexTransparency", style.VertexTransparency, problems);
            style.ApplyEffectColor = ReadBool(raw, "applyEffectColor", style.ApplyEffectColor, problems);
            style.ApplyEffectTransparency = ReadBool(raw, "applyEffectTransparency", style.ApplyEffectTransparency, problems);
            style.EffectTransparency = ReadUnitDouble(raw, "effectTransparency", style.EffectTransparency, problems);
            style.DrawInOpaquePass = ReadBool(raw, "drawInOpaquePass", style.DrawInOpaquePass, problems);
            style.DrawInTransparentPass = ReadBool(raw, "drawInTransparentPass", style.DrawInTransparentPass, problems);
            style.FlipNormals = ReadBool(raw, "flipNormals", style.FlipNormals, problems);
            style.UseEffectColorOnly = ReadBool(raw, "useEffectColorOnly", style.UseEffectColorOnly, problems);
            style.Source = "file";

            diagnostic = problems.Count == 0 ? null : string.Join(" ", problems.ToArray());
            return style;
        }

        /// <summary>
        /// Reads <paramref name="path"/> if it exists. A missing file is NOT a problem — it is the normal
        /// case — and yields <see cref="Default"/> with a null <paramref name="diagnostic"/>. An
        /// unreadable or malformed file also yields <see cref="Default"/>, with a diagnostic the caller
        /// should log once. Never throws.
        /// </summary>
        public static PreviewOverlayStyle LoadOrDefault(string path, out string? diagnostic)
        {
            diagnostic = null;
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    return new PreviewOverlayStyle();
                }

                var style = Parse(File.ReadAllText(path), out var parseDiagnostic);
                if (parseDiagnostic != null)
                {
                    diagnostic = "preview overlay style '" + path + "': " + parseDiagnostic;
                }

                return style;
            }
            catch (Exception ex)
            {
                diagnostic = "preview overlay style '" + path + "' could not be read (" + ex.Message + "); using defaults.";
                return new PreviewOverlayStyle();
            }
        }

        /// <summary>
        /// A one-line, stable rendering of the effective style. Used both as the human-readable log line
        /// and as the change stamp that tells the renderer a reload actually altered something.
        /// </summary>
        public string Describe()
        {
            var text = new StringBuilder();
            text.Append("rgb=").Append(Red.ToString(CultureInfo.InvariantCulture))
                .Append(',').Append(Green.ToString(CultureInfo.InvariantCulture))
                .Append(',').Append(Blue.ToString(CultureInfo.InvariantCulture));
            text.Append(" vertexTransparency=").Append(VertexTransparency.ToString(CultureInfo.InvariantCulture));
            text.Append(" vertexColor=").Append(UseEffectColorOnly ? "neutral" : "rgb");
            text.Append(" effectColor=").Append(ApplyEffectColor ? "on" : "off");
            text.Append(" effectTransparency=")
                .Append(ApplyEffectTransparency
                    ? EffectTransparency.ToString("0.###", CultureInfo.InvariantCulture)
                    : "off");
            text.Append(" passes=").Append(DescribePasses());
            text.Append(" normals=").Append(FlipNormals ? "flipped" : "normal");
            text.Append(" source=").Append(Source);
            return text.ToString();
        }

        private string DescribePasses()
        {
            if (DrawInOpaquePass && DrawInTransparentPass)
            {
                return "opaque+transparent";
            }

            if (DrawInOpaquePass)
            {
                return "opaque";
            }

            return DrawInTransparentPass ? "transparent" : "none";
        }

        private static int ReadByteChannel(Dictionary<string, object?> raw, string key, int fallback, List<string> problems)
        {
            if (!raw.TryGetValue(key, out var value))
            {
                return fallback;
            }

            if (!TryAsDouble(value, out var number))
            {
                problems.Add("'" + key + "' is not a number; kept " + fallback.ToString(CultureInfo.InvariantCulture) + ".");
                return fallback;
            }

            // Range-test as a double BEFORE narrowing. A double-to-int cast of NaN or of anything past
            // int.MaxValue is unchecked and wraps to int.MinValue, so a channel of 1e309 (+Infinity) or
            // 1.79e308 used to take the "< 0" branch and clamp to 0 — the opposite end of the range from
            // the value the human wrote.
            var rounded = Math.Round(number, MidpointRounding.AwayFromZero);
            if (double.IsNaN(rounded) || rounded < 0d || rounded > 255d)
            {
                var clamped = double.IsNaN(rounded) ? fallback : (rounded < 0d ? 0 : 255);
                problems.Add("'" + key + "' was out of range 0-255; clamped to " + clamped.ToString(CultureInfo.InvariantCulture) + ".");
                return clamped;
            }

            return (int)rounded;
        }

        private static double ReadUnitDouble(Dictionary<string, object?> raw, string key, double fallback, List<string> problems)
        {
            if (!raw.TryGetValue(key, out var value))
            {
                return fallback;
            }

            if (!TryAsDouble(value, out var number))
            {
                problems.Add("'" + key + "' is not a number; kept " + fallback.ToString("0.###", CultureInfo.InvariantCulture) + ".");
                return fallback;
            }

            if (double.IsNaN(number) || number < 0d || number > 1d)
            {
                var clamped = double.IsNaN(number) ? fallback : (number < 0d ? 0d : 1d);
                problems.Add("'" + key + "' was out of range 0-1; clamped to " + clamped.ToString("0.###", CultureInfo.InvariantCulture) + ".");
                return clamped;
            }

            return number;
        }

        private static bool ReadBool(Dictionary<string, object?> raw, string key, bool fallback, List<string> problems)
        {
            if (!raw.TryGetValue(key, out var value))
            {
                return fallback;
            }

            if (!(value is bool flag))
            {
                problems.Add("'" + key + "' is not a boolean; kept " + (fallback ? "true" : "false") + ".");
                return fallback;
            }

            return flag;
        }

        /// <summary>
        /// JsonCodec hands integers back as <see cref="long"/> and anything with a fraction or exponent as
        /// <see cref="double"/>, so both have to be accepted for every numeric key.
        /// </summary>
        private static bool TryAsDouble(object? value, out double number)
        {
            switch (value)
            {
                case long l:
                    number = l;
                    return true;
                case double d:
                    number = d;
                    return true;
                default:
                    number = 0d;
                    return false;
            }
        }
    }
}
