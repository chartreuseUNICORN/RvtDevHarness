# WP-0.2a [sec] — remove the model-supplied `repo` argument; enforce an `allowedRepos` allow-list

## 1. Objective

Delete the `repo` parameter from every MCP tool so the model can no longer steer which `hotreload.json`
(and therefore which `testRunner` .ps1 / files) a tool call runs against, and gate the one remaining
place a repo gets chosen — process start — behind a human-maintained `allowedRepos` allow-list.

## 2. Plan items covered

Plan `we-need-to-harden-adaptive-mist.md`, "Tool arguments reach too far" (lines 66-68): "Every MCP tool
takes a model-supplied `repo`. That repo's `hotreload.json` `testRunner` runs a `.ps1` under
ExecutionPolicy Bypass, so the model can steer code execution." Phase 0 item 2 (lines 140-143): remove
the model-supplied `repo`; check it against an `allowedRepos` list in
`%LOCALAPPDATA%\RvtDevHarness\mcp.json` holding canonical full paths and rejecting reparse points;
`BridgeCore.WithDefaultRepo` overwrites, never merges. Covers only the `repo` half of P0-2 — the `file`
half (`harness_logs.file` becoming an enum) is WP-0.2b.

Threat-model row (plan line 102): the bearer-token control "Does not stop … the agent itself. It runs as
the same user, can read the token file, and is a legitimate client." This WP's control doesn't stop that
agent either — it stops the agent pointing a legitimate call at a repo a human never approved, a narrower
control than the token (which is out of scope, WP-1.3).

## 3. Analog

**Result type shape:** `ToolOutcome` (`CliToolRunner.cs:13-25`) — small immutable class, plain
constructor, no factory methods. `RepoPolicyResult` follows the same shape.

**JSON-reading pattern:** `PreviewSummary.Parse` (`PreviewToolShaping.cs:43-92`) —
`using var document = JsonDocument.Parse(text);` then `root.ValueKind`/`TryGetProperty`/`ValueKind`
checks, wrapped in `try { … } catch (JsonException) { return null; }`. `RepoPolicy.Check` follows this
exact pattern. `System.Text.Json` is already a direct dependency of `RvtDevHarness.Mcp` (`BridgeCore.cs:6`
uses `JsonSerializer`/`JsonElement`; the csproj's `FrameworkReference Include="Microsoft.AspNetCore.App"`
brings it in-box), so this is not a new dependency.

**Pure-static-helper-with-table-tests pattern:** `HarnessToolArgs.cs` + `HarnessToolArgsTests.cs` — one
static class, one `[Test]` per behaviour with a literal expected value. `RepoPolicyTests.cs` follows the
same shape.

## 4. Files

| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Mcp\HarnessTools.cs` | modify | Delete `repo` from all 11 `[McpServerTool]` methods; forward `null` where it went. Delete the now-unused `RepoDescription` const. |
| `src\RvtDevHarness.Mcp\BridgeCore.cs` | modify | `WithDefaultRepo` overwrites a client-supplied `repo` with `_defaultRepo` when configured; strips the key when `_defaultRepo` is null. |
| `src\RvtDevHarness.Mcp\Program.cs` | modify | Resolve the effective repo for `serve`/`stdio`; call `RepoPolicy.Check`; deny with exit 7 before `ServeHost.Run`/`StdioHost.RunAsync`. |
| `src\RvtDevHarness.Mcp\RepoPolicy.cs` | new | `RepoPolicyResult` + `RepoPolicy.Check(candidateRepo, configPath)` + `RepoPolicy.DefaultConfigPath`. |
| `tests\RvtDevHarness.Tests.Unit\BridgeCoreTests.cs` | modify | Rewrite the explicit-repo test to assert overwrite; add one strip-case test. |
| `tests\RvtDevHarness.Tests.Unit\RepoPolicyTests.cs` | new | 8 cases per §6. |

Nothing outside this table may change. `HarnessResources.cs` (prior PM pass) takes no model-facing
`repo` — not touched. `HarnessToolArgs.cs` never takes `repo` (threaded separately into
`CliToolRunner.Run`) — not touched.

## 5. Prescribed changes

### 5.1 `src\RvtDevHarness.Mcp\RepoPolicy.cs` (new)

```csharp
namespace RvtDevHarness.Mcp
{
    public sealed class RepoPolicyResult
    {
        public bool Allowed { get; }
        public string? Error { get; }
        public RepoPolicyResult(bool allowed, string? error) { Allowed = allowed; Error = error; }
    }

