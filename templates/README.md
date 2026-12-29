# Adopting RvtDevHarness in your add-in repo

This guide wires the RvtDevHarness hot-reload loop into a Revit add-in repository so an LLM agent
(or you) can **edit → compile → hot-reload → execute** commands and run tests against a *live,
human-owned* Revit session — with **no Revit restart** on impl-DLL rebuilds and **no security-dialog
re-prompt**. It is the concrete, copy-this-into-your-repo companion to the design doc's phased
adoption checklist (`revit-hot-reload-design.md` §17).

Everything here targets **the code as it exists now**. Verify each flag against
`src\RvtDevHarness.Cli\Commands\*.cs` if you are extending the CLI.

---

## What you get: the agent dev loop

Once adopted, the loop for one command (say `hello`) is:

```
rvtharness status            # is a Revit session up with the shim pipe? which version(s)?
# ...edit HelloCommand.Execute in source...
rvtharness reload-run hello  # build (SkipAddinDeploy) -> hot-load -> Execute -> print result -> canary gate
rvtharness logs --since-run  # what the shim/impl logged during that run
rvtharness test              # delegate to your repo's test runner
```

`reload-run` is the core verb: it rebuilds the impl, streams the fresh DLL into the running Revit
process over a named pipe, invokes `IExternalCommand.Execute` on the UI thread, returns the result
payload, and then **gates on a freshness canary** (the stamp baked into the just-built DLL must
match the stamp in the run payload — otherwise you get exit 6, "stale impl load", instead of a
phantom-green result).

---

## Prerequisites (once per machine)

1. **The RvtDevHarness repo is cloned and built** somewhere on this machine, and `rvtharness`
   (the net8 CLI, `src\RvtDevHarness.Cli`) is on your `PATH`: run `scripts\install-cli.ps1` once from the
   harness repo, then fully restart VS Code and any terminals. See the harness repo's `CONNECTIONS.md`
   ("Put `rvtharness` on PATH") for why a PATH entry, not a PowerShell alias, is what agents need.
