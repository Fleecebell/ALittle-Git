#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ALittle.LevelEditor
{
    /// <summary>编辑器能识别的四种机关。</summary>
    public enum MechanismKind
    {
        None = 0,
        AutoMoving,
        ButtonOnce,
        ButtonHold,
        ButtonMulti,
    }

    /// <summary>
    /// 把四种机关统一成「一个东西从 A 走到 B」的模型，界面上只暴露「距离 + 方向 + 速度」。
    ///
    /// 各自真实的字段：
    ///   AutoMoving   → 终点 pointB         起点 pointA（可为空，为空时用自身当前位置）
    ///   Button_once  → 终点 wall1_pos      起点 = wall0 的位置
    ///   Button_Hold  → 终点 wall1_pos      起点 = wall0 的位置
    ///   Button_Multi → 终点 targetPosition 起点 = 自身位置
    ///
    /// 重要约束（别改）：
    ///   终点**绝不能**是被移动物体的子物体。
    ///   Button_* 在 Update 里每帧读 wall1_pos.position 做 Lerp——
    ///   如果终点跟着 mover 一起动，目标位置会一直往前跑，表现是墙/门匀速飞走永不停止。
    ///   所以工具创建的终点一律放在场景根级的 "_机制终点" 容器下。
    /// </summary>
    public class MechanismInfo
    {
        public const string TargetRootName = "_机制终点";

        public MonoBehaviour comp;
        public MechanismKind kind;

        /// <summary>被移动的东西。</summary>
        public Transform mover;

        /// <summary>终点（pointB / wall1_pos / targetPosition）。可能为 null。</summary>
        public Transform target;

        /// <summary>显式起点（仅 AutoMoving 的 pointA）。null 表示用 mover 当前位置。</summary>
        public Transform pinnedOrigin;

        /// <summary>终点字段名，用于把新建的终点写回组件。</summary>
        public string targetField;

        /// <summary>速度字段名。</summary>
        public string speedField;

        /// <summary>一次性/往返 字段名，null 表示该机关没有这个开关。</summary>
        public string oneTimeField;

        public float defaultDistance = 4f;

        // ------------------------------------------------------------------
        //  识别
        // ------------------------------------------------------------------

        public static MechanismInfo From(MonoBehaviour mb)
        {
            if (mb == null) return null;

            if (mb is AutoMoving am)
            {
                return new MechanismInfo
                {
                    comp = mb,
                    kind = MechanismKind.AutoMoving,
                    mover = am.transform,
                    target = am.pointB,
                    pinnedOrigin = am.pointA,
                    targetField = "pointB",
                    speedField = "moveSpeed",
                    oneTimeField = null,
                    defaultDistance = 4f,
                };
            }

            if (mb is Button_once b1)
            {
                return new MechanismInfo
                {
                    comp = mb,
                    kind = MechanismKind.ButtonOnce,
                    mover = b1.wall0 != null ? b1.wall0.transform : null,
                    target = b1.wall1_pos,
                    targetField = "wall1_pos",
                    speedField = "speed",
                    oneTimeField = "oneTime",
                    defaultDistance = 4f,
                };
            }

            if (mb is Button_Hold bh)
            {
                return new MechanismInfo
                {
                    comp = mb,
                    kind = MechanismKind.ButtonHold,
                    mover = bh.wall0 != null ? bh.wall0.transform : null,
                    target = bh.wall1_pos,
                    targetField = "wall1_pos",
                    speedField = "speed",
                    oneTimeField = null,
                    defaultDistance = 4f,
                };
            }

            if (mb is Button_Multi bm)
            {
                return new MechanismInfo
                {
                    comp = mb,
                    kind = MechanismKind.ButtonMulti,
                    mover = bm.transform,
                    target = bm.targetPosition,
                    targetField = "targetPosition",
                    speedField = "speed",
                    oneTimeField = "oneTimeMove",
                    defaultDistance = 4f,
                };
            }

            return null;
        }

        /// <summary>在整棵层级里找第一个可识别机关；找不到返回 null。</summary>
        public static MechanismInfo Find(GameObject root)
        {
            if (root == null) return null;
            foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                var info = From(mb);
                if (info != null) return info;
            }
            return null;
        }

        public bool IsValid => comp != null && mover != null;

        public string KindLabel
        {
            get
            {
                switch (kind)
                {
                    case MechanismKind.AutoMoving: return "自动移动平台";
                    case MechanismKind.ButtonOnce: return "按钮（一次性）";
                    case MechanismKind.ButtonHold: return "按钮（踩住生效）";
                    case MechanismKind.ButtonMulti: return "多踏板联动";
                    default: return "—";
                }
            }
        }

        // ------------------------------------------------------------------
        //  几何
        // ------------------------------------------------------------------

        public Vector3 OriginPos
        {
            get
            {
                if (pinnedOrigin != null) return pinnedOrigin.position;
                return mover != null ? mover.position : Vector3.zero;
            }
        }

        public bool HasTarget => target != null;

        public Vector3 Offset => target != null ? target.position - OriginPos : Vector3.zero;

        public float Distance => Offset.magnitude;

        /// <summary>把距离写回去（保持当前方向）。</summary>
        public void SetDistance(float d, bool undo = true)
        {
            Vector3 dir = Offset;
            if (dir.sqrMagnitude < 1e-6f) dir = Vector3.right;
            SetOffset(dir.normalized * Mathf.Max(0f, d), undo);
        }

        public void SetOffset(Vector3 off, bool undo = true)
        {
            if (mover == null) return;
            if (target == null && !CreateTarget(off)) return;

            if (undo) Undo.RecordObject(target, "调整机关移动距离");
            target.position = OriginPos + off;
            EditorUtility.SetDirty(target);
            PrefabUtility.RecordPrefabInstancePropertyModifications(target);
            SceneView.RepaintAll();
        }

        /// <summary>建一个终点物体并写回组件字段。返回是否成功。</summary>
        public bool CreateTarget(Vector3? initialOffset = null)
        {
            if (comp == null || mover == null) return false;

            Vector3 off = initialOffset ?? new Vector3(defaultDistance, 0f, 0f);

            // 已经存在同名终点就复用，避免反复点按钮堆垃圾
            string want = "TP_" + mover.name;
            Transform root = EnsureTargetRoot();
            Transform existing = root != null ? root.Find(want) : null;

            Transform t = existing;
            if (t == null)
            {
                var go = new GameObject(want);
                Undo.RegisterCreatedObjectUndo(go, "创建机关终点");
                if (root != null) go.transform.SetParent(root, false);
                t = go.transform;
            }

            t.position = OriginPos + off;

            var so = new SerializedObject(comp);
            var p = so.FindProperty(targetField);
            if (p == null)
            {
                Debug.LogWarning($"[关卡编辑器] {comp.GetType().Name} 上找不到字段 {targetField}");
                return false;
            }
            p.objectReferenceValue = t;
            so.ApplyModifiedProperties();
            PrefabUtility.RecordPrefabInstancePropertyModifications(comp);

            target = t;
            EditorUtility.SetDirty(comp);
            return true;
        }

        public static Transform EnsureTargetRoot()
        {
            var scene = SceneManager.GetActiveScene();
            if (!scene.IsValid()) return null;

            foreach (var r in scene.GetRootGameObjects())
            {
                if (r != null && r.name == TargetRootName) return r.transform;
            }

            var go = new GameObject(TargetRootName);
            Undo.RegisterCreatedObjectUndo(go, "创建终点容器");
            go.transform.position = Vector3.zero;
            return go.transform;
        }

        // ------------------------------------------------------------------
        //  参数读写
        // ------------------------------------------------------------------

        public float Speed
        {
            get
            {
                var so = new SerializedObject(comp);
                var p = so.FindProperty(speedField);
                return p != null ? p.floatValue : 0f;
            }
            set
            {
                var so = new SerializedObject(comp);
                var p = so.FindProperty(speedField);
                if (p == null) return;
                p.floatValue = Mathf.Max(0.01f, value);
                so.ApplyModifiedProperties();
                PrefabUtility.RecordPrefabInstancePropertyModifications(comp);
            }
        }

        /// <summary>null 表示该机关没有一次性开关。</summary>
        public bool? OneTime
        {
            get
            {
                if (string.IsNullOrEmpty(oneTimeField)) return null;
                var so = new SerializedObject(comp);
                var p = so.FindProperty(oneTimeField);
                return p != null ? (bool?)p.boolValue : null;
            }
            set
            {
                if (string.IsNullOrEmpty(oneTimeField) || value == null) return;
                var so = new SerializedObject(comp);
                var p = so.FindProperty(oneTimeField);
                if (p == null) return;
                p.boolValue = value.Value;
                so.ApplyModifiedProperties();
                PrefabUtility.RecordPrefabInstancePropertyModifications(comp);
            }
        }

        /// <summary>「必须踩住才保持」的反面说明，给界面提示用。</summary>
        public string OneTimeHint
        {
            get
            {
                switch (kind)
                {
                    case MechanismKind.ButtonOnce:
                        return "勾选：踩一次就永久移开（按 R / 死亡才复原）。\n不勾选：踩住时移开，松开自动退回。";
                    case MechanismKind.ButtonMulti:
                        return "勾选：触发后移过去不再回来。\n不勾选：踩住才移开，松开退回。";
                    default:
                        return null;
                }
            }
        }

        // ------------------------------------------------------------------
        //  Scene 视图里的可视化
        // ------------------------------------------------------------------

        public void DrawSceneHandles()
        {
            if (!IsValid) return;

            Vector3 a = OriginPos;
            bool hasT = target != null;
            Vector3 b = hasT ? target.position : a;

            Handles.color = hasT
                ? new Color(0.35f, 0.95f, 0.65f, 0.95f)
                : new Color(1f, 0.55f, 0.25f, 0.95f);

            // 起点标记
            Handles.SphereHandleCap(0, a, Quaternion.identity,
                HandleUtility.GetHandleSize(a) * 0.07f, EventType.Repaint);

            if (!hasT)
            {
                Handles.Label(a + Vector3.up * (HandleUtility.GetHandleSize(a) * 0.2f),
                    "没有终点 ▸ 用面板上的「建终点」");
                return;
            }

            Handles.DrawDottedLine(a, b, 3.5f);

            // 终点手柄（可拖）
            float size = HandleUtility.GetHandleSize(b) * 0.12f;
            EditorGUI.BeginChangeCheck();
            Vector3 nb = Handles.FreeMoveHandle(b, size, Vector3.zero, Handles.CubeHandleCap);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(comp, "拖动机关终点");
                SetOffset(nb - a);
            }

            // 距离标注
            Handles.Label(Vector3.Lerp(a, b, 0.5f) + Vector3.up * (HandleUtility.GetHandleSize(a) * 0.15f),
                $"{Distance:0.##} 格");
        }
    }
}
#endif
