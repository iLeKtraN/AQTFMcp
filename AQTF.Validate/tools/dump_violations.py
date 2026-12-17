#!/usr/bin/env python3
"""Emit the Python oracle's full violation set for one document, in the same JSON shape as `aqtf-validate dump`."""
import sys, json
sys.path.insert(0, sys.argv[2] if len(sys.argv) > 2 else ".")
import aqtf_validate_reference as R

a = R.Analysis(open(sys.argv[1], encoding="utf-8").read())
out = {rel: {k: {"msg": v["msg"], "line": v.get("line")} for k, v in sorted(d.items())} for rel, d in sorted(a.v.items())}
print(json.dumps(out, ensure_ascii=False, indent=1))
