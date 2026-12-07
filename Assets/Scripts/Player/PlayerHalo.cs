using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;

/// <summary>
/// PlayerHalo —— 用 PlayerFeelSettings 里的"玩家光圈"参数, 统一驱动角色子物体上的 Light2D。
///
/// 挂载: 不需要手动挂。MoveFirst / MoveLate 在 Start 里调用 EnsureOn() 自动添加
///       (与 GroundCarry 的用法一致)。
/// 用法: 黑暗关卡只改 Resources/PlayerFeelSettings.asset 这一处即可全局生效;
///       明亮关卡没有 Light2D 子物体会自动跳过, 不影响原有观感。
/// 说明: 光圈是角色的子物体, 会跟随角色移动, 所以只需在开始时写一次参数;
///       运行时改资产数值也会自动重新套用(方便在黑暗关卡里实时调参)。
/// </summary>
[DisallowMultipleComponent]
public class PlayerHalo : MonoBehaviour
{
    [Tooltip("光圈统一配置; 留空则自动取同物体上 MoveFirst / MoveLate 的 feelSettings, 再退回 Resources/PlayerFeelSettings")]
    public PlayerFeelSettings feelSettings;

    // 解析到的配置资产(缓存, 避免每帧重复查找)
    private PlayerFeelSettings settings;
    private bool settingsResolved;

    // 缓存找到的光圈, 避免反复遍历子物体
    private Light2D[] lights;

    // 上一次套用的值(用于检测资产是否被改动, 改动后自动重新套用)
    private bool applied;
    private float appliedIntensity, appliedInner, appliedOuter, appliedFalloff;
    private Color appliedColor;

    /// <summary>给玩家物体挂上本组件并立即套用一次参数(已挂过则只刷新)</summary>
    public static void EnsureOn(GameObject player)
    {
        if (player == null) return;

        var component = player.GetComponent<PlayerHalo>();
        if (component == null) component = player.AddComponent<PlayerHalo>();
        component.Refresh();
    }

    private void Awake() => Refresh();
    private void OnEnable() => Refresh();

    // 不每帧无条件写 Light2D, 只在资产数值变化时才重新套用
    private void Update()
    {
        var current = ResolveSettings();
        if (current == null) return;

        if (applied &&
            Mathf.Approximately(current.haloIntensity, appliedIntensity) &&
            current.haloColor == appliedColor &&
            Mathf.Approximately(current.haloInnerRadius, appliedInner) &&
            Mathf.Approximately(current.haloOuterRadius, appliedOuter) &&
            Mathf.Approximately(current.haloFalloff, appliedFalloff))
            return;

        Apply(current);
    }

    /// <summary>把 PlayerFeelSettings 里的光圈参数写到 Light2D 上</summary>
    public void Refresh()
    {
        var current = ResolveSettings();
        if (current != null) Apply(current);
    }

    private void Apply(PlayerFeelSettings current)
    {
        float outer = Mathf.Max(0.01f, current.haloOuterRadius);
        float inner = Mathf.Clamp(current.haloInnerRadius, 0f, outer);

        foreach (var light2D in GetHaloLights())
        {
            light2D.intensity = current.haloIntensity;
            light2D.color = current.haloColor;
            light2D.pointLightOuterRadius = outer;
            light2D.pointLightInnerRadius = inner;
            light2D.falloffIntensity = current.haloFalloff;
        }

        applied = true;
        appliedIntensity = current.haloIntensity;
        appliedColor = current.haloColor;
        appliedInner = current.haloInnerRadius;
        appliedOuter = current.haloOuterRadius;
        appliedFalloff = current.haloFalloff;
    }

    private PlayerFeelSettings ResolveSettings()
    {
        // 手动指定的资产优先(允许某个关卡用另一份配置)
        if (feelSettings != null)
        {
            settings = feelSettings;
            return settings;
        }

        if (settingsResolved) return settings;

        var p1 = GetComponent<MoveFirst>();
        if (p1 != null && p1.feelSettings != null) settings = p1.feelSettings;

        if (settings == null)
        {
            var p2 = GetComponent<MoveLate>();
            if (p2 != null && p2.feelSettings != null) settings = p2.feelSettings;
        }

        // 角色没有接线时, 直接读统一配置资产(放在 Resources 下, 无需在场景里拖引用)
        if (settings == null)
            settings = Resources.Load<PlayerFeelSettings>("PlayerFeelSettings");

        settingsResolved = true;
        return settings;
    }

    /// <summary>
    /// 取角色子物体里的光圈: 优先名为 "Light 2D" 的(场景里玩家光圈的命名),
    /// 一个都没有(明亮关卡)时退回全部 Light2D, 仍然没有就返回空数组。
    /// </summary>
    private Light2D[] GetHaloLights()
    {
        if (lights != null && lights.Length > 0) return lights;

        var all = GetComponentsInChildren<Light2D>(true);
        if (all.Length == 0) return lights ?? (lights = new Light2D[0]);

        var matched = new List<Light2D>();
        foreach (var light in all)
        {
            if (light.name.StartsWith("Light 2D")) matched.Add(light);
        }

        lights = matched.Count > 0 ? matched.ToArray() : all;
        return lights;
    }
}
