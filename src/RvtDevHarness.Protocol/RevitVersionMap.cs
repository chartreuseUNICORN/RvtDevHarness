using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace RvtDevHarness.Protocol
{
    /// <summary>
    /// Maps a Revit version year ("2024", "2025", …) to the build coordinates a hotreload.json entry
    /// varies by — target framework moniker, short "R{nn}" suffix, default Configuration name — and
    /// expands the <c>{revitVersion}</c>/<c>{rv}</c>/<c>{tfm}</c>/<c>{configuration}</c> tokens a single
    /// entry uses to serve every supported Revit version. Hand-rolled, zero-dependency, netstandard2.0.
    /// </summary>
    public static class RevitVersionMap
    {
        // Any single {token} occurrence: a brace-delimited run of non-brace characters.
        private static readonly Regex TokenPattern = new Regex(@"\{[^{}]*\}", RegexOptions.Compiled);

        /// <summary>
        /// The target framework moniker for <paramref name="revitVersion"/>: "2019".."2024" -&gt; net48,
        /// "2025".."2026" -&gt; net8.0-windows, "2027" and later -&gt; net10.0-windows. Throws
        /// <see cref="ArgumentException"/> when the input is not
        /// a year in the supported range (<see cref="MinSupportedYear"/>-<see cref="MaxSupportedYear"/>).
        /// </summary>
        public static string TfmFor(string revitVersion)
        {
            var year = ParseYear(revitVersion);
            if (year <= 2024) return "net48";
            if (year <= 2026) return "net8.0-windows";
            return "net10.0-windows";
        }

        /// <summary>The last two digits of the year: "2024" -&gt; "24". Throws on non-4-digit-year input.</summary>
        public static string ShortFor(string revitVersion)
        {
            ParseYear(revitVersion); // validate
            return revitVersion.Substring(2);
        }

        /// <summary>The default Configuration name for a version: "2025" -&gt; "Debug R25". Throws on bad input.</summary>
        public static string DefaultConfigurationFor(string revitVersion)
        {
            return "Debug R" + ShortFor(revitVersion);
        }

        /// <summary>
        /// Substitutes the supported tokens in <paramref name="template"/> for <paramref name="revitVersion"/>.
        /// Case-sensitive, literal braces: <c>{revitVersion}</c> -&gt; "2025", <c>{rv}</c> -&gt; "25",
        /// <c>{tfm}</c> -&gt; the TFM, and <c>{configuration}</c> -&gt; <paramref name="expandedConfiguration"/>
        /// (only when a non-null value is supplied — i.e. in an assemblyPath, after the entry's own
        /// Configuration has itself been expanded). Tolerant: an unknown token, or a version that is not a
        /// 4-digit year, leaves the offending <c>{token}</c> untouched so <see cref="FindUnresolvedTokens"/>
        /// can report it rather than throwing.
        /// </summary>
        public static string ExpandTokens(string template, string revitVersion, string? expandedConfiguration = null)
        {
            if (string.IsNullOrEmpty(template))
            {
                return template;
            }

            // {revitVersion} is the raw string, substituted even when it is not a valid year (validity is
            // surfaced separately by the {rv}/{tfm} tokens, which stay unresolved for a bad year).
            var result = template.Replace("{revitVersion}", revitVersion ?? string.Empty);

            if (TryParseYear(revitVersion, out _))
            {
                result = result.Replace("{rv}", ShortFor(revitVersion!));
                result = result.Replace("{tfm}", TfmFor(revitVersion!));
            }

            if (expandedConfiguration != null)
            {
                result = result.Replace("{configuration}", expandedConfiguration);
            }

            return result;
        }

        /// <summary>Returns every remaining <c>{...}</c> occurrence in <paramref name="expanded"/>; empty if none.</summary>
        public static IList<string> FindUnresolvedTokens(string expanded)
        {
            var found = new List<string>();
            if (string.IsNullOrEmpty(expanded))
            {
                return found;
            }

            foreach (Match match in TokenPattern.Matches(expanded))
            {
                found.Add(match.Value);
            }
            return found;
        }

        /// <summary>
        /// The supported Revit-year range. 2019 is the oldest version the shim's net48 path targets;
        /// 2099 keeps the two-digit "R{nn}" convention unambiguous. Anything outside is rejected the
        /// same way as a non-year (verifier finding: "1999" previously built a bogus "Debug R99").
        /// </summary>
        public const int MinSupportedYear = 2019;
        public const int MaxSupportedYear = 2099;

        private static int ParseYear(string revitVersion)
        {
            if (!TryParseYear(revitVersion, out var year))
            {
                throw new ArgumentException(
                    $"Revit version '{revitVersion}' is not a supported Revit year ({MinSupportedYear}-{MaxSupportedYear}, e.g. 2023, 2024, 2025, 2026, 2027).",
                    nameof(revitVersion));
            }
            return year;
        }

        private static bool TryParseYear(string? revitVersion, out int year)
        {
            year = 0;
            if (revitVersion == null || revitVersion.Length != 4)
            {
                return false;
            }
            foreach (var c in revitVersion)
            {
                if (c < '0' || c > '9')
                {
                    return false;
                }
            }
            var parsed = int.Parse(revitVersion);
            if (parsed < MinSupportedYear || parsed > MaxSupportedYear)
            {
                return false;
            }
            year = parsed;
            return true;
        }
    }
}
