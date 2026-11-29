// ApiPresets.cs —— 「AI 对话」页的接口预设
//
// 一条预设 = 渠道 + 接口地址 + 请求格式 + 密钥 + 模型。
// 参考千夜浮梦的设置页：预设是可切换的列表（一个渠道可以存多个模型），
// 渠道从下拉里选，选完自动填好地址、格式和常用模型，剩下的都能手动改。
//
// 密钥跟预设存在一起（本机 ParaAIChat.data\api_presets.json）。
// 这个文件和 cfg 一样只在本机，不进日志、不进诊断报告。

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
        private sealed class ApiPreset
        {
            public string id = "";
            public string name = "";
            public string channel = "";
            public string url = "";
            public string model = "";
            public string fmt = "auto";
            public string key = "";
        }

        // 渠道表：分组 / 名称 / 默认地址 / 默认格式 / 常用模型
        // 老四个名字（DeepSeek / OpenAI / Claude / Gemini）不能改 —— 老预设里存的是名字，
        // 一改下拉就选不中当前那条了。
        private static readonly string[,] ApiChannels =
        {
            { "", "DeepSeek", "https://api.deepseek.com/v1/chat/completions", "openai", "deepseek-chat" },
            { "", "Kimi", "https://api.moonshot.cn/v1/chat/completions", "openai", "kimi-k2.6" },
            { "", "GLM", "https://open.bigmodel.cn/api/paas/v4/chat/completions", "openai", "glm-4.7" },
            { "", "豆包", "https://ark.cn-beijing.volces.com/api/v3/chat/completions", "openai",
              "doubao-seed-2-1-pro-260915" },
            { "", "通义千问", "https://dashscope.aliyuncs.com/compatible-mode/v1/chat/completions", "openai",
              "qwen-plus" },
            { "", "MiniMax", "https://api.minimaxi.com/v1/text/chatcompletion_v2", "openai", "MiniMax-M3" },
            { "", "混元", "https://api.hunyuan.cloud.tencent.com/v1/chat/completions", "openai",
              "hunyuan-turbos-latest" },
            { "", "阶跃星辰", "https://api.stepfun.com/v1/chat/completions", "openai", "step-3" },
            { "", "硅基流动", "https://api.siliconflow.cn/v1/chat/completions", "openai",
              "Qwen/Qwen3-235B-A22B" },
            { "", "OpenAI", "https://api.openai.com/v1/chat/completions", "openai", "gpt-5-mini" },
            { "", "Claude", "https://api.anthropic.com/v1/messages", "anthropic", "claude-sonnet-4-5" },
            { "", "Gemini", "https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent",
              "gemini", "gemini-2.5-flash" },
            { "", "Grok", "https://api.x.ai/v1/chat/completions", "openai", "grok-4" },
            { "", "Mistral", "https://api.mistral.ai/v1/chat/completions", "openai", "mistral-large-latest" },
            { "", "Groq", "https://api.groq.com/openai/v1/chat/completions", "openai",
              "llama-3.3-70b-versatile" },
            { "", "OpenRouter", "https://openrouter.ai/api/v1/chat/completions", "openai",
              "deepseek/deepseek-chat" },
            { "本地", "Ollama", "http://127.0.0.1:11434/v1/chat/completions", "openai", "qwen3:8b" },
            { "本地", "LM Studio", "http://127.0.0.1:1234/v1/chat/completions", "openai", "local-model" },
            { "", "自定义接口", "", "", "" },
        };

        private const int ApiPresetMax = 30;

        private List<ApiPreset> apiPresets = new List<ApiPreset>();
        private string apiActiveId = "";
        // 副 API 的 active 指针：预设列表是主副共用的，但「当前用哪条」各记各的
        private string subActiveId = "";
        private bool apiPresetsLoaded = false;
        private string apiChannelEdit = "请选择渠道";
        private string subChannelEdit = "请选择渠道";
        private string apiFmtEdit = "auto";
        private int apiSheet = 0;                 // 0 无 / 1 预设 / 2 渠道 / 3 格式 / 4 改名
        // 0 = 改主 API，1 = 改副 API。两个页面共用同一套浮层和模型选择面板，
        // 靠这个标记决定这次选择落到谁身上（副 API 页排版跟主 API 一致就是这么来的）。
        private int apiTgt = 0;
        private Vector2 apiSheetScroll = Vector2.zero;
        private Vector2 apiScroll = Vector2.zero;
        private float apiContentH = 960f;
        private string apiRenameBuf = "";

        private GUIStyle apiCellTx, apiCount, apiPickTx, apiPickSub;
        private bool apiStyleDark = false;
        private bool apiStyleBuilt = false;

        private void ApiEnsureStyles()
        {
            if (apiStyleBuilt && apiStyleDark == darkMode) return;
            apiStyleBuilt = true;
            apiStyleDark = darkMode;
            apiCellTx = St(11, WxInk, TextAnchor.MiddleCenter, false);
            apiCount = St(12, WxSub, TextAnchor.MiddleRight, false);
            apiPickTx = St(14, WxInk, TextAnchor.MiddleLeft, false);
            apiPickSub = St(11, WxSub, TextAnchor.MiddleLeft, false);
            apiPickTx.clipping = TextClipping.Overflow;
            // 副标题里带地址，Overflow 会横穿到右边的圆点上，必须裁住
            apiPickSub.clipping = TextClipping.Clip;
        }

        // ================= 存取 =================

        private string ApiPresetsPath()
        {
            return Path.Combine(DataRoot, "api_presets.json");
        }

        private static string JStr(JObject o, string key)
        {
            try
            {
                JToken t = o[key];
                if (t == null || t.Type == JTokenType.Null) return "";
                return Convert.ToString(t.Value<object>());
            }
            catch { return ""; }
        }

        private void ApiLoadPresets()
        {
            if (apiPresetsLoaded) return;
            apiPresetsLoaded = true;
            try
            {
                string p = ApiPresetsPath();
                if (!File.Exists(p)) return;
                JObject o = JObject.Parse(File.ReadAllText(p, Encoding.UTF8));
                apiActiveId = JStr(o, "active");
                subActiveId = JStr(o, "activeSub");
                JArray arr = o["items"] as JArray;
                if (arr == null) return;
                for (int i = 0; i < arr.Count; i++)
                {
                    JObject it = arr[i] as JObject;
                    if (it == null) continue;
                    ApiPreset ap = new ApiPreset();
                    ap.id = JStr(it, "id");
                    if (ap.id.Length == 0) ap.id = "p" + i;
                    ap.name = JStr(it, "name");
                    ap.channel = JStr(it, "channel");
                    ap.url = JStr(it, "url");
                    ap.model = JStr(it, "model");
                    ap.fmt = JStr(it, "fmt");
                    ap.key = JStr(it, "key");
                    if (ap.fmt.Length == 0) ap.fmt = "auto";
                    if (ap.name.Length == 0) ap.name = ap.model;
                    apiPresets.Add(ap);
                }
            }
            catch (Exception e)
            {
                DiagWarn("API 预设", "预设读不出来，这次当成空的 · " + e.Message);
            }
        }

        private void ApiSavePresets()
        {
            try
            {
                JObject o = new JObject();
                o["active"] = apiActiveId == null ? "" : apiActiveId;
                o["activeSub"] = subActiveId == null ? "" : subActiveId;
                JArray arr = new JArray();
                for (int i = 0; i < apiPresets.Count; i++)
                {
                    ApiPreset p = apiPresets[i];
                    JObject it = new JObject();
                    it["id"] = p.id;
                    it["name"] = p.name;
                    it["channel"] = p.channel;
                    it["url"] = p.url;
                    it["model"] = p.model;
                    it["fmt"] = p.fmt;
                    it["key"] = p.key;
                    arr.Add(it);
                }
                o["items"] = arr;
                WriteJsonAtomic(ApiPresetsPath(), o.ToString());
            }
            catch (Exception e)
            {
                Logger.LogWarning("[AICHAT] save presets: " + e.Message);
            }
        }

        // 保存时把编辑框里的值同步回当前预设（名字不动）。
        // 不然「改完模型点保存」之后预设里还是旧模型，下次切回来就变回去了。
        private void ApiSyncActivePreset()
        {
            ApiPreset p = ApiActivePreset();
            if (p == null) return;
            if (cfgUrl != null) p.url = (cfgUrl.Value == null) ? "" : cfgUrl.Value.Trim();
            if (cfgModel != null) p.model = (cfgModel.Value == null) ? "" : cfgModel.Value.Trim();
            if (cfgKey != null) p.key = (cfgKey.Value == null) ? "" : cfgKey.Value.Trim();
            p.fmt = string.IsNullOrEmpty(apiFmtEdit) ? "auto" : apiFmtEdit;
            p.channel = string.IsNullOrEmpty(apiChannelEdit) ? ApiChannelOfUrl(p.url) : apiChannelEdit;
            ApiSavePresets();
        }

        // ESC / 返回键：先关浮层，再离开页面
        private bool ApiSheetBack()
        {
            if (apiPickOpen) { apiPickOpen = false; return true; }
            if (apiSheet == 4) { apiSheet = 1; return true; }
            if (apiSheet != 0) { apiSheet = 0; return true; }
            return false;
        }

        // ================= 查表 / 命名 =================

        private ApiPreset ApiActivePreset()
        {
            for (int i = 0; i < apiPresets.Count; i++)
                if (apiPresets[i].id == apiActiveId) return apiPresets[i];
            return null;
        }

        private ApiPreset ApiSubPreset()
        {
            for (int i = 0; i < apiPresets.Count; i++)
                if (apiPresets[i].id == subActiveId) return apiPresets[i];
            return null;
        }

        private string ApiSubActiveName()
        {
            ApiPreset p = ApiSubPreset();
            if (p != null) return p.name;
            string m = (subModelEdit == null) ? "" : subModelEdit.Trim();
            if (m.Length == 0) return "未选择预设";
            return "手填 · " + m;
        }

        private string ApiActiveName()
        {
            ApiPreset p = ApiActivePreset();
            if (p != null) return p.name;
            string m = (apiModelEdit == null) ? "" : apiModelEdit.Trim();
            if (m.Length == 0) return "还没保存预设";
            return "当前填写 · " + m;
        }

        private string ApiChannelOfUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return "自定义接口";
            string u = url.Trim();
            for (int i = 0; i < ApiChannels.GetLength(0); i++)
                if (ApiChannels[i, 2].Length > 0 && string.Equals(ApiChannels[i, 2], u, StringComparison.OrdinalIgnoreCase))
                    return ApiChannels[i, 1];
            return "自定义接口";
        }

        private int ApiChannelIndex(string name)
        {
            if (string.IsNullOrEmpty(name)) return -1;
            for (int i = 0; i < ApiChannels.GetLength(0); i++)
                if (ApiChannels[i, 1] == name) return i;
            return -1;
        }

        // ================= 主 / 副 API 的「当前编辑目标」=================
        // 副 API 页复用主 API 那套浮层，读写都从这里过一遍，就不用写两份逻辑。

        private string TgtChannel
        {
            get { return apiTgt == 1 ? subChannelEdit : apiChannelEdit; }
            set { if (apiTgt == 1) subChannelEdit = value; else apiChannelEdit = value; }
        }

        private string TgtFmt
        {
            get { return apiTgt == 1 ? subProviderEdit : apiFmtEdit; }
            set
            {
                if (apiTgt == 1) subProviderEdit = string.IsNullOrEmpty(value) ? "openai" : value;
                else apiFmtEdit = value;
            }
        }

        private string TgtUrl
        {
            get { return apiTgt == 1 ? subUrlEdit : apiUrlEdit; }
            set { if (apiTgt == 1) subUrlEdit = value; else apiUrlEdit = value; }
        }

        private string TgtModel
        {
            get { return apiTgt == 1 ? subModelEdit : apiModelEdit; }
            set { if (apiTgt == 1) subModelEdit = value; else apiModelEdit = value; }
        }

        private string TgtKey
        {
            get { return apiTgt == 1 ? subKeyEdit : apiKeyEdit; }
            set { if (apiTgt == 1) subKeyEdit = value; else apiKeyEdit = value; }
        }

        private void TgtSay(string s)
        {
            if (apiTgt == 1) SubSay(s); else ApiSay(s);
        }

        private void TgtOpenSheet(int sheet)
        {
            apiSheet = sheet;
            apiSheetScroll = Vector2.zero;
        }

        private static string ApiFmtName(string fmt)
        {
            if (fmt == "openai") return "OpenAI 兼容";
            if (fmt == "anthropic") return "Claude";
            if (fmt == "gemini") return "Gemini";
            return "自动判断（默认）";
        }

        private static string ApiAutoName(ApiPreset p)
        {
            string c = string.IsNullOrEmpty(p.channel) ? "自定义" : p.channel;
            string m = string.IsNullOrEmpty(p.model) ? "未填模型" : p.model;
            return c + " · " + m;
        }

        private string ApiUniqueName(string name, string selfId)
        {
            string n = name;
            int k = 2;
            while (true)
            {
                bool dup = false;
                for (int i = 0; i < apiPresets.Count; i++)
                {
                    ApiPreset p = apiPresets[i];
                    if (p.id == selfId) continue;
                    if (p.name == n) { dup = true; break; }
                }
                if (!dup) return n;
                n = name + " (" + k + ")";
                k++;
                if (k > 40) return n;
            }
        }

        // ================= 动作 =================

        private void ApiApplyPreset(int idx)
        {
            if (idx < 0 || idx >= apiPresets.Count) return;
            ApiPreset p = apiPresets[idx];
            apiActiveId = p.id;
            apiChannelEdit = string.IsNullOrEmpty(p.channel) ? ApiChannelOfUrl(p.url) : p.channel;
            apiFmtEdit = string.IsNullOrEmpty(p.fmt) ? "auto" : p.fmt;
            apiUrlEdit = p.url;
            apiModelEdit = p.model;
            // 预设没存 Key 就别把现在能用的那个清掉
            if (!string.IsNullOrEmpty(p.key)) apiKeyEdit = p.key;
            apiModels.Clear();
            apiPickOpen = false;
            ApplyApiBuffers(true);
            ApiSay("已切换到「" + p.name + "」");
            apiSheet = 0;
            Logger.LogInfo("[AICHAT] preset applied: " + p.name + " fmt=" + p.fmt);
        }

        private void ApiSaveAsPreset()
        {
            if (apiPresets.Count >= ApiPresetMax)
            {
                ApiSay("预设最多 " + ApiPresetMax + " 条，先删一条");
                return;
            }
            ApiPreset p = new ApiPreset();
            p.id = DateTime.Now.Ticks.ToString();
            p.channel = string.IsNullOrEmpty(apiChannelEdit) ? "自定义接口" : apiChannelEdit;
            p.url = (apiUrlEdit == null) ? "" : apiUrlEdit.Trim();
            p.model = (apiModelEdit == null) ? "" : apiModelEdit.Trim();
            p.fmt = string.IsNullOrEmpty(apiFmtEdit) ? "auto" : apiFmtEdit;
            p.key = (apiKeyEdit == null) ? "" : apiKeyEdit.Trim();
            p.name = ApiUniqueName(ApiAutoName(p), p.id);
            apiPresets.Add(p);
            apiActiveId = p.id;
            ApiSavePresets();
            ApiSay("已存为预设「" + p.name + "」");
            DiagOk("API", "新增预设 · " + p.name);
        }

        private void ApiRenamePreset()
        {
            ApiPreset p = ApiActivePreset();
            if (p == null) { ApiSay("先选中一条预设再改名"); return; }
            string n = (apiRenameBuf == null) ? "" : apiRenameBuf.Trim();
            if (n.Length == 0) { ApiSay("名字不能是空的"); return; }
            p.name = ApiUniqueName(n, p.id);
            ApiSavePresets();
            ApiSay("已改名为「" + p.name + "」");
            apiSheet = 0;
        }

        private void ApiDeletePreset()
        {
            ApiPreset p = ApiActivePreset();
            if (p == null) { ApiSay("当前没有选中的预设"); return; }
            apiPresets.Remove(p);
            if (apiActiveId == p.id) apiActiveId = "";
            if (subActiveId == p.id) subActiveId = "";
            ApiSavePresets();
            ApiSay("已删除「" + p.name + "」，当前配置没动");
            DiagOk("API", "删除预设 · " + p.name);
        }

        private void ApiPickChannel(int i)
        {
            if (i < 0 || i >= ApiChannels.GetLength(0)) return;
            TgtChannel = ApiChannels[i, 1];
            if (ApiChannels[i, 2].Length > 0)
            {
                TgtUrl = ApiChannels[i, 2];
                TgtFmt = ApiChannels[i, 3];
                TgtModel = ApiChannels[i, 4];
                apiModels.Clear();
                TgtSay("已切到 " + TgtChannel + "，地址和模型都填好了");
            }
            else
            {
                TgtSay("自己填接口地址，格式按服务商选");
            }
            apiSheet = 0;
        }

        // 副 API 页的「套用预设」：把那条预设的地址 / 格式 / 密钥 / 模型搬过来，
        // 不改主 API 的当前配置，也不动 active 指向。
        private void ApiApplyPresetToSub(int idx)
        {
            if (idx < 0 || idx >= apiPresets.Count) return;
            ApiPreset p = apiPresets[idx];
            subActiveId = p.id;
            subChannelEdit = string.IsNullOrEmpty(p.channel) ? ApiChannelOfUrl(p.url) : p.channel;
            subProviderEdit = string.IsNullOrEmpty(p.fmt) ? "auto" : p.fmt;
            subUrlEdit = p.url;
            subModelEdit = p.model;
            if (!string.IsNullOrEmpty(p.key)) subKeyEdit = p.key;
            apiModels.Clear();
            apiPickOpen = false;
            apiSheet = 0;
            SubSay("已套用「" + p.name + "」");
        }

        // ================= 组件 =================

        // 下拉样式的一行：左边值、右边箭头。跟输入框同一套描边，看着是一家人。
        private void ApiSelectRow(Rect r, string value, Action act)
        {
            ApiEnsureStyles();
            ApField(r, 10f, false);
            string v = string.IsNullOrEmpty(value) ? "未选择" : value;
            GUI.Label(new Rect(r.x + 14f, r.y, r.width - 52f, r.height), v, apBody);
            IcDraw(new Rect(r.x + r.width - 28f, r.y + (r.height - 16f) * 0.5f, 16f, 16f),
                   "chevron-right", WxDim);
            if (GUI.Button(r, GUIContent.none, GUIStyle.none) && act != null) act();
        }

        // 图标 + 小字的方法格（新建 / 改名 / 删除）
        private void ApiActionCell(Rect r, string icon, string label, Action act)
        {
            ApiEnsureStyles();
            ApFill(new Rect(r.x - 1f, r.y - 1f, r.width + 2f, r.height + 2f), 13f, WxLine);
            ApFill(r, 12f, WxFloat);
            IcDraw(new Rect(r.center.x - 9f, r.y + 9f, 18f, 18f), icon, WxInk);
            GUI.Label(new Rect(r.x, r.y + 29f, r.width, 16f), label, apiCellTx);
            if (GUI.Button(r, GUIContent.none, GUIStyle.none) && act != null) act();
        }

        private Texture2D apiRadioRingTex;
        private Texture2D apiRadioFillTex;

        // 48×48 SDF 烘焙：未选为空心细圆环、选中为同尺寸实心圆+白勾，尺寸完全一致不突兀
        private void EnsureApiRadioTex()
        {
            if (apiRadioRingTex != null && apiRadioFillTex != null) return;
            const int N = 48;
            float half = (N - 1) * 0.5f;
            Texture2D ring = new Texture2D(N, N, TextureFormat.ARGB32, false);
            Texture2D fill = new Texture2D(N, N, TextureFormat.ARGB32, false);
            ring.wrapMode = TextureWrapMode.Clamp; ring.filterMode = FilterMode.Bilinear;
            fill.wrapMode = TextureWrapMode.Clamp; fill.filterMode = FilterMode.Bilinear;
            Color32[] pR = new Color32[N * N];
            Color32[] pF = new Color32[N * N];
            for (int y = 0; y < N; y++)
            {
                float dy = y - half;
                for (int x = 0; x < N; x++)
                {
                    float dx = x - half;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float aOut = Mathf.Clamp01((22.0f - r) / 1.1f);
                    float aIn = Mathf.Clamp01((r - 18.2f) / 1.1f);
                    pR[y * N + x] = new Color32(255, 255, 255, (byte)(Mathf.Clamp01(aOut * aIn) * 255f));
                    pF[y * N + x] = new Color32(255, 255, 255, (byte)(aOut * 255f));
                }
            }
            ring.SetPixels32(pR); ring.Apply(false, false);
            fill.SetPixels32(pF); fill.Apply(false, false);
            apiRadioRingTex = ring;
            apiRadioFillTex = fill;
        }

        private void ApiRadio(Rect area, bool on, Color behind)
        {
            EnsureApiRadioTex();
            float d = 18f;
            float cx = area.x + area.width - 22f;
            float cy = area.y + area.height * 0.5f;
            Rect r = new Rect(cx - d * 0.5f, cy - d * 0.5f, d, d);
            Color old = GUI.color;
            if (on)
            {
                GUI.color = new Color(WxAcc.r, WxAcc.g, WxAcc.b, old.a);
                GUI.DrawTexture(r, apiRadioFillTex);
                GUI.color = old;
                IcDraw(new Rect(cx - 5.5f, cy - 5.5f, 11f, 11f), "check", WxOnAcc);
            }
            else
            {
                GUI.color = new Color(WxInk.r, WxInk.g, WxInk.b, (darkMode ? 0.24f : 0.22f) * old.a);
                GUI.DrawTexture(r, apiRadioRingTex);
                GUI.color = old;
            }
        }

        private void ApiPickRow(Rect r, string title, string sub, bool on, Action act)
        {
            ApiEnsureStyles();
            ApFill(new Rect(r.x - 1f, r.y - 1f, r.width + 2f, r.height + 2f), 13f, WxLine);
            ApFill(r, 12f, WxFloat);
            if (string.IsNullOrEmpty(sub))
                GUI.Label(new Rect(r.x + 14f, r.y, r.width - 54f, r.height), title, apiPickTx);
            else
            {
                GUI.Label(new Rect(r.x + 14f, r.y + 8f, r.width - 54f, 20f), title, apiPickTx);
                GUI.Label(new Rect(r.x + 14f, r.y + 28f, r.width - 54f, 15f), sub, apiPickSub);
            }
            ApiRadio(r, on, WxFloat);
            if (GUI.Button(r, GUIContent.none, GUIStyle.none) && act != null) act();
        }

        // ================= 整页浮层 =================

        private void DrawApiSheet(float top)
        {
            ApBg();
            BuildAppUi();
            ApiEnsureStyles();

            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            float y = top + 6f;

            float viewTop = top + 62f;
            float viewH = H - (viewTop - PanelRect.y) - 12f;

            if (apiSheet == 4)
            {
                // 改名：一个输入框 + 保存
                ApBack(y, "重命名预设", "只改显示名，不影响连接设置", delegate { apiSheet = 1; });
                y = viewTop;
                ApCard(new Rect(px, y, pw, 74f));
                GUI.Label(new Rect(px + 14f, y + 8f, pw - 28f, 16f), "名字", apSub);
                ApiBeginField(new Rect(px + 14f, y + 30f, pw - 28f, 32f));
                apiRenameBuf = GUI.TextField(new Rect(px + 22f, y + 34f, pw - 44f, 24f),
                                             apiRenameBuf == null ? "" : apiRenameBuf, 40, apInput);
                y += 84f;
                ApButton(new Rect(px, y, pw, 40f), "保存名字", delegate { ApiRenamePreset(); }, true);
                return;
            }

            string title = "选择预设", sub = "";
            if (apiSheet == 1)
            {
                sub = (apiTgt == 1)
                    ? (apiPresets.Count + " 个 · 点一下套到副 API")
                    : (apiPresets.Count + " 个 · 点一下切换");
            }
            else if (apiSheet == 2)
            {
                title = "接口渠道";
                sub = ApiChannels.GetLength(0) - 1 + " 个 · 选完自动填地址和模型";
            }
            else if (apiSheet == 3)
            {
                title = "请求格式";
                sub = "多数兼容服务用自动判断就行";
            }
            int backTo = (apiSheet == 3) ? 0 : 0;
            ApBack(y, title, sub, delegate { apiSheet = backTo; });

            float bottomPad = 0f;
            // 副 API 页也能套用预设，但「存成新预设」只属于主 API 那套列表
            if (apiSheet == 1) bottomPad = 62f;
            if (viewH < 100f) viewH = 100f;
            Rect view = new Rect(px, viewTop, pw, viewH - bottomPad);

            if (apiSheet == 1) DrawPresetList(view);
            else if (apiSheet == 2) DrawChannelList(view);
            else if (apiSheet == 3) DrawFmtList(view);

            if (apiSheet == 1 && apiTgt == 0)
            {
                ApButton(new Rect(px, PanelRect.y + H - 56f, pw, 40f), "把当前填写存成新预设",
                         delegate { ApiSaveAsPreset(); }, true);
            }
        }

        private void DrawPresetList(Rect view)
        {
            if (apiPresets.Count == 0)
            {
                ApEmpty(view, "sliders-horizontal", "还没有预设",
                        "把渠道、地址、密钥、模型填好，点下面的按钮存成一条。");
                return;
            }

            float cw = view.width - 8f;
            const float rowH = 54f;
            float contentH = apiPresets.Count * rowH + 4f;
            apiSheetScroll = DragScroll("apipreset", view, apiSheetScroll, contentH);
            apiSheetScroll = GUI.BeginScrollView(view, apiSheetScroll,
                new Rect(0f, 0f, cw, contentH), false, false, GUIStyle.none, GUIStyle.none);

            for (int i = 0; i < apiPresets.Count; i++)
            {
                ApiPreset p = apiPresets[i];
                int idx = i;
                // 副 API 页勾选的是「这条预设和副通道现在填的一致」，不是全局 active
                bool on = (apiTgt == 1) ? (p.id == subActiveId) : (p.id == apiActiveId);
                Rect row = new Rect(0f, 2f + i * rowH, cw, rowH - 8f);
                ApiPickRow(row, p.name, null, on, delegate
                {
                    if (apiTgt == 1) ApiApplyPresetToSub(idx); else ApiApplyPreset(idx);
                });
            }
            GUI.EndScrollView();
        }

        private void DrawChannelList(Rect view)
        {
            float cw = view.width - 8f;
            int n = ApiChannels.GetLength(0);
            const float rowH = 52f;
            const float headH = 26f;

            // 分组标题跟第一条同组算一次高，先算出总高再滚
            float contentH = 4f;
            for (int i = 0; i < n; i++)
            {
                bool head = ApiChannels[i, 0].Length > 0
                            && (i == 0 || ApiChannels[i - 1, 0] != ApiChannels[i, 0]);
                contentH += (head ? headH : 0f) + rowH;
            }

            apiSheetScroll = DragScroll("apichan", view, apiSheetScroll, contentH);
            apiSheetScroll = GUI.BeginScrollView(view, apiSheetScroll,
                new Rect(0f, 0f, cw, contentH), false, false, GUIStyle.none, GUIStyle.none);

            float y = 2f;
            for (int i = 0; i < n; i++)
            {
                if (ApiChannels[i, 0].Length > 0
                    && (i == 0 || ApiChannels[i - 1, 0] != ApiChannels[i, 0]))
                {
                    GUI.Label(new Rect(2f, y + 4f, cw, 18f), ApiChannels[i, 0], apGroup);
                    y += headH;
                }
                int idx = i;
                string name = ApiChannels[i, 1];
                Rect row = new Rect(0f, y, cw, rowH - 8f);
                ApiPickRow(row, name, null, TgtChannel == name, delegate { ApiPickChannel(idx); });
                y += rowH;
            }
            GUI.EndScrollView();
        }

        private void DrawFmtList(Rect view)
        {
            float cw = view.width - 8f;
            string[] ids = { "auto", "openai", "anthropic", "gemini" };
            string[] sub = { "按地址自动挑一个，绝大多数情况够用", "兼容 /v1/chat/completions 的服务",
                             "Anthropic 的 /v1/messages", "Google 的 generateContent" };
            const float rowH = 62f;
            float contentH = ids.Length * rowH + 4f;
            apiSheetScroll = DragScroll("apifmt", view, apiSheetScroll, contentH);
            apiSheetScroll = GUI.BeginScrollView(view, apiSheetScroll,
                new Rect(0f, 0f, cw, contentH), false, false, GUIStyle.none, GUIStyle.none);

            for (int i = 0; i < ids.Length; i++)
            {
                int idx = i;
                Rect row = new Rect(0f, 2f + i * rowH, cw, rowH - 8f);
                ApiPickRow(row, ApiFmtName(ids[i]), sub[i], TgtFmt == ids[i], delegate
                {
                    TgtFmt = ids[idx];
                    apiSheet = 0;
                    TgtSay("请求格式 ·" + ApiFmtName(TgtFmt));
                });
            }
            GUI.EndScrollView();
        }

        // 折叠箭头：展开时把 chevron-right 转 90° 指向下方（资源里没有 chevron-down）
        private void ApiChevron(Rect r, bool open, Color c)
        {
            if (open) { IcDraw(r, "chevron-down", c); return; }
            IcDraw(r, "chevron-right", c);
        }

        // 输入框外观（和设置页里那些字段一致）：1px 描边 + 内层底色
        private void ApiBeginField(Rect r)
        {
            ApField(r, 8f, false);
        }

        private void ApiFieldLabel(Rect r, string text)
        {
            GUI.Label(r, text, apSub);
        }
    }
}
