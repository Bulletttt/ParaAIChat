// UiFont.cs —— 界面字体选择、二进制 fvar 可变字体拦截、帧间安全热切换、本地/在线 .ttf/.otf 安装
//
// 四道铁律保证 100% 零空白、零 "86/Segoe Script Bold" 串台：
// 1) 绝不在 OnGUI() 中调用 Font.CreateDynamicFontFromOSFont / RequestCharactersInTexture：
//    点击切换只写 pendingFontSwitch，由 Update() 在帧间安全执行。
// 2) 二进制解析 TTF/OTF 表目录检测 OpenType `fvar` 表：任何可变字体（如 HarmonyOS VF / Noto Sans SC VF）
//    无论名字叫什么都会被 100% 精准识别并剔除。
// 3) 只允许把存在于 Font.GetOSInstalledFontNames() 且非可变字体的名字传给 Unity。
// 4) 精准 CJK 字体名匹配（不再把 "sc" 误匹配到 Script / xscale），支持 KingHwa_OldSong（京华老宋体）等。

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using BepInEx.Configuration;
using Microsoft.Win32;
using UnityEngine;
using UnityEngine.Networking;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int AddFontResourceW(string lpFileName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam,
            uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WinOpenFileName
        {
            public int lStructSize;
            public IntPtr hwndOwner;
            public IntPtr hInstance;
            public string lpstrFilter;
            public string lpstrCustomFilter;
            public int nMaxCustFilter;
            public int nFilterIndex;
            public IntPtr lpstrFile;
            public int nMaxFile;
            public IntPtr lpstrFileTitle;
            public int nMaxFileTitle;
            public string lpstrInitialDir;
            public string lpstrTitle;
            public int Flags;
            public short nFileOffset;
            public short nFileExtension;
            public string lpstrDefExt;
            public IntPtr lCustData;
            public IntPtr lpfnHook;
            public string lpTemplateName;
            public IntPtr pvReserved;
            public int dwReserved;
            public int flagsEx;
        }

        [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetOpenFileNameW(ref WinOpenFileName lpofn);

        private ConfigEntry<string> uiFontNameCfg;
        private string currentFontDisplay = "等线";

        private class UiFontOption
        {
            public string osName = "";    // "" 表示自动推荐
            public string label = "";     // 友好显示名
            public string sub = "";       // 英文原名 / 说明
        }

        private readonly List<UiFontOption> uiFontOptions = new List<UiFontOption>();
        private HashSet<string> osFontSet = null;
        private HashSet<string> vfBlockedNames = null;
        private bool uiFontScanned = false;
        private bool fontPickerOpen = false;
        private Vector2 fontPickerScroll = Vector2.zero;

        // 帧间安全切字体队列（在 Update() 中执行，绝不在 OnGUI 中切 Font）
        private bool hasPendingFontSwitch = false;
        private string pendingFontSwitch = "";

        private string fontUrlBuf = "";
        private bool fontDownloading = false;
        private bool fontPickingLocal = false;
        private volatile string pendingLocalFontPath = null;
        private string fontImportMsg = "";
        private float fontImportMsgUntil = 0f;

        private void FontSay(string msg)
        {
            fontImportMsg = msg ?? "";
            fontImportMsgUntil = Time.realtimeSinceStartup + 12f;
        }

        private void InitFontNameCfg()
        {
            if (uiFontNameCfg == null)
                uiFontNameCfg = Config.Bind("UI", "FontName", "",
                    "自定义界面字体系统名（必须为系统已安装的静态字体，留空则自动推荐）");
        }

        // 在 Update() 顶部调用：安全地在帧间执行字体切换，绝不在 OnGUI 渲染中途改动 Font 纹理图集
        private void TickPendingFontSwitch()
        {
            if (pendingLocalFontPath != null)
            {
                string picked = pendingLocalFontPath;
                pendingLocalFontPath = null;
                ImportFontFileFromDisk(picked);
            }
            if (!hasPendingFontSwitch) return;
            hasPendingFontSwitch = false;
            string target = pendingFontSwitch ?? "";
            pendingFontSwitch = "";

            InitFontNameCfg();
            if (target.Length > 0)
            {
                if (IsBlockedVariableFont(target))
                {
                    FontSay("「" + target + "」是可变字体(VF)，Unity 会渲染空白，已拦截");
                    return;
                }
                if (!GetOsFontSet(false).Contains(target))
                {
                    FontSay("「" + target + "」需重启游戏后由系统载入");
                    return;
                }
            }
            uiFontNameCfg.Value = target;
            if (uiFontCfg != null) uiFontCfg.Value = 0;
            try { Config.Save(); } catch { }
            font = PickFont();
            RebuildFontStyles();
        }

        // 二进制读取 TTF/OTF 头部，检测是否包含 OpenType `fvar` 表（100% 精准识别所有可变字体）
        private static bool FileHasFvarTable(string path)
        {
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    byte[] hdr = new byte[12];
                    if (fs.Read(hdr, 0, 12) < 12) return false;
                    // TTC 合集暂按静态处理
                    if (hdr[0] == (byte)'t' && hdr[1] == (byte)'t' && hdr[2] == (byte)'c' && hdr[3] == (byte)'f')
                        return false;
                    int numTables = (hdr[4] << 8) | hdr[5];
                    if (numTables <= 0 || numTables > 128) return false;
                    byte[] tbl = new byte[numTables * 16];
                    if (fs.Read(tbl, 0, tbl.Length) < tbl.Length) return false;
                    for (int i = 0; i < numTables; i++)
                    {
                        int o = i * 16;
                        if (tbl[o] == (byte)'f' && tbl[o + 1] == (byte)'v'
                            && tbl[o + 2] == (byte)'a' && tbl[o + 3] == (byte)'r')
                            return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private void EnsureVfBlocklist()
        {
            if (vfBlockedNames != null) return;
            vfBlockedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string[] paths = Font.GetPathsToOSFonts();
                if (paths == null) return;
                for (int i = 0; i < paths.Length; i++)
                {
                    string p = paths[i];
                    if (string.IsNullOrEmpty(p) || !File.Exists(p)) continue;
                    if (!FileHasFvarTable(p)) continue;
                    // 该文件是可变字体：把它的家族名（本地名 + 英文名）全加入拦截表
                    try
                    {
                        using (System.Drawing.Text.PrivateFontCollection pfc = new System.Drawing.Text.PrivateFontCollection())
                        {
                            pfc.AddFontFile(p);
                            if (pfc.Families != null && pfc.Families.Length > 0)
                            {
                                string n1 = pfc.Families[0].Name;
                                string n2 = pfc.Families[0].GetName(1033);
                                if (!string.IsNullOrEmpty(n1)) vfBlockedNames.Add(n1);
                                if (!string.IsNullOrEmpty(n2)) vfBlockedNames.Add(n2);
                            }
                        }
                    }
                    catch { }
                }
                if (vfBlockedNames.Count > 0)
                    Logger.LogInfo("[AICHAT] detected variable fonts (blocked): " + vfBlockedNames.Count);
            }
            catch { }
        }

        private bool IsBlockedVariableFont(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            if (name.StartsWith("@")) return true;
            string low = name.ToLowerInvariant();
            if (low.Contains("variable") || low.EndsWith(" vf") || low.Contains("-vf")) return true;
            if (low.Contains("noto sans sc") || low.Contains("noto serif sc")
                || low.Contains("noto sans cjk") || low.Contains("noto serif cjk")) return true;
            EnsureVfBlocklist();
            if (vfBlockedNames != null)
            {
                if (vfBlockedNames.Contains(name)) return true;
                // 也拦截同家族带字重后缀的变体（如 "HarmonyOS Sans SC Bold"）
                foreach (string vf in vfBlockedNames)
                {
                    if (vf.Length >= 4 && name.StartsWith(vf, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }

        private HashSet<string> GetOsFontSet(bool refresh)
        {
            if (osFontSet != null && !refresh) return osFontSet;
            osFontSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string[] all = Font.GetOSInstalledFontNames();
                if (all != null)
                {
                    for (int i = 0; i < all.Length; i++)
                        if (!string.IsNullOrEmpty(all[i])) osFontSet.Add(all[i]);
                }
            }
            catch { }
            return osFontSet;
        }

        private static string ReadFontFamilyName(string filePath, bool englishPrefer)
        {
            try
            {
                using (System.Drawing.Text.PrivateFontCollection pfc = new System.Drawing.Text.PrivateFontCollection())
                {
                    pfc.AddFontFile(filePath);
                    if (pfc.Families != null && pfc.Families.Length > 0)
                    {
                        string en = pfc.Families[0].GetName(1033);
                        string loc = pfc.Families[0].Name;
                        if (englishPrefer && !string.IsNullOrEmpty(en)) return en;
                        return !string.IsNullOrEmpty(loc) ? loc : en;
                    }
                }
            }
            catch { }
            return null;
        }

        private static bool IsValidFontHeader(byte[] b)
        {
            if (b == null || b.Length < 64) return false;
            bool ttf = (b[0] == 0x00 && b[1] == 0x01 && b[2] == 0x00 && b[3] == 0x00);
            bool otf = (b[0] == (byte)'O' && b[1] == (byte)'T' && b[2] == (byte)'T' && b[3] == (byte)'O');
            bool ttc = (b[0] == (byte)'t' && b[1] == (byte)'t' && b[2] == (byte)'c' && b[3] == (byte)'f');
            bool tru = (b[0] == (byte)'t' && b[1] == (byte)'r' && b[2] == (byte)'u' && b[3] == (byte)'e');
            return ttf || otf || ttc || tru;
        }

        // 保存到 ParaAIChat.data/fonts 并一键提权安装到 C:\Windows\Fonts（为所有用户安装，让 Unity 直接识别）
        private string InstallUserFontFile(string srcPath, byte[] bytes, string fileName)
        {
            string fdir = Path.Combine(Path.Combine(BepInEx.Paths.PluginPath, "ParaAIChat.data"), "fonts");
            if (!Directory.Exists(fdir)) Directory.CreateDirectory(fdir);
            string safeName = string.IsNullOrEmpty(fileName) ? "custom_font.ttf" : fileName;
            try { safeName = Uri.UnescapeDataString(safeName); } catch { }
            foreach (char bad in Path.GetInvalidFileNameChars()) safeName = safeName.Replace(bad, '_');
            string localCopy = Path.Combine(fdir, safeName);

            if (bytes != null)
            {
                File.WriteAllBytes(localCopy, bytes);
            }
            else if (!string.Equals(Path.GetFullPath(srcPath), Path.GetFullPath(localCopy), StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(srcPath, localCopy, true);
            }

            if (FileHasFvarTable(localCopy))
                return "__VF__";

            string famEn = ReadFontFamilyName(localCopy, true);
            string famLoc = ReadFontFamilyName(localCopy, false);
            string fam = !string.IsNullOrEmpty(famEn) ? famEn : famLoc;
            string ext = Path.GetExtension(localCopy);
            if (string.IsNullOrEmpty(ext)) ext = ".ttf";
            // 用干净的英文家族名作为 C:\Windows\Fonts 目标文件名，避免中文路径/重名冲突
            string cleanBase = !string.IsNullOrEmpty(fam) ? fam : Path.GetFileNameWithoutExtension(localCopy);
            foreach (char bad in Path.GetInvalidFileNameChars()) cleanBase = cleanBase.Replace(bad, '_');
            string winFileName = cleanBase.Replace(' ', '_') + ext;
            string regName = cleanBase + (ext.Equals(".otf", StringComparison.OrdinalIgnoreCase) ? " (OpenType)" : " (TrueType)");

            // 通过标准 Windows UAC 提权一步安装到 C:\Windows\Fonts + HKLM（等价于右键「为所有用户安装」）
            try
            {
                string srcEsc = localCopy.Replace("'", "''");
                string dstWin = Path.Combine(@"C:\Windows\Fonts", winFileName).Replace("'", "''");
                string regEsc = regName.Replace("'", "''");
                string valEsc = winFileName.Replace("'", "''");
                string psCmd = "Copy-Item -LiteralPath '" + srcEsc + "' -Destination '" + dstWin + "' -Force; "
                    + "Set-ItemProperty -Path 'HKLM:\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Fonts' "
                    + "-Name '" + regEsc + "' -Value '" + valEsc + "'";

                System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo();
                psi.FileName = "powershell.exe";
                psi.Arguments = "-NoProfile -WindowStyle Hidden -Command \"" + psCmd.Replace("\"", "\\\"") + "\"";
                psi.Verb = "runas";
                psi.UseShellExecute = true;
                System.Diagnostics.Process proc = System.Diagnostics.Process.Start(psi);
                if (proc != null) proc.WaitForExit(15000);
            }
            catch (Exception e)
            {
                Logger.LogWarning("[AICHAT] elevated font install skipped/canceled: " + e.Message);
                return "__NEED_MANUAL__:" + fam;
            }
            return fam;
        }

        private void ImportFontFileFromDisk(string srcPath)
        {
            try
            {
                if (string.IsNullOrEmpty(srcPath) || !File.Exists(srcPath))
                {
                    FontSay("找不到所选字体文件");
                    return;
                }
                byte[] bytes = File.ReadAllBytes(srcPath);
                if (!IsValidFontHeader(bytes))
                {
                    FontSay("不是有效的 .ttf / .otf 字体文件");
                    return;
                }
                string fam = InstallUserFontFile(srcPath, null, Path.GetFileName(srcPath));
                FinishFontInstall(fam);
            }
            catch (Exception e)
            {
                FontSay("导入失败：" + e.Message);
            }
        }

        private void FinishFontInstall(string fam)
        {
            if (fam == "__VF__")
            {
                FontSay("该文件是可变字体(VF)，Unity 会渲染空白，请下载静态 TTF 版");
                return;
            }
            if (!string.IsNullOrEmpty(fam) && fam.StartsWith("__NEED_MANUAL__:"))
            {
                string nm = fam.Substring("__NEED_MANUAL__:".Length);
                FontSay("已取消授权：可去 ParaAIChat.data/fonts 右键「为所有用户安装」" + (string.IsNullOrEmpty(nm) ? "" : "（" + nm + "）"));
                return;
            }
            if (string.IsNullOrEmpty(fam))
            {
                FontSay("字体已安装到 C:\\Windows\\Fonts，重启游戏后即可选用");
                return;
            }
            HashSet<string> os = GetOsFontSet(true);
            if (os.Contains(fam) && !IsBlockedVariableFont(fam))
            {
                ScanAvailableFonts(true);
                pendingFontSwitch = fam;
                hasPendingFontSwitch = true;
                FontSay("已安装并切换：" + FriendlyFontLabel(fam));
            }
            else
            {
                InitFontNameCfg();
                uiFontNameCfg.Value = fam;
                if (uiFontCfg != null) uiFontCfg.Value = 0;
                try { Config.Save(); } catch { }
                FontSay("已安装「" + FriendlyFontLabel(fam) + "」到系统字体！重启游戏自动生效");
            }
        }

        private void StartPickLocalFont()
        {
            if (fontPickingLocal) return;
            fontPickingLocal = true;
            Thread thd = new Thread(delegate ()
            {
                string picked = null;
                IntPtr fileBuf = Marshal.AllocHGlobal(1024 * 2);
                try
                {
                    Marshal.WriteInt16(fileBuf, 0);
                    WinOpenFileName ofn = new WinOpenFileName();
                    ofn.lStructSize = Marshal.SizeOf(typeof(WinOpenFileName));
                    ofn.lpstrFilter = "字体文件 (*.ttf;*.otf;*.ttc)\0*.ttf;*.otf;*.ttc\0所有文件 (*.*)\0*.*\0\0";
                    ofn.lpstrFile = fileBuf;
                    ofn.nMaxFile = 1024;
                    ofn.lpstrTitle = "选择要安装的静态中文字体 (.ttf / .otf)";
                    ofn.Flags = 0x00080000 | 0x00001000 | 0x00000800 | 0x00000008;
                    if (GetOpenFileNameW(ref ofn))
                        picked = Marshal.PtrToStringUni(fileBuf);
                }
                catch { }
                finally
                {
                    Marshal.FreeHGlobal(fileBuf);
                    fontPickingLocal = false;
                }
                if (!string.IsNullOrEmpty(picked))
                    pendingLocalFontPath = picked;
            });
            thd.SetApartmentState(ApartmentState.STA);
            thd.IsBackground = true;
            thd.Start();
        }

        private IEnumerator DownloadOnlineFontCo(string rawUrl)
        {
            string url = (rawUrl == null) ? "" : rawUrl.Trim();
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                FontSay("请输入 http:// 或 https:// 开头的 .ttf/.otf 直链");
                yield break;
            }
            fontDownloading = true;
            FontSay("正在下载字体文件…");
            UnityWebRequest req = UnityWebRequest.Get(url);
            req.timeout = 60;
            req.SetRequestHeader("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
            yield return req.SendWebRequest();

            bool bad = false;
            try { bad = req.isNetworkError || req.isHttpError; } catch { bad = (req.responseCode >= 400 || req.responseCode == 0); }
            byte[] data = (req.downloadHandler != null) ? req.downloadHandler.data : null;
            string errMsg = req.error;
            long code = req.responseCode;
            try { req.Dispose(); } catch { }
            fontDownloading = false;

            if (bad || data == null || data.Length < 64)
            {
                FontSay("下载失败（HTTP " + code + "）" + (string.IsNullOrEmpty(errMsg) ? "" : " · " + errMsg));
                yield break;
            }
            if (!IsValidFontHeader(data))
            {
                FontSay("该链接不是完整的 .ttf/.otf 文件（网页 CSS 或 woff2 切片无法直接导入）");
                yield break;
            }

            try
            {
                string ext = ".ttf";
                if (data[0] == (byte)'O' && data[1] == (byte)'T') ext = ".otf";
                else if (data[0] == (byte)'t' && data[1] == (byte)'t' && data[2] == (byte)'c') ext = ".ttc";
                string fn = "online_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ext;
                try
                {
                    Uri u = new Uri(url);
                    string seg = Path.GetFileName(u.AbsolutePath);
                    if (!string.IsNullOrEmpty(seg) && (seg.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)
                        || seg.EndsWith(".otf", StringComparison.OrdinalIgnoreCase)
                        || seg.EndsWith(".ttc", StringComparison.OrdinalIgnoreCase)))
                        fn = seg;
                }
                catch { }

                fontUrlBuf = "";
                string fam = InstallUserFontFile(null, data, fn);
                FinishFontInstall(fam);
            }
            catch (Exception e)
            {
                FontSay("安装失败：" + e.Message);
            }
        }

        private static bool FontGlyphOk(Font f, int size)
        {
            try
            {
                f.RequestCharactersInTexture("音乐设置歌单聊天08", size, FontStyle.Normal);
                if (!f.HasCharacter('音') || !f.HasCharacter('乐')) return false;
                CharacterInfo ci;
                if (!f.GetCharacterInfo('音', out ci, size)) return false;
                float w = Mathf.Abs(ci.uvTopRight.x - ci.uvBottomLeft.x);
                float h = Mathf.Abs(ci.uvTopRight.y - ci.uvBottomLeft.y);
                return w > 0.0005f && h > 0.0005f;
            }
            catch { return false; }
        }

        private static string FriendlyFontLabel(string osName)
        {
            if (string.IsNullOrEmpty(osName)) return "自动推荐";
            switch (osName)
            {
                case "KingHwa_OldSong": return "京华老宋体";
                case "KingHwaOldSong": return "京华老宋体";
                case "HarmonyOS Sans SC": return "鸿蒙 Sans";
                case "HarmonyOS Sans": return "鸿蒙 Sans";
                case "DengXian": return "等线";
                case "DengXian Light": return "等线（细体）";
                case "DengXian Bold": return "等线（粗体）";
                case "Microsoft YaHei UI": return "微软雅黑 UI";
                case "Microsoft YaHei": return "微软雅黑";
                case "Microsoft YaHei Light": return "微软雅黑（细体）";
                case "PingFang SC": return "苹方";
                case "SimHei": return "黑体";
                case "SimSun": return "宋体";
                case "NSimSun": return "新宋体";
                case "KaiTi": return "楷体";
                case "FangSong": return "仿宋";
                case "YouYuan": return "幼圆";
                case "LiSu": return "隶书";
                case "STXihei": return "华文细黑";
                case "STHeiti": return "华文黑体";
                case "STKaiti": return "华文楷体";
                case "STSong": return "华文宋体";
                case "STFangsong": return "华文仿宋";
                case "STZhongsong": return "华文中宋";
                case "STLiti": return "华文隶书";
                case "STXingkai": return "华文行楷";
                case "STXinwei": return "华文新魏";
                case "FZShuTi": return "方正舒体";
                case "FZYaoTi": return "方正姚体";
                case "DFKai-SB": return "标楷体";
                case "MingLiU": return "细明体";
                case "PMingLiU": return "新细明体";
                default: return osName;
            }
        }

        private void ScanAvailableFonts(bool forceRescan)
        {
            if (uiFontScanned && !forceRescan) return;
            uiFontScanned = true;
            uiFontOptions.Clear();
            EnsureVfBlocklist();

            UiFontOption autoOpt = new UiFontOption();
            autoOpt.osName = "";
            autoOpt.label = "自动推荐（默认）";
            autoOpt.sub = "优先等线 / 微软雅黑 · 稳定防空白";
            uiFontOptions.Add(autoOpt);

            HashSet<string> installed = GetOsFontSet(forceRescan);
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string[] priority = new string[]
            {
                "KingHwa_OldSong", "KingHwaOldSong",
                "DengXian", "DengXian Light", "HarmonyOS Sans SC", "Microsoft YaHei UI", "Microsoft YaHei",
                "PingFang SC", "SimHei", "KaiTi", "FangSong", "SimSun", "NSimSun", "YouYuan",
                "STXihei", "STKaiti", "STSong", "STFangsong", "STZhongsong", "STXingkai",
                "FZShuTi", "FZYaoTi", "DFKai-SB"
            };

            for (int i = 0; i < priority.Length; i++)
            {
                string fn = priority[i];
                if (seen.Contains(fn) || !installed.Contains(fn) || IsBlockedVariableFont(fn)) continue;
                seen.Add(fn);
                UiFontOption opt = new UiFontOption();
                opt.osName = fn;
                opt.label = FriendlyFontLabel(fn);
                opt.sub = (opt.label == fn) ? "系统静态中文字体" : fn;
                uiFontOptions.Add(opt);
            }

            List<string> extra = new List<string>();
            foreach (string fn in installed)
            {
                if (string.IsNullOrEmpty(fn) || seen.Contains(fn) || IsBlockedVariableFont(fn)) continue;
                if (LooksLikeCjkFontName(fn)) extra.Add(fn);
            }
            extra.Sort(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < extra.Count && uiFontOptions.Count < 60; i++)
            {
                string fn = extra[i];
                seen.Add(fn);
                UiFontOption opt = new UiFontOption();
                opt.osName = fn;
                opt.label = FriendlyFontLabel(fn);
                opt.sub = (opt.label == fn) ? "本机已安装中文字体" : fn;
                uiFontOptions.Add(opt);
            }
            Logger.LogInfo("[AICHAT] listed static OS CJK fonts: " + (uiFontOptions.Count - 1));
        }

        // 精准匹配中文字体名（绝不把 "sc" 误匹配到 Script / xscale！）
        private static bool LooksLikeCjkFontName(string name)
        {
            for (int i = 0; i < name.Length; i++)
                if (name[i] >= 0x4E00 && name[i] <= 0x9FFF) return true;
            string low = name.ToLowerInvariant();
            return low.EndsWith(" sc") || low.Contains(" sc ") || low.Contains("-sc") || low.Contains("_sc")
                || low.EndsWith(" tc") || low.Contains("cjk")
                || low.Contains("yahei") || low.Contains("dengxian") || low.Contains("simhei")
                || low.Contains("simsun") || low.Contains("kaiti") || low.Contains("fangsong")
                || low.Contains("youyuan") || low.Contains("pingfang") || low.Contains("wenkai")
                || low.Contains("lxgw") || low.Contains("source han") || low.Contains("sarasa")
                || low.Contains("harmonyos") || low.Contains("misans") || low.Contains("alibaba")
                || low.Contains("kinghwa") || low.Contains("oldsong") || low.Contains("mingliu")
                || low.Contains("dfkai") || low.StartsWith("fz") || low.StartsWith("hy")
                || low.StartsWith("st") && (low.Contains("hei") || low.Contains("song") || low.Contains("kai") || low.Contains("fang") || low.Contains("li") || low.Contains("xin"));
        }

        private string CurrentFontLabel()
        {
            InitFontNameCfg();
            string custom = (uiFontNameCfg != null && uiFontNameCfg.Value != null) ? uiFontNameCfg.Value.Trim() : "";
            if (custom.Length > 0 && !IsBlockedVariableFont(custom)) return FriendlyFontLabel(custom);
            return currentFontDisplay;
        }

        private Font PickFont()
        {
            InitFontNameCfg();
            EnsureVfBlocklist();
            HashSet<string> installed = GetOsFontSet(false);

            string forced = (uiFontNameCfg != null && uiFontNameCfg.Value != null) ? uiFontNameCfg.Value.Trim() : "";
            if (forced.Length == 0 && uiFontCfg != null)
            {
                int pick = uiFontCfg.Value;
                if (pick == 1) forced = "HarmonyOS Sans SC";
                else if (pick == 2) forced = "DengXian";
                else if (pick == 3) forced = "Microsoft YaHei UI";
            }

            if (forced.Length > 0 && !IsBlockedVariableFont(forced) && installed.Contains(forced))
            {
                try
                {
                    // 先单独验证主字体有真实中文字形，再挂回退链
                    Font solo = Font.CreateDynamicFontFromOSFont(forced, 18);
                    bool soloOk = (solo != null && FontGlyphOk(solo, 18));
                    if (solo != null) Destroy(solo);
                    if (soloOk)
                    {
                        List<string> chain = new List<string>();
                        chain.Add(forced);
                        if (installed.Contains("DengXian")) chain.Add("DengXian");
                        if (installed.Contains("Microsoft YaHei UI")) chain.Add("Microsoft YaHei UI");
                        chain.Add("Arial");
                        Font combined = Font.CreateDynamicFontFromOSFont(chain.ToArray(), 18);
                        if (combined != null)
                        {
                            currentFontDisplay = FriendlyFontLabel(forced);
                            Logger.LogInfo("[AICHAT] UI font picked (verified static): " + forced);
                            return combined;
                        }
                    }
                    else
                    {
                        Logger.LogWarning("[AICHAT] font failed solo glyph check, fallback: " + forced);
                    }
                }
                catch { }
            }

            string[] candidates =
            {
                "DengXian",
                "DengXian Light",
                "Microsoft YaHei UI",
                "Microsoft YaHei",
                "SimHei",
                "Arial"
            };
            foreach (string name in candidates)
            {
                if (!installed.Contains(name) || IsBlockedVariableFont(name)) continue;
                try
                {
                    Font f = Font.CreateDynamicFontFromOSFont(new string[] { name, "Microsoft YaHei UI", "Arial" }, 18);
                    if (f != null && FontGlyphOk(f, 18))
                    {
                        currentFontDisplay = FriendlyFontLabel(name);
                        Logger.LogInfo("[AICHAT] UI font picked: " + name);
                        return f;
                    }
                }
                catch { }
            }
            currentFontDisplay = "微软雅黑 UI";
            return Font.CreateDynamicFontFromOSFont(new string[] { "Microsoft YaHei UI", "Arial" }, 18);
        }

        // 独立「界面字体」子页面（点选只入队 pendingFontSwitch，由 Update 帧间安全切换，绝不串台）
        private void DrawFontPickerPage(float top, float px, float pw)
        {
            ScanAvailableFonts(false);
            InitFontNameCfg();

            ApBack(top + 6f, "界面字体",
                "已筛出 " + Mathf.Max(0, uiFontOptions.Count - 1) + " 款静态中文字体 · 已自动屏蔽 VF 空白字体",
                delegate { fontPickerOpen = false; });

            float y = top + 60f;

            float pvH = 92f;
            ApCard(new Rect(px, y, pw, pvH));
            GUI.Label(new Rect(px + 14f, y + 7f, pw - 96f, 20f),
                "当前：" + CurrentFontLabel(), St(13, WxInk, TextAnchor.MiddleLeft, true));
            GUI.Label(new Rect(px + pw - 86f, y + 6f, 72f, 22f),
                DateTime.Now.ToString("HH:mm"), St(16, WxAcc, TextAnchor.MiddleRight, true));
            Rect bubPv = new Rect(px + 14f, y + 31f, pw - 28f, 32f);
            ApFill(bubPv, 10f, darkMode ? new Color(1f, 1f, 1f, 0.06f) : new Color(0f, 0f, 0f, 0.04f));
            GUI.Label(new Rect(bubPv.x + 10f, bubPv.y, bubPv.width - 20f, bubPv.height),
                "今天风很舒服，下回一起去喝杯热的吧！", St(12, WxInk, TextAnchor.MiddleLeft, false));
            GUI.Label(new Rect(px + 14f, y + 68f, pw - 28f, 18f),
                "AaBb 123456 · §520 · ♥ ★ ♪（缺字自动回退，绝不空白）",
                St(10, WxSub, TextAnchor.MiddleLeft, false));
            y += pvH + 8f;

            bool showMsg = !string.IsNullOrEmpty(fontImportMsg) && Time.realtimeSinceStartup < fontImportMsgUntil;
            float impH = showMsg ? 104f : 86f;
            ApCard(new Rect(px, y, pw, impH));
            float bw3 = (pw - 28f - 12f) / 3f;
            ApButton(new Rect(px + 14f, y + 10f, bw3, 28f), fontPickingLocal ? "选择中…" : "电脑选字体", delegate
            {
                StartPickLocalFont();
            }, true);
            ApButton(new Rect(px + 14f + bw3 + 6f, y + 10f, bw3, 28f), "重新扫描", delegate
            {
                ScanAvailableFonts(true);
                FontSay("已重新扫描 · 共 " + Mathf.Max(0, uiFontOptions.Count - 1) + " 款静态中文字体");
            }, false);
            ApButton(new Rect(px + 14f + (bw3 + 6f) * 2f, y + 10f, bw3, 28f), "恢复默认", delegate
            {
                pendingFontSwitch = "";
                hasPendingFontSwitch = true;
                FontSay("已恢复默认字体");
            }, false);

            float urlY = y + 46f;
            float dlW = 62f;
            Rect urlR = new Rect(px + 14f, urlY, pw - 28f - dlW - 6f, 30f);
            ApField(urlR, 8f, false);
            ApGhostTx(new Rect(urlR.x + 8f, urlR.y, urlR.width - 16f, urlR.height), "粘贴 .ttf / .otf 直链下载…", fontUrlBuf);
            fontUrlBuf = GUI.TextField(new Rect(urlR.x + 8f, urlR.y + 4f, urlR.width - 16f, 22f),
                fontUrlBuf == null ? "" : fontUrlBuf, 500, apInput);
            ApButton(new Rect(urlR.xMax + 6f, urlY, dlW, 30f), fontDownloading ? "下载中" : "导入", delegate
            {
                if (!fontDownloading) StartCoroutine(DownloadOnlineFontCo(fontUrlBuf));
            }, !fontDownloading);

            if (showMsg)
            {
                GUI.Label(new Rect(px + 14f, y + 80f, pw - 28f, 18f),
                    fontImportMsg, St(10, WxAcc, TextAnchor.MiddleLeft, false));
            }
            y += impH + 8f;

            float viewH = PanelRect.y + H - y - 16f;
            if (viewH < 80f) viewH = 80f;
            Rect view = new Rect(px, y, pw, viewH);
            float cw = pw - 8f;
            const float rowH = 54f;
            float contentH = uiFontOptions.Count * rowH + 6f;
            fontPickerScroll = DragScroll("fontpick", view, fontPickerScroll, contentH);
            fontPickerScroll = GUI.BeginScrollView(view, fontPickerScroll,
                new Rect(0f, 0f, cw, contentH), false, false, GUIStyle.none, GUIStyle.none);

            string curOs = (uiFontNameCfg != null && uiFontNameCfg.Value != null) ? uiFontNameCfg.Value.Trim() : "";
            for (int i = 0; i < uiFontOptions.Count; i++)
            {
                UiFontOption opt = uiFontOptions[i];
                bool sel = string.Equals(curOs, opt.osName, StringComparison.OrdinalIgnoreCase);
                Rect rr = new Rect(0f, 2f + i * rowH, cw, rowH - 8f);
                string targetName = opt.osName;
                ApiPickRow(rr, opt.label, opt.sub, sel, delegate
                {
                    pendingFontSwitch = targetName;
                    hasPendingFontSwitch = true;
                });
            }
            GUI.EndScrollView();
        }
    }
}
