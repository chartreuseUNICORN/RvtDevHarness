VERDICT: PASS (0 blocker, 0 major, 3 minor, 5 note)

# Audit WP-1.5a - PythonBridge facade + PythonHostRegistry [sec]

Auditor: independent, fresh context, 2026-11-10. Change set = the staged blobs of the 5 Files-table paths (index on `feat/kernel-v3`, HEAD c0384ae). All builds/tests ran in the frozen snapshot `$env:TEMP\wp15a-audit-tree`; probes and mutants in a further copy `$env:TEMP\wp15a-probe-tree`. Nothing in the real tree was built, tested or edited except this file.

## Snapshot identity
Snapshot file vs staged blob (`git show :<path>`, compared with CRLF normalised; snapshot files are CRLF):

| Path | staged blob | equal |
|---|---|---|
| src/RvtDevHarness.Shim/PythonBridge.cs | e0f2dcd6 | True |
| src/RvtDevHarness.Shim/PythonHostRegistry.cs | 4c28e687 | True |
| tests/RvtDevHarness.Tests.Unit/PythonBridgeTests.cs | e349a47a | True |
| tests/RvtDevHarness.Tests.Unit/PythonHostRegistryTests.cs | 341b8383 | True |
| tests/RvtDevHarness.Tests.Unit/RvtDevHarness.Tests.Unit.csproj | 216f017d | True |
| (baseline, WP-1.4e) RailSnapshot.cs / TransactionGate.cs | db9991dc / e8ded65b | True / True |

`git diff --cached` on the csproj = exactly the two `<Compile Include=...><Link>Linked\...</Link></Compile>` entries (PythonHostRegistry.cs, PythonBridge.cs) directly after the `PendingChangeStore.cs` entry. No diff on the shim csproj or on `src/RvtDevHarness.Protocol`.

## Findings

