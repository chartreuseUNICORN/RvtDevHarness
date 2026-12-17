# RS-25 — Revit API fact sheet: model knowledge-graph extraction and delta sync (2023–2027)

Date: 2026-12-17. Read-only research (revit-api-researcher; transcribed by the orchestrator because the researcher had no write tool). Source abbreviations:
- X23 = `C:\Program Files\Autodesk\Revit 2023\RevitAPI.xml`, X24 / X25 / X26 likewise for 2024 / 2025 / 2026.
- U23 = `C:\Program Files\Autodesk\Revit 2023\RevitAPIUI.xml`.
- REF = `C:\Users\mattycakes\.claude\skills\revit-api\references\2024\<file>`.
- GOT = `C:\Users\mattycakes\.claude\skills\revit-api\gotchas.md`.
- `:N` = line number of the `<member name=...>` element.

Revit 2027 is not installed and there is no 2027 XML. Every 2027 entry relies on RS-16's finding that no 2027 source lists these areas as changed, so all 2027 entries are UNVERIFIED.

## Q1. DocumentChanged
- `E:Autodesk.Revit.ApplicationServices.Application.DocumentChanged`: X26:269669; also on `ControlledApplication` (REF ApplicationServices.md:164). Remarks (X26:269674-269677): "raised whenever a Revit transaction is either committed, undone or redone. This is a readonly event, designed to allow you to keep external data in synch… To update the Revit database in response to changes in elements, use the IUpdater framework."
- `DocumentChangedEventArgs` members (X23:249921-250023, X26:273116-273218; REF DB.Events.md:31-40):
  - `GetAddedElementIds()` and `GetAddedElementIds(ElementFilter)`.
  - `GetModifiedElementIds()` and `GetModifiedElementIds(ElementFilter)`. Filter overloads since 2014; ArgumentNullException on a null filter.
  - `GetDeletedElementIds()`. No filter overload.
  - `GetDocument()`.
  - `GetTransactionNames()`: "Typically, there will be only one name".
  - `P:Operation` of type `UndoOperation`: `TransactionCommitted`, `TransactionUndone`, `TransactionRedone`, `TransactionRolledBack`, `TransactionGroupRolledBack` (X26:273226-273249).
- **`IsChangeTriggered` is NOT a member of DocumentChangedEventArgs.** Only `UpdaterData.IsChangeTriggered(...)` (X26:19958), IUpdater API.
- Versions: 2023, 2024 (REF), 2025 (RS-16), 2026. 2027: UNVERIFIED.
- Repo pattern: PreviewSandbox.cs:301-336 filters `Operation == UndoOperation.TransactionCommitted` plus same document (a rollback re-raises the same ids). AppEventRevitSource.cs:100 subscribes on `ControlledApplication`; must not retain args (:238). PreviewStaleness.cs:112.
- Linked documents raising DocumentChanged: undocumented. **UNVERIFIED.** A link doc cannot hold transactions (GetLinkDocument remark, X26:266647).
- Threading: "readonly event". Reading elements inside the handler not stated as a guarantee (UNVERIFIED), but the repo reads `GetTransactionNames()` and the id sets inside it. File I/O: not addressed by the docs. Keep the handler short (UI thread; GOT:22-27).

