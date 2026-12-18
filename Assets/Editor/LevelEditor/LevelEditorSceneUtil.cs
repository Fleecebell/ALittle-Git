#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Tilemaps;

namespace ALittle.LevelEditor
{
    /// <summary>
    /// 关卡场景的增删改查 + Build Settings 管理。
    ///
    /// 这里**真的会写** EditorBuildSettings.asset —— 因为工程约定就是
    /// 「关卡顺序 = Build Settings 顺序」，NextLevel 靠 buildIndex+1 串联。
    /// 每次改动都会打日志，方便事后从 Console 追溯。
    /// </summary>
    public static class LevelEditorSceneUtil
    {
        public const string LevelRoot = "Assets/Scenes";

        // ------------------------------------------------------------------
        //  场景清单
        // ------------------------------------------------------------------

        /// <summary>工程里所有关卡场景（Assets/Scenes 下全部 .unity，含子目录）。带缓存，资产变动时失效。</summary>
        public static List<string> AllScenes()
        {
            if (_sceneCache != null) return _sceneCache;

            var result = new List<string>();
            if (AssetDatabase.IsValidFolder(LevelRoot))
            {
                var guids = AssetDatabase.FindAssets("t:Scene", new[] { LevelRoot });
                foreach (var g in guids)
                {
                    string p = AssetDatabase.GUIDToAssetPath(g);
                    if (p.EndsWith(".unity")) result.Add(p);
                }
                result.Sort(System.StringComparer.OrdinalIgnoreCase);
            }

            _sceneCache = result;
            return result;
        }
        private static List<string> _sceneCache;

        /// <summary>资产变动（新建/删除/移动场景）后清缓存，下次 AllScenes() 重新扫。</summary>
        public static void InvalidateSceneCache() => _sceneCache = null;

        public static string CurrentScenePath()
        {
            var s = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            return s.IsValid() ? s.path : null;
        }

        // ------------------------------------------------------------------
        //  Build Settings
        // ------------------------------------------------------------------

        public static EditorBuildSettingsScene[] GetBuildScenes()
        {
            return EditorBuildSettings.scenes;
        }

        public static int IndexInBuild(string path)
        {
            var arr = EditorBuildSettings.scenes;
            for (int i = 0; i < arr.Length; i++)
                if (arr[i].path == path) return i;
            return -1;
        }

        /// <summary>buildIndex；不在 Build Settings 里返回 -1。</summary>
        public static int BuildIndexOf(string path) => IndexInBuild(path);

        public static void SetBuildScenes(EditorBuildSettingsScene[] scenes)
        {
            EditorBuildSettings.scenes = scenes;
        }

        public static void AddToBuild(string path, bool enabled = true)
        {
            if (string.IsNullOrEmpty(path)) return;
            if (IndexInBuild(path) >= 0) return;

            var list = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            list.Add(new EditorBuildSettingsScene(path, enabled));
            EditorBuildSettings.scenes = list.ToArray();

            Debug.Log($"[关卡编辑器] 已加入 Build Settings：{path}（index {list.Count - 1}，{(enabled ? "启用" : "禁用")}）");
        }

        public static void RemoveFromBuild(string path)
        {
            var list = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            int removed = list.RemoveAll(s => s.path == path);
            if (removed == 0) return;
            EditorBuildSettings.scenes = list.ToArray();
            Debug.Log($"[关卡编辑器] 已从 Build Settings 移除：{path}（后续关卡 index 会整体前移）");
        }

        public static void SetEnabled(string path, bool enabled)
        {
            var arr = EditorBuildSettings.scenes;
            int i = IndexInBuild(path);
            if (i < 0) return;
            arr[i].enabled = enabled;
            EditorBuildSettings.scenes = arr;
        }

        public static void Move(string path, int delta)
        {
            var list = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            int i = list.FindIndex(s => s.path == path);
            int j = i + delta;
            if (i < 0 || j < 0 || j >= list.Count) return;

            var tmp = list[i];
            list[i] = list[j];
            list[j] = tmp;
            EditorBuildSettings.scenes = list.ToArray();
            Debug.Log($"[关卡编辑器] 场景顺序调整：{path} {i} → {j}");
        }

        /// <summary>本关通关后会自动跳到哪个场景（NextLevel 用 buildIndex+1）。</summary>
        public static string NextSceneAfter(string path)
        {
            var arr = EditorBuildSettings.scenes;
            int i = IndexInBuild(path);
            if (i < 0) return null;

            // 运行时 buildIndex 只算 enabled 的；这里按同样规则找"下一个启用项"
            int enabledIndex = -1;
            for (int k = 0; k <= i; k++)
                if (arr[k].enabled) enabledIndex++;

            int seen = -1;
            for (int k = 0; k < arr.Length; k++)
            {
                if (!arr[k].enabled) continue;
                seen++;
                if (seen == enabledIndex + 1) return arr[k].path;
            }
            return null;
        }

        // ------------------------------------------------------------------
        //  新建 / 复制关卡
        // ------------------------------------------------------------------

