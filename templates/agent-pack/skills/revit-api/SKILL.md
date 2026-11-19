---
name: revit-api
description: Revit API reference lookup and recorded pitfalls for C# or Python code that touches Autodesk.Revit namespaces. Use before writing or reviewing any call into the Revit API (transactions, FilteredElementCollector, parameters and units, ElementId, geometry, families, events and ExternalEvent, ribbon and WPF, save/sync, DirectContext3D, MEP connectors), to verify an exact member signature, or to generate the greppable API reference from an installed Revit's RevitAPI.xml.
---

# Revit API: verify, then write

**Rule: every Revit API member you write is first found in the generated reference, by exact
name and parameter list.** WHY: model memory of the Revit API produces plausible members that do
not exist and wrong overloads, and both fail only at runtime inside Revit. If a member is not in
the reference, say so and do not write it.

This skill owns Revit API facts. Build, loading and net48-vs-net8 questions belong to
`revit-csharp-addin`; the live-session loop to `rvtharness`; in-Revit tests to `revit-test`;
pyRevit and IronPython specifics to `pyrevit`.

## 1. Make sure the reference exists for your Revit year

The reference is generated on YOUR machine from the installed Revit's XML doc files; it is not
shipped in the pack. Check for `references\<year>\_index.md` in this skill's folder. If it is
missing, generate it (needs Python 3 and an installed Revit of that year):

```powershell
cd <repo>\.claude\skills\revit-api
python scripts\generate-api-reference.py --revit-version 2024
python scripts\generate-api-reference.py --revit-version 2025
# non-default install folder:
python scripts\generate-api-reference.py --revit-version 2025 --revit-dir "D:\Apps\Revit 2025"
```

It reads `RevitAPI.xml` and `RevitAPIUI.xml` from the Revit install folder (default: Autodesk's
standard `Program Files` folder for that year) and writes `references\<year>\`. Done when the
script prints `Wrote N files to ...` and `_index.md` exists. Generate one folder per Revit year you
target; members differ between years. Decide with the human whether `references\` is committed or
git-ignored (it is large and regenerable).

## 2. Grep the reference

```powershell
Select-String -Path references\2024\*.md -Pattern 'FilteredElementCollector\.OfCategory'
Select-String -Path references\2024\*.md -Pattern 'T: Autodesk\.Revit\.DB\.Plumbing\.PipingSystem '
```

- `references\<year>\_index.md` maps namespace to file. Large namespaces are split alphabetically
  (`Autodesk.Revit.DB.3.D-I.md` holds types D through I).
- One line per member, XML doc-ID style:
  `- M: Autodesk.Revit.DB.Wall.Create(Autodesk.Revit.DB.Document,Autodesk.Revit.DB.Curve,...) — summary`.
  Prefixes: `T:` type, `M:` method, `P:` property, `F:` field, `E:` event. `{...}` in a parameter
  list is a generic (`IList{Curve}` is `IList<Curve>`). `#ctor` is a constructor.
- Grep the year you build for. When you build for two years, grep both and use `#if` for members
  present in only one (see `revit-csharp-addin`).

## 3. Know what the reference cannot tell you

- **No return types, no property types, no exception behaviour.** The index holds member names,
  parameter lists and a one-line summary only. When a decision hinges on a return type or on
  whether a member throws, mark it UNVERIFIED in your reply and propose a one-line probe rather
  than guessing.
- **A listed member may not exist at runtime.** Known case: the index generated from Revit 2024's
  XML lists `ControlledApplication.OpenDocumentFile`, but reflection of the 2024 and 2025
  `RevitAPI.dll` shows no such member; `Application.OpenDocumentFile` is the real one. Current
  reading: reflection wins and the XML entry is wrong; it is not known how many other entries share
  this defect. So for any member you have not seen used in working code, confirm it exists before
  you build on it.
- **No coverage of AdWindows/UIFramework** (ribbon chrome); see
  [gotchas/ui-ribbon.md](gotchas/ui-ribbon.md).
- **The XML omits many constructors, so "no `#ctor` in the index" never proves a constructor is
  absent.** Known cases: `CurveArray`, `CurveArrArray`, `ReferenceArray` and `ReferenceArrayArray`
  have no `#ctor` entry in the 2024 XML, but reflection of the 2024 and 2025 `RevitAPI.dll` shows a
  public parameterless constructor on each. Confirm with a reflection probe (below); see
  [gotchas/families.md](gotchas/families.md).

