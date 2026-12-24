# Connecting an MCP client to RvtDevHarness

This page explains how to connect Claude Desktop (and Claude Code) to a live Revit session through the
harness's MCP server. For the tool catalogue and how the tools map to CLI verbs, see the `rvtharness`
skill's "MCP" section (`.claude\skills\rvtharness\SKILL.md`). For the design, see §20 of the design doc.

## How the pieces connect

```
Claude Desktop ──stdio──▶ RvtDevHarness.Mcp.exe stdio        (the bridge; Claude Desktop starts it)
                               │  loopback HTTP + session token
                               ▼
                          RvtDevHarness.Mcp.exe serve        (child process started by Revit's ribbon "MCP Server" button)
                               │  same code path as the rvtharness CLI
                               ▼
                          shim inside Revit  ──▶ gate / Save/Sync guard / query sandbox / preview
```

- **Claude Desktop only launches stdio servers.** It reads them from `claude_desktop_config.json`. Its
  "custom connector" UI is for remote servers, so it cannot attach to the harness's local HTTP server
  directly. The `stdio` bridge fills that gap.
- **The bridge owns no port.** It finds the running Revit session from the session stamp the shim
  publishes, then dials the port the ribbon server bound (51200 by default; it tries the next ports up
  to 51249 if that one is taken). It reads the per-session token the same way. You never configure a
  port or token in Claude Desktop.
- **The bridge connects lazily and reconnects on its own.** While Revit is closed or the ribbon server
  is off, Claude Desktop still lists the tools, but every call returns an error saying to click the
  ribbon's "MCP Server" button.

## One-time setup

### 1. Build and deploy the MCP server

From the repo root:

```powershell
dotnet build src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug
dotnet run --project src\RvtDevHarness.Cli -- install-mcp
```

This copies the server to `%LOCALAPPDATA%\RvtDevHarness\mcp\RvtDevHarness.Mcp.exe`, which is where the
ribbon button and the client configs expect it. `install-mcp` refuses while any `RvtDevHarness.Mcp`
process is running, because Windows locks the exe. Before running it:

- Turn the ribbon "MCP Server" button OFF in Revit. Revit itself may stay open.
- Fully quit Claude Desktop from the system-tray icon. Closing the window is not enough; the bridge keeps
  running.
- Close every Claude Code session that has the `rvtharness` server connected.

### 2. Tell the server which repo it serves

Create or edit `%LOCALAPPDATA%\RvtDevHarness\mcp.json` so it is ONE JSON object with both keys:

```json
{
  "repo": "C:\\Users\\<you>\\source\\repos\\vibe-coding\\RvtDevHarness",
  "allowedRepos": ["C:\\Users\\<you>\\source\\repos\\vibe-coding\\RvtDevHarness"]
}
```

- `repo` is the folder whose `hotreload.json` the ribbon-launched server uses.
- `allowedRepos` is the human-maintained allow-list. The server refuses to start (it exits 7 and the
  button never reads ON) if `repo` is missing or not on the list. No tool call can pick a different repo.
- Optional: `"port": 51300` moves the base port. `install-mcp --port N --repo DIR` writes `port` and
  `repo` for you, but you add `allowedRepos` by hand.
- Restart Revit after you first write the `repo` key.

### 3. Add the server to Claude Desktop

**Option A: let the CLI merge it (recommended).**

```powershell
dotnet run --project src\RvtDevHarness.Cli -- install-mcp --write-desktop-config
```

This merges one `mcpServers.rvtharness` entry into `%APPDATA%\Claude\claude_desktop_config.json`. It
keeps every other key and every other server, backs the file up first as
`claude_desktop_config.json.bak-<UTC timestamp>`, and creates the file if it does not exist. If the
bridge is already running (so a redeploy would be refused), add `--config-only`. That writes the config
without redeploying, as long as step 1 has run at least once.

**Option B: edit the file yourself.** In Claude Desktop, choose Settings → Developer → Edit Config, or
open `%APPDATA%\Claude\claude_desktop_config.json` directly. Add this entry inside `mcpServers`, next to
any servers already there:

```json
{
  "mcpServers": {
    "rvtharness": {
      "command": "C:\\Users\\<you>\\AppData\\Local\\RvtDevHarness\\mcp\\RvtDevHarness.Mcp.exe",
      "args": ["stdio", "--repo", "C:\\Users\\<you>\\source\\repos\\vibe-coding\\RvtDevHarness"]
    }
  }
}
```

- Use absolute paths with escaped backslashes. Claude Desktop does not expand `%LOCALAPPDATA%` or
  `${...}`.
- Leave out the `"type": "stdio"` key. Claude Code's `.mcp.json` uses it; Claude Desktop's config does
  not.
- `--repo` is accepted for compatibility but is not used by any tool. The server's repo comes from
  `mcp.json` (step 2).
- To print the exact entry for this machine without writing anything, run
  `install-mcp --config-only --print-config`.

### 4. Restart Claude Desktop

Quit it from the tray and start it again. It reads the config only at startup.

