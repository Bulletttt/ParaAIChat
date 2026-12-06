// AiSettings.cs —— 设置里的「AI 对话」页
//
// 布局照千夜浮梦那套：上面是「API 预设」（一个渠道可以存多个模型，随时切换），
// 下面是「接口」——渠道从下拉里选，选完自动填地址、格式和常用模型；剩下的都能手改。
// 预设的数据与浮层在 ApiPresets.cs。

using System;
using System.Collections;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        private string apiKeyEdit = "";
        private string apiUrlEdit = "";
        private string apiModelEdit = "";
        private string apiMaxEdit = "300";
        private float apiTempEdit = 1.0f;
        private string apiTempStr = "1.00";
        private bool apiShowKey = false;
        private bool apiTesting = false;
        private string apiMsg = "";
        private float apiMsgUntil = 0f;
        private GUIStyle apiLine;

        // 模型列表：读取一次就缓存着，点模型名回填，不用再手打
        private List<string> apiModels = new List<string>();
        private bool apiModelsLoading = false;
        private bool apiPickOpen = false;
        private string apiPickQuery = "";
        private Vector2 apiPickScroll = Vector2.zero;
        private GUIStyle apiMiniOn, apiMiniInk, apiModelOn, apiModelOff;

        // 副 API（记忆 / 概括 / 群聊等杂活通道）
        private string subKeyEdit = "", subUrlEdit = "", subModelEdit = "", subProviderEdit = "openai";
        private string subMaxEdit = "3500";
        private bool subOnEdit = true, subShowKey = false, subTesting = false;
        private string subMsg = "";
        private float subMsgUntil = 0f;
        private Vector2 subScroll = Vector2.zero;
        private float subContentH = 900f;
        private GUIStyle apiLink;
        private bool apiParamOpen = false;   // 「生成参数」默认折叠
        private bool apiCotOpen = false;     // 「思考过程与自定义 CoT」子页
        private string apiCotEdit = "";
        private Vector2 apiCotScroll = Vector2.zero;
        private string apiCotMsg = "";
        private float apiCotMsgUntil = 0f;

        private void OpenApiPage()
        {
            ApiLoadPresets();
            apiKeyEdit = (cfgKey == null || cfgKey.Value == null) ? "" : cfgKey.Value.Trim();
            apiUrlEdit = (cfgUrl == null || cfgUrl.Value == null) ? "" : cfgUrl.Value.Trim();
            apiModelEdit = (cfgModel == null || cfgModel.Value == null) ? "" : cfgModel.Value.Trim();
            apiMaxEdit = (cfgMaxTokens == null ? 300 : cfgMaxTokens.Value).ToString();
            apiTempEdit = (cfgTemp == null ? 1f : cfgTemp.Value);
            apiTempStr = apiTempEdit.ToString("F2");
            apiShowKey = false;
            apiTesting = false;
            apiMsg = "";
            apiPickOpen = false;
            apiSheet = 0;

            // cfg 里旧数据只存了 openai/anthropic/gemini，也接受 auto
            string raw = (cfgProvider == null || cfgProvider.Value == null) ? "" : cfgProvider.Value.Trim().ToLower();
            if (raw != "openai" && raw != "anthropic" && raw != "gemini") raw = "auto";
            apiFmtEdit = raw;
            apiChannelEdit = ApiChannelOfUrl(apiUrlEdit);
            page = 15;
        }

        private bool ApiReady()
        {
            return cfgKey != null && cfgKey.Value != null && cfgKey.Value.Trim().Length > 0;
        }

        private string ProvName(string id)
        {
            if (id == "anthropic") return "Claude";
            if (id == "gemini") return "Gemini";
            return "OpenAI 兼容";
        }

        private string ApiStatusLine()
        {
            string model = (cfgModel == null || string.IsNullOrEmpty(cfgModel.Value)) ? "未设置模型" : cfgModel.Value.Trim();
            if (!ApiReady()) return "还没填 Key";
            return ProvName(ProviderId()) + " · " + model;
        }

        // 把编辑框里的值落到 cfg（save=false 时只在内存里生效，供「测试」用）
        private void ApplyApiBuffers(bool save)
        {
            try
            {
                string u = (apiUrlEdit == null) ? "" : apiUrlEdit.Trim();
                string m = (apiModelEdit == null) ? "" : apiModelEdit.Trim();
                string maxs = (apiMaxEdit == null) ? "" : apiMaxEdit.Trim();
                cfgKey.Value = (apiKeyEdit == null) ? "" : apiKeyEdit.Trim();
                cfgUrl.Value = u;
                cfgModel.Value = m;
                cfgProvider.Value = string.IsNullOrEmpty(apiFmtEdit) ? "auto" : apiFmtEdit;
                int mx;
                if (!int.TryParse(maxs, out mx) || mx < 16) mx = 2048;
                if (mx > 65536) mx = 65536;
                float tv;
                if (float.TryParse((apiTempStr == null ? "" : apiTempStr.Trim()), out tv))
                    apiTempEdit = Mathf.Clamp(tv, 0f, 2f);
                cfgMaxTokens.Value = mx;
                cfgTemp.Value = Mathf.Clamp(apiTempEdit, 0f, 2f);
                apiUrlEdit = u;
                apiModelEdit = m;
                apiMaxEdit = mx.ToString();
                apiTempStr = apiTempEdit.ToString("F2");
                if (save)
                {
                    // 保存 = 顺手更新当前预设，不然改了模型还要再点一次「更新」
                    ApiSyncActivePreset();
                    Config.Save();
                }
            }
            catch (Exception e)
            {
                Logger.LogWarning("[AICHAT] api apply: " + e.Message);
            }
        }

        private void SaveApi()
        {
            ApplyApiBuffers(true);
            ApiSay("已保存 · " + ProvName(ProviderId()) + " / " + cfgModel.Value);
            Logger.LogInfo("[AICHAT] api saved fmt=" + ProviderId() + " endpoint=" + cfgUrl.Value
                + " model=" + cfgModel.Value + " key=" + (ApiReady() ? "yes" : "empty"));
        }

        private void ApiSay(string s)
        {
            apiMsg = s;
            apiMsgUntil = Time.realtimeSinceStartup + 10f;
        }

        private IEnumerator TestApiCo()
        {
            ApplyApiBuffers(false);
            if (!ApiReady()) { apiTesting = false; ApiSay("先填 API Key"); yield break; }

            List<LlmTurn> turns = new List<LlmTurn>();
            LlmTurn t = new LlmTurn();
            t.role = "user";
            t.text = "ping";
            turns.Add(t);

            string err = null;
            float t0 = Time.realtimeSinceStartup;
            // token 给太少会变成「没返回内容」，让人以为是 Key 错了：
            // 推理型模型思考就吃光了。给 256 再判断，最多多花几分钱。
            yield return LlmCall("", turns, 256, 0f,
                delegate (string s) { },
                delegate (string e) { err = e; });
            float ms = (Time.realtimeSinceStartup - t0) * 1000f;

            apiTesting = false;
            if (err != null)
            {
                ApiSay("连接失败 · " + err);
                Logger.LogWarning("[AICHAT] api test failed: " + err);
            }
            else
            {
                ApiSay("连接正常 · " + Mathf.RoundToInt(ms) + "ms");
                DiagOk("API", "连接正常 · " + Mathf.RoundToInt(ms) + "ms");
                Logger.LogInfo("[AICHAT] api test ok " + Mathf.RoundToInt(ms) + "ms provider=" + ProviderId());
            }
        }

        // 「读取列表」：拿当前编辑框里的地址和 Key 去问服务商要模型清单
        private IEnumerator FetchModelsCo()
        {
            apiModelsLoading = true;
            string url = TgtUrl == null ? "" : TgtUrl.Trim();
            string key = (TgtKey == null) ? "" : TgtKey.Trim();
            string fmt = ResolveFmt(TgtFmt, url);
            if (key.Length == 0)
            {
                apiModelsLoading = false;
                TgtSay("先填 API Key");
                yield break;
            }
            TgtSay("正在读取 " + ApiHostOf(url) + " 的模型…");

            List<string> got = null;
            string err = null;
            yield return LlmFetchModels(key, url, fmt,
                delegate (List<string> l) { got = l; },
                delegate (string e) { err = e; });

            apiModelsLoading = false;
            if (err != null)
            {
                TgtSay("读取失败 · " + err);
                Logger.LogWarning("[AICHAT] models failed: " + err);
                yield break;
            }
            apiModels = got;
            DiagOk("API", "读到 " + (got == null ? 0 : got.Count) + " 个模型");
            apiPickQuery = "";
            apiPickScroll = Vector2.zero;
            apiPickOpen = true;
            TgtSay("读到 " + (got == null ? 0 : got.Count) + " 个模型，点一个就用");
            Logger.LogInfo("[AICHAT] models ok: " + (got == null ? 0 : got.Count));
        }

        private void DrawApiPage(float top)
        {
            InitVec();                        // 入口卡要读向量开关，别等进了向量页才初始化
            apiTgt = 0;                       // 这一页的浮层 / 模型选择都改主 API
            if (apiCotOpen) { DrawCotSettingsPage(top); return; }
            if (apiPickOpen) { DrawModelPicker(top); return; }
            if (apiSheet > 0) { DrawApiSheet(top); return; }

            ApBg();
            BuildAppUi();
            ApiEnsureStyles();

            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            ApBack(top + 6f, "AI 对话", "预设、通道、接口与生成参数", delegate { page = 9; });

            float viewTop = top + 62f;
            float viewH = H - (viewTop - PanelRect.y) - 10f;
            if (viewH < 120f) viewH = 120f;
            Rect view = new Rect(px, viewTop, pw, viewH);
            float cw = pw - 8f;

            apiScroll = DragScroll("apipage", view, apiScroll, apiContentH);
            apiScroll = GUI.BeginScrollView(view, apiScroll,
                new Rect(0f, 0f, cw, apiContentH), false, false, GUIStyle.none, GUIStyle.none);

            float y = 2f;

            // ---------- 预设 ----------
            GUI.Label(new Rect(0f, y, 160f, 18f), "API 预设", apGroup);
            GUI.Label(new Rect(cw - 70f, y, 70f, 18f), apiPresets.Count + "/" + ApiPresetMax, apiCount);
            y += 22f;

            ApiSelectRow(new Rect(0f, y, cw, 46f), ApiActiveName(),
                         delegate { apiSheet = 1; apiSheetScroll = Vector2.zero; });
            y += 54f;

            float bw = (cw - 16f) / 3f;
            ApiActionCell(new Rect(0f, y, bw, 50f), "plus", "新建",
                          delegate { ApiSaveAsPreset(); });
            ApiActionCell(new Rect(bw + 8f, y, bw, 50f), "pencil", "改名", delegate
            {
                ApiPreset p = ApiActivePreset();
                if (p == null) { ApiSay("先选中一条预设再改名"); return; }
                apiRenameBuf = p.name;
                apiSheet = 4;
            });
            ApiActionCell(new Rect((bw + 8f) * 2f, y, bw, 50f), "trash", "删除",
                          delegate { ApiDeletePreset(); });
            y += 56f;

            y += 8f;

            // ---------- 通道（副 API / 向量记忆） ----------
            GUI.Label(new Rect(0f, y, 160f, 18f), "通道", apGroup);
            y += 22f;

            // 放在预设下面：以前缩在页面最底部，得滚到底才看得见，等于没入口
            string subBrief;
            if (cfgSubOn != null && !cfgSubOn.Value) subBrief = "已关闭 · 记忆与概括走主 API";
            else if (SubReady()) subBrief = cfgSubModel.Value.Trim() + " · 记忆与概括";
            else subBrief = "未配置 · 记忆与概括走主 API";
            ApCard(new Rect(0f, y, cw, 58f));
            GUI.Label(new Rect(14f, y + 9f, cw - 54f, 20f), "副 API", apBody);
            GUI.Label(new Rect(14f, y + 29f, cw - 54f, 18f), subBrief, apSub);
            IcDraw(new Rect(cw - 28f, y + 20f, 16f, 16f), "chevron-right", WxDim);
            if (GUI.Button(new Rect(0f, y, cw, 58f), GUIContent.none, GUIStyle.none))
                OpenSubApiPage();
            y += 70f;

            // ---------- 向量记忆入口 ----------
            string vecBrief = VecOn ? ("已开启 · " + VecBrief()) : "未开启 · 记忆按关键词取";
            ApCard(new Rect(0f, y, cw, 58f));
            GUI.Label(new Rect(14f, y + 9f, cw - 54f, 20f), "向量记忆", apBody);
            GUI.Label(new Rect(14f, y + 29f, cw - 54f, 18f), vecBrief, apSub);
            IcDraw(new Rect(cw - 28f, y + 20f, 16f, 16f), "chevron-right", WxDim);
            if (GUI.Button(new Rect(0f, y, cw, 58f), GUIContent.none, GUIStyle.none))
                OpenVecPage();
            y += 70f;

            // ---------- 思考过程与自定义 CoT 入口 ----------
            int tm = (cfgThinkMode == null) ? 0 : Mathf.Clamp(cfgThinkMode.Value, 0, 3);
            string cotBrief = (tm == 0) ? "已关闭 · 不显示思考过程"
                : (tm == 1 ? "原生思考 · 显示模型自带思考"
                : (tm == 2 ? "内置角色内心戏 CoT · 气泡上方折叠"
                : "自定义 CoT · 使用你编写的思考模板"));
            ApCard(new Rect(0f, y, cw, 58f));
            GUI.Label(new Rect(14f, y + 9f, cw - 54f, 20f), "思考过程与 CoT", apBody);
            GUI.Label(new Rect(14f, y + 29f, cw - 54f, 18f), cotBrief, apSub);
            IcDraw(new Rect(cw - 28f, y + 20f, 16f, 16f), "chevron-right", WxDim);
            if (GUI.Button(new Rect(0f, y, cw, 58f), GUIContent.none, GUIStyle.none))
            {
                apiCotEdit = (cfgCustomCot == null || string.IsNullOrEmpty(cfgCustomCot.Value))
                    ? DefaultChatCotPrompt : cfgCustomCot.Value;
                apiCotMsg = "";
                apiCotScroll = Vector2.zero;
                apiCotOpen = true;
            }
            y += 70f;

            // ---------- 角色语音条（火山 1.5 / MiniMax / OpenAI 兼容 / Fish Audio） ----------
            VoiceEnsureConfig();
            string vBrief = VoiceReady()
                ? ("已开启 · " + VoiceProvShort[VoiceProvider()] + " · " + (cfgVoiceModel.Value ?? ""))
                : "未开启 · 支持火山 1.5 / 火山 TTS / MiniMax / OpenAI / Fish";
            ApCard(new Rect(0f, y, cw, 58f));
            GUI.Label(new Rect(14f, y + 9f, cw - 54f, 20f), "角色语音条", apBody);
            GUI.Label(new Rect(14f, y + 29f, cw - 54f, 18f), vBrief, apSub);
            IcDraw(new Rect(cw - 28f, y + 20f, 16f, 16f), "chevron-right", WxDim);
            if (GUI.Button(new Rect(0f, y, cw, 58f), GUIContent.none, GUIStyle.none))
                OpenVoiceSettingsPage(page, selected);
            y += 70f;

            // ---------- 接口 ----------
            GUI.Label(new Rect(0f, y, 160f, 18f), "接口", apGroup);
            y += 22f;

            float ix = 14f, iw = cw - 28f;

            // 渠道 + 请求格式。卡片内上下留白对称（上 12 / 下 16）——
            // 之前下沿只留 2px，看着像被裁掉了。
            ApCard(new Rect(0f, y, cw, 170f));
            float cy = y + 12f;
            GUI.Label(new Rect(ix, cy, iw, 16f), "渠道", apSub);
            ApiSelectRow(new Rect(ix, cy + 22f, iw, 44f), apiChannelEdit,
                         delegate { apiSheet = 2; apiSheetScroll = Vector2.zero; });
            GUI.Label(new Rect(ix, cy + 78f, iw, 16f), "请求格式", apSub);
            ApiSelectRow(new Rect(ix, cy + 100f, iw, 42f), ApiFmtName(apiFmtEdit),
                         delegate { apiSheet = 3; apiSheetScroll = Vector2.zero; });
            y += 182f;

            // 地址 + 密钥
            ApCard(new Rect(0f, y, cw, 166f));
            cy = y + 12f;
            GUI.Label(new Rect(ix, cy, iw, 16f), "接口地址", apSub);
            ApiBeginField(new Rect(ix, cy + 22f, iw, 40f));
            ApGhostTx(new Rect(ix + 10f, cy + 22f, iw - 20f, 40f),
                      "https://…/v1/chat/completions", apiUrlEdit);
            apiUrlEdit = GUI.TextField(new Rect(ix + 10f, cy + 30f, iw - 20f, 24f),
                                       apiUrlEdit == null ? "" : apiUrlEdit, 300, apInput);

            GUI.Label(new Rect(ix, cy + 74f, 120f, 16f), "API Key", apSub);
            ApSeg(new Rect(ix + iw - 96f, cy + 70f, 96f, 22f), new string[] { "隐藏", "显示" },
                  apiShowKey ? 1 : 0, delegate (int i) { apiShowKey = (i == 1); });
            ApiBeginField(new Rect(ix, cy + 96f, iw, 40f));
            if (apiShowKey)
                apiKeyEdit = GUI.TextField(new Rect(ix + 10f, cy + 104f, iw - 20f, 24f),
                                           apiKeyEdit == null ? "" : apiKeyEdit, 200, apInput);
            else
                apiKeyEdit = GUI.PasswordField(new Rect(ix + 10f, cy + 104f, iw - 20f, 24f),
                                               apiKeyEdit == null ? "" : apiKeyEdit, '*', 200, apInput);
            y += 178f;

            // 模型名 + 读取
            ApCard(new Rect(0f, y, cw, 128f));
            cy = y + 12f;
            GUI.Label(new Rect(ix, cy, iw, 16f), "模型", apSub);
            ApiBeginField(new Rect(ix, cy + 22f, iw, 38f));
            ApGhostTx(new Rect(ix + 10f, cy + 22f, iw - 20f, 38f), "例如 deepseek-chat", apiModelEdit);
            apiModelEdit = GUI.TextField(new Rect(ix + 10f, cy + 29f, iw - 20f, 24f),
                                         apiModelEdit == null ? "" : apiModelEdit, 120, apInput);
            float mbw = (iw - 8f) * 0.5f;
            if (apiModelsLoading)
                ApButton(new Rect(ix, cy + 72f, mbw, 30f), "读取中…", null, false);
            else
                ApButton(new Rect(ix, cy + 72f, mbw, 30f), "读取列表",
                         delegate { StartCoroutine(FetchModelsCo()); }, false);
            if (apiModels != null && apiModels.Count > 0)
                ApButton(new Rect(ix + mbw + 8f, cy + 72f, mbw, 30f),
                         "从列表选 " + apiModels.Count, delegate
                         {
                             apiPickQuery = "";
                             apiPickScroll = Vector2.zero;
                             apiPickOpen = true;
                         }, true);
            else
                ApButton(new Rect(ix + mbw + 8f, cy + 72f, mbw, 30f), "从列表选", null, false);
            y += 140f;

            // 生成参数：默认折叠成一行（温度 + token 一眼能看到），点开才出输入框。
            // 整页已经有预设、副 API、渠道、地址、模型、按钮，参数天天调的机会不多。
            float paramH = apiParamOpen ? 128f : 46f;
            ApCard(new Rect(0f, y, cw, paramH));
            GUI.Label(new Rect(ix, y + 13f, 96f, 20f), "生成参数", apBody);
            string paramBrief = "温度 " + (apiTempStr == null ? "—" : apiTempStr)
                              + " · " + (apiMaxEdit == null ? "—" : apiMaxEdit) + " token";
            GUI.Label(new Rect(ix + 96f, y + 13f, iw - 132f, 20f), paramBrief, apRight);
            ApiChevron(new Rect(cw - 30f, y + 15f, 16f, 16f), apiParamOpen, WxDim);
            if (GUI.Button(new Rect(0f, y, cw, 46f), GUIContent.none, GUIStyle.none))
                apiParamOpen = !apiParamOpen;

            if (apiParamOpen)
            {
                cy = y + 52f;
                float half = (iw - 12f) * 0.5f;
                GUI.Label(new Rect(ix, cy, half, 16f), "温度 0~2", apSub);
                GUI.Label(new Rect(ix + half + 12f, cy, half, 16f), "最大 token", apSub);
                ApiBeginField(new Rect(ix, cy + 22f, half, 36f));
                apiTempStr = GUI.TextField(new Rect(ix + 10f, cy + 28f, half - 20f, 24f),
                                           apiTempStr == null ? "" : apiTempStr, 4, apInput);
                ApiBeginField(new Rect(ix + half + 12f, cy + 22f, half, 36f));
                apiMaxEdit = GUI.TextField(new Rect(ix + half + 22f, cy + 28f, half - 20f, 24f),
                                           apiMaxEdit == null ? "" : apiMaxEdit, 5, apInput);
            }
            y += paramH + 12f;

            float hw = (cw - 8f) * 0.5f;
            ApButton(new Rect(0f, y, hw, 42f), "保存", delegate { SaveApi(); }, true);
            if (apiTesting)
                ApButton(new Rect(hw + 8f, y, hw, 42f), "测试中…", null, false);
            else
                ApButton(new Rect(hw + 8f, y, hw, 42f), "测试连接", delegate
                {
                    apiTesting = true;
                    ApiSay("正在连接 " + ApiHostOf(apiUrlEdit) + " …");
                    StartCoroutine(TestApiCo());
                }, false);
            y += 52f;

            if (apiLine == null)
            {
                // 换行 + Overflow：这个字体行高比 rect 大，Clip + 不换行会裁成一条缝
                apiLine = St(12, WxSub, TextAnchor.MiddleLeft, true);
                apiLine.clipping = TextClipping.Overflow;
            }
            string lineTxt;
            if (!string.IsNullOrEmpty(apiMsg) && Time.realtimeSinceStartup < apiMsgUntil) lineTxt = apiMsg;
            else lineTxt = ApiReady() ? "当前：" + ApiStatusLine() : "填完 Key 才能聊天；记录只存本机";
            GUI.Label(new Rect(0f, y, cw, 26f), lineTxt, apiLine);
            y += 32f;

            apiContentH = y + 6f;   // 下一帧的滚动范围按这次实际排版算，不用手算
            GUI.EndScrollView();
        }

        // ================= 思考过程与自定义 CoT 设置页 =================
        private void DrawCotSettingsPage(float top)
        {
            ApBg();
            BuildAppUi();
            ApiEnsureStyles();

            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            ApBack(top + 6f, "思考过程与 CoT", "折叠显示模型思考 · 支持自定义内心戏", delegate { apiCotOpen = false; });

            float viewTop = top + 62f;
            float viewH = H - (viewTop - PanelRect.y) - 10f;
            if (viewH < 120f) viewH = 120f;
            Rect view = new Rect(px, viewTop, pw, viewH);
            float cw = pw - 8f;

            float contentH = 520f;
            apiCotScroll = DragScroll("apicot", view, apiCotScroll, contentH);
            apiCotScroll = GUI.BeginScrollView(view, apiCotScroll,
                new Rect(0f, 0f, cw, contentH), false, false, GUIStyle.none, GUIStyle.none);

            float y = 2f;
            int tm = (cfgThinkMode == null) ? 0 : Mathf.Clamp(cfgThinkMode.Value, 0, 3);

            GUI.Label(new Rect(0f, y, cw, 18f), "思考模式", apGroup);
            y += 22f;
            ApCard(new Rect(0f, y, cw, 124f));
            ApSeg(new Rect(12f, y + 12f, cw - 24f, 30f),
                new string[] { "关", "原生思考", "内置 CoT", "自定义" },
                tm,
                delegate (int idx)
                {
                    if (cfgThinkMode != null) { cfgThinkMode.Value = idx; Config.Save(); }
                });
            string modeDesc = (tm == 0)
                ? "关：不请求原生思考、不注入 CoT（若模型自带 <think> 标签仍会自动剥离，绝不泄漏到气泡）。"
                : (tm == 1
                    ? "原生思考：对 Gemini 2.5/3.0 开启 includeThoughts，并捕获 DeepSeek-R1 等推理模型的 reasoning_content，在私聊回复上方折叠显示「思考过程 ▾」。"
                    : (tm == 2
                        ? "内置 CoT：在私聊中自动注入精炼版「角色内心戏 CoT」（感知情绪 → 贴合人设 → 拿捏口吻），并在气泡上方折叠展示，任何模型都可用！"
                        : "自定义 CoT：把下方你编写/粘贴的 CoT 提示词注入私聊。支持 <think> / <thinking> / <thought> / <electric> 标签，自动剥离并折叠显示。"));
            GUIStyle dSt = St(11, WxSub, TextAnchor.UpperLeft, false);
            dSt.wordWrap = true;
            GUI.Label(new Rect(12f, y + 50f, cw - 24f, 66f), modeDesc, dSt);
            y += 136f;

            GUI.Label(new Rect(0f, y, cw, 18f), "自定义 CoT 模板（支持粘贴酒馆 CoT 片段）", apGroup);
            y += 22f;
            ApCard(new Rect(0f, y, cw, 232f));
            GUIStyle taSt = St(12, WxInk, TextAnchor.UpperLeft, false);
            taSt.wordWrap = true;
            Rect taBg = new Rect(10f, y + 10f, cw - 20f, 212f);
            ApField(taBg, 10f, false);
            apiCotEdit = GUI.TextArea(new Rect(taBg.x + 8f, taBg.y + 8f, taBg.width - 16f, taBg.height - 16f),
                apiCotEdit == null ? "" : apiCotEdit, 4000, taSt);
            y += 244f;

            float hw = (cw - 8f) * 0.5f;
            ApButton(new Rect(0f, y, hw, 38f), "恢复默认模板", delegate
            {
                apiCotEdit = DefaultChatCotPrompt;
                apiCotMsg = "已恢复默认角色内心戏模板（记得点保存）";
                apiCotMsgUntil = Time.realtimeSinceStartup + 6f;
            }, false);
            ApButton(new Rect(hw + 8f, y, hw, 38f), "保存 CoT 设置", delegate
            {
                if (cfgCustomCot != null) cfgCustomCot.Value = (apiCotEdit ?? "").Trim();
                try { Config.Save(); } catch { }
                apiCotMsg = "已保存 · 若用思考模型建议把最大 Token 设为 2048~4096";
                apiCotMsgUntil = Time.realtimeSinceStartup + 8f;
            }, true);
            y += 46f;

            if (!string.IsNullOrEmpty(apiCotMsg) && Time.realtimeSinceStartup < apiCotMsgUntil)
                GUI.Label(new Rect(2f, y, cw - 4f, 22f), apiCotMsg, St(11, WxAcc, TextAnchor.MiddleLeft, false));

            GUI.EndScrollView();
        }

        // ================= 副 API（杂活通道）=================
        private void OpenSubApiPage()
        {
            subOnEdit = cfgSubOn == null || cfgSubOn.Value;
            subKeyEdit = (cfgSubKey == null || cfgSubKey.Value == null) ? "" : cfgSubKey.Value.Trim();
            subUrlEdit = (cfgSubUrl == null || cfgSubUrl.Value == null) ? "" : cfgSubUrl.Value.Trim();
            subModelEdit = (cfgSubModel == null || cfgSubModel.Value == null) ? "" : cfgSubModel.Value.Trim();
            subProviderEdit = SubProviderId();
            subChannelEdit = string.IsNullOrEmpty(subUrlEdit) ? "" : ApiChannelOfUrl(subUrlEdit);
            subMaxEdit = SubMaxTokens().ToString();
            subShowKey = false; subTesting = false; subMsg = "";
            apiSheet = 0; apiPickOpen = false;
            subScroll = Vector2.zero;
            page = 18;
        }

        private void SubSay(string s)
        {
            subMsg = s;
            subMsgUntil = Time.realtimeSinceStartup + 10f;
        }

        // 把编辑框落到 cfg（save=false 只改内存，供「测试」用）
        private void ApplySubBuffers(bool save)
        {
            try
            {
                cfgSubOn.Value = subOnEdit;
                cfgSubProvider.Value = string.IsNullOrEmpty(subProviderEdit) ? "openai" : subProviderEdit;
                cfgSubKey.Value = (subKeyEdit == null) ? "" : subKeyEdit.Trim();
                cfgSubUrl.Value = (subUrlEdit == null) ? "" : subUrlEdit.Trim();
                cfgSubModel.Value = (subModelEdit == null) ? "" : subModelEdit.Trim();
                int smx;
                if (!int.TryParse((subMaxEdit == null) ? "" : subMaxEdit.Trim(), out smx)) smx = 3500;
                smx = Mathf.Clamp(smx, 256, 65536);
                cfgSubMaxTokens.Value = smx;
                subMaxEdit = smx.ToString();
                if (save)
                {
                    ApiSyncSubPreset();   // 预设列表共用：把改动的值回写到副通道选中的那条
                    Config.Save();
                }
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] sub api apply: " + e.Message); }
        }

        // 副通道保存时回写它自己那条预设。主 API 的 active 指针和 cfg 一概不动，
        // 所以「主用 A、副用 B」互不影响；改的是预设本身的档案内容。
        private void ApiSyncSubPreset()
        {
            ApiPreset p = ApiSubPreset();
            if (p == null) return;
            p.channel = string.IsNullOrEmpty(subChannelEdit) ? ApiChannelOfUrl(subUrlEdit) : subChannelEdit;
            p.url = (subUrlEdit == null) ? "" : subUrlEdit.Trim();
            p.model = (subModelEdit == null) ? "" : subModelEdit.Trim();
            p.fmt = string.IsNullOrEmpty(subProviderEdit) ? "auto" : subProviderEdit;
            p.key = (subKeyEdit == null) ? "" : subKeyEdit.Trim();
            ApiSavePresets();
        }

        private void SaveSubApi()
        {
            ApplySubBuffers(true);
            SubSay("已保存 · " + SubStatusLine());
            DiagOk("副 API", "配置已保存 · " + SubStatusLine());
            Logger.LogInfo("[AICHAT] sub api saved model=" + cfgSubModel.Value);
        }

        private IEnumerator TestSubApiCo()
        {
            subTesting = true;
            ApplySubBuffers(false);
            if (!SubReady())
            {
                SubSay("没配齐 · 留空会自动用主 API");
                subTesting = false;
                yield break;
            }
            SubSay("正在测试 " + ApiHostOf(subUrlEdit) + " …");
            string err = null;
            float t0 = Time.realtimeSinceStartup;
            // 小快模型 64 token 足够；推理模型会被思考吃光，所以副 API 别填推理型
            yield return LlmAskSub("只回复一个字：好", "ping", 256, 0f,
                delegate (string s) { },
                delegate (string e) { err = e; });
            subTesting = false;
            if (err != null) { SubSay("副 API 失败 · " + err); yield break; }
            int ms = Mathf.RoundToInt((Time.realtimeSinceStartup - t0) * 1000f);
            SubSay("副 API 正常 · " + ms + "ms · " + subModelEdit);
            DiagOk("副 API", "连接正常 · " + ms + "ms · " + subModelEdit);
        }

        // 副 API 页：排版跟主 API 那页一致 —— 分组标题 + 卡片 + 下拉，同一套保存 / 测试。
        // 区别只是它没有独立的一整套预设，改成「从预设套用」。
        private void DrawSubApiPage(float top)
        {
            apiTgt = 1;                        // 这一页的浮层 / 模型选择都改副 API
            if (apiPickOpen) { DrawModelPicker(top); return; }
            if (apiSheet > 0) { DrawApiSheet(top); return; }

            ApBg();
            BuildAppUi();
            ApiEnsureStyles();

            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            ApBack(top + 6f, "副 API", "记忆与概括走这条", delegate
            {
                apiTgt = 0; apiSheet = 0; apiPickOpen = false;
                page = 15;
            });

            float viewTop = top + 62f;
            float viewH = H - (viewTop - PanelRect.y) - 10f;
            if (viewH < 120f) viewH = 120f;
            // 保存 / 测试 固定在底部：内容再长也不用滚到底才能保存，
            // 滚动区被切的是卡片，不会切到按钮。
            const float footH = 52f;
            Rect view = new Rect(px, viewTop, pw, Mathf.Max(80f, viewH - footH - 10f));
            float cw = pw - 8f;

            subScroll = DragScroll("subapipage", view, subScroll, subContentH);
            subScroll = GUI.BeginScrollView(view, subScroll,
                new Rect(0f, 0f, cw, subContentH), false, false, GUIStyle.none, GUIStyle.none);

            float ix = 14f, iw = cw - 28f;
            float y = 2f;

            // ---------- 通道开关 ----------
            GUI.Label(new Rect(0f, y, 160f, 18f), "通道", apGroup);
            y += 22f;

            ApCard(new Rect(0f, y, cw, 68f));
            GUI.Label(new Rect(ix, y + 12f, iw - 70f, 20f), "启用副 API", apBody);
            ApSwitch(new Rect(cw - 60f, y + 8f, 46f, 26f), subOnEdit,
                  delegate (bool v) { subOnEdit = v; }, "sub_api_on");
            // 状态与操作回执都写在这张卡里 —— 底部再放一行会被手机边缘切一半
            string subTop = (!string.IsNullOrEmpty(subMsg) && Time.realtimeSinceStartup < subMsgUntil)
                ? subMsg : SubStatusLine();
            GUI.Label(new Rect(ix, y + 38f, iw, 18f), subTop, apSub);
            y += 84f;

            // ---------- 预设 ----------
            // 预设列表主副共用，但各自记「当前用哪条」：主选 A、副选 B 互不覆盖。
            GUI.Label(new Rect(0f, y, 60f, 18f), "预设", apGroup);
            y += 22f;
            ApiSelectRow(new Rect(0f, y, cw, 46f), ApiSubActiveName(),
                         delegate { TgtOpenSheet(1); });
            y += 58f;

            // ---------- 接口 ----------
            if (apiLink == null) { apiLink = St(12, WxAcc, TextAnchor.MiddleRight, false); }
            GUI.Label(new Rect(0f, y, 60f, 18f), "接口", apGroup);
            if (GUI.Button(new Rect(cw - 88f, y - 4f, 88f, 26f), GUIContent.none, GUIStyle.none))
            {
                subKeyEdit = (cfgKey == null || cfgKey.Value == null) ? "" : cfgKey.Value.Trim();
                subUrlEdit = (cfgUrl == null || cfgUrl.Value == null) ? "" : cfgUrl.Value.Trim();
                subChannelEdit = string.IsNullOrEmpty(subUrlEdit) ? "" : ApiChannelOfUrl(subUrlEdit);
                subProviderEdit = ProviderId();
                subActiveId = "";
                SubSay("已复制主 API 的 Key / 地址，填个模型名就行");
            }
            GUI.Label(new Rect(cw - 88f, y, 88f, 18f), "沿用主 API", apiLink);
            y += 28f;

            // 渠道 + 请求格式
            ApCard(new Rect(0f, y, cw, 170f));
            float cy = y + 12f;
            GUI.Label(new Rect(ix, cy, iw, 16f), "渠道", apSub);
            ApiSelectRow(new Rect(ix, cy + 22f, iw, 44f), TgtChannel,
                         delegate { TgtOpenSheet(2); });
            GUI.Label(new Rect(ix, cy + 78f, iw, 16f), "请求格式", apSub);
            ApiSelectRow(new Rect(ix, cy + 100f, iw, 42f), ApiFmtName(TgtFmt),
                         delegate { TgtOpenSheet(3); });
            y += 182f;

            // 地址 + 密钥
            ApCard(new Rect(0f, y, cw, 166f));
            cy = y + 12f;
            GUI.Label(new Rect(ix, cy, iw, 16f), "接口地址", apSub);
            ApiBeginField(new Rect(ix, cy + 22f, iw, 40f));
            ApGhostTx(new Rect(ix + 10f, cy + 22f, iw - 20f, 40f),
                      "https://…/v1/chat/completions", subUrlEdit);
            subUrlEdit = GUI.TextField(new Rect(ix + 10f, cy + 30f, iw - 20f, 24f),
                                       subUrlEdit == null ? "" : subUrlEdit, 300, apInput);

            GUI.Label(new Rect(ix, cy + 74f, 120f, 16f), "API Key", apSub);
            ApSeg(new Rect(ix + iw - 96f, cy + 70f, 96f, 22f), new string[] { "隐藏", "显示" },
                  subShowKey ? 1 : 0, delegate (int i) { subShowKey = (i == 1); });
            ApiBeginField(new Rect(ix, cy + 96f, iw, 40f));
            if (subShowKey)
                subKeyEdit = GUI.TextField(new Rect(ix + 10f, cy + 104f, iw - 20f, 24f),
                                           subKeyEdit == null ? "" : subKeyEdit, 200, apInput);
            else
                subKeyEdit = GUI.PasswordField(new Rect(ix + 10f, cy + 104f, iw - 20f, 24f),
                                               subKeyEdit == null ? "" : subKeyEdit, '*', 200, apInput);
            y += 178f;

            // 模型 + 读取
            ApCard(new Rect(0f, y, cw, 128f));
            cy = y + 12f;
            GUI.Label(new Rect(ix, cy, iw, 16f), "模型", apSub);
            ApiBeginField(new Rect(ix, cy + 22f, iw, 38f));
            ApGhostTx(new Rect(ix + 10f, cy + 22f, iw - 20f, 38f), "例如 deepseek-chat", subModelEdit);
            subModelEdit = GUI.TextField(new Rect(ix + 10f, cy + 29f, iw - 20f, 24f),
                                         subModelEdit == null ? "" : subModelEdit, 120, apInput);
            float mbw = (iw - 8f) * 0.5f;
            if (apiModelsLoading)
                ApButton(new Rect(ix, cy + 72f, mbw, 30f), "读取中…", null, false);
            else
                ApButton(new Rect(ix, cy + 72f, mbw, 30f), "读取列表",
                         delegate { StartCoroutine(FetchModelsCo()); }, false);
            if (apiModels != null && apiModels.Count > 0)
                ApButton(new Rect(ix + mbw + 8f, cy + 72f, mbw, 30f),
                         "从列表选 " + apiModels.Count, delegate
                         {
                             apiPickQuery = "";
                             apiPickScroll = Vector2.zero;
                             apiPickOpen = true;
                         }, true);
            else
                ApButton(new Rect(ix + mbw + 8f, cy + 72f, mbw, 30f), "从列表选", null, false);
            y += 140f;

            // 生成参数：副通道自己的 token 上限，跟主 API 的「最大 token」互不影响。
            // 一行式：左边名字、右边数值框，比「标签 + 半宽输入框」更像设置项。
            ApCard(new Rect(0f, y, cw, 58f));
            GUI.Label(new Rect(ix, y + 8f, iw - 132f, 42f), "最大 token", apBody);
            ApiBeginField(new Rect(cw - 146f, y + 11f, 132f, 36f));
            subMaxEdit = GUI.TextField(new Rect(cw - 136f, y + 17f, 112f, 24f),
                                       subMaxEdit == null ? "" : subMaxEdit, 5, apInput);
            y += 70f;

            subContentH = y + 4f;
            GUI.EndScrollView();

            // ---------- 底部固定条 ----------
            float footY = view.y + view.height + 8f;
            ApFill(new Rect(PanelRect.x, footY - 8f, PW, footH + 8f), 0f, WxCard);
            ApLine(px, footY - 8f, pw);
            float hw = (pw - 8f) * 0.5f;
            ApButton(new Rect(px, footY, hw, 40f), "保存", delegate { SaveSubApi(); }, true);
            if (subTesting)
                ApButton(new Rect(px + hw + 8f, footY, hw, 40f), "测试中…", null, false);
            else
                ApButton(new Rect(px + hw + 8f, footY, hw, 40f), "测试连接", delegate
                {
                    subTesting = true;
                    StartCoroutine(TestSubApiCo());
                }, false);
        }

        // ================= 模型选择面板 =================
        // 盖住整页（而不是弹半屏），列表多的时候滚起来才顺手；关掉就回到设置页。
        private void DrawModelPicker(float top)
        {
            ApBg();
            BuildAppUi();
            if (apiMiniOn == null)
            {
                apiMiniOn = St(12, WxOnAcc, TextAnchor.MiddleCenter, false);
                apiMiniInk = St(12, WxInk, TextAnchor.MiddleCenter, false);
                apiModelOn = St(13, WxOnAcc, TextAnchor.MiddleLeft, false);
                apiModelOff = St(13, WxInk, TextAnchor.MiddleLeft, false);
                apiModelOn.clipping = TextClipping.Overflow;
                apiModelOff.clipping = TextClipping.Overflow;
            }

            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            float y = top + 6f;

            ApBack(y, "选择模型", apiModels.Count + " 个 · 点一下填入模型名",
                   delegate { apiPickOpen = false; });
            y += 56f;

            // 搜索：OpenRouter 这类动辄上百个，手翻不现实
            Rect sr = new Rect(px, y, pw, 42f);
            ApCard(sr);
            IcDraw(new Rect(sr.x + 12f, sr.y + 11f, 20f, 20f), "search", WxSub);
            apiPickQuery = GUI.TextField(new Rect(sr.x + 42f, sr.y + 5f, sr.width - 56f, 32f),
                                         apiPickQuery == null ? "" : apiPickQuery, 40, apInput);
            y += 50f;

            List<string> show = new List<string>();
            string q = (apiPickQuery == null) ? "" : apiPickQuery.Trim().ToLower();
            for (int i = 0; i < apiModels.Count; i++)
            {
                if (q.Length == 0 || apiModels[i].ToLower().Contains(q)) show.Add(apiModels[i]);
            }

            if (show.Count == 0)
            {
                GUI.Label(new Rect(px, y + 16f, pw, 20f), "没有匹配的模型", apCenter);
                return;
            }

            float listH = H - (y - PanelRect.y) - 12f;
            if (listH < 90f) listH = 90f;
            Rect view = new Rect(px, y, pw, listH);
            const float rowH = 46f;
            float contentH = show.Count * rowH + 6f;
            apiPickScroll = DragScroll("mpick", view, apiPickScroll, contentH);
            apiPickScroll = GUI.BeginScrollView(view, apiPickScroll,
                new Rect(0, 0, pw - 10f, contentH), false, false, GUIStyle.none, GUIStyle.none);

            string cur = (TgtModel == null) ? "" : TgtModel.Trim();
            for (int i = 0; i < show.Count; i++)
            {
                string m = show[i];
                bool on = string.Equals(m, cur, StringComparison.OrdinalIgnoreCase);
                Rect row = new Rect(0, 3f + i * rowH, pw - 10f, rowH - 6f);
                ApFill(row, 10f, on ? WxAcc : WxFloat);
                GUI.Label(new Rect(row.x + 12f, row.y, row.width - 56f, row.height),
                          m, on ? apiModelOn : apiModelOff);
                if (on)
                    GUI.Label(new Rect(row.x + row.width - 46f, row.y, 38f, row.height), "当前", apiMiniOn);
                if (GUI.Button(row, GUIContent.none, GUIStyle.none))
                {
                    TgtModel = m;
                    apiPickOpen = false;
                    TgtSay("模型改成 " + m + "，记得保存");
                }
            }
            GUI.EndScrollView();
        }

        private static string ApiHostOf(string url)
        {
            try { return new Uri(url.Trim()).Host; }
            catch { return "接口地址"; }
        }
    }
}
