// Memory.cs —— 长期记忆：事实 / 事件 / 关系 / 滚动概括 / 跨角色共享
//
// 为什么不能只靠"多塞原文"：上下文越长越贵越慢，而且中间内容会被忽略；
// 原文里大部分是"嗯""哈哈"，真正要留的是少量事实和情绪节点。
// 所以分三层，全部躺在本机 ParaAIChat.data\memory\ 下：
//   <角色key>\facts.json     事实：关于玩家、这段关系，值得长期记住的
//   <角色key>\episodes.json  事件：每轮一句概括 + 情绪 + 重要度 + 时间
//   <角色key>\relation.json  关系：好感 / 信任 / 熟悉（0~1）
//   <角色key>\summary.txt    概括：更早的事压成一段（滚动更新）
//   _shared.json             共享：所有角色都该知道的事（跨角色）
//
// 检索照 Generative Agents 的三因子：重要性 + 时间衰减 + 和当前话题的相似度。
// 不需要向量库，中文用字符二元组重叠就够用，全部本地算。
// 写入一律"读盘 → 改 → 写回"，不依赖界面缓存：等回复时切角色也不会串档。

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx.Configuration;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        private class MemItem
        {
            public string text = "";
            public long at = 0L;
            public int imp = 3;
            public string mood = "";
        }

        private ConfigEntry<bool> cfgMemOn;
        private ConfigEntry<bool> cfgMemSharedOn;

        private readonly List<MemItem> memFacts = new List<MemItem>();
        private readonly List<MemItem> memEpisodes = new List<MemItem>();
        private readonly List<MemItem> memShared = new List<MemItem>();

        private float memFavor = 0.35f;
        private float memTrust = 0.35f;
        private float memFamiliar = 0.20f;
        private string memSummary = "";
        private int memLastSum = 0;
        private string memKeyLoaded = "";
        private bool memWorking = false;
        private string memState = "";

        private void InitMemory()
        {
            if (cfgMemOn != null) return;
            cfgMemOn = Config.Bind("Memory", "Enabled", true,
                "长期记忆：每轮自动抽事实/事件/关系，聊天时注入提示词");
            cfgMemSharedOn = Config.Bind("Memory", "Shared", true,
                "跨角色共享：所有角色都记得的事（比如你最近在忙什么）");
        }

        private bool MemOn
        {
            get { return cfgMemOn == null || cfgMemOn.Value; }
        }

        // ================= 路径 =================
        private string MemRoot { get { return Path.Combine(DataRoot, "memory"); } }

        private string MemDirOf(string key)
        {
            return Path.Combine(MemRoot, string.IsNullOrEmpty(key) ? "unknown" : key);
        }

        private string MemSharedPath() { return Path.Combine(MemRoot, "_shared.json"); }

        private static long NowSec()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        private static DateTime FromSec(long sec)
        {
            return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(sec).ToLocalTime();
        }

        // 记忆里显示的时间：今天 / 昨天 / 11月14日
        private static string MemTime(long sec)
        {
            if (sec <= 0) return "";
            try
            {
                DateTime t = FromSec(sec);
                DateTime now = DateTime.Now;
                if (t.Date == now.Date) return "今天 " + t.ToString("HH:mm");
                if (t.Date == now.Date.AddDays(-1)) return "昨天 " + t.ToString("HH:mm");
                if (t.Year == now.Year) return t.ToString("M月d日");
                return t.ToString("yyyy年M月d日");
            }
            catch { return ""; }
        }

        // ================= 读写 =================
        private void MemReadItems(string path, List<MemItem> into)
        {
            into.Clear();
            if (!File.Exists(path)) return;
            try
            {
                JArray arr = JArray.Parse(File.ReadAllText(path, Encoding.UTF8));
                for (int i = 0; i < arr.Count; i++)
                {
                    JToken t = arr[i];
                    MemItem it = new MemItem();
                    if (t.Type == JTokenType.String)
                    {
                        it.text = (string)t;
                    }
                    else
                    {
                        it.text = (t["text"] == null) ? "" : (string)t["text"];
                        it.at = (t["at"] == null) ? 0L : (long)t["at"];
                        it.imp = (t["imp"] == null) ? 3 : (int)t["imp"];
                        it.mood = (t["mood"] == null) ? "" : (string)t["mood"];
                    }
                    if (!string.IsNullOrEmpty(it.text)) into.Add(it);
                }
            }
            catch (Exception e) { Logger.LogWarning("[MEM] read " + Path.GetFileName(path) + ": " + e.Message); }
        }

        private static JArray MemToJson(List<MemItem> l)
        {
            JArray arr = new JArray();
            for (int i = 0; i < l.Count; i++)
            {
                JObject o = new JObject();
                o["text"] = l[i].text;
                o["at"] = l[i].at;
                o["imp"] = l[i].imp;
                if (!string.IsNullOrEmpty(l[i].mood)) o["mood"] = l[i].mood;
                arr.Add(o);
            }
            return arr;
        }

        private void MemReadShared()
        {
            MemReadItems(MemSharedPath(), memShared);
        }

        private void MemSaveShared()
        {
            try
            {
                if (!Directory.Exists(MemRoot)) Directory.CreateDirectory(MemRoot);
                WriteJsonAtomic(MemSharedPath(), MemToJson(memShared).ToString());
            }
            catch (Exception e) { Logger.LogWarning("[MEM] save shared: " + e.Message); }
        }

        // 载入某个角色的记忆（界面上要看的那一份）。force=true 时强制从磁盘重读。
        private void MemLoad(string key, bool force)
        {
            if (string.IsNullOrEmpty(key)) return;
            if (!force && memKeyLoaded == key) return;
            memKeyLoaded = key;
            memFacts.Clear();
            memEpisodes.Clear();
            memFavor = 0.35f;
            memTrust = 0.35f;
            memFamiliar = 0.20f;
            memSummary = "";
            memLastSum = 0;

            string d = MemDirOf(key);
            try
            {
                MemReadItems(Path.Combine(d, "facts.json"), memFacts);
                MemReadItems(Path.Combine(d, "episodes.json"), memEpisodes);
                string sp = Path.Combine(d, "summary.txt");
                if (File.Exists(sp)) memSummary = File.ReadAllText(sp, Encoding.UTF8).Trim();
                string rp = Path.Combine(d, "relation.json");
                if (File.Exists(rp))
                {
                    JObject o = JObject.Parse(File.ReadAllText(rp, Encoding.UTF8));
                    memFavor = MemF(o["favor"], 0.35f);
                    memTrust = MemF(o["trust"], 0.35f);
                    memFamiliar = MemF(o["familiar"], 0.20f);
                    memLastSum = (o["lastSum"] == null) ? 0 : (int)o["lastSum"];
                }
                if (memLastSum <= 0 || memLastSum > memEpisodes.Count) memLastSum = memEpisodes.Count;
            }
            catch (Exception e) { Logger.LogWarning("[MEM] load: " + e.Message); }
            MemReadShared();
        }

        private void MemSave(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            try
            {
                string d = MemDirOf(key);
                if (!Directory.Exists(d)) Directory.CreateDirectory(d);
                WriteJsonAtomic(Path.Combine(d, "facts.json"), MemToJson(memFacts).ToString());
                WriteJsonAtomic(Path.Combine(d, "episodes.json"), MemToJson(memEpisodes).ToString());
                File.WriteAllText(Path.Combine(d, "summary.txt"), memSummary == null ? "" : memSummary, Utf8NoBom);
                JObject rel = new JObject();
                rel["favor"] = Mathf.Clamp01(memFavor);
                rel["trust"] = Mathf.Clamp01(memTrust);
                rel["familiar"] = Mathf.Clamp01(memFamiliar);
                rel["lastSum"] = memLastSum;
                WriteJsonAtomic(Path.Combine(d, "relation.json"), rel.ToString());
            }
            catch (Exception e) { Logger.LogWarning("[MEM] save: " + e.Message); }
        }

        private static float MemF(JToken t, float def)
        {
            if (t == null) return def;
            try { return (float)t; } catch { return def; }
        }

        // ================= 检索 =================
        private static HashSet<string> MemGrams(string s)
        {
            HashSet<string> set = new HashSet<string>();
            if (string.IsNullOrEmpty(s)) return set;
            string low = s.ToLower();
            for (int i = 0; i + 1 < low.Length; i++)
            {
                char a = low[i], b = low[i + 1];
                if (char.IsWhiteSpace(a) || char.IsWhiteSpace(b)) continue;
                set.Add(new string(new char[] { a, b }));
            }
            return set;
        }

        // 和当前话题的重叠度 0~1；中文按二元组比，够用且不用分词
        private static float MemSim(string q, string text)
        {
            if (string.IsNullOrEmpty(q) || string.IsNullOrEmpty(text)) return 0f;
            HashSet<string> a = MemGrams(q);
            HashSet<string> b = MemGrams(text);
            if (a.Count == 0 || b.Count == 0) return 0f;
            int hit = 0;
            foreach (string g in a) if (b.Contains(g)) hit++;
            return (float)hit / (float)a.Count;
        }

        private List<MemItem> MemTop(List<MemItem> src, string query, int n)
        {
            List<MemItem> copy = new List<MemItem>(src);
            float now = (float)NowSec();
            // 先算分，再按分排序（C# 5 里用委托比较，别用 LINQ 免得踩引用问题）
            Dictionary<MemItem, float> score = new Dictionary<MemItem, float>();
            for (int i = 0; i < copy.Count; i++)
            {
                MemItem it = copy[i];
                float age = (it.at <= 0) ? 999f : Mathf.Max(0f, (now - it.at) / 86400f);
                float recency = Mathf.Exp(-age / 21f);         // 三周衰减到 37%
                float imp = Mathf.Clamp01(it.imp / 10f);
                float rel = MemSim(query, it.text);
                score[it] = rel * 0.5f + imp * 0.3f + recency * 0.2f;
            }
            copy.Sort(delegate (MemItem x, MemItem y)
            {
                float d = score[y] - score[x];
                return d > 0f ? 1 : (d < 0f ? -1 : 0);
            });
            if (copy.Count > n) copy.RemoveRange(n, copy.Count - n);
            // 按时间正序输出，读起来像时间线
            copy.Sort(delegate (MemItem x, MemItem y) { return x.at.CompareTo(y.at); });
            return copy;
        }

        // ================= 注入提示词 =================
        private string MemRelationLine()
        {
            string tag;
            float v = memFavor;
            if (v < 0.20f) tag = "有点疏远";
            else if (v < 0.40f) tag = "普通熟人";
            else if (v < 0.60f) tag = "朋友";
            else if (v < 0.80f) tag = "关系很好";
            else tag = "非常亲近";
            return "好感 " + memFavor.ToString("F2") + " / 信任 " + memTrust.ToString("F2")
                 + " / 熟悉 " + memFamiliar.ToString("F2") + "（" + tag + "）";
        }

        // 拼进 system 的记忆段；没有记忆就返回空串（老档不受影响）
        private string MemPromptBlock(string key, string topic, bool includeRelLine = true)
        {
            if (!MemOn) return "";
            MemLoad(key, false);
            bool any = memFacts.Count > 0 || memEpisodes.Count > 0
                       || !string.IsNullOrEmpty(memSummary) || memShared.Count > 0;
            if (!any) return "";

            StringBuilder sb = new StringBuilder();
            if (includeRelLine)
                sb.Append("\n【你和 ta 的关系】\n").Append(MemRelationLine()).Append('\n');

            List<MemItem> f = MemTop(memFacts, topic, 5);
            if (f.Count > 0)
            {
                sb.Append("【你记得的往事（注意区分人名，不要把其他人的习惯或事情张冠李戴到当前聊天对象头上）】\n");
                for (int i = 0; i < f.Count; i++) sb.Append("- ").Append(f[i].text).Append('\n');
            }

            if (cfgMemSharedOn == null || cfgMemSharedOn.Value)
            {
                List<MemItem> filteredShared = MemFilterSharedFor(key, memShared);
                List<MemItem> sh = MemTop(filteredShared, topic, 4);
                if (sh.Count > 0)
                {
                    sb.Append("【听熟人提起过的近况（道听途说，不是你亲身经历的事；如果要提必须用「听说」「听某人说」的口吻，绝不要当成自己亲眼见过或凭空想起来的事）】\n");
                    for (int i = 0; i < sh.Count; i++)
                    {
                        string srcLabel = MemSharedSourceLabel(key, sh[i]);
                        sb.Append("- ").Append(srcLabel).Append(sh[i].text).Append('\n');
                    }
                }
            }

            List<MemItem> ep = MemTop(memEpisodes, topic, 4);
            if (ep.Count > 0)
            {
                sb.Append("【你们最近聊过的】\n");
                for (int i = 0; i < ep.Count; i++)
                {
                    sb.Append("- ").Append(MemTime(ep[i].at)).Append(' ');
                    if (!string.IsNullOrEmpty(ep[i].mood)) sb.Append("[").Append(ep[i].mood).Append("] ");
                    sb.Append(ep[i].text).Append('\n');
                }
            }

            if (!string.IsNullOrEmpty(memSummary))
                sb.Append("【更早的印象（大概）】\n").Append(memSummary).Append('\n');

            sb.Append("记忆只是背景：别逐条复述、别说出日期和分数，像一个真的记得的人那样自然带过。\n");
            return sb.ToString();
        }

        // ================= 抽取（回复之后，后台跑） =================
        private const string MemAbsorbSys =
            "你在整理手机私聊记忆。读双方的这一轮对话，只输出一个 JSON 对象，不要解释、不要代码块：\n" +
            "{\"ep\":\"一句话概括这轮聊了什么，20字内，写清主语，可带情绪\"," +
            "\"mood\":\"角色此刻的情绪，2~4字\"," +
            "\"imp\":3," +
            "\"facts\":[\"值得长期记住的稳定事实/偏好/重要约定/关系转折，最多2条，每条24字内；没有就空数组[]\"]," +
            "\"favor\":0," +
            "\"shared\":\"只有真正公开的大事（如搬家/恋爱官宣/升职/大请客）才填，必须写清具体人名（严禁用「你/对方/玩家」），15字内；普通私聊/斗嘴/私密事一律留空字符串\"}\n" +
            "严格规则：\n" +
            "1. **主语必须明确**：facts 和 ep 必须写清具体人名（分清聊天对象、角色本人、以及对话中提到的第三方），严禁省略主语，严禁把第三方或角色本人的事安到聊天对象头上。\n" +
            "2. **facts 宁缺毋滥**：只记长期有效的信息（喜好、长期身份、正式约定、重要关系变化）；一次性状态（如「正在画图/刚睡醒/没吃晚饭/发了个表情包/打招呼/随口拌嘴」）一律不写进 facts，直接返回 []；下方提供的「性格/关系参考」仅帮你理解语气，绝不要把性格设定本身抄进 facts。\n" +
            "3. **favor（-0.1~0.1 小数）防误判**：结合角色的性格与当前关系判断真实态度；熟人间的打情骂俏、傲娇毒舌、嘴硬心软（如嘴上骂人但继续聊或发红包）不是讨厌，请给 0 或正值；只有真正冷漠、厌恶或严肃冲突才给负值。\n" +
            "4. imp 是 1~10 的整数（寒暄/表情包=2，日常=4，谈到重要的事=7，情绪剧烈=9）。";

        private static JObject MemExtractJson(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            int a = s.IndexOf('{');
            int b = s.LastIndexOf('}');
            if (a < 0 || b <= a) return null;
            try { return JObject.Parse(s.Substring(a, b - a + 1)); }
            catch { return null; }
        }

        private static string MemClip(string s, int n)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\r", " ").Replace("\n", " ").Trim();
            while (s.IndexOf("  ") >= 0) s = s.Replace("  ", " ");
            if (s.Length > n) s = s.Substring(0, n - 1) + "…";
            return s;
        }

        // 把这一轮落到磁盘：不碰界面缓存，避免等回复时切角色串档
        private void MemAppend(string key, MemItem ep, List<string> newFacts, float favorDelta, string shared)
        {
            if (string.IsNullOrEmpty(key)) return;
            try
            {
                string d = MemDirOf(key);
                if (!Directory.Exists(d)) Directory.CreateDirectory(d);

                List<MemItem> facts = new List<MemItem>();
                MemReadItems(Path.Combine(d, "facts.json"), facts);
                List<MemItem> eps = new List<MemItem>();
                MemReadItems(Path.Combine(d, "episodes.json"), eps);

                float favor = 0.35f, trust = 0.35f, familiar = 0.20f;
                int lastSum = 0;
                string rp = Path.Combine(d, "relation.json");
                if (File.Exists(rp))
                {
                    try
                    {
                        JObject o = JObject.Parse(File.ReadAllText(rp, Encoding.UTF8));
                        favor = MemF(o["favor"], 0.35f);
                        trust = MemF(o["trust"], 0.35f);
                        familiar = MemF(o["familiar"], 0.20f);
                        lastSum = (o["lastSum"] == null) ? 0 : (int)o["lastSum"];
                    }
                    catch { }
                }

                if (ep != null && !string.IsNullOrEmpty(ep.text))
                {
                    eps.Add(ep);
                    // 事件只留最近 200 条，更早的已经进 summary 了
                    if (eps.Count > 200) eps.RemoveRange(0, eps.Count - 200);
                }

                if (newFacts != null)
                {
                    for (int i = 0; i < newFacts.Count; i++)
                    {
                        string t = MemClip(newFacts[i], 40);
                        if (t.Length == 0) continue;
                        bool dup = false;
                        for (int k = 0; k < facts.Count; k++)
                            if (MemSim(t, facts[k].text) > 0.62f) { dup = true; break; }
                        if (dup) continue;
                        MemItem f = new MemItem();
                        f.text = t;
                        f.at = NowSec();
                        f.imp = (ep == null) ? 5 : Mathf.Clamp(ep.imp, 1, 10);
                        facts.Add(f);
                    }
                    if (facts.Count > 40) facts.RemoveRange(0, facts.Count - 40);   // 只保留最近的 40 条
                }

                // 关系：模型给的增量 + 一点点"聊久了自然会熟"
                favor = Mathf.Clamp01(favor + favorDelta + 0.004f);
                familiar = Mathf.Clamp01(familiar + 0.006f);
                trust = Mathf.Clamp01(trust + favorDelta * 0.5f);

                WriteJsonAtomic(Path.Combine(d, "facts.json"), MemToJson(facts).ToString());
                WriteJsonAtomic(Path.Combine(d, "episodes.json"), MemToJson(eps).ToString());
                JObject rel = new JObject();
                rel["favor"] = favor;
                rel["trust"] = trust;
                rel["familiar"] = familiar;
                rel["lastSum"] = lastSum;
                WriteJsonAtomic(Path.Combine(d, "relation.json"), rel.ToString());

                if (!string.IsNullOrEmpty(shared) && (cfgMemSharedOn == null || cfgMemSharedOn.Value))
                    MemAppendShared(shared, key);

                // 界面上正开着这个人 → 重载缓存刷新
                if (memKeyLoaded == key) MemLoad(key, true);
            }
            catch (Exception e) { Logger.LogWarning("[MEM] append: " + e.Message); }
        }

        private void MemAppendShared(string text, string srcKey = "")
        {
            try
            {
                string t = MemClip(text, 30);
                if (t.Length == 0) return;
                List<MemItem> list = new List<MemItem>();
                MemReadItems(MemSharedPath(), list);
                for (int i = 0; i < list.Count; i++)
                    if (MemSim(t, list[i].text) > 0.62f) return;     // 说过的事不再记
                MemItem it = new MemItem();
                it.text = t;
                it.at = NowSec();
                it.imp = 6;
                if (!string.IsNullOrEmpty(srcKey)) it.mood = "src:" + srcKey;
                list.Add(it);
                if (list.Count > 30) list.RemoveRange(0, list.Count - 30);
                if (!Directory.Exists(MemRoot)) Directory.CreateDirectory(MemRoot);
                WriteJsonAtomic(MemSharedPath(), MemToJson(list).ToString());
            }
            catch (Exception e) { Logger.LogWarning("[MEM] shared: " + e.Message); }
        }

        // 按游戏内真实关系网过滤共享记忆：
        // 1) 必须与消息来源市民认识（有游戏关系或同家庭），陌生人绝不串台；
        // 2) 如果两人关系不好（存在敌对/厌恶/冤家等负面关系标签），同样不互通近况；
        // 3) 兼容旧版无 src 标记的条目：若正文提到某个与当前市民不熟或交恶的角色名，自动过滤。
        private List<MemItem> MemFilterSharedFor(string targetKey, List<MemItem> allShared)
        {
            List<MemItem> res = new List<MemItem>();
            if (allShared == null || allShared.Count == 0) return res;
            AssetCharacter targetC = MemFindCharByKey(targetKey);
            if (targetC == null) return res;

            List<AssetCharacter> worldChars = null;
            try { worldChars = CharacterManager.Instance != null ? CharacterManager.Instance.Characters : null; } catch { }

            for (int i = 0; i < allShared.Count; i++)
            {
                MemItem it = allShared[i];
                if (it == null || string.IsNullOrEmpty(it.text)) continue;

                if (!string.IsNullOrEmpty(it.mood) && it.mood.StartsWith("src:", StringComparison.Ordinal))
                {
                    string srcKey = it.mood.Substring(4);
                    if (string.Equals(srcKey, targetKey, StringComparison.OrdinalIgnoreCase))
                    {
                        res.Add(it);
                        continue;
                    }
                    AssetCharacter srcC = MemFindCharByKey(srcKey);
                    if (srcC != null && MemCanShareBetween(targetC, srcC))
                        res.Add(it);
                }
                // 无 src 标记的历史旧条无法确认来源，直接跳过，避免跨存档串台
            }
            return res;
        }

        private string MemSharedSourceLabel(string targetKey, MemItem it)
        {
            if (it == null || string.IsNullOrEmpty(it.mood) || !it.mood.StartsWith("src:", StringComparison.Ordinal))
                return "（听熟人提起过）";
            string srcKey = it.mood.Substring(4);
            if (string.Equals(srcKey, targetKey, StringComparison.OrdinalIgnoreCase))
                return "（你自己之前知道的）";
            AssetCharacter srcC = MemFindCharByKey(srcKey);
            if (srcC != null) return "（听" + NameOf(srcC) + "提起过）";
            return "（听熟人提起过）";
        }

        private AssetCharacter MemFindCharByKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            try
            {
                List<AssetCharacter> all = CharacterManager.Instance != null ? CharacterManager.Instance.Characters : null;
                if (all != null)
                {
                    bool isScoped = key.StartsWith("b_", StringComparison.OrdinalIgnoreCase);
                    for (int i = 0; i < all.Count; i++)
                    {
                        if (all[i] == null) continue;
                        string fk = FileKeyOf(all[i]);
                        if (string.Equals(fk, key, StringComparison.OrdinalIgnoreCase)) return all[i];
                        if (isScoped && key.EndsWith("_" + fk, StringComparison.OrdinalIgnoreCase)) return all[i];
                    }
                }
            }
            catch { }
            return null;
        }

        // 群聊按需召回「大喇叭（公开大事）」：
        // 1) 仅当群聊近期话题与该条大事有明确关键词重合（hits >= 2）时才召回，绝不平白无故硬 Cue 旧事；
        // 2) 逐一核对群里每位成员是否与消息源认识且不交恶，并显式标注「仅 XXX 听说过，其余群员不知情」，杜绝不熟的人穿帮插嘴。
        private string MemSharedBlockForGroup(List<AssetCharacter> groupMembers, string query)
        {
            if (!MemOn || (cfgMemSharedOn != null && !cfgMemSharedOn.Value)) return "";
            if (groupMembers == null || groupMembers.Count == 0 || string.IsNullOrEmpty(query)) return "";

            List<MemItem> sharedList = new List<MemItem>();
            MemReadItems(MemSharedPath(), sharedList);
            if (sharedList.Count == 0) return "";

            HashSet<string> qGrams = MemGrams(query);
            if (qGrams.Count == 0) return "";

            List<AssetCharacter> active = new List<AssetCharacter>();
            for (int i = 0; i < groupMembers.Count; i++)
                if (groupMembers[i] != null && !IsBoundSelf(groupMembers[i])) active.Add(groupMembers[i]);
            if (active.Count == 0) return "";

            List<MemItem> picked = new List<MemItem>();
            List<string> pickedTags = new List<string>();
            List<int> pickedHits = new List<int>();

            for (int i = 0; i < sharedList.Count; i++)
            {
                MemItem it = sharedList[i];
                if (it == null || string.IsNullOrEmpty(it.text)) continue;
                if (string.IsNullOrEmpty(it.mood) || !it.mood.StartsWith("src:", StringComparison.Ordinal)) continue;
                AssetCharacter srcC = MemFindCharByKey(it.mood.Substring(4));
                if (srcC == null) continue;

                // 严格按需召回：至少命中 2 个中文二元组才算聊到相关话题
                HashSet<string> tGrams = MemGrams(it.text);
                int hits = 0;
                foreach (string g in tGrams) if (qGrams.Contains(g)) hits++;
                if (hits < 2) continue;

                List<string> knowers = new List<string>();
                for (int k = 0; k < active.Count; k++)
                {
                    if (MemCanShareBetween(active[k], srcC))
                        knowers.Add(NameOf(active[k]));
                }
                if (knowers.Count == 0) continue;

                string srcNm = NameOf(srcC);
                string tag = (knowers.Count >= active.Count)
                    ? ("（群里大家都听" + srcNm + "提起过）")
                    : ("（仅 " + string.Join("、", knowers.ToArray()) + " 听" + srcNm + "提起过，其余群员不知情，绝不要插嘴装作知道）");
                picked.Add(it);
                pickedTags.Add(tag);
                pickedHits.Add(hits);
            }

            if (picked.Count == 0) return "";

            // 按命中度优先、时间较新次之，最多只注入 2 条
            List<int> order = new List<int>();
            for (int i = 0; i < picked.Count; i++) order.Add(i);
            order.Sort(delegate (int a, int b)
            {
                int cmp = pickedHits[b].CompareTo(pickedHits[a]);
                if (cmp != 0) return cmp;
                return picked[b].at.CompareTo(picked[a].at);
            });
            int take = Mathf.Min(2, order.Count);

            StringBuilder sb = new StringBuilder();
            sb.Append("【熟人圈公开大事（仅聊到相关话题时顺口提及；不知情者严禁装作知道）】\n");
            for (int i = 0; i < take; i++)
            {
                int idx = order[i];
                sb.Append("- ").Append(picked[idx].text).Append(pickedTags[idx]).Append('\n');
            }
            return sb.ToString();
        }

        private bool MemCanShareBetween(AssetCharacter a, AssetCharacter b)
        {
            if (a == null || b == null) return false;
            if (a == b) return true;
            try
            {
                RelationshipManager rm = RelationshipManager.Instance;
                bool knows = (a.IsInHousehold && b.IsInHousehold);
                if (!knows && rm != null && a.GUID != 0 && b.GUID != 0)
                    knows = (rm.GetRelationshipBetweenCharacters(a.GUID, b.GUID) != null);
                if (!knows) return false;

                // 关系不好（敌对 / 讨厌 / 冤家等负面标签）→ 不互通近况
                if (rm != null && a.GUID != 0 && b.GUID != 0)
                {
                    List<AssetCharacterRelationshipLabelData> lbls = rm.GetLabelsBetweenCharacters(a.GUID, b.GUID);
                    if (lbls != null)
                    {
                        for (int i = 0; i < lbls.Count; i++)
                        {
                            ulong lg = lbls[i].LabelGUID;
                            if (lg == 0) continue;
                            if (fbRivalLabelGuid != 0 && lg == fbRivalLabelGuid) return false;
                            string nm = ResolveGameName(lg).ToLowerInvariant();
                            if (nm.Contains("rival") || nm.Contains("enemy") || nm.Contains("dislike")
                                || nm.Contains("hate") || nm.Contains("nemesis") || nm.Contains("敌")
                                || nm.Contains("仇") || nm.Contains("讨厌") || nm.Contains("厌恶") || nm.Contains("冤家"))
                                return false;
                        }
                    }
                }
                return true;
            }
            catch { return false; }
        }

        private IEnumerator MemAbsorb(AssetCharacter who, string key, string userText, string replyText)
        {
            if (!MemOn || string.IsNullOrEmpty(key)) yield break;
            if (string.IsNullOrEmpty(userText) && string.IsNullOrEmpty(replyText)) yield break;

            memWorking = true;
            string who0 = (who == null) ? "角色" : NameOf(who);
            string me0 = MeName;
            string cleanU = ChatMessagePromptText(userText, true, false);
            string cleanR = ChatMessagePromptText(replyText, false, false);
            string toneHint = CharToneHint(who);
            string relHint = who != null ? BuildRelationPromptLine(who) : "";
            StringBuilder askSb = new StringBuilder();
            askSb.Append("角色：").Append(who0);
            if (toneHint.Length > 0) askSb.Append("（性格/语气参考：").Append(toneHint).Append("）");
            askSb.Append("\n聊天对象：").Append(me0);
            if (relHint.Length > 0) askSb.Append("\n当前关系：").Append(relHint);
            askSb.Append('\n').Append(me0).Append("说：").Append(MemClip(cleanU, 300));
            askSb.Append('\n').Append(who0).Append("回：").Append(MemClip(cleanR, 400));
            string ask = askSb.ToString();

            string outTxt = null;
            string err = null;
            // 这里给 1000 而不是 300：v4-pro 这类模型会先思考，token 额度是「思考+输出」一起算的，
            // 300 会被思考吃光，返回空内容（实测就是这么丢的第一条记忆）。输出本身只要几十 token。
            yield return LlmAskSub(MemAbsorbSys, ask, SubMaxTokens(), 0.3f,
                delegate (string s) { outTxt = s; },
                delegate (string e)
                {
                    err = e;
                    DiagWarn("记忆", "这一轮没抽出要点，已用本地兜底 · " + e);
                });

            MemItem ep = null;
            List<string> facts = null;
            float favorDelta = 0f;
            string shared = null;

            JObject o = MemExtractJson(outTxt);
            if (o != null)
            {
                ep = new MemItem();
                ep.text = MemClip((o["ep"] == null) ? "" : (string)o["ep"], 40);
                ep.mood = MemClip((o["mood"] == null) ? "" : (string)o["mood"], 8);
                ep.imp = (o["imp"] == null) ? 4 : Mathf.Clamp((int)o["imp"], 1, 10);
                ep.at = NowSec();
                if (ep.text.Length == 0) ep.text = MemClip(replyText, 24);

                JArray fa = o["facts"] as JArray;
                if (fa != null)
                {
                    facts = new List<string>();
                    for (int i = 0; i < fa.Count && i < 3; i++)
                    {
                        string t = (fa[i] == null) ? "" : fa[i].ToString();
                        if (!string.IsNullOrEmpty(t)) facts.Add(t);
                    }
                }
                favorDelta = Mathf.Clamp(MemF(o["favor"], 0f), -0.1f, 0.1f);
                shared = (o["shared"] == null) ? "" : (string)o["shared"];
            }
            else
            {
                // 模型没按格式回（或者调用失败）：本地兜底记一条，至少时间线不断
                ep = new MemItem();
                ep.text = MemClip(replyText, 30);
                ep.imp = 3;
                ep.at = NowSec();
                if (err != null) Logger.LogWarning("[MEM] absorb fallback: " + err);
            }

            MemAppend(key, ep, facts, favorDelta, shared);
            // 聊天反哺游戏本体：直接复用刚抽出的情绪与好感变化（零额外 API 费用）
            try { FbOnPrivateChatAbsorbed(who, ep != null ? ep.mood : "", favorDelta); } catch { }
            memWorking = false;

            // 事件攒够一波就压成一段概括；压在后台，不阻塞聊天
            int cnt = 0;
            try
            {
                string d = MemDirOf(key);
                string rp = Path.Combine(d, "relation.json");
                if (File.Exists(rp))
                {
                    JObject ro = JObject.Parse(File.ReadAllText(rp, Encoding.UTF8));
                    if (ro["lastSum"] != null) cnt = (int)ro["lastSum"];
                }
            }
            catch { }

            List<MemItem> eps = new List<MemItem>();
            MemReadItems(Path.Combine(MemDirOf(key), "episodes.json"), eps);
            if (eps.Count - cnt >= 8)
                yield return MemReflect(key, eps, cnt);
        }

        // 反思：把旧概括 + 新事件压成一段 300 字以内的印象
        private IEnumerator MemReflect(string key, List<MemItem> eps, int from)
        {
            int to = eps.Count;
            if (to <= from) yield break;
            StringBuilder sb = new StringBuilder();
            sb.Append("旧的概括（可能为空）：");
            try
            {
                string sp = Path.Combine(MemDirOf(key), "summary.txt");
                if (File.Exists(sp)) sb.Append(File.ReadAllText(sp, Encoding.UTF8).Trim());
            }
            catch { }
            sb.Append("\n新的事件：\n");
            for (int i = from; i < to && i < from + 30; i++)
            {
                sb.Append("- ").Append(MemTime(eps[i].at)).Append(' ');
                if (!string.IsNullOrEmpty(eps[i].mood)) sb.Append("[").Append(eps[i].mood).Append("] ");
                sb.Append(eps[i].text).Append('\n');
            }

            string res = null;
            string err = null;
            yield return LlmAskSub(
                "把下面的事件压成一段第三人称概括，300 字以内，保留人物、关键事件和情绪变化，"
                + "丢掉寒暄。只输出概括正文，不要标题、不要分点。",
                sb.ToString(), SubMaxTokens(), 0.4f,
                delegate (string s) { res = s; },
                delegate (string e) { err = e; });

            if (err != null || string.IsNullOrEmpty(res))
            {
                Logger.LogWarning("[MEM] reflect skipped: " + (err == null ? "empty" : err));
                DiagWarn("记忆", "自动概括没生成 · " + (err == null ? "模型返回空" : err));
                yield break;
            }
            try
            {
                string d = MemDirOf(key);
                if (!Directory.Exists(d)) Directory.CreateDirectory(d);
                File.WriteAllText(Path.Combine(d, "summary.txt"), MemClip(res, 600), Utf8NoBom);
                // lastSum 只认已经压进去的那些，后面新来的留到下次
                float favor = 0.35f, trust = 0.35f, familiar = 0.20f;
                string rp = Path.Combine(d, "relation.json");
                if (File.Exists(rp))
                {
                    try
                    {
                        JObject o = JObject.Parse(File.ReadAllText(rp, Encoding.UTF8));
                        favor = MemF(o["favor"], 0.35f);
                        trust = MemF(o["trust"], 0.35f);
                        familiar = MemF(o["familiar"], 0.20f);
                    }
                    catch { }
                }
                JObject rel = new JObject();
                rel["favor"] = favor;
                rel["trust"] = trust;
                rel["familiar"] = familiar;
                rel["lastSum"] = to;
                WriteJsonAtomic(Path.Combine(d, "relation.json"), rel.ToString());
                if (memKeyLoaded == key) MemLoad(key, true);
                Logger.LogInfo("[MEM] reflected " + (to - from) + " episodes → summary");
            }
            catch (Exception e) { Logger.LogWarning("[MEM] reflect write: " + e.Message); }
        }

        // ================= 编辑 / 删除 / 清空 =================
        private void MemUpdateSummary(string text)
        {
            string key = memKeyLoaded;
            if (string.IsNullOrEmpty(key)) return;
            memSummary = (text ?? "").Trim();
            MemSave(key);
        }

        // kind: 0=事实 / 1=事件 / 2=共享；index < 0 表示新增一条
        private void MemUpsertItem(int kind, int index, string text, string mood, int imp)
        {
            string key = memKeyLoaded;
            if (string.IsNullOrEmpty(key) && kind != 2) return;
            string clean = (text ?? "").Trim();
            if (clean.Length == 0) return;

            List<MemItem> list = (kind == 0) ? memFacts : (kind == 2 ? memShared : memEpisodes);
            if (index >= 0 && index < list.Count)
            {
                list[index].text = clean;
                list[index].mood = (mood ?? "").Trim();
                list[index].imp = Mathf.Clamp(imp, 1, 10);
            }
            else
            {
                MemItem ni = new MemItem();
                ni.text = clean;
                ni.at = NowSec();
                ni.mood = (mood ?? "").Trim();
                ni.imp = Mathf.Clamp(imp, 1, 10);
                list.Add(ni);
            }
            if (kind == 2) MemSaveShared();
            else MemSave(key);
        }

        private void MemDeleteAt(int kind, int index)
        {
            string key = memKeyLoaded;
            if (string.IsNullOrEmpty(key)) return;
            if (kind == 0 && index >= 0 && index < memFacts.Count) memFacts.RemoveAt(index);
            else if (kind == 1 && index >= 0 && index < memEpisodes.Count) memEpisodes.RemoveAt(index);
            else if (kind == 2 && index >= 0 && index < memShared.Count)
            {
                memShared.RemoveAt(index);
                MemSaveShared();
                return;
            }
            MemSave(key);
        }

        private void MemClearAll()
        {
            string key = memKeyLoaded;
            if (string.IsNullOrEmpty(key)) return;
            memFacts.Clear();
            memEpisodes.Clear();
            memSummary = "";
            memLastSum = 0;
            memFavor = 0.35f;
            memTrust = 0.35f;
            memFamiliar = 0.20f;
            MemSave(key);
            Logger.LogInfo("[MEM] cleared " + key);
        }
    }
}
