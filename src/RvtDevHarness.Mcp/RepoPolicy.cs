using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace RvtDevHarness.Mcp
{
    /// <summary>Whether a candidate repo passed <see cref="RepoPolicy.Check"/>, and why not when it did not.</summary>
    public sealed class RepoPolicyResult
    {
        public bool Allowed { get; }
        public string? Error { get; }

        public RepoPolicyResult(bool allowed, string? error)
        {
            Allowed = allowed;
            Error = error;
        }
    }

    /// <summary>
    /// The one place a repo gets chosen at process start: a human-maintained allow-list at
    /// <see cref="DefaultConfigPath"/>, checked once in <c>Program.Run</c> before <c>serve</c> starts; the
    /// <c>stdio</c> bridge is not checked because its repo never reaches the harness (§11). The model can no
    /// longer steer which repo's <c>hotreload.json</c> a tool call runs against (that argument is gone from
    /// every MCP tool) — this is the control that replaces it.
    /// </summary>
    public static class RepoPolicy
    {
        public const string AllowedReposKey = "allowedRepos";

        public static string DefaultConfigPath { get; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RvtDevHarness", "mcp.json");

        /// <summary>
        /// Denies unless <paramref name="candidateRepo"/> canonicalizes to an existing directory that is
        /// both listed (case/trailing-slash insensitively) in <paramref name="configPath"/>'s
        /// <c>allowedRepos</c> array and free of reparse points along its full path.
        /// </summary>
        public static RepoPolicyResult Check(string candidateRepo, string configPath)
        {
            if (string.IsNullOrWhiteSpace(candidateRepo))
            {
                return Deny("No repo was given to check against the allow-list.");
            }

            if (!File.Exists(configPath))
            {
                return Deny(
                    $"No MCP allow-list found at '{configPath}'. Create it with {{\"allowedRepos\":[\"C:\\\\path\\\\to\\\\repo\"]}} before starting the MCP server.");
            }

            List<string> allowed;
            try
            {
                var text = File.ReadAllText(configPath);
                using var document = JsonDocument.Parse(text);
                var root = document.RootElement;

                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty(AllowedReposKey, out var entries) ||
                    entries.ValueKind != JsonValueKind.Array)
                {
                    return Deny(
                        $"'{configPath}' must contain a top-level \"{AllowedReposKey}\" array of absolute repo paths.");
                }

                allowed = new List<string>();
                foreach (var entry in entries.EnumerateArray())
                {
                    if (entry.ValueKind == JsonValueKind.String)
                    {
                        var value = entry.GetString();
                        if (!string.IsNullOrWhiteSpace(value))
                        {
                            allowed.Add(value!);
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException)
            {
                return Deny(ex is JsonException
                    ? $"'{configPath}' is not valid JSON: {ex.Message}"
                    : $"'{configPath}' could not be read: {ex.Message}");
            }

            string canonicalCandidate;
            try
            {
                canonicalCandidate = Canonicalize(candidateRepo);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is IOException ||
                                        ex is NotSupportedException || ex is System.Security.SecurityException)
            {
                return Deny($"'{candidateRepo}' is not a usable path: {ex.Message}");
            }

            if (!Directory.Exists(canonicalCandidate))
            {
                return Deny($"'{canonicalCandidate}' does not exist.");
            }

            var found = false;
            foreach (var entry in allowed)
            {
                if (!Path.IsPathFullyQualified(entry))
                {
                    continue;
                }

                string canonicalEntry;
                try
                {
                    canonicalEntry = Canonicalize(entry);
                }
                catch (Exception ex) when (ex is ArgumentException || ex is IOException ||
                                            ex is NotSupportedException || ex is System.Security.SecurityException)
                {
                    continue;
                }

                if (string.Equals(canonicalEntry, canonicalCandidate, StringComparison.OrdinalIgnoreCase))
                {
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                return Deny($"'{canonicalCandidate}' is not in \"{AllowedReposKey}\" at '{configPath}'.");
            }

            var root2 = Path.GetPathRoot(canonicalCandidate) ?? string.Empty;
            var relative = canonicalCandidate.Substring(root2.Length);
            var segments = relative.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);

            var running = root2;
            foreach (var segment in segments)
            {
                running = Path.Combine(running, segment);

                if (!Directory.Exists(running))
                {
                    // The candidate itself is already known to exist (checked above), so an ancestor that
                    // cannot be seen is a refusal, not a skip.
                    return Deny($"'{running}' could not be inspected for reparse points.");
                }

                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(running);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    return Deny($"'{running}' could not be inspected for reparse points.: {ex.Message}");
                }

                if ((attributes & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint)
                {
                    return Deny($"'{running}' is a reparse point; repos behind a junction or symlink are refused.");
                }
            }

            return new RepoPolicyResult(true, null);
        }

        private static string Canonicalize(string path)
        {
            return Path.GetFullPath(path).TrimEnd('\\', '/');
        }

        private static RepoPolicyResult Deny(string error)
        {
            return new RepoPolicyResult(false, error);
        }
    }
}
