#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace ALittle.CodelyBridge
{
    /// <summary>
    /// 桥的命令实现。全部在主线程执行（由 <see cref="CodelyBridgeServer"/> 调度）。
    /// 返回的 JToken 会被塞进 <c>{"data":{"data":...}}</c>。
    /// </summary>
    public static class CodelyBridgeCommands
    {
        public static string Ok(JToken data, string type, long elapsedMs)
        {
            var o = new JObject
            {
                ["success"] = true,
                ["type"] = type,
                ["executionTimeMs"] = elapsedMs,
                ["data"] = new JObject
                {
                    ["type"] = type,
                    ["data"] = data ?? new JObject(),
                },
            };
            return o.ToString(Formatting.None);
        }

        public static JToken Handle(string type, string paramsJson)
        {
            JObject p;
            try
            {
                p = string.IsNullOrWhiteSpace(paramsJson) ? new JObject() : JObject.Parse(paramsJson);
            }
            catch (Exception ex)
            {
                throw new ArgumentException("params 不是合法 JSON：" + ex.Message);
            }

            switch ((type ?? "").Trim().ToLowerInvariant())
            {
                case "ping": return Ping();
                case "help": return Help();
                case "manage_editor": return ManageEditor(p);
                case "manage_asset": return ManageAsset(p);
                case "read_console": return ReadConsole(p);
                case "manage_scene": return ManageScene(p);
                case "manage_gameobject": return ManageGameObject(p);
                case "execute_csharp_script":
                case "exec_csharp_script":
                case "exec_runtime_script":
                case "execute_csharp_script_runtime":
                    return ExecuteScript(p, type);
                default:
                    throw new NotSupportedException(
                        $"不支持的命令 type=\"{type}\"。发 {{\"type\":\"help\"}} 看支持列表。");
            }
        }

        // ─────────────────────────── ping / help ───────────────────────────

        private static JToken Ping()
        {
            return new JObject
            {
                ["pong"] = true,
                ["port"] = CodelyBridgeServer.Port,
                ["protocol"] = CodelyBridgeServer.ProtocolVersion,
                ["unityVersion"] = Application.unityVersion,
                ["projectRoot"] = CodelyBridgeServer.ProjectRoot,
                ["isPlaying"] = EditorApplication.isPlaying,
                ["isCompiling"] = EditorApplication.isCompiling,
                ["serverTime"] = DateTime.Now.ToString("o"),
            };
        }

        private static JToken Help()
        {
            var cmds = new JArray
            {
                Describe("ping", "连通性检查", "无"),
                Describe("help", "列出支持的命令", "无"),
                Describe("manage_editor", "编辑器状态与控制",
                    "action: get_state | play | pause | stop | step | execute_menu{path} | refresh | save_all | recompile"),
                Describe("manage_asset", "资源数据库",
                    "action: refresh | save_all | find{filter,limit}"),
                Describe("read_console", "读/清 Console",
                    "count, types[\"error\"|\"warning\"|\"log\"], filter, action: clear"),
                Describe("manage_scene", "场景",
                    "action: get_hierarchy{depth,maxNodes} | get_state | open{path} | save | list"),
                Describe("manage_gameobject", "游戏对象",
                    "action: find{name,contains,limit} | get{id|path|name} | select | set_transform | set_active | rename | create | delete | add_component"),
                Describe("execute_csharp_script", "内存编译并执行 C# 语句（工程内所有程序集可见）",
                    "script（方法体，可直接 return）"),
                Describe("exec_runtime_script", "同 execute_csharp_script，语义上用于 Play 模式观察运行时",
                    "script"),
            };

            return new JObject
            {
                ["protocol"] = CodelyBridgeServer.ProtocolVersion,
                ["commands"] = cmds,
            };
        }

        private static JObject Describe(string name, string desc, string ps)
        {
            return new JObject { ["type"] = name, ["description"] = desc, ["params"] = ps };
        }

        // ─────────────────────────── manage_editor ───────────────────────────

        private static JToken ManageEditor(JObject p)
        {
            string action = Str(p, "action", "get_state").Trim().ToLowerInvariant();

            switch (action)
            {
                case "get_state":
                case "state":
                    return EditorState();

                case "play":
                    EditorApplication.isPlaying = true;
                    return EditorState();

                case "pause":
                {
                    bool want = Bool(p, "value", !EditorApplication.isPaused);
                    EditorApplication.isPaused = want;
                    return EditorState();
                }

                case "stop":
                    EditorApplication.isPlaying = false;
                    return new JObject
                    {
                        ["requested"] = "stop",
                        ["isPlaying"] = EditorApplication.isPlaying,
                    };

                case "step":
                    EditorApplication.Step();
                    return new JObject { ["stepped"] = true, ["isPaused"] = EditorApplication.isPaused };

                case "execute_menu":
                {
                    string path = Str(p, "path");
                    if (string.IsNullOrEmpty(path)) throw new ArgumentException("execute_menu 需要 path");
                    bool ok = EditorApplication.ExecuteMenuItem(path);
                    return new JObject { ["path"] = path, ["executed"] = ok };
                }

                case "refresh":
                    AssetDatabase.Refresh();
                    return new JObject { ["refreshed"] = true };

                case "save_all":
                    AssetDatabase.SaveAssets();
                    return new JObject { ["saved"] = true };

                case "recompile":
                    // 强制触发一次脚本编译（改了 Editor 脚本但编辑器没自动刷新时用）
                    CompilationPipeline.RequestScriptCompilation();
                    return new JObject { ["recompiling"] = true };

                default:
                    throw new ArgumentException($"manage_editor 不认识的 action=\"{action}\"");
            }
        }

        private static JObject EditorState()
        {
            Scene scene = SceneManager.GetActiveScene();

            return new JObject
            {
                ["isPlaying"] = EditorApplication.isPlaying,
                ["isPaused"] = EditorApplication.isPaused,
                ["isCompiling"] = EditorApplication.isCompiling,
                ["isUpdating"] = EditorApplication.isUpdating,
                ["isPlayingOrWillChangePlaymode"] = EditorApplication.isPlayingOrWillChangePlaymode,
                ["playModeState"] = EditorApplication.isPlaying
                    ? (EditorApplication.isPaused ? "paused" : "playing")
                    : "stopped",
                ["unityVersion"] = Application.unityVersion,
                ["projectPath"] = CodelyBridgeServer.ProjectRoot,
                ["activeScene"] = scene.IsValid() ? scene.name : null,
                ["activeScenePath"] = scene.IsValid() ? scene.path : null,
                ["activeSceneDirty"] = scene.IsValid() && scene.isDirty,
                ["selected"] = Selection.activeGameObject != null ? Selection.activeGameObject.name : null,
                ["bridgePort"] = CodelyBridgeServer.Port,
            };
        }

        // ─────────────────────────── manage_asset ───────────────────────────

        private static JToken ManageAsset(JObject p)
        {
            string action = Str(p, "action", "refresh").Trim().ToLowerInvariant();

            switch (action)
            {
                case "refresh":
                {
                    AssetDatabase.Refresh(Bool(p, "force", false) ? ImportAssetOptions.ForceUpdate : ImportAssetOptions.Default);
                    return new JObject { ["refreshed"] = true };
                }

                case "save_all":
                    AssetDatabase.SaveAssets();
                    return new JObject { ["saved"] = true };

                case "find":
                {
                    string filter = Str(p, "filter", "");
                    int limit = Math.Max(1, Math.Min(500, Int(p, "limit", 50)));
                    string[] guids = string.IsNullOrEmpty(filter)
                        ? new string[0]
                        : AssetDatabase.FindAssets(filter);

                    var arr = new JArray();
                    foreach (string guid in guids.Take(limit))
                    {
                        string path = AssetDatabase.GUIDToAssetPath(guid);
                        arr.Add(new JObject
                        {
                            ["path"] = path,
                            ["name"] = System.IO.Path.GetFileName(path),
                            ["guid"] = guid,
                        });
                    }

                    return new JObject { ["total"] = guids.Length, ["returned"] = arr.Count, ["assets"] = arr };
                }

                default:
                    throw new ArgumentException($"manage_asset 不认识的 action=\"{action}\"");
            }
        }

        // ─────────────────────────── read_console ───────────────────────────

        private static JToken ReadConsole(JObject p)
        {
            string action = Str(p, "action", "read").Trim().ToLowerInvariant();

            if (action == "clear")
            {
                CodelyBridgeConsole.Clear();
                return new JObject { ["cleared"] = true };
            }

            int count = Math.Max(1, Math.Min(2000, Int(p, "count", 30)));
            string[] types = StrArray(p, "types");
            string filter = Str(p, "filter");

            JArray logs = CodelyBridgeConsole.Snapshot(count, types, filter);

            return new JObject
            {
                ["count"] = logs.Count,
                ["bufferTotal"] = CodelyBridgeConsole.Total,
                ["logs"] = logs,
            };
        }

        // ─────────────────────────── manage_scene ───────────────────────────

        private static JToken ManageScene(JObject p)
        {
            string action = Str(p, "action", "get_hierarchy").Trim().ToLowerInvariant();

            switch (action)
            {
                case "get_state":
                {
                    Scene scene = SceneManager.GetActiveScene();
                    return new JObject
                    {
                        ["name"] = scene.name,
                        ["path"] = scene.path,
                        ["isDirty"] = scene.isDirty,
                        ["isLoaded"] = scene.isLoaded,
                        ["rootCount"] = scene.IsValid() ? scene.rootCount : 0,
                        ["buildIndex"] = scene.buildIndex,
                    };
                }

                case "get_hierarchy":
                {
                    Scene scene = SceneManager.GetActiveScene();
                    if (!scene.IsValid())
                        throw new InvalidOperationException("当前没有有效场景");

                    int depth = Math.Max(1, Math.Min(64, Int(p, "depth", 32)));
                    int maxNodes = Math.Max(1, Math.Min(20000, Int(p, "maxNodes", 4000)));

                    int budget = maxNodes;
                    var roots = new JArray();
                    foreach (GameObject root in scene.GetRootGameObjects())
                    {
                        if (budget <= 0) break;
                        roots.Add(DescribeNode(root, root.name, 0, depth, ref budget));
                    }

                    return new JObject
                    {
                        ["scene"] = scene.name,
                        ["path"] = scene.path,
                        ["isDirty"] = scene.isDirty,
                        ["rootCount"] = roots.Count,
                        ["truncated"] = budget <= 0,
                        ["objects"] = roots,
                    };
                }

                case "open":
                {
                    string path = Str(p, "path");
                    if (string.IsNullOrEmpty(path)) throw new ArgumentException("open 需要 path");

                    if (!System.IO.File.Exists(path))
                        throw new System.IO.FileNotFoundException("场景文件不存在: " + path);

                    // 不用 SaveCurrentModifiedScenesIfUserWantsTo：那会在主线程弹模态窗，
                    // 既打断用户，也会把这条连接和后续所有命令一起卡住。改成显式报错。
                    var dirty = new List<string>();
                    for (int i = 0; i < SceneManager.sceneCount; i++)
                    {
                        Scene s = SceneManager.GetSceneAt(i);
                        if (s.isDirty) dirty.Add(s.name);
                    }

                    if (dirty.Count > 0)
                    {
                        if (!Bool(p, "save", false))
                        {
                            return new JObject
                            {
                                ["opened"] = false,
                                ["reason"] = "当前有未保存改动的场景：" + string.Join("、", dirty) +
                                             "。先发 action=save，或传 save:true 让它保存后再打开。",
                                ["dirtyScenes"] = new JArray(dirty),
                            };
                        }

                        EditorSceneManager.SaveOpenScenes();
                    }

                    Scene opened = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
                    return new JObject { ["opened"] = true, ["name"] = opened.name, ["path"] = opened.path };
                }

                case "save":
                {
                    Scene scene = SceneManager.GetActiveScene();
                    bool ok = EditorSceneManager.SaveScene(scene);
                    return new JObject { ["saved"] = ok, ["name"] = scene.name, ["path"] = scene.path };
                }

                case "list":
                {
                    string[] guids = AssetDatabase.FindAssets("t:Scene");
                    var arr = new JArray();
                    for (int i = 0; i < guids.Length; i++)
                    {
                        string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                        if (!path.StartsWith("Assets/", StringComparison.Ordinal)) continue;
                        arr.Add(new JObject
                        {
                            ["path"] = path,
                            ["name"] = System.IO.Path.GetFileNameWithoutExtension(path),
                            ["buildIndex"] = SceneUtility.GetBuildIndexByScenePath(path),
                        });
                    }

                    var ordered = new JArray(arr.OrderBy(t => (int)t["buildIndex"] < 0 ? int.MaxValue : (int)t["buildIndex"]));
                    return new JObject { ["total"] = ordered.Count, ["scenes"] = ordered };
                }

                default:
                    throw new ArgumentException($"manage_scene 不认识的 action=\"{action}\"");
            }
        }

        private static JObject DescribeNode(GameObject go, string path, int level, int maxDepth, ref int budget)
        {
            budget--;

            var components = new JArray();
            foreach (Component c in go.GetComponents<Component>())
                components.Add(c == null ? "(Missing Script)" : c.GetType().Name);

            var node = new JObject
            {
                ["name"] = go.name,
                ["path"] = path,
                ["activeSelf"] = go.activeSelf,
                ["activeInHierarchy"] = go.activeInHierarchy,
                ["tag"] = go.tag,
                ["layer"] = go.layer,
                ["instanceId"] = go.GetInstanceID(),
                ["isPrefabInstance"] = PrefabUtility.IsPartOfPrefabInstance(go),
                ["components"] = components,
            };

            if (level < maxDepth && budget > 0)
            {
                var children = new JArray();
                Transform t = go.transform;
                for (int i = 0; i < t.childCount; i++)
                {
                    if (budget <= 0) break;
                    Transform child = t.GetChild(i);
                    children.Add(DescribeNode(child.gameObject, path + "/" + child.name, level + 1, maxDepth, ref budget));
                }
                if (children.Count > 0) node["children"] = children;
            }

            return node;
        }

        // ─────────────────────────── manage_gameobject ───────────────────────────

        private static JToken ManageGameObject(JObject p)
        {
            string action = Str(p, "action", "find").Trim().ToLowerInvariant();

            switch (action)
            {
                case "find":
                {
                    string name = Str(p, "name");
                    string contains = Str(p, "contains");
                    int limit = Math.Max(1, Math.Min(500, Int(p, "limit", 30)));

                    var results = new JArray();
                    int total = 0;

                    foreach (GameObject go in SceneObjects())
                    {
                        if (!string.IsNullOrEmpty(name) &&
                            !string.Equals(go.name, name, StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (!string.IsNullOrEmpty(contains) &&
                            go.name.IndexOf(contains, StringComparison.OrdinalIgnoreCase) < 0)
                            continue;

                        total++;
                        if (results.Count >= limit) continue;

                        results.Add(new JObject
                        {
                            ["name"] = go.name,
                            ["path"] = GetPath(go),
                            ["instanceId"] = go.GetInstanceID(),
                            ["activeInHierarchy"] = go.activeInHierarchy,
                        });
                    }

                    return new JObject { ["total"] = total, ["returned"] = results.Count, ["objects"] = results };
                }

                case "get":
                {
                    GameObject go = Resolve(p);
                    if (go == null) throw new ArgumentException("找不到对象：检查 id / path / name");

                    var t = go.transform;
                    return new JObject
                    {
                        ["name"] = go.name,
                        ["path"] = GetPath(go),
                        ["instanceId"] = go.GetInstanceID(),
                        ["activeSelf"] = go.activeSelf,
                        ["activeInHierarchy"] = go.activeInHierarchy,
                        ["tag"] = go.tag,
                        ["layer"] = LayerMask.LayerToName(go.layer),
                        ["isPrefabInstance"] = PrefabUtility.IsPartOfPrefabInstance(go),
                        ["prefabSource"] = PrefabUtility.GetCorrespondingObjectFromSource(go) != null
                            ? AssetDatabase.GetAssetPath(PrefabUtility.GetCorrespondingObjectFromSource(go))
                            : null,
                        ["position"] = Vec(t.position),
                        ["worldEulerAngles"] = Vec(t.eulerAngles),
                        ["localPosition"] = Vec(t.localPosition),
                        ["localEulerAngles"] = Vec(t.localEulerAngles),
                        ["localScale"] = Vec(t.localScale),
                        ["childCount"] = t.childCount,
                        ["components"] = new JArray(go.GetComponents<Component>()
                            .Select(c => (JToken)(c == null ? "(Missing Script)" : c.GetType().Name))),
                    };
                }

                case "select":
                {
                    GameObject go = Resolve(p);
                    if (go == null) throw new ArgumentException("找不到对象");

                    Selection.activeGameObject = go;
                    EditorGUIUtility.PingObject(go);
                    SceneView.RepaintAll();
                    return new JObject { ["selected"] = go.name, ["instanceId"] = go.GetInstanceID() };
                }

                case "set_transform":
                {
                    GameObject go = Resolve(p);
                    if (go == null) throw new ArgumentException("找不到对象");

                    Transform t = go.transform;
                    Undo.RecordObject(t, "Codely 桥：改变换");

                    bool changed = false;

                    if (TryVector(p["position"], out Vector3 position)) { t.position = position; changed = true; }
                    if (TryVector(p["eulerAngles"], out Vector3 euler)) { t.eulerAngles = euler; changed = true; }
                    if (TryVector(p["localPosition"], out Vector3 localPosition)) { t.localPosition = localPosition; changed = true; }
                    if (TryVector(p["localEulerAngles"], out Vector3 localEuler)) { t.localEulerAngles = localEuler; changed = true; }
                    if (TryVector(p["localScale"], out Vector3 scale)) { t.localScale = scale; changed = true; }

                    if (!changed) throw new ArgumentException("set_transform 至少要给 position / eulerAngles / localPosition / localEulerAngles / localScale 之一");

                    EditorUtility.SetDirty(t);
                    if (go.scene.IsValid()) EditorSceneManager.MarkSceneDirty(go.scene);

                    return new JObject
                    {
                        ["name"] = go.name,
                        ["position"] = Vec(t.position),
                        ["localPosition"] = Vec(t.localPosition),
                        ["localScale"] = Vec(t.localScale),
                    };
                }

                case "set_active":
                {
                    GameObject go = Resolve(p);
                    if (go == null) throw new ArgumentException("找不到对象");

                    bool active = Bool(p, "active", true);
                    Undo.RecordObject(go, "Codely 桥：改激活");
                    go.SetActive(active);
                    if (go.scene.IsValid()) EditorSceneManager.MarkSceneDirty(go.scene);

                    return new JObject { ["name"] = go.name, ["activeSelf"] = go.activeSelf };
                }

                case "rename":
                {
                    GameObject go = Resolve(p);
                    if (go == null) throw new ArgumentException("找不到对象");

                    string newName = Str(p, "newName");
                    if (string.IsNullOrEmpty(newName)) throw new ArgumentException("rename 需要 newName");

                    Undo.RecordObject(go, "Codely 桥：改名");
                    go.name = newName;
                    if (go.scene.IsValid()) EditorSceneManager.MarkSceneDirty(go.scene);

                    return new JObject { ["name"] = go.name, ["path"] = GetPath(go) };
                }

                case "create":
                {
                    string name = Str(p, "name", "GameObject");
                    string primitive = Str(p, "primitive");

                    GameObject go = string.IsNullOrEmpty(primitive)
                        ? new GameObject(name)
                        : GameObject.CreatePrimitive(ParsePrimitive(primitive));

                    go.name = name;
                    Undo.RegisterCreatedObjectUndo(go, "Codely 桥：新建对象");

                    if (TryVector(p["position"], out Vector3 pos)) go.transform.position = pos;

                    Scene scene = SceneManager.GetActiveScene();
                    if (scene.IsValid()) SceneManager.MoveGameObjectToScene(go, scene);

                    return new JObject { ["name"] = go.name, ["instanceId"] = go.GetInstanceID(), ["path"] = GetPath(go) };
                }

                case "delete":
                {
                    GameObject go = Resolve(p);
                    if (go == null) throw new ArgumentException("找不到对象");

                    string path = GetPath(go);
                    Undo.DestroyObjectImmediate(go);
                    return new JObject { ["deleted"] = path };
                }

                case "add_component":
                {
                    GameObject go = Resolve(p);
                    if (go == null) throw new ArgumentException("找不到对象");

                    string typeName = Str(p, "component");
                    if (string.IsNullOrEmpty(typeName)) throw new ArgumentException("add_component 需要 component");

                    Type type = FindType(typeName);
                    if (type == null) throw new ArgumentException("找不到类型：" + typeName);

                    Component added = Undo.AddComponent(go, type);
                    if (go.scene.IsValid()) EditorSceneManager.MarkSceneDirty(go.scene);

                    return new JObject { ["name"] = go.name, ["component"] = added != null ? added.GetType().Name : null };
                }

                default:
                    throw new ArgumentException($"manage_gameobject 不认识的 action=\"{action}\"");
            }
        }

        // ─────────────────────────── execute_csharp_script ───────────────────────────

        private static JToken ExecuteScript(JObject p, string type)
        {
            string script = Str(p, "script");
            if (string.IsNullOrEmpty(script)) throw new ArgumentException("需要 script（C# 方法体）");

            CodelyBridgeEval.Outcome outcome = CodelyBridgeEval.Run(script, type);

            var diags = new JArray();
            foreach (Unity.Pipeline.Models.DiagnosticInfo d in outcome.Diagnostics)
            {
                diags.Add(new JObject
                {
                    ["severity"] = d.Severity,
                    ["message"] = d.Message,
                    ["line"] = CodelyBridgeEval.DisplayLine(d),
                    ["column"] = d.Column + 1,
                    ["file"] = d.File,
                });
            }

            if (!outcome.Success)
            {
                // 抛异常让信封变成 success=false；客户端在失败时会打印 errorDetails
                var message = new System.Text.StringBuilder();
                message.Append(outcome.Error).Append('\n').Append(outcome.ErrorDetails);

                foreach (string log in outcome.Logs.Take(20))
                    message.Append("\nlog: ").Append(log);

                throw new InvalidOperationException(message.ToString());
            }

            return new JObject
            {
                ["result"] = outcome.Result,
                ["logs"] = new JArray(outcome.Logs.Select(x => (JToken)x)),
                ["diagnostics"] = diags,
                ["compileMs"] = outcome.CompileMs,
                ["executeMs"] = outcome.ExecuteMs,
            };
        }

        // ─────────────────────────── 解析与工具 ───────────────────────────

        private static IEnumerable<GameObject> SceneObjects()
        {
            return Object.FindObjectsByType<GameObject>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                .Where(go => go != null && go.scene.IsValid());
        }

        private static GameObject Resolve(JObject p)
        {
            int id = Int(p, "instanceId", 0);
            if (id != 0)
            {
                foreach (GameObject go in SceneObjects())
                    if (go.GetInstanceID() == id) return go;
            }

            string path = Str(p, "path");
            if (!string.IsNullOrEmpty(path))
            {
                GameObject byPath = GameObject.Find(path);
                if (byPath != null) return byPath;

                foreach (GameObject go in SceneObjects())
                    if (string.Equals(GetPath(go), path, StringComparison.OrdinalIgnoreCase)) return go;
            }

            string name = Str(p, "name");
            if (!string.IsNullOrEmpty(name))
            {
                foreach (GameObject go in SceneObjects())
                    if (string.Equals(go.name, name, StringComparison.OrdinalIgnoreCase)) return go;
            }

            return null;
        }

        private static string GetPath(GameObject go)
        {
            var stack = new List<string>();
            Transform t = go.transform;
            while (t != null)
            {
                stack.Add(t.name);
                t = t.parent;
            }
            stack.Reverse();
            return string.Join("/", stack);
        }

        private static Type FindType(string name)
        {
            foreach (System.Reflection.Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    Type direct = asm.GetType(name);
                    if (direct != null) return direct;
                }
                catch { /* 动态程序集可能抛 */ }

                try
                {
                    foreach (Type candidate in asm.GetTypes())
                        if (candidate.Name == name) return candidate;
                }
                catch { /* ReflectionTypeLoadException 等 */ }
            }
            return null;
        }

        private static PrimitiveType ParsePrimitive(string name)
        {
            return (PrimitiveType)Enum.Parse(typeof(PrimitiveType), name, true);
        }

        private static JObject Vec(Vector3 v)
        {
            return new JObject { ["x"] = v.x, ["y"] = v.y, ["z"] = v.z };
        }

        private static bool TryVector(JToken token, out Vector3 value)
        {
            value = default;
            if (token == null || token.Type == JTokenType.Null) return false;

            if (token is JArray array && array.Count >= 3)
            {
                value = new Vector3(array[0].Value<float>(), array[1].Value<float>(), array[2].Value<float>());
                return true;
            }

            if (token.Type == JTokenType.Object)
            {
                value = new Vector3(
                    token["x"]?.Value<float>() ?? 0f,
                    token["y"]?.Value<float>() ?? 0f,
                    token["z"]?.Value<float>() ?? 0f);
                return true;
            }

            return false;
        }

        private static string Str(JObject p, string key, string fallback = null)
        {
            JToken t = p?[key];
            if (t == null || t.Type == JTokenType.Null) return fallback;
            return t.Type == JTokenType.String ? t.Value<string>() : t.ToString(Formatting.None);
        }

        private static int Int(JObject p, string key, int fallback)
        {
            JToken t = p?[key];
            if (t == null || t.Type == JTokenType.Null) return fallback;
            try { return t.Value<int>(); }
            catch { return fallback; }
        }

        private static bool Bool(JObject p, string key, bool fallback)
        {
            JToken t = p?[key];
            if (t == null || t.Type == JTokenType.Null) return fallback;
            try { return t.Value<bool>(); }
            catch { return fallback; }
        }

        private static string[] StrArray(JObject p, string key)
        {
            JToken t = p?[key];
            if (t == null || t.Type == JTokenType.Null) return null;
            if (t.Type == JTokenType.String) return new[] { t.Value<string>() };
            if (t is JArray array)
                return array.Select(x => x.ToString()).Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();
            return null;
        }
    }
}
#endif
