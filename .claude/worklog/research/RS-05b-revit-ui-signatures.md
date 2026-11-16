# RS-05b: Revit UI-side signatures, read from assembly metadata (2024 and 2025)

Date: 2026-11-09. Parent sheet: `RS-05-revit-api-groups-events.md` (its "UI-side signatures" gap). Consumers: `AppEventRelay`
(startup event subscription) and any code that subscribes to `Idling`, `DialogBoxShowing` or calls `ExternalEvent`.
Line references point at scratch dumps under `%TEMP%\rs05b\` (not in the repo); the dump program is in the appendix.
Line numbers are exact unless marked "approx".

**Questions asked** (from the RS-05b brief):
1. `UIApplication`: events `Idling`, `DialogBoxShowing`, `ApplicationClosing`, `ViewActivated`; `OpenAndActivateDocument` overloads; properties `Application`, `ActiveUIDocument`.
2. `UIControlledApplication`: the same events (`Idling`, `DialogBoxShowing`), property `ControlledApplication`, and `IsLateAddinLoading`-style members.
3. `IdlingEventArgs`: all public members, `SetRaiseWithoutDelay` return type, base chain.
4. `DialogBoxShowingEventArgs` (`OverrideResult`, `DialogId`, `Cancellable`), `TaskDialogShowingEventArgs`, `MessageBoxShowingEventArgs`: base type and public members.
5. `ExternalEvent.Create` overloads, `Raise` return type, `IExternalEventHandler` members.
6. From `RevitAPI.dll`: does `ControlledApplication` have ANY `OpenDocumentFile`? Public events of `ControlledApplication` and `Application`; base chains and members of `DocumentOpenedEventArgs`, `DocumentClosingEventArgs`, `DocumentChangedEventArgs`; `[Obsolete]` on `ElementId.IntegerValue` for both years. Plus remarks from `RevitAPIUI.xml` for `UIApplication.Idling`, `IdlingEventArgs.SetRaiseWithoutDelay`, `DialogBoxShowingEventArgs.OverrideResult`.

**Answer to the RS-05 conflict:** `ControlledApplication.OpenDocumentFile` does NOT exist in either year. Revit 2024: no such member
(`dump2024.txt` lines 164-222 list the whole `ControlledApplication` type; the only `OpenDocumentFile` overloads are on `Application`, lines 340-342). Revit 2025: no such member (`dump2025.txt` lines 170-227; `OpenDocumentFile` only on `Application`, lines 345-347). The skill index entry at `Autodesk.Revit.ApplicationServices.md#L284-L286` is therefore wrong for both years, or refers to something other than a public member of this assembly. Use `Application.OpenDocumentFile` (DB) for API-only opens.

---

## Method and versions

- Tool: throwaway project `C:\Users\mattycakes\AppData\Local\Temp\rs05b\rs05b.csproj` (net8.0, outside the repo). Package `System.Reflection.MetadataLoadContext` **8.0.0** (restored; `obj\project.assets.json`). Nothing was executed from the Revit DLLs; they were only opened with `MetadataLoadContext.LoadFromAssemblyPath`.
- API verified before coding:
  - Docs page `https://learn.microsoft.com/dotnet/api/system.reflection.metadataloadcontext` (pulled with WebFetch for the signature list only): constructor `MetadataLoadContext(MetadataAssemblyResolver, String)`; method `LoadFromAssemblyPath(String)`; `CoreAssembly` property. The page's package version is `11.0.0-rc.1`; I used 8.0.0 (the API used here is the same surface, but I did not diff the two packages).
  - Raw source `https://raw.githubusercontent.com/dotnet/runtime/main/src/libraries/System.Reflection.MetadataLoadContext/src/System/Reflection/PathAssemblyResolver.cs`: `L23` `public class PathAssemblyResolver : MetadataAssemblyResolver`; `L32` `public PathAssemblyResolver(IEnumerable<string> assemblyPaths)`.
  - Raw source `.../MetadataAssemblyResolver.cs`: `L9` `public abstract class MetadataAssemblyResolver`; `L35` `public abstract Assembly? Resolve(MetadataLoadContext context, AssemblyName assemblyName)`.
  - The raw `MetadataLoadContext.cs` path returned a 14-byte body (not usable); the constructor was confirmed from the docs page only.
- Core assembly and resolver paths:
  - 2024 (`net48` mode): core `mscorlib`; resolver = every DLL in `C:\Program Files\Autodesk\Revit 2024\` plus `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\` and its `WPF\` folder (887 files after de-duplication by simple name).
  - 2025 (`net8` mode): core `System.Private.CoreLib`; resolver = every DLL in the net8 runtime directory (`RuntimeEnvironment.GetRuntimeDirectory()`), `Microsoft.WindowsDesktop.App\8.*`, and the Revit 2025 folder (768 files).
- Loaded assemblies (both loaded with no `UNRESOLVED` line in the dump):

| Year | Assembly | Assembly version | File version | SHA-256 | Path |
|---|---|---|---|---|---|
| 2024 | RevitAPI.dll | 24.3.30.0 | 24.3.30.11 | `eb3ade235237b300e699176ed91786b3998cc30d889b95a2e45f84d556b6df0d` | `C:\Program Files\Autodesk\Revit 2024\RevitAPI.dll` |
| 2024 | RevitAPIUI.dll | 24.3.30.0 | 24.3.30.11 | `a7dc0e93ba4c29fad6549262b611a3231b9f0b9e5739e69381d1d2f08d8e7097` | `C:\Program Files\Autodesk\Revit 2024\RevitAPIUI.dll` |
| 2025 | RevitAPI.dll | 25.4.20.0 | 25.4.20.11 | `a6e64a1be04a89fe83a1556a9da6552657ded5a802722ec7f74f5db9d6cd641c` | `C:\Program Files\Autodesk\Revit 2025\RevitAPI.dll` |
| 2025 | RevitAPIUI.dll | 25.4.20.0 | 25.4.20.11 | `31f193771521fa8b003f29e60a24354544ac1093ada0b58808cc117f7e3b2ff7` | `C:\Program Files\Autodesk\Revit 2025\RevitAPIUI.dll` |

- Dumps (scratch): `%TEMP%\rs05b\dump2024.txt` (410 lines), `%TEMP%\rs05b\dump2025.txt` (415 lines). Every signature below is copied from these files; the line numbers cited are into them.
- Run: `rs05b.exe "C:\Program Files\Autodesk\Revit 2024" net48` and `rs05b.exe "C:\Program Files\Autodesk\Revit 2025" net8`. Exit 0 both years.
- The `TYPE` line and the `BASE[n]` lines in the dump give the base chain of each type, and `// declared on <type>` marks where each member is declared.
- Revit was not started, stopped or touched. No `rvtharness` command was run.

