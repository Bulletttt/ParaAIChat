// BgBrowse.cs —— 游戏内文件浏览：不弹系统对话框，直接在面板里翻本地文件夹选图。
// 点图片 → 复制进数据文件夹 → 按当前日夜主题立刻用上。
// 只做读目录 + 复制，不碰游戏 UI 预制体，所以没有 native / prefab 那种风险。
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        private string browseDir = "";
        private string browseErr = "";
        private Vector2 browseScroll = Vector2.zero;
        private readonly List<string> browseDirs = new List<string>();
        private readonly List<string> browseImgs = new List<string>();

        // 0 桌面 / 1 下载 / 2 图片 / 3 数据文件夹
        private string BrowPath(int which)
        {
            try
            {
                switch (which)
                {
                    case 0:
                        return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                    case 1:
                    {
                        string up = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                        string dl = Path.Combine(up, "Downloads");
                        return Directory.Exists(dl) ? dl : up;
                    }
                    case 2:
                        return Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                    default:
                        return DataRoot;
                }
            }
            catch { return DataRoot; }
        }

        private void BrowseLoad(string dir)
        {
            browseErr = "";
            browseScroll = Vector2.zero;
            DisposeThumbs();          // 换目录才清缓存；滚动中绝不销毁正在显示的缩略图
            if (string.IsNullOrEmpty(dir)) dir = DataRoot;
            browseDir = dir;
            browseDirs.Clear();
            browseImgs.Clear();

            if (!Directory.Exists(dir)) { browseErr = "这个文件夹不存在"; return; }

            try
            {
                string[] ds = Directory.GetDirectories(dir);
                Array.Sort(ds, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < ds.Length && browseDirs.Count < 60; i++)
                {
                    string n = Path.GetFileName(ds[i]);
                    if (string.IsNullOrEmpty(n)) continue;
                    if (n.StartsWith("$", StringComparison.Ordinal)) continue;   // $RECYCLE.BIN 之类
                    if (n.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)) continue;
                    browseDirs.Add(ds[i]);
                }
            }
            catch (Exception e) { browseErr = "读子文件夹失败：" + e.Message; }

            try
            {
                string[] fs = Directory.GetFiles(dir, "*.*");
                Array.Sort(fs, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < fs.Length && browseImgs.Count < 200; i++)
                {
                    string n = Path.GetFileName(fs[i]);
                    // 登录二维码、网易云头像缓存、旧备份这些内部资源不该出现在选图列表里
                    if (n.StartsWith("ncm_", StringComparison.OrdinalIgnoreCase)) continue;
                    if (n.IndexOf(".bak", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    string e = Path.GetExtension(fs[i]).ToLowerInvariant();
                    if (e != ".png" && e != ".jpg" && e != ".jpeg" && e != ".bmp") continue;
                    browseImgs.Add(fs[i]);
                }
            }
            catch (Exception e) { browseErr = "读文件失败：" + e.Message; }
        }

        private string BrowseParent()
        {
            try
            {
                DirectoryInfo d = new DirectoryInfo(browseDir);
                return d.Parent != null ? d.Parent.FullName : "";
            }
            catch { return ""; }
        }

        // 只显示末尾两段，太长的路径前面用省略号，避免一行挤爆
        private string BrowseCrumb()
        {
            string p = browseDir;
            if (string.IsNullOrEmpty(p)) return "";
            try
            {
                string root = Path.GetPathRoot(p);
                string rest = p.Substring(root.Length).TrimEnd('\\');
                if (string.IsNullOrEmpty(rest)) return root;
                string[] parts = rest.Split('\\');
                if (parts.Length <= 2) return p;
                return root + "…\\" + parts[parts.Length - 2] + "\\" + parts[parts.Length - 1];
            }
            catch { return p; }
        }

        private static string BrowseSize(string path)
        {
            try
            {
                long b = new FileInfo(path).Length;
                if (b < 1024) return b + " B";
                if (b < 1024 * 1024) return (b / 1024) + " KB";
                return (b / (1024f * 1024f)).ToString("0.0") + " MB";
            }
            catch { return ""; }
        }

        private void BrowsePick(string path)
        {
            try
            {
                string dir = DataRoot;
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

                string name = Path.GetFileName(path);
                string dst = Path.Combine(dir, name);
                bool same = false;
                try
                {
                    same = string.Equals(Path.GetFullPath(path), Path.GetFullPath(dst),
                                         StringComparison.OrdinalIgnoreCase);
                }
                catch { }
                if (!same)
                {
                    string stem = SafeName(Path.GetFileNameWithoutExtension(name));
                    string ext = Path.GetExtension(name).ToLowerInvariant();
                    if (ext != ".png" && ext != ".jpg" && ext != ".jpeg" && ext != ".bmp") ext = ".png";
                    int n = 2;
                    while (File.Exists(dst)) dst = Path.Combine(dir, stem + "_" + (n++) + ext);
                    File.Copy(path, dst, false);
                }

                BgSetPick(bgPickMusic, Path.GetFileName(dst));
                bgPickFiles = BgCandidates();
                bgPickOpen = false;
                importMsg = "已用上 " + Path.GetFileName(dst);
                importMsgUntil = Time.realtimeSinceStartup + 10f;
                chatErr = "";
                Logger.LogInfo("[AICHAT] browse pick -> " + Path.GetFileName(dst));
            }
            catch (Exception e)
            {
                chatErr = "导入失败: " + e.Message;
                DiagErr("背景", chatErr);
                Logger.LogWarning("[AICHAT] browse pick: " + e.Message);
            }
        }

        private void BrowShortcut(Rect r, string label, int which)
        {
            string target = BrowPath(which);
            bool on = !string.IsNullOrEmpty(target)
                && string.Equals(browseDir, target, StringComparison.OrdinalIgnoreCase);
            ApFill(r, 8f, on ? WxAcc : WxCard);
            GUI.Label(r, label, on ? apSegOn : apSegOff);
            if (GUI.Button(r, GUIContent.none, GUIStyle.none) && !string.IsNullOrEmpty(target))
                BrowseLoad(target);
        }

        // 从「选择…」进来：默认停在图片文件夹，翻不到再切上面的快捷按钮
        private void OpenBgBrowse()
        {
            bgPickOpen = true;
            browseScroll = Vector2.zero;
            bgPickFiles = BgCandidates();
            string start = browseDir;
            if (string.IsNullOrEmpty(start) || !Directory.Exists(start)) start = BrowPath(2);
            if (string.IsNullOrEmpty(start) || !Directory.Exists(start)) start = DataRoot;
            BrowseLoad(start);
            Logger.LogInfo("[AICHAT] bg browse open -> " + start);
        }

        // ================= 缩略图 =================
        // 关键：解码 / 缩放绝不能在 OnGUI 里做。
        // 以前在绘制过程中用 Graphics.Blit + ReadPixels 切 RenderTexture.active，
        // 会打断 IMGUI 正在攒的绘制批次 —— 后面的行、按钮、状态栏可能整帧画不出来。
        // 滚动时每行新图都要加载一次，于是"整台手机一直在闪"，跟滚轮还是拖动无关。
        // 现在：OnGUI 只查表 + 排队（画稳定占位），Update 里每帧解 2 张，
        // 并且改成纯 CPU 双线性缩放，完全不碰 RenderTexture / render target。
        private readonly Dictionary<string, Texture2D> browThumbCache = new Dictionary<string, Texture2D>();
        private readonly HashSet<string> browThumbQueued = new HashSet<string>();
        private readonly Queue<string> browThumbQueue = new Queue<string>();

        // OnGUI 用：命中就画，还没好就排队并画占位（占位是固定的，不会闪）
        private Texture2D BrowThumb(string path)
        {
            Texture2D got;
            if (browThumbCache.TryGetValue(path, out got)) return got;   // 可能是 null（读失败）
            if (browThumbQueued.Add(path)) browThumbQueue.Enqueue(path);
            return null;
        }

        // Update 用：一帧最多解 2 张，滚动再快也不会卡主线程
        private void TickThumbs()
        {
            if (!bgPickOpen || browThumbQueue.Count == 0) return;
            int budget = 2;
            while (budget > 0 && browThumbQueue.Count > 0)
            {
                string path = browThumbQueue.Dequeue();
                browThumbQueued.Remove(path);
                if (browThumbCache.ContainsKey(path)) continue;
                budget--;
                browThumbCache[path] = MakeThumb(path);
            }
        }

        // 纯 CPU：读图 → 按长边双线性缩到 128，保持比例。不建 RenderTexture、不切 active target。
        private Texture2D MakeThumb(string path)
        {
            Texture2D big = null;
            try
            {
                byte[] raw = File.ReadAllBytes(path);
                big = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!UnityEngine.ImageConversion.LoadImage(big, raw)) return null;

                int bw = big.width, bh = big.height;
                if (bw < 1 || bh < 1) return null;
                float k = Mathf.Min(128f / bw, 128f / bh);
                int tw = Mathf.Max(1, Mathf.RoundToInt(bw * k));
                int th = Mathf.Max(1, Mathf.RoundToInt(bh * k));

                Color32[] src = big.GetPixels32();
                Color32[] dst = new Color32[tw * th];
                for (int y = 0; y < th; y++)
                {
                    float fy = (y + 0.5f) * bh / th - 0.5f;
                    int y0 = Mathf.Clamp(Mathf.FloorToInt(fy), 0, bh - 1);
                    int y1 = Mathf.Min(y0 + 1, bh - 1);
                    float wy = Mathf.Clamp01(fy - y0);
                    for (int x = 0; x < tw; x++)
                    {
                        float fx = (x + 0.5f) * bw / tw - 0.5f;
                        int x0 = Mathf.Clamp(Mathf.FloorToInt(fx), 0, bw - 1);
                        int x1 = Mathf.Min(x0 + 1, bw - 1);
                        float wx = Mathf.Clamp01(fx - x0);
                        Color32 a = src[y0 * bw + x0], b = src[y0 * bw + x1];
                        Color32 c = src[y1 * bw + x0], d = src[y1 * bw + x1];
                        dst[y * tw + x] = new Color32(
                            (byte)Mathf.Lerp(Mathf.Lerp(a.r, b.r, wx), Mathf.Lerp(c.r, d.r, wx), wy),
                            (byte)Mathf.Lerp(Mathf.Lerp(a.g, b.g, wx), Mathf.Lerp(c.g, d.g, wx), wy),
                            (byte)Mathf.Lerp(Mathf.Lerp(a.b, b.b, wx), Mathf.Lerp(c.b, d.b, wx), wy),
                            (byte)Mathf.Lerp(Mathf.Lerp(a.a, b.a, wx), Mathf.Lerp(c.a, d.a, wx), wy));
                    }
                }

                Texture2D small = new Texture2D(tw, th, TextureFormat.RGBA32, false);
                small.SetPixels32(dst);
                small.Apply();
                small.wrapMode = TextureWrapMode.Clamp;
                small.filterMode = FilterMode.Bilinear;
                return small;
            }
            catch (Exception e)
            {
                Logger.LogWarning("[AICHAT] thumb: " + e.Message);
                return null;
            }
            finally
            {
                if (big != null) Destroy(big);
            }
        }

        // 换目录时清一次：换目录本来整页就刷新，不会造成滚动中缩略图突然全灭
        private void DisposeThumbs()
        {
            foreach (KeyValuePair<string, Texture2D> kv in browThumbCache)
                if (kv.Value != null) Destroy(kv.Value);
            browThumbCache.Clear();
            browThumbQueue.Clear();
            browThumbQueued.Clear();
        }

        private void DrawBgBrowse(float top)
        {
            ApBg();
            BuildAppUi();
            if (string.IsNullOrEmpty(browseDir)) BrowseLoad(DataRoot);

            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            float y = top + 6f;

            ApBack(y, "选择背景", (darkMode ? "夜间" : "日间") + " · 点图片直接用上",
                   delegate { bgPickOpen = false; });
            y += 56f;

            ApSeg(new Rect(px, y, pw, 28f), new string[] { "手机背景", "音乐背景" },
                  bgPickMusic ? 1 : 0,
                  delegate (int i) { bgPickMusic = (i == 1); browseScroll = Vector2.zero; });
            y += 34f;

            float qw = (pw - 18f) / 4f;
            BrowShortcut(new Rect(px, y, qw, 28f), "桌面", 0);
            BrowShortcut(new Rect(px + qw + 6f, y, qw, 28f), "下载", 1);
            BrowShortcut(new Rect(px + (qw + 6f) * 2f, y, qw, 28f), "图片", 2);
            BrowShortcut(new Rect(px + (qw + 6f) * 3f, y, qw, 28f), "数据", 3);
            y += 34f;

            GUI.Label(new Rect(px, y, pw - 46f, 18f), BrowseCrumb(), apSub);
            string up = BrowseParent();
            if (!string.IsNullOrEmpty(up))
            {
                Rect ub = new Rect(px + pw - 36f, y - 3f, 34f, 22f);
                ApFill(ub, 8f, WxCard);
                IcDraw(new Rect(ub.x + 8f, ub.y + 3f, 16f, 16f), "arrow-left", WxSub);
                if (GUI.Button(ub, GUIContent.none, GUIStyle.none)) BrowseLoad(up);
            }
            y += 24f;

            float listH = H - (y - PanelRect.y) - 46f;
            if (listH < 120f) listH = 120f;
            Rect view = new Rect(px, y, pw, listH);

            const float rowH = 68f;
            int total = browseDirs.Count + browseImgs.Count;
            float contentH = (total + 1) * rowH + 8f;   // +1 是顶部的「默认」行

            if (!string.IsNullOrEmpty(browseErr))
                GUI.Label(new Rect(px, y + 2f, pw, 18f), browseErr, apGroup);

            // 缩略图不在绘制流程里生成，只在 Update 的 TickThumbs 里排队解码

            browseScroll = DragScroll("bgbrowse", view, browseScroll, Mathf.Max(contentH, listH));
            browseScroll = GUI.BeginScrollView(view, browseScroll,
                new Rect(0, 0, pw - 10f, Mathf.Max(contentH, listH)),
                false, false, GUIStyle.none, GUIStyle.none);

            // 屏幕外的行不画、也不去读图
            int visFrom = Mathf.FloorToInt((browseScroll.y - 4f) / rowH) - 1;
            int visTo = Mathf.CeilToInt((browseScroll.y + listH - 4f) / rowH) + 1;

            // 第一行：回到默认（手机=跟随主题壁纸 / 音乐=纯色）
            bool isDef = string.IsNullOrEmpty(BgPick(bgPickMusic));
            Rect defRow = new Rect(0, 4f, pw - 10f, rowH - 6f);
            ApFill(defRow, 10f, isDef ? WxAcc : WxFloat);
            IcDraw(new Rect(defRow.x + 12f, defRow.y + (defRow.height - 16f) * 0.5f, 16f, 16f), "refresh-cw",
                   isDef ? WxOnAcc : WxSub);
            GUI.Label(new Rect(defRow.x + 40f, defRow.y + 10f, defRow.width - 64f, 20f),
                      bgPickMusic ? "默认（纯色）" : "默认（跟随主题）", isDef ? apRowOn : apRowOff);
            GUI.Label(new Rect(defRow.x + 40f, defRow.y + 30f, defRow.width - 64f, 16f),
                      bgPickMusic ? "日间浅色 / 夜间深色" : "系统壁纸 bg.png",
                      isDef ? apRowSubOn : apRowSubOff);
            if (GUI.Button(defRow, GUIContent.none, GUIStyle.none))
            { BgSetPick(bgPickMusic, ""); bgPickOpen = false; }

            for (int i = 0; i < browseDirs.Count; i++)
            {
                string d = browseDirs[i];
                Rect row = new Rect(0, 4f + (i + 1) * rowH, pw - 10f, rowH - 6f);
                ApFill(row, 10f, WxFloat);
                IcDraw(new Rect(row.x + 12f, row.y + (row.height - 18f) * 0.5f, 18f, 18f), "chevron-right", WxSub);
                GUI.Label(new Rect(row.x + 40f, row.y + 10f, row.width - 64f, 20f),
                          Path.GetFileName(d), apRowOff);
                GUI.Label(new Rect(row.x + 40f, row.y + 30f, row.width - 64f, 16f), "文件夹", apRowSubOff);
                if (GUI.Button(row, GUIContent.none, GUIStyle.none)) BrowseLoad(d);
            }

            // 图片行：左边真缩略图（选壁纸必须看得到图），右边文件名 + 尺寸
            for (int i = 0; i < browseImgs.Count; i++)
            {
                int idx = browseDirs.Count + 1 + i;
                if (idx < visFrom || idx > visTo) continue;

                string f = browseImgs[i];
                Rect row = new Rect(0, 4f + idx * rowH, pw - 10f, rowH - 6f);
                bool cur = string.Equals(Path.GetFileName(f), BgPick(bgPickMusic),
                                         StringComparison.OrdinalIgnoreCase);
                ApFill(row, 10f, cur ? WxAcc : WxFloat);

                float side = row.height - 12f;
                Rect tr = new Rect(row.x + 10f, row.y + 6f, side, side);
                ApFill(tr, 7f, WxGap);
                Texture2D th = BrowThumb(f);
                if (th != null) GUI.DrawTexture(tr, th, ScaleMode.ScaleAndCrop, true);
                else
                    IcDraw(new Rect(tr.x + (side - 16f) * 0.5f, tr.y + (side - 16f) * 0.5f, 16f, 16f),
                           "image", cur ? WxOnAcc : WxDim);

                GUI.Label(new Rect(row.x + side + 20f, row.y + 8f, row.width - side - 60f, 20f),
                          Path.GetFileName(f), cur ? apRowOn : apRowOff);
                GUI.Label(new Rect(row.x + side + 20f, row.y + 30f, row.width - side - 60f, 16f),
                          cur ? "当前使用" : BrowseSize(f), cur ? apRowSubOn : apRowSubOff);
                if (cur)
                    IcDraw(new Rect(row.x + row.width - 26f, row.y + (row.height - 16f) * 0.5f, 16f, 16f),
                           "check", WxOnAcc);
                if (GUI.Button(row, GUIContent.none, GUIStyle.none)) BrowsePick(f);
            }

            if (total == 0 && string.IsNullOrEmpty(browseErr))
            {
                IcDraw(new Rect(pw * 0.5f - 12f, 30f, 24f, 24f), "image", WxDim);
                GUI.Label(new Rect(0, 60f, pw, 20f), "这个文件夹里没有图片", apEmptyTx);
                GUI.Label(new Rect(0, 82f, pw, 18f), "上面四个按钮可以换到桌面 / 下载 / 图片", apSub);
            }

            GUI.EndScrollView();
            y += listH + 8f;

            float bw = (pw - 8f) * 0.5f;
            ApButton(new Rect(px, y, bw, 32f), "系统窗口选图…",
                     delegate { StartNativePick(bgPickMusic); }, true);
            ApButton(new Rect(px + bw + 8f, y, bw, 32f), "打开数据文件夹",
                     delegate { OpenDataFolder(); }, false);
        }
    }
}
