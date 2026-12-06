// AppLogos.cs —— 主屏 / Dock 的 App 图标（程序生成，iOS 风格）
//
// 两层：图标底（渐变 + 内描边 + 顶部高光 + 个别图标的专属图案）和符号层（实心图形）。
// 符号画在 -1..1 的坐标系里（v 向上为正），用距离场算覆盖率，自带抗锯齿，
// 所以任何缩放下边缘都干净，也不依赖任何外部图片。
//
// 这一版的关键改动：符号从「细线描边」改成「实心块面」。真 iOS 图标的符号是填充的，
// 描边符号放大看像线框图标，这就是之前"土"的一大半来源。

using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        private Texture2D[] appGlyphs;
        private float appGlyphScale = -1f;

        // 每个图标的符号颜色（浅色底用深灰、彩色底用白）
        private static readonly Color[] GlyphInk =
        {
            Color.white,                              // 微信
            Color.white,                              // 音乐
            Color.white,                              // 相册（图案画在底色层）
            new Color(0.451f, 0.451f, 0.478f, 1f),   // 备忘录：浅底上的灰线
            Color.white,                              // 我的
            Color.white,                              // 设置
            Color.white,                              // 附近
            Color.white,                              // 世界书
            Color.white,                              // 片场
        };

        private void BuildAppGlyphs(float S)
        {
            if (appGlyphs != null && Mathf.Abs(appGlyphScale - S) < 0.01f) return;
            if (appGlyphs != null)
                for (int i = 0; i < appGlyphs.Length; i++)
                    if (appGlyphs[i] != null) Destroy(appGlyphs[i]);
            appGlyphs = new Texture2D[Apps.Length];
            for (int i = 0; i < Apps.Length; i++) appGlyphs[i] = AppGlyph(i, S);
            appGlyphScale = S;
        }

        private void DrawAppGlyph(Rect r, int i)
        {
            if (i < 0 || i >= AppIcNames.Length) return;
            float k = 0.56f;
            Rect g = new Rect(r.x + r.width * (1f - k) * 0.5f,
                r.y + r.height * (1f - k) * 0.5f, r.width * k, r.height * k);
            Texture2D luc = Ic(AppIcNames[i]);
            if (luc != null)
            {
                // 原版经典的备忘录（近白底）和极简先锋深色模式的微信（近白底）用深墨，其余用白
                Color old = GUI.color;
                bool darkInk = (uiSkin == 0 && i == 3) || (uiSkin == 4 && darkMode && i == 0);
                Color ink = darkInk ? new Color(0.12f, 0.14f, 0.18f, 1f) : Color.white;
                GUI.color = new Color(ink.r, ink.g, ink.b, old.a);
                GUI.DrawTexture(g, luc);
                GUI.color = old;
                return;
            }
            if (appGlyphs == null || i >= appGlyphs.Length || appGlyphs[i] == null) return;
            GUI.DrawTexture(g, appGlyphs[i]);
        }

        private Texture2D AppGlyph(int kind, float S)
        {
            int n = Mathf.Clamp((int)(96f * S), 64, 160);
            float[] m = new float[n * n];
            float[] cut = new float[n * n];   // 需要挖掉的部分（镜头孔、齿轮孔）

            switch (kind)
            {
                case 0:   // 微信：圆润双气泡 + 两点 + 尾巴（和 tab 图标同一套）
                    WxBubbleLogo(m, cut, n);
                    break;
                case 1:   // 音乐：实心双音符
                    GlBar(m, n, -0.30f, -0.36f, -0.30f, 0.50f, 0.115f);
                    GlBar(m, n, 0.30f, -0.22f, 0.30f, 0.62f, 0.115f);
                    GlBar(m, n, -0.30f, 0.52f, 0.32f, 0.63f, 0.145f);
                    GlDisc(m, n, -0.46f, -0.46f, 0.20f);
                    GlDisc(m, n, 0.14f, -0.32f, 0.20f);
                    break;
                case 2:   // 相册：彩色风车（图案画在底色层，这里留空）
                    break;
                case 3:   // 备忘录：三条横线（长短不一）
                    GlBar(m, n, -0.40f, 0.30f, 0.40f, 0.30f, 0.085f);
                    GlBar(m, n, -0.40f, 0.02f, 0.40f, 0.02f, 0.085f);
                    GlBar(m, n, -0.40f, -0.26f, 0.14f, -0.26f, 0.085f);
                    break;
                case 4:   // 我的：人像
                    Person(m, n, 0f, 1f);
                    break;
                case 6:   // 附近：定位罗盘环 + 中心点
                    GlDisc(m, n, 0f, 0f, 0.52f);
                    GlDisc(cut, n, 0f, 0f, 0.34f);
                    GlDisc(m, n, 0f, 0f, 0.16f);
                    break;
                case 7:   // 世界书：圆角书本轮廓 + 书脊线
                    GlRRectF(m, n, 0f, 0f, 0.42f, 0.52f, 0.10f);
                    GlBar(cut, n, -0.20f, -0.44f, -0.20f, 0.44f, 0.06f);
                    break;
                default:  // 设置：实心齿轮（环 + 8 齿，中间挖孔）
                    GlDisc(m, n, 0f, 0f, 0.44f);
                    for (int k = 0; k < 8; k++)
                    {
                        float a = (k * 45f + 22.5f) * Mathf.Deg2Rad;
                        float ca = Mathf.Cos(a), sa = Mathf.Sin(a);
                        GlBar(m, n, ca * 0.34f, sa * 0.34f, ca * 0.50f, sa * 0.50f, 0.26f);
                    }
                    GlDisc(cut, n, 0f, 0f, 0.175f);
                    break;
            }

            Texture2D t = new Texture2D(n, n, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[n * n];
            Color ink = GlyphInk[Mathf.Clamp(kind, 0, GlyphInk.Length - 1)];
            for (int i = 0; i < px.Length; i++)
            {
                float a = Mathf.Clamp01(m[i] - cut[i]);
                px[i] = new Color32((byte)(ink.r * 255f), (byte)(ink.g * 255f), (byte)(ink.b * 255f),
                    (byte)(a * 255f));
            }
            t.SetPixels32(px);
            t.Apply(false, false);
            return t;
        }

        // 人像：头 + 肩（肩用圆顶裁掉下半截，得到 iOS 那种上圆下方的轮廓）
        private void Person(float[] m, int n, float dx, float k)
        {
            GlDisc(m, n, dx, 0.26f * k, 0.265f * k);
            float f = GlFeather(n);
            for (int y = 0; y < n; y++)
            {
                float v = ((y + 0.5f) / n - 0.5f) * 2f;
                if (v < -0.72f) continue;
                for (int x = 0; x < n; x++)
                {
                    float u = ((x + 0.5f) / n - 0.5f) * 2f;
                    float du = u - dx;
                    float d = Mathf.Sqrt(du * du + (v + 0.66f * k) * (v + 0.66f * k));
                    float a = Mathf.Clamp01((0.62f * k + f - d) / f);
                    if (a > 0f) GlPut(m, y * n + x, a);
                }
            }
        }

        // ---------- 画布辅助：把覆盖率取最大值叠进遮罩 ----------
        private float GlFeather(int n) { return 2.2f / n; }

        private void GlPut(float[] m, int i, float a) { if (a > m[i]) m[i] = a; }

        private void GlLine(float[] m, int n, float u0, float v0, float u1, float v1, float w)
        {
            float du = u1 - u0, dv = v1 - v0;
            float len2 = du * du + dv * dv;
            float half = w * 0.5f, f = GlFeather(n);
            for (int y = 0; y < n; y++)
            {
                float v = ((y + 0.5f) / n - 0.5f) * 2f;
                for (int x = 0; x < n; x++)
                {
                    float u = ((x + 0.5f) / n - 0.5f) * 2f;
                    float t = len2 > 0.0001f ? Mathf.Clamp01(((u - u0) * du + (v - v0) * dv) / len2) : 0f;
                    float dx = u - (u0 + t * du), dy = v - (v0 + t * dv);
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = Mathf.Clamp01((half + f - d) / f);
                    if (a > 0f) GlPut(m, y * n + x, a);
                }
            }
        }

        // 圆头粗条（胶囊）：音符杆、齿轮齿、横线都用它
        private void GlBar(float[] m, int n, float u0, float v0, float u1, float v1, float w)
        {
            GlLine(m, n, u0, v0, u1, v1, w);
        }

        private void GlDisc(float[] m, int n, float cu, float cv, float r)
        {
            float f = GlFeather(n);
            for (int y = 0; y < n; y++)
            {
                float v = ((y + 0.5f) / n - 0.5f) * 2f;
                for (int x = 0; x < n; x++)
                {
                    float u = ((x + 0.5f) / n - 0.5f) * 2f;
                    float d = Mathf.Sqrt((u - cu) * (u - cu) + (v - cv) * (v - cv));
                    float a = Mathf.Clamp01((r + f - d) / f);
                    if (a > 0f) GlPut(m, y * n + x, a);
                }
            }
        }

        private void GlRing(float[] m, int n, float cu, float cv, float r, float w)
        {
            float half = w * 0.5f, f = GlFeather(n);
            for (int y = 0; y < n; y++)
            {
                float v = ((y + 0.5f) / n - 0.5f) * 2f;
                for (int x = 0; x < n; x++)
                {
                    float u = ((x + 0.5f) / n - 0.5f) * 2f;
                    float d = Mathf.Sqrt((u - cu) * (u - cu) + (v - cv) * (v - cv));
                    float a = Mathf.Clamp01((half + f - Mathf.Abs(d - r)) / f);
                    if (a > 0f) GlPut(m, y * n + x, a);
                }
            }
        }

        // 实心圆角矩形（SDF：先投影到圆角框内再算距离）
        private void GlRRectF(float[] m, int n, float cu, float cv, float hw, float hh, float r)
        {
            float f = GlFeather(n);
            float ix = Mathf.Max(0f, hw - r), iy = Mathf.Max(0f, hh - r);
            for (int y = 0; y < n; y++)
            {
                float v = ((y + 0.5f) / n - 0.5f) * 2f;
                for (int x = 0; x < n; x++)
                {
                    float u = ((x + 0.5f) / n - 0.5f) * 2f;
                    float qx = Mathf.Abs(u - cu) - ix;
                    float qy = Mathf.Abs(v - cv) - iy;
                    float d = Mathf.Sqrt(Mathf.Max(qx, 0f) * Mathf.Max(qx, 0f) + Mathf.Max(qy, 0f) * Mathf.Max(qy, 0f))
                        + Mathf.Min(Mathf.Max(qx, qy), 0f) - r;
                    float a = Mathf.Clamp01((f - d) / f);
                    if (a > 0f) GlPut(m, y * n + x, a);
                }
            }
        }

        // ================= 图标底 =================
        // 彩色图标：上下渐变 + 顶部一道柔光 + 1px 内描边（真机图标边缘都有这一圈，
        // 没有它就有"贴纸"感）；浅色图标改成白底 + 极淡灰描边。
        private Texture2D AppIconTex(int idx, int px)
        {
            int n = Mathf.Clamp(px, 40, 256);
            Color top, bot;
            bool pale = false;

            if (uiSkin == 0)
            {
                // 0 原版经典（保留原有灰白温柔配色）
                switch (idx)
                {
                    case 0: top = new Color(0.478f, 0.596f, 0.741f); bot = new Color(0.357f, 0.478f, 0.643f); break;
                    case 1: top = new Color(0.902f, 0.486f, 0.514f); bot = new Color(0.831f, 0.400f, 0.435f); break;
                    case 2: top = new Color(0.478f, 0.663f, 0.882f); bot = new Color(0.404f, 0.576f, 0.808f); break;
                    case 3: top = new Color(0.988f, 0.988f, 0.992f); bot = new Color(0.949f, 0.949f, 0.957f); break;
                    case 4: top = new Color(0.647f, 0.671f, 0.749f); bot = new Color(0.565f, 0.588f, 0.667f); break;
                    case 6: top = new Color(0.320f, 0.700f, 0.650f); bot = new Color(0.240f, 0.600f, 0.560f); break;
                    case 7: top = new Color(0.560f, 0.450f, 0.800f); bot = new Color(0.450f, 0.350f, 0.700f); break;
                    case 8: top = new Color(0.920f, 0.460f, 0.420f); bot = new Color(0.800f, 0.340f, 0.320f); break;
                    default: top = new Color(0.796f, 0.812f, 0.843f); bot = new Color(0.722f, 0.741f, 0.780f); break;
                }
                top = Pale(top); bot = Pale(bot);
                pale = (idx == 3);
            }
            else if (uiSkin == 1)
            {
                // 1 原生融景（Paralives 明快糖果 Bento）
                Color b;
                switch (idx)
                {
                    case 0: b = C(0.200f, 0.600f, 1.000f); break; // 微信 晴空蓝
                    case 1: b = C(0.149f, 0.722f, 0.576f); break; // 音乐 薄荷青
                    case 2: b = C(1.000f, 0.541f, 0.357f); break; // 相册 珊瑚橘
                    case 3: b = C(0.545f, 0.486f, 0.965f); break; // 备忘录 柔紫
                    case 4: b = C(0.961f, 0.722f, 0.180f); break; // 我的 暖阳黄
                    case 6: b = C(0.086f, 0.698f, 0.780f); break; // 附近 海风青
                    case 7: b = C(0.616f, 0.392f, 0.965f); break; // 世界书 星云紫
                    case 8: b = C(0.950f, 0.380f, 0.450f); break; // 片场 胶片珊瑚红
                    default: b = C(0.392f, 0.455f, 0.545f); break; // 设置 岩灰
                }
                top = Color.Lerp(b, Color.white, 0.08f);
                bot = Color.Lerp(b, Color.black, 0.07f);
            }
            else if (uiSkin == 2)
            {
                // 2 iOS 精工（旗舰高透亮色系）
                Color b;
                switch (idx)
                {
                    case 0: b = C(0.039f, 0.518f, 1.000f); break; // 微信 电光蓝
                    case 1: b = C(1.000f, 0.216f, 0.373f); break; // 音乐 玫红
                    case 2: b = C(0.686f, 0.322f, 0.871f); break; // 相册 紫罗兰
                    case 3: b = C(1.000f, 0.624f, 0.039f); break; // 备忘录 琥珀橙
                    case 4: b = C(0.204f, 0.780f, 0.349f); break; // 我的 翠绿
                    case 6: b = C(0.188f, 0.690f, 0.780f); break; // 附近 冰川青
                    case 7: b = C(0.345f, 0.337f, 0.839f); break; // 世界书 靛蓝紫
                    case 8: b = C(0.960f, 0.330f, 0.380f); break; // 片场 胶片红
                    default: b = C(0.392f, 0.455f, 0.545f); break; // 设置 钛灰
                }
                top = Color.Lerp(b, Color.white, 0.10f);
                bot = Color.Lerp(b, Color.black, 0.08f);
            }
            else if (uiSkin == 3)
            {
                // 3 奶油手账（低饱和莫兰迪温柔色系）
                Color b;
                switch (idx)
                {
                    case 0: b = C(0.467f, 0.620f, 0.525f); break; // 微信 鼠尾草绿
                    case 1: b = C(0.851f, 0.541f, 0.486f); break; // 音乐 蜜桃粉棕
                    case 2: b = C(0.788f, 0.627f, 0.388f); break; // 相册 焦糖姜黄
                    case 3: b = C(0.608f, 0.541f, 0.659f); break; // 备忘录 烟紫
                    case 4: b = C(0.494f, 0.612f, 0.722f); break; // 我的 雾霾蓝
                    case 6: b = C(0.450f, 0.640f, 0.630f); break; // 附近 青瓷灰绿
                    case 7: b = C(0.565f, 0.494f, 0.647f); break; // 世界书 薰衣草灰紫
                    case 8: b = C(0.790f, 0.490f, 0.450f); break; // 片场 陶土粉红
                    default: b = C(0.604f, 0.561f, 0.525f); break; // 设置 燕麦褐
                }
                top = Color.Lerp(b, Color.white, 0.06f);
                bot = Color.Lerp(b, Color.black, 0.05f);
            }
            else if (uiSkin == 4)
            {
                // 4 极简先锋（黑白灰工业风 + 一抹信号橙点缀）
                Color b;
                switch (idx)
                {
                    case 0: b = darkMode ? C(0.957f, 0.957f, 0.961f) : C(0.094f, 0.094f, 0.106f); break; // 微信 纯黑/纯白
                    case 1: b = C(1.000f, 0.302f, 0.176f); break; // 音乐 信号橙点缀
                    case 2: b = C(0.153f, 0.153f, 0.165f); break; // 相册 碳黑
                    case 3: b = C(0.094f, 0.094f, 0.106f); break; // 备忘录 深墨
                    case 4: b = C(0.247f, 0.247f, 0.275f); break; // 我的 铅灰
                    case 6: b = C(0.196f, 0.210f, 0.235f); break; // 附近 深石墨
                    case 7: b = C(0.145f, 0.145f, 0.185f); break; // 世界书 暗靛黑
                    default: b = C(0.322f, 0.322f, 0.357f); break; // 设置 钢灰
                }
                top = Color.Lerp(b, Color.white, 0.04f);
                bot = Color.Lerp(b, Color.black, 0.04f);
                pale = (darkMode && idx == 0);
            }
            else
            {
                // 5 赛博朋克（绯红 × 赛博青 × 战术暗红黑）
                Color b;
                switch (idx)
                {
                    case 0: b = C(0.950f, 0.180f, 0.280f); break; // 微信 霓虹绯红
                    case 1: b = C(0.000f, 0.720f, 0.800f); break; // 音乐 赛博青
                    case 2: b = C(0.800f, 0.150f, 0.310f); break; // 相册 暗玫红
                    case 3: b = C(0.180f, 0.110f, 0.160f); break; // 备忘录 战术暗紫
                    case 4: b = C(0.490f, 0.155f, 0.230f); break; // 我的 暗绯红
                    case 6: b = C(0.000f, 0.560f, 0.680f); break; // 附近 战术雷达青
                    case 7: b = C(0.520f, 0.160f, 0.680f); break; // 世界书 赛博紫
                    default: b = C(0.170f, 0.140f, 0.190f); break; // 设置 钢紫
                }
                top = Color.Lerp(b, Color.white, 0.08f);
                bot = Color.Lerp(b, Color.black, 0.12f);
            }

            Texture2D t = new Texture2D(n, n, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px32 = new Color32[n * n];
            float r = n * 0.26f;

            for (int y = 0; y < n; y++)
            {
                float ty = y / (float)(n - 1);     // 0 = 底边
                Color c = Color.Lerp(bot, top, ty);
                for (int x = 0; x < n; x++)
                {
                    float a = SqCornerAlpha(x, y, n, n, r);
                    if (a <= 0.002f) { px32[y * n + x] = new Color32(0, 0, 0, 0); continue; }
                    float u = ((x + 0.5f) / n - 0.5f) * 2f;
                    float v = ((y + 0.5f) / n - 0.5f) * 2f;
                    Color cc = c;

                    // 图案统一由 Lucide 图标在 DrawAppGlyph 里叠加，底色保持纯净
                    // 内描边：边框只有 1px，浅色底压暗、彩色底提亮一档
                    float edge = Mathf.Min(Mathf.Min(x, n - 1 - x), Mathf.Min(y, n - 1 - y));
                    if (edge < 1.1f)
                        cc = pale ? Color.Lerp(cc, new Color(0.15f, 0.15f, 0.18f), 0.07f)
                                  : Color.Lerp(cc, Color.white, 0.10f);

                    px32[y * n + x] = new Color32((byte)(Mathf.Clamp01(cc.r) * 255f),
                        (byte)(Mathf.Clamp01(cc.g) * 255f), (byte)(Mathf.Clamp01(cc.b) * 255f), (byte)(a * 255f));
                }
            }
            t.SetPixels32(px32);
            t.Apply(false, false);
            return t;
        }

        // 往灰里压一档：她喜欢的调子偏白偏灰，不要糖果色
        private Color Pale(Color c)
        {
            float l = 0.299f * c.r + 0.587f * c.g + 0.114f * c.b;
            return Color.Lerp(new Color(l, l, l, 1f), c, 0.86f);
        }

        // 圆角矩形的有符号距离（负 = 在内部），给图标里的"小照片"用
        private float RRectDist(float u, float v, float cu, float cv, float hw, float hh, float r)
        {
            float qx = Mathf.Abs(u - cu) - Mathf.Max(0f, hw - r);
            float qy = Mathf.Abs(v - cv) - Mathf.Max(0f, hh - r);
            float ax = Mathf.Max(qx, 0f), ay = Mathf.Max(qy, 0f);
            return Mathf.Sqrt(ax * ax + ay * ay) + Mathf.Min(Mathf.Max(qx, qy), 0f) - r;
        }
    }
}
