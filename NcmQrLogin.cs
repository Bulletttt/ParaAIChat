// NcmQrLogin.cs —— 在游戏里的手机上直接扫码登录网易云
//
// 直连官方 weapi（不经过任何第三方服务、不开浏览器、不用 Edge 调试桥）：
//   1) POST /weapi/login/qrcode/unikey            -> unikey
//   2) 本机生成二维码，内容是 https://music.163.com/login?codekey=<unikey>
//   3) 每 2 秒 POST /weapi/login/qrcode/client/login 轮询：801 待扫 / 802 待确认 / 803 成功 / 800 过期
//   4) 803 时从 Set-Cookie 里取登录态，写 ncm_login.json，重载头像 / 歌单
// 全程用 unscaled 时间，游戏暂停也继续走。旧登录文件只在成功后才覆盖，且先备份。

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        private const string QrLoginUrl = "https://music.163.com/login?codekey=";

        private bool qrOpen = false;
        private int qrGen = 0;                 // 取消令牌：+1 就让旧协程自己退出
        private int qrPhase = 0;               // 0 取码 / 1 待扫 / 2 待确认 / 3 成功 / 4 过期 / 5 出错
        private string qrState = "";
        private string qrNick = "";
        private Texture2D qrTex = null, qrCardTex = null;
        private float qrCardW = -1f, qrCardH = -1f, qrCardS = -1f;
        private GUIStyle qrBtnStyle = null, qrInkStyle = null, qrSubStyle = null, qrNoteStyle = null;

        // 小圆角矩形：NsPillTex 的圆角是「短边的一半」，用在近似正方形的卡片上会变成一个圆。
        private Texture2D QrCardTex(float w, float h)
        {
            float S = Mathf.Max(0.8f, sc);
            if (qrCardTex != null && Mathf.Abs(qrCardW - w) < 1f &&
                Mathf.Abs(qrCardH - h) < 1f && Mathf.Abs(qrCardS - S) < 0.01f) return qrCardTex;
            if (qrCardTex != null) Destroy(qrCardTex);
            qrCardTex = RoundTex((int)(w * S), (int)(h * S), (int)(16f * S), Color.white);
            qrCardW = w; qrCardH = h; qrCardS = S;
            return qrCardTex;
        }

        // ================= 对外动作 =================
        private void QrShow()
        {
            nsPlayer = false;
            nsQueueOpen = false;
            qrOpen = true;
            QrStartFlow();
        }

        private void QrClose()
        {
            qrGen++;                       // 让轮询协程停下
            qrOpen = false;
        }

        private void QrStartFlow()
        {
            qrGen++;
            int gen = qrGen;
            qrPhase = 0;
            qrState = "正在获取二维码…";
            qrNick = "";
            if (qrTex != null) { Destroy(qrTex); qrTex = null; }
            StartCoroutine(QrFlow(gen));
        }

        // ================= 主流程 =================
        private IEnumerator QrFlow(int gen)
        {
            for (int attempt = 0; attempt < 3 && gen == qrGen; attempt++)
            {
                if (!PanelOpen) { qrOpen = false; yield break; }

                // --- 1. 取 unikey ---
                JObject kj = null; string kerr = null;
                JObject kp = new JObject(); kp["type"] = 1;
                yield return NcmWeapi("/login/qrcode/unikey", kp,
                    delegate (JObject j, string e, Dictionary<string, string> h) { kj = j; kerr = e; });
                if (gen != qrGen || !PanelOpen) yield break;
                if (kerr != null || kj == null) { QrFail("取二维码失败：" + kerr); yield break; }

                string key = null;
                if (kj["unikey"] != null) key = (string)kj["unikey"];
                else if (kj["data"] != null && kj["data"]["unikey"] != null) key = (string)kj["data"]["unikey"];
                if (string.IsNullOrEmpty(key)) { QrFail("接口没返回二维码 key"); yield break; }

                // --- 2. 本机画二维码 ---
                bool[,] m = null;
                try { m = QrEncoder.Encode(QrLoginUrl + key); }
                catch (Exception ex) { QrFail("二维码生成失败：" + ex.Message); yield break; }
                try
                {
                    if (qrTex != null) Destroy(qrTex);
                    qrTex = QrMakeTexture(m, 8, 4);
                    File.WriteAllBytes(Path.Combine(DataRoot, "ncm_qr.png"), qrTex.EncodeToPNG());
                }
                catch (Exception ex) { Logger.LogWarning("[QR] png: " + ex.Message); }

                qrPhase = 1;
                qrState = "用网易云 App 扫一扫";
                Logger.LogInfo("[QR] qr ready keylen=" + key.Length + " modules=" + m.GetLength(0));

                // --- 3. 轮询 ---
                float deadline = Time.unscaledTime + 240f;
                bool expired = false;
                while (gen == qrGen && PanelOpen && Time.unscaledTime < deadline)
                {
                    JObject cj = null; string cerr = null;
                    Dictionary<string, string> chdr = null;
                    JObject cp = new JObject(); cp["key"] = key; cp["type"] = 1;
                    yield return NcmWeapi("/login/qrcode/client/login", cp,
                        delegate (JObject j, string e, Dictionary<string, string> h)
                        { cj = j; cerr = e; chdr = h; });
                    if (gen != qrGen || !PanelOpen) yield break;

                    if (cerr != null || cj == null)
                    {
                        qrState = "网络不稳，正在重试…";
                        yield return new WaitForSecondsRealtime(3f);
                        continue;
                    }
                    int code = -1;
                    try { if (cj["code"] != null) code = (int)cj["code"]; } catch { }

                    if (code == 803)
                    {
                        Logger.LogInfo("[QR] 803 授权成功");
                        yield return QrFinish(chdr, cj);
                        yield break;
                    }
                    if (code == 802)
                    {
                        if (qrPhase != 2) Logger.LogInfo("[QR] 802 已扫码，待确认");
                        qrPhase = 2; qrState = "已扫码，请在手机上点确认";
                    }
                    else if (code == 801)
                    {
                        qrPhase = 1; qrState = "用网易云 App 扫一扫";
                    }
                    else if (code == 800)
                    {
                        expired = true;
                        break;
                    }
                    yield return new WaitForSecondsRealtime(2f);
                }

                if (gen != qrGen || !PanelOpen) yield break;
                if (qrPhase == 3) yield break;
                if (!expired && Time.unscaledTime >= deadline) expired = true;
                qrPhase = 0;
                qrState = "二维码已过期，正在换一张…";
                Logger.LogInfo("[QR] expired, refresh attempt " + (attempt + 1));
            }
            if (gen == qrGen && qrPhase != 3)
            {
                qrPhase = 4;
                qrState = "二维码已失效，点「刷新二维码」再来一次";
            }
        }

        // ================= 成功之后 =================
        private IEnumerator QrFinish(Dictionary<string, string> hdr, JObject body)
        {
            string cookie = QrParseCookie(hdr);
            // 有些版本的 803 会把登录态直接放在 JSON 里，作为响应头取不到时的兜底
            if (cookie.IndexOf("MUSIC_U=") < 0 && body != null && body["cookie"] != null)
            {
                string alt = (string)body["cookie"];
                if (!string.IsNullOrEmpty(alt)) cookie = alt;
            }
            int scLen = 0;
            if (hdr != null) foreach (var kv in hdr)
                if (kv.Key != null && kv.Key.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase))
                    scLen += (kv.Value ?? "").Length;
            Logger.LogInfo("[QR] 803 setCookieLen=" + scLen);
            if (cookie.IndexOf("MUSIC_U=") < 0)
            {
                string names = "";
                if (hdr != null) foreach (var kv in hdr) names += kv.Key + " ";
                Logger.LogWarning("[QR] 803 但没取到 MUSIC_U，响应头字段：" + names);
                QrFail("手机确认成功了，但没拿到登录凭证；点刷新再扫一次");
                yield break;
            }

            // 用登录态取 uid / 昵称 / VIP（和原来 Python 脚本同一个明文接口）
            long uid = 0; string nick = ""; int vip = 0;
            UnityWebRequest g = new UnityWebRequest(
                "https://music.163.com/api/user/playlist?offset=0&limit=1&uid=0", "GET");
            g.downloadHandler = new DownloadHandlerBuffer();
            try
            {
                g.SetRequestHeader("Cookie", cookie);
                g.SetRequestHeader("Referer", "https://music.163.com/");
                g.SetRequestHeader("User-Agent", MuUa);
            }
            catch { }
            g.timeout = 15;
            yield return g.SendWebRequest();
            if (!g.isNetworkError && !g.isHttpError)
            {
                try
                {
                    JObject j = JObject.Parse(g.downloadHandler.text);
                    JArray pl = j["playlist"] as JArray;
                    if (pl != null && pl.Count > 0)
                    {
                        JObject c = pl[0]["creator"] as JObject;
                        if (c != null)
                        {
                            if (c["userId"] != null) uid = (long)c["userId"];
                            if (c["nickname"] != null) nick = (string)c["nickname"];
                            if (c["vipType"] != null) vip = (int)c["vipType"];
                        }
                    }
                }
                catch { }
            }
            try { g.Dispose(); } catch { }

            try
            {
                string p = NcmLoginPath();
                if (File.Exists(p))
                    File.Copy(p, p + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmm"), true);
                JObject o = new JObject();
                o["cookie"] = cookie;
                o["uid"] = uid;
                o["nick"] = nick;
                o["vip"] = vip;
                o["avatarUrl"] = "";
                // 无 BOM：带 BOM 的 UTF-8 会让外部脚本（json.load 等）读不出来
                File.WriteAllText(p, o.ToString(), new UTF8Encoding(false));
            }
            catch (Exception ex) { QrFail("写入登录文件失败：" + ex.Message); yield break; }

            // 立刻生效：重载登录态、清掉上一个账号的头像缓存、重取歌单
            ncmTried = false; ncm = null; NcmLoadLogin();
            QrResetAvatar();
            try { muLists.Clear(); MuLoadPlaylists(); } catch { }

            qrPhase = 3;
            qrNick = nick;
            qrState = "登录成功";
            Logger.LogInfo("[QR] login ok uid=" + uid + " cookieNames=" + QrCookieNames(cookie));
        }

        private void QrResetAvatar()
        {
            try { if (nsAvatarTex != null) { Destroy(nsAvatarTex); nsAvatarTex = null; } } catch { }
            nsAvatarTried = false; nsAvatarPending = false;
            try { File.Delete(NsAvatarPath()); File.Delete(NsAvatarUidPath()); } catch { }
        }

        private void QrFail(string msg)
        {
            qrPhase = 5;
            qrState = msg;
            Logger.LogWarning("[QR] " + msg);
        }

        // ================= weapi 请求（要读响应头，所以不能复用 NcmPost） =================
        private IEnumerator NcmWeapi(string path, JObject data,
            Action<JObject, string, Dictionary<string, string>> done)
        {
            string body = WeapiBody(data);
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            UnityWebRequest req = new UnityWebRequest("https://music.163.com/weapi" + path, "POST");
            req.uploadHandler = new UploadHandlerRaw(bytes);
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("Content-Type", "application/x-www-form-urlencoded");
            req.SetRequestHeader("Referer", "https://music.163.com/");
            req.SetRequestHeader("Origin", "https://music.163.com");
            req.SetRequestHeader("User-Agent", MuUa);
            // 登录过程不带旧 cookie，避免老登录态干扰新二维码
            req.SetRequestHeader("Cookie", "os=pc; appver=2.10.11");
            req.timeout = 15;

            yield return req.SendWebRequest();

            JObject j = null; string err = null;
            if (req.isNetworkError || req.isHttpError) err = "网络错误 " + req.responseCode;
            else
            {
                try { j = JObject.Parse(req.downloadHandler.text); }
                catch { err = "返回不是 JSON(" + req.responseCode + ")"; }
            }
            Dictionary<string, string> hdr = null;
            try { hdr = req.GetResponseHeaders(); } catch { }
            try { req.Dispose(); } catch { }
            if (done != null) done(j, err, hdr);
        }

        // Set-Cookie 可能是多条合并成一个字符串，也可能带 Expires=Wed, ... 这种逗号。
        // 只取 name=value 的第一段，丢掉属性名，绝不把值写进日志。
        private static readonly HashSet<string> QrCookieAttrs = new HashSet<string>(
            new string[] { "expires", "max-age", "path", "domain", "secure", "httponly",
                           "samesite", "priority", "version", "comment" },
            StringComparer.OrdinalIgnoreCase);

        private string QrParseCookie(Dictionary<string, string> hdr)
        {
            if (hdr == null) return "";
            List<string> parts = new List<string>();
            HashSet<string> seen = new HashSet<string>();
            foreach (var kv in hdr)
            {
                if (kv.Key == null || !kv.Key.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase)) continue;
                string s = kv.Value ?? "";
                foreach (Match m in Regex.Matches(s, @"(?:^|[;,\s]+)([A-Za-z_][A-Za-z0-9_]*)=([^;,\s]*)"))
                {
                    string n = m.Groups[1].Value, v = m.Groups[2].Value;
                    if (QrCookieAttrs.Contains(n) || v.Length == 0 || seen.Contains(n)) continue;
                    seen.Add(n);
                    parts.Add(n + "=" + v);
                }
            }
            if (!seen.Contains("os")) parts.Add("os=pc");
            return string.Join("; ", parts.ToArray());
        }

        private string QrCookieNames(string cookie)
        {
            StringBuilder sb = new StringBuilder();
            foreach (string p in cookie.Split(';'))
            {
                int i = p.IndexOf('=');
                if (i > 0) sb.Append(p.Substring(0, i).Trim()).Append(' ');
            }
            return sb.ToString();
        }

        // ================= 贴图 =================
        private Texture2D QrMakeTexture(bool[,] m, int scale, int quiet)
        {
            int n = m.GetLength(0);
            int side = (n + quiet * 2) * scale;
            Texture2D t = new Texture2D(side, side, TextureFormat.RGB24, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[side * side];
            Color32 dark = new Color32(22, 24, 28, 255);
            Color32 light = new Color32(255, 255, 255, 255);
            for (int y = 0; y < side; y++)          // y = 从上往下的显示行
            {
                int my = (y / scale) - quiet;
                for (int x = 0; x < side; x++)
                {
                    int mx = (x / scale) - quiet;
                    bool d = mx >= 0 && my >= 0 && mx < n && my < n && m[my, mx];
                    px[(side - 1 - y) * side + x] = d ? dark : light; // SetPixels32 是左下起点
                }
            }
            t.SetPixels32(px);
            t.Apply(false, false);
            return t;
        }

        // ================= 登录页 =================
        private string QrStatusText()
        {
            if (qrPhase == 3) return "登录成功" + (string.IsNullOrEmpty(qrNick) ? "" : " · " + qrNick);
            if (!string.IsNullOrEmpty(qrState)) return qrState;
            return "正在获取二维码…";
        }

        private void DrawNsQrLogin()
        {
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            float top = PanelRect.y;

            // 和音乐页同一套底色；状态栏交给手机外壳画（浅色底用深色字）
            GUI.color = Color.white;
            Rect bg = new Rect(PanelRect.x, top, PW, H);
            if (!DrawMusicBackground(bg, NsBg(), "music")) GUI.DrawTexture(bg, NsBgFlat());

            float y = top + 50f;
            Color back = NsInk();
            HiIconDraw(3, new Rect(px + 1f, y + 2f, 22f, 22f), back);
            if (GUI.Button(new Rect(px - 4f, y - 6f, 36f, 36f), GUIContent.none, GUIStyle.none)) QrClose();
            GUI.Label(new Rect(px + 40f, y, pw - 60f, 26f), "登录网易云", nT17);
            y += 44f;

            // 卡片固定纯白：二维码周围不能让自定义壁纸的红色唱片图案透过来，
            // 深色/浅色主题下扫描对比度都一样。卡内文字因此固定用深墨色。
            float cardH = 292f;
            Rect card = new Rect(px, y, pw, cardH);
            GUI.color = Color.white;
            GUI.DrawTexture(card, QrCardTex(card.width, card.height));
            GUI.color = Color.white;

            if (qrInkStyle == null)
            {
                qrInkStyle = MakeStyle(14, new Color(0.12f, 0.13f, 0.15f, 1f), FontStyle.Bold, TextClipping.Clip);
                qrInkStyle.alignment = TextAnchor.MiddleCenter;
                qrSubStyle = MakeStyle(11, new Color(0.40f, 0.42f, 0.46f, 1f), FontStyle.Normal, TextClipping.Clip);
                qrSubStyle.alignment = TextAnchor.MiddleCenter;
            }

            float q = 198f;
            Rect qr = new Rect(px + (pw - q) * 0.5f, y + 14f, q, q);
            if (qrTex != null) GUI.DrawTexture(qr, qrTex);
            else
            {
                GUI.color = darkMode ? new Color(1f, 1f, 1f, 0.06f) : new Color(0f, 0f, 0f, 0.04f);
                GUI.DrawTexture(qr, tCardWhite);
                GUI.color = Color.white;
            }

            GUI.Label(new Rect(px + 12f, y + 14f + q + 10f, pw - 24f, 22f), QrStatusText(), qrInkStyle);
            GUI.Label(new Rect(px + 12f, y + 14f + q + 34f, pw - 24f, 18f),
                "打开网易云 App → 扫一扫 → 在手机上点确认", qrSubStyle);
            y += cardH + 16f;

            if (qrBtnStyle == null)
            {
                qrBtnStyle = MakeStyle(14, Color.white, FontStyle.Bold, TextClipping.Clip);
                qrBtnStyle.alignment = TextAnchor.MiddleCenter;
            }
            Rect btn = new Rect(px, y, pw, 40f);
            GUI.color = (qrPhase == 3) ? new Color(0.28f, 0.31f, 0.36f, 1f) : NsRed;
            GUI.DrawTexture(btn, NsPillTex(btn.width, btn.height));
            GUI.color = Color.white;
            GUI.Label(btn, qrPhase == 3 ? "完成" : "刷新二维码", qrBtnStyle);
            if (GUI.Button(btn, GUIContent.none, GUIStyle.none))
            {
                if (qrPhase == 3) QrClose();
                else QrStartFlow();
            }
            y += 52f;

            // 卡片外是壁纸，明暗不由主题决定：给说明垫一层半透明深色，字固定浅色
            Rect note = new Rect(px, y, pw, 44f);
            GUI.color = new Color(0f, 0f, 0f, 0.34f);
            GUI.DrawTexture(note, NsPillTex(note.width, note.height));
            GUI.color = Color.white;
            if (qrNoteStyle == null)
            {
                qrNoteStyle = MakeStyle(11, new Color(0.90f, 0.91f, 0.94f, 1f), FontStyle.Normal, TextClipping.Clip);
                qrNoteStyle.alignment = TextAnchor.MiddleCenter;
                qrNoteStyle.wordWrap = true;
            }
            GUI.Label(note,
                "登录态只存在本机插件数据目录，不会上传；\n换号成功后会自动刷新头像与我的歌单", qrNoteStyle);
        }
    }
}
