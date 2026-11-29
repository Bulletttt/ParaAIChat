// LlmApi.cs —— 统一的大模型调用层：一套代码打三种接口格式
//   openai    : /v1/chat/completions（DeepSeek、Moonshot、智谱、通义、OpenRouter、Ollama、LM Studio、各种中转）
//   anthropic : /v1/messages（Claude 官方，x-api-key + anthropic-version）
//   gemini    : /v1beta/models/<model>:generateContent（Google 官方，key 在 query 里）
// 三种格式的请求体、鉴权头、返回结构都不同，外面只认「系统提示 + 若干轮对话 + 参数」。

using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using System.IO;
using BepInEx.Configuration;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        public class LlmTurn
        {
            public string role;   // "user" / "assistant"
            public string text;
            public string imagePath;   // 可选：本地图片，支持视觉的模型会一起收到
        }

        private ConfigEntry<string> cfgProvider;
        private ConfigEntry<int> cfgMaxTokens;
        private ConfigEntry<float> cfgTemp;
        // 思考过程与自定义 CoT：0 关 / 1 原生思考 / 2 内置角色内心戏 CoT / 3 自定义 CoT
        private ConfigEntry<int> cfgThinkMode;
        private ConfigEntry<string> cfgCustomCot;
        private string lastLlmThought = "";
        private int llmThinkingBudgetOverride = -1;

        private const string DefaultChatCotPrompt =
            "【第一人称沉浸内心戏（<内心>）】\n" +
            "每次回微信前，先在回复最开头用 <内心>...</内心> 包裹 2~4 句（40~110字）纯中文第一人称心里话：写你看到这条消息那一秒脑子里真正闪过的念头、小吐槽、小心思或情绪波动——就像活人盯着手机屏幕时的真实弹幕。\n" +
            "绝对禁令（防出戏）：\n" +
            "- <内心> 里你就是活生生的角色本人，必须 100% 使用自然中文，**严禁出现任何导演/AI 元视角分析词**（如「感知情绪」「贴合人设」「回三条消息」「句末不加句号」「绝不OOC」「看图说话」「扮演」等）！\n" +
            "- 写完心里话立刻闭合 </内心>，紧接着换行发给对方看的微信消息。";

        private string GetActiveChatCotPrompt()
        {
            if (cfgThinkMode == null) return "";
            if (cfgThinkMode.Value == 2) return DefaultChatCotPrompt;
            if (cfgThinkMode.Value == 3)
            {
                string c = (cfgCustomCot == null || cfgCustomCot.Value == null) ? "" : cfgCustomCot.Value.Trim();
                return c.Length > 0 ? c : DefaultChatCotPrompt;
            }
            return "";
        }

        // 副 API：单聊记忆 / 记忆概括 / 群记忆走这条，聊天正文和群聊正文永远走主 API。
        // 摘要这类活输出短、调用频繁，单开一条通道可以不跟着主聊天换模型。
        private ConfigEntry<bool> cfgSubOn;
        private ConfigEntry<string> cfgSubProvider, cfgSubKey, cfgSubUrl, cfgSubModel;
        // 副 API 自己的 token 上限：跟主 API 的 MaxTokens 完全分开。
        // 记忆抽取/概括/群记忆都在副通道上跑，它们的输出长度差很多，
        // 所以给一个独立值，调用点不再各写死一个数字。
        private ConfigEntry<int> cfgSubMaxTokens;

        private void InitLlm()
        {
            if (cfgProvider != null) return;
            cfgProvider = Config.Bind("API", "Provider", "openai",
                "接口格式：auto（按地址判断）/ openai（绝大多数）/ anthropic（Claude 官方）/ gemini（Google 官方）");
            cfgMaxTokens = Config.Bind("API", "MaxTokens", 2048,
                "单次回复的最大 token（推理型模型会先思考，额度是思考+输出一起算，300 容易被吃光）");
            cfgTemp = Config.Bind("API", "Temperature", 1.0f, "温度 0~2，越高越跳");
            cfgThinkMode = Config.Bind("API", "ThinkMode", 0,
                "思考过程显示：0 关 / 1 原生思考 / 2 内置角色内心戏 CoT / 3 自定义 CoT");
            cfgCustomCot = Config.Bind("API", "CustomCot", DefaultChatCotPrompt,
                "自定义 CoT 提示词（ThinkMode=3 时注入到私聊，支持 <think>/<thinking>/<thought>/<electric> 标签自动折叠）");

            cfgSubOn = Config.Bind("API.Sub", "Enabled", true,
                "副 API 开关：关掉后记忆/群聊全部走主 API");
            cfgSubProvider = Config.Bind("API.Sub", "Provider", "openai",
                "副 API 接口格式，默认 OpenAI 兼容（小快模型基本都是）");
            cfgSubKey = Config.Bind("API.Sub", "Key", "", "副 API 密钥；留空则自动用主 API");
            cfgSubUrl = Config.Bind("API.Sub", "Url", "", "副 API 地址；留空则自动用主 API");
            cfgSubModel = Config.Bind("API.Sub", "Model", "", "副 API 模型名；留空则自动用主 API");
            InitVec();          // 向量渠道的配置项也在这里一次性绑好
            cfgSubMaxTokens = Config.Bind("API.Sub", "MaxTokens", 3500,
                "副 API 单次回复的最大 token（上限，不是实际消耗）。群记忆要吐 JSON，"
                + "推理模型还要把思考算进这个额度，所以默认给到 3500");
        }

        // 副通道的单次上限：界面里可改，这里兜一层范围
        private int SubMaxTokens()
        {
            int v = (cfgSubMaxTokens == null) ? 3500 : cfgSubMaxTokens.Value;
            return Mathf.Clamp(v, 256, 65536);
        }

        // 设置页现在允许「自动判断」：按地址猜格式，猜不出就当 OpenAI 兼容。
        // 猜错也有救 —— 界面上的「请求格式」可以手动指定。
        private static string ResolveFmt(string fmt, string url)
        {
            string p = (fmt == null) ? "" : fmt.Trim().ToLower();
            if (p == "openai" || p == "anthropic" || p == "gemini") return p;
            string u = (url == null) ? "" : url.Trim().ToLower();
            if (u.Contains("anthropic")) return "anthropic";
            if (u.Contains("generativelanguage") || u.Contains(":generatecontent") || u.Contains("/v1beta/"))
                return "gemini";
            return "openai";
        }

        private string ProviderId()
        {
            string p = (cfgProvider == null || cfgProvider.Value == null) ? "" : cfgProvider.Value.Trim().ToLower();
            string u = (cfgUrl == null || cfgUrl.Value == null) ? "" : cfgUrl.Value;
            return ResolveFmt(p, u);
        }

        private string SubProviderId()
        {
            string p = (cfgSubProvider == null || cfgSubProvider.Value == null) ? "" : cfgSubProvider.Value.Trim().ToLower();
            string u = (cfgSubUrl == null || cfgSubUrl.Value == null) ? "" : cfgSubUrl.Value;
            return ResolveFmt(p, u);
        }

        // 三项都填了才算配好；否则静默退回主 API，记忆功能不能因为没配副 API 就瘫掉
        private bool SubReady()
        {
            return cfgSubOn != null && cfgSubOn.Value
                && cfgSubKey != null && !string.IsNullOrEmpty(cfgSubKey.Value)
                && cfgSubUrl != null && !string.IsNullOrEmpty(cfgSubUrl.Value.Trim())
                && cfgSubModel != null && !string.IsNullOrEmpty(cfgSubModel.Value.Trim());
        }

        private string SubStatusLine()
        {
            if (cfgSubOn == null || !cfgSubOn.Value) return "已关闭 · 杂活走主 API";
            if (!SubReady()) return "没配齐 · 杂活暂时走主 API";
            return cfgSubModel.Value.Trim() + " · 杂活走这条";
        }

        private static string GemUrl(string url, string model, string key)
        {
            string u = (url == null) ? "" : url.Trim();
            if (u.Length == 0) u = "https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent";
            if (u.IndexOf("{model}", StringComparison.OrdinalIgnoreCase) >= 0)
                u = u.Replace("{model}", (model == null || model.Length == 0) ? "gemini-2.0-flash" : model.Trim());
            if (u.IndexOf("key=", StringComparison.OrdinalIgnoreCase) < 0)
                u += (u.IndexOf('?') >= 0 ? "&" : "?") + "key=" + UnityWebRequest.EscapeURL(key);
            return u;
        }

        private static byte[] Utf8(string s)
        {
            // 用 char[] 重载：GetBytes(string) 会牵出 ReadOnlySpan 重载，编译期解析不了
            char[] chars = (s == null ? "" : s).ToCharArray();
            return Encoding.UTF8.GetBytes(chars, 0, chars.Length);
        }

        // 生成请求体（按 provider 分支）
        private JObject BuildBody(string sys, List<LlmTurn> turns, int maxTokens, float temp,
            string prov, string model)
        {
            JObject body = new JObject();
            if (string.IsNullOrEmpty(model)) model = "deepseek-chat";

            if (prov == "anthropic")
            {
                body["model"] = model;
                body["max_tokens"] = maxTokens;
                body["temperature"] = Mathf.Clamp(temp, 0f, 1f);
                if (!string.IsNullOrEmpty(sys)) body["system"] = sys;
                JArray msgs = new JArray();
                for (int i = 0; i < turns.Count; i++)
                {
                    JObject o = new JObject();
                    o["role"] = (turns[i].role == "assistant") ? "assistant" : "user";
                    // Anthropic 的 messages 不接受 system 角色，深度注入只能伪装成 user；
                    // 加一行标识，免得模型把背景资料当成对方说的话。
                    o["content"] = (turns[i].role == "system")
                        ? ("（背景资料，不是对方的新消息）\n" + turns[i].text)
                        : turns[i].text;
                    msgs.Add(o);
                }
                body["messages"] = msgs;
                return body;
            }

            if (prov == "gemini")
            {
                JArray contents = new JArray();
                for (int i = 0; i < turns.Count; i++)
                {
                    JObject o = new JObject();
                    o["role"] = (turns[i].role == "assistant") ? "model" : "user";
                    JArray parts = new JArray();
                    JObject p = new JObject();
                    p["text"] = (turns[i].role == "system")
                        ? ("（背景资料，不是对方的新消息）\n" + turns[i].text)
                        : turns[i].text;
                    parts.Add(p);
                    if (!string.IsNullOrEmpty(turns[i].imagePath))
                    {
                        string b64 = ImageToBase64(turns[i].imagePath);
                        if (b64.Length > 0)
                        {
                            JObject ip = new JObject();
                            JObject inline = new JObject();
                            inline["mime_type"] = ImageMime(turns[i].imagePath);
                            inline["data"] = b64;
                            ip["inline_data"] = inline;
                            parts.Add(ip);
                        }
                    }
                    o["parts"] = parts;
                    contents.Add(o);
                }
                body["contents"] = contents;
                if (!string.IsNullOrEmpty(sys))
                {
                    string effSys = sys;
                    if (cfgThinkMode != null && cfgThinkMode.Value >= 1 && ModelSupportsGeminiThinking(model))
                        effSys = effSys + "\n\n【思考语言铁律】你的全部内部思考过程（思维链 / 内心独白 / reasoning）必须**全程严格使用自然流畅的中文**，严禁使用英文思考或夹杂英文分析！";
                    JObject si = new JObject();
                    JArray sp = new JArray();
                    JObject st = new JObject();
                    st["text"] = effSys;
                    sp.Add(st);
                    si["parts"] = sp;
                    body["systemInstruction"] = si;
                }
                JObject gc = new JObject();
                gc["temperature"] = Mathf.Clamp(temp, 0f, 2f);
                gc["maxOutputTokens"] = maxTokens;
                int tbOver = llmThinkingBudgetOverride;
                llmThinkingBudgetOverride = -1;
                if (ModelSupportsGeminiThinking(model))
                {
                    // 只有「1 原生思考」才开 Gemini 原生 includeThoughts（Google 原生摘要器强行偏英文）；
                    // 「2 内置内心戏 CoT / 3 自定义 CoT」用 <内心>...</内心> 写在正常中文正文通道里，100% 纯中文且绝不丢！
                    bool wantNativeThink = (cfgThinkMode != null && cfgThinkMode.Value == 1);
                    if (tbOver >= 0 || wantNativeThink || maxTokens <= 8192)
                    {
                        JObject tc = new JObject();
                        if (wantNativeThink) tc["includeThoughts"] = true;
                        // 防止深度思考把 maxOutputTokens 全部吃光导致 MAX_TOKENS 空回：
                        // 小游戏显式限制思考预算（如 1024）；常规对话若总上限较紧也自动留足正文空间
                        if (tbOver >= 0) tc["thinkingBudget"] = tbOver;
                        else if (maxTokens <= 8192) tc["thinkingBudget"] = Mathf.Max(512, maxTokens / 2);
                        gc["thinkingConfig"] = tc;
                    }
                }
                body["generationConfig"] = gc;
                return body;
            }

            // openai 兼容
            body["model"] = model;
            JArray arr = new JArray();
            if (!string.IsNullOrEmpty(sys))
            {
                JObject so = new JObject();
                so["role"] = "system";
                so["content"] = sys;
                arr.Add(so);
            }
            for (int i = 0; i < turns.Count; i++)
            {
                JObject o = new JObject();
                // 允许 turns 里夹 system：这就是深度注入的位置，OpenAI 兼容接口认这个角色
                o["role"] = (turns[i].role == "assistant") ? "assistant"
                          : (turns[i].role == "system") ? "system" : "user";
                string b64o = string.IsNullOrEmpty(turns[i].imagePath) ? "" : ImageToBase64(turns[i].imagePath);
                if (b64o.Length > 0)
                {
                    JArray cs = new JArray();
                    JObject t1 = new JObject();
                    t1["type"] = "text";
                    t1["text"] = turns[i].text;
                    cs.Add(t1);
                    JObject t2 = new JObject();
                    t2["type"] = "image_url";
                    JObject uo = new JObject();
                    uo["url"] = "data:" + ImageMime(turns[i].imagePath) + ";base64," + b64o;
                    t2["image_url"] = uo;
                    cs.Add(t2);
                    o["content"] = cs;
                }
                else o["content"] = turns[i].text;
                arr.Add(o);
            }
            body["messages"] = arr;
            // Gemini 3 / 4 系不再接受 temperature（传了会报 400 或被忽略），
            // 它们固定用默认采样；2.5 及更早仍然可以调。
            if (ModelTakesSampling(model)) body["temperature"] = Mathf.Clamp(temp, 0f, 2f);
            body["max_tokens"] = maxTokens;
            return body;
        }

        // 本地图片 → base64。
        // 大图（相机原图 20MB 这种）先压：长边 1568、JPEG 80，通常能压到 200~400KB，
        // 视觉模型本来也会把图缩到这个量级，传原图只是更慢。
        private static string ImageToBase64(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "";
                FileInfo fi = new FileInfo(path);
                if (fi.Length <= 0) return "";

                byte[] raw = File.ReadAllBytes(path);
                // 小图原样发（省一次编解码）；大图压缩后再发
                if (raw.Length <= 900 * 1024) return Convert.ToBase64String(raw);

                byte[] packed = ShrinkJpeg(raw, 1568, 80);
                if (packed != null && packed.Length > 0 && packed.Length < raw.Length)
                    return Convert.ToBase64String(packed);
                // 压不动（比如已经是高压缩 jpg）就别硬塞，退回原图
                if (raw.Length <= 8 * 1024 * 1024) return Convert.ToBase64String(raw);
                return "";
            }
            catch { return ""; }
        }

        // 长边超过 maxSide 就先缩，再转 JPEG
        private static byte[] ShrinkJpeg(byte[] raw, int maxSide, int quality)
        {
            Texture2D src = null;
            Texture2D small = null;
            RenderTexture rt = null;
            RenderTexture prev = null;
            try
            {
                src = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!src.LoadImage(raw)) return null;

                int w = src.width, h = src.height;
                int longSide = Mathf.Max(w, h);
                if (longSide <= maxSide) return src.EncodeToJPG(quality);

                float k = maxSide / (float)longSide;
                int nw = Mathf.Max(1, Mathf.RoundToInt(w * k));
                int nh = Mathf.Max(1, Mathf.RoundToInt(h * k));

                rt = RenderTexture.GetTemporary(nw, nh, 0, RenderTextureFormat.ARGB32);
                Graphics.Blit(src, rt);
                prev = RenderTexture.active;
                RenderTexture.active = rt;
                small = new Texture2D(nw, nh, TextureFormat.RGBA32, false);
                small.ReadPixels(new Rect(0f, 0f, nw, nh), 0, 0);
                small.Apply(false);
                RenderTexture.active = prev;
                return small.EncodeToJPG(quality);
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning("[LLM] shrink image: " + e.Message);
                return null;
            }
            finally
            {
                if (prev != null) RenderTexture.active = prev;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                if (small != null) UnityEngine.Object.Destroy(small);
                if (src != null) UnityEngine.Object.Destroy(src);
            }
        }

        private static string ImageMime(string path)
        {
            string e = Path.GetExtension(path == null ? "" : path).ToLowerInvariant();
            if (e == ".png") return "image/png";
            if (e == ".webp") return "image/webp";
            return "image/jpeg";
        }

        // 某些模型不接受 temperature / top_p 这类采样参数
        private static bool ModelTakesSampling(string model)
        {
            if (string.IsNullOrEmpty(model)) return true;
            string m = model.ToLowerInvariant();
            if (m.Contains("gemini") && (m.Contains("-3") || m.Contains("-4"))) return false;
            return true;
        }

        // Gemini 2.5 / 3 / 4 或 thinking 变体支持 thinkingConfig.includeThoughts
        private static bool ModelSupportsGeminiThinking(string model)
        {
            if (string.IsNullOrEmpty(model)) return false;
            string m = model.ToLowerInvariant();
            return m.Contains("2.5") || m.Contains("-3") || m.Contains("-4") || m.Contains("thinking");
        }

        private static string StripThoughtTags(string text, StringBuilder thoughtSb)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string[] tags = new string[] { "内心", "inner", "think", "thinking", "thought", "electric" };
            string cur = text;
            for (int t = 0; t < tags.Length; t++)
            {
                string openTag = "<" + tags[t] + ">";
                string closeTag = "</" + tags[t] + ">";
                int guard = 0;
                while (guard++ < 12)
                {
                    int s = cur.IndexOf(openTag, StringComparison.OrdinalIgnoreCase);
                    if (s < 0) break;
                    int e = cur.IndexOf(closeTag, s + openTag.Length, StringComparison.OrdinalIgnoreCase);
                    if (e < 0)
                    {
                        // 未闭合标签（例如被截断）：把剩余部分收入思考区，避免泄漏到气泡
                        string tail = cur.Substring(s + openTag.Length).Trim();
                        if (tail.Length > 0)
                        {
                            if (thoughtSb.Length > 0) thoughtSb.Append("\n\n");
                            thoughtSb.Append(tail);
                        }
                        cur = cur.Substring(0, s);
                        break;
                    }
                    string inner = cur.Substring(s + openTag.Length, e - (s + openTag.Length)).Trim();
                    if (inner.Length > 0)
                    {
                        if (thoughtSb.Length > 0) thoughtSb.Append("\n\n");
                        thoughtSb.Append(inner);
                    }
                    cur = cur.Substring(0, s) + cur.Substring(e + closeTag.Length);
                }
            }
            return cur.Trim();
        }

        private static string ParseReply(string prov, string json, out string thought)
        {
            thought = "";
            StringBuilder thSb = new StringBuilder();
            JObject res = JObject.Parse(json);
            string body = "";
            if (prov == "anthropic")
            {
                JArray ca = res["content"] as JArray;
                if (ca != null && ca.Count > 0)
                {
                    StringBuilder sb = new StringBuilder();
                    for (int i = 0; i < ca.Count; i++)
                    {
                        string tp = (string)ca[i]["type"];
                        if (tp == "thinking")
                        {
                            string th = (string)ca[i]["thinking"];
                            if (!string.IsNullOrEmpty(th))
                            {
                                if (thSb.Length > 0) thSb.Append("\n\n");
                                thSb.Append(th.Trim());
                            }
                        }
                        else
                        {
                            string t = (string)ca[i]["text"];
                            if (!string.IsNullOrEmpty(t)) sb.Append(t);
                        }
                    }
                    body = sb.ToString();
                }
            }
            else if (prov == "gemini")
            {
                JToken pj = res["candidates"] != null ? res["candidates"][0]["content"]["parts"] : null;
                JArray parts = pj as JArray;
                if (parts != null)
                {
                    StringBuilder sb = new StringBuilder();
                    for (int i = 0; i < parts.Count; i++)
                    {
                        bool isTh = parts[i]["thought"] != null && parts[i]["thought"].Type == JTokenType.Boolean && (bool)parts[i]["thought"];
                        string t = (string)parts[i]["text"];
                        if (string.IsNullOrEmpty(t)) continue;
                        if (isTh)
                        {
                            if (thSb.Length > 0) thSb.Append("\n\n");
                            thSb.Append(t.Trim());
                        }
                        else sb.Append(t);
                    }
                    body = sb.ToString();
                }
            }
            else
            {
                JToken msg = res["choices"] != null && res["choices"][0] != null ? res["choices"][0]["message"] : null;
                if (msg != null)
                {
                    string rc = (string)msg["reasoning_content"];
                    if (string.IsNullOrEmpty(rc)) rc = (string)msg["reasoning"];
                    if (!string.IsNullOrEmpty(rc)) thSb.Append(rc.Trim());
                    body = (string)msg["content"] ?? "";
                }
            }

            StringBuilder tagThSb = new StringBuilder();
            body = StripThoughtTags(body, tagThSb);
            if (tagThSb.Length > 0)
            {
                // 模型在正文里写了 <think>...</think>：只展示干净的 <think> 内心戏，绝不混入原生草稿！
                thought = tagThSb.ToString().Trim();
            }
            else
            {
                string rawNat = thSb.ToString().Trim();
                // 如果模型把 <think>...</think> 写进了原生 thought 里，只抽 <think> 里面的干净内容！
                StringBuilder innerNat = new StringBuilder();
                StripThoughtTags(rawNat, innerNat);
                thought = (innerNat.Length > 0 ? innerNat.ToString() : rawNat).Trim();
            }
            return body;
        }

        private static string ParseError(string body)
        {
            if (string.IsNullOrEmpty(body)) return "";
            try
            {
                JObject o = JObject.Parse(body);
                if (o["error"] != null)
                {
                    string m = (string)o["error"]["message"];
                    if (string.IsNullOrEmpty(m)) m = o["error"].ToString();
                    return m.Length > 80 ? m.Substring(0, 80) : m;
                }
            }
            catch { }
            return body.Length > 80 ? body.Substring(0, 80) : body;
        }

        // 主 API：聊天、模型列表、连接测试走这条
        private IEnumerator LlmCall(string sys, List<LlmTurn> turns, int maxTokens, float temp,
            Action<string> ok, Action<string> fail)
        {
            yield return LlmCallEx(false, sys, turns, maxTokens, temp, ok, fail);
        }

        // 副 API：记忆抽取 / 概括 / 群聊生成走这条。没配齐就自动退回主 API。
        private IEnumerator LlmCallSub(string sys, List<LlmTurn> turns, int maxTokens, float temp,
            Action<string> ok, Action<string> fail)
        {
            yield return LlmCallEx(true, sys, turns, maxTokens, temp, ok, fail);
        }

        // 统一调用：成功走 ok，失败走 fail（错误串已截断，不含 Key）
        private IEnumerator LlmCallEx(bool wantSub, string sys, List<LlmTurn> turns,
            int maxTokens, float temp, Action<string> ok, Action<string> fail)
        {
            bool useSub = wantSub && SubReady();
            string module = useSub ? "副 API" : "API";

            // 所有 AI 调用都从这里走：包一层 fail，报错自动进「诊断与报错」页，
            // 不用在聊天 / 记忆 / 设置页各写一遍，也不会漏掉静默失败的后台调用。
            Action<string> rawFail = fail;
            fail = delegate (string e) { DiagErr(module, e); if (rawFail != null) rawFail(e); };

            string key, url, model, prov;
            if (useSub)
            {
                key = cfgSubKey.Value.Trim();
                url = cfgSubUrl.Value.Trim();
                model = cfgSubModel.Value.Trim();
                prov = SubProviderId();
            }
            else
            {
                key = (cfgKey == null || cfgKey.Value == null) ? "" : cfgKey.Value.Trim();
                url = (cfgUrl == null || cfgUrl.Value == null || cfgUrl.Value.Trim().Length == 0)
                    ? "https://api.deepseek.com/v1/chat/completions" : cfgUrl.Value.Trim();
                model = (cfgModel == null || cfgModel.Value == null) ? "" : cfgModel.Value.Trim();
                prov = ProviderId();
            }
            if (key.Length == 0)
            {
                if (fail != null) fail("还没填 Key：设置 → AI 对话");
                yield break;
            }
            if (prov == "gemini") url = GemUrl(url, model, key);

            byte[] raw;
            try
            {
                JObject body = BuildBody(sys, turns, maxTokens, temp, prov, model);
                raw = Utf8(body.ToString());
            }
            catch (Exception e)
            {
                if (fail != null) fail("组装请求失败 · " + e.Message);
                yield break;
            }

            UnityWebRequest req;
            try { req = new UnityWebRequest(url, "POST"); }
            catch (Exception e) { if (fail != null) fail("地址不对 · " + e.Message); yield break; }

            req.uploadHandler = new UploadHandlerRaw(raw);
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("Content-Type", "application/json");
            if (prov == "anthropic")
            {
                req.SetRequestHeader("x-api-key", key);
                req.SetRequestHeader("anthropic-version", "2023-06-01");
            }
            else if (prov == "gemini")
            {
                // key 已经在 query 里
            }
            else req.SetRequestHeader("Authorization", "Bearer " + key);
            req.timeout = 600;

            yield return req.SendWebRequest();

            string reply = "";
            string thought = "";
            string err = null;
            string respText = (req.downloadHandler == null) ? "" : req.downloadHandler.text;
            try
            {
                if (req.isNetworkError || req.isHttpError)
                {
                    string detail = ParseError(respText);
                    if (string.IsNullOrEmpty(detail)) detail = req.error ?? "网络连接失败或超时";
                    err = (req.responseCode > 0 ? ("HTTP " + req.responseCode + " · ") : "网络异常 · ") + detail;
                }
                else reply = ParseReply(prov, respText, out thought);
            }
            catch (Exception e) { err = e.GetType().Name + ": " + e.Message; }
            try { req.Dispose(); } catch { }

            if (!useSub) lastLlmThought = thought ?? "";

            if (err != null) { if (fail != null) fail(err); yield break; }
            if (string.IsNullOrEmpty(reply))
            {
                // 空回复最常见的原因是 token 全被推理过程吃掉（DeepSeek-R1 / v4 这类），
                // 或者碰到内容过滤。把真实原因说出来，别只丢一句"没有返回内容"。
                string hint = "";
                try
                {
                    JObject r = JObject.Parse(respText);
                    JToken ch = r["choices"];
                    string fr = (ch != null && ch[0] != null) ? (string)ch[0]["finish_reason"] : null;
                    JToken cands = r["candidates"];
                    string gfr = (cands != null && cands[0] != null) ? (string)cands[0]["finishReason"] : null;
                    string blockR = (r["promptFeedback"] != null) ? (string)r["promptFeedback"]["blockReason"] : null;

                    if (fr == "length" || gfr == "MAX_TOKENS")
                        hint = "：到达 token 上限，把「最大 token」调大";
                    else if (fr == "content_filter" || gfr == "SAFETY" || gfr == "PROHIBITED_CONTENT" || gfr == "BLOCKLIST")
                        hint = "：被内容过滤拦了(" + (gfr ?? fr) + ")";
                    else if (!string.IsNullOrEmpty(blockR))
                        hint = "：被安全设置拦了(" + blockR + ")";
                    else if (gfr == "RECITATION")
                        hint = "：触发复述拦截(RECITATION)";
                    else if (!string.IsNullOrEmpty(gfr))
                        hint = "：finishReason=" + gfr;
                    else if (!string.IsNullOrEmpty(fr))
                        hint = "：finish_reason=" + fr;
                }
                catch { }
                Logger.LogWarning("[LLM] empty reply · prov=" + prov + " hint=" + hint
                    + " raw=" + (respText != null && respText.Length > 260 ? respText.Substring(0, 260) : (respText ?? "")));
                if (fail != null) fail("模型没有返回内容" + hint);
                yield break;
            }
            if (ok != null) ok(reply.Trim());
        }

        // ================= 模型列表 =================
        // 三家的 /models 位置不一样，而且都跟 chat 端点不是同一个路径：
        //   openai 兼容：把 /chat/completions 换成 /models（DeepSeek、OpenRouter、各种中转都是）
        //   anthropic  ：/v1/models（要 x-api-key + anthropic-version，返回 data[].id）
        //   gemini     ：/v1beta/models?key=（返回 models[].name，带 models/ 前缀，要挑 generateContent）
        private static string ModelsUrlOf(string prov, string chatUrl)
        {
            string u = (chatUrl == null) ? "" : chatUrl.Trim();
            if (prov == "anthropic")
            {
                int i = u.IndexOf("/messages", StringComparison.OrdinalIgnoreCase);
                if (i > 8) return u.Substring(0, i) + "/models";
                if (u.Length > 8) return u.TrimEnd('/') + "/models";
                return "https://api.anthropic.com/v1/models";
            }
            if (prov == "gemini")
            {
                string b = "https://generativelanguage.googleapis.com/v1beta";
                if (u.Length > 8)
                {
                    int i = u.IndexOf("/models", StringComparison.OrdinalIgnoreCase);
                    b = (i > 8) ? u.Substring(0, i) : u.TrimEnd('/');
                }
                return b + "/models";
            }
            if (u.Length == 0) return "https://api.deepseek.com/v1/models";
            int k = u.IndexOf("/chat/completions", StringComparison.OrdinalIgnoreCase);
            if (k > 8) return u.Substring(0, k) + "/models";
            int q = u.IndexOf('?');
            if (q > 0) u = u.Substring(0, q);
            u = u.TrimEnd('/');
            if (u.EndsWith("/models", StringComparison.OrdinalIgnoreCase)) return u;
            if (u.EndsWith("/chat", StringComparison.OrdinalIgnoreCase))
            {
                int s = u.LastIndexOf('/');
                if (s > 8) u = u.Substring(0, s);
            }
            return u + "/models";
        }

        // 拉模型列表：成功回调一串模型 id（已排序去重），失败回调错误串
        private IEnumerator LlmFetchModels(string key, string url, string prov,
            Action<List<string>> ok, Action<string> fail)
        {
            Action<string> rawFailM = fail;
            fail = delegate (string e) { DiagErr("API", "读取模型列表 · " + e); if (rawFailM != null) rawFailM(e); };

            if (string.IsNullOrEmpty(key))
            {
                if (fail != null) fail("先填 Key");
                yield break;
            }
            string murl = ModelsUrlOf(prov, url);
            if (prov == "gemini")
                murl += (murl.IndexOf('?') >= 0 ? "&" : "?") + "key=" + UnityWebRequest.EscapeURL(key);

            UnityWebRequest req;
            try { req = UnityWebRequest.Get(murl); }
            catch (Exception e) { if (fail != null) fail("地址不对 · " + e.Message); yield break; }

            if (prov == "anthropic")
            {
                req.SetRequestHeader("x-api-key", key);
                req.SetRequestHeader("anthropic-version", "2023-06-01");
            }
            else if (prov != "gemini") req.SetRequestHeader("Authorization", "Bearer " + key);
            req.timeout = 30;

            yield return req.SendWebRequest();

            string body = (req.downloadHandler == null) ? "" : req.downloadHandler.text;
            bool bad = req.isNetworkError || req.isHttpError;
            int code = (int)req.responseCode;
            try { req.Dispose(); } catch { }
            if (bad) { if (fail != null) fail("HTTP " + code + " · " + ParseError(body)); yield break; }

            List<string> list = new List<string>();
            try
            {
                JObject res = JObject.Parse(body);
                JArray arr = null;
                if (res["data"] is JArray) arr = (JArray)res["data"];          // openai / anthropic
                else if (res["models"] is JArray) arr = (JArray)res["models"];  // gemini
                if (arr != null)
                {
                    for (int i = 0; i < arr.Count; i++)
                    {
                        JToken it = arr[i];
                        string id = (it["id"] == null) ? (string)it["name"] : (string)it["id"];
                        if (string.IsNullOrEmpty(id)) continue;
                        if (id.StartsWith("models/")) id = id.Substring(7);
                        if (prov == "gemini")
                        {
                            JArray meth = it["supportedGenerationMethods"] as JArray;
                            if (meth != null)
                            {
                                bool can = false;
                                for (int m = 0; m < meth.Count; m++)
                                    if ((string)meth[m] == "generateContent") { can = true; break; }
                                if (!can) continue;   // 只要会说话的，embedding 之类不要
                            }
                        }
                        list.Add(id);
                    }
                }
            }
            catch (Exception e)
            {
                if (fail != null) fail("返回解析失败 · " + e.Message);
                yield break;
            }

            list.Sort(StringComparer.OrdinalIgnoreCase);
            List<string> uniq = new List<string>();
            for (int i = 0; i < list.Count; i++)
                if (uniq.Count == 0 || !string.Equals(uniq[uniq.Count - 1], list[i], StringComparison.OrdinalIgnoreCase))
                    uniq.Add(list[i]);

            if (uniq.Count == 0) { if (fail != null) fail("接口没返回模型列表"); yield break; }
            if (ok != null) ok(uniq);
        }
    }
}
