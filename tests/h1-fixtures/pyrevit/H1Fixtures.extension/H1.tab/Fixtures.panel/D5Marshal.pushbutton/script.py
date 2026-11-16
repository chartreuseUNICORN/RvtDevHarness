# -*- coding: utf-8 -*-
# H1 LIVE-VERIFICATION FIXTURE - pyRevit TEST SCRIPT. NOT FOR NORMAL USE.
# Row: H1-D5. Checks that a Python callable marshals to System.Func[string,string,string,string] and back,
# WITHOUT the harness: builds the delegate and invokes it locally. Registers nothing.
# Expected (audit 1.5a H1-4, UNVERIFIED there): works on both pyRevit engines. Run it once under the default
# IronPython engine and once under the CPython engine (pyRevit: put "#! python3" as the FIRST line of a copy
# of this file). Guide: docs/h1-verification-fixtures.md.
from __future__ import print_function

import sys

import clr  # noqa: F401  (pythonnet / IronPython bridge)
import System
from System import Func, String


def handler(op, request_json, run_id):
    return '{"op":"%s","len":%d,"run":"%s"}' % (op, len(request_json), run_id)


results = []
for name, factory in (("Func[str,str,str,str]", lambda: Func[str, str, str, str](handler)),
                      ("Func[String,String,String,String]", lambda: Func[String, String, String, String](handler))):
    try:
        d = factory()
        out = d.Invoke("h1.noop", "{}", "run-d5")
        results.append("%s -> %s (type %s; delegate %s)" % (name, out, type(out).__name__, d.GetType().FullName))
    except Exception as ex:
        results.append("%s -> FAILED: %s" % (name, ex))

print("H1-D5 engine: %s" % sys.version.replace("\n", " "))
print("H1-D5 CLR: %s" % System.Environment.Version)
for r in results:
    print("  " + r)