---

## Q1. `Autodesk.Revit.UI.UIApplication` (RevitAPIUI.dll)

Events (handler type is `System.EventHandler<TArgs>`, so the args type is the generic argument). Source: `dump2024.txt` L15-L19, `dump2025.txt` L17-L21.

```csharp
// 2024 and 2025 (identical for these four)
public event EventHandler<ApplicationClosingEventArgs> ApplicationClosing;  // 2024 L15 / 2025 L17
public event EventHandler<IdlingEventArgs>             Idling;             // 2024 L16 / 2025 L18
public event EventHandler<DialogBoxShowingEventArgs>   DialogBoxShowing;   // 2024 L18 / 2025 L20
public event EventHandler<ViewActivatedEventArgs>      ViewActivated;      // 2024 L19 / 2025 L21
// (Autodesk.Revit.UI.Events.* namespace for all four args types)
```

- `OpenAndActivateDocument` (instance, returns `Autodesk.Revit.UI.UIDocument`), all three overloads, identical in both years:
  - `UIDocument OpenAndActivateDocument(ModelPath modelPath, OpenOptions openOptions, bool detachAndPrompt, IOpenFromCloudCallback openFromCloudCallback)` - 2024 `dump2024.txt` L49, 2025 L52.
  - `UIDocument OpenAndActivateDocument(ModelPath modelPath, OpenOptions openOptions, bool detachAndPrompt)` - 2024 L50, 2025 L53.
  - `UIDocument OpenAndActivateDocument(string fileName)` - 2024 L51, 2025 L54.
- Properties (instance, get only): `Application Application { get; }` (`Autodesk.Revit.ApplicationServices.Application`) - 2024 L24, 2025 L26; `UIDocument ActiveUIDocument { get; }` - 2024 L31, 2025 L33. Also `bool IsValidObject`, `bool IsViewerModeActive`, `IntPtr MainWindowHandle`, `bool ProductIsRS`, `AddInId ActiveAddInId`, `ExternalApplicationArray LoadedApplications`, `Rectangle DrawingAreaExtents`, `Rectangle MainWindowExtents` (2024 L22-L30).
- Constructor: `UIApplication(Autodesk.Revit.ApplicationServices.Application revitApp)` - 2024 L21, 2025 L23.
- Sources for the above: `%TEMP%\rs05b\dump2024.txt`, `%TEMP%\rs05b\dump2025.txt` (line numbers as given).

**Version notes (Q1):** 2025 adds two events and one method that 2024 does not have: `EventHandler<MacroUpdatedEventArgs> MacroUpdated` (`dump2025.txt` L7), `EventHandler<ExternalDataManagerChangedEventArgs> ExternalDataManagerChanged` (L12), and `void RegisterContextMenu(string fullClassName, IContextMenuCreator creator)` (L51). Everything listed above is identical in both years.

---

## Q2. `Autodesk.Revit.UI.UIControlledApplication` (RevitAPIUI.dll)

Events (same handler pattern). Source: 2024 L64-L70, 2025 L68-L72.

```csharp
// 2024 and 2025 (identical for these)
public event EventHandler<IdlingEventArgs>           Idling;           // 2024 L64 / 2025 L68
public event EventHandler<DialogBoxShowingEventArgs> DialogBoxShowing; // 2024 L65 / 2025 L69
public event EventHandler<ApplicationClosingEventArgs> ApplicationClosing; // 2024 L66 / 2025 L70
public event EventHandler<ViewActivatedEventArgs>    ViewActivated;    // 2024 L68 / 2025 L72
```

- `UIControlledApplication` does NOT have `Application` or `ActiveUIDocument`. Its `ControlledApplication` property:
  - `ControlledApplication ControlledApplication { get; }` (`Autodesk.Revit.ApplicationServices.ControlledApplication`) - 2024 L76, 2025 L80.
