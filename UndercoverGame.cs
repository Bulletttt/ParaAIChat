// UndercoverGame.cs —— 手机「游戏」文件夹首发小游戏：谁是卧底（page 30）
// 支持 3~5 位市民（加上你共 4~6 人；镇上人少时最少支持 2 位市民 = 3 人局）：
// - 真正的信息隔离：每个 AI 市民只收到自己的词牌，绝不知道另一张词牌是什么、也不知道自己是不是卧底
// - 40 组精选中文词对 + 支持自定义词对 + 可选微信零钱奖池（免费 / §20 / §50 / §100）
// - 完整流程：选人开桌 -> 秘密发牌 -> 轮流描述 -> 投票放逐 + 理由嘴炮 -> 胜负结算 + 赛后全员吐槽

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
        private class UcPlayer
        {
            public bool isMe = false;
            public AssetCharacter ch = null;
            public string name = "";
            public string word = "";
            public bool isSpy = false;
            public bool alive = true;
            public bool spokeThisRound = false;
        }

        private class UcLogEntry
        {
            public bool isSystem = false;
            public bool isMe = false;
            public AssetCharacter ch = null;
            public string speaker = "";
            public string tag = "";
            public string text = "";
        }

        // 40 组经典好玩中文词对（平民词, 卧底词）
        private static readonly string[,] UcWordPairs = new string[,]
        {
            { "牛奶", "豆浆" }, { "包子", "饺子" }, { "火锅", "麻辣烫" }, { "可乐", "雪碧" },
            { "奶茶", "咖啡" }, { "西瓜", "哈密瓜" }, { "苹果", "梨" }, { "薯片", "锅巴" },
            { "拉面", "米线" }, { "烤肉", "烧烤" }, { "猫", "老虎" }, { "狗", "狼" },
            { "蝴蝶", "蜜蜂" }, { "企鹅", "鸭子" }, { "兔子", "仓鼠" }, { "微信", "QQ" },
            { "蓝牙", "WiFi" }, { "空调", "电风扇" }, { "地铁", "高铁" }, { "自行车", "电动车" },
            { "耳机", "音响" }, { "眼镜", "隐形眼镜" }, { "口红", "唇膏" }, { "香水", "花露水" },
            { "洗发水", "沐浴露" }, { "牙膏", "洗面奶" }, { "沙发", "床" }, { "枕头", "抱枕" },
            { "雨伞", "雨衣" }, { "电影院", "KTV" }, { "健身房", "游泳馆" }, { "图书馆", "书店" },
            { "超市", "便利店" }, { "春节", "中秋节" }, { "吉他", "钢琴" }, { "画画", "拍照" },
            { "熬夜", "失眠" }, { "外卖", "堂食" }, { "发红包", "转账" }, { "朋友圈", "微博" }
        };

        // 0 = 选人开桌 / 1 = 描述发言 / 2 = 投票阶段 / 3 = 本轮出局公布 / 4 = 结算复盘
        private int ucStage = 0;
        private readonly HashSet<string> ucSelectedKeys = new HashSet<string>();
        private int ucBetIdx = 0; // 0=免费, 1=20, 2=50, 3=100
        private static readonly int[] UcBetOpts = new int[] { 0, 20, 50, 100 };
        private bool ucCustomWords = false;
        private string ucCustCiv = "";
        private string ucCustSpy = "";

        private readonly List<UcPlayer> ucPlayers = new List<UcPlayer>();
        private readonly List<UcLogEntry> ucLogs = new List<UcLogEntry>();
        private string ucCivWord = "";
        private string ucSpyWord = "";
        private int ucRound = 1;
        private int ucTurnIdx = 0;
        private int ucPrizePool = 0;
        private int ucMyBet = 0;
        private bool ucWordVisible = true;
        private bool ucBusy = false;
        private string ucThinkingName = "";
        private string ucInput = "";
        private string ucErr = "";
        private bool ucCivWin = false;
        private bool ucMeWin = false;
        private bool ucAfterTalkDone = false;
        private bool ucMemoBusy = false;
        private bool ucMemoSaved = false;
        private Vector2 ucLobbyScroll = Vector2.zero;
        private Vector2 ucFeedScroll = Vector2.zero;
        private bool ucScrollBottom = false;
        private int ucGameGen = 0;
        private float ucResetConfirmUntil = 0f;
        private string ucSearch = "";
        private readonly List<int> ucWordDeck = new List<int>();
        private int ucLastWordIdx = -1;
        private Texture2D ucRingTex = null;

        private Texture2D GetUcSpeakerRingTex()
        {
            if (ucRingTex != null) return ucRingTex;
            const int S = 64;
            Texture2D tex = new Texture2D(S, S, TextureFormat.ARGB32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            Color[] cols = new Color[S * S];
            float c = (S - 1) * 0.5f;
            float rOut = 31.2f;
            float rIn = 24.8f;
            for (int y = 0; y < S; y++)
            {
                for (int x = 0; x < S; x++)
                {
                    float dx = x - c;
                    float dy = y - c;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    float aOut = Mathf.Clamp01(rOut - d + 0.5f);
                    float aIn = Mathf.Clamp01(d - rIn + 0.5f);
                    float a = aOut * aIn;
                    cols[y * S + x] = new Color(1f, 1f, 1f, a);
                }
            }
            tex.SetPixels(cols);
            tex.Apply(false, true);
            ucRingTex = tex;
            return ucRingTex;
        }

        private int UcDrawWordIndex()
        {
            int n = UcWordPairs.GetLength(0);
            if (ucWordDeck.Count == 0)
            {
                for (int i = 0; i < n; i++) ucWordDeck.Add(i);
                for (int i = ucWordDeck.Count - 1; i > 0; i--)
                {
                    int j = UnityEngine.Random.Range(0, i + 1);
                    int tmp = ucWordDeck[i];
                    ucWordDeck[i] = ucWordDeck[j];
                    ucWordDeck[j] = tmp;
                }
                // 重新洗牌后避免第一张刚好撞上上一局刚抽过的词对
                if (ucWordDeck.Count > 1 && ucWordDeck[ucWordDeck.Count - 1] == ucLastWordIdx)
                {
                    int tmp = ucWordDeck[0];
                    ucWordDeck[0] = ucWordDeck[ucWordDeck.Count - 1];
                    ucWordDeck[ucWordDeck.Count - 1] = tmp;
                }
            }
            int pick = ucWordDeck[ucWordDeck.Count - 1];
            ucWordDeck.RemoveAt(ucWordDeck.Count - 1);
            ucLastWordIdx = pick;
            return pick;
        }

        private void OpenUndercoverGame()
        {
            if (members.Count == 0) Refresh();
            ucErr = "";
            if (ucStage == 0 && ucSelectedKeys.Count == 0)
            {
                // 默认自动勾选前 3 位非本人市民（加上你共 4 人开桌）
                int picked = 0;
                for (int i = 0; i < members.Count && picked < 3; i++)
                {
                    AssetCharacter c = members[i];
                    if (c == null || IsBoundSelf(c)) continue;
                    ucSelectedKeys.Add(FileKeyOf(c));
                    picked++;
                }
            }
            page = 30;
        }

        private void UcResetToLobby()
        {
            ucGameGen++;
            ucStage = 0;
            ucBusy = false;
            ucThinkingName = "";
            ucPlayers.Clear();
            ucLogs.Clear();
            ucInput = "";
            ucErr = "";
            ucAfterTalkDone = false;
            ucMemoBusy = false;
            ucMemoSaved = false;
        }

        private void UcAddSysLog(string text)
        {
            UcLogEntry e = new UcLogEntry();
            e.isSystem = true;
            e.text = text;
            ucLogs.Add(e);
            ucScrollBottom = true;
        }

        private void UcAddSpeechLog(UcPlayer p, string tag, string text)
        {
            UcLogEntry e = new UcLogEntry();
            e.isSystem = false;
            e.isMe = p.isMe;
            e.ch = p.ch;
            e.speaker = p.name;
            e.tag = tag;
            e.text = text;
            ucLogs.Add(e);
            ucScrollBottom = true;
        }

        private void UcStartGame()
        {
            ucErr = "";
            List<AssetCharacter> allPool = GameAllCitizensPool();
            List<AssetCharacter> picked = new List<AssetCharacter>();
            for (int i = 0; i < allPool.Count; i++)
            {
                AssetCharacter c = allPool[i];
                if (c != null && !IsBoundSelf(c) && ucSelectedKeys.Contains(FileKeyOf(c)))
                    picked.Add(c);
            }
            if (picked.Count < 2)
            {
                ucErr = "至少选 2 位市民一起玩（推荐 3~5 位）";
                return;
            }
            if (picked.Count > 5)
            {
                ucErr = "最多选 5 位市民（6 人局最热闹不拖沓）";
                return;
            }
            if (cfgKey == null || string.IsNullOrEmpty(cfgKey.Value) || cfgKey.Value.Trim().Length == 0)
            {
                ucErr = "请先在 设置 → 对话接口 填好 API Key";
                return;
            }

            string wCiv, wSpy;
            if (ucCustomWords)
            {
                wCiv = (ucCustCiv ?? "").Trim();
                wSpy = (ucCustSpy ?? "").Trim();
                if (wCiv.Length == 0 || wSpy.Length == 0 || wCiv == wSpy)
                {
                    ucErr = "自定义模式下请填写两个不同的词";
                    return;
                }
            }
            else
            {
                int idx = UcDrawWordIndex();
                bool swap = UnityEngine.Random.Range(0, 2) == 1;
                wCiv = swap ? UcWordPairs[idx, 1] : UcWordPairs[idx, 0];
                wSpy = swap ? UcWordPairs[idx, 0] : UcWordPairs[idx, 1];
            }

            // 赌注扣除（微信零钱）
            int bet = UcBetOpts[Mathf.Clamp(ucBetIdx, 0, UcBetOpts.Length - 1)];
            if (bet > 0)
            {
                string wErr;
                if (!WalletApplyDelta(-bet, "谁是卧底", "入场奖池", out wErr))
                {
                    ucErr = wErr;
                    return;
                }
            }

            ucGameGen++;
            ucPlayers.Clear();
            ucLogs.Clear();
            ucCivWord = wCiv;
            ucSpyWord = wSpy;
            ucMyBet = bet;
            ucPrizePool = bet * (picked.Count + 1);
            ucRound = 1;
            ucWordVisible = true;
            ucBusy = false;
            ucThinkingName = "";
            ucInput = "";
            ucAfterTalkDone = false;
            ucMemoBusy = false;
            ucMemoSaved = false;

            // 组装玩家列表并打乱发言顺序
            UcPlayer me = new UcPlayer();
            me.isMe = true;
            me.name = MeName;
            ucPlayers.Add(me);
            for (int i = 0; i < picked.Count; i++)
            {
                UcPlayer np = new UcPlayer();
                np.isMe = false;
                np.ch = picked[i];
                np.name = NameOf(picked[i]);
                ucPlayers.Add(np);
            }
            // 洗牌顺序
            for (int i = ucPlayers.Count - 1; i > 0; i--)
            {
                int j = UnityEngine.Random.Range(0, i + 1);
                UcPlayer tmp = ucPlayers[i];
                ucPlayers[i] = ucPlayers[j];
                ucPlayers[j] = tmp;
            }
            // 随机抽 1 位卧底
            int spyIdx = UnityEngine.Random.Range(0, ucPlayers.Count);
            for (int i = 0; i < ucPlayers.Count; i++)
            {
                ucPlayers[i].isSpy = (i == spyIdx);
                ucPlayers[i].word = ucPlayers[i].isSpy ? ucSpyWord : ucCivWord;
                ucPlayers[i].alive = true;
                ucPlayers[i].spokeThisRound = false;
            }

            UcAddSysLog("发牌完毕！本局共 " + ucPlayers.Count + " 人（含 1 名卧底）"
                + (ucPrizePool > 0 ? " · 奖池 §" + ucPrizePool : ""));
            UcBeginRound(1);
        }

        private void UcBeginRound(int round)
        {
            ucRound = round;
            ucStage = 1;
            ucTurnIdx = 0;
            for (int i = 0; i < ucPlayers.Count; i++) ucPlayers[i].spokeThisRound = false;
            UcAddSysLog("—— 第 " + ucRound + " 轮描述开始 ——");
            UcAdvanceTurn();
        }

        private void UcAdvanceTurn()
        {
            while (ucTurnIdx < ucPlayers.Count && (!ucPlayers[ucTurnIdx].alive || ucPlayers[ucTurnIdx].spokeThisRound))
                ucTurnIdx++;

            if (ucTurnIdx >= ucPlayers.Count)
            {
                // 全员描述完，进入投票阶段
                ucStage = 2;
                ucBusy = false;
                ucThinkingName = "";
                UcAddSysLog("全员发言完毕！请点选你怀疑是卧底的玩家投票：");
                return;
            }

            UcPlayer cur = ucPlayers[ucTurnIdx];
            if (cur.isMe)
            {
                ucBusy = false;
                ucThinkingName = "";
            }
            else
            {
                StartCoroutine(UcAiDescribeCo(cur, ucGameGen));
            }
        }

        private string UcPublicHistoryText()
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < ucLogs.Count; i++)
            {
                UcLogEntry e = ucLogs[i];
                if (e.isSystem) sb.Append("[系统] ").Append(e.text).Append('\n');
                else sb.Append(e.speaker).Append(string.IsNullOrEmpty(e.tag) ? "" : ("(" + e.tag + ")")).Append("：").Append(e.text).Append('\n');
            }
            return sb.ToString();
        }

        private string UcAliveNamesText()
        {
            List<string> ns = new List<string>();
            for (int i = 0; i < ucPlayers.Count; i++)
                if (ucPlayers[i].alive) ns.Add(ucPlayers[i].name);
            return string.Join("、", ns.ToArray());
        }

        // 每个 AI 市民只看到「自己的词牌」与「场上公开记录」，100% 信息隔离！
        private IEnumerator UcAiDescribeCo(UcPlayer p, int gen)
        {
            ucBusy = true;
            ucThinkingName = p.name;

            string sys = BuildPersonaSystem(p.ch, "谁是卧底 桌游 心理博弈");
            int iq = GameIqMode();
            string iqStrategy = (iq == 1)
                ? "【高智商博弈模式】\n"
                  + "- 发言前**务必先仔细分析前面所有人的描述**！\n"
                  + "- 如果你发现前面几个人描述的特征跟你的词【" + p.word + "】明显格格不入（比如大家说的都能随身戴、你拿的却是放桌上的），**立刻意识到你可能拿了卧底词**！此时**绝不要傻乎乎把和大家相反的独有特征说出来自爆**，而是顺着双方共有的模糊交集打太极（让人挑不出毛病）来藏住自己！\n"
                  + "- 如果你判断自己是平民，描述也要巧妙留三分余地，既让同类听懂，又不至于太直白让卧底抄作业。"
                : (iq == 2
                    ? "【轻松娱乐模式】按你的性格轻松随性地描述即可，不用太紧张。"
                    : "【人设智商博弈】\n"
                      + "- 发言前**先仔细听前面所有人的描述**，结合你人设里的智商和性格来决定怎么说：\n"
                      + "- 如果你人设聪明、冷静、敏锐或腹黑：一旦察觉你的词【" + p.word + "】和前面大家说的特征对不上（大概率你是卧底），**绝对不能说出明显冲突的特征自爆**！要机智地找双方共同点、用模棱两可的话顺着大家的话头混过去，甚至反咬别人；若你是平民也要藏一点锋芒。\n"
                      + "- 只有人设本来就是迷糊、憨憨或大条的角色，才可能偶尔说漏嘴。");

            List<LlmTurn> turns = new List<LlmTurn>();
            LlmTurn rule = new LlmTurn();
            rule.role = "system";
            rule.text = "【正在玩桌游：谁是卧底】\n"
                + "场上存活玩家：" + UcAliveNamesText() + "\n"
                + "你的秘密词牌是：【" + p.word + "】\n"
                + "注意：你并不知道自己是不是卧底，也不知道别人的词是什么。\n"
                + iqStrategy + "\n"
                + "输出规则：\n"
                + "1) 用一句简短自然的口语（8~28 字）描述，**绝对不能直接说出「" + p.word + "」里的任何一个字**！\n"
                + "2) 只输出这一句发言本身，不要加名字前缀、不要括号动作、句末不加句号。";
            turns.Add(rule);

            LlmTurn hist = new LlmTurn();
            hist.role = "user";
            hist.text = "【目前场上记录】\n" + UcPublicHistoryText()
                + "\n现在第 " + ucRound + " 轮轮到你（" + p.name + "）发言，请先在心里盘算好再直接说出你的一句话：";
            turns.Add(hist);

            string reply = null, err = null;
            yield return GameLlmCall(sys, turns,
                delegate (string r) { reply = r; },
                delegate (string e) { err = e; });
            // 若思考模型偶发吃光 token 空回，自动加倍 token 重试一次
            if (gen == ucGameGen && string.IsNullOrEmpty(reply))
            {
                int retryTok = Mathf.Clamp(GameMaxTokens() * 2, 2048, 8192);
                yield return LlmCallEx(cfgGameUseSubApi != null && cfgGameUseSubApi.Value, sys, turns, retryTok, GameTemp(),
                    delegate (string r) { reply = r; },
                    delegate (string e) { err = e; });
            }

            if (gen != ucGameGen) yield break;
            ucBusy = false;
            ucThinkingName = "";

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
            if (string.IsNullOrEmpty(line))
                line = "（接口空回，请在「游戏设置」把最大 Token 调大到 4096）";
            // 去掉模型可能误加的 "名字：" 前缀
            if (line.StartsWith(p.name + "：") || line.StartsWith(p.name + ":"))
                line = line.Substring(p.name.Length + 1).Trim();

            p.spokeThisRound = true;
            UcAddSpeechLog(p, "第" + ucRound + "轮", line);
            ucTurnIdx++;
            yield return new WaitForSecondsRealtime(0.45f);
            if (gen == ucGameGen) UcAdvanceTurn();
        }

        private void UcSubmitMyDescription()
        {
            if (ucStage != 1 || ucBusy) return;
            if (ucTurnIdx < 0 || ucTurnIdx >= ucPlayers.Count || !ucPlayers[ucTurnIdx].isMe) return;
            string txt = (ucInput ?? "").Trim();
            if (txt.Length == 0) return;

            UcPlayer me = ucPlayers[ucTurnIdx];
            // 防止不小心把词里的字直接发出去，温馨提醒但不死锁
            for (int i = 0; i < me.word.Length; i++)
            {
                char ch = me.word[i];
                if (!char.IsWhiteSpace(ch) && txt.IndexOf(ch) >= 0)
                {
                    ucErr = "描述里不能直接包含词牌里的「" + ch + "」字哦！";
                    return;
                }
            }
            ucErr = "";
            ucInput = "";
            me.spokeThisRound = true;
            UcAddSpeechLog(me, "第" + ucRound + "轮", txt);
            ucTurnIdx++;
            UcAdvanceTurn();
        }

        private void UcCastMyVote(UcPlayer target)
        {
            if (ucStage != 2 || ucBusy) return;
            if (target != null && (!target.alive || target.isMe)) return;
            StartCoroutine(UcResolveVotesCo(target, target == null, ucGameGen));
        }

        private IEnumerator UcResolveVotesCo(UcPlayer myVote, bool myAbstain, int gen)
        {
            ucBusy = true;
            Dictionary<string, int> tally = new Dictionary<string, int>();
            for (int i = 0; i < ucPlayers.Count; i++)
                if (ucPlayers[i].alive) tally[ucPlayers[i].name] = 0;

            // 记录玩家的票（支持弃权）
            UcPlayer me = null;
            for (int i = 0; i < ucPlayers.Count; i++) if (ucPlayers[i].isMe) me = ucPlayers[i];
            if (me != null && me.alive)
            {
                if (myAbstain || myVote == null)
                    UcAddSpeechLog(me, "弃权", "这轮信息太少，我先弃权观望");
                else
                {
                    tally[myVote.name] = tally[myVote.name] + 1;
                    UcAddSpeechLog(me, "投票", "我投给 " + myVote.name);
                }
            }

            // 每位存活的 AI 市民各自独立推理投票（允许弃权，且接口异常时自动弃权绝不乱盲投）
            string pubHist = UcPublicHistoryText();
            for (int i = 0; i < ucPlayers.Count; i++)
            {
                UcPlayer ai = ucPlayers[i];
                if (!ai.alive || ai.isMe) continue;
                ucThinkingName = ai.name + " 投票中";

                List<string> cands = new List<string>();
                for (int k = 0; k < ucPlayers.Count; k++)
                    if (ucPlayers[k].alive && ucPlayers[k] != ai) cands.Add(ucPlayers[k].name);

                string sys = BuildPersonaSystem(ai.ch, "谁是卧底 投票推理");
                List<LlmTurn> turns = new List<LlmTurn>();
                LlmTurn rule = new LlmTurn();
                rule.role = "system";
                rule.text = "【谁是卧底 · 投票阶段】\n"
                    + "你的秘密词牌是：【" + ai.word + "】。\n"
                    + "可投票对象（只能从这些人里选一个，或者填「弃权」，不能投自己）：" + string.Join("、", cands.ToArray()) + "、弃权\n"
                    + "规则：仅根据大家已说出的公开描述推理！如果有人描述明显与【" + ai.word + "】冲突，或措辞最敷衍可疑，就投给 ta；如果第 1 轮大家都很模糊实在看不出破绽，也可以选「弃权」观望一轮。\n"
                    + "严格只输出一行 JSON，不要代码块：{\"vote\":\"人名或弃权\",\"say\":\"一句 8~24 字的真实推理理由或嘴炮\"}";
                turns.Add(rule);

                LlmTurn u = new LlmTurn();
                u.role = "user";
                u.text = "【本局发言记录】\n" + pubHist + "\n请给出你的投票 JSON：";
                turns.Add(u);

                string reply = null, err = null;
                yield return GameLlmCall(sys, turns,
                    delegate (string r) { reply = r; },
                    delegate (string e) { err = e; });
                if (gen == ucGameGen && string.IsNullOrEmpty(reply))
                {
                    int retryTok = Mathf.Clamp(GameMaxTokens() * 2, 2048, 8192);
                    yield return LlmCallEx(cfgGameUseSubApi != null && cfgGameUseSubApi.Value, sys, turns, retryTok, GameTemp(),
                        delegate (string r) { reply = r; },
                        delegate (string e) { err = e; });
                }

                if (gen != ucGameGen) yield break;

                string pickName = null;
                bool aiAbstain = false;
                string say = "";
                if (!string.IsNullOrEmpty(reply))
                {
                    try
                    {
                        int lb = reply.IndexOf('{');
                        int rb = reply.LastIndexOf('}');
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
                // 接口失败或未解析出目标时：自动弃权，绝不再随机盲投制造“上帝视角”错觉！
                if (aiAbstain || string.IsNullOrEmpty(pickName))
                {
                    if (string.IsNullOrEmpty(say)) say = "这轮线索还不够明朗，我先弃权";
                    UcAddSpeechLog(ai, "弃权", say);
                }
                else
                {
                    if (string.IsNullOrEmpty(say)) say = "感觉 " + pickName + " 刚才的描述最可疑";
                    if (tally.ContainsKey(pickName)) tally[pickName] = tally[pickName] + 1;
                    UcAddSpeechLog(ai, "投 " + pickName, say);
                }
                yield return new WaitForSecondsRealtime(0.35f);
            }

            if (gen != ucGameGen) yield break;
            ucBusy = false;
            ucThinkingName = "";

            // 统计最高票
            int maxV = 0;
            List<UcPlayer> topList = new List<UcPlayer>();
            StringBuilder summary = new StringBuilder("票数统计：");
            bool first = true;
            for (int i = 0; i < ucPlayers.Count; i++)
            {
                UcPlayer p = ucPlayers[i];
                if (!p.alive) continue;
                int v = tally.ContainsKey(p.name) ? tally[p.name] : 0;
                if (!first) summary.Append(" · ");
                first = false;
                summary.Append(p.name).Append(" ").Append(v).Append("票");
                if (v > maxV) { maxV = v; topList.Clear(); topList.Add(p); }
                else if (v == maxV && v > 0) topList.Add(p);
            }
            UcAddSysLog(summary.ToString());

            if (maxV <= 0 || topList.Count != 1)
            {
                UcAddSysLog(maxV <= 0
                    ? "全员弃权！本轮无人出局，进入下一轮继续描述！"
                    : "平票！本轮无人出局，进入下一轮继续描述！");
                ucStage = 3;
                yield break;
            }

            UcPlayer outP = topList[0];
            outP.alive = false;
            UcAddSysLog(outP.name + " 被投票出局！身份揭晓：" + (outP.isSpy ? "【卧底】" : "【平民】"));

            // 判定胜负
            int aliveCnt = 0;
            bool spyAlive = false;
            for (int i = 0; i < ucPlayers.Count; i++)
            {
                if (!ucPlayers[i].alive) continue;
                aliveCnt++;
                if (ucPlayers[i].isSpy) spyAlive = true;
            }

            if (!spyAlive)
            {
                UcFinishGame(true);
            }
            else if (aliveCnt <= 2)
            {
                UcFinishGame(false);
            }
            else
            {
                // 如果玩家出局了，依然可以旁观或者继续下一轮
                ucStage = 3;
            }
        }

        private void UcFinishGame(bool civWin)
        {
            ucStage = 4;
            ucCivWin = civWin;
            UcPlayer me = null, spy = null;
            int civCnt = 0;
            for (int i = 0; i < ucPlayers.Count; i++)
            {
                if (ucPlayers[i].isMe) me = ucPlayers[i];
                if (ucPlayers[i].isSpy) spy = ucPlayers[i];
                else civCnt++;
            }
            ucMeWin = (me != null) && (civWin ? !me.isSpy : me.isSpy);

            UcAddSysLog("游戏结束！" + (civWin ? "【平民阵营胜利】" : "【卧底胜利】")
                + " · 卧底是 " + (spy != null ? spy.name : "?")
                + "（平民词：" + ucCivWord + " / 卧底词：" + ucSpyWord + "）");

            if (ucPrizePool > 0 && ucMeWin)
            {
                int reward = civWin ? Mathf.Max(ucMyBet, ucPrizePool / Mathf.Max(1, civCnt)) : ucPrizePool;
                string wErr;
                WalletApplyDelta(reward, "谁是卧底", civWin ? "平民胜利分奖" : "卧底独赢奖池", out wErr);
                UcAddSysLog("恭喜获胜！获得奖池奖金 +§" + reward + "（已转入微信零钱）");
            }
            else if (ucPrizePool > 0 && !ucMeWin)
            {
                UcAddSysLog("遗憾落败，入场费 §" + ucMyBet + " 归赢家所有~");
            }
        }

        // 赛后全员复盘吐槽（1 次 API 调用生成 2~3 条市民反应，省 token 又欢乐）
        private IEnumerator UcAfterTalkCo(int gen)
        {
            ucBusy = true;
            ucThinkingName = "市民复盘中";
            ucErr = "";

            StringBuilder names = new StringBuilder();
            UcPlayer spy = null;
            for (int i = 0; i < ucPlayers.Count; i++)
            {
                if (ucPlayers[i].isSpy) spy = ucPlayers[i];
                if (!ucPlayers[i].isMe)
                {
                    if (names.Length > 0) names.Append("、");
                    names.Append(ucPlayers[i].name);
                }
            }

            List<LlmTurn> turns = new List<LlmTurn>();
            LlmTurn u = new LlmTurn();
            u.role = "user";
            u.text = "你们刚在手机上玩完一局《谁是卧底》。\n"
                + "结果：" + (ucCivWin ? "平民胜" : "卧底胜") + "，卧底是 " + (spy != null ? spy.name : "?")
                + "，平民词【" + ucCivWord + "】，卧底词【" + ucSpyWord + "】。\n"
                + "参与市民：" + names.ToString() + "（玩家是 " + MeName + "）。\n"
                + "【本局记录】\n" + UcPublicHistoryText()
                + "\n请让 2~3 位市民各自说一句好笑真实的赛后复盘互损（每条 10~28 字，口语不加句号）：**市民之间也要互相吐槽、拆台或夸卧底演技**，绝不要把火力全集中到 " + MeName + " 一个人身上。\n"
                + "只输出 JSON 数组：[{\"who\":\"市民名\",\"text\":\"吐槽\"}]";
            turns.Add(u);

            string sysP = "你在写《Paralives》亲近市民玩完《谁是卧底》后的热闹复盘聊天，市民之间也会互相吐槽拆台，绝不集体针对玩家一人。";
            string reply = null, err = null;
            yield return GameLlmCall(sysP, turns,
                delegate (string r) { reply = r; },
                delegate (string e) { err = e; });
            if (gen == ucGameGen && string.IsNullOrEmpty(reply))
            {
                int retryTok = Mathf.Clamp(GameMaxTokens() * 2, 2048, 8192);
                yield return LlmCallEx(cfgGameUseSubApi != null && cfgGameUseSubApi.Value, sysP, turns, retryTok, GameTemp(),
                    delegate (string r) { reply = r; },
                    delegate (string e) { err = e; });
            }

            if (gen != ucGameGen) yield break;
            ucBusy = false;
            ucThinkingName = "";

            int added = 0;
            if (!string.IsNullOrEmpty(reply))
            {
                try
                {
                    int lb = reply.IndexOf('[');
                    int rb = reply.LastIndexOf(']');
                    if (lb >= 0 && rb > lb)
                    {
                        JArray arr = JArray.Parse(reply.Substring(lb, rb - lb + 1));
                        for (int i = 0; i < arr.Count && i < 4; i++)
                        {
                            string who = arr[i]["who"] == null ? "" : ((string)arr[i]["who"]).Trim();
                            string tx = arr[i]["text"] == null ? "" : WxCleanEmoji(((string)arr[i]["text"]).Trim());
                            if (tx.Length == 0) continue;
                            UcPlayer fp = null;
                            for (int k = 0; k < ucPlayers.Count; k++)
                                if (!ucPlayers[k].isMe && ucPlayers[k].name == who) { fp = ucPlayers[k]; break; }
                            if (fp != null) { UcAddSpeechLog(fp, "赛后", tx); added++; }
                        }
                    }
                }
                catch { }
            }
            if (added > 0) ucAfterTalkDone = true;
            else ucErr = "复盘接口空回，请在「游戏设置」调大最大 Token 后重试";
        }

        // 赛后玩家发言，1~2 位市民自然接茬互动
        private void UcSubmitAfterChat()
        {
            if (ucStage != 4 || ucBusy) return;
            string txt = (ucInput ?? "").Trim();
            if (txt.Length == 0) return;
            UcPlayer me = null;
            for (int i = 0; i < ucPlayers.Count; i++) if (ucPlayers[i].isMe) { me = ucPlayers[i]; break; }
            if (me == null) return;
            ucErr = "";
            ucInput = "";
            UcAddSpeechLog(me, "赛后", txt);
            StartCoroutine(UcAfterReplyCo(txt, ucGameGen));
        }

        private IEnumerator UcAfterReplyCo(string myMsg, int gen)
        {
            ucBusy = true;
            ucThinkingName = "市民接话中";
            ucErr = "";

            StringBuilder names = new StringBuilder();
            UcPlayer spy = null;
            for (int i = 0; i < ucPlayers.Count; i++)
            {
                if (ucPlayers[i].isSpy) spy = ucPlayers[i];
                if (!ucPlayers[i].isMe)
                {
                    if (names.Length > 0) names.Append("、");
                    names.Append(ucPlayers[i].name);
                }
            }

            List<LlmTurn> turns = new List<LlmTurn>();
            LlmTurn u = new LlmTurn();
            u.role = "user";
            u.text = "你们刚玩完一局《谁是卧底》，正在赛后闲聊复盘。\n"
                + "结果：" + (ucCivWin ? "平民胜" : "卧底胜") + "，卧底是 " + (spy != null ? spy.name : "?")
                + "，平民词【" + ucCivWord + "】，卧底词【" + ucSpyWord + "】。\n"
                + "参与市民：" + names.ToString() + "（玩家是 " + MeName + "）。\n"
                + "【本局及赛后记录】\n" + UcPublicHistoryText()
                + "\n" + MeName + " 刚刚在赛后说：「" + myMsg + "」\n"
                + "请让 1~2 位市民顺着 " + MeName + " 刚才说的话自然接茬（每条 8~28 字，口语不加句号）：可以互相打趣、顺势吐槽其他市民、或有人帮 " + MeName + " 说话撑腰，绝不要全员一窝蜂围攻针对 " + MeName + "。\n"
                + "只输出 JSON 数组：[{\"who\":\"市民名\",\"text\":\"回复\"}]";
            turns.Add(u);

            string sysP = "你在写《Paralives》亲近市民玩完《谁是卧底》后和玩家的热闹复盘聊天，有来有回、不集体针对玩家一人。";
            string reply = null, err = null;
            yield return GameLlmCall(sysP, turns,
                delegate (string r) { reply = r; },
                delegate (string e) { err = e; });
            if (gen == ucGameGen && string.IsNullOrEmpty(reply))
            {
                int retryTok = Mathf.Clamp(GameMaxTokens() * 2, 2048, 8192);
                yield return LlmCallEx(cfgGameUseSubApi != null && cfgGameUseSubApi.Value, sysP, turns, retryTok, GameTemp(),
                    delegate (string r) { reply = r; },
                    delegate (string e) { err = e; });
            }

            if (gen != ucGameGen) yield break;
            ucBusy = false;
            ucThinkingName = "";

            int added = 0;
            if (!string.IsNullOrEmpty(reply))
            {
                try
                {
                    int lb = reply.IndexOf('[');
                    int rb = reply.LastIndexOf(']');
                    if (lb >= 0 && rb > lb)
                    {
                        JArray arr = JArray.Parse(reply.Substring(lb, rb - lb + 1));
                        for (int i = 0; i < arr.Count && i < 3; i++)
                        {
                            string who = arr[i]["who"] == null ? "" : ((string)arr[i]["who"]).Trim();
                            string tx = arr[i]["text"] == null ? "" : WxCleanEmoji(((string)arr[i]["text"]).Trim());
                            if (tx.Length == 0) continue;
                            UcPlayer fp = null;
                            for (int k = 0; k < ucPlayers.Count; k++)
                                if (!ucPlayers[k].isMe && ucPlayers[k].name == who) { fp = ucPlayers[k]; break; }
                            if (fp != null) { UcAddSpeechLog(fp, "赛后", tx); added++; }
                        }
                    }
                }
                catch { }
            }
            if (added == 0 && !string.IsNullOrEmpty(err))
                ucErr = err;
        }

        // ================= 绘制「谁是卧底」页面（page 30） =================
        private void DrawUndercoverPage(float top)
        {
            ApBg();
            BuildAppUi();
            ApiEnsureStyles();

            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;

            if (ucStage == 0)
            {
                DrawUcLobby(top, px, pw);
                return;
            }

            // 顶部栏：点返回保留当前对局进度（切去改设置或回微信回来还能继续玩）；想重开点右上角「重开」
            string sub = (ucStage == 1) ? ("第 " + ucRound + " 轮 · 描述阶段")
                : (ucStage == 2 ? ("第 " + ucRound + " 轮 · 投票找卧底")
                : (ucStage == 3 ? ("第 " + ucRound + " 轮结束") : (ucCivWin ? "平民胜利" : "卧底胜利")));
            ApBack(top + 6f, "谁是卧底", sub, delegate { page = 0; });

            // 右上角：重开按钮（对局中需二次确认防手滑）+ 我的词牌胶囊（点击可隐藏/显示防剧透）
            bool ucRstArm = Time.realtimeSinceStartup < ucResetConfirmUntil;
            float rstW = ucRstArm ? 64f : 42f;
            Rect rstR = new Rect(px + pw - 112f - rstW, top + 10f, rstW, 26f);
            ApFill(rstR, 13f, ucRstArm
                ? new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.22f)
                : (darkMode ? new Color(1f, 1f, 1f, 0.10f) : new Color(0f, 0f, 0f, 0.06f)));
            GUI.Label(rstR, ucRstArm ? "确认重开?" : "重开", St(10, ucRstArm ? WxAcc : WxSub, TextAnchor.MiddleCenter, true));
            if (GUI.Button(rstR, GUIContent.none, GUIStyle.none))
            {
                if (ucStage == 4 || ucRstArm) { ucResetConfirmUntil = 0f; UcResetToLobby(); return; }
                ucResetConfirmUntil = Time.realtimeSinceStartup + 4f;
            }

            UcPlayer me = null;
            for (int i = 0; i < ucPlayers.Count; i++) if (ucPlayers[i].isMe) me = ucPlayers[i];
            if (me != null)
            {
                string wordTxt = ucWordVisible ? ("词牌：" + me.word) : "点击看词牌";
                Rect wr = new Rect(px + pw - 108f, top + 10f, 108f, 26f);
                ApFill(wr, 13f, new Color(WxAcc.r, WxAcc.g, WxAcc.b, darkMode ? 0.22f : 0.13f));
                GUI.Label(wr, wordTxt, St(11, WxAcc, TextAnchor.MiddleCenter, true));
                if (GUI.Button(wr, GUIContent.none, GUIStyle.none)) ucWordVisible = !ucWordVisible;
            }

            // 1) 玩家席位条（圆头像 + 名字 + 存活/发言中/出局状态）
            float stripY = top + 58f;
            float stripH = 62f;
            ApCard(new Rect(px, stripY, pw, stripH));
            float slotW = (pw - 12f) / Mathf.Max(1, ucPlayers.Count);
            for (int i = 0; i < ucPlayers.Count; i++)
            {
                UcPlayer p = ucPlayers[i];
                float sx = px + 6f + i * slotW;
                float avD = 32f;
                float avX = Mathf.Round(sx + (slotW - avD) * 0.5f);
                float avY = Mathf.Round(stripY + 6f);
                Rect avR = new Rect(avX, avY, avD, avD);
                bool speaking = (ucStage == 1 && i == ucTurnIdx && p.alive);

                Color oldC = GUI.color;
                if (!p.alive) GUI.color = new Color(1f, 1f, 1f, 0.36f);
                if (p.isMe) DrawWxAvatar(avR, null, p.name);
                else WxAvatarCircle(avR, p.ch, WxFloat);
                if (speaking)
                {
                    GUI.color = WxAcc;
                    GUI.DrawTexture(new Rect(avX - 2f, avY - 2f, avD + 4f, avD + 4f), GetUcSpeakerRingTex());
                }
                GUI.color = oldC;

                string lbl = p.alive ? WxClip(p.name, 6) : "出局";
                Color lblC = !p.alive ? WxDim : (speaking ? WxAcc : WxInk);
                GUI.Label(new Rect(sx, stripY + 40f, slotW, 18f), lbl, St(10, lblC, TextAnchor.MiddleCenter, speaking));
            }

            // 2) 中间场上发言记录流
            float footH = (ucStage == 2) ? 108f : ((ucStage == 4) ? 98f : 62f);
            float feedTop = stripY + stripH + 8f;
            float feedH = PanelRect.y + H - feedTop - footH - 16f;
            if (feedH < 90f) feedH = 90f;
            Rect feedR = new Rect(px, feedTop, pw, feedH);
            float cw = pw - 8f;

            GUIStyle sysSt = St(11, WxSub, TextAnchor.MiddleCenter, false);
            sysSt.wordWrap = true;
            GUIStyle msgSt = St(12, WxInk, TextAnchor.UpperLeft, false);
            msgSt.wordWrap = true;

            float contentH = 8f;
            float[] heights = new float[ucLogs.Count];
            for (int i = 0; i < ucLogs.Count; i++)
            {
                UcLogEntry e = ucLogs[i];
                if (e.isSystem)
                {
                    float h = Mathf.Max(22f, sysSt.CalcHeight(new GUIContent(e.text), cw - 20f) + 8f);
                    heights[i] = h;
                    contentH += h + 6f;
                }
                else
                {
                    float h = Mathf.Max(20f, msgSt.CalcHeight(new GUIContent(e.text), cw - 54f) + 4f) + 28f;
                    heights[i] = h;
                    contentH += h + 8f;
                }
            }
            if (ucBusy) contentH += 26f;

            if (ucScrollBottom)
            {
                ucFeedScroll.y = Mathf.Max(0f, contentH - feedH);
                ucScrollBottom = false;
            }
            ucFeedScroll = DragScroll("ucfeed", feedR, ucFeedScroll, contentH);
            ucFeedScroll = GUI.BeginScrollView(feedR, ucFeedScroll,
                new Rect(0f, 0f, cw, contentH), false, false, GUIStyle.none, GUIStyle.none);

            float y = 4f;
            for (int i = 0; i < ucLogs.Count; i++)
            {
                UcLogEntry e = ucLogs[i];
                float h = heights[i];
                if (e.isSystem)
                {
                    ApFill(new Rect(8f, y, cw - 16f, h), 9f,
                        darkMode ? new Color(1f, 1f, 1f, 0.06f) : new Color(0f, 0f, 0f, 0.04f));
                    GUI.Label(new Rect(14f, y, cw - 28f, h), e.text, sysSt);
                    y += h + 6f;
                }
                else
                {
                    ApCard(new Rect(0f, y, cw, h));
                    Rect av = new Rect(10f, y + 10f, 28f, 28f);
                    if (e.isMe) DrawWxAvatar(av, null, e.speaker);
                    else WxAvatarCircle(av, e.ch, WxFloat);
                    GUI.Label(new Rect(44f, y + 7f, cw - 110f, 18f), e.speaker,
                        St(12, e.isMe ? WxAcc : WxInk, TextAnchor.MiddleLeft, true));
                    if (!string.IsNullOrEmpty(e.tag))
                    {
                        Rect tr = new Rect(cw - 62f, y + 8f, 52f, 16f);
                        ApFill(tr, 8f, darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.05f));
                        GUI.Label(tr, e.tag, St(9, WxSub, TextAnchor.MiddleCenter, false));
                    }
                    GUI.Label(new Rect(44f, y + 26f, cw - 54f, h - 28f), e.text, msgSt);
                    y += h + 8f;
                }
            }
            if (ucBusy)
            {
                GUI.Label(new Rect(10f, y + 2f, cw - 20f, 20f),
                    (string.IsNullOrEmpty(ucThinkingName) ? "思考中" : ucThinkingName) + "…",
                    St(11, WxSub, TextAnchor.MiddleLeft, false));
            }
            GUI.EndScrollView();

            // 3) 底部操作区（按阶段切换）
            float fy = feedTop + feedH + 8f;
            if (!string.IsNullOrEmpty(ucErr))
                GUI.Label(new Rect(px, fy - 18f, pw, 16f), ucErr, St(10, WxAcc, TextAnchor.MiddleLeft, false));

            if (ucStage == 1)
            {
                bool myTurn = (!ucBusy && ucTurnIdx >= 0 && ucTurnIdx < ucPlayers.Count && ucPlayers[ucTurnIdx].isMe);
                if (myTurn)
                {
                    float btnW = 64f;
                    Rect inR = new Rect(px, fy + 6f, pw - btnW - 8f, 38f);
                    ApField(inR, 19f, true);
                    ApGhostTx(new Rect(inR.x + 12f, inR.y, inR.width - 24f, inR.height), "用一句话描述你的词…", ucInput);
                    bool enter = Event.current.type == EventType.KeyDown
                        && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter);
                    ucInput = GUI.TextField(new Rect(inR.x + 12f, inR.y + 8f, inR.width - 24f, 22f),
                        ucInput == null ? "" : ucInput, 80, apInput);
                    ApButton(new Rect(inR.xMax + 8f, fy + 6f, btnW, 38f), "发言", delegate { UcSubmitMyDescription(); }, true);
                    if (enter && !string.IsNullOrEmpty(ucInput)) UcSubmitMyDescription();
                }
                else
                {
                    ApCard(new Rect(px, fy + 6f, pw, 38f));
                    GUI.Label(new Rect(px, fy + 6f, pw, 38f),
                        ucBusy ? ("等待 " + ucThinkingName + " 发言…") : "准备中…",
                        St(12, WxSub, TextAnchor.MiddleCenter, false));
                }
            }
            else if (ucStage == 2)
            {
                if (ucBusy)
                {
                    ApCard(new Rect(px, fy + 26f, pw, 40f));
                    GUI.Label(new Rect(px, fy + 26f, pw, 40f),
                        "正在收集市民投票（" + ucThinkingName + "）…",
                        St(12, WxSub, TextAnchor.MiddleCenter, false));
                }
                else if (me != null && !me.alive)
                {
                    ApButton(new Rect(px, fy + 26f, pw, 40f), "你已出局 · 看市民投票", delegate
                    {
                        StartCoroutine(UcResolveVotesCo(null, true, ucGameGen));
                    }, true);
                }
                else
                {
                    GUI.Label(new Rect(px + 2f, fy, pw - 74f, 18f), "点击你要投票放逐的人：",
                        St(11, WxSub, TextAnchor.MiddleLeft, false));
                    Rect absR = new Rect(px + pw - 66f, fy - 2f, 66f, 22f);
                    ApFill(absR, 11f, darkMode ? new Color(1f, 1f, 1f, 0.10f) : new Color(0f, 0f, 0f, 0.06f));
                    GUI.Label(absR, "弃权", St(10, WxSub, TextAnchor.MiddleCenter, true));
                    if (GUI.Button(absR, GUIContent.none, GUIStyle.none)) UcCastMyVote(null);

                    List<UcPlayer> targets = new List<UcPlayer>();
                    for (int i = 0; i < ucPlayers.Count; i++)
                        if (ucPlayers[i].alive && !ucPlayers[i].isMe) targets.Add(ucPlayers[i]);
                    int cols = Mathf.Min(3, Mathf.Max(1, targets.Count));
                    float bw = (pw - (cols - 1) * 6f) / cols;
                    for (int i = 0; i < targets.Count; i++)
                    {
                        int r = i / cols, c = i % cols;
                        UcPlayer tg = targets[i];
                        Rect br = new Rect(px + c * (bw + 6f), fy + 24f + r * 36f, bw, 30f);
                        ApButton(br, WxClip(tg.name, 5), delegate { UcCastMyVote(tg); }, false);
                    }
                }
            }
            else if (ucStage == 3)
            {
                ApButton(new Rect(px, fy + 6f, pw, 40f), "开始第 " + (ucRound + 1) + " 轮描述", delegate
                {
                    UcBeginRound(ucRound + 1);
                }, true);
            }
            else if (ucStage == 4)
            {
                // 赛后玩家聊天输入栏（想吐槽/辩解/复盘随时发，市民会接茬）
                float btnW = 60f;
                Rect inR = new Rect(px, fy + 2f, pw - btnW - 8f, 36f);
                ApField(inR, 18f, true);
                ApGhostTx(new Rect(inR.x + 12f, inR.y, inR.width - 24f, inR.height), "赛后说两句（吐槽、甩锅、复盘）…", ucInput);
                bool enter = Event.current.type == EventType.KeyDown
                    && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter);
                ucInput = GUI.TextField(new Rect(inR.x + 12f, inR.y + 7f, inR.width - 24f, 22f),
                    ucInput == null ? "" : ucInput, 100, apInput);
                ApButton(new Rect(inR.xMax + 8f, fy + 2f, btnW, 36f), "发送", delegate { UcSubmitAfterChat(); }, !ucBusy);
                if (enter && !ucBusy && !string.IsNullOrEmpty(ucInput)) { UcSubmitAfterChat(); Event.current.Use(); }

                float w3 = (pw - 12f) / 3f;
                ApButton(new Rect(px, fy + 44f, w3, 38f),
                    ucBusy ? "回复中…" : (ucAfterTalkDone ? "再听吐槽" : "听市民吐槽"),
                    delegate
                    {
                        if (!ucBusy) StartCoroutine(UcAfterTalkCo(ucGameGen));
                    }, !ucBusy && !ucAfterTalkDone);
                string ucMemLbl = ucMemoBusy ? "写入中…" : (ucMemoSaved ? "已写入 ✓" : "写入记忆");
                ApButton(new Rect(px + w3 + 6f, fy + 44f, w3, 38f), ucMemLbl, delegate
                {
                    if (ucMemoBusy || ucMemoSaved) return;
                    ucMemoBusy = true;
                    List<AssetCharacter> cs = new List<AssetCharacter>();
                    for (int i = 0; i < ucPlayers.Count; i++)
                        if (!ucPlayers[i].isMe && ucPlayers[i].ch != null) cs.Add(ucPlayers[i].ch);
                    StartCoroutine(GameSaveMatchMemoryCo("谁是卧底", cs, UcPublicHistoryText(), delegate (bool ok, string msg)
                    {
                        ucMemoBusy = false;
                        if (ok) { ucMemoSaved = true; UcAddSysLog(msg); }
                        else ucErr = msg;
                    }));
                }, false);
                ApButton(new Rect(px + (w3 + 6f) * 2f, fy + 44f, w3, 38f), "再来一局", delegate
                {
                    UcResetToLobby();
                }, true);
            }
        }

        private void DrawUcLobby(float top, float px, float pw)
        {
            ApBack(top + 6f, "谁是卧底", "选 3~5 位市民开桌 · 真正信息隔离", delegate { page = 0; });

            float viewTop = top + 60f;
            float footH = 56f;
            float viewH = PanelRect.y + H - viewTop - footH - 12f;
            if (viewH < 100f) viewH = 100f;
            Rect view = new Rect(px, viewTop, pw, viewH);
            float cw = pw - 8f;

            // 收集全镇市民 + 按名字搜索过滤
            List<AssetCharacter> allPool = GameAllCitizensPool();
            List<AssetCharacter> pool = GameFilterCitizens(allPool, ucSearch, ucSelectedKeys);

            float customExtra = ucCustomWords ? 92f : 0f;
            float contentH = 206f + customExtra + Mathf.Max(1, pool.Count) * 52f + 16f;
            ucLobbyScroll = DragScroll("uclobby", view, ucLobbyScroll, contentH);
            ucLobbyScroll = GUI.BeginScrollView(view, ucLobbyScroll,
                new Rect(0f, 0f, cw, contentH), false, false, GUIStyle.none, GUIStyle.none);

            float y = 2f;
            // 1) 奖池赌注
            GUI.Label(new Rect(0f, y, cw, 18f), "入场奖池（微信零钱 · 余额 §" + WalletBalance() + "）", apGroup);
            y += 22f;
            ApSeg(new Rect(0f, y, cw, 28f), new string[] { "免费", "§20", "§50", "§100" },
                ucBetIdx, delegate (int idx) { ucBetIdx = idx; });
            y += 38f;

            // 2) 词库模式
            GUI.Label(new Rect(0f, y, cw, 18f), "词库模式", apGroup);
            y += 22f;
            ApSeg(new Rect(0f, y, cw, 28f), new string[] { "随机词库（40组）", "自定义词对" },
                ucCustomWords ? 1 : 0, delegate (int idx) { ucCustomWords = (idx == 1); });
            y += 36f;

            if (ucCustomWords)
            {
                ApCard(new Rect(0f, y, cw, 84f));
                float hw = (cw - 36f) * 0.5f;
                GUI.Label(new Rect(14f, y + 10f, hw, 16f), "平民词", apSub);
                GUI.Label(new Rect(22f + hw, y + 10f, hw, 16f), "卧底词", apSub);
                ApField(new Rect(14f, y + 32f, hw, 36f), 8f, false);
                ucCustCiv = GUI.TextField(new Rect(22f, y + 38f, hw - 16f, 24f), ucCustCiv ?? "", 16, apInput);
                ApField(new Rect(22f + hw, y + 32f, hw, 36f), 8f, false);
                ucCustSpy = GUI.TextField(new Rect(30f + hw, y + 38f, hw - 16f, 24f), ucCustSpy ?? "", 16, apInput);
                y += 92f;
            }

            // 3) 选择参与市民（支持全镇市民 + 搜索）
            GUI.Label(new Rect(0f, y, cw, 18f),
                "选择市民（已选 " + ucSelectedKeys.Count + " 位 · 全镇共 " + allPool.Count + " 人）", apGroup);
            y += 22f;
            ucSearch = DrawGameSearchBar(y, cw, ucSearch);
            y += 38f;

            if (pool.Count == 0)
            {
                ApCard(new Rect(0f, y, cw, 52f));
                GUI.Label(new Rect(14f, y, cw - 28f, 52f), "当前场景没有可邀请的市民，先进入存档吧", apSub);
                y += 60f;
            }
            else
            {
                for (int i = 0; i < pool.Count; i++)
                {
                    AssetCharacter c = pool[i];
                    string k = FileKeyOf(c);
                    bool on = ucSelectedKeys.Contains(k);
                    Rect rr = new Rect(0f, y, cw, 46f);
                    ApFill(new Rect(rr.x - 1f, rr.y - 1f, rr.width + 2f, rr.height + 2f), 13f, WxLine);
                    ApFill(rr, 12f, WxFloat);
                    WxAvatarCircle(new Rect(10f, y + 7f, 32f, 32f), c, WxFloat);
                    GUI.Label(new Rect(50f, y, cw - 90f, 46f), NameOf(c), apBody);
                    ApiRadio(rr, on, WxFloat);
                    if (GUI.Button(rr, GUIContent.none, GUIStyle.none))
                    {
                        if (on) ucSelectedKeys.Remove(k);
                        else if (ucSelectedKeys.Count < 5) ucSelectedKeys.Add(k);
                        else ucErr = "最多选 5 位市民（6 人局）";
                    }
                    y += 52f;
                }
            }
            GUI.EndScrollView();

            // 底部开局按钮
            float fy = viewTop + viewH + 8f;
            if (!string.IsNullOrEmpty(ucErr))
                GUI.Label(new Rect(px, fy - 18f, pw, 16f), ucErr, St(10, WxAcc, TextAnchor.MiddleLeft, false));
            ApButton(new Rect(px, fy, pw, 42f),
                "发牌开局（" + (ucSelectedKeys.Count + 1) + " 人局）",
                delegate { UcStartGame(); }, true);
        }
    }
}