### The probe: confirm a member with `revit_query`

With a live Revit and the `rvtharness` loop available, settle existence or a return type in one
read-only round trip (a query always rolls back, so it cannot change the model):

```powershell
rvtharness query 'typeof(Autodesk.Revit.ApplicationServices.ControlledApplication).GetMethods().Where(m => m.Name == "OpenDocumentFile").Count()'
rvtharness query 'doc.GetType().GetProperty("IsModifiable").PropertyType.Name'
rvtharness query 'typeof(CurveArray).GetConstructors().Where(c => c.IsPublic).Count()'
```

(Single quotes in PowerShell, so the C# double quotes need no escaping.)

Through MCP, send the same expression to the `revit_query` tool. A query that calls the member
and returns `x.GetType().Name` settles a runtime return type (that is how `GetPumpSets()` was shown
to return `HashSet`1`). Note that the query preflight refuses `GetMethod(`, `Invoke(` and
`dynamic`; `GetMethods()` and `GetProperty(` pass. If no Revit is running, write UNVERIFIED and
list the probe for the human or a later session.

## 4. Read the gotchas before these kinds of work

Each file below records traps observed in real add-ins. Evidence tags, used in every gotchas file:
`[doc]` an Autodesk XML remark; `[code]` read from the DLLs (reflection) or the generated reference;
`[live 20XX]` observed in a live Revit session of that year; UNVERIFIED: no evidence recorded. Read
the file before writing code in its area:

| Read | When you are about to write |
|---|---|
| [gotchas/transactions.md](gotchas/transactions.md) | any model change, `Transaction`/`SubTransaction`/`TransactionGroup`, dry runs, failure handling, `Regenerate`, `LoadFamily` |
| [gotchas/collectors.md](gotchas/collectors.md) | any `FilteredElementCollector`, enumerating systems |
| [gotchas/parameters-units.md](gotchas/parameters-units.md) | parameter reads/writes, units, `ForgeTypeId`, family parameters, shared parameters, formulas |
| [gotchas/elementid.md](gotchas/elementid.md) | storing, comparing or serialising ids; code for 2024+ |
| [gotchas/geometry.md](gotchas/geometry.md) | curves, planes, solids, triangulation |
| [gotchas/families.md](gotchas/families.md) | family documents, form creation, materials, loading families |
| [gotchas/events-threading.md](gotchas/events-threading.md) | events, `ExternalEvent`, `Idling`, modeless UI, `PostCommand`, failure and dialog handling |
| [gotchas/ui-ribbon.md](gotchas/ui-ribbon.md) | ribbon buttons, dockable panes, WPF, anything that might show a dialog |
| [gotchas/worksharing-save.md](gotchas/worksharing-save.md) | save/sync events, workshared files, closing documents |
| [gotchas/directcontext3d.md](gotchas/directcontext3d.md) | transient overlay graphics |
| [gotchas/mep.md](gotchas/mep.md) | connectors, piping/duct/electrical systems |
| [gotchas/performance.md](gotchas/performance.md) | anything on large models, timing claims |

## 5. Hard rules that apply to all Revit API code an agent writes

- Never call `Save`, `SaveAs` or `SynchronizeWithCentral`. Persisting the model is the human's call.
- Show no `TaskDialog`/`MessageBox` on any path an agent runs, and return an empty `message` from a
  failing command: a modal blocks Revit's UI thread and every external request times out. The one
  exception and its owner: the `rvtharness` skill's dialog rule.
- Touch the API only on Revit's main thread inside an API context; marshal from anywhere else
  with `ExternalEvent` ([gotchas/events-threading.md](gotchas/events-threading.md)).
- Units in the API are internal (feet, radians); convert only at the UI boundary.

## 6. Record new traps

When a session hits a Revit behaviour that contradicts the reference or these files, add one
bullet to the matching gotchas file: the imperative rule, a one-line WHY, an evidence tag with the
Revit year. Mark anything you did not observe UNVERIFIED. Where two records disagree, write both
and the open question; never pick one silently.
