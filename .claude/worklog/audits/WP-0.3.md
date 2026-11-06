# Audit WP-0.3 — Tool annotations and typed envelope [mech]

**Verdict: PASS** (no blocker/major; 2 minor, 5 notes)

## Findings
| id | sev | file:line | what | failure scenario | minimal fix |
|---|---|---|---|---|---|
| F1 | minor | src/RvtDevHarness.Mcp/HarnessToolResult.cs:34-40 | `CapUtf8` CAN split a surrogate pair (spec §5.2 rule 2 is false: a prefix ending on a lone high surrogate is counted as 3 bytes by `GetByteCount`, so it can be the max fitting prefix). | stdout = `"a"` + `"😀"`x5000 -> capped len 8192 ends in lone U+D83D; JSON `stdout` ends `😀�`, text block's last char is U+D83D. No exception (STJ replaces), byte cap still holds; agent sees a garbage char. | After the loop: `if (lo > 0 && char.IsHighSurrogate(s[lo - 1])) lo--;` + a test with `"a"+emoji` input. |
| F2 | minor | src/RvtDevHarness.Mcp/HarnessToolResult.cs:47 | `Tail` can start on a low surrogate (by reasoning: `"😀"`x9000+`"z"`, len 18001, start 13905 = low half). Same FFFD effect in `stdoutTail`. | as above, at the head of `stdoutTail`. | `if (start > 0 && char.IsLowSurrogate(s[start])) start++;` |
| F3 | note | src/RvtDevHarness.Mcp/CliToolRunner.cs:145 | When only the TEXT is truncated (big `textOverride` or big stderr), `stdoutTail` = whole short stdout (dup of `stdout`); the cut-off content has no tail. Matches spec §5.3 rule 2 literally. | stderr 30000 + stdout "short" -> truncated=true, stdoutTail="short", stderr 30000 chars uncapped in structured. | Spec decision (see SQ2). |
| F4 | note | src/RvtDevHarness.Mcp/CliToolRunner.cs:99-103 | Doc comment still says extras "never overwrite those three"; now ten keys win over extras. | Misleads a future editor. | Update comment to list the 10 reserved keys. |
| F5 | note | HarnessToolResult.cs:44 | `Tail(s, -1)` throws ArgumentOutOfRange (rule 3 covers null/short only; only call site passes 4096). | none today | `if (maxChars <= 0) return string.Empty;` |
| F6 | note | tests/.../CliToolRunnerTests.cs | No test for multibyte/surrogate cap, text-only truncation, or extras overwrite of new keys (Done bullet 3 claims tests verify it). | F1 went undetected. | Add those three cases. |
| F7 | note | HarnessToolResult.cs | New file is LF; repo files are CRLF (git warns). | cosmetic | none needed (autocrlf). |

## Conformance
- §5.1: all 11 attribute lines match the table character-for-character; `Destructive=false` on preview/build/reload_core/test; `Idempotent=true` only on preview_clear; no `UseStructuredContent`/`OutputSchemaType`. HarnessTools.cs diff = 11 one-line hunks, nothing else.
- §5.2: HarnessToolResult.cs identical to the spec block. §5.3: exitCode/stderr lines untouched and uncapped; stdoutTail from uncapped `outcome.Stdout`; extras still flattened first; no ResourceLinkBlock. Insert matches spec verbatim.
- Scoped `git diff --stat`: `5 files changed, 188 insertions(+), 13 deletions(-)`. HarnessToolArgs/PreviewToolShaping/StaticCatalog/BridgeCore/Mcp.csproj/Shim: empty diff. No PackageReference added. Nothing in src reads annotations (grep `ReadOnlyHint|Annotations` empty) — not used as gating.
- Tests are real: without the change `GetProperty("exitName"...)` throws KeyNotFound; attribute test reads SDK defaults -> fails at harness_status.ReadOnly.
- Out of scope (WP-0.5): SKILL.md, templates/README.md, BridgeOptions.cs, docs/agent-loop-design.md — not reviewed.

## Reproduced verification
1. Mcp build `--no-incremental`: `0 Warning(s)` / `0 Error(s)`
2. `Passed!  - Failed:     0, Passed:  1016, Skipped:     0, Total:  1016, Duration: 56 s - RvtDevHarness.Tests.Unit.dll (net8.0)`
3. `Passed!  - Failed:     0, Passed:    22, Skipped:     0, Total:    22, Duration: 515 ms`
4. Tests.Revit `Debug R24`: `0 Warning(s)` / `0 Error(s)`

## Probes (scratch console referencing Mcp project)
- CapUtf8 '€'x6000 -> 5461 chars/16383 B, no lone surrogate. '😀'x5000 -> 8192/16384 B, clean. 'a'+'😀'x5000 -> 8192/16384 B, LONE SURROGATE (F1). 'abc'+'😀'x5000 -> 8193/16383 B clean. max 0 -> ("",true); max -1 -> ("",true); "" and null -> ("",false).
- Tail('abc',10)='abc'; Tail(null,5)=''; Tail('abc',0)=''; Tail(-1) throws (F5).
- ExitNameFor: 0 Ok, 1 Failure, 4 ShimStale, 6 StaleImplLoad, 8 GateClosed, 9 CoreContractMismatch, 10/42/-1 Unknown.
- stdout 16384 B -> truncated=false, tail null; 16385 B -> truncated=true, stdout 16384 B, tail 4096. stdout 16384 + stderr "x" -> truncated=true via text (tail = 4096 of stdout).
- textOverride 20000 + stdout "short" -> truncated=true, text 16384 B, stdout "short", stdoutTail "short" (F3, literal spec).
- extras {ok:"forged", data:123, exitCode:99, previewed:true} -> ok=true, data=null, exitCode=0, previewed=true (overwrite per Done).
- Every outcome carried exactly the 10 keys in order exitCode,exitName,runId,ok,summary,data,truncated,stdoutTail,stdout,stderr.