- `IsLateAddinLoading`-style members: `bool IsLateAddinLoading { get; }` declared on `UIControlledApplication` - 2024 L75, 2025 L79. Also declared on `ControlledApplication` (DB assembly), `bool IsLateAddinLoading { get; }` - 2024 `dump2024.txt` L214, 2025 L219. No `IsLateAddinLoading` on `UIApplication`.
- Other `UIControlledApplication` properties (get only): `IntPtr MainWindowHandle`, `bool ProductIsRS`, `AddInId ActiveAddInId`, `ExternalApplicationArray LoadedApplications`, `bool IsViewerModeActive` (2024 L70-L74).
- Methods (2024 L77-L89; 2025 L81-L94): `CreateRibbonTab`, `CreateRibbonPanel` (3 overloads), `GetRibbonPanels` (3 overloads), `CreateAddInCommandBinding`, `RemoveAddInCommandBinding`, `LoadAddIn(string)`, `LoadPackageContents(string)`, `GetDockablePane(DockablePaneId)`, `RegisterDockablePane(DockablePaneId, string, IDockablePaneProvider)`. No `OpenAndActivateDocument` on this type.
- Constructor: none public in the dump (no `CTOR` line).

**Version notes (Q2):** 2025 adds `EventHandler<ExternalDataManagerChangedEventArgs> ExternalDataManagerChanged` (`dump2025.txt` L63) and `void RegisterContextMenu(string fullClassName, IContextMenuCreator creator)` (L94). Everything else identical in both years.

---

## Q3. `Autodesk.Revit.UI.Events.IdlingEventArgs` (RevitAPIUI.dll)

```csharp
public class IdlingEventArgs : Autodesk.Revit.DB.Events.RevitAPIPreEventArgs
{
    public void SetRaiseWithoutDelay();    // return type: System.Void
}
```

- Own public members: only `void SetRaiseWithoutDelay()` (instance). 2024 `dump2024.txt` L92-L93, 2025 L97-L98.
- Inherited (not declared here):
  - `void Cancel()` declared on `RevitAPIPreEventArgs` (`RevitAPI.dll`) - 2024 L95, 2025 L100.
  - `bool IsValidObject { get; }`, `bool Cancellable { get; }`, `bool IsCancelled()`, `void Dispose()` declared on `RevitAPIEventArgs` - 2024 L97-L100, 2025 L102-L105.
  - Base chain: `IdlingEventArgs` -> `RevitAPIPreEventArgs` -> `RevitAPIEventArgs` -> `System.EventArgs` -> `System.Object` (2024 L92, L94, L96, L101).
- Remarks (XML): see the "XML remarks" block at the end of this sheet. Sources: `RevitAPIUI.xml` `M:Autodesk.Revit.UI.Events.IdlingEventArgs.SetRaiseWithoutDelay`.

**Version notes (Q3):** identical in 2024 and 2025 (`dump2025.txt` L96-L107). Only the `System.EventArgs` assembly name differs (`mscorlib` in the 2024 run, `System.Private.CoreLib` in the 2025 run), which is the runtime and not a Revit change.

---

## Q4. `DialogBoxShowingEventArgs`, `TaskDialogShowingEventArgs`, `MessageBoxShowingEventArgs` (RevitAPIUI.dll)

```csharp
public class DialogBoxShowingEventArgs : Autodesk.Revit.DB.Events.RevitAPIPreEventArgs
{
    public string DialogId { get; }                // 2024 L106 / 2025 L111
    public bool OverrideResult(int resultCode);     // 2024 L107 / 2025 L112
}

public class TaskDialogShowingEventArgs : DialogBoxShowingEventArgs
{
    public string Message { get; }                 // 2024 L120 / 2025 L125 (approx: see block below)
}

public class MessageBoxShowingEventArgs : DialogBoxShowingEventArgs
{
    public int DialogType { get; }                 // 2024 L136 / 2025 L141
    public string Message { get; }                 // 2024 L137 / 2025 L142
}
```

- `OverrideResult` signature, quoted exactly: `System.Boolean OverrideResult(System.Int32 resultCode)`. The return type is **bool** in both years (`dump2024.txt` L107 and `dump2025.txt` L112). The parameter is named `resultCode` and is `Int32`.
- `DialogId`: `System.String DialogId { get; }` (get only), declared on `DialogBoxShowingEventArgs`.
- `Cancellable` is NOT declared on `DialogBoxShowingEventArgs`; it is inherited from `RevitAPIEventArgs`, `bool Cancellable { get; }` (2024 L112, 2025 L117). `Cancel()` is inherited from `RevitAPIPreEventArgs`, `void Cancel()` (2024 L109, 2025 L114). `IsCancelled()`, `IsValidObject`, `Dispose()` are also inherited.
- `TaskDialogShowingEventArgs`: base type `DialogBoxShowingEventArgs`. Own public member: `string Message { get; }` only (2024 L118-L120, 2025 L123-L125). It inherits `DialogId`, `OverrideResult(int)`, `Cancel()`, `Cancellable`, `IsCancelled()`, `IsValidObject`, `Dispose()`.
- `MessageBoxShowingEventArgs`: base type `DialogBoxShowingEventArgs`. Own public members: `int DialogType { get; }` and `string Message { get; }` (2024 L134-L137, 2025 L139-L142). Same inherited set as above.
- Base chain for all three: `RevitAPIPreEventArgs` -> `RevitAPIEventArgs` -> `System.EventArgs` (2024 L105-L115 for `DialogBoxShowingEventArgs`).
- The `DialogBoxShowing` event on `UIApplication` and `UIControlledApplication` is `EventHandler<DialogBoxShowingEventArgs>` (see Q1/Q2). The dump shows the handler is typed to the base args class, so a handler must test `e is TaskDialogShowingEventArgs` or `e is MessageBoxShowingEventArgs` to get the specific members.

**Version notes (Q4):** identical in 2024 and 2025 for all three types (`dump2025.txt` L109-L153).

---

## Q5. `Autodesk.Revit.UI.ExternalEvent` and `IExternalEventHandler` (RevitAPIUI.dll)

