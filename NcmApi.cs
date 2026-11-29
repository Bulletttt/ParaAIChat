// NcmApi.cs —— 网易云接口层：weapi 加密、登录态、搜索/直链/歌词/歌单
// 加密协议参考社区公开实现（NeteaseCloudMusicApi）：AES-128-CBC 双层 + RSA 无填充

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        // ================= 登录态 =================
        private class NcmLogin
        {
            public string cookie = "";
            public long uid = 0;
            public string nick = "";
            public int vip = 0;
            public string avatarUrl = "";
        }
        private NcmLogin ncm = null;
        private static bool ncmTried = false;

        private string NcmLoginPath() { return Path.Combine(DataRoot, "ncm_login.json"); }

        private void NcmLoadLogin()
        {
            ncmTried = true;
            ncm = null;
            try
            {
                if (!File.Exists(NcmLoginPath())) return;
                JObject j = JObject.Parse(File.ReadAllText(NcmLoginPath(), Encoding.UTF8));
                NcmLogin l = new NcmLogin();
                l.cookie = (string)j["cookie"];
                l.uid = j["uid"] == null ? 0 : (long)j["uid"];
                l.nick = (string)j["nick"];
                l.vip = j["vip"] == null ? 0 : (int)j["vip"];
                l.avatarUrl = j["avatarUrl"] == null ? "" : (string)j["avatarUrl"];
                if (!string.IsNullOrEmpty(l.cookie)) ncm = l;
            }
            catch { ncm = null; }
        }

        private bool NcmLogged { get { if (!ncmTried) NcmLoadLogin(); return ncm != null; } }

        private string NcmCookie
        {
            get
            {
                if (!NcmLogged) return "os=pc; appver=2.10.11";
                string c = ncm.cookie;
                if (c.IndexOf("os=pc") < 0) c += "; os=pc";
                return c;
            }
        }

        // ================= 加密 =================
        private static readonly byte[] WNonce = Encoding.ASCII.GetBytes("0102030405060708");
        private static readonly byte[] WPreset = Encoding.ASCII.GetBytes("0CoJUm6Qyw8W8jud");
        private const string WModHex =
            "00e0b509f6259df8642dbc35662901477df22677ec152b5ff68ace615bb7b725152b3ab17a876aea8a5aa76d2e4176" +
            "29ec4ee341f56135fccf695280104e0312ecbda92557c93870114af6c9d05c4f7f0c3685b7a46bee255932575cce1" +
            "0b424d813cfe4875d3e82047b97ddef52741d546b8e289dc6935b3ece0462db0a22b8e7";
        private static BigInteger wMod = BigInteger.Zero;

        private static string RandAlnum(int n)
        {
            const string cs = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
            System.Random r = new System.Random(Environment.TickCount + n);
            StringBuilder sb = new StringBuilder(n);
            for (int i = 0; i < n; i++) sb.Append(cs[r.Next(cs.Length)]);
            return sb.ToString();
        }

        private static string AesCbcB64(byte[] data, byte[] key)
        {
            using (RijndaelManaged aes = new RijndaelManaged())
            {
                aes.Key = key;
                aes.IV = WNonce;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                using (ICryptoTransform enc = aes.CreateEncryptor())
                    return Convert.ToBase64String(enc.TransformFinalBlock(data, 0, data.Length));
            }
        }

        private static byte[] HexToBytes(string hex)
        {
            if (hex.Length % 2 == 1) hex = "0" + hex;
            byte[] b = new byte[hex.Length / 2];
            for (int i = 0; i < b.Length; i++)
                b[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return b;
        }

        private static byte[] ReverseBytes(byte[] src)
        {
            byte[] d = new byte[src.Length];
            for (int i = 0; i < src.Length; i++) d[i] = src[src.Length - 1 - i];
            return d;
        }

        // RSA 无填充：把 16 字节随机串当大数做模幂
        private static string RsaEncHex(string key16)
        {
            if (wMod.IsZero)
            {
                byte[] mb = HexToBytes(WModHex);   // 大端字节序
                Array.Reverse(mb);                 // BigInteger 要小端
                wMod = new BigInteger(mb);
            }
            byte[] kb = Encoding.ASCII.GetBytes(key16);
            // BigInteger 按小端读入 = 等价于 JS 里 reverse(key) 再取大数
            BigInteger m = new BigInteger(kb);
            BigInteger c = BigInteger.ModPow(m, new BigInteger(65537), wMod);
            byte[] cb = c.ToByteArray();                 // little-endian
            int len = cb.Length;
            while (len > 1 && cb[len - 1] == 0) len--;
            StringBuilder sb = new StringBuilder(256);
            for (int i = 0; i < 128; i++)
            {
                byte v = (i < len) ? cb[len - 1 - i] : (byte)0;
                sb.Append(v.ToString("x2"));
            }
            return sb.ToString();
        }

        private static string WeapiBody(JObject data)
        {
            string json = data.ToString(Newtonsoft.Json.Formatting.None);
            byte[] raw = Encoding.UTF8.GetBytes(json);

            string k1 = AesCbcB64(raw, WPreset);                       // 第一层
            string key2 = RandAlnum(16);
            string paramsB64 = AesCbcB64(Encoding.UTF8.GetBytes(k1), Encoding.UTF8.GetBytes(key2));
            string sec = RsaEncHex(key2);
            return "params=" + Uri.EscapeDataString(paramsB64) + "&encSecKey=" + sec;
        }

        // 启动时自检，和 Python 参考实现比对（排查加密问题用）
        private void NcmSelfTest()
        {
            try
            {
                string k = "abcdefghij012345";
                Logger.LogInfo("[NCM] rsa(" + k + ") = " + RsaEncHex(k));
                JObject t = new JObject();
                t["s"] = "a";
                Logger.LogInfo("[NCM] aes = " + AesCbcB64(Encoding.UTF8.GetBytes("{\"s\":\"a\"}"), WPreset));
            }
            catch (Exception e) { Logger.LogWarning("[NCM] selftest " + e.Message); }
        }

        private string NcmCsrfToken()
        {
            string c = NcmCookie;
            if (string.IsNullOrEmpty(c)) return "";
            int idx = c.IndexOf("__csrf=");
            if (idx < 0) return "";
            idx += 7;
            int end = c.IndexOf(';', idx);
            return (end < 0 ? c.Substring(idx) : c.Substring(idx, end - idx)).Trim();
        }

        // ================= 请求 =================
        private IEnumerator NcmPost(string path, JObject data, bool weapi, Action<JObject, string> done)
        {
            string csrf = weapi ? NcmCsrfToken() : "";
            if (weapi && data != null && !string.IsNullOrEmpty(csrf) && data["csrf_token"] == null)
                data["csrf_token"] = csrf;
            string url = weapi
                ? ("https://music.163.com/weapi" + path + (string.IsNullOrEmpty(csrf) ? "" : ("?csrf_token=" + Uri.EscapeDataString(csrf))))
                : ("https://music.163.com/api" + path);
            string body = weapi ? WeapiBody(data) : BuildForm(data);

            char[] cs = body.ToCharArray();
            byte[] bytes = Encoding.UTF8.GetBytes(cs, 0, cs.Length);

            UnityWebRequest req = new UnityWebRequest(url, "POST");
            req.uploadHandler = new UploadHandlerRaw(bytes);
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("Content-Type", "application/x-www-form-urlencoded");
            req.SetRequestHeader("Referer", "https://music.163.com/");
            req.SetRequestHeader("Origin", "https://music.163.com");
            req.SetRequestHeader("User-Agent", MuUa);
            req.SetRequestHeader("Cookie", NcmCookie);
            req.timeout = 20;

            yield return req.SendWebRequest();

            string err = null;
            JObject j = null;
            if (req.isNetworkError || req.isHttpError)
                err = "网络错误 " + req.responseCode;
            else
            {
                string text = (req.downloadHandler == null) ? "" : req.downloadHandler.text;
                try { j = JObject.Parse(text); }
                catch
                {
                    string cut = (text == null) ? "" : text.Replace("\n", " ");
                    if (cut.Length > 70) cut = cut.Substring(0, 70);
                    err = "返回非 JSON(" + req.responseCode + ")：" + cut;
                }
            }
            try { req.Dispose(); } catch { }
            if (err != null) { try { Logger.LogWarning("[NCM] " + path + " -> " + err); } catch { } }
            if (done != null) done(j, err);
        }

        private static string BuildForm(JObject o)
        {
            StringBuilder sb = new StringBuilder();
            foreach (KeyValuePair<string, JToken> kv in o)
            {
                if (sb.Length > 0) sb.Append('&');
                sb.Append(Uri.EscapeDataString(kv.Key)).Append('=')
                  .Append(Uri.EscapeDataString(kv.Value == null ? "" : kv.Value.ToString()));
            }
            return sb.ToString();
        }

        // ================= 业务接口 =================
        // 搜歌（明文接口）+ 再补一次封面
        private IEnumerator NcmSearch(string kw, int limit, Action<List<Song>, string> done)
        {
            JObject p = new JObject();
            p["s"] = kw;
            p["type"] = 1;
            p["offset"] = 0;
            p["limit"] = limit;

            JObject res = null; string err = null;
            yield return NcmPost("/search/get", p, false, delegate (JObject j, string e) { res = j; err = e; });

            if (err != null) { done(null, err); yield break; }
            List<Song> list = new List<Song>();
            try
            {
                JArray songs = res["result"]["songs"] as JArray;
                if (songs != null)
                {
                    for (int i = 0; i < songs.Count; i++)
                    {
                        Song s = SongFromJson(songs[i] as JObject);
                        if (s != null) list.Add(s);
                    }
                }
            }
            catch (Exception e) { done(null, "解析失败：" + e.Message); yield break; }

            // 补封面
            if (list.Count > 0) yield return NcmFillCovers(list);
            done(list, null);
        }

        // 用 song/detail 批量补封面（未加密接口）
        private IEnumerator NcmFillCovers(List<Song> list)
        {
            StringBuilder ids = new StringBuilder("[");
            int n = Mathf.Min(list.Count, 40);
            for (int i = 0; i < n; i++)
            {
                if (i > 0) ids.Append(',');
                ids.Append(list[i].id);
            }
            ids.Append(']');

            JObject p = new JObject();
            p["ids"] = ids.ToString();

            JObject res = null; string err = null;
            yield return NcmPost("/song/detail", p, false, delegate (JObject j, string e) { res = j; err = e; });
            if (err != null || res == null) yield break;

            try
            {
                JArray songs = res["songs"] as JArray;
                if (songs == null) yield break;
                for (int i = 0; i < songs.Count; i++)
                {
                    JObject o = songs[i] as JObject;
                    if (o == null) continue;
                    long id = (long)o["id"];
                    JToken al = o["album"] != null ? o["album"] : o["al"];
                    string pic = al == null ? null : (string)al["picUrl"];
                    if (string.IsNullOrEmpty(pic)) continue;
                    for (int k = 0; k < list.Count; k++)
                        if (list[k].id == id) { list[k].picUrl = pic; break; }
                }
            }
            catch { }
        }

        private static Song SongFromJson(JObject o)
        {
            if (o == null) return null;
            Song s = new Song();
            s.id = (long)o["id"];
            s.name = (string)o["name"];
            if (string.IsNullOrEmpty(s.name)) return null;
            s.durMs = o["duration"] == null ? (o["dt"] == null ? 0 : (int)o["dt"]) : (int)o["duration"];
            s.fee = o["fee"] == null ? 0 : (int)o["fee"];
            JToken al = o["album"] != null ? o["album"] : o["al"];
            if (al != null)
            {
                s.album = (string)al["name"];
                s.picUrl = (string)al["picUrl"];
            }
            JArray ar = o["artists"] as JArray;
            if (ar == null) ar = o["ar"] as JArray;
            if (ar != null)
            {
                StringBuilder sb = new StringBuilder();
                for (int k = 0; k < ar.Count; k++)
                {
                    if (k > 0) sb.Append('/');
                    sb.Append((string)ar[k]["name"]);
                }
                s.artist = sb.ToString();
            }
            return s;
        }

        // 取播放地址（weapi，登录后能拿 320k / VIP）
        private IEnumerator NcmSongUrl(long id, Action<string, string> done)
        {
            // 实测（裘德《老古董》）：exhigh / higher 都给 FLAC 原始文件（27MB，Unity 解不了），
            // 只有 standard 的 encodeType=mp3 才是真 mp3（ID3 头，5~9MB，能播）。
            // 所以主请求直接走标准档，别先下一个 27MB 的 FLAC 再失败重来。
            string level = "standard";
            JObject p = new JObject();
            p["ids"] = "[" + id + "]";
            p["level"] = level;
            // 这两个是必填项：删掉接口就回 400「参数错误」，连 url 都拿不到。
            // encodeType 明确要 mp3；br 按 VIP 给 320k（mp3 的最高档）。
            p["encodeType"] = "mp3";
            p["br"] = 128000;

            JObject res = null; string err = null;
            yield return NcmPost("/song/enhance/player/url/v1", p, true, delegate (JObject j, string e) { res = j; err = e; });

            if (err != null) { done(null, err); yield break; }
            string url = null;
            try
            {
                JArray d = res["data"] as JArray;
                if (d != null && d.Count > 0 && d[0] != null) url = (string)d[0]["url"];
            }
            catch { }
            done(url, null);
        }

        // 解码失败时的兜底：退回标准音质 128k mp3。
        // encodeType / br 是必填，缺了接口直接 400「参数错误」。
        private IEnumerator NcmSongUrlStandard(long id, Action<string, string> done)
        {
            JObject p = new JObject();
            p["ids"] = "[" + id + "]";
            p["level"] = "standard";
            p["encodeType"] = "mp3";
            p["br"] = 128000;

            JObject res = null; string err = null;
            yield return NcmPost("/song/enhance/player/url/v1", p, true, delegate (JObject j, string e) { res = j; err = e; });
            if (err != null) { done(null, err); yield break; }
            string url = null;
            try
            {
                JArray d = res["data"] as JArray;
                if (d != null && d.Count > 0 && d[0] != null) url = (string)d[0]["url"];
            }
            catch { }
            done(url, null);
        }

        // 歌词
        private IEnumerator NcmLyric(long id, Action<string, string> done)
        {
            JObject p = new JObject();
            p["id"] = id;
            p["lv"] = -1;
            p["kv"] = -1;
            p["tv"] = -1;

            JObject res = null; string err = null;
            yield return NcmPost("/song/lyric", p, true, delegate (JObject j, string e) { res = j; err = e; });
            if (err != null) { done(null, err); yield break; }
            string ly = null;
            try
            {
                if (res["lrc"] != null) ly = (string)res["lrc"]["lyric"];
                if (string.IsNullOrEmpty(ly) && res["klyric"] != null) ly = (string)res["klyric"]["lyric"];
            }
            catch { }
            done(ly, null);
        }

        // 我的歌单
        private IEnumerator NcmMyPlaylists(Action<List<Playlist>, string> done)
        {
            if (!NcmLogged) { done(null, "还没登录"); yield break; }
            JObject p = new JObject();
            p["offset"] = 0;
            p["limit"] = 100;
            p["uid"] = ncm.uid;

            JObject res = null; string err = null;
            yield return NcmPost("/user/playlist", p, false, delegate (JObject j, string e) { res = j; err = e; });
            if (err != null) { done(null, err); yield break; }

            List<Playlist> list = new List<Playlist>();
            try
            {
                JArray pl = res["playlist"] as JArray;
                if (pl != null)
                {
                    for (int i = 0; i < pl.Count; i++)
                    {
                        JObject o = pl[i] as JObject;
                        if (o == null) continue;
                        Playlist p2 = new Playlist();
                        p2.id = (long)o["id"];
                        p2.name = (string)o["name"];
                        p2.count = o["trackCount"] == null ? 0 : (int)o["trackCount"];
                        p2.picUrl = (string)o["coverImgUrl"];
                        try
                        {
                            long cid = (o["creator"] != null && o["creator"]["userId"] != null) ? (long)o["creator"]["userId"] : 0;
                            p2.mine = (cid == ncm.uid);
                        }
                        catch { p2.mine = false; }
                        list.Add(p2);
                    }
                }
            }
            catch (Exception e) { done(null, "解析失败：" + e.Message); yield break; }
            done(list, null);
        }

        // 歌单里的歌（优先走 weapi v6/playlist/detail，完整支持「私人雷达」等官方动态歌单；失败再回退旧版）
        private IEnumerator NcmPlaylistSongs(long pid, Action<List<Song>, string> done)
        {
            JObject p = new JObject();
            p["id"] = pid;
            p["n"] = 1000;
            p["s"] = 8;

            JObject res = null; string err = null;
            yield return NcmPost("/v6/playlist/detail", p, true, delegate (JObject j, string e) { res = j; err = e; });

            List<Song> list = new List<Song>();
            List<long> fallbackIds = new List<long>();
            if (err == null && res != null)
            {
                try
                {
                    JToken root = res["playlist"] != null ? res["playlist"] : res["result"];
                    JArray tracks = root == null ? null : root["tracks"] as JArray;
                    if (tracks != null)
                        for (int i = 0; i < tracks.Count; i++)
                        {
                            Song s = SongFromJson(tracks[i] as JObject);
                            if (s != null) list.Add(s);
                        }
                    if (list.Count == 0 && root != null && root["trackIds"] is JArray)
                    {
                        JArray tids = (JArray)root["trackIds"];
                        for (int i = 0; i < tids.Count && fallbackIds.Count < 40; i++)
                        {
                            if (tids[i] != null && tids[i]["id"] != null)
                                fallbackIds.Add((long)tids[i]["id"]);
                        }
                    }
                }
                catch { }
            }

            // 私人雷达等动态歌单可能只在 trackIds 里给 ID，批量走 /song/detail 补全歌曲信息
            if (list.Count == 0 && fallbackIds.Count > 0)
            {
                StringBuilder ids = new StringBuilder("[");
                for (int i = 0; i < fallbackIds.Count; i++)
                {
                    if (i > 0) ids.Append(',');
                    ids.Append(fallbackIds[i]);
                }
                ids.Append(']');
                JObject pd = new JObject();
                pd["ids"] = ids.ToString();
                JObject rd = null; string ed = null;
                yield return NcmPost("/song/detail", pd, false, delegate (JObject j, string e) { rd = j; ed = e; });
                if (ed == null && rd != null && rd["songs"] is JArray)
                {
                    JArray sa = (JArray)rd["songs"];
                    for (int i = 0; i < sa.Count; i++)
                    {
                        Song s = SongFromJson(sa[i] as JObject);
                        if (s != null) list.Add(s);
                    }
                }
            }

            // 兜底：若 v6 没拿到，再尝试旧明文接口
            if (list.Count == 0)
            {
                JObject p2 = new JObject();
                p2["id"] = pid;
                JObject res2 = null; string err2 = null;
                yield return NcmPost("/playlist/detail", p2, false, delegate (JObject j, string e) { res2 = j; err2 = e; });
                if (err2 != null && list.Count == 0) { done(null, err2); yield break; }
                try
                {
                    JToken root = res2 == null ? null : (res2["result"] != null ? res2["result"] : res2["playlist"]);
                    JArray tracks = root == null ? null : root["tracks"] as JArray;
                    if (tracks != null)
                        for (int i = 0; i < tracks.Count; i++)
                        {
                            Song s = SongFromJson(tracks[i] as JObject);
                            if (s != null) list.Add(s);
                        }
                }
                catch (Exception e) { done(null, "解析失败：" + e.Message); yield break; }
            }

            if (list.Count > 0) yield return NcmFillCovers(list);
            done(list, null);
        }

        // 每日推荐歌曲（已登录走官方日推，未登录或无数据时回退拉取官方热歌榜 3778678）
        private IEnumerator NcmDailyRecommendSongs(Action<List<Song>, string> done)
        {
            if (NcmLogged)
            {
                JObject p = new JObject();
                JObject res = null; string err = null;
                yield return NcmPost("/v3/discovery/recommend/songs", p, true, delegate (JObject j, string e) { res = j; err = e; });
                if (err == null && res != null)
                {
                    List<Song> list = new List<Song>();
                    try
                    {
                        JArray arr = null;
                        if (res["data"] != null) arr = res["data"]["dailySongs"] as JArray;
                        if (arr == null) arr = res["recommend"] as JArray;
                        if (arr != null)
                        {
                            for (int i = 0; i < arr.Count; i++)
                            {
                                Song s = SongFromJson(arr[i] as JObject);
                                if (s != null) list.Add(s);
                            }
                        }
                    }
                    catch { }
                    if (list.Count > 0)
                    {
                        done(list, null);
                        yield break;
                    }
                }
            }
            // 未登录或日推为空：回退拉取网易云热歌榜
            yield return NcmPlaylistSongs(3778678L, done);
        }

        // 动态推荐歌单（真封面、真歌单，登录与未登录均可拉取）
        private IEnumerator NcmPersonalizedPlaylists(int limit, Action<List<Playlist>, string> done)
        {
            JObject p = new JObject();
            p["limit"] = limit;
            p["total"] = true;
            p["n"] = 1000;

            JObject res = null; string err = null;
            yield return NcmPost("/personalized/playlist", p, true, delegate (JObject j, string e) { res = j; err = e; });
            if (err != null || res == null) { done(null, err ?? "加载失败"); yield break; }

            List<Playlist> list = new List<Playlist>();
            try
            {
                JArray arr = res["result"] as JArray;
                if (arr != null)
                {
                    for (int i = 0; i < arr.Count; i++)
                    {
                        JObject o = arr[i] as JObject;
                        if (o == null) continue;
                        Playlist pl = new Playlist();
                        pl.id = (long)o["id"];
                        pl.name = (string)o["name"];
                        pl.picUrl = (string)o["picUrl"];
                        pl.count = o["trackCount"] == null ? 0 : (int)o["trackCount"];
                        if (pl.id > 0 && !string.IsNullOrEmpty(pl.name)) list.Add(pl);
                    }
                }
            }
            catch (Exception e) { done(null, "解析失败：" + e.Message); yield break; }
            done(list, null);
        }

        // ================= 网易云红心喜欢列表 & 点赞/取消点赞 =================
        private readonly HashSet<long> ncmLikedIds = new HashSet<long>();
        private bool ncmLikesLoaded = false;
        private bool ncmLikeBusy = false;

        private void NcmEnsureLikedLoaded()
        {
            if (ncmLikesLoaded || !NcmLogged || ncm == null || ncm.uid <= 0) return;
            ncmLikesLoaded = true;
            StartCoroutine(NcmLoadLikedIdsCo());
        }

        private IEnumerator NcmLoadLikedIdsCo()
        {
            JObject p = new JObject();
            p["uid"] = ncm.uid;
            JObject res = null; string err = null;
            yield return NcmPost("/song/like/get", p, true, delegate (JObject j, string e) { res = j; err = e; });
            if (err != null || res == null) yield break;
            try
            {
                JArray ids = res["ids"] as JArray;
                if (ids != null)
                {
                    ncmLikedIds.Clear();
                    for (int i = 0; i < ids.Count; i++) ncmLikedIds.Add((long)ids[i]);
                    Logger.LogInfo("[NCM] loaded liked ids: " + ncmLikedIds.Count);
                }
            }
            catch { }
        }

        private void NcmToggleLikeSong(Song s)
        {
            if (s == null || s.isQq || !NcmLogged || ncmLikeBusy) return;
            bool wantLike = !ncmLikedIds.Contains(s.id);
            StartCoroutine(NcmToggleLikeCo(s.id, wantLike));
        }

        private IEnumerator NcmToggleLikeCo(long songId, bool wantLike)
        {
            ncmLikeBusy = true;
            // 乐观更新 UI，手感即时
            if (wantLike) ncmLikedIds.Add(songId);
            else ncmLikedIds.Remove(songId);

            JObject p = new JObject();
            p["alg"] = "itembased";
            p["trackId"] = songId;
            p["like"] = wantLike;
            p["time"] = 3;

            JObject res = null; string err = null;
            yield return NcmPost("/radio/like", p, true, delegate (JObject j, string e) { res = j; err = e; });
            ncmLikeBusy = false;

            bool ok = (err == null && res != null && res["code"] != null && (int)res["code"] == 200);
            if (!ok)
            {
                // 失败则回滚状态
                if (wantLike) ncmLikedIds.Remove(songId);
                else ncmLikedIds.Add(songId);
                muStatus = "红心同步失败，请稍后重试";
            }
            else
            {
                muStatus = wantLike ? "已添加到「我喜欢的音乐」" : "已取消喜欢";
            }
        }

        // 将当前歌曲添加到指定网易云歌单（/weapi/playlist/manipulate/tracks）
        private void NcmAddToPlaylist(Playlist pl, Song s)
        {
            if (pl == null || s == null || s.isQq || !NcmLogged) return;
            StartCoroutine(NcmAddToPlaylistCo(pl, s));
        }

        private IEnumerator NcmAddToPlaylistCo(Playlist pl, Song s)
        {
            muStatus = "正在添加到「" + WxClip(pl.name, 10) + "」…";
            JObject p = new JObject();
            p["op"] = "add";
            p["pid"] = pl.id;
            p["trackIds"] = "[" + s.id + "]";
            p["imme"] = "true";

            JObject res = null; string err = null;
            yield return NcmPost("/playlist/manipulate/tracks", p, true, delegate (JObject j, string e) { res = j; err = e; });

            int code = 0;
            try
            {
                if (res != null && res["body"] != null && res["body"]["code"] != null) code = (int)res["body"]["code"];
                else if (res != null && res["code"] != null) code = (int)res["code"];
            }
            catch { }

            if (err == null && code == 200)
            {
                pl.count++;
                muStatus = "已收藏到「" + WxClip(pl.name, 10) + "」";
            }
            else if (code == 502)
            {
                muStatus = "歌曲已在「" + WxClip(pl.name, 10) + "」中";
            }
            else
            {
                Logger.LogWarning("[NCM] add to playlist fail code=" + code + " err=" + (err ?? "") + " res=" + (res == null ? "null" : res.ToString(Newtonsoft.Json.Formatting.None)));
                muStatus = "收藏失败(" + code + ")";
            }
        }
    }
}
