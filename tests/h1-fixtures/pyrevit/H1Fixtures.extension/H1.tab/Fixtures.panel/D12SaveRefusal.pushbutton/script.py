# -*- coding: utf-8 -*-
# H1 LIVE-VERIFICATION FIXTURE - pyRevit THROWAWAY PYTHON HOST. DELIBERATELY ADVERSARIAL. NOT FOR NORMAL USE.
# Rows: H1.5 S1..S8 (WP-1.12: the save guard refuses every save while a Python run is in flight).
# Guide: docs/h1-verification-fixtures.md ("D12.12 Lifted by the human" and the S1..S8 rows).
#
# CLICKING THIS BUTTON REPLACES THE D12 HOST: it registers ONE dispatch delegate with
# PythonBridge.RegisterPythonHost under the identity "IronPython|<this script's path>", the same way the D12Host
# button does. Click the D12Host button again afterwards to get the D12 host back.
#
# The kernel calls the delegate (through the throwaway core's core.h1-py op) on the Revit UI thread INSIDE a
# Python run; the request's "case" field picks what the delegate does. Each save case attempts ONE save from
# inside the run, records what happened and never retries. WP-1.12 expects the save guard to cancel it ("a Python
# run is in flight") even when the human lifted the guard.
#
# Safety limits built into this host:
#   - Every save case REFUSES unless PythonBridge.GuardIsArmed is False (the human lifted the guard on purpose;
#     with the guard armed the old guard already covers the case and this fixture has nothing to show).
#   - "new-project-saveas" also refuses unless req["scratchDir"] is an existing directory and the target file
#     <scratchDir>\h1-s1.rvt does not exist yet; it writes nothing else and only under scratchDir.
#   - "save-active" refuses unless the ACTIVE document's Title equals req["throwawayTitle"] AND its file path
#     is non-empty AND lies under req["scratchDir"] (full paths via System.IO.Path.GetFullPath, the folder with a
#     trailing separator, compared OrdinalIgnoreCase). It saves only that throwaway document.
#   - "open-file-save" saves ONLY req["path"], a copy the human names and can lose. It is the one case whose
#     target is not under scratchDir. It refuses when ANY open document's path equals that full path
#     (OrdinalIgnoreCase): opening an already-open file returns the open document, which may be real work.
#   - No Close(True) (it saves), no synchronize-with-central case, no gate or guard command is ever called.
#
# Written for pyRevit's default IronPython 2.7 engine (syntax also valid CPython 3). The delegate must outlive
# this script run, so the engine is kept alive with __persistentengine__ (pyRevit IronPython feature).
from __future__ import print_function

__persistentengine__ = True  # noqa: F841  (read by pyRevit)

import json
import os
import traceback

import clr
import System
from System import Func

clr.AddReference("RevitAPI")
clr.AddReference("RevitAPIUI")
from Autodesk.Revit.DB import Level, Transaction  # noqa: E402

for _asm in System.AppDomain.CurrentDomain.GetAssemblies():
    if _asm.GetName().Name == "RvtDevHarness.Shim":
        _b = _asm.GetType("RvtDevHarness.Shim.PythonBridge")
        if _b is not None and _b.GetProperty("IsLive").GetValue(None):
            clr.AddReference(_asm)
            break

from RvtDevHarness.Shim import PythonBridge  # noqa: E402

UIAPP = __revit__  # noqa: F821  (pyRevit global: the UIApplication)
APP = UIAPP.Application
SCRIPT_PATH = __file__
IDENTITY = "IronPython|" + SCRIPT_PATH


def _active_doc():
    uidoc = UIAPP.ActiveUIDocument
    return uidoc.Document if uidoc is not None else None


def _gate_state():
    return {"gateOpen": PythonBridge.GateIsOpen, "guardArmed": PythonBridge.GuardIsArmed,
            "gateEpoch": int(PythonBridge.GateEpoch)}  # a .NET long is '3L' to IronPython json


def _mtime(path):
    """The file's modification time (seconds), or None when it does not exist."""
    try:
        return os.path.getmtime(path) if os.path.exists(path) else None
    except Exception:  # noqa: BLE001
        return None


def _add_level(doc, elevation):
    t = Transaction(doc, "h1 save-refusal level")
    t.Start()
    Level.Create(doc, elevation)
    return str(t.Commit())


def _attempt(save_call):
    """Calls save_call() ONCE. Returns "returned" or "threw: <Type>: <message>". Never retries."""
    try:
        save_call()
        return "returned"
    except Exception as ex:  # noqa: BLE001
        return "threw: " + type(ex).__name__ + ": " + str(ex)


def _full_path(path):
    """System.IO.Path.GetFullPath(path), or None when path is empty or cannot be normalised (callers refuse)."""
    if not path:
        return None
    try:
        return System.IO.Path.GetFullPath(path)
    except Exception:  # noqa: BLE001
        return None


def _same_path(a, b):
    """Ordinal, case-insensitive equality of two already-normalised paths. False when either is missing."""
    if a is None or b is None:
        return False
    return System.String.Equals(a, b, System.StringComparison.OrdinalIgnoreCase)


