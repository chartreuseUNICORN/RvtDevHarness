# -*- coding: utf-8 -*-
# H1 LIVE-VERIFICATION FIXTURE - pyRevit TEST SCRIPT. NOT FOR NORMAL USE.
# Row: H1-D2. Reads the four public read-only PythonBridge members of the live kernel:
#   IsLive, GateIsOpen, GuardIsArmed, GateEpoch.
# Expected (audit 1.5a H1-1 / 1.5c H1 2): IsLive True; GateIsOpen False; GuardIsArmed True (ribbon
# untouched); GateEpoch equals the number of times the human clicked "Open Gate" this session.
# Read-only: registers nothing, changes nothing. Guide: docs/h1-verification-fixtures.md.
# Written for pyRevit's default IronPython 2.7 engine (syntax also valid CPython 3).
from __future__ import print_function

import clr
import System

how = None
try:
    # The row's own spelling first.
    clr.AddReference("RvtDevHarness.Shim")
    how = 'clr.AddReference("RvtDevHarness.Shim")'
except Exception as ex:
    # Fallback: hand IronPython the already-loaded live assembly object.
    for asm in System.AppDomain.CurrentDomain.GetAssemblies():
        if asm.GetName().Name == "RvtDevHarness.Shim":
            clr.AddReference(asm)
            how = "clr.AddReference(<loaded assembly %s>) after: %s" % (asm.Location, ex)
            break

from RvtDevHarness.Shim import PythonBridge  # noqa: E402

print("H1-D2 reference via: %s" % how)
print("PythonBridge.IsLive       = %s" % PythonBridge.IsLive)
print("PythonBridge.GateIsOpen   = %s" % PythonBridge.GateIsOpen)
print("PythonBridge.GuardIsArmed = %s" % PythonBridge.GuardIsArmed)
print("PythonBridge.GateEpoch    = %s" % PythonBridge.GateEpoch)