    public static class RepoPolicy
    {
        public const string AllowedReposKey = "allowedRepos";
        public static string DefaultConfigPath { get; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RvtDevHarness", "mcp.json");
        public static RepoPolicyResult Check(string candidateRepo, string configPath) { /* rules below */ }
    }
}
```
(`using System; using System.Collections.Generic; using System.IO; using System.Text.Json;`)

Behaviour rules, in order:

1. `candidateRepo` null/whitespace → deny `"No repo was given to check against the allow-list."`.
2. `!File.Exists(configPath)` → deny: `$"No MCP allow-list found at '{configPath}'. Create it with {{\"allowedRepos\":[\"C:\\\\path\\\\to\\\\repo\"]}} before starting the MCP server."` (literal JSON shape in the message).
3. Parse inside one `try { } catch (Exception ex) when (ex is JsonException || ex is IOException) { return deny($"'{configPath}' is not valid JSON: {ex.Message}"); }` (pattern per §3): `File.ReadAllText(configPath)` → `JsonDocument.Parse(...)`. If `root.ValueKind != JsonValueKind.Object` or `!root.TryGetProperty(AllowedReposKey, out var entries)` or `entries.ValueKind != JsonValueKind.Array` → deny `$"'{configPath}' must contain a top-level \"{AllowedReposKey}\" array of absolute repo paths."`. Collect every string-typed, non-blank array entry into `List<string> allowed`.
4. Canonicalize `candidateRepo`: `Path.GetFullPath(path).TrimEnd('\\', '/')`, wrapped in `try { } catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is NotSupportedException || ex is System.Security.SecurityException)` (same exception set `RepoPath.Normalize` guards, `RepoPath.cs:36`) → deny `$"'{candidateRepo}' is not a usable path: {ex.Message}"`.
5. `!Directory.Exists(canonicalCandidate)` → deny `$"'{canonicalCandidate}' does not exist."`.
6. Canonicalize each `allowed` entry the same way (skip any that throw); compare
   `string.Equals(canonicalEntry, canonicalCandidate, StringComparison.OrdinalIgnoreCase)`. No match → deny
   `$"'{canonicalCandidate}' is not in \"{AllowedReposKey}\" at '{configPath}'."`.
7. Reparse-point walk on `canonicalCandidate`: split off the root (`Path.GetPathRoot`), then for each
   remaining segment root-to-leaf, build the running path; `if (!Directory.Exists(running)) continue;`
   (the `Directory.Exists` guard the decision specifies); else
   `if ((File.GetAttributes(running) & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint)` →
   deny `$"'{running}' is a reparse point; repos behind a junction or symlink are refused."`.
8. Otherwise → `new RepoPolicyResult(true, null)`.

### 5.2 `src\RvtDevHarness.Mcp\HarnessTools.cs`

For each of the 11 `[McpServerTool]` methods (`HarnessStatus`, `RevitQuery`, `RevitEval`, `RevitPreview`,
`RevitPreviewClear`, `RevitRun`, `HarnessBuild`, `HarnessReloadCore`, `HarnessTest`, `HarnessLogs`,
`HarnessConfig`): (1) delete the trailing `[Description(RepoDescription)] string? repo = null` parameter;
(2) every call inside that method that passed `repo` through — `runner.Run(cmd, args, repo)`,
`EvalOrPreview(..., timeoutSeconds, repo)` (in `RevitEval`), `PreviewOptions(..., timeoutSeconds, repo)`
(in `RevitPreview`) — changes `repo` to literal `null`; `CliToolRunner.Run` already falls back to its
configured default when `repo` is null/whitespace (`CliToolRunner.cs:61`:
`var resolvedRepo = string.IsNullOrWhiteSpace(repo) ? _defaultRepo : repo;`), so no new plumbing is
needed. Also delete the now-unused `private const string RepoDescription = ...;` field (lines 35-36). Do
**not** change `EvalOrPreview`/`PreviewOptions` themselves — both keep their existing `string? repo`
parameter (task INPUTS constraint; `HarnessToolsPreviewTests.cs` calls them directly with `repo: null`).

### 5.3 `src\RvtDevHarness.Mcp\BridgeCore.cs`

Replace `WithDefaultRepo` (`BridgeCore.cs:355-372`):

```csharp
private IReadOnlyDictionary<string, object?>? WithDefaultRepo(IDictionary<string, JsonElement>? args)
{
    var forwarded = new Dictionary<string, object?>(StringComparer.Ordinal);
    if (args != null) { foreach (var pair in args) { forwarded[pair.Key] = pair.Value; } }

    if (_defaultRepo != null) { forwarded[RepoArgument] = JsonSerializer.SerializeToElement(_defaultRepo); }
    else { forwarded.Remove(RepoArgument); }

    return forwarded.Count == 0 ? null : forwarded;
}
```

Rules: (1) default repo configured → `repo` is always the bridge's default, regardless of what the client
sent (overwrite, not merge); (2) no default configured → any client-supplied `repo` is stripped, other
keys pass through. Update the doc comment (currently "An explicitly supplied `repo` is never overwritten
- the client's own choice wins.") to the opposite: the bridge owns `repo`; a client-supplied value is
always replaced or removed, so a compromised MCP client cannot redirect a call at an arbitrary repo.

### 5.4 `src\RvtDevHarness.Mcp\Program.cs`

In `Run(string[] args)`, inside the `case "serve":` block, after the existing `ServeOptions.TryParse`
success path and before `return ServeHost.Run(options);`:

```csharp
var effectiveRepo = options.Repo ?? Environment.CurrentDirectory;
var policy = RepoPolicy.Check(effectiveRepo, RepoPolicy.DefaultConfigPath);
if (!policy.Allowed) { Console.Error.WriteLine(policy.Error); return ExitCodes.UsageOrConfig; }
```

Same shape in `case "stdio":`, before `return StdioHost.RunAsync(bridgeOptions).GetAwaiter().GetResult();`,
using `bridgeOptions.Repo ?? Environment.CurrentDirectory`.

`options.Repo`/`bridgeOptions.Repo` are already absolute when non-null (`ServeOptions.cs:73`,
`BridgeOptions.cs:61` both call `RepoPath.Normalize(repo)` at parse time), and `--repo` is optional for
both verbs, so `effectiveRepo` is never actually null — the "effective repo is null/absent" branch
DECISIONS item 3 asks to resolve does not arise: `RepoPolicy.Check` always receives a concrete directory
and denies it normally (not in the allow-list, or missing) if unapproved. No `using` addition is needed:
`RepoPolicy` shares `Program.cs`'s namespace; `ExitCodes`/`Environment`/`Console` usings already exist.

## 6. Tests

### 6.1 `tests\RvtDevHarness.Tests.Unit\BridgeCoreTests.cs`

| Test | Change | Assertion | Red case today |
|---|---|---|---|
| `CallToolAsync_WithAnExplicitRepoArgument_DoesNotOverwriteIt` | **Rename** to `..._OverwritesItWithTheBridgeDefault`; keep `args["repo"] = @"D:\other"` | `LastArgs!["repo"]` string is `Repo` (`@"C:\repo"`), not `@"D:\other"` | Current code preserves `"D:\other"` — fails against old `WithDefaultRepo`. |
| `CallToolAsync_WithNoDefaultRepoConfigured_StripsAnyClientSuppliedRepoArgument` | **New.** `harness.Build(defaultRepo: null)`; call with args `{repo: "D:\other", snippet: "doc.Title"}` | `LastArgs!.Keys` is `Is.EqualTo(new[] { "snippet" })` (no `"repo"`) | Today `_defaultRepo == null` so neither the overwrite nor a strip runs — `"D:\other"` passes through. |

No other test changes. `CallToolAsync_WithNoRepoArgument_InjectsTheBridgeDefaultRepo` and
`CallToolAsync_WithNoDefaultRepoConfigured_ForwardsArgumentsUnchanged` (no `repo` key supplied) behave
identically under the new logic.

### 6.2 `tests\RvtDevHarness.Tests.Unit\RepoPolicyTests.cs` (new)

Every case: write a temp config via `File.WriteAllText(configPath,
JsonSerializer.Serialize(new { allowedRepos = new[] { ... } }))` to `Path.Combine(Path.GetTempPath(),
"RvtDevHarness-RepoPolicyTests-" + Guid.NewGuid() + ".json")`; `Directory.CreateDirectory` a real temp dir
as the candidate where the case needs one to exist. `[TearDown]` deletes every config file and temp
directory the test created — **never** `RepoPolicy.DefaultConfigPath`. Red case for all 8: `RepoPolicy`
does not exist yet, so none of these compile/pass until §5.1 lands.

| Test | Setup | Assertion |
|---|---|---|
| `Check_WithRepoListedInAllowedRepos_Allows` | temp dir created; config lists its exact path | `Allowed == true` |
| `Check_WithRepoNotInAllowedRepos_Denies` | temp dir created; config lists a *different* existing temp dir | `Allowed == false`; `Error` contains the candidate path |
| `Check_WithCandidateDirectoryMissing_Denies` | config lists a path under the temp root that is never created | `Allowed == false`; `Error` contains `"does not exist"` |
| `Check_WithMissingConfigFile_DeniesNamingThePath` | `configPath` never written | `Allowed == false`; `Error` contains the literal `configPath` and `"allowedRepos"` |
| `Check_WithMalformedJson_Denies` | `File.WriteAllText(configPath, "{ not json")` | `Allowed == false`; `Error` mentions `configPath` |
| `Check_WithAllowedReposMissingOrNotArray_Denies` | config is `"{}"`, then (second assertion, same test) `"{\"allowedRepos\":\"x\"}"` | both `Allowed == false` |
| `Check_WithCaseAndTrailingSlashDifferences_StillAllows` | temp dir created; config lists it upper-cased with a trailing `\`; candidate passed is the original mixed-case path, no trailing slash | `Allowed == true` |
| `Check_WithReparsePointInCandidatePath_Denies` | `Directory.CreateDirectory(target)`; create `link` as a junction via `Process.Start`/`ProcessStartInfo { FileName = "cmd.exe", Arguments = $"/c mklink /J \"{link}\" \"{target}\"", UseShellExecute = false }` (shape per `CliEnvironment.cs:114`), `WaitForExit()`; config lists `link`; candidate = `link` | `Allowed == false`; `Error` contains `"reparse point"` |

`[TearDown]` for the junction test: `Directory.Delete(link, false)` (removes the junction point itself,
not its target) then `Directory.Delete(target, true)`.

## 7. Verification

Run from `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`:

1. `dotnet build src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug` — clean build, 0 errors.
2. `scripts\run-unit-tests.ps1` — `Failed: 0`, including the new/renamed `BridgeCoreTests` and all 8 new
   `RepoPolicyTests`.
3. Shim and Core TFMs are untouched by this WP's source — record in the engineer report that they were
   not rebuilt.

**Owed at H0, not run here:** with no `%LOCALAPPDATA%\RvtDevHarness\mcp.json`, `RvtDevHarness.Mcp.exe
serve --port 0` exits 7 naming that path; after the human creates it with the repo's path in
`allowedRepos`, `serve` starts and Claude Code's tools still work with no `repo` argument visible.

## 8. Boundaries

- **Do not touch** `HarnessToolArgs.cs`/`HarnessToolArgsTests.cs` (WP-0.2b, edits `HarnessTools.cs` again
  right after this WP), `RepoPath.cs` (its "never fails" contract, `RepoPath.cs:19-24`, relied on by
  `ServeOptions.cs:73`/`BridgeOptions.cs:61`/`StdioHost.cs:49`, is unrelated — `RepoPolicy.Check`
  canonicalizes independently, §5.1 rule 4), `CliToolRunner.cs`/`StaticCatalog.cs` (WP-0.3/0.4),
  `ServeHost.cs`/`ServeHostIntegrationTests.cs` (WP-0.1, concurrent, strategy §4 Group A), or anything
  under `src\RvtDevHarness.Shim\`.
- `EvalOrPreview`/`PreviewOptions` keep their existing `string? repo` parameter — only their two call
  sites in `HarnessTools.cs` now pass `null`. `HarnessToolsPreviewTests.cs` must keep passing unmodified.
- **No new `PackageReference`** — `System.Text.Json` is already reachable in `RvtDevHarness.Mcp` (§3).
- **Follow-up for H0/WP-0.5** (record, do not action here): the human must create
  `%LOCALAPPDATA%\RvtDevHarness\mcp.json` with this repo's path in `allowedRepos` before toggling "MCP
  Server", or `serve` now refuses to start (exit 7). The `rvtharness` SKILL.md and `templates\README.md`
  updates are WP-0.5's.
- `Program.cs`'s policy-check wiring has no new unit test: no existing `ProgramTests.cs` drives
  `Program.Run` with `"serve"`/`"stdio"`, and doing so here means the real `%LOCALAPPDATA%` path or a live
  host. `RepoPolicy.Check` is fully covered by §6.2; the wiring is verified live at H0 (§7).
- Scope cap (strategy §3): ≤ 6 files changed (this WP touches exactly 6), one build cluster (Mcp).

## 9. Done

- `grep -n RepoDescription src\RvtDevHarness.Mcp\HarnessTools.cs` → nothing (const and all 11 usages
  gone); no `[McpServerTool]` method has a `repo` parameter.
- `BridgeCore.cs`: `WithDefaultRepo` contains `forwarded.Remove(RepoArgument)` and unconditionally sets
  `forwarded[RepoArgument]` when `_defaultRepo != null` (no `ContainsKey` guard around that branch).
- `Program.cs`: both `case "serve":` and `case "stdio":` call `RepoPolicy.Check` before
  `ServeHost.Run`/`StdioHost.RunAsync`.
- `RepoPolicy.cs` exists with `RepoPolicyResult`, `RepoPolicy.Check(string, string)` and
  `RepoPolicy.DefaultConfigPath` exactly as specified in §5.1.
- §7's build and `scripts\run-unit-tests.ps1` commands both exit 0, `Failed: 0`.
- `git diff --stat` against this WP's base commit lists only the 6 paths in §4.

## 10. Research gaps

- **Not a gap:** the JSON-parser choice. `System.Text.Json` (`JsonDocument.Parse`/`catch (JsonException)`)
  is already used in this project — `BridgeCore.cs` and the direct pattern analog
  `PreviewToolShaping.cs:43-92` — existing-repo usage, not a memory-guess.
- `System.IO.FileAttributes.ReparsePoint`/`File.GetAttributes(string)` (rule 7, §5.1): no prior usage in
  this repo, no fact sheet quotes it. It is long-standing, unambiguous .NET BCL (`[Flags]` enum,
  bitwise-AND test), not a Revit API or edge case, so this does not block dispatch — the engineer should
  still confirm its current shape against live docs first, per CLAUDE.md's verification rule.
- `cmd /c mklink /J` for the reparse-point test (§6.2): an OS shell command via `ProcessStartInfo`
  (`FileName`, `Arguments`, `UseShellExecute = false`), same shape as `CliEnvironment.cs:114`/
  `McpServerLauncher.cs:648` (grepped, not read for this WP). The .NET call is verified; `mklink /J`'s own
  behaviour (junction, no admin needed) is standard `cmd` and was not separately probed live.

## 11. Amendment A1 (orchestrator, after the engineer's first pass)

Implementing §5.2 made the bridge-side `repo` dead: no tool accepts the argument any more, so the MCP SDK
drops whatever `WithDefaultRepo` injects and `CliToolRunner` always falls back to the serve host's own
`--repo`. Consequences, and the decisions taken:

1. **The stdio-side allow-list check is removed.** The stdio bridge no longer has any repo authority (its
   value never reaches the harness), so gating it on `RepoPolicy.Check` controls nothing and breaks the
   real-process `StdioBridgeRoundTripTests`. The `serve` check stays: that process picks the one effective
   repo, and it is only ever started by the human's ribbon button. `Program.cs` `case "stdio":` goes back to
   parse → `StdioHost.RunAsync`, with a two-line comment stating why there is no check there.
   §5.3 (`WithDefaultRepo` overwrite-or-strip) stays as implemented: defense-in-depth should a tool ever
   re-grow a `repo` parameter.
2. **Three test files join the Files table** (modify only the named tests):
   - `tests\RvtDevHarness.Tests.Unit\StaticCatalogTests.cs` — invert `Tools_EveryTool_DeclaresARepoPropertyInItsInputSchema`
     into `Tools_NoTool_DeclaresARepoPropertyInItsInputSchema`: assert `properties.TryGetProperty(BridgeCore.RepoArgument, out _)`
     is **false** for every tool, message `"{tool.Name} still accepts a '{BridgeCore.RepoArgument}' argument"`.
   - `tests\RvtDevHarness.Tests.Unit\BridgeRelayIntegrationTests.cs` — rename
     `CallToolAsync_HarnessStatus_ReachesTheHarnessWithTheBridgesRepoInjected` to
     `CallToolAsync_HarnessStatus_ReachesTheHarnessWithTheServersRepoNotTheBridges` and assert
     `ObservedRepos()` equals `{ _serveRepo }`; in `CallToolAsync_AfterTheServerStopsAndComesBackOnANewPort_RecoversByItself`
     assert `{ _serveRepo, _serveRepo }` with the message "The reconnected call must reach the harness with the
     server's own repo; the bridge cannot steer it." Update the class doc comment line that says "the injected
     repo argument actually arriving at the harness" to say the bridge's repo is stripped/ignored and the server's wins.
   - `tests\RvtDevHarness.Tests.Unit\StdioBridgeRoundTripTests.cs` — no edit expected; it must pass again once
     item 1 lands. If it still fails, stop and report the output.
3. §7 Done now requires `Failed: 0` across the whole suite, and `git diff --stat` may list nine paths.

## 12. Amendment A2 (orchestrator, from audit minors F1–F5, N4)

Files: `src\RvtDevHarness.Mcp\RepoPolicy.cs`, `src\RvtDevHarness.Mcp\Program.cs`, `tests\RvtDevHarness.Tests.Unit\RepoPolicyTests.cs` only.

1. **Rule 7 fails closed (audit F1).** In the ancestor walk replace `if (!Directory.Exists(running)) continue;` with a deny:
   `"'{running}' could not be inspected for reparse points."` (the candidate itself is already known to exist, so an
   ancestor that cannot be seen is a refusal, not a skip). Wrap `File.GetAttributes(running)` in
   `try { } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)` → same deny message
   with `: {ex.Message}` appended.
2. **Rule 3 guards `UnauthorizedAccessException` (audit F2).** Extend the `when` filter to
   `ex is JsonException || ex is IOException || ex is UnauthorizedAccessException`; message unchanged shape
   (`"'{configPath}' is not valid JSON: ..."` is wrong for an ACL denial — use
   `"'{configPath}' could not be read: {ex.Message}"` for the non-`JsonException` branch).
3. **Rule 6 requires fully-qualified entries (audit F3).** In the allowed-entry loop, `if (!Path.IsPathFullyQualified(entry)) continue;`
   before canonicalizing. (Verify `Path.IsPathFullyQualified(string)` exists in net8 — it does since .NET Core 2.1; cite the docs line.)
4. **Doc comment (audit F4).** `RepoPolicy.cs` class doc: "checked once in `Program.Run` before `serve` starts;
   the `stdio` bridge is not checked because its repo never reaches the harness (§11)."
5. **Pin the checked repo (audit F5).** In `Program.cs` `case "serve":`, after the allow, set `options.Repo = effectiveRepo;`
   before `ServeHost.Run(options)` so the runner and resources use the checked value, not a lazily re-read cwd.
6. **Tests.** Add `Check_WithRelativeAllowedEntry_Denies` (config lists `"."` and `"repo"`; cwd-independent → `Allowed == false`,
   `Error` contains "not in"), `Check_WithUnreadableConfig_DeniesWithoutThrowing` (write the config, then deny read via
   `icacls <file> /deny "%USERNAME%":(R)` through `ProcessStartInfo` as in the junction test; `[TearDown]` runs
   `icacls <file> /remove:d "%USERNAME%"` BEFORE deleting; assert `Allowed == false` and `Error` contains "could not be read";
   if `icacls` is unavailable, `Assert.Ignore`), and strengthen `Check_WithAllowedReposMissingOrNotArray_Denies` with
   `Does.Contain("must contain a top-level")` (audit N4). The ACL-hidden-junction case (audit H1) is NOT required as a test.
7. Verification as §7; suite `Failed: 0`, total ≥ 969 + 2.
