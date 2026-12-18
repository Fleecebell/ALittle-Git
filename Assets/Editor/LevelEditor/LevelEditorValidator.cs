#if UNITY_EDITOR
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ALittle.LevelEditor
{
    public enum IssueLevel
    {
        Info = 0,
        Warn = 1,
        Error = 2,
    }

    public class LevelIssue
    {
        public IssueLevel level;
        public string message;
        public Object context;

        public LevelIssue(IssueLevel lv, string msg, Object ctx = null)
        {
            level = lv;
            message = msg;
            context = ctx;
        }
    }

    /// <summary>
    /// 关卡体检：把"放下就能跑"需要满足的条件全部查一遍。
    /// 只读，不改任何东西。
    /// </summary>
    public static class LevelEditorValidator
    {
        public static List<LevelIssue> Validate(GameObject[] roots, string scenePath)
        {
            var issues = new List<LevelIssue>();
            if (roots == null) return issues;

            bool hasLevelLoader = false;
            bool hasSetCanvas = false;
            bool hasPlayer = false;
            bool hasNextLevel = false;
            bool hasGrid = false;

            var autoMoving = new List<AutoMoving>();
            var buttons = new List<MonoBehaviour>();
            var multi = new List<Button_Multi>();

            foreach (var root in roots)
            {
                if (root == null) continue;

                if (root.name == "SetCanvas") hasSetCanvas = true;
                if (root.name == "Grid" || root.GetComponentInChildren<Grid>(true) != null) hasGrid = true;

                foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (mb == null) continue;

                    if (mb is LevelLoader) hasLevelLoader = true;
                    if (mb is NextLevel) hasNextLevel = true;
                    if (mb is AutoMoving am) autoMoving.Add(am);
                    if (mb is Button_once || mb is Button_Hold || mb is Button_Multi) buttons.Add(mb);
                    if (mb is Button_Multi bm) multi.Add(bm);
                }

                foreach (var t in root.GetComponentsInChildren<Transform>(true))
                {
                    if (t.CompareTag("Player")) hasPlayer = true;
                }
            }

            // ---------------- 必备件 ----------------
            if (!hasLevelLoader)
                issues.Add(new LevelIssue(IssueLevel.Error,
                    "缺 LevelLoader：没有圆圈转场，而且 isTransitioning 静态标志不会复位，" +
                    "会让后面某个场景一进去就莫名播过场。"));

            if (!hasSetCanvas)
                issues.Add(new LevelIssue(IssueLevel.Error,
                    "缺 SetCanvas：该关没有设置面板 / 计时器 / 返回菜单。"));

            if (!hasPlayer)
                issues.Add(new LevelIssue(IssueLevel.Error,
                    "场景里找不到 tag = Player 的物体：玩家没放进来。"));

            if (!hasNextLevel)
                issues.Add(new LevelIssue(IssueLevel.Warn,
                    "没有 NextLevel（终点门）：玩到边缘也过不了关。"));

            if (!hasGrid)
                issues.Add(new LevelIssue(IssueLevel.Info,
                    "没找到 Grid：如果这关全靠 prefab 拼，忽略这条；要画地形就需要 Grid + Tilemap。"));

            // ---------------- 机关 ----------------
            foreach (var am in autoMoving)
            {
                if (am.pointB == null)
                    issues.Add(new LevelIssue(IssueLevel.Error,
                        $"移动平台「{am.name}」没有目标位置 pointB —— 运行时会直接把自己停用。", am));

                if (am.moveSpeed <= 0.01f)
                    issues.Add(new LevelIssue(IssueLevel.Warn,
                        $"移动平台「{am.name}」速度是 {am.moveSpeed}，看起来不会动。", am));
            }

            foreach (var mb in buttons)
            {
                if (mb is Button_once b1)
                {
                    if (b1.wall0 == null)
                        issues.Add(new LevelIssue(IssueLevel.Error,
                            $"按钮「{b1.name}」没有绑定被移动物体 wall0：踩了不会有任何反应。", b1));
                    if (b1.wall1_pos == null)
                        issues.Add(new LevelIssue(IssueLevel.Error,
                            $"按钮「{b1.name}」没有目标位置 wall1_pos。", b1));
                    if (b1.transform.Find("big") == null)
                        issues.Add(new LevelIssue(IssueLevel.Error,
                            $"按钮「{b1.name}」缺少 big 子物体：Start 里直接空引用报错。", b1));
                }
                else if (mb is Button_Hold bh)
                {
                    if (bh.wall0 == null)
                        issues.Add(new LevelIssue(IssueLevel.Error,
                            $"按钮「{bh.name}」没有绑定被移动物体 wall0。", bh));
                    if (bh.wall1_pos == null)
                        issues.Add(new LevelIssue(IssueLevel.Error,
                            $"按钮「{bh.name}」没有目标位置 wall1_pos。", bh));
                    if (bh.transform.Find("big") == null)
                        issues.Add(new LevelIssue(IssueLevel.Error,
                            $"按钮「{bh.name}」缺少 big 子物体。", bh));
                }
            }

            foreach (var bm in multi)
            {
                if (bm.targetPosition == null)
                    issues.Add(new LevelIssue(IssueLevel.Error,
                        $"多踏板平台「{bm.name}」没有目标位置 targetPosition。", bm));

                if (bm.pedals == null || bm.pedals.Length == 0)
                    issues.Add(new LevelIssue(IssueLevel.Error,
                        $"多踏板平台「{bm.name}」没有配任何踏板。", bm));
                else
                {
                    for (int i = 0; i < bm.pedals.Length; i++)
                    {
                        if (bm.pedals[i] == null || bm.pedals[i].pedal == null)
                            issues.Add(new LevelIssue(IssueLevel.Error,
                                $"多踏板平台「{bm.name}」第 {i + 1} 个踏板是空的。", bm));
                    }
                }
            }

            // ---------------- 流程 ----------------
            if (!string.IsNullOrEmpty(scenePath))
            {
                int idx = LevelEditorSceneUtil.BuildIndexOf(scenePath);
                if (idx < 0)
                    issues.Add(new LevelIssue(IssueLevel.Warn,
                        "这个场景还没加进 Build Settings：打包后不会出现，NextLevel 也跳不过来。"));
                else if (!EditorBuildSettings.scenes[idx].enabled)
                    issues.Add(new LevelIssue(IssueLevel.Warn,
                        $"这个场景在 Build Settings 里是**禁用**状态（第 {idx} 项）。"));
                else
                {
                    string next = LevelEditorSceneUtil.NextSceneAfter(scenePath);
                    if (string.IsNullOrEmpty(next))
                        issues.Add(new LevelIssue(IssueLevel.Info,
                            "这是 Build Settings 里最后一个启用关卡：通关后只会打日志，没有下一关。"));
                    else
                        issues.Add(new LevelIssue(IssueLevel.Info,
                            $"通关后会跳到 → {next}"));

                    // 众所周知的坑：同名副本被同时启用
                    string fileName = System.IO.Path.GetFileNameWithoutExtension(scenePath);
                    var dupes = new List<string>();
                    foreach (var s in EditorBuildSettings.scenes)
                    {
                        if (!s.enabled) continue;
                        if (s.path == scenePath) continue;
                        string other = System.IO.Path.GetFileNameWithoutExtension(s.path);
                        if (other == fileName || other.StartsWith(fileName + " ") || fileName.StartsWith(other + " "))
                            dupes.Add(s.path);
                    }
                    if (dupes.Count > 0)
                        issues.Add(new LevelIssue(IssueLevel.Warn,
                            "Build Settings 里有疑似同一关的副本也被启用：" + string.Join("、", dupes) +
                            "。如果它们是旧副本，建议在这里禁用。"));
                }
            }

            return issues;
        }

        /// <summary>
        /// 只查「必备骨架件缺哪些」，返回 key 列表（LevelLoader / SetCanvas / Player / NextLevel）。
        /// 给「一键补齐必备件」用：Validate 出的是文案，这个出的是可以被自动补上的东西。
        /// </summary>
        public static List<string> MissingEssentials(GameObject[] roots)
        {
            var missing = new List<string>();
            if (roots == null) return missing;

            bool hasLevelLoader = false;
            bool hasSetCanvas = false;
            bool hasPlayer = false;
            bool hasNextLevel = false;

            foreach (var root in roots)
            {
                if (root == null) continue;
                if (root.name == "SetCanvas") hasSetCanvas = true;

                foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (mb == null) continue;
                    if (mb is LevelLoader) hasLevelLoader = true;
                    if (mb is NextLevel) hasNextLevel = true;
                }

                foreach (var t in root.GetComponentsInChildren<Transform>(true))
                    if (t.CompareTag("Player")) hasPlayer = true;
            }

            if (!hasLevelLoader) missing.Add("LevelLoader");
            if (!hasSetCanvas) missing.Add("SetCanvas");
            if (!hasPlayer) missing.Add("Player");
            if (!hasNextLevel) missing.Add("NextLevel");
            return missing;
        }

        public static string Summarize(List<LevelIssue> issues)
        {
            int err = 0, warn = 0, info = 0;
            foreach (var i in issues)
            {
                if (i.level == IssueLevel.Error) err++;
                else if (i.level == IssueLevel.Warn) warn++;
                else info++;
            }
            return $"{err} 个错误 · {warn} 个警告 · {info} 条提示";
        }
    }
}
#endif
