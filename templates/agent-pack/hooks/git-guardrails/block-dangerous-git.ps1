# block-dangerous-git.ps1 - Claude Code PreToolUse hook (INERT until a human wires it in; see README.md).
#
# Adapted from mattpocock/skills skills/misc/git-guardrails-claude-code/scripts/block-dangerous-git.sh
# (commit 5863806dd4e15c63174bee4e7515a4256792ecfa, MIT, Copyright (c) Matt Pocock). Changes: ported
# from bash+jq to PowerShell (no jq), parses git arguments instead of grepping the raw string, ignores
# text inside quotes (commit messages), and blocks the destructive subset of the git-workflow skill's
# shared-working-tree list (stash, reset, checkout -- / ., restore, clean) plus force pushes
# (--force*, -f, a +refspec), remote ref deletes (:refspec, --delete, --mirror, --prune), every forced
# branch operation (-D, --delete --force, -M, -C, -f/--force moving a branch) and rebase -i. Plain
# `git push`, `git branch <name>` and `git branch -d <merged>` are allowed. NOT
# covered: switch, checkout <branch>, add, commit (the skill forbids them in a shared tree; the agent
# follows that rule itself).
#
# Contract: reads the hook JSON on stdin, looks at .tool_input.command, exits 2 with a message on
# stderr to block, exits 0 to allow. Works on Windows PowerShell 5.1 and PowerShell 7+.

$ErrorActionPreference = 'Stop'

function Get-HookCommand {
    try {
        $raw = [Console]::In.ReadToEnd()
        if ([string]::IsNullOrWhiteSpace($raw)) { return $null }
        $json = $raw | ConvertFrom-Json
        if ($null -eq $json.tool_input) { return $null }
        return [string]$json.tool_input.command
    } catch {
        return $null   # unreadable input: allow (fail open), same as the original script
    }
}

# Replace quoted text with a placeholder so a commit message such as -m "undo git stash" never matches.
function Remove-QuotedText([string]$text) {
    $text = [regex]::Replace($text, '"(?:[^"\\`]|[\\`].)*"', ' QUOTED ')
    $text = [regex]::Replace($text, "'[^']*'", ' QUOTED ')
    return $text
}

# Returns a reason string when the git argument list is dangerous, else $null.
function Test-GitArgs([string[]]$tokens) {
    $i = 0
    # Skip git's global options: -C <path>, -c <k=v>, --git-dir/--work-tree <path>, --no-pager, -P ...
    while ($i -lt $tokens.Count -and $tokens[$i].StartsWith('-')) {
        if ($tokens[$i] -in @('-C', '-c', '--git-dir', '--work-tree', '--namespace')) { $i += 2 } else { $i += 1 }
    }
    if ($i -ge $tokens.Count) { return $null }
    $sub = $tokens[$i]
    $rest = @()
    if ($i + 1 -lt $tokens.Count) { $rest = $tokens[($i + 1)..($tokens.Count - 1)] }

    switch ($sub) {
        'push' {
            foreach ($a in $rest) {
                if ($a -like '--force*') { return 'git push --force' }
                if ($a -cmatch '^-[A-Za-z]*f[A-Za-z]*$') { return 'git push -f' }
                if ($a -eq '--delete' -or $a -cmatch '^-[A-Za-z]*d[A-Za-z]*$') { return 'git push --delete (remote branch delete)' }
                if ($a.StartsWith('+')) { return 'git push +refspec (force push)' }
                if ($a.StartsWith(':')) { return 'git push :refspec (remote branch delete)' }
                if ($a -ceq '--mirror') { return 'git push --mirror (overwrites and deletes remote refs)' }
                if ($a -ceq '--prune') { return 'git push --prune (deletes remote branches)' }
            }
        }
        'reset'   { return 'git reset (any mode, any path)' }
        'stash'   { return 'git stash (any form)' }
        'clean'   { return 'git clean' }
        'restore' { return 'git restore' }
        'checkout' {
            if ($rest -contains '--') { return 'git checkout --' }
            if ($rest -contains '.')  { return 'git checkout .' }
        }
        'branch' {
            # Any force spelling is blocked: with a delete it drops an unmerged branch (-D, --delete --force),
            # with -M/-C it overwrites an existing branch, and on its own (-f/--force <name> <start>) it moves
            # an existing branch to another commit.
            foreach ($a in $rest) {
                if ($a -ceq '--force') { return 'git branch --force (deletes, overwrites or moves a branch)' }
                if ($a -cmatch '^-[A-Za-z]+$' -and $a -cmatch '[DMCf]') {
                    return 'git branch -D / -M / -C / -f (deletes, overwrites or moves a branch)'
                }
            }
        }
        'rebase' {
            foreach ($a in $rest) {
                if ($a -eq '--interactive' -or $a -cmatch '^-[A-Za-z]*i[A-Za-z]*$') { return 'git rebase -i' }
            }
        }
    }
    return $null
}

$command = Get-HookCommand
if ([string]::IsNullOrWhiteSpace($command)) { exit 0 }

$scrubbed = Remove-QuotedText $command
# Split into simple commands on ; && || | and newlines, then inspect every git invocation.
foreach ($segment in ($scrubbed -split '(?:&&|\|\||[;|\r\n])')) {
    $tokens = @($segment -split '\s+' | Where-Object { $_ -ne '' })
    for ($t = 0; $t -lt $tokens.Count; $t++) {
        $name = [System.IO.Path]::GetFileName($tokens[$t].Trim('&', '(', ')'))
        if ($name -ieq 'git' -or $name -ieq 'git.exe') {
            $after = @()
            if ($t + 1 -lt $tokens.Count) { $after = $tokens[($t + 1)..($tokens.Count - 1)] }
            $reason = Test-GitArgs $after
            if ($reason) {
                [Console]::Error.WriteLine("BLOCKED: '$command' matches '$reason'. This repo's git guardrails forbid it in a shared working tree; ask the human to run it if it is really needed.")
                exit 2
            }
            break
        }
    }
}
exit 0
