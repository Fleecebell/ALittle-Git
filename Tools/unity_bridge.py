# -*- coding: utf-8 -*-
"""Unity Codely TCP 桥客户端。

服务端在本工程内：Assets/Editor/CodelyBridge/（编辑器加载时自动起，127.0.0.1:27900-27999）。
协议：服务端先发一行 banner（含 PROJECT_ROOT=），之后 8 字节大端长度 + JSON 一来一回。

用法：
  python Tools/unity_bridge.py doctor
  python Tools/unity_bridge.py scene_info
  python Tools/unity_bridge.py read_console 30
  python Tools/unity_bridge.py json '{"type":"manage_editor","params":{"action":"get_state"}}'
  python Tools/unity_bridge.py execute_csharp 'return Application.unityVersion;'
  python Tools/unity_bridge.py play | pause | stop | refresh

库用：
  from unity_bridge import send_tcp_command, get_unity_port
"""
import json, os, re, socket, struct, sys, time

sys.stdout.reconfigure(encoding="utf-8")

PROJECT_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def _project_root_from_banner(banner: bytes) -> str:
    m = re.search(rb"PROJECT_ROOT=([^\s]+)", banner)
    if not m:
        return ""
    from urllib.parse import unquote
    return unquote(m.group(1).decode("utf-8", "ignore"))


def get_unity_port(verbose: bool = False) -> int:
    """按优先级发现桥端口：环境变量 > Temp心跳 > 根心跳 > Editor.log。"""
    # 1. 显式覆盖
    env = os.environ.get("UNITY_BRIDGE_PORT")
    if env and env.isdigit() and int(env) > 0:
        return int(env)

    # 2/3. 心跳文件
    for p in (
        os.path.join(PROJECT_ROOT, "Temp", ".com-unity-codely.json"),
        os.path.join(PROJECT_ROOT, ".com-unity-codely.json"),
    ):
        try:
            cfg = json.load(open(p, encoding="utf-8"))
            port = int(cfg.get("unity_port", -1))
            if port > 0 and cfg.get("reason") == "ready" and _alive(port):
                return port
        except Exception:
            continue

    # 4. Editor.log 扫最后一个匹配
    log = os.path.join(os.environ.get("LOCALAPPDATA", ""), "Unity", "Editor", "Editor.log")
    try:
        with open(log, "rb") as f:
            f.seek(0, os.SEEK_END)
            size = f.tell()
            f.seek(max(0, size - 16 * 1024 * 1024))
            tail = f.read().decode("utf-8", "ignore")
        matches = re.findall(r"(?:Codely-Bridge.*?port|NativeTcpBridge(?: started| running)? on port|Server started on port)\s*(\d+)", tail, re.I)
        for port in reversed(matches):
            if _alive(int(port)):
                return int(port)
    except Exception:
        pass
    raise RuntimeError(
        "找不到可用的 Unity 桥端口。检查：1) Unity 是否打开着本工程；"
        "2) 菜单 Tools/关卡工具/Codely 桥/查看状态 是否显示「运行中」；"
        "3) 没起来就点「重启服务」。心跳文件应在 Temp/.com-unity-codely.json")


def _alive(port: int) -> bool:
    try:
        s = socket.create_connection(("127.0.0.1", port), timeout=1.0)
        s.close()
        return True
    except Exception:
        return False


def send_tcp_command(cmd: dict, port: int = 0, timeout: float = 30.0) -> dict:
    if not port:
        port = get_unity_port()
    s = socket.create_connection(("127.0.0.1", port), timeout=timeout)
    s.settimeout(timeout)
    try:
        # 读服务端 banner（一行，以 \n 结尾）
        buf = b""
        while b"\n" not in buf:
            chunk = s.recv(4096)
            if not chunk:
                raise ConnectionError("读 banner 时连接中断")
            buf += chunk
        leftover = buf[buf.index(b"\n") + 1:]

        payload = json.dumps(cmd, ensure_ascii=False).encode("utf-8")
        s.sendall(struct.pack(">Q", len(payload)) + payload)

        data = leftover
        while len(data) < 8:
            chunk = s.recv(8 - len(data))
            if not chunk:
                raise ConnectionError("读响应头时连接中断")
            data += chunk
        (length,) = struct.unpack(">Q", data[:8])
        body = data[8:]
        while len(body) < length:
            chunk = s.recv(min(1 << 20, length - len(body)))
            if not chunk:
                raise ConnectionError("读响应体时连接中断")
            body += chunk
        return json.loads(body.decode("utf-8"))
    finally:
        s.close()


def pretty(res: dict, limit: int = 8000):
    print(json.dumps(res, ensure_ascii=False, indent=1)[:limit])


def main():
    if len(sys.argv) < 2:
        print(__doc__)
        return
    cmd_name = sys.argv[1]
    args = sys.argv[2:]

    if cmd_name == "doctor":
        port = get_unity_port()
        res = send_tcp_command({"type": "manage_editor", "params": {"action": "get_state"}}, port)
        banner = "OK" if res.get("success") else "FAIL"
        print("selected_port:", port)
        print("editor:", banner)
        inner = (res.get("data") or {}).get("data") or {}
        print("isPlaying:", inner.get("isPlaying"), "isCompiling:", inner.get("isCompiling"))
        return
    if cmd_name == "port":
        print(get_unity_port())
        return
    if cmd_name == "refresh":
        print(send_tcp_command({"type": "manage_asset", "params": {"action": "refresh"}}))
        return
    if cmd_name == "read_console":
        n = int(args[0]) if args else 30
        print(json.dumps(send_tcp_command({"type": "read_console", "params": {"count": n}}), ensure_ascii=False, indent=1)[:12000])
        return
    if cmd_name == "clear_console":
        print(send_tcp_command({"type": "read_console", "params": {"action": "clear"}}))
        return
    if cmd_name == "scene_info":
        print(json.dumps(send_tcp_command({"type": "manage_scene", "params": {"action": "get_hierarchy"}}), ensure_ascii=False, indent=1)[:20000])
        return
    if cmd_name in ("play", "pause", "stop"):
        action = {"play": "play", "pause": "pause", "stop": "stop"}[cmd_name]
        print(send_tcp_command({"type": "manage_editor", "params": {"action": action}}))
        return
    if cmd_name == "execute_csharp":
        code = " ".join(args)
        res = send_tcp_command({"type": "execute_csharp_script", "params": {"script": code}})
        payload = (res.get("data") or {}).get("data") or {}
        print(payload.get("result", "(no return)"))
        for line in payload.get("logs", []) or []:
            print("  log:", line)
        if not res.get("success"):
            pretty(res)
        return
    if cmd_name == "json":
        print(json.dumps(send_tcp_command(json.loads(args[0])), ensure_ascii=False, indent=1)[:20000])
        return
    print("未知命令:", cmd_name)
    print(__doc__)


if __name__ == "__main__":
    try:
        main()
    except Exception as e:
        print("ERROR:", repr(e))
        sys.exit(1)
