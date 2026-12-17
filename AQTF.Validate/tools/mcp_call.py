#!/usr/bin/env python3
"""Call tools on the real aqtf-mcp process over stdio (for development and demos).
   python tools/mcp_call.py VAULT_DIR path/to/aqtf-mcp.dll  tool '{"arg": "value"}'  [tool '{...}' ...]"""
import json, subprocess, sys
vault, dll, *calls = sys.argv[1:]
p = subprocess.Popen(["dotnet", dll, "--root", vault], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, encoding="utf-8", bufsize=1)
n = 0
def rpc(method, params=None, notify=False):
    global n
    m = {"jsonrpc": "2.0", "method": method}
    if params is not None: m["params"] = params
    if not notify: n += 1; m["id"] = n
    p.stdin.write(json.dumps(m) + "\n"); p.stdin.flush()
    return None if notify else json.loads(p.stdout.readline())
rpc("initialize", {"protocolVersion": "2025-06-18", "capabilities": {}, "clientInfo": {"name": "dev", "version": "0"}})
rpc("notifications/initialized", notify=True)
for tool, args in zip(calls[::2], calls[1::2]):
    r = rpc("tools/call", {"name": tool, "arguments": json.loads(args)})
    if "error" in r: print(f"### {tool} {args}\nPROTOCOL ERROR {r['error']}\n"); continue
    res = r["result"]
    print(f"### {tool} {args}  {'[isError]' if res.get('isError') else ''}\n{res['content'][0]['text']}\n")
p.stdin.close(); p.wait(timeout=10)
