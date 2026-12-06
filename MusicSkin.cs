// MusicSkin.cs —— 新版网易云（2025 改版）皮肤
// 只做"皮"：搜索/播放/登录/歌词/封面缓存全部复用 MusicPage.cs 里已跑通的逻辑。
// 从这里进：ParaAIChat.OnGUI  page==12 → DrawMusicV2(top)
//
// 参考的真实界面特征：
//   · 首页/搜索/我的：浅灰白底 + 白色胶囊搜索 + 白色大圆角卡片 + 线性图标，红色只做点缀
//   · 播放页：均匀深蓝灰纯色；黑胶中心是圆形封面；唱针在右侧竖直搭下；
//             歌名与红心/评论在下方；控制键全白线性；默认不显示歌词
//   · 底部：白色胶囊迷你播放条 + 4 个文字 tab

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        // ---------- 配色 ----------
        private static readonly Color NsBgL = new Color(0.960f, 0.966f, 0.976f, 1f);
        private static readonly Color NsBgD = new Color(0.078f, 0.086f, 0.102f, 1f);
        private static readonly Color NsCardL = new Color(1f, 1f, 1f, 1f);
        private static readonly Color NsCardD = new Color(0.129f, 0.141f, 0.165f, 1f);
        private static readonly Color NsInkL = new Color(0.102f, 0.110f, 0.129f, 1f);
        private static readonly Color NsInkD = new Color(0.925f, 0.933f, 0.949f, 1f);
        private static readonly Color NsSubL = new Color(0.565f, 0.588f, 0.625f, 1f);
        private static readonly Color NsSubD = new Color(0.620f, 0.640f, 0.680f, 1f);
        private Color NsRed { get { return WxAcc; } }
        private static readonly Color NsPlayer = new Color(0.173f, 0.192f, 0.239f, 1f);
        private Color NsVipCard { get { return Color.Lerp(new Color(0.14f, 0.15f, 0.19f, 1f), WxAcc, 0.24f); } }

        // ---------- 状态 ----------
        private int nsTab = 0;             // 0 首页 / 1 搜索 / 2 歌单 / 3 我的
        private bool nsPlayer = false;     // 全屏播放页
        private Vector2 nsScroll;
        private string nsHint = "";
        private readonly Dictionary<long, Texture2D> nsDiscCovers = new Dictionary<long, Texture2D>();

        // ---------- 贴图 ----------
        private Texture2D nsBanner, nsQ1, nsQ2, nsQ3, nsVinyl, nsNeedle, nsNeedleBase;
        private Texture2D[] nsPlPh;
        private float nsBuiltScale = 0f;

        // ---------- 样式 ----------
        private GUIStyle nT20, nT17, nT15, nT14, nT13, nT11, nT10, nC13, nR11, nW20, nW13, nW11, nW10;
        private GUIStyle nTabOn, nTabOff, nW12;

        private Color NsBg() { return darkMode ? NsBgD : NsBgL; }
        private Color NsCard() { return darkMode ? NsCardD : NsCardL; }
        private Color NsInk() { return darkMode ? NsInkD : NsInkL; }
        private Color NsSub() { return darkMode ? NsSubD : NsSubL; }

        private void NsBuild()
        {
            if (nT20 != null && Mathf.Abs(nsBuiltScale - sc) < 0.01f) return;
            nsBuiltScale = sc;
            float S = Mathf.Max(0.8f, sc);

            try
            {
                // nsVinyl / nsNeedle / nsNeedleBase 由 HiBuild 统一管理（含共享缓存），这里不销毁
                Texture2D[] old = { nsBanner, nsQ1, nsQ2, nsQ3 };
                for (int i = 0; i < old.Length; i++) if (old[i] != null) Destroy(old[i]);
                if (nsPlPh != null)
                    for (int i = 0; i < nsPlPh.Length; i++) if (nsPlPh[i] != null) Destroy(nsPlPh[i]);
                // 圆角贴图跟着缩放走，换缩放比例时全部重建
                foreach (var kv in nsPills) if (kv.Value != null) Destroy(kv.Value);
                nsPills.Clear();
            }
            catch { }

            HiBuild(S);                       // 金属唱臂 / 圆盘 / 线性图标
            // 收掉高饱和彩虹/撞色：跟主屏一样走低饱和，白字才不刺眼
            // 招牌红：banner 是网易云的脸面，用 App 的主色，深色壁纸下也不会发灰
            nsBanner = NsVertGrad((int)(320 * S), (int)(120 * S), (int)(14 * S),
                new Color(0.760f, 0.130f, 0.180f, 1f), new Color(0.400f, 0.060f, 0.110f, 1f));
            nsQ1 = NsVertGrad((int)(110 * S), (int)(140 * S), (int)(12 * S),
                new Color(0.52f, 0.22f, 0.42f, 1f), new Color(0.24f, 0.10f, 0.22f, 1f));
            nsQ2 = NsVertGrad((int)(110 * S), (int)(140 * S), (int)(12 * S),
                new Color(0.74f, 0.38f, 0.24f, 1f), new Color(0.36f, 0.16f, 0.12f, 1f));
            nsQ3 = NsVertGrad((int)(110 * S), (int)(140 * S), (int)(12 * S),
                new Color(0.22f, 0.44f, 0.46f, 1f), new Color(0.09f, 0.20f, 0.22f, 1f));
            // 歌单封面没加载出来时的彩色渐变占位（不再是纯灰方块）
            Color[] phTop = {
                new Color(0.32f, 0.44f, 0.72f, 1f), new Color(0.62f, 0.34f, 0.48f, 1f),
                new Color(0.28f, 0.55f, 0.50f, 1f), new Color(0.60f, 0.48f, 0.28f, 1f) };
            Color[] phBot = {
                new Color(0.13f, 0.18f, 0.34f, 1f), new Color(0.28f, 0.14f, 0.24f, 1f),
                new Color(0.12f, 0.26f, 0.25f, 1f), new Color(0.28f, 0.22f, 0.12f, 1f) };
            nsPlPh = new Texture2D[4];
            for (int i = 0; i < 4; i++)
                nsPlPh[i] = GradRoundTex((int)(64 * S), (int)(64 * S), (int)(10 * S), phTop[i], phBot[i]);

            nsVinyl = HiVinyl(1024);          // 1024px 高清；数据目录有 vinyl.png 时自动用外部素材
            nsNeedle = hiNeedleStrip;
            nsNeedleBase = hiMetalDisc;

            nT20 = MakeStyle(20, NsInk(), FontStyle.Bold, TextClipping.Clip);
            nT17 = MakeStyle(17, NsInk(), FontStyle.Bold, TextClipping.Clip);
            nT15 = MakeStyle(15, NsInk(), FontStyle.Bold, TextClipping.Clip);
            nT14 = MakeStyle(14, NsInk(), FontStyle.Normal, TextClipping.Clip);
            nT13 = MakeStyle(13, NsInk(), FontStyle.Normal, TextClipping.Clip);
            nT11 = MakeStyle(11, NsSub(), FontStyle.Normal, TextClipping.Clip);
            nT10 = MakeStyle(10, NsSub(), FontStyle.Normal, TextClipping.Overflow);
            nC13 = MakeStyle(13, NsInk(), FontStyle.Normal, TextClipping.Overflow);
            nC13.alignment = TextAnchor.MiddleCenter;
            nR11 = MakeStyle(11, NsSub(), FontStyle.Normal, TextClipping.Overflow);
            nR11.alignment = TextAnchor.MiddleRight;
            nW20 = MakeStyle(20, Color.white, FontStyle.Bold, TextClipping.Clip);
            nW13 = MakeStyle(13, new Color(1f, 1f, 1f, 0.92f), FontStyle.Normal, TextClipping.Clip);
            nW11 = MakeStyle(11, new Color(1f, 1f, 1f, 0.55f), FontStyle.Normal, TextClipping.Overflow);
            nW10 = MakeStyle(10, new Color(1f, 1f, 1f, 0.48f), FontStyle.Normal, TextClipping.Overflow);
            nW10.alignment = TextAnchor.MiddleCenter;
            nTabOn = MakeStyle(15, NsInk(), FontStyle.Bold, TextClipping.Overflow);
            nTabOff = MakeStyle(14, NsSub(), FontStyle.Normal, TextClipping.Overflow);
            nTabOn.alignment = TextAnchor.MiddleCenter;
            nTabOff.alignment = TextAnchor.MiddleCenter;
            nW12 = MakeStyle(12, new Color(1f, 1f, 1f, 0.94f), FontStyle.Bold, TextClipping.Clip);
        }

        private void NsApplyColors()
        {
            nT20.normal.textColor = NsInk(); nT17.normal.textColor = NsInk();
            nT15.normal.textColor = NsInk(); nT14.normal.textColor = NsInk();
            nT13.normal.textColor = NsInk(); nT11.normal.textColor = NsSub();
            nT10.normal.textColor = NsSub(); nC13.normal.textColor = NsInk();
            nR11.normal.textColor = NsSub();
            nTabOn.normal.textColor = NsInk(); nTabOff.normal.textColor = NsSub();
        }

        // ================= 入口 =================
        private void DrawMusicV2(float top)
        {
            MuInitConfig();
            MuBuildStyles();
            if (!ncmTried) NcmLoadLogin();
            MuTick();
            NsBuild();
            NsApplyColors();

            // 播放页是独立全屏，不画迷你条和 tab
            // 播放页不再提前 return：它要能在关闭时向下滑出，底下需要 tab 内容当底

            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;

            // 有上层页 / 正在做页面转场时，下层内容一律不画：既防 IMGUI 抢点击，
            // 也避免退出音乐时「歌曲列表 + 封面 + 玻璃 + 播放页」同帧全量重画造成的卡顿。
            // 播放页自己会铺整屏背景，所以这里连底层壁纸也省掉，一帧只画一次大贴图。
            bool overlay = qrOpen || nsPlayer || playerT > 0.01f || nsQueueOpen
                           || closeT > 0.01f || pageTransitionActive;
            // 纯页面转场（没有播放页 / 队列 / 登录页盖着）也铺一次音乐页壁纸：
            // 缩小的卡片才会是「音乐页本身」缩回图标，而不是一块空壳纯色。
            // 列表 / 封面 / 玻璃依旧全部跳过 —— 那才是转场卡顿的来源。
            bool bareTransition = overlay && !nsPlayer && playerT <= 0.01f
                                  && !qrOpen && !nsQueueOpen;
            if (!overlay || bareTransition)
            {
                // 页面底色（盖住手机面板本身的主题色）；放了自定义背景就改画它
                GUI.color = Color.white;
                Rect nsBgRect = new Rect(PanelRect.x, PanelRect.y, PW, H);
                if (!DrawMusicBackground(nsBgRect, NsBg(), "music")) GUI.DrawTexture(nsBgRect, NsBgFlat());
            }
            // 状态栏不在这里画：手机外壳（DrawChrome）统一画一次，并且永远画在页面之后。
            // 以前这里也画一条，静止时两条像素级重合看不出来，但页面一缩放就裂成两个时间。

            float tabH = 40f, miniH = 52f;
            float tabY = PanelRect.y + H - 24f - tabH;   // 给底部 Home 指示条留位置
            float miniY = tabY - miniH - 6f;
            float bottom = miniY - 8f;

            // 游戏键盘由 Update 统一控制，这里不再恢复。

            // 播放页是盖在上层的模态页。以前下层照画照收点击，而 IMGUI 按绘制顺序
            // 派发鼠标事件 —— 下面搜索列表某一行会**先吃掉点唱片的点击 → MuPlay(i)**，
            // 播放页里「点唱片切歌词」的按钮排在后面，永远收不到事件。
            // 表现就是「点黑胶却随机切歌、歌词出不来」，且行号跟播放模式无关。
            // 现在：只要有上层页（播放页 / 队列页）打开，下层一律不画交互控件；
            // 三层互斥，同一时刻只有一层能收点击，根除这一类"抢点击"。
            // 播放页滑动过渡期间（playerT < 0.995）必须继续把下层音乐首页/列表画出来当背景，
            // 否则播放页下面会露出一大片黑底！过渡时只禁交互（GUI.enabled=false），绝不抢点击。
            bool playerFullCover = (nsPlayer && playerT >= 0.995f);
            bool drawUnder = !nsQueueOpen && !qrOpen && !playerFullCover;
            if (drawUnder)
            {
                bool prevEn = GUI.enabled;
                if (overlay) GUI.enabled = false;
                try
                {
                    // tab 切换：内容快速淡入并轻微上移，切换不再是硬切
                    Matrix4x4 mTabOld = GUI.matrix;
                    GUI.matrix = mTabOld * Matrix4x4.TRS(
                        new Vector3(0f, (1f - tabT) * 12f, 0f), Quaternion.identity, Vector3.one);

                    if (nsTab == 0) DrawNsHome(px, top, pw, bottom);
                    else if (nsTab == 1) DrawNsSearch(px, top, pw, bottom);
                    else if (nsTab == 2) DrawNsPlaylists(px, top, pw, bottom);
                    else DrawNsMe(px, top, pw, bottom);

                    GUI.matrix = mTabOld;

                    DrawNsMiniBar(px, miniY, pw, miniH);
                    DrawNsTabs(px, tabY, pw, tabH);
                }
                finally { GUI.enabled = prevEn; }
            }

            // 播放页：仿网易云纯实体底部整页上拉 / 下落（100% 不透明，下层音乐页自然显露，绝不露黑底）
            if ((nsPlayer || playerT > 0.01f) && !nsQueueOpen && !qrOpen)
            {
                float pe = Mathf.Clamp01(playerT);
                if (pe >= 0.995f)
                {
                    DrawNsPlayer(PanelRect.y);
                }
                else
                {
                    float slideY = H * (1f - pe);
                    GUI.BeginGroup(PanelRect);
                    try
                    {
                        GUI.BeginGroup(new Rect(0f, slideY, PW, H));
                        DrawNsPlayer(PanelRect.y);
                        GUI.EndGroup();
                    }
                    finally
                    {
                        GUI.EndGroup();
                    }
                }
            }

            // 队列是独立顶层，画在播放页之上：播放页开/关都不该把它带走。
            // 之前把它塞在 DrawNsPlayer 里，手势一关播放页，列表就跟着没了。
            if (nsQueueOpen && !qrOpen) DrawNsQueue(px, pw);

            // 登录页也是独立顶层：开着时下层一个可点控件都不留，避免 IMGUI 抢点击
            if (qrOpen)
            {
                // 键盘仍由 Update 统一屏蔽，登录页不需要把游戏键盘放回来
                DrawNsQrLogin();
            }
        }

        private Texture2D nsFlat;
        private float nsFlatDark = -1f, nsFlatScale = -1f;
        // 必须按面板真实尺寸生成：8x8 贴图被拉伸后，四角的透明圆角会被放大成几十像素，
        // 底层面板透出来就成了"上浅下深的假渐变 + 两侧光带"。
        private Texture2D NsBgFlat()
        {
            float k = darkMode ? 1f : 0f;
            if (nsFlat == null || Mathf.Abs(nsFlatDark - k) > 0.1f || Mathf.Abs(nsFlatScale - sc) > 0.01f)
            {
                if (nsFlat != null) Destroy(nsFlat);
                nsFlat = RoundTex((int)(PW * sc), (int)(H * sc), (int)(RADIUS * sc), NsBg());
                nsFlatDark = k; nsFlatScale = sc;
            }
            return nsFlat;
        }

        // 圆角贴图必须按"实际绘制尺寸"生成。
        // 以前所有胶囊都共用一张 56x26 的小图，被拉到三百多像素宽以后，
        // 四角的半圆被横向拉成扁椭圆，看着就是歪的 / 变型的。
        // 现在每个尺寸各生成一张，圆角永远等于高度的一半（正半圆）。
        private readonly Dictionary<string, Texture2D> nsPills = new Dictionary<string, Texture2D>();
        private Texture2D NsPillTex(float w, float h)
        {
            float S = Mathf.Max(0.8f, sc);
            string key = ((int)w) + "x" + ((int)h) + "@" + ((int)(S * 100f));
            Texture2D t;
            if (nsPills.TryGetValue(key, out t) && t != null) return t;
            int tw = Mathf.Max(8, (int)(w * S));
            int th = Mathf.Max(8, (int)(h * S));
            int r = Mathf.Max(2, (int)(Mathf.Min(w, h) * 0.5f * S));
            t = RoundTex(tw, th, r, Color.white);
            nsPills[key] = t;
            return t;
        }

        // ================= 顶部搜索条（只保留真能用的元素） =================
        private bool nsWantFocus = false;

        private void DrawNsSearchBar(float px, float y, float pw, bool input)
        {
            Color o = GUI.color;
            bool focused = input && GUI.GetNameOfFocusedControl() == "nsin";

            // 一整条白胶囊：两端是正半圆，右侧是可点的「搜索」文字。
            // 聚焦只把底色压暗一点点，不再用淡红底 + 红竖条（那既不像网易云，也会和光标混在一起）。
            Rect pill = new Rect(px, y - 1f, pw, 36f);
            GUI.color = focused
                ? (darkMode ? new Color(0.20f, 0.22f, 0.26f, 1f) : new Color(0.945f, 0.951f, 0.961f, 1f))
                : (darkMode ? new Color(0.155f, 0.168f, 0.196f, 1f) : Color.white);
            GUI.DrawTexture(pill, NsPillTex(pill.width, pill.height));
            GUI.color = o;

            Rect textR = new Rect(pill.x + 16f, pill.y + 6f, pill.width - 16f - 54f, 24f);

            if (input)
            {
                GUI.SetNextControlName("nsin");
                nT13.normal.textColor = NsInk();
                nT13.focused.textColor = NsInk();
                // 只让 Unity 自己画光标：以前嫌白底看不见，额外自画了一根深色竖线，
                // 结果深色主题下两根都可见 —— 变成「两个光标交替闪」。
                // caret 颜色交给 cursorColor（和微信输入框同一套做法）；临时切 MiddleLeft 让光标严格垂直居中
                Color oldCursor = GUI.skin.settings.cursorColor;
                TextAnchor oldAl = nT13.alignment;
                nT13.alignment = TextAnchor.MiddleLeft;
                GUI.skin.settings.cursorColor = NsInk();
                muQuery = GUI.TextField(textR, muQuery == null ? "" : muQuery, 40, nT13);
                GUI.skin.settings.cursorColor = oldCursor;
                nT13.alignment = oldAl;

                // 切到搜索页自动聚焦，不用先点一下
                if (nsWantFocus) { GUI.FocusControl("nsin"); nsWantFocus = false; }
                focused = GUI.GetNameOfFocusedControl() == "nsin";

                // Windows 中文输入法候选框默认画在屏幕左上角，会跑出手机面板。
                // 把 IME 光标位置设到输入框下沿，候选框就会跟过来。
                if (focused)
                {
                    try
                    {
                        float isw = (PW > 0f) ? (ScreenRect.width / PW) : sc;
                        float ish = (H > 0f) ? (ScreenRect.height / H) : sc;
                        float sx = ScreenRect.x + (textR.x + 4f) * isw;
                        float syTop = ScreenRect.y + (textR.y + textR.height + 2f) * ish;
                        Input.compositionCursorPos = new Vector2(sx, Screen.height - syTop);
                    }
                    catch { }
                }

                // 中文输入法正在组词时，TextField 会显示带下划线的拼音；
                // 这时不能再画提示文字和自画光标，否则会叠成一团。
                string comp = "";
                try { comp = Input.compositionString; } catch { }
                bool composing = !string.IsNullOrEmpty(comp);

                // 空内容时给一句灰提示；光标画在提示文字左边，两者不再叠在一起
                if (string.IsNullOrEmpty(muQuery) && !composing)
                {
                    Color qOld = nT13.normal.textColor;
                    TextAnchor qAl = nT13.alignment;
                    nT13.normal.textColor = NsSub();
                    nT13.alignment = TextAnchor.MiddleLeft;
                    GUI.Label(new Rect(textR.x + 8f, textR.y, textR.width - 8f, textR.height),
                        "搜索歌曲、歌手", nT13);
                    nT13.normal.textColor = qOld;
                    nT13.alignment = qAl;
                }

                if (Event.current.type == EventType.KeyDown &&
                    (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter) &&
                    focused)
                { MuSearch(); Event.current.Use(); }
            }
            else
            {
                Color qOld = nT13.normal.textColor;
                TextAnchor qAl2 = nT13.alignment;
                nT13.normal.textColor = NsSub();
                nT13.alignment = TextAnchor.MiddleLeft;
                GUI.Label(textR, string.IsNullOrEmpty(muQuery) ? "搜索歌曲、歌手" : muQuery, nT13);
                nT13.normal.textColor = qOld;
                nT13.alignment = qAl2;
                if (GUI.Button(pill, GUIContent.none, GUIStyle.none))
                { nsTab = 1; nsWantFocus = true; }
            }

            // 右侧「搜索」改成文字按钮，不再是那块被拉变形的红色小方块
            Rect sb = new Rect(pill.x + pill.width - 52f, pill.y, 46f, pill.height);
            Color bOld = nC13.normal.textColor;
            nC13.normal.textColor = NsRed;
            GUI.Label(sb, "搜索", nC13);
            nC13.normal.textColor = bOld;
            if (GUI.Button(sb, GUIContent.none, GUIStyle.none))
            { MuSearch(); nsTab = 1; nsWantFocus = true; }

            // 游戏键盘由 Update 里的 SetGameKeyboard(!open) 统一控制，
            // 这里不再单独开关（否则会把面板期间的屏蔽又解掉）。
        }

        // ================= 首页（Apple Music 极简个人库 + 真·动态网易云推荐） =================
        private readonly List<Song> nsDailySongs = new List<Song>();
        private readonly List<Playlist> nsRecLists = new List<Playlist>();
        private bool nsHomeLoaded = false;
        private bool nsHomeLoading = false;
        private Vector2 nsHomeScroll = Vector2.zero;

        private void NsLoadHome(bool force)
        {
            if (nsHomeLoading) return;
            if (nsHomeLoaded && !force) return;
            StartCoroutine(NsLoadHomeCo(force));
        }

        private IEnumerator NsLoadHomeCo(bool force)
        {
            nsHomeLoading = true;
            nsHomeLoaded = true;

            // 1) 每日推荐歌曲（网易云日推/热歌榜 或 QQ 热歌榜）
            List<Song> daily = null; string e1 = null;
            if (IsQqMusic)
                yield return QqHotSongs(delegate (List<Song> l, string e) { daily = l; e1 = e; });
            else
                yield return NcmDailyRecommendSongs(delegate (List<Song> l, string e) { daily = l; e1 = e; });
            if (daily != null && daily.Count > 0)
            {
                nsDailySongs.Clear();
                nsDailySongs.AddRange(daily);
            }

            // 2) 动态推荐歌单（真封面、真歌单）
            List<Playlist> recs = null; string e2 = null;
            if (IsQqMusic)
                yield return QqRecommendPlaylists(12, delegate (List<Playlist> l, string e) { recs = l; e2 = e; });
            else
                yield return NcmPersonalizedPlaylists(12, delegate (List<Playlist> l, string e) { recs = l; e2 = e; });
            if (recs != null && recs.Count > 0)
            {
                nsRecLists.Clear();
                // 刷新时随机洗一下展示顺序，更有“换一批”的动态感
                if (force && recs.Count > 6)
                {
                    for (int i = recs.Count - 1; i > 0; i--)
                    {
                        int j = UnityEngine.Random.Range(0, i + 1);
                        Playlist tmp = recs[i]; recs[i] = recs[j]; recs[j] = tmp;
                    }
                }
                nsRecLists.AddRange(recs);
            }

            // 3) 若已登录且还没加载过「我的歌单」，顺带拉一次摆上首页
            if (MuAnyLogged && muLists.Count == 0 && !muBusy)
            {
                List<Playlist> mine = null; string e3 = null;
                if (IsQqMusic)
                    yield return QqMyPlaylists(delegate (List<Playlist> l, string e) { mine = l; e3 = e; });
                else
                    yield return NcmMyPlaylists(delegate (List<Playlist> l, string e) { mine = l; e3 = e; });
                if (mine != null && mine.Count > 0)
                {
                    muLists.Clear();
                    muLists.AddRange(mine);
                }
            }

            nsHomeLoading = false;
        }

        private static string NsTimeGreeting()
        {
            int h = DateTime.Now.Hour;
            if (h >= 5 && h < 11) return "早上好";
            if (h >= 11 && h < 14) return "中午好";
            if (h >= 14 && h < 18) return "下午好";
            if (h >= 18 && h < 23) return "晚上好";
            return "夜深了";
        }

        private void NsPlayDailyList()
        {
            if (nsDailySongs.Count == 0) { NsLoadHome(true); return; }
            muSongs.Clear();
            muSongs.AddRange(nsDailySongs);
            muListName = NcmLogged ? "每日推荐" : "热歌速递";
            muStatus = "共 " + muSongs.Count + " 首";
            muIdx = -1;
            muTryIdx = -1;
            nsScroll = Vector2.zero;
            nsTab = 1;
            MuPlay(0);
        }

        private void DrawNsHome(float px, float top, float pw, float bottom)
        {
            BuildAppUi();
            if (!nsHomeLoaded && !nsHomeLoading) NsLoadHome(false);

            // 顶部：时间问候 + 右侧极简刷新按钮
            string greet = NsTimeGreeting();
            if (MuAnyLogged && !string.IsNullOrEmpty(MuAccountNick)) greet += "，" + WxClip(MuAccountNick, 8);
            GUI.Label(new Rect(px + 2f, top, pw - 36f, 26f), greet, St(18, NsInk(), TextAnchor.MiddleLeft, true));

            Rect refR = new Rect(px + pw - 28f, top + 1f, 26f, 26f);
            ApFill(refR, 13f, darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.05f));
            IcDraw(new Rect(refR.x + 6f, refR.y + 6f, 14f, 14f), "refresh-cw", nsHomeLoading ? NsRed : NsSub());
            if (GUI.Button(refR, GUIContent.none, GUIStyle.none)) NsLoadHome(true);

            DrawNsSearchBar(px, top + 32f, pw, false);

            float svTop = top + 76f;
            float svH = bottom - svTop;
            if (svH < 80f) svH = 80f;

            // 计算可滚动内容高度
            bool showMine = MuAnyLogged && muLists.Count > 0;
            int mineCount = showMine ? Mathf.Min(muLists.Count, 4) : 0;
            int mineRows = (mineCount + 1) / 2;
            int recShow = Mathf.Min(nsRecLists.Count, 6);
            int recRows = (recShow + 2) / 3;

            float col3W = (pw - 16f) / 3f;
            float recCardH = col3W + 34f;
            float totalH = 98f + 16f;                                // 每日推荐主卡
            if (showMine) totalH += 26f + mineRows * 56f + 14f;      // 我的歌单 2x2
            totalH += 26f + (recRows > 0 ? recRows * (recCardH + 10f) : 48f) + 12f; // 动态推荐歌单
            if (totalH < svH) totalH = svH;

            Rect sv = new Rect(px, svTop, pw, svH);
            nsHomeScroll = DragScroll("nshome", sv, nsHomeScroll, totalH);
            nsHomeScroll = GUI.BeginScrollView(sv, nsHomeScroll, new Rect(0f, 0f, pw, totalH),
                false, false, GUIStyle.none, GUIStyle.none);

            float y = 2f;
            Color cardBg = darkMode ? new Color(0.165f, 0.176f, 0.205f, 1f) : Color.white;
            Color cardBorder = darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.06f);

            // 1) 主视觉卡片：每日推荐（真封面 + 今日首曲 + 一键播放）
            Rect hero = new Rect(0f, y, pw, 94f);
            ApFill(new Rect(hero.x - 1f, hero.y - 1f, hero.width + 2f, hero.height + 2f), 17f, cardBorder);
            ApFill(hero, 16f, cardBg);

            Rect hCov = new Rect(hero.x + 12f, hero.y + 12f, 70f, 70f);
            Texture2D heroTex = (nsDailySongs.Count > 0) ? MuCover(nsDailySongs[0]) : null;
            if (heroTex != null) GUI.DrawTexture(hCov, heroTex, ScaleMode.ScaleAndCrop);
            else
            {
                ApFill(hCov, 12f, new Color(NsRed.r, NsRed.g, NsRed.b, 0.18f));
                IcDraw(new Rect(hCov.x + 21f, hCov.y + 21f, 28f, 28f), "disc-3", NsRed);
            }

            float tx = hCov.xMax + 12f;
            float tw = pw - tx - 52f;
            string heroTitle = (!IsQqMusic && NcmLogged) ? "每日推荐" : "热歌速递";
            string heroDate = DateTime.Now.ToString("M月d日") + (nsDailySongs.Count > 0 ? (" · " + nsDailySongs.Count + " 首") : "");
            GUI.Label(new Rect(tx, hero.y + 13f, tw, 22f), heroTitle, St(15, NsInk(), TextAnchor.MiddleLeft, true));
            GUI.Label(new Rect(tx, hero.y + 35f, tw, 17f), heroDate, St(11, NsRed, TextAnchor.MiddleLeft, true));
            string heroSub = nsHomeLoading && nsDailySongs.Count == 0
                ? "正在同步今日歌单…"
                : (nsDailySongs.Count > 0
                    ? WxClip(nsDailySongs[0].name + " · " + nsDailySongs[0].artist, 18)
                    : "点这里拉取今日推荐");
            GUI.Label(new Rect(tx, hero.y + 56f, tw, 18f), heroSub, St(11, NsSub(), TextAnchor.MiddleLeft, false));

            // 右侧圆播放钮
            Rect playR = new Rect(hero.xMax - 44f, hero.y + (hero.height - 34f) * 0.5f, 34f, 34f);
            ApFill(playR, 17f, NsRed);
            IcDraw(new Rect(playR.x + 10f, playR.y + 9f, 15f, 15f), "play", Color.white);

            if (GUI.Button(hero, GUIContent.none, GUIStyle.none)) NsPlayDailyList();
            y += 108f;

            // 2) 我的歌单（已登录时直接把真实歌单摆上首页，2列紧凑卡片）
            if (showMine)
            {
                GUI.Label(new Rect(2f, y, pw - 64f, 22f), "我的歌单", St(15, NsInk(), TextAnchor.MiddleLeft, true));
                Rect allBtn = new Rect(pw - 56f, y, 54f, 22f);
                GUI.Label(allBtn, "全部 ›", St(12, NsSub(), TextAnchor.MiddleRight, false));
                if (GUI.Button(allBtn, GUIContent.none, GUIStyle.none)) nsTab = 2;
                y += 26f;

                float mw = (pw - 8f) * 0.5f;
                float mh = 48f;
                for (int i = 0; i < mineCount; i++)
                {
                    Playlist p = muLists[i];
                    int r = i / 2, c = i % 2;
                    Rect mr = new Rect(c * (mw + 8f), y + r * (mh + 8f), mw, mh);
                    ApFill(new Rect(mr.x - 1f, mr.y - 1f, mr.width + 2f, mr.height + 2f), 11f, cardBorder);
                    ApFill(mr, 10f, cardBg);

                    Rect cr = new Rect(mr.x + 4f, mr.y + 4f, 40f, 40f);
                    Texture2D ct = MuCoverUrl(p.picUrl);
                    if (ct != null) GUI.DrawTexture(cr, ct, ScaleMode.ScaleAndCrop);
                    else
                    {
                        ApFill(cr, 7f, darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.06f));
                        IcDraw(new Rect(cr.x + 11f, cr.y + 11f, 18f, 18f), "list-music", NsSub());
                    }

                    GUI.Label(new Rect(cr.xMax + 8f, mr.y + 6f, mw - 56f, 18f),
                        WxClip(p.name, 9), St(12, NsInk(), TextAnchor.MiddleLeft, true));
                    GUI.Label(new Rect(cr.xMax + 8f, mr.y + 24f, mw - 56f, 16f),
                        p.count + " 首", St(10, NsSub(), TextAnchor.MiddleLeft, false));

                    if (GUI.Button(mr, GUIContent.none, GUIStyle.none)) { MuOpenPlaylist(p); nsTab = 1; }
                }
                y += mineRows * (mh + 8f) + 10f;
            }

            // 3) 为你推荐（网易云官方动态推荐歌单，全真封面 3 列网格）
            GUI.Label(new Rect(2f, y, pw - 74f, 22f), "为你推荐", St(15, NsInk(), TextAnchor.MiddleLeft, true));
            Rect swBtn = new Rect(pw - 64f, y, 62f, 22f);
            GUI.Label(swBtn, nsHomeLoading ? "刷新中" : "换一批", St(11, NsSub(), TextAnchor.MiddleRight, false));
            if (GUI.Button(swBtn, GUIContent.none, GUIStyle.none)) NsLoadHome(true);
            y += 26f;

            if (recShow == 0)
            {
                GUI.Label(new Rect(2f, y + 6f, pw - 4f, 24f),
                    nsHomeLoading ? "正在拉取推荐歌单…" : "点右上角刷新加载推荐歌单", St(12, NsSub(), TextAnchor.MiddleLeft, false));
            }
            else
            {
                for (int i = 0; i < recShow; i++)
                {
                    Playlist p = nsRecLists[i];
                    int r = i / 3, c = i % 3;
                    float rx = c * (col3W + 8f);
                    float ry = y + r * (recCardH + 10f);
                    Rect covR = new Rect(rx, ry, col3W, col3W);
                    Texture2D ct = MuCoverUrl(p.picUrl);
                    if (ct != null) GUI.DrawTexture(covR, ct, ScaleMode.ScaleAndCrop);
                    else
                    {
                        ApFill(covR, 10f, darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.06f));
                        IcDraw(new Rect(covR.x + (col3W - 22f) * 0.5f, covR.y + (col3W - 22f) * 0.5f, 22f, 22f),
                            "disc-3", NsSub());
                    }

                    GUIStyle capSt = St(11, NsInk(), TextAnchor.UpperLeft, false);
                    capSt.wordWrap = true;
                    GUI.Label(new Rect(rx + 1f, covR.yMax + 4f, col3W - 2f, 30f), WxClip(p.name, 14), capSt);

                    if (GUI.Button(new Rect(rx, ry, col3W, recCardH), GUIContent.none, GUIStyle.none))
                    {
                        MuOpenPlaylist(p);
                        nsTab = 1;
                    }
                }
            }

            GUI.EndScrollView();
        }

        // ================= 搜索 / 结果 =================
        private Vector2 nsPlScroll = Vector2.zero;

        private void DrawNsSearch(float px, float top, float pw, float bottom)
        {
            DrawNsSearchBar(px, top + 2f, pw, true);
            float y = top + 48f;

            if (muSongs.Count > 0 && !string.IsNullOrEmpty(muListName))
            {
                GUI.Label(new Rect(px + 2f, y, pw - 58f, 20f),
                    WxClip(muListName, 16) + "  ·  " + muSongs.Count + " 首",
                    St(12, NsSub(), TextAnchor.MiddleLeft, true));
                Rect clrR = new Rect(px + pw - 48f, y, 46f, 20f);
                GUI.Label(clrR, "清空", St(11, NsSub(), TextAnchor.MiddleRight, false));
                if (GUI.Button(clrR, GUIContent.none, GUIStyle.none))
                {
                    muSongs.Clear();
                    muIdx = -1;
                    muTryIdx = -1;
                    muListBusy = false;
                    muListName = "";
                    muStatus = "";
                    nsScroll = Vector2.zero;
                }
                y += 22f;
            }
            else if (!string.IsNullOrEmpty(muStatus))
            { GUI.Label(new Rect(px + 2f, y, pw - 4f, 16f), muStatus, nT11); y += 20f; }

            float h = bottom - y;
            if (h < 60f) h = 60f;

            if (muSongs.Count == 0)
            {
                GUI.Label(new Rect(px + 2f, y + 8f, pw - 4f, 22f), "大家都在搜", nT15);
                string[] hot = { "华语流行", "民谣", "轻音乐", "钢琴", "爵士", "古风" };
                float bw = (pw - 16f) / 3f;
                for (int i = 0; i < hot.Length; i++)
                {
                    int r = i / 3, c = i % 3;
                    Rect b = new Rect(px + c * (bw + 8f), y + 38f + r * 40f, bw, 32f);
                    Color o = GUI.color;
                    GUI.color = darkMode ? new Color(1f, 1f, 1f, 0.07f) : new Color(0f, 0f, 0f, 0.045f);
                    GUI.DrawTexture(b, NsPillTex(b.width, b.height));
                    GUI.color = o;
                    GUI.Label(b, hot[i], nC13);
                    if (GUI.Button(b, GUIContent.none, GUIStyle.none)) { muQuery = hot[i]; MuSearch(); }
                }
                return;
            }

            float rowH = 64f;
            Rect sv = new Rect(px, y, pw, h);
            float svH = muSongs.Count * rowH + 4f;
            nsScroll = DragScroll("nsongs", sv, nsScroll, svH);
            nsScroll = GUI.BeginScrollView(sv, nsScroll,
                new Rect(0f, 0f, pw, svH),
                false, false, GUIStyle.none, GUIStyle.none);
            for (int i = 0; i < muSongs.Count; i++)
            {
                Song s = muSongs[i];
                Rect row = new Rect(0f, i * rowH, pw, rowH);
                float cs = 46f;
                Rect cr = new Rect(2f, row.y + (rowH - cs) / 2f, cs, cs);
                Texture2D cov = MuCover(s);
                if (cov != null) GUI.DrawTexture(cr, cov, ScaleMode.ScaleAndCrop, true);
                else
                {
                    ApFill(cr, 8f, darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.06f));
                    IcDraw(new Rect(cr.x + 14f, cr.y + 14f, 18f, 18f), "disc-3", NsSub());
                }

                float tx = cr.x + cs + 12f;
                float tw = pw - tx - 46f;
                bool cur = (i == muIdx);
                bool isVip = (s.fee == 1 || s.fee == 4);
                nT14.normal.textColor = cur ? NsRed : NsInk();
                nT14.fontStyle = FontStyle.Bold;
                GUI.Label(new Rect(tx, row.y + 11f, tw, 20f), s.name, nT14);
                nT14.fontStyle = FontStyle.Normal;
                float maxArtW = isVip ? Mathf.Max(40f, tw - 36f) : tw;
                string artStr = s.artist ?? "";
                GUI.Label(new Rect(tx, row.y + 33f, maxArtW, 17f), artStr, nT11);
                if (isVip)
                {
                    float artW = Mathf.Min(nT11.CalcSize(new GUIContent(artStr)).x, maxArtW);
                    DrawTag(new Rect(tx + artW + 6f, row.y + 34f, 27f, 14f), "VIP", NsRed);
                }

                if (cur && muPlaying) DrawEq(pw - 26f, row.y + 25f);
                else GUI.Label(new Rect(pw - 44f, row.y + 24f, 40f, 16f), MuMmSs(s.durMs), nR11);

                Color o2 = GUI.color;
                GUI.color = darkMode ? new Color(1f, 1f, 1f, 0.07f) : new Color(0f, 0f, 0f, 0.055f);
                GUI.DrawTexture(new Rect(tx, row.y + rowH - 1f, pw - tx, 1f), tCardWhite);
                GUI.color = o2;
                if (GUI.Button(row, GUIContent.none, GUIStyle.none)) MuPlay(i);
            }
            GUI.EndScrollView();
        }

        // ================= 我的歌单 =================
        private void DrawNsPlaylists(float px, float top, float pw, float bottom)
        {
            GUI.Label(new Rect(px + 2f, top + 4f, pw - 4f, 26f), "我的歌单", nT17);
            GUI.Label(new Rect(px + 2f, top + 30f, pw - 4f, 16f),
                MuAnyLogged ? (muLists.Count + " 个歌单") : "未登录", nT11);
            float y = top + 52f;

            if (!MuAnyLogged)
            {
                Rect tip = new Rect(px + 2f, y, pw - 4f, 40f);
                GUI.Label(tip, IsQqMusic ? "点这里登录 QQ 音乐，登录后可见我的歌单" : "点这里登录音乐账号，登录后可见我的歌单", nT11);
                if (GUI.Button(tip, GUIContent.none, GUIStyle.none))
                {
                    if (IsQqMusic) { qqLoginOpen = true; nsTab = 3; }
                    else QrShow();
                }
                return;
            }
            float h = bottom - y;
            if (h < 60f) h = 60f;
            float rowH = 64f;
            Rect lv = new Rect(px, y, pw, h);
            float lvH = muLists.Count * rowH + 4f;
            nsPlScroll = DragScroll("nslists", lv, nsPlScroll, lvH);
            nsPlScroll = GUI.BeginScrollView(lv, nsPlScroll,
                new Rect(0f, 0f, pw, lvH),
                false, false, GUIStyle.none, GUIStyle.none);
            for (int i = 0; i < muLists.Count; i++)
            {
                Playlist p = muLists[i];
                Rect row = new Rect(0f, i * rowH, pw, rowH);
                Rect ir = new Rect(2f, row.y + 8f, 48f, 48f);
                Texture2D c = MuCoverUrl(p.picUrl);
                if (c != null) GUI.DrawTexture(ir, c, ScaleMode.ScaleAndCrop, true);
                else if (nsPlPh != null && nsPlPh.Length > 0)
                    GUI.DrawTexture(ir, nsPlPh[i % nsPlPh.Length]);
                else
                {
                    Color o = GUI.color;
                    GUI.color = NsSub();
                    GUI.DrawTexture(ir, tCardWhite);
                    GUI.color = o;
                }
                GUI.Label(new Rect(ir.x + 60f, row.y + 13f, pw - 100f, 20f), p.name, nT14);
                GUI.Label(new Rect(ir.x + 60f, row.y + 35f, pw - 100f, 16f), p.count + " 首", nT11);
                Color o2 = GUI.color;
                GUI.color = darkMode ? new Color(1f, 1f, 1f, 0.07f) : new Color(0f, 0f, 0f, 0.055f);
                GUI.DrawTexture(new Rect(ir.x + 60f, row.y + rowH - 1f, pw - ir.x - 60f, 1f), tCardWhite);
                GUI.color = o2;
                if (GUI.Button(row, GUIContent.none, GUIStyle.none)) { MuOpenPlaylist(p); nsTab = 1; }
            }
            GUI.EndScrollView();
        }

        // ================= 我的头像 =================
        // 顺序：本地缓存 ncm_avatar.png → 按 uid 调公开接口取 avatarUrl 并下载 → 淡灰白默认人像。
        // 只在第一次画「我的」页时启动一次协程，下载完存到数据目录，以后开机直接读本地，不再联网。
        private Texture2D nsAvatarTex = null;
        private Texture2D nsAvatarDefault = null;
        private bool nsAvatarTried = false, nsAvatarPending = false;

        private string NsAvatarPath() { return Path.Combine(DataRoot, "ncm_avatar.png"); }
        private string NsAvatarUidPath() { return Path.Combine(DataRoot, "ncm_avatar.uid"); }

        private Texture2D NsAvatar()
        {
            if (!nsAvatarTried)
            {
                nsAvatarTried = true;
                try
                {
                    string p = NsAvatarPath();
                    string up = NsAvatarUidPath();
                    long uid = (ncm != null) ? ncm.uid : 0;
                    bool manual = File.Exists(p) && !File.Exists(up);   // 她自己放了一张图
                    bool sameUid = false;
                    try { sameUid = File.Exists(up) && File.ReadAllText(up).Trim() == uid.ToString(); } catch { }
                    if (File.Exists(p) && (manual || sameUid))
                    {
                        Texture2D raw = HiLoadPng(p);
                        if (raw != null) { nsAvatarTex = NsCircleTex(raw); Destroy(raw); }
                    }
                }
                catch { }
                if (nsAvatarTex == null && NcmLogged && ncm != null && ncm.uid > 0 && !nsAvatarPending)
                {
                    nsAvatarPending = true;
                    StartCoroutine(NsAvatarCo());
                }
            }
            return nsAvatarTex != null ? nsAvatarTex : NsAvatarDefault();
        }

        private IEnumerator NsAvatarCo()
        {
            try
            {
                long uid = (ncm != null) ? ncm.uid : 0;
                Logger.LogInfo("[AVATAR] start uid=" + uid);
                if (uid <= 0) yield break;
                string url = (ncm != null) ? ncm.avatarUrl : "";

                if (string.IsNullOrEmpty(url))
                {
                    // 公开接口：按 uid 取 profile.avatarUrl，带登录 Cookie + Referer（实测 200）
                    string api = "https://music.163.com/api/v1/user/detail/" + uid;
                    UnityWebRequest q = new UnityWebRequest(api, "GET");
                    q.downloadHandler = new DownloadHandlerBuffer();
                    try
                    {
                        q.SetRequestHeader("Cookie", NcmCookie);
                        q.SetRequestHeader("Referer", "https://music.163.com/");
                        q.SetRequestHeader("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
                    }
                    catch { }
                    q.timeout = 12;
                    yield return q.SendWebRequest();
                    if (!q.isNetworkError && !q.isHttpError)
                    {
                        try
                        {
                            JObject j = JObject.Parse(q.downloadHandler.text);
                            JToken av = (j["profile"] == null) ? null : j["profile"]["avatarUrl"];
                            if (av != null) url = (string)av;
                        }
                        catch { }
                    }
                    try { q.Dispose(); } catch { }
                }

                Logger.LogInfo("[AVATAR] resolved url=" + (string.IsNullOrEmpty(url) ? "<none>" : url));
                if (!string.IsNullOrEmpty(url))
                {
                    if (url.StartsWith("http://")) url = "https://" + url.Substring(7);
                    if (url.IndexOf("?") < 0) url += "?param=100y100";
                    UnityWebRequest r = UnityWebRequestTexture.GetTexture(url);
                    try { r.SetRequestHeader("Referer", "https://music.163.com/"); } catch { }
                    r.timeout = 12;
                    yield return r.SendWebRequest();
                    Logger.LogInfo("[AVATAR] image net=" + r.isNetworkError + " http=" + r.isHttpError
                        + " code=" + r.responseCode);
                    if (!r.isNetworkError && !r.isHttpError)
                    {
                        Texture2D raw = null;
                        try { raw = DownloadHandlerTexture.GetContent(r); } catch { }
                        if (raw != null)
                        {
                            nsAvatarTex = NsCircleTex(raw);
                            try
                            {
                                File.WriteAllBytes(NsAvatarPath(), UnityEngine.ImageConversion.EncodeToPNG(raw));
                                File.WriteAllText(NsAvatarUidPath(), uid.ToString());
                                Logger.LogInfo("[AVATAR] cached to ncm_avatar.png");
                            }
                            catch (Exception ex) { Logger.LogWarning("[AVATAR] cache write: " + ex.Message); }
                            Destroy(raw);
                        }
                    }
                    try { r.Dispose(); } catch { }
                }
            }
            finally { nsAvatarPending = false; }
        }

        // 默认头像：淡灰白底 + 中灰人像剪影 + 一圈极淡描边。
        // 她喜欢「偏白偏灰、平」，所以不用任何绿色 / 糖果色 / 强渐变。
        private Texture2D NsAvatarDefault()
        {
            if (nsAvatarDefault != null) return nsAvatarDefault;
            int n = 96;
            Texture2D t = new Texture2D(n, n, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[n * n];
            Color bg = new Color(0.882f, 0.894f, 0.910f, 1f);
            Color bgTop = new Color(0.925f, 0.934f, 0.946f, 1f);
            Color ink = new Color(0.560f, 0.583f, 0.620f, 1f);
            Color rim = new Color(0.740f, 0.758f, 0.785f, 1f);
            float f = 2.2f / n;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float u = ((x + 0.5f) / n - 0.5f) * 2f;
                    float v = ((y + 0.5f) / n - 0.5f) * 2f;
                    float d = Mathf.Sqrt(u * u + v * v) - 0.96f;
                    float a = Mathf.Clamp01(0.5f - d / f);
                    if (a <= 0f) { px[y * n + x] = new Color32(0, 0, 0, 0); continue; }

                    Color c = Color.Lerp(bg, bgTop, Mathf.Clamp01((v + 1f) * 0.5f) * 0.22f);
                    // 头 + 肩：和主屏「通讯录」同一种剪影语言，只是更轻
                    // 头肩要连成一整块剪影：之前中心太低、断成两个圆像雪人
                    float head = Mathf.Sqrt(u * u + (v - 0.22f) * (v - 0.22f)) - 0.25f;
                    float su = u / 0.58f, sv = (v + 0.62f) / 0.62f;
                    float shoulder = (Mathf.Sqrt(su * su + sv * sv) - 1f) * 0.55f;
                    float person = Mathf.Min(head, shoulder);
                    c = Color.Lerp(c, ink, Mathf.Clamp01(0.5f - person / f) * 0.92f);
                    // 内侧一圈极淡描边，别让头像糊进背景
                    c = Color.Lerp(c, rim, Mathf.Clamp01((d + 0.055f) / 0.055f) * 0.50f);
                    px[y * n + x] = new Color32((byte)(c.r * 255f), (byte)(c.g * 255f),
                        (byte)(c.b * 255f), (byte)(a * 255f));
                }
            t.SetPixels32(px);
            t.Apply(false, false);
            nsAvatarDefault = t;
            return t;
        }

        // ================= 我的（通用 VIP/SVIP + 音源切换：网易云 / QQ 音乐） =================
        private void DrawNsMe(float px, float top, float pw, float bottom)
        {
            BuildAppUi();
            float y = top + 4f;

            // 头像 + 昵称
            Rect av = new Rect(px, y, 42f, 42f);
            GUI.color = Color.white;
            GUI.DrawTexture(av, IsQqMusic ? NsAvatarDefault() : NsAvatar());
            GUI.Label(new Rect(px + 52f, y + 8f, pw - 60f, 24f), MuAccountNick, nT15);
            y += 52f;

            // 音源切换（网易云 / QQ 音乐）
            ApSeg(new Rect(px, y, pw, 30f), new string[] { "网易云音乐", "QQ 音乐" }, MusicSource,
                delegate (int idx) { SetMusicSource(idx); });
            y += 38f;

            // 通用会员状态卡（不再写死「黑胶 VIP」）
            int vipLvl = MuAccountVip;
            bool vip = vipLvl > 0;
            Rect vc = new Rect(px, y, pw, 72f);
            Color cardC = vip ? NsVipCard
                              : (darkMode ? new Color(0.16f, 0.17f, 0.20f, 1f) : new Color(0.90f, 0.91f, 0.93f, 1f));
            GUI.color = cardC;
            GUI.DrawTexture(vc, tCardWhite);
            GUI.color = Color.white;

            Color tOld = nW20.normal.textColor;
            nW20.normal.textColor = vip ? Color.white : NsInk();
            string vipTitle = vip ? (vipLvl >= 2 ? "SVIP 会员" : "VIP 会员") : "音乐账号";
            GUI.Label(new Rect(px + 16f, y + 12f, pw - 32f, 26f), vipTitle, nW20);
            nW20.normal.textColor = tOld;

            Color sOld = nW11.normal.textColor;
            nW11.normal.textColor = vip ? new Color(1f, 1f, 1f, 0.72f) : NsSub();
            string srcTag = IsQqMusic ? "QQ 音乐" : "网易云";
            GUI.Label(new Rect(px + 16f, y + 43f, pw - 32f, 18f),
                vip ? (srcTag + " · 已登录 · 可播放高品音质")
                    : (MuAnyLogged ? (srcTag + " · 已登录 · 标准音质") : ("登录 " + srcTag + " 可听 VIP 与我的歌单")), nW11);
            nW11.normal.textColor = sOld;
            y += 80f;

            // 登录 / 换号入口（网易云走扫码，QQ 音乐走 Cookie / QQ 号弹窗）
            Rect loginRow = new Rect(px + 2f, y, pw - 4f, 20f);
            Color loginOld = nT14.normal.textColor;
            nT14.normal.textColor = NsRed;
            GUI.Label(loginRow,
                MuAnyLogged ? ("切换 " + srcTag + " 账号 / 重新登录 ›") : ("点这里登录 " + srcTag + " ›"), nT14);
            nT14.normal.textColor = loginOld;
            if (GUI.Button(loginRow, GUIContent.none, GUIStyle.none))
            {
                if (IsQqMusic) { qqLoginOpen = true; qqLoginMsg = ""; }
                else QrShow();
            }
            y += 24f;

            // 打开「桌面歌词设置」或「QQ登录」时作为独立子视图完整铺开，彻底杜绝下层列表按钮抢点击
            if (deskLyricSetOpen) { DrawDeskLyricSettingsSheet(px, top, pw, bottom); return; }
            if (qqLoginOpen) { DrawQqLoginSheet(px, top, pw, bottom); return; }

            // 五行功能入口统一收进圆角白卡 + 高清 chevron-right 矢量箭头（桌面歌词统一用右箭头，清晰提示可点进去自定义）
            string deskSub = !DeskLyricOn
                ? "样式、横竖排、配色、位置锁定都在这里"
                : (DeskLyricLocked ? "已开启 · 位置已锁定 · 点此进入设置" : "已开启 · 点此自定义样式或拖动位置");
            string[] names = { "桌面歌词设置", "我的歌单", "切换主题", "打开数据文件夹", "手机设置" };
            string[] subs = {
                deskSub,
                muLists.Count > 0 ? (muLists.Count + " 个歌单") : "点这里加载",
                darkMode ? "当前夜间 · 点此切日间" : "当前日间 · 点此切夜间",
                "头像、歌词、登录态都在这里",
                "字号与三档缩放"
            };
            float rh = 46f;
            Color cardBg = darkMode ? new Color(0.165f, 0.176f, 0.205f, 1f) : Color.white;
            Color cardBd = darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.06f);
            Rect menuBox = new Rect(px, y + 4f, pw, rh * names.Length);
            ApFill(new Rect(menuBox.x - 1f, menuBox.y - 1f, menuBox.width + 2f, menuBox.height + 2f), 15f, cardBd);
            ApFill(menuBox, 14f, cardBg);

            for (int i = 0; i < names.Length; i++)
            {
                float ry = menuBox.y + i * rh;
                GUI.Label(new Rect(px + 14f, ry + 6f, pw - 52f, 18f), names[i], nT14);
                GUI.Label(new Rect(px + 14f, ry + 24f, pw - 52f, 16f), subs[i], nT11);
                IcDraw(new Rect(px + pw - 28f, ry + (rh - 16f) * 0.5f, 16f, 16f), "chevron-right", NsSub());

                if (i < names.Length - 1)
                    ApFill(new Rect(px + 14f, ry + rh - 1f, pw - 28f, 1f), 0f,
                        darkMode ? new Color(1f, 1f, 1f, 0.07f) : new Color(0f, 0f, 0f, 0.055f));

                if (GUI.Button(new Rect(px, ry, pw, rh), GUIContent.none, GUIStyle.none))
                {
                    if (i == 0) deskLyricSetOpen = true;
                    else if (i == 1) { nsTab = 2; if (muLists.Count == 0) MuLoadPlaylists(); }
                    else if (i == 2)
                    {
                        darkMode = !darkMode;
                        ApplyTheme();
                        try { if (darkCfg != null) { darkCfg.Value = darkMode; Config.Save(); } } catch { }
                    }
                    else if (i == 3) OpenDataFolder();
                    else page = 9;
                }
            }
        }

        // ================= 底部白色胶囊迷你条 =================
        private void DrawNsMiniBar(float px, float y, float pw, float h)
        {
            // 这条永远是白色胶囊，文字/图标必须固定深色；
            // 跟着 NsInk() 走会在夜间主题变成"白底白字"。
            Color miniInk = new Color(0.10f, 0.11f, 0.13f, 1f);
            Rect bar = new Rect(px, y, pw, h);
            GUI.DrawTexture(bar, NsPillTex(bar.width, bar.height));

            Song s = (muIdx >= 0 && muIdx < muSongs.Count) ? muSongs[muIdx] : null;
            float cs = 38f;
            Rect cr = new Rect(Mathf.Round(px + 8f), Mathf.Round(y + (h - cs) * 0.5f), cs, cs);
            // 严格同心的黑胶外圈 + 圆形封面（像素对齐 + 2× AA 同心黑胶环叠盖，绝不偏心）
            ApFill(cr, cs * 0.5f, new Color(0.09f, 0.09f, 0.11f, 1f));
            Texture2D cov = s != null ? NsDiscCover(s) : null;
            if (cov != null)
                GUI.DrawTexture(new Rect(cr.x + 3f, cr.y + 3f, cs - 6f, cs - 6f), cov, ScaleMode.StretchToFill, true);
            VoiceEnsureUiIcons();
            if (voiceRingTex != null)
            {
                Color prevC = GUI.color;
                GUI.color = new Color(0.09f, 0.09f, 0.11f, 1f);
                GUI.DrawTexture(cr, voiceRingTex, ScaleMode.ScaleToFit);
                GUI.color = prevC;
            }

            nT14.normal.textColor = miniInk;
            // 右边要给「队列图标 + 播放按钮」留出 92px，不然歌名会压在图标上
            GUI.Label(new Rect(cr.x + cs + 10f, y + (h - 20f) * 0.5f, pw - cs - 110f, 20f),
                s != null ? s.name + "  -  " + s.artist : "点一首歌开始", nT14);

            // 队列入口（统一使用高清 Lucide 矢量图标）
            Rect qb = new Rect(px + pw - 80f, y + (h - 30f) * 0.5f, 30f, 30f);
            IcDraw(new Rect(qb.x + 6f, qb.y + 6f, 18f, 18f), "list-music", new Color(miniInk.r, miniInk.g, miniInk.b, 0.78f));
            if (GUI.Button(qb, GUIContent.none, GUIStyle.none))
            {
                Logger.LogInfo("[QUEUE] mini-bar open, songs=" + muSongs.Count);
                nsQueueOpen = true;
            }

            // 播放/暂停圆钮（柔和灰底 + 矢量图标）
            Rect pb = new Rect(px + pw - 42f, y + (h - 32f) * 0.5f, 32f, 32f);
            ApFill(pb, 16f, new Color(0.10f, 0.11f, 0.13f, 0.08f));
            IcDraw(new Rect(pb.x + (muPlaying ? 8f : 9f), pb.y + 8f, 16f, 16f),
                muPlaying ? "pause" : "play", miniInk);
            if (GUI.Button(pb, GUIContent.none, GUIStyle.none)) MuToggle();

            // 左半边点开播放页（右侧只剩真正能用的播放/暂停圆钮）
            if (GUI.Button(new Rect(px, y, pw - 92f, h), GUIContent.none, GUIStyle.none)) nsPlayer = true;
        }

        // ================= 底部 tab =================
        private void DrawNsTabs(float px, float y, float pw, float h)
        {
            // tab bar 属于导航层：真毛玻璃（采样底下壁纸 + vibrancy + 顶部高光 + 细描边）
            Rect tb = new Rect(px - 6f, y, pw + 12f, h);
            Color tbOld = GUI.color;
            GUI.color = Color.white;
            DrawGlass("tabs", tb, bgWallMusic, h * 0.5f, NsBg());
            GUI.color = tbOld;

            string[] t = { "首页", "搜索", "歌单", "我的" };
            float cw = pw / 4f;
            // tab bar 是玻璃，底下可能是任意壁纸：文字色按壁纸明暗给，别用主题色（日间主题下会变黑字黑底）。
            // 纯色底时 bgWallMusic 为空，不能再沿用上一张壁纸记下的明暗，
            // 否则日间纯色页会白字压白底、四个 tab 全看不见。
            bool darkGlass = (bgWallMusic != null) ? (bgIsDarkMusic || darkMode) : darkMode;
            Color onInk = darkGlass ? new Color(1f, 1f, 1f, 0.96f) : NsInk();
            Color offInk = darkGlass ? new Color(1f, 1f, 1f, 0.58f) : NsSub();
            for (int i = 0; i < 4; i++)
            {
                Rect r = new Rect(px + i * cw, y, cw, h);
                bool on = (nsTab == i);
                nTabOn.normal.textColor = onInk;
                nTabOff.normal.textColor = offInk;
                GUI.Label(r, t[i], on ? nTabOn : nTabOff);
                if (!on && GUI.Button(r, GUIContent.none, GUIStyle.none))
                {
                    nsTab = i;
                    if (i == 1) nsWantFocus = true;
                    if (i == 2 && muLists.Count == 0) MuLoadPlaylists();
                }
            }
        }

        // ================= 播放页 =================
        // ================= 播放页（只留真实元素，唱针/装饰全删） =================
        private void DrawNsPlayer(float top)
        {
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            float fullTop = PanelRect.y;
            float fullBottom = PanelRect.y + H;

            // 纯色或自定义背景，铺满整块（顶部灵动岛与状态栏由外壳 DrawChrome 统一绘制，避免双层重影）
            GUI.color = Color.white;
            Rect nsPlayerBg = new Rect(PanelRect.x, fullTop, PW, H);
            if (!DrawMusicBackground(nsPlayerBg, NsPlayer, "player")) GUI.DrawTexture(nsPlayerBg, NsPlayerFlat());

            Song s = (muIdx >= 0 && muIdx < muSongs.Count) ? muSongs[muIdx] : null;

            // 顶部只留返回。音质标签挪到歌名旁边，别孤零零悬在状态栏下面
            float y = fullTop + 42f;
            Color w85 = new Color(1f, 1f, 1f, 0.85f);
            HiIconDraw(3, new Rect(px + 1f, y + 5f, 22f, 22f), w85);
            if (GUI.Button(new Rect(px, y, 32f, 32f), GUIContent.none, GUIStyle.none)) nsPlayer = false;

            // 右上角：桌面歌词开关「词」+ 页内歌词切换按钮
            Rect dlBtn = new Rect(px + pw - 68f, y + 3f, 28f, 26f);
            ApFill(dlBtn, 13f, DeskLyricOn ? new Color(NsRed.r, NsRed.g, NsRed.b, 0.28f) : new Color(1f, 1f, 1f, 0.10f));
            GUI.Label(dlBtn, "词", St(12, DeskLyricOn ? NsRed : new Color(1f, 1f, 1f, 0.80f), TextAnchor.MiddleCenter, true));
            if (GUI.Button(dlBtn, GUIContent.none, GUIStyle.none))
            {
                InitDeskLyricCfg();
                cfgDeskLyricOn.Value = !cfgDeskLyricOn.Value;
                if (cfgDeskLyricOn.Value) cfgDeskLyricLocked.Value = false;
                try { Config.Save(); } catch { }
            }

            // 歌词入口：干净的半透明圆钮 + 高清 Lucide 矢量图标（激活时柔亮高亮）
            Rect lyR = new Rect(px + pw - 32f, y, 32f, 32f);
            if (nsLyric) ApFill(lyR, 16f, new Color(1f, 1f, 1f, 0.14f));
            IcDraw(new Rect(lyR.x + 7f, lyR.y + 7f, 18f, 18f), "audio-lines", nsLyric ? Color.white : new Color(1f, 1f, 1f, 0.72f));
            if (GUI.Button(lyR, GUIContent.none, GUIStyle.none)) nsLyric = !nsLyric;

            // ===== 从下往上排，元素互不重叠 =====
            float volY = fullBottom - 34f;        // 底部 Apple Music 风格音量滑条
            float ctrlY = volY - 68f;             // 播放控制栏
            float progY = ctrlY - 54f;            // 进度条 + 时间
            float infoY = progY - 78f;            // 歌名 / 歌手

            // 唱片区吃掉中间所有空间
            float areaTop = y + 40f;
            float areaH = infoY - areaTop - 14f;
            if (areaH < 90f) areaH = 90f;
            float d = Mathf.Min(pw * 0.78f, areaH);
            if (d < 90f) d = 90f;
            float dx = px + (pw - d) / 2f;
            float dy = areaTop + (areaH - d) / 2f;
            Rect disc = new Rect(dx, dy, d, d);

            if (nsLyric) DrawNsLyric(px, areaTop, pw, areaH);
            else
            {
            // 黑胶 + 圆形封面（仅在播放页完全就位、无 BeginGroup 滑动偏移时旋转，彻底杜绝滑入/滑出时唱片公转偏移）
            Texture2D cov = s != null ? NsDiscCover(s) : null;
            Matrix4x4 old = GUI.matrix;
            if (playerT >= 0.995f)
            {
                Vector3 pivot3 = GUI.matrix.MultiplyPoint3x4(new Vector3(dx + d / 2f, dy + d / 2f, 0f));
                GUIUtility.RotateAroundPivot(muAngle, new Vector2(pivot3.x, pivot3.y));
            }
            GUI.DrawTexture(disc, nsVinyl, ScaleMode.ScaleToFit, true);
            float cd = d * 0.52f;
            Rect cr = new Rect(dx + (d - cd) / 2f, dy + (d - cd) / 2f, cd, cd);
            if (cov != null) GUI.DrawTexture(cr, cov, ScaleMode.ScaleAndCrop, true);
            else
            {
                GUI.color = new Color(0.36f, 0.13f, 0.13f, 1f);
                GUI.DrawTexture(cr, tCircleW);
                GUI.color = Color.white;
            }
            GUI.matrix = old;
            }   // end 唱片分支

            // 整块中间区域点一下也能在唱片 / 歌词之间来回切（跟右上角按钮同一状态）。
            // 下层列表已经被关掉，这次它真的能收到事件了。
            if (GUI.Button(new Rect(px, areaTop, pw, areaH), GUIContent.none, GUIStyle.none))
                nsLyric = !nsLyric;

            // 歌名 / 歌手 / 真实 VIP 标；右侧：真实红心喜欢 + 收藏到歌单（+）+ 音质标签
            if (NcmLogged) NcmEnsureLikedLoaded();
            bool canLike = (s != null && !s.isQq && NcmLogged);
            bool liked = canLike && ncmLikedIds.Contains(s.id);
            float rightReserve = canLike ? 142f : 76f;
            GUI.Label(new Rect(px, infoY, pw - rightReserve, 28f), s != null ? s.name : "没有播放", nW20);
            if (s != null && (s.fee == 1 || s.fee == 4))
            {
                float nw = nW20.CalcSize(new GUIContent(s.name)).x;
                if (nw < pw - rightReserve - 36f)
                    DrawTag(new Rect(px + nw + 8f, infoY + 6f, 27f, 15f), "VIP", NsRed);
            }
            if (canLike)
            {
                Rect heartR = new Rect(px + pw - 132f, infoY - 1f, 30f, 30f);
                if (liked) ApFill(heartR, 15f, new Color(0.96f, 0.24f, 0.32f, 0.16f));
                IcDraw(new Rect(heartR.x + 6f, heartR.y + 6f, 18f, 18f), "heart",
                    liked ? new Color(0.98f, 0.25f, 0.34f, 1f) : new Color(1f, 1f, 1f, 0.72f));
                if (GUI.Button(heartR, GUIContent.none, GUIStyle.none)) NcmToggleLikeSong(s);

                Rect addPlR = new Rect(px + pw - 98f, infoY - 1f, 30f, 30f);
                if (nsAddPlOpen) ApFill(addPlR, 15f, new Color(1f, 1f, 1f, 0.14f));
                IcDraw(new Rect(addPlR.x + 6f, addPlR.y + 6f, 18f, 18f), "plus", new Color(1f, 1f, 1f, 0.80f));
                if (GUI.Button(addPlR, GUIContent.none, GUIStyle.none))
                {
                    nsAddPlOpen = !nsAddPlOpen;
                    if (nsAddPlOpen && muLists.Count == 0) MuLoadPlaylists();
                }
            }
            bool hi = (MuAccountVip > 0);
            Rect qTag = new Rect(px + pw - 62f, infoY + 5f, 62f, 18f);
            Color qOld = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, 0.12f);
            GUI.DrawTexture(qTag, NsPillTex(qTag.width, qTag.height));
            GUI.color = qOld;
            Color qc = nW10.normal.textColor;
            nW10.normal.textColor = new Color(1f, 1f, 1f, 0.88f);
            GUI.Label(qTag, hi ? "320K" : "标准", nW10);
            nW10.normal.textColor = qc;
            GUI.Label(new Rect(px, infoY + 32f, pw - 20f, 20f), s != null ? s.artist : "", nW13);

            if (!nsAddPlOpen)
            {
            // 进度：3px 柔和圆角轨道 + 10px 精准居中圆点
            bool has = muClip != null;
            float prog = 0f;
            if (has && muClip.length > 0.01f) prog = Mathf.Clamp01(muSrc.time / muClip.length);
            Rect track = new Rect(px, progY, pw, 3f);
            ApFill(track, 1.5f, new Color(1f, 1f, 1f, 0.22f));
            if (prog > 0.002f)
                ApFill(new Rect(track.x, track.y, Mathf.Max(3f, track.width * prog), track.height), 1.5f, Color.white);
            ApFill(new Rect(track.x + track.width * prog - 5f, progY - 3.5f, 10f, 10f), 5f, Color.white);
            if (GUI.Button(new Rect(px, progY - 10f, pw, 22f), GUIContent.none, GUIStyle.none))
                NsSeek(Event.current.mousePosition.x, px, pw);
            GUI.Label(new Rect(px, progY + 8f, 60f, 16f), MuMmSs(has ? (int)(muSrc.time * 1000f) : 0), nW10);
            GUI.Label(new Rect(px + pw - 60f, progY + 8f, 60f, 16f),
                MuMmSs(has ? (int)(muClip.length * 1000f) : (s != null ? s.durMs : 0)), nW10);

            // 底部控制栏：全套高清 Lucide 矢量图标 + 中央纯白圆形播放主按钮（与歌词页现代极简风完全统一）
            float cell = pw / 5f;
            float rowH = 56f;
            float ry = ctrlY - 6f;
            Color subIc = new Color(1f, 1f, 1f, 0.70f);
            Color mainIc = new Color(1f, 1f, 1f, 0.94f);
            Color darkIc = new Color(0.11f, 0.12f, 0.15f, 1f);

            // 1) 播放模式（0 列表循环 / 1 单曲循环带「1」角标 / 2 随机播放）
            Rect modeR = new Rect(px, ry, cell, rowH);
            string modeIcon = (muMode == 2) ? "shuffle" : "repeat";
            Color modeCol = (muMode == 0) ? subIc : Color.white;
            float mx = px + (cell - 20f) * 0.5f;
            float my = ry + (rowH - 20f) * 0.5f;
            IcDraw(new Rect(mx, my, 20f, 20f), modeIcon, modeCol);
            if (muMode == 1)
            {
                Rect b1 = new Rect(mx + 12f, my - 3f, 12f, 12f);
                ApFill(b1, 6f, NsRed);
                GUI.Label(b1, "1", St(8, Color.white, TextAnchor.MiddleCenter, true));
            }
            if (GUI.Button(modeR, GUIContent.none, GUIStyle.none)) MuCycleMode();

            // 2) 上一首
            Rect pr = new Rect(px + cell, ry, cell, rowH);
            IcDraw(new Rect(px + cell + (cell - 24f) * 0.5f, ry + (rowH - 24f) * 0.5f, 24f, 24f), "skip-back", mainIc);
            if (GUI.Button(pr, GUIContent.none, GUIStyle.none)) MuStep(-1);

            // 3) 中央主播放/暂停纯白圆形按钮（54x54）
            float playD = 54f;
            Rect playCircle = new Rect(px + cell * 2f + (cell - playD) * 0.5f, ry + (rowH - playD) * 0.5f, playD, playD);
            ApFill(playCircle, playD * 0.5f, Color.white);
            IcDraw(new Rect(playCircle.x + (muPlaying ? 15f : 16.5f), playCircle.y + 15f, 24f, 24f),
                muPlaying ? "pause" : "play", darkIc);
            if (GUI.Button(new Rect(px + cell * 2f, ry, cell, rowH), GUIContent.none, GUIStyle.none)) MuToggle();

            // 4) 下一首
            Rect nr = new Rect(px + cell * 3f, ry, cell, rowH);
            IcDraw(new Rect(px + cell * 3f + (cell - 24f) * 0.5f, ry + (rowH - 24f) * 0.5f, 24f, 24f), "skip-forward", mainIc);
            if (GUI.Button(nr, GUIContent.none, GUIStyle.none)) MuStep(1);

            // 5) 播放队列
            Rect qR = new Rect(px + cell * 4f - 6f, ry - 8f, cell + 12f, rowH + 16f);
            IcDraw(new Rect(px + cell * 4f + (cell - 20f) * 0.5f, ry + (rowH - 20f) * 0.5f, 20f, 20f), "list-music", subIc);
            if (GUI.Button(qR, GUIContent.none, GUIStyle.none))
            {
                Logger.LogInfo("[QUEUE] player button hit, songs=" + muSongs.Count);
                nsQueueOpen = true;
            }

            if (!string.IsNullOrEmpty(muStatus))
                GUI.Label(new Rect(px, ctrlY - 22f, pw, 16f), muStatus, nW10);

            // 6) 底部音量滑条（点击静音/恢复 + 点按或拖动实时调节音量，松手落盘保存）
            Rect muteR = new Rect(px, volY - 10f, 24f, 22f);
            IcDraw(new Rect(muteR.x + 2f, muteR.y + 3f, 16f, 16f),
                muVol <= 0.005f ? "volume-x" : "volume-2", new Color(1f, 1f, 1f, 0.78f));
            if (GUI.Button(muteR, GUIContent.none, GUIStyle.none))
            {
                if (muVol > 0.005f) { nsVolBeforeMute = muVol; MuSetVolume(0f); }
                else MuSetVolume(nsVolBeforeMute > 0.05f ? nsVolBeforeMute : 0.78f);
            }
            float vTrackX = px + 28f;
            float vTrackW = pw - 66f;
            Rect vTrack = new Rect(vTrackX, volY - 1.5f, vTrackW, 3.5f);
            ApFill(vTrack, 1.75f, new Color(1f, 1f, 1f, 0.22f));
            if (muVol > 0.002f)
                ApFill(new Rect(vTrack.x, vTrack.y, Mathf.Max(3.5f, vTrack.width * muVol), vTrack.height), 1.75f, new Color(1f, 1f, 1f, 0.92f));
            ApFill(new Rect(vTrack.x + vTrack.width * muVol - 5f, volY - 5f, 10f, 10f), 5f, Color.white);
            Rect vHit = new Rect(vTrackX - 4f, volY - 11f, vTrackW + 8f, 22f);
            Event vev = Event.current;
            if (vev.type == EventType.MouseDown && vev.button == 0 && vHit.Contains(vev.mousePosition))
            {
                nsVolDragging = true;
                float nv = Mathf.Clamp01((vev.mousePosition.x - vTrackX) / vTrackW);
                muVol = nv;
                if (muSrc != null) muSrc.volume = muVol;
                vev.Use();
            }
            else if (vev.type == EventType.MouseDrag && nsVolDragging)
            {
                float nv = Mathf.Clamp01((vev.mousePosition.x - vTrackX) / vTrackW);
                muVol = nv;
                if (muSrc != null) muSrc.volume = muVol;
                vev.Use();
            }
            else if (vev.type == EventType.MouseUp && nsVolDragging)
            {
                nsVolDragging = false;
                MuSetVolume(muVol);
                vev.Use();
            }
            GUI.Label(new Rect(px + pw - 34f, volY - 9f, 34f, 18f),
                Mathf.RoundToInt(muVol * 100f) + "%", St(10, new Color(1f, 1f, 1f, 0.65f), TextAnchor.MiddleRight, false));
            }

            if (nsAddPlOpen) DrawNsAddPlaylistSheet(px, pw, fullBottom, s);
        }

        private bool nsVolDragging = false;
        private float nsVolBeforeMute = 0.78f;

        // ================= 收藏到自建歌单弹窗 =================
        private bool nsAddPlOpen = false;
        private Vector2 nsAddPlScroll = Vector2.zero;

        private void DrawNsAddPlaylistSheet(float px, float pw, float fullBottom, Song s)
        {
            if (s == null) { nsAddPlOpen = false; return; }
            float sh = 270f;
            float sy = fullBottom - sh - 22f;
            Rect box = new Rect(px, sy, pw, sh);
            ApFill(new Rect(box.x - 1f, box.y - 1f, box.width + 2f, box.height + 2f), 17f, new Color(1f, 1f, 1f, 0.14f));
            ApFill(box, 16f, new Color(0.12f, 0.13f, 0.17f, 0.98f));

            GUI.Label(new Rect(box.x + 14f, box.y + 10f, box.width - 54f, 22f),
                "收藏到歌单", St(14, Color.white, TextAnchor.MiddleLeft, true));
            Rect clR = new Rect(box.xMax - 32f, box.y + 9f, 24f, 24f);
            IcDraw(new Rect(clR.x + 5f, clR.y + 5f, 14f, 14f), "x", new Color(1f, 1f, 1f, 0.72f));
            if (GUI.Button(clR, GUIContent.none, GUIStyle.none)) { nsAddPlOpen = false; return; }

            // 优先筛选自己创建的歌单（网易云只允许往自建歌单加歌）
            List<Playlist> own = new List<Playlist>();
            for (int i = 0; i < muLists.Count; i++) if (muLists[i].mine) own.Add(muLists[i]);
            if (own.Count == 0) own.AddRange(muLists);

            Rect sv = new Rect(box.x + 8f, box.y + 38f, box.width - 16f, sh - 46f);
            if (own.Count == 0)
            {
                GUI.Label(new Rect(sv.x + 8f, sv.y + 20f, sv.width - 16f, 24f),
                    muListBusy ? "正在加载歌单…" : "没有可用的自建歌单", St(12, new Color(1f, 1f, 1f, 0.55f), TextAnchor.MiddleLeft, false));
                return;
            }

            float rowH = 48f;
            float svH = own.Count * rowH + 4f;
            nsAddPlScroll = DragScroll("nsaddpl", sv, nsAddPlScroll, svH);
            nsAddPlScroll = GUI.BeginScrollView(sv, nsAddPlScroll, new Rect(0f, 0f, sv.width, svH),
                false, false, GUIStyle.none, GUIStyle.none);
            for (int i = 0; i < own.Count; i++)
            {
                Playlist pl = own[i];
                Rect row = new Rect(0f, i * rowH, sv.width, rowH);
                Rect cr = new Rect(6f, row.y + 6f, 36f, 36f);
                Texture2D ct = MuCoverUrl(pl.picUrl);
                if (ct != null) GUI.DrawTexture(cr, ct, ScaleMode.ScaleAndCrop);
                else
                {
                    ApFill(cr, 7f, new Color(1f, 1f, 1f, 0.10f));
                    IcDraw(new Rect(cr.x + 9f, cr.y + 9f, 18f, 18f), "list-music", new Color(1f, 1f, 1f, 0.65f));
                }
                GUI.Label(new Rect(cr.xMax + 10f, row.y + 7f, sv.width - 64f, 18f),
                    WxClip(pl.name, 16), St(12, Color.white, TextAnchor.MiddleLeft, true));
                GUI.Label(new Rect(cr.xMax + 10f, row.y + 25f, sv.width - 64f, 15f),
                    pl.count + " 首", St(10, new Color(1f, 1f, 1f, 0.55f), TextAnchor.MiddleLeft, false));

                if (GUI.Button(row, GUIContent.none, GUIStyle.none))
                {
                    NcmAddToPlaylist(pl, s);
                    nsAddPlOpen = false;
                    break;
                }
            }
            GUI.EndScrollView();
        }

        // ================= 歌词页（点唱片切过来） =================
        private bool nsLyric = false;
        private GUIStyle nsLyOn, nsLyOff;

        private void DrawNsLyric(float px, float top, float pw, float h)
        {
            if (nsLyOn == null)
            {
                nsLyOn = MakeStyle(15, Color.white, FontStyle.Bold, TextClipping.Clip);
                nsLyOn.alignment = TextAnchor.MiddleCenter; nsLyOn.wordWrap = true;
                nsLyOff = MakeStyle(12, new Color(1f, 1f, 1f, 0.45f), FontStyle.Normal, TextClipping.Clip);
                nsLyOff.alignment = TextAnchor.MiddleCenter; nsLyOff.wordWrap = true;
            }
            if (muLyric.Count == 0)
            {
                GUI.Label(new Rect(px, top + h / 2f - 12f, pw, 24f), "暂无歌词", nsLyOff);
                return;
            }
            float curT = (muClip != null && muSrc != null) ? muSrc.time : 0f;
            int cur = 0;
            for (int i = 0; i < muLyric.Count; i++)
                if (muLyric[i].t <= curT + 0.3f) cur = i;

            float lineH = 34f, center = top + h / 2f;
            for (int k = -3; k <= 3; k++)
            {
                int i = cur + k;
                if (i < 0 || i >= muLyric.Count) continue;
                float yy = center + k * lineH - lineH / 2f;
                nsLyOff.normal.textColor = new Color(1f, 1f, 1f,
                    Mathf.Clamp01(0.46f - Mathf.Abs(k) * 0.10f));
                GUI.Label(new Rect(px + 6f, yy, pw - 12f, lineH), muLyric[i].s,
                    k == 0 ? nsLyOn : nsLyOff);
            }
        }

        // ================= 播放控制图标 =================
        // 0 列表循环 / 1 单曲循环（环里一个 1）/ 2 随机（交叉箭头）/ 3 播放队列
        // 全部用距离场画，白色，按当前缩放生成一次缓存起来。不是贴图素材，也不写死分辨率。
        private readonly Dictionary<string, Texture2D> nsIconCache = new Dictionary<string, Texture2D>();

        private static float ISeg(float u, float v, float ax, float ay, float bx, float by, float w)
        {
            float dx = bx - ax, dy = by - ay;
            float t = Mathf.Clamp01(((u - ax) * dx + (v - ay) * dy) / Mathf.Max(0.0001f, dx * dx + dy * dy));
            float px = ax + t * dx, py = ay + t * dy;
            return Mathf.Sqrt((u - px) * (u - px) + (v - py) * (v - py)) - w;
        }

        private static float IEdge(float ax, float ay, float bx, float by, float u, float v)
        {
            float ex = bx - ax, ey = by - ay;
            return (ex * (v - ay) - ey * (u - ax)) / Mathf.Max(0.0001f, Mathf.Sqrt(ex * ex + ey * ey));
        }

        private static float ITri(float u, float v, float ax, float ay, float bx, float by, float cx, float cy)
        {
            float cross = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
            if (cross < 0f) { float t = bx; bx = cx; cx = t; t = by; by = cy; cy = t; }
            return Mathf.Max(-IEdge(ax, ay, bx, by, u, v),
                Mathf.Max(-IEdge(bx, by, cx, cy, u, v), -IEdge(cx, cy, ax, ay, u, v)));
        }

        private Texture2D NsIcon(int kind)
        {
            string key = kind + "@" + ((int)(sc * 100f));
            Texture2D t;
            if (nsIconCache.TryGetValue(key, out t) && t != null) return t;
            int n = Mathf.Clamp((int)(44f * sc), 32, 96);
            float f = 2.4f / n;
            Color32[] px = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float u = ((x + 0.5f) / n - 0.5f) * 2f;
                    float v = ((y + 0.5f) / n - 0.5f) * 2f;
                    float d = 10f;
                    if (kind == 0 || kind == 1)
                    {
                        // 圆角矩形环：上下两条横线 + 左右短竖线，两端各一个箭头
                        d = Mathf.Min(d, ISeg(u, v, -0.52f, 0.40f, 0.52f, 0.40f, 0.105f));
                        d = Mathf.Min(d, ISeg(u, v, -0.52f, -0.40f, 0.52f, -0.40f, 0.105f));
                        d = Mathf.Min(d, ISeg(u, v, -0.60f, 0.30f, -0.60f, -0.30f, 0.105f));
                        d = Mathf.Min(d, ISeg(u, v, 0.60f, 0.30f, 0.60f, -0.30f, 0.105f));
                        d = Mathf.Min(d, ITri(u, v, 0.76f, 0.40f, 0.40f, 0.66f, 0.40f, 0.14f));
                        d = Mathf.Min(d, ITri(u, v, -0.76f, -0.40f, -0.40f, -0.66f, -0.40f, -0.14f));
                        if (kind == 1)
                        {
                            // 环中间一个 "1"
                            d = Mathf.Min(d, ISeg(u, v, 0.02f, -0.20f, 0.02f, 0.22f, 0.075f));
                            d = Mathf.Min(d, ISeg(u, v, -0.10f, 0.10f, 0.02f, 0.22f, 0.070f));
                            d = Mathf.Min(d, ISeg(u, v, -0.11f, -0.20f, 0.15f, -0.20f, 0.070f));
                        }
                    }
                    else if (kind == 2)
                    {
                        // 随机：两条交叉箭头
                        d = Mathf.Min(d, ISeg(u, v, -0.68f, -0.42f, 0.38f, 0.40f, 0.105f));
                        d = Mathf.Min(d, ISeg(u, v, -0.68f, 0.42f, 0.38f, -0.40f, 0.105f));
                        d = Mathf.Min(d, ITri(u, v, 0.76f, 0.42f, 0.40f, 0.68f, 0.40f, 0.16f));
                        d = Mathf.Min(d, ITri(u, v, 0.76f, -0.42f, 0.40f, -0.68f, 0.40f, -0.16f));
                    }
                    else if (kind == 3)
                    {
                        // 队列：三条横线 + 右下角一个播放三角
                        d = Mathf.Min(d, ISeg(u, v, -0.66f, 0.44f, 0.66f, 0.44f, 0.100f));
                        d = Mathf.Min(d, ISeg(u, v, -0.66f, 0.00f, 0.66f, 0.00f, 0.100f));
                        d = Mathf.Min(d, ISeg(u, v, -0.66f, -0.44f, 0.18f, -0.44f, 0.100f));
                        d = Mathf.Min(d, ITri(u, v, 0.76f, -0.44f, 0.28f, -0.72f, 0.28f, -0.16f));
                    }
                    else
                    {
                        // 歌词：一个对话气泡 + 里面两句长短不一的词（和队列图标区分开）
                        d = Mathf.Min(d, ISeg(u, v, -0.58f, 0.50f, 0.58f, 0.50f, 0.090f));
                        d = Mathf.Min(d, ISeg(u, v, -0.58f, -0.50f, 0.58f, -0.50f, 0.090f));
                        d = Mathf.Min(d, ISeg(u, v, -0.62f, 0.40f, -0.62f, -0.40f, 0.090f));
                        d = Mathf.Min(d, ISeg(u, v, 0.62f, 0.40f, 0.62f, -0.40f, 0.090f));
                        d = Mathf.Min(d, ISeg(u, v, -0.34f, 0.16f, 0.34f, 0.16f, 0.075f));
                        d = Mathf.Min(d, ISeg(u, v, -0.34f, -0.18f, 0.16f, -0.18f, 0.075f));
                        // 左下小尾巴
                        d = Mathf.Min(d, ISeg(u, v, -0.40f, -0.48f, -0.22f, -0.72f, 0.080f));
                        d = Mathf.Min(d, ISeg(u, v, -0.22f, -0.72f, -0.02f, -0.50f, 0.080f));
                    }
                    float a = Mathf.Clamp01(0.5f - d / f);
                    px[y * n + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            t = new Texture2D(n, n, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            t.SetPixels32(px);
            t.Apply(false, false);
            nsIconCache[key] = t;
            return t;
        }

        // ================= 游戏画面悬浮桌面歌词（关掉手机也能看，自由拖动/锁定穿透/完整自定义） =================
        private BepInEx.Configuration.ConfigEntry<bool> cfgDeskLyricOn;
        private BepInEx.Configuration.ConfigEntry<float> cfgDeskLyricX;
        private BepInEx.Configuration.ConfigEntry<float> cfgDeskLyricY;
        private BepInEx.Configuration.ConfigEntry<bool> cfgDeskLyricLocked;
        private BepInEx.Configuration.ConfigEntry<int> cfgDeskLyricSize;     // 旧版离散档位（保留兼容）
        private BepInEx.Configuration.ConfigEntry<int> cfgDeskLyricFontSize; // 自由滑块字号：14 ~ 80 px
        private BepInEx.Configuration.ConfigEntry<bool> cfgDeskLyricBold;    // 标准 / 加粗
        private BepInEx.Configuration.ConfigEntry<bool> cfgDeskLyricOutline; // 有描边 / 无描边
        private BepInEx.Configuration.ConfigEntry<bool> cfgDeskLyricTwoLine; // 单行 / 双行
        private BepInEx.Configuration.ConfigEntry<bool> cfgDeskLyricVertical; // 横排 / 竖排
        private BepInEx.Configuration.ConfigEntry<int> cfgDeskLyricAlign;    // 0 左 / 1 中 / 2 右
        private BepInEx.Configuration.ConfigEntry<int> cfgDeskLyricColor;    // 旧版预设索引（保留兼容）
        private BepInEx.Configuration.ConfigEntry<string> cfgDeskLyricColorHex;   // 自定义文字 RGB 颜色 (#RRGGBB)
        private BepInEx.Configuration.ConfigEntry<string> cfgDeskLyricOutlineHex; // 自定义描边 RGB 颜色 (#RRGGBB)
        private bool deskLyricDragging = false;
        private Vector2 deskLyricDragOff = Vector2.zero;
        private bool deskLyricSetOpen = false;
        private Vector2 deskLyricSetScroll = Vector2.zero;
        private Texture2D deskLockTex = null;
        private Texture2D deskSwatchRingTex = null;
        private Texture2D deskSwatchDotTex = null;
        private Texture2D deskHueTex = null;
        private Texture2D deskSvTex = null;
        private float deskSvCachedHue = -1f;
        private int deskColorTab = 0; // 0 = 文字颜色, 1 = 描边颜色
        private float deskPickH = 0f, deskPickS = 0f, deskPickV = 1f;
        private int deskPickInitTab = -1;
        private bool deskDragSv = false, deskDragHue = false, deskDragFz = false;

        private void InitDeskLyricCfg()
        {
            if (cfgDeskLyricOn == null)
                cfgDeskLyricOn = Config.Bind("Music", "DesktopLyricOn", false, "在游戏画面显示悬浮桌面歌词（关闭手机也能看）");
            if (cfgDeskLyricX == null)
                cfgDeskLyricX = Config.Bind("Music", "DesktopLyricX", 0.50f, "桌面歌词横向位置（0~1 屏幕比例）");
            if (cfgDeskLyricY == null)
                cfgDeskLyricY = Config.Bind("Music", "DesktopLyricY", 0.84f, "桌面歌词纵向位置（0~1 屏幕比例）");
            if (cfgDeskLyricLocked == null)
                cfgDeskLyricLocked = Config.Bind("Music", "DesktopLyricLocked", false, "锁定桌面歌词位置（锁定后鼠标完全穿透游戏）");
            if (cfgDeskLyricSize == null)
                cfgDeskLyricSize = Config.Bind("Music", "DesktopLyricSize", 1, "旧版桌面歌词字号档位");
            if (cfgDeskLyricFontSize == null)
                cfgDeskLyricFontSize = Config.Bind("Music", "DesktopLyricFontSize", 24, "桌面歌词字号（14~80 px，滑块自由调节）");
            if (cfgDeskLyricBold == null)
                cfgDeskLyricBold = Config.Bind("Music", "DesktopLyricBold", true, "桌面歌词加粗");
            if (cfgDeskLyricOutline == null)
                cfgDeskLyricOutline = Config.Bind("Music", "DesktopLyricOutline", true, "桌面歌词描边阴影");
            if (cfgDeskLyricTwoLine == null)
                cfgDeskLyricTwoLine = Config.Bind("Music", "DesktopLyricTwoLine", true, "桌面歌词双行显示（关=单行）");
            if (cfgDeskLyricVertical == null)
                cfgDeskLyricVertical = Config.Bind("Music", "DesktopLyricVertical", false, "桌面歌词竖排显示");
            if (cfgDeskLyricAlign == null)
                cfgDeskLyricAlign = Config.Bind("Music", "DesktopLyricAlign", 1, "桌面歌词对齐：0 居左 / 1 居中 / 2 居右");
            if (cfgDeskLyricColor == null)
                cfgDeskLyricColor = Config.Bind("Music", "DesktopLyricColor", 0, "旧版桌面歌词配色索引");
            if (cfgDeskLyricColorHex == null)
                cfgDeskLyricColorHex = Config.Bind("Music", "DesktopLyricColorHex", "#FFFFFF", "桌面歌词文字颜色 (#RRGGBB)");
            if (cfgDeskLyricOutlineHex == null)
                cfgDeskLyricOutlineHex = Config.Bind("Music", "DesktopLyricOutlineHex", "#000000", "桌面歌词描边颜色 (#RRGGBB)");
        }

        private bool DeskLyricOn { get { InitDeskLyricCfg(); return cfgDeskLyricOn.Value; } }
        private bool DeskLyricLocked { get { InitDeskLyricCfg(); return cfgDeskLyricLocked.Value; } }

        // 32×32 高清 SDF 挂锁矢量图标（与 Lucide 线条粗细完全一致）
        private Texture2D GetDeskLockTex()
        {
            if (deskLockTex != null) return deskLockTex;
            const int N = 32;
            Texture2D t = new Texture2D(N, N, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[N * N];
            float aa = 2.4f / N;
            for (int y = 0; y < N; y++)
            {
                for (int x = 0; x < N; x++)
                {
                    float u = ((x + 0.5f) / N - 0.5f) * 2f;
                    float v = ((y + 0.5f) / N - 0.5f) * 2f; // Unity Texture2D y=0 在底部
                    // 下半圆角矩形锁身 (v in [-0.72, 0.06], u in [-0.54, 0.54])
                    float bx = Mathf.Abs(u) - 0.42f;
                    float by = Mathf.Abs(v + 0.33f) - 0.27f;
                    float bodyOut = Mathf.Sqrt(Mathf.Max(bx, 0f) * Mathf.Max(bx, 0f) + Mathf.Max(by, 0f) * Mathf.Max(by, 0f))
                                  + Mathf.Min(Mathf.Max(bx, by), 0f) - 0.12f;
                    float bodyRing = Mathf.Abs(bodyOut) - 0.065f;
                    // 上半挂锁圆弧 U 形锁梁 (圆心 (0, 0.24), 半径 0.30, v >= 0.06)
                    float dShackle = 10f;
                    if (v >= 0.24f)
                    {
                        float r = Mathf.Sqrt(u * u + (v - 0.24f) * (v - 0.24f));
                        dShackle = Mathf.Abs(r - 0.30f) - 0.065f;
                    }
                    else if (v >= 0.02f)
                    {
                        dShackle = Mathf.Min(Mathf.Abs(u - 0.30f), Mathf.Abs(u + 0.30f)) - 0.065f;
                    }
                    // 中央锁孔小点
                    float dot = Mathf.Sqrt(u * u + (v + 0.33f) * (v + 0.33f)) - 0.085f;
                    float d = Mathf.Min(Mathf.Min(bodyRing, dShackle), dot);
                    float a = Mathf.Clamp01(0.5f - d / aa);
                    px[y * N + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            }
            t.SetPixels32(px);
            t.Apply(false, false);
            deskLockTex = t;
            return t;
        }

        private static Color ParseHexColor(string hex, Color fallback)
        {
            if (string.IsNullOrEmpty(hex)) return fallback;
            string s = hex.Trim();
            if (s.StartsWith("#")) s = s.Substring(1);
            if (s.Length != 6) return fallback;
            try
            {
                int r = System.Convert.ToInt32(s.Substring(0, 2), 16);
                int g = System.Convert.ToInt32(s.Substring(2, 2), 16);
                int b = System.Convert.ToInt32(s.Substring(4, 2), 16);
                return new Color(r / 255f, g / 255f, b / 255f, 1f);
            }
            catch { return fallback; }
        }

        private static string ColorToHex(Color c)
        {
            int r = Mathf.Clamp(Mathf.RoundToInt(c.r * 255f), 0, 255);
            int g = Mathf.Clamp(Mathf.RoundToInt(c.g * 255f), 0, 255);
            int b = Mathf.Clamp(Mathf.RoundToInt(c.b * 255f), 0, 255);
            return "#" + r.ToString("X2") + g.ToString("X2") + b.ToString("X2");
        }

        private Color DeskLyricMainColor()
        {
            InitDeskLyricCfg();
            return ParseHexColor(cfgDeskLyricColorHex.Value, Color.white);
        }

        private Color DeskLyricOutlineColor()
        {
            InitDeskLyricCfg();
            return ParseHexColor(cfgDeskLyricOutlineHex.Value, Color.black);
        }

        // 64×64 严格同心 SDF 纹理：外环 + 内实心圆共用完全相同的 Rect 和圆心 (31.5, 31.5)，任意缩放下 100% 绝对同心
        private void EnsureDeskSwatchTex()
        {
            if (deskSwatchRingTex != null && deskSwatchDotTex != null) return;
            const int N = 64;
            float cx = (N - 1) * 0.5f;
            float cy = (N - 1) * 0.5f;
            Texture2D ring = new Texture2D(N, N, TextureFormat.ARGB32, false);
            Texture2D dot = new Texture2D(N, N, TextureFormat.ARGB32, false);
            ring.wrapMode = TextureWrapMode.Clamp; ring.filterMode = FilterMode.Bilinear;
            dot.wrapMode = TextureWrapMode.Clamp; dot.filterMode = FilterMode.Bilinear;
            Color32[] pRing = new Color32[N * N];
            Color32[] pDot = new Color32[N * N];
            for (int y = 0; y < N; y++)
            {
                for (int x = 0; x < N; x++)
                {
                    float dx = x - cx, dy = y - cy;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    // 外环：半径 25.0 ~ 30.5（带 1.2px 平滑抗锯齿）
                    float aOuter = Mathf.Clamp01((30.5f - r) / 1.2f);
                    float aInner = Mathf.Clamp01((r - 25.0f) / 1.2f);
                    float aR = Mathf.Clamp01(aOuter * aInner);
                    pRing[y * N + x] = new Color32(255, 255, 255, (byte)(aR * 255f));
                    // 内圆：半径 0 ~ 21.0（与外环留出清晰 4px 呼吸缝隙）
                    float aD = Mathf.Clamp01((21.0f - r) / 1.2f);
                    pDot[y * N + x] = new Color32(255, 255, 255, (byte)(aD * 255f));
                }
            }
            ring.SetPixels32(pRing); ring.Apply(false, false);
            dot.SetPixels32(pDot); dot.Apply(false, false);
            deskSwatchRingTex = ring;
            deskSwatchDotTex = dot;
        }

        private void DrawConcentricSwatch(Rect r, Color fill, Color ringColor)
        {
            EnsureDeskSwatchTex();
            Color old = GUI.color;
            GUI.color = ringColor;
            GUI.DrawTexture(r, deskSwatchRingTex);
            GUI.color = fill;
            GUI.DrawTexture(r, deskSwatchDotTex);
            GUI.color = old;
        }

        // PS 风格竖向彩虹色相条（16×128，一次性烘焙）
        private Texture2D GetDeskHueTex()
        {
            if (deskHueTex != null) return deskHueTex;
            const int W = 16, H = 128;
            Texture2D t = new Texture2D(W, H, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[W * H];
            for (int y = 0; y < H; y++)
            {
                // Texture2D y=0 在底部，顶部对应 h=0（红）
                float h = 1f - (float)y / (H - 1);
                Color32 c = (Color32)Color.HSVToRGB(h, 1f, 1f);
                for (int x = 0; x < W; x++) px[y * W + x] = c;
            }
            t.SetPixels32(px);
            t.Apply(false, false);
            deskHueTex = t;
            return t;
        }

        // PS 风格 2D 饱和度×明度调色盘（128×128，仅当色相变化时刷新）
        private Texture2D GetDeskSvTex(float hue)
        {
            const int N = 128;
            if (deskSvTex == null)
            {
                deskSvTex = new Texture2D(N, N, TextureFormat.ARGB32, false);
                deskSvTex.wrapMode = TextureWrapMode.Clamp;
                deskSvTex.filterMode = FilterMode.Bilinear;
                deskSvCachedHue = -1f;
            }
            if (Mathf.Abs(hue - deskSvCachedHue) > 0.002f)
            {
                deskSvCachedHue = hue;
                Color32[] px = new Color32[N * N];
                Color pure = Color.HSVToRGB(Mathf.Clamp01(hue), 1f, 1f);
                for (int y = 0; y < N; y++)
                {
                    // y=0 底部暗(v=0)，y=N-1 顶部亮(v=1)
                    float v = (float)y / (N - 1);
                    for (int x = 0; x < N; x++)
                    {
                        float s = (float)x / (N - 1);
                        float r = Mathf.Lerp(1f, pure.r, s) * v;
                        float g = Mathf.Lerp(1f, pure.g, s) * v;
                        float b = Mathf.Lerp(1f, pure.b, s) * v;
                        px[y * N + x] = new Color32((byte)(r * 255f), (byte)(g * 255f), (byte)(b * 255f), 255);
                    }
                }
                deskSvTex.SetPixels32(px);
                deskSvTex.Apply(false, false);
            }
            return deskSvTex;
        }

        private void SyncDeskPickerFromTab()
        {
            Color cur = (deskColorTab == 0) ? DeskLyricMainColor() : DeskLyricOutlineColor();
            float h, s, v;
            Color.RGBToHSV(cur, out h, out s, out v);
            // 若是纯白/纯黑，保留原色相以免色相条乱跳
            if (s > 0.01f && v > 0.01f) deskPickH = h;
            deskPickS = s;
            deskPickV = v;
            deskPickInitTab = deskColorTab;
        }

        private void ApplyDeskPickerToConfig()
        {
            Color c = Color.HSVToRGB(Mathf.Clamp01(deskPickH), Mathf.Clamp01(deskPickS), Mathf.Clamp01(deskPickV));
            string hex = ColorToHex(c);
            if (deskColorTab == 0) cfgDeskLyricColorHex.Value = hex;
            else cfgDeskLyricOutlineHex.Value = hex;
        }

        private void DrawDeskLyricSettingsSheet(float px, float top, float pw, float bottom)
        {
            InitDeskLyricCfg();
            if (deskPickInitTab != deskColorTab) SyncDeskPickerFromTab();

            float sh = Mathf.Max(300f, bottom - top - 8f);
            float sy = top + 4f;
            Rect box = new Rect(px, sy, pw, sh);
            ApFill(new Rect(box.x - 1f, box.y - 1f, box.width + 2f, box.height + 2f), 17f, WxLine);
            ApFill(box, 16f, darkMode ? new Color(0.14f, 0.15f, 0.18f, 1f) : Color.white);

            // 顶部返回条（独立子视图，绝不和下层撞点击）
            Rect bkR = new Rect(box.x + 10f, box.y + 8f, 26f, 26f);
            IcDraw(new Rect(bkR.x + 5f, bkR.y + 5f, 16f, 16f), "chevron-left", NsInk());
            if (GUI.Button(bkR, GUIContent.none, GUIStyle.none)) { deskLyricSetOpen = false; return; }
            GUI.Label(new Rect(box.x + 40f, box.y + 10f, box.width - 80f, 22f),
                "桌面歌词设置", St(14, NsInk(), TextAnchor.MiddleLeft, true));

            // 内部可滚动视图，容纳滑块 + PS 调色盘 + 描边配色 + 实时预览
            Rect svView = new Rect(box.x + 4f, box.y + 40f, box.width - 8f, box.height - 46f);
            float lw = svView.width - 20f;
            float contentH = 546f;
            deskLyricSetScroll = GUI.BeginScrollView(svView, deskLyricSetScroll,
                new Rect(0f, 0f, svView.width - 2f, contentH), false, false, GUIStyle.none, GUIStyle.none);

            Event ev = Event.current;
            float x0 = 10f;
            float y = 4f;

            // 1) 开启 / 锁定位置
            GUI.Label(new Rect(x0, y + 3f, 60f, 22f), "显示歌词", St(12, NsInk(), TextAnchor.MiddleLeft, false));
            ApSwitch(new Rect(x0 + 66f, y, 44f, 26f), cfgDeskLyricOn.Value,
                delegate (bool v) { cfgDeskLyricOn.Value = v; Config.Save(); }, "dl_on");
            GUI.Label(new Rect(x0 + lw - 114f, y + 3f, 64f, 22f), "锁定穿透", St(12, NsInk(), TextAnchor.MiddleRight, false));
            ApSwitch(new Rect(x0 + lw - 44f, y, 44f, 26f), cfgDeskLyricLocked.Value,
                delegate (bool v) { cfgDeskLyricLocked.Value = v; Config.Save(); }, "dl_lock");
            y += 38f;

            // 2) 字号自由滑块（14 ~ 80 px，想多大有多大）
            int fzCur = Mathf.Clamp(cfgDeskLyricFontSize.Value, 14, 80);
            GUI.Label(new Rect(x0, y + 2f, 52f, 22f), "字号", St(12, NsInk(), TextAnchor.MiddleLeft, false));
            float slX = x0 + 54f, slW = lw - 106f;
            Rect slHit = new Rect(slX, y, slW, 26f);
            float fzNorm = (fzCur - 14f) / 66f;
            ApFill(new Rect(slX, y + 11f, slW, 4f), 2f, darkMode ? new Color(1f, 1f, 1f, 0.14f) : new Color(0f, 0f, 0f, 0.12f));
            ApFill(new Rect(slX, y + 11f, Mathf.Max(4f, slW * fzNorm), 4f), 2f, NsRed);
            float thumbX = slX + slW * fzNorm;
            DrawConcentricSwatch(new Rect(thumbX - 9f, y + 4f, 18f, 18f), Color.white, NsRed);
            if (ev.type == EventType.MouseDown && ev.button == 0 && slHit.Contains(ev.mousePosition))
            {
                deskDragFz = true;
                float t = Mathf.Clamp01((ev.mousePosition.x - slX) / slW);
                cfgDeskLyricFontSize.Value = Mathf.RoundToInt(14f + t * 66f);
                ev.Use();
            }
            else if (ev.type == EventType.MouseDrag && deskDragFz)
            {
                float t = Mathf.Clamp01((ev.mousePosition.x - slX) / slW);
                cfgDeskLyricFontSize.Value = Mathf.RoundToInt(14f + t * 66f);
                ev.Use();
            }
            else if (ev.type == EventType.MouseUp && deskDragFz)
            {
                deskDragFz = false;
                try { Config.Save(); } catch { }
                ev.Use();
            }
            Rect fzPill = new Rect(x0 + lw - 46f, y + 2f, 46f, 22f);
            ApFill(fzPill, 11f, darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.06f));
            GUI.Label(fzPill, cfgDeskLyricFontSize.Value + "px", St(10, NsInk(), TextAnchor.MiddleCenter, true));
            y += 36f;

            // 3) 字粗 + 描边开关
            GUI.Label(new Rect(x0, y + 3f, 52f, 22f), "样式", St(12, NsInk(), TextAnchor.MiddleLeft, false));
            float halfW = (lw - 62f) * 0.5f;
            ApSeg(new Rect(x0 + 54f, y, halfW, 26f), new string[] { "标准", "加粗" },
                cfgDeskLyricBold.Value ? 1 : 0,
                delegate (int idx) { cfgDeskLyricBold.Value = (idx == 1); Config.Save(); });
            ApSeg(new Rect(x0 + 62f + halfW, y, halfW, 26f), new string[] { "无描边", "有描边" },
                cfgDeskLyricOutline.Value ? 1 : 0,
                delegate (int idx) { cfgDeskLyricOutline.Value = (idx == 1); Config.Save(); });
            y += 36f;

            // 4) 横排/竖排 + 单行/双行
            GUI.Label(new Rect(x0, y + 3f, 52f, 22f), "方向", St(12, NsInk(), TextAnchor.MiddleLeft, false));
            ApSeg(new Rect(x0 + 54f, y, halfW, 26f), new string[] { "横排", "竖排" },
                cfgDeskLyricVertical.Value ? 1 : 0,
                delegate (int idx) { cfgDeskLyricVertical.Value = (idx == 1); Config.Save(); });
            ApSeg(new Rect(x0 + 62f + halfW, y, halfW, 26f), new string[] { "单行", "双行" },
                cfgDeskLyricTwoLine.Value ? 1 : 0,
                delegate (int idx) { cfgDeskLyricTwoLine.Value = (idx == 1); Config.Save(); });
            y += 36f;

            // 5) 对齐
            GUI.Label(new Rect(x0, y + 3f, 52f, 22f), "对齐", St(12, NsInk(), TextAnchor.MiddleLeft, false));
            ApSeg(new Rect(x0 + 54f, y, lw - 54f, 26f), new string[] { "居左", "居中", "居右" },
                Mathf.Clamp(cfgDeskLyricAlign.Value, 0, 2),
                delegate (int idx) { cfgDeskLyricAlign.Value = idx; Config.Save(); });
            y += 40f;

            // 6) 配色目标切换：文字颜色 | 描边颜色（各自带严格同心圆色点预览）
            GUI.Label(new Rect(x0, y + 3f, 52f, 22f), "调色", St(12, NsInk(), TextAnchor.MiddleLeft, false));
            ApSeg(new Rect(x0 + 54f, y, lw - 54f, 26f), new string[] { "文字颜色", "描边颜色" },
                deskColorTab,
                delegate (int idx) { deskColorTab = idx; SyncDeskPickerFromTab(); });
            // 在两个 tab 左侧叠加对应的同心色点预览
            float tabHalf = (lw - 54f) * 0.5f;
            DrawConcentricSwatch(new Rect(x0 + 60f, y + 5f, 16f, 16f), DeskLyricMainColor(),
                deskColorTab == 0 ? Color.white : new Color(1f, 1f, 1f, 0.35f));
            DrawConcentricSwatch(new Rect(x0 + 60f + tabHalf, y + 5f, 16f, 16f), DeskLyricOutlineColor(),
                deskColorTab == 1 ? Color.white : new Color(1f, 1f, 1f, 0.35f));
            y += 34f;

            // 7) 快捷同心圆色板（6 色严格同心 SDF 圆点）
            Color[] presets = (deskColorTab == 0)
                ? new Color[] {
                    Color.white, WxAcc, new Color(0.00f, 0.94f, 1.00f, 1f),
                    new Color(1.00f, 0.80f, 0.32f, 1f), new Color(1.00f, 0.62f, 0.78f, 1f), new Color(0.14f, 0.15f, 0.18f, 1f)
                }
                : new Color[] {
                    Color.black, Color.white, new Color(0.08f, 0.12f, 0.24f, 1f),
                    new Color(0.85f, 0.12f, 0.24f, 1f), new Color(0.85f, 0.62f, 0.14f, 1f), new Color(0.48f, 0.22f, 0.92f, 1f)
                };
            string curHex = (deskColorTab == 0) ? cfgDeskLyricColorHex.Value : cfgDeskLyricOutlineHex.Value;
            float dotD = 26f, dotGap = 9f;
            float rowStart = x0 + 54f;
            Color idleRing = darkMode ? new Color(1f, 1f, 1f, 0.22f) : new Color(0f, 0f, 0f, 0.18f);
            for (int ci = 0; ci < presets.Length; ci++)
            {
                Rect dr = new Rect(rowStart + ci * (dotD + dotGap), y, dotD, dotD);
                string pHex = ColorToHex(presets[ci]);
                bool sel = string.Equals(curHex, pHex, System.StringComparison.OrdinalIgnoreCase);
                DrawConcentricSwatch(dr, presets[ci], sel ? NsRed : idleRing);
                if (GUI.Button(dr, GUIContent.none, GUIStyle.none))
                {
                    if (deskColorTab == 0) cfgDeskLyricColorHex.Value = pHex;
                    else cfgDeskLyricOutlineHex.Value = pHex;
                    SyncDeskPickerFromTab();
                    try { Config.Save(); } catch { }
                }
            }
            y += 34f;

            // 8) Photoshop 风格 2D RGB/HSV 调色盘（左：饱和度×明度正方形；右：竖向彩虹色相条）
            float palH = 114f, hueW = 20f, palGap = 10f;
            float svW = lw - hueW - palGap;
            Rect svR = new Rect(x0, y, svW, palH);
            Rect hueR = new Rect(svR.xMax + palGap, y, hueW, palH);

            // 边框
            ApFill(new Rect(svR.x - 1f, svR.y - 1f, svR.width + 2f, svR.height + 2f), 4f, WxLine);
            ApFill(new Rect(hueR.x - 1f, hueR.y - 1f, hueR.width + 2f, hueR.height + 2f), 4f, WxLine);

            // 绘制 2D SV 调色盘
            GUI.DrawTexture(svR, GetDeskSvTex(deskPickH));
            // SV 选色同心准星
            float ptX = svR.x + Mathf.Clamp01(deskPickS) * svR.width;
            float ptY = svR.y + (1f - Mathf.Clamp01(deskPickV)) * svR.height;
            Color curPickC = Color.HSVToRGB(deskPickH, deskPickS, deskPickV);
            DrawConcentricSwatch(new Rect(ptX - 8f, ptY - 8f, 16f, 16f), curPickC,
                deskPickV > 0.65f ? new Color(0.1f, 0.1f, 0.1f, 0.9f) : Color.white);

            // 绘制竖向彩虹色相条
            GUI.DrawTexture(hueR, GetDeskHueTex());
            float hueY = hueR.y + Mathf.Clamp01(deskPickH) * hueR.height;
            ApFill(new Rect(hueR.x - 2f, hueY - 2.5f, hueR.width + 4f, 5f), 2.5f, Color.white);
            ApFill(new Rect(hueR.x, hueY - 1.5f, hueR.width, 3f), 1.5f, Color.HSVToRGB(deskPickH, 1f, 1f));

            // 调色盘交互（支持点选 + 实时拖动）
            if (ev.type == EventType.MouseDown && ev.button == 0)
            {
                if (svR.Contains(ev.mousePosition))
                {
                    deskDragSv = true;
                    deskPickS = Mathf.Clamp01((ev.mousePosition.x - svR.x) / svR.width);
                    deskPickV = Mathf.Clamp01(1f - (ev.mousePosition.y - svR.y) / svR.height);
                    ApplyDeskPickerToConfig();
                    ev.Use();
                }
                else if (hueR.Contains(ev.mousePosition))
                {
                    deskDragHue = true;
                    deskPickH = Mathf.Clamp01((ev.mousePosition.y - hueR.y) / hueR.height);
                    ApplyDeskPickerToConfig();
                    ev.Use();
                }
            }
            else if (ev.type == EventType.MouseDrag)
            {
                if (deskDragSv)
                {
                    deskPickS = Mathf.Clamp01((ev.mousePosition.x - svR.x) / svR.width);
                    deskPickV = Mathf.Clamp01(1f - (ev.mousePosition.y - svR.y) / svR.height);
                    ApplyDeskPickerToConfig();
                    ev.Use();
                }
                else if (deskDragHue)
                {
                    deskPickH = Mathf.Clamp01((ev.mousePosition.y - hueR.y) / hueR.height);
                    ApplyDeskPickerToConfig();
                    ev.Use();
                }
            }
            else if (ev.type == EventType.MouseUp && (deskDragSv || deskDragHue))
            {
                deskDragSv = false;
                deskDragHue = false;
                try { Config.Save(); } catch { }
                ev.Use();
            }
            y += palH + 8f;

            // RGB / HEX 数值显示条
            Rect rgbBar = new Rect(x0, y, lw, 24f);
            ApFill(rgbBar, 8f, darkMode ? new Color(1f, 1f, 1f, 0.05f) : new Color(0f, 0f, 0f, 0.04f));
            Color actC = (deskColorTab == 0) ? DeskLyricMainColor() : DeskLyricOutlineColor();
            DrawConcentricSwatch(new Rect(rgbBar.x + 6f, rgbBar.y + 3f, 18f, 18f), actC, idleRing);
            int rr = Mathf.RoundToInt(actC.r * 255f), gg = Mathf.RoundToInt(actC.g * 255f), bb = Mathf.RoundToInt(actC.b * 255f);
            GUI.Label(new Rect(rgbBar.x + 30f, rgbBar.y, lw - 38f, 24f),
                ColorToHex(actC) + "    R " + rr + "   G " + gg + "   B " + bb,
                St(10, NsSub(), TextAnchor.MiddleLeft, false));
            y += 32f;

            // 9) 实时预览条（带真实文字色 + 真实描边色）
            Rect pvR = new Rect(x0, y, lw, 46f);
            ApFill(pvR, 10f, new Color(0.10f, 0.11f, 0.15f, 0.88f));
            Color mc = DeskLyricMainColor();
            Color oc = DeskLyricOutlineColor();
            TextAnchor al = cfgDeskLyricAlign.Value == 0 ? TextAnchor.MiddleLeft : (cfgDeskLyricAlign.Value == 2 ? TextAnchor.MiddleRight : TextAnchor.MiddleCenter);
            Rect pv1 = new Rect(pvR.x + 12f, pvR.y + 5f, pvR.width - 24f, 20f);
            string pvTxt = cfgDeskLyricVertical.Value ? "竖排模式已在游戏画面实时生效" : "这是一句桌面歌词预览";
            if (cfgDeskLyricOutline.Value)
            {
                GUIStyle pvSh = St(14, new Color(oc.r, oc.g, oc.b, 0.90f), al, cfgDeskLyricBold.Value);
                GUI.Label(new Rect(pv1.x - 1f, pv1.y, pv1.width, pv1.height), pvTxt, pvSh);
                GUI.Label(new Rect(pv1.x + 1f, pv1.y, pv1.width, pv1.height), pvTxt, pvSh);
                GUI.Label(new Rect(pv1.x, pv1.y - 1f, pv1.width, pv1.height), pvTxt, pvSh);
                GUI.Label(new Rect(pv1.x, pv1.y + 1f, pv1.width, pv1.height), pvTxt, pvSh);
            }
            GUI.Label(pv1, pvTxt, St(14, mc, al, cfgDeskLyricBold.Value));
            if (cfgDeskLyricTwoLine.Value)
                GUI.Label(new Rect(pvR.x + 12f, pvR.y + 25f, pvR.width - 24f, 16f), "下一句歌词会柔和显示在这里",
                    St(10, new Color(mc.r, mc.g, mc.b, 0.72f), al, false));
            y += 54f;

            // 10) 重置默认位置
            Rect rstR = new Rect(x0, y, lw, 28f);
            ApFill(rstR, 14f, darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.05f));
            GUI.Label(rstR, "重置歌词回默认位置", St(11, NsSub(), TextAnchor.MiddleCenter, false));
            if (GUI.Button(rstR, GUIContent.none, GUIStyle.none))
            {
                cfgDeskLyricX.Value = cfgDeskLyricVertical.Value ? 0.92f : 0.50f;
                cfgDeskLyricY.Value = cfgDeskLyricVertical.Value ? 0.50f : 0.84f;
                cfgDeskLyricLocked.Value = false;
                try { Config.Save(); } catch { }
            }

            GUI.EndScrollView();
        }

        private static string ToVerticalText(string src, int maxChars)
        {
            if (string.IsNullOrEmpty(src)) return "";
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            int cnt = 0;
            for (int i = 0; i < src.Length && cnt < maxChars; i++)
            {
                char ch = src[i];
                if (ch == '\r' || ch == '\n') continue;
                if (cnt > 0) sb.Append('\n');
                sb.Append(ch);
                cnt++;
            }
            return sb.ToString();
        }

        private void DrawOutlinedLyric(Rect r, string text, int fz, Color fg, Color outlineC, TextAnchor align, bool bold, bool outline, float olPx)
        {
            if (outline)
            {
                GUIStyle stSh = St(fz, outlineC, align, bold);
                stSh.wordWrap = false;
                stSh.clipping = TextClipping.Overflow;
                GUI.Label(new Rect(r.x - olPx, r.y, r.width, r.height), text, stSh);
                GUI.Label(new Rect(r.x + olPx, r.y, r.width, r.height), text, stSh);
                GUI.Label(new Rect(r.x, r.y - olPx, r.width, r.height), text, stSh);
                GUI.Label(new Rect(r.x, r.y + olPx, r.width, r.height), text, stSh);
                if (olPx >= 2f)
                {
                    float d = Mathf.Round(olPx * 0.72f);
                    GUI.Label(new Rect(r.x - d, r.y - d, r.width, r.height), text, stSh);
                    GUI.Label(new Rect(r.x + d, r.y - d, r.width, r.height), text, stSh);
                    GUI.Label(new Rect(r.x - d, r.y + d, r.width, r.height), text, stSh);
                    GUI.Label(new Rect(r.x + d, r.y + d, r.width, r.height), text, stSh);
                }
            }
            GUIStyle stFg = St(fz, fg, align, bold);
            stFg.wordWrap = false;
            stFg.clipping = TextClipping.Overflow;
            GUI.Label(r, text, stFg);
        }

        private void DrawDesktopLyrics()
        {
            if (!DeskLyricOn) return;
            if (muClip == null || muIdx < 0 || muIdx >= muSongs.Count) return;

            BuildAppUi();
            InitDeskLyricCfg();
            int fz1 = Mathf.Clamp(cfgDeskLyricFontSize.Value, 14, 80);
            int fz2 = Mathf.Clamp(Mathf.RoundToInt(fz1 * 0.68f), 12, 54);
            bool twoLine = cfgDeskLyricTwoLine.Value;
            bool vertical = cfgDeskLyricVertical.Value;
            bool bold = cfgDeskLyricBold.Value;
            bool outline = cfgDeskLyricOutline.Value;
            int alIdx = Mathf.Clamp(cfgDeskLyricAlign.Value, 0, 2);
            TextAnchor align = (alIdx == 0) ? TextAnchor.MiddleLeft : (alIdx == 2 ? TextAnchor.MiddleRight : TextAnchor.MiddleCenter);

            float s = Mathf.Clamp(sc, 0.8f, 1.4f);
            float scrW = Screen.width / s;
            float scrH = Screen.height / s;
            float l1H = fz1 * 1.32f + 6f;
            float l2H = twoLine ? (fz2 * 1.32f + 4f) : 0f;
            float col1W = fz1 * 1.25f + 10f;
            float col2W = twoLine ? (fz2 * 1.25f + 8f) : 0f;
            int vMaxChars = Mathf.Clamp(Mathf.FloorToInt((scrH - 96f) / (fz1 * 1.18f)), 6, 18);

            float boxW = vertical ? (twoLine ? Mathf.Max(84f, col1W + col2W + 22f) : Mathf.Max(60f, col1W + 20f))
                                  : Mathf.Min(Mathf.Max(580f, fz1 * 18f), scrW - 24f);
            float boxH = vertical ? Mathf.Min(scrH - 40f, Mathf.Max(200f, vMaxChars * (fz1 * 1.18f) + 42f))
                                  : (24f + l1H + l2H + 8f);

            float cx = Mathf.Clamp(cfgDeskLyricX.Value, 0.04f, 0.96f) * scrW;
            float cy = Mathf.Clamp(cfgDeskLyricY.Value, 0.06f, 0.94f) * scrH;
            Rect box = new Rect(Mathf.Clamp(cx - boxW * 0.5f, 8f, Mathf.Max(8f, scrW - boxW - 8f)),
                                Mathf.Clamp(cy - boxH * 0.5f, 8f, Mathf.Max(8f, scrH - boxH - 8f)),
                                boxW, boxH);

            Song curSong = muSongs[muIdx];
            string mainLine = (curSong != null) ? (curSong.name + "  ·  " + curSong.artist) : "";
            string nextLine = "";
            if (muLyric.Count > 0 && muSrc != null)
            {
                float curT = muSrc.time;
                int ci = 0;
                for (int i = 0; i < muLyric.Count; i++)
                    if (muLyric[i].t <= curT + 0.25f) ci = i;
                mainLine = muLyric[ci].s;
                if (twoLine && ci + 1 < muLyric.Count) nextLine = muLyric[ci + 1].s;
            }

            Matrix4x4 oldM = GUI.matrix;
            Color oldC = GUI.color;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1f));

            Event ev = Event.current;
            Vector2 mp = ev.mousePosition;
            bool locked = DeskLyricLocked;
            bool hover = !locked && (deskLyricDragging || box.Contains(mp));

            if (hover)
            {
                ApFill(new Rect(box.x - 1f, box.y - 1f, box.width + 2f, box.height + 2f), 17f, new Color(1f, 1f, 1f, 0.16f));
                ApFill(box, 16f, new Color(0.08f, 0.09f, 0.12f, 0.72f));

                float btnW = 20f, gap = 3f;
                float by = box.y + 4f;
                if (!vertical)
                {
                    float bx = box.xMax - 10f - (btnW * 6f + gap * 5f);
                    Rect rPrev = new Rect(bx, by, btnW, 18f);
                    IcDraw(new Rect(rPrev.x + 4f, rPrev.y + 3f, 12f, 12f), "skip-back", Color.white);
                    if (GUI.Button(rPrev, GUIContent.none, GUIStyle.none)) { MuStep(-1); deskLyricDragging = false; }

                    Rect rPlay = new Rect(bx + (btnW + gap), by, btnW, 18f);
                    IcDraw(new Rect(rPlay.x + 4f, rPlay.y + 3f, 12f, 12f), muPlaying ? "pause" : "play", Color.white);
                    if (GUI.Button(rPlay, GUIContent.none, GUIStyle.none)) { MuToggle(); deskLyricDragging = false; }

                    Rect rNext = new Rect(bx + (btnW + gap) * 2f, by, btnW, 18f);
                    IcDraw(new Rect(rNext.x + 4f, rNext.y + 3f, 12f, 12f), "skip-forward", Color.white);
                    if (GUI.Button(rNext, GUIContent.none, GUIStyle.none)) { MuStep(1); deskLyricDragging = false; }

                    Rect rSet = new Rect(bx + (btnW + gap) * 3f, by, btnW, 18f);
                    IcDraw(new Rect(rSet.x + 4f, rSet.y + 3f, 12f, 12f), "settings", new Color(1f, 1f, 1f, 0.88f));
                    if (GUI.Button(rSet, GUIContent.none, GUIStyle.none))
                    {
                        if (!open) open = true;
                        page = 12; nsPlayer = false; nsQueueOpen = false; nsTab = 3;
                        deskLyricSetOpen = true; deskLyricDragging = false;
                    }

                    Rect rLock = new Rect(bx + (btnW + gap) * 4f, by, btnW, 18f);
                    GUI.color = new Color(1f, 1f, 1f, 0.88f);
                    GUI.DrawTexture(new Rect(rLock.x + 4f, rLock.y + 3f, 12f, 12f), GetDeskLockTex());
                    GUI.color = Color.white;
                    if (GUI.Button(rLock, GUIContent.none, GUIStyle.none))
                    {
                        cfgDeskLyricLocked.Value = true; deskLyricDragging = false;
                        try { Config.Save(); } catch { }
                    }

                    Rect rClose = new Rect(bx + (btnW + gap) * 5f, by, btnW, 18f);
                    IcDraw(new Rect(rClose.x + 4f, rClose.y + 3f, 12f, 12f), "x", new Color(1f, 1f, 1f, 0.80f));
                    if (GUI.Button(rClose, GUIContent.none, GUIStyle.none))
                    {
                        cfgDeskLyricOn.Value = false; deskLyricDragging = false;
                        try { Config.Save(); } catch { }
                    }

                    GUI.Label(new Rect(box.x + 12f, by, 130f, 18f),
                        "按住歌词拖动", St(9, new Color(1f, 1f, 1f, 0.45f), TextAnchor.MiddleLeft, false));
                }
                else
                {
                    float tw3 = btnW * 3f + gap * 2f;
                    float bx = box.x + (box.width - tw3) * 0.5f;
                    Rect rSet = new Rect(bx, by, btnW, 18f);
                    IcDraw(new Rect(rSet.x + 4f, rSet.y + 3f, 12f, 12f), "settings", new Color(1f, 1f, 1f, 0.88f));
                    if (GUI.Button(rSet, GUIContent.none, GUIStyle.none))
                    {
                        if (!open) open = true;
                        page = 12; nsPlayer = false; nsQueueOpen = false; nsTab = 3;
                        deskLyricSetOpen = true; deskLyricDragging = false;
                    }
                    Rect rLock = new Rect(bx + btnW + gap, by, btnW, 18f);
                    GUI.color = new Color(1f, 1f, 1f, 0.88f);
                    GUI.DrawTexture(new Rect(rLock.x + 4f, rLock.y + 3f, 12f, 12f), GetDeskLockTex());
                    GUI.color = Color.white;
                    if (GUI.Button(rLock, GUIContent.none, GUIStyle.none))
                    {
                        cfgDeskLyricLocked.Value = true; deskLyricDragging = false;
                        try { Config.Save(); } catch { }
                    }
                    Rect rClose = new Rect(bx + (btnW + gap) * 2f, by, btnW, 18f);
                    IcDraw(new Rect(rClose.x + 4f, rClose.y + 3f, 12f, 12f), "x", new Color(1f, 1f, 1f, 0.80f));
                    if (GUI.Button(rClose, GUIContent.none, GUIStyle.none))
                    {
                        cfgDeskLyricOn.Value = false; deskLyricDragging = false;
                        try { Config.Save(); } catch { }
                    }
                }

                Rect dragArea = new Rect(box.x, box.y + 24f, box.width, box.height - 24f);
                if (ev.type == EventType.MouseDown && ev.button == 0 && dragArea.Contains(mp))
                {
                    deskLyricDragging = true;
                    deskLyricDragOff = mp - new Vector2(box.center.x, box.center.y);
                    ev.Use();
                }
                else if (ev.type == EventType.MouseDrag && deskLyricDragging)
                {
                    Vector2 nc = mp - deskLyricDragOff;
                    cfgDeskLyricX.Value = Mathf.Clamp(nc.x / scrW, 0.04f, 0.96f);
                    cfgDeskLyricY.Value = Mathf.Clamp(nc.y / scrH, 0.06f, 0.94f);
                    ev.Use();
                }
                else if (ev.type == EventType.MouseUp && deskLyricDragging)
                {
                    deskLyricDragging = false;
                    try { Config.Save(); } catch { }
                    ev.Use();
                }
            }
            else if (deskLyricDragging && ev.type == EventType.MouseUp)
            {
                deskLyricDragging = false;
                try { Config.Save(); } catch { }
            }

            float lyTop = box.y + 24f;
            Color mainC = DeskLyricMainColor();
            Color rawOc = DeskLyricOutlineColor();
            Color shC = new Color(rawOc.r, rawOc.g, rawOc.b, 0.88f);
            Color shSubC = new Color(rawOc.r, rawOc.g, rawOc.b, 0.72f);
            float ol1 = Mathf.Clamp(Mathf.Round(fz1 * 0.045f), 1f, 3f);
            float ol2 = Mathf.Clamp(Mathf.Round(fz2 * 0.045f), 1f, 2f);

            if (vertical)
            {
                string vMain = ToVerticalText(mainLine, vMaxChars);
                string vNext = (twoLine && !string.IsNullOrEmpty(nextLine)) ? ToVerticalText(nextLine, vMaxChars) : "";
                float r1X = twoLine ? (box.xMax - col1W - 8f) : (box.x + (box.width - col1W) * 0.5f);
                Rect r1 = new Rect(r1X, lyTop + 2f, col1W, box.height - 30f);
                DrawOutlinedLyric(r1, vMain, fz1, mainC, shC, TextAnchor.UpperCenter, bold, outline, ol1);

                if (vNext.Length > 0)
                {
                    Rect r2 = new Rect(box.x + 8f, lyTop + 6f, col2W, box.height - 34f);
                    Color subC = new Color(mainC.r, mainC.g, mainC.b, 0.78f);
                    DrawOutlinedLyric(r2, vNext, fz2, subC, shSubC, TextAnchor.UpperCenter, false, outline, ol2);
                }
            }
            else
            {
                Rect r1 = new Rect(box.x + 14f, lyTop, box.width - 28f, l1H);
                DrawOutlinedLyric(r1, mainLine, fz1, mainC, shC, align, bold, outline, ol1);

                if (twoLine && !string.IsNullOrEmpty(nextLine))
                {
                    Rect r2 = new Rect(box.x + 14f, lyTop + l1H, box.width - 28f, l2H);
                    Color subC = new Color(mainC.r, mainC.g, mainC.b, 0.78f);
                    DrawOutlinedLyric(r2, nextLine, fz2, subC, shSubC, align, false, outline, ol2);
                }
            }

            GUI.color = oldC;
            GUI.matrix = oldM;
        }

        // ================= 播放队列（当前 muSongs，点一行就切歌） =================
        private bool nsQueueOpen = false;
        private Vector2 nsQueueScroll;

        private GUIStyle nsQNameOn, nsQNameOff, nsQSub, nsQDur;

        private void DrawNsQueue(float px, float pw)
        {
            if (nsQNameOn == null)
            {
                nsQNameOn = MakeStyle(13, NsRed, FontStyle.Bold, TextClipping.Clip);
                nsQNameOff = MakeStyle(13, new Color(1f, 1f, 1f, 0.94f), FontStyle.Normal, TextClipping.Clip);
                nsQSub = MakeStyle(11, new Color(1f, 1f, 1f, 0.55f), FontStyle.Normal, TextClipping.Clip);
                nsQDur = MakeStyle(10, new Color(1f, 1f, 1f, 0.70f), FontStyle.Normal, TextClipping.Clip);
            }
            float fullTop = PanelRect.y, fullBottom = PanelRect.y + H;
            GUI.color = Color.white;
            Rect bg = new Rect(PanelRect.x, fullTop, PW, H);
            if (!DrawMusicBackground(bg, NsPlayer, "player")) GUI.DrawTexture(bg, NsPlayerFlat());

            float y = fullTop + 44f;
            HiIconDraw(3, new Rect(px + 1f, y + 5f, 22f, 22f), new Color(1f, 1f, 1f, 0.85f));
            if (GUI.Button(new Rect(px, y, 32f, 32f), GUIContent.none, GUIStyle.none)) nsQueueOpen = false;
            IcDraw(new Rect(px + 38f, y + 6f, 20f, 20f), "list-music", new Color(1f, 1f, 1f, 0.85f));
            GUI.Label(new Rect(px + 66f, y, pw - 148f, 32f),
                "播放队列  " + muSongs.Count + " 首", St(14, Color.white, TextAnchor.MiddleLeft, true));

            Rect mR = new Rect(px + pw - 62f, y + 3f, 62f, 26f);
            ApFill(mR, 13f, new Color(1f, 1f, 1f, 0.12f));
            string qModeIc = (muMode == 2) ? "shuffle" : "repeat";
            float qmx = mR.x + (mR.width - 16f) * 0.5f;
            float qmy = mR.y + (mR.height - 16f) * 0.5f;
            IcDraw(new Rect(qmx, qmy, 16f, 16f), qModeIc, Color.white);
            if (muMode == 1)
            {
                Rect qb1 = new Rect(qmx + 10f, qmy - 2f, 10f, 10f);
                ApFill(qb1, 5f, NsRed);
                GUI.Label(qb1, "1", St(7, Color.white, TextAnchor.MiddleCenter, true));
            }
            if (GUI.Button(mR, GUIContent.none, GUIStyle.none)) MuCycleMode();

            float listTop = y + 46f;
            Rect sv = new Rect(px, listTop, pw, Mathf.Max(40f, fullBottom - 28f - listTop));
            if (muSongs.Count == 0)
            {
                GUI.Label(new Rect(px, listTop + 24f, pw, 24f),
                    "还没有歌曲，先去搜索或歌单里选一首", nsQSub);
                return;
            }

            float rowH = 54f, svH = muSongs.Count * rowH + 4f;
            nsQueueScroll = DragScroll("nsqueue", sv, nsQueueScroll, svH);
            Vector2 shown = GUI.BeginScrollView(sv, nsQueueScroll,
                new Rect(0f, 0f, pw, svH), false, false, GUIStyle.none, GUIStyle.none);
            // 只画看得见的几行。原来 40 行全画、每行还改两次 GUIStyle.normal.textColor，
            // IMGUI 会反复重排，拖起来就一顿一顿的。
            int first = Mathf.Max(0, Mathf.FloorToInt(shown.y / rowH) - 1);
            int last = Mathf.Min(muSongs.Count, Mathf.CeilToInt((shown.y + sv.height) / rowH) + 1);
            for (int i = first; i < last; i++)
            {
                Song s = muSongs[i];
                Rect row = new Rect(0f, i * rowH, pw, rowH);
                bool cur = (i == muIdx);
                if (cur)
                {
                    GUI.color = new Color(1f, 1f, 1f, 0.10f);
                    GUI.DrawTexture(new Rect(0f, row.y, pw, rowH - 2f), tCardWhite);
                    GUI.color = NsRed;
                    GUI.DrawTexture(new Rect(2f, row.y + 8f, 3f, rowH - 18f), tCardWhite);
                    GUI.color = Color.white;
                }
                GUI.Label(new Rect(12f, row.y + 8f, pw - 78f, 21f), s.name, cur ? nsQNameOn : nsQNameOff);
                GUI.Label(new Rect(12f, row.y + 30f, pw - 78f, 18f), s.artist, nsQSub);
                GUI.Label(new Rect(pw - 62f, row.y + 19f, 54f, 17f), MuMmSs(s.durMs), nsQDur);
                if (GUI.Button(row, GUIContent.none, GUIStyle.none)) { MuPlay(i); nsQueueOpen = false; }
            }
            GUI.EndScrollView();
        }

        private float nsArmAngle = -24f;
        private Texture2D nsPlayerFlatTex, nsTriWhite, nsTriWhiteBig;
        private float nsPlayerFlatDark = -1f;

        private float nsPlayerFlatScale = -1f;
        private Texture2D NsPlayerFlat()
        {
            if (nsPlayerFlatTex == null || Mathf.Abs(nsPlayerFlatScale - sc) > 0.01f)
            {
                if (nsPlayerFlatTex != null) Destroy(nsPlayerFlatTex);
                nsPlayerFlatTex = RoundTex((int)(PW * sc), (int)(H * sc), (int)(RADIUS * sc), NsPlayer);
                nsPlayerFlatScale = sc;
            }
            return nsPlayerFlatTex;
        }
        private Texture2D tTriWhite()
        {
            if (nsTriWhite == null) nsTriWhite = TriTex((int)(16 * sc), (int)(15 * sc), true, Color.white);
            return nsTriWhite;
        }
        private Texture2D tTriWhiteBig()
        {
            if (nsTriWhiteBig == null) nsTriWhiteBig = TriTex((int)(26 * sc), (int)(30 * sc), false, Color.white);
            return nsTriWhiteBig;
        }

        private GUIStyle nsWhiteClock;
        private GUIStyle NsWhiteClock()
        {
            if (nsWhiteClock == null)
                nsWhiteClock = MakeStyle(12, Color.white, FontStyle.Bold, TextClipping.Overflow);
            return nsWhiteClock;
        }
        private void NsWhiteStatus(float rightX, float y)
        {
            Color o = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, 0.55f);
            GUI.DrawTexture(new Rect(rightX - 21f, y, 21f, 11f), tBatt);
            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(rightX - 18.4f, y + 2.4f, 12.4f, 6.4f), tCardWhite);
            // 播放页状态栏同样用 信号 → Wi-Fi → 电池，不写「5G」
            GUI.color = new Color(1f, 1f, 1f, 0.92f);
            GUI.DrawTexture(new Rect(rightX - 64f, y, 17f, 11f), tSignal);
            GUI.color = new Color(1f, 1f, 1f, 0.88f);
            GUI.DrawTexture(new Rect(rightX - 42f, y - 0.5f, 16f, 12f), tWifi);
            GUI.color = o;
        }

        private void NsSeek(float mouseX, float px, float pw)
        {
            if (muClip == null) return;
            float r = Mathf.Clamp01((mouseX - px) / pw);
            muSrc.time = r * muClip.length;
        }

        // ---------- 圆形封面（播放页 / 迷你条） ----------
        private readonly HashSet<long> nsCoverPending = new HashSet<long>();
        private int nsCoverInflight = 0;

        private Texture2D NsDiscCover(Song s)
        {
            if (s == null) return null;
            Texture2D t;
            if (nsDiscCovers.TryGetValue(s.id, out t) && t != null) return t;
            // 原来没有去重：封面没下好之前，OnGUI 每帧都会再开一个协程，
            // 40 首歌同时在飞就会把游戏卡住。加 pending 去重 + 最多 3 个并发。
            if (!string.IsNullOrEmpty(s.picUrl) && !nsCoverPending.Contains(s.id)
                && nsCoverInflight < 3)
            {
                nsCoverPending.Add(s.id);
                nsCoverInflight++;
                StartCoroutine(NsDiscCoverCo(s));
            }
            return null;
        }

        private IEnumerator NsDiscCoverCo(Song s)
        {
            try
            {
                if (s == null || string.IsNullOrEmpty(s.picUrl)) yield break;
                if (nsDiscCovers.ContainsKey(s.id) && nsDiscCovers[s.id] != null) yield break;
                string u = s.picUrl;
                if (u.StartsWith("http://")) u = "https://" + u.Substring(7);
                if (u.IndexOf("?") < 0) u += "?param=200y200";
                UnityWebRequest req = UnityWebRequestTexture.GetTexture(u);
                req.timeout = 15;
                yield return req.SendWebRequest();
                if (!req.isNetworkError && !req.isHttpError)
                {
                    try
                    {
                        Texture2D raw = DownloadHandlerTexture.GetContent(req);
                        if (raw != null)
                        {
                            if (nsDiscCovers.Count >= 24)
                            {
                                long drop = -1;
                                foreach (long k in nsDiscCovers.Keys) { drop = k; break; }
                                if (drop >= 0)
                                {
                                    Texture2D oldCover;
                                    if (nsDiscCovers.TryGetValue(drop, out oldCover) && oldCover != null) Destroy(oldCover);
                                    nsDiscCovers.Remove(drop);
                                }
                            }
                            nsDiscCovers[s.id] = NsCircleTex(raw);
                            Destroy(raw);
                        }
                    }
                    catch { }
                }
                try { req.Dispose(); } catch { }
            }
            finally
            {
                if (s != null) nsCoverPending.Remove(s.id);
                nsCoverInflight = Mathf.Max(0, nsCoverInflight - 1);
            }
        }

        private Texture2D NsCircleTex(Texture2D src)
        {
            int n = 128;
            Texture2D dst = new Texture2D(n, n, TextureFormat.RGBA32, false);
            Color[] px = new Color[n * n];
            float r = n / 2f;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float dx = x - r + 0.5f, dy = y - r + 0.5f;
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);
                    Color c = src.GetPixelBilinear((x + 0.5f) / n, (y + 0.5f) / n);
                    c.a = Mathf.Clamp01(r - dist + 0.5f);
                    px[y * n + x] = c;
                }
            dst.SetPixels(px);
            dst.Apply();
            return dst;
        }

        // ---------- 贴图 ----------
        private Texture2D NsRainbowTex(int w, int h, int r)
        {
            Texture2D t = new Texture2D(w, h, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            Color32[] px = new Color32[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float u = x / (float)w, v = y / (float)h;
                    Color c = Color.HSVToRGB(Mathf.Repeat(0.86f - u * 0.62f + v * 0.06f, 1f), 0.88f, 0.98f);
                    float cx = Mathf.Clamp(x, r, w - 1 - r), cy = Mathf.Clamp(y, r, h - 1 - r);
                    float d = Mathf.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                    float a = Mathf.Clamp01(r - d + 0.5f);
                    px[y * w + x] = new Color(c.r * 0.70f, c.g * 0.70f, c.b * 0.70f, a);
                }
            t.SetPixels32(px); t.Apply(false, false);
            return t;
        }

        private Texture2D NsVertGrad(int w, int h, int r, Color a, Color b)
        {
            return GradRoundTex(w, h, r, a, b);
        }

        // 唱针：竖向银色杆（上粗下细，末端针头）
        private Texture2D NsNeedleTex(float S)
        {
            int w = (int)(12 * S), h = (int)(180 * S);
            Texture2D t = new Texture2D(w, h, TextureFormat.ARGB32, false);
            Color32[] px = new Color32[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float a = 0f;
                    float v = 0.72f;
                    if (x > 1 * S && x < w - 1 * S) a = 1f;
                    if (x <= 2 * S) v = 0.42f;
                    else if (x >= w - 3 * S) v = 0.95f;
                    else v = 0.72f + (x / (float)w) * 0.16f;
                    if (y > h - 12 * S)
                    {
                        // 针头略宽
                        if (x >= 0 && x < w) { a = 1f; v = 0.48f; }
                    }
                    px[y * w + x] = new Color(v, v, v + 0.02f, a);
                }
            t.SetPixels32(px); t.Apply(false, false);
            return t;
        }
    }
}