## Q2. Linked models
- Enumerate: `new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance))` (X23:140989).
- `RevitLinkInstance.GetLinkDocument()`: X23:231716, X26:266642 (since 2014). No transactions/Save/Close on it. Return value when unloaded: **UNVERIFIED**.
- `Instance.GetTotalTransform()`: X23:238759, X26:266770 — "includes the true north transform for instances like import instances. For most of other instances, it simply returns the inherent transform."
- `Instance.GetTransform()`: X23:238773, X26:266784, "The inherent transform". Whether they differ for links: **UNVERIFIED**.
- `RevitLinkType.GetLinkedFileStatus()` → `LinkedFileStatus`: X23:194244, X26:168274. Values (REF DB.4.I-P.md:941-950): `Loaded`, `Unloaded`, `LocallyUnloaded`, `NotFound`, `InClosedWorkset`, `Imported`, `Invalid`, `CanBeUpgraded`.
- `RevitLinkType.IsLoaded(Document, ElementId)` (static): X23:194558, X26:168588.
- Other RevitLinkType members (REF DB.5.P-S.md:4751-4775): `IsNestedLink`, `GetParentId()`, `AttachmentType`, `Load()`, `Reload()`, `Unload(ISaveSharedCoordinatesCallback)`, `UnloadLocally(...)`.
- `Document.IsLinked`: X23:255189, X26:279148. Repo: PySandbox.cs:130, :703.
- Link events: `Application.LinkedResourceOpening` / `LinkedResourceOpened`, since 2018 (X23:246084, X26:269058); cover Revit/IFC/CAD/Topography links; "raised even when a linked resource opening failed" — check Status. Args: `LinkedResourcePathName`, `ResourceType`, `ResourceTypeId` (REF DB.Events.md:238-247). No unload event found. Host DocumentChanged on link load/unload: **UNVERIFIED**.
- Visible link elements in a host view: `FilteredElementCollector(Document, ElementId viewId, ElementId linkId)` (X23:141177).

## Q3. Stable identity
- `Element.UniqueId`: X23:267915, X26:294470 — "stable across upgrades and workset operations such as Save To Central, while the ElementId property may change."
- `Element.VersionGuid` (since 2021): X23:267987, X26:294541. Changes only between saves/syncs; throws InvalidOperationException for transient elements.
- ElementId per version (RS-16 Q3): 2023 `IntegerValue` + `ctor(Int32)` only; 2024/2025 `Value` (long) + `ctor(Int64)` plus `IntegerValue` (X25:283072); 2026 no `IntegerValue`. Repo guard: ChangeSetCapture.cs:445-455, :483-488. **Key graph nodes on UniqueId, never ElementId.**
- Document identity: `Document.PathName` (X23:255253, X26:279212), `Document.Title` (X23:255243, X26:279202), `Document.Equals`/`GetHashCode` (X23:256040, :256030), `Document.GetCloudModelPath()` (since 2019.1, throws for non-cloud; X23:252592, X26:276350), `Document.IsModelInCloud` (X23:255155), `ModelPath.GetModelGUID`/`GetProjectGUID` (X23:227696, X26:265009), `Document.WorksharingCentralGUID` (X23:255140), `Document.GetProjectId()` (X23:252547).
- `Document.CreationGUID`: `<since>2024</since>` (X24:259273, X25:270810, X26:279048). **Absent in X23 — guard on R23.**
- `Document.GetDocumentVersion(Document)` (static, since 2015): X23:251748, X26:275447. Combine with `Document.IsModified`.
- `DocumentVersion` (X23:82444): `VersionGUID` ("updated when changes are made… may not update with every change"), `NumberOfSaves`, `IsEqual(DocumentVersion)` (X23:82390-82434, X26:99446-99490). Not an in-session delta cursor.

## Q4. MEP connectivity
All present in X23 and X26.
- `MEPCurve.ConnectorManager`: X23:217225, X26:210919. `MEPCurve.MEPSystem`: X23:217188, X26:210882.
- `FamilyInstance.MEPModel`: X23:238421, X26:261820 (null if no MEP model). `MEPModel.ConnectorManager`: X23:215092, X26:208527 (nullability **UNVERIFIED**).
- `ConnectorManager.Connectors`, `UnusedConnectors`, `Owner`: X23:215033-215042, X26:208477.
- Connector (X23:216678-217044, X26:225411-225770): `Id` ("A unique identifier to identify this connector", since 2016; scope **UNVERIFIED**); `IsConnected` (throws InvalidOperationException for LogicalConn, X26:225646-225650); `MEPSystem` (throws on failure); `ConnectorManager`; `ConnectorType`; `Domain`; `AllRefs` ("including both physical connection and logical connection", X26:225763-225765); `Owner`.
- `ConnectorType` (X26:283592-283673): `End`, `Curve`, `Physical`, `Logical`, `Reference`, `EndSurface`, `Surface`, `MainSurface`, `MasterSurface` (deprecated), `BlankEnd`, `NodeReference`, `Family`, `NonEnd`, `AnyEnd`, `Super`, `AllModes`, `Invalid`. Skip `Logical`; check `ConnectorType` before `IsConnected`.
- `Domain` (X26:283719-283744): `DomainHvac`, `DomainPiping`, `DomainElectrical`, `DomainCableTrayConduit`, `DomainStructuralAnalytical`, `DomainUndefined`.
- `MEPSystem.Elements` (X23:214984, X26:260104), `BaseEquipment`, `ConnectorManager`.
- GOT:100-118: `BaseEquipment` often null; `Elements` lists terminals only (inline equipment only in `PipingSystem.PipingNetwork` / `MechanicalSystem.DuctNetwork`); `GetPumpSets()` may be empty; systems contain loops; Direction/system-type reads can throw.
- Return types (ConnectorSet, ElementSet): **UNVERIFIED** beyond live repo use.

