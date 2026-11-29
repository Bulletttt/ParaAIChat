// QqMusicApi.cs —— QQ 音乐音源支持：Cookie 登录、搜索、直链、歌词、我的歌单、歌单详情与动态首页推荐
// 与 NcmApi.cs 完全解耦：切换音源（网易云 / QQ 音乐）即时生效，不改动任何存档结构体。

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx.Configuration;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        private ConfigEntry<int> cfgMusicSource;

        private void InitMusicSourceCfg()
        {
            if (cfgMusicSource == null)
                cfgMusicSource = Config.Bind("Music", "Source", 0, "音乐音源：0 网易云音乐 / 1 QQ 音乐");
        }

        private int MusicSource
        {
            get { InitMusicSourceCfg(); return Mathf.Clamp(cfgMusicSource.Value, 0, 1); }
        }

        private bool IsQqMusic { get { return MusicSource == 1; } }

        private void SetMusicSource(int src)
        {
            InitMusicSourceCfg();
            int v = Mathf.Clamp(src, 0, 1);
            if (cfgMusicSource.Value == v) return;
            cfgMusicSource.Value = v;
            try { Config.Save(); } catch { }
            // 切换音源时重置首页推荐与歌单缓存，并自动拉取新音源数据
            muLists.Clear();
            nsDailySongs.Clear();
            nsRecLists.Clear();
            nsHomeLoaded = false;
            nsHomeLoading = false;
            muStatus = "";
            NsLoadHome(true);
        }

        // ================= QQ 音乐登录态（qq_login.json） =================
        private class QqLogin
        {
            public string uin = "";
            public string cookie = "";
            public string nick = "";
            public int vip = 0;
        }
        private QqLogin qqLogin = null;
        private bool qqLoginTried = false;

        // QQ 登录弹窗状态
        private bool qqLoginOpen = false;
        private string qqInputCookie = "";
        private string qqInputNick = "";
        private string qqLoginMsg = "";

        private string QqLoginPath() { return Path.Combine(DataRoot, "qq_login.json"); }

        private void QqLoadLogin()
        {
            qqLoginTried = true;
            qqLogin = null;
            try
            {
                if (!File.Exists(QqLoginPath())) return;
                JObject j = JObject.Parse(File.ReadAllText(QqLoginPath(), Encoding.UTF8));
                QqLogin l = new QqLogin();
                l.uin = j["uin"] == null ? "" : ((string)j["uin"]).Trim();
                l.cookie = j["cookie"] == null ? "" : ((string)j["cookie"]).Trim();
                l.nick = j["nick"] == null ? "" : ((string)j["nick"]).Trim();
                l.vip = j["vip"] == null ? 0 : (int)j["vip"];
                if (!string.IsNullOrEmpty(l.cookie) || !string.IsNullOrEmpty(l.uin))
                    qqLogin = l;
            }
            catch { qqLogin = null; }
        }

        private bool QqLogged
        {
            get { if (!qqLoginTried) QqLoadLogin(); return qqLogin != null; }
        }

        private string QqUin
        {
            get { return (QqLogged && !string.IsNullOrEmpty(qqLogin.uin)) ? qqLogin.uin : "0"; }
        }

        private string QqCookie
        {
            get { return (QqLogged && !string.IsNullOrEmpty(qqLogin.cookie)) ? qqLogin.cookie : ""; }
        }

        private bool MuAnyLogged { get { return IsQqMusic ? QqLogged : NcmLogged; } }

        private string MuAccountNick
        {
            get
            {
                if (IsQqMusic) return (QqLogged && !string.IsNullOrEmpty(qqLogin.nick)) ? qqLogin.nick : (QqLogged ? ("QQ " + qqLogin.uin) : "音乐账号");
                return (NcmLogged && !string.IsNullOrEmpty(ncm.nick)) ? ncm.nick : "音乐账号";
            }
        }

        private int MuAccountVip
        {
            get
            {
                if (IsQqMusic) return QqLogged ? qqLogin.vip : 0;
                return (NcmLogged && ncm != null) ? ncm.vip : 0;
            }
        }

        private static string ExtractQqUinFromCookie(string ck)
        {
            if (string.IsNullOrEmpty(ck)) return "";
            Match m = Regex.Match(ck, @"(?:^|;\s*)(?:uin|p_uin|wxuin)=[oO]?0*(\d{5,15})");
            return m.Success ? m.Groups[1].Value : "";
        }

        private void QqSaveCookieLogin(string rawCookie, string nick)
        {
            string ck = (rawCookie ?? "").Replace("\r", "").Replace("\n", "").Trim();
            if (ck.Length < 6) { qqLoginMsg = "请先粘贴有效的 QQ 音乐 Cookie"; return; }
            string uin = ExtractQqUinFromCookie(ck);
            if (string.IsNullOrEmpty(uin))
            {
                // 如果用户只填了纯数字 QQ 号，也允许导入公开歌单
                Match dm = Regex.Match(ck, @"^\d{5,15}$");
                if (dm.Success) { uin = dm.Value; ck = ""; }
                else { qqLoginMsg = "未在 Cookie 里找到 uin=QQ号，请完整复制 y.qq.com Cookie"; return; }
            }
            QqLogin l = new QqLogin();
            l.uin = uin;
            l.cookie = ck;
            l.nick = string.IsNullOrEmpty(nick) ? ("QQ " + uin) : nick.Trim();
            l.vip = ck.IndexOf("qm_keyst=", StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 0;
            try
            {
                JObject o = new JObject();
                o["uin"] = l.uin;
                o["cookie"] = l.cookie;
                o["nick"] = l.nick;
                o["vip"] = l.vip;
                WriteJsonAtomic(QqLoginPath(), o.ToString());
                qqLogin = l;
                qqLoginTried = true;
                qqLoginOpen = false;
                qqLoginMsg = "";
                muLists.Clear();
                nsHomeLoaded = false;
                NsLoadHome(true);
            }
            catch (Exception e) { qqLoginMsg = "保存失败：" + e.Message; }
        }

        private void QqLogout()
        {
            try { if (File.Exists(QqLoginPath())) File.Delete(QqLoginPath()); } catch { }
            qqLogin = null;
            qqLoginTried = true;
            qqLoginOpen = false;
            muLists.Clear();
            nsHomeLoaded = false;
            NsLoadHome(true);
        }

        // ================= QQ 音乐 HTTP 工具 =================
        private IEnumerator QqPostMusicu(JObject body, Action<JObject, string> done)
        {
            string json = body.ToString(Newtonsoft.Json.Formatting.None);
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            UnityWebRequest req = new UnityWebRequest("https://u.y.qq.com/cgi-bin/musicu.fcg", "POST");
            req.uploadHandler = new UploadHandlerRaw(bytes);
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("Content-Type", "application/json; charset=utf-8");
            req.SetRequestHeader("Referer", "https://y.qq.com/");
            req.SetRequestHeader("Origin", "https://y.qq.com");
            req.SetRequestHeader("User-Agent", MuUa);
            if (!string.IsNullOrEmpty(QqCookie)) req.SetRequestHeader("Cookie", QqCookie);
            req.timeout = 18;
            yield return req.SendWebRequest();

            string err = null; JObject j = null;
            if (req.isNetworkError || req.isHttpError) err = "网络错误 " + req.responseCode;
            else
            {
                string txt = req.downloadHandler == null ? "" : req.downloadHandler.text;
                try { j = JObject.Parse(txt); }
                catch { err = "QQ音乐返回格式异常"; }
            }
            try { req.Dispose(); } catch { }
            if (done != null) done(j, err);
        }

        private IEnumerator QqGetJson(string url, Action<JObject, string> done)
        {
            UnityWebRequest req = UnityWebRequest.Get(url);
            req.SetRequestHeader("Referer", "https://y.qq.com/");
            req.SetRequestHeader("User-Agent", MuUa);
            if (!string.IsNullOrEmpty(QqCookie)) req.SetRequestHeader("Cookie", QqCookie);
            req.timeout = 18;
            yield return req.SendWebRequest();

            string err = null; JObject j = null;
            if (req.isNetworkError || req.isHttpError) err = "网络错误 " + req.responseCode;
            else
            {
                string txt = req.downloadHandler == null ? "" : req.downloadHandler.text;
                if (!string.IsNullOrEmpty(txt))
                {
                    int a = txt.IndexOf('{');
                    int b = txt.LastIndexOf('}');
                    if (a >= 0 && b > a)
                    {
                        try { j = JObject.Parse(txt.Substring(a, b - a + 1)); }
                        catch { err = "解析失败"; }
                    }
                    else err = "返回非 JSON";
                }
            }
            try { req.Dispose(); } catch { }
            if (done != null) done(j, err);
        }

        private static Song QqSongFromJson(JObject o)
        {
            if (o == null) return null;
            string mid = o["mid"] != null ? (string)o["mid"] : (o["songmid"] != null ? (string)o["songmid"] : "");
            string name = o["title"] != null ? (string)o["title"] : (o["name"] != null ? (string)o["name"] : (o["songname"] != null ? (string)o["songname"] : ""));
            if (string.IsNullOrEmpty(mid) || string.IsNullOrEmpty(name)) return null;

            Song s = new Song();
            s.isQq = true;
            s.mid = mid;
            long idVal = 0;
            try
            {
                if (o["id"] != null) idVal = (long)o["id"];
                else if (o["songid"] != null) idVal = (long)o["songid"];
            }
            catch { }
            s.id = idVal != 0 ? (idVal + 900000000000L) : (Math.Abs((long)mid.GetHashCode()) + 900000000000L);
            s.name = name;
            int iv = 0;
            try { if (o["interval"] != null) iv = (int)o["interval"]; } catch { }
            s.durMs = iv * 1000;

            try
            {
                JToken pay = o["pay"];
                if (pay != null && pay["pay_play"] != null && (int)pay["pay_play"] > 0) s.fee = 1;
                else if (pay != null && pay["payplay"] != null && (int)pay["payplay"] > 0) s.fee = 1;
            }
            catch { }

            string albMid = "";
            try
            {
                if (o["album"] != null)
                {
                    s.album = (string)o["album"]["name"] ?? (string)o["album"]["title"] ?? "";
                    albMid = (string)o["album"]["mid"] ?? "";
                }
                else if (o["albummid"] != null)
                {
                    albMid = (string)o["albummid"] ?? "";
                    s.album = (string)o["albumname"] ?? "";
                }
            }
            catch { }
            if (!string.IsNullOrEmpty(albMid))
                s.picUrl = "https://y.gtimg.cn/music/photo_new/T002R300x300M000" + albMid + ".jpg";

            JArray singers = o["singer"] as JArray;
            if (singers != null)
            {
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < singers.Count; i++)
                {
                    string sn = singers[i] == null ? "" : ((string)singers[i]["name"] ?? (string)singers[i]["title"] ?? "");
                    if (string.IsNullOrEmpty(sn)) continue;
                    if (sb.Length > 0) sb.Append('/');
                    sb.Append(sn);
                }
                s.artist = sb.ToString();
            }
            return s;
        }

        // ================= QQ 音乐业务接口 =================
        private IEnumerator QqSearch(string kw, int limit, Action<List<Song>, string> done)
        {
            JObject param = new JObject();
            param["num_per_page"] = limit;
            param["page_num"] = 1;
            param["query"] = kw;
            param["search_type"] = 0;

            JObject req1 = new JObject();
            req1["method"] = "DoSearchForQQMusicDesktop";
            req1["module"] = "music.search.SearchCgiService";
            req1["param"] = param;

            JObject body = new JObject();
            body["req_1"] = req1;

            JObject res = null; string err = null;
            yield return QqPostMusicu(body, delegate (JObject j, string e) { res = j; err = e; });
            if (err != null || res == null) { done(null, err ?? "搜索失败"); yield break; }

            List<Song> list = new List<Song>();
            try
            {
                JArray arr = res["req_1"]["data"]["body"]["song"]["list"] as JArray;
                if (arr != null)
                {
                    for (int i = 0; i < arr.Count; i++)
                    {
                        Song s = QqSongFromJson(arr[i] as JObject);
                        if (s != null) list.Add(s);
                    }
                }
            }
            catch (Exception e) { done(null, "QQ搜索解析失败：" + e.Message); yield break; }
            done(list, null);
        }

        private IEnumerator QqSongUrl(Song s, Action<string, string> done)
        {
            if (s == null || string.IsNullOrEmpty(s.mid)) { done(null, "缺少歌曲 mid"); yield break; }

            JObject param = new JObject();
            param["guid"] = "1234567890";
            param["songmid"] = new JArray(s.mid);
            param["songtype"] = new JArray(0);
            param["uin"] = QqUin;
            param["loginflag"] = 1;
            param["platform"] = "20";

            JObject req0 = new JObject();
            req0["module"] = "vkey.GetVkeyServer";
            req0["method"] = "CgiGetVkey";
            req0["param"] = param;

            JObject body = new JObject();
            body["req_0"] = req0;

            JObject res = null; string err = null;
            yield return QqPostMusicu(body, delegate (JObject j, string e) { res = j; err = e; });
            if (err != null || res == null) { done(null, err ?? "取地址失败"); yield break; }

            string url = null;
            try
            {
                JToken data = res["req_0"]["data"];
                JArray info = data["midurlinfo"] as JArray;
                string purl = (info != null && info.Count > 0 && info[0] != null) ? (string)info[0]["purl"] : "";
                if (!string.IsNullOrEmpty(purl))
                {
                    string sip = "https://ws.stream.qqmusic.qq.com/";
                    JArray sips = data["sip"] as JArray;
                    if (sips != null && sips.Count > 0 && !string.IsNullOrEmpty((string)sips[0]))
                        sip = (string)sips[0];
                    if (sip.StartsWith("http://")) sip = "https://" + sip.Substring(7);
                    url = sip + purl;
                }
            }
            catch { }
            done(url, null);
        }

        private IEnumerator QqLyric(Song s, Action<string, string> done)
        {
            if (s == null || string.IsNullOrEmpty(s.mid)) { done(null, null); yield break; }
            string u = "https://c.y.qq.com/lyric/fcgi-bin/fcg_query_lyric_new.fcg?songmid="
                + Uri.EscapeDataString(s.mid) + "&format=json&nobase64=1";
            JObject res = null; string err = null;
            yield return QqGetJson(u, delegate (JObject j, string e) { res = j; err = e; });
            if (err != null || res == null) { done(null, err); yield break; }
            string ly = res["lyric"] == null ? null : (string)res["lyric"];
            if (!string.IsNullOrEmpty(ly))
                ly = ly.Replace("&apos;", "'").Replace("&quot;", "\"").Replace("&amp;", "&").Replace("&#58;", ":").Replace("&#10;", "\n");
            done(ly, null);
        }

        private IEnumerator QqMyPlaylists(Action<List<Playlist>, string> done)
        {
            if (!QqLogged || string.IsNullOrEmpty(qqLogin.uin)) { done(null, "还没登录 QQ 音乐"); yield break; }
            string u = "https://c.y.qq.com/rsc/fcgi-bin/fcg_get_profile_homepage.fcg?format=json&cid=205360838&userid="
                + Uri.EscapeDataString(qqLogin.uin) + "&reqfrom=1";
            JObject res = null; string err = null;
            yield return QqGetJson(u, delegate (JObject j, string e) { res = j; err = e; });
            if (err != null || res == null) { done(null, err ?? "读取 QQ 歌单失败"); yield break; }

            List<Playlist> list = new List<Playlist>();
            try
            {
                JToken data = res["data"];
                if (data != null)
                {
                    if (data["creator"] != null && data["creator"]["nick"] != null && string.IsNullOrEmpty(qqLogin.nick))
                        qqLogin.nick = (string)data["creator"]["nick"];

                    JArray mymusic = data["mymusic"] as JArray;
                    if (mymusic != null && mymusic.Count > 0)
                    {
                        JObject fav = mymusic[0] as JObject;
                        if (fav != null && fav["id"] != null && (long)fav["id"] > 0)
                        {
                            Playlist pl = new Playlist();
                            pl.id = (long)fav["id"];
                            pl.name = (string)fav["title"] ?? "我喜欢的音乐";
                            pl.picUrl = (string)fav["picurl"] ?? "";
                            pl.count = fav["num0"] == null ? 0 : (int)fav["num0"];
                            list.Add(pl);
                        }
                    }

                    JArray mydiss = (data["mydiss"] == null) ? null : (data["mydiss"]["list"] as JArray);
                    if (mydiss != null)
                    {
                        for (int i = 0; i < mydiss.Count; i++)
                        {
                            JObject o = mydiss[i] as JObject;
                            if (o == null || o["dissid"] == null) continue;
                            long did = 0;
                            long.TryParse(o["dissid"].ToString(), out did);
                            if (did <= 0) continue;
                            Playlist pl = new Playlist();
                            pl.id = did;
                            pl.name = (string)o["title"] ?? "QQ 歌单";
                            pl.picUrl = (string)o["picurl"] ?? "";
                            string sub = (string)o["subtitle"] ?? "";
                            Match mc = Regex.Match(sub, @"(\d+)");
                            pl.count = mc.Success ? int.Parse(mc.Groups[1].Value) : 0;
                            list.Add(pl);
                        }
                    }
                }
            }
            catch (Exception e) { done(null, "解析 QQ 歌单失败：" + e.Message); yield break; }
            done(list, null);
        }

        private IEnumerator QqPlaylistSongs(long pid, Action<List<Song>, string> done)
        {
            string u = "https://c.y.qq.com/qzone/fcg-bin/fcg_ucc_getcdinfo_byids_cp.fcg?type=1&json=1&utf8=1&onlysong=0&disstid="
                + pid + "&format=json";
            JObject res = null; string err = null;
            yield return QqGetJson(u, delegate (JObject j, string e) { res = j; err = e; });
            if (err != null || res == null) { done(null, err ?? "歌单读取失败"); yield break; }

            List<Song> list = new List<Song>();
            try
            {
                JArray cds = res["cdlist"] as JArray;
                JArray songs = (cds != null && cds.Count > 0 && cds[0] != null) ? (cds[0]["songlist"] as JArray) : null;
                if (songs != null)
                {
                    for (int i = 0; i < songs.Count; i++)
                    {
                        Song s = QqSongFromJson(songs[i] as JObject);
                        if (s != null) list.Add(s);
                    }
                }
            }
            catch (Exception e) { done(null, "解析失败：" + e.Message); yield break; }
            done(list, null);
        }

        private IEnumerator QqHotSongs(Action<List<Song>, string> done)
        {
            JObject param = new JObject();
            param["topId"] = 26;
            param["offset"] = 0;
            param["num"] = 30;
            param["period"] = "";

            JObject req1 = new JObject();
            req1["module"] = "musicToplist.ToplistInfoServer";
            req1["method"] = "GetDetail";
            req1["param"] = param;

            JObject body = new JObject();
            body["req_1"] = req1;

            JObject res = null; string err = null;
            yield return QqPostMusicu(body, delegate (JObject j, string e) { res = j; err = e; });
            if (err != null || res == null) { done(null, err ?? "热歌榜加载失败"); yield break; }

            List<Song> list = new List<Song>();
            try
            {
                JArray arr = res["req_1"]["data"]["songInfoList"] as JArray;
                if (arr != null)
                {
                    for (int i = 0; i < arr.Count; i++)
                    {
                        Song s = QqSongFromJson(arr[i] as JObject);
                        if (s != null) list.Add(s);
                    }
                }
            }
            catch { }
            done(list, null);
        }

        private IEnumerator QqRecommendPlaylists(int limit, Action<List<Playlist>, string> done)
        {
            JObject param = new JObject();
            param["cmd"] = 0;
            param["page"] = 0;
            param["size"] = limit;

            JObject req1 = new JObject();
            req1["module"] = "playlist.HotRecommendServer";
            req1["method"] = "get_new_hot_recommend";
            req1["param"] = param;

            JObject body = new JObject();
            body["req_1"] = req1;

            JObject res = null; string err = null;
            yield return QqPostMusicu(body, delegate (JObject j, string e) { res = j; err = e; });
            if (err != null || res == null) { done(null, err ?? "推荐歌单加载失败"); yield break; }

            List<Playlist> list = new List<Playlist>();
            try
            {
                JArray arr = res["req_1"]["data"]["v_hot"] as JArray;
                if (arr != null)
                {
                    for (int i = 0; i < arr.Count; i++)
                    {
                        JObject o = arr[i] as JObject;
                        if (o == null || o["content_id"] == null) continue;
                        long cid = 0;
                        long.TryParse(o["content_id"].ToString(), out cid);
                        if (cid <= 0) continue;
                        Playlist pl = new Playlist();
                        pl.id = cid;
                        pl.name = (string)o["title"] ?? "推荐歌单";
                        pl.picUrl = (string)o["cover"] ?? "";
                        pl.count = 0;
                        list.Add(pl);
                    }
                }
            }
            catch { }
            done(list, null);
        }

        // ================= QQ 音乐登录浮窗（一键粘贴 Cookie / 输入 QQ 号） =================
        private void DrawQqLoginSheet(float px, float top, float pw, float bottom)
        {
            if (!qqLoginOpen) return;
            float sh = 248f;
            float sy = top + (bottom - top - sh) * 0.45f;
            Rect box = new Rect(px, sy, pw, sh);
            ApFill(new Rect(box.x - 1f, box.y - 1f, box.width + 2f, box.height + 2f), 17f, WxLine);
            ApFill(box, 16f, darkMode ? new Color(0.15f, 0.16f, 0.19f, 1f) : Color.white);

            GUI.Label(new Rect(box.x + 16f, box.y + 12f, box.width - 56f, 22f),
                "登录 QQ 音乐", St(15, NsInk(), TextAnchor.MiddleLeft, true));
            Rect clR = new Rect(box.xMax - 34f, box.y + 10f, 24f, 24f);
            IcDraw(new Rect(clR.x + 5f, clR.y + 5f, 14f, 14f), "x", NsSub());
            if (GUI.Button(clR, GUIContent.none, GUIStyle.none)) { qqLoginOpen = false; qqLoginMsg = ""; return; }

            GUI.Label(new Rect(box.x + 16f, box.y + 38f, box.width - 32f, 34f),
                "浏览器打开 y.qq.com 登录后，复制 Cookie（含 uin 与 qm_keyst）点下方粘贴即可；只填 QQ 号也可同步公开歌单。",
                St(10, NsSub(), TextAnchor.UpperLeft, false));

            // Cookie 输入框 + 粘贴按钮
            Rect ckR = new Rect(box.x + 16f, box.y + 78f, box.width - 96f, 34f);
            ApField(ckR, 10f, false);
            qqInputCookie = GUI.TextField(new Rect(ckR.x + 10f, ckR.y + 6f, ckR.width - 20f, 22f),
                qqInputCookie ?? "", 2000, St(11, NsInk(), TextAnchor.MiddleLeft, false));
            if (string.IsNullOrEmpty(qqInputCookie))
                GUI.Label(new Rect(ckR.x + 10f, ckR.y + 6f, ckR.width - 20f, 22f),
                    "粘贴 Cookie 或输入 QQ 号", St(11, NsSub(), TextAnchor.MiddleLeft, false));

            Rect pasteR = new Rect(ckR.xMax + 8f, ckR.y, 56f, 34f);
            ApFill(pasteR, 10f, new Color(NsRed.r, NsRed.g, NsRed.b, 0.14f));
            GUI.Label(pasteR, "粘贴", St(12, NsRed, TextAnchor.MiddleCenter, true));
            if (GUI.Button(pasteR, GUIContent.none, GUIStyle.none))
            {
                try { qqInputCookie = GUIUtility.systemCopyBuffer ?? ""; qqLoginMsg = ""; } catch { }
            }

            // 昵称（可选）
            Rect nkR = new Rect(box.x + 16f, box.y + 120f, box.width - 32f, 32f);
            ApField(nkR, 10f, false);
            qqInputNick = GUI.TextField(new Rect(nkR.x + 10f, nkR.y + 5f, nkR.width - 20f, 22f),
                qqInputNick ?? "", 24, St(11, NsInk(), TextAnchor.MiddleLeft, false));
            if (string.IsNullOrEmpty(qqInputNick))
                GUI.Label(new Rect(nkR.x + 10f, nkR.y + 5f, nkR.width - 20f, 22f),
                    "显示昵称（可选）", St(11, NsSub(), TextAnchor.MiddleLeft, false));

            if (!string.IsNullOrEmpty(qqLoginMsg))
                GUI.Label(new Rect(box.x + 16f, box.y + 158f, box.width - 32f, 18f),
                    qqLoginMsg, St(10, NsRed, TextAnchor.MiddleLeft, false));

            // 底部按钮：保存登录 / 退出登录
            float by = box.yMax - 48f;
            if (QqLogged)
            {
                Rect outR = new Rect(box.x + 16f, by, 86f, 36f);
                ApFill(outR, 18f, darkMode ? new Color(1f, 1f, 1f, 0.10f) : new Color(0f, 0f, 0f, 0.06f));
                GUI.Label(outR, "退出登录", St(12, NsSub(), TextAnchor.MiddleCenter, true));
                if (GUI.Button(outR, GUIContent.none, GUIStyle.none)) QqLogout();

                Rect okR = new Rect(outR.xMax + 10f, by, box.width - 128f, 36f);
                ApFill(okR, 18f, NsRed);
                GUI.Label(okR, "更新登录", St(13, Color.white, TextAnchor.MiddleCenter, true));
                if (GUI.Button(okR, GUIContent.none, GUIStyle.none)) QqSaveCookieLogin(qqInputCookie, qqInputNick);
            }
            else
            {
                Rect okR = new Rect(box.x + 16f, by, box.width - 32f, 36f);
                ApFill(okR, 18f, NsRed);
                GUI.Label(okR, "保存并登录 QQ 音乐", St(13, Color.white, TextAnchor.MiddleCenter, true));
                if (GUI.Button(okR, GUIContent.none, GUIStyle.none)) QqSaveCookieLogin(qqInputCookie, qqInputNick);
            }
        }
    }
}
