# WP-0.3 — Tool annotations and typed envelope [mech]

## 1. Objective

Add SDK tool annotations to the 11 `HarnessTools` methods and extend `CliToolRunner.ToCallToolResult`'s
structured-content envelope with `exitName`/`runId`/`ok`/`summary`/`data`/`truncated`/`stdoutTail`, capping
output at 16 KB, without changing any tool's description, signature, body, or existing structured fields.

## 2. Plan items covered

Phase 0 items 3 (Tool annotations) and 4 (Typed envelope); item 6's `StaticCatalogTests` (annotations present)
and `CliToolRunnerTests` bullets.

## 3. Analog

`CliToolRunner.ToCallToolResult` (`src\RvtDevHarness.Mcp\CliToolRunner.cs:104-140`) is itself the file being
extended, so the analog for the *pattern* of shaping is `PreviewToolShaping.cs`: pure, static, string/dictionary
building with no I/O, no Revit dependency — the new `HarnessToolResult` helper follows the same shape (a plain
sealed class with static pure helpers), not a DTO wired into the SDK's schema machinery.

## 4. Files

| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Mcp\HarnessTools.cs` | modify | Add properties to each of the 11 existing `[McpServerTool(Name = "...")]` attributes only; no other line changes. |
| `src\RvtDevHarness.Mcp\HarnessToolResult.cs` | new | `ExitNameFor(int)`, `CapUtf8(string, int)`, `Tail(string, int)` — pure static helpers used by `CliToolRunner`. |
| `src\RvtDevHarness.Mcp\CliToolRunner.cs` | modify | `ToCallToolResult` adds the 7 new envelope keys and the 16 KB cap; everything else (including existing `extraStructured` flattening) unchanged. |
| `tests\RvtDevHarness.Tests.Unit\StaticCatalogTests.cs` | modify | Add one test asserting each tool's `McpServerToolAttribute` annotation values via reflection. |
| `tests\RvtDevHarness.Tests.Unit\CliToolRunnerTests.cs` | modify | Add tests for the new envelope keys and the 16 KB cap. |

`StaticCatalog.cs` is **dropped from scope**: annotations live entirely on the attribute already read by
`StaticCatalogTests` through reflection (see §5); the catalog's `Tool` objects need no code change (the SDK
attribute binding is not touched by this WP — see Research gaps for `Tool.Annotations`, which this spec avoids
reading).

## 5. Prescribed changes

### 5.1 `HarnessTools.cs` — attribute properties only

For each method, change only the `[McpServerTool(Name = "...")]` line (one line each; method bodies, parameter
lists and `[Description(...)]` text are untouched). Per RS-01 Q1: `ReadOnly` defaults `false`, `Destructive`
defaults `true`, `Idempotent` defaults `false`, `OpenWorld` defaults `true`. Every tool sets `OpenWorld = false`
explicitly (plan: "All tools `OpenWorld=false`"); every tool except `revit_eval` and `revit_run` sets
`Destructive = false` explicitly, because the SDK default is `true` and the plan's table calls them non-destructive
or doesn't mention destructiveness only where the tool is inherently read-only or dry-run:

| Method (line) | New attribute line |
|---|---|
| `HarnessStatus` (`HarnessTools.cs:45`) | `[McpServerTool(Name = "harness_status", ReadOnly = true, Destructive = false, OpenWorld = false)]` |
| `RevitQuery` (`:62`) | `[McpServerTool(Name = "revit_query", ReadOnly = true, Destructive = false, OpenWorld = false)]` |
| `RevitEval` (`:79`) | `[McpServerTool(Name = "revit_eval", Destructive = true, OpenWorld = false)]` |
| `RevitPreview` (`:165`) | `[McpServerTool(Name = "revit_preview", Destructive = false, OpenWorld = false)]` |
| `RevitPreviewClear` (`:282`) | `[McpServerTool(Name = "revit_preview_clear", Destructive = false, Idempotent = true, OpenWorld = false)]` |
| `RevitRun` (`:298`) | `[McpServerTool(Name = "revit_run", Destructive = true, OpenWorld = false)]` |
| `HarnessBuild` (`:317`) | `[McpServerTool(Name = "harness_build", Destructive = false, OpenWorld = false)]` |
| `HarnessReloadCore` (`:327`) | `[McpServerTool(Name = "harness_reload_core", Destructive = false, OpenWorld = false)]` |
| `HarnessTest` (`:341`) | `[McpServerTool(Name = "harness_test", Destructive = false, OpenWorld = false)]` |
| `HarnessLogs` (`:361`) | `[McpServerTool(Name = "harness_logs", ReadOnly = true, Destructive = false, OpenWorld = false)]` |
| `HarnessConfig` (`:380`) | `[McpServerTool(Name = "harness_config", ReadOnly = true, Destructive = false, OpenWorld = false)]` |

Rule: do **not** set `UseStructuredContent` or `OutputSchemaType` on any attribute in this WP (see Research
gaps — RS-01 does not establish how they interact with the hand-built `CallToolResult.StructuredContent` these
methods already return at `CliToolRunner.cs:132-139`). The `HarnessToolResult` type exists only as the
shape-contract helper described below, not as `OutputSchemaType`.

### 5.2 `HarnessToolResult.cs` (new)

```csharp
namespace RvtDevHarness.Mcp
{
    /// <summary>Pure helpers for the envelope CliToolRunner.ToCallToolResult builds. No I/O, no SDK types.</summary>
    public static class HarnessToolResult
    {
        /// <summary>The ExitCodes constant name for a code, or "Unknown" for anything outside 0-9.</summary>
        public static string ExitNameFor(int exitCode) => exitCode switch
        {
            RvtDevHarness.Protocol.ExitCodes.Ok => nameof(RvtDevHarness.Protocol.ExitCodes.Ok),
            RvtDevHarness.Protocol.ExitCodes.Failure => nameof(RvtDevHarness.Protocol.ExitCodes.Failure),
            RvtDevHarness.Protocol.ExitCodes.NoRevit => nameof(RvtDevHarness.Protocol.ExitCodes.NoRevit),
            RvtDevHarness.Protocol.ExitCodes.NoShimPipe => nameof(RvtDevHarness.Protocol.ExitCodes.NoShimPipe),
            RvtDevHarness.Protocol.ExitCodes.ShimStale => nameof(RvtDevHarness.Protocol.ExitCodes.ShimStale),
            RvtDevHarness.Protocol.ExitCodes.BusyOrTimeout => nameof(RvtDevHarness.Protocol.ExitCodes.BusyOrTimeout),
            RvtDevHarness.Protocol.ExitCodes.StaleImplLoad => nameof(RvtDevHarness.Protocol.ExitCodes.StaleImplLoad),
            RvtDevHarness.Protocol.ExitCodes.UsageOrConfig => nameof(RvtDevHarness.Protocol.ExitCodes.UsageOrConfig),
            RvtDevHarness.Protocol.ExitCodes.GateClosed => nameof(RvtDevHarness.Protocol.ExitCodes.GateClosed),
            RvtDevHarness.Protocol.ExitCodes.CoreContractMismatch => nameof(RvtDevHarness.Protocol.ExitCodes.CoreContractMismatch),
            _ => "Unknown",
        };

