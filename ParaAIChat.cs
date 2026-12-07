// Paralives AI Chat —— M1.2：手机面板（日夜双主题 / 收紧阴影 / 挡鼠标穿透）
// F7 开关（可在 cfg 里改），列表页右上角切换日间/夜间。
// 只读游戏数据，不联网、不写存档、不改玩法。删掉 dll 即复原。

using System;
using System.Collections.Generic;
using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace ParaAIChat
{
    [BepInPlugin("paralives.aichat", "Paralives AI Chat", "0.7.3")]
    public partial class AiChatPlugin : BaseUnityPlugin
    {
        // 供 Harmony 补丁读取
        public static AiChatPlugin Instance;
        public static bool PanelOpen = false;
        public static Rect PanelRect = new Rect(0, 0, 0, 0);

        // 聊天页正在输入时，把按键从游戏那边截走（否则打字会触发游戏快捷键）
        public static bool BlockKeys
        {
            get
            {
                AiChatPlugin p = Instance;
                return p != null && p.open && (p.page == 2 || p.page == 6 || p.page == 7 || p.page == 8 || p.page == 10
                    || p.page == 12 || p.page == 14 || p.page == 15 || p.page == 18 || p.page == 19
                    || p.page == 20 || p.page == 21 || p.page == 22 || p.page == 26 || p.page == 27 || p.page == 28 || p.page == 29
                    || p.page == 30 || p.page == 31 || p.page == 32 || p.page == 33 || p.page == 34 || p.page == 35 || p.page == 36 || p.page == 37);
            }
        }

        // ---------- 布局 ----------
        private const float PW = 360f;
        private const float PH = 728f;
        private const float PAD = 18f;
        private const float ROW_H = 68f;
        private const float ROW_GAP = 10f;
        private const float RADIUS = 42f;   // iPhone 圆角约屏宽 12%，30 太小、一眼不像真机
        private const float SHADOW_PAD = 30f;   // 阴影外扩：留出柔光扩散空间，太小就会变成硬黑边

        // ---------- 主题 ----------
        private sealed class Theme
        {
            public Color Panel, Card, CardSel, Text, Sub, Body, Ink, Notch, Home, Accent, Chevron;
        }

        private static readonly Theme TH_DARK = new Theme
        {
            Panel = new Color(0.078f, 0.094f, 0.122f, 1f),
            Card = new Color(0.129f, 0.153f, 0.192f, 1f),
            CardSel = new Color(0.176f, 0.204f, 0.247f, 1f),
            Text = new Color(0.902f, 0.918f, 0.945f, 1f),
            Sub = new Color(0.545f, 0.584f, 0.647f, 1f),
            Body = new Color(0.780f, 0.800f, 0.840f, 1f),
            Ink = new Color(0.055f, 0.062f, 0.075f, 1f),
            Notch = new Color(0.032f, 0.035f, 0.043f, 1f),
            Home = new Color(1f, 1f, 1f, 0.52f),
            Accent = new Color(0.478f, 0.620f, 0.796f, 1f),
            Chevron = new Color(0.62f, 0.65f, 0.70f, 1f)
        };

        private static readonly Theme TH_LIGHT = new Theme
        {
            Panel = new Color(0.945f, 0.953f, 0.965f, 1f),
            Card = new Color(1f, 1f, 1f, 1f),
            CardSel = new Color(0.886f, 0.918f, 0.965f, 1f),
            Text = new Color(0.070f, 0.078f, 0.094f, 1f),
            Sub = new Color(0.435f, 0.463f, 0.510f, 1f),
            Body = new Color(0.290f, 0.310f, 0.345f, 1f),
            Ink = new Color(0.070f, 0.078f, 0.094f, 1f),
            Notch = new Color(0.075f, 0.078f, 0.086f, 1f),   // 灵动岛是物理挖孔，永远是黑的，不该跟着主题变浅灰
            Home = new Color(0f, 0f, 0f, 0.40f),
            Accent = new Color(0.400f, 0.522f, 0.686f, 1f),
            Chevron = new Color(0.545f, 0.573f, 0.620f, 1f)
        };

        // ---------- 状态 ----------
        private float H = PH;            // 自适应面板高度
        private float sc = 1f;           // 面板整体缩放（0.85 小 / 1.0 中 / 1.2 大）
        private BepInEx.Configuration.ConfigEntry<float> scaleCfg;
        private BepInEx.Configuration.ConfigEntry<int> statusBarCfg;
        private int StatusBarStyle
        {
            get
            {
                if (statusBarCfg == null)
                    statusBarCfg = Config.Bind("UI", "StatusBarStyle", 3,
                        "顶部状态栏风格：0 精修灵动岛 / 1 极简挖孔屏 / 2 磨砂悬浮胶囊 / 3 实时音乐灵动岛");
                return Mathf.Clamp(statusBarCfg.Value, 0, 3);
            }
        }
        public static Rect ScreenRect = new Rect(0, 0, 0, 0);   // 面板在屏幕上的实际矩形
        private float lastScreenH = 0f;
        private bool open = false;
        private float anim = 0f;
        private float panelAlpha = 1f;   // 面板当前不透明度，供子页面叠加自己的入场动画
        private float posX = 70f;
        private float posY = 46f;
        // 剧本杀平板模式（进入 page 34 时默认展开平板比例，可在右上角随时调大/调小或切回手机）
        private bool jbTabletMode = true;
        private int jbTabletSizeIdx = 1; // 0=中(740×640) / 1=大(880×720) / 2=超大(1040×780)
        private float jbTabPosX = -1f;
        private float jbTabPosY = -1f;

        private bool IsTabletView()
        {
            return (page == 34 && jbTabletMode) || (page == 35 && biliTabletMode);
        }

        private float CurPanelW()
        {
            if (!IsTabletView()) return PW;
            float[] ws = new float[] { 740f, 880f, 1040f };
            float w = ws[Mathf.Clamp(jbTabletSizeIdx, 0, ws.Length - 1)];
            float maxW = Mathf.Max(520f, (Screen.width - 36f) / Mathf.Max(0.75f, sc));
            return Mathf.Min(w, maxW);
        }

        private float CurPanelH()
        {
            if (!IsTabletView()) return H;
            float[] hs = new float[] { 620f, 700f, 770f };
            float h = hs[Mathf.Clamp(jbTabletSizeIdx, 0, hs.Length - 1)];
            float maxH = Mathf.Max(460f, (Screen.height - 36f) / Mathf.Max(0.75f, sc));
            return Mathf.Min(h, maxH);
        }

        private void CycleTabletSize()
        {
            jbTabletMode = true;
            jbTabletSizeIdx = (jbTabletSizeIdx + 1) % 3;
            jbTabPosX = -1f;
            jbTabPosY = -1f;
        }
        private bool dragging = false;
        private Vector2 dragOffset;
        private Vector2 listScroll;
        private int page = 0;
        // 「我的账号」是从哪儿进来的：0 = 主屏图标，7 = 朋友圈顶栏。
        // 返回时回到来源，不能写死成朋友圈 —— 那样从主屏进去要多退一次。
        private int meFrom = 0;
        private Vector2 pgAnchor = new Vector2(0.5f, 0.4f);   // 开 App 时转场的锚点（图标位置，面板归一化坐标）
        // 每个 app 页自己的图标锚点。打开时记下，退出时缩回同一个点 ——
        // Apple《Designing Fluid Interfaces》§7「进出走同一条路径 / 锚定来源」。
        // 之所以按页存而不是只留一个 pgAnchor：从音乐「我的」跳设置页时，
        // pgAnchor 还停在音乐图标上，退出就会缩错地方。
        private readonly Vector2[] pgIconAnchor = new Vector2[40];
        private readonly bool[] pgIconAnchorSet = new bool[40];

        private Vector2 AnchorFor(int pg)
        {
            if (pg >= 0 && pg < pgIconAnchorSet.Length && pgIconAnchorSet[pg])
                return pgIconAnchor[pg];   // 最近一次是从哪个图标进的，就缩回哪儿
            // 没点过图标（比如从音乐「我的」直接跳设置页）：按主屏网格算这个 app 的图标中心。
            // 数字与 PhoneHome.DrawHome 的布局保持一致，避免留一个「从中间消失」的死角。
            for (int i = 0; i < Apps.Length; i++)
            {
                if (Apps[i].page != pg) continue;
                int cols = (uiSkin >= 1) ? 3 : 4;
                float iconSize = (uiSkin >= 1) ? 62f : 60f;
                float cell = (PW - PAD * 2f) / cols;
                float rowH = iconSize + 22f + ((uiSkin >= 1) ? 16f : 12f);
                float baseY = (uiSkin >= 1) ? (48f + 186f) : (48f + 104f);
                float cx = PAD + (i % cols) * cell + (cell - iconSize) * 0.5f;
                float cy = baseY + (i / cols) * rowH;
                return new Vector2((cx + iconSize * 0.5f) / PW, (cy + iconSize * 0.5f) / H);
            }
            return pgAnchor;
        }
        private float hotLock = 0f, f8Lock = 0f, escLock = 0f;
        private readonly List<AssetCharacter> members = new List<AssetCharacter>();
        private AssetCharacter selected;
        private string lastError = "";
        private float nextRefresh = 0f;

        private bool darkMode = true;
        private BepInEx.Configuration.ConfigEntry<bool> darkCfg;
        private BepInEx.Configuration.ConfigEntry<int> skinCfg;
        private BepInEx.Configuration.ConfigEntry<BepInEx.Configuration.KeyboardShortcut> hotkeyCfg;
        // 设置页「手机快捷键」：点一下进入捕获，下一颗键就是新快捷键
        private bool hkCapture = false;
        private bool hkArmed = false;
        private string hkCaptureMsg = "";
        private static readonly bool[] hkPrev = new bool[256];
        private Theme th;

        // ---------- 资源 ----------
        private bool ready = false;
        private Font font;
        private GUIStyle sTime, sClock, sStat, sTitle, sName, sSub, sBody, sNum, sNumLbl, sChevron;
        private GUIStyle sAvatarTxt, sBigCenter, sSubCenter, sPill, sBtnTxt, sInput, sOnAccent, sBtnPlain;
        private GUIStyle sBubble, sBubbleCalc, sBubbleMineTxt, sBubbleOtherTxt;
        private Texture2D tPanel, tShadow, tBezel, tCard, tCardSel, tAvatar, tNotch, tHome, tPill, tCardWhite, tDock;
        private Texture2D tPanelD, tPanelL, tShadowD, tShadowL, tBezelD, tBezelL, tCardD, tCardL, tCardSelD, tCardSelL, tNotchD, tNotchL, tHomeD, tHomeL;
        private Texture2D tScanline, tHoloSweep;
        private int cyberLastPage = -1;
        private float cyberBurstUntil = 0f;

        private void Awake()
        {
            Instance = this;
            DiagInstall();   // 兜住 Unity / 游戏本体的 Error 与 Exception，出事能留个记录
            try { darkCfg = Config.Bind("UI", "DarkMode", true, "面板使用夜间主题"); darkMode = darkCfg.Value; }
            catch { darkMode = true; }
            try
            {
                skinCfg = Config.Bind("UI", "Skin", 0, "视觉风格：0 原版经典 / 1 原生融景 / 2 iOS 精工 / 3 奶油手账 / 4 极简先锋 / 5 赛博朋克");
                uiSkin = Mathf.Clamp(skinCfg.Value, 0, WxTones.Length - 1);
            }
            catch { uiSkin = 0; }

            try
            {
                scaleCfg = Config.Bind("UI", "Scale", 1f, "面板大小/字号：0.85 小，1 中，1.2 大");
                sc = Mathf.Clamp(scaleCfg.Value, 0.8f, 1.4f);
            }
            catch { sc = 1f; }

            try
            {
                hotkeyCfg = Config.Bind("General", "Hotkey", new BepInEx.Configuration.KeyboardShortcut(KeyCode.F7),
                    "打开/关闭面板的快捷键。可写 F7、Ctrl+M、Alt+F9 这类形式。");
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] hotkey cfg: " + e.Message); }

            BgInit();     // 自定义背景的配置项
            H = CalcH();
            lastScreenH = Screen.height;
            InitChat();

            try
            {
                BuildAssets();
                ApplyTheme();
            }
            catch (Exception e)
            {
                Logger.LogError("[AICHAT] asset build failed: " + e);
                lastError = e.Message;
            }
            try
            {
                Harmony h = new Harmony("paralives.aichat");
                h.PatchAll(typeof(AiChatPlugin).Assembly);
                Logger.LogInfo("[AICHAT] input patch applied");
                // 这个游戏用的是新 Input System，上面那批打在 UnityEngine.Input 上的补丁
                // 一次都不会被调用（点手机会穿透到游戏）。额外挂一层。
                InputSystemGuard.Install(h);
                // 自动修复 Steam 创意工坊 CC 缺失/全黑图标（零修改原文件，运行时自动补封面图）
                WorkshopThumbFix.Install(h);
            }
            catch (Exception e)
            {
                Logger.LogWarning("[AICHAT] input patch failed: " + e.Message);
            }
            Logger.LogInfo("[AICHAT] v0.7.3 ready — hotkey " + HotkeyLabel());
                NcmSelfTest();
        }

        private float CalcH()
        {
            // 面板是"逻辑高度"，屏幕上会再乘缩放系数，所以先按缩放折算可用空间
            return Mathf.Clamp((Screen.height - 130f) / sc, 430f, PH);
        }

        // ================= 缩放（整块倍数放大，字号/图标/间距一起变） =================
        private void SetScale(float v)
        {
            sc = Mathf.Clamp(v, 0.8f, 1.4f);
            try { if (scaleCfg != null) { scaleCfg.Value = sc; Config.Save(); } } catch { }
            H = CalcH();
            try { BuildAssets(); ApplyTheme(); }
            catch (Exception e) { Logger.LogWarning("[AICHAT] rebuild for scale: " + e.Message); }
            Logger.LogInfo("[AICHAT] ui scale = " + sc.ToString("0.00"));
        }

        // ================= 资源（只做一次） =================
        private void BuildAssets()
        {
            // 贴图按"逻辑尺寸 × 缩放"生成，绘制时再由矩阵缩回去 → 1:1 像素，放大也不糊
            float S = sc;

            // 旧贴图先回收，避免反复切换尺寸时堆积显存
            try
            {
                Texture2D[] old = new Texture2D[] { tPanelD, tPanelL, tShadowD, tShadowL, tBezelD, tBezelL, tCardD, tCardL,
                    tCardSelD, tCardSelL, tNotchD, tNotchL, tHomeD, tHomeL, tAvatar, tPill, tCardWhite,
                    tSignal, tBatt, tLens, tArm, tArmKnob, tCircleO, tCircleW, tTriL, tTriR, tTriDark, tPauseDark, tMuHead, tMuBg, tDock };
                for (int i = 0; i < old.Length; i++) if (old[i] != null) Destroy(old[i]);
            }
            catch { }

            font = PickFont();
            Logger.LogInfo("[AICHAT] styles font ready: " + (font != null ? font.name : "NULL"));

            // 两套主题的面板/卡片/机身外框贴图按当前皮肤生成
            tPanelD = null; tPanelL = null; tBezelD = null; tBezelL = null;
            tCardD = null; tCardL = null; tCardSelD = null; tCardSelL = null;
            RebuildSkinPanels();

            // 阴影：贴图尺寸 = 绘制尺寸，边缘只延伸 SHADOW_PAD，不再糊一大片
            int sw = (int)((PW + SHADOW_PAD * 2f) * S);
            int sh = (int)((H + SHADOW_PAD * 2f) * S);
            int padPx = (int)(SHADOW_PAD * S);
            // 两层柔和衰减 + 环境色（冷灰蓝 / 蓝黑），不再是纯黑实心描边
            tShadowD = ShadowTex(sw, sh, padPx, (int)(RADIUS * S), 32f * S,
                new Color(0.012f, 0.020f, 0.045f, 1f), 0.44f);
            tShadowL = ShadowTex(sw, sh, padPx, (int)(RADIUS * S), 32f * S,
                new Color(0.065f, 0.080f, 0.115f, 1f), 0.34f);

            tCardWhite = RoundTex((int)(320 * S), (int)(ROW_H * S), (int)(16 * S), Color.white);

            // 贴图按最终绘制尺寸生成，避免圆角被拉伸成椭圆（灵动岛 108x26，Home 条 126x5）
            tNotchD = RoundTex((int)(108 * S), (int)(26 * S), (int)(13 * S), TH_DARK.Notch);
            tNotchL = RoundTex((int)(108 * S), (int)(26 * S), (int)(13 * S), TH_LIGHT.Notch);
            tHomeD = RoundTex((int)(126 * S), Mathf.Max(2, (int)(5 * S)), Mathf.Max(1, (int)(3 * S)), TH_DARK.Home);
            tHomeL = RoundTex((int)(126 * S), Mathf.Max(2, (int)(5 * S)), Mathf.Max(1, (int)(3 * S)), TH_LIGHT.Home);

            tAvatar = RoundTex((int)(48 * S), (int)(48 * S), (int)(8 * S), Color.white);
            tPill = RoundTex((int)(56 * S), (int)(26 * S), (int)(13 * S), Color.white);
            // Dock 专用：按真实尺寸生成，圆角 20（不是全圆胶囊），iOS 的 Dock 是圆角矩形
            tDock = RoundTex((int)((PW - PAD * 2f + 12f) * S), (int)(68f * S), (int)(20f * S), Color.white);

            BuildAppIcons();   // 主屏幕的 App 图标
            BuildUiKit();      // 状态栏图标 / 唱臂 / 播放控制图形

            sTime = MakeStyle(11, Color.white, FontStyle.Normal, TextClipping.Overflow);
            sClock = MakeStyle(12, Color.white, FontStyle.Bold, TextClipping.Overflow);
            sStat = MakeStyle(10, Color.white, FontStyle.Normal, TextClipping.Overflow);
            sTitle = MakeStyle(17, Color.white, FontStyle.Normal, TextClipping.Overflow);
            sName = MakeStyle(14, Color.white, FontStyle.Normal, TextClipping.Clip);
            sSub = MakeStyle(11, Color.white, FontStyle.Normal, TextClipping.Overflow);
            sBody = MakeStyle(13, Color.white, FontStyle.Normal, TextClipping.Clip);
            sNum = MakeStyle(21, Color.white, FontStyle.Bold, TextClipping.Overflow);
            sNumLbl = MakeStyle(10, Color.white, FontStyle.Normal, TextClipping.Overflow);
            sChevron = MakeStyle(20, Color.white, FontStyle.Normal, TextClipping.Overflow);

            sAvatarTxt = MakeStyle(18, new Color(0.13f, 0.14f, 0.16f, 1f), FontStyle.Bold, TextClipping.Overflow);
            sAvatarTxt.alignment = TextAnchor.MiddleCenter;
            sBigCenter = MakeStyle(21, Color.white, FontStyle.Bold, TextClipping.Overflow);
            sBigCenter.alignment = TextAnchor.MiddleCenter;
            sSubCenter = MakeStyle(11, Color.white, FontStyle.Normal, TextClipping.Overflow);
            sSubCenter.alignment = TextAnchor.MiddleCenter;
            sPill = MakeStyle(11, Color.white, FontStyle.Bold, TextClipping.Overflow);
            sPill.alignment = TextAnchor.MiddleCenter;
            sBtnTxt = MakeStyle(15, Color.white, FontStyle.Normal, TextClipping.Overflow);
            sBtnTxt.alignment = TextAnchor.MiddleCenter;
            sOnAccent = MakeStyle(12, Color.white, FontStyle.Bold, TextClipping.Overflow);
            sOnAccent.alignment = TextAnchor.MiddleCenter;
            sBtnPlain = MakeStyle(14, Color.white, FontStyle.Normal, TextClipping.Overflow);
            sBtnPlain.alignment = TextAnchor.MiddleCenter;

            ready = true;
        }

        // 按当前 uiSkin 生成日/夜两套 Theme（与 WeChatSkin.WxTones 完全对齐）
        private Theme GetSkinTheme(bool dark)
        {
            WxTone wt = WxT;
            Theme dst = new Theme();
            if (dark)
            {
                dst.Panel = wt.BgD;
                dst.Card = wt.CardD;
                dst.CardSel = wt.FloatD;
                dst.Text = wt.InkD;
                dst.Sub = wt.SubD;
                dst.Body = Color.Lerp(wt.InkD, wt.SubD, 0.25f);
                dst.Ink = new Color(0.055f, 0.062f, 0.075f, 1f);
                dst.Notch = TH_DARK.Notch;
                dst.Home = TH_DARK.Home;
                dst.Accent = wt.AccD;
                dst.Chevron = wt.SubD;
            }
            else
            {
                dst.Panel = wt.BgL;
                dst.Card = wt.CardL;
                dst.CardSel = Color.Lerp(wt.CardL, wt.AccL, 0.12f);
                dst.Text = wt.InkL;
                dst.Sub = wt.SubL;
                dst.Body = Color.Lerp(wt.InkL, wt.SubL, 0.22f);
                dst.Ink = wt.InkL;
                dst.Notch = TH_LIGHT.Notch;
                dst.Home = TH_LIGHT.Home;
                dst.Accent = wt.AccL;
                dst.Chevron = wt.DimL;
            }
            return dst;
        }

        private void RebuildSkinPanels()
        {
            float S = sc;
            Texture2D[] old = new Texture2D[] { tPanelD, tPanelL, tBezelD, tBezelL, tCardD, tCardL, tCardSelD, tCardSelL };
            for (int i = 0; i < old.Length; i++) if (old[i] != null) Destroy(old[i]);

            Theme dTh = GetSkinTheme(true);
            Theme lTh = GetSkinTheme(false);
            WxTone wt = WxT;

            tPanelD = RoundTex((int)(PW * S), (int)(H * S), (int)(RADIUS * S), dTh.Panel);
            tPanelL = RoundTex((int)(PW * S), (int)(H * S), (int)(RADIUS * S), lTh.Panel);
            // 3px 真机微边框：消除“白板糊在深色游戏场景上”的割裂感
            tBezelD = RoundTex((int)((PW + 6f) * S), (int)((H + 6f) * S), (int)((RADIUS + 3f) * S), wt.BezelD);
            tBezelL = RoundTex((int)((PW + 6f) * S), (int)((H + 6f) * S), (int)((RADIUS + 3f) * S), wt.BezelL);
            tCardD = RoundTex((int)(320 * S), (int)(ROW_H * S), (int)(16 * S), dTh.Card);
            tCardL = RoundTex((int)(320 * S), (int)(ROW_H * S), (int)(16 * S), lTh.Card);
            tCardSelD = RoundTex((int)(320 * S), (int)(ROW_H * S), (int)(16 * S), dTh.CardSel);
            tCardSelL = RoundTex((int)(320 * S), (int)(ROW_H * S), (int)(16 * S), lTh.CardSel);
        }

        private void SetUiSkin(int idx)
        {
            int next = Mathf.Clamp(idx, 0, WxTones.Length - 1);
            if (next == uiSkin) return;
            uiSkin = next;
            try { if (skinCfg != null) { skinCfg.Value = uiSkin; Config.Save(); } } catch { }
            // 清空聊天气泡缓存，让新皮肤的气泡色与不对称圆角立即生效
            foreach (KeyValuePair<string, Texture2D> kv in bubbleCache)
                if (kv.Value != null) Destroy(kv.Value);
            bubbleCache.Clear();
            apBuilt = false;
            wxBuilt = false;
            apiStyleBuilt = false;
            RebuildSkinPanels();
            BuildAppIcons();
            ApplyTheme();
        }

        // 切换主题：只换引用和文字颜色，不重建贴图
        private void ApplyTheme()
        {
            th = GetSkinTheme(darkMode);

            tPanel = darkMode ? tPanelD : tPanelL;
            tShadow = darkMode ? tShadowD : tShadowL;
            tBezel = darkMode ? tBezelD : tBezelL;
            tCard = darkMode ? tCardD : tCardL;
            tCardSel = darkMode ? tCardSelD : tCardSelL;
            tNotch = darkMode ? tNotchD : tNotchL;
            tHome = darkMode ? tHomeD : tHomeL;

            if (sTime == null) return;
            sTime.normal.textColor = th.Sub;
            sClock.normal.textColor = th.Text;
            sTitle.normal.textColor = th.Text;
            sName.normal.textColor = th.Text;
            sSub.normal.textColor = th.Sub;
            sBody.normal.textColor = th.Body;
            sNum.normal.textColor = th.Text;
            sNumLbl.normal.textColor = th.Sub;
            sChevron.normal.textColor = th.Chevron;
            sBigCenter.normal.textColor = th.Text;
            sSubCenter.normal.textColor = th.Sub;
            sPill.normal.textColor = th.Text;
            sBtnPlain.normal.textColor = th.Text;
            sBtnTxt.normal.textColor = WxOnAcc;
            sOnAccent.normal.textColor = WxOnAcc;
            // 极简先锋的微信图标在深色/浅色下反色，切日夜时同步重绘图标
            if (ready && uiSkin == 4) BuildAppIcons();
        }

        private GUIStyle MakeStyle(int size, Color c, FontStyle fs, TextClipping clip)
        {
            GUIStyle s = new GUIStyle();
            if (font == null) font = PickFont();
            s.font = font;
            s.fontSize = size;
            s.fontStyle = fs;
            s.normal.textColor = c;
            // 只设 normal 是不够的：输入框拿到焦点后 Unity 会用 focused 状态的颜色，
            // 默认是白色 —— 浅色主题下就是白底白字，看起来像"输入没反应""没有光标"。
            s.hover.textColor = c;
            s.focused.textColor = c;
            s.active.textColor = c;
            s.wordWrap = false;
            s.clipping = clip;
            s.alignment = TextAnchor.UpperLeft;
            return s;
        }

        // iOS 的连续曲率圆角（squircle）：用 L4 范数代替圆弧的 L2，
        // 直边到角部的曲率不再突变。所有圆角贴图都走这里，一处改全局受益。
        private float SqCornerAlpha(float x, float y, float w, float h, float r)
        {
            float cr = Mathf.Min(r, Mathf.Min(w, h) * 0.5f);
            float px = x + 0.5f, py = y + 0.5f;
            float cx = Mathf.Clamp(px, cr, w - cr);
            float cy = Mathf.Clamp(py, cr, h - cr);
            float dx = Mathf.Abs(px - cx), dy = Mathf.Abs(py - cy);
            float d;
            // 正圆 / 胶囊（半径已到短边一半）必须保持真圆弧，
            // 否则头像、黑胶中心封面、搜索框两端都会被拉成圆角方块。
            if (cr >= Mathf.Min(w, h) * 0.5f - 1.5f)
                d = Mathf.Sqrt(dx * dx + dy * dy);
            else
            {
                float d4 = dx * dx * dx * dx + dy * dy * dy * dy;
                d = Mathf.Sqrt(Mathf.Sqrt(d4));
            }
            return Mathf.Clamp01(cr - d + 0.5f);
        }

        // 45° 斜切角战术贴图（2077 游戏内 HUD 风格：右上角与左下角 45° 切角 + 1px 霓虹描边）
        // 注意 Texture2D 的 y=0 是贴图底部，对应屏幕下方
        private Texture2D ChamferTex(int w, int h, int cut, Color fill, Color border, bool hasBorder)
        {
            Texture2D t = new Texture2D(w, h, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[w * h];
            float c = Mathf.Min(cut, Mathf.Min(w, h) * 0.35f);
            float invSqrt2 = 0.70710678f;
            for (int y = 0; y < h; y++)
            {
                float py = y + 0.5f;
                for (int x = 0; x < w; x++)
                {
                    float px0 = x + 0.5f;
                    // 四边到边缘的距离（内为正）
                    float dEdge = Mathf.Min(Mathf.Min(px0, w - px0), Mathf.Min(py, h - py));
                    // 右上切角（x 近 w，y 近 h）与左下切角（x 近 0，y 近 0）
                    float dTR = ((w - px0) + (h - py) - c) * invSqrt2;
                    float dBL = (px0 + py - c) * invSqrt2;
                    float inside = Mathf.Min(dEdge, Mathf.Min(dTR, dBL));
                    float outerA = Mathf.Clamp01(inside + 0.5f);
                    if (outerA <= 0.001f)
                    {
                        px[y * w + x] = new Color32(0, 0, 0, 0);
                        continue;
                    }
                    Color col = fill;
                    if (hasBorder)
                    {
                        float innerA = Mathf.Clamp01(inside - 0.95f);
                        col = Color.Lerp(border, fill, innerA);
                    }
                    px[y * w + x] = new Color(col.r, col.g, col.b, col.a * outerA);
                }
            }
            t.SetPixels32(px);
            t.Apply(false, false);
            return t;
        }

        private void EnsureScanlineTex()
        {
            if (tScanline == null)
            {
                // 4×4 像素（64 字节）：极细腻隔行扫描线
                tScanline = new Texture2D(4, 4, TextureFormat.ARGB32, false);
                tScanline.wrapMode = TextureWrapMode.Repeat;
                tScanline.filterMode = FilterMode.Point;
                Color32 clear = new Color32(0, 0, 0, 0);
                Color32 line = new Color32(0, 0, 0, 255);
                Color32[] px = new Color32[16];
                for (int y = 0; y < 4; y++)
                    for (int x = 0; x < 4; x++)
                        px[y * 4 + x] = (y % 2 == 0) ? line : clear;
                tScanline.SetPixels32(px);
                tScanline.Apply(false, false);
            }
            if (tHoloSweep == null)
            {
                // 1×32 像素（128 字节）：上下羽化的全息光带，像 2077 义眼刷新波一样柔滑扫过
                tHoloSweep = new Texture2D(1, 32, TextureFormat.ARGB32, false);
                tHoloSweep.wrapMode = TextureWrapMode.Clamp;
                tHoloSweep.filterMode = FilterMode.Bilinear;
                Color32[] spx = new Color32[32];
                for (int y = 0; y < 32; y++)
                {
                    float u = y / 31f;
                    // 底部清晰微亮、向上平滑拖尾消散
                    float a = Mathf.Sin(u * Mathf.PI);
                    a = a * a;
                    spx[y] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
                tHoloSweep.SetPixels32(spx);
                tHoloSweep.Apply(false, false);
            }
        }

        // 夜之城 2077 全息义眼覆盖层：克制、柔和、绝不晃眼
        private void DrawCyberOverlay(Rect r)
        {
            if (uiSkin != 5) return;
            EnsureScanlineTex();
            float now = Time.realtimeSinceStartup;
            if (cyberLastPage != page)
            {
                cyberLastPage = page;
                cyberBurstUntil = now + 0.16f;   // 切页瞬间 0.16s 轻盈微闪，不拖泥带水
            }

            Color old = GUI.color;
            // 1. 极细腻 CRT 扫描线（深色 4.5% / 浅色 1.8%，久看绝不疲劳）
            if (tScanline != null)
            {
                GUI.color = new Color(1f, 1f, 1f, (darkMode ? 0.045f : 0.018f) * panelAlpha);
                GUI.DrawTextureWithTexCoords(
                    new Rect(r.x + 8f, r.y + 12f, r.width - 16f, r.height - 24f),
                    tScanline, new Rect(0f, 0f, 1f, r.height / 4f));
            }

            Color cyRed = darkMode ? C(1.000f, 0.220f, 0.310f) : C(0.882f, 0.114f, 0.282f);
            Color cyCyan = darkMode ? C(0.000f, 0.900f, 0.980f) : C(0.008f, 0.518f, 0.780f);

            // 2. 平时：极柔和的义眼全息扫光（每 9 秒缓慢滑过一次，仅 4.5% 透明度，像呼吸一样自然）
            if (tHoloSweep != null)
            {
                float period = 9.0f;
                float phase = (now % period) / 2.6f;   // 前 2.6 秒缓慢扫过，后 6.4 秒完全静止
                if (phase < 1f)
                {
                    float bandH = 64f;
                    float sy = r.y + 28f + phase * (r.height - 56f - bandH);
                    float env = Mathf.Sin(phase * Mathf.PI);
                    GUI.color = new Color(cyCyan.r, cyCyan.g, cyCyan.b, (darkMode ? 0.055f : 0.03f) * env * panelAlpha);
                    GUI.DrawTexture(new Rect(r.x + 10f, sy, r.width - 20f, bandH), tHoloSweep);
                }
            }

            // 3. 切页瞬间：克制的 1px 渐隐微残影（ease-out 衰减，绝不甩大红大绿实心块）
            if (now < cyberBurstUntil)
            {
                float k = (cyberBurstUntil - now) / 0.16f;
                k = k * k;   // 平方衰减，收尾丝滑
                int seed = Mathf.FloorToInt(now * 24f);
                float y1 = r.y + 96f + ((seed * 67) % 420);
                float y2 = r.y + 160f + ((seed * 113) % 380);
                GUI.color = new Color(cyCyan.r, cyCyan.g, cyCyan.b, 0.18f * k * panelAlpha);
                GUI.DrawTexture(new Rect(r.x + 14f, y1, r.width - 28f, 1f), Texture2D.whiteTexture);
                GUI.color = new Color(cyRed.r, cyRed.g, cyRed.b, 0.20f * k * panelAlpha);
                GUI.DrawTexture(new Rect(r.x + 24f, y2, r.width - 48f, 1.2f), Texture2D.whiteTexture);
                // 仅在最边缘留极细微的 1.5px 信号刻痕，不压正文
                GUI.color = new Color(cyCyan.r, cyCyan.g, cyCyan.b, 0.35f * k * panelAlpha);
                GUI.DrawTexture(new Rect(r.x + 6f, y1 - 3f, 8f, 1.5f), Texture2D.whiteTexture);
                GUI.color = new Color(cyRed.r, cyRed.g, cyRed.b, 0.35f * k * panelAlpha);
                GUI.DrawTexture(new Rect(r.x + r.width - 16f, y2 + 3f, 10f, 1.5f), Texture2D.whiteTexture);
            }

            GUI.color = old;
        }

        private Texture2D RoundTex(int w, int h, int r, Color c)
        {
            Texture2D t = new Texture2D(w, h, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float a = SqCornerAlpha(x, y, w, h, r);
                    px[y * w + x] = new Color(c.r, c.g, c.b, c.a * a);
                }
            t.SetPixels32(px);
            t.Apply(false, false);
            return t;
        }

        // 不对称圆角气泡贴图：三个角大圆角，底部指向发送者一侧收成小圆角（并支持 1px 细腻描边）
        // 注意 Texture2D 的 y=0 是贴图底部，对应屏幕下方
        private Texture2D AsymBubbleTex(int w, int h, int rBig, int rSmall, bool tailRight,
            Color fill, Color border, bool hasBorder)
        {
            // 2× 超采样精确 SDF 烘焙 + 四周 1px(超采样) 内缩，确保直边与圆角共享完全一致的抗锯齿与描边厚度
            const int SS = 2;
            int sw = Mathf.Max(6, w * SS);
            int sh = Mathf.Max(6, h * SS);
            Texture2D t = new Texture2D(sw, sh, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[sw * sh];
            float pad = 1.0f;
            float lw = Mathf.Max(2f, sw - 2f * pad);
            float lh = Mathf.Max(2f, sh - 2f * pad);
            float maxR = Mathf.Min(lw, lh) * 0.5f;
            float rb = Mathf.Min(rBig * SS, maxR);
            float rs = Mathf.Min(rSmall * SS, maxR);
            float bw = 1.8f; // 2× 空间 1.8px ≈ 0.9dp，直边与圆角 100% 等厚
            float bOutA = border.a + fill.a * (1f - border.a);
            Color bCol = (bOutA > 0.001f)
                ? new Color(
                    (border.r * border.a + fill.r * fill.a * (1f - border.a)) / bOutA,
                    (border.g * border.a + fill.g * fill.a * (1f - border.a)) / bOutA,
                    (border.b * border.a + fill.b * fill.a * (1f - border.a)) / bOutA,
                    bOutA)
                : Color.clear;
            float halfW = lw * 0.5f;
            float halfH = lh * 0.5f;
            for (int y = 0; y < sh; y++)
            {
                float ly = (y + 0.5f) - pad;
                bool isBottom = (ly < halfH);
                int row = y * sw;
                for (int x = 0; x < sw; x++)
                {
                    float lx = (x + 0.5f) - pad;
                    bool isRight = (lx >= halfW);
                    float cr = (isBottom && (isRight == tailRight)) ? rs : rb;
                    float bx = Mathf.Max(0f, halfW - cr);
                    float by = Mathf.Max(0f, halfH - cr);
                    float qx = Mathf.Abs(lx - halfW) - bx;
                    float qy = Mathf.Abs(ly - halfH) - by;
                    float ox = Mathf.Max(qx, 0f);
                    float oy = Mathf.Max(qy, 0f);
                    float dist = Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(qx, qy), 0f) - cr;
                    float outerA = Mathf.Clamp01(0.5f - dist);
                    if (outerA <= 0.001f)
                    {
                        px[row + x] = new Color32(0, 0, 0, 0);
                        continue;
                    }
                    Color col = fill;
                    if (hasBorder)
                    {
                        float innerA = Mathf.Clamp01((-bw + 0.5f) - dist);
                        col = Color.Lerp(bCol, fill, innerA);
                    }
                    px[row + x] = new Color(col.r, col.g, col.b, col.a * outerA);
                }
            }
            t.SetPixels32(px);
            t.Apply(false, false);
            return t;
        }

        // 圆角矩形 SDF 投影：从机身边缘向外渐淡的两层柔光（近层紧、远层散）。
        // 关键：面板核心内部 alpha 必须是 0，否则整张贴图是一块实心黑，
        // 露出来就成了一圈硬边 + 一个直角方块印子（旧版就是这个问题）。
        private Texture2D ShadowTex(int w, int h, int padPx, int radiusPx, float blurPx,
            Color tint, float strength)
        {
            Texture2D t = new Texture2D(w, h, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[w * h];
            float cx = w * 0.5f, cy = h * 0.5f;
            float hw = (w - 2f * padPx) * 0.5f, hh = (h - 2f * padPx) * 0.5f;
            float rr = Mathf.Max(2f, radiusPx);
            float near = Mathf.Max(3f, blurPx * 0.34f);
            float far = Mathf.Max(near + 2f, blurPx);
            for (int y = 0; y < h; y++)
            {
                float qy = Mathf.Abs(y + 0.5f - cy) - (hh - rr);
                // 数组 y 小 = 屏幕下方；光从上方来，所以下方更浓、上方更淡
                float down = 0.30f + 0.70f * (1f - (float)y / h);
                for (int x = 0; x < w; x++)
                {
                    float qx = Mathf.Abs(x + 0.5f - cx) - (hw - rr);
                    float ox = Mathf.Max(qx, 0f), oy = Mathf.Max(qy, 0f);
                    float d = Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(qx, qy), 0f) - rr;
                    float dd = Mathf.Max(0f, d);
                    float dn = Mathf.Clamp01(1f - dd / near);
                    float df = Mathf.Clamp01(1f - dd / far);
                    float a = (dn * dn * 0.60f + df * df * 0.40f) * strength * down;
                    if (d < 0f) a = 0f;
                    px[y * w + x] = new Color(tint.r, tint.g, tint.b, Mathf.Clamp01(a));
                }
            }
            t.SetPixels32(px);
            t.Apply(false, false);
            return t;
        }

        // ================= 快捷键 =================
        // 面板开着时游戏键盘是被禁用的（InputGuard），Unity 的 Input 读不到按键，
        // 所以热键一直靠 Win32 的物理键状态兜底。改了键之后兜底也得跟着换。
        private static int VkOfKey(KeyCode k)
        {
            if (k >= KeyCode.F1 && k <= KeyCode.F12) return 0x70 + (k - KeyCode.F1);
            if (k >= KeyCode.A && k <= KeyCode.Z) return (int)'A' + (k - KeyCode.A);
            if (k >= KeyCode.Alpha0 && k <= KeyCode.Alpha9) return (int)'0' + (k - KeyCode.Alpha0);
            if (k >= KeyCode.Keypad0 && k <= KeyCode.Keypad9) return 0x60 + (k - KeyCode.Keypad0);
            switch (k)
            {
                case KeyCode.Space: return 0x20;
                case KeyCode.Escape: return 0x1B;
                case KeyCode.Tab: return 0x09;
                case KeyCode.Return: return 0x0D;
                case KeyCode.Insert: return 0x2D;
                case KeyCode.Delete: return 0x2E;
                case KeyCode.Home: return 0x24;
                case KeyCode.End: return 0x23;
                case KeyCode.PageUp: return 0x21;
                case KeyCode.PageDown: return 0x22;
                case KeyCode.BackQuote: return 0xC0;
                case KeyCode.Minus: return 0xBD;
                case KeyCode.Equals: return 0xBB;
                case KeyCode.LeftBracket: return 0xDB;
                case KeyCode.RightBracket: return 0xDD;
                case KeyCode.Semicolon: return 0xBA;
                case KeyCode.Quote: return 0xDE;
                case KeyCode.Comma: return 0xBC;
                case KeyCode.Period: return 0xBE;
                case KeyCode.Slash: return 0xBF;
                case KeyCode.Backslash: return 0xDC;
                case KeyCode.KeypadMultiply: return 0x6A;
                case KeyCode.KeypadPlus: return 0x6B;
                case KeyCode.KeypadMinus: return 0x6D;
                case KeyCode.KeypadPeriod: return 0x6E;
                case KeyCode.KeypadDivide: return 0x6F;
            }
            return 0;
        }

        private static KeyCode KeyOfVk(int vk)
        {
            if (vk >= 0x70 && vk <= 0x7B) return KeyCode.F1 + (vk - 0x70);
            if (vk >= 0x41 && vk <= 0x5A) return KeyCode.A + (vk - 0x41);
            if (vk >= 0x30 && vk <= 0x39) return KeyCode.Alpha0 + (vk - 0x30);
            if (vk >= 0x60 && vk <= 0x69) return KeyCode.Keypad0 + (vk - 0x60);
            switch (vk)
            {
                case 0x20: return KeyCode.Space;
                case 0x1B: return KeyCode.Escape;
                case 0x09: return KeyCode.Tab;
                case 0x0D: return KeyCode.Return;
                case 0x2D: return KeyCode.Insert;
                case 0x2E: return KeyCode.Delete;
                case 0x24: return KeyCode.Home;
                case 0x23: return KeyCode.End;
                case 0x21: return KeyCode.PageUp;
                case 0x22: return KeyCode.PageDown;
                case 0xC0: return KeyCode.BackQuote;
                case 0xBD: return KeyCode.Minus;
                case 0xBB: return KeyCode.Equals;
                case 0xDB: return KeyCode.LeftBracket;
                case 0xDD: return KeyCode.RightBracket;
                case 0xBA: return KeyCode.Semicolon;
                case 0xDE: return KeyCode.Quote;
                case 0xBC: return KeyCode.Comma;
                case 0xBE: return KeyCode.Period;
                case 0xBF: return KeyCode.Slash;
                case 0xDC: return KeyCode.Backslash;
                case 0x6A: return KeyCode.KeypadMultiply;
                case 0x6B: return KeyCode.KeypadPlus;
                case 0x6D: return KeyCode.KeypadMinus;
                case 0x6E: return KeyCode.KeypadPeriod;
                case 0x6F: return KeyCode.KeypadDivide;
            }
            return KeyCode.None;
        }

        // 配置里带 Ctrl / Alt / Shift 时，这些键必须真的按着。
        // 只看主键的话，「Ctrl+M」会退化成「裸 M」—— 打字时疯狂开关面板。
        private bool HotkeyModsDown()
        {
            try
            {
                if (hotkeyCfg == null) return true;
                System.Collections.Generic.IEnumerable<KeyCode> mods = hotkeyCfg.Value.Modifiers;
                if (mods == null) return true;
                bool ctrl = VkDown(0x11) || VkDown(0xA2)
                            || Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
                bool alt = VkDown(0x12) || VkDown(0xA3)
                           || Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
                bool shift = VkDown(0x10) || VkDown(0xA0)
                             || Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                foreach (KeyCode m in mods)
                {
                    if (m == KeyCode.LeftControl || m == KeyCode.RightControl) { if (!ctrl) return false; }
                    else if (m == KeyCode.LeftAlt || m == KeyCode.RightAlt) { if (!alt) return false; }
                    else if (m == KeyCode.LeftShift || m == KeyCode.RightShift) { if (!shift) return false; }
                }
                return true;
            }
            catch { return true; }
        }

        private int HotkeyVk()
        {
            try
            {
                if (hotkeyCfg == null) return 0x76;
                int vk = VkOfKey(hotkeyCfg.Value.MainKey);
                return vk > 0 ? vk : 0x76;
            }
            catch { return 0x76; }
        }

        // 进入捕获时先把所有键的「当前状态」记下来：
        // 否则点按钮那一下还按着的键会被当成新快捷键。
        private void HkArm()
        {
            for (int vk = 0; vk < 256; vk++)
            {
                try { hkPrev[vk] = (GetAsyncKeyState(vk) & 0x8000) != 0; }
                catch { hkPrev[vk] = false; }
            }
            hkArmed = true;
        }

        private static bool VkDown(int vk)
        {
            try { return (GetAsyncKeyState(vk) & 0x8000) != 0; }
            catch { return false; }
        }

        // 扫一颗「刚刚按下」的键（鼠标键、修饰键不算）
        private int HkScan()
        {
            for (int vk = 0x08; vk <= 0xFE; vk++)
            {
                if (vk == 0x10 || vk == 0x11 || vk == 0x12) continue;   // Shift / Ctrl / Alt
                bool down = VkDown(vk);
                bool was = hkPrev[vk];
                hkPrev[vk] = down;
                if (down && !was) return vk;
            }
            return 0;
        }

        private void HkApply(int vk)
        {
            KeyCode k = KeyOfVk(vk);
            if (k == KeyCode.None) { hkCaptureMsg = "这个键不支持"; return; }
            if (k == KeyCode.Escape) { hkCapture = false; hkCaptureMsg = ""; return; }   // Esc 留给返回

            bool ctrl = VkDown(0x11), alt = VkDown(0x12);
            // 字母/数字单键会在打字时误触，必须配 Ctrl/Alt；功能键可以单用
            bool safeAlone = (k >= KeyCode.F1 && k <= KeyCode.F12)
                             || k == KeyCode.Insert || k == KeyCode.Delete || k == KeyCode.Home
                             || k == KeyCode.End || k == KeyCode.PageUp || k == KeyCode.PageDown
                             || (k >= KeyCode.Keypad0 && k <= KeyCode.Keypad9)
                             || k == KeyCode.KeypadMultiply || k == KeyCode.KeypadPlus
                             || k == KeyCode.KeypadMinus || k == KeyCode.KeypadPeriod
                             || k == KeyCode.KeypadDivide;
            if (!safeAlone && !ctrl && !alt)
            {
                hkCaptureMsg = "打字会误触，加 Ctrl 或换 F1–F12";
                return;
            }

            try
            {
                List<KeyCode> mods = new List<KeyCode>();
                if (ctrl) mods.Add(KeyCode.LeftControl);
                if (alt) mods.Add(KeyCode.LeftAlt);
                hotkeyCfg.Value = new BepInEx.Configuration.KeyboardShortcut(k, mods.ToArray());
                Config.Save();
                // 这颗键此刻正按着：把它在 Win32 兜底里的状态标成「已按下」，
                // 否则下一帧边沿检测会认为「刚按下」，顺手把面板关掉。
                igRawHeld[vk & 0xFF] = true;
                hkPrev[vk & 0xFF] = true;
                hkCapture = false;
                hkCaptureMsg = "";
                Logger.LogInfo("[AICHAT] hotkey = " + hotkeyCfg.Value);
            }
            catch (Exception e) { hkCaptureMsg = "保存失败"; Logger.LogWarning("[AICHAT] hotkey save: " + e.Message); }
        }

        // ================= 逻辑 =================
        private bool HotkeyDown()
        {
            try
            {
                if (hotkeyCfg == null) return Input.GetKeyDown(KeyCode.F7);
                return hotkeyCfg.Value.IsDown();
            }
            catch { return false; }
        }

        private void Update()
        {
            TickPendingFontSwitch();
            // 面板关着时，把「拦截游戏点击」用的状态彻底归零。
            // ScreenRect 是静态字段，会保留上一次手机的位置；万一 PanelOpen 没同步上，
            // 鼠标补丁就会把游戏自己的 UI（比如左下角进入建造模式的房子卡片）当成
            // "点在手机上"吞掉。关面板一律清零，绝不留残留。
            if (!open)
            {
                PanelOpen = false;
                ScreenRect = new Rect(0, 0, 0, 0);
                GameUiGuard.uiDrag = false;
                // 手机整个关掉时把扫码登录页也收掉，别让轮询协程在后台继续跑
                if (qrOpen) { qrGen++; qrOpen = false; }
            }
            // 鼠标在窗口外松开时 IMGUI 可能收不到 MouseUp —— 用 Win32 的物理左键状态兜底，
            // 避免 uiDrag 卡在 true、让游戏一直以为指针悬在 UI 上。
            else if (GameUiGuard.uiDrag && (GetAsyncKeyState(0x01) & 0x8000) == 0)
                GameUiGuard.uiDrag = false;

            // 面板开着就把游戏键盘整个关掉。
            // 之前只有 Input.GetKeyDown 那套旧补丁，而游戏读的是新 Input System ——
            // 所以 ESC / 空格 / WASD 一直照传（按 ESC 返回会顺手把游戏暂停）。
            // 这里走 InputGuard 的 DisableDevice；F7/F8/Esc 有下面的 Win32 兜底，不怕失声。
            SetGameKeyboard(!open);

            // 输入框聚焦时游戏键盘会被 InputGuard 关掉，Unity 的输入随之失声 ——
            // F7 / Esc 用 Win32 兜一层，保证任何时候都能退出（不再占用 F8）
            bool kHot = IgRawKeyDown(HotkeyVk());   // 面板开着时 Unity 读不到键，只能问 Win32
            bool kEsc = IgRawKeyDown(0x1B);   // VK_ESCAPE

            // 物理 Ctrl：游戏键盘被禁用时 Input.GetKey 读不到，一并问 Win32
            bool ctrlRaw = (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))
                           || VkDown(0x11) || VkDown(0xA2);

            bool ctrlF7 = ctrlRaw && Input.GetKeyDown(KeyCode.F7);

            // 同一次按键可能被两个来源各读一次（Unity 输入 + Win32 兜底，常落在相邻两帧），
            // 那样 F7 会"打开又立刻关上"，看着像没反应。加一个 250ms 的锁去重。
            float nowT = Time.unscaledTime;
            bool hotNow = (HotkeyDown() || kHot) && HotkeyModsDown();
            if (hkCapture) hotNow = false;

            // 设置页正在「按任意键」：这颗键只用来改快捷键，不能顺手开关面板
            if (hkCapture && hkArmed)
            {
                int vkNew = HkScan();
                if (vkNew != 0)
                {
                    HkApply(vkNew);
                    hotNow = false;
                }
            }
            if (hotNow && nowT < hotLock) hotNow = false;
            if (hotNow) hotLock = nowT + 0.25f;

            // F9 / F10：自查用。F9 依次跳到几个改过的页面，F10 把当前画面截到
            // ParaAIChat.data\_shot_*.png —— 改完 UI 不用等人截图，自己看一眼。
            bool f9Now = ctrlRaw && IgRawKeyDown(0x78);
            bool f10Now = ctrlRaw && IgRawKeyDown(0x79);
            bool f11Now = ctrlRaw && IgRawKeyDown(0x7A);   // 自查：dump 角色游戏数据
            bool f12Now = ctrlRaw && IgRawKeyDown(0x7B);   // 自查：直接发一句话，看提示词和回复

            bool escNow = Input.GetKeyDown(KeyCode.Escape) || kEsc;
            if (escNow && nowT < escLock) escNow = false;
            if (escNow) escLock = nowT + 0.20f;

            if (f9Now)
            {
                if (!open) { open = true; Refresh(); }
                else DebugNextPage();
            }
            if (f10Now) DebugShot();
            if (f11Now) DebugCharDump();

            if (ctrlF7)
            {
                SatisfyHouseholdNeeds();
            }
            else if (hotNow)
            {
                // 拍照流程里按热键 = 取消，直接把面板叫回来
                if (watchingPhoto) CancelPhotoFlow();
                else
                {
                    open = !open;
                    if (open) Refresh();
                }
            }
            else if (watchingPhoto && escNow)
            {
                CancelPhotoFlow();
            }
            else if (open && escNow)
            {
                if (page == 4) { page = 3; cropSrc = null; }
                else if (page == 25) page = 5;   // 示例对话 → 人设
                else if (page == 5) page = 1;
                else if (page == 6)
                {
                    if (roomDrawer != 0 || grpSheetOpen) { roomDrawer = 0; grpSheetOpen = false; }
                    else page = roomFrom; // 群聊 → 来处（微信会话 / 群聊列表）
                }
                else if (page == 19) page = roomNewFrom;   // 新建群 → 来处
                else if (page == 23) page = 7;       // 发一条 → 朋友圈
                else if (page == 24) page = 14;      // 群聊列表 → 发现
                else if (page == 7) page = 14;       // 朋友圈 → 微信
                else if (page == 8) page = meFrom;   // 我的账号：从哪进回哪去
                else if (page == 9)
                {
                    if (fontPickerOpen) fontPickerOpen = false;
                    else if (bgPickOpen) bgPickOpen = false;
                    else if (setSub != 0) { hkCapture = false; setSub = 0; setScroll = Vector2.zero; }
                    else page = 0;
                }
                else if (page == 10) { if (dtSheetOpen) dtSheetOpen = false; else page = 0; }
                else if (page == 11) page = 0;
                else if (page == 12) { if (nsPlayer) nsPlayer = false; else if (nsTab != 0) nsTab = 0; else page = 0; }
                else if (page == 13) page = 14;      // 旧通讯录页 → 微信
                else if (page == 14) page = 0;       // 微信 → 主屏
                else if (page == 15) { if (!ApiSheetBack()) page = 9; }   // 有浮层先关浮层
                else if (page == 16) page = memFrom; // 记忆 → 来处（聊天页 / AI 设置）
                else if (page == 17) page = 9;       // 诊断与报错 → 设置
                else if (page == 18) { if (!ApiSheetBack()) { apiTgt = 0; page = 15; } }   // 副 API：先关浮层
                else if (page == 20) { RiCommit(); page = 6; }   // 聊天信息 → 群聊（顺手存群名/公告）
                else if (page == 21) page = 20;      // 群记忆 → 聊天信息
                else if (page == 22) page = 15;      // 向量记忆 → AI 对话
                else if (page == 26) page = moSetFrom; // 朋友圈设置 → 来处（设置 / 朋友圈）
                else if (page == 27) NearbyLeavePage(); // 附近 → 主屏（已结束态自动清空）
                else if (page == 28) WbLeavePage();     // 世界书 → 逐级返回至主屏
                else if (page == 29) page = 14;         // 零钱钱包 → 微信
                else if (page == 35)
                {
                    if (biliQrOpen) { biliQrOpen = false; biliQrGen++; }
                    else if (biliInPlayer) biliInPlayer = false;
                    else page = 0;
                }
                else if (page == 36) page = studioFrom; // 片场 App → 来处（主屏 / 朋友圈设置）
                else if (page == 37) page = voiceFrom;  // 角色语音条设置 → 来处（AI 设置 / 联系人详情）
                else if (page == 3) GoAvatarBack();
                else if (page == 2)
                {
                    if (chatDrawer != 0 || rpSheetOpen) { chatDrawer = 0; rpSheetOpen = false; }
                    else page = chatFrom; // 聊天：回会话列表或人物详情
                }
                else if (page == 1) page = 14;       // 人物详情 → 微信通讯录
                else open = false;
            }

            TickPhotoMode();
            TickImport();   // 打开文件夹后，检测放进去的新图片并自动应用
            TickThumbs();   // 选图面板的缩略图：只在 Update 里解码，OnGUI 一律不碰 render target
            TickNativePick();   // 系统选图窗口的结果：只读文件，不阻塞、不碰窗口句柄
            TickVoiceDuck();    // 角色语音条播放时平滑闪避音乐与 B 站视频音量
            TickAutoFollowSelected(); // 绑定市民「跟随当前选中市民」自动切视角
            TickMeetups();      // 微信线下约见定时派发（到点自动让市民前往玩家家或指定地段）
            TickDailyTasks();   // 备忘录 Daily Task 定时提醒与随手记静默自动保存
            TickAutoMoments();  // 朋友圈 NPC 后台自动发动态（默认关闭，开启后按设定现实分钟触发）
            AuditTick();        // 开发期 UI 巡检钩子：检测到 _audit_run.txt 才触发，平时零开销
            NearbyTick();       // 附近面对面交谈侦测（1s 轮询一次，平时零 API 开销）
            ProactiveTick();    // 市民主动发微信巡检（12s 轮询一次，平时零 API 开销）
            UpdateUiShield();   // 同步 UGUI 透明挡板，彻底阻断鼠标穿透到游戏底下的按钮（如暂停/菜单/肖像）
            // 裁剪页滚轮：每帧取一次，OnGUI 里只允许消费一次
            cropWheel = Input.mouseScrollDelta.y;
            cropWheelUsed = false;

            if (Input.GetKey(KeyCode.LeftControl) && Input.GetKeyDown(KeyCode.P)) CallTakePhoto();

            // 音乐播放跟页面无关：以前 MuTick 只在「画音乐页」时调用，
            // 待在别的 App 里就检测不到播完，必须切回音乐界面才会缓冲下一首。
            MuTick();

            MotionTick();   // 动画每帧只在 Update 里推进一次（OnGUI 会被调用 2~3 次）

            // 面板关着的时候一定把游戏键盘还回去：否则一旦在输入框里关过手机，
            // 键盘会一直处于屏蔽状态，F7 再也叫不出来。
            if (!open) SetGameKeyboard(true);

            if (open && Time.unscaledTime > nextRefresh)
            {
                nextRefresh = Time.unscaledTime + 6f;
                Refresh();
            }

            // 窗口尺寸变了（全屏/改分辨率）就跟着换高度
            if (Mathf.Abs(Screen.height - lastScreenH) > 1f)
            {
                lastScreenH = Screen.height;
                float nh = CalcH();
                if (Mathf.Abs(nh - H) > 1f)
                {
                    H = nh;
                    try { BuildAssets(); ApplyTheme(); }
                    catch (Exception e) { Logger.LogWarning("[AICHAT] rebuild failed: " + e.Message); }
                }
            }
        }

        private void Refresh()
        {
            try
            {
                members.Clear();
                HashSet<ulong> added = new HashSet<ulong>();
                List<AssetCharacter> all = CharacterManager.Instance.Characters;
                AssetCharacter selfC = HasBoundSelf ? GetBoundSelfChar() : null;
                if (selfC != null)
                {
                    // 绑定市民模式：严格按「当前绑定市民的同家庭成员 + 当前绑定市民自己的真实关系网」隔离，绝不混入别的家庭或别的市民的朋友！
                    ulong selfHhGuid = (selfC.Household != null) ? selfC.Household.GUID : 0UL;
                    if (all != null && selfHhGuid != 0UL)
                    {
                        for (int i = 0; i < all.Count; i++)
                        {
                            AssetCharacter c = all[i];
                            if (c == null || c.Household == null || c.Household.GUID != selfHhGuid) continue;
                            if (c.GUID != 0) added.Add(c.GUID);
                            members.Add(c);
                            if (members.Count >= 20) break;
                        }
                    }
                    else if (selfC.GUID != 0 && !added.Contains(selfC.GUID))
                    {
                        added.Add(selfC.GUID);
                        members.Add(selfC);
                    }
                    if (selfC.Data != null && selfC.Data.Relationships != null)
                    {
                        for (int i = 0; i < selfC.Data.Relationships.Count && members.Count < 45; i++)
                        {
                            ulong otherGuid = selfC.Data.Relationships[i].With;
                            if (otherGuid == 0 || otherGuid == selfC.GUID || added.Contains(otherGuid)) continue;
                            AssetCharacter other = null;
                            try { other = CharacterManager.Instance.GetCharacterByGUID(otherGuid); } catch { }
                            if (other == null) continue;
                            added.Add(otherGuid);
                            members.Add(other);
                        }
                    }
                }
                else if (all != null)
                {
                    // 未绑定市民（OC 模式）：显示当前玩家家庭成员
                    for (int i = 0; i < all.Count; i++)
                    {
                        AssetCharacter c = all[i];
                        if (c == null || !c.IsInHousehold) continue;
                        if (c.GUID != 0) added.Add(c.GUID);
                        members.Add(c);
                        if (members.Count >= 20) break;
                    }
                }
                Logger.LogInfo("[AICHAT] refresh members=" + members.Count
                    + " all=" + ((all == null) ? -1 : all.Count));
                if (selected == null && members.Count > 0) selected = members[0];
                if (selected != null && !members.Contains(selected)) selected = members.Count > 0 ? members[0] : null;
                lastError = "";
            }
            catch (Exception e)
            {
                lastError = e.GetType().Name + ": " + e.Message;
            }
        }

        // 名字每帧被调几十次（会话列表、群聊每行、气泡、头像）。
        // c.Data 要穿过游戏对象取组件，大存档下不便宜 —— 缓存 3 秒，
        // 用实例 ID 做键（用对象引用当 key 碰上已销毁对象会出问题）。
        private readonly Dictionary<int, string> nameCache = new Dictionary<int, string>();
        private float nameCacheAt = -999f;

        private static bool HasCjkChar(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
                if (s[i] >= '\u3040') return true; // 中日韩假名/汉字/谚文
            return false;
        }

        private string NameOf(AssetCharacter c)
        {
            if (c == null) return "未加载";
            float now = Time.unscaledTime;
            if (now - nameCacheAt > 3f) { nameCache.Clear(); nameCacheAt = now; }

            int id;
            try { id = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(c); } catch { id = 0; }
            if (id != 0)
            {
                string hit;
                if (nameCache.TryGetValue(id, out hit)) return hit;
            }

            string res;
            try
            {
                AssetCharacterData d = c.Data;
                if (d == null) res = "未加载";
                else
                {
                    string fn = (d.FirstName ?? "").Trim();
                    string ln = (d.LastName ?? "").Trim();
                    string sep = (fn.Length > 0 && ln.Length > 0 && !(HasCjkChar(fn) && HasCjkChar(ln))) ? " " : "";
                    string n = d.InvertFirstAndLastName
                        ? (ln + sep + fn).Trim()
                        : (fn + sep + ln).Trim();
                    res = string.IsNullOrEmpty(n) ? "无名" : n;
                }
            }
            catch { res = "读取失败"; }

            if (id != 0 && nameCache.Count < 400) nameCache[id] = res;
            return res;
        }

        // ================= 绘制 =================
        private void OnGUI()
        {
            // 输入框的光标色在 GUI.skin.settings 上，不是 GUIStyle 的属性。
            // Unity 默认是近白色 —— 深色主题看得见，浅色主题白底上看不见光标。
            try
            {
                GUI.skin.settings.cursorColor = WxInk;
                GUI.skin.settings.selectionColor = new Color(0.35f, 0.55f, 0.85f, 0.35f);
            }
            catch { }

            DrawPhotoTip();
            DrawProactiveBanner();
            DrawDailyTaskBanner();
            DrawFeedbackToasts();
            DrawDesktopLyrics();
            DrawBiliPipWindow();
            if (suppressDraw) { PanelOpen = false; GameUiGuard.uiDrag = false; return; }
            PanelOpen = open && anim > 0.02f;

            // IMGUI 事件是唯一保证能收到的鼠标来源：缓存坐标、记录「这一整段拖拽归手机」。
            // 旧 UnityEngine.Input 那几颗补丁对新 Input System 的游戏本体无效，别再依赖它们。
            Event evGui = Event.current;
            if (evGui != null)
            {
                GameUiGuard.NoteGui(evGui.mousePosition);
                if (evGui.type == EventType.MouseDown && evGui.button == 0)
                    GameUiGuard.uiDrag = (PanelOpen || BiliPipOpen) && GameUiGuard.PointerOnPhone();
                else if (evGui.type == EventType.MouseUp)
                    GameUiGuard.uiDrag = false;
            }

            if (!PanelOpen || !ready) { if (!PanelOpen && !BiliPipOpen) GameUiGuard.uiDrag = false; UpdateUiShield(); return; }

            float a = Mathf.Clamp01(anim);
            float ae = a;            // 曲线由弹簧负责，这里不再叠缓动
            panelAlpha = a;
            GUI.color = new Color(1f, 1f, 1f, a);

            // 面板出现：真机掏手机手感 —— 底部轻盈上浮 34px + 94%→100% 弹性展开
            bool tabMode = IsTabletView();
            float curW = CurPanelW();
            float curH = CurPanelH();
            float curSc = sc;
            if (tabMode)
            {
                // 平板模式自动适配屏幕上限，绝不超出游戏窗口
                float fitW = (Screen.width - 32f) / Mathf.Max(1f, curW);
                float fitH = (Screen.height - 32f) / Mathf.Max(1f, curH);
                curSc = Mathf.Min(sc, Mathf.Min(fitW, fitH));
                if (curSc < 0.65f) curSc = 0.65f;
                if (jbTabPosX < 0f || jbTabPosY < 0f)
                {
                    jbTabPosX = Mathf.Max(16f, (Screen.width - curW * curSc) * 0.5f);
                    jbTabPosY = Mathf.Max(16f, (Screen.height - curH * curSc) * 0.5f);
                }
                jbTabPosX = Mathf.Clamp(jbTabPosX, -curW * curSc + 160f, Screen.width - 160f);
                jbTabPosY = Mathf.Clamp(jbTabPosY, 8f, Screen.height - 90f);
            }

            float ps = 0.94f + 0.06f * ae;
            float riseY = (1f - ae) * 34f * curSc;
            float pwS = curW * curSc * ps, phS = curH * curSc * ps;
            float baseX = tabMode ? jbTabPosX : posX;
            float baseY = tabMode ? jbTabPosY : posY;
            float left = baseX + (curW * curSc - pwS) * 0.5f;
            float topY = baseY + riseY + (curH * curSc - phS) * 0.5f;

            // 逻辑坐标：面板内部一切从 (0,0) 起算，屏幕位置由下面的矩阵负责
            PanelRect = new Rect(0f, 0f, curW, curH);
            ScreenRect = new Rect(left, topY, pwS, phS);
            UpdateUiShield();

            HandleDrag();
            HandleHomeSwipe();   // 底部上滑 = 回桌面

            Matrix4x4 mOld = GUI.matrix;
            Matrix4x4 mBase = Matrix4x4.TRS(new Vector3(left, topY, 0f), Quaternion.identity,
                new Vector3(curSc * ps, curSc * ps, 1f));
            GUI.matrix = mBase;

            if (tabMode)
            {
                // 平板机身外壳：柔和阴影 + 金属微边框 + 圆角平板底板
                ApFill(new Rect(PanelRect.x - 6f, PanelRect.y - 4f, curW + 12f, curH + 14f), 32f,
                    new Color(0f, 0f, 0f, darkMode ? 0.42f : 0.24f));
                ApFill(new Rect(PanelRect.x - 3f, PanelRect.y - 3f, curW + 6f, curH + 6f), 29f,
                    darkMode ? new Color(0.24f, 0.26f, 0.31f, 0.95f) : new Color(0.76f, 0.78f, 0.82f, 0.95f));
                ApFill(PanelRect, 26f, WxBg);
            }
            else
            {
                // 阴影：外扩 SHADOW_PAD + 轻微下移，光从上方来
                GUI.DrawTexture(new Rect(PanelRect.x - SHADOW_PAD, PanelRect.y - SHADOW_PAD + 2f,
                    PW + SHADOW_PAD * 2f, H + SHADOW_PAD * 2f), tShadow);
                // 3px 真机微边框
                Color customBez, customBg;
                if (TryGetCustomSlotColor(5, out customBez))
                    ApFill(new Rect(PanelRect.x - 3f, PanelRect.y - 3f, PW + 6f, H + 6f), 29f, customBez);
                else if (tBezel != null)
                    GUI.DrawTexture(new Rect(PanelRect.x - 3f, PanelRect.y - 3f, PW + 6f, H + 6f), tBezel);
                if (TryGetCustomSlotColor(1, out customBg))
                    ApFill(PanelRect, 26f, customBg);
                else
                    GUI.DrawTexture(PanelRect, tPanel);
                DrawPhoneBackground(PanelRect);   // 放了 bg.png 才画，没放就是原来的纯色
            }
            // 状态栏（灵动岛 / 时间 / 信号）统一由 DrawChrome 在页面之后画一次。
            // 以前这里也画一遍，同一像素叠两次会发虚、看着像重影。

            // 键盘开关只由 Update 里的 SetGameKeyboard(!open) 决定。
            // 这里以前每帧「不在音乐页就恢复键盘」，把面板期间的屏蔽立刻解掉 ——
            // 这就是点手机/按 Esc 仍然穿透到游戏的原因。

            float top = PanelRect.y + (tabMode ? 36f : 48f);

            // 页面内容必须裁切在手机框内。转场时整页会横向平移（最多 32% 屏宽），不裁的话
            // 卡片、按钮乃至整个网易云都会"呲"到框外，看着就不像一台手机了。
            // BeginGroup 的矩形用 GUI 坐标（此刻矩阵已经是 mBase），所以它正好等于手机屏幕范围。
            GUI.matrix = mBase;
            try
            {
                if (tabMode)
                {
                    DrawPage(page, top);
                    DrawChrome(mBase);
                }
                else
                {
                    DrawPages(mBase, top);
                }

                // 夜之城 2077 动态扫描线与黑墙花屏脉冲覆盖层
                GUI.matrix = mBase;
                DrawCyberOverlay(PanelRect);

                // Home 条固定在面板底部，不跟着任何过渡一起动
                GUI.matrix = mBase;
                float homeW = tabMode ? 180f : 126f;
                GUI.DrawTexture(new Rect(PanelRect.x + (curW - homeW) * 0.5f, PanelRect.y + curH - 9f, homeW, 4.6f), HomeTex());
            }
            finally
            {
                GUI.matrix = mBase;
            }
            GUI.color = Color.white;
            GUI.matrix = mOld;
        }

        // ================= 页面层 =================
        // 为什么不用"横向滑入"：Unity 的 IMGUI 裁剪框会跟着 GUI.matrix 一起映射，
        // 想在"被平移过的图层"上裁出手机屏幕那块区域，实测怎么调都会漏（BeginClip 还会连带
        // 把坐标系一起搬走）。所以改成**只用缩放**的转场：
        //   · 打开 App：旧页原地不动，新页从 92% 放大到 100%（iOS 点开 App 就是这个感觉）
        //   · 返回主屏：主屏从 96% 长到 100%，旧页缩到 90% 并让位
        // 卡片永远比手机小，天然不会画到框外 —— 不需要裁切，也不会有缝。
        private void DrawPages(Matrix4x4 mBase, float top)
        {
            bool closing = closeT > 0.002f && page != 0;
            bool pushing = !closing && pgT < 1f && pgFrom >= 0 && pgFrom != page;

            if (closing)
            {
                // 线性映射：手指拖多少，卡片就缩多少（1:1 直接操纵）。
                float e = Mathf.Clamp01(closeT);
                // 主屏做克制的景深回弹（0.94 → 1.0），更有真机层次感
                float homeS = 0.94f + 0.06f * e;
                DrawPageLayer(0, top, Scaled(mBase, homeS, 0f), false, true);
                float dy = -H * 0.16f * e * (1f - e) * 2f
                           * (1f - Mathf.Clamp01((e - 0.36f) / 0.26f));
                DrawClosingTransition(mBase, top, page, e, dy, true);
                DrawChrome(mBase);
                return;
            }

            if (pushing)
            {
                float e = Mathf.Clamp01(PgEase());
                bool isHomeTransition = (pgFrom == 0 || page == 0);

                if (!isHomeTransition)
                {
                    // App 内部子页跳转：真·iOS 横向视差推入 / 返回！
                    // 裁切窗严格收在顶部圆角下方 (y=36) 到 Home 条上方 (H-50) 的直边屏体内，
                    // 彻底保留手机四个 42px 大圆角不被直边矩形盖住，0 溢出、0 尖角！
                    const float clipTop = 36f;
                    const float clipBot = 14f;
                    Rect clipBody = new Rect(0f, clipTop, PW, H - clipTop - clipBot);
                    GUI.matrix = mBase;
                    GUI.BeginGroup(clipBody);
                    try
                    {
                        if (pgDir >= 0)
                        {
                            // Push 推入：旧页向左轻退 24% 并微暗，新页从右侧丝滑滑入
                            float backX = -PW * 0.24f * e;
                            float frontX = PW * (1f - e);

                            GUI.BeginGroup(new Rect(backX, -clipTop, PW, H));
                            DrawPageLayer(pgFrom, top, mBase, false, true);
                            if (tCardWhite != null)
                            {
                                Color dc = GUI.color;
                                ApFill(PanelRect, RADIUS, new Color(0f, 0f, 0f, 0.14f * e));
                            }
                            GUI.EndGroup();

                            // 前景页左侧柔光投影条
                            if (tCardWhite != null && frontX > 1f)
                            {
                                Color sc0 = GUI.color;
                                for (int k = 0; k < 4; k++)
                                {
                                    GUI.color = new Color(0f, 0f, 0f, (0.09f - k * 0.02f) * (1f - e * 0.6f));
                                    GUI.DrawTexture(new Rect(frontX - (k + 1) * 2.5f, 0f, 2.5f, clipBody.height), tCardWhite);
                                }
                                GUI.color = sc0;
                            }

                            GUI.BeginGroup(new Rect(frontX, -clipTop, PW, H));
                            DrawPageLayer(page, top, mBase, true, true);
                            GUI.EndGroup();
                        }
                        else
                        {
                            // Pop 返回：目标页从 -24% 滑回 0 并变亮，当前页向右丝滑退出
                            float backX = -PW * 0.24f * (1f - e);
                            float frontX = PW * e;

                            GUI.BeginGroup(new Rect(backX, -clipTop, PW, H));
                            DrawPageLayer(page, top, mBase, false, true);
                            if (tCardWhite != null)
                            {
                                Color dc = GUI.color;
                                ApFill(PanelRect, RADIUS, new Color(0f, 0f, 0f, 0.14f * (1f - e)));
                            }
                            GUI.EndGroup();

                            if (tCardWhite != null && frontX > 1f)
                            {
                                Color sc0 = GUI.color;
                                for (int k = 0; k < 4; k++)
                                {
                                    GUI.color = new Color(0f, 0f, 0f, (0.09f - k * 0.02f) * (1f - e));
                                    GUI.DrawTexture(new Rect(frontX - (k + 1) * 2.5f, 0f, 2.5f, clipBody.height), tCardWhite);
                                }
                                GUI.color = sc0;
                            }

                            GUI.BeginGroup(new Rect(frontX, -clipTop, PW, H));
                            DrawPageLayer(pgFrom, top, mBase, false, true);
                            GUI.EndGroup();
                        }
                    }
                    finally
                    {
                        GUI.EndGroup();
                    }
                    DrawChrome(mBase);
                    return;
                }

                // 桌面 ↔ App：图标弹簧展开 / 收回 + 桌面轻盈景深呼吸（1.0 ↔ 0.94）
                if (pgDir < 0)
                {
                    float homeS = 0.94f + 0.06f * e;
                    DrawPageLayer(page, top, Scaled(mBase, homeS, 0f), false, true);
                    DrawClosingTransition(mBase, top, pgFrom, e, 0f, page == 0);
                }
                else
                {
                    float homeS = 1f - 0.06f * e;
                    DrawPageLayer(pgFrom, top, Scaled(mBase, homeS, 0f), false, true);
                    float s = 0.28f + 0.72f * e;
                    Matrix4x4 mIn = ScaledAt(mBase, s, pgAnchor);
                    DrawPageLayer(page, top, mIn, true, true);

                    float fadeIn = 1f - Mathf.Clamp01(e / 0.42f);
                    if (fadeIn > 0.01f && tPanel != null)
                    {
                        GUI.matrix = mIn;
                        Color oc = GUI.color;
                        GUI.color = new Color(1f, 1f, 1f, fadeIn);
                        GUI.DrawTexture(PanelRect, tPanel);
                        GUI.color = oc;
                        GUI.matrix = mBase;
                    }
                }
                DrawChrome(mBase);
                return;
            }

            GUI.matrix = mBase;
            DrawPage(page, top);
            // 状态栏统一在页面之后画：网易云这类页面会用整屏底色盖住外壳那条，
            // 只有画在后面，才会永远只有一条、且不随页面缩放。
            DrawChrome(mBase);
        }

        // 退出转场的收尾。真机不会把整页内容一路等比压成 2% 的糊长条：
        //   · iOS / Android 都只让窗口缩到接近图标大小，内容在中途淡出；
        //   · Android 的 RemoteAnimation 用一层 floatView 画「app 图标」，
        //     真图标先隐藏；浮层和真图标完全重合时淡出、真图标显示，
        //     观感就是「应用收进图标」，不会看到糊成一片的小方块。
        // 这里照这个思路：整页中心一路收敛到图标，末段从竖长条压成方形，
        // 再由一枚「真图标大小」的浮层交叉淡入淡出，完成交接。
        //
        // iconHandoff：只有回主屏才需要那枚图标浮层。子页面返回到父页面时，
        // 父页上并没有"真图标"接住，浮层会变成一个齿轮浮在设置页中间 —— 所以按需关掉。
        private void DrawClosingTransition(Matrix4x4 mBase, float top, int pg, float e, float dy, bool iconHandoff)
        {
            Vector2 a = AnchorFor(pg);
            const float CONTENT_END = 0.62f;   // 整页收成小方块就交棒，不留深色直角长条
            const float ICON_START = 0.56f;    // 交叉淡入：和整页小方块重叠一小段

            if (!iconHandoff)
            {
                // 子页返回：同一段缩放的逆放，一路缩到很小就交还给父页，不画图标。
                //
                // 缩到后半段开始把内容盖掉 —— IMGUI 的 GUI.color 管不到 Label 文字，
                // 这里用同尺寸的主题底色贴图做遮罩，等价于整体淡出，卡片形状还留着。
                // 末段（>88%）干脆不画：那时只剩一个几像素的小块，画出来反而像污点。
                if (e > 0.88f) return;

                float s0 = 1f - 0.96f * e;
                float q0 = Mathf.Clamp01((e - 0.45f) / 0.55f);
                float sy0 = s0 * Mathf.Lerp(1f, PW / H, q0);
                Matrix4x4 m0 = ScaledAtXY(mBase, s0, sy0, a, dy, Mathf.Clamp01(e));
                DrawPageLayer(pg, top, m0, false, true);

                float fade = Mathf.Clamp01((e - 0.22f) / 0.50f);
                if (fade > 0.01f && tPanel != null)
                {
                    GUI.matrix = m0;
                    Color oc = GUI.color;
                    GUI.color = new Color(1f, 1f, 1f, fade);
                    GUI.DrawTexture(PanelRect, tPanel);
                    GUI.color = oc;
                }
                return;
            }

            if (e < CONTENT_END)
            {
                // 线性 1:1 跟手；中心一路精确移到图标，不再停在中途造成两层错位
                float s = 1f - 0.86f * (e / CONTENT_END);
                // 末段把 360:H 的竖长条压成方形 —— 真机交接时窗口已接近图标形状
                float q = Mathf.Clamp01((e - 0.45f) / (CONTENT_END - 0.45f));
                float sy = s * Mathf.Lerp(1f, PW / H, q);
                DrawPageLayer(pg, top, ScaledAtXY(mBase, s, sy, a, dy,
                    Mathf.Clamp01(e / CONTENT_END)), false, true);
            }

            if (e < ICON_START) return;
            float alpha = Mathf.Clamp01((e - ICON_START) / 0.10f)          // 淡入：接住整页
                        * (1f - Mathf.Clamp01((e - 0.90f) / 0.10f));       // 淡出：交给真图标
            if (alpha <= 0.002f) return;

            int idx = AppIconIndexForPage(pg);
            if (idx < 0 || appIcons == null || appIcons[idx] == null) return;

            // 浮层只比真图标大一点点 —— 放大太多会盖住时钟和其它图标（实测过）
            float u = Mathf.Clamp01((e - ICON_START) / (1f - ICON_START));
            float end = a.y > 0.80f ? 54f : 60f;      // Dock 图标比网格小一圈
            float size = Mathf.Lerp(76f, end, u);
            float cx = a.x * PW;
            float cy = a.y * H + dy;
            Rect r = new Rect(cx - size * 0.5f, cy - size * 0.5f, size, size);

            Color old = GUI.color;
            GUI.matrix = mBase;
            GUI.color = new Color(1f, 1f, 1f, alpha);
            GUI.DrawTexture(r, appIcons[idx]);
            DrawAppGlyph(r, idx);          // 纯 DrawTexture，会一起继承 alpha
            GUI.color = old;
        }

        // 非等比缩放 + 中心收敛：t=0 时整页覆盖面板，t=1 时矩形中心精确落在图标上。
        // 只用 pivot 缩放的话，缩到 40% 时中心还在半路，会和浮层图标错开两层（实测很难看）。
        private Matrix4x4 ScaledAtXY(Matrix4x4 m, float sx, float sy, Vector2 anchor, float dy, float t)
        {
            float ax = anchor.x * PW, ay = anchor.y * H;
            float cx = PW * 0.5f, cy = H * 0.5f;
            float tx = ax * (1f - sx) - (cx - ax) * sx * t;
            float ty = ay * (1f - sy) - (cy - ay) * sy * t + dy;
            return m * Matrix4x4.TRS(new Vector3(tx, ty, 0f), Quaternion.identity,
                new Vector3(sx, sy, 1f));
        }

        // 页面层级：0 主屏 / 1 一级 App / 2 二级（人物详情、AI 设置…）/ 3 三级（聊天、裁剪…）。
        // 判断「这次是往里开还是往外退」用，不参与布局。
        private static int PageLevel(int pg)
        {
            switch (pg)
            {
                case 0: return 0;
                case 8: case 9: case 10: case 11: case 12: case 14: case 27: case 28: case 36: return 1;
                case 1: case 3: case 6: case 7: case 15: case 17: case 20: case 26: case 29: case 37: return 2;
                case 2: case 4: case 5: case 16: case 18: case 21: return 3;
                default: return 1;
            }
        }

        // 每个页面「从哪来、回哪去」。返回时 page 会等于父页，用这个判方向比按层级猜准：
        // 「我的账号」有两个入口（主屏 / 朋友圈），层级表表达不了。
        private int ParentOf(int pg)
        {
            switch (pg)
            {
                case 2: return chatFrom;      // 聊天 → 来处（人物详情 / 会话列表）
                case 3: return avatarBackTo > 0 ? avatarBackTo : 1;   // 头像页 → 来处（人物详情 / 我的账号 / 设置）
                case 4: return 3;             // 裁切 → 头像页
                case 5: return 1;             // 人设 → 人物详情
                case 25: return 5;            // 示例对话 → 人设
                case 8: return meFrom;        // 我的账号 → 主屏 / 朋友圈
                case 1: return 14;            // 人物详情 → 微信
                case 23: return 7;   // 发一条 → 朋友圈
                case 6: return roomFrom;      // 群聊 → 来处（微信会话 / 群聊列表），返回动画才按「退」播
                case 19: return roomNewFrom;  // 发起群聊 → 来处
                case 24: return 14;           // 群聊列表 → 微信（发现页）
                case 7: case 13: case 29: return 14;   // 朋友圈 / 旧通讯录 / 零钱 → 微信
                case 15: return 9;            // AI 设置 → 设置
                case 16: return memFrom;      // 记忆 → 聊天页 / AI 设置
                case 17: return 9;            // 诊断与报错 → 设置
                case 18: return 15;           // 副 API → AI 对话
                case 20: return 6;            // 聊天信息 → 群聊
                case 21: return 20;           // 群记忆 → 聊天信息
                case 22: return 15;           // 向量记忆 → AI 设置（漏了这一条，返回时就按「开 App」播动画）
                case 26: return moSetFrom;    // 朋友圈设置 → 设置 / 朋友圈
                case 9: case 10: case 11: case 12: case 14: case 27: case 28: return 0;
                case 36: return studioFrom;
                case 37: return voiceFrom;
                default: return -1;
            }
        }

        // 子页（聊天 / 头像 / 裁切等）不在主屏网格里，退回它所属的那一级 App 图标当收尾，
        // 不能一律退到第一个图标（消息）—— 从设置里退出来却缩向消息图标，看着像缩错地方。
        private int AppIconIndexForPage(int pg)
        {
            for (int i = 0; i < Apps.Length; i++) if (Apps[i].page == pg) return i;
            int owner = (pg == 15 || pg == 16 || pg == 17 || pg == 18 || pg == 26) ? 9 : 14;
            if (pg == 1 || pg == 2 || pg == 3 || pg == 4 || pg == 5 || pg == 6 || pg == 7 || pg == 13
                || pg == 19 || pg == 20 || pg == 21 || pg == 24)
                owner = 14;
            for (int i = 0; i < Apps.Length; i++) if (Apps[i].page == owner) return i;
            return Apps.Length > 0 ? 0 : -1;
        }

        // 以面板中心为基准缩放，再整体上移 dy
        private Matrix4x4 Scaled(Matrix4x4 m, float s, float dy)
        {
            float cx = PW * 0.5f * (1f - s);
            float cy = H * 0.5f * (1f - s);
            return m * Matrix4x4.TRS(new Vector3(cx, cy + dy, 0f), Quaternion.identity, new Vector3(s, s, 1f));
        }

        // 贴顶缩放：上沿不动，只向左右下长开（开 App 用这个）
        private Matrix4x4 ScaledTop(Matrix4x4 m, float s)
        {
            float cx = PW * 0.5f * (1f - s);
            return m * Matrix4x4.TRS(new Vector3(cx, 0f, 0f), Quaternion.identity, new Vector3(s, s, 1f));
        }

        // 以某个点（面板归一化坐标 0~1）为锚点缩放：转场从被点的图标长出来，
        // 退出时反过来缩回同一个点。dy 是额外的手势方向位移，末段要归零。
        private Matrix4x4 ScaledAt(Matrix4x4 m, float s, Vector2 anchor, float dy = 0f)
        {
            float ax = anchor.x * PW, ay = anchor.y * H;
            return m * Matrix4x4.TRS(new Vector3(ax * (1f - s), ay * (1f - s) + dy, 0f),
                Quaternion.identity, new Vector3(s, s, 1f));
        }

        // 一层＝自己的矩阵 + 自己的底色（离场/动画那层铺底，挡住下面那层）
        private void DrawPageLayer(int pg, float top, Matrix4x4 m, bool interactive, bool opaque)
        {
            Matrix4x4 oldM = GUI.matrix;
            bool oldEn = GUI.enabled;
            try
            {
                GUI.matrix = m;
                GUI.enabled = oldEn && interactive;
                if (opaque)
                {
                    GUI.color = Color.white;
                    GUI.DrawTexture(PanelRect, tPanel);
                    // 主屏/设置页的底是壁纸，不是纯色 —— 这一层也要带上，
                    // 否则转场时主屏会突然变成一块纯色。
                    if (pg == 0 || pg == 9) DrawPhoneBackground(PanelRect, true);
                }
                DrawPage(pg, top);
            }
            finally
            {
                GUI.enabled = oldEn;
                GUI.matrix = oldM;
            }
        }

        // 当前这一页"看得见的底"是不是暗的：
        // 音乐页铺的是 bg-music（那边是深红），不能拿主屏壁纸的亮度来判断，
        // 否则深色音乐页上的 Home 条会画成黑色，等于没有。
        private bool ChromeOnDark()
        {
            if (page == 14) return darkMode;   // 微信壳跟随日夜主题，状态栏字色同步
            // 这几个页铺的是 tPanel（跟主题走，不是壁纸），字色只能按主题判断。
            // 以前统一走「壁纸暗不暗」，浅色主题 + 深色壁纸时状态栏会变成白字，
            // 画在浅面板上等于看不见。
            if (page == 15 || page == 16 || page == 17 || page == 18 || page == 20 || page == 21 || page == 22 || page == 26 || page == 27 || page == 28 || page == 29)
                return darkMode;
            if (darkMode) return true;
            if (page == 12) return nsPlayer || playerT > 0.01f || nsQueueOpen || (bgWallMusic != null && bgIsDarkMusic);
            return bgWallPhone != null && bgIsDark;
        }

        // Home 指示条：深色底白条、浅色底黑条（真机也是这样自适应的）
        private Texture2D HomeTex()
        {
            return ChromeOnDark() ? tHomeD : tHomeL;
        }

        // 单张 64×64 精确 SDF 同心挖孔贴图（外环 + 黑孔 + 光学内镜 + 中心光点一次算完，绝不可能出现多层叠画错位）
        private readonly Dictionary<string, Texture2D> punchHoleCache = new Dictionary<string, Texture2D>();
        private Texture2D GetPunchHoleTex(bool cyber, bool onDark)
        {
            string key = (cyber ? "c" : "n") + (onDark ? "1" : "0");
            Texture2D t;
            if (punchHoleCache.TryGetValue(key, out t) && t != null) return t;

            const int N = 64;
            t = new Texture2D(N, N, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[N * N];

            Color rimC = cyber
                ? new Color(0.000f, 0.941f, 1.000f, 0.92f)
                : (onDark ? new Color(1f, 1f, 1f, 0.22f) : new Color(0f, 0f, 0f, 0.18f));
            Color bodyC = C(0.031f, 0.035f, 0.047f);
            Color lensC = cyber ? C(0.28f, 0.04f, 0.10f) : C(0.08f, 0.12f, 0.22f);
            Color dotC = cyber ? new Color(1f, 0.22f, 0.36f, 0.98f) : new Color(0.32f, 0.54f, 0.96f, 0.78f);

            float aa = 2.2f / N;
            for (int y = 0; y < N; y++)
            {
                for (int x = 0; x < N; x++)
                {
                    float u = ((x + 0.5f) / N - 0.5f) * 2f;
                    float v = ((y + 0.5f) / N - 0.5f) * 2f;
                    float r = Mathf.Sqrt(u * u + v * v);

                    float outerA = Mathf.Clamp01(0.5f - (r - 0.94f) / aa);
                    if (outerA <= 0.001f) { px[y * N + x] = new Color32(0, 0, 0, 0); continue; }

                    // 外描边环 (0.80 ~ 0.94) → 黑色孔身 (< 0.80) → 内镜 (< 0.42) → 中心光点 (< 0.17)
                    float bodyT = Mathf.Clamp01(0.5f - (r - 0.80f) / aa);
                    Color c = Color.Lerp(rimC, bodyC, bodyT);
                    float a = Mathf.Lerp(rimC.a, 1f, bodyT) * outerA;

                    float lensT = Mathf.Clamp01(0.5f - (r - 0.42f) / aa);
                    c = Color.Lerp(c, lensC, lensT);

                    float du = cyber ? u : (u - 0.10f);
                    float dv = cyber ? v : (v - 0.08f);
                    float rd = Mathf.Sqrt(du * du + dv * dv);
                    float dotT = Mathf.Clamp01(0.5f - (rd - (cyber ? 0.18f : 0.15f)) / aa) * dotC.a;
                    c = Color.Lerp(c, dotC, dotT);

                    px[y * N + x] = new Color32(
                        (byte)Mathf.Clamp(Mathf.RoundToInt(c.r * 255f), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt(c.g * 255f), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt(c.b * 255f), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt(a * 255f), 0, 255));
                }
            }
            t.SetPixels32(px);
            t.Apply(false, false);
            punchHoleCache[key] = t;
            return t;
        }

        // 灵动岛 + 时间 + 状态栏：4 套可选风格（灵动岛 / 挖孔屏 / 悬浮胶囊 / 实时音乐灵动岛），每套均有 2077 赛博朋克专属皮肤
        private void DrawChrome(Matrix4x4 mBase)
        {
            GUI.matrix = mBase;
            int sbStyle = StatusBarStyle;
            bool cyber = (uiSkin == 5);
            bool onDark = ChromeOnDark();
            float curW = PanelRect.width > 10f ? PanelRect.width : PW;
            float curH = PanelRect.height > 10f ? PanelRect.height : H;
            bool tabMode = IsTabletView();
            float midY = PanelRect.y + (tabMode ? 17f : 21.5f);

            // --- 1) 磨砂悬浮胶囊底板（Option C：左右双悬浮胶囊）---
            if (sbStyle == 2 && !tabMode)
            {
                float pillH = 22f;
                float py = midY - pillH * 0.5f;
                Rect leftPill = new Rect(PanelRect.x + 16f, py, 58f, pillH);
                Rect rightPill = new Rect(PanelRect.x + curW - 92f, py, 76f, pillH);

                if (cyber)
                {
                    Color cBg = new Color(0.04f, 0.055f, 0.09f, 0.82f);
                    Color cCyan = new Color(0.000f, 0.941f, 1.000f, 0.72f);
                    Color cAcc = new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.75f);
                    ApStrokeBox(leftPill, pillH * 0.5f, cBg, cCyan);
                    ApStrokeBox(rightPill, pillH * 0.5f, cBg, cAcc);
                }
                else
                {
                    Color gBg = onDark ? new Color(1f, 1f, 1f, 0.14f) : new Color(1f, 1f, 1f, 0.78f);
                    Color gBd = onDark ? new Color(1f, 1f, 1f, 0.22f) : new Color(0f, 0f, 0f, 0.08f);
                    ApStrokeBox(leftPill, pillH * 0.5f, gBg, gBd);
                    ApStrokeBox(rightPill, pillH * 0.5f, gBg, gBd);
                }
            }

            // --- 2) 中央摄像头区域（按 4 套风格 + 2077 专属赛博镜头）---
            if (tabMode)
            {
                // 平板模式：顶部居中显示可拖动的极简指示条 + 镜头点
                float cx = PanelRect.x + curW * 0.5f;
                ApFill(new Rect(cx - 42f, midY - 2.5f, 84f, 5f), 2.5f,
                    onDark ? new Color(1f, 1f, 1f, 0.22f) : new Color(0f, 0f, 0f, 0.16f));
            }
            else if (sbStyle == 1 || sbStyle == 2)
            {
                // 单张 64×64 精确 SDF 同心贴图一次绘完，外环与内孔数学上 100% 绝对同心
                float cx = PanelRect.x + curW * 0.5f;
                float d = (sbStyle == 1) ? (cyber ? 18f : 16f) : 15f;
                Color prevC = GUI.color;
                GUI.color = Color.white;
                GUI.DrawTexture(new Rect(cx - d * 0.5f, midY - d * 0.5f, d, d), GetPunchHoleTex(cyber, onDark));
                GUI.color = prevC;
            }
            else
            {
                // Option A (0 精修灵动岛) / Option D (3 实时音乐灵动岛)
                Song liveSong = (sbStyle == 3 && muIdx >= 0 && muIdx < muSongs.Count) ? muSongs[muIdx] : null;
                bool liveMusic = (liveSong != null);
                float islandW = liveMusic ? 126f : (cyber ? 96f : 88f);
                float islandH = liveMusic ? 24f : 22f;
                float islandY = midY - islandH * 0.5f;
                Rect islandR = new Rect(PanelRect.x + (PW - islandW) * 0.5f, islandY, islandW, islandH);

                Color islandEdge = cyber
                    ? new Color(WxAcc.r, WxAcc.g, WxAcc.b, onDark ? 0.78f : 0.58f)
                    : (onDark ? new Color(1f, 1f, 1f, 0.13f) : new Color(0f, 0f, 0f, 0.08f));
                ApStrokeBox(islandR, islandH * 0.5f, cyber ? C(0.031f, 0.020f, 0.038f) : C(0.031f, 0.035f, 0.047f), islandEdge);

                if (liveMusic)
                {
                    // 左侧真实圆形专辑小封面
                    float covD = 16f;
                    Rect covR = new Rect(islandR.x + 4.5f, islandR.y + (islandH - covD) * 0.5f, covD, covD);
                    Texture2D covT = NsDiscCover(liveSong);
                    if (covT != null) GUI.DrawTexture(covR, covT, ScaleMode.StretchToFill, true);
                    else ApFill(covR, covD * 0.5f, WxAcc);

                    // 右侧 5 根跳动声波条（2077 为青→品红赛博渐变，常规为柔和主题色）
                    float tNow = Time.unscaledTime;
                    float wx = islandR.xMax - 25f;
                    for (int b = 0; b < 5; b++)
                    {
                        float amp = muPlaying
                            ? (0.28f + 0.72f * Mathf.Abs(Mathf.Sin(tNow * (5.2f + b * 1.15f) + b * 0.9f)))
                            : 0.22f;
                        float bh = Mathf.Lerp(3f, 12f, amp);
                        Color bc = cyber
                            ? Color.Lerp(C(0.000f, 0.941f, 1.000f), WxAcc, b / 4f)
                            : Color.Lerp(WxAcc, new Color(0.74f, 0.54f, 0.98f, 1f), b / 4f);
                        ApFill(new Rect(wx + b * 3.8f, islandR.y + (islandH - bh) * 0.5f, 2.2f, bh), 1.1f, bc);
                    }

                    // 点击音乐灵动岛直达全屏播放页
                    if (GUI.Button(islandR, GUIContent.none, GUIStyle.none))
                    {
                        page = 12;
                        nsPlayer = true;
                        nsQueueOpen = false;
                    }
                }
                else
                {
                    // 灵动岛右侧镜头玻璃微光点
                    Rect lensR = new Rect(islandR.x + islandW - 14f, islandR.y + (islandH - 7f) * 0.5f, 7f, 7f);
                    ApFill(lensR, 3.5f, cyber ? C(0.180f, 0.050f, 0.080f) : C(0.080f, 0.110f, 0.180f));
                    ApFill(new Rect(lensR.x + 2.2f, lensR.y + 2.2f, 2.6f, 2.6f), 1.3f,
                        cyber ? new Color(1f, 0.25f, 0.35f, 0.92f) : new Color(0.28f, 0.48f, 0.92f, 0.68f));
                    if (cyber)
                    {
                        ApFill(new Rect(islandR.x + 8f, islandR.y + (islandH - 4f) * 0.5f, 4f, 4f), 2f, WxAcc);
                        GUI.Label(new Rect(islandR.x + 15f, islandR.y, islandW - 30f, islandH), "NC-5G",
                            St(8, new Color(WxBadgeC.r, WxBadgeC.g, WxBadgeC.b, 0.88f), TextAnchor.MiddleCenter, false));
                    }
                }
            }

            // --- 3) 左侧时间：与灵动岛/挖孔/悬浮胶囊严格同轴居中 ---
            Color cOld = sClock.normal.textColor;
            TextAnchor alOld = sClock.alignment;
            sClock.alignment = (sbStyle == 2) ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft;
            sClock.normal.textColor = cyber
                ? (onDark || sbStyle == 2 ? C(0.000f, 0.941f, 1.000f) : C(0.008f, 0.518f, 0.780f))
                : (onDark ? Color.white : new Color(0.07f, 0.08f, 0.09f, 1f));
            Rect clockR = (sbStyle == 2)
                ? new Rect(PanelRect.x + 16f, midY - 11f, 58f, 22f)
                : new Rect(PanelRect.x + 24f, midY - 11f, 70f, 22f);
            GUI.Label(clockR, DateTime.Now.ToString("HH:mm"), sClock);
            sClock.normal.textColor = cOld;
            sClock.alignment = alOld;

            // --- 4) 右侧状态图标（信号 + Wi-Fi + 带电量数字的现代圆角电池）---
            float iconRightX = PanelRect.x + curW - 22f;
            DrawStatusIcons(iconRightX, midY - 6f);

            // 慢放开着的时候在 Home 条上方留一行提示：
            // F8 是循环档位（1 → 0.22 → 0.05 → 1），调完忘了按回来会让所有动画慢 4~20 倍，
            // 而且重启前一直生效 —— 有个可见标记才不会被当成"动画出 bug 了"。
            if (motionScale < 0.99f)
            {
                if (sSlowHint == null)
                {
                    sSlowHint = St(10, new Color(0.55f, 0.55f, 0.58f, 1f), TextAnchor.MiddleCenter, false);
                }
                GUI.Label(new Rect(PanelRect.x, PanelRect.y + curH - 28f, curW, 14f),
                    "慢放 " + motionScale.ToString("F2") + "× · 按 F8 恢复", sSlowHint);
            }
        }

        private GUIStyle sSlowHint;

        private void DrawPage(int pg, float top)
        {
            if (pg == 0) DrawHome(top);
            else if (pg == 2) DrawChat(top);
            else if (pg == 3) DrawAvatarPage(top);
            else if (pg == 4) DrawCropPage(top);
            else if (pg == 5) DrawPersonaPage(top);
            else if (pg == 25) DrawExamplePage(top);
            else if (pg == 6) DrawRoomPage(top);
            else if (pg == 7) DrawMoments(top);
            else if (pg == 23) DrawMomentCompose(top);
            else if (pg == 24) DrawRoomList(top);
            else if (pg == 8) UiMe(top);
            else if (pg == 9) UiSettings(top);
            else if (pg == 10) UiNotes(top);
            else if (pg == 11) UiAlbum(top);
            else if (pg == 12) DrawMusicV2(top);
            else if (pg == 13) DrawList(top);
            else if (pg == 14) DrawWeChat(top);
            else if (pg == 15) DrawApiPage(top);
            else if (pg == 16) DrawMemoryPage(top);
            else if (pg == 17) DrawDiagPage(top);
            else if (pg == 18) DrawSubApiPage(top);
            else if (pg == 19) DrawRoomNew(top);
            else if (pg == 20) DrawRoomInfo(top);
            else if (pg == 21) DrawRoomMemo(top);
            else if (pg == 22) DrawVecPage(top);
            else if (pg == 26) DrawMomentsSettings(top);
            else if (pg == 27) DrawNearbyPage(top);
            else if (pg == 28) DrawWorldbookPage(top);
            else if (pg == 29) DrawWalletPage(top);
            else if (pg == 30) DrawUndercoverPage(top);
            else if (pg == 31) DrawGameSettingsPage(top);
            else if (pg == 32) DrawTurtleSoupPage(top);
            else if (pg == 33) DrawWerewolfPage(top);
            else if (pg == 34) DrawJubenshaPage(top);
            else if (pg == 35) DrawBilibiliPage(top);
            else if (pg == 36) DrawStudioPage(top);
            else if (pg == 37) DrawVoiceSettingsPage(top);
            else DrawDetail(top);
        }

        // 拖手机：只认「灵动岛」那一小块。
        // 以前写死 page==13（只有人物列表页能拖），主屏/音乐页一律拖不动 —— 这就是
        // "本来能拖、现在不行"的原因。现在任何页面都能拖，但把手固定在灵动岛，
        // 免得和页面里的点击、拖动滚动力抢手势。
        private void HandleDrag()
        {
            Event e = Event.current;
            if (e == null) return;
            if (!open || !PanelOpen) { dragging = false; return; }

            // ScreenRect 是面板在屏幕上的实际矩形（含弹出动画缩放），用它换算，
            // 别拿 posX/posY 硬算：动画没走完时两者不一样。
            bool tabMode = IsTabletView();
            float curW = PanelRect.width > 10f ? PanelRect.width : PW;
            float s = (curW > 0f) ? (ScreenRect.width / curW) : sc;
            float nw = (tabMode ? 240f : 108f) * s, nh = 26f * s;
            float nx = ScreenRect.x + (ScreenRect.width - nw) * 0.5f;
            float ny = ScreenRect.y + (tabMode ? 4f : 9f) * s;
            // 26px 太窄，上下各放宽 8、左右各 14（换算后），好抓又不至于误触状态栏时间
            Rect grip = new Rect(nx - 14f * s, ny - 8f * s, nw + 28f * s, nh + 16f * s);

            if (e.type == EventType.MouseDown && e.button == 0 && grip.Contains(e.mousePosition))
            {
                dragging = true;
                dragOffset = e.mousePosition - new Vector2(tabMode ? jbTabPosX : posX, tabMode ? jbTabPosY : posY);
                e.Use();                 // 拖手机时别让下面的按钮/游戏一起收这次按下
            }
            else if (e.type == EventType.MouseUp) dragging = false;
            else if (dragging && e.type == EventType.MouseDrag)
            {
                if (tabMode)
                {
                    jbTabPosX = Mathf.Clamp(e.mousePosition.x - dragOffset.x, -ScreenRect.width + 160f, Screen.width - 160f);
                    jbTabPosY = Mathf.Clamp(e.mousePosition.y - dragOffset.y, 0f, Screen.height - 90f);
                }
                else
                {
                    posX = Mathf.Clamp(e.mousePosition.x - dragOffset.x, -PW * sc + 120f, Screen.width - 120f);
                    posY = Mathf.Clamp(e.mousePosition.y - dragOffset.y, 0f, Screen.height - 90f);
                }
                e.Use();
            }
        }

        // 底部的 Home 指示条往上推 = 回到桌面（iOS 的手势）。
        // 只认从最底部那条窄带起手、并且明显是往上推的动作，避免和页面内的拖动滚动抢手势。
        private bool hsArmed = false;
        private Vector2 hsDown;
        private float hsSpan = 300f;   // 拖多少像素算"关到底"（按起手坐标系换算）

        // 从屏幕最底部那条窄带往上拖：App 窗口跟着手缩小、上移，松手过阈值就关掉。
        // 拖多少就缩多少（1:1 跟手），松手用弹簧式缓动补完或退回。
        private void HandleHomeSwipe()
        {
            if (!open) { hsHolding = false; hsArmed = false; return; }
            // 队列层是独立的一页，别让底部手势把列表里的点击抢走
            if (nsQueueOpen) { hsHolding = false; hsArmed = false; return; }
            Event e = Event.current;
            if (e == null) return;

            // 起手带收到 18px：30px 时会盖住音乐页 tab 栏下半截和控制行，
            // 点右下角队列图标会被同一次按下误判成"上滑关闭"。
            float band = 18f * sc;
            // ⚠️ 这里已经设过 GUI.matrix = mBase，所以 Event.mousePosition 是**面板坐标**（0..PW / 0..H），
            // 不是屏幕坐标。之前拿 ScreenRect 去比，判断永远不成立 —— 上滑一直点不着就是这个原因。
            Rect barPanel = new Rect(PW * 0.10f, H - band, PW * 0.80f, band);
            Rect barScreen = new Rect(ScreenRect.x + ScreenRect.width * 0.10f,
                ScreenRect.y + ScreenRect.height - band, ScreenRect.width * 0.8f, band);

            if (e.type == EventType.MouseDown && e.button == 0
                && (barPanel.Contains(e.mousePosition) || barScreen.Contains(e.mousePosition))
                && (page != 0 || nsPlayer))
            {
                hsArmed = true; hsHolding = true;
                hsDown = e.mousePosition;
                // 两种坐标系都认：按"起手点落在哪套矩形里"决定后面用哪个高度换算
                hsSpan = barPanel.Contains(e.mousePosition) ? H * 0.42f : ScreenRect.height * 0.42f;
                closeT = 0f; hsTo = 0f; hsVel = 0f;
                hsPrevT = Time.unscaledTime; hsPrevClose = 0f;
            }
            else if (e.type == EventType.MouseDrag && hsArmed && hsHolding)
            {
                float up = hsDown.y - e.mousePosition.y;
                float side = Mathf.Abs(e.mousePosition.x - hsDown.x);
                if (side > 120f * sc) up = Mathf.Min(up, 0f);   // 横向甩动不算关闭
                closeT = Mathf.Clamp01(up / Mathf.Max(1f, hsSpan));

                // 记手指速度（closeT / 秒）。松手时这个值要交接给弹簧，
                // 否则拖拽和动画之间会有一道"缝"—— 这是"跟手/不跟手"最关键的一处。
                float nt = Time.unscaledTime;
                float dtv = nt - hsPrevT;
                if (dtv > 0.004f)
                {
                    float v = (closeT - hsPrevClose) / dtv;
                    hsVel = Mathf.Lerp(hsVel, v, 0.55f);   // 轻平滑，去掉单帧抖动
                    hsPrevT = nt; hsPrevClose = closeT;
                }

                if (closeT > 0.02f) GUIUtility.hotControl = 0;
                e.Use();
            }
            else if (e.type == EventType.MouseUp)
            {
                if (hsHolding)
                {
                    hsHolding = false;

                    // 关闭还是回弹：速度够大就按**速度方向**判，否则用动量投射后的落点判。
                    // 只看「拖了多远」会让人手快但拖得短时关不掉，手感很钝。
                    float target;
                    if (Mathf.Abs(hsVel) > 1.1f) target = (hsVel > 0f) ? 1f : 0f;
                    else
                    {
                        float projected = closeT + hsVel * 0.45f;   // Apple 的动量投射，单位归一化
                        target = (projected > 0.55f) ? 1f : 0f;
                    }
                    hsTo = target;
                    sClose.velocity = Mathf.Clamp(hsVel, -8f, 8f);   // 速度交接
                    if (hsTo >= 1f) Logger.LogInfo("[SWIPE] close app from page " + page
                        + " v=" + hsVel.ToString("F2"));
                }
                hsArmed = false;
            }
        }

        // 真正把 App 关掉（动画结束后调用）
        private void GoHomeBySwipe()
        {
            try { GUI.FocusControl(""); } catch { }
            // 上滑 = Home，一次就回桌面。以前写成「播放页在就先只关播放页」，
            // 于是要滑两次；而且第一次会让下层列表和播放页同帧重画，明显卡。
            if (nsPlayer) nsPlayer = false;
            if (nsQueueOpen) nsQueueOpen = false;
            if (qrOpen) QrClose();
            if (page != 0)
            {
                skipPgOnce = true;    // 已经有缩小的动画了，不要再叠一次 push
                page = 0;
            }
        }

        // ---------- 通讯录 ----------
        private void DrawList(float top)
        {
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            float inner = pw - 10f;
            const float pad = 18f;

            Rect back = new Rect(px - 6f, top - 4f, 26f, 30f);
            WxBackBtn(new Rect(back.x + 1f, back.y + 2f, 26f, 26f));
            if (GUI.Button(back, GUIContent.none, GUIStyle.none)) page = 14;

            GUI.Label(new Rect(px + 16f, top, pw - 110f, 30f), "通讯录", sTitle);
            GUI.Label(new Rect(px + 16f, top + 29f, pw - 110f, 16f), members.Count + " 位家庭成员", sSub);

            DrawThemeToggle(new Rect(px + pw - 56f, top + 3f, 56f, 26f));
            DrawScaleToggle(new Rect(px + pw - 56f - 6f - 34f, top + 3f, 34f, 26f));

            float listTop = top + 64f;
            float listH = H - (listTop - PanelRect.y) - 40f;
            float contentH = members.Count > 0 ? members.Count * (ROW_H + ROW_GAP) - ROW_GAP : 0f;

            if (contentH + pad * 2f <= listH)
            {
                for (int i = 0; i < members.Count; i++)
                    DrawRow(new Rect(px, listTop + pad + i * (ROW_H + ROW_GAP), inner, ROW_H), members[i]);
            }
            else
            {
                Rect view = new Rect(px, listTop, pw, listH);
                Rect canvas = new Rect(0f, 0f, inner, contentH + pad * 2f);
                listScroll = DragScroll("list", view, listScroll, canvas.height);
                listScroll = GUI.BeginScrollView(view, listScroll, canvas, false, false, GUIStyle.none, GUIStyle.none);
                for (int i = 0; i < members.Count; i++)
                    DrawRow(new Rect(0f, pad + i * (ROW_H + ROW_GAP), inner - 6f, ROW_H), members[i]);
                GUI.EndScrollView();
            }

            if (members.Count == 0)
                GUI.Label(new Rect(px, listTop + 8f, pw, 20f), "还没读到角色，进存档后等一秒", sBody);

            if (!string.IsNullOrEmpty(lastError))
                GUI.Label(new Rect(px, PanelRect.y + H - 42f, pw, 16f), lastError, sNumLbl);
        }

        // 字号/整体大小：小 0.85 → 中 1.0 → 大 1.2 循环
        private void DrawScaleToggle(Rect r)
        {
            Color old = GUI.color;
            GUI.color = new Color(th.Accent.r, th.Accent.g, th.Accent.b, darkMode ? 0.14f : 0.12f);
            GUI.DrawTexture(r, tPill);
            GUI.color = old;
            GUI.Label(r, "Aa", sPill);
            if (GUI.Button(r, GUIContent.none, GUIStyle.none))
            {
                if (sc < 0.95f) SetScale(1f);
                else if (sc < 1.1f) SetScale(1.2f);
                else SetScale(0.85f);
            }
        }

        private void DrawThemeToggle(Rect r)
        {
            Color old = GUI.color;
            GUI.color = new Color(th.Accent.r, th.Accent.g, th.Accent.b, darkMode ? 0.14f : 0.12f);
            GUI.DrawTexture(r, tPill);
            GUI.color = old;
            GUI.Label(r, darkMode ? "夜间" : "日间", sPill);
            if (GUI.Button(r, GUIContent.none, GUIStyle.none))
            {
                darkMode = !darkMode;
                ApplyTheme();
                try { if (darkCfg != null) { darkCfg.Value = darkMode; Config.Save(); } } catch { }
            }
        }

        // 单行：贴图 + 头像 + 姓名 + 年龄 + 箭头；点击用 GUI.Button，避免滚动视图里的坐标错位
        private void DrawRow(Rect r, AssetCharacter c)
        {
            bool sel = (c == selected);
            GUI.DrawTexture(r, sel ? tCardSel : tCard);

            DrawAvatar(new Rect(r.x + 12f, r.y + (ROW_H - 48f) / 2f, 48f, 48f), c);

            GUI.Label(new Rect(r.x + 74f, r.y + 12f, r.width - 116f, 22f), NameOf(c), sName);

            string sub = "";
            try
            {
                AssetCharacterData d = c.Data;
                if (d != null) sub = Mathf.RoundToInt(d.Age) + " 岁";
            }
            catch { }
            GUI.Label(new Rect(r.x + 74f, r.y + 38f, r.width - 116f, 18f), sub, sSub);

            GUI.Label(new Rect(r.x + r.width - 30f, r.y + (ROW_H - 22f) / 2f, 22f, 22f), "›", sChevron);

            if (GUI.Button(r, GUIContent.none, GUIStyle.none))
            {
                selected = c;
                page = 1;
                listScroll = Vector2.zero;
            }
        }

        private void DrawAvatar(Rect r, AssetCharacter c)
        {
            Texture2D custom = GetAvatarTexture(c);
            if (custom != null)
            {
                GUI.DrawTexture(r, custom, ScaleMode.ScaleToFit);
                return;
            }

            Color tint = ColorFromName(c);
            Color old = GUI.color;
            GUI.color = new Color(tint.r, tint.g, tint.b, old.a);
            GUI.DrawTexture(r, tAvatar);
            GUI.color = old;

            string n = NameOf(c);
            string ch = (n.Length > 0) ? n.Substring(0, 1) : "?";
            GUI.Label(r, ch, sAvatarTxt);
        }

        private Color ColorFromName(AssetCharacter c)
        {
            string n = NameOf(c);
            int h = 0;
            for (int i = 0; i < n.Length; i++) h = h * 31 + n[i];
            float hue = Mathf.Abs(h % 360) / 360f;
            return Color.HSVToRGB(hue, darkMode ? 0.32f : 0.36f, darkMode ? 0.90f : 0.94f);
        }

        // ---------- 详情 ----------
        private void DrawDetail(float top)
        {
            BuildAppUi();
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;

            Rect back = new Rect(px - 6f, top - 6f, 100f, 30f);
            WxBackBtn(new Rect(back.x + 1f, back.y + 2f, 26f, 26f));
            if (GUI.Button(back, GUIContent.none, GUIStyle.none))
                page = 14;

            if (selected == null)
            {
                GUI.Label(new Rect(px, top + 50f, pw, 20f), "没有选中角色", sBody);
                return;
            }

            string act = CurrentActivity(selected);
            if (string.IsNullOrEmpty(act)) act = "待机中";

            // 右上角精巧状态胶囊
            string shortAct = act.Length > 8 ? act.Substring(0, 8) + "…" : act;
            float badgeW = Mathf.Clamp(shortAct.Length * 11f + 26f, 68f, 128f);
            Rect badgeR = new Rect(px + pw - badgeW, top - 2f, badgeW, 24f);
            ApStrokeBox(badgeR, 12f, WxFloat, WxLine);
            Color dotCol = IsCharDead(selected) ? new Color(0.62f, 0.63f, 0.65f, 1f) : new Color(0.18f, 0.78f, 0.52f, 1f);
            ApFill(new Rect(badgeR.x + 9f, badgeR.y + 9f, 6f, 6f), 3f, dotCol);
            GUI.Label(new Rect(badgeR.x + 18f, badgeR.y, badgeR.width - 22f, badgeR.height), shortAct, apSub);

            // 头部柔和光晕背景卡（与头像、姓名组成人物档案 Hero）
            float y = top + 32f;
            float heroH = 148f;
            // 用实色混出 Hero 底色，传给 WxAvatarCircle 遮罩，避免四角底色与半透明叠层不一致露出方框
            Color heroBg = Color.Lerp(WxFloat, WxAcc, darkMode ? 0.14f : 0.08f);
            heroBg.a = 1f;
            ApStrokeBox(new Rect(px, y, pw, heroH), 18f, heroBg, WxLine);

            float avSize = 72f;
            Rect avR = new Rect(PanelRect.x + (PW - avSize) * 0.5f, y + 16f, avSize, avSize);
            if (uiSkin >= 1)
            {
                WxAvatarCircle(avR, selected, heroBg);
            }
            else
            {
                DrawAvatar(avR, selected);
            }

            string curKey = FileKeyOf(selected);
            if (detailRemarkEditing && detailRemarkKey != curKey) detailRemarkEditing = false;

            if (detailRemarkEditing)
            {
                // 回车直接确认保存
                if (Event.current.type == EventType.KeyDown
                    && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter)
                    && GUI.GetNameOfFocusedControl() == "dt_rmk")
                {
                    SetRemark(selected, detailRemarkBuf);
                    detailRemarkEditing = false;
                    Event.current.Use();
                }
                else
                {
                    // 无边框、与原名字完全同字号同位置同居中的原地直编输入框，仅在底部留一条极细淡线提示光标所在
                    GUIStyle rmSt = new GUIStyle(sBigCenter);
                    rmSt.normal.background = null;
                    rmSt.focused.background = null;
                    rmSt.hover.background = null;
                    rmSt.active.background = null;
                    rmSt.normal.textColor = WxInk;
                    rmSt.focused.textColor = WxInk;
                    Rect rmIn = new Rect(px + 34f, y + 94f, pw - 68f, 26f);
                    GUI.SetNextControlName("dt_rmk");
                    detailRemarkBuf = GUI.TextField(rmIn, detailRemarkBuf ?? "", 16, rmSt);
                    if (detailRemarkNeedFocus)
                    {
                        GUI.FocusControl("dt_rmk");
                        detailRemarkNeedFocus = false;
                    }
                    float ulW = Mathf.Min(120f, pw - 96f);
                    ApFill(new Rect(px + (pw - ulW) * 0.5f, y + 120f, ulW, 1.5f), 1f,
                        new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.45f));

                    // 右侧原铅笔位变为极简蓝底白勾确认钮
                    Rect rmOk = new Rect(px + pw - 34f, y + 95f, 24f, 24f);
                    ApFill(rmOk, 12f, WxAcc);
                    IcDraw(new Rect(rmOk.x + 6f, rmOk.y + 6f, 12f, 12f), "check", WxOnAcc);
                    if (GUI.Button(rmOk, GUIContent.none, GUIStyle.none))
                    {
                        SetRemark(selected, detailRemarkBuf);
                        detailRemarkEditing = false;
                    }
                }
            }
            else
            {
                string dispNm = DisplayNameOf(selected);
                GUI.Label(new Rect(px + 34f, y + 94f, pw - 68f, 26f), dispNm, sBigCenter);
                // 名字右侧微铅笔图标：点击直接原地无边框改备注
                Rect penR = new Rect(px + pw - 34f, y + 95f, 24f, 24f);
                ApFill(penR, 12f, darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.05f));
                IcDraw(new Rect(penR.x + 6f, penR.y + 6f, 12f, 12f), "pencil", WxSub);
                if (GUI.Button(penR, GUIContent.none, GUIStyle.none))
                {
                    detailRemarkEditing = true;
                    detailRemarkNeedFocus = true;
                    detailRemarkKey = curKey;
                    detailRemarkBuf = DisplayNameOf(selected);
                }
            }

            AssetCharacterData d = null;
            try { d = selected.Data; } catch { }
            string curRm = RemarkOf(selected);
            string meta = "";
            if (!string.IsNullOrEmpty(curRm)) meta = "原名 " + NameOf(selected);
            if (d != null) meta = (meta.Length > 0 ? (meta + " · ") : "") + Mathf.RoundToInt(d.Age) + " 岁";
            GUI.Label(new Rect(px, y + 122f, pw, 16f), meta, sSubCenter);
            y += heroH + 12f;

            int per = 0, rel = 0, emo = 0, mem = 0;
            try { if (d != null && d.Personality != null && d.Personality.PersonalityTraits != null) per = d.Personality.PersonalityTraits.Count; } catch { }
            try { if (d != null && d.Relationships != null) rel = d.Relationships.Count; } catch { }
            // 只数还挂着的：存档里存着所有历史上过的状态，直接取 Count 会把早就消失的也带上
            try
            {
                if (d != null && d.StatusEffectSaveData != null)
                    for (int i = 0; i < d.StatusEffectSaveData.Count; i++)
                        if (d.StatusEffectSaveData[i].Active) emo++;
            }
            catch { }
            try { if (d != null && d.MemoryLogSaveData != null) mem = d.MemoryLogSaveData.Count; } catch { }

            // 紧凑 Bento 2×2 数据卡（带淡彩微图标胶囊）
            float cw = (pw - 10f) * 0.5f;
            float chh = 58f;
            StatCard(new Rect(px, y, cw, chh), per.ToString(), "人格特质", "palette", new Color(0.545f, 0.361f, 0.965f, 1f));
            StatCard(new Rect(px + cw + 10f, y, cw, chh), rel.ToString(), "人际关系", "heart", new Color(0.925f, 0.282f, 0.600f, 1f));
            y += chh + 8f;
            StatCard(new Rect(px, y, cw, chh), emo.ToString(), "当前情绪", "sun", new Color(0.063f, 0.725f, 0.506f, 1f));
            StatCard(new Rect(px + cw + 10f, y, cw, chh), mem.ToString(), "记忆条目", "book-user", new Color(0.231f, 0.510f, 0.965f, 1f));
            y += chh + 10f;

            // 「此刻动态」卡片
            Rect actCard = new Rect(px, y, pw, 56f);
            ApCard(actCard);
            GUI.Label(new Rect(actCard.x + 14f, actCard.y + 8f, actCard.width - 28f, 15f), "此刻动态", apGroup);
            GUI.Label(new Rect(actCard.x + 14f, actCard.y + 25f, actCard.width - 28f, 24f), act, sBody);
            y += 56f + 8f;

            // 「读取官方特质 / 读取手写人设」双滑动开关卡
            Rect trCard = new Rect(px, y, pw, 82f);
            ApCard(trCard);
            bool useTr = UseOfficialTraits(selected);
            GUI.Label(new Rect(trCard.x + 14f, trCard.y + 7f, trCard.width - 80f, 16f), "读取官方特质", apBody);
            GUI.Label(new Rect(trCard.x + 14f, trCard.y + 22f, trCard.width - 80f, 14f),
                useTr ? "同步游戏性格及描述" : "跳过游戏自带特质", apSub);
            ApSwitch(new Rect(trCard.x + trCard.width - 60f, trCard.y + 8f, 46f, 25f), useTr,
                delegate(bool v) { SetUseOfficialTraits(selected, v); }, "dt_tr_" + FileKeyOf(selected));

            GUI.color = WxLine;
            GUI.DrawTexture(new Rect(trCard.x + 14f, trCard.y + 41f, trCard.width - 28f, 1f), Texture2D.whiteTexture);
            GUI.color = Color.white;

            bool useHpOwn = UseHandwrittenPersonaOwn(selected);
            bool useHpEff = UseHandwrittenPersona(selected);
            GUI.Label(new Rect(trCard.x + 14f, trCard.y + 47f, trCard.width - 80f, 16f), "读取手写人设", apBody);
            GUI.Label(new Rect(trCard.x + 14f, trCard.y + 62f, trCard.width - 80f, 14f),
                wbAuOnlyMode ? "AU 模式已全局暂停手写人设" : (useHpEff ? "使用本页手写人设与示例" : "仅读世界书设定，保留原存档"), apSub);
            ApSwitch(new Rect(trCard.x + trCard.width - 60f, trCard.y + 49f, 46f, 25f), useHpOwn,
                delegate(bool v) { SetUseHandwrittenPersona(selected, v); }, "dt_hp_" + FileKeyOf(selected));
            y += 82f + 10f;

            // 主行动钮 + 次行动双按钮
            ApButton(new Rect(px, y, pw, 44f), "发消息", delegate { chatFrom = 1; OpenChat(selected); }, true);
            y += 52f;

            float tw3 = (pw - 16f) / 3f;
            ApButton(new Rect(px, y, tw3, 38f), "换头像", delegate { OpenAvatarPage(selected); }, false);
            ApButton(new Rect(px + tw3 + 8f, y, tw3, 38f), "编辑人设", delegate { OpenPersonaPage(selected); }, false);
            ApButton(new Rect(px + (tw3 + 8f) * 2f, y, tw3, 38f), "语音音色", delegate { OpenVoiceSettingsPage(1, selected); }, false);
        }

        private void StatCard(Rect r, string num, string label, string iconName, Color tint)
        {
            ApCard(r);
            Color icCol = (uiSkin == 4) ? WxInk : tint;
            Color pillBg = (uiSkin == 4)
                ? new Color(WxInk.r, WxInk.g, WxInk.b, darkMode ? 0.12f : 0.07f)
                : new Color(tint.r, tint.g, tint.b, darkMode ? 0.20f : 0.12f);
            Rect icBox = new Rect(r.x + 11f, r.y + (r.height - 32f) * 0.5f, 32f, 32f);
            ApFill(icBox, 10f, pillBg);
            IcDraw(new Rect(icBox.x + 8f, icBox.y + 8f, 16f, 16f), iconName, icCol);
            GUI.Label(new Rect(r.x + 51f, r.y + 9f, r.width - 58f, 22f), num, sNum);
            GUI.Label(new Rect(r.x + 51f, r.y + 34f, r.width - 58f, 16f), label, sNumLbl);
        }

        // ================= 热重载清理 =================
        // ScriptEngine 重载前会调用这里：撤掉 Harmony 补丁、销毁贴图，避免重复打补丁和显存泄漏
        private void OnDestroy()
        {
            try
            {
                Harmony h = new Harmony("paralives.aichat");
                h.UnpatchSelf();
            }
            catch { }

            try
            {
                Texture2D[] all = new Texture2D[] { tPanelD, tPanelL, tShadowD, tShadowL, tBezelD, tBezelL, tScanline, tHoloSweep, tCardD, tCardL,
                    tCardSelD, tCardSelL, tNotchD, tNotchL, tHomeD, tHomeL, tAvatar, tPill, tCardWhite,
                    tSignal, tBatt, tLens, tArm, tArmKnob, tCircleO, tCircleW, tTriL, tTriR, tTriDark, tPauseDark, tMuHead, tMuBg, tDock };
                for (int i = 0; i < all.Length; i++)
                    if (all[i] != null) Destroy(all[i]);
            }
            catch { }

            try { DisposeChatCache(); } catch { }
            try { DisposeAvatars(); } catch { }
            try { DisposeAlbum(); } catch { }
            try { if (uiShieldGo != null) Destroy(uiShieldGo); uiShieldGo = null; } catch { }
            Instance = null;
            PanelOpen = false;
            ready = false;
        }

        // ================= UGUI 物理防穿透挡板（彻底解决点手机误触底下游戏按钮/暂停） =================
        // IMGUI（OnGUI）只负责绘制，Unity 的 UGUI EventSystem/GraphicRaycaster 根本不知道 IMGUI 存在，
        // 所以之前只 patch InputManager.IsPointerOverUI 只能拦住 3D 世界，拦不住游戏底下的 2D HUD 按钮（如暂停键）。
        // 这里建一块 sortingOrder=32767 的全透明 UGUI Image 严格贴合手机 ScreenRect，从物理层吃掉所有 UGUI 射线点击/悬停/滚轮。
        private GameObject uiShieldGo = null;
        private RectTransform uiShieldRt = null;
        private RectTransform biliShieldRt = null;

        private void EnsureUiShield()
        {
            if (uiShieldGo != null && uiShieldRt != null && biliShieldRt != null) return;
            try
            {
                GameObject canvasGo = new GameObject("ParaAIChat_UiShield");
                DontDestroyOnLoad(canvasGo);
                Canvas cv = canvasGo.AddComponent<Canvas>();
                cv.renderMode = RenderMode.ScreenSpaceOverlay;
                cv.sortingOrder = 32767;
                cv.overrideSorting = true;
                canvasGo.AddComponent<UnityEngine.UI.GraphicRaycaster>();

                GameObject panelGo = new GameObject("ShieldRect");
                panelGo.transform.SetParent(canvasGo.transform, false);
                UnityEngine.UI.Image img = panelGo.AddComponent<UnityEngine.UI.Image>();
                img.color = new Color(0f, 0f, 0f, 0f);   // 全透明，但 raycastTarget=true 物理拦射线
                img.raycastTarget = true;

                RectTransform rt = panelGo.GetComponent<RectTransform>();
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.zero;
                rt.pivot = Vector2.zero;

                GameObject pipGo = new GameObject("BiliPipShieldRect");
                pipGo.transform.SetParent(canvasGo.transform, false);
                UnityEngine.UI.Image pipImg = pipGo.AddComponent<UnityEngine.UI.Image>();
                pipImg.color = new Color(0f, 0f, 0f, 0f);
                pipImg.raycastTarget = true;

                RectTransform prt = pipGo.GetComponent<RectTransform>();
                prt.anchorMin = Vector2.zero;
                prt.anchorMax = Vector2.zero;
                prt.pivot = Vector2.zero;

                uiShieldGo = canvasGo;
                uiShieldRt = rt;
                biliShieldRt = prt;
            }
            catch (Exception e) { Logger.LogWarning("[SHIELD] init fail: " + e.Message); }
        }

        private void UpdateUiShield()
        {
            bool hasPhone = PanelOpen && ScreenRect.width >= 10f && ScreenRect.height >= 10f;
            bool hasPip = BiliPipOpen && BiliPipScreenRect.width >= 10f && BiliPipScreenRect.height >= 10f;
            if (!hasPhone && !hasPip)
            {
                if (uiShieldGo != null && uiShieldGo.activeSelf) uiShieldGo.SetActive(false);
                return;
            }
            EnsureUiShield();
            if (uiShieldGo == null || uiShieldRt == null) return;
            if (!uiShieldGo.activeSelf) uiShieldGo.SetActive(true);

            // IMGUI 坐标原点在左上角，UGUI 坐标原点在左下角：精确换算并外扩 6px 覆盖圆角边框
            const float pad = 6f;
            if (uiShieldRt.gameObject.activeSelf != hasPhone) uiShieldRt.gameObject.SetActive(hasPhone);
            if (hasPhone)
            {
                float x = ScreenRect.x - pad;
                float y = Screen.height - (ScreenRect.y + ScreenRect.height) - pad;
                uiShieldRt.anchoredPosition = new Vector2(x, y);
                uiShieldRt.sizeDelta = new Vector2(ScreenRect.width + pad * 2f, ScreenRect.height + pad * 2f);
            }
            if (biliShieldRt != null)
            {
                if (biliShieldRt.gameObject.activeSelf != hasPip) biliShieldRt.gameObject.SetActive(hasPip);
                if (hasPip)
                {
                    float bx = BiliPipScreenRect.x - 4f;
                    float by = Screen.height - (BiliPipScreenRect.y + BiliPipScreenRect.height) - 4f;
                    biliShieldRt.anchoredPosition = new Vector2(bx, by);
                    biliShieldRt.sizeDelta = new Vector2(BiliPipScreenRect.width + 8f, BiliPipScreenRect.height + 8f);
                }
            }
        }
    }

    // 判断「这次鼠标事件该归手机还是归游戏」。
    // 血泪教训 1：以前给左下角 340x220 划了「永远放行」的保留区（怕挡住建造模式入口），
    //   结果手机拖到左边时，底部 tab 栏正好落进这个区 —— 点导航就穿透到游戏里。
    //   建造模式后来查明是存档没地、与 mod 无关，这个保留区直接删掉。
    // 血泪教训 2：Paralives 用的是 Unity 新 Input System，游戏本体基本不调用旧的
    //   UnityEngine.Input.GetMouseButton*，所以那几颗补丁拦不住游戏本体。
    //   真正管用的是游戏自己的 InputManager.IsPointerOverUI；鼠标位置改由 IMGUI 事件缓存，
    //   不再依赖可能在「仅新输入系统」项目里失效的 Input.mousePosition。
    internal static class GameUiGuard
    {
        // 本次按下是不是落在手机上。整段拖拽保持 Down/Hold/Up 一致，
        // 否则游戏只收到按下、收不到松手，就会以为鼠标一直按着 —— 视角转正俯视再锁死。
        internal static bool uiDrag = false;

        private static Vector2 lastGuiPos = new Vector2(-9999f, -9999f);
        private static bool hasGuiPos = false;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT p);

        // OnGUI 每帧都会收到事件（Layout/MouseMove/Repaint 都有 mousePosition），
        // 但它比游戏 Update 慢一帧：游戏查 IsPointerOverUI 时用的可能是上一次的坐标，
        // 鼠标快速移动 / 从手机边缘滑出去时就会漏判成「在手机外」，相机被拖走。
        // Win32 物理光标是实时的，拿它兜一层。
        private static Vector2 Physical()
        {
            try
            {
                POINT p;
                if (GetCursorPos(out p)) return new Vector2(p.X, p.Y);
            }
            catch { }
            return new Vector2(-9999f, -9999f);
        }

        internal static void NoteGui(Vector2 p)
        {
            lastGuiPos = p;
            hasGuiPos = true;
        }

        internal static Vector2 Pointer()
        {
            if (hasGuiPos) return lastGuiPos;
            try
            {
                Vector3 m = Input.mousePosition;   // 仅新输入系统项目里可能抛异常，兜住
                return new Vector2(m.x, Screen.height - m.y);
            }
            catch { return new Vector2(-9999f, -9999f); }
        }

        // 外扩 24px：手机有圆角、外发光和底部 Home 条，拖动时手很容易滑出边界一点点。
        // IMGUI 坐标和物理坐标任一命中就拦；都落在外面才把点击还给游戏。
        // 两套坐标差太大（窗口化 / 缩放）时物理坐标不可信，避免误把游戏区域也拦住。
        internal static bool PointerOnPhone()
        {
            Vector2 g = Pointer();
            Vector2 p = Physical();
            float dx = p.x - g.x, dy = p.y - g.y;
            bool physOk = (dx * dx + dy * dy < 80f * 80f);

            if (AiChatPlugin.PanelOpen)
            {
                Rect r = AiChatPlugin.ScreenRect;
                const float P = 24f;
                Rect pad = new Rect(r.x - P, r.y - P, r.width + P * 2f, r.height + P * 2f);
                if (pad.Contains(g)) return true;
                if (physOk && pad.Contains(p)) return true;
            }
            if (AiChatPlugin.BiliPipOpen && AiChatPlugin.BiliPipScreenRect.width >= 10f)
            {
                Rect pr = AiChatPlugin.BiliPipScreenRect;
                Rect ppad = new Rect(pr.x - 8f, pr.y - 8f, pr.width + 16f, pr.height + 16f);
                if (ppad.Contains(g)) return true;
                if (physOk && ppad.Contains(p)) return true;
            }
            return false;
        }

        internal static bool ShouldBlock()
        {
            return PointerOnPhone();
        }
    }

    // 面板打开且指针压在面板上时，屏蔽游戏的鼠标点击（窗口化下游戏会照收点击）
    [HarmonyPatch(typeof(Input), "GetMouseButtonDown", new Type[] { typeof(int) })]
    internal static class MouseDownBlock
    {
        private static bool Prefix(ref bool __result)
        {
            try
            {
                // uiDrag 由 OnGUI 的 IMGUI 事件统一设置，这里别覆盖
                if (GameUiGuard.ShouldBlock()) { __result = false; return false; }
                return true;
            }
            catch { return true; }
        }
    }

    // 鼠标压在面板上时告诉游戏"指针在 UI 上"，从而不触发框选/拖拽
    [HarmonyPatch(typeof(Input), "GetMouseButton", new Type[] { typeof(int) })]
    internal static class MouseHoldBlock
    {
        private static bool Prefix(ref bool __result)
        {
            try
            {
                // 只在「按下那一刻就被手机吃掉」的整段拖拽里继续吞 Hold，
                // 不管鼠标中途移到哪。这样游戏收到的是一组完整输入。
                if (GameUiGuard.uiDrag) { __result = false; return false; }
                return true;
            }
            catch { return true; }
        }
    }

    [HarmonyPatch(typeof(Input), "GetMouseButtonUp", new Type[] { typeof(int) })]
    internal static class MouseUpBlock
    {
        private static bool Prefix(ref bool __result)
        {
            // 松手永远放行，并清掉标记。吞 Up 是「视角突然正俯视 + 彻底锁死」的元凶：
            // 游戏内部会一直认为鼠标按着，相机跟着鼠标无限转下去。
            GameUiGuard.uiDrag = false;
            return true;
        }
    }

    // 鼠标压在面板上时告诉游戏"指针在 UI 上"，从而不触发框选/拖拽
    [HarmonyPatch(typeof(InputManager), "IsPointerOverUI")]
    internal static class PointerPatch
    {
        private static bool dbgLast = false;
        private static float dbgAt = -10f;

        private static void Postfix(ref bool __result)
        {
            try
            {
                // 游戏本体读的就是这个值。鼠标压在手机上（含整段拖拽）一律说"在 UI 上"，
                // 这样点 tab / 滑列表不会穿透到世界里去选中人物或转相机。
                // 鼠标不在手机上时什么都不做，游戏原本的输入完全不受影响。
                bool on = AiChatPlugin.PanelOpen
                    && (GameUiGuard.uiDrag || GameUiGuard.PointerOnPhone());
                if (on) __result = true;

                // 只在状态翻转时打一条，最多 1 秒一次：确认补丁确实被调用、坐标对不对
                if (on != dbgLast && Time.unscaledTime - dbgAt > 1f)
                {
                    dbgLast = on;
                    dbgAt = Time.unscaledTime;
                    // 这里在独立静态类里，Logger 会被解析成 UnityEngine.Logger（没有 LogInfo），
                    // 所以用 Debug.Log 写进 Player.log；节流后最多 1 秒一条，不会刷屏。
                    Debug.Log("[GUARD] pointerOnPhone=" + on
                        + " pos=" + GameUiGuard.Pointer() + " rect=" + AiChatPlugin.ScreenRect
                        + " uiDrag=" + GameUiGuard.uiDrag);
                }
            }
            catch { }
        }
    }

    // 不再 patch 游戏的框选/选择系统。之前那层「双保险」会在鼠标压在手机上时
    // 整帧跳过 UpdateDrawSelectionBox.UpdateForPlayer，容易把相机/选择状态一起卡住。
    // 上面三颗鼠标补丁已经足够挡住点击穿透，这一层删掉。

    // 聊天页打字时，屏蔽游戏对该按键的读取（Esc / Alt 放行，否则关不掉面板）
    [HarmonyPatch(typeof(Input), "GetKeyDown", new Type[] { typeof(KeyCode) })]
    internal static class KeyDownBlock
    {
        private static bool Prefix(KeyCode key, ref bool __result)
        {
            try
            {
                if (!AiChatPlugin.BlockKeys) return true;
                if (key == KeyCode.Escape || key == KeyCode.LeftAlt || key == KeyCode.RightAlt) return true;
                __result = false;
                return false;
            }
            catch { return true; }
        }
    }

    [HarmonyPatch(typeof(Input), "GetKey", new Type[] { typeof(KeyCode) })]
    internal static class KeyHoldBlock
    {
        private static bool Prefix(KeyCode key, ref bool __result)
        {
            try
            {
                if (!AiChatPlugin.BlockKeys) return true;
                if (key == KeyCode.Escape || key == KeyCode.LeftAlt || key == KeyCode.RightAlt) return true;
                __result = false;
                return false;
            }
            catch { return true; }
        }
    }
}
