# -*- coding: utf-8 -*-
# H1 LIVE-VERIFICATION FIXTURE - pyRevit TEST SCRIPT. NOT FOR NORMAL USE.
# Row: H1-D3. Lists every loaded copy of RvtDevHarness.Shim (location, and on Revit 2025 its
# AssemblyLoadContext) and whether its PythonBridge is the live one.
# Expected (audit 1.5a H1-2): exactly ONE copy. If two exist, RegisterPythonHost on the non-live copy must
# return False (fail closed) - record which. Read-only. Guide: docs/h1-verification-fixtures.md.
# Written for pyRevit's default IronPython 2.7 engine (syntax also valid CPython 3).
from __future__ import print_function

import System

copies = [a for a in System.AppDomain.CurrentDomain.GetAssemblies() if a.GetName().Name == "RvtDevHarness.Shim"]
print("H1-D3: %d loaded copy/copies of RvtDevHarness.Shim" % len(copies))

for i, a in enumerate(copies):
    try:
        loc = a.Location
    except Exception as ex:
        loc = "<unreadable: %s>" % ex
    alc = "(net48: no AssemblyLoadContext)"
    try:
        loader = System.Type.GetType("System.Runtime.Loader.AssemblyLoadContext, System.Runtime.Loader")
        if loader is not None:
            ctx = loader.GetMethod("GetLoadContext").Invoke(None, System.Array[System.Object]([a]))
            alc = "%s" % (ctx.Name if ctx is not None else "null")
    except Exception as ex:
        alc = "<could not read: %s>" % ex
    live = "?"
    try:
        bridge = a.GetType("RvtDevHarness.Shim.PythonBridge")
        live = bridge.GetProperty("IsLive").GetValue(None) if bridge is not None else "(no PythonBridge)"
    except Exception as ex:
        live = "<threw: %s>" % ex
    print("  #%d %s | context=%s | PythonBridge.IsLive=%s" % (i + 1, loc, alc, live))
