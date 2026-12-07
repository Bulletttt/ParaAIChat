// Paralives AI Chat —— 真的群聊
//
// 以前是「选几个人 → 点一下生成一段」，本质是个生成器：
//   · 群不存在，换一批人就是另一个群；
//   · 成员顺序一变 key 就变，旧记录读不到，看着像"退出就清空"；
//   · 我不能在群里说话，只能看它自己演。
//
// 现在是真的群：
//   · groups.json 存群本身（名字 / 成员 / 建群时间），和存档无关，永久保留；
//   · 每个群一份消息 chat\g_<id>.json，逐条落盘、带时间和"谁发的"；
//   · 我能在群里发言，1~2 个成员会回（走主 API，内容质量优先）；
//   · 成员按**名字**绑定，不绑 GUID —— 角色死了 / 换存档，群还在，
//     离线的人标灰，历史一条不丢。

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
        private class GroupDef
        {
            public string id = "";
            public string name = "";
            public readonly List<string> members = new List<string>();
            public long created = 0;
            public string topic = "";
            public string prompt = "";      // 群设定：玩家自己写的提示词，注入到群聊系统提示里
            public int mode = 0;            // 发言策略：0 自然 / 1 轮流 / 2 手动
            public int cardMode = 0;        // 人设注入：0 全员完整 / 1 只给要接话的人完整（省 token、防串味）
            public string saveGuid = "";    // 所属存档 GUID（隔离跨档群聊，防止 A 档的群混进 B 档）
            public string ownerKey = "";    // 建群时绑定市民的 FileKey（空 = 未绑定或旧版历史群）
            public string ownerName = "";   // 建群时绑定市民名字
        }

        private List<GroupDef> rooms = null;                 // null = 还没读过盘
        private string roomId = "";                          // 当前打开的群（空 = 不在群里）
        private int roomFrom = 14;                           // 从哪进来的：14=微信会话 / 24=群聊列表
        private string roomInput = "";
        private bool roomBusy = false;
        private string roomErr = "";
        private Vector2 roomScroll = new Vector2(0f, 20000f);
        private bool roomToBottom = false;
        private string roomBusyId = "";

        // 新建群（page 19）
        private string roomNewName = "";
        private readonly List<AssetCharacter> roomNewPick = new List<AssetCharacter>();
        private Vector2 roomNewScroll = Vector2.zero;
        private string roomNewErr = "";

        // 样式（懒加载，别在字段初始化里碰 GUI）
        private GUIStyle rmTitle, rmMeta, rmName, rmTime, rmEmpty, rmSmall, rmErr;
        private bool rmStyled = false;
        private bool rmDarkBuilt = false;

        private void RoomStyle()
        {
            if (rmStyled && rmDarkBuilt == darkMode) return;
            rmStyled = true;
            rmDarkBuilt = darkMode;
            rmTitle = MakeStyle(15, th.Text, FontStyle.Bold, TextClipping.Overflow);
            rmMeta = MakeStyle(11, WxSub, FontStyle.Normal, TextClipping.Overflow);
            rmName = MakeStyle(10, WxSub, FontStyle.Normal, TextClipping.Overflow);
            rmTime = MakeStyle(9, WxSub, FontStyle.Normal, TextClipping.Overflow);
            rmTime.alignment = TextAnchor.MiddleCenter;
            rmEmpty = MakeStyle(12, WxSub, FontStyle.Normal, TextClipping.Clip);
            rmEmpty.wordWrap = true;
            rmSmall = MakeStyle(11, WxSub, FontStyle.Normal, TextClipping.Overflow);
            // 生成失败的红字：以前错误只写在旧的「群聊」页，微信群这一页看不见
            rmErr = MakeStyle(12, new Color(0.878f, 0.451f, 0.435f), FontStyle.Normal, TextClipping.Overflow);

            // sInput 原来只在「进过聊天页」时才由聊天页的样式函数创建。
            // 直接从微信 → 发起群聊时 sInput 还是 null，GUI.TextField 会在 Unity 内部
            // 抛 NullReferenceException（只写进 Player.log，BepInEx 日志看不到），
            // 而且异常一抛，这一帧后面所有绘制（成员列表、建群按钮、Home 条）全被跳过
            // —— 表现就是「只有标题和输入框，下面全空」。这里兜底建一份。
            if (sInput == null)
                sInput = MakeStyle(14, th.Text, FontStyle.Normal, TextClipping.Clip);
        }

        // ================= 存储 =================

        private string GroupsPath() { return Path.Combine(DataRoot, "groups.json"); }

        private void GroupsEnsure()
        {
            if (rooms != null) return;
            rooms = new List<GroupDef>();
            try
            {
                string p = GroupsPath();
                if (!File.Exists(p)) return;
                JObject o = JObject.Parse(File.ReadAllText(p, Encoding.UTF8));
                JArray a = o["groups"] as JArray;
                if (a == null) return;
                for (int i = 0; i < a.Count; i++)
                {
                    GroupDef g = new GroupDef();
                    g.id = (a[i]["id"] == null) ? "" : (string)a[i]["id"];
                    g.name = (a[i]["name"] == null) ? "" : (string)a[i]["name"];
                    g.topic = (a[i]["topic"] == null) ? "" : (string)a[i]["topic"];
                    g.prompt = (a[i]["prompt"] == null) ? "" : (string)a[i]["prompt"];
                    if (a[i]["mode"] != null) g.mode = (int)a[i]["mode"];
                    if (a[i]["cardMode"] != null) g.cardMode = (int)a[i]["cardMode"];
                    try { g.created = (a[i]["created"] == null) ? 0L : (long)a[i]["created"]; } catch { }
                    JArray ms = a[i]["members"] as JArray;
                    if (ms != null)
                        for (int k = 0; k < ms.Count; k++)
                        {
                            string s = (string)ms[k];
                            if (!string.IsNullOrEmpty(s) && !g.members.Contains(s)) g.members.Add(s);
                        }
                    if (g.id.Length > 0)
                    {
                        g.saveGuid = (a[i]["saveGuid"] == null) ? "" : (string)a[i]["saveGuid"];
                        g.ownerKey = (a[i]["ownerKey"] == null) ? "" : (string)a[i]["ownerKey"];
                        g.ownerName = (a[i]["ownerName"] == null) ? "" : (string)a[i]["ownerName"];
                        rooms.Add(g);
                    }
                }
            }
            catch (Exception e)
            {
                Logger.LogWarning("[AICHAT] load groups: " + e.Message);
                DiagWarn("群聊", "群列表读取失败：" + e.Message);
            }
        }

        private void GroupsSave()
        {
            try
            {
                if (rooms == null) rooms = new List<GroupDef>();
                JObject o = new JObject();
                JArray a = new JArray();
                for (int i = 0; i < rooms.Count; i++)
                {
                    JObject g = new JObject();
                    g["id"] = rooms[i].id;
                    g["name"] = rooms[i].name;
                    g["created"] = rooms[i].created;
                    g["topic"] = rooms[i].topic;
                    g["prompt"] = rooms[i].prompt;
                    g["mode"] = rooms[i].mode;
                    g["cardMode"] = rooms[i].cardMode;
                    if (!string.IsNullOrEmpty(rooms[i].saveGuid)) g["saveGuid"] = rooms[i].saveGuid;
                    if (!string.IsNullOrEmpty(rooms[i].ownerKey)) g["ownerKey"] = rooms[i].ownerKey;
                    if (!string.IsNullOrEmpty(rooms[i].ownerName)) g["ownerName"] = rooms[i].ownerName;
                    JArray ms = new JArray();
                    for (int k = 0; k < rooms[i].members.Count; k++) ms.Add(rooms[i].members[k]);
                    g["members"] = ms;
                    a.Add(g);
                }
                o["groups"] = a;
                WriteJsonAtomic(GroupsPath(), o.ToString());
            }
            catch (Exception e)
            {
                Logger.LogWarning("[AICHAT] save groups: " + e.Message);
                DiagErr("群聊", "群列表保存失败：" + e.Message);
            }
        }

        private GroupDef GroupFind(string id)
        {
            GroupsEnsure();
            for (int i = 0; i < rooms.Count; i++) if (rooms[i].id == id) return rooms[i];
            return null;
        }

        private GroupDef GroupCreate(string name, List<string> ms)
        {
            GroupsEnsure();
            GroupDef g = new GroupDef();
            g.id = "g" + DateTime.Now.ToString("yyMMddHHmmss") + UnityEngine.Random.Range(10, 99);
            g.name = string.IsNullOrEmpty(name) || name.Trim().Length == 0 ? RoomAutoName(ms) : name.Trim();
            if (ms != null) for (int i = 0; i < ms.Count; i++) if (!g.members.Contains(ms[i])) g.members.Add(ms[i]);
            if (HasBoundSelf)
            {
                g.ownerKey = meBoundKey ?? "";
                g.ownerName = meBoundName ?? "";
                if (!string.IsNullOrEmpty(g.ownerName) && !g.members.Contains(g.ownerName))
                    g.members.Add(g.ownerName);
            }
            g.created = RoomNow();
            g.topic = "";
            try
            {
                if (SavedGameManager.Instance != null && SavedGameManager.Instance.CurrentSavedGameGUID != 0UL)
                    g.saveGuid = "save_" + SavedGameManager.Instance.CurrentSavedGameGUID.ToString();
            }
            catch { }
            rooms.Add(g);
            GroupsSave();
            Logger.LogInfo("[AICHAT] group created: " + g.id + " " + g.name + " / " + g.members.Count + " members");
            return g;
        }

        private string RoomAutoName(List<string> ms)
        {
            StringBuilder sb = new StringBuilder();
            int n = ms == null ? 0 : Mathf.Min(ms.Count, 3);
            for (int i = 0; i < n; i++)
            {
                if (i > 0) sb.Append('、');
                sb.Append(ms[i]);
            }
            if (ms != null && ms.Count > 3) sb.Append("等");
            return sb.Length == 0 ? "新群聊" : sb.ToString();
        }

        private static long RoomNow()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        private string RoomTimeLabel(long ts)
        {
            if (ts <= 0) return "";
            try
            {
                DateTime t = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).ToLocalTime().AddSeconds(ts);
                DateTime now = DateTime.Now;
                if (t.Date == now.Date) return t.ToString("HH:mm");
                if (t.Date == now.Date.AddDays(-1)) return "昨天";
                return t.ToString("MM-dd");
            }
            catch { return ""; }
        }

        // ================= 名字 ↔ 角色 =================

        private string RoomMe()
        {
            // 已绑定游戏内市民时，发出的群消息署名必须是当前扮演市民的原名，
            // 这样切换到其他群成员视角时，这条消息才能精准落到左边并显示该市民的头像和名字！
            if (HasBoundSelf && !string.IsNullOrEmpty(meBoundName)) return meBoundName;
            if (!string.IsNullOrEmpty(meName)) return meName;
            try
            {
                string p = Path.Combine(DataRoot, "me.json");
                if (File.Exists(p))
                {
                    JObject o = JObject.Parse(File.ReadAllText(p, Encoding.UTF8));
                    string n = (o["name"] == null) ? "" : (string)o["name"];
                    if (!string.IsNullOrEmpty(n)) { meName = n; return n; }
                }
            }
            catch { }
            return "我";
        }

        // 只按当前存档里活着的角色找；找不到就是离线，历史照样在。
        // 缓存一下：群里 200 行消息每帧都要按名字找人，直接遍历成员列表会白跑几千次比较。
        private readonly Dictionary<string, AssetCharacter> roomCharCache = new Dictionary<string, AssetCharacter>();

        private readonly Dictionary<string, bool> roomSpeakerVisCache = new Dictionary<string, bool>();

        // 群聊按当前绑定市民隔离：A 建的群（B 不在里面），切到 B 不显示；
        // 未绑定 OC 号同样与市民私建群隔离，只显示未绑定时建的群（ownerKey 为空），防止魂穿！
        private bool GroupVisibleToCurrentSelf(GroupDef g)
        {
            if (g == null) return false;
            if (!HasBoundSelf) return string.IsNullOrEmpty(g.ownerKey);

            string selfKey = (meBoundKey ?? "").Trim();
            string selfName = (meBoundName ?? "").Trim();
            string selfNick = (meBoundNick ?? "").Trim();

            if (!string.IsNullOrEmpty(g.ownerKey) && !string.IsNullOrEmpty(selfKey)
                && string.Equals(g.ownerKey, selfKey, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(g.ownerName) && !string.IsNullOrEmpty(selfName)
                && string.Equals(g.ownerName.Trim(), selfName, StringComparison.OrdinalIgnoreCase))
                return true;

            if (g.members != null && !string.IsNullOrEmpty(selfName))
            {
                for (int i = 0; i < g.members.Count; i++)
                {
                    string m = (g.members[i] ?? "").Trim();
                    if (string.Equals(m, selfName, StringComparison.OrdinalIgnoreCase)) return true;
                    if (!string.IsNullOrEmpty(selfNick) && string.Equals(m, selfNick, StringComparison.OrdinalIgnoreCase)) return true;
                }
            }

            // 兼容旧版未写 ownerKey 的历史群：若该市民在聊天记录里发过言，则视作群成员
            if (string.IsNullOrEmpty(g.ownerKey) && !string.IsNullOrEmpty(selfName))
            {
                string ck = g.id + "|" + selfKey;
                bool hit;
                if (roomSpeakerVisCache.TryGetValue(ck, out hit)) return hit;
                hit = false;
                try
                {
                    string p = Path.Combine(ChatDir, "g_" + g.id + ".json");
                    if (File.Exists(p))
                    {
                        JObject o = JObject.Parse(File.ReadAllText(p, Encoding.UTF8));
                        JArray arr = o["lines"] as JArray;
                        if (arr != null)
                        {
                            for (int i = 0; i < arr.Count; i++)
                            {
                                string who = (arr[i]["who"] == null) ? "" : ((string)arr[i]["who"]).Trim();
                                if (string.Equals(who, selfName, StringComparison.OrdinalIgnoreCase)
                                    || (!string.IsNullOrEmpty(selfNick) && string.Equals(who, selfNick, StringComparison.OrdinalIgnoreCase)))
                                {
                                    hit = true;
                                    break;
                                }
                            }
                        }
                    }
                }
                catch { }
                roomSpeakerVisCache[ck] = hit;
                return hit;
            }

            return false;
        }

        private AssetCharacter RoomCharOf(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            AssetCharacter hit;
            if (roomCharCache.TryGetValue(name, out hit)) return hit;
            hit = null;
            for (int i = 0; i < members.Count; i++)
                if (string.Equals(NameOf(members[i]), name, StringComparison.OrdinalIgnoreCase)) { hit = members[i]; break; }
            if (hit == null)
            {
                try
                {
                    List<AssetCharacter> all = CharacterManager.Instance != null ? CharacterManager.Instance.Characters : null;
                    if (all != null)
                    {
                        for (int i = 0; i < all.Count; i++)
                            if (all[i] != null && string.Equals(NameOf(all[i]), name, StringComparison.OrdinalIgnoreCase)) { hit = all[i]; break; }
                    }
                }
                catch { }
            }
            roomCharCache[name] = hit;
            return hit;
        }

        private int RoomOnlineCount(GroupDef g)
        {
            int n = 0;
            for (int i = 0; i < g.members.Count; i++) if (RoomCharOf(g.members[i]) != null) n++;
            return n;
        }

        // ================= 打开 / 新建 =================

        private int roomNewFrom = 14;                        // 发起群聊从哪进的：14=微信 / 24=群聊列表
        private void OpenRoomNew()
        {
            roomNewFrom = (page == 24) ? 24 : 14;
            roomNewName = "";
            roomNewErr = "";
            roomNewPick.Clear();
            roomNewScroll = Vector2.zero;
            wxPlusOpen = false;
            page = 19;
        }

        private void RoomCreateCommit()
        {
            if (roomNewPick.Count == 0)
            {
                roomNewErr = "至少选一个人";
                return;
            }
            List<string> ms = new List<string>();
            for (int i = 0; i < roomNewPick.Count; i++) ms.Add(NameOf(roomNewPick[i]));
            GroupDef g = GroupCreate(roomNewName, ms);
            RoomOpen(g.id);
        }

        private void RoomOpen(string id)
        {
            GroupDef g = GroupFind(id);
            if (g == null) { DiagWarn("群聊", "群不存在：" + id); return; }
            // 返回时要回到来处，不能一律弹回微信
            roomFrom = (page == 24) ? 24 : 14;
            roomId = id;
            WxUnreadClearKey("g_" + id);
            roomErr = "";
            roomInput = "";
            // 仅在没有本群后台请求时重置 busy；若本群正在后台等 AI 回复，退出去再进来绝不打断！
            if (!roomBusy || roomBusyId != id) roomBusy = false;
            roomDrawer = 0;
            grpSheetOpen = false;
            roomScroll = new Vector2(0f, 20000f);

            // 同步 gcPick（GroupMemory 和提示词都靠它）
            gcPick.Clear();
            roomCharCache.Clear();   // 换群/换存档后成员映射要重算
            for (int i = 0; i < g.members.Count; i++)
            {
                AssetCharacter c = RoomCharOf(g.members[i]);
                if (c != null && !IsBoundSelf(c)) gcPick.Add(c);
            }
            gcLoadedKey = "";
            LoadGroupChat();
            // 群公告以 groups.json 上的 topic 为准（聊天记录里的那份是历史遗留）：
            // 以前两份各存一份，改一处另一处不动，清空聊天后公告还会翻回旧内容。
            if (!string.IsNullOrEmpty(g.topic)) gcTopic = g.topic;
            else if (!string.IsNullOrEmpty(gcTopic)) { g.topic = gcTopic; GroupsSave(); }
            GcMemoLoad();
            roomToBottom = true;
            page = 6;
        }

        private void RoomDelete(string id)
        {
            GroupsEnsure();
            for (int i = 0; i < rooms.Count; i++)
            {
                if (rooms[i].id != id) continue;
                rooms.RemoveAt(i);
                GroupsSave();
                break;
            }
            try
            {
                string p = Path.Combine(ChatDir, "g_" + id + ".json");
                if (File.Exists(p)) File.Delete(p);
                // 群档案的路径是 gc_r_<群id>_memo.json（GcMemoPath = "gc_" + GcKey + "_memo"）。
                // 以前这里写成 g_r_，解散群时档案删不掉，留一堆孤儿文件。
                string m = Path.Combine(ChatDir, "gc_r_" + id + "_memo.json");
                if (File.Exists(m)) File.Delete(m);
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] delete group files: " + e.Message); }
            roomId = "";
            gcPick.Clear();
            gcLines.Clear();
            gcLoadedKey = "";
            gcMemo = null;
            gcMemoKey = "";
            roomToBottom = false;
            page = 14;
        }

        // ================= 群聊页（page 6） =================

        // 点气泡弹出的操作条：-1 表示没打开
        private int gcLineMenu = -1;
        // 群里全员都在睡觉时暂存（roomId -> 最后一条玩家消息），等有人醒来后自动触发回复
        private readonly Dictionary<string, string> sleepPendingGroups = new Dictionary<string, string>();

        private bool AreAllGroupMembersSleeping()
        {
            int total = 0, sleeping = 0;
            for (int i = 0; i < gcPick.Count; i++)
            {
                if (gcPick[i] == null || IsBoundSelf(gcPick[i])) continue;
                total++;
                if (IsCharSleeping(gcPick[i])) sleeping++;
            }
            return total > 0 && sleeping == total;
        }

        private void TriggerOrQueueGroupReply(string mineText)
        {
            if (string.IsNullOrEmpty(roomId)) return;
            if (AreAllGroupMembersSleeping())
            {
                sleepPendingGroups[roomId] = mineText ?? "";
                return;
            }
            sleepPendingGroups.Remove(roomId);
            roomBusy = true;
            gcBusyKey = GcKey();
            StartCoroutine(RoomReply(mineText ?? ""));
        }

        private void GcDeleteLine(int idx)
        {
            if (idx >= 0 && idx < gcLines.Count)
            {
                gcLines.RemoveAt(idx);
                SaveGroupChat();
            }
            gcLineMenu = -1;
        }

        // 群聊重新生成：删掉末尾整轮 AI 群回复，按上一条玩家消息重新触发一轮
        private void GcRegenerateLast()
        {
            if (roomBusy || gcBusy || gcLines.Count == 0) return;
            if (GcLineIsMine(gcLines[gcLines.Count - 1])) { gcLineMenu = -1; return; }
            int removed = 0;
            while (gcLines.Count > 0 && !GcLineIsMine(gcLines[gcLines.Count - 1]) && removed < 6)
            {
                gcLines.RemoveAt(gcLines.Count - 1);
                removed++;
            }
            gcLineMenu = -1;
            gcErr = "";
            SaveGroupChat();
            roomToBottom = true;

            string lastMine = "";
            for (int i = gcLines.Count - 1; i >= 0; i--)
                if (GcLineIsMine(gcLines[i])) { lastMine = gcLines[i].text; break; }

            roomBusy = true;
            gcBusyKey = GcKey();
            StartCoroutine(RoomReply(lastMine));
        }

        private bool ShowGroupInlineActions(int idx)
        {
            if (idx < 0 || idx >= gcLines.Count) return false;
            if (idx == gcLineMenu) return true;
            return idx == gcLines.Count - 1 && !GcLineIsMine(gcLines[idx]) && !roomBusy && !gcBusy;
        }

        // 绑定市民模式（含跟随当前选中市民）下，按发言人名字动态判定该气泡归左还是归右：
        // 切到市民 A 时，群里以前 A 发的消息自动挪到右边（本人视角），其他人发的消息自动挪到左边！
        private bool GcLineIsMine(GcLine l)
        {
            if (l == null) return false;
            if (HasBoundSelf && !string.IsNullOrEmpty(l.who))
            {
                string w = l.who.Trim();
                if (!string.IsNullOrEmpty(meBoundName) && string.Equals(w, meBoundName.Trim(), StringComparison.OrdinalIgnoreCase))
                    return true;
                if (!string.IsNullOrEmpty(meBoundNick) && string.Equals(w, meBoundNick.Trim(), StringComparison.OrdinalIgnoreCase))
                    return true;
                return false;
            }
            if (!HasBoundSelf && !string.IsNullOrEmpty(l.who))
            {
                string w = l.who.Trim();
                if (string.Equals(w, "我", StringComparison.OrdinalIgnoreCase)) return true;
                if (!string.IsNullOrEmpty(meName) && string.Equals(w, meName.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
                if (RoomCharOf(w) != null) return false;
            }
            return l.mine;
        }

        private void DrawRoomPage(float top)
        {
            RoomStyle();
            if (!string.IsNullOrEmpty(photoConfirmPath) && photoConfirmIsGroup)
            {
                DrawPhotoSendConfirmPage(top, true);
                return;
            }
            if (rpModalOpen && rpModalIsGroup)
            {
                DrawRedPacketOpenModal(top, true);
                return;
            }
            BuildChatStyles();
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;

            GroupDef g = GroupFind(roomId);
            if (g == null)
            {
                WxBackBtn(new Rect(px, top, 26f, 26f));
                if (GUI.Button(new Rect(px - 7f, top - 7f, 44f, 44f), GUIContent.none, GUIStyle.none)) page = roomFrom;
                GUI.Label(new Rect(px + 36f, top + 1f, pw - 40f, 20f), "群聊", rmTitle);
                GUI.Label(new Rect(px + 36f, top + 21f, pw - 40f, 14f), "这个群在当前存档里找不到了", rmMeta);
                return;
            }

            // 顶栏：返回 / 群名 / 人数（点开管理）
            WxBackBtn(new Rect(px, top, 26f, 26f));
            if (GUI.Button(new Rect(px - 7f, top - 7f, 44f, 44f), GUIContent.none, GUIStyle.none))
            {
                roomId = ""; page = roomFrom;
            }
            GUI.Label(new Rect(px + 36f, top + 1f, pw - 110f, 20f), g.name, rmTitle);
            string meta = g.members.Count + " 位成员 · " + RoomOnlineCount(g) + " 位在当前存档";
            GUI.Label(new Rect(px + 36f, top + 21f, pw - 110f, 14f), meta, rmMeta);

            // 右上角：三个点 = 聊天信息。
            // 以前是个「通讯录图标 + 3 人」的胶囊，看着像标签、点得开也猜不到点开会有什么。
            // 微信右上角就是三个点，点进去是群聊信息（成员 / 群名 / 群公告 / 记忆 / 清空）；
            // 人数本来已经写在副标题里，不需要再占一个按钮。
            Rect moreHit = new Rect(px + pw - 44f, top - 9f, 44f, 44f);
            // 三个点用正文色，不然贴在深色顶栏上几乎看不见
            RoomMoreDots(new Rect(px + pw - 32f, top + 1f, 26f, 26f), WxInk);
            if (GUI.Button(moreHit, GUIContent.none, GUIStyle.none)) OpenRoomInfo(g.id);

            bool hasRoomTextPre = roomInput != null && roomInput.Trim().Length > 0;
            float rRightWPre = hasRoomTextPre ? 96f : 74f;
            float inputH = ApCalcAutoInputH(roomInput, pw - rRightWPre - 26f, 42f, 112f);
            float rDrawerH = RoomDrawerHeight();
            float rDrawerExtra = rDrawerH > 0f ? (rDrawerH + 8f) : 0f;
            float grpExtra = grpSheetOpen ? 212f : 0f;
            bool grpWaitWake = !roomBusy && !gcBusy && !grpSheetOpen && roomDrawer == 0
                && !string.IsNullOrEmpty(roomId) && sleepPendingGroups.ContainsKey(roomId);
            float grpBarExtra = grpWaitWake ? 34f : ((!string.IsNullOrEmpty(gcErr) && !grpSheetOpen && roomDrawer == 0) ? 26f : 0f);
            float areaTop = top + 42f;
            float areaH = H - (areaTop - PanelRect.y) - inputH - rDrawerExtra - grpExtra - grpBarExtra - 24f;
            if (areaH < 80f) areaH = 80f;

            // 左侧要留出 34px 给头像和名字，气泡不能占满整行宽度
            float maxBubbleW = Mathf.Min(pw * 0.68f, pw - 42f);
            GUIStyle gTrSt = St(11, WxSub, TextAnchor.UpperLeft, false);
            gTrSt.wordWrap = true;
            float contentH = 10f;
            for (int i = 0; i < gcLines.Count; i++)
            {
                GcLine l = gcLines[i];
                bool isGrp = IsGroupRedPacket(l.text);
                bool isStk = !isGrp && IsSticker(l.text);
                bool isImg = !isGrp && !isStk && IsChatImage(l.text);
                bool isVoice = !isGrp && !isStk && !isImg && IsVoiceMsg(l.text);
                float bw = isVoice ? VoiceBubbleSize(l.text, maxBubbleW).x
                    : (isGrp ? RP_CARD_W : (isStk ? STK_BUBBLE_SIZE : BubbleWidth(l.text, maxBubbleW)));
                float bh = isVoice ? VoiceBubbleSize(l.text, maxBubbleW).y
                    : (isGrp ? GroupRedPacketHeight(l.text) : (isStk ? STK_BUBBLE_SIZE : BubbleHeight(l.text, bw)));
                if (isImg)
                {
                    ChatMsg tmpM = new ChatMsg(); tmpM.text = l.text;
                    Vector2 isz = MediaBubbleSize(tmpM);
                    if (isz.x > 0f) { bw = isz.x; bh = isz.y; }
                }
                if (RoomShowTime(i)) contentH += 18f;
                contentH += (GcLineIsMine(l) ? bh : 14f + bh) + 8f;
                if (isVoice)
                {
                    contentH += 20f;
                    if (voiceGroupExpandedIdx.Contains(i))
                    {
                        string vf, vtr; int vsec;
                        if (ParseVoiceMsg(l.text, out vf, out vsec, out vtr) && !string.IsNullOrEmpty(vtr))
                            contentH += Mathf.Max(22f, gTrSt.CalcHeight(new GUIContent(vtr), maxBubbleW - 18f) + 12f) + 4f;
                    }
                }
                if (ShowGroupInlineActions(i)) contentH += INLINE_ACT_H;
            }
            if (roomBusy || gcBusy) contentH += 24f;
            if (contentH < areaH) contentH = areaH;

            if (roomToBottom)
            {
                roomScroll.y = contentH - areaH;
                roomToBottom = false;
            }

            Rect view = new Rect(px, areaTop, pw, areaH);
            Rect canvas = new Rect(0f, 0f, pw - 8f, contentH);
            roomScroll = DragScroll("room", view, roomScroll, contentH);
            roomScroll = GUI.BeginScrollView(view, roomScroll, canvas, false, false,
                                            GUIStyle.none, GUIStyle.none);

            float y = 8f;
            for (int i = 0; i < gcLines.Count; i++)
            {
                GcLine l = gcLines[i];
                bool isGrp = IsGroupRedPacket(l.text);
                bool isStk = !isGrp && IsSticker(l.text);
                bool isImg = !isGrp && !isStk && IsChatImage(l.text);
                bool isVoice = !isGrp && !isStk && !isImg && IsVoiceMsg(l.text);
                float bw = isVoice ? VoiceBubbleSize(l.text, maxBubbleW).x
                    : (isGrp ? RP_CARD_W : (isStk ? STK_BUBBLE_SIZE : BubbleWidth(l.text, maxBubbleW)));
                float bh = isVoice ? VoiceBubbleSize(l.text, maxBubbleW).y
                    : (isGrp ? GroupRedPacketHeight(l.text) : (isStk ? STK_BUBBLE_SIZE : BubbleHeight(l.text, bw)));
                if (isImg)
                {
                    ChatMsg tmpM = new ChatMsg(); tmpM.text = l.text;
                    Vector2 isz = MediaBubbleSize(tmpM);
                    if (isz.x > 0f) { bw = isz.x; bh = isz.y; }
                }
                // 时间戳居中放在这一段的最上面，像微信那样。
                if (RoomShowTime(i))
                {
                    GUI.Label(new Rect(0f, y, pw - 8f, 14f), RoomTimeLabel(l.at), rmTime);
                    y += 18f;
                }
                if (GcLineIsMine(l))
                {
                    bool gShowAv = ChatBubbleAvatarOn;
                    float rAvOff = gShowAv ? 34f : 0f;
                    float x = pw - 8f - rAvOff - bw;
                    if (gShowAv)
                    {
                        Rect myAvR = new Rect(pw - 8f - 26f, y + 1f, 26f, 26f);
                        DrawWxAvatar(myAvR, GetBoundSelfChar(), MeName);
                    }
                    Rect br = new Rect(x, y, bw, bh);
                    if (isGrp) DrawGroupRedPacketBubble(br, l);
                    else if (isStk) { ChatMsg tm = new ChatMsg(); tm.text = l.text; DrawStickerBubble(br, tm); }
                    else if (isImg) { ChatMsg tm = new ChatMsg(); tm.text = l.text; DrawChatImageBubble(br, tm); }
                    else if (isVoice) { ChatMsg tm = new ChatMsg(); tm.mine = true; tm.text = l.text; DrawVoiceBubble(br, tm); }
                    else
                    {
                        GUI.DrawTexture(br, BubbleTex((int)br.width, (int)br.height, true));
                        GUI.Label(new Rect(br.x + 13f, br.y + (bh - BubbleTextH(bh)) * 0.5f, br.width - 26f, BubbleTextH(bh)),
                                  l.text, sBubbleMineTxt);
                    }
                    if (GUI.Button(br, GUIContent.none, GUIStyle.none))
                    {
                        if (isVoice)
                        {
                            string vf, vtr; int vsec;
                            if (ParseVoiceMsg(l.text, out vf, out vsec, out vtr))
                            {
                                if (vf == "__ERR__") { if (voiceGroupExpandedIdx.Contains(i)) voiceGroupExpandedIdx.Remove(i); else voiceGroupExpandedIdx.Add(i); }
                                else if (vf != "__GEN__" && !string.IsNullOrEmpty(vf)) VoicePlayFile(System.IO.Path.Combine(VoiceMsgDir(), vf));
                            }
                        }
                        else if (!isGrp || !TryClickGroupRedPacket(i))
                            gcLineMenu = (gcLineMenu == i) ? -1 : i;
                    }
                    y += bh + 4f;
                    if (isVoice)
                    {
                        string vf, vtr; int vsec;
                        ParseVoiceMsg(l.text, out vf, out vsec, out vtr);
                        bool vExp = voiceGroupExpandedIdx.Contains(i);
                        Rect trPill = new Rect(pw - 8f - rAvOff - 52f, y - 2f, 52f, 16f);
                        ApFill(trPill, 8f, darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.05f));
                        GUI.Label(trPill, vExp ? "收起字" : "转文字", St(9, WxSub, TextAnchor.MiddleCenter, false));
                        if (GUI.Button(trPill, GUIContent.none, GUIStyle.none)) { if (vExp) voiceGroupExpandedIdx.Remove(i); else voiceGroupExpandedIdx.Add(i); }
                        if (vf == "__ERR__" && !string.IsNullOrEmpty(vtr) && VoiceReady())
                        {
                            AssetCharacter vActor = RoomCharOf(l.who);
                            if (vActor != null)
                            {
                                Rect retryBtn = new Rect(trPill.x - 24f, trPill.y - 3f, 22f, 22f);
                                bool rHov = retryBtn.Contains(Event.current.mousePosition);
                                if (rHov) ApFill(retryBtn, 11f, darkMode ? new Color(1f, 1f, 1f, 0.10f) : new Color(0f, 0f, 0f, 0.06f));
                                IcDraw(new Rect(retryBtn.x + 5f, retryBtn.y + 5f, 12f, 12f), "refresh-cw", rHov ? WxInk : WxSub);
                                if (GUI.Button(retryBtn, GUIContent.none, GUIStyle.none))
                                {
                                    l.text = EncodeVoiceMsg("__GEN__", 0, vtr);
                                    SaveGroupChat(roomId);
                                    VoiceTriggerForGroupLine(vActor, l, vtr, roomId);
                                }
                            }
                        }
                        y += 20f;
                        if (vExp && !string.IsNullOrEmpty(vtr))
                        {
                            float trH = Mathf.Max(22f, gTrSt.CalcHeight(new GUIContent(vtr), maxBubbleW - 18f) + 12f);
                            Rect trCard = new Rect(pw - 8f - rAvOff - maxBubbleW, y - 2f, maxBubbleW, trH);
                            ApFill(trCard, 8f, darkMode ? new Color(1f, 1f, 1f, 0.06f) : new Color(0f, 0f, 0f, 0.04f));
                            GUI.Label(new Rect(trCard.x + 9f, trCard.y + 6f, trCard.width - 18f, trCard.height - 12f), vtr, gTrSt);
                            y += trH + 4f;
                        }
                    }
                    if (ShowGroupInlineActions(i))
                    {
                        bool canCopy = !isGrp && !isStk && !isImg && !isVoice && !string.IsNullOrEmpty(l.text);
                        int act = DrawInlineMsgActions(pw - 8f - rAvOff, y, true, false, canCopy, "g_" + i, l.text);
                        y += INLINE_ACT_H;
                        if (act == 3) { GcDeleteLine(i); break; }
                    }
                    y += 4f;
                }
                else
                {
                    AssetCharacter who = RoomCharOf(l.who);
                    DrawWxAvatar(new Rect(6f, y, 26f, 26f), who, l.who);
                    GUI.Label(new Rect(40f, y, pw - 50f, 12f), l.who, rmName);
                    Rect br = new Rect(40f, y + 14f, bw, bh);
                    if (isGrp) DrawGroupRedPacketBubble(br, l);
                    else if (isStk) { ChatMsg tm = new ChatMsg(); tm.text = l.text; DrawStickerBubble(br, tm); }
                    else if (isImg) { ChatMsg tm = new ChatMsg(); tm.text = l.text; DrawChatImageBubble(br, tm); }
                    else if (isVoice) { ChatMsg tm = new ChatMsg(); tm.mine = false; tm.text = l.text; DrawVoiceBubble(br, tm); }
                    else
                    {
                        GUI.DrawTexture(br, BubbleTex((int)br.width, (int)br.height, false));
                        GUI.Label(new Rect(br.x + 13f, br.y + (bh - BubbleTextH(bh)) * 0.5f, br.width - 26f, BubbleTextH(bh)),
                                  l.text, sBubbleOtherTxt);
                    }
                    if (GUI.Button(br, GUIContent.none, GUIStyle.none))
                    {
                        if (isVoice)
                        {
                            string vf, vtr; int vsec;
                            if (ParseVoiceMsg(l.text, out vf, out vsec, out vtr))
                            {
                                if (vf == "__ERR__") { if (voiceGroupExpandedIdx.Contains(i)) voiceGroupExpandedIdx.Remove(i); else voiceGroupExpandedIdx.Add(i); }
                                else if (vf != "__GEN__" && !string.IsNullOrEmpty(vf)) VoicePlayFile(System.IO.Path.Combine(VoiceMsgDir(), vf));
                            }
                        }
                        else if (!isGrp || !TryClickGroupRedPacket(i))
                            gcLineMenu = (gcLineMenu == i) ? -1 : i;
                    }
                    y += 14f + bh + 4f;
                    if (isVoice)
                    {
                        string vf, vtr; int vsec;
                        ParseVoiceMsg(l.text, out vf, out vsec, out vtr);
                        bool vExp = voiceGroupExpandedIdx.Contains(i);
                        Rect trPill = new Rect(40f, y - 2f, 52f, 16f);
                        ApFill(trPill, 8f, darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.05f));
                        GUI.Label(trPill, vExp ? "收起字" : "转文字", St(9, WxSub, TextAnchor.MiddleCenter, false));
                        if (GUI.Button(trPill, GUIContent.none, GUIStyle.none)) { if (vExp) voiceGroupExpandedIdx.Remove(i); else voiceGroupExpandedIdx.Add(i); }
                        if (vf == "__ERR__" && !string.IsNullOrEmpty(vtr) && VoiceReady() && who != null)
                        {
                            Rect retryBtn = new Rect(trPill.xMax + 4f, trPill.y - 3f, 22f, 22f);
                            bool rHov = retryBtn.Contains(Event.current.mousePosition);
                            if (rHov) ApFill(retryBtn, 11f, darkMode ? new Color(1f, 1f, 1f, 0.10f) : new Color(0f, 0f, 0f, 0.06f));
                            IcDraw(new Rect(retryBtn.x + 5f, retryBtn.y + 5f, 12f, 12f), "refresh-cw", rHov ? WxInk : WxSub);
                            if (GUI.Button(retryBtn, GUIContent.none, GUIStyle.none))
                            {
                                l.text = EncodeVoiceMsg("__GEN__", 0, vtr);
                                SaveGroupChat(roomId);
                                VoiceTriggerForGroupLine(who, l, vtr, roomId);
                            }
                        }
                        y += 20f;
                        if (vExp && !string.IsNullOrEmpty(vtr))
                        {
                            float trH = Mathf.Max(22f, gTrSt.CalcHeight(new GUIContent(vtr), maxBubbleW - 18f) + 12f);
                            Rect trCard = new Rect(40f, y - 2f, maxBubbleW, trH);
                            ApFill(trCard, 8f, darkMode ? new Color(1f, 1f, 1f, 0.06f) : new Color(0f, 0f, 0f, 0.04f));
                            GUI.Label(new Rect(trCard.x + 9f, trCard.y + 6f, trCard.width - 18f, trCard.height - 12f), vtr, gTrSt);
                            y += trH + 4f;
                        }
                    }
                    if (ShowGroupInlineActions(i))
                    {
                        bool canRoll = (i == gcLines.Count - 1) && !roomBusy && !gcBusy;
                        bool canCopy = !isGrp && !isStk && !isImg && !isVoice && !string.IsNullOrEmpty(l.text);
                        int act = DrawInlineMsgActions(40f, y, false, canRoll, canCopy, "g_" + i, l.text);
                        if (canCopy && VoiceReady() && who != null)
                        {
                            float vx = 40f + (canRoll ? 86f : 60f);
                            Rect vr = new Rect(vx, y + 4f, 46f, 18f);
                            ApFill(vr, 9f, new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.16f));
                            GUI.Label(vr, "转语音", St(9, WxAcc, TextAnchor.MiddleCenter, true));
                            if (GUI.Button(vr, GUIContent.none, GUIStyle.none))
                            {
                                VoiceConvertGroupLine(i);
                                gcLineMenu = -1;
                            }
                        }
                        y += INLINE_ACT_H;
                        if (act == 1) { GcRegenerateLast(); break; }
                        if (act == 3) { GcDeleteLine(i); break; }
                    }
                    y += 4f;
                }
            }
            if ((roomBusy && roomBusyId == roomId) || gcBusy)
                GUI.Label(new Rect(28f, y + 2f, 200f, 18f),
                          (roomBusy && roomBusyId == roomId) ? "正在输入…" : "他们正在聊…", rmMeta);
            GUI.EndScrollView();

            if (gcLines.Count == 0 && !roomBusy && !gcBusy)
            {
                GUI.Label(new Rect(px + 8f, areaTop + 24f, pw - 16f, 18f), "群里还没人说话", sSub);
                GUI.Label(new Rect(px + 8f, areaTop + 46f, pw - 16f, 40f),
                          "在下面说点什么，会有人接；右上角「⋯」里有成员、群公告、群记忆。", rmEmpty);
            }

            // 群聊统一采用微信风格输入区：[ 宽输入框 ]  [ ☺ ]  [ + / 发送 ]
            float iy = PanelRect.y + H - inputH - rDrawerExtra - 14f;
            DrawGroupRedPacketSheet(px, pw, iy);
            if (grpWaitWake)
            {
                Rect sbR = new Rect(px, iy - 30f, pw, 24f);
                ApFill(sbR, 12f, darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.05f));
                GUI.Label(new Rect(sbR.x + 10f, sbR.y, sbR.width - 78f, sbR.height),
                    "群里都在睡觉，有人醒来会自动回复…", St(11, WxSub, TextAnchor.MiddleLeft, false));
                Rect wkR = new Rect(sbR.xMax - 64f, sbR.y + 2f, 58f, 20f);
                ApFill(wkR, 10f, new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.18f));
                GUI.Label(wkR, "叫醒大家", St(10, WxAcc, TextAnchor.MiddleCenter, true));
                if (GUI.Button(wkR, GUIContent.none, GUIStyle.none))
                {
                    string m0 = sleepPendingGroups[roomId];
                    sleepPendingGroups.Remove(roomId);
                    roomBusy = true;
                    gcBusyKey = GcKey();
                    StartCoroutine(RoomReply(m0));
                }
            }
            else if (!string.IsNullOrEmpty(gcErr) && !grpSheetOpen && roomDrawer == 0)
                GUI.Label(new Rect(px + 8f, iy - 26f, pw - 16f, 20f), gcErr, rmErr);

            bool hasRoomText = roomInput != null && roomInput.Trim().Length > 0;
            float rRightW = hasRoomText ? 96f : 74f;
            Rect inR = new Rect(px, iy, pw - rRightW, inputH);
            bool canSendPre = hasRoomText && !roomBusy && gcPick.Count > 0;
            bool roomEnter;
            ApDrawAutoInput(inR, "roomin", ref roomInput, "发群消息…", 2000, 42f, canSendPre, out roomEnter);
            bool roomFocus = GUI.GetNameOfFocusedControl() == "roomin";
            if (roomFocus && Event.current.type == EventType.MouseDown && inR.Contains(Event.current.mousePosition))
            { roomDrawer = 0; grpSheetOpen = false; }

            bool canSend = hasRoomText && !roomBusy && gcPick.Count > 0;
            float rBtnY = iy + inputH - 37f;

            // 按钮 1：笑脸（表情包抽屉）
            Rect rStkBtn = new Rect(inR.xMax + 6f, rBtnY, 32f, 32f);
            ApFill(rStkBtn, 16f, roomDrawer == 1 ? WxAcc : WxCardBg2());
            DrawSmileyButtonIcon(rStkBtn, roomDrawer == 1 ? WxOnAcc : WxInk);
            if (GUI.Button(rStkBtn, GUIContent.none, GUIStyle.none))
            {
                grpSheetOpen = false; gcLineMenu = -1;
                roomDrawer = (roomDrawer == 1) ? 0 : 1;
                if (roomDrawer == 1) { StickersEnsureScanned(true); roomToBottom = true; }
            }

            // 按钮 2：发送 或 「+」更多功能抽屉（图片 / 群红包 / 表情目录）
            if (hasRoomText)
            {
                Rect sendR = new Rect(rStkBtn.xMax + 6f, rBtnY, 52f, 32f);
                ApFill(sendR, 16f, new Color(WxAcc.r, WxAcc.g, WxAcc.b, canSend ? 0.96f : 0.28f));
                GUI.Label(sendR, "发送", sOnAccent);
                if (GUI.Button(sendR, GUIContent.none, GUIStyle.none) && canSend) { roomDrawer = 0; grpSheetOpen = false; RoomSend(); }
            }
            else
            {
                Rect rPlusBtn = new Rect(rStkBtn.xMax + 6f, rBtnY, 32f, 32f);
                ApFill(rPlusBtn, 16f, roomDrawer == 2 ? WxAcc : WxCardBg2());
                IcDraw(new Rect(rPlusBtn.x + 8f, rPlusBtn.y + 8f, 16f, 16f), "plus", roomDrawer == 2 ? WxOnAcc : WxInk);
                if (GUI.Button(rPlusBtn, GUIContent.none, GUIStyle.none))
                {
                    grpSheetOpen = false; gcLineMenu = -1;
                    roomDrawer = (roomDrawer == 2) ? 0 : 2;
                    if (roomDrawer == 2) roomToBottom = true;
                }
            }

            if (roomDrawer != 0)
                DrawRoomBottomDrawer(px, pw, iy + inputH + 8f);

            if (roomEnter && canSend)
            {
                roomDrawer = 0; grpSheetOpen = false;
                RoomSend();
                Event.current.Use();
            }

            if (!string.IsNullOrEmpty(roomErr))
                GUI.Label(new Rect(px, iy - 20f, pw, 16f), roomErr, rmMeta);
        }

        // 间隔超过 5 分钟才在消息上方插一条时间，别每条都堆
        private bool RoomShowTime(int i)
        {
            if (i < 0 || i >= gcLines.Count) return false;
            long at = gcLines[i].at;
            if (at <= 0) return false;
            return i == 0 || at - gcLines[i - 1].at > 300;
        }

        private float BubbleTextH(float bh)
        {
            return Mathf.Max(18f, bh - 18f);
        }

        // ================= 我发一条，群里回 =================

        private void RoomSend()
        {
            if (roomBusy || string.IsNullOrEmpty(roomId)) return;
            string t = (roomInput == null) ? "" : roomInput.Trim();
            if (t.Length == 0) return;
            if (gcPick.Count == 0)
            {
                roomErr = "群里没有当前存档的成员，先加人";
                return;
            }

            GcLine l = new GcLine();
            l.who = RoomMe();
            l.mine = true;
            l.text = t;
            l.at = RoomNow();
            gcLines.Add(l);
            roomInput = "";
            roomErr = "";
            roomToBottom = true;
            SaveGroupChat();
            // 手动模式下发完不自动回，等玩家点「让他们聊几句」
            GroupDef gm = GroupFind(roomId);
            if (gm != null && gm.mode == 2) return;
            TriggerOrQueueGroupReply(t);
        }

        // 精简卡：尊重「读取官方特质 / 读取手写人设」开关
        private string TinyCard(AssetCharacter c)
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
                        string t = TraitNames(d);
                        if (t.Length > 0) sb.Append("，").Append(t);
                    }
                }
            }
            catch { }
            string p = PersonaOf(c);
            if (p.Length > 0)
                sb.Append("。").Append(p.Replace("\r", " ").Replace("\n", " "));
            sb.Append('\n');
            return sb.ToString();
        }

        // 「这轮最该接话的几个人」：最近说得少的优先，同分看健谈度
        private List<string> RoomFocusNames(int take, string mineText)
        {
            Dictionary<string, int> cnt = new Dictionary<string, int>();
            for (int i = 0; i < gcPick.Count; i++) cnt[NameOf(gcPick[i])] = 0;
            int from = Math.Max(0, gcLines.Count - 12);
            for (int i = from; i < gcLines.Count; i++)
            {
                string w = gcLines[i].who;
                if (string.IsNullOrEmpty(w)) continue;
                int n0;
                if (cnt.TryGetValue(w, out n0)) cnt[w] = n0 + 1;
            }
            List<string> names = new List<string>();
            foreach (var kv in cnt)
            {
                // 低健谈度的人除非被点名，否则不进"优先接话"名单 ——
                // 之前按"谁没说话"排序，把 30 的人也排到最前，和健谈度直接打架。
                bool called = !string.IsNullOrEmpty(mineText)
                    && (mineText.Contains(kv.Key) || TextMentionsChar(mineText, RoomCharOf(kv.Key)));
                if (TalkScore(kv.Key) < 30 && !called) continue;
                names.Add(kv.Key);
            }
            if (names.Count == 0) foreach (var kv in cnt) names.Add(kv.Key);
            names.Sort(delegate (string a, string b)
            {
                int ca, cb;
                cnt.TryGetValue(a, out ca); cnt.TryGetValue(b, out cb);
                if (ca != cb) return ca.CompareTo(cb);
                return TalkScore(b).CompareTo(TalkScore(a));
            });
            if (names.Count > take) names = names.GetRange(0, take);
            return names;
        }

        // 群聊里"该让谁先说"的打分：健谈度高、且这轮还没说话的优先
        private int TalkScore(string name)
        {
            int talk = 50;
            for (int i = 0; i < gcPick.Count; i++)
                if (NameOf(gcPick[i]) == name) { try { talk = PersonaLoad(gcPick[i]).talkative; } catch { } break; }
            return talk;
        }

        // 群聊的系统提示词。抽成方法是为了让「聊天信息」里能原样看到注入的内容。
        private string RoomSysPrompt(GroupDef g)
        {
            if (g == null) return "";
            StringBuilder sys = new StringBuilder();
            sys.Append("你在写《Paralives》里的微信群聊。\n");
            sys.Append("群名：").Append(g.name).Append('\n');
            sys.Append("群里的人：");
            for (int i = 0; i < gcPick.Count; i++)
            {
                if (i > 0) sys.Append('、');
                sys.Append(NameOf(gcPick[i]));
                int talk = 50;
                try { PersonaCard pc0 = PersonaLoad(gcPick[i]); if (pc0 != null) talk = pc0.talkative; } catch { }
                int sf = GetStickerFreq(gcPick[i]);
                string sfTag = sf == 0 ? "，不发表情包" : (sf == 2 ? "，爱发表情包" : "");
                sys.Append("（健谈度 ").Append(talk).Append(sfTag).Append("）");
            }
            sys.Append("，还有").Append(RoomMe()).Append("（就是刚才说话的人）。\n");
            if (!string.IsNullOrEmpty(g.topic))
                sys.Append("群公告：").Append(g.topic).Append('\n');
            if (!string.IsNullOrEmpty(g.prompt))
                sys.Append("【群设定】玩家写的，必须遵守：\n").Append(g.prompt).Append('\n');
            sys.Append("规则：\n");
            sys.Append("- 输出 JSON 数组，不要代码块标记，每项 {\"who\":\"名字\",\"text\":\"内容\"}\n");
            sys.Append("- **严格遵守下方【本轮发言名单】**：只写名单里的人的台词，不在名单里的人本轮潜水，一条也不要写\n");
            sys.Append("- 一共给 1~4 条；名单里有 2 人以上时尽量让名单里的人都出声；健谈度 >=70 的人可以连发两条（抢话/补刀/拆台）\n");
            sys.Append("- 不要所有人都回同一件事；有人搭腔、有人岔开、有人只回「嗯」都行\n");
            sys.Append("- 也可以接上一条别人说的话（拆台、附议、追问），不是只能回应我\n");
            sys.Append("- who 必须是成员名字之一，不能是「").Append(RoomMe()).Append("」\n");
            sys.Append("- text 是一句话，短、口语，可以只回「嗯」「啊？」「哈哈哈」\n");
            sys.Append("- **句末不要加句号「。」**（问号、叹号、句中逗号正常用；只有表达无语、冷场或强忍生气时才刻意用句号）\n");
            sys.Append("- 符合每个人年龄/性格/和说话人的关系；不要旁白、括号动作、表情堆砌\n");
            sys.Append("- 如果有人刚发了拼手气群红包且给出了抢红包结果，按结果自然吐槽手气或道谢，不要自己编造金额\n");
            sys.Append("- 如果某人因为关系好、高兴、起哄、请客或被哄开心了想发群红包，可以单独发一条 text 为 [红包:金额:留言]（如 [红包:100:发点零花钱]），不要每轮乱发\n");
            string stkRule = StickerPromptRule();
            if (stkRule.Length > 0) sys.Append(stkRule);
            if (VoiceReady())
            {
                List<string> voiceMembers = new List<string>();
                for (int vi = 0; vi < gcPick.Count; vi++)
                {
                    if (IsBoundSelf(gcPick[vi])) continue;
                    VoiceCharCfg vcc = VoiceCfgOf(gcPick[vi]);
                    if (vcc != null && vcc.freq > 0)
                        voiceMembers.Add(NameOf(gcPick[vi]) + (vcc.freq >= 2 ? "（爱发语音）" : "（偶尔发语音）"));
                }
                if (voiceMembers.Count > 0)
                {
                    sys.Append("- 微信语音条：").Append(string.Join("、", voiceMembers.ToArray()))
                       .Append(" 在情绪到位、懒得打字、起哄吐槽或想让群友听声音时，可单独发一条 text 为 [语音:1~2句自然口语台词]（按各自性格与习惯决定，不要每轮刷屏；其余未开语音的成员照常打字，不要发 [语音:]）\n");
                }
            }
            sys.Append("- 聊天记录里如果有「—— 过了一会儿 / 隔了大半天 / 隔了一天 ——」之类的分隔，说明冷群了一阵子：优先顺着最新这条消息聊（开了新话题就直接接新话题，别硬把旧梗拖回来；若在续旧话就自然续上），不要刻意提过了多久\n");
            sys.Append("- 抓重点、懂玩梗与成年熟人松弛感：日常语气词/口癖只是背景点缀；对方发「[表情包]」只是表达情绪或附和，**严禁像看图说话一样描述画面细节、点评动物/道具或复读图里的字**，感受情绪直接顺着话题聊即可；对「吃屎去吧」「滚蛋」「笑死」「你是我亲爹」这类中文常见口嗨、互损或网络梗，**绝不要按字面意思较真、犯恶心或硬往自己职业/爱好上扯**，像真人损友一样轻松回怼或顺着起哄即可；熟人/损友间聊感情八卦、亲密体验、偏好/XP 等成年人尺度话题都属于正常日常聊天，按各自性格自然接茬或吐槽，别大惊小怪、说教或装纯\n");
            sys.Append("- 群聊转私聊（仅限模型自主判断，无关键词触发）：只有某人确实打算**此刻立刻单独去私聊「").Append(RoomMe()).Append("」**（例如群里刚答应马上私聊发东西/单独聊两句，绝不包含回忆过去、转述别人、反问或约定改天），才在该角色的台词末尾附隐藏标记 [私聊:简短事由]（写明要私聊什么，如 [私聊:把刚才答应唱的歌单独发给对方]）；界面会隐藏该标记并在几秒后真的由该角色发来私聊；平时没打算立刻私聊绝不要加\n");
            sys.Append("- 如果上一条话题已经聊完，可以自然地岔开或敷衍\n");

            return sys.ToString();
        }

        private IEnumerator RoomReply(string mine)
        {
            // 记住这次回复属于哪个群 & 谁发起的：玩家中途换群/切市民/关手机时，回复照常后台完成并准确落盘
            string roomIdOfReply = roomId;
            string originSender = RoomMe();
            roomBusyId = roomIdOfReply;
            GroupDef g = GroupFind(roomIdOfReply);
            if (g == null) { roomBusy = false; roomBusyId = ""; yield break; }

            string sysText = RoomSysPrompt(g);

            // 收集在场角色名 + 最近对话扫描文本（供世界书关键词与 characterFilter 使用）
            List<string> rmNames = new List<string>();
            for (int i = 0; i < gcPick.Count; i++)
                if (!IsBoundSelf(gcPick[i])) rmNames.Add(NameOf(gcPick[i]));
            string[] rmActive = rmNames.ToArray();

            StringBuilder qb = new StringBuilder(mine);
            for (int i = Math.Max(0, gcLines.Count - 8); i < gcLines.Count - 1; i++)
                qb.Append(' ').Append(ChatMessagePromptText(GroupRedPacketToPromptText(gcLines[i].text), gcLines[i].mine));
            string rmScan = qb.ToString();

            StringBuilder user = new StringBuilder();
            // ② 世界书 · 角色前 (pos = 0)
            string wbRm0 = WbCollectBlock(rmScan, "", 0, true, null, rmActive);
            if (wbRm0.Length > 0) user.Append(wbRm0).Append('\n');

            // ③ User 身份 + ④ Char 人物卡
            user.Append("【手机主人（User）】").Append(BuildMeContextLine(null)).Append('\n');
            user.Append("【人物（Char）】\n");
            // cardMode 1：只给这轮要接话的人完整小卡，其他人精简卡
            List<string> focus = (g.cardMode == 1) ? RoomFocusNames(2, mine) : null;
            for (int i = 0; i < gcPick.Count; i++)
            {
                if (IsBoundSelf(gcPick[i])) continue;
                bool full = (focus == null) || focus.Contains(NameOf(gcPick[i])) || gcPick.Count <= 2;
                user.Append(full ? ShortCard(gcPick[i]) : TinyCard(gcPick[i]));
            }

            // ⑤ 世界书 · 角色后 (pos = 1)
            string wbRm1 = WbCollectBlock(rmScan, "", 1, true, null, rmActive);
            if (wbRm1.Length > 0) user.Append('\n').Append(wbRm1);

            // ⑥ 群记忆 + 熟人圈公开大事（严格按需召回 + 标明知情人范围，绝不泄露普通私聊事实）
            string memo = GcMemoPrompt(rmScan);
            if (memo.Length > 0) user.Append('\n').Append(memo);
            string gShared = MemSharedBlockForGroup(gcPick, rmScan);
            if (gShared.Length > 0) user.Append('\n').Append(gShared);

            user.Append("\n【刚才的对话】\n");
            int from = Math.Max(0, gcLines.Count - 16);
            for (int i = from; i < gcLines.Count; i++)
            {
                if (i > from)
                {
                    string gap = FuzzyTimeGapLabel(gcLines[i - 1].at, gcLines[i].at);
                    if (gap.Length > 0) user.Append("—— ").Append(gap).Append(" ——\n");
                }
                string lineTx = IsGroupRedPacket(gcLines[i].text)
                    ? GroupRedPacketToPromptText(gcLines[i].text)
                    : ChatMessagePromptText(gcLines[i].text, GcLineIsMine(gcLines[i]), i == gcLines.Count - 1);
                user.Append(gcLines[i].who).Append("：").Append(lineTx).Append('\n');
            }

            // ⑦ 世界书 · 场景深度 (pos = 4)
            string wbRm4 = WbCollectBlock(rmScan, "", 4, true, null, rmActive);
            if (wbRm4.Length > 0) user.Append('\n').Append(wbRm4);
            // 代码侧按「群聊健谈度(0~100)」做真实概率抽签，并自动剔除正在睡觉的成员
            if (gcPick.Count > 0)
            {
                List<string> rolled = new List<string>();
                List<string> sleepers = new List<string>();
                string bestName = "";
                int bestTalk = -1;
                for (int i = 0; i < gcPick.Count; i++)
                {
                    if (IsBoundSelf(gcPick[i])) continue;
                    string nm = NameOf(gcPick[i]);
                    if (IsCharSleeping(gcPick[i])) { sleepers.Add(nm); continue; }
                    int tk = TalkScore(nm);
                    if (tk > bestTalk) { bestTalk = tk; bestName = nm; }
                    bool mentioned = !string.IsNullOrEmpty(mine)
                        && (mine.IndexOf(nm, StringComparison.OrdinalIgnoreCase) >= 0 || TextMentionsChar(mine, gcPick[i]));
                    if (mentioned || UnityEngine.Random.Range(0, 100) < Mathf.Clamp(tk, 5, 98))
                        rolled.Add(nm);
                }
                // 如果玩家手动点了「叫醒大家」且所有人都在睡，则兜底挑最健谈的一位迷糊回应
                if (rolled.Count == 0 && !string.IsNullOrEmpty(bestName)) rolled.Add(bestName);
                if (rolled.Count == 0 && sleepers.Count > 0) rolled.Add(sleepers[0]);
                // 最多 3 人同轮发言，防止刷屏；若超 3 人随机抽 3 位（保留被点名的人优先），避免低健谈度成员每次都被高健谈度挤掉一直哑火
                if (rolled.Count > 3)
                {
                    for (int ri = rolled.Count - 1; ri > 0; ri--)
                    {
                        int rj = UnityEngine.Random.Range(0, ri + 1);
                        string tmpR = rolled[ri]; rolled[ri] = rolled[rj]; rolled[rj] = tmpR;
                    }
                    // 被点名的始终排前面不被截掉
                    if (!string.IsNullOrEmpty(mine))
                    {
                        rolled.Sort(delegate (string a, string b)
                        {
                            bool ma = mine.IndexOf(a, StringComparison.OrdinalIgnoreCase) >= 0;
                            bool mb = mine.IndexOf(b, StringComparison.OrdinalIgnoreCase) >= 0;
                            return mb.CompareTo(ma);
                        });
                    }
                    rolled = rolled.GetRange(0, 3);
                }

                user.Append("\n【本轮发言名单】仅限：").Append(string.Join("、", rolled.ToArray()));
                user.Append("（其余群成员本轮潜水，不要写他们的台词");
                if (sleepers.Count > 0) user.Append("；其中 ").Append(string.Join("、", sleepers.ToArray())).Append(" 正在睡觉");
                user.Append("）。");
                GroupDef gNow2 = GroupFind(roomId);
                if (gNow2 != null && gNow2.mode == 1)
                {
                    string last = "";
                    for (int i = gcLines.Count - 1; i >= 0; i--)
                        if (!GcLineIsMine(gcLines[i]) && !string.IsNullOrEmpty(gcLines[i].who)) { last = gcLines[i].who; break; }
                    int li = -1;
                    for (int i = 0; i < gNow2.members.Count; i++)
                        if (string.Equals(gNow2.members[i], last, StringComparison.OrdinalIgnoreCase)) { li = i; break; }
                    string nxt = "";
                    for (int k = 1; k <= gNow2.members.Count; k++)
                    {
                        string nm = gNow2.members[(li + k) % gNow2.members.Count];
                        bool inPick = false;
                        for (int i = 0; i < gcPick.Count; i++) if (NameOf(gcPick[i]) == nm) { inPick = true; break; }
                        if (inPick) { nxt = nm; break; }
                    }
                    if (nxt.Length > 0) user.Append("（轮流模式）由 " + nxt + " 先开口。");
                }
                user.Append('\n');
            }

            user.Append("\n现在只写他们对我最后那句话的回应，直接给 JSON 数组。");

            string res = null;
            string err = null;
            // 若玩家刚发了群图片，走 LlmCall 附带原图让视觉模型真正看图回复
            List<LlmTurn> rturns = new List<LlmTurn>();
            LlmTurn rt0 = new LlmTurn();
            rt0.role = "user";
            rt0.text = user.ToString();
            if (gcLines.Count > 0)
            {
                string gImgFn, gStkNm;
                string lastTx = gcLines[gcLines.Count - 1].text;
                if (TryParseChatImage(lastTx, out gImgFn))
                {
                    string ip = GetVisionImagePathForFile(Path.Combine(ChatImgDir(), gImgFn));
                    if (!string.IsNullOrEmpty(ip)) rt0.imagePath = ip;
                }
                else if (GcLineIsMine(gcLines[gcLines.Count - 1]) && TryParseSticker(lastTx, out gStkNm))
                {
                    string sp = GetStickerVisionImagePath(gStkNm);
                    if (!string.IsNullOrEmpty(sp)) rt0.imagePath = sp;
                }
            }
            rturns.Add(rt0);
            yield return LlmCall(sysText, rturns, 4500, 0.95f,
                delegate (string s) { res = s; },
                delegate (string e) { err = e; });

            if (err != null)
            {
                roomBusy = false;
                roomBusyId = "";
                gcBusyKey = "";
                roomErr = err;
                yield break;
            }

            List<GcLine> rawFresh = RoomParseReplies(res);
            List<GcLine> fresh = new List<GcLine>();
            AssetCharacter dmHandoffWho = null;
            string dmHandoffReason = "";
            for (int i = 0; i < rawFresh.Count; i++)
            {
                if (!string.IsNullOrEmpty(originSender) && string.Equals((rawFresh[i].who ?? "").Trim(), originSender.Trim(), StringComparison.OrdinalIgnoreCase))
                    continue;
                string cleanedLine, dmHit;
                bool hasDm = TryExtractGroupDmIntent(rawFresh[i].text, out cleanedLine, out dmHit);
                if (hasDm && dmHandoffWho == null)
                {
                    AssetCharacter dmC = RoomCharOf(rawFresh[i].who);
                    if (dmC != null && !IsBoundSelf(dmC) && !IsCharDead(dmC))
                    {
                        dmHandoffWho = dmC;
                        dmHandoffReason = dmHit;
                    }
                }
                List<string> expanded = ExpandAiMediaTokens(cleanedLine, true);
                for (int k = 0; k < expanded.Count; k++)
                {
                    GcLine nl = new GcLine();
                    nl.who = rawFresh[i].who;
                    nl.mine = false;
                    nl.text = expanded[k];
                    nl.at = rawFresh[i].at;
                    fresh.Add(nl);
                }
            }
            if (fresh.Count > 0)
            {
                try
                {
                    StringBuilder jb = new StringBuilder();
                    jb.Append(originSender).Append("：").Append(mine).Append('\n');
                    for (int k = 0; k < fresh.Count; k++)
                        jb.Append(fresh[k].who).Append("：").Append(ChatMessagePromptText(fresh[k].text, false)).Append('\n');
                    FbJudgeGroupDialogue(gcPick, jb.ToString());
                }
                catch { }
            }
            if (fresh.Count == 0)
            {
                string head = (res == null) ? "(空)" : res.Substring(0, Mathf.Min(180, res.Length));
                Logger.LogWarning("[AICHAT] room parse fail len=" + ((res == null) ? 0 : res.Length)
                    + " head=" + head.Replace("\n", " "));
                roomBusy = false;
                roomBusyId = "";
                gcBusyKey = "";
                roomErr = "这句没人接（模型没给出可解析的回复），再发一条试试";
                yield break;
            }

            // 逐条落下（用 WaitForSecondsRealtime：暂停游戏/退出手机也绝不卡死！）
            for (int i = 0; i < fresh.Count; i++)
            {
                yield return new WaitForSecondsRealtime(UnityEngine.Random.Range(0.4f, 1.1f));
                GcLine l = fresh[i];
                l.at = RoomNow();
                l.mine = false;
                string gVoiceLine;
                bool isAutoVoice = TryExtractVoiceCmd(l.text, out gVoiceLine);
                if (isAutoVoice)
                    l.text = VoiceReady() ? EncodeVoiceMsg("__GEN__", 0, gVoiceLine) : WxCleanEmoji(gVoiceLine);
                if (roomId == roomIdOfReply)
                {
                    gcLines.Add(l);
                    roomToBottom = true;
                    SaveGroupChat(roomIdOfReply);
                    if (isAutoVoice && VoiceReady())
                    {
                        AssetCharacter vWho = RoomCharOf(l.who);
                        if (vWho != null) VoiceTriggerForGroupLine(vWho, l, gVoiceLine, roomIdOfReply);
                        else l.text = WxCleanEmoji(gVoiceLine);
                    }
                }
                else
                {
                    AppendGroupLineToDisk(roomIdOfReply, l);
                }
                // 不在这个群页上（手机收了 / 切到别处）就记未读
                if (!(open && page == 6 && roomId == roomIdOfReply)) WxUnreadAddKey("g_" + roomIdOfReply);
            }

            // 群聊转私聊：纯由模型自主输出 [私聊:事由] 触发，几秒后立刻由该角色带着最近 8 条群聊上下文发起真实私聊！
            if (dmHandoffWho != null)
            {
                StringBuilder gCtx = new StringBuilder();
                int gFrom = Math.Max(0, gcLines.Count - 8);
                for (int gi = gFrom; gi < gcLines.Count; gi++)
                {
                    if (gi > gFrom) gCtx.Append('\n');
                    gCtx.Append(gcLines[gi].who).Append("：").Append(WxClip(ChatMessagePreviewText(gcLines[gi].text), 48));
                }
                StartCoroutine(ProactiveGroupHandoffCo(dmHandoffWho, dmHandoffReason, gCtx.ToString()));
            }

            roomBusy = false;
            roomBusyId = "";
            gcBusyKey = "";
            StartCoroutine(GcMemoAbsorb(fresh));
            Logger.LogInfo("[AICHAT] room reply: " + fresh.Count + " lines / total " + gcLines.Count);
        }

        private void AppendGroupLineToDisk(string rid, GcLine line)
        {
            if (string.IsNullOrEmpty(rid) || line == null) return;
            try
            {
                string p = Path.Combine(ChatDir, "g_" + rid + ".json");
                JObject root = File.Exists(p) ? JObject.Parse(File.ReadAllText(p, Encoding.UTF8)) : new JObject();
                JArray arr = root["lines"] as JArray;
                if (arr == null) { arr = new JArray(); root["lines"] = arr; }
                JObject lo = new JObject();
                lo["who"] = line.who ?? "";
                lo["text"] = line.text ?? "";
                lo["mine"] = line.mine;
                lo["at"] = line.at;
                arr.Add(lo);
                WriteJsonAtomic(p, root.ToString());
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] append group disk: " + e.Message); }
        }

        // 提取群聊中的隐藏标记 [私聊:事由]（纯由模型按语境自主触发，不做关键词硬匹配，杜绝复杂场面误触）
        private static bool TryExtractGroupDmIntent(string raw, out string cleaned, out string reason)
        {
            cleaned = raw ?? "";
            reason = "";
            if (string.IsNullOrEmpty(cleaned)) return false;

            string[] heads = new string[] { "[私聊:", "[私聊：", "【私聊:", "【私聊：" };
            for (int h = 0; h < heads.Length; h++)
            {
                int idx = cleaned.IndexOf(heads[h], StringComparison.OrdinalIgnoreCase);
                if (idx < 0) continue;
                int end = cleaned.IndexOf(heads[h][0] == '[' ? ']' : '】', idx + heads[h].Length);
                if (end > idx)
                {
                    reason = cleaned.Substring(idx + heads[h].Length, end - (idx + heads[h].Length)).Trim();
                    cleaned = (cleaned.Substring(0, idx) + cleaned.Substring(end + 1)).Trim();
                    if (string.IsNullOrEmpty(reason)) reason = cleaned;
                    return true;
                }
            }
            return false;
        }

        private List<GcLine> RoomParseReplies(string res)
        {
            List<GcLine> outl = new List<GcLine>();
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
                        string who = (arr[i]["who"] == null) ? "" : (string)arr[i]["who"];
                        string tx = (arr[i]["text"] == null) ? "" : (string)arr[i]["text"];
                        if (string.IsNullOrEmpty(tx)) continue;
                        if (string.IsNullOrEmpty(who) && gcPick.Count > 0) who = NameOf(gcPick[0]);
                        GcLine l = new GcLine();
                        l.who = who.Trim();
                        l.text = tx.Trim();
                        outl.Add(l);
                    }
                }
                catch { }
            }
            if (outl.Count > 0) return outl;

            // 退化：模型给了「名字：内容」也行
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
                if (tx.Length == 0) continue;
                GcLine l = new GcLine();
                l.who = who;
                l.text = tx;
                outl.Add(l);
            }
            return outl;
        }

        // ================= 新建群页（page 19） =================

        private void DrawRoomNew(float top)
        {
            RoomStyle();
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;

            WxBackBtn(new Rect(px, top, 26f, 26f));
            if (GUI.Button(new Rect(px - 7f, top - 7f, 44f, 44f), GUIContent.none, GUIStyle.none)) page = roomNewFrom;
            GUI.Label(new Rect(px + 36f, top + 1f, pw - 40f, 20f), "发起群聊", rmTitle);
            GUI.Label(new Rect(px + 36f, top + 21f, pw - 40f, 14f), "选几个人，建好以后会一直留在微信里", rmMeta);

            float y = top + 48f;
            Rect nameBox = new Rect(px, y, pw, 30f);
            GUI.DrawTexture(nameBox, tCard);
            GUI.SetNextControlName("gname");
            roomNewName = GUI.TextField(new Rect(nameBox.x + 12f, nameBox.y + 4f, nameBox.width - 24f, 22f),
                                        roomNewName == null ? "" : roomNewName, 24, sInput);
            if (roomNewName.Length == 0)
                GUI.Label(new Rect(nameBox.x + 12f, nameBox.y + 5f, nameBox.width - 24f, 20f), "群名（不填就用名字拼）", rmMeta);
            y += 38f;

            float listH = PanelRect.y + H - y - 74f;
            if (listH < 100f) listH = 100f;
            float rowH = 44f;
            // 这里故意不用 GUI.BeginScrollView：在 page 19 的绘制上下文里，
            // BeginScrollView 的裁剪区会把后面的内容（包括底部按钮）一起裁掉，
            // 表现为「只有标题和输入框，下面全空」。
            // 一个家庭最多 9 人，行高 44 一共不到 400px，本来就不需要滚动。
            int maxRows = Mathf.FloorToInt((listH - 8f) / rowH);
            int drawn = 0;
            float ly = y + 4f;
            for (int i = 0; i < members.Count && drawn < maxRows; i++)
            {
                AssetCharacter c = members[i];
                if (IsBoundSelf(c)) continue;
                drawn++;
                bool on = roomNewPick.Contains(c);
                Rect r = new Rect(px, ly, pw, rowH - 6f);
                ApFill(r, 10f, on ? WxAcc : WxFloat);
                DrawAvatar(new Rect(r.x + 8f, r.y + 3f, 32f, 32f), c);
                GUI.Label(new Rect(r.x + 50f, r.y + 4f, r.width - 90f, 20f), NameOf(c), on ? sOnAccent : sBody);
                GUI.Label(new Rect(r.x + 50f, r.y + 22f, r.width - 90f, 14f), on ? "已加入" : "点一下加入", on ? sOnAccent : rmMeta);
                if (GUI.Button(r, GUIContent.none, GUIStyle.none))
                {
                    if (on) roomNewPick.Remove(c);
                    else if (roomNewPick.Count < 9) roomNewPick.Add(c);
                }
                ly += rowH;
            }

            if (members.Count == 0)
                GUI.Label(new Rect(px + 8f, y + 20f, pw - 16f, 20f), "还没读到市民，进存档后等一下", rmMeta);

            if (!string.IsNullOrEmpty(roomNewErr))
                GUI.Label(new Rect(px, PanelRect.y + H - 64f, pw, 16f), roomNewErr, rmMeta);

            string btn = roomNewPick.Count == 0 ? "先选人" : ("建群 · 已选 " + roomNewPick.Count + " 人");
            GuiButton(new Rect(px, PanelRect.y + H - 50f, pw, 36f), btn, roomNewPick.Count > 0, RoomCreateCommit);
        }

        // ================= 会话列表里的一条群 =================

        // 会话列表每帧都要「最后一条消息」，直接读文件会一帧读十几个 JSON。
        // 用 长度|mtime 当签名缓存，内容没变就只 stat 不读。
        private class RoomPrev
        {
            public string sig = "";
            public string preview = "";
            public string time = "";
            public float at = 0f;
        }
        private readonly Dictionary<string, RoomPrev> roomPrevCache = new Dictionary<string, RoomPrev>();

        private float RoomPreview(GroupDef g, out string preview, out string time)
        {
            string p = Path.Combine(ChatDir, "g_" + g.id + ".json");
            string sig = "0";
            try
            {
                if (File.Exists(p))
                {
                    FileInfo fi = new FileInfo(p);
                    sig = fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
                }
            }
            catch { }

            RoomPrev c;
            if (roomPrevCache.TryGetValue(g.id, out c) && c.sig == sig)
            {
                preview = c.preview;
                time = c.time;
                return c.at;
            }

            c = new RoomPrev();
            c.sig = sig;
            c.preview = "还没有人说话";
            if (sig != "0")
            {
                try
                {
                    JObject o = JObject.Parse(File.ReadAllText(p, Encoding.UTF8));
                    JArray arr = o["lines"] as JArray;
                    if (arr != null && arr.Count > 0)
                    {
                        JToken last = arr[arr.Count - 1];
                        string who = (last["who"] == null) ? "" : (string)last["who"];
                        string tx = (last["text"] == null) ? "" : (string)last["text"];
                        bool mine = HasBoundSelf
                            ? (!string.IsNullOrEmpty(who) && (
                                (!string.IsNullOrEmpty(meBoundName) && string.Equals(who.Trim(), meBoundName.Trim(), StringComparison.OrdinalIgnoreCase))
                                || (!string.IsNullOrEmpty(meBoundNick) && string.Equals(who.Trim(), meBoundNick.Trim(), StringComparison.OrdinalIgnoreCase))))
                            : ((last["mine"] != null) && (bool)last["mine"]);
                        c.preview = (mine ? "我：" : (string.IsNullOrEmpty(who) ? "" : who + "：")) + ChatMessagePreviewText(tx);
                        long at = 0;
                        try { at = (last["at"] == null) ? 0L : (long)last["at"]; } catch { }
                        c.at = at;
                        c.time = RoomTimeLabel(at);
                    }
                }
                catch { c.preview = "记录读取失败"; }
            }
            roomPrevCache[g.id] = c;
            preview = c.preview;
            time = c.time;
            return c.at;
        }

        // ================= 群聊列表（page 24） =================
        // 发现页 / 我的 → 群聊：以前直接跳 page 6，用上次的 gcPick 猜一个群。
        // 重启后 roomId 是空的，进去只剩一句「这个群不见了」。
        // 现在先进列表，行样式跟微信会话列表同一套（头像 / 群名 / 最后一条 / 时间 / 未读）。
        private Vector2 roomListScroll = Vector2.zero;

        private void DrawRoomList(float top)
        {
            RoomStyle();
            BuildWxSkin();
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;

            WxBackBtn(new Rect(px, top, 26f, 26f));
            if (GUI.Button(new Rect(px - 7f, top - 7f, 44f, 44f), GUIContent.none, GUIStyle.none)) page = 14;

            GroupsEnsure();
            List<GroupDef> show = new List<GroupDef>();
            List<float> times = new List<float>();
            for (int i = 0; i < rooms.Count; i++)
            {
                if (!GroupAliveInSave(rooms[i]) || !GroupVisibleToCurrentSelf(rooms[i])) continue;
                string pv0, tm0;
                float at = RoomPreview(rooms[i], out pv0, out tm0);
                show.Add(rooms[i]);
                times.Add(at);
            }
            for (int i = 0; i < show.Count; i++)
                for (int k = i + 1; k < show.Count; k++)
                    if (times[k] > times[i])
                    {
                        GroupDef tg = show[i]; show[i] = show[k]; show[k] = tg;
                        float tf = times[i]; times[i] = times[k]; times[k] = tf;
                    }

            GUI.Label(new Rect(px + 36f, top + 1f, pw - 112f, 20f), "群聊", rmTitle);
            GUI.Label(new Rect(px + 36f, top + 21f, pw - 112f, 14f),
                      show.Count > 0 ? (show.Count + " 个群 · 点进去接着聊") : "还没有群", rmMeta);

            // 右上角 +：发起群聊
            Rect plus = new Rect(px + pw - 28f, top + 2f, 24f, 24f);
            IcDraw(new Rect(plus.x + 3f, plus.y + 3f, 18f, 18f), "plus", WxInk);
            if (GUI.Button(new Rect(plus.x - 8f, plus.y - 8f, 40f, 40f), GUIContent.none, GUIStyle.none))
                OpenRoomNew();

            if (show.Count == 0)
            {
                GUI.Label(new Rect(px, top + 78f, pw, 24f), "还没有群聊", rmEmpty);
                GUI.Label(new Rect(px, top + 104f, pw, 18f), "点右上角 + 选几个人，建好就一直留在微信里", rmMeta);
                return;
            }

            float listY = top + 44f;
            float listH = PanelRect.y + H - listY - 20f;
            Rect view = new Rect(px - 4f, listY, pw + 8f, listH);
            float contentH = show.Count * WX_ROW + 8f;
            roomListScroll = DragScroll("roomList", view, roomListScroll, contentH);
            roomListScroll = GUI.BeginScrollView(view, roomListScroll,
                new Rect(0f, 0f, view.width - 6f, Mathf.Max(contentH, listH)),
                false, false, GUIStyle.none, GUIStyle.none);
            float y = 4f;
            for (int i = 0; i < show.Count; i++)
            {
                GroupDef g = show[i];
                Rect rg = new Rect(0f, y, view.width - 6f, WX_ROW);
                WxRowBg(rg, 72f);
                DrawRoomAvatar(new Rect(rg.x + 12f, rg.y + 10f, 48f, 48f), g);
                string pv, tm;
                RoomPreview(g, out pv, out tm);
                GUI.Label(new Rect(rg.x + 72f, rg.y + 11f, rg.width - 160f, 22f), g.name, wxCellTx);
                GUI.Label(new Rect(rg.x + 72f, rg.y + 35f, rg.width - 84f, 18f), pv, wxSubTx);
                if (tm.Length > 0)
                    GUI.Label(new Rect(rg.x + rg.width - 84f, rg.y + 12f, 72f, 16f), tm, wxTimeTx);
                int gun = WxUnreadByKey("g_" + g.id);
                if (gun > 0) WxBadge(new Rect(rg.x + rg.width - 30f, rg.y + 40f, 18f, 18f), gun);
                if (GUI.Button(rg, GUIContent.none, GUIStyle.none)) RoomOpen(g.id);
                y += WX_ROW;
            }
            GUI.EndScrollView();
        }

        private void DrawRoomAvatar(Rect r, GroupDef g)
        {
            ApFill(r, 8f, WxFloat);
            int n = Mathf.Min(g.members.Count, 4);
            if (n == 0)
            {
                IcDraw(new Rect(r.x + r.width * 0.25f, r.y + r.height * 0.25f, r.width * 0.5f, r.height * 0.5f),
                       "messages-square", WxSub);
                return;
            }
            float half = r.width * 0.5f - 3f;
            for (int i = 0; i < n; i++)
            {
                AssetCharacter c = RoomCharOf(g.members[i]);
                float x = r.x + (i % 2) * (half + 2f) + 2f;
                float y = r.y + (i / 2) * (half + 2f) + 2f;
                Rect cell = new Rect(x, y, half, half);
                if (c != null) DrawAvatar(cell, c);
                else ApFill(cell, 4f, WxCard);
            }
        }
    }
}