| id | sev | file:line | what | evidence | suggested fix |
|---|---|---|---|---|---|
| F1 | minor | PythonHostRegistry.cs:34-48 (and the consumers PythonBridge.cs:75,79, PythonHostRegistry.cs:197-205) | `Registration` is documented "Immutable once built" but `Identity` is the shared Protocol `PythonHostIdentity` with public setters. Anyone holding `Registry.Current` (kernel code, or Python/impl code via NonPublic reflection) can rewrite the stored identity, and the next `ReplacementLine` / "registered" INF line prints the stored fields WITHOUT re-sanitising - the "always one line" guarantee then depends on nobody mutating the record. | Probe P6: after a live registration, `Registry.Current.Identity.ExtensionPath = "forged\r\nline"` sticks (`after mutation: forged\r\nline`). | Store the sanitised `Engine`/`ExtensionPath`/`RegisteredAtUtc` as readonly strings/DateTime on `Registration` and make `Identity` return a fresh `PythonHostIdentity` per read (or have `ReplacementLine` re-`Sanitize` its inputs). At minimum correct the comment. WP-1.5c's spec already requires `PythonHost` to hand out a copy (binding, see carry-forward C1). |
| F2 | minor | PythonBridgeTests.cs (whole), PythonHostRegistryTests.cs (whole) | Test gaps on security-relevant behaviour: the two liveness checks mask each other, so EACH is individually untested; the "every replacement is SECURITY-logged" rule (plan line 209) has no test; generation monotonicity across `Clear` has no test. | Mutants M1 (pre-check removed), M2 (post-swap re-check removed), M4 (`_lastGeneration = 0` in `Clear`), M8 (replacement logged as plain INFO) all SURVIVE 47/47. M1+M2 together is killed (2 failures). | (a) Not-live refusal must not touch the registry: call `RegisterPythonHost` while not live, then `MarkLive()` and register -> `Generation == 1` (kills M1). (b) Register, `Clear`, register -> `Generation == 2` (kills M4). (c) Factor the "which line to log" decision into an internal pure function (e.g. `internal static string DescribeOutcome(RegisterResult)`) and assert it starts with `SECURITY:` for every replacement (kills M8). M2 is a pure race and is acceptable as reasoned-only (see probe P2). |
| F3 | minor (carry-forward, contained) | PythonBridge.cs:45 (public route) | Host-slot hijack: `PythonBridge` is the first PUBLIC shim member that mutates kernel state that will later be EXECUTED. A hot-loaded impl (or a second Python engine in the live copy) reaches it with public-only reflection (`AppDomain.CurrentDomain.GetAssemblies()` -> `RvtDevHarness.Shim` -> `GetType("RvtDevHarness.Shim.PythonBridge").GetMethod("RegisterPythonHost").Invoke(...)`) - WP-1.4e's "public-only reflection is denied" posture does not cover it. Once 1.5c sets `IsLive`, such a caller can install its own delegate, which then runs for every later Python request. Detection is weak: a FIRST registration logs only INF; a replacement can claim the previous identity verbatim and is then logged "same identity (expected after a pyRevit Reload)"; `RailSnapshot` does not watch the host slot. Containment holds: per WP-1.5b the delegate only ever runs inside `PySandbox` (groups rolled back unless gate open at start AND end, epoch unchanged, no tamper, `tx:"keep"`), under the `HarnessEventHandler` `RailSnapshot` bracket - so it is impersonation/persistence, not a gate bypass. Inert in this WP (`IsLive` can never become true). | Reflection dump (below): `RegisterPythonHost` is public on the built R24 and R25 shims. P4: identity strings are self-asserted and sanitisation collisions also produce `same=True`. | Not this WP. Binding for WP-1.5c (or a dedicated follow-up WP if 1.5c's Files table cannot grow): see C3. |
| F4 | note | PythonBridge.cs:65-70 | The post-swap re-check clears UNCONDITIONALLY. With Stop -> Live toggling (`MarkStopped` then `MarkLive`), thread A's late re-check can clear a registration made by thread D after the re-live; D got `true` but the slot is empty. Production calls `MarkLive` once per process (1.5c), so unreachable there; failure is fail-closed (`py-host-unavailable`). | Interleaving: A swaps gen5; B `_live=false`; A reads `IsLive==false`; C `MarkLive`; D registers gen6 -> true; A `Clear()` removes gen6. | `Clear` only A's own record: add `internal bool ClearIf(Registration r) => Interlocked.CompareExchange(ref _current, null, r) == r` (under `_sync`) and call it with `result.Current`. |
| F5 | note | PythonHostRegistry.cs:164-190 | Sanitiser does not map invisible/bidi format characters (U+200B-U+200F, U+202A-U+202E, U+2066-U+2069, U+FEFF); a human reading `shim.log` can be shown a visually reordered or visually identical identity. Ordinal comparison is the right rule (a confusable reads as DIFFERENT - the fail-loud direction), but several distinct raw identities collapse to one sanitised pair and are logged "same identity". | P4: `e|a\nb` vs `e|a\rb`, `e|p` vs `e|p   `, `e|p` vs `  e  |  p`, two 263-char paths differing after char 260, `e|a\u2028b` vs `e|a_b`, `|p` vs `p` -> all `same=True`. P3: `e\u202E|p\u202Eevil` accepted with U+202E intact. | Spec decision for Phase 2: also map Unicode category Cf (or escape every non-printable/non-ASCII char as `\uXXXX`). Keep the "same identity" wording but add "(self-asserted)". |
| F6 | note | PythonHostRegistry.cs:175 | Truncation can split a surrogate pair, leaving a lone high surrogate as the last char (e.g. 63 x `a` + U+1F600). Harmless (UTF-8 writer emits U+FFFD, no throw; idempotence holds - P3). | P3 fuzz case 15 passes all invariants. | Optional: if `char.IsHighSurrogate(text[maxLength-1])`, cut one char earlier. |
| F7 | note | PythonBridge.cs:49-53 | The "second copy of the shim assembly" refusal SECURITY line can never be written: a second copy has its own `ShimLog` statics, never `Init`-ed, so its `Write` is a silent no-op. Refusal still fails closed; only the log claim in the spec's threat-model row is unattainable for that variant. | `ShimLog.cs:102-105` returns when `!_initialized`; `Init` is only called by the live `ShimApp`. | Spec/threat-model wording: "refused (silently in a second copy; status shows no host)". |
| F8 | note | spec section 4 | Spec says `new PythonHostRegistry(` appears in "the two test files"; only `PythonHostRegistryTests.cs` constructs one (`PythonBridgeTests` uses the static). Conformant in substance. | grep over tests: 1 file. | none |

No blocker, no major.

