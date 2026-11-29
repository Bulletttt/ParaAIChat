// RoomInfo.cs —— 群聊信息（群聊页右上角「⋯」）与群记忆
//
// 以前右上角是「通讯录图标 + 3 人」的胶囊，点开是底部弹的一块面板：
// 改名、成员、清空、解散全挤在一起；那个胶囊看起来像标签，点得开也猜不到内容。
// 现在照微信来：右上角三个点 → 整页「聊天信息」——
//   成员九宫格（管理态才出「−」）、群聊名称、群公告、群记忆、让他们聊几句、清空、解散。
// 群记忆单独一页，和私聊「记忆」页同一套看法：可看、可删、可重算主线。

using System;
using System.Collections.Generic;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        // ---------- 聊天信息页状态 ----------
        private string riNameBuf = "";
        private string riPromptBuf = "";      // 群设定（注入提示词）
        private bool riSysOpen = false;        // 展开看完整的系统提示词
        private Vector2 riSysScroll = Vector2.zero;
        private string riTopicBuf = "";
        private string riErr = "";
        private bool riEditMembers = false;
        private bool riAddOpen = false;
        private bool riClearArmed = false;
        private bool riKillArmed = false;
        private Vector2 riScroll = Vector2.zero;

        // ---------- 群记忆页状态 ----------
        private int gmTab = 0;                  // 0 主线 1 事实 2 段落
        private Vector2 gmScroll = Vector2.zero;

        private GUIStyle riTx, riCenter, riCenterInk, riDangerTx, riSmall, riDeadTx, riAvatarTx, riBtnWhite;
        private bool riStyled = false;
        private bool riDark = false;

        private Color RiDanger
        {
            get
            {
                return darkMode ? new Color(1f, 0.42f, 0.38f, 1f)
                                : new Color(0.831f, 0.196f, 0.176f, 1f);
            }
        }

        private void RiStyle()
        {
            if (riStyled && riDark == darkMode) return;
            riStyled = true;
            riDark = darkMode;
            riTx = St(13, WxInk, TextAnchor.UpperLeft, true);
            riSmall = St(11, WxSub, TextAnchor.MiddleLeft, false);
            riCenter = St(11, WxSub, TextAnchor.MiddleCenter, false);
            riCenterInk = St(11, WxInk, TextAnchor.MiddleCenter, false);
            riDangerTx = St(13, RiDanger, TextAnchor.MiddleCenter, false);
            riDeadTx = St(13, WxSub, TextAnchor.UpperLeft, true);
            riAvatarTx = St(18, WxSub, TextAnchor.MiddleCenter, false);
            riBtnWhite = St(13, Color.white, TextAnchor.MiddleCenter, false);
        }

        // 三个点：用圆形贴图手绘，不依赖图标资源，深浅色都跟主题走
        private void RoomMoreDots(Rect r, Color c)
        {
            float d = 5.4f, gap = 4.8f;
            float total = d * 3f + gap * 2f;
            float x0 = r.x + (r.width - total) * 0.5f;
            float y0 = r.y + (r.height - d) * 0.5f;
            Texture2D t = ApRound(d, d, d * 0.5f);
            if (t == null) return;
            Color old = GUI.color;
            GUI.color = new Color(c.r, c.g, c.b, c.a * old.a);
            for (int i = 0; i < 3; i++)
                GUI.DrawTexture(new Rect(x0 + i * (d + gap), y0, d, d), t);
            GUI.color = old;
        }

        // ================= 打开 =================

        private void OpenRoomInfo(string id)
        {
            GroupDef g = GroupFind(id);
            if (g == null) return;
            roomId = id;
            riNameBuf = g.name;
            riTopicBuf = string.IsNullOrEmpty(g.topic) ? "" : g.topic;
            riPromptBuf = string.IsNullOrEmpty(g.prompt) ? "" : g.prompt;
            riErr = "";
            riEditMembers = false;
            riAddOpen = false;
            riClearArmed = false;
            riKillArmed = false;
            riScroll = Vector2.zero;
            LoadGroupChat();      // 公告和聊天记录里的 topic 是同一份
            if (riTopicBuf.Length == 0 && !string.IsNullOrEmpty(gcTopic)) riTopicBuf = gcTopic;
            GcMemoLoad();
            page = 20;
        }

        private void OpenRoomMemo()
        {
            if (string.IsNullOrEmpty(roomId)) { page = 14; return; }
            GcMemoLoad();
            gmTab = 1;
            gmScroll = Vector2.zero;
            page = 21;
        }

        // 群名 / 公告是就地编辑的：离开这一页（返回键、ESC）时才落盘。
        // 不每帧写盘，也不会因为忘了按某个「保存」而丢掉。
        private void RiCommit()
        {
            GroupDef g = GroupFind(roomId);
            if (g == null) return;
            bool dirty = false;
            string nm = (riNameBuf == null) ? "" : riNameBuf.Trim();
            if (nm.Length > 0 && nm != g.name) { g.name = nm; dirty = true; }
            string tp = (riTopicBuf == null) ? "" : riTopicBuf.Trim();
            if (tp != (g.topic == null ? "" : g.topic)) { g.topic = tp; dirty = true; }
            string pr = (riPromptBuf == null) ? "" : riPromptBuf.Trim();
            if (pr != (g.prompt == null ? "" : g.prompt)) { g.prompt = pr; dirty = true; }
            if (tp != (gcTopic == null ? "" : gcTopic)) { gcTopic = tp; SaveGroupChat(); }
            if (dirty) { GroupsSave(); DiagOk("群聊", "群信息已保存：" + g.name); }
        }

        private void RiResyncPick(GroupDef g)
        {
            roomCharCache.Clear();
            gcPick.Clear();
            for (int i = 0; i < g.members.Count; i++)
            {
                AssetCharacter c = RoomCharOf(g.members[i]);
                if (c != null) gcPick.Add(c);
            }
        }

        private bool RiInRoom(GroupDef g, string nm)
        {
            for (int i = 0; i < g.members.Count; i++)
                if (string.Equals(g.members[i], nm, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // ================= 聊天信息（page 20） =================

        private void DrawRoomInfo(float top)
        {
            RoomStyle();
            BuildAppUi();
            RiStyle();

            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            GroupDef g = GroupFind(roomId);
            if (g == null) { page = 14; return; }

            ApBack(top + 6f, "聊天信息",
                   g.members.Count + " 位成员 · " + RoomOnlineCount(g) + " 位在当前存档",
                   delegate { RiCommit(); page = 6; });

            float viewTop = top + 56f;
            float viewH = H - (viewTop - PanelRect.y) - 8f;
            if (viewH < 120f) viewH = 120f;
            Rect view = new Rect(px, viewTop, pw, viewH);
            float cw = pw - 8f;

            // 候选成员（不在群里的当前存档市民）
            List<AssetCharacter> cand = new List<AssetCharacter>();
            if (riAddOpen)
            {
                for (int i = 0; i < members.Count; i++)
                {
                    if (IsBoundSelf(members[i])) continue;
                    string nm = NameOf(members[i]);
                    if (!RiInRoom(g, nm)) cand.Add(members[i]);
                }
            }

            int cells = g.members.Count + 1;                 // +1 给「＋」
            int rows = Mathf.Max(1, (cells + 3) / 4);
            const float cellH = 76f;
            // 每加一个区块都要同步这里的高度，不然滚动区会压住底部内容。
            // 节奏：分组标题 26 / 卡片间 14 / 卡片高 68~160，说明最小 12px。
            float contentH = 22f + 12f + rows * cellH + 6f + 18f;   // 成员
            contentH += 26f + 68f + 14f;                              // 群资料标题 + 群名
            contentH += 68f + 14f;                                    // 群公告
            contentH += 180f + 18f;                                   // 群设定
            contentH += 26f + 96f + 14f + 96f + 14f + 58f + 14f;     // 发言规则（两卡 + 提示词行）
            contentH += 26f + 58f + 10f;                              // 记忆
            contentH += 44f + 10f + 34f + 16f;                       // 按钮 + 次要按钮
            if (riAddOpen) contentH += 22f + Mathf.Max(1, cand.Count) * 42f + 6f;
            if (riSysOpen) contentH += 230f;

            riScroll = DragScroll("roominfo", view, riScroll, contentH);
            riScroll = GUI.BeginScrollView(view, riScroll, new Rect(0f, 0f, cw, contentH),
                                           false, false, GUIStyle.none, GUIStyle.none);

            float y = 2f;

            // ---- 成员 ----
            GUI.Label(new Rect(0f, y, 120f, 18f), "成员", apGroup);
            // 「管理」原来是 11 号灰字贴在右边，看不出能点 → 做成小胶囊
            Rect mgr = new Rect(cw - 60f, y - 4f, 60f, 24f);
            // 底色用浮动卡片的色（比页面背景亮一档），才像一颗按钮；WxCard 就是背景色，等于没有底
            ApFill(mgr, 12f, riEditMembers ? WxAcc : WxFloat);
            GUI.Label(mgr, riEditMembers ? "完成" : "管理",
                      riEditMembers ? riBtnWhite : riCenterInk);
            if (GUI.Button(new Rect(mgr.x - 8f, mgr.y - 6f, mgr.width + 14f, 36f), GUIContent.none, GUIStyle.none))
            {
                riEditMembers = !riEditMembers;
                riAddOpen = false;
            }
            y += 22f;

            float cardH = 12f + rows * cellH + 6f;
            ApCard(new Rect(0f, y, cw, cardH));
            float cellW = cw / 4f;
            int idx = 0;
            for (int i = 0; i < g.members.Count; i++, idx++)
            {
                int col = idx % 4, row = idx / 4;
                Rect cell = new Rect(col * cellW, y + 12f + row * cellH, cellW, cellH);
                string nm = g.members[i];
                AssetCharacter c = RoomCharOf(nm);
                float av = 48f;
                Rect avR = new Rect(cell.x + (cellW - av) * 0.5f, cell.y + 2f, av, av);
                if (c != null) DrawAvatar(avR, c);
                else
                {
                    ApFill(avR, 14f, WxCard);
                    GUI.Label(avR, string.IsNullOrEmpty(nm) ? "?" : nm.Substring(0, 1), riAvatarTx);
                }
                GUI.Label(new Rect(cell.x, cell.y + 54f, cellW, 14f), nm,
                          c != null ? riCenterInk : riCenter);
                if (riEditMembers)
                {
                    Rect del = new Rect(avR.x - 3f, avR.y - 3f, 20f, 20f);
                    Color oc = GUI.color;
                    GUI.color = new Color(0f, 0f, 0f, 0.45f);
                    GUI.DrawTexture(del, apDot);
                    GUI.color = oc;
                    IcDraw(new Rect(del.x + 5f, del.y + 5f, 10f, 10f), "x", Color.white);
                    int k = i;
                    if (GUI.Button(new Rect(del.x - 2f, del.y - 2f, 24f, 24f), GUIContent.none, GUIStyle.none))
                    {
                        string gone = g.members[k];
                        g.members.RemoveAt(k);
                        GroupsSave();
                        RiResyncPick(g);
                        DiagOk("群聊", "已把 " + gone + " 移出群「" + g.name + "」，历史记录保留");
                        break;
                    }
                }
            }

            // 「＋」
            {
                int col = idx % 4, row = idx / 4;
                Rect cell = new Rect(col * cellW, y + 12f + row * cellH, cellW, cellH);
                Rect plus = new Rect(cell.x + (cellW - 48f) * 0.5f, cell.y + 2f, 48f, 48f);
                ApFill(plus, 14f, WxCard);
                IcDraw(new Rect(plus.x + 14f, plus.y + 14f, 20f, 20f), "plus", WxSub);
                GUI.Label(new Rect(cell.x, cell.y + 54f, cellW, 14f),
                          riAddOpen ? "收起" : "加人", riCenter);
                if (GUI.Button(new Rect(plus.x - 6f, plus.y - 6f, 60f, 74f), GUIContent.none, GUIStyle.none))
                    riAddOpen = !riAddOpen;
            }
            y += cardH + 10f;

            // ---- 加人 ----
            if (riAddOpen)
            {
                GUI.Label(new Rect(0f, y, cw, 18f), "当前存档里的市民", apGroup);
                y += 22f;
                if (cand.Count == 0)
                {
                    GUI.Label(new Rect(0f, y, cw, 30f), "都在群里了。换存档后新出现的市民会列在这里。", riSmall);
                    y += 42f;
                }
                else
                {
                    for (int i = 0; i < cand.Count; i++)
                    {
                        AssetCharacter c = cand[i];
                        string nm = NameOf(c);
                        Rect r = new Rect(0f, y, cw, 38f);
                        ApFill(r, 10f, WxFloat);
                        DrawAvatar(new Rect(r.x + 6f, r.y + 4f, 30f, 30f), c);
                        GUI.Label(new Rect(r.x + 44f, r.y + 9f, r.width - 110f, 20f), nm, apBody);
                        GUI.Label(new Rect(r.width - 62f, r.y + 9f, 52f, 20f), "加入", apRight);
                        if (GUI.Button(r, GUIContent.none, GUIStyle.none))
                        {
                            g.members.Add(nm);
                            GroupsSave();
                            RiResyncPick(g);
                            DiagOk("群聊", "已把 " + nm + " 加进群「" + g.name + "」");
                            break;
                        }
                        y += 42f;
                    }
                }
            }

            // ================= 群资料 =================
            ApFill(new Rect(0f, y + 3f, 3f, 14f), 1.5f, WxAcc);
            GUI.Label(new Rect(10f, y, 120f, 20f), "群资料",
                      St(13, WxSub, TextAnchor.MiddleLeft, false));
            y += 26f;

            // 标签在上、值在下：以前挤在一行 46px 里，字小又看不出层级
            ApCard(new Rect(0f, y, cw, 68f));
            GUI.Label(new Rect(16f, y + 9f, cw - 32f, 18f), "群聊名称",
                      MakeStyle(12, WxSub, FontStyle.Normal, TextClipping.Overflow));
            GUI.SetNextControlName("ri_name");
            riNameBuf = GUI.TextField(new Rect(16f, y + 30f, cw - 32f, 28f),
                                      riNameBuf == null ? "" : riNameBuf, 24, apInput);
            y += 68f + 14f;

            ApCard(new Rect(0f, y, cw, 68f));
            GUI.Label(new Rect(16f, y + 9f, cw - 32f, 18f), "群公告",
                      MakeStyle(12, WxSub, FontStyle.Normal, TextClipping.Overflow));
            GUI.SetNextControlName("ri_topic");
            riTopicBuf = GUI.TextField(new Rect(16f, y + 30f, cw - 32f, 28f),
                                       riTopicBuf == null ? "" : riTopicBuf, 40, apInput);
            if (string.IsNullOrEmpty(riTopicBuf))
                GUI.Label(new Rect(20f, y + 30f, cw - 40f, 28f), "写点什么，群里的人都会看到",
                          St(13, WxSub, TextAnchor.MiddleLeft, false));
            y += 68f + 14f;

            // ---- 群设定 ----
            float promptH = 104f;
            ApCard(new Rect(0f, y, cw, promptH + 76f));
            GUI.Label(new Rect(16f, y + 10f, cw - 32f, 20f), "群设定",
                      St(15, WxInk, TextAnchor.MiddleLeft, false));
            GUI.Label(new Rect(16f, y + 30f, cw - 32f, 18f), "写进群聊的系统提示词",
                      MakeStyle(12, WxSub, FontStyle.Normal, TextClipping.Overflow));
            Rect ta = new Rect(14f, y + 50f, cw - 28f, promptH);
            ApFill(ta, 10f, darkMode ? C(0.215f, 0.231f, 0.267f) : C(0.945f, 0.949f, 0.957f));
            GUI.SetNextControlName("ri_prompt");
            riPromptBuf = GUI.TextArea(new Rect(ta.x + 8f, ta.y + 6f, ta.width - 16f, ta.height - 12f),
                                       riPromptBuf == null ? "" : riPromptBuf, 600,
                                       MakeStyle(13, WxInk, FontStyle.Normal, TextClipping.Clip));
            if (string.IsNullOrEmpty(riPromptBuf))
                GUI.Label(new Rect(ta.x + 12f, ta.y + 8f, ta.width - 24f, 20f), "留空就不注入",
                          MakeStyle(12, WxSub, FontStyle.Normal, TextClipping.Overflow));
            GUI.Label(new Rect(16f, y + 50f + promptH + 6f, cw - 32f, 16f),
                      (riPromptBuf == null ? 0 : riPromptBuf.Length) + " / 600 字 · 离开这页时自动保存",
                      MakeStyle(12, WxSub, FontStyle.Normal, TextClipping.Overflow));
            y += promptH + 76f + 18f;

            // ================= 发言规则 =================
            ApFill(new Rect(0f, y + 3f, 3f, 14f), 1.5f, WxAcc);
            GUI.Label(new Rect(10f, y, 120f, 20f), "发言规则",
                      St(13, WxSub, TextAnchor.MiddleLeft, false));
            y += 26f;

            GroupDef gg = GroupFind(roomId);
            int curMode = (gg == null) ? 0 : gg.mode;
            ApCard(new Rect(0f, y, cw, 96f));
            GUI.Label(new Rect(16f, y + 10f, cw - 32f, 20f), "谁说话",
                      St(15, WxInk, TextAnchor.MiddleLeft, false));
            float segW = (cw - 32f - 8f) / 3f;
            string[] names2 = { "自然", "轮流", "手动" };
            for (int i = 0; i < 3; i++)
            {
                Rect sr = new Rect(16f + i * (segW + 4f), y + 38f, segW, 36f);
                bool on = (curMode == i);
                ApFill(sr, 9f, on ? WxAcc : (darkMode ? C(0.235f, 0.251f, 0.290f) : C(0.925f, 0.929f, 0.937f)));
                GUI.Label(sr, names2[i], St(13, on ? Color.white : WxInk, TextAnchor.MiddleCenter, false));
                if (GUI.Button(sr, GUIContent.none, GUIStyle.none) && gg != null)
                {
                    gg.mode = i; GroupsSave(); DiagOk("群聊", "发言策略：" + names2[i]);
                }
            }
            GUI.Label(new Rect(16f, y + 78f, cw - 32f, 16f),
                      curMode == 0 ? "按谁没说话、健谈度挑人" : curMode == 1 ? "按成员顺序一人一句" : "发完不自动回，点按钮才动",
                      MakeStyle(12, WxSub, FontStyle.Normal, TextClipping.Overflow));
            y += 96f + 14f;

            int cm = (gg == null) ? 0 : gg.cardMode;
            ApCard(new Rect(0f, y, cw, 96f));
            GUI.Label(new Rect(16f, y + 10f, cw - 32f, 20f), "人设",
                      St(15, WxInk, TextAnchor.MiddleLeft, false));
            float sw = (cw - 32f - 4f) / 2f;
            string[] cmNames = { "全员完整", "只给接话的人" };
            for (int i = 0; i < 2; i++)
            {
                Rect sr = new Rect(16f + i * (sw + 4f), y + 38f, sw, 36f);
                bool on = (cm == i);
                ApFill(sr, 9f, on ? WxAcc : (darkMode ? C(0.235f, 0.251f, 0.290f) : C(0.925f, 0.929f, 0.937f)));
                GUI.Label(sr, cmNames[i], St(13, on ? Color.white : WxInk, TextAnchor.MiddleCenter, false));
                if (GUI.Button(sr, GUIContent.none, GUIStyle.none) && gg != null)
                {
                    gg.cardMode = i; GroupsSave(); DiagOk("群聊", "人设注入：" + cmNames[i]);
                }
            }
            GUI.Label(new Rect(16f, y + 78f, cw - 32f, 16f),
                      cm == 0 ? "每个人的设定都给，人多时费 token" : "其余人只留一句话，省 token、不容易串味",
                      MakeStyle(12, WxSub, FontStyle.Normal, TextClipping.Overflow));
            y += 96f + 14f;

            // 提示词预览做成一枚独立的行，不再是一行挤在中间的小蓝字
            ApIconRow(new Rect(0f, y, cw, 58f), "pencil",
                      riSysOpen ? "收起提示词" : "看提示词", "现在真正注入了什么，点开能看",
                      delegate { riSysOpen = !riSysOpen; });
            y += 58f + 14f;
            if (riSysOpen)
            {
                GroupDef gNow = GroupFind(roomId);
                if (gNow != null)
                {
                    string kn = gNow.name, kt = gNow.topic, kp = gNow.prompt;
                    if (riNameBuf != null && riNameBuf.Trim().Length > 0) gNow.name = riNameBuf.Trim();
                    gNow.topic = (riTopicBuf == null) ? "" : riTopicBuf.Trim();
                    gNow.prompt = (riPromptBuf == null) ? "" : riPromptBuf.Trim();
                    string full = RoomSysPrompt(gNow);
                    gNow.name = kn; gNow.topic = kt; gNow.prompt = kp;

                    float ph = 220f;
                    ApFill(new Rect(0f, y, cw, ph), 10f, darkMode ? WxInput : WxFloat);
                    riSysScroll = GUI.BeginScrollView(new Rect(0f, y, cw, ph), riSysScroll,
                        new Rect(0f, 0f, cw - 16f, 40f + full.Length * 0.5f), false, false,
                        GUIStyle.none, GUIStyle.none);
                    GUI.Label(new Rect(12f, 10f, cw - 36f, 40f + full.Length * 0.5f), full,
                              MakeStyle(12, WxSub, FontStyle.Normal, TextClipping.Clip));
                    GUI.EndScrollView();
                    y += ph + 8f;
                }
            }

            // ================= 记忆 =================
            ApFill(new Rect(0f, y + 3f, 3f, 14f), 1.5f, WxAcc);
            GUI.Label(new Rect(10f, y, 120f, 20f), "记忆",
                      St(13, WxSub, TextAnchor.MiddleLeft, false));
            y += 26f;

            // ---- 群记忆 ----
            int segN = (gcMemo == null) ? 0 : gcMemo.segs.Count;
            int facN = (gcMemo == null) ? 0 : gcMemo.facts.Count;
            string memoSub = (segN + facN == 0)
                ? "还没有记忆，聊几轮会自动攒起来"
                : (segN + " 段对话 · " + facN + " 条事实，点开能看能删");
            ApIconRow(new Rect(0f, y, cw, 58f), "book-user", "群记忆", memoSub,
                      delegate { RiCommit(); OpenRoomMemo(); });
            y += 68f;

            // ---- 按钮 ----
            bool canTalk = gcPick.Count > 0 && !gcBusy;
            ApButton(new Rect(0f, y, cw, 38f),
                     gcBusy ? "他们正在聊…" : (gcPick.Count == 0 ? "群里没有当前存档的成员" : "让他们聊几句"),
                     delegate
                     {
                         if (!canTalk) return;
                         RiCommit();
                         roomToBottom = true;
                         StartGroupChat();
                         page = 6;
                     },
                     canTalk);
            y += 44f;

            // 重 roll：删掉刚生成的那一段，用同样的上文再写一次
            bool canReroll = !gcBusy && gcBatchStart >= 0 && gcBatchStart < gcLines.Count;
            ApButton(new Rect(0f, y, cw, 32f),
                     canReroll ? "重新生成上一段" : "重新生成上一段（重启后只能清空重来）",
                     delegate
                     {
                         if (!canReroll) return;
                         RiCommit();
                         gcLines.RemoveRange(gcBatchStart, gcLines.Count - gcBatchStart);
                         SaveGroupChat();
                         roomToBottom = true;
                         StartGroupChat();
                         page = 6;
                     },
                     canReroll);
            y += 38f;

            float hw = (cw - 8f) * 0.5f;
            RiMinorButton(new Rect(0f, y, hw, 32f),
                          riClearArmed ? "再点一次清空" : "清空聊天记录", RiDanger,
                          delegate
                          {
                              if (!riClearArmed) { riClearArmed = true; riKillArmed = false; return; }
                              riClearArmed = false;
                              RiCommit();
                              gcLines.Clear();
                              // 群公告（gcTopic）不动：它属于群信息，清记录不该连公告一起清
                              SaveGroupChat();
                              DiagOk("群聊", "已清空「" + g.name + "」的聊天记录，群档案未动");
                          });
            RiMinorButton(new Rect(hw + 8f, y, hw, 32f),
                          riKillArmed ? "再点一次解散" : "解散群", RiDanger,
                          delegate
                          {
                              if (!riKillArmed) { riKillArmed = true; riClearArmed = false; return; }
                              riKillArmed = false;
                              DiagOk("群聊", "已解散群「" + g.name + "」，聊天记录和群档案一起删除");
                              RoomDelete(roomId);
                          });
            y += 42f;

            if (!string.IsNullOrEmpty(riErr))
                GUI.Label(new Rect(0f, y, cw, 18f), riErr, riSmall);

            GUI.Label(new Rect(0f, y, cw, 44f),
                      "解散会删掉这个群的聊天记录和群记忆；成员的个人记忆不受影响。", apHint);

            GUI.EndScrollView();
        }

        private void RiMinorButton(Rect r, string text, Color c, Action act)
        {
            ApFill(r, 10f, WxFloat);
            Color old = GUI.color;
            GUI.color = new Color(c.r, c.g, c.b, old.a);
            GUI.Label(r, text, riBtnWhite);
            GUI.color = old;
            if (GUI.Button(r, GUIContent.none, GUIStyle.none) && act != null) act();
        }

        // ================= 群记忆（page 21） =================

        private void DrawRoomMemo(float top)
        {
            RoomStyle();
            BuildAppUi();
            RiStyle();

            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            GroupDef g = GroupFind(roomId);
            if (g == null) { page = 14; return; }
            GcMemoLoad();
            if (gcMemo == null) gcMemo = new GcMemo();

            int segN = gcMemo.segs.Count;
            int facN = gcMemo.facts.Count;
            int live = 0;
            for (int i = 0; i < gcMemo.facts.Count; i++) if (gcMemo.facts[i].active) live++;

            // 「重要 7」这种内部评分对人没意义，已去掉数字；
            // 副标题也只报「有几段对话、几条事实」，作废的才额外说明。
            string memSub = segN + " 段对话 · " + facN + " 条事实";
            if (live != facN) memSub += "（" + live + " 条还在用）";
            if (gcMemoBusy) memSub += " · 正在整理…";
            ApBack(top + 6f, "群记忆 · " + g.name, memSub, delegate { page = 20; });

            float y = top + 56f;

            // 说明压成一行：数字已经在标题下面了，再开一张大卡片纯占地方
            GUI.Label(new Rect(px + 2f, y, pw - 4f, 16f),
                      "原料只追加不覆盖；作废的留着但不喂给模型。删掉就真没了。", apHint);
            y += 24f;

            ApSeg(new Rect(px, y, pw, 28f), new string[] { "主线", "事实", "段落" },
                  gmTab, delegate (int i) { gmTab = i; gmScroll = Vector2.zero; });
            y += 36f;

            float listH = H - (y - PanelRect.y) - 56f;
            if (listH < 100f) listH = 100f;
            Rect view = new Rect(px, y, pw, listH);

            if (gmTab == 0)
            {
                // 卡片跟着字数长，别撑满整屏留一大片空 —— 空着的部分看着像没加载出来
                float innerW = view.width - 32f;
                bool hasSum = !string.IsNullOrEmpty(gcMemo.summary);
                float sumH = hasSum ? apArea.CalcHeight(new GUIContent(gcMemo.summary), innerW) : 40f;
                if (sumH < 20f) sumH = 20f;
                float cardH = 12f + 18f + 8f + sumH + 12f;
                if (cardH > view.height) cardH = view.height;
                ApCard(new Rect(view.x, view.y, view.width, cardH));

                GUI.Label(new Rect(view.x + 16f, view.y + 12f, innerW, 18f),
                          "群里聊过的事，压成一段", apSub);
                if (!hasSum)
                    GUI.Label(new Rect(view.x + 16f, view.y + 38f, innerW, 40f),
                              "还没有。群里聊过几轮、攒下段落之后就会有。", riSmall);
                else
                    GUI.Label(new Rect(view.x + 16f, view.y + 38f, innerW, sumH),
                              gcMemo.summary, apArea);
            }
            else
            {
                int n = (gmTab == 1) ? facN : segN;
                if (n == 0)
                {
                    ApCard(view);
                    GUI.Label(new Rect(view.x + 16f, view.y + 30f, view.width - 32f, 40f),
                              gmTab == 1 ? "还没记住具体的事，多聊几轮就有了" : "还没有段落",
                              apCenter);
                }
                else
                {
                    // 每条固定三段：上内边距 8 + 头部一行 16 + 间隙 3 + 正文 + 下内边距 9。
                    // 以前正文和「时间 · 重要」共用底部空间，正文一换行就被 meta 压住，
                    // 看起来像被下一条裁掉了。现在头部占独立一行，正文不再和别人抢位置。
                    float listW = pw - 10f;
                    float txW = listW - 56f;
                    float[] hs = new float[n];
                    float[] ths = new float[n];
                    float contentH = 4f;
                    for (int k = 0; k < n; k++)
                    {
                        int j = n - 1 - k;
                        string tx = (gmTab == 1) ? gcMemo.facts[j].text : gcMemo.segs[j].text;
                        float th = riTx.CalcHeight(new GUIContent(tx == null ? "" : tx), txW);
                        if (th < 18f) th = 18f;
                        ths[k] = th;
                        hs[k] = 8f + 16f + 3f + th + 9f;
                        contentH += hs[k] + 6f;
                    }

                    gmScroll = DragScroll("gmlist", view, gmScroll, contentH);
                    gmScroll = GUI.BeginScrollView(view, gmScroll,
                        new Rect(0f, 0f, listW, contentH), false, false, GUIStyle.none, GUIStyle.none);

                    float ry = 2f;
                    for (int k = 0; k < n; k++)
                    {
                        int i = n - 1 - k;    // 新的在上
                        string text, who, meta;
                        bool dead = false;
                        if (gmTab == 1)
                        {
                            GcFact f = gcMemo.facts[i];
                            text = f.text; who = f.who; dead = !f.active;
                            meta = MemTime(f.at) + (f.imp >= 7 ? " · 重要" : "");
                            if (dead) meta = "已作废 · " + meta;
                        }
                        else
                        {
                            GcSeg sg = gcMemo.segs[i];
                            text = sg.text; who = sg.who;
                            meta = MemTime(sg.at) + (sg.imp >= 7 ? " · 重要" : "");
                        }

                        Rect row = new Rect(0f, ry, listW, hs[k]);
                        ApFill(row, 12f, WxFloat);

                        // 头部：谁 · 多久以前 · 重要度。没有名字就只显示时间。
                        string head = (who == null) ? "" : who.Trim();
                        if (head.Length == 0) head = meta;
                        else if (!string.IsNullOrEmpty(meta)) head += " · " + meta;
                        GUI.Label(new Rect(row.x + 12f, row.y + 7f, txW, 16f), head, riSmall);

                        GUI.Label(new Rect(row.x + 12f, row.y + 27f, txW, ths[k]), text,
                                  dead ? riDeadTx : riTx);
                        ry += hs[k] + 6f;

                        Rect del = new Rect(row.x + row.width - 36f, row.y + 8f, 26f, 26f);
                        Color oc = GUI.color;
                        GUI.color = WxGap;
                        GUI.DrawTexture(del, apDot);
                        GUI.color = oc;
                        IcDraw(new Rect(del.x + 7f, del.y + 7f, 12f, 12f), "x", WxSub);
                        int idx = i;
                        if (GUI.Button(new Rect(del.x - 5f, del.y - 5f, 36f, 36f),
                                       GUIContent.none, GUIStyle.none))
                        {
                            if (gmTab == 1)
                            {
                                string gone = gcMemo.facts[idx].text;
                                gcMemo.facts.RemoveAt(idx);
                                GcMemoSave();
                                DiagOk("群聊记忆", "手动删掉一条事实：" + GcClip(gone, 20));
                            }
                            else
                            {
                                string gone = gcMemo.segs[idx].text;
                                gcMemo.segs.RemoveAt(idx);
                                GcRebuildSummary();
                                GcMemoSave();
                                DiagOk("群聊记忆", "手动删掉一段话，主线已重算：" + GcClip(gone, 20));
                            }
                            break;
                        }
                    }
                    GUI.EndScrollView();
                }
            }

            ApButton(new Rect(px, PanelRect.y + H - 46f, pw, 34f), "重算主线", delegate
            {
                GcRebuildSummary();
                GcMemoSave();
                DiagOk("群聊记忆", "主线已按当前原料重算（" + gcMemo.segs.Count + " 段）");
            }, false);
        }
    }
}
