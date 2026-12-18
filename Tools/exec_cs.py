# -*- coding: utf-8 -*-
"""从 .cs 文件执行 C# 脚本，避开 shell 转义地狱。

用法：
  python Tools/exec_cs.py Tools/cs/foo.cs
  python Tools/exec_cs.py Tools/cs/foo.cs --timeout 60
  python Tools/exec_cs.py Tools/cs/foo.cs --runtime          # Play 模式(exec_runtime_script)
"""
import os, sys
sys.stdout.reconfigure(encoding="utf-8")
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from unity_bridge import send_tcp_command

args = [a for a in sys.argv[1:]]
timeout = 30.0
runtime = False
if "--timeout" in args:
    i = args.index("--timeout")
    timeout = float(args[i + 1])
    del args[i:i + 2]
if "--runtime" in args:
    runtime = True
    args.remove("--runtime")

if not args:
    print("用法: python Tools/exec_cs.py <file.cs> [--timeout N] [--runtime]")
    sys.exit(1)

path = os.path.abspath(args[0])
code = open(path, encoding="utf-8").read()
cmd_type = "exec_runtime_script" if runtime else "execute_csharp_script"
res = send_tcp_command({"type": cmd_type, "params": {"script": code}}, timeout=timeout)
payload = (res.get("data", {}) or {}).get("data", {}) or {}
print(payload.get("result", "(无返回值)"))
for line in payload.get("logs", []) or []:
    print("   log:", line)
if not res.get("success"):
    import json
    print(json.dumps(res, ensure_ascii=False, indent=1))
    sys.exit(2)
