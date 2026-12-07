// ProactiveChat.cs —— 市民主动发微信 + 顶部微信横幅通知
// 后台每 12 秒轻量巡检游戏内市民状态（不触发时零 API 开销）：
// 1) 情绪大波动（市民主导情绪切到强烈情绪时主动找你倾诉/分享）
// 2) 附近面对面刚散场（可顺着刚才聊的补发一句微信）
// 3) 日常闲聊/深夜未睡（超过冷却时间后随机选一位市民主动发 1~2 句微信）
// 收到消息后写入私聊记录、挂微信未读红点，并在屏幕顶部弹出微信横幅通知（点横幅直达私聊）。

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
        private ConfigEntry<bool> cfgProactiveOn;
        private ConfigEntry<int> cfgProactiveCooldownMin;
        private ConfigEntry<bool> cfgProactiveMuteSamePlace;

        private bool proBusy = false;
        private float proNextPoll = 0f;
        private float proNextAllowedAt = 0f;
        private readonly Dictionary<string, string> proLastEmo = new Dictionary<string, string>();
        private readonly Dictionary<string, float> proCharCooldown = new Dictionary<string, float>();
        private readonly Dictionary<string, float> proMuteLogUntil = new Dictionary<string, float>();
        // 记住最近一次「群聊转私聊」的上下文与气泡条数，在私聊里点重 roll 时保留群聊上下文且只删本次转来的气泡
        private readonly Dictionary<string, string> proLastGroupHandoff = new Dictionary<string, string>();
        private readonly Dictionary<string, int> proLastGroupHandoffCnt = new Dictionary<string, int>();

        // 附近刚散场的待跟进事件
        private AssetCharacter proPendingNearbyChar = null;
        private string proPendingNearbyReason = "";
        private float proPendingNearbyAt = 0f;

        // 顶部横幅通知状态
        private AssetCharacter proBannerChar = null;
        private string proBannerName = "";
        private string proBannerPreview = "";
        private float proBannerShowAt = 0f;
        private float proBannerUntil = 0f;

        private void InitProactiveCfg()
        {
            if (cfgProactiveOn == null)
                cfgProactiveOn = Config.Bind("Proactive", "Enabled", true,
                    "允许游戏内市民在特定时机主动给你发微信消息");
            if (cfgProactiveCooldownMin == null)
                cfgProactiveCooldownMin = Config.Bind("Proactive", "CooldownMinutes", 8,
                    "市民主动发微信的最小全局冷却时间（分钟）");
            if (cfgProactiveMuteSamePlace == null)
                cfgProactiveMuteSamePlace = Config.Bind("Proactive", "MuteSamePlace", true,
                    "与当前市民在同一地块或正面对面交谈时，屏蔽对方主动发微信");
        }

        private bool ProactiveOn
        {
            get { InitProactiveCfg(); return cfgProactiveOn.Value; }
        }

        private int ProactiveCooldownMin
        {
            get { InitProactiveCfg(); return Mathf.Clamp(cfgProactiveCooldownMin.Value, 1, 120); }
        }

        private bool ProactiveMuteSamePlaceOn
        {
            get { InitProactiveCfg(); return cfgProactiveMuteSamePlace.Value; }
        }

        // 检查目标市民是否正与当前市民在同一地块或面对面交谈（免得人就在眼前还弹私聊）
        private bool IsProactiveMutedBySamePlace(AssetCharacter c, out string hitReason)
        {
            hitReason = "";
            if (c == null) return false;
            AssetCharacter selfC = HasBoundSelf ? GetBoundSelfChar() : GetGameSelectedChar();
            if (selfC == null || selfC == c) return false;

            // 1) 正处于同一个面对面 SocialGroup（正在当面聊天）
            try
            {
                SocialGroupManager sgm = SocialGroupManager.Instance;
                if (sgm != null)
                {
                    List<SocialGroup> groups = sgm.GetAllSocialGroups();
                    if (groups != null)
                    {
                        ulong gSelf = selfC.GUID;
                        ulong gOther = c.GUID;
                        for (int i = 0; i < groups.Count; i++)
                        {
                            SocialGroup sg = groups[i];
                            if (sg == null || sg.CharactersInGroup == null || sg.CharactersInGroup.Count < 2) continue;
                            bool hasSelf = false, hasOther = false;
                            for (int k = 0; k < sg.CharactersInGroup.Count; k++)
                            {
                                ulong mg = sg.CharactersInGroup[k];
                                if (mg == gSelf) hasSelf = true;
                                else if (mg == gOther) hasOther = true;
                            }
                            if (hasSelf && hasOther) { hitReason = "面对面交谈中"; return true; }
                        }
                    }
                }
            }
            catch { }

            // 任一方进了兔子洞（上班/上学/外出）或不在世界里可见时，OnLotPerimeterZone 可能仍残留自家地块，绝不能误判为“同地块”！
            try
            {
                bool selfAway = (selfC.Data != null && selfC.Data.CurrentRabbitHole != 0UL) || !selfC.IsVisibleInWorld;
                bool otherAway = (c.Data != null && c.Data.CurrentRabbitHole != 0UL) || !c.IsVisibleInWorld;
                if (selfAway || otherAway) return false;
            }
            catch { }

            // 2) 在同一地块（LotGUID / RealLotGUID 相同）
            try
            {
                LotPerimeterZoneObject zSelf = (selfC.Data != null) ? selfC.Data.OnLotPerimeterZone : null;
                LotPerimeterZoneObject zOther = (c.Data != null) ? c.Data.OnLotPerimeterZone : null;
                if (zSelf != null && zOther != null)
                {
                    if ((zSelf.LotGUID != 0UL && zSelf.LotGUID == zOther.LotGUID)
                        || (zSelf.RealLotGUID != 0UL && zSelf.RealLotGUID == zOther.RealLotGUID))
                    {
                        hitReason = "同一地块";
                        return true;
                    }
                }
            }
            catch { }

            // 3) 室外近距离碰面（16 米以内，与 BuildLocationFactLine 一致）
            try
            {
                Transform tSelf = FindCharacterVisual(selfC);
                Transform tOther = FindCharacterVisual(c);
                if (tSelf != null && tOther != null && Vector3.Distance(tSelf.position, tOther.position) <= 16f)
                {
                    hitReason = "近距离碰面";
                    return true;
                }
            }
            catch { }

            return false;
        }

        private void LogProactiveMuted(AssetCharacter c, string reason)
        {
            if (c == null) return;
            string k = FileKeyOf(c);
            float now = Time.realtimeSinceStartup;
            float until;
            if (proMuteLogUntil.TryGetValue(k, out until) && now < until) return;
            proMuteLogUntil[k] = now + 120f;
            string nm = NameOf(c);
            Logger.LogInfo("[PROACTIVE] muted (" + reason + "): " + nm);
            DiagOk("免打扰", "已拦截 " + nm + " 主动私聊（" + reason + "）");
        }

        // 附近面对面散场时登记一次候选跟进（18 秒后触发，若在冷却内则自动跳过）
        private void ProactiveNotifyNearbyEnded(NearbyRoom rm)
        {
            if (!ProactiveOn || rm == null || rm.members == null || rm.members.Count == 0) return;
            if (rm.lines.Count == 0) return;
            List<AssetCharacter> cands = new List<AssetCharacter>();
            for (int i = 0; i < rm.members.Count; i++)
            {
                AssetCharacter c = rm.members[i];
                if (c != null && !IsBoundSelf(c)) cands.Add(c);
            }
            if (cands.Count == 0) return;
            proPendingNearbyChar = cands[UnityEngine.Random.Range(0, cands.Count)];
            string lastLine = rm.lines[rm.lines.Count - 1].text;
            proPendingNearbyReason = "刚才在附近面对面聊完刚散场（最后聊到：" + WxClip(lastLine, 24) + "），想顺手发条微信补一句";
            proPendingNearbyAt = Time.realtimeSinceStartup + 18f;
        }

        // 挂在 Update()：每 12 秒巡检一次，平时零 API 开销（先检查挂起的睡觉市民是否已醒来）
        private void ProactiveTick()
        {
            SleepWakeupTick();
            if (!ProactiveOn) return;
            float now = Time.realtimeSinceStartup;
            if (now < proNextPoll) return;
            proNextPoll = now + 12f;

            // 首次进入游戏先给 90 秒缓冲，避免一进存档立刻弹窗
            if (proNextAllowedAt <= 0f)
            {
                proNextAllowedAt = now + 90f;
                ProactiveSeedEmotions();
                return;
            }

            if (proBusy || sending || gcBusy || momentsBusy) return;
            if (cfgKey == null || string.IsNullOrEmpty(cfgKey.Value) || cfgKey.Value.Trim().Length == 0) return;
            if (members == null || members.Count == 0) return;

            // 1) 优先检查「附近刚散场」延迟触发
            if (proPendingNearbyChar != null && now >= proPendingNearbyAt)
            {
                AssetCharacter nc = proPendingNearbyChar;
                string nr = proPendingNearbyReason;
                proPendingNearbyChar = null;
                proPendingNearbyReason = "";
                if (now >= proNextAllowedAt && ProactiveCanTriggerChar(nc, now))
                {
                    StartCoroutine(ProactiveSendCo(nc, nr));
                    return;
                }
            }

            // 2) 检查各市民情绪变化（无论冷却与否都更新记录，避免旧情绪积压）
            AssetCharacter emoHit = null;
            string emoReason = "";
            for (int i = 0; i < members.Count; i++)
            {
                AssetCharacter c = members[i];
                if (c == null || IsBoundSelf(c)) continue;
                string key = FileKeyOf(c);
                string curEmo = MainEmotionName(c);
                if (string.IsNullOrEmpty(curEmo)) continue;

                string prev;
                if (proLastEmo.TryGetValue(key, out prev) && !string.Equals(prev, curEmo, StringComparison.OrdinalIgnoreCase))
                {
                    if (emoHit == null && IsNotableEmotion(curEmo) && ProactiveCanTriggerChar(c, now))
                    {
                        // 防止路人/普通邻居因为游戏里随机冒出「暧昧/Flirty」情绪就突然来撩已有伴侣的市民
                        string lowE = curEmo.ToLowerInvariant();
                        bool isFlirtyEmo = lowE.Contains("暧昧") || lowE.Contains("调情") || lowE.Contains("心动") || lowE.Contains("flirt");
                        AssetCharacter selfC = GetBoundSelfChar();
                        if (!isFlirtyEmo || selfC == null || FbHasRomanceBetween(selfC, c))
                        {
                            emoHit = c;
                            emoReason = "你此刻的情绪刚变成「" + curEmo + "」，忍不住想找对方发条微信聊聊";
                        }
                    }
                }
                proLastEmo[key] = curEmo;
            }

            if (now < proNextAllowedAt) return;

            if (emoHit != null)
            {
                StartCoroutine(ProactiveSendCo(emoHit, emoReason));
                return;
            }

            // 3) 超过全局冷却后，按概率触发一条日常主动微信（以游戏内当下生活与记忆为主，不再按现实熬夜时间硬问「睡了没」）
            if (UnityEngine.Random.Range(0, 100) < 28)
            {
                List<AssetCharacter> pool = new List<AssetCharacter>();
                for (int i = 0; i < members.Count; i++)
                {
                    AssetCharacter c = members[i];
                    if (c != null && !IsBoundSelf(c) && ProactiveCanTriggerChar(c, now))
                        pool.Add(c);
                }
                if (pool.Count > 0)
                {
                    AssetCharacter pick = pool[UnityEngine.Random.Range(0, pool.Count)];
                    string[] dailyReasons = new string[] {
                        "日常触发：忙里偷闲想起对方，结合你此刻在做的事、心情或你们最近聊过的话题，随手发条微信聊两句",
                        "日常触发：刚遇到点小事或冒出个念头，想跟对方随口分享或吐槽一句",
                        "日常触发：顺手翻到和对方的聊天，想自然地接个新话题或问问近况"
                    };
                    string reason = dailyReasons[UnityEngine.Random.Range(0, dailyReasons.Length)];
                    StartCoroutine(ProactiveSendCo(pick, reason));
                }
            }
        }

        private void ProactiveSeedEmotions()
        {
            if (members == null) return;
            for (int i = 0; i < members.Count; i++)
            {
                AssetCharacter c = members[i];
                if (c == null) continue;
                string e = MainEmotionName(c);
                if (!string.IsNullOrEmpty(e)) proLastEmo[FileKeyOf(c)] = e;
            }
        }

        private bool ProactiveCanTriggerChar(AssetCharacter c, float now)
        {
            if (c == null || IsBoundSelf(c)) return false;
            // 已故或正在睡觉的市民绝不主动发微信
            if (IsCharDead(c) || IsCharSleeping(c)) return false;
            // 同地块或面对面交谈时屏蔽主动私聊
            string muteWhy;
            if (ProactiveMuteSamePlaceOn && IsProactiveMutedBySamePlace(c, out muteWhy))
            {
                LogProactiveMuted(c, muteWhy);
                return false;
            }
            // 正在和 TA 私聊时不重复主动弹窗
            if (open && page == 2 && chatWith == c) return false;
            float nextC;
            if (proCharCooldown.TryGetValue(FileKeyOf(c), out nextC) && now < nextC) return false;
            return true;
        }

        private static bool IsNotableEmotion(string emo)
        {
            if (string.IsNullOrEmpty(emo)) return false;
            string s = emo.ToLowerInvariant();
            if (s.Contains("fine") || s.Contains("neutral") || s.Contains("平淡") || s.Contains("平常")) return false;
            return true;
        }

        // 群聊转私聊：角色在群里明确答应「这就私聊发你」后，延迟 3 秒立刻由 TA 发起真实私聊（不受全局冷却与同地块免打扰阻拦）
        private IEnumerator ProactiveGroupHandoffCo(AssetCharacter who, string dmReason, string groupContext)
        {
            if (who == null) yield break;
            string originSelfKey = HasBoundSelf ? (meBoundKey ?? "") : "";
            yield return new WaitForSecondsRealtime(2.8f);
            float waitStart = Time.realtimeSinceStartup;
            while (proBusy && Time.realtimeSinceStartup - waitStart < 10f)
                yield return new WaitForSecondsRealtime(0.4f);
            if (proBusy) yield break;
            string curSelfKey = HasBoundSelf ? (meBoundKey ?? "") : "";
            if (!string.Equals(originSelfKey, curSelfKey, StringComparison.OrdinalIgnoreCase)) yield break;
            if (IsBoundSelf(who) || IsCharDead(who)) yield break;

            string voiceHint = VoiceReady()
                ? "\n（语音条格式：如果刚才答应发语音/清唱/哼歌，**必须**单独一行写 [语音:要说或要唱的具体内容]，绝不要只打字说「刚录完发你了」却不发 [语音:...]！）"
                : "";
            string trigger = "你刚刚在群聊里决定立刻单独私聊对方（事由：" + WxClip(dmReason, 60) + "）。\n"
                + "【刚才群聊现场（最近 8 条）】\n" + WxClip(groupContext, 360) + "\n"
                + "现在请你紧接群里刚才答应的事直接给对方发 1~2 条私聊消息（不要突然提不相干的旧私聊话题）。" + voiceHint;
            Logger.LogInfo("[PROACTIVE] group-to-DM handoff -> " + NameOf(who));
            yield return StartCoroutine(ProactiveSendCo(who, trigger, true));
        }

        private IEnumerator ProactiveSendCo(AssetCharacter who, string triggerReason, bool bypassQuiet = false, bool showTyping = false)
        {
            proBusy = true;
            if (showTyping) { sending = true; pendingFor = who; }
            string sentSelfKey = HasBoundSelf ? (meBoundKey ?? "") : "";
            if (!bypassQuiet)
            {
                float cdSec = ProactiveCooldownMin * 60f;
                proNextAllowedAt = Time.realtimeSinceStartup + cdSec;
                proCharCooldown[FileKeyOf(who)] = Time.realtimeSinceStartup + Mathf.Max(cdSec * 1.5f, 600f);
            }

            List<LlmTurn> turns = new List<LlmTurn>();
            // 附带最近 12 条私聊记录，确保完整带上玩家刚才说的话与上下文氛围（自动翻译红包/表情/图片标记）
            List<ChatMsg> hist = LoadChatListFor(who);
            bool isDaily = (triggerReason ?? "").IndexOf("日常触发") >= 0;
            // 防复读轰炸：只要是日常主动消息，如果最后一条本来就是市民发完、玩家还没回，就跳过不打扰
            if (isDaily && hist.Count >= 1 && !hist[hist.Count - 1].mine)
            {
                proBusy = false;
                if (showTyping) { sending = false; pendingFor = null; }
                yield break;
            }
            StringBuilder proScan = new StringBuilder(triggerReason ?? "");
            int from = Mathf.Max(0, hist.Count - 12);
            for (int i = from; i < hist.Count; i++)
            {
                string pt = ChatMessagePromptText(hist[i].text, hist[i].mine);
                proScan.Append('\n').Append(pt);
                LlmTurn t = new LlmTurn();
                t.role = hist[i].mine ? "user" : "assistant";
                t.text = pt;
                turns.Add(t);
            }
            string scanStr = proScan.ToString();
            string sys = BuildPersonaSystem(who, scanStr);
            string scene = BuildSceneContext(who, scanStr);

            int proHr = DateTime.Now.Hour;
            bool isLateNight = (proHr >= 23 || proHr < 5);
            LlmTurn inj = new LlmTurn();
            inj.role = "system";
            inj.text = scene + "\n【主动发微信契机】" + triggerReason
                + "\n现在请你主动给对方发 1~2 条简短自然的微信消息（每行一条，口语，句末不要加句号）。"
                + "\n注意：务必衔接上面的聊天记录和长期记忆，自然接续话题或分享当下的事；不要重复最近刚聊过的开场白，也别把别人的事安到对方头上。严格守住你们当前的关系分寸，普通认识或不熟的人绝不乱撩、不提约会。"
                + (isLateNight ? "\n（夜深提醒：日常分享、闲聊吐槽这类小事直接自然发就行，等对方醒来再看也无所谓，不用动不动就问「睡没睡」；只有确实有重要急事或需要拜托对方帮忙时，才适合先问一句睡没睡。）" : "");
            turns.Add(inj);

            LlmTurn u = new LlmTurn();
            u.role = "user";
            u.text = "（请直接写出你主动发出的 1~2 条微信消息）";
            turns.Add(u);

            string reply = null;
            string err = null;
            yield return LlmCall(sys, turns,
                cfgMaxTokens != null ? cfgMaxTokens.Value : 300,
                cfgTemp != null ? cfgTemp.Value : 1f,
                delegate(string r) { reply = r; },
                delegate(string e) { err = e; });

            proBusy = false;
            if (showTyping) { sending = false; pendingFor = null; }
            if (err != null || string.IsNullOrEmpty(reply))
            {
                if (err != null) { Logger.LogWarning("[PROACTIVE] fail: " + err); if (showTyping) chatErr = err; }
                yield break;
            }
            // 等待 LLM 期间若玩家切换了扮演市民、或双方刚好走到一起/开始面对面交谈，立刻中止发送不串台不打扰
            string nowSelfKey = HasBoundSelf ? (meBoundKey ?? "") : "";
            if (!string.Equals(sentSelfKey, nowSelfKey, StringComparison.OrdinalIgnoreCase) || IsBoundSelf(who))
            {
                Logger.LogInfo("[PROACTIVE] aborted (bound self changed during request)");
                yield break;
            }
            string postMuteWhy;
            if (!bypassQuiet && ProactiveMuteSamePlaceOn && IsProactiveMutedBySamePlace(who, out postMuteWhy))
            {
                LogProactiveMuted(who, postMuteWhy);
                yield break;
            }

            List<string> lines = new List<string>();
            List<string> voiceLines = new List<string>();
            string[] rawLines = reply.Replace("\r", "").Split('\n');
            for (int i = 0; i < rawLines.Length && lines.Count < 3; i++)
            {
                string rawLn = rawLines[i].Trim();
                if (rawLn.Length == 0) continue;
                int rpA; string rpN; string stkN; string vLine;
                if (TryExtractVoiceCmd(rawLn, out vLine))
                {
                    if (VoiceReady())
                    {
                        lines.Add(EncodeVoiceMsg("__GEN__", 0, vLine));
                        voiceLines.Add(vLine);
                    }
                    else
                    {
                        lines.Add(WxCleanEmoji(vLine));
                        voiceLines.Add("");
                    }
                }
                else if (TryParseAiRedPacketLine(rawLn, out rpA, out rpN))
                {
                    lines.Add(FormatRedPacket(rpA, rpN, 0));
                    voiceLines.Add("");
                }
                else if (TryParseAiStickerLine(rawLn, out stkN))
                {
                    lines.Add(FormatSticker(stkN));
                    voiceLines.Add("");
                }
                else
                {
                    string ln = WxCleanEmoji(rawLn);
                    if (ln.Length > 0) { lines.Add(ln); voiceLines.Add(""); }
                }
            }
            if (lines.Count == 0) yield break;

            // 写入私聊历史（无论玩家此刻是否在 TA 的聊天页，语音条均真实在后台合成并回写，绝不无实物表演！）
            bool isCurrentChat = (chatWith != null && FileKeyOf(chatWith) == FileKeyOf(who));
            string destChatP = ChatPath(who);
            string destNameP = ChatNamePath(who);
            if (bypassQuiet && !string.IsNullOrEmpty(destChatP))
            {
                proLastGroupHandoff[destChatP] = triggerReason;
                proLastGroupHandoffCnt[destChatP] = lines.Count;
            }
            if (isCurrentChat)
            {
                for (int i = 0; i < lines.Count; i++)
                {
                    ChatMsg cm = new ChatMsg();
                    cm.mine = false;
                    cm.text = lines[i];
                    chat.Add(cm);
                    if (!string.IsNullOrEmpty(voiceLines[i]) && VoiceReady())
                        VoiceTriggerForMsg(who, cm, voiceLines[i]);
                }
                SaveChat();
                scrollBottom = true;
            }
            else
            {
                AppendChatToDisk(who, lines);
                for (int i = 0; i < lines.Count; i++)
                {
                    if (!string.IsNullOrEmpty(voiceLines[i]) && VoiceReady())
                        VoiceTriggerForDiskMsg(who, destChatP, destNameP, lines[i], voiceLines[i]);
                }
            }

            if (!(PhoneOpenNow && page == 2 && isCurrentChat))
                WxUnreadAdd(who);
            wxConvNext = 0f;

            // 弹出顶部微信横幅通知
            proBannerChar = who;
            proBannerName = NameOf(who);
            proBannerPreview = WxClip(ChatMessagePreviewText(lines[0]), 26);
            proBannerShowAt = Time.realtimeSinceStartup;
            proBannerUntil = proBannerShowAt + 7.5f;
            FbRecordHistory("微信 · " + proBannerName, proBannerPreview, WxAcc);
            Logger.LogInfo("[PROACTIVE] sent from " + proBannerName + ": " + proBannerPreview);
        }

        // 后台为尚未打开聊天页的主动私聊语音条合成音频，完成后同步替换磁盘与（若玩家已点进聊天页）内存中的占位气泡
        private void VoiceTriggerForDiskMsg(AssetCharacter who, string destPath, string namePath, string placeholderText, string line)
        {
            if (who == null || string.IsNullOrEmpty(line) || !VoiceReady()) return;
            string fn = "v_" + DateTime.Now.ToString("MMdd_HHmmss") + "_" + UnityEngine.Random.Range(100, 999)
                + "." + ((cfgVoiceFormat.Value == "wav") ? "wav" : "mp3");
            StartCoroutine(VoiceGenerateCo(who, line, fn, delegate (bool ok, int sec, string info)
            {
                string finalText = ok ? EncodeVoiceMsg(fn, sec, line) : EncodeVoiceMsg("__ERR__", 0, line);
                // 1) 若玩家等待期间已点进该聊天页，直接更新内存气泡并存盘
                if (chatWith != null && string.Equals(ChatPath(chatWith), destPath, StringComparison.OrdinalIgnoreCase))
                {
                    for (int i = chat.Count - 1; i >= 0; i--)
                    {
                        if (chat[i].text == placeholderText)
                        {
                            chat[i].text = finalText;
                            SaveChat();
                            wxConvNext = 0f;
                            return;
                        }
                    }
                }
                // 2) 仍在后台：直接替换磁盘文件里的占位语音条
                try
                {
                    if (!string.IsNullOrEmpty(destPath) && File.Exists(destPath))
                    {
                        JArray arr = JArray.Parse(File.ReadAllText(destPath, Encoding.UTF8));
                        bool changed = false;
                        for (int i = arr.Count - 1; i >= 0; i--)
                        {
                            string t0 = arr[i]["text"] == null ? "" : (string)arr[i]["text"];
                            if (t0 == placeholderText)
                            {
                                arr[i]["text"] = finalText;
                                changed = true;
                                break;
                            }
                        }
                        if (changed)
                        {
                            string body = arr.ToString();
                            WriteJsonAtomic(destPath, body);
                            if (!string.IsNullOrEmpty(namePath)) WriteJsonAtomic(namePath, body);
                            wxConvNext = 0f;
                        }
                    }
                }
                catch (Exception e) { Logger.LogWarning("[VOICE] disk replace fail: " + e.Message); }
            }));
        }

        private List<ChatMsg> LoadChatListFor(AssetCharacter c)
        {
            List<ChatMsg> list = new List<ChatMsg>();
            try
            {
                bool flip;
                string p = ResolveChatReadPath(c, out flip);
                if (string.IsNullOrEmpty(p) || !File.Exists(p)) return list;
                JArray arr = JArray.Parse(File.ReadAllText(p, Encoding.UTF8));
                for (int i = 0; i < arr.Count; i++)
                {
                    ChatMsg m = new ChatMsg();
                    bool rawMine = arr[i]["mine"] != null && (bool)arr[i]["mine"];
                    m.mine = flip ? !rawMine : rawMine;
                    m.text = arr[i]["text"] == null ? "" : (string)arr[i]["text"];
                    if (!string.IsNullOrEmpty(m.text)) list.Add(m);
                }
            }
            catch { }
            return list;
        }

        private void AppendChatToDisk(AssetCharacter c, List<string> lines)
        {
            try
            {
                bool flip = ChatIsMirrored(c);
                List<ChatMsg> list = LoadChatListFor(c);
                for (int i = 0; i < lines.Count; i++)
                {
                    ChatMsg m = new ChatMsg();
                    m.mine = false;
                    m.text = lines[i];
                    list.Add(m);
                }
                if (list.Count > 160) list.RemoveRange(0, list.Count - 160);
                JArray arr = new JArray();
                for (int i = 0; i < list.Count; i++)
                {
                    JObject o = new JObject();
                    o["mine"] = flip ? !list[i].mine : list[i].mine;
                    o["text"] = list[i].text;
                    arr.Add(o);
                }
                WriteJsonAtomic(ChatPath(c), arr.ToString());
                string np = ChatNamePath(c);
                if (np != null) WriteJsonAtomic(np, arr.ToString());
            }
            catch (Exception e) { Logger.LogWarning("[PROACTIVE] append disk fail: " + e.Message); }
        }

        // ================= 顶部微信横幅通知（手机关闭时也能看到，点击直达私聊） =================

        private void DrawProactiveBanner()
        {
            if (proBannerChar == null) return;
            float now = Time.realtimeSinceStartup;
            if (now >= proBannerUntil) { proBannerChar = null; return; }

            BuildAppUi();
            float elapsed = now - proBannerShowAt;
            float remain = proBannerUntil - now;
            float slideIn = Mathf.Clamp01(elapsed / 0.28f);
            float fadeOut = Mathf.Clamp01(remain / 0.35f);
            float ease = 1f - (1f - slideIn) * (1f - slideIn) * (1f - slideIn);
            float alpha = Mathf.Min(ease, fadeOut);

            float s = Mathf.Clamp(sc, 0.8f, 1.4f);
            float scrW = Screen.width / s;
            float bw = Mathf.Min(336f, scrW - 24f);
            float bh = 64f;
            float bx = (scrW - bw) * 0.5f;
            float by = Mathf.Lerp(-bh - 10f, 16f, ease);

            Matrix4x4 oldM = GUI.matrix;
            Color oldC = GUI.color;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1f));
            GUI.color = new Color(1f, 1f, 1f, alpha);

            Rect card = new Rect(bx, by, bw, bh);
            ApStrokeBox(card, 18f, WxFloat, WxLine);

            // 左侧头像
            Rect avR = new Rect(card.x + 12f, card.y + 11f, 40f, 40f);
            WxAvatarCircle(avR, proBannerChar, WxFloat);

            // 标题 + 时间 + 预览
            GUI.Label(new Rect(card.x + 62f, card.y + 10f, bw - 140f, 20f),
                proBannerName, St(13, WxInk, TextAnchor.MiddleLeft, true));
            GUI.Label(new Rect(card.x + bw - 96f, card.y + 10f, 60f, 18f),
                "微信 · 刚刚", St(10, WxSub, TextAnchor.MiddleRight, false));
            GUI.Label(new Rect(card.x + 62f, card.y + 32f, bw - 98f, 20f),
                proBannerPreview, St(12, WxSub, TextAnchor.MiddleLeft, false));

            // 右上关闭小叉
            Rect closeR = new Rect(card.xMax - 30f, card.y + 10f, 20f, 20f);
            IcDraw(new Rect(closeR.x + 4f, closeR.y + 4f, 12f, 12f), "x", WxSub);
            if (GUI.Button(closeR, GUIContent.none, GUIStyle.none))
            {
                proBannerChar = null;
            }
            else if (GUI.Button(new Rect(card.x, card.y, bw - 32f, bh), GUIContent.none, GUIStyle.none))
            {
                AssetCharacter target = proBannerChar;
                proBannerChar = null;
                if (!open) open = true;
                chatFrom = 14;
                OpenChat(target);
            }

            GUI.color = oldC;
            GUI.matrix = oldM;
        }
    }
}
