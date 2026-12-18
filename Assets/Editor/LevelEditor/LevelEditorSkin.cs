#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace ALittle.LevelEditor
{
    /// <summary>
    /// 关卡编辑器的绘制皮肤：圆角、描边、阴影、胶囊按钮。
    ///
    /// IMGUI 自带控件全是直角矩形，卡片一多就像表格。这里统一用
    /// 「一张抗锯齿圆角贴图 + GUIStyle 九宫格拉伸」画所有形状：
    ///   · 贴图按 (颜色, 圆角, 描边粗细) 缓存，整套界面只生成一次，不会每帧重建；
    ///   · 形状靠 GUI.Box 画，颜色直接烤进贴图，所以不会像 GUI.color 那样把文字一起染色。
    /// 圆角半径超过矩形半高时会被夹回去，胶囊形状（半径 = 半高）可以直接用。
    /// </summary>
    internal static class LevelEditorSkin
    {
        private struct Key : IEquatable<Key>
        {
            public uint color;
            public int radius;
            public int thickness;

            public Key(Color c, int radius, int thickness)
            {
                color = ((uint)Mathf.RoundToInt(Mathf.Clamp01(c.r) * 255f) << 24)
                      | ((uint)Mathf.RoundToInt(Mathf.Clamp01(c.g) * 255f) << 16)
                      | ((uint)Mathf.RoundToInt(Mathf.Clamp01(c.b) * 255f) << 8)
                      | (uint)Mathf.RoundToInt(Mathf.Clamp01(c.a) * 255f);
                this.radius = radius;
                this.thickness = thickness;
            }

            public bool Equals(Key other) =>
                color == other.color && radius == other.radius && thickness == other.thickness;

            public override bool Equals(object obj) => obj is Key k && Equals(k);

            public override int GetHashCode() => (int)(color * 397u) ^ (radius * 31 + thickness);
        }

        private static readonly Dictionary<Key, Texture2D> _texCache = new Dictionary<Key, Texture2D>();
        private static readonly Dictionary<Key, GUIStyle> _styleCache = new Dictionary<Key, GUIStyle>();

        static LevelEditorSkin()
        {
            // 域重载会作废所有 GUIStyle / Texture 引用，缓存必须跟着清，否则窗口重绘时拿到已销毁的贴图
            AssemblyReloadEvents.beforeAssemblyReload += ClearCaches;
        }

        private static void ClearCaches()
        {
            _texCache.Clear();
            _styleCache.Clear();
        }

        // ---------------- 贴图生成 ----------------

        /// <summary>按 (颜色, 圆角, 描边粗细) 拿一张缓存贴图；thickness &gt; 0 时只画一圈描边。</summary>
        public static Texture2D RoundedTexture(Color c, float radius, float thickness = 0f)
        {
            int rad = Mathf.Max(1, Mathf.RoundToInt(radius));
            int th = Mathf.Max(0, Mathf.RoundToInt(thickness));
            var key = new Key(c, rad, th);

            if (_texCache.TryGetValue(key, out var cached) && cached != null) return cached;

            var tex = BuildTexture(c, rad, th);
            _texCache[key] = tex;
            return tex;
        }

        private static Texture2D BuildTexture(Color c, int radius, int thickness)
        {
            // 九宫格边框要盖住整个圆角 + 描边区域，中间留 4px 给拉伸
            int pad = Mathf.Max(1, radius + thickness);
            int size = pad * 2 + 4;

            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };

            var pixels = new Color32[size * size];
            float half = size * 0.5f;
            float box = half - 1f;                 // 四周留 1px 给抗锯齿
            float r = Mathf.Min(radius, box);

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    // 圆角矩形的有符号距离：<0 在形状内
                    float dx = Mathf.Abs(x + 0.5f - half) - (box - r);
                    float dy = Mathf.Abs(y + 0.5f - half) - (box - r);
                    float outside = Mathf.Sqrt(Mathf.Max(dx, 0f) * Mathf.Max(dx, 0f) + Mathf.Max(dy, 0f) * Mathf.Max(dy, 0f));
                    float inside = Mathf.Min(Mathf.Max(dx, dy), 0f);
                    float d = outside + inside - r;

                    float a = Mathf.Clamp01(0.5f - d);
                    if (thickness > 0) a *= Mathf.Clamp01(0.5f + d + thickness);

                    pixels[y * size + x] = new Color32(
                        (byte)Mathf.RoundToInt(Mathf.Clamp01(c.r) * 255f),
                        (byte)Mathf.RoundToInt(Mathf.Clamp01(c.g) * 255f),
                        (byte)Mathf.RoundToInt(Mathf.Clamp01(c.b) * 255f),
                        (byte)Mathf.RoundToInt(Mathf.Clamp01(c.a * a) * 255f));
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, false);
            return tex;
        }

        private static GUIStyle GetStyle(Color c, int radius, int thickness)
        {
            var key = new Key(c, radius, thickness);
            if (_styleCache.TryGetValue(key, out var cached) && cached != null) return cached;

            var tex = RoundedTexture(c, radius, thickness);
            int pad = Mathf.Max(1, radius + thickness);

            var style = new GUIStyle
            {
                stretchWidth = true,
                stretchHeight = true,
                border = new RectOffset(pad, pad, pad, pad),
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0),
            };
            style.normal.background = tex;

            _styleCache[key] = style;
            return style;
        }

        // ---------------- 形状 ----------------

        private static GUIStyle _flatBox;

        /// <summary>
        /// 纯色直角矩形，走 GUI.Box 这条「控件」路径（<see cref="Fill"/> 在半径被夹到 0 时会退化成
        /// EditorGUI.DrawRect 的立即绘制）。区别很关键：控件会按 GUI.depth 排序、在本帧控件绘制阶段才画，
        /// 所以只有它能盖住同样按 depth 排序的 Unity 自带控件（比如滚动条两端的箭头按钮）。
        /// </summary>
        public static void FlatBox(Rect r, Color c)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (r.width <= 0f || r.height <= 0f) return;

            if (_flatBox == null)
            {
                _flatBox = new GUIStyle { name = "flatBox" };
                _flatBox.normal.background = Texture2D.whiteTexture;
            }

            var prev = GUI.color;
            GUI.color = c;
            GUI.Box(r, GUIContent.none, _flatBox);
            GUI.color = prev;
        }

        /// <summary>实心圆角矩形。radius &lt;= 0 时退化成直角。</summary>
        public static void Fill(Rect r, Color c, float radius = 6f)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (r.width <= 0f || r.height <= 0f) return;

            int rad = ClampRadius(r, radius);
            if (rad <= 0)
            {
                EditorGUI.DrawRect(r, c);
                return;
            }
            GUI.Box(r, GUIContent.none, GetStyle(c, rad, 0));
        }

        /// <summary>圆角描边。画在卡片上面，圆角能和底色对齐。</summary>
        public static void Stroke(Rect r, Color c, float radius = 6f, float thickness = 1f)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (r.width <= 0f || r.height <= 0f) return;

            int rad = ClampRadius(r, radius);
            if (rad <= 0)
            {
                EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 1), c);
                EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1, r.width, 1), c);
                EditorGUI.DrawRect(new Rect(r.x, r.y, 1, r.height), c);
                EditorGUI.DrawRect(new Rect(r.xMax - 1, r.y, 1, r.height), c);
                return;
            }
            GUI.Box(r, GUIContent.none, GetStyle(c, rad, Mathf.Max(1, Mathf.RoundToInt(thickness))));
        }

        /// <summary>卡片底下的柔和投影：两层半透明圆角叠出来的近似模糊，够用且不需要模糊贴图。</summary>
        public static void Shadow(Rect r, float radius = 8f, float alpha = 0.28f, float offsetY = 2f, float spread = 3f)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (r.width <= 0f || r.height <= 0f) return;

            var c = new Color(0f, 0f, 0f, alpha * 0.5f);
            Fill(new Rect(r.x - spread, r.y + offsetY - spread * 0.5f, r.width + spread * 2f, r.height + spread), c, radius + spread * 0.5f);
            Fill(new Rect(r.x - spread * 0.5f, r.y + offsetY * 0.6f, r.width + spread, r.height + spread * 0.5f), c, radius);
        }

        /// <summary>圆点（状态灯 / 指示点）。</summary>
        public static void Dot(Rect r, Color c)
        {
            Fill(r, c, Mathf.Min(r.width, r.height) * 0.5f);
        }

        /// <summary>布局用的圆角卡片样式：给 BeginVertical 用，内容自带内边距。</summary>
        public static GUIStyle Card(Color c, float radius = 10f, int padding = 12)
        {
            int rad = Mathf.Max(2, Mathf.RoundToInt(radius));
            var baseStyle = GetStyle(c, rad, 0);
            return new GUIStyle(baseStyle)
            {
                padding = new RectOffset(padding, padding, padding, padding),
                margin = new RectOffset(4, 4, 4, 4),
                // GetStyle 为了让圆角贴图铺满矩形，把 stretchHeight 设成了 true；
                // 继承过来会让 BeginVertical(Card) 把整张卡片拉伸到填满父容器剩下的高度，
                // 内容少的时候就是一大块空卡片（实测「被移动的东西」那张卡被撑到 400px 高）。
                stretchHeight = false,
            };
        }

        // ---------------- 滚动条 ----------------

        /// <summary>
        /// 竖滚动条轨道样式，给 <c>EditorGUILayout.BeginScrollView(..., verticalScrollbar)</c> 用。
        /// 名字必须是 "verticalScrollbar"：Unity 画滑块时会在 GUI.skin 里按 <c>style.name + "Thumb"</c> 找滑块样式，
        /// 所以 OnGUI 里把 <c>GUI.skin.verticalScrollbarThumb</c> 临时换成我们的圆角滑块就能整体换肤。
        /// </summary>
        public static GUIStyle VScrollTrack(Color c, float width = 10f)
        {
            return new GUIStyle(GetStyle(c, 4, 0))
            {
                name = "verticalScrollbar",
                fixedWidth = width,
                margin = new RectOffset(2, 2, 2, 2),
                stretchHeight = true,
                stretchWidth = false,
            };
        }

        /// <summary>竖滚动条滑块样式：圆角、平时半透明灰、悬停/按下变亮。</summary>
        public static GUIStyle VScrollThumb(Color c, Color hover, float width = 10f)
        {
            var style = new GUIStyle(GetStyle(c, 4, 0))
            {
                name = "verticalScrollbarThumb",
                fixedWidth = width,
                stretchHeight = true,
                stretchWidth = false,
            };
            style.hover.background = RoundedTexture(hover, 4, 0);
            style.active.background = RoundedTexture(hover, 4, 0);
            return style;
        }

        // ---------------- 按钮 ----------------

        /// <summary>
        /// 胶囊按钮：圆角底 + 居中文字。点击判定走 GUI.Button（按下/抬起都在矩形内才算数），
        /// 视觉状态自己画，这样按钮的颜色能跟整套主题走，而不是 Unity 默认的灰。
        /// </summary>
        public static bool Pill(Rect r, GUIContent content, GUIStyle labelStyle, Color bg, Color hover,
            Color pressed, Color text, Color textHover, float radius = 8f)
        {
            bool clicked = GUI.Button(r, GUIContent.none, GUIStyle.none);

            if (Event.current.type == EventType.Repaint)
            {
                bool isHover = r.Contains(Event.current.mousePosition);
                // 重绘时 hotControl 非 0 说明鼠标正按在某个控件上，配合 hover 就是「按下」态
                bool isPressed = isHover && GUIUtility.hotControl != 0;

                var fill = isPressed ? pressed : isHover ? hover : bg;
                Fill(r, fill, radius);
                if (isHover) Stroke(r, new Color(1f, 1f, 1f, 0.10f), radius, 1f);

                if (labelStyle != null)
                {
                    var prev = labelStyle.normal.textColor;
                    labelStyle.normal.textColor = isHover ? textHover : text;
                    GUI.Label(r, content, labelStyle);
                    labelStyle.normal.textColor = prev;
                }
            }

            return clicked;
        }

        /// <summary>胶囊开关（左侧一个圆点 + 文字），返回点击后的新值。</summary>
        public static bool TogglePill(Rect r, string label, bool value, GUIStyle labelStyle,
            Color bg, Color bgHover, Color line, Color text, Color textDim, Color accent, float radius = 8f)
        {
            bool clicked = GUI.Button(r, GUIContent.none, GUIStyle.none);

            if (Event.current.type == EventType.Repaint)
            {
                bool isHover = r.Contains(Event.current.mousePosition);
                Fill(r, value ? new Color(accent.r, accent.g, accent.b, 0.18f) : isHover ? bgHover : bg, radius);
                Stroke(r, value ? accent : line, radius, value ? 1.5f : 1f);

                Dot(new Rect(r.x + 9f, r.center.y - 4f, 8f, 8f), value ? accent : textDim);

                if (labelStyle != null)
                {
                    var prev = labelStyle.normal.textColor;
                    labelStyle.normal.textColor = value ? text : textDim;
                    GUI.Label(new Rect(r.x + 22f, r.y, r.width - 28f, r.height), label, labelStyle);
                    labelStyle.normal.textColor = prev;
                }
            }

            return clicked ? !value : value;
        }

        /// <summary>iOS 风格的小开关：轨道 + 圆钮，右侧跟一行说明文字。</summary>
        public static bool Switch(Rect r, string label, bool value, GUIStyle labelStyle,
            Color trackOff, Color trackOn, Color knob, Color text, Color line)
        {
            bool clicked = GUI.Button(r, GUIContent.none, GUIStyle.none);

            if (Event.current.type == EventType.Repaint)
            {
                var track = new Rect(r.x, r.center.y - 8f, 30f, 16f);
                Fill(track, value ? trackOn : trackOff, 8f);
                if (!value) Stroke(track, line, 8f, 1f);

                float knobX = value ? track.xMax - 14f : track.x + 2f;
                Fill(new Rect(knobX, track.y + 2f, 12f, 12f), knob, 6f);

                if (labelStyle != null)
                {
                    var prev = labelStyle.normal.textColor;
                    labelStyle.normal.textColor = text;
                    GUI.Label(new Rect(track.xMax + 8f, r.y, r.width - track.xMax - 12f, r.height), label, labelStyle);
                    labelStyle.normal.textColor = prev;
                }
            }

            return clicked ? !value : value;
        }

        /// <summary>
        /// 迷你开关（不给文字，只有一颗轨道 + 圆钮），给列表行里的「启用 / 停用」用。
        /// 整个矩形都是点击区，轨道铺满矩形。
        /// </summary>
        public static bool MiniSwitch(Rect r, bool value, Color trackOff, Color trackOn, Color knob, Color line)
        {
            bool clicked = GUI.Button(r, GUIContent.none, GUIStyle.none);

            if (Event.current.type == EventType.Repaint)
            {
                bool isHover = r.Contains(Event.current.mousePosition);
                float rad = r.height * 0.5f;

                Fill(r, value ? trackOn : trackOff, rad);
                if (!value) Stroke(r, line, rad, 1f);
                if (isHover) Stroke(r, new Color(1f, 1f, 1f, 0.14f), rad, 1f);

                float k = r.height - 4f;
                float kx = value ? r.xMax - k - 2f : r.x + 2f;
                Fill(new Rect(kx, r.y + 2f, k, k), knob, k * 0.5f);
            }

            return clicked ? !value : value;
        }

        /// <summary>
        /// 圆角滑杆：深色轨道 + 强调色进度 + 圆钮。返回拖动后的新值（没拖动就原样返回）。
        /// 自己处理 hotControl，是为了能点轨道直接跳、拖出矩形也不丢焦点——和 Unity 自带滑杆一致，
        /// 但视觉上能跟整套主题走。
        /// </summary>
        public static float Slider(Rect r, float value, float min, float max, Color track, Color fill, Color knob, Color line)
        {
            const float knobSize = 14f;
            float pad = knobSize * 0.5f;
            var bar = new Rect(r.x + pad, r.center.y - 3f, Mathf.Max(1f, r.width - knobSize), 6f);
            float range = Mathf.Max(0.0001f, max - min);

            int id = GUIUtility.GetControlID(FocusType.Passive);
            var evt = Event.current;

            switch (evt.GetTypeForControl(id))
            {
                case EventType.MouseDown:
                    if (evt.button == 0 && r.Contains(evt.mousePosition))
                    {
                        GUIUtility.hotControl = id;
                        value = Mathf.Lerp(min, max, Mathf.Clamp01((evt.mousePosition.x - bar.x) / bar.width));
                        GUI.changed = true;
                        evt.Use();
                    }
                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == id)
                    {
                        value = Mathf.Lerp(min, max, Mathf.Clamp01((evt.mousePosition.x - bar.x) / bar.width));
                        GUI.changed = true;
                        evt.Use();
                    }
                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl == id)
                    {
                        GUIUtility.hotControl = 0;
                        evt.Use();
                    }
                    break;
            }

            if (evt.type == EventType.Repaint)
            {
                float t = Mathf.Clamp01((value - min) / range);

                Fill(bar, track, 3f);
                Stroke(bar, line, 3f, 1f);

                var filled = new Rect(bar.x, bar.y, bar.width * t, bar.height);
                if (filled.width > 1f) Fill(filled, fill, 3f);

                var k = new Rect(bar.x + bar.width * t - pad, r.center.y - pad, knobSize, knobSize);
                if (GUIUtility.hotControl == id) Dot(new Rect(k.x - 3f, k.y - 3f, knobSize + 6f, knobSize + 6f), new Color(fill.r, fill.g, fill.b, 0.28f));
                Dot(k, knob);
                Stroke(k, line, pad, 1f);
            }

            return value;
        }

        /// <summary>
        /// 自绘竖向滚动条：圆角轨道 + 圆角滑块。按在滑块上可以拖，按在轨道空白处直接跳到位。
        /// 滚轮由外层 ScrollView 负责，这里只管滑块本身，返回新的 scroll.y。
        /// </summary>
        public static float VScrollbar(Rect r, float scroll, float contentH, Color track, Color thumb, Color thumbHover)
        {
            if (r.width <= 0f || r.height <= 1f) return scroll;

            float viewH = r.height;
            float maxScroll = Mathf.Max(0f, contentH - viewH);
            if (maxScroll <= 0f) return 0f;

            float thumbH = Mathf.Clamp(viewH * viewH / Mathf.Max(1f, contentH), 24f, viewH);
            float free = Mathf.Max(1f, viewH - thumbH);

            int id = GUIUtility.GetControlID(FocusType.Passive);
            var evt = Event.current;

            switch (evt.GetTypeForControl(id))
            {
                case EventType.MouseDown:
                    if (evt.button == 0 && r.Contains(evt.mousePosition))
                    {
                        GUIUtility.hotControl = id;
                        // 没按在滑块上：把滑块中心对到鼠标处（点轨道跳位）
                        if (!new Rect(r.x, r.y + free * Mathf.Clamp01(scroll / maxScroll), r.width, thumbH).Contains(evt.mousePosition))
                            scroll = Mathf.Clamp01((evt.mousePosition.y - r.y - thumbH * 0.5f) / free) * maxScroll;
                        evt.Use();
                    }
                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == id)
                    {
                        scroll = Mathf.Clamp01((evt.mousePosition.y - r.y - thumbH * 0.5f) / free) * maxScroll;
                        evt.Use();
                    }
                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl == id)
                    {
                        GUIUtility.hotControl = 0;
                        evt.Use();
                    }
                    break;
            }

            if (evt.type == EventType.Repaint)
            {
                Fill(r, track, r.width * 0.5f);
                var thumbRect = new Rect(r.x, r.y + free * Mathf.Clamp01(scroll / maxScroll), r.width, thumbH);
                bool hot = GUIUtility.hotControl == id || thumbRect.Contains(evt.mousePosition);
                Fill(thumbRect, hot ? thumbHover : thumb, r.width * 0.5f);
            }

            return Mathf.Clamp(scroll, 0f, maxScroll);
        }

        private static int ClampRadius(Rect r, float radius)        {
            if (radius < 0.75f) return 0;
            float max = Mathf.Min(r.width, r.height) * 0.5f;
            // 向下取整：九宫格边框一旦超过半高，中间区域会变成负数
            return Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(radius, max)), 0, Mathf.FloorToInt(max));
        }
    }
}
#endif
