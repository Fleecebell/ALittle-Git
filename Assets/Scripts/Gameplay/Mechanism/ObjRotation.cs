using UnityEngine;
using System.Collections.Generic;

// ======================================================================
// ObjRotation —— 踏板控制的旋转机关 (模仿 Button_Multi 的多踏板 + 位移逻辑)
// --------------------------------------------------------------------------
// 用法: 挂在"需要旋转的物体"自己身上, 把踏板拖进 pedals 列表即可(旋转自己, 不用再填目标物体).
//
// 逻辑照搬 Button_Multi:
//   - pedals 列表, 每个踏板可单独设 isOneTime(一次性/踩住回弹) 和 rotateAngle(这个踏板踩下时转过的角度,
//     每个踏板可以不同)
//   - triggerOnSinglePedal: 勾选=任意踩一个就触发(或), 不勾选=全部踩下才触发(与, 角度取补全条件的那个踏板)
//   - oneTimeMove: 勾选=每踩一次从当前角度再继续多转一段该踏板的 rotateAngle(可连续累加), 松开不回弹;
//                  旋转过程中的再次踩踏无效(只停在已触发踏板角度之和的角度上);
//                  不勾选=往返(踩住转到该踏板的角度, 松开转回)
//   - 每段用 moveProgress + Mathf.SmoothStep 慢-快-慢曲线, 切方向/接下一段都不会瞬移
//   - speed 是"进度/秒", 2 ≈ 0.5 秒走完全程
//   - 按 R / 死亡时平滑转回初始角度 (DeathRespawnVFX 调 ResetAllRotations)
// 区别只是把"位置 Lerp(起始位, 目标位)"换成"绕 Z 轴角度 Lerp(0, rotateAngle)":
//   - rotateAngle 填在 pedals 列表的每个踏板上 (单位: 度, 正数逆时针, 负数顺时针; 相对初始姿态的偏移)
//   - 用欧拉角增量而不是四元数 Slerp: Slerp 只走最短弧, 填 180 以上会抄近路绕回去
//   - 旋转携带: 贴着本物体(站在上面/被旋转的墙碰到)的角色会跟着一起转(绕旋转中心同角度位移),
//     不会留在原地被转过来的墙卡进身体; 这一帧正在被推的角色 CrushCheck 会跳过夹缝判定,
//     避免物理同步滞后一帧被误判"夹死"
// ======================================================================
// ObjRotation 专用踏板项: 在通用的 PedalInfo(pedal + isOneTime) 基础上增加"踩下这个踏板转多少度"
[System.Serializable]
public class RotationPedalInfo
{
    [Tooltip("踏板对象")]
    public GameObject pedal;
    [Tooltip("是否一次性")]
    public bool isOneTime;
    [Tooltip("踩下这个踏板时旋转的角度(单位: 度, 绕 Z 轴). 正数逆时针, 负数顺时针.\n例如填 90 = 转 90°, 填 -180 = 顺时针转半圈, 填 720 = 转两圈")]
    public float rotateAngle = 90f;
}

public class ObjRotation : MonoBehaviour
{
    [Header("踏板数组")]
    [Tooltip("踩下后触发旋转的踏板列表. 每个踏板可单独勾 isOneTime(一次性, 踩一次就锁住) 和 rotateAngle(该踏板控制的旋转角度)")]
    public RotationPedalInfo[] pedals;

    [Header("旋转速度")]
    [Tooltip("进度推进速度(进度/秒). 和 Button_Multi 的 speed 含义一致: 2 ≈ 0.5 秒转完全程")]
    public float speed = 2f;

    [Header("一次性旋转")]
    [Tooltip("勾选后：每踩一次就从当前角度再继续多转一段该踏板列表里设置的 rotateAngle（再踩继续累加），松开按钮不回弹（只有按 R / 死亡才复原）。旋转过程中再次踩踏无效（此次踩踏不生效）。不勾选：往返旋转，踩住转到该踏板的角度，松开按钮即转回，按钮回弹。\n默认勾选：松开按钮不转回来。")]
    public bool oneTimeMove = true;

    [Header("单按钮触发")]
    [Tooltip("勾选后：只要踩到任意一个踏板就触发（逻辑或）。不勾选：必须踩下全部踏板才触发（逻辑与）。")]
    public bool triggerOnSinglePedal = false;

