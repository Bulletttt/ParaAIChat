// Diag.cs —— 统一报错记录 + 自检 + 诊断报告导出
//
// 以前报错散在十几个文件里：有的写 chatErr（只在当前页面闪一下）、有的只写
// BepInEx/LogOutput.log（她根本看不到）、有的静默降级（记忆抽取失败直接兜底）。
// 这里做三件事：
//   1) 统一入口 DiagErr / DiagWarn / DiagOk，内存里留最近 200 条，界面能翻；
//   2) Application.logMessageReceived 兜住 Unity / 游戏本体 / 其它 mod 的 Error 与 Exception；
//   3) 打开诊断页时读 BepInEx 日志尾部，以前那些只写日志的报错也能被看见。
//
// 安全：导出的报告里 API Key 一律打码，并对整段文本再做一次全文脱敏。

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        private class DiagEntry
        {
            public string at;
            public string level;      // 错误 / 提醒 / 正常
            public string module;     // API / 记忆 / 聊天记录 / 背景 / 选图 / 头像 / 网易云 / 游戏 / 系统
            public string text;
            public string trace;
            public int times;        // 同一句重复出现的次数，合并显示，不刷屏
            public float lastAt;
        }

        private class DiagCheck
        {
            public int state;         // 0 正常 / 1 注意 / 2 有问题
            public string name;
            public string detail;
        }

        private static readonly List<DiagEntry> diagEntries = new List<DiagEntry>();
        private static bool diagInstalled = false;
        private static string diagLastText = "";
        private static float diagLastAt = -999f;

        private static DiagCheck DC(int state, string name, string detail)
        {
            DiagCheck c = new DiagCheck();
            c.state = state; c.name = name; c.detail = detail;
            return c;
        }

        // Unity 侧的 Error / Exception 全兜住：游戏本体崩之前也会先走这里
        private void DiagInstall()
        {
            if (diagInstalled) return;
            diagInstalled = true;
            try
            {
                Application.logMessageReceived += delegate (string cond, string trace, LogType type)
                {
                    // 只兜 Error / Exception / Assert。游戏本体的 Warning 会一直刷
                    // （实测每 5 秒一条 "Shadow strength ... clamped"），进列表会把真问题淹掉；
                    // 那些留在「技术日志」tab 里看就够了。
                    if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                        DiagAdd("错误", "游戏/引擎", cond, trace);
                };
            }
            catch (Exception e)
            {
                DiagAdd("提醒", "系统", "没能挂上引擎日志监听：" + e.Message, "");
            }
        }

        private static void DiagAdd(string level, string module, string text, string trace)
        {
            try
            {
                string t = text == null ? "" : text.Trim();
                if (t.Length == 0) return;
                if (t.Length > 220) t = t.Substring(0, 219) + "…";
                float now = Time.realtimeSinceStartup;
                // 同一句报错 60 秒内不新增，只把次数并到已有的那一条上。
                // IMGUI 里同一句可能每帧刷，游戏本体也爱反复报告同一件事。
                for (int k = diagEntries.Count - 1; k >= 0 && k >= diagEntries.Count - 40; k--)
                {
                    DiagEntry old = diagEntries[k];
                    if (old.text == t && now - old.lastAt < 60f)
                    {
                        old.times++;
                        old.lastAt = now;
                        return;
                    }
                }
                diagLastText = t; diagLastAt = now;

                DiagEntry e = new DiagEntry();
                e.at = DateTime.Now.ToString("HH:mm:ss");
                e.level = level; e.module = module; e.text = t;
                e.times = 1; e.lastAt = now;
                e.trace = trace == null ? "" : (trace.Length > 600 ? trace.Substring(0, 599) : trace);
                diagEntries.Add(e);
                while (diagEntries.Count > 200) diagEntries.RemoveAt(0);
            }
            catch { }
        }

        private void DiagErr(string module, string text) { DiagAdd("错误", module, text, ""); }
        private void DiagWarn(string module, string text) { DiagAdd("提醒", module, text, ""); }
        private void DiagOk(string module, string text) { DiagAdd("正常", module, text, ""); }

        // 只留头尾，绝不让完整密钥出现在任何文件里
        private static string DiagMask(string key)
        {
            if (string.IsNullOrEmpty(key)) return "（空）";
            if (key.Length <= 8) return "****";
            return key.Substring(0, 3) + "****" + key.Substring(key.Length - 4);
        }

        private string DiagApiKey()
        {
            return (cfgKey == null || cfgKey.Value == null) ? "" : cfgKey.Value.Trim();
        }

        // ============ 自检 ============
        private List<DiagCheck> DiagSelfCheck()
        {
            List<DiagCheck> l = new List<DiagCheck>();
            string key = DiagApiKey();
            string url = (cfgUrl == null || cfgUrl.Value == null) ? "" : cfgUrl.Value.Trim();
            string model = (cfgModel == null || cfgModel.Value == null) ? "" : cfgModel.Value.Trim();
            int maxTok = (cfgMaxTokens == null) ? 800 : cfgMaxTokens.Value;

            l.Add(key.Length > 0
                ? DC(0, "API 密钥", "已填 · " + DiagMask(key))
                : DC(2, "API 密钥", "没填 · 去「AI 对话」里填"));

            string host = url;
            try { host = new Uri(url).Host; } catch { }
            l.Add(url.Length > 0
                ? DC(0, "接口地址", host)
                : DC(1, "接口地址", "没填 · 会用默认 DeepSeek 地址"));

            l.Add(model.Length > 0
                ? DC(0, "模型", model)
                : DC(2, "模型", "没填 · 用「从列表选」挑一个，别手打"));

            bool thinking = model.IndexOf("reason", StringComparison.OrdinalIgnoreCase) >= 0
                || model.IndexOf("think", StringComparison.OrdinalIgnoreCase) >= 0
                || model.IndexOf("-r1", StringComparison.OrdinalIgnoreCase) >= 0
                || model.IndexOf("v4", StringComparison.OrdinalIgnoreCase) >= 0;
            l.Add(maxTok >= 500
                ? DC(0, "最大 token", maxTok + " · 够用")
                : (thinking
                    ? DC(2, "最大 token", maxTok + " · 推理模型会先思考，容易返回空内容")
                    : DC(1, "最大 token", maxTok + " · 偏小，长回复可能被截断")));

            string exe = Path.Combine(DataRoot, "FilePicker.exe");
            l.Add(File.Exists(exe)
                ? DC(0, "系统选图小程序", "FilePicker.exe 在")
                : DC(2, "系统选图小程序", "缺 FilePicker.exe · 点「浏览…」会没反应"));

            try
            {
                string probe = Path.Combine(DataRoot, "_diag_write.tmp");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                l.Add(DC(0, "数据文件夹", "可以正常写入"));
            }
            catch (Exception e)
            {
                l.Add(DC(2, "数据文件夹", "写不进去 · " + e.Message));
            }

            try
            {
                string cd = Path.Combine(DataRoot, "chat");
                int chats = 0, bad = 0;
                if (Directory.Exists(cd))
                {
                    string[] fs = Directory.GetFiles(cd, "*.*");
                    for (int i = 0; i < fs.Length; i++)
                    {
                        if (Path.GetExtension(fs[i]).Equals(".json", StringComparison.OrdinalIgnoreCase)) chats++;
                        if (Path.GetFileName(fs[i]).IndexOf(".bad", StringComparison.OrdinalIgnoreCase) >= 0) bad++;
                    }
                }
                l.Add(bad > 0
                    ? DC(1, "聊天记录", chats + " 份 · 有 " + bad + " 份坏档已自动另存")
                    : DC(0, "聊天记录", chats + " 份 · 没发现坏档"));
            }
            catch (Exception e) { l.Add(DC(1, "聊天记录", "读不了 · " + e.Message)); }

            try
            {
                string md = Path.Combine(DataRoot, "memory");
                int chars = 0, sums = 0;
                if (Directory.Exists(md))
                {
                    string[] ds = Directory.GetDirectories(md);
                    chars = ds.Length;
                    for (int i = 0; i < ds.Length; i++)
                        if (File.Exists(Path.Combine(ds[i], "summary.txt"))) sums++;
                }
                l.Add(DC(0, "记忆", chars + " 个角色 · " + sums + " 段概括"));
            }
            catch (Exception e) { l.Add(DC(1, "记忆", "读不了 · " + e.Message)); }

            string bp = BgPick(false);
            if (string.IsNullOrEmpty(bp)) l.Add(DC(0, "当前背景", "默认（跟随主题）"));
            else
            {
                string bf = Path.Combine(DataRoot, bp);
                l.Add(File.Exists(bf)
                    ? DC(0, "当前背景", bp)
                    : DC(2, "当前背景", bp + " · 文件不见了，会显示纯色"));
            }

            string last = "";
            int lastState = 1;
            for (int i = diagEntries.Count - 1; i >= 0; i--)
            {
                if (diagEntries[i].module != "API") continue;
                last = diagEntries[i].at + " " + diagEntries[i].text;
                lastState = diagEntries[i].level == "错误" ? 2 : 0;
                break;
            }
            l.Add(last.Length > 0
                ? DC(lastState, "最近一次 API 结果", last)
                : DC(1, "最近一次 API 结果", "还没测过 · 下面有按钮"));

            try
            {
                string dll = Path.GetFullPath(Path.Combine(DataRoot, "..", "ParaAIChat.dll"));
                long size = new FileInfo(dll).Length;
                l.Add(DC(0, "版本", "dll " + size + " 字节 · Unity " + Application.unityVersion));
            }
            catch { l.Add(DC(0, "版本", "Unity " + Application.unityVersion)); }

            bool gcOk;
            string gcDetail = GcSelfTest(out gcOk);
            l.Add(DC(gcOk ? 0 : 2, "群聊记忆检索", gcDetail));
            l.Add(DC(SubReady() ? 0 : 1, "副 API（杂活通道）", SubStatusLine()));

            return l;
        }

        private static int DiagBadCount(List<DiagCheck> l)
        {
            int n = 0;
            for (int i = 0; i < l.Count; i++) if (l[i].state == 2) n++;
            return n;
        }

        private static int DiagWarnCount(List<DiagCheck> l)
        {
            int n = 0;
            for (int i = 0; i < l.Count; i++) if (l[i].state == 1) n++;
            return n;
        }

        // ============ BepInEx 日志尾部 ============
        // 只读不写；用 FileShare.ReadWrite，BepInEx 正在往里写也不会撞上
        private List<string> DiagLogTail(int max)
        {
            List<string> outp = new List<string>();
            HashSet<string> seen = new HashSet<string>();
            try
            {
                string p = Path.GetFullPath(Path.Combine(DataRoot, "..", "..", "LogOutput.log"));
                if (!File.Exists(p)) return outp;
                using (FileStream fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long start = Math.Max(0L, fs.Length - 65536L);
                    fs.Seek(start, SeekOrigin.Begin);
                    using (StreamReader sr = new StreamReader(fs, Encoding.UTF8, true))
                    {
                        string all = sr.ReadToEnd();
                        string[] lines = all.Split('\n');
                        for (int i = lines.Length - 1; i >= 0 && outp.Count < 400; i--)
                        {
                            string ln = lines[i].TrimEnd('\r').Trim();
                            if (ln.Length == 0) continue;
                            if (ln.IndexOf("[Error", StringComparison.OrdinalIgnoreCase) < 0
                                && ln.IndexOf("[Warning", StringComparison.OrdinalIgnoreCase) < 0
                                && ln.IndexOf("Exception", StringComparison.OrdinalIgnoreCase) < 0
                                && ln.IndexOf("failed", StringComparison.OrdinalIgnoreCase) < 0
                                && ln.IndexOf("失败", StringComparison.OrdinalIgnoreCase) < 0) continue;
                            if (seen.Contains(ln)) continue;   // 同一句刷一百遍只留一条
                            seen.Add(ln);
                            if (ln.Length > 200) ln = ln.Substring(0, 199) + "…";
                            outp.Add(ln);
                        }
                    }
                }
                outp.Reverse();
                if (outp.Count > max) outp = outp.GetRange(outp.Count - max, max);
            }
            catch (Exception e) { outp.Add("读日志失败：" + e.Message); }
            return outp;
        }

        // ============ 导出诊断报告 ============
        private string DiagExport()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("ParaAIChat 诊断报告");
            sb.AppendLine("生成时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("数据文件夹：" + DataRoot);
            sb.AppendLine("Unity：" + Application.unityVersion);
            sb.AppendLine("");

            sb.AppendLine("---- API 配置（密钥已打码）----");
            string key = DiagApiKey();
            sb.AppendLine("服务商：" + ProviderId());
            sb.AppendLine("地址：" + ((cfgUrl == null || cfgUrl.Value == null) ? "" : cfgUrl.Value.Trim()));
            sb.AppendLine("模型：" + ((cfgModel == null || cfgModel.Value == null) ? "" : cfgModel.Value.Trim()));
            sb.AppendLine("密钥：" + DiagMask(key));
            sb.AppendLine("最大 token：" + ((cfgMaxTokens == null) ? 800 : cfgMaxTokens.Value));
            sb.AppendLine("温度：" + ((cfgTemp == null) ? 1f : cfgTemp.Value).ToString("F2"));
            string skey = (cfgSubKey == null || cfgSubKey.Value == null) ? "" : cfgSubKey.Value.Trim();
            sb.AppendLine("副 API：" + SubStatusLine());
            sb.AppendLine("副服务商：" + SubProviderId());
            sb.AppendLine("副地址：" + ((cfgSubUrl == null || cfgSubUrl.Value == null) ? "" : cfgSubUrl.Value.Trim()));
            sb.AppendLine("副模型：" + ((cfgSubModel == null || cfgSubModel.Value == null) ? "" : cfgSubModel.Value.Trim()));
            sb.AppendLine("副密钥：" + DiagMask(skey));
            sb.AppendLine("");

            List<DiagCheck> checks = DiagSelfCheck();
            sb.AppendLine("---- 自检 ----");
            for (int i = 0; i < checks.Count; i++)
            {
                string tag = checks[i].state == 0 ? "[正常]" : (checks[i].state == 1 ? "[注意]" : "[问题]");
                sb.AppendLine(tag + " " + checks[i].name + " · " + checks[i].detail);
            }
            sb.AppendLine("");

            sb.AppendLine("---- 最近报错（" + diagEntries.Count + " 条）----");
            for (int i = 0; i < diagEntries.Count; i++)
            {
                DiagEntry e = diagEntries[i];
                sb.AppendLine(e.at + " [" + e.level + "] " + e.module + " · " + e.text
                    + (e.times > 1 ? "   ×" + e.times : ""));
                if (!string.IsNullOrEmpty(e.trace)) sb.AppendLine("    堆栈：" + e.trace.Replace("\n", " | "));
            }
            sb.AppendLine("");

            List<string> tail = DiagLogTail(60);
            sb.AppendLine("---- BepInEx 日志尾部（错误/警告，最多 60 行）----");
            for (int i = 0; i < tail.Count; i++) sb.AppendLine(tail[i]);
            sb.AppendLine("");
            sb.AppendLine("（本报告不含完整 API 密钥；如仍出现敏感串，请手动删除后再发给别人。）");

            // 全文脱敏：万一日志里回显了完整密钥，也不写进文件
            string body = sb.ToString();
            if (key.Length >= 8) body = body.Replace(key, DiagMask(key));
            // 副 API 是第二把密钥，同样全文脱敏
            if (skey.Length >= 8 && skey != key) body = body.Replace(skey, DiagMask(skey));

            string name = "诊断报告_" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt";
            string path = Path.Combine(DataRoot, name);
            File.WriteAllText(path, body, new UTF8Encoding(false));
            return path;
        }
    }
}