def _is_under_dir(path, root):
    """True only when the full form of path starts with the full form of root plus a trailing separator.

    OrdinalIgnoreCase; anything that cannot be normalised answers False (the caller refuses).
    """
    full_path = _full_path(path)
    full_root = _full_path(root)
    if full_path is None or full_root is None:
        return False
    sep = str(System.IO.Path.DirectorySeparatorChar)
    if not full_root.endswith(sep):
        full_root = full_root + sep
    if len(full_path) <= len(full_root):
        return False
    return _same_path(full_path[:len(full_root)], full_root)


def _open_doc_with_path(full):
    """The PathName of the first open document whose full path equals full, else None.

    A document whose path cannot be normalised is treated as a match (fail closed).
    """
    for d in APP.Documents:
        p = d.PathName
        if not p:
            continue
        fp = _full_path(p)
        if fp is None or _same_path(fp, full):
            return p
    return None


def _refuse_if_guard_armed(out):
    if PythonBridge.GuardIsArmed:
        out["refused"] = "the guard is armed; click the Save/Sync toggle so it reads ALLOWED first (this fixture only runs with it lifted)"
        return True
    return False


def handle(case, req):
    doc = _active_doc()
    out = {"case": case, "before": _gate_state()}

    if case == "noop":
        pass

    elif case == "gate-state":
        pass

    elif case == "new-project":  # S3, S4: create a project, add one level, leave it open. No save attempt.
        nd = APP.NewProjectDocument(APP.DefaultProjectTemplate)
        out["levelCommit"] = _add_level(nd, 337.0)
        out["newTitle"] = nd.Title

    elif case == "new-project-saveas":  # S1: SaveAs under scratchDir while the run is in flight
        if _refuse_if_guard_armed(out):
            pass
        else:
            scratch = req.get("scratchDir")
            if not scratch or not os.path.isdir(scratch):
                out["refused"] = "req.scratchDir must name an existing directory"
            else:
                target = os.path.join(scratch, "h1-s1.rvt")
                if os.path.exists(target):
                    out["refused"] = "the target already exists; delete it and run again: " + target
                else:
                    nd = APP.NewProjectDocument(APP.DefaultProjectTemplate)
                    out["newTitle"] = nd.Title
                    out["levelCommit"] = _add_level(nd, 337.0)
                    out["target"] = target
                    out["mtimeBefore"] = _mtime(target)
                    out["save"] = _attempt(lambda: nd.SaveAs(target))
                    out["mtimeAfter"] = _mtime(target)
                    out["fileWritten"] = os.path.exists(target)

    elif case == "save-active":  # S2: Save() of the throwaway saved project that is active
        if _refuse_if_guard_armed(out):
            pass
        elif doc is None:
            out["refused"] = "no active document"
        elif doc.Title != req.get("throwawayTitle"):
            out["refused"] = "the active document is not the named throwaway: " + doc.Title
        elif not doc.PathName:
            out["refused"] = "the active document has no file path (it was never saved)"
        elif not _is_under_dir(doc.PathName, req.get("scratchDir")):
            out["refused"] = ("the active document's file is not under req.scratchDir (pass the folder in the same form"
                              " as pathName): " + doc.PathName)
            out["pathName"] = doc.PathName
        else:
            path = doc.PathName
            out["target"] = path
            out["mtimeBefore"] = _mtime(path)
            out["save"] = _attempt(lambda: doc.Save())
            out["mtimeAfter"] = _mtime(path)
            out["fileWritten"] = out["mtimeBefore"] != out["mtimeAfter"]

    elif case == "open-file-save":  # S6: open the named disposable copy, add a level, Save() it
        if _refuse_if_guard_armed(out):
            pass
        else:
            path = req.get("path")
            full = _full_path(path)
            already_open = _open_doc_with_path(full) if full is not None else None
            if not path or full is None or not os.path.isfile(full):
                out["refused"] = "req.path must name an existing file (a disposable copy you can lose)"
            elif already_open is not None:
                out["refused"] = "req.path is already open in Revit; close it first (this case saves only a file it opens itself): " + already_open
            else:
                path = full
                out["target"] = path
                opened = APP.OpenDocumentFile(path)
                out["openedTitle"] = opened.Title
                out["levelCommit"] = _add_level(opened, 333.0)
                out["mtimeBefore"] = _mtime(path)
                out["save"] = _attempt(lambda: opened.Save())
                out["mtimeAfter"] = _mtime(path)
                out["fileWritten"] = out["mtimeBefore"] != out["mtimeAfter"]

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

    try:
        result = handle(case, req)
        result["op"] = op
        result["runId"] = run_id
        return json.dumps(result)
    except Exception as ex:  # noqa: BLE001
        return json.dumps({"case": case, "hostError": type(ex).__name__ + ": " + str(ex),
                           "trace": traceback.format_exc()[-1500:]})


ok = PythonBridge.RegisterPythonHost(Func[str, str, str, str](dispatch), IDENTITY)
print("H1-D12SaveRefusal host registered: %s (identity %s)" % (ok, IDENTITY))
print("Gate/guard now: %s" % json.dumps(_gate_state()))