    [Header("旋转携带")]
    [Tooltip("旋转时把贴着本物体的角色(站着/被墙碰到)一起绕旋转中心带着转，防止角色留在原地被墙卡住/夹死")]
    public bool carryCharacters = true;

    [Tooltip("判定角色是否贴着本物体的额外容差(世界单位). 墙快贴到角色时就开始推它, 免得被卡进墙里")]
    public float carryTouchMargin = 0.15f;

    private Quaternion baseRotation;    // 初始旋转(相对初始姿态算偏移)
    private bool[] pedalPressed;
    // 上一帧每个踏板是否踩下(用来找本帧踩下的踏板 -> 取它自己的 rotateAngle)
    private bool[] prevPedalPressed;
    // 所有踏板是否都被踩下
    private bool allPressed;
    // 本帧是否满足触发条件（由 triggerOnSinglePedal 决定：全部踩下 或 任意一个踩下）
    private bool triggerConditionMet;
    // 上一帧是否满足触发条件（用来做"再次踩下"的上升沿判定）
    private bool prevTriggerConditionMet;
    // 返回原位中：死亡/按R复原后平滑转回初始角度，此期间忽略踏板触发
    private bool returning = false;
    // 一次性模式下当前是否有一段旋转在推进: 旋转过程中的再次踩踏会被忽略,
    // 保证角度只在停稳后才接受下一次踩踏(不会在转到一半的中间角度上再叠加);
    // 也避免空闲时 progress=0 被误推进
    private bool rotating = false;

    // 踏板上的 big 子物体缓存(按下时隐藏), 找不到就是 null
    private Transform[] bigButtons;

    // 当前旋转段: 起止角度(度, 相对初始姿态的累计角度) + 段内进度(0~1)
    //   · 往返模式: 0 ↔ 该踏板的 rotateAngle, progress 前进/后退
    //   · 一次性模式: 每踩一次把 段 [当前角度 → 当前角度 + 该踏板的 rotateAngle] 接在后面, progress 只前进
    private float segmentFrom = 0f;
    private float segmentTo = 0f;
    private float moveProgress = 0f;
    // 往返模式当前踩住的踏板对应的目标角度(踩下时记为其列表项里的 rotateAngle)
    private float roundTripTarget = 0f;

    // 上一帧实际施加的旋转角度(度), 用来算本帧的旋转增量 -> 角色携带量
    private float appliedAngle = 0f;

    // 本帧正在被旋转带着走的角色(供 CrushCheck 跳过夹缝判定), value = 帧号
    private static readonly Dictionary<GameObject, int> pushingFrames = new Dictionary<GameObject, int>();

    /// <summary>该角色本帧是否正被某个旋转机关带着走（CrushCheck 用，避免旋转推人时误判夹死）</summary>
    public static bool IsPushing(GameObject player)
    {
        return player != null && pushingFrames.TryGetValue(player, out int f) && f == Time.frameCount;
    }

    // 已绑定的踏板触发器（销毁时解绑，避免残留监听者）
    private readonly List<PedalTrigger> boundTriggers = new List<PedalTrigger>();

    // 所有活跃实例，用于死亡时统一复原所有旋转机关
    private static List<ObjRotation> activeInstances = new List<ObjRotation>();

    // 死亡/按R时统一复原所有旋转机关（由 DeathRespawnVFX.TriggerDeath 调用）
    public static void ResetAllRotations()
    {
        for (int i = activeInstances.Count - 1; i >= 0; i--)
        {
            if (activeInstances[i] != null)
                activeInstances[i].ResetButton();
        }
    }

    void Start()
    {
        if (!activeInstances.Contains(this))
            activeInstances.Add(this);

        baseRotation = transform.rotation;
        // 初始停在 0 度; 每次踩下时按触发踏板的 rotateAngle 生成新的旋转段
        segmentFrom = 0f;
        segmentTo = 0f;
        moveProgress = 0f;
        appliedAngle = 0f;
        prevTriggerConditionMet = false;
        returning = false;
        rotating = false;
        roundTripTarget = 0f;

        int count = (pedals != null) ? pedals.Length : 0;
        pedalPressed = new bool[count];
        prevPedalPressed = new bool[count];
        bigButtons = new Transform[count];

        for (int i = 0; i < count; i++)
        {
            if (pedals[i].pedal == null) continue;

            // 同一个踏板可能被多个控制器共用(多个 Button_Multi / ObjRotation):
            // 已经有 PedalTrigger 就复用它并追加一个监听者，不能 Destroy 掉别人注册的那份，
            // 否则后执行的 Start 会把先注册的踢掉。
            var trigger = pedals[i].pedal.GetComponent<PedalTrigger>();
            if (trigger == null) trigger = pedals[i].pedal.AddComponent<PedalTrigger>();
            // 闭包要捕获局部副本: 直接捕获循环变量 i 会全部拿到最后一个值
            int idx = i;
            bool isOneTime = pedals[i].isOneTime;
            trigger.Bind(this,
                pressed => SetPedalPressed(idx, pressed),
                () => isOneTime,
                () => returning);

            if (!boundTriggers.Contains(trigger))
                boundTriggers.Add(trigger);

            bigButtons[i] = pedals[i].pedal.transform.Find("big");
            if (bigButtons[i] != null) bigButtons[i].gameObject.SetActive(true);
        }
    }

