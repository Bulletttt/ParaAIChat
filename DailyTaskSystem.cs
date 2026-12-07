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
        // ================= 备忘录重构：方案 C 灵动焦点卡 Daily Task + 自动保存随手记 =================

        private class DailyTaskItem
        {
            public string id = "";
            public string title = "";
            public bool done = false;
            public int timeMode = 0;        // 0=无定时, 1=游戏时间 HH:mm, 2=现实时间 HH:mm, 3=现实倒计时(推迟/多少分钟后)
            public int targetH = 19;
            public int targetM = 0;
            public double triggerGameMin = 0.0;
            public long triggerRealUnix = 0L;
            public bool ringing = false;
            public bool alerted = false;
            public long createdUnix = 0L;
        }

        private class NoteDocItem
        {
            public string id = "";
            public string title = "";
            public string body = "";
            public string tag = "";
            public bool pinned = false;
            public long updatedUnix = 0L;
        }

        private readonly List<DailyTaskItem> dtTasks = new List<DailyTaskItem>();
        private readonly List<NoteDocItem> dtNotes = new List<NoteDocItem>();
        private bool dtLoaded = false;
        private bool dtNotesListLoaded = false;
        private int dtTab = 0;              // 0=笔记(双列瀑布流), 1=待办(极简卡片 + 定时提醒)
        private Vector2 dtScroll = Vector2.zero;
        private Vector2 dtNotesGridScroll = Vector2.zero;
        private Vector2 dtNoteEditScroll = Vector2.zero;
        private float dtNextTickAt = 0f;

        // 笔记搜索 / 分类筛选 / 独立编辑页状态
        private string dtNoteSearch = "";
        private string dtNoteTagFilter = ""; // "" = 全部
        private NoteDocItem dtEditingNote = null;
        private string dtEditNoteTitle = "";
        private string dtEditNoteBody = "";
        private string dtEditNoteTag = "";
        private bool dtEditNotePinned = false;

        // 到点悬浮横幅（手机关闭或在别的页也能看到，带一键完成 / +10m 推迟 / 关闭）
        private string dtBannerTaskId = "";
        private float dtBannerUntil = 0f;

        // 新建 / 重设时间浮层状态
        private bool dtSheetOpen = false;
        private bool dtFocusTitlePending = false;
        private string dtEditId = "";       // 空 = 新建，非空 = 重设/编辑已有任务
        private string dtDraftTitle = "";
        private int dtDraftMode = 1;        // 默认游戏时间
        private int dtDraftH = 19;
        private int dtDraftM = 0;
        private string dtDraftHStr = "19";
        private string dtDraftMStr = "00";
        private string dtDraftCountdownMin = "15";

        private static string DtDigitsOnly(string s, int maxLen)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(maxLen);
            for (int i = 0; i < s.Length && sb.Length < maxLen; i++)
                if (s[i] >= '0' && s[i] <= '9') sb.Append(s[i]);
            return sb.ToString();
        }

        // 随手记自动保存（无损兼容原 notes.txt）
        private string dtNotesLastSavedText = null;
        private float dtNotesDirtyAt = -1f;

        // 2× 超采样 SDF 图标 + 程序合成清脆双音提醒音效（零外部音频依赖）
        private Texture2D dtRingTex = null;
        private Texture2D dtBellTex = null;
        private Texture2D dtClockTex = null;
        private AudioClip dtChimeClip = null;
        private AudioSource dtAudioSrc = null;

        private static long DtNowUnix()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        private string DtSavePath()
        {
            return Path.Combine(DataRoot, "daily_tasks.json");
        }

        private void DtLoad()
        {
            if (dtLoaded) return;
            dtLoaded = true;
            dtTasks.Clear();
            try
            {
                string p = DtSavePath();
                if (!File.Exists(p)) return;
                JArray arr = JArray.Parse(File.ReadAllText(p, Encoding.UTF8));
                for (int i = 0; i < arr.Count; i++)
                {
                    JObject jo = arr[i] as JObject;
                    if (jo == null) continue;
                    DailyTaskItem t = new DailyTaskItem();
                    t.id = jo["id"] != null ? (string)jo["id"] : Guid.NewGuid().ToString("N").Substring(0, 8);
                    t.title = jo["title"] != null ? (string)jo["title"] : "";
                    t.done = jo["done"] != null && (bool)jo["done"];
                    t.timeMode = jo["timeMode"] != null ? (int)jo["timeMode"] : 0;
                    t.targetH = jo["targetH"] != null ? (int)jo["targetH"] : 19;
                    t.targetM = jo["targetM"] != null ? (int)jo["targetM"] : 0;
                    t.triggerGameMin = jo["triggerGameMin"] != null ? (double)jo["triggerGameMin"] : 0.0;
                    t.triggerRealUnix = jo["triggerRealUnix"] != null ? (long)jo["triggerRealUnix"] : 0L;
                    t.ringing = jo["ringing"] != null && (bool)jo["ringing"];
                    t.alerted = jo["alerted"] != null && (bool)jo["alerted"];
                    t.createdUnix = jo["createdUnix"] != null ? (long)jo["createdUnix"] : 0L;
                    if (!string.IsNullOrEmpty(t.title)) dtTasks.Add(t);
                }
            }
            catch (Exception e) { Logger.LogWarning("[TASK] load fail: " + e.Message); }
        }

        private void DtSave()
        {
            try
            {
                JArray arr = new JArray();
                for (int i = 0; i < dtTasks.Count; i++)
                {
                    DailyTaskItem t = dtTasks[i];
                    if (t == null || string.IsNullOrEmpty(t.title)) continue;
                    JObject jo = new JObject();
                    jo["id"] = t.id;
                    jo["title"] = t.title;
                    jo["done"] = t.done;
                    jo["timeMode"] = t.timeMode;
                    jo["targetH"] = t.targetH;
                    jo["targetM"] = t.targetM;
                    jo["triggerGameMin"] = t.triggerGameMin;
                    jo["triggerRealUnix"] = t.triggerRealUnix;
                    jo["ringing"] = t.ringing;
                    jo["alerted"] = t.alerted;
                    jo["createdUnix"] = t.createdUnix;
                    arr.Add(jo);
                }
                WriteJsonAtomic(DtSavePath(), arr.ToString());
            }
            catch (Exception e) { Logger.LogWarning("[TASK] save fail: " + e.Message); }
        }

        // 程序合成清脆苹果风双音提醒铃（C6 1046.5Hz → E6 1318.5Hz 柔和钟琴包络，约 0.78 秒）
        private void DtPlayChime()
        {
            try
            {
                if (dtChimeClip == null)
                {
                    const int sr = 44100;
                    const float dur = 0.78f;
                    int len = (int)(sr * dur);
                    float[] data = new float[len];
                    for (int i = 0; i < len; i++)
                    {
                        float t = i / (float)sr;
                        float s = 0f;
                        // 音符 1: C6 (0.00s 起)
                        if (t >= 0f && t < 0.42f)
                        {
                            float env1 = Mathf.Min(1f, t / 0.008f) * Mathf.Exp(-t * 9.2f);
                            float w1 = Mathf.Sin(2f * Mathf.PI * 1046.50f * t)
                                     + 0.20f * Mathf.Sin(2f * Mathf.PI * 2093.00f * t)
                                     + 0.06f * Mathf.Sin(2f * Mathf.PI * 3139.50f * t);
                            s += w1 * env1 * 0.42f;
                        }
                        // 音符 2: E6 (0.15s 起，轻微叠音更有质感)
                        if (t >= 0.15f)
                        {
                            float t2 = t - 0.15f;
                            float env2 = Mathf.Min(1f, t2 / 0.008f) * Mathf.Exp(-t2 * 6.5f);
                            float w2 = Mathf.Sin(2f * Mathf.PI * 1318.51f * t2)
                                     + 0.18f * Mathf.Sin(2f * Mathf.PI * 2637.02f * t2)
                                     + 0.05f * Mathf.Sin(2f * Mathf.PI * 3955.53f * t2);
                            s += w2 * env2 * 0.46f;
                        }
                        data[i] = Mathf.Clamp(s, -0.95f, 0.95f);
                    }
                    dtChimeClip = AudioClip.Create("DailyTaskChime", len, 1, sr, false);
                    dtChimeClip.SetData(data, 0);
                }
                if (dtAudioSrc == null)
                {
                    GameObject go = new GameObject("ParaAIChat_TaskChime");
                    UnityEngine.Object.DontDestroyOnLoad(go);
                    dtAudioSrc = go.AddComponent<AudioSource>();
                    dtAudioSrc.playOnAwake = false;
                    dtAudioSrc.spatialBlend = 0f;
                    dtAudioSrc.ignoreListenerPause = true;
                }
                dtAudioSrc.volume = 0.55f;
                dtAudioSrc.PlayOneShot(dtChimeClip);
            }
            catch (Exception e) { Logger.LogWarning("[TASK] chime fail: " + e.Message); }
        }

        // 生成 2× 超采样 SDF 图标：空心圆环勾选框 / 提醒铃铛 / 时钟
        private void DtEnsureIcons()
        {
            if (dtRingTex == null)
            {
                const int S = 44;
                dtRingTex = new Texture2D(S, S, TextureFormat.ARGB32, false);
                dtRingTex.wrapMode = TextureWrapMode.Clamp;
                dtRingTex.filterMode = FilterMode.Bilinear;
                Color32[] px = new Color32[S * S];
                float c = S * 0.5f, rMid = 17.5f, halfW = 1.9f;
                for (int y = 0; y < S; y++)
                    for (int x = 0; x < S; x++)
                    {
                        float d = Mathf.Sqrt((x + 0.5f - c) * (x + 0.5f - c) + (y + 0.5f - c) * (y + 0.5f - c));
                        float a = Mathf.Clamp01(0.5f - (Mathf.Abs(d - rMid) - halfW));
                        px[y * S + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
                    }
                dtRingTex.SetPixels32(px);
                dtRingTex.Apply();
            }

            if (dtClockTex == null)
            {
                const int S = 36;
                dtClockTex = new Texture2D(S, S, TextureFormat.ARGB32, false);
                dtClockTex.wrapMode = TextureWrapMode.Clamp;
                dtClockTex.filterMode = FilterMode.Bilinear;
                Color32[] px = new Color32[S * S];
                float c = S * 0.5f;
                for (int y = 0; y < S; y++)
                    for (int x = 0; x < S; x++)
                    {
                        float fx = x + 0.5f, fy = y + 0.5f;
                        float dCircle = Mathf.Abs(Mathf.Sqrt((fx - c) * (fx - c) + (fy - c) * (fy - c)) - 13.0f) - 1.5f;
                        // 12 点指针向上（Texture2D y=0 在底部，所以向上是 fy > c）
                        float dH1 = DtSegDist(fx, fy, c, c, c, c + 7.5f) - 1.35f;
                        // 4 点指针向右下
                        float dH2 = DtSegDist(fx, fy, c, c, c + 5.5f, c - 3.2f) - 1.35f;
                        float d = Mathf.Min(dCircle, Mathf.Min(dH1, dH2));
                        float a = Mathf.Clamp01(0.5f - d);
                        px[y * S + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
                    }
                dtClockTex.SetPixels32(px);
                dtClockTex.Apply();
            }

            if (dtBellTex == null)
            {
                const int S = 36;
                dtBellTex = new Texture2D(S, S, TextureFormat.ARGB32, false);
                dtBellTex.wrapMode = TextureWrapMode.Clamp;
                dtBellTex.filterMode = FilterMode.Bilinear;
                Color32[] px = new Color32[S * S];
                float c = S * 0.5f;
                for (int y = 0; y < S; y++)
                    for (int x = 0; x < S; x++)
                    {
                        float fx = x + 0.5f, fy = y + 0.5f;
                        // 钟身（圆顶 + 下摆）+ 底部铃舌
                        float dTop = Mathf.Sqrt((fx - c) * (fx - c) + (fy - 20.5f) * (fy - 20.5f)) - 8.2f;
                        float bx = Mathf.Abs(fx - c) - Mathf.Lerp(10.5f, 8.2f, Mathf.Clamp01((fy - 11f) / 9.5f));
                        float by = Mathf.Max(11.0f - fy, fy - 20.5f);
                        float dBody = Mathf.Max(bx, by);
                        float dRim = DtSegDist(fx, fy, c - 11.2f, 11.0f, c + 11.2f, 11.0f) - 1.5f;
                        float dClap = Mathf.Sqrt((fx - c) * (fx - c) + (fy - 7.4f) * (fy - 7.4f)) - 2.3f;
                        float dKnob = Mathf.Sqrt((fx - c) * (fx - c) + (fy - 29.5f) * (fy - 29.5f)) - 1.8f;
                        float d = Mathf.Min(Mathf.Min(dTop, dBody), Mathf.Min(dRim, Mathf.Min(dClap, dKnob)));
                        float a = Mathf.Clamp01(0.5f - d);
                        px[y * S + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
                    }
                dtBellTex.SetPixels32(px);
                dtBellTex.Apply();
            }
        }

        private static float DtSegDist(float px, float py, float ax, float ay, float bx, float by)
        {
            float vx = bx - ax, vy = by - ay;
            float wx = px - ax, wy = py - ay;
            float c1 = vx * wx + vy * wy;
            if (c1 <= 0f) return Mathf.Sqrt(wx * wx + wy * wy);
            float c2 = vx * vx + vy * vy;
            if (c2 <= c1) return Mathf.Sqrt((px - bx) * (px - bx) + (py - by) * (py - by));
            float t = c1 / c2;
            float dx = px - (ax + t * vx), dy = py - (ay + t * vy);
            return Mathf.Sqrt(dx * dx + dy * dy);
        }

        private DailyTaskItem DtFindById(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            for (int i = 0; i < dtTasks.Count; i++)
                if (dtTasks[i].id == id) return dtTasks[i];
            return null;
        }

        private void DtSnoozeRealMinutes(DailyTaskItem t, int mins)
        {
            if (t == null) return;
            mins = Mathf.Clamp(mins, 1, 720);
            t.done = false;
            t.timeMode = 3;
            t.triggerRealUnix = DtNowUnix() + mins * 60L;
            DateTime localTarget = DateTime.Now.AddMinutes(mins);
            t.targetH = localTarget.Hour;
            t.targetM = localTarget.Minute;
            t.ringing = false;
            t.alerted = false;
            if (dtBannerTaskId == t.id) dtBannerTaskId = "";
            DtSave();
        }

        private void DtMarkDone(DailyTaskItem t, bool done)
        {
            if (t == null) return;
            t.done = done;
            if (done)
            {
                t.ringing = false;
                if (dtBannerTaskId == t.id) dtBannerTaskId = "";
            }
            DtSave();
        }

        private string DtTimeBadgeText(DailyTaskItem t)
        {
            if (t == null || t.timeMode == 0) return "无定时";
            if (t.ringing && !t.done) return "已到点";
            if (t.timeMode == 1)
                return "游戏 " + t.targetH.ToString("00") + ":" + t.targetM.ToString("00");
            if (t.timeMode == 2)
                return "现实 " + t.targetH.ToString("00") + ":" + t.targetM.ToString("00");
            long leftSec = t.triggerRealUnix - DtNowUnix();
            if (leftSec <= 0) return "即将提醒";
            int leftMin = Mathf.Max(1, (int)Math.Ceiling(leftSec / 60.0));
            return "现实 " + leftMin + "分后";
        }

        private string DtCountdownHint(DailyTaskItem t)
        {
            if (t == null || t.timeMode == 0) return "随时可打卡";
            if (t.ringing) return "已到点 · 没来得及可按现实分钟推迟";
            if (t.timeMode == 1)
            {
                try
                {
                    double diff = t.triggerGameMin - ParaTime.TotalMinutes;
                    if (diff > 0 && diff < 1440)
                    {
                        int h = (int)(diff / 60.0), m = (int)(diff % 60.0);
                        return "游戏 " + t.targetH.ToString("00") + ":" + t.targetM.ToString("00")
                            + " · 还有 " + (h > 0 ? (h + "时" + m + "分") : (Mathf.Max(1, m) + "分钟"));
                    }
                }
                catch { }
                return "游戏时间 " + t.targetH.ToString("00") + ":" + t.targetM.ToString("00");
            }
            long leftSec = t.triggerRealUnix - DtNowUnix();
            if (leftSec > 0)
            {
                int leftMin = Mathf.Max(1, (int)Math.Ceiling(leftSec / 60.0));
                return "现实 " + t.targetH.ToString("00") + ":" + t.targetM.ToString("00")
                    + " · 还有 " + (leftMin >= 60 ? ((leftMin / 60) + "时" + (leftMin % 60) + "分") : (leftMin + "分钟"));
            }
            return "现实时间 " + t.targetH.ToString("00") + ":" + t.targetM.ToString("00");
        }

        // 挂在 Update：每 0.5 秒检查游戏时间与现实时间任务，到点响铃并弹顶栏提醒
        private void TickDailyTasks()
        {
            // 随手记 1.2 秒静默自动保存
            if (dtNotesDirtyAt > 0f && Time.realtimeSinceStartup >= dtNotesDirtyAt)
            {
                dtNotesDirtyAt = -1f;
                DtSaveNotesNow();
            }

            float now = Time.realtimeSinceStartup;
            if (now < dtNextTickAt) return;
            dtNextTickAt = now + 0.5f;

            DtLoad();
            if (dtTasks.Count == 0) return;

            long nowUnix = DtNowUnix();
            double gameMin = 0.0;
            bool gamePaused = true;
            try { gameMin = ParaTime.TotalMinutes; gamePaused = ParaTime.IsPaused; } catch { }

            bool dirty = false;
            for (int i = 0; i < dtTasks.Count; i++)
            {
                DailyTaskItem t = dtTasks[i];
                if (t == null || t.done || t.alerted || t.timeMode == 0) continue;

                bool hit = false;
                if (t.timeMode == 1)
                {
                    if (!gamePaused && gameMin > 0.0 && gameMin >= t.triggerGameMin)
                        hit = true;
                }
                else
                {
                    if (t.triggerRealUnix > 0L && nowUnix >= t.triggerRealUnix)
                        hit = true;
                }

                if (hit)
                {
                    t.ringing = true;
                    t.alerted = true;
                    dirty = true;
                    dtBannerTaskId = t.id;
                    dtBannerUntil = Time.unscaledTime + 20f;
                    DtPlayChime();
                    Logger.LogInfo("[TASK] reminder fired: " + t.title + " (" + DtTimeBadgeText(t) + ")");
                }
            }
            if (dirty) DtSave();
        }

        private void DtSaveNotesNow()
        {
            try
            {
                if (!Directory.Exists(DataRoot)) Directory.CreateDirectory(DataRoot);
                string content = notesText ?? "";
                File.WriteAllText(NotesPath(), content, new UTF8Encoding(false));
                dtNotesLastSavedText = content;
                notesSavedAt = DateTime.Now.ToString("HH:mm");
            }
            catch (Exception e) { lastError = e.Message; }
        }

        // 顶部灵动岛风格悬浮提醒横幅（即使手机收起或切到微信/音乐也能到点弹出，适配 2K/4K 缩放！）
        private void DrawDailyTaskBanner()
        {
            if (string.IsNullOrEmpty(dtBannerTaskId)) return;
            if (Time.unscaledTime > dtBannerUntil) { dtBannerTaskId = ""; return; }
            DailyTaskItem t = DtFindById(dtBannerTaskId);
            if (t == null || t.done) { dtBannerTaskId = ""; return; }

            BuildAppUi();
            DtEnsureIcons();

            float s = Mathf.Clamp(sc, 0.8f, 1.4f);
            float scrW = Screen.width / s;
            float bw = Mathf.Min(326f, scrW - 24f);
            float bh = 58f;
            float bx = Mathf.Round((scrW - bw) * 0.5f);
            float by = 14f;

            Matrix4x4 oldM = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1f));
            Rect r = new Rect(bx, by, bw, bh);

            // 跟随当前日间/夜间主题（与微信顶部横幅同款质感：日间纯净白底、夜间深色磨砂）
            Color rimCol = darkMode ? new Color(1f, 0.584f, 0f, 0.45f) : WxLine;
            Color bgCol = WxFloat;
            Color ttlCol = WxInk;
            Color subCol = darkMode ? new Color(1f, 0.78f, 0.42f, 0.92f) : new Color(0.85f, 0.47f, 0.02f, 1f);
            Color bellBgCol = new Color(1f, 0.584f, 0f, darkMode ? 0.22f : 0.14f);
            Color bellIcCol = darkMode ? new Color(1f, 0.65f, 0.12f, 1f) : new Color(0.92f, 0.50f, 0.02f, 1f);
            Color snBgCol = new Color(1f, 0.584f, 0f, darkMode ? 0.24f : 0.14f);
            Color snTxCol = darkMode ? new Color(1f, 0.75f, 0.32f, 1f) : new Color(0.85f, 0.45f, 0.02f, 1f);
            Color xBgCol = darkMode ? new Color(1f, 1f, 1f, 0.10f) : new Color(0f, 0f, 0f, 0.06f);
            Color xIcCol = darkMode ? new Color(0.8f, 0.84f, 0.9f, 0.9f) : WxSub;

            ApStrokeBox(r, 19f, bgCol, rimCol);

            // 左侧铃铛图标圆徽（严格垂直居中）
            Rect bellBg = new Rect(r.x + 12f, Mathf.Round(r.y + (bh - 32f) * 0.5f), 32f, 32f);
            ApFill(bellBg, 16f, bellBgCol);
            Color prev = GUI.color;
            GUI.color = bellIcCol;
            GUI.DrawTexture(new Rect(bellBg.x + 7f, bellBg.y + 7f, 18f, 18f), dtBellTex, ScaleMode.ScaleToFit);
            GUI.color = prev;

            // 右侧 3 个视觉化操作按钮（严格垂直居中：✓ 完成 / +10m 推迟 / × 收起）
            float btnY = Mathf.Round(r.y + (bh - 26f) * 0.5f);
            Rect xR = new Rect(r.xMax - 34f, btnY, 24f, 26f);
            Rect snR = new Rect(xR.x - 46f, btnY, 40f, 26f);
            Rect okR = new Rect(snR.x - 32f, btnY, 26f, 26f);

            // 中间标题 + 副标题（不与右侧按钮重叠）
            float txX = bellBg.xMax + 10f;
            float txW = okR.x - txX - 8f;
            string ttl = t.title.Length > 14 ? (t.title.Substring(0, 13) + "…") : t.title;
            GUI.Label(new Rect(txX, r.y + 10f, txW, 20f), ttl, St(13, ttlCol, TextAnchor.MiddleLeft, false));
            string sub = (t.timeMode == 1 ? ("游戏 " + t.targetH.ToString("00") + ":" + t.targetM.ToString("00")) : "现实时间") + " · 到点提醒";
            GUI.Label(new Rect(txX, r.y + 31f, txW, 16f), sub, St(10, subCol, TextAnchor.MiddleLeft, false));

            // 按钮 1：绿色勾选圆钮（标记完成）
            ApFill(okR, 13f, new Color(0.133f, 0.773f, 0.369f, 0.95f));
            IcDraw(new Rect(okR.x + 6f, okR.y + 6f, 14f, 14f), "check", Color.white);
            if (GUI.Button(okR, GUIContent.none, GUIStyle.none)) { GUI.matrix = oldM; DtMarkDone(t, true); return; }

            // 按钮 2：+10m 现实推迟胶囊
            ApFill(snR, 13f, snBgCol);
            GUI.Label(snR, "+10m", St(10, snTxCol, TextAnchor.MiddleCenter, false));
            if (GUI.Button(snR, GUIContent.none, GUIStyle.none)) { GUI.matrix = oldM; DtSnoozeRealMinutes(t, 10); return; }

            // 按钮 3：× 关闭横幅
            ApFill(new Rect(xR.x, xR.y + 1f, 24f, 24f), 12f, xBgCol);
            IcDraw(new Rect(xR.x + 6f, xR.y + 7f, 12f, 12f), "x", xIcCol);
            if (GUI.Button(xR, GUIContent.none, GUIStyle.none)) { GUI.matrix = oldM; dtBannerTaskId = ""; return; }

            // 点击横幅主体打开备忘录「待办」页
            if (GUI.Button(new Rect(r.x, r.y, okR.x - r.x - 4f, r.height), GUIContent.none, GUIStyle.none))
            {
                open = true;
                dtEditingNote = null;
                dtTab = 1;
                page = 10;
            }
            GUI.matrix = oldM;
        }

        private string DtNotesListPath()
        {
            return Path.Combine(DataRoot, "notes_list.json");
        }

        private void DtLoadNotesList()
        {
            if (dtNotesListLoaded) return;
            dtNotesListLoaded = true;
            dtNotes.Clear();
            try
            {
                string p = DtNotesListPath();
                if (File.Exists(p))
                {
                    JArray arr = JArray.Parse(File.ReadAllText(p, Encoding.UTF8));
                    for (int i = 0; i < arr.Count; i++)
                    {
                        JObject jo = arr[i] as JObject;
                        if (jo == null) continue;
                        NoteDocItem nd = new NoteDocItem();
                        nd.id = jo["id"] != null ? (string)jo["id"] : Guid.NewGuid().ToString("N").Substring(0, 8);
                        nd.title = jo["title"] != null ? (string)jo["title"] : "";
                        nd.body = jo["body"] != null ? (string)jo["body"] : "";
                        nd.tag = jo["tag"] != null ? (string)jo["tag"] : "";
                        nd.pinned = jo["pinned"] != null && (bool)jo["pinned"];
                        nd.updatedUnix = jo["updatedUnix"] != null ? (long)jo["updatedUnix"] : DtNowUnix();
                        dtNotes.Add(nd);
                    }
                    return;
                }
                // 首次升级：把旧 notes.txt 无损迁移为第一篇笔记
                string oldP = NotesPath();
                if (File.Exists(oldP))
                {
                    string oldTxt = (File.ReadAllText(oldP, Encoding.UTF8) ?? "").Trim();
                    if (oldTxt.Length > 0)
                    {
                        NoteDocItem mig = new NoteDocItem();
                        mig.id = Guid.NewGuid().ToString("N").Substring(0, 8);
                        mig.title = "随手记";
                        mig.body = oldTxt;
                        mig.tag = "日常";
                        mig.updatedUnix = DtNowUnix();
                        dtNotes.Add(mig);
                        DtSaveNotesList();
                    }
                }
            }
            catch (Exception e) { Logger.LogWarning("[NOTES] load fail: " + e.Message); }
        }

        private void DtSaveNotesList()
        {
            try
            {
                JArray arr = new JArray();
                for (int i = 0; i < dtNotes.Count; i++)
                {
                    NoteDocItem nd = dtNotes[i];
                    if (nd == null) continue;
                    JObject jo = new JObject();
                    jo["id"] = nd.id;
                    jo["title"] = nd.title ?? "";
                    jo["body"] = nd.body ?? "";
                    jo["tag"] = nd.tag ?? "";
                    jo["pinned"] = nd.pinned;
                    jo["updatedUnix"] = nd.updatedUnix;
                    arr.Add(jo);
                }
                WriteJsonAtomic(DtNotesListPath(), arr.ToString());
            }
            catch (Exception e) { Logger.LogWarning("[NOTES] save fail: " + e.Message); }
        }

        private void DtOpenNoteEditor(NoteDocItem doc)
        {
            if (doc == null)
            {
                doc = new NoteDocItem();
                doc.id = "";
                doc.title = "";
                doc.body = "";
                doc.tag = string.IsNullOrEmpty(dtNoteTagFilter) ? "" : dtNoteTagFilter;
                doc.pinned = false;
                doc.updatedUnix = DtNowUnix();
            }
            dtEditingNote = doc;
            dtEditNoteTitle = doc.title ?? "";
            dtEditNoteBody = doc.body ?? "";
            dtEditNoteTag = doc.tag ?? "";
            dtEditNotePinned = doc.pinned;
            dtNoteEditScroll = Vector2.zero;
        }

        private void DtCommitNoteEditor()
        {
            if (dtEditingNote == null) return;
            string ttl = (dtEditNoteTitle ?? "").Trim();
            string bd = (dtEditNoteBody ?? "").TrimEnd();
            if (ttl.Length == 0 && bd.Trim().Length == 0)
            {
                if (!string.IsNullOrEmpty(dtEditingNote.id))
                {
                    dtNotes.Remove(dtEditingNote);
                    DtSaveNotesList();
                }
                dtEditingNote = null;
                return;
            }
            if (string.IsNullOrEmpty(dtEditingNote.id))
            {
                dtEditingNote.id = Guid.NewGuid().ToString("N").Substring(0, 8);
                dtNotes.Insert(0, dtEditingNote);
            }
            dtEditingNote.title = ttl;
            dtEditingNote.body = bd;
            dtEditingNote.tag = dtEditNoteTag ?? "";
            dtEditingNote.pinned = dtEditNotePinned;
            dtEditingNote.updatedUnix = DtNowUnix();
            DtSaveNotesList();
            dtEditingNote = null;
        }

        private static string DtFormatNoteDate(long unixSec, bool withTime)
        {
            try
            {
                DateTime dt = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(unixSec).ToLocalTime();
                if (withTime) return dt.Month + "月" + dt.Day + "日 " + dt.ToString("HH:mm");
                return dt.Year == DateTime.Now.Year ? (dt.Month + "月" + dt.Day + "日") : (dt.Year + "年" + dt.Month + "月" + dt.Day + "日");
            }
            catch { return ""; }
        }

        private void DtDrawAmberFab(Rect r)
        {
            Color fabCol = new Color(1f, 0.65f, 0.08f, 1f);
            ApFill(new Rect(r.x, r.y + 3f, r.width, r.height), r.width * 0.5f, new Color(fabCol.r, fabCol.g, fabCol.b, 0.24f));
            ApFill(r, r.width * 0.5f, fabCol);
            float cx = Mathf.Round(r.x + r.width * 0.5f);
            float cy = Mathf.Round(r.y + r.height * 0.5f);
            ApFill(new Rect(cx - 8f, cy - 1.2f, 16f, 2.4f), 1.2f, Color.white);
            ApFill(new Rect(cx - 1.2f, cy - 8f, 2.4f, 16f), 1.2f, Color.white);
        }

        private void DtOpenSheet(DailyTaskItem edit)
        {
            dtSheetOpen = true;
            dtFocusTitlePending = true;
            if (edit == null)
            {
                dtEditId = "";
                dtDraftTitle = "";
                dtDraftMode = 1;
                try
                {
                    float mod = ParaTime.MinutesOfDay;
                    int nextH = ((int)(mod / 60f) + 1) % 24;
                    dtDraftH = nextH;
                    dtDraftM = 0;
                }
                catch { dtDraftH = 19; dtDraftM = 0; }
                dtDraftCountdownMin = "15";
            }
            else
            {
                dtEditId = edit.id;
                dtDraftTitle = edit.title;
                dtDraftMode = edit.timeMode;
                dtDraftH = edit.targetH;
                dtDraftM = edit.targetM;
                dtDraftCountdownMin = "15";
            }
            dtDraftHStr = Mathf.Clamp(dtDraftH, 0, 23).ToString("00");
            dtDraftMStr = Mathf.Clamp(dtDraftM, 0, 59).ToString("00");
        }

        private void DtCommitSheet()
        {
            string ttl = (dtDraftTitle ?? "").Trim();
            if (ttl.Length == 0) return;

            int ph;
            if (int.TryParse((dtDraftHStr ?? "").Trim(), out ph)) dtDraftH = Mathf.Clamp(ph, 0, 23);
            int pm;
            if (int.TryParse((dtDraftMStr ?? "").Trim(), out pm)) dtDraftM = Mathf.Clamp(pm, 0, 59);

            DailyTaskItem t = string.IsNullOrEmpty(dtEditId) ? null : DtFindById(dtEditId);
            if (t == null)
            {
                t = new DailyTaskItem();
                t.id = Guid.NewGuid().ToString("N").Substring(0, 8);
                t.createdUnix = DtNowUnix();
                dtTasks.Insert(0, t);
            }
            t.title = ttl;
            t.done = false;
            t.ringing = false;
            t.alerted = false;
            t.timeMode = dtDraftMode;
            t.targetH = Mathf.Clamp(dtDraftH, 0, 23);
            t.targetM = Mathf.Clamp(dtDraftM, 0, 59);

            if (t.timeMode == 1)
            {
                double nowTotal = 0.0; float nowMod = 0f;
                try { nowTotal = ParaTime.TotalMinutes; nowMod = ParaTime.MinutesOfDay; } catch { }
                double targetMod = t.targetH * 60.0 + t.targetM;
                double dayStart = nowTotal - nowMod;
                if (targetMod <= nowMod + 1.0) dayStart += 1440.0; // 已过时刻自动设到明天
                t.triggerGameMin = dayStart + targetMod;
                t.triggerRealUnix = 0L;
            }
            else if (t.timeMode == 2)
            {
                DateTime nowLocal = DateTime.Now;
                DateTime tgt = new DateTime(nowLocal.Year, nowLocal.Month, nowLocal.Day, t.targetH, t.targetM, 0, DateTimeKind.Local);
                if (tgt <= nowLocal.AddSeconds(15)) tgt = tgt.AddDays(1);
                t.triggerRealUnix = (long)(tgt.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                t.triggerGameMin = 0.0;
            }
            else if (t.timeMode == 3)
            {
                int mins = 15;
                int.TryParse((dtDraftCountdownMin ?? "15").Trim(), out mins);
                mins = Mathf.Clamp(mins, 1, 720);
                t.triggerRealUnix = DtNowUnix() + mins * 60L;
                DateTime tgt = DateTime.Now.AddMinutes(mins);
                t.targetH = tgt.Hour;
                t.targetM = tgt.Minute;
                t.triggerGameMin = 0.0;
            }
            else
            {
                t.triggerGameMin = 0.0;
                t.triggerRealUnix = 0L;
            }

            if (dtBannerTaskId == t.id) dtBannerTaskId = "";
            dtSheetOpen = false;
            DtSave();
        }

        // 选出最该放在顶部「灵动焦点卡」里的那条任务（已到点 > 最近提醒 > 第一条未完成）
        private DailyTaskItem DtPickFocusTask()
        {
            DailyTaskItem best = null;
            int bestPrio = -1;
            double bestScore = double.MaxValue;
            long nowU = DtNowUnix();
            double nowG = 0.0;
            try { nowG = ParaTime.TotalMinutes; } catch { }

            for (int i = 0; i < dtTasks.Count; i++)
            {
                DailyTaskItem t = dtTasks[i];
                if (t == null || t.done) continue;
                int prio = t.ringing ? 3 : (t.timeMode != 0 ? 2 : 1);
                double score = 0.0;
                if (t.timeMode == 1) score = Math.Max(0.0, t.triggerGameMin - nowG);
                else if (t.timeMode == 2 || t.timeMode == 3) score = Math.Max(0.0, (t.triggerRealUnix - nowU) / 60.0);
                if (prio > bestPrio || (prio == bestPrio && score < bestScore))
                {
                    bestPrio = prio;
                    bestScore = score;
                    best = t;
                }
            }
            return best;
        }

        // ================= 备忘录主页面（page = 10 · 小米笔记风：笔记双列瀑布流 + 待办极简卡片） =================
        private void DrawDailyTaskPage(float top)
        {
            ApBg();
            BuildAppUi();
            DtEnsureIcons();
            DtLoad();
            DtLoadNotesList();

            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;

            // 若正在编辑单篇笔记，直接渲染极简全屏编辑页
            if (dtEditingNote != null)
            {
                DrawNoteEditorPage(top, px, pw);
                return;
            }

            float y = top + 6f;

            // 顶栏：左侧极简返回圆钮 + 超大号「笔记 / 待办」双 Tab（零多余装饰）
            WxBackBtn(new Rect(px, y + 6f, 26f, 26f));
            if (!dtSheetOpen && GUI.Button(new Rect(px - 6f, y, 38f, 38f), GUIContent.none, GUIStyle.none))
            {
                dtSheetOpen = false;
                page = 0;
                return;
            }

            GUIStyle tabOn = St(20, WxInk, TextAnchor.MiddleLeft, false);
            GUIStyle tabOff = St(20, WxDim, TextAnchor.MiddleLeft, false);
            Rect tNoteR = new Rect(px + 38f, y + 2f, 46f, 32f);
            Rect tTodoR = new Rect(tNoteR.xMax + 14f, y + 2f, 46f, 32f);
            GUI.Label(tNoteR, "笔记", dtTab == 0 ? tabOn : tabOff);
            GUI.Label(tTodoR, "待办", dtTab == 1 ? tabOn : tabOff);
            // 底部 2.5px 暖琥珀指示短条，给两个大字稳住同一条视觉基线
            Rect actTabR = (dtTab == 0) ? tNoteR : tTodoR;
            ApFill(new Rect(actTabR.x + 8f, actTabR.yMax - 1f, 24f, 2.5f), 1.25f, new Color(1f, 0.65f, 0.08f, 1f));
            if (!dtSheetOpen && GUI.Button(tNoteR, GUIContent.none, GUIStyle.none)) { dtTab = 0; dtSheetOpen = false; }
            if (!dtSheetOpen && GUI.Button(tTodoR, GUIContent.none, GUIStyle.none)) { dtTab = 1; dtSheetOpen = false; }

            y += 46f;

            if (dtTab == 0)
                DrawNotesMasonryTab(px, y, pw);
            else
                DrawTodosMinimalTab(px, y, pw);
        }

        // ---------- Tab 0：笔记双列瀑布流（搜索框 + 分类胶囊 + 双列卡片 + 暖黄悬浮 +） ----------
        private void DrawNotesMasonryTab(float px, float y, float pw)
        {
            Color amber = new Color(1f, 0.65f, 0.08f, 1f);

            // 1) 柔和圆角搜索框
            Rect sr = new Rect(px, y, pw, 34f);
            ApFill(sr, 17f, darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.05f));
            IcDraw(new Rect(sr.x + 12f, sr.y + 10f, 14f, 14f), "search", WxDim);
            Rect sIn = new Rect(sr.x + 32f, sr.y + 6f, sr.width - 62f, 22f);
            ApGhostTx(sIn, "搜索笔记", dtNoteSearch);
            GUI.SetNextControlName("dt_note_search");
            dtNoteSearch = GUI.TextField(sIn, dtNoteSearch ?? "", 40, apInput);
            if (!string.IsNullOrEmpty(dtNoteSearch))
            {
                Rect clrR = new Rect(sr.xMax - 28f, sr.y + 5f, 24f, 24f);
                IcDraw(new Rect(clrR.x + 6f, clrR.y + 6f, 12f, 12f), "x", WxDim);
                if (GUI.Button(clrR, GUIContent.none, GUIStyle.none)) dtNoteSearch = "";
            }
            y += 42f;

            // 2) 分类筛选胶囊条：全部 + 日常 / 灵感 / 设定 / 清单
            float tx = px;
            string[] allTags = new string[] { "", "日常", "灵感", "设定", "清单" };
            for (int ti = 0; ti < allTags.Length; ti++)
            {
                string tv = allTags[ti];
                string lbl = string.IsNullOrEmpty(tv) ? "全部" : tv;
                bool active = (dtNoteTagFilter == tv);
                float tw = 46f;
                Rect tr = new Rect(tx, y, tw, 24f);
                if (active)
                {
                    ApFill(tr, 12f, darkMode ? new Color(amber.r, amber.g, amber.b, 0.24f) : new Color(amber.r, amber.g, amber.b, 0.16f));
                    GUI.Label(tr, lbl, St(11, amber, TextAnchor.MiddleCenter, true));
                }
                else
                {
                    ApFill(tr, 12f, WxFloat);
                    GUI.Label(tr, lbl, St(11, WxSub, TextAnchor.MiddleCenter, false));
                }
                if (GUI.Button(tr, GUIContent.none, GUIStyle.none)) { dtNoteTagFilter = tv; dtNotesGridScroll = Vector2.zero; }
                tx = tr.xMax + 7f;
            }
            y += 34f;

            // 过滤与排序（置顶优先，其次按更新时间倒序）
            string q = (dtNoteSearch ?? "").Trim().ToLowerInvariant();
            List<NoteDocItem> shown = new List<NoteDocItem>();
            for (int i = 0; i < dtNotes.Count; i++)
            {
                NoteDocItem nd = dtNotes[i];
                if (nd == null) continue;
                if (!string.IsNullOrEmpty(dtNoteTagFilter) && nd.tag != dtNoteTagFilter) continue;
                if (q.Length > 0)
                {
                    bool hit = ((nd.title ?? "").ToLowerInvariant().Contains(q))
                            || ((nd.body ?? "").ToLowerInvariant().Contains(q))
                            || ((nd.tag ?? "").ToLowerInvariant().Contains(q));
                    if (!hit) continue;
                }
                shown.Add(nd);
            }
            shown.Sort(delegate (NoteDocItem a, NoteDocItem b)
            {
                if (a.pinned != b.pinned) return a.pinned ? -1 : 1;
                return b.updatedUnix.CompareTo(a.updatedUnix);
            });

            // 3) 双列瀑布流滚动区
            float viewH = PanelRect.y + H - y - 14f;
            if (viewH < 120f) viewH = 120f;
            Rect viewR = new Rect(px, y, pw, viewH);
            float cw = pw - 2f;
            float colGap = 10f;
            float colW = Mathf.Floor((cw - colGap) * 0.5f);

            GUIStyle cardTtlSt = St(13, WxInk, TextAnchor.UpperLeft, true);
            cardTtlSt.wordWrap = true;
            GUIStyle cardBodySt = St(11, WxSub, TextAnchor.UpperLeft, false);
            cardBodySt.wordWrap = true;
            GUIStyle cardDateSt = St(10, WxDim, TextAnchor.MiddleLeft, false);

            float[] colY = new float[] { 4f, 4f };
            List<Rect> cardRects = new List<Rect>(shown.Count);
            List<string> cardBodies = new List<string>(shown.Count);
            List<string> cardTitles = new List<string>(shown.Count);
            for (int i = 0; i < shown.Count; i++)
            {
                NoteDocItem nd = shown[i];
                string ttl = !string.IsNullOrEmpty(nd.title) ? nd.title : "无标题";
                if (nd.pinned) ttl = "置顶 · " + ttl;
                if (ttl.Length > 24) ttl = ttl.Substring(0, 23) + "…";
                string bd = (nd.body ?? "").Trim();
                if (bd.Length > 76) bd = bd.Substring(0, 75) + "…";

                float textW = colW - 22f;
                bool isLong = (bd.Length > 22) || (bd.IndexOf('\n') >= 0 && bd.Length > 10);
                float ch = isLong ? 128f : 100f;

                int col = (colY[0] <= colY[1]) ? 0 : 1;
                float cx = col * (colW + colGap);
                cardRects.Add(new Rect(cx, colY[col], colW, ch));
                cardTitles.Add(ttl);
                cardBodies.Add(bd);
                colY[col] += ch + 10f;
            }
            float contentH = Mathf.Max(viewH, Mathf.Max(colY[0], colY[1]) + 64f);

            // 右下角暖黄悬浮 + 按钮区域先拦截点击，防止穿透到下面卡片
            Rect fabR = new Rect(px + pw - 50f, PanelRect.y + H - 64f, 46f, 46f);
            bool fabClicked = false;
            if (Event.current.type == EventType.MouseDown && fabR.Contains(Event.current.mousePosition))
            {
                fabClicked = true;
                Event.current.Use();
            }

            dtNotesGridScroll = DragScroll("dt_notes_grid", viewR, dtNotesGridScroll, contentH);
            dtNotesGridScroll = GUI.BeginScrollView(viewR, dtNotesGridScroll, new Rect(0f, 0f, cw, contentH),
                false, false, GUIStyle.none, GUIStyle.none);

            if (shown.Count == 0)
            {
                ApEmpty(new Rect(0f, 36f, cw, 160f), "notebook-pen",
                    q.Length > 0 ? "没有找到匹配的笔记" : "还没有笔记",
                    q.Length > 0 ? "换个关键词试试" : "点右下角 + 开始记录灵感与设定");
            }
            else
            {
                for (int i = 0; i < shown.Count; i++)
                {
                    NoteDocItem nd = shown[i];
                    Rect cr = cardRects[i];
                    ApCard(cr);
                    float textW = cr.width - 22f;
                    float ty = cr.y + 12f;
                    float th = Mathf.Min(36f, Mathf.Max(18f, cardTtlSt.CalcHeight(new GUIContent(cardTitles[i]), textW)));
                    GUI.Label(new Rect(cr.x + 11f, ty, textW, th), cardTitles[i], cardTtlSt);
                    ty += th;
                    if (cardBodies[i].Length > 0)
                    {
                        ty += 6f;
                        float bh = Mathf.Min(64f, Mathf.Max(16f, cardBodySt.CalcHeight(new GUIContent(cardBodies[i]), textW)));
                        GUI.Label(new Rect(cr.x + 11f, ty, textW, bh), cardBodies[i], cardBodySt);
                    }
                    string dateStr = DtFormatNoteDate(nd.updatedUnix, false);
                    if (!string.IsNullOrEmpty(nd.tag)) dateStr += " · " + nd.tag;
                    GUI.Label(new Rect(cr.x + 11f, cr.yMax - 24f, textW, 16f), dateStr, cardDateSt);
                    if (GUI.Button(cr, GUIContent.none, GUIStyle.none))
                        DtOpenNoteEditor(nd);
                }
            }
            GUI.EndScrollView();

            DtDrawAmberFab(fabR);
            if (fabClicked) DtOpenNoteEditor(null);
        }

        // ---------- 极简全屏笔记编辑页（无框标题 + 日期字数 + 标签 + 无框正文） ----------
        private void DrawNoteEditorPage(float top, float px, float pw)
        {
            Color amber = new Color(1f, 0.65f, 0.08f, 1f);
            float y = top + 6f;

            // 顶栏：← 返回（自动保存） | 置顶 + 删除 + ✓ 保存
            WxBackBtn(new Rect(px, y + 4f, 26f, 26f));
            if (GUI.Button(new Rect(px - 6f, y - 2f, 38f, 38f), GUIContent.none, GUIStyle.none))
            {
                DtCommitNoteEditor();
                return;
            }

            Rect okR = new Rect(px + pw - 28f, y + 4f, 26f, 26f);
            IcDraw(new Rect(okR.x + 5f, okR.y + 5f, 16f, 16f), "check", amber);
            if (GUI.Button(okR, GUIContent.none, GUIStyle.none)) { DtCommitNoteEditor(); return; }

            float rightX = okR.x - 8f;
            if (!string.IsNullOrEmpty(dtEditingNote.id))
            {
                Rect delR = new Rect(rightX - 26f, y + 4f, 26f, 26f);
                IcDraw(new Rect(delR.x + 6f, delR.y + 6f, 14f, 14f), "trash", WxDim);
                if (GUI.Button(delR, GUIContent.none, GUIStyle.none))
                {
                    dtNotes.Remove(dtEditingNote);
                    DtSaveNotesList();
                    dtEditingNote = null;
                    return;
                }
                rightX = delR.x - 8f;
            }

            Rect pinR = new Rect(rightX - 44f, y + 5f, 44f, 24f);
            ApFill(pinR, 12f, dtEditNotePinned ? new Color(amber.r, amber.g, amber.b, 0.18f)
                : (darkMode ? new Color(1f, 1f, 1f, 0.07f) : new Color(0f, 0f, 0f, 0.05f)));
            GUI.Label(pinR, dtEditNotePinned ? "已置顶" : "置顶", St(10, dtEditNotePinned ? amber : WxSub, TextAnchor.MiddleCenter, false));
            if (GUI.Button(pinR, GUIContent.none, GUIStyle.none)) dtEditNotePinned = !dtEditNotePinned;

            y += 44f;

            float cardH = PanelRect.y + H - y - 14f;
            if (cardH < 180f) cardH = 180f;
            Rect cardR = new Rect(px, y, pw, cardH);
            ApCard(cardR);

            float ix = cardR.x + 14f;
            float iw = cardR.width - 28f;
            float iy = cardR.y + 12f;

            // 无框大号标题输入
            GUIStyle ttlSt = St(18, WxInk, TextAnchor.MiddleLeft, true);
            ttlSt.normal.background = null;
            ttlSt.focused.background = null;
            ttlSt.hover.background = null;
            ttlSt.active.background = null;
            ttlSt.padding = new RectOffset(0, 0, 0, 0);
            Rect tInR = new Rect(ix, iy, iw, 28f);
            if (string.IsNullOrEmpty(dtEditNoteTitle))
                GUI.Label(tInR, "标题", St(18, WxDim, TextAnchor.MiddleLeft, true));
            GUI.SetNextControlName("dt_note_ttl");
            dtEditNoteTitle = GUI.TextField(tInR, dtEditNoteTitle ?? "", 60, ttlSt);
            iy += 32f;

            int charCnt = (dtEditNoteBody ?? "").Trim().Length;
            string meta = DtFormatNoteDate(dtEditingNote.updatedUnix > 0 ? dtEditingNote.updatedUnix : DtNowUnix(), true) + "   " + charCnt + " 字";
            GUI.Label(new Rect(ix, iy, iw, 16f), meta, St(10, WxDim, TextAnchor.MiddleLeft, false));
            iy += 22f;

            float tagX = ix;
            string[] eTags = new string[] { "", "日常", "灵感", "设定", "清单" };
            for (int ti = 0; ti < eTags.Length; ti++)
            {
                string tv = eTags[ti];
                string lbl = string.IsNullOrEmpty(tv) ? "无分类" : tv;
                float tw = string.IsNullOrEmpty(tv) ? 48f : 40f;
                Rect tr = new Rect(tagX, iy, tw, 20f);
                bool on = (dtEditNoteTag == tv);
                ApFill(tr, 10f, on ? new Color(amber.r, amber.g, amber.b, 0.18f)
                    : (darkMode ? new Color(1f, 1f, 1f, 0.06f) : new Color(0f, 0f, 0f, 0.04f)));
                GUI.Label(tr, lbl, St(10, on ? amber : WxSub, TextAnchor.MiddleCenter, false));
                if (GUI.Button(tr, GUIContent.none, GUIStyle.none)) dtEditNoteTag = tv;
                tagX = tr.xMax + 6f;
            }
            iy += 28f;

            ApLine(ix, iy, iw);
            iy += 8f;

            float bodyH = cardR.yMax - iy - 12f;
            if (bodyH < 80f) bodyH = 80f;
            Rect bodyView = new Rect(ix, iy, iw, bodyH);
            string curBody = dtEditNoteBody ?? "";
            float contentH = Mathf.Max(bodyH, apArea.CalcHeight(new GUIContent(curBody), iw - 4f) + 32f);
            if (curBody.Length == 0)
                GUI.Label(new Rect(bodyView.x, bodyView.y + 2f, iw, 20f), "开始书写…", St(13, WxDim, TextAnchor.UpperLeft, false));
            dtNoteEditScroll = DragScroll("dt_note_edit", bodyView, dtNoteEditScroll, contentH);
            dtNoteEditScroll = GUI.BeginScrollView(bodyView, dtNoteEditScroll,
                new Rect(0f, 0f, iw - 2f, contentH), false, false, GUIStyle.none, GUIStyle.none);
            GUI.SetNextControlName("dt_note_body");
            dtEditNoteBody = GUI.TextArea(new Rect(0f, 0f, iw - 2f, contentH), curBody, 20000, apArea);
            GUI.EndScrollView();
        }

        // ---------- Tab 1：待办极简清单（单列圆角卡片 + Things 3 悬浮写待办浮卡） ----------
        private void DrawTodosMinimalTab(float px, float y, float pw)
        {
            float viewH = PanelRect.y + H - y - 14f;
            if (viewH < 100f) viewH = 100f;
            Rect viewR = new Rect(px, y, pw, viewH);
            float cw = pw - 2f;

            List<DailyTaskItem> pending = new List<DailyTaskItem>();
            List<DailyTaskItem> doneList = new List<DailyTaskItem>();
            for (int i = 0; i < dtTasks.Count; i++)
            {
                DailyTaskItem it = dtTasks[i];
                if (it == null) continue;
                if (it.done) doneList.Add(it);
                else pending.Add(it);
            }

            float contentH = 4f
                + pending.Count * 64f
                + (doneList.Count > 0 ? (28f + doneList.Count * 54f + 8f) : 0f)
                + (dtTasks.Count == 0 ? 180f : 70f);

            Rect fabR = new Rect(px + pw - 50f, PanelRect.y + H - 64f, 46f, 46f);
            bool fabClicked = false;
            if (!dtSheetOpen && Event.current.type == EventType.MouseDown && fabR.Contains(Event.current.mousePosition))
            {
                fabClicked = true;
                Event.current.Use();
            }

            if (!dtSheetOpen)
                dtScroll = DragScroll("daily_tasks", viewR, dtScroll, contentH);
            dtScroll = GUI.BeginScrollView(viewR, dtScroll, new Rect(0f, 0f, cw, Mathf.Max(viewH, contentH)),
                false, false, GUIStyle.none, GUIStyle.none);

            float cy = 4f;
            if (dtTasks.Count == 0)
            {
                ApEmpty(new Rect(0f, 36f, cw, 160f), "notebook-pen", "还没有待办", "点右下角 + 添加待办，支持游戏/现实时间提醒");
            }
            else
            {
                for (int i = 0; i < pending.Count; i++)
                {
                    DrawMinimalTodoRow(pending[i], 0f, cy, cw, false);
                    cy += 64f;
                }
                if (doneList.Count > 0)
                {
                    cy += 4f;
                    GUI.Label(new Rect(4f, cy, cw - 90f, 20f), "已完成（" + doneList.Count + "）", St(11, WxDim, TextAnchor.MiddleLeft, false));
                    Rect clrR = new Rect(cw - 72f, cy, 70f, 20f);
                    GUI.Label(clrR, "清空已完成", St(10, WxDim, TextAnchor.MiddleRight, false));
                    if (!dtSheetOpen && GUI.Button(clrR, GUIContent.none, GUIStyle.none))
                    {
                        for (int k = dtTasks.Count - 1; k >= 0; k--)
                            if (dtTasks[k] != null && dtTasks[k].done) dtTasks.RemoveAt(k);
                        DtSave();
                    }
                    cy += 24f;
                    for (int i = 0; i < doneList.Count; i++)
                    {
                        DrawMinimalTodoRow(doneList[i], 0f, cy, cw, true);
                        cy += 54f;
                    }
                }
            }
            GUI.EndScrollView();

            if (dtSheetOpen)
            {
                bool hasTimeBar = (dtDraftMode != 0);
                float cardH = hasTimeBar ? 198f : 144f;
                float cardW = pw - 4f;
                float cardX = Mathf.Round(px + 2f);
                float cardY = Mathf.Round(PanelRect.y + H - cardH - 22f);
                Rect cardR = new Rect(cardX, cardY, cardW, cardH);

                // 全屏柔暗遮罩：严格贴合手机真机圆角（RADIUS=42 / 平板 26），绝不溢出机身边框
                float scrimRad = IsTabletView() ? 25f : (RADIUS - 1f);
                Rect scrimRect = new Rect(PanelRect.x + 1f, PanelRect.y + 1f, PanelRect.width - 2f, PanelRect.height - 2f);
                ApFill(scrimRect, scrimRad, new Color(0f, 0f, 0f, darkMode ? 0.50f : 0.32f));

                // 键盘快捷键：Esc 收起，Enter 提交
                if (Event.current.type == EventType.KeyDown)
                {
                    if (Event.current.keyCode == KeyCode.Escape)
                    {
                        dtSheetOpen = false;
                        GUI.FocusControl(null);
                        Event.current.Use();
                        return;
                    }
                    if ((Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter)
                        && string.IsNullOrEmpty(Input.compositionString)
                        && !string.IsNullOrEmpty((dtDraftTitle ?? "").Trim()))
                    {
                        DtCommitSheet();
                        GUI.FocusControl(null);
                        Event.current.Use();
                        return;
                    }
                }

                // 点击浮卡外遮罩直接收起
                if (Event.current.type == EventType.MouseDown
                    && PanelRect.Contains(Event.current.mousePosition)
                    && !cardR.Contains(Event.current.mousePosition))
                {
                    dtSheetOpen = false;
                    GUI.FocusControl(null);
                    Event.current.Use();
                    return;
                }

                DrawDailyTaskSheet(cardR.x, cardR.y, cardR.width, cardR.height);
            }
            else
            {
                DtDrawAmberFab(fabR);
                if (fabClicked) DtOpenSheet(null);
            }
        }

        private void DrawMinimalTodoRow(DailyTaskItem t, float x, float y, float w, bool isDone)
        {
            Color amber = new Color(1f, 0.65f, 0.08f, 1f);
            float rh = isDone ? 46f : 56f;
            Rect r = new Rect(x, y, w, rh);
            ApCard(r);

            // 左侧圆角方框勾选（还原小米待办圆角方框）
            Rect chkR = new Rect(r.x + 14f, Mathf.Round(r.y + (rh - 20f) * 0.5f), 20f, 20f);
            if (isDone)
            {
                ApFill(chkR, 5f, amber);
                IcDraw(new Rect(chkR.x + 4f, chkR.y + 4f, 12f, 12f), "check", Color.white);
            }
            else
            {
                ApFill(chkR, 5f, darkMode ? new Color(1f, 1f, 1f, 0.26f) : new Color(0f, 0f, 0f, 0.22f));
                ApFill(new Rect(chkR.x + 1.5f, chkR.y + 1.5f, chkR.width - 3f, chkR.height - 3f), 3.8f, WxFloat);
            }
            if (!dtSheetOpen && GUI.Button(new Rect(chkR.x - 6f, chkR.y - 6f, 32f, 32f), GUIContent.none, GUIStyle.none))
            {
                DtMarkDone(t, !t.done);
                return;
            }

            // 右侧删除按钮
            Rect delR = new Rect(r.xMax - 32f, Mathf.Round(r.y + (rh - 24f) * 0.5f), 24f, 24f);
            IcDraw(new Rect(delR.x + 6f, delR.y + 6f, 12f, 12f), "trash", WxDim);
            if (!dtSheetOpen && GUI.Button(delR, GUIContent.none, GUIStyle.none))
            {
                dtTasks.Remove(t);
                if (dtBannerTaskId == t.id) dtBannerTaskId = "";
                DtSave();
                return;
            }

            // 中间文字区（点文字即可编辑内容/提醒时间）
            float txX = chkR.xMax + 12f;
            float txW = Mathf.Max(60f, delR.x - txX - 8f);
            if (isDone)
            {
                GUI.Label(new Rect(txX, r.y, txW, rh), t.title, St(12, WxDim, TextAnchor.MiddleLeft, false));
            }
            else if (t.timeMode == 0)
            {
                GUI.Label(new Rect(txX, r.y, txW, rh), t.title, St(13, WxInk, TextAnchor.MiddleLeft, false));
                if (!dtSheetOpen && GUI.Button(new Rect(txX, r.y, txW, rh), GUIContent.none, GUIStyle.none)) DtOpenSheet(t);
            }
            else
            {
                GUI.Label(new Rect(txX, r.y + 9f, txW, 20f), t.title, St(13, WxInk, TextAnchor.MiddleLeft, false));
                string badge = DtTimeBadgeText(t);
                Color bCol = t.ringing ? new Color(0.95f, 0.42f, 0.12f, 1f) : amber;
                GUI.Label(new Rect(txX, r.y + 30f, txW, 16f), badge, St(10, bCol, TextAnchor.MiddleLeft, false));
                if (!dtSheetOpen && GUI.Button(new Rect(txX, r.y, txW, rh), GUIContent.none, GUIStyle.none)) DtOpenSheet(t);
            }
        }

        private void DrawDailyTaskRow(DailyTaskItem t, float x, float y, float w, bool isDone)
        {
            float rh = isDone ? 42f : 52f;
            Rect r = new Rect(x, y, w, rh);
            ApCard(r);

            // 左侧圆圈勾选框（22×22 严格垂直居中）
            float chkY = Mathf.Round(r.y + (rh - 22f) * 0.5f);
            Rect chkR = new Rect(r.x + 12f, chkY, 22f, 22f);
            if (isDone)
            {
                ApFill(chkR, 11f, new Color(0.133f, 0.773f, 0.369f, 0.92f));
                IcDraw(new Rect(chkR.x + 5f, chkR.y + 5f, 12f, 12f), "check", Color.white);
            }
            else
            {
                Color oldC = GUI.color;
                GUI.color = t.ringing ? new Color(1f, 0.584f, 0f, 0.95f) : WxSub;
                GUI.DrawTexture(chkR, dtRingTex, ScaleMode.ScaleToFit);
                GUI.color = oldC;
            }
            if (GUI.Button(new Rect(chkR.x - 4f, chkR.y - 4f, 30f, 30f), GUIContent.none, GUIStyle.none))
                DtMarkDone(t, !isDone);

            // 右侧视觉化图标按钮（严格垂直居中：垃圾桶删除 + 未完成时带时钟重设图标）
            float icY = Mathf.Round(r.y + (rh - 24f) * 0.5f);
            Rect delR = new Rect(r.xMax - 34f, icY, 24f, 24f);
            IcDraw(new Rect(delR.x + 5f, delR.y + 5f, 14f, 14f), "trash", WxSub);
            if (GUI.Button(delR, GUIContent.none, GUIStyle.none))
            {
                dtTasks.Remove(t);
                if (dtBannerTaskId == t.id) dtBannerTaskId = "";
                DtSave();
                return;
            }

            float rightLimit = delR.x - 4f;
            if (!isDone)
            {
                Rect clkR = new Rect(delR.x - 28f, icY, 24f, 24f);
                Color oldC = GUI.color;
                GUI.color = WxSub;
                GUI.DrawTexture(new Rect(clkR.x + 5f, clkR.y + 5f, 14f, 14f), dtClockTex, ScaleMode.ScaleToFit);
                GUI.color = oldC;
                if (GUI.Button(clkR, GUIContent.none, GUIStyle.none)) { DtOpenSheet(t); return; }
                rightLimit = clkR.x - 6f;
            }

            // 中间文字区
            float txX = chkR.xMax + 10f;
            float txW = Mathf.Max(60f, rightLimit - txX);
            if (isDone)
            {
                GUI.Label(new Rect(txX, r.y, txW, rh), t.title, St(12, WxSub, TextAnchor.MiddleLeft, false));
            }
            else
            {
                GUI.Label(new Rect(txX, r.y + 7f, txW, 19f), t.title, St(13, WxInk, TextAnchor.MiddleLeft, false));
                string badge = DtTimeBadgeText(t);
                Color bCol = t.ringing ? new Color(1f, 0.584f, 0f, 1f)
                    : (t.timeMode == 1 ? new Color(0.23f, 0.51f, 0.96f, 1f)
                    : (t.timeMode == 2 || t.timeMode == 3 ? new Color(0.66f, 0.33f, 0.97f, 1f) : WxSub));
                GUI.Label(new Rect(txX, r.y + 27f, txW, 16f), badge, St(10, bCol, TextAnchor.MiddleLeft, false));
            }
        }

        // 新建 / 重设时间浮层（方案 C · Things 3 悬浮卡片：无框直输 + 4 胶囊模式 + 整合时间胶囊 + 暖琥珀圆形 ✓）
        private void DrawDailyTaskSheet(float x, float y, float w, float h)
        {
            Rect r = ApSnapRect(new Rect(x, y, w, h));
            Color amber = new Color(1f, 0.584f, 0f, 1f);
            Color subFill = darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.055f);
            Color pillFocusBorder = new Color(amber.r, amber.g, amber.b, 0.80f);

            // 柔和悬浮投影 + 2× SDF 卡片主体（2077 皮肤自动沿用斜切战术卡）
            if (uiSkin == 5)
            {
                ApFill(new Rect(r.x, r.y + 4f, r.width, r.height), 8f, new Color(0f, 0f, 0f, 0.36f));
                ApCard(r);
            }
            else
            {
                ApFill(new Rect(r.x, r.y + 5f, r.width, r.height), 20f, new Color(0f, 0f, 0f, darkMode ? 0.36f : 0.14f));
                ApStrokeBox(r, 20f, WxFloat, darkMode ? new Color(1f, 1f, 1f, 0.12f) : WxLine);
            }

            float ix = r.x + 16f;
            float iw = r.width - 32f;
            float iy = r.y + 16f;

            // 1) 无框直输行：左侧圆角方框勾选图标 + 大号无框输入
            Rect chkR = new Rect(ix, iy + 4f, 18f, 18f);
            ApStrokeBox(chkR, 5f, WxFloat, darkMode ? new Color(1f, 1f, 1f, 0.30f) : new Color(0f, 0f, 0f, 0.24f));

            Rect inR = new Rect(ix + 26f, iy, iw - 26f, 26f);
            GUIStyle ttlSt = St(15, WxInk, TextAnchor.MiddleLeft, false);
            ttlSt.normal.background = null;
            ttlSt.focused.background = null;
            ttlSt.hover.background = null;
            ttlSt.active.background = null;
            if (string.IsNullOrEmpty(dtDraftTitle))
                GUI.Label(inR, string.IsNullOrEmpty(dtEditId) ? "新待办…" : "待办内容…", St(15, WxDim, TextAnchor.MiddleLeft, false));
            GUI.SetNextControlName("dt_title");
            dtDraftTitle = GUI.TextField(inR, dtDraftTitle ?? "", 40, ttlSt);
            if (dtFocusTitlePending && Event.current.type == EventType.Repaint)
            {
                GUI.FocusControl("dt_title");
                dtFocusTitlePending = false;
            }
            iy += 38f;

            // 2) 紧凑 4 胶囊模式条：不提醒 / 游戏 / 现实 / 倒计时
            string[] modes = new string[] { "不提醒", "游戏", "现实", "倒计时" };
            for (int mi = 0; mi < 4; mi++)
            {
                Rect mR = ApGridCell(ix, iy, iw, 4, mi, 6f, 26f);
                bool on = (dtDraftMode == mi);
                ApFill(mR, 13f, on ? amber : subFill);
                GUI.Label(mR, modes[mi], St(11, on ? Color.white : WxSub, TextAnchor.MiddleCenter, false));
                if (GUI.Button(mR, GUIContent.none, GUIStyle.none))
                {
                    dtDraftMode = mi;
                    GUI.FocusControl(null);
                }
            }
            iy += 38f;

            // 3) 整合胶囊时间条（不提醒时直接隐藏，卡片自动收紧）
            if (dtDraftMode == 1 || dtDraftMode == 2)
            {
                Rect barR = ApSnapRect(new Rect(ix, iy, iw, 44f));
                ApFill(barR, 16f, subFill);

                // 左右圆形 − / + 微调小时按钮
                Rect minusR = new Rect(barR.x + 8f, barR.y + 8f, 28f, 28f);
                if (DtCircleStepBtn(minusR, "-"))
                {
                    dtDraftH = (dtDraftH + 23) % 24;
                    dtDraftHStr = dtDraftH.ToString("00");
                    GUI.FocusControl(null);
                }
                Rect plusR = new Rect(barR.xMax - 36f, barR.y + 8f, 28f, 28f);
                if (DtCircleStepBtn(plusR, "+"))
                {
                    dtDraftH = (dtDraftH + 1) % 24;
                    dtDraftHStr = dtDraftH.ToString("00");
                    GUI.FocusControl(null);
                }

                // 居中大号可手输 HH : mm
                float grpW = 108f;
                float gx = Mathf.Round(barR.x + (barR.width - grpW) * 0.5f);
                float gy = barR.y + 7f;
                GUIStyle tmInSt = St(18, WxInk, TextAnchor.MiddleCenter, false);
                tmInSt.normal.background = null;
                tmInSt.focused.background = null;
                tmInSt.hover.background = null;
                tmInSt.active.background = null;
                Color slotFill = darkMode ? new Color(1f, 1f, 1f, 0.06f) : new Color(1f, 1f, 1f, 0.78f);

                Rect hBox = new Rect(gx, gy, 44f, 30f);
                bool hFoc = (GUI.GetNameOfFocusedControl() == "dt_hour");
                if (hFoc) ApStrokeBox(hBox, 9f, WxFloat, pillFocusBorder);
                else ApFill(hBox, 9f, slotFill);
                GUI.SetNextControlName("dt_hour");
                string hRaw = GUI.TextField(hBox, dtDraftHStr ?? "", 2, tmInSt);
                string hClean = DtDigitsOnly(hRaw, 2);
                if (hClean != dtDraftHStr)
                {
                    dtDraftHStr = hClean;
                    int hv;
                    if (int.TryParse(hClean, out hv)) dtDraftH = Mathf.Clamp(hv, 0, 23);
                }

                GUI.Label(new Rect(gx + 46f, gy - 1f, 16f, 30f), ":", St(18, WxDim, TextAnchor.MiddleCenter, false));

                Rect mBox = new Rect(gx + 64f, gy, 44f, 30f);
                bool mFoc = (GUI.GetNameOfFocusedControl() == "dt_min");
                if (mFoc) ApStrokeBox(mBox, 9f, WxFloat, pillFocusBorder);
                else ApFill(mBox, 9f, slotFill);
                GUI.SetNextControlName("dt_min");
                string mRaw = GUI.TextField(mBox, dtDraftMStr ?? "", 2, tmInSt);
                string mClean = DtDigitsOnly(mRaw, 2);
                if (mClean != dtDraftMStr)
                {
                    dtDraftMStr = mClean;
                    int mv;
                    if (int.TryParse(mClean, out mv)) dtDraftM = Mathf.Clamp(mv, 0, 59);
                }

                iy += 56f;
            }
            else if (dtDraftMode == 3)
            {
                Rect barR = ApSnapRect(new Rect(ix, iy, iw, 44f));
                ApFill(barR, 16f, subFill);

                float sx = barR.x + 8f;
                int[] presets = new int[] { 5, 15, 30 };
                Color amberSoft = new Color(amber.r, amber.g, amber.b, darkMode ? 0.24f : 0.16f);
                for (int pi = 0; pi < presets.Length; pi++)
                {
                    Rect pR = new Rect(sx, barR.y + 8f, 40f, 28f);
                    bool hit = (dtDraftCountdownMin == presets[pi].ToString());
                    ApFill(pR, 10f, hit ? amberSoft : WxFloat);
                    GUI.Label(pR, presets[pi] + "分", St(11, hit ? amber : WxSub, TextAnchor.MiddleCenter, false));
                    if (GUI.Button(pR, GUIContent.none, GUIStyle.none))
                    {
                        dtDraftCountdownMin = presets[pi].ToString();
                        GUI.FocusControl(null);
                    }
                    sx = pR.xMax + 6f;
                }

                Rect unitR = new Rect(barR.xMax - 26f, barR.y + 8f, 18f, 28f);
                GUI.Label(unitR, "分", St(11, WxSub, TextAnchor.MiddleCenter, false));

                Rect numR = new Rect(unitR.x - 46f, barR.y + 8f, 44f, 28f);
                bool cFoc = (GUI.GetNameOfFocusedControl() == "dt_mins");
                if (cFoc) ApStrokeBox(numR, 9f, WxFloat, pillFocusBorder);
                else ApFill(numR, 9f, WxFloat);
                GUIStyle cntSt = St(14, WxInk, TextAnchor.MiddleCenter, false);
                cntSt.normal.background = null;
                cntSt.focused.background = null;
                cntSt.hover.background = null;
                cntSt.active.background = null;
                GUI.SetNextControlName("dt_mins");
                string cRaw = GUI.TextField(numR, dtDraftCountdownMin ?? "15", 3, cntSt);
                dtDraftCountdownMin = DtDigitsOnly(cRaw, 3);

                iy += 56f;
            }
            else
            {
                iy += 2f;
            }

            // 4) 底栏：左侧极简「取消」 + 右侧暖琥珀圆形 ✓ 提交钮
            Rect cancelR = new Rect(ix, iy + 2f, 52f, 32f);
            GUI.Label(cancelR, "取消", St(12, WxSub, TextAnchor.MiddleLeft, false));
            if (GUI.Button(cancelR, GUIContent.none, GUIStyle.none))
            {
                dtSheetOpen = false;
                GUI.FocusControl(null);
                return;
            }

            bool canSave = !string.IsNullOrEmpty((dtDraftTitle ?? "").Trim());
            Rect okR = ApSnapRect(new Rect(ix + iw - 36f, iy, 36f, 36f));
            if (canSave)
                ApFill(new Rect(okR.x, okR.y + 2f, okR.width, okR.height), 18f, new Color(amber.r, amber.g, amber.b, 0.28f));
            ApFill(okR, 18f, new Color(amber.r, amber.g, amber.b, canSave ? 1f : 0.35f));
            IcDraw(new Rect(okR.x + 10f, okR.y + 10f, 16f, 16f), "check", new Color(1f, 1f, 1f, canSave ? 1f : 0.78f));
            if (GUI.Button(okR, GUIContent.none, GUIStyle.none) && canSave)
            {
                DtCommitSheet();
                GUI.FocusControl(null);
            }
        }

        private bool DtCircleStepBtn(Rect r, string sym)
        {
            ApStrokeBox(r, r.width * 0.5f, WxFloat, darkMode ? new Color(1f, 1f, 1f, 0.08f) : WxLine);
            GUI.Label(r, sym, St(15, WxSub, TextAnchor.MiddleCenter, false));
            return GUI.Button(r, GUIContent.none, GUIStyle.none);
        }

        // Tab 1：极简随手记（无损兼容原 notes.txt，静默自动保存 + 整洁满屏排版）
        private void DrawModernNotesTab(float px, float y, float pw)
        {
            if (!notesLoaded)
            {
                try { notesText = File.Exists(NotesPath()) ? File.ReadAllText(NotesPath(), Encoding.UTF8) : ""; }
                catch { notesText = ""; }
                dtNotesLastSavedText = notesText;
                notesLoaded = true;
            }

            string txt = notesText ?? "";

            // 顶部精简状态行（左侧字数 / 右侧自动保存状态 + 视觉化立即保存图标）
            GUI.Label(new Rect(px + 2f, y, 120f, 20f), txt.Length + " 字", St(11, WxSub, TextAnchor.MiddleLeft, false));
            bool unsaved = (dtNotesDirtyAt > 0f);
            string stTxt = unsaved ? "编辑中…" : (string.IsNullOrEmpty(notesSavedAt) ? "自动保存已开启" : ("已保存 " + notesSavedAt));
            GUI.Label(new Rect(px + pw - 168f, y, 140f, 20f), stTxt, St(10, unsaved ? new Color(1f, 0.584f, 0f, 1f) : WxSub, TextAnchor.MiddleRight, false));

            Rect saveIcR = new Rect(px + pw - 22f, y - 1f, 22f, 22f);
            IcDraw(new Rect(saveIcR.x + 4f, saveIcR.y + 4f, 14f, 14f), "check", unsaved ? new Color(1f, 0.584f, 0f, 1f) : WxSub);
            if (GUI.Button(saveIcR, GUIContent.none, GUIStyle.none)) { dtNotesDirtyAt = -1f; DtSaveNotesNow(); }
            y += 26f;

            // 满屏手账书写卡
            float boxH = PanelRect.y + H - y - 16f;
            if (boxH < 120f) boxH = 120f;
            Rect box = new Rect(px, y, pw, boxH);
            ApCard(box);
            if (txt.Length == 0)
                ApEmpty(box, "notebook-pen", "随手记", "写点设定灵感或备忘，停笔 1 秒后自动存入 notes.txt");

            Rect view = new Rect(box.x + 14f, box.y + 12f, box.width - 28f, box.height - 24f);
            float contentH = Mathf.Max(view.height, apArea.CalcHeight(new GUIContent(txt), view.width - 6f) + 28f);
            notesScroll = DragScroll("notes2", view, notesScroll, contentH);
            notesScroll = GUI.BeginScrollView(view, notesScroll,
                new Rect(0f, 0f, view.width - 4f, contentH), false, false, GUIStyle.none, GUIStyle.none);
            string newTxt = GUI.TextArea(new Rect(0f, 0f, view.width - 4f, contentH), txt, 20000, apArea);
            GUI.EndScrollView();

            if (newTxt != txt)
            {
                notesText = newTxt;
                dtNotesDirtyAt = Time.realtimeSinceStartup + 1.2f;
            }
        }
    }
}
