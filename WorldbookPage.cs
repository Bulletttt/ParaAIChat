// WorldbookPage.cs —— 主屏独立「世界书」App（page = 28）
// 兼容酒馆（SillyTavern）World Info JSON 与 V2 角色卡 character_book 导入导出。
// 支持多本世界书独立开关、🔵常驻 / 🟢关键词触发、副关键词逻辑、正则、排序权重、概率、注入位置与宏替换（{{user}} / {{char}}）。

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        // ================= 数据模型（兼容 SillyTavern World Info） =================

        private class WbEntry
        {
            public int uid;
            public string comment = "";
            public string content = "";
            public List<string> key = new List<string>();
            public List<string> keysecondary = new List<string>();
            public bool selective = false;
            public int selectiveLogic = 0;       // 0=AND ANY, 1=NOT ALL, 2=NOT ANY, 3=AND ALL
            public bool constant = false;        // true=蓝灯常驻, false=绿灯关键词触发
            public bool disable = false;         // true=已禁用
            public int order = 100;              // insertion_order：越小越靠前，越大越靠后
            public int position = 1;             // 0=角色前, 1=角色后, 4=场景上下文
            public int probability = 100;        // 0~100
            public bool useProbability = true;
            public bool caseSensitive = false;
            public List<string> charFilter = new List<string>();  // 酒馆 characterFilter.names（留空=所有角色生效）
            public bool charFilterExclude = false;                // true=排除这些角色，false=仅限这些角色
        }

        private class WbBook
        {
            public string fileName = "";         // 位于 worldbooks/ 下的文件名（含 .json）
            public string name = "";             // 展示书名
            public bool enabled = true;
            public List<WbEntry> entries = new List<WbEntry>();
        }

        private readonly List<WbBook> wbBooks = new List<WbBook>();
        private bool wbLoaded = false;
        private int wbBudgetChars = 0;           // 0 = 不限制字数（全量注入）；>0 时按上限截断
        private bool wbAuOnlyMode = false;       // true = AU 模式（全局暂停所有联系人的手写人设，只读世界书）

        // UI 状态
        private int wbView = 0;                  // 0=书架列表, 1=条目列表, 2=条目编辑, 3=触发测试与设置
        private int wbSelBook = -1;
        private int wbSelEntry = -1;
        private Vector2 wbScroll0, wbScroll1, wbScroll2, wbScroll3;
        private string wbSearch = "";
        private string wbToast = "";
        private float wbToastUntil = 0f;
        private int wbDelBookConfirm = -1;
        private float wbDelBookUntil = 0f;
        private bool wbDelEntryConfirm = false;
        private float wbDelEntryUntil = 0f;
        private string wbNewBookName = "";
        private bool wbCreatingBook = false;
        private string wbTestInput = "";

        // 编辑页临时字符串缓存（避免每次按键反复 Split/Join）
        private string wbEdComment = "";
        private string wbEdContent = "";
        private string wbEdKeys = "";
        private string wbEdSecKeys = "";
        private string wbEdOrder = "100";
        private string wbEdProb = "100";
        private bool wbEdConstant = false;
        private bool wbEdDisable = false;
        private bool wbEdSelective = false;
        private int wbEdSecLogic = 0;
        private int wbEdPos = 1;
        private bool wbEdCase = false;
        private string wbEdCharFilter = "";
        private bool wbEdCharExclude = false;

        // ================= 路径与持久化 =================

        private string WbDir()
        {
            string d = Path.Combine(DataRoot, "worldbooks");
            try { if (!Directory.Exists(d)) Directory.CreateDirectory(d); } catch { }
            return d;
        }

        private string WbMetaPath()
        {
            return Path.Combine(WbDir(), "_meta.json");
        }

        private void WbShowToast(string msg)
        {
            wbToast = msg ?? "";
            wbToastUntil = Time.realtimeSinceStartup + 4f;
        }

        private void WbEnsureLoaded()
        {
            if (wbLoaded) return;
            WbReloadAll();
        }

        private void WbReloadAll()
        {
            wbLoaded = true;
            wbBooks.Clear();

            // 1) 读 _meta.json（各书开关与全局预算）
            Dictionary<string, bool> enMap = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string mp = WbMetaPath();
                if (File.Exists(mp))
                {
                    JObject mo = JObject.Parse(File.ReadAllText(mp, Encoding.UTF8));
                    if (mo["budget"] != null)
                    {
                        int b = (int)mo["budget"];
                        wbBudgetChars = (b <= 0 || b == 2800) ? 0 : Mathf.Clamp(b, 400, 50000);
                    }
                    if (mo["auOnly"] != null && mo["auOnly"].Type == JTokenType.Boolean)
                        wbAuOnlyMode = (bool)mo["auOnly"];
                    JObject booksObj = mo["enabled"] as JObject;
                    if (booksObj != null)
                    {
                        foreach (KeyValuePair<string, JToken> kv in booksObj)
                            if (kv.Value != null && kv.Value.Type == JTokenType.Boolean)
                                enMap[kv.Key] = (bool)kv.Value;
                    }
                }
            }
            catch (Exception e) { Logger.LogWarning("[WB] load meta: " + e.Message); }

            // 2) 扫描 worldbooks/*.json
            try
            {
                string dir = WbDir();
                string[] files = Directory.GetFiles(dir, "*.json");
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < files.Length; i++)
                {
                    string fn = Path.GetFileName(files[i]);
                    if (string.Equals(fn, "_meta.json", StringComparison.OrdinalIgnoreCase)) continue;
                    WbBook bk = WbParseFile(files[i]);
                    if (bk == null) continue;
                    bool en;
                    bk.enabled = enMap.TryGetValue(bk.fileName, out en) ? en : true;
                    wbBooks.Add(bk);
                }
            }
            catch (Exception e) { Logger.LogWarning("[WB] scan dir: " + e.Message); }
        }

        private void WbSaveMeta()
        {
            try
            {
                JObject mo = new JObject();
                mo["budget"] = wbBudgetChars;
                mo["auOnly"] = wbAuOnlyMode;
                JObject en = new JObject();
                for (int i = 0; i < wbBooks.Count; i++)
                    en[wbBooks[i].fileName] = wbBooks[i].enabled;
                mo["enabled"] = en;
                WriteJsonAtomic(WbMetaPath(), mo.ToString());
            }
            catch (Exception e) { Logger.LogWarning("[WB] save meta: " + e.Message); }
        }

        private void WbSaveBook(WbBook bk)
        {
            if (bk == null || string.IsNullOrEmpty(bk.fileName)) return;
            try
            {
                // 按标准酒馆（SillyTavern）World Info JSON 结构写出，可直接再导回酒馆
                JObject root = new JObject();
                JObject entriesObj = new JObject();
                for (int i = 0; i < bk.entries.Count; i++)
                {
                    WbEntry e = bk.entries[i];
                    e.uid = i;
                    JObject eo = new JObject();
                    eo["uid"] = e.uid;
                    eo["key"] = WbListToJArray(e.key);
                    eo["keysecondary"] = WbListToJArray(e.keysecondary);
                    eo["comment"] = e.comment ?? "";
                    eo["content"] = e.content ?? "";
                    eo["constant"] = e.constant;
                    eo["selective"] = e.selective;
                    eo["selectiveLogic"] = e.selectiveLogic;
                    eo["order"] = e.order;
                    eo["position"] = e.position;
                    eo["disable"] = e.disable;
                    eo["probability"] = e.probability;
                    eo["useProbability"] = e.useProbability;
                    eo["caseSensitive"] = e.caseSensitive;
                    if (e.charFilter != null && e.charFilter.Count > 0)
                    {
                        JObject cf = new JObject();
                        cf["isExclude"] = e.charFilterExclude;
                        cf["names"] = WbListToJArray(e.charFilter);
                        cf["tags"] = new JArray();
                        eo["characterFilter"] = cf;
                    }
                    entriesObj[i.ToString()] = eo;
                }
                root["entries"] = entriesObj;
                string path = Path.Combine(WbDir(), bk.fileName);
                WriteJsonAtomic(path, root.ToString());
            }
            catch (Exception e) { Logger.LogWarning("[WB] save book: " + e.Message); }
        }

        private static JArray WbListToJArray(List<string> list)
        {
            JArray arr = new JArray();
            if (list != null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    string s = list[i] == null ? "" : list[i].Trim();
                    if (s.Length > 0) arr.Add(s);
                }
            }
            return arr;
        }

        private WbBook WbParseFile(string fullPath)
        {
            try
            {
                string raw = File.ReadAllText(fullPath, Encoding.UTF8);
                JObject root = JObject.Parse(raw);
                WbBook bk = new WbBook();
                bk.fileName = Path.GetFileName(fullPath);
                bk.name = Path.GetFileNameWithoutExtension(fullPath);

                // 兼容三种常见结构：
                // 1) SillyTavern 标准: { "entries": { "0": {...}, "1": {...} } }
                // 2) 数组形式: { "entries": [ {...}, {...} ] }
                // 3) V2 角色卡内嵌: { "character_book": { "name": "...", "entries": [...] } } 或 data.character_book
                JToken entriesTok = root["entries"];
                if (entriesTok == null && root["character_book"] is JObject)
                {
                    JObject cb = (JObject)root["character_book"];
                    if (cb["name"] != null && !string.IsNullOrEmpty((string)cb["name"]))
                        bk.name = ((string)cb["name"]).Trim();
                    entriesTok = cb["entries"];
                }
                if (entriesTok == null && root["data"] is JObject && root["data"]["character_book"] is JObject)
                {
                    JObject cb = (JObject)root["data"]["character_book"];
                    if (cb["name"] != null && !string.IsNullOrEmpty((string)cb["name"]))
                        bk.name = ((string)cb["name"]).Trim();
                    entriesTok = cb["entries"];
                }

                if (entriesTok is JObject)
                {
                    foreach (KeyValuePair<string, JToken> kv in (JObject)entriesTok)
                    {
                        JObject eo = kv.Value as JObject;
                        if (eo != null) bk.entries.Add(WbParseEntry(eo, bk.entries.Count));
                    }
                }
                else if (entriesTok is JArray)
                {
                    JArray arr = (JArray)entriesTok;
                    for (int i = 0; i < arr.Count; i++)
                    {
                        JObject eo = arr[i] as JObject;
                        if (eo != null) bk.entries.Add(WbParseEntry(eo, bk.entries.Count));
                    }
                }

                bk.entries.Sort(delegate(WbEntry a, WbEntry b)
                {
                    int c = a.uid.CompareTo(b.uid);
                    return c != 0 ? c : a.order.CompareTo(b.order);
                });
                return bk;
            }
            catch (Exception e)
            {
                Logger.LogWarning("[WB] parse fail " + fullPath + ": " + e.Message);
                return null;
            }
        }

        private static WbEntry WbParseEntry(JObject eo, int fallbackUid)
        {
            WbEntry e = new WbEntry();
            e.uid = WbInt(eo, "uid", WbInt(eo, "id", fallbackUid));
            e.comment = WbStr(eo, "comment", WbStr(eo, "name", ""));
            e.content = WbStr(eo, "content", "");
            e.key = WbStrList(eo["key"] ?? eo["keys"]);
            e.keysecondary = WbStrList(eo["keysecondary"] ?? eo["secondary_keys"]);
            e.constant = WbBool(eo, "constant", false);
            e.selective = WbBool(eo, "selective", e.keysecondary.Count > 0);
            e.selectiveLogic = Mathf.Clamp(WbInt(eo, "selectiveLogic", 0), 0, 3);
            if (eo["disable"] != null) e.disable = WbBool(eo, "disable", false);
            else if (eo["enabled"] != null) e.disable = !WbBool(eo, "enabled", true);
            else e.disable = false;

            e.order = WbInt(eo, "order", WbInt(eo, "insertion_order", 100));
            // 位置兼容：酒馆数字 0=before_char, 1=after_char, 4=depth；V2 字符串 "before_char"/"after_char"
            if (eo["position"] != null && eo["position"].Type == JTokenType.String)
            {
                string ps = ((string)eo["position"]).ToLowerInvariant();
                e.position = ps.Contains("before") ? 0 : 1;
            }
            else
            {
                int pos = WbInt(eo, "position", 1);
                if (pos == 0 || pos == 2 || pos == 5) e.position = 0;
                else if (pos == 4) e.position = 4;
                else e.position = 1;
            }
            e.probability = Mathf.Clamp(WbInt(eo, "probability", 100), 0, 100);
            e.useProbability = WbBool(eo, "useProbability", true);
            e.caseSensitive = WbBool(eo, "caseSensitive", WbBool(eo, "case_sensitive", false));
            JObject cfObj = eo["characterFilter"] as JObject;
            if (cfObj != null)
            {
                e.charFilterExclude = WbBool(cfObj, "isExclude", false);
                e.charFilter = WbStrList(cfObj["names"]);
            }
            return e;
        }

        private static string WbStr(JObject o, string k, string def)
        {
            if (o == null || o[k] == null || o[k].Type == JTokenType.Null) return def;
            return (string)o[k];
        }

        private static int WbInt(JObject o, string k, int def)
        {
            if (o == null || o[k] == null || o[k].Type == JTokenType.Null) return def;
            try { return (int)o[k]; } catch { return def; }
        }

        private static bool WbBool(JObject o, string k, bool def)
        {
            if (o == null || o[k] == null || o[k].Type == JTokenType.Null) return def;
            try { return (bool)o[k]; } catch { return def; }
        }

        private static List<string> WbStrList(JToken tok)
        {
            List<string> res = new List<string>();
            if (tok == null) return res;
            if (tok is JArray)
            {
                JArray arr = (JArray)tok;
                for (int i = 0; i < arr.Count; i++)
                {
                    if (arr[i] == null) continue;
                    string s = arr[i].ToString().Trim();
                    if (s.Length > 0) res.Add(s);
                }
            }
            else if (tok.Type == JTokenType.String)
            {
                string raw = (string)tok;
                if (!string.IsNullOrEmpty(raw))
                {
                    string[] parts = raw.Split(new char[] { ',', '，' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int i = 0; i < parts.Length; i++)
                    {
                        string s = parts[i].Trim();
                        if (s.Length > 0) res.Add(s);
                    }
                }
            }
            return res;
        }

        // 从原生文件选择框导入酒馆世界书 JSON
        private void WbImportFromFile(string srcPath)
        {
            try
            {
                WbEnsureLoaded();
                WbBook parsed = WbParseFile(srcPath);
                if (parsed == null)
                {
                    WbShowToast("解析失败：不是有效的酒馆世界书 JSON");
                    return;
                }
                string baseName = SanitizeFileName(Path.GetFileNameWithoutExtension(srcPath));
                if (string.IsNullOrEmpty(baseName)) baseName = "worldbook_" + DateTime.Now.ToString("HHmmss");
                string dstName = baseName + ".json";
                string dstPath = Path.Combine(WbDir(), dstName);
                int dup = 2;
                while (File.Exists(dstPath))
                {
                    dstName = baseName + "_" + dup + ".json";
                    dstPath = Path.Combine(WbDir(), dstName);
                    dup++;
                }
                parsed.fileName = dstName;
                parsed.name = Path.GetFileNameWithoutExtension(dstName);
                parsed.enabled = true;
                WbSaveBook(parsed);
                wbBooks.Add(parsed);
                WbSaveMeta();
                WbShowToast("已导入「" + parsed.name + "」（" + parsed.entries.Count + " 条）");
                Logger.LogInfo("[WB] imported " + dstName + " entries=" + parsed.entries.Count);
            }
            catch (Exception e)
            {
                WbShowToast("导入失败：" + e.Message);
                Logger.LogWarning("[WB] import fail: " + e.Message);
            }
        }

        private static string SanitizeFileName(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            char[] bad = Path.GetInvalidFileNameChars();
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                bool ok = true;
                for (int j = 0; j < bad.Length; j++) if (ch == bad[j]) { ok = false; break; }
                if (ok) sb.Append(ch);
            }
            return sb.ToString().Trim();
        }

        // ================= 触发匹配与宏替换引擎 =================

        private static bool WbMatchOneKey(string text, string key, bool caseSensitive)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(key)) return false;
            string k = key.Trim();
            if (k.Length == 0) return false;
            // 支持酒馆 /regex/i 简单正则语法
            if (k.Length >= 3 && k[0] == '/')
            {
                int last = k.LastIndexOf('/');
                if (last > 1)
                {
                    string pat = k.Substring(1, last - 1);
                    string flags = k.Substring(last + 1);
                    try
                    {
                        RegexOptions opt = RegexOptions.None;
                        if (flags.IndexOf('i') >= 0 || !caseSensitive) opt |= RegexOptions.IgnoreCase;
                        return Regex.IsMatch(text, pat, opt);
                    }
                    catch { return false; }
                }
            }
            return text.IndexOf(k, caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool WbEntryMatches(WbEntry e, string scanText, string[] activeChars, bool checkProb)
        {
            if (e == null || e.disable) return false;
            if (string.IsNullOrEmpty(e.content) || e.content.Trim().Length == 0) return false;

            // 酒馆 characterFilter（限定生效角色 / 排除角色）
            if (e.charFilter != null && e.charFilter.Count > 0 && activeChars != null && activeChars.Length > 0)
            {
                bool charHit = false;
                for (int i = 0; i < activeChars.Length && !charHit; i++)
                {
                    string ac = activeChars[i];
                    if (string.IsNullOrEmpty(ac)) continue;
                    for (int j = 0; j < e.charFilter.Count; j++)
                    {
                        if (string.Equals(ac.Trim(), e.charFilter[j].Trim(), StringComparison.OrdinalIgnoreCase))
                        { charHit = true; break; }
                    }
                }
                if (!e.charFilterExclude && !charHit) return false;
                if (e.charFilterExclude && charHit) return false;
            }

            if (!e.constant)
            {
                if (e.key == null || e.key.Count == 0) return false;
                bool priHit = false;
                for (int i = 0; i < e.key.Count; i++)
                {
                    if (WbMatchOneKey(scanText, e.key[i], e.caseSensitive)) { priHit = true; break; }
                }
                if (!priHit) return false;

                if (e.selective && e.keysecondary != null && e.keysecondary.Count > 0)
                {
                    int hits = 0;
                    for (int i = 0; i < e.keysecondary.Count; i++)
                        if (WbMatchOneKey(scanText, e.keysecondary[i], e.caseSensitive)) hits++;
                    int total = e.keysecondary.Count;
                    if (e.selectiveLogic == 0 && hits == 0) return false;           // AND ANY
                    if (e.selectiveLogic == 1 && hits == total) return false;       // NOT ALL
                    if (e.selectiveLogic == 2 && hits > 0) return false;            // NOT ANY
                    if (e.selectiveLogic == 3 && hits < total) return false;        // AND ALL
                }
            }
            if (checkProb && e.useProbability && e.probability < 100)
            {
                if (e.probability <= 0) return false;
                if (UnityEngine.Random.Range(0, 100) >= e.probability) return false;
            }
            return true;
        }

        private string WbApplyMacros(string content, string charName)
        {
            if (string.IsNullOrEmpty(content)) return "";
            string s = content;
            string u = MeName;
            string c = string.IsNullOrEmpty(charName) ? "" : charName;
            s = Regex.Replace(s, @"\{\{user\}\}", u, RegexOptions.IgnoreCase);
            if (c.Length > 0) s = Regex.Replace(s, @"\{\{char\}\}", c, RegexOptions.IgnoreCase);
            return s.Trim();
        }

        // posFilter: -1=全部位置, 0=角色前, 1=角色后, 4=场景上下文
        private string WbCollectBlock(string scanText, string charName, int posFilter, bool checkProb, List<string> matchedTitles, string[] activeChars = null)
        {
            WbEnsureLoaded();
            if (activeChars == null && !string.IsNullOrEmpty(charName))
                activeChars = new string[] { charName };
            List<WbEntry> hits = new List<WbEntry>();
            for (int bi = 0; bi < wbBooks.Count; bi++)
            {
                WbBook bk = wbBooks[bi];
                if (bk == null || !bk.enabled) continue;
                for (int ei = 0; ei < bk.entries.Count; ei++)
                {
                    WbEntry e = bk.entries[ei];
                    if (posFilter >= 0 && e.position != posFilter) continue;
                    if (WbEntryMatches(e, scanText ?? "", activeChars, checkProb)) hits.Add(e);
                }
            }
            if (hits.Count == 0) return "";
            hits.Sort(delegate(WbEntry a, WbEntry b)
            {
                int c = a.order.CompareTo(b.order);
                return c != 0 ? c : a.uid.CompareTo(b.uid);
            });

            StringBuilder sb = new StringBuilder();
            int used = 0;
            for (int i = 0; i < hits.Count; i++)
            {
                string body = WbApplyMacros(hits[i].content, charName);
                if (body.Length == 0) continue;
                if (wbBudgetChars > 0 && used > 0 && used + body.Length > wbBudgetChars) break;
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(body);
                used += body.Length;
                if (matchedTitles != null)
                {
                    string tt = string.IsNullOrEmpty(hits[i].comment) ? ("条目#" + hits[i].uid) : hits[i].comment;
                    matchedTitles.Add((hits[i].constant ? "🔵 " : "🟢 ") + tt);
                }
            }
            if (sb.Length == 0) return "";
            return "【世界书设定】\n" + sb.ToString() + "\n";
        }

        // 统计已启用世界书数量（供主屏图标或副标题使用）
        private int WbEnabledBookCount()
        {
            if (!wbLoaded) return 0;
            int n = 0;
            for (int i = 0; i < wbBooks.Count; i++) if (wbBooks[i].enabled) n++;
            return n;
        }

        // ================= ESC / 返回路由 =================

        private void WbLeavePage()
        {
            if (wbView == 2) { wbView = 1; return; }
            if (wbView == 1 || wbView == 3) { wbView = 0; return; }
            page = 0;
        }

        private void WbOpenEntryEditor(int bookIdx, int entryIdx)
        {
            if (bookIdx < 0 || bookIdx >= wbBooks.Count) return;
            WbBook bk = wbBooks[bookIdx];
            if (entryIdx < 0 || entryIdx >= bk.entries.Count) return;
            WbEntry e = bk.entries[entryIdx];
            wbSelBook = bookIdx;
            wbSelEntry = entryIdx;
            wbEdComment = e.comment ?? "";
            wbEdContent = e.content ?? "";
            wbEdKeys = string.Join(", ", e.key.ToArray());
            wbEdSecKeys = string.Join(", ", e.keysecondary.ToArray());
            wbEdOrder = e.order.ToString();
            wbEdProb = e.probability.ToString();
            wbEdConstant = e.constant;
            wbEdDisable = e.disable;
            wbEdSelective = e.selective;
            wbEdSecLogic = e.selectiveLogic;
            wbEdPos = e.position;
            wbEdCase = e.caseSensitive;
            wbEdCharFilter = (e.charFilter != null && e.charFilter.Count > 0) ? string.Join(", ", e.charFilter.ToArray()) : "";
            wbEdCharExclude = e.charFilterExclude;
            wbDelEntryConfirm = false;
            wbScroll2 = Vector2.zero;
            wbView = 2;
        }

        // ================= UI 绘制（page = 28） =================

        private void DrawWorldbookPage(float top)
        {
            ApBg();
            BuildAppUi();
            WbEnsureLoaded();

            if (wbView == 2) DrawWbEntryEditor(top);
            else if (wbView == 1) DrawWbEntries(top);
            else if (wbView == 3) DrawWbTestAndSettings(top);
            else DrawWbBooks(top);

            // 顶部 Toast 提示条
            if (!string.IsNullOrEmpty(wbToast) && Time.realtimeSinceStartup < wbToastUntil)
            {
                float px = PanelRect.x + PAD;
                float pw = PW - PAD * 2f;
                Rect tr = new Rect(px + 12f, PanelRect.y + H - 62f, pw - 24f, 30f);
                ApFill(tr, 15f, WxAcc);
                GUI.Label(tr, wbToast, St(11, WxOnAcc, TextAnchor.MiddleCenter, false));
            }
        }

        // ---------- 视图 0：世界书列表 ----------
        private void DrawWbBooks(float top)
        {
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            float y = top + 6f;

            int enCnt = WbEnabledBookCount();
            ApBack(y, "世界书", "兼容酒馆 JSON · 已启用 " + enCnt + "/" + wbBooks.Count + " 本", delegate { page = 0; });

            // 右上角：导入酒馆 JSON 按钮
            Rect impR = new Rect(px + pw - 74f, y + 6f, 74f, 28f);
            ApFill(impR, 14f, WxAcc);
            GUI.Label(impR, "+ 导入", St(11, WxOnAcc, TextAnchor.MiddleCenter, true));
            if (GUI.Button(impR, GUIContent.none, GUIStyle.none))
                StartNativePickFor(6);
            y += 52f;

            // 工具条：新建世界书 / 触发测试 / 刷新目录
            float bw3 = (pw - 12f) / 3f;
            ApButton(new Rect(px, y, bw3, 30f), wbCreatingBook ? "取消新建" : "+ 新建空白书", delegate
            {
                wbCreatingBook = !wbCreatingBook;
                wbNewBookName = "";
            }, false);
            ApButton(new Rect(px + bw3 + 6f, y, bw3, 30f), "触发测试/设置", delegate
            {
                wbView = 3;
                wbScroll3 = Vector2.zero;
            }, false);
            ApButton(new Rect(px + (bw3 + 6f) * 2f, y, bw3, 30f), "刷新目录", delegate
            {
                WbReloadAll();
                WbShowToast("已重新扫描 worldbooks 目录");
            }, false);
            y += 38f;

            // 内联新建书名输入框
            if (wbCreatingBook)
            {
                ApCard(new Rect(px, y, pw, 44f));
                Rect nbR = new Rect(px + 10f, y + 6f, pw - 84f, 32f);
                wbNewBookName = GUI.TextField(nbR, wbNewBookName ?? "", 30, apInput);
                if (string.IsNullOrEmpty(wbNewBookName))
                    GUI.Label(new Rect(nbR.x + 2f, nbR.y, nbR.width, nbR.height), "输入世界书名称…",
                        St(12, WxSub, TextAnchor.MiddleLeft, false));
                ApButton(new Rect(px + pw - 68f, y + 7f, 60f, 30f), "创建", delegate
                {
                    string nm = SanitizeFileName(wbNewBookName);
                    if (string.IsNullOrEmpty(nm)) { WbShowToast("请输入书名"); return; }
                    string fn = nm + ".json";
                    int dup = 2;
                    while (File.Exists(Path.Combine(WbDir(), fn))) { fn = nm + "_" + dup + ".json"; dup++; }
                    WbBook nb = new WbBook();
                    nb.fileName = fn;
                    nb.name = Path.GetFileNameWithoutExtension(fn);
                    nb.enabled = true;
                    WbSaveBook(nb);
                    wbBooks.Add(nb);
                    WbSaveMeta();
                    wbCreatingBook = false;
                    wbNewBookName = "";
                    WbShowToast("已创建「" + nb.name + "」");
                }, true);
                y += 52f;
            }

            float listH = PanelRect.y + H - y - 22f;
            if (wbBooks.Count == 0)
            {
                ApEmpty(new Rect(px, y + 10f, pw, 220f), "book-user", "还没有世界书",
                    "点右上角「+ 导入」直接导入酒馆 World Info JSON，或把 .json 放进 ParaAIChat.data/worldbooks/");
                return;
            }

            float rowH = 74f;
            float contentH = wbBooks.Count * (rowH + 8f) + 6f;
            float cw = pw;
            wbScroll0 = GUI.BeginScrollView(new Rect(px, y, pw, listH), wbScroll0,
                new Rect(0f, 0f, cw, Mathf.Max(contentH, listH)),
                false, false, GUIStyle.none, GUIStyle.none);
            float cy = 0f;
            for (int i = 0; i < wbBooks.Count; i++)
            {
                WbBook bk = wbBooks[i];
                int blueCnt = 0, greenCnt = 0;
                for (int k = 0; k < bk.entries.Count; k++)
                {
                    if (bk.entries[k].disable) continue;
                    if (bk.entries[k].constant) blueCnt++; else greenCnt++;
                }

                Rect cr = new Rect(0f, cy, cw, rowH);
                ApCard(cr);

                // 左侧点击进入条目列表（避开右侧开关与删除图标）
                Rect hitL = new Rect(cr.x, cr.y, cw - 104f, rowH);
                if (GUI.Button(hitL, GUIContent.none, GUIStyle.none))
                {
                    wbSelBook = i;
                    wbSearch = "";
                    wbScroll1 = Vector2.zero;
                    wbView = 1;
                }

                GUI.Label(new Rect(cr.x + 14f, cr.y + 12f, cw - 120f, 22f),
                    WxClip(bk.name, 16), St(14, bk.enabled ? WxInk : WxSub, TextAnchor.MiddleLeft, true));
                GUI.Label(new Rect(cr.x + 14f, cr.y + 38f, cw - 120f, 20f),
                    "共 " + bk.entries.Count + " 条 · 蓝灯 " + blueCnt + " · 绿灯 " + greenCnt,
                    St(11, WxSub, TextAnchor.MiddleLeft, false));

                // 滑动开关
                ApSwitch(new Rect(cr.x + cw - 98f, cr.y + 23f, 46f, 28f), bk.enabled, delegate(bool v)
                {
                    bk.enabled = v;
                    WbSaveMeta();
                }, "wb_bk_" + bk.fileName);

                // 删除图标按钮（二次确认：点击变红勾）
                bool delArmed = (wbDelBookConfirm == i && Time.realtimeSinceStartup < wbDelBookUntil);
                Rect delR = new Rect(cr.x + cw - 42f, cr.y + 21f, 32f, 32f);
                ApFill(delR, 16f, delArmed ? C(0.86f, 0.22f, 0.26f) : WxCardBg2());
                IcDraw(new Rect(delR.x + 8f, delR.y + 8f, 16f, 16f),
                    delArmed ? "check" : "trash", delArmed ? Color.white : WxSub);
                if (GUI.Button(delR, GUIContent.none, GUIStyle.none))
                {
                    if (delArmed)
                    {
                        try { File.Delete(Path.Combine(WbDir(), bk.fileName)); } catch { }
                        wbBooks.RemoveAt(i);
                        wbDelBookConfirm = -1;
                        WbSaveMeta();
                        WbShowToast("已删除「" + bk.name + "」");
                        break;
                    }
                    else
                    {
                        wbDelBookConfirm = i;
                        wbDelBookUntil = Time.realtimeSinceStartup + 3.5f;
                    }
                }

                cy += rowH + 8f;
            }
            GUI.EndScrollView();
        }

        // ---------- 视图 1：某本书的条目列表 ----------
        private void DrawWbEntries(float top)
        {
            if (wbSelBook < 0 || wbSelBook >= wbBooks.Count) { wbView = 0; return; }
            WbBook bk = wbBooks[wbSelBook];
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            float y = top + 6f;

            ApBack(y, WxClip(bk.name, 12), "共 " + bk.entries.Count + " 条 · 点条目编辑", delegate { wbView = 0; });

            Rect addR = new Rect(px + pw - 74f, y + 6f, 74f, 28f);
            ApFill(addR, 14f, WxAcc);
            GUI.Label(addR, "+ 新条目", St(11, WxOnAcc, TextAnchor.MiddleCenter, true));
            if (GUI.Button(addR, GUIContent.none, GUIStyle.none))
            {
                WbEntry ne = new WbEntry();
                ne.uid = bk.entries.Count;
                ne.comment = "新设定条目";
                ne.constant = false;
                ne.order = 100;
                ne.position = 1;
                bk.entries.Add(ne);
                WbSaveBook(bk);
                WbOpenEntryEditor(wbSelBook, bk.entries.Count - 1);
                return;
            }
            y += 52f;

            // 搜索框（大世界书快速按标题/关键词过滤）
            Rect sR = new Rect(px, y, pw, 34f);
            ApField(sR, 17f, false);
            IcDraw(new Rect(sR.x + 11f, sR.y + 9f, 16f, 16f), "search", WxSub);
            wbSearch = GUI.TextField(new Rect(sR.x + 34f, sR.y + 3f, sR.width - 44f, 28f), wbSearch ?? "", 40, apInput);
            if (string.IsNullOrEmpty(wbSearch))
                GUI.Label(new Rect(sR.x + 36f, sR.y, sR.width - 48f, sR.height), "搜标题或关键词…",
                    St(12, WxSub, TextAnchor.MiddleLeft, false));
            y += 42f;

            string q = (wbSearch ?? "").Trim();
            List<int> shown = new List<int>();
            for (int i = 0; i < bk.entries.Count; i++)
            {
                WbEntry e = bk.entries[i];
                if (q.Length > 0)
                {
                    bool hit = (e.comment != null && e.comment.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                            || (e.content != null && e.content.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (!hit && e.key != null)
                        for (int k = 0; k < e.key.Count; k++)
                            if (e.key[k].IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) { hit = true; break; }
                    if (!hit) continue;
                }
                shown.Add(i);
            }

            float listH = PanelRect.y + H - y - 22f;
            if (shown.Count == 0)
            {
                ApEmpty(new Rect(px, y + 12f, pw, 180f), "book-user",
                    q.Length > 0 ? "没有匹配的条目" : "这本书还是空的",
                    q.Length > 0 ? "换个词搜搜看" : "点右上角「+ 新条目」添加第一条世界观设定");
                return;
            }

            float rowH = 68f;
            float contentH = shown.Count * (rowH + 7f) + 6f;
            float cw = pw;
            wbScroll1 = GUI.BeginScrollView(new Rect(px, y, pw, listH), wbScroll1,
                new Rect(0f, 0f, cw, Mathf.Max(contentH, listH)),
                false, false, GUIStyle.none, GUIStyle.none);
            float cy = 0f;
            for (int si = 0; si < shown.Count; si++)
            {
                int idx = shown[si];
                WbEntry e = bk.entries[idx];
                Rect cr = new Rect(0f, cy, cw, rowH);
                ApCard(cr);

                // 点左侧进编辑
                if (GUI.Button(new Rect(cr.x, cr.y, cw - 62f, rowH), GUIContent.none, GUIStyle.none))
                {
                    WbOpenEntryEditor(wbSelBook, idx);
                    GUI.EndScrollView();
                    return;
                }

                // 蓝灯/绿灯状态点
                Color lamp = e.disable ? WxSub
                    : (e.constant ? C(0.24f, 0.56f, 0.96f) : C(0.18f, 0.78f, 0.48f));
                ApFill(new Rect(cr.x + 12f, cr.y + 18f, 10f, 10f), 5f, lamp);

                string title = string.IsNullOrEmpty(e.comment) ? ("条目 #" + e.uid) : e.comment;
                GUI.Label(new Rect(cr.x + 28f, cr.y + 10f, cw - 96f, 22f),
                    WxClip(title, 17), St(13, e.disable ? WxSub : WxInk, TextAnchor.MiddleLeft, true));

                string posTag = e.position == 0 ? "前" : (e.position == 4 ? "深" : "后");
                string sub = e.constant
                    ? ("常驻 · " + posTag + " · 权重" + e.order)
                    : ("词: " + WxClip(string.Join(",", e.key.ToArray()), 16) + " · " + posTag);
                GUI.Label(new Rect(cr.x + 28f, cr.y + 36f, cw - 96f, 20f),
                    sub, St(11, WxSub, TextAnchor.MiddleLeft, false));

                // 右侧滑动开关
                ApSwitch(new Rect(cr.x + cw - 58f, cr.y + 20f, 46f, 28f), !e.disable, delegate(bool v)
                {
                    e.disable = !v;
                    WbSaveBook(bk);
                }, "wb_en_" + bk.fileName + "_" + idx);

                cy += rowH + 7f;
            }
            GUI.EndScrollView();
        }

        // ---------- 视图 2：条目编辑页 ----------
        private void DrawWbEntryEditor(float top)
        {
            if (wbSelBook < 0 || wbSelBook >= wbBooks.Count) { wbView = 0; return; }
            WbBook bk = wbBooks[wbSelBook];
            if (wbSelEntry < 0 || wbSelEntry >= bk.entries.Count) { wbView = 1; return; }

            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            float y = top + 6f;

            ApBack(y, "编辑条目", bk.name + " · 支持 {{user}} / {{char}}", delegate { wbView = 1; });
            y += 52f;

            float viewH = PanelRect.y + H - y - 62f;
            float cw = pw;
            if (members.Count == 0) Refresh();
            // 收集可供勾选的市民候选（当前家庭市民 + 既有 characterFilter 中已有的其他名字）
            List<string> cfSelected = WbSplitKeys(wbEdCharFilter);
            List<string> cfPool = new List<string>();
            for (int i = 0; i < members.Count; i++)
            {
                string mn = NameOf(members[i]);
                if (!string.IsNullOrEmpty(mn) && !WbListHas(cfPool, mn)) cfPool.Add(mn);
            }
            for (int i = 0; i < cfSelected.Count; i++)
            {
                if (!WbListHas(cfPool, cfSelected[i])) cfPool.Add(cfSelected[i]);
            }
            int chipCols = 3;
            int chipCount = cfPool.Count + 1;   // +1 给「全部生效」按钮
            int chipRows = (chipCount + chipCols - 1) / chipCols;
            float cfExtraH = chipRows * 32f + 10f;

            if (sArea == null) BuildDataStyles();
            sArea.normal.textColor = WxInk;
            sArea.fontSize = 12;
            float bodyTextH = sArea.CalcHeight(new GUIContent(wbEdContent ?? ""), cw - 20f);
            float bodyBoxH = Mathf.Max(200f, bodyTextH + 36f);
            float baseH = (wbEdConstant ? 365f : 490f) + cfExtraH;
            float contentH = baseH + bodyBoxH + 16f;

            wbScroll2 = GUI.BeginScrollView(new Rect(px, y, pw, viewH), wbScroll2,
                new Rect(0f, 0f, cw, Mathf.Max(contentH, viewH)),
                false, false, GUIStyle.none, GUIStyle.none);
            float cy = 0f;

            // 1) 标题
            ApSection(0f, cy, "条目标题"); cy += 20f;
            ApCard(new Rect(0f, cy, cw, 38f));
            wbEdComment = GUI.TextField(new Rect(10f, cy + 4f, cw - 20f, 30f), wbEdComment ?? "", 60, apInput);
            cy += 46f;

            // 2) 触发模式（蓝灯常驻 / 绿灯关键词）+ 启用滑动开关
            float halfW = (cw - 8f) * 0.5f;
            ApSection(0f, cy, "触发模式");
            ApSection(cw - 84f, cy, "启用条目");
            cy += 20f;
            ApSeg(new Rect(0f, cy, cw - 92f, 30f), new string[] { "蓝灯常驻", "绿灯触发" }, wbEdConstant ? 0 : 1,
                delegate(int v) { wbEdConstant = (v == 0); });
            ApSwitch(new Rect(cw - 56f, cy + 2f, 46f, 26f), !wbEdDisable,
                delegate(bool v) { wbEdDisable = !v; }, "wb_ed_en");
            cy += 38f;

            // 3) 注入位置 + 排序权重 + 概率
            ApSection(0f, cy, "注入位置"); cy += 20f;
            int posSel = wbEdPos == 0 ? 0 : (wbEdPos == 4 ? 2 : 1);
            ApSeg(new Rect(0f, cy, cw, 30f), new string[] { "角色设定前", "角色设定后", "场景上下文" }, posSel,
                delegate(int v) { wbEdPos = v == 0 ? 0 : (v == 2 ? 4 : 1); });
            cy += 38f;

            ApSection(0f, cy, "排序权重 (order)");
            ApSection(halfW + 8f, cy, "触发概率 (0-100%)");
            cy += 20f;
            ApCard(new Rect(0f, cy, halfW, 34f));
            wbEdOrder = GUI.TextField(new Rect(10f, cy + 2f, halfW - 20f, 30f), wbEdOrder ?? "100", 8, apInput);
            ApCard(new Rect(halfW + 8f, cy, halfW, 34f));
            wbEdProb = GUI.TextField(new Rect(halfW + 18f, cy + 2f, halfW - 20f, 30f), wbEdProb ?? "100", 4, apInput);
            cy += 42f;

            // 4) 关键词（仅绿灯时显示）
            if (!wbEdConstant)
            {
                ApSection(0f, cy, "主关键词（逗号分隔，支持 /正则/i）"); cy += 20f;
                ApCard(new Rect(0f, cy, cw, 38f));
                wbEdKeys = GUI.TextField(new Rect(10f, cy + 4f, cw - 20f, 30f), wbEdKeys ?? "", 300, apInput);
                cy += 46f;

                ApSection(0f, cy, "副关键词（选填，逗号分隔）"); cy += 20f;
                ApCard(new Rect(0f, cy, cw, 36f));
                wbEdSecKeys = GUI.TextField(new Rect(10f, cy + 3f, cw - 20f, 30f), wbEdSecKeys ?? "", 200, apInput);
                cy += 42f;

                ApSeg(new Rect(0f, cy, cw, 28f), new string[] { "AND 任一", "NOT 全中", "NOT 任一", "AND 全部" }, wbEdSecLogic,
                    delegate(int v) { wbEdSecLogic = v; });
                cy += 36f;
            }

            // 4.5) 酒馆 characterFilter：点选限定生效角色（免手写）
            string cfStatus = cfSelected.Count == 0
                ? "所有人"
                : ((wbEdCharExclude ? "排除 " : "仅限 ") + cfSelected.Count + " 人");
            ApSection(0f, cy, "限定生效角色（" + cfStatus + "）");
            ApSeg(new Rect(cw - 88f, cy - 4f, 88f, 24f), new string[] { "仅限", "排除" }, wbEdCharExclude ? 1 : 0,
                delegate(int v) { wbEdCharExclude = (v == 1); });
            cy += 24f;

            float chipW = (cw - (chipCols - 1) * 6f) / chipCols;
            for (int ci = 0; ci < chipCount; ci++)
            {
                int rr = ci / chipCols;
                int cc = ci % chipCols;
                Rect chR = new Rect(cc * (chipW + 6f), cy + rr * 32f, chipW, 26f);
                if (ci == 0)
                {
                    bool allOn = (cfSelected.Count == 0);
                    ApFill(chR, 13f, allOn ? WxAcc : WxCardBg2());
                    GUI.Label(chR, allOn ? "✓ 所有人" : "所有人",
                        St(11, allOn ? WxOnAcc : WxSub, TextAnchor.MiddleCenter, allOn));
                    if (GUI.Button(chR, GUIContent.none, GUIStyle.none))
                        wbEdCharFilter = "";
                }
                else
                {
                    string nm = cfPool[ci - 1];
                    bool picked = WbListHas(cfSelected, nm);
                    ApFill(chR, 13f, picked ? WxAcc : WxCardBg2());
                    GUI.Label(chR, (picked ? "✓ " : "") + WxClip(nm, 6),
                        St(11, picked ? WxOnAcc : WxInk, TextAnchor.MiddleCenter, picked));
                    if (GUI.Button(chR, GUIContent.none, GUIStyle.none))
                    {
                        if (picked) WbListRemove(cfSelected, nm);
                        else cfSelected.Add(nm);
                        wbEdCharFilter = string.Join(", ", cfSelected.ToArray());
                    }
                }
            }
            cy += chipRows * 32f + 10f;

            // 5) 设定正文（高度随文本自动撑开，整页平滑滚动不截断）
            ApSection(0f, cy, "设定正文（" + (wbEdContent == null ? 0 : wbEdContent.Length) + " 字）"); cy += 20f;
            Rect bodyBox = new Rect(0f, cy, cw, bodyBoxH);
            ApCard(bodyBox);
            wbEdContent = GUI.TextArea(new Rect(bodyBox.x + 10f, bodyBox.y + 8f, bodyBox.width - 20f, bodyBox.height - 16f),
                wbEdContent ?? "", 20000, sArea);
            cy += bodyBoxH + 12f;

            GUI.EndScrollView();

            // 底部按钮：删除图标 + 保存
            float botY = PanelRect.y + H - 52f;
            bool delArmed = wbDelEntryConfirm && Time.realtimeSinceStartup < wbDelEntryUntil;
            Rect delBtnR = new Rect(px, botY, 44f, 36f);
            ApFill(delBtnR, 12f, delArmed ? C(0.86f, 0.22f, 0.26f) : WxCardBg2());
            IcDraw(new Rect(delBtnR.x + 13f, delBtnR.y + 9f, 18f, 18f),
                delArmed ? "check" : "trash", delArmed ? Color.white : WxSub);
            if (GUI.Button(delBtnR, GUIContent.none, GUIStyle.none))
            {
                if (delArmed)
                {
                    bk.entries.RemoveAt(wbSelEntry);
                    WbSaveBook(bk);
                    wbDelEntryConfirm = false;
                    wbView = 1;
                    WbShowToast("已删除条目");
                }
                else
                {
                    wbDelEntryConfirm = true;
                    wbDelEntryUntil = Time.realtimeSinceStartup + 3.5f;
                    WbShowToast("再次点击绿色/红色对勾确认删除");
                }
            }

            ApButton(new Rect(px + 54f, botY, pw - 54f, 36f), "保存条目", delegate
            {
                WbEntry e = bk.entries[wbSelEntry];
                e.comment = (wbEdComment ?? "").Trim();
                e.content = wbEdContent ?? "";
                e.constant = wbEdConstant;
                e.disable = wbEdDisable;
                e.position = wbEdPos;
                e.caseSensitive = wbEdCase;
                e.key = WbSplitKeys(wbEdKeys);
                e.keysecondary = WbSplitKeys(wbEdSecKeys);
                e.selective = e.keysecondary.Count > 0;
                e.selectiveLogic = wbEdSecLogic;
                e.charFilter = WbSplitKeys(wbEdCharFilter);
                e.charFilterExclude = wbEdCharExclude;
                int ord;
                if (int.TryParse((wbEdOrder ?? "").Trim(), out ord)) e.order = ord;
                int pr;
                if (int.TryParse((wbEdProb ?? "").Trim(), out pr)) e.probability = Mathf.Clamp(pr, 0, 100);
                WbSaveBook(bk);
                wbView = 1;
                WbShowToast("条目已保存");
            }, true);
        }

        private static List<string> WbSplitKeys(string raw)
        {
            List<string> res = new List<string>();
            if (string.IsNullOrEmpty(raw)) return res;
            string[] parts = raw.Split(new char[] { ',', '，', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string s = parts[i].Trim();
                if (s.Length > 0) res.Add(s);
            }
            return res;
        }

        private static bool WbListHas(List<string> list, string name)
        {
            if (list == null || string.IsNullOrEmpty(name)) return false;
            for (int i = 0; i < list.Count; i++)
                if (string.Equals(list[i], name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static void WbListRemove(List<string> list, string name)
        {
            if (list == null || string.IsNullOrEmpty(name)) return;
            for (int i = list.Count - 1; i >= 0; i--)
                if (string.Equals(list[i], name, StringComparison.OrdinalIgnoreCase)) list.RemoveAt(i);
        }

        // ---------- 视图 3：触发测试与预算设置 ----------
        private void DrawWbTestAndSettings(float top)
        {
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            float y = top + 6f;

            ApBack(y, "触发测试与设置", "预览哪些世界书条目会被注入", delegate { wbView = 0; });
            y += 52f;

            // AU 模式：一键全局跳过所有联系人的手写人设
            Rect auCard = new Rect(px, y, pw, 48f);
            ApCard(auCard);
            GUI.Label(new Rect(auCard.x + 12f, auCard.y + 6f, auCard.width - 76f, 18f), "AU 模式", apBody);
            GUI.Label(new Rect(auCard.x + 12f, auCard.y + 25f, auCard.width - 76f, 15f),
                wbAuOnlyMode ? "仅读世界书人设，保留原手写存档" : "手写人设与世界书同时生效", apSub);
            ApSwitch(new Rect(auCard.x + auCard.width - 58f, auCard.y + 10f, 46f, 28f), wbAuOnlyMode,
                delegate(bool v) { wbAuOnlyMode = v; WbSaveMeta(); }, "wb_au_mode");
            y += 56f;

            // 单次最大字符预算（默认不限）
            ApSection(px, y, "单次注入字数上限：" + (wbBudgetChars <= 0 ? "不限" : (wbBudgetChars + " 字"))); y += 22f;
            int[] budgets = new int[] { 0, 4000, 8000, 16000 };
            int curB = 0;
            for (int i = 0; i < budgets.Length; i++) if (wbBudgetChars == budgets[i]) { curB = i; break; }
            ApSeg(new Rect(px, y, pw, 30f), new string[] { "不限", "4000", "8000", "16000" }, curB,
                delegate(int v) { wbBudgetChars = budgets[v]; WbSaveMeta(); });
            y += 42f;

            // 测试输入句
            ApSection(px, y, "输入一句话测试关键词命中"); y += 22f;
            ApCard(new Rect(px, y, pw, 40f));
            wbTestInput = GUI.TextField(new Rect(px + 10f, y + 5f, pw - 20f, 30f), wbTestInput ?? "", 120, apInput);
            if (string.IsNullOrEmpty(wbTestInput))
                GUI.Label(new Rect(px + 12f, y + 5f, pw - 24f, 30f), "例如：今晚去酒吧吗？",
                    St(12, WxSub, TextAnchor.MiddleLeft, false));
            y += 48f;

            List<string> titles = new List<string>();
            string preview = WbCollectBlock(wbTestInput ?? "", "市民", -1, false, titles);

            ApSection(px, y, "本次命中条目（" + titles.Count + " 条 · " + preview.Length + " 字）"); y += 22f;
            float boxH = PanelRect.y + H - y - 24f;
            Rect box = new Rect(px, y, pw, boxH);
            ApCard(box);

            string showText = titles.Count == 0
                ? "（当前没有命中任何条目：请检查世界书是否已开启，或输入包含关键词的句子）"
                : ("【命中列表】\n" + string.Join("\n", titles.ToArray()) + "\n\n【实际注入文本】\n" + preview);

            GUIStyle preSt = St(11, WxSub, TextAnchor.UpperLeft, true);
            float cw = pw - 16f;
            float th2 = preSt.CalcHeight(new GUIContent(showText), cw);
            wbScroll3 = GUI.BeginScrollView(new Rect(box.x + 8f, box.y + 8f, box.width - 16f, box.height - 16f),
                wbScroll3, new Rect(0f, 0f, cw, Mathf.Max(th2 + 10f, box.height - 16f)),
                false, false, GUIStyle.none, GUIStyle.none);
            GUI.Label(new Rect(0f, 0f, cw, th2 + 8f), showText, preSt);
            GUI.EndScrollView();
        }

        private Color WxCardBg2()
        {
            return darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.06f);
        }
    }
}