2. **The shim is installed once per Revit version**, with Revit **closed**, from the harness repo:

   ```
   rvtharness install-shim --revit-version 2024
   ```

   This deploys the shim to `%LOCALAPPDATA%\RvtDevHarness\shim\2024\` and writes a fixed-AddInId
   manifest to `%APPDATA%\Autodesk\Revit\Addins\2024\RvtDevHarness.Shim.addin`. The shim is
   **machine-wide and repo-agnostic** — one install serves every consumer repo. Then the **human**
   starts Revit and approves the security dialog **once** ("Always Load"). Repeat per Revit version
   you target (`--revit-version 2025`, etc.).

   > The shim is the only never-reloadable component. You install it rarely; after that the agent
   > rebuilds and hot-loads your impl DLL all day with no further dialogs (see *Security dialog*
   > under Session ownership).

---

## Phase 1 — manifest-free test loop (no harness components required)

This restores the *test* loop first and is independent of the pipe/shim. From design §3, §17.

1. **Stop deploying your impl add-in's `.addin` manifest on dev machines.** Your test project's
   `ProjectReference` carries the impl into the test output; the ricaun listener's warm per-run
   reload pulls the freshly built impl with it. The impl no longer needs to be a startup add-in for
   the test loop. *Observable: the test build output contains the freshly built impl DLL.*
2. **Add the freshness canary.** Copy `templates\HotReload.targets` into your repo and import it
   from every impl csproj that participates in hot-reload:

   ```xml
   <Import Project="..\..\templates\HotReload.targets" />
   ```

   It stamps an `AssemblyMetadata("RvtHarness.BuildStamp", …)` attribute **and** a sidecar
   `<TargetName>.stamp.json` next to the DLL on every build, from one shared property so the two can
   never disagree. Add an always-run test that asserts the attribute matches the sidecar.
   *Observable: two builds → the sidecar changes; the canary test fails on a stale load.*
3. **Honor `-p:SkipAddinDeploy=true` in every deploy mechanism.** The harness always builds with
   this flag so a test-loop build never overwrites a DLL an open Revit session holds locked
   (MSB3027). If your csproj has any copy/deploy target, gate it on this property.
   *Observable: a test-loop build with Revit open does not throw MSB3027.*
4. **Move `OnStartup`-relied test state into `[OneTimeSetUp]`.** The impl no longer runs a startup
   path in the test loop. *Observable: tests green without the impl startup path.*

## Phase 2 — shim + pipe trigger

5. **Install the shim** (see Prerequisites) and confirm the session. *Observable:
   `rvtharness status` → exit 0 and the session shows `canConstructCommandData=True`.*
6. **Author `hotreload.json`** at your repo root (see next section). *Observable:
   `rvtharness config --validate` → exit 0.*
7. **Add the shim preflight.** Copy `templates\ensure-rvtharness-shim.ps1` into your `scripts\` and
   call it at the top of your dev-loop scripts (it VERIFIES the shim is installed, never installs —
   see *Shim preflight* below).
8. **Edit a command, then `rvtharness reload-run <name>`.** *Observable: changed behavior in the
   payload, NO restart, NO security dialog.*
9. **`rvtharness test`.** *Observable: delegates to your repo's `testRunner`; exit code passed
   through (2/3 with Revit closed).*
10. **Add a project-level skill** recording this repo's concrete wiring (paths, script names,
    command list) so the next agent session starts warm.

---

## Authoring `hotreload.json`

Copy `templates\hotreload.sample.json` to your repo root as `hotreload.json` and fill it in. The CLI
searches for it from the current directory upward and **re-reads it on every invocation**.

```json
{
  "version": 1,
  "revitVersion": "2024",
  "commands": {
    "hello": {
      "assemblyPath": "path/to/YourAddin/bin/{configuration}/{tfm}/YourAddin.dll",
      "fullClassName": "YourAddin.HelloCommand",
      "project": "path/to/YourAddin/YourAddin.csproj",
      "configuration": "Debug R{rv}"
    }
  },
  "lastRun": "hello",
  "testRunner": "scripts/run-revit-tests.ps1",
  "logs": {
    "clef": "logs/dev/addin.clef",
    "marker": "logs/dev/last-run-start.txt"
  }
}
```

### Field-by-field

| Field | Role |
|---|---|
| `version` | Config schema version (currently `1`). |
| `revitVersion` | Default Revit year (e.g. `"2024"`). Drives token expansion when no `--revit-version` flag / discovered session overrides it. |
| `commands.<name>` | A short name the agent runs (`rvtharness run hello`). |
| `commands.<name>.assemblyPath` | Path to the built impl DLL to hot-load, **relative to the config file**. May contain `{…}` tokens. |
| `commands.<name>.fullClassName` | The `IExternalCommand` (or duck-typed `Execute(UIApplication)`) type to invoke. |
| `commands.<name>.project` | The csproj `build`/`reload-run` compile (relative to the config file). |
| `commands.<name>.configuration` | The `dotnet build -c` Configuration. May contain tokens (typically `Debug R{rv}`). |
| `lastRun` | Default command for a name-less `rvtharness run` (also written to `%LOCALAPPDATA%\RvtDevHarness\last-run.json` on each run so the shim's "Re-run last" ribbon button works). |
| `testRunner` | Script (relative to the config file) that `rvtharness test` delegates to. |
| `logs.clef` | CLEF log file `rvtharness logs` reads by default (relative to the config file). |
| `logs.marker` | File whose mtime marks "this run started" for `logs --since-run` (relative to the config file). |

### Core

Your repo needs **no** `core` entry. The harness core (`RvtDevHarness.Core.dll`) is the hot-loadable
half of the harness itself — op routing and response shaping — and `install-shim` puts the default one
next to the shim, where the shim loads it at Revit start. Only the RvtDevHarness repo defines a top-level
`core` entry in its `hotreload.json` (pointing at its own `src/RvtDevHarness.Core` project), because only
that repo develops the core. In a repo that has one, `rvtharness reload-core` rebuilds the core and
hot-swaps it into the running Revit in seconds — no restart, no security dialog, no ribbon click —
with the same freshness canary `reload-run` uses. In a repo that has none, `rvtharness reload-core`
just reports which installed core that Revit is running and exits 0.

### The token scheme (`{revitVersion}` / `{rv}` / `{tfm}` / `{configuration}`)

One command entry serves **every** supported Revit year by templating the build coordinates. Tokens
are expanded by `RvtDevHarness.Protocol.RevitVersionMap` for the *effective* Revit version (the
`--revit-version` flag, else the discovered session's version, else `revitVersion` from config):

| Token | Expands to | Example (2024) | Example (2025) |
|---|---|---|---|
| `{revitVersion}` | the year string | `2024` | `2025` |
| `{rv}` | last two digits | `24` | `25` |
| `{tfm}` | target framework moniker | `net48` | `net8.0-windows` |
| `{configuration}` | the entry's **own** expanded `configuration` (only valid inside `assemblyPath`) | `Debug R24` | `Debug R25` |

`{tfm}` is `net10.0-windows` for 2027.

Accepted year range: **2019–2099**; supported and tested: **2023–2027** (2027 build + unit tests
only). TFM by year: `≤2024` → `net48`, `2025`-`2026` → `net8.0-windows`, `≥2027` → `net10.0-windows`. An unknown
token, or a version that is not a 4-digit year, is left untouched so the CLI can report it rather
than silently mis-resolving.

**Worked expansion** of the sample entry above:

```
configuration:  "Debug R{rv}"
assemblyPath:   "path/to/YourAddin/bin/{configuration}/{tfm}/YourAddin.dll"
```

- **Revit 2024** → `configuration` = `Debug R24`; `assemblyPath` =
  `path/to/YourAddin/bin/Debug R24/net48/YourAddin.dll`
- **Revit 2025** → `configuration` = `Debug R25`; `assemblyPath` =
  `path/to/YourAddin/bin/Debug R25/net8.0-windows/YourAddin.dll`
- **Revit 2027** → `configuration` = `Debug R27`; `assemblyPath` =
  `path/to/YourAddin/bin/Debug R27/net10.0-windows/YourAddin.dll`

(Note `{configuration}` in `assemblyPath` expands to the **already-expanded** `configuration` value,
so the two stay in lockstep — see the sample `hotreload.json` in this repo's root for a live
multi-command example.)

### Impl csproj requirements

Model your hot-loadable csproj on `samples\RvtDevHarness.SampleAddin\RvtDevHarness.SampleAddin.csproj`:

- **Multi-Configuration**: `Debug R23`, `Debug R24` (net48) / `Debug R25`, `Debug R26` (net8.0-windows) / `Debug R27` (net10.0-windows), derived
  `RevitVersion` per Configuration.
- **`EnableDynamicLoading=true`** on the net8 (2025+) variants — this makes the build emit the
  `.deps.json` the ALC's `AssemblyDependencyResolver` needs.
- **Import `HotReload.targets`** (the canary).
- **Pin `Nice3point.Revit.Api.*` to `<year>.0.*`** (the *lowest* point release) at
  `ExcludeAssets=runtime` — compiling against the oldest point-release surface keeps you a subset of
  every installed point release and avoids the live `RevitAPI <a> vs preloaded <b>` conflict class.
- **No `.addin` manifest, no `ProjectReference` to a shared contracts assembly** — the impl depends
  only on Revit API + BCL so its types unify across the hot-reload boundary (design §12). It is
  never manifest-loaded; only the shim hot-loads it.

---

## Shim preflight (`ensure-rvtharness-shim.ps1`)

Copy `templates\ensure-rvtharness-shim.ps1` into your `scripts\` and call it before your run/reload
steps:

```powershell
& "$PSScriptRoot\ensure-rvtharness-shim.ps1"   # -RevitVersion defaults from hotreload.json
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
```

It **verifies** that `%LOCALAPPDATA%\RvtDevHarness\shim\<V>\RvtDevHarness.Shim.dll` exists and that
the `%APPDATA%\…\Addins\<V>\RvtDevHarness.Shim.addin` manifest points at that DLL — exit 0 with a
one-line OK, or exit 1 with the exact fix steps. It is **read-only by design**: a consumer repo must
never silently redeploy the shared machine-wide shim another repo's live session may hold loaded.
Installing is `rvtharness install-shim`'s job, run once with Revit closed.

---

## Session ownership (who does what)

The harness preserves the `revit-test` skill's contract (design §1):

- **The human owns Revit startup and security-dialog approval.** The human starts Revit and clicks
  "Always Load" once when the shim is (re)installed.
- **The agent never starts or kills the Revit process.** It discovers running sessions
  (`rvtharness status`), routes work to them, and reports; it does not launch or terminate Revit.
- **Impl rebuilds are dynamic loads → no re-prompt.** The shim loads your impl via
  `LoadFile`/`LoadFromStream`, not via a manifest, so rebuilding it does **not** re-trigger the
  unsigned-add-in security dialog. Only a *shim* redeploy (a new manifest-loaded DLL hash) re-prompts
  — and the shim rebuilds rarely. (Observed product behavior, not an Autodesk guarantee — design §14.)

---

## Restart-required list (design §11)

These changes can **never** hot-reload; the agent must **stop and ask the human to restart Revit**
after touching any of them:

- The **shim itself** (any change to `RvtDevHarness.Shim`).
- The **pipe listener** and the long-lived `ExternalEventHandler`/`ExternalEvent` created at
  `OnStartup`.
- Any **`.addin` manifest** (shim or the ricaun test listener).
- Any **`IExternalApplication` startup work**: ribbon, dockable panes, `IUpdater`s, long-lived event
  subscriptions.
- The **ricaun listener / TestAdapter** version.

Everything else — your `IExternalCommand.Execute` bodies, helper types, business logic in the impl
DLL — hot-reloads with no restart. Impl-DLL staleness (did the reload actually take?) is a *separate*
axis, caught by the canary (exit 6), not by the restart list.

---

## Coding rules for hot-loaded commands (design §10)

A hot-loaded command runs inside a per-invocation load context that is discarded after `Execute`.
Anything that outlives `Execute` leaks (net48: for the session; .NET 8: pins the collectible ALC →
`alcLeaks`) or keeps stale code alive. Enforce in review:

- [ ] **Nothing outlives `Execute`.** No static/singleton caches of instances, delegates, or loaded
      types. Value/string data is fine; object references handed to session-lived objects are not.
- [ ] **No long-lived `ExternalEvent`s, `IUpdater`s, `DockablePane`s, or event subscriptions** from
      hot-loaded code — those belong to the shim's `OnStartup`. Creating one here pins the context.
- [ ] **Never hand `this` (or any instance from the loaded assembly) to anything that outlives the
      call** — ribbon buttons, timers, Revit events, static registries. That reference pins the ALC.
- [ ] **Avoid Serilog in hot-loaded code, or match the session's version.** A hot-loaded Serilog
      defers to whatever another add-in preloaded — possibly an ancient version; a newer one fails to
      unify. Log via your own means, or tolerate the oldest Serilog you may meet.
- [ ] **Use the Revit-preloaded JSON library** (Newtonsoft on Revit 2024), never a `System.Text.Json`
      bound into the command — that is the `Assembly version conflict` failure class.
- [ ] **Own your null-document safety.** The shim's ribbon button is always-available; a hot-loaded
      command that runs with no document open must guard for it.

---

## Exit codes (`RvtDevHarness.Protocol.ExitCodes`)

| Code | Meaning |
|---|---|
| **0** | ok |
| **1** | failure (build / test / command threw) |
| **2** | no Revit running |
| **3** | Revit running but no shim pipe (shim not loaded) |
| **4** | shim stale (rebuilt/redeployed since Revit started → human restarts Revit) |
| **5** | busy / `ExternalEvent` timeout (Revit likely parked on a modal dialog) |
| **6** | stale impl load (freshness-canary mismatch) |
| **7** | usage / config error, or ambiguous session (multiple sessions → `rvtharness sessions`, then pass `--session`) |
| **8** | transaction gate closed (a human must click the RvtDevHarness ribbon gate toggle; it reads 'Gate CLOSED' and one click opens it) |
| **9** | core contract mismatch (reinstall the shim) |
| **10** | unauthorized: session token missing or rejected - update the CLI and shim together |

---

## Troubleshooting

| Symptom / exit | What it means | What to do |
|---|---|---|
| exit **2** | No Revit process found. | Ask the human to start Revit. The agent never launches it. |
| exit **3** | Revit is up but exposes no `rvtharness.<pid>` pipe — the shim did not load. | Confirm the shim is installed (`ensure-rvtharness-shim.ps1`); the human must have started Revit *after* install and approved the dialog. Check `rvtharness logs` (falls back to the shim's own CLEF). |
| exit **4** | The deployed shim was rebuilt/redeployed since this Revit session started. | Human restarts Revit. (On net48 this is normally unreachable — `install-shim` refuses to redeploy while Revit runs and the files are locked anyway.) |
| exit **5** | The pipe was busy, or the request timed out — usually Revit is parked on a **modal dialog** (including the very security dialog on a fresh shim). | Ask the human to clear the modal, then re-run. The next request runs clean once the modal closes. |
| exit **6** | The loaded assembly's stamp does not match the just-built sidecar — the hot-reload did **not** take. | Rebuild; check that `HotReload.targets` is imported by the impl csproj and that `assemblyPath` resolves to the DLL you actually build. |
| exit **7** | Bad usage / invalid `hotreload.json`, or **multiple** Revit sessions matched with no way to choose. | `rvtharness config --validate`; for ambiguous sessions pass `--session <id>` from `rvtharness sessions` (or `--revit-version V` when versions differ). |
| exit **10** | The shim rejected the session token: the CLI and the installed shim are different builds, or Revit was not restarted after `install-shim`. | Human: `rvtharness install-shim` with Revit closed, then restart Revit. Never print the token. |
| Ambiguous session with 2024 **and** 2025 open | No-flag `run` refuses on purpose. | `rvtharness run hello --revit-version 2024` (or `--session <id>`) routes the same tokenized command to the chosen session. |
| `alcLeaks` in the payload > 0 (net8) | The just-unloaded collectible ALC was still alive when counted. | **Watch for growth, not the absolute value.** A steady `alcLeaks: 1` across many runs is healthy (a Debug JIT artifact — the count is taken while the handler's own frame still pins the context). A *climbing* number means hot-loaded code pinned its context — audit against the §10 checklist. |
| In-Revit tests can't find repo-relative fixtures | The ricaun console runs the test assembly from a **shadow-copy** location outside your repo, so "walk up from the assembly dir to find the repo root" fails in-Revit. | Resolve repo-relative fixtures from a `[CallerFilePath]`-baked source path (valid because the test DLL is always built locally); keep the assembly-dir walk-up only as a fallback. |

---

## MCP (optional)

To let an MCP client (Claude Code, Claude Desktop) drive the harness from this repo, the simplest wiring
is a **user-scope** registration, done once per machine; it covers every repo. See the harness repo's
`CONNECTIONS.md` ("Use from any repo") for the `claude mcp add --scope user rvtharness ...` command.
`RvtDevHarness.Mcp.exe` must already be deployed to `%LOCALAPPDATA%\RvtDevHarness\mcp\` (`install-mcp`,
run from the RvtDevHarness repo).

With that alone, `harness_sessions`, `harness_status`, `revit_query`, `revit_eval`, `revit_preview`,
`revit_preview_clear`, the `revit_doc_*` tools and `harness_logs` work from this repo.
**Do not add this repo to `allowedRepos` or change `repo` in
`%LOCALAPPDATA%\RvtDevHarness\mcp.json` just to connect**: the client bridge never checks either key.

Only if you want `harness_build`, `revit_run`, `harness_test` and `harness_config` to use **this** repo's
`hotreload.json`:
set the top-level `"repo"` key in `mcp.json` to this repo's full path, add the same path to
`"allowedRepos"` by hand (`install-mcp` does not do this for you), and restart Revit once. The
ribbon-launched server takes its repo only from that key and checks it against `allowedRepos` once at
startup, so the server then serves this repo instead of the previous one. See the harness repo's
`.claude\skills\rvtharness\SKILL.md` ("MCP" section) for the exact rules (no reparse points,
fully-qualified paths only). No MCP tool takes a `repo` argument.

To commit a project-scope entry instead, run `rvtharness install-mcp --config-only --write-mcp-json` from
this repo's root (from elsewhere, add the full path of the `.mcp.json` file, not the folder).
The written `.mcp.json` entry is portable (`${LOCALAPPDATA}`, `${CLAUDE_PROJECT_DIR:-.}`) and can be committed; the `claude mcp add ...`
command it prints and the Claude Desktop config entry use absolute, machine-specific paths and are not
meant to be committed. To also redeploy the exe, run `install-mcp` from the RvtDevHarness repo without
`--config-only` (refused while any bridge is running). See the harness repo's
`CONNECTIONS.md` and design doc §20 for the tool surface, ribbon labels, and Claude Desktop wiring.

## References

- **Design doc** (authoritative architecture, session-ownership, exit codes, live-verification logs):
  `C:\Users\mattycakes\.claude\docs\revit-hot-reload-design.md`.
- **CLI source of truth** (verify flags here): `src\RvtDevHarness.Cli\Commands\*.cs`.
- **Sample impl** (a hot-loadable csproj + commands): `samples\RvtDevHarness.SampleAddin\`.
- **Templates**: `templates\hotreload.sample.json`, `templates\HotReload.targets`,
  `templates\ensure-rvtharness-shim.ps1`.
