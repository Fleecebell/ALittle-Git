#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace ALittle.LevelEditor
{
    /// <summary>放置完之后要不要顺手做点什么。</summary>
    public enum PlacementSetup
    {
        None = 0,
        AutoPlatform,   // 自动建 pointB
        Button,         // 尝试自动绑墙 + 建 wall1_pos
        Player,
        NextLevel,
    }

    public class PaletteEntry
    {
        public string category;
        /// <summary>显示给策划看的中文名（为空时退回 name）。</summary>
        public string label;
        public string name;
        public string tip;
        public string assetPath;
        public PlacementSetup setup;

        /// <summary>
        /// 同一族的变体（比如枯草有 7 张）。不为空时 assetPath == variants[0]，
        /// 每放下一次就轮换到下一张——这样「草」是一张卡片，不是七张散卡。
        /// </summary>
        public List<string> variants;
        public int variantCursor;

        public string DisplayName => string.IsNullOrEmpty(label) ? name : label;
        public int VariantCount => variants != null && variants.Count > 0 ? variants.Count : 1;

        /// <summary>这一次真正要放的资产路径（族内轮换）。</summary>
        public string CurrentPath =>
            variants != null && variants.Count > 0
                ? variants[Mathf.Clamp(variantCursor % variants.Count, 0, variants.Count - 1)]
                : assetPath;

        /// <summary>放下之后换下一张变体，连点就能自然散开。</summary>
        public void AdvanceVariant()
        {
            if (variants != null && variants.Count > 1) variantCursor = (variantCursor + 1) % variants.Count;
        }

        /// <summary>true = 散装 sprite（放的时候新建带 SpriteRenderer 的物体），false = prefab。</summary>
        public bool isSprite;
        /// <summary>散装 sprite 放置时的 sortingOrder（背景 -6 / 装饰 2 / 默认 0）。</summary>
        public int sortOrder;

        /// <summary>地块专用：家族名 newbrick_01 / 后缀 0,1,2,10 / 是否四件套齐全。</summary>
        public string tileFamily;
        public int tileSuffix = -1;
        public bool smartPiece;
        /// <summary>true = 这一个入口代表整个可自动拼接家族（0/1/2/10 合并成一个画笔）。</summary>
        public bool smartFamilyEntry;

        public GameObject Prefab => AssetDatabase.LoadAssetAtPath<GameObject>(CurrentPath);
        public Sprite Sprite => isSprite ? AssetDatabase.LoadAssetAtPath<Sprite>(CurrentPath) : null;
        public bool Exists => !string.IsNullOrEmpty(CurrentPath) && File.Exists(CurrentPath);
    }

    /// <summary>
    /// 策划/美术能直接拖进场景的东西清单。
    /// 全部指向工程里**已有的** prefab，不新建资产体系。
    /// </summary>
    public static class LevelEditorPalette
    {
        private static List<PaletteEntry> _entries;
        private static List<PaletteEntry> _tiles;
        private static List<PaletteEntry> _decos;
        private static Dictionary<string, string> _tilePathByName;

        public const string TileRoot = "Assets/Art/tilemap";
        public const string DecoRoot = "Assets/Art/decorations";
        public const string BgRoot = "Assets/Art/newBackground";

        // ------------------------------------------------------------------
        // 机关 prefab（顺序 = 面板顺序，常用的放前面）
        // ------------------------------------------------------------------

        private static readonly (string cat, string label, string name, string path, string tip, PlacementSetup setup)[] Builtin =
        {
            ("必备", "转场圈", "LevelLoader", "Assets/Art/screen_transition/LevelLoader/LevelLoader.prefab",
                "每关必须有：圆圈转场。缺了会硬切，还会污染下一关的转场状态。", PlacementSetup.None),

            ("必备", "暂停面板", "SetCanvas", "Assets/Prefabs/SetCanvas.prefab",
                "每关必须有：暂停 / 设置 / 计时器面板。", PlacementSetup.None),

            ("角色", "玩家", "PlayerControl", "Assets/Prefabs/PlayerControl.prefab",
                "玩家出生点。每关一个，双人关另说。", PlacementSetup.Player),

            ("出口", "出口·要钥匙", "KeyAndNextLevel", "Assets/Prefabs/KeyAndNextLevel.prefab",
                "拿钥匙 → 开锁 → 进门通关。最常用的通关配置。", PlacementSetup.NextLevel),

            ("出口", "出口·不用钥匙", "NextLevel", "Assets/Prefabs/NextLevel.prefab",
                "直接进门就通关，不要钥匙也不要锁。", PlacementSetup.NextLevel),

            ("机关", "按钮·踩一次", "ButtonOnce", "Assets/Prefabs/ButtonOnce.prefab",
                "踩一下，门就永久打开（按 R / 死亡才复原）。", PlacementSetup.Button),

            ("机关", "按钮·踩住才开", "ButtonHold", "Assets/Prefabs/ButtonHold.prefab",
                "踩住才开门，松开自动关回去。", PlacementSetup.Button),

            ("机关", "多踏板平台", "ButtonMulti", "Assets/Prefabs/ButtonMulti.prefab",
                "几个踏板都踩下，平台才动。平台就是它自己。", PlacementSetup.Button),

            ("平台", "自动往返平台", "AutoPlatform", "Assets/Prefabs/AutoPlatform.prefab",
                "自己来回跑的移动平台。放下会自动配终点，直接拖距离就行。", PlacementSetup.AutoPlatform),

            ("平台", "静止平台", "Platform", "Assets/Prefabs/Platform.prefab",
                "不会动的平台，拿来搭地形。", PlacementSetup.None),

            ("危险", "梯子", "Grid_Ladder", "Assets/Prefabs/Grid_Ladder.prefab",
                "能爬的梯子格。", PlacementSetup.None),

            ("危险", "岩浆", "Grid_Lava", "Assets/Prefabs/Grid_Lava.prefab",
                "碰到即死。", PlacementSetup.None),

            ("危险", "加速带", "Grid_SpeedBand", "Assets/Prefabs/Grid_SpeedBand.prefab",
                "踩上去加速，带方向。", PlacementSetup.None),

            ("危险", "风区", "Wind", "Assets/Prefabs/Wind.prefab",
                "站在里面会被推着走。", PlacementSetup.None),

            ("特效", "火花特效", "SparkBurst", "Assets/Prefabs/SparkBurst.prefab",
                "纯装饰火花，会被灯光影响。", PlacementSetup.None),

            ("特效", "延迟果实", "Fruit_Delay", "Assets/Prefabs/Fruit_Delay.prefab",
                "延迟一会儿才出现的果实。", PlacementSetup.None),

            ("整套", "戈壁整套", "Gobi 一套", "Assets/Prefabs/Gobi",
                "戈壁主题的整套装饰（目录），点一下定位到 Project 再拖。", PlacementSetup.None),

            ("整套", "雨林整套", "Rainforest 一套", "Assets/Prefabs/Rainforest",
                "雨林主题的整套装饰（目录），点一下定位到 Project 再拖。", PlacementSetup.None),

            ("整套", "钥匙锁整套", "KeyLock 一套", "Assets/Prefabs/KeyLock",
                "钥匙 + 锁的其它搭配变体（目录）。", PlacementSetup.None),
        };

        public static List<PaletteEntry> Entries
        {
            get
            {
                if (_entries == null) RebuildEntries();
                return _entries;
            }
        }

        public static List<PaletteEntry> TileEntries
        {
            get
            {
                if (_tiles == null) _tiles = ScanTiles();
                return _tiles;
            }
        }

        public static List<PaletteEntry> DecoEntries
        {
            get
            {
                if (_decos == null) _decos = ScanDecorations();
                return _decos;
            }
        }

        public static void Rebuild()
        {
            RebuildEntries();
            _tiles = null;
            _decos = null;
            _tilePathByName = null;
        }

        /// <summary>按文件名（不含扩展名）查 tile 资产路径；合并成家族入口后仍能找到 _0/_1/_2/_10 变体。</summary>
        public static string FindTilePath(string fileName)
        {
            if (_tilePathByName == null)
            {
                _tilePathByName = new Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase);
                if (AssetDatabase.IsValidFolder(TileRoot))
                {
                    foreach (var guid in AssetDatabase.FindAssets("t:TileBase", new[] { TileRoot }))
                    {
                        string p = AssetDatabase.GUIDToAssetPath(guid);
                        _tilePathByName[Path.GetFileNameWithoutExtension(p)] = p;
                    }
                }
            }
            string path;
            return _tilePathByName.TryGetValue(fileName, out path) ? path : null;
        }

        private static void RebuildEntries()
        {
            var list = new List<PaletteEntry>();
            foreach (var b in Builtin)
            {
                // prefab 找不到就在工程里按文件名兜底搜一次（防止有人挪了位置）
                string path = b.path;
                if (!File.Exists(path) && path.EndsWith(".prefab"))
                {
                    string found = FindPrefabByFileName(Path.GetFileNameWithoutExtension(path));
                    if (!string.IsNullOrEmpty(found)) path = found;
                }

                list.Add(new PaletteEntry
                {
                    category = b.cat,
                    label = b.label,
                    name = b.name,
                    tip = b.tip,
                    assetPath = path,
                    setup = b.setup,
                });
            }
            _entries = list;
        }

        private static string FindPrefabByFileName(string fileName)
        {
            var guids = AssetDatabase.FindAssets($"{fileName} t:Prefab");
            foreach (var g in guids)
            {
                string p = AssetDatabase.GUIDToAssetPath(g);
                if (Path.GetFileNameWithoutExtension(p) == fileName) return p;
            }
            return null;
        }

        /// <summary>
        /// 扫描美术装饰：decorations 下的植物/特效 prefab + 散装 sprite，
        /// 以及 newBackground 下的背景图。全部按主题分好类，策划点一下就能放。
        /// </summary>
        private static List<PaletteEntry> ScanDecorations()
        {
            var result = new List<PaletteEntry>();

            // 1) 装饰 prefab（草、植物、风、沙尘暴等）—— prefab 自带正确的 sortingOrder
            if (AssetDatabase.IsValidFolder(DecoRoot))
                CollectDecoPrefabs(DecoRoot, result);

            // 2) 散装 sprite（单张 png，含被 slice 的图集第一帧）
            if (AssetDatabase.IsValidFolder(DecoRoot))
                CollectDecoSprites(DecoRoot, result, false);

            // 3) 背景图：sortingOrder=-6，跟现有关卡一致
            if (AssetDatabase.IsValidFolder(BgRoot))
                CollectDecoSprites(BgRoot, result, true);

            return result;
        }

        private static void CollectDecoPrefabs(string root, List<PaletteEntry> result)
        {
            var guids = AssetDatabase.FindAssets("t:Prefab", new[] { root });
            // 整棵子树按路径排序，保证面板顺序稳定
            var paths = new List<string>();
            var seen = new HashSet<string>();
            foreach (var g in guids)
            {
                string p = AssetDatabase.GUIDToAssetPath(g);
                if (!p.EndsWith(".prefab")) continue;
                if (!seen.Add(p)) continue;

                // 跳过"整套环境"这种一放就是一整个场景的（太大，不适合单摆），
                // 以及 Spawner/PostProcessing 这种要配置的。
                string file = Path.GetFileNameWithoutExtension(p);
                if (file.Contains("PostProcessing") || file.Contains("Spawner")) continue;
                paths.Add(p);
            }
            paths.Sort(System.StringComparer.OrdinalIgnoreCase);

            // 按「族」合并：DeadGrass1_Root、DeadGrass1_Root  Variant (3) Variant……
            // 本质是同一种草的 7 张变体，之前每张一张卡片，看着像草被拆断了。
            var order = new List<string>();
            var groups = new Dictionary<string, List<string>>();
            var catOf = new Dictionary<string, string>();

            foreach (string p in paths)
            {
                string key = DecoFamilyKey(Path.GetFileNameWithoutExtension(p));
                if (string.IsNullOrEmpty(key)) key = Path.GetFileNameWithoutExtension(p);

                if (!groups.TryGetValue(key, out var list))
                {
                    list = new List<string>();
                    groups[key] = list;
                    catOf[key] = "装饰 / " + ThemeOf(p);
                    order.Add(key);
                }
                list.Add(p);
            }

            foreach (var key in order)
            {
                var variants = groups[key];
                result.Add(new PaletteEntry
                {
                    category = catOf[key],
                    name = key,
                    tip = variants.Count > 1
                        ? $"装饰 · {variants.Count} 种变体，每放一次自动换一张：\n" + string.Join("\n", variants)
                        : "装饰 prefab · " + variants[0],
                    assetPath = variants[0],
                    variants = variants,
                    setup = PlacementSetup.None,
                });
            }
        }

        /// <summary>
        /// 把 "DeadGrass1_Root  Variant (3) Variant" 归一成 "DeadGrass1"，用来判断哪些资产是同一种东西。
        /// 只抹掉变体标记（Variant / (n) / #n / 末尾的 _Root），不动名字里的编号——
        /// plantsgrass_01 和 plantsgrass_02 是两种草，不能并成一个。
        /// </summary>
        private static string DecoFamilyKey(string file)
        {
            string s = file.Replace("  ", " ").Trim();
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\s*Variant\b", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\s*\(\d+\)", "");
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\s*#\d+", "");
            s = System.Text.RegularExpressions.Regex.Replace(s, @"_Root$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
            return s;
        }

        private static void CollectDecoSprites(string root, List<PaletteEntry> result, bool isBackground)
        {
            var guids = AssetDatabase.FindAssets("t:Sprite", new[] { root });
            var paths = new List<string>();
            var seen = new HashSet<string>();
            foreach (var g in guids)
            {
                string p = AssetDatabase.GUIDToAssetPath(g);
                if (!p.EndsWith(".png") && !p.EndsWith(".jpg") && !p.EndsWith(".tga")) continue;
                if (!seen.Add(p)) continue;

                // 被 sliced 的图集（如 plant_01.png）单放第一帧意义不大，
                // 真正的植物用上面的 prefab 放；这里只收单张 sprite。
                var importer = AssetImporter.GetAtPath(p) as TextureImporter;
                if (importer != null && importer.spriteImportMode == SpriteImportMode.Multiple) continue;
                paths.Add(p);
            }
            paths.Sort(System.StringComparer.OrdinalIgnoreCase);

            // 同名不同目录（比如两个 folder 里都叫 Rainforest_02）合成一张，放的时候轮换，
            // 免得策划面对两个一模一样的卡片猜哪个才是要的
            var order = new List<string>();
            var groups = new Dictionary<string, List<string>>();
            var catOf = new Dictionary<string, string>();

            foreach (string p in paths)
            {
                string key = CleanName(Path.GetFileNameWithoutExtension(p));
                string cat = isBackground ? "背景 / " + ThemeOf(p) : "散图 / " + ThemeOf(p);
                if (!groups.TryGetValue(cat + "|" + key, out var list))
                {
                    list = new List<string>();
                    groups[cat + "|" + key] = list;
                    catOf[cat + "|" + key] = cat;
                    order.Add(cat + "|" + key);
                }
                list.Add(p);
            }

            foreach (var k in order)
            {
                var variants = groups[k];
                bool back = catOf[k].StartsWith("背景");
                result.Add(new PaletteEntry
                {
                    category = catOf[k],
                    name = k.Substring(k.IndexOf('|') + 1),
                    tip = (back ? "背景图（放到最底层）" : "散装 sprite") +
                          (variants.Count > 1 ? $" · {variants.Count} 张同名" : "") + " · " + variants[0],
                    assetPath = variants[0],
                    variants = variants,
                    setup = PlacementSetup.None,
                    isSprite = true,
                    sortOrder = back ? -6 : 2,
                });
            }
        }

        /// <summary>从路径里认主题，用于分组。</summary>
        private static string ThemeOf(string path)
        {
            string lower = path.ToLowerInvariant();
            if (lower.Contains("gobi")) return "Gobi 戈壁";
            if (lower.Contains("pond")) return "Pond 池塘";
            if (lower.Contains("rainforest")) return "Rainforest 雨林";
            if (lower.Contains("hole")) return "Hole 坑洞";
            if (lower.Contains("s0_") || lower.Contains("/s0/")) return "S0 序章";
            return "通用";
        }

        /// <summary>清掉 prefab 名里的多余空格/Variant，但保留编号以便区分多个变体。</summary>
        private static string CleanName(string file)
        {
            string s = file.Replace("  ", " ").Trim();
            s = s.Replace(" Variant", "").Trim();
            // (1)/(2) 这种编号是有意义的（同一棵草的不同变体），保留但加个 # 前缀更好认
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\s*\((\d+)\)", " #$1");
            return string.IsNullOrEmpty(s) ? file : s;
        }

        /// <summary>从 newbrick_01_10 拆出（家族 newbrick_01，后缀 10）。</summary>
        public static bool SplitTileName(string file, out string family, out int suffix)
        {
            family = null;
            suffix = -1;
            if (string.IsNullOrEmpty(file)) return false;
            int i = file.LastIndexOf('_');
            if (i <= 0 || i >= file.Length - 1) return false;
            if (!int.TryParse(file.Substring(i + 1), out suffix)) return false;
            family = file.Substring(0, i);
            return true;
        }

        /// <summary>家族名转中文，带形状描述：newbrick_01 → 方砖01（图集判读，白色剪影靠瓦片地图染色）。</summary>
        private static string TileFamilyName(string family)
        {
            if (string.IsNullOrEmpty(family)) return family;
            switch (family.Replace(" ", ""))
            {
                case "newbrick_01": return "方砖01";
                case "newbrick_02": return "方框02";
                case "newbrick_03": return "横条03";
                case "newbrick_04": return "亮点04";
                case "newbrick_06": return "碎点06";
                case "newbrick_07": return "圆角条07";
            }
            if (family.StartsWith("newbrick")) return "新砖" + family.Substring("newbrick".Length).Replace(" ", "").Replace("_", "");
            if (family.StartsWith("brick_white")) return "白砖" + family.Substring("brick_white".Length).Replace("_", "");
            if (family.StartsWith("brick_shadi")) return "沙砖" + family.Substring("brick_shadi".Length).Replace("_", "");
            if (family.StartsWith("platform_highlight")) return "平台高亮" + family.Substring("platform_highlight".Length).Replace("_", "");
            return family;
        }

        /// <summary>目录名转中文分组标题。</summary>
        private static string TileCategoryName(string dir)
        {
            switch (dir)
            {
                case "newbrick": return "新砖（白模 · 随地图染色）";
                case "shadi": return "沙砖（自带棕色纹理）";
                case "brick_white": return "白砖（自带白色纹理）";
                case "platform_highlight": return "平台高亮";
                default: return dir;
            }
        }

        /// <summary>
        /// 地块显示名：newbrick_01_0 →「新砖01 · 左端」。
        /// 只有 0/1/2/10 四件套齐全的家族才用连接语义，其它按编号叫变体。
        /// </summary>
        private static string TileDisplayName(string file, HashSet<int> smartSuffixes)
        {
            string family;
            int suffix;
            if (!SplitTileName(file, out family, out suffix)) return file;
            string zh = TileFamilyName(family);
            if (smartSuffixes != null && smartSuffixes.Contains(suffix))
            {
                string role;
                switch (suffix)
                {
                    case 0: role = "左端"; break;
                    case 1: role = "中段"; break;
                    case 2: role = "右端"; break;
                    case 10: role = "单块"; break;
                    default: role = "变体 " + suffix.ToString("00"); break;
                }
                return zh + " · " + role;
            }
            return zh + " · " + suffix.ToString("00");
        }

        private static List<PaletteEntry> ScanTiles()
        {
            var result = new List<PaletteEntry>();
            if (!AssetDatabase.IsValidFolder(TileRoot)) return result;

            foreach (var dir in AssetDatabase.GetSubFolders(TileRoot))
            {
                string cat = TileCategoryName(Path.GetFileName(dir));
                var guids = AssetDatabase.FindAssets("t:TileBase", new[] { dir });
                if (guids.Length == 0) continue;

                var paths = new List<string>();
                foreach (var g in guids) paths.Add(AssetDatabase.GUIDToAssetPath(g));
                paths.Sort(System.StringComparer.OrdinalIgnoreCase);

                // 按家族收集后缀：0/1/2/10 齐全才是一套能自动拼接的地块
                var byFamily = new Dictionary<string, HashSet<int>>();
                var repPath = new Dictionary<string, string>();
                foreach (var p in paths)
                {
                    string family; int suffix;
                    if (!SplitTileName(Path.GetFileNameWithoutExtension(p), out family, out suffix)) continue;
                    HashSet<int> set;
                    if (!byFamily.TryGetValue(family, out set)) byFamily[family] = set = new HashSet<int>();
                    set.Add(suffix);
                    if (suffix == 10) repPath[family] = p;
                }

                var emitted = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
                foreach (var p in paths)
                {
                    string file = Path.GetFileNameWithoutExtension(p);
                    string family; int suffix;
                    SplitTileName(file, out family, out suffix);

                    HashSet<int> suffixes;
                    bool smart = !string.IsNullOrEmpty(family)
                        && byFamily.TryGetValue(family, out suffixes)
                        && suffixes.Contains(0) && suffixes.Contains(1)
                        && suffixes.Contains(2) && suffixes.Contains(10);

                    // 一套砖只出一个画笔：画的时候按左右邻居自动切 0/1/2/10
                    if (smart)
                    {
                        if (!emitted.Add(family)) continue;
                        string rep = repPath[family];
                        result.Add(new PaletteEntry
                        {
                            category = "地块 / " + cat,
                            name = TileFamilyName(family),
                            tip = family + " · " + rep
                                + "\n一个画笔：左边有砖自动连左，右边有砖自动连右，两边都没有变单块"
                                + "\n新砖是白色剪影，画上去的颜色 = 瓦片地图的染色，可用上方「染色」行换章节色",
                            assetPath = rep,
                            setup = PlacementSetup.None,
                            tileFamily = family,
                            tileSuffix = -1,
                            smartPiece = true,
                            smartFamilyEntry = true,
                        });
                        continue;
                    }

                    // 没有完整四件套：保持逐个列出
                    result.Add(new PaletteEntry
                    {
                        category = "地块 / " + cat,
                        name = TileDisplayName(file, null),
                        tip = file + " · " + p,
                        assetPath = p,
                        setup = PlacementSetup.None,
                        tileFamily = family,
                        tileSuffix = suffix,
                    });
                }
            }
            return result;
        }
    }

    /// <summary>
    /// 放置模式：点一下调色板 → 进入 pending → 在 Scene 里点一下落地 → 收尾。
    /// </summary>
    public static class LevelEditorPlacement
    {
        public static PaletteEntry Pending;

        public static bool IsActive => Pending != null;

        public static void Cancel()
        {
            Pending = null;
            SceneView.RepaintAll();
        }

        public static Vector3 Snap(Vector3 world, bool snap)
        {
            if (!snap) return world;
            return new Vector3(Mathf.Round(world.x), Mathf.Round(world.y), 0f);
        }

        public static bool TryMouseWorld(Vector2 guiPos, out Vector3 world)
        {
            Ray ray = HandleUtility.GUIPointToWorldRay(guiPos);
            var plane = new Plane(Vector3.forward, Vector3.zero);
            if (plane.Raycast(ray, out float dist))
            {
                world = ray.GetPoint(dist);
                return true;
            }
            world = Vector3.zero;
            return false;
        }

        /// <summary>把东西真的放进场景。返回放置出来的根物体。</summary>
        public static GameObject Place(PaletteEntry entry, Vector3 worldPos, bool snap)
        {
            if (entry == null) return null;

            Vector3 pos = Snap(worldPos, snap);

            // 放置之前用户选中的东西 = 想跟这个新 prefab 配对的目标（比如"选墙再点按钮"）
            GameObject preselected = Selection.activeGameObject;

            GameObject go;

            if (entry.isSprite)
            {
                // 散装 sprite：新建一个干净物体，把图直接挂上去
                var sprite = entry.Sprite;
                if (sprite == null)
                {
                    Debug.LogWarning($"[关卡编辑器] 「{entry.DisplayName}」的 sprite 加载失败：{entry.CurrentPath}");
                    return null;
                }

                go = new GameObject(sprite.name);
                var sr = go.AddComponent<SpriteRenderer>();
                sr.sprite = sprite;
                sr.sortingOrder = entry.sortOrder;
            }
            else
            {
                var prefab = entry.Prefab;
                if (prefab == null)
                {
                    Debug.LogWarning($"[关卡编辑器] 「{entry.DisplayName}」不是可直接放置的 prefab：{entry.CurrentPath}");
                    return null;
                }
                go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            }

            if (go == null) return null;

            Undo.RegisterCreatedObjectUndo(go, "放置 " + entry.DisplayName);
            go.transform.position = pos;

            // 变体族别把 "DeadGrass1_Root  Variant (3) Variant" 这种原始资产名带进 Hierarchy，
            // 策划在层级里根本对不上；统一叫「DeadGrass1 #3」。
            string wantName = entry.VariantCount > 1
                ? entry.DisplayName + " #" + (entry.variantCursor + 1)
                : go.name;
            go.name = MakeUniqueName(wantName, go.transform);

            Selection.activeGameObject = go;
            EditorGUIUtility.PingObject(go);

            ApplySetup(go, entry, pos, preselected);

            // 同一族（比如那 7 张枯草）放完就轮到下一张，连点几下自然就散开了
            entry.AdvanceVariant();
            return go;
        }

        /// <summary>
        /// 起个不重名的名字。skip = 刚放进场景的自己去不算：它在生成之后再扫描，
        /// 不排掉自己的话每次都会和自身撞名，头一个放下的就成了「ButtonOnce (2)」。
        /// </summary>
        private static string MakeUniqueName(string baseName, Transform skip = null)
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            if (!scene.IsValid()) return baseName;

            var used = new HashSet<string>();
            foreach (var r in scene.GetRootGameObjects())
                foreach (var t in r.GetComponentsInChildren<Transform>(true))
                {
                    if (skip != null && t == skip) continue;
                    used.Add(t.name);
                }

            if (!used.Contains(baseName)) return baseName;

            for (int i = 2; i < 999; i++)
            {
                string candidate = $"{baseName} ({i})";
                if (!used.Contains(candidate)) return candidate;
            }
            return baseName;
        }

        private static void ApplySetup(GameObject go, PaletteEntry entry, Vector3 pos, GameObject preselected)
        {
            switch (entry.setup)
            {
                case PlacementSetup.AutoPlatform:
                {
                    var info = MechanismInfo.From(FindMechanismIn(go));
                    if (info != null && !info.HasTarget)
                    {
                        if (info.CreateTarget(new Vector3(4f, 0f, 0f)))
                            Debug.Log($"[关卡编辑器] AutoPlatform「{go.name}」已自动生成终点（默认向右 4 格），" +
                                      "在右侧面板拖距离滑杆即可改。");
                    }
                    break;
                }

                case PlacementSetup.Button:
                {
                    TryAutoBindWall(go, preselected);
                    break;
                }
            }
        }

        /// <summary>在 prefab 实例的整棵子树里找机关组件（组件不一定挂根上）。</summary>
        private static MonoBehaviour FindMechanismIn(GameObject go)
        {
            if (go == null) return null;
            foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb is AutoMoving || mb is Button_once || mb is Button_Hold || mb is Button_Multi)
                    return mb;
            }
            return null;
        }

        /// <summary>
        /// 放按钮时，如果用户事先选中了一堵墙，就顺手绑上并建终点。
        /// 这样"选墙 → 点按钮 → 落地"两个动作就能完成一套机关。
        /// </summary>
        private static void TryAutoBindWall(GameObject buttonGo, GameObject preselected)
        {
            var wall = preselected;
            if (wall == null || wall == buttonGo) return;
            if (wall.GetComponent<AutoMoving>() != null) return;

            var info = MechanismInfo.From(FindMechanismIn(buttonGo));
            if (info == null) return;
            if (info.kind != MechanismKind.ButtonOnce && info.kind != MechanismKind.ButtonHold) return;

            var so = new SerializedObject(info.comp);
            var wallProp = so.FindProperty("wall0");
            if (wallProp == null) return;

            wallProp.objectReferenceValue = wall;
            so.ApplyModifiedProperties();
            PrefabUtility.RecordPrefabInstancePropertyModifications(info.comp);

            info = MechanismInfo.From(info.comp);
            if (info != null && !info.HasTarget)
                info.CreateTarget(new Vector3(0f, 4f, 0f));

            Debug.Log($"[关卡编辑器] 已把「{wall.name}」绑给按钮「{buttonGo.name}」，并生成终点（默认向上 4 格）。");
        }
    }
}
#endif
