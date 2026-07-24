using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli.Commands
{
    /// <summary>
    /// <c>rvtharness install-shim --revit-version V [--source DIR]</c> — deploys the shim's bin
    /// output to <c>%LOCALAPPDATA%\RvtDevHarness\shim\&lt;V&gt;\</c> and writes a token-substituted
    /// <c>.addin</c> manifest to <c>%APPDATA%\Autodesk\Revit\Addins\&lt;V&gt;\</c>. Refuses to
    /// redeploy while Revit is running unless the deployed shim is byte-identical to the source.
    /// </summary>
    public sealed class InstallShimCommand : ICommand
    {
        public const string ShimDllName = "RvtDevHarness.Shim.dll";
        public const string ManifestName = "RvtDevHarness.Shim.addin";
        private const string ShimDllPathToken = "{SHIM_DLL_PATH}";

        public string Name => "install-shim";

        public int Run(string[] args, CliEnvironment env)
        {
            var valueOptions = new[] { "--revit-version", "--source" };
            var flagOptions = Array.Empty<string>();

            if (!ArgParsing.TryParse(args, valueOptions, flagOptions, out var values, out _, out var error))
            {
                env.Error.WriteLine(error);
                return ExitCodes.UsageOrConfig;
            }

            if (!values.TryGetValue("--revit-version", out var revitVersion) || string.IsNullOrWhiteSpace(revitVersion))
            {
                env.Error.WriteLine("install-shim requires --revit-version <V> (e.g. --revit-version 2024).");
                return ExitCodes.UsageOrConfig;
            }

            values.TryGetValue("--source", out var sourceArg);

            // 1. Resolve the source directory (must contain the shim DLL + the manifest template).
            var sourceDir = ResolveSourceDir(sourceArg, revitVersion, out var resolutionDetail);
            if (sourceDir == null)
            {
                env.Error.WriteLine(resolutionDetail);
                return ExitCodes.UsageOrConfig;
            }

            var sourceDll = Path.Combine(sourceDir, ShimDllName);
            if (!File.Exists(sourceDll))
            {
                env.Error.WriteLine($"No {ShimDllName} found in source dir '{sourceDir}'. {resolutionDetail}");
                return ExitCodes.UsageOrConfig;
            }

            var templatePath = Path.Combine(sourceDir, ManifestName);
            if (!File.Exists(templatePath))
            {
                env.Error.WriteLine($"No manifest template '{ManifestName}' found in source dir '{sourceDir}'.");
                return ExitCodes.UsageOrConfig;
            }

            // Target locations.
            var shimDeployDir = Path.Combine(env.LocalAppDataRoot, "RvtDevHarness", "shim", revitVersion);
            var deployedDll = Path.Combine(shimDeployDir, ShimDllName);
            var addinsDir = Path.Combine(env.AppDataRoot, "Autodesk", "Revit", "Addins", revitVersion);
            var manifestPath = Path.Combine(addinsDir, ManifestName);

            // 2. Refuse while Revit runs, unless the deployed shim is byte-identical to source.
            var revitPids = env.ProcessLister.GetRevitPids();
            if (revitPids.Count > 0)
            {
                var sourceHash = env.FileHasher.Sha256OfFile(sourceDll);
                var deployedHash = env.FileHasher.Sha256OfFile(deployedDll);
                if (deployedHash != null && sourceHash != null &&
                    string.Equals(sourceHash, deployedHash, StringComparison.OrdinalIgnoreCase))
                {
                    env.Out.WriteLine(
                        $"Revit is running (pid(s): {string.Join(", ", revitPids)}), but the deployed shim is " +
                        $"already byte-identical to the source — nothing to do.");
                    return ExitCodes.Ok;
                }

                env.Error.WriteLine(
                    $"Revit is running (pid(s): {string.Join(", ", revitPids)}) and the deployed shim differs from " +
                    $"the source. Close Revit before deploying a changed shim, then re-run install-shim.");
                return ExitCodes.Failure;
            }

            // 3. AddInId collision scan: another manifest declaring our AddInId makes Revit refuse
            //    to load the shim at startup.
            var collision = FindAddInIdCollision(addinsDir, manifestPath);
            if (collision != null)
            {
                env.Error.WriteLine(
                    $"AddInId {ShimConstantsAddInId} is already declared by another manifest: '{collision}'. " +
                    $"Remove it (or its owning add-in) before installing the shim; Revit refuses duplicate AddInIds.");
                return ExitCodes.Failure;
            }

            // 4. Deploy the bin payload (overwrite; do not delete extras).
            Directory.CreateDirectory(shimDeployDir);
            var copied = DeployFiles(sourceDir, shimDeployDir);

            // 5. Write the token-substituted manifest.
            var template = File.ReadAllText(templatePath);
            var manifest = template.Replace(ShimDllPathToken, deployedDll);
            Directory.CreateDirectory(addinsDir);
            File.WriteAllText(manifestPath, manifest);

            env.Out.WriteLine($"Deployed {copied} file(s) to '{shimDeployDir}'.");
            env.Out.WriteLine($"Wrote manifest '{manifestPath}' pointing at '{deployedDll}'.");
            env.Out.WriteLine("Start Revit and approve the security dialog once to load the shim.");
            return ExitCodes.Ok;
        }

        /// <summary>The fixed shim AddInId, lowercased for comparison. Mirrors the shim's ShimConstants.AddInId.</summary>
        private static string ShimConstantsAddInId => "09958eed-04f3-4ac0-b6fd-c938f818a1ba";

        /// <summary>
        /// Resolves the source directory. With <paramref name="sourceArg"/> it is used verbatim; otherwise the
        /// repo root (nearest ancestor containing RvtDevHarness.sln) is found by walking up from
        /// <see cref="AppContext.BaseDirectory"/>, then — among the <c>src\RvtDevHarness.Shim\bin</c> subdirs
        /// that contain <see cref="ShimDllName"/> — only those matching <paramref name="revitVersion"/> are
        /// kept (the expected TFM segment plus either the "Debug R{rv}"/"Release R{rv}" segment, or, for
        /// Revit ≤ 2024 only, the legacy plain "Debug"/"Release" + net48 layout), and the newest survivor wins.
        /// This stops a mixed R24/R25 bin from deploying the wrong target framework's shim.
        /// </summary>
        private static string? ResolveSourceDir(string? sourceArg, string revitVersion, out string detail)
        {
            if (!string.IsNullOrWhiteSpace(sourceArg))
            {
                if (!Directory.Exists(sourceArg))
                {
                    detail = $"--source directory '{sourceArg}' does not exist.";
                    return null;
                }
                detail = $"Using --source '{sourceArg}'.";
                return sourceArg;
            }

            var repoRoot = FindRepoRoot(AppContext.BaseDirectory);
            if (repoRoot == null)
            {
                detail = "Could not locate the repo root (no RvtDevHarness.sln found walking up from the CLI location). " +
                    "Pass --source <dir> pointing at the shim's bin output.";
                return null;
            }

            var binRoot = Path.Combine(repoRoot, "src", "RvtDevHarness.Shim", "bin");
            if (!Directory.Exists(binRoot))
            {
                detail = $"Shim bin folder '{binRoot}' does not exist — build the shim first, or pass --source.";
                return null;
            }

            return SelectVersionedSourceDir(binRoot, revitVersion, out detail);
        }

        /// <summary>
        /// Among the <paramref name="binRoot"/> subdirectories that contain <see cref="ShimDllName"/>, returns
        /// the newest one whose relative path matches <paramref name="revitVersion"/>'s expected TFM plus a
        /// "Debug R{rv}"/"Release R{rv}" segment (or, for Revit ≤ 2024, the legacy "Debug"/"Release" + net48
        /// layout). Returns null after setting <paramref name="detail"/> — with the exact rebuild command —
        /// when the version is not a 4-digit year or no directory survives the filter. Internal for testing.
        /// </summary>
        internal static string? SelectVersionedSourceDir(string binRoot, string revitVersion, out string detail)
        {
            string expectedTfm;
            string shortRv;
            try
            {
                expectedTfm = RevitVersionMap.TfmFor(revitVersion);
                shortRv = RevitVersionMap.ShortFor(revitVersion);
            }
            catch (ArgumentException ex)
            {
                detail = ex.Message + " Pass --source <dir> pointing at the shim's bin output.";
                return null;
            }
            var allowLegacyLayout = string.CompareOrdinal(revitVersion, "2024") <= 0;
            var buildHint = $"dotnet build src\\RvtDevHarness.Shim\\RvtDevHarness.Shim.csproj -c \"Debug R{shortRv}\"";

            var survivor = Directory
                .EnumerateFiles(binRoot, ShimDllName, SearchOption.AllDirectories)
                .Select(p => new FileInfo(p))
                .Where(f => MatchesVersion(binRoot, f.DirectoryName!, expectedTfm, shortRv, allowLegacyLayout))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault();

            if (survivor == null)
            {
                detail = $"No {ShimDllName} for Revit {revitVersion} ({expectedTfm}) found under '{binRoot}'. " +
                    $"Build it first: {buildHint}  (or pass --source <dir>).";
                return null;
            }

            detail = $"Auto-resolved shim source for Revit {revitVersion} from '{survivor.DirectoryName}' (under '{binRoot}').";
            return survivor.DirectoryName;
        }

        /// <summary>
        /// True when <paramref name="candidateDir"/>'s path relative to <paramref name="binRoot"/> carries the
        /// expected TFM segment AND a matching configuration segment: "Debug R{rv}"/"Release R{rv}", or — only
        /// when <paramref name="allowLegacyLayout"/> (Revit ≤ 2024) — the legacy plain "Debug"/"Release".
        /// </summary>
        private static bool MatchesVersion(
            string binRoot, string candidateDir, string expectedTfm, string shortRv, bool allowLegacyLayout)
        {
            var relative = candidateDir.Length > binRoot.Length
                ? candidateDir.Substring(binRoot.Length)
                : candidateDir;
            var segments = relative.Split(
                new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                StringSplitOptions.RemoveEmptyEntries);

            var hasTfm = segments.Any(s => s.Equals(expectedTfm, StringComparison.OrdinalIgnoreCase));
            if (!hasTfm)
            {
                return false;
            }

            var hasVersionedConfig = segments.Any(s =>
                s.Equals($"Debug R{shortRv}", StringComparison.OrdinalIgnoreCase) ||
                s.Equals($"Release R{shortRv}", StringComparison.OrdinalIgnoreCase));
            if (hasVersionedConfig)
            {
                return true;
            }

            if (allowLegacyLayout)
            {
                return segments.Any(s =>
                    s.Equals("Debug", StringComparison.OrdinalIgnoreCase) ||
                    s.Equals("Release", StringComparison.OrdinalIgnoreCase));
            }

            return false;
        }

        private static string? FindRepoRoot(string startDir)
        {
            var dir = new DirectoryInfo(startDir);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "RvtDevHarness.sln")))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
            return null;
        }

        /// <summary>
        /// Copies the whole runtime payload — every *.dll and *.pdb, plus *.json (the .deps.json /
        /// .runtimeconfig.json a net8 shim build emits for Revit 2025+) EXCEPT freshness-canary
        /// *.stamp.json sidecars. The Revit API assemblies are ExcludeAssets=runtime so they never
        /// appear here. Overwrites; does not delete extras. Returns the count copied.
        /// </summary>
        private static int DeployFiles(string sourceDir, string destDir)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var dll in Directory.EnumerateFiles(sourceDir, "*.dll"))
            {
                names.Add(Path.GetFileName(dll));
            }

            foreach (var pdb in Directory.EnumerateFiles(sourceDir, "*.pdb"))
            {
                names.Add(Path.GetFileName(pdb));
            }

            foreach (var json in Directory.EnumerateFiles(sourceDir, "*.json"))
            {
                var fileName = Path.GetFileName(json);
                if (fileName.EndsWith(".stamp.json", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                names.Add(fileName);
            }

            var count = 0;
            foreach (var name in names)
            {
                File.Copy(Path.Combine(sourceDir, name), Path.Combine(destDir, name), overwrite: true);
                count++;
            }
            return count;
        }

        /// <summary>
        /// Returns the path of another manifest in <paramref name="addinsDir"/> declaring our
        /// AddInId, or null if none. Our own manifest (<paramref name="ownManifestPath"/>) is
        /// ignored. Handles both the <c>AddInId</c> and <c>ClientId</c> element spellings.
        /// </summary>
        private static string? FindAddInIdCollision(string addinsDir, string ownManifestPath)
        {
            if (!Directory.Exists(addinsDir))
            {
                return null;
            }

            var ownFull = Path.GetFullPath(ownManifestPath);
            foreach (var file in Directory.EnumerateFiles(addinsDir, "*.addin"))
            {
                if (string.Equals(Path.GetFullPath(file), ownFull, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (ManifestDeclaresAddInId(file, ShimConstantsAddInId))
                {
                    return file;
                }
            }
            return null;
        }

        private static bool ManifestDeclaresAddInId(string manifestPath, string addInId)
        {
            try
            {
                var doc = new XmlDocument();
                doc.Load(manifestPath);
                foreach (XmlNode node in doc.GetElementsByTagName("AddInId"))
                {
                    if (string.Equals(node.InnerText.Trim(), addInId, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                foreach (XmlNode node in doc.GetElementsByTagName("ClientId"))
                {
                    if (string.Equals(node.InnerText.Trim(), addInId, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            catch (XmlException)
            {
                // A malformed .addin is not our concern here; ignore it for collision purposes.
            }
            catch (IOException)
            {
                // Unreadable file; ignore.
            }
            return false;
        }
    }
}
