// WerewolfGame.cs —— 手机「游戏」文件夹第三款小游戏：完整版「狼人杀」（page 33）
// 支持 5~8 人局（选 4~7 位市民 + 你，推荐 5 位市民 = 6 人经典局：2狼 1预言家 1女巫 2平民；7~8人局加 1猎人）：
// - 100% 真实信息隔离：每位 AI 市民只收到自己的身份、狼队友（仅狼人可见）与自己的夜晚私有行动记录
// - 完整昼夜循环：天黑（狼人刀人 → 预言家查验 → 女巫救/毒）→ 天亮死讯（含猎人开枪）→ 轮流发言 → 放逐投票（支持弃权）→ 胜负结算 + 赛后互怼
// - 切出保留进度 + 右上角「重开」4 秒防手滑确认 + 微信零钱奖池 + 赛后玩家自由聊天

using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        // 身份枚举：0 平民 / 1 狼人 / 2 预言家 / 3 女巫 / 4 猎人
        private class WwPlayer
        {
            public bool isMe = false;
            public AssetCharacter ch = null;
            public string name = "";
            public int role = 0;
            public bool alive = true;
            public bool spokeToday = false;
            public readonly List<string> privateNotes = new List<string>();
        }

        private class WwLogEntry
        {
            public bool isSystem = false;
            public bool isSecret = false; // 仅自己可见的夜晚私密信息（如查验结果/狼队密语）
            public bool isMe = false;
            public AssetCharacter ch = null;
            public string speaker = "";
            public string tag = "";
            public string text = "";
        }

        // 0=大厅选人 / 1=夜晚行动 / 2=白天发言 / 3=放逐投票 / 4=准备入夜 / 5=结算复盘 / 6=猎人开枪 / 7=平票PK辩解 / 8=玩家遗言
        private int wwStage = 0;
        private readonly HashSet<string> wwSelectedKeys = new HashSet<string>();
        private int wwBetIdx = 0;
        private int wwPrefRole = 0; // 0 随机 / 1 预言家 / 2 女巫 / 3 狼人 / 4 平民
        private readonly List<WwPlayer> wwPlayers = new List<WwPlayer>();
        private readonly List<WwLogEntry> wwLogs = new List<WwLogEntry>();

        private int wwDay = 1;
        private int wwTurnIdx = 0;
        private bool wwInPk = false;
        private readonly List<WwPlayer> wwPkList = new List<WwPlayer>();
        private int wwPkIdx = 0;
        private WwPlayer wwLastWordsPlayer = null;
        private int wwNightStep = 0; // 0=狼人 / 1=预言家 / 2=女巫 / 3=结算天亮
        private bool wwWaitingMeNight = false;
        private bool wwWitchPickPoison = false;
        private WwPlayer wwNightKill = null;
        private bool wwNightSaved = false;
        private WwPlayer wwNightPoison = null;
        private bool wwWitchSaveLeft = true;
        private bool wwWitchPoisonLeft = true;
        private bool wwHunterAfterVote = false; // 猎人开枪后去入夜(true)还是进白天发言(false)

        private int wwPrizePool = 0;
        private int wwMyBet = 0;
        private bool wwRoleVisible = true;
        private bool wwBusy = false;
        private string wwBusyLabel = "";
        private string wwInput = "";
        private string wwErr = "";
        private bool wwGoodWin = false;
        private bool wwMeWin = false;
        private bool wwAfterTalkDone = false;
        private bool wwMemoBusy = false;
        private bool wwMemoSaved = false;
        private Vector2 wwLobbyScroll = Vector2.zero;
        private Vector2 wwFeedScroll = Vector2.zero;
        private bool wwScrollBottom = false;
        private int wwGameGen = 0;
        private float wwResetConfirmUntil = 0f;
        private string wwSearch = "";

        private static string WwRoleName(int role)
        {
            if (role == 1) return "狼人";
            if (role == 2) return "预言家";
            if (role == 3) return "女巫";
            if (role == 4) return "猎人";
            return "平民";
        }

        private void OpenWerewolfGame()
        {
            if (members.Count == 0) Refresh();
            wwErr = "";
            if (wwStage == 0 && wwSelectedKeys.Count == 0)
            {
                // 默认自动勾选前 5 位非本人市民（全镇池里取，6 人标准局最爽）
                List<AssetCharacter> allPool = GameAllCitizensPool();
                int picked = 0;
                for (int i = 0; i < allPool.Count && picked < 5; i++)
                {
                    AssetCharacter c = allPool[i];
                    if (c == null || IsBoundSelf(c)) continue;
                    wwSelectedKeys.Add(FileKeyOf(c));
                    picked++;
                }
            }
            page = 33;
        }

        private void WwResetToLobby()
        {
            wwGameGen++;
            wwStage = 0;
            wwBusy = false;
            wwBusyLabel = "";
            wwWaitingMeNight = false;
            wwWitchPickPoison = false;
            wwInPk = false;
            wwPkList.Clear();
            wwPkIdx = 0;
            wwLastWordsPlayer = null;
            wwResetConfirmUntil = 0f;
            wwPlayers.Clear();
            wwLogs.Clear();
            wwInput = "";
            wwErr = "";
            wwAfterTalkDone = false;
            wwMemoBusy = false;
            wwMemoSaved = false;
        }

        private void WwAddSysLog(string text, bool isSecret = false)
        {
            WwLogEntry e = new WwLogEntry();
            e.isSystem = true;
            e.isSecret = isSecret;
            e.text = text;
            wwLogs.Add(e);
            wwScrollBottom = true;
        }

        private void WwAddSpeechLog(WwPlayer p, string tag, string text, bool isSecret = false)
        {
            WwLogEntry e = new WwLogEntry();
            e.isSystem = false;
            e.isSecret = isSecret;
            e.isMe = p != null && p.isMe;
            e.ch = p != null ? p.ch : null;
            e.speaker = p != null ? p.name : "系统";
            e.tag = tag;
            e.text = text;
            wwLogs.Add(e);
            wwScrollBottom = true;
        }

        private WwPlayer WwMe()
        {
            for (int i = 0; i < wwPlayers.Count; i++) if (wwPlayers[i].isMe) return wwPlayers[i];
            return null;
        }

        private string WwAliveNamesText()
        {
            List<string> ns = new List<string>();
            for (int i = 0; i < wwPlayers.Count; i++)
                if (wwPlayers[i].alive) ns.Add(wwPlayers[i].name);
            return string.Join("、", ns.ToArray());
        }

        // 只拼接公开记录，绝不把玩家夜晚私密日志泄露给 AI！
        private string WwPublicHistoryText()
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < wwLogs.Count; i++)
            {
                WwLogEntry e = wwLogs[i];
                if (e.isSecret) continue;
                if (e.isSystem) sb.Append("[系统] ").Append(e.text).Append('\n');
                else sb.Append(e.speaker).Append(string.IsNullOrEmpty(e.tag) ? "" : ("(" + e.tag + ")")).Append("：").Append(e.text).Append('\n');
            }
            return sb.ToString();
        }

        private void WwStartGame()
        {
            wwErr = "";
            List<AssetCharacter> allPool = GameAllCitizensPool();
            List<AssetCharacter> picked = new List<AssetCharacter>();
            for (int i = 0; i < allPool.Count; i++)
            {
                AssetCharacter c = allPool[i];
                if (c != null && !IsBoundSelf(c) && wwSelectedKeys.Contains(FileKeyOf(c)))
                    picked.Add(c);
            }
            if (picked.Count < 4)
            {
                wwErr = "至少选 4 位市民（5 人以上才能开狼人杀，推荐选 5 位）";
                return;
            }
            if (picked.Count > 7)
            {
                wwErr = "最多选 7 位市民（8 人局最均衡不拖沓）";
                return;
            }
            if (cfgKey == null || string.IsNullOrEmpty(cfgKey.Value) || cfgKey.Value.Trim().Length == 0)
            {
                wwErr = "请先在 设置 → AI 对话 填好 API Key";
                return;
            }

            int bet = UcBetOpts[Mathf.Clamp(wwBetIdx, 0, UcBetOpts.Length - 1)];
            if (bet > 0)
            {
                string wErr;
                if (!WalletApplyDelta(-bet, "狼人杀", "入场奖池", out wErr))
                {
                    wwErr = wErr;
                    return;
                }
            }

            wwGameGen++;
            wwPlayers.Clear();
            wwLogs.Clear();
            wwMyBet = bet;
            wwPrizePool = bet * (picked.Count + 1);
            wwDay = 1;
            wwRoleVisible = true;
            wwBusy = false;
            wwBusyLabel = "";
            wwWaitingMeNight = false;
            wwWitchPickPoison = false;
            wwWitchSaveLeft = true;
            wwWitchPoisonLeft = true;
            wwInput = "";
            wwAfterTalkDone = false;
            wwMemoBusy = false;
            wwMemoSaved = false;
            wwResetConfirmUntil = 0f;

            // 构建座位并洗牌
            WwPlayer me = new WwPlayer();
            me.isMe = true;
            me.name = MeName;
            wwPlayers.Add(me);
            for (int i = 0; i < picked.Count; i++)
            {
                WwPlayer np = new WwPlayer();
                np.isMe = false;
                np.ch = picked[i];
                np.name = NameOf(picked[i]);
                wwPlayers.Add(np);
            }
            for (int i = wwPlayers.Count - 1; i > 0; i--)
            {
                int j = UnityEngine.Random.Range(0, i + 1);
                WwPlayer tmp = wwPlayers[i];
                wwPlayers[i] = wwPlayers[j];
                wwPlayers[j] = tmp;
            }

            // 按人数配板子：5人(1狼1预1女2民) / 6人(2狼1预1女2民) / 7~8人(2狼1预1女1猎+2~3民)
            int total = wwPlayers.Count;
            List<int> roles = new List<int>();
            int wolfCnt = (total >= 6) ? 2 : 1;
            for (int i = 0; i < wolfCnt; i++) roles.Add(1);
            roles.Add(2); // 预言家
            roles.Add(3); // 女巫
            if (total >= 7) roles.Add(4); // 猎人
            while (roles.Count < total) roles.Add(0); // 平民

            // 洗牌身份
            for (int i = roles.Count - 1; i > 0; i--)
            {
                int j = UnityEngine.Random.Range(0, i + 1);
                int t = roles[i]; roles[i] = roles[j]; roles[j] = t;
            }

            // 若玩家指定了身份偏好，把对应身份换给玩家
            int wantRole = -1;
            if (wwPrefRole == 1) wantRole = 2;      // 预言家
            else if (wwPrefRole == 2) wantRole = 3; // 女巫
            else if (wwPrefRole == 3) wantRole = 1; // 狼人
            else if (wwPrefRole == 4) wantRole = 0; // 平民
            if (wantRole >= 0)
            {
                int meIdx = -1, rIdx = -1;
                for (int i = 0; i < wwPlayers.Count; i++) if (wwPlayers[i].isMe) meIdx = i;
                for (int i = 0; i < roles.Count; i++) if (roles[i] == wantRole) { rIdx = i; break; }
                if (meIdx >= 0 && rIdx >= 0)
                {
                    int tmp = roles[meIdx]; roles[meIdx] = roles[rIdx]; roles[rIdx] = tmp;
                }
            }

            for (int i = 0; i < wwPlayers.Count; i++)
            {
                wwPlayers[i].role = roles[i];
                wwPlayers[i].alive = true;
                wwPlayers[i].spokeToday = false;
                wwPlayers[i].privateNotes.Clear();
            }

            string boardDesc = wolfCnt + "狼 · 预言家 · 女巫" + (total >= 7 ? " · 猎人" : "") + " · " + (total - wolfCnt - (total >= 7 ? 3 : 2)) + "平民";
            WwAddSysLog("发牌完毕！本局 " + total + " 人（" + boardDesc + "）" + (wwPrizePool > 0 ? " · 奖池 §" + wwPrizePool : ""));

            // 私密告知玩家身份与狼队友
            WwPlayer meNow = WwMe();
            if (meNow != null)
            {
                string sec = "【你的底牌】" + WwRoleName(meNow.role);
                if (meNow.role == 1)
                {
                    List<string> mates = new List<string>();
                    for (int i = 0; i < wwPlayers.Count; i++)
                        if (wwPlayers[i].role == 1 && !wwPlayers[i].isMe) mates.Add(wwPlayers[i].name);
                    if (mates.Count > 0) sec += " · 狼队友：" + string.Join("、", mates.ToArray());
                }
                WwAddSysLog(sec, true);
            }

            WwBeginNight(1);
        }

        // ================= 夜晚流程 =================
        private void WwBeginNight(int day)
        {
            wwDay = day;
            wwStage = 1;
            wwNightStep = 0;
            wwWaitingMeNight = false;
            wwWitchPickPoison = false;
            wwNightKill = null;
            wwNightSaved = false;
            wwNightPoison = null;
            WwAddSysLog("—— 第 " + wwDay + " 夜 · 天黑请闭眼 ——");
            StartCoroutine(WwRunNightStepCo(wwGameGen));
        }

        private IEnumerator WwRunNightStepCo(int gen)
        {
            if (gen != wwGameGen) yield break;

            // Step 0: 狼人行动
            if (wwNightStep == 0)
            {
                WwPlayer me = WwMe();
                if (me != null && me.alive && me.role == 1)
                {
                    // 如果有存活 AI 狼队友，让队友给一句简短建议
                    WwPlayer mate = null;
                    for (int i = 0; i < wwPlayers.Count; i++)
                        if (wwPlayers[i].alive && wwPlayers[i].role == 1 && !wwPlayers[i].isMe) { mate = wwPlayers[i]; break; }
                    if (mate != null)
                    {
                        wwBusy = true;
                        wwBusyLabel = "狼队友 " + mate.name + " 密语中";
                        List<string> prey = new List<string>();
                        for (int i = 0; i < wwPlayers.Count; i++)
                            if (wwPlayers[i].alive && wwPlayers[i].role != 1) prey.Add(wwPlayers[i].name);
                        string sys = BuildPersonaSystem(mate.ch, "狼人杀 夜晚密语");
                        List<LlmTurn> turns = new List<LlmTurn>();
                        LlmTurn u = new LlmTurn();
                        u.role = "user";
                        u.text = "【狼人杀第" + wwDay + "夜·狼队密语】你的狼队友是 " + MeName + "。\n"
                            + "可刀好人：" + string.Join("、", prey.ToArray()) + "\n"
                            + (wwDay > 1 ? ("【场上公开记录】\n" + WwPublicHistoryText() + "\n") : "")
                            + "请用一句话（8~22字，口语不加句号）悄悄跟队友商量今晚刀谁：";
                        turns.Add(u);
                        string rep = null;
                        yield return WwCallWithRetry(sys, turns, gen, delegate (string r) { rep = r; });
                        if (gen != wwGameGen) yield break;
                        wwBusy = false;
                        wwBusyLabel = "";
                        if (!string.IsNullOrEmpty(rep))
                        {
                            string ln = WxCleanEmoji(rep.Replace("\r", "").Split('\n')[0].Trim());
                            if (ln.Length > 0) WwAddSpeechLog(mate, "狼队密语", ln, true);
                        }
                    }
                    wwWaitingMeNight = true;
                    yield break;
                }
                else
                {
                    // AI 狼人暗中选刀目标
                    wwBusy = true;
                    wwBusyLabel = "狼人正在行动";
                    WwPlayer alphaWolf = null;
                    List<string> prey = new List<string>();
                    for (int i = 0; i < wwPlayers.Count; i++)
                    {
                        if (!wwPlayers[i].alive) continue;
                        if (wwPlayers[i].role == 1 && alphaWolf == null) alphaWolf = wwPlayers[i];
                        if (wwPlayers[i].role != 1) prey.Add(wwPlayers[i].name);
                    }
                    WwPlayer pick = null;
                    if (alphaWolf != null && prey.Count > 0)
                    {
                        string sys = "你是狼人杀里的狼人，优先刀最有威胁的神职（跳预言家/发言最敏锐的人）。";
                        List<LlmTurn> turns = new List<LlmTurn>();
                        LlmTurn u = new LlmTurn();
                        u.role = "user";
                        u.text = "第 " + wwDay + " 夜，你是狼人 " + alphaWolf.name + "。\n"
                            + "可选刀口（必须从这里选一人）：" + string.Join("、", prey.ToArray()) + "\n"
                            + (wwDay > 1 ? ("【场上公开记录】\n" + WwPublicHistoryText() + "\n") : "")
                            + "严格只输出一行 JSON：{\"target\":\"人名\"}";
                        turns.Add(u);
                        string rep = null;
                        yield return WwCallWithRetry(sys, turns, gen, delegate (string r) { rep = r; });
                        if (gen != wwGameGen) yield break;
                        pick = WwFindTargetFromJson(rep, "target", prey);
                        if (pick == null)
                        {
                            string rn = prey[UnityEngine.Random.Range(0, prey.Count)];
                            pick = WwFindByName(rn);
                        }
                    }
                    wwNightKill = pick;
                    wwBusy = false;
                    wwBusyLabel = "";
                    wwNightStep = 1;
                    StartCoroutine(WwRunNightStepCo(gen));
                    yield break;
                }
            }

            // Step 1: 预言家查验
            if (wwNightStep == 1)
            {
                WwPlayer seer = null;
                for (int i = 0; i < wwPlayers.Count; i++)
                    if (wwPlayers[i].alive && wwPlayers[i].role == 2) { seer = wwPlayers[i]; break; }

                if (seer == null)
                {
                    wwNightStep = 2;
                    StartCoroutine(WwRunNightStepCo(gen));
                    yield break;
                }
                if (seer.isMe)
                {
                    wwWaitingMeNight = true;
                    yield break;
                }
                // AI 预言家暗中查验
                wwBusy = true;
                wwBusyLabel = "预言家正在查验";
                List<string> cands = new List<string>();
                for (int i = 0; i < wwPlayers.Count; i++)
                    if (wwPlayers[i].alive && wwPlayers[i] != seer) cands.Add(wwPlayers[i].name);
                WwPlayer target = null;
                if (cands.Count > 0)
                {
                    string sys = "你是狼人杀预言家，每晚查验 1 名最可疑或关键的玩家身份。";
                    List<LlmTurn> turns = new List<LlmTurn>();
                    LlmTurn u = new LlmTurn();
                    u.role = "user";
                    u.text = "第 " + wwDay + " 夜，你是预言家 " + seer.name + "。\n"
                        + (seer.privateNotes.Count > 0 ? ("你之前的查验：" + string.Join("；", seer.privateNotes.ToArray()) + "\n") : "")
                        + "可查验目标：" + string.Join("、", cands.ToArray()) + "\n"
                        + (wwDay > 1 ? ("【公开记录】\n" + WwPublicHistoryText() + "\n") : "")
                        + "严格只输出一行 JSON：{\"target\":\"人名\"}";
                    turns.Add(u);
                    string rep = null;
                    yield return WwCallWithRetry(sys, turns, gen, delegate (string r) { rep = r; });
                    if (gen != wwGameGen) yield break;
                    target = WwFindTargetFromJson(rep, "target", cands);
                    if (target == null) target = WwFindByName(cands[UnityEngine.Random.Range(0, cands.Count)]);
                }
                if (target != null)
                {
                    string res = (target.role == 1) ? "狼人(查杀)" : "好人(金水)";
                    seer.privateNotes.Add("第" + wwDay + "夜查验了 " + target.name + " → " + res);
                }
                wwBusy = false;
                wwBusyLabel = "";
                wwNightStep = 2;
                StartCoroutine(WwRunNightStepCo(gen));
                yield break;
            }

            // Step 2: 女巫用药
            if (wwNightStep == 2)
            {
                WwPlayer witch = null;
                for (int i = 0; i < wwPlayers.Count; i++)
                    if (wwPlayers[i].alive && wwPlayers[i].role == 3) { witch = wwPlayers[i]; break; }

                if (witch == null || (!wwWitchSaveLeft && !wwWitchPoisonLeft))
                {
                    wwNightStep = 3;
                    StartCoroutine(WwRunNightStepCo(gen));
                    yield break;
                }
                if (witch.isMe)
                {
                    wwWitchPickPoison = false;
                    wwWaitingMeNight = true;
                    yield break;
                }
                // AI 女巫自主决定救/毒/跳过
                wwBusy = true;
                wwBusyLabel = "女巫正在斟酌药水";
                string victimName = wwNightKill != null ? wwNightKill.name : "无人";
                bool canSave = wwWitchSaveLeft && wwNightKill != null && (wwDay == 1 || wwNightKill != witch);
                List<string> pCands = new List<string>();
                for (int i = 0; i < wwPlayers.Count; i++)
                    if (wwPlayers[i].alive && wwPlayers[i] != witch) pCands.Add(wwPlayers[i].name);

                string sys = "你是狼人杀女巫，拥有解药和毒药各一瓶（每晚最多用一瓶，首夜通常救银水，确定狼人再开毒）。";
                List<LlmTurn> turns = new List<LlmTurn>();
                LlmTurn u = new LlmTurn();
                u.role = "user";
                u.text = "第 " + wwDay + " 夜，你是女巫 " + witch.name + "。\n"
                    + "今晚被狼人袭击的是：【" + victimName + "】。\n"
                    + "解药：" + (canSave ? "可用" : "不可用") + " · 毒药：" + (wwWitchPoisonLeft ? ("可用，可选：" + string.Join("、", pCands.ToArray())) : "已用完") + "\n"
                    + (wwDay > 1 ? ("【公开记录】\n" + WwPublicHistoryText() + "\n") : "")
                    + "严格只输出一行 JSON：{\"action\":\"save|poison|pass\",\"target\":\"仅poison时填人名\"}";
                turns.Add(u);
                string rep = null;
                yield return WwCallWithRetry(sys, turns, gen, delegate (string r) { rep = r; });
                if (gen != wwGameGen) yield break;

                if (!string.IsNullOrEmpty(rep))
                {
                    try
                    {
                        int lb = rep.IndexOf('{');
                        int rb = rep.LastIndexOf('}');
                        if (lb >= 0 && rb > lb)
                        {
                            JObject jo = JObject.Parse(rep.Substring(lb, rb - lb + 1));
                            string act = jo["action"] == null ? "pass" : ((string)jo["action"]).Trim().ToLowerInvariant();
                            if (act == "save" && canSave)
                            {
                                wwNightSaved = true;
                                wwWitchSaveLeft = false;
                                witch.privateNotes.Add("第" + wwDay + "夜用解药救了 " + wwNightKill.name + "(银水)");
                            }
                            else if (act == "poison" && wwWitchPoisonLeft)
                            {
                                string tg = jo["target"] == null ? "" : ((string)jo["target"]).Trim();
                                WwPlayer pt = WwFindByName(tg);
                                if (pt != null && pt.alive && pt != witch)
                                {
                                    wwNightPoison = pt;
                                    wwWitchPoisonLeft = false;
                                    witch.privateNotes.Add("第" + wwDay + "夜用毒药毒杀了 " + pt.name);
                                }
                            }
                        }
                    }
                    catch { }
                }
                wwBusy = false;
                wwBusyLabel = "";
                wwNightStep = 3;
                StartCoroutine(WwRunNightStepCo(gen));
                yield break;
            }

            // Step 3: 结算天亮
            wwBusy = false;
            wwBusyLabel = "";
            List<WwPlayer> deadTonight = new List<WwPlayer>();
            if (wwNightKill != null && !wwNightSaved && wwNightKill.alive)
            {
                wwNightKill.alive = false;
                deadTonight.Add(wwNightKill);
            }
            if (wwNightPoison != null && wwNightPoison.alive)
            {
                wwNightPoison.alive = false;
                if (!deadTonight.Contains(wwNightPoison)) deadTonight.Add(wwNightPoison);
            }

            if (deadTonight.Count == 0)
            {
                WwAddSysLog("天亮了！昨晚是【平安夜】，无人出局！");
            }
            else
            {
                List<string> dns = new List<string>();
                for (int i = 0; i < deadTonight.Count; i++) dns.Add(deadTonight[i].name);
                WwAddSysLog("天亮了！昨晚倒牌出局：" + string.Join("、", dns.ToArray()));
            }

            // 检查猎人是否被刀出局（被毒不能开枪）
            WwPlayer deadHunter = null;
            if (wwNightKill != null && !wwNightSaved && wwNightKill.role == 4 && wwNightKill != wwNightPoison)
                deadHunter = wwNightKill;

            if (deadHunter != null)
            {
                if (WwCheckVictory()) yield break;
                if (deadHunter.isMe)
                {
                    wwHunterAfterVote = false;
                    wwStage = 6;
                    WwAddSysLog("你是【猎人】，被狼人袭击出局！发动技能，请选择你要开枪带走的玩家：", true);
                    yield break;
                }
                else
                {
                    yield return WwAiHunterShootCo(deadHunter, gen);
                    if (gen != wwGameGen) yield break;
                }
            }

            if (WwCheckVictory()) yield break;
            WwBeginDaySpeech();
        }

        // ================= 玩家夜晚操作回调 =================
        private void WwMePickWolfKill(WwPlayer target)
        {
            if (wwStage != 1 || wwNightStep != 0 || !wwWaitingMeNight || target == null || !target.alive) return;
            wwNightKill = target;
            wwWaitingMeNight = false;
            WwAddSysLog("【夜晚行动】你锁定了今晚的刀口：" + target.name, true);
            wwNightStep = 1;
            StartCoroutine(WwRunNightStepCo(wwGameGen));
        }

        private void WwMePickSeerCheck(WwPlayer target)
        {
            if (wwStage != 1 || wwNightStep != 1 || !wwWaitingMeNight || target == null || !target.alive) return;
            wwWaitingMeNight = false;
            string res = (target.role == 1) ? "【狼人】（查杀！）" : "【好人】（金水）";
            WwAddSysLog("【预言家查验】" + target.name + " 的身份是：" + res, true);
            wwNightStep = 2;
            StartCoroutine(WwRunNightStepCo(wwGameGen));
        }

        private void WwMeWitchSave()
        {
            if (wwStage != 1 || wwNightStep != 2 || !wwWaitingMeNight || !wwWitchSaveLeft || wwNightKill == null) return;
            wwNightSaved = true;
            wwWitchSaveLeft = false;
            wwWaitingMeNight = false;
            WwAddSysLog("【女巫行动】你使用了解药，救下了 " + wwNightKill.name + "！", true);
            wwNightStep = 3;
            StartCoroutine(WwRunNightStepCo(wwGameGen));
        }

        private void WwMeWitchPoison(WwPlayer target)
        {
            if (wwStage != 1 || wwNightStep != 2 || !wwWaitingMeNight || !wwWitchPoisonLeft || target == null || !target.alive) return;
            wwNightPoison = target;
            wwWitchPoisonLeft = false;
            wwWitchPickPoison = false;
            wwWaitingMeNight = false;
            WwAddSysLog("【女巫行动】你使用了毒药，毒杀了 " + target.name + "！", true);
            wwNightStep = 3;
            StartCoroutine(WwRunNightStepCo(wwGameGen));
        }

        private void WwMeWitchPass()
        {
            if (wwStage != 1 || wwNightStep != 2 || !wwWaitingMeNight) return;
            wwWitchPickPoison = false;
            wwWaitingMeNight = false;
            WwAddSysLog("【女巫行动】你选择今晚不使用药水。", true);
            wwNightStep = 3;
            StartCoroutine(WwRunNightStepCo(wwGameGen));
        }

        private void WwMeHunterShoot(WwPlayer target)
        {
            if (wwStage != 6) return;
            if (target != null && target.alive)
            {
                target.alive = false;
                WwAddSysLog("【猎人开枪】" + MeName + " 亮出猎人身份，一枪带走了 " + target.name + "！");
            }
            else
            {
                WwAddSysLog("【猎人压枪】" + MeName + " 亮出猎人身份，选择不开枪。");
            }
            if (WwCheckVictory()) return;
            if (wwHunterAfterVote) wwStage = 4;
            else WwBeginDaySpeech();
        }

        private IEnumerator WwAiHunterShootCo(WwPlayer hunter, int gen)
        {
            List<string> cands = new List<string>();
            for (int i = 0; i < wwPlayers.Count; i++)
                if (wwPlayers[i].alive && wwPlayers[i] != hunter) cands.Add(wwPlayers[i].name);
            if (cands.Count == 0) yield break;

            wwBusy = true;
            wwBusyLabel = hunter.name + " 发动猎人技能";
            string sys = BuildPersonaSystem(hunter.ch, "狼人杀 猎人开枪");
            List<LlmTurn> turns = new List<LlmTurn>();
            LlmTurn u = new LlmTurn();
            u.role = "user";
            u.text = "你是【猎人】" + hunter.name + "，你刚出局触发了开枪技能！\n"
                + "可开枪目标：" + string.Join("、", cands.ToArray()) + "\n"
                + "【公开记录】\n" + WwPublicHistoryText()
                + "\n请选择最像狼人的人带走，只输出一行 JSON：{\"target\":\"人名\",\"say\":\"一句 8~20 字遗言\"}";
            turns.Add(u);
            string rep = null;
            yield return WwCallWithRetry(sys, turns, gen, delegate (string r) { rep = r; });
            if (gen != wwGameGen) yield break;
            wwBusy = false;
            wwBusyLabel = "";

            WwPlayer tg = WwFindTargetFromJson(rep, "target", cands);
            if (tg == null) tg = WwFindByName(cands[UnityEngine.Random.Range(0, cands.Count)]);
            string say = "";
            if (!string.IsNullOrEmpty(rep))
            {
                try
                {
                    int lb = rep.IndexOf('{'); int rb = rep.LastIndexOf('}');
                    if (lb >= 0 && rb > lb)
                    {
                        JObject jo = JObject.Parse(rep.Substring(lb, rb - lb + 1));
                        if (jo["say"] != null) say = WxCleanEmoji(((string)jo["say"]).Trim());
                    }
                }
                catch { }
            }
            if (tg != null)
            {
                tg.alive = false;
                if (!string.IsNullOrEmpty(say)) WwAddSpeechLog(hunter, "猎人开枪", say);
                WwAddSysLog("【猎人开枪】" + hunter.name + " 亮出猎人身份，一枪带走了 " + tg.name + "！");
            }
        }

        // ================= 白天发言与投票 =================
        private void WwBeginDaySpeech()
        {
            wwStage = 2;
            wwTurnIdx = 0;
            wwInPk = false;
            wwPkList.Clear();
            wwPkIdx = 0;
            wwLastWordsPlayer = null;
            for (int i = 0; i < wwPlayers.Count; i++) wwPlayers[i].spokeToday = false;
            WwAddSysLog("—— 第 " + wwDay + " 天 · 轮流发言阶段 ——");
            WwAdvanceSpeechTurn();
        }

        private void WwAdvanceSpeechTurn()
        {
            while (wwTurnIdx < wwPlayers.Count && (!wwPlayers[wwTurnIdx].alive || wwPlayers[wwTurnIdx].spokeToday))
                wwTurnIdx++;

            if (wwTurnIdx >= wwPlayers.Count)
            {
                wwStage = 3;
                wwBusy = false;
                wwBusyLabel = "";
                WwAddSysLog("全员发言完毕！请点选你怀疑是狼人的玩家投票放逐：");
                return;
            }

            WwPlayer cur = wwPlayers[wwTurnIdx];
            if (cur.isMe)
            {
                wwBusy = false;
                wwBusyLabel = "";
            }
            else
            {
                StartCoroutine(WwAiSpeakCo(cur, wwGameGen));
            }
        }

        private string WwBuildAiRoleBrief(WwPlayer p)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("你的真实身份是：【").Append(WwRoleName(p.role)).Append("】。\n");
            if (p.role == 1)
            {
                List<string> mates = new List<string>();
                for (int i = 0; i < wwPlayers.Count; i++)
                    if (wwPlayers[i].role == 1 && wwPlayers[i] != p) mates.Add(wwPlayers[i].name + (wwPlayers[i].alive ? "" : "(已出局)"));
                if (mates.Count > 0) sb.Append("你的狼队友：").Append(string.Join("、", mates.ToArray())).Append("\n");
                sb.Append("你的目标与心眼：别走傻白甜直线！根据局势和你的性格在三种战术间灵活切换——①悍跳预言家发假查杀/假金水抢警徽；②深水「倒钩」（故意踩自己狼队友、站边真预言家来洗白自己博取好人信任）；③装迷糊平民浑水摸鱼、悄悄煽动好人互踩。绝对不要直接承认自己是狼！\n");
            }
            else if (p.role == 2)
            {
                sb.Append("你的目标与心眼：你是真预言家！既可以果断起跳报出查验带队归票，如果觉得局势混乱或想钓鱼，也可以先故意藏半拍试探大家反应、抓到狼人破绽再一锤定音。\n");
            }
            else if (p.role == 3)
            {
                sb.Append("你的目标与心眼：你是女巫！平时可以藏好身份防狼刀，甚至故意装平民试探谁在划水；但如果白天有人污蔑/查杀你，务必在白天发言阶段就果断拍出女巫身份自证，别憋到投票才说。\n");
            }
            else if (p.role == 4)
            {
                sb.Append("你的目标与心眼：你是猎人，可以故意装弱钓鱼引狼刀，也可以强势带节奏逼狼人露馅。\n");
            }
            else
            {
                sb.Append("你的目标与心眼：你是平民，除了听逻辑找真假预言家外，也可以故意「诈」一下可疑的人看对方心不心虚，或者关键时刻帮真神职打掩护。\n");
            }
            if (p.privateNotes.Count > 0)
                sb.Append("【仅你本人知道的夜晚信息】\n").Append(string.Join("\n", p.privateNotes.ToArray())).Append("\n");
            return sb.ToString();
        }

        private IEnumerator WwAiSpeakCo(WwPlayer p, int gen)
        {
            wwBusy = true;
            wwBusyLabel = p.name + " 思考发言中";

            string sys = BuildPersonaSystem(p.ch, "狼人杀 推理 发言 博弈");
            int iq = GameIqMode();
            string iqHint = (iq == 1)
                ? "【高智商博弈】发言前先暗自盘算：这轮要不要藏身份、演戏、倒钩卖队友、反套路或故意诈一下可疑的人？用有城府、带试探或留余地的话术博弈，不要傻白甜直球摊牌。"
                : (iq == 2 ? "【轻松娱乐】轻松搞笑地聊，按性格随性发言互损。"
                    : "【随人设智商】结合你的性格和智商水准发言：聪明腹黑型会盘算要不要藏身份、倒钩演戏或故意试探别人；直爽憨憨型才容易直球摊牌。");

            List<LlmTurn> turns = new List<LlmTurn>();
            LlmTurn rule = new LlmTurn();
            rule.role = "system";
            rule.text = "【正在玩桌游：狼人杀 · 第 " + wwDay + " 天白天发言】\n"
                + "场上存活玩家：" + WwAliveNamesText() + "\n"
                + WwBuildAiRoleBrief(p)
                + iqHint + "\n"
                + "输出规则：用 1~2 句自然口语发言（15~48字），只说发言内容本身，不要加名字前缀、不要括号动作、句末不加句号。";
            turns.Add(rule);

            LlmTurn u = new LlmTurn();
            u.role = "user";
            u.text = "【目前场上公开记录】\n" + WwPublicHistoryText()
                + "\n现在轮到你（" + p.name + "）发言：";
            turns.Add(u);

            string reply = null;
            yield return WwCallWithRetry(sys, turns, gen, delegate (string r) { reply = r; });
            if (gen != wwGameGen) yield break;

            wwBusy = false;
            wwBusyLabel = "";
            string line = "";
            if (!string.IsNullOrEmpty(reply))
            {
                string[] parts = reply.Replace("\r", "").Split('\n');
                for (int i = 0; i < parts.Length; i++)
                {
                    string t = WxCleanEmoji(parts[i].Trim());
                    if (t.Length > 0) { line = t; break; }
                }
            }
            if (string.IsNullOrEmpty(line)) line = "这轮信息还不多，我先听听后面几位的发言再站边";
            if (line.StartsWith(p.name + "：") || line.StartsWith(p.name + ":"))
                line = line.Substring(p.name.Length + 1).Trim();

            p.spokeToday = true;
            WwAddSpeechLog(p, "第" + wwDay + "天", line);
            wwTurnIdx++;
            yield return new WaitForSecondsRealtime(0.45f);
            if (gen == wwGameGen) WwAdvanceSpeechTurn();
        }

        private void WwSubmitMySpeech()
        {
            if (wwStage != 2 || wwBusy) return;
            if (wwTurnIdx < 0 || wwTurnIdx >= wwPlayers.Count || !wwPlayers[wwTurnIdx].isMe) return;
            string txt = (wwInput ?? "").Trim();
            if (txt.Length == 0) return;
            WwPlayer me = wwPlayers[wwTurnIdx];
            wwErr = "";
            wwInput = "";
            me.spokeToday = true;
            WwAddSpeechLog(me, "第" + wwDay + "天", txt);
            wwTurnIdx++;
            WwAdvanceSpeechTurn();
        }

        private void WwCastMyVote(WwPlayer target)
        {
            if (wwStage != 3 || wwBusy) return;
            if (target != null && (!target.alive || target.isMe)) return;
            StartCoroutine(WwResolveVotesCo(target, target == null, wwGameGen));
        }

        private IEnumerator WwResolveVotesCo(WwPlayer myVote, bool myAbstain, int gen)
        {
            wwBusy = true;
            Dictionary<string, int> tally = new Dictionary<string, int>();
            for (int i = 0; i < wwPlayers.Count; i++)
                if (wwPlayers[i].alive) tally[wwPlayers[i].name] = 0;

            WwPlayer me = WwMe();
            if (me != null && me.alive)
            {
                if (myAbstain || myVote == null)
                    WwAddSpeechLog(me, "弃权", "暂时看不准，我先弃权");
                else
                {
                    tally[myVote.name] = tally[myVote.name] + 1;
                    WwAddSpeechLog(me, "投 " + myVote.name, "我投给 " + myVote.name);
                }
            }

            string pubHist = WwPublicHistoryText();
            for (int i = 0; i < wwPlayers.Count; i++)
            {
                WwPlayer ai = wwPlayers[i];
                if (!ai.alive || ai.isMe) continue;
                wwBusyLabel = ai.name + " 投票中";

                List<string> cands = new List<string>();
                if (wwInPk && wwPkList.Count > 0)
                {
                    for (int k = 0; k < wwPkList.Count; k++)
                        if (wwPkList[k].alive && wwPkList[k] != ai) cands.Add(wwPkList[k].name);
                }
                else
                {
                    for (int k = 0; k < wwPlayers.Count; k++)
                        if (wwPlayers[k].alive && wwPlayers[k] != ai) cands.Add(wwPlayers[k].name);
                }

                string sys = BuildPersonaSystem(ai.ch, "狼人杀 放逐投票");
                List<LlmTurn> turns = new List<LlmTurn>();
                LlmTurn rule = new LlmTurn();
                rule.role = "system";
                rule.text = "【狼人杀 · 放逐投票阶段（全员同时亮票）】\n"
                    + WwBuildAiRoleBrief(ai)
                    + "可投对象（只能选其中一人或「弃权」）：" + string.Join("、", cands.ToArray()) + "、弃权\n"
                    + "注意：投票是全员同时亮票，大家在投票前听不到你这句投票理由，所以不要在这里临时爆新身份，只简短说明基于白天发言的投票理由。\n"
                    + "严格只输出一行 JSON，不要代码块：{\"vote\":\"人名或弃权\",\"say\":\"一句 8~24 字的投票理由\"}";
                turns.Add(rule);

                LlmTurn u = new LlmTurn();
                u.role = "user";
                u.text = "【目前公开记录】\n" + pubHist + "\n请给出你的投票 JSON：";
                turns.Add(u);

                string reply = null;
                yield return WwCallWithRetry(sys, turns, gen, delegate (string r) { reply = r; });
                if (gen != wwGameGen) yield break;

                string pickName = null;
                bool aiAbstain = false;
                string say = "";
                if (!string.IsNullOrEmpty(reply))
                {
                    try
                    {
                        int lb = reply.IndexOf('{'); int rb = reply.LastIndexOf('}');
                        if (lb >= 0 && rb > lb)
                        {
                            JObject jo = JObject.Parse(reply.Substring(lb, rb - lb + 1));
                            string v = jo["vote"] == null ? "" : ((string)jo["vote"]).Trim();
                            say = jo["say"] == null ? "" : WxCleanEmoji(((string)jo["say"]).Trim());
                            if (v.Contains("弃权") || v.Contains("跳过") || v.Equals("pass", StringComparison.OrdinalIgnoreCase))
                                aiAbstain = true;
                            else
                            {
                                for (int c = 0; c < cands.Count; c++)
                                    if (string.Equals(cands[c], v, StringComparison.OrdinalIgnoreCase) || v.Contains(cands[c]))
                                    { pickName = cands[c]; break; }
                            }
                        }
                    }
                    catch { }
                }

                if (aiAbstain || string.IsNullOrEmpty(pickName))
                {
                    if (string.IsNullOrEmpty(say)) say = "场上真假难辨，我先弃权";
                    WwAddSpeechLog(ai, "弃权", say);
                }
                else
                {
                    if (string.IsNullOrEmpty(say)) say = "感觉 " + pickName + " 发言最像狼";
                    if (tally.ContainsKey(pickName)) tally[pickName] = tally[pickName] + 1;
                    WwAddSpeechLog(ai, "投 " + pickName, say);
                }
                yield return new WaitForSecondsRealtime(0.35f);
            }

            if (gen != wwGameGen) yield break;
            wwBusy = false;
            wwBusyLabel = "";

            int maxV = 0;
            List<WwPlayer> topList = new List<WwPlayer>();
            StringBuilder summary = new StringBuilder("票数统计：");
            bool first = true;
            for (int i = 0; i < wwPlayers.Count; i++)
            {
                WwPlayer p = wwPlayers[i];
                if (!p.alive) continue;
                int v = tally.ContainsKey(p.name) ? tally[p.name] : 0;
                if (!first) summary.Append(" · ");
                first = false;
                summary.Append(p.name).Append(" ").Append(v).Append("票");
                if (v > maxV) { maxV = v; topList.Clear(); topList.Add(p); }
                else if (v == maxV && v > 0) topList.Add(p);
            }
            WwAddSysLog(summary.ToString());

            if (maxV <= 0)
            {
                WwAddSysLog("全员弃权！今天无人出局，即将入夜。");
                wwInPk = false;
                wwStage = 4;
                yield break;
            }
            if (topList.Count > 1)
            {
                if (!wwInPk)
                {
                    wwInPk = true;
                    wwPkList.Clear();
                    wwPkList.AddRange(topList);
                    wwPkIdx = 0;
                    List<string> pkNs = new List<string>();
                    for (int i = 0; i < wwPkList.Count; i++) pkNs.Add(wwPkList[i].name);
                    WwAddSysLog("平票！进入 PK 辩解环节：" + string.Join("、", pkNs.ToArray()) + " 请各自再辩解一轮，随后重新投票！");
                    wwStage = 7;
                    WwAdvancePkTurn();
                    yield break;
                }
                else
                {
                    WwAddSysLog("PK 再次平票！今天无人出局，即将入夜。");
                    wwInPk = false;
                    wwStage = 4;
                    yield break;
                }
            }

            wwInPk = false;
            WwPlayer outP = topList[0];
            outP.alive = false;
            WwAddSysLog(outP.name + " 被放逐出局！请发表遗言：");

            if (outP.isMe)
            {
                wwLastWordsPlayer = outP;
                wwStage = 8;
                yield break;
            }
            else
            {
                yield return WwAiLastWordsCo(outP, gen);
                if (gen != wwGameGen) yield break;
            }

            if (outP.role == 4)
            {
                if (WwCheckVictory()) yield break;
                yield return WwAiHunterShootCo(outP, gen);
                if (gen != wwGameGen) yield break;
            }

            if (WwCheckVictory()) yield break;
            wwStage = 4;
        }

        // ================= 平票 PK 辩解与遗言 =================
        private void WwAdvancePkTurn()
        {
            while (wwPkIdx < wwPkList.Count && !wwPkList[wwPkIdx].alive) wwPkIdx++;
            if (wwPkIdx >= wwPkList.Count)
            {
                List<string> pkNs = new List<string>();
                for (int i = 0; i < wwPkList.Count; i++) pkNs.Add(wwPkList[i].name);
                wwStage = 3;
                wwBusy = false;
                wwBusyLabel = "";
                WwAddSysLog("PK 辩解完毕！请从【" + string.Join("、", pkNs.ToArray()) + "】中重新投票放逐：");
                return;
            }
            WwPlayer cur = wwPkList[wwPkIdx];
            if (cur.isMe) { wwBusy = false; wwBusyLabel = ""; }
            else StartCoroutine(WwAiPkSpeakCo(cur, wwGameGen));
        }

        private IEnumerator WwAiPkSpeakCo(WwPlayer p, int gen)
        {
            wwBusy = true;
            wwBusyLabel = p.name + " PK 辩解中";
            string sys = BuildPersonaSystem(p.ch, "狼人杀 平票 PK 辩解");
            List<LlmTurn> turns = new List<LlmTurn>();
            LlmTurn rule = new LlmTurn();
            rule.role = "system";
            rule.text = "【狼人杀 · 平票 PK 辩解】你正处于平票危险边缘！\n"
                + WwBuildAiRoleBrief(p)
                + "请用 1~2 句有力、焦急或反打的口语（15~45字）为自己拉票辩解，直指你最怀疑的对手！不要加名字前缀、不要括号动作、句末不加句号。";
            turns.Add(rule);
            LlmTurn u = new LlmTurn();
            u.role = "user";
            u.text = "【目前公开记录】\n" + WwPublicHistoryText() + "\n请给出你的 PK 辩解：";
            turns.Add(u);

            string reply = null;
            yield return WwCallWithRetry(sys, turns, gen, delegate (string r) { reply = r; });
            if (gen != wwGameGen) yield break;
            wwBusy = false;
            wwBusyLabel = "";

            string line = "";
            if (!string.IsNullOrEmpty(reply))
            {
                string[] parts = reply.Replace("\r", "").Split('\n');
                for (int i = 0; i < parts.Length; i++)
                {
                    string t = WxCleanEmoji(parts[i].Trim());
                    if (t.Length > 0) { line = t; break; }
                }
            }
            if (string.IsNullOrEmpty(line)) line = "我真不是狼，大家千万别投错人了";
            if (line.StartsWith(p.name + "：") || line.StartsWith(p.name + ":"))
                line = line.Substring(p.name.Length + 1).Trim();

            WwAddSpeechLog(p, "PK辩解", line);
            wwPkIdx++;
            yield return new WaitForSecondsRealtime(0.45f);
            if (gen == wwGameGen) WwAdvancePkTurn();
        }

        private void WwSubmitMyPkSpeech()
        {
            if (wwStage != 7 || wwBusy) return;
            if (wwPkIdx < 0 || wwPkIdx >= wwPkList.Count || !wwPkList[wwPkIdx].isMe) return;
            string txt = (wwInput ?? "").Trim();
            if (txt.Length == 0) return;
            WwPlayer me = wwPkList[wwPkIdx];
            wwErr = "";
            wwInput = "";
            WwAddSpeechLog(me, "PK辩解", txt);
            wwPkIdx++;
            WwAdvancePkTurn();
        }

        private IEnumerator WwAiLastWordsCo(WwPlayer p, int gen)
        {
            wwBusy = true;
            wwBusyLabel = p.name + " 发表遗言中";
            string sys = BuildPersonaSystem(p.ch, "狼人杀 遗言");
            List<LlmTurn> turns = new List<LlmTurn>();
            LlmTurn rule = new LlmTurn();
            rule.role = "system";
            rule.text = "【狼人杀 · 出局遗言】你刚被白天投票放逐出局！\n"
                + WwBuildAiRoleBrief(p)
                + "请用 1~2 句自然口语（12~40字）发表你的遗言：好人可以交代最后视角、提醒谁像狼；狼人可以继续搅浑水或装委屈（绝不要直接出卖狼队友）。不要加名字前缀、不要括号动作、句末不加句号。";
            turns.Add(rule);
            LlmTurn u = new LlmTurn();
            u.role = "user";
            u.text = "【目前公开记录】\n" + WwPublicHistoryText() + "\n请发表你的遗言：";
            turns.Add(u);

            string reply = null;
            yield return WwCallWithRetry(sys, turns, gen, delegate (string r) { reply = r; });
            if (gen != wwGameGen) yield break;
            wwBusy = false;
            wwBusyLabel = "";

            string line = "";
            if (!string.IsNullOrEmpty(reply))
            {
                string[] parts = reply.Replace("\r", "").Split('\n');
                for (int i = 0; i < parts.Length; i++)
                {
                    string t = WxCleanEmoji(parts[i].Trim());
                    if (t.Length > 0) { line = t; break; }
                }
            }
            if (string.IsNullOrEmpty(line)) line = "行吧，我先走了，剩下的人自己擦亮眼睛看清楚";
            if (line.StartsWith(p.name + "：") || line.StartsWith(p.name + ":"))
                line = line.Substring(p.name.Length + 1).Trim();
            WwAddSpeechLog(p, "遗言", line);
            yield return new WaitForSecondsRealtime(0.4f);
        }

        private void WwSubmitMyLastWords(bool skip)
        {
            if (wwStage != 8) return;
            WwPlayer me = wwLastWordsPlayer ?? WwMe();
            string txt = skip ? "" : (wwInput ?? "").Trim();
            wwInput = "";
            wwErr = "";
            wwLastWordsPlayer = null;
            if (me != null)
                WwAddSpeechLog(me, "遗言", string.IsNullOrEmpty(txt) ? "（沉默离场，没有留遗言）" : txt);

            if (me != null && me.role == 4)
            {
                if (WwCheckVictory()) return;
                wwHunterAfterVote = true;
                wwStage = 6;
                WwAddSysLog("你是【猎人】，被投票出局！发动技能，请选择你要开枪带走的玩家：", true);
                return;
            }
            if (WwCheckVictory()) return;
            wwStage = 4;
        }

        private bool WwCheckVictory()
        {
            int wolves = 0, goods = 0;
            for (int i = 0; i < wwPlayers.Count; i++)
            {
                if (!wwPlayers[i].alive) continue;
                if (wwPlayers[i].role == 1) wolves++;
                else goods++;
            }
            if (wolves == 0) { WwFinishGame(true); return true; }
            if (wolves >= goods) { WwFinishGame(false); return true; }
            return false;
        }

        private void WwFinishGame(bool goodWin)
        {
            wwStage = 5;
            wwGoodWin = goodWin;
            WwPlayer me = WwMe();
            wwMeWin = (me != null) && (goodWin ? (me.role != 1) : (me.role == 1));

            StringBuilder reveal = new StringBuilder();
            int winCnt = 0;
            for (int i = 0; i < wwPlayers.Count; i++)
            {
                if (i > 0) reveal.Append(" · ");
                reveal.Append(wwPlayers[i].name).Append("【").Append(WwRoleName(wwPlayers[i].role)).Append("】");
                if (goodWin ? (wwPlayers[i].role != 1) : (wwPlayers[i].role == 1)) winCnt++;
            }
            WwAddSysLog("游戏结束！" + (goodWin ? "【好人阵营胜利】" : "【狼人阵营胜利】") + "\n全员底牌：" + reveal.ToString());

            if (wwPrizePool > 0 && wwMeWin)
            {
                int reward = Mathf.Max(wwMyBet, wwPrizePool / Mathf.Max(1, winCnt));
                string wErr;
                WalletApplyDelta(reward, "狼人杀", goodWin ? "好人胜利分奖" : "狼人胜利分奖", out wErr);
                WwAddSysLog("恭喜获胜！获得奖池奖金 +§" + reward + "（已转入微信零钱）");
            }
            else if (wwPrizePool > 0 && !wwMeWin)
            {
                WwAddSysLog("遗憾落败，入场费 §" + wwMyBet + " 归赢家所有~");
            }
        }

        // ================= 赛后复盘与玩家自由聊天 =================
        private IEnumerator WwAfterTalkCo(string myMsg, int gen)
        {
            wwBusy = true;
            wwBusyLabel = string.IsNullOrEmpty(myMsg) ? "市民复盘中" : "市民接话中";
            wwErr = "";

            StringBuilder rolesTxt = new StringBuilder();
            for (int i = 0; i < wwPlayers.Count; i++)
            {
                if (i > 0) rolesTxt.Append("、");
                rolesTxt.Append(wwPlayers[i].name).Append("(").Append(WwRoleName(wwPlayers[i].role)).Append(")");
            }

            List<LlmTurn> turns = new List<LlmTurn>();
            LlmTurn u = new LlmTurn();
            u.role = "user";
            u.text = "你们是关系很好的朋友/室友，刚玩完一局《狼人杀》，正在轻松复盘聊天。\n"
                + "结果：" + (wwGoodWin ? "好人胜" : "狼人胜") + "。\n"
                + "全员底牌：" + rolesTxt.ToString() + "（玩家是 " + MeName + "）。\n"
                + "【本局记录】\n" + WwPublicHistoryText()
                + (string.IsNullOrEmpty(myMsg)
                    ? "\n请让 2~3 位市民各自说一句好笑真实的赛后复盘互损（每条 10~30 字，口语不加句号）：**市民之间也要互相吐槽、拆台、甩锅或夸操作**，绝不要把火力全集中到 " + MeName + " 一个人身上。\n"
                    : ("\n" + MeName + " 刚刚在赛后说：「" + myMsg + "」\n请让 1~2 位市民顺着 ta 的话自然接茬（每条 10~28 字，口语不加句号）：可以互相打趣、顺势把锅甩给其他市民、或有人帮 " + MeName + " 说话撑腰，绝不要全员一窝蜂围攻针对 " + MeName + "。\n"))
                + "只输出 JSON 数组：[{\"who\":\"市民名\",\"text\":\"内容\"}]";
            turns.Add(u);

            string sysP = "你在写《Paralives》亲近市民玩完《狼人杀》后的热闹复盘聊天，有来有回、市民之间也会互相吐槽拆台，绝不集体针对玩家一人。";
            string reply = null;
            yield return WwCallWithRetry(sysP, turns, gen, delegate (string r) { reply = r; });
            if (gen != wwGameGen) yield break;
            wwBusy = false;
            wwBusyLabel = "";

            int added = 0;
            if (!string.IsNullOrEmpty(reply))
            {
                try
                {
                    int lb = reply.IndexOf('['); int rb = reply.LastIndexOf(']');
                    if (lb >= 0 && rb > lb)
                    {
                        JArray arr = JArray.Parse(reply.Substring(lb, rb - lb + 1));
                        for (int i = 0; i < arr.Count && i < 4; i++)
                        {
                            string who = arr[i]["who"] == null ? "" : ((string)arr[i]["who"]).Trim();
                            string tx = arr[i]["text"] == null ? "" : WxCleanEmoji(((string)arr[i]["text"]).Trim());
                            if (tx.Length == 0) continue;
                            WwPlayer fp = WwFindByName(who);
                            if (fp != null && !fp.isMe) { WwAddSpeechLog(fp, "赛后", tx); added++; }
                        }
                    }
                }
                catch { }
            }
            if (added > 0 && string.IsNullOrEmpty(myMsg)) wwAfterTalkDone = true;
            else if (added == 0) wwErr = "复盘接口空回，请再点一次或把最大 Token 调大";
        }

        private void WwSubmitAfterChat()
        {
            if (wwStage != 5 || wwBusy) return;
            string txt = (wwInput ?? "").Trim();
            if (txt.Length == 0) return;
            WwPlayer me = WwMe();
            if (me == null) return;
            wwErr = "";
            wwInput = "";
            WwAddSpeechLog(me, "赛后", txt);
            StartCoroutine(WwAfterTalkCo(txt, wwGameGen));
        }

        // ================= 辅助工具 =================
        private IEnumerator WwCallWithRetry(string sys, List<LlmTurn> turns, int gen, Action<string> done)
        {
            string reply = null, err = null;
            yield return GameLlmCall(sys, turns,
                delegate (string r) { reply = r; },
                delegate (string e) { err = e; });
            if (gen == wwGameGen && string.IsNullOrEmpty(reply))
            {
                int retryTok = Mathf.Clamp(Mathf.Max(GameMaxTokens() * 2, 8192), 4096, 65536);
                yield return LlmCallEx(cfgGameUseSubApi != null && cfgGameUseSubApi.Value, sys, turns, retryTok, GameTemp(),
                    delegate (string r) { reply = r; },
                    delegate (string e) { err = e; });
            }
            if (done != null) done(reply);
        }

        private WwPlayer WwFindByName(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            for (int i = 0; i < wwPlayers.Count; i++)
                if (string.Equals(wwPlayers[i].name, name, StringComparison.OrdinalIgnoreCase)) return wwPlayers[i];
            for (int i = 0; i < wwPlayers.Count; i++)
                if (name.Contains(wwPlayers[i].name)) return wwPlayers[i];
            return null;
        }

        private WwPlayer WwFindTargetFromJson(string reply, string key, List<string> allowed)
        {
            if (string.IsNullOrEmpty(reply)) return null;
            try
            {
                int lb = reply.IndexOf('{'); int rb = reply.LastIndexOf('}');
                if (lb >= 0 && rb > lb)
                {
                    JObject jo = JObject.Parse(reply.Substring(lb, rb - lb + 1));
                    string v = jo[key] == null ? "" : ((string)jo[key]).Trim();
                    for (int i = 0; i < allowed.Count; i++)
                        if (string.Equals(allowed[i], v, StringComparison.OrdinalIgnoreCase) || v.Contains(allowed[i]))
                            return WwFindByName(allowed[i]);
                }
            }
            catch { }
            return null;
        }

        // ================= 绘制「狼人杀」页面（page 33） =================
        private void DrawWerewolfPage(float top)
        {
            ApBg();
            BuildAppUi();
            ApiEnsureStyles();

            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;

            if (wwStage == 0)
            {
                DrawWwLobby(top, px, pw);
                return;
            }

            string sub = (wwStage == 1) ? ("第 " + wwDay + " 夜 · 天黑请闭眼")
                : (wwStage == 2 ? ("第 " + wwDay + " 天 · 白天发言")
                : (wwStage == 3 ? ("第 " + wwDay + " 天 · " + (wwInPk ? "PK 重投" : "放逐投票"))
                : (wwStage == 4 ? ("第 " + wwDay + " 天结束")
                : (wwStage == 6 ? "猎人发动技能"
                : (wwStage == 7 ? ("第 " + wwDay + " 天 · 平票 PK")
                : (wwStage == 8 ? "发表遗言" : (wwGoodWin ? "好人胜利" : "狼人胜利")))))));
            ApBack(top + 6f, "狼人杀", sub, delegate { page = 0; });

            // 右上角：重开（4 秒二次确认）+ 我的身份胶囊
            bool rstArm = Time.realtimeSinceStartup < wwResetConfirmUntil;
            float rstW = rstArm ? 64f : 42f;
            Rect rstR = new Rect(px + pw - 104f - rstW, top + 10f, rstW, 26f);
            ApFill(rstR, 13f, rstArm
                ? new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.22f)
                : (darkMode ? new Color(1f, 1f, 1f, 0.10f) : new Color(0f, 0f, 0f, 0.06f)));
            GUI.Label(rstR, rstArm ? "确认重开?" : "重开", St(10, rstArm ? WxAcc : WxSub, TextAnchor.MiddleCenter, true));
            if (GUI.Button(rstR, GUIContent.none, GUIStyle.none))
            {
                if (wwStage == 5 || rstArm) { wwResetConfirmUntil = 0f; WwResetToLobby(); return; }
                wwResetConfirmUntil = Time.realtimeSinceStartup + 4f;
            }

            WwPlayer me = WwMe();
            if (me != null)
            {
                string roleTxt = wwRoleVisible ? ("底牌:" + WwRoleName(me.role)) : "点击看底牌";
                Rect wr = new Rect(px + pw - 100f, top + 10f, 100f, 26f);
                ApFill(wr, 13f, new Color(WxAcc.r, WxAcc.g, WxAcc.b, darkMode ? 0.22f : 0.13f));
                GUI.Label(wr, roleTxt, St(10, WxAcc, TextAnchor.MiddleCenter, true));
                if (GUI.Button(wr, GUIContent.none, GUIStyle.none)) wwRoleVisible = !wwRoleVisible;
            }

            // 1) 顶部玩家席位条（6~8人紧凑排布，同心 SDF 发言红圈）
            float stripY = top + 58f;
            float stripH = 60f;
            ApCard(new Rect(px, stripY, pw, stripH));
            float slotW = (pw - 10f) / Mathf.Max(1, wwPlayers.Count);
            float avD = wwPlayers.Count >= 7 ? 26f : 30f;
            for (int i = 0; i < wwPlayers.Count; i++)
            {
                WwPlayer p = wwPlayers[i];
                float sx = px + 5f + i * slotW;
                float avX = Mathf.Round(sx + (slotW - avD) * 0.5f);
                float avY = Mathf.Round(stripY + 6f);
                Rect avR = new Rect(avX, avY, avD, avD);
                bool speaking = (wwStage == 2 && i == wwTurnIdx && p.alive)
                    || (wwStage == 7 && wwPkIdx >= 0 && wwPkIdx < wwPkList.Count && wwPkList[wwPkIdx] == p);

                Color oldC = GUI.color;
                if (!p.alive) GUI.color = new Color(1f, 1f, 1f, 0.32f);
                if (p.isMe) DrawWxAvatar(avR, null, p.name);
                else WxAvatarCircle(avR, p.ch, WxFloat);
                if (speaking)
                {
                    GUI.color = WxAcc;
                    GUI.DrawTexture(new Rect(avX - 2f, avY - 2f, avD + 4f, avD + 4f), GetUcSpeakerRingTex());
                }
                GUI.color = oldC;

                string lbl = (wwStage == 5) ? WwRoleName(p.role) : (p.alive ? WxClip(p.name, 4) : "出局");
                Color lblC = !p.alive ? WxDim : (speaking ? WxAcc : WxInk);
                GUI.Label(new Rect(sx, stripY + 38f, slotW, 18f), lbl, St(9, lblC, TextAnchor.MiddleCenter, speaking));
            }

            // 2) 中间场上记录流
            float footH = (wwStage == 3 || wwStage == 6 || (wwStage == 1 && wwWaitingMeNight)) ? 114f
                : ((wwStage == 5) ? 98f : 62f);
            float feedTop = stripY + stripH + 8f;
            float feedH = PanelRect.y + H - feedTop - footH - 16f;
            if (feedH < 90f) feedH = 90f;
            Rect feedR = new Rect(px, feedTop, pw, feedH);
            float cw = pw - 8f;

            GUIStyle sysSt = St(11, WxSub, TextAnchor.MiddleCenter, false);
            sysSt.wordWrap = true;
            GUIStyle secSt = St(11, WxAcc, TextAnchor.MiddleCenter, true);
            secSt.wordWrap = true;
            GUIStyle msgSt = St(12, WxInk, TextAnchor.UpperLeft, false);
            msgSt.wordWrap = true;

            float contentH = 8f;
            float[] hs = new float[wwLogs.Count];
            for (int i = 0; i < wwLogs.Count; i++)
            {
                WwLogEntry e = wwLogs[i];
                if (e.isSystem)
                {
                    float h = Mathf.Max(22f, (e.isSecret ? secSt : sysSt).CalcHeight(new GUIContent(e.text), cw - 24f) + 10f);
                    hs[i] = h;
                    contentH += h + 6f;
                }
                else
                {
                    float h = Mathf.Max(20f, msgSt.CalcHeight(new GUIContent(e.text), cw - 54f) + 4f) + 28f;
                    hs[i] = h;
                    contentH += h + 8f;
                }
            }
            if (wwBusy) contentH += 26f;

            if (wwScrollBottom)
            {
                wwFeedScroll.y = Mathf.Max(0f, contentH - feedH);
                wwScrollBottom = false;
            }
            wwFeedScroll = DragScroll("wwfeed", feedR, wwFeedScroll, contentH);
            wwFeedScroll = GUI.BeginScrollView(feedR, wwFeedScroll,
                new Rect(0f, 0f, cw, contentH), false, false, GUIStyle.none, GUIStyle.none);

            float y = 4f;
            for (int i = 0; i < wwLogs.Count; i++)
            {
                WwLogEntry e = wwLogs[i];
                float h = hs[i];
                if (e.isSystem)
                {
                    Color bgC = e.isSecret
                        ? new Color(WxAcc.r, WxAcc.g, WxAcc.b, darkMode ? 0.18f : 0.10f)
                        : (darkMode ? new Color(1f, 1f, 1f, 0.06f) : new Color(0f, 0f, 0f, 0.04f));
                    ApFill(new Rect(6f, y, cw - 12f, h), 9f, bgC);
                    GUI.Label(new Rect(14f, y, cw - 28f, h), e.text, e.isSecret ? secSt : sysSt);
                    y += h + 6f;
                }
                else
                {
                    ApCard(new Rect(0f, y, cw, h));
                    Rect av = new Rect(10f, y + 10f, 28f, 28f);
                    if (e.isMe) DrawWxAvatar(av, null, e.speaker);
                    else WxAvatarCircle(av, e.ch, WxFloat);
                    GUI.Label(new Rect(44f, y + 7f, cw - 116f, 18f), e.speaker,
                        St(12, e.isMe ? WxAcc : WxInk, TextAnchor.MiddleLeft, true));
                    if (!string.IsNullOrEmpty(e.tag))
                    {
                        Rect tr = new Rect(cw - 68f, y + 8f, 58f, 16f);
                        ApFill(tr, 8f, e.isSecret
                            ? new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.16f)
                            : (darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.05f)));
                        GUI.Label(tr, e.tag, St(9, e.isSecret ? WxAcc : WxSub, TextAnchor.MiddleCenter, e.isSecret));
                    }
                    GUI.Label(new Rect(44f, y + 26f, cw - 54f, h - 28f), e.text, msgSt);
                    y += h + 8f;
                }
            }
            if (wwBusy)
                GUI.Label(new Rect(10f, y + 2f, cw - 20f, 20f),
                    (string.IsNullOrEmpty(wwBusyLabel) ? "行动中" : wwBusyLabel) + "…",
                    St(11, WxSub, TextAnchor.MiddleLeft, false));
            GUI.EndScrollView();

            // 3) 底部操作区
            float fy = feedTop + feedH + 8f;
            if (!string.IsNullOrEmpty(wwErr))
                GUI.Label(new Rect(px, fy - 18f, pw, 16f), wwErr, St(10, WxAcc, TextAnchor.MiddleLeft, false));

            if (wwStage == 1)
            {
                DrawWwNightFooter(px, fy, pw, me);
            }
            else if (wwStage == 2)
            {
                bool myTurn = (!wwBusy && wwTurnIdx >= 0 && wwTurnIdx < wwPlayers.Count && wwPlayers[wwTurnIdx].isMe);
                if (myTurn)
                {
                    float btnW = 62f;
                    Rect inR = new Rect(px, fy + 6f, pw - btnW - 8f, 38f);
                    ApField(inR, 19f, true);
                    ApGhostTx(new Rect(inR.x + 12f, inR.y, inR.width - 24f, inR.height), "发表你的推理或身份发言…", wwInput);
                    bool enter = Event.current.type == EventType.KeyDown
                        && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter);
                    wwInput = GUI.TextField(new Rect(inR.x + 12f, inR.y + 8f, inR.width - 24f, 22f),
                        wwInput == null ? "" : wwInput, 120, apInput);
                    ApButton(new Rect(inR.xMax + 8f, fy + 6f, btnW, 38f), "发言", delegate { WwSubmitMySpeech(); }, true);
                    if (enter && !string.IsNullOrEmpty(wwInput)) { WwSubmitMySpeech(); Event.current.Use(); }
                }
                else
                {
                    ApCard(new Rect(px, fy + 6f, pw, 38f));
                    GUI.Label(new Rect(px, fy + 6f, pw, 38f),
                        wwBusy ? (wwBusyLabel + "…") : "等待发言…",
                        St(12, WxSub, TextAnchor.MiddleCenter, false));
                }
            }
            else if (wwStage == 3)
            {
                if (wwBusy)
                {
                    ApCard(new Rect(px, fy + 26f, pw, 40f));
                    GUI.Label(new Rect(px, fy + 26f, pw, 40f),
                        "正在收集投票（" + wwBusyLabel + "）…",
                        St(12, WxSub, TextAnchor.MiddleCenter, false));
                }
                else if (me != null && !me.alive)
                {
                    ApButton(new Rect(px, fy + 26f, pw, 40f), "你已出局 · 看市民投票", delegate
                    {
                        StartCoroutine(WwResolveVotesCo(null, true, wwGameGen));
                    }, true);
                }
                else
                {
                    GUI.Label(new Rect(px + 2f, fy, pw - 74f, 18f),
                        wwInPk ? "PK 重投 · 点选要放逐的人：" : "点选你要放逐的玩家：",
                        St(11, WxSub, TextAnchor.MiddleLeft, false));
                    Rect absR = new Rect(px + pw - 66f, fy - 2f, 66f, 22f);
                    ApFill(absR, 11f, darkMode ? new Color(1f, 1f, 1f, 0.10f) : new Color(0f, 0f, 0f, 0.06f));
                    GUI.Label(absR, "弃权", St(10, WxSub, TextAnchor.MiddleCenter, true));
                    if (GUI.Button(absR, GUIContent.none, GUIStyle.none)) WwCastMyVote(null);

                    List<WwPlayer> targets = new List<WwPlayer>();
                    if (wwInPk && wwPkList.Count > 0)
                    {
                        for (int i = 0; i < wwPkList.Count; i++)
                            if (wwPkList[i].alive && !wwPkList[i].isMe) targets.Add(wwPkList[i]);
                    }
                    else
                    {
                        for (int i = 0; i < wwPlayers.Count; i++)
                            if (wwPlayers[i].alive && !wwPlayers[i].isMe) targets.Add(wwPlayers[i]);
                    }
                    DrawWwTargetGrid(px, fy + 24f, pw, targets, delegate (WwPlayer tg) { WwCastMyVote(tg); });
                }
            }
            else if (wwStage == 4)
            {
                ApButton(new Rect(px, fy + 6f, pw, 40f), "天黑请闭眼 · 进入第 " + (wwDay + 1) + " 夜", delegate
                {
                    WwBeginNight(wwDay + 1);
                }, true);
            }
            else if (wwStage == 6)
            {
                GUI.Label(new Rect(px + 2f, fy, pw - 74f, 18f), "猎人技能 · 选择开枪带走的目标：",
                    St(11, WxAcc, TextAnchor.MiddleLeft, true));
                Rect skipR = new Rect(px + pw - 66f, fy - 2f, 66f, 22f);
                ApFill(skipR, 11f, darkMode ? new Color(1f, 1f, 1f, 0.10f) : new Color(0f, 0f, 0f, 0.06f));
                GUI.Label(skipR, "不开枪", St(10, WxSub, TextAnchor.MiddleCenter, true));
                if (GUI.Button(skipR, GUIContent.none, GUIStyle.none)) WwMeHunterShoot(null);

                List<WwPlayer> targets = new List<WwPlayer>();
                for (int i = 0; i < wwPlayers.Count; i++)
                    if (wwPlayers[i].alive && !wwPlayers[i].isMe) targets.Add(wwPlayers[i]);
                DrawWwTargetGrid(px, fy + 24f, pw, targets, delegate (WwPlayer tg) { WwMeHunterShoot(tg); });
            }
            else if (wwStage == 7)
            {
                bool myPk = (!wwBusy && wwPkIdx >= 0 && wwPkIdx < wwPkList.Count && wwPkList[wwPkIdx].isMe);
                if (myPk)
                {
                    float btnW = 64f;
                    Rect inR = new Rect(px, fy + 6f, pw - btnW - 8f, 38f);
                    ApField(inR, 19f, true);
                    ApGhostTx(new Rect(inR.x + 12f, inR.y, inR.width - 24f, inR.height), "平票 PK · 赶紧为自己辩解拉票…", wwInput);
                    bool enter = Event.current.type == EventType.KeyDown
                        && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter);
                    wwInput = GUI.TextField(new Rect(inR.x + 12f, inR.y + 8f, inR.width - 24f, 22f),
                        wwInput == null ? "" : wwInput, 120, apInput);
                    ApButton(new Rect(inR.xMax + 8f, fy + 6f, btnW, 38f), "辩解", delegate { WwSubmitMyPkSpeech(); }, true);
                    if (enter && !string.IsNullOrEmpty(wwInput)) { WwSubmitMyPkSpeech(); Event.current.Use(); }
                }
                else
                {
                    ApCard(new Rect(px, fy + 6f, pw, 38f));
                    GUI.Label(new Rect(px, fy + 6f, pw, 38f),
                        wwBusy ? (wwBusyLabel + "…") : "等待 PK 辩解…",
                        St(12, WxSub, TextAnchor.MiddleCenter, false));
                }
            }
            else if (wwStage == 8)
            {
                float btnW = 58f, skipW = 46f;
                Rect inR = new Rect(px, fy + 6f, pw - btnW - skipW - 12f, 38f);
                ApField(inR, 19f, true);
                ApGhostTx(new Rect(inR.x + 12f, inR.y, inR.width - 24f, inR.height), "你出局了，留一句遗言交代视角…", wwInput);
                bool enter = Event.current.type == EventType.KeyDown
                    && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter);
                wwInput = GUI.TextField(new Rect(inR.x + 12f, inR.y + 8f, inR.width - 24f, 22f),
                    wwInput == null ? "" : wwInput, 120, apInput);
                ApButton(new Rect(inR.xMax + 6f, fy + 6f, btnW, 38f), "发言", delegate { WwSubmitMyLastWords(false); }, true);
                ApButton(new Rect(inR.xMax + 6f + btnW + 6f, fy + 6f, skipW, 38f), "跳过", delegate { WwSubmitMyLastWords(true); }, false);
                if (enter && !string.IsNullOrEmpty(wwInput)) { WwSubmitMyLastWords(false); Event.current.Use(); }
            }
            else if (wwStage == 5)
            {
                float btnW = 60f;
                Rect inR = new Rect(px, fy + 2f, pw - btnW - 8f, 36f);
                ApField(inR, 18f, true);
                ApGhostTx(new Rect(inR.x + 12f, inR.y, inR.width - 24f, inR.height), "赛后复盘吐槽，市民会接茬…", wwInput);
                bool enter = Event.current.type == EventType.KeyDown
                    && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter);
                wwInput = GUI.TextField(new Rect(inR.x + 12f, inR.y + 7f, inR.width - 24f, 22f),
                    wwInput == null ? "" : wwInput, 100, apInput);
                ApButton(new Rect(inR.xMax + 8f, fy + 2f, btnW, 36f), "发送", delegate { WwSubmitAfterChat(); }, !wwBusy);
                if (enter && !wwBusy && !string.IsNullOrEmpty(wwInput)) { WwSubmitAfterChat(); Event.current.Use(); }

                float w3 = (pw - 12f) / 3f;
                ApButton(new Rect(px, fy + 44f, w3, 38f),
                    wwBusy ? "回复中…" : (wwAfterTalkDone ? "再听复盘" : "听市民复盘"),
                    delegate { if (!wwBusy) StartCoroutine(WwAfterTalkCo("", wwGameGen)); }, !wwBusy && !wwAfterTalkDone);
                string wwMemLbl = wwMemoBusy ? "写入中…" : (wwMemoSaved ? "已写入 ✓" : "写入记忆");
                ApButton(new Rect(px + w3 + 6f, fy + 44f, w3, 38f), wwMemLbl, delegate
                {
                    if (wwMemoBusy || wwMemoSaved) return;
                    wwMemoBusy = true;
                    List<AssetCharacter> cs = new List<AssetCharacter>();
                    for (int i = 0; i < wwPlayers.Count; i++)
                        if (!wwPlayers[i].isMe && wwPlayers[i].ch != null) cs.Add(wwPlayers[i].ch);
                    StartCoroutine(GameSaveMatchMemoryCo("狼人杀", cs, WwPublicHistoryText(), delegate (bool ok, string msg)
                    {
                        wwMemoBusy = false;
                        if (ok) { wwMemoSaved = true; WwAddSysLog(msg); }
                        else wwErr = msg;
                    }));
                }, false);
                ApButton(new Rect(px + (w3 + 6f) * 2f, fy + 44f, w3, 38f), "再来一局", delegate { WwResetToLobby(); }, true);
            }
        }

        private void DrawWwTargetGrid(float px, float y, float pw, List<WwPlayer> targets, Action<WwPlayer> onPick)
        {
            int cols = targets.Count <= 3 ? Mathf.Max(1, targets.Count) : 4;
            float bw = (pw - (cols - 1) * 6f) / cols;
            for (int i = 0; i < targets.Count; i++)
            {
                int r = i / cols, c = i % cols;
                WwPlayer tg = targets[i];
                Rect br = new Rect(px + c * (bw + 6f), y + r * 36f, bw, 30f);
                ApButton(br, WxClip(tg.name, 4), delegate { if (onPick != null) onPick(tg); }, false);
            }
        }

        private void DrawWwNightFooter(float px, float fy, float pw, WwPlayer me)
        {
            if (!wwWaitingMeNight)
            {
                ApCard(new Rect(px, fy + 6f, pw, 38f));
                GUI.Label(new Rect(px, fy + 6f, pw, 38f),
                    wwBusy ? ("天黑请闭眼 · " + wwBusyLabel + "…") : "夜晚结算中…",
                    St(12, WxSub, TextAnchor.MiddleCenter, false));
                return;
            }

            if (wwNightStep == 0)
            {
                GUI.Label(new Rect(px + 2f, fy, pw, 18f), "【狼人请睁眼】选择今晚要袭击的目标：",
                    St(11, WxAcc, TextAnchor.MiddleLeft, true));
                List<WwPlayer> prey = new List<WwPlayer>();
                for (int i = 0; i < wwPlayers.Count; i++)
                    if (wwPlayers[i].alive && wwPlayers[i].role != 1) prey.Add(wwPlayers[i]);
                DrawWwTargetGrid(px, fy + 24f, pw, prey, delegate (WwPlayer tg) { WwMePickWolfKill(tg); });
            }
            else if (wwNightStep == 1)
            {
                GUI.Label(new Rect(px + 2f, fy, pw, 18f), "【预言家请睁眼】选择今晚要查验身份的玩家：",
                    St(11, WxAcc, TextAnchor.MiddleLeft, true));
                List<WwPlayer> cands = new List<WwPlayer>();
                for (int i = 0; i < wwPlayers.Count; i++)
                    if (wwPlayers[i].alive && !wwPlayers[i].isMe) cands.Add(wwPlayers[i]);
                DrawWwTargetGrid(px, fy + 24f, pw, cands, delegate (WwPlayer tg) { WwMePickSeerCheck(tg); });
            }
            else if (wwNightStep == 2)
            {
                if (wwWitchPickPoison)
                {
                    GUI.Label(new Rect(px + 2f, fy, pw - 66f, 18f), "选择要使用毒药毒杀的玩家：",
                        St(11, WxAcc, TextAnchor.MiddleLeft, true));
                    Rect bkR = new Rect(px + pw - 58f, fy - 2f, 58f, 22f);
                    ApFill(bkR, 11f, darkMode ? new Color(1f, 1f, 1f, 0.10f) : new Color(0f, 0f, 0f, 0.06f));
                    GUI.Label(bkR, "返回", St(10, WxSub, TextAnchor.MiddleCenter, true));
                    if (GUI.Button(bkR, GUIContent.none, GUIStyle.none)) wwWitchPickPoison = false;

                    List<WwPlayer> cands = new List<WwPlayer>();
                    for (int i = 0; i < wwPlayers.Count; i++)
                        if (wwPlayers[i].alive && !wwPlayers[i].isMe) cands.Add(wwPlayers[i]);
                    DrawWwTargetGrid(px, fy + 24f, pw, cands, delegate (WwPlayer tg) { WwMeWitchPoison(tg); });
                }
                else
                {
                    string vName = wwNightKill != null ? wwNightKill.name : "无人";
                    bool canSave = wwWitchSaveLeft && wwNightKill != null && (wwDay == 1 || wwNightKill != me);
                    GUI.Label(new Rect(px + 2f, fy + 2f, pw, 20f),
                        "【女巫请睁眼】今晚被袭击的是：" + vName,
                        St(11, WxAcc, TextAnchor.MiddleLeft, true));
                    float w3 = (pw - 12f) / 3f;
                    ApButton(new Rect(px, fy + 32f, w3, 38f), canSave ? "用解药救" : "解药不可用",
                        delegate { if (canSave) WwMeWitchSave(); }, canSave);
                    ApButton(new Rect(px + w3 + 6f, fy + 32f, w3, 38f), wwWitchPoisonLeft ? "用毒药" : "毒药已用",
                        delegate { if (wwWitchPoisonLeft) wwWitchPickPoison = true; }, false);
                    ApButton(new Rect(px + (w3 + 6f) * 2f, fy + 32f, w3, 38f), "不用药",
                        delegate { WwMeWitchPass(); }, false);
                }
            }
        }

        private void DrawWwLobby(float top, float px, float pw)
        {
            ApBack(top + 6f, "狼人杀", "选 4~7 位市民开桌 · 完整昼夜与信息隔离", delegate { page = 0; });

            float viewTop = top + 60f;
            float footH = 56f;
            float viewH = PanelRect.y + H - viewTop - footH - 12f;
            if (viewH < 100f) viewH = 100f;
            Rect view = new Rect(px, viewTop, pw, viewH);
            float cw = pw - 8f;

            List<AssetCharacter> allPool = GameAllCitizensPool();
            List<AssetCharacter> pool = GameFilterCitizens(allPool, wwSearch, wwSelectedKeys);

            float contentH = 206f + Mathf.Max(1, pool.Count) * 52f + 16f;
            wwLobbyScroll = DragScroll("wwlobby", view, wwLobbyScroll, contentH);
            wwLobbyScroll = GUI.BeginScrollView(view, wwLobbyScroll,
                new Rect(0f, 0f, cw, contentH), false, false, GUIStyle.none, GUIStyle.none);

            float y = 2f;
            GUI.Label(new Rect(0f, y, cw, 18f), "入场奖池（微信零钱 · 余额 §" + WalletBalance() + "）", apGroup);
            y += 22f;
            ApSeg(new Rect(0f, y, cw, 28f), new string[] { "免费", "§20", "§50", "§100" },
                wwBetIdx, delegate (int idx) { wwBetIdx = idx; });
            y += 38f;

            GUI.Label(new Rect(0f, y, cw, 18f), "我的身份偏好", apGroup);
            y += 22f;
            ApSeg(new Rect(0f, y, cw, 28f), new string[] { "随机", "预言家", "女巫", "狼人", "平民" },
                wwPrefRole, delegate (int idx) { wwPrefRole = idx; });
            y += 38f;

            int tot = wwSelectedKeys.Count + 1;
            string cfgTag = (tot <= 5) ? "1狼1预1女2民" : (tot == 6 ? "2狼1预1女2民" : "2狼1预1女1猎");
            GUI.Label(new Rect(0f, y, cw, 18f),
                "选择市民（已选 " + wwSelectedKeys.Count + " 位 · 全镇共 " + allPool.Count + " 人 · " + cfgTag + "）", apGroup);
            y += 22f;
            wwSearch = DrawGameSearchBar(y, cw, wwSearch);
            y += 38f;

            if (pool.Count == 0)
            {
                ApCard(new Rect(0f, y, cw, 52f));
                GUI.Label(new Rect(14f, y, cw - 28f, 52f), "当前场景没有可邀请的市民，先进入存档吧", apSub);
            }
            else
            {
                for (int i = 0; i < pool.Count; i++)
                {
                    AssetCharacter c = pool[i];
                    string k = FileKeyOf(c);
                    bool on = wwSelectedKeys.Contains(k);
                    Rect rr = new Rect(0f, y, cw, 46f);
                    ApFill(new Rect(rr.x - 1f, rr.y - 1f, rr.width + 2f, rr.height + 2f), 13f, WxLine);
                    ApFill(rr, 12f, WxFloat);
                    WxAvatarCircle(new Rect(10f, y + 7f, 32f, 32f), c, WxFloat);
                    GUI.Label(new Rect(50f, y, cw - 90f, 46f), NameOf(c), apBody);
                    ApiRadio(rr, on, WxFloat);
                    if (GUI.Button(rr, GUIContent.none, GUIStyle.none))
                    {
                        if (on) wwSelectedKeys.Remove(k);
                        else if (wwSelectedKeys.Count < 7) wwSelectedKeys.Add(k);
                        else wwErr = "最多选 7 位市民（8 人局）";
                    }
                    y += 52f;
                }
            }
            GUI.EndScrollView();

            float fy = viewTop + viewH + 8f;
            if (!string.IsNullOrEmpty(wwErr))
                GUI.Label(new Rect(px, fy - 18f, pw, 16f), wwErr, St(10, WxAcc, TextAnchor.MiddleLeft, false));
            ApButton(new Rect(px, fy, pw, 42f),
                "天黑开局（" + (wwSelectedKeys.Count + 1) + " 人局）",
                delegate { WwStartGame(); }, true);
        }
    }
}
