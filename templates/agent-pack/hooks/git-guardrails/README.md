# git-guardrails hook (optional, inert)

`block-dangerous-git.ps1` is a Claude Code `PreToolUse` hook that refuses the destructive subset of the
git commands the `git-workflow` skill forbids in a shared working tree, plus history-rewriting and
branch-deleting pushes. It is a mechanical backstop for part of what the skill states in prose; it
does not enforce the whole list (see "What it does not cover").

**The pack does not install or enable this hook.** Copying the pack wires nothing into any
`settings.json`. Enabling it is a human decision: a hook runs on every matching tool call, and only the
person who owns the repo's settings should change what the agent is allowed to run.

## What it blocks (exit 2, reason on stderr)

| Pattern | Why |
|---|---|
| `git push --force`, `--force-with-lease`, `--force-if-includes`, `-f` (also inside combined short flags) | rewrites shared history |
| `git push <remote> +<refspec>` (for example `git push origin +main`) | a `+` refspec is a force push |
| `git push <remote> :<branch>`, `git push --delete` / `-d` | deletes a remote branch |
| `git push --mirror`, `git push --prune` | overwrites or deletes remote refs that have no local counterpart |
| `git reset` (any mode, any path, including `--hard`) | discards or unstages work another agent or the human may own |
| `git stash` (any form, including `git stash list`) | hides a sibling's in-flight edits from the tree |
| `git checkout -- <path>`, `git checkout .` | overwrites uncommitted edits |
| `git restore` | same effect as `checkout --` |
| `git clean` | deletes untracked files, which may be someone's new work |
| `git branch -D`, `git branch --delete --force`, `git branch -d -f` (any spelling of delete plus force) | deletes an unmerged branch |
| `git branch -M`, `git branch -C` | renames or copies over an existing branch |
| `git branch -f` / `--force <name> <start>` (no delete flag) | moves an existing branch to another commit |
| `git rebase -i` / `--interactive` | needs an interactive editor the agent does not have |

Allowed, for example: `git status`, `git diff`, `git log`, `git commit -m "x"`, plain `git push`,
`git push -u origin <branch>`, `git checkout -b <branch>`, `git worktree add <path> -b <branch>`,
`git branch <name>`, `git branch -d <merged-branch>`.

## What it does not cover

- `git switch` and `git checkout <branch>`: changing the branch under a shared tree.
- `git add` and `git commit`: staging or committing in a shared tree.

The `git-workflow` skill forbids all four in a shared working tree; the agent follows that rule
itself. The hook also cannot see git run indirectly: an alias, a script file, `Invoke-Expression`,
or a command built at run time gets around it. It is a guardrail against accidents, not a security
boundary.

How it matches: it reads `tool_input.command` from the hook JSON on stdin, blanks out quoted text (so a
commit message that mentions `git stash` passes), splits on `;`, `&&`, `||`, `|` and newlines, and
parses each git invocation's arguments after git's global options (`-C <path>`, `-c <k=v>`, ...).
Input the script cannot read (empty stdin, invalid JSON, no `tool_input.command`) is allowed: the script
itself exits 0 (fail open), as in the original. That is a different case from the hook failing to run;
see `onFailure` below.

No dependencies: Windows PowerShell 5.1 or PowerShell 7+. The original bash version needed `jq`.

## Enabling it (human only)

1. Copy `block-dangerous-git.ps1` to `<repo>\.claude\hooks\block-dangerous-git.ps1`.
2. Merge this into `<repo>\.claude\settings.json` (project scope; keep any existing `hooks` entries):

```json
{
  "hooks": {
    "PreToolUse": [
      {
        "matcher": "Bash|PowerShell",
        "hooks": [
          {
            "type": "command",
            "command": "pwsh",
            "args": ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", "${CLAUDE_PROJECT_DIR}/.claude/hooks/block-dangerous-git.ps1"],
            "timeout": 10,
            "onFailure": "block"
          }
        ]
      }
    ]
  }
}
```

This is exec form: with `args` set, Claude Code starts `pwsh` directly with each `args` element as one
argument, with no shell in between, and substitutes `${CLAUDE_PROJECT_DIR}` into the argument as plain
text, so a path with spaces needs no quoting. `Bash|PowerShell` covers both shell tools Claude Code
offers on Windows; both put the command line in `tool_input.command`. There is no `"shell"` key:
Claude Code ignores `shell` when `args` is set.

`"onFailure": "block"` (a field of the hook entry, next to `timeout`; values `"continue"` or `"block"`;
requires Claude Code v2.1.295 or later) makes a hook *failure* block the tool call. A failure is the
hook not starting (`pwsh` not installed, a wrong script path), a timeout, or an exit code other than
0 or 2. So **if `pwsh` is missing or the path is wrong, every Bash and PowerShell call is refused until
the human fixes the settings entry. That is by design**: without `onFailure`, a hook that cannot start
is a non-blocking error and every command, dangerous or not, would run unchecked. The refusal says
`failed; blocking because onFailure is "block"`. This is separate from the script's own exit 0 on input
it cannot read, which still lets that one call through.

If PowerShell 7 is not installed, use Windows PowerShell with the same arguments and the same
`"onFailure": "block"`: `"command": "powershell.exe"` and the identical `args` list. The same rule
applies: if `powershell.exe` cannot start, every Bash and PowerShell call is refused.

3. Check it from a PowerShell prompt in `<repo>`:

```powershell
'{"tool_input":{"command":"git stash"}}'  | pwsh -NoProfile -File .\.claude\hooks\block-dangerous-git.ps1; $LASTEXITCODE   # 2, BLOCKED on stderr
'{"tool_input":{"command":"git status"}}' | pwsh -NoProfile -File .\.claude\hooks\block-dangerous-git.ps1; $LASTEXITCODE   # 0
```

To change the list, edit the `switch` in `Test-GitArgs`.

Adapted from mattpocock/skills (MIT); see [ATTRIBUTION.md](../../ATTRIBUTION.md).
