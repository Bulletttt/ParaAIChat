// GameFeedback.cs —— 聊天反哺游戏本体（情绪 Buff + 真实游戏关系等级 + 市民间 LLM 裁判）
// 保留原有 Memory.cs（relation.json）好感/信任/熟悉系统，在其上叠加双向反哺：
// 1) 私聊：复用 MemAbsorb 抽出的情绪与 favorDelta（零额外 API），给对方挂情绪 Buff；
//    若玩家绑定了游戏内市民，好感明显变化时同步推动你和 TA 的游戏关系等级。
// 2) 群聊 / 附近：后台走副 API（LlmAskSub）由 LLM 根据真实对话内容判断：
//    - 每位发言市民此刻的情绪（挂对应游戏情绪 Buff）
//    - 市民两两之间的关系走向（romance 暧昧恋爱 / friend 友谊 / rival 吵架敌对，delta -2~+2）
//    直接推动游戏本体 RelationshipManager 中对应的关系标签等级，不再无脑加中性好感。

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
        private ConfigEntry<bool> cfgFeedbackEmotion;
        private ConfigEntry<bool> cfgFeedbackRelation;
        private ConfigEntry<bool> cfgNsfwStatus;

        private bool fbCacheBuilt = false;
        private readonly Dictionary<string, List<ulong>> fbMoodBuckets = new Dictionary<string, List<ulong>>();
        private ulong fbFriendLabelGuid = 0;
        private ulong fbRomanceLabelGuid = 0;
        private ulong fbRivalLabelGuid = 0;
        private readonly Dictionary<string, float> fbPairCooldown = new Dictionary<string, float>();
        private bool fbJudgeBusy = false;

        // 屏幕右上角轻量浮动提示胶囊 + 历史通知记录（随时可回看关系涨跌/情绪反哺/红包/主动消息）
        private class FbToastItem
        {
            public string title = "";
            public string sub = "";
            public string timeStr = "";
            public Color accent = Color.white;
            public float showAt = 0f;
            public float until = 0f;
        }
        private readonly List<FbToastItem> fbToasts = new List<FbToastItem>();
        private readonly List<FbToastItem> fbHistory = new List<FbToastItem>();
        private bool fbHistoryOpen = false;

        private void FbRecordHistory(string title, string sub, Color accent)
        {
            if (string.IsNullOrEmpty(title)) return;
            FbToastItem h = new FbToastItem();
            h.title = title;
            h.sub = sub ?? "";
            h.timeStr = DateTime.Now.ToString("HH:mm");
            h.accent = accent;
            fbHistory.Insert(0, h);
            if (fbHistory.Count > 60) fbHistory.RemoveRange(60, fbHistory.Count - 60);
        }

        private void FbPushToast(string title, string sub, Color accent)
        {
            if (string.IsNullOrEmpty(title)) return;
            FbRecordHistory(title, sub, accent);
            FbToastItem it = new FbToastItem();
            it.title = title;
            it.sub = sub ?? "";
            it.timeStr = DateTime.Now.ToString("HH:mm");
            it.accent = accent;
            it.showAt = Time.realtimeSinceStartup;
            it.until = it.showAt + 7.5f;
            fbToasts.Add(it);
            while (fbToasts.Count > 4) fbToasts.RemoveAt(0);
        }

        private void InitFeedbackCfg()
        {
            if (cfgFeedbackEmotion == null)
                cfgFeedbackEmotion = Config.Bind("Feedback", "EmotionFeedback", true,
                    "聊天结束后将情绪反哺到游戏本体（为市民附加对应情绪状态）");
            if (cfgFeedbackRelation == null)
                cfgFeedbackRelation = Config.Bind("Feedback", "RelationFeedback", true,
                    "聊天好感明显变化时，同步推动游戏内的真实关系等级");
            if (cfgNsfwStatus == null)
                cfgNsfwStatus = Config.Bind("Feedback", "NsfwStatus", false,
                    "配合 ParaLove，亲密场景中在手机显示「做爱中」并同步给 AI（关闭时显示「忙碌中」）");
        }

        private bool NsfwStatusOn
        {
            get { InitFeedbackCfg(); return cfgNsfwStatus.Value; }
        }

        private bool FeedbackEmotionOn
        {
            get { InitFeedbackCfg(); return cfgFeedbackEmotion.Value; }
        }

        private bool FeedbackRelationOn
        {
            get { InitFeedbackCfg(); return cfgFeedbackRelation.Value; }
        }

        // 懒加载并分类游戏内的情绪 StatusEffect 与关系标签（Friend / Romance / Rival）
        private void FbEnsureCache()
        {
            if (fbCacheBuilt) return;
            fbCacheBuilt = true;
            fbMoodBuckets.Clear();
            fbMoodBuckets["happy"] = new List<ulong>();
            fbMoodBuckets["flirty"] = new List<ulong>();
            fbMoodBuckets["sad"] = new List<ulong>();
            fbMoodBuckets["angry"] = new List<ulong>();
            fbMoodBuckets["embarrassed"] = new List<ulong>();
            fbMoodBuckets["inspired"] = new List<ulong>();

            try
            {
                Setting.StatusEffects ses = Settings.Get<Setting.StatusEffects>();
                if (ses != null && ses.AllStatusEffects != null)
                {
                    for (int i = 0; i < ses.AllStatusEffects.Length; i++)
                    {
                        Setting.StatusEffect se = ses.AllStatusEffects[i];
                        if (se == null || se.GUID == 0) continue;
                        if (IsHiddenEffect(se)) continue;
                        string dn = se.DisplayName ?? "";
                        string loc = TryLocalizeName(null, se.GUID, dn);
                        string low = (dn + " " + loc).ToLowerInvariant();
                        if (low.Contains("happy") || low.Contains("joy") || low.Contains("cheer") || low.Contains("glad") || low.Contains("goodmood") || low.Contains("开心") || low.Contains("高兴") || low.Contains("愉快"))
                            fbMoodBuckets["happy"].Add(se.GUID);
                        else if (low.Contains("flirt") || low.Contains("roman") || low.Contains("love") || low.Contains("charm") || low.Contains("crush") || low.Contains("blush") || low.Contains("affection") || low.Contains("调情") || low.Contains("暧昧") || low.Contains("心动") || low.Contains("浪漫"))
                            fbMoodBuckets["flirty"].Add(se.GUID);
                        else if (low.Contains("sad") || low.Contains("lonely") || low.Contains("down") || low.Contains("gloom") || low.Contains("cry") || low.Contains("upset") || low.Contains("heartbreak") || low.Contains("难过") || low.Contains("悲伤") || low.Contains("伤心") || low.Contains("孤独"))
                            fbMoodBuckets["sad"].Add(se.GUID);
                        else if (low.Contains("angry") || low.Contains("mad") || low.Contains("annoy") || low.Contains("frustrat") || low.Contains("furious") || low.Contains("tense") || low.Contains("stress") || low.Contains("生气") || low.Contains("愤怒") || low.Contains("烦躁") || low.Contains("紧张"))
                            fbMoodBuckets["angry"].Add(se.GUID);
                        else if (low.Contains("embarrass") || low.Contains("awkward") || low.Contains("shy") || low.Contains("ashamed") || low.Contains("fluster") || low.Contains("uncomfort") || low.Contains("尴尬") || low.Contains("害羞") || low.Contains("窘迫"))
                            fbMoodBuckets["embarrassed"].Add(se.GUID);
                        else if (low.Contains("inspir") || low.Contains("focus") || low.Contains("confiden") || low.Contains("excit") || low.Contains("playful") || low.Contains("energ") || low.Contains("灵感") || low.Contains("自信") || low.Contains("兴奋") || low.Contains("专注"))
                            fbMoodBuckets["inspired"].Add(se.GUID);
                    }
                }
            }
            catch (Exception e) { Logger.LogWarning("[FB] scan status effects: " + e.Message); }

            try
            {
                Setting.RelationshipLabels rls = Settings.Get<Setting.RelationshipLabels>();
                if (rls != null && rls.AllLabels != null)
                {
                    for (int i = 0; i < rls.AllLabels.Length; i++)
                    {
                        Setting.RelationshipLabel rl = rls.AllLabels[i];
                        if (rl == null || rl.GUID == 0 || rl.IsComboLabel || rl.IsHidden) continue;
                        string low = (rl.DisplayName ?? "").ToLowerInvariant();
                        if (fbFriendLabelGuid == 0 && (low == "friend" || low == "friends" || low.Contains("friend")))
                            fbFriendLabelGuid = rl.GUID;
                        if (fbRomanceLabelGuid == 0 && (low.Contains("roman") || low.Contains("crush") || low.Contains("lover") || low.Contains("flirt") || low.Contains("partner")))
                            fbRomanceLabelGuid = rl.GUID;
                        if (fbRivalLabelGuid == 0 && (low.Contains("rival") || low.Contains("enemy") || low.Contains("dislike") || low.Contains("nemesis") || low.Contains("hate")))
                            fbRivalLabelGuid = rl.GUID;
                    }
                }
            }
            catch (Exception e) { Logger.LogWarning("[FB] scan relationship labels: " + e.Message); }

            Logger.LogInfo("[FB] cache ready · happy=" + fbMoodBuckets["happy"].Count
                + " flirty=" + fbMoodBuckets["flirty"].Count
                + " sad=" + fbMoodBuckets["sad"].Count
                + " angry=" + fbMoodBuckets["angry"].Count
                + " emb=" + fbMoodBuckets["embarrassed"].Count
                + " friendLbl=" + fbFriendLabelGuid + " romLbl=" + fbRomanceLabelGuid + " rivalLbl=" + fbRivalLabelGuid);
        }

        private static string FbClassifyMood(string moodText)
        {
            if (string.IsNullOrEmpty(moodText)) return "";
            string s = moodText.Trim().ToLowerInvariant();
            if (s.Contains("心动") || s.Contains("暧昧") || s.Contains("脸红") || s.Contains("害羞") || s.Contains("甜蜜") || s.Contains("撩") || s.Contains("宠溺") || s.Contains("娇羞") || s.Contains("嘴硬心软") || s.Contains("撒娇") || s.Contains("想念") || s.Contains("吃醋") || s.Contains("亲密") || s.Contains("纵容") || s.Contains("黏人") || s.Contains("flirt"))
                return "flirty";
            if (s.Contains("生气") || s.Contains("怒") || s.Contains("烦躁") || s.Contains("恼火") || s.Contains("气恼") || s.Contains("不爽") || s.Contains("嫌弃") || s.Contains("冷漠") || s.Contains("angry"))
                return "angry";
            if (s.Contains("难过") || s.Contains("伤心") || s.Contains("失落") || s.Contains("委屈") || s.Contains("低落") || s.Contains("孤单") || s.Contains("沮丧") || s.Contains("sad"))
                return "sad";
            if (s.Contains("尴尬") || s.Contains("社死") || s.Contains("窘迫") || s.Contains("慌") || s.Contains("不好意思") || s.Contains("embarrass"))
                return "embarrassed";
            if (s.Contains("兴奋") || s.Contains("期待") || s.Contains("好奇") || s.Contains("灵感") || s.Contains("得意") || s.Contains("专注") || s.Contains("inspir"))
                return "inspired";
            if (s.Contains("开心") || s.Contains("高兴") || s.Contains("愉快") || s.Contains("轻松") || s.Contains("满足") || s.Contains("安心") || s.Contains("温柔") || s.Contains("笑") || s.Contains("happy"))
                return "happy";
            return "";
        }

        // 1) 给市民附加对应的游戏情绪 StatusEffect
        private void FbApplyMood(AssetCharacter c, string moodText)
        {
            if (!FeedbackEmotionOn || c == null || string.IsNullOrEmpty(moodText)) return;
            FbEnsureCache();
            string bucket = FbClassifyMood(moodText);
            if (string.IsNullOrEmpty(bucket)) return;

            List<ulong> list;
            if (!fbMoodBuckets.TryGetValue(bucket, out list) || list == null || list.Count == 0)
            {
                if ((bucket == "flirty" || bucket == "inspired") && fbMoodBuckets.TryGetValue("happy", out list) && list.Count > 0)
                { }
                else return;
            }

            try
            {
                if (StatusEffectManager.Instance == null) return;
                ulong guid = list[UnityEngine.Random.Range(0, list.Count)];
                AddStatusEffectData data = new AddStatusEffectData();
                data.OverrideDuration = 120f;
                StatusEffectManager.Instance.AddStatusEffectToCharacter(c, guid, data);
                Logger.LogInfo("[FB] mood applied -> " + NameOf(c) + " bucket=" + bucket + " raw=" + moodText + " guid=" + guid);
                Color mc = bucket == "flirty" ? C(0.95f, 0.36f, 0.62f)
                         : bucket == "angry" ? C(0.92f, 0.28f, 0.28f)
                         : bucket == "sad" ? C(0.36f, 0.56f, 0.92f)
                         : bucket == "embarrassed" ? C(0.95f, 0.58f, 0.24f)
                         : C(0.18f, 0.78f, 0.58f);
                FbPushToast(NameOf(c) + " · 情绪：" + moodText, "已同步至游戏内情绪状态", mc);
            }
            catch (Exception e) { Logger.LogWarning("[FB] apply mood fail: " + e.Message); }
        }

        // 2) 推动游戏内两位市民之间的真实关系等级（kind: "romance" / "friend" / "rival"）
        private void FbApplyRelationKind(AssetCharacter a, AssetCharacter b, string kind, int delta, string reason)
        {
            if (!FeedbackRelationOn || a == null || b == null || a == b || delta == 0) return;
            if (a.GUID == 0 || b.GUID == 0) return;
            FbEnsureCache();

            try
            {
                RelationshipManager rm = RelationshipManager.Instance;
                if (rm == null) return;

                if (rm.GetRelationshipBetweenCharacters(a.GUID, b.GUID) == null)
                    rm.CreateNewRelationship(a.GUID, b.GUID);

                string k = (kind ?? "friend").Trim().ToLowerInvariant();
                ulong targetLabel = 0;
                int appliedDelta = Mathf.Clamp(delta, -2, 2);

                if (k == "romance" && fbRomanceLabelGuid != 0)
                {
                    targetLabel = fbRomanceLabelGuid;
                }
                else if (k == "rival")
                {
                    if (fbRivalLabelGuid != 0)
                    {
                        targetLabel = fbRivalLabelGuid;
                        appliedDelta = Mathf.Abs(appliedDelta);   // 敌对标签正向升级
                    }
                    else
                    {
                        // 若游戏未配置独立敌对标签，则扣友谊等级
                        targetLabel = fbFriendLabelGuid;
                        appliedDelta = -Mathf.Abs(appliedDelta);
                    }
                }
                else
                {
                    targetLabel = fbFriendLabelGuid;
                }

                // 若目标标签还没解锁，先解锁（或回退到两人已有标签）
                if (targetLabel != 0)
                {
                    if (!rm.IsRelationshipLabelPresent(a.GUID, b.GUID, targetLabel, true))
                        rm.UnlockLabel(a.GUID, b.GUID, targetLabel, true, false);
                }
                else
                {
                    List<AssetCharacterRelationshipLabelData> existing = rm.GetLabelsBetweenCharacters(a.GUID, b.GUID);
                    if (existing != null && existing.Count > 0) targetLabel = existing[0].LabelGUID;
                }
                if (targetLabel == 0) return;

                int resLvl = rm.IncrementLabelLevel(a.GUID, b.GUID, targetLabel, appliedDelta, true);
                Logger.LogInfo("[FB] relation updated: " + NameOf(a) + " <-> " + NameOf(b)
                    + " kind=" + k + " delta=" + appliedDelta + " newLvl=" + resLvl
                    + (string.IsNullOrEmpty(reason) ? "" : (" (" + reason + ")")));

                string kindCn = k == "romance" ? "暧昧" : (k == "rival" ? "敌对" : "友谊");
                string sign = appliedDelta > 0 ? ("+" + appliedDelta) : appliedDelta.ToString();
                Color rc = k == "romance" ? C(0.96f, 0.32f, 0.58f)
                         : (k == "rival" || appliedDelta < 0) ? C(0.92f, 0.26f, 0.30f)
                         : C(0.16f, 0.78f, 0.58f);
                FbPushToast(NameOf(a) + " ↔ " + NameOf(b) + " · " + kindCn + " " + sign + "（Lv." + resLvl + "）",
                    string.IsNullOrEmpty(reason) ? "已同步至游戏内人际关系" : reason, rc);
            }
            catch (Exception e) { Logger.LogWarning("[FB] apply relation fail: " + e.Message); }
        }

        // 判断两位市民在游戏内是否已有浪漫/恋人关系（已有浪漫关系时，正向私聊优先涨浪漫而不是友谊）
        private bool FbHasRomanceBetween(AssetCharacter a, AssetCharacter b)
        {
            if (a == null || b == null || a == b) return false;
            try
            {
                FbEnsureCache();
                RelationshipManager rm = RelationshipManager.Instance;
                if (rm != null && fbRomanceLabelGuid != 0UL)
                {
                    List<AssetCharacterRelationshipLabelData> lbls = rm.GetLabelsBetweenCharacters(a.GUID, b.GUID);
                    if (lbls != null)
                        for (int i = 0; i < lbls.Count; i++)
                            if (lbls[i].LabelGUID == fbRomanceLabelGuid && lbls[i].Level > 0)
                                return true;
                }
                string txt = GameRelationBetween(a, b);
                if (!string.IsNullOrEmpty(txt))
                {
                    string low = txt.ToLowerInvariant();
                    if (low.Contains("浪") || low.Contains("恋") || low.Contains("爱") || low.Contains("情") || low.Contains("伴侣") || low.Contains("暧昧") || low.Contains("心动") || low.Contains("配偶") || low.Contains("夫妻") || low.Contains("roman") || low.Contains("lover") || low.Contains("crush") || low.Contains("partner") || low.Contains("spouse"))
                        return true;
                }
            }
            catch { }
            return false;
        }

        // 私聊记忆抽取完成后调用（直接复用 MemAbsorb 抽出的 mood 与 favorDelta，零额外 API 费用）
        private void FbOnPrivateChatAbsorbed(AssetCharacter who, string mood, float favorDelta)
        {
            if (who == null) return;
            FbApplyMood(who, mood);

            if (FeedbackRelationOn && HasBoundSelf && Mathf.Abs(favorDelta) >= 0.03f)
            {
                AssetCharacter selfC = GetBoundSelfChar();
                if (selfC != null && selfC != who)
                {
                    bool isRom = (FbClassifyMood(mood) == "flirty")
                        || (favorDelta > 0f && FbHasRomanceBetween(selfC, who));
                    string kind = isRom ? "romance"
                        : (favorDelta < -0.05f ? "rival" : "friend");
                    FbApplyRelationKind(selfC, who, kind, favorDelta > 0f ? 1 : -1, "私聊情绪:" + mood);
                }
            }
        }

        // 3) 群聊 / 附近：后台用副 API 让 LLM 根据对话内容判断市民间关系方向（暧昧/友谊/吵架）与各自情绪
        private const string FbGroupJudgeSys =
            "你在分析《Paralives》市民刚才的对话，判断情绪和两两关系变化。只输出一个 JSON 对象，不要解释、不要代码块：\n" +
            "{\"moods\":[{\"who\":\"市民名\",\"mood\":\"2~4字情绪，如开心/害羞/心动/生气/难过/尴尬/得意\"}]," +
            "\"pairs\":[{\"a\":\"市民A\",\"b\":\"市民B\",\"kind\":\"romance或friend或rival\",\"delta\":1,\"reason\":\"10字内原因\"}]}\n" +
            "规则：\n" +
            "- kind 只能是 romance（暧昧/调情/脸红/打情骂俏/亲密）、friend（友好/熟人互损/默契/关心/拌嘴）、rival（真正严肃的翻脸/恶意羞辱/决裂/真实仇恨）\n" +
            "- **极其重要**：熟人之间的打情骂俏、傲娇嘴硬、毒舌吐槽、开玩笑放狠话（如「滚啊」「脑子抽了」「拧下你头」「挨她一刀」等）绝对不是 rival！请判为 romance 或 friend，或直接不写进 pairs；宁可不判 rival 也绝不误伤打情骂俏！\n" +
            "- delta 为 -2~2 的整数；如果只是平淡闲聊没实质关系变化，pairs 返回空数组 []，绝不硬凑\n" +
            "- 只填写对话里实际出现过的市民名。";

        private void FbJudgeGroupDialogue(List<AssetCharacter> participants, string transcript)
        {
            if (!FeedbackEmotionOn && !FeedbackRelationOn) return;
            if (fbJudgeBusy || participants == null || participants.Count < 2) return;
            if (string.IsNullOrEmpty(transcript) || transcript.Trim().Length < 8) return;

            // 至少 90 秒冷却一次 LLM 裁判，避免连续点群聊疯狂调用
            float now = Time.realtimeSinceStartup;
            float nextAt;
            if (fbPairCooldown.TryGetValue("__judge__", out nextAt) && now < nextAt) return;
            fbPairCooldown["__judge__"] = now + 90f;

            List<AssetCharacter> snap = new List<AssetCharacter>();
            for (int i = 0; i < participants.Count; i++)
                if (participants[i] != null) snap.Add(participants[i]);
            if (snap.Count < 2) return;

            StartCoroutine(FbJudgeGroupCo(snap, transcript));
        }

        // 极简性格/说话方式摘录（仅取 personality + speech，不碰背景故事，防污染记忆 facts）
        private string CharToneHint(AssetCharacter c)
        {
            if (c == null || !UseHandwrittenPersona(c)) return "";
            try
            {
                PersonaCard pc = PersonaLoad(c);
                if (pc == null) return "";
                string p = (pc.personality ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                string s = (pc.speech ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                string joined = (p.Length > 0 && s.Length > 0) ? (p + "；说话方式：" + s) : (p.Length > 0 ? p : s);
                return joined;
            }
            catch { return ""; }
        }

        // 读取任意两位市民在游戏本体中的真实关系标签（供群聊裁判参考，防止把情侣/挚友拌嘴判成敌对）
        private string GameRelationBetween(AssetCharacter a, AssetCharacter b)
        {
            if (a == null || b == null || a == b) return "";
            try
            {
                RelationshipManager rm = RelationshipManager.Instance;
                if (rm == null) return "";
                List<AssetCharacterRelationshipLabelData> lbls = rm.GetLabelsBetweenCharacters(a.GUID, b.GUID);
                if (lbls != null && lbls.Count > 0)
                {
                    List<string> parts = new List<string>();
                    for (int i = 0; i < lbls.Count; i++)
                    {
                        string nm = ResolveGameName(lbls[i].LabelGUID);
                        if (string.IsNullOrEmpty(nm)) continue;
                        parts.Add(lbls[i].Level > 0 ? (nm + " Lv." + lbls[i].Level) : nm);
                    }
                    if (parts.Count > 0) return string.Join("、", parts.ToArray());
                }
            }
            catch { }
            return "";
        }

        private IEnumerator FbJudgeGroupCo(List<AssetCharacter> snap, string transcript)
        {
            fbJudgeBusy = true;
            StringBuilder u = new StringBuilder();
            u.Append("【参与市民与性格参考（仅用于判断语气，区分傲娇嘴硬 vs 真生气）】\n");
            for (int i = 0; i < snap.Count; i++)
            {
                u.Append("- ").Append(NameOf(snap[i]));
                string th = CharToneHint(snap[i]);
                if (th.Length > 0) u.Append("：").Append(th);
                u.Append('\n');
            }
            // 附带市民两两之间游戏内已有的真实关系
            StringBuilder pairRel = new StringBuilder();
            for (int i = 0; i < snap.Count; i++)
                for (int j = i + 1; j < snap.Count; j++)
                {
                    string r = GameRelationBetween(snap[i], snap[j]);
                    if (r.Length > 0)
                        pairRel.Append("- ").Append(NameOf(snap[i])).Append(" ↔ ").Append(NameOf(snap[j]))
                            .Append("：").Append(r).Append('\n');
                }
            if (pairRel.Length > 0)
                u.Append("【游戏内已有关系】\n").Append(pairRel.ToString());
            u.Append("【刚才的对话】\n").Append(transcript);

            string outTxt = null;
            string err = null;
            yield return LlmAskSub(FbGroupJudgeSys, u.ToString(), SubMaxTokens(), 0.3f,
                delegate(string s) { outTxt = s; },
                delegate(string e) { err = e; });

            fbJudgeBusy = false;
            if (err != null || string.IsNullOrEmpty(outTxt))
            {
                if (err != null) Logger.LogWarning("[FB] group judge fail: " + err);
                yield break;
            }

            JObject o = MemExtractJson(outTxt);
            if (o == null) yield break;

            // 应用各人情绪 Buff
            if (FeedbackEmotionOn && o["moods"] is JArray)
            {
                JArray ma = (JArray)o["moods"];
                for (int i = 0; i < ma.Count; i++)
                {
                    JObject mo = ma[i] as JObject;
                    if (mo == null) continue;
                    string who = mo["who"] == null ? "" : ((string)mo["who"]).Trim();
                    string mood = mo["mood"] == null ? "" : ((string)mo["mood"]).Trim();
                    AssetCharacter c = FbFindInSnap(snap, who);
                    if (c != null && !string.IsNullOrEmpty(mood))
                        FbApplyMood(c, mood);
                }
            }

            // 应用两两关系变化（恋爱 / 友谊 / 敌对）
            if (FeedbackRelationOn && o["pairs"] is JArray)
            {
                JArray pa = (JArray)o["pairs"];
                for (int i = 0; i < pa.Count; i++)
                {
                    JObject po = pa[i] as JObject;
                    if (po == null) continue;
                    string na = po["a"] == null ? "" : ((string)po["a"]).Trim();
                    string nb = po["b"] == null ? "" : ((string)po["b"]).Trim();
                    string kind = po["kind"] == null ? "friend" : ((string)po["kind"]).Trim();
                    int delta = 0;
                    try { if (po["delta"] != null) delta = (int)po["delta"]; } catch { }
                    string reason = po["reason"] == null ? "" : ((string)po["reason"]).Trim();
                    if (delta == 0) continue;

                    AssetCharacter ca = FbFindInSnap(snap, na);
                    AssetCharacter cb = FbFindInSnap(snap, nb);
                    if (ca != null && cb != null && ca != cb)
                        FbApplyRelationKind(ca, cb, kind, delta, reason);
                }
            }
        }

        private AssetCharacter FbFindInSnap(List<AssetCharacter> snap, string name)
        {
            if (string.IsNullOrEmpty(name) || snap == null) return null;
            for (int i = 0; i < snap.Count; i++)
                if (string.Equals(NameOf(snap[i]), name, StringComparison.OrdinalIgnoreCase)) return snap[i];
            return null;
        }

        // 屏幕右上角轻量浮动提示胶囊（跟随手机三档缩放 sc，清晰可读，点击关闭）
        private void DrawFeedbackToasts()
        {
            if (fbToasts.Count == 0) return;
            float now = Time.realtimeSinceStartup;
            for (int i = fbToasts.Count - 1; i >= 0; i--)
                if (now >= fbToasts[i].until) fbToasts.RemoveAt(i);
            if (fbToasts.Count == 0) return;

            BuildAppUi();
            Matrix4x4 oldM = GUI.matrix;
            Color oldC = GUI.color;
            float s = Mathf.Clamp(sc, 0.8f, 1.4f);
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1f));

            float scrW = Screen.width / s;
            float tw = Mathf.Min(316f, scrW - 24f);
            float th = 58f;
            float gap = 8f;
            float rx = scrW - tw - 16f;
            float ry = 16f;

            for (int i = 0; i < fbToasts.Count; i++)
            {
                FbToastItem it = fbToasts[i];
                float elapsed = now - it.showAt;
                float remain = it.until - now;
                float enter = Mathf.Clamp01(elapsed / 0.22f);
                float exit = Mathf.Clamp01(remain / 0.35f);
                float alpha = Mathf.Min(enter, exit);
                float slideX = (1f - enter) * 28f;

                GUI.color = new Color(1f, 1f, 1f, alpha);
                Rect card = new Rect(rx + slideX, ry, tw, th);
                ApFill(new Rect(card.x - 1f, card.y - 1f, card.width + 2f, card.height + 2f), 15f,
                    new Color(it.accent.r, it.accent.g, it.accent.b, 0.55f));
                ApFill(card, 14f, WxFloat);

                // 左侧彩色指示条
                ApFill(new Rect(card.x + 10f, card.y + 11f, 4f, th - 22f), 2f, it.accent);

                GUI.Label(new Rect(card.x + 22f, card.y + 8f, tw - 32f, 22f),
                    WxClip(it.title, 24), St(13, WxInk, TextAnchor.MiddleLeft, true));
                GUI.Label(new Rect(card.x + 22f, card.y + 30f, tw - 32f, 18f),
                    WxClip(it.sub, 28), St(11, WxSub, TextAnchor.MiddleLeft, false));

                if (GUI.Button(card, GUIContent.none, GUIStyle.none))
                {
                    fbToasts.RemoveAt(i);
                    break;
                }
                ry += th + gap;
            }

            GUI.color = oldC;
            GUI.matrix = oldM;
        }
    }
}
