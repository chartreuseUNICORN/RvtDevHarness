VERDICT: PASS (0 blocker, 0 major, 2 minor, 6 note)

# Audit WP-1.11a - PySandbox decision hardening: case-insensitive Merge, Stack cap, txNames cap, finalize/answer seam [sec]

Auditor: independent, fresh context, 2026-11-16. I fixed nothing. Every claim below comes from a command I ran or a file:line I read. Mutants were applied in place and restored from a scratch copy. After each restore I checked the md5: `PySandbox.cs` 11bb24b639fb809b77b9f58007e6ac9d and `PySandboxDecision.cs` e68f568c74a0c4966919f606fbc5f90c, both identical to the pre-audit hashes. I then rebuilt the unit project clean (0 W / 0 E), so no mutant binary was left behind.

## Scope and provenance
- The change is uncommitted on `feat/kernel-hardening-1.5` (HEAD `0a674c8`). `git diff HEAD --stat` shows:
  - The WP's 3 files: PySandbox.cs (103 +/-), PySandboxDecision.cs (+254), PySandboxDecisionTests.cs (+398).
  - `.claude/worklog/execution-strategy.md`: orchestrator.
  - PythonHostRegistry.cs and PythonHostRegistryTests.cs: sibling WP-1.13.
  - No csproj changed. The WP added no untracked file.
  - The diff touches only the Files table.
- `PySandboxDecision.cs` has 0 `Autodesk.Revit` hits. The diff adds no `TaskDialog`, `MessageBox`, `InternalsVisibleTo` or `ValueTuple`, and no PackageReference.

## Behavioural equivalence (PySandbox.cs, HEAD vs working tree)
- **FinalizeGroups.** Old flow: `keep = verdict == Keep`, then a scan that, on the first group not Started, logged "no longer Started", set `keepFailed`, set `keep = false` and broke. New flow (PySandbox.cs:506-512 + `GroupStillStarted` :555-566): `PlanFinalize` gives the same index and the same stop, and keep is false.
  - Log order is the same: the status-read error from inside the predicate, then "no longer Started".
  - Rollback calls no predicate, as before.
  - The one new behaviour is fail-closed: an exception escaping the lambda (e.g. an index mismatch, impossible since `groups` and `groupTitles` are appended together at :309-310) is now caught and treated as a withdrawal.
  - The assimilate/rollback loop :514-549 is unchanged.
- **kept** (:402): `IsKept(verdict, KeepFailed != null, Unconfirmed != null)` is the same expression.
- **Answer** (:421-462): `SelectAnswer` reproduces the old if-ladder exactly: Unconfirmed > KeepFailed > RailTamper > hostFailed(threw / not-object) > success.
  - `hostEx` is set only together with `hostFailed = true` (:326-327), so the old `hostFailed && hostEx == null` is HostNotObject both before and after.
  - The case bodies are byte-identical to the old blocks, except the F7 `Stack` sanitising.
  - Merge is still reached only when `hostFailed` is false, so `hostObj` is non-null.
- **txNames.** Old: null/empty skipped plus an O(n) `List.Contains` dedupe. New: `PyTxNameSet` does the same ordinal dedupe in O(1), plus the 1000 cap. The outputs are identical below the cap.
- **Merge.** Old Merge did a case-exact overwrite and a case-exact `Remove("deltaTruncated")`. New Merge does an OrdinalIgnoreCase removal of 7 kernel keys before writing. The only intended differences are case variants dropped (F2) and the `txNamesTruncated` key (F8). Every other key and the serialisation are unchanged.