        /// <summary>
        /// Caps <paramref name="s"/> to at most <paramref name="maxBytes"/> UTF-8 bytes, cutting on a char
        /// boundary (binary search on char count so no truncation splits a surrogate pair). Returns the
        /// original string unchanged with truncated=false when it already fits.
        /// </summary>
        public static (string Text, bool Truncated) CapUtf8(string s, int maxBytes)
        {
            if (string.IsNullOrEmpty(s) || System.Text.Encoding.UTF8.GetByteCount(s) <= maxBytes)
            {
                return (s ?? string.Empty, false);
            }

            int lo = 0, hi = s.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (System.Text.Encoding.UTF8.GetByteCount(s, 0, mid) <= maxBytes) lo = mid; else hi = mid - 1;
            }
            return (s.Substring(0, lo), true);
        }

        /// <summary>The last <paramref name="maxChars"/> characters of <paramref name="s"/>, or all of it.</summary>
        public static string Tail(string s, int maxChars)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= maxChars) return s ?? string.Empty;
            return s.Substring(s.Length - maxChars);
        }
    }
}
```

Rules:
1. `ExitNameFor` never throws; unmapped codes return `"Unknown"`.
2. `CapUtf8` never splits a UTF-16 surrogate pair (binary search is on `string.Length`, i.e. char count, and
   `Encoding.UTF8.GetByteCount(s, 0, mid)` only ever sees a prefix ending on a char boundary).
3. `Tail` never throws on `null`/short input.

### 5.3 `CliToolRunner.ToCallToolResult` (`CliToolRunner.cs:104-140`)

Hooks into the existing body between the `text`/`fields` construction (`:109-131`) and the `return new
CallToolResult { ... }` (`:134-139`). Keep every existing line (`extraStructured` flattening at `:120-126`,
`fields["exitCode"]`/`["stdout"]`/`["stderr"]` at `:128-130`) exactly as-is; insert the new keys and the cap:

```csharp
// after the existing `fields["exitCode"] = outcome.ExitCode;` block, before SerializeToElement:
var (cappedText, textTruncated) = HarnessToolResult.CapUtf8(text.ToString(), 16384);
var (cappedStdout, stdoutTruncated) = HarnessToolResult.CapUtf8(outcome.Stdout, 16384);
var truncated = textTruncated || stdoutTruncated;