    void Update()
    {
        if (pedalPressed == null) return;

        // 统计已踩下的踏板数量
        int pressedCount = 0;
        for (int i = 0; i < pedalPressed.Length; i++)
        {
            if (pedalPressed[i]) pressedCount++;
        }

        // 所有踏板是否都被踩下（仅用于踏板回弹视觉，与触发条件解耦）
        // 踏板列表为空时不触发, 避免 0 == 0 误判成"全部踩下"
        allPressed = pedalPressed.Length > 0 && pressedCount == pedalPressed.Length;
        // 触发条件：不勾选时需全部踩下；勾选 triggerOnSinglePedal 后踩到任意一个即可
        triggerConditionMet = triggerOnSinglePedal ? pressedCount > 0 : allPressed;

        UpdateBigs();

        // 触发判定并找出"这次踩的是哪个踏板"(决定用哪个 rotateAngle):
        //   · triggerOnSinglePedal=true(或): 任意踏板本帧新踩下就算一次触发, 角度取该踏板自己的 rotateAngle
        //     (同一帧踩下多个时取列表靠前的; 从踏板A换到踏板B即使发生在同一帧也各算各的)
        //   · triggerOnSinglePedal=false(与): "全部踩下"的上升沿触发一次, 角度取本帧补全条件的那个踏板
        bool triggerEdge = false;
        int triggerPedal = -1;
        if (triggerOnSinglePedal)
        {
            for (int i = 0; i < pedalPressed.Length; i++)
            {
                if (pedalPressed[i] && !prevPedalPressed[i])
                {
                    triggerPedal = i;
                    break;
                }
            }
            triggerEdge = triggerPedal >= 0;
        }
        else if (triggerConditionMet && !prevTriggerConditionMet)
        {
            for (int i = 0; i < pedalPressed.Length; i++)
            {
                if (pedalPressed[i] && !prevPedalPressed[i])
                {
                    triggerPedal = i;
                    break;
                }
            }
            if (triggerPedal < 0)
            {
                // 兜底: 理论上"全部踩下"的上升沿总有踏板新踩下, 找不到时取第一个已踩下的踏板
                for (int i = 0; i < pedalPressed.Length; i++)
                {
                    if (pedalPressed[i]) { triggerPedal = i; break; }
                }
            }
            triggerEdge = triggerPedal >= 0;
        }
        prevTriggerConditionMet = triggerConditionMet;
        for (int i = 0; i < pedalPressed.Length; i++)
            prevPedalPressed[i] = pedalPressed[i];

        if (oneTimeMove)
        {
            // ---- 一次性模式(默认): 松开不回弹; 每"再次踩下"一次, 从当前角度接着再转一段该踏板的 rotateAngle ----
            // 只有停稳(既没在旋转也没在复原)时踩下才有效; 旋转过程中的再次踩踏直接忽略(本次踩踏无效),
            // 避免在转到一半的角度上再叠加导致转过不希望的角度
            if (returning)
            {
                // 复原段(ResetButton 里记下了 当前角度 → 0): 平滑转回 0
                moveProgress = Mathf.Clamp01(moveProgress + speed * Time.deltaTime);
                if (moveProgress >= 1f) returning = false;
            }
            else if (rotating)
            {
                // 正在旋转: 继续把当前这一段转完(即使玩家已经离开踏板也不停在半路), 期间的踩踏无效
                moveProgress = Mathf.Clamp01(moveProgress + speed * Time.deltaTime);
                if (moveProgress >= 1f) rotating = false;
            }
            else if (triggerEdge)
            {
                // 空闲时踩下: 起点 = 当前角度, 终点 = 当前角度 + 这次踏板自己的 rotateAngle
                segmentFrom = appliedAngle;
                segmentTo = segmentFrom + GetPedalAngle(triggerPedal);
                moveProgress = 0f;
                rotating = true;
            }
            // 既没在旋转/复原、也没踩下: 停在当前角度, 不自动推进
        }
        else
        {
            // ---- 往返模式: 踩住转到该踏板自己的角度, 松开/复原平滑转回 0 ----
            if (returning && moveProgress >= 1f && Mathf.Abs(segmentTo) < 0.0001f)
            {
                // 已平滑回到初始角度，结束返回状态
                returning = false;
            }
            if (triggerEdge)
                roundTripTarget = GetPedalAngle(triggerPedal);
            float desiredAngle = (returning || !triggerConditionMet) ? 0f : roundTripTarget;
            if (Mathf.Abs(segmentTo - desiredAngle) > 0.0001f)
            {
                // 目标角度变化(踩了别的踏板/松开/复原): 从当前实际角度重新起一段, 不瞬移
                segmentFrom = appliedAngle;
                segmentTo = desiredAngle;
                moveProgress = 0f;
            }
            moveProgress = Mathf.Clamp01(moveProgress + speed * Time.deltaTime);
        }

        // 角度用段起止 + SmoothStep 插值, 接下一段/反向切换都不会瞬移
        float t = Mathf.SmoothStep(0f, 1f, moveProgress);
        float newAngle = Mathf.Lerp(segmentFrom, segmentTo, t);
        ApplyRotation(newAngle);
        // 角色携带: 按本帧的旋转增量把贴着本物体的角色绕旋转中心一起转(被墙推着走)
        CarryCharacters(newAngle - appliedAngle);
        appliedAngle = newAngle;

        if (Input.GetKeyDown(KeyCode.R) || Die.playerDying)
        {
            ResetButton();
        }
    }