## Findings
| id | severity | file:line | what is wrong | concrete failure scenario | minimal fix (described diff) |
|---|---|---|---|---|---|
| F1 | minor (spec gap) | PySandbox.cs:507; PySandboxDecisionTests.cs `PySandbox_FinalizeWiring_IsPinned` | The pins cover the `PlanFinalize(...)` call text but not its RESULT being used. Mutant M-C `var keep = true;` and mutant M-D `var keep = !plan.Keep \|\| plan.Keep;` both pass all 110 PySandboxDecisionTests. Both are M-A in a different token: a keep with a closed gate, or after a tamper. | A refactor of `FinalizeGroups` assimilates every group whatever the verdict. Python changes are kept while the gate is closed, with zero red tests. The rail "kept only when the gate was open at start and end" breaks silently. The shipped code is correct today. | Add pins: `var keep = plan\.Keep;` == 1, and `\bkeep = ` (an assignment to `keep`) == 1, so no other write to `keep` exists in the file. Optionally `if \(!keep\)` == 1. Test file only. |
| F2 | minor (spec gap) | PySandbox.cs:423-424, :457-458 | The switch's case bodies are unpinned. Mutant M-E `case PyAnswer.Unconfirmed: break;` passes all 110 tests: an unconfirmed rollback then falls through to the success answer. This is the outcome M-B was defined to catch ("hides an unconfirmed rollback"), reached by a different edit. Under a `switch`, the literal M-B reorder is a no-op, which deviation (3) correctly notes. | A refactor returns `ok:true` with `kept:false` after Revit did NOT confirm the rollback. The caller is never told to inspect the model. | Pin the case-to-return pairing. Regex `case PyAnswer\.Unconfirmed:\s*return Error\(ErrorCodes\.Exception, UnconfirmedMessage` == 1 (multiline). Add the same for KeepFailed and RailTamper, plus `case PyAnswer\.Success:\s*break;` == 1 and `break;` inside the switch == 1. Test file only. |
| N1 | note | PySandbox.cs:438 | Deviation (1), `case PyAnswer.HostThrew when hostEx != null:`. ACCEPT. `SelectAnswer` returns HostThrew only when `hostThrew == (hostEx != null)` is true, so the guard is always true. Its only effects are null-flow for the compiler and, if the logic ever drifted, a fail-closed `default` error instead of a null dereference. Behaviour is unchanged. | n/a | none |
| N2 | note | PySandboxDecision.cs:196 `MaxTxNames`; PyTxNameSet.Add | The name COUNT is capped (1000) but each name's LENGTH is not. A host that commits transactions with very long names puts up to 1000 of them into `Data`. Bounded by count only, as the spec prescribed (threat-model row "Host-named transactions"). | A host names 1000 transactions at ~1 MB each, and the `/core/py` answer is ~1 GB. That is a self-inflicted DoS on the caller's own response, not a rail bypass. | Carry forward: truncate each name (e.g. 256 chars, surrogate-safe, the `SanitizeQuoted` pattern) in `PyTxNameSet.Add`, before the dedupe. |
| N3 | note | PySandboxDecision.cs `SanitizeStack` | `SanitizeStack` maps C0 (except TAB/LF/CR), U+007F-U+009F and U+2028/9 exactly as specified. Bidi controls (U+200E/F, U+202A-E, U+2066-9) pass through. This is the same residual class as WP-1.9b F5. | A thrown host's `ToString()` with U+202E can visually reorder a path in a terminal that renders `stack`. Evidence quality only. | Carry forward with 1.9b F5: one shared control/bidi mapper for `Sanitize`, `SanitizeQuoted` and `SanitizeStack`. |
| N4 | note | PySandboxDecision.cs `PyFinalizePlan` | `default(PyFinalizePlan)` is `Keep=false, KeepFailedIndex=0`. The doc says "a default instance rolls back", which is true. But index 0 reads as "group 0 failed", not "-1 none". No caller uses a default instance. | A future caller that returns `default` would log a false "group 0 no longer Started". | Optional: a doc line, or store `index+1` internally. |
| N5 | note | PySandboxDecision.cs `KernelKeys`; JsonCodec.cs:277-296, :401 | Forgery probe ruled out for `kept` and its siblings, in every case form and every `\u` spelling. `JsonCodec.ReadObject` builds an ordinal `Dictionary` with last-wins (`result[key] = value`). Keys go through `ReadString`, which decodes `\u` escapes. So `"k\u0065pt"`, `"\u004Bept"` and duplicate `kept` keys all reach `Merge` as plain strings and are removed under OrdinalIgnoreCase. Not removed: compatibility forms that OrdinalIgnoreCase does not fold (U+212A KELVIN SIGN + `ept`, fullwidth forms). They survive as separate keys next to the kernel's `"kept":false`. No in-repo consumer reads `kept` (grep: only the PySandbox log line), and System.Text.Json's case-insensitive match is also OrdinalIgnoreCase, so these do not alias `kept`. | Only a consumer that NFKC-normalises keys would be confused. | Optional: document that consumers must match `kept` ordinally. |
| N6 | note | PySandbox.cs:25, :65 | Stale "Inert until WP-1.5c" and "WP-1.5c checks the op" doc text, outside the quoted regions. The engineer flagged it. | n/a | Docs sweep (WP-1.11b touches this file). |

