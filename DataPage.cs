// Paralives AI Chat —— 人设编辑页 + 本地存储
// 全部数据落在 BepInEx\plugins\ParaAIChat.data\ 下，不碰游戏存档：
//   persona\<角色名>.txt   手写人物设定
//   chat\<角色名>.json     聊天记录
//   avatars\<角色名>.png   头像
// 删掉 dll + 这个文件夹 = 完全干净。

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        private string dataRoot = "";
        private AssetCharacter personaFor = null;
        private Vector2 personaScroll = Vector2.zero;
        private Vector2 chatScrollBackup;

        private string DataRoot
        {
            get
            {
                if (string.IsNullOrEmpty(dataRoot))
                {
                    try { dataRoot = Path.Combine(Paths.PluginPath, "ParaAIChat.data"); }
                    catch { dataRoot = Path.Combine(Environment.CurrentDirectory, "ParaAIChat.data"); }
                    try { if (!Directory.Exists(dataRoot)) Directory.CreateDirectory(dataRoot); } catch { }
                }
                return dataRoot;
            }
        }

        private string PersonaDir { get { return Path.Combine(DataRoot, "persona"); } }
        private string ChatDir { get { return Path.Combine(DataRoot, "chat"); } }

        // ================= 存档键 =================
        // 按角色唯一 ID 存，同名角色才不会共用一份人设/聊天记录。
        // 老版本按名字存，读取时兜底一次（占位名不认，避免读到已删除角色的档）。
        private string FileKeyOf(AssetCharacter c)
        {
            if (c == null) return "unknown";
            ulong g = CharGuidOf(c);
            if (g != 0UL) return "c" + g.ToString();
            return SafeName(NameOf(c));
        }

        private string LegacyPathOf(string dir, string ext, AssetCharacter c)
        {
            string n = NameOf(c);
            if (IsPlaceholderName(n)) return null;
            return Path.Combine(dir, SafeName(n) + ext);
        }

        // ================= 人设 =================
        // 现在是结构化的角色卡（见 PersonaCard.cs）。
        // 这里只剩两件事：读老版本的纯文本人设（迁移用），以及给旧调用点一个入口。

        private string PersonaPath(AssetCharacter c)
        {
            return Path.Combine(PersonaDir, FileKeyOf(c) + ".txt");
        }

        private string LoadPersonaText(AssetCharacter c)
        {
            if (c == null) return "";
            try
            {
                string p = PersonaPath(c);
                if (File.Exists(p)) return File.ReadAllText(p, Encoding.UTF8);

                string leg = LegacyPathOf(PersonaDir, ".txt", c);
                if (leg != null && File.Exists(leg)) return File.ReadAllText(leg, Encoding.UTF8);
            }
            catch { }

            // 兼容旧版写在 cfg 里的人设
            string name = NameOf(c);
            try
            {
                ConfigEntry<string> e;
                if (personaMap.TryGetValue(name, out e) && e.Value != null) return e.Value;
                e = Config.Bind("Persona", name, "", "这个角色的人物设定（改用游戏内编辑后这里可以不管）");
                personaMap[name] = e;
                return e.Value == null ? "" : e.Value;
            }
            catch { }
            return "";
        }

        private GUIStyle sArea;

        private void BuildDataStyles()
        {
            sArea = MakeStyle(13, Color.white, FontStyle.Normal, TextClipping.Clip);
            sArea.wordWrap = true;
            sArea.alignment = TextAnchor.UpperLeft;
        }

        // ================= 聊天记录 =================
        // 未绑定市民（OC 模式）沿用原 <FileKey>.json 零迁移丢失；
        // 绑定市民后按「两人规范对（字典序 k0 <= k1）」共用同一份 b_<k0>_<k1>.json，
        // 切换为另一方视角时自动左右镜像翻转（mine = !mine），实现真微信双方私聊互通且绝不串到其他无关市民！
        private bool ChatIsMirrored(AssetCharacter c)
        {
            if (c == null || !HasBoundSelf || string.IsNullOrEmpty(meBoundKey)) return false;
            return string.CompareOrdinal(meBoundKey, FileKeyOf(c)) > 0;
        }

        private string ChatPath(AssetCharacter c)
        {
            if (HasBoundSelf && !string.IsNullOrEmpty(meBoundKey))
            {
                string tk = FileKeyOf(c);
                bool flip = string.CompareOrdinal(meBoundKey, tk) > 0;
                string k0 = flip ? tk : meBoundKey;
                string k1 = flip ? meBoundKey : tk;
                return Path.Combine(ChatDir, "b_" + k0 + "_" + k1 + ".json");
            }
            return Path.Combine(ChatDir, FileKeyOf(c) + ".json");
        }

        // 旧版单向反向文件路径（仅迁移兼容：若旧版曾按 b_<k1>_<k0>.json 写过，读时自动捞回并镜像）
        private string ChatReverseBoundPath(AssetCharacter c)
        {
            if (c == null || !HasBoundSelf || string.IsNullOrEmpty(meBoundKey)) return null;
            string tk = FileKeyOf(c);
            bool flip = string.CompareOrdinal(meBoundKey, tk) > 0;
            string k0 = flip ? tk : meBoundKey;
            string k1 = flip ? meBoundKey : tk;
            return Path.Combine(ChatDir, "b_" + k1 + "_" + k0 + ".json");
        }

        // 绑定市民后，私聊长期记忆 / 向量召回仍按「当前扮演的市民 × 对方市民」隔离（每人保留各自对对方的主观记忆）
        private string MemScopeKeyOf(AssetCharacter c)
        {
            if (c == null) return "";
            string tk = FileKeyOf(c);
            if (HasBoundSelf && !string.IsNullOrEmpty(meBoundKey))
                return "b_" + meBoundKey + "_" + tk;
            return tk;
        }

        // GUID 是游戏里的资产 ID，重启 / 换存档后不一定认得回来。
        // 每次写入都顺手存一份按名字的规范镜像；GUID 对不上时按名字把旧记录捞回来。
        private string ChatNamePath(AssetCharacter c)
        {
            string n = NameOf(c);
            if (IsPlaceholderName(n)) return null;
            if (HasBoundSelf && !string.IsNullOrEmpty(meBoundName))
            {
                bool flip = ChatIsMirrored(c);
                string n0 = flip ? SafeName(n) : SafeName(meBoundName);
                string n1 = flip ? SafeName(meBoundName) : SafeName(n);
                return Path.Combine(ChatDir, "bn_" + n0 + "_" + n1 + ".json");
            }
            return Path.Combine(ChatDir, "n_" + SafeName(n) + ".json");
        }

        // 统一解析可读的聊天记录文件及是否需要镜像翻转 mine
        private string ResolveChatReadPath(AssetCharacter c, out bool flipMine)
        {
            flipMine = false;
            if (c == null) return null;
            if (HasBoundSelf && !string.IsNullOrEmpty(meBoundKey))
            {
                bool canonFlip = ChatIsMirrored(c);
                string p = ChatPath(c);
                if (File.Exists(p)) { flipMine = canonFlip; return p; }
                string rev = ChatReverseBoundPath(c);
                if (rev != null && File.Exists(rev)) { flipMine = !canonFlip; return rev; }
                string np = ChatNamePath(c);
                if (np != null && File.Exists(np)) { flipMine = canonFlip; return np; }
                return null;
            }
            string p0 = ChatPath(c);
            if (File.Exists(p0)) return p0;
            string np0 = ChatNamePath(c);
            if (np0 != null && File.Exists(np0)) return np0;
            string leg = LegacyPathOf(ChatDir, ".json", c);
            if (leg != null && File.Exists(leg)) return leg;
            return null;
        }

        private void LoadChat(AssetCharacter c)
        {
            chat.Clear();
            if (c == null) return;
            string p = null;
            try
            {
                bool flip;
                p = ResolveChatReadPath(c, out flip);
                if (string.IsNullOrEmpty(p) || !File.Exists(p)) return;
                JArray arr = JArray.Parse(File.ReadAllText(p, Encoding.UTF8));
                for (int i = 0; i < arr.Count; i++)
                {
                    JToken tok = arr[i];
                    ChatMsg m = new ChatMsg();
                    bool rawMine = tok["mine"] != null && (bool)tok["mine"];
                    m.mine = flip ? !rawMine : rawMine;
                    m.text = (tok["text"] == null) ? "" : (string)tok["text"];
                    if (m.text.Length > 0) chat.Add(m);
                }
            }
            catch (Exception e)
            {
                Logger.LogWarning("[AICHAT] load chat: " + e.Message);
                DiagErr("聊天记录", "读取失败，正试着另存坏档 · " + e.Message);
                // 坏档先另存一份，别让下一次 SaveChat 把它整个覆盖掉
                try
                {
                    if (!string.IsNullOrEmpty(p) && File.Exists(p))
                    {
                        string bak = p + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                        File.Copy(p, bak, true);
                        chatErr = "聊天记录读不出来，已另存 " + Path.GetFileName(bak);
                        Logger.LogWarning("[AICHAT] bad chat backed up -> " + bak);
                    }
                }
                catch { }
            }
        }

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        // 原子写：先写 .tmp 再 File.Replace，中途崩了不会留下半个 JSON
        private void WriteJsonAtomic(string path, string text)
        {
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, text == null ? "" : text, Utf8NoBom);
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            catch (Exception e)
            {
                Logger.LogWarning("[AICHAT] write json: " + e.Message);
            }
        }

        private void SaveChat()
        {
            if (chatWith == null) return;
            try
            {
                bool flip = ChatIsMirrored(chatWith);
                JArray arr = new JArray();
                for (int i = 0; i < chat.Count; i++)
                {
                    JObject o = new JObject();
                    o["mine"] = flip ? !chat[i].mine : chat[i].mine;
                    o["text"] = chat[i].text;
                    arr.Add(o);
                }
                string body = arr.ToString();
                WriteJsonAtomic(ChatPath(chatWith), body);
                string np = ChatNamePath(chatWith);
                if (np != null) WriteJsonAtomic(np, body);
                // 若存在旧版反向重复文件，落盘到规范对后顺手清理以免双份分叉
                string rev = ChatReverseBoundPath(chatWith);
                if (rev != null && rev != ChatPath(chatWith) && File.Exists(rev))
                    try { File.Delete(rev); } catch { }
            }
            catch (Exception e)
            {
                Logger.LogWarning("[AICHAT] save chat: " + e.Message);
            }
        }

        // 请求还在飞的时候用户切换了角色：回复要落到当初那个人的规范文件里，
        // 不能追加到当前聊天列表（否则会写进另一个人的记录）。
        private void AppendChatFile(AssetCharacter c, ChatMsg m)
        {
            if (c == null || m == null) return;
            try
            {
                bool canonFlip = ChatIsMirrored(c);
                bool readFlip;
                string src = ResolveChatReadPath(c, out readFlip);
                JArray arr = new JArray();
                if (!string.IsNullOrEmpty(src) && File.Exists(src))
                {
                    try
                    {
                        JArray rawArr = JArray.Parse(File.ReadAllText(src, Encoding.UTF8));
                        bool needFlipExisting = (readFlip != canonFlip);
                        for (int i = 0; i < rawArr.Count; i++)
                        {
                            JObject item = new JObject();
                            bool rm = rawArr[i]["mine"] != null && (bool)rawArr[i]["mine"];
                            item["mine"] = needFlipExisting ? !rm : rm;
                            item["text"] = rawArr[i]["text"] == null ? "" : (string)rawArr[i]["text"];
                            arr.Add(item);
                        }
                    }
                    catch { arr = new JArray(); }
                }
                JObject o = new JObject();
                o["mine"] = canonFlip ? !m.mine : m.mine;
                o["text"] = m.text;
                arr.Add(o);
                string body = arr.ToString();
                WriteJsonAtomic(ChatPath(c), body);
                string np2 = ChatNamePath(c);
                if (np2 != null) WriteJsonAtomic(np2, body);
            }
            catch (Exception e)
            {
                Logger.LogWarning("[AICHAT] append chat: " + e.Message);
            }
        }

        // 按发起请求时锁定的文件路径与镜像方向追加单条私聊消息（防止等待 AI 回复期间切人导致写进新市民文件）
        private void AppendChatFileAt(string destPath, string namePath, bool canonFlip, ChatMsg m)
        {
            if (string.IsNullOrEmpty(destPath) || m == null) return;
            try
            {
                JArray arr = new JArray();
                if (File.Exists(destPath))
                {
                    try { arr = JArray.Parse(File.ReadAllText(destPath, Encoding.UTF8)); }
                    catch { arr = new JArray(); }
                }
                JObject o = new JObject();
                o["mine"] = canonFlip ? !m.mine : m.mine;
                o["text"] = m.text;
                arr.Add(o);
                string body = arr.ToString();
                WriteJsonAtomic(destPath, body);
                if (!string.IsNullOrEmpty(namePath)) WriteJsonAtomic(namePath, body);
            }
            catch (Exception e)
            {
                Logger.LogWarning("[AICHAT] append chat exact: " + e.Message);
            }
        }

        // 清掉某个角色的聊天记录（面板里"清空记录"用）
        private void ClearChatFile(AssetCharacter c)
        {
            if (c == null) return;
            try
            {
                string p = ChatPath(c);
                if (File.Exists(p)) File.Delete(p);
                string rev = ChatReverseBoundPath(c);
                if (rev != null && File.Exists(rev)) File.Delete(rev);
                string np = ChatNamePath(c);
                if (np != null && File.Exists(np)) File.Delete(np);
                if (!HasBoundSelf)
                {
                    string leg = LegacyPathOf(ChatDir, ".json", c);
                    if (leg != null && File.Exists(leg)) File.Delete(leg);
                }
            }
            catch { }
        }

        // ================= 自查：F9 循环跳页 / F10 截图 =================
        // 纯粹为了改完 UI 能自己看一眼，不进任何正常交互路径。
        private int dbgStage = -1;

        private void DebugNextPage()
        {
            if (members == null) return;
            if (members.Count == 0) { page = 0; return; }
            dbgStage = (dbgStage + 1) % 8;
            switch (dbgStage)
            {
                case 0:
                    selected = members[0];
                    OpenPersonaPage(members[0]);
                    personaTab = 0;
                    break;
                case 1:
                    personaTab = 1;
                    page = 5;
                    break;
                case 2:
                    page = 14;
                    break;
                case 3:
                    GroupsEnsure();
                    if (rooms != null && rooms.Count > 0) RoomOpen(rooms[0].id);
                    else page = 14;
                    break;
                case 4:
                    if (!string.IsNullOrEmpty(roomId)) OpenRoomInfo(roomId);
                    else page = 14;
                    break;
                case 5:
                    if (!string.IsNullOrEmpty(roomId)) OpenRoomMemo();
                    else page = 14;
                    break;
                case 6:
                    OpenApiPage();
                    break;
                case 7:
                    OpenApiPage();
                    OpenSubApiPage();
                    break;
            }
            Logger.LogInfo("[AICHAT] debug page -> " + page + " (stage " + dbgStage + ")");
        }

        private void DebugShot()
        {
            try
            {
                string p = System.IO.Path.Combine(DataRoot,
                    "_shot_" + DateTime.Now.ToString("HHmmss-fff") + ".png");
                UnityEngine.ScreenCapture.CaptureScreenshot(p);
                Logger.LogInfo("[AICHAT] debug shot -> " + p);
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] debug shot: " + e.Message); }
        }

        // ================= 自查：文件驱动全页面 UI 截图巡检 =================
        // 往 ParaAIChat.data\_audit_run.txt 放一个空文件即自动执行：
        // 依次切换皮肤 / 日夜 / 页面并截图到 ParaAIChat.data\_audit\，完成后恢复原状态并写 DONE.txt。
        private bool auditActive = false;
        private int auditStep = 0;
        private bool auditReadyToSnap = false;
        private float auditTimer = 0f;
        private float auditPollAt = 0f;
        private int auditSavedSkin = 0;
        private bool auditSavedDark = true;
        private int auditSavedPage = 0;
        private bool auditSavedOpen = false;

        private struct AuditJob
        {
            public string name;
            public int skin;
            public bool dark;
            public int targetPage;
            public AuditJob(string n, int s, bool d, int p) { name = n; skin = s; dark = d; targetPage = p; }
        }

        private static readonly AuditJob[] AuditJobs = new AuditJob[]
        {
            new AuditJob("01_skin0_light_home",     0, false, 0),
            new AuditJob("02_skin4_light_home",     4, false, 0),
            new AuditJob("03_skin4_light_wechat",   4, false, 14),
            new AuditJob("04_skin4_light_chat",     4, false, 2),
            new AuditJob("05_skin4_light_profile",  4, false, 1),
            new AuditJob("06_skin4_light_moments",  4, false, 7),
            new AuditJob("07_skin4_light_settings", 4, false, 9),
            new AuditJob("08_skin4_dark_home",      4, true,  0),
            new AuditJob("09_skin4_dark_chat",      4, true,  2),
            new AuditJob("10_skin4_dark_profile",   4, true,  1),
            new AuditJob("11_skin1_light_home",     1, false, 0),
            new AuditJob("12_skin2_dark_wechat",    2, true,  14),
            new AuditJob("13_skin3_light_chat",     3, false, 2),
            new AuditJob("14_skin3_dark_moments",   3, true,  7),
            new AuditJob("15_skin5_dark_home",      5, true,  0),
            new AuditJob("16_skin5_dark_wechat",    5, true,  14),
            new AuditJob("17_skin5_dark_chat",      5, true,  2)
        };

        private void AuditTick()
        {
            if (!auditActive)
            {
                if (Time.realtimeSinceStartup < auditPollAt) return;
                auditPollAt = Time.realtimeSinceStartup + 0.5f;
                try
                {
                    string trigger = System.IO.Path.Combine(DataRoot, "_audit_run.txt");
                    if (!System.IO.File.Exists(trigger)) return;
                    System.IO.File.Delete(trigger);
                    string outDir = System.IO.Path.Combine(DataRoot, "_audit");
                    if (!System.IO.Directory.Exists(outDir)) System.IO.Directory.CreateDirectory(outDir);
                    string done = System.IO.Path.Combine(outDir, "DONE.txt");
                    if (System.IO.File.Exists(done)) System.IO.File.Delete(done);

                    auditSavedSkin = uiSkin;
                    auditSavedDark = darkMode;
                    auditSavedPage = page;
                    auditSavedOpen = open;
                    auditActive = true;
                    auditStep = 0;
                    auditReadyToSnap = false;
                    auditTimer = 0f;
                    open = true;
                    anim = 1f;
                    homeT = 1f;
                    pgT = 1f;
                    Refresh();
                    Logger.LogInfo("[AICHAT] UI audit started (" + AuditJobs.Length + " shots)");
                }
                catch (Exception e) { Logger.LogWarning("[AICHAT] audit start: " + e.Message); }
                return;
            }

            if (Time.realtimeSinceStartup < auditTimer) return;

            if (auditStep >= AuditJobs.Length)
            {
                // 恢复玩家原状态
                darkMode = auditSavedDark;
                SetUiSkin(auditSavedSkin);
                ApplyTheme();
                page = auditSavedPage;
                open = auditSavedOpen;
                auditActive = false;
                try
                {
                    string done = System.IO.Path.Combine(System.IO.Path.Combine(DataRoot, "_audit"), "DONE.txt");
                    System.IO.File.WriteAllText(done, "OK " + DateTime.Now.ToString("HH:mm:ss"));
                }
                catch { }
                Logger.LogInfo("[AICHAT] UI audit finished");
                return;
            }

            AuditJob job = AuditJobs[auditStep];
            if (!auditReadyToSnap)
            {
                open = true;
                anim = 1f;
                homeT = 1f;
                pgT = 1f;
                if (darkMode != job.dark) { darkMode = job.dark; ApplyTheme(); }
                if (uiSkin != job.skin) SetUiSkin(job.skin);
                else ApplyTheme();

                if (job.targetPage == 2 && members != null && members.Count > 0)
                {
                    AssetCharacter who = members[0];
                    for (int i = 0; i < members.Count; i++)
                    {
                        WxConvInfo cv = WxConvOf(members[i]);
                        if (cv != null && !string.IsNullOrEmpty(cv.time)) { who = members[i]; break; }
                    }
                    chatFrom = 14;
                    OpenChat(who);
                }
                else if (job.targetPage == 1 && members != null && members.Count > 0)
                {
                    selected = members[0];
                    page = 1;
                }
                else if (job.targetPage == 7)
                {
                    OpenMoments();
                    page = 7;
                }
                else if (job.targetPage == 14)
                {
                    wxTab = 0;
                    page = 14;
                }
                else if (job.targetPage == 9)
                {
                    setScroll = new Vector2(0f, 240f);   // 直接滚到「外观」区域
                    page = 9;
                }
                else
                {
                    page = job.targetPage;
                }
                pgFrom = page;
                pgT = 1f;
                auditReadyToSnap = true;
                auditTimer = Time.realtimeSinceStartup + 0.35f;
            }
            else
            {
                try
                {
                    string outDir = System.IO.Path.Combine(DataRoot, "_audit");
                    string p = System.IO.Path.Combine(outDir, job.name + ".png");
                    UnityEngine.ScreenCapture.CaptureScreenshot(p);
                }
                catch (Exception e) { Logger.LogWarning("[AICHAT] audit shot: " + e.Message); }
                auditReadyToSnap = false;
                auditStep++;
                auditTimer = Time.realtimeSinceStartup + 0.25f;
            }
        }

        // ================= 自查：F11 dump 一个角色的游戏数据 =================
        // 目的：看清「性格特质 / 当前状态 / 此刻正在」这三块到底卡在哪一步
        // —— 是存档里根本没有，还是 GUID 翻译不出名字。
        private void DebugCharDump()
        {
            try
            {
                object am = null;
                try { am = AssetManager.Instance; } catch (Exception e) { Logger.LogInfo("[DBG] am instance: " + e.Message); }
                Logger.LogInfo("[DBG] am=" + (am == null ? "null" : am.GetType().FullName));

                if (am != null)
                {
                    StringBuilder sb = new StringBuilder();
                    MethodInfo[] ms = am.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance);
                    for (int i = 0; i < ms.Length; i++)
                    {
                        string n = ms[i].Name.ToLower();
                        if (n.Contains("name") || n.Contains("guid") || n.Contains("asset"))
                        {
                            sb.Append(ms[i].Name).Append('(');
                            ParameterInfo[] ps = ms[i].GetParameters();
                            for (int k = 0; k < ps.Length; k++)
                            {
                                if (k > 0) sb.Append(',');
                                sb.Append(ps[k].ParameterType.Name);
                            }
                            sb.Append(") ");
                        }
                    }
                    Logger.LogInfo("[DBG] am methods: " + sb.ToString());
                }

                AssetCharacter c = selected;
                if (c == null && members != null && members.Count > 0) c = members[0];
                if (c == null) { Logger.LogInfo("[DBG] no character"); return; }
                AssetCharacterData d = c.Data;
                Logger.LogInfo("[DBG] char=" + NameOf(c) + " data=" + (d == null ? "null" : "ok"));
                if (d == null) return;

                // 性格特质
                try
                {
                    if (d.Personality == null) Logger.LogInfo("[DBG] Personality=null");
                    else if (d.Personality.PersonalityTraits == null) Logger.LogInfo("[DBG] PersonalityTraits=null");
                    else
                    {
                        Logger.LogInfo("[DBG] traits count=" + d.Personality.PersonalityTraits.Count);
                        for (int i = 0; i < d.Personality.PersonalityTraits.Count; i++)
                        {
                            ulong g = d.Personality.PersonalityTraits[i].PersonalityTrait;
                            string nm = "?";
                            try { nm = (am == null) ? "no am" : Convert.ToString(am.GetType().GetMethod("GetAssetName",
                                new Type[] { typeof(ulong) }).Invoke(am, new object[] { g })); }
                            catch (Exception e2) { nm = "EX " + e2.GetType().Name + " " + e2.Message; }
                            Logger.LogInfo("[DBG] trait[" + i + "] guid=" + g + " -> " + nm);
                        }
                    }
                }
                catch (Exception e) { Logger.LogInfo("[DBG] traits EX " + e); }

                // 当前状态
                try
                {
                    if (d.StatusEffectSaveData == null) Logger.LogInfo("[DBG] StatusEffectSaveData=null");
                    else
                    {
                        Logger.LogInfo("[DBG] effects count=" + d.StatusEffectSaveData.Count);
                        for (int i = 0; i < d.StatusEffectSaveData.Count && i < 40; i++)
                        {
                            var e0 = d.StatusEffectSaveData[i];
                            string nm = "?";
                            try { nm = (am == null) ? "no am" : Convert.ToString(am.GetType().GetMethod("GetAssetName",
                                new Type[] { typeof(ulong) }).Invoke(am, new object[] { e0.StatusEffectGUID })); }
                            catch { }
                            Logger.LogInfo("[DBG] effect[" + i + "] active=" + e0.Active
                                + " guid=" + e0.StatusEffectGUID + " -> " + nm);
                        }
                    }
                }
                catch (Exception e) { Logger.LogInfo("[DBG] effects EX " + e); }

                // 交互队列 / 记忆日志
                try
                {
                    int qn = (d.CurrentInteractionsInQueue == null) ? -1 : d.CurrentInteractionsInQueue.Count;
                    int mn = (d.MemoryLogSaveData == null) ? -1 : d.MemoryLogSaveData.Count;
                    Logger.LogInfo("[DBG] queue=" + qn + " memoryLog=" + mn);
                    if (qn > 0)
                        for (int i = 0; i < qn && i < 5; i++)
                            Logger.LogInfo("[DBG] q[" + i + "] setting=" + d.CurrentInteractionsInQueue[i].InteractionSettingGUID
                                + " guid=" + d.CurrentInteractionsInQueue[i].GUID);
                }
                catch (Exception e) { Logger.LogInfo("[DBG] queue EX " + e); }

                Logger.LogInfo("[DBG] activity=" + CurrentActivity(c));

                // 「正在做什么」直接翻 d 身上的字段：游戏里有 CurrentAction / CurrentActionData
                // 这类成员，可能压根不需要查 GUID
                try
                {
                    Type dt = d.GetType();
                    Logger.LogInfo("[DBG] === d fields (Current/Action/Brain)");
                    FieldInfo[] dfs = dt.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    for (int i = 0; i < dfs.Length; i++)
                    {
                        string fn = dfs[i].Name;
                        if (fn.IndexOf("Action", StringComparison.OrdinalIgnoreCase) < 0
                            && fn.IndexOf("Current", StringComparison.OrdinalIgnoreCase) < 0
                            && fn.IndexOf("Brain", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        object v = null;
                        try { v = dfs[i].GetValue(d); } catch { }
                        string ex = DbgCount(v);
                        Logger.LogInfo("[DBG]  d." + fn + " : " + dfs[i].FieldType.Name + ex + " = " + DbgStr(v));
                        if (v == null || v is string) continue;
                        try
                        {
                            Type vt = v.GetType();
                            if (vt.IsPrimitive) continue;
                            FieldInfo[] sub = vt.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                            for (int k = 0; k < sub.Length && k < 12; k++)
                            {
                                object v2 = null;
                                try { v2 = sub[k].GetValue(v); } catch { }
                                Logger.LogInfo("[DBG]    ." + sub[k].Name + " : " + sub[k].FieldType.Name + " = " + DbgStr(v2));
                            }
                        }
                        catch { }
                    }

                    Logger.LogInfo("[DBG] === d props (Current/Action/Brain)");
                    PropertyInfo[] dps = dt.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    for (int i = 0; i < dps.Length; i++)
                    {
                        string pn = dps[i].Name;
                        if (pn.IndexOf("Action", StringComparison.OrdinalIgnoreCase) < 0
                            && pn.IndexOf("Current", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        object v = null;
                        try { v = dps[i].GetValue(d, null); } catch { }
                        Logger.LogInfo("[DBG]  dp." + pn + " : " + dps[i].PropertyType.Name + DbgCount(v) + " = " + DbgStr(v));
                    }
                }
                catch (Exception e7) { Logger.LogInfo("[DBG] d-fields EX " + e7.Message); }

                // 队列里那一条到底有什么
                try
                {
                    if (d.CurrentInteractionsInQueue != null && d.CurrentInteractionsInQueue.Count > 0)
                    {
                        object q0 = d.CurrentInteractionsInQueue[0];
                        Type qt = q0.GetType();
                        Logger.LogInfo("[DBG] === queue[0] " + qt.FullName);
                        FieldInfo[] qf = qt.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                        for (int i = 0; i < qf.Length && i < 24; i++)
                        {
                            object v = null;
                            try { v = qf[i].GetValue(q0); } catch { }
                            Logger.LogInfo("[DBG]  q." + qf[i].Name + " : " + qf[i].FieldType.Name + " = " + DbgStr(v));
                        }
                    }
                }
                catch (Exception e8) { Logger.LogInfo("[DBG] queue-fields EX " + e8.Message); }

                // 正在播放的动画：AnimationUnit 是对象不是 GUID，也许名字是可读的
                try
                {
                    object ac = d.AnimationContainerNotTiedToAnAction;
                    if (ac != null)
                    {
                        Type act2 = ac.GetType();
                        PropertyInfo animP = act2.GetProperty("CurrentlyPlayingAnimation");
                        object au = animP != null ? animP.GetValue(ac, null) : null;
                        Logger.LogInfo("[DBG] animPlaying = " + (au == null ? "null" : au.GetType().FullName));
                        if (au != null)
                        {
                            FieldInfo[] afs2 = au.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                            for (int i = 0; i < afs2.Length && i < 16; i++)
                            {
                                object v = null;
                                try { v = afs2[i].GetValue(au); } catch { }
                                Logger.LogInfo("[DBG]   au." + afs2[i].Name + " : " + afs2[i].FieldType.Name + " = " + DbgStr(v));
                            }
                            PropertyInfo[] aps2 = au.GetType().GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                            for (int i = 0; i < aps2.Length && i < 16; i++)
                            {
                                object v = null;
                                try { v = aps2[i].GetValue(au, null); } catch { }
                                Logger.LogInfo("[DBG]   aup." + aps2[i].Name + " : " + aps2[i].PropertyType.Name + " = " + DbgStr(v));
                            }
                        }
                    }
                }
                catch (Exception e9) { Logger.LogInfo("[DBG] anim EX " + e9.Message); }

                // 反射一层：这些 GUID 翻译不出名字，那就把它们指向的对象本身摊开看
                try
                {
                    if (d.Personality != null && d.Personality.PersonalityTraits != null
                        && d.Personality.PersonalityTraits.Count > 0)
                    {
                        object t0 = d.Personality.PersonalityTraits[0];
                        Type tt = t0.GetType();
                        Logger.LogInfo("[DBG] trait type=" + tt.FullName);
                        FieldInfo[] fs = tt.GetFields(BindingFlags.Public | BindingFlags.Instance);
                        for (int i = 0; i < fs.Length; i++)
                        {
                            object v = null;
                            try { v = fs[i].GetValue(t0); } catch { }
                            Logger.LogInfo("[DBG]  f " + fs[i].Name + " : " + fs[i].FieldType.Name + " = " + DbgStr(v));
                        }
                        PropertyInfo[] ps2 = tt.GetProperties(BindingFlags.Public | BindingFlags.Instance);
                        for (int i = 0; i < ps2.Length; i++)
                        {
                            object v = null;
                            try { v = ps2[i].GetValue(t0, null); } catch { }
                            Logger.LogInfo("[DBG]  p " + ps2[i].Name + " : " + ps2[i].PropertyType.Name + " = " + DbgStr(v));
                        }
                    }
                    if (d.StatusEffectSaveData != null && d.StatusEffectSaveData.Count > 0)
                    {
                        object e1 = d.StatusEffectSaveData[0];
                        Type et = e1.GetType();
                        Logger.LogInfo("[DBG] effect type=" + et.FullName);
                        FieldInfo[] fs = et.GetFields(BindingFlags.Public | BindingFlags.Instance);
                        for (int i = 0; i < fs.Length && i < 24; i++)
                        {
                            object v = null;
                            try { v = fs[i].GetValue(e1); } catch { }
                            Logger.LogInfo("[DBG]  f " + fs[i].Name + " : " + fs[i].FieldType.Name + " = " + DbgStr(v));
                        }
                    }
                    // GetAsset 能不能拿到对象
                    if (am != null && d.Personality != null && d.Personality.PersonalityTraits != null
                        && d.Personality.PersonalityTraits.Count > 0)
                    {
                        ulong g0 = d.Personality.PersonalityTraits[0].PersonalityTrait;
                        MethodInfo ga = am.GetType().GetMethod("GetAsset", new Type[] { typeof(ulong) });
                        object asset = null;
                        try { asset = ga.Invoke(am, new object[] { g0 }); } catch (Exception e2) { Logger.LogInfo("[DBG] GetAsset EX " + e2.Message); }
                        Logger.LogInfo("[DBG] GetAsset(" + g0 + ") -> "
                            + (asset == null ? "null" : asset.GetType().FullName));
                        if (asset != null)
                        {
                            FieldInfo[] afs = asset.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance);
                            for (int i = 0; i < afs.Length && i < 20; i++)
                            {
                                object v = null;
                                try { v = afs[i].GetValue(asset); } catch { }
                                Logger.LogInfo("[DBG]  af " + afs[i].Name + " = " + DbgStr(v));
                            }
                        }
                    }
                }
                catch (Exception e) { Logger.LogInfo("[DBG] reflect EX " + e.Message); }

                // 顺着方法名找：游戏里有 GetPersonalityTraitByGUID / GetTraitByGUID 这类入口
                try
                {
                    Assembly asm = typeof(AssetManager).Assembly;
                    Type[] all = null;
                    try { all = asm.GetTypes(); }
                    catch (ReflectionTypeLoadException rtl)
                    {
                        List<Type> keep = new List<Type>();
                        for (int i = 0; i < rtl.Types.Length; i++) if (rtl.Types[i] != null) keep.Add(rtl.Types[i]);
                        all = keep.ToArray();
                    }

                    string[] want = new string[] { "GetPersonalityTraitByGUID", "GetTraitByGUID",
                        "GetStatusEffectByGUID", "GetPersonalityTraitCategoryByGUID" };
                    StringBuilder sb2 = new StringBuilder();
                    MethodInfo hitTrait = null;
                    object hitTraitOwner = null;
                    MethodInfo hitEffect = null, hitCat = null, hitGene = null;

                    for (int i = 0; i < all.Length; i++)
                    {
                        MethodInfo[] mm = null;
                        try { mm = all[i].GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance); }
                        catch { continue; }
                        for (int k = 0; k < mm.Length; k++)
                        {
                            string n = mm[k].Name;
                            bool matched = false;
                            for (int w = 0; w < want.Length; w++) if (n == want[w]) matched = true;
                            if (!matched) continue;
                            ParameterInfo[] ps = mm[k].GetParameters();
                            sb2.Append(all[i].FullName).Append('.').Append(n).Append('(');
                            for (int q = 0; q < ps.Length; q++) { if (q > 0) sb2.Append(','); sb2.Append(ps[q].ParameterType.Name); }
                            sb2.Append(")->").Append(mm[k].ReturnType.Name).Append("  ");
                            if (n == "GetPersonalityTraitByGUID" && ps.Length == 1 && hitTrait == null)
                            {
                                hitTrait = mm[k];
                                if (!mm[k].IsStatic && am != null) hitTraitOwner = am;
                            }
                            if (n == "GetStatusEffectByGUID" && ps.Length == 1 && hitEffect == null)
                                hitEffect = mm[k];
                            if (n == "GetPersonalityTraitCategoryByGUID" && ps.Length == 1 && hitCat == null)
                                hitCat = mm[k];
                            if (n == "GetTraitByGUID" && ps.Length == 1 && hitGene == null)
                                hitGene = mm[k];
                        }
                    }
                    Logger.LogInfo("[DBG] finders: " + sb2.ToString());

                    // 四种查表各试一次，看哪张表里有东西
                    try
                    {
                        ulong gT = (d.Personality != null && d.Personality.PersonalityTraits != null
                                    && d.Personality.PersonalityTraits.Count > 0)
                                   ? d.Personality.PersonalityTraits[0].PersonalityTrait : 0UL;
                        ulong gE = (d.StatusEffectSaveData != null && d.StatusEffectSaveData.Count > 0)
                                   ? d.StatusEffectSaveData[0].StatusEffectGUID : 0UL;
                        // 这些 Get*ByGUID 是实例方法（TargetException 已经证实），先找实例
                        object inst = DbgFindInstance(asm, "Setting.Personalities");
                        object instSe = DbgFindInstance(asm, "Setting.StatusEffects");

                        // AllSettingClasses：所有 Setting 类的实例大概都登记在这里
                        object inst2 = null, inst2Se = null;
                        string[] holders = new string[] { "AllSettingClasses", "Setting.AllSettingClasses", "GameSettings", "Setting.GameSettings" };
                        for (int hi = 0; hi < holders.Length; hi++)
                        {
                            Type ht = asm.GetType(holders[hi]);
                            if (ht == null) { Logger.LogInfo("[DBG] no holder " + holders[hi]); continue; }
                            Logger.LogInfo("[DBG] holder " + ht.FullName);
                            FieldInfo[] hf = ht.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                            for (int i = 0; i < hf.Length && i < 12; i++)
                            {
                                object v = null;
                                try { v = hf[i].GetValue(null); } catch { }
                                string ex = DbgCount(v);
                                Logger.LogInfo("[DBG]  hf " + hf[i].Name + " : " + hf[i].FieldType.Name + ex);
                                if (v is System.Collections.IEnumerable && !(v is string))
                                {
                                    foreach (object one in (System.Collections.IEnumerable)v)
                                    {
                                        if (one == null) continue;
                                        string cn = one.GetType().Name;
                                        if (cn == "Personalities") inst2 = one;
                                        else if (cn == "StatusEffects") inst2Se = one;
                                        if (inst2 != null && inst2Se != null) break;
                                    }
                                }
                            }
                            PropertyInfo[] hp = ht.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                            for (int i = 0; i < hp.Length && i < 12; i++)
                            {
                                object v = null;
                                try { v = hp[i].GetValue(null, null); } catch { }
                                string ex = DbgCount(v);
                                Logger.LogInfo("[DBG]  hp " + hp[i].Name + " : " + hp[i].PropertyType.Name + ex);
                            }
                            if (inst2 != null && inst2Se != null) break;
                        }
                        Logger.LogInfo("[DBG] from holdings: Personalities=" + (inst2 == null ? "null" : "ok")
                            + " StatusEffects=" + (inst2Se == null ? "null" : "ok"));

                        // 全局搜：谁持有 Setting.Personalities / StatusEffects 的实例
                        try
                        {
                            Assembly[] asms = AppDomain.CurrentDomain.GetAssemblies();
                            int found = 0;
                            for (int ai = 0; ai < asms.Length && found < 12; ai++)
                            {
                                Type[] ts = null;
                                try { ts = asms[ai].GetTypes(); } catch { continue; }
                                for (int ti = 0; ti < ts.Length && found < 12; ti++)
                                {
                                    Type t = ts[ti];
                                    MemberInfo[] ms2 = null;
                                    try { ms2 = t.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance); }
                                    catch { continue; }
                                    for (int mi = 0; mi < ms2.Length; mi++)
                                    {
                                        Type mt = null;
                                        if (ms2[mi] is FieldInfo) mt = ((FieldInfo)ms2[mi]).FieldType;
                                        else if (ms2[mi] is PropertyInfo) mt = ((PropertyInfo)ms2[mi]).PropertyType;
                                        if (mt == null) continue;
                                        if (mt.FullName != "Setting.Personalities" && mt.FullName != "Setting.StatusEffects") continue;
                                        Logger.LogInfo("[DBG] holder " + t.FullName + "." + ms2[mi].Name + " : " + mt.Name);
                                        found++;
                                    }
                                }
                            }
                            if (found == 0) Logger.LogInfo("[DBG] holder: none found");
                        }
                        catch (Exception e6) { Logger.LogInfo("[DBG] holder EX " + e6.Message); }
                        if (inst2 != null) inst = inst2;
                        if (inst2Se != null) instSe = inst2Se;
                        Logger.LogInfo("[DBG] inst Personalities=" + (inst == null ? "null" : inst.GetType().Name)
                            + " StatusEffects=" + (instSe == null ? "null" : instSe.GetType().Name));

                        DbgTry("Trait", hitTrait, inst, gT);
                        DbgTry("Effect", hitEffect, instSe, gE);
                        DbgTry("Trait(oldowner)", hitTrait, hitTraitOwner, gT);
                        DbgTry("Trait(0)", hitTrait, hitTraitOwner, 0UL);
                        DbgTry("Cat", hitCat, null, gT);
                        DbgTry("Gene", hitGene, null, gT);
                        DbgTry("Effect", hitEffect, null, gE);

                        // 这几个 Setting 类都有哪些方法（看有没有 GetAll / Count 之类）
                        string[] cls = new string[] { "Setting.Personalities", "Setting.StatusEffects", "Setting.Genetics" };
                        for (int ci = 0; ci < cls.Length; ci++)
                        {
                            Type ct = all.Length > 0 ? asm.GetType(cls[ci]) : null;
                            if (ct == null) continue;
                            MethodInfo[] cms = ct.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance);
                            StringBuilder csb = new StringBuilder();
                            for (int i = 0; i < cms.Length && i < 40; i++)
                            {
                                if (cms[i].IsSpecialName) continue;
                                csb.Append(cms[i].Name).Append(' ');
                            }
                            Logger.LogInfo("[DBG] " + cls[ci] + " methods: " + csb.ToString());
                        }
                    }
                    catch (Exception e5) { Logger.LogInfo("[DBG] try EX " + e5.Message); }

                    if (hitTrait != null && d.Personality != null && d.Personality.PersonalityTraits != null
                        && d.Personality.PersonalityTraits.Count > 0)
                    {
                        ulong g0 = d.Personality.PersonalityTraits[0].PersonalityTrait;
                        object tr = null;
                        try { tr = hitTrait.Invoke(hitTraitOwner, new object[] { g0 }); }
                        catch (Exception e3) { Logger.LogInfo("[DBG] invoke EX " + e3.Message); }
                        Logger.LogInfo("[DBG] traitObj(" + g0 + ") = " + (tr == null ? "null" : tr.GetType().FullName));
                        if (tr != null)
                        {
                            FieldInfo[] fs = tr.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance);
                            for (int i = 0; i < fs.Length && i < 30; i++)
                            {
                                object v = null;
                                try { v = fs[i].GetValue(tr); } catch { }
                                Logger.LogInfo("[DBG]  tf " + fs[i].Name + " : " + fs[i].FieldType.Name + " = " + DbgStr(v));
                            }
                            PropertyInfo[] ps3 = tr.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);
                            for (int i = 0; i < ps3.Length && i < 30; i++)
                            {
                                object v = null;
                                try { v = ps3[i].GetValue(tr, null); } catch { }
                                Logger.LogInfo("[DBG]  tp " + ps3[i].Name + " : " + ps3[i].PropertyType.Name + " = " + DbgStr(v));
                            }
                        }
                    }
                }
                catch (Exception e) { Logger.LogInfo("[DBG] find EX " + e.Message); }

                // Setting.Personalities / Setting.StatusEffects 这些静态表里到底装了什么
                try
                {
                    Assembly asm = typeof(AssetManager).Assembly;
                    string[] names = new string[] { "Setting.Personalities", "Setting.StatusEffects", "Setting.Genetics" };
                    for (int ni = 0; ni < names.Length; ni++)
                    {
                        Type t = asm.GetType(names[ni]);
                        if (t == null) { Logger.LogInfo("[DBG] type missing: " + names[ni]); continue; }
                        Logger.LogInfo("[DBG] === " + names[ni]);
                        FieldInfo[] fs = t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                        for (int i = 0; i < fs.Length && i < 20; i++)
                        {
                            object v = null;
                            try { v = fs[i].GetValue(null); } catch { }
                            string extra = "";
                            try
                            {
                                if (v is System.Collections.ICollection) extra = " count=" + ((System.Collections.ICollection)v).Count;
                                else if (v != null)
                                {
                                    PropertyInfo cp = v.GetType().GetProperty("Count");
                                    if (cp != null) extra = " count=" + cp.GetValue(v, null);
                                }
                            }
                            catch { }
                            Logger.LogInfo("[DBG]  sf " + fs[i].Name + " : " + fs[i].FieldType.Name + extra + " = " + DbgStr(v));
                        }
                        PropertyInfo[] pp = t.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                        for (int i = 0; i < pp.Length && i < 20; i++)
                        {
                            object v = null;
                            try { v = pp[i].GetValue(null, null); } catch { }
                            string extra = "";
                            try
                            {
                                if (v is System.Collections.ICollection) extra = " count=" + ((System.Collections.ICollection)v).Count;
                            }
                            catch { }
                            Logger.LogInfo("[DBG]  sp " + pp[i].Name + " : " + pp[i].PropertyType.Name + extra + " = " + DbgStr(v));
                        }
                    }

                    // 试另一条路：Genetics.GetTraitByGUID
                    Type gen = asm.GetType("Setting.Genetics");
                    if (gen != null && d != null && d.Personality != null && d.Personality.PersonalityTraits != null
                        && d.Personality.PersonalityTraits.Count > 0)
                    {
                        MethodInfo gt = gen.GetMethod("GetTraitByGUID", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                        if (gt != null)
                        {
                            ulong g0 = d.Personality.PersonalityTraits[0].PersonalityTrait;
                            object tr2 = null;
                            try { tr2 = gt.Invoke(null, new object[] { g0 }); } catch (Exception e4) { Logger.LogInfo("[DBG] gen EX " + e4.Message); }
                            Logger.LogInfo("[DBG] Genetics.Trait(" + g0 + ") = " + (tr2 == null ? "null" : tr2.GetType().FullName));
                            if (tr2 != null)
                            {
                                FieldInfo[] fs = tr2.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance);
                                for (int i = 0; i < fs.Length && i < 16; i++)
                                {
                                    object v = null;
                                    try { v = fs[i].GetValue(tr2); } catch { }
                                    Logger.LogInfo("[DBG]  gf " + fs[i].Name + " : " + fs[i].FieldType.Name + " = " + DbgStr(v));
                                }
                            }
                        }
                    }
                }
                catch (Exception e) { Logger.LogInfo("[DBG] tables EX " + e.Message); }

                // 兜底：Setting 那几张静态表是空的，那就问 Unity 要已加载的对象
                try
                {
                    Assembly asm = typeof(AssetManager).Assembly;
                    string[] kinds = new string[] { "Setting.PersonalityTrait", "Setting.StatusEffect", "Setting.Trait" };
                    for (int ki = 0; ki < kinds.Length; ki++)
                    {
                        Type kt = asm.GetType(kinds[ki]);
                        if (kt == null) { Logger.LogInfo("[DBG] no type " + kinds[ki]); continue; }
                        UnityEngine.Object[] objs = Resources.FindObjectsOfTypeAll(kt);
                        Logger.LogInfo("[DBG] " + kinds[ki] + " loadedObjects=" + (objs == null ? -1 : objs.Length));
                        if (objs == null) continue;
                        for (int i = 0; i < objs.Length && i < 3; i++)
                        {
                            object o = objs[i];
                            FieldInfo[] fs = kt.GetFields(BindingFlags.Public | BindingFlags.Instance);
                            Logger.LogInfo("[DBG]  [" + i + "] " + kt.Name + " fields=" + fs.Length);
                            for (int k = 0; k < fs.Length && k < 14; k++)
                            {
                                object v = null;
                                try { v = fs[k].GetValue(o); } catch { }
                                Logger.LogInfo("[DBG]   of " + fs[k].Name + " : " + fs[k].FieldType.Name + " = " + DbgStr(v));
                            }
                        }
                    }
                }
                catch (Exception e) { Logger.LogInfo("[DBG] res EX " + e.Message); }

                // 最后手段：直接扫 GetPersonalityTraitByGUID 的 IL，看它到底读哪张表
                try
                {
                    Assembly asm = typeof(AssetManager).Assembly;
                    Type pt2 = asm.GetType("Setting.Personalities");
                    Type se2 = asm.GetType("Setting.StatusEffects");
                    DbgIl(pt2, "GetPersonalityTraitByGUID");
                    DbgIl(se2, "GetStatusEffectByGUID");
                }
                catch (Exception e) { Logger.LogInfo("[DBG] il EX " + e.Message); }
            }
            catch (Exception e) { Logger.LogWarning("[DBG] dump failed: " + e); }
        }

        private static string DbgStr(object v)
        {
            if (v == null) return "null";
            string t = v.GetType().Name;
            if (v is string || v is ulong || v is int || v is float || v is bool || v is long || v is uint || v is double)
                return Convert.ToString(v);
            try
            {
                string sv = v.ToString();
                if (!string.IsNullOrEmpty(sv) && sv.Length < 60 && !sv.StartsWith(v.GetType().FullName))
                    return sv;
            }
            catch { }
            return "<" + t + ">";
        }

        private void DbgIl(Type t, string method)
        {
            if (t == null) { Logger.LogInfo("[DBG] il: type null for " + method); return; }
            MethodInfo m = t.GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (m == null) { Logger.LogInfo("[DBG] il: method null " + method); return; }
            byte[] il;
            try { il = m.GetMethodBody().GetILAsByteArray(); } catch (Exception e) { Logger.LogInfo("[DBG] il body EX " + e.Message); return; }
            Logger.LogInfo("[DBG] il " + t.FullName + "." + method + " len=" + il.Length);
            int n = 0;
            for (int i = 0; i + 4 < il.Length && n < 24; i++)
            {
                byte op = il[i];
                if (op != 0x28 && op != 0x6F && op != 0x7E && op != 0x7B && op != 0x73 && op != 0x7D) continue;
                int token = BitConverter.ToInt32(il, i + 1);
                string desc = null;
                try
                {
                    MemberInfo mi = m.Module.ResolveMember(token);
                    if (mi != null) desc = mi.DeclaringType == null ? mi.Name : mi.DeclaringType.Name + "." + mi.Name;
                }
                catch { }
                if (!string.IsNullOrEmpty(desc))
                {
                    Logger.LogInfo("[DBG]  il op=" + op.ToString("x2") + " -> " + desc);
                    n++;
                }
            }
        }

        private void DbgTry(string tag, MethodInfo m, object owner, ulong guid)
        {
            if (m == null) { Logger.LogInfo("[DBG] try " + tag + ": no method"); return; }
            try
            {
                object r = m.Invoke(m.IsStatic ? null : owner, new object[] { guid });
                Logger.LogInfo("[DBG] try " + tag + "(" + guid + ") = "
                    + (r == null ? "null" : r.GetType().Name + " " + DbgStr(r)));
            }
            catch (Exception e) { Logger.LogInfo("[DBG] try " + tag + " EX " + e.GetType().Name + " " + e.Message); }
        }

        // 找 Setting.* 这种 Manager 的实例：先看静态 Instance 字段/属性，再用 Resources 兜底
        private object DbgFindInstance(Assembly asm, string typeName)
        {
            try
            {
                Type t = asm.GetType(typeName);
                if (t == null) return null;

                for (Type cur = t; cur != null && cur != typeof(object); cur = cur.BaseType)
                {
                    FieldInfo[] fs = cur.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly);
                    for (int i = 0; i < fs.Length; i++)
                    {
                        string n = fs[i].Name.ToLower();
                        if (n.Contains("instance") || n.Contains("current") || n.Contains("singleton"))
                        {
                            object v = null;
                            try { v = fs[i].GetValue(null); } catch { }
                            Logger.LogInfo("[DBG]   inst field " + cur.Name + "." + fs[i].Name + " = " + DbgStr(v));
                            if (v != null && t.IsInstanceOfType(v)) return v;
                        }
                    }
                    PropertyInfo[] ps = cur.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly);
                    for (int i = 0; i < ps.Length; i++)
                    {
                        string n = ps[i].Name.ToLower();
                        if (n.Contains("instance") || n.Contains("current") || n.Contains("singleton"))
                        {
                            object v = null;
                            try { v = ps[i].GetValue(null, null); } catch { }
                            Logger.LogInfo("[DBG]   inst prop " + cur.Name + "." + ps[i].Name + " = " + DbgStr(v));
                            if (v != null && t.IsInstanceOfType(v)) return v;
                        }
                    }
                }

                // Resources 兜底（如果是 UnityEngine.Object）
                if (typeof(UnityEngine.Object).IsAssignableFrom(t))
                {
                    UnityEngine.Object[] objs = Resources.FindObjectsOfTypeAll(t);
                    Logger.LogInfo("[DBG]   Resources(" + typeName + ")=" + (objs == null ? -1 : objs.Length));
                    if (objs != null && objs.Length > 0) return objs[0];
                }
            }
            catch (Exception e) { Logger.LogInfo("[DBG] findInst EX " + e.Message); }
            return null;
        }

        private static string DbgCount(object v)
        {
            try
            {
                if (v == null) return "";
                if (v is string) return "";
                if (v is System.Collections.ICollection) return " count=" + ((System.Collections.ICollection)v).Count;
                PropertyInfo cp = v.GetType().GetProperty("Count");
                if (cp != null) return " count=" + cp.GetValue(v, null);
            }
            catch { }
            return "";
        }
    }
}