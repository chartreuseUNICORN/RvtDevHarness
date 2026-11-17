# RS-14 — Revit API facts for Phase 1.5 (WP-1.10, 1.11b, 1.12)

Source: `revit-api` skill references, Revit 2024 index only (`C:\Users\mattycakes\.claude\skills\revit-api\references\2024\`). Produced 2026-11-16 by revit-api-researcher. Revit 2025 parity UNVERIFIED for every item. The index carries names, parameter lists and one-line summaries only (no return types, exceptions or remarks).

## Live probes required (fold into the deferred H1 session / H1.5)
- P14-1: which of NewProjectDocument / NewFamilyDocument / NewProjectTemplateDocument / EditFamily raise DocumentCreated vs DocumentOpened (log Title, IsFamilyDocument, Status). Blocks 1.11b.
- P14-2: add-in `CustomCtrl_` id format and whether an external command can be posted (= H1-D12.23). Blocks 1.10.
- P14-3: PostCommand timing beyond "when control returns from the current API context".
- P14-4: whether Revit ever passes null commandData.
- P14-5: Document.Close(false) on an untitled created document and on the active document. Blocks 1.11b.
- P14-6: stable identity for comparing e.Document across events (reference vs Equals). Blocks 1.12.
- All of the above on Revit 2025.

## 1. DocumentCreated
- `Autodesk.Revit.ApplicationServices.md:9`: `E: ...Application.DocumentCreated — Subscribe to the DocumentCreated event to be notified immediately after Revit has finished creating a new document.` DocumentOpened is listed separately (`:11`); ControlledApplication copies at `:170-175`.
- `Autodesk.Revit.DB.Events.md:50-51`: `T: DocumentCreatedEventArgs`, no members of its own. Base members: `:307` `P: RevitAPIPostDocEventArgs.Document — The document associated with the event.`; `:311` `P: RevitAPIPostEventArgs.Status — Indicates whether the action ... succeeded, failed, or was cancelled`; `:301-303` RevitAPIEventStatus Cancelled/Failed/Succeeded.
- UNVERIFIED: that DocumentCreatedEventArgs derives from RevitAPIPostDocEventArgs (no inheritance data in the index).
- Creation methods (`Autodesk.Revit.ApplicationServices.md`): `:75` NewFamilyDocument(System.String); `:76-77` NewProjectDocument(UnitSystem) and NewProjectDocument(System.String); `:78` NewProjectTemplateDocument(System.String). `Autodesk.Revit.DB.3.D-I.md:799`: `M: Document.EditFamily(Autodesk.Revit.DB.Family) — Gets the document of a loaded family to edit.`
- UNVERIFIED: which of these raise DocumentCreated; whether EditFamily raises DocumentOpened instead (probe P14-1).

## 2. PostCommand / LookupCommandId
- `Autodesk.Revit.UI.md:1466`: `M: UIApplication.PostCommand(Autodesk.Revit.UI.RevitCommandId) — Posts the command to the Revit message queue to be invoked when control returns from the current API context.`
- `:1447`: `M: UIApplication.CanPostCommand(Autodesk.Revit.UI.RevitCommandId) — Identifies if the given command can be posted, using PostCommand.`
- `:1109`: `M: RevitCommandId.LookupCommandId(System.String) — Looks up and retrieves the Revit command id with the given id string.` `:1110` LookupPostableCommandId(PostableCommand); `:1113`, `:1115` properties Id, Name.
- `:1518`, `:1537`: UIControlledApplication also has PostCommand/CanPostCommand; also `Autodesk.Revit.VSTA.md:24,43`.
- Verified only to the summary: the posted command runs after the current API context returns, i.e. after the run's bracket.
- UNVERIFIED: the add-in id form `CustomCtrl_%CustomCtrl_%<tab>%<panel>%<button>` (not in references; repo candidate `CustomCtrl_%CustomCtrl_%Add-Ins%RvtDevHarness%RvtDevHarnessOpenGate` at `tests\h1-fixtures\snippets\d12-23-e1-postcommand-query.cs:9`; repo says take it from the journal, `docs\h1-verification-fixtures.md:829-837`); whether PostCommand may be called from IExternalEventHandler.Execute/IExternalCommand.Execute; whether an external command can be posted at all (H1-D12.23, no result recorded yet).

## 3. Telling a PostCommand run from a click; null commandData
- `Autodesk.Revit.UI.md:316`: `M: IExternalCommand.Execute(Autodesk.Revit.UI.ExternalCommandData,System.String@,Autodesk.Revit.DB.ElementSet)`; `:213-217` ExternalCommandData has Application, JournalData, View.
- UNVERIFIED: any documented member distinguishing a posted command from a click (none found in ExternalCommandData, RevitCommandId, UIApplication).
- UNVERIFIED: whether commandData is ever null. Repo conventions: `src\RvtDevHarness.Shim\AcceptChangeCommand.cs:28` uses `commandData?.Application`; `ReRunLastCommand.cs:68` dereferences without a check.
- Inference (unverified): a null check only defends against a direct `new OpenTransactionGateCommand().Execute(null, ...)` call, which needs the shim type to resolve (CLAUDE.md: shim stays unresolvable from hot-loaded code; Python can still import it). It does not defend against PostCommand.

## 4. Document.Close(bool)
- `Autodesk.Revit.DB.3.D-I.md:791`: `M: Document.Close(System.Boolean) — Closes the document with the option to save.` Repo usage: `src\RvtDevHarness.Shim\PySandbox.cs:644` calls `d.Close(false)` and treats the result as bool (return type not in index).
- UNVERIFIED: closing a never-saved created document; active-document restriction; exceptions; Close(true) on an untitled document (probe P14-5).

## 5. DocumentSaving / DocumentSavingAs
- Events: `Autodesk.Revit.ApplicationServices.md:19-20` (Application), `:190-192` (ControlledApplication); `Autodesk.Revit.DB.3.D-I.md:781-782` both events also on Document (per-document subscription possible).
- `Autodesk.Revit.DB.Events.md:119` DocumentSavingEventArgs, no own members; `:114-116` DocumentSavingAsEventArgs declares IsSavingAsCentralFile, PathName. Base: `:315` `P: RevitAPIPreDocEventArgs.Document`; `:319` `M: RevitAPIPreEventArgs.Cancel — When the event is cancellable, may call the Cancel() method to cancel it.`; `:296` `P: RevitAPIEventArgs.Cancellable`; `:295` `M: RevitAPIEventArgs.IsCancelled`.
- Repo usage confirms: `src\RvtDevHarness.Shim\SaveSyncGuard.cs:141,146` read `e.Document`; `:155-168` `Block(RevitAPIPreEventArgs? args, ...)` checks Cancellable then Cancel(). Comment at `:150`: not cancellable during application close (not in references).
- Per-document refusal pattern: in the existing handler, `if (scriptDocs.Contains(e.Document) && e.Cancellable) e.Cancel();`. Stable identity choice UNVERIFIED (probe P14-6); DocumentClosing has a DocumentId field (`Autodesk.Revit.DB.Events.md:48`).
