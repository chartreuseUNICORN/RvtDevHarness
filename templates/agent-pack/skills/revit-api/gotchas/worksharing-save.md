# Worksharing, save and sync

Evidence tags: see SKILL.md §4. Agent rule first: never call `Save`, `SaveAs` or
`SynchronizeWithCentral` from agent-run code. Persisting a model is the human's decision.

- To block Save, SaveAs and Synchronize-with-central, cancel the pre-events `DocumentSaving`,
  `DocumentSavingAs`, `DocumentSynchronizingWithCentral` (only when `Cancellable`; a pre-event is not
  cancellable during application close). `DocumentSavingAsEventArgs` carries `IsSavingAsCentralFile`
  and `PathName`; `DocumentSavingEventArgs` has no members of its own. `[live 2024/2025]`; the
  application-close case is UNVERIFIED in the reference.
- Revit refuses a save inside an open API transaction before `DocumentSaving` fires (message in
  [transactions.md](transactions.md)), so a guard's log line appears only for saves outside a transaction.
  `[live 2024/2025]`
- Open workshared test models detached (`DetachAndPreserveWorksets`, detected via
  `BasicFileInfo.Extract`) so a test can never sync to a central; never save from a test. `[code]`
- `Document.Close(bool saveModified)` returns false if closing fails, a requested save fails, or an
  event handler cancels it `[doc]`. Behaviour for a never-saved created document, the active
  document, or during an open transaction group is UNVERIFIED.
- A created (unsaved) document's API title (`ProjectN`) can differ from the UI title bar and from a
  save-guard log (`Project(N+1)`). `[live 2024/2025]` Match created documents by object, not title.
- Worksharing side effects of API runs, and linked-model traversal through `RevitLinkInstance`, are
  UNVERIFIED: no recorded extractor walks links.
