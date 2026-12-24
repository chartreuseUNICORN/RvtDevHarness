# Session directory: letting agents find and name the right Revit

Status: IMPLEMENTED on 2026-12-24 (SD-1 to SD-5); the live checks in §8 are PENDING. §2 describes `main` at `890e00a`,
before this change.
Related: `docs\agent-loop-design.md` §7.2 (findings 1.3c-i F6, 1.3c-ii F4 and F9), `CONNECTIONS.md`
("Several Revit sessions"), PR 13 (document navigation).

## 1. Summary

The harness already registers every Revit session on disk. Agents cannot see that register through MCP, and
once two sessions are up the MCP bridge refuses every call, including the one that would list them.

The change:

1. **A directory.** A `harness_sessions` MCP tool and an `rvtharness sessions` verb list every live session with
   an id, Revit year, window title and MCP state. Both work with zero, one or many sessions.
2. **An explicit `session` argument** on every tool that touches Revit. It is optional while there is one session
   and required when there are several. There is no hidden "current session".
3. **One session per MCP server.** Each server acts only on the Revit that started it.
4. **Every answer says which session it came from.**

This needs a CLI and MCP redeploy but no shim change, so no `install-shim` and no Revit restart. A small,
optional shim follow-up is in §7.

## 2. What happens today

### 2.1 What is registered

`SessionStamp` writes `%LOCALAPPDATA%\RvtDevHarness\sessions\<pid>.json` at Revit startup, with pid, Revit
version, shim version and hash, start time, `httpPort` and `mcpPort`. It has nothing a person would recognise:
no document and no window title.

### 2.2 The port is not a reservation

`McpServerLauncher` takes the first free port from 51200 to 51249 when the human clicks **MCP Server**. The port
therefore records click order. The same Revit can get a different port next time, and a client configured
with a fixed `http://127.0.0.1:51200/mcp` reaches whichever session clicked first. The session token also
changes on every Revit start, so a truly fixed port would still not give a client a lasting connection.

**Conclusion:** leave port allocation alone. Ports stay an internal detail that the directory looks up.

### 2.3 Where agents get stuck

Each row is read from the code at `890e00a`. None was reproduced live, because only one Revit was running.

| # | Situation | Result | Source |
|---|---|---|---|
| P1 | Two sessions have MCP ON | Every MCP call fails with "relaunch this bridge with --pid", even `harness_status`, and even when the call carries `pid`. The bridge picks a session before it looks at the arguments. | `SessionLocator.Locate`, `BridgeCore.CallToolAsync` |
| P2 | The error in P1 | Lists bare pids, prefixed with "MCP server is not active, click 'MCP Server'". The advice is wrong and the agent cannot act on it. | `BridgeCore.NotActiveMessage` |
| P3 | `--pid` in the client config | Goes stale at every Revit restart, and changing it means restarting the client. | `BridgeOptions.RevitPid` |
| P4 | Two sessions open, only one has MCP ON | The bridge connects, but a call without `pid` exits 7 "Multiple Revit sessions found". The server knows its own Revit pid and uses it only for its exit watchdog. | `ServeOptions.RevitPid`, `HarnessToolArgs.AddTarget` |
| P5 | Session A's server is called with `pid` = B | It runs against B, even if B's MCP button is OFF. The button does not limit which Revit an MCP client can reach. | `CliToolRunner`, `SessionToken.ForPipe` |
| P6 | Two sessions of the same year | `status` shows them as identical apart from pid and port. | `StatusCommand.DescribeSession` |
| P7 | Session A closes while B is open | The bridge silently moves to B. A tool result does not say that the session changed. | `BridgeCore.EnsureConnectedAsync` |
| P8 | A stamp is read while the shim is rewriting it | The read can throw or see a partial file. `RevitDiscovery` does not catch the `IOException`, and `SessionStamp.Save` is not atomic. | `SessionStamp.ListAll`, `Save` |

P1 is about to become the normal case. The unpushed `feat/onstart-settings` work includes starting the MCP
server with Revit, after which any two open Revits both have MCP ON.

## 3. How other tools do it

