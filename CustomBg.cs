// CustomBg.cs —— 自定义背景（手机界面 + 网易云）
//
// 用法：把图片放进 BepInEx\plugins\ParaAIChat.data\
//   bg.png        → 手机界面（所有页面）
//   bg-music.png  → 网易云专用；不放就共用 bg.png
// 支持 .png / .jpg / .jpeg。改图后半秒自动重新读取，不用重启游戏。
// 设置页可以开关、分别调手机/音乐的模糊度、调背景浓度；删掉图片或关掉开关就回到原来的纯色。
//
// 原理：图片先按"铺满"缩放到 192px 宽的小图 → 可分离盒式模糊 → 与主题底色按浓度混合
// → 裁出圆角。小图放大绘制 + 双线性过滤，所以拖滑杆时也很轻，不会卡游戏。

using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using BepInEx.Configuration;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        // ---------- 配置 ----------
        private ConfigEntry<bool> bgOnCfg;
        private ConfigEntry<float> bgPhoneBlurCfg, bgMusicBlurCfg, bgOpacityCfg;
        // 游戏内选图：日夜各记一套，值为数据文件夹里的文件名；空 = 默认
        private ConfigEntry<string> bgPhoneDayCfg, bgPhoneNightCfg, bgMusicDayCfg, bgMusicNightCfg;
        private bool bgInitDone = false;
        private bool bgEnabled = true;
        private float bgPhoneBlur = 0.45f, bgMusicBlur = 0.45f, bgOpacity = 0.50f;
        private string bgPhoneDayImg = "", bgPhoneNightImg = "", bgMusicDayImg = "", bgMusicNightImg = "";
        private bool bgIsDark = true;        // 手机壁纸偏暗 → 状态栏/图标名/Home 条用白墨
        private bool bgIsDarkMusic = true;   // 网易云那张单独记，两张图可能一亮一暗

        private void BgInit()
        {
            if (bgInitDone) return;
            bgInitDone = true;
            try { bgOnCfg = Config.Bind("Background", "Enabled", true, "启用自定义背景"); bgEnabled = bgOnCfg.Value; }
            catch (Exception e) { Logger.LogWarning("[AICHAT] bg cfg on: " + e.Message); }
            try { bgPhoneBlurCfg = Config.Bind("Background", "PhoneBlur", 0.45f, "手机界面背景模糊度 0-1"); bgPhoneBlur = Mathf.Clamp01(bgPhoneBlurCfg.Value); }
            catch (Exception e) { Logger.LogWarning("[AICHAT] bg cfg phone: " + e.Message); }
            try { bgMusicBlurCfg = Config.Bind("Background", "MusicBlur", 0.45f, "网易云背景模糊度 0-1"); bgMusicBlur = Mathf.Clamp01(bgMusicBlurCfg.Value); }
            catch (Exception e) { Logger.LogWarning("[AICHAT] bg cfg music: " + e.Message); }
            try { bgOpacityCfg = Config.Bind("Background", "Strength", 0.50f, "背景浓度 0-1"); bgOpacity = Mathf.Clamp01(bgOpacityCfg.Value); }
            catch (Exception e) { Logger.LogWarning("[AICHAT] bg cfg strength: " + e.Message); }
            try { bgPhoneDayCfg = Config.Bind("Background", "PhoneDayImage", "", "日间手机背景文件名"); bgPhoneDayImg = bgPhoneDayCfg.Value ?? ""; }
            catch (Exception e) { Logger.LogWarning("[AICHAT] bg cfg phone day: " + e.Message); }
            try { bgPhoneNightCfg = Config.Bind("Background", "PhoneNightImage", "", "夜间手机背景文件名"); bgPhoneNightImg = bgPhoneNightCfg.Value ?? ""; }
            catch (Exception e) { Logger.LogWarning("[AICHAT] bg cfg phone night: " + e.Message); }
            try { bgMusicDayCfg = Config.Bind("Background", "MusicDayImage", "", "日间音乐背景文件名，空=纯色"); bgMusicDayImg = bgMusicDayCfg.Value ?? ""; }
            catch (Exception e) { Logger.LogWarning("[AICHAT] bg cfg music day: " + e.Message); }
            try { bgMusicNightCfg = Config.Bind("Background", "MusicNightImage", "", "夜间音乐背景文件名，空=纯色"); bgMusicNightImg = bgMusicNightCfg.Value ?? ""; }
            catch (Exception e) { Logger.LogWarning("[AICHAT] bg cfg music night: " + e.Message); }
        }

        private void BgSave()
        {
            try
            {
                if (bgOnCfg != null) bgOnCfg.Value = bgEnabled;
                if (bgPhoneBlurCfg != null) bgPhoneBlurCfg.Value = bgPhoneBlur;
                if (bgMusicBlurCfg != null) bgMusicBlurCfg.Value = bgMusicBlur;
                if (bgOpacityCfg != null) bgOpacityCfg.Value = bgOpacity;
                if (bgPhoneDayCfg != null) bgPhoneDayCfg.Value = bgPhoneDayImg ?? "";
                if (bgPhoneNightCfg != null) bgPhoneNightCfg.Value = bgPhoneNightImg ?? "";
                if (bgMusicDayCfg != null) bgMusicDayCfg.Value = bgMusicDayImg ?? "";
                if (bgMusicNightCfg != null) bgMusicNightCfg.Value = bgMusicNightImg ?? "";
                Config.Save();
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] bg save: " + e.Message); }
        }

        // ---------- 游戏内换图 / 恢复默认 ----------

        private string BgPick(bool music)
        {
            return music ? (darkMode ? bgMusicNightImg : bgMusicDayImg)
                         : (darkMode ? bgPhoneNightImg : bgPhoneDayImg);
        }

        private void BgSetPick(bool music, string file)
        {
            // 选了图就顺手打开开关：以前选了但「启用」还是关的，界面毫无变化，
            // 看着就像"选图没生效"。
            bgEnabled = true;
            if (music) { if (darkMode) bgMusicNightImg = file ?? ""; else bgMusicDayImg = file ?? ""; }
            else { if (darkMode) bgPhoneNightImg = file ?? ""; else bgPhoneDayImg = file ?? ""; }
            BgSave();
            BgInvalidate();
        }

        private void BgResetAll()
        {
            bgPhoneDayImg = bgPhoneNightImg = bgMusicDayImg = bgMusicNightImg = "";
            bgEnabled = true;
            bgPhoneBlur = 0.45f; bgMusicBlur = 0.45f; bgOpacity = 0.50f;
            BgSave();
            BgInvalidate();
        }

        // ---------- 从电脑导入：打开系统文件夹 → 放图进去 → 自动生效 ----------
        // 不用系统选图对话框：Unity 的 Mono 与 comdlg32 的缓冲区不兼容，实测会写坏堆、
        // 让游戏在 ntdll.dll 里 0xc0000005 崩溃。改成跟角色头像一样的做法，且更省一步：
        // 检测到文件夹里出现新图片就自动应用，不用再回来点列表。
        // kind: 1 手机背景 / 2 音乐背景 / 3 角色头像
        private int importKind = 0;
        // 路径 → 「大小|修改时间」：新放进去、或把同名图覆盖掉，都能认出来
        private readonly Dictionary<string, string> importKnown = new Dictionary<string, string>();
        private string importPending = "", importMsg = "";
        private long importPendingSize = -1L;
        private float importNext = 0f, importDeadline = 0f, importMsgUntil = 0f;

        private void BeginImport(int kind)
        {
            string dir = (kind == 3) ? AvatarDir : DataRoot;
            try { if (!Directory.Exists(dir)) Directory.CreateDirectory(dir); } catch { }
            importKnown.Clear();
            try
            {
                string[] fs = Directory.GetFiles(dir);
                for (int i = 0; i < fs.Length; i++)
                    importKnown[fs[i].ToLowerInvariant()] = ImportSig(fs[i]);
            }
            catch { }
            importKind = kind;
            importPending = ""; importPendingSize = -1L; importMsg = "";
            importNext = Time.realtimeSinceStartup + 0.5f;
            importDeadline = Time.realtimeSinceStartup + 300f;
            chatErr = "文件夹已打开 · 把图片放进去就会自动用上";
            try { System.Diagnostics.Process.Start("explorer.exe", dir); }
            catch (Exception e) { Logger.LogWarning("[AICHAT] open folder: " + e.Message); }
        }

        private static string ImportSig(string p)
        {
            try
            {
                FileInfo fi = new FileInfo(p);
                return fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
            }
            catch { return ""; }
        }

        private string ImportHint()
        {
            if (importKind > 0) return "文件夹已打开 · 把图片放进去就会自动用上";
            if (!string.IsNullOrEmpty(importMsg) && Time.realtimeSinceStartup < importMsgUntil)
                return importMsg;
            return "点「浏览…」用系统窗口直接挑图；「游戏内浏览」是备选";
        }

        // 每帧在 Update 里跑；文件复制完（大小连续两次不变）才应用，避免读到大图的一半
        private void TickImport()
        {
            if (importKind == 0) return;
            float now = Time.realtimeSinceStartup;
            if (now > importDeadline) { importKind = 0; importPending = ""; return; }
            if (now < importNext) return;
            importNext = now + 0.5f;

            string dir = (importKind == 3) ? AvatarDir : DataRoot;
            string[] fs;
            try { fs = Directory.GetFiles(dir); } catch { return; }

            string cand = "";
            long candSize = 0L;
            for (int i = 0; i < fs.Length; i++)
            {
                string low = fs[i].ToLowerInvariant();
                string sig = ImportSig(fs[i]);
                string prev;
                if (importKnown.TryGetValue(low, out prev) && prev == sig) continue;
                importKnown[low] = sig;
                if (!string.IsNullOrEmpty(cand)) continue;

                string name = Path.GetFileName(fs[i]);
                // 登录二维码、头像缓存等内部资源不算「用户放进去的图」
                if (name.StartsWith("ncm_", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.IndexOf(".bak", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                string ext = Path.GetExtension(fs[i]).ToLowerInvariant();
                if (ext != ".png" && ext != ".jpg" && ext != ".jpeg" && ext != ".bmp") continue;
                try { candSize = new FileInfo(fs[i]).Length; } catch { candSize = 0L; }
                cand = fs[i];
            }
            if (string.IsNullOrEmpty(cand))
            {
                importPending = ""; importPendingSize = -1L;
                return;
            }
            if (candSize <= 0L
                || !string.Equals(importPending, cand, StringComparison.OrdinalIgnoreCase)
                || importPendingSize != candSize)
            {
                importPending = cand; importPendingSize = candSize;
                // 下一轮还要再看它一眼做「大小稳定」确认，别让「已见过」把它跳过
                importKnown.Remove(cand.ToLowerInvariant());
                return;   // 等下一轮确认文件写完
            }

            int kind = importKind;
            importKind = 0; importPending = ""; importPendingSize = -1L;
            ApplyImported(kind, cand);
        }

        private void ApplyImported(int kind, string file)
        {
            bgPickOpen = false;
            if (kind == 3) { ImportAvatarFrom(file); return; }
            if (kind == 4) { CoverSetFile(file); return; }   // 朋友圈封面
            BgSetPick(kind == 2, Path.GetFileName(file));
            bgPickFiles = BgCandidates();
            importMsg = "已导入 " + Path.GetFileName(file);
            importMsgUntil = Time.realtimeSinceStartup + 10f;
            chatErr = "";
            Logger.LogInfo("[AICHAT] bg imported -> " + Path.GetFileName(file));
        }

        // 换图/重置后立刻生效：丢掉所有缓存贴图，下一帧按新文件重建
        private void BgInvalidate()
        {
            try
            {
                foreach (var kv in bgTex) if (kv.Value != null) Destroy(kv.Value);
                bgTex.Clear(); bgKeys.Clear();
            }
            catch { }
            bgWallPhone = null; bgWallMusic = null;
            bgChecked = false; bgLastBuild = -1f;
        }

        // 数据文件夹里能直接选用的图片，排除登录二维码/头像等内部资源
        private List<string> BgCandidates()
        {
            List<string> l = new List<string>();
            try
            {
                string[] fs = Directory.GetFiles(DataRoot, "*.*");
                Array.Sort(fs, delegate (string a, string b)
                { return string.Compare(Path.GetFileName(a), Path.GetFileName(b), true); });
                for (int i = 0; i < fs.Length && l.Count < 16; i++)
                {
                    string e = Path.GetExtension(fs[i]).ToLowerInvariant();
                    if (e != ".png" && e != ".jpg" && e != ".jpeg") continue;
                    string n = Path.GetFileName(fs[i]);
                    if (n.StartsWith("ncm_", StringComparison.OrdinalIgnoreCase)) continue;
                    if (n.IndexOf(".bak", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    l.Add(n);
                }
            }
            catch { }
            return l;
        }

        private string BgShort(string s)
        {
            if (string.IsNullOrEmpty(s)) return "默认";
            return s.Length > 20 ? s.Substring(0, 18) + "…" : s;
        }

        // ---------- 找文件（每 0.5 秒查一次，改图自动生效） ----------
        private string bgPhonePath = "", bgMusicPath = "";
        private long bgPhoneTicks = 0, bgMusicTicks = 0;
        private float bgLastCheck = -1f;
        private bool bgChecked = false;
        private bool bgLastDark = true;       // 切日夜时立刻重查文件，不等 0.5 秒
        private string bgMusicNightPath = ""; // 播放页恒为纯色，保留字段兼容旧调用
        private long bgMusicNightTicks = 0;

        private string BgFind(string stem)
        {
            string[] exts = { ".png", ".jpg", ".jpeg" };
            for (int i = 0; i < exts.Length; i++)
            {
                string p = Path.Combine(DataRoot, stem + exts[i]);
                try { if (File.Exists(p)) return p; } catch { }
            }
            return "";
        }

        private long BgTicks(string p)
        {
            if (string.IsNullOrEmpty(p)) return 0;
            try { return File.GetLastWriteTimeUtc(p).Ticks; } catch { return 0; }
        }

        private void BgTick()
        {
            float now = Time.realtimeSinceStartup;
            if (bgChecked && now - bgLastCheck < 0.5f && bgLastDark == darkMode) return;
            bgLastCheck = now;
            bgChecked = true;
            bgLastDark = darkMode;

            string sk = darkMode ? "-dark" : "-light";

            // 手机：游戏里选的图优先；没选就沿用 bg-light/bg-dark/bg.png 这套老命名。
            // 旧文件名照常能用，不用改任何已有配置。
            string pp = BgPick(false);
            bgPhonePath = "";
            if (!string.IsNullOrEmpty(pp))
            {
                string full = Path.Combine(DataRoot, pp);
                if (File.Exists(full)) bgPhonePath = full;
            }
            if (string.IsNullOrEmpty(bgPhonePath))
            {
                string p = BgFind("bg" + sk);
                bgPhonePath = string.IsNullOrEmpty(p) ? BgFind("bg") : p;
            }

            // 音乐：默认纯色（空路径）。只有在游戏内显式选了图才铺，
            // 这样日间、夜间都是干净的纯色底，文字永远读得清。
            string mp = BgPick(true);
            bgMusicPath = "";
            if (!string.IsNullOrEmpty(mp))
            {
                string full = Path.Combine(DataRoot, mp);
                if (File.Exists(full)) bgMusicPath = full;
            }

            // 播放页是固定深色 + 白字，永远纯色，不跟着图片走。
            bgMusicNightPath = "";
            bgMusicNightTicks = 0;

            bgPhoneTicks = BgTicks(bgPhonePath);
            bgMusicTicks = BgTicks(bgMusicPath);
        }

        // ---------- 生成贴图：缩放 → 模糊 → 与底色混合 → 裁圆角 ----------
        private readonly Dictionary<string, Texture2D> bgTex = new Dictionary<string, Texture2D>();
        private readonly Dictionary<string, string> bgKeys = new Dictionary<string, string>();
        private float bgLastBuild = -1f;

        private Texture2D BgGet(string tag, string path, long ticks, float blur, float strength,
            Color baseCol, float rw, float rh, float liftTo)
        {
            if (string.IsNullOrEmpty(path)) return null;
            int w = 192;
            int h = Mathf.Clamp(Mathf.RoundToInt(w * rh / Mathf.Max(1f, rw)), 64, 640);
            string key = path + "|" + ticks + "|" + blur.ToString("F2") + "|" + strength.ToString("F2")
                + "|" + baseCol.ToString() + "|" + liftTo.ToString("F2") + "|" + w + "x" + h;

            Texture2D cached = null;
            bgTex.TryGetValue(tag, out cached);
            string oldKey = "";
            bgKeys.TryGetValue(tag, out oldKey);
            if (cached != null && oldKey == key) return cached;

            float now = Time.realtimeSinceStartup;
            if (now - bgLastBuild < 0.08f) return cached;   // 拖滑杆时别每帧重算
            bgLastBuild = now;

            Texture2D made = BgBuild(tag, path, blur, strength, baseCol, w, h, liftTo);
            if (made == null) return cached;
            if (cached != null) Destroy(cached);
            bgTex[tag] = made;
            bgKeys[tag] = key;
            return made;
        }

        // liftTo > 0：日间音乐用的「自动提亮上限」。按原图亮度决定实际提亮量，
        // 本来就是浅图一点不动，暗图才抬成雾面，深墨字才压得住。
        private Texture2D BgBuild(string tag, string path, float blur, float strength, Color baseCol,
            int w, int h, float liftTo)
        {
            Texture2D raw = null;
            try
            {
                raw = HiLoadPng(path);
                if (raw == null) return null;
                int sw = raw.width, sh = raw.height;
                if (sw < 2 || sh < 2) { Destroy(raw); return null; }
                Color32[] src = raw.GetPixels32();
                Color32[] dst = new Color32[w * h];

                // cover：保持比例铺满，居中裁掉多出来的边
                float scale = Mathf.Max((float)w / sw, (float)h / sh);
                float cropW = w / scale, cropH = h / scale;
                float ox = (sw - cropW) * 0.5f, oy = (sh - cropH) * 0.5f;
                for (int y = 0; y < h; y++)
                {
                    int sy = Mathf.Clamp((int)(oy + y / scale), 0, sh - 1);
                    int row = sy * sw;
                    for (int x = 0; x < w; x++)
                    {
                        int sx = Mathf.Clamp((int)(ox + x / scale), 0, sw - 1);
                        dst[y * w + x] = src[row + sx];
                    }
                }
                Destroy(raw);
                raw = null;

                float lift = 0f;
                if (liftTo > 0f)
                {
                    long rl = 0; int rn = 0;
                    for (int i = 0; i < dst.Length; i += 7)
                    {
                        Color32 c0 = dst[i];
                        rl += (c0.r * 299 + c0.g * 587 + c0.b * 114) / 1000; rn++;
                    }
                    float rawLum = (float)rl / Mathf.Max(1, rn);
                    if (rawLum < 150f) lift = liftTo * (1f - rawLum / 150f);
                }

                int rad = Mathf.RoundToInt(blur * 9f);
                if (rad > 0)
                {
                    dst = BgBoxBlur(dst, w, h, rad);
                    dst = BgBoxBlur(dst, w, h, rad);
                }

                if (lift > 0f)
                {
                    for (int i = 0; i < dst.Length; i++)
                    {
                        Color32 c = dst[i];
                        dst[i] = new Color32(
                            (byte)Mathf.Clamp(c.r * (1f - lift) + 255f * lift, 0f, 255f),
                            (byte)Mathf.Clamp(c.g * (1f - lift) + 255f * lift, 0f, 255f),
                            (byte)Mathf.Clamp(c.b * (1f - lift) + 255f * lift, 0f, 255f), 255);
                    }
                }

                Texture2D t = new Texture2D(w, h, TextureFormat.ARGB32, false);
                t.wrapMode = TextureWrapMode.Clamp;
                t.filterMode = FilterMode.Bilinear;
                Color32[] px = new Color32[w * h];
                float rr = Mathf.Max(2f, RADIUS * w / PW);   // 圆角按逻辑尺寸等比换算
                float br = baseCol.r * 255f, bgc = baseCol.g * 255f, bb = baseCol.b * 255f;
                long lum = 0; int samples = 0;
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        float a = SqCornerAlpha(x, y, w, h, rr);
                        Color32 c = dst[y * w + x];
                        byte R = (byte)Mathf.Clamp(Mathf.Lerp(br, c.r, strength), 0f, 255f);
                        byte G = (byte)Mathf.Clamp(Mathf.Lerp(bgc, c.g, strength), 0f, 255f);
                        byte B = (byte)Mathf.Clamp(Mathf.Lerp(bb, c.b, strength), 0f, 255f);
                        px[y * w + x] = new Color32(R, G, B, (byte)(a * 255f));
                        // 按「最终显示出来的颜色」判断深浅，而不是原图：
                        // 日间提亮后状态栏/Home 条才会改用黑墨，不会白字压浅底。
                        if (((x + y) % 7) == 0) { lum += (R * 299 + G * 587 + B * 114) / 1000; samples++; }
                    }
                bool dark = (lum / Mathf.Max(1, samples)) < 118;
                if (tag == "phone") bgIsDark = dark;
                else if (tag == "music") bgIsDarkMusic = dark;   // player 有自己的深色底，不覆盖
                Logger.LogInfo("[BG] " + tag + " finalLum<118 ? dark=" + dark
                    + " (phoneDark=" + bgIsDark + " musicDark=" + bgIsDarkMusic + ")");
                t.SetPixels32(px);
                t.Apply(false, false);
                return t;
            }
            catch (Exception e)
            {
                try { if (raw != null) Destroy(raw); } catch { }
                Logger.LogWarning("[AICHAT] bg build: " + e.Message);
                return null;
            }
        }

        // 可分离盒式模糊：水平 + 垂直各一遍，O(w*h)；跑两遍近似高斯
        private Color32[] BgBoxBlur(Color32[] a, int w, int h, int r)
        {
            int win = r * 2 + 1;
            Color32[] tmp = new Color32[w * h];
            for (int y = 0; y < h; y++)
            {
                int sr = 0, sg = 0, sb = 0;
                int row = y * w;
                for (int k = -r; k <= r; k++)
                {
                    Color32 c = a[row + Mathf.Clamp(k, 0, w - 1)];
                    sr += c.r; sg += c.g; sb += c.b;
                }
                for (int x = 0; x < w; x++)
                {
                    tmp[row + x] = new Color32((byte)(sr / win), (byte)(sg / win), (byte)(sb / win), 255);
                    Color32 ca = a[row + Mathf.Clamp(x + r + 1, 0, w - 1)];
                    Color32 cr = a[row + Mathf.Clamp(x - r, 0, w - 1)];
                    sr += ca.r - cr.r; sg += ca.g - cr.g; sb += ca.b - cr.b;
                }
            }
            Color32[] outp = new Color32[w * h];
            for (int x = 0; x < w; x++)
            {
                int sr = 0, sg = 0, sb = 0;
                for (int k = -r; k <= r; k++)
                {
                    Color32 c = tmp[Mathf.Clamp(k, 0, h - 1) * w + x];
                    sr += c.r; sg += c.g; sb += c.b;
                }
                for (int y = 0; y < h; y++)
                {
                    outp[y * w + x] = new Color32((byte)(sr / win), (byte)(sg / win), (byte)(sb / win), 255);
                    Color32 ca = tmp[Mathf.Clamp(y + r + 1, 0, h - 1) * w + x];
                    Color32 cr = tmp[Mathf.Clamp(y - r, 0, h - 1) * w + x];
                    sr += ca.r - cr.r; sg += ca.g - cr.g; sb += ca.b - cr.b;
                }
            }
            return outp;
        }

        // ---------- 绘制 ----------
        private void DrawPhoneBackground(Rect r) { DrawPhoneBackground(r, page == 0 || page == 9); }

        // allow：这次允许画壁纸吗。转场时旧页/新页是"某一页"而不是"当前页"，
        // 所以要由调用方按那一页的身份来决定，不能只看全局 page。
        private void DrawPhoneBackground(Rect r, bool allow)
        {
            BgInit(); BgTick();
            // 壁纸只铺主屏和设置页（设置页要能预览刚调的模糊/浓度）；
            // 其余内页回到系统底色，跟 iOS 的「内容层不用玻璃」一致。
            // 音乐页有自己的 DrawMusicBackground，不受这里影响。
            if (!allow) return;
            if (!bgEnabled || string.IsNullOrEmpty(bgPhonePath)) { bgWallPhone = null; return; }
            Texture2D t = BgGet("phone", bgPhonePath, bgPhoneTicks, bgPhoneBlur, bgOpacity,
                th.Panel, r.width, r.height, 0f);
            if (t == null) { bgWallPhone = null; return; }
            bgWallPhone = t;   // 给 Dock 的毛玻璃采样用
            Color o = GUI.color;
            GUI.color = Color.white;
            GUI.DrawTexture(r, t);
            GUI.color = o;
        }

        // 返回 true 表示已经画了自定义背景，调用方就不用再画纯色
        private bool DrawMusicBackground(Rect r, Color baseCol, string tag)
        {
            // 播放页固定深色 + 白字，永远纯色，调用方会画 NsPlayerFlat 圆角底。
            // 这样日/夜都不会出现「白字压浅图」或「深图陪纯色」的割裂。
            if (tag == "player") return false;
            BgInit(); BgTick();
            if (!bgEnabled || string.IsNullOrEmpty(bgMusicPath))
            { bgWallMusic = null; return false; }
            // 日间选了图就自动抬亮成雾面，深墨字才读得清；夜间保留原图
            float liftTo = darkMode ? 0f : 0.72f;
            Texture2D t = BgGet(tag, bgMusicPath, bgMusicTicks, bgMusicBlur, bgOpacity,
                baseCol, r.width, r.height, liftTo);
            if (t == null) { bgWallMusic = null; return false; }
            bgWallMusic = t;   // 给 tab bar 的毛玻璃采样用
            Color o = GUI.color;
            GUI.color = Color.white;
            GUI.DrawTexture(r, t);
            GUI.color = o;
            return true;
        }

        // ---------- 设置页 ----------
        private GUIStyle bgSliderStyle, bgThumbStyle;
        private Texture2D bgClearTex;

        private float BgSlider(Rect r, string label, float v)
        {
            if (bgThumbStyle == null)
            {
                bgSliderStyle = new GUIStyle();
                bgSliderStyle.fixedHeight = 18f;
                // Unity 自带把手在数值较大时会被裁掉，改成透明 + 自己画圆点
                bgClearTex = new Texture2D(1, 1, TextureFormat.ARGB32, false);
                bgClearTex.SetPixel(0, 0, new Color(0f, 0f, 0f, 0f));
                bgClearTex.Apply(false, false);
                bgThumbStyle = new GUIStyle();
                bgThumbStyle.normal.background = bgClearTex;
                bgThumbStyle.fixedWidth = 14f;
                bgThumbStyle.fixedHeight = 14f;
            }
            float tx = r.x + 76f;
            float tw = r.width - 76f - 42f;
            float nv = Mathf.Clamp01(GUI.HorizontalSlider(
                new Rect(tx - 7f, r.y + 2f, tw + 14f, 18f), v, 0f, 1f, bgSliderStyle, bgThumbStyle));

            Color o = GUI.color;
            GUI.color = new Color(0.50f, 0.53f, 0.58f, 0.38f);
            GUI.DrawTexture(new Rect(tx, r.y + 9f, tw, 4f), Texture2D.whiteTexture);
            GUI.color = th.Accent;
            GUI.DrawTexture(new Rect(tx, r.y + 9f, tw * nv, 4f), Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(tx + tw * nv - 7f, r.y + 4f, 14f, 14f),
                (tAvatar != null) ? tAvatar : Texture2D.whiteTexture);
            GUI.color = o;

            GUI.Label(new Rect(r.x, r.y, 72f, 22f), label, sBody);
            GUI.Label(new Rect(r.x + r.width - 38f, r.y, 38f, 22f),
                Mathf.RoundToInt(nv * 100f) + "%", sSubCenter);
            return nv;
        }

        private string BgStatusLine()
        {
            if (!bgEnabled) return "已关闭 · 全部纯色";
            string p = BgPick(false), m = BgPick(true);
            string ps = string.IsNullOrEmpty(p) ? "默认" : BgShort(p);
            string ms = string.IsNullOrEmpty(m) ? "纯色" : BgShort(m);
            return (darkMode ? "夜间 · " : "日间 · ") + "手机 " + ps + " / 音乐 " + ms;
        }

        // 设置页两行「手机背景 / 音乐背景」右侧显示的名字
        private string BgPickLabel(bool music)
        {
            string s = BgPick(music);
            if (!string.IsNullOrEmpty(s)) return BgShort(s);
            return music ? "纯色" : "默认壁纸";
        }

        private float DrawBgSettings(float px, float y, float pw)
        {
            BgInit(); BgTick();
            float cardH = 178f;
            GUI.DrawTexture(new Rect(px, y, pw, cardH), tCard);
            GUI.Label(new Rect(px + 14f, y + 9f, 150f, 24f), "自定义背景", sBody);
            ApSwitch(new Rect(px + pw - 62f, y + 8f, 46f, 28f), bgEnabled,
                delegate (bool on) { bgEnabled = on; BgSave(); }, "cbg_on");

            float sy = y + 44f;
            float v = BgSlider(new Rect(px + 14f, sy, pw - 28f, 26f), "手机模糊", bgPhoneBlur);
            if (Mathf.Abs(v - bgPhoneBlur) > 0.001f) { bgPhoneBlur = v; BgSave(); }
            sy += 30f;
            v = BgSlider(new Rect(px + 14f, sy, pw - 28f, 26f), "音乐模糊", bgMusicBlur);
            if (Mathf.Abs(v - bgMusicBlur) > 0.001f) { bgMusicBlur = v; BgSave(); }
            sy += 30f;
            v = BgSlider(new Rect(px + 14f, sy, pw - 28f, 26f), "背景浓度", bgOpacity);
            if (Mathf.Abs(v - bgOpacity) > 0.001f) { bgOpacity = v; BgSave(); }

            GUI.Label(new Rect(px + 14f, y + 138f, pw - 28f, 18f), BgStatusLine(), sSub);
            GUI.Label(new Rect(px + 14f, y + 156f, pw - 28f, 18f),
                "改图后半秒自动生效 · 下方按钮可打开文件夹", sSub);
            return cardH;
        }
    }
}
