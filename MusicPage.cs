// MusicPage.cs —— 音乐 App：网易云风格
// page 12
// 视图：0 搜索/歌曲列表  1 我的歌单  2 全屏播放页

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        private class Song
        {
            public long id;
            public string mid = "";
            public bool isQq = false;
            public string name = "";
            public string artist = "";
            public string album = "";
            public string picUrl = "";
            public int durMs;
            public int fee;
        }

        private class Playlist
        {
            public long id;
            public string name = "";
            public string picUrl = "";
            public int count;
            public bool mine = false;
        }

        private class LyricLine
        {
            public float t;
            public string s = "";
        }

        // ---------- 状态 ----------
        private readonly List<Song> muSongs = new List<Song>();
        private readonly List<Playlist> muLists = new List<Playlist>();
        private readonly List<LyricLine> muLyric = new List<LyricLine>();
        private readonly Dictionary<long, Texture2D> muCovers = new Dictionary<long, Texture2D>();
        private readonly HashSet<long> muPendingUrl = new HashSet<long>();
        private readonly HashSet<long> muPendingId = new HashSet<long>();
        private Texture2D muVinyl;
        private Texture2D muVinylGlow;

        private int muView = 0;          // 0 列表 / 1 歌单 / 2 播放页
        private int muIdx = -1;
        private string muQuery = "";
        private string muStatus = "";
        private string muListName = "搜索";
        private AudioSource muSrc;
        private AudioClip muClip;
        private bool muPlaying = false;
        private bool muBusy = false;       // 仅用于歌曲取流/解码，绝不阻塞歌单和搜索
        private bool muListBusy = false;   // 仅用于搜歌/读歌单列表
        private int muPlayGen = 0;         // 播放代数：点新歌时立刻顶掉上一首卡在缓冲里的下载
        private float muVol = 0.78f;
        private float muAngle = 0f;
        private long muLyricFor = -1;
        private Vector2 muScroll, muListScroll, muLyricScroll;
        private int muLastSec = -1;

        private GUIStyle sMuName, sMuSub, sMuTime, sMuTitle, sMuTip, sMuInput, sMuBig, sMuBtn;
        private GUIStyle sMuBack, sMuHeadTitle, sMuPlayerTitle, sMuChev;

        private BepInEx.Configuration.ConfigEntry<string> musicPathCfg;
        private BepInEx.Configuration.ConfigEntry<float> muVolCfg;

        private const string MuUa =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0.0.0 Safari/537.36";

        private static readonly Color NcmRed = new Color(0.776f, 0.184f, 0.184f, 1f);
        private static readonly Color NcmRedDark = new Color(0.596f, 0.106f, 0.106f, 1f);

        // 夜间主题下红色提亮一档，否则深底上看不清
        private Color MuHi
        {
            get { return darkMode ? new Color(0.945f, 0.318f, 0.318f, 1f) : NcmRed; }
        }

        private void MuInitConfig()
        {
            if (musicPathCfg != null) return;
            try
            {
                musicPathCfg = Config.Bind("Music", "ExePath", "",
                    "网易云音乐客户端路径（留空则自动探测常见安装位置）");
                muVolCfg = Config.Bind("Music", "Volume", 0.78f, "音乐音量 0~1");
                muVol = Mathf.Clamp01(muVolCfg.Value);
            }
            catch { }
        }

        private void MuBuildStyles()
        {
            if (sMuName != null) return;
            // 字号按规范：列表主标题 14 / 副标题 11 / 元信息 10 / 大标题 17
            sMuName = MakeStyle(14, Color.white, FontStyle.Normal, TextClipping.Clip);
            sMuSub = MakeStyle(11, Color.white, FontStyle.Normal, TextClipping.Clip);
            sMuTime = MakeStyle(10, Color.white, FontStyle.Normal, TextClipping.Overflow);
            sMuTime.alignment = TextAnchor.MiddleRight;
            sMuTitle = MakeStyle(15, Color.white, FontStyle.Bold, TextClipping.Clip);
            sMuTip = MakeStyle(11, Color.white, FontStyle.Normal, TextClipping.Clip);
            sMuTip.wordWrap = true;
            sMuInput = MakeStyle(12, Color.white, FontStyle.Normal, TextClipping.Overflow);
            sMuInput.alignment = TextAnchor.MiddleLeft;
            sMuBig = MakeStyle(17, Color.white, FontStyle.Bold, TextClipping.Overflow);
            sMuBtn = MakeStyle(12, Color.white, FontStyle.Normal, TextClipping.Overflow);
            sMuBtn.alignment = TextAnchor.MiddleCenter;

            sMuBack = MakeStyle(16, Color.white, FontStyle.Bold, TextClipping.Overflow);
            sMuBack.alignment = TextAnchor.MiddleCenter;
            sMuHeadTitle = MakeStyle(15, Color.white, FontStyle.Bold, TextClipping.Clip);
            sMuPlayerTitle = MakeStyle(12, Color.white, FontStyle.Normal, TextClipping.Overflow);
            sMuPlayerTitle.alignment = TextAnchor.MiddleCenter;
            sMuChev = MakeStyle(16, Color.white, FontStyle.Normal, TextClipping.Overflow);

            sMuTabOn = MakeStyle(14, Color.white, FontStyle.Bold, TextClipping.Overflow);
            sMuTabOff = MakeStyle(13, Color.white, FontStyle.Normal, TextClipping.Overflow);
        }

        // ================= 主入口 =================
        private void DrawMusic(float top)
        {
            MuInitConfig();
            MuBuildStyles();
            if (!ncmTried) NcmLoadLogin();
            MuTick();

            sMuName.normal.textColor = th.Text;
            sMuSub.normal.textColor = th.Sub;
            sMuTime.normal.textColor = th.Sub;
            sMuTitle.normal.textColor = th.Text;
            sMuTip.normal.textColor = th.Sub;
            sMuInput.normal.textColor = th.Text;
            sMuBtn.normal.textColor = th.Body;
            sMuChev.normal.textColor = th.Chevron;

            if (muView == 2) { DrawMuPlayer(top); return; }
            DrawMuList(top);
        }

        // ================= 列表页 =================
        private void DrawMuList(float top)
        {
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;

            // 顶部红色区（圆角渐变贴图，避免条纹和切角）
            float headH = 94f;
            Rect head = new Rect(px - 8f, top - 10f, pw + 16f, headH);
            GUI.DrawTexture(head, tMuHead);

            // 返回：半透明圆底
            Rect back = new Rect(px, top + 1f, 27f, 27f);
            Color oc = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, 0.15f);
            GUI.DrawTexture(back, tCircleW);
            GUI.color = oc;
            GUI.Label(back, "‹", sMuBack);
            if (GUI.Button(back, GUIContent.none, GUIStyle.none)) page = 0;

            GUI.Label(new Rect(px + 34f, top + 4f, 130f, 20f), "云音乐", sMuHeadTitle);

            // 右上：账号（点头像区进歌单）
            string who = NcmLogged ? (string.IsNullOrEmpty(ncm.nick) ? "已登录" : ncm.nick) : "未登录";
            sMuTime.normal.textColor = new Color(1f, 1f, 1f, 0.75f);
            GUI.Label(new Rect(px + pw - 146f, top + 5f, 130f, 18f), who, sMuTime);
            Rect whoR = new Rect(px + pw - 146f, top, 130f, 26f);
            if (GUI.Button(whoR, GUIContent.none, GUIStyle.none)) muView = 1;

            // 搜索胶囊：放大镜 + 输入框
            float sy = top + 36f;
            Rect pill = new Rect(px, sy, pw - 56f, 32f);
            oc = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, 0.22f);
            GUI.DrawTexture(pill, tPill);
            GUI.color = oc;
            GUI.DrawTexture(new Rect(pill.x + 10f, pill.y + 9f, 14f, 14f), tLens);
            bool focused = GUI.GetNameOfFocusedControl() == "muin";
            GUI.SetNextControlName("muin");
            muQuery = GUI.TextField(new Rect(pill.x + 32f, pill.y + 6f, pill.width - 44f, 20f),
                muQuery == null ? "" : muQuery, 40, sMuInput);
            if (string.IsNullOrEmpty(muQuery) && !focused)
            {
                sMuInput.normal.textColor = new Color(1f, 1f, 1f, 0.45f);
                GUI.Label(new Rect(pill.x + 34f, pill.y + 7f, pill.width - 46f, 18f), "搜索歌曲 / 歌手", sMuInput);
                sMuInput.normal.textColor = Color.white;
            }

            bool enter = false;
            if (Event.current.type == EventType.KeyDown &&
                (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter) &&
                focused)
            {
                enter = true;
                Event.current.Use();
            }
            Rect sb = new Rect(px + pw - 50f, sy, 50f, 32f);
            oc = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, 0.30f);
            GUI.DrawTexture(sb, tPill);
            GUI.color = oc;
            GUI.Label(sb, muBusy ? "…" : "搜索", sOnAccent);
            if (GUI.Button(sb, GUIContent.none, GUIStyle.none)) MuSearch();
            if (enter) MuSearch();

            // 标签栏：搜索 / 我的歌单（真 App 的顶部页签）
            float tabH = 34f;
            float tabY = head.y + head.height;
            string[] tabs = { "搜索", "我的歌单" };
            float tabW = 52f;
            for (int k = 0; k < tabs.Length; k++)
            {
                Rect tr = new Rect(px + 4f + k * (tabW + 16f), tabY, tabW, tabH);
                bool on = (muView == k);
                GUIStyle st = on ? sMuTabOn : sMuTabOff;
                st.normal.textColor = on ? th.Text : th.Sub;
                st.alignment = TextAnchor.MiddleCenter;
                GUI.Label(tr, tabs[k], st);
                if (on)
                {
                    Color uo = GUI.color;
                    GUI.color = NcmRed;
                    GUI.DrawTexture(new Rect(tr.x + (tabW - 18f) / 2f, tabY + tabH - 6f, 18f, 2.5f), tCardWhite);
                    GUI.color = uo;
                }
                if (!on && GUI.Button(tr, GUIContent.none, GUIStyle.none))
                {
                    muView = k;
                    muStatus = "";
                    if (k == 1 && muLists.Count == 0) MuLoadPlaylists();
                }
            }

            // 列表区
            float barH = 60f;
            float listTop = tabY + tabH + 2f;
            float statH = 16f;
            if (!string.IsNullOrEmpty(muStatus))
                GUI.Label(new Rect(px + 4f, listTop, pw - 8f, statH), muStatus, sMuTip);
            listTop += statH;
            float listH = PanelRect.y + H - barH - 12f - listTop;
            if (listH < 60f) listH = 60f;

            if (muView == 1) { DrawMuPlaylists(px, listTop, pw, listH); }
            else if (muSongs.Count == 0) DrawMuEmpty(px, listTop, pw, listH);
            else
            {
                float rowH = 64f;
                float contentH = muSongs.Count * rowH + 4f;
                muScroll = GUI.BeginScrollView(new Rect(px, listTop, pw, listH), muScroll,
                    new Rect(0f, 0f, pw, contentH), false, false, GUIStyle.none, GUIStyle.none);
                for (int i = 0; i < muSongs.Count; i++)
                    DrawMuRow(new Rect(0f, i * rowH + 2f, pw, rowH - 2f), i);
                GUI.EndScrollView();
            }

            DrawMuMiniBar(px, PanelRect.y + H - barH - 6f, pw, barH);
        }

        private void DrawMuEmpty(float px, float top, float pw, float h)
        {
            if (!string.IsNullOrEmpty(muStatus))
                GUI.Label(new Rect(px, top + 2f, pw, 18f), muStatus, sMuTip);

            GUI.Label(new Rect(px, top + 30f, pw, 20f), "热门搜索", sMuTitle);

            string[] hot = { "华语流行", "民谣", "轻音乐", "钢琴", "爵士", "古风" };
            float bw = (pw - 16f) / 3f;
            float by = top + 56f;
            for (int i = 0; i < hot.Length; i++)
            {
                int r = i / 3, c = i % 3;
                Rect b = new Rect(px + c * (bw + 8f), by + r * 40f, bw, 32f);
                Color oc = GUI.color;
                GUI.color = darkMode ? new Color(1f, 1f, 1f, 0.07f) : new Color(0f, 0f, 0f, 0.045f);
                GUI.DrawTexture(b, tPill);
                GUI.color = oc;
                sMuBtn.normal.textColor = th.Body;
                GUI.Label(b, hot[i], sMuBtn);
                if (GUI.Button(b, GUIContent.none, GUIStyle.none))
                { muQuery = hot[i]; MuSearch(); }
            }

            // 我的歌单入口卡片
            float cy = by + 96f;
            Rect card = new Rect(px, cy, pw, 52f);
            GUI.DrawTexture(card, tCard);
            GUI.Label(new Rect(px + 14f, cy + 9f, pw - 60f, 18f), "我的歌单", sMuName);
            GUI.Label(new Rect(px + 14f, cy + 29f, pw - 60f, 15f),
                NcmLogged ? (muLists.Count > 0 ? muLists.Count + " 个歌单" : "点这里加载") : "未登录", sMuSub);
            GUI.Label(new Rect(px + pw - 26f, cy + 15f, 18f, 22f), "›", sMuChev);
            if (GUI.Button(card, GUIContent.none, GUIStyle.none))
            {
                muView = 1;
                if (muLists.Count == 0) MuLoadPlaylists();
            }
        }

        private void DrawMuRow(Rect row, int i)
        {
            Song s = muSongs[i];
            bool cur = (i == muIdx);

            if (cur)
            {
                Color oc0 = GUI.color;
                GUI.color = new Color(NcmRed.r, NcmRed.g, NcmRed.b, darkMode ? 0.14f : 0.10f);
                GUI.DrawTexture(row, tCard);
                GUI.color = oc0;
            }

            // 封面（圆角方形）
            float cs = 46f;
            Rect cr = new Rect(row.x + 10f, row.y + (row.height - cs) / 2f, cs, cs);
            Texture2D cov = MuCover(s);
            if (cov != null) GUI.DrawTexture(cr, cov, ScaleMode.ScaleAndCrop, true);
            else FillRound(cr, darkMode ? new Color(0.16f, 0.16f, 0.19f, 1f) : new Color(0.89f, 0.90f, 0.93f, 1f));

            float tx = cr.x + cs + 12f;
            float tw = row.width - (tx - row.x) - 40f;

            sMuName.normal.textColor = cur ? MuHi : th.Text;
            GUI.Label(new Rect(tx, row.y + 12f, tw, 20f), s.name, sMuName);

            float ay = row.y + 33f;
            GUI.Label(new Rect(tx, ay, tw - 36f, 16f), s.artist, sMuSub);
            if (s.fee == 1 || s.fee == 4)
            {
                float aw = sMuSub.CalcSize(new GUIContent(s.artist)).x;
                DrawTag(new Rect(tx + aw + 7f, ay + 1.5f, 27f, 13f), "VIP", MuHi);
            }

            if (cur && muPlaying) DrawEq(row.x + row.width - 24f, row.y + 25f);
            else
            {
                sMuTime.normal.textColor = th.Sub;
                GUI.Label(new Rect(row.x + row.width - 40f, row.y + 24f, 34f, 16f), MuMmSs(s.durMs), sMuTime);
            }

            if (GUI.Button(row, GUIContent.none, GUIStyle.none)) MuPlay(i);
        }

        private void DrawMuPlaylists(float px, float top, float pw, float h)
        {
            if (!NcmLogged)
            {
                GUI.Label(new Rect(px, top + 20f, pw, 44f),
                    "未登录。\n在 BepInEx\\plugins\\ParaAIChat.data 放 ncm_login.json 后重进游戏。", sMuTip);
                return;
            }
            if (muLists.Count == 0 && !muBusy)
            {
                GUI.Label(new Rect(px, top + 20f, pw, 20f), "读取歌单…", sMuTip);
                MuLoadPlaylists();
            }

            float rowH = 58f;
            float contentH = muLists.Count * rowH + 4f;
            muListScroll = GUI.BeginScrollView(new Rect(px, top, pw, h), muListScroll,
                new Rect(0f, 0f, pw - 8f, contentH), false, false, GUIStyle.none, GUIStyle.none);
            for (int i = 0; i < muLists.Count; i++)
            {
                Playlist p = muLists[i];
                Rect row = new Rect(0f, i * rowH + 2f, pw - 8f, rowH - 4f);
                Rect ir = new Rect(row.x + 10f, row.y + 7f, 42f, 42f);
                Texture2D c = MuCoverUrl(p.picUrl);
                if (c != null) GUI.DrawTexture(ir, c, ScaleMode.ScaleAndCrop, true);
                else FillRound(ir, darkMode ? new Color(0.16f, 0.16f, 0.19f, 1f) : new Color(0.89f, 0.90f, 0.93f, 1f));
                GUI.Label(new Rect(ir.x + 52f, row.y + 10f, row.width - 110f, 18f), p.name, sMuName);
                GUI.Label(new Rect(ir.x + 52f, row.y + 30f, row.width - 110f, 16f), p.count + " 首", sMuSub);
                GUI.Label(new Rect(row.x + row.width - 22f, row.y + 20f, 16f, 20f), "›", sMuChev);
                if (GUI.Button(row, GUIContent.none, GUIStyle.none)) MuOpenPlaylist(p);
            }
            GUI.EndScrollView();
        }

        // 底部迷你播放条（真网易云是深色胶囊，日间模式也一样）
        private void DrawMuMiniBar(float px, float y, float pw, float h)
        {
            float barTop = PanelRect.y + H - h - 8f;
            Rect bar = new Rect(px, barTop, pw, h);
            Color oc = GUI.color;
            GUI.color = new Color(0.13f, 0.13f, 0.15f, 0.97f);
            GUI.DrawTexture(bar, tCard);
            GUI.color = oc;

            Song s = (muIdx >= 0 && muIdx < muSongs.Count) ? muSongs[muIdx] : null;
            Rect ir = new Rect(bar.x + 8f, barTop + (h - 42f) / 2f, 42f, 42f);
            Texture2D cov = s != null ? MuCover(s) : null;
            if (cov != null) GUI.DrawTexture(ir, cov, ScaleMode.ScaleAndCrop, true);
            else FillRound(ir, new Color(0.24f, 0.24f, 0.27f, 1f));

            // 顶部细进度线
            bool has = muClip != null;
            float prog = 0f;
            if (has && muClip.length > 0.01f) prog = Mathf.Clamp01(muSrc.time / muClip.length);
            Rect track = new Rect(bar.x + 6f, barTop, pw - 12f, 2f);
            GUI.color = new Color(1f, 1f, 1f, 0.12f);
            GUI.DrawTexture(track, tCardWhite);
            if (prog > 0f)
            {
                GUI.color = NcmRed;
                GUI.DrawTexture(new Rect(track.x, track.y, track.width * prog, track.height), tCardWhite);
            }
            GUI.color = oc;

            // 歌名 / 歌手（白字，跟真 App 一致）
            sMuName.normal.textColor = Color.white;
            sMuSub.normal.textColor = new Color(1f, 1f, 1f, 0.55f);
            GUI.Label(new Rect(ir.x + ir.width + 10f, barTop + 11f, pw - ir.width - 92f, 18f),
                s != null ? s.name : "没有播放", sMuName);
            GUI.Label(new Rect(ir.x + ir.width + 10f, barTop + 31f, pw - ir.width - 92f, 15f),
                s != null ? s.artist : "点一首歌开始", sMuSub);

            // 播放 / 下一首（白色描边圆 + 三角）
            Rect pb = new Rect(px + pw - 42f, barTop + (h - 32f) / 2f, 32f, 32f);
            GUI.DrawTexture(pb, tCircleO);
            if (muPlaying)
            {
                Color o2 = GUI.color;
                GUI.color = new Color(1f, 1f, 1f, 0.92f);
                GUI.DrawTexture(new Rect(pb.x + 11f, pb.y + 10f, 3.2f, 12f), tCardWhite);
                GUI.DrawTexture(new Rect(pb.x + 17f, pb.y + 10f, 3.2f, 12f), tCardWhite);
                GUI.color = o2;
            }
            else GUI.DrawTexture(new Rect(pb.x + 12f, pb.y + 10f, 10f, 11f), tTriR);
            if (GUI.Button(pb, GUIContent.none, GUIStyle.none)) MuToggle();

            Rect nb = new Rect(px + pw - 78f, barTop + (h - 26f) / 2f, 26f, 24f);
            Color o3 = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, 0.80f);
            GUI.DrawTexture(new Rect(nb.x, nb.y, 13f, 12f), tTriR);
            GUI.DrawTexture(new Rect(nb.x + 10f, nb.y, 13f, 12f), tTriR);
            GUI.color = o3;
            if (GUI.Button(nb, GUIContent.none, GUIStyle.none)) MuStep(1);

            if (GUI.Button(new Rect(px, barTop, pw - 88f, h), GUIContent.none, GUIStyle.none)) muView = 2;
        }

        // ================= 播放页 =================
        private float muArmAngle = -10f;

        private void DrawMuPlayer(float top)
        {
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            float bottom = PanelRect.y + H - 10f;

            // 背景：红黑渐变（圆角贴图铺满，无条纹）
            Rect bg = new Rect(px - 8f, top - 10f, pw + 16f, bottom - (top - 10f) + 4f);
            GUI.DrawTexture(bg, tMuBg);

            // 头部：返回圆钮 + 居中标题 + 音质
            Rect back = new Rect(px, top + 1f, 27f, 27f);
            Color oc = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, 0.14f);
            GUI.DrawTexture(back, tCircleW);
            GUI.color = oc;
            GUI.Label(back, "‹", sMuBack);
            if (GUI.Button(back, GUIContent.none, GUIStyle.none)) muView = 0;

            sMuSub.normal.textColor = new Color(1f, 1f, 1f, 0.75f);
            GUI.Label(new Rect(px, top + 5f, pw, 20f), "正在播放", sMuPlayerTitle);
            if (ncm != null && ncm.vip > 0)
                DrawTag(new Rect(px + pw - 44f, top + 5f, 40f, 16f), "320K", new Color(1f, 1f, 1f, 0.9f));

            Song s = (muIdx >= 0 && muIdx < muSongs.Count) ? muSongs[muIdx] : null;

            // 底部区域（从下往上排）
            float ctrlY = bottom - 52f;         // 控制按钮
            float progY = ctrlY - 32f;          // 进度条
            float lyricBottom = progY - 18f;
            float lyricH = 128f;
            float lyricTop = lyricBottom - lyricH;

            // 唱片
            float areaTop = top + 34f;
            float areaH = lyricTop - areaTop - 52f;
            float d = Mathf.Min(pw * 0.76f, areaH);
            if (d < 90f) d = 90f;
            float discX = px + (pw - d) / 2f;
            float discY = areaTop + (areaH - d) / 2f;
            Rect disc = new Rect(discX, discY, d, d);

            if (muVinyl == null) muVinyl = MuMakeVinyl((int)(160 * sc));
            Texture2D cov = s != null ? MuCover(s) : null;

            // 唱臂支点：唱片右上角上方
            Vector2 pivot = new Vector2(disc.x + d * 0.97f, disc.y - d * 0.16f);
            if (pivot.y < top + 30f) pivot.y = top + 30f;
            float armLen = d * 0.58f;

            // 先画唱片
            Matrix4x4 old = GUI.matrix;
            float sw = (PW > 0f) ? (ScreenRect.width / PW) : sc;
            float shh = (H > 0f) ? (ScreenRect.height / H) : sc;
            Vector2 pivotScr = new Vector2(ScreenRect.x + pivot.x * sw, ScreenRect.y + pivot.y * shh);
            // 同 MusicSkin：旋转中心要跟着当前 GUI.matrix，页面转场缩放时唱片才不会「公转」。
            Vector3 discPivot = GUI.matrix.MultiplyPoint3x4(new Vector3(disc.x + d / 2f, disc.y + d / 2f, 0f));
            Vector2 discScr = new Vector2(discPivot.x, discPivot.y);

            GUIUtility.RotateAroundPivot(muAngle, discScr);
            GUI.DrawTexture(disc, muVinyl, ScaleMode.ScaleToFit, true);
            if (cov != null)
            {
                float cd = d * 0.52f;
                Rect cr = new Rect(disc.x + (d - cd) / 2f, disc.y + (d - cd) / 2f, cd, cd);
                GUI.DrawTexture(cr, cov, ScaleMode.ScaleAndCrop, true);
            }
            else
            {
                float cd = d * 0.52f;
                Rect cr = new Rect(disc.x + (d - cd) / 2f, disc.y + (d - cd) / 2f, cd, cd);
                Color poc = GUI.color;
                GUI.color = new Color(0.34f, 0.12f, 0.12f, 1f);
                GUI.DrawTexture(cr, tCardWhite);
                GUI.color = poc;
            }
            GUI.matrix = old;

            // 中心孔
            float hole = Mathf.Max(3f, d * 0.028f);
            float hx = disc.x + d / 2f, hy = disc.y + d / 2f;
            oc = GUI.color;
            GUI.color = new Color(0.06f, 0.06f, 0.07f, 1f);
            GUI.DrawTexture(new Rect(hx - hole / 2f, hy - hole / 2f, hole, hole), tCardWhite);
            GUI.color = oc;

            // 唱臂底座（转轴盘）
            Color armOc = GUI.color;
            GUI.color = new Color(0.80f, 0.81f, 0.83f, 0.92f);
            GUI.DrawTexture(new Rect(pivot.x - 10f, pivot.y - 10f, 20f, 20f), tCircleW);
            GUI.color = armOc;

            // 唱臂：播放时搭在唱片上，暂停时抬起
            float armTarget = muPlaying ? -72f : -46f;
            muArmAngle = Mathf.MoveTowards(muArmAngle, armTarget, 55f * Time.unscaledDeltaTime);
            old = GUI.matrix;
            GUIUtility.RotateAroundPivot(muArmAngle, pivotScr);
            float armH = 10f;
            GUI.DrawTexture(new Rect(pivot.x - armLen, pivot.y - armH / 2f, armLen + 8f, armH), tArm);
            GUI.matrix = old;
            // 支点圆钮
            GUI.DrawTexture(new Rect(pivot.x - 6f, pivot.y - 6f, 12f, 12f), tArmKnob);

            // 歌名 / 歌手
            sMuBig.normal.textColor = Color.white;
            sMuSub.normal.textColor = new Color(1f, 1f, 1f, 0.60f);
            float ny = discY + d + 12f;
            GUI.Label(new Rect(px, ny, pw, 24f), s != null ? s.name : "没有播放", sMuBig);
            GUI.Label(new Rect(px, ny + 26f, pw, 18f), s != null ? s.artist : "", sMuSub);

            // 歌词
            DrawMuLyric(px, lyricTop, pw, lyricH);

            // 进度
            bool has = muClip != null;
            float prog = 0f;
            if (has && muClip.length > 0.01f) prog = Mathf.Clamp01(muSrc.time / muClip.length);
            Rect track = new Rect(px, progY, pw, 3f);
            oc = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, 0.18f);
            GUI.DrawTexture(track, tCardWhite);
            GUI.color = NcmRed;
            GUI.DrawTexture(new Rect(track.x, track.y, track.width * prog, track.height), tCardWhite);
            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(track.x + track.width * prog - 3f, progY - 3f, 7f, 9f), tCardWhite);
            GUI.color = oc;
            if (GUI.Button(new Rect(px, progY - 7f, pw, 17f), GUIContent.none, GUIStyle.none))
                MuSeek(Event.current.mousePosition.x);

            sMuTime.normal.textColor = new Color(1f, 1f, 1f, 0.55f);
            GUI.Label(new Rect(px, progY + 8f, 60f, 14f), MuMmSs(has ? (int)(muSrc.time * 1000f) : 0), sMuTime);
            string total = MuMmSs(has ? (int)(muClip.length * 1000f) : (s != null ? s.durMs : 0));
            GUI.Label(new Rect(px + pw - 60f, progY + 8f, 60f, 14f), total, sMuTime);

            // 控制：双三角上一首 / 白圆大按钮 / 双三角下一首
            float cy = ctrlY;
            Rect prevR = new Rect(px + 26f, cy, 40f, 26f);
            oc = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, 0.85f);
            GUI.DrawTexture(new Rect(prevR.x, prevR.y, 15f, 13f), tTriL);
            GUI.DrawTexture(new Rect(prevR.x + 12f, prevR.y, 15f, 13f), tTriL);
            GUI.color = oc;
            if (GUI.Button(prevR, GUIContent.none, GUIStyle.none)) MuStep(-1);

            Rect playR = new Rect(px + (pw - 52f) / 2f, cy - 13f, 52f, 52f);
            GUI.DrawTexture(playR, tCircleW);
            if (muPlaying) GUI.DrawTexture(new Rect(playR.x + 18f, playR.y + 17f, 16f, 17f), tPauseDark);
            else GUI.DrawTexture(new Rect(playR.x + 19f, playR.y + 16f, 18f, 19f), tTriDark);
            if (GUI.Button(playR, GUIContent.none, GUIStyle.none)) MuToggle();

            Rect nextR = new Rect(px + pw - 66f, cy, 40f, 26f);
            oc = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, 0.85f);
            GUI.DrawTexture(new Rect(nextR.x, nextR.y, 15f, 13f), tTriR);
            GUI.DrawTexture(new Rect(nextR.x + 12f, nextR.y, 15f, 13f), tTriR);
            GUI.color = oc;
            if (GUI.Button(nextR, GUIContent.none, GUIStyle.none)) MuStep(1);

            if (!string.IsNullOrEmpty(muStatus))
                GUI.Label(new Rect(px, bottom - 20f, pw, 16f), muStatus, sMuTip);
        }

        private GUIStyle sMuLyricOn, sMuLyricOff;
        private GUIStyle sMuTabOn, sMuTabOff;
        private void DrawMuLyric(float px, float top, float pw, float h)
        {
            if (muLyric.Count == 0)
            {
                GUI.Label(new Rect(px, top + h / 2f - 10f, pw, 20f), "暂无歌词", sMuSub);
                return;
            }
            if (sMuLyricOn == null)
            {
                sMuLyricOn = MakeStyle(12, Color.white, FontStyle.Bold, TextClipping.Clip);
                sMuLyricOn.wordWrap = true;
                sMuLyricOn.alignment = TextAnchor.MiddleCenter;
                sMuLyricOff = MakeStyle(11, Color.white, FontStyle.Normal, TextClipping.Clip);
                sMuLyricOff.wordWrap = true;
                sMuLyricOff.alignment = TextAnchor.MiddleCenter;
            }
            sMuLyricOn.normal.textColor = Color.white;
            sMuLyricOff.normal.textColor = new Color(1f, 1f, 1f, 0.40f);

            float curT = (muClip != null) ? muSrc.time : 0f;
            int cur = 0;
            for (int i = 0; i < muLyric.Count; i++)
                if (muLyric[i].t <= curT + 0.3f) cur = i;

            float lineH = 24f;
            float center = top + h / 2f;
            for (int k = -2; k <= 2; k++)
            {
                int i = cur + k;
                if (i < 0 || i >= muLyric.Count) continue;
                float y = center + k * lineH - lineH / 2f;
                GUI.Label(new Rect(px, y, pw, lineH), muLyric[i].s, k == 0 ? sMuLyricOn : sMuLyricOff);
            }
        }

        // ================= 播放控制 =================
        // 播放方式：0 列表循环 / 1 单曲循环 / 2 随机播放。
        // 以前播放页画过随机/列表图标但没接逻辑，被当成"假功能"删掉了；这次是真状态，
        // MuStep() 和播完自动切歌都走它。
        private int muMode = 0;
        private static readonly string[] MuModes = { "列表循环", "单曲循环", "随机播放" };

        private string MuModeName() { return MuModes[muMode]; }

        private void MuCycleMode()
        {
            muMode = (muMode + 1) % MuModes.Length;
            Logger.LogInfo("[MODE] playback mode -> " + MuModeName());
            muStatus = "";   // 反馈交给图标变化，不再在播放页打一行字
        }

        private float muStallAt = 0f;
        private int muFailStreak = 0;   // 连续「取不到流 / 解码失败」的次数
        // 这一次播放是不是自动衔接的（播完切下一首）。
        // 用户自己点的歌失败就明确报错，不要偷偷跳到下一首 —— 那会变成「点 A 播 B」。
        private bool muAutoChain = false;
        // 正在尝试的索引。失败时 muIdx 不动（界面还显示正在播的那首），
        // 但自动跳歌必须从「试过的这首」之后继续 —— 否则会一直重试同一首。
        private int muTryIdx = -1;

        // 一首放不了就自动跳下一首；连着 3 首都放不了才停下来，免得一路空转请求
        private void MuSkipFailed(string why)
        {
            muBusy = false;
            if (!muAutoChain)
            {
                // 用户自己点的这首放不了：说清楚，别换歌
                muStatus = why;
                muPlaying = false;
                muFailStreak = 0;
                return;
            }
            muFailStreak++;
            if (muFailStreak <= 3)
            {
                muStatus = why + "，跳过";
                MuStep(1);
            }
            else
            {
                muStatus = "连着几首都放不了，换一首试试";
                muPlaying = false;
                muFailStreak = 0;
            }
        }

        private void MuTick()
        {
            if (muSrc == null || muClip == null) return;
            if (!muPlaying) return;
            // 正在取下一首 / 解码时别再触发：播完那几帧 isPlaying=false、time=0，
            // 不挡的话每一帧都会重新 MuStep，变成无限重试（界面一直停在「取地址…」）。
            if (muBusy) return;

            if (muSrc.isPlaying)
            {
                muAngle -= 12f * Time.unscaledDeltaTime;
                muStallAt = 0f;
                return;
            }
            // 突然不响了：先等 1.2 秒（设备切换/卡顿），是真播完才切下一首
            if (muStallAt == 0f) { muStallAt = Time.realtimeSinceStartup; return; }
            if (Time.realtimeSinceStartup - muStallAt < 1.2f) return;
            muStallAt = 0f;
            // Unity 播完以后 time 是**归零**的，不是停在 length。
            // 以前只判 `time >= length - 0.8`，播完永远不成立 → 走 UnPause（已结束，无效）
            // → 第一首放完全程静音，列表和播放模式看着就像假的。
            if (muSrc.time <= 0.05f || muSrc.time >= muClip.length - 1f)
            {
                muStatus = "下一首…";
                MuStep(1);
            }
            else { try { muSrc.UnPause(); } catch { } }
        }

        private void MuToggle()
        {
            if (muSrc == null || muClip == null) return;
            if (muPlaying) { muSrc.Pause(); muPlaying = false; }
            else { muSrc.UnPause(); muPlaying = true; }
        }

        private void MuSeek(float mouseX)
        {
            if (muClip == null) return;
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            float r = Mathf.Clamp01((mouseX - px) / pw);
            muSrc.time = r * muClip.length;
        }

        private void MuStep(int dir)
        {
            if (muSongs.Count == 0) return;
            int baseIdx = (muTryIdx >= 0 && muTryIdx < muSongs.Count) ? muTryIdx
                         : (muIdx >= 0 && muIdx < muSongs.Count ? muIdx : 0);
            int n = baseIdx;
            if (muMode == 1)
            {
                // 单曲循环：上一首/下一首/播完自动切，统统重播当前这首
                n = baseIdx;
            }
            else if (muMode == 2 && muSongs.Count > 1)
            {
                // 随机：在除当前外的 N-1 首里挑，保证每次都真的换歌
                n = UnityEngine.Random.Range(0, muSongs.Count - 1);
                if (n >= baseIdx) n++;
            }
            else
            {
                n = baseIdx + dir;
                if (n < 0) n = muSongs.Count - 1;
                if (n >= muSongs.Count) n = 0;
            }
            if (n < 0 || n >= muSongs.Count) n = 0;
            MuPlay(n, true);   // 自动衔接：放不了就继续往下跳
        }

        private void MuPlay(int i) { MuPlay(i, false); }

        private void MuPlay(int i, bool autoChain)
        {
            if (i < 0 || i >= muSongs.Count) return;
            // 点新歌时直接递增代数，顶掉上一首还在缓冲/解码的旧协程，不再出现「卡着点不开另一首歌」
            muPlayGen++;
            muAutoChain = autoChain;
            muTryIdx = i;
            StartCoroutine(MuPlayCo(i, muPlayGen));
        }

        private IEnumerator MuPlayCo(int i, int gen)
        {
            muBusy = true;
            if (i < 0 || i >= muSongs.Count) { if (gen == muPlayGen) muBusy = false; yield break; }
            Song s = muSongs[i];
            long wantId = s.id;
            muStatus = "取地址…";
            // 带上歌名：只听「head=FLAC」分不清是哪一首失败，排查时全靠这条
            Logger.LogInfo("[NCM] try #" + i + " " + s.name + " / " + s.artist + " id=" + s.id);

            string url = null; string err = null;
            if (s.isQq)
                yield return QqSongUrl(s, delegate (string u, string e) { url = u; err = e; });
            else
                yield return NcmSongUrl(s.id, delegate (string u, string e) { url = u; err = e; });
            if (gen != muPlayGen) yield break;

            if (err != null) { MuSkipFailed(err); yield break; }
            if (string.IsNullOrEmpty(url)) { MuSkipFailed("这首没有可播的地址（无版权或需付费）"); yield break; }
            if (url.StartsWith("http://")) url = "https://" + url.Substring(7);

            muStatus = "缓冲…";
            UnityWebRequest req = UnityWebRequestMultimedia.GetAudioClip(url, AudioType.MPEG);
            req.timeout = 60;
            yield return req.SendWebRequest();
            if (gen != muPlayGen) { try { req.Dispose(); } catch { } yield break; }

            AudioClip clip = null;
            byte[] rawAudio = null;
            if (req.isNetworkError || req.isHttpError) muStatus = "下载失败";
            else
            {
                // 先留一份原始字节：GetContent 只认 MP3/OGG，FLAC 会返回 null，
                // 但数据还在，可以交给 CSCore 解。
                try { rawAudio = req.downloadHandler.data; } catch { }
                try { clip = DownloadHandlerAudioClip.GetContent(req); } catch { }
            }
            try
            {
                // 服务端 Content-Type 经常谎报成 audio/mpeg，只有看文件头才知道是不是 FLAC
                byte[] rawHead = (req.downloadHandler == null) ? null : req.downloadHandler.data;
                if (rawHead != null && rawHead.Length >= 4)
                {
                    string hd = (rawHead[0] == (byte)'f' && rawHead[1] == (byte)'L' && rawHead[2] == (byte)'a' && rawHead[3] == (byte)'C')
                        ? "FLAC" : ((rawHead[0] == 0x49 && rawHead[1] == 0x44 && rawHead[2] == 0x33) ? "ID3(mp3)"
                        : ("0x" + rawHead[0].ToString("X2") + rawHead[1].ToString("X2")));
                    Logger.LogInfo("[NCM] head=" + hd + " len=" + rawHead.Length);
                }
            }
            catch { }
            try
            {
                string ct = req.GetResponseHeader("Content-Type");
                int len = (req.downloadHandler == null || req.downloadHandler.data == null) ? 0 : req.downloadHandler.data.Length;
                Logger.LogInfo("[NCM] audio code=" + req.responseCode + " ct=" + ct + " bytes=" + len + " clip=" + (clip != null));
                string finalUrl = req.url;
                Logger.LogInfo("[NCM] audio url=" + (finalUrl == null ? "null" : finalUrl.Substring(0, Mathf.Min(finalUrl.Length, 110))));
            }
            catch { }
            try { req.Dispose(); } catch { }

            // Unity 只带 MPEG/OGG 解码器。数据是 FLAC 就本地解成 PCM 再交回去。
            if (clip == null && IsFlacData(rawAudio))
            {
                muStatus = "解码 FLAC…";
                AudioClip made = null;
                yield return FlacToClipCo(rawAudio, s.name, delegate (AudioClip c0) { made = c0; });
                if (gen != muPlayGen) { if (made != null) { try { Destroy(made); } catch { } } yield break; }
                clip = made;
                Logger.LogInfo("[NCM] flac decode -> clip=" + (clip != null)
                    + (clip != null ? (" len=" + clip.length + " ch=" + clip.channels + " sr=" + clip.frequency) : ""));
            }

            // 还不行就退回标准音质再要一次 128k mp3
            // （实测大多数歌在标准档给的是真 mp3，高音质档才是 FLAC）。
            if (clip == null && !s.isQq)
            {
                muStatus = "换标准音质…";
                string url2 = null, err2 = null;
                yield return NcmSongUrlStandard(s.id, delegate (string u, string e) { url2 = u; err2 = e; });
                if (gen != muPlayGen) yield break;
                if (!string.IsNullOrEmpty(url2))
                {
                    if (url2.StartsWith("http://")) url2 = "https://" + url2.Substring(7);
                    UnityWebRequest req2 = UnityWebRequestMultimedia.GetAudioClip(url2, AudioType.MPEG);
                    req2.timeout = 45;
                    yield return req2.SendWebRequest();
                    if (gen != muPlayGen) { try { req2.Dispose(); } catch { } yield break; }
                    if (!req2.isNetworkError && !req2.isHttpError)
                    {
                        try { clip = DownloadHandlerAudioClip.GetContent(req2); } catch { }
                    }
                    try { req2.Dispose(); } catch { }
                    Logger.LogInfo("[NCM] retry standard -> clip=" + (clip != null));
                }
            }

            if (gen != muPlayGen) { if (clip != null) { try { Destroy(clip); } catch { } } yield break; }
            if (clip == null) { MuSkipFailed("这首缓冲超时或音源无法解码"); yield break; }

            MuEnsureAudio();
            if (muClip != null) { try { Destroy(muClip); } catch { } }
            muClip = clip;
            muSrc.clip = clip;
            muSrc.volume = muVol;
            muSrc.Play();
            muPlaying = true;
            muFailStreak = 0;
            // 音频真的换成这首歌了，界面索引才跟着换；期间列表被重新搜索过就别乱指
            if (i < muSongs.Count && muSongs[i].id == wantId) { muIdx = i; muTryIdx = i; }
            muStatus = "";
            muBusy = false;

            MuLoadLyric(s.id);
            MuLoadCover(s);
        }

        private static bool IsFlacData(byte[] b)
        {
            return b != null && b.Length > 4
                && b[0] == (byte)'f' && b[1] == (byte)'L' && b[2] == (byte)'a' && b[3] == (byte)'C';
        }

        // 用 CSCore 的 FLAC 解码器把字节解成 PCM，再交给 Unity。
        // 只占「当前这一首」的内存，切歌时随 muClip 一起 Destroy。
        // 分帧解码：一根 4 分钟的歌有 2000 万采样，一口气解完会冻住 3~8 秒。
        // 每 24 块让出一帧，界面至少还能刷「解码 45%」。
        // 注意：C# 不允许在带 catch 的 try 里 yield，所以这里用 try/finally，
        // 异常交给外层（clip 为 null 会自动退回标准音质）。
        private IEnumerator FlacToClipCo(byte[] raw, string name, Action<AudioClip> done)
        {
            string tmp = Path.Combine(Path.GetTempPath(), "ncm_" + DateTime.Now.Ticks + ".flac");
            AudioClip clip = null;
            bool ok = false;
            try { File.WriteAllBytes(tmp, raw); ok = true; }
            catch (Exception e) { Logger.LogWarning("[NCM] flac temp: " + e.Message); }

            if (ok)
            {
                try
                {
                    using (CSCore.Codecs.FLAC.FlacFile f = new CSCore.Codecs.FLAC.FlacFile(tmp))
                    {
                        CSCore.WaveFormat fmt = f.WaveFormat;
                        int ch = Mathf.Max(1, fmt.Channels);
                        int sr = fmt.SampleRate > 0 ? fmt.SampleRate : 44100;
                        int bps = fmt.BitsPerSample > 0 ? fmt.BitsPerSample : 16;
                        int bytesPerSample = Mathf.Max(2, bps / 8);
                        long totalBytes = f.Length;
                        if (totalBytes <= 0) totalBytes = (long)raw.Length * 12;
                        int frames = (int)Math.Min((long)totalBytes / (bytesPerSample * ch), 20000000L);
                        if (frames > 0)
                        {
                            float[] data = new float[frames * ch];
                            byte[] buf = new byte[65536 - (65536 % (bytesPerSample * ch))];
                            int pos = 0, n, blocks = 0;
                            while ((n = f.Read(buf, 0, buf.Length)) > 0)
                            {
                                if (bytesPerSample == 3)
                                {
                                    for (int i = 0; i + 2 < n && pos < data.Length; i += 3)
                                    {
                                        int sv = buf[i] | (buf[i + 1] << 8) | ((sbyte)buf[i + 2] << 16);
                                        data[pos++] = sv / 8388608f;
                                    }
                                }
                                else
                                {
                                    for (int i = 0; i + 1 < n && pos < data.Length; i += 2)
                                    {
                                        short sv = (short)(buf[i] | (buf[i + 1] << 8));
                                        data[pos++] = sv / 32768f;
                                    }
                                }
                                if ((++blocks % 24) == 0)
                                {
                                    muStatus = "解码 " + Mathf.Clamp((int)(pos * 100f / data.Length), 0, 99) + "%";
                                    yield return null;
                                }
                            }
                            if (pos > 0)
                            {
                                if (pos < data.Length) Array.Resize(ref data, pos);
                                int realFrames = pos / ch;
                                if (realFrames > 0)
                                {
                                    clip = AudioClip.Create(name == null ? "flac" : name, realFrames, ch, sr, false);
                                    clip.SetData(data, 0);
                                }
                            }
                        }
                    }
                }
                finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
            }
            if (done != null) done(clip);
        }

        private void MuEnsureAudio()
        {
            if (muSrc != null) return;
            try
            {
                muSrc = gameObject.GetComponent<AudioSource>();
                if (muSrc == null) muSrc = gameObject.AddComponent<AudioSource>();
                muSrc.playOnAwake = false;
                muSrc.loop = false;
                muSrc.spatialBlend = 0f;
                muSrc.volume = muVol;
            }
            catch (Exception e) { muStatus = e.Message; }
        }

        // ================= 数据加载 =================
        private void MuSearch()
        {
            string q = (muQuery == null) ? "" : muQuery.Trim();
            if (q.Length == 0) { muStatus = "先输入歌名或歌手"; return; }
            if (muListBusy) return;
            StartCoroutine(MuSearchCo(q));
        }

        private IEnumerator MuSearchCo(string q)
        {
            muListBusy = true;
            muStatus = "搜索中…";
            muSongs.Clear();
            muIdx = -1;
            muTryIdx = -1;
            muScroll = Vector2.zero;
            muListName = q;

            List<Song> res = null; string err = null;
            if (IsQqMusic)
                yield return QqSearch(q, 40, delegate (List<Song> l, string e) { res = l; err = e; });
            else
                yield return NcmSearch(q, 40, delegate (List<Song> l, string e) { res = l; err = e; });

            muListBusy = false;
            if (err != null) { muStatus = err; yield break; }
            if (res == null || res.Count == 0) { muStatus = "没有找到，换个词"; yield break; }
            muSongs.AddRange(res);
            muStatus = "共 " + res.Count + " 首";
            muView = 0;
        }

        private void MuLoadPlaylists()
        {
            if (muListBusy) return;
            StartCoroutine(MuLoadPlaylistsCo());
        }

        private IEnumerator MuLoadPlaylistsCo()
        {
            muListBusy = true;
            List<Playlist> res = null; string err = null;
            if (IsQqMusic)
                yield return QqMyPlaylists(delegate (List<Playlist> l, string e) { res = l; err = e; });
            else
                yield return NcmMyPlaylists(delegate (List<Playlist> l, string e) { res = l; err = e; });
            muListBusy = false;
            if (err != null) { muStatus = err; yield break; }
            muLists.Clear();
            if (res != null) muLists.AddRange(res);
        }

        private void MuOpenPlaylist(Playlist p)
        {
            if (p == null || muListBusy) return;
            StartCoroutine(MuOpenPlaylistCo(p));
        }

        private IEnumerator MuOpenPlaylistCo(Playlist p)
        {
            muListBusy = true;
            muStatus = "读取歌单…";
            List<Song> res = null; string err = null;
            if (IsQqMusic)
                yield return QqPlaylistSongs(p.id, delegate (List<Song> l, string e) { res = l; err = e; });
            else
                yield return NcmPlaylistSongs(p.id, delegate (List<Song> l, string e) { res = l; err = e; });
            muListBusy = false;
            Logger.LogInfo("[MUSIC] open playlist " + p.id + " (" + p.name + ") -> "
                + (res == null ? 0 : res.Count) + " songs, err=" + (err ?? "ok"));
            if (err != null || res == null || res.Count == 0)
            {
                muStatus = string.IsNullOrEmpty(err) ? "歌单为空或需登录后查看" : err;
                yield break;
            }
            muSongs.Clear();
            muSongs.AddRange(res);
            muIdx = -1;
            muTryIdx = -1;
            muScroll = Vector2.zero;
            muListName = p.name;
            muStatus = p.name + " · " + res.Count + " 首";
            muView = 0;
        }

        private void MuLoadLyric(long id)
        {
            if (muLyricFor == id) return;
            muLyricFor = id;
            muLyric.Clear();
            StartCoroutine(MuLoadLyricCo(id));
        }

        private IEnumerator MuLoadLyricCo(long id)
        {
            string ly = null; string err = null;
            Song curS = (muIdx >= 0 && muIdx < muSongs.Count && muSongs[muIdx].id == id) ? muSongs[muIdx] : null;
            if (curS != null && curS.isQq)
                yield return QqLyric(curS, delegate (string s, string e) { ly = s; err = e; });
            else
                yield return NcmLyric(id, delegate (string s, string e) { ly = s; err = e; });
            if (muLyricFor != id || string.IsNullOrEmpty(ly)) yield break;
            ParseLrc(ly);
        }

        private void ParseLrc(string text)
        {
            muLyric.Clear();
            string[] lines = text.Replace("\r", "").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string ln = lines[i];
                int a = ln.IndexOf('[');
                int b = ln.IndexOf(']');
                if (a < 0 || b < a) continue;
                string stamp = ln.Substring(a + 1, b - a - 1);
                string txt = ln.Substring(b + 1).Trim();
                if (txt.Length == 0) continue;
                float t = 0f;
                try
                {
                    string[] p = stamp.Split(':');
                    if (p.Length >= 2)
                        t = float.Parse(p[0], System.Globalization.CultureInfo.InvariantCulture) * 60f +
                            float.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture);
                }
                catch { continue; }
                LyricLine l = new LyricLine();
                l.t = t;
                l.s = txt;
                muLyric.Add(l);
            }
        }

        // ================= 封面 =================
        private int muCoverInflight = 0;
        private const int MU_COVER_MAX = 4;

        private Texture2D MuCover(Song s)
        {
            if (s == null) return null;
            Texture2D t;
            if (muCovers.TryGetValue(s.id, out t) && t != null) return t;
            // 首次搜出 40 首时，每帧给 40 行各发一个封面请求会把主线程卡住一下。
            // muPendingId 只防重复不防并发，所以再加一个最多 4 个的闸门，其余下一帧再来。
            if (!string.IsNullOrEmpty(s.picUrl) && !muPendingId.Contains(s.id)
                && muCoverInflight < MU_COVER_MAX)
            {
                muPendingId.Add(s.id);
                muCoverInflight++;
                StartCoroutine(MuLoadCoverCo(s));
            }
            return null;
        }

        private void MuLoadCover(Song s) { muCoverInflight++; StartCoroutine(MuLoadCoverCo(s)); }

        private void MuDropOneCover()
        {
            long drop = -1;
            foreach (long k in muCovers.Keys) { drop = k; break; }
            if (drop < 0) return;
            Texture2D oldCover;
            if (muCovers.TryGetValue(drop, out oldCover) && oldCover != null) Destroy(oldCover);
            muCovers.Remove(drop);
        }

        private IEnumerator MuLoadCoverCo(Song s)
        {
            try
            {
                if (s == null || string.IsNullOrEmpty(s.picUrl)) yield break;
                if (muCovers.ContainsKey(s.id) && muCovers[s.id] != null) yield break;

                string u = s.picUrl;
                if (u.StartsWith("http://")) u = "https://" + u.Substring(7);
                if (u.IndexOf("?") < 0) u += "?param=200y200";
                UnityWebRequest req = UnityWebRequestTexture.GetTexture(u);
                try { req.SetRequestHeader("Referer", "https://music.163.com/"); } catch { }
                req.timeout = 15;
                yield return req.SendWebRequest();
                if (!req.isNetworkError && !req.isHttpError)
                {
                    try
                    {
                        Texture2D raw = DownloadHandlerTexture.GetContent(req);
                        if (raw != null)
                        {
                            if (muCovers.Count >= 32) MuDropOneCover();
                            muCovers[s.id] = MuCircleTex(raw);
                            Destroy(raw);   // 原图不释放会一直挂在显存里
                        }
                    }
                    catch { }
                }
                try { req.Dispose(); } catch { }
            }
            finally
            {
                muCoverInflight = Mathf.Max(0, muCoverInflight - 1);
            }
        }

        private Texture2D MuCoverUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;
            long key = url.GetHashCode();
            Texture2D t;
            if (muCovers.TryGetValue(key, out t) && t != null) return t;
            // 不加去重的话，OnGUI 每帧都会为同一张图再发一次请求 → 178 个歌单把队列打爆
            if (!muPendingUrl.Contains(key))
            {
                muPendingUrl.Add(key);
                StartCoroutine(MuLoadCoverUrlCo(url, key));
            }
            return null;
        }

        private IEnumerator MuLoadCoverUrlCo(string url, long key)
        {
            if (muCovers.ContainsKey(key) && muCovers[key] != null) yield break;
            string u = url;
            if (u.StartsWith("http://")) u = "https://" + u.Substring(7);
            if (u.IndexOf("?") < 0) u += "?param=120y120";
            UnityWebRequest req = UnityWebRequestTexture.GetTexture(u);
            try { req.SetRequestHeader("Referer", "https://music.163.com/"); } catch { }
            req.timeout = 15;
            yield return req.SendWebRequest();
            if (!req.isNetworkError && !req.isHttpError)
            {
                try
                {
                    Texture2D raw = DownloadHandlerTexture.GetContent(req);
                    if (raw != null) muCovers[key] = MuRoundTexFrom(raw, 8);
                }
                catch { }
            }
            try { req.Dispose(); } catch { }
        }

        // 把外部纹理裁成圆角方形（列表封面，128 见方，网易云列表就是圆角方图）
        private Texture2D MuCircleTex(Texture2D src)
        {
            int n = 128;
            int rad = 20;
            Texture2D dst = new Texture2D(n, n, TextureFormat.RGBA32, false);
            Color[] px = new Color[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    Color c = src.GetPixelBilinear((x + 0.5f) / n, (y + 0.5f) / n);
                    float a = 1f;
                    int dx = Mathf.Min(x, n - 1 - x), dy = Mathf.Min(y, n - 1 - y);
                    if (dx < rad || dy < rad)
                    {
                        float cx = (dx < rad) ? (rad - dx) : 0f;
                        float cy = (dy < rad) ? (rad - dy) : 0f;
                        float d = Mathf.Sqrt(cx * cx + cy * cy);
                        a = Mathf.Clamp01(rad - d + 0.5f);
                    }
                    c.a = a;
                    px[y * n + x] = c;
                }
            dst.SetPixels(px);
            dst.Apply();
            return dst;
        }

        private Texture2D MuRoundTexFrom(Texture2D src, int radius)
        {
            int n = 96;
            Texture2D dst = new Texture2D(n, n, TextureFormat.RGBA32, false);
            Color[] px = new Color[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    Color c = src.GetPixelBilinear((x + 0.5f) / n, (y + 0.5f) / n);
                    float a = 1f;
                    int dx = Mathf.Min(x, n - 1 - x), dy = Mathf.Min(y, n - 1 - y);
                    if (dx < radius || dy < radius)
                    {
                        float cx = (dx < radius) ? (radius - dx) : 0f;
                        float cy = (dy < radius) ? (radius - dy) : 0f;
                        float d = Mathf.Sqrt(cx * cx + cy * cy);
                        a = Mathf.Clamp01(radius - d + 0.5f);
                    }
                    c.a = a;
                    px[y * n + x] = c;
                }
            dst.SetPixels(px);
            dst.Apply();
            return dst;
        }

        // 黑胶盘：黑圆 + 若干圈灰纹 + 中心白圈
        private Texture2D MuMakeVinyl(int n)
        {
            if (n < 64) n = 128;
            Texture2D t = new Texture2D(n, n, TextureFormat.RGBA32, false);
            Color[] px = new Color[n * n];
            float r = n / 2f;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float dx = x - r + 0.5f, dy = y - r + 0.5f;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    if (d > r - 0.5f) { px[y * n + x] = new Color(0, 0, 0, 0); continue; }
                    float ring = Mathf.Sin(d * 0.85f) * 0.5f + 0.5f;
                    float v = 0.055f + ring * 0.055f;
                    if (d > r * 0.86f) v = 0.10f;
                    if (d < r * 0.30f) { px[y * n + x] = new Color(0.10f, 0.10f, 0.11f, 1f); continue; }
                    px[y * n + x] = new Color(v, v, v * 1.05f, 1f);
                }
            t.SetPixels(px);
            t.Apply();
            return t;
        }

        // ================= 绘图小工具 =================
        private void FillRound(Rect r, Color c)
        {
            Color oc = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, tCard);
            GUI.color = oc;
        }

        private void FillGrad(Rect r, Color a, Color b)
        {
            int steps = 24;
            for (int i = 0; i < steps; i++)
            {
                float f = i / (float)(steps - 1);
                Color c = Color.Lerp(a, b, f);
                c.a = 1f;
                Color oc = GUI.color;
                GUI.color = c;
                GUI.DrawTexture(new Rect(r.x, r.y + r.height * i / steps, r.width, r.height / steps + 1f), tCardWhite);
                GUI.color = oc;
            }
        }

        private static string MuMmSs(int ms)
        {
            if (ms < 0) ms = 0;
            int sec = ms / 1000;
            return (sec / 60).ToString("00") + ":" + (sec % 60).ToString("00");
        }

        private void MuSetVolume(float v)
        {
            muVol = Mathf.Clamp01(v);
            if (muSrc != null) muSrc.volume = muVol;
            try { if (muVolCfg != null) { muVolCfg.Value = muVol; Config.Save(); } } catch { }
        }

        private void MuOpenClient()
        {
            try
            {
                System.Diagnostics.Process[] ps = System.Diagnostics.Process.GetProcessesByName("cloudmusic");
                if (ps != null && ps.Length > 0)
                {
                    SetForegroundSafe(ps[0].MainWindowHandle);
                    return;
                }
                string exe = (musicPathCfg == null) ? "" : (musicPathCfg.Value ?? "");
                if (string.IsNullOrEmpty(exe) || !System.IO.File.Exists(exe)) exe = MuGuessClientExe();
                if (musicPathCfg != null && !string.IsNullOrEmpty(musicPathCfg.Value)) exe = musicPathCfg.Value;
                if (!string.IsNullOrEmpty(exe) && System.IO.File.Exists(exe))
                {
                    System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo(exe);
                    psi.WindowStyle = System.Diagnostics.ProcessWindowStyle.Minimized;
                    System.Diagnostics.Process.Start(psi);
                }
                else muStatus = "没找到客户端：" + exe;
            }
            catch (Exception e) { muStatus = e.Message; }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        // 网易云客户端的常见安装位置（不再写死某个人机器上的盘符）
        private static string MuGuessClientExe()
        {
            try
            {
                string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                string[] cand = new string[] {
                    pf + "\\CloudMusic\\cloudmusic.exe",
                    pf86 + "\\CloudMusic\\cloudmusic.exe",
                    pf + "\\Netease\\CloudMusic\\cloudmusic.exe",
                    pf86 + "\\Netease\\CloudMusic\\cloudmusic.exe",
                    "C:////CloudMusic////cloudmusic.exe",
                    "D:////CloudMusic////cloudmusic.exe",
                };
                for (int i = 0; i < cand.Length; i++)
                    if (!string.IsNullOrEmpty(cand[i]) && System.IO.File.Exists(cand[i])) return cand[i];
            }
            catch { }
            return "";
        }

        private void SetForegroundSafe(IntPtr h)
        {
            try { if (h != IntPtr.Zero) SetForegroundWindow(h); } catch { }
        }
    }
}