## Q5. Hosting and spatial
- `FamilyInstance.Host`: X23:238355, X26:261750. `HostFace`: X23:238337.
- `FamilyInstance.Room` / `Room(Phase)`, `Space` / `Space(Phase)`: X23:238368-238391, X26:261763-261797. C# `fi.get_Room(phase)`; parameterless = last phase; null if none. Not for doors/windows — use `FromRoom`/`ToRoom` (X23:238242-238275). **No `GetRoom`/`GetSpace` method.**
- `Element.LevelId` (since 2014): X23:267907, X26:294462.
- `SpatialElement` (`Area`, `Number`, `Level`, `GetBoundarySegments`): X23:250135-250155. Room = `Autodesk.Revit.DB.Architecture.Room` (X23:250105); Space = `Autodesk.Revit.DB.Mechanical.Space` (X23:185454); Area = `Autodesk.Revit.DB.Area` (X23:176814).
- `Room.IsPointInRoom(XYZ)` (X23:250061, X26:289664), `Space.IsPointInSpace(XYZ)` (X23:185233); both throw on null/NaN.
- `Element.get_BoundingBox(null)`: X23:268102, X26:294659 — model box; null when unknown; axis-aligned to model coords; may include invisible flip controls. Repo: ChangeSetCapture.cs:680.
- `BoundingBoxXYZ.Min`/`Max`/`Transform`: X23:245589-245597.
- Shared coordinates: `Document.ActiveProjectLocation` (X23:255560, X26:279519); `ProjectLocation.GetProjectPosition(XYZ)`, `SetProjectPosition`, `GetSiteLocation`, `Create`, `Duplicate`, `SetProjectedSpaceToLocalTrf` (REF DB.5.P-S.md:4260-4266). **No `ProjectLocation.GetTotalTransform` member declared** (inheritance UNVERIFIED). `ProjectPosition`: `EastWest`, `NorthSouth`, `Elevation`, `Angle` (REF :4297-4303). `BasePoint.GetProjectBasePoint(Document)`, `GetSurveyPoint(Document)`, `Position`, `SharedPosition` (REF DB.1.A-B.md:576-581; 2023/2026 presence **UNVERIFIED**).

## Q6. Type and instance
- `Element.GetTypeId()`: X23:267768, X26:294323. Repo: ChangeSetCapture.cs:725.
- `FamilySymbol.Family`: X23:238719, X26:267975. `ElementType.FamilyName`: X23:266770.
- `Element.Category`: X23:268229, X26:294786. `Category.Id`: X26:268096.
- `Category.BuiltInCategory`: **`<since>2023</since>`** (X23:265977; X25:237273; X26:268026); INVALID for non-built-in. Safe on every target year — no id cast needed.
- `Category.GetBuiltInCategory(ForgeTypeId)` (static, since 2022): X23:266082, X26:268131.

