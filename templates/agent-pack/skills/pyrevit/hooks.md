# Hooks, routes server and agent runtime

## Hooks

- A `hooks\` folder (at bundle, panel, tab or extension level) holds scripts named after an event,
  e.g. `doc-opened.py`, `view-activated.py`, `command-before-exec[ID_INPLACE_COMPONENT].py` (the
  bracket scopes it to one command id).
- There is no exhaustive published list of event names. pyRevit's `pyRevitDevHooks.extension\hooks\`
  has one example per event; registration lives in `pyrevitlib\pyrevit\loader\hooks.py`. Names seen
  there include `app-idling, app-init, doc-changed, doc-closing, doc-created, doc-creating,
  doc-opened, doc-opening, doc-printed, doc-printing, doc-saved, doc-saved-as, doc-saving-as,
  doc-synced, doc-syncing, family-loaded, family-loading, file-exported, file-exporting,
  file-imported, file-importing, link-opened, link-opening, view-activated, view-activating,
  view-exported, view-exporting, view-printed, view-printing, type-duplicated, type-duplicating,
  worksharing-ops-progress-changed`, and the bracketed `command-before-exec[...]`,
  `command-can-exec[...]`, `command-exec[...]`. The list is incomplete (UNVERIFIED beyond these);
  whether an unbracketed `command-before-exec.py` works is UNVERIFIED.
- In DB-only `Application_*` hooks, `HOST_APP.uidoc` and `HOST_APP.doc` are `None`: use
  `EXEC_PARAMS.event_doc` or `revit.doc`, and switch on `__eventsender__`.
- Hooks fire on every matching event while the extension is loaded, for every document.
  Keep them fast, never open a dialog (a hook is not a human-clicked button; see the `rvtharness`
  skill's dialog rule), never start a long transaction, and never save from one.
- Security (inference, not a pyRevit statement): any installed extension's hooks and `startup.py`
  run code automatically on document open, save or sync. Tell the human to review a third-party
  extension before its path is added.

## Routes server (HTTP API) - off by default; the human decides

- What it is: `routes.API(name)` with `@api.route(pattern, methods=[...])`; a handler taking `uiapp`
  runs in the Revit API context through an ExternalEvent.
- Config section `[routes]`: `enabled` default **false**, `host` default `127.0.0.1` (loopback),
  `port` default 48884 (each running Revit needs its own), `core_api` default false.
- The server is a plain threaded HTTP server. A search of its source for token, auth or origin
  checks found none (UNVERIFIED as a positive statement; the handler file was not read, and
  `router.py` was read only for `_cast_value`).
  If `host` is set to empty it binds `0.0.0.0`. The router evaluates cast segments with
  `eval("%s(%s)" % (cast, val))` for `int|float|double|bool` segments (source: `_cast_value` in
  `pyrevitlib/pyrevit/routes/server/router.py`, pyRevit `develop`; read at source level, not run).
- Consequence: when enabled, any local process (or any network client, if `host` changed) that
  reaches the port can run every registered route inside Revit.
- Agent rule: never enable routes, never change `host`/`port`, never write a route as a way for the
  agent to reach Revit. Use the harness tools (`rvtharness` skill). If routes is already enabled,
  say so to the human and do not use it.

## Agent runtime (experimental) - off by default; the human decides

- Enabled by `pyrevit configs agent enable` and wired to a client by `pyrevit mcp install claude`.
  Policy `readonly|ask|auto`, default `ask`; changes are approved in Revit. It never starts in an
  elevated Revit. It is independent of the routes server.
- "Model data leaves the machine and is recorded locally": run records are stored in plaintext under
  `%APPDATA%\pyRevit\agent` for at least 14 days. CLI: `pyrevit agent run <script_file> [--mode]
  [--engine] [--timeout]`, `pyrevit agent runs`, `pyrevit agent show <run_id>`.
- Long loops are watchdog-limited under the agent runtime only; for normal buttons that limit is
  UNVERIFIED (assume none: a long loop blocks Revit).
- Agent rule: never run `pyrevit configs agent enable`, `pyrevit mcp install`, or `pyrevit agent run`.
  Sending model data to a model provider is a data-handling decision only the human makes.
