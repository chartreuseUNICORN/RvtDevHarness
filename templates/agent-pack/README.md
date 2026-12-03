# Revit agent pack

Claude Code skills and agent profiles for a repo that develops Revit add-ins in C# (net48 for Revit
2023/2024, net8 for 2025/2026, net10 for 2027) and/or pyRevit Python (IronPython 2.7, IronPython 3.4, CPython 3), and
drives a live, human-owned Revit through the RvtDevHarness MCP server or the `rvtharness` CLI.

The pack is plain files. Nothing here installs itself: you copy what you want into the consumer repo.
The folder names have no leading dots on purpose, so Claude Code in the harness repo itself never loads
them.

Placeholders: `<harness-repo>` is your RvtDevHarness clone; `<repo>` is the add-in repo receiving the
pack.

## Prerequisites

1. `<harness-repo>` cloned and built (the CLI and the shim), per `<harness-repo>\templates\README.md`.
2. The shim installed with **Revit closed** (`rvtharness install-shim`), then the human starts Revit
   once and approves the add-in security dialog.
3. `<repo>` adopted per `<harness-repo>\templates\README.md`: a `hotreload.json`, and the MCP server
   set up (`rvtharness install-mcp --repo <repo> --write-mcp-json`, plus `<repo>` added to
   `allowedRepos` in the harness's `mcp.json` by hand, as that README describes).
4. Python 3 on the target machine, to generate the `revit-api` reference files (below).

## Files

| Path | Purpose |
|---|---|
| `README.md` | This index: what each file is, where to copy it, prerequisites. |
| `ATTRIBUTION.md` | Every adapted or copied source: URL, commit, license, copyright, which pack file uses it. |
| `LICENSES\Apache-2.0.txt` | The Apache License 2.0 text, required with the Apache-2.0-derived file. |
| `LICENSES\MIT-notices.md` | The full copyright and permission notice of every MIT source. |
| `skills\rvtharness\SKILL.md` | The live-session loop from the consumer side: build, hot-load, run, query, eval, preview, gates; owns the exit codes and the dialog rule. |
| `skills\rvtharness\references\mcp.md` | The harness over MCP: tools, result envelope, size and time limits, client wiring. |
| `skills\rvtharness\references\troubleshooting.md` | Symptom-to-action table for when an exit code's reaction did not resolve the problem. |
| `skills\revit-api\SKILL.md` | Revit API facts and pitfalls; check member names here before writing `Autodesk.Revit.*` code. |
| `skills\revit-api\gotchas\collectors.md` | `FilteredElementCollector` and enumerating systems. |
| `skills\revit-api\gotchas\directcontext3d.md` | DirectContext3D transient overlay graphics. |
| `skills\revit-api\gotchas\elementid.md` | `ElementId` identity and 64-bit ids (`Value` versus `IntegerValue`). |
| `skills\revit-api\gotchas\events-threading.md` | Events, `ExternalEvent`, `Idling`, modeless UI, `PostCommand`, failures and dialogs. |
| `skills\revit-api\gotchas\families.md` | Family documents, form creation, materials, loading families, constructors the index omits. |
| `skills\revit-api\gotchas\geometry.md` | Curves, planes, solids, triangulation. |
| `skills\revit-api\gotchas\mep.md` | Connectors and piping, duct and electrical systems. |
| `skills\revit-api\gotchas\parameters-units.md` | Parameters, units, `ForgeTypeId`, family and shared parameters. |
| `skills\revit-api\gotchas\performance.md` | Large models and timing claims. |
| `skills\revit-api\gotchas\transactions.md` | Transactions, sub-transactions, groups, dry runs, failure handling. |
| `skills\revit-api\gotchas\ui-ribbon.md` | Ribbon buttons, dockable panes, WPF. |
| `skills\revit-api\gotchas\worksharing-save.md` | Save/sync events, workshared files, closing documents. |
| `skills\revit-api\scripts\generate-api-reference.py` | Generates the API reference files on the target machine from its installed Revit (MIT). |
| `skills\revit-csharp-addin\SKILL.md` | Building and loading C# add-ins: net48 vs net8, build configurations, dependencies, manifests. |
| `skills\revit-csharp-addin\references\project-setup.md` | The csproj, configurations, reference packages, manifests and deployment in detail. |
| `skills\revit-csharp-addin\references\loading-and-dependencies.md` | Assembly loading and dependency conflicts on net48 and net8; reading the Revit journal. |
| `skills\revit-csharp-addin\references\versions.md` | Revit 2023-2027 differences and the `#if` guidance. |
| `skills\revit-csharp-addin\references\windows-dotnet-traps.md` | Non-Revit Windows and .NET traps: regex anchors, PowerShell, NUnit on net8, JSON escaping. |
| `skills\revit-test\SKILL.md` | In-Revit tests (ricaun.RevitTest, NUnit): structure, running, dev logs, failure triage. |
| `skills\pyrevit\SKILL.md` | pyRevit scripts and the pyRevit API, by engine. |
| `skills\pyrevit\engines.md` | IronPython 2.7 vs IronPython 3.4 vs CPython 3: what each engine supports. |
| `skills\pyrevit\api.md` | Exact pyRevit API member names (`revit`, `forms`, `script`, `HOST_APP`, output, config). |
| `skills\pyrevit\hooks.md` | pyRevit hook scripts, and why the routes server and agent runtime stay off. |
| `skills\python-dev\SKILL.md` | General CPython development (outside Revit); defers Revit-hosted Python to `pyrevit`. |
| `skills\python-dev\review.md` | Severity-tiered Python review checklist and finding format. |
| `skills\git-workflow\SKILL.md` | Git rules: commit only when asked, branch first, shared-tree prohibitions, PR body, bisect, reflog. |
| `skills\verify-before-done\SKILL.md` | Definition of done, the claim-to-evidence gate, and acting on review findings. |
| `agents\revit-addin-developer.md` | Implements C# Revit add-in features and fixes through the harness loop. |
| `agents\pyrevit-developer.md` | Implements pyRevit Python scripts and extensions. |
| `agents\code-reviewer.md` | Read-only reviewer (opus): repo rules, safety rails, Revit API; reports at 80%+ confidence, rail and CLAUDE.md violations always. |
| `agents\debugger.md` | Root-causes a reproducible failure; proposes a fix; never edits; never touches the Revit process. |
| `hooks\git-guardrails\README.md` | How a human may enable the optional git hook, what it blocks and what it does not cover. |
| `hooks\git-guardrails\block-dangerous-git.ps1` | `PreToolUse` hook refusing the destructive subset of the shared-tree git commands, force pushes, remote ref deletes (including `--mirror`/`--prune`), every forced branch operation (`-D`, `-M`, `-C`, `-f`), `rebase -i`. Inert until a human wires it in. |

Copy each skill folder whole: `SKILL.md` links to the files next to it.

## Copying the pack into `<repo>`

### 1. Check for name collisions first

Claude Code resolves same-named skills and agents by location, and the two kinds go opposite ways:

- **Skills:** a personal skill (`~\.claude\skills\<name>\`) overrides a project skill
  (`<repo>\.claude\skills\<name>\`). A personal `revit-api` would silently replace the pack's.
- **Agents:** a project agent (`<repo>\.claude\agents\`) overrides a personal one
  (`~\.claude\agents\`), so the pack's agent wins over yours.

Run this before copying. It lists every existing skill folder or agent file with a pack name, in your
personal folders and in `<repo>`:

```powershell
$pack = '<harness-repo>\templates\agent-pack'
$repo = '<repo>'
$skills = (Get-ChildItem "$pack\skills" -Directory).Name
$agents = (Get-ChildItem "$pack\agents" -File).BaseName
foreach ($n in $skills) {
    foreach ($p in "$HOME\.claude\skills\$n", "$repo\.claude\skills\$n") { if (Test-Path $p) { "skill exists: $p" } }
}
foreach ($n in $agents) {
    foreach ($p in "$HOME\.claude\agents\$n.md", "$repo\.claude\agents\$n.md") { if (Test-Path $p) { "agent exists: $p" } }
}
```

For each hit, before copying:

- **Personal skill with a pack name:** rename the pack copy: its folder, the `name:` in its
  `SKILL.md`, then every place the pack mentions that skill name (other skills, and the `skills:`
  lists in the agent profiles). This is the default remedy.
  Untested alternative: hide the personal one for `<repo>` with `skillOverrides`, for example
  `{ "skillOverrides": { "revit-api": "off" } }`. The `/skills` menu writes this setting to
  `<repo>\.claude\settings.local.json`. `skillOverrides` matches by skill name only, so it may hide
  the pack copy too. Afterwards, `/skills` must still list the pack copy and a subagent's `skills:`
  preload of that name must still work; if either fails, remove the override and rename.
- **Personal agent with a pack name:** the pack's project copy will win in `<repo>`; rename one of
  them if you still want yours there.
- **Same name already in `<repo>`:** compare the two and merge by hand; the copy below would
  overwrite it.

### 2. Copy

Run only after the check printed nothing for the names you copy, or you resolved each hit.
`Copy-Item` replaces a same-named file without asking.

```powershell
$pack = '<harness-repo>\templates\agent-pack'
$repo = '<repo>'
New-Item -ItemType Directory "$repo\.claude\skills", "$repo\.claude\agents" -ErrorAction SilentlyContinue | Out-Null
Copy-Item "$pack\skills\*" "$repo\.claude\skills\" -Recurse
Copy-Item "$pack\agents\*" "$repo\.claude\agents\"
```

- Skills go to `<repo>\.claude\skills\<name>\`, agents to `<repo>\.claude\agents\`. Copy only the ones
  you want; for example, a C#-only repo can skip `pyrevit`, `python-dev` and `pyrevit-developer.md`
  (then remove `pyrevit` from any profile's `skills:` list you keep).
- `hooks\` is optional and is **not** copied by the commands above. Enabling the hook changes what the
  agent may run, so it is the human's decision; see `hooks\git-guardrails\README.md`.
- Keep `ATTRIBUTION.md` and the `LICENSES\` folder with the copied files (for example as
  `<repo>\.claude\agent-pack-licenses\ATTRIBUTION.md` and `<repo>\.claude\agent-pack-licenses\LICENSES\`):
  the MIT and Apache-2.0 sources they list require their notices and license text to travel with the
  adapted text.

## Generate the revit-api references on the target machine

The `revit-api` skill's API reference files are not in the pack: they are generated from the Revit
installed on the machine that uses them, so they match that machine's Revit versions. After copying,
run `skills\revit-api\scripts\generate-api-reference.py` as the `revit-api` skill's `SKILL.md`
describes, and re-run it after installing a new Revit version.

## Suggested `CLAUDE.md` snippet for `<repo>`

Adjust the build configurations and paths to the repo, then paste:

```markdown
## Revit add-in development

Load the skills by name before the matching work: `rvtharness` (any live-Revit action), `revit-api`
(before writing or reviewing any Autodesk.Revit.* call), `revit-csharp-addin` (build, load,
dependencies, net48 vs net8), `revit-test` (in-Revit tests), `pyrevit` (pyRevit scripts),
`python-dev` (CPython outside Revit), `git-workflow` (any git beyond status/log/diff),
`verify-before-done` (before any "done", commit or PR).

Safety rails (never weaken):
- The human owns Revit: the agent never starts, kills or restarts it, and never attaches a debugger,
  dump tool or profiler to it.
- Exit 8 = transaction gate closed: ask the human to open the gate on the RvtDevHarness ribbon (see the `rvtharness` skill); never retry. Exit 10 = session
  token refused: tell the human.
- Never call Save, SaveAs or SynchronizeWithCentral.
- No modal dialog (TaskDialog, MessageBox, pyRevit forms.alert, modal WPF) on any path an agent runs.
  Only a pyRevit button that the human clicks may show one, and only if the human asked for it.
- Commit only when the human asks; never on main; branch first.

Definition of done: every target framework builds, the relevant tests pass, and the behaviour was
observed through revit_query or listed for the human to check.
```