## Conformance (spec section 5)
- 5.1 shape: `internal sealed class PythonHostRegistry` with nested `Registration` (ctor/Dispatch/Identity/Generation), `readonly struct RegisterResult` (Accepted/Previous/Current/SameIdentity), parameterless ctor, `Current` = `Volatile.Read`, `Register`, `Clear`, `TryParseIdentity`, `Sanitize`, `ReplacementLine` - all present and internal (reflection dump below). No Revit, no ShimLog in the registry (grep).
- 5.1.1 Sanitize: null -> ""; trim; truncate (+ re-trim, see rulings); maps `<0x20`, 0x7F, U+0085, U+2028, U+2029 ordinally; idempotent (P3: 3027 inputs x 4 max lengths). PASS.
- 5.1.2 TryParseIdentity: first-`|` split, no `|` -> engine "", caps 64/260, false when both fields empty, `RegisteredAtUtc = nowUtc` (M14 killed). PASS.
- 5.1.3 Register: refused/unchanged on null delegate or empty identity; last wins; `Previous` true predecessor; `SameIdentity` ordinal on both fields (M6 killed). PASS.
- 5.1.4 Clear: `Interlocked.Exchange(ref _current, null) != null` (inside the lock). PASS.
- 5.1.5 ReplacementLine: exact text, asserted verbatim by two tests. PASS.
- 5.1.6 never invokes (M3 killed; P1 counted 0 calls over 160 086 registrations); exposes identity only sanitised - except F1.
- 5.2 PythonBridge: `public static class`, exactly the five public members on both TFMs, no public field, no setter; `_live` `private static volatile bool`; `Registry`/`MarkLive`/`MarkStopped`/`ResetForTests` internal; 5.2.2 (a)(b)(c) texts match the spec verbatim; try/catch -> false; logging wrapped (`SafeError`/`SafeInfo`). 5.2.3 safe defaults (M7, M11, M13 killed). 5.2.4 structural grep: no match. 5.2.5 class doc states facade-not-boundary, reflection reach, PySandbox decides from kernel state read before the host runs, never from the epoch alone. PASS.
- 5.3 csproj: exactly two link entries at the prescribed anchor. PASS.
- Section 6 test list: every named test present; 47 cases (13 bridge + 34 registry) >= 25.
- Files: the WP's change set is exactly the 5 Files-table paths (other staged paths are WP-1.4e; unstaged/untracked are the CLI fix and worklog).

## Rulings on deviations and flags
1. `bool` return - ACCEPTED (spec-flagged in 5.2; never throws, verified by P2b and the megabyte test).
2. `"|"`-only identities refused - NOT a deviation: rule 5.1.2 gives engine "" and path "", "sanitised whole is empty" -> false. Conforms.
3. Sanitize re-trims after truncation - ACCEPTED and REQUIRED: the spec's literal order (trim, truncate, map) is not idempotent (`"abc   def"`,4 -> `"abc "` -> `"abc"` on a second pass), contradicting its own rule 1. Mutant M12 (re-trim removed) is killed. Spec quality note S1.
4. Private lock serialising Register/Clear + never-resetting generation counter - ACCEPTED. `Current` stays a lock-free volatile read; the lock is never held while logging or calling anything external (logging happens in `PythonBridge` after `Register` returns). P1 (16 threads x 20 000 ops, 160 086 accepted): no exception, no deadlock, generations unique and contiguous 1..N, every non-null `Previous` has `Generation == Current.Generation - 1`. The counter (vs "previous registration's generation + 1") is the better reading of the spec's ambiguous "previousGeneration + 1": generations stay unique across `Clear`. M4 shows nothing pins it (F2).
5. Post-swap `IsLive` re-check that clears and logs an invented SECURITY line - ACCEPTED (fail-closed). Proof: `MarkStopped` writes `_live=false` (volatile) BEFORE taking `_sync` in `Clear`; `Register` swaps under `_sync` and the re-check reads `_live` after releasing it. If `MarkStopped`'s `Clear` acquires the lock first, its `_live=false` happens-before A's re-check, so A sees false and clears; if A's swap is first, `MarkStopped`'s `Clear` removes it. P2 (300 rounds, 15 registering threads + 1 stopper): 0 registrations surviving `MarkStopped`. The invented text is constant, single-line and `SECURITY:`-prefixed. It does NOT interact with tamper accounting: `RailSnapshot.SecurityLineCount` (RailSnapshot.cs:110-111) is incremented only inside RailSnapshot's own private `SafeError` (RailSnapshot.cs:258-262), and tamper detection compares gate/guard/permit/epoch state, never log lines; no other code counts `SECURITY:` lines. So no false tamper and no masking. Caveats: F4, and the check masks the pre-check in tests (F2).
6. Numeric char comparisons - CONFORMS ("ordinal comparisons, no culture, no regex").
7. FLAG `Registration.Identity` mutable - finding F1 (minor); binding C1 for 1.5c.
8. FLAG "second copy fails closed" UNVERIFIED - logic is sound (separate statics, `_live` false forever, refusal silent per F7). Whether pyRevit's `clr.AddReference("RvtDevHarness.Shim")` binds to the LIVE copy is the decisive H1 question, especially on Revit 2025 (net8): if the engine resolves into a different AssemblyLoadContext the feature fails closed and simply never works there. H1-2/H1-3.

