# Audit WP-1.15c: status-consumer pins and the reworded E3-X1 clause [sec]

VERDICT: PASS (0 blocker, 0 major, 0 minor, 3 note)

- **Auditor:** independent, fresh context, 2026-11-16. Nothing was fixed. The orchestrator saved this record from the text the auditor returned.
- **Scratch copy:** `...\scratchpad\audit-1.15c\base`, built from `git archive HEAD` plus the two WP files. Both WP files were confirmed byte-identical to the working tree with `cmp`.

## Scope

| File | Change |
|---|---|
| `CoreHostLogic.cs` | +3/-3: the literal at :339 and the doc comment at :323-324 |
| `CoreHostLogicTests.cs` | +14/-1 |

Nothing changed in the Shim csproj, Protocol, Core, scripts or docs, and `ContractVersion` is unchanged.

## Conformance

- **F1:** `CoreHost_StatusConsumer_ReadsTheStoredCount` pins the getter at `CoreHost.cs:100` and `CoreAlcLeaks = _coreHost?.AlcLeaks ?? 0,` at `ShimApp.cs:585`. Each pattern matches exactly once.
- **N1:** the tail now reads exactly "E3-X1 ruled out the core's app-event subscription (E3-X3 pending)." It is pinned positively, and a negative pin keeps the old phrase out. The new wording is true against design §7.3 :245-252 and claims less than the doc does.
- **Invariants:** a count of 0 or less still gives null, the culture is invariant, the text is ASCII-only (the apostrophe is U+0027), and the earlier negative pins are kept.

## Findings

| id | sev | where | what | scenario | fix |
|---|---|---|---|---|---|
| N1 | note | `CoreHost.cs:544` | Mreset-after-store survives the full suite: an extra `_alcLeaks = 0;` after the store. Line-count pins don't follow data flow, which is the same class as 1.15b N3. | `status` reads 0 while `reload-core` reports 1. This is diagnostic only. H1.5 row 3 catches it live. | WP-1.16 test infrastructure: pin `_alcLeaks\s*=` == 1. |
| N2 | note | `CoreHostLogic.cs:324` | The doc comment line is about 150 characters. | none | Wrap it (cosmetic). |
| N3 | note | `CoreHostLogic.cs` (pre-existing) | 12 lines elsewhere contain non-ASCII characters (an em dash at :316, among others). None are in `CorePinnedMessage`. | none | Out of scope. |

## Reproduced verification

- **Shim R24/R25:** exit 0, 0 warnings, 0 errors.
- **Live tree:** `run-unit-tests.ps1` gives `Passed! - Failed: 0, Passed: 2654, Skipped: 1, Total: 2655`.
- **Scratch copy:** full suite 2587/2588 passed (1 skip); filtered run 61/61.
- **Old phrase:** no hits in `scripts\` or `docs\`.

## Mutants

9 of 10 were killed:
- Mgetter-zero
- Mshimapp-status-zero
- Mn1-old-phrase
- Mcoalesce-1
- Mgetter-cached-field
- Mgetter-negate
- Mn1-curly-apostrophe
- Mn1-both-phrases
- Mn1-drop-pending

Mreset-after-store survived (see N1).

## Rail probes

- The closeout probe `'CoreHost:.*still alive'` still matches.
- The verification-guide probe at `h1-verification-guide.md:1262` (`app-event subscription failed`) is not triggered.
- No rail, Protocol or net48 path changed.

## Orchestrator decisions (2026-11-16)

- WP-1.15c is ACCEPTED and committed.
- N1 goes to the WP-1.16 test-infrastructure residual, together with 1.15b N3.
- N2 is folded into WP-1.16.
- N3 is out of scope.