fields["exitName"] = HarnessToolResult.ExitNameFor(outcome.ExitCode);
fields["runId"] = null;          // Phase 3 mints this; always null until then
fields["ok"] = outcome.ExitCode == 0;
fields["summary"] = null;        // reserved for Phase 3; no tool populates it yet
fields["data"] = null;           // reserved for Phase 3; existing per-tool extras stay flattened at top level
fields["truncated"] = truncated;
fields["stdoutTail"] = truncated ? HarnessToolResult.Tail(outcome.Stdout, 4096) : null;
fields["stdout"] = cappedStdout; // was outcome.Stdout

var structured = JsonSerializer.SerializeToElement(fields);

return new CallToolResult
{
    Content = new List<ContentBlock> { new TextContentBlock { Text = cappedText } }, // was text.ToString()
    StructuredContent = structured,
    IsError = outcome.ExitCode != 0,
};
```

Rules:
1. `fields["exitCode"]`, `fields["stderr"]` keep their existing uncapped assignment lines exactly (`:128`,
   `:130`); only the `Content`'s text and the `fields["stdout"]` value are capped, per the invariant "16 KB cap
   applied to the text content and the `stdout` key".
2. `stdoutTail` is `null` unless `truncated` is `true`, in which case it is the last 4096 characters of the
   **uncapped** `outcome.Stdout` (not of `cappedText`).
3. `extraStructured` (the existing `previewed`/`gateOpen`/`changeSetId`/`state`/`options`/`optionCount`/
   `failedOption`/`label` fields the preview and eval tools add — `HarnessTools.cs:144-162,207-279`) is **not**
   nested under `data`; it keeps flattening into `fields` exactly as today (`CliToolRunner.cs:120-126`
   unchanged). `data` is reserved and stays `null` in this WP — nesting the existing extras would contradict
   the (unchanged, out-of-scope) tool descriptions that tell the agent to read `structuredContent.previewed`
   etc. directly.
4. No `ResourceLinkBlock` is added anywhere — that is Phase 3 (plan line 159), not this WP.

## 6. Tests

### `StaticCatalogTests.cs`

- **`HarnessTools_EveryMethod_HasAnnotationsMatchingTheHardenedTable`** (new). Via
  `typeof(HarnessTools).GetMethods(BindingFlags.Public | BindingFlags.Static)`, for each method read
  `GetCustomAttribute<ModelContextProtocol.Server.McpServerToolAttribute>()`; skip methods with no attribute.
  Build an expected dictionary keyed by `attr.Name` with the 11 rows from §5.1 (`ReadOnly`, `Destructive`,
  `Idempotent`, `OpenWorld` booleans). Assert all four values match for every one of the 11 names, and that
  exactly 11 methods carry the attribute.
  **Red case today:** every attribute currently has no properties set, so all four read back at SDK defaults
  (`ReadOnly=false, Destructive=true, Idempotent=false, OpenWorld=true`) for every tool — the assertion fails
  immediately for `harness_status` (`ReadOnly` expected `true`, actual `false`).

### `CliToolRunnerTests.cs`

- **`ToCallToolResult_WithOkExitCode_SetsExitNameOkTrueAndNullRunIdDataSummary`**. `ToCallToolResult(new
  ToolOutcome(0, "hi", ""))`; assert `exitName=="Ok"`, `ok==true`, `runId` is `JsonValueKind.Null`, `data` is
  `JsonValueKind.Null`, `summary` is `JsonValueKind.Null`.
  **Red case:** `StructuredContent.Value.TryGetProperty("exitName", out _)` returns `false` today.
- **`ToCallToolResult_WithGateClosedExitCode_MapsExitNameToGateClosed`**. Exit code 8 → `exitName=="GateClosed"`,
  `ok==false`. **Red case:** property absent today.
- **`ToCallToolResult_WithUnmappedExitCode_ExitNameIsUnknown`**. Exit code `42` → `exitName=="Unknown"`.
  **Red case:** property absent today.
- **`ToCallToolResult_WithShortStdout_IsNotTruncatedAndStdoutTailIsNull`**. `ToolOutcome(0, "short", "")` →
  `truncated==false`, `stdoutTail` is `JsonValueKind.Null`, `stdout=="short"`.
  **Red case:** `truncated`/`stdoutTail` properties absent today.
- **`ToCallToolResult_WithStdoutOverSixteenKb_TruncatesStdoutAndSetsStdoutTail`**. Build `stdout` = 20000 ASCII
  `'a'` characters (20000 bytes). Assert `truncated==true`; `Encoding.UTF8.GetByteCount(fields["stdout"].GetString())
  <= 16384`; `stdoutTail` equals the last 4096 characters of the original 20000-char string (also exactly `'a'`
  repeated 4096 times, since ASCII makes byte/char count equal here — this is intentional so the expected value
  is computable without guessing the cap boundary).
  **Red case:** `outcome.Stdout` passes through uncapped today (`CliToolRunner.cs:129` as it exists before this
  change), so `fields["stdout"]` would be 20000 bytes and the byte-count assertion fails; `stdoutTail` is absent.
- Existing tests (`Run_WithSuccessfulCommand_CapturesStdoutAndExitCode`,
  `ToCallToolResult_WithZeroExitCode_IsNotAnErrorAndCarriesStdout`,
  `ToCallToolResult_WithNonZeroExitCode_IsAnErrorAndAppendsStderr`,
  `ToCallToolResult_WithEmptyStderr_OmitsTheSeparator`) must stay green unmodified: none of their strings
  exceed 16384 bytes, so capping is a no-op for them.

## 7. Verification

1. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug`
   → 0 Warning(s), 0 Error(s).
2. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1`
   → `Failed: 0`; expected new total is baseline `1010` + 6 new tests (1 in `StaticCatalogTests`, 5 in
   `CliToolRunnerTests`) = **1016**.
3. Filtered form: `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1 -filter "FullyQualifiedName~StaticCatalogTests|FullyQualifiedName~CliToolRunnerTests"`
   → `Failed: 0`.
4. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"`
   → builds (this WP touches no shim/Revit code, so this is a smoke check that nothing elsewhere broke).
5. `git diff --stat -- C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Mcp\HarnessTools.cs C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Mcp\HarnessToolResult.cs C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Mcp\CliToolRunner.cs C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Unit\StaticCatalogTests.cs C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Unit\CliToolRunnerTests.cs`
   → lists only these 5 paths.

## 8. Boundaries

- Do not touch: tool descriptions, parameter lists or bodies in `HarnessTools.cs` (WP-0.2 just hardened them);
  `StaticCatalog.cs`; `HarnessToolArgs.cs`; `PreviewToolShaping.cs`; `BridgeCore.cs`; any shim file.
- Sibling WP-0.5 (docs, concurrent): `.claude\skills\rvtharness\SKILL.md`, `templates\README.md`,
  `.mcp.json`, new `docs\agent-loop-design.md`. Any diff touching these is WP-0.5's, not this WP's.
