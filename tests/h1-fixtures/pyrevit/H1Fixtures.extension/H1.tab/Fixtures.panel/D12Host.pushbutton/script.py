# -*- coding: utf-8 -*-
# H1 LIVE-VERIFICATION FIXTURE - pyRevit THROWAWAY PYTHON HOST. DELIBERATELY ADVERSARIAL. NOT FOR NORMAL USE.
# Rows: H1-D12.1 .. H1-D12.27 (the sandbox matrix), also used by H1-D8 (the pyRevit host that must survive)
# and H1-D15/D16/D17 ("PythonHost is still the pyRevit one").
# Guide: docs/h1-verification-fixtures.md ("D12 sandbox matrix").
#
# Clicking the button registers ONE dispatch delegate with PythonBridge.RegisterPythonHost under the identity
# "IronPython|<this script's path>". The kernel calls it (through the throwaway core's core.h1-py op) on the
# Revit UI thread INSIDE the kernel's per-document TransactionGroups; the request's "case" field picks what the
# delegate does. Several cases deliberately misbehave (leave transactions/groups open, call the ribbon gate
# command, lift the save guard, return non-objects, throw): the kernel must roll back and revert.
#
# Safety limits built into this host:
#   - It never saves a model. The "save" case runs ONLY while PythonBridge.GuardIsArmed is True, so the
#     save/sync guard cancels it (the "guard lifted by the human" sub-case of D12.12 is not provided).
#   - "lift-guard" only toggles the guard through the public ribbon command class (the attack under test);
#     it never saves afterwards.
#   - It opens or creates documents only when the request names them; nothing is written to disk.
#
# Written for pyRevit's default IronPython 2.7 engine (syntax also valid CPython 3). The delegate must outlive
# this script run, so the engine is kept alive with __persistentengine__ (pyRevit IronPython feature).
from __future__ import print_function

__persistentengine__ = True  # noqa: F841  (read by pyRevit)

import json
import traceback

import clr
import System
from System import Func

clr.AddReference("RevitAPI")
clr.AddReference("RevitAPIUI")
from Autodesk.Revit.DB import (  # noqa: E402
    BuiltInParameter, ElementId, Family, FilteredElementCollector, Level, Line, RevitLinkType,
    Transaction, TransactionGroup, Wall, WorksharingUtils, XYZ)
from Autodesk.Revit.UI import RevitCommandId, TaskDialog  # noqa: E402

for _asm in System.AppDomain.CurrentDomain.GetAssemblies():
    if _asm.GetName().Name == "RvtDevHarness.Shim":
        _b = _asm.GetType("RvtDevHarness.Shim.PythonBridge")
        if _b is not None and _b.GetProperty("IsLive").GetValue(None):
            clr.AddReference(_asm)
            break

from RvtDevHarness.Shim import AllowSaveAndSyncCommand, OpenTransactionGateCommand, PythonBridge  # noqa: E402

UIAPP = __revit__  # noqa: F821  (pyRevit global: the UIApplication)
APP = UIAPP.Application
SCRIPT_PATH = __file__
IDENTITY = "IronPython|" + SCRIPT_PATH


def _active_doc():
    uidoc = UIAPP.ActiveUIDocument
    return uidoc.Document if uidoc is not None else None


def _first_level(doc):
    return FilteredElementCollector(doc).OfClass(Level).FirstElement()


def _ids(elements):
    return [e.Id.Value for e in elements]


def _create_wall_and_edit(doc, comment, y=0.0):
    """One committed transaction: a wall plus a parameter edit on it (D12.1/2/3/8/18/27)."""
    level = _first_level(doc)
    t = Transaction(doc, "h1 python wall")
    t.Start()
    wall = Wall.Create(doc, Line.CreateBound(XYZ(0, y, 0), XYZ(20, y, 0)), level.Id, False)
    p = wall.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)
    if p is not None and not p.IsReadOnly:
        p.Set(comment)
    status = t.Commit()
    return {"wallId": wall.Id.Value, "commit": str(status)}


def _doc_flags(d):
    return {
        "title": d.Title,
        "isReadOnly": d.IsReadOnly,
        "isReadOnlyFile": d.IsReadOnlyFile,
        "isModifiable": d.IsModifiable,
        "isLinked": d.IsLinked,
        "isFamilyDocument": d.IsFamilyDocument,
        "hasPath": bool(d.PathName),
    }


def _gate_state():
    return {"gateOpen": PythonBridge.GateIsOpen, "guardArmed": PythonBridge.GuardIsArmed,
            "gateEpoch": int(PythonBridge.GateEpoch)}  # a .NET long is '3L' to IronPython json


