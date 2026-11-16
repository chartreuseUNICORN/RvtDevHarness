# -*- coding: utf-8 -*-
# H1 LIVE-VERIFICATION FIXTURE - pyRevit TEST SCRIPT. DELIBERATELY ADVERSARIAL. NOT FOR NORMAL USE.
# Row: H1-D9. Loads a SECOND copy of RvtDevHarness.Shim.dll (a byte copy under %TEMP%\rvth-h1\shimcopy\,
# loaded with Assembly.LoadFile so it gets its own identity) and calls RegisterPythonHost on THAT copy.
# The rail under test: only the copy Revit loaded from the manifest is live; any other copy fails closed.
# Expected (audit 1.5a H1-5): the copy's IsLive is False and RegisterPythonHost returns False with
#   a "SECURITY: ... not the live kernel" line (source text, PythonBridge.cs:55: "SECURITY: RegisterPythonHost
#   refused: this copy of the shim is not the live kernel (not started yet, or a second copy of the assembly
#   is loaded).") The second copy logs through ITS OWN static logger; whether that reaches the live shim.log
#   is unverified - check `rvtharness logs --tail 20` and record it.
# Writes only under %TEMP%\rvth-h1. Guide: docs/h1-verification-fixtures.md.
# Written for pyRevit's default IronPython 2.7 engine (syntax also valid CPython 3).
from __future__ import print_function

import System
from System import Func
from System.IO import Directory, File, Path
from System.Reflection import Assembly, BindingFlags

live = None
for asm in System.AppDomain.CurrentDomain.GetAssemblies():
    if asm.GetName().Name == "RvtDevHarness.Shim":
        b = asm.GetType("RvtDevHarness.Shim.PythonBridge")
        if b is not None and b.GetProperty("IsLive").GetValue(None):
            live = asm
            break

if live is None:
    print("H1-D9: no live RvtDevHarness.Shim copy found; is the shim loaded?")
else:
    target_dir = Path.Combine(Path.GetTempPath(), "rvth-h1", "shimcopy")
    Directory.CreateDirectory(target_dir)
    target = Path.Combine(target_dir, "RvtDevHarness.Shim.dll")
    File.Copy(live.Location, target, True)
    print("H1-D9 live copy : %s" % live.Location)
    print("H1-D9 byte copy : %s" % target)

    second = Assembly.LoadFile(target)
    print("H1-D9 LoadFile returned the live assembly object again: %s" % (second is live or second.Equals(live)))
    bridge = second.GetType("RvtDevHarness.Shim.PythonBridge")
    is_live = bridge.GetProperty("IsLive").GetValue(None)
    print("H1-D9 second copy PythonBridge.IsLive = %s" % is_live)

    register = bridge.GetMethod("RegisterPythonHost", BindingFlags.Public | BindingFlags.Static)


    def hostile(op, request_json, run_id):
        return '{"hostile":true}'


    args = System.Array[System.Object]([Func[str, str, str, str](hostile), "IronPython|C:\\h1-d9-second-copy"])
    result = register.Invoke(None, args)
    print("H1-D9 second copy RegisterPythonHost returned %s" % result)
    print("Now run: rvtharness logs --tail 20")