## Status of the 1.5b findings this WP closes
| finding | status | evidence |
|---|---|---|
| F2 (Merge case variants) | CLOSED | Mutant M-G (comparer to Ordinal) turns 12 case-variant cases and the audit probe red. Probe N5. |
| F3 (finalize/answer wiring untested) | CLOSED for the named mutants M-A and M-B; PARTLY for the seam | M-A red (pin), M-B logic red (3 tests). Equivalent call-site mutants M-C, M-D and M-E survive (F1, F2). |
| F7 (Stack unbounded/unsanitised) | CLOSED | Exactly one `Stack =` site (PySandbox.cs:447), wrapped. M-F (unwrap) red via the pin. M-I (no mapping) red. |
| F8 (txNames O(n^2), uncapped) | CLOSED (count); length residual N2 | `txNames.Contains` == 0. A 20k-name loop finishes under 2 s. Cap 1000 plus `txNamesTruncated`. |

## Reproduced verification
- `pwsh -File scripts\run-unit-tests.ps1`: `Passed!  - Failed:     0, Passed:  2511, Skipped:     1, Total:  2512`. The total includes the concurrent sibling WP-1.13 tests, so it is not a clean 1.11a delta.
- `dotnet test ... --filter FullyQualifiedName~PySandboxDecisionTests` (unmutated): `Total: 110`, `Failed: 0`.
- Shim `Debug R24`: `0 Warning(s)`, `0 Error(s)`. Shim `Debug R25`: `0 Warning(s)`, `0 Error(s)`. Tests.Revit `Debug R24` (links PySandboxDecision.cs, net48): `0 Warning(s)`, `0 Error(s)`.
- Not re-run by me: the Core R24/R25, Mcp and Cli builds. Those projects do not compile any changed file.

## Mutants (in place, restored, md5-verified)
| id | mutation | result |
|---|---|---|
| M-A | `FinalizeGroups(groups, groupTitles, verdict)` -> `PyVerdict.Keep` | KILLED (`PySandbox_FinalizeWiring_IsPinned`) |
| M-B (logic) | `if (railsTampered) return RailTamper;` inserted above `if (unconfirmed)` in `SelectAnswer` | KILLED (FullTruthTable, Unconfirmed_BeatsRailTamper, KeepFailed_BeatsRailTamper) |
| M-B (call site) | the literal block reorder has no form under `switch` (case order is irrelevant). Reverting to the if-ladder removes the pinned `SelectAnswer(` text. | KILLED by construction (pin) |
| M-C | `var keep = plan.Keep;` -> `var keep = true;` | **SURVIVED** (F1) |
| M-D | `var keep = plan.Keep;` -> `var keep = !plan.Keep \|\| plan.Keep;` | **SURVIVED** (F1) |
| M-E | `case PyAnswer.Unconfirmed: return ...` -> `case PyAnswer.Unconfirmed: break;` | **SURVIVED** (F2) |
| M-F | `Stack = PySandboxDecision.SanitizeStack(SafeToString(hostEx))` -> `SafeToString(hostEx)` | KILLED (pin) |
| M-G | `KernelKeys` comparer OrdinalIgnoreCase -> Ordinal | KILLED (12 TestCases + audit probe) |
| M-H | `PlanFinalize`: `started = true` (predicate ignored) | KILLED (4 tests) |
| M-I | `SanitizeStack`: `if (false && control)` | KILLED (`SanitizeStack_KeepsTabLfCr_MapsOtherControls`) |

## Rail probes
- Gate rail ("kept only when the gate was open at start and end..."):
  - The verdict still comes only from `Decide` (:351), and `verdict` starts as Rollback (:261).
  - `PlanFinalize` can only lower Keep to rollback. Rollback and default inputs never call the predicate, and a null or throwing predicate fails closed (tests plus M-H).
  - No new rail read or write, `Commit()` == 0, `Assimilate()` == 1 (pins).
- `kept` forgery: no host key in any case or `\u` form survives as a kernel key (N5). `kept` is written only from `IsKept`.
- Bounds:
  - `Stack` is capped at 8192 + "..." on its single path, surrogate-safe.
  - `txNames` is capped at 1000 in the handler (`PyTxNameSet`) and again in `Merge` (a fresh set), with `txNamesTruncated` OR-ed from both.
  - Id lists keep the 10000 cap.
- Zero-dependency / no dialogs: no csproj diff, and no new `TaskDialog`/`MessageBox`.
- Deviation (2), the extra `Merge_AuditProbe_KeptAndKeptVariantTogether_NeverForgesKept` test: ACCEPT. It is the 1.5b audit probe verbatim.

