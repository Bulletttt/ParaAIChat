using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        // ================= 聊天约见 & 到点自动出发系统（玩家家 / 任意地段类型如咖啡馆、公园等） =================

        private class MeetupLotInfo
        {
            public ulong lotGuid;
            public ulong realLotGuid;
            public ulong ownerHhGuid;
            public ulong lotTypeGuid;
            public ulong visitorRuleGuid;
            public bool canVisit;
            public string displayName = "";
            public string lotTypeName = "";
            public string lotTypeEn = "";
            public Vector3 avgPos;
        }

        private class MeetupTask
        {
            public string id = "";
            public string saveGuid = "";
            public string charKey = "";
            public string charName = "";
            public ulong lotGuid = 0UL;
            public ulong realLotGuid = 0UL;
            public ulong lotTypeGuid = 0UL;
            public ulong visitorRuleGuid = 0UL;
            public string placeLabel = "";
            public string timeLabel = "";
            public double triggerTotalMin = 0.0;
            public bool isHomeVisit = false;
            public bool dispatched = false;
        }

        private class MeetupHistoryItem
        {
            public string saveGuid = "";
            public string charKey = "";
            public string charName = "";
            public string placeLabel = "";
            public bool isHomeVisit = false;
            public ulong lotGuid = 0UL;
            public ulong realLotGuid = 0UL;
            public double dispatchedAtMin = 0.0;
            public double arrivedAtMin = 0.0;
            public double leftAtMin = 0.0;
            public double offLotSinceMin = 0.0;
        }

        private static string MeetupCurrentSaveGuid()
        {
            try
            {
                if (SavedGameManager.Instance != null && SavedGameManager.Instance.CurrentSavedGameGUID != 0UL)
                    return "save_" + SavedGameManager.Instance.CurrentSavedGameGUID.ToString();
            }
            catch { }
            return "";
        }

        private static bool MeetupSameSave(string itemSave, string curSave)
        {
            if (string.IsNullOrEmpty(curSave) || string.IsNullOrEmpty(itemSave)) return true;
            return string.Equals(itemSave, curSave, StringComparison.OrdinalIgnoreCase);
        }

        private readonly List<MeetupLotInfo> meetupLotCache = new List<MeetupLotInfo>();
        private float meetupLotCacheAt = -999f;
        private readonly List<MeetupTask> meetupTasks = new List<MeetupTask>();
        private readonly List<MeetupHistoryItem> meetupHistory = new List<MeetupHistoryItem>();
        private bool meetupLoaded = false;
        private float meetupNextTickAt = 0f;

        private string MeetupSavePath()
        {
            return Path.Combine(DataRoot, "meetups.json");
        }

        private void MeetupLoad()
        {
            if (meetupLoaded) return;
            meetupLoaded = true;
            meetupTasks.Clear();
            meetupHistory.Clear();
            try
            {
                string p = MeetupSavePath();
                if (!File.Exists(p)) return;
                string raw = File.ReadAllText(p, Encoding.UTF8).Trim();
                if (string.IsNullOrEmpty(raw)) return;
                JArray arr = null;
                JArray histArr = null;
                if (raw.StartsWith("["))
                {
                    arr = JArray.Parse(raw);
                }
                else
                {
                    JObject root = JObject.Parse(raw);
                    arr = root["tasks"] as JArray;
                    histArr = root["history"] as JArray;
                }
                if (arr != null)
                {
                    for (int i = 0; i < arr.Count; i++)
                    {
                        JObject jo = arr[i] as JObject;
                        if (jo == null) continue;
                        MeetupTask t = new MeetupTask();
                        t.id = jo["id"] != null ? (string)jo["id"] : Guid.NewGuid().ToString("N").Substring(0, 8);
                        t.saveGuid = jo["saveGuid"] != null ? (string)jo["saveGuid"] : "";
                        t.charKey = jo["charKey"] != null ? (string)jo["charKey"] : "";
                        t.charName = jo["charName"] != null ? (string)jo["charName"] : "";
                        t.lotGuid = jo["lotGuid"] != null ? (ulong)jo["lotGuid"] : 0UL;
                        t.realLotGuid = jo["realLotGuid"] != null ? (ulong)jo["realLotGuid"] : 0UL;
                        t.lotTypeGuid = jo["lotTypeGuid"] != null ? (ulong)jo["lotTypeGuid"] : 0UL;
                        t.visitorRuleGuid = jo["visitorRuleGuid"] != null ? (ulong)jo["visitorRuleGuid"] : 0UL;
                        t.placeLabel = jo["placeLabel"] != null ? (string)jo["placeLabel"] : "";
                        t.timeLabel = jo["timeLabel"] != null ? (string)jo["timeLabel"] : "";
                        t.triggerTotalMin = jo["triggerTotalMin"] != null ? (double)jo["triggerTotalMin"] : 0.0;
                        t.isHomeVisit = jo["isHomeVisit"] != null && (bool)jo["isHomeVisit"];
                        t.dispatched = jo["dispatched"] != null && (bool)jo["dispatched"];
                        if (!t.dispatched && !string.IsNullOrEmpty(t.charKey) && t.lotGuid != 0UL)
                            meetupTasks.Add(t);
                    }
                }
                if (histArr != null)
                {
                    for (int i = 0; i < histArr.Count; i++)
                    {
                        JObject jo = histArr[i] as JObject;
                        if (jo == null) continue;
                        MeetupHistoryItem h = new MeetupHistoryItem();
                        h.saveGuid = jo["saveGuid"] != null ? (string)jo["saveGuid"] : "";
                        h.charKey = jo["charKey"] != null ? (string)jo["charKey"] : "";
                        h.charName = jo["charName"] != null ? (string)jo["charName"] : "";
                        h.placeLabel = jo["placeLabel"] != null ? (string)jo["placeLabel"] : "";
                        h.isHomeVisit = jo["isHomeVisit"] != null && (bool)jo["isHomeVisit"];
                        h.lotGuid = jo["lotGuid"] != null ? (ulong)jo["lotGuid"] : 0UL;
                        h.realLotGuid = jo["realLotGuid"] != null ? (ulong)jo["realLotGuid"] : 0UL;
                        h.dispatchedAtMin = jo["dispatchedAtMin"] != null ? (double)jo["dispatchedAtMin"] : 0.0;
                        h.arrivedAtMin = jo["arrivedAtMin"] != null ? (double)jo["arrivedAtMin"] : 0.0;
                        h.leftAtMin = jo["leftAtMin"] != null ? (double)jo["leftAtMin"] : 0.0;
                        if (!string.IsNullOrEmpty(h.charKey))
                            meetupHistory.Add(h);
                    }
                }
            }
            catch (Exception e) { Logger.LogWarning("[MEETUP] load fail: " + e.Message); }
        }

        private void MeetupSave()
        {
            try
            {
                JObject root = new JObject();
                JArray arr = new JArray();
                for (int i = 0; i < meetupTasks.Count; i++)
                {
                    MeetupTask t = meetupTasks[i];
                    if (t == null || t.dispatched) continue;
                    JObject jo = new JObject();
                    jo["id"] = t.id;
                    if (!string.IsNullOrEmpty(t.saveGuid)) jo["saveGuid"] = t.saveGuid;
                    jo["charKey"] = t.charKey;
                    jo["charName"] = t.charName;
                    jo["lotGuid"] = t.lotGuid;
                    jo["realLotGuid"] = t.realLotGuid;
                    jo["lotTypeGuid"] = t.lotTypeGuid;
                    jo["visitorRuleGuid"] = t.visitorRuleGuid;
                    jo["placeLabel"] = t.placeLabel;
                    jo["timeLabel"] = t.timeLabel;
                    jo["triggerTotalMin"] = t.triggerTotalMin;
                    jo["isHomeVisit"] = t.isHomeVisit;
                    jo["dispatched"] = t.dispatched;
                    arr.Add(jo);
                }
                JArray histArr = new JArray();
                int hStart = Math.Max(0, meetupHistory.Count - 20);
                for (int i = hStart; i < meetupHistory.Count; i++)
                {
                    MeetupHistoryItem h = meetupHistory[i];
                    if (h == null || string.IsNullOrEmpty(h.charKey)) continue;
                    JObject jo = new JObject();
                    if (!string.IsNullOrEmpty(h.saveGuid)) jo["saveGuid"] = h.saveGuid;
                    jo["charKey"] = h.charKey;
                    jo["charName"] = h.charName;
                    jo["placeLabel"] = h.placeLabel;
                    jo["isHomeVisit"] = h.isHomeVisit;
                    jo["lotGuid"] = h.lotGuid;
                    jo["realLotGuid"] = h.realLotGuid;
                    jo["dispatchedAtMin"] = h.dispatchedAtMin;
                    jo["arrivedAtMin"] = h.arrivedAtMin;
                    jo["leftAtMin"] = h.leftAtMin;
                    histArr.Add(jo);
                }
                root["tasks"] = arr;
                root["history"] = histArr;
                WriteJsonAtomic(MeetupSavePath(), root.ToString());
            }
            catch (Exception e) { Logger.LogWarning("[MEETUP] save fail: " + e.Message); }
        }

        private ulong MeetupGetPlayerHouseholdGuid()
        {
            try
            {
                AssetCharacter selfC = GetBoundSelfChar();
                if (selfC != null && selfC.Household != null && selfC.Household.GUID != 0UL)
                    return selfC.Household.GUID;
                AssetCharacter sel = GetGameSelectedChar();
                if (sel != null && sel.Household != null && sel.Household.GUID != 0UL)
                    return sel.Household.GUID;
                if (members != null && members.Count > 0 && members[0] != null && members[0].Household != null)
                    return members[0].Household.GUID;
            }
            catch { }
            return 0UL;
        }

        private List<MeetupLotInfo> MeetupGetTownLots(bool force = false)
        {
            float now = Time.realtimeSinceStartup;
            if (!force && meetupLotCache.Count > 0 && (now - meetupLotCacheAt) < 20f)
                return meetupLotCache;

            meetupLotCache.Clear();
            meetupLotCacheAt = now;

            try
            {
                Setting.LotTypes lts = null;
                try { lts = Settings.Get<Setting.LotTypes>(); } catch { }

                LotPerimeterZoneObject[] zones = UnityEngine.Object.FindObjectsOfType<LotPerimeterZoneObject>();
                if (zones != null)
                {
                    HashSet<ulong> seen = new HashSet<ulong>();
                    for (int i = 0; i < zones.Length; i++)
                    {
                        LotPerimeterZoneObject z = zones[i];
                        if (z == null || z.IsSpecialLot) continue;
                        ulong lg = z.LotGUID;
                        ulong rlg = (z.RealLotGUID != 0UL) ? z.RealLotGUID : lg;
                        if (lg == 0UL && rlg == 0UL) continue;
                        if (lg == 0UL) lg = rlg;
                        if (seen.Contains(lg)) continue;
                        seen.Add(lg);

                        MeetupLotInfo info = new MeetupLotInfo();
                        info.lotGuid = lg;
                        info.realLotGuid = rlg;
                        info.ownerHhGuid = z.HouseholdOwnerGUID;
                        info.avgPos = z.AveragePosition;

                        string dn = (z.DisplayName ?? "").Trim();
                        if (!string.IsNullOrEmpty(dn))
                        {
                            try { if (TranslationManager.Has(dn)) dn = (TranslationManager.Get(dn) ?? dn).Trim(); } catch { }
                        }
                        info.displayName = dn;

                        try
                        {
                            AssetLot lot = null;
                            if (AssetManager.Instance != null)
                                lot = (AssetManager.Instance.GetAsset(rlg) as AssetLot) ?? (AssetManager.Instance.GetAsset(lg) as AssetLot);
                            if (lot == null && LotManager.Instance != null)
                                lot = LotManager.Instance.GetLotByGUID(rlg) ?? LotManager.Instance.GetLotByGUID(lg);
                            if (lot != null)
                            {
                                if (string.IsNullOrEmpty(info.displayName) && !string.IsNullOrEmpty(lot.PremadeLotName))
                                    info.displayName = lot.PremadeLotName.Trim();
                                if (lot.Data != null && lot.Data.LotTypeGUID != 0UL)
                                {
                                    info.lotTypeGuid = lot.Data.LotTypeGUID;
                                    if (lts != null && lts.AllLotTypes != null)
                                    {
                                        for (int k = 0; k < lts.AllLotTypes.Length; k++)
                                        {
                                            Setting.LotType lt = lts.AllLotTypes[k];
                                            if (lt == null || lt.GUID != info.lotTypeGuid) continue;
                                            info.canVisit = lt.CanBeVisitedByPlayer;
                                            info.visitorRuleGuid = lt.VisitorTownAutonomyRuleToInject;
                                            info.lotTypeEn = (lt.DisplayName ?? "").Trim();
                                            string tn = "";
                                            if (!string.IsNullOrEmpty(lt.TranslationKey) && TranslationManager.Has(lt.TranslationKey))
                                                tn = (TranslationManager.Get(lt.TranslationKey) ?? "").Trim();
                                            if (string.IsNullOrEmpty(tn)) tn = info.lotTypeEn;
                                            info.lotTypeName = tn;
                                            break;
                                        }
                                    }
                                }
                            }
                        }
                        catch { }

                        meetupLotCache.Add(info);
                    }
                }
            }
            catch (Exception e) { Logger.LogWarning("[MEETUP] scan town lots: " + e.Message); }

            return meetupLotCache;
        }

        // 汇总本镇可公开前往的地段类型（去重，供提示词让 AI 和玩家直接说「咖啡馆/公园」即可约见）
        private string MeetupPublicTypeListText()
        {
            List<MeetupLotInfo> lots = MeetupGetTownLots(false);
            List<string> types = new List<string>();
            for (int i = 0; i < lots.Count; i++)
            {
                MeetupLotInfo l = lots[i];
                if (l.ownerHhGuid != 0UL) continue;
                if (!l.canVisit && l.visitorRuleGuid == 0UL) continue;
                string lbl = !string.IsNullOrEmpty(l.lotTypeName) ? l.lotTypeName : l.displayName;
                if (string.IsNullOrEmpty(lbl)) continue;
                if (!types.Contains(lbl)) types.Add(lbl);
                if (types.Count >= 12) break;
            }
            return types.Count > 0 ? string.Join("、", types.ToArray()) : "";
        }

        // 注入到私聊系统提示词的约见协议
        private string MeetupPromptRule(AssetCharacter targetChar)
        {
            string pubTypes = MeetupPublicTypeListText();
            StringBuilder sb = new StringBuilder();
            sb.Append("- **【线下约见协议】**如果对方在聊天里约你「现在/立刻/马上」或「几点（如 18:00、今晚7点、明天上午10点）」去某个地点见面（包括来对方家「我家」、或去本镇的公共场所");
            if (!string.IsNullOrEmpty(pubTypes))
                sb.Append("，本镇当前有的公共地段类型：").Append(pubTypes);
            sb.Append("）：\n");
            sb.Append("  1. **不要有求必应！**先按真人逻辑判断是否愿意/方便赴约：结合你们的关系亲疏（不熟/普通认识的人不会随便上门或大半夜赴约，关系差或闹别扭时更可能拒绝）、你的性格（宅/慢热/高冷/挑剔的人不会轻易答应）以及此刻游戏时间与你的状态（深夜凌晨、上班/上学、困累/心情差/正在忙时，完全可以自然婉拒、吐槽太晚了，或改约明天/其他时间）。\n");
            sb.Append("  2. 只有当你**真的愿意且方便、明确答应赴约**时，才在回复末尾另起一行附上隐藏指令（用户看不到，游戏会自动让你的市民到点出发）：\n");
            sb.Append("     `[约见:时间:地点]`（时间写 `NOW` 表示立刻出发，或写 24 小时制 `HH:mm` 如 `19:00`，明天则写 `+1D:10:00`；地点写 `我家` 或地段类型/地名如 `咖啡馆`/`公园`）。\n");
            sb.Append("  3. 婉拒、推脱、改天再约、开玩笑、或还没定下时间地点时，**绝不输出**该标签。\n");
            return sb.ToString();
        }

        // 把地点标签转成对 NPC 视角 100% 无歧义的称呼（同住一家 -> 你们住的家；玩家家 -> 玩家名+家；NPC 自己家 -> 你自己家）
        private string MeetupPlaceForAi(AssetCharacter targetChar, string rawPlace)
        {
            string p = (rawPlace ?? "").Trim();
            if (string.IsNullOrEmpty(p)) return "约好的地方";
            AssetCharacter selfC = GetBoundSelfChar();
            bool sameHousehold = (selfC != null && targetChar != null
                && selfC.Household != null && targetChar.Household != null
                && selfC.Household.GUID != 0UL && selfC.Household.GUID == targetChar.Household.GUID);

            if (p == "我家")
            {
                if (sameHousehold) return "你们住的家";
                string selfName = (selfC != null) ? NameOf(selfC) : "";
                if (!string.IsNullOrEmpty(selfName)) return selfName + "家";
                return "对方家";
            }
            if (targetChar != null)
            {
                string tn = NameOf(targetChar);
                if (!string.IsNullOrEmpty(tn) && p == (tn + "家"))
                    return sameHousehold ? "你们住的家" : "你自己家";
            }
            return p;
        }

        // 注入到实时场景上下文（私聊 + 主动发微信共用），让市民清楚知道自己是否已经赴约/已来过并离开，绝不失忆重演
        private string MeetupBuildFactLine(AssetCharacter c)
        {
            if (c == null) return "";
            MeetupLoad();
            string curSave = MeetupCurrentSaveGuid();
            string ck = FileKeyOf(c);
            MeetupTask pend = MeetupFindPendingFor(c);
            if (pend != null)
            {
                string pPlace = MeetupPlaceForAi(c, pend.placeLabel);
                return "【近期约见状态】你和对方已约好 " + pend.timeLabel + " 去「" + pPlace + "」（尚未到点出发）。";
            }

            double curTotal = 0.0;
            try { curTotal = ParaTime.TotalMinutes; } catch { }
            if (curTotal <= 0.0) return "";

            for (int i = meetupHistory.Count - 1; i >= 0; i--)
            {
                MeetupHistoryItem h = meetupHistory[i];
                if (h == null || !MeetupSameSave(h.saveGuid, curSave)) continue;
                if (!string.Equals(h.charKey, ck, StringComparison.OrdinalIgnoreCase)) continue;
                double elapsedSinceDispatch = curTotal - h.dispatchedAtMin;
                if (elapsedSinceDispatch < -5.0 || elapsedSinceDispatch > 720.0) continue; // 仅参考 12 游戏小时内（且非倒退切档）
                string placeForAi = MeetupPlaceForAi(c, h.placeLabel);

                if (h.arrivedAtMin > 0.0 && h.leftAtMin > 0.0)
                {
                    int agoMin = Math.Max(1, (int)Math.Round(curTotal - h.leftAtMin));
                    string agoTxt = agoMin >= 60 ? ((agoMin / 60) + " 小时") : (agoMin + " 分钟");
                    return "【近期约见事实】你刚才已经赴约去过「" + placeForAi + "」（约 " + agoTxt + " 前已离开），上次约见已经完成了！绝对不要再把上次约见当成「还没去」或重复问「要不要过去/家里收拾好了没」；如果要提，请顺着「刚才见完面/去玩过之后」自然聊。";
                }
                if (h.arrivedAtMin > 0.0 && h.leftAtMin <= 0.0)
                {
                    return "【近期约见事实】你已经按约定来到「" + placeForAi + "」了（目前就在现场），绝对不要说「还没去/等会儿过去」。";
                }
                if (elapsedSinceDispatch <= 90.0)
                {
                    return "【近期约见事实】你刚才已经动身前往「" + placeForAi + "」赴约了（正在路上或刚到门前），不要再重复约定同一件事。";
                }
                return "【近期约见事实】你之前答应去「" + placeForAi + "」的那次约见已经过去一段时间（视作已去过/已结束），不要再当成「还没去」来重复追问。";
            }
            return "";
        }

        private void MeetupRecordHistory(MeetupTask task, bool alreadyArrived)
        {
            if (task == null || string.IsNullOrEmpty(task.charKey)) return;
            double nowMin = 0.0;
            try { nowMin = ParaTime.TotalMinutes; } catch { }
            if (nowMin <= 0.0) return;
            string sg = !string.IsNullOrEmpty(task.saveGuid) ? task.saveGuid : MeetupCurrentSaveGuid();

            for (int i = meetupHistory.Count - 1; i >= 0; i--)
                if (string.Equals(meetupHistory[i].charKey, task.charKey, StringComparison.OrdinalIgnoreCase)
                    && MeetupSameSave(meetupHistory[i].saveGuid, sg))
                    meetupHistory.RemoveAt(i);

            MeetupHistoryItem h = new MeetupHistoryItem();
            h.saveGuid = sg;
            h.charKey = task.charKey;
            h.charName = task.charName;
            h.placeLabel = task.placeLabel;
            h.isHomeVisit = task.isHomeVisit;
            h.lotGuid = task.lotGuid;
            h.realLotGuid = task.realLotGuid;
            h.dispatchedAtMin = nowMin;
            h.arrivedAtMin = alreadyArrived ? nowMin : 0.0;
            h.leftAtMin = 0.0;
            h.offLotSinceMin = 0.0;
            meetupHistory.Add(h);
            while (meetupHistory.Count > 20) meetupHistory.RemoveAt(0);
            MeetupSave();
        }

        private static readonly string[][] MeetupSynonyms = new string[][]
        {
            new string[] { "咖啡", "咖啡厅", "咖啡馆", "咖啡店", "cafe", "coffee" },
            new string[] { "公园", "广场", "park", "plaza" },
            new string[] { "健身", "健身房", "运动", "体育馆", "gym", "fitness" },
            new string[] { "酒吧", "酒馆", "小酒馆", "清吧", "bar", "pub", "tavern", "lounge" },
            new string[] { "餐厅", "饭店", "餐馆", "西餐厅", "食堂", "小馆", "restaurant", "bistro", "diner", "bakery", "面包" },
            new string[] { "图书", "图书馆", "书店", "书吧", "library", "book" },
            new string[] { "超市", "商店", "商场", "便利店", "集市", "买菜", "shop", "store", "market", "grocery", "mall" },
            new string[] { "博物", "博物馆", "美术馆", "画廊", "museum", "gallery", "art" },
            new string[] { "海滩", "海边", "沙滩", "beach" },
            new string[] { "泳池", "游泳", "游泳馆", "pool" },
            new string[] { "理发", "美容", "美发", "spa", "salon" },
            new string[] { "学校", "校园", "school" },
            new string[] { "医院", "诊所", "hospital", "clinic" },
            new string[] { "电影", "影院", "剧院", "cinema", "theater", "theatre" }
        };

        private static bool MeetupMatchesQuery(MeetupLotInfo lot, string q)
        {
            if (lot == null || string.IsNullOrEmpty(q)) return false;
            string ql = q.ToLowerInvariant();
            string dn = (lot.displayName ?? "").ToLowerInvariant();
            string tn = (lot.lotTypeName ?? "").ToLowerInvariant();
            string en = (lot.lotTypeEn ?? "").ToLowerInvariant();

            if (!string.IsNullOrEmpty(dn) && (dn.Contains(ql) || ql.Contains(dn))) return true;
            if (!string.IsNullOrEmpty(tn) && (tn.Contains(ql) || ql.Contains(tn))) return true;
            if (!string.IsNullOrEmpty(en) && (en.Contains(ql) || ql.Contains(en))) return true;

            for (int i = 0; i < MeetupSynonyms.Length; i++)
            {
                string[] grp = MeetupSynonyms[i];
                bool qHit = false;
                for (int j = 0; j < grp.Length; j++)
                    if (ql.Contains(grp[j])) { qHit = true; break; }
                if (!qHit) continue;
                for (int j = 0; j < grp.Length; j++)
                {
                    if ((!string.IsNullOrEmpty(dn) && dn.Contains(grp[j]))
                        || (!string.IsNullOrEmpty(tn) && tn.Contains(grp[j]))
                        || (!string.IsNullOrEmpty(en) && en.Contains(grp[j])))
                        return true;
                }
            }
            return false;
        }

        private MeetupLotInfo MeetupResolvePlace(string placeRaw, AssetCharacter targetChar, out string label, out bool isHomeVisit)
        {
            label = (placeRaw ?? "").Trim();
            isHomeVisit = false;
            List<MeetupLotInfo> lots = MeetupGetTownLots(false);
            if (lots.Count == 0) lots = MeetupGetTownLots(true);

            ulong playerHh = MeetupGetPlayerHouseholdGuid();
            ulong targetHh = (targetChar != null && targetChar.Household != null) ? targetChar.Household.GUID : 0UL;
            string pl = label.ToLowerInvariant();

            // 1) 「我家 / 家里 / 来我家」→ 玩家家庭住宅地块
            if (pl == "家" || pl.Contains("我家") || pl.Contains("家里") || pl.Contains("我这") || pl.Contains("来找我"))
            {
                if (playerHh != 0UL)
                {
                    for (int i = 0; i < lots.Count; i++)
                    {
                        if (lots[i].ownerHhGuid == playerHh)
                        {
                            isHomeVisit = true;
                            label = "我家";
                            return lots[i];
                        }
                    }
                }
                // 兜底：从当前选中市民所在住宅拿
                AssetCharacter selfC = GetBoundSelfChar() ?? GetGameSelectedChar();
                if (selfC != null && selfC.Data != null && selfC.Data.OnLotPerimeterZone != null)
                {
                    ulong lg = selfC.Data.OnLotPerimeterZone.LotGUID;
                    for (int i = 0; i < lots.Count; i++)
                        if (lots[i].lotGuid == lg || lots[i].realLotGuid == lg)
                        { isHomeVisit = true; label = "我家"; return lots[i]; }
                }
            }

            // 2) 「你家 / 去你家」→ 对方家庭住宅地块
            if (pl.Contains("你家") || pl.Contains("他家") || pl.Contains("她家"))
            {
                if (targetHh != 0UL)
                {
                    for (int i = 0; i < lots.Count; i++)
                        if (lots[i].ownerHhGuid == targetHh)
                        {
                            isHomeVisit = true;
                            label = (targetChar != null ? NameOf(targetChar) : "对方") + "家";
                            return lots[i];
                        }
                }
            }

            // 3) 优先匹配公共地段（支持按地段类型如「咖啡厅」「公园」直接命中，不必写完整地名）
            for (int i = 0; i < lots.Count; i++)
            {
                if (lots[i].ownerHhGuid != 0UL) continue;
                if (MeetupMatchesQuery(lots[i], label))
                {
                    string nice = !string.IsNullOrEmpty(lots[i].displayName)
                        ? lots[i].displayName
                        : (!string.IsNullOrEmpty(lots[i].lotTypeName) ? lots[i].lotTypeName : label);
                    if (!string.IsNullOrEmpty(lots[i].lotTypeName) && nice != lots[i].lotTypeName && !nice.Contains(lots[i].lotTypeName))
                        label = nice + "（" + lots[i].lotTypeName + "）";
                    else
                        label = nice;
                    return lots[i];
                }
            }

            // 4) 其次匹配任意地段名称（含其他家庭住宅）
            for (int i = 0; i < lots.Count; i++)
            {
                if (MeetupMatchesQuery(lots[i], label))
                {
                    label = !string.IsNullOrEmpty(lots[i].displayName) ? lots[i].displayName : label;
                    return lots[i];
                }
            }

            return null;
        }

        private static bool MeetupParseTimeSpec(string timeRaw, out double triggerTotalMin, out string prettyTime, out bool isNow)
        {
            triggerTotalMin = 0.0;
            prettyTime = "";
            isNow = false;
            string ts = (timeRaw ?? "").Trim().ToUpperInvariant();
            double nowTotal = 0.0;
            float nowMod = 0f;
            try { nowTotal = ParaTime.TotalMinutes; nowMod = ParaTime.MinutesOfDay; } catch { }

            if (string.IsNullOrEmpty(ts) || ts == "NOW" || ts.Contains("现在") || ts.Contains("立刻") || ts.Contains("马上"))
            {
                isNow = true;
                triggerTotalMin = nowTotal;
                prettyTime = "现在";
                return true;
            }

            int dayOffset = 0;
            if (ts.StartsWith("+1D:") || ts.StartsWith("+1D：") || ts.StartsWith("明天"))
            {
                dayOffset = 1;
                ts = Regex.Replace(ts, @"^(\+1D[:：]|明天\s*)", "");
            }
            else if (ts.StartsWith("今天") || ts.StartsWith("今晚") || ts.StartsWith("今早"))
            {
                ts = ts.Substring(2).Trim();
            }

            Match m = Regex.Match(ts, @"(\d{1,2})\s*[:：点时]\s*(半|\d{0,2})");
            if (!m.Success) return false;
            int hh = 0, mm = 0;
            int.TryParse(m.Groups[1].Value, out hh);
            if (m.Groups[2].Value == "半") mm = 30;
            else if (m.Groups[2].Value.Length > 0) int.TryParse(m.Groups[2].Value, out mm);
            if (hh < 0 || hh > 23 || mm < 0 || mm > 59) return false;

            double targetMod = hh * 60.0 + mm;
            double dayStart = nowTotal - nowMod;
            if (dayOffset == 0 && targetMod < nowMod - 5.0)
                dayOffset = 1; // 约定的时刻今天已过，自动顺延到明天
            triggerTotalMin = dayStart + dayOffset * 1440.0 + targetMod;
            prettyTime = (dayOffset > 0 ? "明天 " : "") + hh.ToString("00") + ":" + mm.ToString("00");
            return true;
        }

        // 从 AI 回复中提取并剥离 [约见:时间:地点] 标签，写入定时任务或立刻派发出发
        private void MeetupExtractAndSchedule(AssetCharacter c, ref string rawReply)
        {
            if (c == null || string.IsNullOrEmpty(rawReply)) return;
            MeetupLoad();

            MatchCollection mc = Regex.Matches(rawReply, @"[\[【]\s*约见\s*[:：]\s*([^\]】\r\n]+?)\s*[\]】]");
            if (mc.Count == 0) return;

            string lastPayload = mc[mc.Count - 1].Groups[1].Value.Trim();
            rawReply = Regex.Replace(rawReply, @"\s*[\[【]\s*约见\s*[:：][^\]】\r\n]*[\]】]\s*", "\n").Trim();
            if (string.IsNullOrEmpty(rawReply)) rawReply = "好，到时候见";

            // 切分 时间 与 地点：支持 +1D:10:00:公园 / 19:00:咖啡馆 / NOW:我家
            string timePart = "NOW";
            string placePart = lastPayload;
            Match tm = Regex.Match(lastPayload, @"^(NOW|现在|立刻|马上|(?:\+1D[:：]|(?:明天|今天|今晚|今早)\s*)?\d{1,2}[:：点时](?:半|\d{0,2}))\s*[:：]\s*(.+)$", RegexOptions.IgnoreCase);
            if (tm.Success)
            {
                timePart = tm.Groups[1].Value.Trim();
                placePart = tm.Groups[2].Value.Trim();
            }

            double trigMin;
            string prettyTime;
            bool isNow;
            if (!MeetupParseTimeSpec(timePart, out trigMin, out prettyTime, out isNow))
            {
                Logger.LogWarning("[MEETUP] unparseable timeSpec=" + timePart + " raw=" + lastPayload);
                return;
            }

            string placeLabel;
            bool isHome;
            MeetupLotInfo lot = MeetupResolvePlace(placePart, c, out placeLabel, out isHome);
            if (lot == null)
            {
                Logger.LogInfo("[MEETUP] place not found in town: " + placePart);
                FbRecordHistory("约见未匹配地点", NameOf(c) + " 答应去「" + placePart + "」，但当前城镇未找到对应地段", WxSub);
                return;
            }

            string ck = FileKeyOf(c);
            // 同一市民只保留最新一条未触发约见，避免重复排队
            for (int i = meetupTasks.Count - 1; i >= 0; i--)
                if (meetupTasks[i].charKey == ck && !meetupTasks[i].dispatched)
                    meetupTasks.RemoveAt(i);

            MeetupTask task = new MeetupTask();
            task.id = Guid.NewGuid().ToString("N").Substring(0, 8);
            task.saveGuid = MeetupCurrentSaveGuid();
            task.charKey = ck;
            task.charName = NameOf(c);
            task.lotGuid = lot.lotGuid;
            task.realLotGuid = lot.realLotGuid;
            task.lotTypeGuid = lot.lotTypeGuid;
            task.visitorRuleGuid = lot.visitorRuleGuid;
            task.placeLabel = placeLabel;
            task.timeLabel = prettyTime;
            task.triggerTotalMin = trigMin;
            task.isHomeVisit = isHome;
            task.dispatched = false;
            meetupTasks.Add(task);
            MeetupSave();

            Logger.LogInfo("[MEETUP] scheduled -> " + task.charName + " @ " + task.timeLabel + " -> " + task.placeLabel + " (lot=" + task.lotGuid + ")");
            if (isNow)
            {
                MeetupDispatchTask(task);
            }
            else
            {
                string tip = "已约好 " + task.timeLabel + " 在「" + task.placeLabel + "」见（到点自动出发）";
                FbPushToast("微信约见 · " + task.charName, tip, WxAcc);
            }
        }

        private MeetupTask MeetupFindPendingFor(AssetCharacter c)
        {
            if (c == null) return null;
            MeetupLoad();
            string curSave = MeetupCurrentSaveGuid();
            string ck = FileKeyOf(c);
            for (int i = 0; i < meetupTasks.Count; i++)
                if (!meetupTasks[i].dispatched && meetupTasks[i].charKey == ck && MeetupSameSave(meetupTasks[i].saveGuid, curSave))
                    return meetupTasks[i];
            return null;
        }

        private void MeetupCancelTask(string taskId)
        {
            for (int i = meetupTasks.Count - 1; i >= 0; i--)
                if (meetupTasks[i].id == taskId)
                    meetupTasks.RemoveAt(i);
            MeetupSave();
        }

        private AssetCharacter MeetupFindCharByKey(string charKey, string fallbackName)
        {
            try
            {
                if (CharacterManager.Instance != null && CharacterManager.Instance.Characters != null)
                {
                    List<AssetCharacter> all = CharacterManager.Instance.Characters;
                    for (int i = 0; i < all.Count; i++)
                        if (all[i] != null && string.Equals(FileKeyOf(all[i]), charKey, StringComparison.OrdinalIgnoreCase))
                            return all[i];
                    if (!string.IsNullOrEmpty(fallbackName))
                        for (int i = 0; i < all.Count; i++)
                            if (all[i] != null && string.Equals(NameOf(all[i]), fallbackName, StringComparison.OrdinalIgnoreCase))
                                return all[i];
                }
            }
            catch { }
            return null;
        }

        private ulong MeetupPickVisitorRuleGuid(MeetupTask task)
        {
            if (task.visitorRuleGuid != 0UL) return task.visitorRuleGuid;
            try
            {
                Setting.Autonomy aut = Settings.Get<Setting.Autonomy>();
                if (aut != null && aut.TownAutonomyRules != null)
                {
                    ulong fallbackRule = 0UL;
                    for (int i = 0; i < aut.TownAutonomyRules.Length; i++)
                    {
                        Setting.TownAutonomyRule r = aut.TownAutonomyRules[i];
                        if (r == null || !r.Enabled || r.IsGoingToFakeHome || r.DurationIsBasedOnWorkSchedule) continue;
                        string dn = (r.DisplayName ?? "").ToLowerInvariant();
                        bool nameLooksVisit = dn.Contains("visit") || dn.Contains("invite") || dn.Contains("hangout") || dn.Contains("friend") || dn.Contains("guest");
                        bool typeMatch = false;
                        if (task.lotTypeGuid != 0UL && r.TargetLotTypes != null)
                        {
                            for (int k = 0; k < r.TargetLotTypes.Length; k++)
                                if (r.TargetLotTypes[k].GUID == task.lotTypeGuid) { typeMatch = true; break; }
                        }
                        if (nameLooksVisit && (typeMatch || task.isHomeVisit)) return r.GUID;
                        if (typeMatch && fallbackRule == 0UL) fallbackRule = r.GUID;
                        if (nameLooksVisit && fallbackRule == 0UL) fallbackRule = r.GUID;
                    }
                    if (fallbackRule != 0UL) return fallbackRule;
                }
            }
            catch { }
            return 0UL;
        }

        private void MeetupDispatchTask(MeetupTask task)
        {
            if (task == null || task.dispatched) return;
            task.dispatched = true;
            MeetupSave();

            AssetCharacter target = MeetupFindCharByKey(task.charKey, task.charName);
            if (target == null)
            {
                Logger.LogWarning("[MEETUP] dispatch skipped: character not found (" + task.charName + ")");
                return;
            }

            // 如果对方已经在目标地块上了，就不用再派发寻路
            try
            {
                if (target.Data != null && target.Data.OnLotPerimeterZone != null)
                {
                    ulong curLg = target.Data.OnLotPerimeterZone.LotGUID;
                    ulong curRlg = target.Data.OnLotPerimeterZone.RealLotGUID;
                    if (curLg == task.lotGuid || curRlg == task.lotGuid || (task.realLotGuid != 0UL && curRlg == task.realLotGuid))
                    {
                        Logger.LogInfo("[MEETUP] " + task.charName + " already at " + task.placeLabel);
                        MeetupRecordHistory(task, true);
                        FbPushToast("微信约见 · " + task.charName, task.charName + " 已经在「" + task.placeLabel + "」等你了", WxAcc);
                        return;
                    }
                }
            }
            catch { }

            bool ok = false;
            bool usedFastTravel = false;
            ulong dispatchLotGuid = task.lotGuid;
            try
            {
                // 确保目标市民已生成 3D 实体（若对方此前离线/在假房子里没加载模型，先唤醒实体）
                if (CharacterManager.Instance != null && CharacterManager.Instance.GetLoadedCharacterVisual(target.GUID) == null)
                {
                    try { CharacterManager.Instance.LoadCharacterVisual(target.GUID); } catch { }
                }

                // 确保传给 InjectTownAutonomyToCharacter 的 GUID 在 LotManager 中真实可查（代理预制地块可能以 realLotGuid 注册）
                if (LotManager.Instance != null)
                {
                    if (LotManager.Instance.GetLotByGUID(dispatchLotGuid) == null && task.realLotGuid != 0UL
                        && LotManager.Instance.GetLotByGUID(task.realLotGuid) != null)
                        dispatchLotGuid = task.realLotGuid;
                    AssetLot al = LotManager.Instance.GetLotByGUID(dispatchLotGuid) ?? LotManager.Instance.GetLotByGUID(task.realLotGuid);
                    if (al != null)
                    {
                        try { LotManager.Instance.CheckIfLotIsImpostorAndLoadIfItIs(al); } catch { }
                    }
                }

                ulong ruleGuid = MeetupPickVisitorRuleGuid(task);
                ulong hhGuid = (target.Household != null) ? target.Household.GUID : 0UL;
                if (AutonomyManager.Instance != null && ruleGuid != 0UL)
                {
                    // 严格复刻官方原生「打电话邀请来访」前置清理流程（OpenNPCPickerAndInjectTownAutonomyRuleTargettingOwnLotProcessor）：
                    try
                    {
                        if (target.Data != null)
                        {
                            target.Data.EndOfCurrentTownAutonomyAction = ParaTime.TotalMinutes;
                            if (target.Data.CurrentInteractionsInQueue != null)
                                target.Data.CurrentInteractionsInQueue.Clear();
                        }
                        if (PathfindingManager.Instance != null)
                            PathfindingManager.Instance.SetCharacterPathfindingDataToNull(target);
                        if (CharacterManager.Instance != null)
                            CharacterManager.Instance.ResetTownAutonomy(target);
                    }
                    catch { }

                    AutonomyManager.Instance.InjectTownAutonomyToCharacter(target, ruleGuid, dispatchLotGuid, hhGuid, false, true);
                    // 严格双校验：必须既锁定了目标地块，又真的生成了可行走路径（且实体已加载），否则走门前快速到达兜底！
                    bool hasLot = (target.Data != null && target.Data.CurrentTownAutonomyTargetLot == dispatchLotGuid);
                    int pathCnt = (target.Data != null && target.Data.CurrentTownAutonomyWalkPath != null)
                        ? target.Data.CurrentTownAutonomyWalkPath.Count : 0;
                    bool hasVis = (CharacterManager.Instance != null && CharacterManager.Instance.GetLoadedCharacterVisual(target.GUID) != null);
                    bool accepted = hasLot && pathCnt > 0 && hasVis;
                    if (accepted)
                    {
                        ok = true;
                        Logger.LogInfo("[MEETUP] InjectTownAutonomy OK -> " + task.charName + " -> " + task.placeLabel
                            + " (rule=" + ruleGuid + ", lot=" + dispatchLotGuid + ", path=" + pathCnt + ")");
                    }
                    else
                    {
                        Logger.LogWarning("[MEETUP] InjectTownAutonomy incomplete (lot=" + hasLot + ", path=" + pathCnt + ", vis=" + hasVis + "), using FastTravel to front door");
                    }
                }
            }
            catch (Exception e)
            {
                Logger.LogWarning("[MEETUP] InjectTownAutonomy failed: " + e.Message);
            }

            // 兜底方案：若自治规则在深夜/离线假家场景下没生成实体路径，直接把该市民送到目标地块门前（不移动玩家镜头！）
            if (!ok)
            {
                try
                {
                    Vector3 dest = Vector3.zero;
                    if (AutonomyManager.Instance != null)
                        dest = AutonomyManager.Instance.GetPointToPathfindToForLot(target, dispatchLotGuid, true);
                    if (dest == Vector3.zero && LotManager.Instance != null)
                        dest = LotManager.Instance.GetLotPosition(dispatchLotGuid);
                    if (dest != Vector3.zero)
                    {
                        Setting.FastTravelMethods ftm = Settings.Get<Setting.FastTravelMethods>();
                        if (ftm != null)
                        {
                            ftm.DoFastTravel(new ulong[] { target.GUID }, dest, false, false, 0UL);
                            ok = true;
                            usedFastTravel = true;
                            Logger.LogInfo("[MEETUP] FastTravel fallback OK -> " + task.charName + " -> " + task.placeLabel + " @ " + dest);
                        }
                    }
                }
                catch (Exception e)
                {
                    Logger.LogWarning("[MEETUP] FastTravel fallback failed: " + e.Message);
                }
            }

            if (ok)
            {
                // 注意：FastTravel 送到门前人行道时可能尚未踩进地块围栏，交由 TickMeetups 结合距离+围栏平滑判定抵达与离开，不提前写死 alreadyArrived
                MeetupRecordHistory(task, false);
                FbPushToast("微信约见 · " + task.charName,
                    usedFastTravel
                        ? (task.charName + " 已来到「" + task.placeLabel + "」门前")
                        : (task.charName + " 正动身前往「" + task.placeLabel + "」赴约"),
                    WxAcc);
            }
        }

        // 挂在 Update：每 1 秒检查一次游戏时间，到点自动让约好的市民出发，并跟踪已派发市民是否已抵达/已离开！
        private void TickMeetups()
        {
            float now = Time.realtimeSinceStartup;
            if (now < meetupNextTickAt) return;
            meetupNextTickAt = now + 1.0f;

            MeetupLoad();
            if (meetupTasks.Count == 0 && meetupHistory.Count == 0) return;

            double curTotal = 0.0;
            try
            {
                if (ParaTime.IsPaused) return;
                curTotal = ParaTime.TotalMinutes;
            }
            catch { return; }
            if (curTotal <= 0.0) return;
            string curSave = MeetupCurrentSaveGuid();

            for (int i = meetupTasks.Count - 1; i >= 0; i--)
            {
                MeetupTask t = meetupTasks[i];
                if (t == null || t.dispatched) { meetupTasks.RemoveAt(i); continue; }
                if (!MeetupSameSave(t.saveGuid, curSave)) continue;
                // 若存档时间倒退超过 3 天（切了别的档）跳过；若已过期超过 3 游戏小时（切到更晚的档）直接清理不误传送
                if (t.triggerTotalMin - curTotal > 4320.0) continue;
                if (curTotal - t.triggerTotalMin > 180.0) { meetupTasks.RemoveAt(i); MeetupSave(); continue; }
                if (curTotal >= t.triggerTotalMin)
                {
                    MeetupDispatchTask(t);
                    meetupTasks.RemoveAt(i);
                }
            }

            // 实时跟踪近期约见市民的「已抵达 / 已离开」状态（同时结合围栏与物理距离，防止站在门口人行道被误判为「已离开」）
            bool histDirty = false;
            for (int i = meetupHistory.Count - 1; i >= 0; i--)
            {
                MeetupHistoryItem h = meetupHistory[i];
                if (h == null) { meetupHistory.RemoveAt(i); histDirty = true; continue; }
                if (!MeetupSameSave(h.saveGuid, curSave)) continue;
                double elapsed = curTotal - h.dispatchedAtMin;
                if (elapsed < -5.0 || elapsed > 720.0) continue;
                if (h.leftAtMin > 0.0) continue;

                AssetCharacter ch = MeetupFindCharByKey(h.charKey, h.charName);
                if (ch == null || ch.Data == null) continue;
                bool onTargetLot = false;
                bool onAnotherLot = false;
                bool goneOffWorld = false;
                float distToLot = 999f;
                try
                {
                    LotPerimeterZoneObject z = ch.Data.OnLotPerimeterZone;
                    if (z != null)
                    {
                        ulong curLg = z.LotGUID;
                        ulong curRlg = z.RealLotGUID;
                        if (curLg == h.lotGuid || curRlg == h.lotGuid || (h.realLotGuid != 0UL && (curLg == h.realLotGuid || curRlg == h.realLotGuid)))
                            onTargetLot = true;
                        else if (curLg != 0UL || curRlg != 0UL)
                            onAnotherLot = true;
                    }
                    Transform liveTf = FindCharacterVisual(ch);
                    goneOffWorld = (!ch.IsVisibleInWorld || liveTf == null);

                    Vector3 lotPos = Vector3.zero;
                    if (LotManager.Instance != null)
                    {
                        lotPos = LotManager.Instance.GetLotPosition(h.lotGuid);
                        if (lotPos == Vector3.zero && h.realLotGuid != 0UL)
                            lotPos = LotManager.Instance.GetLotPosition(h.realLotGuid);
                    }
                    if (lotPos != Vector3.zero)
                    {
                        Vector3 chPos = (liveTf != null) ? liveTf.position : ch.Data.Position;
                        if (chPos != Vector3.zero)
                            distToLot = Vector3.Distance(chPos, lotPos);
                    }
                }
                catch { }

                if (h.arrivedAtMin <= 0.0)
                {
                    if (onTargetLot || (!goneOffWorld && distToLot <= 20f))
                    {
                        h.arrivedAtMin = curTotal;
                        h.offLotSinceMin = 0.0;
                        histDirty = true;
                        Logger.LogInfo("[MEETUP] arrived: " + h.charName + " @ " + h.placeLabel + " (dist=" + distToLot.ToString("F1") + ")");
                    }
                }
                else
                {
                    bool clearlyAway = !onTargetLot && (onAnotherLot || goneOffWorld || distToLot > 24f);
                    if (clearlyAway)
                    {
                        if (h.offLotSinceMin <= 0.0) h.offLotSinceMin = curTotal;
                        else if ((curTotal - h.offLotSinceMin) >= 3.0)
                        {
                            h.leftAtMin = curTotal;
                            histDirty = true;
                            Logger.LogInfo("[MEETUP] left: " + h.charName + " from " + h.placeLabel
                                + " (anotherLot=" + onAnotherLot + ", offWorld=" + goneOffWorld + ", dist=" + distToLot.ToString("F1") + ")");
                        }
                    }
                    else
                    {
                        h.offLotSinceMin = 0.0;
                    }
                }
            }
            if (histDirty) MeetupSave();
        }
    }
}
