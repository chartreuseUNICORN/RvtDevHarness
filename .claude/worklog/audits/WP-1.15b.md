# Audit WP-1.15b: CoreHost core-only count (summary text, consumer pins, pinned-core message wording) [sec]

VERDICT: PASS (0 blocker, 0 major, 1 minor, 6 note)

- **Auditor:** independent, fresh context, 2026-11-16. Nothing was fixed. The orchestrator saved this text, which the auditor returned.
- **Scratch copy:** `...\scratchpad\audit-1.15b\base`, built from `git archive HEAD` plus the three WP files only. Each WP file was verified byte-identical to the working tree with `cmp`.
- **Runner:** `mut.ps1`, which restores the copy in a `finally`.

## Scope

| File | Change |
|---|---|
| `CoreHost.cs` | the `AlcLeaks` summary, :94-97 |
| `CoreHostLogic.cs` | the message tail at :338-339 and its doc comment |
| `CoreHostLogicTests.cs` | +38 |

Nothing changed in the Shim csproj, Protocol, Core, Cli, Mcp, scripts or docs, and `ContractVersion` is unchanged.

## Spec conformance

- **N1:** the summary now says it counts CORE load contexts. A test pins that text.
- **N2:** all four consumer pins are present, and each matches exactly once: CoreHost.cs lines 653, 544, 562 and 577.
- **N4:** the message tail matches the prescribed rewording word for word. Two negative assertions check that "startup core" and "no reference to release" are gone.
- **Kept invariants:**
  - counts of 0 or less give null;
  - invariant culture;
  - ASCII only;
  - the `CountsCoreContextsOnly` family and the order test are still green.

## Message claims vs `agent-loop-design.md` §7.3

All of them hold. "E3-X1 found no harness-side holder" is literally true, but E3-X1 was an experiment that ruled out one candidate (see N1). "Retained memory" is stated more firmly than the doc's "probably" (see N2), and that wording is pre-existing and prescribed.

## Findings

| id | sev | where | what | scenario | fix |
|---|---|---|---|---|---|
| F1 | minor | `CoreHost.cs:100` getter, `ShimApp.cs:585` | The fifth consumer of the count, `status`/`ping.coreAlcLeaks`, has no pin. The mutants Mgetter-zero and Mshimapp-status-zero survive the full suite. | `status` reads 0 while the `reload-core` summary is correct, so the H1.5 human row would pass a real pin. It is diagnostic only. | Pin `get \{ lock \(_gate\) \{ return _alcLeaks; \} \}` == 1 in CoreHost.cs, and `CoreAlcLeaks = _coreHost\?\.AlcLeaks \?\? 0,` == 1 in ShimApp.cs. |
| N1 | note | `CoreHostLogic.cs:339` | "E3-X1 found no harness-side holder" sounds stronger than an experiment that excluded one candidate. | An operator reads it as "the harness is cleared". | Optional: "E3-X1 ruled out the core's app-event subscription (E3-X3 pending)". |
| N2 | note | `:335` | "retained memory, not stale code" is firm, while the doc says "probably". | n/a | None; this wording is prescribed. |
| N3 | note | `RepoSource.Count` pins | Pins also match inside comments; the mutant Mcomment-shadow survives. | A deliberate edit defeats the pin. | Test infrastructure: strip comments before counting. |
| N4 | note | `CoreHost.cs:655-658` | If the catch returns -1, the count shows as -1; the mutant survives. | A cosmetic negative count. | None. |
| N5 | note | `:333` | Dropping the culture argument is an equivalent mutant for a positive int. | none | None. |
| N6 | note (WP-1.16) | `CoreHost.cs:532-534`, `agent-loop-design.md:214`, `:241` | The comment and the docs still read against the new message. | Reader confusion. | Fix in the docs sweep. |

## Reproduced verification

- **Builds:** 8 builds, each with 0 warnings and 0 errors:
  - Shim R24 and R25
  - Core R24 and R25
  - Mcp
  - Cli
  - Tests.Revit R24 and R25
- **Live unit suite:** 3 failures, 2633 passed, 1 skipped. All 3 failures are WP-1.11b's in-flight `PySandbox_*` tests, not this WP.
- **Scratch copy** (HEAD plus the WP files):
  - full suite: 2570/2570, 1 skipped;
  - filtered: 60/60.

## Mutants

13 were killed:
- M11
- M13
- M13b
- M14
- M14b
- M14c
- Mneg1
- Mneg2
- Mmsg-old-text
- Mmsg-drop-pending
- Mmsg-nonascii
- Mmsg-stale-code
- Mdoc-summary-reverted

| Survived | Finding |
|---|---|
| Mgetter-zero | F1 |
| Mshimapp-status-zero | F1 |
| Mcatch-minus1 | N4 |
| Mcomment-shadow | N3 |
| Mculture-dropped | N5, equivalent |

## Rail probes

- The log probe in the closeout script, `Invoke-H1Closeout.ps1:683` with `'CoreHost:.*still alive'`, still matches the new text.
- No script greps for the phrases that were removed.
- No gate, guard, token, preflight, loader or Protocol path changed.
- On net48 the message stays null.

## Human row (H1.5, R25)

1. Run `reload-core` twice after a document event.
2. Check that the log tail shows the new text.
3. Check that `status` `coreAlcLeaks` equals the summary's `alcLeaks`.

## Orchestrator decisions (2026-11-16)

- WP-1.15b is ACCEPTED and committed.
- F1 (two test-only pins) is carried into **WP-1.15c**, a single test file that gets its own short audit.
- N1: the wording is reworded in WP-1.15c to "E3-X1 ruled out the core's app-event subscription (E3-X3 pending)", so the message does not overclaim. The pins are updated with it.
- N3 (comment-blind source pins) is recorded as a test-infrastructure residual for WP-1.16.
- N6 goes to WP-1.16.
- N2, N4 and N5: no change.
