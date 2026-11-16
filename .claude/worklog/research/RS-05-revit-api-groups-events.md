# RS-05 — Revit API: transaction groups, document lifecycle, application events

Date: 2026-11-09. Consumers: `PySandbox` (kernel-owned TransactionGroup around a Python run) and `AppEventRelay`
(startup event subscription). Line numbers are exact unless marked "approx".

**Questions asked** (from the RS-05 brief):
1. `TransactionGroup` members, nesting rules, rollback semantics, start-while-transaction-open.
2. `Document` members (`IsModifiable`, `IsReadOnly`, `IsLinked`, `IsFamilyDocument`, `IsValidObject`, `PathName`,
   `Title`, `Close(bool)`), and `Application.Documents` / `DocumentSet`.
3. `Application.OpenDocumentFile` overloads; `UIApplication.OpenAndActivateDocument` (contrast).
4. Events and args: `DocumentChanged`, `DocumentOpened`, `DocumentClosing`, `Idling`, and which object exposes each.
5. Threading/context rules and rollback-vs-DocumentChanged behaviour.
6. `DialogBoxShowing` / `OverrideResult`, `TaskDialogShowingEventArgs`, `FailuresProcessing` (signatures only).
7. `ElementId` 2024 vs 2025 value access (`Value` vs `IntegerValue`) and how the repo handles it.

**Versions and sources consulted**
- Installed Revit 2024 and 2025 under `C:\Program Files\Autodesk\Revit <year>\`. `RevitAPI.dll` and `RevitAPI.xml`
  for both years, `RevitAPIUI.xml` for both years (XML doc ids and remarks). Assembly versions: RevitAPI 2024 =
  24.3.30.0, RevitAPI 2025 = 25.4.20.0.
- Signatures for `RevitAPI.dll` were taken by reflection (public declared members, return and parameter types). The
  dump files are scratch copies at `%TEMP%\rs05\api2024.txt` and `%TEMP%\rs05\api2025.txt`; the line numbers cited as
  "reflection" point into those. Reflection is the only source of exact return types in this sheet.
- `RevitAPIUI.dll` could NOT be loaded for reflection (both years, under pwsh 7 and Windows PowerShell 5.1, with an
  AssemblyResolve hook). UI return types are therefore Unverified.
- Skill reference files: `C:\Users\mattycakes\.claude\skills\revit-api\references\2024\` only (no 2025 folder). Its
  index lists member names but not return types (`SKILL.md` line 26).
- Repo: `src\RvtDevHarness.Shim\` and `src\RvtDevHarness.Core\` at HEAD `feat/kernel-v3` (working tree clean at start).
- No web fetch was needed; every fact is local.

---

## Q1. `TransactionGroup`

- Constructors and methods (reflection, 2025; identical 2024 at the same line numbers): `TransactionGroup(Document document, string transGroupName)`,
  `TransactionGroup(Document document)`, `TransactionStatus Start()`, `TransactionStatus Start(string transGroupName)`,
  `TransactionStatus Commit()`, `TransactionStatus Assimilate()`, `TransactionStatus RollBack()`,
  `TransactionStatus GetStatus()`, `bool HasStarted()`, `bool HasEnded()`, `void SetName(string name)`,
  `string GetName()`, `void Dispose()`.
  - `%TEMP%\rs05\api2025.txt#L3-L15` (reflection); 2024 dump identical at these lines (diff showed only line 69 differing).
  - Local skill index agrees on names: `C:\Users\mattycakes\.claude\skills\revit-api\references\2024\Autodesk.Revit.DB.6.S-Z.md#L2311-L2322`.
