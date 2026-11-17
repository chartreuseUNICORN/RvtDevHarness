# Attribution

Parts of this pack adapt text from public repositories. Each entry gives the source file pinned to the
commit it was read at, its license and copyright line, what was taken, and which pack file uses it.
Nothing below was pasted wholesale; each was rewritten for Revit add-in work.

Keep this file and the `LICENSES\` folder with any copy of the adapted pack files: the MIT license
requires its copyright and permission notice to accompany substantial portions, and Apache-2.0 requires
a copy of the license and a statement of changes.

## License texts (ship these with any copy)

- `LICENSES\MIT-notices.md`: the full copyright and permission notice of every MIT source below.
- `LICENSES\Apache-2.0.txt`: the Apache License 2.0, canonical text from
  https://www.apache.org/licenses/LICENSE-2.0.txt (section 4(a) requires giving recipients a copy).

## Sources used by the general files

### obra/superpowers

Repository https://github.com/obra/superpowers, commit `22f0b463e7a5e579904dd6211a520321035526f7`.
License: MIT. `Copyright (c) 2025 Jesse Vincent`.

| Source file | Taken | Used in |
|---|---|---|
| https://github.com/obra/superpowers/blob/22f0b463e7a5e579904dd6211a520321035526f7/skills/verification-before-completion/SKILL.md | The gate before a claim (identify, run, read, compare) and the claim-vs-evidence table, rewritten with Revit rows | `skills\verify-before-done\SKILL.md` |
| https://github.com/obra/superpowers/blob/22f0b463e7a5e579904dd6211a520321035526f7/skills/receiving-code-review/SKILL.md | Handling review findings: restate or ask first, verify against the code, push back with evidence, one fix at a time, acknowledge with the fix | `skills\verify-before-done\SKILL.md` ("When a review comes back") |
| https://github.com/obra/superpowers/blob/22f0b463e7a5e579904dd6211a520321035526f7/skills/systematic-debugging/SKILL.md | Compare with working code, check each component boundary, stop after three failed fixes and question the design | `agents\debugger.md` |

### mattpocock/skills

Repository https://github.com/mattpocock/skills, commit `5863806dd4e15c63174bee4e7515a4256792ecfa`.
License: MIT. `Copyright (c) 2026 Matt Pocock`.

| Source file | Taken | Used in |
|---|---|---|
| https://github.com/mattpocock/skills/blob/5863806dd4e15c63174bee4e7515a4256792ecfa/skills/engineering/pr/SKILL.md | PR body shape: Summary (smallest view), Evidence (before/after), Merge Danger (one-way/two-way door, blast radius). That skill credits Dex Horthy / HumanLayer, "show-me" skill: https://github.com/humanlayer/skills/blob/main/plugins/show-me/skills/show-me/SKILL.md | `skills\git-workflow\SKILL.md` (section 6) |
| https://github.com/mattpocock/skills/blob/5863806dd4e15c63174bee4e7515a4256792ecfa/skills/misc/git-guardrails-claude-code/scripts/block-dangerous-git.sh | `PreToolUse` hook contract (read `tool_input.command`, exit 2 with stderr to block). Ported from bash+jq to PowerShell, parses arguments instead of grepping, ignores quoted text, pattern list changed (adds stash, any reset, `checkout --`, restore, `rebase -i`, push `+`/`:` refspecs, `--mirror`, `--prune`, forced branch operations; allows plain push) | `hooks\git-guardrails\block-dangerous-git.ps1` |
| https://github.com/mattpocock/skills/blob/5863806dd4e15c63174bee4e7515a4256792ecfa/skills/misc/git-guardrails-claude-code/SKILL.md | The settings.json `PreToolUse` snippet (changed to exec form with `onFailure: block`) and the stdin test command | `hooks\git-guardrails\README.md` |

### wshobson/agents

Repository https://github.com/wshobson/agents, commit `9c61ab243def98f72da12abd41cfcf5bcd91af9d`.
License: MIT. `Copyright (c) 2024 Seth Hobson`.

| Source file | Taken | Used in |
|---|---|---|
| https://github.com/wshobson/agents/blob/9c61ab243def98f72da12abd41cfcf5bcd91af9d/plugins/developer-essentials/skills/git-advanced-workflows/SKILL.md | Bisect (manual and `bisect run`) and reflog recovery only, moved into a throwaway worktree and branch-based recovery; interactive rebase and force-push guidance not taken | `skills\git-workflow\SKILL.md` (sections 7, 8) |

### anthropics/claude-plugins-official

Repository https://github.com/anthropics/claude-plugins-official, commit
`fd30cee3ecd5a8ee772733c5d20c0f2bae2da2f0`. License: Apache-2.0 (per-plugin `plugins/feature-dev/LICENSE`;
a copy of the license is in `LICENSES\Apache-2.0.txt`).
Copyright: the LICENSE file carries only the unfilled template line `Copyright [yyyy] [name of copyright
owner]` and the plugin has no NOTICE file; the repository owner is Anthropic.

| Source file | Taken | Used in |
|---|---|---|
| https://github.com/anthropics/claude-plugins-official/blob/fd30cee3ecd5a8ee772733c5d20c0f2bae2da2f0/plugins/feature-dev/agents/code-reviewer.md | The 0-100 confidence scale and the report-only-at-80-or-above rule, review against the repo's CLAUDE.md, the per-finding output shape | `agents\code-reviewer.md` |

Changes made (Apache-2.0 section 4(b)): rewritten as a Revit add-in reviewer; added the safety-rail and
Revit API review layers, and an exception that reports safety-rail and CLAUDE.md-rule violations
whatever their score; tools reduced to Read, Glob, Grep and Skill, with the `revit-api` and
`verify-before-done` skills preloaded; model changed from sonnet to opus; output format and severity
groups reworded.

## Not adapted from a public source

- `skills\git-workflow\SKILL.md` sections 1-5, `skills\verify-before-done\SKILL.md`'s definition of done,
  and `agents\debugger.md`'s loop and Windows trap list come from the pack author's own working rules.
- Revit facts in these files come from the pack's own research (the same material the `revit-api` skill
  carries).

## Sources used by the Python files

### wshobson/agents

Repository https://github.com/wshobson/agents, commit `9c61ab243def98f72da12abd41cfcf5bcd91af9d`.
License: MIT. `Copyright (c) 2024 Seth Hobson` (same entry as above; notice in `LICENSES\MIT-notices.md`).

| Source file | Taken | Used in |
|---|---|---|
| https://github.com/wshobson/agents/blob/9c61ab243def98f72da12abd41cfcf5bcd91af9d/plugins/python-development/skills/python-anti-patterns/SKILL.md | The swallowed-exception, partial-batch failure, unclosed-resource, input-validation, I/O-mixed-with-logic, hard-coded-config, happy-path-only-tests and over-mocking items, rewritten for CPython in a Revit context | `skills\python-dev\SKILL.md`, `skills\python-dev\review.md` |
| https://github.com/wshobson/agents/blob/9c61ab243def98f72da12abd41cfcf5bcd91af9d/plugins/python-development/skills/python-testing-patterns/SKILL.md | Arrange-Act-Assert, test isolation, test naming, markers / `skipif` / `xfail`, `pytest-cov` | `skills\python-dev\SKILL.md` |

### affaan-m/everything-claude-code (now affaan-m/ECC)

Repository https://github.com/affaan-m/everything-claude-code, commit
`3f14a103a8694e51c1df9a806217a6d0b5f7a6f7`. License: MIT. `Copyright (c) 2026 Affaan Mustafa`
(notice in `LICENSES\MIT-notices.md`).

| Source file | Taken | Used in |
|---|---|---|
| https://github.com/affaan-m/everything-claude-code/blob/3f14a103a8694e51c1df9a806217a6d0b5f7a6f7/agents/python-reviewer.md | Severity tiers, the per-finding format, the Block / Warn / Approve verdict, and the mutable-default-argument, `== None`, shadowed-builtin and `import *` checks | `skills\python-dev\review.md` |

### pyRevit (GPL-3.0): facts only

The `pyrevit` skill files (`skills\pyrevit\SKILL.md`, `engines.md`, `api.md`, `hooks.md`) and
`agents\pyrevit-developer.md` restate facts about pyRevit's engines and API, in the pack's own words,
from reading the pyRevit sources (https://github.com/pyrevitlabs/pyRevit, GPL-3.0). No pyRevit text or
code was copied.

### IronPython (Apache-2.0): facts only

`skills\pyrevit\engines.md` cites source files of https://github.com/IronLanguages/ironpython2 and
https://github.com/IronLanguages/ironpython3 (option defaults, `exec`, `reload`) as evidence for
facts stated in the pack's own words. No IronPython text or code was copied.

## Revit files: no public text adapted

- `skills\rvtharness`, `skills\revit-api` (including `gotchas\`), `skills\revit-csharp-addin`,
  `skills\revit-test` and `agents\revit-addin-developer.md` adapt no public text; they come from the pack
  owner's own research and working notes.
- `skills\revit-api\scripts\generate-api-reference.py` was copied, with small edits, from the pack
  owner's own `revit-dev-toolkit` repository (`scripts/generate-api-reference.py` at commit
  `62884f1d5da48e8aa6b3854572c236bda0968e12`). The owner licenses it under MIT for this pack;
  the source repo has no LICENSE file. `Copyright (c) 2026 chartreuseUNICORN` (full notice in
  `LICENSES\MIT-notices.md`).
- Courtesy credit: `skills\revit-api\gotchas\directcontext3d.md` notes that its coloured translucent
  surface recipe matches the one RevitLookup uses (https://github.com/lookup-foundation/RevitLookup, MIT,
  `Copyright (c) Lookup Foundation and Contributors`). No RevitLookup code or text was copied.