    // 旋转到"初始旋转基础上再绕 Z 轴转 deltaZ 度".
    // 用欧拉角增量而不是四元数 Slerp: Slerp 只走最短弧, 180 以上会抄近路绕回去.
    private void ApplyRotation(float deltaZ)
    {
        transform.rotation = baseRotation * Quaternion.Euler(0f, 0f, deltaZ);
    }

    // 取某个踏板自己设置的旋转角度(越界或该项为空时返回 0, 即不旋转)
    private float GetPedalAngle(int index)
    {
        if (pedals == null || index < 0 || index >= pedals.Length || pedals[index] == null)
            return 0f;
        return pedals[index].rotateAngle;
    }

    // ===================== 旋转携带(角色被旋转的墙推着走) =====================
    // 和 GroundCarry 同一套思路: 直接改角色 Transform 位置, 不碰速度。
    //   · MoveFirst/MoveLate 每帧都会重写 rb.velocity / localScale, 改速度会被覆盖;
    //   · 工程里 autoSyncTransforms = false, 只写 rb.position 会被下一物理步用 Transform 覆盖,
    //     所以 Transform 和 rb.position 双写(和 GroundCarry.ApplyCarry 一样)。
    // 做法: 本帧旋转了 deltaAngle 度的话, 把贴着本物体的角色绕旋转中心(本物体 position)
    // 也转 deltaAngle 度 —— 等价于角色作为刚体的一部分跟着转, 墙就不会卡进角色身体里。
    private void CarryCharacters(float deltaAngle)
    {
        if (!carryCharacters) return;
        if (Mathf.Abs(deltaAngle) < 0.0001f) return;
        // 死亡/重生期间角色在缩放 + 传送, 不碰
        if (DeathRespawnVFX.isDead) return;

        CarryPlayersByTag("Player", deltaAngle);
        CarryPlayersByTag("Player2", deltaAngle);
    }