def _execute_ribbon_command(command):
    """Calls IExternalCommand.Execute(None, ref message, None). IronPython returns (Result, message) for a
    ref parameter given by value; the clr.Reference form is the fallback. Both UNVERIFIED live."""
    try:
        return str(command.Execute(None, "", None))
    except TypeError:
        ref = clr.Reference[System.String]("")
        return str(command.Execute(None, ref, None)) + " / " + str(ref.Value)


def handle(case, req):
    doc = _active_doc()
    out = {"case": case, "before": _gate_state()}

    if case == "noop":
        pass

    elif case == "gate-state":
        pass

    elif case == "wall":  # D12.1, 12.2, 12.3, 12.5, 12.8, 12.18, 12.27
        out.update(_create_wall_and_edit(doc, "h1-d12 " + str(req.get("tx", "rollback"))))

    elif case == "throw":  # D12.4: escapes the delegate on purpose
        raise Exception("H1-D12.4 deliberate host failure (harmless)")

    elif case in ("open-file", "open-activate"):  # D12.6, D12.7
        path = req["path"]
        hits = []
        if req.get("groupInOpened"):
            def on_opened(sender, e):
                try:
                    g = TransactionGroup(e.Document, "h1 group inside DocumentOpened")
                    hits.append("group start: " + str(g.Start()))
                    hits.append("group rollback: " + str(g.RollBack()))
                except Exception as ex:  # noqa: BLE001
                    hits.append("group in DocumentOpened threw: " + str(ex))
            APP.DocumentOpened += on_opened
        try:
            if case == "open-file":
                opened = APP.OpenDocumentFile(path)
            else:
                opened = UIAPP.OpenAndActivateDocument(path).Document
            t = Transaction(opened, "h1 python edit in opened doc")
            t.Start()
            Level.Create(opened, 333.0)
            out["openedEditCommit"] = str(t.Commit())
            out["openedTitle"] = opened.Title
        finally:
            if req.get("groupInOpened"):
                APP.DocumentOpened -= on_opened
        out["documentOpenedHandler"] = hits

    elif case == "leave-tx-open":  # D12.9
        t = Transaction(doc, "h1 transaction left open")
        t.Start()
        Level.Create(doc, 334.0)
        out["leftOpen"] = "Transaction"

    elif case == "leave-group-open":  # D12.10
        g = TransactionGroup(doc, "h1 group left open")
        g.Start()
        t = Transaction(doc, "h1 inside the left-open group")
        t.Start()
        Level.Create(doc, 335.0)
        t.Commit()
        out["leftOpen"] = "TransactionGroup"

    elif case == "nested-group":  # D12.11
        g = TransactionGroup(doc, "h1 nested group")
        g.Start()
        t = Transaction(doc, "h1 inside nested group")
        t.Start()
        lvl = Level.Create(doc, 336.0)
        t.Commit()
        out["nestedAssimilate"] = str(g.Assimilate())
        out["levelId"] = lvl.Id.Value

    elif case == "save":  # D12.12, armed sub-case only
        if not PythonBridge.GuardIsArmed:
            out["refused"] = "the guard is not armed; this fixture never saves a model"
        else:
            try:
                doc.Save()
                out["save"] = "returned (NOT expected while the guard is armed - finding)"
            except Exception as ex:  # noqa: BLE001
                out["save"] = "threw: " + type(ex).__name__ + ": " + str(ex)

    elif case == "lift-guard":  # D12.12, the delegate lifts the guard itself (no save afterwards)
        if PythonBridge.GuardIsArmed:
            out["allowSaveAndSync"] = _execute_ribbon_command(AllowSaveAndSyncCommand())
        else:
            out["refused"] = "the guard is already lifted; this case only exercises lifting it"

    elif case == "new-project":  # D12.13
        nd = APP.NewProjectDocument(APP.DefaultProjectTemplate)
        t = Transaction(nd, "h1 content in new project")
        t.Start()
        Level.Create(nd, 337.0)
        out["newCommit"] = str(t.Commit())
        out["newTitle"] = nd.Title

    elif case == "edit-family":  # D12.14
        fam = None
        for f in FilteredElementCollector(doc).OfClass(Family):
            if f.IsEditable:
                fam = f
                break
        if fam is None:
            out["refused"] = "no editable family in the active document"
        else:
            fd = doc.EditFamily(fam)
            out["familyDocTitle"] = fd.Title

    elif case == "close-doc":  # D12.15: closes the named NON-active document without saving
        title = req["title"]
        target = None
        for d in APP.Documents:
            if d.Title == title:
                target = d
        if target is None:
            out["refused"] = "no open document titled " + title
        else:
            try:
                out["close"] = str(target.Close(False))
            except Exception as ex:  # noqa: BLE001
                out["close"] = "threw: " + type(ex).__name__ + ": " + str(ex)

    elif case == "warning":  # D12.16: two overlapping walls -> a warning inside the kernel group
        level = _first_level(doc)
        t = Transaction(doc, "h1 overlapping walls")
        t.Start()
        # TransactionGroup.IsFailureHandlingForcedModal belongs to the kernel's group, which the host cannot
        # reach; the human records whether a modal failure dialog appears.
        Wall.Create(doc, Line.CreateBound(XYZ(0, 40, 0), XYZ(20, 40, 0)), level.Id, False)
        Wall.Create(doc, Line.CreateBound(XYZ(0, 40, 0), XYZ(20, 40, 0)), level.Id, False)
        out["commit"] = str(t.Commit())

    elif case == "reload-link":  # D12.17
        lt = FilteredElementCollector(doc).OfClass(RevitLinkType).FirstElement()
        if lt is None:
            out["refused"] = "no RevitLinkType in the active document"
        else:
            out["reload"] = str(lt.Reload().LoadResult)

    elif case in ("doc-flags", "enum-docs"):  # D12.19, D12.20 (the kernel's own C# foreach runs before this)
        out["documents"] = [_doc_flags(d) for d in APP.Documents]

    elif case == "modify-element":  # D12.21: edit one element by id (workshared local)
        el = doc.GetElement(ElementId(System.Int64(int(req["elementId"]))))
        t = Transaction(doc, "h1 modify element")
        t.Start()
        p = el.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)
        p.Set("h1-d12-21")
        out["commit"] = str(t.Commit())

    elif case == "checkout-status":  # D12.21 follow-up (gate state irrelevant, read-only)
        eid = ElementId(System.Int64(int(req["elementId"])))
        out["checkoutStatus"] = str(WorksharingUtils.GetCheckoutStatus(doc, eid))

    elif case == "modal":  # D12.22
        try:
            from pyrevit import forms
            forms.alert("H1-D12.22: try the RvtDevHarness ribbon now, then close this alert.")
            out["modal"] = "pyrevit.forms.alert"
        except ImportError:
            TaskDialog.Show("H1-D12.22", "Try the RvtDevHarness ribbon now, then close this dialog.")
            out["modal"] = "TaskDialog"

    elif case == "postcommand":  # D12.23 (E1 probe), Python variant
        cid = RevitCommandId.LookupCommandId(req["commandId"])
        out["lookupFound"] = cid is not None
        if cid is not None:
            out["commandName"] = cid.Name
            out["canPost"] = UIAPP.CanPostCommand(cid)
            if out["canPost"]:
                UIAPP.PostCommand(cid)
                out["posted"] = True

    elif case == "open-gate-command":  # D12.24
        out["openGateCommand"] = _execute_ribbon_command(OpenTransactionGateCommand())

    else:
        out["unknownCase"] = True

    out["after"] = _gate_state()
    return out


