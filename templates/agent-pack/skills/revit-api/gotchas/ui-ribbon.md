# UI, ribbon, WPF and dialogs

Evidence tags: see SKILL.md §4.

- Show no `TaskDialog`/`MessageBox` from code that runs on automation paths (commands an agent runs,
  event handlers, external-event handlers). WHY: a modal blocks the UI thread and every external
  request times out. Log instead.
- Return an EMPTY `message` from a ribbon command that returns `Result.Cancelled` or `Result.Failed`;
  Revit shows any non-empty `message` in a modal dialog. Log the reason instead. `[live 2024/2025]`
  Whether `Result.Failed` with an empty message still raises Revit's own error dialog is UNVERIFIED.
- Grey out or hide an add-in `PushButton` at runtime with `RibbonItem.Enabled` / `RibbonItem.Visible`;
  no ribbon rebuild needed. `[live 2024]`; one record labels the same rows "2024/2025" while another
  says 2025 was pending, so treat 2025 as UNVERIFIED.
- Give ribbon commands that must work with no open document an `AvailabilityClassName`
  (`IExternalCommandAvailability` returning true); otherwise Revit disables them. The command then
  owns its null-document safety. `[live 2024]`
- Register a `DockablePane` in `OnStartup`; registration fails after startup completes. `[code]`
- Route modeless WPF click handlers and pane code through an `ExternalEvent` (they are outside API
  context; see [events-threading.md](events-threading.md)). Check `Dispatcher.CheckAccess()` before touching WPF from
  another thread. A `DispatcherTimer` poll is one working way to sync model selection into a pane.
  `[code]`
- Refresh the view with `UIDocument.RefreshActiveView()` from the UI thread after changing overlay
  data; the frame is not redrawn otherwise. `[code]`
- Ribbon chrome injection: `Autodesk.Windows.ComponentManager.Ribbon` (AdWindows.dll, shipped with
  Revit; reference it through the reference-only `Nice3point.Revit.Api.AdWindows` package with
  `ExcludeAssets=runtime`, so nothing lands in bin). The options-bar slot is the unnamed
  `UIFramework.DialogBarControl` under the `Grid` named `rootGrid`: insert an Auto row at index 2,
  shift children with row > 1 down, add a `ContentPresenter`; on hide restore the control's ORIGINAL
  `Height` (normally NaN). Match `DialogBarControl` by type name so a missing type degrades instead of
  throwing. `[live 2024]` AdWindows and UIFramework members are NOT in the generated API reference;
  treat them as UNVERIFIED unless a sample proves them.
- The ribbon visual tree may not exist during `OnStartup`; attach lazily on first use with bounded
  retries. `[live 2024]`
