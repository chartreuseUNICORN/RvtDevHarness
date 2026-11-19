# Agent pack spec (shared contract for all pack authors)

Goal: a portable set of Claude Code skills and agent profiles, committed under
`templates\agent-pack\`, that a developer copies into a Revit add-in repo on ANOTHER machine.
That repo's agent develops Revit add-ins in C# (net48 for Revit 2024, net8 for Revit 2025+)
and/or pyRevit Python (IronPython 2.7, IronPython 3.4, CPython 3), and drives a live Revit
through the RvtDevHarness MCP server / `rvtharness` CLI. The pack only has to exist in the repo:
no install script and no tooling.

## Layout (exact; no leading dots, so Claude Code in THIS repo never auto-loads the pack)

```
templates\agent-pack\
  README.md                         what each file is, where to copy it (<consumer>\.claude\skills|agents\), prerequisites
  ATTRIBUTION.md                    every adapted public source: URL, commit SHA, license, what was taken
  skills\
    rvtharness\SKILL.md             consumer-side harness loop (author A)
    revit-api\SKILL.md              + gotchas\<topic>.md + scripts\generate-api-reference.py (author A)
    revit-csharp-addin\SKILL.md     + references as needed (author A)
    revit-test\SKILL.md             (author A)
    pyrevit\SKILL.md                + engines.md + references as needed (author B)
    python-dev\SKILL.md             CPython-general, defers Revit-hosted Python to pyrevit (author B)
    git-workflow\SKILL.md           (author C)
    verify-before-done\SKILL.md     (author C)
  agents\
    revit-addin-developer.md        (author A)
    pyrevit-developer.md            (author B)
    code-reviewer.md                (author C)
    debugger.md                     (author C)
  hooks\
    git-guardrails\README.md + block-dangerous-git.ps1   INERT: documented, not wired into any settings (author C)
```

## Inputs (read these, don't re-research)

- Revit lessons: `.claude\worklog\research\revit-gotchas-harvest.md` (201 items, 18 sections, a Contradictions list C1-C11).
- pyRevit: `.claude\worklog\research\pyrevit-fact-sheet.md` (pyRevit 7.1.0, engines table).
- Public sources: `.claude\worklog\research\agent-pack-public-sources.md` + raw copies in `.claude\worklog\research\agent-pack-sources\`.
- Current harness skill: `.claude\skills\rvtharness\SKILL.md`; adoption kit: `templates\README.md`, `templates\hotreload.sample.json`, `templates\HotReload.targets`, `templates\Snippet.csproj.template`.
- User-level baselines: `~\.claude\skills\revit-api\` (SKILL.md, gotchas.md), `~\.claude\skills\revit-test\SKILL.md`,
  `~\.claude\skills\git-usage\SKILL.md`, `~\.claude\docs\debugging-playbook.md`, `~\.claude\docs\agent-orchestration.md`.
- Generator script: `C:\Users\mattycakes\source\repos\revit-dev-toolkit\scripts\generate-api-reference.py` (the user's own; copy it).

## Authoring rules (best practices; the audit checks every one)

Before writing, load the `mattpocock-skills:writing-for-agents` skill (Skill tool) and read
`~\.claude\plugins\**\skill-creator\SKILL.md` if present (Glob for it), and apply them.

1. Frontmatter: `name` (kebab-case = folder name) and `description` (third person; says WHAT it does and
   WHEN to use it, with concrete trigger terms; <= 1024 chars). Agent profiles: `name`, `description`
   (when to delegate), `tools` (minimal list that the job needs), `model` (`sonnet` by default; `opus` only
   for reviewer roles), no other keys unless the Claude Code docs define them.
2. SKILL.md body <= ~300 lines. Detail goes in reference files ONE level deep, each linked from SKILL.md
   with a one-line "read when" cue. Reference files over ~100 lines get a contents list at the top.
3. Imperative, concrete, checkable instructions. No motivational filler, no capability lists, no
   "be careful". Every rule that is not obvious gets a one-line WHY.
4. Every Revit API / pyRevit / .NET member named must come from the inputs above (harvest, fact sheet,
   the revit-api references) and be copied exactly. Anything the inputs mark UNVERIFIED stays marked
   UNVERIFIED in the pack. Never resolve a harvest Contradiction silently: state the current best
   reading and the open question.
5. Portable: no absolute paths, no user name, no email, no machine-specific add-in names, no references to
   files that exist only on this machine (`~\.claude\docs\...`, design doc). Use placeholders
   `<harness-repo>` (RvtDevHarness clone) and `<repo>` (consumer repo). Harness-internal rules
   (developing the harness itself, shim internals, WP workflow) are OUT.
6. Skills cross-reference each other by skill name, not path, and must not contradict each other. One
   owner per topic: Revit API facts -> revit-api; build/load/dependency/net48-vs-net8 -> revit-csharp-addin;
   in-Revit tests -> revit-test; live-session loop, gates, exit codes -> rvtharness; engines/pyRevit
   API -> pyrevit; generic CPython -> python-dev; git -> git-workflow; evidence before "done" -> verify-before-done.
7. Safety rails carried into every relevant skill and profile: the human owns Revit (agent never
   launches/kills it, never attaches a debugger/dump/profiler); exit 8 = ask the human to Open Gate, never
   retry; exit 10 = token problem, tell the human; never Save/SaveAs/Sync; no modal dialogs from code
   that runs inside Revit; commit only when asked, never on main.
8. Adapted public text keeps its license notice requirement: record it in ATTRIBUTION.md (MIT/Apache:
   copyright line + license name + URL). Do not paste large verbatim blocks; adapt.
9. Windows-first: PowerShell examples, `dotnet` CLI, backslash paths in prose. Links (markdown links
   between pack files) use forward slashes; prose paths may stay backslash.
10. How profiles reach skills: preload the skills every run needs with the `skills:` frontmatter key,
    and keep `Skill` in `tools` for skills only some runs need. Never name a skill in a profile body
    without one of the two. (Overrides rule 1's "no other keys" for `skills:` and `disallowedTools:`,
    both defined in the Claude Code sub-agents docs.)
11. Shell: every profile that needs a shell gets both `Bash` and `PowerShell`. On Windows without Git
    Bash, PowerShell is the only shell.
12. Name collisions: keep the pack's names. The README carries a collision check ABOVE the copy
    commands: for each pack name, check `~\.claude\skills\<name>` and `~\.claude\agents\<name>.md`.
    Personal skills override project skills; project agents override personal agents. On a hit,
    rename the pack copy (the default remedy). `skillOverrides` is an untested alternative: afterwards
    `/skills` must still list the pack copy and a subagent's `skills:` preload must still work; if
    not, rename. The `/skills` menu writes `skillOverrides` to `.claude/settings.local.json`. No
    `-Force` on the copy commands.
13. Dialogs: no modal on any path an agent runs. A human-clicked pyRevit button may show one if the
    human asked for it. Stated once in `rvtharness` (the owner) and in the README's CLAUDE.md snippet;
    other files refer to it.
14. Guard hooks ship in exec form with `onFailure: block`.

## Shared-tree boundaries (every author)

- Do the work yourself; do not spawn agents.
- Write ONLY your assigned files. Other authors write the other pack files in parallel; a security
  engineer is editing `src\`, `tests\` and `docs\`. Ignore their changes.
- Never `git stash`, `git reset`, `git checkout --`, `git clean`. Do not commit.
