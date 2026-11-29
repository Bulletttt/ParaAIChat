// Glass.cs —— 导航层的真·毛玻璃（Dock / 音乐 tab bar）
//
// 之前只是在导航条上盖一层均匀半透明白，壁纸被洗成一片平色，所以"一点都不玻璃"。
// 现在：把同一位置的壁纸采样进玻璃贴图 → 提亮 + 轻微增饱和(vibrancy) → 上亮下暗的厚度感
// → 顶部 1px 高光 / 四周 1px 细描边 → 按圆角裁切。玻璃里是"同一块背景的模糊提亮版"，
// 四角透明露出下面更清晰的壁纸，视觉上就是隔着磨砂玻璃看背景。
// 只在贴图内容/尺寸/主题变化时重建一次，平时每帧只是一次 DrawTexture。

using System.Collections.Generic;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        // CustomBg 绘制壁纸时把当前贴图记下来，玻璃才知道要采样什么
        private Texture2D bgWallPhone = null;
        private Texture2D bgWallMusic = null;

        private readonly Dictionary<string, Texture2D> glassTex = new Dictionary<string, Texture2D>();
        private readonly Dictionary<string, string> glassKey = new Dictionary<string, string>();
        private Color32[] wallPixCache = null;
        private int wallPixId = -1;

        private Color32[] WallPixels(Texture2D wall)
        {
            if (wall == null) return null;
            int id = wall.GetInstanceID();
            if (wallPixCache != null && wallPixId == id) return wallPixCache;
            try { wallPixCache = wall.GetPixels32(); wallPixId = id; }
            catch { wallPixCache = null; wallPixId = -1; }
            return wallPixCache;
        }

        // 圆角遮罩：普通矩形用连续曲率 squircle，胶囊（半径≈半高）回退真圆弧
        private static float GlassAlpha(int x, int y, int w, int h, float r)
        {
            float cx = Mathf.Clamp(x, r, w - 1f - r);
            float cy = Mathf.Clamp(y, r, h - 1f - r);
            float dx = x - cx, dy = y - cy;
            bool roundShape = r >= Mathf.Min(w, h) * 0.48f;
            float d = roundShape
                ? Mathf.Sqrt(dx * dx + dy * dy)
                : Mathf.Sqrt(Mathf.Sqrt(dx * dx * dx * dx + dy * dy * dy * dy));
            return Mathf.Clamp01(r - d + 0.75f);
        }

        // glass：面板逻辑坐标里的矩形；wall：当前壁纸（null 时退回主题色玻璃，仍有高光层次）
        private void DrawGlass(string tag, Rect glass, Texture2D wall, float radius, Color fallback)
        {
            float S = Mathf.Max(0.8f, sc);
            int TW = Mathf.Clamp((int)(glass.width * S), 16, 1024);
            int TH = Mathf.Clamp((int)(glass.height * S), 8, 512);
            int wid = wall == null ? 0 : wall.GetInstanceID();
            string key = tag + "|" + TW + "x" + TH + "|" + wid + "|" + (darkMode ? 1 : 0)
                + "|" + radius.ToString("F1") + "|" + ColorUtility.ToHtmlStringRGBA(fallback);

            Texture2D cur = null;
            glassTex.TryGetValue(tag, out cur);
            string old = "";
            glassKey.TryGetValue(tag, out old);
            if (cur != null && old == key) { GUI.DrawTexture(glass, cur); return; }

            Color32[] wp = WallPixels(wall);
            int ww = wall == null ? 0 : wall.width;
            int wh = wall == null ? 0 : wall.height;

            Texture2D t = new Texture2D(TW, TH, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[TW * TH];
            float r = Mathf.Max(2f, radius * S);
            float panelW = Mathf.Max(1f, PW), panelH = Mathf.Max(1f, H);
            // 磨砂玻璃整体半透明：浅色主题下壁纸本来就白，全不透明会变成一块"白板"，
            // 透出一点底下的壁纸才有玻璃的层次（深色主题可以更实一点）
            float baseA = darkMode ? 0.80f : 0.46f;
            // 描边只在浅色底上画。真机深色模式的导航条靠「色块比页面略亮」分层，
            // 不靠一圈白线；深红音乐页上那圈 1px 白高光就是她说的"莫名其妙的白边"。
            // 不能拿 fallback 判断：日间主题下 NsBg() 是近白色，可音乐页实际铺的是深红
            // 自定义壁纸，一判就会把白描边又画回来。也不能用逐像素亮度（壁纸里有光斑，
            // 描边会一段有一段没有）。用 CustomBg 记下的「实际壁纸明暗」最稳。
            bool darkGlass;
            if (wall != null && wall == bgWallMusic) darkGlass = darkMode || bgIsDarkMusic;
            else if (wall != null && wall == bgWallPhone) darkGlass = darkMode || bgIsDark;
            else darkGlass = darkMode
                || (0.299f * fallback.r + 0.587f * fallback.g + 0.114f * fallback.b) < 0.35f;
            float edgeK = darkGlass ? 0f : 1f;

            for (int ty = 0; ty < TH; ty++)
            {
                // Texture2D 的 y=0 在屏幕下方。up: 0 = 玻璃底边，1 = 玻璃顶边
                float up = (ty + 0.5f) / TH;
                float screenYFromTop = glass.y + (1f - up) * glass.height;
                int wy = 0;
                if (wp != null)
                    wy = Mathf.Clamp(Mathf.RoundToInt((panelH - screenYFromTop) / panelH * (wh - 1)), 0, wh - 1);

                float hi = Mathf.Pow(up, 2.4f) * (darkMode ? 0.14f : 0.30f);
                float lowDark = 1f - Mathf.Pow(1f - up, 7f) * 0.16f;
                float edgeY = Mathf.Min(ty, TH - 1 - ty);
                bool topEdge = (TH - 1 - ty) < 2.4f;

                for (int tx = 0; tx < TW; tx++)
                {
                    Color c = fallback;
                    if (wp != null)
                    {
                        float screenX = glass.x + (tx + 0.5f) / TW * glass.width;
                        int wx = Mathf.Clamp(Mathf.RoundToInt(screenX / panelW * (ww - 1)), 0, ww - 1);
                        Color32 q = wp[wy * ww + wx];
                        c = new Color(q.r / 255f, q.g / 255f, q.b / 255f, 1f);
                    }

                    // vibrancy：先提一点饱和，再提亮，玻璃里的内容才有"透出来"的鲜活感
                    float lum = 0.299f * c.r + 0.587f * c.g + 0.114f * c.b;
                    c = Color.Lerp(new Color(lum, lum, lum, 1f), c, 1.30f);
                    c = Color.Lerp(c, Color.white, darkMode ? 0.10f : 0.20f);
                    // 磨砂雾感：稍微去饱和，玻璃才不会看起来"就是壁纸本身"
                    float fog = 0.299f * c.r + 0.587f * c.g + 0.114f * c.b;
                    c = Color.Lerp(c, new Color(fog, fog, fog, 1f), 0.10f);
                    c = Color.Lerp(c, Color.white, hi);
                    c *= lowDark;

                    // 顶部 1px 高光 + 四周 1px 细描边：强度 = 透明度 × 底色明暗。
                    // 深色底 edgeK=0 → 完全不画，白边彻底消失；浅色底才留一点点轮廓。
                    float edge = Mathf.Min(tx, TW - 1 - tx, edgeY);
                    if (topEdge && tx > r * 0.6f && tx < TW - r * 0.6f)
                        c = Color.Lerp(c, Color.white, 0.30f * baseA * edgeK);
                    else if (edge < 1.1f)
                        // 底边刻意压到最淡：玻璃底边线一旦和 Home 条挨近，就会被看成"两条杠"
                        c = Color.Lerp(c, Color.white, (ty < 1.1f ? 0.04f : 0.22f) * baseA * edgeK);

                    px[ty * TW + tx] = new Color(c.r, c.g, c.b, GlassAlpha(tx, ty, TW, TH, r) * baseA);
                }
            }

            t.SetPixels32(px);
            t.Apply(false, false);
            if (cur != null) Destroy(cur);
            glassTex[tag] = t;
            glassKey[tag] = key;
            GUI.DrawTexture(glass, t);
        }
    }
}