```csharp
public class ExternalEvent
{
    public bool IsPending { get; }                                                     // 2024 L153 / 2025 L158
    public static ExternalEvent Create(IExternalEventHandler handler);                  // 2024 L154 / 2025 L159
    public static ExternalEvent CreateJournalable(IExternalEventHandler handler);       // 2024 L155 / 2025 L160
    public ExternalEventRequest Raise();                                                // 2024 L156 / 2025 L161
    public void Dispose();                                                              // 2024 L157 / 2025 L162
}

public interface IExternalEventHandler
{
    void Execute(UIApplication app);   // Autodesk.Revit.UI.UIApplication - 2024 L161 / 2025 L166
    string GetName();                  // 2024 L162 / 2025 L167
}
```

- `Create` has **one** overload in both years: `static ExternalEvent Create(Autodesk.Revit.UI.IExternalEventHandler handler)`.
- `Raise()` returns `Autodesk.Revit.UI.ExternalEventRequest` (not `void`) in both years.
- `IExternalEventHandler` has exactly two members, both in both years: `Execute(UIApplication app)` returning `void`, and `GetName()` returning `string`. The dump prints `base=(unresolved)` for this interface; that is only the `BaseType == null` case of an interface, not a load failure.
- `CreateJournalable(IExternalEventHandler)` is an additional static factory in both years; the brief did not name it, and it is listed for completeness.

**Version notes (Q5):** identical in 2024 and 2025 (`dump2024.txt` L151-L162; `dump2025.txt` L156-L167).

---

## Q6. `RevitAPI.dll` (DB assembly): `ControlledApplication`, `Application`, event args, `ElementId`

### 6a. `OpenDocumentFile` on `ControlledApplication` (conflict check)

- Revit 2024: `ControlledApplication` has **no** `OpenDocumentFile` member. The type is `dump2024.txt` L164-L222; its events and members are listed there and no `OpenDocumentFile` line occurs in that range.
- Revit 2025: same. `ControlledApplication` is `dump2025.txt` L170-L227; no `OpenDocumentFile` line occurs in that range.
- `OpenDocumentFile` occurs only on `Autodesk.Revit.ApplicationServices.Application`:

```csharp
public Document OpenDocumentFile(string fileName);                                                         // 2024 L340 / 2025 L345
public Document OpenDocumentFile(ModelPath modelPath, OpenOptions openOptions, IOpenFromCloudCallback openFromCloudCallback); // 2024 L341 / 2025 L346
public Document OpenDocumentFile(ModelPath modelPath, OpenOptions openOptions);                            // 2024 L342 / 2025 L347
```

- Answer: `ControlledApplication.OpenDocumentFile` exists? **NO (2024), NO (2025).**

### 6b. Public events of `ControlledApplication` and `Application` (handler types)

All are `EventHandler<TArgs>`. The lists below are the events that matter for RS-05; the full lists are in the dumps.

`ControlledApplication` (2024 L166-L198; 2025 L170-L202):
- `DocumentOpened` - `EventHandler<DocumentOpenedEventArgs>` (2024 L176 / 2025 L181).
- `DocumentOpening` - `EventHandler<DocumentOpeningEventArgs>` (2024 L177).
- `DocumentClosing` - `EventHandler<DocumentClosingEventArgs>` (2024 L185 / 2025 L190).
- `DocumentClosed` - `EventHandler<DocumentClosedEventArgs>` (2024 L184).
- `FailuresProcessing` - `EventHandler<FailuresProcessingEventArgs>` (2024 L194 / 2025 L199).
- `DocumentChanged` - `EventHandler<DocumentChangedEventArgs>` (2024 L198 / 2025 L203).
- `ApplicationInitialized` - `EventHandler<ApplicationInitializedEventArgs>` (2024 L172).
- `DocumentSaving`, `DocumentSaved`, `DocumentSavingAs`, `DocumentSavedAs`, `DocumentSynchronizingWithCentral`, `DocumentSynchronizedWithCentral`, `DocumentCreating`, `DocumentCreated`, and others (2024 L166-L198).
- Note: `Idling` is NOT an event on `ControlledApplication` (no such line in 2024 L166-L198 or 2025 L170-L202).

`Application` (2024 L225-L262; 2025 L229-L266, with some lines offset):
- `DocumentOpened` - `EventHandler<DocumentOpenedEventArgs>` (2024 L238 / 2025 L243).
- `DocumentOpening` - `EventHandler<DocumentOpeningEventArgs>` (2024 L239).
- `DocumentClosing` - `EventHandler<DocumentClosingEventArgs>` (2024 L251 / 2025 L256).
- `DocumentClosed` - `EventHandler<DocumentClosedEventArgs>` (2024 L250).
- `FailuresProcessing` - `EventHandler<FailuresProcessingEventArgs>` (2024 L260 / 2025 L265).
- `DocumentChanged` - `EventHandler<DocumentChangedEventArgs>` (2024 L261 / 2025 L266).
- `ApplicationInitialized` - `EventHandler<ApplicationInitializedEventArgs>` (2024 L262 / 2025 L267).
- `Documents` property (for RS-05 Q2 cross-reference): `DocumentSet Documents { get; }` - 2024 L317, 2025 L322.

### 6c. Event args: base chains and members

