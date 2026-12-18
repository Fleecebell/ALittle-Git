#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace ALittle.CodelyBridge
{
    /// <summary>
    /// Console 环形缓冲。<c>read_console</c> 命令读这里，<c>clear</c> 清这里。
    ///
    /// 用 threaded 版回调：日志可能从工作线程来（构建、资源导入），
    /// 因此加锁并只做入队，序列化留给主线程。
    /// </summary>
    [InitializeOnLoad]
    public static class CodelyBridgeConsole
    {
        private const int Capacity = 2000;

        private struct Entry
        {
            public string Type;
            public string Message;
            public string Stack;
            public string Time;
        }

        private static readonly List<Entry> Entries = new List<Entry>(Capacity);
        private static readonly object Gate = new object();

        static CodelyBridgeConsole()
        {
            Application.logMessageReceivedThreaded -= OnLog;
            Application.logMessageReceivedThreaded += OnLog;
        }

        private static void OnLog(string condition, string stackTrace, LogType type)
        {
            var entry = new Entry
            {
                Type = TypeName(type),
                Message = condition ?? "",
                Stack = stackTrace ?? "",
                Time = DateTime.Now.ToString("HH:mm:ss.fff"),
            };

            lock (Gate)
            {
                Entries.Add(entry);
                if (Entries.Count > Capacity)
                    Entries.RemoveRange(0, Entries.Count - Capacity);
            }
        }

        private static string TypeName(LogType type)
        {
            switch (type)
            {
                case LogType.Error:
                case LogType.Exception:
                case LogType.Assert:
                    return "error";
                case LogType.Warning:
                    return "warning";
                default:
                    return "log";
            }
        }

        /// <summary>
        /// 取最近 <paramref name="count"/> 条；<paramref name="types"/> 为空表示全部。
        /// 返回的是"时间正序"的数组，最后一条是最新。
        /// </summary>
        public static JArray Snapshot(int count, string[] types, string contains)
        {
            var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (types != null)
                foreach (string t in types) if (!string.IsNullOrWhiteSpace(t)) wanted.Add(t.Trim());

            List<Entry> matched = new List<Entry>();

            lock (Gate)
            {
                for (int i = 0; i < Entries.Count; i++)
                {
                    Entry e = Entries[i];

                    if (wanted.Count > 0 && !wanted.Contains(e.Type)) continue;

                    if (!string.IsNullOrEmpty(contains) &&
                        e.Message.IndexOf(contains, StringComparison.OrdinalIgnoreCase) < 0 &&
                        e.Stack.IndexOf(contains, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    matched.Add(e);
                }
            }

            int skip = Math.Max(0, matched.Count - Math.Max(0, count));

            var arr = new JArray();
            for (int i = skip; i < matched.Count; i++)
            {
                Entry e = matched[i];
                var o = new JObject
                {
                    ["type"] = e.Type,
                    ["message"] = e.Message,
                    ["time"] = e.Time,
                };
                if (!string.IsNullOrEmpty(e.Stack))
                    o["stackTrace"] = e.Stack.Length > 4000 ? e.Stack.Substring(0, 4000) + "…" : e.Stack;

                arr.Add(o);
            }

            return arr;
        }

        public static int Total
        {
            get { lock (Gate) return Entries.Count; }
        }

        public static void Clear()
        {
            lock (Gate) Entries.Clear();
        }
    }
}
#endif
