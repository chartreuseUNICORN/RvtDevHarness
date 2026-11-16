# WP-1.13 - Python host registry text hardening: bidi/C1 sanitising, honest same-identity wording, re-sanitised line builders [sec]

Branch `feat/kernel-hardening-1.5`. Security-tagged: goes to `security-executor`. Anchors are quoted TEXT with `path:line` at the current tree. Audit source: `.claude\worklog\audits\WP-1.9b.md` (F5, R1, N1; fixture finding (a)).

## 1. Objective
Make every self-asserted registry string log-safe against bidi and C1 control characters, stop the same-identity SECURITY line from reading as an all-clear, and re-sanitise the fields inside both log-line builders.

## 2. Plan items covered
Phase 1.5 WP-1.13 (`execution-strategy.md` Phase 1.5 table): 1.9b F5, 1.9b R1 (ORCHESTRATOR DECISION: option 1, wording only; no `HarnessEventHandler.cs` change), 1.9b N1, fixture finding (a) recorded as a residual (no code).

## 3. Analog
`src\RvtDevHarness.Shim\PythonHostRegistry.cs` itself (`Sanitize`, `FirstRegistrationLine`, `ReplacementLine`) and its tests `tests\RvtDevHarness.Tests.Unit\PythonHostRegistryTests.cs` (`Sanitize_*`, `ReplacementLine_*`, `FirstRegistrationLine_*`): the change extends the existing mapping and wording with the same helper style; `PythonBridge.PythonHost` already re-sanitises the identity the same way.