## Every session

1. Start Revit and approve the security dialog if it appears. It only appears after a shim reinstall.
2. On the RvtDevHarness ribbon panel, click **MCP Server**. Its caption changes to show it is on and the
   port it bound, for example `(ON :51200)`.
3. In Claude Desktop, the `rvtharness` tools appear under the connectors/tools menu. Ask it to run
   `harness_status`; a working connection returns `exitCode: 0` with the Revit pid, the gate state and
   the Save/Sync guard state.

The order does not matter. If Claude Desktop is already open when you click the button, the bridge
connects on the next tool call.

## The rails still apply

The MCP tools are a front end for the same CLI verbs, so nothing changes about what the model may do:

- Only you can open the transaction gate or lift the Save/Sync guard, by clicking the ribbon in Revit.
  No tool can do either.
- With the gate closed, `revit_eval` previews the change instead of applying it. Review the light-blue
  overlay and click **Accept** or **Reject** on the options bar under the ribbon.
- `revit_query` always runs read-only.

## Several Revit sessions

Each Revit runs its own MCP server, so click **MCP Server** in every Revit you want the agent to use. A
server only ever acts on the Revit that started it: a session whose button is OFF cannot be reached over MCP.

You do not configure anything per session. The agent calls `harness_sessions`, which lists every running
Revit with an id, year, window title and MCP port, and passes the id as `session` on each call:

| Session id | What you see in Revit |
|---|---|
| `2024-56060-a3f1` | Revit 2024, window title `... [Tower.rvt - 3D View: {3D}]`, button `(ON :51200)` |
| `2024-61244-09be` | Revit 2024, window title `... [Garage.rvt - Level 1]`, button `(ON :51201)` |

- So you can say "use the Tower model" or "use the one on 51201".
- With one session ON the agent can leave `session` out. With several, a call without it is refused and
  nothing runs.
- If the session in use closes and another is still open, a call that could change something is refused
  until the agent names the session. It never moves to another model silently.
- The id changes when Revit restarts. An old id is refused, never matched to another session.
- Every result that came from a Revit names its session.
- The window title is a hint: Windows may report an open dialog instead of the main window. Titles of
  sessions with MCP OFF are not shown over MCP. `rvtharness sessions` prints the same list with every title.

To tie one client to one Revit, add `"--pid", "<revitPid>"` to `args`. The pid changes at every Revit
start, so this is rarely worth it.

## Claude Code

This repo's checked-in `.mcp.json` already starts the bridge for Claude Code. It uses the portable
`${LOCALAPPDATA}` and `${CLAUDE_PROJECT_DIR:-.}` spellings, which Claude Code expands and Claude Desktop
does not. Approve the project server when Claude Code asks, then check it with `/mcp`. Other ways to
wire it up:

- In another repo: `install-mcp --write-mcp-json [PATH]` writes the same portable entry.
- For your user only: run the `claude mcp add rvtharness -- "<exe>" stdio --repo "<repo>"` command that
  `install-mcp --print-config` prints.

## Troubleshooting

| What you see | Cause | Fix |
|---|---|---|
| No `rvtharness` tools in Claude Desktop | Config not read, or invalid JSON | Fully quit and restart Claude Desktop; check the file parses; check that `command` points at the deployed exe |
| Every call says the RvtDevHarness MCP server is not active | Revit closed, or the ribbon button is OFF | Start Revit and click **MCP Server** |
| The button never reads ON | `mcp.json` has no `repo` key, or `repo` is not in `allowedRepos` (server exits 7) | Fix `mcp.json` (step 2), restart Revit, click the button again |
| `install-mcp` says `RvtDevHarness.Mcp is running` | The ribbon server or a client's bridge holds the exe | Turn the button off, quit Claude Desktop from the tray, close Claude Code sessions; or use `--config-only` if you only need the config |
| Exit code 10 (`unauthorized`) | The CLI/MCP build and the installed shim are out of step on the session token | Close Revit, run `install-shim` and `install-mcp` from the same build, restart Revit |
| Exit code 8 (`gate-closed`) from `revit_run` | The gate is closed | Open the gate on the RvtDevHarness ribbon in Revit |
| `ambiguous-session` | Several sessions have the MCP server ON and the call named none | The agent passes `session` with an id from the answer; tell it which model you mean |
| `mcp-off` for a Revit that is open | That Revit's own button is OFF | Click **MCP Server** in that Revit |
| `session-gone` | That Revit was closed or restarted | The agent lists the sessions again |
| `session-changed` | The session used before is gone and another is open | Confirm which model you mean; the agent passes its id |
| `session-mismatch` | The call named two different sessions, or `--pid` ties this client to another one | The agent passes only `session`; remove `--pid` from the client config |

Claude Desktop writes one log per MCP server under `%APPDATA%\Claude\logs\` (`mcp-server-<name>.log`).
The ribbon server's activity is in the shim log, which `rvtharness logs` shows; look for
`MCP server started on 127.0.0.1:<port>`.
