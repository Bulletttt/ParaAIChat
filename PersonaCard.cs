// PersonaCard.cs —— 人设改成「结构化角色卡」，并且能看见 AI 到底读到了什么
//
// 原来的问题：
//   1. 只有一个空文本框，想写细节没有抓手；
//   2. 游戏里的年龄 / 性格特质 / 当前状态 / 关系 被悄悄塞进提示词，界面上一条都看不到。
//
// 参考 Character Card V3（SillyTavern 用的 spec）的字段划分：
//   description（是谁）/ personality（性格）/ scenario（处境与关系）/
//   mes_example（示例对话，最教语气）/ 元数据不喂模型。
// 没照搬：first_mes（玩家先开口）、character_book（已有长期记忆）、post_history（当前 API 层放不进去）。
//
// 视觉上这一版重做过：字段一卡一项、输入框有内凹底色、"AI 读到的"按来源分块显示，
// 不再是一大段同色小字（上一版字号 12 + 无分块，缩放后在游戏里几乎读不了）。

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        private class PersonaCard
        {
            public string identity = "";     // 是谁：年纪、做什么、住在哪
            public string personality = "";  // 性格：几个特质 + 一句解释
            public string speech = "";       // 说话方式
            public string relation = "";     // 和「我」的关系
            public string example = "";      // 旧版自由文本示例（仍兼容）
            // 四类固定情境：每行一条，不带「ta：」前缀，输出时自动加角色名
            public string exGreet = "";      // 打招呼
            public string exChat = "";       // 日常闲聊
            public string exAngry = "";      // 情绪激动
            public string exSad = "";        // 情绪低落
            public string other = "";        // 其他补充（老版本文本落这里）
            // 健谈度 0~100：跟 SillyTavern 的 Talkativeness 一个意思。
            // 只在群聊里起作用——害羞的人不主动接话，话多的抢着说。
            public int talkative = 50;

            public bool IsEmpty
            {
                get
                {
                    return string.IsNullOrEmpty(identity) && string.IsNullOrEmpty(personality)
                        && string.IsNullOrEmpty(speech) && string.IsNullOrEmpty(relation)
                        && string.IsNullOrEmpty(example) && string.IsNullOrEmpty(other)
                        && string.IsNullOrEmpty(exGreet) && string.IsNullOrEmpty(exChat)
                        && string.IsNullOrEmpty(exAngry) && string.IsNullOrEmpty(exSad);
                }
            }

            public int Length
            {
                get
                {
                    return (identity == null ? 0 : identity.Length)
                         + (personality == null ? 0 : personality.Length)
                         + (speech == null ? 0 : speech.Length)
                         + (relation == null ? 0 : relation.Length)
                         + (example == null ? 0 : example.Length)
                         + (exGreet == null ? 0 : exGreet.Length)
                         + (exChat == null ? 0 : exChat.Length)
                         + (exAngry == null ? 0 : exAngry.Length)
                         + (exSad == null ? 0 : exSad.Length)
                         + (other == null ? 0 : other.Length);
                }
            }
        }

        private PersonaCard pcEdit = new PersonaCard();
        private int personaTab = 0;
        private string personaHint = "";

        private GUIStyle pcSingle, pcArea, pcHint, pcLabel, pcBlockTitle, pcValue;
        private bool pcStyled = false;
        private bool pcDark = false;

        private void PcStyle()
        {
            if (pcStyled && pcDark == darkMode) return;
            pcStyled = true;
            pcDark = darkMode;
            pcSingle = MakeStyle(14, WxInk, FontStyle.Normal, TextClipping.Clip);
            pcSingle.alignment = TextAnchor.MiddleLeft;
            pcArea = MakeStyle(14, WxInk, FontStyle.Normal, TextClipping.Clip);
            pcArea.wordWrap = true;
            pcArea.alignment = TextAnchor.UpperLeft;
            // 占位提示原来用 WxDim（深色下 #6D7584），压在深色输入框里几乎看不到
            pcHint = MakeStyle(12, WxSub, FontStyle.Normal, TextClipping.Clip);
            pcHint.wordWrap = true;
            pcHint.alignment = TextAnchor.UpperLeft;
            pcLabel = MakeStyle(15, WxInk, FontStyle.Bold, TextClipping.Overflow);
            pcBlockTitle = MakeStyle(12, WxAcc, FontStyle.Bold, TextClipping.Overflow);
            pcValue = MakeStyle(14, WxInk, FontStyle.Normal, TextClipping.Clip);
            pcValue.wordWrap = true;
            pcValue.alignment = TextAnchor.UpperLeft;
        }

        private string PersonaJsonPath(AssetCharacter c)
        {
            return Path.Combine(PersonaDir, FileKeyOf(c) + ".json");
        }

        // GUID 会漂移（读档、换档、游戏内部重建角色），只按 GUID 存就等于丢档。
        // 再存一份按名字的镜像，读的时候按 GUID → 名字 → 老文本 的顺序找。
        private string PersonaNameJsonPath(AssetCharacter c)
        {
            string nm = SafeName(NameOf(c));
            if (string.IsNullOrEmpty(nm)) return null;
            return Path.Combine(PersonaDir, nm + ".json");
        }

        private static string PcStr(JObject o, string k)
        {
            if (o == null || o[k] == null) return "";
            return (string)o[k] ?? "";
        }

        private PersonaCard PersonaLoad(AssetCharacter c)
        {
            PersonaCard pc = new PersonaCard();
            if (c == null) return pc;
            try
            {
                // GUID 卡 → 同名卡。空卡不算数，否则一个空的 GUID 卡会永远挡住同名卡。
                string[] cand = new string[] { PersonaJsonPath(c), PersonaNameJsonPath(c) };
                for (int i = 0; i < cand.Length; i++)
                {
                    string p = cand[i];
                    if (string.IsNullOrEmpty(p) || !File.Exists(p)) continue;
                    try
                    {
                        JObject o = JObject.Parse(File.ReadAllText(p, Encoding.UTF8));
                        pc.identity = PcStr(o, "identity");
                        pc.personality = PcStr(o, "personality");
                        pc.speech = PcStr(o, "speech");
                        pc.relation = PcStr(o, "relation");
                        pc.example = PcStr(o, "example");
                        pc.exGreet = PcStr(o, "exGreet");
                        pc.exChat = PcStr(o, "exChat");
                        pc.exAngry = PcStr(o, "exAngry");
                        pc.exSad = PcStr(o, "exSad");
                        pc.other = PcStr(o, "other");
                        bool talkSet = false;
                        if (o["talkative"] != null) pc.talkative = Mathf.Clamp((int)o["talkative"], 0, 100);
                        talkSet = (o["talkative"] != null);
                        // 只设了健谈度、没写文字的角色卡也是有效卡，别当空卡丢掉
                        if (pc.Length > 0 || talkSet) return pc;
                    }
                    catch { }
                }
            }
            catch (Exception e)
            {
                DiagWarn("人设", "角色卡读不出来，这次先用空卡 · " + e.Message);
            }

            // 老版本是纯文本：<名字>.txt 或 <GUID>.txt，读进「其他补充」，原文件不动
            try
            {
                string legacyTxt = LoadPersonaText(c);
                if (!string.IsNullOrEmpty(legacyTxt)) pc.other = legacyTxt.Trim();
            }
            catch { }
            string legacy = LoadPersonaText(c);
            if (!string.IsNullOrEmpty(legacy)) pc.other = legacy;
            return pc;
        }

        private void PersonaSaveCard(AssetCharacter c, PersonaCard pc)
        {
            if (c == null || pc == null) return;
            try
            {
                if (!Directory.Exists(PersonaDir)) Directory.CreateDirectory(PersonaDir);
                JObject o = new JObject();
                o["v"] = 2;
                o["identity"] = pc.identity;
                o["personality"] = pc.personality;
                o["speech"] = pc.speech;
                o["relation"] = pc.relation;
                o["example"] = pc.example;
                o["exGreet"] = pc.exGreet;
                o["exChat"] = pc.exChat;
                o["exAngry"] = pc.exAngry;
                o["exSad"] = pc.exSad;
                o["other"] = pc.other;
                o["talkative"] = Mathf.Clamp(pc.talkative, 0, 100);
                WriteJsonAtomic(PersonaJsonPath(c), o.ToString());
                string np = PersonaNameJsonPath(c);
                if (!string.IsNullOrEmpty(np) && np != PersonaJsonPath(c))
                    WriteJsonAtomic(np, o.ToString());
                Logger.LogInfo("[AICHAT] persona card saved: " + NameOf(c) + " (" + pc.Length + " 字)");
                DiagOk("人设", "已保存 " + NameOf(c) + " 的角色卡 · " + pc.Length + " 字");
            }
            catch (Exception e)
            {
                chatErr = "保存失败: " + e.Message;
                Logger.LogWarning("[AICHAT] persona card save: " + e);
                DiagErr("人设", "保存失败 · " + e.Message);
            }
        }

        // ================= 拼成给模型看的那一段 =================

        // 四个固定情境，输出成「情境名 + 角色名：内容」
        private static readonly string[] ExLabels = new string[] { "打招呼", "日常闲聊", "情绪激动", "情绪低落" };

        private static string ExBodyOf(PersonaCard pc, int i)
        {
            switch (i)
            {
                case 0: return pc.exGreet;
                case 1: return pc.exChat;
                case 2: return pc.exAngry;
                default: return pc.exSad;
            }
        }

        private static void ExSetBody(PersonaCard pc, int i, string v)
        {
            switch (i)
            {
                case 0: pc.exGreet = v; break;
                case 1: pc.exChat = v; break;
                case 2: pc.exAngry = v; break;
                default: pc.exSad = v; break;
            }
        }

        private bool PcHasExBlocks(PersonaCard pc)
        {
            for (int i = 0; i < ExLabels.Length; i++)
                if (!string.IsNullOrEmpty(ExBodyOf(pc, i))) return true;
            return false;
        }

        private string PcExampleText(PersonaCard pc, AssetCharacter c)
        {
            if (pc == null) return "";
            string name = (c == null) ? "ta" : NameOf(c);
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < ExLabels.Length; i++)
            {
                string body = ExBodyOf(pc, i);
                if (string.IsNullOrEmpty(body)) continue;
                StringBuilder tmp = new StringBuilder();
                string[] lines = body.Replace("\r", "").Split('\n');
                for (int k = 0; k < lines.Length; k++)
                {
                    string t = lines[k].Trim();
                    if (t.Length == 0) continue;
                    tmp.Append(name).Append('\uFF1A').Append(t).Append('\n');
                }
                if (tmp.Length == 0) continue;
                sb.Append(ExLabels[i]).Append('\n').Append(tmp).Append('\n');
            }
            if (sb.Length > 0) return sb.ToString().Trim();
            // 老数据：自由文本照旧展开
            return string.IsNullOrEmpty(pc.example) ? "" : PersonaExpand(pc.example, c).Trim();
        }

        // 把老自由文本按「情境名」拆进四块（打开编辑页时跑一次，不写盘）
        private void PcMigrateExample(PersonaCard pc)
        {
            if (pc == null || PcHasExBlocks(pc)) return;
            if (string.IsNullOrEmpty(pc.example)) return;
            int cur = -1;
            StringBuilder[] acc = new StringBuilder[ExLabels.Length];
            string[] lines = pc.example.Replace("\r", "").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string t = lines[i].Trim();
                if (t.Length == 0) continue;
                int hit = -1;
                for (int k = 0; k < ExLabels.Length; k++) if (t == ExLabels[k]) { hit = k; break; }
                if (hit >= 0) { cur = hit; continue; }
                if (cur < 0) cur = 1;   // 没分组的散句先归到「日常闲聊」
                // 去掉可能存在的「ta：」「我：」前缀
                int cut = t.IndexOf('\uFF1A');
                if (cut < 0) cut = t.IndexOf(':');
                if (cut > 0 && cut <= 3) t = t.Substring(cut + 1).Trim();
                if (t.Length == 0) continue;
                if (acc[cur] == null) acc[cur] = new StringBuilder();
                if (acc[cur].Length > 0) acc[cur].Append('\n');
                acc[cur].Append(t);
            }
            for (int i = 0; i < ExLabels.Length; i++)
                if (acc[i] != null) ExSetBody(pc, i, acc[i].ToString());
        }

        private string PersonaExpand(string text, AssetCharacter c)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string me = RoomMe();
            string ch = (c == null) ? "ta" : NameOf(c);
            StringBuilder sb = new StringBuilder();
            string[] lines = text.Replace("\r", "").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                string t = line.Trim();
                if (t.StartsWith("我：") || t.StartsWith("我:"))
                {
                    int cut = t.IndexOf('：');
                    if (cut < 0) cut = t.IndexOf(':');
                    line = me + t.Substring(cut);
                }
                else if (t.StartsWith("ta：") || t.StartsWith("ta:")
                      || t.StartsWith("TA：") || t.StartsWith("TA:"))
                {
                    int cut = t.IndexOf('：');
                    if (cut < 0) cut = t.IndexOf(':');
                    line = ch + t.Substring(cut);
                }
                line = line.Replace("{{char}}", ch).Replace("{{user}}", me).Replace("{{me}}", me);
                sb.Append(line);
                if (i < lines.Length - 1) sb.Append('\n');
            }
            return sb.ToString();
        }

        private static string PcBlock(string title, string body)
        {
            if (string.IsNullOrEmpty(body)) return "";
            string b = body.Trim();
            if (b.Length == 0) return "";
            return title + "：" + b + "\n";
        }

        private string PersonaText(AssetCharacter c)
        {
            if (c == null) return "";
            PersonaCard pc = PersonaLoad(c);
            if (pc.IsEmpty) return "";
            StringBuilder sb = new StringBuilder();
            sb.Append(PcBlock("身份", pc.identity));
            sb.Append(PcBlock("性格", pc.personality));
            sb.Append(PcBlock("说话方式", pc.speech));
            sb.Append(PcBlock("和「" + RoomMe() + "」的关系", pc.relation));
            if (!string.IsNullOrEmpty(pc.other)) sb.Append(pc.other.Trim()).Append('\n');
            string ex = PcExampleText(pc, c);
            if (ex.Length > 0)
            {
                sb.Append("\n【示例对话】（不同情境下的原话，学语气和长度，别照抄内容）\n");
                sb.Append(ex).Append('\n');
            }
            return sb.ToString().Trim();
        }

        private string LoadPersona(AssetCharacter c) { return PersonaText(c); }

        // ================= 打开 =================

        private string pcAliasEdit = "";

        private void OpenPersonaPage(AssetCharacter c)
        {
            if (c == null) return;
            personaFor = c;
            pcEdit = PersonaLoad(c);
            pcAliasEdit = GetCharAliases(c);
            personaTab = 0;
            personaScroll = Vector2.zero;
            personaHint = "";
            page = 5;
            chatErr = "";
        }

        // ================= 页面 =================

        private Vector2 pcExScroll = Vector2.zero;

        private void OpenExamplePage()
        {
            PcMigrateExample(pcEdit);   // 老自由文本先拆进四个情境
            pcExScroll = Vector2.zero;
            page = 25;
        }

        private string PcExSummary()
        {
            int n = 0, len = 0;
            for (int i = 0; i < ExLabels.Length; i++)
            {
                string b = ExBodyOf(pcEdit, i);
                if (!string.IsNullOrEmpty(b)) { n++; len += b.Length; }
            }
            if (n == 0 && !string.IsNullOrEmpty(pcEdit.example))
                return "旧版自由文本，点开可以整理成四个情境";
            if (n == 0) return "四个情境各写两句，ta 说话才像这个人";
            return n + " 个情境 · " + len + " 字";
        }

        // page 25：按情境分栏编辑示例对话
        private void DrawExamplePage(float top)
        {
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            if (personaFor == null) { page = 5; return; }
            BuildAppUi();
            PcStyle();

            ApBack(top + 6f, "示例对话 · " + NameOf(personaFor),
                   "每行一句，只写 ta 说的话，不用写名字",
                   delegate { page = 5; });

            float btnH = 38f;
            float bodyTop = top + 58f;
            float bodyH = H - (bodyTop - PanelRect.y) - btnH - 26f;
            if (bodyH < 120f) bodyH = 120f;

            float cardW = pw - 8f;
            float innerW = cardW - 28f;
            float gap = 10f;
            float hEach = 12f + 20f + 6f + 84f + 12f;
            float contentH = ExLabels.Length * (hEach + gap) + 8f;

            string[] hints = new string[] {
                "一句就够，像推门喊一声",
                "平时发微信那样，两三句",
                "句子会变短，带点火气",
                "话少，可以只有「嗯」「随便」",
            };

            Rect view = new Rect(px, bodyTop, pw, bodyH);
            string focus = GUI.GetNameOfFocusedControl();
            bool editing = !string.IsNullOrEmpty(focus) && focus.StartsWith("pc_ex");
            if (!editing) pcExScroll = DragScroll("pcex", view, pcExScroll, contentH);
            pcExScroll = GUI.BeginScrollView(view, pcExScroll,
                new Rect(0f, 0f, cardW, contentH), false, false, GUIStyle.none, GUIStyle.none);
            float y = 2f;
            for (int i = 0; i < ExLabels.Length; i++)
            {
                y = PcFieldCard(y, cardW, innerW, hEach, ExLabels[i], hints[i],
                                ExBodyOf(pcEdit, i), "pc_ex" + i, 84, 400, false);
                y += gap;
            }
            GUI.EndScrollView();

            float by = PanelRect.y + H - btnH - 16f;
            ApButton(new Rect(px, by, pw, btnH), "保存", delegate
            {
                PersonaSaveCard(personaFor, pcEdit);
                personaHint = "示例已保存";
                page = 5;
            }, true);
        }

        private void DrawPersonaPage(float top)
        {
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            if (personaFor == null) { page = 1; return; }
            BuildAppUi();
            PcStyle();

            ApBack(top + 6f, "人设 · " + NameOf(personaFor),
                   personaHint.Length > 0 ? personaHint
                       : ("AI 每次对话都会读 · 已写 " + pcEdit.Length + " 字"),
                   delegate { page = 1; });

            // 页签放低一点：以前它紧贴返回按钮的 44×44 命中区，点页签会误触返回
            ApSeg(new Rect(px, top + 58f, pw, 32f), new string[] { "编辑", "AI 读到的" },
                  personaTab, delegate (int i) { personaTab = i; personaScroll = Vector2.zero; });

            float bodyTop = top + 102f;
            float bodyH = H - (bodyTop - PanelRect.y) - 58f;
            if (bodyH < 120f) bodyH = 120f;

            if (personaTab == 0) DrawPersonaEditor(px, pw, bodyTop, bodyH);
            else DrawPersonaPreview(px, pw, bodyTop, bodyH);

            float by = PanelRect.y + H - 50f;
            float bw = (pw - 8f) / 2f;
            ApButton(new Rect(px, by, bw, 38f), "保存", delegate
            {
                PersonaSaveCard(personaFor, pcEdit);
                SetCharAliases(personaFor, pcAliasEdit);
                personaHint = "已保存 · " + pcEdit.Length + " 字";
            }, true);
            ApButton(new Rect(px + bw + 8f, by, bw, 38f), "清空", delegate
            {
                pcEdit = new PersonaCard();
                personaHint = "已清空，点保存才生效";
            }, false);

            if (!string.IsNullOrEmpty(chatErr))
                GUI.Label(new Rect(px, by - 18f, pw, 16f), chatErr, apHint);
        }

        // ---------- 编辑：一项一张卡 ----------

        private void DrawPersonaEditor(float px, float pw, float top, float h)
        {
            float cardW = pw - 8f;
            float innerW = cardW - 28f;
            float gap = 10f;
            float y0 = 2f;

            float hTalk = 90f;
            float hAlias = 84f;
            float hId = 12f + 20f + 6f + 34f + 12f;
            float hPer = 12f + 20f + 6f + 84f + 12f;
            float hSpe = 12f + 20f + 6f + 72f + 12f;
            float hRel = 12f + 20f + 6f + 64f + 12f;
            float hEx = 58f;
            float hStk = 64f;
            float hOth = 12f + 20f + 6f + 96f + 12f;
            float contentH = y0 + hTalk + hStk + hAlias + hId + hPer + hSpe + hRel + hEx + hOth + gap * 8f + 8f;

            Rect view = new Rect(px, top, pw, h);
            string focus = GUI.GetNameOfFocusedControl();
            bool editing = !string.IsNullOrEmpty(focus) && focus.StartsWith("pc_");
            if (!editing) personaScroll = DragScroll("persona", view, personaScroll, contentH);
            personaScroll = GUI.BeginScrollView(view, personaScroll,
                new Rect(0f, 0f, cardW, contentH), false, false, GUIStyle.none, GUIStyle.none);

            float y = y0;
            y = PcTalkCard(y, cardW, hTalk);
            y += gap;
            y = PcStickerFreqCard(y, cardW, hStk);
            y += gap;
            // 全手机通用昵称/唤起关键词卡片（群聊、剧本杀皮下、私聊均生效）
            ApCard(new Rect(0f, y, cardW, hAlias));
            GUI.Label(new Rect(14f, y + 10f, innerW, 20f), "昵称 / 唤起关键词（作用于全手机）",
                St(14, WxInk, TextAnchor.MiddleLeft, true));
            Rect alBox = new Rect(14f, y + 36f, innerW, 34f);
            bool alFoc = (GUI.GetNameOfFocusedControl() == "pc_alias");
            ApField(alBox, 10f, alFoc);
            ApGhostTx(new Rect(alBox.x + 10f, alBox.y, alBox.width - 20f, alBox.height),
                "如：小明, 阿明, Alex（多个用逗号隔开）", pcAliasEdit);
            GUI.SetNextControlName("pc_alias");
            pcAliasEdit = GUI.TextField(new Rect(alBox.x + 10f, alBox.y + 6f, alBox.width - 20f, 22f),
                pcAliasEdit ?? "", 120, apInput);
            y += hAlias + gap;
            y = PcFieldCard(y, cardW, innerW, hId, "身份", "年龄、性别、职业或生活背景",
                            pcEdit.identity, "pc_identity", 34, 80, true);
            y += gap;
            y = PcFieldCard(y, cardW, innerW, hPer, "性格", "填写性格特点、处事风格或习惯",
                            pcEdit.personality, "pc_personality", 84, 300, false);
            y += gap;
            y = PcFieldCard(y, cardW, innerW, hSpe, "说话方式", "填写语气习惯、常用口癖或聊天节奏",
                            pcEdit.speech, "pc_speech", 72, 300, false);
            y += gap;
            y = PcFieldCard(y, cardW, innerW, hRel, "和「我」的关系", "填写相识背景、亲疏程度与相处模式",
                            pcEdit.relation, "pc_relation", 64, 300, false);
            y += gap;
            // 示例对话分四个固定情境，点出去单独编辑
            ApIconRow(new Rect(0f, y, cardW, 58f), "messages-square", "示例对话", PcExSummary(),
                      delegate { OpenExamplePage(); });
            y += 58f + gap;
            PcFieldCard(y, cardW, innerW, hOth, "其他补充", "自由补充背景故事、喜好或注意事项",
                        pcEdit.other, "pc_other", 96, 2000, false);

            GUI.EndScrollView();
        }

        // 群聊健谈度：跟 SillyTavern 的 Talkativeness 一个意思，只影响群聊里谁主动接话
        private float PcTalkCard(float y, float cardW, float cardH)
        {
            ApCard(new Rect(0f, y, cardW, cardH));
            GUI.Label(new Rect(16f, y + 10f, 160f, 20f), "群聊健谈度",
                      St(15, WxInk, TextAnchor.MiddleLeft, false));
            string tag = pcEdit.talkative >= 70 ? "话多" : (pcEdit.talkative < 30 ? "害羞" : "普通");
            GUI.Label(new Rect(cardW - 150f, y + 12f, 134f, 18f), pcEdit.talkative + " · " + tag,
                      St(13, WxSub, TextAnchor.MiddleRight, false));

            // −／+ 分列两端，中间整条是刻度：以前按钮压在说明文字上，字全糊在一起
            float rowY = y + 38f;
            Rect minus = new Rect(16f, rowY, 32f, 32f);
            Rect plus = new Rect(cardW - 48f, rowY, 32f, 32f);
            Rect bar = new Rect(56f, rowY + 8f, cardW - 56f - 56f, 16f);
            ApFill(minus, 8f, darkMode ? C(0.235f, 0.251f, 0.290f) : C(0.925f, 0.929f, 0.937f));
            ApFill(plus, 8f, darkMode ? C(0.235f, 0.251f, 0.290f) : C(0.925f, 0.929f, 0.937f));
            GUI.Label(minus, "−", St(16, WxInk, TextAnchor.MiddleCenter, false));
            GUI.Label(plus, "＋", St(16, WxInk, TextAnchor.MiddleCenter, false));
            if (GUI.Button(minus, GUIContent.none, GUIStyle.none))
                pcEdit.talkative = Mathf.Clamp(pcEdit.talkative - 10, 0, 100);
            if (GUI.Button(plus, GUIContent.none, GUIStyle.none))
                pcEdit.talkative = Mathf.Clamp(pcEdit.talkative + 10, 0, 100);

            ApFill(bar, 8f, darkMode ? C(0.20f, 0.216f, 0.251f) : C(0.90f, 0.906f, 0.918f));
            float fillW = Mathf.Max(16f, bar.width * (pcEdit.talkative / 100f));
            ApFill(new Rect(bar.x, bar.y, fillW, bar.height), 8f, WxAcc);
            return y + cardH;
        }

        // 表情包使用频率（不发 / 偶尔 / 爱发），独立存在 sticker_freq.json
        private float PcStickerFreqCard(float y, float cardW, float cardH)
        {
            ApCard(new Rect(0f, y, cardW, cardH));
            GUI.Label(new Rect(16f, y, 120f, cardH), "表情包频率",
                      St(15, WxInk, TextAnchor.MiddleLeft, false));
            int cur = GetStickerFreq(selected);
            ApSeg(new Rect(cardW - 148f, y + (cardH - 28f) * 0.5f, 134f, 28f),
                new string[] { "不发", "偶尔", "爱发" }, cur,
                delegate(int v) { SetStickerFreq(selected, v); });
            return y + cardH;
        }

        // 返回下一个 y。输入内容直接写回对应字段。
        private float PcFieldCard(float y, float cardW, float innerW, float cardH,
                                  string title, string hint, string value,
                                  string ctrl, float inputH, int maxLen, bool single)
        {
            ApCard(new Rect(0f, y, cardW, cardH));
            GUI.Label(new Rect(14f, y + 10f, cardW - 28f, 20f), title, pcLabel);

            // 输入框：外圈 1px 描边 + 内层底色。
            // 以前只铺一层底色，而 WxCard 在深色主题下就等于页面背景色，
            // 于是输入区看起来是"挖了个洞"。加一圈边框就立刻是输入框的样子了。
            Rect box = new Rect(14f, y + 38f, innerW, inputH);
            // 聚焦的那个框描边换成主题色。光标本身受输入法/字体影响不一定看得见，
            // 但"现在在往哪一栏打字"必须一眼能看出来。
            bool focusHere = (GUI.GetNameOfFocusedControl() == ctrl);
            ApField(box, 8f, focusHere);

            string v = value == null ? "" : value;
            GUI.SetNextControlName(ctrl);
            if (single)
                v = GUI.TextField(new Rect(box.x + 8f, box.y, box.width - 16f, box.height), v, maxLen, pcSingle);
            else
                v = GUI.TextArea(new Rect(box.x + 8f, box.y + 2f, box.width - 16f, box.height - 4f), v, maxLen, pcArea);

            if (string.IsNullOrEmpty(v))
                GUI.Label(new Rect(box.x + 10f, box.y + (single ? 0f : 4f), box.width - 20f,
                                   single ? box.height : box.height - 8f), hint, pcHint);

            if (ctrl == "pc_ex0") ExSetBody(pcEdit, 0, v);
            else if (ctrl == "pc_ex1") ExSetBody(pcEdit, 1, v);
            else if (ctrl == "pc_ex2") ExSetBody(pcEdit, 2, v);
            else if (ctrl == "pc_ex3") ExSetBody(pcEdit, 3, v);
            else if (ctrl == "pc_identity") pcEdit.identity = v;
            else if (ctrl == "pc_personality") pcEdit.personality = v;
            else if (ctrl == "pc_speech") pcEdit.speech = v;
            else if (ctrl == "pc_relation") pcEdit.relation = v;
            else if (ctrl == "pc_example") pcEdit.example = v;
            else if (ctrl == "pc_other") pcEdit.other = v;

            return y + cardH;
        }

        // ---------- 预览：按来源分块 ----------

        private class PcBlockData
        {
            public string title = "";
            public readonly List<string> lines = new List<string>();
            public bool dim = false;
        }

        private void DrawPersonaPreview(float px, float pw, float top, float h)
        {
            List<PcBlockData> blocks = PcBlocks(personaFor);
            float cardW = pw - 8f;
            float innerW = cardW - 28f;
            float gap = 8f;

            // 先算高度：每行按实际换行后的高度算，块与块之间留 gap
            float[] cardH = new float[blocks.Count];
            float contentH = 2f;
            for (int i = 0; i < blocks.Count; i++)
            {
                float bh = 8f + 18f;
                for (int k = 0; k < blocks[i].lines.Count; k++)
                {
                    float lh = pcValue.CalcHeight(new GUIContent(blocks[i].lines[k]), innerW);
                    if (lh < 19f) lh = 19f;
                    bh += lh + 2f;
                }
                bh += 10f;
                cardH[i] = bh;
                contentH += bh + gap;
            }

            Rect view = new Rect(px, top, pw, h);
            personaScroll = DragScroll("personaPreview", view, personaScroll, contentH);
            personaScroll = GUI.BeginScrollView(view, personaScroll,
                new Rect(0f, 0f, cardW, contentH), false, false, GUIStyle.none, GUIStyle.none);

            float y = 2f;
            for (int i = 0; i < blocks.Count; i++)
            {
                PcBlockData b = blocks[i];
                ApCard(new Rect(0f, y, cardW, cardH[i]));
                GUI.Label(new Rect(14f, y + 8f, innerW, 18f), b.title, pcBlockTitle);
                float ly = y + 8f + 18f;
                for (int k = 0; k < b.lines.Count; k++)
                {
                    float lh = pcValue.CalcHeight(new GUIContent(b.lines[k]), innerW);
                    if (lh < 19f) lh = 19f;
                    Color old = GUI.color;
                    if (b.dim) GUI.color = new Color(1f, 1f, 1f, 0.72f);
                    GUI.Label(new Rect(14f, ly, innerW, lh), b.lines[k], pcValue);
                    GUI.color = old;
                    ly += lh + 2f;
                }
                y += cardH[i] + gap;
            }
            GUI.EndScrollView();
        }

        private List<PcBlockData> PcBlocks(AssetCharacter c)
        {
            List<PcBlockData> list = new List<PcBlockData>();
            if (c == null) return list;

            PcBlockData game = new PcBlockData();
            game.title = "游戏里读到的";
            AssetCharacterData d = null;
            try { d = c.Data; } catch { }
            if (d != null)
            {
                game.lines.Add("年龄 · " + Mathf.RoundToInt(d.Age) + " 岁");


                // 特质和状态在游戏里是编号，名字要查内部字典；那本字典 mod 拿不到，
                // 所以有名字就列名字，没有就只报项数 —— 界面不做道歉。
                string tr = TraitNames(d);
                int trN = CountTraits(d);
                if (tr.Length > 0) game.lines.Add("性格特质 · " + tr);
                else game.lines.Add("性格特质 · " + (trN > 0 ? trN + " 项" : "未设置"));

                string em = EffectNames(d);
                int emN = CountActiveEffects(d);
                if (em.Length > 0) game.lines.Add("当前状态 · " + em);
                else if (emN > 0) game.lines.Add("当前状态 · " + emN + " 项");

                string re = RelationNames(d);
                if (re.Length > 0) game.lines.Add("身边的人 · " + re);
            }

            string act = CurrentActivity(c);
            if (act.Length == 0)
            {
                // 动作名同样是编号。队列里有活干就说「忙碌中」，不写「不知道」。
                bool busy = false;
                try
                {
                    busy = d != null && d.CurrentInteractionsInQueue != null
                           && d.CurrentInteractionsInQueue.Count > 0;
                }
                catch { }
                act = busy ? "忙碌中" : "空闲";
            }
            game.lines.Add("此刻 · " + act);
            list.Add(game);

            PcBlockData hand = new PcBlockData();
            hand.title = "你写的人设";
            PersonaCard pc = PersonaLoad(c);
            if (!string.IsNullOrEmpty(pc.identity)) hand.lines.Add("身份：" + pc.identity.Trim());
            if (!string.IsNullOrEmpty(pc.personality)) hand.lines.Add("性格：" + pc.personality.Trim());
            if (!string.IsNullOrEmpty(pc.speech)) hand.lines.Add("说话方式：" + pc.speech.Trim());
            if (!string.IsNullOrEmpty(pc.relation)) hand.lines.Add("和「" + RoomMe() + "」的关系：" + pc.relation.Trim());
            if (!string.IsNullOrEmpty(pc.other)) hand.lines.Add(pc.other.Trim());
            if (hand.lines.Count == 0)
            {
                hand.lines.Add("尚未填写人设");
                hand.dim = true;
            }
            list.Add(hand);

            string exText = PcExampleText(pc, c);
            if (!string.IsNullOrEmpty(exText))
            {
                PcBlockData ex = new PcBlockData();
                ex.title = "示例对话";
                string[] raw = exText.Replace("\r", "").Split('\n');
                for (int i = 0; i < raw.Length; i++)
                {
                    string t = raw[i].Trim();
                    if (t.Length > 0) ex.lines.Add(t);
                }
                list.Add(ex);
            }

            PcBlockData mem = new PcBlockData();
            mem.title = "长期记忆";
            int facts = 0, eps = 0;
            bool hasSummary = false;
            try
            {
                string dir = MemDirOf(FileKeyOf(c));
                List<MemItem> tmp = new List<MemItem>();
                string fp = Path.Combine(dir, "facts.json");
                if (File.Exists(fp)) { MemReadItems(fp, tmp); facts = tmp.Count; }
                tmp.Clear();
                string ep2 = Path.Combine(dir, "episodes.json");
                if (File.Exists(ep2)) { MemReadItems(ep2, tmp); eps = tmp.Count; }
                hasSummary = File.Exists(Path.Combine(dir, "summary.txt"));
            }
            catch { }
            if (facts + eps == 0 && !hasSummary)
            {
                mem.lines.Add("暂无长期记忆");
                mem.dim = true;
            }
            else
            {
                mem.lines.Add("已有 " + facts + " 条事实 · " + eps + " 段事件"
                              + (hasSummary ? " · 1 份历史概括" : ""));
                mem.lines.Add("对话时自动按话题检索相关记忆片段注入上下文");
                mem.dim = true;
            }
            list.Add(mem);

            PcBlockData rule = new PcBlockData();
            rule.title = "说话规则（每次都会带上）";
            // 直接取真正发给模型的那份，避免"看到的规则"和"实际规则"两套
            string[] rl = ReplyRules(string.IsNullOrEmpty(pcEdit.example)).Replace("\r", "").Split('\n');
            for (int i = 0; i < rl.Length; i++)
            {
                string t = rl[i].Trim();
                if (t.Length == 0 || t.StartsWith("【")) continue;
                rule.lines.Add(t);
            }
            rule.dim = true;
            list.Add(rule);

            return list;
        }
    }
}