## Q7. Bulk enumeration
- `FilteredElementCollector.WhereElementIsNotElementType()` / `WhereElementIsElementType()`: X23:140935/140951, X26:104119/104135. Also `OfClass`, `OfCategory`, `OfCategoryId`, `ToElementIds`, `GetElementIterator`, four ctors (X23:141177-141281).
- `ElementQuickFilter` (X26:132236): "operate only on the ElementRecord… Elements which are rejected by a quick filter will not be expanded in memory."
- `FilteredElementCollector` remarks (X26:104479-104503): filters reordered; lazy iterator; another extraction method resets the collector; prefer native filters to LINQ. GOT:50-61: single-shot; prefer `ToElementIds` or iteration.
- `UIApplication.Idling` (U23:12721), `UIControlledApplication.Idling` (U23:12491): long handlers slow Revit; "If the execution for updates can be safely split across multiple calls to this event, the user perception of Revit responsiveness will be improved." Default: one raise per idle session.
- `IdlingEventArgs.SetRaiseWithoutDelay()`: U23:14814 (2026 member not re-grepped: UNVERIFIED).
- Repo constraint: AppEventRevitSource.cs:22 — the relay never calls SetRaiseWithoutDelay. GOT:26-27: Idling fires only while idle. Alternative: a full walk through the harness's ExternalEvent path.

## Q8. IFC class
- `BuiltInParameter.IFC_EXPORT_ELEMENT_AS`, `IFC_EXPORT_ELEMENT_TYPE_AS`, `IFC_EXPORT_PREDEFINEDTYPE`, `IFC_EXPORT_PREDEFINEDTYPE_TYPE`, `IFC_EXPORT_ELEMENT`, `IFC_GUID`, `IFC_TYPE_GUID` (X23:277337-277422, X25:292161, X26:304411-304491).
- **No API returns the effective IFC class** (exporter category mapping). **UNVERIFIED.** Storage type UNVERIFIED.

## Q9. Parameters
- X23 (244377-244473), X26 (267618-267797): `StorageType`, `AsDouble`, `AsInteger`, `AsString`, `AsElementId`, `AsValueString()`, `AsValueString(FormatOptions)`, `Definition`, `HasValue`, `IsShared`, `GUID` (throws if not shared), `GetUnitTypeId` (throws if not a value type). `Definition` is always an InternalDefinition.
- `Parameter.GetTypeId()` (since 2022). `AsDoubleInForgeStorageUnit()` in X26 (2023: UNVERIFIED).
- `Parameter.Description`: **2026+ only**, throws for built-in parameters (X26:267785).
- `Definition.Name`: X23:170080, X26:258906. `Definition.GetDataType()`: X23:170048 and X26. `Definition.ParameterType` gone in 2026 (RS-16).
- `UnitUtils.ConvertFromInternalUnits(Double, ForgeTypeId)`: X23:240670, X26:203424.
- GOT:63-70: `AsDouble` always internal units (feet); no `DisplayUnitType` 2023-2026.

## UNVERIFIED register
| # | Claim | Why / how to verify |
|---|---|---|
| 1 | All 2027 member presence | No 2027 XML; RS-16 found no listed change |
| 2 | A linked document raises its own DocumentChanged | Live probe while reloading a link |
| 3 | Host DocumentChanged on link unload/reload; any unload event | Only LinkedResourceOpening/Opened found |
| 4 | `GetLinkDocument()` returns null when unloaded | Probe |
| 5 | `GetTotalTransform` vs `GetTransform` differ for RevitLinkInstance | Probe on a rotated/shared-coordinates link |
| 6 | Reading elements / file I/O inside DocumentChanged is guaranteed | Docs say only "readonly event" |
| 7 | `ProjectLocation` inherits `Instance.GetTotalTransform` | Hierarchy not in the index |
| 8 | BasePoint members in 2023 and 2026 | Only 2024 REF checked |
| 9 | `Connector.Id` uniqueness scope | Docs say only "unique identifier" |
| 10 | `MEPModel.ConnectorManager` can be null | Undocumented |
| 11 | Return types (ConnectorSet, ElementSet, ICollection<ElementId>) | Not in the index |
| 12 | Effective IFC class API; IFC parameter storage type | Not found |
| 13 | `SetRaiseWithoutDelay` in U26; `AsDoubleInForgeStorageUnit` in 2023 | Not grepped |
| 14 | Version in which `IntegerValue` became obsolete (2024 vs 2025) | Conflicting secondary sources (RS-16) |

Proposed live probes (read-only `rvtharness query`, resolves rows 2-5): subscribe to DocumentChanged and log `e.GetDocument().IsLinked` plus `Operation` while the human reloads/unloads a link; log `link.GetLinkDocument() == null` and `GetTransform().Origin` vs `GetTotalTransform().Origin`.
