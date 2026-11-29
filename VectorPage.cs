// VectorPage.cs —— 「向量记忆」设置页（page 22）
//
// 排版跟副 API 页一致：分组标题 + 卡片 + 底部固定「保存 / 测试」。
// 这里只放配置和状态，索引逻辑在 VectorApi.cs。

using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        private bool vecOnEdit = false, vecShowKey = false, vecTesting = false;
        private string vecUrlEdit = "", vecKeyEdit = "", vecModelEdit = "";
        private string vecTopKEdit = "4", vecMinEdit = "0.55";
        private string vecMsg = "";
        private float vecMsgUntil = 0f;
        private Vector2 vecScroll = Vector2.zero;
        private float vecContentH = 700f;
        private GUIStyle vecLink;

        private void OpenVecPage()
        {
            InitVec();
            vecOnEdit = VecOn;
            vecUrlEdit = VecUrl();
            vecKeyEdit = VecKey();
            vecModelEdit = VecModel();
            vecTopKEdit = ((cfgVecTopK == null) ? 4 : cfgVecTopK.Value).ToString();
            vecMinEdit = ((cfgVecMin == null) ? 0.52f : cfgVecMin.Value).ToString("F2");
            vecShowKey = false;
            vecTesting = false;
            vecMsg = "";
            vecScroll = Vector2.zero;
            page = 22;
        }

        private void VecSay(string s)
        {
            vecMsg = s;
            vecMsgUntil = Time.realtimeSinceStartup + 10f;
        }

        private void ApplyVecBuffers(bool save)
        {
            try
            {
                string oldUrl = VecUrl(), oldModel = VecModel();
                cfgVecOn.Value = vecOnEdit;
                cfgVecUrl.Value = string.IsNullOrEmpty(vecUrlEdit) ? VecDefUrl : vecUrlEdit.Trim();
                cfgVecKey.Value = (vecKeyEdit == null) ? "" : vecKeyEdit.Trim();
                cfgVecModel.Value = string.IsNullOrEmpty(vecModelEdit) ? VecDefModel : vecModelEdit.Trim();
                int k;
                if (!int.TryParse((vecTopKEdit == null) ? "" : vecTopKEdit.Trim(), out k)) k = 4;
                cfgVecTopK.Value = Mathf.Clamp(k, 1, 10);
                vecTopKEdit = cfgVecTopK.Value.ToString();
                float mn;
                if (!float.TryParse((vecMinEdit == null) ? "" : vecMinEdit.Trim(), out mn)) mn = 0.52f;
                cfgVecMin.Value = Mathf.Clamp(mn, 0f, 0.99f);
                vecMinEdit = cfgVecMin.Value.ToString("F2");

                // 换了模型 / 地址，旧向量就不同源了，整份作废重算
                if (save && (oldUrl != VecUrl() || oldModel != VecModel()))
                {
                    VecLoad();
                    vecItems.Clear();
                    vecDim = 0;
                    VecSave();
                }
                if (save) Config.Save();
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] vec apply: " + e.Message); }
        }

        private IEnumerator TestVecCo()
        {
            vecTesting = true;
            ApplyVecBuffers(false);
            VecSay("正在请求 " + ApiHostOf(vecUrlEdit) + " …");
            float t0 = Time.realtimeSinceStartup;
            List<string> one = new List<string>();
            one.Add("今天天气不错，适合出门走走");
            List<float[]> got = null;
            string err = null;
            yield return VecEmbedCo(one,
                delegate (List<float[]> v) { got = v; },
                delegate (string e) { err = e; });
            vecTesting = false;
            if (err != null) { VecSay("失败 · " + err); yield break; }
            int ms = Mathf.RoundToInt((Time.realtimeSinceStartup - t0) * 1000f);
            int dim = (got != null && got.Count > 0 && got[0] != null) ? got[0].Length : 0;
            VecSay("正常 · " + dim + " 维 · " + ms + "ms");
            DiagOk("向量", "接口正常 · " + dim + " 维 · " + ms + "ms");
        }

        private void DrawVecPage(float top)
        {
            InitVec();
            ApBg();
            BuildAppUi();
            ApiEnsureStyles();

            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            ApBack(top + 6f, "向量记忆", "把往事按语义检索出来", delegate { page = 15; });

            float viewTop = top + 62f;
            float viewH = H - (viewTop - PanelRect.y) - 10f;
            if (viewH < 120f) viewH = 120f;
            const float footH = 52f;
            Rect view = new Rect(px, viewTop, pw, Mathf.Max(80f, viewH - footH - 10f));
            float cw = pw - 8f;

            vecScroll = DragScroll("vecpage", view, vecScroll, vecContentH);
            vecScroll = GUI.BeginScrollView(view, vecScroll,
                new Rect(0f, 0f, cw, vecContentH), false, false, GUIStyle.none, GUIStyle.none);

            float ix = 14f, iw = cw - 28f;
            float y = 2f;

            // ---------- 开关 ----------
            GUI.Label(new Rect(0f, y, 160f, 18f), "开关", apGroup);
            y += 22f;

            ApCard(new Rect(0f, y, cw, 68f));
            GUI.Label(new Rect(ix, y + 12f, iw - 70f, 20f), "启用向量记忆", apBody);
            ApSwitch(new Rect(cw - 60f, y + 8f, 46f, 26f), vecOnEdit,
                  delegate (bool v) { vecOnEdit = v; }, "vec_on");
            string line0 = (!string.IsNullOrEmpty(vecMsg) && Time.realtimeSinceStartup < vecMsgUntil)
                ? vecMsg : ("已索引 " + VecCountAll() + " 条" + (vecDim > 0 ? " · " + vecDim + " 维" : ""));
            GUI.Label(new Rect(ix, y + 38f, iw, 18f), line0, apSub);
            y += 84f;

            // ---------- 最近召回记录（实时透明查看每一轮到底有没有命中向量记忆） ----------
            if (vecLink == null) vecLink = St(12, WxAcc, TextAnchor.MiddleRight, false);
            GUI.Label(new Rect(0f, y, 180f, 18f),
                vecHistory.Count > 0 ? ("最近召回记录 · " + vecHistory.Count + " 次") : "最近召回记录", apGroup);
            if (vecHistory.Count > 0)
            {
                if (GUI.Button(new Rect(cw - 64f, y - 4f, 64f, 26f), GUIContent.none, GUIStyle.none))
                    vecHistory.Clear();
                GUI.Label(new Rect(cw - 64f, y, 64f, 18f), "清空", vecLink);
            }
            y += 24f;

            if (vecHistory.Count == 0)
            {
                ApCard(new Rect(0f, y, cw, 54f));
                GUIStyle empSt = St(11, WxSub, TextAnchor.MiddleLeft, false);
                empSt.wordWrap = true;
                GUI.Label(new Rect(ix, y + 8f, iw, 38f),
                    "本局还没有触发过向量检索。去聊天发一条消息后，这里会实时显示每次召回的往事与相似度。", empSt);
                y += 66f;
            }
            else
            {
                GUIStyle itemWrap = St(11, WxInk, TextAnchor.UpperLeft, false);
                itemWrap.wordWrap = true;
                int showN = Mathf.Min(vecHistory.Count, 8);
                for (int hi = 0; hi < showN; hi++)
                {
                    VecRecallLog rec = vecHistory[hi];
                    bool hit = rec.items.Count > 0;
                    float cardH = 48f;
                    float[] lineHs = null;
                    if (hit)
                    {
                        lineHs = new float[rec.items.Count];
                        for (int k = 0; k < rec.items.Count; k++)
                        {
                            float lh = Mathf.Max(18f, itemWrap.CalcHeight(new GUIContent(rec.items[k]), iw - 44f) + 4f);
                            lineHs[k] = lh;
                            cardH += lh + 4f;
                        }
                        cardH += 4f;
                    }
                    else
                    {
                        cardH += 20f;
                    }

                    ApCard(new Rect(0f, y, cw, cardH));
                    // 顶部：角色名 + 时间 + 命中/未命中胶囊
                    GUI.Label(new Rect(ix, y + 8f, iw - 110f, 18f),
                        rec.scopeLabel + "  " + rec.time, St(12, WxInk, TextAnchor.MiddleLeft, true));
                    string badgeTxt = hit
                        ? ("命中 " + rec.items.Count + " 条 · " + rec.scores[0].ToString("F2"))
                        : "未命中";
                    Color bCol = hit ? WxAcc : WxSub;
                    Rect bR = new Rect(ix + iw - 104f, y + 8f, 104f, 18f);
                    ApFill(bR, 9f, new Color(bCol.r, bCol.g, bCol.b, hit ? (darkMode ? 0.20f : 0.12f) : (darkMode ? 0.12f : 0.08f)));
                    GUI.Label(bR, badgeTxt, St(10, bCol, TextAnchor.MiddleCenter, hit));

                    // 查询词预览
                    GUI.Label(new Rect(ix, y + 27f, iw, 16f),
                        "查询：" + (string.IsNullOrEmpty(rec.query) ? "（空）" : rec.query), apSub);

                    float ry = y + 46f;
                    if (hit)
                    {
                        for (int k = 0; k < rec.items.Count; k++)
                        {
                            Rect scR = new Rect(ix, ry + 1f, 36f, 16f);
                            ApFill(scR, 6f, new Color(WxAcc.r, WxAcc.g, WxAcc.b, darkMode ? 0.18f : 0.11f));
                            GUI.Label(scR, rec.scores[k].ToString("F2"), St(10, WxAcc, TextAnchor.MiddleCenter, true));
                            GUI.Label(new Rect(ix + 42f, ry, iw - 42f, lineHs[k]), rec.items[k], itemWrap);
                            ry += lineHs[k] + 4f;
                        }
                    }
                    else
                    {
                        GUI.Label(new Rect(ix, ry, iw, 16f),
                            "候选 " + rec.cand + " 条 · 已索引 " + rec.indexed + " 条（均低于下限 " + rec.minScore.ToString("F2") + "）",
                            St(10, WxDim, TextAnchor.MiddleLeft, false));
                    }
                    y += cardH + 8f;
                }
                y += 4f;
            }

            // ---------- 接口 ----------
            GUI.Label(new Rect(0f, y, 160f, 18f), "接口", apGroup);
            y += 22f;

            ApCard(new Rect(0f, y, cw, 166f));
            float cy = y + 12f;
            GUI.Label(new Rect(ix, cy, iw, 16f), "接口地址", apSub);
            ApiBeginField(new Rect(ix, cy + 22f, iw, 40f));
            ApGhostTx(new Rect(ix + 10f, cy + 22f, iw - 20f, 40f),
                      "https://generativelanguage.googleapis.com/v1beta", vecUrlEdit);
            vecUrlEdit = GUI.TextField(new Rect(ix + 10f, cy + 30f, iw - 20f, 24f),
                                       vecUrlEdit == null ? "" : vecUrlEdit, 300, apInput);

            GUI.Label(new Rect(ix, cy + 74f, iw, 16f), "模型", apSub);
            ApiBeginField(new Rect(ix, cy + 96f, iw, 40f));
            ApGhostTx(new Rect(ix + 10f, cy + 96f, iw - 20f, 40f), "例如 gemini-embedding-001", vecModelEdit);
            vecModelEdit = GUI.TextField(new Rect(ix + 10f, cy + 104f, iw - 20f, 24f),
                                         vecModelEdit == null ? "" : vecModelEdit, 120, apInput);
            y += 178f;

            // ---------- 密钥 ----------
            ApCard(new Rect(0f, y, cw, 96f));
            cy = y + 12f;
            GUI.Label(new Rect(ix, cy, 120f, 16f), "API Key", apSub);
            ApSeg(new Rect(ix + iw - 96f, cy - 4f, 96f, 22f), new string[] { "隐藏", "显示" },
                  vecShowKey ? 1 : 0, delegate (int i) { vecShowKey = (i == 1); });
            ApiBeginField(new Rect(ix, cy + 22f, iw, 40f));
            if (vecShowKey)
                vecKeyEdit = GUI.TextField(new Rect(ix + 10f, cy + 30f, iw - 20f, 24f),
                                           vecKeyEdit == null ? "" : vecKeyEdit, 200, apInput);
            else
                vecKeyEdit = GUI.PasswordField(new Rect(ix + 10f, cy + 30f, iw - 20f, 24f),
                                               vecKeyEdit == null ? "" : vecKeyEdit, '*', 200, apInput);
            y += 108f;

            // ---------- 检索 ----------
            if (vecLink == null) vecLink = St(12, WxAcc, TextAnchor.MiddleRight, false);
            GUI.Label(new Rect(0f, y, 60f, 18f), "检索", apGroup);
            if (GUI.Button(new Rect(cw - 84f, y - 4f, 84f, 26f), GUIContent.none, GUIStyle.none))
            {
                VecLoad();
                vecItems.Clear();
                vecDim = 0;
                VecSave();
                VecSay("索引已清空，下一轮会重算");
            }
            GUI.Label(new Rect(cw - 84f, y, 84f, 18f), "清空索引", vecLink);
            y += 28f;

            ApCard(new Rect(0f, y, cw, 96f));
            cy = y + 12f;
            float half = (iw - 12f) * 0.5f;
            GUI.Label(new Rect(ix, cy, half, 16f), "最多注入", apSub);
            GUI.Label(new Rect(ix + half + 12f, cy, half, 16f), "相似度下限", apSub);
            ApiBeginField(new Rect(ix, cy + 22f, half, 36f));
            vecTopKEdit = GUI.TextField(new Rect(ix + 10f, cy + 28f, half - 20f, 24f),
                                        vecTopKEdit == null ? "" : vecTopKEdit, 2, apInput);
            ApiBeginField(new Rect(ix + half + 12f, cy + 22f, half, 36f));
            vecMinEdit = GUI.TextField(new Rect(ix + half + 22f, cy + 28f, half - 20f, 24f),
                                       vecMinEdit == null ? "" : vecMinEdit, 4, apInput);
            y += 108f;

            vecContentH = y + 4f;
            GUI.EndScrollView();

            // ---------- 底部固定条 ----------
            float footY = view.y + view.height + 8f;
            ApFill(new Rect(PanelRect.x, footY - 8f, PW, footH + 8f), 0f, WxCard);
            ApLine(px, footY - 8f, pw);
            float hw = (pw - 8f) * 0.5f;
            ApButton(new Rect(px, footY, hw, 40f), "保存", delegate
            {
                ApplyVecBuffers(true);
                VecSay("已保存 · " + VecBrief());
                DiagOk("向量", "配置已保存 · " + VecBrief());
            }, true);
            if (vecTesting)
                ApButton(new Rect(px + hw + 8f, footY, hw, 40f), "测试中…", null, false);
            else
                ApButton(new Rect(px + hw + 8f, footY, hw, 40f), "测试连接", delegate
                {
                    StartCoroutine(TestVecCo());
                }, false);
        }
    }
}