## Reproduced verification (snapshot, one at a time, `--no-incremental`)
- `dotnet build ...\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true --no-incremental` -> `Build succeeded. 0 Warning(s) 0 Error(s)` (dll written 07:26:29)
- same `-c "Debug R25"` -> `Build succeeded. 0 Warning(s) 0 Error(s)` (dll written 07:26:36)
- Core `-c "Debug R24"` -> `Build succeeded. 0 Warning(s) 0 Error(s)`; Core `-c "Debug R25"` -> `Build succeeded. 0 Warning(s) 0 Error(s)`
- Mcp `-c Debug` -> `Build succeeded. 0 Warning(s) 0 Error(s)`; Cli -> `Build succeeded. 0 Warning(s) 0 Error(s)`
- Tests.Revit `-c "Debug R24"` -> `Build succeeded. 0 Warning(s) 0 Error(s)`
- `run-unit-tests.ps1 -filter "FullyQualifiedName~PythonHostRegistryTests|FullyQualifiedName~PythonBridgeTests"` -> `Passed!  - Failed:     0, Passed:    47, Skipped:     0, Total:    47, Duration: 54 ms - RvtDevHarness.Tests.Unit.dll (net8.0)`
- `run-unit-tests.ps1` (full) -> `Passed!  - Failed:     0, Passed:  1655, Skipped:     0, Total:  1655, Duration: 1 m - RvtDevHarness.Tests.Unit.dll (net8.0)`. Explanation: snapshot = HEAD c0384ae + the staged index (WP-1.4e: RailSnapshotTests now 40 methods; WP-1.5a: +47 = PythonBridgeTests 13 + PythonHostRegistryTests 34), with the CLI files at HEAD and the untracked `SessionToken.cs`/`SessionTokenTests.cs` removed. The real tree's 1692 (1 skipped) in the WP-1.4e audit includes the in-flight CLI-fix tests that are absent here, so the totals are not comparable; Failed is 0.
- Structural 7.6: `PythonBridge.cs -Pattern 'TransactionGate\.(Open|Close|Issue|Revoke|TryConsume|Restore)|SaveSyncGuard\.Allow|SaveSyncGuardState\.Set'` -> no match. `PythonBridge.cs,PythonHostRegistry.cs -Pattern 'Autodesk\.Revit|TaskDialog|MessageBox|InternalsVisibleTo'` -> no match. Shim csproj PackageReferences unchanged (only the pre-existing reference-only Nice3point RevitAPI/RevitAPIUI/AdWindows); no `InternalsVisibleTo`.
- Order independence: PythonHostRegistryTests alone `Passed: 34`, PythonBridgeTests alone `Passed: 13`; the two + RailSnapshotTests + TransactionGateTests together 5 runs, each `Passed!  - Failed:     0, Passed:   105, Skipped:     0, Total:   105`. The unit project has no `[Parallelizable]`; both fixtures reset in SetUp and TearDown (`ResetForTests`, `TransactionGate.Close()`, `SaveSyncGuardState.Set(true)`).

