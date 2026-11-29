// AppUi.cs —— 主屏除音乐/微信外的四个 app：相册 / 备忘录 / 我的账号 / 设置
//
// 设计方向（frontend-design skill §1/§7）：Brutally minimal —— 极致克制、
// 精确网格、统一 12/48/72 的留白基线，靠细线与层级而不是色块堆出精致感。
// 只换外观与排版，业务字段/存档/主题/背景配置全部沿用原来的那份。
//
// 图标来自 Lucide（ISC，见 ParaAIChat.data/icons/LICENSE-Lucide.txt）：
// 白色 + 透明底的 PNG，运行时用 GUI.color 染色，一套资源适配日夜与选中态。

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        // ==================== 开源图标资源 ====================

        private readonly Dictionary<string, Texture2D> icCache = new Dictionary<string, Texture2D>();
        private bool icMissingLogged = false;

        // 主屏八个 app 的图标名，顺序必须和 PhoneHome.Apps 一致
        private static readonly string[] AppIcNames =
        { "messages-square", "audio-lines", "images", "notebook-pen", "user-round", "settings", "compass", "book-user" };

        // 微信壳用到的图标
        private static readonly string[] WxTabIcNames =
        { "messages-square", "contact-round", "compass", "user-round" };
        private static readonly string[] WxGlyphIcNames =
        { "messages-square", "camera", "id-card", "settings" };

        private string IcDir()
        {
            try { return Path.Combine(DataRoot, "icons"); }
            catch { return Path.Combine(Environment.CurrentDirectory, "ParaAIChat.data", "icons"); }
        }

        private Texture2D Ic(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            Texture2D t;
            if (icCache.TryGetValue(name, out t)) return t;
            try
            {
                string p = Path.Combine(IcDir(), name + ".png");
                if (File.Exists(p))
                {
                    byte[] raw = File.ReadAllBytes(p);
                    t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                    if (UnityEngine.ImageConversion.LoadImage(t, raw))
                    {
                        t.wrapMode = TextureWrapMode.Clamp;
                        t.filterMode = FilterMode.Bilinear;
                        icCache[name] = t;
                        return t;
                    }
                    Destroy(t);
                }
            }
            catch { }
            icCache[name] = null;
            if (!icMissingLogged)
            {
                icMissingLogged = true;
                try { Logger.LogWarning("[ICON] 图标资源缺失，已回退内置手绘图形：" + name); } catch { }
            }
            return null;
        }

        // 染色绘制；保留外层 GUI.color 的 alpha，退出动画淡出时才不会突然实心
        // 资源里没有 chevron-down：把 chevron-right 的像素顺时针转 90° 生成一份并缓存。
        // 比用 GUIUtility.RotateAroundPivot 稳 —— 滚动视图里 GUIClip 的偏移不体现在
        // GUI.matrix 上，旋转中心一算就错，箭头会飞出卡片。
        private Texture2D IcRot90(string name)
        {
            string key = name + "-rot90";
            Texture2D t;
            if (icCache.TryGetValue(key, out t) && t != null) return t;
            Texture2D src = Ic(name);
            if (src == null) return null;
            int w = src.width, h = src.height;
            Color[] px = src.GetPixels();
            Color[] dst = new Color[px.Length];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    dst[(w - 1 - x) * h + y] = px[y * w + x];
            t = new Texture2D(h, w, TextureFormat.RGBA32, false);
            t.SetPixels(dst);
            t.Apply();
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            icCache[key] = t;
            return t;
        }

        // 界面字体（HarmonyOS Sans SC / 系统字体）没有 emoji 字形，会显示成「口」。
        // Unity 的 legacy IMGUI 字体不吃彩色 emoji 表，与其硬塞字形，不如写进来就洗掉。
        // 顺带把变体选择符、肤色、零宽连接符一起清掉，免得留下看不见的碎片。
        private string WxCleanEmoji(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            StringBuilder b = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                // 代理对：😀 这类彩色表情全在这里。Unity 的 legacy 字体按 char 取字形，
                // 超出 BMP 的根本排不出来，直接丢掉，免得留两个「口」。
                if (char.IsHighSurrogate(c)) { i++; continue; }
                if (char.IsLowSurrogate(c)) continue;
                if (c == 0xFE0F || c == 0xFE0E || c == 0x200D || c == 0x20E3) continue;
                // BMP 里的符号（★ ☆ ♥ ✓ ☀ ♪ 等）：字体真有字形就留着，没有才丢
                bool sym = (c >= 0x2190 && c <= 0x2BFF) || (c >= 0x2600 && c <= 0x27BF)
                           || c == 0x2049 || c == 0x203C || c == 0x2122;
                if (sym && (font == null || !font.HasCharacter(c))) continue;
                b.Append(c);
            }
            return b.ToString().Trim();
        }

        private void IcDraw(Rect r, string name, Color c)
        {
            Texture2D t = (name == "chevron-down") ? IcRot90("chevron-right") : Ic(name);
            if (t == null) return;
            Color old = GUI.color;
            GUI.color = new Color(c.r * old.r, c.g * old.g, c.b * old.b, c.a * old.a);
            GUI.DrawTexture(r, t);
            GUI.color = old;
        }

        // ==================== 统一组件层 ====================

        private GUIStyle apTitle, apBody, apSub, apHint, apBtn, apInput, apArea, apGhost;
        private GUIStyle apRight, apCenter, apGroup, apEmptyTx, apAvatarTx;
        private GUIStyle apSegOn, apSegOff, apBtnInk, apRowOn, apRowOff, apRowSubOn, apRowSubOff;
        private Texture2D apDot, apAvatarSq;
        private bool apBuilt = false;
        private bool apDarkBuilt = false;
        private int apSkinBuilt = -1;

        // 圆角贴图按尺寸缓存，切缩放时整批重建
        private readonly Dictionary<string, Texture2D> apRoundCache = new Dictionary<string, Texture2D>();
        private float apRoundScale = -1f;

        // 游戏内选图面板
        private bool bgPickOpen = false, bgPickMusic = false;
        private Vector2 bgPickScroll = Vector2.zero;
        private List<string> bgPickFiles = new List<string>();

        private GUIStyle St(int size, Color c, TextAnchor align, bool wrap)
        {
            GUIStyle s = new GUIStyle(GUI.skin.label);
            // 必须显式指定字体：new GUIStyle(GUI.skin.label) 会继承游戏字体，
            // 那套字体在某些机器上没有中文字形，画出来是空白（或整片乱码）。
            if (font == null) font = PickFont();
            s.font = font;
            s.fontSize = size;
            s.fontStyle = FontStyle.Normal;
            s.normal.textColor = c;
            s.hover.textColor = c;
            s.focused.textColor = c;
            s.active.textColor = c;
            s.alignment = align;
            s.clipping = TextClipping.Clip;
            s.wordWrap = wrap;
            s.padding = new RectOffset(0, 0, 0, 0);
            return s;
        }

        // 换字体后把所有依赖字体的样式重挂一遍
        private void RebuildFontStyles()
        {
            try
            {
                // 把全 App 所有常驻基础样式的 .font 原地更新，保留各自对齐与字号零错位
                GUIStyle[] core = new GUIStyle[] {
                    sTime, sClock, sStat, sTitle, sName, sSub, sBody, sNum, sNumLbl, sChevron,
                    sAvatarTxt, sBigCenter, sSubCenter, sPill, sBtnTxt, sInput, sOnAccent, sBtnPlain,
                    sAppName, sClockBig, sClockSub
                };
                for (int i = 0; i < core.Length; i++)
                    if (core[i] != null) core[i].font = font;

                // 清空各子页样式缓存标记，下一帧全部按新字体重建（聊天、群聊、朋友圈、音乐、API、反馈全同步）
                apBuilt = false;
                wxBuilt = false;
                apiStyleBuilt = false;
                chatSkinBuilt = -1;
                sBubble = null;
                momentsSkinBuilt = -1;
                wxCoverName = null;
                nsQNameOn = null;
                rmDarkBuilt = !darkMode;
                fbCacheBuilt = false;
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] rebuild font: " + e.Message); }
        }

        private void BuildAppUi()
        {
            if (apBuilt && apDarkBuilt == darkMode && apSkinBuilt == uiSkin) return;
            apBuilt = true;
            apDarkBuilt = darkMode;
            apSkinBuilt = uiSkin;
            apTitle = St(17, WxInk, TextAnchor.MiddleLeft, false);
            apBody = St(14, WxInk, TextAnchor.MiddleLeft, false);
            apSub = St(12, WxLabel, TextAnchor.MiddleLeft, false);
            apHint = St(11, WxLabel, TextAnchor.MiddleLeft, true);
            // 换行样式 + Clip 时，rect 比一行行高还矮就会一个字都不画
            // （「关掉或留空…」这类说明以前是被这样吞掉的）。改成 Overflow：宁可冒出去，也别消失。
            apHint.clipping = TextClipping.Overflow;
            apBtn = St(14, WxOnAcc, TextAnchor.MiddleCenter, false);
            apInput = St(14, WxInk, TextAnchor.MiddleLeft, false);
            apArea = St(13, WxInk, TextAnchor.UpperLeft, true);
            apRight = St(12, WxLabel, TextAnchor.MiddleRight, false);
            apCenter = St(12, WxLabel, TextAnchor.MiddleCenter, false);
            apGroup = St(11, WxLabel, TextAnchor.MiddleLeft, false);
            apGhost = St(14, WxGhost, TextAnchor.MiddleLeft, false);
            apGhost.clipping = TextClipping.Overflow;
            apEmptyTx = St(14, WxInk, TextAnchor.MiddleCenter, false);
            apAvatarTx = St(24, WxOnAcc, TextAnchor.MiddleCenter, false);
            // 分段控件：选中与未选必须同一套对齐，只换颜色。
            // 以前选中居中、未选左对齐，切夜间时「小 / 中 / 关」贴边被裁成半截。
            apSegOn = St(14, WxOnAcc, TextAnchor.MiddleCenter, false);
            apSegOff = St(14, WxInk, TextAnchor.MiddleCenter, false);
            apBtnInk = St(14, WxInk, TextAnchor.MiddleCenter, false);
            apSegOn.clipping = TextClipping.Overflow;
            apSegOff.clipping = TextClipping.Overflow;
            apBtnInk.clipping = TextClipping.Overflow;
            apRowOn = St(14, WxOnAcc, TextAnchor.MiddleLeft, false);
            apRowOff = St(14, WxInk, TextAnchor.MiddleLeft, false);
            apRowSubOn = St(11, WxOnAcc, TextAnchor.MiddleLeft, false);
            apRowSubOff = St(11, WxSub, TextAnchor.MiddleLeft, false);
            if (apDot == null) apDot = RoundTex(24, 24, 12, Color.white);
            if (apAvatarSq == null) apAvatarSq = RoundTex(48, 48, 8, Color.white);
            apiLink = null;      // 文字链颜色跟着主题走，重建后要重新生成
        }

        private void ApBg()
        {
            if (IsTabletView())
            {
                ApFill(PanelRect, 26f, WxBg);
                return;
            }
            // 面板底色必须带圆角。以前这里铺一张方形纯色，把 tPanel 的四角填实了，
            // 所以设置 / 相册 / 备忘录 / 我的看着像一台直角屏。
            // tPanel 本来就是按当前主题生成的整屏圆角贴图，颜色与 WxBg 完全一致，
            // 直接复用即可；保留外层 alpha，转场淡出时才不会突然实心。
            Color o = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, o.a);
            GUI.DrawTexture(PanelRect, tPanel);
            GUI.color = o;
        }

        // 白色圆角贴图按尺寸缓存，用 GUI.color 染成任意主题色。
        // 卡片、分段、按钮都走这里，不再用 Texture2D.whiteTexture 铺方块。
        private Texture2D ApRound(float w, float h, float r)
        {
            float s = Mathf.Max(0.6f, sc);
            if (Mathf.Abs(apRoundScale - s) > 0.01f)
            {
                foreach (var kv in apRoundCache) if (kv.Value != null) Destroy(kv.Value);
                apRoundCache.Clear(); apRoundScale = s;
            }
            string key = Mathf.RoundToInt(w) + "x" + Mathf.RoundToInt(h) + "r" + Mathf.RoundToInt(r);
            Texture2D t;
            if (apRoundCache.TryGetValue(key, out t) && t != null) return t;
            t = RoundTex(Mathf.Max(2, Mathf.RoundToInt(w * s)),
                         Mathf.Max(2, Mathf.RoundToInt(h * s)),
                         Mathf.Max(1, Mathf.RoundToInt(r * s)), Color.white);
            apRoundCache[key] = t;
            return t;
        }

        private void ApFill(Rect r, float radius, Color c)
        {
            Texture2D t = ApRound(r.width, r.height, radius);
            if (t == null) return;
            Color o = GUI.color;
            GUI.color = new Color(c.r * o.r, c.g * o.g, c.b * o.b, c.a * o.a);
            GUI.DrawTexture(r, t);
            GUI.color = o;
        }

        private void ApCard(Rect r)
        {
            if (uiSkin == 5)
            {
                // 夜之城 2077：45° 斜切角战术卡片 + 1px 霓虹绯红描边
                float s = Mathf.Max(0.6f, sc);
                if (Mathf.Abs(apFieldScale - s) > 0.01f)
                {
                    foreach (var kv in apFieldCache) if (kv.Value != null) Destroy(kv.Value);
                    apFieldCache.Clear(); apFieldScale = s;
                }
                int pw = Mathf.Max(4, Mathf.RoundToInt(r.width * s));
                int ph = Mathf.Max(4, Mathf.RoundToInt(r.height * s));
                int cut = Mathf.Max(4, Mathf.RoundToInt(10f * s));
                string key = "ch" + pw + "x" + ph + "c" + cut + (darkMode ? "d" : "l");
                Texture2D t;
                if (!apFieldCache.TryGetValue(key, out t) || t == null)
                {
                    t = ChamferTex(pw, ph, cut, WxFloat, WxLine, true);
                    apFieldCache[key] = t;
                }
                Color o = GUI.color;
                GUI.color = new Color(1f, 1f, 1f, o.a);
                GUI.DrawTexture(r, t);
                GUI.color = o;
                return;
            }
            // 浅色主题下卡片是白的、页面也是浅的，不描边就完全看不出卡片在哪。
            // 外圈 1px、深一个色号的线，两种主题下轮廓都清楚。
            ApFill(new Rect(r.x - 1f, r.y - 1f, r.width + 2f, r.height + 2f), 15f, WxLine);
            ApFill(r, 14f, WxFloat);
        }

        // 输入框 / 下拉的统一表面：单张精确 SDF 描边贴图，四边等厚、任意缩放绝不偏歪
        private readonly Dictionary<string, Texture2D> apFieldCache = new Dictionary<string, Texture2D>();
        private float apFieldScale = -1f;

        private void ApField(Rect r, float radius, bool focus)
        {
            float s = Mathf.Max(0.6f, sc);
            if (Mathf.Abs(apFieldScale - s) > 0.01f)
            {
                foreach (var kv in apFieldCache) if (kv.Value != null) Destroy(kv.Value);
                apFieldCache.Clear(); apFieldScale = s;
            }
            Color edge = focus ? WxAcc : WxLine;
            Color fill = WxInput;
            int pw = Mathf.Max(4, Mathf.RoundToInt(r.width * s));
            int ph = Mathf.Max(4, Mathf.RoundToInt(r.height * s));
            int pr = Mathf.Max(1, Mathf.RoundToInt(radius * s));
            string key = pw + "x" + ph + "r" + pr + (focus ? "f" : "n") + (darkMode ? "d" : "l") + "s" + uiSkin;
            Texture2D t;
            if (!apFieldCache.TryGetValue(key, out t) || t == null)
            {
                t = AsymBubbleTex(pw, ph, pr, pr, true, fill, edge, true);
                apFieldCache[key] = t;
            }
            Color o = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, o.a);
            GUI.DrawTexture(r, t);
            GUI.color = o;
        }

        // 空输入框里的示例文字：画在底色之后、TextField 之前，一打字就让位
        private void ApGhostTx(Rect r, string text, string cur)
        {
            if (!string.IsNullOrEmpty(cur) || string.IsNullOrEmpty(text)) return;
            if (apGhost != null) apGhost.clipping = TextClipping.Clip;
            GUI.Label(r, text, apGhost);
        }

        private void ApLine(float x, float y, float w)
        {
            GUI.color = WxLine;
            GUI.DrawTexture(new Rect(x, y, w, 0.7f), Texture2D.whiteTexture);
            GUI.color = Color.white;
        }

        private void ApGap(float x, float y, float w, float h)
        {
            GUI.color = WxGap;
            GUI.DrawTexture(new Rect(x, y, w, h), Texture2D.whiteTexture);
            GUI.color = Color.white;
        }

        // 圆形返回钮 + 单行标题（可带副标题）；点击区 44×44，符合可点击目标下限
        private void ApBack(float top, string title, string sub, Action onBack)
        {
            float px = PanelRect.x + PAD;
            Rect circle = new Rect(px, top, 30f, 30f);
            WxBackBtn(circle);
            if (GUI.Button(new Rect(px - 7f, top - 7f, 44f, 44f), GUIContent.none, GUIStyle.none) && onBack != null)
                onBack();
            float w = (PanelRect.width > 10f ? PanelRect.width : PW) - PAD * 2f - 46f;
            GUI.Label(new Rect(px + 42f, top - 2f, w, 24f), title, apTitle);
            // 17 号标题在 24 高的框里垂直居中，实际占到 top+20 左右；
            // 副标题原来也从 top+20 开始，两行字正好贴在一起，看着像叠了。
            if (!string.IsNullOrEmpty(sub))
                GUI.Label(new Rect(px + 42f, top + 23f, w, 16f), sub, apSub);
        }

        private void ApSection(float x, float y, string text)
        {
            GUI.Label(new Rect(x, y, 200f, 18f), text, apGroup);
        }

        private void ApButton(Rect r, string text, Action act, bool primary)
        {
            // 次要按钮的底色在浅色主题下就是白色，和页面几乎一样 —— 不描边会"消失"，
            // 旁边的主按钮孤零零一个，看着像错位。描一圈 1px 就稳了。
            if (!primary) ApFill(new Rect(r.x - 1f, r.y - 1f, r.width + 2f, r.height + 2f), 11f, WxLine);
            ApFill(r, 10f, primary ? WxAcc : WxFloat);
            GUI.Label(r, text, primary ? apSegOn : apBtnInk);
            if (GUI.Button(r, GUIContent.none, GUIStyle.none) && act != null) act();
        }

        private void ApSeg(Rect r, string[] opts, int sel, Action<int> onPick)
        {
            // 先铺一整条浅色底，再把选中的那块盖上去。
            // 以前未选中那块用卡片色填充，在白色卡片上等于隐形，
            // 只剩右边一块蓝色浮着 —— 看着就像"开关歪了"。
            ApFill(r, 8f, darkMode ? new Color(0.22f, 0.235f, 0.27f, 1f)
                                   : new Color(0.918f, 0.925f, 0.937f, 1f));
            float w = (r.width - (opts.Length - 1) * 4f) / opts.Length;
            for (int i = 0; i < opts.Length; i++)
            {
                Rect b = new Rect(r.x + i * (w + 4f), r.y, w, r.height);
                if (i == sel) ApFill(b, 8f, WxAcc);
                GUI.Label(b, opts[i], i == sel ? apSegOn : apSegOff);
                if (i != sel && GUI.Button(b, GUIContent.none, GUIStyle.none) && onPick != null) onPick(i);
            }
        }

        private readonly Dictionary<string, float> apSwitchAnim = new Dictionary<string, float>();
        private Texture2D apKnobTex;
        private Texture2D apTrackTex;

        // 88×48 与 48×48 同源 SDF 烘焙：轨道高 24、滑块外框高 24，上下左右圆心 100% 绝对同心
        private Texture2D GetApTrackTex()
        {
            if (apTrackTex != null) return apTrackTex;
            const int W = 88, H = 48;
            Texture2D t = new Texture2D(W, H, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[W * H];
            float cy = (H - 1) * 0.5f;   // 23.5
            float cxL = cy;              // 23.5
            float cxR = (W - 1) - cy;    // 63.5
            float rad = cy - 1.5f;       // 22.0（四周留 1.5px 抗锯齿余量）
            for (int y = 0; y < H; y++)
            {
                float dy = y - cy;
                for (int x = 0; x < W; x++)
                {
                    float cx = Mathf.Clamp(x, cxL, cxR);
                    float dx = x - cx;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = Mathf.Clamp01(rad + 0.75f - d);
                    px[y * W + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            }
            t.SetPixels32(px);
            t.Apply(false, false);
            apTrackTex = t;
            return apTrackTex;
        }

        private Texture2D GetApKnobTex()
        {
            if (apKnobTex != null) return apKnobTex;
            const int N = 48;
            Texture2D t = new Texture2D(N, N, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[N * N];
            float half = (N - 1) * 0.5f; // 23.5（与轨道左右半圆圆心完全一致！）
            float rad = half - 6.0f;     // 17.5（相对轨道 22.0 留出严格均匀的 4.5px / 2.25dp 边距）
            for (int y = 0; y < N; y++)
            {
                float dy = y - half;
                for (int x = 0; x < N; x++)
                {
                    float dx = x - half;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = Mathf.Clamp01(rad + 0.75f - d);
                    px[y * N + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            }
            t.SetPixels32(px);
            t.Apply(false, false);
            apKnobTex = t;
            return apKnobTex;
        }

        // 现代滑动开关（轨道与滑块共享同源 SDF 圆心，任意缩放下 100% 绝对同心不偏歪）
        private void ApSwitch(Rect r, bool on, Action<bool> onToggle, string key = null)
        {
            float sw = 44f, sh = 24f;
            Rect tr = new Rect(Mathf.Round(r.xMax - sw), Mathf.Round(r.y + (r.height - sh) * 0.5f), sw, sh);
            float target = on ? 1f : 0f;
            float t = target;
            if (!string.IsNullOrEmpty(key))
            {
                float cur;
                if (!apSwitchAnim.TryGetValue(key, out cur)) cur = target;
                if (Event.current.type == EventType.Repaint)
                {
                    cur = Mathf.MoveTowards(cur, target, Time.unscaledDeltaTime * 9.5f);
                    apSwitchAnim[key] = cur;
                }
                t = cur;
            }
            Color offTrack = darkMode ? new Color(0.24f, 0.255f, 0.30f, 1f) : new Color(0.82f, 0.84f, 0.87f, 1f);
            Color trackCol = Color.Lerp(offTrack, WxAcc, t);
            Color old = GUI.color;
            GUI.color = new Color(trackCol.r, trackCol.g, trackCol.b, trackCol.a * old.a);
            GUI.DrawTexture(tr, GetApTrackTex());

            // 滑块 Rect 与轨道等高（24×24），左右端点精准落在 tr.x 和 tr.xMax - sh，圆心与轨道半圆 100% 重合
            float kx = Mathf.Lerp(tr.x, tr.xMax - sh, t);
            GUI.color = new Color(1f, 1f, 1f, old.a);
            GUI.DrawTexture(new Rect(kx, tr.y, sh, sh), GetApKnobTex());
            GUI.color = old;

            // 点击热区略微外扩，手感更好
            Rect hit = new Rect(tr.x - 4f, tr.y - 4f, tr.width + 8f, tr.height + 8f);
            if (GUI.Button(hit, GUIContent.none, GUIStyle.none) && onToggle != null)
                onToggle(!on);
        }

        // 细轨道 + 圆点滑块，点击/拖动都生效；沿用原来的 0~1 值域
        private void ApSlider(Rect r, string label, float v, Action<float> onSet)
        {
            GUI.Label(new Rect(r.x, r.y, r.width - 48f, 18f), label, apBody);
            GUI.Label(new Rect(r.x + r.width - 44f, r.y, 44f, 18f),
                      Mathf.RoundToInt(Mathf.Clamp01(v) * 100f) + "%", apRight);
            Rect tr = new Rect(r.x, r.y + 23f, r.width, 3f);
            GUI.color = WxLine;
            GUI.DrawTexture(tr, Texture2D.whiteTexture);
            GUI.color = WxAcc;
            GUI.DrawTexture(new Rect(tr.x, tr.y, tr.width * Mathf.Clamp01(v), 3f), Texture2D.whiteTexture);
            if (apDot != null)
                GUI.DrawTexture(new Rect(tr.x + tr.width * Mathf.Clamp01(v) - 6f, tr.y - 4.5f, 12f, 12f), apDot);
            GUI.color = Color.white;

            Rect hit = new Rect(tr.x - 8f, tr.y - 14f, tr.width + 16f, 30f);
            Vector2 p = Event.current.mousePosition;
            int id = GUIUtility.GetControlID(FocusType.Passive);
            EventType et = Event.current.type;
            if (et == EventType.MouseDown && hit.Contains(p))
            {
                GUIUtility.hotControl = id;
                if (onSet != null) onSet(Mathf.Clamp01((p.x - tr.x) / tr.width));
                Event.current.Use();
            }
            else if (et == EventType.MouseDrag && GUIUtility.hotControl == id)
            {
                if (onSet != null) onSet(Mathf.Clamp01((p.x - tr.x) / tr.width));
                Event.current.Use();
            }
            else if (et == EventType.MouseUp && GUIUtility.hotControl == id)
            {
                GUIUtility.hotControl = 0;
                Event.current.Use();
            }
        }

        private void ApIconRow(Rect r, string icon, string title, string sub, Action act)
        {
            ApCard(r);
            IcDraw(new Rect(r.x + 19f, r.y + (r.height - 34f) * 0.5f, 34f, 34f), icon, WxAcc);
            GUI.Label(new Rect(r.x + 72f, r.y + 8f, r.width - 110f, 22f), title, apBody);
            if (!string.IsNullOrEmpty(sub))
                GUI.Label(new Rect(r.x + 72f, r.y + 29f, r.width - 110f, 18f), sub, apSub);
            IcDraw(new Rect(r.x + r.width - 26f, r.y + (r.height - 16f) * 0.5f, 16f, 16f),
                   "chevron-right", WxDim);
            if (GUI.Button(r, GUIContent.none, GUIStyle.none) && act != null) act();
        }

        private void ApEmpty(Rect area, string icon, string title, string sub)
        {
            float cx = area.x + area.width * 0.5f;
            IcDraw(new Rect(cx - 24f, area.y + 24f, 48f, 48f), icon, WxDim);
            GUI.Label(new Rect(area.x + 16f, area.y + 84f, area.width - 32f, 22f), title, apEmptyTx);
            GUI.Label(new Rect(area.x + 24f, area.y + 108f, area.width - 48f, 40f), sub, apCenter);
        }

        // ==================== 设置 ====================

        private Vector2 setScroll = Vector2.zero;

        private void UiSettings(float top)
        {
            ApBg();
            BuildAppUi();
            if (bgPickOpen) { DrawBgBrowse(top); return; }

            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;

            // 独占子视图：界面字体选择页（点进后完全接管，绝不与下层设置撞点击）
            if (fontPickerOpen)
            {
                DrawFontPickerPage(top, px, pw);
                return;
            }

            // 标题栏固定，内容整页可滚：设置项只会越加越多（AI、记忆、语音都还没进来）
            ApBack(top + 6f, "设置", "AI、外观、背景与数据", delegate { page = 0; });

            float viewTop = top + 56f;
            float viewH = H - (viewTop - PanelRect.y) - 8f;
            if (viewH < 100f) viewH = 100f;
            Rect view = new Rect(px, viewTop, pw, viewH);
            float cw = pw - 8f;
            float histExtra = fbHistoryOpen ? (48f + Mathf.Min(fbHistory.Count, 8) * 44f + (fbHistory.Count == 0 ? 34f : 0f)) : 0f;
            float contentH = 1572f + histExtra;
            setScroll = DragScroll("settings", view, setScroll, contentH);
            setScroll = GUI.BeginScrollView(view, setScroll, new Rect(0f, 0f, cw, contentH),
                                            false, false, GUIStyle.none, GUIStyle.none);

            float y = 2f;

            ApSection(0f, y, "AI 对话"); y += 22f;
            ApIconRow(new Rect(0f, y, cw, 58f), "messages-square", "对话接口",
                      ApiStatusLine() + " · 地址、Key、模型都在这填",
                      delegate { OpenApiPage(); });
            y += 68f;
            ApIconRow(new Rect(0f, y, cw, 58f), "camera", "朋友圈设置",
                      "评论上限 " + MoCommentMaxTok + " · 提示词可自定义",
                      delegate { OpenMomentsSettings(9); });
            y += 68f;
            ApIconRow(new Rect(0f, y, cw, 58f), "search", "诊断与报错",
                      DiagStatusLine(),
                      delegate { OpenDiagPage(); });
            y += 68f;

            // 聊天行为：发送方式 + 回复风格
            float cChat = 148f;
            ApCard(new Rect(0f, y, cw, cChat));
            GUI.Label(new Rect(16f, y + 12f, 180f, 22f), "发送后自动回复", apBody);
            ApSwitch(new Rect(cw - 62f, y + 10f, 46f, 28f), AutoReplyOnSend,
                  delegate (bool v)
                  {
                      if (autoReplyCfg != null) { autoReplyCfg.Value = v; Config.Save(); }
                  }, "set_autoreply");
            ApLine(16f, y + 46f, cw - 32f);
            GUI.Label(new Rect(16f, y + 56f, 150f, 22f), "回复风格", apBody);
            int st = (replyStyleCfg == null) ? 1 : Mathf.Clamp(replyStyleCfg.Value, 0, 2);
            ApSeg(new Rect(cw - 190f, y + 54f, 174f, 28f), new string[] { "话多", "正常", "冷淡" }, st,
                  delegate (int i)
                  {
                      if (replyStyleCfg != null) { replyStyleCfg.Value = i; Config.Save(); }
                  });
            ApLine(16f, y + 92f, cw - 32f);
            GUI.Label(new Rect(16f, y + 102f, 180f, 22f), "抢话过滤", apBody);
            bool strict = (gcStrictCfg == null) || gcStrictCfg.Value;
            ApSwitch(new Rect(cw - 62f, y + 100f, 46f, 28f), strict,
                  delegate (bool v)
                  {
                      if (gcStrictCfg != null) { gcStrictCfg.Value = v; Config.Save(); }
                  }, "set_strict");
            y += cChat + 18f;

            // 主动互动与游戏本体反哺
            ApSection(0f, y, "主动互动与游戏联动"); y += 22f;
            float histListH = fbHistoryOpen
                ? (36f + (fbHistory.Count == 0 ? 34f : Mathf.Min(fbHistory.Count, 8) * 44f))
                : 0f;
            float cLink = 240f + histListH;
            ApCard(new Rect(0f, y, cw, cLink));
            GUI.Label(new Rect(16f, y + 12f, 180f, 22f), "市民主动发微信", apBody);
            ApSwitch(new Rect(cw - 62f, y + 10f, 46f, 28f), ProactiveOn,
                  delegate (bool v) { InitProactiveCfg(); cfgProactiveOn.Value = v; Config.Save(); }, "set_pro_on");
            ApLine(16f, y + 46f, cw - 32f);

            GUI.Label(new Rect(16f, y + 56f, 110f, 22f), "主动冷却", apBody);
            int[] cds = new int[] { 3, 8, 15, 30 };
            int cdIdx = 1;
            int curCd = ProactiveCooldownMin;
            for (int ci = 0; ci < cds.Length; ci++) if (curCd == cds[ci]) { cdIdx = ci; break; }
            ApSeg(new Rect(cw - 196f, y + 54f, 180f, 28f), new string[] { "3分", "8分", "15分", "30分" }, cdIdx,
                  delegate (int i) { InitProactiveCfg(); cfgProactiveCooldownMin.Value = cds[i]; Config.Save(); });
            ApLine(16f, y + 92f, cw - 32f);

            GUI.Label(new Rect(16f, y + 102f, 180f, 22f), "聊天情绪反哺游戏", apBody);
            ApSwitch(new Rect(cw - 62f, y + 100f, 46f, 28f), FeedbackEmotionOn,
                  delegate (bool v) { InitFeedbackCfg(); cfgFeedbackEmotion.Value = v; Config.Save(); }, "set_fb_emo");
            ApLine(16f, y + 138f, cw - 32f);

            GUI.Label(new Rect(16f, y + 148f, 180f, 22f), "聊天好感反哺游戏", apBody);
            ApSwitch(new Rect(cw - 62f, y + 146f, 46f, 28f), FeedbackRelationOn,
                  delegate (bool v) { InitFeedbackCfg(); cfgFeedbackRelation.Value = v; Config.Save(); }, "set_fb_rel");
            ApLine(16f, y + 184f, cw - 32f);

            // 通知与反馈历史记录入口（随时回看关系涨跌/情绪反哺/红包/主动消息）
            Rect histRow = new Rect(0f, y + 188f, cw, 46f);
            GUI.Label(new Rect(16f, histRow.y + 12f, 180f, 22f),
                "通知与反馈记录 (" + fbHistory.Count + ")", apBody);
            GUI.Label(new Rect(cw - 92f, histRow.y + 12f, 60f, 22f),
                fbHistoryOpen ? "收起" : "查看", St(12, WxAcc, TextAnchor.MiddleRight, true));
            IcDraw(new Rect(cw - 28f, histRow.y + 15f, 16f, 16f),
                fbHistoryOpen ? "chevron-down" : "chevron-right", WxDim);
            if (GUI.Button(histRow, GUIContent.none, GUIStyle.none))
                fbHistoryOpen = !fbHistoryOpen;

            if (fbHistoryOpen)
            {
                float hy = y + 236f;
                ApLine(16f, hy, cw - 32f);
                hy += 6f;
                GUI.Label(new Rect(16f, hy, cw - 80f, 20f), "最近通知（最新在前）", apHint);
                if (fbHistory.Count > 0)
                {
                    Rect clrR = new Rect(cw - 64f, hy, 48f, 20f);
                    GUI.Label(clrR, "清空", St(11, C(0.86f, 0.30f, 0.30f), TextAnchor.MiddleRight, true));
                    if (GUI.Button(clrR, GUIContent.none, GUIStyle.none)) fbHistory.Clear();
                }
                hy += 24f;
                if (fbHistory.Count == 0)
                {
                    GUI.Label(new Rect(16f, hy + 4f, cw - 32f, 22f), "暂无通知记录", apHint);
                }
                else
                {
                    int showN = Mathf.Min(fbHistory.Count, 8);
                    for (int hi = 0; hi < showN; hi++)
                    {
                        FbToastItem h = fbHistory[hi];
                        ApFill(new Rect(16f, hy + 6f, 3f, 28f), 1.5f, h.accent);
                        GUI.Label(new Rect(26f, hy + 2f, cw - 78f, 18f),
                            WxClip(h.title, 22), St(12, WxInk, TextAnchor.MiddleLeft, true));
                        GUI.Label(new Rect(cw - 52f, hy + 2f, 36f, 18f),
                            h.timeStr, St(10, WxDim, TextAnchor.MiddleRight, false));
                        GUI.Label(new Rect(26f, hy + 20f, cw - 42f, 16f),
                            WxClip(h.sub, 28), St(10, WxSub, TextAnchor.MiddleLeft, false));
                        hy += 44f;
                    }
                }
            }
            y += cLink + 18f;

            ApSection(0f, y, "外观"); y += 22f;
            float c1 = 350f;
            ApCard(new Rect(0f, y, cw, c1));
            GUI.Label(new Rect(16f, y + 12f, 110f, 22f), "主题", apBody);
            ApSeg(new Rect(cw - 142f, y + 10f, 126f, 28f), new string[] { "夜间", "日间" },
                  darkMode ? 0 : 1, delegate (int i)
                  {
                      darkMode = (i == 0);
                      ApplyTheme();
                      try { if (darkCfg != null) { darkCfg.Value = darkMode; Config.Save(); } } catch { }
                  });

            // 视觉风格：6 套内置皮肤（含原版经典 + 夜之城 2077），整齐 2×3 网格即时切换
            ApLine(16f, y + 46f, cw - 32f);
            GUI.Label(new Rect(16f, y + 54f, cw - 32f, 20f), "视觉风格", apBody);
            float skGap = 6f;
            float skW3 = (cw - 32f - skGap * 2f) / 3f;
            Color skIdleBg = darkMode ? new Color(WxInput.r, WxInput.g, WxInput.b, 1f)
                                      : new Color(0.935f, 0.940f, 0.948f, 1f);
            for (int si = 0; si < UiSkinNames.Length; si++)
            {
                int row = si / 3;
                int col = si % 3;
                Rect sr = new Rect(16f + col * (skW3 + skGap), y + 78f + row * 34f, skW3, 28f);
                bool on = (uiSkin == si);
                if (!on) ApFill(new Rect(sr.x - 1f, sr.y - 1f, sr.width + 2f, sr.height + 2f), 9f, WxLine);
                ApFill(sr, 8f, on ? WxAcc : skIdleBg);
                GUI.Label(sr, UiSkinNames[si], on ? apSegOn : apSegOff);
                if (!on && GUI.Button(sr, GUIContent.none, GUIStyle.none))
                    SetUiSkin(si);
            }

            // 状态栏风格：4 套可选（每套均带 2077 赛博朋克专属皮肤）
            ApLine(16f, y + 148f, cw - 32f);
            GUI.Label(new Rect(16f, y + 158f, 64f, 22f), "状态栏", apBody);
            ApSeg(new Rect(cw - 224f, y + 156f, 208f, 28f),
                  new string[] { "灵动岛", "挖孔屏", "悬浮舱", "音乐岛" }, StatusBarStyle,
                  delegate (int i)
                  {
                      int _ = StatusBarStyle;
                      if (statusBarCfg != null) { statusBarCfg.Value = i; Config.Save(); }
                  });

            float oy = y + 142f;
            ApLine(16f, oy + 52f, cw - 32f);
            GUI.Label(new Rect(16f, oy + 62f, 110f, 22f), "大小 / 字号", apBody);
            int cur = sc < 0.95f ? 0 : (sc < 1.1f ? 1 : 2);
            ApSeg(new Rect(cw - 190f, oy + 60f, 174f, 28f), new string[] { "小", "中", "大" }, cur,
                  delegate (int i) { SetScale(i == 0 ? 0.85f : (i == 1 ? 1f : 1.2f)); });

            // 手机快捷键：点一下，下一颗键就生效（Esc 取消）。
            // 面板开着时游戏键盘是禁用的，所以这里靠 Win32 扫键，不依赖 Unity 输入。
            ApLine(16f, oy + 96f, cw - 32f);
            GUI.Label(new Rect(16f, oy + 106f, 160f, 22f), "手机快捷键", apBody);
            Rect hb = new Rect(cw - 128f, oy + 103f, 112f, 28f);
            bool hkBad = hkCapture && !string.IsNullOrEmpty(hkCaptureMsg);
            Color hbBg = hkCapture
                ? new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.20f)
                : (darkMode ? C(0.235f, 0.251f, 0.290f) : C(0.929f, 0.933f, 0.941f));
            ApFill(hb, 14f, hbBg);
            if (hkBad)
                ApFill(new Rect(hb.x, hb.y, hb.width, hb.height), 14f, new Color(0.878f, 0.361f, 0.361f, 0.18f));
            string hbTx = hkCapture
                ? (hkBad ? "换一颗键" : "按任意键")
                : HotkeyLabel();
            GUI.Label(hb, hbTx, St(13, hkCapture ? (hkBad ? C(0.878f, 0.451f, 0.435f) : WxAcc) : WxInk,
                                   TextAnchor.MiddleCenter, false));
            if (GUI.Button(hb, GUIContent.none, GUIStyle.none))
            {
                hkCapture = !hkCapture;
                hkCaptureMsg = "";
                if (hkCapture) HkArm();
            }
            if (hkCapture)
                GUI.Label(new Rect(16f, oy + 136f, cw - 32f, 16f),
                          "小键盘数字可直接用；字母数字请按住 Ctrl 或 Alt", apHint);

            // 界面字体：点击进入独立字体选择页（自动扫描本机通过字形验证的静态中文字体 + 实时预览）
            ApLine(16f, oy + 160f, cw - 32f);
            Rect fRow = new Rect(0f, oy + 162f, cw, 38f);
            GUI.Label(new Rect(16f, oy + 170f, 84f, 22f), "界面字体", apBody);
            GUI.Label(new Rect(104f, oy + 170f, cw - 134f, 22f),
                WxClip(CurrentFontLabel(), 14), St(12, WxSub, TextAnchor.MiddleRight, false));
            IcDraw(new Rect(cw - 26f, oy + 173f, 14f, 14f), "chevron-right", WxDim);
            if (GUI.Button(fRow, GUIContent.none, GUIStyle.none))
            {
                ScanAvailableFonts(false);
                fontPickerScroll = Vector2.zero;
                fontPickerOpen = true;
            }

            y += c1 + 18f;

            ApSection(0f, y, "自定义背景"); y += 22f;
            BgInit(); BgTick();
            float c2 = 316f;
            ApCard(new Rect(0f, y, cw, c2));
            GUI.Label(new Rect(16f, y + 10f, 140f, 22f), "启用", apBody);
            ApSwitch(new Rect(cw - 62f, y + 8f, 46f, 28f), bgEnabled,
                  delegate (bool v) { bgEnabled = v; BgSave(); BgInvalidate(); }, "set_bg");

            DrawBgPickRow(new Rect(12f, y + 44f, cw - 24f, 36f), false);
            DrawBgPickRow(new Rect(12f, y + 84f, cw - 24f, 36f), true);

            ApLine(16f, y + 128f, cw - 32f);
            float sy = y + 136f;
            ApSlider(new Rect(16f, sy, cw - 32f, 30f), "手机模糊", bgPhoneBlur,
                     delegate (float v) { if (Mathf.Abs(v - bgPhoneBlur) > 0.001f) { bgPhoneBlur = v; BgSave(); } });
            sy += 40f;
            ApSlider(new Rect(16f, sy, cw - 32f, 30f), "音乐模糊", bgMusicBlur,
                     delegate (float v) { if (Mathf.Abs(v - bgMusicBlur) > 0.001f) { bgMusicBlur = v; BgSave(); } });
            sy += 40f;
            ApSlider(new Rect(16f, sy, cw - 32f, 30f), "背景浓度", bgOpacity,
                     delegate (float v) { if (Mathf.Abs(v - bgOpacity) > 0.001f) { bgOpacity = v; BgSave(); } });



            GUI.Label(new Rect(16f, y + 252f, cw - 32f, 16f), BgStatusLine(), apSub);
            // apHint 用的是 WxDim，夜间在深色卡片上太淡几乎看不见；apGroup 同为 11px 但更亮
            GUI.Label(new Rect(16f, y + 266f, cw - 32f, 14f), ImportHint(), apGroup);
            Rect pv = new Rect(16f, y + 286f, cw - 32f, 22f);
            ApFill(pv, 8f, WxGap);
            // 从选图面板直接回来时主屏还没画过壁纸，bgWallPhone 是空的；
            // 退一步按当前选中的文件名读一张（走相册那套缓存），预览条才跟得上。
            Texture2D pvTex = bgWallPhone;
            if (pvTex == null)
            {
                string pn = BgPick(false);
                if (!string.IsNullOrEmpty(pn))
                {
                    string full = Path.Combine(DataRoot, pn);
                    try { if (File.Exists(full)) pvTex = AlbumTex(full); } catch { }
                }
            }
            if (pvTex != null)
                GUI.DrawTexture(new Rect(pv.x + 3f, pv.y + 3f, pv.width - 6f, pv.height - 6f),
                                pvTex, ScaleMode.ScaleAndCrop, true);
            y += c2 + 10f;

            // 都放在卡片外的页面底色上，才不会跟卡片同色糊成一片纯文字
            float hw = (cw - 8f) * 0.5f;
            ApButton(new Rect(0f, y, hw, 32f), "游戏内浏览",
                     delegate
                     {
                         bgPickMusic = false;
                         OpenBgBrowse();
                     }, false);
            ApButton(new Rect(hw + 8f, y, hw, 32f), "打开数据文件夹",
                     delegate { OpenDataFolder(); }, false);
            y += 40f;

            ApButton(new Rect(0f, y, cw, 32f), "角色头像 · 拍照 / 从电脑导入",
                     delegate { OpenAvatarEntry(); }, false);
            y += 40f;

            ApButton(new Rect(0f, y, cw, 32f), "恢复默认背景",
                     delegate { BgResetAll(); }, false);

            GUI.EndScrollView();
        }

        // 「手机背景 / 音乐背景」一行：整行都能点，右侧只是视觉上的按钮
        private void DrawBgPickRow(Rect r, bool music)
        {
            ApFill(r, 10f, WxCard);
            GUI.Label(new Rect(r.x + 12f, r.y, 44f, r.height), music ? "音乐" : "手机", apSub);
            GUI.Label(new Rect(r.x + 54f, r.y, r.width - 132f, r.height), BgPickLabel(music), apBody);
            Rect btn = new Rect(r.x + r.width - 68f, r.y + 5f, 60f, 26f);
            ApFill(btn, 8f, WxAcc);
            GUI.Label(btn, "浏览…", apSegOn);
            if (GUI.Button(r, GUIContent.none, GUIStyle.none))
            {
                // 直接弹 Windows 原生「打开」对话框：能排序、切缩略图视图、搜索、预览。
                // 游戏内那个列表只留作次要入口（全屏不便切出时用）。
                StartNativePick(music);
            }
        }

        // 游戏内选图：列出数据文件夹里能用的图片，点一下即按当前日夜主题记住
        private void DrawBgPicker(float top)
        {
            ApBg();
            BuildAppUi();
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            float y = top + 6f;

            ApBack(y, "选择背景",
                   (darkMode ? "夜间" : "日间") + " · 导入或从已有图片里选",
                   delegate { bgPickOpen = false; });
            y += 56f;

            ApSeg(new Rect(px, y, pw, 28f), new string[] { "手机背景", "音乐背景" },
                  bgPickMusic ? 1 : 0,
                  delegate (int i) { bgPickMusic = (i == 1); bgPickScroll = Vector2.zero; });
            y += 34f;
            ApButton(new Rect(px, y, pw, 32f), "打开文件夹放图…",
                     delegate { BeginImport(bgPickMusic ? 2 : 1); }, true);
            y += 40f;

            if (bgPickFiles == null) bgPickFiles = new List<string>();
            if (bgPickFiles.Count == 0) bgPickFiles = BgCandidates();
            string cur = BgPick(bgPickMusic);
            bool isDef = string.IsNullOrEmpty(cur);

            Rect def = new Rect(px, y, pw, 48f);
            ApFill(def, 12f, isDef ? WxAcc : WxCard);
            GUI.Label(new Rect(def.x + 14f, def.y + 4f, def.width - 28f, 22f),
                      bgPickMusic ? "默认（纯色）" : "默认（bg.png）", isDef ? apRowOn : apRowOff);
            GUI.Label(new Rect(def.x + 14f, def.y + 26f, def.width - 28f, 16f),
                      bgPickMusic ? "日间浅色 / 夜间深色" : "跟随主题的系统壁纸",
                      isDef ? apRowSubOn : apRowSubOff);
            if (GUI.Button(def, GUIContent.none, GUIStyle.none))
            { BgSetPick(bgPickMusic, ""); bgPickOpen = false; }
            y += 56f;

            float listH = H - (y - PanelRect.y) - 62f;
            if (listH < 110f) listH = 110f;
            Rect view = new Rect(px, y, pw, listH);
            const float rowH = 50f;
            float contentH = bgPickFiles.Count * rowH + 8f;
            bgPickScroll = DragScroll("bgpick", view, bgPickScroll, contentH);
            bgPickScroll = GUI.BeginScrollView(view, bgPickScroll,
                new Rect(0, 0, pw - 10f, contentH), false, false, GUIStyle.none, GUIStyle.none);
            for (int i = 0; i < bgPickFiles.Count; i++)
            {
                string f = bgPickFiles[i];
                bool on = string.Equals(f, cur, StringComparison.OrdinalIgnoreCase);
                Rect row = new Rect(0, 4f + i * rowH, pw - 10f, rowH - 6f);
                ApFill(row, 10f, on ? WxAcc : WxFloat);
                GUI.Label(new Rect(row.x + 12f, row.y + 2f, row.width - 60f, 22f),
                          BgShort(f), on ? apRowOn : apRowOff);
                GUI.Label(new Rect(row.x + 12f, row.y + 24f, row.width - 60f, 16f),
                          on ? "当前使用" : "点击选用", on ? apRowSubOn : apRowSubOff);
                if (on && apDot != null)
                {
                    Color o = GUI.color;
                    GUI.color = WxOnAcc;
                    GUI.DrawTexture(new Rect(row.x + row.width - 30f, row.y + 15f, 14f, 14f), apDot);
                    GUI.color = o;
                }
                if (GUI.Button(row, GUIContent.none, GUIStyle.none))
                { BgSetPick(bgPickMusic, f); bgPickOpen = false; }
            }
            GUI.EndScrollView();
            y += listH + 8f;

            ApButton(new Rect(px, y, pw, 34f), "打开数据文件夹",
                     delegate { OpenDataFolder(); }, false);
        }

        // ==================== 备忘录 ====================

        private void UiNotes(float top)
        {
            ApBg();
            BuildAppUi();
            if (!notesLoaded)
            {
                try { notesText = File.Exists(NotesPath()) ? File.ReadAllText(NotesPath(), Encoding.UTF8) : ""; }
                catch { notesText = ""; }
                notesLoaded = true;
            }
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            float y = top + 6f;

            ApBack(y, "备忘录", "只存在本机 notes.txt", delegate { page = 0; });
            y += 56f;

            string txt = notesText == null ? "" : notesText;
            GUI.Label(new Rect(px, y, 160f, 18f), txt.Length + " 字", apSub);
            GUI.Label(new Rect(px + pw - 160f, y, 160f, 18f),
                      string.IsNullOrEmpty(notesSavedAt) ? "尚未保存" : "已保存 " + notesSavedAt, apRight);
            y += 26f;

            float boxH = H - (y - PanelRect.y) - 96f;
            if (boxH < 120f) boxH = 120f;
            Rect box = new Rect(px, y, pw, boxH);
            ApCard(box);
            if (txt.Length == 0)
                ApEmpty(box, "notebook-pen", "还没有内容", "写点什么吧，点下面「保存」才会写进文件");

            Rect view = new Rect(box.x + 12f, box.y + 10f, box.width - 24f, box.height - 20f);
            float contentH = Mathf.Max(box.height - 20f,
                apArea.CalcHeight(new GUIContent(txt), view.width - 12f) + 24f);
            notesScroll = DragScroll("notes2", view, notesScroll, contentH);
            notesScroll = GUI.BeginScrollView(view, notesScroll,
                new Rect(0, 0, view.width - 10f, contentH), false, false, GUIStyle.none, GUIStyle.none);
            notesText = GUI.TextArea(new Rect(0, 0, view.width - 10f, contentH), txt, 20000, apArea);
            GUI.EndScrollView();

            ApButton(new Rect(px, PanelRect.y + H - 76f, pw, 40f), "保存", delegate
            {
                try
                {
                    if (!Directory.Exists(DataRoot)) Directory.CreateDirectory(DataRoot);
                    File.WriteAllText(NotesPath(), notesText == null ? "" : notesText, new UTF8Encoding(false));
                    notesSavedAt = DateTime.Now.ToString("HH:mm:ss");
                }
                catch (Exception e) { lastError = e.Message; }
            }, true);
        }

        // ==================== 相册 ====================

        // 相册删除：记住待确认的文件，3 秒内再点一次才真删
        private string albumDelArm = "";
        private float albumDelUntil = 0f;

        private void DeleteAlbumFile(string path)
        {
            try
            {
                Texture2D t;
                if (albumCache.TryGetValue(path, out t))
                {
                    if (t != null) Destroy(t);
                    albumCache.Remove(path);
                }
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception e) { chatErr = "删除失败：" + e.Message; }
        }

        private void UiAlbum(float top)
        {
            ApBg();
            BuildAppUi();
            if (albumFiles.Count == 0 && albumZoom < 0) ScanAlbum();
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            float y = top + 6f;

            if (albumZoom >= 0 && albumZoom < albumFiles.Count)
            {
                string cur = albumFiles[albumZoom];
                ApBack(y, "相册", "点左上角返回", delegate { albumZoom = -1; });
                Texture2D big = AlbumTex(cur);
                Rect r = new Rect(px, y + 56f, pw, H - (y + 56f - PanelRect.y) - 124f);
                if (big != null) GUI.DrawTexture(r, big, ScaleMode.ScaleToFit, true);
                GUI.Label(new Rect(px, PanelRect.y + H - 116f, pw, 18f),
                          Path.GetFileNameWithoutExtension(cur), apCenter);

                // 删除：第一次点变成「再点一次删除」，3 秒不点自动恢复，避免手滑
                bool armed = albumDelArm == cur && Time.unscaledTime < albumDelUntil;
                Color red = C(0.878f, 0.361f, 0.361f);
                Rect del = new Rect(px + (pw - 176f) * 0.5f, PanelRect.y + H - 90f, 176f, 38f);
                ApFill(del, 10f, armed ? red : (darkMode ? C(0.235f, 0.251f, 0.290f) : C(0.945f, 0.949f, 0.957f)));
                GUI.Label(del, armed ? "再点一次删除" : "删除这张",
                          St(14, armed ? Color.white : red, TextAnchor.MiddleCenter, false));
                if (GUI.Button(del, GUIContent.none, GUIStyle.none))
                {
                    if (armed) { DeleteAlbumFile(cur); albumDelArm = ""; albumZoom = -1; ScanAlbum(); }
                    else { albumDelArm = cur; albumDelUntil = Time.unscaledTime + 3f; }
                }
                return;
            }

            ApBack(y, "相册", albumFiles.Count + " 张 · 头像与朋友圈配图", delegate { page = 0; });
            // 右上角圆形刷新钮，真功能（重新扫描目录）
            Rect rf = new Rect(px + pw - 30f, y, 30f, 30f);
            GUI.color = WxFloat;
            GUI.DrawTexture(rf, apDot);
            GUI.color = Color.white;
            IcDraw(new Rect(rf.x + 7f, rf.y + 7f, 16f, 16f), "refresh-cw", WxInk);
            if (GUI.Button(rf, GUIContent.none, GUIStyle.none)) ScanAlbum();
            y += 56f;

            if (albumFiles.Count == 0)
            {
                ApEmpty(new Rect(px, y, pw, 260f), "images", "还没有图片",
                        "拍头像或刷新朋友圈后会出现在这里");
                ApButton(new Rect(px + 40f, y + 180f, pw - 80f, 40f), "打开数据文件夹",
                         delegate { OpenDataFolder(); }, false);
                return;
            }

            int cols = 3;
            float gap = 3f;
            float cell = (pw - gap * (cols - 1)) / cols;
            float rows = Mathf.CeilToInt(albumFiles.Count / (float)cols);
            float contentH = rows * (cell + gap) + gap;
            Rect alv = new Rect(px, y, pw, H - (y - PanelRect.y) - 44f);
            albumScroll = DragScroll("album2", alv, albumScroll, contentH);
            albumScroll = GUI.BeginScrollView(alv, albumScroll,
                new Rect(0, 0, pw - 8f, contentH), false, false, GUIStyle.none, GUIStyle.none);
            for (int i = 0; i < albumFiles.Count; i++)
            {
                int rr = i / cols, cc = i % cols;
                Rect ir = new Rect(cc * (cell + gap), gap + rr * (cell + gap), cell, cell);
                Texture2D t = AlbumTex(albumFiles[i]);
                if (t != null)
                {
                    GUI.color = WxFloat;
                    GUI.DrawTexture(ir, Texture2D.whiteTexture);
                    GUI.color = Color.white;
                    GUI.DrawTexture(ir, t, ScaleMode.ScaleAndCrop, true);
                    if (GUI.Button(ir, GUIContent.none, GUIStyle.none)) albumZoom = i;
                }
            }
            GUI.EndScrollView();
            GUI.Label(new Rect(px, PanelRect.y + H - 36f, pw, 18f),
                      "点缩略图看大图 · 最多显示最近 60 张", apHint);
        }

        // ==================== 我的账号 ====================

        private Vector2 meScroll;
        private bool mePickOpen = false;

        private void UiMe(float top)
        {
            ApBg();
            BuildAppUi();
            // 旧页面直接用 meName 字段，只有从朋友圈/微信「我」进来时才会顺带加载；
            // 从主屏图标直接进会是空表单，这时点保存就清空资料了。这里主动补一次。
            if (!meLoaded) LoadMe();
            if (members.Count == 0) Refresh();
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            float y = top + 6f;

            ApBack(y, "我的账号", "你的名字、人设与市民映射", delegate { mePickOpen = false; page = meFrom; });
            y += 54f;

            float viewH = PanelRect.y + H - y - 62f;
            float cw = pw;
            float pickExtra = mePickOpen ? (42f + members.Count * 40f + 10f) : 0f;
            float contentH = 92f + 12f + 58f + 12f + 78f + pickExtra + 14f + 68f + 14f + 170f + 16f;

            meScroll = GUI.BeginScrollView(new Rect(px, y, pw, viewH), meScroll,
                new Rect(0f, 0f, cw, Mathf.Max(contentH, viewH)),
                false, false, GUIStyle.none, GUIStyle.none);
            float cy = 0f;

            // 资料卡：圆角方头像 + 昵称 + 说明
            float cardH = 92f;
            ApCard(new Rect(0f, cy, cw, cardH));
            Rect av = new Rect(16f, cy + 16f, 60f, 60f);
            Texture2D mv = GetMeAvatar();
            if (mv != null)
            {
                GUI.DrawTexture(av, mv, ScaleMode.ScaleToFit);
            }
            else
            {
                GUI.color = WxAcc;
                GUI.DrawTexture(av, apAvatarSq);
                GUI.color = Color.white;
                string nm0 = string.IsNullOrEmpty(meName) ? "?" : meName.Substring(0, 1);
                GUI.Label(av, nm0, apAvatarTx);
            }
            Rect badge = new Rect(av.xMax - 20f, av.yMax - 20f, 20f, 20f);
            ApFill(badge, 10f, WxAcc);
            IcDraw(new Rect(badge.x + 4f, badge.y + 4f, 12f, 12f), "camera", WxOnAcc);
            if (GUI.Button(new Rect(av.x - 4f, av.y - 4f, av.width + 8f, av.height + 8f),
                           GUIContent.none, GUIStyle.none))
                OpenMeAvatar(8);

            GUI.Label(new Rect(92f, cy + 20f, cw - 108f, 26f),
                      string.IsNullOrEmpty(meName) ? "还没填昵称" : meName, apTitle);
            GUI.Label(new Rect(92f, cy + 48f, cw - 108f, 18f),
                      HasBoundSelf ? ("已映射市民 · " + meBoundName) : "未绑定市民", apSub);
            cy += cardH + 12f;

            ApIconRow(new Rect(0f, cy, cw, 58f), "camera", "换头像",
                      "从电脑选图、截屏取景，或在游戏里拍一张",
                      delegate { OpenMeAvatar(8); });
            cy += 68f;

            // 身份映射卡片
            ApSection(0f, cy, "游戏内市民映射"); cy += 20f;
            Rect bindCard = new Rect(0f, cy, cw, 56f);
            ApCard(bindCard);
            GUI.Label(new Rect(14f, cy + 8f, cw - 92f, 20f),
                HasBoundSelf ? ("已绑定 · " + meBoundName) : "未绑定",
                St(13, WxInk, TextAnchor.MiddleLeft, true));
            GUI.Label(new Rect(14f, cy + 30f, cw - 92f, 18f),
                HasBoundSelf ? "自动同步情绪动作，防止 AI 冒充本人" : "所有市民均为独立 AI 角色",
                St(10, WxSub, TextAnchor.MiddleLeft, false));
            Rect pickBtn = new Rect(cw - 74f, cy + 14f, 62f, 28f);
            ApFill(pickBtn, 14f, mePickOpen ? WxAcc : WxCardBg2());
            GUI.Label(pickBtn, mePickOpen ? "收起" : "选择",
                St(11, mePickOpen ? WxOnAcc : WxInk, TextAnchor.MiddleCenter, true));
            if (GUI.Button(bindCard, GUIContent.none, GUIStyle.none))
                mePickOpen = !mePickOpen;
            cy += 62f;

            if (mePickOpen)
            {
                // 选项 0：不绑定
                Rect unbR = new Rect(6f, cy, cw - 12f, 36f);
                ApFill(unbR, 10f, !HasBoundSelf ? new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.16f) : WxCardBg2());
                GUI.Label(new Rect(unbR.x + 12f, unbR.y, unbR.width - 24f, unbR.height),
                    (!HasBoundSelf ? "✓ " : "") + "不绑定",
                    St(12, !HasBoundSelf ? WxAcc : WxInk, TextAnchor.MiddleLeft, !HasBoundSelf));
                if (GUI.Button(unbR, GUIContent.none, GUIStyle.none))
                {
                    meBoundKey = "";
                    meBoundName = "";
                    mePickOpen = false;
                    SaveMe();
                    Refresh();
                }
                cy += 40f;

                for (int i = 0; i < members.Count; i++)
                {
                    AssetCharacter mc = members[i];
                    if (mc == null) continue;
                    string mk = FileKeyOf(mc);
                    string mn = NameOf(mc);
                    bool isSel = HasBoundSelf && string.Equals(mk, meBoundKey, StringComparison.OrdinalIgnoreCase);
                    Rect mr = new Rect(6f, cy, cw - 12f, 36f);
                    ApFill(mr, 10f, isSel ? new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.16f) : WxCardBg2());
                    GUI.Label(new Rect(mr.x + 12f, mr.y, mr.width - 24f, mr.height),
                        (isSel ? "✓ " : "") + mn,
                        St(12, isSel ? WxAcc : WxInk, TextAnchor.MiddleLeft, isSel));
                    if (GUI.Button(mr, GUIContent.none, GUIStyle.none))
                    {
                        meBoundKey = mk;
                        meBoundName = mn;
                        if (string.IsNullOrEmpty(meName)) meName = mn;
                        mePickOpen = false;
                        SaveMe();
                        Refresh();
                    }
                    cy += 40f;
                }
                cy += 6f;
            }

            cy += 8f;
            ApSection(0f, cy, "昵称"); cy += 22f;
            float nameH = 44f;
            ApCard(new Rect(0f, cy, cw, nameH));
            IcDraw(new Rect(14f, cy + 12f, 20f, 20f), "pencil", WxSub);
            meName = GUI.TextField(new Rect(48f, cy + 6f, cw - 62f, 32f),
                                   meName == null ? "" : meName, 20, apInput);
            cy += nameH + 14f;

            ApSection(0f, cy, "人设（市民会照这个跟你说话）"); cy += 22f;
            float boxH = 148f;
            Rect box = new Rect(0f, cy, cw, boxH);
            ApCard(box);
            if (sArea == null) BuildDataStyles();
            sArea.normal.textColor = WxInk;
            sArea.fontSize = 13;
            meBio = GUI.TextArea(new Rect(box.x + 12f, box.y + 10f, box.width - 24f, box.height - 20f),
                                 meBio == null ? "" : meBio, 600, sArea);
            cy += boxH + 12f;

            GUI.EndScrollView();

            ApButton(new Rect(px, PanelRect.y + H - 52f, pw, 38f), "保存", delegate
            {
                SaveMe();
                momentsErr = "已保存";
            }, true);
        }
    }
}