`DocumentOpenedEventArgs` (2024 L347-L359; 2025 L352-L364):
- `Document Document { get; }` declared on `RevitAPIPostDocEventArgs` (2024 L350).
- `RevitAPIEventStatus Status { get; }` declared on `RevitAPIPostEventArgs` (2024 L352). Type: `Autodesk.Revit.DB.Events.RevitAPIEventStatus`.
- No own public members. Base chain: `DocumentOpenedEventArgs` -> `RevitAPIPostDocEventArgs` -> `RevitAPIPostEventArgs` -> `RevitAPIEventArgs` -> `System.EventArgs`.
- `RevitAPIEventArgs` also gives `bool IsValidObject`, `bool Cancellable`, `bool IsCancelled()`, `void Dispose()` (2024 L354-L357).
- Note: `DocumentOpenedEventArgs` has no `Cancel()` in its chain (the chain has `RevitAPIPostEventArgs`, not `RevitAPIPreEventArgs`). That matches the RS-05 remark that the event is not cancellable.

`DocumentClosingEventArgs` (2024 L361-L374; 2025 L366-L378):
- `int DocumentId { get; }` (`System.Int32`) declared on `DocumentClosingEventArgs` (2024 L363).
- `Document Document { get; }` declared on `RevitAPIPreDocEventArgs` (2024 L365).
- `void Cancel()` declared on `RevitAPIPreEventArgs` (2024 L367).
- `bool Cancellable { get; }`, `bool IsCancelled()`, `bool IsValidObject { get; }`, `void Dispose()` declared on `RevitAPIEventArgs` (2024 L369-L372).
- Base chain: `DocumentClosingEventArgs` -> `RevitAPIPreDocEventArgs` -> `RevitAPIPreEventArgs` -> `RevitAPIEventArgs` -> `System.EventArgs`.

`DocumentChangedEventArgs` (2024 L376-L393; 2025 L381-L397):
- `UndoOperation Operation { get; }` (`Autodesk.Revit.DB.Events.UndoOperation`) - 2024 L378.
- `ICollection<ElementId> GetAddedElementIds()` and `GetAddedElementIds(ElementFilter filter)` - 2024 L379-L380.
- `ICollection<ElementId> GetDeletedElementIds()` - 2024 L381.
- `ICollection<ElementId> GetModifiedElementIds()` and `GetModifiedElementIds(ElementFilter filter)` - 2024 L382-L383.
- `Document GetDocument()` - 2024 L384.
- `IList<string> GetTransactionNames()` - 2024 L385.
- Base chain: `DocumentChangedEventArgs` -> `RevitAPISingleEventArgs` -> `RevitAPIEventArgs` -> `System.EventArgs` (2024 L386-L387). `RevitAPISingleEventArgs` declares no public member in the dump. `RevitAPIEventArgs` gives `IsValidObject`, `Cancellable`, `IsCancelled()`, `Dispose()`. Note: there is no `Cancel()` in this chain, so `DocumentChanged` is not cancellable.
- `Cancel` / `IsCancelled` / `Cancellable` / `Document` / `Status` on these three types: `Cancel()` is only on the `Pre*` chain (`RevitAPIPreEventArgs`); `Document` is on `RevitAPIPostDocEventArgs` (opened) and `RevitAPIPreDocEventArgs` (closing) but NOT on `DocumentChangedEventArgs` (use `GetDocument()`); `Status` is on `RevitAPIPostEventArgs` (opened only).

### 6d. `ElementId.IntegerValue` `[Obsolete]`

- `PROP instance System.Int64 Value { get; }` - 2024 `dump2024.txt` L402, 2025 `dump2025.txt` L407. No `Obsolete` attribute on `Value` in either year.
- `PROP instance System.Int32 IntegerValue { get; }` - 2024 L403, 2025 L408.
- `OBSOLETE(property)` on `IntegerValue` in **both** years, with the same attribute arguments (`ObsoleteAttribute(message, isError)`; `isError` not set, so default `false`, i.e. a warning):
  - Exact message, 2024 (`dump2024.txt` L404): `"This property is deprecated in Revit 2024 and may be removed in a future version of Revit. Please use the Value property instead."`
  - Exact message, 2025 (`dump2025.txt` L409): the same string, unchanged. It still says "in Revit 2024" even in the 2025 assembly.
- Constructors (both years): `ElementId(BuiltInParameter)`, `ElementId(BuiltInCategory)`, `ElementId(long)`, `ElementId(int)` (2024 L397-L400).

**Version notes (Q6):** identical 2024 vs 2025 for every RevitAPI.dll member above (the diff of the two dumps shows no difference in this block; only the line offsets moved by +5 in the 2025 dump because of the UI additions). The `IntegerValue` obsolete text is identical in both years.

---

## XML remarks (RevitAPIUI.xml)

The brief asked for remarks in 2024 or 2025 XML. Both years were read; the text below is from 2025 unless marked 2024 (the two match word-for-word for these three members).

1. `E:Autodesk.Revit.UI.UIApplication.Idling`
   - `C:\Program Files\Autodesk\Revit 2025\RevitAPIUI.xml` L16699-L16714 (summary L16700-L16702; remarks L16703-L16714). 2024: L16502-L16516.
   - Summary: "Subscribe to the Idling event to be notified when Revit is not in an active tool or transaction."
   - Remarks, quoted: "This event is raised when it is safe for the API application to access the active document between user interactions. The event is raised only when the Revit UI is in a state where the user could successfully click on an API command button."
   - "Handlers of this event are permitted to make modifications to any document (including the active document), except for documents that are currently in read-only mode."
   - "In order to change a document, you must begin a new transaction for that document. This transaction will appear in the Revit undo stack and may be undone by the Revit user."
   - "This event is invoked between user actions in the Revit UI. If the handler for this event requires a significant amount of processing time, users will perceive a slowdown in the responsiveness of Revit. If the execution for updates can be safely split across multiple calls to this event, the user perception of Revit responsiveness will be improved."
