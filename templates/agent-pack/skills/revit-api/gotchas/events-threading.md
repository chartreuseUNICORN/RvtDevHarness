# Events, ExternalEvent, Idling and threading

Contents: threading and ExternalEvent · Idling · document events · failures and dialogs ·
PostCommand · lifetime.

Evidence tags: see SKILL.md §4.

## Threading and ExternalEvent

- Call the Revit API only from Revit's main thread inside a valid API context. From a background
  thread, a `Task` or a modeless WPF/WinForms handler it throws `InvalidOperationException`.
  UNVERIFIED as a quoted source, but every recorded add-in treats it as an invariant.
- Marshal work onto the API thread with `ExternalEvent.Create(IExternalEventHandler)` + `Raise()`.
  Exact shapes, identical on 2024 and 2025 `[code]`: `static ExternalEvent Create(IExternalEventHandler handler)`
  (the only overload), `ExternalEventRequest Raise()`,
  `static ExternalEvent CreateJournalable(IExternalEventHandler handler)`, `bool IsPending`,
  `void Dispose()`. The handler implements `void Execute(UIApplication app)` and `string GetName()`.
- `ExternalEvent.Raise()` from a non-UI thread (for example a pipe server thread) works; no Idling
  fallback was needed. `[live 2024]` (One design note still calls this "unverified"; the later live
  register supersedes it.)
- Revit services an `ExternalEvent` only at idle. A raised event that never runs has two causes: a
  modal dialog is open, OR Revit sits in an active command waiting for input (a pick tool armed,
  sketch mode). Tell them apart by enumerating the Revit process's visible top-level windows
  (`EnumWindows` filtered by pid): extra windows mean a dialog; only the main frame means the human
  should click the drawing area and press Esc. `[live 2024]` with Revit `Responding` true.
- An `Execute` that is already running cannot be aborted after the caller times out. Use one work-item
  slot, answer "busy" while it is occupied, and skip abandoned items that have not started; when the
  modal clears, the queued item fires, is skipped, and the next request runs clean. `[live 2024]`
- The managed thread that runs `OnStartup` is the thread that runs `Idling` and
  `ExternalEvent.Execute` (thread id 1 on both Revits). `[live 2024/2025]`

## Idling

- Keep `Idling` handlers short and flag-checked, and split long work across invocations.
  `UIApplication.Idling` is "raised only when the Revit UI is in a state where the user could
  successfully click on an API command button"; handlers may modify any non-read-only document but
  must open their own transaction; a slow handler makes Revit feel slow.
  `IdlingEventArgs.SetRaiseWithoutDelay()` asks for a prompt next call. `[doc]`
- Older guidance says Idling fires only "while Revit is idle and the UI has focus". "UI has focus" is
  not in the Autodesk remark; the remark's wording above is the current best reading, and whether
  focus matters is UNVERIFIED.

## Document events

- Treat `DocumentChanged` as read-only ("designed to allow you to keep external data in synch"). To
  change the database in response, use an `IUpdater`. `[doc]`
- In `DocumentClosing` do not modify the document and avoid the API calls its remark forbids (they
  throw). It is cancellable except while the application is closing; check `Cancellable`. `[doc]`
- `DocumentOpened` fires even when the open failed or was cancelled; check `Status` and start no
  transactions on failure. `[doc]`
- Subscribe on the right object `[code]`: `Application` and `ControlledApplication` expose
  `DocumentChanged`, `DocumentOpened`, `DocumentClosing`, `DocumentClosed`, `FailuresProcessing`,
  `ApplicationInitialized`; `Document` exposes `DocumentClosing`, `DocumentSaving`,
  `DocumentSavingAs` and the saved events; `Idling` and `DialogBoxShowing` live only on
  `UIApplication` and `UIControlledApplication`.
- Use `Application.OpenDocumentFile`. `ControlledApplication.OpenDocumentFile` does not exist in the
  2024 or 2025 `RevitAPI.dll` (reflection), even though a generated reference index has listed it.
  See the `revit-api` SKILL.md on probing listed members.
- Do not rely on a stable identity for `e.Document` across events (reference equality versus
  `Equals`) until probed; key per-document logic on something verified, such as
  `DocumentClosing.DocumentId` (an `int`). UNVERIFIED.
- Subscribe/unsubscribe rules outside an API context are undocumented for `DocumentChanged`,
  `DocumentOpened`, `DocumentClosing` and `Idling`. Subscribe in `OnStartup` and unsubscribe at
  shutdown. UNVERIFIED beyond that pattern.

## Failures and dialogs

- Handle `FailuresProcessing` with
  `FailuresProcessingEventArgs.SetProcessingResult(FailureProcessingResult)`: `Continue=0`,
  `ProceedWithCommit=1`, `ProceedWithRollBack=2`, `WaitForUserInput=3`; unset means `Continue`.
  `[code]`
- `DialogBoxShowing` is not cancellable. Dismiss with
  `DialogBoxShowingEventArgs.OverrideResult(System.Int32)`; valid values depend on the dialog type
  (DialogBox: any non-zero; MessageBox: standard ids such as IDOK, IDCANCEL; TaskDialog: standard
  plus Revit custom ids). `[doc]`

## PostCommand

- `UIApplication.PostCommand(Autodesk.Revit.UI.RevitCommandId)` runs the target add-in command as if
  the user clicked its ribbon button, after the current API context returns. A posted command for a
  hidden or replaced button was silently dropped. `[live 2024/2025]` Consequence: a ribbon button is
  NOT proof that a human acted. Never post another add-in's commands, and never use it to reach a
  human-only control (it once opened a harness safety gate with no click, and that path is now
  refused).
- No member was found that distinguishes a posted command from a click, and `commandData` being
  non-null in a ribbon command is not guaranteed. UNVERIFIED.

## Lifetime

- Create `ExternalEvent`s, `IUpdater`s, `DockablePane`s and long-lived event subscriptions in
  `IExternalApplication.OnStartup`. WHY: they outlive any reloadable load context, and some (dockable
  panes) can only be registered at startup. `[code]` Hot-loaded code must not own them; see the
  `rvtharness` skill.