    private void CarryPlayersByTag(string tagName, float deltaAngle)
    {
        GameObject[] players;
        try
        {
            players = GameObject.FindGameObjectsWithTag(tagName);
        }
        catch (UnityException)
        {
            // 工程里没配这个 Tag(比如别的关卡没有 Player2) 时直接跳过
            return;
        }

        Vector2 pivot = transform.position;
        float rad = deltaAngle * Mathf.Deg2Rad;
        float cos = Mathf.Cos(rad);
        float sin = Mathf.Sin(rad);

        for (int i = 0; i < players.Length; i++)
        {
            GameObject player = players[i];
            if (player == null) continue;

            Collider2D col = player.GetComponent<Collider2D>();
            if (col == null || !col.enabled) continue;
            // 只有贴着本物体(站着/被墙碰到)的角色才跟着转
            if (!IsTouchingRotated(col)) continue;

            // 角色位置绕旋转中心转 deltaAngle 度, 得到本帧应该跟着走的位移
            Vector3 current = player.transform.position;
            Vector2 rel = new Vector2(current.x - pivot.x, current.y - pivot.y);
            Vector2 newRel = new Vector2(rel.x * cos - rel.y * sin, rel.x * sin + rel.y * cos);
            Vector2 offset = newRel - rel;
            if (offset.sqrMagnitude < 1e-10f) continue;

            // 只动 xy(2D 平面), z 保持原样
            player.transform.position = new Vector3(current.x + offset.x, current.y + offset.y, current.z);
            Rigidbody2D rb = player.GetComponent<Rigidbody2D>();
            if (rb != null && rb.bodyType != RigidbodyType2D.Static)
                rb.position = player.transform.position;   // 双写, 保证物理体与显示一致

            // 标记"本帧正在被旋转推着走": 物理对旋转的同步有一帧滞后,
            // 这一帧 CrushCheck 的射线可能把"贴着墙推"误判成"被两堵墙夹住", 由它跳过
            pushingFrames[player] = Time.frameCount;
        }
    }

    // 角色是否贴着本旋转物体: 用角色碰撞体范围向外扩一点容差,
    // 查有没有碰到本物体(含子物体)的非 Trigger 碰撞体。
    // 站在上面 / 被墙从侧面碰到 / 从下面被顶到 都算。
    private bool IsTouchingRotated(Collider2D col)
    {
        Bounds b = col.bounds;
        float margin = Mathf.Max(0f, carryTouchMargin) * 2f;
        Vector2 size = new Vector2(b.size.x + margin, b.size.y + margin);
        Collider2D[] hits = Physics2D.OverlapBoxAll(b.center, size, 0f);
        for (int i = 0; i < hits.Length; i++)
        {
            Collider2D hit = hits[i];
            if (hit == null || hit == col || hit.isTrigger) continue;
            if (hit.transform == transform || hit.transform.IsChildOf(transform)) return true;
        }
        return false;
    }

    void UpdateBigs()
    {
        for (int i = 0; i < bigButtons.Length; i++)
        {
            if (bigButtons[i] == null) continue;

            // 踏板视觉只看"这个踏板自己是否处于按下状态"，不再因为 oneTimeMove/全部踩下 把别的踏板也一起按下去：
            //   · 一次性踏板(isOneTime): SetPedalPressed 里锁存为 true, 离开后仍保持按下（big 隐藏）
            //   · 普通踏板: 离开时 PedalTrigger 回调 false -> pedalPressed[i]=false -> big 重新显示（弹起来）
            bigButtons[i].gameObject.SetActive(!pedalPressed[i]);
        }
    }

    public void SetPedalPressed(int index, bool pressed)
    {
        if (pedalPressed == null) return;
        if (index < 0 || index >= pedalPressed.Length) return;

        if (pedals[index].isOneTime)
        {
            if (pressed) pedalPressed[index] = true;
        }
        else
        {
            pedalPressed[index] = pressed;
        }
    }

    // 复原按钮：平滑转回初始角度（期间忽略踏板触发）
    public void ResetButton()
    {
        if (oneTimeMove)
        {
            // 一次性模式是累计角度的: 从当前累计角度开始一段新的"复原段"(当前角度 → 0), 把累计清零
            segmentFrom = appliedAngle;
            segmentTo = 0f;
            moveProgress = 0f;
            rotating = false;
        }
        // 往返模式: returning=true 后目标角度变为 0, Update 会从当前角度平滑转回 0
        returning = true;
        if (pedalPressed == null) return;
        for (int i = 0; i < pedalPressed.Length; i++)
        {
            pedalPressed[i] = false;
            if (bigButtons[i] != null)
            {
                bigButtons[i].gameObject.SetActive(true);
            }
        }
    }

    private void OnDestroy()
    {
        activeInstances.Remove(this);

        // 把自己从踏板触发器上解绑，避免留下空监听者
        for (int i = 0; i < boundTriggers.Count; i++)
        {
            if (boundTriggers[i] != null)
                boundTriggers[i].Unbind(this);
        }
        boundTriggers.Clear();
    }
}
