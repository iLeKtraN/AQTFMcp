#!/usr/bin/env python3
"""Spawn the real aqtf-mcp process and speak MCP to it over stdio, as a client would.
   python tools/smoke_stdio.py FRAMEWORK.md path/to/aqtf-mcp.dll"""
import json, subprocess, sys, tempfile, os, shutil

fw, dll = sys.argv[1], sys.argv[2]
vault = tempfile.mkdtemp()
shutil.copy(fw, os.path.join(vault, "A_Quantum-Theological_Framework_v2_07.md"))
text = open(fw, encoding="utf-8").read().replace("\r\n", "\n")
i = text.index("\n## 9.")                                      # drop a section break to create a draft with a real change
open(os.path.join(vault, "draft.md"), "w", encoding="utf-8").write(text[:i] + "\n\nSee Psalm 119:105 and §77.7.\n" + text[i:])

p = subprocess.Popen(["dotnet", dll, "--root", vault], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                     text=True, encoding="utf-8", bufsize=1)
n = 0
def send(method, params=None, notify=False):
    global n
    m = {"jsonrpc": "2.0", "method": method}
    if params is not None: m["params"] = params
    if not notify: n += 1; m["id"] = n
    p.stdin.write(json.dumps(m) + "\n"); p.stdin.flush()
    if notify: return None
    line = p.stdout.readline()
    assert line.endswith("\n") and "\n" not in line[:-1], "reply must be exactly one line"
    return json.loads(line)

r = send("initialize", {"protocolVersion": "2025-06-18", "capabilities": {}, "clientInfo": {"name": "smoke", "version": "0"}})
print("initialize ->", r["result"]["serverInfo"], r["result"]["protocolVersion"])
send("notifications/initialized", notify=True)
print("tools      ->", [t["name"] for t in send("tools/list")["result"]["tools"]])
r = send("tools/call", {"name": "list_documents", "arguments": {}})
print("list_documents ->\n  " + r["result"]["content"][0]["text"].replace("\n", "\n  "))
r = send("tools/call", {"name": "validate", "arguments": {"target": "draft.md"}})
print("validate ->\n  " + r["result"]["content"][0]["text"].replace("\n", "\n  "))
assert r["result"]["structuredContent"]["gate"] == "closed"
p.stdin.close(); rc = p.wait(timeout=10)
err = p.stderr.read()
print("exit code:", rc, "| stderr:", err.strip().splitlines())
sys.exit(rc)
