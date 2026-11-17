# Transactions, sub-transactions and transaction groups

Evidence tags: see SKILL.md §4.

- Open a `Transaction` for every model change, including parameter sets, deletes and pinning. Read-only
  access needs none. WHY: "Regardless of the mode a document is opened with, the model can only be
  modified inside an open transaction." `[doc]`
- Never nest a `Transaction` in a `Transaction`. A `SubTransaction` lives inside an open `Transaction`.
  A `TransactionGroup` can be started only when no transaction is started; it can start inside another
  group, and inner groups must finish before the outer one ends. `[doc]`
- End every `TransactionGroup` explicitly with `Commit`, `RollBack` or `Assimilate`. A bare `using` is
  not enough: the class remark says to "always call either Commit, RollBack, or Assimilate explicitly
  before the group object gets destroyed". `RollBack` is legal only after all inner groups and
  transactions finished, and a rolled-back group cannot be redone. `[doc]`
- Use `Assimilate()` to merge a group's committed transactions into one undo item. The name passed to
  `Start(string)` is used only for an assimilated group. `[doc]`, one undo item per document seen
  `[live 2024/2025]`.
- `SetClearAfterRollback` and `SetFailureHandlingOptions` exist only on `Transaction`, not on
  `TransactionGroup`. Configure silent rollback on the inner `Transaction`: `FailureHandlingOptions`
  with `SetClearAfterRollback(true)` plus an `IFailuresPreprocessor`. `[code]`
- For a dry run that must never raise a dialog, attach an `IFailuresPreprocessor` that records
  failures, deletes warnings and returns `ProceedWithRollBack` on errors. WHY: a modal failure dialog
  blocks the UI thread, so every external request times out. `[live 2024]`
- When recording changes from `DocumentChanged` around a group-rollback dry run, count only
  `UndoOperation.TransactionCommitted`. The group's own rollback raises `TransactionGroupRolledBack`
  for the same ids and would double-report. Values: `TransactionCommitted=0`,
  `TransactionRolledBack=1`, `TransactionGroupRolledBack=2`, `TransactionUndone=3`,
  `TransactionRedone=4`. `[live 2024]`; the API docs are silent on whether a group rollback raises
  `DocumentChanged` at all.
- Call `Document.Regenerate()` only inside an open transaction; it threw outside one. `[live 2024]`
- Do not wrap `LoadFamily` in your own transaction when loading into a project; it manages its own.
  An unsaved family document loads through the doc-to-doc overload. `[live 2024]`
- Expect Revit to refuse `Save`/`SaveAs` while an API transaction phase is open:
  `Operation is not permitted when there is any open transaction phase started by API client.` It
  fires before `DocumentSaving`, so an event-based save guard never sees it. `[live 2024/2025]`
- Treat `Document.IsModifiable` as dynamic: it changes many times in a document's life, and a document
  can be non-modifiable even with a transaction open `[doc]`. What it reads between
  `TransactionGroup.Start()` and the first `Transaction.Start()` is UNVERIFIED.
- Do not open another transaction inside `IUpdater.Execute`; updaters run inside the committing
  transaction. UNVERIFIED (common guidance, no source quoted).
- Check the `TransactionStatus` returned by `Transaction.Start()` (`TransactionStatus.Started`) and
  `RollBack()` otherwise. Start and commit only in a valid API context (command `Execute`, an event
  handler, `IExternalEventHandler.Execute`, an in-Revit test body); elsewhere `Start()` throws.
  `[code]`
