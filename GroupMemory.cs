// GroupMemory.cs —— 群聊长期记忆（原料不丢 + 按话题检索 + 按角色隔离）
//
// 和单聊的区别：单聊是「我和 ta」，群聊是「这个群」。
// 之前的实现把 segs 限 8 条、facts 限 20 条、注入只取末尾几条，第 9 段之后
// 最早的事就永久消失，而且按插入顺序删、不看重要度 —— 这就是「后期涣散」。
// 另外事实不带主语、只追加不作废，被推翻的旧结论继续生效 —— 这是「记不住重点」。
//
// 现在的原则（和 Generative Agents / ST Memory Books / EGMemory 一致）：
//   · 原料 append-only，永不删；摘要只是一层可重算的视图，坏了重算不伤原料
//   · 事实带 who / imp / active / supersededBy，谁说的、哪条被推翻都留着
//   · 读取时才按「话题相关 0.5 + 重要度 0.3 + 时间衰减 0.2」检索，不取末尾
//   · 按角色隔离：不在群里的人的私事不注入；关键事实回流到那个角色的个人记忆

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        // 一段对话的记忆，永不删除
        private class GcSeg
        {
            public string text = "";
            public string who = "";     // 这段主要围绕谁，可空
            public long at = 0L;
            public int imp = 4;
            public int lineFrom = -1;   // 对应 gc_<key>.json 里的原文起始行，可回溯
        }

        // 一条事实，带主语和版本状态
        private class GcFact
        {
            public string text = "";
            public string who = "";     // 谁的 / 谁说的，空 = 群里公认
            public long at = 0L;
            public int imp = 5;
            public bool active = true;  // 被推翻时置 false，不删除
            public string supersededBy = "";
        }

        private class GcMemo
        {
            public string topic = "";
            public string summary = "";   // 只是视图，不是原料
            public readonly List<GcSeg> segs = new List<GcSeg>();
            public readonly List<GcFact> facts = new List<GcFact>();
        }

        private string gcMemoKey = "";
        private GcMemo gcMemo = null;
        private bool gcMemoBusy = false;

        private string GcMemoPath() { return Path.Combine(ChatDir, "gc_" + GcKey() + "_memo.json"); }
        private string GcLastPath() { return Path.Combine(ChatDir, "gc_last.json"); }

        // ================= 读写（兼容旧版 string 数组） =================
        private void GcMemoLoad()
        {
            string k = GcKey();
            if (k == gcMemoKey && gcMemo != null) return;
            gcMemoKey = k;
            gcMemo = new GcMemo();
            bool legacy = false;
            try
            {
                string p = GcMemoPath();
                if (!File.Exists(p)) return;
                JObject o = JObject.Parse(File.ReadAllText(p, Encoding.UTF8));
                gcMemo.topic = (o["topic"] == null) ? "" : (string)o["topic"];
                gcMemo.summary = (o["summary"] == null) ? "" : (string)o["summary"];

                JArray fa = o["facts"] as JArray;
                if (fa != null) for (int i = 0; i < fa.Count; i++)
                {
                    JToken t = fa[i];
                    GcFact f = new GcFact();
                    if (t.Type == JTokenType.String)
                    {
                        f.text = (string)t; f.imp = 5; legacy = true;
                    }
                    else
                    {
                        f.text = (t["text"] == null) ? "" : (string)t["text"];
                        f.who = (t["who"] == null) ? "" : (string)t["who"];
                        f.at = (t["at"] == null) ? 0L : (long)t["at"];
                        f.imp = (t["imp"] == null) ? 5 : (int)t["imp"];
                        f.active = (t["active"] == null) ? true : (bool)t["active"];
                        f.supersededBy = (t["supersededBy"] == null) ? "" : (string)t["supersededBy"];
                    }
                    if (!string.IsNullOrEmpty(f.text)) gcMemo.facts.Add(f);
                }

                JArray sa = o["segs"] as JArray;
                if (sa != null) for (int i = 0; i < sa.Count; i++)
                {
                    JToken t = sa[i];
                    GcSeg g = new GcSeg();
                    if (t.Type == JTokenType.String)
                    {
                        g.text = (string)t; legacy = true;
                    }
                    else
                    {
                        g.text = (t["text"] == null) ? "" : (string)t["text"];
                        g.who = (t["who"] == null) ? "" : (string)t["who"];
                        g.at = (t["at"] == null) ? 0L : (long)t["at"];
                        g.imp = (t["imp"] == null) ? 4 : (int)t["imp"];
                        g.lineFrom = (t["lineFrom"] == null) ? -1 : (int)t["lineFrom"];
                    }
                    if (!string.IsNullOrEmpty(g.text)) gcMemo.segs.Add(g);
                }
            }
            catch (Exception e)
            {
                DiagWarn("群聊记忆", "群档案读不出来，这次当空档继续 · " + e.Message);
                return;
            }
            if (legacy)
            {
                // 旧档一次性升级成新格式，原料一条不丢；以后再读就是新格式
                GcRebuildSummary();
                GcMemoSave();
                DiagOk("群聊记忆", "旧群档案已升级（" + gcMemo.segs.Count + " 段 / "
                    + gcMemo.facts.Count + " 条事实），原料保留");
            }
        }

        private void GcMemoSave()
        {
            try
            {
                if (gcMemo == null) return;
                JObject o = new JObject();
                o["topic"] = gcMemo.topic;
                o["summary"] = gcMemo.summary;
                JArray fa = new JArray();
                for (int i = 0; i < gcMemo.facts.Count; i++)
                {
                    GcFact f = gcMemo.facts[i];
                    JObject j = new JObject();
                    j["text"] = f.text; j["who"] = f.who; j["at"] = f.at;
                    j["imp"] = f.imp; j["active"] = f.active;
                    if (!string.IsNullOrEmpty(f.supersededBy)) j["supersededBy"] = f.supersededBy;
                    fa.Add(j);
                }
                o["facts"] = fa;
                JArray sa = new JArray();
                for (int i = 0; i < gcMemo.segs.Count; i++)
                {
                    GcSeg g = gcMemo.segs[i];
                    JObject j = new JObject();
                    j["text"] = g.text; j["who"] = g.who; j["at"] = g.at;
                    j["imp"] = g.imp; j["lineFrom"] = g.lineFrom;
                    sa.Add(j);
                }
                o["segs"] = sa;
                WriteJsonAtomic(GcMemoPath(), o.ToString());
            }
            catch (Exception e)
            {
                DiagWarn("群聊记忆", "群档案写不进去 · " + e.Message);
            }
        }

        // 概括只是「从原料现算的一层视图」：取重要度最高的几段拼一句，
        // 坏了随时重算，绝不让模型反复改写同一份摘要（那样会越改越糊）。
        private void GcRebuildSummary()
        {
            if (gcMemo == null) return;
            List<GcSeg> top = new List<GcSeg>(gcMemo.segs);
            top.Sort(delegate (GcSeg x, GcSeg y) { return y.imp.CompareTo(x.imp); });
            if (top.Count > 5) top.RemoveRange(5, top.Count - 5);
            top.Sort(delegate (GcSeg x, GcSeg y) { return x.at.CompareTo(y.at); });
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < top.Count; i++)
            {
                if (sb.Length > 0) sb.Append('；');
                sb.Append(top[i].text);
            }
            gcMemo.summary = sb.ToString();
        }

        // ================= 检索（复用单聊的三因子，不改 Memory.cs） =================
        private static float GcScore(string query, string text, long at, int imp)
        {
            float age = (at <= 0) ? 14f : Mathf.Max(0f, (float)(NowSec() - at) / 86400f);
            float recency = (at <= 0) ? 0.35f : Mathf.Exp(-age / 21f);
            float impN = Mathf.Clamp01(imp / 10f);
            float rel = MemSim(query, text);
            return rel * 0.5f + impN * 0.3f + recency * 0.2f;
        }

        private static bool GcDup(string s, List<string> picked)
        {
            for (int i = 0; i < picked.Count; i++)
            {
                float a = MemSim(s, picked[i]);
                float b = MemSim(picked[i], s);
                if (Mathf.Max(a, b) > 0.78f) return true;
            }
            return false;
        }

        // 不在群里的人的私事不注入（按角色隔离）
        private bool GcVisible(string who)
        {
            if (string.IsNullOrEmpty(who)) return true;
            for (int i = 0; i < gcPick.Count; i++)
                if (string.Equals(NameOf(gcPick[i]), who, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private List<GcFact> GcTopFacts(string query, int n)
        {
            List<GcFact> src = new List<GcFact>();
            for (int i = 0; i < gcMemo.facts.Count; i++)
                if (gcMemo.facts[i].active && GcVisible(gcMemo.facts[i].who)) src.Add(gcMemo.facts[i]);
            Dictionary<GcFact, float> sc = new Dictionary<GcFact, float>();
            for (int i = 0; i < src.Count; i++)
                sc[src[i]] = GcScore(query, src[i].text, src[i].at, src[i].imp);
            src.Sort(delegate (GcFact x, GcFact y) { return sc[y].CompareTo(sc[x]); });

            List<GcFact> pick = new List<GcFact>();
            List<string> got = new List<string>();
            List<GcFact> skipped = new List<GcFact>();
            for (int i = 0; i < src.Count; i++)
            {
                if (pick.Count < n && !GcDup(src[i].text, got))
                {
                    pick.Add(src[i]); got.Add(src[i].text);
                }
                else skipped.Add(src[i]);
            }
            for (int i = 0; i < skipped.Count && pick.Count < n; i++) pick.Add(skipped[i]);
            pick.Sort(delegate (GcFact x, GcFact y) { return x.at.CompareTo(y.at); });
            return pick;
        }

        private List<GcSeg> GcTopSegs(string query, int n)
        {
            List<GcSeg> src = new List<GcSeg>(gcMemo.segs);
            Dictionary<GcSeg, float> sc = new Dictionary<GcSeg, float>();
            for (int i = 0; i < src.Count; i++)
                sc[src[i]] = GcScore(query, src[i].text, src[i].at, src[i].imp);
            src.Sort(delegate (GcSeg x, GcSeg y) { return sc[y].CompareTo(sc[x]); });

            List<GcSeg> pick = new List<GcSeg>();
            List<string> got = new List<string>();
            List<GcSeg> skipped = new List<GcSeg>();
            for (int i = 0; i < src.Count; i++)
            {
                if (pick.Count < n && !GcDup(src[i].text, got))
                {
                    pick.Add(src[i]); got.Add(src[i].text);
                }
                else skipped.Add(src[i]);
            }
            for (int i = 0; i < skipped.Count && pick.Count < n; i++) pick.Add(skipped[i]);
            pick.Sort(delegate (GcSeg x, GcSeg y) { return x.at.CompareTo(y.at); });
            return pick;
        }

        private static string GcClip(string s, int n)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length > n ? s.Substring(0, n - 1) + "…" : s;
        }

        // ================= 生成前注入 =================
        private string GcMemoPrompt(string query)
        {
            GcMemoLoad();
            if (query == null) query = "";
            if (query.Length > 300) query = query.Substring(0, 300);

            List<GcFact> fs = GcTopFacts(query, 8);
            List<GcSeg> gs = GcTopSegs(query, 5);

            StringBuilder sb = new StringBuilder();
            if (!string.IsNullOrEmpty(gcMemo.summary))
                sb.Append("【这个群的主线】\n").Append(gcMemo.summary).Append('\n');
            if (fs.Count > 0)
            {
                sb.Append("【群里还记得的事】\n");
                for (int i = 0; i < fs.Count; i++)
                {
                    sb.Append("- ");
                    if (!string.IsNullOrEmpty(fs[i].who)) sb.Append("[").Append(fs[i].who).Append("] ");
                    sb.Append(fs[i].text).Append('\n');
                }
            }
            if (gs.Count > 0)
            {
                sb.Append("【之前聊到过、和现在话题有关的段落】\n");
                for (int i = 0; i < gs.Count; i++) sb.Append("- ").Append(gs[i].text).Append('\n');
            }
            sb.Append("【归属规则】带 [名字] 的事只有那个人和在场的人清楚，别让不知情的人主动提起；\n");
            sb.Append("已经作废的旧结论不会出现在这里，别再翻旧账。\n");

            // 命中日志：让「涣散」能被看见，而不是只能凭感觉猜
            StringBuilder hit = new StringBuilder();
            hit.Append("本轮注入 ").Append(fs.Count + gs.Count).Append(" 条 · 事实 ");
            for (int i = 0; i < fs.Count && i < 3; i++)
            {
                if (i > 0) hit.Append("/");
                hit.Append(GcClip(fs[i].text, 10));
            }
            hit.Append(" · 段落 ");
            for (int i = 0; i < gs.Count && i < 2; i++)
            {
                if (i > 0) hit.Append("/");
                hit.Append(GcClip(gs[i].text, 10));
            }
            DiagOk("群聊记忆", hit.ToString());
            return sb.ToString();
        }

        // ================= 生成后吸收 =================
        private IEnumerator GcMemoAbsorb(List<GcLine> fresh)
        {
            if (gcMemoBusy || fresh == null || fresh.Count == 0) yield break;
            gcMemoBusy = true;
            GcMemoLoad();

            StringBuilder b = new StringBuilder();
            for (int i = 0; i < fresh.Count; i++)
            {
                string tx = IsGroupRedPacket(fresh[i].text)
                    ? GroupRedPacketToPromptText(fresh[i].text)
                    : ChatMessagePromptText(fresh[i].text, fresh[i].mine);
                b.Append(fresh[i].who).Append("：").Append(tx).Append('\n');
            }

            StringBuilder known = new StringBuilder();
            for (int i = 0; i < gcMemo.facts.Count; i++)
                if (gcMemo.facts[i].active)
                    known.Append("- ").Append(gcMemo.facts[i].text).Append('\n');

            string res = null, err = null;
            yield return LlmAskSub(
                "你在给一个手机群聊做长期记忆。读新的一段对话，输出严格 JSON：\n"
                + "{\"seg\":\"这一段讲了一件事，30字以内\","
                + "\"imp\":4,\"who\":\"这段主要围绕谁，没有就空字符串\","
                + "\"facts\":[{\"who\":\"这条事实属于谁 / 谁说的，群里公认就空\","
                + "\"text\":\"事实\",\"imp\":7,\"replaces\":\"被它推翻的旧事实原文，没有就空\"}]}\n"
                + "imp 是 1~10：寒暄敷衍/发表情包=2，日常闲聊/打情骂俏=4，正式约定/计划/身份/偏好/重大关系变化/严肃冲突/承诺=7，情绪剧烈=9。\n"
                + "只记以后还该记得的长期事实（宁缺毋滥，没有就 facts:[]）；寒暄、天气、此刻临时动作（如正在做饭/画图）、发表情包、熟人斗嘴吐槽、随口客套一律不进 facts。facts 最多 2 条。\n"
                + "每条事实必须写清具体人名主语，严禁省略主语或把 A 的事算到 B 头上。只输出 JSON，不要解释、不要代码块。",
                "【新的一段群聊】\n" + b.ToString()
                + "\n【目前群里公认的事（要推翻某条就在 replaces 里写它的原文）】\n"
                + (known.Length > 0 ? known.ToString() : "（暂无）\n")
                + "\n【已有的主线】\n" + gcMemo.summary,
                // 3500 只是上限。实测 deepseek-v4-pro 在 1000 / 1500 都因「思考」
                // 吃光预算返回空 JSON，抽取连续失败；放到 3500 才稳 —— 推理型模型
                // 一样能跑，只是预算要留够。
                SubMaxTokens(), 0.3f,
                delegate (string s) { res = s; },
                delegate (string e) { err = e; });

            gcMemoBusy = false;
            if (err != null)
            {
                DiagWarn("群聊记忆", "这一段没压成摘要 · " + err);
                yield break;
            }
            try
            {
                JObject o = MemExtractJson(res);
                if (o == null) { DiagWarn("群聊记忆", "摘要不是 JSON，已跳过这一段"); yield break; }

                int segImp = (o["imp"] == null) ? 4 : Mathf.Clamp((int)o["imp"], 1, 10);
                string segWho = (o["who"] == null) ? "" : ((string)o["who"]).Trim();
                string seg = (o["seg"] == null) ? "" : ((string)o["seg"]).Trim();
                long now = NowSec();
                int newFacts = 0, killed = 0, flowed = 0;

                if (seg.Length > 0)
                {
                    GcSeg g = new GcSeg();
                    g.text = GcClip(seg, 60); g.who = segWho; g.at = now; g.imp = segImp;
                    g.lineFrom = Mathf.Max(0, gcLines.Count - fresh.Count);
                    gcMemo.segs.Add(g);          // append-only，永不 RemoveAt
                }

                JArray fa = o["facts"] as JArray;
                if (fa != null)
                {
                    for (int i = 0; i < fa.Count && i < 2; i++)
                    {
                        JToken ft = fa[i];
                        string text = (ft["text"] == null) ? "" : ((string)ft["text"]).Trim();
                        if (text.Length == 0) continue;
                        text = GcClip(text, 80);
                        string who = (ft["who"] == null) ? "" : ((string)ft["who"]).Trim();
                        int imp = (ft["imp"] == null) ? 5 : Mathf.Clamp((int)ft["imp"], 1, 10);
                        string rep = (ft["replaces"] == null) ? "" : ((string)ft["replaces"]).Trim();

                        // 先把被推翻的旧事实标作废，不删除
                        if (rep.Length > 0)
                        {
                            for (int j = 0; j < gcMemo.facts.Count; j++)
                            {
                                GcFact old = gcMemo.facts[j];
                                if (!old.active) continue;
                                if (Mathf.Max(MemSim(rep, old.text), MemSim(old.text, rep)) < 0.45f) continue;
                                old.active = false; old.supersededBy = text; killed++;
                                // 这条事实之前回流过个人记忆，那里也得同步作废，
                                // 否则单聊时角色还记得已经被推翻的旧结论。
                                GcUnflowFromCharacter(old.who, old.text);
                            }
                        }
                        // 语义去重：同一件事别存三遍，只把重要度抬上去
                        bool dup = false;
                        for (int j = 0; j < gcMemo.facts.Count; j++)
                        {
                            GcFact old = gcMemo.facts[j];
                            if (!old.active) continue;
                            if (Mathf.Max(MemSim(text, old.text), MemSim(old.text, text)) <= 0.80f) continue;
                            old.imp = Mathf.Max(old.imp, imp); dup = true; break;
                        }
                        if (dup) continue;

                        GcFact f = new GcFact();
                        f.text = text; f.who = who; f.at = now; f.imp = imp; f.active = true;
                        gcMemo.facts.Add(f);
                        newFacts++;
                        if (GcFlowToCharacter(who, text, imp)) flowed++;
                    }
                }

                GcRebuildSummary();
                if (!string.IsNullOrEmpty(gcTopic)) gcMemo.topic = gcTopic;
                GcMemoSave();
                DiagOk("群聊记忆", "吸收完成 · 段落 +1（原料 " + gcMemo.segs.Count + "）· 新事实 "
                    + newFacts + " · 作废 " + killed + " · 回流个人 " + flowed);
                if (gcMemo.segs.Count >= 800)
                    DiagWarn("群聊记忆", "群档案已有 " + gcMemo.segs.Count + " 段，文件较大但原料未删");
            }
            catch (Exception e)
            {
                DiagWarn("群聊记忆", "摘要格式不对，已跳过 · " + e.Message);
            }
        }

        // 群里出现「关于某个角色」的关键事实，回流到 ta 的个人记忆。
        // 直接读盘→改→写回，完全不碰 memFacts 等全局状态，切角色不会串档。
        private bool GcFlowToCharacter(string who, string text, int imp)
        {
            if (string.IsNullOrEmpty(who) || string.IsNullOrEmpty(text)) return false;
            try
            {
                AssetCharacter c = null;
                for (int i = 0; i < members.Count; i++)
                {
                    if (!string.Equals(NameOf(members[i]), who, StringComparison.OrdinalIgnoreCase)) continue;
                    c = members[i]; break;
                }
                if (c == null) return false;

                string d = MemDirOf(FileKeyOf(c));
                if (!Directory.Exists(d)) Directory.CreateDirectory(d);
                string p = Path.Combine(d, "facts.json");
                List<MemItem> tmp = new List<MemItem>();
                MemReadItems(p, tmp);

                for (int i = 0; i < tmp.Count; i++)
                {
                    if (Mathf.Max(MemSim(text, tmp[i].text), MemSim(tmp[i].text, text)) <= 0.80f) continue;
                    tmp[i].imp = Mathf.Max(tmp[i].imp, imp);
                    WriteJsonAtomic(p, MemToJson(tmp).ToString());
                    return true;
                }

                MemItem it = new MemItem();
                it.text = text; it.at = NowSec(); it.imp = imp; it.mood = "";
                tmp.Add(it);
                while (tmp.Count > 40) tmp.RemoveAt(0);   // 和单聊 facts 的既有上限一致
                WriteJsonAtomic(p, MemToJson(tmp).ToString());
                return true;
            }
            catch (Exception e)
            {
                DiagWarn("群聊记忆", "回流到 " + who + " 失败 · " + e.Message);
                return false;
            }
        }

        // 诊断页「重新自检」会跑这个：在真实代码路径上验证检索逻辑。
        // 当前存档凑不齐 2 个人时，群聊生成测不了，至少这里能证明
        // 「旧的但重要的事不会被新的寒暄挤掉 / 作废的不注入 / 原料不删」。
        private string GcSelfTest(out bool allOk)
        {
            GcMemo saved = gcMemo;
            try
            {
                long now = NowSec();
                GcMemo t = new GcMemo();
                for (int i = 0; i < 10; i++)
                {
                    GcSeg s = new GcSeg();
                    s.text = "今天天气还行随便聊了两句 " + i;
                    s.at = now - i * 3600L; s.imp = 2;
                    t.segs.Add(s);
                }
                GcSeg old = new GcSeg();
                old.text = "大家约好下个月帮 Aya 搬家去镇东";
                old.at = now - 30L * 86400L; old.imp = 9;
                t.segs.Add(old);

                GcFact good = new GcFact();
                good.text = "Aya 下周要搬去镇东住"; good.at = now - 20L * 86400L;
                good.imp = 8; good.active = true; t.facts.Add(good);
                GcFact dead = new GcFact();
                dead.text = "Aya 之前说会一直住在城西"; dead.at = now - 40L * 86400L;
                dead.imp = 7; dead.active = false; dead.supersededBy = good.text;
                t.facts.Add(dead);
                GcFact outsider = new GcFact();
                outsider.text = "不在群里的人有一笔秘密存款"; outsider.who = "__不在群里的人__";
                outsider.at = now; outsider.imp = 9; outsider.active = true;
                t.facts.Add(outsider);
                GcFact chit = new GcFact();
                chit.text = "刚才有人说了句哈哈"; chit.at = now; chit.imp = 2;
                chit.active = true; t.facts.Add(chit);

                gcMemo = t;
                const string Q = "搬家 镇东";
                List<GcSeg> gs = GcTopSegs(Q, 5);
                List<GcFact> fs = GcTopFacts(Q, 5);

                bool oldKept = false;
                for (int i = 0; i < gs.Count; i++) if (gs[i] == old) oldKept = true;
                bool factKept = false, deadGone = true, outsiderGone = true;
                for (int i = 0; i < fs.Count; i++)
                {
                    if (fs[i] == good) factKept = true;
                    if (fs[i] == dead) deadGone = false;
                    if (fs[i] == outsider) outsiderGone = false;
                }
                bool rawKept = gcMemo.segs.Count == 11 && gcMemo.facts.Count == 4;

                allOk = oldKept && factKept && deadGone && outsiderGone && rawKept;
                return "旧重点 " + (oldKept ? "在" : "丢了") + " · 相关事实 " + (factKept ? "在" : "丢了")
                    + " · 作废 " + (deadGone ? "已排除" : "漏进来了") + " · 角色隔离 "
                    + (outsiderGone ? "生效" : "失效") + " · 原料 " + (rawKept ? "未删" : "被删");
            }
            catch (Exception e)
            {
                allOk = false;
                return "自检跑不起来 · " + e.Message;
            }
            finally { gcMemo = saved; }
        }

        // 群档案里某条事实被标作废时，同步把已经回流到个人 facts.json 的那份删掉。
        // 单聊的 MemItem 没有 active 字段，只能移除；原料仍留在群档案里（active=false）。
        private void GcUnflowFromCharacter(string who, string oldText)
        {
            if (string.IsNullOrEmpty(who) || string.IsNullOrEmpty(oldText)) return;
            try
            {
                AssetCharacter c = null;
                for (int i = 0; i < members.Count; i++)
                {
                    if (!string.Equals(NameOf(members[i]), who, StringComparison.OrdinalIgnoreCase)) continue;
                    c = members[i]; break;
                }
                if (c == null) return;
                string p = Path.Combine(MemDirOf(FileKeyOf(c)), "facts.json");
                if (!File.Exists(p)) return;
                List<MemItem> tmp = new List<MemItem>();
                MemReadItems(p, tmp);
                int removed = 0;
                for (int i = tmp.Count - 1; i >= 0; i--)
                {
                    if (Mathf.Max(MemSim(oldText, tmp[i].text), MemSim(tmp[i].text, oldText)) < 0.55f) continue;
                    tmp.RemoveAt(i); removed++;
                }
                if (removed == 0) return;
                WriteJsonAtomic(p, MemToJson(tmp).ToString());
                DiagOk("群聊记忆", "同步作废个人记忆 " + who + " · 移除 " + removed + " 条");
            }
            catch (Exception e)
            {
                DiagWarn("群聊记忆", "同步作废 " + who + " 失败 · " + e.Message);
            }
        }

        // 「清空重开」：只清这一段的对话和群档案，不碰单聊记录
        private void GcResetSegment()
        {
            gcLines.Clear();
            gcMemo = null;
            gcMemoKey = "";
            gcScroll = new Vector2(0f, 20000f);
            SaveGroupChat();
            try
            {
                string mp = GcMemoPath();
                if (File.Exists(mp)) File.Delete(mp);
            }
            catch { }
        }

        // ============ 记住上次选了哪几个人 ============
        private void GcSavePick()
        {
            try
            {
                if (gcPick.Count < 2) return;
                JArray a = new JArray();
                for (int i = 0; i < gcPick.Count; i++) a.Add(FileKeyOf(gcPick[i]));
                JObject o = new JObject();
                o["members"] = a;
                WriteJsonAtomic(GcLastPath(), o.ToString());
            }
            catch { }
        }

        private void GcRestorePick()
        {
            try
            {
                string p = GcLastPath();
                if (!File.Exists(p)) return;
                JObject o = JObject.Parse(File.ReadAllText(p, Encoding.UTF8));
                JArray a = o["members"] as JArray;
                if (a == null) return;
                for (int i = 0; i < a.Count && gcPick.Count < 3; i++)
                {
                    string k = a[i].ToString();
                    for (int j = 0; j < members.Count; j++)
                    {
                        if (FileKeyOf(members[j]) != k) continue;
                        if (!gcPick.Contains(members[j])) gcPick.Add(members[j]);
                        break;
                    }
                }
            }
            catch { }
        }
    }
}