2. `M:Autodesk.Revit.UI.Events.IdlingEventArgs.SetRaiseWithoutDelay`
   - `C:\Program Files\Autodesk\Revit 2025\RevitAPIUI.xml` L18618-L18623. 2024: L18752-L18757.
   - Summary, quoted: "Sets the next invocation of the idling event to be called promptly, rather than relying on the default recurrence of idling from the Revit application. For more details see the remarks describing the Idling event."
   - No `<remarks>` block; the sentence points at the `Idling` remarks above.
3. `M:Autodesk.Revit.UI.Events.DialogBoxShowingEventArgs.OverrideResult(System.Int32)`
   - `C:\Program Files\Autodesk\Revit 2025\RevitAPIUI.xml` L19050-L19066. 2024: L19160-L19166.
   - Summary, quoted: "Call this method to cause the Autodesk Revit dialog to be dismissed with the specified return value."
   - Remarks, quoted (start): "The range of valid result values depends on the type of dialog as follows: DialogBox: Any non-zero value will cause a dialog to be dismissed. MessageBox: Standard Message Box IDs, such as IDOK and IDCANCEL, are accepted. For all possible IDs, refer to the Windows API documentation. The ID used must be relevant to the buttons in a message box. TaskDialog: Standard Message Box IDs and Revit Custom IDs are accepted, depending on the buttons used in a dialog. ..." (the TaskDialog list item continues past L19066; not read further).

XML observation: `RevitAPIUI.xml` (2024) contains the member id `E:Autodesk.Revit.UI.UIControlledApplication.Idling` twice (L16228 and L19637), and the same for `DialogBoxShowing` (L16264 and L19725). The 2025 file has the same pattern (L16403 and L20416). I did not diff the two copies; treat the first as the one read.

---

## Unverified / could not find

Everything the brief asked for resolved from metadata; there are no `UNRESOLVED` lines in either dump. Items still open:

1. `IsLateAddinLoading` (on `UIControlledApplication` and on `ControlledApplication`): the dump gives the signature (`bool`, get only). No remark was read, so its behaviour is unverified.
2. `ApplicationClosingEventArgs` and `ViewActivatedEventArgs` (the handler args of `UIApplication.ApplicationClosing` / `ViewActivated`): the event handler types are confirmed, but their member lists were not dumped (not in the brief). Unverified.
3. `DocumentOpeningEventArgs`, `ApplicationInitializedEventArgs`: their member lists were not dumped. Unverified.
4. `TaskDialogShowingEventArgs.Message` vs `MessageBoxShowingEventArgs.Message`: both declared as `string Message { get; }`, but which dialog kinds set it, and whether `TaskDialogShowingEventArgs` has any extra members beyond `Message`, is beyond the metadata. Unverified behaviour.
5. `ExternalEventRequest` members (the return type of `Raise()`) were not dumped; `ExternalEventRequest` is not in the brief. Unverified.
6. `IExternalEventHandler` threading and the rule that `Execute` runs on the Revit main thread: no remark read here. Unverified.
7. The `ObsoleteAttribute` on `ElementId.IntegerValue` says "deprecated in Revit 2024" in the 2025 assembly. Quoted exactly; I did not verify whether Autodesk has a later message in another build.
8. `ControlledApplication.OpenDocumentFile`: I resolved the question as "does not exist" in both DLLs. The skill index entry `Autodesk.Revit.ApplicationServices.md#L284-L286` still names it; I did not find a source for it in the assemblies, so that entry should be treated as wrong, not as an alternate overload. Unverified whether any other Revit assembly or version exposes it.
9. The MetadataLoadContext package: the docs page shows 11.0.0-rc.1, the project used 8.0.0. I did not verify the 8.0.0 package API page separately.
10. `DocumentClosingEventArgs` and `DocumentOpenedEventArgs` remarks (cancellability, what is forbidden during the event) are not in this sheet; RS-05 covers them from the 2025 XML.

---

## Appendix A: dump program (`%TEMP%\rs05b\Program.cs`)

Build: `dotnet build rs05b.csproj -c Release -o out` (net8.0, package `System.Reflection.MetadataLoadContext` 8.0.0). Run as described under "Method and versions". Metadata only; no `Assembly.Load`, `LoadFrom` or `Activator` on any Revit type.

