#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using Newtonsoft.Json;
using Unity.Pipeline.Compilation;
using Unity.Pipeline.Models;
using UnityEditor;
using UnityEngine;

namespace ALittle.CodelyBridge
{
    /// <summary>
    /// <c>execute_csharp_script</c> 的实现：把一段 C# 语句包进静态方法，内存编译后执行。
    /// 不写盘、不触发资源导入、不域重载。
    ///
    /// 编译走工程里 <c>com.unity.pipeline</c> 自带的 Roslyn（也就是 pipeline 的 <c>eval</c>
    /// 用的同一套），理由：再往 Assets/Plugins 塞一份 Microsoft.CodeAnalysis 要白搭十几 MB 包体。
    /// 但 <c>RoslynCompilationService</c> 是 internal，只能反射调它的 public <c>Compile</c>；
    /// 请求/结果类型 <see cref="CompilationRequest"/> / <see cref="CompilationResult"/> 是 public，可直接用。
    ///
    /// 与 eval 的差异（都是升级）：包装源码里的 <c>#line</c> 让报错行号回到用户脚本本身；
    /// 脚本顶部的 <c>using</c> 会被提升到命名空间外（eval 不支持，写了会编译不过）。
    /// </summary>
    public static class CodelyBridgeEval
    {
        private const string ServiceTypeName = "Unity.Pipeline.Compilation.RoslynCompilationService";

        public sealed class Outcome
        {
            public bool Success;
            public string Result;
            public string Error;
            public string ErrorDetails;
            public List<string> Logs = new List<string>();
            public List<DiagnosticInfo> Diagnostics = new List<DiagnosticInfo>();
            public long CompileMs;
            public long ExecuteMs;
        }

        public static Outcome Run(string code, string kind)
        {
            var outcome = new Outcome();

            if (string.IsNullOrWhiteSpace(code))
            {
                outcome.Error = "Bad Request";
                outcome.ErrorDetails = "script 为空";
                return outcome;
            }

            string id = Guid.NewGuid().ToString("N").Substring(0, 8);
            string typeName = "CodelyBridgeEval.Script_" + id;
            string source = BuildSource(id, code);

            var request = new CompilationRequest
            {
                SourceCode = source,
                AssemblyName = "CodelyBridge_" + id,
                DocumentPath = "CodelyBridge/" + kind + ".cs",
                LineNumberOffset = 0,
            };

            TryApplyEditorDefines(request);

            long compileStart = DateTime.UtcNow.Ticks;
            CompilationResult compilation;

            try
            {
                compilation = Compile(request);
            }
            catch (Exception ex)
            {
                outcome.Error = "Compilation Failed";
                outcome.ErrorDetails = ex.ToString();
                return outcome;
            }

            outcome.CompileMs = (DateTime.UtcNow.Ticks - compileStart) / TimeSpan.TicksPerMillisecond;
            outcome.Diagnostics = compilation?.Diagnostics ?? new List<DiagnosticInfo>();

            if (compilation == null || !compilation.Success || compilation.Assembly == null)
            {
                outcome.Error = "编译失败";
                outcome.ErrorDetails = DescribeDiagnostics(outcome.Diagnostics);
                return outcome;
            }

            Type type = compilation.Assembly.GetType(typeName);
            MethodInfo method = type?.GetMethod("Execute", BindingFlags.Public | BindingFlags.Static);
            if (method == null)
            {
                outcome.Error = "执行失败";
                outcome.ErrorDetails = $"编译产物里找不到 {typeName}.Execute()";
                return outcome;
            }

            // 抓执行期间的 Console 输出
            void OnLog(string condition, string stackTrace, LogType logType)
            {
                string prefix = logType == LogType.Error || logType == LogType.Exception || logType == LogType.Assert
                    ? "error"
                    : logType == LogType.Warning ? "warning" : "log";
                outcome.Logs.Add($"[{prefix}] {condition}");
            }

            long execStart = DateTime.UtcNow.Ticks;
            object returned = null;

            Application.logMessageReceived += OnLog;
            try
            {
                returned = method.Invoke(null, null);
            }
            catch (TargetInvocationException tie)
            {
                Exception inner = tie.InnerException ?? tie;
                outcome.Error = "运行时异常";
                outcome.ErrorDetails = $"{inner.GetType().Name}: {inner.Message}\n{inner.StackTrace}";
                return outcome;
            }
            catch (Exception ex)
            {
                outcome.Error = "运行时异常";
                outcome.ErrorDetails = ex.ToString();
                return outcome;
            }
            finally
            {
                Application.logMessageReceived -= OnLog;
                outcome.ExecuteMs = (DateTime.UtcNow.Ticks - execStart) / TimeSpan.TicksPerMillisecond;
            }

            outcome.Success = true;
            outcome.Result = Serialize(returned);
            return outcome;
        }

