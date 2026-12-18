#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace ALittle.LevelEditor
{
    /// <summary>
    /// 关卡编辑器主窗口（Tools/关卡工具/关卡编辑器，Ctrl+Shift+L）。
    ///
    /// 设计目标：策划/美术不碰 Inspector 也能搭完一关。
    ///   · 左边是**带缩略图**的资产库，点一下 → 在 Scene 点一下 → 东西就放好了
    ///   · 右边是选中的机关：距离 / 方向 / 速度，配一张小示意图，Scene 里还能直接拖手柄
    ///   · 底部常驻体检，缺东西会红字点名，点一下直接选中
    ///
    /// 界面全部手绘（LevelEditorSkin 的圆角 / 阴影 + GUI.Label），不用默认灰色按钮，
    /// 因为默认控件看不出「这张卡片是什么东西」，对非程序人员不友好。
    /// </summary>
    public class LevelEditorWindow : EditorWindow
    {
        private const string MenuPath = "Tools/关卡工具/关卡编辑器 %#l";

        // ---------------- 布局常量 ----------------
        private const float LeftWidth = 332f;
        private const float RightMinWidth = 340f;
        private const float TopBarH = 36f;
        private const float BottomBarH = 26f;
        private const int TileCols = 3;
        private const float TileGap = 6f;
        private const float TilePad = 8f;
        private const float TileH = 120f;

        /// <summary>左栏里一张提示卡的宽度：内容区比栏宽窄 16（给竖滚动条留位），再扣掉左右各 8 的留白。</summary>
        private const float LeftCardW = LeftWidth - 16f - TilePad * 2f;

        /// <summary>
        /// 窗口内容区尺寸（IMGUI 单位）。position 和 EditorGUIUtility.currentViewWidth 都是逻辑单位，
        /// 直接用就行（别再除 pixelsPerPoint：那是物理像素的换算，除了反而会把右栏算窄）。
        /// </summary>
        private float ViewW => position.width;
        private float ViewH => position.height;

        // 竖滚动条一出现就会吃掉约 13px 可视宽度，这里先扣掉，
        // 否则最后一列会溢出半格，底下冒出一条很难看的横向滚动条
        private static float TileW => (LeftWidth - TilePad * 2f - TileGap * (TileCols - 1) - 13f) / TileCols;

        // ---------------- 配色（跟随深浅主题） ----------------
        private static bool Pro => EditorGUIUtility.isProSkin;
        // 深色主题：窗口底 → 面板 → 卡片逐级提亮，卡片再靠圆角和投影分层
        private static Color ColWindow => Pro ? new Color(0.165f, 0.165f, 0.175f) : new Color(0.90f, 0.90f, 0.91f);
        private static Color ColPanel => Pro ? new Color(0.195f, 0.195f, 0.205f) : new Color(0.855f, 0.855f, 0.865f);
        private static Color ColCard => Pro ? new Color(0.245f, 0.245f, 0.255f) : new Color(0.965f, 0.965f, 0.97f);
        private static Color ColCardHover => Pro ? new Color(0.305f, 0.305f, 0.32f) : new Color(1f, 1f, 1f);
        private static Color ColThumb => Pro ? new Color(0.135f, 0.135f, 0.145f) : new Color(0.875f, 0.875f, 0.885f);
        private static Color ColLine => Pro ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.12f);
        private static Color ColText => Pro ? new Color(0.92f, 0.92f, 0.93f) : new Color(0.13f, 0.13f, 0.14f);
        private static Color ColTextDim => Pro ? new Color(0.62f, 0.62f, 0.64f) : new Color(0.38f, 0.38f, 0.40f);
        private static Color AccentSoft => new Color(Accent.r, Accent.g, Accent.b, 0.16f);
        private static Color AccentHover => new Color(0.47f, 0.86f, 0.67f);
        private static readonly Color Accent = new Color(0.36f, 0.78f, 0.58f);
        private static readonly Color AccentDeep = new Color(0.22f, 0.56f, 0.41f);
        private static readonly Color Warn = new Color(0.96f, 0.74f, 0.32f);
        private static readonly Color Bad = new Color(0.94f, 0.44f, 0.40f);
        /// <summary>压在强调色底上的文字色（深墨绿），保证对比度。</summary>
        private static readonly Color OnAccent = new Color(0.06f, 0.10f, 0.08f);
        private static readonly Dictionary<string, Color> _chapterTintCache = new Dictionary<string, Color>();

        // ---------------- 状态 ----------------
        private Vector2 _paletteScroll;
        private Vector2 _rightScroll;
        private Vector2 _issueScroll;

        private string _search = "";
        private bool _snapToGrid = true;

        private int _libTab;   // 0=机关 1=地块
        private int _workTab;  // 0=机关 1=关卡设置

        // 地块画笔
        private bool _brushMode;
        private TileBase _brushTile;
        private Tilemap _targetTilemap;
        private string _smartFamily;          // 画笔所属家族（如 newbrick_01）；画的时候自动切 0/1/2/10
        private bool _onlySmartPieces = true; // 只显示整套能自动拼接的地块，关掉看全部变体


        // 体检
        private List<LevelIssue> _issues;
        private string _issueSummary = "还没体检";
        private int _errorCount;
        private int _warnCount;
        private double _lastValidateTime = -999;

        /// <summary>缺的必备骨架件（LevelLoader / SetCanvas / Player / NextLevel），给「一键补齐」用。</summary>
        private List<string> _missingEssentials = new List<string>();

        // 本关机关清单缓存（右栏没选中机关时列出来，省得去 Hierarchy 里翻）
        private List<MechanismInfo> _mechCache;
        private double _mechCacheTime = -999;

        // 拖动滑杆时避免 undo 栈爆炸
        private bool _draggingSlider;

        // 新建关卡
        private bool _showCreatePanel;
        private string _newLevelName = "";
        private string _templatePath = "";
        private bool _addNewToBuild = true;
        private int _createKind;   // 0=一键骨架关 1=复制现有关卡

        // 预览缓存（避免每帧 LoadAssetAtPath）
        private readonly Dictionary<string, Object> _assetCache = new Dictionary<string, Object>();
        private bool _previewLoading;

        // 样式（懒加载）
        private bool _stylesPro = true;
        private GUIStyle _styleTileName;
        private GUIStyle _styleTileSub;
        private GUIStyle _styleSection;
        private GUIStyle _styleDim;
        private GUIStyle _styleKindChip;
        private GUIStyle _styleHint;         // 底部状态条
        private GUIStyle _styleSegLabel;     // 分段选择器文字
        private GUIStyle _stylePreviewChar;  // 缩略图缺失时的大首字
        private GUIStyle _styleMissing;      // 「缺失」角标
        private GUIStyle _styleCatCount;     // 分类头右侧数量
        private GUIStyle _styleEmpty;        // 库空状态
        private GUIStyle _styleIssueOk;      // 体检全绿提示
        private GUIStyle _styleIssueMsg;     // 体检普通条目
        private GUIStyle _styleTitleBold;    // 工作区大标题
        private GUIStyle _styleDescDim;      // 工作区说明文字
        /// <summary>机关道具行的两行说明（自动换行，暗色）。</summary>
        private GUIStyle _styleDescWrap;
        private GUIStyle _styleBigSeg;       // 机关示意 A/B 大字
        private GUIStyle _styleArrow;        // 机关示意箭头
        private GUIStyle _styleRowIdx;       // 关卡行序号
        private GUIStyle _styleRowName;      // 关卡行名字
        private GUIStyle _styleRowCur;       // 关卡行当前标记
        private GUIStyle _styleBtnText;      // 胶囊按钮文字
        private GUIStyle _styleSearch;
        /// <summary>搜索框的「只画文字」样式：底色由我们自己 Fill/Stroke 画。</summary>
        private GUIStyle _styleSearchFlat;       // 圆角搜索框
        private GUIStyle _styleSwitchText;   // 小开关右侧文字
        private GUIStyle _styleIssueRow;     // 体检条目文字
        private GUIStyle _styleInfoText;     // 提示卡片文字
        private GUIStyle _styleSwatchText;   // 章节色块里的那个字
        private GUIStyle _styleVScrollTrack; // 竖滚动条轨道
        private GUIStyle _styleVScrollThumb; // 竖滚动条滑块

        // ---------------- 生命周期 ----------------

        [MenuItem(MenuPath, false, 0)]
        private static void Open()
        {
            var w = GetWindow<LevelEditorWindow>("关卡编辑器");
            w.minSize = new Vector2(760, 560);
            w.Show();
        }

        private void OnEnable()
        {
            SceneView.duringSceneGui += OnSceneGui;
            Selection.selectionChanged += OnSelectionChanged;
            EditorApplication.hierarchyChanged += OnHierarchyChanged;
            UnityEditor.SceneManagement.EditorSceneManager.sceneOpened += OnSceneOpened;
            EditorApplication.projectChanged += OnProjectChanged;

            var cur = LevelEditorSceneUtil.CurrentScenePath();
            if (!string.IsNullOrEmpty(cur)) _templatePath = cur;

            AssetPreview.SetPreviewTextureCacheSize(512);
            Validate();
        }

        private void OnDisable()
        {
            SceneView.duringSceneGui -= OnSceneGui;
            Selection.selectionChanged -= OnSelectionChanged;
            EditorApplication.hierarchyChanged -= OnHierarchyChanged;
            UnityEditor.SceneManagement.EditorSceneManager.sceneOpened -= OnSceneOpened;
            EditorApplication.projectChanged -= OnProjectChanged;
            LevelEditorPlacement.Cancel();
        }

        /// <summary>场景切换后旧引用全部作废：退出画笔、清目标（地块页会自动重选新场景的地形），体检同步。</summary>
        private void OnSceneOpened(UnityEngine.SceneManagement.Scene scene, UnityEditor.SceneManagement.OpenSceneMode mode)
        {
            _brushMode = false;
            _targetTilemap = null;
            Validate();
            Repaint();
        }

        /// <summary>资产变动（场景增删/移动）后让场景列表缓存失效。</summary>
        private void OnProjectChanged() => LevelEditorSceneUtil.InvalidateSceneCache();

        private void OnSceneGui(SceneView view)
        {
            // Esc 取消放置/画笔
            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
            {
                if (LevelEditorPlacement.IsActive)
                {
                    LevelEditorPlacement.Cancel();
                    Event.current.Use();
                }
                else if (_brushMode)
                {
                    _brushMode = false;
                    Event.current.Use();
                }
                Repaint();
                return;
            }

            // 放置模式：Scene 里左键落地，Shift 连放
            if (LevelEditorPlacement.IsActive && Event.current.type == EventType.MouseDown
                && Event.current.button == 0)
            {
                if (LevelEditorPlacement.TryMouseWorld(Event.current.mousePosition, out Vector3 world))
                {
                    var placed = LevelEditorPlacement.Place(LevelEditorPlacement.Pending, world, _snapToGrid);
                    if (placed != null && !Event.current.shift) LevelEditorPlacement.Cancel();
                    Event.current.Use();
                    // 放完立刻重体检：右栏「本关机关」清单和底部体检数都要马上跟着变，
                    // 策划才不用自己再点一次「刷新」才知道刚才那下到底成没成
                    Validate();
                }
                return;
            }

            // 画笔：左键画 / 右键擦，按住拖动连续画
            if (_brushMode && _brushTile != null && _targetTilemap != null
                && (Event.current.type == EventType.MouseDown || Event.current.type == EventType.MouseDrag)
                && (Event.current.button == 0 || Event.current.button == 1))
            {
                if (LevelEditorPlacement.TryMouseWorld(Event.current.mousePosition, out Vector3 world))
                {
                    Vector3Int cell = _targetTilemap.WorldToCell(world);
                    bool erase = Event.current.button == 1;
                    TileBase want = erase ? null : (SmartTileFor(cell) ?? _brushTile);
                    if (_targetTilemap.GetTile(cell) != want)
                    {
                        Undo.RecordObject(_targetTilemap, erase ? "擦除地块" : "绘制地块");
                        _targetTilemap.SetTile(cell, want);
                        if (!string.IsNullOrEmpty(_smartFamily)) RefreshSmartNeighbors(cell);
                        EditorUtility.SetDirty(_targetTilemap);
                    }
                    Event.current.Use();
                }
                return;
            }

            // 机关手柄：选中物体时才画
            if (Selection.activeGameObject != null)
            {
                var info = MechanismInfo.Find(Selection.activeGameObject);
                if (info != null && info.IsValid) info.DrawSceneHandles();
            }
        }

        private void OnSelectionChanged() => Repaint();

        private void OnHierarchyChanged()
        {
            // 层级一变就自己体检（0.5 秒防抖）：策划在 Hierarchy 里删了/加了东西，
            // 体检列表和「本关机关」清单要自己跟上，而不是让人再去点一次「刷新」
            if (EditorApplication.timeSinceStartup - _lastValidateTime > 0.5) Validate();
            Repaint();
        }

        private void Update()
        {
            if (LevelEditorPlacement.IsActive) SceneView.RepaintAll();
        }

        /// <summary>
        /// 把「会动场景 / 动资产 / 弹窗 / 进 Play」的重活推到这一帧 GUI 画完之后再做。
        ///
        /// 为什么必须这样：在 OnGUI 里直接 NewScene / OpenScene / AssetDatabase.Refresh / SaveAssets /
        /// DisplayDialog，Unity 会重置 GUILayout 的布局栈，于是这一帧后面还没执行的
        /// EndVertical / EndHorizontal 全部对不上，报
        /// 「EndLayoutGroup: BeginLayoutGroup must be called first.」（新建关卡时必现）。
        /// delayCall 在当前 OnGUI 结束后才跑，布局栈已经收干净，就不会再打架。
        /// </summary>
        private static void Defer(System.Action action)
        {
            if (action == null) return;
            EditorApplication.delayCall += () =>
            {
                try { action(); }
                catch (System.Exception ex) { Debug.LogError("[关卡编辑器] 延迟执行出错：" + ex); }
            };
        }

        // ==================================================================
        //  主界面
        // ==================================================================

        private void OnGUI()
        {
            EnsureStyles();

            // 滚动条换肤：Unity 画滑块时按 style.name + "Thumb" 去 GUI.skin 里找，
            // 所以这里把皮肤里的滑块临时换成我们的圆角条，画完再还回去（不影响其它窗口）。
            // 注意：两端的箭头换不掉——实测样式背景能换掉（按钮的深色底没了），
            // 但白色箭头字形是滚动条自己画的，跟样式无关，只能用 CoverScrollbarArrows 盖。
            var prevThumb = GUI.skin.verticalScrollbarThumb;
            GUI.skin.verticalScrollbarThumb = _styleVScrollThumb;

            // 整个窗口先铺一层底色，卡片/面板再往上叠，避免默认窗口底和卡片色打架
            if (Event.current.type == EventType.Repaint)
                EditorGUI.DrawRect(new Rect(0, 0, ViewW, ViewH), ColWindow);

            DrawTopBar();

            if (LevelEditorPlacement.IsActive) DrawPlacementBar();

            if (_showCreatePanel) DrawCreatePanel();

            // 主体区高度先算死，两栏的滚动区都按它分配（不能靠组去夹：这个 Unity 版本里
            // GUILayout.BeginArea / GUI.BeginGroup 内部的 GUILayout 控件整块不渲染，
            // 只有绝对绘制能在组里画；顶层 GUILayout 是好的）
            float bodyY = GUILayoutUtility.GetLastRect().yMax;
            float bodyH = Mathf.Max(160f, ViewH - bodyY - BottomBarH - 6f);

            EditorGUILayout.BeginHorizontal();
            DrawLibraryColumn(bodyY, bodyH);
            DrawWorkColumn(bodyY, bodyH);
            EditorGUILayout.EndHorizontal();

            DrawBottomBar();

            // 缩略图是异步渲染的，没出来就持续重绘
            if (_previewLoading && Event.current.type == EventType.Repaint)
            {
                _previewLoading = false;
                Repaint();
            }

            GUI.skin.verticalScrollbarThumb = prevThumb;
        }

        /// <summary>
        /// Unity 画在滚动条两端的 ▲▼ 箭头去不掉：实测样式背景能换掉（按钮的深色底没了），
        /// 但白色箭头字形是滚动条自己画的，跟 GUI.skin 里的样式无关；而且它是按 GUI.depth 排序、
        /// 在本帧控件绘制阶段才画的——所以用 EditorGUI.DrawRect 这种「立即绘制」盖不住它（实测被盖在上面）。
        /// 这里改用 GUI.Box（控件）并把 depth 临时调到最小，让它画在最上层。
        /// 尺寸按实测的默认箭头按钮 13×16 算；滑块的活动范围本来就在两个按钮之间，盖住不影响拖动。
        /// 滚动区用 alwaysShowVertical 强制常显，所以这条永远成立。
        /// </summary>
        private static void CoverScrollbarArrows(Rect sv, bool redrawDivider)
        {
            if (Event.current.type != EventType.Repaint) return;

            const float barW = 13f;   // 轨道 9 + 左右边距各 2
            const float btnH = 16f;   // Unity 默认箭头按钮高度
            const float trackW = 9f;
            const float extraR = 8f;  // 箭头字形会往右溢出滚动条右边缘（实测溢出约 7px）
            float x = sv.xMax - barW;

            int prevDepth = GUI.depth;
            GUI.depth = -1000;        // 数值越小画得越靠上

            // 1) 用窗口底色把上下两个箭头按钮整块擦掉
            LevelEditorSkin.FlatBox(new Rect(x, sv.y, barW + extraR, btnH), ColWindow);
            LevelEditorSkin.FlatBox(new Rect(x, sv.yMax - btnH, barW + extraR, btnH), ColWindow);

            // 2) 把轨道被擦掉的顶端 / 底端按原样补回来（圆角 4、同色），
            //    再把靠里的两个小角填平，这样和下面的轨道无缝接上
            var top = new Rect(x + 2f, sv.y, trackW, btnH);
            LevelEditorSkin.Fill(top, ColThumb, 4f);
            LevelEditorSkin.FlatBox(new Rect(top.x, sv.y + btnH - 4f, 4f, 4f), ColThumb);
            LevelEditorSkin.FlatBox(new Rect(top.xMax - 4f, sv.y + btnH - 4f, 4f, 4f), ColThumb);

            var bottom = new Rect(x + 2f, sv.yMax - btnH, trackW, btnH);
            LevelEditorSkin.Fill(bottom, ColThumb, 4f);
            LevelEditorSkin.FlatBox(new Rect(bottom.x, sv.yMax - btnH, 4f, 4f), ColThumb);
            LevelEditorSkin.FlatBox(new Rect(bottom.xMax - 4f, sv.yMax - btnH, 4f, 4f), ColThumb);

            // 3) 往右多擦的那 8px 会把左栏右边的竖分隔线盖掉一小段，补回来
            if (redrawDivider)
            {
                LevelEditorSkin.FlatBox(new Rect(sv.xMax, sv.y, 1f, btnH), ColLine);
                LevelEditorSkin.FlatBox(new Rect(sv.xMax, sv.yMax - btnH, 1f, btnH), ColLine);
            }

            GUI.depth = prevDepth;
        }

        private void EnsureStyles()
        {
            // 主题在运行时被切（编辑器设置里换皮肤）时，所有写死颜色的样式都要重建
            if (_styleTileName == null || _stylesPro != Pro)
            {
                _styleTileName = null;
                _styleTileSub = null;
                _styleSection = null;
                _styleDim = null;
                _styleKindChip = null;
                _styleHint = null;
                _styleSegLabel = null;
                _stylePreviewChar = null;
                _styleMissing = null;
                _styleCatCount = null;
                _styleEmpty = null;
                _styleIssueOk = null;
                _styleIssueMsg = null;
                _styleTitleBold = null;
                _styleDescDim = null;
                _styleDescWrap = null;
                _styleBigSeg = null;
                _styleArrow = null;
                _styleRowIdx = null;
                _styleRowName = null;
                _styleRowCur = null;
                _styleBtnText = null;
                _styleSearch = null;
                _styleSearchFlat = null;
                _styleSwitchText = null;
                _styleIssueRow = null;
                _styleInfoText = null;
                _styleSwatchText = null;
                _styleVScrollTrack = null;
                _styleVScrollThumb = null;
                _stylesPro = Pro;
            }

            if (_styleTileName == null)
            {
                _styleTileName = new GUIStyle(EditorStyles.miniLabel)
                {
                    alignment = TextAnchor.MiddleCenter,
                    clipping = TextClipping.Clip,
                    fontSize = 10,
                };
            }

            if (_styleTileSub == null)
            {
                _styleTileSub = new GUIStyle(EditorStyles.miniLabel)
                {
                    alignment = TextAnchor.MiddleCenter,
                    clipping = TextClipping.Clip,
                    fontSize = 9,
                };
                _styleTileSub.normal.textColor = ColTextDim;
            }

            if (_styleSection == null)
            {
                _styleSection = new GUIStyle(EditorStyles.boldLabel)
                {
                    fontSize = 11,
                    alignment = TextAnchor.MiddleLeft,
                };
            }

            if (_styleDim == null)
            {
                _styleDim = new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = ColTextDim } };
            }

            if (_styleKindChip == null)
            {
                _styleKindChip = new GUIStyle(EditorStyles.miniBoldLabel)
                {
                    alignment = TextAnchor.MiddleCenter,
                    normal = { textColor = OnAccent },
                };
            }

            if (_styleHint == null)
                _styleHint = new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = ColTextDim }, clipping = TextClipping.Clip };

            if (_styleSegLabel == null)
                _styleSegLabel = new GUIStyle(EditorStyles.miniBoldLabel) { alignment = TextAnchor.MiddleCenter, clipping = TextClipping.Clip };

            if (_stylePreviewChar == null)
                _stylePreviewChar = new GUIStyle(EditorStyles.centeredGreyMiniLabel) { fontSize = 18 };

            if (_styleMissing == null)
                _styleMissing = new GUIStyle(EditorStyles.miniBoldLabel) { alignment = TextAnchor.MiddleCenter, normal = { textColor = Bad } };

            if (_styleCatCount == null)
                _styleCatCount = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter, normal = { textColor = ColTextDim } };

            if (_styleEmpty == null)
                _styleEmpty = new GUIStyle(EditorStyles.centeredGreyMiniLabel) { wordWrap = true };

            if (_styleIssueOk == null)
                _styleIssueOk = new GUIStyle(EditorStyles.miniLabel) { wordWrap = true, normal = { textColor = Accent } };

            if (_styleIssueMsg == null)
                _styleIssueMsg = new GUIStyle(EditorStyles.miniLabel) { wordWrap = true };

            if (_styleTitleBold == null)
                _styleTitleBold = new GUIStyle(EditorStyles.boldLabel) { fontSize = 12 };

            if (_styleDescDim == null)
                _styleDescDim = new GUIStyle(EditorStyles.miniLabel) { wordWrap = true, normal = { textColor = ColTextDim } };

            if (_styleDescWrap == null)
                _styleDescWrap = new GUIStyle(EditorStyles.miniLabel)
                {
                    wordWrap = true,
                    fontSize = 10,
                    padding = new RectOffset(0, 0, 0, 0),
                    normal = { textColor = ColTextDim },
                };

            if (_styleBigSeg == null)
                _styleBigSeg = new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleCenter, fontSize = 15 };

            if (_styleArrow == null)
                _styleArrow = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter, normal = { textColor = ColTextDim } };

            if (_styleRowIdx == null)
                _styleRowIdx = new GUIStyle(EditorStyles.miniBoldLabel);

            if (_styleRowName == null)
                _styleRowName = new GUIStyle(EditorStyles.label) { alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip };

            if (_styleRowCur == null)
                _styleRowCur = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter, normal = { textColor = Accent } };

            if (_styleBtnText == null)
                _styleBtnText = new GUIStyle(EditorStyles.miniBoldLabel)
                {
                    alignment = TextAnchor.MiddleCenter,
                    clipping = TextClipping.Clip,
                };

            if (_styleSwitchText == null)
                _styleSwitchText = new GUIStyle(EditorStyles.miniLabel)
                {
                    alignment = TextAnchor.MiddleLeft,
                    clipping = TextClipping.Clip,
                    normal = { textColor = ColText },
                };

            if (_styleIssueRow == null)
                _styleIssueRow = new GUIStyle(EditorStyles.miniLabel)
                {
                    alignment = TextAnchor.MiddleLeft,
                    clipping = TextClipping.Clip,
                };

            if (_styleInfoText == null)
                _styleInfoText = new GUIStyle(EditorStyles.miniLabel)
                {
                    wordWrap = true,
                    alignment = TextAnchor.UpperLeft,
                    normal = { textColor = ColTextDim },
                };

            if (_styleSwatchText == null)
                _styleSwatchText = new GUIStyle(EditorStyles.miniBoldLabel)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 10,
                };

            if (_styleVScrollTrack == null)
            {
                // 滚动条：轨道比窗口底色略深，滑块是一颗半透明圆角条，悬停变亮
                _styleVScrollTrack = LevelEditorSkin.VScrollTrack(ColThumb, 9f);
                _styleVScrollThumb = LevelEditorSkin.VScrollThumb(
                    Pro ? new Color(1f, 1f, 1f, 0.16f) : new Color(0f, 0f, 0f, 0.22f),
                    Pro ? new Color(1f, 1f, 1f, 0.30f) : new Color(0f, 0f, 0f, 0.38f),
                    9f);
            }

            if (_styleSearch == null)
            {
                // 搜索框：换成圆角深色底，和卡片风格统一（toolbarTextField 的直角灰底太跳）
                var bg = LevelEditorSkin.RoundedTexture(ColThumb, 6f);
                _styleSearch = new GUIStyle(EditorStyles.toolbarTextField)
                {
                    border = new RectOffset(6, 6, 6, 6),
                    padding = new RectOffset(8, 8, 3, 3),
                    margin = new RectOffset(0, 0, 0, 0),
                    // toolbar 样式自带 fixedWidth，输入框就只占那么宽；清掉并打开横向拉伸，让它吃满剩余宽度
                    fixedWidth = 0f,
                    stretchWidth = true,
                };
                _styleSearch.normal.background = bg;
                _styleSearch.hover.background = bg;
                _styleSearch.active.background = bg;
                _styleSearch.focused.background = bg;

                // 搜索框用「自己画底 + 原生输入框只画文字」：底由 Fill/Stroke 按 28px 精确画，
                // 这样高度/圆角/描边都可控，也不会出现输入框自带的双拼底色
                _styleSearchFlat = new GUIStyle(EditorStyles.textField)
                {
                    padding = new RectOffset(0, 0, 3, 0),
                    margin = new RectOffset(0, 0, 0, 0),
                    border = new RectOffset(0, 0, 0, 0),
                    fixedWidth = 0f,
                    fixedHeight = 0f,
                    stretchWidth = true,
                    fontSize = 11,
                    alignment = TextAnchor.MiddleLeft,
                    clipping = TextClipping.Clip,
                };
                // 注意：背景不能设成 null —— 这个 Unity 版本的 EditorGUI.TextField 会直接 NRE，
                // 所以给一张「全透明」贴图，让它有贴图可画但又什么都看不见
                var clearTex = LevelEditorSkin.RoundedTexture(new Color(0f, 0f, 0f, 0f), 1f);
                _styleSearchFlat.normal.background = clearTex;
                _styleSearchFlat.hover.background = clearTex;
                _styleSearchFlat.active.background = clearTex;
                _styleSearchFlat.focused.background = clearTex;
                _styleSearchFlat.normal.textColor = ColText;
                _styleSearchFlat.hover.textColor = ColText;
                _styleSearchFlat.active.textColor = ColText;
                _styleSearchFlat.focused.textColor = ColText;
                _styleSearch.onNormal.background = bg;
                _styleSearch.onHover.background = bg;
                _styleSearch.onActive.background = bg;
                _styleSearch.onFocused.background = bg;
                _styleSearch.normal.textColor = ColText;
                _styleSearch.focused.textColor = ColText;
                _styleSearch.hover.textColor = ColText;
            }
        }

        // ==================================================================
        //  顶部
        // ==================================================================

        /// <summary>顶栏/面板里的胶囊按钮：accent=true 用强调色实底（主操作），否则用深色底。</summary>
        private bool DrawPill(Rect r, string label, string tip, bool accent = false, bool disabled = false)
        {
            using (new EditorGUI.DisabledScope(disabled))
            {
                var content = new GUIContent(label, tip);
                return accent
                    ? LevelEditorSkin.Pill(r, content, _styleBtnText, Accent, AccentHover, AccentDeep, OnAccent, OnAccent, 8f)
                    : LevelEditorSkin.Pill(r, content, _styleBtnText, ColThumb, ColCardHover, ColPanel, ColText, ColText, 8f);
            }
        }

        private bool TopButton(string label, string tip, float width, bool accent = false, bool disabled = false)
        {
            var r = GUILayoutUtility.GetRect(width, 24, GUILayout.Width(width), GUILayout.Height(24));
            return DrawPill(r, label, tip, accent, disabled);
        }

        /// <summary>行内小图标按钮（↑ ↓ ×）：圆角深色底，悬停提亮。</summary>
        private bool MiniIconButton(Rect r, string glyph, string tip)
        {
            bool clicked = GUI.Button(r, new GUIContent("", tip), GUIStyle.none);
            if (Event.current.type == EventType.Repaint)
            {
                bool hover = r.Contains(Event.current.mousePosition);
                LevelEditorSkin.Fill(r, hover ? ColCardHover : ColThumb, 5f);
                LevelEditorSkin.Stroke(r, ColLine, 5f, 1f);

                var prev = _styleSegLabel.normal.textColor;
                _styleSegLabel.normal.textColor = hover ? ColText : ColTextDim;
                GUI.Label(r, glyph, _styleSegLabel);
                _styleSegLabel.normal.textColor = prev;
            }
            return clicked;
        }

        private void DrawTopBar()
        {
            var bar = GUILayoutUtility.GetRect(0, 36, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                LevelEditorSkin.Fill(bar, ColPanel, 0f);
                LevelEditorSkin.Fill(new Rect(bar.x, bar.yMax - 1, bar.width, 1), ColLine, 0f);
            }

            // 顶栏里的按钮全部用绝对矩形排（不用 GUILayout.BeginArea）：
            // 这个窗口里 BeginArea 内部的控件整块不渲染，顶栏会变成一条空带子；
            // 绝对排布还能保证右侧的开关永远贴右，窗口变窄时左边按钮不会被挤没。
            const float h = 24f;
            float y = bar.y + 6f;
            float x = bar.x + 10f;

            // ---- 场景下拉 ----
            var scenes = LevelEditorSceneUtil.AllScenes();
            string current = LevelEditorSceneUtil.CurrentScenePath();
            string label = string.IsNullOrEmpty(current) ? "（未打开场景）" : Path.GetFileNameWithoutExtension(current);
            int curIdx = LevelEditorSceneUtil.BuildIndexOf(current);

            var sceneRect = new Rect(x, y, 214f, h);
            x += 214f + 6f;
            if (DrawPill(sceneRect, $"{label}{(curIdx >= 0 ? "  [" + curIdx + "]" : "")}  ▾", "切换关卡"))
            {
                var menu = new GenericMenu();
                foreach (var p in scenes)
                {
                    string path = p;
                    bool isCur = path == current;
                    int idx = LevelEditorSceneUtil.BuildIndexOf(path);
                    string item = Path.GetFileNameWithoutExtension(path) +
                                  (idx >= 0 ? $"   [{idx}]" : "   （未入 Build）");
                    menu.AddItem(new GUIContent(item), isCur, () =>
                    {
                        LevelEditorSceneUtil.OpenLevel(path);
                        _templatePath = path;
                        Validate();
                    });
                }
                if (scenes.Count == 0) menu.AddDisabledItem(new GUIContent("Assets/Scenes 下没有场景"));
                menu.ShowAsContext();
            }

            var newRect = new Rect(x, y, 92f, h);
            x += 92f + 6f;
            if (DrawPill(newRect, "＋ 新建关卡", "建一个骨架关，或复制现有关卡"))
            {
                _showCreatePanel = !_showCreatePanel;
                _newLevelName = SuggestLevelName();
                _templatePath = LevelEditorSceneUtil.CurrentScenePath() ?? "";
            }

            bool noScene = string.IsNullOrEmpty(current);

            // 有未保存改动时「保存」变成强调色：一眼知道该按它，不用去猜
            bool dirty = !noScene && UnityEngine.SceneManagement.SceneManager.GetActiveScene().isDirty;
            var saveRect = new Rect(x, y, 56f, h);
            x += 56f + 4f;
            if (DrawPill(saveRect, dirty ? "保存 •" : "保存", dirty ? "有未保存改动，点一下存盘" : "保存当前场景", dirty, noScene))
            {
                Defer(() =>
                {
                    LevelEditorSceneUtil.SaveCurrent();
                    Validate();
                    Repaint();
                });
            }

            var playRect = new Rect(x, y, 96f, h);
            if (DrawPill(playRect, "▶  试玩本关", "不进主线链，直接从这一关开始跑", true, noScene))
                Defer(LevelEditorSceneUtil.PlayCurrent);

            // ---- 右侧：体检 + 吸附（贴右排）----
            var checkRect = new Rect(bar.xMax - 10f - 60f, y, 60f, h);
            var snapRect = new Rect(checkRect.x - 4f - 88f, y, 88f, h);

            // 吸附开关：开着时整颗胶囊变强调色，一眼能看出当前状态
            _snapToGrid = LevelEditorSkin.TogglePill(snapRect, "吸附格子", _snapToGrid, _styleBtnText,
                ColThumb, ColCardHover, ColLine, ColText, ColTextDim, Accent, 8f);

            // 体检按钮：有问题时用告警色描边，提醒「这里有活要干」
            bool hasIssue = _errorCount > 0 || _warnCount > 0;
            bool checkClicked = hasIssue
                ? LevelEditorSkin.Pill(checkRect, new GUIContent("体检", "重新检查这一关的结构"),
                    _styleBtnText, AccentSoft, AccentSoft, AccentSoft,
                    _errorCount > 0 ? Bad : Warn, _errorCount > 0 ? Bad : Warn, 8f)
                : DrawPill(checkRect, "体检", "重新检查这一关的结构");
            if (checkClicked) Validate();
        }

        /// <summary>
        /// 「待放置」提示条：点完左栏卡片后，窗口顶部立刻出现一条强调色带，明确说下一步是「去场景里点一下」。
        /// 之前这个状态只在底部小字和 Scene 里的幽灵预览能看到，策划经常点完卡片不知道要干什么、以为没反应。
        /// </summary>
        private void DrawPlacementBar()
        {
            var bar = GUILayoutUtility.GetRect(0, 30, GUILayout.ExpandWidth(true));
            var pending = LevelEditorPlacement.Pending;

            if (Event.current.type == EventType.Repaint)
            {
                LevelEditorSkin.Fill(bar, AccentSoft, 0f);
                LevelEditorSkin.Fill(new Rect(bar.x, bar.yMax - 1, bar.width, 1), Accent, 0f);
                LevelEditorSkin.Dot(new Rect(bar.x + 12f, bar.center.y - 3.5f, 7f, 7f), Accent);

                var prev = _styleRowName.normal.textColor;
                _styleRowName.normal.textColor = Pro ? AccentHover : AccentDeep;
                GUI.Label(new Rect(bar.x + 26f, bar.y + 5f, bar.width - 120f, 20f),
                    $"「{(pending != null ? pending.name : "?")}」待放置　→　在场景里点一下落地（Shift 连放 · Esc 取消）",
                    _styleRowName);
                _styleRowName.normal.textColor = prev;
            }

            var cancelRect = new Rect(bar.xMax - 10f - 52f, bar.y + 4f, 52f, 22f);
            if (DrawPill(cancelRect, "取消", "退出放置状态（Esc）"))
            {
                LevelEditorPlacement.Cancel();
                Repaint();
            }
        }

        // ---------------- 新建关卡 ----------------
        private void DrawCreatePanel()
        {
            EditorGUILayout.BeginVertical(LevelEditorSkin.Card(ColCard, 10f, 12));
            EditorGUILayout.LabelField("新建关卡", _styleSection);
            GUILayout.Space(2);

            DrawSegmented(new[] { "① 一键骨架关", "② 复制现有关卡" }, ref _createKind);

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("关卡名", _styleDim, GUILayout.Width(56));
            _newLevelName = EditorGUILayout.TextField(_newLevelName, _styleSearch, GUILayout.Height(24), GUILayout.ExpandWidth(true));
            EditorGUILayout.EndHorizontal();

            if (_createKind == 0)
            {
                DrawInfoCard(
                    "自动生成：相机 / 灯 / LevelLoader 转场 / SetCanvas 设置 / Player 玩家 / NextLevel 终点 / Grid + 地形瓦片地图。\n" +
                    "建完会自动打开，并把地形瓦片地图设为画笔目标，左边切到「地块画笔」直接开画。",
                    Accent, EditorGUIUtility.currentViewWidth - 70f);
            }
            else
            {
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField("以哪一关为模板", _styleDim, GUILayout.Width(110));
                _templatePath = EditorGUILayout.TextField(_templatePath, _styleSearch, GUILayout.Height(24));
                GUILayout.Space(4);
                if (TopButton("选…", "从关卡列表里挑一个当模板", 52))
                {
                    var menu = new GenericMenu();
                    foreach (var p in LevelEditorSceneUtil.AllScenes())
                    {
                        string path = p;
                        menu.AddItem(new GUIContent(Path.GetFileNameWithoutExtension(path)), _templatePath == path,
                            () => _templatePath = path);
                    }
                    menu.AddSeparator("");
                    menu.AddItem(new GUIContent("（浏览文件…）"), false, () =>
                    {
                        string picked = EditorUtility.OpenFilePanel("选一个 .unity 当模板", "Assets/Scenes", "unity");
                        if (!string.IsNullOrEmpty(picked))
                            _templatePath = picked.Replace('\\', '/').Replace(Application.dataPath.Replace("/Assets", "") + "/", "");
                    });
                    menu.ShowAsContext();
                }
                EditorGUILayout.EndHorizontal();
                DrawInfoCard("以现有关卡为模板 = 地形、灯光、装饰、机关整套复制过来。",
                    Accent, EditorGUIUtility.currentViewWidth - 70f);
            }

            var buildRect = GUILayoutUtility.GetRect(0, 22, GUILayout.ExpandWidth(true));
            _addNewToBuild = LevelEditorSkin.Switch(buildRect, "同时加入 Build Settings", _addNewToBuild,
                _styleSwitchText, ColThumb, Accent, Pro ? new Color(0.95f, 0.95f, 0.95f) : Color.white, ColText, ColLine);

            EditorGUILayout.BeginHorizontal();
            bool canCreate = !string.IsNullOrWhiteSpace(_newLevelName);
            if (TopButton("创建", "按上面的设置生成新关卡", 96, true, !canCreate))
            {
                // 先把要用的值抄下来，面板立刻收起；真正的建场景推到这一帧画完之后
                // （在 OnGUI 里直接 NewScene / Refresh 会把布局栈打断，后面 EndVertical 就报错）
                string dst = NewLevelTargetPath();
                int kind = _createKind;
                string tpl = _templatePath;
                bool addToBuild = _addNewToBuild;

                _showCreatePanel = false;
                Repaint();

                Defer(() =>
                {
                    bool ok;
                    if (kind == 0)
                    {
                        ok = LevelEditorSceneUtil.CreateSkeletonLevel(dst, addToBuild, out var terrain);
                        if (ok) AfterLevelCreated(terrain);
                    }
                    else
                    {
                        ok = LevelEditorSceneUtil.CreateLevel(tpl, dst, addToBuild);
                        if (ok) PickTilemapFromSelection();
                    }

                    if (ok) Validate();
                    Repaint();
                });
            }
            GUILayout.Space(6);
            if (TopButton("取消", "收起这个面板", 72))
                _showCreatePanel = false;
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.EndVertical();
            GUILayout.Space(4);
        }

        // ==================================================================
        //  左：资产库（缩略图卡片）
        // ==================================================================

        private void DrawLibraryColumn(float bodyY, float bodyH)
        {
            // 左栏固定宽：Width 只给下限，再加 MaxWidth 才不会被剩余空间撑胖
            EditorGUILayout.BeginVertical(GUILayout.Width(LeftWidth), GUILayout.MaxWidth(LeftWidth));

            // ---- 搜索 ----
            GUILayout.Space(6);
            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(TilePad);

            // 搜索框：底自己画（28px 圆角卡），原生输入框只负责文字与光标；
            // 空的时候铺一行占位提示，否则一条空灰条没人知道这是搜索框
            var fieldRect = GUILayoutUtility.GetRect(0f, 28f, GUILayout.Height(28f), GUILayout.ExpandWidth(true));
            const string searchControl = "LevelEditorSearchField";
            bool searchFocused = GUI.GetNameOfFocusedControl() == searchControl;

            if (Event.current.type == EventType.Repaint)
            {
                LevelEditorSkin.Fill(fieldRect, ColThumb, 8f);
                LevelEditorSkin.Stroke(fieldRect, !string.IsNullOrEmpty(_search) || searchFocused ? AccentDeep : ColLine, 8f, 1f);
            }

            GUI.SetNextControlName(searchControl);
            _search = EditorGUI.TextField(
                new Rect(fieldRect.x + 10f, fieldRect.y + 6f, fieldRect.width - 20f, 16f), _search, _styleSearchFlat);

            if (Event.current.type == EventType.Repaint && string.IsNullOrEmpty(_search) && !searchFocused)
                GUI.Label(new Rect(fieldRect.x + 11f, fieldRect.y + 5f, fieldRect.width - 22f, 18f),
                    "搜索机关 / 装饰 / 地块…", _styleDim);

            // 清空按钮：只有真的输了字才出现，否则右边永远挂一颗灰 ×，看着像坏掉的控件
            var clearRect = GUILayoutUtility.GetRect(24, 24, GUILayout.Width(24), GUILayout.Height(24));
            if (!string.IsNullOrEmpty(_search))
            {
                if (DrawPill(clearRect, "×", "清空搜索词")) _search = "";
            }

            GUILayout.Space(TilePad - 4);
            EditorGUILayout.EndHorizontal();
            GUILayout.Space(4);

            // ---- 分页：机关 / 美术装饰 / 地块 ----
            int libBefore = _libTab;
            var segRect = DrawSegmented(new[] { "机关道具", "美术装饰", "地块画笔" }, ref _libTab);
            if (_libTab != libBefore) _search = "";   // 换个页签，旧关键词往往把这一页全筛没
            GUILayout.Space(4);

            // 列表高度按主体区剩余高度算死：不给死高度的话，滚动视图会按内容撑开，
            // 把整行顶到几千像素高，体检面板和底栏就都被挤出窗口了
            // （bodyY + bodyH 是主体区底边的绝对 y，segRect.yMax + 4 是列表顶边）
            float listH = Mathf.Max(80f, bodyY + bodyH - (segRect.yMax + 4f) - 4f);
            _paletteScroll = EditorGUILayout.BeginScrollView(_paletteScroll,
                false, true, GUIStyle.none, _styleVScrollTrack, GUIStyle.none, GUILayout.Height(listH));

            // 内容固定比栏宽窄一截：竖滚动条出现后可视宽度会少 13px，
            // 内容如果刚好等于栏宽，就会溢出半格、底下冒出一条横向滚动条
            EditorGUILayout.BeginVertical(GUILayout.Width(LeftWidth - 16f));

            if (_libTab == 0) DrawPrefabLibrary();
            else if (_libTab == 1) DrawDecoLibrary();
            else DrawTileLibrary();

            GUILayout.Space(12);
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndScrollView();
            CoverScrollbarArrows(new Rect(segRect.x, segRect.yMax + 4f, LeftWidth, listH), true);

            EditorGUILayout.EndVertical();

            // 竖分隔线
            var lineRect = GUILayoutUtility.GetRect(1, 1, GUILayout.Width(1), GUILayout.ExpandHeight(true));
            if (Event.current.type == EventType.Repaint)
                EditorGUI.DrawRect(lineRect, ColLine);
        }

        /// <summary>
        /// 两三个互斥选项的分段按钮：一条圆角轨道，选中项是一颗强调色胶囊。
        /// 返回这一行占的矩形——调用方要拿它算下面内容的高度（不能用 GUILayoutUtility.GetLastRect()：
        /// 那个返回的是顶层组的最后一个矩形，在右栏里读到的是左栏那条 1px 分隔线）。
        /// </summary>
        private Rect DrawSegmented(string[] labels, ref int selected)
        {
            var row = GUILayoutUtility.GetRect(0, 30, GUILayout.ExpandWidth(true));
            const float pad = 3f;
            float inner = row.width - pad * 2f;
            float w = (inner - (labels.Length - 1) * 2f) / labels.Length;

            if (Event.current.type == EventType.Repaint)
                LevelEditorSkin.Fill(row, ColThumb, 9f);

            for (int i = 0; i < labels.Length; i++)
            {
                var r = new Rect(row.x + pad + i * (w + 2f), row.y + pad, w, row.height - pad * 2f);
                bool on = selected == i;
                bool hover = r.Contains(Event.current.mousePosition);

                if (Event.current.type == EventType.Repaint)
                {
                    if (on)
                    {
                        LevelEditorSkin.Shadow(r, 7f, 0.26f, 1f, 2f);
                        LevelEditorSkin.Fill(r, Accent, 7f);
                    }
                    else if (hover)
                    {
                        LevelEditorSkin.Fill(r, ColCardHover, 7f);
                    }
                }

                var prevSeg = _styleSegLabel.normal.textColor;
                _styleSegLabel.normal.textColor = on ? OnAccent : hover ? ColText : ColTextDim;
                GUI.Label(r, labels[i], _styleSegLabel);
                _styleSegLabel.normal.textColor = prevSeg;

                if (Event.current.type == EventType.MouseDown && Event.current.button == 0 && r.Contains(Event.current.mousePosition))
                {
                    selected = i;
                    GUI.changed = true;
                    Event.current.Use();
                }
            }

            GUILayout.Space(3);
            return row;
        }

        private void DrawPrefabLibrary()
        {
            var entries = LevelEditorPalette.Entries;
            string lastCat = null;
            int shown = 0;

            foreach (var e in entries)
            {
                if (!MatchesSearch(e)) continue;

                if (e.category != lastCat)
                {
                    if (lastCat != null) GUILayout.Space(10);
                    lastCat = e.category;
                    int count = 0;
                    foreach (var x in entries) if (x.category == lastCat && MatchesSearch(x)) count++;
                    DrawCategoryHeader(CatTitle(lastCat), count);
                }

                DrawMechanismPaletteRow(e);
                shown++;
            }

            if (shown == 0) DrawEmptyState("没有匹配「" + _search + "」的机关");
        }

        /// <summary>分组名改成策划能直接看懂的说法，别用「危险·交互」这种内部叫法。</summary>
        private static string CatTitle(string cat)
        {
            switch (cat)
            {
                case "必备": return "每关都必须有";
                case "角色": return "玩家";
                case "出口": return "出口 / 过关";
                case "机关": return "踏板机关（踩了会动别的东西）";
                case "平台": return "平台";
                case "危险": return "危险地块";
                case "特效": return "特效 / 彩蛋";
                case "整套": return "整套素材（点一下定位到 Project）";
                default: return cat;
            }
        }

        /// <summary>
        /// 机关道具的一行：中文名 + 一句「它是干什么的」。
        /// 原来用的是和装饰一样的网格大卡，但机关 prefab 的缩略图是 Unity 默认的蓝方块，
        /// 卡片上只有 LevelLoader / ButtonOnce 这种英文，策划看不出区别。
        /// </summary>
        private void DrawMechanismPaletteRow(PaletteEntry e)
        {
            const float h = 60f;
            var outer = GUILayoutUtility.GetRect(0, h, GUILayout.ExpandWidth(true));
            var r = new Rect(outer.x + TilePad, outer.y, outer.width - TilePad * 2f, h - 6f);

            bool pending = LevelEditorPlacement.Pending == e;
            bool hover = r.Contains(Event.current.mousePosition);
            bool isFolder = AssetDatabase.IsValidFolder(e.assetPath);
            bool exists = e.Exists || isFolder;

            if (Event.current.type == EventType.Repaint)
            {
                LevelEditorSkin.Fill(r, pending ? AccentSoft : hover ? ColCardHover : ColCard, 9f);
                LevelEditorSkin.Stroke(r, pending ? Accent : ColLine, 9f, pending ? 2f : 1f);

                // 左边一小块缩略图：prefab 上真有 sprite 就画 sprite，
                // 没有就退回中文首字——不要再落回 Unity 那个蓝方块，一堆蓝方块等于没有图
                float boxS = 40f;
                var img = new Rect(r.x + 8f, r.center.y - boxS * 0.5f, boxS, boxS);
                LevelEditorSkin.Fill(img, ColThumb, 6f);

                bool drew = false;
                if (!isFolder && !e.isSprite)
                    drew = DrawPrefabSprite(AssetDatabase.LoadAssetAtPath<GameObject>(e.CurrentPath), img, e.category);
                if (!drew)
                {
                    string label = e.DisplayName;
                    GUI.Label(img, new GUIContent(label.Length > 0 ? label.Substring(0, 1) : "?", e.tip), _stylePreviewChar);
                }
                if (!exists) LevelEditorSkin.Fill(img, new Color(0.6f, 0.1f, 0.1f, 0.35f), 6f);

                float textX = img.xMax + 9f;
                float textW = r.xMax - textX - 8f - (pending ? 56f : 0f);

                var prevName = _styleRowName.normal.textColor;
                _styleRowName.normal.textColor = ColText;
                DrawFitLabel(new Rect(textX, r.y + 6f, textW, 17f), new GUIContent(e.DisplayName, e.tip), _styleRowName);
                _styleRowName.normal.textColor = prevName;

                // 说明给两行：一句话被截成「…污染下一」比没有说明更让人困惑
                GUI.Label(new Rect(textX, r.y + 24f, textW, 28f), e.tip, _styleDescWrap);

                if (pending)
                {
                    var badge = new Rect(r.xMax - 52f, r.center.y - 9f, 46f, 18f);
                    LevelEditorSkin.Fill(badge, Accent, 9f);
                    GUI.Label(badge, "放置中", _styleKindChip);
                }

                // 整行都要有 tooltip（里面写的是原始 prefab 名，方便程序对账）
                GUI.Label(r, new GUIContent("", e.tip + "\n" + e.CurrentPath), GUIStyle.none);
            }

            if (Event.current.type == EventType.MouseDown && Event.current.button == 0 && hover)
            {
                OnTileClicked(e, pending);
                Event.current.Use();
            }
        }

        private void DrawDecoLibrary()
        {
            GUILayout.Space(2);
            EditorGUILayout.LabelField(
                "点卡片 → 场景里点一下。标 ×N 的是同族变体，每放一次换一张。", _styleDescDim);
            GUILayout.Space(4);
            DrawEntryLibrary(LevelEditorPalette.DecoEntries, "没有匹配「" + _search + "」的装饰");
        }

        /// <summary>机关 / 装饰共用的分类卡片列表。</summary>
        private void DrawEntryLibrary(List<PaletteEntry> entries, string emptyText)
        {
            string lastCat = null;
            var row = new List<PaletteEntry>();

            foreach (var e in entries)
            {
                if (!MatchesSearch(e)) continue;

                if (e.category != lastCat)
                {
                    if (row.Count > 0) { DrawTileRow(row); row.Clear(); }
                    if (lastCat != null) GUILayout.Space(8);
                    lastCat = e.category;
                    int count = 0;
                    foreach (var x in entries) if (x.category == lastCat && MatchesSearch(x)) count++;
                    DrawCategoryHeader(lastCat, count);
                }

                row.Add(e);
                if (row.Count == TileCols) { DrawTileRow(row); row.Clear(); }
            }

            if (row.Count > 0) DrawTileRow(row);

            if (lastCat == null) DrawEmptyState(emptyText);
        }

        private void DrawTileRow(List<PaletteEntry> row)
        {
            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(TilePad);

            foreach (var e in row)
                DrawPrefabTile(e);

            // 补齐空格，保证列对齐
            for (int i = row.Count; i < TileCols; i++)
                GUILayout.Space(TileW + TileGap);

            GUILayout.Space(TilePad - TileGap);
            EditorGUILayout.EndHorizontal();
            GUILayout.Space(TileGap);
        }

        private void DrawPrefabTile(PaletteEntry e)
        {
            bool pending = LevelEditorPlacement.Pending == e;
            var r = GUILayoutUtility.GetRect(TileW, TileH, GUILayout.Width(TileW), GUILayout.Height(TileH));

            bool hover = r.Contains(Event.current.mousePosition);
            bool isFolder = AssetDatabase.IsValidFolder(e.assetPath);
            bool exists = e.Exists || isFolder;

            if (Event.current.type == EventType.Repaint)
            {
                const float rad = 9f;
                if (pending) LevelEditorSkin.Shadow(r, rad, 0.36f, 2f, 4f);
                else if (hover) LevelEditorSkin.Shadow(r, rad, 0.22f, 1f, 2f);

                LevelEditorSkin.Fill(r, pending ? AccentSoft : hover ? ColCardHover : ColCard, rad);

                // 缩略图区：内嵌一块更深的圆角底，缩略图放上去有层次
                var img = new Rect(r.x + 6, r.y + 6, r.width - 12, r.height - 30);
                LevelEditorSkin.Fill(img, ColThumb, 6f);

                bool drew = false;
                if (e.isSprite)
                {
                    drew = DrawSpriteThumb(e.Sprite, img);
                }
                else if (!isFolder)
                {
                    drew = DrawPrefabSprite(AssetDatabase.LoadAssetAtPath<GameObject>(e.CurrentPath), img, e.category);
                }
                if (!drew)
                {
                    var tex = GetPreview(e, isFolder);
                    if (tex != null) GUI.DrawTexture(img, tex, ScaleMode.ScaleToFit, true);
                    else
                    {
                        GUI.Label(img, e.name.Length > 0 ? e.name.Substring(0, 1) : "?", _stylePreviewChar);
                    }
                }

                // 名称：同一族有多张时标个 ×N，一眼知道这一张代表一组
                var nameRect = new Rect(r.x + 4, r.yMax - 22, r.width - 8, 16);
                string shownName = e.DisplayName + (e.VariantCount > 1 ? "  ×" + e.VariantCount : "");
                DrawFitLabel(nameRect, new GUIContent(shownName, e.tip), _styleTileName);

                if (!exists)
                {
                    LevelEditorSkin.Fill(img, new Color(0.6f, 0.1f, 0.1f, 0.35f), 6f);
                    GUI.Label(new Rect(img.x, img.center.y - 8, img.width, 16), "缺失", _styleMissing);
                }

                if (pending)
                {
                    var badge = new Rect(r.xMax - 46, r.y + 4, 42, 16);
                    LevelEditorSkin.Fill(badge, Accent, 8f);
                    GUI.Label(badge, "放置中", _styleKindChip);
                }

                LevelEditorSkin.Stroke(r, pending ? Accent : ColLine, rad, pending ? 2f : 1f);

                // 让 tooltip 能在整块卡片上生效
                GUI.Label(r, new GUIContent("", e.tip), GUIStyle.none);
            }

            if (Event.current.type == EventType.MouseDown && Event.current.button == 0 && hover)
            {
                OnTileClicked(e, pending);
                Event.current.Use();
            }
        }

        private void OnTileClicked(PaletteEntry e, bool pending)
        {
            if (AssetDatabase.IsValidFolder(e.assetPath))
            {
                var folder = AssetDatabase.LoadAssetAtPath<Object>(e.assetPath);
                if (folder != null)
                {
                    EditorGUIUtility.PingObject(folder);
                    Selection.activeObject = folder;
                }
                Debug.Log($"[关卡编辑器]「{e.DisplayName}」是一个目录，已定位到 Project 窗口，里面的东西可以直接往场景里拖。");
            }
            else if (e.Exists)
            {
                LevelEditorPlacement.Pending = pending ? null : e;
                if (!pending && e.setup == PlacementSetup.Button)
                {
                    var sel = Selection.activeGameObject;
                    if (sel != null) Debug.Log($"[关卡编辑器] 已把「{sel.name}」记为待绑定墙，放下按钮后会自动绑上。");
                }

                // 放下机关后要立刻看到「距离 / 方向 / 速度」，所以强制切回机关参数页并回到顶部，
                // 否则策划停在「关卡设置」页时会觉得"点了卡片什么都没出来"
                if (!pending) _workTab = 0;
                _rightScroll = Vector2.zero;
            }
            else
            {
                Debug.LogWarning($"[关卡编辑器]「{e.DisplayName}」资产不存在：{e.CurrentPath}");
            }

            SceneView.RepaintAll();
            Repaint();
        }

        private void DrawCategoryHeader(string title, int count)
        {
            var r = GUILayoutUtility.GetRect(0, 26, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                LevelEditorSkin.Fill(new Rect(r.x + TilePad, r.y + 8, 3, 14), Accent, 1.5f);
                GUI.Label(new Rect(r.x + TilePad + 9, r.y + 4, r.width - 70, 18), title, _styleSection);

                // 数量做成一颗小胶囊，比裸数字更像「这一组有几样」
                var pill = new Rect(r.xMax - TilePad - 30, r.y + 5, 30, 16);
                LevelEditorSkin.Fill(pill, ColThumb, 8f);
                GUI.Label(pill, count.ToString(), _styleCatCount);
            }
        }

        private void DrawEmptyState(string text)
        {
            GUILayout.Space(24);
            var r = GUILayoutUtility.GetRect(0, 88, GUILayout.ExpandWidth(true));
            if (Event.current.type != EventType.Repaint) return;

            var card = new Rect(r.x + TilePad, r.y, r.width - TilePad * 2f, r.height);
            LevelEditorSkin.Fill(card, ColThumb, 10f);
            LevelEditorSkin.Stroke(card, ColLine, 10f, 1f);
            LevelEditorSkin.Dot(new Rect(card.center.x - 4, card.y + 18, 8, 8), ColTextDim);
            GUI.Label(new Rect(card.x + 14, card.y + 34, card.width - 28, card.height - 42), text, _styleEmpty);
        }

        // ---------------- 地块库 ----------------

        private void DrawTileLibrary()
        {
            // 当前目标失效（换过场景 / 域重载）时自动选回场景里的地形，省得每次手点
            if (_targetTilemap == null)
            {
                var active = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
                _targetTilemap = Object.FindObjectsByType<Tilemap>(FindObjectsSortMode.None)
                    .FirstOrDefault(tm => tm.gameObject.scene == active && tm.GetComponent<NextLevel>() == null);
            }

            // 做图流程 + 快捷新建：不用切去关卡设置页也能从零开始
            GUILayout.Space(2);
            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(TilePad);
            EditorGUILayout.LabelField("新关卡", GUILayout.Width(40));
            _newLevelName = EditorGUILayout.TextField(_newLevelName, _styleSearch, GUILayout.Height(24));
            GUILayout.Space(4);
            bool canQuick = !string.IsNullOrWhiteSpace(_newLevelName);
            if (TopButton("一键新建并开画", "生成骨架关（相机/灯/转场/画布/玩家/终点/地形）并直接进入画笔", 108, true, !canQuick))
                Defer(QuickCreateLevel);
            GUILayout.Space(TilePad);
            EditorGUILayout.EndHorizontal();
            GUILayout.Space(4);

            DrawInfoCard(
                "做图流程：① 输入名字点「一键新建并开画」 → ② 「染色」选章节色 → ③ 点下面卡片，Scene 里左键画 / 右键擦 → " +
                "④ 切「美术装饰」放草和背景、「机关道具」放按钮门平台 → ⑤ 右栏点「体检」查缺 → 完成（新关已自动进 Build Settings）",
                Accent, LeftCardW);

            // 画笔设置：画到哪 / 染色 / 两个开关，包成一张卡片，和下面的地块卡片视觉上分层
            GUILayout.Space(4);
            EditorGUILayout.BeginVertical(LevelEditorSkin.Card(ColCard, 10f, 10));

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("画到", GUILayout.Width(40));
            var scenes = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            string tmLabel = _targetTilemap != null ? _targetTilemap.name : "（未选）";

            var tmRect = GUILayoutUtility.GetRect(120, 24, GUILayout.ExpandWidth(true), GUILayout.Height(24));
            if (DrawPill(tmRect, tmLabel + "  ▾", "选择要画到哪个瓦片地图"))
            {
                var menu = new GenericMenu();
                int count = 0;
                foreach (var tm in Object.FindObjectsByType<Tilemap>(FindObjectsSortMode.None))
                {
                    if (tm.gameObject.scene != scenes) continue;
                    count++;
                    string name = tm.name == "Terrain" ? "Terrain（地形）" : tm.name;
                    menu.AddItem(new GUIContent(name), _targetTilemap == tm, () =>
                    {
                        _targetTilemap = tm;
                        Repaint();
                    });
                }
                if (count == 0) menu.AddDisabledItem(new GUIContent("当前场景没有 Tilemap，点「＋ 新建」"));
                menu.ShowAsContext();
            }

            GUILayout.Space(4);
            if (TopButton("＋ 新建", "自动建 Grid/Terrain 并设为绘制目标", 58))
            {
                Defer(() =>
                {
                    var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
                    _targetTilemap = LevelEditorSceneUtil.EnsureTerrainTilemap(scene);
                    if (_targetTilemap != null)
                    {
                        Selection.activeGameObject = _targetTilemap.gameObject;
                        LevelEditorSceneUtil.SaveCurrent();
                        Repaint();
                    }
                });
            }
            GUILayout.Space(4);
            if (TopButton("取选中", "把 Scene 里选中的 Tilemap 设为绘制目标", 58))
                PickTilemapFromSelection();
            EditorGUILayout.EndHorizontal();

            GUILayout.Space(6);
            DrawTileTintRow();
            GUILayout.Space(4);

            var brushRect = GUILayoutUtility.GetRect(0, 22, GUILayout.ExpandWidth(true));
            _brushMode = LevelEditorSkin.Switch(brushRect, "画笔模式（左键画 / 右键擦 / Esc 退出）", _brushMode,
                _styleSwitchText, ColThumb, Accent, Pro ? new Color(0.95f, 0.95f, 0.95f) : Color.white, ColText, ColLine);

            var smartRect = GUILayoutUtility.GetRect(0, 22, GUILayout.ExpandWidth(true));
            _onlySmartPieces = LevelEditorSkin.Switch(smartRect, "只显示整套自动拼接地块（关掉看全部变体）", _onlySmartPieces,
                _styleSwitchText, ColThumb, Accent, Pro ? new Color(0.95f, 0.95f, 0.95f) : Color.white, ColText, ColLine);

            EditorGUILayout.EndVertical();

            bool sceneHasTilemap = Object.FindObjectsByType<Tilemap>(FindObjectsSortMode.None)
                .Any(tm => tm.gameObject.scene == UnityEngine.SceneManagement.SceneManager.GetActiveScene());
            if (_targetTilemap == null && !sceneHasTilemap)
                DrawInfoCard("当前场景没有瓦片地图。点上面「＋ 新建」会自动建 Grid/Terrain 并选中。", Warn, LeftCardW);
            else if (_targetTilemap == null)
                DrawInfoCard("还没选绘制目标：点上面下拉选一个 Tilemap，或在 Scene 里选中后点「取选中」。", Warn, LeftCardW);
            if (_brushMode && (_brushTile == null || _targetTilemap == null))
                DrawInfoCard("先选一个地块和绘制目标。", Warn, LeftCardW);
            if (!string.IsNullOrEmpty(_smartFamily) && !SmartFamilyCapable(_smartFamily))
                DrawInfoCard("这一套地块没有完整的圆弧切图，自动拼接已跳过。", Warn, LeftCardW);

            GUILayout.Space(6);

            string lastCat = null;
            var row = new List<PaletteEntry>();

            foreach (var t in LevelEditorPalette.TileEntries)
            {
                if (!MatchesSearch(t)) continue;
                if (_onlySmartPieces && !t.smartPiece) continue;

                if (t.category != lastCat)
                {
                    if (row.Count > 0) { DrawTileRowTiles(row); row.Clear(); }
                    if (lastCat != null) GUILayout.Space(8);
                    lastCat = t.category;
                    DrawCategoryHeader(t.category, CountTilesIn(t.category));
                }

                row.Add(t);
                if (row.Count == TileCols) { DrawTileRowTiles(row); row.Clear(); }
            }

            if (row.Count > 0) DrawTileRowTiles(row);

            if (lastCat == null) DrawEmptyState("没有匹配「" + _search + "」的地块");
        }

        private int CountTilesIn(string cat)
        {
            int n = 0;
            foreach (var t in LevelEditorPalette.TileEntries)
                if (t.category == cat && MatchesSearch(t) && (!_onlySmartPieces || t.smartPiece)) n++;
            return n;
        }

        private void DrawTileRowTiles(List<PaletteEntry> row)
        {
            // 与 prefab 行同布局，点击行为不同
            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(TilePad);
            foreach (var t in row) DrawTileTile(t);
            for (int i = row.Count; i < TileCols; i++) GUILayout.Space(TileW + TileGap);
            GUILayout.Space(TilePad - TileGap);
            EditorGUILayout.EndHorizontal();
            GUILayout.Space(TileGap);
        }

        private void DrawTileTile(PaletteEntry t)
        {
            var r = GUILayoutUtility.GetRect(TileW, TileH, GUILayout.Width(TileW), GUILayout.Height(TileH));
            bool hover = r.Contains(Event.current.mousePosition);

            var obj = LoadCached(t.assetPath);
            bool on = _brushTile != null && (t.smartFamilyEntry
                ? SmartFamilyOf(_brushTile) == t.tileFamily
                : ReferenceEquals(_brushTile, obj as TileBase));

            if (Event.current.type == EventType.Repaint)
            {
                const float rad = 9f;
                if (on) LevelEditorSkin.Shadow(r, rad, 0.36f, 2f, 4f);
                else if (hover) LevelEditorSkin.Shadow(r, rad, 0.22f, 1f, 2f);

                LevelEditorSkin.Fill(r, on ? AccentSoft : hover ? ColCardHover : ColCard, rad);

                // 上半：三格拼接示意，每格是真实的一块砖（正方形，不拉伸）
                var img = new Rect(r.x + 6, r.y + 6, r.width - 12, r.height - 44);
                DrawTileAssembly(t, obj as TileBase, img);

                // 下半：第一行名字，第二行说明「自动拼接 + 家族名」或原始资产名
                string role = TileRoleName(t);
                string sub = t.smartFamilyEntry
                    ? t.tileFamily
                    : Path.GetFileNameWithoutExtension(t.assetPath);
                DrawFitLabel(new Rect(r.x + 4, r.yMax - 36, r.width - 8, 17), new GUIContent(role, t.tip), _styleTileName);
                DrawFitLabel(new Rect(r.x + 4, r.yMax - 19, r.width - 8, 14), new GUIContent(sub, t.tip), _styleTileSub);

                LevelEditorSkin.Stroke(r, on ? Accent : ColLine, rad, on ? 2f : 1f);
                GUI.Label(r, new GUIContent("", t.tip), GUIStyle.none);
            }

            if (Event.current.type == EventType.MouseDown && Event.current.button == 0 && hover)
            {
                _brushTile = obj as TileBase;
                _smartFamily = t.smartFamilyEntry ? t.tileFamily : null;
                if (_targetTilemap == null) PickTilemapFromSelection();
                _brushMode = _brushTile != null && _targetTilemap != null;
                SceneView.RepaintAll();
                Repaint();
                Event.current.Use();
            }
        }

        /// <summary>卡片第一行：整套砖显示家族名，单个变体显示原始语义名。</summary>
        private static string TileRoleName(PaletteEntry t)
        {
            if (t.smartFamilyEntry) return t.name;
            if (!t.smartPiece) return t.name;
            switch (t.tileSuffix)
            {
                case 0: return "左端  ◀";
                case 1: return "中段  ─";
                case 2: return "右端  ▶";
                case 10: return "单块  ◆";
                default: return t.name;
            }
        }

        /// <summary>
        /// 地块预览：把同家族的左端/中段/右端拼成一条三格示意，
        /// 当前这一块用高亮框标出。每格按 sprite 的 1:1 比例画，
        /// 颜色取当前 Tilemap 的颜色，避免白色剪影在深底上糊成一片。
        /// </summary>
        private void DrawTileAssembly(PaletteEntry entry, TileBase tile, Rect rect)
        {
            // 格子底：深色圆角底，方便看白色剪影的边界
            LevelEditorSkin.Fill(rect, ColThumb, 6f);
            LevelEditorSkin.Stroke(rect, ColLine, 6f, 1f);

            Color tint = TilePreviewTint();
            float gap = 3f;
            float cell = Mathf.Min((rect.width - gap * 4f) / 3f, rect.height - 10f);
            float y = rect.center.y - cell * 0.5f;
            float x0 = rect.center.x - cell * 1.5f - gap;

            TileBase[] strip = null;
            int active = 1;
            if (entry.smartPiece && !string.IsNullOrEmpty(entry.tileFamily))
            {
                strip = new[]
                {
                    LoadFamilyTile(entry.tileFamily, 0),
                    LoadFamilyTile(entry.tileFamily, 1),
                    LoadFamilyTile(entry.tileFamily, 2),
                };
                if (entry.tileSuffix == 0) active = 0;
                else if (entry.tileSuffix == 2) active = 2;
                else if (entry.tileSuffix == 10)
                {
                    // 单块只有一个，居中画，两侧留空
                    strip = null;
                }
            }

            if (strip != null && strip.All(s => s != null))
            {
                string[] marks = { "左", "中", "右" };
                for (int i = 0; i < 3; i++)
                {
                    var cellRect = new Rect(x0 + i * (cell + gap), y, cell, cell);
                    DrawTileCell(strip[i], cellRect, tint, i == active, !entry.smartFamilyEntry);
                    if (cell >= 22f)
                        GUI.Label(new Rect(cellRect.x, cellRect.yMax - 11, cellRect.width, 11), marks[i], _styleTileSub);
                }
            }
            else
            {
                // 单块 / 没有完整四件套的变体：只画一块，居中，保持 1:1
                var cellRect = new Rect(rect.center.x - cell * 0.5f, y, cell, cell);
                if (tile != null) DrawTileCell(tile, cellRect, tint, true);
            }
        }

        /// <summary>按家族名找 tile，走 LoadCached 缓存（预览每帧都画，不能反复 LoadAssetAtPath）。</summary>
        private TileBase LoadFamilyTile(string family, int suffix)
        {
            if (string.IsNullOrEmpty(family)) return null;
            string path = LevelEditorPalette.FindTilePath(family + "_" + suffix);
            return string.IsNullOrEmpty(path) ? null : LoadCached(path) as TileBase;
        }

        /// <summary>预览染色：优先取当前绘制目标 Tilemap 的颜色，退而取章节兜底色。</summary>
        private Color TilePreviewTint()
        {
            if (_targetTilemap != null && _targetTilemap.color.a > 0.01f && _targetTilemap.color != Color.white)
            {
                // 关卡里的砖块颜色通常偏深（戈壁棕 / 雨林青绿），直接拿来画缩略图
                // 会和深底糊在一起。这里抬到中等亮度，只保留色相，圆角才看得清。
                Color c = _targetTilemap.color;
                float max = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
                if (max > 0.001f) return new Color(c.r / max, c.g / max, c.b / max, 1f) * 0.82f;
            }
            string cat = "";
            foreach (var e in LevelEditorPalette.TileEntries)
                if (e.assetPath == AssetDatabase.GetAssetPath(_brushTile)) { cat = e.category; break; }
            return ChapterTint(cat);
        }

        private static void DrawTileCell(TileBase tile, Rect rect, Color tint, bool highlight, bool dimNeighbors = true)
        {
            LevelEditorSkin.Fill(rect, highlight ? new Color(tint.r, tint.g, tint.b, 0.16f)
                : new Color(Pro ? 0f : 1f, Pro ? 0f : 1f, Pro ? 0f : 1f, 0.05f), 4f);
            LevelEditorSkin.Stroke(rect, highlight ? Accent : ColLine, 4f, 1f);

            var sprite = tile as Tile;
            if (sprite == null || sprite.sprite == null) return;
            var old = GUI.color;
            if (!highlight && dimNeighbors) GUI.color = new Color(old.r, old.g, old.b, old.a * 0.42f);
            DrawSpriteRect(sprite.sprite, rect, tint);
            GUI.color = old;
        }

        /// <summary>从 newbrick_01_5 这样的名字里取家族名 newbrick_01。</summary>
        private static string SmartFamilyOf(TileBase tile)
        {
            var t = tile as Tile;
            if (t == null) return null;
            string n = t.name;
            int i = n.LastIndexOf('_');
            if (i <= 0 || i >= n.Length - 1) return null;
            for (int k = i + 1; k < n.Length; k++)
                if (!char.IsDigit(n[k])) return null;
            return n.Substring(0, i);
        }

        private bool SmartFamilyCapable(string family)
        {
            return LoadFamilyTile(family, 0) != null && LoadFamilyTile(family, 1) != null
                && LoadFamilyTile(family, 2) != null && LoadFamilyTile(family, 10) != null;
        }

        /// <summary>
        /// 左右自动拼接：单块=顶部圆弧(10)，左端=0，右端=2，中间=1。
        /// 索引和美术图集里的圆角切图一一对应，不新建任何资产。
        /// </summary>
        private TileBase SmartTileFor(Vector3Int cell)
        {
            if (_targetTilemap == null || string.IsNullOrEmpty(_smartFamily)) return null;

            bool left = IsSmartNeighbor(cell + Vector3Int.left);
            bool right = IsSmartNeighbor(cell + Vector3Int.right);
            int suffix;
            if (!left && !right) suffix = 10;
            else if (left && !right) suffix = 2;
            else if (!left && right) suffix = 0;
            else suffix = 1;
            return LoadFamilyTile(_smartFamily, suffix);
        }

        private bool IsSmartNeighbor(Vector3Int cell)
        {
            if (_targetTilemap == null) return false;
            var t = _targetTilemap.GetTile(cell) as Tile;
            return t != null && SmartFamilyOf(t) == _smartFamily;
        }

        private void RefreshSmartNeighbors(Vector3Int cell)
        {
            if (_targetTilemap == null || string.IsNullOrEmpty(_smartFamily)) return;
            Undo.RecordObject(_targetTilemap, "自动拼接邻居");
            var neighbors = new[] { cell + Vector3Int.left, cell + Vector3Int.right };
            foreach (var n in neighbors)
            {
                var t = _targetTilemap.GetTile(n) as Tile;
                if (t == null || SmartFamilyOf(t) != _smartFamily) continue;
                var want = SmartTileFor(n);
                if (want != null && want != t) _targetTilemap.SetTile(n, want);
            }
        }

        /// <summary>
        /// 染色行：新砖是白色剪影，真正的颜色来自瓦片地图的 Tilemap.color。
        /// 这里直接改目标 Tilemap 的颜色，并提供戈壁/池塘/雨林章节预设
        /// （预设色同样从各章装饰资产平均得出，和现有关卡的用法一致）。
        /// </summary>
        private void DrawTileTintRow()
        {
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label("染色", _styleSection, GUILayout.Width(40));

            if (_targetTilemap == null)
            {
                GUILayout.Label("先在上面选一个瓦片地图，再在这里染色", EditorStyles.miniLabel);
                GUILayout.FlexibleSpace();
                EditorGUILayout.EndHorizontal();
                return;
            }

            var cur = _targetTilemap.color;
            var picked = EditorGUILayout.ColorField(new GUIContent("当前"), cur, GUILayout.Width(70), GUILayout.Height(16));
            if (picked != cur)
            {
                Undo.RecordObject(_targetTilemap, "染地块色");
                _targetTilemap.color = picked;
                EditorUtility.SetDirty(_targetTilemap);
                SceneView.RepaintAll();
            }

            GUILayout.Space(6);
            GUILayout.Label("章节色", EditorStyles.miniLabel, GUILayout.Width(40));

            // 章节色做成色块（里面压一个字），比一排灰按钮更能看出「这是颜色」
            foreach (var kv in ChapterPresetColors())
            {
                var sw = GUILayoutUtility.GetRect(26, 20, GUILayout.Width(26), GUILayout.Height(20));
                bool clicked = GUI.Button(sw, new GUIContent("", "把当前瓦片地图染成「" + kv.Key + "」章配色"), GUIStyle.none);
                if (Event.current.type == EventType.Repaint)
                {
                    bool isCur = ColorsClose(cur, kv.Value);
                    LevelEditorSkin.Fill(sw, kv.Value, 6f);
                    LevelEditorSkin.Stroke(sw, isCur ? Accent : ColLine, 6f, isCur ? 2f : 1f);

                    var prev = _styleSwatchText.normal.textColor;
                    _styleSwatchText.normal.textColor = Luminance(kv.Value) > 0.55f
                        ? new Color(0.1f, 0.1f, 0.1f) : new Color(0.96f, 0.96f, 0.96f);
                    GUI.Label(sw, kv.Key.Substring(0, 1), _styleSwatchText);
                    _styleSwatchText.normal.textColor = prev;
                }
                GUILayout.Space(3);
                if (clicked) ApplyTileTint(kv.Value);
            }

            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
        }

        private static bool ColorsClose(Color a, Color b)
        {
            return Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b) < 0.02f;
        }

        private static float Luminance(Color c) => 0.299f * c.r + 0.587f * c.g + 0.114f * c.b;

        private static List<KeyValuePair<string, Color>> ChapterPresetColors()
        {
            return new List<KeyValuePair<string, Color>>
            {
                new KeyValuePair<string, Color>("戈壁", ChapterTint("Gobi")),
                new KeyValuePair<string, Color>("池塘", ChapterTint("Pond")),
                new KeyValuePair<string, Color>("雨林", ChapterTint("Rainforest")),
                new KeyValuePair<string, Color>("白", Color.white),
            };
        }

        private void ApplyTileTint(Color c)
        {
            if (_targetTilemap == null) PickTilemapFromSelection();
            if (_targetTilemap == null) return;
            Undo.RecordObject(_targetTilemap, "染地块色");
            _targetTilemap.color = c;
            EditorUtility.SetDirty(_targetTilemap);
            SceneView.RepaintAll();
            Repaint();
        }

        /// <summary>新关卡落盘路径：跟当前场景同目录（没有就放 Assets/Scenes 根）。</summary>
        /// <summary>新建关卡时给个建议名：取现有 4 位数字关号的最大值 +1（9101 → 9102），省得每次想命名。</summary>
        private static string SuggestLevelName()
        {
            int max = 0;
            bool any = false;
            foreach (var p in LevelEditorSceneUtil.AllScenes())
            {
                string n = Path.GetFileNameWithoutExtension(p);
                if (n.Length == 4 && int.TryParse(n, out int v))
                {
                    any = true;
                    if (v > max) max = v;
                }
            }
            return any ? (max + 1).ToString() : "9001";
        }

        private string NewLevelTargetPath()
        {
            string clean = _newLevelName.Trim();
            string dir = string.IsNullOrEmpty(LevelEditorSceneUtil.CurrentScenePath())
                ? LevelEditorSceneUtil.LevelRoot
                : Path.GetDirectoryName(LevelEditorSceneUtil.CurrentScenePath()).Replace('\\', '/');
            return $"{dir}/{clean}.unity";
        }

        /// <summary>地块页快捷新建：骨架关（相机/灯/转场/画布/玩家/终点/地形）建好直接开画笔。</summary>
        private void QuickCreateLevel()
        {
            if (!LevelEditorSceneUtil.CreateSkeletonLevel(NewLevelTargetPath(), true, out var terrain)) return;
            AfterLevelCreated(terrain);
        }

        /// <summary>新关卡就绪后的公共收尾：目标切到地形、默认选好方砖画笔、直接进入画笔模式。</summary>
        private void AfterLevelCreated(Tilemap terrain)
        {
            _targetTilemap = terrain;
            _libTab = 2;
            PickDefaultBrush();
            _brushMode = _brushTile != null && _targetTilemap != null;
            if (terrain != null) Selection.activeGameObject = terrain.gameObject;
            _showCreatePanel = false;
            Validate();
            SceneView.RepaintAll();
            Repaint();
        }

        /// <summary>默认画笔：第一套自动拼接地块（方砖01）。</summary>
        private void PickDefaultBrush()
        {
            foreach (var t in LevelEditorPalette.TileEntries)
            {
                if (!t.smartFamilyEntry) continue;
                _brushTile = AssetDatabase.LoadAssetAtPath<TileBase>(t.assetPath);
                _smartFamily = _brushTile != null ? t.tileFamily : null;
                return;
            }
            _brushTile = null;
            _smartFamily = null;
        }

        private void PickTilemapFromSelection()
        {
            var go = Selection.activeGameObject;
            if (go != null)
            {
                var tm = go.GetComponent<Tilemap>() ?? go.GetComponentInParent<Tilemap>();
                if (tm != null)
                {
                    _targetTilemap = tm;
                    return;
                }
            }

            // 兜底：选第一个不带 NextLevel 的 Tilemap（终点门自带的不能当地形）
            foreach (var tm in Object.FindObjectsByType<Tilemap>(FindObjectsSortMode.None))
            {
                if (tm.GetComponent<NextLevel>() != null) continue;
                _targetTilemap = tm;
                return;
            }
        }

        // ---------------- 缩略图 ----------------

        private Object LoadCached(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (_assetCache.TryGetValue(path, out var cached) && cached != null) return cached;

            var obj = AssetDatabase.LoadAssetAtPath<Object>(path);
            _assetCache[path] = obj;
            return obj;
        }

        /// <summary>画一张散装 sprite 的缩略图（整张图，不需要裁 UV）。</summary>
        private static bool DrawSpriteThumb(Sprite sprite, Rect rect)
        {
            if (sprite == null || sprite.texture == null) return false;
            DrawSpriteRect(sprite, rect, Color.white);
            return true;
        }

        private struct PrefabSpritePart
        {
            public Sprite Sprite;
            public Color Tint;
            public Bounds Bounds;
            public int Order;
        }

        private static bool IsNearWhite(Color c)
        {
            return c.a > 0.95f && c.r > 0.95f && c.g > 0.95f && c.b > 0.95f;
        }

        /// <summary>
        /// 从同一章节已有装饰的 SpriteRenderer.color 里取平均色，作为白色剪影的兜底染色。
        /// 戈壁=棕黄、池塘=青绿、雨林=深绿，全部来自工程现有资产，不写死色值。
        /// </summary>
        private static Color ChapterTint(string category)
        {
            if (string.IsNullOrEmpty(category)) return Color.white;

            string key = category.Contains("Rainforest") ? "Rainforest"
                : category.Contains("Pond") ? "Pond"
                : category.Contains("Gobi") ? "Gobi"
                : category;

            Color cached;
            if (_chapterTintCache.TryGetValue(key, out cached)) return cached;

            float r = 0f, g = 0f, b = 0f;
            int n = 0;
            foreach (var e in LevelEditorPalette.DecoEntries)
            {
                if (e.isSprite || !e.category.Contains(key)) continue;
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(e.assetPath);
                if (go == null) continue;
                foreach (var sr in go.GetComponentsInChildren<SpriteRenderer>(true))
                {
                    if (sr.sprite == null || IsNearWhite(sr.color)) continue;
                    r += sr.color.r; g += sr.color.g; b += sr.color.b; n++;
                }
            }

            var tint = n > 0 ? new Color(r / n, g / n, b / n, 1f) : Color.white;
            _chapterTintCache[key] = tint;
            return tint;
        }

        /// <summary>
        /// 从 prefab 根/子物体的 SpriteRenderer 画缩略图。
        /// 注意装饰 prefab（尤其草）很多是白色剪影贴图，真实颜色来自 SpriteRenderer.color，
        /// 所以这里必须把 tint 乘进 GUI.color，否则卡片里看到的是一团白。
        /// 同时按子物体的实际 bounds 拼合整株植物，而不是只画第一张 sprite。
        /// </summary>
        private static bool DrawPrefabSprite(GameObject prefab, Rect rect, string category = null)
        {
            if (prefab == null) return false;

            var chapterTint = ChapterTint(category);
            var parts = new List<PrefabSpritePart>();
            foreach (var sr in prefab.GetComponentsInChildren<SpriteRenderer>(true))
            {
                if (!sr.enabled || sr.sprite == null || sr.sprite.texture == null) continue;

                // prefab 自己写了颜色就用自己的；纯白剪影才退回章节代表色。
                var tint = IsNearWhite(sr.color) ? chapterTint : sr.color;
                if (sr.sharedMaterial != null && sr.sharedMaterial.HasProperty("_Color"))
                    tint *= sr.sharedMaterial.color;

                parts.Add(new PrefabSpritePart
                {
                    Sprite = sr.sprite,
                    Tint = tint,
                    Bounds = TransformSpriteRect(sr.sprite, sr.transform.localToWorldMatrix),
                    Order = sr.sortingOrder
                });
            }

            if (parts.Count == 0) return false;

            float minX = parts[0].Bounds.min.x, maxX = parts[0].Bounds.max.x;
            float minY = parts[0].Bounds.min.y, maxY = parts[0].Bounds.max.y;
            for (int i = 1; i < parts.Count; i++)
            {
                var b = parts[i].Bounds;
                minX = Mathf.Min(minX, b.min.x);
                minY = Mathf.Min(minY, b.min.y);
                maxX = Mathf.Max(maxX, b.max.x);
                maxY = Mathf.Max(maxY, b.max.y);
            }

            float unionW = Mathf.Max(0.0001f, maxX - minX);
            float unionH = Mathf.Max(0.0001f, maxY - minY);
            float scale = Mathf.Min(rect.width / unionW, rect.height / unionH);
            float cx = (minX + maxX) * 0.5f;
            float cy = (minY + maxY) * 0.5f;

            var oldColor = GUI.color;
            foreach (var part in parts.OrderBy(p => p.Order))
            {
                var tex = part.Sprite.texture;
                var uv = part.Sprite.textureRect;
                float w = tex.width > 0 ? tex.width : 1f;
                float h = tex.height > 0 ? tex.height : 1f;
                var texCoords = new Rect(uv.x / w, uv.y / h, uv.width / w, uv.height / h);

                var b = part.Bounds;
                float x = rect.center.x + (b.min.x - cx) * scale;
                float y = rect.center.y - (b.max.y - cy) * scale;
                var draw = new Rect(x, y, Mathf.Max(1f, b.size.x * scale), Mathf.Max(1f, b.size.y * scale));

                GUI.color = oldColor * part.Tint;
                GUI.DrawTextureWithTexCoords(draw, tex, texCoords, true);
            }
            GUI.color = oldColor;
            return true;
        }

        /// <summary>
        /// 用 textureRect + pivot + pixelsPerUnit 算 sprite 的真实占位，而不是用 sprite.bounds。
        /// 有些草的 sprite 带了自定义轮廓/物理形状，bounds 会比实际贴图小，
        /// 用它拼缩略图会把叶片裁掉。
        /// </summary>
        private static Bounds TransformSpriteRect(Sprite sprite, Matrix4x4 matrix)
        {
            float ppu = Mathf.Max(0.0001f, sprite.pixelsPerUnit);
            var r = sprite.textureRect;
            var pivot = sprite.pivot;
            var min = new Vector3((r.x - pivot.x) / ppu, (r.y - pivot.y) / ppu, 0f);
            var max = new Vector3((r.x + r.width - pivot.x) / ppu, (r.y + r.height - pivot.y) / ppu, 0f);
            return TransformBounds(new Bounds((min + max) * 0.5f, max - min), matrix);
        }

        private static Bounds TransformBounds(Bounds bounds, Matrix4x4 matrix)
        {
            var min = bounds.min;
            var max = bounds.max;
            var corners = new[]
            {
                new Vector3(min.x, min.y, min.z), new Vector3(max.x, min.y, min.z),
                new Vector3(min.x, max.y, min.z), new Vector3(max.x, max.y, min.z),
                new Vector3(min.x, min.y, max.z), new Vector3(max.x, min.y, max.z),
                new Vector3(min.x, max.y, max.z), new Vector3(max.x, max.y, max.z)
            };

            var p = matrix.MultiplyPoint3x4(corners[0]);
            float x0 = p.x, y0 = p.y, z0 = p.z;
            float x1 = p.x, y1 = p.y, z1 = p.z;
            for (int i = 1; i < corners.Length; i++)
            {
                p = matrix.MultiplyPoint3x4(corners[i]);
                x0 = Mathf.Min(x0, p.x); y0 = Mathf.Min(y0, p.y); z0 = Mathf.Min(z0, p.z);
                x1 = Mathf.Max(x1, p.x); y1 = Mathf.Max(y1, p.y); z1 = Mathf.Max(z1, p.z);
            }
            return new Bounds(new Vector3((x0 + x1) * 0.5f, (y0 + y1) * 0.5f, (z0 + z1) * 0.5f),
                              new Vector3(Mathf.Max(0.0001f, x1 - x0), Mathf.Max(0.0001f, y1 - y0), Mathf.Max(0.0001f, z1 - z0)));
        }

        private static void DrawSpriteRect(Sprite sprite, Rect rect, Color tint)
        {
            if (sprite == null || sprite.texture == null) return;

            var tex = sprite.texture;
            Rect uv = sprite.textureRect;
            float w = tex.width > 0 ? tex.width : 1f;
            float h = tex.height > 0 ? tex.height : 1f;
            // textureRect 的 y 与 UV 的 v 同向（都从下往上），不要翻转
            var texCoords = new Rect(uv.x / w, uv.y / h, uv.width / w, uv.height / h);

            float aspect = uv.width > 0 && uv.height > 0 ? uv.width / uv.height : 1f;
            float drawW = rect.width, drawH = rect.height;
            if (aspect > 1f) drawH = drawW / aspect;
            else drawW = drawH * aspect;
            var draw = new Rect(rect.center.x - drawW * 0.5f, rect.center.y - drawH * 0.5f, drawW, drawH);

            var oldColor = GUI.color;
            GUI.color = oldColor * tint;
            GUI.DrawTextureWithTexCoords(draw, tex, texCoords, true);
            GUI.color = oldColor;
        }

        /// <summary>
        /// 用 Tile 的 sprite 真实像素画缩略图。Tile 的 sprite 通常在图集里
        /// （newbrick 是 512x1024 图集），必须按 textureRect 算 UV 裁出那一格，
        /// 否则 AssetPreview 只会给紫色的默认 Tile 图标。
        /// 注意 textureRect 的 y 与 UV 的 v 同为「从下往上」，不要再翻转，
        /// 否则会取到对称位置的错误图块（画面像被切掉一半）。
        /// 返回 true 表示已经画好，调用方不要再画兜底图标。
        /// </summary>
        private static bool DrawTileSprite(TileBase tile, Rect rect)
        {
            return DrawTileSprite(tile, rect, Color.white);
        }

        private static bool DrawTileSprite(TileBase tile, Rect rect, Color tint)
        {
            Sprite sprite = null;
            var concrete = tile as Tile;
            if (concrete != null) sprite = concrete.sprite;
            if (sprite == null || sprite.texture == null) return false;
            DrawSpriteRect(sprite, rect, tint);
            return true;
        }

        private Texture2D GetPreview(PaletteEntry e, bool isFolder)
        {
            var obj = LoadCached(e.CurrentPath);
            if (obj == null) return null;

            if (isFolder) return AssetPreview.GetMiniThumbnail(obj);

            var tex = AssetPreview.GetAssetPreview(obj);
            if (tex != null) return tex;

            if (AssetPreview.IsLoadingAssetPreview(obj.GetInstanceID()))
            {
                _previewLoading = true;
                return AssetPreview.GetMiniThumbnail(obj);
            }

            return AssetPreview.GetMiniThumbnail(obj);
        }

        private bool MatchesSearch(PaletteEntry e)
        {
            if (string.IsNullOrWhiteSpace(_search)) return true;
            string q = _search.Trim().ToLower();
            if (e.name.ToLower().Contains(q) || e.category.ToLower().Contains(q)) return true;
            // 机关卡片显示中文名，也要能用中文搜（按钮 / 出口 / 岩浆）
            if (!string.IsNullOrEmpty(e.label) && e.label.ToLower().Contains(q)) return true;
            // 地块按家族合并显示中文名，仍允许按原始家族名/文件名搜（newbrick_01）
            if (!string.IsNullOrEmpty(e.tileFamily) && e.tileFamily.ToLower().Contains(q)) return true;
            // 地块现在显示中文名，仍要允许按原始文件名搜（newbrick_01_0）
            return !string.IsNullOrEmpty(e.CurrentPath)
                && Path.GetFileNameWithoutExtension(e.CurrentPath).ToLower().Contains(q);
        }

        // ==================================================================
        //  右：工作区
        // ==================================================================

        private void DrawWorkColumn(float bodyY, float bodyH)
        {
            // 右栏把窗口剩下的宽度吃满：实测 ExpandWidth 在这种横向组里不会拉伸，右栏会缩成最小宽度、
            // 右侧留一大片空白，所以直接给死宽度（ViewW 已经是逻辑单位，不需要再除 pixelsPerPoint）
            float rightW = Mathf.Max(RightMinWidth, ViewW - LeftWidth - 9f);
            EditorGUILayout.BeginVertical(GUILayout.Width(rightW), GUILayout.MaxWidth(rightW));

            GUILayout.Space(4);
            var segRect = DrawSegmented(new[] { "机关参数", "关卡设置" }, ref _workTab);   // 这一行的 x / 宽度就是整栏的 x / 宽度
            GUILayout.Space(4);

            // 体检面板钉在主体区底部（绝对矩形），滚动区吃掉中间剩下的高度：
            // 之前面板排在 GUILayout 流里，内容一长就被顶到窗口外、最后一条被底栏盖掉。
            float issueH = Mathf.Clamp(ViewH * 0.28f, 110f, 200f);
            const float issueHeaderH = 26f;
            float panelH = 6f + issueHeaderH + issueH + 12f;   // 上留白 6 + 标题 26 + 列表 + 内边距 12
            float bodyBottom = bodyY + bodyH;
            float listTop = segRect.yMax + 4f;
            float listH = Mathf.Max(80f, bodyBottom - listTop - panelH - 4f);

            _rightScroll = EditorGUILayout.BeginScrollView(_rightScroll,
                false, true, GUIStyle.none, _styleVScrollTrack, GUIStyle.none, GUILayout.Height(listH));
            if (_workTab == 0) DrawMechanismPanel();
            else DrawBuildSettingsPanel();
            EditorGUILayout.EndScrollView();
            CoverScrollbarArrows(new Rect(segRect.x, listTop, segRect.width, listH), false);

            EditorGUILayout.EndVertical();

            DrawIssueBox(new Rect(segRect.x, bodyBottom - panelH, segRect.width, panelH), issueHeaderH);
        }

        // ---------------- 机关面板（核心） ----------------

        private void DrawMechanismPanel()
        {
            var sel = Selection.activeGameObject;
            var mb = sel != null ? FindMechanismComponent(sel) : null;
            var info = mb != null ? MechanismInfo.From(mb) : null;

            if (sel == null)
            {
                DrawQuickGuide();
                GUILayout.Space(8);
                DrawMechanismBrowser("点下面任意一行就能调它的距离、方向、速度。");
                return;
            }

            if (info == null)
            {
                var owner = FindButtonOwning(sel);
                if (owner != null)
                {
                    DrawEmptyCard("这是一扇被控制的门",
                        $"它由「{owner.name}」控制。选中那个按钮就能调它的移动距离。");

                    if (TopButton("选中那个按钮", "跳到控制这扇门的按钮上", 132, true))
                    {
                        Selection.activeGameObject = owner.gameObject;
                        _rightScroll = Vector2.zero;
                    }

                    GUILayout.Space(8);
                    DrawMechanismBrowser("也可以直接从下面挑一个机关。");
                    return;
                }

                DrawEmptyCard(sel.name,
                    "这个物体不是机关。机关指的是：按钮（Button_once / Hold / Multi）、移动平台（AutoMoving）。");

                GUILayout.Space(8);
                DrawMechanismBrowser("本关已有的机关都在下面，点一行就切过去。");
                return;
            }

            // ---- 标题条 ----
            DrawMechanismHeader(info);

            GUILayout.Space(6);

            // ---- Button 系列：先绑被移动物体 ----
            if (info.kind == MechanismKind.ButtonOnce || info.kind == MechanismKind.ButtonHold)
            {
                EditorGUILayout.BeginVertical(LevelEditorSkin.Card(ColCard, 10f, 12));
                var so = new SerializedObject(info.comp);
                var pWall = so.FindProperty("wall0");
                if (pWall != null)
                {
                    EditorGUI.BeginChangeCheck();
                    var newWall = (GameObject)EditorGUILayout.ObjectField("被移动的东西（门 / 墙）",
                        pWall.objectReferenceValue, typeof(GameObject), true);
                    if (EditorGUI.EndChangeCheck())
                    {
                        pWall.objectReferenceValue = newWall;
                        so.ApplyModifiedProperties();
                        PrefabUtility.RecordPrefabInstancePropertyModifications(info.comp);
                        info = MechanismInfo.From(info.comp);
                    }
                }

                if (info.mover == null)
                {
                    GUILayout.Space(4);
                    DrawInfoCard("把要移动的那堵墙拖进来。", Warn);
                }
                EditorGUILayout.EndVertical();
                GUILayout.Space(8);
            }

            if (!info.HasTarget)
            {
                DrawInfoCard("还没有终点。点下面按钮一键生成，然后拖滑杆调距离。", Warn);
                if (TopButton("生成终点（默认向右 4 格）", "在机关上生成一个终点标记", 220, true))
                {
                    if (info.CreateTarget()) Validate();
                }
            }
            else
            {
                DrawDistanceBlock(info);
                GUILayout.Space(8);
                DrawSpeedBlock(info);   // 「一次性」开关放在速度卡片里
            }

            DrawMultiPedals(info);

            GUILayout.Space(10);
            DrawMechanismFooter(info);
        }

        // ---------------- 本关机关清单（不用去 Hierarchy 翻） ----------------

        /// <summary>场景里所有可识别的机关。0.3 秒缓存，避免每次重绘都扫一遍层级。</summary>
        private List<MechanismInfo> CollectMechanisms()
        {
            if (_mechCache != null && EditorApplication.timeSinceStartup - _mechCacheTime < 0.3) return _mechCache;

            var list = new List<MechanismInfo>();
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            if (scene.IsValid())
            {
                foreach (var root in scene.GetRootGameObjects())
                {
                    if (root == null) continue;
                    foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
                    {
                        var info = MechanismInfo.From(mb);
                        if (info != null) list.Add(info);
                    }
                }
            }

            _mechCache = list;
            _mechCacheTime = EditorApplication.timeSinceStartup;
            return list;
        }

        private static string ShortKind(MechanismKind k)
        {
            switch (k)
            {
                case MechanismKind.AutoMoving: return "移动平台";
                case MechanismKind.ButtonOnce: return "一次性";
                case MechanismKind.ButtonHold: return "踩住";
                case MechanismKind.ButtonMulti: return "多踏板";
                default: return "机关";
            }
        }

        private void DrawMechanismBrowser(string hint)
        {
            var list = CollectMechanisms();

            EditorGUILayout.BeginVertical(LevelEditorSkin.Card(ColCard, 10f, 12));

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("本关机关", _styleSection, GUILayout.Width(64));
            EditorGUILayout.LabelField(list.Count + " 个", _styleDim);
            EditorGUILayout.EndHorizontal();

            if (!string.IsNullOrEmpty(hint))
                EditorGUILayout.LabelField(hint, _styleDescDim);

            GUILayout.Space(4);

            if (list.Count == 0)
            {
                EditorGUILayout.LabelField(
                    "这一关还没有机关。左栏「机关」里点一张卡片，再在场景里点一下就放下了。", _styleDescDim);
            }
            else
            {
                foreach (var info in list) DrawMechanismRow(info);
            }

            EditorGUILayout.EndVertical();
        }

        private void DrawMechanismRow(MechanismInfo info)
        {
            const float rowH = 38f;
            var r = GUILayoutUtility.GetRect(0, rowH, GUILayout.ExpandWidth(true));
            bool hover = r.Contains(Event.current.mousePosition);
            bool isSel = Selection.activeGameObject != null && Selection.activeGameObject == info.comp.gameObject;

            // 一行能不能直接用：有被移动物 + 有终点才算配齐，缺的用告警色点出来
            bool ok = info.mover != null && info.HasTarget;
            string status = info.mover == null ? "缺被移动物" : !info.HasTarget ? "缺终点" : "已配好";
            Color statusColor = ok ? Accent : Warn;

            if (Event.current.type == EventType.Repaint)
            {
                LevelEditorSkin.Fill(r, isSel ? AccentSoft : (hover ? ColCardHover : ColThumb), 7f);
                if (isSel) LevelEditorSkin.Stroke(r, Accent, 7f, 1f);

                var chip = new Rect(r.x + 8f, r.y + 10f, 54f, 18f);
                LevelEditorSkin.Fill(chip, isSel ? Accent : ColPanel, 9f);

                var prevChip = _styleKindChip.normal.textColor;
                _styleKindChip.normal.textColor = isSel ? OnAccent : ColTextDim;
                GUI.Label(chip, ShortKind(info.kind), _styleKindChip);
                _styleKindChip.normal.textColor = prevChip;

                float textX = chip.xMax + 8f;
                float textW = r.width - (textX - r.x) - 74f;

                var prevName = _styleRowName.normal.textColor;
                _styleRowName.normal.textColor = ColText;
                DrawFitLabel(new Rect(textX, r.y + 4f, textW, 17f),
                    new GUIContent(info.comp.gameObject.name, info.comp.gameObject.name), _styleRowName);
                _styleRowName.normal.textColor = prevName;

                GUI.Label(new Rect(textX, r.y + 20f, textW, 14f),
                    info.mover != null ? "控制：" + info.mover.name : "还没绑定要移动的门 / 墙", _styleDim);

                var prevStat = _styleDim.normal.textColor;
                _styleDim.normal.textColor = statusColor;
                var statRect = new Rect(r.xMax - 70f, r.y + 6f, 62f, 16f);
                _styleDim.alignment = TextAnchor.MiddleRight;
                GUI.Label(statRect, status, _styleDim);
                _styleDim.alignment = TextAnchor.MiddleLeft;
                _styleDim.normal.textColor = prevStat;
            }

            if (Event.current.type == EventType.MouseDown && Event.current.button == 0 && hover)
            {
                Selection.activeGameObject = info.comp.gameObject;
                EditorGUIUtility.PingObject(info.comp.gameObject);
                _rightScroll = Vector2.zero;
                Event.current.Use();
                Repaint();
            }
        }

        /// <summary>什么都没选时的三步上手指南——比一句「在 Scene 里选一个机关」有用得多。</summary>
        private void DrawQuickGuide()
        {
            EditorGUILayout.BeginVertical(LevelEditorSkin.Card(ColCard, 10f, 12));

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("三步搭一个机关", _styleSection, GUILayout.Width(96));
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            GUILayout.Space(4);
            DrawGuideStep(1, "左栏「机关」里点一张卡片");
            DrawGuideStep(2, "鼠标到场景里，点一下落地");
            DrawGuideStep(3, "右栏拖「移动距离」，方向按十字键");

            EditorGUILayout.EndVertical();
        }

        private void DrawGuideStep(int n, string text)
        {
            var r = GUILayoutUtility.GetRect(0, 22, GUILayout.ExpandWidth(true));
            if (Event.current.type != EventType.Repaint) return;

            var dot = new Rect(r.x, r.y + 4f, 14f, 14f);
            LevelEditorSkin.Fill(dot, AccentSoft, 7f);
            GUI.Label(dot, n.ToString(), _styleRowCur);

            var prev = _styleRowName.normal.textColor;
            _styleRowName.normal.textColor = ColText;
            GUI.Label(new Rect(dot.xMax + 8f, r.y, r.width - 26f, r.height), text, _styleRowName);
            _styleRowName.normal.textColor = prev;
        }

        private void DrawMechanismHeader(MechanismInfo info)        {
            var r = GUILayoutUtility.GetRect(0, 54, GUILayout.ExpandWidth(true));

            if (Event.current.type == EventType.Repaint)
            {
                LevelEditorSkin.Shadow(r, 10f, 0.22f, 2f, 3f);
                LevelEditorSkin.Fill(r, ColCard, 10f);
                LevelEditorSkin.Stroke(r, ColLine, 10f, 1f);

                // 左侧一条强调色竖条：这是「当前选中的机关」
                LevelEditorSkin.Fill(new Rect(r.x + 9, r.y + 12, 3, r.height - 24), Accent, 1.5f);

                var chip = new Rect(r.x + 20, r.y + 15, 86, 24);
                LevelEditorSkin.Fill(chip, Accent, 12f);
                GUI.Label(chip, info.KindLabel, _styleKindChip);

                GUI.Label(new Rect(chip.xMax + 10, r.y + 10, r.width - chip.width - 60, 18),
                    info.comp.gameObject.name, _styleTitleBold);

                GUI.Label(new Rect(chip.xMax + 10, r.y + 29, r.width - chip.width - 60, 16),
                    info.mover != null ? "控制：" + info.mover.name : "控制：（未绑定）", _styleDim);
            }
        }

        private void DrawDistanceBlock(MechanismInfo info)
        {
            Vector3 off = info.Offset;
            float dist = off.magnitude;

            // 距离 + 方向是同一件事的两面，包在一张卡片里
            EditorGUILayout.BeginVertical(LevelEditorSkin.Card(ColCard, 10f, 12));
            SectionLabel("移动距离");
            GUILayout.Space(2);

            // 示意图：起点 → 终点，方向与距离一眼可见
            DrawDistanceDiagram(info, dist);

            GUILayout.Space(6);

            // 滑杆 + 数值
            EditorGUILayout.BeginHorizontal();
            var sliderRect = GUILayoutUtility.GetRect(120, 22, GUILayout.ExpandWidth(true), GUILayout.Height(22));
            EditorGUI.BeginChangeCheck();
            float newDist = LevelEditorSkin.Slider(sliderRect, dist, 0f, 24f, ColThumb, Accent,
                Pro ? new Color(0.96f, 0.96f, 0.96f) : Color.white, ColLine);
            if (EditorGUI.EndChangeCheck())
            {
                if (!_draggingSlider) { Undo.RecordObject(info.target, "调整移动距离"); _draggingSlider = true; }
                info.SetDistance(newDist, undo: false);
                off = info.Offset;
                dist = off.magnitude;
            }

            GUILayout.Space(6);
            DrawValuePill(dist.ToString("0.0") + " 格", 64);
            EditorGUILayout.EndHorizontal();

            GUILayout.Space(4);

            // 精确数值
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("X", GUILayout.Width(12));
            EditorGUI.BeginChangeCheck();
            float ox = EditorGUILayout.FloatField(off.x, GUILayout.Width(56));
            EditorGUILayout.LabelField("Y", GUILayout.Width(12));
            float oy = EditorGUILayout.FloatField(off.y, GUILayout.Width(56));
            if (EditorGUI.EndChangeCheck())
            {
                if (!_draggingSlider) { Undo.RecordObject(info.target, "调整移动距离"); _draggingSlider = true; }
                info.SetOffset(new Vector3(ox, oy, 0f), undo: false);
            }

            GUILayout.FlexibleSpace();
            if (TopButton("－1", "距离减 1 格", 40))
                info.SetDistance(Mathf.Max(0f, dist - 1f));
            GUILayout.Space(3);
            if (TopButton("＋1", "距离加 1 格", 40))
                info.SetDistance(dist + 1f);
            GUILayout.Space(3);
            if (TopButton("反向", "保持距离，把方向掉个头", 52))
            {
                info.SetDistance(dist);
                info.SetOffset(-off);
            }
            EditorGUILayout.EndHorizontal();

            GUILayout.Space(8);
            SectionLabel("方向");
            GUILayout.Space(2);

            Vector3 dir = dist > 0.001f ? off / dist : Vector3.right;
            DrawDirectionPad(info, dir);

            EditorGUILayout.EndVertical();
        }

        /// <summary>数值胶囊：强调色数字压在深色圆角底上，比裸 boldLabel 更像「读数」。</summary>
        private void DrawValuePill(string text, float width)
        {
            var r = GUILayoutUtility.GetRect(width, 22, GUILayout.Width(width), GUILayout.Height(22));
            if (Event.current.type != EventType.Repaint) return;

            LevelEditorSkin.Fill(r, ColThumb, 7f);
            var prev = _styleBtnText.normal.textColor;
            _styleBtnText.normal.textColor = Accent;
            GUI.Label(r, text, _styleBtnText);
            _styleBtnText.normal.textColor = prev;
        }

        /// <summary>用十字方向键代替四个平铺按钮——方向关系在这里是空间性的。</summary>
        private void DrawDirectionPad(MechanismInfo info, Vector3 dir)
        {
            const float b = 34f;
            const float gap = 4f;

            void Arrow(string glyph, Vector3 d)
            {
                bool on = Vector3.Dot(dir.normalized, d) > 0.95f;
                var r = GUILayoutUtility.GetRect(b, b, GUILayout.Width(b), GUILayout.Height(b));
                bool hover = r.Contains(Event.current.mousePosition);

                if (Event.current.type == EventType.Repaint)
                {
                    if (on) LevelEditorSkin.Shadow(r, 8f, 0.28f, 1f, 2f);
                    LevelEditorSkin.Fill(r, on ? Accent : hover ? ColCardHover : ColCard, 8f);
                    if (!on) LevelEditorSkin.Stroke(r, ColLine, 8f, 1f);

                    var prevBig = _styleBigSeg.normal.textColor;
                    _styleBigSeg.normal.textColor = on ? OnAccent : ColText;
                    GUI.Label(r, glyph, _styleBigSeg);
                    _styleBigSeg.normal.textColor = prevBig;
                }

                if (Event.current.type == EventType.MouseDown && Event.current.button == 0 && hover)
                {
                    float d2 = info.Distance > 0.001f ? info.Distance : info.defaultDistance;
                    info.SetOffset(d * d2);
                    Event.current.Use();
                }
            }

            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(42);
            Arrow("↑", Vector3.up);
            EditorGUILayout.EndHorizontal();

            GUILayout.Space(gap);

            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(4);
            Arrow("←", Vector3.left);
            GUILayout.Space(gap);

            var center = GUILayoutUtility.GetRect(b, b, GUILayout.Width(b), GUILayout.Height(b));
            if (Event.current.type == EventType.Repaint)
            {
                LevelEditorSkin.Fill(center, ColThumb, 8f);
                LevelEditorSkin.Stroke(center, ColLine, 8f, 1f);
                GUI.Label(center, "A→B", _styleArrow);
            }

            GUILayout.Space(gap);
            Arrow("→", Vector3.right);
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            GUILayout.Space(gap);

            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(42);
            Arrow("↓", Vector3.down);
            EditorGUILayout.EndHorizontal();
        }

        /// <summary>把「距离 + 方向」画成一条点线：起点灰点在中心，终点绿方块按 24 格归一化。</summary>
        private void DrawDistanceDiagram(MechanismInfo info, float dist)
        {
            var r = GUILayoutUtility.GetRect(0, 88, GUILayout.ExpandWidth(true));
            if (Event.current.type != EventType.Repaint) return;

            LevelEditorSkin.Fill(r, ColThumb, 9f);
            LevelEditorSkin.Stroke(r, ColLine, 9f, 1f);

            // 淡网格：给「几格」一个参照，也避免大块空底
            var gridCol = Pro ? new Color(1f, 1f, 1f, 0.035f) : new Color(0f, 0f, 0f, 0.05f);
            for (int i = 1; i < 12; i++)
                LevelEditorSkin.Fill(new Rect(r.x + r.width * i / 12f, r.y + 10, 1, r.height - 20), gridCol, 0f);
            LevelEditorSkin.Fill(new Rect(r.x + 10, r.center.y + 6f, r.width - 20, 1), gridCol, 0f);

            Vector2 c = new Vector2(r.center.x, r.center.y + 6f);
            Vector3 off = info.Offset;
            Vector3 d = off.sqrMagnitude > 1e-6f ? off.normalized : Vector3.right;

            // 距离主要沿 X 展开，别被高度卡死（原用 min(w,h) 导致线只有十几像素）
            float maxLen = Mathf.Max(28f, r.width * 0.5f - 30f);
            float t = Mathf.Clamp01(dist / 24f);
            Vector2 end = c + new Vector2(d.x, -d.y) * (maxLen * t);

            // 虚线
            int steps = 16;
            for (int i = 1; i < steps; i++)
            {
                float k = i / (float)steps;
                if (k > t) break;
                var p = Vector2.Lerp(c, end, k);
                LevelEditorSkin.Dot(new Rect(p.x - 1.5f, p.y - 1.5f, 3f, 3f), new Color(1f, 1f, 1f, 0.26f));
            }

            // 起点：灰色圆点 + A
            LevelEditorSkin.Dot(new Rect(c.x - 5, c.y - 5, 10, 10), ColTextDim);
            GUI.Label(new Rect(c.x - 10, c.y + 8, 20, 14), "A", _styleArrow);

            // 终点：强调色圆角方块 + 外圈
            var endRect = new Rect(end.x - 6, end.y - 6, 12, 12);
            LevelEditorSkin.Fill(endRect, Accent, 3f);
            LevelEditorSkin.Stroke(new Rect(endRect.x - 3, endRect.y - 3, 18, 18), new Color(Accent.r, Accent.g, Accent.b, 0.45f), 5f, 1f);
            GUI.Label(new Rect(end.x - 10, end.y + 8, 20, 14), "B", _styleArrow);

            GUI.Label(new Rect(r.x + 10, r.y + 6, r.width - 20, 16),
                $"{dist:0.0} 格  {(d.x > 0.5f ? "向右" : d.x < -0.5f ? "向左" : d.y > 0.5f ? "向上" : "向下")}",
                _styleDim);
        }

        private void DrawSpeedBlock(MechanismInfo info)
        {
            EditorGUILayout.BeginVertical(LevelEditorSkin.Card(ColCard, 10f, 12));
            SectionLabel("速度");
            GUILayout.Space(2);

            EditorGUILayout.BeginHorizontal();
            var sliderRect = GUILayoutUtility.GetRect(120, 22, GUILayout.ExpandWidth(true), GUILayout.Height(22));
            EditorGUI.BeginChangeCheck();
            float speed = LevelEditorSkin.Slider(sliderRect, info.Speed, 0.1f, 10f, ColThumb, Accent,
                Pro ? new Color(0.96f, 0.96f, 0.96f) : Color.white, ColLine);
            if (EditorGUI.EndChangeCheck())
            {
                if (!_draggingSlider) { Undo.RecordObject(info.comp, "调整机关速度"); _draggingSlider = true; }
                info.Speed = speed;
            }

            GUILayout.Space(6);
            DrawValuePill(info.Speed.ToString("0.0"), 52);
            EditorGUILayout.EndHorizontal();

            DrawOneTimeBlock(info);

            EditorGUILayout.EndVertical();
        }

        private void DrawOneTimeBlock(MechanismInfo info)
        {
            var ot = info.OneTime;
            if (!ot.HasValue) return;

            GUILayout.Space(6);
            var swRect = GUILayoutUtility.GetRect(0, 22, GUILayout.ExpandWidth(true));
            bool v = LevelEditorSkin.Switch(swRect, "一次性（触发后不自动退回）", ot.Value,
                _styleSwitchText, ColThumb, Accent, Pro ? new Color(0.96f, 0.96f, 0.96f) : Color.white, ColText, ColLine);
            if (v != ot.Value) info.OneTime = v;

            if (!string.IsNullOrEmpty(info.OneTimeHint))
                EditorGUILayout.LabelField(info.OneTimeHint, _styleDim);
        }

        private void DrawMultiPedals(MechanismInfo info)
        {
            if (info.kind != MechanismKind.ButtonMulti) return;

            GUILayout.Space(8);
            EditorGUILayout.BeginVertical(LevelEditorSkin.Card(ColCard, 10f, 12));
            SectionLabel("踏板列表");
            GUILayout.Space(2);
            var so = new SerializedObject(info.comp);
            var pPedals = so.FindProperty("pedals");
            if (pPedals != null)
            {
                EditorGUILayout.PropertyField(pPedals, new GUIContent("踏板"), true);
                so.ApplyModifiedProperties();
            }
            EditorGUILayout.EndVertical();
        }

        private void DrawMechanismFooter(MechanismInfo info)
        {
            EditorGUILayout.BeginHorizontal();
            if (TopButton("选中终点", "在 Hierarchy 里定位终点", 92, false, info.target == null))
            {
                Selection.activeObject = info.target;
                EditorGUIUtility.PingObject(info.target);
            }
            GUILayout.Space(4);
            if (TopButton("清空终点", "把终点引用从机关上摘掉（控件本身不删）", 92, false, info.target == null))
            {
                var comp = info.comp;
                string field = info.targetField;
                Defer(() =>
                {
                    if (!EditorUtility.DisplayDialog("清空终点",
                        "把终点引用从机关上摘掉？\n（控件本身不会删，只是不再指向它）", "确认", "算了")) return;

                    var so = new SerializedObject(comp);
                    var p = so.FindProperty(field);
                    if (p != null)
                    {
                        p.objectReferenceValue = null;
                        so.ApplyModifiedProperties();
                    }
                    Validate();
                    Repaint();
                });
            }
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            GUILayout.Space(6);

            var prefabRoot = PrefabUtility.GetOutermostPrefabInstanceRoot(info.comp.gameObject);
            var label = prefabRoot != null
                ? "把当前数值写回 prefab（全工程生效）"
                : "当前不是 prefab 实例，无法写回";
            var writeRect = GUILayoutUtility.GetRect(0, 26, GUILayout.ExpandWidth(true), GUILayout.Height(26));
            if (DrawPill(writeRect, label, "把距离 / 速度 / 开关覆盖到 prefab 资产本身", false, prefabRoot == null))
            {
                var root = prefabRoot;
                Defer(() =>
                {
                    if (!EditorUtility.DisplayDialog("写回 prefab",
                        "把「距离 / 速度 / 开关」这些改动覆盖到 prefab 资产本身？\n" +
                        "之后所有用这个 prefab 的关卡都会吃到这些数值。\n\n" +
                        "只影响这个 prefab，不动其它 prefab。", "写回", "算了")) return;

                    PrefabUtility.ApplyPrefabInstance(root, InteractionMode.UserAction);
                    AssetDatabase.SaveAssets();
                    Debug.Log($"[关卡编辑器] 已把改动写回 prefab：{root.name}");
                });
            }

            if (Event.current.type == EventType.MouseUp) _draggingSlider = false;
        }

        private void DrawEmptyCard(string title, string desc)
        {
            GUILayout.Space(10);
            var r = GUILayoutUtility.GetRect(0, 96, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                LevelEditorSkin.Fill(r, ColCard, 10f);
                LevelEditorSkin.Stroke(r, ColLine, 10f, 1f);
                LevelEditorSkin.Fill(new Rect(r.x + 9, r.y + 14, 3, r.height - 28), ColTextDim, 1.5f);
                GUI.Label(new Rect(r.x + 20, r.y + 14, r.width - 32, 20), title, _styleTitleBold);
                GUI.Label(new Rect(r.x + 20, r.y + 38, r.width - 32, 50), desc, _styleDescDim);
            }
        }

        private MonoBehaviour FindMechanismComponent(GameObject go)
        {
            foreach (var mb in go.GetComponents<MonoBehaviour>())
                if (mb is AutoMoving || mb is Button_once || mb is Button_Hold || mb is Button_Multi)
                    return mb;

            var parent = go.transform.parent;
            if (parent != null)
                foreach (var mb in parent.GetComponents<MonoBehaviour>())
                    if (mb is AutoMoving || mb is Button_once || mb is Button_Hold || mb is Button_Multi)
                        return mb;

            return null;
        }

        private Button_once FindButtonOwning(GameObject go)
        {
            foreach (var b in Object.FindObjectsByType<Button_once>(FindObjectsSortMode.None))
                if (b.wall0 == go) return b;
            return null;
        }

        // ---------------- 关卡设置（Build Settings） ----------------

        private void DrawBuildSettingsPanel()
        {
            var scenes = EditorBuildSettings.scenes;
            string current = LevelEditorSceneUtil.CurrentScenePath();

            GUILayout.Space(2);

            // 新建入口放在这里，策划不用去顶栏找
            var createRect = GUILayoutUtility.GetRect(0, 30, GUILayout.ExpandWidth(true));
            if (DrawPill(createRect, "＋ 新建关卡（骨架关 / 复制现有关卡）", "展开新建面板", true))
            {
                _showCreatePanel = !_showCreatePanel;
                _newLevelName = "";
                _createKind = 0;
                _templatePath = LevelEditorSceneUtil.CurrentScenePath() ?? "";
            }
            GUILayout.Space(8);

            EditorGUILayout.BeginHorizontal();
            SectionLabel($"发布顺序（{scenes.Count(s => s.enabled)} / {scenes.Length} 启用）");
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.LabelField("顺序就是玩家过关的顺序，改之前想清楚。", _styleDim);
            GUILayout.Space(4);

            if (scenes.Length == 0)
            {
                DrawInfoCard("Build Settings 是空的。", Warn);
            }

            for (int i = 0; i < scenes.Length; i++)
            {
                var s = scenes[i];
                string name = Path.GetFileNameWithoutExtension(s.path);
                bool isCur = s.path == current;

                // 每行只触发一个动作，动作延后执行，避免 Begin/End 不配对
                int action = 0;

                var row = GUILayoutUtility.GetRect(0, 28, GUILayout.ExpandWidth(true));
                bool hover = row.Contains(Event.current.mousePosition);

                if (Event.current.type == EventType.Repaint)
                {
                    if (isCur) LevelEditorSkin.Fill(row, AccentSoft, 7f);
                    else if (hover) LevelEditorSkin.Fill(row, ColCardHover, 7f);
                    if (isCur) LevelEditorSkin.Fill(new Rect(row.x + 4, row.y + 5, 3, row.height - 10), Accent, 1.5f);
                }

                // 序号
                if (Event.current.type == EventType.Repaint)
                {
                    var prevIdx = _styleRowIdx.normal.textColor;
                    _styleRowIdx.normal.textColor = isCur ? Accent : ColTextDim;
                    GUI.Label(new Rect(row.x + 12, row.y + 5, 34, 18), $"{i}", _styleRowIdx);
                    _styleRowIdx.normal.textColor = prevIdx;
                }

                // 名字（整行可点）
                var nameRect = new Rect(row.x + 44, row.y + 3, row.width - 44 - 106, 22);
                _styleRowName.fontStyle = isCur ? FontStyle.Bold : FontStyle.Normal;

                if (Event.current.type == EventType.Repaint)
                {
                    GUI.Label(nameRect, name, _styleRowName);
                    if (isCur)
                        GUI.Label(new Rect(nameRect.xMax - 16, row.y + 6, 16, 16), "●", _styleRowCur);
                }

                if (Event.current.type == EventType.MouseDown && Event.current.button == 0 && nameRect.Contains(Event.current.mousePosition))
                {
                    action = 1;
                    Event.current.Use();
                }

                // 启用：迷你开关（原来是 Unity 默认的方勾选框，和整套圆角主题不搭）
                var toggleRect = new Rect(row.xMax - 101, row.y + 7, 26, 14);
                bool en = LevelEditorSkin.MiniSwitch(toggleRect, s.enabled, ColThumb, Accent,
                    Pro ? new Color(0.95f, 0.95f, 0.95f) : Color.white, ColLine);
                if (en != s.enabled) action = 2;

                // 上下移 / 移除
                var upRect = new Rect(row.xMax - 74, row.y + 4, 22, 20);
                var downRect = new Rect(row.xMax - 50, row.y + 4, 22, 20);
                var delRect = new Rect(row.xMax - 26, row.y + 4, 22, 20);

                if (MiniIconButton(upRect, "↑", "上移一位")) action = 3;
                if (MiniIconButton(downRect, "↓", "下移一位")) action = 4;
                if (MiniIconButton(delRect, "×", "从 Build Settings 移除")) action = 5;

                if (action == 0) continue;

                // 这几件事都会动场景 / Build Settings / 弹窗，全部推到这一帧画完之后再执行
                string path = s.path;
                string displayName = name;
                switch (action)
                {
                    case 1:
                        Defer(() => LevelEditorSceneUtil.OpenLevel(path));
                        break;
                    case 2:
                        LevelEditorSceneUtil.SetEnabled(path, en);
                        break;
                    case 3:
                        LevelEditorSceneUtil.Move(path, -1);
                        break;
                    case 4:
                        LevelEditorSceneUtil.Move(path, 1);
                        break;
                    case 5:
                        Defer(() =>
                        {
                            if (EditorUtility.DisplayDialog("从 Build Settings 移除",
                                $"移除「{displayName}」？\n后续关卡的 index 会整体前移，NextLevel 链会跟着变。", "移除", "算了"))
                            {
                                LevelEditorSceneUtil.RemoveFromBuild(path);
                                Validate();
                                Repaint();
                            }
                        });
                        break;
                }

                Validate();
                break;
            }

            GUILayout.Space(8);

            bool inBuild = !string.IsNullOrEmpty(current) && LevelEditorSceneUtil.BuildIndexOf(current) >= 0;
            if (TopButton("把当前场景加入 Build Settings", "加到发布列表末尾", 220, true, string.IsNullOrEmpty(current) || inBuild))
            {
                LevelEditorSceneUtil.AddToBuild(current, true);
                Validate();
            }

            if (!string.IsNullOrEmpty(current) && inBuild)
            {
                string next = LevelEditorSceneUtil.NextSceneAfter(current);
                GUILayout.Space(4);
                EditorGUILayout.LabelField(
                    "通关后 → " + (string.IsNullOrEmpty(next) ? "（没有下一关）" : Path.GetFileNameWithoutExtension(next)),
                    _styleDim);
            }
        }

        // ==================================================================
        //  体检
        // ==================================================================

        /// <summary>
        /// 体检标题栏上的主按钮 = 这一关现在唯一该做的一件事：
        /// 缺骨架件 → 一键补齐；有错误 → 跳到下一个错误；有警告 → 看下一个警告；都没事 → 存盘试玩。
        /// </summary>
        private void DrawNextStepPill(Rect r)
        {
            // 有场景就该能点：未命名场景也能补齐 / 试玩，别因为「还没存盘」把主按钮灰掉
            bool hasScene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().IsValid();
            bool needEssentials = _missingEssentials != null && _missingEssentials.Count > 0;

            string label;
            string tip;
            if (needEssentials)
            {
                label = "一键补齐必备件";
                tip = "缺：" + string.Join(" / ", _missingEssentials) + "　（用工程现成 prefab 补上）";
            }
            else if (_errorCount > 0)
            {
                label = "去修下一个错误";
                tip = "选中出问题的那个物体，右侧就能改";
            }
            else if (_warnCount > 0)
            {
                label = "看下一个警告";
                tip = "选中出问题的那个物体";
            }
            else
            {
                label = "保存并试玩";
                tip = "当前没发现结构问题：静默存盘后直接跑这一关";
            }

            if (!DrawPill(r, label, tip, true, !hasScene)) return;

            if (needEssentials)
            {
                Defer(() =>
                {
                    var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
                    int n = LevelEditorSceneUtil.EnsureEssentials(scene, _missingEssentials);
                    Debug.Log($"[关卡编辑器] 已补齐 {n} 个必备件，重新体检…");
                    Validate();
                    Repaint();
                });
                return;
            }

            // 有问题的：直接选中并定位到那个物体，省得自己在一堆红字里找
            var target = _issues != null
                ? _issues.FirstOrDefault(i => i.context != null &&
                    (i.level == IssueLevel.Error || i.level == IssueLevel.Warn))
                : null;

            if (target != null)
            {
                Selection.activeObject = target.context;
                EditorGUIUtility.PingObject(target.context);
                if (target.context is Component c) Selection.activeGameObject = c.gameObject;
                else if (target.context is GameObject g) Selection.activeGameObject = g;
                _rightScroll = Vector2.zero;
                EditorGUIUtility.PingObject(target.context);
                SceneView.RepaintAll();
                return;
            }

            Defer(LevelEditorSceneUtil.PlayCurrent);
        }

        private void DrawIssueBox(Rect box, float headerH)
        {
            const float rowH = 24f;

            // 整块体检面板先画一张圆角卡，标题和列表都放进这张卡里，看起来是一个整体
            if (Event.current.type == EventType.Repaint)
            {
                LevelEditorSkin.Fill(box, ColPanel, 10f);
                LevelEditorSkin.Stroke(box, ColLine, 10f, 1f);
            }

            // 卡内全部用绝对矩形排（不用 GUILayout.BeginArea：这个窗口里 BeginArea 内的控件整块不渲染，
            // 之前这里就只剩一张空卡）；列表用 GUI.BeginScrollView 拿裁剪和滚轮，滚动条自己画成圆角的
            var inner = new Rect(box.x + 6f, box.y + 6f, box.width - 12f, box.height - 12f);
            var headerRect = new Rect(inner.x, inner.y, inner.width, headerH);

            // 右边两颗按钮：主按钮是「下一步该干什么」，副按钮才是刷新。
            // 策划不需要自己判断「这堆红字先修哪个」——把下一步直接做成可点的动作。
            var refreshRect = new Rect(headerRect.xMax - 42f, headerRect.y + 2f, 42f, 22f);
            var nextRect = new Rect(refreshRect.x - 6f - 152f, headerRect.y + 2f, 152f, 22f);
            DrawNextStepPill(nextRect);
            if (DrawPill(refreshRect, "刷新", "重新体检")) Validate();

            if (Event.current.type == EventType.Repaint)
            {
                var dot = _errorCount > 0 ? Bad : _warnCount > 0 ? Warn : Accent;
                LevelEditorSkin.Dot(new Rect(headerRect.x + 6f, headerRect.center.y - 4f, 8f, 8f), dot);

                var title = $"{(_issues != null ? _issues.Count.ToString() : "—")} 个体检结果";
                GUI.Label(new Rect(headerRect.x + 20f, headerRect.y + 4f, headerRect.width - 230f, 18f),
                    title, EditorStyles.miniBoldLabel);
            }

            float height = inner.yMax - headerRect.yMax;
            var listRect = new Rect(inner.x, headerRect.yMax, inner.width, height);
            int count = _issues != null ? _issues.Count : 0;
            float contentH = count > 0 ? count * rowH + 6f : 34f;
            bool needBar = contentH > height + 0.5f;
            float barW = needBar ? 8f : 0f;
            var viewRect = new Rect(0f, 0f, listRect.width - barW - 6f, Mathf.Max(contentH, height));

            _issueScroll = GUI.BeginScrollView(listRect, _issueScroll, viewRect, false, false, GUIStyle.none, GUIStyle.none);

            if (_issues == null)
            {
                GUI.Label(new Rect(4f, 6f, viewRect.width - 8f, 20f), "还没体检。", _styleDim);
            }
            else if (_issues.Count == 0)
            {
                LevelEditorSkin.Dot(new Rect(6f, 13f, 8f, 8f), Accent);
                GUI.Label(new Rect(20f, 6f, viewRect.width - 24f, 20f), "没有发现结构问题，可以发布。", _styleIssueOk);
            }
            else
            {
                float rowY = 3f;
                foreach (var it in _issues)
                {
                    var rowRect = new Rect(0f, rowY, viewRect.width, rowH);
                    rowY += rowH;
                    bool hover = rowRect.Contains(Event.current.mousePosition);
                    Color c = it.level == IssueLevel.Error ? Bad : it.level == IssueLevel.Warn ? Warn : ColTextDim;

                    if (Event.current.type == EventType.Repaint)
                    {
                        if (hover) LevelEditorSkin.Fill(rowRect, ColCardHover, 7f);
                        LevelEditorSkin.Dot(new Rect(rowRect.x + 8f, rowRect.center.y - 3.5f, 7f, 7f), c);

                        var prev = _styleIssueRow.normal.textColor;
                        _styleIssueRow.normal.textColor = it.level == IssueLevel.Error ? Bad
                            : it.level == IssueLevel.Warn ? Warn : ColText;
                        GUI.Label(new Rect(rowRect.x + 22f, rowRect.y, rowRect.width - 28f, rowRect.height),
                            new GUIContent(it.message, it.message), _styleIssueRow);
                        _styleIssueRow.normal.textColor = prev;
                    }

                    if (it.context != null && Event.current.type == EventType.MouseDown
                        && Event.current.button == 0 && hover)
                    {
                        Selection.activeObject = it.context;
                        EditorGUIUtility.PingObject(it.context);
                        Event.current.Use();
                    }
                }
            }

            GUI.EndScrollView();

            if (needBar)
            {
                // 和左右两栏的滚动条同一套配色：轨道压暗、滑块半透明圆角
                _issueScroll.y = LevelEditorSkin.VScrollbar(
                    new Rect(listRect.xMax - barW - 2f, listRect.y + 2f, barW, listRect.height - 4f),
                    _issueScroll.y, contentH, ColThumb,
                    Pro ? new Color(1f, 1f, 1f, 0.18f) : new Color(0f, 0f, 0f, 0.24f),
                    Pro ? new Color(1f, 1f, 1f, 0.34f) : new Color(0f, 0f, 0f, 0.40f));
            }
        }

        // ==================================================================
        //  底部状态条
        // ==================================================================

        private void DrawBottomBar()
        {
            // 底栏用绝对矩形贴在窗口最下面：不依赖布局游标，两栏内容再挤也不会把它顶出窗口
            var bar = new Rect(0f, ViewH - BottomBarH, ViewW, BottomBarH);
            if (Event.current.type != EventType.Repaint) return;

            LevelEditorSkin.Fill(bar, ColPanel, 0f);
            LevelEditorSkin.Fill(new Rect(bar.x, bar.y, bar.width, 1), ColLine, 0f);

            string hint;
            Color dot;

            if (LevelEditorPlacement.IsActive)
            {
                hint = $"放置中：{LevelEditorPlacement.Pending.name}　·　Scene 里点一下落地　·　Shift 连放　·　Esc 取消";
                dot = Accent;
            }
            else if (_brushMode)
            {
                string brush = "未选地块";
                if (_brushTile != null)
                {
                    string path = AssetDatabase.GetAssetPath(_brushTile);
                    var entry = LevelEditorPalette.TileEntries.FirstOrDefault(e => e.assetPath == path);
                    if (entry == null) brush = _brushTile.name;
                    else if (entry.smartFamilyEntry) brush = entry.name + "（自动拼接）";
                    else brush = TileRoleName(entry) + "（" + Path.GetFileNameWithoutExtension(path) + "）";
                }
                hint = $"画笔：{brush}　·　左键画　·　右键擦　·　Esc 退出";
                dot = Accent;
            }
            else
            {
                hint = "① 左栏点卡片　② 场景里点一下落地　③ 右栏拖滑杆调距离（选中机关后 Scene 里也能拖绿色手柄）";
                dot = ColTextDim;
            }

            LevelEditorSkin.Dot(new Rect(bar.x + 10, bar.center.y - 3.5f, 7, 7), dot);
            GUI.Label(new Rect(bar.x + 24, bar.y + 4, bar.width - 32, 18), hint, _styleHint);
        }

        // ==================================================================
        //  绘制小工具
        // ==================================================================

        private void SectionLabel(string text)
        {
            EditorGUILayout.LabelField(text, _styleSection);
        }

        /// <summary>
        /// 在固定宽度的格子里画一行字：放不下就逐级缩字号，缩到 8 还放不下才靠裁剪。
        /// 居中 + 裁剪会把长名字两头都切掉（"DeadGrass1_Root #2" → "eadGrass1_Root #"），所以能缩字号就缩。
        /// </summary>
        private static void DrawFitLabel(Rect rect, GUIContent content, GUIStyle style)
        {
            int baseSize = style.fontSize;
            for (int size = baseSize; size >= 8; size--)
            {
                style.fontSize = size;
                if (style.CalcSize(content).x <= rect.width)
                {
                    GUI.Label(rect, content, style);
                    style.fontSize = baseSize;
                    return;
                }
            }

            // 缩到 8px 还放不下：保留头尾、中间用省略号（长名字多半是 "xxx_Root #12" 这种带编号的变体，
            // 头尾都留着才知道是哪个）
            style.fontSize = 8;
            string text = content.text ?? string.Empty;
            if (text.Length > 8)
            {
                int keep = Mathf.Max(3, text.Length / 2 - 2);
                string shortText = text.Substring(0, keep) + "…" + text.Substring(text.Length - keep);
                GUI.Label(rect, new GUIContent(shortText, content.tooltip), style);
            }
            else
            {
                GUI.Label(rect, content, style);
            }
            style.fontSize = baseSize;
        }

        /// <summary>提示卡片：圆角淡色底 + 左侧一条强调色竖条，替代 Unity 默认的 HelpBox。</summary>
        private void DrawInfoCard(string text, Color accent, float contentWidth = 0f)
        {
            if (contentWidth <= 0f)
                contentWidth = Mathf.Max(140f, ViewW - LeftWidth - 9f - TilePad * 2f);   // = 右栏宽度 - 卡片左右留白
            float h = _styleInfoText.CalcHeight(new GUIContent(text), contentWidth - 26f) + 18f;

            var row = GUILayoutUtility.GetRect(0, h, GUILayout.ExpandWidth(true));
            var card = new Rect(row.x + TilePad, row.y, row.width - TilePad * 2f, h);
            if (Event.current.type != EventType.Repaint) return;

            LevelEditorSkin.Fill(card, new Color(accent.r, accent.g, accent.b, 0.10f), 7f);
            LevelEditorSkin.Fill(new Rect(card.x + 8, card.y + 8, 3, card.height - 16), accent, 1.5f);
            GUI.Label(new Rect(card.x + 18, card.y + 8, card.width - 26, card.height - 16), text, _styleInfoText);
        }

        private static void Outline(Rect r, Color c)
        {
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 1), c);
            EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1, r.width, 1), c);
            EditorGUI.DrawRect(new Rect(r.x, r.y, 1, r.height), c);
            EditorGUI.DrawRect(new Rect(r.xMax - 1, r.y, 1, r.height), c);
        }

        private void Validate()
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            _issues = scene.IsValid()
                ? LevelEditorValidator.Validate(scene.GetRootGameObjects(), scene.path)
                : new List<LevelIssue>();

            // 骨架件缺失单独算一份：体检只是把缺什么说出来，这份是能被「一键补齐」直接执行的
            _missingEssentials = scene.IsValid()
                ? LevelEditorValidator.MissingEssentials(scene.GetRootGameObjects())
                : new List<string>();

            _mechCache = null;   // 机关可能刚被放进来，清单不能吃旧缓存

            _errorCount = 0;
            _warnCount = 0;
            foreach (var it in _issues)
            {
                if (it.level == IssueLevel.Error) _errorCount++;
                else if (it.level == IssueLevel.Warn) _warnCount++;
            }

            _issueSummary = LevelEditorValidator.Summarize(_issues);
            _lastValidateTime = EditorApplication.timeSinceStartup;
            Repaint();
        }
    }
}
#endif