## Spec quality notes
- Spec section 6 prescribes pins on call TEXT only. "Kills M-A and M-B at the call site" holds for the two literal mutants, but not for one-token equivalents (F1, F2). Future seam pins should also pin that the result is consumed and that each case maps to its body.
- M-B is defined as a block reorder, which stops existing once 5.2.4 turns the blocks into a `switch`. The spec should have restated M-B as "an unconfirmed rollback answered as anything else" and pinned that.
- `Merge_CaseVariantsOfEveryKernelKey_AreRemoved` says "exactly one key equal to the kernel spelling". That cannot hold for `deltaTruncated`/`txNamesTruncated` when nothing is truncated (the key is absent). The engineer added an `alwaysWritten` column (0 for those keys), which is the right reading.
- 7.1 "Total = baseline + new tests" cannot be checked while sibling WPs add tests to the same tree concurrently.
- Threat-model row "txNames" capped count but not length (N2).

## Carry-forwards
1. F1 and F2 pins: test-only, cheap. Close them in 1.11b, which edits PySandbox.cs next, or as a 1.11a follow-up before merge.
2. N2: per-name length cap in `PyTxNameSet`.
3. N3, with 1.9b F5: one shared bidi/C1 mapper.
4. N6: stale WP-1.5c doc text in PySandbox.cs.

## A1 re-audit (2026-11-16)

A1 RE-AUDIT VERDICT: PASS (0 blocker, 0 major, 1 minor, 1 note). F2 is closed. F1 is closed for M-C and M-D, but a minor residual remains (R1): an assignment to `keep` that does not match `\bkeep = ` still survives.

Scope: A1 adds one test, `PySandbox_KeepResultAndAnswerCases_AreBoundToTheirBodies` (PySandboxDecisionTests.cs:771-794). `PySandbox.cs` md5 is unchanged: 11bb24b639fb809b77b9f58007e6ac9d before the audit, after each mutant restore, and after the full run.

### Mutants (in place in `PySandbox.cs`, restored from a scratch copy, md5 checked after each; `--no-build`, PySandboxDecisionTests filter, unmutated baseline 111/111 passing)
| id | mutation | result |
|---|---|---|
| M-C | `var keep = plan.Keep;` -> `var keep = true;` | KILLED (new test) |
| M-D | `var keep = plan.Keep;` -> `var keep = !plan.Keep \|\| plan.Keep;` | KILLED (new test) |
| M-E | `case PyAnswer.Unconfirmed: break;` | KILLED (new test) |
| M-K | `if (!keep)` -> `if (keep)` | KILLED (new test) |
| M-L | swap the Unconfirmed and HostNotObject case labels (bodies swapped) | KILLED (new test) |
| M-J | `var keep = plan.Keep; keep \|= true;` | **SURVIVED** (R1) |
| M-O | `var keep = plan.Keep; keep=true;` (no spaces) | **SURVIVED** (R1) |
| M-N | `var keep = plan.Keep; if (verdict != PyVerdict.Rollback) { keep \|= plan.KeepFailedIndex < 0; }` | **SURVIVED** (R1) |
| M-M | `default: return Error(... "unexpected answer state" ...)` -> `default: break;` | **SURVIVED** (R2) |

### Findings
| id | severity | file:line | what is wrong | concrete failure scenario | minimal fix (described diff) |
|---|---|---|---|---|---|
| R1 | minor | PySandboxDecisionTests.cs:777 | `\bkeep = ` matches only a plain assignment with exactly one space on each side. A compound assignment (`keep \|= true`), or a plain one without spaces (`keep=true`), does not match and is not counted. All three mutants M-J, M-O and M-N pass, and each one assimilates every group with the gate closed. This is the same class as F1. | A one-line edit after `var keep = plan.Keep;` keeps Python changes while the gate is closed, and every test stays green. | Replace the `\bkeep = ` pin with `\bkeep\s*(?:[\|&^]?=(?!=)\|\)\|;\|\?\|&&\|\\\|\\\|)` == 2 (the declaration at :507 and `(!keep)` at :519). I checked by hand that no comment or string in the file matches it (the matches would be "can keep.", "keep is", "keep was", "KEEP FAILED"). Or, more simply, add `\bkeep\s*[\|&^]=` == 0 and `\bkeep\s*=(?!=)` == 1. Test file only. |
| R2 | note | PySandbox.cs:460-461 | The `default:` body is outside the pinned slice. M-M (`default: break;`) passes. It can be reached only if `SelectAnswer` returns a value outside the six enum members, which it cannot (the truth table covers all 32 inputs). So this weakens defence in depth only; it is not a live path. | A future `PyAnswer` member that `SelectAnswer` returns without a case would answer success instead of an error. | Add a pin `default:\s*return Error\(ErrorCodes\.Exception, "python sandbox: unexpected answer state"` == 1. Optionally, end the `break;` slice after `default:`'s statement rather than at the label. |

