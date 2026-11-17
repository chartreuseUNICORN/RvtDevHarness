# Agent pack: public skill/agent sources (Python, general dev, version control)

Date: 2026-11-17. Method: `gh api repos/<r>` (stars/license/pushed_at), git trees via `gh api .../git/trees/<branch>?recursive=1`, raw files via `curl` at pinned SHAs. Stars as of 2026-11-17.
Pinned SHAs: obra/superpowers 22f0b46; mattpocock/skills 5863806; wshobson/agents 9c61ab2; VoltAgent/awesome-claude-code-subagents ed74d11; anthropics/claude-plugins-official fd30cee; affaan-m/everything-claude-code 3f14a10; trailofbits/skills 149d7b2.
Raw-URL pattern: `https://raw.githubusercontent.com/<repo>/<sha>/<path>`. Saved copies: `.claude\worklog\research\agent-pack-sources\<owner>__<repo>\` (first line = source/SHA/license).

## Repo facts (gh api)

| Repo | Stars | SPDX | Last push | Notes |
|---|---|---|---|---|
| obra/superpowers | 319038 | MIT | 2026-11-03 | `skills/*/SKILL.md`, 15 skills, no `agents/` |
| mattpocock/skills | 326463 | MIT | 2026-11-17 | already installed locally (mattpocock-skills 1.3.1 in plugin cache) |
| anthropics/skills | 196495 | none (per-skill LICENSE.txt) | 2026-11-16 | tree has no python/git/review/tdd/debug skill (docx, pdf, mcp-builder, skill-creator...) |
| anthropics/claude-code | 156002 | none | 2026-11-17 | tree name-grep found no relevant skills |
| anthropics/claude-plugins-official | 47538 | Apache-2.0 | 2026-11-17 | `plugins/{commit-commands,code-review,feature-dev,pr-review-toolkit}`; per-plugin LICENSE is Apache 2.0 (read for commit-commands and feature-dev) |
| wshobson/agents | 42607 | MIT | 2026-11-16 | 1172 files; `plugins/python-development`, `developer-essentials` |
| VoltAgent/awesome-claude-code-subagents | 26620 | MIT | 2026-11-02 | `categories/**` single-file agents |
| hesreallyhim/awesome-claude-code | 58216 | NOASSERTION | 2026-11-17 | link list, not content; not opened |
| affaan-m/everything-claude-code | 305095 | MIT | 2026-11-17 | repo renamed (API full_name `affaan-m/ECC`); large catalog |
| trailofbits/skills | 8246 | CC-BY-SA-4.0 | 2026-11-12 | ShareAlike: link only |
| ComposioHQ/awesome-claude-skills | 79701 | none | 2026-09-18 | link list, no license |
| alirezarezvani/claude-skills, davila7/claude-code-templates | 29965 / 33903 | MIT | 2026-11 | star/license check only; contents not read |

Local baseline compared: `~\.claude\skills\git-usage\SKILL.md` (95 lines), `~\.claude\docs\debugging-playbook.md` (72), `agent-orchestration.md` (119), repo agents `software-engineer/auditor/researcher/project-manager.md`, installed `mattpocock-skills` 1.3.1 (has tdd, code-review, diagnosing-bugs, pr, git-guardrails-claude-code, etc.).

## (a) Python development

| Candidate | Stars / license / push | File URL (SHA-pinned) | Covers | Quality notes |
|---|---|---|---|---|
| wshobson python-anti-patterns | 42607 / MIT / 11-16 | https://raw.githubusercontent.com/wshobson/agents/9c61ab243def98f72da12abd41cfcf5bcd91af9d/plugins/python-development/skills/python-anti-patterns/SKILL.md | 349-line BAD/GOOD checklist: bare except, ignored partial failures, unclosed resources, only-happy-path tests, over-mocking, "Quick Review Checklist" (line ~316) | Concrete, with code. Web-service flavour (timeouts/retries/async) irrelevant to Revit. Assumes type hints, modern Python. |
| wshobson python-testing-patterns | same | https://raw.githubusercontent.com/wshobson/agents/9c61ab243def98f72da12abd41cfcf5bcd91af9d/plugins/python-development/skills/python-testing-patterns/SKILL.md | pytest fixtures, AAA, markers, mocking, coverage; 278 lines | Generic pytest; fits the Revit-free pure-Python layer. |
| affaan-m ECC python-reviewer | 305095 / MIT / 11-17 | https://raw.githubusercontent.com/affaan-m/everything-claude-code/3f14a103a8694e51c1df9a806217a6d0b5f7a6f7/agents/python-reviewer.md | 107-line reviewer agent: CRITICAL/HIGH/MEDIUM list, `git diff -- '*.py'`, severity output format, mypy/ruff/bandit | Short, actionable. Has a generic "Prompt Defense Baseline" preamble (drop it). Server-oriented items (SQL injection, N+1). |
| VoltAgent python-pro | 26620 / MIT / 11-02 | https://raw.githubusercontent.com/VoltAgent/awesome-claude-code-subagents/ed74d115b7fb7026a22a4f816a8e3250f425e3b4/categories/02-language-specialists/python-pro.md | 276-line capability list (3.11+, "coverage exceeding 90%", bandit) | Bullet-list fluff, no procedure. Rejected. |
| wshobson python-pro agent | same as wshobson | https://raw.githubusercontent.com/wshobson/agents/9c61ab243def98f72da12abd41cfcf5bcd91af9d/plugins/python-development/agents/python-pro.md | 149-line "Python 3.12+, uv, ruff, FastAPI" capability list (`model: opus`) | Fluff, wrong target runtime. Rejected. |
| trailofbits modern-python | 8246 / CC-BY-SA-4.0 / 11-12 | https://raw.githubusercontent.com/trailofbits/skills/149d7b21f4067765b82e67029730b42d228ef4b4/plugins/modern-python/skills/modern-python/SKILL.md | uv/ruff/ty project setup, PEP 723 (333 lines) | Own text: "Python < 3.11 required: These tools target modern Python". ShareAlike. Link only. |

Runtime note (verified by grep): `grep -n -iE 'ironpython|pyrevit|windows'` over the downloaded wshobson, ECC and VoltAgent Python files returned nothing. All assume CPython 3.11+ and uv/ruff/mypy. Anything adopted must be tagged "CPython only": IronPython 2.7 has no f-strings or type hints, and IronPython 3.4 is not 3.11+ either.

Adds anything over local? The local skills list (gather-context, git-usage, lessons-learned, report-project-status, revit-api, revit-test, rvtharness) has no Python skill, so anti-patterns, pytest patterns and a Python reviewer rubric are net-new but generic.

## (b) General software development

| Candidate | Stars / license / push | File URL | Covers | Quality notes |
|---|---|---|---|---|
| superpowers verification-before-completion | 319038 / MIT / 11-03 | https://raw.githubusercontent.com/obra/superpowers/22f0b463e7a5e579904dd6211a520321035526f7/skills/verification-before-completion/SKILL.md | 120 lines. Gate function; claim-vs-evidence table | Concise, concrete. Overlaps CLAUDE.md §5, but the table is sharper. |
| superpowers systematic-debugging | same | https://raw.githubusercontent.com/obra/superpowers/22f0b463e7a5e579904dd6211a520321035526f7/skills/systematic-debugging/SKILL.md | 283 lines, four phases, multi-component instrumentation, "If >= 3: STOP and question the architecture" | Near-total overlap with local debugging-playbook and CLAUDE.md §4. Shouty tone. |
| superpowers receiving-code-review | same | https://raw.githubusercontent.com/obra/superpowers/22f0b463e7a5e579904dd6211a520321035526f7/skills/receiving-code-review/SKILL.md | 205 lines, verify-before-implement, forbidden performative replies | Net-new locally; useful for an agent consuming auditor findings. |
| superpowers test-driven-development, writing-plans, requesting-code-review | same | `.../skills/{test-driven-development,writing-plans,requesting-code-review}/SKILL.md` (330/204/95 lines) | TDD, plans, review request | Downloaded, only head/line counts checked. Not recommended (TDD dup of mattpocock; plans overlap project-manager agent). |
| mattpocock tdd | 326463 / MIT / 11-17 | https://raw.githubusercontent.com/mattpocock/skills/5863806dd4e15c63174bee4e7515a4256792ecfa/skills/engineering/tdd/SKILL.md | 38 lines: seams, tautological-test anti-pattern, vertical slices | Tight. Links sibling `tests.md`/`mocking.md` (not saved). Already installed locally. |
| mattpocock code-review | same | https://raw.githubusercontent.com/mattpocock/skills/5863806dd4e15c63174bee4e7515a4256792ecfa/skills/engineering/code-review/SKILL.md | 89 lines: two axes (Standards vs Spec) via parallel sub-agents; Fowler smell baseline | Already installed. Step 4 spawns sub-agents, so only the orchestrator may use it (researcher/auditor must not launch agents). |
| anthropics plugins-official feature-dev code-reviewer | 47538 / Apache-2.0 / 11-17 | https://raw.githubusercontent.com/anthropics/claude-plugins-official/fd30cee3ecd5a8ee772733c5d20c0f2bae2da2f0/plugins/feature-dev/agents/code-reviewer.md | 46-line agent; 0-100 confidence scale, "Only report issues with confidence" threshold 80 | Small, reusable as an auditor noise filter. `model: sonnet`, read-only tool list. |
| wshobson code-review-excellence / debugging-strategies | 42607 / MIT | `.../plugins/developer-essentials/skills/{code-review-excellence,debugging-strategies}/SKILL.md` (266/265 lines) | generic review/debug guides | Only line counts checked; long and generic. Not recommended. |
| VoltAgent code-reviewer | 26620 / MIT | `.../categories/04-quality-security/code-reviewer.md` (286 lines) | capability list | Checklist fluff. Rejected. |

Gap analysis: repo `auditor.md`/`software-engineer.md` and the playbook already cover reproduce-first, the 3-strike stop and verifier gating. Public additions: (1) the evidence-vs-claim table, (2) confidence >= 80 filtering, (3) tautological-test anti-pattern, (4) rules for receiving review feedback.

## (c) Version control

| Candidate | Stars / license / push | File URL | Covers | Quality notes |
|---|---|---|---|---|
| mattpocock git-guardrails-claude-code (+ script) | 326463 / MIT / 11-17 | https://raw.githubusercontent.com/mattpocock/skills/5863806dd4e15c63174bee4e7515a4256792ecfa/skills/misc/git-guardrails-claude-code/SKILL.md ; script at `.../scripts/block-dangerous-git.sh` | PreToolUse hook blocking `git push`, `reset --hard`, `clean -f`, `branch -D`, `checkout .`, `restore .` (exit 2) | Mechanical enforcement of what local git-usage states in prose. Caveats: needs `jq` (not default on Windows); pattern list lacks `git stash`, non-hard `git reset`, `git checkout --`, which local shared-tree rules forbid; blocks all `git push`, while local allows pushes the user asks for. Bash script, runs via Git Bash. |
| mattpocock pr | same | https://raw.githubusercontent.com/mattpocock/skills/5863806dd4e15c63174bee4e7515a4256792ecfa/skills/engineering/pr/SKILL.md | 170-line PR-body template: Summary diagram, Before/After evidence, "Merge Danger" (one-way/two-way door, blast radius); credits Dex Horthy / humanlayer show-me | Net-new vs local (git-usage has no PR-body guidance). Examples are TSX-flavoured; keep the three sections. |
| wshobson git-advanced-workflows | 42607 / MIT / 11-16 | https://raw.githubusercontent.com/wshobson/agents/9c61ab243def98f72da12abd41cfcf5bcd91af9d/plugins/developer-essentials/skills/git-advanced-workflows/SKILL.md | 203 lines: interactive rebase, cherry-pick, bisect (line ~67), worktrees, reflog recovery | Local git-usage mentions worktrees (lines 36-38) but no bisect/reflog (grep verified). CONFLICT: leans on `git rebase -i` (unavailable here per git-usage) and force pushes. Take only bisect/reflog/cherry-pick. |
| anthropics commit-push-pr | 47538 / Apache-2.0 | https://raw.githubusercontent.com/anthropics/claude-plugins-official/fd30cee3ecd5a8ee772733c5d20c0f2bae2da2f0/plugins/commit-commands/commands/commit-push-pr.md | 20-line command: branch if on main, commit, push, `gh pr create` in one message | Conflicts with "commit only when asked" and "stage by explicit path" (`allowed-tools` has `git add:*`). Idea only. |
| VoltAgent git-workflow-manager | 26620 / MIT | https://raw.githubusercontent.com/VoltAgent/awesome-claude-code-subagents/ed74d115b7fb7026a22a4f816a8e3250f425e3b4/categories/06-developer-experience/git-workflow-manager.md | 285-line list: GitFlow, "Signed commits", "Fast-forward only" | Team-process fluff, haiku model. Rejected. |
| ECC git-workflow | 305095 / MIT | https://raw.githubusercontent.com/affaan-m/everything-claude-code/3f14a103a8694e51c1df9a806217a6d0b5f7a6f7/skills/git-workflow/SKILL.md | 716-line branching/commit conventions primer | Too long; GitHub Flow/GitFlow basics, adds little. Not recommended. |

Gap analysis: local `git-usage` is stronger on safety (shared tree, no stash, explicit staging, Windows commit-message mechanics, `isolation: worktree` caveat); nothing public matches it. Additive only: bisect/reflog recipes, PR-body template, and a hook that enforces the prohibitions.

## Recommended adaptations

### Python (label every rule "CPython 3.x only, not IronPython 2.7")
1. wshobson `python-anti-patterns` (MIT). Take: Bare Exception Handling, Ignored Partial Failures, Unclosed Resources, Only Testing Happy Paths, Over-Mocking, and the "Quick Review Checklist". Drop retry/timeout, async, FastAPI items. Replace examples with pyRevit/Revit ones (un-disposed `Transaction`, swallowed Revit exceptions). Attribution: keep the MIT notice; cite repo + SHA in the adapted file header.
2. wshobson `python-testing-patterns` (MIT). Take: "Test Structure (AAA Pattern)", "Test Isolation", "Test Markers". Pair with the repo's `scripts\run-python-tests.ps1`. Attribution as above.
3. ECC `python-reviewer` (MIT). Take the severity-tiered list and output format (`[SEVERITY] Issue title / File: path/to/file.py:42 / Issue / Fix`), plus mutable-default, `== None`, `except: pass`, shadowed-builtin checks. Drop the "Prompt Defense Baseline" and SQL/N+1 sections. Attribution: MIT notice.
Caveat: none is Revit/pyRevit-aware; adaptation effort is real.

### General development
1. superpowers `verification-before-completion` (MIT). Keep: "NO COMPLETION CLAIMS WITHOUT FRESH VERIFICATION EVIDENCE"; table row "Agent completed | VCS diff shows changes | Agent reports 'success'". Matches CLAUDE.md §3 (never accept "done" at face value). Attribution: MIT notice.
2. anthropics `feature-dev/agents/code-reviewer.md` (Apache-2.0). Keep the 0-100 rubric and the rule "Only report issues with confidence >= 80" (file uses the unicode symbol). Add to `auditor.md` as a noise filter. Attribution: Apache-2.0 requires the license text and a note of changes; plugin LICENSE read and confirmed Apache 2.0.
3. mattpocock `tdd` (MIT; already installed, so adapt only for a standalone pack). Keep: "**Tautological**: the assertion recomputes the expected value the way the code does". Optionally superpowers `receiving-code-review` (MIT) for the software-engineer role: "Verify before implementing. Ask before assuming."

### Version control
1. mattpocock `git-guardrails-claude-code` script (MIT). Adapt: add `git stash`, `git reset`, `git checkout --`, `git restore`, `git switch`, `git clean`; drop the `jq` dependency or confirm jq on PATH; decide whether `git push` stays blocked. Its own check: `echo '{"tool_input":{"command":"git push origin main"}}' | script` should exit 2. This is a hook (settings.json) change, so it needs the user.
2. mattpocock `pr` (MIT). Take only Summary / Evidence (Before/After) / Merge Danger (Door one-way or two-way, Blast Radius). Attribution: MIT notice plus the file's own credit to Dex Horthy / humanlayer show-me.
3. wshobson `git-advanced-workflows` (MIT). Take only Git Bisect and reflog recovery as an appendix to `git-usage`; strike `rebase -i` and force-push guidance.
Local `git-usage` stays primary.

## Rejected
- VoltAgent python-pro, code-reviewer, git-workflow-manager (MIT): capability bullet lists, no procedure.
- wshobson python-pro (MIT): 3.12+/uv/FastAPI capability list.
- trailofbits modern-python (CC-BY-SA-4.0): ShareAlike outside the allowed list; needs Python 3.11+.
- anthropics/skills: no relevant skill in the tree; licenses per skill, no repo SPDX.
- anthropics `commit-push-pr`: violates "commit only when asked".
- superpowers systematic-debugging: duplicates local playbook and CLAUDE.md §4 (saved for reference only).
- ECC git-workflow (716 lines), python-patterns (751), python-testing (825), tdd-workflow (594): too long, generic.
- hesreallyhim/awesome-claude-code (NOASSERTION), ComposioHQ and travisvn awesome lists (no license): link lists, nothing copied.

## Saved raw files (MIT or Apache-2.0; first line of each = source URL, commit SHA, license)
- `agent-pack-sources\obra__superpowers\`: skills-verification-before-completion-SKILL.md, skills-systematic-debugging-SKILL.md, skills-receiving-code-review-SKILL.md
- `agent-pack-sources\mattpocock__skills\`: skills-engineering-{tdd,code-review,pr}-SKILL.md, skills-misc-git-guardrails-claude-code-SKILL.md, skills-misc-git-guardrails-claude-code-scripts-block-dangerous-git.md (the .sh script, extension flattened to .md)
- `agent-pack-sources\wshobson__agents\`: plugins-python-development-skills-{python-anti-patterns,python-testing-patterns}-SKILL.md, plugins-developer-essentials-skills-git-advanced-workflows-SKILL.md
- `agent-pack-sources\anthropics__claude-plugins-official\`: plugins-feature-dev-agents-code-reviewer.md
- `agent-pack-sources\affaan-m__everything-claude-code\`: agents-python-reviewer.md
- Link only (not saved): trailofbits (CC-BY-SA), hesreallyhim (NOASSERTION), VoltAgent (rejected), mattpocock tdd siblings `tests.md`/`mocking.md`.

## Unverified / could not find
- anthropics/claude-code `plugins/`: tree fetched and name-grepped only, not read in depth.
- Web/GitHub search for other starred Python-skill collections returned only low-star repos (best 26 stars). No pyRevit/IronPython-aware skill found in any source checked.
- hesreallyhim/awesome-claude-code entries not opened; alirezarezvani and davila7 repos not read.
- Superpowers test-driven-development, writing-plans, requesting-code-review and wshobson code-review-excellence/debugging-strategies were downloaded but only skimmed by head/line count.
