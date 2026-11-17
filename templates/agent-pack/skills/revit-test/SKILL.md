---
name: revit-test
description: Runs and writes NUnit tests that execute inside a live, human-owned Revit through ricaun.RevitTest - listener lifecycle and the permanent-manifest pattern, runner-script conventions and exit codes, context injection, model fixtures, dev logs the agent can read, and failure triage. Use when adding or running in-Revit tests, when a Revit test run times out, reports fewer tests than expected, or every test fails with a RevitTest timeout, and when setting up a Revit-free unit-test project beside it.
---

# In-Revit tests with ricaun.RevitTest

`ricaun.RevitTest.TestAdapter` runs NUnit tests inside a live Revit: `dotnet test` -> the adapter
starts the RevitTest console -> the console talks to an in-Revit listener add-in over a named pipe
-> results come back as TRX. Revit stays open between runs: a cold start takes minutes, a warm run
seconds. Concrete script names and paths for this repo belong in its own docs or a project skill.

The asymmetry that shapes the loop:
- The **test assembly reloads warm**: edit tests, rerun, new tests are discovered.
- The **add-in DLL does not**: net48 cannot unload it, so add-in changes need a Revit restart. Test
  add-in logic through the `rvtharness` loop or link-compiled sources instead (below).

## The human owns Revit

- The human starts Revit, approves the unsigned-add-in security dialog (it re-prompts after every
  rebuild of a manifest-loaded DLL), and keeps the session open. Never start, kill or restart Revit,
  and never attach a debugger, dump or profiler tool to it.
- Your loop: write and edit tests, run warm, read TRX and logs. For an add-in change: stop, ask the
  human to close Revit, rebuild and redeploy, ask them to reopen and approve the dialog.
- Every test failing "RevitTest: Timeout" in milliseconds means Revit is parked on the security
  dialog. Tell the human; do not rerun until they click.
- Never save a model from a test, never sync to a central, and show no dialogs from test code.

## The listener must be installed by a permanent manifest

- Per run, the RevitTest console installs the listener as an ApplicationPlugins bundle at run start
  and DELETES it at run end. The listener exists in a Revit session only if it was on disk at that
  Revit's startup, so a human-started Revit has NO listener and every run times out.
- Loading the listener after startup is impossible (its `OnStartup` subscribes events and builds
  ribbon UI, which Revit allows only at real add-in startup).
- Fix (the permanent-manifest pattern):
  1. Vendor the ricaun-signed listener DLL in the repo, deployed beside the add-in. Its version must
     equal the TestAdapter package version; the ensure-script parses the csproj and warns on mismatch.
  2. An ensure-script writes a permanent `.addin` into `%APPDATA%\Autodesk\Revit\Addins\<year>\`
     pointing at that DLL. The runner calls it in preflight AND after every run (self-heal, because
     the console deletes its bundle at each run end).
  3. The ensure-script removes leftover ApplicationPlugins bundles while Revit is closed, so one
     AddInId never appears twice at startup. Treat locked-but-identical files as current.

## Run tests through a runner script, never bare `dotnet test`

The runner:
- Preflights in seconds: exit **2** = no Revit running (ask the human to start it), exit **3** =
  Revit running without the listener pipe (the manifest is healed; the human closes and reopens).
- Writes a run-start timestamp marker so log reads filter to this run (never truncate logs).
- Builds with `-p:SkipAddinDeploy=true` so a test build never overwrites DLLs Revit holds (MSB3027).
- Writes TRX to a fixed path (for example `logs\dev\testresults\revit-latest.trx`), with a separate
  fixed path for the Revit-free suite.
- On a nonzero exit, prints the newest Revit journal path
  (`%LOCALAPPDATA%\Autodesk\Revit\Autodesk Revit <year>\Journals\`).
- Re-runs the ensure-script after the run.

With the harness, `rvtharness test` delegates to the runner named in `hotreload.json` and passes its
exit code through.

**After every run, compare the TRX total with the expected test count.** WHY: a fixture killed
mid-run (for example by an assembly-version conflict) still lets the runner exit 0 with "N passed".
A lower total is a FAIL. A crashed fixture also skips teardown and leaks an open document: ask the
human to restart Revit after the fix.

## Two test projects

- **Revit-free unit tests**: no adapter, no Revit references, run in seconds anytime. Link-compile
  the Revit-free sources into it. Logic that never touches `Autodesk.Revit` types at runtime belongs
  here.
- **In-Revit tests**: `ricaun.RevitTest.TestAdapter` + NUnit. Link-compile the engine sources under
  test instead of a `ProjectReference` to the add-in. WHY: a reference would bind the tests to the
  stale add-in DLL the session loaded at startup, not the current source.

## Writing in-Revit tests

- **Context injection**: the adapter injects `UIApplication`, `Application`, `UIControlledApplication`
  or `ControlledApplication` into `[OneTimeSetUp]` (and test method) parameters, also on a setup
  method inherited from an abstract base. "No suitable constructor" or a null context = signature
  mismatch.
- **Which Revit runs** is assembly metadata:
  `[assembly: AssemblyMetadata("NUnit.Version", "2024")]`. Keep it in ONE infrastructure file; the
  attribute allows multiples, so a duplicate builds silently.
- **Model fixtures**: no adapter key opens a model. Use an abstract base fixture per `.rvt` that
  opens it once in `[OneTimeSetUp]` and closes it in `[OneTimeTearDown]`:
  - open in the background with `Application.OpenDocumentFile` (never activated: `Close()` on the
    active document throws), and close with `Close(false)`;
  - open workshared files detached (`DetachAndPreserveWorksets`, detected via
    `BasicFileInfo.Extract`) so a test can never sync to a central;
  - `Assert.Ignore` the fixture when the file is missing;
  - reuse an already-open document and then do not close it;
  - group tests that share a model into one fixture. Keep models small, repo-bundled, per Revit year.
- **Mutations**: wrap in a `Transaction` and roll back (or assert inside and never commit). A
  `Document` field trips analyzer NUnit1032 (wants `Dispose()`); `Close(false)` is the correct
  lifecycle call, so suppress it with a justified pragma.
- **Paths**: resolve repo-relative fixture paths from `[CallerFilePath]`, not the assembly folder.
  WHY: the console shadow-copies the test assembly outside the repo.
- **JSON**: use the library Revit preloads (Newtonsoft on 2024). A newer System.Text.Json kills the
  fixture mid-run with `API_ERROR: Assembly version conflict` in the journal while the runner exits 0.
- **Statics** in the add-in survive across runs in one Revit session. `InvalidCastException`,
  `MissingMethodException` or behaviour contradicting the code on disk: ask the human to restart
  Revit, rerun once clean, then debug.
- **No blocking harness calls from a test**: never send a pipe or HTTP `run` to the RvtDevHarness
  from inside a test (the test holds the UI thread the run needs: guaranteed timeout). A pipe
  existence check or `GET /ping` is safe.
- **Measurements**: the adapter does not put `TestContext` output in the TRX; write timings to a
  fixed file. For perf: one untimed warm-up, then the minimum of several timed runs.

## Dev logs the agent can read

The file contract (what the agent relies on, whatever writes it):
- Dev-only, behind `#if DEBUG`, isolated in one class: a human `.log` and a CLEF `.clef` (one JSON
  object per line), at fixed file names, opened with shared read/write access (Revit holds them
  open while scripts read them).
