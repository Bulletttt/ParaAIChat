// NearbyPage.cs —— 「附近」App（page 27）：微信式多临时群列表 + 独立临时群聊天室 + 提示词可视化编辑
//
// 结构（3 个视图，均在 page = 27 内平滑切换，ESC/返回逐级退回）：
//   · nbView == 0：临时群列表 —— 游戏里每出现一组面对面 SocialGroup，自动建一个独立临时群卡片；
//                  有 2 组就在列表里并排出现 2 个临时群，点哪个进哪个。
//   · nbView == 1：临时群聊天室 —— 气泡排版与微信群一致，支持玩家插嘴、「听一句」手动触发、
//                  对话结束自动解散（暂留记录可回看 / 一键写入记忆 / 退出自动清掉）。
//   · nbView == 2：附近提示词与设置 —— 公开可改系统提示词、最大 Token、触发模式，
//                  并实时可视化展示完整拼装后的 System + User 提示词结构。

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
        private sealed class NearbyLine
        {
            public string who = "";
            public string text = "";
            public bool mine = false;
            public long at = 0;
        }

        private sealed class NearbyRoom
        {
            public ulong guid;
            public readonly List<AssetCharacter> members = new List<AssetCharacter>();
            public string title = "";
            public string tag = "";
            public ulong talkerGuid;
            public ulong listenerGuid;
            public float energy;

            public bool ended = false;
            public bool memoSaved = false;
            public bool memoBusy = false;
            public bool busy = false;
            public string err = "";
            public string input = "";

            public readonly List<NearbyLine> lines = new List<NearbyLine>();
            public Vector2 scroll = Vector2.zero;
            public bool toBottom = false;
            public float nextAutoT = 0f;
            public ulong lastAutoTalker = 0;
        }

        // ---------- 配置 ----------
        private ConfigEntry<bool> cfgNearbyAuto;
        private ConfigEntry<int> cfgNearbyMaxTok;
        private ConfigEntry<string> cfgNearbyPrompt;
        private bool nbCfgReady = false;

        // ---------- 运行态 ----------
        private readonly List<NearbyRoom> nbRooms = new List<NearbyRoom>();
        private ulong nbOpenGuid = 0;       // 当前点进去的临时群 GUID
        private int nbView = 0;             // 0 = 临时群列表 / 1 = 聊天室 / 2 = 提示词设置
        private int nbPromptFrom = 0;       // 从哪进的提示词页（0 或 1）
        private float nbNextPollT = 0f;
        private Vector2 nbListScroll = Vector2.zero;

        // 提示词设置页缓存
        private string nbTokBuf = "3200";
        private string nbPromptBuf = "";
        private string nbSetSaved = "";
        private Vector2 nbSetScroll = Vector2.zero;
        private string nbLastSysPreview = "";
        private string nbLastUserPreview = "";

        // 主屏图标右上角实时徽标：统计当前「交谈中（未解散）」的临时群数量
        private int NearbyActiveCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < nbRooms.Count; i++)
                    if (!nbRooms[i].ended) n++;
                return n;
            }
        }

        private static string DefaultNearbyPrompt()
        {
            return "你负责还原 Paralives 小镇里市民之间真实的【面对面现场交谈】。\n"
                + "规则：\n"
                + "1. 这是他们在现实里当面聊天，不是发手机微信，语气要像真人开口说话：自然口语、有来有回、每句简短（10~35字左右），不要写长篇大论，不要写多余旁白。\n"
                + "2. 只能让【现场成员】里的市民开口，严禁冒充用户说话。\n"
                + "3. 日常说话**句末不要加句号「。」**（问号、感叹号、逗号正常用；只有表达无语、冷场或强忍生气时才刻意用句号）。\n"
                + "4. 每次输出 2~3 句对话，严格返回 JSON 数组，格式：[{\"who\":\"市民名字\",\"text\":\"说的话\"}]，不要附带任何解释或代码块标记。";
        }

        private void InitNearbyCfg()
        {
            if (nbCfgReady) return;
            nbCfgReady = true;
            try
            {
                cfgNearbyAuto = Config.Bind("Nearby", "AutoTrigger", true,
                    "附近 App 是否自动触发旁听生成（关闭则为手动按键触发）");
                cfgNearbyMaxTok = Config.Bind("Nearby", "MaxTokens", 3200,
                    "附近临时群单次生成最大 Token");
                cfgNearbyPrompt = Config.Bind("Nearby", "SystemPrompt", "",
                    "附近临时群自定义系统提示词（留空使用内置默认）");
            }
            catch { }
        }

        private bool NearbyAutoOn()
        {
            InitNearbyCfg();
            return cfgNearbyAuto == null || cfgNearbyAuto.Value;
        }

        private int NearbyMaxTokens()
        {
            InitNearbyCfg();
            int v = (cfgNearbyMaxTok != null) ? cfgNearbyMaxTok.Value : 3200;
            return Mathf.Clamp(v, 300, 16000);
        }

        private string NearbySystemPrompt()
        {
            InitNearbyCfg();
            if (cfgNearbyPrompt != null && !string.IsNullOrEmpty(cfgNearbyPrompt.Value) && cfgNearbyPrompt.Value.Trim().Length > 0)
                return cfgNearbyPrompt.Value.Trim();
            return DefaultNearbyPrompt();
        }

        private void SetNearbyAuto(bool on)
        {
            InitNearbyCfg();
            if (cfgNearbyAuto != null) cfgNearbyAuto.Value = on;
            try { Config.Save(); } catch { }
            if (on)
            {
                NearbyRoom cur = NearbyFindRoom(nbOpenGuid);
                if (cur != null && !cur.ended) cur.nextAutoT = Time.unscaledTime + 1.2f;
            }
        }

        private void OpenNearbyPrompt(int fromView)
        {
            InitNearbyCfg();
            nbPromptFrom = fromView;
            nbTokBuf = NearbyMaxTokens().ToString();
            nbPromptBuf = NearbySystemPrompt();
            nbSetSaved = "";
            nbSetScroll = Vector2.zero;
            nbView = 2;
        }

        // ---------- 定时扫描游戏内 SocialGroup（Update 中调用，每 1 秒一次） ----------
        private void NearbyTick()
        {
            float now = Time.unscaledTime;
            if (now < nbNextPollT) return;
            nbNextPollT = now + 1.0f;

            NearbySyncRooms(now);

            // 自动模式：仅在玩家打开该临时群聊天室（page == 27 && nbView == 1）时自动触发生成，省 token
            if (open && page == 27 && nbView == 1 && NearbyAutoOn())
            {
                NearbyRoom cur = NearbyFindRoom(nbOpenGuid);
                if (cur != null && !cur.ended && !cur.busy)
                {
                    bool talkerChanged = (cur.talkerGuid != 0 && cur.talkerGuid != cur.lastAutoTalker);
                    if (cur.lines.Count == 0 && now >= cur.nextAutoT)
                    {
                        cur.lastAutoTalker = cur.talkerGuid;
                        cur.nextAutoT = now + 24f;
                        StartCoroutine(NearbyGenLines(cur, null));
                    }
                    else if (cur.lines.Count > 0 && now >= cur.nextAutoT && (talkerChanged || now >= cur.nextAutoT + 8f))
                    {
                        cur.lastAutoTalker = cur.talkerGuid;
                        cur.nextAutoT = now + 24f;
                        StartCoroutine(NearbyGenLines(cur, null));
                    }
                }
            }
        }

        private void NearbySyncRooms(float now)
        {
            HashSet<ulong> seen = new HashSet<ulong>();
            try
            {
                SocialGroupManager sgm = SocialGroupManager.Instance;
                if (sgm != null)
                {
                    List<SocialGroup> groups = sgm.GetAllSocialGroups();
                    CharacterManager cm = CharacterManager.Instance;
                    List<AssetCharacter> allChars = (cm != null) ? cm.Characters : null;
                    AssetManager am = null;
                    try { am = AssetManager.Instance; } catch { }

                    if (groups != null)
                    {
                        for (int i = 0; i < groups.Count; i++)
                        {
                            SocialGroup g = groups[i];
                            if (g == null || g.CharactersInGroup == null || g.CharactersInGroup.Count < 2) continue;

                            List<AssetCharacter> resolved = new List<AssetCharacter>();
                            for (int k = 0; k < g.CharactersInGroup.Count; k++)
                            {
                                AssetCharacter c = NearbyFindChar(allChars, g.CharactersInGroup[k]);
                                if (c != null && !resolved.Contains(c)) resolved.Add(c);
                            }
                            if (resolved.Count < 2) continue;

                            seen.Add(g.GUID);
                            NearbyRoom rm = NearbyFindRoom(g.GUID);
                            if (rm == null)
                            {
                                rm = new NearbyRoom();
                                rm.guid = g.GUID;
                                rm.nextAutoT = now + 0.6f;
                                nbRooms.Insert(0, rm);
                            }

                            rm.ended = false;
                            rm.members.Clear();
                            List<string> names = new List<string>();
                            for (int k = 0; k < resolved.Count; k++)
                            {
                                rm.members.Add(resolved[k]);
                                names.Add(NameOf(resolved[k]));
                            }
                            rm.title = string.Join("、", names.ToArray());
                            rm.talkerGuid = g.TalkerCharacter;
                            rm.listenerGuid = g.MainListenerCharacter;
                            rm.energy = g.TogetherEnergy;
                            rm.tag = "";
                            if (g.CurrentConversationTag != 0 && am != null)
                            {
                                string tn = AssetName(am, g.CurrentConversationTag);
                                if (!string.IsNullOrEmpty(tn)) rm.tag = tn;
                            }
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Logger.LogWarning("[NEARBY] sync failed: " + e.Message);
            }

            // 标记已散场的临时群：没聊过任何记录且当前没打开的直接移除；有记录的暂留「已解散」供回看/写入记忆
            for (int i = nbRooms.Count - 1; i >= 0; i--)
            {
                NearbyRoom rm = nbRooms[i];
                if (seen.Contains(rm.guid)) continue;
                if (!rm.ended)
                {
                    rm.ended = true;
                    rm.err = "";
                    try
                    {
                        if (rm.lines.Count > 0)
                        {
                            StringBuilder tb = new StringBuilder();
                            int st = Mathf.Max(0, rm.lines.Count - 12);
                            for (int k = st; k < rm.lines.Count; k++)
                                tb.Append(rm.lines[k].who).Append("：").Append(rm.lines[k].text).Append('\n');
                            FbJudgeGroupDialogue(rm.members, tb.ToString());
                        }
                    }
                    catch { }
                    try { ProactiveNotifyNearbyEnded(rm); } catch { }
                }
                bool isOpened = (open && page == 27 && nbView == 1 && nbOpenGuid == rm.guid);
                if (rm.lines.Count == 0 && !isOpened)
                    nbRooms.RemoveAt(i);
            }
        }

        private NearbyRoom NearbyFindRoom(ulong guid)
        {
            if (guid == 0) return null;
            for (int i = 0; i < nbRooms.Count; i++)
                if (nbRooms[i].guid == guid) return nbRooms[i];
            return null;
        }

        private void NearbyRemoveRoom(ulong guid)
        {
            for (int i = nbRooms.Count - 1; i >= 0; i--)
                if (nbRooms[i].guid == guid) nbRooms.RemoveAt(i);
            if (nbOpenGuid == guid) nbOpenGuid = 0;
        }

        private static AssetCharacter NearbyFindChar(List<AssetCharacter> all, ulong guid)
        {
            if (all == null || guid == 0) return null;
            for (int i = 0; i < all.Count; i++)
            {
                AssetCharacter c = all[i];
                if (c != null && c.GUID == guid) return c;
            }
            return null;
        }

        private AssetCharacter NearbyCharByName(NearbyRoom rm, string nm)
        {
            if (string.IsNullOrEmpty(nm)) return null;
            string key = NormName(nm);
            if (rm != null)
            {
                for (int i = 0; i < rm.members.Count; i++)
                    if (rm.members[i] != null && NormName(NameOf(rm.members[i])) == key) return rm.members[i];
            }
            try
            {
                CharacterManager cm = CharacterManager.Instance;
                if (cm != null && cm.Characters != null)
                {
                    for (int i = 0; i < cm.Characters.Count; i++)
                    {
                        AssetCharacter c = cm.Characters[i];
                        if (c != null && NormName(NameOf(c)) == key) return c;
                    }
                }
            }
            catch { }
            return RoomCharOf(nm);
        }

        // 返回/ESC 逐级退出：提示词页 → 原页面；聊天室 → 列表（若该群已解散则清掉）；列表 → 主屏
        private void NearbyLeavePage()
        {
            if (nbView == 2)
            {
                nbView = nbPromptFrom;
                return;
            }
            if (nbView == 1)
            {
                NearbyRoom cur = NearbyFindRoom(nbOpenGuid);
                if (cur != null && cur.ended) NearbyRemoveRoom(cur.guid);
                nbOpenGuid = 0;
                nbView = 0;
                return;
            }
            // 离开「附近」App 回主屏时，顺手清掉所有已解散的临时群
            for (int i = nbRooms.Count - 1; i >= 0; i--)
                if (nbRooms[i].ended) nbRooms.RemoveAt(i);
            page = 0;
        }

        // ---------- 拼装提示词（同时供实际调用与可视化预览使用） ----------
        private string BuildNearbySystemPrompt()
        {
            StringBuilder sys = new StringBuilder();
            sys.Append(NearbySystemPrompt()).Append('\n');
            sys.Append("（当前用户名字为「").Append(MeName).Append("」");
            if (HasBoundSelf && !string.Equals(meBoundName, MeName, StringComparison.OrdinalIgnoreCase))
                sys.Append("，游戏内对应市民「").Append(meBoundName).Append("」");
            sys.Append("，严禁冒充其发言。）");
            return sys.ToString();
        }

        private string BuildNearbyUserPrompt(NearbyRoom rm, string playerChimeIn)
        {
            StringBuilder user = new StringBuilder();
            if (rm == null)
            {
                user.Append("【现场成员（正在面对面聊天）】\n（当前附近暂无活跃交谈；有小人聊起来后会自动填入各自人设卡）\n\n");
                user.Append("【当前开口】说话人（正对着 听众 说）\n");
                user.Append("【现场氛围标签】游戏内 SocialGroup.CurrentConversationTag（若有）\n");
                user.Append("【用户信息】").Append(BuildMeContextLine(null)).Append('\n');
                string wbPrev = WbCollectBlock("", "", -1, false, null);
                if (wbPrev.Length > 0) user.Append('\n').Append(wbPrev);
                user.Append("\n【各人个人记忆（可自然带入，别生硬复述）】\n（有小人聊起来后会自动读取每位现场成员最近的记忆片段与事实）\n\n【刚才已经聊到的内容】\n（最多附带最近 14 句现场对话）\n\n");
                user.Append("【现场事件】他们刚凑到一起聊起来 / 正在继续聊 / 用户在旁边插了一句话。");
                return user.ToString();
            }

            bool meInGroup = false;
            List<string> nbNames = new List<string>();
            for (int i = 0; i < rm.members.Count; i++)
            {
                if (IsBoundSelf(rm.members[i])) meInGroup = true;
                else nbNames.Add(NameOf(rm.members[i]));
            }
            string[] nbActive = nbNames.ToArray();

            // 世界书扫描（根据最近现场对话 + 插话 + 氛围标签匹配）
            StringBuilder nbScan = new StringBuilder();
            if (!string.IsNullOrEmpty(rm.tag)) nbScan.Append(rm.tag).Append('\n');
            int scanFrom = Mathf.Max(0, rm.lines.Count - 8);
            for (int i = scanFrom; i < rm.lines.Count; i++) nbScan.Append(rm.lines[i].text).Append('\n');
            if (!string.IsNullOrEmpty(playerChimeIn)) nbScan.Append(playerChimeIn);
            string nbScanStr = nbScan.ToString();

            // ② 世界书 · 角色前 (pos = 0)
            string wbNb0 = WbCollectBlock(nbScanStr, "", 0, true, null, nbActive);
            if (wbNb0.Length > 0) user.Append(wbNb0).Append('\n');

            // ③ User & Char 现场成员
            user.Append(meInGroup ? "【在场本人（由玩家操控，严禁 AI 冒充发言）】" : "【旁听用户（User）】")
                .Append(BuildMeContextLine(null)).Append('\n');
            user.Append("【现场成员（正在面对面聊天）】\n");
            for (int i = 0; i < rm.members.Count; i++)
            {
                if (IsBoundSelf(rm.members[i])) continue;
                user.Append(ShortCard(rm.members[i]));
            }

            // ④ 世界书 · 角色后 (pos = 1)
            string wbNb1 = WbCollectBlock(nbScanStr, "", 1, true, null, nbActive);
            if (wbNb1.Length > 0) user.Append('\n').Append(wbNb1);

            // ⑤ 个人记忆
            string memBlock = NearbyMemberMemories(rm);
            if (memBlock.Length > 0) user.Append(memBlock);

            AssetCharacter talker = NearbyFindChar(rm.members, rm.talkerGuid);
            AssetCharacter listener = NearbyFindChar(rm.members, rm.listenerGuid);
            if (talker != null && !IsBoundSelf(talker))
            {
                user.Append("\n【当前开口】").Append(NameOf(talker));
                if (listener != null && listener != talker)
                    user.Append("（正对着 ").Append(NameOf(listener)).Append(" 说）");
                user.Append('\n');
            }
            if (!string.IsNullOrEmpty(rm.tag))
                user.Append("【现场氛围标签】").Append(rm.tag).Append('\n');

            // ⑥ 聊天上下文
            if (rm.lines.Count > 0)
            {
                user.Append("\n【刚才已经聊到的内容】\n");
                int from = Mathf.Max(0, rm.lines.Count - 14);
                for (int i = from; i < rm.lines.Count; i++)
                {
                    NearbyLine l = rm.lines[i];
                    user.Append(l.who).Append("：").Append(l.text).Append('\n');
                }
            }

            // ⑦ 世界书 · 场景深度 (pos = 4)
            string wbNb4 = WbCollectBlock(nbScanStr, "", 4, true, null, nbActive);
            if (wbNb4.Length > 0) user.Append('\n').Append(wbNb4);

            if (!string.IsNullOrEmpty(playerChimeIn))
                user.Append("\n【现场事件】").Append(MeName)
                    .Append(meInGroup ? " 当面说道：「" : " 在旁边插了一句：「")
                    .Append(playerChimeIn).Append("」，请现场市民顺着这句话自然接话（1~2 句）。");
            else if (rm.lines.Count == 0)
                user.Append("\n【现场事件】他们刚凑到一起聊起来，请写 2~3 句自然开场的面对面闲聊。");
            else
                user.Append("\n【现场事件】他们还在继续聊，请接着上面的话自然往下聊 2 句，别重复前面说过的。");

            return user.ToString();
        }

        // ---------- 读取现场成员的个人记忆（与朋友圈 RecentMemoryAll 同一套数据源） ----------
        private string NearbyMemberMemories(NearbyRoom rm)
        {
            if (rm == null || rm.members.Count == 0) return "";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < rm.members.Count && i < 6; i++)
            {
                AssetCharacter c = rm.members[i];
                if (c == null || IsBoundSelf(c)) continue;
                string k = FileKeyOf(c);
                if (string.IsNullOrEmpty(k)) continue;
                MemLoad(k, false);
                StringBuilder one = new StringBuilder();
                int n = 0;
                for (int e = memEpisodes.Count - 1; e >= 0 && n < 3; e--, n++)
                    if (!string.IsNullOrEmpty(memEpisodes[e].text))
                        one.Append("- ").Append(memEpisodes[e].text).Append('\n');
                for (int f = memFacts.Count - 1; f >= 0 && n < 6; f--, n++)
                    if (!string.IsNullOrEmpty(memFacts[f].text))
                        one.Append("- ").Append(memFacts[f].text).Append('\n');
                if (one.Length > 0)
                    sb.Append("\n· ").Append(NameOf(c)).Append("：\n").Append(one);
            }
            if (sb.Length == 0) return "";
            return "\n【各人个人记忆（可自然带入，别生硬复述）】" + sb.ToString();
        }

        // ---------- 玩家插嘴 ----------
        private void NearbySendChimeIn(NearbyRoom rm)
        {
            if (rm == null || rm.busy || rm.ended) return;
            string tx = (rm.input == null) ? "" : rm.input.Trim();
            if (tx.Length == 0) return;

            NearbyLine mine = new NearbyLine();
            mine.who = MeName;
            mine.text = tx;
            mine.mine = true;
            mine.at = RoomNow();
            rm.lines.Add(mine);

            rm.input = "";
            rm.err = "";
            rm.toBottom = true;
            rm.nextAutoT = Time.unscaledTime + 24f;
            StartCoroutine(NearbyGenLines(rm, tx));
        }

        // ---------- 生成现场对话 ----------
        private IEnumerator NearbyGenLines(NearbyRoom rm, string playerChimeIn)
        {
            if (rm == null || rm.busy || rm.members.Count < 2) yield break;

            rm.busy = true;
            rm.err = "";
            ulong targetGuid = rm.guid;

            string sysText = BuildNearbySystemPrompt();
            string userText = BuildNearbyUserPrompt(rm, playerChimeIn);
            nbLastSysPreview = sysText;
            nbLastUserPreview = userText;

            string res = null;
            string err = null;
            yield return LlmAsk(sysText, userText, NearbyMaxTokens(), 0.95f,
                delegate(string s) { res = s; },
                delegate(string e) { err = e; });

            if (err != null)
            {
                rm.busy = false;
                rm.err = err;
                yield break;
            }

            List<NearbyLine> fresh = NearbyParseLines(rm, res);
            if (fresh.Count == 0)
            {
                rm.busy = false;
                rm.err = "没听清他们在说什么，再点一次「听一句」试试";
                yield break;
            }

            for (int i = 0; i < fresh.Count; i++)
            {
                if (i > 0) yield return new WaitForSecondsRealtime(UnityEngine.Random.Range(0.45f, 1.0f));
                if (NearbyFindRoom(targetGuid) == null) break;
                NearbyLine nl = fresh[i];
                nl.at = RoomNow();
                rm.lines.Add(nl);
                rm.toBottom = true;
            }

            rm.busy = false;
            rm.nextAutoT = Time.unscaledTime + 24f;
        }

        private List<NearbyLine> NearbyParseLines(NearbyRoom rm, string res)
        {
            List<NearbyLine> outl = new List<NearbyLine>();
            if (string.IsNullOrEmpty(res)) return outl;

            string s = res.Replace("\r", "").Replace("```json", "").Replace("```", "").Trim();
            int a = s.IndexOf('[');
            int b = s.LastIndexOf(']');
            if (a >= 0 && b > a)
            {
                try
                {
                    JArray arr = JArray.Parse(s.Substring(a, b - a + 1));
                    for (int i = 0; i < arr.Count && outl.Count < 4; i++)
                    {
                        string who = (arr[i]["who"] == null) ? "" : ((string)arr[i]["who"]).Trim();
                        string tx = (arr[i]["text"] == null) ? "" : ((string)arr[i]["text"]).Trim();
                        if (string.IsNullOrEmpty(tx)) continue;
                        if (string.IsNullOrEmpty(who) && rm.members.Count > 0) who = NameOf(rm.members[0]);
                        if (IsMeOrBoundName(who)) continue;
                        NearbyLine l = new NearbyLine();
                        l.who = who;
                        l.text = tx;
                        l.mine = false;
                        outl.Add(l);
                    }
                }
                catch { }
            }
            if (outl.Count > 0) return outl;

            string[] raw = s.Split('\n');
            for (int i = 0; i < raw.Length && outl.Count < 4; i++)
            {
                string line = raw[i].Trim().Trim('{', '}', ',', '"', ' ');
                if (line.Length < 3) continue;
                int cut = line.IndexOf('：');
                if (cut < 0) cut = line.IndexOf(':');
                if (cut <= 0 || cut >= line.Length - 1) continue;
                string who = line.Substring(0, cut).Trim().Trim('*', '[', ']', '"', ' ');
                string tx = line.Substring(cut + 1).Trim().Trim('"', ' ', ',');
                if (who.Length == 0 || tx.Length == 0 || IsMeOrBoundName(who)) continue;
                NearbyLine l = new NearbyLine();
                l.who = who;
                l.text = tx;
                l.mine = false;
                outl.Add(l);
            }
            return outl;
        }

        // ---------- 一键写入参与市民记忆 ----------
        private IEnumerator NearbyWriteMemories(NearbyRoom rm)
        {
            if (rm == null || rm.memoBusy || rm.memoSaved || rm.lines.Count == 0 || rm.members.Count == 0) yield break;
            rm.memoBusy = true;

            StringBuilder transcript = new StringBuilder();
            transcript.Append("（当面聊天记录，参与人：").Append(rm.title).Append("）\n");
            int from = Mathf.Max(0, rm.lines.Count - 16);
            for (int i = from; i < rm.lines.Count; i++)
                transcript.Append(rm.lines[i].who).Append("：").Append(rm.lines[i].text).Append('\n');
            string body = transcript.ToString();

            for (int i = 0; i < rm.members.Count; i++)
            {
                AssetCharacter c = rm.members[i];
                if (c == null) continue;
                string k = FileKeyOf(c);
                if (string.IsNullOrEmpty(k)) continue;
                yield return StartCoroutine(MemAbsorb(c, k, "现场面对面聊天", body));
            }

            rm.memoBusy = false;
            rm.memoSaved = true;
            Logger.LogInfo("[NEARBY] memories saved for " + rm.members.Count + " character(s)");
        }

        // ================= 顶栏右侧对齐控件（模式切换 + 提示词设置按钮） =================

        private void DrawNearbyHeaderTools(float px, float pw, float top, int currentView)
        {
            // 与标题+副标题整体（top..top+34，中心 top+17）严格水平同轴居中
            float btnH = 26f;
            float btnY = top + 4f;

            // 最右侧：提示词设置圆形按钮（26×26）
            Rect setR = new Rect(px + pw - btnH, btnY, btnH, btnH);
            ApFill(new Rect(setR.x - 1f, setR.y - 1f, setR.width + 2f, setR.height + 2f), 14f, WxLine);
            ApFill(setR, 13f, WxFloat);
            IcDraw(new Rect(setR.x + 6f, setR.y + 6f, 14f, 14f), "settings", WxInk);
            if (GUI.Button(setR, GUIContent.none, GUIStyle.none))
                OpenNearbyPrompt(currentView);

            // 左侧紧邻：自动 / 按键 胶囊按钮（实心小圆点 + 文字，像素居中不歪）
            bool autoOn = NearbyAutoOn();
            float modeW = 58f;
            Rect modeR = new Rect(setR.x - 8f - modeW, btnY, modeW, btnH);
            Color modeBg = autoOn
                ? new Color(WxAcc.r, WxAcc.g, WxAcc.b, darkMode ? 0.22f : 0.14f)
                : WxFloat;
            Color modeBd = autoOn
                ? new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.52f)
                : WxLine;
            ApFill(new Rect(modeR.x - 1f, modeR.y - 1f, modeR.width + 2f, modeR.height + 2f), 14f, modeBd);
            ApFill(modeR, 13f, modeBg);

            float dotD = 6f;
            ApFill(new Rect(modeR.x + 10f, modeR.y + (btnH - dotD) * 0.5f, dotD, dotD), dotD * 0.5f,
                autoOn ? WxAcc : new Color(WxSub.r, WxSub.g, WxSub.b, 0.55f));
            GUI.Label(new Rect(modeR.x + 19f, modeR.y, modeR.width - 23f, btnH),
                autoOn ? "自动" : "按键", St(11, autoOn ? WxAcc : WxSub, TextAnchor.MiddleCenter, false));
            if (GUI.Button(modeR, GUIContent.none, GUIStyle.none))
                SetNearbyAuto(!autoOn);
        }

        // ================= 页面入口（page 27） =================

        private void DrawNearbyPage(float top)
        {
            RoomStyle();
            BuildChatStyles();
            BuildAppUi();
            InitNearbyCfg();

            if (nbView == 2)
            {
                DrawNearbyPromptPage(top);
                return;
            }
            if (nbView == 1)
            {
                NearbyRoom cur = NearbyFindRoom(nbOpenGuid);
                if (cur != null)
                {
                    DrawNearbyChatRoom(top, cur);
                    return;
                }
                nbView = 0;
                nbOpenGuid = 0;
            }
            DrawNearbyList(top);
        }

        // ================= 视图 0：临时群列表（微信群聊式） =================

        private void DrawNearbyList(float top)
        {
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;

            WxBackBtn(new Rect(px, top + 4f, 26f, 26f));
            if (GUI.Button(new Rect(px - 7f, top - 3f, 44f, 44f), GUIContent.none, GUIStyle.none))
            {
                NearbyLeavePage();
                return;
            }

            int activeN = NearbyActiveCount;
            GUI.Label(new Rect(px + 34f, top + 1f, pw - 134f, 20f), "附近", rmTitle);
            GUI.Label(new Rect(px + 34f, top + 20f, pw - 134f, 14f),
                activeN > 0 ? ("侦测到 " + activeN + " 组面对面交谈") : "正在侦测附近面对面交谈…", rmMeta);

            DrawNearbyHeaderTools(px, pw, top, 0);

            float areaTop = top + 46f;
            float areaH = H - (areaTop - PanelRect.y) - 24f;
            if (areaH < 100f) areaH = 100f;

            // 空状态
            if (nbRooms.Count == 0)
            {
                float cy = areaTop + areaH * 0.25f;
                Rect icBg = new Rect(px + (pw - 56f) * 0.5f, cy, 56f, 56f);
                ApFill(icBg, 28f, new Color(WxAcc.r, WxAcc.g, WxAcc.b, darkMode ? 0.16f : 0.11f));
                IcDraw(new Rect(icBg.x + 15f, icBg.y + 15f, 26f, 26f), "compass", WxAcc);

                GUI.Label(new Rect(px, cy + 68f, pw, 22f), "附近暂时没人面对面交谈",
                    St(14, WxInk, TextAnchor.MiddleCenter, false));
                GUI.Label(new Rect(px + 18f, cy + 94f, pw - 36f, 44f),
                    "游戏里每出现一组面对面聊天，这里就会自动组建一个独立临时群；聊完自动解散。",
                    St(11, WxSub, TextAnchor.UpperCenter, true));

                Rect scanR = new Rect(px + (pw - 116f) * 0.5f, cy + 148f, 116f, 32f);
                ApFill(new Rect(scanR.x - 1f, scanR.y - 1f, scanR.width + 2f, scanR.height + 2f), 17f, WxLine);
                ApFill(scanR, 16f, WxFloat);
                GUI.Label(scanR, "立即扫描附近", St(12, WxInk, TextAnchor.MiddleCenter, false));
                if (GUI.Button(scanR, GUIContent.none, GUIStyle.none))
                {
                    nbNextPollT = 0f;
                    NearbyTick();
                }
                return;
            }

            // 临时群卡片列表（与微信会话列表同款观感）
            float rowH = 68f;
            float gap = 10f;
            float contentH = nbRooms.Count * (rowH + gap) + 12f;
            if (contentH < areaH) contentH = areaH;

            Rect view = new Rect(px, areaTop, pw, areaH);
            float cw = pw - 4f;
            nbListScroll = DragScroll("nbList", view, nbListScroll, contentH);
            nbListScroll = GUI.BeginScrollView(view, nbListScroll, new Rect(0f, 0f, cw, contentH),
                false, false, GUIStyle.none, GUIStyle.none);

            float y = 2f;
            for (int i = 0; i < nbRooms.Count; i++)
            {
                NearbyRoom rm = nbRooms[i];
                Rect card = new Rect(0f, y, cw, rowH);
                ApCard(card);

                // 左侧头像拼贴（前 2 位成员叠放圆头像）
                Rect avArea = new Rect(card.x + 12f, card.y + (rowH - 42f) * 0.5f, 42f, 42f);
                if (rm.members.Count >= 2)
                {
                    WxAvatarCircle(new Rect(avArea.x, avArea.y, 28f, 28f), rm.members[0], WxFloat);
                    WxAvatarCircle(new Rect(avArea.x + 14f, avArea.y + 14f, 28f, 28f), rm.members[1], WxFloat);
                }
                else if (rm.members.Count == 1)
                {
                    WxAvatarCircle(avArea, rm.members[0], WxFloat);
                }
                else
                {
                    ApFill(avArea, 21f, new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.16f));
                    IcDraw(new Rect(avArea.x + 11f, avArea.y + 11f, 20f, 20f), "compass", WxAcc);
                }

                // 群名 + 状态胶囊
                string stText = rm.ended ? "已解散" : "交谈中";
                Color stCol = rm.ended ? WxSub : (uiSkin == 5 ? WxBadgeC : new Color(0.16f, 0.78f, 0.52f, 1f));
                Rect pill = new Rect(card.x + card.width - 58f, card.y + 13f, 46f, 18f);
                ApFill(pill, 9f, new Color(stCol.r, stCol.g, stCol.b, darkMode ? 0.18f : 0.13f));
                GUI.Label(pill, stText, St(10, stCol, TextAnchor.MiddleCenter, false));

                GUI.Label(new Rect(card.x + 64f, card.y + 12f, card.width - 130f, 20f),
                    WxClip(rm.title, 11) + "（" + rm.members.Count + "）", apBody);

                // 最新一句话预览或提示
                string pv;
                if (rm.lines.Count > 0)
                {
                    NearbyLine last = rm.lines[rm.lines.Count - 1];
                    pv = last.who + "：" + last.text;
                }
                else if (!string.IsNullOrEmpty(rm.tag))
                {
                    pv = "话题：" + rm.tag + " · 点进去旁听";
                }
                else
                {
                    pv = rm.ended ? "对话已结束" : "正在面对面交谈，点进去旁听";
                }
                GUI.Label(new Rect(card.x + 64f, card.y + 36f, card.width - 78f, 18f), WxClip(pv, 19), apSub);

                if (GUI.Button(card, GUIContent.none, GUIStyle.none))
                {
                    nbOpenGuid = rm.guid;
                    nbView = 1;
                    rm.toBottom = true;
                    if (!rm.ended && rm.lines.Count == 0 && NearbyAutoOn() && !rm.busy)
                    {
                        rm.lastAutoTalker = rm.talkerGuid;
                        rm.nextAutoT = Time.unscaledTime + 24f;
                        StartCoroutine(NearbyGenLines(rm, null));
                    }
                }
                y += rowH + gap;
            }

            GUI.EndScrollView();
        }

        // ================= 视图 1：单个临时群聊天室 =================

        private void DrawNearbyChatRoom(float top, NearbyRoom rm)
        {
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;

            WxBackBtn(new Rect(px, top + 4f, 26f, 26f));
            if (GUI.Button(new Rect(px - 7f, top - 3f, 44f, 44f), GUIContent.none, GUIStyle.none))
            {
                NearbyLeavePage();
                return;
            }

            string sub = rm.ended
                ? "临时群已解散 · 可回看或写入记忆"
                : ("临时群 · " + rm.members.Count + " 人交谈中"
                    + (string.IsNullOrEmpty(rm.tag) ? "" : (" · " + rm.tag)));
            GUI.Label(new Rect(px + 34f, top + 1f, pw - 134f, 20f), WxClip(rm.title, 11), rmTitle);
            GUI.Label(new Rect(px + 34f, top + 20f, pw - 134f, 14f), WxClip(sub, 18), rmMeta);

            DrawNearbyHeaderTools(px, pw, top, 1);

            float areaTop = top + 44f;
            float bottomH = rm.ended ? 54f : 46f;
            float areaH = H - (areaTop - PanelRect.y) - bottomH - 22f;
            if (areaH < 80f) areaH = 80f;

            // 消息滚动区
            float maxBubbleW = Mathf.Min(pw * 0.68f, pw - 42f);
            float contentH = 10f;
            for (int i = 0; i < rm.lines.Count; i++)
            {
                NearbyLine l = rm.lines[i];
                float bw = BubbleWidth(l.text, maxBubbleW);
                float bh = BubbleHeight(l.text, bw);
                contentH += (l.mine ? bh : 14f + bh) + 8f;
            }
            if (rm.busy) contentH += 24f;
            if (!string.IsNullOrEmpty(rm.err)) contentH += 22f;
            if (contentH < areaH) contentH = areaH;

            if (rm.toBottom)
            {
                rm.scroll.y = Mathf.Max(0f, contentH - areaH);
                rm.toBottom = false;
            }

            Rect view = new Rect(px, areaTop, pw, areaH);
            Rect canvas = new Rect(0f, 0f, pw - 8f, contentH);
            rm.scroll = DragScroll("nbRoom_" + rm.guid, view, rm.scroll, contentH);
            rm.scroll = GUI.BeginScrollView(view, rm.scroll, canvas, false, false, GUIStyle.none, GUIStyle.none);

            float y = 8f;
            for (int i = 0; i < rm.lines.Count; i++)
            {
                NearbyLine l = rm.lines[i];
                float bw = BubbleWidth(l.text, maxBubbleW);
                float bh = BubbleHeight(l.text, bw);
                if (l.mine)
                {
                    float x = pw - 8f - bw;
                    Rect br = new Rect(x, y, bw, bh);
                    GUI.DrawTexture(br, BubbleTex((int)br.width, (int)br.height, true));
                    GUI.Label(new Rect(br.x + 13f, br.y + (bh - BubbleTextH(bh)) * 0.5f, br.width - 26f, BubbleTextH(bh)),
                        l.text, sBubbleMineTxt);
                    y += bh + 8f;
                }
                else
                {
                    AssetCharacter who = NearbyCharByName(rm, l.who);
                    if (who != null) DrawAvatar(new Rect(6f, y, 26f, 26f), who);
                    else
                    {
                        ApFill(new Rect(6f, y, 26f, 26f), 7f, WxFloat);
                        GUI.Label(new Rect(6f, y + 5f, 26f, 16f),
                            string.IsNullOrEmpty(l.who) ? "?" : l.who.Substring(0, 1), rmTime);
                    }
                    GUI.Label(new Rect(40f, y, pw - 50f, 12f), l.who, rmName);
                    Rect br = new Rect(40f, y + 14f, bw, bh);
                    GUI.DrawTexture(br, BubbleTex((int)br.width, (int)br.height, false));
                    GUI.Label(new Rect(br.x + 13f, br.y + (bh - BubbleTextH(bh)) * 0.5f, br.width - 26f, BubbleTextH(bh)),
                        l.text, sBubbleOtherTxt);
                    y += 14f + bh + 8f;
                }
            }

            if (rm.busy)
                GUI.Label(new Rect(14f, y + 2f, pw - 28f, 18f), "正在收听他们说话…", rmMeta);
            if (!string.IsNullOrEmpty(rm.err))
                GUI.Label(new Rect(14f, y + (rm.busy ? 22f : 2f), pw - 28f, 18f), rm.err, rmErr);

            GUI.EndScrollView();

            if (rm.lines.Count == 0 && !rm.busy && !rm.ended)
            {
                string tip = NearbyAutoOn()
                    ? "已连接临时群，正在收听他们开口…"
                    : "已侦测到「" + rm.title + "」正在交谈，点下方「听一句」开始旁听，或直接插话。";
                GUI.Label(new Rect(px + 12f, areaTop + 26f, pw - 24f, 48f), tip, rmEmpty);
            }

            // 底部栏
            float botY = PanelRect.y + H - bottomH - 18f;
            if (!rm.ended)
            {
                float btnW = 68f;
                // 必须在 GUI.TextField 之前截获回车，否则 TextField 会先吞掉 Return 事件
                bool hasText = !string.IsNullOrEmpty(rm.input) && rm.input.Trim().Length > 0;
                bool enterSend = hasText && Event.current.type == EventType.KeyDown
                    && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter)
                    && GUI.GetNameOfFocusedControl() == "nbInput";
                if (enterSend) Event.current.Use();

                Rect inpR = new Rect(px, botY + 4f, pw - btnW - 8f, 36f);
                ApField(inpR, 18f, GUI.GetNameOfFocusedControl() == "nbInput");
                GUI.SetNextControlName("nbInput");
                rm.input = GUI.TextField(new Rect(inpR.x + 14f, inpR.y + 4f, inpR.width - 28f, inpR.height - 8f),
                    rm.input == null ? "" : rm.input, 120, sInput);
                if (string.IsNullOrEmpty(rm.input))
                    GUI.Label(new Rect(inpR.x + 14f, inpR.y, inpR.width - 28f, inpR.height),
                        "在旁边插一句话…", St(13, WxSub, TextAnchor.MiddleLeft, false));

                if (enterSend) NearbySendChimeIn(rm);
                hasText = !string.IsNullOrEmpty(rm.input) && rm.input.Trim().Length > 0;

                Rect actR = new Rect(px + pw - btnW, botY + 4f, btnW, 36f);
                bool canAct = !rm.busy;
                ApFill(actR, 18f, canAct ? WxAcc : WxFloat);
                string actLbl = rm.busy ? "…" : (hasText ? "发送" : "听一句");
                GUI.Label(actR, actLbl, St(12, canAct ? Color.white : WxSub, TextAnchor.MiddleCenter, false));
                if (canAct && GUI.Button(actR, GUIContent.none, GUIStyle.none))
                {
                    if (hasText) NearbySendChimeIn(rm);
                    else StartCoroutine(NearbyGenLines(rm, null));
                }
            }
            else
            {
                Rect bar = new Rect(px, botY + 2f, pw, 44f);
                ApFill(new Rect(bar.x - 1f, bar.y - 1f, bar.width + 2f, bar.height + 2f), 15f, WxLine);
                ApFill(bar, 14f, WxFloat);
                GUI.Label(new Rect(bar.x + 12f, bar.y, bar.width - 154f, bar.height),
                    "对话已结束 · 临时群解散", St(11, WxSub, TextAnchor.MiddleLeft, false));

                Rect memR = new Rect(bar.x + bar.width - 138f, bar.y + 8f, 76f, 28f);
                bool canMem = !rm.memoBusy && !rm.memoSaved && rm.lines.Count > 0;
                ApFill(memR, 14f, rm.memoSaved ? new Color(0.20f, 0.72f, 0.48f, 0.20f)
                    : (canMem ? WxAcc : WxBg));
                string memLbl = rm.memoBusy ? "写入中…" : (rm.memoSaved ? "已写入 ✓" : "写入记忆");
                GUI.Label(memR, memLbl, St(11, rm.memoSaved ? new Color(0.20f, 0.76f, 0.50f, 1f)
                    : (canMem ? Color.white : WxSub), TextAnchor.MiddleCenter, false));
                if (canMem && GUI.Button(memR, GUIContent.none, GUIStyle.none))
                    StartCoroutine(NearbyWriteMemories(rm));

                Rect clrR = new Rect(bar.x + bar.width - 56f, bar.y + 8f, 48f, 28f);
                ApFill(clrR, 14f, WxBg);
                GUI.Label(clrR, "清空", St(11, WxInk, TextAnchor.MiddleCenter, false));
                if (GUI.Button(clrR, GUIContent.none, GUIStyle.none))
                {
                    NearbyRemoveRoom(rm.guid);
                    nbView = 0;
                }
            }
        }

        // ================= 视图 2：附近提示词可视化与设置 =================

        private void DrawNearbyPromptPage(float top)
        {
            ApBg();
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;

            ApBack(top + 6f, "附近提示词与设置", "可编辑系统提示词并预览完整上下文", delegate { nbView = nbPromptFrom; });

            float viewTop = top + 56f;
            float footH = 56f;
            float viewH = H - (viewTop - PanelRect.y) - footH - 12f;
            if (viewH < 120f) viewH = 120f;

            NearbyRoom previewRm = NearbyFindRoom(nbOpenGuid);
            if (previewRm == null && nbRooms.Count > 0) previewRm = nbRooms[0];
            string fullPreview = "【System 系统提示词】\n"
                + (string.IsNullOrEmpty(nbLastSysPreview) ? BuildNearbySystemPrompt() : nbLastSysPreview)
                + "\n\n【User 实时现场上下文】\n"
                + (string.IsNullOrEmpty(nbLastUserPreview) ? BuildNearbyUserPrompt(previewRm, null) : nbLastUserPreview);

            float cw = pw - 8f;
            GUIStyle pvSt = St(11, WxSub, TextAnchor.UpperLeft, true);
            float pvH = Mathf.Max(140f, pvSt.CalcHeight(new GUIContent(fullPreview), cw - 20f) + 20f);
            float contentH = 124f + 22f + 178f + 34f + pvH + 24f;

            Rect view = new Rect(px, viewTop, pw, viewH);
            nbSetScroll = DragScroll("nbSettings", view, nbSetScroll, contentH);
            nbSetScroll = GUI.BeginScrollView(view, nbSetScroll, new Rect(0f, 0f, cw, contentH),
                false, false, GUIStyle.none, GUIStyle.none);

            float y = 2f;
            ApSection(0f, y, "触发方式与生成上限"); y += 22f;
            float c1H = 92f;
            ApCard(new Rect(0f, y, cw, c1H));

            GUI.Label(new Rect(14f, y + 12f, 140f, 22f), "触发模式", apBody);
            ApSeg(new Rect(cw - 128f, y + 9f, 114f, 28f), new string[] { "按键", "自动" },
                NearbyAutoOn() ? 1 : 0, delegate(int i) { SetNearbyAuto(i == 1); });

            ApLine(14f, y + 46f, cw - 28f);
            GUI.Label(new Rect(14f, y + 56f, 160f, 22f), "单次生成最大 Token", apBody);
            Rect rTok = new Rect(cw - 110f, y + 52f, 96f, 28f);
            ApField(rTok, 8f, GUI.GetNameOfFocusedControl() == "nbMaxTok");
            GUI.SetNextControlName("nbMaxTok");
            nbTokBuf = GUI.TextField(new Rect(rTok.x + 8f, rTok.y + 2f, rTok.width - 16f, 24f),
                nbTokBuf == null ? "" : nbTokBuf, 6, sInput);
            y += c1H + 14f;

            ApSection(0f, y, "系统提示词（可自由修改）"); y += 22f;
            float boxH = 166f;
            Rect boxR = new Rect(0f, y, cw, boxH);
            ApField(boxR, 12f, GUI.GetNameOfFocusedControl() == "nbPrompt");
            GUI.SetNextControlName("nbPrompt");
            nbPromptBuf = GUI.TextArea(new Rect(boxR.x + 10f, boxR.y + 8f, boxR.width - 20f, boxR.height - 16f),
                nbPromptBuf == null ? "" : nbPromptBuf, 2000, apArea);
            y += boxH + 10f;

            if (!string.IsNullOrEmpty(nbSetSaved))
            {
                GUI.Label(new Rect(2f, y, cw - 4f, 18f), nbSetSaved, apSub);
                y += 20f;
            }

            ApSection(0f, y, "实际发送的完整提示词（实时预览）"); y += 22f;
            Rect pvCard = new Rect(0f, y, cw, pvH);
            ApCard(pvCard);
            GUI.Label(new Rect(pvCard.x + 10f, pvCard.y + 10f, pvCard.width - 20f, pvCard.height - 20f),
                fullPreview, pvSt);

            GUI.EndScrollView();

            // 底部恢复默认 / 保存
            float by = PanelRect.y + H - footH - 8f;
            float btnW = (pw - 10f) * 0.5f;
            ApButton(new Rect(px, by, btnW, 40f), "恢复默认", delegate
            {
                nbTokBuf = "3200";
                nbPromptBuf = DefaultNearbyPrompt();
                if (cfgNearbyMaxTok != null) cfgNearbyMaxTok.Value = 3200;
                if (cfgNearbyPrompt != null) cfgNearbyPrompt.Value = "";
                try { Config.Save(); } catch { }
                nbLastSysPreview = "";
                nbSetSaved = "已恢复默认提示词与上限";
            }, false);
            ApButton(new Rect(px + btnW + 10f, by, btnW, 40f), "保存设置", delegate
            {
                int tok;
                if (!int.TryParse(nbTokBuf, out tok)) tok = 3200;
                tok = Mathf.Clamp(tok, 300, 16000);
                nbTokBuf = tok.ToString();
                if (cfgNearbyMaxTok != null) cfgNearbyMaxTok.Value = tok;
                string p = (nbPromptBuf == null) ? "" : nbPromptBuf.Trim();
                if (cfgNearbyPrompt != null)
                    cfgNearbyPrompt.Value = (p == DefaultNearbyPrompt().Trim()) ? "" : p;
                try { Config.Save(); } catch { }
                nbLastSysPreview = "";
                nbSetSaved = "已保存（下次旁听立即生效）";
            }, true);
        }
    }
}
