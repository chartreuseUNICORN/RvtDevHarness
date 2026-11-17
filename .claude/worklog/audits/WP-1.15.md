# Audit WP-1.15: CoreHost leak count and error cover core contexts only [sec]

VERDICT: PASS (0 blocker, 0 major, 1 minor, 7 note)

Auditor: independent, fresh context, 2026-11-16. Nothing was fixed. The orchestrator saved this text, which the
auditor returned; the auditor had no file-write tool.

## How the mutants were run

- Scratch copy: `...\scratchpad\audit-1.15\base`, built from `git archive HEAD` plus the working files.
- Runner: `...\scratchpad\audit-scripts\mut.ps1`. It applies one edit, builds, tests, and restores the copy in a `finally`.

## Scope

The WP diff covers six files only:

| File | Change |
|---|---|
| `CoreHost.cs` | 16 lines changed |
| `CoreHostLogic.cs` | +21 |
| `ImplLoader.cs` | 7 lines changed |
| `LoaderAlc.cs` | 47 lines changed |
| `CoreHostLogicTests.cs` | +102 |
| `LoaderAlcTests.cs` | +258 |

These areas have no diff: Protocol, the Shim csproj, Core, Cli, Mcp, `docs`, `.claude/skills` and `scripts`.
`ContractVersion` is still 3 at `Messages.cs:17`, pinned by a test.

Changes from sibling WPs (1.10a and 1.11b) were not audited.

## Spec conformance

Every item in sections 5.1–5.4 was confirmed in the code.

**`LoaderAlc.cs`**

- `UnloadedCoreContexts` shares `RegistryGate`.
- `_isCore` is set before the ctor's `try`, so a core that fails mid-load is still registered as core.
- The path ctor requires `isCore`, and the bytes ctor never sets it.
- Contexts are tagged in one place only (line 289).
- Pruning and counting are correct, and the whole file sits inside `#if NET`.

**`ImplLoader.cs:154-159`** matches the spec exactly.

**`CorePinnedMessage`** produces the exact text, returns null for a count of 0 or less, uses invariant culture, and is ASCII-only.

**`CoreHost`**

- The helper is renamed and reads the core-only counter.
- The count runs after `DisposeQuietly(oldImpl)`.
- The pinned message goes to `SafeError`.

## Escape analysis

No path under-reports a real pinned core.

- Reload and both autoload paths go through `LoadCore`, which sets `isCore:true`.
- A core rejected for wrong type, failed instantiation, contract mismatch or a throwing Start is disposed into the core list.
- A load that throws inside the ctor is registered as core.
- Impl contexts (Load / LoadFromBytes) go to the other list.
- The total still equals the old single-list count, so the per-run impl `alcLeaks` is unchanged.

## net48

`LoaderAlc.cs` compiles to nothing on net48, CoreHost's `#else` returns 0, and R24 behaviour is identical.

## alcLeaks consumers

All of these pass the value through, and none uses it as a permission input:

- `ShimApp.cs:585`
- `StatusCommand.cs:242` and `:303`
- the `reload-core` summary
- `RunResultResponse.AlcLeaks`
- Core `RunHandler` and `PreviewHandler`

In `Invoke-H1Closeout.ps1`, Invoke-E3 only records the value and has no threshold, and its log probe still matches
the new text.

## "Retained memory, not stale code"

The claim holds for request routing:

- `HandleRequest` and `LoadCore` are serialized under `_gate`, using `_reloading` and `_inFlight`.
- An abandoned work item keeps the dispatcher slot and is skipped when it fires.
- Relay sinks are revoked before unload.

Residual: a core's own threads or timers would keep running, and by design there are none.

## Findings

