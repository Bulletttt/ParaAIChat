// WalletPage.cs —— 微信零钱钱包（page = 29）与私聊双向红包/转账系统
// 1) 实时联动游戏内家庭资金 MoneyManager.Instance.Money / ChangeMoney(..., showUI: true)
// 2) 不改动 ChatMsg 既有存档结构体：红包消息以 [[RP|金额|留言|状态]] 编码存在 ChatMsg.text 中
//    状态：0 = 未领取，1 = 已领取，2 = 已退回
// 3) 玩家可在私聊点击左侧「￥」按钮发红包；市民也可在回复里主动发出 [红包:金额:留言]，点击气泡即可入账。

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx.Configuration;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        private ConfigEntry<bool> cfgWalletLinkGame;

        private class WalletTxn
        {
            public string who = "";
            public int amount = 0;        // 正=收入，负=支出
            public string note = "";
            public string time = "";
        }

        private readonly List<WalletTxn> walletTxns = new List<WalletTxn>();
        private int walletLocalBalance = 5000;
        private bool walletLoaded = false;
        private Vector2 walletScroll;

        // 私聊发红包弹窗状态
        private bool rpSheetOpen = false;
        private string rpAmtBuf = "50";
        private string rpNoteBuf = "拿去买奶茶";
        private string rpErr = "";

        // 群聊发拼手气红包弹窗状态
        private bool grpSheetOpen = false;
        private string grpAmtBuf = "100";
        private string grpNoteBuf = "请大家喝奶茶";
        private string grpErr = "";

        private void InitWalletCfg()
        {
            if (cfgWalletLinkGame == null)
                cfgWalletLinkGame = Config.Bind("Wallet", "LinkGameMoney", true,
                    "微信零钱与游戏家庭资金实时联动（发红包扣钱、领红包加钱）");
        }

        private bool WalletLinkGameOn
        {
            get { InitWalletCfg(); return cfgWalletLinkGame.Value; }
        }

        private string WalletPath()
        {
            return Path.Combine(DataRoot, "wallet_log.json");
        }

        private void WalletEnsureLoaded()
        {
            if (walletLoaded) return;
            walletLoaded = true;
            walletTxns.Clear();
            try
            {
                string p = WalletPath();
                if (!File.Exists(p)) return;
                JObject o = JObject.Parse(File.ReadAllText(p, Encoding.UTF8));
                if (o["localBalance"] != null) walletLocalBalance = (int)o["localBalance"];
                JArray arr = o["txns"] as JArray;
                if (arr != null)
                {
                    for (int i = 0; i < arr.Count; i++)
                    {
                        JObject to = arr[i] as JObject;
                        if (to == null) continue;
                        WalletTxn tx = new WalletTxn();
                        tx.who = to["who"] == null ? "" : (string)to["who"];
                        tx.amount = to["amount"] == null ? 0 : (int)to["amount"];
                        tx.note = to["note"] == null ? "" : (string)to["note"];
                        tx.time = to["time"] == null ? "" : (string)to["time"];
                        walletTxns.Add(tx);
                    }
                }
            }
            catch (Exception e) { Logger.LogWarning("[WALLET] load: " + e.Message); }
        }

        private void WalletSave()
        {
            try
            {
                JObject o = new JObject();
                o["localBalance"] = walletLocalBalance;
                JArray arr = new JArray();
                for (int i = 0; i < walletTxns.Count && i < 100; i++)
                {
                    JObject to = new JObject();
                    to["who"] = walletTxns[i].who ?? "";
                    to["amount"] = walletTxns[i].amount;
                    to["note"] = walletTxns[i].note ?? "";
                    to["time"] = walletTxns[i].time ?? "";
                    arr.Add(to);
                }
                o["txns"] = arr;
                WriteJsonAtomic(WalletPath(), o.ToString());
            }
            catch (Exception e) { Logger.LogWarning("[WALLET] save: " + e.Message); }
        }

        private int WalletBalance()
        {
            WalletEnsureLoaded();
            if (WalletLinkGameOn)
            {
                try
                {
                    if (MoneyManager.Instance != null) return MoneyManager.Instance.Money;
                }
                catch { }
            }
            return walletLocalBalance;
        }

        private bool WalletApplyDelta(int delta, string who, string note, out string err)
        {
            err = "";
            WalletEnsureLoaded();
            if (delta == 0) return true;

            if (delta < 0 && WalletBalance() + delta < 0)
            {
                err = "余额不足（当前 §" + WalletBalance() + "）";
                return false;
            }

            bool usedGame = false;
            if (WalletLinkGameOn)
            {
                try
                {
                    if (MoneyManager.Instance != null)
                    {
                        MoneyManager.Instance.ChangeMoney(delta, 0, "ParaAIChatWallet", "", 0, true);
                        usedGame = true;
                    }
                }
                catch (Exception e) { Logger.LogWarning("[WALLET] ChangeMoney fail: " + e.Message); }
            }
            if (!usedGame) walletLocalBalance += delta;

            WalletTxn tx = new WalletTxn();
            tx.who = string.IsNullOrEmpty(who) ? "市民" : who;
            tx.amount = delta;
            tx.note = note ?? "";
            tx.time = DateTime.Now.ToString("MM-dd HH:mm");
            walletTxns.Insert(0, tx);
            if (walletTxns.Count > 100) walletTxns.RemoveRange(100, walletTxns.Count - 100);
            WalletSave();

            string sign = delta > 0 ? ("+§" + delta) : ("-§" + (-delta));
            Color col = delta > 0 ? C(0.16f, 0.78f, 0.56f) : C(0.96f, 0.56f, 0.22f);
            FbPushToast((delta > 0 ? "收到红包 · " : "发出红包 · ") + tx.who + " " + sign,
                string.IsNullOrEmpty(tx.note) ? (usedGame ? "已同步游戏家庭资金" : "已更新微信零钱") : tx.note, col);
            Logger.LogInfo("[WALLET] " + sign + " who=" + tx.who + " note=" + tx.note + " game=" + usedGame);
            return true;
        }

        // ================= 红包消息编解码（兼容 ChatMsg.text） =================

        private static bool IsRedPacket(string text)
        {
            return !string.IsNullOrEmpty(text) && text.StartsWith("[[RP|", StringComparison.Ordinal) && text.EndsWith("]]", StringComparison.Ordinal);
        }

        private static bool TryParseRedPacket(string text, out int amt, out string note, out int state)
        {
            amt = 0; note = ""; state = 0;
            if (!IsRedPacket(text)) return false;
            string inner = text.Substring(5, text.Length - 7);
            string[] parts = inner.Split('|');
            if (parts.Length < 3) return false;
            if (!int.TryParse(parts[0], out amt)) return false;
            note = parts[1];
            int.TryParse(parts[2], out state);
            return amt > 0;
        }

        private static string FormatRedPacket(int amt, string note, int state)
        {
            string cleanNote = (note ?? "").Replace("|", " ").Replace("]", "").Replace("[", "").Trim();
            if (cleanNote.Length == 0) cleanNote = "恭喜发财，大吉大利";
            return "[[RP|" + Mathf.Clamp(amt, 1, 99999) + "|" + cleanNote + "|" + state + "]]";
        }

        private static string RedPacketToPromptText(string text, bool mine)
        {
            int amt, state; string note;
            if (!TryParseRedPacket(text, out amt, out note, out state)) return text;
            string stStr = state == 1 ? "（已领取）" : (state == 2 ? "（已退回）" : "");
            if (mine) return "（给你发了一个 " + amt + " 模拟币的微信红包，留言：「" + note + "」" + stStr + "）";
            return "（发了一个 " + amt + " 模拟币的微信红包，留言：「" + note + "」" + stStr + "）";
        }

        // 解析 AI 回复中的 [红包:金额:留言] / [微信红包:§50:留言] / [红包:5.20元:留言] / [转账:金额 留言] 等多种写法
        private static bool TryParseAiRedPacketLine(string line, out int amt, out string note)
        {
            amt = 0; note = "";
            if (string.IsNullOrEmpty(line)) return false;
            Match m = Regex.Match(line.Trim(),
                @"^[\[【](?:微信|拼手气)?(?:红包|转账)\s*[:：\s]\s*[§￥¥\$]?\s*(\d{1,5}(?:\.\d{1,2})?)\s*(?:元|块|模拟币|币|rmb|cny)?(?:\s*[:：,，|\-\s]\s*([^\]】]+))?[\]】]$",
                RegexOptions.IgnoreCase);
            if (!m.Success) return false;
            double dv;
            if (!double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out dv)) return false;
            amt = Mathf.Clamp(Mathf.RoundToInt((float)dv), 1, 2000);
            note = m.Groups[2].Success ? m.Groups[2].Value.Trim() : "拿去花";
            if (note.Length == 0) note = "拿去花";
            return amt > 0;
        }

        // 市民回复后，自动结算你刚发出的未领取红包（对方嘴硬不要/退回/让收回去则原路退款，否则标记已领取）
        private void AutoSettleMyRedPackets(AssetCharacter who, string aiReply)
        {
            if (who == null || chat == null || chat.Count == 0) return;
            string r = (aiReply ?? "").Trim();
            bool declined = r.Contains("退回") || r.Contains("退给你") || r.Contains("还给你")
                         || r.Contains("不能收") || r.Contains("不收") || r.Contains("收回去")
                         || r.Contains("拿回去") || r.Contains("谁要你") || r.Contains("不要你")
                         || r.Contains("别给我发") || r.Contains("不用给我") || r.Contains("不需要")
                         || r.Contains("自己留着") || r.Contains("不缺钱") || r.Contains("钱多烧的");

            bool changed = false;
            for (int i = chat.Count - 1; i >= 0 && i >= chat.Count - 8; i--)
            {
                if (!chat[i].mine) continue;
                int amt, state; string note;
                if (TryParseRedPacket(chat[i].text, out amt, out note, out state) && state == 0)
                {
                    if (declined)
                    {
                        chat[i].text = FormatRedPacket(amt, note, 2);
                        string dummy;
                        WalletApplyDelta(amt, NameOf(who), "红包被退回", out dummy);
                    }
                    else
                    {
                        chat[i].text = FormatRedPacket(amt, note, 1);
                    }
                    changed = true;
                }
            }
            if (changed) SaveChat();
        }

        // ================= 微信同款「开红包」大红包预览弹窗 =================
        private bool rpModalOpen = false;
        private bool rpModalIsGroup = false;
        private int rpModalIdx = -1;

        private void CloseRedPacketModal()
        {
            rpModalOpen = false;
            rpModalIdx = -1;
        }

        // 玩家点击私聊红包气泡：打开微信同款大红包（完整展示备注，未领时点「開」才入账）
        private bool TryClickRedPacket(int idx)
        {
            if (idx < 0 || idx >= chat.Count) return false;
            int amt, state; string note;
            if (!TryParseRedPacket(chat[idx].text, out amt, out note, out state)) return false;
            rpModalOpen = true;
            rpModalIsGroup = false;
            rpModalIdx = idx;
            msgMenu = -1;
            return true;
        }

        private void ClaimRedPacketNow(int idx)
        {
            if (idx < 0 || idx >= chat.Count) return;
            ChatMsg m = chat[idx];
            int amt, state; string note;
            if (!TryParseRedPacket(m.text, out amt, out note, out state)) return;
            if (!m.mine && state == 0)
            {
                string err;
                string whoName = chatWith != null ? NameOf(chatWith) : "市民";
                if (WalletApplyDelta(amt, whoName, note, out err))
                {
                    m.text = FormatRedPacket(amt, note, 1);
                    SaveChat();
                }
            }
        }

        private void DrawRedPacketOpenModal(float top, bool isGroup)
        {
            ApBg();
            BuildAppUi();

            int amt = 0, state = 0;
            string note = "", sum = "", senderName = "";
            bool isMine = false;
            AssetCharacter senderChar = null;

            if (!isGroup)
            {
                if (rpModalIdx < 0 || rpModalIdx >= chat.Count) { CloseRedPacketModal(); return; }
                ChatMsg m = chat[rpModalIdx];
                if (!TryParseRedPacket(m.text, out amt, out note, out state)) { CloseRedPacketModal(); return; }
                isMine = m.mine;
                senderChar = isMine ? null : chatWith;
                senderName = isMine ? MeName : (chatWith != null ? NameOf(chatWith) : "市民");
            }
            else
            {
                if (rpModalIdx < 0 || rpModalIdx >= gcLines.Count) { CloseRedPacketModal(); return; }
                GcLine l = gcLines[rpModalIdx];
                if (!TryParseGroupRedPacket(l.text, out amt, out note, out state, out sum)) { CloseRedPacketModal(); return; }
                isMine = l.mine;
                senderName = string.IsNullOrEmpty(l.who) ? "市民" : l.who;
                senderChar = isMine ? null : RoomCharOf(senderName);
            }

            bool canOpen = !isMine && state == 0;
            float cw = Mathf.Min(PW - 44f, 296f);
            float ch = 396f;
            float cx = PanelRect.x + (PW - cw) * 0.5f;
            float cy = top + Mathf.Max(22f, (H - (top - PanelRect.y) - ch - 62f) * 0.42f);
            Rect card = new Rect(cx, cy, cw, ch);

            // 经典微信红底 + 顶部浅一点的红金封盖
            Color deepRed = C(0.840f, 0.255f, 0.215f);
            Color topFlap = C(0.910f, 0.315f, 0.255f);
            Color gold = C(0.975f, 0.855f, 0.560f);
            Color goldSoft = new Color(gold.r, gold.g, gold.b, 0.85f);

            ApFill(card, 20f, deepRed);
            ApFill(new Rect(card.x, card.y, card.width, canOpen ? 236f : 196f), 20f, topFlap);
            // 细金边分隔线
            ApFill(new Rect(card.x + 18f, card.y + (canOpen ? 235f : 195f), card.width - 36f, 1.5f), 1f, new Color(gold.r, gold.g, gold.b, 0.35f));

            // 发送者头像 + 标题
            float avD = 42f;
            Rect avR = new Rect(card.x + (card.width - avD) * 0.5f, card.y + 26f, avD, avD);
            ApFill(new Rect(avR.x - 2f, avR.y - 2f, avD + 4f, avD + 4f), (avD + 4f) * 0.5f, gold);
            if (isMine || senderChar == null) DrawWxAvatar(avR, null, senderName);
            else WxAvatarCircle(avR, senderChar, topFlap);

            GUI.Label(new Rect(card.x + 16f, avR.yMax + 10f, card.width - 32f, 22f),
                senderName + (isGroup ? " 的拼手气红包" : " 的红包"),
                St(13, gold, TextAnchor.MiddleCenter, true));

            // 完整多行备注（彻底告别截断！）
            GUIStyle noteSt = St(15, Color.white, TextAnchor.UpperCenter, true);
            noteSt.wordWrap = true;
            float noteTop = avR.yMax + 38f;
            float noteMaxH = canOpen ? 92f : 72f;
            GUI.Label(new Rect(card.x + 20f, noteTop, card.width - 40f, noteMaxH), note, noteSt);

            if (canOpen)
            {
                // 居中大号金色圆形「開」按钮
                float btnD = 82f;
                Rect openR = new Rect(card.x + (card.width - btnD) * 0.5f, card.y + 195f, btnD, btnD);
                ApFill(new Rect(openR.x - 3f, openR.y - 3f, btnD + 6f, btnD + 6f), (btnD + 6f) * 0.5f, new Color(0.75f, 0.55f, 0.22f, 0.65f));
                ApFill(openR, btnD * 0.5f, gold);
                GUI.Label(openR, "開", St(30, C(0.32f, 0.19f, 0.06f), TextAnchor.MiddleCenter, true));
                if (GUI.Button(openR, GUIContent.none, GUIStyle.none))
                {
                    if (isGroup) ClaimGroupRedPacketNow(rpModalIdx);
                    else ClaimRedPacketNow(rpModalIdx);
                }
                GUI.Label(new Rect(card.x + 16f, openR.yMax + 18f, card.width - 32f, 20f),
                    "点击「開」领取并转入微信零钱", St(11, goldSoft, TextAnchor.MiddleCenter, false));
            }
            else
            {
                // 已领取 / 我发出的 / 已退回：展示金额与状态明细
                string stText = (state == 2) ? "红包已退回"
                    : (isGroup ? (isMine ? "拼手气红包 · 已被抢完" : "已存入微信零钱")
                    : (state == 1 ? "已存入微信零钱" : "等待对方领取"));
                GUI.Label(new Rect(card.x + 16f, card.y + 214f, card.width - 32f, 40f),
                    "§ " + amt, St(28, gold, TextAnchor.MiddleCenter, true));
                GUI.Label(new Rect(card.x + 16f, card.y + 256f, card.width - 32f, 20f),
                    stText, St(11, goldSoft, TextAnchor.MiddleCenter, false));

                if (isGroup && !string.IsNullOrEmpty(sum))
                {
                    GUIStyle sSt = St(11, Color.white, TextAnchor.UpperCenter, false);
                    sSt.wordWrap = true;
                    GUI.Label(new Rect(card.x + 18f, card.y + 284f, card.width - 36f, 88f), sum, sSt);
                }
            }

            // 底部圆形关闭按钮
            float closeD = 36f;
            Rect closeR = new Rect(PanelRect.x + (PW - closeD) * 0.5f, card.yMax + 18f, closeD, closeD);
            ApFill(closeR, closeD * 0.5f, darkMode ? new Color(1f, 1f, 1f, 0.14f) : new Color(0f, 0f, 0f, 0.10f));
            GUI.Label(closeR, "✕", St(15, WxInk, TextAnchor.MiddleCenter, true));
            if (GUI.Button(closeR, GUIContent.none, GUIStyle.none))
                CloseRedPacketModal();
        }

        // ================= 私聊红包卡片渲染与发红包弹窗 =================

        private const float RP_CARD_W = 218f;
        private const float RP_CARD_H = 76f;

        private static string FitSingleLine(string text, GUIStyle st, float maxW)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string s = text.Replace("\r", " ").Replace("\n", " ").Trim();
            if (st == null || maxW <= 12f) return s;
            if (st.CalcSize(new GUIContent(s)).x <= maxW) return s;
            int lo = 0, hi = s.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (st.CalcSize(new GUIContent(s.Substring(0, mid) + "…")).x <= maxW) lo = mid;
                else hi = mid - 1;
            }
            return (lo > 0 ? s.Substring(0, lo) : "") + "…";
        }

        private void DrawRedPacketBubble(Rect r, ChatMsg m)
        {
            int amt, state; string note;
            if (!TryParseRedPacket(m.text, out amt, out note, out state)) return;

            bool active = (state == 0);
            Color topCol = active ? C(0.980f, 0.560f, 0.200f) : C(0.960f, 0.720f, 0.480f);
            Color botCol = darkMode ? C(0.18f, 0.17f, 0.19f) : Color.white;
            if (!active) topCol = Color.Lerp(topCol, WxFloat, darkMode ? 0.35f : 0.25f);

            // 外框与主体
            ApFill(r, 12f, topCol);
            // 底部白色/深色状态条
            Rect foot = new Rect(r.x, r.yMax - 20f, r.width, 20f);
            ApFill(foot, 0f, botCol);
            // 左上红包封口图标
            Rect ic = new Rect(r.x + 12f, r.y + 11f, 34f, 34f);
            ApFill(ic, 8f, active ? C(0.880f, 0.250f, 0.200f) : C(0.760f, 0.420f, 0.360f));
            GUI.Label(ic, "￥", St(16, C(1.0f, 0.88f, 0.48f), TextAnchor.MiddleCenter, true));

            // 留言与金额（单行按实际像素宽度精确截断末尾加「…」，绝不折行把上半截字挤出顶边）
            GUIStyle noteSt = St(13, Color.white, TextAnchor.MiddleLeft, false);
            noteSt.clipping = TextClipping.Clip;
            float noteW = r.width - 64f;
            GUI.Label(new Rect(r.x + 54f, r.y + 9f, noteW, 20f),
                FitSingleLine(note, noteSt, noteW), noteSt);
            string subLine = "§ " + amt + (state == 1 ? " · 已领取" : (state == 2 ? " · 已退回" : (m.mine ? " · 等待领取" : " · 点击领取")));
            GUI.Label(new Rect(r.x + 54f, r.y + 30f, noteW, 16f),
                subLine, St(11, new Color(1f, 1f, 1f, 0.90f), TextAnchor.MiddleLeft, false));

            // 底部标签
            GUI.Label(new Rect(r.x + 12f, foot.y, r.width - 24f, foot.height),
                "微信红包", St(10, WxSub, TextAnchor.MiddleLeft, false));
        }

        // ================= 群聊拼手气红包（[[GRP|总额|留言|状态|手气结果]]） =================

        private static bool IsGroupRedPacket(string text)
        {
            return !string.IsNullOrEmpty(text) && text.StartsWith("[[GRP|", StringComparison.Ordinal) && text.EndsWith("]]", StringComparison.Ordinal);
        }

        private static bool TryParseGroupRedPacket(string text, out int amt, out string note, out int state, out string summary)
        {
            amt = 0; note = ""; state = 0; summary = "";
            if (!IsGroupRedPacket(text)) return false;
            string inner = text.Substring(6, text.Length - 8);
            string[] parts = inner.Split('|');
            if (parts.Length < 3) return false;
            if (!int.TryParse(parts[0], out amt)) return false;
            note = parts[1];
            int.TryParse(parts[2], out state);
            if (parts.Length >= 4) summary = parts[3];
            return amt > 0;
        }

        private static string FormatGroupRedPacket(int amt, string note, int state, string summary)
        {
            string cleanNote = (note ?? "").Replace("|", " ").Replace("]", "").Replace("[", "").Trim();
            if (cleanNote.Length == 0) cleanNote = "恭喜发财，大吉大利";
            string cleanSum = (summary ?? "").Replace("|", " ").Replace("]", "").Replace("[", "").Trim();
            return "[[GRP|" + Mathf.Clamp(amt, 1, 99999) + "|" + cleanNote + "|" + state + "|" + cleanSum + "]]";
        }

        private static string GroupRedPacketToPromptText(string text)
        {
            int amt, state; string note, sum;
            if (!TryParseGroupRedPacket(text, out amt, out note, out state, out sum)) return text;
            if (!string.IsNullOrEmpty(sum))
                return "（发了一个 §" + amt + " 拼手气群红包，留言：「" + note + "」。抢红包结果：" + sum + "）";
            return "（发了一个 §" + amt + " 拼手气群红包，留言：「" + note + "」）";
        }

        // 微信同款二倍均值法拼手气算法（C# 直接算好，不让 AI 自己算账）
        private string ComputeLuckyGroupSplit(int totalAmt, List<AssetCharacter> recipients)
        {
            if (recipients == null || recipients.Count == 0) return "";
            int n = recipients.Count;
            int total = Mathf.Max(totalAmt, n);
            int[] shares = new int[n];
            int remain = total;
            for (int i = 0; i < n; i++)
            {
                if (i == n - 1) { shares[i] = remain; break; }
                int left = n - i;
                int maxPick = Mathf.Max(1, Mathf.Min(remain - (left - 1), (remain * 2) / left));
                int v = UnityEngine.Random.Range(1, maxPick + 1);
                shares[i] = v;
                remain -= v;
            }
            int bestIdx = 0;
            for (int i = 1; i < n; i++) if (shares[i] > shares[bestIdx]) bestIdx = i;

            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < n; i++)
            {
                if (i > 0) sb.Append("、");
                sb.Append(NameOf(recipients[i])).Append(" §").Append(shares[i]);
                if (n >= 2 && i == bestIdx) sb.Append("(手气最佳)");
            }
            return sb.ToString();
        }

        private float GroupRedPacketHeight(string text)
        {
            int amt, state; string note, sum;
            if (!TryParseGroupRedPacket(text, out amt, out note, out state, out sum)) return RP_CARD_H;
            if (string.IsNullOrEmpty(sum)) return RP_CARD_H;
            GUIStyle sumSt = St(10, WxSub, TextAnchor.UpperLeft, true);
            float sh = sumSt.CalcHeight(new GUIContent(sum), RP_CARD_W - 4f);
            return RP_CARD_H + 5f + Mathf.Max(16f, sh);
        }

        private void DrawGroupRedPacketBubble(Rect r, GcLine l)
        {
            int amt, state; string note, sum;
            if (!TryParseGroupRedPacket(l.text, out amt, out note, out state, out sum)) return;

            bool active = (!l.mine && state == 0);
            Rect cardR = new Rect(r.x, r.y, RP_CARD_W, RP_CARD_H);
            Color topCol = active ? C(0.980f, 0.560f, 0.200f) : C(0.960f, 0.720f, 0.480f);
            Color botCol = darkMode ? C(0.18f, 0.17f, 0.19f) : Color.white;
            if (!active) topCol = Color.Lerp(topCol, WxFloat, darkMode ? 0.35f : 0.25f);

            ApFill(cardR, 12f, topCol);
            Rect foot = new Rect(cardR.x, cardR.yMax - 20f, cardR.width, 20f);
            ApFill(foot, 0f, botCol);

            Rect ic = new Rect(cardR.x + 12f, cardR.y + 11f, 34f, 34f);
            ApFill(ic, 8f, active ? C(0.880f, 0.250f, 0.200f) : C(0.760f, 0.420f, 0.360f));
            GUI.Label(ic, "拼", St(15, C(1.0f, 0.88f, 0.48f), TextAnchor.MiddleCenter, true));

            GUIStyle gNoteSt = St(13, Color.white, TextAnchor.MiddleLeft, false);
            gNoteSt.clipping = TextClipping.Clip;
            float gNoteW = cardR.width - 64f;
            GUI.Label(new Rect(cardR.x + 54f, cardR.y + 9f, gNoteW, 20f),
                FitSingleLine(note, gNoteSt, gNoteW), gNoteSt);
            string subLine = "§ " + amt + (active ? " · 点击拼手气" : (l.mine ? " · 已被抢完" : " · 已领取"));
            GUI.Label(new Rect(cardR.x + 54f, cardR.y + 30f, gNoteW, 16f),
                subLine, St(11, new Color(1f, 1f, 1f, 0.90f), TextAnchor.MiddleLeft, false));

            GUI.Label(new Rect(cardR.x + 12f, foot.y, cardR.width - 24f, foot.height),
                "微信拼手气红包", St(10, WxSub, TextAnchor.MiddleLeft, false));

            if (!string.IsNullOrEmpty(sum))
            {
                GUIStyle sumSt = St(10, WxSub, TextAnchor.UpperLeft, true);
                float sh = Mathf.Max(16f, sumSt.CalcHeight(new GUIContent(sum), RP_CARD_W - 4f));
                GUI.Label(new Rect(r.x + 2f, cardR.yMax + 4f, RP_CARD_W - 4f, sh + 2f), sum, sumSt);
            }
        }

        // 玩家点击群聊红包气泡：打开微信同款大红包预览，点「開」后再按拼手气算法结算入账
        private bool TryClickGroupRedPacket(int idx)
        {
            if (idx < 0 || idx >= gcLines.Count) return false;
            int amt, state; string note, sum;
            if (!TryParseGroupRedPacket(gcLines[idx].text, out amt, out note, out state, out sum)) return false;
            rpModalOpen = true;
            rpModalIsGroup = true;
            rpModalIdx = idx;
            gcLineMenu = -1;
            return true;
        }

        private void ClaimGroupRedPacketNow(int idx)
        {
            if (idx < 0 || idx >= gcLines.Count) return;
            GcLine l = gcLines[idx];
            int amt, state; string note, sum;
            if (!TryParseGroupRedPacket(l.text, out amt, out note, out state, out sum)) return;
            if (!l.mine && state == 0)
            {
                // 收集所有抢红包的人：「你」 + 群里其他成员（排除发红包的市民与已绑定本人）
                List<string> grabbers = new List<string>();
                grabbers.Add("你");
                GroupDef g = GroupFind(roomId);
                if (g != null && g.members != null)
                {
                    for (int i = 0; i < g.members.Count; i++)
                    {
                        AssetCharacter mc = RoomCharOf(g.members[i]);
                        if (mc != null && IsBoundSelf(mc)) continue;
                        string mn = mc != null ? NameOf(mc) : g.members[i];
                        if (string.IsNullOrEmpty(mn) || mn == l.who) continue;
                        if (!grabbers.Contains(mn)) grabbers.Add(mn);
                    }
                }
                else
                {
                    for (int i = 0; i < gcPick.Count; i++)
                    {
                        AssetCharacter mc = gcPick[i];
                        if (mc == null || IsBoundSelf(mc)) continue;
                        string mn = NameOf(mc);
                        if (string.IsNullOrEmpty(mn) || mn == l.who) continue;
                        if (!grabbers.Contains(mn)) grabbers.Add(mn);
                    }
                }

                // 按拼手气算法把总额完整分给所有抢红包的人（每人至少 1）
                int n = grabbers.Count;
                if (amt < n) n = Mathf.Max(1, amt);
                int[] shares = new int[n];
                int rem = amt;
                for (int i = 0; i < n; i++)
                {
                    if (i == n - 1) shares[i] = rem;
                    else
                    {
                        int left = n - i;
                        int hi = Mathf.Max(1, Mathf.Min(rem - (left - 1), (rem * 2) / left));
                        int got = UnityEngine.Random.Range(1, hi + 1);
                        shares[i] = got;
                        rem -= got;
                    }
                }

                int myShare = shares[0];
                int bestIdx = 0;
                for (int i = 1; i < n; i++) if (shares[i] > shares[bestIdx]) bestIdx = i;

                string err;
                if (WalletApplyDelta(myShare, l.who, "群红包:" + note, out err))
                {
                    StringBuilder sb = new StringBuilder();
                    for (int i = 0; i < n; i++)
                    {
                        if (i > 0) sb.Append("、");
                        sb.Append(grabbers[i]).Append(" §").Append(shares[i]);
                        if (n >= 2 && i == bestIdx) sb.Append("(手气最佳)");
                    }
                    l.text = FormatGroupRedPacket(amt, note, 1, sb.ToString());
                    SaveGroupChat();
                }
            }
        }

        private void DrawGroupRedPacketSheet(float px, float pw, float bottomY)
        {
            if (!grpSheetOpen) return;
            float sh = 204f;
            float sy = bottomY - sh - 8f;
            Rect box = new Rect(px, sy, pw, sh);
            ApFill(new Rect(box.x - 1f, box.y - 1f, box.width + 2f, box.height + 2f), 15f, WxLine);
            ApFill(box, 14f, WxFloat);

            GUI.Label(new Rect(box.x + 14f, box.y + 10f, 130f, 20f), "发拼手气群红包", St(13, WxInk, TextAnchor.MiddleLeft, true));
            GUI.Label(new Rect(box.x + 136f, box.y + 10f, box.width - 172f, 20f),
                "余额 §" + WalletBalance(), St(11, WxSub, TextAnchor.MiddleRight, false));
            Rect clR = new Rect(box.xMax - 30f, box.y + 8f, 22f, 22f);
            IcDraw(new Rect(clR.x + 4f, clR.y + 4f, 14f, 14f), "x", WxSub);
            if (GUI.Button(clR, GUIContent.none, GUIStyle.none)) { grpSheetOpen = false; grpErr = ""; return; }

            int[] presets = new int[] { 50, 100, 200, 520, 888 };
            float cw = (box.width - 28f - 4 * 6f) / 5f;
            float py = box.y + 38f;
            for (int i = 0; i < presets.Length; i++)
            {
                Rect pr = new Rect(box.x + 14f + i * (cw + 6f), py, cw, 26f);
                bool sel = (grpAmtBuf == presets[i].ToString());
                ApFill(pr, 13f, sel ? C(0.96f, 0.44f, 0.20f) : WxCardBg2());
                GUI.Label(pr, "§" + presets[i], St(11, sel ? Color.white : WxInk, TextAnchor.MiddleCenter, sel));
                if (GUI.Button(pr, GUIContent.none, GUIStyle.none)) { grpAmtBuf = presets[i].ToString(); grpErr = ""; }
            }

            float fy = py + 34f;
            Rect amtR = new Rect(box.x + 14f, fy, 84f, 32f);
            ApField(amtR, 10f, false);
            grpAmtBuf = GUI.TextField(new Rect(amtR.x + 8f, amtR.y + 4f, amtR.width - 16f, 24f), grpAmtBuf ?? "", 6, sInput);

            Rect noteR = new Rect(amtR.xMax + 8f, fy, box.width - 28f - 92f, 32f);
            ApField(noteR, 10f, false);
            ApGhostTx(new Rect(noteR.x + 8f, noteR.y + 4f, noteR.width - 16f, 24f), "红包留言…", grpNoteBuf);
            grpNoteBuf = GUI.TextField(new Rect(noteR.x + 8f, noteR.y + 4f, noteR.width - 16f, 24f), grpNoteBuf ?? "", 24, sInput);

            if (!string.IsNullOrEmpty(grpErr))
                GUI.Label(new Rect(box.x + 14f, fy + 36f, box.width - 28f, 16f), grpErr, St(11, C(0.92f, 0.28f, 0.30f), TextAnchor.MiddleLeft, false));

            Rect goR = new Rect(box.x + 14f, box.yMax - 46f, box.width - 28f, 34f);
            ApFill(goR, 17f, C(0.94f, 0.36f, 0.22f));
            GUI.Label(goR, "塞钱进群红包（" + gcPick.Count + " 人抢）", St(13, Color.white, TextAnchor.MiddleCenter, true));
            if (GUI.Button(goR, GUIContent.none, GUIStyle.none))
                SendGroupRedPacket();
        }

        private void SendGroupRedPacket()
        {
            if (roomBusy || string.IsNullOrEmpty(roomId)) return;
            if (gcPick.Count == 0) { grpErr = "群里没有在线成员"; return; }
            int amt;
            if (!int.TryParse((grpAmtBuf ?? "").Trim(), out amt) || amt < gcPick.Count)
            {
                grpErr = "总金额至少为 §" + gcPick.Count;
                return;
            }
            string note = (grpNoteBuf ?? "").Trim();
            if (note.Length == 0) note = "请大家喝奶茶";

            GroupDef g = GroupFind(roomId);
            string gName = g != null ? g.name : "群聊";
            string err;
            if (!WalletApplyDelta(-amt, gName, "群红包:" + note, out err))
            {
                grpErr = err;
                return;
            }

            string splitSummary = ComputeLuckyGroupSplit(amt, gcPick);
            GcLine l = new GcLine();
            l.who = RoomMe();
            l.mine = true;
            l.text = FormatGroupRedPacket(amt, note, 1, splitSummary);
            l.at = RoomNow();
            gcLines.Add(l);
            grpSheetOpen = false;
            grpErr = "";
            roomErr = "";
            roomToBottom = true;
            SaveGroupChat();

            if (g != null && g.mode == 2) return;
            TriggerOrQueueGroupReply(GroupRedPacketToPromptText(l.text));
        }

        private void DrawChatRedPacketSheet(float px, float pw, float bottomY)
        {
            if (!rpSheetOpen) return;
            float sh = 204f;
            float sy = bottomY - sh - 8f;
            Rect box = new Rect(px, sy, pw, sh);
            ApFill(new Rect(box.x - 1f, box.y - 1f, box.width + 2f, box.height + 2f), 15f, WxLine);
            ApFill(box, 14f, WxFloat);

            GUI.Label(new Rect(box.x + 14f, box.y + 10f, 120f, 20f), "发微信红包", St(13, WxInk, TextAnchor.MiddleLeft, true));
            GUI.Label(new Rect(box.x + 130f, box.y + 10f, box.width - 166f, 20f),
                "余额 §" + WalletBalance(), St(11, WxSub, TextAnchor.MiddleRight, false));
            Rect clR = new Rect(box.xMax - 30f, box.y + 8f, 22f, 22f);
            IcDraw(new Rect(clR.x + 4f, clR.y + 4f, 14f, 14f), "x", WxSub);
            if (GUI.Button(clR, GUIContent.none, GUIStyle.none)) { rpSheetOpen = false; rpErr = ""; return; }

            // 快捷金额胶囊
            int[] presets = new int[] { 20, 50, 100, 200, 520 };
            float cw = (box.width - 28f - 4 * 6f) / 5f;
            float py = box.y + 38f;
            for (int i = 0; i < presets.Length; i++)
            {
                Rect pr = new Rect(box.x + 14f + i * (cw + 6f), py, cw, 26f);
                bool sel = (rpAmtBuf == presets[i].ToString());
                ApFill(pr, 13f, sel ? C(0.96f, 0.44f, 0.20f) : WxCardBg2());
                GUI.Label(pr, "§" + presets[i], St(11, sel ? Color.white : WxInk, TextAnchor.MiddleCenter, sel));
                if (GUI.Button(pr, GUIContent.none, GUIStyle.none)) { rpAmtBuf = presets[i].ToString(); rpErr = ""; }
            }

            // 自定义金额 + 留言
            float fy = py + 34f;
            Rect amtR = new Rect(box.x + 14f, fy, 84f, 32f);
            ApField(amtR, 10f, false);
            rpAmtBuf = GUI.TextField(new Rect(amtR.x + 8f, amtR.y + 4f, amtR.width - 16f, 24f), rpAmtBuf ?? "", 6, sInput);

            Rect noteR = new Rect(amtR.xMax + 8f, fy, box.width - 28f - 92f, 32f);
            ApField(noteR, 10f, false);
            ApGhostTx(new Rect(noteR.x + 8f, noteR.y + 4f, noteR.width - 16f, 24f), "红包留言…", rpNoteBuf);
            rpNoteBuf = GUI.TextField(new Rect(noteR.x + 8f, noteR.y + 4f, noteR.width - 16f, 24f), rpNoteBuf ?? "", 24, sInput);

            if (!string.IsNullOrEmpty(rpErr))
                GUI.Label(new Rect(box.x + 14f, fy + 36f, box.width - 28f, 16f), rpErr, St(11, C(0.92f, 0.28f, 0.30f), TextAnchor.MiddleLeft, false));

            // 发送按钮
            Rect goR = new Rect(box.x + 14f, box.yMax - 46f, box.width - 28f, 34f);
            ApFill(goR, 17f, C(0.94f, 0.36f, 0.22f));
            GUI.Label(goR, "塞钱进红包", St(13, Color.white, TextAnchor.MiddleCenter, true));
            if (GUI.Button(goR, GUIContent.none, GUIStyle.none))
            {
                SendRedPacketFromChat();
            }
        }

        private void SendRedPacketFromChat()
        {
            if (sending || chatWith == null) return;
            int amt;
            if (!int.TryParse((rpAmtBuf ?? "").Trim(), out amt) || amt <= 0)
            {
                rpErr = "请输入正确的正整数金额";
                return;
            }
            string note = (rpNoteBuf ?? "").Trim();
            if (note.Length == 0) note = "拿去花";

            string err;
            if (!WalletApplyDelta(-amt, NameOf(chatWith), note, out err))
            {
                rpErr = err;
                return;
            }

            ChatMsg m = new ChatMsg();
            m.mine = true;
            m.text = FormatRedPacket(amt, note, 0);
            chat.Add(m);
            SaveChat();
            scrollBottom = true;
            rpSheetOpen = false;
            rpErr = "";
            chatErr = "";

            if (AutoReplyOnSend && cfgKey != null && !string.IsNullOrEmpty(cfgKey.Value) && cfgKey.Value.Trim().Length > 0)
                TriggerOrQueueChatReply(chatWith);
        }

        // ================= 零钱钱包页面（page = 29） =================

        private void DrawWalletPage(float top)
        {
            ApBg();
            BuildAppUi();
            WalletEnsureLoaded();
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            float y = top + 6f;

            ApBack(y, "零钱", "微信红包与游戏资金联动", delegate { page = 14; });
            y += 54f;

            // 余额 Hero 卡
            Rect hero = new Rect(px, y, pw, 108f);
            ApFill(hero, 16f, C(0.14f, 0.62f, 0.44f));
            GUI.Label(new Rect(hero.x + 18f, hero.y + 14f, hero.width - 36f, 18f),
                WalletLinkGameOn ? "家庭资金（实时联动）" : "独立微信零钱",
                St(11, new Color(1f, 1f, 1f, 0.85f), TextAnchor.MiddleLeft, false));
            GUI.Label(new Rect(hero.x + 18f, hero.y + 38f, hero.width - 36f, 44f),
                "§ " + WalletBalance().ToString("N0"),
                St(32, Color.white, TextAnchor.MiddleLeft, true));
            y += 118f;

            // 联动开关卡
            Rect swCard = new Rect(px, y, pw, 52f);
            ApCard(swCard);
            GUI.Label(new Rect(swCard.x + 14f, swCard.y + 7f, swCard.width - 80f, 18f), "联动游戏家庭资金", apBody);
            GUI.Label(new Rect(swCard.x + 14f, swCard.y + 27f, swCard.width - 80f, 16f),
                WalletLinkGameOn ? "发红包真实扣钱，领红包真实入账" : "仅使用手机内独立零钱余额", apSub);
            ApSwitch(new Rect(swCard.x + swCard.width - 60f, swCard.y + 12f, 46f, 28f), WalletLinkGameOn,
                delegate(bool v) { InitWalletCfg(); cfgWalletLinkGame.Value = v; Config.Save(); }, "wallet_link");
            y += 64f;

            ApSection(px, y, "最近账单（" + walletTxns.Count + " 笔）"); y += 22f;
            float listH = PanelRect.y + H - y - 20f;
            if (walletTxns.Count == 0)
            {
                ApEmpty(new Rect(px, y + 8f, pw, 180f), "messages-square", "还没有收支记录",
                    "在私聊点击输入框左侧的「￥」即可给市民发红包");
                return;
            }

            float rowH = 56f;
            float contentH = walletTxns.Count * (rowH + 6f) + 4f;
            walletScroll = GUI.BeginScrollView(new Rect(px, y, pw, listH), walletScroll,
                new Rect(0f, 0f, pw, Mathf.Max(contentH, listH)),
                false, false, GUIStyle.none, GUIStyle.none);
            float cy = 0f;
            for (int i = 0; i < walletTxns.Count; i++)
            {
                WalletTxn tx = walletTxns[i];
                Rect cr = new Rect(0f, cy, pw, rowH);
                ApCard(cr);
                bool inc = tx.amount > 0;
                GUI.Label(new Rect(cr.x + 14f, cr.y + 8f, pw - 110f, 20f),
                    (inc ? "来自 " : "发给 ") + tx.who, St(13, WxInk, TextAnchor.MiddleLeft, true));
                GUI.Label(new Rect(cr.x + 14f, cr.y + 30f, pw - 110f, 16f),
                    WxClip(tx.note, 14) + " · " + tx.time, St(11, WxSub, TextAnchor.MiddleLeft, false));
                GUI.Label(new Rect(cr.x + pw - 96f, cr.y + 14f, 84f, 26f),
                    (inc ? "+§" : "-§") + Mathf.Abs(tx.amount),
                    St(14, inc ? C(0.16f, 0.78f, 0.56f) : WxInk, TextAnchor.MiddleRight, true));
                cy += rowH + 6f;
            }
            GUI.EndScrollView();
        }
    }
}