- Properties (reflection): `bool IsValidObject {get}` (line 16), `bool IsFailureHandlingForcedModal {get; set}` (line 17). Skill: `Autodesk.Revit.DB.6.S-Z.md#L2323` ("Forces all transactions finished inside this group to use modal failure handling").
- Class remark (`T:Autodesk.Revit.DB.TransactionGroup`): "A transaction group controls whether transactions committed inside the group should stay committed or should be all discarded. If the group is committed, all the transactions remain committed, but if the transaction group is rolled back instead, all the inner, ..." — `C:\Program Files\Autodesk\Revit 2025\RevitAPI.xml#L27117-L27124`.
- Class remark, second half: "...to always call either `Commit`, `RollBack`, or `Assimilate` explicitly before the group object gets destroyed." — `RevitAPI.xml#L27140-L27141`. (Relevant to `using` blocks: the group must be ended explicitly.)
- `Start()` remark: "A transaction group can be started only when there is no transaction started currently. It can be started inside another transaction group. When groups are nested inside each other it is required that inner transaction groups are finished (i.e. rolled back, committed, ..." — `RevitAPI.xml#L27028-L27035` (the sentence is cut at the XML boundary of my read; the nesting rule is the same as the `RollBack` remark below).
- `RollBack()` remark: "Rolls back the transaction group, which effectively undoes all transactions committed inside the group." and "Note that once a group is rolled back, the undone transactions cannot be redone." and "RollBack can be called only when all inner transaction groups and transactions are finished, i.e. after they were either committed or rolled back." — `RevitAPI.xml#L26916-L26923`.
- `Assimilate()` remark: "After a successful assimilation the transaction group is committed. All transactions committed inside this group will be merged into one single transaction. The resulting undo item will bear this group's name." — `RevitAPI.xml#L26939-L26946`.
- `Start(string)` remark: "The name will be used only for a group that is assimilated at the end." — `RevitAPI.xml#L27009`.
- Repo usage (the verified-in-production pattern): `new TransactionGroup(doc, GroupName)` at `src\RvtDevHarness.Shim\PreviewSandbox.cs#L180`; `started = group.Start()` at `PreviewSandbox.cs#L185`; `var status = group.RollBack();` at `PreviewSandbox.cs#L276`; the `RollBack(TransactionGroup group, string title)` helper at `PreviewSandbox.cs#L258`. The group is rolled back on every exit path (comment at `PreviewSandbox.cs#L61-L66`).
- Repo usage for a transaction nested in a group: `new Transaction(doc, TransactionName)` at `src\RvtDevHarness.Shim\QuerySandbox.cs#L92`, `tx.Start()` at `QuerySandbox.cs#L97`, `tx.RollBack()` at `QuerySandbox.cs#L128`. The `PreviewSandbox` comment says the previewed snippet "needs its OWN transaction to commit ... the group rolls that commit back wholesale" (`PreviewSandbox.cs#L61-L66`).
- Document-level rule that constrains group use: "Regardless of the mode a document is opened with, the model can only be modified inside an open transaction." — `RevitAPI.xml#L270958`.

**Version notes (Q1):** All `TransactionGroup` members above have identical reflected signatures in 2024 (24.3.30.0) and 2025 (25.4.20.0). Remark text was read from the 2025 XML only; the 2024 XML was not diffed for remark text.

---

## Q2. `Document` members and `Application.Documents`

