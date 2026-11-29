// VinylHi.cs —— 高清素材层
// 1) 黑胶：1024px 程序生成（细密沟槽 / 扇形反光 / 边缘倒角 / mipmap 抗锯齿）
// 2) 外部素材覆盖：数据目录 ParaAIChat.data\vinyl.png 存在时优先加载并自动裁成圆形
//    （想换照片级真实黑胶，丢一张方形 PNG 进去即可，不用改代码、不用重新编译）
// 3) 金属唱臂：银色杆 + 旋钮 + 轴心盘，替掉原来的白粗棒
// 4) 线性图标：心形 / 评论 / 刷新 / 下拉 / 手机 / 灯泡 / 铃铛 / 信息 / 更多
// 全部为 partial class 的私有方法，不改动任何播放/搜索/登录逻辑。

using System;
using System.IO;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        private Texture2D hiVinylCache;
        private string hiVinylTag = "";
        private Texture2D hiNeedleStrip, hiMetalDisc, hiKnob, hiBatt;
        private Texture2D[] hiIcons;

        private string HiDataRoot()
        {
            try { return Path.Combine(BepInEx.Paths.PluginPath, "ParaAIChat.data"); }
            catch { return Path.Combine(Environment.CurrentDirectory, "ParaAIChat.data"); }
        }

        private Texture2D HiLoadPng(string path)
        {
            try
            {
                byte[] raw = File.ReadAllBytes(path);
                Texture2D t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!UnityEngine.ImageConversion.LoadImage(t, raw)) { Destroy(t); return null; }
                t.wrapMode = TextureWrapMode.Clamp;
                t.filterMode = FilterMode.Bilinear;
                return t;
            }
            catch { return null; }
        }

        // ============ 黑胶（外部素材优先） ============
        private Texture2D HiVinyl(int n)
        {
            string p = null;
            bool exists = false;
            try
            {
                p = Path.Combine(HiDataRoot(), "vinyl.png");
                exists = File.Exists(p);
            }
            catch { }

            string tag;
            if (exists)
            {
                long ticks = 0;
                try { ticks = File.GetLastWriteTimeUtc(p).Ticks; } catch { }
                tag = p + "|" + ticks + "|" + n;
            }
            else tag = "proc|" + n;

            if (hiVinylCache != null && hiVinylTag == tag) return hiVinylCache;
            if (hiVinylCache != null) { Destroy(hiVinylCache); hiVinylCache = null; }

            Texture2D raw = exists ? HiLoadPng(p) : null;
            hiVinylCache = (raw != null) ? HiCropCircle(raw, n) : HiVinylProc(n);
            if (raw != null) Destroy(raw);
            hiVinylTag = tag;
            return hiVinylCache;   // 注意：调用方不要 Destroy 这个缓存贴图
        }

        // 外部方形图 → 圆形唱片（双线性采样 + 亚像素抗锯齿边缘）
        private Texture2D HiCropCircle(Texture2D src, int n)
        {
            Texture2D t = new Texture2D(n, n, TextureFormat.RGBA32, true);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Trilinear;
            Color[] px = new Color[n * n];
            float r = n / 2f;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float dx = x - r + 0.5f, dy = y - r + 0.5f;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = Mathf.Clamp01(r - d + 0.5f);
                    if (a <= 0f) { px[y * n + x] = new Color(0, 0, 0, 0); continue; }
                    Color c = src.GetPixelBilinear((x + 0.5f) / n, (y + 0.5f) / n);
                    c.a *= a;
                    px[y * n + x] = c;
                }
            t.SetPixels(px);
            t.Apply(true, false);
            return t;
        }

        // 程序生成的精细黑胶：细沟槽 + 双扇形反光 + 标签区 + 外沿亮边
        private Texture2D HiVinylProc(int n)
        {
            if (n < 256) n = 256;
            Texture2D t = new Texture2D(n, n, TextureFormat.RGBA32, true);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Trilinear;
            Color32[] px = new Color32[n * n];
            float r = n / 2f;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float ux = (x - r + 0.5f) / r, uy = (y - r + 0.5f) / r;
                    float d = Mathf.Sqrt(ux * ux + uy * uy);
                    float a = Mathf.Clamp01((1f - d) * r + 0.5f);
                    if (a <= 0f) { px[y * n + x] = new Color32(0, 0, 0, 0); continue; }

                    float v;
                    if (d > 0.995f) v = 0.020f;
                    else
                    {
                        // 三层不同频率的沟槽：细纹为主，分组带为辅
                        // 频率不能太高：缩到 300px 后细纹会被 mipmap 抹平，看起来像纯黑圆盘
                        float g1 = Mathf.Sin(d * Mathf.PI * 2f * 58f) * 0.5f + 0.5f;
                        float g2 = Mathf.Sin(d * Mathf.PI * 2f * 19f) * 0.5f + 0.5f;
                        float g3 = Mathf.Sin(d * Mathf.PI * 2f * 6f) * 0.5f + 0.5f;
                        v = 0.042f + g1 * 0.034f + g2 * 0.020f + g3 * 0.018f;

                        // 外圈引入区略亮
                        v += Mathf.Clamp01((d - 0.90f) / 0.09f) * 0.020f;

                        // 两道扇形反光（模拟斜上方光源）
                        float th = Mathf.Atan2(uy, ux);
                        float hl = Mathf.Pow(Mathf.Max(0f, Mathf.Cos(th - 2.25f)), 8f) * 0.26f
                                 + Mathf.Pow(Mathf.Max(0f, Mathf.Cos(th + 0.95f)), 10f) * 0.12f;
                        v += hl * Mathf.Clamp01((d - 0.28f) / 0.45f);

                        // 外沿一圈细亮边 + 最外侧倒角
                        if (d > 0.972f && d < 0.986f) v += 0.050f;
                        if (d > 0.986f) v *= 0.55f;

                        // 中心标签区（会被圆形封面盖住，只露出一圈边）
                        if (d < 0.278f)
                        {
                            v = 0.080f + (0.278f - d) * 0.035f;
                            if (d > 0.263f) v += 0.065f;
                        }
                        if (d < 0.018f) v = 0.004f;

                        // 极轻微颗粒，避免纯数字感
                        float nz = ((x * 73 + y * 151) % 17) / 17f - 0.5f;
                        v += nz * 0.009f;
                    }

                    byte rb = (byte)(Mathf.Clamp01(v * 0.97f) * 255f);
                    byte gb = (byte)(Mathf.Clamp01(v) * 255f);
                    byte bb = (byte)(Mathf.Clamp01(v * 1.13f) * 255f);
                    px[y * n + x] = new Color32(rb, gb, bb, (byte)(a * 255f));
                }
            t.SetPixels32(px);
            t.Apply(true, false);   // 生成 mipmap，缩小时不会出摩尔纹
            return t;
        }

        // ============ 金属唱臂 / 圆盘 ============
        // 竖向银色杆：横向明暗渐变 + 一条镜面高光；上段关节、下段针头
        private Texture2D HiNeedleStrip(float S)
        {
            int w = Mathf.Max(8, (int)(18 * S)), h = Mathf.Max(80, (int)(340 * S));
            Texture2D t = new Texture2D(w, h, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float u = (x + 0.5f) / w;
                    float v = 0.30f + 0.46f * Mathf.Sin(u * Mathf.PI);
                    float spec = Mathf.Exp(-Mathf.Pow((u - 0.34f) / 0.075f, 2f)) * 0.30f;
                    v = Mathf.Clamp01(v + spec);

                    // 柱体边缘
                    float edge = Mathf.Clamp01(Mathf.Min(u, 1f - u) * w * 0.9f);
                    float a = edge;

                    float fy = (y + 0.5f) / h;
                    if (fy < 0.055f || fy > 0.905f)
                    {
                        // 上/下关节：深灰金属
                        v *= 0.52f;
                        if (Mathf.Abs(fy - 0.055f) < 0.008f || Mathf.Abs(fy - 0.905f) < 0.008f) v += 0.22f;
                    }
                    if (fy > 0.965f)
                    {
                        // 针头：更暗、略窄
                        v *= 0.62f;
                        if (u > 0.78f) a = 0f;
                    }
                    px[y * w + x] = new Color32(
                        (byte)(Mathf.Clamp01(v) * 255f),
                        (byte)(Mathf.Clamp01(v) * 255f),
                        (byte)(Mathf.Clamp01(v * 1.04f + 0.01f) * 255f),
                        (byte)(Mathf.Clamp01(a) * 255f));
                }
            t.SetPixels32(px); t.Apply(false, false);
            return t;
        }

        // 轴心 / 左上配重盘：径向金属渐变 + 高光 + 外环
        private Texture2D HiMetalDisc(int n)
        {
            if (n < 16) n = 16;
            Texture2D t = new Texture2D(n, n, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[n * n];
            float r = n / 2f;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float ux = (x - r + 0.5f) / r, uy = (y - r + 0.5f) / r;
                    float d = Mathf.Sqrt(ux * ux + uy * uy);
                    float a = Mathf.Clamp01((1f - d) * r + 0.5f);
                    if (a <= 0f) { px[y * n + x] = new Color32(0, 0, 0, 0); continue; }
                    float th = Mathf.Atan2(uy, ux);
                    float v = 0.28f + 0.26f * (1f - d)
                            + Mathf.Pow(Mathf.Max(0f, Mathf.Cos(th - 2.3f)), 5f) * 0.24f * (1f - d);
                    if (d > 0.88f) v *= 0.55f;
                    else if (d > 0.79f) v += 0.18f;      // 外环亮边
                    if (d < 0.30f) v *= 0.72f;           // 中心凹
                    px[y * n + x] = new Color32(
                        (byte)(Mathf.Clamp01(v) * 255f),
                        (byte)(Mathf.Clamp01(v) * 255f),
                        (byte)(Mathf.Clamp01(v * 1.05f) * 255f),
                        (byte)(a * 255f));
                }
            t.SetPixels32(px); t.Apply(false, false);
            return t;
        }

        // 顶部旋钮：横向圆柱（上亮下暗 + 两道环纹）
        private Texture2D HiKnob(float S)
        {
            int w = Mathf.Max(10, (int)(22 * S)), h = Mathf.Max(8, (int)(18 * S));
            Texture2D t = new Texture2D(w, h, TextureFormat.ARGB32, false);
            Color32[] px = new Color32[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float u = (x + 0.5f) / w, fy = (y + 0.5f) / h;
                    float v = 0.30f + 0.52f * Mathf.Sin(u * Mathf.PI) * (1f - fy * 0.45f);
                    if (Mathf.Abs(fy - 0.22f) < 0.09f || Mathf.Abs(fy - 0.78f) < 0.09f) v *= 0.58f;
                    float a = (u > 0.04f && u < 0.96f) ? 1f : 0f;
                    px[y * w + x] = new Color32(
                        (byte)(Mathf.Clamp01(v) * 255f), (byte)(Mathf.Clamp01(v) * 255f),
                        (byte)(Mathf.Clamp01(v * 1.04f) * 255f), (byte)(a * 255f));
                }
            t.SetPixels32(px); t.Apply(false, false);
            return t;
        }

        // ============ 电池（干净描边） ============
        private Texture2D HiBattTex(float S)
        {
            int w = Mathf.Max(16, (int)(23 * S)), h = Mathf.Max(9, (int)(12 * S));
            Texture2D t = new Texture2D(w, h, TextureFormat.ARGB32, false);
            Color32[] px = new Color32[w * h];
            float bodyW = w - 3f * S;
            float t2 = 1.3f * S;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float a = 0f;
                    if (x >= bodyW)
                    {
                        if (y > h * 0.28f && y < h * 0.72f) a = 0.9f;   // 右侧凸头
                    }
                    else
                    {
                        bool border = (x < t2 || x > bodyW - t2 || y < t2 || y > h - t2);
                        if (border) a = 0.85f;
                    }
                    px[y * w + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            t.SetPixels32(px); t.Apply(false, false);
            return t;
        }

        // ============ 白色线性图标 ============
        // kind: 0 心 / 1 评论 / 2 刷新 / 3 下拉 / 4 手机 / 5 灯泡 / 6 铃 / 7 信息 / 8 三点
        private Texture2D HiIcon(int kind, float S)
        {
            int n = Mathf.Max(24, (int)(44 * S));
            Texture2D t = new Texture2D(n, n, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float u = ((x + 0.5f) / n - 0.5f) * 2f;       // -1 .. 1
                    float v = (0.5f - (y + 0.5f) / n) * 2f;       // -1 .. 1（向上为正）
                    bool on = false;

                    if (kind == 0)
                    {
                        on = HeartShape(u, v, 1f) && !HeartShape(u, v, 0.76f);
                    }
                    else if (kind == 1)
                    {
                        // 扁椭圆气泡 + 左下小尾巴（原来是个空心圆）
                        float e = (u / 0.84f) * (u / 0.84f) + ((v - 0.10f) / 0.62f) * ((v - 0.10f) / 0.62f);
                        bool ring = (e <= 1f && e >= 0.64f);
                        bool tail = (u > -0.62f && u < -0.16f && v < -0.44f && v > -0.78f &&
                                     (v + 0.78f) < (u + 0.62f) * 0.9f);
                        on = ring || tail;
                    }
                    else if (kind == 2)
                    {
                        float d = Mathf.Sqrt(u * u + v * v);
                        float th = Mathf.Atan2(v, u);
                        bool ring = (d > 0.62f && d < 0.80f && !(th > -0.35f && th < 0.85f));
                        bool arrow = (u > 0.30f && u < 0.92f && v > -0.10f && v < 0.62f &&
                                      (v - 0.10f) < (0.92f - u));
                        on = ring || arrow;
                    }
                    else if (kind == 3)
                    {
                        on = (Mathf.Abs(v + Mathf.Abs(u) * 0.86f - 0.08f) < 0.15f &&
                              Mathf.Abs(u) < 0.72f && v < 0.42f && v > -0.62f);
                    }
                    else if (kind == 4)
                    {
                        bool outer = (Mathf.Abs(u) < 0.46f && Mathf.Abs(v) < 0.82f);
                        bool inner = (Mathf.Abs(u) < 0.38f && Mathf.Abs(v) < 0.74f);
                        on = outer && !inner;
                        if (Mathf.Abs(u) < 0.16f && v < -0.73f && v > -0.86f) on = true;
                    }
                    else if (kind == 5)
                    {
                        // 灯泡：完整圆环 + 描边灯座（原来只画了断开的半圆弧）
                        float d = Mathf.Sqrt(u * u + (v - 0.18f) * (v - 0.18f));
                        on = (d > 0.46f && d < 0.62f) ||
                             (Mathf.Abs(u) < 0.28f && v > -0.72f && v < -0.44f &&
                              (Mathf.Abs(u) > 0.20f || v < -0.62f));
                    }
                    else if (kind == 6)
                    {
                        // 铃铛：上半圆 + 底边 + 铃舌
                        float d = Mathf.Sqrt(u * u + (v - 0.12f) * (v - 0.12f));
                        on = (d > 0.48f && d < 0.62f && v > -0.30f) ||
                             (Mathf.Abs(u) < 0.62f && Mathf.Abs(v + 0.42f) < 0.08f) ||
                             (Mathf.Abs(u) < 0.10f && v > -0.62f && v < -0.50f);
                    }
                    else if (kind == 7)
                    {
                        float d = Mathf.Sqrt(u * u + v * v);
                        on = (d > 0.66f && d < 0.80f) ||
                             (Mathf.Abs(u) < 0.07f && v > -0.30f && v < 0.42f) ||
                             (d < 0.09f && v < -0.42f);
                    }
                    else if (kind == 8)
                    {
                        for (int k = -1; k <= 1; k++)
                        {
                            float dx = u - k * 0.48f;
                            if (dx * dx + v * v < 0.045f) on = true;
                        }
                    }
                    px[y * n + x] = on ? new Color32(255, 255, 255, 255) : new Color32(0, 0, 0, 0);
                }
            t.SetPixels32(px); t.Apply(false, false);
            return t;
        }

        // k 越小形状越小，用于做描边（外轮廓 && !内轮廓）
        private static bool HeartShape(float u, float v, float k)
        {
            float uu = u / k, vv = v / k;
            float d1 = Mathf.Sqrt((uu + 0.34f) * (uu + 0.34f) + (vv - 0.28f) * (vv - 0.28f));
            float d2 = Mathf.Sqrt((uu - 0.34f) * (uu - 0.34f) + (vv - 0.28f) * (vv - 0.28f));
            bool lobes = (d1 < 0.46f || d2 < 0.46f);
            bool tip = (vv < 0.28f && vv > -0.82f && Mathf.Abs(uu) < (0.82f + vv) * 0.62f);
            return lobes || tip;
        }

        private void HiBuild(float S)
        {
            try
            {
                Texture2D[] old = { hiNeedleStrip, hiMetalDisc, hiKnob, hiBatt };
                for (int i = 0; i < old.Length; i++) if (old[i] != null) Destroy(old[i]);
                if (hiIcons != null)
                    for (int i = 0; i < hiIcons.Length; i++) if (hiIcons[i] != null) Destroy(hiIcons[i]);
            }
            catch { }
            hiNeedleStrip = HiNeedleStrip(S);
            hiMetalDisc = HiMetalDisc((int)(44 * S));
            hiKnob = HiKnob(S);
            hiBatt = HiBattTex(S);
            hiIcons = new Texture2D[9];
            for (int i = 0; i < hiIcons.Length; i++) hiIcons[i] = HiIcon(i, S);
        }

        private void HiIconDraw(int kind, Rect r, Color c)
        {
            if (hiIcons == null || kind < 0 || kind >= hiIcons.Length) return;
            Color o = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, hiIcons[kind]);
            GUI.color = o;
        }
    }
}
