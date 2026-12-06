using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx.Configuration;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace ParaAIChat
{
    // 角色语音条（火山引擎方舟 Seed Audio 1.5）：
    // - 支持每角色绑定本地参考音色（.mp3 / .wav / .ogg），转 Data URI Base64 直传，无需图床
    // - 自动把市民当前游戏内实时活动（跑步/打电脑/做饭/洗澡/上班等）与情绪编排成广播剧级环境音效提示词
    // - 兼容火山方舟异步任务接口（POST /contents/generations/tasks + GET 轮询）与同步中转接口
    // - 零改动 ChatMsg 存档结构体：语音条以 [[VOICE|文件名|秒数|转文字]] 编码存储
    public partial class AiChatPlugin
    {
        private ConfigEntry<bool> cfgVoiceOn;
        private ConfigEntry<int> cfgVoiceProvider; // 0=火山 Seed Audio 1.5 / 1=MiniMax T2A v2 / 2=OpenAI 兼容 TTS / 3=Fish Audio
        private ConfigEntry<string> cfgVoiceBaseUrl;
        private ConfigEntry<string> cfgVoiceApiKey;
        private ConfigEntry<string> cfgVoiceModel;
        private ConfigEntry<string> cfgVoiceFormat;
        private bool voiceCfgBound = false;

        private int voiceFrom = 2;
        private int voiceTab = 0; // 0=声纹电台（日常使用） / 1=语音接口配置
        private Vector2 voiceScroll = Vector2.zero;
        private int voiceLastTestSec = 0;
        private int voiceEditProv = 0;
        private string voiceEditBase = "";
        private string voiceEditKey = "";
        private string voiceEditModel = "";
        private string voiceEditFmt = "mp3";
        private bool voiceShowKey = false;
        private string voiceStatusMsg = "";
        private bool voiceTesting = false;
        private string voiceLastTestPath = "";
        private AssetCharacter voiceEditChar = null;

        private static readonly string[] VoiceProvNames = new string[]
        {
            "火山 Seed Audio 1.5（广播剧音效）",
            "火山 TTS（豆包标准语音）",
            "MiniMax 语音（T2A v2）",
            "OpenAI 兼容 TTS（中转/本地）",
            "Fish Audio（音色克隆）"
        };
        private static readonly string[] VoiceProvShort = new string[] { "火山 1.5", "火山 TTS", "MiniMax", "OpenAI兼容", "Fish" };
        private static readonly string[] VoiceProvDefUrls = new string[]
        {
            "https://ark.cn-beijing.volces.com/api/v3",
            "https://openspeech.bytedance.com/api/v1/tts",
            "https://api.minimaxi.com/v1/t2a_v2",
            "https://api.openai.com/v1/audio/speech",
            "https://api.fish.audio/v1/tts"
        };
        private static readonly string[] VoiceProvDefModels = new string[]
        {
            "doubao-seed-audio-1-5-261128",
            "volcano_tts",
            "speech-02-hd",
            "tts-1",
            "s1"
        };

        private class VoicePreset
        {
            public string id = "";
            public string name = "";
            public int provider = 0;
            public string baseUrl = "";
            public string apiKey = "";
            public string model = "";
            public string format = "mp3";
        }
        private readonly List<VoicePreset> voicePresets = new List<VoicePreset>();
        private bool voicePresetsLoaded = false;
        private string voicePresetNameBuf = "";
        private bool voiceProvDropOpen = false;
        private bool voiceCharPresetDropOpen = false;

        private class VoiceCharCfg
        {
            public string refFile = "";
            public string timbre = "";   // 火山 1.5 无参考音频时的纯文字声线描述
            public string voiceId = "";  // 火山 TTS voice_type / MiniMax voice_id / OpenAI voice / Fish reference_id
            public string presetId = ""; // 空=跟随全局默认接口；非空=为该市民独立指定某个语音接口预设
            public int freq = 1;         // 0=关 / 1=偶尔 / 2=爱发
        }
        private readonly Dictionary<string, VoiceCharCfg> voiceCharMap = new Dictionary<string, VoiceCharCfg>();
        private bool voiceRefsLoaded = false;

        private AudioSource voiceSrc = null;
        private AudioClip voiceClip = null;
        private string voicePlayingFile = "";
        private float voiceDuckFactor = 1f;
        private readonly HashSet<int> voiceExpandedIdx = new HashSet<int>();
        private readonly HashSet<int> voiceGroupExpandedIdx = new HashSet<int>();
        private Texture2D[] voiceWaveTex = null;
        private Texture2D voiceRingTex = null;
        private Texture2D voicePlayTex = null;
        private Texture2D voiceStopTex = null;
        private readonly List<string> voiceFetchedModels = new List<string>();
        private bool voiceFetchingModels = false;

        // 2× 超采样 SDF 空心同心圆环 + 光学居中播放三角 / 停止方块（告别 WxAvatarCircle 四角遮罩切环与字体 ▶ 偏心！）
        private void VoiceEnsureUiIcons()
        {
            if (voiceRingTex == null)
            {
                const int RS = 96;
                voiceRingTex = new Texture2D(RS, RS, TextureFormat.ARGB32, false);
                voiceRingTex.wrapMode = TextureWrapMode.Clamp;
                voiceRingTex.filterMode = FilterMode.Bilinear;
                Color32[] px = new Color32[RS * RS];
                float c = RS * 0.5f;
                float rMid = 44.5f, halfW = 2.2f;
                for (int y = 0; y < RS; y++)
                    for (int x = 0; x < RS; x++)
                    {
                        float d = Mathf.Sqrt((x + 0.5f - c) * (x + 0.5f - c) + (y + 0.5f - c) * (y + 0.5f - c));
                        float a = Mathf.Clamp01(0.5f - (Mathf.Abs(d - rMid) - halfW));
                        px[y * RS + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
                    }
                voiceRingTex.SetPixels32(px);
                voiceRingTex.Apply();
            }
            if (voicePlayTex == null)
            {
                const int PS = 36;
                voicePlayTex = new Texture2D(PS, PS, TextureFormat.ARGB32, false);
                voicePlayTex.wrapMode = TextureWrapMode.Clamp;
                voicePlayTex.filterMode = FilterMode.Bilinear;
                Color32[] px = new Color32[PS * PS];
                // 经典视觉居中播放三角（重心向右微移 +1.5px 抵消三角形左重右轻的视觉偏差）
                Vector2 p0 = new Vector2(12.5f, 9.0f);
                Vector2 p1 = new Vector2(12.5f, 27.0f);
                Vector2 p2 = new Vector2(27.5f, 18.0f);
                for (int y = 0; y < PS; y++)
                    for (int x = 0; x < PS; x++)
                    {
                        Vector2 p = new Vector2(x + 0.5f, y + 0.5f);
                        float d0 = VoiceSignedEdge(p, p0, p1);
                        float d1 = VoiceSignedEdge(p, p1, p2);
                        float d2 = VoiceSignedEdge(p, p2, p0);
                        float sd = Mathf.Max(d0, Mathf.Max(d1, d2));
                        float a = Mathf.Clamp01(0.5f - sd);
                        px[y * PS + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
                    }
                voicePlayTex.SetPixels32(px);
                voicePlayTex.Apply();
            }
            if (voiceStopTex == null)
            {
                const int SS = 36;
                voiceStopTex = new Texture2D(SS, SS, TextureFormat.ARGB32, false);
                voiceStopTex.wrapMode = TextureWrapMode.Clamp;
                voiceStopTex.filterMode = FilterMode.Bilinear;
                Color32[] px = new Color32[SS * SS];
                for (int y = 0; y < SS; y++)
                    for (int x = 0; x < SS; x++)
                    {
                        float dx = Mathf.Abs((x + 0.5f) - 18f) - 6.0f;
                        float dy = Mathf.Abs((y + 0.5f) - 18f) - 6.0f;
                        float sd = Mathf.Sqrt(Mathf.Max(dx, 0f) * Mathf.Max(dx, 0f) + Mathf.Max(dy, 0f) * Mathf.Max(dy, 0f)) + Mathf.Min(Mathf.Max(dx, dy), 0f) - 1.8f;
                        float a = Mathf.Clamp01(0.5f - sd);
                        px[y * SS + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
                    }
                voiceStopTex.SetPixels32(px);
                voiceStopTex.Apply();
            }
        }

        private static float VoiceSignedEdge(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 e = b - a;
            float len = e.magnitude;
            if (len < 1e-4f) return 10f;
            // 内部为负、外部为正
            return -((p.x - a.x) * e.y - (p.y - a.y) * e.x) / len;
        }

        // 2× 超采样 SDF 绘制真·微信语音声波图标（小圆点 + 由小变大的两道同心圆弧，3 帧动画）
        private void VoiceEnsureWaveIcons()
        {
            if (voiceWaveTex != null && voiceWaveTex.Length == 3 && voiceWaveTex[2] != null) return;
            voiceWaveTex = new Texture2D[3];
            const int S = 36;
            float ox = 7.5f, oy = 18f; // 圆心靠左居中，向右展开同心弧
            for (int f = 0; f < 3; f++)
            {
                Texture2D tex = new Texture2D(S, S, TextureFormat.ARGB32, false);
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.filterMode = FilterMode.Bilinear;
                Color32[] px = new Color32[S * S];
                for (int y = 0; y < S; y++)
                {
                    for (int x = 0; x < S; x++)
                    {
                        float dx = (x + 0.5f) - ox;
                        float dy = (y + 0.5f) - oy;
                        float dist = Mathf.Sqrt(dx * dx + dy * dy);
                        float ang = Mathf.Atan2(Mathf.Abs(dy), dx); // 0 = 正右方
                        float a = 0f;

                        // 第 1 帧：最内侧实心小扇点（r <= 3.6, ±46°）
                        if (dx >= -0.6f && ang <= 0.80f)
                        {
                            float dDot = dist - 3.6f;
                            a = Mathf.Max(a, Mathf.Clamp01(0.5f - dDot));
                        }
                        // 第 2 帧：中号圆弧（r = 10.0, 线宽 2.5, ±42°）
                        if (f >= 1 && dx > 0f && ang <= 0.74f)
                        {
                            float dArc1 = Mathf.Abs(dist - 10.0f) - 1.35f;
                            float dAng = (ang - 0.74f) * 10.0f;
                            float d = Mathf.Max(dArc1, dAng);
                            a = Mathf.Max(a, Mathf.Clamp01(0.5f - d));
                        }
                        // 第 3 帧：大号圆弧（r = 17.5, 线宽 2.6, ±40°）
                        if (f >= 2 && dx > 0f && ang <= 0.70f)
                        {
                            float dArc2 = Mathf.Abs(dist - 17.5f) - 1.40f;
                            float dAng = (ang - 0.70f) * 17.5f;
                            float d = Mathf.Max(dArc2, dAng);
                            a = Mathf.Max(a, Mathf.Clamp01(0.5f - d));
                        }
                        byte ab = (byte)Mathf.Clamp(Mathf.RoundToInt(a * 255f), 0, 255);
                        px[y * S + x] = new Color32(255, 255, 255, ab);
                    }
                }
                tex.SetPixels32(px);
                tex.Apply();
                voiceWaveTex[f] = tex;
            }
        }

        private void DrawWeChatVoiceWave(Rect r, bool playing, Color tint)
        {
            VoiceEnsureWaveIcons();
            int frame = playing ? (((int)(Time.realtimeSinceStartup * 3.6f)) % 3) : 2;
            Color prev = GUI.color;
            GUI.color = tint;
            GUI.DrawTexture(r, voiceWaveTex[frame], ScaleMode.ScaleToFit);
            GUI.color = prev;
        }

        private static string[] VoicePresetModelsOf(int prov)
        {
            if (prov == 0) return new string[] { "doubao-seed-audio-1-5-261128" };
            if (prov == 1) return new string[] { "volcano_tts", "volcano_icl" };
            if (prov == 2) return new string[] { "speech-02-hd", "speech-02-turbo", "speech-2.6-hd" };
            if (prov == 3) return new string[] { "tts-1", "tts-1-hd", "gpt-4o-mini-tts" };
            return new string[] { "s1", "speech-1.6", "speech-1.5" };
        }

        private IEnumerator VoiceFetchModelsCo()
        {
            voiceFetchingModels = true;
            voiceFetchedModels.Clear();
            voiceStatusMsg = "正在拉取模型列表…";
            string rawBase = (voiceEditBase ?? "").Trim().TrimEnd('/');
            string key = (voiceEditKey ?? "").Trim();
            if (string.IsNullOrEmpty(rawBase) || string.IsNullOrEmpty(key))
            {
                voiceFetchingModels = false;
                voiceStatusMsg = "请先填写 API 地址与 Key 再拉取模型";
                yield break;
            }

            // 自动把 /audio/speech、/contents/generations、/t2a_v2 等后缀归一化到 /models
            string mUrl = rawBase;
            string[] strip = new string[] { "/contents/generations/tasks", "/contents/generations", "/audio/speech", "/t2a_v2", "/tts" };
            for (int i = 0; i < strip.Length; i++)
            {
                if (mUrl.EndsWith(strip[i], StringComparison.OrdinalIgnoreCase))
                {
                    mUrl = mUrl.Substring(0, mUrl.Length - strip[i].Length);
                    break;
                }
            }
            mUrl = mUrl.TrimEnd('/') + "/models";

            UnityWebRequest req = UnityWebRequest.Get(mUrl);
            req.SetRequestHeader("Authorization", "Bearer " + key);
            req.timeout = 18;
            yield return req.SendWebRequest();
            string resp = (req.downloadHandler != null) ? (req.downloadHandler.text ?? "") : "";
            bool err = req.isNetworkError || req.isHttpError;
            long code = req.responseCode;
            try { req.Dispose(); } catch { }
            voiceFetchingModels = false;

            if (err)
            {
                voiceStatusMsg = "该通道暂不支持在线拉取（HTTP " + code + "），已保留下方常用预设模型可直接点选";
                yield break;
            }
            try
            {
                JObject jo = JObject.Parse(resp);
                JArray arr = (jo["data"] as JArray) ?? (jo["models"] as JArray);
                if (arr != null)
                {
                    List<string> audioFirst = new List<string>();
                    List<string> others = new List<string>();
                    for (int i = 0; i < arr.Count; i++)
                    {
                        JObject item = arr[i] as JObject;
                        string id = (item != null && item["id"] != null) ? (string)item["id"] : "";
                        if (string.IsNullOrEmpty(id)) continue;
                        string low = id.ToLowerInvariant();
                        if (low.Contains("audio") || low.Contains("tts") || low.Contains("speech") || low.Contains("voice") || low.Contains("cosy") || low.Contains("fish"))
                            audioFirst.Add(id);
                        else
                            others.Add(id);
                    }
                    if (audioFirst.Count > 0)
                    {
                        for (int i = 0; i < Mathf.Min(audioFirst.Count, 10); i++) voiceFetchedModels.Add(audioFirst[i]);
                    }
                    else
                    {
                        for (int i = 0; i < Mathf.Min(others.Count, 8); i++) voiceFetchedModels.Add(others[i]);
                    }
                }
                voiceStatusMsg = voiceFetchedModels.Count > 0
                    ? ("已拉取 " + voiceFetchedModels.Count + " 个可用模型，点击下方标签即可选用 ✓")
                    : "接口返回为空，请直接点选下方预设模型";
            }
            catch
            {
                voiceStatusMsg = "模型列表格式非标准，请直接点选下方预设模型";
            }
        }

        private const string VOICE_PREFIX = "[[VOICE|";
        private const string VOICE_SUFFIX = "]]";

        private void VoiceEnsureConfig()
        {
            if (voiceCfgBound) return;
            voiceCfgBound = true;
            cfgVoiceOn = Config.Bind("Voice", "Enabled", false, "开启角色语音条");
            cfgVoiceProvider = Config.Bind("Voice", "Provider", 0, "语音通道：0=火山Seed Audio 1.5 / 1=MiniMax / 2=OpenAI兼容 / 3=Fish Audio");
            cfgVoiceBaseUrl = Config.Bind("Voice", "BaseUrl", VoiceProvDefUrls[0], "语音 API 地址");
            cfgVoiceApiKey = Config.Bind("Voice", "ApiKey", "", "语音 API Key");
            cfgVoiceModel = Config.Bind("Voice", "Model", VoiceProvDefModels[0], "语音模型 ID");
            cfgVoiceFormat = Config.Bind("Voice", "Format", "mp3", "语音输出格式（mp3 / wav）");
        }

        private int VoiceProvider()
        {
            VoiceEnsureConfig();
            return Mathf.Clamp(cfgVoiceProvider != null ? cfgVoiceProvider.Value : 0, 0, VoiceProvShort.Length - 1);
        }

        private string VoicePresetsPath()
        {
            return Path.Combine(DataRoot, "voice_presets.json");
        }

        private void VoiceLoadPresets()
        {
            if (voicePresetsLoaded) return;
            voicePresetsLoaded = true;
            voicePresets.Clear();
            try
            {
                string p = VoicePresetsPath();
                if (!File.Exists(p)) return;
                JArray arr = JArray.Parse(File.ReadAllText(p, Encoding.UTF8));
                for (int i = 0; i < arr.Count; i++)
                {
                    JObject jo = arr[i] as JObject;
                    if (jo == null) continue;
                    VoicePreset vp = new VoicePreset();
                    vp.id = jo["id"] != null ? (string)jo["id"] : Guid.NewGuid().ToString("N").Substring(0, 8);
                    vp.name = jo["name"] != null ? (string)jo["name"] : "语音预设";
                    vp.provider = jo["provider"] != null ? Mathf.Clamp((int)jo["provider"], 0, VoiceProvShort.Length - 1) : 0;
                    vp.baseUrl = jo["baseUrl"] != null ? (string)jo["baseUrl"] : VoiceProvDefUrls[vp.provider];
                    vp.apiKey = jo["apiKey"] != null ? (string)jo["apiKey"] : "";
                    vp.model = jo["model"] != null ? (string)jo["model"] : VoiceProvDefModels[vp.provider];
                    vp.format = jo["format"] != null ? (string)jo["format"] : "mp3";
                    voicePresets.Add(vp);
                }
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] load voice_presets: " + e.Message); }
        }

        private void VoiceSavePresets()
        {
            try
            {
                JArray arr = new JArray();
                for (int i = 0; i < voicePresets.Count; i++)
                {
                    VoicePreset vp = voicePresets[i];
                    JObject jo = new JObject();
                    jo["id"] = vp.id;
                    jo["name"] = vp.name;
                    jo["provider"] = vp.provider;
                    jo["baseUrl"] = vp.baseUrl ?? "";
                    jo["apiKey"] = vp.apiKey ?? "";
                    jo["model"] = vp.model ?? "";
                    jo["format"] = vp.format ?? "mp3";
                    arr.Add(jo);
                }
                File.WriteAllText(VoicePresetsPath(), arr.ToString(), Encoding.UTF8);
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] save voice_presets: " + e.Message); }
        }

        private VoicePreset VoiceResolveConfigFor(AssetCharacter c)
        {
            VoiceEnsureConfig();
            VoiceLoadPresets();
            VoiceCharCfg vc = (c != null) ? VoiceCfgOf(c) : null;
            if (vc != null && !string.IsNullOrEmpty(vc.presetId))
            {
                for (int i = 0; i < voicePresets.Count; i++)
                    if (voicePresets[i].id == vc.presetId) return voicePresets[i];
            }
            VoicePreset def = new VoicePreset();
            def.provider = VoiceProvider();
            def.baseUrl = (cfgVoiceBaseUrl.Value ?? VoiceProvDefUrls[def.provider]).Trim();
            def.apiKey = (cfgVoiceApiKey.Value ?? "").Trim();
            def.model = (cfgVoiceModel.Value ?? VoiceProvDefModels[def.provider]).Trim();
            def.format = (cfgVoiceFormat.Value ?? "mp3").Trim().ToLowerInvariant();
            if (def.format != "wav") def.format = "mp3";
            return def;
        }

        private static string VoiceDisplayFileName(string fn)
        {
            if (string.IsNullOrEmpty(fn)) return "";
            // 去掉前导 GUID 前缀（如 c8283548358481262695_test_0214.mp3 -> test_0214.mp3）
            int us = fn.IndexOf('_');
            if (us > 10 && us < fn.Length - 1) fn = fn.Substring(us + 1);
            if (fn.Length > 20) fn = fn.Substring(0, 19) + "…";
            return fn;
        }

        private bool VoiceReady()
        {
            VoiceEnsureConfig();
            return cfgVoiceOn != null && cfgVoiceOn.Value
                && cfgVoiceApiKey != null && !string.IsNullOrEmpty((cfgVoiceApiKey.Value ?? "").Trim());
        }

        private string VoiceRefDir()
        {
            string d = Path.Combine(DataRoot, "voices");
            if (!Directory.Exists(d)) Directory.CreateDirectory(d);
            return d;
        }

        private string VoiceMsgDir()
        {
            string d = Path.Combine(DataRoot, "voice_msgs");
            if (!Directory.Exists(d)) Directory.CreateDirectory(d);
            return d;
        }

        private string VoiceRefsPath()
        {
            return Path.Combine(DataRoot, "voice_refs.json");
        }

        private void VoiceLoadRefs()
        {
            if (voiceRefsLoaded) return;
            voiceRefsLoaded = true;
            voiceCharMap.Clear();
            try
            {
                string p = VoiceRefsPath();
                if (!File.Exists(p)) return;
                JObject root = JObject.Parse(File.ReadAllText(p, Encoding.UTF8));
                foreach (JProperty prop in root.Properties())
                {
                    JObject jo = prop.Value as JObject;
                    if (jo == null) continue;
                    VoiceCharCfg vc = new VoiceCharCfg();
                    vc.refFile = jo["refFile"] != null ? (string)jo["refFile"] : "";
                    vc.timbre = jo["timbre"] != null ? (string)jo["timbre"] : "";
                    vc.voiceId = jo["voiceId"] != null ? (string)jo["voiceId"] : "";
                    vc.presetId = jo["presetId"] != null ? (string)jo["presetId"] : "";
                    vc.freq = jo["freq"] != null ? Mathf.Clamp((int)jo["freq"], 0, 2) : 1;
                    voiceCharMap[prop.Name] = vc;
                }
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] load voice_refs: " + e.Message); }
        }

        private void VoiceSaveRefs()
        {
            try
            {
                JObject root = new JObject();
                foreach (KeyValuePair<string, VoiceCharCfg> kv in voiceCharMap)
                {
                    JObject jo = new JObject();
                    jo["refFile"] = kv.Value.refFile ?? "";
                    if (!string.IsNullOrEmpty(kv.Value.timbre)) jo["timbre"] = kv.Value.timbre;
                    if (!string.IsNullOrEmpty(kv.Value.voiceId)) jo["voiceId"] = kv.Value.voiceId;
                    if (!string.IsNullOrEmpty(kv.Value.presetId)) jo["presetId"] = kv.Value.presetId;
                    jo["freq"] = kv.Value.freq;
                    root[kv.Key] = jo;
                }
                File.WriteAllText(VoiceRefsPath(), root.ToString(), Encoding.UTF8);
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] save voice_refs: " + e.Message); }
        }

        private VoiceCharCfg VoiceCfgOf(AssetCharacter c)
        {
            VoiceLoadRefs();
            if (c == null) return new VoiceCharCfg();
            string k = FileKeyOf(c);
            VoiceCharCfg vc;
            if (!voiceCharMap.TryGetValue(k, out vc))
            {
                vc = new VoiceCharCfg();
                voiceCharMap[k] = vc;
            }
            return vc;
        }

        private string VoiceRefPathOf(AssetCharacter c)
        {
            VoiceCharCfg vc = VoiceCfgOf(c);
            if (string.IsNullOrEmpty(vc.refFile)) return "";
            string full = Path.Combine(VoiceRefDir(), vc.refFile);
            return File.Exists(full) ? full : "";
        }

        private void VoiceImportRefFromFile(string srcPath)
        {
            AssetCharacter target = voiceEditChar ?? selected;
            if (target == null)
            {
                voiceStatusMsg = "请先选中一个角色再绑定参考音色";
                return;
            }
            try
            {
                FileInfo fi = new FileInfo(srcPath);
                if (!fi.Exists) { voiceStatusMsg = "音频文件不存在"; return; }
                if (fi.Length > 15 * 1024 * 1024)
                {
                    voiceStatusMsg = "参考音频超过 15MB 上限（建议裁剪为 5~20 秒）";
                    return;
                }
                string ext = Path.GetExtension(srcPath).ToLowerInvariant();
                if (ext != ".mp3" && ext != ".wav" && ext != ".ogg" && ext != ".m4a")
                {
                    voiceStatusMsg = "仅支持 mp3 / wav / ogg / m4a 格式";
                    return;
                }
                string key = FileKeyOf(target);
                string dstName = key + "_" + Path.GetFileName(srcPath);
                // 清理非法文件名字符
                char[] inv = Path.GetInvalidFileNameChars();
                for (int i = 0; i < inv.Length; i++) dstName = dstName.Replace(inv[i], '_');
                string dstPath = Path.Combine(VoiceRefDir(), dstName);
                File.Copy(srcPath, dstPath, true);
                VoiceCharCfg vc = VoiceCfgOf(target);
                vc.refFile = dstName;
                VoiceSaveRefs();
                voiceStatusMsg = "已为「" + NameOf(target) + "」绑定参考音色：" + Path.GetFileName(srcPath) + " ✓";
            }
            catch (Exception e)
            {
                voiceStatusMsg = "导入参考音色失败：" + e.Message;
                Logger.LogWarning("[AICHAT] voice import err: " + e.Message);
            }
        }

        private void OpenVoiceSettingsPage(int fromPage, AssetCharacter focusChar)
        {
            VoiceEnsureConfig();
            VoiceLoadRefs();
            voiceFrom = fromPage;
            voiceEditChar = focusChar ?? selected ?? (members.Count > 0 ? members[0] : null);
            voiceEditProv = VoiceProvider();
            voiceEditBase = (cfgVoiceBaseUrl.Value ?? VoiceProvDefUrls[voiceEditProv]).Trim();
            voiceEditKey = (cfgVoiceApiKey.Value ?? "").Trim();
            voiceEditModel = (cfgVoiceModel.Value ?? VoiceProvDefModels[voiceEditProv]).Trim();
            voiceEditFmt = (cfgVoiceFormat.Value ?? "mp3").Trim().ToLowerInvariant();
            if (voiceEditFmt != "wav") voiceEditFmt = "mp3";
            voiceStatusMsg = "";
            voiceScroll = Vector2.zero;
            page = 37;
        }

        private void VoiceSaveConfig()
        {
            VoiceEnsureConfig();
            int pv = Mathf.Clamp(voiceEditProv, 0, VoiceProvShort.Length - 1);
            cfgVoiceProvider.Value = pv;
            cfgVoiceBaseUrl.Value = string.IsNullOrEmpty(voiceEditBase.Trim())
                ? VoiceProvDefUrls[pv] : voiceEditBase.Trim();
            cfgVoiceApiKey.Value = (voiceEditKey ?? "").Trim();
            cfgVoiceModel.Value = string.IsNullOrEmpty(voiceEditModel.Trim())
                ? VoiceProvDefModels[pv] : voiceEditModel.Trim();
            cfgVoiceFormat.Value = (voiceEditFmt == "wav") ? "wav" : "mp3";
            Config.Save();
            voiceStatusMsg = "语音接口配置已保存（" + VoiceProvShort[pv] + "）✓";
        }

        // ================= 音频播放引擎（独立 AudioSource，不与音乐 App 冲突） =================
        private void VoiceEnsureAudio()
        {
            if (voiceSrc != null) return;
            voiceSrc = gameObject.AddComponent<AudioSource>();
            voiceSrc.playOnAwake = false;
            voiceSrc.loop = false;
            voiceSrc.volume = 1.0f;
        }

        private bool VoiceIsPlaying(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || voiceSrc == null) return false;
            return voiceSrc.isPlaying && voicePlayingFile == filePath;
        }

        private void VoiceStop()
        {
            if (voiceSrc != null && voiceSrc.isPlaying) voiceSrc.Stop();
            voicePlayingFile = "";
        }

        private void VoicePlayFile(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath)) return;
            if (VoiceIsPlaying(fullPath))
            {
                VoiceStop();
                return;
            }
            VoiceStop();
            StartCoroutine(VoicePlayFileCo(fullPath));
        }

        private static AudioType VoiceDetectAudioType(string path)
        {
            try
            {
                byte[] head = new byte[4];
                using (FileStream fs = File.OpenRead(path))
                {
                    if (fs.Read(head, 0, 4) == 4)
                    {
                        if (head[0] == (byte)'R' && head[1] == (byte)'I' && head[2] == (byte)'F' && head[3] == (byte)'F')
                            return AudioType.WAV;
                        if (head[0] == (byte)'O' && head[1] == (byte)'g' && head[2] == (byte)'g' && head[3] == (byte)'S')
                            return AudioType.OGGVORBIS;
                    }
                }
            }
            catch { }
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".wav") return AudioType.WAV;
            if (ext == ".ogg") return AudioType.OGGVORBIS;
            return AudioType.MPEG;
        }

        private IEnumerator VoicePlayFileCo(string fullPath)
        {
            string uri = "file:///" + fullPath.Replace("\\", "/");
            AudioType at = VoiceDetectAudioType(fullPath);
            UnityWebRequest req = UnityWebRequestMultimedia.GetAudioClip(uri, at);
            yield return req.SendWebRequest();
            if (req.isNetworkError || req.isHttpError)
            {
                Logger.LogWarning("[AICHAT] voice play load err: " + req.error + " -> " + fullPath);
                try { req.Dispose(); } catch { }
                yield break;
            }
            AudioClip clip = null;
            try { clip = DownloadHandlerAudioClip.GetContent(req); } catch { }
            try { req.Dispose(); } catch { }
            if (clip == null) yield break;
            VoiceEnsureAudio();
            if (voiceClip != null) { try { Destroy(voiceClip); } catch { } }
            voiceClip = clip;
            voiceSrc.clip = clip;
            voiceSrc.Play();
            voicePlayingFile = fullPath;
        }

        // 语音播放时的音频闪避（Audio Ducking）：
        // 语音条播放瞬间平滑把音乐 App 与 B 站视频音量压低至 14%，播完或手动停止后再柔和恢复原音量
        private void TickVoiceDuck()
        {
            bool playing = (voiceSrc != null && voiceSrc.isPlaying);
            if (!playing && !string.IsNullOrEmpty(voicePlayingFile))
                voicePlayingFile = "";

            float target = playing ? 0.14f : 1f;
            bool changed = Mathf.Abs(voiceDuckFactor - target) > 0.002f;
            if (changed)
            {
                float speed = playing ? 5.5f : 2.2f;
                voiceDuckFactor = Mathf.MoveTowards(voiceDuckFactor, target, Time.unscaledDeltaTime * speed);
            }
            if (changed || playing)
            {
                if (muSrc != null) muSrc.volume = muVol * voiceDuckFactor;
                if (biliAudio != null) biliAudio.volume = (biliMuted ? 0f : biliVolume) * voiceDuckFactor;
            }
        }

        // ================= 火山引擎 Seed Audio 1.5 接口核心 =================
        // 严格遵循实测验证的「三层结构 + [开始s:结束s] 时间轴」规范：
        // 1) 环境底色（全正向描述，绝不用否定词、绝不堆砌病气词）
        // 2) [0.0s:1.2s] 起手动作音效（Foley）+ 轻微呼吸/留白
        // 3) [1.2s:endSpeak] 使用参考音频的音色 + 贴合场景的口语台词（按字数动态留足时长，防压缩停顿）
        // 4) [endSpeak:totalDur] 尾声环境音渐弱与松手杂音
        private string VoiceFallbackTimbreOf(AssetCharacter c)
        {
            VoiceCharCfg vc = VoiceCfgOf(c);
            if (!string.IsNullOrEmpty(vc.timbre) && vc.timbre.Trim().Length > 0)
                return vc.timbre.Trim();
            string agePart = "";
            try
            {
                if (c != null && c.Data != null)
                {
                    int age = Mathf.RoundToInt(c.Data.Age);
                    if (age > 0) agePart = age + "岁";
                }
            }
            catch { }
            return agePart + "自然真实的成年人声线、中音区清晰平和";
        }

        private string VoiceBuildTimelinePrompt(AssetCharacter c, string cleanLine, bool hasRef)
        {
            string act = (c != null) ? (CurrentActivity(c) ?? "") : "";
            string emo = "";
            try
            {
                if (c != null && EmotionManager.Instance != null)
                {
                    object me = EmotionManager.Instance.GetMainEmotion(c);
                    if (me != null) emo = me.ToString();
                }
            }
            catch { }

            string envDesc = "安静的室内空间，近距离手机麦克风贴耳收音，氛围自然放松。";
            string openFoley = "衣料轻蹭，按键发语音的轻微杂音，伴随一声轻微吸气。";
            string toneHint = "语调自然松弛、口语从容地说道";
            string closeFoley = "轻缓停顿一秒，松开语音键的轻微杂音，语音结束。";

            if (act.Contains("跑") || act.Contains("健身") || act.Contains("锻炼") || act.Contains("运动"))
            {
                envDesc = "户外街道或运动空间，持续的轻快脚步节奏与柔和风声，手机麦克风收音。";
                openFoley = "跑步脚步声与按键发语音的轻微杂音，伴随一声运动后的自然轻喘吸气。";
                toneHint = "一边缓步一边带着轻快气息自然说道";
                closeFoley = "脚步声与风声渐缓，松开语音键，语音结束。";
            }
            else if (act.Contains("电脑") || act.Contains("游戏") || act.Contains("打字") || act.Contains("工作") || act.Contains("上班"))
            {
                envDesc = "室内书桌前，隐约的电脑低鸣与轻脆键盘敲击声，近距离手机麦克风收音。";
                openFoley = "两声轻快的键盘敲击与鼠标轻点，按键发语音的轻微杂音，轻微吸气。";
                toneHint = "像在电脑前随手按住手机，语气自然随性地说道";
                closeFoley = "鼠标轻点一声，背景键盘声渐弱，语音结束。";
            }
            else if (act.Contains("做饭") || act.Contains("烹饪") || act.Contains("厨房"))
            {
                envDesc = "室内厨房，柔和的水流声与轻微厨具碰触声，手机近距离收音。";
                openFoley = "厨房轻微环境声，衣料轻蹭与按键发语音的杂音，轻微吸气。";
                toneHint = "一边忙活一边语气轻松地说道";
                closeFoley = "厨房背景声渐弱，松开语音键，语音结束。";
            }
            else if (act.Contains("吃") || act.Contains("喝") || act.Contains("餐"))
            {
                envDesc = "温馨安静的室内餐桌旁，轻微杯盏碰触声，近距离手机收音。";
                openFoley = "杯子轻放桌面的清脆声响，按键发语音的轻微杂音，轻微吸气。";
                toneHint = "语气温和放松、慢条斯理地说道";
                closeFoley = "安静停顿一秒，松开语音键，语音结束。";
            }
            else if (act.Contains("洗澡") || act.Contains("淋浴"))
            {
                envDesc = "室内浴室，细微柔和的水流声与轻微空间回响，手机麦克风收音。";
                openFoley = "细微水声与按键发语音的杂音，轻微吸气。";
                toneHint = "带着轻松惬意的口吻自然说道";
                closeFoley = "水声渐弱，语音结束。";
            }
            else if (act.Contains("睡") || act.Contains("打盹") || act.Contains("休息"))
            {
                envDesc = "安静的室内卧室贴耳收音，氛围静谧柔和。";
                openFoley = "被褥衣料轻蹭，按键发语音的轻微杂音，舒缓吸气。";
                toneHint = "语调舒缓从容、松弛慵懒、尾音落轻地说道";
                closeFoley = "极近距离的平稳呼吸声与衣料轻蹭，语音结束。";
            }
            else if (act.Contains("散步") || act.Contains("外出") || act.Contains("路上"))
            {
                envDesc = "户外街道，柔和的微风声与远处轻微街景环境底噪，手机麦克风收音。";
                openFoley = "轻缓脚步声与微风声，按键发语音的轻微杂音，轻微吸气。";
                toneHint = "一边走一边语气自然松弛地说道";
                closeFoley = "微风与脚步声渐弱，语音结束。";
            }

            if (!string.IsNullOrEmpty(emo))
                toneHint = "带着" + emo + "的情绪，" + toneHint;

            // 按字数动态估算舒适语速时长，缩短片头空窗（0.6s 起手即说，避免模型提前截断）
            float speakDur = Mathf.Clamp(cleanLine.Length * 0.32f + 1.2f, 3.2f, 15.0f);
            float endSpeak = 0.6f + speakDur;
            float totalDur = endSpeak + 0.8f;
            string tEnd = endSpeak.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
            string tTot = totalDur.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

            string actorName = (c != null) ? NameOf(c) : "说话人";
            StringBuilder sb = new StringBuilder();
            sb.Append("环境底色：").Append(envDesc).Append("\n\n");
            sb.Append("人物设定：\n");
            if (hasRef)
            {
                VoiceCharCfg vcc0 = VoiceCfgOf(c);
                string tExtra = (vcc0 != null && !string.IsNullOrEmpty(vcc0.timbre)) ? ("，" + vcc0.timbre.Trim()) : "";
                sb.Append("- ").Append(actorName).Append(" @音频1 ：严格使用参考音频1的音色").Append(tExtra).Append("，自然真实的日常微信语音声线。\n\n");
            }
            else
                sb.Append("- ").Append(actorName).Append("：").Append(VoiceFallbackTimbreOf(c)).Append("。\n\n");
            sb.Append("[0.0s:0.6s]\n");
            sb.Append("动作音效：").Append(openFoley).Append("\n\n");
            sb.Append("[0.6s:").Append(tEnd).Append("s]\n");
            sb.Append(actorName).Append("（").Append(toneHint).Append("）：“").Append(cleanLine).Append("”\n\n");
            sb.Append("[").Append(tEnd).Append("s:").Append(tTot).Append("s]\n");
            sb.Append("动作音效：").Append(closeFoley);
            return sb.ToString();
        }

        // 音色制作/试听专用：纯录音棚干声模式（全正向词、零环境音与片头杂音、直接从 0.0s 起说，锁成参考音色才绝对干净！）
        private string VoiceBuildAuditionPrompt(AssetCharacter c, string cleanLine, bool hasRef)
        {
            // 按自然中文口语语速（约 4.5 字/秒）贴合估算，避免时间轴过长导致模型复读末尾句子凑时长
            float speakDur = Mathf.Clamp(cleanLine.Length * 0.22f + 0.6f, 3.0f, 12.0f);
            string tEnd = speakDur.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
            string actorName = (c != null) ? NameOf(c) : "说话人";
            StringBuilder sb = new StringBuilder();
            sb.Append("环境底色：安静的专业录音棚内，近距离电容麦克风纯人声干声录制，人声清晰饱满，声场极简纯净。\n\n");
            sb.Append("人物设定：\n");
            if (hasRef)
                sb.Append("- ").Append(actorName).Append(" @音频1 ：严格使用参考音频1的音色，自然真实的纯人声干声。\n\n");
            else
                sb.Append("- ").Append(actorName).Append("：").Append(VoiceFallbackTimbreOf(c)).Append("。\n\n");
            sb.Append("[0.0s:").Append(tEnd).Append("s]\n");
            sb.Append(actorName).Append("（语速自然平稳、吐字清晰、放松地完整说一遍，不要重复）：“").Append(cleanLine).Append("”");
            return sb.ToString();
        }

        private static string VoiceBuildDataUri(string filePath)
        {
            byte[] bytes = File.ReadAllBytes(filePath);
            string ext = Path.GetExtension(filePath).ToLowerInvariant().TrimStart('.');
            if (ext != "wav" && ext != "mp3" && ext != "ogg" && ext != "m4a") ext = "mp3";
            return "data:audio/" + ext + ";base64," + Convert.ToBase64String(bytes);
        }

        private static void VoiceScanTokenForAudio(JToken tok, string keyHint, ref string audioUrl, ref string audioBase64)
        {
            if (tok == null || (!string.IsNullOrEmpty(audioUrl) || !string.IsNullOrEmpty(audioBase64))) return;
            if (tok is JValue)
            {
                string s = tok.ToString();
                if (string.IsNullOrEmpty(s)) return;
                if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    audioUrl = s;
                    return;
                }
                if (s.StartsWith("data:audio/", StringComparison.OrdinalIgnoreCase))
                {
                    audioBase64 = s;
                    return;
                }
                string k = (keyHint ?? "").ToLowerInvariant();
                if (s.Length > 256 && (k.Contains("audio") || k.Contains("b64") || k == "data") && s.IndexOf(' ') < 0)
                {
                    audioBase64 = s;
                    return;
                }
                return;
            }
            if (tok is JObject)
            {
                JObject jo = (JObject)tok;
                // 优先检查最常见字段名，避免误抓其他非音频 URL
                string[] prio = new string[] { "audios", "audio_url", "audio", "b64_audio", "audio_base64", "url", "data", "content", "output" };
                for (int i = 0; i < prio.Length; i++)
                {
                    JToken child = jo[prio[i]];
                    if (child != null)
                    {
                        VoiceScanTokenForAudio(child, prio[i], ref audioUrl, ref audioBase64);
                        if (!string.IsNullOrEmpty(audioUrl) || !string.IsNullOrEmpty(audioBase64)) return;
                    }
                }
                foreach (JProperty p in jo.Properties())
                {
                    VoiceScanTokenForAudio(p.Value, p.Name, ref audioUrl, ref audioBase64);
                    if (!string.IsNullOrEmpty(audioUrl) || !string.IsNullOrEmpty(audioBase64)) return;
                }
            }
            else if (tok is JArray)
            {
                JArray arr = (JArray)tok;
                for (int i = 0; i < arr.Count; i++)
                {
                    VoiceScanTokenForAudio(arr[i], keyHint, ref audioUrl, ref audioBase64);
                    if (!string.IsNullOrEmpty(audioUrl) || !string.IsNullOrEmpty(audioBase64)) return;
                }
            }
        }

        private static bool VoiceExtractAudioFromJson(JObject jo, out string audioUrl, out string audioBase64)
        {
            audioUrl = "";
            audioBase64 = "";
            if (jo == null) return false;
            try
            {
                VoiceScanTokenForAudio(jo, "", ref audioUrl, ref audioBase64);
            }
            catch { }
            return !string.IsNullOrEmpty(audioUrl) || !string.IsNullOrEmpty(audioBase64);
        }

        private const string VOICE_SUB_DIRECTOR_SYS =
            "你是 Seed Audio 1.5（doubao-seed-audio-1-5-261128）专业音频导演，只负责把主 AI 写好的角色原台词包装成广播剧级音频提示词。\n" +
            "铁律：\n" +
            "1. 【绝不改台词】引号内的台词必须一字不差地原样保留，严禁增删、改写或替换任何一个字。\n" +
            "2. 【标准三层结构 + 时间轴】直接输出纯文本，不要任何解释或代码块，严格包含：\n" +
            "   - 环境底色：结合角色此刻的游戏内活动与聊天氛围，写清空间感与背景音（手机麦克风贴耳收音）。\n" +
            "   - 人物设定：列出角色名；若提示提供了参考音频，必须写上「@音频1 ：严格使用参考音频1的音色」；无参考音频时用正向词描述声线。\n" +
            "   - 时间轴分段 [开始s:结束s]：首段 [0.0s:0.6s] 简短写按键发语音杂音/轻吸气（严禁超过 0.8s）；中段按台词字数留足舒适时长（约每字0.32秒+1.2秒）写情绪状态与原台词；尾段留 0.8 秒环境音渐弱与松手杂音。\n" +
            "3. 【实测避坑】全部用正向描述，严禁使用「不要/切忌/不能」等否定词；严禁叠加「微哑+疲惫+气声+叹息」等病气词；避免使用「温和笑意」「亲吻声」等易出戏词（亲密感改用近距离平稳呼吸/衣料轻蹭）。";

        // 走副 API 只做「环境音效 + 呼吸停顿 + 时间轴」润色，绝不改动主 API 写好的原台词；未开副 API 时秒退回 C# 模板
        private IEnumerator VoiceBuildFinalPromptCo(AssetCharacter c, string cleanLine, bool hasRef, Action<string> done)
        {
            string fallback = VoiceBuildTimelinePrompt(c, cleanLine, hasRef);
            if (!SubReady())
            {
                if (done != null) done(fallback);
                yield break;
            }

            string actorName = (c != null) ? NameOf(c) : "说话人";
            string act = (c != null) ? (CurrentActivity(c) ?? "待机中") : "待机中";
            string emo = "";
            try
            {
                if (c != null && EmotionManager.Instance != null)
                {
                    object me = EmotionManager.Instance.GetMainEmotion(c);
                    if (me != null) emo = me.ToString();
                }
            }
            catch { }

            // 附带最近 3 条聊天上下文，让副 API 准确拿捏此刻说话语气与场景，但不允许改台词本身
            StringBuilder ctx = new StringBuilder();
            if (chatWith != null && c != null && FileKeyOf(chatWith) == FileKeyOf(c) && chat.Count > 0)
            {
                int from = Mathf.Max(0, chat.Count - 4);
                for (int i = from; i < chat.Count; i++)
                {
                    string pt = ChatMessagePromptText(chat[i].text, chat[i].mine);
                    if (string.IsNullOrEmpty(pt)) continue;
                    if (pt.Length > 60) pt = pt.Substring(0, 60);
                    ctx.Append(chat[i].mine ? "对方：" : (actorName + "：")).Append(pt).Append('\n');
                }
            }

            StringBuilder usr = new StringBuilder();
            usr.Append("角色名：").Append(actorName).Append('\n');
            if (hasRef)
            {
                VoiceCharCfg vcc1 = VoiceCfgOf(c);
                string tExtra1 = (vcc1 != null && !string.IsNullOrEmpty(vcc1.timbre)) ? ("；声线基调补充：" + vcc1.timbre.Trim()) : "";
                usr.Append("参考音色：已提供参考音频（必须在人物设定中绑定 @音频1").Append(tExtra1).Append("）\n");
            }
            else
            {
                string cardHint = "";
                try { if (c != null) cardHint = ShortCard(c) ?? ""; } catch { }
                if (cardHint.Length > 180) cardHint = cardHint.Substring(0, 180);
                usr.Append("参考音色：未提供参考音频，请根据下方声线描述与角色人设推断最贴合的性别、年龄与声线质感（全正向词）：\n");
                usr.Append("声线描述：").Append(VoiceFallbackTimbreOf(c)).Append('\n');
                if (!string.IsNullOrEmpty(cardHint)) usr.Append("角色人设摘要：").Append(cardHint).Append('\n');
            }
            usr.Append("角色此刻游戏内正在做的事：").Append(act).Append('\n');
            if (!string.IsNullOrEmpty(emo)) usr.Append("当前情绪：").Append(emo).Append('\n');
            if (ctx.Length > 0) usr.Append("最近聊天氛围：\n").Append(ctx.ToString());
            usr.Append("主 AI 写好的原始台词（必须一字不改原样放进引号内）：").Append(cleanLine).Append('\n');
            usr.Append("请直接输出最终给 Seed Audio 1.5 的三层时间轴音频提示词：");

            string polished = null;
            string subErr = null;
            yield return LlmAskSub(VOICE_SUB_DIRECTOR_SYS, usr.ToString(), SubMaxTokens(), 0.35f,
                delegate(string text) { polished = text; },
                delegate(string err) { subErr = err; });

            if (!string.IsNullOrEmpty(polished))
            {
                polished = polished.Trim();
                if (polished.StartsWith("```"))
                {
                    int nl = polished.IndexOf('\n');
                    if (nl >= 0) polished = polished.Substring(nl + 1);
                    if (polished.EndsWith("```")) polished = polished.Substring(0, polished.Length - 3);
                    polished = polished.Trim();
                }
                string tailCheck = cleanLine.Length > 4 ? cleanLine.Substring(cleanLine.Length - 4) : cleanLine;
                bool valid = polished.Length >= 25
                    && (polished.Contains("[0") || polished.Contains("环境底色"))
                    && polished.Contains(tailCheck)
                    && (!hasRef || polished.Contains("@音频1"));
                if (valid)
                {
                    Logger.LogInfo("[AICHAT] voice sub-director prompt ready (" + polished.Length + " chars)");
                    if (done != null) done(polished);
                    yield break;
                }
                else
                {
                    Logger.LogInfo("[AICHAT] voice sub-director rejected (missing tail/marker), using clean template");
                }
            }
            if (!string.IsNullOrEmpty(subErr))
                Logger.LogInfo("[AICHAT] voice sub-director fallback: " + subErr);
            if (done != null) done(fallback);
        }

        private static byte[] VoiceHexToBytes(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return null;
            hex = hex.Trim();
            if (hex.StartsWith("0x") || hex.StartsWith("0X")) hex = hex.Substring(2);
            if ((hex.Length & 1) != 0) return null;
            byte[] buf = new byte[hex.Length / 2];
            for (int i = 0; i < buf.Length; i++)
                buf[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return buf;
        }

        // 普通 TTS 通道（1=火山豆包 TTS / 2=MiniMax T2A v2 / 3=OpenAI 兼容 / 4=Fish Audio）：直接朗读主 API 原台词，不走副 API 润色，省钱秒出！
        private IEnumerator VoiceGenerateSimpleTtsCo(VoicePreset vp, AssetCharacter c, string cleanLine, string saveFileName, Action<bool, int, string> done)
        {
            int prov = Mathf.Clamp(vp.provider, 1, VoiceProvShort.Length - 1);
            string baseUrl = (vp.baseUrl ?? VoiceProvDefUrls[prov]).Trim().TrimEnd('/');
            string apiKey = (vp.apiKey ?? "").Trim();
            string model = (vp.model ?? VoiceProvDefModels[prov]).Trim();
            string fmt = (vp.format ?? "mp3").Trim().ToLowerInvariant();
            if (fmt != "wav") fmt = "mp3";

            VoiceCharCfg vc = VoiceCfgOf(c);
            string vid = (vc != null && !string.IsNullOrEmpty(vc.voiceId)) ? vc.voiceId.Trim() : "";

            string postUrl = baseUrl;
            JObject body = new JObject();
            bool expectBinary = false;
            string authHeader = "Bearer " + apiKey;

            if (prov == 1)
            {
                // 火山豆包标准 TTS：支持官方 openspeech /api/v1/tts（Key 填 appid:access_token）以及方舟 OpenAI 兼容 /audio/speech
                if (postUrl.Contains("/audio/speech"))
                {
                    body["model"] = string.IsNullOrEmpty(model) ? "doubao-tts" : model;
                    body["input"] = cleanLine;
                    body["voice"] = string.IsNullOrEmpty(vid) ? "zh_female_tianmeixiaoyuan_moon_bigtts" : vid;
                    body["response_format"] = fmt;
                    expectBinary = true;
                }
                else
                {
                    string appId = "";
                    string tok = apiKey;
                    int sep = apiKey.IndexOf(':');
                    if (sep > 0) { appId = apiKey.Substring(0, sep).Trim(); tok = apiKey.Substring(sep + 1).Trim(); }
                    authHeader = "Bearer;" + tok;
                    JObject appObj = new JObject();
                    appObj["appid"] = appId;
                    appObj["token"] = tok;
                    appObj["cluster"] = string.IsNullOrEmpty(model) ? "volcano_tts" : model;
                    JObject userObj = new JObject();
                    userObj["uid"] = "para_aichat";
                    JObject audObj = new JObject();
                    audObj["voice_type"] = string.IsNullOrEmpty(vid) ? "zh_female_tianmeixiaoyuan_moon_bigtts" : vid;
                    audObj["encoding"] = fmt;
                    audObj["speed_ratio"] = 1.0;
                    JObject reqObj = new JObject();
                    reqObj["reqid"] = Guid.NewGuid().ToString("N");
                    reqObj["text"] = cleanLine;
                    reqObj["operation"] = "query";
                    body["app"] = appObj;
                    body["user"] = userObj;
                    body["audio"] = audObj;
                    body["request"] = reqObj;
                }
            }
            else if (prov == 2)
            {
                // MiniMax T2A v2
                if (!postUrl.Contains("/t2a")) postUrl = postUrl + "/t2a_v2";
                body["model"] = string.IsNullOrEmpty(model) ? "speech-02-hd" : model;
                body["text"] = cleanLine;
                body["stream"] = false;
                JObject vs = new JObject();
                vs["voice_id"] = string.IsNullOrEmpty(vid) ? "male-qn-qingse" : vid;
                vs["speed"] = 1.0;
                vs["vol"] = 1.0;
                vs["pitch"] = 0;
                body["voice_setting"] = vs;
                JObject asg = new JObject();
                asg["sample_rate"] = 32000;
                asg["bitrate"] = 128000;
                asg["format"] = fmt;
                asg["channel"] = 1;
                body["audio_setting"] = asg;
            }
            else if (prov == 3)
            {
                // OpenAI 兼容 TTS
                if (!postUrl.EndsWith("/speech")) postUrl = postUrl + "/audio/speech";
                body["model"] = string.IsNullOrEmpty(model) ? "tts-1" : model;
                body["input"] = cleanLine;
                body["voice"] = string.IsNullOrEmpty(vid) ? "alloy" : vid;
                body["response_format"] = fmt;
                expectBinary = true;
            }
            else
            {
                // Fish Audio (/v1/tts)
                if (!postUrl.EndsWith("/tts")) postUrl = postUrl + "/tts";
                body["text"] = cleanLine;
                if (!string.IsNullOrEmpty(vid)) body["reference_id"] = vid;
                body["format"] = fmt;
                expectBinary = true;
            }

            byte[] payload = Encoding.UTF8.GetBytes(body.ToString());
            UnityWebRequest req = new UnityWebRequest(postUrl, "POST");
            req.uploadHandler = new UploadHandlerRaw(payload);
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("Content-Type", "application/json");
            req.SetRequestHeader("Authorization", authHeader);
            if (prov == 4 && !string.IsNullOrEmpty(model)) req.SetRequestHeader("model", model);
            req.timeout = 45;
            yield return req.SendWebRequest();

            byte[] rawBytes = (req.downloadHandler != null) ? req.downloadHandler.data : null;
            string rawTxt = (req.downloadHandler != null && !expectBinary) ? (req.downloadHandler.text ?? "") : "";
            long code = req.responseCode;
            bool netErr = req.isNetworkError || req.isHttpError;
            string reqErr = req.error;
            try { req.Dispose(); } catch { }

            if (netErr)
            {
                if (string.IsNullOrEmpty(rawTxt) && rawBytes != null && rawBytes.Length > 0)
                    try { rawTxt = Encoding.UTF8.GetString(rawBytes); } catch { }
                string brief = rawTxt.Length > 260 ? rawTxt.Substring(0, 260) : rawTxt;
                Logger.LogWarning("[AICHAT] tts(" + VoiceProvShort[prov] + ") err " + code + ": " + brief);
                if (done != null) done(false, 0, "HTTP " + code + " " + (string.IsNullOrEmpty(brief) ? reqErr : brief));
                yield break;
            }

            byte[] audioBytes = null;
            if (expectBinary)
            {
                audioBytes = rawBytes;
            }
            else
            {
                JObject jo = null;
                try { jo = JObject.Parse(rawTxt); } catch { }
                if (jo == null)
                {
                    if (done != null) done(false, 0, "返回非 JSON");
                    yield break;
                }
                if (prov == 1)
                {
                    // 火山 OpenSpeech TTS：{ code: 3000, message: "Success", data: "<base64>" }
                    if (jo["code"] != null && (int)jo["code"] != 3000)
                    {
                        string em = jo["message"] != null ? (string)jo["message"] : jo.ToString();
                        if (done != null) done(false, 0, "火山 TTS 报错：" + em);
                        yield break;
                    }
                    string b64 = jo["data"] != null ? (string)jo["data"] : "";
                    if (!string.IsNullOrEmpty(b64))
                        try { audioBytes = Convert.FromBase64String(b64); } catch { }
                }
                else
                {
                    // MiniMax 返回 JSON：{ data: { audio: "<hex或url>" }, base_resp: { status_code: 0 } }
                    if (jo["base_resp"] is JObject && jo["base_resp"]["status_code"] != null && (int)jo["base_resp"]["status_code"] != 0)
                    {
                        string em = jo["base_resp"]["status_msg"] != null ? (string)jo["base_resp"]["status_msg"] : jo["base_resp"].ToString();
                        if (done != null) done(false, 0, "MiniMax 报错：" + em);
                        yield break;
                    }
                    string audStr = (jo["data"] is JObject && jo["data"]["audio"] != null) ? (string)jo["data"]["audio"] : "";
                    if (string.IsNullOrEmpty(audStr))
                    {
                        string brief = rawTxt.Length > 220 ? rawTxt.Substring(0, 220) : rawTxt;
                        Logger.LogWarning("[AICHAT] minimax empty audio: " + brief);
                        if (done != null) done(false, 0, "未返回音频数据：" + brief);
                        yield break;
                    }
                    if (audStr.StartsWith("http://") || audStr.StartsWith("https://"))
                    {
                        UnityWebRequest dreq = UnityWebRequest.Get(audStr);
                        dreq.timeout = 35;
                        yield return dreq.SendWebRequest();
                        if (!dreq.isNetworkError && !dreq.isHttpError) audioBytes = dreq.downloadHandler.data;
                        try { dreq.Dispose(); } catch { }
                    }
                    else
                    {
                        try { audioBytes = VoiceHexToBytes(audStr); } catch { }
                        if (audioBytes == null || audioBytes.Length < 128)
                            try { audioBytes = Convert.FromBase64String(audStr); } catch { }
                    }
                }
            }

            if (audioBytes == null || audioBytes.Length < 128)
            {
                if (done != null) done(false, 0, "音频字节为空或解码失败");
                yield break;
            }

            string savePath = Path.Combine(VoiceMsgDir(), saveFileName);
            try { File.WriteAllBytes(savePath, audioBytes); }
            catch (Exception e) { if (done != null) done(false, 0, "保存失败：" + e.Message); yield break; }

            int durSec = Mathf.Clamp(Mathf.CeilToInt(cleanLine.Length / 4.2f), 2, 60);
            string uri = "file:///" + savePath.Replace("\\", "/");
            UnityWebRequest lreq = UnityWebRequestMultimedia.GetAudioClip(uri, VoiceDetectAudioType(savePath));
            yield return lreq.SendWebRequest();
            if (!lreq.isNetworkError && !lreq.isHttpError)
            {
                try
                {
                    AudioClip lc = DownloadHandlerAudioClip.GetContent(lreq);
                    if (lc != null && lc.length > 0.2f) { durSec = Mathf.Clamp(Mathf.RoundToInt(lc.length), 1, 180); Destroy(lc); }
                }
                catch { }
            }
            try { lreq.Dispose(); } catch { }
            Logger.LogInfo("[AICHAT] tts(" + VoiceProvShort[prov] + ") ready -> " + saveFileName + " (" + durSec + "s)");
            if (done != null) done(true, durSec, savePath);
        }

        // 异步调用当前角色对应的语音预设（支持每个市民独立选通道/预设！）
        private IEnumerator VoiceGenerateCo(AssetCharacter c, string lineText, string saveFileName, Action<bool, int, string> done)
        {
            return VoiceGenerateCo(c, lineText, saveFileName, false, done);
        }

        private IEnumerator VoiceGenerateCo(AssetCharacter c, string lineText, string saveFileName, bool isAudition, Action<bool, int, string> done)
        {
            VoicePreset vp = VoiceResolveConfigFor(c);
            string cleanLine = (lineText ?? "").Replace("\r", " ").Replace("\n", " ").Replace("\"", "”").Trim();
            if (cleanLine.Length == 0)
            {
                if (done != null) done(false, 0, "台词为空");
                yield break;
            }
            if (string.IsNullOrEmpty((vp.apiKey ?? "").Trim()))
            {
                if (done != null) done(false, 0, "未填写语音 API Key");
                yield break;
            }

            // 普通 TTS 通道（火山 TTS / MiniMax / OpenAI / Fish）：直接朗读纯台词，不走副 API 润色！
            if (vp.provider != 0)
            {
                yield return StartCoroutine(VoiceGenerateSimpleTtsCo(vp, c, cleanLine, saveFileName, done));
                yield break;
            }

            string baseUrl = (vp.baseUrl ?? VoiceProvDefUrls[0]).Trim().TrimEnd('/');
            string apiKey = (vp.apiKey ?? "").Trim();
            string model = (vp.model ?? VoiceProvDefModels[0]).Trim();
            string fmt = (vp.format ?? "mp3").Trim().ToLowerInvariant();
            if (fmt != "wav") fmt = "mp3";

            string refPath = VoiceRefPathOf(c);
            bool hasRef = !string.IsNullOrEmpty(refPath);

            string prompt = "";
            if (isAudition)
            {
                // 音色制作试听：强制录音棚干声，绝不走副 API 加环境音或片头杂音
                prompt = VoiceBuildAuditionPrompt(c, cleanLine, hasRef);
                Logger.LogInfo("[AICHAT] voice audition dry-studio prompt ready (" + prompt.Length + " chars)");
            }
            else
            {
                yield return StartCoroutine(VoiceBuildFinalPromptCo(c, cleanLine, hasRef, delegate(string p) { prompt = p; }));
                if (string.IsNullOrEmpty(prompt)) prompt = VoiceBuildTimelinePrompt(c, cleanLine, hasRef);
            }

            JObject body = new JObject();
            body["model"] = model;
            JArray contentArr = new JArray();
            JObject txtItem = new JObject();
            txtItem["type"] = "text";
            txtItem["text"] = prompt;
            contentArr.Add(txtItem);

            if (hasRef)
            {
                string dataUri = "";
                try { dataUri = VoiceBuildDataUri(refPath); }
                catch (Exception e)
                {
                    if (done != null) done(false, 0, "读取参考音色失败：" + e.Message);
                    yield break;
                }
                JObject audItem = new JObject();
                audItem["type"] = "audio_url";
                JObject audUrlObj = new JObject();
                audUrlObj["url"] = dataUri;
                audItem["audio_url"] = audUrlObj;
                audItem["role"] = "reference_audio";
                contentArr.Add(audItem);
            }
            body["content"] = contentArr;
            body["output_format"] = fmt;
            JObject audioCfg = new JObject();
            audioCfg["sample_rate"] = 44100;
            audioCfg["speech_rate"] = 0;
            audioCfg["loudness_rate"] = 0;
            audioCfg["pitch_rate"] = 0;
            body["audio_config"] = audioCfg;
            body["watermark"] = false;

            bool userPinnedPath = baseUrl.EndsWith("/tasks") || baseUrl.EndsWith("/generations");
            string postUrl = userPinnedPath ? baseUrl : (baseUrl + "/contents/generations");

            byte[] payload = Encoding.UTF8.GetBytes(body.ToString());
            string rawResp = "";
            long code = 0;
            bool netErr = false;
            string reqErr = "";

            for (int attempt = 0; attempt < 2; attempt++)
            {
                UnityWebRequest req = new UnityWebRequest(postUrl, "POST");
                req.uploadHandler = new UploadHandlerRaw(payload);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                req.SetRequestHeader("Authorization", "Bearer " + apiKey);
                req.timeout = 90;
                yield return req.SendWebRequest();

                rawResp = (req.downloadHandler != null) ? (req.downloadHandler.text ?? "") : "";
                code = req.responseCode;
                netErr = req.isNetworkError || req.isHttpError;
                reqErr = req.error;
                try { req.Dispose(); } catch { }

                // 若默认 /contents/generations 被拒，自动回退试一次 /contents/generations/tasks
                if (netErr && attempt == 0 && !userPinnedPath && (code == 400 || code == 404))
                {
                    Logger.LogInfo("[AICHAT] voice POST /generations HTTP " + code + ", retrying /contents/generations/tasks -> "
                        + (rawResp.Length > 300 ? rawResp.Substring(0, 300) : rawResp));
                    postUrl = baseUrl + "/contents/generations/tasks";
                    continue;
                }
                break;
            }

            if (netErr)
            {
                string logBrief = rawResp.Length > 600 ? rawResp.Substring(0, 600) : rawResp;
                Logger.LogWarning("[AICHAT] voice POST err " + code + " (" + postUrl + "): " + reqErr + " | " + logBrief);
                string uiBrief = rawResp.Length > 240 ? rawResp.Substring(0, 240) : rawResp;
                if (done != null) done(false, 0, "HTTP " + code + " " + (string.IsNullOrEmpty(uiBrief) ? reqErr : uiBrief));
                yield break;
            }

            JObject respObj = null;
            try { respObj = JObject.Parse(rawResp); } catch { }
            if (respObj == null)
            {
                Logger.LogWarning("[AICHAT] voice POST non-JSON: " + rawResp.Substring(0, Mathf.Min(rawResp.Length, 180)));
                if (done != null) done(false, 0, "接口返回非 JSON");
                yield break;
            }

            string audioUrl, audioB64;
            bool gotAudio = VoiceExtractAudioFromJson(respObj, out audioUrl, out audioB64);

            // 仅当接口明确走异步 /tasks 或返回 queued/running 状态时才轮询，避免对同步 200 响应误调 /generations/{id} 报 404
            if (!gotAudio)
            {
                string taskId = respObj["id"] != null ? (string)respObj["id"] : "";
                string initStatus = (respObj["status"] != null ? (string)respObj["status"] : "").ToLowerInvariant();
                bool isAsyncTask = postUrl.EndsWith("/tasks") || initStatus == "queued" || initStatus == "running" || initStatus == "pending";
                if (string.IsNullOrEmpty(taskId) || !isAsyncTask)
                {
                    string brief = rawResp.Length > 400 ? rawResp.Substring(0, 400) : rawResp;
                    Logger.LogWarning("[AICHAT] voice sync 200 but no audio parsed: " + brief);
                    if (done != null) done(false, 0, "接口已返回但未解析出音频（详见日志）");
                    yield break;
                }

                string pollUrl = postUrl.TrimEnd('/') + "/" + taskId;
                float deadline = Time.realtimeSinceStartup + 75f;
                while (Time.realtimeSinceStartup < deadline)
                {
                    yield return new WaitForSeconds(1.5f);
                    UnityWebRequest preq = UnityWebRequest.Get(pollUrl);
                    preq.SetRequestHeader("Authorization", "Bearer " + apiKey);
                    preq.timeout = 20;
                    yield return preq.SendWebRequest();
                    string pRaw = (preq.downloadHandler != null) ? (preq.downloadHandler.text ?? "") : "";
                    bool pErr = preq.isNetworkError || preq.isHttpError;
                    long pCode = preq.responseCode;
                    try { preq.Dispose(); } catch { }
                    if (pErr)
                    {
                        Logger.LogWarning("[AICHAT] voice poll err " + pCode + ": " + pRaw);
                        if (done != null) done(false, 0, "轮询失败 HTTP " + pCode);
                        yield break;
                    }
                    JObject pObj = null;
                    try { pObj = JObject.Parse(pRaw); } catch { }
                    if (pObj == null) continue;
                    string st = (pObj["status"] != null ? (string)pObj["status"] : "").ToLowerInvariant();
                    if (st == "succeeded" || st == "completed" || st == "done")
                    {
                        gotAudio = VoiceExtractAudioFromJson(pObj, out audioUrl, out audioB64);
                        if (!gotAudio)
                        {
                            string brief = pRaw.Length > 220 ? pRaw.Substring(0, 220) : pRaw;
                            Logger.LogWarning("[AICHAT] voice succeeded but no audio field: " + brief);
                            if (done != null) done(false, 0, "任务已完成但未解析出音频字段（详见日志）");
                            yield break;
                        }
                        break;
                    }
                    if (st == "failed" || st == "cancelled" || st == "error")
                    {
                        string errMsg = pObj["error"] != null ? pObj["error"].ToString() : st;
                        Logger.LogWarning("[AICHAT] voice task failed: " + errMsg);
                        if (done != null) done(false, 0, "生成失败：" + errMsg);
                        yield break;
                    }
                }
                if (!gotAudio)
                {
                    if (done != null) done(false, 0, "生成超时（>75秒）");
                    yield break;
                }
            }

            // 拿到音频数据（URL 下载或 Base64 解码）并落盘
            byte[] audioBytes = null;
            if (!string.IsNullOrEmpty(audioB64))
            {
                try
                {
                    int comma = audioB64.IndexOf(',');
                    string pure = (comma >= 0) ? audioB64.Substring(comma + 1) : audioB64;
                    audioBytes = Convert.FromBase64String(pure);
                }
                catch (Exception e)
                {
                    if (done != null) done(false, 0, "Base64 音频解码失败：" + e.Message);
                    yield break;
                }
            }
            else if (!string.IsNullOrEmpty(audioUrl))
            {
                UnityWebRequest dreq = UnityWebRequest.Get(audioUrl);
                dreq.timeout = 40;
                yield return dreq.SendWebRequest();
                if (dreq.isNetworkError || dreq.isHttpError)
                {
                    string derr = dreq.error;
                    try { dreq.Dispose(); } catch { }
                    if (done != null) done(false, 0, "下载音频失败：" + derr);
                    yield break;
                }
                audioBytes = dreq.downloadHandler.data;
                try { dreq.Dispose(); } catch { }
            }

            if (audioBytes == null || audioBytes.Length < 128)
            {
                if (done != null) done(false, 0, "音频数据为空");
                yield break;
            }

            string savePath = Path.Combine(VoiceMsgDir(), saveFileName);
            try { File.WriteAllBytes(savePath, audioBytes); }
            catch (Exception e)
            {
                if (done != null) done(false, 0, "保存音频失败：" + e.Message);
                yield break;
            }

            // 探测时长（秒）
            int durSec = Mathf.Clamp(Mathf.CeilToInt(cleanLine.Length / 4.2f), 2, 60);
            string uri = "file:///" + savePath.Replace("\\", "/");
            UnityWebRequest lreq = UnityWebRequestMultimedia.GetAudioClip(uri, VoiceDetectAudioType(savePath));
            yield return lreq.SendWebRequest();
            if (!lreq.isNetworkError && !lreq.isHttpError)
            {
                try
                {
                    AudioClip lc = DownloadHandlerAudioClip.GetContent(lreq);
                    if (lc != null && lc.length > 0.2f)
                    {
                        durSec = Mathf.Clamp(Mathf.RoundToInt(lc.length), 1, 180);
                        Destroy(lc);
                    }
                }
                catch { }
            }
            try { lreq.Dispose(); } catch { }

            Logger.LogInfo("[AICHAT] voice ready -> " + saveFileName + " (" + durSec + "s, actor=" + (c != null ? NameOf(c) : "?")
                + ", ref=" + (hasRef ? Path.GetFileName(refPath) : "none") + ")");
            if (done != null) done(true, durSec, savePath);
        }

        private IEnumerator VoiceTestCo()
        {
            voiceTesting = true;
            voiceStatusMsg = "正在调用 Seed Audio 1.5 生成试听语音（约 5~15 秒）…";
            VoiceSaveConfig();
            string fn = "test_" + DateTime.Now.ToString("HHmmss") + "." + ((cfgVoiceFormat.Value == "wav") ? "wav" : "mp3");
            AssetCharacter actor = voiceEditChar ?? selected;
            bool ok = false;
            int sec = 0;
            string info = "";
            yield return StartCoroutine(VoiceGenerateCo(actor, "喂？能听见吗，我这边刚忙完，等会儿去找你", fn, true,
                delegate(bool s, int d, string m) { ok = s; sec = d; info = m; }));
            voiceTesting = false;
            if (ok)
            {
                voiceLastTestPath = info;
                voiceLastTestSec = sec;
                voiceStatusMsg = "试听生成成功 ✓（" + sec + "秒，已自动播放）";
                VoicePlayFile(info);
            }
            else
            {
                voiceLastTestPath = "";
                voiceLastTestSec = 0;
                voiceStatusMsg = "生成失败：" + info;
            }
        }

        // ================= 微信语音条编解码与气泡渲染 =================
        private static bool IsVoiceMsg(string txt)
        {
            return !string.IsNullOrEmpty(txt) && txt.StartsWith(VOICE_PREFIX) && txt.EndsWith(VOICE_SUFFIX);
        }

        private static bool ParseVoiceMsg(string txt, out string fileName, out int sec, out string transcript)
        {
            fileName = ""; sec = 0; transcript = "";
            if (!IsVoiceMsg(txt)) return false;
            string inner = txt.Substring(VOICE_PREFIX.Length, txt.Length - VOICE_PREFIX.Length - VOICE_SUFFIX.Length);
            int p1 = inner.IndexOf('|');
            if (p1 < 0) return false;
            int p2 = inner.IndexOf('|', p1 + 1);
            if (p2 < 0) return false;
            fileName = inner.Substring(0, p1);
            int.TryParse(inner.Substring(p1 + 1, p2 - p1 - 1), out sec);
            transcript = inner.Substring(p2 + 1);
            return true;
        }

        private static string EncodeVoiceMsg(string fileName, int sec, string transcript)
        {
            string clean = (transcript ?? "").Replace("]]", "] ]");
            return VOICE_PREFIX + (fileName ?? "") + "|" + sec + "|" + clean + VOICE_SUFFIX;
        }

        private Vector2 VoiceBubbleSize(string txt, float maxW)
        {
            string fn, tr; int sec;
            if (!ParseVoiceMsg(txt, out fn, out sec, out tr)) return new Vector2(120f, 38f);
            if (fn == "__GEN__") return new Vector2(156f, 38f);
            if (fn == "__ERR__") return new Vector2(168f, 38f);
            float w = Mathf.Clamp(92f + sec * 7.5f, 96f, Mathf.Min(maxW, 204f));
            return new Vector2(w, 38f);
        }

        private void DrawVoiceBubble(Rect r, ChatMsg m)
        {
            string fn, tr; int sec;
            if (!ParseVoiceMsg(m.text, out fn, out sec, out tr)) { DrawBubble(r, m); return; }
            GUI.DrawTexture(r, BubbleTex((int)r.width, (int)r.height, m.mine));
            Color fg = m.mine ? (darkMode ? Color.white : new Color(0.08f, 0.14f, 0.08f, 1f)) : WxInk;

            if (fn == "__GEN__")
            {
                int dots = ((int)(Time.realtimeSinceStartup * 3f)) % 3 + 1;
                string lbl = "生成语音中" + new string('.', dots);
                GUI.Label(new Rect(r.x + 12f, r.y, r.width - 24f, r.height), lbl, St(12, fg, TextAnchor.MiddleLeft, false));
                return;
            }
            if (fn == "__ERR__")
            {
                GUI.Label(new Rect(r.x + 12f, r.y, r.width - 24f, r.height), "语音生成失败 · 点此看字", St(12, WxSub, TextAnchor.MiddleLeft, false));
                return;
            }

            string fullPath = Path.Combine(VoiceMsgDir(), fn);
            bool playing = VoiceIsPlaying(fullPath);
            DrawWeChatVoiceWave(new Rect(r.x + 10f, r.y + (r.height - 18f) * 0.5f, 18f, 18f), playing, playing ? WxAcc : fg);
            string secTxt = (sec > 0 ? sec.ToString() : "3") + "\"";
            GUI.Label(new Rect(r.x + 34f, r.y, r.width - 44f, r.height), secTxt, St(13, fg, TextAnchor.MiddleLeft, true));
        }

        private void VoiceConvertChatMsg(int idx)
        {
            if (chatWith == null || idx < 0 || idx >= chat.Count) return;
            if (!VoiceReady())
            {
                chatErr = "请先在「设置 → 角色语音条」填好火山方舟 API Key 并开启开关";
                return;
            }
            ChatMsg target = chat[idx];
            if (target == null || target.mine || IsVoiceMsg(target.text) || IsRedPacket(target.text) || IsSticker(target.text) || IsChatImage(target.text))
                return;

            string line = target.text;
            AssetCharacter who = chatWith;
            string fn = "v_" + DateTime.Now.ToString("MMdd_HHmmss") + "_" + UnityEngine.Random.Range(100, 999)
                + "." + ((cfgVoiceFormat.Value == "wav") ? "wav" : "mp3");
            target.text = EncodeVoiceMsg("__GEN__", 0, line);
            SaveChat();
            StartCoroutine(VoiceGenerateCo(who, line, fn, delegate(bool ok, int sec, string info)
            {
                if (ok)
                {
                    target.text = EncodeVoiceMsg(fn, sec, line);
                    SaveChat();
                    VoicePlayFile(info);
                }
                else
                {
                    target.text = EncodeVoiceMsg("__ERR__", 0, line);
                    chatErr = "语音生成失败：" + info;
                    SaveChat();
                }
            }));
        }

        // 供 AI 回复中出现 [语音:台词] 时自动触发异步语音条生成
        private void VoiceTriggerForMsg(AssetCharacter who, ChatMsg target, string line)
        {
            if (who == null || target == null || string.IsNullOrEmpty(line)) return;
            if (!VoiceReady()) { target.text = line; return; }
            string fn = "v_" + DateTime.Now.ToString("MMdd_HHmmss") + "_" + UnityEngine.Random.Range(100, 999)
                + "." + ((cfgVoiceFormat.Value == "wav") ? "wav" : "mp3");
            target.text = EncodeVoiceMsg("__GEN__", 0, line);
            StartCoroutine(VoiceGenerateCo(who, line, fn, delegate(bool ok, int sec, string info)
            {
                if (ok) target.text = EncodeVoiceMsg(fn, sec, line);
                else target.text = EncodeVoiceMsg("__ERR__", 0, line);
                SaveChat();
            }));
        }

        private static bool TryExtractVoiceCmd(string raw, out string voiceLine)
        {
            voiceLine = "";
            string pTrim = (raw ?? "").Trim();
            if ((pTrim.StartsWith("[语音:") || pTrim.StartsWith("[语音：") || pTrim.StartsWith("【语音:") || pTrim.StartsWith("【语音："))
                && (pTrim.EndsWith("]") || pTrim.EndsWith("】")) && pTrim.Length > 5)
            {
                voiceLine = pTrim.Substring(4, pTrim.Length - 5).Trim();
                return !string.IsNullOrEmpty(voiceLine);
            }
            return false;
        }

        private void VoiceConvertGroupLine(int idx)
        {
            if (idx < 0 || idx >= gcLines.Count) return;
            if (!VoiceReady())
            {
                roomErr = "请先在「设置 → AI 对话 → 角色语音条」开启语音并配置 Key";
                return;
            }
            GcLine target = gcLines[idx];
            if (target == null || IsVoiceMsg(target.text) || IsGroupRedPacket(target.text) || IsSticker(target.text) || IsChatImage(target.text))
                return;
            AssetCharacter who = RoomCharOf(target.who);
            if (who == null)
            {
                roomErr = "当前存档未找到「" + target.who + "」";
                return;
            }
            string line = target.text;
            string rid = roomId;
            VoicePreset vp = VoiceResolveConfigFor(who);
            string fn = "vg_" + DateTime.Now.ToString("MMdd_HHmmss") + "_" + UnityEngine.Random.Range(100, 999)
                + "." + ((vp.format == "wav") ? "wav" : "mp3");
            target.text = EncodeVoiceMsg("__GEN__", 0, line);
            SaveGroupChat(rid);
            StartCoroutine(VoiceGenerateCo(who, line, fn, delegate(bool ok, int sec, string info)
            {
                if (ok)
                {
                    target.text = EncodeVoiceMsg(fn, sec, line);
                    SaveGroupChat(rid);
                    VoicePlayFile(info);
                }
                else
                {
                    target.text = EncodeVoiceMsg("__ERR__", 0, line);
                    roomErr = "群语音生成失败：" + info;
                    SaveGroupChat(rid);
                }
            }));
        }

        private void VoiceTriggerForGroupLine(AssetCharacter who, GcLine target, string line, string targetRoomId)
        {
            if (who == null || target == null || string.IsNullOrEmpty(line)) return;
            if (!VoiceReady()) { target.text = line; return; }
            VoicePreset vp = VoiceResolveConfigFor(who);
            string fn = "vg_" + DateTime.Now.ToString("MMdd_HHmmss") + "_" + UnityEngine.Random.Range(100, 999)
                + "." + ((vp.format == "wav") ? "wav" : "mp3");
            target.text = EncodeVoiceMsg("__GEN__", 0, line);
            StartCoroutine(VoiceGenerateCo(who, line, fn, delegate(bool ok, int sec, string info)
            {
                if (ok) target.text = EncodeVoiceMsg(fn, sec, line);
                else target.text = EncodeVoiceMsg("__ERR__", 0, line);
                SaveGroupChat(targetRoomId);
            }));
        }

        // ================= 独立「角色声纹电台」页（page = 37 · 方案 B 现代化重构） =================
        private static readonly float[] VoiceWaveHeights = new float[]
        {
            0.35f, 0.62f, 0.90f, 0.50f, 0.78f, 0.38f, 0.95f, 0.66f,
            0.48f, 0.84f, 0.42f, 0.70f, 0.92f, 0.54f, 0.32f, 0.60f, 0.44f
        };

        private void DrawVoiceWaveBars(Rect r, bool playing, Color col)
        {
            ApFill(r, 10f, darkMode ? new Color(1f, 1f, 1f, 0.05f) : new Color(0f, 0f, 0f, 0.04f));
            int n = VoiceWaveHeights.Length;
            float padX = 12f;
            float usableW = r.width - padX * 2f;
            float step = usableW / n;
            float barW = Mathf.Clamp(step * 0.44f, 2.5f, 4f);
            float t = Time.realtimeSinceStartup;
            for (int i = 0; i < n; i++)
            {
                float hFrac = VoiceWaveHeights[i];
                if (playing)
                {
                    float wave = 0.55f + 0.45f * Mathf.Sin(t * 7.5f + i * 0.65f);
                    hFrac = Mathf.Clamp(hFrac * (0.45f + 0.75f * wave), 0.20f, 0.96f);
                }
                float bh = (r.height - 10f) * hFrac;
                float bx = r.x + padX + i * step + (step - barW) * 0.5f;
                float by = r.y + (r.height - bh) * 0.5f;
                Color bc = new Color(col.r, col.g, col.b, playing ? 0.92f : (0.38f + hFrac * 0.35f));
                ApFill(new Rect(bx, by, barW, bh), barW * 0.5f, bc);
            }
        }

        private void DrawVoiceSettingsPage(float top)
        {
            ApBg();
            BuildAppUi();
            BuildChatStyles();
            VoiceEnsureConfig();
            VoiceLoadRefs();
            VoiceLoadPresets();

            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            if (voiceEditChar == null && members.Count > 0) voiceEditChar = members[0];
            VoicePreset activeCharPreset = VoiceResolveConfigFor(voiceEditChar);
            int curProv = activeCharPreset.provider;
            string pageTitle = (voiceTab == 0) ? "角色声纹电台" : "语音接口配置";
            string pageSub = (voiceTab == 0)
                ? (VoiceProvShort[curProv] + (curProv == 0 ? " · 广播剧级场景音效" : " · 纯台词直读 TTS"))
                : "预设管理与通道配置";
            ApBack(top + 6f, pageTitle, pageSub, delegate
            {
                if (voiceTab == 1) { voiceTab = 0; voiceScroll = Vector2.zero; }
                else page = voiceFrom;
            });

            // 右上角「接口 / 返回」胶囊按钮
            Rect topBtn = new Rect(px + pw - 64f, top + 12f, 64f, 26f);
            ApFill(topBtn, 13f, voiceTab == 1 ? WxAcc : (darkMode ? new Color(1f, 1f, 1f, 0.10f) : new Color(0f, 0f, 0f, 0.06f)));
            GUI.Label(topBtn, voiceTab == 1 ? "完成" : "接口", St(11, voiceTab == 1 ? Color.white : WxInk, TextAnchor.MiddleCenter, true));
            if (GUI.Button(topBtn, GUIContent.none, GUIStyle.none))
            {
                if (voiceTab == 1) VoiceSaveConfig();
                voiceTab = (voiceTab == 0) ? 1 : 0;
                voiceScroll = Vector2.zero;
            }

            float viewTop = top + 56f;
            float viewH = H - (viewTop - PanelRect.y) - 14f;
            Rect view = new Rect(px, viewTop, pw, viewH);
            float cw = pw - 2f;

            if (voiceTab == 1)
            {
                DrawVoiceApiTab(view, cw);
                return;
            }

            bool hasAudition = !string.IsNullOrEmpty(voiceLastTestPath) && File.Exists(voiceLastTestPath);
            float presetDropExtra = voiceCharPresetDropOpen ? ((voicePresets.Count + 1) * 30f + 8f) : 0f;
            float contentH = 600f + presetDropExtra + (hasAudition ? 46f : 0f) + (!string.IsNullOrEmpty(voiceStatusMsg) ? 44f : 0f);
            voiceScroll = DragScroll("voiceSet", view, voiceScroll, contentH);
            voiceScroll = GUI.BeginScrollView(view, voiceScroll, new Rect(0f, 0f, cw, Mathf.Max(viewH, contentH)),
                                              false, false, GUIStyle.none, GUIStyle.none);

            float y = 4f;

            // 1) 顶部圆头像横向切人条（紧贴头像边缘的纯绯红光圈，零白边、零方框！）
            if (members.Count > 0)
            {
                VoiceEnsureUiIcons();
                int showCnt = Mathf.Min(members.Count, 5);
                float slotW = cw / showCnt;
                float ringCenterY = y + 22f;
                for (int i = 0; i < showCnt; i++)
                {
                    AssetCharacter mc = members[i];
                    if (mc == null) continue;
                    bool sel = (voiceEditChar == mc);
                    float avSz = sel ? 42f : 36f;
                    float cx = i * slotW + slotW * 0.5f;
                    Rect avR = new Rect(cx - avSz * 0.5f, ringCenterY - avSz * 0.5f, avSz, avSz);
                    WxAvatarCircle(avR, mc, WxBg);
                    if (sel && voiceRingTex != null)
                    {
                        // 紧贴 42px 头像外沿（44px 紧身圆环，彻底消灭白描边缝隙！）
                        Color prev = GUI.color;
                        GUI.color = WxAcc;
                        GUI.DrawTexture(new Rect(cx - 22.5f, ringCenterY - 22.5f, 45f, 45f), voiceRingTex, ScaleMode.ScaleToFit);
                        GUI.color = prev;
                    }
                    string nm = NameOf(mc);
                    if (nm.Length > 4) nm = nm.Substring(0, 4);
                    GUI.Label(new Rect(i * slotW, y + 48f, slotW, 16f), nm,
                        St(sel ? 11 : 10, sel ? WxAcc : WxSub, TextAnchor.MiddleCenter, sel));
                    if (GUI.Button(new Rect(i * slotW, y, slotW, 66f), GUIContent.none, GUIStyle.none))
                    {
                        if (voiceEditChar != mc)
                        {
                            voiceEditChar = mc;
                            voiceLastTestPath = "";
                            voiceLastTestSec = 0;
                        }
                        voiceCharPresetDropOpen = false;
                    }
                }
                y += 72f;
            }

            if (voiceEditChar != null)
            {
                VoiceCharCfg vc = VoiceCfgOf(voiceEditChar);
                string refPath = VoiceRefPathOf(voiceEditChar);
                bool hasRef = !string.IsNullOrEmpty(refPath);
                bool refPlaying = hasRef && VoiceIsPlaying(refPath);

                // 1.5) 每角色独立「使用语音预设」点选行（不同市民可各自用火山 1.5 / 火山 TTS / MiniMax / Fish！）
                string curPresetLbl = "跟随全局默认（" + VoiceProvShort[VoiceProvider()] + "）";
                if (!string.IsNullOrEmpty(vc.presetId))
                {
                    for (int i = 0; i < voicePresets.Count; i++)
                        if (voicePresets[i].id == vc.presetId)
                        { curPresetLbl = voicePresets[i].name + " · " + VoiceProvShort[voicePresets[i].provider]; break; }
                }
                float pCardH = 42f + (voiceCharPresetDropOpen ? ((voicePresets.Count + 1) * 30f + 6f) : 0f);
                ApCard(new Rect(0f, y, cw, pCardH));
                GUI.Label(new Rect(14f, y, 64f, 42f), "语音接口", apSub);
                GUI.Label(new Rect(78f, y, cw - 108f, 42f), curPresetLbl, St(11, WxInk, TextAnchor.MiddleRight, true));
                GUI.Label(new Rect(cw - 26f, y, 16f, 42f), voiceCharPresetDropOpen ? "▴" : "▾", St(11, WxSub, TextAnchor.MiddleCenter, false));
                if (GUI.Button(new Rect(0f, y, cw, 42f), GUIContent.none, GUIStyle.none))
                    voiceCharPresetDropOpen = !voiceCharPresetDropOpen;
                if (voiceCharPresetDropOpen)
                {
                    float py = y + 44f;
                    // 选项 0：跟随全局默认
                    Rect rDef = new Rect(10f, py, cw - 20f, 26f);
                    bool isDef = string.IsNullOrEmpty(vc.presetId);
                    ApFill(rDef, 8f, isDef ? new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.14f) : (darkMode ? new Color(1f, 1f, 1f, 0.05f) : new Color(0f, 0f, 0f, 0.03f)));
                    GUI.Label(new Rect(rDef.x + 10f, rDef.y, rDef.width - 20f, rDef.height), "跟随全局默认（" + VoiceProvShort[VoiceProvider()] + "）", St(11, isDef ? WxAcc : WxInk, TextAnchor.MiddleLeft, isDef));
                    if (GUI.Button(rDef, GUIContent.none, GUIStyle.none)) { vc.presetId = ""; VoiceSaveRefs(); voiceCharPresetDropOpen = false; }
                    py += 30f;
                    for (int i = 0; i < voicePresets.Count; i++)
                    {
                        VoicePreset vp = voicePresets[i];
                        Rect rOpt = new Rect(10f, py, cw - 20f, 26f);
                        bool selP = (vc.presetId == vp.id);
                        ApFill(rOpt, 8f, selP ? new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.14f) : (darkMode ? new Color(1f, 1f, 1f, 0.05f) : new Color(0f, 0f, 0f, 0.03f)));
                        GUI.Label(new Rect(rOpt.x + 10f, rOpt.y, rOpt.width - 20f, rOpt.height), vp.name + "（" + VoiceProvShort[vp.provider] + "）", St(11, selP ? WxAcc : WxInk, TextAnchor.MiddleLeft, selP));
                        if (GUI.Button(rOpt, GUIContent.none, GUIStyle.none)) { vc.presetId = vp.id; VoiceSaveRefs(); voiceCharPresetDropOpen = false; }
                        py += 30f;
                    }
                }
                y += pCardH + 10f;

                // 2) 电台大声纹卡（火山 1.5 显示本地参考声纹槽；普通 TTS 显示角色音色 ID）
                if (curProv == 0)
                {
                    ApCard(new Rect(0f, y, cw, 138f));
                    GUI.Label(new Rect(14f, y + 10f, cw - 72f, 18f), "当前声纹槽 · " + NameOf(voiceEditChar), apBody);
                    string slotSub = hasRef ? ("已锁参考：" + VoiceDisplayFileName(Path.GetFileName(refPath))) : "文字抽音模式（未绑定本地音频）";
                    GUI.Label(new Rect(14f, y + 29f, cw - 72f, 16f), slotSub, apSub);

                    VoiceEnsureUiIcons();
                    Rect playBtn = new Rect(cw - 48f, y + 10f, 34f, 34f);
                    ApFill(playBtn, 17f, hasRef ? WxAcc : (darkMode ? new Color(1f, 1f, 1f, 0.10f) : new Color(0f, 0f, 0f, 0.08f)));
                    Color prevIc = GUI.color;
                    GUI.color = hasRef ? Color.white : WxSub;
                    GUI.DrawTexture(new Rect(playBtn.x + 8f, playBtn.y + 8f, 18f, 18f), refPlaying ? voiceStopTex : voicePlayTex, ScaleMode.ScaleToFit);
                    GUI.color = prevIc;
                    if (GUI.Button(playBtn, GUIContent.none, GUIStyle.none))
                    {
                        if (hasRef) VoicePlayFile(refPath);
                        else voiceStatusMsg = "还没绑定参考音色，可导入本地音频或点下方「生成试听」抽盲盒";
                    }

                    DrawVoiceWaveBars(new Rect(14f, y + 52f, cw - 28f, 36f), refPlaying, WxAcc);

                    float halfW = (cw - 36f) * 0.5f;
                    ApButton(new Rect(14f, y + 96f, halfW, 30f), hasRef ? "替换本地音频" : "导入本地音频", delegate { StartNativePickFor(9); }, false);
                    ApButton(new Rect(14f + halfW + 8f, y + 96f, halfW, 30f), "恢复无参考", delegate
                    {
                        vc.refFile = "";
                        VoiceSaveRefs();
                        voiceStatusMsg = "已清除「" + NameOf(voiceEditChar) + "」的参考音色";
                    }, false);
                    y += 148f;
                }
                else
                {
                    ApCard(new Rect(0f, y, cw, 102f));
                    string idLbl = (curProv == 1) ? "火山 TTS 音色（voice_type）"
                        : ((curProv == 2) ? "MiniMax 音色 ID（voice_id）"
                        : ((curProv == 3) ? "OpenAI / 兼容音色名（voice）" : "Fish Audio 音色 ID（reference_id）"));
                    string idHint = (curProv == 1) ? "留空默认甜美小源，可填豆包音色 ID"
                        : ((curProv == 2) ? "留空默认 male-qn-qingse，可填专属克隆 ID"
                        : ((curProv == 3) ? "如 alloy / nova / shimmer 或中转站音色名" : "填 Fish 官网 32 位 reference_id"));
                    GUI.Label(new Rect(14f, y + 10f, cw - 28f, 18f), NameOf(voiceEditChar) + " · " + idLbl, apBody);
                    GUI.Label(new Rect(14f, y + 29f, cw - 28f, 16f), idHint, apSub);
                    Rect rVid = new Rect(14f, y + 54f, cw - 28f, 32f);
                    ApField(rVid, 8f, GUI.GetNameOfFocusedControl() == "voice_vid");
                    GUI.SetNextControlName("voice_vid");
                    string curVid = vc.voiceId ?? "";
                    string newVid = GUI.TextField(new Rect(rVid.x + 9f, rVid.y + 5f, rVid.width - 18f, 22f), curVid, apInput);
                    if (newVid != curVid) { vc.voiceId = newVid; VoiceSaveRefs(); }
                    y += 112f;
                }

                // 3) 实时试听卡（火山 1.5 带纯文字声线描述 + 试听锁定；普通 TTS 精简直接试听气泡）
                bool showTimbre = (curProv == 0);
                bool showLock = (curProv == 0 && hasAudition);
                float card3H = (showTimbre ? 192f : 138f) + (showLock ? 42f : 0f);
                ApCard(new Rect(0f, y, cw, card3H));
                float cy = y + 10f;

                GUI.Label(new Rect(14f, cy, cw - 92f, 18f), showTimbre ? "声线描述 & 实时试听" : "微信语音气泡试听", apBody);
                Rect genBtn = new Rect(cw - 80f, cy - 2f, 66f, 24f);
                ApFill(genBtn, 12f, WxAcc);
                GUI.Label(genBtn, voiceTesting ? "生成中…" : (hasAudition ? "重新试听" : "生成试听"), St(10, Color.white, TextAnchor.MiddleCenter, true));
                if (GUI.Button(genBtn, GUIContent.none, GUIStyle.none) && !voiceTesting)
                    StartCoroutine(VoiceTestCo());
                cy += 26f;

                if (showTimbre)
                {
                    Rect rTm = new Rect(14f, cy, cw - 28f, 44f);
                    ApField(rTm, 10f, GUI.GetNameOfFocusedControl() == "voice_timbre");
                    GUI.SetNextControlName("voice_timbre");
                    GUIStyle tmSt = St(11, WxInk, TextAnchor.UpperLeft, false);
                    tmSt.wordWrap = true;
                    string curTm = vc.timbre ?? "";
                    if (string.IsNullOrEmpty(curTm) && GUI.GetNameOfFocusedControl() != "voice_timbre")
                    {
                        GUIStyle phSt = St(10, WxSub, TextAnchor.UpperLeft, false);
                        phSt.wordWrap = true;
                        GUI.Label(new Rect(rTm.x + 9f, rTm.y + 6f, rTm.width - 18f, rTm.height - 12f),
                            "无参考音频时填正向声线词，如：28岁成熟男中音、温润磁性、语调从容", phSt);
                    }
                    string newTm = GUI.TextArea(new Rect(rTm.x + 9f, rTm.y + 6f, rTm.width - 18f, rTm.height - 12f), curTm, 120, tmSt);
                    if (newTm != curTm) { vc.timbre = newTm; VoiceSaveRefs(); }
                    cy += 52f;
                }

                // 模拟微信真实语音气泡预览区
                Rect avSm = new Rect(14f, cy + 2f, 32f, 32f);
                WxAvatarCircle(avSm, voiceEditChar, WxCard);
                float bx = 54f;
                bool audPlaying = hasAudition && VoiceIsPlaying(voiceLastTestPath);
                Rect vBub = new Rect(bx, cy, 138f, 34f);
                ApFill(vBub, 12f, darkMode ? new Color(1f, 1f, 1f, 0.10f) : new Color(0f, 0f, 0f, 0.06f));
                DrawWeChatVoiceWave(new Rect(vBub.x + 10f, vBub.y + 8f, 18f, 18f), audPlaying, WxAcc);
                string bLbl = hasAudition ? ((voiceLastTestSec > 0 ? voiceLastTestSec : 5) + "\"  " + (audPlaying ? "播放中" : "点击试听")) : "点右上角试听";
                GUI.Label(new Rect(vBub.x + 34f, vBub.y, vBub.width - 40f, vBub.height), bLbl, St(11, WxInk, TextAnchor.MiddleLeft, false));
                if (GUI.Button(vBub, GUIContent.none, GUIStyle.none))
                {
                    if (hasAudition) VoicePlayFile(voiceLastTestPath);
                    else if (!voiceTesting) StartCoroutine(VoiceTestCo());
                }
                cy += 40f;

                Rect trBox = new Rect(bx, cy, cw - bx - 14f, 36f);
                ApFill(trBox, 8f, darkMode ? new Color(1f, 1f, 1f, 0.05f) : new Color(0f, 0f, 0f, 0.035f));
                GUIStyle trSt = St(10, WxSub, TextAnchor.MiddleLeft, false);
                trSt.wordWrap = true;
                GUI.Label(new Rect(trBox.x + 8f, trBox.y + 3f, trBox.width - 16f, trBox.height - 6f),
                    "「喂？能听见吗，我这边刚忙完，等会儿去找你」", trSt);
                cy += 44f;

                if (showLock)
                {
                    Rect lockR = new Rect(14f, cy, cw - 28f, 32f);
                    ApFill(lockR, 10f, new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.14f));
                    GUI.Label(lockR, "满意！将这条试听锁为永久参考音色 ✓", St(11, WxAcc, TextAnchor.MiddleCenter, true));
                    if (GUI.Button(lockR, GUIContent.none, GUIStyle.none))
                    {
                        VoiceImportRefFromFile(voiceLastTestPath);
                        voiceLastTestPath = "";
                        voiceLastTestSec = 0;
                    }
                }
                y += card3H + 10f;

                // 4) 主动发语音频率单行卡
                ApCard(new Rect(0f, y, cw, 44f));
                GUI.Label(new Rect(14f, y, 86f, 44f), "主动发语音", apBody);
                ApSeg(new Rect(cw - 162f, y + 9f, 148f, 26f), new string[] { "关闭", "偶尔", "爱发" }, vc.freq, delegate(int nf)
                {
                    if (nf != vc.freq) { vc.freq = nf; VoiceSaveRefs(); }
                });
                y += 54f;
            }
            else
            {
                ApCard(new Rect(0f, y, cw, 72f));
                GUI.Label(new Rect(14f, y + 24f, cw - 28f, 24f), "进入存档加载市民后即可配置角色声纹", apSub);
                y += 82f;
            }

            // 5) 底部状态栏（一键跳转接口配置）
            ApCard(new Rect(0f, y, cw, 44f));
            bool readyNow = VoiceReady();
            Color dotCol = readyNow ? new Color(0.16f, 0.78f, 0.44f, 1f) : new Color(0.95f, 0.62f, 0.16f, 1f);
            ApFill(new Rect(14f, y + 18f, 8f, 8f), 4f, dotCol);
            string apiHint = readyNow
                ? (VoiceProvShort[curProv] + " 已就绪")
                : (VoiceProvShort[curProv] + " 未开启或未填 Key");
            GUI.Label(new Rect(28f, y, cw - 92f, 44f), apiHint, St(11, WxInk, TextAnchor.MiddleLeft, false));
            GUI.Label(new Rect(cw - 64f, y, 50f, 44f), "配置 ›", St(11, WxSub, TextAnchor.MiddleRight, false));
            if (GUI.Button(new Rect(0f, y, cw, 44f), GUIContent.none, GUIStyle.none))
            {
                voiceTab = 1;
                voiceScroll = Vector2.zero;
            }
            y += 52f;

            if (!string.IsNullOrEmpty(voiceStatusMsg))
            {
                GUIStyle stErr = St(11, WxAcc, TextAnchor.UpperLeft, false);
                stErr.wordWrap = true;
                float eh = Mathf.Max(28f, stErr.CalcHeight(new GUIContent(voiceStatusMsg), cw - 8f) + 6f);
                GUI.Label(new Rect(4f, y, cw - 8f, eh), voiceStatusMsg, stErr);
            }

            GUI.EndScrollView();
        }

        // 独立的「语音接口配置」子页（接口预设管理 + 点击展开式 5 通道选择 + 一键拉取/点选模型）
        private void DrawVoiceApiTab(Rect view, float cw)
        {
            VoiceLoadPresets();
            List<string> modelChips = new List<string>();
            if (voiceFetchedModels.Count > 0)
            {
                for (int i = 0; i < voiceFetchedModels.Count; i++) modelChips.Add(voiceFetchedModels[i]);
            }
            else
            {
                string[] pres = VoicePresetModelsOf(voiceEditProv);
                for (int i = 0; i < pres.Length; i++) modelChips.Add(pres[i]);
            }
            int chipRows = Mathf.Clamp((modelChips.Count + 1) / 2, 1, 5);
            float chipAreaH = chipRows * 26f + 6f;
            float provDropH = voiceProvDropOpen ? (VoiceProvNames.Length * 32f + 6f) : 0f;
            float presetCardH = 86f + Mathf.Max(0, voicePresets.Count) * 34f;
            float cardH = 424f + provDropH + chipAreaH;
            float contentH = presetCardH + 14f + cardH + 110f + (!string.IsNullOrEmpty(voiceStatusMsg) ? 50f : 0f);
            voiceScroll = DragScroll("voiceApi", view, voiceScroll, contentH);
            voiceScroll = GUI.BeginScrollView(view, voiceScroll, new Rect(0f, 0f, cw, Mathf.Max(view.height, contentH)),
                                              false, false, GUIStyle.none, GUIStyle.none);
            float y = 4f;

            // 1) 语音接口预设卡（可为不同市民分别绑定不同预设！）
            ApCard(new Rect(0f, y, cw, presetCardH));
            float py = y + 10f;
            GUI.Label(new Rect(14f, py, cw - 28f, 18f), "语音接口预设（共 " + voicePresets.Count + " 个 · 可按市民独立分配）", apBody);
            py += 24f;
            for (int i = 0; i < voicePresets.Count; i++)
            {
                VoicePreset vp = voicePresets[i];
                Rect rowR = new Rect(12f, py, cw - 66f, 28f);
                ApFill(rowR, 8f, darkMode ? new Color(1f, 1f, 1f, 0.06f) : new Color(0f, 0f, 0f, 0.04f));
                GUI.Label(new Rect(rowR.x + 10f, rowR.y, rowR.width - 16f, rowR.height),
                    vp.name + " · " + VoiceProvShort[vp.provider], St(11, WxInk, TextAnchor.MiddleLeft, false));
                if (GUI.Button(rowR, GUIContent.none, GUIStyle.none))
                {
                    voiceEditProv = vp.provider;
                    voiceEditBase = vp.baseUrl;
                    voiceEditKey = vp.apiKey;
                    voiceEditModel = vp.model;
                    voiceEditFmt = vp.format;
                    voiceFetchedModels.Clear();
                    VoiceSaveConfig();
                    voiceStatusMsg = "已载入预设「" + vp.name + "」并设为全局默认 ✓";
                }
                Rect delR = new Rect(cw - 48f, py, 36f, 28f);
                ApFill(delR, 8f, darkMode ? new Color(1f, 1f, 1f, 0.06f) : new Color(0f, 0f, 0f, 0.04f));
                GUI.Label(delR, "删", St(10, WxSub, TextAnchor.MiddleCenter, false));
                if (GUI.Button(delR, GUIContent.none, GUIStyle.none))
                {
                    voicePresets.RemoveAt(i);
                    VoiceSavePresets();
                    break;
                }
                py += 34f;
            }
            Rect rPn = new Rect(12f, py + 4f, cw - 102f, 30f);
            ApField(rPn, 8f, GUI.GetNameOfFocusedControl() == "voice_pname");
            GUI.SetNextControlName("voice_pname");
            if (string.IsNullOrEmpty(voicePresetNameBuf) && GUI.GetNameOfFocusedControl() != "voice_pname")
                GUI.Label(new Rect(rPn.x + 8f, rPn.y + 5f, rPn.width - 16f, 20f), "预设名（如：主力火山 / 省流MiniMax）", St(10, WxSub, TextAnchor.MiddleLeft, false));
            voicePresetNameBuf = GUI.TextField(new Rect(rPn.x + 8f, rPn.y + 5f, rPn.width - 16f, 20f), voicePresetNameBuf, apInput);
            ApButton(new Rect(cw - 84f, py + 4f, 72f, 30f), "存为预设", delegate
            {
                VoicePreset np = new VoicePreset();
                np.id = Guid.NewGuid().ToString("N").Substring(0, 8);
                np.name = string.IsNullOrEmpty(voicePresetNameBuf.Trim()) ? VoiceProvShort[voiceEditProv] : voicePresetNameBuf.Trim();
                np.provider = Mathf.Clamp(voiceEditProv, 0, VoiceProvShort.Length - 1);
                np.baseUrl = (voiceEditBase ?? "").Trim();
                np.apiKey = (voiceEditKey ?? "").Trim();
                np.model = (voiceEditModel ?? "").Trim();
                np.format = (voiceEditFmt == "wav") ? "wav" : "mp3";
                voicePresets.Add(np);
                VoiceSavePresets();
                voicePresetNameBuf = "";
                voiceStatusMsg = "已保存语音预设「" + np.name + "」✓（回到声纹电台可按市民独立选用）";
            }, true);
            y += presetCardH + 12f;

            // 2) 接口参数卡片
            ApCard(new Rect(0f, y, cw, cardH));
            float cy = y + 12f;

            GUI.Label(new Rect(14f, cy + 2f, cw - 84f, 18f), "开启角色语音条", apBody);
            GUI.Label(new Rect(14f, cy + 20f, cw - 84f, 16f), "开启后支持自动发语音 & 气泡转语音", apSub);
            ApSwitch(new Rect(cw - 60f, cy + 6f, 46f, 25f), cfgVoiceOn.Value, delegate(bool v)
            {
                cfgVoiceOn.Value = v;
                Config.Save();
            }, "voice_on_sw");
            cy += 48f;

            // 点进去选择的通道下拉行（同 AI 对话设置风格，告别拥挤横条！）
            GUI.Label(new Rect(14f, cy, cw - 28f, 16f), "语音通道", apSub);
            cy += 18f;
            Rect provRow = new Rect(14f, cy, cw - 28f, 34f);
            ApField(provRow, 8f, voiceProvDropOpen);
            GUI.Label(new Rect(provRow.x + 10f, provRow.y, provRow.width - 34f, provRow.height),
                VoiceProvNames[Mathf.Clamp(voiceEditProv, 0, VoiceProvNames.Length - 1)], St(11, WxInk, TextAnchor.MiddleLeft, true));
            GUI.Label(new Rect(provRow.xMax - 24f, provRow.y, 18f, provRow.height),
                voiceProvDropOpen ? "▴" : "▾", St(11, WxSub, TextAnchor.MiddleCenter, false));
            if (GUI.Button(provRow, GUIContent.none, GUIStyle.none))
                voiceProvDropOpen = !voiceProvDropOpen;
            cy += 40f;

            if (voiceProvDropOpen)
            {
                for (int i = 0; i < VoiceProvNames.Length; i++)
                {
                    Rect oR = new Rect(18f, cy, cw - 36f, 28f);
                    bool sel = (i == voiceEditProv);
                    ApFill(oR, 8f, sel ? new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.14f) : (darkMode ? new Color(1f, 1f, 1f, 0.05f) : new Color(0f, 0f, 0f, 0.03f)));
                    GUI.Label(new Rect(oR.x + 10f, oR.y, oR.width - 20f, oR.height), VoiceProvNames[i], St(11, sel ? WxAcc : WxInk, TextAnchor.MiddleLeft, sel));
                    if (GUI.Button(oR, GUIContent.none, GUIStyle.none))
                    {
                        voiceEditProv = i;
                        voiceEditBase = VoiceProvDefUrls[i];
                        voiceEditModel = VoiceProvDefModels[i];
                        voiceFetchedModels.Clear();
                        voiceProvDropOpen = false;
                    }
                    cy += 32f;
                }
                cy += 6f;
            }

            GUI.Label(new Rect(14f, cy, cw - 28f, 16f), "API 地址（可换中转站 / 本地网关）", apSub);
            cy += 18f;
            Rect rBase = new Rect(14f, cy, cw - 28f, 32f);
            ApField(rBase, 8f, GUI.GetNameOfFocusedControl() == "voice_base");
            GUI.SetNextControlName("voice_base");
            voiceEditBase = GUI.TextField(new Rect(rBase.x + 9f, rBase.y + 5f, rBase.width - 18f, 22f), voiceEditBase, apInput);
            cy += 40f;

            string keyLbl = (voiceEditProv == 1) ? "API Key（火山 TTS 填 appid:access_token）" : "API Key";
            GUI.Label(new Rect(14f, cy, cw - 80f, 16f), keyLbl, apSub);
            if (GUI.Button(new Rect(cw - 58f, cy - 2f, 44f, 18f), voiceShowKey ? "隐藏" : "显示", St(10, WxAcc, TextAnchor.MiddleRight, false)))
                voiceShowKey = !voiceShowKey;
            cy += 18f;
            Rect rKey = new Rect(14f, cy, cw - 28f, 32f);
            ApField(rKey, 8f, GUI.GetNameOfFocusedControl() == "voice_key");
            GUI.SetNextControlName("voice_key");
            voiceEditKey = voiceShowKey
                ? GUI.TextField(new Rect(rKey.x + 9f, rKey.y + 5f, rKey.width - 18f, 22f), voiceEditKey, apInput)
                : GUI.PasswordField(new Rect(rKey.x + 9f, rKey.y + 5f, rKey.width - 18f, 22f), voiceEditKey, '*', apInput);
            cy += 40f;

            GUI.Label(new Rect(14f, cy, cw - 96f, 16f), "模型 ID / 集群（可拉取或点下方预设）", apSub);
            Rect fetchBtn = new Rect(cw - 78f, cy - 3f, 64f, 20f);
            ApFill(fetchBtn, 10f, new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.14f));
            GUI.Label(fetchBtn, voiceFetchingModels ? "拉取中…" : "拉取模型", St(10, WxAcc, TextAnchor.MiddleCenter, true));
            if (GUI.Button(fetchBtn, GUIContent.none, GUIStyle.none) && !voiceFetchingModels)
                StartCoroutine(VoiceFetchModelsCo());
            cy += 18f;

            Rect rMod = new Rect(14f, cy, cw - 28f, 32f);
            ApField(rMod, 8f, GUI.GetNameOfFocusedControl() == "voice_mod");
            GUI.SetNextControlName("voice_mod");
            voiceEditModel = GUI.TextField(new Rect(rMod.x + 9f, rMod.y + 5f, rMod.width - 18f, 22f), voiceEditModel, apInput);
            cy += 38f;

            float chipW = (cw - 34f) * 0.5f;
            for (int i = 0; i < Mathf.Min(modelChips.Count, 10); i++)
            {
                int row = i / 2, col = i % 2;
                Rect cr = new Rect(14f + col * (chipW + 6f), cy + row * 26f, chipW, 22f);
                bool selM = (voiceEditModel == modelChips[i]);
                ApFill(cr, 11f, selM ? WxAcc : (darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.06f)));
                string disp = modelChips[i];
                if (disp.Length > 20) disp = disp.Substring(0, 19) + "…";
                GUI.Label(cr, disp, St(10, selM ? Color.white : WxInk, TextAnchor.MiddleCenter, selM));
                if (GUI.Button(cr, GUIContent.none, GUIStyle.none))
                    voiceEditModel = modelChips[i];
            }
            cy += chipAreaH + 4f;

            GUI.Label(new Rect(14f, cy + 3f, 84f, 22f), "输出格式", apSub);
            int fmtIdx = (voiceEditFmt == "wav") ? 1 : 0;
            ApSeg(new Rect(cw - 162f, cy, 148f, 26f), new string[] { "MP3", "WAV" }, fmtIdx, delegate(int nFmt)
            {
                voiceEditFmt = (nFmt == 1) ? "wav" : "mp3";
            });
            cy += 38f;

            float hw = (cw - 36f) * 0.5f;
            ApButton(new Rect(14f, cy, hw, 36f), "保存为默认", delegate { VoiceSaveConfig(); }, true);
            ApButton(new Rect(14f + hw + 8f, cy, hw, 36f), "返回声纹电台", delegate { VoiceSaveConfig(); voiceTab = 0; voiceScroll = Vector2.zero; }, false);
            y += cardH + 12f;

            GUIStyle tipSt = St(10, WxSub, TextAnchor.UpperLeft, false);
            tipSt.wordWrap = true;
            GUI.Label(new Rect(6f, y, cw - 12f, 52f),
                "• 火山 1.5：支持本地音色参考 + 副 API 编排游戏场景音效；\n• MiniMax / OpenAI 兼容 / Fish：直接朗读主 API 原台词，不额外调副 API，速度快且省额度！", tipSt);
            y += 56f;

            if (!string.IsNullOrEmpty(voiceStatusMsg))
            {
                GUIStyle stErr = St(11, WxAcc, TextAnchor.UpperLeft, false);
                stErr.wordWrap = true;
                float eh = Mathf.Max(28f, stErr.CalcHeight(new GUIContent(voiceStatusMsg), cw - 8f) + 6f);
                GUI.Label(new Rect(4f, y, cw - 8f, eh), voiceStatusMsg, stErr);
            }

            GUI.EndScrollView();
        }
    }
}