```csharp
// Metadata-only dump of Revit assemblies via MetadataLoadContext. Nothing from the Revit DLLs is executed.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

public static class Program
{
    // usage: rs05b <revitFolder> <net48|net8>
    public static int Main(string[] args)
    {
        if (args.Length < 2) { Console.Error.WriteLine("usage: rs05b <revitFolder> <net48|net8>"); return 2; }
        string revitDir = args[0];
        string mode = args[1];
        var paths = new List<string>();
        foreach (var f in Directory.GetFiles(revitDir, "*.dll")) paths.Add(f);
        string coreName;
        if (mode == "net48")
        {
            coreName = "mscorlib";
            string sysRoot = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
            string fx = Path.Combine(sysRoot, @"Microsoft.NET\Framework64\v4.0.30319");
            foreach (var d in new[] { fx, Path.Combine(fx, "WPF") })
                if (Directory.Exists(d)) foreach (var f in Directory.GetFiles(d, "*.dll")) paths.Add(f);
        }
        else
        {
            coreName = "System.Private.CoreLib";
            string rt = RuntimeEnvironment.GetRuntimeDirectory();
            foreach (var f in Directory.GetFiles(rt, "*.dll")) paths.Add(f);
            string dotnetRoot = Path.GetFullPath(Path.Combine(rt, "..", "..", ".."));
            string wd = Path.Combine(dotnetRoot, "Microsoft.WindowsDesktop.App");
            if (Directory.Exists(wd))
                foreach (var v in Directory.GetDirectories(wd, "8.*"))
                    foreach (var f in Directory.GetFiles(v, "*.dll")) paths.Add(f);
        }
        // first occurrence of a simple name wins (the Revit folder is listed first)
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unique = new List<string>();
        foreach (var p in paths) if (seen.Add(Path.GetFileName(p))) unique.Add(p);

        var resolver = new PathAssemblyResolver(unique);
        using var mlc = new MetadataLoadContext(resolver, coreName);

        Console.WriteLine("# MODE " + mode + " REVIT_DIR " + revitDir + " CORE " + coreName + " RESOLVER_FILES " + unique.Count);

        Assembly api = SafeLoad(mlc, Path.Combine(revitDir, "RevitAPI.dll"), "RevitAPI.dll");
        Assembly ui = SafeLoad(mlc, Path.Combine(revitDir, "RevitAPIUI.dll"), "RevitAPIUI.dll");

        var targets = new List<(Assembly asm, string name, string mode)>();
        if (ui != null)
        {
            targets.Add((ui, "Autodesk.Revit.UI.UIApplication", "full"));
            targets.Add((ui, "Autodesk.Revit.UI.UIControlledApplication", "full"));
            targets.Add((ui, "Autodesk.Revit.UI.Events.IdlingEventArgs", "full"));
            targets.Add((ui, "Autodesk.Revit.UI.Events.DialogBoxShowingEventArgs", "full"));
            targets.Add((ui, "Autodesk.Revit.UI.Events.TaskDialogShowingEventArgs", "full"));
            targets.Add((ui, "Autodesk.Revit.UI.Events.MessageBoxShowingEventArgs", "full"));
            targets.Add((ui, "Autodesk.Revit.UI.ExternalEvent", "full"));
            targets.Add((ui, "Autodesk.Revit.UI.IExternalEventHandler", "full"));
        }
        if (api != null)
        {
            targets.Add((api, "Autodesk.Revit.ApplicationServices.ControlledApplication", "full"));
            targets.Add((api, "Autodesk.Revit.ApplicationServices.Application", "full"));
            targets.Add((api, "Autodesk.Revit.DB.Events.DocumentOpenedEventArgs", "full"));
            targets.Add((api, "Autodesk.Revit.DB.Events.DocumentClosingEventArgs", "full"));
            targets.Add((api, "Autodesk.Revit.DB.Events.DocumentChangedEventArgs", "full"));
            targets.Add((api, "Autodesk.Revit.DB.ElementId", "full"));
        }

        foreach (var t in targets)
        {
            Console.WriteLine();
            Console.WriteLine("==== " + t.name + " [" + t.asm.GetName().Name + "]");
            Type type;
            try { type = t.asm.GetType(t.name, true); }
            catch (Exception ex) { Console.WriteLine("UNRESOLVED " + t.asm.GetName().Name + ": GetType " + t.name + ": " + Short(ex)); continue; }
            DumpHierarchy(type, t.mode);
        }
        return 0;
    }

    static Assembly SafeLoad(MetadataLoadContext mlc, string path, string label)
    {
        try
        {
            var a = mlc.LoadFromAssemblyPath(path);
            var fvi = FileVersionInfo.GetVersionInfo(path);
            Console.WriteLine("LOADED " + label + " : " + path + " assemblyVersion=" + a.GetName().Version + " fileVersion=" + fvi.FileVersion);
            return a;
        }
        catch (Exception ex)
        {
            Console.WriteLine("UNRESOLVED " + label + ": " + Short(ex));
            return null;
        }
    }

    static void DumpHierarchy(Type type, string mode)
    {
        Type cur = type;
        int depth = 0;
        while (cur != null && cur.FullName != "System.Object" && depth < 8)
        {
            string baseName = "(unresolved)";
            Type b = SafeBaseType(cur);
            if (b != null) baseName = b.FullName;
            Console.WriteLine((depth == 0 ? "TYPE " : "BASE[" + depth + "] ") + cur.FullName + " : base=" + baseName + " asm=" + SafeAsmName(cur));
            DumpDeclared(cur, mode);
            cur = b;
            depth++;
        }
    }

    static Type SafeBaseType(Type t)
    {
        try { return t.BaseType; }
        catch (Exception ex) { Console.WriteLine("UNRESOLVED base of " + t.FullName + ": " + Short(ex)); return null; }
    }

    static void DumpDeclared(Type t, string mode)
    {
        const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        string asm = SafeAsmName(t);
        PrintObsolete(t, "  ", "type");

        EventInfo[] events = Try(() => t.GetEvents(F), asm, t.FullName + " events") ?? new EventInfo[0];
        foreach (var e in events)
        {
            try
            {
                bool pub = (e.AddMethod != null && e.AddMethod.IsPublic) || (e.RemoveMethod != null && e.RemoveMethod.IsPublic);
                if (!pub) continue;
                bool st = e.AddMethod != null && e.AddMethod.IsStatic;
                Console.WriteLine("  EVENT " + (st ? "static " : "instance ") + Fmt(e.EventHandlerType) + " " + e.Name + "   // declared on " + t.FullName);
                PrintObsolete(e, "    ", "event");
            }
            catch (Exception ex) { Console.WriteLine("  UNRESOLVED " + asm + ": event " + e.Name + ": " + Short(ex)); }
        }
        if (mode == "events") return;

        ConstructorInfo[] ctors = Try(() => t.GetConstructors(F), asm, t.FullName + " ctors") ?? new ConstructorInfo[0];
        foreach (var c in ctors)
        {
            try
            {
                if (!c.IsPublic) continue;
                Console.WriteLine("  CTOR " + t.Name + "(" + Params(c.GetParameters()) + ")");
            }
            catch (Exception ex) { Console.WriteLine("  UNRESOLVED " + asm + ": ctor: " + Short(ex)); }
        }

        PropertyInfo[] props = Try(() => t.GetProperties(F), asm, t.FullName + " props") ?? new PropertyInfo[0];
        foreach (var p in props)
        {
            try
            {
                MethodInfo g = p.GetGetMethod(true);
                MethodInfo s = p.GetSetMethod(true);
                bool pub = (g != null && g.IsPublic) || (s != null && s.IsPublic);
                if (!pub) continue;
                bool st = (g != null && g.IsStatic) || (s != null && s.IsStatic);
                string acc = (g != null && g.IsPublic ? "get; " : "") + (s != null && s.IsPublic ? "set; " : "");
                ParameterInfo[] idx = p.GetIndexParameters();
                Console.WriteLine("  PROP " + (st ? "static " : "instance ") + Fmt(p.PropertyType) + " " + p.Name + (idx.Length > 0 ? "[" + Params(idx) + "]" : "") + " { " + acc + "}   // declared on " + t.FullName);
                PrintObsolete(p, "    ", "property");
            }
            catch (Exception ex) { Console.WriteLine("  UNRESOLVED " + asm + ": prop " + p.Name + ": " + Short(ex)); }
        }

        MethodInfo[] methods = Try(() => t.GetMethods(F), asm, t.FullName + " methods") ?? new MethodInfo[0];
        foreach (var m in methods)
        {
            try
            {
                if (!m.IsPublic) continue;
                if (m.IsSpecialName) continue;
                Console.WriteLine("  METHOD " + (m.IsStatic ? "static " : "instance ") + Fmt(m.ReturnType) + " " + m.Name + "(" + Params(m.GetParameters()) + ")   // declared on " + t.FullName);
                PrintObsolete(m, "    ", "method");
            }
            catch (Exception ex) { Console.WriteLine("  UNRESOLVED " + asm + ": method " + m.Name + ": " + Short(ex)); }
        }

        if (t.IsEnum)
        {
            FieldInfo[] fields = Try(() => t.GetFields(BindingFlags.Public | BindingFlags.Static), asm, "enum fields") ?? new FieldInfo[0];
            foreach (var f in fields)
            {
                try { Console.WriteLine("  ENUM " + f.Name + " = " + f.GetRawConstantValue()); }
                catch (Exception ex) { Console.WriteLine("  UNRESOLVED " + asm + ": enum " + f.Name + ": " + Short(ex)); }
            }
        }
    }

    static string Params(ParameterInfo[] ps)
    {
        return string.Join(", ", ps.Select(p =>
        {
            string mod = p.IsOut ? "out " : (p.ParameterType.IsByRef ? "ref " : "");
            return mod + Fmt(p.ParameterType) + " " + p.Name;
        }));
    }

    // Formats a Type with generic arguments and array/byref suffixes, using full names.
    static string Fmt(Type t)
    {
        try
        {
            if (t.IsByRef) return Fmt(t.GetElementType());
            if (t.IsArray) return Fmt(t.GetElementType()) + "[" + new string(',', t.GetArrayRank() - 1) + "]";
            if (t.IsGenericParameter) return t.Name;
            if (t.IsGenericType)
            {
                string name = t.GetGenericTypeDefinition().FullName;
                int bt = name.IndexOf('`');
                if (bt > 0) name = name.Substring(0, bt);
                return name + "<" + string.Join(", ", t.GetGenericArguments().Select(Fmt)) + ">";
            }
            return t.FullName ?? t.Name;
        }
        catch (Exception ex) { return "UNRESOLVED(" + Short(ex) + ")"; }
    }

    static void PrintObsolete(MemberInfo m, string indent, string kind)
    {
        try
        {
            foreach (var a in m.GetCustomAttributesData())
            {
                if (a.AttributeType.FullName == "System.ObsoleteAttribute")
                {
                    string msg = a.ConstructorArguments.Count > 0 ? Convert.ToString(a.ConstructorArguments[0].Value) : "(no message)";
                    string isErr = a.ConstructorArguments.Count > 1 ? Convert.ToString(a.ConstructorArguments[1].Value) : "(default)";
                    Console.WriteLine(indent + "OBSOLETE(" + kind + ") message=\"" + msg + "\" isError=" + isErr);
                }
            }
        }
        catch (Exception ex) { Console.WriteLine(indent + "UNRESOLVED obsolete-check: " + Short(ex)); }
    }

    static T Try<T>(Func<T> f, string asm, string what) where T : class
    {
        try { return f(); }
        catch (Exception ex) { Console.WriteLine("  UNRESOLVED " + asm + ": " + what + ": " + Short(ex)); return null; }
    }

    static string SafeAsmName(Type t)
    {
        try { return t.Assembly.GetName().Name; } catch { return "?"; }
    }

    static string Short(Exception ex)
    {
        return (ex.GetType().Name + ": " + ex.Message).Replace("\r", " ").Replace("\n", " ");
    }
}
```