        /// <summary>
        /// 以某个现有关卡为模板新建一关。
        /// templatePath 为空 → 建一个只有相机和灯的空场景。
        /// </summary>
        public static bool CreateLevel(string templatePath, string newAssetPath, bool addToBuild)
        {
            if (string.IsNullOrEmpty(newAssetPath)) return false;
            if (File.Exists(newAssetPath))
            {
                EditorUtility.DisplayDialog("新建关卡", "目标文件已存在：\n" + newAssetPath, "知道了");
                return false;
            }

            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return false;

            string dir = Path.GetDirectoryName(newAssetPath);
            if (!string.IsNullOrEmpty(dir) && !AssetDatabase.IsValidFolder(dir))
                Directory.CreateDirectory(dir);

            if (!string.IsNullOrEmpty(templatePath) && File.Exists(templatePath))
            {
                if (!AssetDatabase.CopyAsset(templatePath, newAssetPath))
                {
                    Debug.LogError($"[关卡编辑器] 复制场景失败：{templatePath} → {newAssetPath}");
                    return false;
                }
                AssetDatabase.Refresh();
                InvalidateSceneCache();
                Debug.Log($"[关卡编辑器] 已从模板复制：{templatePath} → {newAssetPath}");
            }
            else
            {
                var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
                if (!EditorSceneManager.SaveScene(scene, newAssetPath))
                {
                    Debug.LogError($"[关卡编辑器] 新建场景保存失败：{newAssetPath}");
                    return false;
                }
                AssetDatabase.Refresh();
                Debug.Log($"[关卡编辑器] 已新建空白场景：{newAssetPath}");
            }

            EditorSceneManager.OpenScene(newAssetPath, OpenSceneMode.Single);

            if (addToBuild) AddToBuild(newAssetPath, true);
            return true;
        }

        /// <summary>
        /// 一键建一个「能直接开画」的空白关卡：
        /// 相机 + 灯 + LevelLoader + SetCanvas + Player + NextLevel + Grid/Tilemap，
        /// 保存、打开、按需要加入 Build Settings，并把新建的地形 Tilemap 交给调用方。
        /// </summary>
        public static bool CreateSkeletonLevel(string newAssetPath, bool addToBuild, out Tilemap terrain)
        {
            terrain = null;
            if (string.IsNullOrEmpty(newAssetPath)) return false;
            if (File.Exists(newAssetPath))
            {
                EditorUtility.DisplayDialog("新建关卡", "目标文件已存在：\n" + newAssetPath, "知道了");
                return false;
            }
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return false;

            string dir = Path.GetDirectoryName(newAssetPath);
            if (!string.IsNullOrEmpty(dir) && !AssetDatabase.IsValidFolder(dir))
                Directory.CreateDirectory(dir);

            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

            // 必备件：用工程现成 prefab，不自己造组件，保证和旧关一致
            InstantiateSkeletonPrefab(scene, "Assets/Art/screen_transition/LevelLoader/LevelLoader.prefab", "LevelLoader");
            InstantiateSkeletonPrefab(scene, "Assets/Prefabs/SetCanvas.prefab", "SetCanvas");
            InstantiateSkeletonPrefab(scene, "Assets/Prefabs/PlayerControl.prefab", "PlayerControl");
            InstantiateSkeletonPrefab(scene, "Assets/Prefabs/NextLevel.prefab", "NextLevel");

            // 地形 Grid + Tilemap
            terrain = EnsureTerrainTilemap(scene);

            if (!EditorSceneManager.SaveScene(scene, newAssetPath))
            {
                Debug.LogError($"[关卡编辑器] 骨架关卡保存失败：{newAssetPath}");
                return false;
            }
            AssetDatabase.Refresh();
            InvalidateSceneCache();
            EditorSceneManager.OpenScene(newAssetPath, OpenSceneMode.Single);

            // OpenScene 会重建场景对象，之前创建的 tilemap 引用已失效，重新取一次
            var reopened = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            terrain = null;
            foreach (var root in reopened.GetRootGameObjects())
                foreach (var tm in root.GetComponentsInChildren<Tilemap>(true))
                    if (tm.GetComponent<NextLevel>() == null && (tm.name == "Terrain" || tm.gameObject.name == "Terrain"))
                    {
                        terrain = tm;
                        break;
                    }

            if (addToBuild) AddToBuild(newAssetPath, true);
            Debug.Log($"[关卡编辑器] 已新建骨架关卡：{newAssetPath}（含 LevelLoader / SetCanvas / Player / NextLevel / 地形 Tilemap）");
            return true;
        }

