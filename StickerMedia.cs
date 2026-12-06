// StickerMedia.cs —— 微信私聊图片发送 + 独立文件夹表情包系统（玩家可发 + AI 可自主挑选使用）
// 1) 表情包文件夹：ParaAIChat.data\stickers\（放入 .png / .jpg，文件名即为表情包含义标签）
// 2) 图片缓存目录：ParaAIChat.data\chat_images\（支持视觉模型直接识图回复）
// 3) 不改动 ChatMsg 既有存档结构体：
//    - 表情包以 [[STK|文件名]] 存在 ChatMsg.text 中
//    - 图片以 [[IMG|保存文件名]] 存在 ChatMsg.text 中
// 4) 提供真微信风格的底部抽屉面板（表情包九宫格抽屉 & 「+」更多功能抽屉）

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        private class GifAnim
        {
            public Texture2D[] frames;
            public float[] delays;
            public float total = 0f;

            public Texture2D CurrentFrame()
            {
                if (frames == null || frames.Length == 0) return null;
                if (frames.Length == 1 || total <= 0.001f) return frames[0];
                float t = Time.realtimeSinceStartup % total;
                float acc = 0f;
                for (int i = 0; i < frames.Length; i++)
                {
                    acc += delays[i];
                    if (t < acc) return frames[i];
                }
                return frames[frames.Length - 1];
            }
        }

        private class StickerItem
        {
            public string name = "";
            public string fullPath = "";
            public bool isGif = false;
            public Texture2D tex = null;
            public GifAnim gif = null;
            public bool loaded = false;
        }

        private readonly List<StickerItem> stickerItems = new List<StickerItem>();
        private readonly Dictionary<string, Texture2D> chatImgTexCache = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, GifAnim> chatImgGifCache = new Dictionary<string, GifAnim>(StringComparer.OrdinalIgnoreCase);
        private bool stickersScanned = false;
        private Vector2 stickerScroll;

        // 私聊底部抽屉状态：0=关闭, 1=表情包抽屉, 2=加号功能抽屉
        private int chatDrawer = 0;
        // 群聊底部抽屉状态：0=关闭, 1=表情包抽屉, 2=加号功能抽屉
        private int roomDrawer = 0;
        private Texture2D smileyIconTex;

        // 纯几何 SDF 笑脸图标（48×48 抗锯齿，彻底替代偏低的 Unicode ☺，任意缩放严格居中）
        private Texture2D GetSmileyTex()
        {
            if (smileyIconTex != null) return smileyIconTex;
            int n = 48;
            Texture2D t = new Texture2D(n, n, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[n * n];
            float half = (n - 1) * 0.5f;
            float rOuter = half - 2.0f;
            float stroke = 2.6f;
            for (int y = 0; y < n; y++)
            {
                // 注意 Unity Texture2D y=0 在底部，所以嘴巴在 y < half，眼睛在 y > half
                float dy = (y - half) / rOuter;
                for (int x = 0; x < n; x++)
                {
                    float dx = (x - half) / rOuter;
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);
                    // 1) 外圆环
                    float ring = Mathf.Clamp01((stroke * 0.5f / rOuter + 0.05f - Mathf.Abs(dist - 0.88f)) * rOuter);
                    // 2) 左右眼睛（对称）
                    float eL = Mathf.Sqrt((dx + 0.30f) * (dx + 0.30f) + (dy - 0.22f) * (dy - 0.22f));
                    float eR = Mathf.Sqrt((dx - 0.30f) * (dx - 0.30f) + (dy - 0.22f) * (dy - 0.22f));
                    float eye = Mathf.Max(
                        Mathf.Clamp01((0.115f - eL) * rOuter),
                        Mathf.Clamp01((0.115f - eR) * rOuter));
                    // 3) 底部微笑弧线（圆心在 (0, 0.05)，半径 0.44，下半弧 dy < -0.10）
                    float md = Mathf.Sqrt(dx * dx + (dy - 0.05f) * (dy - 0.05f));
                    float mouth = 0f;
                    if (dy < -0.10f && Mathf.Abs(dx) < 0.42f)
                        mouth = Mathf.Clamp01((stroke * 0.46f / rOuter + 0.04f - Mathf.Abs(md - 0.44f)) * rOuter);

                    float a = Mathf.Clamp01(Mathf.Max(ring, Mathf.Max(eye, mouth)));
                    px[y * n + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            }
            t.SetPixels32(px);
            t.Apply(false, false);
            smileyIconTex = t;
            return smileyIconTex;
        }

        private void DrawSmileyButtonIcon(Rect btnR, Color col)
        {
            Color old = GUI.color;
            GUI.color = new Color(col.r, col.g, col.b, old.a);
            float s = 18f;
            GUI.DrawTexture(new Rect(btnR.x + (btnR.width - s) * 0.5f, btnR.y + (btnR.height - s) * 0.5f, s, s), GetSmileyTex());
            GUI.color = old;
        }

        private string StickersDir()
        {
            string d = Path.Combine(DataRoot, "stickers");
            try { if (!Directory.Exists(d)) Directory.CreateDirectory(d); } catch { }
            return d;
        }

        private string ChatImgDir()
        {
            string d = Path.Combine(DataRoot, "chat_images");
            try { if (!Directory.Exists(d)) Directory.CreateDirectory(d); } catch { }
            return d;
        }

        private void StickersEnsureScanned(bool force)
        {
            if (stickersScanned && !force) return;
            stickersScanned = true;

            // 保留已有贴图/动图缓存，避免每次刷新闪烁
            Dictionary<string, StickerItem> oldCache = new Dictionary<string, StickerItem>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < stickerItems.Count; i++)
                if (stickerItems[i].loaded) oldCache[stickerItems[i].fullPath] = stickerItems[i];

            stickerItems.Clear();
            try
            {
                string dir = StickersDir();
                string[] all = Directory.GetFiles(dir);
                Array.Sort(all, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < all.Length; i++)
                {
                    string ext = Path.GetExtension(all[i]).ToLowerInvariant();
                    if (ext != ".png" && ext != ".jpg" && ext != ".jpeg" && ext != ".gif") continue;
                    string nm = Path.GetFileNameWithoutExtension(all[i]).Trim();
                    if (nm.Length == 0) continue;
                    StickerItem cached;
                    if (oldCache.TryGetValue(all[i], out cached))
                    {
                        stickerItems.Add(cached);
                        continue;
                    }
                    StickerItem it = new StickerItem();
                    it.name = nm;
                    it.fullPath = all[i];
                    it.isGif = (ext == ".gif");
                    stickerItems.Add(it);
                }
            }
            catch (Exception e) { Logger.LogWarning("[STK] scan: " + e.Message); }
        }

        // 用 Windows 自带 System.Drawing 把 .gif 解成逐帧 Texture2D 动图（限最多 48 帧、最大边 160px 防爆内存）
        private GifAnim LoadGifAnimSafe(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath)) return null;
            try
            {
                using (System.Drawing.Image img = System.Drawing.Image.FromFile(fullPath))
                {
                    System.Drawing.Imaging.FrameDimension dim = new System.Drawing.Imaging.FrameDimension(img.FrameDimensionsList[0]);
                    int count = img.GetFrameCount(dim);
                    if (count <= 0) return null;

                    int step = 1;
                    if (count > 48) step = Mathf.CeilToInt(count / 48f);

                    byte[] delayBytes = null;
                    try
                    {
                        System.Drawing.Imaging.PropertyItem pi = img.GetPropertyItem(0x5100);
                        if (pi != null) delayBytes = pi.Value;
                    }
                    catch { }

                    int maxSide = 160;
                    int tw = img.Width, th = img.Height;
                    if (tw > maxSide || th > maxSide)
                    {
                        float r = Mathf.Min((float)maxSide / tw, (float)maxSide / th);
                        tw = Mathf.Max(16, Mathf.RoundToInt(tw * r));
                        th = Mathf.Max(16, Mathf.RoundToInt(th * r));
                    }

                    List<Texture2D> fList = new List<Texture2D>();
                    List<float> dList = new List<float>();
                    for (int i = 0; i < count; i += step)
                    {
                        img.SelectActiveFrame(dim, i);
                        float sec = 0.08f * step;
                        if (delayBytes != null && i * 4 + 3 < delayBytes.Length)
                        {
                            int cs = BitConverter.ToInt32(delayBytes, i * 4);
                            if (cs >= 2 && cs <= 500) sec = (cs * 0.01f) * step;
                        }
                        using (System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(tw, th, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                        {
                            using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(bmp))
                            {
                                g.Clear(System.Drawing.Color.Transparent);
                                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                                g.DrawImage(img, 0, 0, tw, th);
                            }
                            using (MemoryStream ms = new MemoryStream())
                            {
                                bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                                Texture2D t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                                if (UnityEngine.ImageConversion.LoadImage(t, ms.ToArray()))
                                {
                                    t.wrapMode = TextureWrapMode.Clamp;
                                    t.filterMode = FilterMode.Bilinear;
                                    fList.Add(t);
                                    dList.Add(Mathf.Max(0.03f, sec));
                                }
                                else Destroy(t);
                            }
                        }
                    }
                    if (fList.Count == 0) return null;
                    GifAnim ga = new GifAnim();
                    ga.frames = fList.ToArray();
                    ga.delays = dList.ToArray();
                    float sum = 0f;
                    for (int i = 0; i < ga.delays.Length; i++) sum += ga.delays[i];
                    ga.total = sum;
                    return ga;
                }
            }
            catch (Exception e)
            {
                Logger.LogWarning("[GIF] decode fail " + Path.GetFileName(fullPath) + ": " + e.Message);
                return null;
            }
        }

        private void EnsureStickerItemLoaded(StickerItem it)
        {
            if (it == null || it.loaded) return;
            it.loaded = true;
            if (it.isGif) it.gif = LoadGifAnimSafe(it.fullPath);
            else it.tex = LoadImageTexSafe(it.fullPath);
        }

        private Texture2D GetStickerItemDisplayTex(StickerItem it)
        {
            if (it == null) return null;
            EnsureStickerItemLoaded(it);
            if (it.isGif && it.gif != null) return it.gif.CurrentFrame();
            return it.tex;
        }

        // 获取给视觉模型识图的本地静图路径（PNG/JPG 直接返回原图，GIF 自动导出缩放到 <=512px 的首帧 PNG 缓存）
        private string GetVisionImagePathForFile(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath)) return null;
            string ext = Path.GetExtension(fullPath).ToLowerInvariant();
            if (ext == ".png" || ext == ".jpg" || ext == ".jpeg") return fullPath;
            if (ext == ".gif")
            {
                try
                {
                    string cacheDir = Path.Combine(StickersDir(), "_gif_preview");
                    if (!Directory.Exists(cacheDir)) Directory.CreateDirectory(cacheDir);
                    string outPng = Path.Combine(cacheDir, Path.GetFileNameWithoutExtension(fullPath) + "_v2.png");
                    if (!File.Exists(outPng))
                    {
                        using (System.Drawing.Image img = System.Drawing.Image.FromFile(fullPath))
                        {
                            int maxS = 512;
                            int w = img.Width, h = img.Height;
                            if (w > maxS || h > maxS)
                            {
                                float r = Mathf.Min((float)maxS / w, (float)maxS / h);
                                w = Mathf.Max(32, Mathf.RoundToInt(w * r));
                                h = Mathf.Max(32, Mathf.RoundToInt(h * r));
                            }
                            using (System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                            {
                                using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(bmp))
                                {
                                    g.Clear(System.Drawing.Color.White);
                                    g.DrawImage(img, 0, 0, w, h);
                                }
                                bmp.Save(outPng, System.Drawing.Imaging.ImageFormat.Png);
                            }
                        }
                    }
                    return File.Exists(outPng) ? outPng : null;
                }
                catch { return null; }
            }
            return null;
        }

        private string GetStickerVisionImagePath(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            StickersEnsureScanned(false);
            for (int i = 0; i < stickerItems.Count; i++)
            {
                if (string.Equals(stickerItems[i].name, name, StringComparison.OrdinalIgnoreCase))
                    return GetVisionImagePathForFile(stickerItems[i].fullPath);
            }
            return null;
        }

        private Texture2D LoadImageTexSafe(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath)) return null;
            try
            {
                byte[] raw = File.ReadAllBytes(fullPath);
                Texture2D t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (UnityEngine.ImageConversion.LoadImage(t, raw))
                {
                    t.wrapMode = TextureWrapMode.Clamp;
                    t.filterMode = FilterMode.Bilinear;
                    return t;
                }
                Destroy(t);
            }
            catch { }
            return null;
        }

        private Texture2D GetStickerTexByName(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            StickersEnsureScanned(false);
            for (int i = 0; i < stickerItems.Count; i++)
            {
                if (string.Equals(stickerItems[i].name, name, StringComparison.OrdinalIgnoreCase))
                    return GetStickerItemDisplayTex(stickerItems[i]);
            }
            return null;
        }

        private Texture2D GetChatImgTex(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return null;
            string full = Path.Combine(ChatImgDir(), fileName);
            if (fileName.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
            {
                GifAnim ga;
                if (!chatImgGifCache.TryGetValue(fileName, out ga))
                {
                    ga = LoadGifAnimSafe(full);
                    chatImgGifCache[fileName] = ga;
                }
                return ga != null ? ga.CurrentFrame() : null;
            }
            Texture2D t;
            if (chatImgTexCache.TryGetValue(fileName, out t)) return t;
            t = LoadImageTexSafe(full);
            chatImgTexCache[fileName] = t;
            return t;
        }

        private void OpenStickersFolderInExplorer()
        {
            try
            {
                string dir = StickersDir();
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "explorer.exe";
                psi.Arguments = "\"" + dir + "\"";
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch (Exception e) { Logger.LogWarning("[STK] open explorer: " + e.Message); }
        }

        // ================= 表情包 / 图片编解码（兼容 ChatMsg.text） =================

        private static bool IsSticker(string text)
        {
            return !string.IsNullOrEmpty(text) && text.StartsWith("[[STK|", StringComparison.Ordinal) && text.EndsWith("]]", StringComparison.Ordinal);
        }

        private static bool TryParseSticker(string text, out string name)
        {
            name = "";
            if (!IsSticker(text)) return false;
            name = text.Substring(6, text.Length - 8).Trim();
            return name.Length > 0;
        }

        private static string FormatSticker(string name)
        {
            string clean = (name ?? "").Replace("|", "").Replace("]", "").Replace("[", "").Trim();
            return "[[STK|" + clean + "]]";
        }

        private static bool IsChatImage(string text)
        {
            return !string.IsNullOrEmpty(text) && text.StartsWith("[[IMG|", StringComparison.Ordinal) && text.EndsWith("]]", StringComparison.Ordinal);
        }

        private static bool TryParseChatImage(string text, out string fileName)
        {
            fileName = "";
            if (!IsChatImage(text)) return false;
            fileName = text.Substring(6, text.Length - 8).Trim();
            return fileName.Length > 0;
        }

        private static string FormatChatImage(string fileName)
        {
            return "[[IMG|" + (fileName ?? "").Trim() + "]]";
        }

        private string ChatMessagePromptText(string text, bool mine, bool hasVisionImg = false)
        {
            if (IsVoiceMsg(text))
            {
                string vf, vtr; int vsec;
                if (ParseVoiceMsg(text, out vf, out vsec, out vtr))
                    return "[语音消息：" + vtr + "]";
            }
            if (IsRedPacket(text)) return RedPacketToPromptText(text, mine);
            string stk;
            if (TryParseSticker(text, out stk))
            {
                return "[表情包]";
            }
            string img;
            if (TryParseChatImage(text, out img))
                return mine ? (hasVisionImg ? "（给你发了一张图片，请结合图片内容自然回复）" : "（给你发了一张图片）") : "（发了一张图片）";
            return text;
        }

        private string ChatMessagePreviewText(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (IsVoiceMsg(text))
            {
                string vf, vtr; int vsec;
                if (ParseVoiceMsg(text, out vf, out vsec, out vtr))
                {
                    if (vf == "__GEN__") return "[语音生成中…]";
                    if (vf == "__ERR__") return "[语音] " + vtr;
                    return vsec > 0 ? ("[语音 " + vsec + "\"]") : "[语音]";
                }
                return "[语音]";
            }
            int rpA, rpSt; string rpN, rpSum;
            if (TryParseRedPacket(text, out rpA, out rpN, out rpSt)) return "[微信红包] " + rpN;
            if (TryParseGroupRedPacket(text, out rpA, out rpN, out rpSt, out rpSum)) return "[拼手气红包] " + rpN;
            string stk;
            if (TryParseSticker(text, out stk)) return "[表情包] " + stk;
            string img;
            if (TryParseChatImage(text, out img)) return "[图片]";
            return text.Replace("\n", " ");
        }

        // 每联系人「表情包频率」独立持久化（不改动 PersonaCard 结构体）：0=不发, 1=偶尔(默认), 2=爱发
        private Dictionary<string, int> stickerFreqMap = null;

        private string StickerFreqPath()
        {
            return Path.Combine(DataRoot, "sticker_freq.json");
        }

        private void EnsureStickerFreqMap()
        {
            if (stickerFreqMap != null) return;
            stickerFreqMap = new Dictionary<string, int>();
            try
            {
                string p = StickerFreqPath();
                if (!File.Exists(p)) return;
                Newtonsoft.Json.Linq.JObject o = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(p, Encoding.UTF8));
                foreach (KeyValuePair<string, Newtonsoft.Json.Linq.JToken> kv in o)
                {
                    if (kv.Value != null)
                        stickerFreqMap[kv.Key] = Mathf.Clamp((int)kv.Value, 0, 2);
                }
            }
            catch { }
        }

        private int GetStickerFreq(AssetCharacter c)
        {
            if (c == null) return 1;
            EnsureStickerFreqMap();
            string k = FileKeyOf(c);
            if (string.IsNullOrEmpty(k)) return 1;
            int v;
            return stickerFreqMap.TryGetValue(k, out v) ? v : 1;
        }

        private void SetStickerFreq(AssetCharacter c, int freq)
        {
            if (c == null) return;
            EnsureStickerFreqMap();
            string k = FileKeyOf(c);
            if (string.IsNullOrEmpty(k)) return;
            stickerFreqMap[k] = Mathf.Clamp(freq, 0, 2);
            try
            {
                Newtonsoft.Json.Linq.JObject o = new Newtonsoft.Json.Linq.JObject();
                foreach (KeyValuePair<string, int> kv in stickerFreqMap)
                    o[kv.Key] = kv.Value;
                WriteJsonAtomic(StickerFreqPath(), o.ToString());
            }
            catch { }
        }

        // 提供给 AI 的可用表情包清单提示（按角色表情包频率动态调整强度）
        private string StickerPromptRule(AssetCharacter forChar = null)
        {
            StickersEnsureScanned(false);
            if (stickerItems.Count == 0) return "";
            StringBuilder sb = new StringBuilder();
            int lim = Mathf.Min(stickerItems.Count, 40);
            for (int i = 0; i < lim; i++)
            {
                if (i > 0) sb.Append("、");
                sb.Append(stickerItems[i].name);
            }
            string listStr = sb.ToString();

            if (forChar != null)
            {
                int freq = GetStickerFreq(forChar);
                if (freq == 0) return "";
                if (freq == 2)
                    return "- **你很喜欢用表情包表达情绪/斗图**：超过一半的回复请在末尾另起一行配一张贴合心情的表情包，格式 [表情:名字]（可用："
                         + listStr + "），名字必须完全匹配上面清单\n";
                return "- 偶尔特别合适时，可在回复末尾另起一行发一张表情包，格式 [表情:名字]（可用："
                     + listStr + "），不要每轮都发，名字必须完全匹配上面清单\n";
            }

            return "- 表情包规则：标注「爱发表情包」的成员聊天时经常在句末或单独一条发 [表情:名字]；标注「不发表情包」的绝不发；其余成员偶尔合适时发（可用表情包："
                 + listStr + "，名字必须完全匹配清单）\n";
        }

        // 解析 AI 回复中的 [表情:无语] 或 [表情包:无语]
        private bool TryParseAiStickerLine(string line, out string matchedName)
        {
            matchedName = "";
            if (string.IsNullOrEmpty(line)) return false;
            Match m = Regex.Match(line.Trim(), @"^[\[【](?:表情包?|sticker)\s*[:：]\s*([^\]】]+)[\]】]$", RegexOptions.IgnoreCase);
            if (!m.Success) return false;
            string want = m.Groups[1].Value.Trim();
            if (want.Length == 0) return false;

            StickersEnsureScanned(false);
            // 1) 精确匹配
            for (int i = 0; i < stickerItems.Count; i++)
                if (string.Equals(stickerItems[i].name, want, StringComparison.OrdinalIgnoreCase))
                { matchedName = stickerItems[i].name; return true; }
            // 2) 包含匹配（兜底）
            for (int i = 0; i < stickerItems.Count; i++)
                if (stickerItems[i].name.IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0
                    || want.IndexOf(stickerItems[i].name, StringComparison.OrdinalIgnoreCase) >= 0)
                { matchedName = stickerItems[i].name; return true; }
            return false;
        }

        // 把一段可能夹带 [表情:xxx] 或 [红包:金额:留言] 的文本，拆成独立的文字气泡 + 表情/红包气泡
        // 解决模型把文字和 [表情:握拳生气] 写在同一个 JSON text 里导致无法触发的问题
        private List<string> ExpandAiMediaTokens(string rawText, bool isGroup)
        {
            List<string> outList = new List<string>();
            if (string.IsNullOrEmpty(rawText)) return outList;

            Regex rx = new Regex(@"[\[【](?:表情包?|sticker|(?:微信|拼手气)?(?:红包|转账))\s*[:：\s][^\]】]+[\]】]", RegexOptions.IgnoreCase);
            MatchCollection mc = rx.Matches(rawText);
            if (mc.Count == 0)
            {
                string t = rawText.Trim();
                if (t.Length > 0) outList.Add(t);
                return outList;
            }

            int pos = 0;
            for (int i = 0; i < mc.Count; i++)
            {
                Match m = mc[i];
                if (m.Index > pos)
                {
                    string before = rawText.Substring(pos, m.Index - pos).Trim();
                    if (before.Length > 0) outList.Add(before);
                }
                string tok = m.Value.Trim();
                int rpA; string rpN; string stkN;
                if (TryParseAiRedPacketLine(tok, out rpA, out rpN))
                    outList.Add(isGroup ? FormatGroupRedPacket(rpA, rpN, 0, "") : FormatRedPacket(rpA, rpN, 0));
                else if (TryParseAiStickerLine(tok, out stkN))
                    outList.Add(FormatSticker(stkN));
                else
                    Logger.LogWarning("[MEDIA] unmatched token dropped: " + tok);
                pos = m.Index + m.Length;
            }
            if (pos < rawText.Length)
            {
                string tail = rawText.Substring(pos).Trim();
                if (tail.Length > 0) outList.Add(tail);
            }
            return outList;
        }

        // ================= 发送表情包与图片 =================

        private void ChatSendSticker(string stickerName)
        {
            if (sending || chatWith == null || string.IsNullOrEmpty(stickerName)) return;
            ChatMsg m = new ChatMsg();
            m.mine = true;
            m.text = FormatSticker(stickerName);
            chat.Add(m);
            SaveChat();
            scrollBottom = true;
            chatDrawer = 0;
            chatErr = "";

            if (AutoReplyOnSend && cfgKey != null && !string.IsNullOrEmpty(cfgKey.Value) && cfgKey.Value.Trim().Length > 0)
                TriggerOrQueueChatReply(chatWith);
        }

        private void ChatSendImageFromFile(string srcPath)
        {
            if (chatWith == null || string.IsNullOrEmpty(srcPath) || !File.Exists(srcPath)) return;
            try
            {
                string ext = Path.GetExtension(srcPath).ToLowerInvariant();
                if (ext != ".png" && ext != ".jpg" && ext != ".jpeg" && ext != ".gif") ext = ".png";
                string fn = "img_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + UnityEngine.Random.Range(100, 999) + ext;
                string dst = Path.Combine(ChatImgDir(), fn);
                File.Copy(srcPath, dst, true);

                ChatMsg m = new ChatMsg();
                m.mine = true;
                m.text = FormatChatImage(fn);
                chat.Add(m);
                SaveChat();
                scrollBottom = true;
                chatDrawer = 0;
                chatErr = "";

                if (AutoReplyOnSend && !sending && cfgKey != null && !string.IsNullOrEmpty(cfgKey.Value) && cfgKey.Value.Trim().Length > 0)
                    TriggerOrQueueChatReply(chatWith);
            }
            catch (Exception e)
            {
                chatErr = "发图失败：" + e.Message;
                Logger.LogWarning("[CHAT] send img fail: " + e.Message);
            }
        }

        // ================= 气泡尺寸与绘制 =================

        private const float STK_BUBBLE_SIZE = 112f;

        private Vector2 MediaBubbleSize(ChatMsg m)
        {
            if (IsRedPacket(m.text)) return new Vector2(RP_CARD_W, RP_CARD_H);
            if (IsSticker(m.text)) return new Vector2(STK_BUBBLE_SIZE, STK_BUBBLE_SIZE);
            string fn;
            if (TryParseChatImage(m.text, out fn))
            {
                Texture2D t = GetChatImgTex(fn);
                if (t != null && t.width > 0 && t.height > 0)
                {
                    float maxW = 166f, maxH = 186f;
                    float ratio = Mathf.Min(maxW / t.width, maxH / t.height);
                    return new Vector2(Mathf.Max(68f, t.width * ratio), Mathf.Max(68f, t.height * ratio));
                }
                return new Vector2(140f, 110f);
            }
            return Vector2.zero;
        }

        private void DrawStickerBubble(Rect r, ChatMsg m)
        {
            string name;
            if (!TryParseSticker(m.text, out name)) return;
            Texture2D t = GetStickerTexByName(name);
            if (t != null)
            {
                GUI.DrawTexture(r, t, ScaleMode.ScaleToFit, true);
            }
            else
            {
                ApCard(r);
                GUI.Label(r, "[表情]\n" + WxClip(name, 8), St(11, WxSub, TextAnchor.MiddleCenter, false));
            }
        }

        private void DrawChatImageBubble(Rect r, ChatMsg m)
        {
            string fn;
            if (!TryParseChatImage(m.text, out fn)) return;
            Texture2D t = GetChatImgTex(fn);
            ApFill(new Rect(r.x - 1f, r.y - 1f, r.width + 2f, r.height + 2f), 11f, WxLine);
            if (t != null)
            {
                GUI.DrawTexture(r, t, ScaleMode.ScaleAndCrop, true);
            }
            else
            {
                ApFill(r, 10f, WxFloat);
                GUI.Label(r, "图片已失效", St(11, WxSub, TextAnchor.MiddleCenter, false));
            }
        }

        // ================= 拍照发送前预览确认页（私聊 / 群聊共用） =================
        private string photoConfirmPath = "";
        private bool photoConfirmIsGroup = false;
        private Texture2D photoConfirmTex = null;

        private void OpenPhotoSendConfirm(string srcPath, bool isGroup)
        {
            ClosePhotoSendConfirm();
            if (string.IsNullOrEmpty(srcPath) || !File.Exists(srcPath)) return;
            photoConfirmPath = srcPath;
            photoConfirmIsGroup = isGroup;
            try
            {
                byte[] bytes = File.ReadAllBytes(srcPath);
                Texture2D t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (t.LoadImage(bytes)) photoConfirmTex = t;
                else UnityEngine.Object.Destroy(t);
            }
            catch { }
        }

        private void ClosePhotoSendConfirm()
        {
            photoConfirmPath = "";
            if (photoConfirmTex != null)
            {
                try { UnityEngine.Object.Destroy(photoConfirmTex); } catch { }
                photoConfirmTex = null;
            }
        }

        private void DrawPhotoSendConfirmPage(float top, bool isGroup)
        {
            ApBg();
            BuildAppUi();

            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            ApBack(top + 6f, "照片预览", isGroup ? "确认后发到群聊" : "确认后发给对方",
                delegate { ClosePhotoSendConfirm(); });

            float boxTop = top + 64f;
            float btnH = 40f;
            float boxH = PanelRect.y + H - boxTop - btnH - 28f;
            if (boxH < 160f) boxH = 160f;
            Rect frame = new Rect(px, boxTop, pw, boxH);
            ApCard(frame);

            Rect imgR = new Rect(frame.x + 10f, frame.y + 10f, frame.width - 20f, frame.height - 20f);
            if (photoConfirmTex != null)
            {
                GUI.DrawTexture(imgR, photoConfirmTex, ScaleMode.ScaleToFit, true);
            }
            else
            {
                GUI.Label(imgR, "照片加载失败", St(12, WxSub, TextAnchor.MiddleCenter, false));
            }

            float by = frame.yMax + 12f;
            float gap = 8f;
            float w3 = (pw - gap * 2f) / 3f;
            ApButton(new Rect(px, by, w3, btnH), "取消", delegate
            {
                ClosePhotoSendConfirm();
            }, false);
            ApButton(new Rect(px + w3 + gap, by, w3, btnH), "重拍", delegate
            {
                ClosePhotoSendConfirm();
                if (isGroup) StartPhotoForGroup();
                else StartPhotoForChat();
            }, false);
            ApButton(new Rect(px + (w3 + gap) * 2f, by, w3, btnH), "确认发送", delegate
            {
                string p = photoConfirmPath;
                ClosePhotoSendConfirm();
                if (isGroup) RoomSendImageFromFile(p);
                else ChatSendImageFromFile(p);
            }, true);
        }

        // ================= 微信风格底部抽屉（☺ 表情包 / + 更多功能） =================

        private float ChatDrawerHeight()
        {
            if (chatDrawer == 1) return 212f;
            if (chatDrawer == 2) return 118f;
            return 0f;
        }

        private void DrawChatBottomDrawer(float px, float pw, float drawerTop)
        {
            DrawSharedMediaDrawer(px, pw, drawerTop, chatDrawer, false);
        }

        private float RoomDrawerHeight()
        {
            if (roomDrawer == 1) return 212f;
            if (roomDrawer == 2) return 118f;
            return 0f;
        }

        private void DrawRoomBottomDrawer(float px, float pw, float drawerTop)
        {
            DrawSharedMediaDrawer(px, pw, drawerTop, roomDrawer, true);
        }

        private void DrawSharedMediaDrawer(float px, float pw, float drawerTop, int mode, bool isGroup)
        {
            if (mode == 0) return;
            float dh = mode == 1 ? 212f : 118f;
            Rect box = new Rect(px, drawerTop, pw, dh);
            ApCard(box);

            if (mode == 1)
            {
                StickersEnsureScanned(false);
                GUI.Label(new Rect(box.x + 12f, box.y + 8f, 120f, 20f),
                    "表情包 · " + stickerItems.Count, St(12, WxInk, TextAnchor.MiddleLeft, true));

                Rect refR = new Rect(box.xMax - 122f, box.y + 6f, 44f, 24f);
                ApFill(refR, 12f, WxCardBg2());
                GUI.Label(refR, "刷新", St(10, WxSub, TextAnchor.MiddleCenter, false));
                if (GUI.Button(refR, GUIContent.none, GUIStyle.none)) StickersEnsureScanned(true);

                Rect dirR = new Rect(box.xMax - 72f, box.y + 6f, 62f, 24f);
                ApFill(dirR, 12f, new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.16f));
                GUI.Label(dirR, "加表情", St(10, WxAcc, TextAnchor.MiddleCenter, true));
                if (GUI.Button(dirR, GUIContent.none, GUIStyle.none)) OpenStickersFolderInExplorer();

                float gridTop = box.y + 34f;
                float gridH = dh - 40f;
                if (stickerItems.Count == 0)
                {
                    GUI.Label(new Rect(box.x + 16f, gridTop + 26f, box.width - 32f, 44f),
                        "还没有表情包\n把 PNG / JPG 放进 stickers 文件夹，文件名就是 AI 识别的含义（如 无语.png）",
                        St(11, WxSub, TextAnchor.MiddleCenter, true));
                    Rect openB = new Rect(box.x + (box.width - 148f) * 0.5f, gridTop + 82f, 148f, 32f);
                    ApFill(openB, 16f, WxAcc);
                    GUI.Label(openB, "打开表情包文件夹", St(11, WxOnAcc, TextAnchor.MiddleCenter, true));
                    if (GUI.Button(openB, GUIContent.none, GUIStyle.none)) OpenStickersFolderInExplorer();
                    return;
                }

                int cols = 4;
                float pad = 10f;
                float gap = 8f;
                float cellW = (box.width - pad * 2f - gap * (cols - 1)) / cols;
                float cellH = cellW + 16f;
                int rows = (stickerItems.Count + cols - 1) / cols;
                float contentH = rows * (cellH + gap) + 4f;

                Rect sv = new Rect(box.x + pad, gridTop, box.width - pad * 2f, gridH);
                stickerScroll = GUI.BeginScrollView(sv, stickerScroll,
                    new Rect(0f, 0f, sv.width, Mathf.Max(contentH, gridH)),
                    false, false, GUIStyle.none, GUIStyle.none);
                for (int i = 0; i < stickerItems.Count; i++)
                {
                    int r = i / cols, c = i % cols;
                    float cx = c * (cellW + gap);
                    float cy = r * (cellH + gap);
                    Rect cr = new Rect(cx, cy, cellW, cellH);
                    StickerItem it = stickerItems[i];
                    Texture2D stex = GetStickerItemDisplayTex(it);

                    Rect imgR = new Rect(cx + 2f, cy, cellW - 4f, cellW - 4f);
                    if (stex != null) GUI.DrawTexture(imgR, stex, ScaleMode.ScaleToFit, true);
                    else ApFill(imgR, 8f, WxCardBg2());
                    GUI.Label(new Rect(cx, cy + cellW - 2f, cellW, 16f),
                        WxClip(it.name, 5), St(9, WxSub, TextAnchor.MiddleCenter, false));

                    if (GUI.Button(cr, GUIContent.none, GUIStyle.none))
                    {
                        if (isGroup) RoomSendSticker(it.name);
                        else ChatSendSticker(it.name);
                        GUI.EndScrollView();
                        return;
                    }
                }
                GUI.EndScrollView();
            }
            else if (mode == 2)
            {
                float pad = 10f, gap = 8f;
                float bw = (box.width - pad * 2f - gap * 3f) / 4f;
                float bh = 78f;
                float by = box.y + (dh - bh) * 0.5f;

                DrawPlusTile(new Rect(box.x + pad, by, bw, bh), "image", C(0.24f, 0.56f, 0.96f), "相册图片",
                    delegate { if (isGroup) roomDrawer = 0; else chatDrawer = 0; StartNativePickFor(isGroup ? 8 : 7); });
                DrawPlusTile(new Rect(box.x + pad + (bw + gap), by, bw, bh), "camera", C(0.62f, 0.36f, 0.94f), "拍照",
                    delegate
                    {
                        if (isGroup) { roomDrawer = 0; StartPhotoForGroup(); }
                        else { chatDrawer = 0; StartPhotoForChat(); }
                    });
                DrawPlusTile(new Rect(box.x + pad + (bw + gap) * 2f, by, bw, bh), "￥", C(0.96f, 0.44f, 0.20f), isGroup ? "群红包" : "发红包",
                    delegate
                    {
                        if (isGroup) { roomDrawer = 0; grpSheetOpen = true; grpErr = ""; }
                        else { chatDrawer = 0; rpSheetOpen = true; rpErr = ""; }
                    });
                DrawPlusTile(new Rect(box.x + pad + (bw + gap) * 3f, by, bw, bh), "images", C(0.18f, 0.74f, 0.56f), "表情目录",
                    delegate { OpenStickersFolderInExplorer(); });
            }
        }

        private void RoomSendSticker(string stickerName)
        {
            if (roomBusy || string.IsNullOrEmpty(roomId) || string.IsNullOrEmpty(stickerName)) return;
            if (gcPick.Count == 0) { roomErr = "群里没有在线成员"; return; }
            GcLine l = new GcLine();
            l.who = RoomMe();
            l.mine = true;
            l.text = FormatSticker(stickerName);
            l.at = RoomNow();
            gcLines.Add(l);
            roomDrawer = 0;
            roomErr = "";
            roomToBottom = true;
            SaveGroupChat();
            GroupDef gm = GroupFind(roomId);
            if (gm != null && gm.mode == 2) return;
            TriggerOrQueueGroupReply(ChatMessagePromptText(l.text, true));
        }

        private void RoomSendImageFromFile(string srcPath)
        {
            if (string.IsNullOrEmpty(roomId) || string.IsNullOrEmpty(srcPath) || !File.Exists(srcPath)) return;
            try
            {
                string ext = Path.GetExtension(srcPath).ToLowerInvariant();
                if (ext != ".png" && ext != ".jpg" && ext != ".jpeg" && ext != ".gif") ext = ".png";
                string fn = "gimg_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + UnityEngine.Random.Range(100, 999) + ext;
                File.Copy(srcPath, Path.Combine(ChatImgDir(), fn), true);

                GcLine l = new GcLine();
                l.who = RoomMe();
                l.mine = true;
                l.text = FormatChatImage(fn);
                l.at = RoomNow();
                gcLines.Add(l);
                roomDrawer = 0;
                roomErr = "";
                roomToBottom = true;
                SaveGroupChat();
                GroupDef gm = GroupFind(roomId);
                if (gm != null && gm.mode == 2) return;
                if (!roomBusy && gcPick.Count > 0)
                    TriggerOrQueueGroupReply(ChatMessagePromptText(l.text, true));
            }
            catch (Exception e) { roomErr = "发图失败：" + e.Message; }
        }

        private void DrawPlusTile(Rect r, string iconOrGlyph, Color tint, string label, Action onClick)
        {
            ApFill(r, 12f, WxCardBg2());
            Rect icBox = new Rect(r.x + (r.width - 36f) * 0.5f, r.y + 12f, 36f, 36f);
            ApFill(icBox, 10f, new Color(tint.r, tint.g, tint.b, darkMode ? 0.22f : 0.14f));
            if (iconOrGlyph == "￥")
                GUI.Label(icBox, "￥", St(16, tint, TextAnchor.MiddleCenter, true));
            else
                IcDraw(new Rect(icBox.x + 9f, icBox.y + 9f, 18f, 18f), iconOrGlyph, tint);
            GUI.Label(new Rect(r.x, r.y + 52f, r.width, 18f), label, St(11, WxInk, TextAnchor.MiddleCenter, false));
            if (GUI.Button(r, GUIContent.none, GUIStyle.none) && onClick != null) onClick();
        }
    }
}
