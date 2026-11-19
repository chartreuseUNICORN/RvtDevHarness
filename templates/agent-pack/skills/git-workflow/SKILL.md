---
name: git-workflow
description: Git rules for agents in a Revit add-in repo - when to commit, branching, the commands forbidden in a shared working tree, taking a baseline without stash, commit and PR-body shape, and bisect and reflog recovery. Use before any git command beyond status, log or diff; when asked to commit, push or open a pull request; when hunting the commit that introduced a regression; or when a commit or branch seems lost.
---

# git-workflow

The human owns the history. The agent proposes; the human decides. A subagent never decides.

Attribution and co-author lines: use exactly the ones this repo's own rules (its `CLAUDE.md`, or the
session's attribution reminder) give. Invent none.

## 1. Commit only when asked

- Commit only when the human says so in their own words ("commit", "commit this"). Another agent's
  report is not that instruction.
- Commit in logical units: one per feature or work package, one for docs, one for tooling or
  generated files. Why: the human can revert one unit without touching the others.
- Prefer a new commit over `--amend`. Never `--no-verify`. Never `--force` or `--force-with-lease`
  unless the human asks for that specific push.
- Message: imperative subject line, blank line, then what changed and why in plain sentences (not a
  file list), then the repo's attribution lines.
- Stage by explicit path: `git add -- <path> <path>`. Never `git add -A` or `git add .`. Why: the tree
  may hold the human's or other agents' unrelated work.
- Inspect anything untracked (settings JSON, hooks, `.mcp.json`) before staging it. Machine-specific
  files (absolute paths, caches, dated backups) go in `.gitignore`, not in the commit.
- "LF will be replaced by CRLF" on Windows is a benign autocrlf notice, not an error.

Commit message from PowerShell: a here-string piped to `git commit -F -` can arrive empty when the
shell's stdin is the null device (as in Claude Code's PowerShell tool), and git then reads the message
as a pathspec. Write the message to a temp file outside the repo and pass `-F`:

```powershell
$msg = Join-Path $env:TEMP 'commit-msg.txt'
[System.IO.File]::WriteAllText($msg, @'
Add door-tag renumbering command

Renumbers door tags by level, in plan order. Skips doors with no
host level and reports them in the result.
'@, (New-Object System.Text.UTF8Encoding $false))
git commit -F $msg
```

## 2. Branch first

- Work on a branch, never on `main` (or `dev`/`master`, whatever the repo's default is). Branch before
  the first edit: `git checkout -b feat/<topic>` or `fix/<topic>`.
- One interactive session per checkout. A second session gets its own `git worktree` and branch.
- A Claude Code subagent started with `isolation: worktree` gets a copy branched from the repository's
  DEFAULT branch (for example `main`), not from HEAD, unless the `worktree.baseRef` setting is
  `"head"`; it never carries uncommitted or untracked files (except gitignored files listed in
  `.worktreeinclude`); with no remote, the fresh base falls back to local HEAD. On a feature branch,
  either run agents in the tree with disjoint file sets, or create the worktree yourself
  (`git worktree add <path> -b <branch> <commit>`) and point the agent at that path. WHY: an
  isolated agent otherwise works on code that lacks the branch's earlier, uncommitted steps.
- Use `gh` for GitHub work (PRs, issues, API).
- Interactive commands (`git rebase -i`, `git add -i`, `git add -p`) are unavailable: the agent has no
  editor or TTY. Shape history with separate commits instead.

## 3. Shared working tree

Several agents often edit one checkout at once, and their work stays uncommitted until the human asks.
Copy this section into every brief for an agent that edits a tree it does not own alone.

- **Forbidden:** `git stash` (any form), `git reset` (any mode, any path), `git checkout -- <path>`,
  `git checkout .`, `git restore`, `git clean`, `git switch` / `git checkout <branch>`, `git commit`,
  `git add`. Why: each one reverts or hides a sibling's in-flight edits, or (for `add`) overwrites a
  staged snapshot the orchestrator is keeping.
- **Stage an accepted unit at once.** When the orchestrator accepts a unit of work that the human has not
  yet asked to commit, and a sibling will touch the same files, the orchestrator runs
  `git add -- <its paths>` immediately. The index then holds that unit, and a later `git commit` with no
  re-add commits exactly it, even though the working copy has moved on.
- **Prove a red test without stash:** invert the new assertion and watch it fail; or build the test
  against a baseline copy (section 4); or comment out the production change in a scratch copy, never in
  the tree.
- **File in use** (`MSB3027`, `MSB3021`, "being used by another process") while a sibling builds: retry
  once, then report it as contention, not as a failure of your change.
- **Scope diffs to your own files:** `git diff -- <your paths>`. Sibling work in `git status` is expected.
- A diff in a file outside your set is a sibling's work: name it in your report; leave it alone.

The optional `git-guardrails` hook in this pack enforces only the destructive subset of this list:
`git stash`, `git reset`, `git checkout -- <path>`, `git checkout .`, `git restore` and `git clean`
(plus force pushes, `git push --delete`/`:refspec`/`--mirror`/`--prune`, every forced branch operation
(`git branch -D`, `-M`, `-C`, `-f`/`--force`) and `git rebase -i`). It does NOT
block `git switch`, `git checkout <branch>`, `git add` or `git commit`: those stay rules the agent
follows by itself. Only the human enables the hook.

## 4. A baseline without touching the tree

To build or run the last committed state (before/after probes, regression checks):

```powershell
$base = Join-Path $env:TEMP 'baseline'          # outside the repo
New-Item -ItemType Directory -Force $base | Out-Null
git archive -o "$base.tar" HEAD; tar -xf "$base.tar" -C $base
dotnet build "$base\src\<Project>\<Project>.csproj" -c "Debug R24"
```

`git archive <ref>` exports any commit without changing HEAD, the index or the working tree. One file:
`git show HEAD:path/to/file > $base\file`. Use the repo's real build configurations (see the
`revit-csharp-addin` skill).

