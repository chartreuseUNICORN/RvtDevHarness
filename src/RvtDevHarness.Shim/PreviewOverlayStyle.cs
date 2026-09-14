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
    /// the <c>PositionNormalColored</c> vertex format is not documented in the local API index, and two
    /// live runs on that format produced two different WRONG colours (see <see cref="Default"/> for the
    /// verbatim evidence). The defaults below now encode RevitLookup's proven recipe instead — a
    /// position-only vertex format with colour and transparency on the <c>EffectInstance</c> — but the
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

        /// <summary>
        /// Position-only vertex format: the buffer carries nothing but xyz, and colour + transparency come
        /// from the <c>EffectInstance</c>. This is RevitLookup's recipe and the default — see
        /// <see cref="Default"/> for why the alternative is now considered refuted on this machine.
        /// </summary>
        public const string FormatPosition = "position";

        /// <summary>
        /// The legacy format: per-vertex position + normal + <c>ColorWithTransparency</c>. Kept only so a
        /// human can re-run the refuted experiments from the override file without a rebuild.
        /// </summary>
        public const string FormatPositionNormalColored = "positionNormalColored";

        /// <summary>Default edge colour, red channel: steel blue (RGB 70, 130, 180).</summary>
        public const int DefaultEdgeRed = 70;

        /// <summary>Default edge colour, green channel.</summary>
        public const int DefaultEdgeGreen = 130;

        /// <summary>Default edge colour, blue channel.</summary>
        public const int DefaultEdgeBlue = 180;

        /// <summary>Default edge transparency on the <c>EffectInstance</c> 0..1 scale: 0, i.e. fully opaque.</summary>
        public const double DefaultEdgeTransparency = 0d;

        /// <summary>
        /// Edges drawn only in the opaque pass (the default). RevitLookup flushes its edge buffer
        /// unconditionally, i.e. in both passes, but that double-draws every line and lets a translucent
        /// surface wash them out; opaque-only keeps them crisp.
        /// </summary>
        public const string EdgePassOpaque = "opaque";

        /// <summary>Edges drawn only in the transparent pass.</summary>
        public const string EdgePassTransparent = "transparent";

        /// <summary>Edges drawn in both passes.</summary>
        public const string EdgePassBoth = "both";

        private bool? _drawInOpaquePass;

        private bool? _drawInTransparentPass;

        /// <summary>
        /// Which DirectContext3D vertex format the surface buffer uses: <see cref="FormatPosition"/>
        /// (the default, and the only one observed to honour a colour) or
        /// <see cref="FormatPositionNormalColored"/>. Anything else parses back to
        /// <see cref="FormatPosition"/> with a diagnostic.
        /// </summary>
        public string VertexFormat { get; set; } = FormatPosition;

        /// <summary>True when <see cref="VertexFormat"/> selects the position-only buffer.</summary>
        public bool IsPositionOnly =>
            !string.Equals(VertexFormat, FormatPositionNormalColored, StringComparison.OrdinalIgnoreCase);

        /// <summary>Whether to draw the mesh's triangle edges as a separate line list. On by default.</summary>
        public bool Edges { get; set; } = true;

        /// <summary>Red channel of the edge colour, 0-255.</summary>
        public int EdgeRed { get; set; } = DefaultEdgeRed;

        /// <summary>Green channel of the edge colour, 0-255.</summary>
        public int EdgeGreen { get; set; } = DefaultEdgeGreen;

        /// <summary>Blue channel of the edge colour, 0-255.</summary>
        public int EdgeBlue { get; set; } = DefaultEdgeBlue;

        /// <summary>Edge transparency handed to the edge <c>EffectInstance</c>. 0..1, 0 = opaque.</summary>
        public double EdgeTransparency { get; set; } = DefaultEdgeTransparency;

        /// <summary>
        /// Which Revit render pass(es) the edges participate in: <see cref="EdgePassOpaque"/> (the
        /// default), <see cref="EdgePassTransparent"/>, or <see cref="EdgePassBoth"/>. Anything else
        /// parses back to <see cref="EdgePassOpaque"/> with a diagnostic, matching
        /// <see cref="VertexFormat"/>'s fallback rule.
        /// </summary>
        public string EdgePass { get; set; } = EdgePassOpaque;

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
        /// Whether to call <c>EffectInstance.SetColor</c>. ON by default: on the position-only format the
        /// effect is the ONLY place a colour can come from. See <see cref="Default"/>.
        /// </summary>
        public bool ApplyEffectColor { get; set; } = true;

        /// <summary>Whether to call <c>EffectInstance.SetTransparency</c>. On by default; see <see cref="ApplyEffectColor"/>.</summary>
        public bool ApplyEffectTransparency { get; set; } = true;

        /// <summary>Value handed to <c>EffectInstance.SetTransparency</c> when <see cref="ApplyEffectTransparency"/> is on. 0..1, 0 = opaque.</summary>
        public double EffectTransparency { get; set; } = DefaultEffectTransparency;

        /// <summary>
        /// The transparency actually in effect for the surface: <see cref="EffectTransparency"/> when
        /// <see cref="ApplyEffectTransparency"/> is on, otherwise 0 (opaque). This is what the pass
        /// defaults key off.
        /// </summary>
        public double EffectiveTransparency => ApplyEffectTransparency ? EffectTransparency : 0d;

        /// <summary>
        /// Whether to submit the SURFACE during Revit's opaque pass.
        ///
        /// CHOICE (spec point 2): the two pass flags are kept, but their DEFAULTS now follow RevitLookup's
        /// rule instead of being fixed booleans — transparent pass when
        /// <see cref="EffectiveTransparency"/> is greater than 0, opaque pass otherwise
        /// (<c>...\Core\Visualization\BoundingBoxVisualizationServer.cs</c> <c>RenderScene</c>:
        /// <c>isTransparentPass &amp;&amp; _transparency &gt; 0 || !isTransparentPass &amp;&amp;
        /// _transparency == 0</c>). Writing the key in the override file still wins, because the parser
        /// only assigns the backing field when the key is actually present. Without this, dropping
        /// <c>effectTransparency</c> to 0 in the override file would leave the overlay in the transparent
        /// pass only and it would vanish.
        /// </summary>
        public bool DrawInOpaquePass
        {
            get => _drawInOpaquePass ?? EffectiveTransparency <= 0d;
            set => _drawInOpaquePass = value;
        }

        /// <summary>
        /// Whether to submit the SURFACE during Revit's transparent pass, and what
        /// <c>UseInTransparentPass</c> returns. Defaults to "yes when the surface is actually
        /// translucent" — see <see cref="DrawInOpaquePass"/>.
        /// </summary>
        public bool DrawInTransparentPass
        {
            get => _drawInTransparentPass ?? EffectiveTransparency > 0d;
            set => _drawInTransparentPass = value;
        }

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
        /// True when the edges need to appear during Revit's transparent pass — <see cref="EdgePass"/> is
        /// <see cref="EdgePassTransparent"/> or <see cref="EdgePassBoth"/> — so
        /// <c>PreviewOverlayServer.UseInTransparentPass</c> can OR this into its own transparent-pass
        /// decision even when the surface itself (<see cref="DrawInTransparentPass"/>) is opaque-only.
        /// Pure (no Revit types) so it is unit-testable on its own. False when <see cref="Edges"/> is off:
        /// there is nothing to draw in either pass.
        /// </summary>
        public bool NeedsTransparentPass()
        {
            if (!Edges)
            {
                return false;
            }

            return string.Equals(EdgePass, EdgePassTransparent, StringComparison.Ordinal) ||
                   string.Equals(EdgePass, EdgePassBoth, StringComparison.Ordinal);
        }

        /// <summary>
        /// The built-in style. The hypothesis ranking below is now settled by LIVE EVIDENCE from Revit
        /// 2024 — do NOT retry the refuted combinations, they have both been run:
        ///
        /// H1 (REFUTED, observed GREY) — "on <c>PositionNormalColored</c> the per-vertex colour governs,
        /// so set it and leave the effect alone". Run live with vertex colour 173,216,230 and
        /// <c>ColorWithTransparency</c> transparency 204, no <c>SetColor</c>/<c>SetTransparency</c> on the
        /// effect: the wall rendered a flat medium GREY and fully OPAQUE. The per-vertex colour was not
        /// honoured at all.
        ///
        /// H1b (REFUTED, observed BLACK) — "same format, but drive colour from the effect and keep the
        /// vertex colour neutral white". Run live with <c>useEffectColorOnly</c> +
        /// <c>applyEffectColor</c> + <c>applyEffectTransparency</c> at 0.8: the wall rendered BLACK and
        /// nearly opaque. The effect colour was not honoured either. Geometry was correct in both runs
        /// (right place, right size, 12 triangles for a wall), and both drew in the transparent pass only.
        ///
        /// CONCLUSION — on <c>PositionNormalColored</c> NEITHER colour path is honoured on this machine,
        /// so the format itself is the problem, not the colour plumbing. RevitLookup, the only working
        /// DirectContext3D implementation found here, uses <c>VertexFormatBits.Position</c> EVERYWHERE and
        /// drives colour and transparency purely through <c>EffectInstance.SetColor(Color)</c> +
        /// <c>SetTransparency(double)</c>
        /// (<c>...\Core\Visualization\Helpers\RenderHelper.cs</c> <c>MapSurfaceBuffer</c>;
        /// <c>...\Core\Visualization\BoundingBoxVisualizationServer.cs</c> <c>UpdateEffects</c>). These
        /// defaults are therefore exactly that recipe: position-only buffer, light blue on the effect, 80%
        /// transparent, transparent pass (because the transparency is greater than 0), plus a separate
        /// opaque <c>PrimitiveType.LineList</c> edge buffer so the shape reads at all against the model.
        ///
        /// H2 (confirmed, now unused on the default path) — <c>ColorWithTransparency</c>'s fourth argument
        /// is TRANSPARENCY, 0 = opaque. See <see cref="DefaultVertexTransparency"/>.
        ///
        /// H3 (refuted) — <c>EffectInstance.SetTransparency</c> is 0..1 with 0 = opaque, so 0.8 was
        /// already the right scale and direction. See <see cref="DefaultEffectTransparency"/>.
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

            style.VertexFormat = ReadVertexFormat(raw, "vertexFormat", style.VertexFormat, problems);
            style.Red = ReadByteChannel(raw, "red", style.Red, problems);
            style.Green = ReadByteChannel(raw, "green", style.Green, problems);
            style.Blue = ReadByteChannel(raw, "blue", style.Blue, problems);
            style.VertexTransparency = ReadByteChannel(raw, "vertexTransparency", style.VertexTransparency, problems);
            style.ApplyEffectColor = ReadBool(raw, "applyEffectColor", style.ApplyEffectColor, problems);
            style.ApplyEffectTransparency = ReadBool(raw, "applyEffectTransparency", style.ApplyEffectTransparency, problems);
            style.EffectTransparency = ReadUnitDouble(raw, "effectTransparency", style.EffectTransparency, problems);

            // Only assigned when the key is actually PRESENT: an absent pass flag must stay "derive me
            // from the effective transparency" (see DrawInOpaquePass), not be pinned to today's default.
            var opaquePass = ReadOptionalBool(raw, "drawInOpaquePass", problems);
            if (opaquePass.HasValue)
            {
                style.DrawInOpaquePass = opaquePass.Value;
            }

            var transparentPass = ReadOptionalBool(raw, "drawInTransparentPass", problems);
            if (transparentPass.HasValue)
            {
                style.DrawInTransparentPass = transparentPass.Value;
            }

            style.FlipNormals = ReadBool(raw, "flipNormals", style.FlipNormals, problems);
            style.UseEffectColorOnly = ReadBool(raw, "useEffectColorOnly", style.UseEffectColorOnly, problems);
            style.Edges = ReadBool(raw, "edges", style.Edges, problems);
            style.EdgeRed = ReadByteChannel(raw, "edgeRed", style.EdgeRed, problems);
            style.EdgeGreen = ReadByteChannel(raw, "edgeGreen", style.EdgeGreen, problems);
            style.EdgeBlue = ReadByteChannel(raw, "edgeBlue", style.EdgeBlue, problems);
            style.EdgeTransparency = ReadUnitDouble(raw, "edgeTransparency", style.EdgeTransparency, problems);
            style.EdgePass = ReadEdgePass(raw, "edgePass", style.EdgePass, problems);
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
            text.Append("format=").Append(IsPositionOnly ? FormatPosition : FormatPositionNormalColored);
            text.Append(" rgb=").Append(Red.ToString(CultureInfo.InvariantCulture))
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
            text.Append(" edges=").Append(Edges ? "on" : "off");
            text.Append(" edgePass=").Append(EdgePass);
            text.Append(" edgeRgb=").Append(EdgeRed.ToString(CultureInfo.InvariantCulture))
                .Append(',').Append(EdgeGreen.ToString(CultureInfo.InvariantCulture))
                .Append(',').Append(EdgeBlue.ToString(CultureInfo.InvariantCulture));
            text.Append(" edgeTransparency=").Append(EdgeTransparency.ToString("0.###", CultureInfo.InvariantCulture));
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

        /// <summary>
        /// Reads the vertex-format selector. Anything that is not one of the two known names — including a
        /// non-string, a typo, or a format Revit supports but this server does not build buffers for —
        /// falls back to <see cref="FormatPosition"/> with a diagnostic, because that is the only value
        /// observed to render a colour at all.
        /// </summary>
        private static string ReadVertexFormat(Dictionary<string, object?> raw, string key, string fallback, List<string> problems)
        {
            if (!raw.TryGetValue(key, out var value))
            {
                return fallback;
            }

            if (value is string text)
            {
                if (string.Equals(text, FormatPosition, StringComparison.OrdinalIgnoreCase))
                {
                    return FormatPosition;
                }

                if (string.Equals(text, FormatPositionNormalColored, StringComparison.OrdinalIgnoreCase))
                {
                    return FormatPositionNormalColored;
                }
            }

            problems.Add("'" + key + "' must be \"" + FormatPosition + "\" or \"" + FormatPositionNormalColored +
                         "\"; using \"" + FormatPosition + "\".");
            return FormatPosition;
        }

        /// <summary>
        /// Reads the edge-pass selector. Anything that is not one of the three known names — including a
        /// non-string or a typo — falls back to <see cref="EdgePassOpaque"/> with a diagnostic, matching
        /// <see cref="ReadVertexFormat"/>'s fallback rule.
        /// </summary>
        private static string ReadEdgePass(Dictionary<string, object?> raw, string key, string fallback, List<string> problems)
        {
            if (!raw.TryGetValue(key, out var value))
            {
                return fallback;
            }

            if (value is string text)
            {
                if (string.Equals(text, EdgePassOpaque, StringComparison.OrdinalIgnoreCase))
                {
                    return EdgePassOpaque;
                }

                if (string.Equals(text, EdgePassTransparent, StringComparison.OrdinalIgnoreCase))
                {
                    return EdgePassTransparent;
                }

                if (string.Equals(text, EdgePassBoth, StringComparison.OrdinalIgnoreCase))
                {
                    return EdgePassBoth;
                }
            }

            problems.Add("'" + key + "' must be \"" + EdgePassOpaque + "\", \"" + EdgePassTransparent + "\" or \"" +
                         EdgePassBoth + "\"; using \"" + EdgePassOpaque + "\".");
            return EdgePassOpaque;
        }

        /// <summary>
        /// Like <see cref="ReadBool"/> but distinguishes "absent" (null) from "present and false", so a
        /// caller can leave a derived default in place. A present-but-wrong-typed value is reported and
        /// treated as absent.
        /// </summary>
        private static bool? ReadOptionalBool(Dictionary<string, object?> raw, string key, List<string> problems)
        {
            if (!raw.TryGetValue(key, out var value))
            {
                return null;
            }

            if (!(value is bool flag))
            {
                problems.Add("'" + key + "' is not a boolean; kept the default.");
                return null;
            }

            return flag;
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
