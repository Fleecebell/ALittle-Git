#if UNITY_EDITOR
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace ALittle.CodelyBridge
{
    /// <summary>
    /// Unity 侧的 Codely TCP 桥服务端 —— <c>Tools/unity_bridge.py</c> 的对端。
    ///
    /// 协议（与客户端严格对应，改任何一条都要同步改 python 侧）：
    ///   1. 连上后服务端先发一行 banner，以 \n 结尾，含 <c>PROJECT_ROOT=&lt;urlencoded&gt;</c>
    ///   2. 客户端发：8 字节大端长度 + UTF-8 JSON  <c>{"type":"...","params":{...}}</c>
    ///   3. 服务端回：8 字节大端长度 + UTF-8 JSON  <c>{"success":bool,"data":{"data":{...}},...}</c>
    ///   4. 同一连接可连续发多条（长连接），读完一条回一条。
    ///
    /// 线程模型：监听与读写在后台线程，真正执行命令一律 marshal 回主线程
    /// （UnityEditor / UnityEngine 的绝大多数 API 只能在主线程调用）。
    ///
    /// 发现机制：端口写进 <c>Temp/.com-unity-codely.json</c> 和工程根同名文件，
    /// 内容 <c>{"unity_port":27900,"reason":"ready",...}</c>，客户端据此找端口。
    /// 退出或域重载前删掉心跳，避免客户端连到死端口。
    /// </summary>
    [InitializeOnLoad]
    public static class CodelyBridgeServer
    {
        public const string HeartbeatFileName = ".com-unity-codely.json";
        public const int ProtocolVersion = 1;
        public const int DefaultPortStart = 27900;
        public const int DefaultPortEnd = 27999;

        /// <summary>单条命令在主线程上等待的上限；编译或模态弹窗会卡住主线程。</summary>
        private const int MainThreadWaitSeconds = 180;

        private static TcpListener _listener;
        private static Thread _acceptThread;
        private static volatile bool _running;
        private static int _port;
        private static bool _restartQueued;

        private sealed class PendingCall
        {
            public string Type;
            public string ParamsJson;
            public string ResponseJson;
            public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
        }

        private static readonly ConcurrentQueue<PendingCall> Pending = new ConcurrentQueue<PendingCall>();

        public static int Port => _port;
        public static bool IsRunning => _running;

        public static string ProjectRoot =>
            Directory.GetParent(Application.dataPath)?.FullName ?? Directory.GetCurrentDirectory();

        static CodelyBridgeServer()
        {
            EditorApplication.update -= Pump;
            EditorApplication.update += Pump;

            EditorApplication.quitting += Stop;
            AssemblyReloadEvents.beforeAssemblyReload += Stop;

            // delayCall 而不是立刻启动：静态构造可能早于编辑器网络栈/工程路径就绪。
            EditorApplication.delayCall += TryStart;
        }

        // ─────────────────────────── 生命周期 ───────────────────────────

        public static void TryStart()
        {
            if (_running) return;

            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                // 编译期间开监听，域重载会把它带走；等下一轮。
                QueueRestart(1.0);
                return;
            }

            int port = 0;
            TcpListener listener = null;

            foreach (int candidate in CandidatePorts())
            {
                try
                {
                    var l = new TcpListener(IPAddress.Loopback, candidate);
                    l.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    l.Start(16);
                    listener = l;
                    port = ((IPEndPoint)l.LocalEndpoint).Port;
                    break;
                }
                catch (SocketException)
                {
                    // 端口被占，试下一个
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[Codely 桥] 绑定 {candidate} 失败：{ex.Message}");
                }
            }

            if (listener == null)
            {
                Debug.LogError($"[Codely 桥] {DefaultPortStart}-{DefaultPortEnd} 全部被占用，服务未启动。");
                return;
            }

            _listener = listener;
            _port = port;
            _running = true;

            _acceptThread = new Thread(AcceptLoop)
            {
                IsBackground = true,
                Name = "CodelyBridge-Accept",
            };
            _acceptThread.Start();

            WriteHeartbeat();

            Debug.Log($"[Codely 桥] 已启动 127.0.0.1:{port}（协议 v{ProtocolVersion}）。" +
                      "客户端：python Tools/unity_bridge.py doctor");
        }

        private static System.Collections.Generic.IEnumerable<int> CandidatePorts()
        {
            string env = Environment.GetEnvironmentVariable("CODELY_BRIDGE_PORT");
            if (!string.IsNullOrEmpty(env) && int.TryParse(env, out int fixedPort) && fixedPort > 0)
            {
                yield return fixedPort;
                yield break;
            }

            for (int p = DefaultPortStart; p <= DefaultPortEnd; p++) yield return p;
        }

        private static void QueueRestart(double delaySeconds)
        {
            if (_restartQueued) return;
            _restartQueued = true;

            double due = EditorApplication.timeSinceStartup + delaySeconds;
            void Tick()
            {
                if (EditorApplication.timeSinceStartup < due) return;
                EditorApplication.update -= Tick;
                _restartQueued = false;
                TryStart();
            }

            EditorApplication.update += Tick;
        }

        public static void Stop()
        {
            _running = false;

            try { _listener?.Stop(); }
            catch { /* 已关闭 */ }
            _listener = null;

            try
            {
                if (_acceptThread != null && _acceptThread.IsAlive)
                    _acceptThread.Join(500);
            }
            catch { /* 忽略 */ }
            _acceptThread = null;

            // 放掉所有还在等结果的调用方，避免客户端线程永久挂住
            while (Pending.TryDequeue(out var call))
            {
                call.ResponseJson = Error("Bridge Stopped", "Unity 桥已停止（域重载或编辑器退出）");
                call.Done.Set();
            }

            DeleteHeartbeat();
        }

        // ─────────────────────────── 监听与收发 ───────────────────────────

        private static void AcceptLoop()
        {
            while (_running)
            {
                TcpClient client;
                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch (Exception)
                {
                    if (!_running) return;
                    continue;
                }

                ThreadPool.QueueUserWorkItem(_ => ServeClient(client));
            }
        }

        private static void ServeClient(TcpClient client)
        {
            try
            {
                using (client)
                {
                    client.NoDelay = true;
                    client.ReceiveTimeout = 60000;
                    client.SendTimeout = 60000;

                    NetworkStream stream = client.GetStream();

                    byte[] banner = Encoding.UTF8.GetBytes(BuildBanner());
                    stream.Write(banner, 0, banner.Length);
                    stream.Flush();

                    while (_running)
                    {
                        string request = ReadFrame(stream);
                        if (request == null) return; // 对端关闭

                        string response = Dispatch(request);
                        WriteFrame(stream, response);
                    }
                }
            }
            catch (Exception)
            {
                // 客户端提前断开、超时等，静默收尾即可，不往 Console 刷红字
            }
        }

        private static string BuildBanner()
        {
            string root = Uri.EscapeDataString(ProjectRoot ?? "");
            return $"CODELY-BRIDGE {ProtocolVersion} PROJECT_ROOT={root} PID={System.Diagnostics.Process.GetCurrentProcess().Id}\n";
        }

        /// <summary>读 8 字节大端长度 + body；对端正常关闭返回 null。</summary>
        private static string ReadFrame(NetworkStream stream)
        {
            byte[] header = ReadExact(stream, 8);
            if (header == null) return null;

            ulong length = 0;
            for (int i = 0; i < 8; i++) length = (length << 8) | header[i];

            if (length == 0) return "";
            if (length > 32UL * 1024 * 1024) throw new InvalidOperationException("请求体超过 32MB");

            byte[] body = ReadExact(stream, (int)length);
            if (body == null) return null;

            return Encoding.UTF8.GetString(body);
        }

        private static void WriteFrame(NetworkStream stream, string response)
        {
            byte[] payload = Encoding.UTF8.GetBytes(response ?? "");
            byte[] frame = new byte[8 + payload.Length];
            ulong length = (ulong)payload.Length;
            for (int i = 0; i < 8; i++) frame[i] = (byte)(length >> (8 * (7 - i)));
            Buffer.BlockCopy(payload, 0, frame, 8, payload.Length);
            stream.Write(frame, 0, frame.Length);
            stream.Flush();
        }

        private static byte[] ReadExact(NetworkStream stream, int count)
        {
            byte[] buffer = new byte[count];
            int read = 0;
            while (read < count)
            {
                int n = stream.Read(buffer, read, count - read);
                if (n <= 0) return null;
                read += n;
            }
            return buffer;
        }

        // ─────────────────────────── 主线程调度 ───────────────────────────

        private static void Pump()
        {
            // 每帧最多处理 4 条，避免一条长命令把编辑器卡哭
            for (int budget = 4; budget > 0; budget--)
            {
                if (!Pending.TryDequeue(out PendingCall call)) return;

                long start = (long)(EditorApplication.timeSinceStartup * 1000);
                try
                {
                    JToken data = CodelyBridgeCommands.Handle(call.Type, call.ParamsJson);
                    long elapsed = (long)(EditorApplication.timeSinceStartup * 1000) - start;
                    call.ResponseJson = CodelyBridgeCommands.Ok(data, call.Type, elapsed);
                }
                catch (Exception ex)
                {
                    call.ResponseJson = Error("Command Failed", ex.ToString());
                }
                finally
                {
                    call.ResponseJson ??= Error("No Response", "命令没有产生结果");
                    call.Done.Set();
                }
            }
        }

        private static string Dispatch(string requestJson)
        {
            JObject root;
            try
            {
                root = JObject.Parse(requestJson);
            }
            catch (Exception ex)
            {
                return Error("Bad Request", "请求不是合法 JSON：" + ex.Message);
            }

            var call = new PendingCall
            {
                Type = (string)root["type"] ?? "",
                ParamsJson = (root["params"] as JObject)?.ToString(Formatting.None) ?? "{}",
            };

            if (string.IsNullOrWhiteSpace(call.Type))
                return Error("Bad Request", "缺少 type 字段");

            Pending.Enqueue(call);

            // 非主线程调用，这里等主线程执行完
            if (!call.Done.Wait(TimeSpan.FromSeconds(MainThreadWaitSeconds)))
                return Error("Timeout",
                    $"编辑器主线程 {MainThreadWaitSeconds}s 内没有响应（可能正在编译、导入资源或弹着模态窗口）");

            return call.ResponseJson;
        }

        internal static string Error(string error, string details)
        {
            var o = new JObject
            {
                ["success"] = false,
                ["error"] = error,
                ["errorDetails"] = details,
                ["data"] = new JObject { ["data"] = new JObject() },
            };
            return o.ToString(Formatting.None);
        }

        // ─────────────────────────── 心跳文件 ───────────────────────────

        private static void WriteHeartbeat()
        {
            string root = ProjectRoot;

            var o = new JObject
            {
                ["unity_port"] = _port,
                ["reason"] = "ready",
                ["protocol"] = ProtocolVersion,
                ["pid"] = System.Diagnostics.Process.GetCurrentProcess().Id,
                ["project_root"] = root,
                ["unity_version"] = Application.unityVersion,
                ["started_at"] = DateTime.Now.ToString("o"),
            };

            string json = o.ToString(Formatting.Indented);

            foreach (string path in HeartbeatPaths(root))
            {
                try
                {
                    string dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllText(path, json, new UTF8Encoding(false));
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[Codely 桥] 写下心跳 {path} 失败：{ex.Message}");
                }
            }
        }

        private static void DeleteHeartbeat()
        {
            string root = ProjectRoot;
            foreach (string path in HeartbeatPaths(root))
            {
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                }
                catch { /* 忽略 */ }
            }
        }

        private static System.Collections.Generic.IEnumerable<string> HeartbeatPaths(string root)
        {
            yield return Path.Combine(root, "Temp", HeartbeatFileName);
            yield return Path.Combine(root, HeartbeatFileName);
        }

        // ─────────────────────────── 菜单 ───────────────────────────

        [MenuItem("Tools/关卡工具/Codely 桥/重启服务", false, 60)]
        public static void MenuRestart()
        {
            Stop();
            TryStart();
        }

        [MenuItem("Tools/关卡工具/Codely 桥/查看状态", false, 61)]
        public static void MenuStatus()
        {
            string state = _running
                ? $"运行中：127.0.0.1:{_port}\n协议 v{ProtocolVersion}\n心跳：Temp/{HeartbeatFileName}"
                : "未运行（端口全部占用，或编辑器正在编译）";

            Debug.Log("[Codely 桥] " + state.Replace("\n", " | "));
            EditorUtility.DisplayDialog("Codely 桥", state, "好");
        }

        [MenuItem("Tools/关卡工具/Codely 桥/复制客户端命令", false, 62)]
        public static void MenuCopyCommand()
        {
            EditorGUIUtility.systemCopyBuffer = "python Tools/unity_bridge.py doctor";
            Debug.Log("[Codely 桥] 已复制：python Tools/unity_bridge.py doctor");
        }

        [MenuItem("Tools/关卡工具/Codely 桥/自检（本地回环）", false, 63)]
        public static void MenuSelfTest()
        {
            if (!_running)
            {
                EditorUtility.DisplayDialog("Codely 桥", "服务未运行，先点「重启服务」。", "好");
                return;
            }

            // 主线程直接跑一次命令，验证命令层；不走 socket（避免自己等自己）
            try
            {
                JToken data = CodelyBridgeCommands.Handle("ping", "{}");
                EditorUtility.DisplayDialog("Codely 桥", "命令层正常：\n" + data.ToString(Formatting.Indented), "好");
            }
            catch (Exception ex)
            {
                EditorUtility.DisplayDialog("Codely 桥", "命令层异常：\n" + ex.Message, "好");
            }
        }
    }
}
#endif
