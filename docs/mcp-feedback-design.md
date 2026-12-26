# MCP results, eval feedback and API lookup

What an agent is told after it runs code in Revit, and how it finds the right API before it does. CLI and MCP only: no
shim, Core or Protocol change, so installing it needs `rvtharness install-mcp` and no Revit restart.

## 1. Problems

- An `eval --transaction` could report success and keep nothing: a `return` left before the commit, and the status of
  `Commit()` was not read. Revit's warnings were dropped.
- An exception after a change came back as `SEHException`, because the rollback threw its own.
- Compiler errors named lines of the generated wrapper, inside a build log.
- Sixteen tool descriptions repeated the exit-code list. Claude Code cuts a description at 2 KB without saying so.
- A result over 16 KB lost its middle, and every result carried its output twice.
- Every snippet cost a `dotnet build`.

## 2. How a snippet runs

`SnippetWrapper` puts the agent's code in its own method, so `return` only leaves that method, and marks it with `#line`,
so every error names the agent's own line. `SnippetRuntime` is C# source compiled into each eval and preview. It:

- commits, and fails the call when the status is not `Committed`;
- records every failure Revit posts, for its own transaction (`IFailuresPreprocessor`) and for ones the snippet opens
  (`Application.FailuresProcessing`), and removes its event handlers in a `finally`;
- rolls an error back without Revit's dialog, which would block every request;
- keeps a change that only has warnings, and reports them; `on_warning=rollback` undoes it instead;
- records an exception before it rolls back, so a second exception cannot replace it;
- watches `DocumentChanged` to say whether anything was kept;
- runs a lazy result (`Select`, `Where`) before the commit and while it still listens, because it can edit the model.

It is hot-loaded code and holds no rail. The gate, the query sandbox and the preview rollback are the shim's, unchanged.

The CLI (`SnippetFeedback`) reports it with `--json` as `change` (`kept`, `rolled_back`, `none`, `unknown`),
`diagnostics` (stage `compile`, `exception` or `revit`; severity, code, message, transaction, line, source, element ids,
count), `total` and `next`. `unknown` means the code may have run unseen: a timeout, a connection lost after
the request was sent, or a preview the shim could not confirm it undid. A preview only undoes the active document, so a
change it made in another open one is reported as `kept`.

## 3. Results

Some clients show the model only `structuredContent`, others only the text. Each is complete by itself and holds the
output once, in `output`.

| Field | Meaning |
|---|---|
| `ok`, `exitCode`, `exitName` | as before |
| `output` | replaces `stdout` and `stdoutTail`; for snippets, the snippet's own answer |
| `stderr` | only when there is some; at most its last 4,096 characters |
| `error` | `{name, retry}`; `retry` is `after_fix`, `after_user` or `later` (replaces `errorCode`) |
| `next` | the next step, when there is one |
| `truncated`, `result_id`, `next_offset`, `total_length` | the rest is read with `harness_result` |

`harness_result` pages through the last 20 long results, held in the memory of the process that made them. Every tool
publishes this envelope as its output schema. The bridge remembers which session holds a result, so reading on needs no
`session`.

What the exit codes mean is said once, in the server instructions. A test keeps the instructions and every description
under 2,000 characters.

`session` is the only way to choose a Revit: `pid` and `revitVersion` left the schemas. Bridge and server refuse an
argument a tool does not have, because the SDK drops one silently. The bridge still sends `pid` for servers older than
`session`; a server accepts it only when it is its own Revit's. The bridge refuses `on_warning` for a server too old to know it,
because that server would keep the change.

## 4. Compiling in the MCP process

`InProcessSnippetCompiler` uses the references the scratch project's build resolved (`snippet-refs.txt`, written by the
project), so it cannot disagree with `dotnet build`. The first snippet of a Revit year still runs that build. Measured on
a 4-core Linux container with five years at once: 75 to 320 ms per snippet, against 2.1 to 4.2 s for the build. The CLI verbs still
use `dotnet build`. Each MCP process writes its snippets to its own folder (`mcp-<pid>`), so two Revits of one year cannot
load each other's code.

## 5. `revit_api`

`search`, `member` and `check`, answered from the same reference assemblies and their XML documentation. It runs nothing
in Revit, so the bridge answers it itself and it works with Revit closed. A compile error about a wrong name or call
carries the closest real members in `suggestions`.

## 6. Live checks (human, in Revit)

The unit tests run the generated code against a stand-in for the Revit API, and compile it against the real API of 2023
to 2027. These need a real Revit:

| # | Check | Expected | Result |
|---|---|---|---|
| F1 | Gate open, `revit_eval` with a transaction that adds a wall and then returns a value | The wall exists; `change: kept` | |
| F2 | The same, with two identical walls in one place | The wall is kept; a warning with both element ids | |
| F3 | F2 with `on_warning: rollback` | No wall; the call fails; `change: rolled_back`; no dialog | |
| F4 | A change that Revit refuses with an error | No dialog, no timeout; the error in `diagnostics` | |
| F5 | Add a wall, then throw | The thrown exception with its line, not `SEHException` | |
| F6 | F2 and F4 with a transaction the snippet opens itself | As F2 and F4 | |
| F7 | F2 as a preview, then Accept | The warning is reported in the preview; Accept works | |
| F8 | After F2, `doc.GetWarnings()` | Lists the warning for the kept change | |
| F9 | F1 to F6 on Revit 2024 (net48) and 2025 (net8) | The same on both | |
| F10 | Ten evals in a row | No stale load (exit 6), no growing `alcLeaks` | |
| F11 | A snippet that commits inside a `TransactionGroup` and rolls the group back | `change` is not `kept` | |
| F12 | Two transactions with one name; the second is refused | The call fails, `change: kept`, "Part of the change WAS kept" | |
| F13 | A preview that edits a second open document | `change: kept`, and `next` names the other document | |

Not covered: naming the dialog that blocks Revit after a timeout needs a shim change.
