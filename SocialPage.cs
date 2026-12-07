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
        private class GcLine
        {
            public string who = "";
            public string text = "";
            public string to = "";        // 回复谁（空=直接评论楼主）
            // 真群聊加的：时间戳（unix 秒）和「是不是我发的」。
            // 旧档没有这两个字段，读出来是 0 / false，不影响老记录。
            public long at = 0;
            public bool mine = false;
        }

        private class Comment
        {
            public string who = "";
            public string text = "";
            public string to = "";        // 回复谁（空 = 直接评论楼主）
        }

        private class Moment
        {
            public string author = "";
            public string text = "";
            public string likes = "";
            public string img = "";   // moments_img 下的文件名，空 = 没图
            public long at = 0;       // 发布时间（unix 秒）。0 = 老存档没有，退回全局 stamp
            public readonly List<Comment> comments = new List<Comment>();
        }

        // ---------- 群聊 ----------
        private readonly List<AssetCharacter> gcPick = new List<AssetCharacter>();
        private string gcTopic = "";
        private bool gcBusy = false;
        private string gcErr = "";
        private readonly List<GcLine> gcLines = new List<GcLine>();
        private Vector2 gcScroll = new Vector2(0f, 20000f);
        private string gcLoadedKey = "";

        // ---------- 朋友圈 ----------
        private readonly List<Moment> moments = new List<Moment>();
        private bool momentsBusy = false;
        private float momentsStartedAt = 0f;   // 防卡死：协程异常退出时 busy 会一直 true
        private string momentsErr = "";
        private string momentsStamp = "";
        private Vector2 momentsScroll = Vector2.zero;
        private bool momentsLoaded = false;
        private ConfigEntry<bool> cfgMomentsPhoto;   // 朋友圈配图开关
        private ConfigEntry<int> cfgMoCommentTok;    // 朋友圈评论回复最大 token
        private ConfigEntry<int> cfgMoFeedTok;       // 刷新朋友圈最大 token
        private ConfigEntry<string> cfgMoCommentPrompt; // 自定义评论回复提示词（空 = 默认）
        private ConfigEntry<string> cfgMoFeedPrompt;    // 自定义刷朋友圈提示词（空 = 默认）
        private ConfigEntry<bool> cfgMoAutoPost;        // NPC 后台定时自动发朋友圈（默认关闭，省钱零消耗）
        private ConfigEntry<int> cfgMoAutoIntervalMin;  // 自动发朋友圈冷却（现实分钟：15 / 30 / 60）
        private float moNextAutoAt = -1f;
        private int moSetFrom = 9;
        private string moTokCmBuf = "4000";
        private string moTokFeedBuf = "8000";
        private string moPromptBuf = "";
        private string moFeedPromptBuf = "";
        private string moSetSaved = "";
        private Vector2 moSetScroll = Vector2.zero;
        private GUIStyle momentsLink;
        // 仿朋友圈用的一套字号（微信：昵称 14、正文 15、时间 12、互动 12.5）
        private GUIStyle wxName, wxText, wxTime, wxLike, wxCm, wxCoverName;

        // ================= 群聊 =================
        // 老逻辑：按「当前选中的几个人」算 key，换人就换档，重启后成员顺序一变就读不到
        // （她看到的「退出就清空」）。现在真群聊有自己的 id，档案挂在群上：
        // gcRoomId 非空时，key 直接用群 id，和当前存档里还剩哪些人对不上也没关系。
        private string GcKey(string rid = null)
        {
            string use = (rid == null) ? roomId : rid;
            if (!string.IsNullOrEmpty(use)) return "r_" + use;
            List<string> ks = new List<string>();
            for (int i = 0; i < gcPick.Count; i++) ks.Add(FileKeyOf(gcPick[i]));
            ks.Sort(StringComparer.Ordinal);
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < ks.Count; i++)
            {
                if (i > 0) sb.Append('_');
                sb.Append(ks[i]);
            }
            return sb.ToString();
        }

        private string GcPath(string rid = null)
        {
            string use = (rid == null) ? roomId : rid;
            if (!string.IsNullOrEmpty(use)) return Path.Combine(ChatDir, "g_" + use + ".json");
            return Path.Combine(ChatDir, "gc_" + GcKey() + ".json");
        }

        private void OpenGroupChat()
        {
            // 群现在是独立实体（groups.json），先进列表让她自己挑，
            // 不要再拿上次 gcPick 猜一个群 —— 猜不到就是「这个群不见了」。
            page = 24;
            gcErr = "";
            // 读群 / 选人由 RoomOpen 负责，这里不再提前猜一个群。
        }

        private void LoadGroupChat()
        {
            string k = GcKey();
            // 这个群正在写字，内存里的行还没落盘；此时重读 = 把它们冲掉
            if (!string.IsNullOrEmpty(gcBusyKey) && gcBusyKey == k) return;
            if (k == gcLoadedKey) return;
            gcLoadedKey = k;
            gcLines.Clear();
            gcTopic = "";
            try
            {
                string p = GcPath();
                if (!File.Exists(p)) return;
                JObject o = JObject.Parse(File.ReadAllText(p, Encoding.UTF8));
                gcTopic = (o["topic"] == null) ? "" : (string)o["topic"];
                JArray arr = (JArray)o["lines"];
                if (arr == null) return;
                for (int i = 0; i < arr.Count; i++)
                {
                    GcLine l = new GcLine();
                    l.who = (arr[i]["who"] == null) ? "" : (string)arr[i]["who"];
                    l.text = (arr[i]["text"] == null) ? "" : (string)arr[i]["text"];
                    try
                    {
                        l.at = (arr[i]["at"] == null) ? 0L : (long)arr[i]["at"];
                        l.mine = (arr[i]["mine"] != null) && (bool)arr[i]["mine"];
                    }
                    catch { }
                    if (l.text.Length > 0) gcLines.Add(l);
                }
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] load group chat: " + e.Message); }
        }

        // rid 不为 null 时按指定群存：等回复的期间玩家退出了群页，roomId 会被清空，
        // 那时再存就会掉进"按成员拼 key"的另一份文件里 —— 再进来自然看不到。
        private void SaveGroupChat(string rid = null)
        {
            try
            {
                // 真群里成员可能一个都不在当前存档（全离线），这种也要能存下来，
                // 否则换存档群聊就成只读的了。
                bool useRoom = !string.IsNullOrEmpty((rid == null) ? roomId : rid);
                if (!useRoom && gcPick.Count < 2) return;
                JObject o = new JObject();
                o["topic"] = gcTopic;
                JArray arr = new JArray();
                for (int i = 0; i < gcLines.Count; i++)
                {
                    JObject l = new JObject();
                    l["who"] = gcLines[i].who;
                    l["text"] = gcLines[i].text;
                    l["at"] = gcLines[i].at;
                    l["mine"] = gcLines[i].mine;
                    arr.Add(l);
                }
                o["lines"] = arr;
                WriteJsonAtomic(GcPath(rid), o.ToString());   // 原子写 + 无 BOM，崩了也不会留半个 JSON
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] save group chat: " + e.Message); }
        }

        private void StartGroupChat()
        {
            if (gcBusy || gcPick.Count < 2) return;
            gcBusy = true;
            gcErr = "";
            gcBusyKey = GcKey();
            StartCoroutine(GenGroupChat());
        }

        // 这一批是从哪一行开始的：重 roll 时整段删掉，而不是猜条数
        private int gcBatchStart = -1;
        // 正在生成哪个群：生成期间不能拿旧文件覆盖内存，否则刚写的行会被吞
        private string gcBusyKey = "";

        // 宽松匹配：完全相等，或一方包含另一方且长度够（如"林青"与"小青"不算包含）
        private bool GcIsMemberName(string w)
        {
            if (string.IsNullOrEmpty(w)) return false;
            for (int i = 0; i < gcPick.Count; i++)
            {
                string n = NameOf(gcPick[i]);
                if (string.IsNullOrEmpty(n)) continue;
                if (n == w) return true;
                if (n.Length >= 2 && w.Length >= 2 && (n.Contains(w) || w.Contains(n))) return true;
            }
            return false;
        }

        private IEnumerator GenGroupChat()
        {
            gcBatchStart = gcLines.Count;
            string ridOfBatch = roomId;   // 生成期间可能退出群页，roomId 会被清空
            StringBuilder sys = new StringBuilder();
            sys.Append("你在写《Paralives》里几个市民之间的手机群聊记录。\n");
            sys.Append("规则：\n");
            sys.Append("- 只输出对话，一行一条，格式：名字：内容\n");
            sys.Append("- 一共 8~14 行，短句、口语，可以打断、接梗、敷衍、冷场\n");
            sys.Append("- 严格符合每个人的年龄、性格、所处状态与人物设定\n");
            sys.Append("- 不要旁白、不要括号动作、不要出现 AI 或模型字样\n");
            sys.Append("- 如果给了上一段对话和群里的旧事，就自然接下去，别重复已经说过的内容\n");
            sys.Append("- 记忆里带 [名字] 标记的事只有那个人清楚，别让不知情的人主动提起\n");
            // 把「谁能说话」钉死：模型经常顺着上文替玩家写一条
            StringBuilder whoSb = new StringBuilder();
            for (int i = 0; i < gcPick.Count; i++)
            {
                if (IsBoundSelf(gcPick[i])) continue;
                if (whoSb.Length > 0) whoSb.Append("、");
                whoSb.Append(NameOf(gcPick[i]));
            }
            if (whoSb.Length > 0)
            {
                sys.Append("- 这一段里只能出现这几个名字：").Append(whoSb).Append('\n');
                // 不是"不许提玩家"，而是"别问 ta 等 ta 回答"——
                // 直接禁止提到，写出来的对话反而会像没人在场，上下文也会断。
                sys.Append("- 手机主人（").Append(RoomMe()).Append("）在场但不说话：可以提到 ta、议论 ta、拿 ta 开玩笑，"
                   + "但不要向 ta 提问、等 ta 接话，也不要写 ta 的发言\n");
                sys.Append("- 只要写了以「我」「").Append(RoomMe()).Append("」或名单外名字开头的行，那一行就会被整行丢掉，"
                   + "所以宁可让角色自己把话接下去\n");
            }

            // 检索用的「当前话题」：话题框 + 最近十行原文。
            StringBuilder qb = new StringBuilder();
            qb.Append(gcTopic == null ? "" : gcTopic);
            for (int i = Math.Max(0, gcLines.Count - 10); i < gcLines.Count; i++)
                qb.Append(' ').Append(gcLines[i].text);
            string gcScan = qb.ToString();

            List<string> gcNames = new List<string>();
            for (int i = 0; i < gcPick.Count; i++)
                if (!IsBoundSelf(gcPick[i])) gcNames.Add(NameOf(gcPick[i]));
            string[] gcActive = gcNames.ToArray();

            StringBuilder user = new StringBuilder();
            // ② 世界书 · 角色前 (pos = 0)
            string wbGc0 = WbCollectBlock(gcScan, "", 0, true, null, gcActive);
            if (wbGc0.Length > 0) user.Append(wbGc0).Append('\n');

            // ③ User & Char 角色列表
            user.Append("【手机主人（User）】").Append(BuildMeContextLine(null)).Append('\n');
            user.Append("【在群里的人（Char）】\n");
            for (int i = 0; i < gcPick.Count; i++)
            {
                if (IsBoundSelf(gcPick[i])) continue;
                user.Append(ShortCard(gcPick[i]));
            }

            // ④ 世界书 · 角色后 (pos = 1)
            string wbGc1 = WbCollectBlock(gcScan, "", 1, true, null, gcActive);
            if (wbGc1.Length > 0) user.Append('\n').Append(wbGc1);

            // ⑤ 记忆
            string memo = GcMemoPrompt(gcScan);
            if (memo.Length > 0) user.Append('\n').Append(memo);

            // ⑥ 聊天上下文
            if (gcLines.Count > 0)
            {
                user.Append("\n【刚才聊到这里，接着往下写】\n");
                int from = Math.Max(0, gcLines.Count - 10);
                for (int i = from; i < gcLines.Count; i++)
                    user.Append(gcLines[i].who).Append("：").Append(GroupRedPacketToPromptText(gcLines[i].text)).Append('\n');
            }

            // ⑦ 世界书 · 场景深度 (pos = 4)
            string wbGc4 = WbCollectBlock(gcScan, "", 4, true, null, gcActive);
            if (wbGc4.Length > 0) user.Append('\n').Append(wbGc4);
            user.Append("\n【他们在聊】\n");
            string t = (gcTopic == null) ? "" : gcTopic.Trim();
            user.Append(t.Length > 0 ? t : "随便什么日常话题，自然一点。");
            user.Append("\n\n现在开始写这段群聊。");

            string res = null;
            string err = null;
            // 4000 只是上限，不是实际消耗。推理模型的 max_tokens 是「思考 + 输出」
            // 一起算：700 会被吃光，2000 在 deepseek-v4-pro 上实测照样返回空内容
            // （02:15 报「到达 token 上限」）。正文走主 API，额度就得按主模型留。
            yield return LlmAsk(sys.ToString(), user.ToString(), 4000, 1.05f,
                delegate(string s) { res = s; },
                delegate(string e) { err = e; });

            gcBusy = false;
            if (err != null) { gcErr = err; yield break; }
            try { FbJudgeGroupDialogue(gcPick, res); } catch { }

            // 不再 gcLines.Clear()：新的一段**追加**到历史后面，群聊记录才会越攒越长
            List<GcLine> fresh = new List<GcLine>();
            string[] raw = (res == null) ? new string[0] : res.Replace("\r", "").Split('\n');
            for (int i = 0; i < raw.Length; i++)
            {
                string line = raw[i].Trim();
                if (line.Length == 0) continue;
                int cut = line.IndexOf('：');
                if (cut < 0) cut = line.IndexOf(':');
                if (cut <= 0 || cut >= line.Length - 1) continue;
                GcLine l = new GcLine();
                l.who = line.Substring(0, cut).Trim().Trim('*', '[', ']', ' ');
                l.text = WxCleanEmoji(line.Substring(cut + 1).Trim());
                if (l.text.Length > 0) fresh.Add(l);
            }
            // 模型仍可能替玩家或凭空捏一个人说话。
            // 开关关掉时完全不管，交回给提示词（她说模型已经很听话了，不需要硬拦）。
            bool strictSpeakers = (gcStrictCfg == null) || gcStrictCfg.Value;
            string meNow = RoomMe();
            int dropped = 0;
            for (int i = fresh.Count - 1; i >= 0; i--)
            {
                string w = fresh[i].who == null ? "" : fresh[i].who.Trim();
                bool isPlayer = strictSpeakers
                    && (w == "我" || w == meNow || w == "玩家" || w.Length == 0);
                if (isPlayer)
                {
                    fresh.RemoveAt(i);
                    dropped++;
                }
                else if (gcPick.Count > 0 && !GcIsMemberName(w))
                {
                    // 只记一笔，不删：模型常把全名简写成昵称，
                    // 按名字硬删会把整段对话清空 —— 那比多出一条更糟。
                    Logger.LogInfo("[AICHAT] group chat: unknown speaker '" + w + "' (kept)");
                }
            }
            if (dropped > 0)
                Logger.LogInfo("[AICHAT] group chat: dropped " + dropped + " line(s) not from picked members");

            if (fresh.Count == 0) { gcBusyKey = ""; gcErr = "这些都不是群里的成员在说话，再点一次"; yield break; }

            for (int i = 0; i < fresh.Count; i++) gcLines.Add(fresh[i]);
            while (gcLines.Count > 200) gcLines.RemoveAt(0);   // 留最近 200 行，文件不会无限涨
            gcScroll = new Vector2(0f, 20000f);
            SaveGroupChat(ridOfBatch);
            GcSavePick();
            gcBusyKey = "";
            StartCoroutine(GcMemoAbsorb(fresh));   // 后台把这一段压成群档案，不阻塞界面
            Logger.LogInfo("[AICHAT] group chat appended: " + fresh.Count + " lines / total " + gcLines.Count);
        }


        // 每行高度会算两遍（一次算内容总高、一次绘制），200 行就是 400 次 CalcHeight/帧。
        // 文本没变就复用上次的结果，宽度变了才整张清空重算。
        private readonly Dictionary<string, float> gcHCache = new Dictionary<string, float>();
        private float gcHW = -1f;

        private float GcLineHeight(string text, float maxW)
        {
            BuildChatStyles();
            if (!Mathf.Approximately(gcHW, maxW)) { gcHCache.Clear(); gcHW = maxW; }
            string k = text == null ? "" : text;
            float cached;
            if (gcHCache.TryGetValue(k, out cached)) return cached;
            float h = 34f;
            try { h = sBubble.CalcHeight(new GUIContent(k), maxW - 26f) + 20f; } catch { }
            h = Mathf.Max(34f, h);
            if (gcHCache.Count > 600) gcHCache.Clear();
            gcHCache[k] = h;
            return h;
        }

        // ================= 朋友圈 =================
        private void InitMomentsCfg()
        {
            if (cfgMomentsPhoto == null)
                cfgMomentsPhoto = Config.Bind("Moments", "Photo", true,
                    "朋友圈配图：关掉后不再给动态拍照，已有的图也不显示");
            if (cfgMoCommentTok == null)
                cfgMoCommentTok = Config.Bind("Moments", "CommentMaxTokens", 4000,
                    "朋友圈评论回复的最大 token 上限（推理模型含思考过程，建议 2000~6000）。");
            if (cfgMoFeedTok == null)
                cfgMoFeedTok = Config.Bind("Moments", "FeedMaxTokens", 8000,
                    "刷新朋友圈动态的最大 token 上限（推理模型含思考过程，建议 4000~12000）。");
            if (cfgMoCommentPrompt == null)
                cfgMoCommentPrompt = Config.Bind("Moments", "CommentPrompt", "",
                    "朋友圈评论回复的系统提示词（留空则使用内置默认提示词）。");
            if (cfgMoFeedPrompt == null)
                cfgMoFeedPrompt = Config.Bind("Moments", "FeedPrompt", "",
                    "刷新朋友圈动态的系统提示词（留空则使用内置默认提示词）。");
            if (cfgMoAutoPost == null)
                cfgMoAutoPost = Config.Bind("Moments", "AutoPost", false,
                    "NPC 后台定时自动发朋友圈（默认关闭，开启后每隔设定分钟自动刷新动态）。");
            if (cfgMoAutoIntervalMin == null)
                cfgMoAutoIntervalMin = Config.Bind("Moments", "AutoIntervalMin", 30,
                    "NPC 自动发朋友圈间隔（现实分钟：15 / 30 / 60）。");
        }

        private bool MoAutoPostOn
        {
            get { InitMomentsCfg(); return cfgMoAutoPost.Value; }
        }

        private int MoAutoIntervalMin
        {
            get { InitMomentsCfg(); return Mathf.Clamp(cfgMoAutoIntervalMin.Value, 5, 240); }
        }

        // 挂在 Update：开启「后台自动发朋友圈」后，每隔设定现实分钟在后台静默触发一次 NPC 发动态
        private void TickAutoMoments()
        {
            if (!MoAutoPostOn) { moNextAutoAt = -1f; return; }
            float now = Time.realtimeSinceStartup;
            if (moNextAutoAt < 0f)
            {
                // 首次开启/刚进游戏时先等一个完整间隔，避免刚启动就消耗 Token
                moNextAutoAt = now + MoAutoIntervalMin * 60f;
                return;
            }
            if (now < moNextAutoAt) return;
            moNextAutoAt = now + MoAutoIntervalMin * 60f;

            if (momentsBusy || commentBusy) return;
            if (members == null || members.Count == 0) return;
            try { if (ParaTime.TotalMinutes <= 0.0) return; } catch { return; }
            if (cfgKey == null || string.IsNullOrEmpty(cfgKey.Value) || cfgKey.Value.Trim().Length == 0) return;

            Logger.LogInfo("[MOMENTS] auto-post timer triggered (" + MoAutoIntervalMin + "m)");
            RefreshMoments();
        }

        private int MoCommentMaxTok
        {
            get { InitMomentsCfg(); return Mathf.Clamp(cfgMoCommentTok.Value, 256, 32000); }
        }

        private int MoFeedMaxTok
        {
            get { InitMomentsCfg(); return Mathf.Clamp(cfgMoFeedTok.Value, 512, 32000); }
        }

        private static string DefaultMoCommentPrompt()
        {
            return "你在写《Paralives》市民在朋友圈里的真实回复。\n"
                + "只写市民说的话，一行一条。若直接评论主楼，格式：名字：内容；若是回复某人的评论（楼中楼），格式：名字 回复 对象：内容\n"
                + "写 1~2 条：口语、简短自然（每条 10~35 字，务必把话说完整不要半截断掉），符合各自性格与人际关系。\n"
                + "注意分清谁是动态作者、谁是用户本人（若动态作者就是用户，不要把用户当成第三方）。\n"
                + "绝对不要替用户发言、不要旁白、不要括号动作、不要把用户的昵称当成市民。\n"
                + "- 必须紧扣动态正文、配图内容（如有）以及用户最新那句评论来回应。\n"
                + "- 不要用「好久不见」「最近怎么样」这类无关寒暄敷衍。\n"
                + "- 日常留言**句末不要加句号「。」**（问号、叹号、逗号正常用；只有表达无语、冷场或强忍生气时才刻意用句号）。";
        }

        private static string DefaultMoFeedPrompt()
        {
            return "你在为《Paralives》里的市民生成真实的微信朋友圈信息流。\n"
                + "只输出 JSON 数组，3~4 条，紧凑输出（不要缩进、不要换行排版），每条字段：\n"
                + "[{\"author\":\"名字\",\"event\":\"这条动态由什么引发，一句话\",\"scene\":\"food|computer|sit|weather|street|hobby|home|selfie|none\",\"pose\":\"happy|food|tired|think|shy|angry|wave|cool\",\"text\":\"正文\",\"likes\":[\"名字\"],\"comments\":[{\"who\":\"名字\",\"to\":\"回复对象(评主楼留空)\",\"text\":\"评论\"}]}]\n"
                + "要求：\n"
                + "- **朋友圈是对外展示的生活日常切片，不是私聊记录的延续**：优先写各自独立的生活琐事——天气、咖啡/外卖/做饭、通勤路遇、听歌看剧、工作/学习疲惫、街边小猫、随手感慨、发呆轻吐槽等\n"
                + "- **严禁把私密聊天、私密关系细节直接抖到公屏上**；下方如果给了「最近记得的事」，3~4 条里**最多只有 1 条**可以极其含蓄地借一点情绪余韵，其余必须是完全独立的新鲜生活日常，放心自由发挥生活细节\n"
                + "- 想加表情就用 ♥ ★ ☺ ♪ ☀ 这几种单色符号，最多 1 个；不要用彩色 emoji（界面排不出来）\n"
                + "- scene 决定去哪个 3D 片场配图：food=干饭/厨房；computer=电脑/书桌；sit=坐姿休闲；weather=天气/风景；street=出门/街拍；hobby=兴趣/才艺；home=宅家/客厅；selfie=自拍/穿搭；none=纯文字不配图。最多一半带图，纯感慨/吐槽一律 none\n"
                + "- pose 决定拍照动作：happy/food/tired/think/shy/angry/wave/cool，需与正文情绪贴合\n"
                + "- text 15~45 字，口语自然，**不要描述照片本身**（别写「看我的自拍」），图和文要互补\n"
                + "- 每条带 1~2 条评论，短、口语、带各自口气；**如果是作者回复别人的评论，或某人接上一条评论的话，务必在 \"to\" 里填被回复人的名字**（直接评论主楼则 \"to\" 留空）\n"
                + "- 日常正文与评论**句末不要加句号「。」**（问号、叹号、逗号正常用；只有表达无语、冷场或强忍生气时才刻意用句号）\n"
                + "- author / likes / comments 里的名字必须**照抄**名单里的写法；全部由市民自己发、自己评，不要替玩家写任何一句\n"
                + "- 不要解释、不要代码块、不要多余文字";
        }

        private void OpenMomentsSettings(int from)
        {
            InitMomentsCfg();
            moSetFrom = from;
            moTokCmBuf = MoCommentMaxTok.ToString();
            moTokFeedBuf = MoFeedMaxTok.ToString();
            moPromptBuf = string.IsNullOrEmpty(cfgMoCommentPrompt.Value)
                ? DefaultMoCommentPrompt()
                : cfgMoCommentPrompt.Value;
            moFeedPromptBuf = string.IsNullOrEmpty(cfgMoFeedPrompt.Value)
                ? DefaultMoFeedPrompt()
                : cfgMoFeedPrompt.Value;
            moSetSaved = "";
            moSetScroll = Vector2.zero;
            page = 26;
        }

        private void DrawMomentsSettings(float top)
        {
            ApBg();
            BuildAppUi();
            BuildChatStyles();
            InitMomentsCfg();

            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            ApBack(top + 6f, "朋友圈设置", "最大 Token 与刷动态 / 评论提示词", delegate { page = moSetFrom; });

            float viewTop = top + 56f;
            float footH = 56f;
            float viewH = H - (viewTop - PanelRect.y) - footH - 12f;
            if (viewH < 120f) viewH = 120f;
            Rect view = new Rect(px, viewTop, pw, viewH);
            float cw = pw - 8f;
            StudioLoadSpots();
            float autoCardH = MoAutoPostOn ? 88f : 52f;
            float contentH = 888f + autoCardH + 14f;
            moSetScroll = DragScroll("moSettings", view, moSetScroll, contentH);
            moSetScroll = GUI.BeginScrollView(view, moSetScroll, new Rect(0f, 0f, cw, contentH),
                                              false, false, GUIStyle.none, GUIStyle.none);

            float y = 2f;
            ApSection(0f, y, "生成上限与配图"); y += 22f;
            float c1H = 148f;
            ApCard(new Rect(0f, y, cw, c1H));

            GUI.Label(new Rect(14f, y + 12f, 160f, 22f), "评论回复最大 Token", apBody);
            Rect rCmTok = new Rect(cw - 110f, y + 8f, 96f, 28f);
            ApField(rCmTok, 8f, GUI.GetNameOfFocusedControl() == "moCmTok");
            GUI.SetNextControlName("moCmTok");
            moTokCmBuf = GUI.TextField(new Rect(rCmTok.x + 8f, rCmTok.y + 2f, rCmTok.width - 16f, 24f),
                                       moTokCmBuf == null ? "" : moTokCmBuf, 6, sInput);

            ApLine(14f, y + 46f, cw - 28f);
            GUI.Label(new Rect(14f, y + 56f, 160f, 22f), "刷朋友圈最大 Token", apBody);
            Rect rFdTok = new Rect(cw - 110f, y + 52f, 96f, 28f);
            ApField(rFdTok, 8f, GUI.GetNameOfFocusedControl() == "moFdTok");
            GUI.SetNextControlName("moFdTok");
            moTokFeedBuf = GUI.TextField(new Rect(rFdTok.x + 8f, rFdTok.y + 2f, rFdTok.width - 16f, 24f),
                                         moTokFeedBuf == null ? "" : moTokFeedBuf, 6, sInput);

            ApLine(14f, y + 92f, cw - 28f);
            GUI.Label(new Rect(14f, y + 102f, 180f, 22f), "发动态自动配图", apBody);
            ApSwitch(new Rect(cw - 60f, y + 100f, 46f, 28f), MomentsPhotoOn,
                  delegate(bool v)
                  {
                      cfgMomentsPhoto.Value = v;
                      Config.Save();
                  }, "mo_photo");
            y += c1H + 14f;

            // NPC 后台自动发朋友圈（默认关闭省 Token，开启后可按现实 15/30/60 分钟自动刷动态）
            Rect autoCard = new Rect(0f, y, cw, autoCardH);
            ApCard(autoCard);
            GUI.Label(new Rect(14f, y + 7f, cw - 80f, 18f), "NPC 后台自动发朋友圈", St(13, WxInk, TextAnchor.MiddleLeft, true));
            GUI.Label(new Rect(14f, y + 26f, cw - 80f, 16f),
                MoAutoPostOn ? ("每 " + MoAutoIntervalMin + " 分钟（现实）自动刷动态") : "默认关闭（仅手动刷新，零额外消耗）", apSub);
            ApSwitch(new Rect(cw - 60f, y + 12f, 46f, 26f), MoAutoPostOn,
                delegate(bool v)
                {
                    cfgMoAutoPost.Value = v;
                    moNextAutoAt = v ? (Time.realtimeSinceStartup + MoAutoIntervalMin * 60f) : -1f;
                    Config.Save();
                }, "mo_auto_post");
            if (MoAutoPostOn)
            {
                int[] opts = new int[] { 15, 30, 60 };
                float ow = (cw - 28f - 12f) / 3f;
                for (int oi = 0; oi < opts.Length; oi++)
                {
                    Rect oR = new Rect(14f + oi * (ow + 6f), y + 52f, ow, 26f);
                    bool hit = (MoAutoIntervalMin == opts[oi]);
                    ApFill(oR, 13f, hit ? WxAcc : (darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.05f)));
                    GUI.Label(oR, opts[oi] + " 分钟", St(11, hit ? WxOnAcc : WxInk, TextAnchor.MiddleCenter, false));
                    if (GUI.Button(oR, GUIContent.none, GUIStyle.none))
                    {
                        cfgMoAutoIntervalMin.Value = opts[oi];
                        moNextAutoAt = Time.realtimeSinceStartup + opts[oi] * 60f;
                        Config.Save();
                    }
                }
            }
            y += autoCardH + 14f;

            GUI.Label(new Rect(2f, y, cw - 4f, 34f),
                      "推理模型（如 Gemini 2.5/3）的 Token 包含思考过程，建议评论上限 2000~4000。带图动态已自动附带原图传给视觉模型。",
                      apHint);
            y += 40f;

            // 快捷入口：直达独立「片场」App 管理多机位外景库，保持本设置页清爽不冗余
            Rect stEntry = new Rect(0f, y, cw, 52f);
            ApCard(stEntry);
            GUI.Label(new Rect(14f, y + 7f, cw - 92f, 20f), "3D 虚拟片场外景库", St(13, WxInk, TextAnchor.MiddleLeft, true));
            GUI.Label(new Rect(14f, y + 28f, cw - 92f, 16f),
                "已收录 " + studioSpotList.Count + " 个机位 · 同标签随机抽签 · 支持站/坐/空镜", apSub);
            ApButton(new Rect(cw - 76f, y + 11f, 64f, 30f), "去管理", delegate { OpenStudioApp(26); }, false);
            y += 62f;

            ApSection(0f, y, "刷朋友圈动态提示词（可自由修改）"); y += 22f;
            float fBoxH = 236f;
            Rect fBoxR = new Rect(0f, y, cw, fBoxH);
            ApField(fBoxR, 12f, GUI.GetNameOfFocusedControl() == "moFeedPrompt");
            GUI.SetNextControlName("moFeedPrompt");
            moFeedPromptBuf = GUI.TextArea(new Rect(fBoxR.x + 10f, fBoxR.y + 8f, fBoxR.width - 20f, fBoxR.height - 16f),
                                           moFeedPromptBuf == null ? "" : moFeedPromptBuf, 2400, apArea);
            y += fBoxH + 14f;

            ApSection(0f, y, "评论回复提示词（可自由修改）"); y += 22f;
            float boxH = 216f;
            Rect boxR = new Rect(0f, y, cw, boxH);
            ApField(boxR, 12f, GUI.GetNameOfFocusedControl() == "moPrompt");
            GUI.SetNextControlName("moPrompt");
            moPromptBuf = GUI.TextArea(new Rect(boxR.x + 10f, boxR.y + 8f, boxR.width - 20f, boxR.height - 16f),
                                       moPromptBuf == null ? "" : moPromptBuf, 2000, apArea);
            y += boxH + 10f;

            if (!string.IsNullOrEmpty(moSetSaved))
                GUI.Label(new Rect(2f, y, cw - 4f, 18f), moSetSaved, apSub);

            GUI.EndScrollView();

            // 底部保存 / 恢复默认
            float by = PanelRect.y + H - footH - 8f;
            float btnW = (pw - 10f) * 0.5f;
            ApButton(new Rect(px, by, btnW, 40f), "恢复默认", delegate
            {
                moTokCmBuf = "4000";
                moTokFeedBuf = "8000";
                moPromptBuf = DefaultMoCommentPrompt();
                moFeedPromptBuf = DefaultMoFeedPrompt();
                cfgMoCommentTok.Value = 4000;
                cfgMoFeedTok.Value = 8000;
                cfgMoCommentPrompt.Value = "";
                cfgMoFeedPrompt.Value = "";
                Config.Save();
                moSetSaved = "已恢复默认设置";
            }, false);
            ApButton(new Rect(px + btnW + 10f, by, btnW, 40f), "保存设置", delegate
            {
                int vCm = 4000, vFd = 8000;
                int.TryParse((moTokCmBuf == null ? "" : moTokCmBuf).Trim(), out vCm);
                int.TryParse((moTokFeedBuf == null ? "" : moTokFeedBuf).Trim(), out vFd);
                vCm = Mathf.Clamp(vCm <= 0 ? 4000 : vCm, 256, 32000);
                vFd = Mathf.Clamp(vFd <= 0 ? 8000 : vFd, 512, 32000);
                cfgMoCommentTok.Value = vCm;
                cfgMoFeedTok.Value = vFd;
                string pr = (moPromptBuf == null) ? "" : moPromptBuf.Trim();
                cfgMoCommentPrompt.Value = (pr == DefaultMoCommentPrompt().Trim()) ? "" : pr;
                string fpr = (moFeedPromptBuf == null) ? "" : moFeedPromptBuf.Trim();
                cfgMoFeedPrompt.Value = (fpr == DefaultMoFeedPrompt().Trim()) ? "" : fpr;
                Config.Save();
                moTokCmBuf = vCm.ToString();
                moTokFeedBuf = vFd.ToString();
                moSetSaved = "已保存（评论上限 " + vCm + " / 刷动态 " + vFd + "）";
            }, true);
        }

        private bool MomentsPhotoOn
        {
            get { InitMomentsCfg(); return cfgMomentsPhoto.Value; }
        }

        private string MomentsPath() { return Path.Combine(DataRoot, "moments.json"); }
        private string MePath() { return Path.Combine(DataRoot, "me.json"); }

        private readonly Dictionary<string, Texture2D> momentImgCache = new Dictionary<string, Texture2D>();

        private string MomentsImgDir
        {
            get
            {
                string d = Path.Combine(DataRoot, "moments_img");
                try { if (!Directory.Exists(d)) Directory.CreateDirectory(d); } catch { }
                return d;
            }
        }

        // ===== 角色自己"拍"一张 =====
        // 临时相机放到角色头部：一半是自拍（站前面回头看 ta），一半是第一人称（ta 看到的画面）
        private Transform FindCharacterVisual(AssetCharacter c)
        {
            try
            {
                Type vt = FindType("CharacterVisual");
                if (vt == null) return null;
                ulong g = CharGuidOf(c);
                if (g == 0UL) return null;
                UnityEngine.Object[] arr = Resources.FindObjectsOfTypeAll(vt);
                if (arr == null) return null;
                System.Reflection.PropertyInfo pg = vt.GetProperty("CharacterGUID");
                for (int i = 0; i < arr.Length; i++)
                {
                    UnityEngine.Component cv = arr[i] as UnityEngine.Component;
                    if (cv == null || !cv.gameObject.scene.IsValid()) continue;
                    if (pg == null) continue;
                    object v = null;
                    try { v = pg.GetValue(cv, null); } catch { }
                    if (v is ulong && (ulong)v == g) return cv.transform;
                }
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] find visual: " + e.Message); }
            Logger.LogInfo("[AICHAT] no CharacterVisual for " + NameOf(c));
            return null;
        }

        private bool CaptureCharacterShot(AssetCharacter c, string fileName, bool selfie)
        {
            Transform tf = FindCharacterVisual(c);
            if (tf == null) return false;

            // 角色身上挂了一堆渲染器（阴影、选中圈、身体…），取"最高的"那个才是身体
            Renderer[] rs = tf.GetComponentsInChildren<Renderer>();
            Renderer r = null;
            float bestH = 0f;
            if (rs != null)
            {
                for (int i = 0; i < rs.Length; i++)
                {
                    if (rs[i] == null || !rs[i].enabled) continue;
                    float h = rs[i].bounds.size.y;
                    if (h > bestH) { bestH = h; r = rs[i]; }
                }
            }
            if (r == null) return false;
            // 整体高度不到 0.8m，说明身体网格没加载出来（人不在场/被隐藏），别硬拍
            if (bestH < 0.8f)
            {
                Logger.LogInfo("[AICHAT] no body mesh for " + NameOf(c) + " (max h=" + bestH.ToString("F2") + ")");
                return false;
            }
            Bounds b = r.bounds;
            Logger.LogInfo("[AICHAT] shot debug " + NameOf(c) + " tf=" + tf.position.ToString("F2")
                + " bounds.c=" + b.center.ToString("F2") + " size=" + b.size.ToString("F2"));

            Vector3 fwd = tf.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 0.001f) fwd = Vector3.forward;
            fwd.Normalize();

            Vector3 head = b.center;
            head.y = b.max.y - b.size.y * 0.10f;

            GameObject go = null;
            RenderTexture rt = null;
            try
            {
                const int W = 512, H = 384;
                go = new GameObject("AIChatShotCam");
                Camera cam = go.AddComponent<Camera>();
                cam.enabled = false;
                cam.fieldOfView = 55f;
                cam.nearClipPlane = 0.06f;
                cam.farClipPlane = 300f;
                cam.clearFlags = CameraClearFlags.Skybox;
                Camera main = Camera.main;
                if (main != null) cam.cullingMask = main.cullingMask;

                if (selfie)
                {
                    // 自拍：手往前伸一点的距离（0.85m）、比眼高一点点、略俯，
                    // 再加一点随机偏移，免得每张构图一模一样像渲染图。
                    Vector3 side = Vector3.Cross(Vector3.up, fwd).normalized;
                    cam.transform.position = head + fwd * 0.85f + Vector3.up * 0.18f
                        + side * UnityEngine.Random.Range(-0.10f, 0.10f)
                        + Vector3.up * UnityEngine.Random.Range(-0.04f, 0.04f);
                    cam.transform.LookAt(head + Vector3.up * 0.02f);
                    cam.fieldOfView = 52f;
                }
                else
                {
                    // 第三人称随手拍：站到 ta 身后偏上一点，画面里既有 ta 的背影，
                    // 也有 ta 面前的东西。原来用第一人称，人一转身对着墙就只剩一块白墙，
                    // 跟文案完全对不上 —— 这是"照片和文案没关联"最直接的原因。
                    cam.transform.position = head - fwd * 1.35f + Vector3.up * 0.45f;
                    cam.transform.LookAt(head + fwd * 2.2f + Vector3.down * 0.15f);
                    cam.fieldOfView = 58f;
                }

                rt = RenderTexture.GetTemporary(W, H, 24);
                cam.targetTexture = rt;
                cam.Render();

                RenderTexture prev = RenderTexture.active;
                RenderTexture.active = rt;
                Texture2D tex = new Texture2D(W, H, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, W, H), 0, 0);
                tex.Apply();
                RenderTexture.active = prev;

                byte[] png = ImgEncodePng(tex);
                Destroy(tex);
                if (png == null || png.Length < 2048) return false;
                File.WriteAllBytes(Path.Combine(MomentsImgDir, fileName), png);
                Logger.LogInfo("[AICHAT] shot ok (" + (selfie ? "selfie" : "third") + "): " + fileName);
                return true;
            }
            catch (Exception e)
            {
                Logger.LogWarning("[AICHAT] shot: " + e.Message);
                return false;
            }
            finally
            {
                try
                {
                    if (go != null)
                    {
                        Camera cam2 = go.GetComponent<Camera>();
                        if (cam2 != null) cam2.targetTexture = null;
                        Destroy(go);
                    }
                }
                catch { }
                if (rt != null)
                {
                    try { rt.Release(); } catch { }
                    RenderTexture.ReleaseTemporary(rt);
                }
            }
        }

        // 直接用游戏自己渲染好的角色缩略图当配图（零成本、不调 AI）
        private bool CaptureCharacterThumb(AssetCharacter c, string fileName)
        {
            if (c == null) return false;
            try
            {
                Type t = c.GetType();
                System.Reflection.PropertyInfo pt = t.GetProperty("ThumbnailTexture");
                if (pt != null)
                {
                    Texture2D tex = pt.GetValue(c, null) as Texture2D;
                    if (tex != null)
                    {
                        byte[] png = ImgEncodePng(tex);
                        if (png != null && png.Length > 1024)
                        {
                            File.WriteAllBytes(Path.Combine(MomentsImgDir, fileName), png);
                            Logger.LogInfo("[AICHAT] moment img from texture: " + fileName);
                            return true;
                        }
                    }
                }
                // 退一步：游戏自己的缩略图文件直接拷过来
                System.Reflection.PropertyInfo pp = t.GetProperty("ThumbnailFilePath");
                if (pp != null)
                {
                    string src = pp.GetValue(c, null) as string;
                    if (!string.IsNullOrEmpty(src) && File.Exists(src))
                    {
                        File.Copy(src, Path.Combine(MomentsImgDir, fileName), true);
                        Logger.LogInfo("[AICHAT] moment img from file: " + src);
                        return true;
                    }
                }
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] thumb: " + e.Message); }
            return false;
        }

        private Texture2D MomentImage(string fn)
        {
            if (string.IsNullOrEmpty(fn)) return null;
            Texture2D t;
            if (momentImgCache.TryGetValue(fn, out t)) return t;
            t = null;
            try
            {
                string p = Path.Combine(MomentsImgDir, fn);
                if (File.Exists(p))
                {
                    byte[] b = File.ReadAllBytes(p);
                    Texture2D raw = new Texture2D(2, 2, TextureFormat.ARGB32, false);
                    if (ImgLoad(raw, b)) t = raw;
                    else Destroy(raw);
                }
            }
            catch { t = null; }
            momentImgCache[fn] = t;
            return t;
        }

        private bool HasMomentImage(Moment m)
        {
            if (m == null || string.IsNullOrEmpty(m.img)) return false;
            try { return File.Exists(Path.Combine(MomentsImgDir, m.img)); }
            catch { return false; }
        }

        private string meName = "";
        private string meBio = "";
        private string meBoundKey = "";       // 绑定的游戏内市民 FileKey（空 = 不绑定 / OC 独立身份）
        private string meBoundName = "";      // 绑定的游戏内市民名字（用于显示与跨存档兜底匹配）
        private string meBoundNick = "";      // 绑定市民的昵称：自动读捏人界面 NickName（无则留空，绝不自动填全名）
        private readonly Dictionary<string, string> meBoundBios = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // 绑定模式下按市民 FileKey 隔离各自的「我的人设」
        private bool meFollowSelected = false;// 绑定模式下：点击游戏底部哪个市民，自动切换为 ta 的视角
        private float meFollowNextAt = 0f;
        private bool meLoaded = false;
        private int momentSel = -1;
        private string momentInput = "";
        private bool commentBusy = false;
        private GUIStyle sComment;

        private bool HasBoundSelf
        {
            get
            {
                if (!meLoaded) LoadMe();
                return !string.IsNullOrEmpty(meBoundKey) || !string.IsNullOrEmpty(meBoundName);
            }
        }

        private AssetCharacter GetBoundSelfChar()
        {
            if (!HasBoundSelf) return null;
            try
            {
                for (int i = 0; i < members.Count; i++)
                {
                    AssetCharacter c = members[i];
                    if (c == null) continue;
                    if (!string.IsNullOrEmpty(meBoundKey) && string.Equals(FileKeyOf(c), meBoundKey, StringComparison.OrdinalIgnoreCase))
                        return c;
                }
                List<AssetCharacter> all = CharacterManager.Instance != null ? CharacterManager.Instance.Characters : null;
                if (all != null)
                {
                    for (int i = 0; i < all.Count; i++)
                    {
                        AssetCharacter c = all[i];
                        if (c == null) continue;
                        if (!string.IsNullOrEmpty(meBoundKey) && string.Equals(FileKeyOf(c), meBoundKey, StringComparison.OrdinalIgnoreCase))
                            return c;
                    }
                    if (!string.IsNullOrEmpty(meBoundName))
                    {
                        for (int i = 0; i < all.Count; i++)
                        {
                            AssetCharacter c = all[i];
                            if (c != null && string.Equals(NameOf(c), meBoundName, StringComparison.OrdinalIgnoreCase))
                                return c;
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        private bool IsBoundSelf(AssetCharacter c)
        {
            if (c == null || !HasBoundSelf) return false;
            if (!string.IsNullOrEmpty(meBoundKey) && string.Equals(FileKeyOf(c), meBoundKey, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(meBoundName) && string.Equals(NameOf(c), meBoundName, StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        private bool IsMeOrBoundName(string who)
        {
            if (string.IsNullOrEmpty(who)) return false;
            string w = who.Trim();
            if (string.Equals(w, MeName, StringComparison.OrdinalIgnoreCase)) return true;
            if (HasBoundSelf && !string.IsNullOrEmpty(meBoundName)
                && string.Equals(w, meBoundName.Trim(), StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        // 拼装「我」的身份与（若已绑定游戏内市民）实时状态，供私聊/群聊/朋友圈/附近统一调用
        private string BuildMeContextLine(AssetCharacter targetChar)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(MeName);
            if (!string.IsNullOrEmpty(MeBio)) sb.Append("（").Append(MeBio).Append("）");
            AssetCharacter selfC = GetBoundSelfChar();
            if (selfC != null)
            {
                List<string> live = new List<string>();
                try
                {
                    AssetCharacterData d = selfC.Data;
                    if (d != null)
                    {
                        live.Add(Mathf.RoundToInt(d.Age) + " 岁");
                        string emo = MainEmotionName(selfC);
                        if (emo.Length > 0) live.Add("情绪:" + emo);
                        string eff = EffectNames(d);
                        if (eff.Length > 0) live.Add("状态:" + eff);
                    }
                    string act = CurrentActivity(selfC);
                    if (act.Length > 0) live.Add("正在:" + act);
                }
                catch { }
                if (live.Count > 0)
                    sb.Append(" [游戏内本人实时状态: ").Append(string.Join("，", live.ToArray())).Append(']');
            }
            return sb.ToString();
        }

        // 读取游戏捏人界面（CAS）里为该市民设置的昵称；没设就返回空字符串，绝不用全名替代
        private static string CharCasNickOf(AssetCharacter c)
        {
            if (c == null) return "";
            try
            {
                AssetCharacterData d = c.Data;
                if (d != null && d.HasNickName && !string.IsNullOrEmpty(d.NickName))
                    return d.NickName.Trim();
            }
            catch { }
            return "";
        }

        private string MeName
        {
            get
            {
                if (!meLoaded) LoadMe();
                // 绑定市民时：优先返回捏人/自定义昵称 meBoundNick，未设则用绑定市民本名 meBoundName，
                // 绝不覆盖用户手写的原始 OC 昵称 meName（解绑立刻恢复原名！）
                if (HasBoundSelf)
                {
                    if (!string.IsNullOrEmpty(meBoundNick)) return meBoundNick.Trim();
                    if (!string.IsNullOrEmpty(meBoundName)) return meBoundName.Trim();
                }
                return string.IsNullOrEmpty(meName) ? "我" : meName.Trim();
            }
        }

        private string GetEditableMeBio()
        {
            if (!meLoaded) LoadMe();
            if (HasBoundSelf && !string.IsNullOrEmpty(meBoundKey))
            {
                string bv;
                return meBoundBios.TryGetValue(meBoundKey, out bv) ? (bv ?? "") : "";
            }
            return meBio ?? "";
        }

        private void SetEditableMeBio(string val)
        {
            if (!meLoaded) LoadMe();
            if (HasBoundSelf && !string.IsNullOrEmpty(meBoundKey))
                meBoundBios[meBoundKey] = val ?? "";
            else
                meBio = val ?? "";
        }

        private string MeBio
        {
            get
            {
                if (!meLoaded) LoadMe();
                if (HasBoundSelf && !string.IsNullOrEmpty(meBoundKey))
                {
                    string bv;
                    if (meBoundBios.TryGetValue(meBoundKey, out bv)) return (bv ?? "").Trim();
                    return "";
                }
                return meBio == null ? "" : meBio.Trim();
            }
        }

        private void LoadMe()
        {
            meLoaded = true;
            try
            {
                string p = MePath();
                if (!File.Exists(p)) return;
                JObject o = JObject.Parse(File.ReadAllText(p, Encoding.UTF8));
                meName = (o["name"] == null) ? "" : (string)o["name"];
                meBio = (o["bio"] == null) ? "" : (string)o["bio"];
                meBoundKey = (o["boundKey"] == null) ? "" : (string)o["boundKey"];
                meBoundName = (o["boundName"] == null) ? "" : (string)o["boundName"];
                meBoundNick = (o["boundNick"] == null) ? "" : (string)o["boundNick"];
                meFollowSelected = o["followSelected"] != null && (bool)o["followSelected"];
                meBoundBios.Clear();
                JObject bbo = o["boundBios"] as JObject;
                if (bbo != null)
                {
                    foreach (JProperty bp in bbo.Properties())
                        if (bp.Value != null) meBoundBios[bp.Name] = bp.Value.ToString();
                }
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] load me: " + e.Message); }
        }

        private void SaveMe()
        {
            try
            {
                JObject o = new JObject();
                o["name"] = (meName == null) ? "" : meName.Trim();
                o["bio"] = meBio == null ? "" : meBio;
                o["boundKey"] = meBoundKey == null ? "" : meBoundKey.Trim();
                o["boundName"] = meBoundName == null ? "" : meBoundName.Trim();
                o["boundNick"] = meBoundNick == null ? "" : meBoundNick.Trim();
                o["followSelected"] = meFollowSelected;
                JObject bbo = new JObject();
                foreach (KeyValuePair<string, string> kv in meBoundBios)
                    if (!string.IsNullOrEmpty(kv.Value)) bbo[kv.Key] = kv.Value;
                o["boundBios"] = bbo;
                File.WriteAllText(MePath(), o.ToString(), Encoding.UTF8);
                Logger.LogInfo("[AICHAT] me saved: " + MeName + " bound=" + meBoundName + " follow=" + meFollowSelected);
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] save me: " + e.Message); }
        }

        // 获取游戏底部栏当前选中的市民（如点击市民 A 则立刻返回市民 A）
        private AssetCharacter GetGameSelectedChar()
        {
            try
            {
                PlayerManager pm = PlayerManager.Instance;
                if (pm == null || pm.Players == null || pm.Players.Count == 0) return null;
                Player p0 = pm.Players[0];
                if (p0 == null || p0.SelectedCharactersGUID == null || p0.SelectedCharactersGUID.Count == 0) return null;
                ulong g = p0.SelectedCharactersGUID[0];
                if (g == 0UL || AssetManager.Instance == null) return null;
                return AssetManager.Instance.GetCharacter(g);
            }
            catch { return null; }
        }

        // 绑定市民切换或解绑时立刻刷新关系网、私聊/群聊缓存与朋友圈封面，确保各市民/未绑定 OC 视角彻底隔离
        private void OnBoundSelfChanged()
        {
            wxConv.Clear();
            wxConvNext = 0f;
            roomPrevCache.Clear();
            roomCharCache.Clear();
            roomSpeakerVisCache.Clear();
            momentsCoverTried = false;
            momentsCoverLoadedPath = "";
            memKeyLoaded = "";
            vecLastBlock = "";
            Refresh();
            nextRefresh = Time.unscaledTime + 5f;
            if (chatWith != null)
            {
                if (IsBoundSelf(chatWith))
                {
                    chatWith = null;
                    chat.Clear();
                    if (page == 2) page = 14;
                }
                else
                {
                    LoadChat(chatWith);
                }
            }
            if (page == 6)
            {
                GroupDef gd = GroupFind(roomId);
                if (gd == null || !GroupVisibleToCurrentSelf(gd))
                {
                    roomId = "";
                    page = 14;
                }
                else
                {
                    gcPick.Clear();
                    for (int gi = 0; gi < gd.members.Count; gi++)
                    {
                        AssetCharacter gc = RoomCharOf(gd.members[gi]);
                        if (gc != null && !IsBoundSelf(gc)) gcPick.Add(gc);
                    }
                }
            }
        }

        // 挂在 Update：开启「跟随当前选中市民」时，每 0.35 秒轻检一次，点击游戏里别的市民就无缝切换视角
        private void TickAutoFollowSelected()
        {
            if (!meLoaded) LoadMe();
            if (!meFollowSelected) return;
            float now = Time.realtimeSinceStartup;
            if (now < meFollowNextAt) return;
            meFollowNextAt = now + 0.35f;

            AssetCharacter sel = GetGameSelectedChar();
            if (sel == null) return;
            string sk = FileKeyOf(sel);
            string sn = NameOf(sel);
            if (string.IsNullOrEmpty(sk) || string.IsNullOrEmpty(sn)) return;
            if (string.Equals(sk, meBoundKey, StringComparison.OrdinalIgnoreCase)) return;

            meBoundKey = sk;
            meBoundName = sn;
            meBoundNick = CharCasNickOf(sel); // 有捏人昵称就显示，没有就留空，绝不自动填全名
            SaveMe();
            Refresh();
            OnBoundSelfChanged();
            // 若当前正打开着刚切换成自己的那个市民的私聊，自动退回微信列表避免「自己给自己发私聊」
            if (page == 2 && chatWith != null && IsBoundSelf(chatWith))
                page = 14;
            // 若当前在群聊（page == 6），自动更新群成员列表避免自己在 AI 发言池里
            if (page == 6)
            {
                GroupDef gd = GroupFind(roomId);
                if (gd != null)
                {
                    gcPick.Clear();
                    roomCharCache.Clear();
                    for (int gi = 0; gi < gd.members.Count; gi++)
                    {
                        AssetCharacter gc = RoomCharOf(gd.members[gi]);
                        if (gc != null && !IsBoundSelf(gc)) gcPick.Add(gc);
                    }
                }
            }
            Logger.LogInfo("[AICHAT] auto-follow switched bound citizen -> " + sn + (string.IsNullOrEmpty(meBoundNick) ? "" : (" (nick=" + meBoundNick + ")")));
        }

        private void OpenMoments()
        {
            page = 7;
            momentsErr = "";
            momentSel = -1;
            momentInput = "";
            if (!momentsLoaded) LoadMoments();
        }

        private void LoadMoments()
        {
            momentsLoaded = true;
            moments.Clear();
            momentsStamp = "";
            try
            {
                string p = MomentsPath();
                if (!File.Exists(p)) return;
                JObject o = JObject.Parse(File.ReadAllText(p, Encoding.UTF8));
                momentsStamp = (o["stamp"] == null) ? "" : (string)o["stamp"];
                JArray arr = (JArray)o["posts"];
                if (arr == null) return;
                for (int i = 0; i < arr.Count; i++)
                {
                    Moment m = new Moment();
                    m.author = (arr[i]["author"] == null) ? "" : (string)arr[i]["author"];
                    m.text = WxCleanEmoji((arr[i]["text"] == null) ? "" : (string)arr[i]["text"]);
                    m.likes = (arr[i]["likes"] == null) ? "" : (string)arr[i]["likes"];
                    m.img = (arr[i]["img"] == null) ? "" : (string)arr[i]["img"];
                    try { m.at = (arr[i]["at"] == null) ? 0L : (long)arr[i]["at"]; } catch { m.at = 0L; }
                    JArray cs = arr[i]["comments"] as JArray;
                    if (cs != null)
                    {
                        for (int k = 0; k < cs.Count; k++)
                        {
                            Comment cm = new Comment();
                            cm.who = (cs[k]["who"] == null) ? "" : (string)cs[k]["who"];
                            cm.to = (cs[k]["to"] == null) ? "" : (string)cs[k]["to"];
                            cm.text = WxCleanEmoji((cs[k]["text"] == null) ? "" : (string)cs[k]["text"]);
                            if (cm.text.Length > 0) m.comments.Add(cm);
                        }
                    }
                    if (m.text.Length > 0) moments.Add(m);
                }
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] load moments: " + e.Message); }
        }

        private void SaveMoments()
        {
            try
            {
                JObject o = new JObject();
                o["stamp"] = momentsStamp;
                JArray arr = new JArray();
                for (int i = 0; i < moments.Count; i++)
                {
                    JObject m = new JObject();
                    m["author"] = moments[i].author;
                    m["text"] = moments[i].text;
                    m["likes"] = moments[i].likes;
                    m["img"] = moments[i].img;
                    if (moments[i].at > 0) m["at"] = moments[i].at;
                    JArray cs = new JArray();
                    for (int k = 0; k < moments[i].comments.Count; k++)
                    {
                        JObject cm = new JObject();
                        cm["who"] = moments[i].comments[k].who;
                        cm["text"] = moments[i].comments[k].text;
                        if (!string.IsNullOrEmpty(moments[i].comments[k].to)) cm["to"] = moments[i].comments[k].to;
                        cs.Add(cm);
                    }
                    m["comments"] = cs;
                    arr.Add(m);
                }
                o["posts"] = arr;
                File.WriteAllText(MomentsPath(), o.ToString(), Encoding.UTF8);
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] save moments: " + e.Message); }
        }

        private void RefreshMoments()
        {
            // busy 卡住超过 150 秒基本可以断定协程异常退出了（异常会把 busy 留在 true），
            // 这时候再拦就永远刷不了新朋友圈，只能重进页面 —— 干脆自己放行。
            if (momentsBusy && Time.realtimeSinceStartup - momentsStartedAt > 150f) momentsBusy = false;
            if (momentsBusy || commentBusy)
            {
                Logger.LogInfo("[AICHAT] moments refresh blocked busy=" + momentsBusy
                    + " comment=" + commentBusy + " age=" + (Time.realtimeSinceStartup - momentsStartedAt).ToString("F0"));
                return;
            }
            momentsStartedAt = Time.realtimeSinceStartup;
            StartCoroutine(GenMomentsAfterMembers());
        }

        // 家里的人没读出来就先等等：刚进存档 / 切场景时 CharacterManager 可能是空的，
        // 直接把空名单发给模型，它只会回一句「请提供市民名单」。
        private IEnumerator GenMomentsAfterMembers()
        {
            momentsBusy = true;
            momentsErr = "";
            for (int i = 0; i < 8 && members.Count == 0; i++)
            {
                Refresh();
                if (members.Count > 0) break;
                yield return new WaitForSecondsRealtime(0.5f);
            }
            if (members.Count == 0)
            {
                momentsErr = "还没读到角色，等家里的人加载出来再刷新";
                momentsBusy = false;
                yield break;
            }
            yield return GenMoments();
        }

        private IEnumerator GenMoments()
        {
            InitMomentsCfg();
            StringBuilder sys = new StringBuilder();
            string customFeed = (cfgMoFeedPrompt != null && !string.IsNullOrEmpty(cfgMoFeedPrompt.Value))
                ? cfgMoFeedPrompt.Value.Trim() : DefaultMoFeedPrompt();
            sys.Append(customFeed).Append('\n');
            if (!MomentsPhotoOn)
                sys.Append("- 这一轮关闭了配图：所有 shot 都填 none，正文里也不要写「拍给你看」「看这张」这类跟照片有关的话\n");

            string recMem = RecentMemoryAll();
            List<string> moNames = new List<string>();
            for (int i = 0; i < members.Count && i < 10; i++)
                if (!IsBoundSelf(members[i]) && !IsCharDead(members[i])) moNames.Add(NameOf(members[i]));
            string[] moActive = moNames.ToArray();

            StringBuilder user = new StringBuilder();
            string wbMo0 = WbCollectBlock(recMem, "", 0, true, null, moActive);
            if (wbMo0.Length > 0) user.Append(wbMo0).Append('\n');

            user.Append("【用户身份（User）】").Append(BuildMeContextLine(null)).Append('\n');
            user.Append("【家里的市民（Char）】\n");
            for (int i = 0; i < members.Count && i < 10; i++)
            {
                if (IsBoundSelf(members[i]) || IsCharDead(members[i])) continue;
                user.Append(ShortCard(members[i]));
            }
            string wbMo1 = WbCollectBlock(recMem, "", 1, true, null, moActive);
            if (wbMo1.Length > 0) user.Append('\n').Append(wbMo1);
            user.Append(recMem);
            string wbMo4 = WbCollectBlock(recMem, "", 4, true, null, moActive);
            if (wbMo4.Length > 0) user.Append('\n').Append(wbMo4);
            user.Append("\n现在生成这一轮朋友圈（优先写各自对外展示的生活日常，不要全围绕私聊记忆展开）。");

            string res = null;
            string err = null;
            // 8000 只是上限：推理模型的 max_tokens 把「思考」也算进去，
            // 1600 / 4000 / 6000 在 deepseek-v4-pro 上都实测失败（空内容或被截断），
            // 所以同时把条数压到 3~4 条、评论 1~2 条，别让它写太长。
            yield return LlmAsk(sys.ToString(), user.ToString(), MoFeedMaxTok, 1.15f,
                delegate(string s) { res = s; },
                delegate(string e) { err = e; });

            momentsBusy = false;
            if (err != null) { momentsErr = err; yield break; }

            JArray arr = ExtractJsonArray(res);
            if (arr == null && res != null) arr = RepairJsonArray(res);   // 被截断了就试着补回一个收尾
            if (arr == null)
            {
                string head = (res == null) ? "(空)" : res.Substring(0, Mathf.Min(200, res.Length));
                string tail = (res == null || res.Length < 40) ? "" : res.Substring(res.Length - 120);
                Logger.LogWarning("[AICHAT] moments parse fail len=" + ((res == null) ? 0 : res.Length)
                    + " head=" + head.Replace("\n", " ") + " tail=" + tail.Replace("\n", " "));
                DiagErr("朋友圈", "JSON 解析失败 · 长度 " + ((res == null) ? 0 : res.Length));
                momentsErr = "返回格式没看懂，再点一次";
                yield break;
            }

            // 不再 moments.Clear()：以前每刷新一次就把上一轮全删了，朋友圈只剩这一屏。
            // 现在新的插到最前面，老的留着，最多存 80 条。
            List<Moment> fresh = new List<Moment>();
            long nowAt = DateTimeOffset.Now.ToUnixTimeSeconds();
            List<string> scenes = new List<string>();
            List<string> poses = new List<string>();
            for (int i = 0; i < arr.Count; i++)
            {
                Moment m = new Moment();
                m.author = (arr[i]["author"] == null) ? "" : (string)arr[i]["author"];
                m.text = (arr[i]["text"] == null) ? "" : (string)arr[i]["text"];
                string rawShot = (arr[i]["shot"] == null) ? "" : ((string)arr[i]["shot"]).Trim().ToLower();
                string rawScene = (arr[i]["scene"] == null) ? "" : ((string)arr[i]["scene"]).Trim().ToLower();
                string rawPose = (arr[i]["pose"] == null) ? "" : ((string)arr[i]["pose"]).Trim().ToLower();
                string sceneKey = StudioInferScene(rawScene, rawShot, m.text);
                string poseTag = StudioInferPose(rawPose, m.text);
                JArray likes = arr[i]["likes"] as JArray;
                if (likes != null)
                {
                    StringBuilder sb = new StringBuilder();
                    for (int k = 0; k < likes.Count; k++)
                    {
                        if (k > 0) sb.Append('、');
                        sb.Append((string)likes[k]);
                    }
                    m.likes = sb.ToString();
                }
                JArray cs = arr[i]["comments"] as JArray;
                if (cs != null)
                {
                    for (int k = 0; k < cs.Count; k++)
                    {
                        Comment cm = new Comment();
                        cm.who = (cs[k]["who"] == null) ? "" : ((string)cs[k]["who"]).Trim();
                        cm.text = (cs[k]["text"] == null) ? "" : ((string)cs[k]["text"]).Trim();
                        cm.to = (cs[k]["to"] == null) ? "" : ((string)cs[k]["to"]).Trim();
                        // 楼中楼兜底：若动态作者在别人评论后接话且模型漏填了 "to"，自动挂成「作者 回复 上一位评论者」
                        if (string.IsNullOrEmpty(cm.to) && m.comments.Count > 0
                            && NormName(cm.who) == NormName(m.author))
                        {
                            string prevWho = m.comments[m.comments.Count - 1].who;
                            if (!string.IsNullOrEmpty(prevWho) && NormName(prevWho) != NormName(cm.who))
                                cm.to = prevWho;
                        }
                        // 玩家的话只能由玩家自己说，模型擅自代写的一律丢掉（同时拦截绑定市民名）
                        if (cm.text.Length > 0 && !IsMeOrBoundName(cm.who)) m.comments.Add(cm);
                    }
                }
                if (!string.IsNullOrEmpty(m.text) && !IsMeOrBoundName(m.author))
                {
                    m.at = nowAt - fresh.Count;
                    fresh.Add(m);
                    scenes.Add(sceneKey);
                    poses.Add(poseTag);
                }
            }
            if (fresh.Count == 0) { momentsErr = "这一轮是空的，再点一次"; yield break; }

            // 配图数量兜底：模型偶尔不听话全给了图，这里压一半上限，免得每条都硬配图
            int maxImg = Mathf.Max(1, (fresh.Count + 1) / 2);
            int withImg = 0;
            string tsTag = DateTime.Now.ToString("MMddHHmmss");
            for (int i = 0; i < fresh.Count && MomentsPhotoOn; i++)
            {
                if (scenes[i] == "none") continue;
                if (withImg >= maxImg) continue;
                AssetCharacter mc = MemberByName(fresh[i].author);
                if (mc == null)
                {
                    Logger.LogInfo("[AICHAT] moment author not matched: [" + fresh[i].author + "]");
                    continue;
                }
                string fn = "p" + tsTag + "_" + i + "_" + FileKeyOf(mc) + ".png";
                Texture2D dummyPv;
                // 走 3D 虚拟片场 + 按朋友圈内容智能导演动作（未标点则走正脸防穿墙柔光实拍；不在场就留空纯文字）
                if (CaptureMomentStudioShot(mc, fn, scenes[i], poses[i], fresh[i].text, out dummyPv))
                {
                    if (dummyPv != null) { try { Destroy(dummyPv); } catch { } }
                    fresh[i].img = fn;
                    withImg++;
                }
            }
            moments.InsertRange(0, fresh);
            if (moments.Count > 80) moments.RemoveRange(80, moments.Count - 80);
            Logger.LogInfo("[AICHAT] moments: " + fresh.Count + " new, " + moments.Count + " total, image plan "
                + scenes.FindAll(x => x != "none").Count + ", captured " + withImg);

            momentsStamp = DateTime.Now.ToString("MM-dd HH:mm");
            momentsScroll = Vector2.zero;
            SaveMoments();
            Logger.LogInfo("[AICHAT] moments generated: " + moments.Count);
        }

        // 把每个成员最近记得的事拼进提示词：朋友圈才不会写成「今天心情不错」这种空话
        private string RecentMemoryAll()
        {
            if (members == null || members.Count == 0) return "";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < members.Count && i < 10; i++)
            {
                if (IsBoundSelf(members[i]) || IsCharDead(members[i])) continue;
                string k = MemScopeKeyOf(members[i]);
                if (k.Length == 0) continue;
                MemLoad(k, false);
                StringBuilder one = new StringBuilder();
                int n = 0;
                for (int e = memEpisodes.Count - 1; e >= 0 && n < 3; e--, n++)
                    if (!string.IsNullOrEmpty(memEpisodes[e].text))
                        one.Append("- ").Append(memEpisodes[e].text).Append('\n');
                for (int f = memFacts.Count - 1; f >= 0 && n < 5; f--, n++)
                    if (!string.IsNullOrEmpty(memFacts[f].text))
                        one.Append("- ").Append(memFacts[f].text).Append('\n');
                if (one.Length > 0)
                    sb.Append("\n· ").Append(NameOf(members[i])).Append("：\n").Append(one);
            }
            if (sb.Length == 0) return "";
            return "\n【各人最近记得的事（可当灵感，别照抄）】" + sb.ToString();
        }

        // 被 max_tokens 截断的 JSON：砍到最后一个完整的 }，补上 ]
        private JArray RepairJsonArray(string s)
        {
            try
            {
                s = s.Replace("```json", "").Replace("```", "");
                int a = s.IndexOf('[');
                int b = s.LastIndexOf('}');
                if (a < 0 || b <= a) return null;
                string body = s.Substring(a, b - a + 1) + "]";
                return JArray.Parse(body);
            }
            catch { return null; }
        }

        private JArray ExtractJsonArray(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            // 模型爱套 ```json 代码块，先把围栏去掉再找数组
            s = s.Replace("```json", "").Replace("```", "");
            int a = s.IndexOf('[');
            int b = s.LastIndexOf(']');
            if (a < 0 || b <= a) return null;
            try { return JArray.Parse(s.Substring(a, b - a + 1)); }
            catch (Exception e) { Logger.LogWarning("[AICHAT] moments json: " + e.Message); return null; }
        }

        // 我在某条动态下留言 → 市民回复我
        private bool IsMe(string who)
        {
            if (string.IsNullOrEmpty(who)) return false;
            return string.Compare(who.Trim(), MeName, true) == 0;
        }

        private void SendComment()
        {
            if (commentBusy || momentsBusy) return;
            if (momentSel < 0 || momentSel >= moments.Count) return;
            string text = (momentInput == null) ? "" : momentInput.Trim();
            if (text.Length == 0) return;

            Moment m = moments[momentSel];
            Comment mine = new Comment();
            mine.who = MeName;
            mine.text = text;
            mine.to = momentReplyTo == null ? "" : momentReplyTo;
            m.comments.Add(mine);

            momentInput = "";
            momentReplyTo = "";
            momentsErr = "";
            SaveMoments();
            commentBusy = true;
            StartCoroutine(GenCommentReplies(momentSel));
        }

        private IEnumerator GenCommentReplies(int idx)
        {
            if (idx < 0 || idx >= moments.Count) { commentBusy = false; yield break; }
            InitMomentsCfg();
            Moment m = moments[idx];

            StringBuilder sys = new StringBuilder();
            string customSys = (cfgMoCommentPrompt != null && !string.IsNullOrEmpty(cfgMoCommentPrompt.Value))
                ? cfgMoCommentPrompt.Value.Trim() : DefaultMoCommentPrompt();
            sys.Append(customSys).Append('\n');

            Comment lastCm = (m.comments.Count > 0) ? m.comments[m.comments.Count - 1] : null;
            string rto = (lastCm != null && !string.IsNullOrEmpty(lastCm.to)) ? lastCm.to : "";
            if (!string.IsNullOrEmpty(rto))
                sys.Append("用户「" + MeName + "」正在直接回复「" + rto + "」的评论，" + rto + " 必须优先回一句（其余人最多再补一句）。\n");
            else if (lastCm == null && IsMe(m.author))
                sys.Append("用户「" + MeName + "」刚发了这条新朋友圈，被提到的市民或熟人看到后过来留言。\n");

            StringBuilder user = new StringBuilder();
            user.Append("【动态作者】").Append(m.author);
            if (IsMe(m.author)) user.Append("（即用户本人）");
            user.Append('\n');
            user.Append("【动态正文】").Append(m.text).Append('\n');
            if (m.comments.Count > 0)
            {
                user.Append("【已有评论（按时间顺序）】\n");
                for (int i = 0; i < m.comments.Count; i++)
                {
                    Comment cc = m.comments[i];
                    string toPart = string.IsNullOrEmpty(cc.to) ? "" : (" 回复 " + cc.to);
                    user.Append(cc.who).Append(toPart).Append("：").Append(cc.text).Append('\n');
                }
            }
            user.Append("\n【用户身份】").Append(BuildMeContextLine(null)).Append('\n');
            if (lastCm != null && IsMe(lastCm.who))
            {
                string toPart = string.IsNullOrEmpty(lastCm.to) ? "" : ("（回复 " + lastCm.to + "）");
                user.Append("【用户最新留言】").Append(toPart).Append(lastCm.text).Append('\n');
            }
            else if (IsMe(m.author))
            {
                user.Append("【触发事件】用户刚发布了这条动态，请市民们针对正文与照片留言。\n");
            }

            List<string> cmNames = new List<string>();
            for (int i = 0; i < members.Count && i < 10; i++)
                if (!IsBoundSelf(members[i])) cmNames.Add(NameOf(members[i]));
            string[] cmActive = cmNames.ToArray();
            string cmScan = user.ToString();

            string wbCm0 = WbCollectBlock(cmScan, "", 0, true, null, cmActive);
            if (wbCm0.Length > 0) user.Insert(0, wbCm0 + "\n");

            user.Append("\n【可出场的市民（Char）】\n");
            for (int i = 0; i < members.Count && i < 10; i++)
            {
                if (IsBoundSelf(members[i])) continue;
                user.Append(ShortCard(members[i]));
            }
            string wbCm1 = WbCollectBlock(cmScan, "", 1, true, null, cmActive);
            if (wbCm1.Length > 0) user.Append('\n').Append(wbCm1);
            string wbCm4 = WbCollectBlock(cmScan, "", 4, true, null, cmActive);
            if (wbCm4.Length > 0) user.Append('\n').Append(wbCm4);
            user.Append("\n现在写市民的回应（回复主楼格式：名字：内容；楼中楼回复某人格式：名字 回复 对象：内容）。");

            // 动态带图就一起发过去：支持视觉的模型（Gemini / GPT-4o 等）能真看到照片
            List<LlmTurn> cturns = new List<LlmTurn>();
            LlmTurn c0 = new LlmTurn();
            c0.role = "user";
            c0.text = user.ToString();
            if (!string.IsNullOrEmpty(m.img))
            {
                string ip = Path.Combine(MomentsImgDir, m.img);
                if (File.Exists(ip)) c0.imagePath = ip;
            }
            cturns.Add(c0);

            string res = null;
            string err = null;
            yield return LlmCall(sys.ToString(), cturns, MoCommentMaxTok, 1.1f,
                delegate(string s2) { res = s2; },
                delegate(string e) { err = e; });

            commentBusy = false;
            if (err != null) { momentsErr = err; yield break; }

            bool userJustCommented = (lastCm != null && IsMe(lastCm.who));
            string[] raw = (res == null) ? new string[0] : res.Replace("\r", "").Split('\n');
            int added = 0;
            for (int i = 0; i < raw.Length; i++)
            {
                string line = raw[i].Trim();
                if (line.Length == 0) continue;
                int cut = line.IndexOf('：');
                if (cut < 0) cut = line.IndexOf(':');
                if (cut <= 0 || cut >= line.Length - 1) continue;
                Comment cm = new Comment();
                string head = line.Substring(0, cut).Trim().Trim('*', '[', ']', ' ');
                cm.text = line.Substring(cut + 1).Trim();
                // 解析「名字 回复 对象」楼中楼格式
                int rIdx = head.IndexOf("回复");
                if (rIdx > 0 && rIdx + 2 < head.Length)
                {
                    cm.who = head.Substring(0, rIdx).Trim().Trim('*', '[', ']', ' ');
                    cm.to = head.Substring(rIdx + 2).Trim().Trim('*', '[', ']', ' ', '：', ':');
                }
                else
                {
                    cm.who = head;
                }
                if (cm.who.Length == 0 || cm.text.Length == 0) continue;
                if (IsMeOrBoundName(cm.who)) continue;   // 不许模型冒充玩家回话（同时拦截绑定市民名）
                // 兜底：若玩家刚发了评论而模型没写「回复」，被玩家点名回复的那位（或首条回应）自动挂楼中楼回复玩家
                if (string.IsNullOrEmpty(cm.to) && userJustCommented)
                {
                    if (!string.IsNullOrEmpty(rto))
                    {
                        if (NormName(cm.who) == NormName(rto) || added == 0) cm.to = MeName;
                    }
                    else if (added == 0)
                    {
                        cm.to = MeName;
                    }
                }
                m.comments.Add(cm);
                added++;
            }
            if (added == 0) momentsErr = "他们没回话，再试一次";
            SaveMoments();
        }

        private GUIStyle CmStyle()
        {
            if (sComment == null)
            {
                sComment = MakeStyle(12, th.Body, FontStyle.Normal, TextClipping.Clip);
                sComment.wordWrap = true;
                sComment.richText = true;
            }
            sComment.normal.textColor = th.Body;
            return sComment;
        }

        private Texture2D tLineCache;
        private Texture2D LineTex()
        {
            if (tLineCache == null) tLineCache = RoundTex(4, 4, 0, new Color(0f, 0f, 0f, 0.10f));
            return tLineCache;
        }

        private string Hex(Color c)
        {
            return string.Format("<color=#{0:X2}{1:X2}{2:X2}>", (int)(c.r * 255f), (int)(c.g * 255f), (int)(c.b * 255f));
        }

        private AssetCharacter MemberByName(string n)
        {
            if (string.IsNullOrEmpty(n)) return null;
            string want = NormName(n);
            for (int i = 0; i < members.Count; i++)
                if (NameOf(members[i]) == n) return members[i];
            // 模型有时会把名字写成「陈 曦」或多加个空格，再来一轮归一化比较
            for (int i = 0; i < members.Count; i++)
                if (NormName(NameOf(members[i])) == want) return members[i];
            // 还有一种是自作主张加姓：名单里是「小满」，它写成「周小满」。
            // 用「包含」兜一层，取匹配到的最长那个名字，避免「小明」误配「王小明」这类歧义出错。
            AssetCharacter hit = null;
            int hitLen = 0;
            for (int i = 0; i < members.Count; i++)
            {
                string mn = NormName(NameOf(members[i]));
                if (mn.Length < 2) continue;
                if (want.Contains(mn) && mn.Length > hitLen) { hit = members[i]; hitLen = mn.Length; }
            }
            return hit;
        }

        private static string NormName(string n)
        {
            if (n == null) return "";
            StringBuilder b = new StringBuilder();
            for (int i = 0; i < n.Length; i++)
            {
                char c = n[i];
                if (c == ' ' || c == '\u3000' || c == '\t') continue;
                b.Append(char.ToLowerInvariant(c));
            }
            return b.ToString();
        }

        // 朋友圈：顶部一张沉浸式横幅，下面是留白分开的动态卡片
        private void DrawMoments(float top)
        {
            BuildChatStyles();
            BuildAppUi();
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;

            // ---------- 横幅 ----------
            float coverH = 112f;
            Rect cover = new Rect(px, top + 4f, pw, coverH);
            DrawMomentsCover(cover);

            // 三个圆按钮统一用深色半透毛玻璃圆底 + 极细高光环 + 严格居中纯白矢量图标（无论亮/暗封面都清晰高级）
            float icW = 30f, icGap = 8f, icSz = 14f;
            float icY = cover.y + 12f;
            float icRight = cover.x + cover.width - 12f;
            Color glassBg = new Color(0.06f, 0.07f, 0.10f, 0.44f);
            Color glassRim = new Color(1f, 1f, 1f, 0.24f);
            Color glassIc = new Color(1f, 1f, 1f, 0.96f);

            Rect back = new Rect(cover.x + 12f, icY, icW, icW);
            ApStrokeBox(back, icW * 0.5f, glassBg, glassRim);
            IcDraw(new Rect(back.x + (icW - icSz) * 0.5f - 0.5f, back.y + (icW - icSz) * 0.5f, icSz, icSz), "chevron-left", glassIc);
            if (GUI.Button(back, GUIContent.none, GUIStyle.none)) { page = 14; momentSel = -1; }

            Rect rb = new Rect(icRight - icW * 2f - icGap, icY, icW, icW);
            ApStrokeBox(rb, icW * 0.5f, glassBg, glassRim);
            IcDraw(new Rect(rb.x + (icW - icSz) * 0.5f, rb.y + (icW - icSz) * 0.5f, icSz, icSz), "refresh-cw",
                   momentsBusy ? new Color(1f, 1f, 1f, 0.45f) : glassIc);
            if (!momentsCoverSheet && !momentsBusy && GUI.Button(rb, GUIContent.none, GUIStyle.none))
                RefreshMoments();

            Rect camR = new Rect(icRight - icW, icY, icW, icW);
            ApStrokeBox(camR, icW * 0.5f, glassBg, glassRim);
            IcDraw(new Rect(camR.x + (icW - icSz) * 0.5f, camR.y + (icW - icSz) * 0.5f, icSz, icSz), "camera", glassIc);
            if (!momentsCoverSheet && GUI.Button(camR, GUIContent.none, GUIStyle.none))
            {
                momentSel = -1;
                moComposeText = "";
                moComposeImg = "";
                momentsErr = "";
                page = 23;
            }

            // 微信式「右下破框骑缝」：头像 52px 一半探出封面下缘 + 3px 页面底色厚环强隔开，
            // 名字右对齐紧贴头像左侧，同色系封面/头像也能一眼分清且立刻认出是自己的账号
            if (wxCoverName == null || wxCoverName.fontSize != 17 || wxCoverName.alignment != TextAnchor.MiddleRight)
            {
                wxCoverName = St(17, Color.white, TextAnchor.MiddleRight, false);
                wxCoverName.fontStyle = FontStyle.Bold;
            }
            float avS = 52f;
            Rect meAvR = ApSnapRect(new Rect(cover.x + cover.width - 14f - avS,
                                             cover.y + coverH - 34f, avS, avS));
            Rect nameR = new Rect(cover.x + 16f, cover.y + coverH - 32f,
                                  meAvR.x - cover.x - 28f, 26f);

            // 名字先画一层柔和暗底投影，浅色封面也清晰
            Color oldNameC = wxCoverName.normal.textColor;
            wxCoverName.normal.textColor = new Color(0f, 0f, 0f, 0.55f);
            GUI.Label(new Rect(nameR.x, nameR.y + 1f, nameR.width, nameR.height), MeName, wxCoverName);
            wxCoverName.normal.textColor = Color.white;
            GUI.Label(nameR, MeName, wxCoverName);
            wxCoverName.normal.textColor = oldNameC;

            // 外环按当前缩放取整物理像素（halo * sc 为精确整数），避免 1.2× 缩放半像素偏移；绑定市民后自动跟随头像
            float sCur = Mathf.Max(0.6f, sc);
            float halo = Mathf.Round(3f * sCur) / sCur;
            Rect haloR = new Rect(meAvR.x - halo, meAvR.y - halo, meAvR.width + halo * 2f, meAvR.height + halo * 2f);
            Texture2D haloT = ApRound(haloR.width, haloR.height, haloR.width * 0.5f);
            if (haloT != null)
            {
                Color oH = GUI.color;
                GUI.color = new Color(WxBg.r * oH.r, WxBg.g * oH.g, WxBg.b * oH.b, WxBg.a * oH.a);
                GUI.DrawTexture(haloR, haloT);
                GUI.color = oH;
            }
            DrawWxAvatar(meAvR, HasBoundSelf ? GetBoundSelfChar() : null, MeName);

            // 点封面空白处换封面；点头像或名字进「我的账号」，两者不重叠
            Rect meHit = new Rect(meAvR.x - 96f, meAvR.y - 4f, avS + 100f, avS + 8f);
            if (!momentsCoverSheet && GUI.Button(meHit, GUIContent.none, GUIStyle.none))
            {
                meLoaded = false; meFrom = 7; page = 8; momentsCoverSheet = false;
            }
            if (!momentsCoverSheet &&
                GUI.Button(new Rect(cover.x + 50f, cover.y + 8f, cover.width - 100f,
                                    coverH - 44f), GUIContent.none, GUIStyle.none))
                momentsCoverSheet = true;

            // ---------- section header ----------
            float ty = cover.y + coverH + 26f;
            GUI.Label(new Rect(px + 2f, ty, pw - 110f, 20f),
                      "动态  ·  " + moments.Count + " 条", St(12, WxLabel, TextAnchor.MiddleLeft, false));

            Rect phR = new Rect(px + pw - 84f, ty - 3f, 84f, 24f);
            Color dot = MomentsPhotoOn ? WxAcc : WxDim;
            if (uiSkin >= 1)
            {
                Color pillBg = MomentsPhotoOn
                    ? new Color(WxAcc.r, WxAcc.g, WxAcc.b, darkMode ? 0.18f : 0.11f)
                    : WxFloat;
                if (!MomentsPhotoOn) ApStrokeBox(phR, 12f, pillBg, WxLine);
                else ApFill(phR, 12f, pillBg);
            }
            ApFill(new Rect(phR.x + 10f, phR.y + 9.5f, 5f, 5f), 2.5f, dot);
            GUI.Label(new Rect(phR.x + 20f, phR.y, phR.width - 24f, 24f),
                      MomentsPhotoOn ? "配图 开" : "配图 关",
                      St(12, MomentsPhotoOn ? WxAcc : WxLabel, TextAnchor.MiddleLeft, false));
            if (!momentsCoverSheet && GUI.Button(phR, GUIContent.none, GUIStyle.none))
            {
                InitMomentsCfg();
                cfgMomentsPhoto.Value = !cfgMomentsPhoto.Value;
                Config.Save();
                momentsErr = "";
            }
            if (!string.IsNullOrEmpty(momentsErr))
                GUI.Label(new Rect(px + 2f, ty + 22f, pw, 16f), momentsErr, sNumLbl);

            // ---------- 动态卡片列表 ----------
            float y = ty + 30f;
            float reserve = (momentSel >= 0) ? 64f : 16f;
            float areaH = H - (y - PanelRect.y) - 26f - reserve;
            if (areaH < 90f) areaH = 90f;
            Rect view = new Rect(px, y, pw, areaH);

            float rowW = pw - 8f;
            List<int> visIdx = new List<int>();
            for (int i = 0; i < moments.Count; i++)
                if (MomentVisibleToCurrentSelf(moments[i])) visIdx.Add(i);

            float contentH = 6f;
            for (int vi = 0; vi < visIdx.Count; vi++)
                contentH += MomentHeight(moments[visIdx[vi]], rowW) + MP_CARD_GAP;
            if (contentH < areaH) contentH = areaH;

            Rect canvas = new Rect(0f, 0f, rowW, contentH);
            momentsScroll = DragScroll("moments", view, momentsScroll, contentH);
            momentsScroll = GUI.BeginScrollView(view, momentsScroll, canvas, false, false, GUIStyle.none, GUIStyle.none);
            float my = 6f;
            for (int vi = 0; vi < visIdx.Count; vi++)
            {
                int i = visIdx[vi];
                float h = MomentHeight(moments[i], rowW);
                Rect row = new Rect(4f, my, rowW, h);
                DrawMomentBody(row, moments[i], i == momentSel);
                my += h + MP_CARD_GAP;
            }
            GUI.EndScrollView();

            if (momentsCoverSheet) DrawCoverSheet(px, pw);

            // ---------- 评论输入条 ----------
            if (!momentsCoverSheet && momentSel >= 0 && momentSel < moments.Count)
            {
                float barH = 56f;
                float barY = view.y + view.height + 2f;
                Rect bar = new Rect(PanelRect.x, barY, PW, barH);
                ApFill(bar, 14f, WxFloat);
                ApFill(new Rect(bar.x, bar.y, bar.width, 0.6f), 0f, WxLine);

                float barPad = 12f;
                float btnW = 58f;
                float bx = PanelRect.x + 12f;
                float bw = PW - 24f - btnW - 8f;
                Rect field = new Rect(bx, barY + barPad, bw, 32f);
                ApField(field, 16f, GUI.GetNameOfFocusedControl() == "momin");
                GUI.SetNextControlName("momin");
                bool momEnter = Event.current.type == EventType.KeyDown
                    && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter)
                    && GUI.GetNameOfFocusedControl() == "momin";
                string cur = (momentInput == null) ? "" : momentInput;
                momentInput = GUI.TextField(new Rect(field.x + 14f, field.y + 5f, field.width - 28f, 22f),
                                            cur, 120, sInput);
                if (string.IsNullOrEmpty(momentInput))
                {
                    bool replying = !string.IsNullOrEmpty(momentReplyTo);
                    GUI.Label(new Rect(field.x + 14f, field.y, field.width - 46f, 32f),
                              replying ? ("回复 " + momentReplyTo) : "评论",
                              St(13, replying ? WxInk : WxDim, TextAnchor.MiddleLeft, false));
                    if (replying)
                    {
                        Rect clr = new Rect(field.x + field.width - 26f, field.y + 7f, 18f, 18f);
                        GUI.Label(clr, "×", St(14, WxSub, TextAnchor.MiddleCenter, false));
                        if (GUI.Button(clr, GUIContent.none, GUIStyle.none)) momentReplyTo = "";
                    }
                }

                bool can = !commentBusy && cur.Trim().Length > 0;
                Color acc = WxAcc;
                Rect sendR = new Rect(PanelRect.x + PW - 12f - btnW, barY + barPad, btnW, 32f);
                ApFill(sendR, 16f, can ? acc : new Color(acc.r, acc.g, acc.b, 0.30f));
                Color sendTxC = can ? WxOnAcc : new Color(WxOnAcc.r, WxOnAcc.g, WxOnAcc.b, 0.78f);
                GUI.Label(sendR, commentBusy ? "等…" : "发送",
                          St(14, sendTxC, TextAnchor.MiddleCenter, false));
                if (GUI.Button(sendR, GUIContent.none, GUIStyle.none)) SendComment();
                if (momEnter) { SendComment(); Event.current.Use(); }
            }
        }

        // 圆按钮底：和 WxBackBtn 用同一张 wxBackTex、同一个 WxFloat 色，
        // 这样横幅上的刷新/相机跟返回键是同一套规范，没有额外的白描边。
        private void ApRound(Rect r)
        {
            BuildWxSkin();
            Color old = GUI.color;
            GUI.color = WxFloat;
            GUI.DrawTexture(r, wxBackTex);
            GUI.color = old;
        }

        // ================= 朋友圈版式 =================
        // 方向：极致极简的现代社交 feed。卡片之间靠留白分开，不用横线；
        // 字阶只有 11 / 12 / 13 / 15 / 16 / 20 六档，强调色只给主操作。
        private const float MP_PAD = 14f;        // 卡片内边距
        private const float MP_AV = 42f;         // 头像
        private const float MP_GAP = 12f;        // 头像与正文间距
        private const float MP_CARD_GAP = 10f;   // 卡片之间
        private const float MP_IMG_MAXW = 240f;
        private const float MP_IMG_MAXH = 180f;
        private const float MP_RADIUS = 14f;

        private bool momentsDarkBuilt = false;
        private int momentsSkinBuilt = -1;

        private void MomentsStyles()
        {
            if (wxText != null && momentsDarkBuilt == darkMode && momentsSkinBuilt == uiSkin) return;
            momentsDarkBuilt = darkMode;
            momentsSkinBuilt = uiSkin;
            // 名字不再用链接蓝：深色底上那块暗蓝是整页最脏的颜色
            wxName = St(15, WxInk, TextAnchor.MiddleLeft, false);
            wxName.fontStyle = FontStyle.Bold;
            wxText = St(15, WxInk, TextAnchor.UpperLeft, true);
            wxText.clipping = TextClipping.Clip;
            wxTime = St(11, WxLabel, TextAnchor.MiddleLeft, false);
            wxLike = St(12, WxSub, TextAnchor.UpperLeft, true);
            wxLike.richText = true;
            wxCm = St(13, WxLabel, TextAnchor.UpperLeft, true);
            wxCm.richText = true;
        }

        private Color WxBlue
        {
            get { return darkMode ? C(0.490f, 0.565f, 0.663f) : C(0.341f, 0.420f, 0.584f); }
        }

        // 圆角配图：原图逐像素缩到一张带 alpha 圆角的贴图，按文件名缓存一次。
        // IMGUI 没有裁剪，只有这样配图才能和卡片一样有圆角。
        private readonly Dictionary<string, Texture2D> moRoundCache = new Dictionary<string, Texture2D>();
        // 圆角配图：按**实际显示尺寸的 2 倍**生成，再缩一半画出来。
        // 以前固定 160×160 再拉到 240×180（横向拉 1.5 倍），圆角的 alpha 边被一起拉宽，
        // 就是那条明显的「虚化边框」。
        private Texture2D MomentRoundImg(string key, Texture2D src, float w, float h)
        {
            if (src == null || src.width <= 0 || src.height <= 0) return null;
            int W = Mathf.Max(8, Mathf.RoundToInt(w * 2f));
            int H = Mathf.Max(8, Mathf.RoundToInt(h * 2f));
            string ck = key + "|" + W + "x" + H;
            Texture2D cached;
            if (moRoundCache.TryGetValue(ck, out cached) && cached != null) return cached;

            Texture2D t = new Texture2D(W, H, TextureFormat.RGBA32, false);
            try
            {
                float scale = W / Mathf.Max(1f, w);                       // 约 2
                float r = Mathf.Min(14f * scale, Mathf.Min(W, H) * 0.28f);
                float aa = Mathf.Max(1f, 1.1f * scale);                   // 抗锯齿宽度跟着分辨率走
                // 严格按原图比例居中裁切（Cover），彻底杜绝竖图/方图被硬拉变形
                float srcAr = (float)src.width / (float)src.height;
                float dstAr = (float)W / (float)H;
                float uScale = 1f, vScale = 1f, uOff = 0f, vOff = 0f;
                if (srcAr > dstAr)
                {
                    uScale = dstAr / srcAr;
                    uOff = (1f - uScale) * 0.5f;
                }
                else if (srcAr < dstAr)
                {
                    vScale = srcAr / dstAr;
                    vOff = (1f - vScale) * 0.5f;
                }
                for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    float dx = Mathf.Min(x, W - 1 - x), dy = Mathf.Min(y, H - 1 - y);
                    float a = 1f;
                    if (dx < r && dy < r)
                    {
                        float qx = r - dx, qy = r - dy;
                        float dist = Mathf.Sqrt(qx * qx + qy * qy);
                        a = Mathf.Clamp01((r - dist) / aa);
                    }
                    float u = uOff + ((x + 0.5f) / W) * uScale;
                    float v = vOff + ((y + 0.5f) / H) * vScale;
                    Color c = src.GetPixelBilinear(u, v);
                    c.a *= a;
                    t.SetPixel(x, y, c);
                }
                t.Apply();
                t.wrapMode = TextureWrapMode.Clamp;
                t.filterMode = FilterMode.Bilinear;
                moRoundCache[ck] = t;
                return t;
            }
            catch { try { Destroy(t); } catch { } return null; }
        }

        // 高度与实际绘制共用一套算式，避免两处漂移导致文字被截断
        private void MomentMetrics(Moment m, float w,
            out float textH, out float imgW, out float imgH,
            out float likeH, out float commentsH, out float total)
        {
            MomentsStyles();
            float cr = w - MP_PAD * 2f - MP_AV - MP_GAP;

            textH = 22f;
            try { textH = wxText.CalcHeight(new GUIContent(m.text == null ? "" : m.text), cr) + 2f; } catch { }

            imgW = 0f; imgH = 0f;
            if (MomentsPhotoOn && HasMomentImage(m))
            {
                Texture2D im = MomentImage(m.img);
                float ar = (im != null && im.height > 0) ? (float)im.width / im.height : 1.33f;
                float maxW = Mathf.Min(cr, MP_IMG_MAXW);
                float maxH = MP_IMG_MAXH;
                // 按原图长宽比自适应（横图按宽、方图/竖图按高收窄），永不压扁拉宽
                if (ar >= 1f)
                {
                    imgW = maxW;
                    imgH = imgW / ar;
                    if (imgH > maxH) { imgH = maxH; imgW = imgH * ar; }
                    if (imgH < 60f) imgH = 60f;
                }
                else
                {
                    imgH = Mathf.Min(maxH, maxW / Mathf.Max(0.45f, ar));
                    imgW = Mathf.Clamp(imgH * ar, 72f, maxW);
                }
            }

            bool hasLike = !string.IsNullOrEmpty(m.likes);
            likeH = 0f;
            if (hasLike)
            {
                try { likeH = wxLike.CalcHeight(new GUIContent(m.likes), cr - 22f) + 2f; }
                catch { likeH = 20f; }
            }
            commentsH = 0f;
            for (int i = 0; i < m.comments.Count; i++)
            {
                Comment cc = m.comments[i];
                string plain = string.IsNullOrEmpty(cc.to)
                    ? (cc.who + "：" + cc.text)
                    : (cc.who + " 回复 " + cc.to + "：" + cc.text);
                float ch = 20f;
                try { ch = wxCm.CalcHeight(new GUIContent(plain), cr - 8f) + 5f; }
                catch { }
                commentsH += ch;
            }

            total = MP_PAD + 20f + 4f + textH;
            if (imgH > 0f) total += 10f + imgH;
            total += 12f + 18f;                                   // meta 行
            if (hasLike || commentsH > 0f) total += 8f + 1f + 8f + likeH + commentsH;
            if (hasLike && commentsH > 0f) total += 6f;
            total += MP_PAD;
        }

        private float MomentHeight(Moment m, float w)
        {
            float a, b, c, d, e, h;
            MomentMetrics(m, w, out a, out b, out c, out d, out e, out h);
            return h;
        }

        private bool LikesHasMe(string likes)
        {
            if (string.IsNullOrEmpty(likes) || string.IsNullOrEmpty(MeName)) return false;
            string[] parts = likes.Split(new char[] { '、', ',', '，' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
                if (string.Compare(parts[i].Trim(), MeName, true) == 0) return true;
            return false;
        }

        private void ToggleLike(Moment m)
        {
            if (string.IsNullOrEmpty(MeName)) return;
            List<string> names = new List<string>();
            if (!string.IsNullOrEmpty(m.likes))
            {
                string[] parts = m.likes.Split(new char[] { '、', ',', '，' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < parts.Length; i++)
                {
                    string v = parts[i].Trim();
                    if (v.Length == 0 || string.Compare(v, MeName, true) == 0) continue;
                    names.Add(v);
                }
            }
            if (!LikesHasMe(m.likes)) names.Insert(0, MeName);
            m.likes = string.Join("、", names.ToArray());
        }

        // 绑定市民视角下，只展示「本人」及「当前绑定市民同家庭 + 真实关系网（members）」内市民的朋友圈动态；切回认识的人时原动态仍在
        private bool MomentVisibleToCurrentSelf(Moment m)
        {
            if (m == null) return false;
            if (!HasBoundSelf) return true;
            string au = (m.author ?? "").Trim();
            if (au.Length == 0) return true;
            if (string.Equals(au, meBoundName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(au, MeName, StringComparison.OrdinalIgnoreCase))
                return true;
            AssetCharacter selfC = GetBoundSelfChar();
            if (selfC != null && string.Equals(au, NameOf(selfC), StringComparison.OrdinalIgnoreCase))
                return true;
            if (members != null)
            {
                for (int i = 0; i < members.Count; i++)
                {
                    AssetCharacter c = members[i];
                    if (c == null) continue;
                    if (string.Equals(au, NameOf(c), StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }

        private int MomentIndexOf(Moment m)
        {
            for (int i = 0; i < moments.Count; i++) if (ReferenceEquals(moments[i], m)) return i;
            return -1;
        }

        private string MomTimeText(long at)
        {
            if (at <= 0) return string.IsNullOrEmpty(momentsStamp) ? "刚刚" : momentsStamp;
            long now = DateTimeOffset.Now.ToUnixTimeSeconds();
            long d = now - at;
            if (d < 60) return "刚刚";
            if (d < 3600) return (d / 60) + " 分钟前";
            if (d < 86400) return (d / 3600) + " 小时前";
            if (d < 172800) return "昨天";
            DateTime dt = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(at).ToLocalTime();
            return dt.ToString("MM-dd");
        }

        private void DrawMomentBody(Rect row, Moment m, bool sel)
        {
            MomentsStyles();
            float textH, imgW, imgH, likeH, commentsH, total;
            MomentMetrics(m, row.width, out textH, out imgW, out imgH,
                          out likeH, out commentsH, out total);

            // 卡片：统一单张 2× SDF 内描边，选中时描边换主题色，永不裁边
            Color cardEdge = sel ? new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.65f) : WxLine;
            ApStrokeBox(row, MP_RADIUS, WxFloat, cardEdge);

            float x = row.x + MP_PAD;
            float cx = x + MP_AV + MP_GAP;
            float cr = row.width - MP_PAD * 2f - MP_AV - MP_GAP;
            float y = row.y + MP_PAD;

            // 头像：42 圆角方块
            Rect av = new Rect(x, y, MP_AV, MP_AV);
            DrawWxAvatar(av, MemberByName(m.author), m.author);

            // 名字（正文色加粗）+ 正文
            GUI.Label(new Rect(cx, y, cr, 20f), m.author, wxName);
            y += 20f + 4f;
            GUI.Label(new Rect(cx, y, cr, textH), m.text == null ? "" : m.text, wxText);
            y += textH;

            // 配图：接近内容宽度，圆角，不再是 148px 的小方块
            if (imgH > 0f)
            {
                y += 10f;
                Texture2D round = MomentRoundImg(m.img, MomentImage(m.img), imgW, imgH);
                Rect ir = new Rect(cx, y, imgW, imgH);
                if (round != null)
                {
                    Color o = GUI.color; GUI.color = Color.white;
                    GUI.DrawTexture(ir, round, ScaleMode.StretchToFill);
                    GUI.color = o;
                }
                else
                {
                    GUI.color = Color.white;
                    GUI.DrawTexture(ir, MomentImage(m.img), ScaleMode.ScaleAndCrop);
                }
                y += imgH;
            }

            // meta 行：时间 / 赞 / 评论，全部 12–13 号，右对齐
            y += 12f;
            string t = MomTimeText(m.at);
            GUI.Label(new Rect(cx, y, cr - 112f, 18f), t, wxTime);

            bool liked = LikesHasMe(m.likes);
            Rect cb = new Rect(cx + cr - 48f, y - 2f, 48f, 22f);
            Rect lb = new Rect(cb.x - 58f, y - 2f, 52f, 22f);
            Color lc = liked ? WxBadgeC : WxLabel;
            if (uiSkin >= 1)
            {
                Color pillIdle = new Color(WxInk.r, WxInk.g, WxInk.b, darkMode ? 0.08f : 0.05f);
                Color pillLiked = new Color(WxBadgeC.r, WxBadgeC.g, WxBadgeC.b, darkMode ? 0.18f : 0.12f);
                ApFill(lb, 11f, liked ? pillLiked : pillIdle);
                ApFill(cb, 11f, pillIdle);
            }
            IcDraw(new Rect(lb.x + 8f, lb.y + 5f, 12f, 12f), "heart", lc);
            GUI.Label(new Rect(lb.x + 22f, lb.y, 28f, 22f), liked ? "已赞" : "赞",
                      St(11, lc, TextAnchor.MiddleLeft, false));
            if (!momentsCoverSheet && GUI.Button(lb, GUIContent.none, GUIStyle.none))
            {
                ToggleLike(m);
                SaveMoments();
            }
            GUI.Label(cb, "评论", St(11, WxLabel, TextAnchor.MiddleCenter, false));
            if (!momentsCoverSheet && GUI.Button(cb, GUIContent.none, GUIStyle.none))
            {
                int idx = MomentIndexOf(m);
                momentSel = (momentSel == idx) ? -1 : idx;
                momentReplyTo = "";
                momentInput = "";
            }
            y += 18f;

            // 互动：一条发丝线 + 点赞名单 + 评论，不再用灰底块
            if (!string.IsNullOrEmpty(m.likes) || m.comments.Count > 0)
            {
                y += 8f;
                Color sp = GUI.color; GUI.color = WxLine;
                GUI.DrawTexture(new Rect(cx, y, cr, 0.6f), Texture2D.whiteTexture);
                GUI.color = sp;
                y += 1f + 8f;

                if (!string.IsNullOrEmpty(m.likes))
                {
                    Color likeCol = (uiSkin >= 1) ? WxAcc : WxBlue;
                    IcDraw(new Rect(cx, y + 2f, 12f, 12f), "heart", (uiSkin >= 1) ? WxBadgeC : WxBlue);
                    GUI.Label(new Rect(cx + 20f, y, cr - 20f, likeH),
                              Hex(likeCol) + m.likes + "</color>", wxLike);
                    y += likeH;
                    if (m.comments.Count > 0) y += 6f;
                }

                for (int i = 0; i < m.comments.Count; i++)
                {
                    Comment cc = m.comments[i];
                    string plain = string.IsNullOrEmpty(cc.to)
                        ? (cc.who + "：" + cc.text)
                        : (cc.who + " 回复 " + cc.to + "：" + cc.text);
                    string rich = string.IsNullOrEmpty(cc.to)
                        ? ("<b>" + cc.who + "</b>：" + cc.text)
                        : ("<b>" + cc.who + "</b> 回复 <b>" + cc.to + "</b>：" + cc.text);
                    float ch = 20f;
                    try { ch = wxCm.CalcHeight(new GUIContent(plain), cr - 8f) + 5f; }
                    catch { }
                    Rect line = new Rect(cx, y, cr, ch);
                    GUI.Label(line, rich, wxCm);
                    if (!momentsCoverSheet && GUI.Button(line, GUIContent.none, GUIStyle.none))
                    {
                        momentSel = MomentIndexOf(m);
                        momentReplyTo = cc.who;
                        momentInput = "";
                    }
                    y += ch;
                }
            }
        }

        // 圆角方块头像：和微信一样的观感（自定义图没法裁圆角，就缩进 2px 叠上去）
        private void DrawWxAvatar(Rect r, AssetCharacter c, string nameIfNull)
        {
            Rect sr = ApSnapRect(r);
            // c 为 null 且代表当前玩家时，若已绑定市民则直接映射该市民，避免顶着未绑定时的默认头像
            AssetCharacter eff = c;
            if (eff == null && nameIfNull == MeName && HasBoundSelf)
                eff = GetBoundSelfChar();
            Texture2D custom = null;
            if (eff != null) custom = GetAvatarTexture(eff);
            else if (!string.IsNullOrEmpty(nameIfNull))
            {
                if (!meLoaded && string.IsNullOrEmpty(meName)) LoadMe();
                string wn = nameIfNull.Trim();
                if (wn == MeName) custom = GetMeAvatar();
                else if (string.Equals(wn, "我", StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrEmpty(meName) && string.Equals(wn, meName.Trim(), StringComparison.OrdinalIgnoreCase)))
                    custom = GetUnboundMeAvatar();
            }
            if (custom != null)
            {
                // 头像与空心细圆环绘制在完全同一个 Rect sr 上，任意缩放比例下圆心 100% 重合绝不偏歪！
                DrawAvatarTexFitted(sr, custom, eff, false, true);
                Color ringC = (uiSkin >= 1) ? WxLine : (darkMode ? WxLine : Color.white);
                ApStrokeBox(sr, sr.width * 0.5f, new Color(ringC.r, ringC.g, ringC.b, 0f), ringC);
                return;
            }
            Color tint = (eff != null) ? ColorFromName(eff)
                : Color.HSVToRGB(Mathf.Repeat(0.58f, 1f), darkMode ? 0.32f : 0.36f, darkMode ? 0.90f : 0.94f);
            ApFill(sr, sr.width * 0.5f, tint);
            string n = (eff != null) ? NameOf(eff) : nameIfNull;
            string ch = (!string.IsNullOrEmpty(n)) ? n.Substring(0, 1) : "?";
            GUI.Label(sr, ch, St(Mathf.RoundToInt(sr.height * 0.38f), Color.white, TextAnchor.MiddleCenter, false));
        }

        // 封面：一张 alpha 渐变贴图（白→透明）按主题色染色后拉伸铺满。
        // 一层层画色带怎么加细都会有接缝，看着像斑马线；贴图插值才是平滑的。
        private Texture2D momentsCoverTex;
        private string momentsCoverLoadedPath = "";

        private static string MomentsCoverSafeKey(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "default";
            char[] inv = Path.GetInvalidFileNameChars();
            StringBuilder sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char ch = raw[i];
                bool bad = false;
                for (int k = 0; k < inv.Length; k++) if (ch == inv[k]) { bad = true; break; }
                if (!bad && ch != '/' && ch != '\\' && ch != ':') sb.Append(ch);
                else sb.Append('_');
            }
            return sb.Length > 0 ? sb.ToString() : "default";
        }

        // 每位绑定市民各自独立的封面文件（moments_covers\<boundKey>.png），未绑定沿用全局 moments_cover.png
        private string MomentsCoverPath()
        {
            if (HasBoundSelf && !string.IsNullOrEmpty(meBoundKey))
            {
                string dir = Path.Combine(DataRoot, "moments_covers");
                try { if (!Directory.Exists(dir)) Directory.CreateDirectory(dir); } catch { }
                return Path.Combine(dir, MomentsCoverSafeKey(meBoundKey) + ".png");
            }
            return Path.Combine(DataRoot, "moments_cover.png");
        }

        // 封面图（玩家自己拍的/选的）。文件在 data 目录里，没图就退回渐变。
        private Texture2D momentsCoverImg;
        private bool momentsCoverSheet = false;
        // 「发一条」：自己写一条朋友圈（可选配一张最近的照片）
        private bool moCompose = false;
        private bool moFocus = false;
        private string moComposeText = "";
        private string moComposeImg = "";   // 已选配图文件名（moments_img 下），空=不配图
        private string momentReplyTo = "";  // 正在回复谁的评论（空 = 评论楼主）
        private Rect momentsCoverCard;
        private bool momentsCoverTried = false;
        private void MomentsCoverReload()
        {
            if (momentsCoverImg != null) { try { Destroy(momentsCoverImg); } catch { } }
            momentsCoverImg = null;
            momentsCoverTried = true;
            string p = MomentsCoverPath();
            momentsCoverLoadedPath = p;
            try
            {
                if (!File.Exists(p)) return;
                byte[] b = File.ReadAllBytes(p);
                Texture2D t = new Texture2D(2, 2, TextureFormat.RGB24, false);
                if (!ImgLoad(t, b)) { Destroy(t); return; }
                momentsCoverImg = t;
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] moments cover: " + e.Message); }
        }

        // 换封面：底部弹层，三个动作和头像那套一致
        // 把一张外部图片复制进 moments_img，返回文件名（发朋友圈的配图用）
        private void MomentsImgSet(string file)
        {
            try
            {
                string d = Path.Combine(DataRoot, "moments_img");
                if (!Directory.Exists(d)) Directory.CreateDirectory(d);
                string name = "mine_" + DateTime.Now.ToString("yyyyMMddHHmmss") + ".png";
                byte[] b = File.ReadAllBytes(file);
                Texture2D t = new Texture2D(2, 2, TextureFormat.RGB24, false);
                if (!ImgLoad(t, b)) { Destroy(t); momentsErr = "这张图读不出来"; return; }
                Destroy(t);
                File.WriteAllBytes(Path.Combine(d, name), b);
                moComposeImg = name;
                momentsErr = "";
            }
            catch (Exception e) { momentsErr = "配图失败：" + e.Message; }
        }

        // 截一张当前游戏画面当配图（和封面截图同一套做法，只是存到 moments_img）
        private IEnumerator MoShotCo()
        {
            suppressDraw = true;
            bool uiHidden = false;
            try { uiHidden = SetPlayerUI(false); } catch { }
            yield return null;
            yield return null;
            yield return new WaitForSeconds(0.25f);
            yield return new WaitForEndOfFrame();

            Texture2D shot = null;
            try { shot = CaptureScreenGdi(0); } catch (Exception e) { Logger.LogWarning("[AICHAT] mo shot: " + e.Message); }
            if (uiHidden) { try { SetPlayerUI(true); } catch { } }
            suppressDraw = false;

            if (shot == null) { momentsErr = "截屏失败"; yield break; }
            try
            {
                string d = Path.Combine(DataRoot, "moments_img");
                if (!Directory.Exists(d)) Directory.CreateDirectory(d);
                string name = "mine_" + DateTime.Now.ToString("yyyyMMddHHmmss") + ".png";
                byte[] png = ImgEncodePng(shot);
                if (png != null) File.WriteAllBytes(Path.Combine(d, name), png);
                Destroy(shot);
                moComposeImg = name;
                momentsErr = "";
            }
            catch (Exception e) { momentsErr = "配图保存失败：" + e.Message; }
        }

        // ================= 发一条朋友圈（整页，避免弹层抢不到点击） =================
        private void DrawMomentCompose(float top)
        {
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;

            // 返回：和所有子页一样的圆形返回钮（不再套玻璃底和白边）
            Rect back = new Rect(px, top + 2f, 30f, 30f);
            WxBackBtn(back);
            if (GUI.Button(new Rect(back.x - 7f, back.y - 7f, 44f, 44f), GUIContent.none, GUIStyle.none)) page = 7;
            GUI.Label(new Rect(back.x + 42f, top + 2f, pw - 42f, 32f), "发一条",
                      St(20, WxInk, TextAnchor.MiddleLeft, false));

            // 一张卡片装下输入、配图来源和预览，和 feed 卡片同一套圆角/表面
            float cardY = top + 48f;
            // 卡片按内容自适应：没有配图时不要留一大块空卡片
            bool hasImg = !string.IsNullOrEmpty(moComposeImg);
            float cardH = hasImg ? 238f : 166f;
            Rect card = new Rect(px, cardY, pw, cardH);
            ApFill(card, MP_RADIUS, WxFloat);

            float ix = card.x + MP_PAD;
            float iw = card.width - MP_PAD * 2f;
            float y = card.y + MP_PAD;

            Rect box = new Rect(ix, y, iw, 44f);
            ApField(box, 12f, false);
            GUI.SetNextControlName("mo_text");
            moComposeText = GUI.TextField(new Rect(box.x + 14f, box.y + 10f, box.width - 28f, 24f),
                                         moComposeText == null ? "" : moComposeText, 200, apInput);
            if (string.IsNullOrEmpty(moComposeText))
                GUI.Label(new Rect(box.x + 14f, box.y + 10f, box.width - 28f, 24f), "说点什么…",
                          St(14, WxGhost, TextAnchor.MiddleLeft, false));
            if (Event.current.type == EventType.MouseDown && box.Contains(Event.current.mousePosition))
                GUI.FocusControl("mo_text");
            y += 44f + 20f;

            GUI.Label(new Rect(ix, y, iw, 16f), "配 图", St(12, WxLabel, TextAnchor.MiddleLeft, false));
            y += 20f;

            float cw3 = (iw - 16f) / 3f;
            string[] chips = { "不配图", "从电脑选图", "拍照" };
            for (int i = 0; i < 3; i++)
            {
                Rect cr = new Rect(ix + i * (cw3 + 8f), y, cw3, 38f);
                bool on = (i == 0) ? string.IsNullOrEmpty(moComposeImg) : false;
                ApFill(cr, 10f, on ? new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.16f)
                                   : (darkMode ? C(0.235f, 0.251f, 0.290f) : C(0.925f, 0.929f, 0.937f)));
                GUI.Label(cr, chips[i], St(13, on ? WxAcc : WxLabel, TextAnchor.MiddleCenter, false));
                if (!GUI.Button(cr, GUIContent.none, GUIStyle.none)) continue;
                if (i == 0) moComposeImg = "";
                else if (i == 1) StartNativePickFor(5);
                else StartPhotoForMoments();
            }
            y += 38f + 16f;

            if (hasImg)
            {
                Texture2D pv = MomentRoundImg(moComposeImg, MomentImage(moComposeImg), 96f, 72f);
                if (pv == null) pv = MomentImage(moComposeImg);
                if (pv != null)
                {
                    Rect pr = new Rect(ix, y, 96f, 72f);
                    Color o = GUI.color; GUI.color = Color.white;
                    GUI.DrawTexture(pr, pv, ScaleMode.StretchToFill);
                    GUI.color = o;
                    GUI.Label(new Rect(pr.x + pr.width + 12f, pr.y + 20f, iw - pr.width - 12f, 32f),
                              "已选配图", St(13, WxInk, TextAnchor.MiddleLeft, false));
                }
            }
            else if (!string.IsNullOrEmpty(momentsErr))
            {
                GUI.Label(new Rect(ix, y, iw, 18f), momentsErr, St(12, WxLabel, TextAnchor.MiddleLeft, false));
            }

            // 发布：底部强调色胶囊，空文字时降透明度
            bool ready = !string.IsNullOrEmpty(moComposeText) && moComposeText.Trim().Length > 0;
            Color acc = WxAcc;
            Rect ok = new Rect(px, PanelRect.y + H - 76f, pw, 46f);
            ApFill(ok, 14f, ready ? acc : new Color(acc.r, acc.g, acc.b, 0.12f));
            GUI.Label(ok, "发布", St(15, ready ? Color.white : WxAcc,
                                    TextAnchor.MiddleCenter, false));
            if (GUI.Button(ok, GUIContent.none, GUIStyle.none))
            {
                if (PublishMoment()) page = 7;
            }
        }

        // 自己发一条：写到 moments 最前面，然后让市民来留言
        private bool PublishMoment()
        {
            string txt = (moComposeText == null) ? "" : moComposeText.Trim();
            if (txt.Length == 0) { momentsErr = "先写点什么"; return false; }
            if (momentsBusy) { momentsErr = "正在生成，等这次完"; return false; }

            Moment m = new Moment();
            m.author = MeName;
            m.text = txt;
            m.at = NowSec();
            if (!string.IsNullOrEmpty(moComposeImg)) m.img = moComposeImg;

            moments.Insert(0, m);
            SaveMoments();
            moComposeText = "";
            moComposeImg = "";
            momentsErr = "";
            Logger.LogInfo("[AICHAT] moment posted: " + txt);

            // 让在场的人接一句，别发出去了没人理
            StartCoroutine(GenCommentReplies(0));
            return true;
        }

        private void DrawCoverSheet(float px, float pw)
        {
            Color old = GUI.color;
            ApFill(PanelRect, RADIUS, new Color(0f, 0f, 0f, 0.45f));

            float ch = 272f;
            Rect card = new Rect(px + 6f, PanelRect.y + H - ch - 10f, pw - 12f, ch);
            momentsCoverCard = card;
            ApFill(card, 14f, WxCard);

            // 点卡片外面就关掉。用命中测试而不是盖一个全屏 Button ——
            // 全屏按钮会先抢走 hotControl，卡里的「取消 / 选项」就点不动了。
            if (Event.current.type == EventType.MouseDown && !card.Contains(Event.current.mousePosition))
            {
                momentsCoverSheet = false;
                Event.current.Use();
                return;
            }

            GUI.Label(new Rect(card.x + 16f, card.y + 14f, card.width - 32f, 20f),
                      "更换朋友圈封面", St(15, WxInk, TextAnchor.MiddleLeft, false));
            GUI.Label(new Rect(card.x + 16f, card.y + 34f, card.width - 32f, 16f),
                      "挑一张图，和头像一样：电脑里选，或者直接截游戏画面", St(11, WxSub, TextAnchor.MiddleLeft, false));

            float by = card.y + 56f;
            float bh = 42f;
            string[] names = { "从电脑里选图", "截一张游戏画面", "恢复默认（渐变）" };
            for (int i = 0; i < names.Length; i++)
            {
                Rect rr = new Rect(card.x + 8f, by + i * (bh + 8f), card.width - 16f, bh);
                bool hov = rr.Contains(Event.current.mousePosition);
                if (hov) ApFill(rr, 10f, darkMode ? C(0.180f, 0.196f, 0.231f) : C(0.949f, 0.953f, 0.961f));
                GUI.Label(new Rect(rr.x + 12f, rr.y, rr.width - 24f, rr.height), names[i], apBody);
                if (GUI.Button(rr, GUIContent.none, GUIStyle.none))
                {
                    if (i == 0) { StartNativePickFor(4); momentsCoverSheet = false; }
                    else if (i == 1) { StartCoroutine(CoverShotCo()); }
                    else
                    {
                        try { if (File.Exists(MomentsCoverPath())) File.Delete(MomentsCoverPath()); } catch { }
                        MomentsCoverReload();
                        momentsCoverSheet = false;
                    }
                }
            }

            ApFill(new Rect(card.x + 8f, card.y + ch - 56f, card.width - 16f, 0.6f), 0f, WxLine);
            Rect cancel = new Rect(card.x + 8f, card.y + ch - 50f, card.width - 16f, 42f);
            ApFill(cancel, 10f, darkMode ? C(0.180f, 0.196f, 0.231f) : C(0.949f, 0.953f, 0.961f));
            GUI.Label(cancel, "取消", St(14, WxInk, TextAnchor.MiddleCenter, false));
            if (GUI.Button(cancel, GUIContent.none, GUIStyle.none)) momentsCoverSheet = false;
        }

        // 截当前游戏画面当封面：先把手机面板藏两帧，抓屏后恢复
        private IEnumerator CoverShotCo()
        {
            momentsCoverSheet = false;
            suppressDraw = true;
            bool uiHidden = false;
            try { uiHidden = SetPlayerUI(false); } catch { }
            // 等久一点：只等两帧的话，抓到的还是上一次合成的画面，
            // 截图里会带着手机面板和游戏工具栏（"截游戏画面"截出一堆 UI 就是这个）。
            yield return null;
            yield return null;
            yield return new WaitForSeconds(0.25f);
            yield return new WaitForEndOfFrame();
            Logger.LogInfo("[AICHAT] cover shot: suppressDraw, uiHidden=" + uiHidden);

            Texture2D shot = null;
            try { shot = CaptureScreenGdi(0); } catch (Exception e) { Logger.LogWarning("[AICHAT] cover shot: " + e.Message); }
            if (uiHidden) { try { SetPlayerUI(true); } catch { } }
            suppressDraw = false;

            if (shot == null) { momentsErr = "截屏失败"; yield break; }
            try
            {
                byte[] png = ImgEncodePng(shot);
                if (png != null) File.WriteAllBytes(MomentsCoverPath(), png);
                Destroy(shot);
                MomentsCoverReload();
                momentsErr = "";
            }
            catch (Exception e) { momentsErr = "封面保存失败：" + e.Message; }
        }

        // 从文件夹来的图（BeginImport kind=4）
        private void CoverSetFile(string file)
        {
            try
            {
                byte[] b = File.ReadAllBytes(file);
                Texture2D t = new Texture2D(2, 2, TextureFormat.RGB24, false);
                if (!ImgLoad(t, b)) { Destroy(t); momentsErr = "这张图读不出来"; return; }
                Destroy(t);
                File.WriteAllBytes(MomentsCoverPath(), b);
                MomentsCoverReload();
                momentsErr = "";
                DiagOk("朋友圈", "封面已更换 · " + Path.GetFileName(file));
            }
            catch (Exception e) { momentsErr = "封面保存失败：" + e.Message; }
        }

        // 封面：一次合成出「带圆角 alpha + 上下渐变 + 底部压暗」的成品贴图。
        // 以前是先铺一层 WxBg 矩形再叠渐变，面板用了自定义背景图时，
        // 那层矩形就会露成一圈亮白边 —— 现在四角是真透明，直接透出面板。
        private Texture2D coverComposed;
        private string coverKey = "";

        private Texture2D CoverComposed(float w, float h)
        {
            int W = Mathf.RoundToInt(w), H = Mathf.RoundToInt(h);
            long imgId = (momentsCoverImg != null) ? momentsCoverImg.GetInstanceID() : 0;
            string key = W + "x" + H + "|" + (darkMode ? "d" : "l") + "|s" + uiSkin + "|" + imgId + "|" + Hex(WxAcc);
            if (coverComposed != null && coverKey == key) return coverComposed;
            if (coverComposed != null) { try { Destroy(coverComposed); } catch { } }

            coverComposed = new Texture2D(W, H, TextureFormat.RGBA32, false);
            Color accent = WxAcc;
            Color bg = WxBg;
            Color baseC = Color.Lerp(bg, accent, darkMode ? 0.30f : 0.42f);
            const float r = 14f;

            // cover 采样窗口：谁的比例更"长"，就在谁的方向上裁
            float cu0 = 0f, cv0 = 0f, cdu = 1f, cdv = 1f;
            if (momentsCoverImg != null)
            {
                float sw = Mathf.Max(1, momentsCoverImg.width);
                float sh = Mathf.Max(1, momentsCoverImg.height);
                float srcAspect = sw / sh;
                float dstAspect = W / (float)Mathf.Max(1, H);
                if (srcAspect > dstAspect)
                {
                    cdu = dstAspect / srcAspect;   // 原图更宽 → 横向裁
                    cu0 = (1f - cdu) * 0.5f;
                }
                else
                {
                    cdv = srcAspect / dstAspect;   // 原图更高 → 纵向裁
                    cv0 = (1f - cdv) * 0.5f;
                }
            }

            for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                float t = 1f - y / (float)Mathf.Max(1, H - 1);     // 0 = 顶部
                float grad = Mathf.Lerp(0.58f, 0.10f, t * t);
                float dark = Mathf.Lerp(0f, 0.46f, t * t * t);

                Color c;
                if (momentsCoverImg != null)
                {
                    // 按"铺满再裁掉多余"采样（等于 CSS 的 background-size: cover）。
                    // 以前是 (x/W, y/H) 直接把整张图拉成目标框 —— 原图比例一变就扁了。
                    try
                    {
                        float u = cu0 + (x + 0.5f) / W * cdu;
                        float v = cv0 + (y + 0.5f) / H * cdv;
                        c = momentsCoverImg.GetPixelBilinear(u, v);
                    }
                    catch { c = baseC; }
                }
                else c = Color.Lerp(baseC, accent, grad * 0.6f);

                c = new Color(c.r * (1f - dark), c.g * (1f - dark), c.b * (1f - dark), c.a);

                // 四角圆角：圆内不透明，圆外透明，1.6px 抗锯齿
                float cx = Mathf.Min(x, W - 1 - x), cy = Mathf.Min(y, H - 1 - y);
                float a = 1f;
                if (cx < r && cy < r)
                {
                    float dx = cx - r, dy = cy - r;
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);
                    a = 1f - Mathf.Clamp01((dist - (r - 1f)) / 1.6f);
                }
                c.a *= a;
                coverComposed.SetPixel(x, y, c);
            }
            coverComposed.Apply();
            coverComposed.wrapMode = TextureWrapMode.Clamp;
            coverComposed.filterMode = FilterMode.Bilinear;
            coverKey = key;
            return coverComposed;
        }

        private void DrawMomentsCover(Rect r)
        {
            string wantP = MomentsCoverPath();
            if (!momentsCoverTried || !string.Equals(momentsCoverLoadedPath, wantP, StringComparison.OrdinalIgnoreCase))
                MomentsCoverReload();
            Color old = GUI.color;
            GUI.color = Color.white;
            GUI.DrawTexture(r, CoverComposed(r.width, r.height), ScaleMode.StretchToFill);
            GUI.color = old;
        }


        // ================= 我的账号 =================
        private void OpenMePage()
        {
            meLoaded = false;
            meFrom = 7;          // 这个入口是朋友圈的「我的账号」
            page = 8;
            momentsErr = "";
        }

        private void DrawMePage(float top)
        {
            BuildChatStyles();
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;

            Rect back = new Rect(px - 6f, top - 6f, 100f, 30f);
            WxBackBtn(new Rect(back.x + 1f, back.y + 2f, 26f, 26f));
            if (GUI.Button(back, GUIContent.none, GUIStyle.none)) page = meFrom;   // 从哪进回哪去

            GUI.Label(new Rect(px, top + 20f, pw, 30f), "我的账号", sTitle);
            GUI.Label(new Rect(px, top + 48f, pw, 16f), "朋友圈里你用的名字和身份", sSub);

            float y = top + 74f;
            GUI.Label(new Rect(px, y + 4f, 34f, 20f), "昵称", sSub);
            Rect nameBox = new Rect(px + 36f, y, pw - 36f, 28f);
            GUI.DrawTexture(nameBox, tCard);
            meName = GUI.TextField(new Rect(nameBox.x + 10f, nameBox.y + 4f, nameBox.width - 20f, 20f),
                meName == null ? "" : meName, 20, sInput);
            y += 38f;

            GUI.Label(new Rect(px, y, pw, 16f), "人设（市民会照这个跟你说话）", sSub);
            y += 20f;

            float boxH = H - (y - PanelRect.y) - 76f;
            if (boxH < 90f) boxH = 90f;
            Rect box = new Rect(px, y, pw, boxH);
            GUI.DrawTexture(box, tCard);
            if (sArea == null) BuildDataStyles();
            sArea.normal.textColor = th.Text;
            string curBioLeg = GetEditableMeBio();
            string newBioLeg = GUI.TextArea(new Rect(box.x + 10f, box.y + 8f, box.width - 20f, box.height - 16f),
                curBioLeg, 600, sArea);
            if (newBioLeg != curBioLeg) SetEditableMeBio(newBioLeg);

            float by = PanelRect.y + H - 56f;
            GuiButton(new Rect(px, by, pw, 44f), "保存", true, delegate { SaveMe(); momentsErr = "已保存"; });
        }
    }
}
