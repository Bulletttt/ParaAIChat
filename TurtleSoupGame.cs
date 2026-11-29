// TurtleSoupGame.cs —— 「游戏」文件夹通用设置（page 31）+ 完整版「海龟汤」（page 32）
// 1) 游戏设置（page 31）：自由配置单轮最大 Token、Temperature 温度、AI 策略智商档位、主/副 API 切换
// 2) 海龟汤（page 32）：15 道精选经典汤 + AI 现编无限新汤（悬疑反转 / 日常搞笑 / 微恐怪谈），
//    支持单人喝汤或拉 1~3 位市民组队一起提问破案、要点提示、猜汤底评分与直接掀锅！

using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using BepInEx.Configuration;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        // ================= 游戏大厅通用 AI 设置（page 31） =================
        private ConfigEntry<int> cfgGameMaxTokens;
        private ConfigEntry<float> cfgGameTemp;
        private ConfigEntry<int> cfgGameIqMode;    // 0 随角色人设 / 1 全员高智商 / 2 轻松娱乐
        private ConfigEntry<bool> cfgGameUseSubApi;

        private string gameTokEdit = "1024";
        private string gameTempEdit = "0.85";
        private string gameSetMsg = "";
        private float gameSetMsgUntil = 0f;

        private void InitGameCfg()
        {
            if (cfgGameMaxTokens == null)
                cfgGameMaxTokens = Config.Bind("Games", "MaxTokens", 4096,
                    "手机小游戏单轮最大 Token（思考模型建议 2048~4096）");
            if (cfgGameTemp == null)
                cfgGameTemp = Config.Bind("Games", "Temperature", 0.85f,
                    "手机小游戏 AI 采样温度（0.2~1.5）");
            if (cfgGameIqMode == null)
                cfgGameIqMode = Config.Bind("Games", "AiIqMode", 0,
                    "小游戏 AI 策略智商：0 随角色人设 / 1 全员高智商拉满 / 2 轻松娱乐");
            if (cfgGameUseSubApi == null)
                cfgGameUseSubApi = Config.Bind("Games", "UseSubApi", false,
                    "手机小游戏是否优先使用副 API");
        }

        private int GameMaxTokens()
        {
            InitGameCfg();
            return Mathf.Clamp(cfgGameMaxTokens.Value, 128, 65536);
        }

        private float GameTemp()
        {
            InitGameCfg();
            return Mathf.Clamp(cfgGameTemp.Value, 0.1f, 1.8f);
        }

        private int GameIqMode()
        {
            InitGameCfg();
            return Mathf.Clamp(cfgGameIqMode.Value, 0, 2);
        }

        private IEnumerator GameLlmCall(string sys, List<LlmTurn> turns, Action<string> ok, Action<string> fail)
        {
            InitGameCfg();
            // 小游戏给 Gemini 思考模型限制思考预算（1024），既保证推理质量又防止思考吃光 token 导致 MAX_TOKENS 空回！
            llmThinkingBudgetOverride = 1024;
            int mt = Mathf.Max(GameMaxTokens(), 4096);
            yield return LlmCallEx(cfgGameUseSubApi.Value, sys, turns, mt, GameTemp(), ok, fail);
        }

        // 小游戏通用全地图市民池：家人与熟人排前面，随后列出全镇/全地图所有市民（去重并排除已绑定本人）
        private List<AssetCharacter> GameAllCitizensPool()
        {
            List<AssetCharacter> res = new List<AssetCharacter>();
            HashSet<string> seen = new HashSet<string>();
            Action<AssetCharacter> tryAdd = delegate (AssetCharacter c)
            {
                if (c == null || IsBoundSelf(c)) return;
                string nm = NameOf(c);
                if (string.IsNullOrEmpty(nm)) return;
                string k = FileKeyOf(c);
                if (string.IsNullOrEmpty(k) || seen.Contains(k)) return;
                seen.Add(k);
                res.Add(c);
            };
            for (int i = 0; i < members.Count; i++) tryAdd(members[i]);
            try
            {
                if (CharacterManager.Instance != null && CharacterManager.Instance.Characters != null)
                {
                    List<AssetCharacter> all = CharacterManager.Instance.Characters;
                    for (int i = 0; i < all.Count; i++) tryAdd(all[i]);
                }
            }
            catch { }
            return res;
        }

        private List<AssetCharacter> GameFilterCitizens(List<AssetCharacter> pool, string query, HashSet<string> selectedKeys)
        {
            string q = string.IsNullOrEmpty(query) ? "" : query.Trim();
            List<AssetCharacter> picked = new List<AssetCharacter>();
            List<AssetCharacter> rest = new List<AssetCharacter>();
            for (int i = 0; i < pool.Count; i++)
            {
                AssetCharacter c = pool[i];
                if (q.Length > 0)
                {
                    string nm = NameOf(c);
                    if (string.IsNullOrEmpty(nm) || nm.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                }
                if (selectedKeys != null && selectedKeys.Contains(FileKeyOf(c))) picked.Add(c);
                else rest.Add(c);
            }
            picked.AddRange(rest);
            return picked;
        }

        private string DrawGameSearchBar(float y, float cw, string query)
        {
            Rect r = new Rect(0f, y, cw, 32f);
            ApField(r, 16f, false);
            ApGhostTx(new Rect(r.x + 12f, r.y, r.width - 42f, r.height), "搜索全镇市民名字…", query);
            query = GUI.TextField(new Rect(r.x + 12f, r.y + 5f, r.width - 42f, 22f),
                query ?? "", 32, apInput);
            if (!string.IsNullOrEmpty(query))
            {
                Rect clr = new Rect(r.xMax - 28f, r.y + 4f, 24f, 24f);
                GUI.Label(clr, "✕", St(11, WxSub, TextAnchor.MiddleCenter, true));
                if (GUI.Button(clr, GUIContent.none, GUIStyle.none)) query = "";
            }
            return query;
        }

        // 一键把一局小游戏的高光与赛后互怼浓缩成一条记忆，写入所有参与市民的长期记忆库（1 次副 API 概括，快速省额度）
        private IEnumerator GameSaveMatchMemoryCo(string gameName, List<AssetCharacter> participants, string transcript, Action<bool, string> onDone)
        {
            if (participants == null || participants.Count == 0)
            {
                if (onDone != null) onDone(false, "本局没有参与的市民");
                yield break;
            }
            string raw = (transcript ?? "").Trim();
            if (raw.Length > 2600) raw = raw.Substring(raw.Length - 2600);

            string sum = null, err = null;
            string sys = "你负责把一局手机桌游的高光浓缩成一句生动的共同回忆（35~85字），保留谁赢了、关键角色/名场面和好笑的赛后梗，直接输出这一句话本身，不要引号和前缀。";
            string user = "游戏：《" + gameName + "》，玩家是 " + MeName + "。\n【对局与赛后记录】\n" + raw + "\n请用一句话总结这局值得记住的共同回忆：";
            yield return LlmAskSub(sys, user, Mathf.Clamp(SubMaxTokens(), 512, 4096), 0.5f,
                delegate (string r) { sum = r; },
                delegate (string e) { err = e; });

            string line = "";
            if (!string.IsNullOrEmpty(sum))
                line = WxCleanEmoji(sum.Replace("\r", "").Replace("\n", " ").Trim().Trim('"', '“', '”'));
            if (string.IsNullOrEmpty(line))
                line = "和 " + MeName + " 等人一起在手机上玩了一局《" + gameName + "》，赛后聊得很热闹";
            if (line.Length > 100) line = line.Substring(0, 99) + "…";

            int savedCnt = 0;
            long now = NowSec();
            for (int i = 0; i < participants.Count; i++)
            {
                AssetCharacter c = participants[i];
                if (c == null || IsBoundSelf(c)) continue;
                string k = FileKeyOf(c);
                if (string.IsNullOrEmpty(k)) continue;
                MemItem ep = new MemItem();
                ep.text = "【" + gameName + "】" + line;
                ep.at = now;
                ep.imp = 4;
                ep.mood = "开心";
                MemAppend(k, ep, null, 0.03f, "");
                savedCnt++;
            }
            Logger.LogInfo("[GAME] match memory saved (" + gameName + ") for " + savedCnt + " citizens: " + line);
            if (onDone != null) onDone(savedCnt > 0, "已写入 " + savedCnt + " 位市民的记忆：" + line);
        }

        private void OpenGameSettings()
        {
            InitGameCfg();
            gameTokEdit = cfgGameMaxTokens.Value.ToString();
            gameTempEdit = cfgGameTemp.Value.ToString("F2");
            gameSetMsg = "";
            page = 31;
        }

        private void DrawGameSettingsPage(float top)
        {
            InitGameCfg();
            ApBg();
            BuildAppUi();
            ApiEnsureStyles();

            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            ApBack(top + 6f, "游戏设置", "谁是卧底、海龟汤等小游戏的通用参数", delegate { page = 0; });

            float y = top + 62f;

            // 1) Token & Temperature
            GUI.Label(new Rect(px, y, pw, 18f), "模型输出参数", apGroup);
            y += 22f;
            ApCard(new Rect(px, y, pw, 118f));
            float hw = (pw - 36f) * 0.5f;
            GUI.Label(new Rect(px + 14f, y + 12f, hw, 16f), "单轮最大 Token", apSub);
            GUI.Label(new Rect(px + 22f + hw, y + 12f, hw, 16f), "温度（0.2~1.5）", apSub);
            ApField(new Rect(px + 14f, y + 34f, hw, 36f), 8f, false);
            gameTokEdit = GUI.TextField(new Rect(px + 22f, y + 40f, hw - 16f, 24f),
                gameTokEdit ?? "", 6, apInput);
            ApField(new Rect(px + 22f + hw, y + 34f, hw, 36f), 8f, false);
            gameTempEdit = GUI.TextField(new Rect(px + 30f + hw, y + 40f, hw - 16f, 24f),
                gameTempEdit ?? "", 5, apInput);
            GUIStyle tokTipSt = St(10, WxDim, TextAnchor.UpperLeft, false);
            tokTipSt.wordWrap = true;
            GUI.Label(new Rect(px + 14f, y + 76f, pw - 28f, 34f),
                "提示：推理模型的思考过程也计入最大 Token，建议设为 2048~8192，避免额度被思考占满导致空回。",
                tokTipSt);
            y += 130f;

            // 2) AI 策略智商档位
            GUI.Label(new Rect(px, y, pw, 18f), "市民策略智商", apGroup);
            y += 22f;
            ApCard(new Rect(px, y, pw, 98f));
            ApSeg(new Rect(px + 14f, y + 14f, pw - 28f, 30f),
                new string[] { "随人设", "全员高智商", "轻松娱乐" },
                GameIqMode(),
                delegate (int idx) { cfgGameIqMode.Value = idx; Config.Save(); });
            string iqDesc = (GameIqMode() == 0)
                ? "随人设：高智商/冷静型市民会主动察觉异样并藏词反套路；迷糊型才容易露馅。"
                : (GameIqMode() == 1
                    ? "全员高智商：所有市民都会深度分析场上线索，卧底极力伪装、平民精准抓破绽。"
                    : "轻松娱乐：市民说话更随性直球，容易冒出好笑的乌龙和嘴炮。");
            GUIStyle descSt = St(10, WxSub, TextAnchor.UpperLeft, false);
            descSt.wordWrap = true;
            GUI.Label(new Rect(px + 14f, y + 52f, pw - 28f, 38f), iqDesc, descSt);
            y += 110f;

            // 3) 接口选择（主 API / 副 API）
            GUI.Label(new Rect(px, y, pw, 18f), "使用的接口通道", apGroup);
            y += 22f;
            ApCard(new Rect(px, y, pw, 62f));
            GUI.Label(new Rect(px + 14f, y + 10f, pw - 160f, 20f), "小游戏优先走副 API", apBody);
            GUI.Label(new Rect(px + 14f, y + 32f, pw - 100f, 16f),
                SubReady() ? "副 API 已就绪，可随时切换" : "未配置副 API（开启后自动回退主 API）", apSub);
            ApSwitch(new Rect(px + pw - 58f, y + 17f, 44f, 26f), cfgGameUseSubApi.Value,
                delegate (bool v) { cfgGameUseSubApi.Value = v; Config.Save(); }, "game_sub");
            y += 76f;

            // 保存按钮
            ApButton(new Rect(px, y, pw, 40f), "保存游戏设置", delegate
            {
                int tk;
                if (!int.TryParse((gameTokEdit ?? "").Trim(), out tk)) tk = 4096;
                tk = Mathf.Clamp(tk, 128, 65536);
                float tp;
                if (!float.TryParse((gameTempEdit ?? "").Trim(), out tp)) tp = 0.85f;
                tp = Mathf.Clamp(tp, 0.1f, 1.8f);
                cfgGameMaxTokens.Value = tk;
                cfgGameTemp.Value = tp;
                gameTokEdit = tk.ToString();
                gameTempEdit = tp.ToString("F2");
                try { Config.Save(); } catch { }
                gameSetMsg = "已保存 · 最大 Token " + tk + " · 温度 " + tp.ToString("F2");
                gameSetMsgUntil = Time.realtimeSinceStartup + 6f;
            }, true);

            if (!string.IsNullOrEmpty(gameSetMsg) && Time.realtimeSinceStartup < gameSetMsgUntil)
                GUI.Label(new Rect(px + 2f, y + 48f, pw - 4f, 18f), gameSetMsg, St(11, WxAcc, TextAnchor.MiddleLeft, false));
        }

        // ================= 完整版「海龟汤」（page 32） =================
        private class TsSoup
        {
            public string title;
            public string style;
            public string surface;       // 汤面
            public string bottom;        // 汤底（真相）
            public string keyPoints = "";     // 可选：核心汤眼（主持人精准判定破案用）
            public string triggerWords = "";  // 可选：机制汤触发词（逗号/顿号/|分隔，如：轮回）
            public string triggerEffect = ""; // 可选：触发效果（填「回档」/「重置」清空回到开场第一句；填其他文案则主持人原字复读）
            public string hostRule = "";      // 可选：主持人隐藏扮演规则
            public TsSoup(string t, string st, string sf, string bt) { title = t; style = st; surface = sf; bottom = bt; }
        }

        private class TsEntry
        {
            public bool isHost = false;
            public bool isSystem = false;
            public bool isMe = false;
            public AssetCharacter ch = null;
            public string who = "";
            public string badge = ""; // "是" / "不是" / "无关" / "提示" / "真相"
            public string text = "";
        }

        private static readonly TsSoup[] TsBuiltins = new TsSoup[]
        {
            new TsSoup("海龟汤", "经典悬疑",
                "一个男人在海边餐厅点了一碗海龟汤，只喝了一口，便冲出餐厅崩溃大哭，随后跳海自尽。为什么？",
                "他曾遭遇海难与同伴流落荒岛，濒死时同伴端给他一碗肉汤说是海龟汤救了他，同伴自己却死去了。多年后他在餐厅喝到真正的海龟汤，发现味道完全不同，瞬间明白当年喝的是同伴的肉。"),
            new TsSoup("半根火柴", "经典悬疑",
                "沙漠正中央躺着一具赤裸的男尸，周围没有任何脚印，他手里紧紧攥着半根折断的火柴。发生了什么？",
                "他与几人乘热气球穿越沙漠，气球漏气急剧下坠。众人先扔掉所有行李和衣服仍不够轻，只好抽火柴决定谁跳下去，他抽中了那根折断的短火柴。"),
            new TsSoup("十楼电梯", "经典反转",
                "一个住在 20 楼的男人，每天出门都坐电梯直达一楼；但回家时，晴天他只坐到 10 楼再走楼梯上去，雨天却能直接坐到 20 楼。为什么？",
                "他身材非常矮小，平时只能按到 10 楼的按钮；下雨天他带着雨伞，可以用伞尖够到 20 楼的按钮。"),
            new TsSoup("敲门声", "微恐怪谈",
                "深夜一个女孩独自在家，突然听到房间衣柜里传来规律的敲击声，她吓得躲进被窝不敢动。第二天警察来了，却说幸好她没开门。为什么？",
                "衣柜里的敲击声其实是她藏在里面的小狗/或者误锁的快递？不——真正版本：她刚搬来不久，楼下邻居曾提醒她半夜别乱跑；衣柜背板其实连着隔壁的暗格，歹徒敲衣柜是想引她过来打开，发现没动静便退走了。"),
            new TsSoup("熄灯", "经典悬疑",
                "一个男人半夜关掉灯去睡觉。第二天早上他打开电视看新闻，看到一则重大事故报道后，愧疚得泣不成声。为什么？",
                "他是海边灯塔的看守员。昨晚他习惯性顺手把灯塔的灯关掉了，导致一艘夜航船只触礁沉没。"),
            new TsSoup("水与枪", "日常反转",
                "一个男人走进酒吧，对酒保说「请给我一杯水」。酒保二话不说从柜台下掏出一把枪指着他。男人愣了一下，说了声「谢谢」就转身走了。为什么？",
                "男人一直在不停打嗝，想喝水止嗝。酒保看出来了，故意拿枪吓他一跳，成功把他的打嗝治好了。"),
            new TsSoup("红舞鞋", "微恐怪谈",
                "女孩买了一双非常漂亮的红舞鞋，穿着它去参加晚宴，结果当晚就死了。为什么？",
                "她是马戏团飞刀表演的助手。那天她新买的红舞鞋鞋跟比平时高了一截，飞刀手仍按平时记忆的高度投掷，刀直接扎进了她的额头。"),
            new TsSoup("电话挂断", "经典悬疑",
                "一个男人半夜在酒店里睡不着，给隔壁房间打了个电话，对方接起后他一句话没说就挂了，然后心满意足地睡着了。为什么？",
                "隔壁房客打呼噜太响吵得他睡不着。他打电话把对方吵醒，呼噜声立刻停了，他便趁机睡着了。"),
            new TsSoup("两杯冰茶", "经典悬疑",
                "两个女孩在餐厅点了一模一样的冰红茶。甲口渴一口气连喝了三杯，乙只慢慢喝了一杯。最后乙中毒死了，甲却安然无恙。为什么？",
                "毒药冻在冰块里。甲喝得太快，冰块还没来得及融化；乙喝得很慢，冰块融化把毒释放进了茶里。"),
            new TsSoup("生日照片", "微恐怪谈",
                "我翻出十年前全家在老宅拍的合影，突然浑身发冷，立刻连夜把照片烧了并报警。照片里有什么？",
                "十年前那张照片本该是「全家福」，按理说掌镜拍照的人不会入镜，可照片里所有家人都齐齐站在镜头前，当时家里并没有外人——也就是说拍照的是一个一直躲在屋里的陌生人。"),
            new TsSoup("静音手机", "日常反转",
                "他每天睡觉前都会把手机调成静音反扣在桌上，唯独今天他把音量调到最大，结果第二天他被开除了。为什么？",
                "他其实是在上班开会/或者值班室偷睡，平时静音没人发现；今天调大音量后，上司当场给他打电话，手机在会议室/躲藏处大声响起暴露了他在摸鱼。"),
            new TsSoup("空椅子", "经典悬疑",
                "一个盲人独自坐火车去外地，途中火车穿过一条长长的隧道，出来后他却突然尖叫起来，拉响了紧急制动。为什么？",
                "他刚做完复明手术，坐火车回家途中解开了纱布恢复了视力。火车钻进黑暗隧道时，他以为自己又瞎了，陷入极度恐慌。"),
            new TsSoup("画家的画", "微恐怪谈",
                "一位画家画了一幅极美的雪夜窗景图，第二天警察破门而入把画室里的他逮捕了。为什么？",
                "画里的雪景极其逼真，连窗外树枝上挂着的一只失踪者的红色围巾和雪地里的拖拽痕迹都画了进去——而那起案件当晚才刚发生，他根本不可能在室内「想象」出案发现场细节。"),
            new TsSoup("电梯里的陌生人", "日常反转",
                "我进电梯按了 18 楼，里面站着个大叔一直死死盯着我看，直到 18 楼门开我赶紧冲出去，结果发现钱包不见了，可大叔根本没碰过我。怎么回事？",
                "大叔其实在盯着我身后的小偷（或者我根本没带钱包出门，大叔只是觉得我衣服穿反了）——真相：大叔是便衣/好心人，他一直盯着我身后贴得很近的另一个人，想用眼神提醒我被偷了，但我以为他看的是我，吓得冲出去错过了拦贼。"),
            new TsSoup("最后的晚餐", "经典悬疑",
                "一对夫妻去山顶看日落，回来后妻子只剩一个人，警察听完她讲述的「意外失足」后没有怀疑；直到一周后看到她的机票订单，立刻逮捕了她。为什么？",
                "她早在一周前订往返机票时，就只给丈夫买了「单程去程」票，而给自己买了往返票，证明她早有预谋让丈夫回不来。")
        };

        // 0 = 选汤/选队友大厅 / 1 = 提问破案中 / 2 = 已掀锅复盘
        private int tsStage = 0;
        private TsSoup tsCur = null;
        private readonly List<TsSoup> tsCustomSoups = new List<TsSoup>();
        private bool tsCustomLoaded = false;
        private readonly HashSet<string> tsPartnerKeys = new HashSet<string>();
        private readonly List<AssetCharacter> tsPartners = new List<AssetCharacter>();
        private readonly List<TsEntry> tsLogs = new List<TsEntry>();
        private int tsAiStyle = 0; // 0 悬疑反转 / 1 日常搞笑 / 2 微恐怪谈
        private int tsQCount = 0;
        private bool tsBusy = false;
        private string tsBusyLabel = "";
        private string tsInput = "";
        private bool tsGuessMode = false;
        private string tsErr = "";
        private int tsPartnerTurn = 0;
        private int tsGameGen = 0;
        private float tsRevealConfirmUntil = 0f;
        private float tsResetConfirmUntil = 0f;
        private string tsSearch = "";
        private bool tsPoolExpanded = false;
        private bool tsMemoBusy = false;
        private bool tsMemoSaved = false;
        private Vector2 tsLobbyScroll = Vector2.zero;
        private Vector2 tsFeedScroll = Vector2.zero;
        private bool tsScrollBottom = false;

        private static string TsSoupDir()
        {
            return System.IO.Path.Combine(System.IO.Path.Combine(BepInEx.Paths.PluginPath, "ParaAIChat.data"), "soups");
        }

        private void TsEnsureSampleFile(string dir)
        {
            try
            {
                if (!System.IO.Directory.Exists(dir)) System.IO.Directory.CreateDirectory(dir);
                string readme = System.IO.Path.Combine(dir, "格式说明_点我看写法.txt");
                if (!System.IO.File.Exists(readme))
                {
                    string demo =
                        "# 把海龟汤保存成任意 .txt 或 .json 放在这个 soups 文件夹里，进游戏点「刷新题库」即可开喝！\r\n"
                        + "# 支持多行汤面/汤底，多碗汤之间用 --- 分隔即可（不写标题/风格也可以，会自动编号）：\r\n"
                        + "#\r\n"
                        + "# 标题：示例汤名\r\n"
                        + "# 风格：微恐\r\n"
                        + "# 汤面：这里写汤面内容……\r\n"
                        + "# 汤底：这里写完整汤底真相……\r\n"
                        + "# 汤眼：关键因果1；关键因果2（可选，帮助主持人精准判破案）\r\n"
                        + "# 触发词：轮回（可选，机制汤关键词，多个词用逗号或顿号分隔）\r\n"
                        + "# 触发效果：回档（可选，填「回档」会静默清空并回到开场第一句；也可填主持人触发后原字复读的一句话）\r\n"
                        + "# 主持人暗规：绝不承认刚才发生过回档（可选，注入给主持人的隐藏规则）\r\n"
                        + "# ---\r\n"
                        + "# 标题：第二碗汤\r\n"
                        + "# 汤面：……\r\n"
                        + "# 汤底：……\r\n"
                        + "#\r\n"
                        + "# 也支持 JSON 数组格式：[{\"title\":\"汤名\",\"style\":\"悬疑\",\"surface\":\"汤面\",\"bottom\":\"汤底\",\"keyPoints\":\"\",\"triggerWords\":\"\",\"triggerEffect\":\"\",\"hostRule\":\"\"}]\r\n";
                    System.IO.File.WriteAllText(readme, demo, Encoding.UTF8);
                }
            }
            catch { }
        }

        private void TsLoadCustomSoups(bool force)
        {
            if (tsCustomLoaded && !force) return;
            tsCustomLoaded = true;
            tsCustomSoups.Clear();
            try
            {
                string dir = TsSoupDir();
                TsEnsureSampleFile(dir);
                string[] files = System.IO.Directory.GetFiles(dir, "*.*", System.IO.SearchOption.TopDirectoryOnly);
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < files.Length; i++)
                {
                    string f = files[i];
                    string fn = System.IO.Path.GetFileName(f);
                    if (fn.StartsWith("格式说明")) continue;
                    string ext = System.IO.Path.GetExtension(f).ToLowerInvariant();
                    if (ext == ".json") TsParseJsonSoupFile(f);
                    else if (ext == ".txt" || ext == ".md") TsParseTxtSoupFile(f);
                }
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT][TS] load custom soups fail: " + e.Message); }
        }

        private void TsParseJsonSoupFile(string path)
        {
            try
            {
                string raw = System.IO.File.ReadAllText(path, Encoding.UTF8).Trim();
                if (string.IsNullOrEmpty(raw)) return;
                JArray arr = JArray.Parse(raw);
                string stem = System.IO.Path.GetFileNameWithoutExtension(path);
                for (int i = 0; i < arr.Count; i++)
                {
                    JToken it = arr[i];
                    string sf = it["surface"] != null ? ((string)it["surface"]).Trim() : (it["汤面"] != null ? ((string)it["汤面"]).Trim() : "");
                    string bt = it["bottom"] != null ? ((string)it["bottom"]).Trim() : (it["汤底"] != null ? ((string)it["汤底"]).Trim() : "");
                    if (sf.Length == 0 || bt.Length == 0) continue;
                    string tt = it["title"] != null ? ((string)it["title"]).Trim() : (it["标题"] != null ? ((string)it["标题"]).Trim() : (stem + " #" + (i + 1)));
                    string st = it["style"] != null ? ((string)it["style"]).Trim() : (it["风格"] != null ? ((string)it["风格"]).Trim() : "自建汤库");
                    TsSoup sp = new TsSoup(tt, st, sf, bt);
                    sp.keyPoints = it["keyPoints"] != null ? ((string)it["keyPoints"]).Trim() : (it["汤眼"] != null ? ((string)it["汤眼"]).Trim() : "");
                    sp.triggerWords = it["triggerWords"] != null ? ((string)it["triggerWords"]).Trim() : (it["触发词"] != null ? ((string)it["触发词"]).Trim() : "");
                    sp.triggerEffect = it["triggerEffect"] != null ? ((string)it["triggerEffect"]).Trim() : (it["触发效果"] != null ? ((string)it["触发效果"]).Trim() : "");
                    sp.hostRule = it["hostRule"] != null ? ((string)it["hostRule"]).Trim() : (it["主持人暗规"] != null ? ((string)it["主持人暗规"]).Trim() : "");
                    tsCustomSoups.Add(sp);
                }
            }
            catch { }
        }

        private void TsParseTxtSoupFile(string path)
        {
            try
            {
                string raw = System.IO.File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrEmpty(raw)) return;
                string stem = System.IO.Path.GetFileNameWithoutExtension(path);
                string[] lines = raw.Replace("\r", "").Split('\n');
                string curTitle = "", curStyle = "", curKeys = "", curTrig = "", curEff = "", curRule = "";
                StringBuilder curSurf = new StringBuilder();
                StringBuilder curBot = new StringBuilder();
                int field = 0; // 1 = surface, 2 = bottom
                int idxInFile = 0;

                Action flush = delegate
                {
                    string sf = curSurf.ToString().Trim();
                    string bt = curBot.ToString().Trim();
                    if (sf.Length > 0 && bt.Length > 0)
                    {
                        idxInFile++;
                        string tt = string.IsNullOrEmpty(curTitle) ? (stem + " #" + idxInFile) : curTitle;
                        string st = string.IsNullOrEmpty(curStyle) ? "自建汤库" : curStyle;
                        TsSoup sp = new TsSoup(tt, st, sf, bt);
                        sp.keyPoints = curKeys;
                        sp.triggerWords = curTrig;
                        sp.triggerEffect = curEff;
                        sp.hostRule = curRule;
                        tsCustomSoups.Add(sp);
                    }
                    curTitle = ""; curStyle = ""; curKeys = ""; curTrig = ""; curEff = ""; curRule = "";
                    curSurf.Length = 0; curBot.Length = 0;
                    field = 0;
                };

                for (int i = 0; i < lines.Length; i++)
                {
                    string ln = lines[i].Trim();
                    if (ln.StartsWith("#")) continue;
                    if (ln == "---" || ln == "===" || ln == "———")
                    {
                        flush();
                        continue;
                    }
                    string val;
                    if (TsMatchPrefix(ln, out val, "标题", "汤名", "题目", "title"))
                    {
                        if (curSurf.Length > 0 && curBot.Length > 0) flush();
                        curTitle = val; field = 0;
                    }
                    else if (TsMatchPrefix(ln, out val, "风格", "类型", "标签", "style"))
                    {
                        curStyle = val; field = 0;
                    }
                    else if (TsMatchPrefix(ln, out val, "汤眼", "关键点", "要点", "keyPoints"))
                    {
                        curKeys = val; field = 0;
                    }
                    else if (TsMatchPrefix(ln, out val, "触发词", "关键词", "禁语", "triggerWords"))
                    {
                        curTrig = val; field = 0;
                    }
                    else if (TsMatchPrefix(ln, out val, "触发效果", "机制", "triggerEffect"))
                    {
                        curEff = val; field = 0;
                    }
                    else if (TsMatchPrefix(ln, out val, "主持人暗规", "特殊规则", "暗规", "hostRule"))
                    {
                        curRule = val; field = 0;
                    }
                    else if (TsMatchPrefix(ln, out val, "汤面", "【汤面】", "谜面", "surface"))
                    {
                        if (curSurf.Length > 0 && curBot.Length > 0) flush();
                        field = 1;
                        if (val.Length > 0) curSurf.Append(val);
                    }
                    else if (TsMatchPrefix(ln, out val, "汤底", "【汤底】", "真相", "答案", "bottom"))
                    {
                        field = 2;
                        if (val.Length > 0) curBot.Append(val);
                    }
                    else if (ln.Length > 0)
                    {
                        if (field == 1) { if (curSurf.Length > 0) curSurf.Append('\n'); curSurf.Append(ln); }
                        else if (field == 2) { if (curBot.Length > 0) curBot.Append('\n'); curBot.Append(ln); }
                    }
                }
                flush();
            }
            catch { }
        }

        private static bool TsMatchPrefix(string line, out string value, params string[] keys)
        {
            value = "";
            for (int i = 0; i < keys.Length; i++)
            {
                string k = keys[i];
                if (!line.StartsWith(k, StringComparison.OrdinalIgnoreCase)) continue;
                string rest = line.Substring(k.Length).TrimStart();
                if (k.StartsWith("【") || rest.StartsWith("：") || rest.StartsWith(":"))
                {
                    if (rest.StartsWith("：") || rest.StartsWith(":")) rest = rest.Substring(1).Trim();
                    value = rest;
                    return true;
                }
            }
            return false;
        }

        private void OpenTurtleSoupGame()
        {
            if (members.Count == 0) Refresh();
            TsLoadCustomSoups(false);
            tsErr = "";
            if (tsStage == 0 && tsPartnerKeys.Count == 0)
            {
                // 默认勾前 2 位非本人市民当破案搭子（玩家可随时改成 0~3 位）
                int n = 0;
                for (int i = 0; i < members.Count && n < 2; i++)
                {
                    if (members[i] != null && !IsBoundSelf(members[i]))
                    { tsPartnerKeys.Add(FileKeyOf(members[i])); n++; }
                }
            }
            page = 32;
        }

        private void TsResetToLobby()
        {
            tsGameGen++;
            tsStage = 0;
            tsBusy = false;
            tsBusyLabel = "";
            tsGuessMode = false;
            tsInput = "";
            tsErr = "";
            tsRevealConfirmUntil = 0f;
            tsResetConfirmUntil = 0f;
            tsMemoBusy = false;
            tsMemoSaved = false;
            tsLogs.Clear();
            tsPartners.Clear();
            tsQCount = 0;
        }

        private void TsAddEntry(bool isSys, bool isHost, bool isMe, AssetCharacter ch, string who, string badge, string text)
        {
            TsEntry e = new TsEntry();
            e.isSystem = isSys;
            e.isHost = isHost;
            e.isMe = isMe;
            e.ch = ch;
            e.who = who;
            e.badge = badge;
            e.text = text;
            tsLogs.Add(e);
            tsScrollBottom = true;
        }

        private void TsStartWithSoup(TsSoup soup)
        {
            if (soup == null) return;
            if (cfgKey == null || string.IsNullOrEmpty(cfgKey.Value) || cfgKey.Value.Trim().Length == 0)
            {
                tsErr = "请先在 设置 → 对话接口 填好 API Key";
                return;
            }
            tsGameGen++;
            tsCur = soup;
            tsStage = 1;
            tsBusy = false;
            tsBusyLabel = "";
            tsGuessMode = false;
            tsInput = "";
            tsErr = "";
            tsRevealConfirmUntil = 0f;
            tsResetConfirmUntil = 0f;
            tsMemoBusy = false;
            tsMemoSaved = false;
            tsQCount = 0;
            tsPartnerTurn = 0;
            tsLogs.Clear();
            tsPartners.Clear();
            List<AssetCharacter> allPool = GameAllCitizensPool();
            for (int i = 0; i < allPool.Count; i++)
            {
                AssetCharacter c = allPool[i];
                if (c != null && !IsBoundSelf(c) && tsPartnerKeys.Contains(FileKeyOf(c)))
                    tsPartners.Add(c);
            }

            TsAddOpeningEntry();
        }

        private void TsAddOpeningEntry()
        {
            if (tsCur == null) return;
            string team = (tsPartners.Count == 0) ? "单人破案" : ("队友：" + TsPartnerNames());
            TsAddEntry(true, false, false, null, "", "",
                "《" + tsCur.title + "》（" + tsCur.style + "）已开锅 · " + team + "\n你可以向主持人提「是/否」问题，也可以点下方按钮让市民搭子一起脑洞提问！");
        }

        // 机制汤触发器：玩家或 AI 搭子触碰 triggerWords 时执行硬机制（如「回档」静默重置回开场第一句）
        private bool TsTryHandleTrigger(string text)
        {
            if (tsCur == null || string.IsNullOrEmpty(tsCur.triggerWords) || string.IsNullOrEmpty(text)) return false;
            string[] kws = tsCur.triggerWords.Split(new char[] { ',', '，', '、', '|', ';', '；' }, StringSplitOptions.RemoveEmptyEntries);
            bool hit = false;
            for (int i = 0; i < kws.Length; i++)
            {
                string kw = kws[i].Trim();
                if (kw.Length > 0 && text.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                { hit = true; break; }
            }
            if (!hit) return false;

            string eff = (tsCur.triggerEffect ?? "").Trim();
            if (eff.Length == 0 || eff.Contains("回档") || eff.Contains("重置") || eff.Contains("轮回"))
            {
                tsQCount = 0;
                tsGuessMode = false;
                tsLogs.Clear();
                TsAddOpeningEntry();
                return true;
            }
            TsAddEntry(false, true, false, null, "主持人", "……", eff);
            return true;
        }

        private string TsPartnerNames()
        {
            List<string> ns = new List<string>();
            for (int i = 0; i < tsPartners.Count; i++) ns.Add(NameOf(tsPartners[i]));
            return string.Join("、", ns.ToArray());
        }

        private string TsHistoryForPrompt()
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < tsLogs.Count; i++)
            {
                TsEntry e = tsLogs[i];
                if (e.isSystem) continue;
                if (e.isHost) sb.Append("主持人[").Append(e.badge).Append("]：").Append(e.text).Append('\n');
                else sb.Append(e.who).Append("问：").Append(e.text).Append('\n');
            }
            return sb.ToString();
        }

        // AI 现场现编一碗全新海龟汤
        private IEnumerator TsGenerateSoupCo(int gen)
        {
            if (cfgKey == null || string.IsNullOrEmpty(cfgKey.Value) || cfgKey.Value.Trim().Length == 0)
            {
                tsErr = "请先在 设置 → 对话接口 填好 API Key";
                yield break;
            }
            tsBusy = true;
            tsBusyLabel = "正在熬一碗新汤";
            tsErr = "";
            string styleName = tsAiStyle == 1 ? "日常搞笑反转" : (tsAiStyle == 2 ? "微恐怪谈（不血腥但细思极恐）" : "经典悬疑反转");

            List<LlmTurn> turns = new List<LlmTurn>();
            LlmTurn u = new LlmTurn();
            u.role = "user";
            u.text = "请原创一道高质量的中文海龟汤谜题，风格：【" + styleName + "】。\n"
                + "核心审美（追求「盲人摸象 → 柳暗花明」的情景推理快感）：\n"
                + "1) **先设认知陷阱（汤面 45~85 字）**：用极其自然、带画面感的日常词句，诱导玩家下意识脑补出一个看似合理的「默认场景/身份/因果」；同时在场景里埋下 2 个具体的物理违和锚点，让人觉得“哪儿不对劲但又说不上来”；\n"
                + "2) **单点情景翻转（汤底 80~160 字）**：绝不要写平庸狗血的复杂身世或硬凑巧合！真正惊艳的汤底是靠**翻转一个核心前提**（如：说话者/主角的真实身份或形态错位、所处物理空间的错位、声音/动作/物品的语境误解、特殊职业/生死瞬间的视角盲区），让玩家前期摸到的零碎线索在揭晓那一刻「咔哒」一声瞬间拼合、豁然开朗；\n"
                + "3) **强情景可推性**：所有关键点必须能在「物理场景 → 人物处境 → 违和动作的真实目的」三层里，靠纯粹「是/否」提问一步步摸出来；除非风格是微恐怪谈，否则严禁梦境、精神病、失忆或超自然圆场；\n"
                + "4) 严禁照搬或换皮经典老汤（如海龟汤原版、十楼电梯、半根火柴、冰块下毒、双胞胎顶替、盲人过隧道、灯塔熄灯、红舞鞋、电车/雪山/潜水员等）；\n"
                + "5) 提取 2~3 条核心汤眼（keyPoints），用分号隔开。\n"
                + "严格只输出一行 JSON，不要代码块：{\"title\":\"汤名(2~6字)\",\"surface\":\"汤面\",\"bottom\":\"汤底\",\"keyPoints\":\"核心因果1；核心因果2\"}";
            turns.Add(u);

            string sysGen = "你是顶尖水平思考谜题（海龟汤）大师，最擅长设计「认知错位 + 情景翻转」的神级谜题：前期让玩家盲人摸象，一旦翻转一个核心前提，所有违和细节瞬间严丝合缝、令人拍案叫绝。";
            string reply = null, err = null;
            yield return GameLlmCall(sysGen, turns,
                delegate (string r) { reply = r; }, delegate (string e) { err = e; });
            if (gen == tsGameGen && string.IsNullOrEmpty(reply))
            {
                int retryTok = Mathf.Clamp(Mathf.Max(GameMaxTokens() * 2, 16384), 4096, 65536);
                yield return LlmCallEx(cfgGameUseSubApi != null && cfgGameUseSubApi.Value, sysGen, turns, retryTok, GameTemp(),
                    delegate (string r) { reply = r; }, delegate (string e) { err = e; });
            }

            if (gen != tsGameGen) yield break;
            tsBusy = false;
            tsBusyLabel = "";

            if (!string.IsNullOrEmpty(reply))
            {
                try
                {
                    int lb = reply.IndexOf('{');
                    int rb = reply.LastIndexOf('}');
                    if (lb >= 0 && rb > lb)
                    {
                        JObject jo = JObject.Parse(reply.Substring(lb, rb - lb + 1));
                        string tt = jo["title"] == null ? "原创海龟汤" : ((string)jo["title"]).Trim();
                        string sf = jo["surface"] == null ? "" : ((string)jo["surface"]).Trim();
                        string bt = jo["bottom"] == null ? "" : ((string)jo["bottom"]).Trim();
                        string kp = jo["keyPoints"] == null ? "" : ((string)jo["keyPoints"]).Trim();
                        if (sf.Length > 10 && bt.Length > 15)
                        {
                            TsSoup ns = new TsSoup(tt, styleName, sf, bt);
                            ns.keyPoints = kp;
                            TsStartWithSoup(ns);
                            yield break;
                        }
                    }
                }
                catch { }
            }
            tsErr = "熬汤失败：" + (string.IsNullOrEmpty(err) ? "返回格式异常，请重试或选内置经典汤" : err);
        }

        // 主持人回答一个「是/否」问题（绝不剧透汤底；若已完整说出核心真相则自动判定破案！）
        private IEnumerator TsHostAnswerCo(string asker, string question, int gen)
        {
            tsBusy = true;
            tsBusyLabel = "主持人判定中";
            tsErr = "";

            string hist = TsHistoryForPrompt();
            List<LlmTurn> turns = new List<LlmTurn>();
            LlmTurn sysT = new LlmTurn();
            sysT.role = "system";
            sysT.text = "【汤面】" + tsCur.surface + "\n【汤底（绝对保密，未破案前严禁直接剧透！）】" + tsCur.bottom
                + (string.IsNullOrEmpty(tsCur.keyPoints) ? "" : ("\n【核心汤眼（全部盘出才算破案）】" + tsCur.keyPoints))
                + (string.IsNullOrEmpty(tsCur.hostRule) ? "" : ("\n【主持人特殊暗规（务必严格遵守）】" + tsCur.hostRule))
                + "\n你是极有氛围感的金牌海龟汤主持人。以「是 / 不是 / 与此无关 / 是也不是」为骨架客观回应玩家，但**不必僵硬机械**：\n"
                + "主持风格要求：\n"
                + "1) **保留是非锚点**：每次仍须给出明确的 `verdict`（是 / 不是 / 是也不是 / 与此无关 / 接近真相 / 破案）；\n"
                + "2) **适度情景引导与微演绎**：在 `note` 里（15~65字）可以根据气氛做一点点**带画面感的剧情微演绎或克制引导**——比如玩家踩中关键细节时用一句意味深长的场景补白烘托气氛，玩家连续卡壳跑偏时轻轻把目光引回汤面的违和锚点，但**未破案前绝不直接剧透汤底核心**！普通小排除题也可以简短干脆，有张有弛；\n"
                + "3) 如果结合【已有问答】里已确认的线索加上最新发言，汤底的**全部核心因果**都已经盘全了，直接设 \"verdict\":\"破案\",\"solved\":true，并在 note 里用有仪式感的一句话祝贺；\n"
                + "4) 如果已猜中一半关键真相但还漏掉另一半因果，设 \"verdict\":\"接近真相\",\"solved\":false，肯定已猜对的部分并轻声点出还差哪一块方向。\n"
                + "严格只输出一行 JSON，不要代码块：\n"
                + "{\"verdict\":\"是|不是|是也不是|与此无关|接近真相|破案\",\"solved\":false,\"note\":\"15~65字的有氛围感的简短补充/微演绎/轻引导（简单排除题可留空或一句话）\"}";
            turns.Add(sysT);

            LlmTurn u = new LlmTurn();
            u.role = "user";
            u.text = (hist.Length > 0 ? ("【已有问答】\n" + hist + "\n") : "") + asker + " 最新发言：" + question;
            turns.Add(u);

            string sysP = "你是懂节奏、有镜头感的金牌海龟汤主持人：既守住「是/否」推理骨架不剧透，又善于用克制的微演绎与轻引导带出情景沉浸感。";
            string reply = null, err = null;
            yield return GameLlmCall(sysP, turns,
                delegate (string r) { reply = r; }, delegate (string e) { err = e; });
            if (gen == tsGameGen && string.IsNullOrEmpty(reply))
            {
                int retryTok = Mathf.Clamp(GameMaxTokens() * 2, 2048, 8192);
                yield return LlmCallEx(cfgGameUseSubApi != null && cfgGameUseSubApi.Value, sysP, turns, retryTok, GameTemp(),
                    delegate (string r) { reply = r; }, delegate (string e) { err = e; });
            }

            if (gen != tsGameGen) yield break;
            tsBusy = false;
            tsBusyLabel = "";

            string verdict = "与此无关";
            string note = "";
            bool solved = false;
            if (!string.IsNullOrEmpty(reply))
            {
                try
                {
                    int lb = reply.IndexOf('{');
                    int rb = reply.LastIndexOf('}');
                    if (lb >= 0 && rb > lb)
                    {
                        JObject jo = JObject.Parse(reply.Substring(lb, rb - lb + 1));
                        string v = jo["verdict"] == null ? "" : ((string)jo["verdict"]).Trim();
                        note = jo["note"] == null ? "" : WxCleanEmoji(((string)jo["note"]).Trim());
                        solved = jo["solved"] != null && (bool)jo["solved"];
                        if (solved || v.Contains("破案")) { verdict = "破案"; solved = true; }
                        else if (v.Contains("接近")) verdict = "接近真相";
                        else if (v.Contains("是也不是") || (v.Contains("是") && v.Contains("不是"))) verdict = "是也不是";
                        else if (v.Contains("不是") || v == "否") verdict = "不是";
                        else if (v.Contains("是")) verdict = "是";
                        else verdict = "与此无关";
                    }
                    else
                    {
                        string t = reply.Trim();
                        if (t.Contains("不是")) verdict = "不是";
                        else if (t.Contains("无关")) verdict = "与此无关";
                        else if (t.Contains("是")) verdict = "是";
                    }
                }
                catch { }
            }
            else if (!string.IsNullOrEmpty(err))
            {
                tsErr = err;
                yield break;
            }

            TsAddEntry(false, true, false, null, "主持人", verdict,
                string.IsNullOrEmpty(note) ? verdict : (verdict + " · " + note));
            if (solved)
                TsRevealBottom("恭喜破案！");
        }

        // 让一位市民搭子结合已有线索提一个问题，再由主持人判定！
        private IEnumerator TsPartnerAskCo(int gen)
        {
            if (tsPartners.Count == 0 || tsBusy || tsStage != 1) yield break;
            AssetCharacter partner = tsPartners[tsPartnerTurn % tsPartners.Count];
            tsPartnerTurn++;
            string pName = NameOf(partner);
            tsBusy = true;
            tsBusyLabel = pName + " 思考线索中";
            tsErr = "";

            string sys = BuildPersonaSystem(partner, "海龟汤 推理 悬疑");
            int iq = GameIqMode();
            string iqHint = (iq == 1)
                ? "请发挥最高逻辑推理水平，专挑最关键的盲点或核心矛盾发问，绝不问废话。"
                : (iq == 2 ? "可以带点脑洞和搞笑直觉发问。"
                    : "严格按你自己的性格和智商水准推理：聪明冷静型专抓核心盲点，直爽迷糊型可以顺着直觉问。");

            List<LlmTurn> turns = new List<LlmTurn>();
            LlmTurn rule = new LlmTurn();
            rule.role = "system";
            rule.text = "【正在和 " + MeName + " 组队玩海龟汤】\n"
                + "【汤面】" + tsCur.surface + "\n"
                + iqHint + "\n"
                + "请结合已有的问答线索，向主持人提出 1 个全新的、只能用「是/不是」回答的关键推理问题（10~30字，带点你自己的口吻，不要重复别人已经问过的）。\n"
                + "只输出这一句提问本身，不要加名字前缀或括号动作。";
            turns.Add(rule);

            LlmTurn u = new LlmTurn();
            u.role = "user";
            string h = TsHistoryForPrompt();
            u.text = (h.Length > 0 ? ("【已有线索】\n" + h + "\n") : "") + "现在轮到你（" + pName + "）向主持人提一个关键问题：";
            turns.Add(u);

            string reply = null, err = null;
            yield return GameLlmCall(sys, turns,
                delegate (string r) { reply = r; },
                delegate (string e) { err = e; });

            if (gen != tsGameGen) yield break;
            if (string.IsNullOrEmpty(reply))
            {
                tsBusy = false;
                tsBusyLabel = "";
                tsErr = string.IsNullOrEmpty(err) ? "市民没想出问题，点一下重试" : err;
                yield break;
            }
            string q = "";
            string[] lines = reply.Replace("\r", "").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string t = WxCleanEmoji(lines[i].Trim());
                if (t.Length > 0) { q = t; break; }
            }
            if (q.StartsWith(pName + "：") || q.StartsWith(pName + ":"))
                q = q.Substring(pName.Length + 1).Trim();
            if (string.IsNullOrEmpty(q)) q = "这件事和死者的职业有关吗？";

            tsQCount++;
            TsAddEntry(false, false, false, partner, pName, "搭子提问", q);
            if (TsTryHandleTrigger(q))
            {
                tsBusy = false;
                tsBusyLabel = "";
                yield break;
            }
            yield return new WaitForSecondsRealtime(0.35f);
            if (gen == tsGameGen)
                yield return TsHostAnswerCo(pName, q, gen);
        }

        // 要一个小提示（不剧透）
        private IEnumerator TsHintCo(int gen)
        {
            tsBusy = true;
            tsBusyLabel = "主持人准备提示";
            List<LlmTurn> turns = new List<LlmTurn>();
            LlmTurn u = new LlmTurn();
            u.role = "user";
            u.text = "【汤面】" + tsCur.surface + "\n【汤底】" + tsCur.bottom
                + "\n【已有问答】\n" + TsHistoryForPrompt()
                + "\n请给玩家一句 15~30 字的温和方向性小提示（只点拨思考方向，绝不能直接说出答案！）。";
            turns.Add(u);

            string reply = null, err = null;
            yield return GameLlmCall("你是海龟汤主持人，只给恰到好处的方向提示，不剧透。",
                turns, delegate (string r) { reply = r; }, delegate (string e) { err = e; });

            if (gen != tsGameGen) yield break;
            tsBusy = false;
            tsBusyLabel = "";
            string hint = string.IsNullOrEmpty(reply) ? "试着多问问主角的身份、身体状况或当时的环境细节~" : WxCleanEmoji(reply.Trim());
            TsAddEntry(false, true, false, null, "主持人", "提示", hint);
        }

        // 玩家提交完整汤底推理，主持人评分并判断是否破案
        private IEnumerator TsJudgeGuessCo(string guess, int gen)
        {
            tsBusy = true;
            tsBusyLabel = "主持人核对真相中";
            List<LlmTurn> turns = new List<LlmTurn>();
            LlmTurn u = new LlmTurn();
            u.role = "user";
            u.text = "【汤面】" + tsCur.surface + "\n【标准汤底】" + tsCur.bottom
                + (string.IsNullOrEmpty(tsCur.keyPoints) ? "" : ("\n【核心汤眼】" + tsCur.keyPoints))
                + "\n【玩家推理】" + guess
                + "\n请判断玩家是否猜中核心真相（允许表述不同，核心逻辑对了就算破案）。"
                + "\n严格只输出一行 JSON，不要代码块：{\"solved\":true或false,\"score\":0到100,\"comment\":\"简短点评(15~40字，没猜中别剧透)\"}";
            turns.Add(u);

            string reply = null, err = null;
            yield return GameLlmCall("你是公正有趣的海龟汤裁判。",
                turns, delegate (string r) { reply = r; }, delegate (string e) { err = e; });

            if (gen != tsGameGen) yield break;
            tsBusy = false;
            tsBusyLabel = "";

            bool solved = false;
            int score = 0;
            string comment = "思路很有意思，但核心真相还差一点点！";
            if (!string.IsNullOrEmpty(reply))
            {
                try
                {
                    int lb = reply.IndexOf('{');
                    int rb = reply.LastIndexOf('}');
                    if (lb >= 0 && rb > lb)
                    {
                        JObject jo = JObject.Parse(reply.Substring(lb, rb - lb + 1));
                        solved = jo["solved"] != null && (bool)jo["solved"];
                        score = jo["score"] != null ? (int)jo["score"] : (solved ? 95 : 40);
                        if (jo["comment"] != null) comment = WxCleanEmoji(((string)jo["comment"]).Trim());
                    }
                }
                catch { }
            }

            if (solved)
            {
                TsAddEntry(false, true, false, null, "主持人", "破案 " + score + "分", comment);
                TsRevealBottom("恭喜破案！");
            }
            else
            {
                TsAddEntry(false, true, false, null, "主持人", "差一点 " + score + "分", comment);
            }
        }

        private void TsRevealBottom(string header)
        {
            tsStage = 2;
            tsGuessMode = false;
            TsAddEntry(true, false, false, null, "", "",
                header + " 共提问 " + tsQCount + " 次\n【完整汤底】" + tsCur.bottom);
        }

        // ================= 绘制「海龟汤」（page 32） =================
        private void DrawTurtleSoupPage(float top)
        {
            ApBg();
            BuildAppUi();
            ApiEnsureStyles();

            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;

            if (tsStage == 0)
            {
                DrawTsLobby(top, px, pw);
                return;
            }

            // 点返回保留当前这碗汤的进度（切去改设置或看微信回来不丢）；想换汤点右上角「换汤」
            ApBack(top + 6f, tsCur != null ? tsCur.title : "海龟汤",
                tsStage == 2 ? "已揭晓汤底" : ("已提问 " + tsQCount + " 次 · 问是/否问题"),
                delegate { page = 0; });

            bool rstArm = Time.realtimeSinceStartup < tsResetConfirmUntil;
            Rect tsRstR = new Rect(px + pw - (rstArm ? 66f : 52f), top + 10f, rstArm ? 66f : 52f, 26f);
            ApFill(tsRstR, 13f, rstArm
                ? new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.22f)
                : (darkMode ? new Color(1f, 1f, 1f, 0.10f) : new Color(0f, 0f, 0f, 0.06f)));
            GUI.Label(tsRstR, rstArm ? "确认换汤?" : "换汤", St(10, rstArm ? WxAcc : WxSub, TextAnchor.MiddleCenter, true));
            if (GUI.Button(tsRstR, GUIContent.none, GUIStyle.none))
            {
                if (tsStage == 2 || rstArm) { TsResetToLobby(); return; }
                tsResetConfirmUntil = Time.realtimeSinceStartup + 4f;
            }

            // 1) 常驻汤面卡片
            float surfY = top + 56f;
            GUIStyle sfSt = St(12, WxInk, TextAnchor.UpperLeft, false);
            sfSt.wordWrap = true;
            string sfTxt = tsCur != null ? tsCur.surface : "";
            float sfH = Mathf.Clamp(sfSt.CalcHeight(new GUIContent(sfTxt), pw - 28f) + 28f, 54f, 118f);
            ApCard(new Rect(px, surfY, pw, sfH));
            GUI.Label(new Rect(px + 14f, surfY + 6f, pw - 28f, 16f),
                "汤面 · " + (tsCur != null ? tsCur.style : ""), St(10, WxAcc, TextAnchor.MiddleLeft, true));
            GUI.Label(new Rect(px + 14f, surfY + 23f, pw - 28f, sfH - 27f), sfTxt, sfSt);

            // 2) 中间问答线索流
            float footH = (tsStage == 1) ? 98f : 56f;
            float feedTop = surfY + sfH + 8f;
            float feedH = PanelRect.y + H - feedTop - footH - 14f;
            if (feedH < 80f) feedH = 80f;
            Rect feedR = new Rect(px, feedTop, pw, feedH);
            float cw = pw - 8f;

            GUIStyle sysSt = St(11, WxSub, TextAnchor.UpperLeft, false);
            sysSt.wordWrap = true;
            GUIStyle msgSt = St(12, WxInk, TextAnchor.UpperLeft, false);
            msgSt.wordWrap = true;

            float contentH = 8f;
            float[] hs = new float[tsLogs.Count];
            for (int i = 0; i < tsLogs.Count; i++)
            {
                TsEntry e = tsLogs[i];
                if (e.isSystem)
                {
                    float h = Mathf.Max(26f, sysSt.CalcHeight(new GUIContent(e.text), cw - 24f) + 12f);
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
            if (tsBusy) contentH += 26f;
            if (tsScrollBottom)
            {
                tsFeedScroll.y = Mathf.Max(0f, contentH - feedH);
                tsScrollBottom = false;
            }
            tsFeedScroll = DragScroll("tsfeed", feedR, tsFeedScroll, contentH);
            tsFeedScroll = GUI.BeginScrollView(feedR, tsFeedScroll,
                new Rect(0f, 0f, cw, contentH), false, false, GUIStyle.none, GUIStyle.none);

            float y = 4f;
            for (int i = 0; i < tsLogs.Count; i++)
            {
                TsEntry e = tsLogs[i];
                float h = hs[i];
                if (e.isSystem)
                {
                    ApFill(new Rect(4f, y, cw - 8f, h), 10f,
                        darkMode ? new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.14f) : new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.08f));
                    GUI.Label(new Rect(14f, y + 6f, cw - 28f, h - 10f), e.text, sysSt);
                    y += h + 6f;
                }
                else
                {
                    ApCard(new Rect(0f, y, cw, h));
                    Rect av = new Rect(10f, y + 10f, 28f, 28f);
                    if (e.isHost)
                    {
                        ApFill(av, 14f, new Color(0.14f, 0.72f, 0.56f, 0.22f));
                        GUI.Label(av, "汤", St(12, new Color(0.14f, 0.72f, 0.56f, 1f), TextAnchor.MiddleCenter, true));
                    }
                    else if (e.isMe) DrawWxAvatar(av, null, e.who);
                    else WxAvatarCircle(av, e.ch, WxFloat);

                    GUI.Label(new Rect(44f, y + 7f, cw - 118f, 18f), e.who,
                        St(12, e.isHost ? new Color(0.14f, 0.72f, 0.56f, 1f) : (e.isMe ? WxAcc : WxInk), TextAnchor.MiddleLeft, true));

                    if (!string.IsNullOrEmpty(e.badge))
                    {
                        Color bc = WxSub;
                        if (e.badge == "是" || e.badge.StartsWith("接近") || e.badge.StartsWith("破案"))
                            bc = new Color(0.12f, 0.74f, 0.48f, 1f);
                        else if (e.badge == "不是") bc = new Color(0.92f, 0.30f, 0.36f, 1f);
                        else if (e.badge == "提示") bc = new Color(0.95f, 0.62f, 0.14f, 1f);
                        Rect br = new Rect(cw - 72f, y + 8f, 62f, 16f);
                        ApFill(br, 8f, new Color(bc.r, bc.g, bc.b, darkMode ? 0.22f : 0.14f));
                        GUI.Label(br, e.badge, St(9, bc, TextAnchor.MiddleCenter, true));
                    }
                    GUI.Label(new Rect(44f, y + 26f, cw - 54f, h - 28f), e.text, msgSt);
                    y += h + 8f;
                }
            }
            if (tsBusy)
            {
                GUI.Label(new Rect(10f, y + 2f, cw - 20f, 20f),
                    (string.IsNullOrEmpty(tsBusyLabel) ? "思考中" : tsBusyLabel) + "…",
                    St(11, WxSub, TextAnchor.MiddleLeft, false));
            }
            GUI.EndScrollView();

            // 3) 底部互动区
            float fy = feedTop + feedH + 8f;
            if (!string.IsNullOrEmpty(tsErr))
                GUI.Label(new Rect(px, fy - 18f, pw, 16f), tsErr, St(10, WxAcc, TextAnchor.MiddleLeft, false));

            if (tsStage == 1)
            {
                // 快捷操作排：让市民问 / 给提示 / 猜汤底 / 掀锅
                float bw4 = (pw - 18f) / 4f;
                ApButton(new Rect(px, fy, bw4, 28f), tsPartners.Count > 0 ? "市民提问" : "无搭子", delegate
                {
                    if (!tsBusy && tsPartners.Count > 0) StartCoroutine(TsPartnerAskCo(tsGameGen));
                }, !tsBusy && tsPartners.Count > 0);
                ApButton(new Rect(px + (bw4 + 6f), fy, bw4, 28f), "小提示", delegate
                {
                    if (!tsBusy) StartCoroutine(TsHintCo(tsGameGen));
                }, !tsBusy);
                ApButton(new Rect(px + (bw4 + 6f) * 2f, fy, bw4, 28f), tsGuessMode ? "回提问" : "猜汤底", delegate
                {
                    tsGuessMode = !tsGuessMode;
                }, tsGuessMode);
                bool revArm = Time.realtimeSinceStartup < tsRevealConfirmUntil;
                ApButton(new Rect(px + (bw4 + 6f) * 3f, fy, bw4, 28f), revArm ? "确认掀锅?" : "掀锅底", delegate
                {
                    if (tsBusy) return;
                    if (revArm)
                    {
                        tsRevealConfirmUntil = 0f;
                        TsRevealBottom("主动掀锅！");
                    }
                    else
                    {
                        tsRevealConfirmUntil = Time.realtimeSinceStartup + 4f;
                    }
                }, revArm);

                // 输入框 + 发送
                float iy = fy + 36f;
                float btnW = 64f;
                Rect inR = new Rect(px, iy, pw - btnW - 8f, 38f);
                ApField(inR, 19f, true);
                ApGhostTx(new Rect(inR.x + 12f, inR.y, inR.width - 24f, inR.height),
                    tsGuessMode ? "写出你推理的完整真相…" : "提一个「是/否」问题…", tsInput);
                bool enter = Event.current.type == EventType.KeyDown
                    && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter);
                tsInput = GUI.TextField(new Rect(inR.x + 12f, inR.y + 8f, inR.width - 24f, 22f),
                    tsInput == null ? "" : tsInput, 200, apInput);
                Action sendAct = delegate
                {
                    if (tsBusy) return;
                    string txt = (tsInput ?? "").Trim();
                    if (txt.Length == 0) return;
                    tsInput = "";
                    if (tsGuessMode)
                    {
                        TsAddEntry(false, false, true, null, MeName, "猜真相", txt);
                        if (!TsTryHandleTrigger(txt))
                            StartCoroutine(TsJudgeGuessCo(txt, tsGameGen));
                    }
                    else
                    {
                        tsQCount++;
                        TsAddEntry(false, false, true, null, MeName, "提问", txt);
                        if (!TsTryHandleTrigger(txt))
                            StartCoroutine(TsHostAnswerCo(MeName, txt, tsGameGen));
                    }
                };
                ApButton(new Rect(inR.xMax + 8f, iy, btnW, 38f), tsGuessMode ? "提交" : "提问", sendAct, !tsBusy);
                if (enter && !tsBusy && !string.IsNullOrEmpty(tsInput)) sendAct();
            }
            else
            {
                if (tsPartners.Count > 0)
                {
                    float hw = (pw - 8f) * 0.5f;
                    string mLbl = tsMemoBusy ? "写入中…" : (tsMemoSaved ? "已写入 ✓" : "写入记忆");
                    ApButton(new Rect(px, fy + 6f, hw, 40f), mLbl, delegate
                    {
                        if (tsMemoBusy || tsMemoSaved) return;
                        tsMemoBusy = true;
                        string tr = "汤名：《" + (tsCur != null ? tsCur.title : "海龟汤") + "》\n汤面："
                            + (tsCur != null ? tsCur.surface : "") + "\n汤底：" + (tsCur != null ? tsCur.bottom : "")
                            + "\n" + TsHistoryForPrompt();
                        StartCoroutine(GameSaveMatchMemoryCo("海龟汤", tsPartners, tr, delegate (bool ok, string msg)
                        {
                            tsMemoBusy = false;
                            if (ok) { tsMemoSaved = true; TsAddEntry(true, false, false, null, "", "", msg); }
                            else tsErr = msg;
                        }));
                    }, !tsMemoBusy && !tsMemoSaved);
                    ApButton(new Rect(px + hw + 8f, fy + 6f, hw, 40f), "换一碗新汤", delegate { TsResetToLobby(); }, true);
                }
                else
                {
                    ApButton(new Rect(px, fy + 6f, pw, 40f), "换一碗新汤", delegate { TsResetToLobby(); }, true);
                }
            }
        }

        private void DrawTsLobby(float top, float px, float pw)
        {
            ApBack(top + 6f, "海龟汤", "水平思考破案 · 可拉市民组队猜", delegate { page = 0; });

            float viewTop = top + 60f;
            float viewH = PanelRect.y + H - viewTop - 16f;
            if (viewH < 100f) viewH = 100f;
            Rect view = new Rect(px, viewTop, pw, viewH);
            float cw = pw - 8f;

            TsLoadCustomSoups(false);
            List<AssetCharacter> allPool = GameAllCitizensPool();
            List<AssetCharacter> pool = GameFilterCitizens(allPool, tsSearch, tsPartnerKeys);
            bool tsFiltering = !string.IsNullOrEmpty(tsSearch) && tsSearch.Trim().Length > 0;
            int tsShowCnt = (tsFiltering || tsPoolExpanded) ? pool.Count : Mathf.Min(pool.Count, Mathf.Max(4, tsPartnerKeys.Count + 1));
            bool tsCanToggle = (!tsFiltering && pool.Count > tsShowCnt) || tsPoolExpanded;

            float customSecH = 66f + (tsCustomSoups.Count > 0 ? tsCustomSoups.Count * 56f : 48f);
            float contentH = 264f + Mathf.Max(1, tsShowCnt) * 48f + (tsCanToggle ? 34f : 0f) + customSecH + TsBuiltins.Length * 56f + 36f;
            tsLobbyScroll = DragScroll("tslobby", view, tsLobbyScroll, contentH);
            tsLobbyScroll = GUI.BeginScrollView(view, tsLobbyScroll,
                new Rect(0f, 0f, cw, contentH), false, false, GUIStyle.none, GUIStyle.none);

            float y = 2f;
            if (!string.IsNullOrEmpty(tsErr))
            {
                GUIStyle errSt = St(10, WxAcc, TextAnchor.UpperLeft, false);
                errSt.wordWrap = true;
                float eh = Mathf.Max(18f, errSt.CalcHeight(new GUIContent(tsErr), cw) + 4f);
                GUI.Label(new Rect(0f, y, cw, eh), tsErr, errSt);
                y += eh + 4f;
            }

            // 1) AI 现编新汤
            GUI.Label(new Rect(0f, y, cw, 18f), "AI 现场现编一碗新汤", apGroup);
            y += 22f;
            ApCard(new Rect(0f, y, cw, 88f));
            ApSeg(new Rect(12f, y + 10f, cw - 24f, 26f),
                new string[] { "悬疑反转", "日常搞笑", "微恐怪谈" },
                tsAiStyle, delegate (int idx) { tsAiStyle = idx; });
            ApButton(new Rect(12f, y + 44f, cw - 24f, 34f),
                tsBusy ? (tsBusyLabel + "…") : "让 AI 现编一碗新汤开喝",
                delegate { if (!tsBusy) StartCoroutine(TsGenerateSoupCo(tsGameGen)); }, !tsBusy);
            y += 98f;

            // 2) 选择破案搭子（0~3 位全镇市民）
            GUI.Label(new Rect(0f, y, cw, 18f),
                "邀请市民搭子（已选 " + tsPartnerKeys.Count + " 位 · 全镇共 " + allPool.Count + " 人）", apGroup);
            y += 22f;
            tsSearch = DrawGameSearchBar(y, cw, tsSearch);
            y += 38f;
            for (int i = 0; i < tsShowCnt; i++)
            {
                AssetCharacter c = pool[i];
                string k = FileKeyOf(c);
                bool on = tsPartnerKeys.Contains(k);
                Rect rr = new Rect(0f, y, cw, 42f);
                ApFill(new Rect(rr.x - 1f, rr.y - 1f, rr.width + 2f, rr.height + 2f), 13f, WxLine);
                ApFill(rr, 12f, WxFloat);
                WxAvatarCircle(new Rect(10f, y + 6f, 30f, 30f), c, WxFloat);
                GUI.Label(new Rect(48f, y, cw - 88f, 42f), NameOf(c), apBody);
                ApiRadio(rr, on, WxFloat);
                if (GUI.Button(rr, GUIContent.none, GUIStyle.none))
                {
                    if (on) tsPartnerKeys.Remove(k);
                    else if (tsPartnerKeys.Count < 3) tsPartnerKeys.Add(k);
                }
                y += 48f;
            }
            if (tsCanToggle)
            {
                ApButton(new Rect(0f, y, cw, 28f),
                    tsPoolExpanded ? "收起市民列表 ▴" : ("展开全部 " + pool.Count + " 位市民 ▾（或直接在上面搜名字）"),
                    delegate { tsPoolExpanded = !tsPoolExpanded; }, false);
                y += 34f;
            }
            y += 6f;

            // 3) 自建外置题库（ParaAIChat.data/soups/*.txt / *.json）
            GUI.Label(new Rect(0f, y, cw, 18f),
                "自建海龟汤题库（" + tsCustomSoups.Count + " 碗 · 支持 .txt / .json）", apGroup);
            y += 22f;
            float bw2 = (cw - 8f) * 0.5f;
            ApButton(new Rect(0f, y, bw2, 30f), "打开题库目录", delegate
            {
                try
                {
                    string dir = TsSoupDir();
                    TsEnsureSampleFile(dir);
                    System.Diagnostics.Process.Start("explorer.exe", dir);
                }
                catch { }
            }, false);
            ApButton(new Rect(bw2 + 8f, y, bw2, 30f), "刷新题库", delegate
            {
                TsLoadCustomSoups(true);
            }, false);
            y += 38f;

            if (tsCustomSoups.Count == 0)
            {
                ApCard(new Rect(0f, y, cw, 42f));
                GUI.Label(new Rect(12f, y, cw - 24f, 42f),
                    "把 .txt/.json 放进 soups 目录点刷新即可开喝（内含格式说明）", apSub);
                y += 48f;
            }
            else
            {
                for (int i = 0; i < tsCustomSoups.Count; i++)
                {
                    TsSoup sp = tsCustomSoups[i];
                    Rect rr = new Rect(0f, y, cw, 50f);
                    ApFill(new Rect(rr.x - 1f, rr.y - 1f, rr.width + 2f, rr.height + 2f), 13f, WxLine);
                    ApFill(rr, 12f, WxFloat);
                    GUI.Label(new Rect(12f, y + 7f, cw - 76f, 18f), sp.title, St(13, WxInk, TextAnchor.MiddleLeft, true));
                    GUI.Label(new Rect(cw - 66f, y + 8f, 54f, 16f), sp.style, St(9, new Color(0.14f, 0.72f, 0.56f, 1f), TextAnchor.MiddleRight, true));
                    GUI.Label(new Rect(12f, y + 27f, cw - 24f, 16f), WxClip(sp.surface, 22), apSub);
                    if (GUI.Button(rr, GUIContent.none, GUIStyle.none))
                    {
                        TsStartWithSoup(sp);
                        break;
                    }
                    y += 56f;
                }
            }
            y += 6f;

            // 4) 内置 15 道经典海龟汤
            GUI.Label(new Rect(0f, y, cw, 18f), "内置经典汤库（" + TsBuiltins.Length + " 碗 · 点击即开）", apGroup);
            y += 22f;
            for (int i = 0; i < TsBuiltins.Length; i++)
            {
                TsSoup sp = TsBuiltins[i];
                Rect rr = new Rect(0f, y, cw, 50f);
                ApFill(new Rect(rr.x - 1f, rr.y - 1f, rr.width + 2f, rr.height + 2f), 13f, WxLine);
                ApFill(rr, 12f, WxFloat);
                GUI.Label(new Rect(12f, y + 7f, cw - 76f, 18f), sp.title, St(13, WxInk, TextAnchor.MiddleLeft, true));
                GUI.Label(new Rect(cw - 66f, y + 8f, 54f, 16f), sp.style, St(9, WxAcc, TextAnchor.MiddleRight, false));
                GUI.Label(new Rect(12f, y + 27f, cw - 24f, 16f), WxClip(sp.surface, 22), apSub);
                if (GUI.Button(rr, GUIContent.none, GUIStyle.none))
                {
                    TsStartWithSoup(sp);
                    break;
                }
                y += 56f;
            }
            GUI.EndScrollView();
        }
    }
}