        /// <summary>确保场景里有一套 Grid + 地形 Tilemap（带碰撞），返回 Tilemap。</summary>
        public static Tilemap EnsureTerrainTilemap(Scene scene)
        {
            Tilemap found = null;
            Grid grid = null;
            foreach (var root in scene.GetRootGameObjects())
            {
                var g = root.GetComponent<Grid>();
                if (g != null && grid == null) grid = g;
                foreach (var tm in root.GetComponentsInChildren<Tilemap>(true))
                {
                    // 终点门自带一个 Tilemap，不能拿它当地形
                    if (tm.GetComponent<NextLevel>() != null) continue;
                    if (tm.name == "Terrain" || tm.gameObject.name == "地形" || tm.gameObject.name == "Terrain")
                    {
                        found = tm;
                        break;
                    }
                }
                if (found != null) break;
            }
            if (found != null) return found;

            if (grid == null)
            {
                var gridGo = new GameObject("Grid", typeof(Grid));
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(gridGo, scene);
                grid = gridGo.GetComponent<Grid>();
            }

            var go = new GameObject("Terrain", typeof(Tilemap), typeof(TilemapRenderer), typeof(TilemapCollider2D));
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, scene);
            go.transform.SetParent(grid.transform, false);
            var tilemap = go.GetComponent<Tilemap>();
            var renderer = go.GetComponent<TilemapRenderer>();
            renderer.sortingOrder = 0;
            EditorSceneManager.MarkSceneDirty(scene);
            Debug.Log("[关卡编辑器] 已新建地形 Tilemap：Grid/Terrain");
            return tilemap;
        }

        /// <summary>骨架件的 prefab 路径 + 场景里该叫什么。key 与 LevelEditorValidator.MissingEssentials 一致。</summary>
        public static bool EssentialPrefab(string key, out string prefabPath, out string goName)
        {
            switch (key)
            {
                case "LevelLoader":
                    prefabPath = "Assets/Art/screen_transition/LevelLoader/LevelLoader.prefab";
                    goName = "LevelLoader";
                    return true;
                case "SetCanvas":
                    prefabPath = "Assets/Prefabs/SetCanvas.prefab";
                    goName = "SetCanvas";
                    return true;
                case "Player":
                    prefabPath = "Assets/Prefabs/PlayerControl.prefab";
                    goName = "PlayerControl";
                    return true;
                case "NextLevel":
                    prefabPath = "Assets/Prefabs/NextLevel.prefab";
                    goName = "NextLevel";
                    return true;
            }
            prefabPath = null;
            goName = null;
            return false;
        }

        /// <summary>
        /// 缺什么补什么：把 missing 里列的骨架件用工程现成 prefab 放进场景。
        /// 给「一键补齐必备件」用——策划看到体检报「缺 Player」不用回 Hierarchy 手搓。
        /// 返回实际补了几个。
        /// </summary>
        public static int EnsureEssentials(Scene scene, IList<string> missing)
        {
            if (!scene.IsValid() || missing == null || missing.Count == 0) return 0;

            int added = 0;
            foreach (var key in missing)
            {
                if (!EssentialPrefab(key, out string path, out string name)) continue;

                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (prefab == null)
                {
                    Debug.LogWarning($"[关卡编辑器] 缺的骨架件「{key}」找不到 prefab：{path}，需要手动放进来。");
                    continue;
                }

                var go = PrefabUtility.InstantiatePrefab(prefab, scene) as GameObject;
                if (go == null) continue;

                go.name = name;
                Undo.RegisterCreatedObjectUndo(go, "补齐 " + name);
                if (name == "LevelLoader" || name == "SetCanvas")
                    go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);

                added++;
                Debug.Log($"[关卡编辑器] 已补齐骨架件：{name}");
            }

            if (added > 0)
            {
                EditorSceneManager.MarkSceneDirty(scene);
                SceneView.RepaintAll();
                Debug.Log($"[关卡编辑器] 一共补齐 {added} 个骨架件。");
            }
            return added;
        }

        private static void InstantiateSkeletonPrefab(Scene scene, string prefabPath, string fallbackName)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            if (prefab == null)
            {
                Debug.LogWarning($"[关卡编辑器] 骨架 prefab 没找到：{prefabPath}（已跳过，可在体检里看到缺失项）");
                return;
            }
            var go = PrefabUtility.InstantiatePrefab(prefab, scene) as GameObject;
            if (go == null) return;
            if (go.name != fallbackName) go.name = fallbackName;
            if (fallbackName == "LevelLoader" || fallbackName == "SetCanvas")
                go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        }

        public static void OpenLevel(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
        }

        /// <summary>保存当前场景（含 prefab 实例改动）。</summary>
        public static void SaveCurrent()
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            if (!scene.IsValid() || string.IsNullOrEmpty(scene.path)) return;
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
        }

        /// <summary>只玩这一关：保存 → 进 Play。不受 buildIndex 链影响。</summary>
        public static void PlayCurrent()
        {
            // 试玩前**静默存盘**，不弹「要不要保存」：
            // 对策划来说那个弹窗只会让人犹豫，而且「刚摆完没存就进 Play」是最常见的白干一遍。
            // 只给「有路径的场景」静默存档：未命名的场景 SaveScene 会弹保存对话框，反而挡路
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            if (scene.IsValid() && scene.isDirty && !string.IsNullOrEmpty(scene.path))
            {
                EditorSceneManager.SaveScene(scene);
                Debug.Log("[关卡编辑器] 试玩前已自动保存：" + scene.name);
            }
            AssetDatabase.SaveAssets();
            EditorApplication.isPlaying = true;
        }
    }
}
#endif