| id | severity | file:line | what | failure scenario | minimal fix |
|---|---|---|---|---|---|
| N1 | minor | `CoreHost.cs:94` | The `AlcLeaks` summary still says it counts all load contexts. | A maintainer "fixes" the helper back to the total counter. | Make the summary say "CORE load contexts". |
| N2 | note | `CoreHost.cs:541`, `:559`, `:645-650` | M11 (helper `* 0`), M13 (`_alcLeaks = 0`) and M14 (summary `alcLeaks` = 0) survive. | The reported count is zeroed and the tests stay green. | Pin `_alcLeaks = alcLeaks;`, `["alcLeaks"] = (long)alcLeaks`, `AlcLeaks = alcLeaks,` and the exact `return LoaderAlc\.CountAliveUnloadedCoreContexts\(\);`. |
| N3 | note | `LoaderAlc.cs:239` | M8 (the core counter prunes only the core list) survives. The rule can't be observed, because the total counter prunes both lists. | None. | None. |
| N4 | note (spec text) | `CoreHostLogic.cs:336-337` | The message claims more than the evidence supports. It says only "the STARTUP core" can be pinned, but the reload-core variant V2 also pinned. It also says "the harness has no reference to release", but E3-X3 is still deferred. | The operator wrongly concludes the harness is cleared and only the startup core is affected. | Reword to "...can hold a core that was current during a document event; E3-X1 found no harness-side holder (E3-X3 pending)." |
| N5 | note | `LoaderAlcTests.cs:172-218` | The tests depend on static lists and GC timing. Four repeat runs passed. | A delta could flake. | If it flakes, use a `[NonParallelizable]` fixture with a settle step. |
| N6 | note | `h1-session-2026-11-16-e3.md:39`, `:46` | The worklog quotes the old message text. | History only. | Leave it. |
| N7 | note | docs | The docs still describe the old count. | n/a | WP-1.16 covers these lines: `SKILL.md:270`, `h1-verification-guide.md:1265-1270`, and `agent-loop-design.md:582`, `:214`, `:241`, `:692`. |
| N8 | note | `KernelServices.cs:77-80` | The comment about an abandoned capture surfacing as `coreAlcLeaks` is still true. | n/a | None. |

## Reproduced verification

- **Builds**, each with 0 warnings and 0 errors:
  - Shim R24 and R25
  - Core R24 and R25
  - Mcp
  - Cli
  - Tests.Revit R24 and R25
- **Unit suite:** 2603 passed, 1 skipped, 2604 total, 0 failed.
- **Filtered run** (`LoaderAlc`, `CoreHostLogic`, `ImplUnloadHostSlot`, `ImplLoaderReservedName`): 92/92.
- **`LoaderAlcTests` repeated 3 times:** 17/17 each time.
- **Greps:**
  - `CoreHost` `LoaderAlc\.CountAliveUnloadedContexts`: 0
  - `stale code risk`: 0
  - `UnloadedCoreContexts`: 8
  - no added dialogs

## Mutants (scratch copy, 56 filtered tests; baseline 56/56)

**Killed:**

| Mutant | Change |
|---|---|
| M2 | core not tagged |
| M2b | `_isCore = false` |
| M4 | core counter returns the total |
| M5 | ImplLoader passes `true` always |
| M6 | ImplLoader gives the core the total counter |
| M7 | total doesn't prune the core list |
| M9 | total drops core contexts |
| M10 | CoreHost reads the total |
| M12 | threshold `<= 1` |
| M15 | count moved before dispose |
| M16 | logged with `SafeInfo` |

**Survived:**

| Mutant | Why |
|---|---|
| M8 | unobservable (N3) |
| M11 | N2 |
| M13 | N2; this WP didn't change the line |
| M14 | N2; this WP didn't change the line |

Every mutant on the orchestrator's required list was killed: M2, M4, M6, M7 and M10.

## Rail probes

- **Forged core tag:** the tag is set only by the `internal` `LoadCore`, whose sole caller is `CoreHost:401`. A core-named impl is refused by `ReservedNameViolation`. The count feeds no decision.
- **Op strings:** no op string reaches `coreEntry`.
- **Swap order:** unchanged; only the count call and the log block changed.
- **Unchanged rails:** `last-core.json` hash verification, the zero-dependency rule and the Protocol are all untouched.

## Spec quality notes

- S1: a stray word in the Files cell; §5.3 is authoritative.
- S2: the §5.1.5 "prune both" rule is unobservable.
- S3: §6.2 names the wrong file for `ContractVersion`.
- S4: the prescribed message text overclaims (N4).
- S5: future CoreHost specs should pin every assignment that consumes the count.

## Human row (H1.5, R25)

This step needs `install-shim` with Revit closed and a restart first.

1. Run `reload-core` twice.
2. Check that `status` shows a core-only `alcLeaks` of 1 or less.
3. Check that any pinned-core log line uses the new text.

## Carry-forward (orchestrator, 2026-11-16)

WP-1.15 is accepted and committed. Follow-up WP-1.15b, which needs its own audit, covers:

- N1: the doc comment.
- N2: the pins.
- N4: the message text. This changes code, so it is not part of the docs sweep.