## 4. Files
| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Shim\PythonHostRegistry.cs` | modify | `Sanitize` maps bidi + C1 controls; `FirstRegistrationLine`/`ReplacementLine` re-sanitise; same-identity wording |
| `tests\RvtDevHarness.Tests.Unit\PythonHostRegistryTests.cs` | modify | update the one test that pins the old text (`ReplacementLine_Same_ContainsExpectedAfterReload`, :205-218); add tests in section 6 |
Nothing else may be touched. The old wording `(expected after a pyRevit Reload)` occurs in exactly three places (grep over `*.cs`/`*.md` excluding `.claude\worklog`): `src\RvtDevHarness.Shim\PythonHostRegistry.cs:271` (changed here), `tests\RvtDevHarness.Tests.Unit\PythonHostRegistryTests.cs:216` (changed here), `docs\agent-loop-design.md:268` (a quoted historical audit row; NOT edited here, WP-1.16 owns the doc). No other test pins it (`PythonBridgeTests.cs` has no hit). Construction sites: `new PythonHostRegistry(` only `PythonBridge.cs` (`private static readonly PythonHostRegistry _registry = new PythonHostRegistry();`) and `PythonHostRegistryTests.cs`; `new Registration(` only `PythonHostRegistry.Register`. No constructor or factory changes; the registry is in-memory and resolves to no user location. No csproj change (`PythonHostRegistry.cs` is already link-compiled in the unit project and in `tests\RvtDevHarness.Tests.Revit`).

## 5. Prescribed changes (`PythonHostRegistry.cs`, namespace `RvtDevHarness.Shim`)
1. `Sanitize` (hook, `PythonHostRegistry.cs:250`: `if (c < 0x20 || c == 0x7F || c == 0x85 || c == 0x2028 || c == 0x2029)`). Keep the signature `internal static string Sanitize(string? value, int maxLength)` and all existing behaviour (trim, cut and re-trim, null -> `""`, `'_'` mapping, ordinal, idempotent). Replace the condition by a call to a new `private static bool IsUnsafeChar(char c)` returning true for:
   - `c < 0x20` and `c == 0x7F` (existing C0/DEL);
   - `c >= 0x80 && c <= 0x9F` (all C1 controls; includes the existing U+0085);
   - `c == 0x2028 || c == 0x2029` (existing);
   - `c == 0x200E || c == 0x200F` (LRM, RLM);
   - `c >= 0x202A && c <= 0x202E` (LRE, RLE, PDF, LRO, RLO);
   - `c >= 0x2066 && c <= 0x2069` (LRI, RLI, FSI, PDI).
   Update the `<summary>` list ("every char below U+0020, U+007F, U+0085, U+2028 and U+2029") to the new set. Mapped chars are not whitespace, so a leading/trailing bidi char becomes `_` rather than being trimmed; idempotence still holds (`_` is safe).
2. `FirstRegistrationLine(Registration current)` (hook `current.Identity.Engine + "|" + current.Identity.ExtensionPath`): read `var identity = current.Identity;` once and build the line from `Sanitize(identity.Engine, MaxEngineLength)` and `Sanitize(identity.ExtensionPath, MaxExtensionPathLength)`. Text otherwise unchanged: `"SECURITY: Python host registered (generation " + current.Generation + "): '" + engine + "|" + path + "'; the identity is self-asserted."`
3. `ReplacementLine(Registration previous, Registration next, bool sameIdentity)` (hook, `:265-273`): the four identity fields go through the same two `Sanitize` calls (read each registration's `Identity` once). Wording (R1): the same-identity tail becomes exactly
   `"same identity (the identity is self-asserted: this is not proof that the same extension registered)."`
   The different-identity tail stays exactly `"DIFFERENT identity - an extension other than the previous host registered itself."`. The words `expected after a pyRevit Reload` must not appear anywhere in `PythonHostRegistry.cs` (including doc comments: reword `<see cref="ReplacementLine"/>`'s summary sentence "The wording distinguishes the benign same-identity case (a pyRevit Reload) from a different extension taking over" to "The wording distinguishes a repeated identity (self-asserted, never proof) from a different one"). Also reword the class summary's "(a pyRevit Reload legitimately re-registers)" only if it claims the line says so; the registry itself still never refuses a replacement.
4. Do NOT touch `Register`, `ClearIf`, `ReplaceIf`, `TryParseIdentity`, `Registration`, `HarnessEventHandler.cs` or `PythonBridge.cs` (`PythonBridge.PythonHost` and the SECURITY log call sites keep calling the same line builders with the same signatures).
Error paths: all members stay non-throwing (`Sanitize` of null returns `""`; line builders take already-validated registrations; a `Registration` with null fields cannot exist: the ctor coalesces to `""`).

## 6. Tests (`PythonHostRegistryTests.cs`, NUnit; reuse the existing `_registry`, `Echo`, `Now` fixtures)
Red case: each new test below fails against the current `Sanitize`/line builders (shown by running it before the source edit, or by inverting its assertion; never stash).
- Update `ReplacementLine_Same_ContainsExpectedAfterReload` -> rename `ReplacementLine_Same_SaysSelfAsserted_NotExpectedAfterReload`: expects exactly `"SECURITY: Python host REPLACED (generation 1 -> 2): was 'IronPython 3.4|C:\\ext\\a', now 'IronPython 3.4|C:\\ext\\a'; same identity (the identity is self-asserted: this is not proof that the same extension registered)."` and `Does.Not.Contain("expected after a pyRevit Reload")`. Red today: old text.
- `Sanitize_MapsBidiControls_ToUnderscore` (TestCase per char: U+200E, U+200F, U+202A, U+202B, U+202C, U+202D, U+202E, U+2066, U+2067, U+2068, U+2069): `"a" + c + "b"` -> `"a_b"`. Red today: char survives (audit probe: `bidi202E=True`).
- `Sanitize_MapsEveryC1Control_ToUnderscore`: loop `c = 0x80..0x9F` incl. U+009B (CSI): `"a" + c + "b"` -> `"a_b"`.
- `Sanitize_ExistingMappings_Unchanged`: C0 range incl. `\0 \t \r \n`, U+007F, U+0085, U+2028, U+2029 -> `_` (regression for "keep the existing mappings"; the existing `Sanitize_IsIdempotent_AndMapsU2028U0085U007F` stays and stays green).
- `Sanitize_NeighbouringSafeChars_AreNotMapped`: U+00A0 (NBSP, boundary above C1 - Trim() may remove a lone one, so embed `"a\u00A0b"`), U+200D (ZWJ), U+202F, U+2065, U+206A, U+00FF, `"é"`, `"日本"` pass through unchanged (kills an over-wide range).
- `Sanitize_BidiAndC1_AreIdempotent`: `once = Sanitize("\u202Eevil\u009B\u2066x", 100)`; `Sanitize(once, 100) == once`; contains none of the mapped chars.
- `TryParseIdentity_HostileEngineAndPath_StoredWithoutBidiOrC1`: raw `"py\u202Ethon|C:\\x\u009By\u2067z"` -> `Engine == "py_thon"`, `ExtensionPath == "C:\\x_y_z"`.
- `FirstRegistrationLine_ReSanitisesStoredFields_EvenIfRewrittenByReflection` (N1): register `"IronPython 3.4|C:\\ext\\a"`, then set the private readonly instance fields `_engine` and `_extensionPath` (declared at `PythonHostRegistry.cs:41-42`) with `typeof(PythonHostRegistry.Registration).GetField("_engine", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(registration, "evil\r\n[INF] forged\u202E")` (same reflection style as `ImplUnloadHostSlotTests.cs`); the line contains no `\r`, `\n`, U+2028, U+202E and still starts `SECURITY:`; the path is cut at `MaxExtensionPathLength` when the rewritten field is 5,000 chars. Red today: `containsCRLF=True` (audit probe P6).
- `ReplacementLine_ReSanitisesBothRegistrations_EvenIfRewrittenByReflection`: same rewrite on `previous` and `next`; no `\r`, `\n`, U+0085, U+009B, U+202E, U+2067 in the line; `line.Length` below a stated bound (< 2 * (64 + 260) + 200 for a 5,000-char rewrite).
- `ReplacementLine_Different_ContainsDIFFERENT` and `ReplacementLine_HostileIdentity_StaysOneLine` stay unchanged and green.
- `FirstRegistrationLine_IsSecurityPrefixed_OneLine` (existing) stays green.

## 7. Verification (repo root `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`; pwsh)
1. Baseline BEFORE editing: `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Failed: 0`; record Total. After: `Failed: 0`, Total = baseline + the new tests (the renamed test is not new). Repeat runs: `dotnet test C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Unit -c Debug --no-build --filter "FullyQualifiedName~PythonHostRegistryTests|FullyQualifiedName~PythonBridgeTests"`.
2. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true` and `-c "Debug R25" -p:SkipAddinDeploy=true` -> `0 Warning(s)`, `0 Error(s)`.
3. `dotnet build ...\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24"` and `-c "Debug R25"`; `dotnet build ...\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug`; `dotnet build ...\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj -c Debug`; `dotnet build ...\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` -> clean.
4. Greps (`Select-String`): `expected after a pyRevit Reload` over `src\**\*.cs` and `tests\**\*.cs` = 0 hits (the one remaining hit in `docs\agent-loop-design.md` is expected and untouched); `PythonHostRegistry.cs` `Autodesk\.Revit|TaskDialog|MessageBox|InternalsVisibleTo|ShimLog` = 0.
Engineer boilerplate: never `git stash`, `git reset`, `git checkout --` or `git clean`; retry a build once on MSB3027/MSB3021 before reporting; use `--no-build` for repeat test runs.

## 8. Boundaries
Do NOT change: Protocol, `ContractVersion`, any csproj, `HarnessEventHandler.cs` (R1 option 2 is rejected by the orchestrator; the host-slot pair there belongs to WP-1.10 if ever), `PythonBridge.cs`, `CommandInvoker.cs`, `KernelServices.cs`, ribbon commands, `SaveSyncGuard.cs`, `AppEventRevitSource.cs`. The registry stays Revit-free and ShimLog-free. The identity stays evidence for a log line and a status field, never an authorisation input.
Rails in scope, verbatim from CLAUDE.md: "**Python runs** (`PySandbox`/`PySandboxDecision`, `PythonBridge`/`PythonHostRegistry`, shim): ... A hot-loaded run cannot replace the registered Python host unnoticed: the kernel checks the host slot around hot-loaded executions. The check covers run, query, eval, preview, Accept replay and ribbon Re-run, and also the unload of the hot-loaded impl on each of those paths; a change is restored (or cleared when it cannot be restored) and logged SECURITY." This WP changes only how the log text is built; the slot check, `ClearIf`/`ReplaceIf` and the SECURITY level are untouched.
Threat model (entry -> variant -> rule):
- `PythonBridge.RegisterPythonHost(dispatch, identity)` (public, reachable by Python and by hot-loaded code through public reflection) -> identity string with CR/LF/C0, U+007F, C1 (U+0080-U+009F, incl. U+009B CSI), U+2028/2029, bidi (U+200E/F, U+202A-U+202E, U+2066-U+2069), over-long, no `|`, null/empty -> `TryParseIdentity` -> `Sanitize` (5.1) at store time.
- Same registration reached by NonPublic reflection (`Registry.Register`, or `FieldInfo.SetValue` on `_engine`/`_extensionPath`) -> store-time sanitising is bypassed for the field write; the line builders re-sanitise (5.2/5.3).
- Log sinks of the lines: `PythonBridge` first-registration and replacement `SafeError` calls and `PythonBridge.PythonHost` (status) -> all go through `FirstRegistrationLine`/`ReplacementLine`/`Sanitize`; no other builder concatenates an identity (grep `Identity\.Engine` in `src` shows only those).
- Wording: a registrant who repeats the previous identity ("same identity") gets no all-clear text (5.3); a different identity still reads DIFFERENT.
- Out of scope / carried (not done here): fixture finding (a) - a finalizer registers a host after every window has closed (deferred, past the host-slot window; same class as `Idling`/`PostCommand`): no code; WP-1.16 records it as an ACCEPTED RESIDUAL in the design-doc row. Also carried: 1.9b F6 (restore-by-CAS vs off-thread re-registration, Phase 2 `pyhost.register()` on the UI thread), N2, U+061C (Arabic letter mark, named by the audit but not in the orchestrator's list: not added), the `docs\agent-loop-design.md:268` quote of the old wording.
Concurrent siblings (disjoint from this table): WP-1.11a (`PySandboxDecision.cs`, `PySandbox.cs`, `PySandboxDecisionTests.cs`) and WP-1.14 (`RequestDispatcher.cs`, `PythonBridge.cs`, `HarnessContract.cs`, `RequestDispatcherUiThreadTests.cs`). An unexpected diff or build failure there is a sibling mid-edit: wait and rebuild, do not edit it. WP-1.10 (`HarnessEventHandler.cs`, ribbon commands) is not concurrent.

## 9. Done
1. `git diff --stat` over the two Files-table paths is the whole change.
2. Section 7.1-7.3 clean (`Failed: 0`; all builds 0 errors; Tests.Revit builds).
3. Section 7.4 greps hold; the old same-identity wording is gone from `src` and `tests`, and the new line is asserted exactly in `ReplacementLine_Same_SaysSelfAsserted_NotExpectedAfterReload`.
4. Each new test shown red against the pre-change code (or by inverted assertion), then green.
5. The final report lists under "Out of scope / carried": fixture finding (a) is recorded as an accepted residual (WP-1.16 writes the doc row; nothing in code), F6, N2, U+061C.

## 10. Research gaps
none (`FieldInfo.SetValue` on an instance `readonly` field is already used in `ImplUnloadHostSlotTests.cs` on `ShimLog` fields; everything else is BCL string handling already in the file).