## tools/list annotations (StaticCatalog -> ProtocolTool.Annotations; null = omitted on wire)
| tool | readOnly | destructive | idempotent | openWorld |
|---|---|---|---|---|
| harness_build | null | false | null | false |
| harness_config | true | false | null | false |
| harness_logs | true | false | null | false |
| harness_reload_core | null | false | null | false |
| harness_status | true | false | null | false |
| harness_test | null | false | null | false |
| revit_eval | null | true | null | false |
| revit_preview | null | false | null | false |
| revit_preview_clear | null | false | true | false |
| revit_query | true | false | null | false |
| revit_run | null | true | null | false |
Wire sample (preview_clear): `{"destructiveHint":false,"idempotentHint":true,"openWorldHint":false}`. Unset hints are omitted (MCP default false = intended). Title null, outputSchema null on all 11.

## Spec quality notes
- SQ1: §5.2 rule 2 ("never splits a surrogate pair... prefix ending on a char boundary") is wrong; the engineer copied a buggy block verbatim. Specs that dictate code must carry a test for the stated invariant.
- SQ2: §5.3 rule 2 makes `stdoutTail` useless when only text/stderr is truncated, and `truncated` does not say WHICH field was cut. Consider `stdoutTruncated`/`textTruncated`, or tail only when `stdoutTruncated`. Also, structuredContent has no overall cap (stderr, extras uncapped).
- SQ3: RS-01b confirms the §10 default: a returned CallToolResult goes out as-is, so `UseStructuredContent`/`OutputSchemaType` would only advertise a schema (for a static class with no properties, a wrong one). Keep unset until HarnessToolResult has real properties. RS-01b also settles the Annotations gap; a follow-up test should assert `ProtocolTool.Annotations` (what clients see), not just the attribute.
- SQ4: §9 Done "verifiable by the new CliToolRunnerTests" overclaims — no test covers the 10-key set or extras overwrite.

## Re-audit after Amendment A1

**Verdict: PASS** (F1-F6 closed; 2 new notes)

### A1 items vs diff
1. CapUtf8 high-surrogate guard present (HarnessToolResult.cs:42), exact text; doc comment carries the new rule 2. OK
2. Tail `start` + low-surrogate guard (:55-57). OK
3. `maxChars <= 0` returns empty (:52). OK
4. `stdoutTail = stdoutTruncated ? Tail(...) : null` (CliToolRunner.cs:146); `truncated` unchanged. OK
5. Doc comment replaced with the A1 sentence verbatim (CliToolRunner.cs:99-104). OK
6. 4 CliToolRunnerTests + `Tools_AnnotationsOnTheWire_MatchTheHardenedTable` present and as specified. Red by reasoning: test 1 fails pre-A1 (ends U+D83D, observed in first audit), test 2 (starts U+DE00), test 3 (stdoutTail "short", observed in first audit). Wire test reads `StaticCatalog.Tools()` -> `tool.Annotations?.ReadOnlyHint` etc. (ProtocolTool, not the attribute); dropping `ReadOnly = true` from harness_status makes ReadOnlyHint null != true -> fails (RS-01b Q4 mapping copies only set values; my first-audit probe shows unset hints are null).
7. Totals 1021 / 27 reproduced. Scope: only the 5 WP files plus BridgeOptions.cs (WP-0.5).

### Still-open / new
| id | sev | file:line | what | fix |
|---|---|---|---|---|
| N1 | note | StaticCatalogTests.cs (wire test) | No count assertion: an empty or short `catalog.Tools()` passes vacuously (the attribute test has `seen.Count == 11`, the wire test does not). | Assert `catalog.Tools().Count == 11` / every expected key seen. |
| N2 | note | HarnessToolResult.cs:56 | `Tail(s, 1)` on a string ending in a surrogate pair returns `""` (guard steps past the low half). Never exceeds maxChars, never lone; only caller passes 4096. | Acceptable; document. |
| F7 | note | HarnessToolResult.cs | Still LF. | none |

### Reproduced verification
- Mcp `--no-incremental`: `0 Warning(s)` / `0 Error(s)`
- `Passed!  - Failed:     0, Passed:  1021, Skipped:     0, Total:  1021, Duration: 56 s - RvtDevHarness.Tests.Unit.dll (net8.0)`
- `Passed!  - Failed:     0, Passed:    27, Skipped:     0, Total:    27, Duration: 492 ms - RvtDevHarness.Tests.Unit.dll (net8.0)`
- Tests.Revit `Debug R24`: `0 Error(s)`

### Probes (rebuilt dll)
- CapUtf8 "a"+😀x5000 -> 8191 chars / 16381 B, no lone surrogate (was 8192 ending U+D83D). 😀x5000 -> 8192/16384; "abc"+😀x5000 -> 8193/16383; single 😀, max 3 -> "" (lo drops to 0, truncated=true); "x"+😀, max 3 -> "x".
- Tail 😀x9000+"z", 4096 -> 4095 chars, no lone. Tail("ab"+😀,1) -> ""; ("ab"+😀,2) -> "😀"; (😀,1) -> ""; ('abc',0) and ('abc',-1) -> ""; (null,5) -> "".
- ToCallToolResult: textOverride 20000 + stdout "short" -> truncated=true, stdoutTail=Null; stderr 30000 + stdout "short" -> truncated=true, stdoutTail=Null; stdout "a"+😀x5000 and 😀x9000+"z" -> stdout, stdoutTail and text all free of lone surrogates; stdout 16385 -> tail String.