| Tool | Discovery | Choosing | Lesson |
|---|---|---|---|
| [bimwright/rvt-mcp](https://github.com/bimwright/rvt-mcp) (Revit) | Per-session discovery files; `revit_list_available_targets` returns id, pid, year and window title | Binds automatically only when exactly one matches, otherwise `AMBIGUOUS_TARGET`. After a restart it returns `TARGET_CHANGED` until confirmed. | Closest precedent. Window title is the useful label; never rebind silently. |
| [Autodesk Revit MCP server](https://help.autodesk.com/cloudhelp/ENU/ADSKMCP-RevitMcp/files/revitmcp_tools.html) | `get_running_revit_instances` returns process id and open document name | Not documented on that page | Autodesk also identifies a session by pid plus document. |
| [Unity MCP](https://coplaydev.github.io/unity-mcp/guides/multi-instance) | `Name@hash` ids in an instances resource | Sticky `set_active_instance`, plus a per-call override | Ids beat ports. Sticky state is tied to one client connection. |
| [AnkleBreaker Unity MCP](https://glama.ai/mcp/servers/AnkleBreaker-Studio/unity-mcp-server/tools/unity_select_instance) | Lists instances | Sticky, but tells agents that share a process to pass the target on every call | Sticky selection is unsafe when agents share a bridge. |
| [Claude Code's JetBrains plugin](https://code.claude.com/docs/en/jetbrains) | A lock file per IDE with an ephemeral port and a fresh token | `/ide` | Same shape as our stamps: the file is the directory, the port is throwaway. |

The [2026-07-28 MCP specification](https://blog.modelcontextprotocol.io/posts/2026-07-28/) removed protocol-level
sessions and recommends that a server "mint an explicit handle from a tool and have the model pass it back as an
argument". That is the design below.

## 4. Design

### 4.1 Session id

`<year>-<pid>-<4 hex>`, for example `2024-56060-a3f1`. The suffix is derived from the stamp's `startedUtcTicks`, so
an id kept across a Revit restart stops matching even if Windows reuses the pid. An unknown id is always an error,
never a fallback to another session. The id identifies a session and grants nothing; the token still does that.

### 4.2 The directory

`harness_sessions` (MCP, read-only, no arguments) and `rvtharness sessions [--json]` share one `SessionDirectory`
class in the CLI project. Example entry:

```json
{
  "session": "2024-56060-a3f1",
  "revitVersion": "2024",
  "pid": 56060,
  "windowTitle": "<Revit main window title>",
  "startedUtc": "2026-12-24T17:20:11Z",
  "mcp": "on",
  "mcpPort": 51200,
  "problem": null
}
```

- **Passive.** It reads the process list, stamps, pipe existence and window titles. It sends no request, reads no
  token and never waits for Revit's UI thread, so it answers while Revit is busy or showing a dialog.
- **`windowTitle`** comes from Windows (`Process.MainWindowTitle`), so the shim need not change. It is a hint:
  .NET [guesses the main window](https://devblogs.microsoft.com/oldnewthing/?p=106192), and an open dialog or
  floating view may be picked instead. It can be null. For exact documents and paths, call `revit_doc_list`
  (PR 13) with the chosen `session`.
- **`mcpPort` is output only.** The human sees the same number on the ribbon button (`ON :51200`), so "use the one
  that says 51201" works. No tool accepts a port, which keeps the 1.3c-i F6 rule.
- **Sessions with MCP OFF** are listed over MCP with year, pid and `"mcp": "off"`, but no window title: the human
  has not turned MCP on there. The CLI shows titles for all sessions.
- **`problem`** explains entries that cannot be used, such as a missing pipe or a stamp older than the process
  that now owns the pid.

The bridge answers `harness_sessions` itself, without connecting to any server. This is what makes it work in P1
and when nothing is ON.

### 4.3 Choosing a session

Every tool that touches Revit gains an optional `session` string. The bridge applies these rules, in order:

| Case | Behaviour |
|---|---|
| `session` given and its MCP is ON | Use it. |
| `session` given but unknown or closed | Refuse: `session-gone`. |
| `session` given but its MCP is OFF | Refuse: `mcp-off`, naming the session whose button to click. |
| No Revit is running | Refuse: `no-revit`. |
| Omitted, no session has MCP ON | Refuse: `mcp-off`, listing any that could be turned on. |
| Omitted, one session has MCP ON | Use it, subject to the next row. |
| Omitted, one ON, but this bridge has already used a different session | Read-only tools proceed. Tools that can change something refuse with `session-changed` until `session` is passed. |
| Omitted, several have MCP ON | Refuse: `ambiguous-session`. |

- Refusals use exit 7 (`no-revit` uses exit 2), so `ExitCodes` is unchanged. Each carries the code above as
  `errorCode` plus the directory entries as `sessions` in `structuredContent`, so an agent recovers in one more
  call. In all of them nothing was run.
- The bridge passes the session it chose on to the server, also when the caller named none. The bridge only dials a
  port, and another Revit's server may have taken that port over; it then refuses with `session-mismatch`.
- When another session's file cannot be read, a tool that can change something needs an explicit `session`.
- Contradicting selectors are `session-mismatch`; a selector of the wrong JSON type is `bad-arguments`. So is any
  argument the tool's schema does not declare, because the server would ignore a misspelled `session`.
- A server that fails during a call is `mcp-unreachable` (exit 1). The call may have reached Revit, so the message
  says to check the model before repeating a change. A rejected token is `unauthorized` (exit 10).
- The `session-changed` rule fixes P7. It lasts for the bridge's lifetime rather than clearing after one refusal,
  because another conversation on the same bridge could otherwise use up the warning.
- `pid` and `revitVersion` keep working as selectors, so existing prompts do not break. If they contradict
  `session` or match several sessions, the call refuses. The tool descriptions will recommend `session` only.
- `--pid` on the bridge stays as a hard pin for people who want one.
- Tools that do not touch Revit (`harness_build`, `harness_test`, `harness_config`, `harness_logs`) and the
  resources do not need `session`. With several servers ON the bridge uses the lowest pid. All servers normally
  serve the one `repo` in `mcp.json`; the exception is a Revit started before that key was edited (§7).

**Why not a sticky `select_session`?** One bridge process can serve several conversations (Claude Desktop) or
several subagents (Claude Code). One agent's selection would silently redirect another agent's write.

### 4.4 One session per server

`serve` already receives `--pid`. It will use it as the target for every tool, and refuse a `session`, `pid` or
`revitVersion` that names a different Revit. It also refuses `--pipe` and `--port` smuggled in through a tool's text
arguments. CLI messages that list sessions carry no window titles here, because they could name a session whose MCP
is OFF. This fixes P4 and P5.

**Behaviour change:** today an MCP client can reach a Revit whose MCP button is OFF by passing its pid to another
session's server. After this, each Revit needs its own button ON. The CLI is unaffected and can still target any
session.

The bridge will keep one connection per session instead of one in total. A failure on one leaves the others alone.

### 4.5 Every result names its session

`structuredContent` gains `session` and `revitVersion` on every tool that touches Revit, and the audit log records
the id. The result gets a separate text block, for example `Session: 2024-56060-a3f1 (Revit 2024)`, so the verb's own
output still parses as before. A wrong target is then
visible on the first call.

### 4.6 CLI

- `rvtharness sessions` prints the directory. Exit 0 whenever the listing worked, even if it is empty.
- `--session <id>` is accepted wherever `--pid` is. Together with `--pipe`, `--port`, or a `--pid` or
  `--revit-version` that names something else, it is refused (`preview --clear` included).
- "Multiple Revit sessions found" lists id, year and window title for each.
- `status` keeps its current JSON and adds `session` to each entry.

## 5. Security notes for the auditor

- No tool gains a port, pipe or endpoint argument. `session` is matched against ids the directory produced and
  never parsed into a path, port or pid.
- The gate, Save/Sync guard, preview and token code do not change.
- Window titles contain file names chosen by other people. Strip control characters, cap the length, and describe
  the field as data in the tool description.
- A same-user process can still forge a stamp (1.3c-ii F4, accepted). A forged stamp for a non-Revit pid stays
  excluded. The directory must take the pid from the file name and process list, never from the stamp body.
- The bridge starts answering one tool itself. That handler must stay passive: no token, no socket, no CLI verb
  that contacts Revit.
- Every literal occurrence of the session token is redacted from what a server returns, in errors and in successful
  replies. A hostile server could still return it re-encoded.
- §4.4 narrows what an MCP client can reach.

## 6. Work packages

All go on this branch, one commit or more per package. Files marked * are on the `security-executor` list in
`CLAUDE.md`; the auditor pass on SD-3 and SD-4 should be blocking.

| WP | Scope | Main files | Restart needed |
|---|---|---|---|
| SD-0 | Spike on Windows: window titles for Revit home screen, open model, open dialog, floating view and a Revit run as administrator | none | none |
| SD-1 | `SessionDirectory`, session id, stale-stamp check, tolerant stamp reads in the CLI project (P8, reader side; `Protocol` stays untouched, because changing it would force a shim reinstall) | `Cli\SessionDirectory.cs` (new), `Cli\CliEnvironment.cs`, `Cli\RevitDiscovery.cs` | none |
| SD-2 | `sessions` verb, `--session`, clearer ambiguity errors | `Cli\Commands\` (`RunPlumbing.ResolveTarget` is the shared entry), `Cli\Snippets\SnippetPlumbing.cs` | none |
| SD-3 | Server uses its own session; `session` argument; session named in every result | `Mcp\HarnessTools.cs`, `HarnessToolArgs.cs`, `CliToolRunner.cs`, `ServeHost.cs`* | MCP redeploy |
| SD-4 | `harness_sessions` in the bridge, routing rules, one connection per session; a 401 reported as exit 10 instead of "not active" (1.3c-ii F9) | `Mcp\BridgeCore.cs`*, `SessionLocator.cs`, `McpClientUpstream.cs`*, `StaticCatalog.cs` | MCP redeploy |
| SD-5 | Skill, agent pack, `CONNECTIONS.md`, `templates\README.md`: "list sessions first, then pass `session`" | docs only | none |

SD-1 and SD-2 are useful alone. SD-3 and SD-4 must ship together, because the bridge and server are the same exe.
"MCP redeploy" means the ribbon button OFF, MCP clients closed and `install-mcp`; Revit stays open.

**Order against other work**

- **PR 13** (document navigation) and **PR 15** (startup settings) were merged first; the five `revit_doc_*` tools take
  `session` too.
- **`chore/cli-on-path`** edits `CONNECTIONS.md`, `templates\README.md` and the skill, so SD-5 will need a merge.

## 7. Optional shim follow-up

Not required for the above. Add these to the next change that already needs `install-shim`:

- Write the stamp atomically (temporary file, then replace), which closes the writer side of P8.
- Add the served repo to the stamp, so the directory can show it when sessions differ.
- Show the session id in the MCP button's tooltip.

## 8. Verification

**Unit tests (no Revit):** id stability and changes across restart; pid reuse; partial and locked stamps; every row in
§4.3; two in-process servers behind one bridge, with calls interleaved; one server dying while the other works; a
foreign `pid` refused by `serve`; `harness_sessions` with 0, 1 and 2 sessions; titles with control characters.
Existing tests that pin the tool count need updating. The usual definition of done in `CLAUDE.md` also applies.

**Live checks (human at Revit):**

| # | Check | Expected |
|---|---|---|
| L1 | Two Revits of the same year with different models, both MCP ON; ask the agent to list sessions | Two entries, told apart by window title |
| L2 | Ask for the wall count in one named model | The agent passes the right `session`; the result names it |
| L3 | Call a tool without `session` | `ambiguous-session` with both entries; nothing runs in either Revit |
| L4 | Turn MCP OFF in one, then target it by `session` and by `pid` | Refused both ways; nothing runs |
| L5 | Close the session in use, leaving the other open, then ask for a change without `session` | `session-changed`; the other model is untouched |
| L6 | Open a dialog in one Revit and list sessions | The list still returns promptly |
| L7 | Restart one Revit and reuse its old id | `session-gone` |
| L8 | List sessions with a floating view, on the Revit home screen, and with a Revit run as administrator (SD-0) | A useful title or none; never an error |

**Log**

- 2026-12-24, Revit 2024.3 and 2025.4 open, CLI `sessions` only: window titles read `Autodesk Revit 2024.3 - [AISC 10.5 -
  3D View: {3D}]` and `Autodesk Revit 2025.4 - [Home]`, so a title names the open document and its active view (part of
  L8). L1 to L7 have not been run.

## 9. Decisions (approved with the build, 2026-12-24)

1. **`session` on each call, with no sticky selection** (§4.3). Costs agents one argument; removes cross-agent
   mix-ups.
2. **Each Revit needs its own MCP button ON** (§4.4). Closes the P5 path, which someone may be relying on.
3. **MCP-OFF sessions are listed without a window title** (§4.2).