- `bool IsModifiable {get}` (reflection, 2025 line 85). Remark: "Identifies if the document is modifiable. ... Value of this property changes dynamically multiple times within the life-time of an open document. ... Furthermore, even with a transaction open, the model is not always modifiable. ... An attempt to modify a non-modifiable document will result in throwing a ModificationOutsideTransactionException." — `RevitAPI.xml#L270951-L270962`; reflection `%TEMP%\rs05\api2025.txt#L85`.
- `bool IsLinked {get}` (2025 line 81). Remark: "Identifies if a document is a linked RVT." — `RevitAPI.xml#L270910`.
- `bool IsFamilyDocument {get}` (2025 line 89). Remark: "Identifies if the current document is a family document." — `RevitAPI.xml#L271210`.
- `bool IsReadOnly {get}` (line 83); `bool IsReadOnlyFile {get}` (line 82); `bool IsValidObject {get}` (line 79); `bool IsModified {get}` (line 84). Remarks for `IsReadOnly` not read (Unverified text, signatures verified).
- `string Title {get}` (line 86); `string PathName {get}` (line 87); `Application Application {get}` (line 88). Remarks not read.
- `bool Close()` (line 74); `bool Close(bool saveModified)` (line 75). Remark: "Closes the document with the option to save. Indicates if the current document should be saved before close operation. False if closing procedure fails or if saving of a modified document was requested (saveModified = True) but failed. Also returns False if closing is cancelled by an external application during 'DocumentClosing' event. When function succeeds, True is returned. The currently active document may not be closed by this function. It can only be closed via Revit's UI." — `RevitAPI.xml#L271423-L271430`. Reflection: `%TEMP%\rs05\api2025.txt#L75`.
- `Application.Documents`: `DocumentSet Documents {get}` (reflection, `Autodesk.Revit.ApplicationServices.Application`, line 100). Remark: "Returns a set of documents within Revit. This property can be used for the user to find all the document inside Revit." — `RevitAPI.xml#L257458-L257459`.
- `DocumentSet` enumeration members (reflection): `IEnumerator GetEnumerator()` (non-generic, line 53); `DocumentSetIterator ForwardIterator()` (line 51); `DocumentSetIterator ReverseIterator()` (line 52); `bool Contains(Document item)` (line 54); `bool Insert(Document item)` (line 55); `int Erase(Document item)` (line 56); `bool IsEmpty {get}` (line 57); `int Size {get}` (line 58). Because `GetEnumerator()` is non-generic, `foreach` needs an explicit `(Document)` cast on each item (inference from the signature; not stated in a remark).
- Repo usage: none of the shim files enumerate `Application.Documents` (grep of `src\` for `.Documents` found no use in these files). The "every open document" rule in `PySandbox` has no repo analog yet.

**Version notes (Q2):** Identical reflected signatures in 2024 and 2025 for every member above. The DocumentSet shape is the same in both.

---

## Q3. `OpenDocumentFile` and `OpenAndActivateDocument`

- `Application.OpenDocumentFile` overloads (reflection, 2025 lines 96-98; 2024 identical at 96-98):
  - `Document OpenDocumentFile(string fileName)` — line 96.
  - `Document OpenDocumentFile(ModelPath modelPath, OpenOptions openOptions, IOpenFromCloudCallback openFromCloudCallback)` — line 97.
  - `Document OpenDocumentFile(ModelPath modelPath, OpenOptions openOptions)` — line 98.
  - Skill corroboration: `C:\Users\mattycakes\.claude\skills\revit-api\references\2024\Autodesk.Revit.ApplicationServices.md#L81-L83`.
- **Discrepancy:** the skill index lists `ControlledApplication.OpenDocumentFile` overloads (`Autodesk.Revit.ApplicationServices.md#L284-L286`), but the reflected `ControlledApplication` in 2024 and in 2025 declares NO `OpenDocumentFile` method (only events in the 2025 dump at lines 113-125). Treat `ControlledApplication.OpenDocumentFile` as UNVERIFIED and use `Application.OpenDocumentFile` for `PySandbox`.
- `UIApplication.OpenAndActivateDocument` overloads (XML doc ids only; RevitAPIUI.dll not reflectable; return types and remarks Unverified):
  - `M:Autodesk.Revit.UI.UIApplication.OpenAndActivateDocument(Autodesk.Revit.DB.ModelPath,Autodesk.Revit.DB.OpenOptions,System.Boolean,Autodesk.Revit.DB.IOpenFromCloudCallback)` — `C:\Program Files\Autodesk\Revit 2025\RevitAPIUI.xml#L16851`.
  - `M:Autodesk.Revit.UI.UIApplication.OpenAndActivateDocument(Autodesk.Revit.DB.ModelPath,Autodesk.Revit.DB.OpenOptions,System.Boolean)` — `RevitAPIUI.xml#L16942`.
  - `M:Autodesk.Revit.UI.UIApplication.OpenAndActivateDocument(System.String)` — `RevitAPIUI.xml#L17035`.
- Contrast (from the 2025 XML doc-ids only): `OpenAndActivateDocument` is a `UIApplication` member that also activates the document in the UI, while `Application.OpenDocumentFile` is an API-only open. The "activate" semantics are inferred from the member name; the remark was not read. Unverified as a behavioural statement.

**Version notes (Q3):** `Application.OpenDocumentFile` identical 2024 and 2025. `OpenAndActivateDocument` doc ids exist in the 2025 XML; the 2024 XML was not checked for these ids.

---

## Q4. Events and event args

**Which object exposes which event (reflection, 2025 `RevitAPI.dll`):**
- `Application` (`Autodesk.Revit.ApplicationServices.Application`): `DocumentChanged` (line 111), `DocumentOpened` (line 103), `DocumentClosing` (line 105), `DocumentClosed` (line 104), `FailuresProcessing` (line 110), `ApplicationInitialized` (line 112), plus Saving/SavedAs/Synchronizing events. — `%TEMP%\rs05\api2025.txt#L101-L112`.
- `ControlledApplication` (`Autodesk.Revit.ApplicationServices.ControlledApplication`): same event set at lines 114-125, including `DocumentChanged` (line 125) and `DocumentClosing` (line 119).
- `Document` (`Autodesk.Revit.DB.Document`): `EventHandler<DocumentClosingEventArgs> DocumentClosing` (line 90), plus DocumentSaving/Saved/SavingAs/SavedAs (lines 91-94). — `api2025.txt#L90`.
- `UIApplication` and `UIControlledApplication` expose `Idling` and `DialogBoxShowing` (skill index only: `C:\Users\mattycakes\.claude\skills\revit-api\references\2024\Autodesk.Revit.UI.md#L1429`, `#L1435`, `#L1486`, `#L1498`). UI reflection failed, so the handler types are Unverified.
- Repo usage of the `ControlledApplication` path: `src\RvtDevHarness.Shim\PreviewStaleness.cs#L66` (`var controlled = application.ControlledApplication;`), `#L73-L74` (`controlled.DocumentChanged += OnDocumentChanged; controlled.DocumentClosing += OnDocumentClosing;`), `#L99-L100` (unsubscribe). `SaveSyncGuard.cs#L71` (`var controlled = application.ControlledApplication;`), `#L78-L80` (`controlled.DocumentSaving += ...`), `#L106-L108` (unsubscribe).

**`DocumentChanged` and `DocumentChangedEventArgs` (reflection, 2025 lines 18-26):**
- `ICollection<ElementId> GetAddedElementIds()` (line 20) and `ICollection<ElementId> GetAddedElementIds(ElementFilter filter)` (line 19).
- `ICollection<ElementId> GetModifiedElementIds()` (line 23) and `ICollection<ElementId> GetModifiedElementIds(ElementFilter filter)` (line 22).
- `ICollection<ElementId> GetDeletedElementIds()` (line 21).
- `Document GetDocument()` (line 24).
- `IList<string> GetTransactionNames()` (line 25). Remark: "Typically, there will be only one name in the array, because document changes mostly involve just one transaction" — `RevitAPI.xml#L259141-L259146` (approx start line; member at `RevitAPI.xml#L259143` area).
- `UndoOperation Operation {get}` (line 26). `RevitAPI.xml#L259235-L259237` ("The operation associated with this event").
- Declared on base class `RevitAPISingleEventArgs` (not further reflected).
- The `DocumentChanged` remark: "This event is raised whenever a Revit transaction is either committed, undone or redone. This is a readonly event, designed to allow you to keep external data in synch with the state of the Revit database. To update the Revit database in response to changes in elements, use the IUpdater framework." — `RevitAPI.xml#L255760-L255767`.
- `UndoOperation` enum (reflection, lines 30-35): `TransactionCommitted=0`, `TransactionRolledBack=1`, `TransactionGroupRolledBack=2`, `TransactionUndone=3`, `TransactionRedone=4`. Field remark for `TransactionGroupRolledBack`: "A transaction group was rolled back" — `RevitAPI.xml#L259266`.
- Repo usage: `PreviewSandbox.cs#L165-L168` (handler), `#L177` (`app.DocumentChanged += handler;`), `#L227` (`-=`). `PreviewSandbox.cs#L321-L323` (`Collect(e.GetAddedElementIds(), added);` etc.), `PreviewSandbox.cs#L294-L300` (comment: "its operation must be TransactionCommitted - the sandbox's own rollback raises TransactionGroupRolledBack for the same ids, and counting that would double-report every change").

**`DocumentOpened` and `DocumentOpenedEventArgs`:**
- Event: `Application.DocumentOpened` (line 103) and `ControlledApplication.DocumentOpened` (line 117), reflection.
- `DocumentOpenedEventArgs` declares no members of its own in the reflection dump (base `RevitAPIPostDocEventArgs`, not reflected). Remark: "This event is raised immediately after Revit has finished opening a document. It is raised even when document opening failed or was cancelled (during DocumentOpening event)." and "Check the 'Status' field in event's argument to see whether the action itself was successful or not." and "This event is not cancellable, for the process of opening document has already been finished." — `RevitAPI.xml#L255229-L255246` (approx end).

**`DocumentClosing` and `DocumentClosingEventArgs`:**
- `int DocumentId {get}` (reflection, line 29). — `api2025.txt#L28-L29`. Base `RevitAPIPreDocEventArgs` not reflected (so `Document`, `Cancellable`, `Cancel` are not reflected here).
- Remark: "This event is raised when Revit is just about to close a document. This event is cancellable, except when it is raised during close of the application. Check the 'Cancellable' property of event's argument to see whether it is cancellable or not. When it is cancellable, set the 'Cancel' property in event's argument to True to cancel it." — `RevitAPI.xml#L76712-L76718` (the `ControlledApplication.DocumentClosing` member, approx for the sub-lines).
- Restriction remark: "The document may not be modified during this event." and "The following API functions are not available for the current document during this event: ... Exception will be thrown if any of the above methods is called during this event." — `RevitAPI.xml#L76712-L76724` (approx; the list of forbidden calls is in the `<ul>` at ~L76724, including `Document.Close`, `Document.Save`, `Document.SaveAs`).

**`Idling` (UI assemblies):**
- `UIApplication.Idling`: XML member `E:Autodesk.Revit.UI.UIApplication.Idling` at `C:\Program Files\Autodesk\Revit 2025\RevitAPIUI.xml#L16699`. Remark: "Subscribe to the Idling event to be notified when Revit is not in an active tool or transaction. This event is raised when it is safe for the API application to access the active document between user interactions." — `RevitAPIUI.xml#L16699-L16706`.
- `UIControlledApplication.Idling`: `RevitAPIUI.xml#L16403` (approx for the remark block at `#L16403-L16420`): "Handlers of this event are permitted to make modifications to any document (including the active document), except for documents that are currently in read-only mode." and "In order to change a document, you must begin a new transaction for that document. This transaction will appear in the Revit undo stack and may be undone by the Revit user."
- `IdlingEventArgs.SetRaiseWithoutDelay()`: skill `C:\Users\mattycakes\.claude\skills\revit-api\references\2024\Autodesk.Revit.UI.Events.md#L109-L111`; XML doc `RevitAPIUI.xml#L18618-L18622` ("Sets the next invocation of the idling event to be called promptly, rather than relying on the default recurrence of idling from the Revit application."). Return type: Unverified (UI reflection failed).

**Which object exposes `Idling` (answer to the question):** `UIApplication` and `UIControlledApplication` (both UI assembly). `ControlledApplication` and `Application` do NOT expose `Idling` in the DB-assembly reflection dump. The `Idling` member on `UIControlledApplication` is confirmed only by XML doc id (`RevitAPIUI.xml#L16403`) and the skill index (`UI.md#L1498`).

**Version notes (Q4):** Event declarations and args identical in 2024 and 2025 by reflection (RevitAPI.dll). `UndoOperation` enum values identical (reflection, both years). Remark text quoted from 2025 XML only.

---

## Q5. Threading and context rules

- `DocumentChanged` is read-only: "This is a readonly event, designed to allow you to keep external data in synch with the state of the Revit database." — `RevitAPI.xml#L255760-L255767`.
- `DocumentOpened`: "Handlers of this event are permitted to make modifications to any document (including the active document), except for documents that are currently in read-only mode." — `RevitAPI.xml#L255229` block. Also: "If the action was not successful, the document may not be modified and new transactions may not be started." (same block, approx).
- `DocumentClosing`: "The document may not be modified during this event." — `RevitAPI.xml#L76712` block (approx sub-line). Also the forbidden-call list (see Q4).
- `Idling`: handlers may modify documents, "except for documents that are currently in read-only mode", and must open their own transaction — `RevitAPIUI.xml#L16403-L16420`.
- `FailuresProcessing`: "Handlers of this event have a limited ability to modify the document and/or failures in it, using provided restricted failures accessor interface." — `RevitAPI.xml#L76886-L76893` (approx).
- Whether `DocumentChanged` fires for a `TransactionGroup` rollback: **API docs are silent**. The `UndoOperation.TransactionGroupRolledBack` enum exists (`RevitAPI.xml#L259266`), which implies a `DocumentChanged` event carrying that operation. The repo asserts this in `PreviewSandbox.cs#L294-L300` ("the sandbox's own rollback raises TransactionGroupRolledBack for the same ids"). This is a repo claim, not an API-doc claim. See Unverified.
- Whether `DocumentChanged` fires for each inner transaction inside an assimilated group: **not stated** in the API docs. The `Assimilate` remark says the group's transactions "will be merged into one single transaction" (`RevitAPI.xml#L26939-L26946`). Unverified.
- Subscribe/unsubscribe rules "outside a valid API context": **no remark found** in the XML for `DocumentChanged`, `DocumentOpened`, `DocumentClosing` or `Idling`. The repo subscribes in `Attach` and unsubscribes in `Detach` (`PreviewStaleness.cs#L66-L74`, `#L99-L100`; `SaveSyncGuard.cs#L71-L80`, `#L106-L108`). Unverified as an API rule.

---

## Q6. Dialog and failure handling (signatures)

- `UIControlledApplication.DialogBoxShowing` remark: "Event is not cancellable. The 'Cancellable' property of event's argument is always False. Depending on the type of the dialog that is being shown, the event's argument's type varies as follows:" — `RevitAPIUI.xml#L16439-L16445` (approx). Event handler type: Unverified (UI reflection failed). Skill existence: `Autodesk.Revit.UI.md#L1486`.
- `DialogBoxShowingEventArgs.OverrideResult(System.Int32)`: XML doc id `M:Autodesk.Revit.UI.Events.DialogBoxShowingEventArgs.OverrideResult(System.Int32)` at `RevitAPIUI.xml#L19050`. Remark: "Call this method to cause the Autodesk Revit dialog to be dismissed with the specified return value. The range of valid result values depends on the type of dialog as follows: DialogBox: Any non-zero value will cause a dialog to be dismissed." — `RevitAPIUI.xml#L19050-L19057`. Return type: Unverified.
- `TaskDialogShowingEventArgs`: XML `T:` doc at `RevitAPIUI.xml#L19008-L19015`: "The event arguments used by the DialogBoxShowing event when a Revit task dialog that prompts the user for some action is shown ... The OverrideResult function can be used to cause the dialog to be dismissed and return a desired result code." Skill: `Autodesk.Revit.UI.Events.md#L139-L141` (`Message` property). Its base type and members: Unverified.
- `ControlledApplication.FailuresProcessing`: `EventHandler<FailuresProcessingEventArgs>` (reflection, `api2025.txt#L124`). Remark at `RevitAPI.xml#L76886-L76893`.
- `FailuresProcessingEventArgs` (reflection, 2025 lines 42-44):
  - `void SetProcessingResult(FailureProcessingResult result)` (line 42). Remark: "Sets the result of the failures processing accomplished during this event callback. If this value is not explicitly set, the default value (Continue) will be used." — `RevitAPI.xml#L258590-L258597`.
  - `FailureProcessingResult GetProcessingResult()` (line 43). `RevitAPI.xml` doc id `M:...GetProcessingResult` (skill: `Autodesk.Revit.DB.Events.md#L176`).
  - `FailuresAccessor GetFailuresAccessor()` (line 44). Remark: "Provides access to the failure information in the document." — `RevitAPI.xml#L258568-L258573`.
- `FailureProcessingResult` enum (reflection, lines 37-40): `Continue=0`, `ProceedWithCommit=1`, `ProceedWithRollBack=2`, `WaitForUserInput=3`.

**Version notes (Q6):** `FailuresProcessingEventArgs` and `FailureProcessingResult` identical in 2024 and 2025 (reflection). UI-side members: Unverified in both years.

---

## Q7. `ElementId` value access

- `long Value {get}` (reflection, 2025 line 71; 2024 identical). XML: "Provides the value of the element id as a 64-bit integer." with `<since>2024</since>` — `RevitAPI.xml#L283068-L283070`.
- `int IntegerValue {get}` (reflection, 2025 line 72; 2024 identical). XML: "Provides the value of the element id as a 32-bit integer." and an exception note: "Thrown when the value of the element id is too large to be represented as a 32-bit integer." (`InvalidOperationException`) — `RevitAPI.xml#L283073-L283075`.
- **Obsolete attribute:** reflection (`%TEMP%\rs05\obs.ps1`, run against both DLLs) shows an `ObsoleteAttribute` on `IntegerValue` in BOTH the 2024 and the 2025 `RevitAPI.dll`; `Value` has no attribute. The attribute's message text was not read (Unverified text).
- Constructors (reflection, both years): `ElementId(long id)` and `ElementId(int id)` (lines 62-63 of the dump).
- Repo usage:
  - `src\RvtDevHarness.Shim\PreviewSandbox.cs#L354-L356`: "ElementId.Value is the 64-bit accessor available on both 2024 and 2025 (IntegerValue is obsolete on 2025). ... `into.Add(id.Value);`"
  - `src\RvtDevHarness.Shim\PreviewDecisions.cs#L423` (`into.Add(id.Value);`).
  - `src\RvtDevHarness.Core\ChangeSetCapture.cs#L473` (`builtIn = category.Id?.Value;`).
- **Correction to the repo comment:** the comment at `PreviewSandbox.cs#L355` says `IntegerValue` is obsolete "on 2025". The reflection shows the `ObsoleteAttribute` on the 2024 DLL too. The `Value` recommendation still holds for both years.
- Serialisation implication: `Value` is `long`; a serialiser must not narrow to `int`. `ElementId(int)` construction is available in both years, but `long` construction is also available.

---

## Version notes (summary, across Revit 2024 / 2025)

- Identical by reflection in 2024 (24.3.30.0) and 2025 (25.4.20.0): every `RevitAPI.dll` member quoted above (TransactionGroup, Document, Application, ControlledApplication, DocumentSet, event args, UndoOperation, FailureProcessingResult, ElementId). The only diff in the dump is the assembly version string in `TryParse`.
- Not reflected (UI assembly failed for both years): `UIApplication`, `UIControlledApplication`, `IdlingEventArgs`, `DialogBoxShowingEventArgs`, `TaskDialogShowingEventArgs`, `DialogBoxShowingEventArgs`.
- Skill reference: 2024 only. No 2025 skill reference exists in `C:\Users\mattycakes\.claude\skills\revit-api\references\`.
- Remark text: quoted from the 2025 XML only. The 2024 XML was not diffed for remark text.

---

## Unverified / could not find

Behavioural questions (expected open for live spikes S4/S5):
1. **Group rollback and `DocumentChanged`:** the API docs do not say whether a `TransactionGroup.RollBack()` raises `DocumentChanged`, or with which ids. The only support is the repo comment at `src\RvtDevHarness.Shim\PreviewSandbox.cs#L294-L300` (a repo claim, not an API citation). Spike S4.
2. **Inner transactions inside an assimilated group:** no API remark says whether `DocumentChanged` fires once or once per inner transaction. Spike S5.
3. **Multi-document groups:** `TransactionGroup(Document)` takes one document, but no remark says whether groups on several open documents may be nested or run concurrently. The `PySandbox` plan (one group per open document) is unverified. Spike S4.
4. **`Document.Close(false)` during an open group:** no remark found. Forbidden-call text in `RevitAPI.xml#L76712-L76724` applies only to `DocumentClosing`. Spike S5.
5. **`IsModifiable` while a group is open but no transaction is open:** the `IsModifiable` remark (`RevitAPI.xml#L270951-L270962`) says modification requires an open transaction, but does not say what `IsModifiable` returns between `TransactionGroup.Start()` and `Transaction.Start()`. Inference only.
6. **Subscribe/unsubscribe rules outside a valid API context:** no remark found for `DocumentChanged`, `DocumentOpened`, `DocumentClosing`, or `Idling`.
7. **`DocumentClosingEventArgs.Cancellable` / `Cancel` and `DocumentOpenedEventArgs.Status`:** base-class members (`RevitAPIPreDocEventArgs`, `RevitAPIPostDocEventArgs`) were not reflected. Remarks name them; signatures not quoted.
8. **`UIApplication` / `UIControlledApplication` `Idling` and `DialogBoxShowing` handler types, `IdlingEventArgs.SetRaiseWithoutDelay()` return type, `DialogBoxShowingEventArgs.OverrideResult(int)` return type, `TaskDialogShowingEventArgs` base/members, `UIApplication.OpenAndActivateDocument` return types and remarks:** `RevitAPIUI.dll` failed to load for reflection in both pwsh 7 and Windows PowerShell 5.1 (with an AssemblyResolve hook pointing at the Revit folder), for both 2024 and 2025. Only XML doc ids and remarks are quoted. URLs/paths tried: `C:\Program Files\Autodesk\Revit 2024\RevitAPIUI.dll` and `...\Revit 2025\RevitAPIUI.dll`.
9. **`ControlledApplication.OpenDocumentFile`:** listed in the local skill index (`Autodesk.Revit.ApplicationServices.md#L284-L286`) but not present in the reflected 2024 or 2025 `ControlledApplication`. Conflict unresolved.
10. **`Commit()`, `GetStatus()`, `Dispose()`, `Document.Title`, `Document.PathName`, `Document.IsReadOnly`:** signatures from reflection; remark text not read.
11. **`ElementId.IntegerValue` ObsoleteAttribute message text:** attribute presence confirmed, text not read.
12. **2024 remark text:** the 2024 XML was not diffed against the 2025 XML for remark text. Signatures are identical by reflection.
13. **Web / official docs (revitapidocs.com, Autodesk API docs):** not consulted. All facts come from the installed Revit 2024/2025 XML and DLLs, the local skill references, and the repo.
