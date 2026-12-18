var t = System.Type.GetType("ALittle.LevelEditor.LevelEditorWindow, Assembly-CSharp-Editor");
if (t == null) return "type not found";

var w = UnityEditor.EditorWindow.GetWindow(t, false, "关卡编辑器");
w.minSize = new UnityEngine.Vector2(760, 560);
w.position = new UnityEngine.Rect(60, 60, 1240, 860);
w.Show();
w.Repaint();

// 皮肤自检：圆角贴图能不能生成、九宫格边框对不对
var skin = System.Type.GetType("ALittle.LevelEditor.LevelEditorSkin, Assembly-CSharp-Editor");
if (skin == null) return "skin type not found";
var mi = skin.GetMethod("RoundedTexture", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
var tex = mi.Invoke(null, new object[] { new UnityEngine.Color(0.2f, 0.2f, 0.2f, 1f), 8f, 0f }) as UnityEngine.Texture2D;
var ring = mi.Invoke(null, new object[] { new UnityEngine.Color(1f, 1f, 1f, 0.1f), 8f, 1f }) as UnityEngine.Texture2D;

return "window=" + w.position + " tex=" + (tex != null ? tex.width + "x" + tex.height : "null")
     + " ring=" + (ring != null ? ring.width + "x" + ring.height : "null");