        // ─────────────────────────── 编译服务的反射入口 ───────────────────────────

        private static CompilationResult Compile(CompilationRequest request)
        {
            Assembly pipelineAssembly = typeof(CompilationRequest).Assembly;
            Type serviceType = pipelineAssembly.GetType(ServiceTypeName);

            if (serviceType == null)
                throw new MissingMemberException(
                    $"工程里的 {ServiceTypeName} 不存在。可能是 com.unity.pipeline 版本变了，" +
                    "需要把 CodelyBridgeEval.Compile 改成新入口。");

            MethodInfo compile = serviceType.GetMethod(
                "Compile",
                BindingFlags.Public | BindingFlags.Static,
                null,
                new[] { typeof(CompilationRequest) },
                null);

            if (compile == null)
                throw new MissingMemberException(
                    $"{ServiceTypeName} 上找不到 Compile(CompilationRequest) 重载，可能是 com.unity.pipeline 版本变了。");

            object result = compile.Invoke(null, new object[] { request });
            return result as CompilationResult;
        }

        /// <summary>
        /// 把工程的编译宏传给 Roslyn，让脚本里的 <c>#if UNITY_EDITOR</c> 之类按真实情况生效。
        /// 该属性是 internal，反射写；失败不影响主流程。
        /// </summary>
        private static void TryApplyEditorDefines(CompilationRequest request)
        {
            try
            {
                PropertyInfo p = typeof(CompilationRequest).GetProperty(
                    "PreprocessorSymbols",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

                if (p == null || !p.CanWrite) return;

                string[] defines = EditorUserBuildSettings.activeScriptCompilationDefines;
                if (defines != null && defines.Length > 0)
                    p.SetValue(request, defines);
            }
            catch
            {
                // 版本差异：拿不到就是没有宏，退化成默认解析
            }
        }

        // ─────────────────────────── 代码包装 ───────────────────────────

        /// <summary>
        /// 生成包装源码：用户脚本作为方法体嵌入，顶部连续的 <c>using X;</c> 提到命名空间外。
        /// 用 <c>#line 1</c> 把诊断行号映射回用户脚本，报错不会带上包装偏移。
        /// </summary>
        private static string BuildSource(string id, string userCode)
        {
            var usings = new List<string>
            {
                "using System;",
                "using System.Collections.Generic;",
                "using System.Linq;",
                "using System.Text;",
                "using UnityEngine;",
            };

            if (Application.isEditor) usings.Add("using UnityEditor;");

            string body = ExtractLeadingUsings(userCode, usings);

            var sb = new StringBuilder();
            sb.Append("// <auto-generated> Codely Bridge 临时包装，不落盘 </auto-generated>\n");
            foreach (string u in usings) sb.Append(u).Append('\n');
            sb.Append('\n');
            sb.Append("namespace CodelyBridgeEval\n{\n");
            sb.Append("    public static class Script_").Append(id).Append("\n    {\n");
            sb.Append("        public static object Execute()\n        {\n");
            sb.Append("#line 1 \"CodelyBridgeScript\"\n");
            sb.Append(body);
            sb.Append("\n#line default\n");
            sb.Append("            return null;\n");
            sb.Append("        }\n    }\n}\n");
            return sb.ToString();
        }

        private static string ExtractLeadingUsings(string code, List<string> usings)
        {
            string[] lines = code.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            int i = 0;

            while (i < lines.Length)
            {
                string trimmed = lines[i].Trim();

                if (trimmed.Length == 0 || trimmed.StartsWith("//"))
                {
                    i++;
                    continue;
                }

                if (IsUsingDirective(trimmed))
                {
                    if (!usings.Contains(trimmed)) usings.Add(trimmed);
                    i++;
                    continue;
                }

                break;
            }

            // 被抽走的行用空行占位，保证 #line 的真实行号不偏移
            var body = new StringBuilder();
            for (int k = 0; k < i; k++) body.Append('\n');
            for (int k = i; k < lines.Length; k++)
            {
                body.Append(lines[k]);
                if (k < lines.Length - 1) body.Append('\n');
            }

            return body.ToString();
        }

        /// <summary>
        /// 判断一行是不是"using 指令"，而不是 C# 8 的 <c>using var x = ...;</c> 声明。
        /// 后者长得极像（也以 using 开头、也以分号结尾），一旦被提到命名空间外就会变成
        /// 顶层语句并连带报一串莫名其妙的错，所以要显式排掉。
        /// </summary>
        private static bool IsUsingDirective(string trimmed)
        {
            if (!trimmed.StartsWith("using ", StringComparison.Ordinal)) return false;
            if (!trimmed.EndsWith(";", StringComparison.Ordinal)) return false;

            // using var x = ...;  /  using (var x = ...)  /  含表达式体
            if (trimmed.StartsWith("using var ", StringComparison.Ordinal)) return false;
            if (trimmed.IndexOf('(') >= 0) return false;
            if (trimmed.IndexOf("new ", StringComparison.Ordinal) >= 0) return false;
            if (trimmed.IndexOf("=>", StringComparison.Ordinal) >= 0) return false;

            // 剩下的视为 using X.Y.Z; / using static X.Y; / using A = X.Y;
            // 去掉 using 前缀与分号后必须是个非空的标识符串
            string inner = trimmed.Substring(6, trimmed.Length - 6 - 1).Trim();
            if (inner.Length == 0) return false;
            if (inner.StartsWith("static ", StringComparison.Ordinal)) inner = inner.Substring(7).Trim();

            foreach (char c in inner)
            {
                if (char.IsLetterOrDigit(c) || c == '_' || c == '.' || c == '=' || c == ' ' || c == ':') continue;
                return false;
            }

            return inner.Length > 0;
        }

        // ─────────────────────────── 结果处理 ───────────────────────────

        /// <summary>
        /// 用户可读的行号（1 基）。
        /// Roslyn 的 <c>#line</c> 映射结果在 <see cref="DiagnosticInfo.FileLine"/>，编译服务
        /// 已经按 1 基填好；<see cref="DiagnosticInfo.Line"/> 是包装源码里的原始 0 基行号，
        /// 对使用者没有意义，只作兜底。
        /// </summary>
        public static int DisplayLine(DiagnosticInfo d)
        {
            if (d == null) return 0;
            if (!string.IsNullOrEmpty(d.File) && d.FileLine.HasValue) return d.FileLine.Value;
            return d.Line + 1;
        }

        private static string DescribeDiagnostics(List<DiagnosticInfo> diagnostics)
        {
            if (diagnostics == null || diagnostics.Count == 0)
                return "编译失败，但没有返回诊断信息。";

            var sb = new StringBuilder();
            foreach (DiagnosticInfo d in diagnostics)
            {
                if (!string.Equals(d.Severity, "error", StringComparison.OrdinalIgnoreCase)) continue;
                sb.Append("第 ").Append(DisplayLine(d)).Append(" 行 第 ").Append(d.Column + 1).Append(" 列: ");
                sb.Append(d.Message).Append('\n');
            }

            if (sb.Length == 0) return "编译失败（只有警告，没有可定位的错误行号）。";
            return sb.ToString().TrimEnd();
        }

        private static string Serialize(object value)
        {
            if (value == null) return null;
            if (value is string s) return s;

            if (value is UnityEngine.Object unityObject)
            {
                if (unityObject == null) return "(已销毁的 Unity 对象)";
                return $"{unityObject.GetType().Name} \"{unityObject.name}\"";
            }

            if (value is bool || value is int || value is long || value is float || value is double || value is decimal)
                return Convert.ToString(value, CultureInfo.InvariantCulture);

            try
            {
                return JsonConvert.SerializeObject(value, Formatting.Indented);
            }
            catch
            {
                return value.ToString();
            }
        }
    }
}
#endif