## Probes (attack items 1-8)
1. Surface (reflection on the built shims, R24 net48 and R25 net8, identical): public `PythonBridge` = `RegisterPythonHost`, `IsLive`, `GateIsOpen`, `GuardIsArmed`, `GateEpoch` + 4 getters; NonPublic = `Registry`, `MarkLive`, `MarkStopped`, `ResetForTests`, `SafeError`, `SafeInfo`, `_live`, `_registry`, `.cctor`. `PythonHostRegistry`, `Registration`, `RegisterResult`: no public member at all. The only public mutating member mutates the host slot only (P5: gate, guard, epoch, permit unchanged). Reach: Python in the AppDomain (intended); hot-loaded impls via public-only reflection over `AppDomain.GetAssemblies()` - the "unresolvable" rail is a by-name resolution rule (`LoaderNet48.cs:42`, `ImplLoader.cs:115`), it never hid the loaded assembly object. P7: NonPublic reflection reaches `MarkLive` and forces `IsLive == true` (known residual class, WP-1.4a F1). Hijack: F3 (contained by 1.5b, carry-forward C3).
2. Inertness: grep of all `src\**\*.cs` - `MarkLive` appears only at its declaration (PythonBridge.cs:106) and in doc comments; `new PythonHostRegistry(` only at PythonBridge.cs:36. With `IsLive == false`: P5 (100 calls) all false, registry null, delegate never called, gate/guard/epoch/permit unchanged, views closed/armed/0. Oracle: `gateOpen`/`saveGuardActive` are already on the wire in `status` (Messages.cs:695-696); `TransactionGate.Epoch` was already a public static (TransactionGate.cs:39). No new information; the epoch is evidence only and 1.5b decides from start/end state.
3. Concurrency: P1, P2, P2b (16 threads, all public + internal members, live toggling, 4 s): no exception, no deadlock, nothing survives `MarkStopped`, gate closed/guard armed at the end. One theoretical interleaving that clears a valid registration needs Stop -> Live (F4).
4. Identity fuzz (P3, 3027 inputs incl. null/empty/whitespace/`|`/`||`, 1 MB of U+2028, 1 MB of `|`, 1 MB + 1 MB of LF, NUL, CR/LF, U+0085/U+2028/U+2029, lone surrogates, a surrogate pair at both the 64 and 260 cut, `%s%n{0}`, `..\..`, `\\?\`, random BMP): no throw; output bounded (<= max); no mapped char survives; idempotent; trimmed; every accepted identity's `ReplacementLine` is one physical line < 1000 chars and starts `SECURITY: Python host REPLACED`. "DIFFERENT logged as same": only via self-assertion or sanitiser collisions (P4, F5); ordinal comparison of the sanitised pair is correct, case and confusables read as DIFFERENT.
5. Logging: 4 call sites (PythonBridge.cs:51, 59, 68, 75/79). Three are constant text; the other two are built only from sanitised fields (F1 caveat). No request JSON exists at this layer; no delegate `ToString`. `SECURITY:` lines here do not touch `RailSnapshot.SecurityLineCount`/tamper logic (ruling 5). Log volume: any in-process caller can loop replacements (2 file appends each) - note, same class as any in-process code.
6. Rails/hygiene: no `Autodesk.Revit`, dialog, PackageReference, `InternalsVisibleTo`, Protocol change; csproj = two link lines; no gate/guard/permit writer called (grep + P5 + `Register_DoesNotChangeGateOrGuard`). Comments: true except "Immutable once built" (F1) and the second-copy log claim (F7).
7. Mutants: see below.
8. Verification: above.

## Mutants (probe tree; each applied, verified present, the two fixtures run, file restored and hash-checked)
| # | mutant | result |
|---|---|---|
| M1 | pre-swap `!IsLive` check removed | SURVIVED (47/47) - masked by the post-swap re-check |
| M2 | post-swap re-check removed | SURVIVED (47/47) - masked by the pre-check |
| M1+M2 | both removed | killed (2: `MarkStopped_RefusesAgain_AndClearsTheRegistry`, `NotLive_RegisterRefused_ReturnsFalse_RegistryEmpty`) |
| M3 | delegate invoked in `Register` | killed (2) |
| M4 | `_lastGeneration = 0` in `Clear` | SURVIVED |
| M5 | sanitiser cap removed | killed (4) |
| M6 | same-identity `OrdinalIgnoreCase` | killed (2) |
| M7 | `GuardIsArmed` default flipped | killed (1) |
| M8 | replacement logged as plain INFO | SURVIVED |
| M9 | `MarkStopped` keeps the registration | killed (4) |
| M10 | U+2028 not mapped | killed (3) |
| M11 | `GateIsOpen` ignores liveness | killed (1) |
| M12 | no re-trim at the cut | killed (1) |
| M13 | `GateEpoch` exposed when not live | killed (1) |
| M14 | `RegisteredAtUtc = DateTime.UtcNow` | killed (1) |

## BINDING carry-forward
For WP-1.5b (`PySandbox`):
- B1. `Run` takes the `Registration` the caller read and uses ONLY `host.Dispatch` from it; it never re-reads `PythonBridge.Registry.Current` and never reads `host.Identity` for any decision.
- B2. The gate decision comes only from `RailSnapshot.Capture()` before the host runs plus the end-state read - nothing from `PythonBridge`, nothing the host returns, never the epoch alone (as specified).
- B3. Never log `host.Identity` fields without passing them through `PythonHostRegistry.Sanitize` again (F1: the stored object is mutable).

For WP-1.5c (`KernelServices.InvokePython`/`PythonHost`, `ShimApp`):
- C1. `PythonHost` returns a NEW `PythonHostIdentity` copy (already in its spec, 5.1); no code path returns or stores `Registration.Identity` by reference outside the shim.
- C2. `InvokePython` reads `PythonBridge.Registry.Current` exactly ONCE into a local and passes that `Registration` to `PySandbox.Run`; the liveness check precedes it.
- C3. Host hijack (F3): either in 1.5c or a named follow-up WP before Phase 3 exposes `core.py.*`: (a) bracket every hot-loaded execution (`CommandInvoker`/`RailSnapshot` path) with a reference snapshot of `PythonBridge.Registry.Current`; if it changed, restore the previous registration (CompareExchange back) and log SECURITY - hot-loaded code has no legitimate reason to register a Python host; (b) log a FIRST registration at Error level with a `SECURITY:`-style audit prefix or surface host identity + generation in `status`, so a first registration by a non-pyRevit caller is visible; (c) say in the docs/skill that "same identity" is self-asserted and proves nothing.
- C4. `MarkLive` ordering: call it only AFTER `ShimLog.Init`, the dispatcher/ExternalEvent and `_kernel` exist (so a registration can never be accepted before `InvokePython` can serve it and every SECURITY line is actually written), and only on the successful startup path (a degraded startup must leave `IsLive == false`). `MarkStopped` FIRST in `OnShutdown`, before any teardown, wrapped in try/catch. `MarkLive` called once per process (F4 relies on it).

## H1 live checks (human, after 1.5c)
- H1-1 (R24 and R25): pyRevit console `clr.AddReference("RvtDevHarness.Shim")`, `from RvtDevHarness.Shim import PythonBridge`: `IsLive` True; `GateIsOpen` False / `GuardIsArmed` True / `GateEpoch` equals the ribbon's open count, ribbon untouched.
- H1-2: confirm via `[a.Location for a in System.AppDomain.CurrentDomain.GetAssemblies() if a.GetName().Name == "RvtDevHarness.Shim"]` that exactly ONE copy is loaded after `clr.AddReference`; on R25 also check the AssemblyLoadContext of that copy. If two copies exist, `RegisterPythonHost` must return False (fail closed) and `rvtharness logs` shows NO line (F7) - record which.
- H1-3: register `lambda op, req, run: "{}"` with `"IronPython|C:\\test"` -> True + INF line; again -> `SECURITY: Python host REPLACED (generation 1 -> 2) ... same identity`; a different identity -> `DIFFERENT identity`; an identity containing `\r\n` -> one physical log line.
- H1-4: Python-callable to `Func[str,str,str,str]` marshalling works on both engines (Phase 2 spike 1, UNVERIFIED).
- H1-5: after Revit close/reopen the previous registration is gone (`MarkStopped`), `IsLive` True only in the new session.

## Spec quality notes
- S1. Rule 5.1.1 orders trim -> truncate -> map and demands idempotence; the literal order is not idempotent (whitespace exposed at the cut). The spec should prescribe the re-trim.
- S2. "`previousGeneration + 1`" is ambiguous (previous registration's generation vs a registry counter); after a `Clear` the two readings differ. State "monotonic per registry, never reset" and test it.
- S3. Threat-model row "second copy ... refused + SECURITY log" cannot log (F7).
- S4. Section 6 omitted tests for the replacement-is-SECURITY rule and for the not-live path leaving the registry untouched; the post-swap re-check (an implementer addition) made the pre-check untestable by the listed tests.
- S5. The threat model lists "any extension can replace the host" but not "a hot-loaded impl can register via PUBLIC reflection and is not bracketed" (F3); 1.5c's threat model should carry it.
- S6. Section 4 says both test files construct `PythonHostRegistry`; only one does (F8).
- S7. The prescribed "same identity (expected after a pyRevit Reload)" wording reads as an all-clear for a claim that is self-asserted; consider "(self-asserted; expected after a pyRevit Reload)".