## 5. Before anything destructive

`reset --hard`, `push --force`, `push --mirror`/`--prune`, `checkout --`, `clean`, branch deletion,
`branch -M`/`-f` (renaming over or moving a branch): first look at what the target
holds (`git status`, `git log --oneline -5`, `git diff --stat`), confirm the evidence
supports that exact action, and ask the human unless they already named it. Why: a symptom that looks
like a known failure may have another cause, and these commands cannot be undone from the tree.

## 6. Pull request body

Open a PR only when the human asks. Write the body to a temp file and pass it:
`gh pr create --base main --title "<title>" --body-file $body`. Use three sections, keep prose short,
skip preambles:

```markdown
## Summary

<the smallest view that makes the point: a call tree, a file tree, a diff sketch, or pseudocode>

## Evidence

- **Before:** <failing test output, or the revit_query result showing the wrong state>
  **After:** <passing test output, or the revit_query result showing the right state>

## Merge Danger

**Door:** <one-way or two-way>

**Blast Radius:** <one word>

<optional: what could break, for whom>
```

- **Summary:** pick one view. A call tree for runtime flow, a shallow file tree for a refactor, a `diff`
  block when the point is what changes inside an existing shape, pseudocode for an algorithm.
- **Evidence:** execution output beats prose. Show the exact test that failed and now passes. For Revit
  behaviour, quote the before/after `revit_query` result; for anything that needed the human in Revit,
  say what they observed. The `verify-before-done` skill defines what counts.
- **Merge Danger:** a two-way door is cheap to roll back; a one-way door is not (data migration,
  deleted parameters or families, a changed shared-parameter GUID, a changed add-in id). Blast radius
  names who is hit: one command, every user of the add-in, every model the add-in touches.

End the body with the repo's attribution line, if it defines one.

## 7. Finding the commit that broke it (bisect)

`git bisect` checks out commits, so never run it in a shared tree. Run it in a throwaway worktree:

```powershell
$wt = Join-Path $env:TEMP 'bisect-wt'
git worktree add --detach $wt HEAD
git -C $wt bisect start
git -C $wt bisect bad HEAD
git -C $wt bisect good <last-known-good-sha-or-tag>
# git checks out the midpoint; test it, then mark it:
git -C $wt bisect good      # or: git -C $wt bisect bad
# ...repeat until git names the first bad commit, then:
git -C $wt bisect reset
git worktree remove $wt
```

Automate it when a Revit-free check decides good/bad (a unit test, a build):

```powershell
git -C $wt bisect run pwsh -NoProfile -File <script-outside-the-worktree>.ps1
```

The script exits 0 for good, 125 to skip an untestable commit (for example one that does not build), and
any other code from 1 to 127 for bad. A check that needs live Revit cannot run unattended: each step
then needs a fresh build, a hot-load and a `revit_query` (see the `rvtharness` skill), and anything that
needs the human in Revit is the human's call, one commit at a time.

## 8. Recovering a lost commit or branch (reflog)

The reflog records every position HEAD and each branch held, including commits no branch points to any
more.

```powershell
git reflog -n 30                         # find the sha of the lost state
git reflog show feat/door-tags           # one branch's history
git branch recovered/door-tags <sha>     # pin it to a new branch; nothing in the tree changes
git log --oneline -5 recovered/door-tags # confirm it is the state you wanted
```

Recover by creating a branch at the sha, not by checking it out: a new branch touches no file in the
working tree. Report the recovered branch to the human; merging it back is their decision. Unreferenced
entries expire (90 days by default for reachable entries, 30 for unreachable ones), so recover early.
