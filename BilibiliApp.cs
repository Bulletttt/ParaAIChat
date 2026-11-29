// BilibiliApp.cs —— 平板版「B站」客户端（page 35）+ 桌面画中画悬浮小窗（PiP）
// 功能：
// 1) 官方 Web 二维码扫码登录（SESSDATA / bili_jct / DedeUserID 持久化至 ParaAIChat.data/bili_session.json）；
// 2) 首页推荐 / 关注动态 / 稍后再看 / 历史记录 / 全站搜索（支持直接搜 BV 号）；
// 3) 内置 127.0.0.1 轻量流式视频代理 + Unity VideoPlayer 原生播放（带声音、进度条拖动、倍速、音量）；
// 4) 实时弹幕拉取与渲染（自动解压 B 站 deflate XML 弹幕流）；
// 5) 画中画悬浮小窗（关掉手机/平板后依然浮在游戏画面角落，可自由拖拽、三档调大小、暂停/拖进度/弹幕/静音）。

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.Video;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        // ================= 对外状态（供 GameUiGuard / UpdateUiShield 拦截悬浮小窗点击） =================
        public static bool BiliPipOpen = false;
        public static Rect BiliPipScreenRect = new Rect(0, 0, 0, 0);

        private bool biliTabletMode = true;

        private const string BILI_UA = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36";

        // ================= 登录态 =================
        private bool biliSessLoaded = false;
        private string biliSessData = "";
        private string biliJct = "";
        private string biliUid = "";
        private string biliUserName = "";
        private string biliUserFace = "";
        private int biliUserLevel = 0;
        private string biliUserCoins = "0";
        private string biliUserBCoins = "0";
        private int biliStatFollowing = 0;
        private int biliStatFollower = 0;
        private int biliStatDynamic = 0;
        private Texture2D biliUserAvatar = null;
        private Texture2D biliScrimTex = null;
        private Texture2D biliProfShadowTex = null;
        private bool biliProfShadowDark = false;
        private bool biliQrOpen = false;
        private string biliQrKey = "";
        private string biliQrStatus = "";
        private Texture2D biliQrTex = null;
        private int biliQrGen = 0;

        // ================= 列表与视频数据 =================
        private class BiliItem
        {
            public string bvid = "";
            public long cid = 0;
            public string title = "";
            public string author = "";
            public string pic = "";
            public string duration = "";
            public string stat = "";
        }

        private class BiliDanmu
        {
            public float time = 0f;
            public string text = "";
            public Color color = Color.white;
            public int lane = 0;
        }

        private int biliTab = 0; // 0=推荐 / 1=动态 / 2=稍后再看 / 3=历史 / 4=搜索 / 5=收藏 / 6=关注
        private string biliSearchText = "";
        private bool biliLoading = false;
        private bool biliLoadingMore = false;
        private bool biliHasMore = true;
        private string biliErr = "";
        private readonly List<BiliItem> biliItems = new List<BiliItem>();
        private Vector2 biliFeedScroll = Vector2.zero;
        private int biliFeedGen = 0;
        private int biliPageIdx = 1;
        private string biliDynOffset = "";
        private long biliHistMax = 0;
        private long biliHistViewAt = 0;

        // 收藏夹 & 已关注 UP 主 & 头像弹层
        private class BiliFavFolder { public long id = 0; public string title = ""; public int count = 0; }
        private class BiliUpItem { public long mid = 0; public string name = ""; public string sign = ""; public string face = ""; }
        private readonly List<BiliFavFolder> biliFavFolders = new List<BiliFavFolder>();
        private int biliFavFolderIdx = 0;
        private readonly List<BiliUpItem> biliFollowings = new List<BiliUpItem>();
        private bool biliUserMenuOpen = false;
        private float biliLogoutConfirmUntil = 0f;

        // 搜索历史（持久化至 bili_search_history.json）与实时搜索联想
        private readonly List<string> biliSearchHistory = new List<string>();
        private bool biliSearchHistLoaded = false;
        private readonly List<string> biliSuggests = new List<string>();
        private bool biliSearchDropOpen = false;
        private string biliLastSuggestTerm = "";
        private float biliSuggestDueAt = -1f;
        private int biliSuggestGen = 0;

        // WBI 签名密钥（从 /x/web-interface/nav 自动获取，保证首页推荐 100% 可刷！）
        private string biliWbiImgKey = "";
        private string biliWbiSubKey = "";
        private static readonly int[] BiliMixinTab = new int[]
        {
            46, 47, 18, 2, 53, 8, 23, 32, 15, 50, 10, 31, 58, 3, 45, 35,
            27, 43, 5, 49, 33, 9, 42, 19, 29, 28, 14, 39, 12, 38, 41, 13,
            37, 48, 7, 16, 24, 55, 40, 61, 26, 17, 0, 1, 60, 51, 30, 4,
            22, 25, 54, 21, 56, 59, 6, 63, 57, 62, 11, 36, 20, 34, 44, 52
        };

        // 封面缩略图缓存
        private readonly Dictionary<string, Texture2D> biliThumbs = new Dictionary<string, Texture2D>();
        private readonly HashSet<string> biliThumbLoading = new HashSet<string>();
        private readonly List<string> biliThumbOrder = new List<string>();
        private int biliThumbActive = 0;

        // ================= 播放器与弹幕 =================
        private bool biliInPlayer = false;
        private BiliItem biliCurItem = null;
        private string biliPlayStatus = "";
        private int biliPlayGen = 0;
        private GameObject biliPlayerGo = null;
        private VideoPlayer biliVp = null;
        private AudioSource biliAudio = null;
        private RenderTexture biliRt = null;
        private float biliVolume = 0.8f;
        private bool biliMuted = false;
        private int biliSpeedIdx = 1; // 0.75 / 1.0 / 1.25 / 1.5 / 2.0
        private static readonly float[] BiliSpeeds = new float[] { 0.75f, 1.0f, 1.25f, 1.5f, 2.0f };
        private bool biliDanmuOn = true;
        private readonly List<BiliDanmu> biliDanmus = new List<BiliDanmu>();

        // ================= 悬浮画中画小窗 =================
        private int biliPipSizeIdx = 1; // 0=小(320×180) / 1=中(440×248) / 2=大(580×326)
        private float biliPipX = -1f;
        private float biliPipY = -1f;
        private bool biliPipDragging = false;
        private Vector2 biliPipDragOff = Vector2.zero;

        // ================= 本地流式视频转发代理（仅监听 127.0.0.1） =================
        private TcpListener biliProxyListener = null;
        private Thread biliProxyThread = null;
        private volatile bool biliProxyRunning = false;
        private int biliProxyPort = 0;
        private volatile string biliProxyTargetUrl = "";
        private volatile string biliProxyCookie = "";
        private int biliProxyToken = 0;

        // ================= 会话读写 =================
        private static string BiliSessionPath()
        {
            return Path.Combine(Path.Combine(BepInEx.Paths.PluginPath, "ParaAIChat.data"), "bili_session.json");
        }

        private static string BiliSearchHistPath()
        {
            return Path.Combine(Path.Combine(BepInEx.Paths.PluginPath, "ParaAIChat.data"), "bili_search_history.json");
        }

        private void BiliLoadSearchHistory()
        {
            if (biliSearchHistLoaded) return;
            biliSearchHistLoaded = true;
            biliSearchHistory.Clear();
            try
            {
                string p = BiliSearchHistPath();
                if (!File.Exists(p)) return;
                JArray arr = JArray.Parse(File.ReadAllText(p, Encoding.UTF8));
                for (int i = 0; i < arr.Count && biliSearchHistory.Count < 16; i++)
                {
                    string s = ((string)arr[i] ?? "").Trim();
                    if (s.Length > 0 && !biliSearchHistory.Contains(s)) biliSearchHistory.Add(s);
                }
            }
            catch { }
        }

        private void BiliSaveSearchHistory()
        {
            try
            {
                string p = BiliSearchHistPath();
                string dir = Path.GetDirectoryName(p);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                JArray arr = new JArray();
                for (int i = 0; i < biliSearchHistory.Count; i++) arr.Add(biliSearchHistory[i]);
                File.WriteAllText(p, arr.ToString(Newtonsoft.Json.Formatting.Indented), Encoding.UTF8);
            }
            catch { }
        }

        private void BiliRecordSearchHistory(string kw)
        {
            string k = (kw ?? "").Trim();
            if (k.Length == 0) return;
            BiliLoadSearchHistory();
            biliSearchHistory.Remove(k);
            biliSearchHistory.Insert(0, k);
            while (biliSearchHistory.Count > 16) biliSearchHistory.RemoveAt(biliSearchHistory.Count - 1);
            BiliSaveSearchHistory();
        }

        private void BiliExecuteSearch(string kw)
        {
            string k = (kw ?? "").Trim();
            biliSearchText = k;
            biliSearchDropOpen = false;
            biliQuickTag = "";
            if (k.Length == 0) return;
            BiliRecordSearchHistory(k);
            BiliLoadFeed(4);
        }

        private IEnumerator BiliFetchSuggestCo(string term, int gen)
        {
            string url = "https://s.search.bilibili.com/main/suggest?term=" + Uri.EscapeDataString(term) + "&main_ver=v1";
            using (UnityWebRequest req = BiliCreateGet(url))
            {
                yield return req.SendWebRequest();
                if (gen != biliSuggestGen) yield break;
                if (req.result != UnityWebRequest.Result.Success) yield break;
                List<string> list = new List<string>();
                try
                {
                    JObject jo = JObject.Parse(req.downloadHandler.text);
                    JToken res = jo["result"];
                    JArray tags = res != null ? (res["tag"] as JArray) : null;
                    if (tags != null)
                    {
                        for (int i = 0; i < tags.Count && list.Count < 8; i++)
                        {
                            string v = tags[i]["value"] != null ? BiliStripHtml((string)tags[i]["value"]) : "";
                            if (v.Length > 0 && !list.Contains(v)) list.Add(v);
                        }
                    }
                }
                catch { }
                biliSuggests.Clear();
                biliSuggests.AddRange(list);
            }
        }

        private string BiliCookieHeader()
        {
            if (string.IsNullOrEmpty(biliSessData)) return "";
            StringBuilder sb = new StringBuilder();
            sb.Append("SESSDATA=").Append(biliSessData);
            if (!string.IsNullOrEmpty(biliJct)) sb.Append("; bili_jct=").Append(biliJct);
            if (!string.IsNullOrEmpty(biliUid)) sb.Append("; DedeUserID=").Append(biliUid);
            return sb.ToString();
        }

        private bool BiliLoggedIn()
        {
            return !string.IsNullOrEmpty(biliSessData);
        }

        private void BiliLoadSession()
        {
            if (biliSessLoaded) return;
            biliSessLoaded = true;
            try
            {
                string p = BiliSessionPath();
                if (!File.Exists(p)) return;
                JObject jo = JObject.Parse(File.ReadAllText(p, Encoding.UTF8));
                biliSessData = jo["sessdata"] != null ? (string)jo["sessdata"] : "";
                biliJct = jo["bili_jct"] != null ? (string)jo["bili_jct"] : "";
                biliUid = jo["uid"] != null ? (string)jo["uid"] : "";
                biliUserName = jo["uname"] != null ? (string)jo["uname"] : "";
            }
            catch { }
        }

        private void BiliSaveSession()
        {
            try
            {
                string p = BiliSessionPath();
                string dir = Path.GetDirectoryName(p);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                JObject jo = new JObject();
                jo["sessdata"] = biliSessData ?? "";
                jo["bili_jct"] = biliJct ?? "";
                jo["uid"] = biliUid ?? "";
                jo["uname"] = biliUserName ?? "";
                File.WriteAllText(p, jo.ToString(Newtonsoft.Json.Formatting.Indented), Encoding.UTF8);
            }
            catch { }
        }

        private void BiliLogout()
        {
            biliSessData = "";
            biliJct = "";
            biliUid = "";
            biliUserName = "";
            BiliSaveSession();
            BiliLoadFeed(biliTab);
        }

        private void OpenBilibiliApp()
        {
            BiliLoadSession();
            biliErr = "";
            page = 35;
            if (BiliLoggedIn() && string.IsNullOrEmpty(biliUserName))
                StartCoroutine(BiliFetchNavCo());
            if (biliItems.Count == 0 && !biliLoading)
                BiliLoadFeed(biliTab);
        }

        private UnityWebRequest BiliCreateGet(string url)
        {
            UnityWebRequest req = UnityWebRequest.Get(url);
            req.timeout = 20;
            req.SetRequestHeader("User-Agent", BILI_UA);
            req.SetRequestHeader("Referer", "https://www.bilibili.com/");
            string ck = BiliCookieHeader();
            if (!string.IsNullOrEmpty(ck)) req.SetRequestHeader("Cookie", ck);
            return req;
        }

        // ================= 二维码扫码登录 =================
        private void BiliStartQrLogin()
        {
            biliQrOpen = true;
            biliQrGen++;
            biliQrStatus = "正在获取 B 站登录二维码…";
            if (biliQrTex != null) { Destroy(biliQrTex); biliQrTex = null; }
            StartCoroutine(BiliQrLoginCo(biliQrGen));
        }

        private static string BiliQueryParam(string url, string key)
        {
            if (string.IsNullOrEmpty(url)) return "";
            int q = url.IndexOf('?');
            if (q < 0) return "";
            string[] parts = url.Substring(q + 1).Split('&');
            for (int i = 0; i < parts.Length; i++)
            {
                int eq = parts[i].IndexOf('=');
                if (eq <= 0) continue;
                string k = parts[i].Substring(0, eq);
                if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
                    return Uri.UnescapeDataString(parts[i].Substring(eq + 1));
            }
            return "";
        }

        private IEnumerator BiliQrLoginCo(int gen)
        {
            using (UnityWebRequest req = BiliCreateGet("https://passport.bilibili.com/x/passport-login/web/qrcode/generate"))
            {
                yield return req.SendWebRequest();
                if (gen != biliQrGen || !biliQrOpen) yield break;
                if (req.result != UnityWebRequest.Result.Success)
                {
                    biliQrStatus = "获取二维码失败：" + req.error;
                    yield break;
                }
                string qrUrl = "";
                try
                {
                    JObject jo = JObject.Parse(req.downloadHandler.text);
                    qrUrl = (string)jo["data"]["url"];
                    biliQrKey = (string)jo["data"]["qrcode_key"];
                }
                catch
                {
                    biliQrStatus = "二维码接口返回异常";
                    yield break;
                }

                try
                {
                    bool[,] m = QrEncoder.Encode(qrUrl);
                    if (m != null)
                    {
                        if (biliQrTex != null) Destroy(biliQrTex);
                        biliQrTex = QrMakeTexture(m, 8, 4);
                    }
                }
                catch { }
                biliQrStatus = "请打开手机「哔哩哔哩」扫一扫登录";
            }

            // 轮询扫码结果（使用 HttpWebRequest + CookieContainer，100% 完整捕获 Set-Cookie 中的 SESSDATA / bili_jct / DedeUserID！）
            float deadline = Time.realtimeSinceStartup + 180f;
            while (gen == biliQrGen && biliQrOpen && Time.realtimeSinceStartup < deadline)
            {
                yield return new WaitForSecondsRealtime(2.2f);
                if (gen != biliQrGen || !biliQrOpen) yield break;

                bool done = false;
                string pollBody = "";
                string ckSd = "", ckBj = "", ckDu = "";
                string pollUrl = "https://passport.bilibili.com/x/passport-login/web/qrcode/poll?qrcode_key=" + Uri.EscapeDataString(biliQrKey);

                ThreadPool.QueueUserWorkItem(delegate
                {
                    try
                    {
                        CookieContainer jar = new CookieContainer();
                        HttpWebRequest hreq = (HttpWebRequest)WebRequest.Create(pollUrl);
                        hreq.Method = "GET";
                        hreq.UserAgent = BILI_UA;
                        hreq.Referer = "https://www.bilibili.com/";
                        hreq.Timeout = 10000;
                        hreq.CookieContainer = jar;
                        using (HttpWebResponse hresp = (HttpWebResponse)hreq.GetResponse())
                        {
                            using (StreamReader sr = new StreamReader(hresp.GetResponseStream(), Encoding.UTF8))
                                pollBody = sr.ReadToEnd();

                            // 1) 从 CookieContainer 直接取（最稳）
                            CookieCollection ccs = jar.GetCookies(new Uri("https://www.bilibili.com/"));
                            foreach (Cookie c in ccs)
                            {
                                if (string.Equals(c.Name, "SESSDATA", StringComparison.OrdinalIgnoreCase)) ckSd = c.Value;
                                else if (string.Equals(c.Name, "bili_jct", StringComparison.OrdinalIgnoreCase)) ckBj = c.Value;
                                else if (string.Equals(c.Name, "DedeUserID", StringComparison.OrdinalIgnoreCase)) ckDu = c.Value;
                            }
                            // 2) 再从原始 Set-Cookie 头兜底解析（兼容不同 Domain/Path 属性）
                            string[] scs = hresp.Headers.GetValues("Set-Cookie");
                            if (scs != null)
                            {
                                for (int i = 0; i < scs.Length; i++)
                                {
                                    string seg = scs[i] ?? "";
                                    int semi = seg.IndexOf(';');
                                    string kv = semi > 0 ? seg.Substring(0, semi) : seg;
                                    int eq = kv.IndexOf('=');
                                    if (eq <= 0) continue;
                                    string k = kv.Substring(0, eq).Trim();
                                    string v = kv.Substring(eq + 1).Trim();
                                    if (string.IsNullOrEmpty(ckSd) && string.Equals(k, "SESSDATA", StringComparison.OrdinalIgnoreCase)) ckSd = v;
                                    else if (string.IsNullOrEmpty(ckBj) && string.Equals(k, "bili_jct", StringComparison.OrdinalIgnoreCase)) ckBj = v;
                                    else if (string.IsNullOrEmpty(ckDu) && string.Equals(k, "DedeUserID", StringComparison.OrdinalIgnoreCase)) ckDu = v;
                                }
                            }
                        }
                    }
                    catch { }
                    finally { done = true; }
                });

                while (!done) yield return null;
                if (gen != biliQrGen || !biliQrOpen) yield break;
                if (string.IsNullOrEmpty(pollBody)) continue;

                try
                {
                    JObject jo = JObject.Parse(pollBody);
                    int code = jo["data"] != null && jo["data"]["code"] != null ? (int)jo["data"]["code"] : -1;
                    if (code == 86101) biliQrStatus = "请打开手机「哔哩哔哩」扫一扫登录";
                    else if (code == 86090) biliQrStatus = "已扫码！请在手机上点击「确认登录」";
                    else if (code == 86038) { biliQrStatus = "二维码已过期，请点下方刷新"; yield break; }
                    else if (code == 0)
                    {
                        string redir = jo["data"]["url"] != null ? (string)jo["data"]["url"] : "";
                        if (string.IsNullOrEmpty(ckSd)) ckSd = BiliQueryParam(redir, "SESSDATA");
                        if (string.IsNullOrEmpty(ckBj)) ckBj = BiliQueryParam(redir, "bili_jct");
                        if (string.IsNullOrEmpty(ckDu)) ckDu = BiliQueryParam(redir, "DedeUserID");
                        if (!string.IsNullOrEmpty(ckSd))
                        {
                            biliSessData = ckSd;
                            biliJct = ckBj;
                            biliUid = ckDu;
                            BiliSaveSession();
                            biliQrOpen = false;
                            biliQrStatus = "登录成功！";
                            StartCoroutine(BiliFetchNavCo());
                            BiliLoadFeed(biliTab);
                            yield break;
                        }
                        biliQrStatus = "登录成功但未取到凭证，请重试";
                        yield break;
                    }
                }
                catch { }
            }
        }

        private static string BiliExtractWbiKey(string url)
        {
            if (string.IsNullOrEmpty(url)) return "";
            int sl = url.LastIndexOf('/');
            string fn = sl >= 0 ? url.Substring(sl + 1) : url;
            int dot = fn.IndexOf('.');
            return dot > 0 ? fn.Substring(0, dot) : fn;
        }

        private string BiliSignWbi(SortedDictionary<string, string> parms)
        {
            string raw = (biliWbiImgKey ?? "") + (biliWbiSubKey ?? "");
            if (raw.Length < 64) return "";
            StringBuilder mk = new StringBuilder(32);
            for (int i = 0; i < 32; i++)
            {
                int idx = BiliMixinTab[i];
                if (idx < raw.Length) mk.Append(raw[idx]);
            }
            long wts = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            parms["wts"] = wts.ToString();

            StringBuilder qs = new StringBuilder();
            bool first = true;
            foreach (KeyValuePair<string, string> kv in parms)
            {
                if (!first) qs.Append('&');
                first = false;
                string v = (kv.Value ?? "").Replace("!", "").Replace("'", "").Replace("(", "").Replace(")", "").Replace("*", "");
                qs.Append(Uri.EscapeDataString(kv.Key)).Append('=').Append(Uri.EscapeDataString(v));
            }
            string toHash = qs.ToString() + mk.ToString();
            string wrid = "";
            using (MD5 md5 = MD5.Create())
            {
                byte[] hb = md5.ComputeHash(Encoding.UTF8.GetBytes(toHash));
                StringBuilder hs = new StringBuilder(32);
                for (int i = 0; i < hb.Length; i++) hs.Append(hb[i].ToString("x2"));
                wrid = hs.ToString();
            }
            return qs.ToString() + "&w_rid=" + wrid;
        }

        private IEnumerator BiliFetchNavCo()
        {
            using (UnityWebRequest req = BiliCreateGet("https://api.bilibili.com/x/web-interface/nav"))
            {
                yield return req.SendWebRequest();
                if (req.result != UnityWebRequest.Result.Success) yield break;
                try
                {
                    JObject jo = JObject.Parse(req.downloadHandler.text);
                    JToken d = jo["data"];
                    if (d != null)
                    {
                        if (d["isLogin"] != null && (bool)d["isLogin"] && d["uname"] != null)
                        {
                            biliUserName = (string)d["uname"];
                            if (d["level_info"] != null && d["level_info"]["current_level"] != null)
                                biliUserLevel = (int)d["level_info"]["current_level"];
                            if (d["money"] != null)
                                biliUserCoins = ((double)d["money"]).ToString("0.#");
                            if (d["wallet"] != null && d["wallet"]["bcoin_balance"] != null)
                                biliUserBCoins = ((double)d["wallet"]["bcoin_balance"]).ToString("0.#");
                            if (d["face"] != null)
                            {
                                biliUserFace = BiliFixUrl((string)d["face"]);
                                if (!string.IsNullOrEmpty(biliUserFace) && biliUserAvatar == null)
                                    StartCoroutine(BiliFetchUserAvatarCo(biliUserFace));
                            }
                            StartCoroutine(BiliFetchNavStatCo());
                            BiliSaveSession();
                        }
                        JToken wbi = d["wbi_img"];
                        if (wbi != null)
                        {
                            biliWbiImgKey = BiliExtractWbiKey((string)wbi["img_url"]);
                            biliWbiSubKey = BiliExtractWbiKey((string)wbi["sub_url"]);
                        }
                    }
                }
                catch { }
            }
        }

        // ================= 推荐 / 动态 / 稍后再看 / 历史 / 搜索 =================
        private static string BiliStripHtml(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length);
            bool inTag = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '<') { inTag = true; continue; }
                if (c == '>') { inTag = false; continue; }
                if (!inTag) sb.Append(c);
            }
            return sb.ToString().Replace("&amp;", "&").Replace("&quot;", "\"").Replace("&lt;", "<").Replace("&gt;", ">").Trim();
        }

        private static string BiliFmtDur(long sec)
        {
            if (sec <= 0) return "";
            long h = sec / 3600;
            long m = (sec % 3600) / 60;
            long s = sec % 60;
            return h > 0 ? (h + ":" + m.ToString("00") + ":" + s.ToString("00")) : (m.ToString("00") + ":" + s.ToString("00"));
        }

        private static string BiliFmtCount(long n)
        {
            if (n >= 10000) return (n / 10000f).ToString("0.0") + "万";
            return n.ToString();
        }

        private static string BiliFixUrl(string u)
        {
            if (string.IsNullOrEmpty(u)) return "";
            if (u.StartsWith("//")) return "https:" + u;
            if (u.StartsWith("http://")) return "https://" + u.Substring(7);
            return u;
        }

        private IEnumerator BiliFetchNavStatCo()
        {
            using (UnityWebRequest req = BiliCreateGet("https://api.bilibili.com/x/web-interface/nav/stat"))
            {
                yield return req.SendWebRequest();
                if (req.result != UnityWebRequest.Result.Success) yield break;
                try
                {
                    JObject jo = JObject.Parse(req.downloadHandler.text);
                    JToken d = jo["data"];
                    if (d != null)
                    {
                        if (d["following"] != null) biliStatFollowing = (int)d["following"];
                        if (d["follower"] != null) biliStatFollower = (int)d["follower"];
                        if (d["dynamic_count"] != null) biliStatDynamic = (int)d["dynamic_count"];
                    }
                }
                catch { }
            }
        }

        private IEnumerator BiliFetchUserAvatarCo(string url)
        {
            string jpgUrl = url.Contains("@") ? url : (url + "@96w_96h_1c.jpg");
            using (UnityWebRequest req = UnityWebRequestTexture.GetTexture(jpgUrl))
            {
                req.timeout = 12;
                req.SetRequestHeader("Referer", "https://www.bilibili.com/");
                req.SetRequestHeader("User-Agent", BILI_UA);
                yield return req.SendWebRequest();
                if (req.result == UnityWebRequest.Result.Success)
                {
                    Texture2D raw = DownloadHandlerTexture.GetContent(req);
                    if (raw != null)
                    {
                        // 裁成高清圆形头像，像 B 站网页版右上角那样！
                        int sz = Mathf.Min(raw.width, raw.height);
                        Texture2D circ = new Texture2D(sz, sz, TextureFormat.ARGB32, false);
                        circ.wrapMode = TextureWrapMode.Clamp;
                        circ.filterMode = FilterMode.Bilinear;
                        int ox = (raw.width - sz) / 2, oy = (raw.height - sz) / 2;
                        Color[] srcPx = raw.GetPixels(ox, oy, sz, sz);
                        Color[] dstPx = new Color[sz * sz];
                        float half = (sz - 1) * 0.5f;
                        for (int y = 0; y < sz; y++)
                        {
                            for (int x = 0; x < sz; x++)
                            {
                                float dx = x - half, dy = y - half;
                                float dist = Mathf.Sqrt(dx * dx + dy * dy);
                                float a = Mathf.Clamp01(half - dist + 0.5f);
                                Color c = srcPx[y * sz + x];
                                dstPx[y * sz + x] = new Color(c.r, c.g, c.b, c.a * a);
                            }
                        }
                        circ.SetPixels(dstPx);
                        circ.Apply(false, false);
                        Destroy(raw);
                        if (biliUserAvatar != null) Destroy(biliUserAvatar);
                        biliUserAvatar = circ;
                    }
                }
            }
        }

        private Texture2D GetBiliScrimTex()
        {
            if (biliScrimTex != null) return biliScrimTex;
            biliScrimTex = new Texture2D(1, 32, TextureFormat.ARGB32, false);
            biliScrimTex.wrapMode = TextureWrapMode.Clamp;
            biliScrimTex.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[32];
            for (int y = 0; y < 32; y++)
            {
                // y=0 在底边最深，y=31 在顶边全透明
                float t = 1f - (y / 31f);
                byte a = (byte)Mathf.Clamp(Mathf.RoundToInt(t * t * 185f), 0, 255);
                px[y] = new Color32(0, 0, 0, a);
            }
            biliScrimTex.SetPixels32(px);
            biliScrimTex.Apply(false, false);
            return biliScrimTex;
        }

        private string biliQuickTag = "";

        private void BiliLoadFeed(int tab)
        {
            biliTab = tab;
            biliFeedGen++;
            biliErr = "";
            biliFeedScroll = Vector2.zero;
            biliPageIdx = 1;
            biliDynOffset = "";
            biliHistMax = 0;
            biliHistViewAt = 0;
            biliHasMore = true;
            biliLoadingMore = false;
            StartCoroutine(BiliLoadFeedCo(tab, biliFeedGen, false));
        }

        private void BiliLoadMoreFeed()
        {
            if (biliLoading || biliLoadingMore || !biliHasMore || biliTab == 2) return;
            biliLoadingMore = true;
            StartCoroutine(BiliLoadFeedCo(biliTab, biliFeedGen, true));
        }

        private IEnumerator BiliLoadFeedCo(int tab, int gen, bool append)
        {
            if ((tab == 1 || tab == 2 || tab == 3 || tab == 5 || tab == 6) && !BiliLoggedIn())
            {
                if (!append) { biliItems.Clear(); biliFollowings.Clear(); }
                biliLoading = false;
                biliLoadingMore = false;
                biliHasMore = false;
                string tabName = (tab == 1 ? "关注动态" : (tab == 2 ? "稍后再看" : (tab == 3 ? "观看历史" : (tab == 5 ? "我的收藏" : "已关注 UP"))));
                biliErr = "请先点右上角「登录」扫码后再查看" + tabName;
                yield break;
            }

            // 5 = 我的收藏夹（先拉收藏夹列表，再拉选中收藏夹的视频）
            if (tab == 5)
            {
                if (!append) biliLoading = true; else biliLoadingMore = true;
                if (string.IsNullOrEmpty(biliUid))
                {
                    yield return BiliFetchNavCo();
                    if (gen != biliFeedGen) yield break;
                }
                if (biliFavFolders.Count == 0 && !string.IsNullOrEmpty(biliUid))
                {
                    using (UnityWebRequest fr = BiliCreateGet("https://api.bilibili.com/x/v3/fav/folder/created/list-all?up_mid=" + Uri.EscapeDataString(biliUid)))
                    {
                        yield return fr.SendWebRequest();
                        if (gen != biliFeedGen) yield break;
                        if (fr.result == UnityWebRequest.Result.Success)
                        {
                            try
                            {
                                JObject fjo = JObject.Parse(fr.downloadHandler.text);
                                JArray flist = fjo["data"] != null ? (fjo["data"]["list"] as JArray) : null;
                                if (flist != null)
                                {
                                    for (int i = 0; i < flist.Count; i++)
                                    {
                                        biliFavFolders.Add(new BiliFavFolder
                                        {
                                            id = flist[i]["id"] != null ? (long)flist[i]["id"] : 0,
                                            title = flist[i]["title"] != null ? (string)flist[i]["title"] : "收藏夹",
                                            count = flist[i]["media_count"] != null ? (int)flist[i]["media_count"] : 0
                                        });
                                    }
                                }
                            }
                            catch { }
                        }
                    }
                }
                if (biliFavFolders.Count == 0)
                {
                    biliLoading = false; biliLoadingMore = false; biliHasMore = false;
                    biliErr = "暂时没有读取到收藏夹";
                    yield break;
                }
                biliFavFolderIdx = Mathf.Clamp(biliFavFolderIdx, 0, biliFavFolders.Count - 1);
                long fid = biliFavFolders[biliFavFolderIdx].id;
                using (UnityWebRequest vr = BiliCreateGet("https://api.bilibili.com/x/v3/fav/resource/list?media_id=" + fid + "&pn=" + biliPageIdx + "&ps=20&platform=web"))
                {
                    yield return vr.SendWebRequest();
                    if (gen != biliFeedGen) yield break;
                    biliLoading = false; biliLoadingMore = false;
                    if (vr.result != UnityWebRequest.Result.Success) { if (!append) biliErr = "加载收藏失败：" + vr.error; yield break; }
                    List<BiliItem> fParsed = new List<BiliItem>();
                    try
                    {
                        JObject jo = JObject.Parse(vr.downloadHandler.text);
                        biliHasMore = jo["data"] != null && jo["data"]["has_more"] != null && (bool)jo["data"]["has_more"];
                        JArray arr = jo["data"] != null ? (jo["data"]["medias"] as JArray) : null;
                        if (arr != null)
                        {
                            for (int i = 0; i < arr.Count; i++)
                            {
                                JToken it = arr[i];
                                string bv = it["bvid"] != null ? (string)it["bvid"] : "";
                                if (string.IsNullOrEmpty(bv)) continue;
                                long play = it["cnt_info"] != null && it["cnt_info"]["play"] != null ? (long)it["cnt_info"]["play"] : 0;
                                fParsed.Add(new BiliItem
                                {
                                    bvid = bv,
                                    title = BiliStripHtml((string)it["title"]),
                                    author = it["upper"] != null ? (string)it["upper"]["name"] : "",
                                    pic = BiliFixUrl((string)it["cover"]),
                                    duration = BiliFmtDur(it["duration"] != null ? (long)it["duration"] : 0),
                                    stat = play > 0 ? (BiliFmtCount(play) + "播放") : "已收藏"
                                });
                            }
                        }
                        biliPageIdx++;
                    }
                    catch (Exception e) { if (!append) biliErr = "解析收藏夹失败：" + e.Message; yield break; }

                    if (!append) biliItems.Clear();
                    HashSet<string> fSeen = new HashSet<string>();
                    for (int i = 0; i < biliItems.Count; i++) fSeen.Add(biliItems[i].bvid);
                    for (int i = 0; i < fParsed.Count; i++) if (fSeen.Add(fParsed[i].bvid)) biliItems.Add(fParsed[i]);
                    if (biliItems.Count == 0 && !append) biliErr = "这个收藏夹里还没有视频～";
                }
                yield break;
            }

            // 6 = 已关注 UP 主列表
            if (tab == 6)
            {
                if (!append) biliLoading = true; else biliLoadingMore = true;
                if (string.IsNullOrEmpty(biliUid))
                {
                    yield return BiliFetchNavCo();
                    if (gen != biliFeedGen) yield break;
                }
                using (UnityWebRequest ur = BiliCreateGet("https://api.bilibili.com/x/relation/followings?vmid=" + Uri.EscapeDataString(biliUid) + "&pn=" + biliPageIdx + "&ps=24&order=desc"))
                {
                    yield return ur.SendWebRequest();
                    if (gen != biliFeedGen) yield break;
                    biliLoading = false; biliLoadingMore = false;
                    if (ur.result != UnityWebRequest.Result.Success) { if (!append) biliErr = "加载关注列表失败：" + ur.error; yield break; }
                    List<BiliUpItem> uParsed = new List<BiliUpItem>();
                    try
                    {
                        JObject jo = JObject.Parse(ur.downloadHandler.text);
                        JArray arr = jo["data"] != null ? (jo["data"]["list"] as JArray) : null;
                        biliHasMore = (arr != null && arr.Count >= 20);
                        if (arr != null)
                        {
                            for (int i = 0; i < arr.Count; i++)
                            {
                                JToken it = arr[i];
                                uParsed.Add(new BiliUpItem
                                {
                                    mid = it["mid"] != null ? (long)it["mid"] : 0,
                                    name = it["uname"] != null ? (string)it["uname"] : "",
                                    sign = it["sign"] != null ? (string)it["sign"] : "",
                                    face = BiliFixUrl((string)it["face"])
                                });
                            }
                        }
                        biliPageIdx++;
                    }
                    catch (Exception e) { if (!append) biliErr = "解析关注列表失败：" + e.Message; yield break; }

                    if (!append) biliFollowings.Clear();
                    HashSet<long> uSeen = new HashSet<long>();
                    for (int i = 0; i < biliFollowings.Count; i++) uSeen.Add(biliFollowings[i].mid);
                    for (int i = 0; i < uParsed.Count; i++) if (uSeen.Add(uParsed[i].mid)) biliFollowings.Add(uParsed[i]);
                    if (biliFollowings.Count == 0 && !append) biliErr = "还没有关注任何 UP 主～";
                }
                yield break;
            }

            // 如果在搜索框直接输了 BV 号，直接开播！
            if (tab == 4 && !append)
            {
                string kw = (biliSearchText ?? "").Trim();
                if (kw.Length == 0)
                {
                    biliItems.Clear();
                    biliLoading = false;
                    biliHasMore = false;
                    biliErr = "输入关键词或 BV 号按回车搜索";
                    yield break;
                }
                if ((kw.StartsWith("BV", StringComparison.OrdinalIgnoreCase)) && kw.Length >= 10 && kw.IndexOf(' ') < 0)
                {
                    BiliItem direct = new BiliItem { bvid = kw, title = kw };
                    BiliOpenVideo(direct);
                    yield break;
                }
            }

            if (!append) biliLoading = true;
            else biliLoadingMore = true;

            // 推荐页需要 WBI 签名：若还没拿到密钥先拉一次 nav
            if (tab == 0 && (string.IsNullOrEmpty(biliWbiImgKey) || string.IsNullOrEmpty(biliWbiSubKey)))
            {
                yield return BiliFetchNavCo();
                if (gen != biliFeedGen) yield break;
            }

            string url = "";
            bool usedPopularFallback = false;
            if (tab == 0)
            {
                SortedDictionary<string, string> p = new SortedDictionary<string, string>(StringComparer.Ordinal);
                p["fresh_type"] = "3";
                p["feed_version"] = "V8";
                p["fresh_idx"] = biliPageIdx.ToString();
                p["fresh_idx_1h"] = biliPageIdx.ToString();
                p["ps"] = "18";
                p["y_num"] = "5";
                string signed = BiliSignWbi(p);
                if (!string.IsNullOrEmpty(signed))
                    url = "https://api.bilibili.com/x/web-interface/wbi/index/top/feed/rcmd?" + signed;
                else
                {
                    usedPopularFallback = true;
                    url = "https://api.bilibili.com/x/web-interface/popular?ps=20&pn=" + biliPageIdx;
                }
            }
            else if (tab == 1)
            {
                url = "https://api.bilibili.com/x/polymer/web-dynamic/v1/feed/all?type=video"
                    + (append && !string.IsNullOrEmpty(biliDynOffset) ? ("&offset=" + Uri.EscapeDataString(biliDynOffset)) : "");
            }
            else if (tab == 2)
            {
                url = "https://api.bilibili.com/x/v2/history/toview";
                biliHasMore = false;
            }
            else if (tab == 3)
            {
                url = "https://api.bilibili.com/x/web-interface/history/cursor?ps=20&business=archive"
                    + (append && biliHistMax > 0 ? ("&max=" + biliHistMax + "&view_at=" + biliHistViewAt) : "");
            }
            else
            {
                url = "https://api.bilibili.com/x/web-interface/search/type?search_type=video&keyword="
                    + Uri.EscapeDataString(biliSearchText.Trim()) + "&page=" + biliPageIdx;
            }

            string respText = null;
            string reqErr = null;
            using (UnityWebRequest req = BiliCreateGet(url))
            {
                yield return req.SendWebRequest();
                if (gen != biliFeedGen) yield break;
                if (req.result == UnityWebRequest.Result.Success) respText = req.downloadHandler.text;
                else reqErr = req.error;
            }

            // 如果 WBI 推荐接口返回非 0（如风控），自动回退到 B 站热门榜（永远可刷、支持无限翻页！）
            if (tab == 0 && !usedPopularFallback)
            {
                bool okRcmd = false;
                try
                {
                    if (!string.IsNullOrEmpty(respText))
                    {
                        JObject chk = JObject.Parse(respText);
                        okRcmd = (chk["code"] != null && (int)chk["code"] == 0 && chk["data"] != null && chk["data"]["item"] != null);
                    }
                }
                catch { }
                if (!okRcmd)
                {
                    usedPopularFallback = true;
                    using (UnityWebRequest req2 = BiliCreateGet("https://api.bilibili.com/x/web-interface/popular?ps=20&pn=" + biliPageIdx))
                    {
                        yield return req2.SendWebRequest();
                        if (gen != biliFeedGen) yield break;
                        if (req2.result == UnityWebRequest.Result.Success) { respText = req2.downloadHandler.text; reqErr = null; }
                        else reqErr = req2.error;
                    }
                }
            }

            biliLoading = false;
            biliLoadingMore = false;
            if (string.IsNullOrEmpty(respText))
            {
                if (!append) biliErr = "加载失败：" + (reqErr ?? "网络异常");
                yield break;
            }

            List<BiliItem> parsed = new List<BiliItem>();
            try
            {
                JObject jo = JObject.Parse(respText);
                int code = jo["code"] != null ? (int)jo["code"] : 0;
                if (code != 0)
                {
                    if (!append) biliErr = "B 站接口提示：" + (jo["message"] != null ? (string)jo["message"] : ("code " + code));
                    biliHasMore = false;
                    yield break;
                }

                if (tab == 0)
                {
                    JArray arr = (usedPopularFallback ? jo["data"]["list"] : jo["data"]["item"]) as JArray;
                    if (arr != null)
                    {
                        for (int i = 0; i < arr.Count; i++)
                        {
                            JToken it = arr[i];
                            string bv = it["bvid"] != null ? (string)it["bvid"] : "";
                            if (string.IsNullOrEmpty(bv)) continue;
                            long dur = it["duration"] != null ? (long)it["duration"] : 0;
                            long view = it["stat"] != null && it["stat"]["view"] != null ? (long)it["stat"]["view"] : 0;
                            parsed.Add(new BiliItem
                            {
                                bvid = bv,
                                cid = it["cid"] != null ? (long)it["cid"] : 0,
                                title = BiliStripHtml((string)it["title"]),
                                author = it["owner"] != null ? (string)it["owner"]["name"] : "",
                                pic = BiliFixUrl((string)it["pic"]),
                                duration = BiliFmtDur(dur),
                                stat = view > 0 ? (BiliFmtCount(view) + "播放") : ""
                            });
                        }
                    }
                    biliPageIdx++;
                    biliHasMore = parsed.Count > 0;
                }
                else if (tab == 1)
                {
                    JArray arr = jo["data"]["items"] as JArray;
                    biliDynOffset = jo["data"]["offset"] != null ? (string)jo["data"]["offset"] : "";
                    biliHasMore = jo["data"]["has_more"] != null && (bool)jo["data"]["has_more"] && !string.IsNullOrEmpty(biliDynOffset);
                    if (arr != null)
                    {
                        for (int i = 0; i < arr.Count; i++)
                        {
                            JToken mod = arr[i]["modules"];
                            if (mod == null) continue;
                            JToken maj = mod["module_dynamic"] != null ? mod["module_dynamic"]["major"] : null;
                            JToken arc = maj != null ? maj["archive"] : null;
                            if (arc == null) continue;
                            string bv = arc["bvid"] != null ? (string)arc["bvid"] : "";
                            if (string.IsNullOrEmpty(bv)) continue;
                            parsed.Add(new BiliItem
                            {
                                bvid = bv,
                                title = BiliStripHtml((string)arc["title"]),
                                author = mod["module_author"] != null ? (string)mod["module_author"]["name"] : "",
                                pic = BiliFixUrl((string)arc["cover"]),
                                duration = arc["duration_text"] != null ? (string)arc["duration_text"] : "",
                                stat = arc["stat"] != null && arc["stat"]["play"] != null ? ((string)arc["stat"]["play"] + "播放") : ""
                            });
                        }
                    }
                }
                else if (tab == 2)
                {
                    JArray arr = jo["data"]["list"] as JArray;
                    biliHasMore = false;
                    if (arr != null)
                    {
                        for (int i = 0; i < arr.Count; i++)
                        {
                            JToken it = arr[i];
                            string bv = it["bvid"] != null ? (string)it["bvid"] : "";
                            if (string.IsNullOrEmpty(bv)) continue;
                            parsed.Add(new BiliItem
                            {
                                bvid = bv,
                                cid = it["cid"] != null ? (long)it["cid"] : 0,
                                title = BiliStripHtml((string)it["title"]),
                                author = it["owner"] != null ? (string)it["owner"]["name"] : "",
                                pic = BiliFixUrl((string)it["pic"]),
                                duration = BiliFmtDur(it["duration"] != null ? (long)it["duration"] : 0),
                                stat = "稍后再看"
                            });
                        }
                    }
                }
                else if (tab == 3)
                {
                    JToken cur = jo["data"]["cursor"];
                    if (cur != null)
                    {
                        biliHistMax = cur["max"] != null ? (long)cur["max"] : 0;
                        biliHistViewAt = cur["view_at"] != null ? (long)cur["view_at"] : 0;
                    }
                    JArray arr = jo["data"]["list"] as JArray;
                    biliHasMore = (arr != null && arr.Count >= 10 && biliHistMax > 0);
                    if (arr != null)
                    {
                        for (int i = 0; i < arr.Count; i++)
                        {
                            JToken it = arr[i];
                            JToken hist = it["history"];
                            string bv = hist != null && hist["bvid"] != null ? (string)hist["bvid"] : "";
                            if (string.IsNullOrEmpty(bv)) continue;
                            parsed.Add(new BiliItem
                            {
                                bvid = bv,
                                cid = hist != null && hist["cid"] != null ? (long)hist["cid"] : 0,
                                title = BiliStripHtml((string)it["title"]),
                                author = it["author_name"] != null ? (string)it["author_name"] : "",
                                pic = BiliFixUrl((string)it["cover"]),
                                duration = BiliFmtDur(it["duration"] != null ? (long)it["duration"] : 0),
                                stat = "历史观看"
                            });
                        }
                    }
                }
                else if (tab == 4)
                {
                    JArray arr = jo["data"]["result"] as JArray;
                    biliPageIdx++;
                    biliHasMore = (arr != null && arr.Count >= 10);
                    if (arr != null)
                    {
                        for (int i = 0; i < arr.Count; i++)
                        {
                            JToken it = arr[i];
                            string bv = it["bvid"] != null ? (string)it["bvid"] : "";
                            if (string.IsNullOrEmpty(bv)) continue;
                            long play = it["play"] != null ? (long)it["play"] : 0;
                            parsed.Add(new BiliItem
                            {
                                bvid = bv,
                                title = BiliStripHtml((string)it["title"]),
                                author = it["author"] != null ? (string)it["author"] : "",
                                pic = BiliFixUrl((string)it["pic"]),
                                duration = it["duration"] != null ? (string)it["duration"] : "",
                                stat = play > 0 ? (BiliFmtCount(play) + "播放") : ""
                            });
                        }
                    }
                }
            }
            catch (Exception e)
            {
                if (!append) biliErr = "解析视频列表失败：" + e.Message;
                biliHasMore = false;
                yield break;
            }

            if (!append) biliItems.Clear();
            // 去重追加，保证往下刷绝不重复
            HashSet<string> seen = new HashSet<string>();
            for (int i = 0; i < biliItems.Count; i++) seen.Add(biliItems[i].bvid);
            for (int i = 0; i < parsed.Count; i++)
                if (seen.Add(parsed[i].bvid)) biliItems.Add(parsed[i]);

            if (biliItems.Count == 0 && !append) biliErr = "这里暂时空空如也～";
        }

        private Texture2D BiliGetThumb(string picUrl)
        {
            if (string.IsNullOrEmpty(picUrl)) return null;
            Texture2D tex;
            if (biliThumbs.TryGetValue(picUrl, out tex)) return tex;
            if (!biliThumbLoading.Contains(picUrl) && biliThumbActive < 4)
            {
                biliThumbLoading.Add(picUrl);
                biliThumbActive++;
                StartCoroutine(BiliFetchThumbCo(picUrl));
            }
            return null;
        }

        private IEnumerator BiliFetchThumbCo(string picUrl)
        {
            string reqUrl = picUrl.Contains("@") ? picUrl : (picUrl + "@480w_270h_1c.webp");
            // Unity ImageConversion 原生稳吃 jpg/png，优先要 jpg 缩略图
            string jpgUrl = picUrl.Contains("@") ? picUrl : (picUrl + "@480w_270h_1c.jpg");
            using (UnityWebRequest req = UnityWebRequestTexture.GetTexture(jpgUrl))
            {
                req.timeout = 12;
                req.SetRequestHeader("Referer", "https://www.bilibili.com/");
                req.SetRequestHeader("User-Agent", BILI_UA);
                yield return req.SendWebRequest();
                biliThumbActive = Mathf.Max(0, biliThumbActive - 1);
                biliThumbLoading.Remove(picUrl);
                if (req.result == UnityWebRequest.Result.Success)
                {
                    Texture2D t = DownloadHandlerTexture.GetContent(req);
                    if (t != null)
                    {
                        biliThumbs[picUrl] = t;
                        biliThumbOrder.Add(picUrl);
                        while (biliThumbOrder.Count > 240)
                        {
                            string old = biliThumbOrder[0];
                            biliThumbOrder.RemoveAt(0);
                            Texture2D ot;
                            if (biliThumbs.TryGetValue(old, out ot) && ot != null) Destroy(ot);
                            biliThumbs.Remove(old);
                        }
                    }
                }
            }
        }

        // ================= 本地流式视频代理（补 Referer + Cookie，支持 Range 拖进度条） =================
        private void BiliEnsureProxy()
        {
            if (biliProxyRunning && biliProxyPort > 0) return;
            try
            {
                biliProxyListener = new TcpListener(IPAddress.Loopback, 0);
                biliProxyListener.Start();
                biliProxyPort = ((IPEndPoint)biliProxyListener.LocalEndpoint).Port;
                biliProxyRunning = true;
                biliProxyThread = new Thread(BiliProxyAcceptLoop);
                biliProxyThread.IsBackground = true;
                biliProxyThread.Start();
                Logger.LogInfo("[BILI] local stream proxy listening on 127.0.0.1:" + biliProxyPort);
            }
            catch (Exception e)
            {
                Logger.LogWarning("[BILI] proxy start failed: " + e.Message);
            }
        }

        private void BiliProxyAcceptLoop()
        {
            while (biliProxyRunning)
            {
                try
                {
                    TcpClient cli = biliProxyListener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(BiliHandleProxyClient, cli);
                }
                catch { if (!biliProxyRunning) break; }
            }
        }

        private void BiliHandleProxyClient(object state)
        {
            TcpClient cli = state as TcpClient;
            if (cli == null) return;
            try
            {
                cli.ReceiveTimeout = 10000;
                cli.SendTimeout = 15000;
                using (cli)
                using (NetworkStream ns = cli.GetStream())
                {
                    // 读取 HTTP 请求头
                    StringBuilder reqSb = new StringBuilder();
                    byte[] hbuf = new byte[1];
                    while (reqSb.Length < 8192)
                    {
                        int r = ns.Read(hbuf, 0, 1);
                        if (r <= 0) return;
                        reqSb.Append((char)hbuf[0]);
                        int len = reqSb.Length;
                        if (len >= 4 && reqSb[len - 4] == '\r' && reqSb[len - 3] == '\n'
                            && reqSb[len - 2] == '\r' && reqSb[len - 1] == '\n') break;
                    }
                    string rawReq = reqSb.ToString();
                    string[] lines = rawReq.Split(new string[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                    if (lines.Length == 0) return;
                    bool isHead = lines[0].StartsWith("HEAD ", StringComparison.OrdinalIgnoreCase);
                    string rangeHdr = null;
                    for (int i = 1; i < lines.Length; i++)
                    {
                        if (lines[i].StartsWith("Range:", StringComparison.OrdinalIgnoreCase))
                            rangeHdr = lines[i].Substring(6).Trim();
                    }

                    string target = biliProxyTargetUrl;
                    if (string.IsNullOrEmpty(target))
                    {
                        byte[] e404 = Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\n\r\n");
                        ns.Write(e404, 0, e404.Length);
                        return;
                    }

                    HttpWebRequest up = (HttpWebRequest)WebRequest.Create(target);
                    up.Method = isHead ? "HEAD" : "GET";
                    up.Referer = "https://www.bilibili.com/";
                    up.UserAgent = BILI_UA;
                    up.Timeout = 15000;
                    up.ReadWriteTimeout = 20000;
                    string ck = biliProxyCookie;
                    if (!string.IsNullOrEmpty(ck)) up.Headers["Cookie"] = ck;
                    if (!string.IsNullOrEmpty(rangeHdr))
                    {
                        // 解析 bytes=start-end
                        try
                        {
                            string rv = rangeHdr.Replace("bytes=", "").Trim();
                            string[] rp = rv.Split('-');
                            long rStart = 0;
                            if (rp.Length >= 1 && long.TryParse(rp[0], out rStart))
                            {
                                long rEnd = 0;
                                if (rp.Length >= 2 && rp[1].Length > 0 && long.TryParse(rp[1], out rEnd))
                                    up.AddRange(rStart, rEnd);
                                else
                                    up.AddRange(rStart);
                            }
                        }
                        catch { }
                    }

                    HttpWebResponse resp = null;
                    try { resp = (HttpWebResponse)up.GetResponse(); }
                    catch (WebException we) { resp = we.Response as HttpWebResponse; }
                    if (resp == null) return;

                    using (resp)
                    {
                        int scode = (int)resp.StatusCode;
                        StringBuilder hdr = new StringBuilder();
                        hdr.Append("HTTP/1.1 ").Append(scode).Append(" ").Append(resp.StatusDescription).Append("\r\n");
                        hdr.Append("Content-Type: ").Append(string.IsNullOrEmpty(resp.ContentType) ? "video/mp4" : resp.ContentType).Append("\r\n");
                        hdr.Append("Accept-Ranges: bytes\r\n");
                        if (resp.ContentLength >= 0) hdr.Append("Content-Length: ").Append(resp.ContentLength).Append("\r\n");
                        string cr = resp.Headers["Content-Range"];
                        if (!string.IsNullOrEmpty(cr)) hdr.Append("Content-Range: ").Append(cr).Append("\r\n");
                        hdr.Append("Connection: close\r\n\r\n");
                        byte[] hb = Encoding.ASCII.GetBytes(hdr.ToString());
                        ns.Write(hb, 0, hb.Length);

                        if (!isHead)
                        {
                            using (Stream rs = resp.GetResponseStream())
                            {
                                byte[] buf = new byte[32768];
                                int n;
                                while ((n = rs.Read(buf, 0, buf.Length)) > 0)
                                {
                                    ns.Write(buf, 0, n);
                                }
                            }
                        }
                    }
                }
            }
            catch { }
        }

        // ================= 视频播放器与弹幕 =================
        private void BiliEnsurePlayer()
        {
            if (biliPlayerGo == null)
            {
                biliPlayerGo = new GameObject("ParaAIChat_BiliPlayer");
                UnityEngine.Object.DontDestroyOnLoad(biliPlayerGo);
                biliAudio = biliPlayerGo.AddComponent<AudioSource>();
                biliAudio.playOnAwake = false;
                biliAudio.volume = biliVolume;
                biliVp = biliPlayerGo.AddComponent<VideoPlayer>();
                biliVp.playOnAwake = false;
                biliVp.isLooping = false;
                biliVp.renderMode = VideoRenderMode.RenderTexture;
                biliVp.audioOutputMode = VideoAudioOutputMode.AudioSource;
                biliVp.EnableAudioTrack(0, true);
                biliVp.SetTargetAudioSource(0, biliAudio);
                biliVp.errorReceived += delegate (VideoPlayer vp, string msg)
                {
                    biliPlayStatus = "播放器提示：" + msg;
                };
                biliVp.prepareCompleted += delegate (VideoPlayer vp)
                {
                    biliPlayStatus = "";
                    vp.playbackSpeed = BiliSpeeds[Mathf.Clamp(biliSpeedIdx, 0, BiliSpeeds.Length - 1)];
                    if (biliAudio != null) biliAudio.volume = biliMuted ? 0f : biliVolume;
                    vp.Play();
                };
            }
            if (biliRt == null)
            {
                biliRt = new RenderTexture(1280, 720, 0, RenderTextureFormat.ARGB32);
                biliRt.Create();
            }
            biliVp.targetTexture = biliRt;
        }

        private void BiliStopPlayback()
        {
            biliPlayGen++;
            biliProxyTargetUrl = "";
            if (biliVp != null)
            {
                try { biliVp.Stop(); } catch { }
            }
            BiliPipOpen = false;
            BiliPipScreenRect = new Rect(0, 0, 0, 0);
        }

        private void BiliOpenVideo(BiliItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.bvid)) return;
            biliCurItem = item;
            biliInPlayer = true;
            biliPlayGen++;
            biliPlayStatus = "正在解析视频地址…";
            biliDanmus.Clear();
            StartCoroutine(BiliPlayVideoCo(item, biliPlayGen));
        }

        private IEnumerator BiliPlayVideoCo(BiliItem item, int gen)
        {
            BiliEnsureProxy();
            BiliEnsurePlayer();

            // 1) 若缺少 cid 或标题，先拉取视频详情
            if (item.cid <= 0 || string.IsNullOrEmpty(item.author))
            {
                using (UnityWebRequest vr = BiliCreateGet("https://api.bilibili.com/x/web-interface/view?bvid=" + Uri.EscapeDataString(item.bvid)))
                {
                    yield return vr.SendWebRequest();
                    if (gen != biliPlayGen) yield break;
                    if (vr.result == UnityWebRequest.Result.Success)
                    {
                        try
                        {
                            JObject jo = JObject.Parse(vr.downloadHandler.text);
                            JToken d = jo["data"];
                            if (d != null)
                            {
                                if (d["cid"] != null) item.cid = (long)d["cid"];
                                if (d["title"] != null) item.title = BiliStripHtml((string)d["title"]);
                                if (d["owner"] != null && d["owner"]["name"] != null) item.author = (string)d["owner"]["name"];
                            }
                        }
                        catch { }
                    }
                }
            }

            if (item.cid <= 0)
            {
                biliPlayStatus = "获取视频 CID 失败，请稍后重试";
                yield break;
            }

            // 后台拉取实时弹幕
            StartCoroutine(BiliFetchDanmakuCo(item.cid, gen));

            // 2) 获取单文件 MP4 音画合一流（高画质 html5 模式，Unity VideoPlayer 原生 100% 兼容！）
            string mp4Url = "";
            string[] apiUrls = new string[]
            {
                "https://api.bilibili.com/x/player/playurl?bvid=" + Uri.EscapeDataString(item.bvid) + "&cid=" + item.cid + "&qn=64&fnval=1&platform=html5&high_quality=1",
                "https://api.bilibili.com/x/player/playurl?bvid=" + Uri.EscapeDataString(item.bvid) + "&cid=" + item.cid + "&qn=32&fnval=1"
            };
            for (int k = 0; k < apiUrls.Length && string.IsNullOrEmpty(mp4Url); k++)
            {
                using (UnityWebRequest pr = BiliCreateGet(apiUrls[k]))
                {
                    yield return pr.SendWebRequest();
                    if (gen != biliPlayGen) yield break;
                    if (pr.result != UnityWebRequest.Result.Success) continue;
                    try
                    {
                        JObject jo = JObject.Parse(pr.downloadHandler.text);
                        JArray durl = jo["data"] != null ? (jo["data"]["durl"] as JArray) : null;
                        if (durl != null && durl.Count > 0 && durl[0]["url"] != null)
                            mp4Url = (string)durl[0]["url"];
                    }
                    catch { }
                }
            }

            if (string.IsNullOrEmpty(mp4Url))
            {
                biliPlayStatus = "未能拿到 MP4 播放地址（可能需要先扫码登录或该视频受限）";
                yield break;
            }

            biliPlayStatus = "正在缓冲视频画面…";
            biliProxyTargetUrl = mp4Url;
            biliProxyCookie = BiliCookieHeader();
            biliProxyToken++;

            try
            {
                biliVp.Stop();
                biliVp.source = VideoSource.Url;
                biliVp.url = "http://127.0.0.1:" + biliProxyPort + "/v/" + biliProxyToken + ".mp4";
                biliVp.Prepare();
            }
            catch (Exception e)
            {
                biliPlayStatus = "启动播放失败：" + e.Message;
            }
        }

        private IEnumerator BiliFetchDanmakuCo(long cid, int gen)
        {
            string url = "https://comment.bilibili.com/" + cid + ".xml";
            using (UnityWebRequest req = BiliCreateGet(url))
            {
                yield return req.SendWebRequest();
                if (gen != biliPlayGen || req.result != UnityWebRequest.Result.Success) yield break;
                byte[] raw = req.downloadHandler.data;
                if (raw == null || raw.Length == 0) yield break;

                string xml = "";
                try
                {
                    // B 站弹幕 XML 默认是 raw deflate 或 gzip 或明文
                    if (raw.Length > 2 && raw[0] == '<')
                        xml = Encoding.UTF8.GetString(raw);
                    else if (raw.Length > 2 && raw[0] == 0x1F && raw[1] == 0x8B)
                    {
                        using (MemoryStream ms = new MemoryStream(raw))
                        using (GZipStream gz = new GZipStream(ms, CompressionMode.Decompress))
                        using (StreamReader sr = new StreamReader(gz, Encoding.UTF8))
                            xml = sr.ReadToEnd();
                    }
                    else
                    {
                        using (MemoryStream ms = new MemoryStream(raw))
                        using (DeflateStream df = new DeflateStream(ms, CompressionMode.Decompress))
                        using (StreamReader sr = new StreamReader(df, Encoding.UTF8))
                            xml = sr.ReadToEnd();
                    }
                }
                catch
                {
                    try { xml = Encoding.UTF8.GetString(raw); } catch { }
                }

                if (string.IsNullOrEmpty(xml)) yield break;
                List<BiliDanmu> list = new List<BiliDanmu>();
                int pos = 0;
                int laneIdx = 0;
                while (list.Count < 600)
                {
                    int ds = xml.IndexOf("<d p=\"", pos, StringComparison.Ordinal);
                    if (ds < 0) break;
                    int pe = xml.IndexOf("\">", ds + 6, StringComparison.Ordinal);
                    if (pe < 0) break;
                    int de = xml.IndexOf("</d>", pe + 2, StringComparison.Ordinal);
                    if (de < 0) break;
                    pos = de + 4;

                    string pStr = xml.Substring(ds + 6, pe - (ds + 6));
                    string tx = BiliStripHtml(xml.Substring(pe + 2, de - (pe + 2)));
                    if (string.IsNullOrEmpty(tx) || tx.Length > 48) continue;

                    string[] pp = pStr.Split(',');
                    float tSec = 0f;
                    if (pp.Length > 0 && float.TryParse(pp[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out tSec))
                    {
                        Color col = Color.white;
                        int rgb;
                        if (pp.Length > 3 && int.TryParse(pp[3], out rgb))
                            col = new Color(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 0.94f);
                        list.Add(new BiliDanmu { time = tSec, text = tx, color = col, lane = (laneIdx++) % 6 });
                    }
                }
                list.Sort(delegate (BiliDanmu a, BiliDanmu b) { return a.time.CompareTo(b.time); });
                biliDanmus.Clear();
                biliDanmus.AddRange(list);
            }
        }

        private void BiliDrawDanmakuOverlay(Rect videoR, int fontSize)
        {
            if (!biliDanmuOn || biliVp == null || biliDanmus.Count == 0) return;
            float curT = (float)biliVp.time;
            float span = 7.5f; // 每条弹幕飘过画面耗时 7.5 秒
            GUI.BeginGroup(videoR);
            try
            {
                GUIStyle dmSt = St(fontSize, Color.white, TextAnchor.MiddleLeft, false);
                dmSt.fontStyle = FontStyle.Bold;
                float rowH = fontSize + 8f;
                int maxLanes = Mathf.Clamp(Mathf.FloorToInt((videoR.height * 0.65f) / rowH), 2, 6);
                int drawn = 0;
                for (int i = 0; i < biliDanmus.Count && drawn < 18; i++)
                {
                    BiliDanmu d = biliDanmus[i];
                    if (d.time > curT) break;
                    float age = curT - d.time;
                    if (age < 0f || age > span) continue;
                    float prog = age / span;
                    float tw = Mathf.Max(80f, dmSt.CalcSize(new GUIContent(d.text)).x + 12f);
                    float x = Mathf.Lerp(videoR.width + 10f, -tw - 10f, prog);
                    float y = 8f + (d.lane % maxLanes) * rowH;

                    // 黑色微描边保证浅色画面也能看清弹幕
                    dmSt.normal.textColor = new Color(0f, 0f, 0f, 0.72f);
                    GUI.Label(new Rect(x + 1f, y + 1f, tw, rowH), d.text, dmSt);
                    dmSt.normal.textColor = d.color;
                    GUI.Label(new Rect(x, y, tw, rowH), d.text, dmSt);
                    drawn++;
                }
            }
            finally { GUI.EndGroup(); }
        }

        // ================= 高清 SDF 矢量图标集（48×48 抗锯齿，彻底告别大段文字按钮！） =================
        private readonly Dictionary<string, Texture2D> biliGlyphCache = new Dictionary<string, Texture2D>();

        private static float BiliSdTri(float px, float py, float ax, float ay, float bx, float by, float cx, float cy)
        {
            float e0x = bx - ax, e0y = by - ay, e1x = cx - bx, e1y = cy - by, e2x = ax - cx, e2y = ay - cy;
            float v0x = px - ax, v0y = py - ay, v1x = px - bx, v1y = py - by, v2x = px - cx, v2y = py - cy;
            float d0 = BiliSdSegment(px, py, ax, ay, bx, by);
            float d1 = BiliSdSegment(px, py, bx, by, cx, cy);
            float d2 = BiliSdSegment(px, py, cx, cy, ax, ay);
            float d = Mathf.Min(d0, Mathf.Min(d1, d2));
            float s = Mathf.Sign(e0x * e2y - e0y * e2x);
            float c0 = s * (v0x * e0y - v0y * e0x);
            float c1 = s * (v1x * e1y - v1y * e1x);
            float c2 = s * (v2x * e2y - v2y * e2x);
            return (c0 < 0f && c1 < 0f && c2 < 0f) ? -d : d;
        }

        private Texture2D GetBiliGlyph(string name)
        {
            Texture2D tex;
            if (biliGlyphCache.TryGetValue(name, out tex) && tex != null) return tex;
            const int N = 48;
            tex = new Texture2D(N, N, TextureFormat.ARGB32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[N * N];

            for (int iy = 0; iy < N; iy++)
            {
                float y = ((iy + 0.5f) / N - 0.5f) * 2f;
                for (int ix = 0; ix < N; ix++)
                {
                    float x = ((ix + 0.5f) / N - 0.5f) * 2f;
                    float d = 10f;
                    if (name == "play")
                    {
                        d = BiliSdTri(x, y, -0.34f, 0.52f, -0.34f, -0.52f, 0.52f, 0.0f) - 0.06f;
                    }
                    else if (name == "pause")
                    {
                        float dL = BiliSdRoundBox(x + 0.28f, y, 0.14f, 0.48f, 0.07f);
                        float dR = BiliSdRoundBox(x - 0.28f, y, 0.14f, 0.48f, 0.07f);
                        d = Mathf.Min(dL, dR);
                    }
                    else if (name == "vol" || name == "mute")
                    {
                        float dBox = BiliSdRoundBox(x + 0.44f, y, 0.16f, 0.20f, 0.05f);
                        float dCone = BiliSdTri(x, y, -0.40f, 0.18f, -0.40f, -0.18f, 0.04f, 0.48f);
                        float dCone2 = BiliSdTri(x, y, -0.40f, -0.18f, 0.04f, -0.48f, 0.04f, 0.48f);
                        d = Mathf.Min(dBox, Mathf.Min(dCone, dCone2)) - 0.02f;
                        if (name == "vol")
                        {
                            float r = Mathf.Sqrt((x - 0.04f) * (x - 0.04f) + y * y);
                            if (x > 0.08f && Mathf.Abs(y) < (x - 0.02f) * 1.15f)
                            {
                                float w1 = Mathf.Abs(r - 0.34f) - 0.06f;
                                float w2 = Mathf.Abs(r - 0.58f) - 0.06f;
                                d = Mathf.Min(d, Mathf.Min(w1, w2));
                            }
                        }
                        else
                        {
                            float s1 = BiliSdSegment(x, y, 0.22f, 0.22f, 0.62f, -0.22f) - 0.065f;
                            float s2 = BiliSdSegment(x, y, 0.22f, -0.22f, 0.62f, 0.22f) - 0.065f;
                            d = Mathf.Min(d, Mathf.Min(s1, s2));
                        }
                    }
                    else if (name == "danmu")
                    {
                        float box = Mathf.Abs(BiliSdRoundBox(x, y, 0.66f, 0.46f, 0.16f)) - 0.065f;
                        float l1 = BiliSdSegment(x, y, -0.34f, 0.14f, 0.34f, 0.14f) - 0.06f;
                        float l2 = BiliSdSegment(x, y, -0.34f, -0.14f, 0.14f, -0.14f) - 0.06f;
                        d = Mathf.Min(box, Mathf.Min(l1, l2));
                    }
                    else if (name == "pip")
                    {
                        float outer = Mathf.Abs(BiliSdRoundBox(x, y, 0.68f, 0.50f, 0.14f)) - 0.065f;
                        float inner = BiliSdRoundBox(x - 0.22f, y + 0.14f, 0.26f, 0.18f, 0.06f);
                        d = Mathf.Min(outer, inner);
                    }
                    else if (name == "search")
                    {
                        float r = Mathf.Sqrt((x + 0.12f) * (x + 0.12f) + (y - 0.12f) * (y - 0.12f));
                        float ring = Mathf.Abs(r - 0.38f) - 0.07f;
                        float handle = BiliSdSegment(x, y, 0.15f, -0.15f, 0.54f, -0.54f) - 0.08f;
                        d = Mathf.Min(ring, handle);
                    }
                    else if (name == "refresh")
                    {
                        float r = Mathf.Sqrt(x * x + y * y);
                        float ang = Mathf.Atan2(y, x);
                        bool gap = (ang > 0.25f && ang < 1.15f);
                        float ring = gap ? 10f : (Mathf.Abs(r - 0.48f) - 0.075f);
                        float arr1 = BiliSdSegment(x, y, 0.45f, 0.18f, 0.22f, 0.34f) - 0.065f;
                        float arr2 = BiliSdSegment(x, y, 0.45f, 0.18f, 0.62f, 0.38f) - 0.065f;
                        d = Mathf.Min(ring, Mathf.Min(arr1, arr2));
                    }
                    else if (name == "close")
                    {
                        float s1 = BiliSdSegment(x, y, -0.40f, 0.40f, 0.40f, -0.40f) - 0.08f;
                        float s2 = BiliSdSegment(x, y, -0.40f, -0.40f, 0.40f, 0.40f) - 0.08f;
                        d = Mathf.Min(s1, s2);
                    }
                    else if (name == "expand")
                    {
                        float d1 = BiliSdSegment(x, y, -0.46f, 0.46f, -0.12f, 0.46f) - 0.07f;
                        float d2 = BiliSdSegment(x, y, -0.46f, 0.46f, -0.46f, 0.12f) - 0.07f;
                        float d3 = BiliSdSegment(x, y, 0.46f, -0.46f, 0.12f, -0.46f) - 0.07f;
                        float d4 = BiliSdSegment(x, y, 0.46f, -0.46f, 0.46f, -0.12f) - 0.07f;
                        float d5 = BiliSdSegment(x, y, -0.42f, 0.42f, 0.42f, -0.42f) - 0.06f;
                        d = Mathf.Min(Mathf.Min(d1, d2), Mathf.Min(Mathf.Min(d3, d4), d5));
                    }

                    float a = Mathf.Clamp01(0.5f - d * N * 0.5f);
                    px[iy * N + ix] = new Color32(255, 255, 255, (byte)Mathf.Clamp(Mathf.RoundToInt(a * 255f), 0, 255));
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false, false);
            biliGlyphCache[name] = tex;
            return tex;
        }

        private bool BiliIconButton(Rect r, string glyph, Color tint, Color bgCol, float radius)
        {
            if (bgCol.a > 0.005f) ApFill(r, radius, bgCol);
            float pad = Mathf.Clamp(r.height * 0.22f, 4f, 8f);
            float s = Mathf.Min(r.width, r.height) - pad * 2f;
            Rect gr = new Rect(r.x + (r.width - s) * 0.5f, r.y + (r.height - s) * 0.5f, s, s);
            Color oc = GUI.color;
            GUI.color = tint;
            GUI.DrawTexture(gr, GetBiliGlyph(glyph));
            GUI.color = oc;
            return GUI.Button(r, GUIContent.none, GUIStyle.none);
        }

        // ================= 绘制平板「B站」主页面（page 35 · 复刻 bilibili.com 现代视觉） =================
        private void DrawBilibiliPage(float top)
        {
            ApBg();
            BuildAppUi();
            ApiEnsureStyles();
            BiliLoadSession();

            float fullW = PanelRect.width > 10f ? PanelRect.width : PW;
            float fullH = PanelRect.height > 10f ? PanelRect.height : H;
            bool isTab = fullW >= 600f;
            float px = PanelRect.x + PAD;
            float pw = fullW - PAD * 2f;
            Color biliPink = new Color(0.984f, 0.447f, 0.600f, 1f); // #FB7299 哔哩粉
            Color pillBg = darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0.945f, 0.950f, 0.960f, 1f);

            // ========== 1) 现代 B 站网页版风格顶栏 ==========
            if (biliInPlayer && biliCurItem != null)
            {
                string pTitle = WxClip(biliCurItem.title, isTab ? 32 : 12);
                string pSub = "UP：" + (string.IsNullOrEmpty(biliCurItem.author) ? "未知" : biliCurItem.author) + " · " + biliCurItem.bvid;
                ApBack(top + 6f, pTitle, pSub, delegate { biliInPlayer = false; });
                // 右上角尺寸/切手机
                float rxP = px + pw;
                if (biliTabletMode)
                {
                    string[] szNames = new string[] { "中", "大", "超大" };
                    Rect mR = new Rect(rxP - 44f, top + 10f, 44f, 26f);
                    Rect sR = new Rect(mR.x - 62f, top + 10f, 56f, 26f);
                    ApFill(sR, 13f, new Color(biliPink.r, biliPink.g, biliPink.b, darkMode ? 0.22f : 0.12f));
                    GUI.Label(sR, "平板·" + szNames[Mathf.Clamp(jbTabletSizeIdx, 0, 2)], St(10, biliPink, TextAnchor.MiddleCenter, true));
                    if (GUI.Button(sR, GUIContent.none, GUIStyle.none)) { CycleTabletSize(); biliTabletMode = true; }
                    ApFill(mR, 13f, pillBg);
                    GUI.Label(mR, "切手机", St(10, WxSub, TextAnchor.MiddleCenter, true));
                    if (GUI.Button(mR, GUIContent.none, GUIStyle.none)) biliTabletMode = false;
                }
                else
                {
                    Rect tR = new Rect(rxP - 48f, top + 10f, 48f, 26f);
                    ApFill(tR, 13f, new Color(biliPink.r, biliPink.g, biliPink.b, darkMode ? 0.22f : 0.12f));
                    GUI.Label(tR, "切平板", St(10, biliPink, TextAnchor.MiddleCenter, true));
                    if (GUI.Button(tR, GUIContent.none, GUIStyle.none)) { biliTabletMode = true; jbTabPosX = -1f; jbTabPosY = -1f; }
                }

                float pTop = top + 52f;
                float pH = PanelRect.y + fullH - pTop - 14f;
                DrawBiliPlayerView(pTop, px, pw, pH, biliPink);
                return;
            }

            // 首页顶栏：[<] + 小电视 Logo + bilibili | 居中圆角搜索框（内嵌放大镜）| 用户真实圆形头像 + 尺寸切屏
            float hdrY = top + 6f;
            Rect bkCircle = new Rect(px, hdrY + 2f, 28f, 28f);
            WxBackBtn(bkCircle);
            if (GUI.Button(new Rect(px - 6f, hdrY - 4f, 40f, 40f), GUIContent.none, GUIStyle.none))
            {
                if (biliQrOpen) { biliQrOpen = false; biliQrGen++; }
                else page = 0;
            }

            // 粉色小电视 + bilibili 标志
            GUI.DrawTexture(new Rect(px + 36f, hdrY + 2f, 28f, 28f), GetBiliAppIconTex());
            if (isTab)
                GUI.Label(new Rect(px + 70f, hdrY + 2f, 76f, 28f), "bilibili", St(18, biliPink, TextAnchor.MiddleLeft, true));

            // 右侧：用户真实圆形头像（未登录显示「登录」粉圆）+ 平板尺寸 + 切手机/平板
            float rx = px + pw;
            if (biliTabletMode)
            {
                string[] szNames = new string[] { "中", "大", "超大" };
                Rect mR = new Rect(rx - 44f, hdrY + 3f, 44f, 26f);
                Rect sR = new Rect(mR.x - 60f, hdrY + 3f, 54f, 26f);
                ApFill(sR, 13f, new Color(biliPink.r, biliPink.g, biliPink.b, darkMode ? 0.22f : 0.12f));
                GUI.Label(sR, "平板·" + szNames[Mathf.Clamp(jbTabletSizeIdx, 0, 2)], St(10, biliPink, TextAnchor.MiddleCenter, true));
                if (GUI.Button(sR, GUIContent.none, GUIStyle.none)) { CycleTabletSize(); biliTabletMode = true; }
                ApFill(mR, 13f, pillBg);
                GUI.Label(mR, "切手机", St(10, WxSub, TextAnchor.MiddleCenter, true));
                if (GUI.Button(mR, GUIContent.none, GUIStyle.none)) biliTabletMode = false;
                rx = sR.x - 8f;
            }
            else
            {
                Rect tR = new Rect(rx - 46f, hdrY + 3f, 46f, 26f);
                ApFill(tR, 13f, new Color(biliPink.r, biliPink.g, biliPink.b, darkMode ? 0.22f : 0.12f));
                GUI.Label(tR, "切平板", St(10, biliPink, TextAnchor.MiddleCenter, true));
                if (GUI.Button(tR, GUIContent.none, GUIStyle.none)) { biliTabletMode = true; jbTabPosX = -1f; jbTabPosY = -1f; }
                rx = tR.x - 8f;
            }

            // 用户真实圆形头像 / 扫码登录圆球（展开资料卡时隐藏原小头像，让大头像无缝覆盖在原位上！）
            Rect avR = new Rect(rx - 30f, hdrY + 1f, 30f, 30f);
            if (BiliLoggedIn())
            {
                if (!biliUserMenuOpen)
                {
                    if (biliUserAvatar != null) GUI.DrawTexture(avR, biliUserAvatar);
                    else
                    {
                        ApFill(avR, 15f, biliPink);
                        string ini = string.IsNullOrEmpty(biliUserName) ? "B" : biliUserName.Substring(0, 1);
                        GUI.Label(avR, ini, St(12, Color.white, TextAnchor.MiddleCenter, true));
                    }
                }
                if (GUI.Button(avR, GUIContent.none, GUIStyle.none))
                {
                    biliUserMenuOpen = !biliUserMenuOpen;
                    biliLogoutConfirmUntil = 0f;
                }
            }
            else
            {
                ApFill(avR, 15f, biliPink);
                GUI.Label(avR, "登录", St(10, Color.white, TextAnchor.MiddleCenter, true));
                if (GUI.Button(avR, GUIContent.none, GUIStyle.none)) BiliStartQrLogin();
            }
            rx = avR.x - 10f;

            // 居中圆角搜索栏（内嵌放大镜图标 + 点击展开搜索历史 + 打字实时搜索联想！）
            BiliLoadSearchHistory();
            float searchLeft = isTab ? (px + 152f) : (px + 72f);
            float searchW = Mathf.Max(110f, rx - searchLeft);
            if (isTab && searchW > 360f)
            {
                float trim = (searchW - 360f) * 0.5f;
                searchLeft += trim;
                searchW = 360f;
            }
            Rect inR = new Rect(searchLeft, hdrY + 1f, searchW, 30f);
            ApFill(inR, 15f, pillBg);
            ApGhostTx(new Rect(inR.x + 12f, inR.y, inR.width - 40f, inR.height), "搜视频 / 粘贴 BV 号…", biliSearchText);
            bool enter = Event.current.type == EventType.KeyDown
                && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter);
            if (Event.current.type == EventType.MouseDown && inR.Contains(Event.current.mousePosition))
            {
                biliSearchDropOpen = true;
                biliUserMenuOpen = false;
            }
            string prevSearch = biliSearchText ?? "";
            biliSearchText = GUI.TextField(new Rect(inR.x + 12f, inR.y + 5f, inR.width - 40f, 20f), prevSearch, 80, apInput);
            if (biliSearchText != prevSearch)
            {
                biliSearchDropOpen = true;
                string trimT = (biliSearchText ?? "").Trim();
                if (trimT.Length == 0)
                {
                    biliSuggests.Clear();
                    biliLastSuggestTerm = "";
                    biliSuggestDueAt = -1f;
                }
                else
                {
                    biliSuggestDueAt = Time.realtimeSinceStartup + 0.28f;
                }
            }
            if (biliSuggestDueAt > 0f && Time.realtimeSinceStartup >= biliSuggestDueAt)
            {
                biliSuggestDueAt = -1f;
                string trimT = (biliSearchText ?? "").Trim();
                if (trimT.Length > 0 && trimT != biliLastSuggestTerm)
                {
                    biliLastSuggestTerm = trimT;
                    biliSuggestGen++;
                    StartCoroutine(BiliFetchSuggestCo(trimT, biliSuggestGen));
                }
            }
            if (BiliIconButton(new Rect(inR.xMax - 28f, inR.y + 2f, 26f, 26f), "search", WxSub, Color.clear, 13f))
            {
                BiliExecuteSearch(biliSearchText);
            }
            if (enter && !string.IsNullOrEmpty(biliSearchText)) { BiliExecuteSearch(biliSearchText); Event.current.Use(); }

            float bodyTop = top + 46f;
            float bodyH = PanelRect.y + fullH - bodyTop - 12f;

            // 扫码登录浮卡
            if (biliQrOpen)
            {
                float qCw = Mathf.Min(340f, pw);
                float cx = px + (pw - qCw) * 0.5f;
                float cy = bodyTop + Mathf.Max(10f, (bodyH - 320f) * 0.35f);
                ApCard(new Rect(cx, cy, qCw, 310f));
                GUI.Label(new Rect(cx, cy + 16f, qCw, 24f), "手机 B 站扫码登录", St(15, WxInk, TextAnchor.MiddleCenter, true));
                Rect qrBox = new Rect(cx + (qCw - 176f) * 0.5f, cy + 50f, 176f, 176f);
                ApFill(qrBox, 12f, Color.white);
                if (biliQrTex != null) GUI.DrawTexture(new Rect(qrBox.x + 8f, qrBox.y + 8f, 160f, 160f), biliQrTex);
                else GUI.Label(qrBox, "生成中…", St(12, WxSub, TextAnchor.MiddleCenter, false));
                GUI.Label(new Rect(cx + 14f, cy + 234f, qCw - 28f, 22f), biliQrStatus, St(12, biliPink, TextAnchor.MiddleCenter, true));
                float bw = (qCw - 36f) * 0.5f;
                ApButton(new Rect(cx + 14f, cy + 264f, bw, 32f), "刷新二维码", delegate { BiliStartQrLogin(); }, false);
                ApButton(new Rect(cx + 22f + bw, cy + 264f, bw, 32f), "返回", delegate { biliQrOpen = false; biliQrGen++; }, true);
                return;
            }

            // ========== 2) B 站网页版风格分区导航带（推荐/动态/收藏/关注/稍后/历史 + 频道胶囊 + 清晰「换一换」钮） ==========
            float navY = bodyTop;
            string[] mainTabs = new string[] { "推荐", "动态", "收藏", "关注", "稍后", "历史" };
            int[] mainTabIds = new int[] { 0, 1, 5, 6, 2, 3 };
            float tx = px;
            float refBtnW = isTab ? 58f : 44f;
            float tabW = isTab ? 48f : Mathf.Floor((pw - refBtnW - 36f) / mainTabs.Length);
            for (int ti = 0; ti < mainTabs.Length; ti++)
            {
                int tid = mainTabIds[ti];
                bool act = (biliTab == tid && string.IsNullOrEmpty(biliQuickTag));
                Rect tr = new Rect(tx, navY, tabW, 28f);
                ApFill(tr, 14f, act ? biliPink : pillBg);
                GUI.Label(tr, mainTabs[ti], St(isTab ? 12 : 11, act ? Color.white : WxInk, TextAnchor.MiddleCenter, act));
                if (GUI.Button(tr, GUIContent.none, GUIStyle.none))
                {
                    biliQuickTag = "";
                    biliUserMenuOpen = false;
                    BiliLoadFeed(tid);
                }
                tx += tabW + 5f;
            }

            // 平板宽屏：右侧紧接 bilibili.com 标志性频道圆角胶囊
            if (isTab)
            {
                ApFill(new Rect(tx + 2f, navY + 6f, 1f, 16f), 0.5f, WxLine);
                tx += 9f;
                string[] chans = new string[] { "番剧", "动画", "游戏", "音乐", "科技", "美食", "影视" };
                for (int ci = 0; ci < chans.Length && tx + 48f <= px + pw - refBtnW - 8f; ci++)
                {
                    string ch = chans[ci];
                    bool act = (biliTab == 4 && biliQuickTag == ch);
                    Rect cr = new Rect(tx, navY + 1f, 44f, 26f);
                    ApFill(cr, 8f, act ? new Color(biliPink.r, biliPink.g, biliPink.b, darkMode ? 0.25f : 0.14f) : pillBg);
                    GUI.Label(cr, ch, St(11, act ? biliPink : WxSub, TextAnchor.MiddleCenter, act));
                    if (GUI.Button(cr, GUIContent.none, GUIStyle.none))
                    {
                        biliQuickTag = ch;
                        biliSearchText = ch;
                        BiliLoadFeed(4);
                    }
                    tx += 49f;
                }
            }

            // 右侧清晰明了的「换一换 / 刷新」胶囊钮（再也不看不懂！）
            Rect refR = new Rect(px + pw - refBtnW, navY, refBtnW, 28f);
            ApFill(refR, 14f, new Color(biliPink.r, biliPink.g, biliPink.b, darkMode ? 0.20f : 0.12f));
            GUI.Label(refR, isTab ? "换一换" : "刷新", St(11, biliPink, TextAnchor.MiddleCenter, true));
            if (GUI.Button(refR, GUIContent.none, GUIStyle.none))
            {
                BiliLoadFeed(biliTab);
            }

            // 收藏夹子切换栏（仅在「收藏」分区显示）
            float gridTop = navY + 36f;
            if (biliTab == 5 && biliFavFolders.Count > 0)
            {
                float fx = px;
                for (int fi = 0; fi < biliFavFolders.Count && fx < px + pw - 60f; fi++)
                {
                    BiliFavFolder f = biliFavFolders[fi];
                    string flbl = WxClip(f.title, 8) + "(" + f.count + ")";
                    float fw = Mathf.Clamp(flbl.Length * 9.5f + 16f, 58f, 148f);
                    if (fx + fw > px + pw) break;
                    bool fon = (fi == biliFavFolderIdx);
                    Rect fr = new Rect(fx, gridTop, fw, 24f);
                    ApFill(fr, 12f, fon ? new Color(biliPink.r, biliPink.g, biliPink.b, darkMode ? 0.28f : 0.16f) : pillBg);
                    GUI.Label(fr, flbl, St(10, fon ? biliPink : WxSub, TextAnchor.MiddleCenter, fon));
                    if (GUI.Button(fr, GUIContent.none, GUIStyle.none) && fi != biliFavFolderIdx)
                    {
                        biliFavFolderIdx = fi;
                        BiliLoadFeed(5);
                    }
                    fx += fw + 6f;
                }
                gridTop += 30f;
            }

            // 如果小窗正在放视频，顶部显示一条精致的「返回正在播放」条
            if (biliCurItem != null && biliVp != null && (biliVp.isPlaying || biliVp.isPaused))
            {
                Rect npR = new Rect(px, gridTop, pw, 28f);
                ApFill(npR, 14f, new Color(biliPink.r, biliPink.g, biliPink.b, darkMode ? 0.20f : 0.11f));
                Color oc = GUI.color;
                GUI.color = biliPink;
                GUI.DrawTexture(new Rect(npR.x + 10f, npR.y + 6f, 16f, 16f), GetBiliGlyph(biliVp.isPlaying ? "play" : "pause"));
                GUI.color = oc;
                GUI.Label(new Rect(npR.x + 30f, npR.y, npR.width - 42f, 28f),
                    "正在播放：" + WxClip(biliCurItem.title, isTab ? 40 : 16), St(11, biliPink, TextAnchor.MiddleLeft, true));
                if (GUI.Button(npR, GUIContent.none, GUIStyle.none)) { biliInPlayer = true; BiliPipOpen = false; }
                gridTop += 34f;
            }

            float gridH = PanelRect.y + fullH - gridTop - 10f;
            Rect view = new Rect(px, gridTop, pw, Mathf.Max(80f, gridH));
            float cw = pw - 6f;

            if (biliLoading)
            {
                GUI.Label(view, "正在加载 B 站内容…", St(13, WxSub, TextAnchor.MiddleCenter, false));
            }
            else if (biliTab == 6)
            {
                // ========== 已关注 UP 主列表视图 ==========
                if (!string.IsNullOrEmpty(biliErr) && biliFollowings.Count == 0)
                {
                    GUI.Label(view, biliErr, St(13, WxSub, TextAnchor.MiddleCenter, true));
                }
                else
                {
                    int uCols = isTab ? 3 : 1;
                    float uGap = 10f;
                    float uCardW = Mathf.Floor((cw - uGap * (uCols - 1)) / uCols);
                    float uCardH = 64f;
                    int uRows = (biliFollowings.Count + uCols - 1) / uCols;
                    float uContentH = uRows * (uCardH + uGap) + (biliHasMore ? 44f : 12f);

                    biliFeedScroll = DragScroll("bilifeed", view, biliFeedScroll, uContentH);
                    if (biliHasMore && !biliLoadingMore && uContentH > view.height + 20f
                        && biliFeedScroll.y >= uContentH - view.height - 90f)
                        BiliLoadMoreFeed();

                    biliFeedScroll = GUI.BeginScrollView(view, biliFeedScroll,
                        new Rect(0f, 0f, cw, Mathf.Max(view.height, uContentH)), false, false, GUIStyle.none, GUIStyle.none);

                    for (int i = 0; i < biliFollowings.Count; i++)
                    {
                        BiliUpItem up = biliFollowings[i];
                        int r = i / uCols, c = i % uCols;
                        float x = c * (uCardW + uGap);
                        float y = r * (uCardH + uGap);
                        if (y + uCardH < biliFeedScroll.y - 120f || y > biliFeedScroll.y + view.height + 120f) continue;

                        Rect ur = new Rect(x, y, uCardW, uCardH);
                        ApCard(ur);
                        Rect faR = new Rect(x + 10f, y + 12f, 40f, 40f);
                        ApFill(faR, 20f, pillBg);
                        Texture2D fTex = BiliGetThumb(up.face);
                        if (fTex != null) GUI.DrawTexture(faR, fTex, ScaleMode.ScaleAndCrop);
                        GUI.Label(new Rect(x + 58f, y + 10f, uCardW - 68f, 20f), up.name, St(13, WxInk, TextAnchor.MiddleLeft, true));
                        GUI.Label(new Rect(x + 58f, y + 32f, uCardW - 68f, 20f),
                            string.IsNullOrEmpty(up.sign) ? "点击搜索该 UP 主投稿视频" : WxClip(up.sign, 20), St(10, WxSub, TextAnchor.MiddleLeft, false));
                        if (!biliUserMenuOpen && !biliSearchDropOpen && GUI.Button(ur, GUIContent.none, GUIStyle.none))
                        {
                            BiliExecuteSearch(up.name);
                            break;
                        }
                    }
                    if (biliHasMore || biliLoadingMore)
                    {
                        float ly = uRows * (uCardH + uGap) + 2f;
                        float lw = Mathf.Min(180f, cw);
                        ApButton(new Rect((cw - lw) * 0.5f, ly, lw, 30f),
                            biliLoadingMore ? "正在加载更多…" : "加载更多关注",
                            delegate { BiliLoadMoreFeed(); }, false);
                    }
                    GUI.EndScrollView();
                }
            }
            else if (!string.IsNullOrEmpty(biliErr) && biliItems.Count == 0)
            {
                GUI.Label(view, biliErr, St(13, WxSub, TextAnchor.MiddleCenter, true));
            }
            else
            {
                // ========== 3) 无边框现代 bilibili.com 视频瀑布流（严格按可视区渲染，彻底杜绝闪烁！） ==========
                int cols = isTab ? (pw >= 820f ? 4 : 3) : 2;
                float gapX = isTab ? 14f : 10f;
                float gapY = isTab ? 16f : 12f;
                float cardW = Mathf.Floor((cw - gapX * (cols - 1)) / cols);
                float thumbH = Mathf.Round(cardW * 9f / 16f);
                float cardH = thumbH + 56f;
                int rows = (biliItems.Count + cols - 1) / cols;
                float footerH = (biliHasMore || biliLoadingMore) ? 48f : 16f;
                float contentH = rows * (cardH + gapY) + footerH;

                biliFeedScroll = DragScroll("bilifeed", view, biliFeedScroll, contentH);
                if (biliHasMore && !biliLoadingMore && contentH > view.height + 20f
                    && biliFeedScroll.y >= contentH - view.height - 90f)
                {
                    BiliLoadMoreFeed();
                }

                biliFeedScroll = GUI.BeginScrollView(view, biliFeedScroll,
                    new Rect(0f, 0f, cw, Mathf.Max(view.height, contentH)), false, false, GUIStyle.none, GUIStyle.none);

                GUIStyle tSt = St(isTab ? 13 : 12, WxInk, TextAnchor.UpperLeft, true);
                tSt.clipping = TextClipping.Clip;
                Texture2D scrim = GetBiliScrimTex();

                for (int i = 0; i < biliItems.Count; i++)
                {
                    BiliItem it = biliItems[i];
                    int r = i / cols, c = i % cols;
                    float x = c * (cardW + gapX);
                    float y = r * (cardH + gapY);
                    // 仅绘制/加载当前视口附近的卡片，彻底根治滚动闪烁和显存抖动！
                    if (y + cardH < biliFeedScroll.y - 140f || y > biliFeedScroll.y + view.height + 140f) continue;

                    Rect cr = new Rect(x, y, cardW, cardH);

                    Rect tr = new Rect(x, y, cardW, thumbH);
                    ApFill(tr, 8f, darkMode ? new Color(0.16f, 0.17f, 0.21f, 1f) : new Color(0.90f, 0.91f, 0.93f, 1f));
                    Texture2D thTex = BiliGetThumb(it.pic);
                    if (thTex != null) GUI.DrawTexture(tr, thTex, ScaleMode.ScaleAndCrop);

                    Rect scrimR = new Rect(tr.x, tr.yMax - 28f, tr.width, 28f);
                    GUI.DrawTexture(scrimR, scrim);
                    if (!string.IsNullOrEmpty(it.stat))
                    {
                        Color oc = GUI.color;
                        GUI.color = new Color(1f, 1f, 1f, 0.92f);
                        GUI.DrawTexture(new Rect(tr.x + 6f, tr.yMax - 17f, 11f, 11f), GetBiliGlyph("play"));
                        GUI.color = oc;
                        GUI.Label(new Rect(tr.x + 19f, tr.yMax - 20f, tr.width - 70f, 18f),
                            it.stat.Replace("播放", ""), St(10, Color.white, TextAnchor.MiddleLeft, false));
                    }
                    if (!string.IsNullOrEmpty(it.duration))
                    {
                        GUI.Label(new Rect(tr.xMax - 54f, tr.yMax - 20f, 48f, 18f),
                            it.duration, St(10, Color.white, TextAnchor.MiddleRight, false));
                    }

                    GUI.Label(new Rect(x + 2f, y + thumbH + 6f, cardW - 4f, 34f), it.title, tSt);

                    Rect upBadge = new Rect(x + 2f, y + thumbH + 42f, 20f, 13f);
                    ApFill(upBadge, 3f, darkMode ? new Color(1f, 1f, 1f, 0.12f) : new Color(0f, 0f, 0f, 0.06f));
                    GUI.Label(upBadge, "UP", St(8, WxSub, TextAnchor.MiddleCenter, true));
                    GUI.Label(new Rect(x + 26f, y + thumbH + 40f, cardW - 28f, 16f),
                        WxClip(it.author, isTab ? 16 : 9), St(10, WxSub, TextAnchor.MiddleLeft, false));

                    if (!biliUserMenuOpen && !biliSearchDropOpen && GUI.Button(cr, GUIContent.none, GUIStyle.none))
                    {
                        BiliOpenVideo(it);
                        break;
                    }
                }

                if (biliHasMore || biliLoadingMore)
                {
                    float ly = rows * (cardH + gapY) + 2f;
                    float lw = Mathf.Min(180f, cw);
                    ApButton(new Rect((cw - lw) * 0.5f, ly, lw, 30f),
                        biliLoadingMore ? "正在加载更多…" : "加载更多视频",
                        delegate { BiliLoadMoreFeed(); }, false);
                }
                GUI.EndScrollView();
            }

            // ========== 4) 1:1 复刻 bilibili.com 网页版个人资料悬浮卡（大头像无缝覆盖原头像 + 多层柔光阴影） ==========
            if (biliUserMenuOpen && BiliLoggedIn())
            {
                float mw = 256f, mh = 342f;
                float mx = Mathf.Clamp(avR.center.x - mw * 0.5f, px, px + pw - mw);
                float my = avR.center.y + 12f; // 大头像圆心紧贴原小头像位置，直接无缝覆盖原头像！
                Rect mr = new Rect(mx, my, mw, mh);

                // 真·高斯柔光扩散阴影贴图（与手机外壳同源 ShadowTex，0 锯齿、0 色带断层！）
                Color cardBg = darkMode ? new Color(0.135f, 0.145f, 0.175f, 0.99f) : new Color(1f, 1f, 1f, 0.99f);
                const float shPad = 24f;
                if (biliProfShadowTex == null || biliProfShadowDark != darkMode)
                {
                    if (biliProfShadowTex != null) Destroy(biliProfShadowTex);
                    biliProfShadowDark = darkMode;
                    biliProfShadowTex = ShadowTex(
                        Mathf.RoundToInt(mw + shPad * 2f),
                        Mathf.RoundToInt(mh + shPad * 2f),
                        Mathf.RoundToInt(shPad),
                        12,
                        22f,
                        darkMode ? new Color(0.01f, 0.015f, 0.035f, 1f) : new Color(0.05f, 0.07f, 0.12f, 1f),
                        darkMode ? 0.45f : 0.20f);
                }
                if (biliProfShadowTex != null)
                    GUI.DrawTexture(new Rect(mr.x - shPad, mr.y - shPad + 4f, mw + shPad * 2f, mh + shPad * 2f), biliProfShadowTex);
                ApFill(new Rect(mr.x - 1f, mr.y - 1f, mr.width + 2f, mr.height + 2f), 13f,
                    darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.05f));
                ApFill(mr, 12f, cardBg);

                // 顶部跨界居中大圆形头像（刚好覆盖住原来的小头像！）
                float bigD = 62f;
                Rect bigAv = new Rect(mx + (mw - bigD) * 0.5f, my - bigD * 0.5f, bigD, bigD);
                ApFill(new Rect(bigAv.x - 2.5f, bigAv.y - 2.5f, bigD + 5f, bigD + 5f), (bigD + 5f) * 0.5f, cardBg);
                if (biliUserAvatar != null) GUI.DrawTexture(bigAv, biliUserAvatar);
                else
                {
                    ApFill(bigAv, bigD * 0.5f, biliPink);
                    GUI.Label(bigAv, string.IsNullOrEmpty(biliUserName) ? "B" : biliUserName.Substring(0, 1),
                        St(22, Color.white, TextAnchor.MiddleCenter, true));
                }
                if (GUI.Button(bigAv, GUIContent.none, GUIStyle.none)) biliUserMenuOpen = false;

                // 昵称 + LV 等级徽章 + 硬币 / B币
                GUI.Label(new Rect(mx + 14f, my + 38f, mw - 28f, 22f),
                    string.IsNullOrEmpty(biliUserName) ? ("UID " + biliUid) : biliUserName,
                    St(15, WxInk, TextAnchor.MiddleCenter, true));

                int lv = biliUserLevel > 0 ? biliUserLevel : 6;
                Color lvCol = (lv >= 6) ? new Color(0.92f, 0.18f, 0.22f, 1f) : (lv >= 4 ? new Color(0.96f, 0.52f, 0.18f, 1f) : new Color(0.24f, 0.68f, 0.92f, 1f));
                Rect lvR = new Rect(mx + (mw - 34f) * 0.5f, my + 63f, 34f, 15f);
                ApFill(lvR, 4f, lvCol);
                GUI.Label(lvR, "LV" + lv, St(9, Color.white, TextAnchor.MiddleCenter, true));

                GUI.Label(new Rect(mx + 14f, my + 82f, mw - 28f, 16f),
                    "硬币: " + biliUserCoins + "    B币: " + biliUserBCoins,
                    St(10, WxSub, TextAnchor.MiddleCenter, false));

                // 三栏居中数据：关注 / 粉丝 / 动态
                float colW = (mw - 24f) / 3f;
                string[] stNums = new string[] { biliStatFollowing.ToString(), biliStatFollower.ToString(), biliStatDynamic.ToString() };
                string[] stLbls = new string[] { "关注", "粉丝", "动态" };
                for (int si = 0; si < 3; si++)
                {
                    Rect sr = new Rect(mx + 12f + si * colW, my + 104f, colW, 40f);
                    GUI.Label(new Rect(sr.x, sr.y, sr.width, 22f), stNums[si], St(15, WxInk, TextAnchor.MiddleCenter, true));
                    GUI.Label(new Rect(sr.x, sr.y + 22f, sr.width, 16f), stLbls[si], St(10, WxSub, TextAnchor.MiddleCenter, false));
                    if (GUI.Button(sr, GUIContent.none, GUIStyle.none))
                    {
                        biliUserMenuOpen = false;
                        if (si == 0) BiliLoadFeed(6);
                        else if (si == 2) BiliLoadFeed(1);
                    }
                }

                // 轻分割线
                ApFill(new Rect(mx + 16f, my + 152f, mw - 32f, 1f), 0.5f, darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.06f));

                // 无边框现代菜单列表行（悬停高亮 + 右侧 > 箭头）
                string[] rowNames = new string[] { "我的收藏", "已关注 UP", "稍后再看", "历史记录" };
                int[] rowTabs = new int[] { 5, 6, 2, 3 };
                float ry = my + 160f;
                for (int ri = 0; ri < rowNames.Length; ri++)
                {
                    Rect rr = new Rect(mx + 12f, ry, mw - 24f, 32f);
                    bool hov = Event.current != null && rr.Contains(Event.current.mousePosition);
                    if (hov) ApFill(rr, 8f, pillBg);
                    GUI.Label(new Rect(rr.x + 12f, rr.y, rr.width - 36f, rr.height), rowNames[ri], St(12, WxInk, TextAnchor.MiddleLeft, false));
                    GUI.Label(new Rect(rr.xMax - 24f, rr.y, 18f, rr.height), "›", St(15, WxSub, TextAnchor.MiddleRight, false));
                    if (GUI.Button(rr, GUIContent.none, GUIStyle.none))
                    {
                        biliUserMenuOpen = false;
                        BiliLoadFeed(rowTabs[ri]);
                    }
                    ry += 34f;
                }

                // 轻分割线 + 底部无边框「退出登录」行（4 秒二次确认防误触）
                ApFill(new Rect(mx + 16f, ry + 4f, mw - 32f, 1f), 0.5f, darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.06f));
                bool outArm = Time.realtimeSinceStartup < biliLogoutConfirmUntil;
                Rect outR = new Rect(mx + 12f, ry + 10f, mw - 24f, 32f);
                bool outHov = Event.current != null && outR.Contains(Event.current.mousePosition);
                if (outArm) ApFill(outR, 8f, new Color(biliPink.r, biliPink.g, biliPink.b, darkMode ? 0.24f : 0.14f));
                else if (outHov) ApFill(outR, 8f, pillBg);
                GUI.Label(new Rect(outR.x + 12f, outR.y, outR.width - 24f, outR.height),
                    outArm ? "再次点击确认退出登录" : "退出登录",
                    St(12, outArm ? biliPink : WxSub, TextAnchor.MiddleLeft, outArm));
                if (GUI.Button(outR, GUIContent.none, GUIStyle.none))
                {
                    if (outArm) { biliUserMenuOpen = false; biliLogoutConfirmUntil = 0f; BiliLogout(); }
                    else biliLogoutConfirmUntil = Time.realtimeSinceStartup + 4f;
                }

                if (Event.current.type == EventType.MouseDown && !mr.Contains(Event.current.mousePosition)
                    && !bigAv.Contains(Event.current.mousePosition) && !avR.Contains(Event.current.mousePosition))
                {
                    biliUserMenuOpen = false;
                }
            }

            // ========== 5) 搜索框下拉面板（空框显「搜索历史」胶囊，输入显 B 站实时「搜索联想」！） ==========
            if (biliSearchDropOpen)
            {
                string kwTrim = (biliSearchText ?? "").Trim();
                bool showSug = kwTrim.Length > 0 && biliSuggests.Count > 0;
                bool showHist = kwTrim.Length == 0 && biliSearchHistory.Count > 0;
                if (showSug || showHist)
                {
                    float dw = Mathf.Clamp(inR.width, 220f, Mathf.Min(400f, pw));
                    float dx = Mathf.Clamp(inR.x, px, px + pw - dw);
                    float dy = inR.yMax + 6f;

                    if (showSug)
                    {
                        float dh = 26f + biliSuggests.Count * 30f + 8f;
                        Rect dr = new Rect(dx, dy, dw, dh);
                        ApFill(new Rect(dr.x - 2f, dr.y - 2f, dr.width + 4f, dr.height + 6f), 14f, new Color(0f, 0f, 0f, 0.22f));
                        ApCard(dr);
                        GUI.Label(new Rect(dx + 12f, dy + 6f, dw - 24f, 18f), "搜索联想", St(10, WxSub, TextAnchor.MiddleLeft, true));
                        for (int si = 0; si < biliSuggests.Count; si++)
                        {
                            string sg = biliSuggests[si];
                            Rect sr = new Rect(dx + 6f, dy + 26f + si * 30f, dw - 12f, 28f);
                            bool hov = Event.current != null && sr.Contains(Event.current.mousePosition);
                            if (hov) ApFill(sr, 8f, pillBg);
                            Color oc = GUI.color;
                            GUI.color = WxSub;
                            GUI.DrawTexture(new Rect(sr.x + 8f, sr.y + 7f, 14f, 14f), GetBiliGlyph("search"));
                            GUI.color = oc;
                            GUI.Label(new Rect(sr.x + 28f, sr.y, sr.width - 34f, 28f), sg, St(12, WxInk, TextAnchor.MiddleLeft, false));
                            if (GUI.Button(sr, GUIContent.none, GUIStyle.none))
                            {
                                BiliExecuteSearch(sg);
                                break;
                            }
                        }
                        if (Event.current.type == EventType.MouseDown && !dr.Contains(Event.current.mousePosition) && !inR.Contains(Event.current.mousePosition))
                            biliSearchDropOpen = false;
                    }
                    else if (showHist)
                    {
                        // 流式排布搜索历史胶囊
                        float cx = dx + 12f, cy = dy + 32f;
                        List<Rect> chipRects = new List<Rect>();
                        for (int hi = 0; hi < biliSearchHistory.Count; hi++)
                        {
                            string hs = WxClip(biliSearchHistory[hi], 12);
                            float hw = Mathf.Clamp(hs.Length * 11f + 22f, 48f, dw - 24f);
                            if (cx + hw > dx + dw - 12f) { cx = dx + 12f; cy += 30f; }
                            chipRects.Add(new Rect(cx, cy, hw, 24f));
                            cx += hw + 6f;
                        }
                        float dh = (cy + 34f) - dy;
                        Rect dr = new Rect(dx, dy, dw, dh);
                        ApFill(new Rect(dr.x - 2f, dr.y - 2f, dr.width + 4f, dr.height + 6f), 14f, new Color(0f, 0f, 0f, 0.22f));
                        ApCard(dr);

                        GUI.Label(new Rect(dx + 12f, dy + 8f, dw - 76f, 18f), "搜索历史", St(11, WxSub, TextAnchor.MiddleLeft, true));
                        Rect clrR = new Rect(dx + dw - 48f, dy + 6f, 38f, 20f);
                        GUI.Label(clrR, "清空", St(10, biliPink, TextAnchor.MiddleRight, true));
                        if (GUI.Button(clrR, GUIContent.none, GUIStyle.none))
                        {
                            biliSearchHistory.Clear();
                            BiliSaveSearchHistory();
                            biliSearchDropOpen = false;
                        }
                        for (int hi = 0; hi < chipRects.Count && hi < biliSearchHistory.Count; hi++)
                        {
                            Rect cr = chipRects[hi];
                            ApFill(cr, 12f, pillBg);
                            GUI.Label(cr, WxClip(biliSearchHistory[hi], 12), St(11, WxInk, TextAnchor.MiddleCenter, false));
                            if (GUI.Button(cr, GUIContent.none, GUIStyle.none))
                            {
                                BiliExecuteSearch(biliSearchHistory[hi]);
                                break;
                            }
                        }
                        if (Event.current.type == EventType.MouseDown && !dr.Contains(Event.current.mousePosition) && !inR.Contains(Event.current.mousePosition))
                            biliSearchDropOpen = false;
                    }
                }
                else if (Event.current.type == EventType.MouseDown && !inR.Contains(Event.current.mousePosition))
                {
                    biliSearchDropOpen = false;
                }
            }
        }

        // 现代影院级播放器：画面全铺 + 底部半透明黑玻璃悬浮控条 + 全矢量 SDF 图标（平板/手机 0 错位！）
        private void DrawBiliPlayerView(float top, float px, float pw, float bodyH, Color biliPink)
        {
            bool narrow = pw < 440f;
            float vidW = pw;
            float vidH = vidW * 9f / 16f;
            float maxVidH = narrow ? Mathf.Max(180f, bodyH - 76f) : Mathf.Max(200f, bodyH);
            if (vidH > maxVidH)
            {
                vidH = maxVidH;
                vidW = vidH * 16f / 9f;
            }
            float vx = px + (pw - vidW) * 0.5f;
            float vy = narrow ? top : (top + Mathf.Max(0f, (bodyH - vidH) * 0.45f));
            Rect vidR = new Rect(vx, vy, vidW, vidH);

            // 精致影院深黑圆角画面框
            ApFill(new Rect(vidR.x - 1f, vidR.y - 1f, vidR.width + 2f, vidR.height + 2f), 15f,
                darkMode ? new Color(1f, 1f, 1f, 0.14f) : new Color(0f, 0f, 0f, 0.12f));
            ApFill(vidR, 14f, Color.black);
            if (biliVp != null && biliRt != null && biliVp.isPrepared)
            {
                GUI.DrawTexture(vidR, biliRt, ScaleMode.ScaleToFit);
                BiliDrawDanmakuOverlay(vidR, vidW >= 560f ? 15 : 11);
            }
            else
            {
                GUI.Label(vidR, string.IsNullOrEmpty(biliPlayStatus) ? "正在缓冲视频画面…" : biliPlayStatus,
                    St(13, Color.white, TextAnchor.MiddleCenter, true));
            }

            // 悬浮黑玻璃控制条：平板直接叠在画面底部（现代影院感），手机太窄时紧贴画面下方（保证 100% 不遮字不错位）
            float hudH = 58f;
            Rect hudR = narrow
                ? new Rect(px, vidR.yMax + 10f, pw, hudH)
                : new Rect(vidR.x + 12f, vidR.yMax - hudH - 10f, vidR.width - 24f, hudH);

            // 点击画面空白处切换播放/暂停（避开底部控制条区域）
            Rect clickPlayR = narrow ? vidR : new Rect(vidR.x, vidR.y, vidR.width, vidR.height - hudH - 12f);
            if (biliVp != null && biliVp.isPrepared && GUI.Button(clickPlayR, GUIContent.none, GUIStyle.none))
            {
                if (biliVp.isPlaying) biliVp.Pause();
                else biliVp.Play();
            }

            // 现代毛玻璃深色控条底板
            ApFill(hudR, 14f, narrow
                ? (darkMode ? new Color(0.14f, 0.15f, 0.19f, 0.96f) : new Color(0.11f, 0.12f, 0.15f, 0.92f))
                : new Color(0.05f, 0.06f, 0.08f, 0.74f));

            double curSec = (biliVp != null && biliVp.isPrepared) ? biliVp.time : 0.0;
            double totSec = (biliVp != null && biliVp.isPrepared) ? biliVp.length : 0.0;
            float prog = totSec > 0.5 ? Mathf.Clamp01((float)(curSec / totSec)) : 0f;

            // 1) 顶部纤细粉色发光进度条 + 白色圆点游标
            Rect barR = new Rect(hudR.x + 14f, hudR.y + 10f, hudR.width - 28f, 5f);
            ApFill(barR, 2.5f, new Color(1f, 1f, 1f, 0.24f));
            if (prog > 0.002f)
            {
                ApFill(new Rect(barR.x, barR.y, barR.width * prog, barR.height), 2.5f, biliPink);
                float knobX = barR.x + barR.width * prog;
                ApFill(new Rect(knobX - 5.5f, barR.y - 3f, 11f, 11f), 5.5f, Color.white);
            }
            Rect barHit = new Rect(barR.x, hudR.y + 2f, barR.width, 20f);
            if (totSec > 0.5 && (Event.current.type == EventType.MouseDown || Event.current.type == EventType.MouseDrag)
                && barHit.Contains(Event.current.mousePosition))
            {
                float np = Mathf.Clamp01((Event.current.mousePosition.x - barR.x) / Mathf.Max(1f, barR.width));
                biliVp.time = np * totSec;
                Event.current.Use();
            }

            // 2) 下方全矢量图标行（左侧：播放/暂停 + 时间；右侧：弹幕 + 倍速 + 音量 + 画中画小窗）
            float rowY = hudR.y + 22f;
            float ic = 28f;
            bool playing = biliVp != null && biliVp.isPlaying;

            // 左侧：播放/暂停矢量按钮 + 时间文本
            if (BiliIconButton(new Rect(hudR.x + 10f, rowY, ic, ic), playing ? "pause" : "play",
                Color.white, biliPink, 14f))
            {
                if (biliVp != null && biliVp.isPrepared) { if (biliVp.isPlaying) biliVp.Pause(); else biliVp.Play(); }
            }
            string timeTxt = BiliFmtDur((long)curSec) + " / " + BiliFmtDur((long)totSec);
            GUI.Label(new Rect(hudR.x + 44f, rowY, 92f, ic), timeTxt, St(10, new Color(1f, 1f, 1f, 0.86f), TextAnchor.MiddleLeft, false));

            // 右侧从右往左精准排布（任何宽度下 100% 绝对不会重叠！）
            float rx = hudR.xMax - 10f;
            Color pillBg = new Color(1f, 1f, 1f, 0.14f);

            // [画中画小窗图标]
            rx -= ic;
            if (BiliIconButton(new Rect(rx, rowY, ic, ic), "pip", Color.white,
                new Color(biliPink.r, biliPink.g, biliPink.b, 0.88f), 14f))
            {
                BiliPipOpen = true;
                open = false;
            }
            rx -= 6f;

            // [音量条（仅平板宽屏显示）+ 静音/声音图标]
            if (!narrow && hudR.width >= 480f)
            {
                float vw = 68f;
                rx -= vw;
                Rect volR = new Rect(rx, rowY + 11f, vw, 5f);
                ApFill(volR, 2.5f, new Color(1f, 1f, 1f, 0.22f));
                float vv = biliMuted ? 0f : biliVolume;
                if (vv > 0.01f) ApFill(new Rect(volR.x, volR.y, vw * vv, 5f), 2.5f, Color.white);
                Rect volHit = new Rect(volR.x, rowY, vw, ic);
                if ((Event.current.type == EventType.MouseDown || Event.current.type == EventType.MouseDrag)
                    && volHit.Contains(Event.current.mousePosition))
                {
                    biliVolume = Mathf.Clamp01((Event.current.mousePosition.x - volR.x) / vw);
                    biliMuted = (biliVolume <= 0.01f);
                    if (biliAudio != null) biliAudio.volume = biliVolume;
                    Event.current.Use();
                }
                rx -= 4f;
            }

            rx -= ic;
            if (BiliIconButton(new Rect(rx, rowY, ic, ic), biliMuted ? "mute" : "vol", Color.white, pillBg, 14f))
            {
                biliMuted = !biliMuted;
                if (biliAudio != null) biliAudio.volume = biliMuted ? 0f : biliVolume;
            }
            rx -= 6f;

            // [倍速胶囊]
            float spW = 38f;
            rx -= spW;
            Rect spR = new Rect(rx, rowY + 2f, spW, ic - 4f);
            ApFill(spR, 12f, pillBg);
            GUI.Label(spR, BiliSpeeds[biliSpeedIdx].ToString("0.##") + "x", St(10, Color.white, TextAnchor.MiddleCenter, true));
            if (GUI.Button(spR, GUIContent.none, GUIStyle.none))
            {
                biliSpeedIdx = (biliSpeedIdx + 1) % BiliSpeeds.Length;
                if (biliVp != null) biliVp.playbackSpeed = BiliSpeeds[biliSpeedIdx];
            }
            rx -= 6f;

            // [弹幕开关图标]
            rx -= ic;
            if (BiliIconButton(new Rect(rx, rowY, ic, ic), "danmu",
                biliDanmuOn ? Color.white : new Color(1f, 1f, 1f, 0.45f),
                biliDanmuOn ? new Color(biliPink.r, biliPink.g, biliPink.b, 0.85f) : pillBg, 14f))
            {
                biliDanmuOn = !biliDanmuOn;
            }
        }

        // ================= 高清 SDF 哔哩哔哩小电视图标（128×128 抗锯齿） =================
        private Texture2D biliAppIconTex = null;

        private static float BiliSdSegment(float px, float py, float ax, float ay, float bx, float by)
        {
            float pax = px - ax, pay = py - ay;
            float bax = bx - ax, bay = by - ay;
            float denom = bax * bax + bay * bay;
            float h = denom > 1e-6f ? Mathf.Clamp01((pax * bax + pay * bay) / denom) : 0f;
            float dx = pax - bax * h, dy = pay - bay * h;
            return Mathf.Sqrt(dx * dx + dy * dy);
        }

        private static float BiliSdRoundBox(float px, float py, float bx, float by, float r)
        {
            float qx = Mathf.Abs(px) - bx + r;
            float qy = Mathf.Abs(py) - by + r;
            return Mathf.Sqrt(Mathf.Max(qx, 0f) * Mathf.Max(qx, 0f) + Mathf.Max(qy, 0f) * Mathf.Max(qy, 0f))
                + Mathf.Min(Mathf.Max(qx, qy), 0f) - r;
        }

        private Texture2D GetBiliAppIconTex()
        {
            if (biliAppIconTex != null) return biliAppIconTex;
            const int N = 128;
            Texture2D t = new Texture2D(N, N, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[N * N];

            Color topC = new Color(1.000f, 0.490f, 0.650f, 1f);
            Color botC = new Color(0.960f, 0.375f, 0.545f, 1f);

            for (int iy = 0; iy < N; iy++)
            {
                // y 向上为正，归一化到 [-1, 1]
                float ny = ((iy + 0.5f) / N - 0.5f) * 2f;
                Color bg = Color.Lerp(botC, topC, (ny + 1f) * 0.5f);
                for (int ix = 0; ix < N; ix++)
                {
                    float nx = ((ix + 0.5f) / N - 0.5f) * 2f;

                    // 1) 圆角方形粉底
                    float dBg = BiliSdRoundBox(nx, ny, 0.94f, 0.94f, 0.44f);
                    float aBg = Mathf.Clamp01(0.5f - dBg * N * 0.5f);
                    if (aBg <= 0.002f) { px[iy * N + ix] = new Color32(0, 0, 0, 0); continue; }

                    // 2) 白色小电视轮廓：圆角矩形空心框（偏下一点，给上方两根天线留空间）
                    float tvCy = -0.10f;
                    float dTvBox = BiliSdRoundBox(nx, ny - tvCy, 0.56f, 0.42f, 0.16f);
                    float dTvStroke = Mathf.Abs(dTvBox) - 0.055f;

                    // 3) 顶部两根经典斜天线（左 \  右 /）
                    float dAntL = BiliSdSegment(nx, ny, -0.30f, 0.55f, -0.12f, 0.33f) - 0.048f;
                    float dAntR = BiliSdSegment(nx, ny, 0.30f, 0.55f, 0.12f, 0.33f) - 0.048f;

                    // 4) 屏幕里的两只经典开心小斜眼（左 /  右 \，外低内高）
                    float dEyeL = BiliSdSegment(nx, ny, -0.28f, -0.10f, -0.15f, -0.02f) - 0.046f;
                    float dEyeR = BiliSdSegment(nx, ny, 0.28f, -0.10f, 0.15f, -0.02f) - 0.046f;

                    // 5) 底部两个小圆脚
                    float dFootL = BiliSdSegment(nx, ny, -0.34f, -0.52f, -0.34f, -0.57f) - 0.045f;
                    float dFootR = BiliSdSegment(nx, ny, 0.34f, -0.52f, 0.34f, -0.57f) - 0.045f;

                    // 6) 中间开心小微笑（外高内低）
                    float dMouthL = BiliSdSegment(nx, ny, -0.09f, -0.21f, 0.0f, -0.26f) - 0.028f;
                    float dMouthR = BiliSdSegment(nx, ny, 0.09f, -0.21f, 0.0f, -0.26f) - 0.028f;

                    float dWhite = Mathf.Min(dTvStroke, Mathf.Min(dAntL, dAntR));
                    dWhite = Mathf.Min(dWhite, Mathf.Min(dEyeL, dEyeR));
                    dWhite = Mathf.Min(dWhite, Mathf.Min(dFootL, dFootR));
                    dWhite = Mathf.Min(dWhite, Mathf.Min(dMouthL, dMouthR));

                    float wMask = Mathf.Clamp01(0.5f - dWhite * N * 0.5f);
                    Color c = Color.Lerp(bg, Color.white, wMask);
                    px[iy * N + ix] = new Color32(
                        (byte)Mathf.Clamp(Mathf.RoundToInt(c.r * 255f), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt(c.g * 255f), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt(c.b * 255f), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt(aBg * 255f), 0, 255));
                }
            }
            t.SetPixels32(px);
            t.Apply(false, false);
            biliAppIconTex = t;
            return t;
        }

        // ================= 桌面画中画悬浮小窗（即使关掉手机/平板也能挂在游戏画面角落！） =================
        private void DrawBiliPipWindow()
        {
            // 当平板正开着并且就在 B 站播放器里时，不重复画小窗
            if (!BiliPipOpen || (open && page == 35 && biliInPlayer))
            {
                BiliPipScreenRect = new Rect(0, 0, 0, 0);
                return;
            }
            if (biliVp == null || biliCurItem == null)
            {
                BiliPipOpen = false;
                BiliPipScreenRect = new Rect(0, 0, 0, 0);
                return;
            }

            BuildAppUi();
            float[] pipWs = new float[] { 320f, 440f, 580f };
            float w = pipWs[Mathf.Clamp(biliPipSizeIdx, 0, 2)];
            float h = Mathf.Round(w * 9f / 16f);
            if (biliPipX < 0f || biliPipY < 0f)
            {
                biliPipX = Screen.width - w - 24f;
                biliPipY = Screen.height - h - 76f;
            }
            biliPipX = Mathf.Clamp(biliPipX, 8f, Mathf.Max(8f, Screen.width - w - 8f));
            biliPipY = Mathf.Clamp(biliPipY, 8f, Mathf.Max(8f, Screen.height - h - 8f));

            Rect r = new Rect(biliPipX, biliPipY, w, h);
            BiliPipScreenRect = r;
            Color biliPink = new Color(0.984f, 0.447f, 0.600f, 1f);

            // 阴影 + 外框 + 视频画面
            ApFill(new Rect(r.x - 4f, r.y - 3f, r.width + 8f, r.height + 9f), 14f, new Color(0f, 0f, 0f, 0.42f));
            ApFill(new Rect(r.x - 1.5f, r.y - 1.5f, r.width + 3f, r.height + 3f), 11f, new Color(1f, 1f, 1f, 0.22f));
            ApFill(r, 10f, Color.black);
            if (biliRt != null && biliVp.isPrepared)
            {
                GUI.DrawTexture(r, biliRt, ScaleMode.ScaleToFit);
                BiliDrawDanmakuOverlay(r, biliPipSizeIdx == 0 ? 11 : 13);
            }
            else
            {
                GUI.Label(r, string.IsNullOrEmpty(biliPlayStatus) ? "缓冲中…" : biliPlayStatus,
                    St(12, Color.white, TextAnchor.MiddleCenter, true));
            }

            // 鼠标悬停时显示极简半透明控制条（不悬停时 100% 纯净无遮挡画面！）
            Event e = Event.current;
            bool hover = e != null && r.Contains(e.mousePosition);
            if (hover || biliPipDragging)
            {
                // 顶部栏：标题 + 调大小 + 展开矢量图标 + 关闭矢量图标
                Rect topBar = new Rect(r.x, r.y, r.width, 28f);
                ApFill(topBar, 8f, new Color(0f, 0f, 0f, 0.62f));
                GUI.Label(new Rect(r.x + 8f, r.y, r.width - 100f, 28f),
                    WxClip(biliCurItem.title, biliPipSizeIdx == 0 ? 15 : 28), St(11, Color.white, TextAnchor.MiddleLeft, true));

                string[] sLbls = new string[] { "小", "中", "大" };
                Rect szBtn = new Rect(r.xMax - 88f, r.y + 4f, 26f, 20f);
                Rect exBtn = new Rect(r.xMax - 58f, r.y + 4f, 24f, 20f);
                Rect clBtn = new Rect(r.xMax - 30f, r.y + 4f, 24f, 20f);

                ApFill(szBtn, 6f, new Color(1f, 1f, 1f, 0.18f));
                GUI.Label(szBtn, sLbls[biliPipSizeIdx], St(10, Color.white, TextAnchor.MiddleCenter, true));
                if (GUI.Button(szBtn, GUIContent.none, GUIStyle.none))
                {
                    biliPipSizeIdx = (biliPipSizeIdx + 1) % 3;
                    if (e != null) e.Use();
                }

                if (BiliIconButton(exBtn, "expand", Color.white, new Color(biliPink.r, biliPink.g, biliPink.b, 0.85f), 6f))
                {
                    BiliPipOpen = false;
                    open = true;
                    page = 35;
                    biliInPlayer = true;
                    if (e != null) e.Use();
                }

                if (BiliIconButton(clBtn, "close", Color.white, new Color(0.88f, 0.24f, 0.28f, 0.85f), 6f))
                {
                    BiliStopPlayback();
                    if (e != null) e.Use();
                    return;
                }

                // 底部栏：全矢量图标（播放/暂停 + 粉色进度条 + 弹幕 + 声音）
                Rect botBar = new Rect(r.x, r.yMax - 30f, r.width, 30f);
                ApFill(botBar, 8f, new Color(0f, 0f, 0f, 0.68f));

                Rect ppBtn = new Rect(r.x + 6f, r.yMax - 26f, 22f, 22f);
                if (BiliIconButton(ppBtn, biliVp.isPlaying ? "pause" : "play", Color.white, biliPink, 11f))
                {
                    if (biliVp.isPlaying) biliVp.Pause(); else biliVp.Play();
                    if (e != null) e.Use();
                }

                Rect dmBtn = new Rect(r.xMax - 54f, r.yMax - 26f, 22f, 22f);
                if (BiliIconButton(dmBtn, "danmu", biliDanmuOn ? Color.white : new Color(1f, 1f, 1f, 0.45f),
                    biliDanmuOn ? new Color(biliPink.r, biliPink.g, biliPink.b, 0.82f) : new Color(1f, 1f, 1f, 0.16f), 11f))
                {
                    biliDanmuOn = !biliDanmuOn;
                    if (e != null) e.Use();
                }

                Rect muBtn = new Rect(r.xMax - 28f, r.yMax - 26f, 22f, 22f);
                if (BiliIconButton(muBtn, biliMuted ? "mute" : "vol", Color.white, new Color(1f, 1f, 1f, 0.16f), 11f))
                {
                    biliMuted = !biliMuted;
                    if (biliAudio != null) biliAudio.volume = biliMuted ? 0f : biliVolume;
                    if (e != null) e.Use();
                }

                // 进度条
                double curSec = biliVp.isPrepared ? biliVp.time : 0.0;
                double totSec = biliVp.isPrepared ? biliVp.length : 0.0;
                float prog = totSec > 0.5 ? Mathf.Clamp01((float)(curSec / totSec)) : 0f;
                Rect pbR = new Rect(ppBtn.xMax + 8f, r.yMax - 17f, dmBtn.x - ppBtn.xMax - 16f, 5f);
                ApFill(pbR, 2.5f, new Color(1f, 1f, 1f, 0.25f));
                if (prog > 0.002f)
                {
                    ApFill(new Rect(pbR.x, pbR.y, pbR.width * prog, 5f), 2.5f, biliPink);
                    ApFill(new Rect(pbR.x + pbR.width * prog - 4.5f, pbR.y - 2f, 9f, 9f), 4.5f, Color.white);
                }
                Rect pbHit = new Rect(pbR.x, r.yMax - 28f, pbR.width, 24f);
                if (totSec > 0.5 && e != null && (e.type == EventType.MouseDown || e.type == EventType.MouseDrag) && pbHit.Contains(e.mousePosition))
                {
                    biliVp.time = Mathf.Clamp01((e.mousePosition.x - pbR.x) / Mathf.Max(1f, pbR.width)) * totSec;
                    e.Use();
                }
            }

            // 拖拽整个悬浮小窗（避开顶部按钮与底部控制条）
            if (e != null)
            {
                Rect dragArea = new Rect(r.x, r.y, r.width, r.height - 30f);
                if (e.type == EventType.MouseDown && e.button == 0 && dragArea.Contains(e.mousePosition))
                {
                    biliPipDragging = true;
                    biliPipDragOff = e.mousePosition - new Vector2(biliPipX, biliPipY);
                    e.Use();
                }
                else if (e.type == EventType.MouseUp) biliPipDragging = false;
                else if (biliPipDragging && e.type == EventType.MouseDrag)
                {
                    biliPipX = Mathf.Clamp(e.mousePosition.x - biliPipDragOff.x, 8f, Mathf.Max(8f, Screen.width - w - 8f));
                    biliPipY = Mathf.Clamp(e.mousePosition.y - biliPipDragOff.y, 8f, Mathf.Max(8f, Screen.height - h - 8f));
                    e.Use();
                }
            }
        }
    }
}
