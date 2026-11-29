// DiagPage.cs —— 设置 → 诊断与报错（page 17）
// 三个 tab：概览（自检清单）/ 报错（最近记录）/ 技术日志（BepInEx 尾部）。
// 视觉全部复用手机现有控件与主题，不另起一套皮肤。

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        private int diagTab = 0;
        private Vector2 diagScroll = Vector2.zero;
        private List<DiagCheck> diagChecks = null;
        private bool diagRefresh = true;
        private bool diagTesting = false;
        private List<string> diagTail = null;

        private GUIStyle dgTitle, dgBody, dgSmall, dgDetail, dgOkTx, dgWarnTx, dgErrTx, dgText, dgLog;
        private bool dgStyleDark = false;

        private string DiagStatusLine()
        {
            int errs = 0;
            for (int i = 0; i < diagEntries.Count; i++)
                if (diagEntries[i].level == "错误") errs++;
            return errs > 0
                ? "最近 " + errs + " 条报错 · 点开看原因"
                : "没有报错 · 自检 / 日志 / 导出报告";
        }

        private void OpenDiagPage()
        {
            diagRefresh = true;
            diagTail = null;
            diagScroll = Vector2.zero;
            diagTab = 0;
            page = 17;
        }

        private void DiagBuildStyles()
        {
            if (dgTitle != null && dgStyleDark == darkMode) return;
            dgStyleDark = darkMode;
            Color ink = (apBody == null) ? Color.white : apBody.normal.textColor;
            Color sub = (apSub == null) ? new Color(0.72f, 0.72f, 0.75f) : apSub.normal.textColor;
            dgTitle = MakeStyle(16, ink, FontStyle.Bold, TextClipping.Clip);
            dgBody = MakeStyle(13, ink, FontStyle.Bold, TextClipping.Clip);
            dgSmall = MakeStyle(11, sub, FontStyle.Normal, TextClipping.Clip);
            // 自检项的说明以前只有 14px 单行 + Clip，长一点的结论会被裁掉半句
            dgDetail = MakeStyle(11, sub, FontStyle.Normal, TextClipping.Clip);
            dgDetail.wordWrap = true;
            dgOkTx = MakeStyle(12, new Color(0.32f, 0.76f, 0.48f), FontStyle.Bold, TextClipping.Clip);
            dgWarnTx = MakeStyle(12, new Color(0.96f, 0.66f, 0.22f), FontStyle.Bold, TextClipping.Clip);
            dgErrTx = MakeStyle(12, new Color(0.94f, 0.36f, 0.36f), FontStyle.Bold, TextClipping.Clip);
            dgText = MakeStyle(12, ink, FontStyle.Normal, TextClipping.Clip);
            dgText.wordWrap = true;
            // 技术日志在夜间用 WxSub 会淡到看不清，换更亮的 apGroup 文字色
            Color lg = (apGroup == null) ? sub : apGroup.normal.textColor;
            dgLog = MakeStyle(10, lg, FontStyle.Normal, TextClipping.Clip);
        }

        private void DrawDiagPage(float top)
        {
            ApBg();
            BuildAppUi();
            DiagBuildStyles();

            if (diagRefresh || diagChecks == null)
            {
                diagChecks = DiagSelfCheck();
                diagRefresh = false;
            }
            int bad = DiagBadCount(diagChecks);
            int warn = DiagWarnCount(diagChecks);
            int errCnt = 0;
            for (int i = 0; i < diagEntries.Count; i++)
                if (diagEntries[i].level == "错误") errCnt++;
            string selfPart = bad > 0 ? bad + " 个问题 · " + warn + " 项注意"
                : (warn > 0 ? warn + " 项注意" : "自检全过");
            string summary = selfPart + " · " + (errCnt > 0 ? "最近 " + errCnt + " 条报错" : "没有报错");

            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            float y = top + 6f;

            ApBack(y, "诊断与报错", summary, delegate { page = 9; });
            y += 56f;
            ApSeg(new Rect(px, y, pw, 28f),
                  new string[] { "概览", "报错 " + diagEntries.Count, "技术日志" },
                  diagTab,
                  delegate (int i)
                  {
                      diagTab = i;
                      diagScroll = Vector2.zero;
                      if (i == 2) diagTail = null;
                  });
            y += 34f;

            float bottomY = PanelRect.y + H - 44f;
            float listH = bottomY - y - 8f;
            if (listH < 120f) listH = 120f;
            Rect view = new Rect(px, y, pw, listH);

            float contentH = 120f;
            if (diagTab == 0) contentH = 76f + diagChecks.Count * 52f + 96f;
            else if (diagTab == 1) contentH = Mathf.Max(120f, diagEntries.Count * 56f + 46f);
            else
            {
                if (diagTail == null) diagTail = DiagLogTail(60);
                contentH = Mathf.Max(120f, diagTail.Count * 26f + 20f);
            }

            diagScroll = DragScroll("diag" + diagTab, view, diagScroll, contentH);
            diagScroll = GUI.BeginScrollView(view, diagScroll,
                new Rect(0, 0, pw - 10f, contentH), false, false, GUIStyle.none, GUIStyle.none);

            if (diagTab == 0) DiagDrawOverview(pw - 10f, bad, warn);
            else if (diagTab == 1) DiagDrawEntries(pw - 10f);
            else DiagDrawLog(pw - 10f);

            GUI.EndScrollView();

            float bw = (pw - 8f) * 0.5f;
            ApButton(new Rect(px, bottomY, bw, 32f), "导出诊断报告",
                delegate
                {
                    try
                    {
                        string p = DiagExport();
                        DiagOk("系统", "导出诊断报告 " + Path.GetFileName(p));
                        importMsg = "已存到数据文件夹 · " + Path.GetFileName(p);
                        importMsgUntil = Time.realtimeSinceStartup + 12f;
                        diagRefresh = true;
                    }
                    catch (Exception e)
                    {
                        DiagErr("系统", "导出报告失败 · " + e.Message);
                        importMsg = "导出失败：" + e.Message;
                        importMsgUntil = Time.realtimeSinceStartup + 12f;
                    }
                }, true);
            ApButton(new Rect(px + bw + 8f, bottomY, bw, 32f), "打开数据文件夹",
                     delegate { OpenDataFolder(); }, false);

            if (!string.IsNullOrEmpty(importMsg) && Time.realtimeSinceStartup < importMsgUntil)
                GUI.Label(new Rect(px, bottomY - 18f, pw, 16f), importMsg, apGroup);
        }

        private void DiagDrawOverview(float w, int bad, int warn)
        {
            float y = 4f;
            Rect card = new Rect(0, y, w, 66f);
            ApFill(card, 12f, WxFloat);
            Color dot = bad > 0 ? new Color(0.94f, 0.36f, 0.36f)
                : (warn > 0 ? new Color(0.96f, 0.66f, 0.22f) : new Color(0.32f, 0.76f, 0.48f));
            ApFill(new Rect(card.x + 14f, card.y + 25f, 16f, 16f), 8f, dot);
            string head = bad > 0 ? "有 " + bad + " 个地方要处理"
                : (warn > 0 ? "能用，有 " + warn + " 项可以留意" : "一切正常");
            GUI.Label(new Rect(card.x + 42f, card.y + 10f, w - 58f, 24f), head, dgTitle);
            GUI.Label(new Rect(card.x + 42f, card.y + 36f, w - 58f, 20f),
                      "下面每一项都写了该怎么处理", dgSmall);
            y += 76f;

            for (int i = 0; i < diagChecks.Count; i++)
            {
                DiagCheck c = diagChecks[i];
                Rect r = new Rect(0, y, w, 48f);
                ApFill(r, 9f, WxFloat);
                GUIStyle tag = c.state == 0 ? dgOkTx : (c.state == 1 ? dgWarnTx : dgErrTx);
                GUI.Label(new Rect(r.x + 10f, r.y + 9f, 38f, 18f),
                          c.state == 0 ? "正常" : (c.state == 1 ? "注意" : "问题"), tag);
                GUI.Label(new Rect(r.x + 54f, r.y + 3f, w - 62f, 16f), c.name, dgBody);
                GUI.Label(new Rect(r.x + 54f, r.y + 19f, w - 62f, 28f), c.detail, dgDetail);
                y += 52f;
            }

            y += 8f;
            ApButton(new Rect(0, y, w, 32f), diagTesting ? "正在测试连接…" : "测试 API 连接",
                     delegate { if (!diagTesting) StartCoroutine(DiagTestApi()); }, false);
            y += 40f;
            float hw = (w - 8f) * 0.5f;
            ApButton(new Rect(0, y, hw, 32f), "重新自检",
                     delegate { diagRefresh = true; diagTail = null; }, false);
            ApButton(new Rect(hw + 8f, y, hw, 32f), "清空报错记录",
                     delegate { diagEntries.Clear(); diagRefresh = true; }, false);
        }

        private void DiagDrawEntries(float w)
        {
            float y = 4f;
            GUI.Label(new Rect(6f, y, w - 12f, 18f),
                      "「游戏/引擎」来自游戏本体或其它 mod", dgSmall);
            y += 24f;
            if (diagEntries.Count == 0)
            {
                GUI.Label(new Rect(0, y + 30f, w, 22f), "还没有报错记录", apEmptyTx);
                GUI.Label(new Rect(0, y + 56f, w, 20f),
                          "出问题时会自动记在这里，也能导出成报告", dgSmall);
                return;
            }
            for (int i = diagEntries.Count - 1; i >= 0; i--)
            {
                DiagEntry e = diagEntries[i];
                Rect r = new Rect(0, y, w, 50f);
                ApFill(r, 9f, WxFloat);
                Color c = e.level == "错误" ? new Color(0.94f, 0.36f, 0.36f)
                    : (e.level == "提醒" ? new Color(0.96f, 0.66f, 0.22f) : new Color(0.32f, 0.76f, 0.48f));
                ApFill(new Rect(r.x + 10f, r.y + 20f, 10f, 10f), 5f, c);
                GUI.Label(new Rect(r.x + 28f, r.y + 4f, w - 36f, 15f),
                          e.at + " · " + e.module + " · " + e.level, dgSmall);
                GUI.Label(new Rect(r.x + 28f, r.y + 20f, w - 36f, 28f),
                          e.text + (e.times > 1 ? "   ×" + e.times : ""), dgText);
                y += 56f;
            }
        }

        private void DiagDrawLog(float w)
        {
            float y = 4f;
            if (diagTail.Count == 0)
            {
                GUI.Label(new Rect(0, y + 30f, w, 22f), "日志里没有错误或警告", apEmptyTx);
                return;
            }
            for (int i = 0; i < diagTail.Count; i++)
            {
                GUI.Label(new Rect(6f, y, w - 12f, 24f), diagTail[i], dgLog);
                y += 26f;
            }
        }

        // 只读当前 cfg 发一个 ping，不改任何配置（不复用 AI 设置页的测试，那个会写回编辑框）
        private IEnumerator DiagTestApi()
        {
            diagTesting = true;
            List<LlmTurn> turns = new List<LlmTurn>();
            LlmTurn t = new LlmTurn();
            t.role = "user"; t.text = "ping";
            turns.Add(t);

            float t0 = Time.realtimeSinceStartup;
            yield return LlmCall("", turns, 64, 0f,
                delegate (string s) { }, delegate (string e) { });

            float ms = (Time.realtimeSinceStartup - t0) * 1000f;
            diagTesting = false;
            // 失败已由 LlmCall 统一记录；这里只补一条成功结果给「最近一次 API 结果」看
            bool failed = false;
            for (int i = diagEntries.Count - 1; i >= 0; i--)
            {
                if (diagEntries[i].module != "API") continue;
                failed = diagEntries[i].level == "错误";
                break;
            }
            if (!failed) DiagOk("API", "连接正常 · " + Mathf.RoundToInt(ms) + "ms");
            importMsg = failed ? "连接失败 · 去「报错」看原因" : "连接正常 · " + Mathf.RoundToInt(ms) + "ms";
            importMsgUntil = Time.realtimeSinceStartup + 12f;
            diagRefresh = true;
        }
    }
}