- Every event carries a per-session RunId (short GUID) and Session (PID); the folder is overridable
  by an environment variable, defaulting into the repo.

How to write it: by hand with the BCL, or optionally with Serilog (`shared:true` sinks). Serilog is a
dependency like any other and is subject to the `revit-csharp-addin` skill's dependency rules
(another add-in may preload an old Serilog); check them before adding it.
- Read with a filter on the runner's timestamp marker. CLEF omits `@l` at Information level, so
  error filters must account for it.
- Never truncate or delete the log files from scripts. A 0-byte listing is NTFS metadata lag while
  Revit holds the file: read the file.
- With Serilog, never call `Log.CloseAndFlush()` from a test: it kills the logger for the rest of the
  session (by hand: never close the shared writer from a test). To
  prove a log path works, write a GUID marker and grep for it.

## Adapter configuration keys

| Key | Behaviour |
|---|---|
| `NUnit.Version` | which Revit year runs the tests (assembly metadata) |
| `NUnit.Close` | default `false`: Revit stays open between runs (wanted; set nothing) |
| `NUnit.Open` | `true` forces a fresh Revit per run (avoid) |
| `NUnit.Timeout` | minutes, default 10 |
| `NUnit.Language` | `"ENU /viewer"` auto-dismisses dialogs (last resort) |

Environment overrides `RICAUN_REVITTEST_TESTADAPTER_*` and `.runsettings` are supported. No key
opens a specific `.rvt`.

## What these tests do not cover

UI-layer code: ribbon handlers, modeless dialogs, `IExternalEventHandler` plumbing. When a change
touches it, say so and list the manual checks for the human; never imply test coverage.

## Live-model TDD without a test project

With the `rvtharness` loop: arrange with a gated `eval --transaction`, act with `reload-run`, assert
with a read-only `query`, tear down with a second `eval` or ask the human to Undo. See the
`rvtharness` skill.

## Failure triage

| Symptom | Cause and action |
|---|---|
| Runner exits 2 in seconds | No Revit. Ask the human to start it and approve dialogs. |
| Runner exits 3 in seconds | Revit without the listener (session predates the manifest, or the deploy folder was wiped). Manifest healed; the human closes and reopens Revit. |
| Startup dialog "Failed to initialize the add-in ricaun.RevitTest.Application ... does not exist" | A manifest points at a missing DLL. Run the ensure-script; the human restarts Revit. |
| Every test "RevitTest: Timeout" in ~ms | Revit parked on the security dialog. The human clicks "Always Load". |
| TRX total lower than expected, exit 0 | A fixture died mid-run: read the journal for `API_ERROR: Assembly version conflict`; fix, then the human restarts Revit (leaked document). |
| `InvalidCastException` / `MissingMethodException` | Stale assemblies. The human restarts Revit; rerun clean before debugging. |
| Crash, or logs stop mid-run | Read the newest Revit journal; the last ~50 lines usually name the failing operation. |
| Run hangs, no output | Probably a modal dialog in Revit. Tell the human; do not wait silently. |
| Build fails MSB3027 | A deploy step ignores `SkipAddinDeploy` while Revit is open. |
| "No suitable constructor" / null context | Context-injection signature mismatch. |
| Log file shows 0 bytes | NTFS metadata lag; read the file. |

## Adopting in a new repo

1. In-Revit test project: `ricaun.RevitTest.TestAdapter` + NUnit, engine sources link-compiled,
   `NUnit.Version` in one infrastructure file.
2. Revit-free unit-test project.
3. Vendored listener DLL (version = TestAdapter) + ensure-script (permanent manifest, bundle
   cleanup, version check).
4. Runner script: preflight 2/3, timestamp marker, skip-deploy build, fixed TRX paths, journal
   pointer, post-run self-heal. Point `hotreload.json` `testRunner` at it.
5. Dev logs per the file contract above (`#if DEBUG`, `.log` + `.clef`, RunId + Session, shared
   access); Serilog only if the dependency rules allow it.
6. A model-fixture base class if tests need documents.
7. Record this repo's concrete paths and script names in its own docs so the next session starts warm.