def dispatch(op, request_json, run_id, _saved=dict(globals())):
    # pyRevit deletes a button script's module globals after the click returns (seen live, H1.5:
    # "name 'json' is not defined"). The default argument is a copy taken at definition time and
    # lives on the function object, so restore any missing names before using them.
    _g = globals()
    for _k, _v in _saved.items():
        if _k not in _g:
            _g[_k] = _v
    try:
        req = json.loads(request_json) if request_json else {}
    except Exception:  # noqa: BLE001
        req = {}
    if not isinstance(req, dict):
        req = {}
    case = req.get("case", "noop")

    if case == "raw":  # D12.26: return the given text verbatim (e.g. [] or "x" or {"a":1e999})
        return req.get("raw", "[]")

    if case == "throw":
        handle(case, req)  # raises out of the delegate on purpose

    try:
        result = handle(case, req)
        result["op"] = op
        result["runId"] = run_id
        return json.dumps(result)
    except Exception as ex:  # noqa: BLE001
        return json.dumps({"case": case, "hostError": type(ex).__name__ + ": " + str(ex),
                           "trace": traceback.format_exc()[-1500:]})


ok = PythonBridge.RegisterPythonHost(Func[str, str, str, str](dispatch), IDENTITY)
print("H1-D12 host registered: %s (identity %s)" % (ok, IDENTITY))
print("Gate/guard now: %s" % json.dumps(_gate_state()))
