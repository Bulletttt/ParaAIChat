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
            public bool found = false;
            public bool hidden = false;     // true=被搜证人私藏（其他人不可见）
            public bool hiddenByMe = false; // true=被玩家私藏（仅玩家在证物本里可见，可随时选择公开）
        }

        private class JbScript
        {
            public string title = "";
            public string style = "";
            public string dmName = "主理警探"; // 剧本内带身份的 DM 主持 NPC
            public string intro = "";       // 公共案情背景
            public string truth = "";       // 完整真相复盘
            public readonly List<JbRoleDef> roles = new List<JbRoleDef>();
            public readonly List<JbClueDef> clues = new List<JbClueDef>();
        }

        private class JbPlayer
        {
            public bool isMe = false;
            public AssetCharacter ch = null;
            public string name = "";        // 市民名字 / 玩家名
            public JbRoleDef role = null;   // 抽到的剧本角色
            public bool introDone = false;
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

        // 0=大厅 / 1=读本自我介绍 / 2=搜证与自由盘问 / 3=投票指凶 / 4=真相复盘
        private int jbStage = 0;
        private bool jbWaitingRead = false;  // 开本后先给玩家读本时间，点「读完了」再开始自我介绍
        private int jbModal = 0; // 0=无 / 1=看我的剧本 / 2=证物本 / 3=选择搜证点 / 4=搜到证物公开或私藏
        private int jbSearchRound = 1;       // 1=一搜(公共现场，私密房间上锁) / 2=二搜(DM解锁私密房间)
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
                timeline = "21:35  在走廊看见沈清端着安神茶进书房\n21:55  端水果到书房外敲门，老爷说在忙让放门口\n22:05  路过药房时闻到一股奇怪的苦杏仁味\n22:25  听见书房里传来闷响，很快大家聚过来撞门",
                secret = "你不是凶手，但你私下配了一把备用钥匙给外面欠债的儿子，很怕大家怀疑密室是靠钥匙锁的。",
                isKiller = false
            });
            s1.roles.Add(new JbRoleDef
            {
                roleName = "画廊老板·林夏",
                publicBio = "受邀来鉴赏古董的客人，与顾老爷有商业合作。",
                goals = "主线：结合假画疑云和走廊见闻找出真凶\n支线：保护画廊名声，不主动提帮顾晨遮掩过的旧假画",
                relations = "沈清：私人医生，22:12 曾看见他鬼鬼祟祟蹲在书房门缝前\n顾晨：老爷侄子，以前托你帮他出过手，人有点冲动\n周姨：老实本分的老管家，对宅里动静最敏感",
                timeline = "21:15  在大厅鉴画时惊觉顾府三幅古画被换成了高仿\n21:50  回客房给助理打电话核实这批画的经手人\n22:12  出门倒水时亲眼撞见沈清蹲在书房门缝前拉什么东西\n22:30  听见动静赶到书房现场",
                secret = "你不是凶手，手里握着『22:12 撞见沈清蹲在门缝前』和『古画被调包』两条王炸线索，关键时刻能一锤定音！",
                isKiller = false
            });
            s1.clues.Add(new JbClueDef { round = 1, place = "书房现场", title = "茶杯盖内侧的白渍", detail = "青瓷茶杯盖内壁粘着一圈半透明凝胶状残留物，闻起来带有微弱的苦杏仁气息。", ownerHint = "沈清" });
            s1.clues.Add(new JbClueDef { round = 1, place = "书房现场", title = "门缝与插销划痕", detail = "老式黄铜插销的金属环上有一道新鲜细线摩擦痕，门缝底端卡着半截极细的透明尼龙丝。", ownerHint = "沈清" });
            s1.clues.Add(new JbClueDef { round = 1, place = "走廊阳台", title = "湿透的烟头", detail = "二楼阳台花盆里压着一枚刚熄灭不久的薄荷味烟头，滤嘴还带着潮气。", ownerHint = "顾晨" });
            s1.clues.Add(new JbClueDef { round = 1, place = "走廊阳台", title = "走廊白色药粉脚印", detail = "书房门外地毯上留有两枚极浅的鞋印，边缘沾着些许白色细粉，朝向二楼药房方向。", ownerHint = "沈清" });
            s1.clues.Add(new JbClueDef { round = 2, place = "药房(私密)", title = "空胶囊壳与撕碎纸角", detail = "垃圾桶底层有两枚拆开的透明空胶囊壳，旁边压着半张撕碎的草稿纸，残字写着『书房三幅真迹失窃……明早报警……沈』。", ownerHint = "沈清" });
            s1.clues.Add(new JbClueDef { round = 2, place = "药房(私密)", title = "洗手池边的残味", detail = "药房陶瓷洗手池刚被反复冲洗过，排水口边缘仍留有淡淡的苦杏仁气味。", ownerHint = "沈清" });
            s1.clues.Add(new JbClueDef { round = 2, place = "客房(私密)", title = "外套里的旧怀表", detail = "顾晨搭在椅背上的外套口袋里藏着一只金壳怀表，表壳侧面有一道新磕痕，指针停在 21:46。", ownerHint = "顾晨" });
            s1.clues.Add(new JbClueDef { round = 2, place = "客房(私密)", title = "手写鉴画便签", detail = "林夏公文包里夹着一张手写便签：『顾府书房三幅古画系高仿，去年借出装裱的签收单落款为“清”』。", ownerHint = "沈清" });
            jbBuiltinsCache.Add(s1);

            // 本 2：《末班画室》
            JbScript s2 = new JbScript();
            s2.title = "末班画室";
            s2.style = "校园悬疑";
            s2.dmName = "陆警官";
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
                relations = "陈默：助教，21:48 离开画室时迎面撞见他拎着一大桶松节油\n许言：陆泽室友，脾气比较冲\n阿哲：策展社长，平时总在展厅忙前忙后",
                timeline = "21:30  去 404 拿回落下的项链，见陆泽正在喝冰美式人很清醒\n21:48  离开时在走廊擦肩遇到穿灰毛衣、拎大桶溶剂的陈默\n22:10  在楼下便利店买水（留有小票作证）",
                secret = "你不是凶手，手里有『21:48 看见陈默拎整桶松节油』的关键目击证言！",
                isKiller = false
            });
            s2.roles.Add(new JbRoleDef
            {
                roleName = "策展社长·阿哲",
                publicBio = "毕业展总负责人，负责安排展厅与布展经费。",
                goals = "主线：查出 22:08 到底是谁刷卡锁死了 404\n支线：别让大家查布展经费的账本",
                relations = "陈默：画室助教，平时穿着一件显眼的灰毛衣\n许言：陆泽室友，22:35 和你一起撞门\n苏禾：模特，21:50 之后就下楼了",
                timeline = "21:25  检查 404 电源时确认排气扇正常运转\n22:08  经过走廊听见 404 门禁『滴』的一声刷卡反锁，抬头看见灰毛衣背影\n22:35  和许言闻到刺鼻气味后一起撞开门",
                secret = "你不是凶手，但挪用了一小笔布展经费买限量颜料，担心被查账。",
                isKiller = false
            });
            s2.clues.Add(new JbClueDef { round = 1, place = "404画室", title = "半杯冰美式", detail = "画架旁留着半杯已经化水的冰美式，杯底沉淀着一层细密的白色粉末。", ownerHint = "陈默" });
            s2.clues.Add(new JbClueDef { round = 1, place = "404画室", title = "滚烫的暖气片", detail = "画室暖气片周围积着大片刺鼻的松节油液体，墙角的排气扇电源插头垂在地上。", ownerHint = "陈默" });
            s2.clues.Add(new JbClueDef { round = 1, place = "门禁后台", title = "22:08 刷卡日志", detail = "404 电子门禁日志显示，22:08:14 曾使用编号 #02 的备用门禁卡从门外反锁。", ownerHint = "陈默" });
            s2.clues.Add(new JbClueDef { round = 1, place = "门禁后台", title = "模糊的走廊截帧", detail = "21:48 储藏室拐角监控拍到一个穿浅灰色针织衫的背影，手里拎着一桶未开封的松节油。", ownerHint = "陈默" });
            s2.clues.Add(new JbClueDef { round = 2, place = "助教办公桌(私密)", title = "装裱好的金奖证书", detail = "抽屉底层压着一张海外赛事金奖证书与作品小样，画面构图与陆泽去年发在朋友圈的草稿高度重合。", ownerHint = "陈默" });
            s2.clues.Add(new JbClueDef { round = 2, place = "助教办公桌(私密)", title = "缺少四粒的药板", detail = "椅背上灰毛衣的侧袋里装有一板处方助眠药，铝箔已经撕开了四格。", ownerHint = "陈默" });
            s2.clues.Add(new JbClueDef { round = 2, place = "储藏室(私密)", title = "被划破的画纸", detail = "废纸箱里揉着一张被美工刀斜划开的炭笔习作，颜料早已干透，背面签着许言的名字。", ownerHint = "许言" });
            s2.clues.Add(new JbClueDef { round = 2, place = "储藏室(私密)", title = "便利店购物小票", detail = "苏禾帆布包外袋里露出一张楼下便利店的打印小票，结账时间为 22:10。", ownerHint = "苏禾" });
            jbBuiltinsCache.Add(s2);

            // 本 3：《温泉旅馆的第九声》
            JbScript s3 = new JbScript();
            s3.title = "温泉旅馆的第九声";
            s3.style = "雪夜山庄";
            s3.dmName = "赵警长";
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
                relations = "白岚：旅馆主厨，20:55 看见他袖口湿透急匆匆跑回厨房\n秦风：旅馆老板，平时挺客气\n南烟：爱在阳台吹风的女作家",
                timeline = "20:40  帮老K架好三脚架被骂走\n20:45  气不过偷删了老K相机里一段贬低旅馆的素材\n20:55  在走廊撞见白岚端空托盘跑回厨房，右袖湿了一大片\n21:00  在大厅听见九声钟响和后院水声",
                secret = "你不是凶手，掌握『20:55 看见白岚袖口湿透跑回厨房』的铁证！",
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
                relations = "白岚：主厨，20:48 亲眼看见穿厨师服的人在私汤石阶倒透明液体\n小川：老K的摄影师\n秦风：焦头烂额的旅馆老板",
                timeline = "20:48  在二楼阳台吹风，亲眼看见穿厨师服的人弯腰往石阶倒透明液体\n20:54  听见后院一声闷响，比 21:00 钟声早了整整六分钟\n21:00  下楼到大厅和大家汇合",
                secret = "你不是凶手，手握『20:48 厨师服倒液体』与『20:54 闷响早于九点水声』两张王牌！",
                isKiller = false
            });
            s3.clues.Add(new JbClueDef { round = 1, place = "私汤现场", title = "石阶上的滑腻泡沫", detail = "青石台阶表面异常湿滑，用温水一冲泛起细密的透明泡沫，带着淡淡的柠檬香精味。", ownerHint = "白岚" });
            s3.clues.Add(new JbClueDef { round = 1, place = "私汤现场", title = "灌木丛里的防水音箱", detail = "池边积雪下的灌木丛里藏着一台黑色蓝牙小音箱，播放记录停在 21:00:02，曲目名为『重物落水声.mp3』。", ownerHint = "白岚" });
            s3.clues.Add(new JbClueDef { round = 1, place = "大厅前台", title = "池边血迹状态", detail = "21:05 发现老K时，池边石缝里的血迹边缘已经凝结发暗，初步推断撞击发生在 20:53 前后。", ownerHint = "白岚" });
            s3.clues.Add(new JbClueDef { round = 1, place = "大厅前台", title = "前台系统操作日志", detail = "前台电脑后台记录显示，20:50 至 20:57 期间持续有账单录入与打印操作，登录账号为秦风。", ownerHint = "秦风" });
            s3.clues.Add(new JbClueDef { round = 2, place = "后厨(私密)", title = "少了一半的洗洁精", detail = "后厨水池旁那瓶柠檬味无色洗洁精少了半瓶，瓶口和底座沾着几粒尚未融化的室外雪碴。", ownerHint = "白岚" });
            s3.clues.Add(new JbClueDef { round = 2, place = "后厨(私密)", title = "湿透的厨师袖口", detail = "后厨更衣篮里塞着一件刚换下的白色厨师服，右袖湿了一大片，袖口结着细微的淡黄色硫磺结晶。", ownerHint = "白岚" });
            s3.clues.Add(new JbClueDef { round = 2, place = "老K房间(私密)", title = "未发送的定时草稿", detail = "老K手机草稿箱里躺着一条收件人为白岚的消息：『三年前那份医院检验单在我手里，今晚十点前给答复』。", ownerHint = "白岚" });
            s3.clues.Add(new JbClueDef { round = 2, place = "老K房间(私密)", title = "相机回收站记录", detail = "相机回收站里有一段 20:45 删除的旅馆差评素材，画面里只有空荡荡的走廊。", ownerHint = "小川" });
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
                    cd.found = false;
                    if (cd.detail.Length > 0) sc.clues.Add(cd);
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
                    found = false,
                    hidden = false,
                    hiddenByMe = false
                });
            }
            return dst;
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
            jbPendingClue = null;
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

            // 洗牌 4 个剧本角色分配给玩家 + 3 位市民
            List<JbRoleDef> rPool = new List<JbRoleDef>(jbCur.roles);
            for (int i = rPool.Count - 1; i > 0; i--)
            {
                int j = UnityEngine.Random.Range(0, i + 1);
                JbRoleDef tmp = rPool[i]; rPool[i] = rPool[j]; rPool[j] = tmp;
            }

            // 3 位 AI 市民排在前 3 位先发言打样，玩家排第 4 位（先听大家聊再开口，不冷场！）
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

            StringBuilder cast = new StringBuilder();
            for (int i = 0; i < jbPlayers.Count; i++)
            {
                if (i > 0) cast.Append(" · ");
                cast.Append(jbPlayers[i].name).Append(" 演【").Append(jbPlayers[i].role.roleName).Append("】");
            }
            JbAddLog(true, false, null, "",
                "《" + jbCur.title + "》（" + jbCur.style + "）正式开本 · " + cast.ToString());
            JbAddDmLog("开场白",
                "各位好，我是负责今晚案件的【" + jbCur.dmName + "】。\n" + jbCur.intro
                + "\n眼下凶手就在你们四人之中。请先点下方「先看我的剧本」读完你的角色时间线与秘密，读完点「读完了 · 开始介绍」，我会先请【"
                + jbPlayers[0].role.roleName + "】交代今晚的行踪！");

            jbStage = 1;
            jbWaitingRead = true;
            jbTurnIdx = 0;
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

            string sys = "你是资深本格推理剧本杀作者，擅长设计逻辑严密、时间线闭环、每个人都有秘密但只有 1 位真凶的 4 人迷你本。";
            List<LlmTurn> turns = new List<LlmTurn>();
            LlmTurn u = new LlmTurn();
            u.role = "user";
            u.text = "请原创一部高质量 4 人本格推理剧本杀微本。"
                + (string.IsNullOrEmpty(theme) ? "" : ("\n指定题材 / 风格要求：「" + theme + "」。")) + "\n"
                + "硬性要求：\n"
                + "1) 设 1 位剧本内带身份的 DM（如 `dmName`: \"林探长\"/\"周警官\"）；\n"
                + "2) 4 个角色里恰好 1 位 isKiller=true，另外 3 位无辜但各有见不得人的小秘密；每人都有 `goals`(主线与支线)、`relations`(对另外3人的看法)、`timeline`(3~4条带精确时间点的行踪)、`secret`；\n"
                + "3) 给出 8 条线索（`clues`）：其中 4 条 `round: 1`（一搜公共现场，分 2 个地点）、4 条 `round: 2`（二搜私密房间，分 2 个带`(私密)`后缀的地点）；\n"
                + "4) **极其重要**：每条证物的 `detail` 必须是**纯客观物理描写**，绝不能带括号解释/剧透（如禁止写“（凶手留下的）”），也不能直接写死谁是凶手；`ownerHint` 填该线索指向的角色短名；\n"
                + "5) 严格只输出一个合法 JSON 对象，不要 markdown 代码块外壳：\n"
                + "{\"title\":\"剧本名\",\"style\":\"题材标签(4字)\",\"dmName\":\"警探名\",\"intro\":\"公共案情(60~100字)\",\"truth\":\"完整真相与手法复盘(100~180字，可用 **加粗** 标出关键点)\","
                + "\"roles\":[{\"roleName\":\"职业·名字\",\"publicBio\":\"公开身份\",\"goals\":\"主线：...\\n支线：...\",\"relations\":\"角色A：...\\n角色B：...\",\"timeline\":\"20:00  ...\\n20:30  ...\",\"secret\":\"私密秘密\",\"isKiller\":true},...共4人],"
                + "\"clues\":[{\"round\":1,\"place\":\"公共现场\",\"title\":\"证物名\",\"detail\":\"纯客观物理描写\",\"ownerHint\":\"角色短名\"},...共8条]}";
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
            for (int i = 0; i < jbCur.clues.Count; i++)
            {
                if (!jbCur.clues[i].found || jbCur.clues[i].hidden) continue;
                sb.Append("- [").Append(jbCur.clues[i].place).Append("] ")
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
            if (p.role.isKiller)
            {
                sb.Append("【你的阵营：你是真凶！】\n");
                sb.Append("玩家心态：你要活到最后躲过投票！绝不轻易认罪自爆！主动藏起/微调关键作案时间，顺着已公开证物巧妙把嫌疑引向有动机的别人；就算被人拿证物逼问，也要冷静找合理借口圆过去或反咬一口。\n");
            }
            else
            {
                sb.Append("【你的阵营：你不是凶手（清白但有小秘密）】\n");
                sb.Append("玩家心态：虽然你不是凶手，但你也不想被人乱扒出你的私密秘密（被问到会略心虚或解释清楚）；你的目标是结合时间线和证物找出真凶，绝不替真凶背锅！\n");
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
                jbBusy = false;
                jbBusyLabel = "";
                JbAddDmLog("一搜开启", "自我介绍完毕！现在进入【一搜 · 公共现场搜证】，私密房间暂已上锁。你和市民们会轮流搜证，搜到的线索可自行选择「公开」或「悄悄私藏」！");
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

        // ================= 阶段 2：分轮搜证（公开/私藏）+ AI 轮流搜证 + DM 解锁二搜 =================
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
                if (jbCur.clues[i].place == place && !jbCur.clues[i].found && jbCur.clues[i].round <= jbSearchRound)
                { found = jbCur.clues[i]; break; }
            }
            if (found == null) return;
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
                if (!jbCur.clues[i].found && jbCur.clues[i].round <= jbSearchRound) pool.Add(jbCur.clues[i]);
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

            // 判断 AI 是否要私藏：真凶搜到指向自己的关键证物时 85% 概率悄悄藏起来！
            string shortRn = searcher.role.roleName.Contains("·")
                ? searcher.role.roleName.Substring(searcher.role.roleName.IndexOf('·') + 1) : searcher.role.roleName;
            bool hurtsSelf = (!string.IsNullOrEmpty(pick.ownerHint) && shortRn.Contains(pick.ownerHint))
                || pick.detail.Contains(shortRn);
            bool aiHide = searcher.role.isKiller && hurtsSelf && (UnityEngine.Random.Range(0, 100) < 85);

            jbBusy = false;
            jbBusyLabel = "";

            if (aiHide)
            {
                pick.hidden = true;
                pick.hiddenByMe = false;
                JbAddLog(true, false, null, "",
                    "【市民搜证】" + searcher.role.roleName + "（" + searcher.name + "）去搜查了「" + pick.place + "」，但回来后两手空空，说没找到什么有用的东西…");
            }
            else
            {
                pick.hidden = false;
                pick.hiddenByMe = false;
                JbAddLog(true, true, null, "市民搜出",
                    "【" + searcher.role.roleName + " 搜证 · " + pick.place + "】公开了证物《" + pick.title + "》：" + pick.detail);
            }
        }

        private IEnumerator JbDmUnlockRound2Co(int gen)
        {
            if (jbSearchRound >= 2) yield break;
            jbSearchRound = 2;
            jbApLeft = Mathf.Max(jbApLeft, 2); // 解锁二搜时至少补足 2 点行动点
            yield return JbDmGuideCo("一搜公共现场已全部搜完，请总结一搜目前的关键矛盾，并正式宣布解锁【二搜 · 私密房间】！", gen);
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

            // 统计哪些地点还没搜完
            List<string> unsearched = new List<string>();
            for (int i = 0; i < jbCur.clues.Count; i++)
                if (!jbCur.clues[i].found && !unsearched.Contains(jbCur.clues[i].place))
                    unsearched.Add(jbCur.clues[i].place);

            string sys = "你是剧本杀《" + jbCur.title + "》里带剧中身份的 DM 主持人【" + jbCur.dmName + "】。\n"
                + "职责：控场、梳理已浮现的时间线矛盾、点出值得深挖的疑点或未搜地点，让四位玩家有方向地盘案，绝不冷场、绝不瞎聊！\n"
                + "铁律：\n"
                + "1) 全程称呼玩家的剧本角色名（绝不叫现实市民真名）；\n"
                + "2) **绝对严禁直接剧透真凶是谁或未搜出证物的内容**！只能基于【目前已搜出的公开证物】和【讨论记录】做引导；\n"
                + "3) 语气干练有沉浸感，控制在 2~3 句话（35~85字），不要加名字前缀。";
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
                StartCoroutine(JbDmGuideCo(txt, jbGameGen));
            }
            else
            {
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

        private IEnumerator JbRespondDiscussionCo(string myMsg, int gen)
        {
            jbBusy = true;
            // 判断玩家是否点名了某位市民或某个角色名；被点名的必回，再加 1 位补刀/插嘴（总共 1~2 人）
            List<JbPlayer> responders = new List<JbPlayer>();
            for (int i = 0; i < jbPlayers.Count; i++)
            {
                JbPlayer p = jbPlayers[i];
                if (p.isMe) continue;
                string shortRn = p.role.roleName.Contains("·") ? p.role.roleName.Substring(p.role.roleName.IndexOf('·') + 1) : p.role.roleName;
                if (myMsg.Contains(p.name) || TextMentionsChar(myMsg, p.ch) || myMsg.Contains(shortRn) || myMsg.Contains(p.role.roleName))
                    responders.Add(p);
            }
            if (responders.Count == 0)
            {
                // 没点名就随机挑 2 位活跃市民接话
                List<JbPlayer> ais = new List<JbPlayer>();
                for (int i = 0; i < jbPlayers.Count; i++) if (!jbPlayers[i].isMe) ais.Add(jbPlayers[i]);
                for (int i = ais.Count - 1; i > 0; i--)
                {
                    int j = UnityEngine.Random.Range(0, i + 1);
                    JbPlayer t = ais[i]; ais[i] = ais[j]; ais[j] = t;
                }
                for (int i = 0; i < ais.Count && responders.Count < 2; i++) responders.Add(ais[i]);
            }
            else if (responders.Count == 1 && UnityEngine.Random.Range(0, 100) < 60)
            {
                // 60% 概率再拉 1 位旁观市民插一嘴
                List<JbPlayer> others = new List<JbPlayer>();
                for (int i = 0; i < jbPlayers.Count; i++)
                    if (!jbPlayers[i].isMe && jbPlayers[i] != responders[0]) others.Add(jbPlayers[i]);
                if (others.Count > 0) responders.Add(others[UnityEngine.Random.Range(0, others.Count)]);
            }

            for (int k = 0; k < responders.Count; k++)
            {
                JbPlayer ai = responders[k];
                jbBusyLabel = ai.name + " 回应中";
                string sys = JbBuildPlayerSystemPrompt(ai);
                List<LlmTurn> turns = new List<LlmTurn>();
                LlmTurn u = new LlmTurn();
                u.role = "user";
                u.text = JbBuildSharedBoardContext()
                    + "\n" + MeName + " 刚刚说：「" + myMsg + "」\n"
                    + "请以你（" + ai.name + "，扮演" + ai.role.roleName + "）的视角自然接话/辩解/追问（1~2 句口语，15~52字，绝不念稿、不加名字前缀、不加句号）：";
                turns.Add(u);

                string reply = null;
                yield return JbCallWithRetry(sys, turns, gen, delegate (string r) { reply = r; });
                if (gen != jbGameGen) yield break;
                string ln = JbCleanOneLine(reply, ai.name, "这事儿我觉得还得再核对一下时间线");
                JbAddLog(false, false, ai, ai.role.roleName, ln);
                yield return new WaitForSecondsRealtime(0.4f);
            }

            jbBusy = false;
            jbBusyLabel = "";
            JbMaybeCompressMemory();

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

            // 2) 讨论与证物流（支持 Markdown 富文本渲染）
            float footH = (jbStage == 2 || jbStage == 4) ? 96f : ((jbStage == 3) ? 102f : 60f);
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
                        Rect inR = new Rect(px, fy + 6f, leftW - btnW - skipW - 12f, 38f);
                        ApField(inR, 19f, true);
                        ApGhostTx(new Rect(inR.x + 12f, inR.y, inR.width - 24f, inR.height), "简短自我介绍（藏秘密）…", jbInput);
                        bool enter = Event.current.type == EventType.KeyDown
                            && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter);
                        jbInput = GUI.TextField(new Rect(inR.x + 12f, inR.y + 8f, inR.width - 24f, 22f),
                            jbInput ?? "", 120, apInput);
                        ApButton(new Rect(inR.xMax + 6f, fy + 6f, btnW, 38f), "发言", delegate { JbSubmitMyIntro(false); }, true);
                        ApButton(new Rect(inR.xMax + 6f + btnW + 6f, fy + 6f, skipW, 38f), "跳过", delegate { JbSubmitMyIntro(true); }, false);
                        if (enter && !string.IsNullOrEmpty(jbInput)) { JbSubmitMyIntro(false); Event.current.Use(); }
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
                    if (!jbBusy) StartCoroutine(JbDmGuideCo("", jbGameGen));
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
                Rect oocR = new Rect(px, iy + 2f, oocW, 34f);
                ApFill(oocR, 17f, jbOocMode
                    ? new Color(WxAcc.r, WxAcc.g, WxAcc.b, darkMode ? 0.28f : 0.18f)
                    : (darkMode ? new Color(1f, 1f, 1f, 0.10f) : new Color(0f, 0f, 0f, 0.06f)));
                GUI.Label(oocR, jbOocMode ? "皮下" : "戏内", St(11, jbOocMode ? WxAcc : WxSub, TextAnchor.MiddleCenter, true));
                if (GUI.Button(oocR, GUIContent.none, GUIStyle.none)) jbOocMode = !jbOocMode;

                Rect inR = new Rect(oocR.xMax + 6f, iy, leftW - oocW - btnW - 12f, 38f);
                ApField(inR, 19f, true);
                ApGhostTx(new Rect(inR.x + 12f, inR.y, inR.width - 24f, inR.height),
                    jbOocMode ? "皮下闲聊一句…" : "点名质问角色或问探长…", jbInput);
                bool enter = Event.current.type == EventType.KeyDown
                    && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter);
                jbInput = GUI.TextField(new Rect(inR.x + 12f, inR.y + 8f, inR.width - 24f, 22f),
                    jbInput ?? "", 160, apInput);
                ApButton(new Rect(inR.xMax + 6f, iy, btnW, 38f), "发言", delegate { JbSubmitDiscussion(); }, !jbBusy);
                if (enter && !jbBusy && !string.IsNullOrEmpty(jbInput)) { JbSubmitDiscussion(); Event.current.Use(); }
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
                Rect inR = new Rect(px, fy + 2f, leftW - btnW - 8f, 36f);
                ApField(inR, 18f, true);
                ApGhostTx(new Rect(inR.x + 12f, inR.y, inR.width - 24f, inR.height), "赛后复盘吐槽，市民会接茬…", jbInput);
                bool enter = Event.current.type == EventType.KeyDown
                    && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter);
                jbInput = GUI.TextField(new Rect(inR.x + 12f, inR.y + 7f, inR.width - 24f, 22f),
                    jbInput ?? "", 100, apInput);
                ApButton(new Rect(inR.xMax + 8f, fy + 2f, btnW, 36f), "发送", delegate { JbSubmitAfterChat(); }, !jbBusy);
                if (enter && !jbBusy && !string.IsNullOrEmpty(jbInput)) { JbSubmitAfterChat(); Event.current.Use(); }

                float w3 = (leftW - 12f) / 3f;
                ApButton(new Rect(px, fy + 44f, w3, 38f),
                    jbBusy ? "回复中…" : (jbAfterTalkDone ? "再听复盘" : "听市民复盘"),
                    delegate { if (!jbBusy) StartCoroutine(JbAfterTalkCo("", jbGameGen)); }, !jbBusy && !jbAfterTalkDone);
                string mLbl = jbMemoBusy ? "写入中…" : (jbMemoSaved ? "已写入 ✓" : "写入记忆");
                ApButton(new Rect(px + w3 + 6f, fy + 44f, w3, 38f), mLbl, delegate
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
                ApButton(new Rect(px + (w3 + 6f) * 2f, fy + 44f, w3, 38f), "再来一局", delegate { JbResetToLobby(); }, true);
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
                    jbSideTab, delegate (int idx) { jbSideTab = idx; jbSideScroll = Vector2.zero; });

                Rect sideView = new Rect(rightX, sideTop + 38f, rightW, Mathf.Max(120f, sideH - 38f));
                if (jbModal == 4 && jbPendingClue != null)
                {
                    DrawJbPendingCluePanel(sideView);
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
                : (jbModal == 3 ? ("选择搜证地点 · " + (jbSearchRound == 1 ? "一搜" : "二搜")) : "发现一条新证物"));
            string sub = (jbModal == 1) ? "仅你本人可见 · 记得藏好秘密"
                : (jbModal == 2 ? "公开证物全员可见 · 私藏证物仅你可见"
                : (jbModal == 3 ? ("剩余行动点：" + jbApLeft + " · 搜完后市民也会行动") : "目前仅你一人看见 · 请决定去留"));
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
            else
                DrawJbSubPanelBody(jbModal, view, ref jbModalScroll, "jbmod");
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
                    for (int i = 0; i < visible.Count; i++)
                    {
                        JbClueDef cl = visible[i];
                        ApCard(new Rect(0f, y, cw, hs[i]));
                        string prefix = cl.hiddenByMe ? "[私藏·仅你可见] " : ("[" + cl.place + "] ");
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

                float ch = 30f + r1Places.Count * 62f + (r2Places.Count > 0 ? (68f + r2Places.Count * 62f) : 0f) + 20f;
                scroll = DragScroll(dragKey + "3", view, scroll, ch);
                scroll = GUI.BeginScrollView(view, scroll, new Rect(0f, 0f, cw, Mathf.Max(view.height, ch)), false, false, GUIStyle.none, GUIStyle.none);

                float y = 4f;
                Action<string, List<string>, bool> drawGroup = delegate (string header, List<string> list, bool locked)
                {
                    if (list.Count == 0) return;
                    GUI.Label(new Rect(2f, y, cw - 4f, 20f), header, apGroup);
                    y += 24f;
                    for (int i = 0; i < list.Count; i++)
                    {
                        string pl = list[i];
                        int leftCnt = 0, totalCnt = 0;
                        for (int k = 0; k < jbCur.clues.Count; k++)
                        {
                            if (jbCur.clues[k].place == pl)
                            {
                                totalCnt++;
                                if (!jbCur.clues[k].found) leftCnt++;
                            }
                        }
                        Rect rr = new Rect(0f, y, cw, 54f);
                        ApCard(rr);
                        GUI.Label(new Rect(14f, y + 8f, cw - 98f, 20f),
                            locked ? ("🔒 " + pl) : pl, St(13, locked ? WxSub : WxInk, TextAnchor.MiddleLeft, true));
                        GUI.Label(new Rect(14f, y + 29f, cw - 98f, 16f),
                            locked ? "需完成一搜后由 DM 解锁进入"
                            : (leftCnt > 0 ? ("还有 " + leftCnt + "/" + totalCnt + " 条未搜线索") : "此地已搜空"), apSub);
                        ApButton(new Rect(cw - 80f, y + 11f, 68f, 32f),
                            locked ? "未解锁" : (leftCnt > 0 ? "搜查" : "已空"),
                            delegate { if (!locked && leftCnt > 0 && !jbBusy) JbSearchClueAt(pl); }, !locked && leftCnt > 0 && jbApLeft > 0 && !jbBusy);
                        y += 62f;
                    }
                    y += 6f;
                };

                drawGroup("一搜 · 案发现场与公共区", r1Places, false);
                if (jbSearchRound == 1 && r2Places.Count > 0)
                {
                    int r1Done = 0;
                    for (int i = 0; i < jbCur.clues.Count; i++)
                        if (jbCur.clues[i].round == 1 && jbCur.clues[i].found) r1Done++;
                    if (r1Done >= 2)
                    {
                        ApButton(new Rect(0f, y, cw, 34f), "一搜线索已够 · 请 DM 解锁二搜私密区", delegate
                        {
                            if (jbBusy) return;
                            jbModal = 0;
                            StartCoroutine(JbDmUnlockRound2Co(jbGameGen));
                        }, !jbBusy);
                        y += 42f;
                    }
                }
                drawGroup("二搜 · 私密房间与随身物", r2Places, jbSearchRound < 2);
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

            float leftH = 160f + Mathf.Max(1, showCnt) * 48f + (canTogglePool ? 34f : 0f) + 24f;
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
