// UiKit.cs —— 设计系统零件：状态栏图标 / 唱臂 / 播放控制图形 / 渐变圆角
// 全部程序生成，不依赖外部文件；BuildAssets 时按当前缩放重建。

using System;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        // 状态栏与音乐控件贴图
        private Texture2D tSignal, tBatt, tWifi, tLens, tArm, tArmKnob;
        private Texture2D tCircleO, tCircleW, tTriL, tTriR, tTriDark, tPauseDark;
        // 平滑渐变（替代一条条贴，避免横向条纹）
        private Texture2D tMuHead, tMuBg;

        private void BuildUiKit()
        {
            float S = Mathf.Max(0.8f, sc);
            try
            {
                Texture2D[] old = { tSignal, tBatt, tWifi, tLens, tArm, tArmKnob, tCircleO, tCircleW, tTriL, tTriR, tTriDark, tPauseDark, tMuHead, tMuBg };
                for (int i = 0; i < old.Length; i++) if (old[i] != null) Destroy(old[i]);
            }
            catch { }

            tSignal = SignalTex(S);
            tWifi = WifiTex(S);
            tBatt = HiBattTex(S);      // 干净的描边电池（旧的 BattTex 画出来像黑方块）
            tLens = LensTex(S);
            tArm = ArmTex(S);
            tArmKnob = RoundTex((int)(16 * S), (int)(16 * S), (int)(8 * S), new Color(0.78f, 0.79f, 0.82f, 1f));

            tCircleO = CircleOutlineTex((int)(48 * S), 1.6f * S, new Color(1f, 1f, 1f, 0.92f));
            tCircleW = RoundTex((int)(48 * S), (int)(48 * S), (int)(24 * S), Color.white);

            Color darkRed = new Color(0.62f, 0.13f, 0.13f, 1f);
            tTriL = TriTex((int)(16 * S), (int)(14 * S), true, new Color(1f, 1f, 1f, 0.94f));
            tTriR = TriTex((int)(16 * S), (int)(14 * S), false, new Color(1f, 1f, 1f, 0.94f));
            tTriDark = TriTex((int)(18 * S), (int)(16 * S), false, darkRed);
            tPauseDark = PauseTex((int)(16 * S), (int)(16 * S), darkRed);

            // 网易云头部 / 播放页背景：一次性生成，绘制时拉伸，无条纹
            tMuHead = GradRoundTex((int)((PW - 16f) * S), (int)(94 * S), (int)(18 * S), NcmRed, NcmRedDark);
            tMuBg = GradRoundTex((int)((PW - 8f) * S), (int)(260 * S), (int)(26 * S),
                NcmRedDark, new Color(0.05f, 0.05f, 0.06f, 1f));
        }

        // 状态栏右侧：信号 / Wi-Fi / 电池（2× 抗锯齿，夜之城 2077 启用赛博青/绯红点缀）
        private void DrawStatusIcons(float rightX, float y)
        {
            bool onDarkInk = ChromeOnDark();
            bool cyber = (uiSkin == 5);
            bool cyberPill = cyber && (StatusBarStyle == 2);
            bool darkCtx = onDarkInk || cyberPill;
            Color ink = darkCtx ? new Color(1f, 1f, 1f, 0.96f) : new Color(0.08f, 0.09f, 0.11f, 0.96f);
            Color sigC = cyber ? (darkCtx ? C(0.000f, 0.941f, 1.000f) : C(0.008f, 0.518f, 0.780f)) : ink;
            Color batFill = cyber ? WxAcc : ink;
            Color batTxt = cyber ? Color.white : (darkCtx ? C(0.07f, 0.08f, 0.10f) : Color.white);
            Color old = GUI.color;

            // 现代 iOS 风格带电量数字的圆角胶囊电池（22×12 + 2px 电极头，完美对齐中轴）
            Rect battBody = new Rect(rightX - 24f, y, 21f, 12f);
            ApFill(battBody, 3.5f, batFill);
            ApFill(new Rect(battBody.xMax + 1f, y + 3.5f, 2f, 5f), 1f, new Color(batFill.r, batFill.g, batFill.b, 0.65f));
            GUI.Label(battBody, "86", St(8, batTxt, TextAnchor.MiddleCenter, true));

            // 信号 → Wi-Fi → 电池，间距均匀、水平中线严格对齐
            GUI.color = new Color(sigC.r, sigC.g, sigC.b, 0.94f);
            GUI.DrawTexture(new Rect(rightX - 63f, y + 0.5f, 15.5f, 11f), tSignal);
            GUI.color = new Color(sigC.r, sigC.g, sigC.b, 0.92f);
            GUI.DrawTexture(new Rect(rightX - 43.5f, y + 0.5f, 15f, 11f), tWifi);
            GUI.color = old;
        }

        // ---- 信号：2× 超采样抗锯齿 4 根圆角胶囊条 ----
        private Texture2D SignalTex(float S)
        {
            float SS = Mathf.Max(2f, S * 2f);
            int w = Mathf.Max(8, Mathf.RoundToInt(16f * SS));
            int h = Mathf.Max(6, Mathf.RoundToInt(11f * SS));
            Texture2D t = new Texture2D(w, h, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[w * h];
            float bw = 2.45f * SS;
            float r = bw * 0.5f;
            float[] xs = { 0.5f * SS, 4.5f * SS, 8.5f * SS, 12.5f * SS };
            float[] hs = { 3.8f * SS, 5.8f * SS, 8.0f * SS, 10.4f * SS };
            for (int y = 0; y < h; y++)
            {
                float py = y + 0.5f;
                for (int x = 0; x < w; x++)
                {
                    float px0 = x + 0.5f;
                    float a = 0f;
                    for (int b = 0; b < 4; b++)
                    {
                        float cx = xs[b] + r;
                        float dx = Mathf.Abs(px0 - cx);
                        if (dx > r + 1.5f) continue;
                        float bh = hs[b];
                        float cy = Mathf.Clamp(py, r, bh - r);
                        float d = Mathf.Sqrt((px0 - cx) * (px0 - cx) + (py - cy) * (py - cy)) - r;
                        float ba = Mathf.Clamp01(0.5f - d);
                        if (b == 3) ba *= 0.85f;
                        if (ba > a) a = ba;
                    }
                    px[y * w + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            }
            t.SetPixels32(px); t.Apply(false, false);
            return t;
        }

        // ---- Wi-Fi：2× 超采样抗锯齿圆点 + 两段圆头同心弧 ----
        private Texture2D WifiTex(float S)
        {
            float SS = Mathf.Max(2f, S * 2f);
            int w = Mathf.Max(8, Mathf.RoundToInt(16f * SS));
            int h = Mathf.Max(6, Mathf.RoundToInt(11f * SS));
            Texture2D t = new Texture2D(w, h, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[w * h];
            float cx = w * 0.5f;
            float dotY = 1.7f * SS;
            float[] radii = { 4.5f * SS, 7.8f * SS };
            float halfT = 0.78f * SS;
            float maxAng = 0.72f;
            for (int y = 0; y < h; y++)
            {
                float up = (y + 0.5f) - dotY;
                for (int x = 0; x < w; x++)
                {
                    float dx = (x + 0.5f) - cx;
                    float d = Mathf.Sqrt(dx * dx + up * up);
                    // 底部圆点 SDF
                    float a = Mathf.Clamp01(1.35f * SS - d + 0.5f);
                    // 两段圆头同心弧 SDF
                    float ang = Mathf.Abs(Mathf.Atan2(dx, Mathf.Max(0.001f, up)));
                    if (up > -halfT)
                    {
                        for (int k = 0; k < radii.Length; k++)
                        {
                            float rr = radii[k];
                            float dist;
                            if (ang <= maxAng)
                            {
                                dist = Mathf.Abs(d - rr) - halfT;
                            }
                            else
                            {
                                // 弧端圆帽
                                float ex = Mathf.Sin(maxAng) * rr;
                                float ey = Mathf.Cos(maxAng) * rr;
                                float cdx = Mathf.Abs(dx) - ex;
                                float cdy = up - ey;
                                dist = Mathf.Sqrt(cdx * cdx + cdy * cdy) - halfT;
                            }
                            float ba = Mathf.Clamp01(0.5f - dist);
                            if (ba > a) a = ba;
                        }
                    }
                    px[y * w + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            }
            t.SetPixels32(px); t.Apply(false, false);
            return t;
        }

        // ---- 电池：圆角外框 + 右侧小凸头 ----
        private Texture2D BattTex(float S)
        {
            int w = (int)(21 * S), h = (int)(11 * S);
            float r = 2.5f * S;
            Texture2D t = new Texture2D(w, h, TextureFormat.ARGB32, false);
            Color32[] px = new Color32[w * h];
            float bodyW = w - 2.5f * S;   // 右边留凸头
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float a = 0f;
                    if (x >= bodyW) { a = (x > bodyW && y > h * 0.3f && y < h * 0.7f && x < w) ? 0.75f : 0f; }
                    else
                    {
                        float cx = Mathf.Clamp(x, r, bodyW - 1 - r);
                        float cy = Mathf.Clamp(y, r, h - 1 - r);
                        float d = Mathf.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        float distIn = Mathf.Min(d, Mathf.Abs(r - d) > d ? d : r); // 内外都算
                        bool inside = d <= r - 1.1f * S;
                        bool ring = d <= r && d >= r - 1.2f * S;
                        a = ring ? 0.85f : (inside ? 0f : (x > r && x < bodyW - r ? (y < 1.2f * S || y > h - 1 - 1.2f * S ? 0.85f : 0f) : 0f));
                        // 上下边线
                        if (inside && (y < 1.2f * S || y > h - 1.2f * S - 1) && x > r && x < bodyW - r) a = 0.85f;
                        if (inside && (x < 1.2f * S || x > bodyW - 1.2f * S) && y > r && y < h - r) a = 0.85f;
                    }
                    px[y * w + x] = new Color32(255, 255, 255, (byte)(a * 255));
                }
            t.SetPixels32(px); t.Apply(false, false);
            return t;
        }

        // ---- 放大镜：圆环 + 斜柄 ----
        private Texture2D LensTex(float S)
        {
            int n = (int)(14 * S);
            Texture2D t = new Texture2D(n, n, TextureFormat.ARGB32, false);
            Color32[] px = new Color32[n * n];
            float r = n * 0.30f, cx = n * 0.42f, cy = n * 0.42f;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float d = Mathf.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                    float a = 0f;
                    if (d <= r && d >= r - 1.3f * S) a = 0.55f;
                    // 柄：从圆右下向角点
                    float dx = x - (cx + r * 0.75f), dy = y - (cy + r * 0.75f);
                    float along = dx + dy;           // 45° 方向
                    float perp = Mathf.Abs(dx - dy);
                    if (along > -1f * S && along < n * 0.35f && perp < 0.9f * S) a = 0.55f;
                    px[y * n + x] = new Color32(255, 255, 255, (byte)(a * 255));
                }
            t.SetPixels32(px); t.Apply(false, false);
            return t;
        }

        // ---- 唱臂：左边圆头 + 细长臂（纹理里臂朝右伸，绘制时再镜像/旋转） ----
        private Texture2D ArmTex(float S)
        {
            int w = (int)(120 * S), h = (int)(12 * S);
            Texture2D t = new Texture2D(w, h, TextureFormat.ARGB32, false);
            Color32[] px = new Color32[w * h];
            float barH = 4.4f * S, midY = h / 2f;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float a = 0f;
                    float v = 0.82f;
                    // 末端针头
                    if (x > w - 6 * S)
                    {
                        float bh = 5.5f * S;
                        if (Mathf.Abs(y - midY) < bh / 2f) { a = 1f; v = 0.55f; }
                    }
                    // 主臂
                    else if (x >= 8 * S && Mathf.Abs(y - midY) < barH / 2f)
                    {
                        a = 1f;
                        v = 0.82f - (y - midY) / barH * 0.10f;   // 轻微上亮下暗
                    }
                    px[y * w + x] = new Color(v, v, v + 0.02f, a);
                }
            t.SetPixels32(px); t.Apply(false, false);
            return t;
        }

        // ---- 圆环（描边圆） ----
        private Texture2D CircleOutlineTex(int n, float ring, Color c)
        {
            Texture2D t = new Texture2D(n, n, TextureFormat.ARGB32, false);
            Color32[] px = new Color32[n * n];
            float r = n / 2f;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float d = Mathf.Sqrt((x - r + 0.5f) * (x - r + 0.5f) + (y - r + 0.5f) * (y - r + 0.5f));
                    float a = Mathf.Clamp01(r - d + 0.5f) * Mathf.Clamp01(d - (r - ring) + 0.5f);
                    px[y * n + x] = new Color(c.r, c.g, c.b, c.a * a);
                }
            t.SetPixels32(px); t.Apply(false, false);
            return t;
        }

        // ---- 三角形（left=true 朝左） ----
        private Texture2D TriTex(int w, int h, bool left, Color c)
        {
            Texture2D t = new Texture2D(w, h, TextureFormat.ARGB32, false);
            Color32[] px = new Color32[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float hh = (h / 2f) - Mathf.Abs(y - (h - 1) / 2f);   // 该行三角形半高
                    float frac = hh / (h / 2f);                          // 0 边缘 → 1 中间
                    // 中间行整行都有，边缘行只有一个点：点在左 = 朝左
                    bool on = left ? (x >= (w - 1) * (1f - frac)) : (x <= (w - 1) * frac);
                    px[y * w + x] = on ? new Color(c.r, c.g, c.b, c.a) : new Color(0, 0, 0, 0);
                }
            t.SetPixels32(px); t.Apply(false, false);
            return t;
        }

        // ---- 暂停：两根竖条 ----
        private Texture2D PauseTex(int w, int h, Color c)
        {
            Texture2D t = new Texture2D(w, h, TextureFormat.ARGB32, false);
            Color32[] px = new Color32[w * h];
            float bw = w * 0.28f;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    bool on = (x >= w * 0.12f && x < w * 0.12f + bw) || (x >= w * 0.60f && x < w * 0.60f + bw);
                    px[y * w + x] = on ? new Color(c.r, c.g, c.b, c.a) : new Color(0, 0, 0, 0);
                }
            t.SetPixels32(px); t.Apply(false, false);
            return t;
        }

        // ---- 垂直渐变圆角矩形（App 图标用） ----
        private Texture2D GradRoundTex(int w, int h, int r, Color top, Color bot)
        {
            Texture2D t = new Texture2D(w, h, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            Color32[] px = new Color32[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float a = SqCornerAlpha(x, y, w, h, r);
                    Color c = Color.Lerp(top, bot, y / (float)(h - 1));
                    px[y * w + x] = new Color(c.r, c.g, c.b, c.a * a);
                }
            t.SetPixels32(px); t.Apply(false, false);
            return t;
        }

        // ---- 运行时小部件 ----

        // VIP / 音质小标签
        private void DrawTag(Rect r, string txt, Color c)
        {
            Color oc = GUI.color;
            GUI.color = new Color(c.r, c.g, c.b, 0.15f);
            GUI.DrawTexture(r, tPill);
            GUI.color = oc;
            if (sTag == null)
            {
                sTag = MakeStyle(9, c, FontStyle.Bold, TextClipping.Overflow);
                sTag.alignment = TextAnchor.MiddleCenter;
            }
            sTag.normal.textColor = c;
            GUI.Label(r, txt, sTag);
        }
        private GUIStyle sTag;

        // 正在播放的小律动条
        private void DrawEq(float x, float y)
        {
            Color oc = GUI.color;
            GUI.color = MuHi;
            for (int k = 0; k < 3; k++)
            {
                float ph = Time.realtimeSinceStartup * 5.2f + k * 0.85f;
                float hgt = 4f + Mathf.Abs(Mathf.Sin(ph)) * 8f;
                GUI.DrawTexture(new Rect(x + k * 4.5f, y + 12f - hgt, 2.6f, hgt), tCardWhite);
            }
            GUI.color = oc;
        }

        // 1px 分割线
        private void DrawHLine(Rect r)
        {
            Color oc = GUI.color;
            GUI.color = new Color(th.Text.r, th.Text.g, th.Text.b, darkMode ? 0.08f : 0.10f);
            GUI.DrawTexture(r, tCardWhite);
            GUI.color = oc;
        }
    }
}
