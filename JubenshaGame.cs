// JubenshaGame.cs —— 手机「游戏」文件夹第四款大作：迷你本格「剧本杀」（page 34）
// 借鉴开源多智能体剧本杀核心架构，专为 Paralives 市民打造：
// 1) 双层角色注入（市民本人性格 × 剧本嫌疑人卡）：AI 表现得像「熟人朋友在桌游房认真玩本」，绝不念稿背书；
// 2) 严格信息隔离：每位 AI 市民只看到自己的角色本（时间线/秘密/是否真凶）+ 公开证物，绝不开上帝视角；
// 3) 副 API 滚动压缩记忆：每 6 轮讨论后台自动把前文压缩成「已查明事实与核心矛盾表」，长对话不降智；
// 4) 内置 3 部严密 4 人本格微本 + 外置 ParaAIChat.data/scripts/*.json 自建剧本库 + AI 现编微本 + 赛后复盘与写入记忆。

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
        private class JbRoleDef
        {
            public string roleName = "";
            public string publicBio = "";   // 公开身份（所有人可见）
            public string goals = "";       // 主线与支线任务（换行/分号分隔）
            public string relations = "";   // 人物关系表（对另外 3 人的关系，换行/分号分隔）
            public string timeline = "";    // 个人时间线（仅本人可见，换行/分号分隔）
            public string secret = "";      // 不可告人的秘密（仅本人可见）
            public bool isKiller = false;
        }

        private class JbClueDef
        {
            public int round = 1;           // 1=一搜(案发现场与公共区) / 2=二搜(私密房间与隐私)
            public string place = "";       // 搜证地点
            public string title = "";       // 证物名称
            public string detail = "";      // 证物详情（纯客观物证描述，不含括号剧透）
            public string ownerHint = "";   // 指向哪位角色（仅用于 AI 真凶判断是否私藏）
            public string unlocksPlace = "";// 搜出后自然解锁的二搜私密房间名（留空则不解锁）
            public bool isSmokeBomb = false;// true=烟雾弹/无辜者黑料（用于搅浑水）
            public bool found = false;
            public bool hidden = false;     // true=被搜证人私藏（其他人不可见）
            public bool hiddenByMe = false; // true=被玩家私藏（仅玩家在证物本里可见，可随时选择公开）
        }

        private class JbQuizQ
        {
            public string question = "";
            public string[] options = new string[0];
        }

        private class JbScript
        {
            public string title = "";
            public string style = "";
            public string dmName = "主理警探"; // 剧本内带身份的 DM 主持 NPC
            public string dmPersona = "";     // 贴合剧本年代/画风的 DM 性格与说话口吻
            public string midEvent = "";      // 一搜结束时的中场突发事件（推动解锁剩余二搜私密区）
            public string intro = "";         // 公共案情背景
            public string truth = "";         // 完整真相复盘
            public readonly List<JbRoleDef> roles = new List<JbRoleDef>();
            public readonly List<JbClueDef> clues = new List<JbClueDef>();
            public readonly List<JbQuizQ> quiz = new List<JbQuizQ>(); // 可选：1v1 私密心测分角题库
        }

        private class JbPlayer
        {
            public bool isMe = false;
            public AssetCharacter ch = null;
            public string name = "";        // 市民名字 / 玩家名
            public JbRoleDef role = null;   // 抽到的剧本角色
            public bool introDone = false;
            public string quizAnswers = ""; // 私密心测作答（仅后台与赛后复盘档案可见）
            public string dmReason = "";    // DM 私密分角判词（仅本人递本时与赛后复盘档案可见）
            public readonly Dictionary<string, string> suspicionMap = new Dictionary<string, string>(); // 内部心理怀疑图（角色名 -> 怀疑度与理由）
            public bool needResponse = false; // 是否刚被踩到痛脚/点名质疑，需优先抢麦反驳
            public string topSuspect = "";    // 当前最怀疑的角色短名
            public int topSuspicionScore = 0; // 0~10 最高怀疑度
        }

        private class JbLog
        {
            public bool isSystem = false;
            public bool isDm = false;
            public bool isClue = false;
            public bool isOoc = false;      // 随机掉落的皮下闲聊（无关案情，不混入案情压缩摘要）
            public bool isMe = false;
            public AssetCharacter ch = null;
            public string speaker = "";
            public string tag = "";
            public string text = "";
        }

        // 0=大厅 / 1=读本自我介绍 / 2=搜证与自由盘问 / 3=投票指凶 / 4=真相复盘 / 5=1v1私密心测分角
        private int jbStage = 0;
        private bool jbWaitingRead = false;  // 开本后先给玩家读本时间，点「读完了」再开始自我介绍
        private int jbModal = 0; // 0=无 / 1=看我的剧本 / 2=证物本 / 3=选择搜证点 / 4=搜到证物公开或私藏 / 5=赛后全员心测档案
        private bool jbUseQuiz = true;       // 开本模式：true=1v1私密心测分角 / false=随机速开
        private int jbQuizStep = 0;          // 当前作答到第几道心测题
        private bool jbQuizAssigned = false; // DM 是否已完成私密分角等待玩家收本
        private string jbQuizCustomInput = "";
        private readonly List<string> jbMyQuizAnswers = new List<string>();
        private readonly List<AssetCharacter> jbQuizPickedCitizens = new List<AssetCharacter>();
        private Vector2 jbQuizScroll = Vector2.zero;
        private int jbSearchRound = 1;       // 1=一搜(公共现场，私密房间需钥匙或中场事件解锁) / 2=二搜(全私密房间开放)
        private readonly HashSet<string> jbUnlockedPlaces = new HashSet<string>(); // 通过关键线索提前解锁的二搜房间
        private readonly HashSet<string> jbEmptyCheckedPlaces = new HashSet<string>(); // 玩家亲自翻查确认已空的房间（防止AI私藏直接暴露已搜空）
        private int jbTurnsSinceDm = 0;      // 距离上次 DM 控场已进行的戏内讨论轮次（满 3 轮自动控场）
        private JbClueDef jbPendingClue = null;
        private readonly HashSet<string> jbSelectedKeys = new HashSet<string>();
        private int jbBetIdx = 0;
        private string jbSearch = "";
        private string jbGenTheme = "";      // AI 现编新本可选题材/风格
        private bool jbPoolExpanded = false;
        private int jbSideTab = 0;           // 平板右侧常驻栏：0=我的剧本 / 1=证物本 / 2=搜证
        private Vector2 jbSideScroll = Vector2.zero;
        private Vector2 jbLobbyRightScroll = Vector2.zero;

        private JbScript jbCur = null;
        private readonly List<JbScript> jbCustomScripts = new List<JbScript>();
        private bool jbCustomLoaded = false;
        private readonly List<JbPlayer> jbPlayers = new List<JbPlayer>();
        private readonly List<JbLog> jbLogs = new List<JbLog>();

        private int jbTurnIdx = 0;
        private int jbApLeft = 5;            // 搜证行动点（总共可搜出证物）
        private int jbOocCooldown = 1;       // 皮下闲聊冷却回合数（防止频繁刷屏）
        private bool jbOocMode = false;      // 玩家发言模式：false=戏内盘案 / true=皮下闲聊
        private string jbMemorySummary = ""; // 副 API 滚动压缩的已查明事实表
        private int jbCompressedCount = 0;
        private bool jbCompressing = false;

        private int jbPrizePool = 0;
        private int jbMyBet = 0;
        private bool jbBusy = false;
        private string jbBusyLabel = "";
        private string jbInput = "";
        private string jbErr = "";
        private bool jbMeWin = false;
        private bool jbAfterTalkDone = false;
        private bool jbMemoBusy = false;
        private bool jbMemoSaved = false;
        private Vector2 jbLobbyScroll = Vector2.zero;
        private Vector2 jbFeedScroll = Vector2.zero;
        private Vector2 jbModalScroll = Vector2.zero;
        private bool jbScrollBottom = false;
        private int jbGameGen = 0;
        private float jbResetConfirmUntil = 0f;

        // ================= 内置 3 部精品 4 人本格推理微本 =================
        private static List<JbScript> jbBuiltinsCache = null;

        private static List<JbScript> GetJbBuiltins()
        {
            if (jbBuiltinsCache != null) return jbBuiltinsCache;
            jbBuiltinsCache = new List<JbScript>();

            // 本 1：《午夜钟声》
            JbScript s1 = new JbScript();
            s1.title = "午夜钟声";
            s1.style = "豪门本格";
            s1.dmName = "陈探长";
            s1.dmPersona = "民国租界老派探长，烟不离手、说话沉稳略带江湖老辣与考究腔，习惯掐着怀表核对时间线，绝不剧透但一针见血。";
            s1.midEvent = "外头一道闷雷炸响，老宅走廊的电路骤然跳闸闪了两下；陈探长借着手电光撬开了二楼紧闭的木门，沉声宣布搜查令已批，二楼所有私密房间即刻开放搜查。";
            s1.intro = "暴雨夜，收藏家顾老爷在书房喝完安神茶后，于 22:30 被发现倒在反锁的书房内身亡，桌上的红茶杯残留氰化物。今晚宅里只有四个人在二楼活动。";
            s1.truth = "真凶是【私人医生·沈清】。顾老爷发现沈清长期倒卖假古董并准备明天报警。21:40 沈清借送安神茶之机把速溶毒胶囊粘在杯盖内侧；22:00 顾老爷合盖焖茶后饮用，22:15 毒发身亡。沈清故意把书房挂钟拨慢 15 分钟并利用细渔线从门缝拉动老式插销制造密室假象。";
            s1.roles.Add(new JbRoleDef
            {
                roleName = "私人医生·沈清",
                publicBio = "顾老爷的贴身医生，负责每日调配安神茶。",
                goals = "主线：隐藏真凶身份，引导大家把票投给别人\n支线：绝不承认私下调包变卖过顾府古画",
                relations = "顾晨：老爷亲侄子，急需用钱，最适合替你背锅\n周姨：在顾家干了二十年的老管家，21:35 见过你端茶\n林夏：受邀鉴画的画廊老板，眼光毒辣，要提防她提到赝品",
                timeline = "21:30  在药房调配安神茶，暗中准备速溶毒胶囊\n21:40  送茶进书房，借合盖把毒胶囊粘在杯盖内侧\n21:50  离开书房在走廊整理病历\n22:10  听见书房内倒地声，在门缝外用渔线拉上插销制造密室",
                secret = "你就是真凶！顾老爷查出你调包古董扬言明早报警，你才动了杀心。被追问杯盖和渔线时务必冷静圆谎，把火引向偷进书房的顾晨或掌管钥匙的周姨。",
                isKiller = true
            });
            s1.roles.Add(new JbRoleDef
            {
                roleName = "侄子·顾晨",
                publicBio = "顾老爷的亲侄子，最近投资亏了不少钱。",
                goals = "主线：找出杀害叔叔的真凶，洗清自己的嫌疑\n支线：尽量别让大家发现你顺手摸走了书桌上的怀表",
                relations = "沈清：叔叔的私人医生，平时文质彬彬但神神秘秘\n周姨：看着你长大的管家，嘴碎但很护着顾家\n林夏：帮过你一次的画廊老板，两人私下有旧交情",
                timeline = "21:20  找叔叔借钱被痛骂一顿，气冲冲离开\n21:45  偷偷潜入书房想翻保险箱密码本，看见茶壶冒热气没敢碰茶，顺手拿了怀表\n22:00  躲去二楼阳台抽烟压惊\n22:30  撞开反锁的书房门发现尸体",
                secret = "你不是凶手，但 21:45 潜入书房偷了怀表还磕停在 21:46。被问到行踪会心虚，但绝对没动过茶杯。",
                isKiller = false
            });
            s1.roles.Add(new JbRoleDef
            {
                roleName = "女管家·周姨",
                publicBio = "在顾家干了二十年的老管家，掌管全宅钥匙。",
                goals = "主线：揪出害死老爷的真凶\n支线：不要让人追查顾家备用钥匙的去向",
                relations = "沈清：老爷最信任的医生，今晚 21:35 刚端茶进书房\n顾晨：不省心的少爷，21:20 刚跟老爷大吵一架\n林夏：今晚来做客的画廊老板，一直在研究大厅字画",
                timeline = "21:35  在走廊看见沈清端着安神茶进书房\n21:55  端水果到书房外敲门，老爷说在忙让放门口\n22:05  路过二楼拐角时闻到一阵若有若无的苦杏仁味，但分不清是从药房还是书房飘出来的\n22:25  听见书房里传来闷响，很快大家聚过来撞门",
                secret = "你不是凶手，但你私下配了一把备用钥匙给外面欠债的儿子，很怕大家怀疑密室是靠钥匙锁的。",
                isKiller = false
            });
            s1.roles.Add(new JbRoleDef
            {
                roleName = "画廊老板·林夏",
                publicBio = "受邀来鉴赏古董的客人，与顾老爷有商业合作。",
                goals = "主线：结合假画疑云和走廊见闻找出真凶\n支线：保护画廊名声，不主动提帮顾晨遮掩过的旧假画",
                relations = "沈清：私人医生，平时文质彬彬，今晚总在二楼走廊晃悠\n顾晨：老爷侄子，以前托你帮他出过手，人有点冲动\n周姨：老实本分的老管家，对宅里动静最敏感",
                timeline = "21:15  在大厅鉴画时惊觉顾府三幅古画被换成了高仿\n21:50  回客房给助理打电话核实这批画的经手人\n22:12  出门倒水时在昏暗走廊瞥见一个穿深色长袖的背影蹲在书房门边，听见一声极轻的“咔哒”声后对方闪进拐角（看不清是沈清还是顾晨）\n22:30  听见动静赶到书房现场",
                secret = "你不是凶手，掌握『古画被调包』和『22:12 书房门边有深色长袖背影』两条关键疑点，但当时走廊太暗你没看清脸，必须靠盘问核对才能锁死真凶！",
                isKiller = false
            });
            s1.clues.Add(new JbClueDef { round = 1, place = "书房现场", title = "顾老爷的茶具与慢钟", detail = "红木桌上摆着一只喝了大半的青瓷茶杯，杯底沉淀着几片泡开的安神茶叶；墙上的西洋挂钟指针比走廊落地钟慢了整整一刻钟。", ownerHint = "沈清" });
            s1.clues.Add(new JbClueDef { round = 1, place = "书房现场", title = "怀表压痕与药房铜钥", detail = "书桌皮垫上留着一只怀表压出的圆形凹痕，表却不翼而飞；桌角抽屉缝里掉出一把挂着黄铜牌的钥匙，牌上刻着“二楼药房”。", ownerHint = "顾晨", unlocksPlace = "药房(私密)", isSmokeBomb = true });
            s1.clues.Add(new JbClueDef { round = 1, place = "走廊阳台", title = "薄荷烟头与配锁单据", detail = "二楼阳台花盆里压着一枚还带潮气的薄荷味烟头；旁边地砖缝里卡着半张配锁店的收据，上面隐约能看见“顾宅二楼”“周”字样，背面还夹着客房总备钥。", ownerHint = "周姨", unlocksPlace = "客房(私密)", isSmokeBomb = true });
            s1.clues.Add(new JbClueDef { round = 1, place = "走廊阳台", title = "古画异常笔触与朱砂粉", detail = "走廊尽头挂着顾老爷最爱的一幅山水轴，画心落款处墨色浮浅，与画廊客人的鉴画放大镜上残留的新朱砂粉如出一辙。", ownerHint = "林夏", isSmokeBomb = true });
            s1.clues.Add(new JbClueDef { round = 2, place = "药房(私密)", title = "空胶囊壳与撕碎草稿", detail = "药房垃圾桶底层有两枚拆开的透明速溶空胶囊壳，残留微弱苦杏仁气味；旁边压着半张撕碎的草稿纸，残字写着『三幅真迹被调包……明早报警……沈』。", ownerHint = "沈清" });
            s1.clues.Add(new JbClueDef { round = 2, place = "药房(私密)", title = "沾有胶渍的细尼龙丝", detail = "药房工具盒底层缠着一卷极细的透明渔线，线头磨毛并沾着黄铜插销锈屑，旁边的青瓷杯盖内侧同样沾着一圈微弱凝胶状白渍。", ownerHint = "沈清" });
            s1.clues.Add(new JbClueDef { round = 2, place = "客房(私密)", title = "外套里的旧怀表", detail = "顾晨搭在椅背上的外套口袋里藏着一只金壳怀表，表壳侧面有一道新磕痕，指针死死停在 21:46。", ownerHint = "顾晨", isSmokeBomb = true });
            s1.clues.Add(new JbClueDef { round = 2, place = "客房(私密)", title = "手写鉴画便签", detail = "林夏公文包里夹着一张手写便签：『顾府书房三幅古画确系高仿，去年借出装裱的签收单落款为“清”』。", ownerHint = "沈清" });
            s1.quiz.Add(new JbQuizQ
            {
                question = "暴雨砸在旧玻璃窗上。如果今晚这场雨必须落在一件东西上，你更愿意它落在：",
                options = new string[]
                {
                    "A. 困在屋檐下的孤鸟",
                    "B. 案头将谢的白茶花",
                    "C. 石缝里疯长的野草",
                    "D. 走廊尽头生锈的铜铃"
                }
            });
            s1.quiz.Add(new JbQuizQ
            {
                question = "梦里有人推开一扇漆黑的木门，把桌上的四样旧物推到你面前，你下意识先伸手碰哪一样？",
                options = new string[]
                {
                    "A. 停在某个时刻的金壳怀表",
                    "B. 沾着未干墨迹的旧信纸",
                    "C. 还在冒微弱热气的青瓷茶盏",
                    "D. 磨得发亮的黄铜钥匙串"
                }
            });
            s1.quiz.Add(new JbQuizQ
            {
                question = "如果你必须把一句真话藏进这栋老宅里，直到天亮都不许人发现，你会把它藏在：",
                options = new string[]
                {
                    "A. 挂钟背面最响却最没人看的地方",
                    "B. 烧了一半的壁炉灰烬里",
                    "C. 锁在无人问津的旧木匣底层",
                    "D. 夹进一幅人人赞叹的山水画背后"
                }
            });
            jbBuiltinsCache.Add(s1);

            // 本 2：《末班画室》
            JbScript s2 = new JbScript();
            s2.title = "末班画室";
            s2.style = "校园悬疑";
            s2.dmName = "陆警官";
            s2.dmPersona = "美院辖区刑警，冷静克制、语速利落，习惯用现场勘查和电子日志说话，偶尔用冷幽默敲打前后矛盾的人。";
            s2.midEvent = "保卫处老师终于拿来总控钥匙，走廊警灯蓝光映在玻璃门上。陆警官拉起警戒线，宣布已拿到校方授权，助教办公桌与储藏室即刻开封核查。";
            s2.intro = "美院毕业展前夜，天才画手陆泽在 404 画室的松节油熏蒸事故中窒息身亡。门窗紧闭，画室排气扇电源被拔掉。当晚留校的只有与他关系最深的四个人。";
            s2.truth = "真凶是【指导助教·陈默】。陆泽发现陈默盗用自己未公开的毕设草稿拿去国外参赛获奖，约定今晚 22:00 对质。21:45 陈默在陆泽的冰美式里掺入强效安眠药，等他 22:05 昏睡后，将整桶高挥发溶剂泼在暖气片上并拔掉排气扇插头，随后用画室备用卡锁门离开。";
            s2.roles.Add(new JbRoleDef
            {
                roleName = "指导助教·陈默",
                publicBio = "画室助教，平时温和照顾学生，掌管画室备用门禁卡。",
                goals = "主线：隐瞒下药与锁门真相，逃脱指认\n支线：绝不承认盗用陆泽的毕设原稿参加国际赛",
                relations = "许言：陆泽的室友兼死对头，刚和他大吵一架，很好泼脏水\n苏禾：陆泽刚闹掰的模特，21:48 擦肩见过你拎溶剂\n阿哲：负责布展的社长，掌管画室电源检查",
                timeline = "21:35  买来两杯冰美式，在陆泽那杯里掺入强效安眠药\n21:45  送咖啡进 404 画室，21:48 又去储藏室拎了一桶新溶剂\n22:05  返回见陆泽昏睡，把溶剂泼上暖气片、拔排气扇并用备用卡锁门\n22:20  假装刚从校外打印店回来",
                secret = "你就是真凶！陆泽发现你抄袭他的毕设草稿拿了金奖，今晚要曝光你。咬死自己一直在打印店，把嫌疑引向划破画作的许言或刚分手的苏禾。",
                isKiller = true
            });
            s2.roles.Add(new JbRoleDef
            {
                roleName = "同窗室友·许言",
                publicBio = "陆泽的室友兼竞争对手，画风与陆泽相近。",
                goals = "主线：找出害死陆泽的真凶，证明自己清白\n支线：别让大家因为你划破过废画就认定你是凶手",
                relations = "陈默：表面温和的助教，21:50 亲眼看见他拎着咖啡进 404\n苏禾：陆泽的御用模特，最近和陆泽关系很僵\n阿哲：策展社长，22:35 和你一起撞开画室门",
                timeline = "21:10  和陆泽因毕业展主展位大吵一架\n21:15  一气之下用美工刀划破了他一张废弃习作\n21:50  在走廊看见陈默拎着咖啡进 404，随后独自上天台吹风\n22:35  回画室拿画具时发现门反锁，和阿哲撞门发现惨案",
                secret = "你不是凶手，但 21:15 划破过陆泽的废画，怕被大家当成因妒生恨。",
                isKiller = false
            });
            s2.roles.Add(new JbRoleDef
            {
                roleName = "兼职模特·苏禾",
                publicBio = "陆泽的御用模特，一周前刚和他闹掰。",
                goals = "主线：用时间线和所见揪出真凶\n支线：别提你偷拍了陆泽给策展人的推荐信",
                relations = "陈默：助教，平时很温和，今晚穿件浅色外套\n许言：陆泽室友，脾气冲，今晚也穿了浅色卫衣\n阿哲：策展社长，平时总在展厅忙前忙后",
                timeline = "21:30  去 404 拿回落下的项链，见陆泽正在喝冰美式人很清醒\n21:48  离开时在熄灯的走廊擦肩遇到一个穿浅色上衣、低头拎着大桶的人（背光没看清脸，分不清是陈默还是许言）\n22:10  在楼下便利店买水（留有小票作证）",
                secret = "你不是凶手，但 21:30 顺手偷拍了陆泽给策展人的推荐信；21:48 擦肩那个拎大桶的浅色背影到底是谁，得盘清楚！",
                isKiller = false
            });
            s2.roles.Add(new JbRoleDef
            {
                roleName = "策展社长·阿哲",
                publicBio = "毕业展总负责人，负责安排展厅与布展经费。",
                goals = "主线：查出 22:08 到底是谁刷卡锁死了 404\n支线：别让大家查布展经费的账本",
                relations = "陈默：画室助教，平时穿着一件浅灰色毛衣\n许言：陆泽室友，22:35 和你一起撞门\n苏禾：模特，21:50 之后就下楼了",
                timeline = "21:25  检查 404 电源时确认排气扇正常运转\n22:08  经过楼梯口听见 404 门禁『滴』的一声刷卡反锁，回头只瞥见一道浅色衣摆闪进拐角\n22:35  和许言闻到刺鼻气味后一起撞开门",
                secret = "你不是凶手，但挪用了一小笔布展经费买限量颜料，担心被查账。",
                isKiller = false
            });
            s2.clues.Add(new JbClueDef { round = 1, place = "404画室", title = "被划破的习作与冰美式", detail = "画室角落垃圾桶里揉着一张被美工刀斜划开的炭笔习作，画纸边缘留着新鲜切口；画架旁摆着半杯已经化水的冰美式。", ownerHint = "许言", isSmokeBomb = true });
            s2.clues.Add(new JbClueDef { round = 1, place = "404画室", title = "滚烫暖气与储藏室挂牌", detail = "画室暖气片烫得吓人，空气里弥漫着刺鼻的松节油味，排气扇插头垂在地上；门后挂钩上少了一把贴着“四楼储藏室”标签的钥匙。", ownerHint = "陈默", unlocksPlace = "储藏室(私密)" });
            s2.clues.Add(new JbClueDef { round = 1, place = "门禁后台", title = "22:08 备用卡刷卡记录", detail = "404 电子门禁日志显示，22:08:14 曾使用编号 #02 的备用门禁卡从门外反锁；领用登记单压在助教办公桌的档案夹里。", ownerHint = "陈默", unlocksPlace = "助教办公桌(私密)" });
            s2.clues.Add(new JbClueDef { round = 1, place = "门禁后台", title = "异常经费单与模糊截帧", detail = "保卫处电脑旁夹着一张毕业展经费核销单，一笔三千元的颜料款收款人竟是策展社长私人账户；21:48 走廊监控因背光只拍到一闪而过的浅色衣角。", ownerHint = "阿哲", isSmokeBomb = true });
            s2.clues.Add(new JbClueDef { round = 2, place = "助教办公桌(私密)", title = "装裱好的金奖证书", detail = "抽屉底层压着一张海外赛事金奖证书与作品小样，画面构图与陆泽去年发在朋友圈的未公开毕设草稿几乎一模一样。", ownerHint = "陈默" });
            s2.clues.Add(new JbClueDef { round = 2, place = "助教办公桌(私密)", title = "缺少四粒的助眠药板", detail = "椅背上那件浅灰毛衣的侧袋里装有一板处方强效助眠药，铝箔已经撕开了四格，口袋边缘沾着明显的松节油气味。", ownerHint = "陈默" });
            s2.clues.Add(new JbClueDef { round = 2, place = "储藏室(私密)", title = "空松节油桶与灰毛衣纤维", detail = "储藏室角落藏着一只刚倒空的五升装松节油铁桶，桶口挂着几根浅灰色针织毛衣纤维，旁边还掉着苏禾拍下的推荐信照片。", ownerHint = "陈默" });
            s2.clues.Add(new JbClueDef { round = 2, place = "储藏室(私密)", title = "便利店购物小票", detail = "失物招领箱里夹着一张楼下便利店的打印小票，结账时间为 22:10，购买了一瓶矿泉水，背面写着苏禾的手机号。", ownerHint = "苏禾", isSmokeBomb = true });
            s2.quiz.Add(new JbQuizQ
            {
                question = "深夜画室只剩一盏台灯。如果必须挤出一种颜色代表你此刻的心跳，你会选：",
                options = new string[]
                {
                    "A. 沉到发黑的普鲁士蓝",
                    "B. 刺眼到像警告的朱砂红",
                    "C. 蒙了一层灰的雾银色",
                    "D. 看似干净却能盖住一切的钛白"
                }
            });
            s2.quiz.Add(new JbQuizQ
            {
                question = "窗外起风时，你更容易被哪种微小的声音勾住注意力？",
                options = new string[]
                {
                    "A. 炭笔划破画纸的那一声轻响",
                    "B. 走廊尽头门禁滴答落锁的回音",
                    "C. 楼下便利店自动门滑开的风铃",
                    "D. 暖气片深处咕噜作响的水流声"
                }
            });
            s2.quiz.Add(new JbQuizQ
            {
                question = "假如天亮前必须有一件东西永远留在昨晚，你宁愿留住：",
                options = new string[]
                {
                    "A. 一张没署名的完美草稿",
                    "B. 一段谁也没听见的真话",
                    "C. 一双还没沾上颜料的干净手",
                    "D. 一场体面却虚伪的掌声"
                }
            });
            jbBuiltinsCache.Add(s2);

            // 本 3：《温泉旅馆的第九声》
            JbScript s3 = new JbScript();
            s3.title = "温泉旅馆的第九声";
            s3.style = "雪夜山庄";
            s3.dmName = "赵警长";
            s3.dmPersona = "大雪封山被困旅馆的资深刑警，沉着粗犷中带着一丝敏锐，爱端着热茶慢悠悠拆穿时间差，语气像暴风雪山庄老电影里的警探。";
            s3.midEvent = "山谷外的暴风雪越刮越猛，旅馆老钟又低沉地敲了一声。赵警长合上勘查本，让老板交出后厨与客房总卡，示意众人移步搜查所有私密房间。";
            s3.intro = "大雪封山的温泉旅馆里，美食博主老K在露天私汤池边滑倒撞击后脑身亡。21:00 旅馆古钟敲响九声时，所有人都听见水声，但池边地面却被人刻意泼了洗洁精。";
            s3.truth = "真凶是【旅馆主厨·白岚】。老K掌握了白岚曾用过期食材导致食客中毒的旧黑料，威胁今晚不给封口费就发视频曝光。20:50 白岚借口送清酒将无色洗洁精倒在石阶上，并把蓝牙音箱藏在灌木丛定时 21:00 播放落水声制造不在场证明，自己 20:53 亲手推倒老K后迅速回到大厅与众人一起听九点钟声。";
            s3.roles.Add(new JbRoleDef
            {
                roleName = "旅馆主厨·白岚",
                publicBio = "温泉旅馆招牌主厨，21:00 准时在大厅给大家上甜品。",
                goals = "主线：死咬 21:00 在大厅的不在场证明，逃脱指认\n支线：绝不承认三年前的食材中毒丑闻",
                relations = "小川：老K的摄影师，长期被老板压榨，很有动机\n秦风：旅馆老板，刚和老K谈崩推广费\n南烟：住二楼的悬疑女作家，眼睛很毒，要小心她的目击视角",
                timeline = "20:50  借送清酒去私汤，在石阶泼洗洁精并把蓝牙音箱藏进灌木丛定时 21:00 放水声\n20:53  趁老K起身推倒他撞上石阶\n20:58  冲回厨房换衣服后准点端甜品回大厅和大家听九点钟声",
                secret = "你就是真凶！老K拿你三年前黑料勒索你。死咬 21:00 听见水声时你在大厅，把火引向和老K吵架的秦风或被压榨的小川。",
                isKiller = true
            });
            s3.roles.Add(new JbRoleDef
            {
                roleName = "探店搭档·小川",
                publicBio = "老K的摄影师，负责剪辑视频，平时总被老K压榨。",
                goals = "主线：找出害死老K的真凶\n支线：别提你 20:45 偷删了老K相机里的吐槽素材",
                relations = "白岚：旅馆主厨，20:55 看见他急匆匆回厨房，袖口有点潮（他说刚洗完碗）\n秦风：旅馆老板，平时挺客气\n南烟：爱在阳台吹风的女作家",
                timeline = "20:40  帮老K架好三脚架被骂走\n20:45  气不过偷删了老K相机里一段贬低旅馆的素材\n20:55  在拐角撞见白岚端空托盘回厨房，右袖有点潮，白岚随口说刚在后厨冲水\n21:00  在大厅听见九声钟响和后院水声",
                secret = "你不是凶手，但 20:45 偷删了老K相机素材怕被人怀疑灭口；白岚 20:55 湿袖子的说法总觉得有点怪。",
                isKiller = false
            });
            s3.roles.Add(new JbRoleDef
            {
                roleName = "旅馆老板·秦风",
                publicBio = "温泉旅馆老板，花了重金请老K来做宣传。",
                goals = "主线：洗清自己与老K吵架的嫌疑，抓出真凶\n支线：别提你为了藏员工吵架关了走廊监控",
                relations = "白岚：旅馆招牌主厨，21:00 准时来大厅端甜品\n小川：老K的小跟班，挺老实\n南烟：长住旅馆的熟客女作家",
                timeline = "20:30  和老K谈推广费谈崩大吵一架\n20:50~20:57  一直待在前台电脑前核对账单（有系统日志作证）\n21:00  和白岚、小川一起在大厅听见九声钟响与水声\n21:05  去后院查看发现尸体",
                secret = "你不是凶手，有 20:50~20:57 完整的前台电脑操作日志作不在场证明。",
                isKiller = false
            });
            s3.roles.Add(new JbRoleDef
            {
                roleName = "常客作家·南烟",
                publicBio = "长住旅馆写悬疑小说的女作家，观察力极强。",
                goals = "主线：拆穿 21:00 落水声的时间诡计，锁定真凶\n支线：别提你新书里把老K写成了反派",
                relations = "白岚：主厨，平时话不多，21:00 准时端甜品露面\n小川：老K的摄影师\n秦风：焦头烂额的旅馆老板",
                timeline = "20:48  在二楼阳台吹风，隔着厚重温泉雾气看见私汤石阶边有个穿浅色宽大衣服的人弯腰倒了什么（分不清是厨师服还是白色浴袍）\n20:54  听见后院一声闷响，比 21:00 钟声早了整整六分钟\n21:00  下楼到大厅和大家汇合",
                secret = "你不是凶手，手握『20:54 闷响早于九点水声』和『20:48 雾中浅色人影倒液体』两条线索，但没看清那人是谁，必须深挖才能拆穿时间诡计！",
                isKiller = false
            });
            s3.clues.Add(new JbClueDef { round = 1, place = "私汤现场", title = "反常湿滑的青石台阶", detail = "私汤池边的青石台阶滑得极不自然，指腹搓上去泛起一层透明滑腻感，在硫磺味里隐约透出一丝柑橘清香。", ownerHint = "白岚" });
            s3.clues.Add(new JbClueDef { round = 1, place = "私汤现场", title = "凝结血迹与后厨酒盅", detail = "21:05 发现老K时，池边石缝里的血迹边缘已经凝结发暗；池边木托盘底下压着一只印有“后厨专用”的金属酒盅。", ownerHint = "白岚", unlocksPlace = "后厨(私密)" });
            s3.clues.Add(new JbClueDef { round = 1, place = "大厅前台", title = "关闭的监控与系统日志", detail = "前台监控主机在 20:42 被老板账号手动关闭了走廊录像；但 20:50 至 20:57 期间电脑确实持续有秦风的账单录入操作。台面上放着老K房间的备用房卡。", ownerHint = "秦风", unlocksPlace = "老K房间(私密)", isSmokeBomb = true });
            s3.clues.Add(new JbClueDef { round = 1, place = "大厅前台", title = "撕毁的合同与小说大纲", detail = "前台废纸篓里团着一份被撕成两半的推广报价单，旁边落着一页手写小说大纲，把“毒舌美食博主”写成了在温泉池溺亡的反派。", ownerHint = "南烟", isSmokeBomb = true });
            s3.clues.Add(new JbClueDef { round = 2, place = "后厨(私密)", title = "沾雪洗洁精与湿透袖口", detail = "后厨水池旁那瓶柠檬味无色洗洁精少了半瓶，瓶底沾着室外雪碴；更衣篮里一件刚换下的白色厨师服右袖湿了一大片，袖口结着淡黄色硫磺结晶。", ownerHint = "白岚" });
            s3.clues.Add(new JbClueDef { round = 2, place = "后厨(私密)", title = "蓝牙音箱配对与落水录音", detail = "后厨储物柜里有一根沾着松针碎屑的黑色充电线，配对贴纸指向一台防水蓝牙音箱；顺着线在私汤积雪灌木丛里搜出了这台音箱，播放记录停在 21:00:02『重物落水声.mp3』。", ownerHint = "白岚" });
            s3.clues.Add(new JbClueDef { round = 2, place = "老K房间(私密)", title = "未发送的定时草稿", detail = "老K手机草稿箱里躺着一条收件人为白岚的消息：『三年前那份医院检验单在我手里，今晚十点前给答复』。", ownerHint = "白岚" });
            s3.clues.Add(new JbClueDef { round = 2, place = "老K房间(私密)", title = "相机回收站记录", detail = "相机回收站里有一段 20:45 删除的旅馆差评素材，操作痕迹指向摄影师小川，画面里只有空荡荡的走廊。", ownerHint = "小川", isSmokeBomb = true });
            s3.quiz.Add(new JbQuizQ
            {
                question = "大雪封山。如果今晚的雪会悄悄掩盖掉一样痕迹，你希望它盖住：",
                options = new string[]
                {
                    "A. 雪地里一串急匆匆的脚印",
                    "B. 池边一朵刚落下的山茶花",
                    "C. 灌木丛里一闪而过的微光",
                    "D. 门廊下未寄出的旧明信片"
                }
            });
            s3.quiz.Add(new JbQuizQ
            {
                question = "泡在热气蒸腾的雾里，你更喜欢听见哪种声音？",
                options = new string[]
                {
                    "A. 古钟沉闷悠长的第九声回响",
                    "B. 檐角冰棱啪嗒折断的脆响",
                    "C. 远处松林被风吹过的沙沙声",
                    "D. 什么都不要，只要彻底的寂静"
                }
            });
            s3.quiz.Add(new JbQuizQ
            {
                question = "如果每个人心里都暗暗养着一样生灵，你觉得自己心里住着：",
                options = new string[]
                {
                    "A. 一只从不轻易亮出爪子的黑猫",
                    "B. 一株在冰面下悄悄发芽的苔藓",
                    "C. 一尾只在深水区游动的冷鱼",
                    "D. 一只总在黎明前惊醒的夜枭"
                }
            });
            jbBuiltinsCache.Add(s3);

            return jbBuiltinsCache;
        }

        // ================= 外置剧本库加载（ParaAIChat.data/scripts/*.json） =================
        private static string JbScriptDir()
        {
            return Path.Combine(Path.Combine(BepInEx.Paths.PluginPath, "ParaAIChat.data"), "scripts");
        }

        private void JbEnsureSampleFile(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string readme = Path.Combine(dir, "剧本格式说明.txt");
                if (!File.Exists(readme))
                {
                    string demo =
                        "# 把自建 4 人剧本保存为 .json 放进这个 scripts 文件夹，点「刷新剧本」即可开本！\r\n"
                        + "# JSON 格式示例：\r\n"
                        + "{\r\n"
                        + "  \"title\": \"剧本名\",\r\n"
                        + "  \"style\": \"悬疑推理\",\r\n"
                        + "  \"intro\": \"公共案情背景（所有玩家可见）\",\r\n"
                        + "  \"truth\": \"完整真相与作案手法复盘\",\r\n"
                        + "  \"roles\": [\r\n"
                        + "    {\"roleName\":\"角色1\",\"publicBio\":\"公开身份\",\"timeline\":\"个人时间线\",\"secret\":\"私密秘密\",\"isKiller\":true},\r\n"
                        + "    {\"roleName\":\"角色2\",\"publicBio\":\"...\",\"timeline\":\"...\",\"secret\":\"...\",\"isKiller\":false},\r\n"
                        + "    {\"roleName\":\"角色3\",\"publicBio\":\"...\",\"timeline\":\"...\",\"secret\":\"...\",\"isKiller\":false},\r\n"
                        + "    {\"roleName\":\"角色4\",\"publicBio\":\"...\",\"timeline\":\"...\",\"secret\":\"...\",\"isKiller\":false}\r\n"
                        + "  ],\r\n"
                        + "  \"clues\": [\r\n"
                        + "    {\"place\":\"现场\",\"title\":\"证物名\",\"detail\":\"证物详情\"}\r\n"
                        + "  ]\r\n"
                        + "}\r\n";
                    File.WriteAllText(readme, demo, Encoding.UTF8);
                }
            }
            catch { }
        }

        private static JbScript JbParseScriptJson(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            int lb = raw.IndexOf('{');
            int rb = raw.LastIndexOf('}');
            if (lb < 0 || rb <= lb) return null;
            JObject jo = JObject.Parse(raw.Substring(lb, rb - lb + 1));
            JbScript sc = new JbScript();
            sc.title = jo["title"] != null ? ((string)jo["title"]).Trim() : "原创微本";
            sc.style = jo["style"] != null ? ((string)jo["style"]).Trim() : "悬疑推理";
            sc.dmName = jo["dmName"] != null ? ((string)jo["dmName"]).Trim() : "主理警探";
            if (string.IsNullOrEmpty(sc.dmName)) sc.dmName = "主理警探";
            sc.dmPersona = jo["dmPersona"] != null ? ((string)jo["dmPersona"]).Trim() : "";
            sc.midEvent = jo["midEvent"] != null ? ((string)jo["midEvent"]).Trim() : "";
            sc.intro = jo["intro"] != null ? ((string)jo["intro"]).Trim() : "";
            sc.truth = jo["truth"] != null ? ((string)jo["truth"]).Trim() : "";
            JArray rArr = jo["roles"] as JArray;
            if (rArr != null)
            {
                for (int i = 0; i < rArr.Count; i++)
                {
                    JToken rt = rArr[i];
                    JbRoleDef rd = new JbRoleDef();
                    rd.roleName = rt["roleName"] != null ? ((string)rt["roleName"]).Trim() : ("嫌疑人" + (i + 1));
                    rd.publicBio = rt["publicBio"] != null ? ((string)rt["publicBio"]).Trim() : "";
                    rd.goals = rt["goals"] != null ? ((string)rt["goals"]).Trim() : "";
                    rd.relations = rt["relations"] != null ? ((string)rt["relations"]).Trim() : "";
                    rd.timeline = rt["timeline"] != null ? ((string)rt["timeline"]).Trim() : "";
                    rd.secret = rt["secret"] != null ? ((string)rt["secret"]).Trim() : "";
                    rd.isKiller = rt["isKiller"] != null && (bool)rt["isKiller"];
                    sc.roles.Add(rd);
                }
            }
            JArray cArr = jo["clues"] as JArray;
            if (cArr != null)
            {
                for (int i = 0; i < cArr.Count; i++)
                {
                    JToken ct = cArr[i];
                    JbClueDef cd = new JbClueDef();
                    cd.round = (ct["round"] != null && (int)ct["round"] == 2) ? 2 : 1;
                    cd.place = ct["place"] != null ? ((string)ct["place"]).Trim() : "现场";
                    cd.title = ct["title"] != null ? ((string)ct["title"]).Trim() : ("线索" + (i + 1));
                    cd.detail = ct["detail"] != null ? ((string)ct["detail"]).Trim() : "";
                    cd.ownerHint = ct["ownerHint"] != null ? ((string)ct["ownerHint"]).Trim() : "";
                    cd.unlocksPlace = ct["unlocksPlace"] != null ? ((string)ct["unlocksPlace"]).Trim() : "";
                    cd.isSmokeBomb = ct["isSmokeBomb"] != null && (bool)ct["isSmokeBomb"];
                    cd.found = false;
                    if (cd.detail.Length > 0) sc.clues.Add(cd);
                }
            }
            JArray qArr = jo["quiz"] as JArray;
            if (qArr != null)
            {
                for (int i = 0; i < qArr.Count; i++)
                {
                    JToken qt = qArr[i];
                    string qText = qt["question"] != null ? ((string)qt["question"]).Trim() : "";
                    JArray oArr = qt["options"] as JArray;
                    if (qText.Length > 0 && oArr != null && oArr.Count >= 2)
                    {
                        List<string> opts = new List<string>();
                        for (int k = 0; k < oArr.Count; k++)
                        {
                            string o = oArr[k] != null ? ((string)oArr[k]).Trim() : "";
                            if (o.Length > 0) opts.Add(o);
                        }
                        if (opts.Count >= 2)
                            sc.quiz.Add(new JbQuizQ { question = qText, options = opts.ToArray() });
                    }
                }
            }
            if (sc.intro.Length < 10 || sc.roles.Count < 4 || sc.clues.Count < 2) return null;
            return sc;
        }

        private void JbLoadCustomScripts(bool force)
        {
            if (jbCustomLoaded && !force) return;
            jbCustomLoaded = true;
            jbCustomScripts.Clear();
            try
            {
                string dir = JbScriptDir();
                JbEnsureSampleFile(dir);
                string[] files = Directory.GetFiles(dir, "*.json", SearchOption.TopDirectoryOnly);
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < files.Length; i++)
                {
                    try
                    {
                        JbScript sc = JbParseScriptJson(File.ReadAllText(files[i], Encoding.UTF8));
                        if (sc != null) jbCustomScripts.Add(sc);
                    }
                    catch { }
                }
            }
            catch { }
        }

        private static JbScript JbCloneScript(JbScript src)
        {
            JbScript dst = new JbScript();
            dst.title = src.title;
            dst.style = src.style;
            dst.dmName = string.IsNullOrEmpty(src.dmName) ? "主理警探" : src.dmName;
            dst.dmPersona = src.dmPersona ?? "";
            dst.midEvent = src.midEvent ?? "";
            dst.intro = src.intro;
            dst.truth = src.truth;
            for (int i = 0; i < src.roles.Count; i++)
            {
                JbRoleDef r = src.roles[i];
                dst.roles.Add(new JbRoleDef
                {
                    roleName = r.roleName,
                    publicBio = r.publicBio,
                    goals = r.goals,
                    relations = r.relations,
                    timeline = r.timeline,
                    secret = r.secret,
                    isKiller = r.isKiller
                });
            }
            for (int i = 0; i < src.clues.Count; i++)
            {
                JbClueDef c = src.clues[i];
                dst.clues.Add(new JbClueDef
                {
                    round = c.round,
                    place = c.place,
                    title = c.title,
                    detail = c.detail,
                    ownerHint = c.ownerHint,
                    unlocksPlace = c.unlocksPlace ?? "",
                    isSmokeBomb = c.isSmokeBomb,
                    found = false,
                    hidden = false,
                    hiddenByMe = false
                });
            }
            for (int i = 0; i < src.quiz.Count; i++)
            {
                JbQuizQ q = src.quiz[i];
                string[] cp = new string[q.options != null ? q.options.Length : 0];
                if (q.options != null) Array.Copy(q.options, cp, q.options.Length);
                dst.quiz.Add(new JbQuizQ { question = q.question, options = cp });
            }
            return dst;
        }

        private static List<JbQuizQ> JbGetScriptQuiz(JbScript sc)
        {
            if (sc != null && sc.quiz.Count >= 2) return sc.quiz;
            // 外置剧本或 AI 现编新本若未自带心测题，自动使用抽象诗意风悬疑心测题库
            List<JbQuizQ> fb = new List<JbQuizQ>();
            fb.Add(new JbQuizQ
            {
                question = "假如黄昏时分必须从院子里带走一样东西放进衣袋，你会选：",
                options = new string[]
                {
                    "A. 一根刚落下的黑鸟羽毛",
                    "B. 一朵快要枯萎的干花",
                    "C. 一截带着露水的青草",
                    "D. 一颗被摩挲得温热的石子"
                }
            });
            fb.Add(new JbQuizQ
            {
                question = "梦里有人递给你一面旧镜子，你低头看进去，镜面最先浮现的是：",
                options = new string[]
                {
                    "A. 一团怎么也散不开的浓雾",
                    "B. 一截烧到一半的信纸灰烬",
                    "C. 一扇被人虚掩着的旧木窗",
                    "D. 一滴缓缓晕开的深色墨水"
                }
            });
            fb.Add(new JbQuizQ
            {
                question = "午夜钟响时，若有一盏灯只能照亮一个角落，你希望它照向：",
                options = new string[]
                {
                    "A. 自己脚下尚未迈出的那一步",
                    "B. 身旁那张看不清表情的侧脸",
                    "C. 走廊尽头那把反锁的铜锁",
                    "D. 谁也够不着的漆黑天花板"
                }
            });
            return fb;
        }

        // ================= 开本与状态管理 =================
        private void OpenJubenshaGame()
        {
            if (members.Count == 0) Refresh();
            JbLoadCustomScripts(false);
            jbErr = "";
            if (jbStage == 0 && jbSelectedKeys.Count == 0)
            {
                List<AssetCharacter> allPool = GameAllCitizensPool();
                int picked = 0;
                for (int i = 0; i < allPool.Count && picked < 3; i++)
                {
                    AssetCharacter c = allPool[i];
                    if (c == null || IsBoundSelf(c)) continue;
                    jbSelectedKeys.Add(FileKeyOf(c));
                    picked++;
                }
            }
            page = 34;
        }

        private void JbResetToLobby()
        {
            jbGameGen++;
            jbStage = 0;
            jbWaitingRead = false;
            jbModal = 0;
            jbSearchRound = 1;
            jbUnlockedPlaces.Clear();
            jbEmptyCheckedPlaces.Clear();
            jbTurnsSinceDm = 0;
            jbPendingClue = null;
            jbQuizStep = 0;
            jbQuizAssigned = false;
            jbQuizCustomInput = "";
            jbMyQuizAnswers.Clear();
            jbQuizPickedCitizens.Clear();
            jbBusy = false;
            jbBusyLabel = "";
            jbCompressing = false;
            jbResetConfirmUntil = 0f;
            jbCur = null;
            jbPlayers.Clear();
            jbLogs.Clear();
            jbMemorySummary = "";
            jbCompressedCount = 0;
            jbInput = "";
            jbErr = "";
            jbAfterTalkDone = false;
            jbMemoBusy = false;
            jbMemoSaved = false;
        }

        private void JbAddDmLog(string tag, string text)
        {
            JbLog l = new JbLog();
            l.isSystem = false;
            l.isDm = true;
            l.speaker = (jbCur != null && !string.IsNullOrEmpty(jbCur.dmName)) ? ("DM · " + jbCur.dmName) : "DM 主持人";
            l.tag = tag;
            l.text = text;
            jbLogs.Add(l);
            jbScrollBottom = true;
        }

        private void JbAddLog(bool isSys, bool isClue, JbPlayer p, string tag, string text)
        {
            JbLog l = new JbLog();
            l.isSystem = isSys;
            l.isClue = isClue;
            l.isMe = p != null && p.isMe;
            l.ch = p != null ? p.ch : null;
            l.speaker = p != null ? p.name : "";
            l.tag = tag;
            l.text = text;
            jbLogs.Add(l);
            jbScrollBottom = true;
        }

        private JbPlayer JbMe()
        {
            for (int i = 0; i < jbPlayers.Count; i++) if (jbPlayers[i].isMe) return jbPlayers[i];
            return null;
        }

        private void JbStartWithScript(JbScript rawScript)
        {
            jbErr = "";
            if (rawScript == null || rawScript.roles.Count < 4) { jbErr = "剧本角色数不足 4 人"; return; }

            List<AssetCharacter> allPool = GameAllCitizensPool();
            List<AssetCharacter> picked = new List<AssetCharacter>();
            for (int i = 0; i < allPool.Count; i++)
            {
                AssetCharacter c = allPool[i];
                if (c != null && !IsBoundSelf(c) && jbSelectedKeys.Contains(FileKeyOf(c)))
                    picked.Add(c);
            }
            if (picked.Count != 3)
            {
                jbErr = "4 人推理本请正好勾选 3 位市民一起玩（目前选了 " + picked.Count + " 位）";
                return;
            }
            if (cfgKey == null || string.IsNullOrEmpty(cfgKey.Value) || cfgKey.Value.Trim().Length == 0)
            {
                jbErr = "请先在 设置 → AI 对话 填好 API Key";
                return;
            }

            int bet = UcBetOpts[Mathf.Clamp(jbBetIdx, 0, UcBetOpts.Length - 1)];
            if (bet > 0)
            {
                string wErr;
                if (!WalletApplyDelta(-bet, "剧本杀", "入场奖池", out wErr))
                {
                    jbErr = wErr;
                    return;
                }
            }

            jbGameGen++;
            jbCur = JbCloneScript(rawScript);
            jbPlayers.Clear();
            jbLogs.Clear();
            jbMyBet = bet;
            jbPrizePool = bet * 4;
            jbApLeft = 4; // 玩家每局拥有 4 点个人搜证点（另外 AI 市民也会轮流去搜证！）
            jbSearchRound = 1;
            jbUnlockedPlaces.Clear();
            jbEmptyCheckedPlaces.Clear();
            jbTurnsSinceDm = 0;
            jbPendingClue = null;
            jbOocCooldown = 1;
            jbOocMode = false;
            jbMemorySummary = "";
            jbCompressedCount = 0;
            jbCompressing = false;
            jbBusy = false;
            jbBusyLabel = "";
            jbModal = 0;
            jbInput = "";
            jbAfterTalkDone = false;
            jbMemoBusy = false;
            jbMemoSaved = false;
            jbResetConfirmUntil = 0f;
            jbQuizStep = 0;
            jbQuizAssigned = false;
            jbQuizCustomInput = "";
            jbMyQuizAnswers.Clear();
            jbQuizPickedCitizens.Clear();

            if (jbUseQuiz)
            {
                // 1v1 私密心测分角：先进入你与 DM 的独立小黑屋答题，再由 AI 市民后台各自答题并由 DM 暗箱分角！
                for (int i = 0; i < picked.Count; i++) jbQuizPickedCitizens.Add(picked[i]);
                jbStage = 5;
                jbQuizScroll = Vector2.zero;
                return;
            }

            JbAssignRolesRandomAndEnter(picked);
        }

        private void JbAssignRolesRandomAndEnter(List<AssetCharacter> picked)
        {
            if (jbCur == null || picked == null || picked.Count < 3) return;
            jbPlayers.Clear();
            List<JbRoleDef> rPool = new List<JbRoleDef>(jbCur.roles);
            for (int i = rPool.Count - 1; i > 0; i--)
            {
                int j = UnityEngine.Random.Range(0, i + 1);
                JbRoleDef tmp = rPool[i]; rPool[i] = rPool[j]; rPool[j] = tmp;
            }
            for (int i = 0; i < 3; i++)
            {
                JbPlayer np = new JbPlayer();
                np.isMe = false;
                np.ch = picked[i];
                np.name = NameOf(picked[i]);
                np.role = rPool[i + 1];
                jbPlayers.Add(np);
            }
            JbPlayer me = new JbPlayer();
            me.isMe = true;
            me.name = MeName;
            me.role = rPool[0];
            jbPlayers.Add(me);
            JbEnterTableAfterAssign();
        }

        private void JbEnterTableAfterAssign()
        {
            if (jbCur == null || jbPlayers.Count < 4) return;
            jbLogs.Clear();
            StringBuilder cast = new StringBuilder();
            for (int i = 0; i < jbPlayers.Count; i++)
            {
                if (i > 0) cast.Append(" · ");
                cast.Append(jbPlayers[i].name).Append(" 演【").Append(jbPlayers[i].role.roleName).Append("】");
            }
            JbAddLog(true, false, null, "",
                "《" + jbCur.title + "》（" + jbCur.style + "）正式开本 · " + cast.ToString());
            // 公屏绝不泄露任何人的心测答案或分角判词，只克制公布名单与开场案情
            JbAddDmLog("开场白",
                "各位好，我是负责今晚案件的【" + jbCur.dmName + "】。\n" + jbCur.intro
                + "\n眼下凶手就在你们四人之中。请先点下方「先看我的剧本」读完你的角色时间线与秘密，读完点「读完了 · 开始介绍」，我会先请【"
                + jbPlayers[0].role.roleName + "】交代今晚的行踪！");

            jbStage = 1;
            jbWaitingRead = true;
            jbTurnIdx = 0;
        }

        private void JbSubmitMyQuizAnswer(string ans)
        {
            if (jbStage != 5 || jbBusy || jbQuizAssigned || jbCur == null) return;
            string clean = (ans ?? "").Trim();
            if (clean.Length == 0) return;
            List<JbQuizQ> qs = JbGetScriptQuiz(jbCur);
            if (jbQuizStep >= qs.Count) return;

            jbMyQuizAnswers.Add("Q" + (jbQuizStep + 1) + "：" + clean);
            jbQuizCustomInput = "";
            jbQuizStep++;
            jbQuizScroll = Vector2.zero;
            if (jbQuizStep >= qs.Count)
                StartCoroutine(JbRunPrivateQuizAssignCo(jbGameGen));
        }

        // 后台私密心测分角：3 位 AI 市民各自独立用本人性格答卷 -> DM 综合 4 份私密答卷做 4 对 4 匹配 + 写专属私密判词（零剧透）
        private IEnumerator JbRunPrivateQuizAssignCo(int gen)
        {
            if (jbCur == null || jbQuizPickedCitizens.Count < 3) yield break;
            jbBusy = true;
            jbErr = "";
            List<JbQuizQ> qs = JbGetScriptQuiz(jbCur);

            StringBuilder qBlock = new StringBuilder();
            for (int i = 0; i < qs.Count; i++)
            {
                qBlock.Append("第 ").Append(i + 1).Append(" 题：").Append(qs[i].question).Append('\n');
                for (int o = 0; o < qs[i].options.Length; o++)
                    qBlock.Append("  ").Append(qs[i].options[o]).Append('\n');
            }
            string qText = qBlock.ToString();

            // 1) 三位市民各自在小黑屋独立作答（严格信息隔离，彼此不可见）
            string[] aiAnswers = new string[3];
            for (int i = 0; i < 3; i++)
            {
                AssetCharacter c = jbQuizPickedCitizens[i];
                string cName = NameOf(c);
                jbBusyLabel = cName + " 正在小黑屋做心测 (" + (i + 1) + "/3)";
                string sys = BuildPersonaSystem(c, "心理测试 性格 剧本杀 桌游");
                List<LlmTurn> turns = new List<LlmTurn>();
                LlmTurn u = new LlmTurn();
                u.role = "user";
                u.text = "你们几个朋友马上要玩剧本杀《" + jbCur.title + "》，开本前 DM 单独把你叫进小黑屋做 3 道私密心测来决定给你分哪个角色。\n"
                    + "请完全按照你（" + cName + "）自己真实的性格与直觉作答，每题选一个最像你会做的选项，并用半句口语说明理由（共 3 行，格式如 `Q1：选A，因为……`），绝不写多余废话：\n"
                    + qText;
                turns.Add(u);

                string rep = null;
                yield return JbCallWithRetry(sys, turns, gen, delegate (string r) { rep = r; });
                if (gen != jbGameGen) yield break;
                aiAnswers[i] = !string.IsNullOrEmpty(rep) ? WxCleanEmoji(rep.Trim()) : "Q1：选A\nQ2：选B\nQ3：选A";
            }

            // 2) DM 统筹 4 份私密答卷做 4 对 4 不重复分角，并给每人写一句仅本人可见的私密判词
            jbBusyLabel = jbCur.dmName + " 正在核对全员答卷并私密分角";
            string myAnsText = string.Join("\n", jbMyQuizAnswers.ToArray());
            string dmPersona = !string.IsNullOrEmpty(jbCur.dmPersona) ? jbCur.dmPersona : "沉稳考究、洞察人心的剧本杀 DM";
            string dmSys = "你是剧本杀《" + jbCur.title + "》（" + jbCur.style + "）的 DM【" + jbCur.dmName + "】。\n"
                + "人设口吻：" + dmPersona + "\n"
                + "任务：根据 4 位玩家各自在私密小黑屋里做的心测答卷，将 4 个剧本角色（编号 0~3）一一不重复地分配给 4 位玩家（编号 0~3），并为每人写一句**仅私下递本时对该人说**的分角判词（22~48字，贴合你的人设，点出此人性格与角色气质的契合点）。\n"
                + "绝对铁律：\n"
                + "1) **严禁在判词中暗示、剧透或影射谁是真凶/谁是好人**！只谈性格、处事气质与角色表层魅力；\n"
                + "2) 4 个 playerIdx (0,1,2,3) 与 4 个 roleIdx (0,1,2,3) 必须严格一一对应，绝不重复；\n"
                + "3) 只输出一个合法 JSON 对象，不要 markdown 代码块：\n"
                + "{\"assignments\":[{\"playerIdx\":0,\"roleIdx\":2,\"reason\":\"私密判词\"},{\"playerIdx\":1,\"roleIdx\":0,\"reason\":\"...\"},{\"playerIdx\":2,\"roleIdx\":3,\"reason\":\"...\"},{\"playerIdx\":3,\"roleIdx\":1,\"reason\":\"...\"}]}";

            StringBuilder dmUsr = new StringBuilder();
            dmUsr.Append("【4 个待分配角色（仅公开气质与主线，严禁剧透真凶）】\n");
            for (int r = 0; r < 4; r++)
                dmUsr.Append("roleIdx=").Append(r).Append("：【").Append(jbCur.roles[r].roleName)
                     .Append("】").Append(jbCur.roles[r].publicBio).Append('\n');
            dmUsr.Append("\n【4 位玩家的私密心测答卷】\n");
            for (int i = 0; i < 3; i++)
                dmUsr.Append("playerIdx=").Append(i).Append("（").Append(NameOf(jbQuizPickedCitizens[i])).Append("）：\n")
                     .Append(aiAnswers[i]).Append("\n\n");
            dmUsr.Append("playerIdx=3（").Append(MeName).Append("）：\n").Append(myAnsText).Append("\n");

            List<LlmTurn> dmTurns = new List<LlmTurn>();
            LlmTurn du = new LlmTurn();
            du.role = "user";
            du.text = dmUsr.ToString();
            dmTurns.Add(du);

            string dmReply = null;
            yield return JbCallWithRetry(dmSys, dmTurns, gen, delegate (string r) { dmReply = r; });
            if (gen != jbGameGen) yield break;

            // 健壮解析 4 对 4 映射（防 LLM 缺项/重复）
            int[] assignedRole = new int[] { -1, -1, -1, -1 };
            string[] reasons = new string[] { "", "", "", "" };
            bool[] roleUsed = new bool[4];
            try
            {
                if (!string.IsNullOrEmpty(dmReply))
                {
                    int lb = dmReply.IndexOf('{');
                    int rb = dmReply.LastIndexOf('}');
                    if (lb >= 0 && rb > lb)
                    {
                        JObject jo = JObject.Parse(dmReply.Substring(lb, rb - lb + 1));
                        JArray arr = jo["assignments"] as JArray;
                        if (arr != null)
                        {
                            for (int i = 0; i < arr.Count; i++)
                            {
                                int pi = arr[i]["playerIdx"] != null ? (int)arr[i]["playerIdx"] : -1;
                                int ri = arr[i]["roleIdx"] != null ? (int)arr[i]["roleIdx"] : -1;
                                string rs = arr[i]["reason"] != null ? ((string)arr[i]["reason"]).Trim() : "";
                                if (pi >= 0 && pi < 4 && ri >= 0 && ri < 4 && assignedRole[pi] < 0 && !roleUsed[ri])
                                {
                                    assignedRole[pi] = ri;
                                    roleUsed[ri] = true;
                                    reasons[pi] = WxCleanEmoji(rs);
                                }
                            }
                        }
                    }
                }
            }
            catch { }

            // 兜底补齐任何未分配的槽位
            for (int p = 0; p < 4; p++)
            {
                if (assignedRole[p] < 0)
                {
                    for (int r = 0; r < 4; r++)
                    {
                        if (!roleUsed[r]) { assignedRole[p] = r; roleUsed[r] = true; break; }
                    }
                }
                if (string.IsNullOrEmpty(reasons[p]))
                    reasons[p] = "方才那几道题答得很有分寸，这本【" + jbCur.roles[assignedRole[p]].roleName + "】的气质与你再契合不过。";
            }

            // 组装 4 位玩家（前 3 位为 AI 市民，第 4 位为玩家，与开本顺序一致）
            jbPlayers.Clear();
            for (int i = 0; i < 3; i++)
            {
                JbPlayer np = new JbPlayer();
                np.isMe = false;
                np.ch = jbQuizPickedCitizens[i];
                np.name = NameOf(jbQuizPickedCitizens[i]);
                np.role = jbCur.roles[assignedRole[i]];
                np.quizAnswers = aiAnswers[i];
                np.dmReason = reasons[i];
                jbPlayers.Add(np);
            }
            JbPlayer me = new JbPlayer();
            me.isMe = true;
            me.name = MeName;
            me.role = jbCur.roles[assignedRole[3]];
            me.quizAnswers = myAnsText;
            me.dmReason = reasons[3];
            jbPlayers.Add(me);

            jbBusy = false;
            jbBusyLabel = "";
            jbQuizAssigned = true;
            jbQuizScroll = Vector2.zero;
        }

        // AI 现场现编一部 4 人微本（支持自选题材，自动保存到 scripts/*.json 供日后重玩！）
        private string JbSaveGeneratedScriptJson(JbScript sc, string rawReply)
        {
            try
            {
                string dir = JbScriptDir();
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                int lb = rawReply != null ? rawReply.IndexOf('{') : -1;
                int rb = rawReply != null ? rawReply.LastIndexOf('}') : -1;
                if (lb < 0 || rb <= lb) return "";
                string pretty = JObject.Parse(rawReply.Substring(lb, rb - lb + 1)).ToString(Newtonsoft.Json.Formatting.Indented);
                StringBuilder safe = new StringBuilder();
                string title = string.IsNullOrEmpty(sc.title) ? "AI微本" : sc.title;
                for (int i = 0; i < title.Length; i++)
                {
                    char c = title[i];
                    if (char.IsLetterOrDigit(c) || c == '_' || c == '-') safe.Append(c);
                }
                string fn = (safe.Length > 0 ? safe.ToString() : "AI微本") + "_" + DateTime.Now.ToString("MMdd_HHmm") + ".json";
                string full = Path.Combine(dir, fn);
                File.WriteAllText(full, pretty, Encoding.UTF8);
                return fn;
            }
            catch { return ""; }
        }

        private IEnumerator JbGenerateScriptCo(int gen)
        {
            if (cfgKey == null || string.IsNullOrEmpty(cfgKey.Value) || cfgKey.Value.Trim().Length == 0)
            {
                jbErr = "请先在 设置 → AI 对话 填好 API Key";
                yield break;
            }
            jbBusy = true;
            string theme = (jbGenTheme ?? "").Trim();
            jbBusyLabel = string.IsNullOrEmpty(theme) ? "正在现编 4 人推理本" : ("正在创作《" + WxClip(theme, 8) + "》");
            jbErr = "";

            string sys = "你是资深本格推理剧本杀主编，擅长设计致死因果严密、时间线闭环、充满反转波折、绝不一眼穿帮的 4 人迷你本。";

            // 第一步（两步式剧本工坊）：先构思诡计大纲、3 个无辜者烟雾弹、模糊目击细节，并做逻辑自检堵死“第一轮秒破”漏洞！
            jbBusyLabel = string.IsNullOrEmpty(theme) ? "工坊 1/2：构思诡计大纲与逻辑自检" : ("工坊 1/2：构思《" + WxClip(theme, 6) + "》大纲");
            List<LlmTurn> s1Turns = new List<LlmTurn>();
            LlmTurn u1 = new LlmTurn();
            u1.role = "user";
            u1.text = "请先为一部 4 人本格推理剧本杀设计【大纲与逻辑自检稿】（不需要 JSON，300~450 字精炼要点即可）。"
                + (string.IsNullOrEmpty(theme) ? "" : ("\n题材/风格：「" + theme + "」。")) + "\n"
                + "必须包含并完成自检：\n"
                + "1) 死者、死亡时间与核心致死诡计（需有时间差或密室/不在场证明设计）；\n"
                + "2) 4 名角色（1 真凶 + 3 无辜）的动机、重叠时间线与各自见不得人的支线黑料；\n"
                + "3) **防秒破自检（关键）**：严禁让任何无辜者开局目击“真凶本人实施作案手法”！目击证言必须模糊（如昏暗背影、雾中轮廓、两人衣着相近），且一搜 4 条线索严禁放出核心致死铁证，必须靠 2 条钥匙线索解锁二搜私密区后才能锁死真凶；\n"
                + "4) 设计 1 位贴合年代的 DM 人设、1 个中场突发解锁事件，以及 3 道抽象诗意风的 1v1 心测意象题方向。";
            s1Turns.Add(u1);

            string outline = null;
            yield return GameLlmCall(sys, s1Turns, delegate (string r) { outline = r; }, delegate (string e) { });
            if (gen != jbGameGen) yield break;

            // 第二步：将审核通过的大纲精修为严格 JSON（含 dmPersona、midEvent、unlocksPlace、isSmokeBomb 与 3 道抽象诗意心测题）
            jbBusyLabel = string.IsNullOrEmpty(theme) ? "工坊 2/2：精修完整剧本与心测题" : ("工坊 2/2：精修《" + WxClip(theme, 6) + "》终稿");
            List<LlmTurn> turns = new List<LlmTurn>();
            LlmTurn u = new LlmTurn();
            u.role = "user";
            u.text = (string.IsNullOrEmpty(outline)
                    ? ("请原创一部高质量 4 人本格推理剧本杀微本。" + (string.IsNullOrEmpty(theme) ? "" : ("\n指定题材 / 风格要求：「" + theme + "」。")))
                    : ("请严格基于以下已通过逻辑自检的大纲，精修并输出最终完整剧本 JSON：\n" + outline)) + "\n\n"
                + "硬性要求：\n"
                + "1) 设 1 位贴合题材年代的剧中 DM：`dmName`、`dmPersona`（30~50字，明确说话口吻与性格）、`midEvent`（40~70字，一搜结束时推动解锁剩余私密房间的突发剧情事件）；\n"
                + "2) 4 个角色里恰好 1 位 isKiller=true，另外 3 位无辜但各有支线黑料；严禁任何角色开局目击“真凶本人作案”；每人都有 `goals`(主线与支线)、`relations`(对另外3人的看法)、`timeline`(3~4条带精确时间点的行踪)、`secret`；\n"
                + "3) 给出 8 条线索（`clues`）：4 条 `round: 1`（一搜公共现场，分 2 个地点）、4 条 `round: 2`（二搜私密房间，分 2 个带`(私密)`后缀的地点）；\n"
                + "4) **证物防剧透与烟雾弹分层**：`round: 1` 严禁放真凶核心作案手法铁证，至少 2 条指向无辜者支线黑料的烟雾弹（`isSmokeBomb: true`），恰好 2 条分别带 `unlocksPlace`（值必须与二搜某个 `place` 完全一致）的钥匙线索；`round: 2` 才放锁死真凶的硬核铁证；`detail` 必须是纯客观物理描写，绝不带括号剧透；\n"
                + "5) 附上 3 道抽象诗意风 1v1 心测意象题（`quiz`，如雨/鸟/花/镜/颜色/声音等隐喻，每题 4 个简短选项 A/B/C/D，绝不写露骨道德情景题）；\n"
                + "6) 严格只输出一个合法 JSON 对象，不要 markdown 代码块外壳：\n"
                + "{\"title\":\"剧本名\",\"style\":\"题材标签(4字)\",\"dmName\":\"DM名\",\"dmPersona\":\"DM性格与口吻\",\"midEvent\":\"中场解锁事件\",\"intro\":\"公共案情(60~100字)\",\"truth\":\"完整真相与手法复盘(100~180字，可用 **加粗** 标出关键点)\","
                + "\"roles\":[{\"roleName\":\"职业·名字\",\"publicBio\":\"公开身份\",\"goals\":\"主线：...\\n支线：...\",\"relations\":\"角色A：...\\n角色B：...\",\"timeline\":\"20:00  ...\\n20:30  ...\",\"secret\":\"私密秘密\",\"isKiller\":true},...共4人],"
                + "\"clues\":[{\"round\":1,\"place\":\"公共现场\",\"title\":\"证物名\",\"detail\":\"纯客观物理描写\",\"ownerHint\":\"角色短名\",\"unlocksPlace\":\"若能解锁二搜房间填完整房间名否则留空\",\"isSmokeBomb\":false},...共8条],"
                + "\"quiz\":[{\"question\":\"抽象诗意意象题\",\"options\":[\"A. ...\",\"B. ...\",\"C. ...\",\"D. ...\"]},...共3题]}";
            turns.Add(u);

            string reply = null, err = null;
            yield return GameLlmCall(sys, turns, delegate (string r) { reply = r; }, delegate (string e) { err = e; });
            if (gen == jbGameGen && string.IsNullOrEmpty(reply))
            {
                int retryTok = Mathf.Clamp(Mathf.Max(GameMaxTokens() * 2, 16384), 8192, 65536);
                yield return LlmCallEx(cfgGameUseSubApi != null && cfgGameUseSubApi.Value, sys, turns, retryTok, GameTemp(),
                    delegate (string r) { reply = r; }, delegate (string e) { err = e; });
            }
            if (gen != jbGameGen) yield break;
            jbBusy = false;
            jbBusyLabel = "";

            JbScript parsed = null;
            try { parsed = JbParseScriptJson(reply); } catch { }
            if (parsed != null)
            {
                string savedFn = JbSaveGeneratedScriptJson(parsed, reply);
                JbLoadCustomScripts(true);
                jbGenTheme = "";
                JbStartWithScript(parsed);
                if (!string.IsNullOrEmpty(savedFn))
                    JbAddLog(true, false, null, "", "新剧本已自动保存到 `ParaAIChat.data/scripts/" + savedFn + "`，以后随时可重玩！");
            }
            else
            {
                jbErr = "现编剧本失败：" + (string.IsNullOrEmpty(err) ? "返回格式异常，请重试或选内置精品本" : err);
            }
        }

        // ================= 核心提示词构建（双层身份 + 滚动压缩防降智） =================
        private string JbBuildPublicCast()
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < jbPlayers.Count; i++)
                sb.Append("- ").Append(jbPlayers[i].name).Append(" 扮演【").Append(jbPlayers[i].role.roleName)
                  .Append("】：").Append(jbPlayers[i].role.publicBio).Append('\n');
            return sb.ToString();
        }

        private string JbBuildFoundCluesText()
        {
            if (jbCur == null) return "（暂未搜出公开证物）";
            StringBuilder sb = new StringBuilder();
            int cid = 0;
            for (int i = 0; i < jbCur.clues.Count; i++)
            {
                if (!jbCur.clues[i].found || jbCur.clues[i].hidden) continue;
                cid++;
                sb.Append("- [c").Append(cid < 10 ? "0" : "").Append(cid).Append("] [").Append(jbCur.clues[i].place).Append("] ")
                  .Append(jbCur.clues[i].title).Append("：").Append(jbCur.clues[i].detail).Append('\n');
            }
            return sb.Length > 0 ? sb.ToString() : "（暂未搜出公开证物）";
        }

        private string JbBuildRecentTranscript(int maxLines)
        {
            StringBuilder sb = new StringBuilder();
            int from = Mathf.Max(0, jbLogs.Count - maxLines);
            for (int i = from; i < jbLogs.Count; i++)
            {
                JbLog l = jbLogs[i];
                if (l.isSystem) continue;
                sb.Append(l.speaker).Append(string.IsNullOrEmpty(l.tag) ? "" : ("(" + l.tag + ")")).Append("：").Append(l.text).Append('\n');
            }
            return sb.Length > 0 ? sb.ToString() : "（暂无发言）";
        }

        private string JbBuildPlayerSystemPrompt(JbPlayer p)
        {
            // 双层注入：底层保留 Paralives 市民本人的真实性格与说话习惯，表层叠加剧本杀玩家视角与角色卡！
            string basePersona = BuildPersonaSystem(p.ch, "剧本杀 推理 桌游 演技");
            StringBuilder sb = new StringBuilder(basePersona);
            sb.Append("\n【正在和熟人一起玩剧本杀：《").Append(jbCur.title).Append("》】\n");
            sb.Append("重要演出原则（一定要像真人在桌游房玩本，绝不能像念稿机器人！）：\n");
            sb.Append("- 保留你（").Append(p.name).Append("）原本的性格、口吻和与朋友相处的松弛感，同时认真扮演你拿到的剧本角色【").Append(p.role.roleName).Append("】。\n");
            sb.Append("- **全程入戏称呼剧本角色名**：开本期间提到其他人时，**一律称呼他们的剧本角色名**（如「顾晨」「沈医生」「周姨」「林夏」），**严禁出戏叫现实真名或私下昵称**，也绝不因为私下感情无脑偏袒谁；等破案结束的赛后复盘再恢复本名闲聊。\n");
            sb.Append("- 严禁大段背诵剧本原文！像真人盘本一样用口语聊时间线、追问破绽、互相拆台或辩解。\n");
            sb.Append("\n【仅你本人看到的剧本卡（绝不可泄漏给别人）】\n");
            sb.Append("角色：").Append(p.role.roleName).Append("（").Append(p.role.publicBio).Append("）\n");
            if (!string.IsNullOrEmpty(p.role.goals)) sb.Append("你的任务：\n").Append(p.role.goals).Append("\n");
            if (!string.IsNullOrEmpty(p.role.relations)) sb.Append("你眼中的其他人：\n").Append(p.role.relations).Append("\n");
            sb.Append("你的真实时间线：\n").Append(p.role.timeline).Append("\n");
            sb.Append("你的私密秘密：").Append(p.role.secret).Append("\n");
            sb.Append("【推理与博弈准则（借鉴开源多智能体剧本杀原则）】\n");
            sb.Append("- **区分信息来源**：严格区分「本人亲历」「带编号的公开物证（如 [c01]）」「他人转述」与「自己推测」；引用证物时可自然带出编号或证物名，绝不捏造未公开线索，也不把别人的猜测当既定事实。\n");
            sb.Append("- **不把小秘密当认罪**：承认某项支线行为（如顺手拿东西、隐瞒私事）绝不等于承认杀人；面对追问逐项解释当前焦点，绝不一次性倒光整本时间线。\n");
            sb.Append("- **单点聚焦发言**：每次发言只盯住 **1 个最核心目的**（回怼最致命质疑 / 推进一条致死因果链 / 抛一个直击漏洞的问题），绝不端水把全场每个人都点评一遍。\n");
            if (p.suspicionMap.Count > 0 || !string.IsNullOrEmpty(p.topSuspect))
            {
                sb.Append("\n【你当前的内心怀疑账本（仅你本人知道）】\n");
                foreach (KeyValuePair<string, string> kv in p.suspicionMap)
                    sb.Append("- 对「").Append(kv.Key).Append("」：").Append(kv.Value).Append('\n');
                if (p.needResponse)
                    sb.Append("- 警觉：刚才有人把矛头指向了你或戳中了你的痛点，这次务必优先正面回应或巧妙反咬！\n");
            }
            if (p.role.isKiller)
            {
                sb.Append("【你的阵营：你是真凶！】\n");
                sb.Append("玩家心态：你要活到最后躲过投票！绝不因受到质疑就机械认罪！可以策略性争辩证据解释、隐藏或微调作案时间，**积极抓住无辜者的支线黑料和一搜烟雾弹泼脏水、带偏节奏**；但绝不能篡改已公开的物证原文。\n");
            }
            else
            {
                sb.Append("【你的阵营：你不是凶手（清白但有小秘密）】\n");
                sb.Append("玩家心态与独立逻辑校验：\n");
                sb.Append("1) **硬事实必怼（严禁无脑跟跳）**：如果任何人（哪怕是玩家）提出的指控**直接违背桌上带编号的公开铁证**或**你亲眼目睹的时间线**，你必须当场指出漏洞并反驳，绝不盲目附和！\n");
                sb.Append("2) **灰色地带可动摇（保留推理博弈）**：如果对方抓住的是某人的支线黑料、烟雾弹或没有铁证兜底的时间空档来分析，你可以产生怀疑、动摇甚至被说服，不必全知全能。\n");
                sb.Append("3) **支线护短与主动互撕**：被问到自己的小秘密时会心虚护短或急忙解释；同时不要只被动回应玩家，要结合【你眼中的其他人】和【内心怀疑账本】主动向可疑角色发难，绝不替真凶背锅！\n");
            }
            return sb.ToString();
        }

        private string JbBuildSharedBoardContext()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("【公共案情】").Append(jbCur.intro).Append("\n");
            sb.Append("【在座玩家与角色】\n").Append(JbBuildPublicCast());
            sb.Append("【目前已搜出的公开证物】\n").Append(JbBuildFoundCluesText());
            if (!string.IsNullOrEmpty(jbMemorySummary))
                sb.Append("【前期讨论核心摘要（已查明事实与矛盾）】\n").Append(jbMemorySummary).Append("\n");
            sb.Append("【最近讨论原话】\n").Append(JbBuildRecentTranscript(8));
            return sb.ToString();
        }

        // 后台副 API 滚动压缩：每新增 6 条讨论，把旧讨论压入 140 字以内的「已查明事实与矛盾表」，保证长对局绝不降智！
        private void JbMaybeCompressMemory()
        {
            if (jbCompressing || jbLogs.Count - jbCompressedCount < 6) return;
            StartCoroutine(JbCompressMemoryCo(jbGameGen));
        }

        private IEnumerator JbCompressMemoryCo(int gen)
        {
            jbCompressing = true;
            int targetIdx = Mathf.Max(0, jbLogs.Count - 4);
            StringBuilder delta = new StringBuilder();
            for (int i = jbCompressedCount; i < targetIdx && i < jbLogs.Count; i++)
            {
                if (jbLogs[i].isSystem || jbLogs[i].isOoc) continue;
                delta.Append(jbLogs[i].speaker).Append("：").Append(jbLogs[i].text).Append('\n');
            }
            if (delta.Length == 0) { jbCompressing = false; yield break; }

            string sys = "你是剧本杀速记员，负责把讨论压缩成极简「已查明事实与核心矛盾表」（120字以内，条理清晰、保留关键时间点与嫌疑点）。";
            string usr = (string.IsNullOrEmpty(jbMemorySummary) ? "" : ("【旧摘要】\n" + jbMemorySummary + "\n"))
                + "【新增讨论】\n" + delta.ToString()
                + "\n请合并输出最新精简摘要（120字以内，不要废话）：";
            string res = null;
            yield return LlmAskSub(sys, usr, Mathf.Clamp(SubMaxTokens(), 512, 2048), 0.3f,
                delegate (string r) { res = r; }, delegate (string e) { });
            if (gen == jbGameGen && !string.IsNullOrEmpty(res))
            {
                jbMemorySummary = WxCleanEmoji(res.Trim());
                jbCompressedCount = targetIdx;
            }
            jbCompressing = false;
        }

        private IEnumerator JbCallWithRetry(string sys, List<LlmTurn> turns, int gen, Action<string> done)
        {
            string reply = null, err = null;
            yield return GameLlmCall(sys, turns, delegate (string r) { reply = r; }, delegate (string e) { err = e; });
            if (gen == jbGameGen && string.IsNullOrEmpty(reply))
            {
                int retryTok = Mathf.Clamp(Mathf.Max(GameMaxTokens() * 2, 8192), 4096, 65536);
                yield return LlmCallEx(cfgGameUseSubApi != null && cfgGameUseSubApi.Value, sys, turns, retryTok, GameTemp(),
                    delegate (string r) { reply = r; }, delegate (string e) { err = e; });
            }
            if (done != null) done(reply);
        }

        // ================= 阶段 1：自我介绍 =================
        private void JbAdvanceIntroTurn()
        {
            while (jbTurnIdx < jbPlayers.Count && jbPlayers[jbTurnIdx].introDone) jbTurnIdx++;
            if (jbTurnIdx >= jbPlayers.Count)
            {
                jbStage = 2;
                jbSearchRound = 1;
                jbTurnsSinceDm = 0;
                jbBusy = false;
                jbBusyLabel = "";
                JbAddDmLog("一搜开启", "各位的说辞我都记在心里了。眼下公共现场还留着不少痕迹，私密房间暂时上锁——先去现场翻一翻吧，拿到关键物件就能顺藤摸瓜；翻到东西是甩到桌上还是自己留着，各位自便。");
                return;
            }
            JbPlayer cur = jbPlayers[jbTurnIdx];
            if (cur.isMe) { jbBusy = false; jbBusyLabel = ""; }
            else StartCoroutine(JbAiIntroCo(cur, jbGameGen));
        }

        private IEnumerator JbAiIntroCo(JbPlayer p, int gen)
        {
            jbBusy = true;
            jbBusyLabel = p.name + " 介绍中";
            string sys = JbBuildPlayerSystemPrompt(p);
            List<LlmTurn> turns = new List<LlmTurn>();
            LlmTurn u = new LlmTurn();
            u.role = "user";
            u.text = JbBuildSharedBoardContext()
                + "\n现在是开场自我介绍环节，轮到你（" + p.name + "，扮演" + p.role.roleName + "）。\n"
                + "请用 1~2 句自然口语（20~55字）简短介绍你的身份和大致行踪（该藏的秘密和破绽自己藏好！不要加名字前缀、不要括号动作、句末不加句号）：";
            turns.Add(u);

            string reply = null;
            yield return JbCallWithRetry(sys, turns, gen, delegate (string r) { reply = r; });
            if (gen != jbGameGen) yield break;
            jbBusy = false;
            jbBusyLabel = "";

            string line = JbCleanOneLine(reply, p.name, "我演的是" + p.role.roleName + "，案发那会儿我根本没去过现场");
            p.introDone = true;
            JbAddLog(false, false, p, p.role.roleName, line);
            jbTurnIdx++;
            yield return new WaitForSecondsRealtime(0.45f);
            if (gen == jbGameGen) JbAdvanceIntroTurn();
        }

        private void JbSubmitMyIntro(bool skip)
        {
            if (jbStage != 1 || jbBusy) return;
            JbPlayer me = JbMe();
            if (me == null) return;
            string txt = skip ? ("我演的是" + me.role.roleName + "，大家先搜证看看吧") : (jbInput ?? "").Trim();
            if (txt.Length == 0) return;
            jbInput = "";
            jbErr = "";
            me.introDone = true;
            JbAddLog(false, false, me, me.role.roleName, txt);
            jbTurnIdx++;
            JbAdvanceIntroTurn();
        }

        // ================= 阶段 2：分轮搜证（公开/私藏）+ 钥匙/事件解锁二搜 + AI 轮流搜证 =================
        private bool JbIsPlaceUnlocked(string place, int round)
        {
            if (round <= 1) return true;
            if (jbSearchRound >= 2) return true;
            return !string.IsNullOrEmpty(place) && jbUnlockedPlaces.Contains(place);
        }

        private void JbMaybeUnlockPlaceByClue(JbClueDef clue, bool published, string finderLabel)
        {
            if (clue == null || string.IsNullOrEmpty(clue.unlocksPlace)) return;
            if (jbSearchRound >= 2 || jbUnlockedPlaces.Contains(clue.unlocksPlace)) return;
            jbUnlockedPlaces.Add(clue.unlocksPlace);
            jbApLeft = Mathf.Max(jbApLeft, 1);
            if (published)
            {
                JbAddDmLog("线索解锁",
                    "不错，凭着刚翻出的《" + clue.title + "》，【" + clue.unlocksPlace + "】的门禁总算有了突破口——现在可以进去搜查了！");
            }
            else if (finderLabel == "你")
            {
                JbAddLog(true, false, null, "",
                    "【钥匙解锁】你私下收起了《" + clue.title + "》，顺势拿到了进入「" + clue.unlocksPlace + "」的权限（该私密区已解锁）。");
            }
            else
            {
                JbAddDmLog("线索解锁",
                    "看样子" + finderLabel + "方才在现场摸到了些门道，【" + clue.unlocksPlace + "】的门锁不知何时松动了，诸位现在也能进去查探。");
            }
        }

        private int JbUnfoundCountForRound(int round)
        {
            if (jbCur == null) return 0;
            int n = 0;
            for (int i = 0; i < jbCur.clues.Count; i++)
                if (jbCur.clues[i].round == round && !jbCur.clues[i].found) n++;
            return n;
        }

        private void JbSearchClueAt(string place)
        {
            if (jbStage != 2 || jbCur == null || jbApLeft <= 0) return;
            JbClueDef found = null;
            for (int i = 0; i < jbCur.clues.Count; i++)
            {
                if (jbCur.clues[i].place == place && !jbCur.clues[i].found && JbIsPlaceUnlocked(jbCur.clues[i].place, jbCur.clues[i].round))
                { found = jbCur.clues[i]; break; }
            }
            if (found == null)
            {
                // 房间里原本的线索已被某位市民提前私藏——不扣行动点，让玩家亲自发现“被人先翻过”的戏内疑点！
                jbEmptyCheckedPlaces.Add(place);
                jbModal = 0;
                JbAddLog(true, false, null, "",
                    "【搜证 · " + place + "】你仔仔细细翻查了一圈，却什么新线索也没找到——这里似乎有人捷足先登翻动过…");
                return;
            }
            jbApLeft--;
            jbPendingClue = found;
            jbModal = 4; // 弹出私密预览：由玩家决定「甩到桌上公开」还是「悄悄私藏」！
            jbModalScroll = Vector2.zero;
        }

        private void JbResolvePendingClue(bool publish)
        {
            JbClueDef clue = jbPendingClue;
            jbPendingClue = null;
            jbModal = 0;
            if (clue == null) return;

            clue.found = true;
            if (publish)
            {
                clue.hidden = false;
                clue.hiddenByMe = false;
                JbAddLog(true, true, null, "公开证物", "【搜证 · " + clue.place + "】你公开了证物《" + clue.title + "》：" + clue.detail);
            }
            else
            {
                clue.hidden = true;
                clue.hiddenByMe = true;
                JbAddLog(true, false, null, "", "【搜证 · " + clue.place + "】你翻看了一阵后把东西收了起来，只说没发现什么异常（已私藏，仅你在证物本可见）。");
            }
            JbMaybeUnlockPlaceByClue(clue, publish, "你");
            StartCoroutine(JbAfterPlayerSearchCo(clue, publish, jbGameGen));
        }

        // 玩家搜完后：先让市民对公开证物反应 -> 然后由 1 位 AI 市民也主动去搜证（AI 真凶搜到自己铁证会私藏！）-> 一搜搜完由 DM 主动解锁二搜！
        private IEnumerator JbAfterPlayerSearchCo(JbClueDef playerClue, bool published, int gen)
        {
            if (published && playerClue != null)
            {
                yield return JbReactToClueCo(playerClue, gen);
                if (gen != jbGameGen) yield break;
            }

            // 如果一搜已经空了，立刻由 DM 主动出来总结并解锁二搜！
            if (jbSearchRound == 1 && JbUnfoundCountForRound(1) == 0)
            {
                yield return JbDmUnlockRound2Co(gen);
                yield break;
            }

            // 轮到 1 位 AI 市民主动去搜证！
            yield return JbAiTakeSearchTurnCo(gen);
            if (gen != jbGameGen) yield break;

            // AI 搜完后若一搜刚好搜空，由 DM 主动出来解锁二搜！
            if (jbSearchRound == 1 && JbUnfoundCountForRound(1) == 0)
                yield return JbDmUnlockRound2Co(gen);
        }

        private IEnumerator JbAiTakeSearchTurnCo(int gen)
        {
            if (jbCur == null) yield break;
            List<JbClueDef> pool = new List<JbClueDef>();
            for (int i = 0; i < jbCur.clues.Count; i++)
                if (!jbCur.clues[i].found && JbIsPlaceUnlocked(jbCur.clues[i].place, jbCur.clues[i].round)) pool.Add(jbCur.clues[i]);
            if (pool.Count == 0) yield break;

            List<JbPlayer> ais = new List<JbPlayer>();
            for (int i = 0; i < jbPlayers.Count; i++) if (!jbPlayers[i].isMe) ais.Add(jbPlayers[i]);
            if (ais.Count == 0) yield break;

            JbPlayer searcher = ais[UnityEngine.Random.Range(0, ais.Count)];
            jbBusy = true;
            jbBusyLabel = searcher.role.roleName + " 正在搜证";
            yield return new WaitForSecondsRealtime(0.55f);
            if (gen != jbGameGen) yield break;

            JbClueDef pick = pool[UnityEngine.Random.Range(0, pool.Count)];
            pick.found = true;

            // 判断 AI 是否要私藏：真凶搜到指向自己的关键证物时 85% 概率私藏；无辜者搜到曝光自己支线黑料的烟雾弹时也有 65% 概率私藏，避免“两手空空=必是真凶”！
            string shortRn = searcher.role.roleName.Contains("·")
                ? searcher.role.roleName.Substring(searcher.role.roleName.IndexOf('·') + 1) : searcher.role.roleName;
            bool hurtsSelf = (!string.IsNullOrEmpty(pick.ownerHint) && shortRn.Contains(pick.ownerHint))
                || pick.detail.Contains(shortRn);
            bool aiHide = false;
            if (searcher.role.isKiller && hurtsSelf) aiHide = (UnityEngine.Random.Range(0, 100) < 85);
            else if (!searcher.role.isKiller && hurtsSelf && pick.isSmokeBomb) aiHide = (UnityEngine.Random.Range(0, 100) < 65);

            jbBusy = false;
            jbBusyLabel = "";

            if (aiHide)
            {
                pick.hidden = true;
                pick.hiddenByMe = false;
                JbAddLog(true, false, null, "",
                    "【市民搜证】" + searcher.role.roleName + "（" + searcher.name + "）去搜查了「" + pick.place + "」，但回来后两手空空，说没找到什么有用的东西…");
                JbMaybeUnlockPlaceByClue(pick, false, searcher.role.roleName);
            }
            else
            {
                pick.hidden = false;
                pick.hiddenByMe = false;
                JbAddLog(true, true, null, "市民搜出",
                    "【" + searcher.role.roleName + " 搜证 · " + pick.place + "】公开了证物《" + pick.title + "》：" + pick.detail);
                JbMaybeUnlockPlaceByClue(pick, true, searcher.role.roleName);
            }
        }

        private IEnumerator JbDmUnlockRound2Co(int gen)
        {
            if (jbSearchRound >= 2) yield break;
            jbSearchRound = 2;
            jbTurnsSinceDm = 0;
            if (jbCur != null)
            {
                for (int i = 0; i < jbCur.clues.Count; i++)
                    if (jbCur.clues[i].round == 2 && !string.IsNullOrEmpty(jbCur.clues[i].place))
                        jbUnlockedPlaces.Add(jbCur.clues[i].place);
            }
            jbApLeft = Mathf.Max(jbApLeft, 2); // 解锁二搜时至少补足 2 点行动点
            string ev = (jbCur != null && !string.IsNullOrEmpty(jbCur.midEvent))
                ? jbCur.midEvent
                : "公共现场已经翻查得差不多，所有原本上锁的私密房间此刻全部开放搜查。";
            JbAddDmLog("中场事件", ev);
            yield return new WaitForSecondsRealtime(0.4f);
            if (gen != jbGameGen) yield break;
            yield return JbDmGuideCo("刚才发生了中场事件：「" + ev + "」。公共现场已搜查完毕、所有私密房间现已全部开放。请以你的剧中人设用 2~3 句点出目前最尖锐的 1~2 个矛盾，自然催促大家去私密房间深挖！", gen);
        }

        private IEnumerator JbReactToClueCo(JbClueDef clue, int gen)
        {
            jbBusy = true;
            // 优先挑名字/角色名被证物提到的人，否则随机挑 1 位市民反应
            JbPlayer responder = null;
            for (int i = 0; i < jbPlayers.Count; i++)
            {
                if (jbPlayers[i].isMe) continue;
                string rn = jbPlayers[i].role.roleName;
                string shortRn = rn.Contains("·") ? rn.Substring(rn.IndexOf('·') + 1) : rn;
                if (clue.detail.Contains(shortRn) || clue.title.Contains(shortRn)) { responder = jbPlayers[i]; break; }
            }
            if (responder == null)
            {
                List<JbPlayer> ais = new List<JbPlayer>();
                for (int i = 0; i < jbPlayers.Count; i++) if (!jbPlayers[i].isMe) ais.Add(jbPlayers[i]);
                if (ais.Count > 0) responder = ais[UnityEngine.Random.Range(0, ais.Count)];
            }
            if (responder == null) { jbBusy = false; yield break; }

            jbBusyLabel = responder.name + " 看到证物反应中";
            string sys = JbBuildPlayerSystemPrompt(responder);
            List<LlmTurn> turns = new List<LlmTurn>();
            LlmTurn u = new LlmTurn();
            u.role = "user";
            u.text = JbBuildSharedBoardContext()
                + "\n刚刚搜出了新证物《" + clue.title + "》：" + clue.detail + "\n"
                + "请以你（" + responder.name + "）的口吻说 1~2 句真实反应（14~45字，如果指向你就赶紧解释或反咬，指向别人就趁机追问或吐槽；不要加名字前缀、不要括号动作、句末不加句号）：";
            turns.Add(u);

            string reply = null;
            yield return JbCallWithRetry(sys, turns, gen, delegate (string r) { reply = r; });
            if (gen != jbGameGen) yield break;
            jbBusy = false;
            jbBusyLabel = "";
            if (!string.IsNullOrEmpty(reply))
                JbAddLog(false, false, responder, responder.role.roleName, JbCleanOneLine(reply, responder.name, ""));
            JbMaybeCompressMemory();
        }

        // AI DM 实时控场：以剧中身份（如陈探长）梳理当前已浮现的时间线矛盾、点名追问或提示未搜地点（绝不剧透真凶！）
        private IEnumerator JbDmGuideCo(string playerAsk, int gen)
        {
            if (jbCur == null) yield break;
            jbBusy = true;
            jbBusyLabel = jbCur.dmName + " 控场梳理中";

            // 统计当前已解锁但尚未搜完的地点
            List<string> unsearched = new List<string>();
            for (int i = 0; i < jbCur.clues.Count; i++)
                if (!jbCur.clues[i].found && JbIsPlaceUnlocked(jbCur.clues[i].place, jbCur.clues[i].round) && !unsearched.Contains(jbCur.clues[i].place))
                    unsearched.Add(jbCur.clues[i].place);

            string personaLine = !string.IsNullOrEmpty(jbCur.dmPersona)
                ? ("人设与口吻：" + jbCur.dmPersona + "\n")
                : "人设与口吻：沉稳干练、带点剧中年代感与悬疑张力，说话像真实入戏的桌游 DM，绝不机械报幕。\n";
            string sys = "你是剧本杀《" + jbCur.title + "》（" + jbCur.style + "）里带剧中身份的 DM 主持人【" + jbCur.dmName + "】。\n"
                + personaLine
                + "职责：控场、梳理已浮现的时间线矛盾、点名施压让沉默/心虚的角色表态，或顺势提醒尚未搜查的已解锁地点，让四位玩家有节奏地盘案，绝不冷场、绝不说机械系统套话！\n"
                + "铁律：\n"
                + "1) 全程称呼玩家的剧本角色名（绝不叫现实市民真名）；\n"
                + "2) **绝对严禁直接剧透真凶是谁或未搜出证物的内容**！只能基于【目前已搜出的公开证物】和【讨论记录】做引导；\n"
                + "3) 严格贴合你的人设口吻，控制在 2~3 句话（35~90字），不要加名字前缀。";
            List<LlmTurn> turns = new List<LlmTurn>();
            LlmTurn u = new LlmTurn();
            u.role = "user";
            u.text = JbBuildSharedBoardContext()
                + "\n【幕后真相（仅供你把握方向，严禁剧透！）】" + jbCur.truth
                + "\n【尚未搜完的地点】" + (unsearched.Count > 0 ? string.Join("、", unsearched.ToArray()) : "全部已搜完")
                + (string.IsNullOrEmpty(playerAsk)
                    ? "\n请以【" + jbCur.dmName + "】的身份做一次简短控场引导：总结目前 1~2 个最关键的疑点，并建议大家接下来重点盘问哪位角色或去搜哪个地点："
                    : ("\n玩家向你提问：「" + playerAsk + "」\n请以【" + jbCur.dmName + "】的身份简短专业地回答现场/验尸问题或引导方向（不剧透真凶）："));
            turns.Add(u);

            string reply = null;
            yield return JbCallWithRetry(sys, turns, gen, delegate (string r) { reply = r; });
            if (gen != jbGameGen) yield break;
            jbBusy = false;
            jbBusyLabel = "";
            string line = JbCleanOneLine(reply, jbCur.dmName, "大家先别跑偏，结合刚才搜出的证物，把案发前后半小时每个人的行踪对一遍！");
            JbAddDmLog(string.IsNullOrEmpty(playerAsk) ? "DM控场" : "DM解答", line);
        }

        private void JbSubmitDiscussion()
        {
            if (jbStage != 2 || jbBusy) return;
            string txt = (jbInput ?? "").Trim();
            if (txt.Length == 0) return;
            JbPlayer me = JbMe();
            if (me == null) return;
            jbInput = "";
            jbErr = "";
            if (jbOocMode)
            {
                JbLog myOoc = new JbLog();
                myOoc.isSystem = false;
                myOoc.isOoc = true;
                myOoc.isMe = true;
                myOoc.speaker = me.name;
                myOoc.tag = "皮下";
                myOoc.text = txt;
                jbLogs.Add(myOoc);
                jbScrollBottom = true;
                StartCoroutine(JbRespondOocCo(txt, jbGameGen));
                return;
            }
            JbAddLog(false, false, me, me.role.roleName, txt);
            // 如果玩家直接点名问 DM / 探长 / 警官 / 主持人，由 DM 亲自接话！
            if (txt.IndexOf("DM", StringComparison.OrdinalIgnoreCase) >= 0
                || txt.Contains("探长") || txt.Contains("警官") || txt.Contains("警长") || txt.Contains("主持人")
                || (jbCur != null && !string.IsNullOrEmpty(jbCur.dmName) && txt.Contains(jbCur.dmName)))
            {
                jbTurnsSinceDm = 0;
                StartCoroutine(JbDmGuideCo(txt, jbGameGen));
            }
            else
            {
                jbTurnsSinceDm++;
                StartCoroutine(JbRespondDiscussionCo(txt, jbGameGen));
            }
        }

        // 玩家在「皮下」模式发言后，1~2 位市民跳出剧本轻松皮下接茬（绝不剧透/不聊案情）
        private IEnumerator JbRespondOocCo(string myOoc, int gen)
        {
            jbBusy = true;
            List<JbPlayer> picked = new List<JbPlayer>();
            for (int i = 0; i < jbPlayers.Count; i++)
                if (!jbPlayers[i].isMe && (myOoc.Contains(jbPlayers[i].name) || TextMentionsChar(myOoc, jbPlayers[i].ch)))
                    picked.Add(jbPlayers[i]);
            if (picked.Count == 0)
            {
                List<JbPlayer> ais = new List<JbPlayer>();
                for (int i = 0; i < jbPlayers.Count; i++) if (!jbPlayers[i].isMe) ais.Add(jbPlayers[i]);
                if (ais.Count > 0) picked.Add(ais[UnityEngine.Random.Range(0, ais.Count)]);
            }

            for (int k = 0; k < picked.Count && k < 2; k++)
            {
                JbPlayer ai = picked[k];
                jbBusyLabel = ai.name + " 皮下接话中";
                string sys = BuildPersonaSystem(ai.ch, "日常闲聊 桌游 朋友");
                List<LlmTurn> turns = new List<LlmTurn>();
                LlmTurn u = new LlmTurn();
                u.role = "user";
                u.text = "你们几个朋友正在玩剧本杀《" + jbCur.title + "》（你演「" + ai.role.roleName + "」）。\n"
                    + MeName + " 刚刚临时跳出戏外（皮下）随口说了句：「" + myOoc + "」\n"
                    + "请你也用皮下本人身份轻松回 1 句（8~28字，口语不加句号）：可以接梗、打趣、聊零食/反串，**绝不剧透案情或暴露真凶**。只输出台词本身。";
                turns.Add(u);
                string reply = null;
                yield return JbCallWithRetry(sys, turns, gen, delegate (string r) { reply = r; });
                if (gen != jbGameGen) yield break;
                string ln = JbCleanOneLine(reply, ai.name, "哈哈先别摸鱼了，赶紧把这局盘完！");
                JbLog ooc = new JbLog();
                ooc.isSystem = false;
                ooc.isOoc = true;
                ooc.ch = ai.ch;
                ooc.speaker = ai.name;
                ooc.tag = "皮下";
                ooc.text = ln;
                jbLogs.Add(ooc);
                jbScrollBottom = true;
                yield return new WaitForSecondsRealtime(0.35f);
            }
            jbBusy = false;
            jbBusyLabel = "";
        }

        // 轻量单次副 API 心理怀疑图更新：分析最新发言后，同步更新 3 位 AI 市民的怀疑对象与“是否需立刻抢麦反驳”状态
        private IEnumerator JbUpdateSuspicionGraphCo(string latestMsg, int gen)
        {
            List<JbPlayer> ais = new List<JbPlayer>();
            for (int i = 0; i < jbPlayers.Count; i++) if (!jbPlayers[i].isMe) ais.Add(jbPlayers[i]);
            if (ais.Count == 0) yield break;

            StringBuilder rolesSb = new StringBuilder();
            for (int i = 0; i < ais.Count; i++)
            {
                string rn = ais[i].role.roleName;
                string shortRn = rn.Contains("·") ? rn.Substring(rn.IndexOf('·') + 1) : rn;
                rolesSb.Append("- idx=").Append(i).Append(" 角色=").Append(shortRn)
                       .Append(ais[i].role.isKiller ? "（真凶，会想办法甩锅）" : "（无辜，按公开证据判断）").Append('\n');
            }
            string sys = "你是剧本杀多智能体心理状态调度器。根据当前公屏讨论与最新发言，为 3 位 AI 角色各自判断：1) 是否被质疑/踩痛脚需要立刻抢麦反驳(needResponse)；2) 当前最怀疑谁(topSuspect，写角色短名)、怀疑度(score: 0~10)与极简理由(reason: 8~18字)。只输出合法 JSON，不要多余文字：{\"states\":[{\"idx\":0,\"needResponse\":true,\"topSuspect\":\"角色名\",\"score\":7,\"reason\":\"理由\"},...]}";
            string usr = JbBuildSharedBoardContext()
                + "\n【最新发言】" + MeName + "：" + latestMsg + "\n【待更新的 3 位 AI 角色】\n" + rolesSb.ToString();

            string res = null;
            yield return LlmAskSub(sys, usr, Mathf.Clamp(SubMaxTokens(), 384, 1024), 0.25f,
                delegate (string r) { res = r; }, delegate (string e) { });
            if (gen != jbGameGen || string.IsNullOrEmpty(res)) yield break;

            try
            {
                int lb = res.IndexOf('{');
                int rb = res.LastIndexOf('}');
                if (lb >= 0 && rb > lb)
                {
                    JObject jo = JObject.Parse(res.Substring(lb, rb - lb + 1));
                    JArray arr = jo["states"] as JArray;
                    if (arr != null)
                    {
                        for (int i = 0; i < arr.Count; i++)
                        {
                            int idx = arr[i]["idx"] != null ? (int)arr[i]["idx"] : -1;
                            if (idx < 0 || idx >= ais.Count) continue;
                            JbPlayer p = ais[idx];
                            p.needResponse = arr[i]["needResponse"] != null && (bool)arr[i]["needResponse"];
                            string ts = arr[i]["topSuspect"] != null ? ((string)arr[i]["topSuspect"]).Trim() : "";
                            int sc = arr[i]["score"] != null ? Mathf.Clamp((int)arr[i]["score"], 0, 10) : 5;
                            string rsn = arr[i]["reason"] != null ? ((string)arr[i]["reason"]).Trim() : "";
                            if (!string.IsNullOrEmpty(ts))
                            {
                                p.topSuspect = ts;
                                p.topSuspicionScore = sc;
                                p.suspicionMap[ts] = "怀疑度 " + sc + "/10：" + rsn;
                            }
                        }
                    }
                }
            }
            catch { }
        }

        private IEnumerator JbRespondDiscussionCo(string myMsg, int gen)
        {
            jbBusy = true;
            jbBusyLabel = "市民们正在暗自盘算反应";
            yield return JbUpdateSuspicionGraphCo(myMsg, gen);
            if (gen != jbGameGen) yield break;

            // 心理怀疑图 + 抢麦调度：
            // 1) 被玩家直接点名 OR 心理判定 needResponse=true（被踩痛脚/质疑）的市民优先抢麦回应；
            // 2) 若不足 2 人，再挑当前怀疑度最高（冲突最强）的市民补刀插话！
            List<JbPlayer> responders = new List<JbPlayer>();
            for (int i = 0; i < jbPlayers.Count; i++)
            {
                JbPlayer p = jbPlayers[i];
                if (p.isMe) continue;
                string shortRn = p.role.roleName.Contains("·") ? p.role.roleName.Substring(p.role.roleName.IndexOf('·') + 1) : p.role.roleName;
                bool mentioned = myMsg.Contains(p.name) || TextMentionsChar(myMsg, p.ch) || myMsg.Contains(shortRn) || myMsg.Contains(p.role.roleName);
                if (mentioned || p.needResponse)
                    responders.Add(p);
            }
            if (responders.Count > 2)
            {
                // 最多 2 人连麦，优先保留怀疑度最高或被直接点名的前两位
                responders.RemoveRange(2, responders.Count - 2);
            }
            if (responders.Count < 2)
            {
                List<JbPlayer> rest = new List<JbPlayer>();
                for (int i = 0; i < jbPlayers.Count; i++)
                    if (!jbPlayers[i].isMe && !responders.Contains(jbPlayers[i])) rest.Add(jbPlayers[i]);
                rest.Sort(delegate (JbPlayer a, JbPlayer b) { return b.topSuspicionScore.CompareTo(a.topSuspicionScore); });
                if (responders.Count == 0)
                {
                    for (int i = 0; i < rest.Count && responders.Count < 2; i++) responders.Add(rest[i]);
                }
                else if (rest.Count > 0 && (rest[0].topSuspicionScore >= 6 || UnityEngine.Random.Range(0, 100) < 65))
                {
                    responders.Add(rest[0]);
                }
            }

            for (int k = 0; k < responders.Count; k++)
            {
                JbPlayer ai = responders[k];
                jbBusyLabel = ai.needResponse ? (ai.name + " 忍不住抢麦反驳中") : (ai.name + " 回应中");
                string sys = JbBuildPlayerSystemPrompt(ai);
                List<LlmTurn> turns = new List<LlmTurn>();
                LlmTurn u = new LlmTurn();
                u.role = "user";
                string focusHint = ai.needResponse
                    ? "你刚才被点名或踩到痛点了！请只聚焦回应这个最关键的质疑（辩解/反驳/巧妙反咬），绝不东拉西扯"
                    : (k == 1 && !string.IsNullOrEmpty(ai.topSuspect)
                        ? ("你目前最怀疑【" + ai.topSuspect + "】！请顺势围绕公开证物或时间线直接向【" + ai.topSuspect + "】发难追问")
                        : "请只聚焦 1 个最核心的推理点或质疑自然接话");
                u.text = JbBuildSharedBoardContext()
                    + "\n" + MeName + " 刚刚说：「" + myMsg + "」\n"
                    + "请以你（" + ai.name + "，扮演" + ai.role.roleName + "）的视角发言：" + focusHint + "（1~2 句口语，18~58字，可自然引用 [c01] 等证物编号，绝不念稿、不加名字前缀、不加句号）：";
                turns.Add(u);

                string reply = null;
                yield return JbCallWithRetry(sys, turns, gen, delegate (string r) { reply = r; });
                if (gen != jbGameGen) yield break;
                ai.needResponse = false;
                string ln = JbCleanOneLine(reply, ai.name, "这事儿我觉得还得再核对一下时间线");
                JbAddLog(false, false, ai, ai.role.roleName, ln);
                yield return new WaitForSecondsRealtime(0.4f);
            }

            jbBusy = false;
            jbBusyLabel = "";
            JbMaybeCompressMemory();

            // 每隔 3 轮戏内盘案，DM 自动入戏插话控场一次（梳理矛盾/点名施压/提示方向）
            if (jbStage == 2 && jbTurnsSinceDm >= 3)
            {
                jbTurnsSinceDm = 0;
                yield return new WaitForSecondsRealtime(0.45f);
                if (gen == jbGameGen && jbStage == 2 && !jbBusy)
                    yield return JbDmGuideCo("", gen);
                yield break;
            }

            // 随机掉落「皮下闲聊」（22% 概率且至少冷却 3 轮，绝不频繁刷屏）
            if (jbOocCooldown > 0) jbOocCooldown--;
            else if (UnityEngine.Random.Range(0, 100) < 22)
            {
                jbOocCooldown = 3;
                StartCoroutine(JbRandomOocBanterCo(gen));
            }
        }

        // 偶尔随机掉落一条 100% 无关案情的「皮下废话」（如吐槽反串角色、问宵夜、抢零食、吐槽天气等）
        private IEnumerator JbRandomOocBanterCo(int gen)
        {
            List<JbPlayer> ais = new List<JbPlayer>();
            for (int i = 0; i < jbPlayers.Count; i++) if (!jbPlayers[i].isMe) ais.Add(jbPlayers[i]);
            if (ais.Count == 0) yield break;
            JbPlayer pick = ais[UnityEngine.Random.Range(0, ais.Count)];

            yield return new WaitForSecondsRealtime(0.55f);
            if (gen != jbGameGen || jbStage != 2) yield break;

            string sys = BuildPersonaSystem(pick.ch, "日常闲聊 桌游 朋友");
            List<LlmTurn> turns = new List<LlmTurn>();
            LlmTurn u = new LlmTurn();
            u.role = "user";
            u.text = "你们几个朋友正凑在一起玩剧本杀《" + jbCur.title + "》（你抽到的角色是「" + pick.role.roleName + "」）。\n"
                + "请临时跳出戏外（皮下），随口说一句**完全无关案情**的轻松废话（8~22字，口语不加句号）："
                + "比如吐槽自己拿到的角色/反串、问待会儿吃啥宵夜、顺手吐槽桌上零食/饮料、或者开个小玩笑。\n"
                + "铁律：绝不讨论凶手、证物或任何案情线索！只输出这一句话本身，不要引号和名字前缀。";
            turns.Add(u);

            string reply = null;
            yield return LlmCallSub(sys, turns, Mathf.Clamp(SubMaxTokens(), 256, 1024), 0.95f,
                delegate (string r) { reply = r; }, delegate (string e) { });
            if (gen != jbGameGen || jbStage != 2 || string.IsNullOrEmpty(reply)) yield break;

            string line = JbCleanOneLine(reply, pick.name, "");
            if (string.IsNullOrEmpty(line)) yield break;
            JbLog ooc = new JbLog();
            ooc.isSystem = false;
            ooc.isOoc = true;
            ooc.ch = pick.ch;
            ooc.speaker = pick.name;
            ooc.tag = "皮下";
            ooc.text = line;
            jbLogs.Add(ooc);
            jbScrollBottom = true;
        }

        // ================= 阶段 3：投票指凶 & 阶段 4：真相复盘 =================
        private void JbCastMyVote(JbPlayer target)
        {
            if (jbStage != 3 || jbBusy || target == null) return;
            StartCoroutine(JbResolveVoteCo(target, jbGameGen));
        }

        private IEnumerator JbResolveVoteCo(JbPlayer myPick, int gen)
        {
            jbBusy = true;
            Dictionary<string, int> tally = new Dictionary<string, int>();
            for (int i = 0; i < jbPlayers.Count; i++) tally[jbPlayers[i].name] = 0;

            JbPlayer me = JbMe();
            if (me != null)
            {
                tally[myPick.name] = tally[myPick.name] + 1;
                JbAddLog(false, false, me, "指凶", "我指认 " + myPick.name + "（" + myPick.role.roleName + "）是真凶");
            }

            string boardCtx = JbBuildSharedBoardContext();
            for (int i = 0; i < jbPlayers.Count; i++)
            {
                JbPlayer ai = jbPlayers[i];
                if (ai.isMe) continue;
                jbBusyLabel = ai.name + " 指凶中";

                List<string> cands = new List<string>();
                for (int k = 0; k < jbPlayers.Count; k++)
                    if (jbPlayers[k] != ai) cands.Add(jbPlayers[k].name);

                string sys = JbBuildPlayerSystemPrompt(ai);
                List<LlmTurn> turns = new List<LlmTurn>();
                LlmTurn u = new LlmTurn();
                u.role = "user";
                u.text = boardCtx
                    + "\n现在进入最终投票指凶！可指认的人（只能选其一，不能投自己）：" + string.Join("、", cands.ToArray()) + "\n"
                    + (ai.role.isKiller ? "你是真凶，务必把票投给最容易替你背锅的嫌疑人！" : "请根据全部证物与时间线投出你认定的真凶！") + "\n"
                    + "严格只输出一行 JSON，不要代码块：{\"vote\":\"市民名字\",\"say\":\"一句 10~28 字的指凶理由\"}";
                turns.Add(u);

                string reply = null;
                yield return JbCallWithRetry(sys, turns, gen, delegate (string r) { reply = r; });
                if (gen != jbGameGen) yield break;

                string pickName = cands[0];
                string say = "综合证物和时间线，嫌疑最大的就是你";
                if (!string.IsNullOrEmpty(reply))
                {
                    try
                    {
                        int lb = reply.IndexOf('{'); int rb = reply.LastIndexOf('}');
                        if (lb >= 0 && rb > lb)
                        {
                            JObject jo = JObject.Parse(reply.Substring(lb, rb - lb + 1));
                            string v = jo["vote"] == null ? "" : ((string)jo["vote"]).Trim();
                            if (jo["say"] != null) say = WxCleanEmoji(((string)jo["say"]).Trim());
                            for (int c = 0; c < cands.Count; c++)
                                if (string.Equals(cands[c], v, StringComparison.OrdinalIgnoreCase) || v.Contains(cands[c]))
                                { pickName = cands[c]; break; }
                        }
                    }
                    catch { }
                }
                tally[pickName] = tally[pickName] + 1;
                JbAddLog(false, false, ai, "指 " + pickName, say);
                yield return new WaitForSecondsRealtime(0.4f);
            }

            if (gen != jbGameGen) yield break;
            jbBusy = false;
            jbBusyLabel = "";

            int maxV = 0;
            List<JbPlayer> topList = new List<JbPlayer>();
            StringBuilder sb = new StringBuilder("指凶票数：");
            for (int i = 0; i < jbPlayers.Count; i++)
            {
                if (i > 0) sb.Append(" · ");
                int v = tally[jbPlayers[i].name];
                sb.Append(jbPlayers[i].name).Append(" ").Append(v).Append("票");
                if (v > maxV) { maxV = v; topList.Clear(); topList.Add(jbPlayers[i]); }
                else if (v == maxV && v > 0) topList.Add(jbPlayers[i]);
            }
            JbAddLog(true, false, null, "", sb.ToString());

            JbPlayer killer = null;
            for (int i = 0; i < jbPlayers.Count; i++) if (jbPlayers[i].role.isKiller) killer = jbPlayers[i];
            bool caught = (topList.Count == 1 && topList[0] == killer);

            jbStage = 4;
            jbMeWin = (me != null) && (me.role.isKiller ? !caught : (myPick == killer));

            JbAddLog(true, false, null, "",
                (caught ? "【破案成功！】真凶落网！" : "【真凶逃脱！】大家投错人了！")
                + "\n真凶是：" + (killer != null ? (killer.name + "（" + killer.role.roleName + "）") : "?")
                + "\n【完整真相】" + jbCur.truth);

            if (jbPrizePool > 0 && jbMeWin)
            {
                int reward = (me != null && me.role.isKiller) ? jbPrizePool : Mathf.Max(jbMyBet, jbPrizePool / 3);
                string wErr;
                WalletApplyDelta(reward, "剧本杀", "推理获胜奖金", out wErr);
                JbAddLog(true, false, null, "", "恭喜获胜！获得奖金 +§" + reward + "（已转入微信零钱）");
            }
            else if (jbPrizePool > 0 && !jbMeWin)
            {
                JbAddLog(true, false, null, "", "差一点点！入场费 §" + jbMyBet + " 归赢家所有~");
            }
        }

        private void JbSubmitAfterChat()
        {
            if (jbStage != 4 || jbBusy) return;
            string txt = (jbInput ?? "").Trim();
            if (txt.Length == 0) return;
            JbPlayer me = JbMe();
            if (me == null) return;
            jbInput = "";
            jbErr = "";
            JbAddLog(false, false, me, "赛后", txt);
            StartCoroutine(JbAfterTalkCo(txt, jbGameGen));
        }

        private IEnumerator JbAfterTalkCo(string myMsg, int gen)
        {
            jbBusy = true;
            jbBusyLabel = string.IsNullOrEmpty(myMsg) ? "市民复盘中" : "市民接话中";
            jbErr = "";

            StringBuilder cast = new StringBuilder();
            for (int i = 0; i < jbPlayers.Count; i++)
            {
                if (i > 0) cast.Append("、");
                cast.Append(jbPlayers[i].name).Append("(").Append(jbPlayers[i].role.roleName)
                    .Append(jbPlayers[i].role.isKiller ? "/真凶" : "").Append(")");
            }

            List<LlmTurn> turns = new List<LlmTurn>();
            LlmTurn u = new LlmTurn();
            u.role = "user";
            u.text = "你们是亲近的朋友，刚玩完一局剧本杀《" + jbCur.title + "》，现在跳出剧本正在热闹复盘。\n"
                + "角色分配：" + cast.ToString() + "（玩家是 " + MeName + "）。\n"
                + "【真相】" + jbCur.truth + "\n"
                + "【最近记录】\n" + JbBuildRecentTranscript(10)
                + (string.IsNullOrEmpty(myMsg)
                    ? "\n请让 2~3 位市民各自说一句好笑真实的赛后复盘（每条 10~30 字，口语不加句号）：市民之间也可以互夸演技或互相拆台，绝不集火针对 " + MeName + "。\n"
                    : ("\n" + MeName + " 刚刚说：「" + myMsg + "」\n请让 1~2 位市民顺着 ta 的话自然接茬（每条 10~28 字，口语不加句号），有来有回不围攻玩家。\n"))
                + "只输出 JSON 数组：[{\"who\":\"市民名\",\"text\":\"内容\"}]";
            turns.Add(u);

            string sysP = "你在写《Paralives》亲近市民玩完剧本杀后的轻松热闹复盘聊天，有来有回、尊重人设。";
            string reply = null;
            yield return JbCallWithRetry(sysP, turns, gen, delegate (string r) { reply = r; });
            if (gen != jbGameGen) yield break;
            jbBusy = false;
            jbBusyLabel = "";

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
                            JbPlayer fp = null;
                            for (int k = 0; k < jbPlayers.Count; k++)
                                if (!jbPlayers[k].isMe && (jbPlayers[k].name == who || who.Contains(jbPlayers[k].name))) { fp = jbPlayers[k]; break; }
                            if (fp != null) { JbAddLog(false, false, fp, "赛后", tx); added++; }
                        }
                    }
                }
                catch { }
            }
            if (added > 0 && string.IsNullOrEmpty(myMsg)) jbAfterTalkDone = true;
            else if (added == 0) jbErr = "复盘接口空回，请再点一次";
        }

        private string JbCleanOneLine(string reply, string speakerName, string fallback)
        {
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
            if (string.IsNullOrEmpty(line)) return fallback;
            if (line.StartsWith(speakerName + "：") || line.StartsWith(speakerName + ":"))
                line = line.Substring(speakerName.Length + 1).Trim();
            return line;
        }

        // ================= 轻量级 Markdown → Unity RichText 渲染引擎 =================
        private static string JbColorHex(Color c)
        {
            return "#" + Mathf.Clamp(Mathf.RoundToInt(c.r * 255f), 0, 255).ToString("X2")
                + Mathf.Clamp(Mathf.RoundToInt(c.g * 255f), 0, 255).ToString("X2")
                + Mathf.Clamp(Mathf.RoundToInt(c.b * 255f), 0, 255).ToString("X2");
        }

        // 把行内 Markdown（**加粗**、*斜体*、`高亮`、【标签】）安全转为 Unity RichText
        private string JbMdInline(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string accHex = JbColorHex(WxAcc);
            string codeHex = darkMode ? "#F5B958" : "#B45309";
            StringBuilder sb = new StringBuilder(s.Length + 32);
            int i = 0, n = s.Length;
            while (i < n)
            {
                char c = s[i];
                if (c == '<') { sb.Append("＜"); i++; continue; }
                if (c == '>') { sb.Append("＞"); i++; continue; }
                if (c == '*' && i + 1 < n && s[i + 1] == '*')
                {
                    int end = s.IndexOf("**", i + 2, StringComparison.Ordinal);
                    if (end > i + 2)
                    {
                        sb.Append("<b>").Append(JbMdInline(s.Substring(i + 2, end - i - 2))).Append("</b>");
                        i = end + 2;
                        continue;
                    }
                }
                if (c == '`')
                {
                    int end = s.IndexOf('`', i + 1);
                    if (end > i + 1)
                    {
                        sb.Append("<b><color=").Append(codeHex).Append(">")
                          .Append(s.Substring(i + 1, end - i - 1).Replace("<", "＜").Replace(">", "＞"))
                          .Append("</color></b>");
                        i = end + 1;
                        continue;
                    }
                }
                if (c == '*')
                {
                    int end = s.IndexOf('*', i + 1);
                    if (end > i + 1 && s[end - 1] != ' ')
                    {
                        sb.Append("<i>").Append(JbMdInline(s.Substring(i + 1, end - i - 1))).Append("</i>");
                        i = end + 1;
                        continue;
                    }
                }
                if (c == '【')
                {
                    int end = s.IndexOf('】', i + 1);
                    if (end > i + 1 && end - i <= 22)
                    {
                        sb.Append("<b><color=").Append(accHex).Append(">")
                          .Append(s.Substring(i, end - i + 1).Replace("<", "＜").Replace(">", "＞"))
                          .Append("</color></b>");
                        i = end + 1;
                        continue;
                    }
                }
                sb.Append(c);
                i++;
            }
            return sb.ToString();
        }

        private GUIStyle JbRichStyle(int size, Color c, bool bold)
        {
            GUIStyle s = St(size, c, TextAnchor.UpperLeft, true);
            s.richText = true;
            if (bold) s.fontStyle = FontStyle.Bold;
            return s;
        }

        private float JbCalcMdHeight(string md, float w, int baseSize)
        {
            if (string.IsNullOrEmpty(md)) return 18f;
            string[] lines = md.Replace("\r", "").Split('\n');
            GUIStyle h1 = JbRichStyle(baseSize + 2, WxAcc, true);
            GUIStyle h2 = JbRichStyle(baseSize + 1, WxAcc, true);
            GUIStyle pSt = JbRichStyle(baseSize, WxInk, false);
            GUIStyle qSt = JbRichStyle(Mathf.Max(11, baseSize - 1), WxSub, false);

            float total = 0f;
            for (int i = 0; i < lines.Length; i++)
            {
                string ln = lines[i].Trim();
                if (ln.Length == 0) { total += 6f; continue; }
                if (ln == "---" || ln == "***") { total += 10f; continue; }
                if (ln.StartsWith("### "))
                    total += h2.CalcHeight(new GUIContent(JbMdInline(ln.Substring(4))), w) + 4f;
                else if (ln.StartsWith("## "))
                    total += h2.CalcHeight(new GUIContent(JbMdInline(ln.Substring(3))), w) + 5f;
                else if (ln.StartsWith("# "))
                    total += h1.CalcHeight(new GUIContent(JbMdInline(ln.Substring(2))), w) + 8f;
                else if (ln.StartsWith("> "))
                    total += qSt.CalcHeight(new GUIContent(JbMdInline(ln.Substring(2))), Mathf.Max(40f, w - 18f)) + 10f;
                else if (ln.StartsWith("- ") || ln.StartsWith("* "))
                    total += pSt.CalcHeight(new GUIContent("• " + JbMdInline(ln.Substring(2))), Mathf.Max(40f, w - 10f)) + 3f;
                else
                    total += pSt.CalcHeight(new GUIContent(JbMdInline(ln)), w) + 4f;
            }
            return Mathf.Max(18f, total);
        }

        private void JbDrawMd(Rect r, string md, int baseSize, Color textColor)
        {
            if (string.IsNullOrEmpty(md)) return;
            string[] lines = md.Replace("\r", "").Split('\n');
            GUIStyle h1 = JbRichStyle(baseSize + 2, WxAcc, true);
            GUIStyle h2 = JbRichStyle(baseSize + 1, WxAcc, true);
            GUIStyle pSt = JbRichStyle(baseSize, textColor, false);
            GUIStyle qSt = JbRichStyle(Mathf.Max(11, baseSize - 1), WxSub, false);

            float y = r.y;
            for (int i = 0; i < lines.Length; i++)
            {
                string ln = lines[i].Trim();
                if (ln.Length == 0) { y += 6f; continue; }
                if (ln == "---" || ln == "***")
                {
                    ApFill(new Rect(r.x, y + 4f, r.width, 1f), 0.5f, WxLine);
                    y += 10f;
                    continue;
                }
                if (ln.StartsWith("### "))
                {
                    string rich = JbMdInline(ln.Substring(4));
                    float lh = h2.CalcHeight(new GUIContent(rich), r.width);
                    GUI.Label(new Rect(r.x, y, r.width, lh + 2f), rich, h2);
                    y += lh + 4f;
                }
                else if (ln.StartsWith("## "))
                {
                    string rich = JbMdInline(ln.Substring(3));
                    float lh = h2.CalcHeight(new GUIContent(rich), r.width);
                    GUI.Label(new Rect(r.x, y, r.width, lh + 2f), rich, h2);
                    y += lh + 5f;
                }
                else if (ln.StartsWith("# "))
                {
                    string rich = JbMdInline(ln.Substring(2));
                    float lh = h1.CalcHeight(new GUIContent(rich), r.width);
                    GUI.Label(new Rect(r.x, y, r.width, lh + 2f), rich, h1);
                    ApFill(new Rect(r.x, y + lh + 3f, r.width, 1f), 0.5f, new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.28f));
                    y += lh + 8f;
                }
                else if (ln.StartsWith("> "))
                {
                    string rich = JbMdInline(ln.Substring(2));
                    float lh = qSt.CalcHeight(new GUIContent(rich), Mathf.Max(40f, r.width - 18f));
                    ApFill(new Rect(r.x, y, r.width, lh + 6f), 6f,
                        darkMode ? new Color(1f, 1f, 1f, 0.05f) : new Color(0f, 0f, 0f, 0.035f));
                    ApFill(new Rect(r.x + 2f, y + 2f, 3f, lh + 2f), 1.5f, WxAcc);
                    GUI.Label(new Rect(r.x + 12f, y + 3f, r.width - 16f, lh + 2f), rich, qSt);
                    y += lh + 10f;
                }
                else if (ln.StartsWith("- ") || ln.StartsWith("* "))
                {
                    string rich = "• " + JbMdInline(ln.Substring(2));
                    float lh = pSt.CalcHeight(new GUIContent(rich), Mathf.Max(40f, r.width - 10f));
                    GUI.Label(new Rect(r.x + 6f, y, r.width - 10f, lh + 2f), rich, pSt);
                    y += lh + 3f;
                }
                else
                {
                    string rich = JbMdInline(ln);
                    float lh = pSt.CalcHeight(new GUIContent(rich), r.width);
                    GUI.Label(new Rect(r.x, y, r.width, lh + 2f), rich, pSt);
                    y += lh + 4f;
                }
            }
        }

        // 右上角平板/手机模式切换 + 尺寸调节按钮（返回已占用的宽度，方便左侧继续排其他按钮）
        private float DrawJbWindowControls(float top, float rightX)
        {
            if (jbTabletMode)
            {
                string[] szNames = new string[] { "中", "大", "超大" };
                string szLbl = "平板·" + szNames[Mathf.Clamp(jbTabletSizeIdx, 0, 2)];
                float modeW = 46f;
                float szW = 62f;
                Rect modeR = new Rect(rightX - modeW, top + 10f, modeW, 26f);
                Rect szR = new Rect(modeR.x - szW - 6f, top + 10f, szW, 26f);

                ApFill(szR, 13f, new Color(WxAcc.r, WxAcc.g, WxAcc.b, darkMode ? 0.22f : 0.14f));
                GUI.Label(szR, szLbl, St(10, WxAcc, TextAnchor.MiddleCenter, true));
                if (GUI.Button(szR, GUIContent.none, GUIStyle.none)) CycleTabletSize();

                ApFill(modeR, 13f, darkMode ? new Color(1f, 1f, 1f, 0.10f) : new Color(0f, 0f, 0f, 0.06f));
                GUI.Label(modeR, "切手机", St(10, WxSub, TextAnchor.MiddleCenter, true));
                if (GUI.Button(modeR, GUIContent.none, GUIStyle.none)) jbTabletMode = false;

                return modeW + szW + 12f;
            }
            else
            {
                float tabW = 50f;
                Rect tabR = new Rect(rightX - tabW, top + 10f, tabW, 26f);
                ApFill(tabR, 13f, new Color(WxAcc.r, WxAcc.g, WxAcc.b, darkMode ? 0.22f : 0.14f));
                GUI.Label(tabR, "切平板", St(10, WxAcc, TextAnchor.MiddleCenter, true));
                if (GUI.Button(tabR, GUIContent.none, GUIStyle.none))
                {
                    jbTabletMode = true;
                    jbTabPosX = -1f;
                    jbTabPosY = -1f;
                }
                return tabW + 6f;
            }
        }

        // ================= 绘制「剧本杀」页面（page 34 · 支持平板双栏 & 手机单栏） =================
        private void DrawJubenshaPage(float top)
        {
            ApBg();
            BuildAppUi();
            ApiEnsureStyles();

            float fullW = PanelRect.width > 10f ? PanelRect.width : PW;
            float fullH = PanelRect.height > 10f ? PanelRect.height : H;
            bool isTab = fullW >= 600f;
            float px = PanelRect.x + PAD;
            float pw = fullW - PAD * 2f;

            if (jbStage == 0)
            {
                DrawJbLobby(top, px, pw, fullH, isTab);
                return;
            }
            if (jbStage == 5)
            {
                DrawJbQuizStage(top, px, pw, fullH, isTab);
                return;
            }
            if (!isTab && jbModal > 0)
            {
                DrawJbModalView(top, px, pw, fullH);
                return;
            }

            string sub = (jbStage == 1) ? "阶段 1 · 读本与自我介绍"
                : (jbStage == 2 ? ("阶段 2 · " + (jbSearchRound == 1 ? "一搜" : "二搜") + "盘问（个人行动点 " + jbApLeft + "）")
                : (jbStage == 3 ? "阶段 3 · 最终投票指凶" : "已揭晓真相 · 赛后复盘"));
            ApBack(top + 6f, jbCur != null ? jbCur.title : "剧本杀", sub, delegate { page = 0; });

            // 右上角：平板尺寸调节 + 切手机/平板 + 重开（4 秒二次确认）+ 手机模式下「我的剧本」
            float usedR = DrawJbWindowControls(top, px + pw);
            bool rstArm = Time.realtimeSinceStartup < jbResetConfirmUntil;
            float rstW = rstArm ? 62f : 40f;
            if (!isTab)
            {
                Rect scR = new Rect(px + pw - usedR - 64f, top + 10f, 64f, 26f);
                ApFill(scR, 13f, new Color(WxAcc.r, WxAcc.g, WxAcc.b, darkMode ? 0.22f : 0.14f));
                GUI.Label(scR, "我的剧本", St(10, WxAcc, TextAnchor.MiddleCenter, true));
                if (GUI.Button(scR, GUIContent.none, GUIStyle.none)) { jbModal = 1; jbModalScroll = Vector2.zero; }
                usedR += 70f;
            }
            Rect rstR = new Rect(px + pw - usedR - rstW, top + 10f, rstW, 26f);
            ApFill(rstR, 13f, rstArm
                ? new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.22f)
                : (darkMode ? new Color(1f, 1f, 1f, 0.10f) : new Color(0f, 0f, 0f, 0.06f)));
            GUI.Label(rstR, rstArm ? "确认重开?" : "重开", St(10, rstArm ? WxAcc : WxSub, TextAnchor.MiddleCenter, true));
            if (GUI.Button(rstR, GUIContent.none, GUIStyle.none))
            {
                if (jbStage == 4 || rstArm) { jbResetConfirmUntil = 0f; JbResetToLobby(); return; }
                jbResetConfirmUntil = Time.realtimeSinceStartup + 4f;
            }

            // 平板双栏：左列 57% 讨论桌面，右列 41% 常驻「我的剧本 / 证物本 / 搜证」面板！
            float colGap = 14f;
            float leftW = isTab ? Mathf.Floor((pw - colGap) * 0.57f) : pw;
            float rightX = px + leftW + colGap;
            float rightW = isTab ? (pw - leftW - colGap) : 0f;

            // 1) 4 人席位条
            float stripY = top + 54f;
            float stripH = 58f;
            ApCard(new Rect(px, stripY, leftW, stripH));
            float slotW = (leftW - 12f) / Mathf.Max(1, jbPlayers.Count);
            for (int i = 0; i < jbPlayers.Count; i++)
            {
                JbPlayer p = jbPlayers[i];
                float sx = px + 6f + i * slotW;
                float avD = 30f;
                float avX = Mathf.Round(sx + (slotW - avD) * 0.5f);
                float avY = Mathf.Round(stripY + 5f);
                Rect avR = new Rect(avX, avY, avD, avD);
                bool speaking = (jbStage == 1 && i == jbTurnIdx);
                if (p.isMe) DrawWxAvatar(avR, null, p.name);
                else WxAvatarCircle(avR, p.ch, WxFloat);
                if (speaking)
                {
                    Color oc = GUI.color;
                    GUI.color = WxAcc;
                    GUI.DrawTexture(new Rect(avX - 2f, avY - 2f, avD + 4f, avD + 4f), GetUcSpeakerRingTex());
                    GUI.color = oc;
                }
                string rn = p.role.roleName.Contains("·") ? p.role.roleName.Substring(p.role.roleName.IndexOf('·') + 1) : p.role.roleName;
                string lbl = (jbStage == 4 && p.role.isKiller) ? (p.name + "[凶]") : (WxClip(p.name, isTab ? 6 : 4) + "·" + WxClip(rn, isTab ? 4 : 3));
                GUI.Label(new Rect(sx, stripY + 37f, slotW, 18f), lbl,
                    St(11, (jbStage == 4 && p.role.isKiller) ? WxAcc : (speaking ? WxAcc : WxInk), TextAnchor.MiddleCenter, speaking));
            }

            // 2) 讨论与证物流（支持 Markdown 富文本渲染；阶段 1 自我介绍 / 阶段 2 盘案 / 阶段 4 赛后复盘输入框均随字数自动叠高）
            float jbInH = 38f;
            if (jbStage == 1 && !jbWaitingRead && !jbBusy && jbTurnIdx >= 0 && jbTurnIdx < jbPlayers.Count && jbPlayers[jbTurnIdx].isMe)
                jbInH = ApCalcAutoInputH(jbInput, leftW - 56f - 46f - 38f, 38f, 96f);
            else if (jbStage == 2)
                jbInH = ApCalcAutoInputH(jbInput, leftW - 46f - 54f - 38f, 38f, 96f);
            else if (jbStage == 4)
                jbInH = ApCalcAutoInputH(jbInput, leftW - 60f - 34f, 36f, 92f);
            float footH = (jbStage == 2) ? (58f + jbInH)
                : ((jbStage == 4) ? (58f + jbInH)
                : ((jbStage == 3) ? 102f : (22f + jbInH)));
            float feedTop = stripY + stripH + 8f;
            float feedH = PanelRect.y + fullH - feedTop - footH - 16f;
            if (feedH < 90f) feedH = 90f;
            Rect feedR = new Rect(px, feedTop, leftW, feedH);
            float cw = leftW - 8f;

            float contentH = 8f;
            float[] hs = new float[jbLogs.Count];
            for (int i = 0; i < jbLogs.Count; i++)
            {
                JbLog l = jbLogs[i];
                if (l.isSystem)
                {
                    float h = Mathf.Max(32f, JbCalcMdHeight(l.text, cw - 28f, 13) + 14f);
                    hs[i] = h;
                    contentH += h + 6f;
                }
                else
                {
                    float h = Mathf.Max(22f, JbCalcMdHeight(l.text, cw - 54f, 14) + 6f) + 30f;
                    hs[i] = h;
                    contentH += h + 8f;
                }
            }
            if (jbBusy) contentH += 26f;

            if (jbScrollBottom)
            {
                jbFeedScroll.y = Mathf.Max(0f, contentH - feedH);
                jbScrollBottom = false;
            }
            jbFeedScroll = DragScroll("jbfeed", feedR, jbFeedScroll, contentH);
            jbFeedScroll = GUI.BeginScrollView(feedR, jbFeedScroll,
                new Rect(0f, 0f, cw, contentH), false, false, GUIStyle.none, GUIStyle.none);

            float y = 4f;
            for (int i = 0; i < jbLogs.Count; i++)
            {
                JbLog l = jbLogs[i];
                float h = hs[i];
                if (l.isSystem)
                {
                    Color bg = l.isClue
                        ? new Color(0.92f, 0.58f, 0.16f, darkMode ? 0.22f : 0.14f)
                        : (darkMode ? new Color(1f, 1f, 1f, 0.06f) : new Color(0f, 0f, 0f, 0.04f));
                    ApFill(new Rect(4f, y, cw - 8f, h), 10f, bg);
                    JbDrawMd(new Rect(14f, y + 6f, cw - 28f, h - 10f), l.text, 13, l.isClue ? WxInk : WxSub);
                    y += h + 6f;
                }
                else
                {
                    ApCard(new Rect(0f, y, cw, h));
                    Rect av = new Rect(10f, y + 10f, 28f, 28f);
                    if (l.isDm)
                    {
                        ApFill(av, 14f, new Color(0.88f, 0.52f, 0.16f, 0.22f));
                        GUI.Label(av, "DM", St(10, new Color(0.88f, 0.52f, 0.16f, 1f), TextAnchor.MiddleCenter, true));
                    }
                    else if (l.isMe) DrawWxAvatar(av, null, l.speaker);
                    else WxAvatarCircle(av, l.ch, WxFloat);
                    GUI.Label(new Rect(44f, y + 7f, cw - 126f, 18f), l.speaker,
                        St(13, l.isDm ? new Color(0.88f, 0.52f, 0.16f, 1f) : (l.isMe ? WxAcc : WxInk), TextAnchor.MiddleLeft, true));
                    if (!string.IsNullOrEmpty(l.tag))
                    {
                        Rect tr = new Rect(cw - 82f, y + 8f, 72f, 17f);
                        ApFill(tr, 8f, l.isOoc
                            ? new Color(WxAcc.r, WxAcc.g, WxAcc.b, darkMode ? 0.22f : 0.14f)
                            : (darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.05f)));
                        GUI.Label(tr, WxClip(l.tag, 6), St(10, l.isOoc ? WxAcc : WxSub, TextAnchor.MiddleCenter, l.isOoc));
                    }
                    JbDrawMd(new Rect(44f, y + 27f, cw - 54f, h - 29f), l.text, 14, WxInk);
                    y += h + 8f;
                }
            }
            if (jbBusy)
                GUI.Label(new Rect(10f, y + 2f, cw - 20f, 20f),
                    (string.IsNullOrEmpty(jbBusyLabel) ? "思考中" : jbBusyLabel) + "…",
                    St(11, WxSub, TextAnchor.MiddleLeft, false));
            GUI.EndScrollView();

            // 3) 底部互动区
            float fy = feedTop + feedH + 8f;
            if (!string.IsNullOrEmpty(jbErr))
                GUI.Label(new Rect(px, fy - 18f, leftW, 16f), jbErr, St(10, WxAcc, TextAnchor.MiddleLeft, false));

            if (jbStage == 1)
            {
                if (jbWaitingRead)
                {
                    if (isTab)
                    {
                        ApButton(new Rect(px, fy + 6f, leftW, 40f), "我已读完右侧剧本 · 开始自我介绍", delegate
                        {
                            jbWaitingRead = false;
                            JbAdvanceIntroTurn();
                        }, true);
                    }
                    else
                    {
                        float hw = (leftW - 8f) * 0.5f;
                        ApButton(new Rect(px, fy + 6f, hw, 40f), "先看我的剧本", delegate
                        {
                            jbModal = 1;
                            jbModalScroll = Vector2.zero;
                        }, false);
                        ApButton(new Rect(px + hw + 8f, fy + 6f, hw, 40f), "读完了 · 开始介绍", delegate
                        {
                            jbWaitingRead = false;
                            JbAdvanceIntroTurn();
                        }, true);
                    }
                }
                else
                {
                    bool myIntro = (!jbBusy && jbTurnIdx >= 0 && jbTurnIdx < jbPlayers.Count && jbPlayers[jbTurnIdx].isMe);
                    if (myIntro)
                    {
                        float btnW = 56f, skipW = 46f;
                        Rect inR = new Rect(px, fy + 6f, leftW - btnW - skipW - 12f, jbInH);
                        bool enter;
                        ApDrawAutoInput(inR, "jbin1", ref jbInput, "简短自我介绍（藏秘密）…", 300, 38f, !string.IsNullOrEmpty(jbInput), out enter);
                        float bY = fy + 6f + jbInH - 38f;
                        ApButton(new Rect(inR.xMax + 6f, bY, btnW, 38f), "发言", delegate { JbSubmitMyIntro(false); }, true);
                        ApButton(new Rect(inR.xMax + 6f + btnW + 6f, bY, skipW, 38f), "跳过", delegate { JbSubmitMyIntro(true); }, false);
                        if (enter && !string.IsNullOrEmpty(jbInput)) JbSubmitMyIntro(false);
                    }
                    else
                    {
                        ApCard(new Rect(px, fy + 6f, leftW, 38f));
                        GUI.Label(new Rect(px, fy + 6f, leftW, 38f),
                            jbBusy ? (jbBusyLabel + "…") : "等待开场介绍…",
                            St(12, WxSub, TextAnchor.MiddleCenter, false));
                    }
                }
            }
            else if (jbStage == 2)
            {
                int foundCnt = 0;
                for (int i = 0; i < jbCur.clues.Count; i++)
                    if (jbCur.clues[i].found && (!jbCur.clues[i].hidden || jbCur.clues[i].hiddenByMe)) foundCnt++;
                float w4 = (leftW - 18f) / 4f;
                ApButton(new Rect(px, fy, w4, 28f), (jbSearchRound == 1 ? "一搜(" : "二搜(") + jbApLeft + ")", delegate
                {
                    if (!jbBusy)
                    {
                        if (isTab) { jbSideTab = 2; jbSideScroll = Vector2.zero; }
                        else { jbModal = 3; jbModalScroll = Vector2.zero; }
                    }
                }, !jbBusy && jbApLeft > 0);
                ApButton(new Rect(px + (w4 + 6f), fy, w4, 28f), "证物(" + foundCnt + ")", delegate
                {
                    if (isTab) { jbSideTab = 1; jbSideScroll = Vector2.zero; }
                    else { jbModal = 2; jbModalScroll = Vector2.zero; }
                }, false);
                ApButton(new Rect(px + (w4 + 6f) * 2f, fy, w4, 28f), "DM控场", delegate
                {
                    if (!jbBusy) { jbTurnsSinceDm = 0; StartCoroutine(JbDmGuideCo("", jbGameGen)); }
                }, !jbBusy);
                ApButton(new Rect(px + (w4 + 6f) * 3f, fy, w4, 28f), "去指凶", delegate
                {
                    if (!jbBusy)
                    {
                        jbStage = 3;
                        JbAddLog(true, false, null, "", "进入最终指凶阶段！请点选你认定的真凶：");
                    }
                }, true);

                float iy = fy + 36f;
                float oocW = 46f;
                float btnW = 54f;
                Rect oocR = new Rect(px, iy + jbInH - 36f, oocW, 34f);
                ApFill(oocR, 17f, jbOocMode
                    ? new Color(WxAcc.r, WxAcc.g, WxAcc.b, darkMode ? 0.28f : 0.18f)
                    : (darkMode ? new Color(1f, 1f, 1f, 0.10f) : new Color(0f, 0f, 0f, 0.06f)));
                GUI.Label(oocR, jbOocMode ? "皮下" : "戏内", St(11, jbOocMode ? WxAcc : WxSub, TextAnchor.MiddleCenter, true));
                if (GUI.Button(oocR, GUIContent.none, GUIStyle.none)) jbOocMode = !jbOocMode;

                Rect inR = new Rect(oocR.xMax + 6f, iy, leftW - oocW - btnW - 12f, jbInH);
                bool enter;
                ApDrawAutoInput(inR, "jbin2", ref jbInput,
                    jbOocMode ? "皮下闲聊一句…" : "点名质问角色或问探长…", 400, 38f, !jbBusy && !string.IsNullOrEmpty(jbInput), out enter);
                ApButton(new Rect(inR.xMax + 6f, iy + jbInH - 38f, btnW, 38f), "发言", delegate { JbSubmitDiscussion(); }, !jbBusy);
                if (enter && !jbBusy && !string.IsNullOrEmpty(jbInput)) JbSubmitDiscussion();
            }
            else if (jbStage == 3)
            {
                if (jbBusy)
                {
                    ApCard(new Rect(px, fy + 26f, leftW, 40f));
                    GUI.Label(new Rect(px, fy + 26f, leftW, 40f), "正在收集指凶投票（" + jbBusyLabel + "）…",
                        St(12, WxSub, TextAnchor.MiddleCenter, false));
                }
                else
                {
                    GUI.Label(new Rect(px + 2f, fy, leftW - 74f, 18f), "点选你指认的真凶：",
                        St(11, WxSub, TextAnchor.MiddleLeft, false));
                    Rect bkR = new Rect(px + leftW - 66f, fy - 2f, 66f, 22f);
                    ApFill(bkR, 11f, darkMode ? new Color(1f, 1f, 1f, 0.10f) : new Color(0f, 0f, 0f, 0.06f));
                    GUI.Label(bkR, "再盘一会", St(10, WxSub, TextAnchor.MiddleCenter, true));
                    if (GUI.Button(bkR, GUIContent.none, GUIStyle.none)) jbStage = 2;

                    List<JbPlayer> cands = new List<JbPlayer>();
                    for (int i = 0; i < jbPlayers.Count; i++) if (!jbPlayers[i].isMe) cands.Add(jbPlayers[i]);
                    float bw = (leftW - 12f) / 3f;
                    for (int i = 0; i < cands.Count; i++)
                    {
                        JbPlayer tg = cands[i];
                        ApButton(new Rect(px + i * (bw + 6f), fy + 26f, bw, 38f), WxClip(tg.name, 5),
                            delegate { JbCastMyVote(tg); }, false);
                    }
                }
            }
            else if (jbStage == 4)
            {
                float btnW = 60f;
                Rect inR = new Rect(px, fy + 2f, leftW - btnW - 8f, jbInH);
                bool enter;
                ApDrawAutoInput(inR, "jbin4", ref jbInput, "赛后复盘吐槽，市民会接茬…", 300, 36f, !jbBusy && !string.IsNullOrEmpty(jbInput), out enter);
                ApButton(new Rect(inR.xMax + 8f, fy + 2f + jbInH - 36f, btnW, 36f), "发送", delegate { JbSubmitAfterChat(); }, !jbBusy);
                if (enter && !jbBusy && !string.IsNullOrEmpty(jbInput)) JbSubmitAfterChat();

                float actRowY = fy + jbInH + 8f;
                JbPlayer meP = JbMe();
                bool hasQuizArc = meP != null && !string.IsNullOrEmpty(meP.dmReason);
                int btnCnt = hasQuizArc ? 4 : 3;
                float bw4 = (leftW - 6f * (btnCnt - 1)) / btnCnt;
                int bIdx = 0;
                ApButton(new Rect(px + (bw4 + 6f) * (bIdx++), actRowY, bw4, 38f),
                    jbBusy ? "回复中…" : (jbAfterTalkDone ? "再听复盘" : "听市民复盘"),
                    delegate { if (!jbBusy) StartCoroutine(JbAfterTalkCo("", jbGameGen)); }, !jbBusy && !jbAfterTalkDone);
                if (hasQuizArc)
                {
                    ApButton(new Rect(px + (bw4 + 6f) * (bIdx++), actRowY, bw4, 38f),
                        jbModal == 5 ? "收起档案" : "心测档案",
                        delegate
                        {
                            jbModal = (jbModal == 5) ? 0 : 5;
                            jbModalScroll = Vector2.zero;
                            jbSideScroll = Vector2.zero;
                        }, false);
                }
                string mLbl = jbMemoBusy ? "写入中…" : (jbMemoSaved ? "已写入 ✓" : "写入记忆");
                ApButton(new Rect(px + (bw4 + 6f) * (bIdx++), actRowY, bw4, 38f), mLbl, delegate
                {
                    if (jbMemoBusy || jbMemoSaved) return;
                    jbMemoBusy = true;
                    List<AssetCharacter> cs = new List<AssetCharacter>();
                    for (int i = 0; i < jbPlayers.Count; i++)
                        if (!jbPlayers[i].isMe && jbPlayers[i].ch != null) cs.Add(jbPlayers[i].ch);
                    string tr = "剧本：《" + jbCur.title + "》\n真相：" + jbCur.truth + "\n" + JbBuildRecentTranscript(14);
                    StartCoroutine(GameSaveMatchMemoryCo("剧本杀", cs, tr, delegate (bool ok, string msg)
                    {
                        jbMemoBusy = false;
                        if (ok) { jbMemoSaved = true; JbAddLog(true, false, null, "", msg); }
                        else jbErr = msg;
                    }));
                }, false);
                ApButton(new Rect(px + (bw4 + 6f) * (bIdx++), actRowY, bw4, 38f), "再来一局", delegate { JbResetToLobby(); }, true);
            }

            // 4) 平板右侧常驻副屏：一边看 Markdown 剧本/证物/搜证，一边在左侧盘案！
            if (isTab)
            {
                float sideTop = stripY;
                float sideH = PanelRect.y + fullH - sideTop - 16f;
                int foundCnt = 0;
                for (int i = 0; i < jbCur.clues.Count; i++)
                    if (jbCur.clues[i].found && (!jbCur.clues[i].hidden || jbCur.clues[i].hiddenByMe)) foundCnt++;

                ApSeg(new Rect(rightX, sideTop, rightW, 30f),
                    new string[] { "我的剧本", "证物(" + foundCnt + ")", (jbSearchRound == 1 ? "一搜(" : "二搜(") + jbApLeft + ")" },
                    jbSideTab, delegate (int idx) { jbModal = (jbModal == 5) ? 0 : jbModal; jbSideTab = idx; jbSideScroll = Vector2.zero; });

                Rect sideView = new Rect(rightX, sideTop + 38f, rightW, Mathf.Max(120f, sideH - 38f));
                if (jbModal == 4 && jbPendingClue != null)
                {
                    DrawJbPendingCluePanel(sideView);
                }
                else if (jbModal == 5 && jbStage == 4)
                {
                    DrawJbQuizArchivePanel(sideView, ref jbSideScroll, "jbside5");
                }
                else
                {
                    int subMode = (jbSideTab == 0) ? 1 : (jbSideTab == 1 ? 2 : 3);
                    DrawJbSubPanelBody(subMode, sideView, ref jbSideScroll, "jbside");
                }
            }
        }

        // 手机模式全屏子弹层（平板模式下直接嵌入右侧常驻栏，不用来回切页！）
        private void DrawJbModalView(float top, float px, float pw, float fullH)
        {
            string title = (jbModal == 1) ? "我的专属剧本"
                : (jbModal == 2 ? "证物本"
                : (jbModal == 3 ? ("选择搜证地点 · " + (jbSearchRound == 1 ? "一搜" : "二搜"))
                : (jbModal == 5 ? "赛后揭秘 · 全员心测档案" : "发现一条新证物")));
            string sub = (jbModal == 1) ? "仅你本人可见 · 记得藏好秘密"
                : (jbModal == 2 ? "公开证物全员可见 · 私藏证物仅你可见"
                : (jbModal == 3 ? ("剩余行动点：" + jbApLeft + " · 搜完后市民也会行动")
                : (jbModal == 5 ? "真相已大白 · 偷看大家开场私密答卷与 DM 判词" : "目前仅你一人看见 · 请决定去留")));
            ApBack(top + 6f, title, sub, delegate
            {
                if (jbModal == 4) JbResolvePendingClue(true);
                else jbModal = 0;
            });

            float viewTop = top + 60f;
            float viewH = PanelRect.y + fullH - viewTop - 16f;
            Rect view = new Rect(px, viewTop, pw, viewH);
            if (jbModal == 4 && jbPendingClue != null)
                DrawJbPendingCluePanel(view);
            else if (jbModal == 5 && jbStage == 4)
                DrawJbQuizArchivePanel(view, ref jbModalScroll, "jbmod5");
            else
                DrawJbSubPanelBody(jbModal, view, ref jbModalScroll, "jbmod");
        }

        // ================= 阶段 5：1v1 私密心测小黑屋 & 私密递本 =================
        private void DrawJbQuizStage(float top, float px, float pw, float fullH, bool isTab)
        {
            string dmTitle = (jbCur != null && !string.IsNullOrEmpty(jbCur.dmName)) ? jbCur.dmName : "主理警探";
            ApBack(top + 6f, "私密心测 · " + dmTitle,
                jbQuizAssigned ? "DM 私密递本 · 仅你本人可见（公屏绝不泄露）" : "1v1 独立小黑屋 · 答案与判词绝不公开",
                delegate { JbResetToLobby(); });
            float usedR = DrawJbWindowControls(top, px + pw);
            if (!jbBusy && !jbQuizAssigned)
            {
                float skipW = 70f;
                Rect skR = new Rect(px + pw - usedR - skipW, top + 10f, skipW, 26f);
                ApFill(skR, 13f, darkMode ? new Color(1f, 1f, 1f, 0.10f) : new Color(0f, 0f, 0f, 0.06f));
                GUI.Label(skR, "跳过心测", St(10, WxSub, TextAnchor.MiddleCenter, true));
                if (GUI.Button(skR, GUIContent.none, GUIStyle.none))
                {
                    JbAssignRolesRandomAndEnter(jbQuizPickedCitizens);
                    return;
                }
            }

            float viewTop = top + 60f;
            float viewH = Mathf.Max(160f, PanelRect.y + fullH - viewTop - 16f);

            if (jbBusy)
            {
                float bw = isTab ? Mathf.Min(pw, 560f) : pw;
                float bx = px + Mathf.Floor((pw - bw) * 0.5f);
                float by = viewTop + Mathf.Max(28f, Mathf.Floor((viewH - 140f) * 0.35f));
                ApCard(new Rect(bx, by, bw, 138f));
                GUI.Label(new Rect(bx + 16f, by + 20f, bw - 32f, 24f),
                    "🔒 私密心测暗箱匹配中…", St(15, WxAcc, TextAnchor.MiddleCenter, true));
                GUI.Label(new Rect(bx + 16f, by + 54f, bw - 32f, 22f),
                    string.IsNullOrEmpty(jbBusyLabel) ? (dmTitle + " 正在核对全员答卷") : (jbBusyLabel + "…"),
                    St(12, WxInk, TextAnchor.MiddleCenter, false));
                GUI.Label(new Rect(bx + 16f, by + 84f, bw - 32f, 20f),
                    "三位市民在各自小黑屋独立作答，彼此绝不互通答案",
                    St(11, WxSub, TextAnchor.MiddleCenter, false));
                return;
            }

            // 平板模式下左右双栏铺满（左栏：剧本氛围档案 + 已记录潜意识碎片；右栏：当前题目 2x2 选项 / 私密递本）
            float colGap = 16f;
            float leftW = isTab ? Mathf.Floor((pw - colGap) * 0.38f) : 0f;
            float rightX = isTab ? (px + leftW + colGap) : px;
            float rightW = isTab ? (pw - leftW - colGap) : pw;

            if (isTab && jbCur != null)
            {
                Rect lView = new Rect(px, viewTop, leftW, viewH);
                float lcw = leftW - 8f;
                string dmIntro = !string.IsNullOrEmpty(jbCur.dmPersona)
                    ? jbCur.dmPersona
                    : "负责今晚案件的剧本主持，凭直觉与微表情为四位客人暗箱分本。";
                string card1Md = "**《" + jbCur.title + "》** · " + jbCur.style + "\n\n" + jbCur.intro + "\n\n---\n### " + dmTitle + "\n> " + dmIntro;
                float h1 = Mathf.Max(140f, JbCalcMdHeight(card1Md, lcw - 28f, 13) + 46f);

                StringBuilder fragSb = new StringBuilder();
                if (jbMyQuizAnswers.Count == 0)
                {
                    fragSb.Append("> 尚未落笔。请凭第一直觉回应右侧提问，答案仅用于暗箱匹配角色，全程严格保密。");
                }
                else
                {
                    for (int i = 0; i < jbMyQuizAnswers.Count; i++)
                    {
                        if (i > 0) fragSb.Append("\n\n");
                        fragSb.Append("- ").Append(jbMyQuizAnswers[i]);
                    }
                }
                string fragMd = fragSb.ToString();
                float h2 = Mathf.Max(92f, JbCalcMdHeight(fragMd, lcw - 28f, 13) + 42f);
                float lch = h1 + h2 + 24f;

                GUI.BeginScrollView(lView, Vector2.zero, new Rect(0f, 0f, lcw, Mathf.Max(viewH, lch)), false, false, GUIStyle.none, GUIStyle.none);
                ApCard(new Rect(0f, 4f, lcw, h1));
                GUI.Label(new Rect(14f, 14f, lcw - 28f, 20f), "🔒 小黑屋档案 · 严格保密", St(12, WxAcc, TextAnchor.MiddleLeft, true));
                JbDrawMd(new Rect(14f, 38f, lcw - 28f, h1 - 44f), card1Md, 13, WxInk);

                float fy2 = h1 + 14f;
                ApCard(new Rect(0f, fy2, lcw, h2));
                GUI.Label(new Rect(14f, fy2 + 10f, lcw - 28f, 20f),
                    "已记录的潜意识碎片（" + jbMyQuizAnswers.Count + "/3）", St(12, WxAcc, TextAnchor.MiddleLeft, true));
                JbDrawMd(new Rect(14f, fy2 + 34f, lcw - 28f, h2 - 40f), fragMd, 13, WxInk);
                GUI.EndScrollView();
            }

            Rect view = new Rect(rightX, viewTop, rightW, viewH);
            float cw = rightW - 8f;

            if (jbQuizAssigned)
            {
                JbPlayer me = JbMe();
                if (me == null || me.role == null) return;
                string reasonMd = "> " + (me.dmReason ?? "").Replace("\n", "\n> ");
                string bioMd = "**" + me.role.roleName + "**\n\n" + me.role.publicBio;
                float bioH = JbCalcMdHeight(bioMd, cw - 32f, 14);
                float rsnH = JbCalcMdHeight(reasonMd, cw - 32f, 14);
                float envH = Mathf.Max(180f, bioH + rsnH + 116f);
                float ch = envH + 96f;

                jbQuizScroll = DragScroll("jbquiz_done", view, jbQuizScroll, ch);
                jbQuizScroll = GUI.BeginScrollView(view, jbQuizScroll, new Rect(0f, 0f, cw, Mathf.Max(viewH, ch)), false, false, GUIStyle.none, GUIStyle.none);

                float y = isTab ? Mathf.Max(8f, Mathf.Floor((viewH - ch) * 0.28f)) : 8f;
                ApCard(new Rect(0f, y, cw, envH));
                Rect pillR = new Rect(16f, y + 14f, 190f, 22f);
                ApFill(pillR, 11f, new Color(WxAcc.r, WxAcc.g, WxAcc.b, darkMode ? 0.22f : 0.14f));
                GUI.Label(pillR, "🔒 私密递本 · 仅你本人可见", St(11, WxAcc, TextAnchor.MiddleCenter, true));

                GUI.Label(new Rect(16f, y + 46f, cw - 32f, 20f), dmTitle + " 压低声音把这本剧本推到你面前：", apSub);
                JbDrawMd(new Rect(16f, y + 70f, cw - 32f, bioH + 4f), bioMd, 14, WxInk);
                JbDrawMd(new Rect(16f, y + 82f + bioH, cw - 32f, rsnH + 8f), reasonMd, 14, WxInk);
                y += envH + 14f;

                ApButton(new Rect(0f, y, cw, 44f), "收下剧本 · 回到大厅入座", delegate
                {
                    JbEnterTableAfterAssign();
                }, true);
                GUIStyle hTip = St(11, WxSub, TextAnchor.UpperCenter, false);
                hTip.wordWrap = true;
                GUI.Label(new Rect(4f, y + 50f, cw - 8f, 34f),
                    "提示：入座后公屏只会公布角色名单，绝不公开你的心测答案和 DM 判词（破案后可去赛后复盘偷看全员档案）。", hTip);

                GUI.EndScrollView();
                return;
            }

            List<JbQuizQ> qs = JbGetScriptQuiz(jbCur);
            int idx = Mathf.Clamp(jbQuizStep, 0, Mathf.Max(0, qs.Count - 1));
            JbQuizQ curQ = qs[idx];

            GUIStyle qSt = St(isTab ? 15 : 14, WxInk, TextAnchor.UpperLeft, true);
            qSt.wordWrap = true;
            float qH = Mathf.Max(22f, qSt.CalcHeight(new GUIContent(curQ.question), cw - 32f) + 4f);
            float headerCardH = qH + 52f;

            GUIStyle optSt = St(13, WxInk, TextAnchor.MiddleLeft, false);
            optSt.wordWrap = true;
            bool useGrid2 = isTab && curQ.options.Length == 4 && cw >= 380f;
            float gridGap = 10f;
            float cellW = useGrid2 ? Mathf.Floor((cw - gridGap) * 0.5f) : cw;
            float[] optHs = new float[curQ.options.Length];
            float optsTotalH = 0f;
            if (useGrid2)
            {
                for (int r = 0; r < 2; r++)
                {
                    int i0 = r * 2, i1 = r * 2 + 1;
                    float rh0 = Mathf.Max(68f, optSt.CalcHeight(new GUIContent(curQ.options[i0]), cellW - 28f) + 26f);
                    float rh1 = Mathf.Max(68f, optSt.CalcHeight(new GUIContent(curQ.options[i1]), cellW - 28f) + 26f);
                    float rh = Mathf.Max(rh0, rh1);
                    optHs[i0] = rh;
                    optHs[i1] = rh;
                    optsTotalH += rh + gridGap;
                }
            }
            else
            {
                for (int i = 0; i < curQ.options.Length; i++)
                {
                    optHs[i] = Mathf.Max(44f, optSt.CalcHeight(new GUIContent(curQ.options[i]), cw - 28f) + 18f);
                    optsTotalH += optHs[i] + 8f;
                }
            }
            float chQ = headerCardH + optsTotalH + 92f;

            jbQuizScroll = DragScroll("jbquiz_q", view, jbQuizScroll, chQ);
            jbQuizScroll = GUI.BeginScrollView(view, jbQuizScroll, new Rect(0f, 0f, cw, Mathf.Max(viewH, chQ)), false, false, GUIStyle.none, GUIStyle.none);

            float qy = isTab ? Mathf.Max(6f, Mathf.Floor((viewH - chQ) * 0.22f)) : 6f;
            ApCard(new Rect(0f, qy, cw, headerCardH));
            GUI.Label(new Rect(16f, qy + 12f, cw - 120f, 20f),
                dmTitle + " 单独向你提问", St(12, WxAcc, TextAnchor.MiddleLeft, true));
            GUI.Label(new Rect(cw - 104f, qy + 12f, 88f, 20f),
                "第 " + (idx + 1) + " / " + qs.Count + " 题", St(11, WxSub, TextAnchor.MiddleRight, true));
            GUI.Label(new Rect(16f, qy + 38f, cw - 32f, qH), curQ.question, qSt);
            qy += headerCardH + 14f;

            if (useGrid2)
            {
                for (int r = 0; r < 2; r++)
                {
                    float rowH = optHs[r * 2];
                    for (int c = 0; c < 2; c++)
                    {
                        int oi = r * 2 + c;
                        string optTxt = curQ.options[oi];
                        float ox = c * (cellW + gridGap);
                        Rect or = new Rect(ox, qy, cellW, rowH);
                        ApFill(new Rect(or.x - 1f, or.y - 1f, or.width + 2f, or.height + 2f), 13f, WxLine);
                        ApFill(or, 12f, WxFloat);
                        GUI.Label(new Rect(ox + 14f, qy + 8f, cellW - 28f, rowH - 16f), optTxt, optSt);
                        if (GUI.Button(or, GUIContent.none, GUIStyle.none))
                        {
                            JbSubmitMyQuizAnswer(optTxt);
                            break;
                        }
                    }
                    qy += rowH + gridGap;
                }
            }
            else
            {
                for (int i = 0; i < curQ.options.Length; i++)
                {
                    string optTxt = curQ.options[i];
                    Rect or = new Rect(0f, qy, cw, optHs[i]);
                    ApFill(new Rect(or.x - 1f, or.y - 1f, or.width + 2f, or.height + 2f), 13f, WxLine);
                    ApFill(or, 12f, WxFloat);
                    GUI.Label(new Rect(14f, qy + 6f, cw - 28f, optHs[i] - 12f), optTxt, optSt);
                    if (GUI.Button(or, GUIContent.none, GUIStyle.none))
                    {
                        JbSubmitMyQuizAnswer(optTxt);
                        break;
                    }
                    qy += optHs[i] + 8f;
                }
            }

            qy += 6f;
            GUI.Label(new Rect(2f, qy, cw - 4f, 18f), "也可以不按选项，直接对 " + dmTitle + " 说出你的真实想法：", apGroup);
            qy += 22f;
            float sendW = 68f;
            Rect inR = new Rect(0f, qy, cw - sendW - 8f, 38f);
            ApField(inR, 19f, true);
            ApGhostTx(new Rect(inR.x + 12f, inR.y, inR.width - 24f, inR.height), "自由回答一句…", jbQuizCustomInput);
            bool enter = Event.current.type == EventType.KeyDown
                && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter);
            jbQuizCustomInput = GUI.TextField(new Rect(inR.x + 12f, inR.y + 8f, inR.width - 24f, 22f),
                jbQuizCustomInput ?? "", 120, apInput);
            ApButton(new Rect(inR.xMax + 8f, qy, sendW, 38f), "提交", delegate { JbSubmitMyQuizAnswer(jbQuizCustomInput); }, true);
            if (enter && !string.IsNullOrEmpty(jbQuizCustomInput)) { JbSubmitMyQuizAnswer(jbQuizCustomInput); Event.current.Use(); }

            GUI.EndScrollView();
        }

        // 赛后揭秘：展示全员私密心测答卷与 DM 的私密分角判词（仅 Stage 4 解锁）
        private void DrawJbQuizArchivePanel(Rect view, ref Vector2 scroll, string dragKey)
        {
            float cw = view.width - 8f;
            float ch = 12f;
            float[] hs = new float[jbPlayers.Count];
            for (int i = 0; i < jbPlayers.Count; i++)
            {
                JbPlayer p = jbPlayers[i];
                string body = "**私密心测答卷**\n" + (string.IsNullOrEmpty(p.quizAnswers) ? "（无记录）" : p.quizAnswers)
                    + "\n\n**DM 私密判词**\n> " + (string.IsNullOrEmpty(p.dmReason) ? "（随机分角）" : p.dmReason).Replace("\n", "\n> ");
                hs[i] = Mathf.Max(84f, JbCalcMdHeight(body, cw - 28f, 13) + 42f);
                ch += hs[i] + 10f;
            }
            scroll = DragScroll(dragKey, view, scroll, ch);
            scroll = GUI.BeginScrollView(view, scroll, new Rect(0f, 0f, cw, Mathf.Max(view.height, ch)), false, false, GUIStyle.none, GUIStyle.none);
            float y = 4f;
            for (int i = 0; i < jbPlayers.Count; i++)
            {
                JbPlayer p = jbPlayers[i];
                ApCard(new Rect(0f, y, cw, hs[i]));
                string head = p.name + "  →  " + p.role.roleName + (p.role.isKiller ? " [真凶]" : "");
                GUI.Label(new Rect(14f, y + 8f, cw - 28f, 20f), head,
                    St(13, p.role.isKiller ? new Color(0.92f, 0.28f, 0.34f, 1f) : WxAcc, TextAnchor.MiddleLeft, true));
                string body = "**私密心测答卷**\n" + (string.IsNullOrEmpty(p.quizAnswers) ? "（无记录）" : p.quizAnswers)
                    + "\n\n**DM 私密判词**\n> " + (string.IsNullOrEmpty(p.dmReason) ? "（随机分角）" : p.dmReason).Replace("\n", "\n> ");
                JbDrawMd(new Rect(14f, y + 32f, cw - 28f, hs[i] - 36f), body, 13, WxInk);
                y += hs[i] + 10f;
            }
            GUI.EndScrollView();
        }

        private void DrawJbPendingCluePanel(Rect view)
        {
            float cw = view.width;
            float cardH = Mathf.Max(136f, JbCalcMdHeight(jbPendingClue.detail, cw - 28f, 14) + 74f);
            Rect cardR = new Rect(view.x, view.y + 8f, cw, cardH);
            ApCard(cardR);
            GUI.Label(new Rect(cardR.x + 14f, cardR.y + 12f, cardR.width - 28f, 22f),
                "[" + jbPendingClue.place + "] " + jbPendingClue.title, St(14, WxAcc, TextAnchor.MiddleLeft, true));
            JbDrawMd(new Rect(cardR.x + 14f, cardR.y + 42f, cardR.width - 28f, cardH - 54f), jbPendingClue.detail, 14, WxInk);

            float by = cardR.yMax + 14f;
            float hw = (cw - 10f) * 0.5f;
            ApButton(new Rect(view.x, by, hw, 42f), "悄悄私藏（仅我可见）", delegate { JbResolvePendingClue(false); }, false);
            ApButton(new Rect(view.x + hw + 10f, by, hw, 42f), "甩到桌上公开", delegate { JbResolvePendingClue(true); }, true);
            GUIStyle tipSt = St(11, WxSub, TextAnchor.UpperCenter, false);
            tipSt.wordWrap = true;
            GUI.Label(new Rect(view.x + 6f, by + 50f, cw - 12f, 40f),
                "提示：若这条证物对你不利（你是真凶或不想暴露小秘密），可以选「悄悄私藏」；之后随时可在证物本补发公开。", tipSt);
        }

        // 统一绘制子面板内容：1=我的剧本(Markdown渲染) / 2=证物本 / 3=一搜二搜地点列表
        private void DrawJbSubPanelBody(int mode, Rect view, ref Vector2 scroll, string dragKey)
        {
            float cw = view.width - 8f;

            if (mode == 1)
            {
                JbPlayer me = JbMe();
                if (me == null || me.role == null) return;
                JbRoleDef r = me.role;
                string goalsMd = string.IsNullOrEmpty(r.goals)
                    ? (r.isKiller ? "- **主线**：隐藏真凶身份并逃脱指认" : "- **主线**：结合时间线与证物找出真凶")
                    : ("- " + r.goals.Replace("；", "\n- ").Replace("\n", "\n- ").Replace("- - ", "- "));
                string relMd = string.IsNullOrEmpty(r.relations) ? "> （暂无额外人物关系标注）"
                    : ("- " + r.relations.Replace("；", "\n- ").Replace("\n", "\n- ").Replace("- - ", "- "));
                string tlMd = "- " + (r.timeline ?? "").Replace("；", "\n- ").Replace("\n", "\n- ").Replace("- - ", "- ");
                string secMd = "> " + (r.secret ?? "").Replace("\n", "\n> ") + "\n\n---\n### 公共案情\n" + (jbCur != null ? jbCur.intro : "");

                string card1Md = r.publicBio + "\n\n" + goalsMd;
                float h1 = Mathf.Max(82f, JbCalcMdHeight(card1Md, cw - 28f, 14) + 46f);
                float h2 = Mathf.Max(56f, JbCalcMdHeight(relMd, cw - 28f, 13) + 38f);
                float h3 = Mathf.Max(66f, JbCalcMdHeight(tlMd, cw - 28f, 13) + 38f);
                float h4 = Mathf.Max(80f, JbCalcMdHeight(secMd, cw - 28f, 13) + 38f);
                float ch = h1 + h2 + h3 + h4 + 44f;

                scroll = DragScroll(dragKey + "1", view, scroll, ch);
                scroll = GUI.BeginScrollView(view, scroll, new Rect(0f, 0f, cw, Mathf.Max(view.height, ch)), false, false, GUIStyle.none, GUIStyle.none);

                float cy = 2f;
                ApCard(new Rect(0f, cy, cw, h1));
                GUI.Label(new Rect(14f, cy + 10f, cw - 110f, 20f), r.roleName, St(14, WxInk, TextAnchor.MiddleLeft, true));
                Rect badgeR = new Rect(cw - 92f, cy + 10f, 80f, 20f);
                ApFill(badgeR, 10f, r.isKiller ? new Color(0.92f, 0.28f, 0.34f, 0.20f) : new Color(0.14f, 0.72f, 0.56f, 0.20f));
                GUI.Label(badgeR, r.isKiller ? "你是真凶" : "清白嫌疑人",
                    St(10, r.isKiller ? new Color(0.92f, 0.28f, 0.34f, 1f) : new Color(0.14f, 0.72f, 0.56f, 1f), TextAnchor.MiddleCenter, true));
                JbDrawMd(new Rect(14f, cy + 36f, cw - 28f, h1 - 42f), card1Md, 14, WxInk);
                cy += h1 + 10f;

                ApCard(new Rect(0f, cy, cw, h2));
                GUI.Label(new Rect(14f, cy + 8f, cw - 28f, 20f), "人物关系（你眼中的其他人）", St(12, WxAcc, TextAnchor.MiddleLeft, true));
                JbDrawMd(new Rect(14f, cy + 30f, cw - 28f, h2 - 34f), relMd, 13, WxInk);
                cy += h2 + 10f;

                ApCard(new Rect(0f, cy, cw, h3));
                GUI.Label(new Rect(14f, cy + 8f, cw - 28f, 20f), "你的个人时间轴", St(12, WxAcc, TextAnchor.MiddleLeft, true));
                JbDrawMd(new Rect(14f, cy + 30f, cw - 28f, h3 - 34f), tlMd, 13, WxInk);
                cy += h3 + 10f;

                ApCard(new Rect(0f, cy, cw, h4));
                GUI.Label(new Rect(14f, cy + 8f, cw - 28f, 20f), "不可告人的秘密 & 案情", St(12, WxAcc, TextAnchor.MiddleLeft, true));
                JbDrawMd(new Rect(14f, cy + 30f, cw - 28f, h4 - 34f), secMd, 13, WxInk);

                GUI.EndScrollView();
            }
            else if (mode == 2)
            {
                List<JbClueDef> visible = new List<JbClueDef>();
                for (int i = 0; i < jbCur.clues.Count; i++)
                    if (jbCur.clues[i].found && (!jbCur.clues[i].hidden || jbCur.clues[i].hiddenByMe))
                        visible.Add(jbCur.clues[i]);
                float ch = 12f;
                float[] hs = new float[visible.Count];
                for (int i = 0; i < visible.Count; i++)
                {
                    float extra = visible[i].hiddenByMe ? 30f : 0f;
                    hs[i] = Mathf.Max(54f, JbCalcMdHeight(visible[i].detail, cw - 28f, 13) + 38f) + extra;
                    ch += hs[i] + 8f;
                }
                if (visible.Count == 0) ch = 80f;
                scroll = DragScroll(dragKey + "2", view, scroll, ch);
                scroll = GUI.BeginScrollView(view, scroll, new Rect(0f, 0f, cw, Mathf.Max(view.height, ch)), false, false, GUIStyle.none, GUIStyle.none);
                if (visible.Count == 0)
                {
                    ApCard(new Rect(0f, 4f, cw, 56f));
                    GUI.Label(new Rect(14f, 4f, cw - 28f, 56f), "还没有搜出证物，切到「一搜」去现场翻找吧！", apSub);
                }
                else
                {
                    float y = 4f;
                    int pubCid = 0;
                    for (int i = 0; i < visible.Count; i++)
                    {
                        JbClueDef cl = visible[i];
                        ApCard(new Rect(0f, y, cw, hs[i]));
                        string prefix;
                        if (cl.hiddenByMe)
                        {
                            prefix = "[私藏·仅你可见] ";
                        }
                        else
                        {
                            pubCid++;
                            prefix = "[c" + (pubCid < 10 ? "0" : "") + pubCid + "] [" + cl.place + "] ";
                        }
                        GUI.Label(new Rect(14f, y + 8f, cw - 28f, 20f),
                            prefix + cl.title, St(13, WxAcc, TextAnchor.MiddleLeft, true));
                        JbDrawMd(new Rect(14f, y + 30f, cw - 28f, hs[i] - (cl.hiddenByMe ? 64f : 34f)), cl.detail, 13, WxInk);
                        if (cl.hiddenByMe)
                        {
                            ApButton(new Rect(cw - 98f, y + hs[i] - 32f, 86f, 24f), "公开到桌面", delegate
                            {
                                cl.hidden = false;
                                cl.hiddenByMe = false;
                                jbModal = 0;
                                JbAddLog(true, true, null, "公开证物", "【补发证物 · " + cl.place + "】你决定公开之前私藏的《" + cl.title + "》：" + cl.detail);
                                if (!jbBusy) StartCoroutine(JbReactToClueCo(cl, jbGameGen));
                            }, false);
                        }
                        y += hs[i] + 8f;
                    }
                }
                GUI.EndScrollView();
            }
            else if (mode == 3)
            {
                List<string> r1Places = new List<string>();
                List<string> r2Places = new List<string>();
                for (int i = 0; i < jbCur.clues.Count; i++)
                {
                    string pl = jbCur.clues[i].place;
                    if (jbCur.clues[i].round == 2) { if (!r2Places.Contains(pl)) r2Places.Add(pl); }
                    else { if (!r1Places.Contains(pl)) r1Places.Add(pl); }
                }

                float ch = 30f + r1Places.Count * 62f + (r2Places.Count > 0 ? (34f + r2Places.Count * 62f) : 0f) + 20f;
                scroll = DragScroll(dragKey + "3", view, scroll, ch);
                scroll = GUI.BeginScrollView(view, scroll, new Rect(0f, 0f, cw, Mathf.Max(view.height, ch)), false, false, GUIStyle.none, GUIStyle.none);

                float y = 4f;
                Action<string, List<string>, int> drawGroup = delegate (string header, List<string> list, int roundNum)
                {
                    if (list.Count == 0) return;
                    GUI.Label(new Rect(2f, y, cw - 4f, 20f), header, apGroup);
                    y += 24f;
                    for (int i = 0; i < list.Count; i++)
                    {
                        string pl = list[i];
                        bool locked = !JbIsPlaceUnlocked(pl, roundNum);
                        int unfoundCnt = 0;
                        bool hasAiHidden = false;
                        for (int k = 0; k < jbCur.clues.Count; k++)
                        {
                            if (jbCur.clues[k].place == pl)
                            {
                                if (!jbCur.clues[k].found) unfoundCnt++;
                                else if (jbCur.clues[k].hidden && !jbCur.clues[k].hiddenByMe) hasAiHidden = true;
                            }
                        }
                        // 绝不暴露精确剩余条数，也不因 AI 私藏立刻显示“此地已搜空”（只有全公开完或玩家亲自翻查确认空了才变灰）
                        bool showEmpty = (unfoundCnt == 0) && (!hasAiHidden || jbEmptyCheckedPlaces.Contains(pl));
                        Rect rr = new Rect(0f, y, cw, 54f);
                        ApCard(rr);
                        string titleTxt = locked ? ("🔒 " + pl) : ((roundNum == 2 && jbSearchRound < 2) ? ("🔓 " + pl) : pl);
                        GUI.Label(new Rect(14f, y + 8f, cw - 98f, 20f),
                            titleTxt, St(13, locked ? WxSub : WxInk, TextAnchor.MiddleLeft, true));
                        string subTxt = locked
                            ? "需在一搜找到对应钥匙，或搜完公共区触发事件解锁"
                            : (showEmpty
                                ? "此地已搜空"
                                : (((roundNum == 2 && jbSearchRound < 2) ? "已凭线索解锁 · " : "") + "仍有角落可继续翻查"));
                        GUI.Label(new Rect(14f, y + 29f, cw - 98f, 16f), subTxt, apSub);
                        ApButton(new Rect(cw - 80f, y + 11f, 68f, 32f),
                            locked ? "未解锁" : (showEmpty ? "已空" : "搜查"),
                            delegate { if (!locked && !showEmpty && !jbBusy) JbSearchClueAt(pl); }, !locked && !showEmpty && jbApLeft > 0 && !jbBusy);
                        y += 62f;
                    }
                    y += 6f;
                };

                drawGroup("一搜 · 案发现场与公共区", r1Places, 1);
                drawGroup("二搜 · 私密房间与随身物", r2Places, 2);
                GUI.EndScrollView();
            }
        }

        private void DrawJbLobby(float top, float px, float pw, float fullH, bool isTab)
        {
            ApBack(top + 6f, "剧本杀", "选 3 位市民开 4 人微本 · 搜证盘问指凶", delegate { page = 0; });
            DrawJbWindowControls(top, px + pw);

            float viewTop = top + 58f;
            float viewH = PanelRect.y + fullH - viewTop - 16f;
            if (viewH < 100f) viewH = 100f;

            JbLoadCustomScripts(false);
            List<JbScript> builtins = GetJbBuiltins();
            List<AssetCharacter> allPool = GameAllCitizensPool();
            List<AssetCharacter> pool = GameFilterCitizens(allPool, jbSearch, jbSelectedKeys);
            bool filtering = !string.IsNullOrEmpty(jbSearch) && jbSearch.Trim().Length > 0;
            int showCnt = (filtering || jbPoolExpanded) ? pool.Count : Mathf.Min(pool.Count, Mathf.Max(isTab ? 6 : 4, jbSelectedKeys.Count + 1));
            bool canTogglePool = !filtering && pool.Count > showCnt || jbPoolExpanded;

            // 共享渲染块：选市民 / 奖池
            Action<float> drawCitizenColumn = delegate (float cw)
            {
                float y = 2f;
                if (!string.IsNullOrEmpty(jbErr))
                {
                    GUIStyle eSt = St(11, WxAcc, TextAnchor.UpperLeft, false);
                    eSt.wordWrap = true;
                    float eh = Mathf.Max(18f, eSt.CalcHeight(new GUIContent(jbErr), cw) + 4f);
                    GUI.Label(new Rect(0f, y, cw, eh), jbErr, eSt);
                    y += eh + 4f;
                }
                GUI.Label(new Rect(0f, y, cw, 18f), "入场奖池（微信零钱 · 余额 §" + WalletBalance() + "）", apGroup);
                y += 22f;
                ApSeg(new Rect(0f, y, cw, 28f), new string[] { "免费", "§20", "§50", "§100" },
                    jbBetIdx, delegate (int idx) { jbBetIdx = idx; });
                y += 38f;

                GUI.Label(new Rect(0f, y, cw, 18f), "开本分角方式", apGroup);
                y += 22f;
                ApSeg(new Rect(0f, y, cw, 28f), new string[] { "1v1 私密心测分角", "随机速开" },
                    jbUseQuiz ? 0 : 1, delegate (int idx) { jbUseQuiz = (idx == 0); });
                y += 38f;

                GUI.Label(new Rect(0f, y, cw, 18f),
                    "选择 3 位市民玩家（已选 " + jbSelectedKeys.Count + "/3 · 全镇共 " + allPool.Count + " 人）", apGroup);
                y += 22f;
                jbSearch = DrawGameSearchBar(y, cw, jbSearch);
                y += 38f;
                for (int i = 0; i < showCnt; i++)
                {
                    AssetCharacter c = pool[i];
                    string k = FileKeyOf(c);
                    bool on = jbSelectedKeys.Contains(k);
                    Rect rr = new Rect(0f, y, cw, 42f);
                    ApFill(new Rect(rr.x - 1f, rr.y - 1f, rr.width + 2f, rr.height + 2f), 13f, WxLine);
                    ApFill(rr, 12f, WxFloat);
                    WxAvatarCircle(new Rect(10f, y + 6f, 30f, 30f), c, WxFloat);
                    GUI.Label(new Rect(48f, y, cw - 88f, 42f), NameOf(c), apBody);
                    ApiRadio(rr, on, WxFloat);
                    if (GUI.Button(rr, GUIContent.none, GUIStyle.none))
                    {
                        if (on) jbSelectedKeys.Remove(k);
                        else if (jbSelectedKeys.Count < 3) jbSelectedKeys.Add(k);
                        else jbErr = "4 人推理本最多选 3 位市民（加你正好 4 人）";
                    }
                    y += 48f;
                }
                if (canTogglePool)
                {
                    ApButton(new Rect(0f, y, cw, 28f),
                        jbPoolExpanded ? "收起市民列表 ▴" : ("展开全部 " + pool.Count + " 位市民 ▾（或直接在上面搜名字）"),
                        delegate { jbPoolExpanded = !jbPoolExpanded; }, false);
                }
            };

            // 共享渲染块：AI 定制新本 + 内置本 + 自建剧本库
            Action<float, float> drawScriptsColumn = delegate (float cw, float startY)
            {
                float y = startY;
                GUI.Label(new Rect(0f, y, cw, 18f), "AI 定制现编新本（自动保存到本地剧本库）", apGroup);
                y += 22f;
                Rect thR = new Rect(0f, y, cw, 34f);
                ApField(thR, 12f, true);
                ApGhostTx(new Rect(thR.x + 12f, thR.y, thR.width - 24f, thR.height), "可选题材（留空随机，如：民国戏院 / 赛博末日）…", jbGenTheme);
                jbGenTheme = GUI.TextField(new Rect(thR.x + 12f, thR.y + 6f, thR.width - 24f, 22f), jbGenTheme ?? "", 40, apInput);
                y += 40f;
                ApButton(new Rect(0f, y, cw, 36f),
                    jbBusy ? (jbBusyLabel + "…") : "AI 生成新剧本并直接开本",
                    delegate { if (!jbBusy) StartCoroutine(JbGenerateScriptCo(jbGameGen)); }, !jbBusy);
                y += 46f;

                GUI.Label(new Rect(0f, y, cw, 18f), "内置精品 4 人微本（点击即开本）", apGroup);
                y += 22f;
                for (int i = 0; i < builtins.Count; i++)
                {
                    JbScript sc = builtins[i];
                    Rect rr = new Rect(0f, y, cw, 54f);
                    ApFill(new Rect(rr.x - 1f, rr.y - 1f, rr.width + 2f, rr.height + 2f), 13f, WxLine);
                    ApFill(rr, 12f, WxFloat);
                    GUI.Label(new Rect(12f, y + 7f, cw - 76f, 18f), sc.title, St(13, WxInk, TextAnchor.MiddleLeft, true));
                    GUI.Label(new Rect(cw - 66f, y + 8f, 54f, 16f), sc.style, St(9, WxAcc, TextAnchor.MiddleRight, true));
                    GUI.Label(new Rect(12f, y + 29f, cw - 24f, 16f), WxClip(sc.intro, isTab ? 32 : 22), apSub);
                    if (GUI.Button(rr, GUIContent.none, GUIStyle.none))
                    {
                        JbStartWithScript(sc);
                        break;
                    }
                    y += 60f;
                }
                y += 6f;

                GUI.Label(new Rect(0f, y, cw, 18f), "本地剧本库（" + jbCustomScripts.Count + " 本 · scripts/*.json）", apGroup);
                y += 22f;
                float bw2 = (cw - 8f) * 0.5f;
                ApButton(new Rect(0f, y, bw2, 30f), "打开剧本目录", delegate
                {
                    try
                    {
                        string dir = JbScriptDir();
                        JbEnsureSampleFile(dir);
                        System.Diagnostics.Process.Start("explorer.exe", dir);
                    }
                    catch { }
                }, false);
                ApButton(new Rect(bw2 + 8f, y, bw2, 30f), "刷新剧本", delegate { JbLoadCustomScripts(true); }, false);
                y += 38f;

                if (jbCustomScripts.Count == 0)
                {
                    ApCard(new Rect(0f, y, cw, 40f));
                    GUI.Label(new Rect(12f, y, cw - 24f, 40f), "AI 生成的剧本或手动放入的 .json 会显示在这里", apSub);
                }
                else
                {
                    for (int i = 0; i < jbCustomScripts.Count; i++)
                    {
                        JbScript sc = jbCustomScripts[i];
                        Rect rr = new Rect(0f, y, cw, 52f);
                        ApFill(new Rect(rr.x - 1f, rr.y - 1f, rr.width + 2f, rr.height + 2f), 13f, WxLine);
                        ApFill(rr, 12f, WxFloat);
                        GUI.Label(new Rect(12f, y + 7f, cw - 76f, 18f), sc.title, St(13, WxInk, TextAnchor.MiddleLeft, true));
                        GUI.Label(new Rect(cw - 66f, y + 8f, 54f, 16f), sc.style, St(9, new Color(0.88f, 0.52f, 0.16f, 1f), TextAnchor.MiddleRight, true));
                        GUI.Label(new Rect(12f, y + 28f, cw - 24f, 16f), WxClip(sc.intro, isTab ? 32 : 22), apSub);
                        if (GUI.Button(rr, GUIContent.none, GUIStyle.none)) { JbStartWithScript(sc); break; }
                        y += 58f;
                    }
                }
            };

            float leftH = 220f + Mathf.Max(1, showCnt) * 48f + (canTogglePool ? 34f : 0f) + 24f;
            float rightH = 140f + builtins.Count * 60f + 90f + Mathf.Max(1, jbCustomScripts.Count) * 58f + 40f;

            if (isTab)
            {
                float colGap = 16f;
                float lW = Mathf.Floor((pw - colGap) * 0.45f);
                float rW = pw - lW - colGap;
                Rect lView = new Rect(px, viewTop, lW, viewH);
                Rect rView = new Rect(px + lW + colGap, viewTop, rW, viewH);

                jbLobbyScroll = DragScroll("jblobbyL", lView, jbLobbyScroll, leftH);
                jbLobbyScroll = GUI.BeginScrollView(lView, jbLobbyScroll,
                    new Rect(0f, 0f, lW - 8f, Mathf.Max(viewH, leftH)), false, false, GUIStyle.none, GUIStyle.none);
                drawCitizenColumn(lW - 8f);
                GUI.EndScrollView();

                jbLobbyRightScroll = DragScroll("jblobbyR", rView, jbLobbyRightScroll, rightH);
                jbLobbyRightScroll = GUI.BeginScrollView(rView, jbLobbyRightScroll,
                    new Rect(0f, 0f, rW - 8f, Mathf.Max(viewH, rightH)), false, false, GUIStyle.none, GUIStyle.none);
                drawScriptsColumn(rW - 8f, 2f);
                GUI.EndScrollView();
            }
            else
            {
                Rect view = new Rect(px, viewTop, pw, viewH);
                float cw = pw - 8f;
                float contentH = leftH + rightH + 12f;
                jbLobbyScroll = DragScroll("jblobby", view, jbLobbyScroll, contentH);
                jbLobbyScroll = GUI.BeginScrollView(view, jbLobbyScroll,
                    new Rect(0f, 0f, cw, contentH), false, false, GUIStyle.none, GUIStyle.none);
                drawCitizenColumn(cw);
                drawScriptsColumn(cw, leftH - 16f);
                GUI.EndScrollView();
            }
        }
    }
}
