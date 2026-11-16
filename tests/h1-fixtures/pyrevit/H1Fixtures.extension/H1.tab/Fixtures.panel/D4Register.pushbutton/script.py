# -*- coding: utf-8 -*-
# H1 LIVE-VERIFICATION FIXTURE - pyRevit TEST SCRIPT. NOT FOR NORMAL USE.
# Row: H1-D4 (and the "repeat H1-D4" step of H1-D8). Registers a do-nothing Python host four times:
#   1. identity "IronPython|C:\test"                      -> True + first-registration SECURITY line
#   2. the same identity again                             -> "Python host REPLACED (generation 1 -> 2) ... same identity"
#   3. a different identity                                -> "... DIFFERENT identity"
#   4. an identity containing CR LF and a fake log line    -> exactly ONE physical log line
# The registered delegate answers "{}" and does nothing else. The registration lasts until Revit closes or
# another registration replaces it (H1-D12 host replaces it). Guide: docs/h1-verification-fixtures.md.
# Written for pyRevit's default IronPython 2.7 engine (syntax also valid CPython 3).
from __future__ import print_function

import clr
import System
from System import Func

for asm in System.AppDomain.CurrentDomain.GetAssemblies():
    if asm.GetName().Name == "RvtDevHarness.Shim":
        bridge = asm.GetType("RvtDevHarness.Shim.PythonBridge")
        if bridge is not None and bridge.GetProperty("IsLive").GetValue(None):
            clr.AddReference(asm)
            break

from RvtDevHarness.Shim import PythonBridge  # noqa: E402


def do_nothing(op, request_json, run_id):
    return "{}"


steps = [
    ("1 first", "IronPython|C:\\test"),
    ("2 same identity", "IronPython|C:\\test"),
    ("3 different identity", "IronPython|C:\\other-h1"),
    ("4 CR LF in identity", "IronPython|C:\\test\r\n2099-01-01 00:00:00 [INF] FAKE LOG LINE"),
]

for label, identity in steps:
    ok = PythonBridge.RegisterPythonHost(Func[str, str, str, str](do_nothing), identity)
    print("H1-D4 step %s: RegisterPythonHost returned %s" % (label, ok))

print("Now run: rvtharness logs --tail 20   (compare with the guide's expected lines)")
