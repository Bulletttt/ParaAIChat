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
        { "messages-square", "audio-lines", "images", "notebook-pen", "user-round", "settings", "compass", "book-user", "camera" };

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

        private GUIStyle apTitle, apBody, apSub, apHint, apBtn, apInput, apMultiInput, apArea, apGhost;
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
            apMultiInput = St(14, WxInk, TextAnchor.UpperLeft, true);
            apMultiInput.clipping = TextClipping.Clip;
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
            // 光标点击聚焦该输入框，或正在用输入法打拼音时，立刻隐藏占位文案防止文字重叠
            if (GUIUtility.keyboardControl != 0)
            {
                try
                {
                    TextEditor te = GUIUtility.GetStateObject(typeof(TextEditor), GUIUtility.keyboardControl) as TextEditor;
                    if (te != null && te.position.width > 1f && te.position.Overlaps(r)) return;
                }
                catch { }
                if (!string.IsNullOrEmpty(Input.compositionString)) return;
            }
            if (apGhost != null) apGhost.clipping = TextClipping.Clip;
            GUI.Label(r, text, apGhost);
        }

        private readonly Dictionary<string, Vector2> apAutoInScroll = new Dictionary<string, Vector2>();
        private readonly Dictionary<string, int> apAutoInLastLen = new Dictionary<string, int>();

        // 根据输入内容（含中文输入法拼音预编辑串）动态计算多行输入框高度，随文字自动向上叠高
        private float ApCalcAutoInputH(string text, float textW, float minH, float maxH)
        {
            BuildAppUi();
            if (apMultiInput == null) return minH;
            float lh1 = Mathf.Max(16f, apMultiInput.CalcHeight(new GUIContent("啊"), 100f));
            float padY = Mathf.Max(7f, Mathf.Round((minH - lh1) * 0.5f));
            string s = text ?? "";
            if (!string.IsNullOrEmpty(Input.compositionString)) s = s + Input.compositionString;
            if (s.Trim().Length == 0) return minH;
            // 若末尾带换行符，补一个空格确保 CalcHeight 算上新行高度
            if (s[s.Length - 1] == '\n') s = s + " ";
            float w = Mathf.Max(40f, textW);
            float th = apMultiInput.CalcHeight(new GUIContent(s), w);
            return Mathf.Clamp(Mathf.Ceil(th + padY * 2f + 2f), minH, maxH);
        }

        // 通用多行自适应输入框：单行光标垂直居中、超上限自动滚动到底部、支持滚轮回看、Enter发送/Shift+Enter换行
        private void ApDrawAutoInput(Rect boxR, string ctrlName, ref string text, string placeholder, int maxLen,
            float minH, bool allowEnterSend, out bool enterPressed)
        {
            BuildAppUi();
            string prev = text ?? "";
            bool focused = GUI.GetNameOfFocusedControl() == ctrlName;
            float radius = boxR.height > minH + 4f ? 15f : Mathf.Min(21f, minH * 0.5f);
            ApField(boxR, radius, focused);

            float lh1 = Mathf.Max(16f, apMultiInput.CalcHeight(new GUIContent("啊"), 100f));
            float padY = Mathf.Max(7f, Mathf.Round((minH - lh1) * 0.5f));
            float innerW = Mathf.Max(40f, boxR.width - 26f);
            float innerH = Mathf.Max(lh1 + 2f, boxR.height - padY * 2f);

            string meas = prev;
            if (focused && !string.IsNullOrEmpty(Input.compositionString)) meas = meas + Input.compositionString;
            if (meas.Length > 0 && meas[meas.Length - 1] == '\n') meas = meas + " ";
            float contentH = (meas.Length > 0) ? apMultiInput.CalcHeight(new GUIContent(meas), innerW) : lh1;

            bool isReturnKey = Event.current.type == EventType.KeyDown
                && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter)
                && !Event.current.shift
                && focused;
            bool isStrayNewlineChar = Event.current.type == EventType.KeyDown
                && (Event.current.character == '\n' || Event.current.character == '\r')
                && !Event.current.shift
                && focused;
            // 非 Shift 下的裸 '\n'/'\r' 字符事件一律吞掉（不管 allowEnterSend 当前是否为 true），
            // 彻底杜绝回车发送清空 roomInput / 置 roomBusy=true 后，紧随其后的第 2 个 '\n' 字符事件漏进 TextArea！
            if (isStrayNewlineChar) Event.current.Use();
            if (isReturnKey && allowEnterSend) Event.current.Use();
            enterPressed = isReturnKey && allowEnterSend;

            // 发送清空后（prev 为空或仅残留空白）立刻复位 TextEditor 光标与滚动偏移，确保单行光标立即可见！
            if (focused && prev.Trim().Length == 0)
            {
                if (prev.Length > 0) { prev = ""; text = ""; }
                try
                {
                    TextEditor te0 = GUIUtility.GetStateObject(typeof(TextEditor), GUIUtility.keyboardControl) as TextEditor;
                    if (te0 != null && (te0.cursorIndex != 0 || te0.selectIndex != 0 || te0.scrollOffset.sqrMagnitude > 0.01f))
                    {
                        te0.cursorIndex = 0;
                        te0.selectIndex = 0;
                        te0.scrollOffset = Vector2.zero;
                    }
                }
                catch { }
            }

            Rect viewR = new Rect(boxR.x + 14f, boxR.y + padY, innerW, innerH);
            ApGhostTx(new Rect(viewR.x, viewR.y, innerW, lh1 + 2f), placeholder, prev);

            // 始终统一走 BeginScrollView，严禁在 BeginScrollView 与裸 TextArea 间条件切换！
            // 条件切换会改变 TextArea 的 IMGUI controlID，导致打字换行或中文输入法组合时焦点/光标跳丢！
            Vector2 sc;
            if (!apAutoInScroll.TryGetValue(ctrlName, out sc)) sc = Vector2.zero;
            int lastLen;
            if (!apAutoInLastLen.TryGetValue(ctrlName, out lastLen)) lastLen = -1;

            bool needScroll = contentH > innerH + 1f;
            float canvasH = needScroll ? (contentH + 6f) : innerH;
            if (!needScroll)
                sc = Vector2.zero;
            else if (focused && (prev.Length != lastLen || !string.IsNullOrEmpty(Input.compositionString)))
                sc.y = Mathf.Max(0f, canvasH - innerH);

            sc = GUI.BeginScrollView(viewR, sc, new Rect(0f, 0f, innerW, canvasH), false, false, GUIStyle.none, GUIStyle.none);
            GUI.SetNextControlName(ctrlName);
            text = GUI.TextArea(new Rect(0f, 0f, innerW, canvasH), prev, maxLen, apMultiInput);
            GUI.EndScrollView();

            if (focused)
            {
                try
                {
                    TextEditor te = GUIUtility.GetStateObject(typeof(TextEditor), GUIUtility.keyboardControl) as TextEditor;
                    if (te != null && te.scrollOffset.sqrMagnitude > 0.01f) te.scrollOffset = Vector2.zero;
                }
                catch { }
            }
            if (!needScroll)
                sc = Vector2.zero;
            else if (text != null && text.Length != prev.Length)
                sc.y = Mathf.Max(0f, canvasH - innerH);
            apAutoInScroll[ctrlName] = sc;
            apAutoInLastLen[ctrlName] = text != null ? text.Length : 0;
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
            bool hasSub = !string.IsNullOrEmpty(sub);
            GUI.Label(new Rect(px + 42f, hasSub ? (top - 2f) : (top + 3f), w, 24f), title, apTitle);
            // 17 号标题在 24 高的框里垂直居中，实际占到 top+20 左右；
            // 副标题原来也从 top+20 开始，两行字正好贴在一起，看着像叠了。
            if (hasSub)
                GUI.Label(new Rect(px + 42f, top + 23f, w, 16f), sub, apSub);
        }

        private void ApSection(float x, float y, string text)
        {
            GUI.Label(new Rect(x, y, PW - PAD * 2f, 18f), text, apGroup);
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
        private int setSub = 0; // 0=Bento主屏, 1=外观与壁纸, 2=聊天行为, 3=游戏联动, 4=通知记录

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

            if (setSub == 1) { DrawSettingsLookSub(top, px, pw); return; }
            if (setSub == 2) { DrawSettingsChatSub(top, px, pw); return; }
            if (setSub == 3) { DrawSettingsLinkSub(top, px, pw); return; }
            if (setSub == 4) { DrawSettingsNotiSub(top, px, pw); return; }

            // ==================== 方案 F：不对称 Bento 网格主屏（一屏清爽，零冗长滚屏） ====================
            ApBack(top + 6f, "设置", "", delegate { page = 0; });

            float y = top + 54f;

            // 1) 顶部主卡：接口与声纹（纯净主题色主视觉 + 双直达胶囊）
            float heroH = 114f;
            Rect heroR = new Rect(px, y, pw, heroH);
            ApFill(heroR, 18f, WxAcc);

            bool apiOk = (cfgKey != null && !string.IsNullOrEmpty((cfgKey.Value ?? "").Trim()));
            ApFill(new Rect(heroR.x + 14f, heroR.y + 15f, 7f, 7f), 3.5f,
                apiOk ? new Color(0.29f, 0.87f, 0.50f, 1f) : new Color(1f, 0.78f, 0.25f, 1f));
            GUI.Label(new Rect(heroR.x + 26f, heroR.y + 10f, 110f, 18f),
                apiOk ? "AI 已就绪" : "待配置接口", St(11, new Color(1f, 1f, 1f, 0.90f), TextAnchor.MiddleLeft, false));
            string shortModel = WxClip(ApiStatusLine(), 18);
            GUI.Label(new Rect(heroR.x + 130f, heroR.y + 10f, heroR.width - 144f, 18f),
                shortModel, St(10, new Color(1f, 1f, 1f, 0.82f), TextAnchor.MiddleRight, false));

            GUI.Label(new Rect(heroR.x + 14f, heroR.y + 34f, heroR.width - 28f, 24f),
                "接口与声纹", St(16, WxOnAcc, TextAnchor.MiddleLeft, false));

            float hbW = (heroR.width - 36f) * 0.5f;
            float hbY = heroR.yMax - 42f;
            Rect hApiR = new Rect(heroR.x + 14f, hbY, hbW, 30f);
            ApFill(hApiR, 11f, new Color(1f, 1f, 1f, 0.18f));
            GUI.Label(new Rect(hApiR.x + 10f, hApiR.y, hApiR.width - 26f, hApiR.height), "对话接口",
                St(12, WxOnAcc, TextAnchor.MiddleLeft, false));
            IcDraw(new Rect(hApiR.xMax - 20f, hApiR.y + 9f, 12f, 12f), "chevron-right", WxOnAcc);
            if (GUI.Button(hApiR, GUIContent.none, GUIStyle.none)) OpenApiPage();

            Rect hVocR = new Rect(hApiR.xMax + 8f, hbY, hbW, 30f);
            ApFill(hVocR, 11f, new Color(1f, 1f, 1f, 0.18f));
            string vLabel = VoiceReady() ? VoiceProvShort[VoiceProvider()] : "角色语音";
            GUI.Label(new Rect(hVocR.x + 10f, hVocR.y, hVocR.width - 26f, hVocR.height), vLabel,
                St(12, WxOnAcc, TextAnchor.MiddleLeft, false));
            IcDraw(new Rect(hVocR.xMax - 20f, hVocR.y + 9f, 12f, 12f), "chevron-right", WxOnAcc);
            if (GUI.Button(hVocR, GUIContent.none, GUIStyle.none)) OpenVoiceSettingsPage(9, selected);

            y += heroH + 10f;

            // 2) 中间不对称 Bento 双列：左侧「外观与壁纸」竖卡 + 右侧「聊天行为 / 游戏联动」双卡
            float bentoH = 166f;
            float leftW = Mathf.Round((pw - 10f) * 0.50f);
            float rightW = pw - 10f - leftW;

            Rect lookR = new Rect(px, y, leftW, bentoH);
            ApCard(lookR);
            GUI.Label(new Rect(lookR.x + 14f, lookR.y + 13f, lookR.width - 28f, 16f), "外观与壁纸", apSub);
            string skinNm = (uiSkin >= 0 && uiSkin < UiSkinNames.Length) ? UiSkinNames[uiSkin] : "默认";
            GUI.Label(new Rect(lookR.x + 14f, lookR.y + 33f, lookR.width - 28f, 24f),
                skinNm, St(15, WxInk, TextAnchor.MiddleLeft, false));

            // 4 颗主题色板预览点
            Color[] swCols = new Color[]
            {
                WxAcc,
                new Color(0.96f, 0.62f, 0.04f, 1f),
                new Color(0.92f, 0.28f, 0.60f, 1f),
                darkMode ? new Color(0.88f, 0.90f, 0.94f, 1f) : new Color(0.12f, 0.14f, 0.18f, 1f)
            };
            for (int si = 0; si < swCols.Length; si++)
            {
                Rect swR = new Rect(lookR.x + 14f + si * 23f, lookR.y + 76f, 18f, 18f);
                ApFill(swR, 9f, swCols[si]);
            }

            string szLbl = sc < 0.95f ? "小" : (sc < 1.1f ? "中" : "大");
            GUI.Label(new Rect(lookR.x + 14f, lookR.yMax - 30f, lookR.width - 38f, 18f),
                (darkMode ? "夜间" : "日间") + " · " + szLbl, apSub);
            IcDraw(new Rect(lookR.xMax - 24f, lookR.yMax - 27f, 12f, 12f), "chevron-right", WxDim);
            if (GUI.Button(lookR, GUIContent.none, GUIStyle.none)) { setSub = 1; setScroll = Vector2.zero; }

            // 右上：聊天行为
            float halfH = (bentoH - 10f) * 0.5f;
            Rect chatR = new Rect(lookR.xMax + 10f, y, rightW, halfH);
            ApCard(chatR);
            GUI.Label(new Rect(chatR.x + 13f, chatR.y + 13f, chatR.width - 36f, 20f),
                "聊天行为", St(13, WxInk, TextAnchor.MiddleLeft, false));
            IcDraw(new Rect(chatR.xMax - 24f, chatR.y + 17f, 12f, 12f), "chevron-right", WxDim);
            int st0 = (replyStyleCfg == null) ? 1 : Mathf.Clamp(replyStyleCfg.Value, 0, 2);
            string stLbl = st0 == 0 ? "话多" : (st0 == 2 ? "冷淡" : "正常");
            GUI.Label(new Rect(chatR.x + 13f, chatR.yMax - 28f, chatR.width - 26f, 18f),
                stLbl + (ChatBubbleAvatarOn ? " · 带头像" : " · 极简"), apSub);
            if (GUI.Button(chatR, GUIContent.none, GUIStyle.none)) { setSub = 2; setScroll = Vector2.zero; }

            // 右下：游戏联动
            Rect linkR = new Rect(lookR.xMax + 10f, chatR.yMax + 10f, rightW, halfH);
            ApCard(linkR);
            GUI.Label(new Rect(linkR.x + 13f, linkR.y + 13f, linkR.width - 36f, 20f),
                "游戏联动", St(13, WxInk, TextAnchor.MiddleLeft, false));
            IcDraw(new Rect(linkR.xMax - 24f, linkR.y + 17f, 12f, 12f), "chevron-right", WxDim);
            string lkSub = ProactiveOn ? ("主动 " + ProactiveCooldownMin + "分") : "主动关闭";
            if (FeedbackEmotionOn || FeedbackRelationOn) lkSub += " · 反哺开";
            GUI.Label(new Rect(linkR.x + 13f, linkR.yMax - 28f, linkR.width - 26f, 18f), lkSub, apSub);
            if (GUI.Button(linkR, GUIContent.none, GUIStyle.none)) { setSub = 3; setScroll = Vector2.zero; }

            y += bentoH + 10f;

            // 3) 底部 2×2 迷你卡片网格：朋友圈 / 通知记录 / 诊断 / 数据目录
            float mw = (pw - 10f) * 0.5f;
            float mh = 48f;
            DrawSettingsMiniTile(new Rect(px, y, mw, mh), "朋友圈", MoAutoPostOn ? (MoAutoIntervalMin + "分") : "手动",
                delegate { OpenMomentsSettings(9); });
            DrawSettingsMiniTile(new Rect(px + mw + 10f, y, mw, mh), "通知记录", fbHistory.Count.ToString(),
                delegate { setSub = 4; setScroll = Vector2.zero; });
            y += mh + 10f;

            string diagShort = DiagStatusLine();
            if (diagShort.Length > 6) diagShort = diagShort.Contains("正常") ? "正常" : "查看";
            DrawSettingsMiniTile(new Rect(px, y, mw, mh), "诊断", diagShort,
                delegate { OpenDiagPage(); });
            DrawSettingsMiniTile(new Rect(px + mw + 10f, y, mw, mh), "数据目录", "",
                delegate { OpenDataFolder(); });
        }

        private void DrawSettingsMiniTile(Rect r, string title, string val, Action onClick)
        {
            ApCard(r);
            GUI.Label(new Rect(r.x + 13f, r.y, r.width - 66f, r.height),
                title, St(13, WxInk, TextAnchor.MiddleLeft, false));
            if (!string.IsNullOrEmpty(val))
                GUI.Label(new Rect(r.xMax - 76f, r.y, 50f, r.height),
                    val, St(11, WxSub, TextAnchor.MiddleRight, false));
            IcDraw(new Rect(r.xMax - 22f, Mathf.Round(r.y + (r.height - 12f) * 0.5f), 12f, 12f), "chevron-right", WxDim);
            if (GUI.Button(r, GUIContent.none, GUIStyle.none) && onClick != null) onClick();
        }

        // ---------- 子页 1：外观与壁纸 ----------
        private void DrawSettingsLookSub(float top, float px, float pw)
        {
            ApBack(top + 6f, "外观与壁纸", "", delegate { hkCapture = false; setSub = 0; setScroll = Vector2.zero; });

            float viewTop = top + 54f;
            float viewH = H - (viewTop - PanelRect.y) - 10f;
            if (viewH < 120f) viewH = 120f;
            Rect view = new Rect(px, viewTop, pw, viewH);
            float cw = pw - 6f;

            BgInit(); BgTick();
            float c1 = 350f;
            float c2 = bgEnabled ? 316f : 48f;
            float contentH = c1 + 18f + 22f + c2 + 10f + 82f;
            setScroll = DragScroll("set_look", view, setScroll, contentH);
            setScroll = GUI.BeginScrollView(view, setScroll, new Rect(0f, 0f, cw, Mathf.Max(viewH, contentH)),
                false, false, GUIStyle.none, GUIStyle.none);

            float y = 2f;
            ApCard(new Rect(0f, y, cw, c1));
            GUI.Label(new Rect(16f, y + 12f, 110f, 22f), "夜间模式", apBody);
            ApSwitch(new Rect(cw - 62f, y + 10f, 46f, 28f), darkMode,
                delegate (bool v)
                {
                    darkMode = v;
                    ApplyTheme();
                    try { if (darkCfg != null) { darkCfg.Value = darkMode; Config.Save(); } } catch { }
                }, "set_dark");

            ApLine(16f, y + 46f, cw - 32f);
            GUI.Label(new Rect(16f, y + 54f, cw - 32f, 20f), "视觉风格", apBody);
            float skGap = 6f;
            float skW3 = (cw - 32f - skGap * 2f) / 3f;
            Color skIdleBg = darkMode ? new Color(WxInput.r, WxInput.g, WxInput.b, 1f)
                                      : new Color(0.935f, 0.940f, 0.948f, 1f);
            for (int si = 0; si < UiSkinNames.Length; si++)
            {
                int row = si / 3, col = si % 3;
                Rect sr = new Rect(16f + col * (skW3 + skGap), y + 78f + row * 34f, skW3, 28f);
                bool on = (uiSkin == si);
                if (!on) ApFill(new Rect(sr.x - 1f, sr.y - 1f, sr.width + 2f, sr.height + 2f), 9f, WxLine);
                ApFill(sr, 8f, on ? WxAcc : skIdleBg);
                GUI.Label(sr, UiSkinNames[si], on ? apSegOn : apSegOff);
                if (!on && GUI.Button(sr, GUIContent.none, GUIStyle.none))
                    SetUiSkin(si);
            }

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
            GUI.Label(new Rect(16f, oy + 62f, 110f, 22f), "界面大小", apBody);
            int cur = sc < 0.95f ? 0 : (sc < 1.1f ? 1 : 2);
            ApSeg(new Rect(cw - 190f, oy + 60f, 174f, 28f), new string[] { "小", "中", "大" }, cur,
                  delegate (int i) { SetScale(i == 0 ? 0.85f : (i == 1 ? 1f : 2f * 0.6f)); });

            ApLine(16f, oy + 96f, cw - 32f);
            GUI.Label(new Rect(16f, oy + 106f, 140f, 22f), "快捷键", apBody);
            Rect hb = new Rect(cw - 128f, oy + 103f, 112f, 28f);
            bool hkBad = hkCapture && !string.IsNullOrEmpty(hkCaptureMsg);
            Color hbBg = hkCapture
                ? new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.20f)
                : (darkMode ? C(0.235f, 0.251f, 0.290f) : C(0.929f, 0.933f, 0.941f));
            ApFill(hb, 14f, hbBg);
            if (hkBad)
                ApFill(hb, 14f, new Color(0.878f, 0.361f, 0.361f, 0.18f));
            string hbTx = hkCapture ? (hkBad ? "换一颗键" : "按任意键") : HotkeyLabel();
            GUI.Label(hb, hbTx, St(13, hkCapture ? (hkBad ? C(0.878f, 0.451f, 0.435f) : WxAcc) : WxInk, TextAnchor.MiddleCenter, false));
            if (GUI.Button(hb, GUIContent.none, GUIStyle.none))
            {
                hkCapture = !hkCapture;
                hkCaptureMsg = "";
                if (hkCapture) HkArm();
            }
            if (hkCapture)
                GUI.Label(new Rect(16f, oy + 136f, cw - 32f, 16f), "小键盘可直接用；字母数字需搭配 Ctrl 或 Alt", apHint);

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
            y += c1 + 16f;

            ApSection(0f, y, "自定义壁纸"); y += 22f;
            ApCard(new Rect(0f, y, cw, c2));
            GUI.Label(new Rect(16f, y + 12f, 140f, 22f), "启用壁纸", apBody);
            ApSwitch(new Rect(cw - 62f, y + 10f, 46f, 28f), bgEnabled,
                  delegate (bool v) { bgEnabled = v; BgSave(); BgInvalidate(); }, "set_bg");

            if (bgEnabled)
            {
                DrawBgPickRow(new Rect(12f, y + 46f, cw - 24f, 36f), false);
                DrawBgPickRow(new Rect(12f, y + 86f, cw - 24f, 36f), true);

                ApLine(16f, y + 130f, cw - 32f);
                float sy = y + 138f;
                ApSlider(new Rect(16f, sy, cw - 32f, 30f), "手机模糊", bgPhoneBlur,
                         delegate (float v) { if (Mathf.Abs(v - bgPhoneBlur) > 0.001f) { bgPhoneBlur = v; BgSave(); } });
                sy += 40f;
                ApSlider(new Rect(16f, sy, cw - 32f, 30f), "音乐模糊", bgMusicBlur,
                         delegate (float v) { if (Mathf.Abs(v - bgMusicBlur) > 0.001f) { bgMusicBlur = v; BgSave(); } });
                sy += 40f;
                ApSlider(new Rect(16f, sy, cw - 32f, 30f), "背景浓度", bgOpacity,
                         delegate (float v) { if (Mathf.Abs(v - bgOpacity) > 0.001f) { bgOpacity = v; BgSave(); } });

                GUI.Label(new Rect(16f, y + 254f, cw - 32f, 16f), BgStatusLine(), apSub);
                Rect pv = new Rect(16f, y + 276f, cw - 32f, 26f);
                ApFill(pv, 8f, WxGap);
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
            }
            y += c2 + 12f;

            float hw = (cw - 8f) * 0.5f;
            ApButton(new Rect(0f, y, hw, 34f), "游戏内选图", delegate { bgPickMusic = false; OpenBgBrowse(); }, false);
            ApButton(new Rect(hw + 8f, y, hw, 34f), "恢复默认背景", delegate { BgResetAll(); }, false);
            y += 42f;
            ApButton(new Rect(0f, y, cw, 34f), "角色头像管理", delegate { OpenAvatarEntry(); }, false);

            GUI.EndScrollView();
        }

        // ---------- 子页 2：聊天行为 ----------
        private void DrawSettingsChatSub(float top, float px, float pw)
        {
            ApBack(top + 6f, "聊天行为", "", delegate { setSub = 0; setScroll = Vector2.zero; });
            float y = top + 54f;

            float c1 = 142f;
            ApCard(new Rect(px, y, pw, c1));
            GUI.Label(new Rect(px + 16f, y + 12f, 180f, 22f), "发送后自动回复", apBody);
            ApSwitch(new Rect(px + pw - 62f, y + 10f, 46f, 28f), AutoReplyOnSend,
                  delegate (bool v) { if (autoReplyCfg != null) { autoReplyCfg.Value = v; Config.Save(); } }, "set_autoreply");

            ApLine(px + 16f, y + 47f, pw - 32f);
            GUI.Label(new Rect(px + 16f, y + 58f, 180f, 22f), "聊天显示头像", apBody);
            ApSwitch(new Rect(px + pw - 62f, y + 56f, 46f, 28f), ChatBubbleAvatarOn,
                  delegate (bool v) { if (cfgChatBubbleAvatar != null) { cfgChatBubbleAvatar.Value = v; Config.Save(); } }, "set_chat_av");

            ApLine(px + 16f, y + 94f, pw - 32f);
            GUI.Label(new Rect(px + 16f, y + 105f, 180f, 22f), "群聊抢话过滤", apBody);
            bool strict = (gcStrictCfg == null) || gcStrictCfg.Value;
            ApSwitch(new Rect(px + pw - 62f, y + 103f, 46f, 28f), strict,
                  delegate (bool v) { if (gcStrictCfg != null) { gcStrictCfg.Value = v; Config.Save(); } }, "set_strict");
            y += c1 + 16f;

            ApSection(px, y, "回复风格"); y += 22f;
            ApCard(new Rect(px, y, pw, 52f));
            GUI.Label(new Rect(px + 16f, y + 15f, 90f, 22f), "默认长度", apBody);
            int st = (replyStyleCfg == null) ? 1 : Mathf.Clamp(replyStyleCfg.Value, 0, 2);
            ApSeg(new Rect(px + pw - 190f, y + 12f, 174f, 28f), new string[] { "话多", "正常", "冷淡" }, st,
                  delegate (int i) { if (replyStyleCfg != null) { replyStyleCfg.Value = i; Config.Save(); } });
        }

        // ---------- 子页 3：游戏联动 ----------
        private void DrawSettingsLinkSub(float top, float px, float pw)
        {
            ApBack(top + 6f, "游戏联动", "", delegate { setSub = 0; setScroll = Vector2.zero; });
            float y = top + 54f;

            ApSection(px, y, "市民主动互动"); y += 22f;
            float c1 = 96f;
            ApCard(new Rect(px, y, pw, c1));
            GUI.Label(new Rect(px + 16f, y + 12f, 180f, 22f), "市民主动发微信", apBody);
            ApSwitch(new Rect(px + pw - 62f, y + 10f, 46f, 28f), ProactiveOn,
                  delegate (bool v) { InitProactiveCfg(); cfgProactiveOn.Value = v; Config.Save(); }, "set_pro_on");

            ApLine(px + 16f, y + 47f, pw - 32f);
            GUI.Label(new Rect(px + 16f, y + 58f, 96f, 22f), "冷却间隔", apBody);
            int[] cds = new int[] { 3, 8, 15, 30 };
            int cdIdx = 1;
            int curCd = ProactiveCooldownMin;
            for (int ci = 0; ci < cds.Length; ci++) if (curCd == cds[ci]) { cdIdx = ci; break; }
            ApSeg(new Rect(px + pw - 196f, y + 55f, 180f, 28f), new string[] { "3分", "8分", "15分", "30分" }, cdIdx,
                  delegate (int i) { InitProactiveCfg(); cfgProactiveCooldownMin.Value = cds[i]; Config.Save(); });
            y += c1 + 16f;

            ApSection(px, y, "聊天反哺游戏状态"); y += 22f;
            float c2 = 96f;
            ApCard(new Rect(px, y, pw, c2));
            GUI.Label(new Rect(px + 16f, y + 12f, 180f, 22f), "情绪反哺", apBody);
            ApSwitch(new Rect(px + pw - 62f, y + 10f, 46f, 28f), FeedbackEmotionOn,
                  delegate (bool v) { InitFeedbackCfg(); cfgFeedbackEmotion.Value = v; Config.Save(); }, "set_fb_emo");

            ApLine(px + 16f, y + 47f, pw - 32f);
            GUI.Label(new Rect(px + 16f, y + 58f, 180f, 22f), "好感反哺", apBody);
            ApSwitch(new Rect(px + pw - 62f, y + 56f, 46f, 28f), FeedbackRelationOn,
                  delegate (bool v) { InitFeedbackCfg(); cfgFeedbackRelation.Value = v; Config.Save(); }, "set_fb_rel");
            y += c2 + 16f;

            ApSection(px, y, "第三方 Mod 联动"); y += 22f;
            float c3 = 66f;
            ApCard(new Rect(px, y, pw, c3));
            GUI.Label(new Rect(px + 16f, y + 12f, pw - 96f, 20f), "亲密状态显示（NSFW）", apBody);
            GUI.Label(new Rect(px + 16f, y + 36f, pw - 96f, 18f), "配合 ParaLove，亲密时显示「做爱中」",
                St(10, WxDim, TextAnchor.MiddleLeft, false));
            ApSwitch(new Rect(px + pw - 62f, y + 19f, 46f, 28f), NsfwStatusOn,
                  delegate (bool v) { InitFeedbackCfg(); cfgNsfwStatus.Value = v; Config.Save(); }, "set_nsfw_st");
        }

        // ---------- 子页 4：通知记录 ----------
        private void DrawSettingsNotiSub(float top, float px, float pw)
        {
            ApBack(top + 6f, "通知记录", "", delegate { setSub = 0; setScroll = Vector2.zero; });
            if (fbHistory.Count > 0)
            {
                Rect clrR = new Rect(px + pw - 32f, top + 12f, 28f, 28f);
                ApFill(clrR, 14f, darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.05f));
                IcDraw(new Rect(clrR.x + 7f, clrR.y + 7f, 14f, 14f), "trash", C(0.86f, 0.32f, 0.32f));
                if (GUI.Button(clrR, GUIContent.none, GUIStyle.none)) fbHistory.Clear();
            }

            float viewTop = top + 54f;
            float viewH = H - (viewTop - PanelRect.y) - 12f;
            if (viewH < 120f) viewH = 120f;
            Rect view = new Rect(px, viewTop, pw, viewH);
            float cw = pw - 4f;

            if (fbHistory.Count == 0)
            {
                ApEmpty(new Rect(px, viewTop + 30f, pw, 160f), "search", "暂无通知", "约见、主动消息与反哺都会记在这里");
                return;
            }

            int showN = Mathf.Min(fbHistory.Count, 24);
            float contentH = showN * 58f + 10f;
            setScroll = DragScroll("set_noti", view, setScroll, contentH);
            setScroll = GUI.BeginScrollView(view, setScroll, new Rect(0f, 0f, cw, Mathf.Max(viewH, contentH)),
                false, false, GUIStyle.none, GUIStyle.none);

            float cy = 2f;
            for (int hi = 0; hi < showN; hi++)
            {
                FbToastItem h = fbHistory[hi];
                Rect cr = new Rect(0f, cy, cw, 50f);
                ApCard(cr);
                ApFill(new Rect(cr.x + 12f, cr.y + 10f, 3f, 30f), 1.5f, h.accent);
                GUI.Label(new Rect(cr.x + 22f, cr.y + 7f, cr.width - 74f, 18f),
                    WxClip(h.title, 20), St(12, WxInk, TextAnchor.MiddleLeft, true));
                GUI.Label(new Rect(cr.xMax - 50f, cr.y + 7f, 38f, 18f),
                    h.timeStr, St(10, WxDim, TextAnchor.MiddleRight, false));
                GUI.Label(new Rect(cr.x + 22f, cr.y + 26f, cr.width - 34f, 16f),
                    WxClip(h.sub, 26), St(10, WxSub, TextAnchor.MiddleLeft, false));
                cy += 58f;
            }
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
            DrawDailyTaskPage(top);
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
            float contentH = 92f + 12f + 58f + 12f + 78f + pickExtra + 62f + 14f + 68f + 14f + 170f + 16f;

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
                string nm0 = string.IsNullOrEmpty(MeName) ? "?" : MeName.Substring(0, 1);
                GUI.Label(av, nm0, apAvatarTx);
            }
            Rect badge = new Rect(av.xMax - 20f, av.yMax - 20f, 20f, 20f);
            ApFill(badge, 10f, WxAcc);
            IcDraw(new Rect(badge.x + 4f, badge.y + 4f, 12f, 12f), "camera", WxOnAcc);
            if (GUI.Button(new Rect(av.x - 4f, av.y - 4f, av.width + 8f, av.height + 8f),
                           GUIContent.none, GUIStyle.none))
                OpenMeAvatar(8);

            string cardTitle = HasBoundSelf
                ? (!string.IsNullOrEmpty(meBoundNick) ? meBoundNick : meBoundName)
                : (string.IsNullOrEmpty(meName) ? "还没填昵称" : meName);
            GUI.Label(new Rect(92f, cy + 20f, cw - 108f, 26f), cardTitle, apTitle);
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
                    meBoundNick = "";
                    meFollowSelected = false;
                    mePickOpen = false;
                    SaveMe();
                    Refresh();
                    OnBoundSelfChanged();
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
                        meBoundNick = CharCasNickOf(mc); // 仅同步捏人昵称，无则留空，绝不自动填全名
                        mePickOpen = false;
                        SaveMe();
                        Refresh();
                        OnBoundSelfChanged();
                    }
                    cy += 40f;
                }
                cy += 6f;
            }

            // 跟随游戏当前选中市民开关（点击游戏底部栏切谁，手机立刻切为 ta 的视角 + 群聊气泡动态换边）
            Rect folCard = new Rect(0f, cy, cw, 54f);
            ApCard(folCard);
            GUI.Label(new Rect(14f, cy + 8f, cw - 76f, 18f), "跟随当前选中市民", St(12, WxInk, TextAnchor.MiddleLeft, true));
            GUI.Label(new Rect(14f, cy + 28f, cw - 76f, 16f),
                meFollowSelected ? "点击游戏底部市民即自动切换视角与群聊左右气泡" : "关闭时固定保持上方手动绑定的市民",
                St(10, WxSub, TextAnchor.MiddleLeft, false));
            ApSwitch(new Rect(cw - 60f, cy + 14f, 46f, 25f), meFollowSelected, delegate(bool v)
            {
                meFollowSelected = v;
                if (v)
                {
                    AssetCharacter curSel = GetGameSelectedChar();
                    if (curSel != null)
                    {
                        meBoundKey = FileKeyOf(curSel);
                        meBoundName = NameOf(curSel);
                        meBoundNick = CharCasNickOf(curSel);
                    }
                    meFollowNextAt = 0f;
                }
                SaveMe();
                Refresh();
                OnBoundSelfChanged();
            }, "me_follow_sel");
            cy += 62f;

            cy += 8f;
            ApSection(0f, cy, HasBoundSelf ? "昵称 · 同步捏人" : "昵称"); cy += 22f;
            float nameH = 44f;
            ApCard(new Rect(0f, cy, cw, nameH));
            IcDraw(new Rect(14f, cy + 12f, 20f, 20f), "pencil", WxSub);
            Rect nameTxR = new Rect(48f, cy + 6f, cw - 62f, 32f);
            if (HasBoundSelf)
            {
                ApGhostTx(new Rect(nameTxR.x, nameTxR.y + 5f, nameTxR.width, 22f), "捏人未设昵称（可留空）", meBoundNick);
                meBoundNick = GUI.TextField(nameTxR, meBoundNick == null ? "" : meBoundNick, 20, apInput);
            }
            else
            {
                ApGhostTx(new Rect(nameTxR.x, nameTxR.y + 5f, nameTxR.width, 22f), "输入你的昵称…", meName);
                meName = GUI.TextField(nameTxR, meName == null ? "" : meName, 20, apInput);
            }
            cy += nameH + 14f;

            ApSection(0f, cy, HasBoundSelf ? (meBoundName + " 的人设") : "人设"); cy += 22f;
            float boxH = 148f;
            Rect box = new Rect(0f, cy, cw, boxH);
            ApCard(box);
            if (sArea == null) BuildDataStyles();
            sArea.normal.textColor = WxInk;
            sArea.fontSize = 13;
            string curBioEdit = GetEditableMeBio();
            string newBioEdit = GUI.TextArea(new Rect(box.x + 12f, box.y + 10f, box.width - 24f, box.height - 20f),
                                 curBioEdit, 600, sArea);
            if (newBioEdit != curBioEdit) SetEditableMeBio(newBioEdit);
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