- CLAUDE.md rails that apply here (quoted): "Never add a PackageReference to it" (the `RvtDevHarness.Mcp.csproj`
  — this WP adds zero new dependencies, only a new file in the same project) and "Loopback only" is unaffected
  (no transport code in scope). Gate/guard/`HttpServer`/`CoreHost` work is explicitly routed to
  `security-executor`, not touched here — confirms this WP stays Mcp-only.
- Threat-model — entry points this change touches and the rule that covers each:
  - **`serve` mode, HTTP, any of the 11 tool names** → every tool method returns through
    `CliToolRunner.ToCallToolResult` (`HarnessTools.cs` calls at `:59,76,144,159,162,...,387`), so the new
    envelope keys and the 16 KB cap apply uniformly regardless of which tool was called — covered by §5.3
    being the single shaping function all 11 methods funnel through.
  - **`stdio` bridge** → relays whatever `serve` returned over its own HTTP call to the real server; it does
    not reshape `CallToolResult` itself, so the same envelope reaches it unchanged — no separate rule needed,
    but noted because a future stdio-side reshaping would need to preserve these keys.
  - **A client reading `structuredContent` before this WP's keys exist** (e.g. a cached/older client expecting
    only `exitCode`/`stdout`/`stderr`) → unaffected, since all existing keys keep their exact names, types and
    positions; only new keys are added (additive).
- Annotation values must exactly match the table in §5.1; no tool's `ReadOnly`/`Destructive`/`Idempotent`
  changes the actual gate/guard behaviour described in `CommandInvoker`/`TransactionGate` — annotations are
  advisory metadata for MCP clients only and must not be read anywhere in this WP as a gating mechanism.

## 9. Done

- `git diff --stat` scoped to the 5 files in §4 shows only those paths changed.
- All 11 `[McpServerTool]` attributes in `HarnessTools.cs` match §5.1 exactly (verifiable by the new
  `StaticCatalogTests` test, which the auditor re-runs).
- `CliToolRunner.ToCallToolResult`'s `StructuredContent` always carries the 10 keys
  `{exitCode, exitName, runId, ok, summary, data, truncated, stdoutTail, stdout, stderr}` for every outcome
  (plus whatever `extraStructured` flattened in, as today; an extra with one of those 10 names is overwritten,
  extending the existing "extras never overwrite exitCode/stdout/stderr" rule), verifiable by the new
  `CliToolRunnerTests` tests.
- Verification commands 1-4 in §7 all pass with the exact observations stated.
- No tool description string, method signature, or `HarnessToolArgs`/`PreviewToolShaping` file changed
  (`git diff` against those paths is empty).

## 10. Research gaps

- `UNVERIFIED:` whether `McpServerToolAttribute.UseStructuredContent=true` combined with
  `OutputSchemaType=typeof(HarnessToolResult)` re-wraps, discards, or validates a `CallToolResult` whose
  `StructuredContent` the tool method already sets by hand (as every `HarnessTools` method does via
  `CliToolRunner.ToCallToolResult`). RS-01 Q1/Q2 document the attribute's properties and that
  `UseStructuredContent` populates `Tool.OutputSchema` plus `CallToolResult.StructuredContent`, but not what
  happens when the method's return value is already a fully-formed `CallToolResult` rather than a plain object
  the SDK serializes itself. **Default taken by this spec:** leave `UseStructuredContent`/`OutputSchemaType`
  unset on all 11 attributes; `HarnessToolResult` stays a plain helper class, not wired to `OutputSchemaType`.
  Follow-up: a future WP (after a researcher answers this) may set `UseStructuredContent=true` +
  `OutputSchemaType=typeof(HarnessToolResult)` once it's confirmed safe, and give `HarnessToolResult` real
  properties matching the envelope instead of just static helpers.
- `UNVERIFIED:` the shape of `Tool.Annotations` / `ToolAnnotations` (property names such as `ReadOnlyHint`,
  as used by the MCP spec) is not quoted anywhere in RS-01 or the repo. This spec avoids the gap entirely: the
  new `StaticCatalogTests` test reads annotations via reflection on `McpServerToolAttribute` (verified in RS-01
  Q1), never via `Tool.Annotations`. No engineer action needed unless a future WP wants to assert annotations
  on the serialized `Tool` object itself.

