// Paralives AI Chat —— 聊天页：角色卡 + 游戏上下文 + DeepSeek 对话
// 人设来自游戏真实数据（姓名/年龄/性格特质/当前状态/人际关系/正在做的事），
// 再从配置文件读一段手写的【人物设定】，一起拼成系统提示词。

using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using BepInEx.Configuration;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        private class ChatMsg
        {
            public bool mine;
            public string text = "";
        }

        // 只存内存，不写存档；重启游戏即清空
        private readonly List<ChatMsg> chat = new List<ChatMsg>();
        // 点气泡展开的行内操作条：-1 表示只展示最新 AI 回复下的常驻操作条
        private int msgMenu = -1;
        private string msgCopiedId = "";
        private float msgCopiedUntil = 0f;
        private const float INLINE_ACT_H = 26f;
        private BepInEx.Configuration.ConfigEntry<bool> autoReplyCfg;
        private BepInEx.Configuration.ConfigEntry<bool> gcStrictCfg;
        private BepInEx.Configuration.ConfigEntry<int> uiFontCfg;
        private BepInEx.Configuration.ConfigEntry<int> replyStyleCfg;
        private readonly Dictionary<string, Texture2D> bubbleCache = new Dictionary<string, Texture2D>();
        private readonly Dictionary<string, ConfigEntry<string>> personaMap = new Dictionary<string, ConfigEntry<string>>();

        private Vector2 chatScroll = new Vector2(0f, 20000f);
        private bool scrollBottom = false;
        private string input = "";
        private bool sending = false;
        private string chatErr = "";
        private AssetCharacter chatWith = null;
        private AssetCharacter pendingFor = null;   // 正在等回复的那个人
        // 仅内存记录每个联系人上次活跃时间（秒），用于生成自然模糊的时间间隔，不改动 ChatMsg 存档结构
        private readonly Dictionary<string, long> chatPrevMsgAt = new Dictionary<string, long>();
        // 对方正在睡觉时暂存待回复联系人（醒来后自动发送并回复）
        private readonly HashSet<string> sleepPendingKeys = new HashSet<string>();
        private float sleepNextCheckAt = 0f;
        // 仅内存保存每个联系人对应消息下标的思考过程（不改动 ChatMsg 存档结构）
        private readonly Dictionary<string, Dictionary<int, string>> chatThoughtsByKey = new Dictionary<string, Dictionary<int, string>>();
        private readonly HashSet<string> chatThoughtExpanded = new HashSet<string>();

        private string GetChatThought(string key, int msgIdx)
        {
            if (string.IsNullOrEmpty(key)) return null;
            Dictionary<int, string> map;
            if (!chatThoughtsByKey.TryGetValue(key, out map) || map == null) return null;
            string v;
            return map.TryGetValue(msgIdx, out v) ? v : null;
        }

        private void SetChatThought(string key, int msgIdx, string thought)
        {
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(thought)) return;
            Dictionary<int, string> map;
            if (!chatThoughtsByKey.TryGetValue(key, out map) || map == null)
            {
                map = new Dictionary<int, string>();
                chatThoughtsByKey[key] = map;
            }
            map[msgIdx] = thought;
        }

        private ConfigEntry<string> cfgKey, cfgUrl, cfgModel;

        private void InitChat()
        {
            cfgKey = Config.Bind("API", "ApiKey", "", "API Key，填这里才会真的联网（也可以在手机「设置 → AI 对话」里填）");
            cfgUrl = Config.Bind("API", "Endpoint", "", "接口地址");
            cfgModel = Config.Bind("API", "Model", "", "模型名");
            autoReplyCfg = Config.Bind("Chat", "AutoReplyOnSend", true,
                "发送消息后立刻让 ta 回复。关闭后可以连发几条，再点输入框右边的「回复」");
            uiFontCfg = Config.Bind("UI", "Font", 0,
                "界面字体：0 自动 / 1 鸿蒙 / 2 等线 / 3 雅黑。界面完全没字时换一个试试");
            gcStrictCfg = Config.Bind("Chat", "GroupStrictSpeakers", true,
                "抢话过滤：开着时，群里只接受成员名单内的发言，防止 AI 替你说一句");
            replyStyleCfg = Config.Bind("Chat", "ReplyStyle", 1,
                "回复风格：0 话多 / 1 正常 / 2 冷淡");
            InitLlm();   // Provider / MaxTokens / Temperature
            InitMemory();
        }

        // 手机面板现在是不是开着（热键开关的那个 open 字段）
        private bool PhoneOpenNow { get { return open; } }

        private void OpenChat(AssetCharacter c)
        {
            if (c == null) return;
            // 无条件重读：等她回话的期间如果切走过，那段回复是直接写进文件的，
            // 内存里没有。以前只在"换人"时 Load，回来就会看到一页空的。
            chatWith = c;
            WxUnreadClear(c);   // 打开聊天即视为已读，立即消除未读红点
            string ck0 = FileKeyOf(c);
            if (!string.IsNullOrEmpty(ck0) && !chatPrevMsgAt.ContainsKey(ck0))
            {
                try
                {
                    string cp = ChatPath(c);
                    if (System.IO.File.Exists(cp))
                    {
                        DateTime utc = System.IO.File.GetLastWriteTimeUtc(cp);
                        chatPrevMsgAt[ck0] = (long)(utc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                    }
                }
                catch { }
            }
            LoadChat(c);
            page = 2;
            input = "";
            chatErr = "";
            chatDrawer = 0;
            rpSheetOpen = false;
            scrollBottom = true;
        }

        // ================= 提示词 =================
        // topic 是这一轮玩家说的话，用来把「相关」的事实和事件捞到前面
        // 提示词分两层（跟 SillyTavern 的 prompt manager 一个思路）：
        //   ① 稳定层：身份 / 人设 / 回复方式 —— 每轮都一样，放最上面的 system
        //   ② 场景层：此刻在做什么 / 状态 / 关系 / 相关记忆 —— 每轮都变，
        //      贴着最新一条消息注入（深度 1），离生成越近越管用；
        //      全塞进 system 的话，聊上十几轮就被冲淡了。
        // 严格按酒馆（SillyTavern）分层顺序拼装 System Prompt：
        // ① 预设与回复规则 → ② 世界书(角色前 pos=0) → ③ User 身份 → ④ Char 角色设定 → ⑤ 世界书(角色后 pos=1)
        // ⑥ 聊天历史(turns) 与 ⑦ 深度注入(实时状态 + 记忆 + 世界书 pos=4) 在 PostChat 中紧贴最新消息前插入。
        private string BuildPersonaSystem(AssetCharacter c, string scanText = "")
        {
            StringBuilder sb = new StringBuilder();
            string name = NameOf(c);

            // ① 预设与核心规则
            sb.Append("你在扮演《Paralives》里的角色「").Append(name).Append("」。你就是 ta 本人，不是助手。\n\n");
            PersonaCard pcEx = UseHandwrittenPersona(c) ? PersonaLoad(c) : null;
            bool userHasExample = pcEx != null
                && (!string.IsNullOrEmpty(pcEx.example) || PcHasExBlocks(pcEx));
            sb.Append(ReplyRules(!userHasExample, c)).Append('\n');

            // ② 世界书 · 角色设定前 (pos = 0)
            string wbBefore = WbCollectBlock(scanText, name, 0, true, null);
            if (wbBefore.Length > 0) sb.Append(wbBefore).Append('\n');

            // ③ User 身份
            sb.Append("【正在跟你聊天的人（User）】\n").Append(BuildMeContextLine(c)).Append("\n\n");

            // ④ Char 角色设定（若关闭手写人设或开启 AU 模式，则跳过手写卡，交由世界书接管）
            sb.Append("【这个人是谁（Char）】\n");
            string aliases = GetCharAliases(c);
            if (!string.IsNullOrEmpty(aliases))
                sb.Append("大家平时对你的昵称/常见称呼：").Append(aliases).Append('\n');
            string persona = PersonaOf(c);
            if (persona.Length > 0)
                sb.Append(persona).Append('\n');
            else if (!UseHandwrittenPersona(c))
                sb.Append("（已关闭联系人手写人设：请完全以【世界书设定】中关于「").Append(name).Append("」的设定与世界观为准进行扮演。）\n");
            else
            {
                // 没写人设时，至少给个锚点，不然模型会演成一个没有年龄感的通用角色
                sb.Append("（还没有设定。就像一个人那样说话：有自己的年龄、脾气和说话习惯，不要像客服。）\n");
                try
                {
                    AssetCharacterData d0 = c.Data;
                    if (d0 != null) sb.Append("年龄：").Append(Mathf.RoundToInt(d0.Age)).Append(" 岁\n");
                }
                catch { }
            }

            // ⑤ 世界书 · 角色设定后 (pos = 1)
            string wbAfter = WbCollectBlock(scanText, name, 1, true, null);
            if (wbAfter.Length > 0) sb.Append('\n').Append(wbAfter);

            return sb.ToString();
        }

        // 回复规则：少而硬。规则一多，模型就开始顾此失彼。
        // 格式靠示例教比靠形容词管用 —— 这也是角色卡里 mes_example 最有效的原因。
        private string ReplyRules(bool withExample, AssetCharacter forChar = null)
        {
            int lo = 2, hi = 4;
            int style = (replyStyleCfg == null) ? 1 : Mathf.Clamp(replyStyleCfg.Value, 0, 2);
            if (style == 0) { lo = 5; hi = 9; }        // 话多
            else if (style == 2) { lo = 1; hi = 2; }   // 冷淡

            return
                "【怎么回消息】\n" +
                "你们在用手机聊天。只写 ta 要说的话，一行一条，每行就是一条独立的消息。\n" +
                "- 这一次写 " + lo + "~" + hi + " 条，每条一句话，口语\n" +
                "- **标点要像真人聊天**：问句带问号、感叹带叹号、句中停顿用逗号，但**句末不要加句号「。」**（除非在表达无语、冷场或强忍生气）；"
                + "不要写成不带标点的一长串（「就那样吧真没什么」这种读着像喘不上气）\n" +
                "- 各条长短要错落，别每条都差不多长；短的可以只有一个词\n" +
                "- 接着对方的话说，不要自己讲自己的；如果距离上次聊天隔了一阵子，优先顺着对方最新消息聊（开了新话题就直接接新话题，若在续旧话就自然接上，不要刻意提过了多久）\n" +
                "- **抓重点、懂口语玩梗与成年熟人松弛感**：对方的日常语气词/口癖（如「嗷」「嘛」「喵」等）只是背景点缀，**只关注主要对话内容即可**；对方发「[表情包]」只是随手表达情绪或附和，**严禁像看图说话一样点评画面、形容表情包里的动物/道具或复读图里的配字**（比如别说「这小猪挺眉清目秀」「还真上棍子敲啊」「这一声嗯拿捏了」），感受一下情绪直接顺着刚才聊的话题自然往下接就行；对「吃屎去吧」「滚蛋」「去死吧」「笑死」「你是我亲爹」这类中文常见互损、口嗨或网络梗，**绝不要按字面意思较真、犯恶心、过度解读或强行往自己职业/特长上硬扯**，像真人损友一样顺手怼回去、笑骂或一笔带过即可；熟人/闺蜜/损友之间聊尺度大的成年人话题（如感情八卦、亲密体验、身材偏好、XP、伴侣吐槽等）完全属于正常日常聊天，请按角色真实性格松弛接话（顺势吐槽、认真讨论、害羞嘴硬或反过来调侃都行），绝不要像卫道士一样大惊小怪、说教或动辄威胁拉黑\n" +
                "- 不写动作和旁白，不用括号标注情绪，不提自己是 AI\n" +
                "- 发微信红包要结合你们当前的关系亲密度、好感和你的性格：关系疏远或刚认识时不会随便给钱（除非还钱/AA）；关系好、好感高，或亲近的人撒娇哄你、想买奶茶零食、需要安慰/庆祝时，可以按性格自然请客或发合适金额的红包（嘴硬傲娇也可以口嫌体正直甩个小额红包），在末尾另起一行写 [红包:金额:留言]（如 [红包:30:拿去买奶茶]），不要无缘无故每轮都发\n" +
                StickerPromptRule(forChar) +
                MeetupPromptRule(forChar) +
                (withExample
                    ? ("\n示例（只示范节奏和长度，内容按当时的对话写）：\n" +
                       "哦\n" +
                       "那你过来呗\n" +
                       "我这儿走不开\n")
                    : "\n（语气照下方【示例对话】来：现在是打招呼、闲聊、激动还是低落，就按对应那组的节奏说）\n");
        }

        // 把两个时间戳的间隔转成真人模糊时间感（不给精确小时数，避免模型机械报时）
        private static string FuzzyTimeGapLabel(long prevSec, long curSec)
        {
            if (prevSec <= 0 || curSec <= prevSec) return "";
            long diff = curSec - prevSec;
            if (diff < 1800) return "";           // 30 分钟内视为连贯聊天
            if (diff < 10800) return "过了一会儿"; // 30 分钟 ~ 3 小时
            try
            {
                DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                DateTime prevDate = epoch.AddSeconds(prevSec).ToLocalTime().Date;
                DateTime curDate = epoch.AddSeconds(curSec).ToLocalTime().Date;
                int days = (int)(curDate - prevDate).TotalDays;
                if (days <= 0) return "隔了大半天";
                if (days == 1) return "隔了一天";
                if (days <= 6) return "隔了几天";
                if (days <= 29) return "隔了好一阵子";
                return "隔了挺久";
            }
            catch { return "隔了一阵子"; }
        }

        // 场景层：每轮变，注入到对话末尾附近
        private string BuildSceneContext(AssetCharacter c, string topic, string timeGap = "")
        {
            StringBuilder sb = new StringBuilder();
            AssetCharacterData d = null;
            try { d = c.Data; } catch { }

            sb.Append("（以下是 ta 此刻的情况，当作说话时的背景，不要复述）\n");
            try
            {
                float modMin = ParaTime.MinutesOfDay;
                if (modMin >= 0f && modMin < 1440f)
                {
                    int hh = ((int)(modMin / 60f)) % 24;
                    int mm = ((int)modMin) % 60;
                    string period = (hh < 5) ? "凌晨" : (hh < 8) ? "清晨" : (hh < 12) ? "上午" : (hh < 14) ? "中午" : (hh < 18) ? "下午" : (hh < 22) ? "晚上" : "深夜";
                    sb.Append("当前游戏时间：").Append(period).Append(' ').Append(hh.ToString("00")).Append(':').Append(mm.ToString("00")).Append('\n');
                }
            }
            catch { }
            if (!string.IsNullOrEmpty(timeGap))
                sb.Append("距上次聊天：").Append(timeGap).Append("（对方刚重新开口，顺着最新消息自然聊即可，不要刻意提过了多久）\n");
            if (d != null)
            {
                sb.Append("年龄：").Append(Mathf.RoundToInt(d.Age)).Append(" 岁\n");
                if (UseOfficialTraits(c))
                {
                    string traits = TraitNamesWithDesc(d);
                    if (traits.Length > 0) sb.Append("官方性格特质：").Append(traits).Append('\n');
                }
                string mainEmo = MainEmotionName(c);
                if (mainEmo.Length > 0) sb.Append("当前情绪：").Append(mainEmo).Append('\n');
                string emo = EffectNames(d);
                if (emo.Length > 0) sb.Append("状态：").Append(emo).Append('\n');
                // 只注入真正在物理近距离（<= 6m）或同一面对面交谈群里的市民，绝不把全镇认识的人当成「身边的人」
                string nearNow = NearbyPeopleRightNow(c);
                if (nearNow.Length > 0) sb.Append("此刻在身边的人：").Append(nearNow).Append('\n');
            }
            string act = CurrentActivity(c);
            if (act.Length > 0) sb.Append("此刻：").Append(act).Append('\n');
            string locFact = BuildLocationFactLine(c, act);
            if (locFact.Length > 0) sb.Append(locFact).Append('\n');
            string meetupFact = MeetupBuildFactLine(c);
            if (meetupFact.Length > 0) sb.Append(meetupFact).Append('\n');

            // 统一关系层：无论是否有记忆条目都稳定注入，且绑定市民时以游戏真实关系为主避免与初始好感打架
            string relLine = BuildRelationPromptLine(c);
            if (relLine.Length > 0) sb.Append("\n【你和对方当前的关系】\n").Append(relLine).Append('\n');

            string mem = MemPromptBlock(MemScopeKeyOf(c), topic, false);
            if (mem.Length > 0) sb.Append(mem);
            // 向量召回的结果：这轮发消息前算好的，没算出来就是空串
            if (vecLastBlock.Length > 0) sb.Append(vecLastBlock);

            // ⑦ 世界书 · 深度注入 (pos = 4，紧贴最新一条消息前)
            string wbDepth = WbCollectBlock(topic, NameOf(c), 4, true, null);
            if (wbDepth.Length > 0) sb.Append(wbDepth);
            return sb.ToString();
        }

        // 读取市民此刻所处的真实地块名与类型（先翻译 DisplayName 键，再查 AssetLot.Data.LotTypeGUID -> Setting.LotTypes.TranslationKey，绝不吐英文键或空串！）
        private void DescribeCharLot(AssetCharacter c, out ulong lotGuid, out bool atOwnHome, out string placeLabel)
        {
            lotGuid = 0UL;
            atOwnHome = false;
            placeLabel = "";
            if (c == null) return;
            try
            {
                AssetCharacterData d = c.Data;
                LotPerimeterZoneObject z = (d != null) ? d.OnLotPerimeterZone : null;
                if (z == null) return;
                lotGuid = (z.RealLotGUID != 0UL) ? z.RealLotGUID : z.LotGUID;
                ulong myHh = (c.Household != null) ? c.Household.GUID : 0UL;

                // 1) 地块显示名（若是翻译键则走 TranslationManager.Get 本地化）
                string dn = (z.DisplayName ?? "").Trim();
                if (!string.IsNullOrEmpty(dn))
                {
                    try { if (TranslationManager.Has(dn)) dn = (TranslationManager.Get(dn) ?? dn).Trim(); } catch { }
                }

                // 2) 地块官方类型（咖啡馆 / 公园 / 健身房 / 图书馆 / 住宅等，走 AssetLot.Data.LotTypeGUID -> Setting.LotTypes）
                string typeName = "";
                try
                {
                    if (lotGuid != 0UL && AssetManager.Instance != null)
                    {
                        AssetLot lot = AssetManager.Instance.GetAsset(lotGuid) as AssetLot;
                        if (lot != null)
                        {
                            if (string.IsNullOrEmpty(dn) && !string.IsNullOrEmpty(lot.PremadeLotName))
                            {
                                string pn = lot.PremadeLotName.Trim();
                                try { if (TranslationManager.Has(pn)) pn = (TranslationManager.Get(pn) ?? pn).Trim(); } catch { }
                                dn = pn;
                            }
                            if (lot.Data != null && lot.Data.LotTypeGUID != 0UL)
                            {
                                Setting.LotTypes lts = Settings.Get<Setting.LotTypes>();
                                if (lts != null && lts.AllLotTypes != null)
                                {
                                    for (int i = 0; i < lts.AllLotTypes.Length; i++)
                                    {
                                        Setting.LotType lt = lts.AllLotTypes[i];
                                        if (lt == null || lt.GUID != lot.Data.LotTypeGUID) continue;
                                        if (!string.IsNullOrEmpty(lt.TranslationKey) && TranslationManager.Has(lt.TranslationKey))
                                            typeName = (TranslationManager.Get(lt.TranslationKey) ?? "").Trim();
                                        if (string.IsNullOrEmpty(typeName) && !string.IsNullOrEmpty(lt.DisplayName))
                                            typeName = lt.DisplayName.Trim();
                                        break;
                                    }
                                }
                            }
                        }
                    }
                }
                catch { }

                if (myHh != 0UL && z.HouseholdOwnerGUID == myHh)
                {
                    atOwnHome = true;
                    placeLabel = "家里";
                }
                else if (z.HouseholdOwnerGUID != 0UL)
                {
                    placeLabel = string.IsNullOrEmpty(dn) ? "别人家做客" : ("「" + dn + "」做客");
                }
                else
                {
                    if (!string.IsNullOrEmpty(dn) && !string.IsNullOrEmpty(typeName) && dn != typeName)
                        placeLabel = "「" + dn + "」（" + typeName + "）";
                    else if (!string.IsNullOrEmpty(typeName))
                        placeLabel = "「" + typeName + "」";
                    else if (!string.IsNullOrEmpty(dn))
                        placeLabel = "「" + dn + "」";
                    else
                        placeLabel = "外面的公共场所";
                }
            }
            catch { }
        }

        // 结合游戏实时时间 + 双方真实地块（自家 / 咖啡馆等公共场所 / 别人家 / 街头）与物理距离，彻底杜绝「同处一地还说我下班去接你」的出戏幻觉
        private string BuildLocationFactLine(AssetCharacter c, string act)
        {
            if (c == null) return "";
            StringBuilder lb = new StringBuilder();
            try
            {
                float mins = ParaTime.MinutesOfDay;
                int hh = Mathf.Clamp((int)(mins / 60f) % 24, 0, 23);
                int mm = Mathf.Clamp((int)(mins % 60f), 0, 59);
                string period = (hh < 6) ? "凌晨" : (hh < 11) ? "上午" : (hh < 14) ? "中午" : (hh < 18) ? "下午" : (hh < 22) ? "晚上" : "深夜";
                lb.Append("当前游戏时间：").Append(period).Append(' ').Append(hh.ToString("00")).Append(':').Append(mm.ToString("00")).Append('\n');
            }
            catch { }

            bool cOut = !string.IsNullOrEmpty(act) && (act.Contains("上班") || act.Contains("上学") || act.Contains("外出"));
            Transform cTf = FindCharacterVisual(c);
            bool cHere = !cOut && cTf != null;
            ulong cLot; bool cAtHome; string cPlace;
            DescribeCharLot(c, out cLot, out cAtHome, out cPlace);
            if (string.IsNullOrEmpty(cPlace) && cHere) cPlace = "外面的街上";

            if (HasBoundSelf)
            {
                AssetCharacter selfC = GetBoundSelfChar();
                if (selfC != null && selfC != c)
                {
                    string selfAct = CurrentActivity(selfC);
                    bool selfOut = !string.IsNullOrEmpty(selfAct) && (selfAct.Contains("上班") || selfAct.Contains("上学") || selfAct.Contains("外出"));
                    Transform selfTf = FindCharacterVisual(selfC);
                    bool selfHere = !selfOut && selfTf != null;
                    ulong selfLot; bool selfAtHome; string selfPlace;
                    DescribeCharLot(selfC, out selfLot, out selfAtHome, out selfPlace);
                    if (string.IsNullOrEmpty(selfPlace) && selfHere) selfPlace = "外面的街上";

                    if (cHere && selfHere)
                    {
                        float dist = Vector3.Distance(cTf.position, selfTf.position);
                        bool sameLot = (cLot != 0UL && cLot == selfLot) || dist <= 18f;
                        if (sameLot)
                        {
                            string where;
                            if (cAtHome && selfAtHome) where = "家里";
                            else if (selfAtHome) where = "对方家里（你正在对方家里做客）";
                            else if (cAtHome) where = "你家里（对方正在你家里做客）";
                            else where = cPlace;

                            if (dist <= 5.5f)
                                lb.Append("【此刻位置事实】你和对方此刻就在一起，同在").Append(where)
                                  .Append("（相距仅约 ").Append(Mathf.Max(1, Mathf.RoundToInt(dist)))
                                  .Append(" 米，两人没在上班也不是异地）！严禁说出「我下班去接你」「等我回家」「一会儿过去找你」这类把双方当成异地的出戏话。");
                            else
                                lb.Append("【此刻位置事实】你和对方此刻同在").Append(where)
                                  .Append("（同一个场地的不同角落，两人没在上班也不是异地）！严禁说出「我下班去接你」「等我回家」「一会儿过去找你」这类把双方当成异地的出戏话。");
                            return lb.ToString();
                        }
                        lb.Append("【此刻位置事实】你此刻在").Append(cPlace).Append("（没在上班），对方在").Append(selfPlace).Append("。");
                        return lb.ToString();
                    }
                    if (cHere && selfOut)
                    {
                        lb.Append("【此刻位置事实】你此刻在").Append(cPlace).Append("（没有在上班），对方正在外面（").Append(selfAct).Append("）。");
                        return lb.ToString();
                    }
                    if (cOut && selfHere)
                    {
                        lb.Append("【此刻位置事实】你此刻正在外面（").Append(act).Append("），对方此刻在").Append(selfPlace).Append("。");
                        return lb.ToString();
                    }
                }
            }

            if (cHere)
                lb.Append("【此刻位置事实】你此刻就在").Append(cPlace).Append("（没有在上班），不要编造「我还在公司」「我下班去接你」之类与现状矛盾的话。");
            else if (cOut)
                lb.Append("【此刻位置事实】你此刻不在家，正在外面（").Append(act).Append("）。");
            return lb.ToString();
        }

        // 读取绑定市民与对方在游戏本体中的真实关系标签与等级（未绑定时返回空串）
        private string GameRelationSummary(AssetCharacter target)
        {
            if (target == null || !HasBoundSelf) return "";
            try
            {
                AssetCharacter selfC = GetBoundSelfChar();
                if (selfC == null || selfC == target) return "";
                RelationshipManager rm = RelationshipManager.Instance;
                if (rm == null) return "";

                List<AssetCharacterRelationshipLabelData> lbls = rm.GetLabelsBetweenCharacters(selfC.GUID, target.GUID);
                if (lbls != null && lbls.Count > 0)
                {
                    List<string> parts = new List<string>();
                    for (int i = 0; i < lbls.Count; i++)
                    {
                        string nm = ResolveGameName(lbls[i].LabelGUID);
                        if (string.IsNullOrEmpty(nm)) continue;
                        if (lbls[i].Level > 0) parts.Add(nm + " Lv." + lbls[i].Level);
                        else parts.Add(nm);
                    }
                    if (parts.Count > 0) return string.Join("、", parts.ToArray());
                }

                if (rm.GetRelationshipBetweenCharacters(selfC.GUID, target.GUID) != null)
                    return "游戏内已相识";
            }
            catch { }
            return "";
        }

        // 单一主口径的关系描述：
        // - 绑定市民且游戏里已有真实关系标签 → 以游戏真实关系为主，微信好感仅作近期聊天温度补充（不贴冲突档位）
        // - 未绑定市民（OC 模式）或游戏里尚未解锁关系标签 → 以微信好感/信任/熟悉及档位为准
        private string BuildRelationPromptLine(AssetCharacter target)
        {
            if (target == null) return "";
            string key = MemScopeKeyOf(target);
            if (MemOn && !string.IsNullOrEmpty(key)) MemLoad(key, false);

            string gameRel = GameRelationSummary(target);
            if (gameRel.Length > 0 && gameRel != "游戏内已相识")
            {
                if (MemOn)
                    return "游戏内真实关系：" + gameRel
                        + "（近期微信聊天好感 " + memFavor.ToString("F2")
                        + " / 信任 " + memTrust.ToString("F2") + "）";
                return "游戏内真实关系：" + gameRel;
            }

            if (MemOn)
            {
                string prefix = (gameRel == "游戏内已相识") ? "游戏内已相识 · " : "";
                return prefix + MemRelationLine();
            }
            return gameRel;
        }

        // ---------- 游戏内置 Setting 表 GUID → 真实 DisplayName / 官方特质描述缓存 ----------
        private Dictionary<ulong, string> gameGuidNames = null;
        private Dictionary<ulong, string> gameTraitDescs = null;
        private float gameGuidNextRetry = 0f;

        // ---------- 联系人「是否读取官方特质」独立持久化开关（不改动 PersonaCard 存档结构） ----------
        private Dictionary<string, bool> traitToggleMap = null;
        // ---------- 联系人「全手机通用昵称/唤起关键词」独立持久化（不改动 PersonaCard 存档结构） ----------
        private Dictionary<string, string> charAliasMap = null;

        private string CharAliasPath()
        {
            return System.IO.Path.Combine(DataRoot, "char_aliases.json");
        }

        private void EnsureCharAliases()
        {
            if (charAliasMap != null) return;
            charAliasMap = new Dictionary<string, string>();
            try
            {
                string p = CharAliasPath();
                if (!System.IO.File.Exists(p)) return;
                JObject o = JObject.Parse(System.IO.File.ReadAllText(p, Encoding.UTF8));
                foreach (KeyValuePair<string, JToken> kv in o)
                {
                    if (kv.Value != null && kv.Value.Type == JTokenType.String)
                        charAliasMap[kv.Key] = (string)kv.Value;
                }
            }
            catch { }
        }

        private string GetCharAliases(AssetCharacter c)
        {
            if (c == null) return "";
            EnsureCharAliases();
            string k = FileKeyOf(c);
            if (string.IsNullOrEmpty(k)) return "";
            string v;
            return charAliasMap.TryGetValue(k, out v) ? (v ?? "") : "";
        }

        private void SetCharAliases(AssetCharacter c, string raw)
        {
            if (c == null) return;
            EnsureCharAliases();
            string k = FileKeyOf(c);
            if (string.IsNullOrEmpty(k)) return;
            string clean = (raw ?? "").Trim();
            if (clean.Length == 0) charAliasMap.Remove(k);
            else charAliasMap[k] = clean;
            try
            {
                JObject o = new JObject();
                foreach (KeyValuePair<string, string> kv in charAliasMap) o[kv.Key] = kv.Value;
                WriteJsonAtomic(CharAliasPath(), o.ToString());
            }
            catch { }
        }

        // 全手机通用点名识别：全名 + 市民人设里填的昵称/关键词（逗号、顿号、空格分隔）
        private bool TextMentionsChar(string text, AssetCharacter c)
        {
            if (string.IsNullOrEmpty(text) || c == null) return false;
            string nm = NameOf(c);
            if (!string.IsNullOrEmpty(nm) && text.IndexOf(nm, StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            string al = GetCharAliases(c);
            if (string.IsNullOrEmpty(al)) return false;
            string[] parts = al.Split(new char[] { ',', '，', '、', ';', '；', '|', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string kw = parts[i].Trim();
                if (kw.Length > 0 && text.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private string TraitTogglePath()
        {
            return System.IO.Path.Combine(DataRoot, "trait_toggles.json");
        }

        private void EnsureTraitToggles()
        {
            if (traitToggleMap != null) return;
            traitToggleMap = new Dictionary<string, bool>();
            try
            {
                string p = TraitTogglePath();
                if (!System.IO.File.Exists(p)) return;
                JObject o = JObject.Parse(System.IO.File.ReadAllText(p, Encoding.UTF8));
                foreach (KeyValuePair<string, JToken> kv in o)
                {
                    if (kv.Value != null && kv.Value.Type == JTokenType.Boolean)
                        traitToggleMap[kv.Key] = (bool)kv.Value;
                }
            }
            catch { }
        }

        private bool UseOfficialTraits(AssetCharacter c)
        {
            if (c == null) return true;
            EnsureTraitToggles();
            string k = FileKeyOf(c);
            if (string.IsNullOrEmpty(k)) return true;
            bool v;
            if (traitToggleMap.TryGetValue(k, out v)) return v;
            return true;   // 默认开启
        }

        private void SetUseOfficialTraits(AssetCharacter c, bool on)
        {
            if (c == null) return;
            EnsureTraitToggles();
            string k = FileKeyOf(c);
            if (string.IsNullOrEmpty(k)) return;
            traitToggleMap[k] = on;
            try
            {
                JObject o = new JObject();
                foreach (KeyValuePair<string, bool> kv in traitToggleMap)
                    o[kv.Key] = kv.Value;
                WriteJsonAtomic(TraitTogglePath(), o.ToString());
            }
            catch { }
        }

        // ---------- 联系人「是否读取手写人设」独立持久化开关（关掉后不删存档，只读世界书） ----------
        private Dictionary<string, bool> personaToggleMap = null;

        private string PersonaTogglePath()
        {
            return System.IO.Path.Combine(DataRoot, "persona_toggles.json");
        }

        private void EnsurePersonaToggles()
        {
            if (personaToggleMap != null) return;
            personaToggleMap = new Dictionary<string, bool>();
            try
            {
                string p = PersonaTogglePath();
                if (!System.IO.File.Exists(p)) return;
                JObject o = JObject.Parse(System.IO.File.ReadAllText(p, Encoding.UTF8));
                foreach (KeyValuePair<string, JToken> kv in o)
                {
                    if (kv.Value != null && kv.Value.Type == JTokenType.Boolean)
                        personaToggleMap[kv.Key] = (bool)kv.Value;
                }
            }
            catch { }
        }

        private bool UseHandwrittenPersonaOwn(AssetCharacter c)
        {
            if (c == null) return true;
            EnsurePersonaToggles();
            string k = FileKeyOf(c);
            if (string.IsNullOrEmpty(k)) return true;
            bool v;
            if (personaToggleMap.TryGetValue(k, out v)) return v;
            return true;   // 默认开启
        }

        private bool UseHandwrittenPersona(AssetCharacter c)
        {
            WbEnsureLoaded();
            if (wbAuOnlyMode) return false;   // 世界书全局 AU 模式开启时，统一跳过手写人设
            return UseHandwrittenPersonaOwn(c);
        }

        private void SetUseHandwrittenPersona(AssetCharacter c, bool on)
        {
            if (c == null) return;
            EnsurePersonaToggles();
            string k = FileKeyOf(c);
            if (string.IsNullOrEmpty(k)) return;
            personaToggleMap[k] = on;
            try
            {
                JObject o = new JObject();
                foreach (KeyValuePair<string, bool> kv in personaToggleMap)
                    o[kv.Key] = kv.Value;
                WriteJsonAtomic(PersonaTogglePath(), o.ToString());
            }
            catch { }
        }

        private void EnsureGameGuidDict()
        {
            if (gameGuidNames != null && gameGuidNames.Count > 0) return;
            if (Time.unscaledTime < gameGuidNextRetry) return;
            gameGuidNextRetry = Time.unscaledTime + 3f;

            Dictionary<ulong, string> map = new Dictionary<ulong, string>();
            Dictionary<ulong, string> descs = new Dictionary<ulong, string>();

            // 1) 性格特质（跳过 Stat_Physique/Mind/Creativity/Charisma 四项基础属性条，优先走游戏本地化中文名 + 官方描述）
            try
            {
                Setting.Personalities ps = Settings.Get<Setting.Personalities>();
                if (ps != null && ps.PersonalityTraits != null)
                    for (int i = 0; i < ps.PersonalityTraits.Length; i++)
                    {
                        Setting.PersonalityTrait pt = ps.PersonalityTraits[i];
                        if (pt == null || IsIgnoredTrait(pt.DisplayName)) continue;
                        AddGameGuidName(map, pt.GUID, TryLocalizeName(pt.TranslationKey, pt.GUID, CleanTraitFallback(pt.DisplayName)));
                        AddTraitDesc(descs, pt);
                    }
            }
            catch { }
            try
            {
                PersonalityManager pm = PersonalityManager.Instance;
                if (pm != null && pm.Traits != null)
                    foreach (KeyValuePair<ulong, Setting.PersonalityTrait> kv in pm.Traits)
                    {
                        Setting.PersonalityTrait pt = kv.Value;
                        if (pt == null || IsIgnoredTrait(pt.DisplayName)) continue;
                        AddGameGuidName(map, kv.Key, TryLocalizeName(pt.TranslationKey, kv.Key, CleanTraitFallback(pt.DisplayName)));
                        AddTraitDesc(descs, pt);
                    }
            }
            catch { }

            // 2) 状态 / Buff（过滤掉底层数值修正器如 JobPerformanceModifier / LearningSpeed+1 / Physique>=2...）
            try
            {
                Setting.StatusEffects se = Settings.Get<Setting.StatusEffects>();
                if (se != null && se.AllStatusEffects != null)
                    for (int i = 0; i < se.AllStatusEffects.Length; i++)
                    {
                        Setting.StatusEffect ef = se.AllStatusEffects[i];
                        if (ef == null || IsHiddenEffect(ef)) continue;
                        AddGameGuidName(map, ef.GUID, TryLocalizeName(null, ef.GUID, ef.DisplayName));
                    }
            }
            catch { }
            try
            {
                StatusEffectManager sem = StatusEffectManager.Instance;
                if (sem != null && sem.StatusEffects != null)
                    foreach (KeyValuePair<ulong, Setting.StatusEffect> kv in sem.StatusEffects)
                    {
                        Setting.StatusEffect ef = kv.Value;
                        if (ef == null || IsHiddenEffect(ef)) continue;
                        AddGameGuidName(map, kv.Key, TryLocalizeName(null, kv.Key, ef.DisplayName));
                    }
            }
            catch { }

            // 3) 面对面聊天话题 / 氛围标签
            try
            {
                Setting.Together tg = Settings.Get<Setting.Together>();
                if (tg == null && StatusEffectManager.Instance != null)
                    tg = StatusEffectManager.Instance.TogetherCardsSetting;
                if (tg != null && tg.ConversationTags != null)
                    for (int i = 0; i < tg.ConversationTags.Length; i++)
                        AddGameGuidName(map, tg.ConversationTags[i].GUID,
                            TryLocalizeName(null, tg.ConversationTags[i].GUID, tg.ConversationTags[i].DisplayName));
            }
            catch { }

            // 4) 主导情绪
            try
            {
                Setting.Emotions em = Settings.Get<Setting.Emotions>();
                if (em != null && em.AllEmotions != null)
                    for (int i = 0; i < em.AllEmotions.Length; i++)
                        AddGameGuidName(map, em.AllEmotions[i].GUID,
                            TryLocalizeName(null, em.AllEmotions[i].GUID, em.AllEmotions[i].DisplayName));
            }
            catch { }

            // 5) 交互 / 动作（优先走 TranslationKey 本地化）
            try
            {
                Setting.Interactions ia = Settings.Get<Setting.Interactions>();
                if (ia != null && ia.AllInteractions != null)
                    for (int i = 0; i < ia.AllInteractions.Length; i++)
                    {
                        Setting.InteractionUnit iu = ia.AllInteractions[i];
                        if (iu == null) continue;
                        AddGameGuidName(map, iu.GUID, TryLocalizeName(iu.TranslationKey, iu.GUID, iu.DisplayName));
                    }
            }
            catch { }

            // 6) 人际关系标签
            try
            {
                Setting.RelationshipLabels rl = Settings.Get<Setting.RelationshipLabels>();
                if (rl != null && rl.AllLabels != null)
                    for (int i = 0; i < rl.AllLabels.Length; i++)
                        AddGameGuidName(map, rl.AllLabels[i].GUID,
                            TryLocalizeName(null, rl.AllLabels[i].GUID, rl.AllLabels[i].DisplayName));
            }
            catch { }

            // 7) 需求名称
            try
            {
                Setting.Needs nd = Settings.Get<Setting.Needs>();
                if (nd != null && nd.AllNeeds != null)
                    for (int i = 0; i < nd.AllNeeds.Length; i++)
                        AddGameGuidName(map, nd.AllNeeds[i].GUID,
                            TryLocalizeName(null, nd.AllNeeds[i].GUID, nd.AllNeeds[i].DisplayName));
            }
            catch { }

            if (map.Count > 0)
            {
                gameGuidNames = map;
                gameTraitDescs = descs;
                Logger.LogInfo("[AICHAT] game GUID dict loaded: " + map.Count + " entries, trait descs=" + descs.Count);
            }
        }

        private static void AddTraitDesc(Dictionary<ulong, string> descs, Setting.PersonalityTrait pt)
        {
            if (pt == null || pt.GUID == 0UL || descs.ContainsKey(pt.GUID)) return;
            string raw = null;
            try
            {
                if (!string.IsNullOrEmpty(pt.DescriptionTranslationKey) && TranslationManager.Has(pt.DescriptionTranslationKey))
                    raw = TranslationManager.Get(pt.DescriptionTranslationKey);
            }
            catch { }
            if (string.IsNullOrEmpty(raw) && pt.Description != 0UL)
            {
                try { raw = TranslationManager.Get(pt.Description); } catch { }
            }
            if (string.IsNullOrEmpty(raw)) return;
            // 清理富文本标签（如 <b> / <color=...>）与换行
            string clean = StripSimpleTags(raw).Replace("\r", " ").Replace("\n", " ").Trim();
            if (clean.Length == 0 || clean.StartsWith("[")
                || clean.IndexOf("not found", StringComparison.OrdinalIgnoreCase) >= 0) return;
            descs[pt.GUID] = clean;
        }

        private static string StripSimpleTags(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length);
            bool inTag = false;
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (ch == '<') { inTag = true; continue; }
                if (ch == '>' && inTag) { inTag = false; continue; }
                if (!inTag) sb.Append(ch);
            }
            return sb.ToString();
        }

        private static bool IsIgnoredTrait(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return true;
            // Stat_Physique / Stat_Mind / Stat_Creativity / Stat_Charisma 是全员都有的基础属性槽，不是性格
            return raw.StartsWith("Stat_", StringComparison.OrdinalIgnoreCase);
        }

        private static string CleanTraitFallback(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            if (raw.StartsWith("Vibe_", StringComparison.OrdinalIgnoreCase)) return raw.Substring(5);
            if (raw.StartsWith("Social_", StringComparison.OrdinalIgnoreCase)) return raw.Substring(7);
            if (raw.StartsWith("Talent_", StringComparison.OrdinalIgnoreCase)) return raw.Substring(7);
            return raw;
        }

        private static bool IsHiddenEffect(Setting.StatusEffect ef)
        {
            if (ef == null || string.IsNullOrEmpty(ef.DisplayName)) return true;
            string s = ef.DisplayName;
            // 没有图标且不作为主情绪显示的，基本都是隐藏数值修正器
            if (ef.Icon == 0UL && !ef.IsShownAsMainEmotion) return true;
            // 显式数学公式/后台修正器关键字过滤
            if (s.IndexOf('+') >= 0 || s.IndexOf('=') >= 0 || s.IndexOf('>') >= 0
                || s.IndexOf('<') >= 0 || s.IndexOf('%') >= 0) return true;
            if (s.IndexOf("Modifier", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("LearningSpeed", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("JobPerformance", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("WantCapacity", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("ApplicationPoints", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("SuccessChance", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("MaxCap", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private static string TryLocalizeName(string key, ulong guid, string fallback)
        {
            try
            {
                if (!string.IsNullOrEmpty(key) && TranslationManager.Has(key))
                {
                    string tr = TranslationManager.Get(key);
                    if (!string.IsNullOrEmpty(tr) && !tr.StartsWith("[") && !IsJunkAssetName(tr.ToLower().Trim()))
                        return tr.Trim();
                }
            }
            catch { }
            try
            {
                if (guid != 0UL)
                {
                    string tr2 = TranslationManager.Get(guid);
                    if (!string.IsNullOrEmpty(tr2) && !tr2.StartsWith("[")
                        && tr2.IndexOf("not found", StringComparison.OrdinalIgnoreCase) < 0
                        && !IsJunkAssetName(tr2.ToLower().Trim()))
                        return tr2.Trim();
                }
            }
            catch { }
            return fallback;
        }

        private static void AddGameGuidName(Dictionary<ulong, string> map, ulong guid, string name)
        {
            if (guid == 0UL || string.IsNullOrEmpty(name)) return;
            string s = name.Trim();
            if (s.Length == 0 || IsJunkAssetName(s.ToLower())) return;
            if (!map.ContainsKey(guid)) map[guid] = s;
        }

        private string ResolveGameName(ulong guid)
        {
            if (guid == 0UL) return null;
            EnsureGameGuidDict();
            string hit;
            if (gameGuidNames != null && gameGuidNames.TryGetValue(guid, out hit)) return hit;
            return null;
        }

        private string MainEmotionName(AssetCharacter c)
        {
            if (c == null) return "";
            try
            {
                EmotionManager em = EmotionManager.Instance;
                if (em == null) return "";
                ulong g = em.GetMainEmotion(c);
                string nm = ResolveGameName(g);
                return string.IsNullOrEmpty(nm) ? "" : nm;
            }
            catch { return ""; }
        }

        private string AssetName(AssetManager am, ulong guid)
        {
            if (guid == 0UL) return null;
            // 优先查游戏内置 Setting 表（性格/状态/情绪/互动/聊天话题/关系标签的真正 DisplayName）
            string resolved = ResolveGameName(guid);
            if (!string.IsNullOrEmpty(resolved)) return resolved;
            if (am == null) return null;
            try
            {
                string n = am.GetAssetName(guid);
                if (string.IsNullOrEmpty(n)) return null;
                // 无效 GUID 会返回 "Asset not found" 或纯数字/长十六进制乱码，别喂给界面和提示词
                string low = n.ToLower().Trim();
                if (low.Contains("not found") || low.Contains("missing") || low == "null") return null;
                if (IsJunkAssetName(low)) return null;
                return n;
            }
            catch { return null; }
        }

        private static bool IsJunkAssetName(string s)
        {
            if (string.IsNullOrEmpty(s)) return true;
            int digits = 0, hex = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (ch >= '0' && ch <= '9') { digits++; hex++; }
                else if ((ch >= 'a' && ch <= 'f') || ch == '-' || ch == '_') hex++;
            }
            // 纯数字 / GUID / 8 位以上十六进制乱码一律过滤
            if (digits == s.Length) return true;
            if (s.Length >= 8 && hex == s.Length && digits >= 3) return true;
            return false;
        }

        private string Join(List<string> l)
        {
            if (l == null || l.Count == 0) return "";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < l.Count; i++)
            {
                if (i > 0) sb.Append('、');
                sb.Append(l[i]);
            }
            return sb.ToString();
        }

        private string TraitNames(AssetCharacterData d)
        {
            List<string> names = new List<string>();
            try
            {
                if (d.Personality == null || d.Personality.PersonalityTraits == null) return "";
                AssetManager am = null;
                try { am = AssetManager.Instance; } catch { }
                for (int i = 0; i < d.Personality.PersonalityTraits.Count; i++)
                {
                    ulong g = d.Personality.PersonalityTraits[i].PersonalityTrait;
                    string n = ResolveGameName(g);
                    if (!string.IsNullOrEmpty(n) && !names.Contains(n)) names.Add(n);
                }
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] traits: " + e.Message); }
            return Join(names);
        }

        private string TraitNamesWithDesc(AssetCharacterData d)
        {
            List<string> items = new List<string>();
            try
            {
                if (d == null || d.Personality == null || d.Personality.PersonalityTraits == null) return "";
                EnsureGameGuidDict();
                for (int i = 0; i < d.Personality.PersonalityTraits.Count; i++)
                {
                    ulong g = d.Personality.PersonalityTraits[i].PersonalityTrait;
                    string n = ResolveGameName(g);
                    if (string.IsNullOrEmpty(n)) continue;
                    string desc = null;
                    if (gameTraitDescs != null) gameTraitDescs.TryGetValue(g, out desc);
                    string entry = string.IsNullOrEmpty(desc) ? n : (n + "（" + desc + "）");
                    if (!items.Contains(entry)) items.Add(entry);
                }
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] traits desc: " + e.Message); }
            return Join(items);
        }

        // 名字翻译不出来时，至少把「有几项」拿出来：总比说「没设」诚实
        private int CountTraits(AssetCharacterData d)
        {
            try
            {
                if (d == null || d.Personality == null || d.Personality.PersonalityTraits == null) return 0;
                return d.Personality.PersonalityTraits.Count;
            }
            catch { return 0; }
        }

        private int CountActiveEffects(AssetCharacterData d)
        {
            int n = 0;
            try
            {
                if (d == null || d.StatusEffectSaveData == null) return 0;
                for (int i = 0; i < d.StatusEffectSaveData.Count; i++)
                    if (d.StatusEffectSaveData[i].Active) n++;
            }
            catch { }
            return n;
        }

        private string EffectNames(AssetCharacterData d)
        {
            List<string> names = new List<string>();
            try
            {
                if (d.StatusEffectSaveData == null) return "";
                AssetManager am = null;
                try { am = AssetManager.Instance; } catch { }
                for (int i = 0; i < d.StatusEffectSaveData.Count && names.Count < 5; i++)
                {
                    if (!d.StatusEffectSaveData[i].Active) continue;
                    string n = ResolveGameName(d.StatusEffectSaveData[i].StatusEffectGUID);
                    if (!string.IsNullOrEmpty(n) && !names.Contains(n)) names.Add(n);
                }
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] effects: " + e.Message); }
            return Join(names);
        }

        private string RelationNames(AssetCharacterData d)
        {
            List<string> parts = new List<string>();
            try
            {
                if (d.Relationships == null) return "";
                for (int i = 0; i < d.Relationships.Count && parts.Count < 6; i++)
                {
                    AssetCharacter other = null;
                    try { other = CharacterManager.Instance.GetCharacterByGUID(d.Relationships[i].With); } catch { }
                    if (other == null) continue;
                    string n = NameOf(other);
                    if (!string.IsNullOrEmpty(n)) parts.Add(n);
                }
            }
            catch { }
            return Join(parts);
        }

        // 只返回此刻真正与 ta 处于同一面对面交谈群（SocialGroup）里的市民（绝不把全镇认识的人或隔墙的人误报成「身边的人」）
        private string NearbyPeopleRightNow(AssetCharacter c)
        {
            if (c == null) return "";
            List<string> near = new List<string>();
            try
            {
                if (nbRooms != null)
                {
                    for (int i = 0; i < nbRooms.Count; i++)
                    {
                        NearbyRoom rm = nbRooms[i];
                        if (rm == null || rm.ended || rm.members == null) continue;
                        if (!rm.members.Contains(c)) continue;
                        for (int k = 0; k < rm.members.Count; k++)
                        {
                            AssetCharacter o = rm.members[k];
                            if (o == null || o == c) continue;
                            string nm = NameOf(o);
                            if (!string.IsNullOrEmpty(nm) && !near.Contains(nm)) near.Add(nm);
                        }
                    }
                }
            }
            catch { }
            return Join(near);
        }

        // 判断市民此刻是否在睡觉（睡觉时不立刻秒回，等醒来后再自动回复）
        private bool IsCharSleeping(AssetCharacter c)
        {
            if (c == null) return false;
            string act = CurrentActivity(c);
            if (string.IsNullOrEmpty(act)) return false;
            string low = act.ToLowerInvariant();
            return low.Contains("睡") || low.Contains("小憩") || low.Contains("打盹")
                || low.Contains("sleep") || low.Contains("nap");
        }

        // 发送消息后的统一触发入口：对方在睡觉就先挂起等醒来，否则立刻请求回复
        private void TriggerOrQueueChatReply(AssetCharacter who0)
        {
            if (who0 == null) return;
            string k = FileKeyOf(who0);
            if (IsCharSleeping(who0) && !string.IsNullOrEmpty(k))
            {
                sleepPendingKeys.Add(k);
                return;
            }
            if (!string.IsNullOrEmpty(k)) sleepPendingKeys.Remove(k);
            sending = true;
            pendingFor = who0;
            StartCoroutine(PostChat(who0));
        }

        // 后台巡检：检查挂起的睡觉市民（私聊与群聊）是否已醒来，醒来后自动补发回复
        private void SleepWakeupTick()
        {
            if (sleepPendingKeys.Count == 0 && sleepPendingGroups.Count == 0) return;
            float now = Time.realtimeSinceStartup;
            if (now < sleepNextCheckAt) return;
            sleepNextCheckAt = now + 5f;

            // 1) 私聊：对方醒来后自动回复
            if (sleepPendingKeys.Count > 0 && !sending)
            {
                string awakeKey = null;
                AssetCharacter awakeChar = null;
                foreach (string k in sleepPendingKeys)
                {
                    AssetCharacter c = MemFindCharByKey(k);
                    if (c == null) continue;
                    if (!IsCharSleeping(c))
                    {
                        awakeKey = k;
                        awakeChar = c;
                        break;
                    }
                }
                if (awakeChar != null && !string.IsNullOrEmpty(awakeKey))
                {
                    sleepPendingKeys.Remove(awakeKey);
                    sending = true;
                    pendingFor = awakeChar;
                    StartCoroutine(PostChat(awakeChar));
                    return;
                }
            }

            // 2) 群聊：全员睡觉挂起后，只要有任意群成员醒来即自动回复
            if (sleepPendingGroups.Count > 0 && !roomBusy && !gcBusy)
            {
                string wakeRid = null;
                string wakeMine = "";
                foreach (KeyValuePair<string, string> kv in sleepPendingGroups)
                {
                    GroupDef g = GroupFind(kv.Key);
                    if (g == null || g.members == null) continue;
                    bool anyAwake = false;
                    for (int i = 0; i < g.members.Count; i++)
                    {
                        AssetCharacter mc = RoomCharOf(g.members[i]);
                        if (mc != null && !IsBoundSelf(mc) && !IsCharSleeping(mc))
                        {
                            anyAwake = true;
                            break;
                        }
                    }
                    if (anyAwake)
                    {
                        wakeRid = kv.Key;
                        wakeMine = kv.Value;
                        break;
                    }
                }
                if (!string.IsNullOrEmpty(wakeRid))
                {
                    sleepPendingGroups.Remove(wakeRid);
                    // 若当前正停在该群页直接发；否则先切好 roomId/gcPick/gcLines 后台静默发
                    if (roomId == wakeRid)
                    {
                        roomBusy = true;
                        gcBusyKey = GcKey();
                        StartCoroutine(RoomReply(wakeMine));
                    }
                    else
                    {
                        GroupDef g = GroupFind(wakeRid);
                        if (g != null)
                        {
                            roomId = wakeRid;
                            gcPick.Clear();
                            if (g.members != null)
                                for (int i = 0; i < g.members.Count; i++)
                                {
                                    AssetCharacter mc = RoomCharOf(g.members[i]);
                                    if (mc != null && !IsBoundSelf(mc)) gcPick.Add(mc);
                                }
                            LoadGroupChat();
                            roomBusy = true;
                            gcBusyKey = GcKey();
                            StartCoroutine(RoomReply(wakeMine));
                        }
                    }
                }
            }
        }

        // 轻量反射检测 ParaLove 亲密场景（无强依赖，未装 ParaLove 时安全返回 false）
        private static bool plSceneChecked = false;
        private static MethodInfo plEnEscenaMi = null;
        private static MethodInfo plIsClipActorMi = null;

        private bool IsInParaLoveScene(AssetCharacter c)
        {
            if (c == null || c.Data == null) return false;
            if (!plSceneChecked)
            {
                plSceneChecked = true;
                try
                {
                    Assembly[] asms = AppDomain.CurrentDomain.GetAssemblies();
                    for (int i = 0; i < asms.Length; i++)
                    {
                        Type t = asms[i].GetType("ParaEngine.Plugin", false);
                        if (t != null)
                        {
                            BindingFlags bf = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                            plEnEscenaMi = t.GetMethod("EnEscena", bf, null, new Type[] { typeof(ulong) }, null);
                            plIsClipActorMi = t.GetMethod("IsClipActor", bf, null, new Type[] { typeof(ulong) }, null);
                            break;
                        }
                    }
                }
                catch { }
            }
            if (plEnEscenaMi == null && plIsClipActorMi == null) return false;
            try
            {
                ulong gid = c.GUID;
                if (plEnEscenaMi != null && (bool)plEnEscenaMi.Invoke(null, new object[] { gid })) return true;
                if (plIsClipActorMi != null && (bool)plIsClipActorMi.Invoke(null, new object[] { gid })) return true;
            }
            catch { }
            return false;
        }

        // 把游戏原生过于生硬的移动交互名（如「前往这里」）转成自然状态词
        private static string CleanActivityLabel(string raw, AssetCharacterData d)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string s = raw.Trim();
            if (s == "前往这里" || s == "前往此处" || s == "走到这里" || s == "移至此处"
                || string.Equals(s, "Go Here", StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, "Walk Here", StringComparison.OrdinalIgnoreCase))
            {
                if (d != null)
                {
                    if (d.TownAutonomyDestinationState == Setting.TownAutonomyDestinationState.OnAWalkAroundTown)
                        return "散步中";
                    if (d.TownAutonomyDestinationState == Setting.TownAutonomyDestinationState.HeadingToALot
                        || d.TownAutonomyDestinationState == Setting.TownAutonomyDestinationState.HeadingOutOfTown)
                        return "外出路上";
                }
                return "走动中";
            }
            return s;
        }

        // 判断市民是否已故（去世/被带走），已故市民头像变灰、不显示在线绿点、绝不主动发微信或再回复
        private static bool IsCharDead(AssetCharacter c)
        {
            if (c == null || c.Data == null) return false;
            try { return c.Data.IsDead || c.Data.IsDeadOrTakenAway || c.Data.TimeOfDeath > 0.0; }
            catch { return false; }
        }

        // 从游戏实时状态（上班/上学兔子洞、当前交互、动画、记忆日志）读取市民此刻在做什么
        private string CurrentActivity(AssetCharacter c)
        {
            try
            {
                AssetCharacterData d = c.Data;
                if (d == null) return "";
                if (IsCharDead(c)) return "已故";
                AssetManager am = null;
                try { am = AssetManager.Instance; } catch { }

                // 0) 上班 / 上学 / 兔子洞外出状态（优先判断，避免进兔子洞后队列与动画为空被误报成「待机中」）
                try
                {
                    OccupationsManager om = OccupationsManager.Instance;
                    int curOccIdx = d.CurrentOccupationIndex;
                    if (curOccIdx >= 0 && (d.CurrentRabbitHole != 0UL || !c.IsVisibleInWorld || (om != null && om.ShouldBeWorkingNow(c, curOccIdx))))
                    {
                        Setting.Occupation occ = (om != null) ? om.GetOccupationByIndex(c, curOccIdx) : null;
                        if (occ != null && occ.Type == Setting.SchoolJobTypes.School) return "上学中";
                        return "上班中";
                    }
                    if (d.CurrentRabbitHole != 0UL)
                    {
                        // 进了兔子洞但 CurrentOccupationIndex 未命中时，再检查是否在某份职业/学业的排班时段内
                        if (om != null && d.Occupations != null)
                        {
                            for (int oi = 0; oi < d.Occupations.Count; oi++)
                            {
                                if (om.ShouldBeWorkingNow(c, oi))
                                {
                                    Setting.Occupation occ = om.GetOccupationByIndex(c, oi);
                                    if (occ != null && occ.Type == Setting.SchoolJobTypes.School) return "上学中";
                                    return "上班中";
                                }
                            }
                        }
                        return "外出中";
                    }
                    if (d.OccupationIndexToGoTo >= 0 &&
                        (d.TownAutonomyDestinationState == Setting.TownAutonomyDestinationState.HeadingOutOfTown
                         || d.TownAutonomyDestinationState == Setting.TownAutonomyDestinationState.HeadingToALot))
                    {
                        Setting.Occupation occ = (om != null) ? om.GetOccupationByIndex(c, d.OccupationIndexToGoTo) : null;
                        if (occ != null && occ.Type == Setting.SchoolJobTypes.School) return "上学路上";
                        return "上班路上";
                    }
                    if (d.TownAutonomyDestinationState == Setting.TownAutonomyDestinationState.OutOfTown)
                        return "外出中";
                }
                catch { }

                // 0.5) ParaLove 亲密场景检测（优先于原生交互队列，避免因场景冻结队列残留「上厕所」等旧交互）
                if (IsInParaLoveScene(c))
                    return NsfwStatusOn ? "做爱中" : "忙碌中";

                // 1) 正在执行或排队的交互（最准）
                try
                {
                    if (d.CurrentInteractionsInQueue != null && d.CurrentInteractionsInQueue.Count > 0)
                    {
                        for (int k = 0; k < d.CurrentInteractionsInQueue.Count && k < 3; k++)
                        {
                            string n0 = AssetName(am, d.CurrentInteractionsInQueue[k].InteractionSettingGUID);
                            if (string.IsNullOrEmpty(n0)) n0 = AssetName(am, d.CurrentInteractionsInQueue[k].GUID);
                            n0 = CleanActivityLabel(n0, d);
                            if (!string.IsNullOrEmpty(n0)) return n0;
                        }
                    }
                }
                catch { }

                // 2) 动画名：AnimationUnit.DisplayName 是可读英文（如 HappyStandingIdle）。
                //    交互名查不到，但身体在做什么是能拿到的，这是目前最可靠的一条。
                try
                {
                    object box = d.AnimationContainerNotTiedToAnAction;
                    if (box != null)
                    {
                        PropertyInfo ap = box.GetType().GetProperty("CurrentlyPlayingAnimation");
                        object au = (ap == null) ? null : ap.GetValue(box, null);
                        if (au != null)
                        {
                            FieldInfo dn = au.GetType().GetField("DisplayName");
                            string raw = (dn == null) ? null : dn.GetValue(au) as string;
                            string zh = AnimToCn(raw);
                            if (!string.IsNullOrEmpty(zh)) return zh;
                        }
                    }
                }
                catch { }

                // 3) 退回记忆日志（若正在镇上散步则优先报散步）
                if (d.TownAutonomyDestinationState == Setting.TownAutonomyDestinationState.OnAWalkAroundTown)
                    return "散步中";
                // 注意：记忆日志为空是很常见的（刚开局、没人跟 ta 互动过），
                // 所以「日志为空」只能在队列也查完之后才放弃，不能提前 return。
                if (d.MemoryLogSaveData == null || d.MemoryLogSaveData.Count == 0) return "";
                int from = d.MemoryLogSaveData.Count - 1;
                int stop = d.MemoryLogSaveData.Count - 40;
                if (stop < 0) stop = 0;

                for (int i = from; i >= stop; i--)
                {
                    ulong g = 0UL;
                    try { g = d.MemoryLogSaveData[i].Data.InteractionGUID; } catch { }
                    if (g != 0UL)
                    {
                        string n = CleanActivityLabel(AssetName(am, g), d);
                        if (!string.IsNullOrEmpty(n)) return n;
                    }
                    ulong a = 0UL;
                    try { a = d.MemoryLogSaveData[i].Data.ActionGUID; } catch { }
                    if (a != 0UL)
                    {
                        string n2 = CleanActivityLabel(AssetName(am, a), d);
                        if (!string.IsNullOrEmpty(n2)) return n2;
                    }
                }
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] activity: " + e.Message); }
            return "";
        }

        private string PersonaOf(AssetCharacter c)
        {
            if (c == null || !UseHandwrittenPersona(c)) return "";
            string v = LoadPersona(c);
            return v == null ? "" : v.Trim();
        }

        // ================= 发送 =================
        private void SendChat()
        {
            string text = (input == null) ? "" : input.Trim();
            if (text.Length == 0 || sending || chatWith == null || IsCharDead(chatWith)) return;
            AssetCharacter who0 = chatWith;

            string key = (cfgKey.Value == null) ? "" : cfgKey.Value.Trim();
            if (key.Length == 0)
            {
                chatErr = "还没填 Key：设置 → AI 对话";
                return;
            }

            ChatMsg m = new ChatMsg();
            m.mine = true;
            m.text = text;
            chat.Add(m);

            input = "";
            chatErr = "";
            string cpSent = ChatPath(who0);
            if (!string.IsNullOrEmpty(cpSent))
            {
                proLastGroupHandoff.Remove(cpSent);
                proLastGroupHandoffCnt.Remove(cpSent);
            }
            SaveChat();
            scrollBottom = true;

            // 关掉「发送后自动回复」时只入列，让她可以连发几条再一起让 ta 回；对方在睡觉时暂挂等醒来
            if (AutoReplyOnSend)
                TriggerOrQueueChatReply(who0);
        }

        private bool AutoReplyOnSend
        {
            get { return autoReplyCfg == null || autoReplyCfg.Value; }
        }

        // 手动触发一轮回复：最后一条是我说的、且当前没在等回复
        private bool CanTriggerReply
        {
            get
            {
                return !sending && chatWith != null && chat.Count > 0 && chat[chat.Count - 1].mine;
            }
        }

        private void TriggerReply()
        {
            if (!CanTriggerReply || IsCharDead(chatWith)) return;
            chatErr = "";
            sending = true;
            pendingFor = chatWith;
            scrollBottom = true;
            StartCoroutine(PostChat(chatWith));
        }

        private void DeleteMsg(int idx)
        {
            if (idx < 0 || idx >= chat.Count) { msgMenu = -1; return; }
            chat.RemoveAt(idx);
            msgMenu = -1;
            SaveChat();
            scrollBottom = true;
        }

        // 重新生成：把末尾整轮 AI 回复（连续多条气泡）一起删掉，用同样的上文再生成一次
        private void RegenerateLast()
        {
            if (sending || chatWith == null || IsCharDead(chatWith)) return;
            if (chat.Count == 0) return;
            if (chat[chat.Count - 1].mine) { msgMenu = -1; return; }

            // 如果末尾这几条是刚从「群聊转私聊」发来的，重 roll 时精准只删这几条并带上原群聊上下文重新生成！
            string cp = ChatPath(chatWith);
            string handoffTrigger;
            if (!proBusy && !string.IsNullOrEmpty(cp)
                && proLastGroupHandoff.TryGetValue(cp, out handoffTrigger)
                && !string.IsNullOrEmpty(handoffTrigger))
            {
                int cnt;
                if (!proLastGroupHandoffCnt.TryGetValue(cp, out cnt) || cnt <= 0) cnt = 2;
                int rem = 0;
                while (chat.Count > 0 && !chat[chat.Count - 1].mine && rem < cnt)
                {
                    chat.RemoveAt(chat.Count - 1);
                    rem++;
                }
                msgMenu = -1;
                chatErr = "";
                SaveChat();
                scrollBottom = true;
                StartCoroutine(ProactiveSendCo(chatWith, handoffTrigger, true, true));
                return;
            }

            while (chat.Count > 0 && !chat[chat.Count - 1].mine)
                chat.RemoveAt(chat.Count - 1);
            msgMenu = -1;
            chatErr = "";
            sending = true;
            SaveChat();
            scrollBottom = true;
            pendingFor = chatWith;
            StartCoroutine(PostChat(chatWith));
        }

        // Gemini 风格气泡下方极简行内图标操作条（0=无操作 / 1=重新生成 / 2=复制 / 3=删除）
        private int DrawInlineMsgActions(float anchorX, float y, bool alignRight,
            bool canRegen, bool canCopy, string copyId, string copyText)
        {
            const float btnS = 24f;
            const float gap = 4f;
            int cnt = (canRegen ? 1 : 0) + (canCopy ? 1 : 0) + 1; // 永远保留删除图标
            float totalW = cnt * btnS + (cnt - 1) * gap;
            float bx = alignRight ? (anchorX - totalW) : anchorX;
            Vector2 mp = Event.current.mousePosition;
            Color hoverBg = darkMode ? new Color(1f, 1f, 1f, 0.10f) : new Color(0f, 0f, 0f, 0.06f);
            Color idleIc = WxSub;
            int clicked = 0;

            if (canRegen)
            {
                Rect r = new Rect(bx, y + 1f, btnS, btnS);
                bool hov = r.Contains(mp);
                if (hov) ApFill(r, btnS * 0.5f, hoverBg);
                IcDraw(new Rect(r.x + 5.5f, r.y + 5.5f, 13f, 13f), "refresh-cw", hov ? WxInk : idleIc);
                if (GUI.Button(r, GUIContent.none, GUIStyle.none)) clicked = 1;
                bx += btnS + gap;
            }

            if (canCopy)
            {
                Rect r = new Rect(bx, y + 1f, btnS, btnS);
                bool copied = (msgCopiedId == copyId && Time.unscaledTime < msgCopiedUntil);
                bool hov = r.Contains(mp);
                if (hov) ApFill(r, btnS * 0.5f, hoverBg);
                Color icCol = copied ? C(0.16f, 0.74f, 0.46f) : (hov ? WxInk : idleIc);
                IcDraw(new Rect(r.x + 5.5f, r.y + 5.5f, 13f, 13f), copied ? "check" : "sticky-note", icCol);
                if (GUI.Button(r, GUIContent.none, GUIStyle.none))
                {
                    try { GUIUtility.systemCopyBuffer = copyText ?? ""; } catch { }
                    msgCopiedId = copyId;
                    msgCopiedUntil = Time.unscaledTime + 1.2f;
                    clicked = 2;
                }
                bx += btnS + gap;
            }

            {
                Rect r = new Rect(bx, y + 1f, btnS, btnS);
                bool hov = r.Contains(mp);
                if (hov) ApFill(r, btnS * 0.5f, new Color(0.90f, 0.30f, 0.30f, 0.14f));
                IcDraw(new Rect(r.x + 5.5f, r.y + 5.5f, 13f, 13f), "trash",
                    hov ? C(0.86f, 0.28f, 0.28f) : idleIc);
                if (GUI.Button(r, GUIContent.none, GUIStyle.none)) clicked = 3;
            }

            return clicked;
        }

        private bool ShowChatInlineActions(int idx, bool typing)
        {
            if (idx < 0 || idx >= chat.Count) return false;
            if (idx == msgMenu) return true;
            return idx == chat.Count - 1 && !chat[idx].mine && !typing;
        }

        private IEnumerator PostChat(AssetCharacter who)
        {
            Logger.LogInfo("[CHAT] request start · " + NameOf(who) + " · open=" + PhoneOpenNow + " page=" + page);
            // 支持后台醒来自动回复：若当前打开的不是该角色窗口，从磁盘读取其聊天记录
            List<ChatMsg> srcChat = (chatWith != null && FileKeyOf(chatWith) == FileKeyOf(who))
                ? chat : LoadChatListFor(who);
            string topic = "";
            for (int i = srcChat.Count - 1; i >= 0; i--)
                if (srcChat[i].mine) { topic = srcChat[i].text; break; }

            // 向量召回：一次请求同时算「这句话」和「还没索引的记忆条目」，
            // 失败也不影响这轮回复（vecLastBlock 会是空串）
            yield return VecRecallCo(MemScopeKeyOf(who), topic);

            // 构造世界书扫描文本（最近 6 条对话 + 当前消息）
            StringBuilder wbScan = new StringBuilder();
            int scanFrom = Mathf.Max(0, srcChat.Count - 6);
            for (int i = scanFrom; i < srcChat.Count; i++)
                wbScan.Append(ChatMessagePromptText(srcChat[i].text, srcChat[i].mine)).Append('\n');
            string scanStr = wbScan.ToString();

            string whoKey = FileKeyOf(who);
            long nowSec = NowSec();
            long prevAt = 0;
            if (!string.IsNullOrEmpty(whoKey)) chatPrevMsgAt.TryGetValue(whoKey, out prevAt);
            string chatGap = FuzzyTimeGapLabel(prevAt, nowSec);
            if (!string.IsNullOrEmpty(whoKey)) chatPrevMsgAt[whoKey] = nowSec;

            string sys = BuildPersonaSystem(who, scanStr);
            string scene = BuildSceneContext(who, scanStr.Length > 0 ? scanStr : topic, chatGap);
            string cotBlock = GetActiveChatCotPrompt();
            if (!string.IsNullOrEmpty(cotBlock))
                scene = (scene.Length > 0 ? (scene + "\n") : "") + cotBlock + "\n";
            if (VoiceReady())
            {
                int vfreq = VoiceCfgOf(who).freq;
                if (vfreq > 0)
                {
                    string fHint = (vfreq == 2)
                        ? "你平时很爱发微信语音，懒得打字、正在忙（跑步/做饭/打游戏等）或情绪上来时，可经常单独另起一行写 [语音:1~3句口语台词]"
                        : "当你正在忙不方便打字（跑步/做饭/打电脑等）或想随口聊两句时，偶尔可以单独另起一行写 [语音:1~3句口语台词]，平时正常打字即可";
                    scene = (scene.Length > 0 ? (scene + "\n") : "")
                        + "【微信语音条】" + fHint
                        + "。写语音台词要符合「张嘴说话」而非「书面打字」的听感，但必须严格贴合你的性格：克制/正式/稳重型角色发语音依然言简意赅、条理清晰；随性/熟络/易紧张型角色可自然带出极少量语气词或轻微卡壳（如「嗯…」「哎」「啊？」「那个…」），切忌刻意频繁堆砌口水词；字数宁少勿多以便保留自然呼吸停顿，仅写纯台词，不含动作描写与脏话敏感词。\n";
                }
            }

            List<LlmTurn> turns = new List<LlmTurn>();
            int from = srcChat.Count - 13;
            if (from < 0) from = 0;
            for (int i = from; i < srcChat.Count; i++)
            {
                LlmTurn t = new LlmTurn();
                t.role = srcChat[i].mine ? "user" : "assistant";
                // 最近 2 条内有玩家发来的图片或表情包：直接附带原图（GIF 自动取首帧）给视觉模型真正看图回复
                string imgFn, stkNm;
                if (i >= srcChat.Count - 2 && TryParseChatImage(srcChat[i].text, out imgFn))
                {
                    string ip = GetVisionImagePathForFile(System.IO.Path.Combine(ChatImgDir(), imgFn));
                    if (!string.IsNullOrEmpty(ip)) t.imagePath = ip;
                }
                else if (i >= srcChat.Count - 2 && srcChat[i].mine && TryParseSticker(srcChat[i].text, out stkNm))
                {
                    string sp = GetStickerVisionImagePath(stkNm);
                    if (!string.IsNullOrEmpty(sp)) t.imagePath = sp;
                }
                t.text = ChatMessagePromptText(srcChat[i].text, srcChat[i].mine, !string.IsNullOrEmpty(t.imagePath));
                turns.Add(t);
            }

            // 深度 1：插在最新一条消息之前。历史太短（只有开场那条）就退回系统提示尾部，
            // 否则背景会变成第一条消息，反而占掉上下文开头的注意力。
            if (scene.Length > 0)
            {
                if (turns.Count >= 2)
                {
                    List<LlmTurn> with = new List<LlmTurn>();
                    int at = turns.Count - 1;
                    for (int i = 0; i < turns.Count; i++)
                    {
                        if (i == at)
                        {
                            LlmTurn inj = new LlmTurn();
                            inj.role = "system";
                            inj.text = scene;
                            with.Add(inj);
                        }
                        with.Add(turns[i]);
                    }
                    turns = with;
                }
                else
                {
                    sys = sys + "\n" + scene;
                }
            }

            // 深度 0 尾注锚点：开启内置/自定义 CoT 时，在最新一轮末尾补一句极短格式锚点，
            // 避免多轮历史里没有 <think> 导致模型「忘了写思考过程」（时有时无）！
            if (!string.IsNullOrEmpty(cotBlock) && turns.Count > 0)
            {
                LlmTurn last = turns[turns.Count - 1];
                if (last.role == "user")
                {
                    string tagHint = (cfgThinkMode != null && cfgThinkMode.Value == 3)
                        ? "（回复最开头先输出你的思考标签块，闭合后再换行发微信消息）"
                        : "（回复最开头必须先用 <内心>...</内心> 写 2~4 句纯中文第一人称角色心里话，闭合 </内心> 后再换行发微信消息）";
                    last.text = last.text + "\n" + tagHint;
                }
            }

            // 自查：把这次真正发出去的结构打出来（只看长度，不落内容）
            StringBuilder dbg = new StringBuilder();
            for (int i = 0; i < turns.Count; i++)
                dbg.Append(turns[i].role).Append('(').Append(turns[i].text.Length).Append(") ");
            Logger.LogInfo("[PROMPT] system=" + sys.Length + " 条数=" + turns.Count + " | " + dbg);

            // 发起请求前锁定当前扮演视角、私聊文件路径、镜像方向与记忆桶：
            // 即使等 AI 思考回复期间玩家切换了绑定市民，回复仍精准落回原对话，绝不串进新市民的聊天和记忆！
            string originSelfKey = HasBoundSelf ? (meBoundKey ?? "") : "";
            string originChatPath = ChatPath(who);
            string originNamePath = ChatNamePath(who);
            bool originFlip = ChatIsMirrored(who);
            string originMemScope = MemScopeKeyOf(who);

            string reply = null;
            string err = null;
            lastLlmThought = "";
            yield return LlmCall(sys, turns,
                cfgMaxTokens != null ? cfgMaxTokens.Value : 300,
                cfgTemp != null ? cfgTemp.Value : 1f,
                delegate (string s) { reply = s; },
                delegate (string e) { err = e; });
            string gotThought = (cfgThinkMode != null && cfgThinkMode.Value >= 1) ? lastLlmThought : "";

            if (err != null)
            {
                sending = false;
                pendingFor = null;
                chatErr = err;
                yield break;
            }
            if (string.IsNullOrEmpty(reply))
            {
                sending = false;
                pendingFor = null;
                chatErr = "模型没有返回内容";
                yield break;
            }

            Logger.LogInfo("[CHAT] reply arrived · " + (reply == null ? 0 : reply.Length) + " chars · open="
                + PhoneOpenNow + " page=" + page);

            // 解析并剥离隐藏约见指令 [约见:时间:地点]（到点或立刻让市民前往玩家家/咖啡馆/公园等）
            MeetupExtractAndSchedule(who, ref reply);

            // 真人不是一口气发一大段：把回复拆成 1~3 条，并自动把夹在文字里的 [表情:xxx] / [红包:...] 拆成独立气泡
            List<string> rawParts = SplitBubbles(reply);
            List<string> parts = new List<string>();
            for (int i = 0; i < rawParts.Count; i++)
                parts.AddRange(ExpandAiMediaTokens(rawParts[i], false));
            for (int i = 0; i < parts.Count; i++)
            {
                // 打字时间：按字数估，0.6~2.2 秒，第一条稍快
                float wait = Mathf.Clamp(0.35f + parts[i].Length * 0.07f, 0.5f, 2.2f);
                if (i == 0) wait *= 0.6f;
                float t0 = Time.unscaledTime;
                while (Time.unscaledTime - t0 < wait) yield return null;

                ChatMsg m = new ChatMsg();
                m.mine = false;
                string voiceAutoLine = "";
                string pTrim = (parts[i] ?? "").Trim();
                if ((pTrim.StartsWith("[语音:") || pTrim.StartsWith("[语音：") || pTrim.StartsWith("【语音:") || pTrim.StartsWith("【语音："))
                    && (pTrim.EndsWith("]") || pTrim.EndsWith("】")) && pTrim.Length > 5)
                {
                    voiceAutoLine = pTrim.Substring(4, pTrim.Length - 5).Trim();
                    m.text = VoiceReady() ? EncodeVoiceMsg("__GEN__", 0, voiceAutoLine) : WxCleanEmoji(voiceAutoLine);
                }
                else if (IsRedPacket(parts[i]) || IsSticker(parts[i]) || IsChatImage(parts[i]))
                    m.text = parts[i];
                else
                    m.text = WxCleanEmoji(parts[i]);
                // 比对发起时的扮演市民 + 当前聊天对象：中途切人绝不串台！
                string curSelfKey = HasBoundSelf ? (meBoundKey ?? "") : "";
                bool sameSelf = string.Equals(originSelfKey, curSelfKey, StringComparison.OrdinalIgnoreCase);
                bool sameChat = sameSelf && chatWith != null && FileKeyOf(chatWith) == FileKeyOf(who);
                if (sameChat)
                {
                    chat.Add(m);
                    if (i == 0 && !string.IsNullOrEmpty(gotThought))
                        SetChatThought(whoKey, chat.Count - 1, gotThought);
                    scrollBottom = true;
                    SaveChat();
                    if (!string.IsNullOrEmpty(voiceAutoLine) && VoiceReady())
                        VoiceTriggerForMsg(who, m, voiceAutoLine);
                    // 已经离开聊天页（或手机收了）才需要提醒；正看着就不打红点
                    if (!(PhoneOpenNow && page == 2)) WxUnreadAdd(who);
                }
                else if (sameSelf)
                {
                    // 还在原市民视角、但切到别人聊天了：精准写回原文件并挂未读红点
                    if (!string.IsNullOrEmpty(voiceAutoLine)) m.text = WxCleanEmoji(voiceAutoLine);
                    AppendChatFileAt(originChatPath, originNamePath, originFlip, m);
                    WxUnreadAdd(who);
                }
                else
                {
                    // 等回复期间切换了扮演市民：精准写回原发起市民的私聊文件，绝不污染当前市民的会话与红点
                    if (!string.IsNullOrEmpty(voiceAutoLine)) m.text = WxCleanEmoji(voiceAutoLine);
                    AppendChatFileAt(originChatPath, originNamePath, originFlip, m);
                    // 若刚好切到了对方本人且正看着与原发起人的镜像私聊，实时刷新即可看到消息落地
                    if (chatWith != null && string.Equals(ChatPath(chatWith), originChatPath, StringComparison.OrdinalIgnoreCase))
                    {
                        LoadChat(chatWith);
                        scrollBottom = true;
                    }
                    wxConvNext = 0f;
                }
            }

            sending = false;
            pendingFor = null;
            string endSelfKey = HasBoundSelf ? (meBoundKey ?? "") : "";
            if (string.Equals(originSelfKey, endSelfKey, StringComparison.OrdinalIgnoreCase))
            {
                try { AutoSettleMyRedPackets(who, reply); } catch { }
            }
            Logger.LogInfo("[CHAT] posted · " + parts.Count + " bubbles · page=" + page);

            // 回复已经全部落下来了，再让它在后台把这一轮记下来（使用发起时锁定的记忆桶，绝不写串）
            if (MemOn)
            {
                try { StartCoroutine(MemAbsorb(who, originMemScope, topic, reply)); }
                catch (Exception e) { Logger.LogWarning("[MEM] absorb start: " + e.Message); }
            }
        }

        // 把一段回复切成几条像人发出来的消息：
        // 先按换行，再按句末标点拆（真人很少一条消息塞三句话）；太短的句子并回去，最多 4 条。
        private static List<string> SplitBubbles(string raw)
        {
            List<string> parts = new List<string>();
            if (string.IsNullOrEmpty(raw)) return parts;

            string[] lines = raw.Replace("\r", "").Split(new char[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0) continue;
                line = line.TrimStart('-', '•', '·', ' ', '"', '“');
                if (line.Length == 0) continue;

                // [红包:金额:留言] 或 [表情:名字] 整行保留，绝不按内部叹号/问号切碎
                if ((line.StartsWith("[") || line.StartsWith("【")) && (line.EndsWith("]") || line.EndsWith("】")))
                {
                    parts.Add(line);
                    continue;
                }

                // 一句一句切，句末标点跟着前一句
                int start = 0;
                for (int k = 0; k < line.Length; k++)
                {
                    char ch = line[k];
                    bool end = (ch == '。' || ch == '！' || ch == '？' || ch == '…'
                                || ch == '!' || ch == '?');
                    if (end)
                    {
                        // 连续标点（？！ / ……）算一个结尾
                        while (k + 1 < line.Length &&
                               (line[k + 1] == '。' || line[k + 1] == '！' || line[k + 1] == '？'
                                || line[k + 1] == '!' || line[k + 1] == '?'
                                || line[k + 1] == '…' || line[k + 1] == '」' || line[k + 1] == '”'))
                            k++;
                        string seg = line.Substring(start, k - start + 1).Trim();
                        if (seg.Length > 0) AddPart(parts, seg);
                        start = k + 1;
                    }
                }
                if (start < line.Length)
                {
                    string tail = line.Substring(start).Trim();
                    if (tail.Length > 0) AddPart(parts, tail);
                }
            }

            if (parts.Count == 0) return parts;
            // 超过 5 条再往回合并（合并两段时，前段末尾没标点就补一个逗号，绝不粘成一长串无标点！）
            while (parts.Count > 5)
            {
                int n = parts.Count;
                // 不把 [红包:...] / [表情:...] 粘进文字里
                if (IsBracketCmd(parts[n - 1]))
                {
                    if (n >= 3)
                    {
                        parts[n - 3] = JoinWithPause(parts[n - 3], parts[n - 2]);
                        parts.RemoveAt(n - 2);
                    }
                    else break;
                }
                else
                {
                    parts[n - 2] = JoinWithPause(parts[n - 2], parts[n - 1]);
                    parts.RemoveAt(n - 1);
                }
            }
            return parts;
        }

        private static bool IsBracketCmd(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            return (s.StartsWith("[") || s.StartsWith("【")) && (s.EndsWith("]") || s.EndsWith("】"));
        }

        private static bool IsPurePuncBubble(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (ch != '…' && ch != '.' && ch != '？' && ch != '?' && ch != '！' && ch != '!' && ch != '。' && ch != '~' && ch != '～' && ch != ' ')
                    return false;
            }
            return true;
        }

        private static string JoinWithPause(string a, string b)
        {
            if (string.IsNullOrEmpty(a)) return b;
            if (string.IsNullOrEmpty(b)) return a;
            char last = a[a.Length - 1];
            char firstB = b[0];
            bool hasPunc = (last == '，' || last == '。' || last == '！' || last == '？' || last == '…'
                         || last == ',' || last == '.' || last == '!' || last == '?' || last == '；' || last == '：');
            bool bStartsPunc = (firstB == '…' || firstB == '.' || firstB == '，' || firstB == '。' || firstB == '！'
                             || firstB == '？' || firstB == '!' || firstB == '?' || firstB == '~' || firstB == '～');
            return (hasPunc || bStartsPunc) ? (a + b) : (a + "，" + b);
        }

        // 太短的碎片并到上一条时，前段没标点自动补逗号；但单独的「……」「？」「！？」保留独立气泡，绝不硬塞成「我还在练琴呢，……」
        private static void AddPart(List<string> parts, string seg)
        {
            if (seg.Length == 0) return;
            if (parts.Count > 0 && seg.Length <= 4 && !IsPurePuncBubble(seg) && !IsPurePuncBubble(parts[parts.Count - 1]) && !IsBracketCmd(parts[parts.Count - 1]))
            {
                int last = parts.Count - 1;
                parts[last] = JoinWithPause(parts[last], seg);
                return;
            }
            // 单条过长再硬切，保证气泡不撑满整屏
            if (seg.Length > 60)
            {
                for (int i = 0; i < seg.Length; i += 60)
                    parts.Add(seg.Substring(i, Mathf.Min(60, seg.Length - i)));
                return;
            }
            parts.Add(seg);
        }

        // ================= 通用一次调用（群聊/朋友圈用） =================
        private IEnumerator LlmAsk(string sys, string user, int maxTokens, float temp, Action<string> ok, Action<string> fail)
        {
            List<LlmTurn> turns = new List<LlmTurn>();
            LlmTurn t = new LlmTurn();
            t.role = "user";
            t.text = user;
            turns.Add(t);
            yield return LlmCall(sys, turns, maxTokens, temp, ok, fail);
        }

        // 记忆专用：单聊记忆抽取 / 概括 / 群记忆走副 API（没配就自动退回主 API）
        private IEnumerator LlmAskSub(string sys, string user, int maxTokens, float temp,
            Action<string> ok, Action<string> fail)
        {
            List<LlmTurn> turns = new List<LlmTurn>();
            LlmTurn t = new LlmTurn();
            t.role = "user";
            t.text = user;
            turns.Add(t);
            yield return LlmCallSub(sys, turns, maxTokens, temp, ok, fail);
        }

        // 给多人剧本用的极简角色卡
        private string ShortCard(AssetCharacter c)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("· ").Append(NameOf(c));
            try
            {
                AssetCharacterData d = c.Data;
                if (d != null)
                {
                    sb.Append("，").Append(Mathf.RoundToInt(d.Age)).Append(" 岁");
                    if (UseOfficialTraits(c))
                    {
                        string t = TraitNamesWithDesc(d);
                        if (t.Length > 0) sb.Append("，官方特质：").Append(t);
                    }
                    string me = MainEmotionName(c);
                    if (me.Length > 0) sb.Append("，情绪：").Append(me);
                    string e = EffectNames(d);
                    if (e.Length > 0) sb.Append("，现在：").Append(e);
                }
            }
            catch { }
            string act = CurrentActivity(c);
            if (act.Length > 0) sb.Append("，正在：").Append(act);
            string p = PersonaOf(c);
            if (p.Length > 0)
            {
                // 完整保留玩家编写的人设与示例对话，不再 160 字截断
                sb.Append("。设定：").Append(p.Replace("\r", " ").Replace("\n", " "));
            }
            sb.Append('\n');
            return sb.ToString();
        }

        // ================= 绘制 =================
        private bool chatDarkBuilt = false;
        private int chatSkinBuilt = -1;

        private void BuildChatStyles()
        {
            // 切日夜主题或皮肤后必须重建：sBubbleMineTxt / sBubbleOtherTxt 把文字色烘进了样式里
            if (sBubble != null && chatDarkBuilt == darkMode && chatSkinBuilt == uiSkin) return;
            chatDarkBuilt = darkMode;
            chatSkinBuilt = uiSkin;
            sInput = MakeStyle(14, th.Text, FontStyle.Normal, TextClipping.Clip);   // Overflow 会让长文字画到「发送」按钮上
            sInput.alignment = TextAnchor.MiddleLeft;
            sInput.wordWrap = false;
            sBubbleCalc = MakeStyle(14, th.Text, FontStyle.Normal, TextClipping.Overflow);
            sBubble = MakeStyle(14, th.Text, FontStyle.Normal, TextClipping.Clip);
            sBubble.wordWrap = true;
            Color mineTxC = (uiSkin == 5 && darkMode) ? WxInk : WxOnAcc;
            sBubbleMineTxt = MakeStyle(14, mineTxC, FontStyle.Normal, TextClipping.Clip);
            sBubbleMineTxt.wordWrap = true;
            sBubbleMineTxt.alignment = TextAnchor.MiddleLeft;
            sBubbleOtherTxt = MakeStyle(14, th.Text, FontStyle.Normal, TextClipping.Clip);
            sBubbleOtherTxt.wordWrap = true;
            sBubbleOtherTxt.alignment = TextAnchor.MiddleLeft;
        }

        // ================= 联系人备注名（独立存 remarks.json，零改动既有存档） & 私聊气泡微信头像开关 =================
        private Dictionary<string, string> remarkMap = null;
        private BepInEx.Configuration.ConfigEntry<bool> cfgChatBubbleAvatar;
        private bool detailRemarkEditing = false;
        private bool detailRemarkNeedFocus = false;
        private string detailRemarkKey = "";
        private string detailRemarkBuf = "";

        private bool ChatBubbleAvatarOn
        {
            get
            {
                if (cfgChatBubbleAvatar == null)
                    cfgChatBubbleAvatar = Config.Bind("UI", "ChatBubbleAvatar", true,
                        "私聊消息气泡两侧显示微信同款圆头像");
                return cfgChatBubbleAvatar.Value;
            }
        }

        private string RemarkPath()
        {
            return System.IO.Path.Combine(DataRoot, "remarks.json");
        }

        private void EnsureRemarksLoaded()
        {
            if (remarkMap != null) return;
            remarkMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string p = RemarkPath();
                if (!System.IO.File.Exists(p)) return;
                JObject o = JObject.Parse(System.IO.File.ReadAllText(p, Encoding.UTF8));
                foreach (JProperty pr in o.Properties())
                {
                    string v = pr.Value != null ? pr.Value.ToString().Trim() : "";
                    if (!string.IsNullOrEmpty(v)) remarkMap[pr.Name] = v;
                }
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] load remarks: " + e.Message); }
        }

        private string RemarkOf(AssetCharacter c)
        {
            if (c == null) return "";
            EnsureRemarksLoaded();
            string v;
            return remarkMap.TryGetValue(FileKeyOf(c), out v) ? (v ?? "") : "";
        }

        private void SetRemark(AssetCharacter c, string remark)
        {
            if (c == null) return;
            EnsureRemarksLoaded();
            string k = FileKeyOf(c);
            string v = (remark ?? "").Trim();
            if (string.IsNullOrEmpty(v)) remarkMap.Remove(k);
            else remarkMap[k] = v;
            try
            {
                JObject o = new JObject();
                foreach (KeyValuePair<string, string> kv in remarkMap)
                    if (!string.IsNullOrEmpty(kv.Value)) o[kv.Key] = kv.Value;
                WriteJsonAtomic(RemarkPath(), o.ToString());
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] save remarks: " + e.Message); }
        }

        // UI 展示专用名：有备注名优先显示备注，否则显示游戏本名（底层 AI 提示词与存档键继续用 NameOf 绝不串台）
        private string DisplayNameOf(AssetCharacter c)
        {
            if (c == null) return "";
            string rm = RemarkOf(c);
            return !string.IsNullOrEmpty(rm) ? rm : NameOf(c);
        }

        private void DrawChat(float top)
        {
            if (!string.IsNullOrEmpty(photoConfirmPath) && !photoConfirmIsGroup)
            {
                DrawPhotoSendConfirmPage(top, false);
                return;
            }
            if (rpModalOpen && !rpModalIsGroup)
            {
                DrawRedPacketOpenModal(top, false);
                return;
            }
            BuildChatStyles();
            if (chatWith != null && WxUnreadOf(chatWith) > 0) WxUnreadClear(chatWith);
            BuildAppUi();

            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;

            // 顶部：返回（圆形钮单独一块点击区）+ 头像 + 对象名 + 实时状态小字
            WxBackBtn(new Rect(px, top + 2f, 26f, 26f));
            Rect backHit = new Rect(px - 7f, top - 5f, 44f, 44f);
            if (chatWith != null)
            {
                Rect avTop = new Rect(px + 34f, top + 1f, 28f, 28f);
                if (uiSkin >= 1)
                {
                    WxAvatarCircle(avTop, chatWith, WxBg);
                    if (!IsCharDead(chatWith))
                        ApFill(new Rect(avTop.x + 20f, avTop.y + 20f, 8f, 8f), 4f, new Color(0.18f, 0.78f, 0.52f, 1f));
                }
                else
                {
                    DrawAvatar(avTop, chatWith);
                }
                GUI.Label(new Rect(px + 68f, top - 1f, pw - 124f, 18f), DisplayNameOf(chatWith), sName);
                string subAct = CurrentActivity(chatWith);
                if (string.IsNullOrEmpty(subAct)) subAct = "待机中";
                GUI.Label(new Rect(px + 68f, top + 16f, pw - 124f, 15f), subAct, apHint);

                // 记忆入口：进去能看 ta 记住了什么，记错了能删
                Rect mbr = new Rect(px + pw - 30f, top + 2f, 26f, 26f);
                Color cOld2 = GUI.color;
                GUI.color = WxFloat;
                if (apDot != null) GUI.DrawTexture(mbr, apDot);
                GUI.color = cOld2;
                IcDraw(new Rect(mbr.x + 6f, mbr.y + 6f, 14f, 14f), "book-user", WxAcc);
                if (GUI.Button(new Rect(mbr.x - 7f, mbr.y - 7f, 40f, 40f), GUIContent.none, GUIStyle.none))
                {
                    memFrom = 2;
                    OpenMemoryPage();
                }
            }
            else
            {
                GUI.Label(new Rect(px + 34f, top + 3f, pw - 40f, 22f), "聊天", sBody);
            }
            if (GUI.Button(backHit, GUIContent.none, GUIStyle.none)) page = chatFrom;

            bool hasTextPre = input != null && input.Trim().Length > 0;
            bool showSendPre = hasTextPre || (!hasTextPre && CanTriggerReply);
            float rightWPre = showSendPre ? 96f : 74f;
            float inputH = ApCalcAutoInputH(input, pw - rightWPre - 26f, 42f, 112f);
            float drawerH = ChatDrawerHeight();
            float drawerExtra = drawerH > 0f ? (drawerH + 8f) : 0f;
            float rpExtra = rpSheetOpen ? 212f : 0f;
            bool waitingWake = chatWith != null && !sending && sleepPendingKeys.Contains(FileKeyOf(chatWith));
            bool showWakeBar = waitingWake && !rpSheetOpen && chatDrawer == 0;
            bool showHintBar = !showWakeBar && !rpSheetOpen && chatDrawer == 0
                && ((!string.IsNullOrEmpty(chatErr))
                    || (!sending && input != null && input.Trim().Length == 0 && CanTriggerReply));
            float barExtra = showWakeBar ? 34f : (showHintBar ? 24f : 0f);
            float areaTop = top + 36f;
            MeetupTask pendingMeetup = MeetupFindPendingFor(chatWith);
            if (pendingMeetup != null)
            {
                Rect mBar = new Rect(px, areaTop + 2f, pw, 24f);
                ApFill(mBar, 12f, new Color(WxAcc.r, WxAcc.g, WxAcc.b, darkMode ? 0.18f : 0.10f));
                GUI.Label(new Rect(mBar.x + 10f, mBar.y, mBar.width - 62f, mBar.height),
                    "约见 " + pendingMeetup.timeLabel + " · " + pendingMeetup.placeLabel,
                    St(11, WxAcc, TextAnchor.MiddleLeft, true));
                Rect cBtn = new Rect(mBar.xMax - 48f, mBar.y + 3f, 42f, 18f);
                ApFill(cBtn, 9f, darkMode ? new Color(1f, 1f, 1f, 0.12f) : new Color(0f, 0f, 0f, 0.06f));
                GUI.Label(cBtn, "取消", St(10, WxSub, TextAnchor.MiddleCenter, false));
                if (GUI.Button(cBtn, GUIContent.none, GUIStyle.none))
                    MeetupCancelTask(pendingMeetup.id);
                areaTop += 28f;
            }
            float areaH = H - (areaTop - PanelRect.y) - inputH - drawerExtra - rpExtra - barExtra - 24f;
            if (areaH < 80f) areaH = 80f;

            bool showAv = ChatBubbleAvatarOn;
            float avSz = showAv ? 30f : 0f;
            float avOff = showAv ? 36f : 0f;
            float maxBubbleW = showAv ? Mathf.Min(pw * 0.70f, pw - 8f - avOff - 22f) : (pw * 0.76f);
            // 「正在输入…」只画在等回复的那个人的窗口里，切到别人不该看到它
            bool typing = sending && pendingFor != null && chatWith != null
                          && FileKeyOf(pendingFor) == FileKeyOf(chatWith);

            string curChatKey = chatWith != null ? FileKeyOf(chatWith) : "";
            GUIStyle thStyle = St(11, WxSub, TextAnchor.UpperLeft, false);
            thStyle.wordWrap = true;
            float thCardW = pw - 16f - avOff;

            float contentH = 10f;
            for (int i = 0; i < chat.Count; i++)
            {
                if (i > 0) contentH += (chat[i - 1].mine == chat[i].mine) ? 4f : 10f;
                if (!chat[i].mine)
                {
                    string thTxt = GetChatThought(curChatKey, i);
                    if (!string.IsNullOrEmpty(thTxt))
                    {
                        contentH += 24f;
                        if (chatThoughtExpanded.Contains(curChatKey + "_" + i))
                            contentH += Mathf.Max(24f, thStyle.CalcHeight(new GUIContent(thTxt), thCardW - 20f) + 14f) + 6f;
                    }
                }
                bool isVoiceH = IsVoiceMsg(chat[i].text);
                if (isVoiceH)
                {
                    contentH += VoiceBubbleSize(chat[i].text, maxBubbleW).y + 20f;
                    if (voiceExpandedIdx.Contains(i))
                    {
                        string vf, vtr; int vsec;
                        if (ParseVoiceMsg(chat[i].text, out vf, out vsec, out vtr) && !string.IsNullOrEmpty(vtr))
                            contentH += Mathf.Max(22f, thStyle.CalcHeight(new GUIContent(vtr), maxBubbleW - 18f) + 12f) + 4f;
                    }
                }
                else
                {
                    Vector2 msz = MediaBubbleSize(chat[i]);
                    if (msz.y > 0f) contentH += msz.y;
                    else contentH += BubbleHeight(chat[i].text, BubbleWidth(chat[i].text, maxBubbleW));
                }
                if (ShowChatInlineActions(i, typing)) contentH += INLINE_ACT_H;
            }
            contentH += 10f;
            if (typing) contentH += 26f;
            if (contentH < areaH) contentH = areaH;

            if (scrollBottom)
            {
                chatScroll.y = contentH - areaH;
                scrollBottom = false;
            }

            Rect view = new Rect(px, areaTop, pw, areaH);
            Rect canvas = new Rect(0f, 0f, pw - 8f, contentH);
            chatScroll = DragScroll("chat", view, chatScroll, contentH);
            chatScroll = GUI.BeginScrollView(view, chatScroll, canvas, false, false, GUIStyle.none, GUIStyle.none);

            float y = 10f;
            for (int i = 0; i < chat.Count; i++)
            {
                if (i > 0) y += (chat[i - 1].mine == chat[i].mine) ? 4f : 10f;
                if (!chat[i].mine)
                {
                    string thTxt = GetChatThought(curChatKey, i);
                    if (!string.IsNullOrEmpty(thTxt))
                    {
                        string expKey = curChatKey + "_" + i;
                        bool exp = chatThoughtExpanded.Contains(expKey);
                        Rect pillR = new Rect(avOff, y, 96f, 20f);
                        ApFill(pillR, 10f, darkMode ? new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.16f) : new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.10f));
                        GUI.Label(pillR, exp ? "思考过程 ▴" : "思考过程 ▾", St(10, WxAcc, TextAnchor.MiddleCenter, true));
                        if (GUI.Button(pillR, GUIContent.none, GUIStyle.none))
                        {
                            if (exp) chatThoughtExpanded.Remove(expKey);
                            else chatThoughtExpanded.Add(expKey);
                        }
                        y += 24f;
                        if (exp)
                        {
                            float thH = Mathf.Max(24f, thStyle.CalcHeight(new GUIContent(thTxt), thCardW - 20f) + 14f);
                            Rect thR = new Rect(avOff, y, thCardW, thH);
                            ApFill(thR, 10f, darkMode ? new Color(1f, 1f, 1f, 0.06f) : new Color(0f, 0f, 0f, 0.04f));
                            GUI.Label(new Rect(thR.x + 10f, thR.y + 7f, thR.width - 20f, thR.height - 14f), thTxt, thStyle);
                            y += thH + 6f;
                        }
                    }
                }
                bool isRp = IsRedPacket(chat[i].text);
                bool isStk = !isRp && IsSticker(chat[i].text);
                bool isImg = !isRp && !isStk && IsChatImage(chat[i].text);
                bool isVoice = !isRp && !isStk && !isImg && IsVoiceMsg(chat[i].text);
                Vector2 msz = isVoice ? VoiceBubbleSize(chat[i].text, maxBubbleW)
                    : ((isRp || isStk || isImg) ? MediaBubbleSize(chat[i]) : Vector2.zero);
                float bw = msz.x > 0f ? msz.x : BubbleWidth(chat[i].text, maxBubbleW);
                float bh = msz.y > 0f ? msz.y : BubbleHeight(chat[i].text, bw);
                float x = chat[i].mine ? (pw - 8f - avOff - bw) : avOff;
                if (showAv)
                {
                    Rect msgAvR = chat[i].mine
                        ? new Rect(pw - 8f - avSz, y + 1f, avSz, avSz)
                        : new Rect(0f, y + 1f, avSz, avSz);
                    if (chat[i].mine)
                        DrawWxAvatar(msgAvR, GetBoundSelfChar(), MeName);
                    else if (chatWith != null)
                    {
                        if (uiSkin >= 1) WxAvatarCircle(msgAvR, chatWith, WxBg);
                        else DrawAvatar(msgAvR, chatWith);
                    }
                }
                Rect bubbleR = new Rect(x, y, bw, bh);
                if (isRp) DrawRedPacketBubble(bubbleR, chat[i]);
                else if (isStk) DrawStickerBubble(bubbleR, chat[i]);
                else if (isImg) DrawChatImageBubble(bubbleR, chat[i]);
                else if (isVoice) DrawVoiceBubble(bubbleR, chat[i]);
                else DrawBubble(bubbleR, chat[i]);
                // 点语音条直接播放/暂停；点未领取的对方红包直接入账；点其他气泡展开/收起行内操作条
                if (GUI.Button(bubbleR, GUIContent.none, GUIStyle.none))
                {
                    if (isVoice)
                    {
                        string vf, vtr; int vsec;
                        if (ParseVoiceMsg(chat[i].text, out vf, out vsec, out vtr))
                        {
                            if (vf == "__ERR__")
                            {
                                if (voiceExpandedIdx.Contains(i)) voiceExpandedIdx.Remove(i);
                                else voiceExpandedIdx.Add(i);
                            }
                            else if (vf != "__GEN__" && !string.IsNullOrEmpty(vf))
                            {
                                VoicePlayFile(System.IO.Path.Combine(VoiceMsgDir(), vf));
                            }
                        }
                    }
                    else if (!isRp || !TryClickRedPacket(i))
                        msgMenu = (msgMenu == i) ? -1 : i;
                }
                y += bh;

                if (isVoice)
                {
                    string vf, vtr; int vsec;
                    ParseVoiceMsg(chat[i].text, out vf, out vsec, out vtr);
                    bool vExp = voiceExpandedIdx.Contains(i);
                    float pillX = chat[i].mine ? (pw - 8f - avOff - 54f) : (avOff + 2f);
                    Rect trPill = new Rect(pillX, y + 2f, 52f, 16f);
                    ApFill(trPill, 8f, darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.05f));
                    GUI.Label(trPill, vExp ? "收起字" : "转文字", St(9, WxSub, TextAnchor.MiddleCenter, false));
                    if (GUI.Button(trPill, GUIContent.none, GUIStyle.none))
                    {
                        if (vExp) voiceExpandedIdx.Remove(i);
                        else voiceExpandedIdx.Add(i);
                    }
                    if (vf == "__ERR__" && !string.IsNullOrEmpty(vtr) && VoiceReady())
                    {
                        AssetCharacter vActor = chat[i].mine ? GetBoundSelfChar() : chatWith;
                        if (vActor != null)
                        {
                            float retryX = chat[i].mine ? (trPill.x - 24f) : (trPill.xMax + 4f);
                            Rect retryBtn = new Rect(retryX, trPill.y - 3f, 22f, 22f);
                            bool rHov = retryBtn.Contains(Event.current.mousePosition);
                            if (rHov) ApFill(retryBtn, 11f, darkMode ? new Color(1f, 1f, 1f, 0.10f) : new Color(0f, 0f, 0f, 0.06f));
                            IcDraw(new Rect(retryBtn.x + 5f, retryBtn.y + 5f, 12f, 12f), "refresh-cw", rHov ? WxInk : WxSub);
                            if (GUI.Button(retryBtn, GUIContent.none, GUIStyle.none))
                            {
                                chat[i].text = EncodeVoiceMsg("__GEN__", 0, vtr);
                                SaveChat();
                                VoiceTriggerForMsg(vActor, chat[i], vtr);
                            }
                        }
                    }
                    y += 20f;
                    if (vExp && !string.IsNullOrEmpty(vtr))
                    {
                        float trH = Mathf.Max(22f, thStyle.CalcHeight(new GUIContent(vtr), maxBubbleW - 18f) + 12f);
                        float trX = chat[i].mine ? (pw - 8f - avOff - maxBubbleW) : avOff;
                        Rect trCard = new Rect(trX, y, maxBubbleW, trH);
                        ApFill(trCard, 8f, darkMode ? new Color(1f, 1f, 1f, 0.06f) : new Color(0f, 0f, 0f, 0.04f));
                        GUI.Label(new Rect(trCard.x + 9f, trCard.y + 6f, trCard.width - 18f, trCard.height - 12f), vtr, thStyle);
                        y += trH + 4f;
                    }
                }

                if (ShowChatInlineActions(i, typing))
                {
                    bool canRoll = !chat[i].mine && i == chat.Count - 1 && !sending;
                    bool canCopy = !isRp && !isStk && !isImg && !isVoice && !string.IsNullOrEmpty(chat[i].text);
                    float anchorX = chat[i].mine ? (pw - 8f - avOff) : (avOff + 2f);
                    int act = DrawInlineMsgActions(anchorX, y + 2f, chat[i].mine, canRoll, canCopy,
                        "c_" + i, chat[i].text);
                    // 开启语音条后，在 AI 文字气泡的操作条右侧提供一键「转语音」按钮
                    if (!chat[i].mine && canCopy && VoiceReady())
                    {
                        float vx = anchorX + (canRoll ? 86f : 60f);
                        Rect vr = new Rect(vx, y + 6f, 46f, 18f);
                        ApFill(vr, 9f, new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.16f));
                        GUI.Label(vr, "转语音", St(9, WxAcc, TextAnchor.MiddleCenter, true));
                        if (GUI.Button(vr, GUIContent.none, GUIStyle.none))
                        {
                            VoiceConvertChatMsg(i);
                            msgMenu = -1;
                        }
                    }
                    y += INLINE_ACT_H;
                    if (act == 1) { RegenerateLast(); break; }
                    if (act == 3) { DeleteMsg(i); break; }
                }
            }
            if (typing) GUI.Label(new Rect(0f, y + 6f, 160f, 20f), "正在输入…", sNumLbl);
            GUI.EndScrollView();

            // 空状态
            if (chat.Count == 0 && !typing)
            {
                GUI.Label(new Rect(px, areaTop + 20f, pw, 20f), "说点什么吧", sSub);
                GUI.Label(new Rect(px, areaTop + 42f, pw, 40f), "ta 会按性格、情绪和此刻在做的事回你", sNumLbl);
            }

            // 微信风格输入区：[ 宽输入框 ]  [ ☺ ]  [ + / 发送 ]（已故市民仅保留历史记录回看，不再显示输入框）
            float iy = PanelRect.y + H - inputH - drawerExtra - 14f;
            if (chatWith != null && IsCharDead(chatWith))
            {
                Rect deadBar = new Rect(px, PanelRect.y + H - 48f, pw, 34f);
                ApFill(deadBar, 17f, darkMode ? new Color(1f, 1f, 1f, 0.06f) : new Color(0f, 0f, 0f, 0.04f));
                GUI.Label(deadBar, "对方已故，无法发送消息", St(11, WxDim, TextAnchor.MiddleCenter, false));
                return;
            }
            DrawChatRedPacketSheet(px, pw, iy);
            if (showWakeBar)
            {
                Rect sbR = new Rect(px, iy - 30f, pw, 24f);
                ApFill(sbR, 12f, darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.05f));
                GUI.Label(new Rect(sbR.x + 10f, sbR.y, sbR.width - 74f, sbR.height),
                    "对方正在睡觉，醒来后会自动回复…", St(11, WxSub, TextAnchor.MiddleLeft, false));
                Rect wkR = new Rect(sbR.xMax - 60f, sbR.y + 2f, 54f, 20f);
                ApFill(wkR, 10f, new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.18f));
                GUI.Label(wkR, "叫醒 ta", St(10, WxAcc, TextAnchor.MiddleCenter, true));
                if (GUI.Button(wkR, GUIContent.none, GUIStyle.none))
                {
                    sleepPendingKeys.Remove(FileKeyOf(chatWith));
                    sending = true;
                    pendingFor = chatWith;
                    StartCoroutine(PostChat(chatWith));
                }
            }
            else if (!sending && !rpSheetOpen && chatDrawer == 0 && string.IsNullOrEmpty(chatErr)
                && input != null && input.Trim().Length == 0 && CanTriggerReply)
            {
                GUI.Label(new Rect(px, iy - 22f, pw - 70f, 18f),
                          "ta 还没回 · 点右下角让它说", sNumLbl);
            }

            bool hasText = input != null && input.Trim().Length > 0;
            bool asReply = !hasText && CanTriggerReply;
            bool showSend = hasText || asReply;
            float rightW = showSend ? 96f : 74f;   // 表情按钮 32 + 间距 6 + (发送 52 或 + 32)
            Rect inR = new Rect(px, iy, pw - rightW, inputH);
            bool chatEnter;
            ApDrawAutoInput(inR, "chatin", ref input, "发消息…", 2000, 42f, true, out chatEnter);
            bool inFocus = GUI.GetNameOfFocusedControl() == "chatin";
            if (inFocus && Event.current.type == EventType.MouseDown && inR.Contains(Event.current.mousePosition))
            { chatDrawer = 0; rpSheetOpen = false; }

            // 按钮 1：纯几何 SDF 笑脸图标（贴底对齐，随多行框向上长高时稳居右下角）
            float btnY = iy + inputH - 37f;
            Rect stkBtn = new Rect(inR.xMax + 6f, btnY, 32f, 32f);
            ApFill(stkBtn, 16f, chatDrawer == 1 ? WxAcc : WxCardBg2());
            DrawSmileyButtonIcon(stkBtn, chatDrawer == 1 ? WxOnAcc : WxInk);
            if (GUI.Button(stkBtn, GUIContent.none, GUIStyle.none))
            {
                rpSheetOpen = false;
                msgMenu = -1;
                chatDrawer = (chatDrawer == 1) ? 0 : 1;
                if (chatDrawer == 1) { StickersEnsureScanned(true); scrollBottom = true; }
            }

            // 按钮 2：有字/待回复时变「发送」，空输入时为微信「+」更多抽屉
            if (showSend)
            {
                Rect sendR = new Rect(stkBtn.xMax + 6f, btnY, 52f, 32f);
                bool canPress = !sending;
                ApFill(sendR, 16f, new Color(WxAcc.r, WxAcc.g, WxAcc.b, canPress ? 0.96f : 0.28f));
                if (asReply)
                {
                    IcDraw(new Rect(sendR.x + (sendR.width - 17f) * 0.5f, sendR.y + (sendR.height - 17f) * 0.5f, 17f, 17f),
                           "send", WxOnAcc);
                }
                else GUI.Label(sendR, "发送", sOnAccent);
                if (GUI.Button(sendR, GUIContent.none, GUIStyle.none))
                {
                    chatDrawer = 0; rpSheetOpen = false;
                    if (asReply) TriggerReply();
                    else SendChat();
                }
            }
            else
            {
                Rect plusR = new Rect(stkBtn.xMax + 6f, btnY, 32f, 32f);
                ApFill(plusR, 16f, chatDrawer == 2 ? WxAcc : WxCardBg2());
                IcDraw(new Rect(plusR.x + 8f, plusR.y + 8f, 16f, 16f), "plus", chatDrawer == 2 ? WxOnAcc : WxInk);
                if (GUI.Button(plusR, GUIContent.none, GUIStyle.none))
                {
                    rpSheetOpen = false;
                    msgMenu = -1;
                    chatDrawer = (chatDrawer == 2) ? 0 : 2;
                    if (chatDrawer == 2) scrollBottom = true;
                }
            }

            if (chatDrawer != 0)
                DrawChatBottomDrawer(px, pw, iy + inputH + 8f);

            if (chatEnter)
            {
                chatDrawer = 0; rpSheetOpen = false;
                if (hasText) SendChat();
                else if (asReply) TriggerReply();
                Event.current.Use();
            }

            if (!string.IsNullOrEmpty(chatErr) && !waitingWake && !rpSheetOpen && chatDrawer == 0)
                GUI.Label(new Rect(px, iy - 22f, pw, 18f),
                    CanTriggerReply ? (chatErr + " · 点右下角重试") : chatErr, sNumLbl);
        }

        // 气泡尺寸：先按单行宽度算，超出上限再折行；宽度向上取整并留 6px 余量，
        // 否则「刚好一行」的文字会因为内部取整再折一次，末几字被高度裁掉。
        private float BubbleWidth(string text, float maxW)
        {
            // 微信的单字气泡是贴着字的：最小宽只留一点余量，不要 62 那么宽
            float w = 44f;
            try
            {
                float tw = sBubbleCalc.CalcSize(new GUIContent(text == null ? "" : text)).x;
                w = Mathf.Ceil(tw) + 28f;
            }
            catch { }
            return Mathf.Min(Mathf.Max(w, 44f), maxW);
        }

        private float BubbleHeight(string text, float bw)
        {
            float h = 34f;
            try
            {
                // 测量宽度必须和真正画字的宽度一致（DrawBubble 里是 r.width - 26）。
                // 以前这里多减了 8px，一句话会被算成两行，气泡底下就空出一大截。
                // 留 1px 余量防止 CalcHeight 比实际渲染略小、末行被切。
                float inner = Mathf.Max(20f, bw - 27f);
                // 上下各留 9：以前 +22（各 11）看着像气泡里空了一节
                h = sBubble.CalcHeight(new GUIContent(text == null ? "" : text), inner) + 18f;
            }
            catch { }
            return Mathf.Max(34f, Mathf.Ceil(h));
        }

        private Texture2D BubbleTex(int w, int h, bool mine)
        {
            if (w < 10) w = 10;
            if (h < 10) h = 10;
            string k = "s" + uiSkin + (darkMode ? "d" : "l") + "v" + customThemeVer + (mine ? "a" : "b") + w + "x" + h;
            Texture2D t;
            if (bubbleCache.TryGetValue(k, out t) && t != null) return t;
            if (uiSkin == 0)
            {
                // 原版经典：统一圆角矩形
                t = RoundTex(w, h, 10, mine ? WxAcc : WxCard);
            }
            else if (uiSkin == 5)
            {
                // 赛博朋克：45° 斜切角气泡（启用自定义调色盘时联动自定义配色）
                Color fill, edge;
                if (CustomAccentOn)
                {
                    fill = mine ? Color.Lerp(WxBg, WxAcc, darkMode ? 0.28f : 0.92f) : WxCard;
                    edge = mine ? WxAcc : WxLine;
                }
                else if (darkMode)
                {
                    fill = mine ? C(0.220f, 0.065f, 0.110f) : C(0.075f, 0.098f, 0.135f);
                    edge = mine ? C(1.000f, 0.200f, 0.294f) : C(0.000f, 0.800f, 0.900f);
                }
                else
                {
                    fill = mine ? WxAcc : Color.white;
                    edge = mine ? WxAcc : C(0.008f, 0.518f, 0.780f);
                }
                t = ChamferTex(w, h, 7, fill, edge, true);
            }
            else
            {
                // 4 套现代皮肤：不对称圆角气泡 + 对方气泡 1px 细腻描边
                int rBig = (uiSkin == 4) ? 13 : 16;
                int rSmall = (uiSkin == 4) ? 3 : 4;
                t = AsymBubbleTex(w, h, rBig, rSmall, mine, mine ? WxAcc : WxCard, WxLine, !mine);
            }
            bubbleCache[k] = t;
            return t;
        }

        private void DrawBubble(Rect r, ChatMsg m)
        {
            GUI.DrawTexture(r, BubbleTex((int)r.width, (int)r.height, m.mine));
            // 文字在气泡里垂直居中：以前顶部对齐，字下面总空一截
            GUI.Label(new Rect(r.x + 13f, r.y + 6f, r.width - 26f, r.height - 12f),
                m.text, m.mine ? sBubbleMineTxt : sBubbleOtherTxt);
        }

        private void DisposeChatCache()
        {
            foreach (KeyValuePair<string, Texture2D> kv in bubbleCache)
                if (kv.Value != null) Destroy(kv.Value);
            bubbleCache.Clear();
            chat.Clear();
        }

        // 自查用：直接以「我」的身份发一句话，走完整链路（不经过输入框）
        private void DebugSay(string text)
        {
            if (members == null || members.Count == 0) { Logger.LogInfo("[SAY] no members"); return; }
            AssetCharacter who2 = chatWith;
            if (who2 == null)
            {
                who2 = members[0];
                OpenChat(who2);
            }
            if (sending) { Logger.LogInfo("[SAY] busy"); return; }
            input = text;
            SendChat();
            Logger.LogInfo("[SAY] sent: " + text);
        }

        // 动画名 → 中文动作。官方资源是 HappyStandingIdle 这种驼峰英文，
        // 认不出来的原样返回（英文模型也能懂），别硬编。
        private static string AnimToCn(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string s = raw.ToLowerInvariant();

            // 先取身体在做什么，再看情绪 —— HappyStandingIdle 应该先说「站着」。
            string pose = "";
            if (s.Contains("sleep") || s.Contains("nap")) pose = "睡觉";
            else if (s.Contains("shower") || s.Contains("bath") || s.Contains("toilet")) pose = "洗漱";
            else if (s.Contains("eat") || s.Contains("drink") || s.Contains("food")) pose = "吃东西";
            else if (s.Contains("cook")) pose = "做饭";
            else if (s.Contains("wash") || s.Contains("clean") || s.Contains("mop")) pose = "收拾东西";
            else if (s.Contains("read") || s.Contains("book")) pose = "看书";
            else if (s.Contains("computer") || s.Contains("type") || s.Contains("work")) pose = "用电脑";
            else if (s.Contains("phone")) pose = "看手机";
            else if (s.Contains("dance")) pose = "跳舞";
            else if (s.Contains("run")) pose = "跑";
            else if (s.Contains("walk")) pose = "走动";
            else if (s.Contains("sit")) pose = "坐着";
            else if (s.Contains("stand") || s.Contains("idle")) pose = "站着";

            string mood = "";
            if (s.Contains("cry") || s.Contains("sob")) mood = "在哭";
            else if (s.Contains("gloom") || s.Contains("blue") || s.Contains("down")) mood = "情绪低落";
            else if (s.Contains("bored")) mood = "有点无聊";
            else if (s.Contains("excite") || s.Contains("cheer")) mood = "很兴奋";
            else if (s.Contains("nervous") || s.Contains("anxious") || s.Contains("worry")) mood = "有点紧张";
            else if (s.Contains("scare") || s.Contains("afraid") || s.Contains("fear")) mood = "有点怕";
            else if (s.Contains("confus")) mood = "一脸困惑";
            else if (s.Contains("disgust")) mood = "一脸嫌弃";
            else if (s.Contains("embarrass") || s.Contains("shy")) mood = "有点害臊";
            else if (s.Contains("proud")) mood = "挺得意";
            else if (s.Contains("laugh") || s.Contains("smile")) mood = "在笑";
            else if (s.Contains("angry") || s.Contains("mad") || s.Contains("rage")) mood = "在生气";
            else if (s.Contains("sad")) mood = "情绪低落";
            else if (s.Contains("happy")) mood = "心情不错";
            else if (s.Contains("tired") || s.Contains("yawn")) mood = "有点累";

            if (pose.Length > 0 && mood.Length > 0) return pose + "，" + mood;
            if (pose.Length > 0) return pose;
            if (mood.Length > 0) return mood;
            // 认不出来就返回空，别把 GloomyVariant2 这种内部动画名丢到界面上。
            // 界面上「空」有一句人话兜底，比泄漏内部 ID 强。
            return "";
        }
    }
}