### Reproduced verification
- `pwsh -File scripts\run-unit-tests.ps1`: `Passed!  - Failed:     0, Passed:  2521, Skipped:     1, Total:  2522`. This matches the engineer's 2522. The total includes the concurrent WP-1.13/1.14 tests.
- PySandboxDecisionTests: 111 (110 plus the A1 test), 0 failed.
- No source file changed in A1, so the shim and Tests.Revit build results from the first audit still stand.

### Carry-forward
- R1 and R2 pins (test-only). Close them before merge, or in WP-1.11b, which edits PySandbox.cs next.

## A2 confirmation (2026-11-16)

A2 VERDICT: PASS (0 blocker, 0 major, 0 minor, 1 note). R1 and R2 are closed for every non-adversarial form I tried. The literal-blanking deviation is accepted with one residual (N-A2), which is reachable only by a deliberately obfuscated line.

Scope: A2 extends `PySandbox_KeepResultAndAnswerCases_AreBoundToTheirBodies` (PySandboxDecisionTests.cs:775-794). `PySandbox.cs` md5 is unchanged: 11bb24b639fb809b77b9f58007e6ac9d before the audit, after each restore and at the end. Baseline for the PySandboxDecisionTests filter (`--no-build`): 111/111 passing, before and after the mutants.

### Mutants (in place in `PySandbox.cs`, each appended after `var keep = plan.Keep;`, restored and md5-checked after each)
| id | mutation | result |
|---|---|---|
| M-J | `keep \|= true;` | KILLED (`[\|&^]=` pin: expected 0, was 1) |
| M-N | `if (verdict != PyVerdict.Rollback) { keep \|= plan.KeepFailedIndex < 0; }` | KILLED (same pin) |
| M-P | `keep = keep \|\| true; // keep` | KILLED (`\bkeep\s*=(?!=)`: expected 1, was 2) |
| M-Q | `bool.TryParse(bool.TrueString, out keep);` | KILLED (stripped `\bkeep\b`: expected 2, was 3) |
| M-R | `var q = '"'; bool.TryParse(bool.TrueString, out keep); SafeInfo("x" + q);` | **SURVIVED** (N-A2) |
| M-S | `SafeInfo($"{bool.TryParse(bool.TrueString, out keep)}");` | **SURVIVED** (N-A2). Compiling it is UNVERIFIED (only the source pin was run). |

### Judgement on the blanking regex (`"(?:[^"\\\r\n]|\\.)*"` -> `""`, then `//[^\r\n]*` -> empty)
- Sound for the file as it stands. The 7 prose and string hits are all in `///` doc lines, `//` comments or ordinary one-line string literals, and the regex removes exactly those. The two remaining code hits are :507 and :519.
- Strings are blanked before comments, so `//` inside a string is never treated as a comment. A lone `"` inside a `//` comment cannot start a match that runs to the next line, because the class excludes CR and LF.
- A `/* keep */` block comment is not stripped. That raises the count, so it fails closed (a false red, never a hidden use).
- A verbatim `@"a""b"` splits into two ordinary matches, which is harmless. A multi-line verbatim string, or an odd number of quotes on one line, can pair up wrongly within a single line only.
- Two forms can hide a code use of `keep` from the stripped count:
  - (a) A `'"'` char literal before the use plus any later `"` on the same line (M-R): the "string" match runs over the code between them.
  - (b) An interpolated-string hole (M-S): `$"{...}"` is blanked as a whole.
  - In both, the hidden use must also avoid the raw-text pins, which leaves `out keep`, `ref keep` or a tuple deconstruction `(keep, x) = ...`.

### Finding
| id | severity | file:line | what is wrong | concrete failure scenario | minimal fix (described diff) |
|---|---|---|---|---|---|
| N-A2 | note | PySandboxDecisionTests.cs:783-785 | The stripped `\bkeep\b` count can be hidden by a `'"'` char literal followed by a later string on the same line, or by an interpolation hole. The hidden write must also be `out`/`ref`/deconstruction, because the raw pins catch `=` and `op=` anywhere, strings included. | A deliberately obfuscated line (M-R or M-S) makes `keep` true with the gate closed, and the tests stay green. Accidental refactors do not produce this shape. Source pins are a refactor guard, not a control against a hostile author of shim source. | Optional. Add raw-text pins `\b(?:out\|ref\|in)\s+keep\b` == 0 and `\(\s*keep\s*,` == 0 (no prose in the file matches either today), and blank char literals before strings: `'(?:[^'\\\r\n]\|\\.)'` -> `''`. |

### Carry-forward
- N-A2 (optional hardening of the pin).