## 11. Amendment A1 (orchestrator, 2026-11-06, after audit PASS with minors F1/F2 — see `audits\WP-0.3.md`)

Same file table; same Done rules; expected suite total becomes **1021** (1016 + 5 tests below).

1. **F1 — `CapUtf8` must never end on a high surrogate.** After the binary search, before returning:
   `if (lo > 0 && char.IsHighSurrogate(s[lo - 1])) lo--;`. §5.2 rule 2 now reads: "the returned prefix never
   ends on a lone high surrogate (checked explicitly after the search; `GetByteCount` counts a lone surrogate as
   3 bytes, so the search alone can land on one)."
2. **F2 — `Tail` must never start on a low surrogate.** Compute `start = s.Length - maxChars`; then
   `if (start > 0 && char.IsLowSurrogate(s[start])) start++;` and return `s.Substring(start)`.
3. **F5 — `Tail` guards `maxChars <= 0`:** return `string.Empty`.
4. **F3 decision — `stdoutTail` is the tail of stdout only when stdout itself was cut.** §5.3 rule 2 becomes:
   `truncated = textTruncated || stdoutTruncated` (unchanged); `fields["stdoutTail"] = stdoutTruncated ?
   HarnessToolResult.Tail(outcome.Stdout, 4096) : null;`. A text-only truncation (long `textOverride` or long
   stderr with short stdout) therefore gives `truncated=true, stdoutTail=null`. `stderr` stays uncapped in this WP
   (invariant: the cap covers the text content and the `stdout` key) — recorded in the design doc's residual register
   by the orchestrator, not by this WP.
5. **F4 — doc comment** on `ToCallToolResult` (`CliToolRunner.cs:99-103`): replace "Extra fields never overwrite
   those three - an agent must be able to read exitCode unconditionally." with "Extra fields never overwrite the
   ten envelope keys (exitCode, exitName, runId, ok, summary, data, truncated, stdoutTail, stdout, stderr) - an
   agent must be able to read exitCode and ok unconditionally."
6. **F6/SQ4 — tests** (add to `CliToolRunnerTests.cs` unless noted; each must fail against the pre-amendment code
   where a red case is stated):
   - `CapUtf8_WithSurrogatePairStraddlingTheCap_DoesNotSplitThePair`: `"a" + new string('😀'...)` built as
     `"a" + string.Concat(Enumerable.Repeat("\U0001F600", 5000))`, `CapUtf8(s, 16384)` → last char is not a high
     surrogate, `char.IsLowSurrogate(text[^1])` true, byte count ≤ 16384. Red: pre-amendment returns 8192 chars ending
     in U+D83D.
   - `Tail_WhenTheCutLandsOnALowSurrogate_StartsOnTheNextChar`: `string.Concat(Enumerable.Repeat("\U0001F600", 9000)) + "z"`,
     `Tail(s, 4096)` → first char is not a low surrogate. Red: pre-amendment starts on U+DE00.
   - `ToCallToolResult_WithLongTextOverrideAndShortStdout_IsTruncatedWithNullStdoutTail`: `textOverride` of 20000
     `'a'`, stdout `"short"` → `truncated==true`, `stdoutTail` is `JsonValueKind.Null`, `stdout=="short"`. Red:
     pre-amendment `stdoutTail=="short"`.
   - `ToCallToolResult_ExtrasNamedLikeEnvelopeKeys_AreOverwritten`: extras `{ok:"forged", data:123, exitCode:99}`
     with outcome exit 0 → `ok==true`, `data` Null, `exitCode==0`; and the property set contains all ten envelope
     names. (Not red today — documents the Done rule.)
   - In `StaticCatalogTests.cs`: `Tools_AnnotationsOnTheWire_MatchTheHardenedTable`: via the existing static-catalog
     trick, for each `ProtocolTool` assert `Annotations.ReadOnlyHint`, `DestructiveHint`, `IdempotentHint`,
     `OpenWorldHint` equal the §5.1 table, where an unset bool in the table means the hint is `null` on the wire
     (per `audits\WP-0.3.md` table; RS-01b Q4 names the properties). (Not red today — asserts what clients see.)
7. Verification as §7; expected totals: full suite **1021**, filtered run **27**.
