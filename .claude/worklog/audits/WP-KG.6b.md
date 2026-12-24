# Audit WP-KG.6b: change relay, app-event sink, HarnessCore wiring

Auditor: fresh context, 2026-12-17. Scratch copy: b5f8ca7 plus the 6 in-scope files plus KG.6a's 4 files.

## Verdict: FAIL (1 major; the spec prescribed the faulty rule)

What holds:
- **Kernel contract:** composite = ONE kernel sink, owner-scoped, rail-bracketed, revoked on throw. Children are isolated per child; the previous sink's behaviour is preserved (MessagesTests unchanged).
- **Wiring order:** the slot is filled before Subscribe. Stop disposes the registration, clears the slot, then Shutdown(900). The reload overlap is safe (one UI work item).
- **Mid-build changes are not lost:** Journal.Clear plus Enabled happen before the build thread; events and step 0 share the UI thread.
- **Event handling:** event args are never retained; R23 RawId is used; linked, untracked and negative ids are dropped.
- **Idle:** budget correct; WantsIdle gated on !IsBuilding && Source != null; pump exceptions contained.
- **Mutants:** 4 of 6 killed. M2 (adapter mapping) and M6 survive: not unit-observable.
- **Verification:** filtered 87 passed; full 3192 passed, 0 failed; matrix 15/15; Mcp and Tests.Revit build.

| id | sev | finding | disposition |
|---|---|---|---|
| F1 | major | Dropping RolledBack/GroupRolledBack is wrong. PreviewSandbox and PySandbox let the inner transaction COMMIT inside a kernel TransactionGroup, then roll the group back; the same happens when a user cancels an edit mode. The sink records the inner commit's deletes and drops the reversal, so the pump writes delete-node for an element the model still has. Reproduced at relay level | 6b-fix: RolledBack/GroupRolledBack become a re-read (new GraphChangeKind.RolledBack, handled like Undone/Redone). Test: Committed{del 7} + RolledBack{7} drains as an upsert, no delete |
| F2 | minor | Document key and two id-set copies are computed before the tracked check | 6b-fix: `relay.IsTracked(key)` early-out before Copy |
| F3 | note | Swallowed sink faults are invisible | 6b-fix: Interlocked fault counter on the relay; status wiring in a later GraphOps WP (KG.4 carry) |
| F4 | note | `_graphSlot.Target = null` is defence in depth; unit-unobservable | none |
| F5 | note | The operation→kind mapping is Revit-side and untestable | 6b-fix: Revit-free `GraphChangeRelay.KindFromOperationName(string)`, table-tested; the adapter feeds `e.Operation.ToString()` |
| F6 | note | A cancelled DocumentClosing drops pending ids and flags needs-rebuild (fails safe) | live row L4d |

Live rows added for KG.8:
- L4a: preview delete, then rollback; the wall stays in the graph. Same for keep=false Python.
- L4b: cancel an edit mode.
- L4c: an untracked project's change writes nothing and logs no overrun.
- L4d: a cancelled close.
- L7a: journalOff after reload-core.
- L8a: R23 undo of a creation.
L4 is reworded: "after a preview the graph equals the model".
