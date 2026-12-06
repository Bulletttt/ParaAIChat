// MemoryPage.cs —— 「记忆」页：这个角色记得什么，能看、能删
// 设计上必须可看可删：模型记错了（把她记成别人、日期搞错）没法纠就白搭。

using System;
using System.Collections.Generic;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        private int memFrom = 2;          // 从哪进来的（聊天页 / AI 设置页）
        private int memTab = 0;           // 0 概括 1 事实 2 事件 3 共享
        private Vector2 memScroll = Vector2.zero;
        private GUIStyle memTx, memMeta, memEmpty;

        // 手动编辑 / 新增记忆词条子视图（支持概括、事实、事件、共享全部手动改写）
        private bool memEditOpen = false;
        private int memEditKind = 0;      // -1=概括 / 0=事实 / 1=事件 / 2=共享
        private int memEditIdx = -1;      // >=0 编辑旧条 / -1 新增
        private string memEditText = "";
        private string memEditMood = "";
        private int memEditImpIdx = 0;    // 0=普通(3) / 1=较重要(5) / 2=很重要(8)

        private void OpenMemoryPage()
        {
            if (chatWith != null) MemLoad(MemScopeKeyOf(chatWith), true);
            memTab = 1;
            memEditOpen = false;
            memScroll = Vector2.zero;
            page = 16;
        }

        private void OpenMemEditor(int kind, int idx, string text, string mood, int imp)
        {
            memEditOpen = true;
            memEditKind = kind;
            memEditIdx = idx;
            memEditText = text ?? "";
            memEditMood = mood ?? "";
            memEditImpIdx = (imp >= 7) ? 2 : (imp >= 5 ? 1 : 0);
        }

        private void DrawMemEditorPage(float top)
        {
            ApBg();
            BuildAppUi();
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;

            string kindName = (memEditKind == -1) ? "长期概括"
                : (memEditKind == 0 ? "事实记忆" : (memEditKind == 2 ? "全员共享记忆" : "事件记忆"));
            string title = (memEditIdx < 0 && memEditKind != -1) ? ("新增" + kindName) : ("编辑" + kindName);
            ApBack(top + 6f, title, "手动修改 AI 记歪或漏记的内容", delegate { memEditOpen = false; });

            float y = top + 64f;
            GUI.Label(new Rect(px, y, pw, 18f), "记忆内容", apGroup);
            y += 22f;

            float taH = (memEditKind == -1) ? 260f : 186f;
            ApCard(new Rect(px, y, pw, taH));
            Rect taBg = new Rect(px + 10f, y + 10f, pw - 20f, taH - 20f);
            ApField(taBg, 10f, false);
            GUIStyle taSt = St(13, WxInk, TextAnchor.UpperLeft, false);
            taSt.wordWrap = true;
            memEditText = GUI.TextArea(new Rect(taBg.x + 8f, taBg.y + 8f, taBg.width - 16f, taBg.height - 16f),
                memEditText ?? "", 1000, taSt);
            y += taH + 12f;

            if (memEditKind >= 0)
            {
                GUI.Label(new Rect(px, y, pw, 18f), "重要程度", apGroup);
                y += 22f;
                ApSeg(new Rect(px, y, pw, 28f), new string[] { "普通", "较重要", "很重要" },
                    memEditImpIdx, delegate (int v) { memEditImpIdx = v; });
                y += 38f;

                if (memEditKind == 1)
                {
                    GUI.Label(new Rect(px, y, pw, 18f), "情绪标签（可选，如 开心 / 郁闷 / 吃醋）", apGroup);
                    y += 22f;
                    Rect mBg = new Rect(px, y, pw, 36f);
                    ApField(mBg, 10f, false);
                    memEditMood = GUI.TextField(new Rect(mBg.x + 12f, mBg.y + 7f, mBg.width - 24f, 22f),
                        memEditMood ?? "", 16, apInput);
                    y += 46f;
                }
            }

            float hw = (pw - 8f) * 0.5f;
            ApButton(new Rect(px, y, hw, 40f), "取消", delegate { memEditOpen = false; }, false);
            ApButton(new Rect(px + hw + 8f, y, hw, 40f), "保存修改", delegate
            {
                if (memEditKind == -1)
                {
                    MemUpdateSummary(memEditText);
                }
                else
                {
                    int impVal = (memEditImpIdx == 2) ? 8 : (memEditImpIdx == 1 ? 5 : 3);
                    MemUpsertItem(memEditKind, memEditIdx, memEditText, memEditMood, impVal);
                }
                memEditOpen = false;
            }, true);
        }

        private void DrawMemoryPage(float top)
        {
            if (memEditOpen)
            {
                DrawMemEditorPage(top);
                return;
            }
            ApBg();
            BuildAppUi();
            if (memTx == null)
            {
                memTx = St(13, WxInk, TextAnchor.UpperLeft, true);
                memMeta = St(11, WxSub, TextAnchor.MiddleLeft, false);
                memEmpty = St(13, WxSub, TextAnchor.MiddleCenter, false);
            }

            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            float y = top + 6f;

            string who = (chatWith == null) ? "还没有对象" : NameOf(chatWith);
            ApBack(y, "记忆 · " + who,
                   memFacts.Count + " 条事实 · " + memEpisodes.Count + " 段对话"
                   + (memWorking ? " · 正在整理…" : ""),
                   delegate { page = memFrom; });
            y += 56f;

            if (chatWith == null)
            {
                ApEmpty(new Rect(px, y + 20f, pw, 220f), "book-user", "还没有聊天对象",
                        "先去微信找个人聊两句，ta 才会开始记事");
                return;
            }

            // 关系：三条细进度，直观看出"处久了会不一样"
            ApCard(new Rect(px, y, pw, 86f));
            MemRelBar(px, y + 8f, pw, "好感", memFavor);
            MemRelBar(px, y + 34f, pw, "信任", memTrust);
            MemRelBar(px, y + 60f, pw, "熟悉", memFamiliar);
            y += 94f;

            ApSeg(new Rect(px, y, pw, 28f), new string[] { "概括", "事实", "事件", "共享" },
                  memTab, delegate (int i) { memTab = i; memScroll = Vector2.zero; });
            y += 36f;

            float listH = H - (y - PanelRect.y) - 54f;
            if (listH < 100f) listH = 100f;

            if (memTab == 0)
            {
                Rect box = new Rect(px, y, pw, listH);
                ApCard(box);
                Rect editSumR = new Rect(box.xMax - 64f, box.y + 10f, 52f, 24f);
                ApFill(editSumR, 12f, new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.14f));
                GUI.Label(editSumR, "编辑", St(10, WxAcc, TextAnchor.MiddleCenter, true));
                if (GUI.Button(editSumR, GUIContent.none, GUIStyle.none))
                    OpenMemEditor(-1, 0, memSummary, "", 5);

                if (string.IsNullOrEmpty(memSummary))
                {
                    GUI.Label(new Rect(box.x + 16f, box.y + 42f, box.width - 32f, 44f),
                              "还没攒够。聊满 8 轮会自动把更早的事压成一段，也可以点右上角「编辑」手动写。", memEmpty);
                }
                else
                {
                    GUI.Label(new Rect(box.x + 16f, box.y + 12f, box.width - 90f, 20f),
                              "更早的事，压成一段（点右上角可手动改）", apSub);
                    GUI.Label(new Rect(box.x + 16f, box.y + 40f, box.width - 32f, box.height - 52f),
                              memSummary, memTx);
                }
            }
            else
            {
                List<MemItem> list;
                if (memTab == 1) list = memFacts;
                else if (memTab == 3) list = memShared;
                else list = memEpisodes;

                if (list.Count == 0)
                {
                    Rect box = new Rect(px, y, pw, listH);
                    ApCard(box);
                    string tip = (memTab == 1) ? "还没记住具体的事，多聊几轮就有了"
                               : (memTab == 3) ? "还没有所有人都知道的事"
                               : "还没有对话记录";
                    GUI.Label(new Rect(box.x + 16f, box.y + 30f, box.width - 32f, 40f), tip, memEmpty);
                }
                else
                {
                    Rect view = new Rect(px, y, pw, listH);
                    const float rowH = 64f;
                    float contentH = list.Count * rowH + 6f;
                    memScroll = DragScroll("memlist", view, memScroll, contentH);
                    memScroll = GUI.BeginScrollView(view, memScroll,
                        new Rect(0, 0, pw - 10f, contentH), false, false, GUIStyle.none, GUIStyle.none);

                    // 新的在上：事实和事件都是最近说的先看到
                    int n = list.Count;
                    for (int k = 0; k < n; k++)
                    {
                        int i = n - 1 - k;
                        MemItem it = list[i];
                        Rect row = new Rect(0, 3f + k * rowH, pw - 10f, rowH - 6f);
                        ApFill(row, 10f, WxFloat);
                        int kind = (memTab == 1) ? 0 : (memTab == 3) ? 2 : 1;
                        int idx = i;

                        GUI.Label(new Rect(row.x + 12f, row.y + 6f, row.width - 78f, 38f),
                                  it.text, memTx);
                        string meta = MemTime(it.at);
                        if (!string.IsNullOrEmpty(it.mood)) meta += " · " + it.mood;
                        if (it.imp >= 7) meta += " · 重要";
                        GUI.Label(new Rect(row.x + 12f, row.y + 42f, row.width - 78f, 14f),
                                  meta, memMeta);

                        // 点卡片正文或铅笔图标均可直接进入完整编辑页
                        Rect ed = new Rect(row.x + row.width - 64f, row.y + (row.height - 22f) * 0.5f, 22f, 22f);
                        GUI.color = WxGap;
                        GUI.DrawTexture(ed, apDot);
                        GUI.color = Color.white;
                        IcDraw(new Rect(ed.x + 5f, ed.y + 5f, 12f, 12f), "pencil", WxAcc);
                        if (GUI.Button(new Rect(row.x, row.y, row.width - 40f, row.height), GUIContent.none, GUIStyle.none))
                            OpenMemEditor(kind, idx, it.text, it.mood, it.imp);

                        Rect del = new Rect(row.x + row.width - 34f, row.y + (row.height - 22f) * 0.5f, 22f, 22f);
                        GUI.color = WxGap;
                        GUI.DrawTexture(del, apDot);
                        GUI.color = Color.white;
                        IcDraw(new Rect(del.x + 5f, del.y + 5f, 12f, 12f), "x", WxSub);
                        if (GUI.Button(new Rect(del.x - 6f, del.y - 6f, 34f, 34f),
                                       GUIContent.none, GUIStyle.none))
                            MemDeleteAt(kind, idx);
                    }
                    GUI.EndScrollView();
                }
            }

            if (memTab >= 1)
            {
                float hw = (pw - 8f) * 0.5f;
                int addKind = (memTab == 1) ? 0 : (memTab == 3 ? 2 : 1);
                ApButton(new Rect(px, PanelRect.y + H - 44f, hw, 34f), "+ 新增记忆",
                         delegate { OpenMemEditor(addKind, -1, "", "", 4); }, true);
                ApButton(new Rect(px + hw + 8f, PanelRect.y + H - 44f, hw, 34f), "清空角色记忆",
                         delegate { MemClearAll(); }, false);
            }
            else
            {
                ApButton(new Rect(px, PanelRect.y + H - 44f, pw, 34f), "清空这个角色的记忆",
                         delegate { MemClearAll(); }, false);
            }
        }

        private void MemRelBar(float x, float y, float w, string label, float v)
        {
            GUI.Label(new Rect(x + 16f, y, 44f, 18f), label, apSub);
            Rect tr = new Rect(x + 66f, y + 8f, w - 122f, 4f);
            GUI.color = WxLine;
            GUI.DrawTexture(tr, Texture2D.whiteTexture);
            GUI.color = WxAcc;
            GUI.DrawTexture(new Rect(tr.x, tr.y, tr.width * Mathf.Clamp01(v), 4f), Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(new Rect(x + w - 52f, y, 40f, 18f), Mathf.RoundToInt(v * 100f) + "%", apRight);
        }
    }
}
