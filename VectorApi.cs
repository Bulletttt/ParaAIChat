// VectorApi.cs —— 向量记忆
//
// 为什么单独一条渠道：向量只能用向量模型（embedding），跟对话模型不是一个东西，
// 混在主 / 副 API 的配置里会互相干扰，所以这里独立一份地址 / Key / 模型。
//
// 这里只管「索引 + 召回」，界面在 VectorPage.cs。
//   1. 每轮发消息前，把当前角色的记忆条目（事实 / 事件 / 共享）里还没索引的算成向量；
//   2. 同一个请求顺带把这句话也 embed 一下，当查询向量；
//   3. 余弦取前 K 条（低于阈值丢掉），拼成一小段「忽然想起来的往事」注入提示词。
//
// 索引存在 ParaAIChat.data\vectors.json，向量用 base64(float32) 存，768 维一条约 4KB。
// 任何一步失败都只是这次不注入，绝不挡住回复。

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
    public partial class AiChatPlugin
    {
        private ConfigEntry<bool> cfgVecOn;
        private ConfigEntry<string> cfgVecUrl, cfgVecKey, cfgVecModel;
        private ConfigEntry<int> cfgVecTopK;
        private ConfigEntry<float> cfgVecMin;

        private class VecItem
        {
            public string id = "";      // scope|hash
            public string scope = "";
            public string text = "";
            public long at = 0;
            public string vec = "";     // base64 float32，已归一化
        }

        private readonly List<VecItem> vecItems = new List<VecItem>();
        private bool vecLoaded = false;
        private bool vecBusy = false;
        private string vecStatus = "";      // 界面上那一行状态
        private string vecLastBlock = "";   // 本轮要注入的召回块
        private int vecDim = 0;

        // 仅内存记录最近 12 次向量召回明细（供设置页「向量记忆」实时查看命中了什么往事，不写存档）
        private class VecRecallLog
        {
            public string time = "";
            public string scopeLabel = "";
            public string query = "";
            public int cand = 0;
            public int indexed = 0;
            public float minScore = 0.52f;
            public List<string> items = new List<string>();
            public List<float> scores = new List<float>();
        }
        private readonly List<VecRecallLog> vecHistory = new List<VecRecallLog>();

        private string VecScopeLabel(string scope)
        {
            if (string.IsNullOrEmpty(scope)) return "未知";
            if (scope == "gc" || scope.StartsWith("g_")) return "群聊";
            if (members != null)
            {
                for (int i = 0; i < members.Count; i++)
                {
                    if (members[i] != null && FileKeyOf(members[i]) == scope)
                        return NameOf(members[i]);
                }
            }
            return scope;
        }

        private void VecRecordHistory(string scope, string query, int cand, int indexed, float minScore,
            List<VecItem> hits, List<float> scores)
        {
            VecRecallLog rec = new VecRecallLog();
            rec.time = DateTime.Now.ToString("HH:mm:ss");
            rec.scopeLabel = VecScopeLabel(scope);
            string q = (query == null) ? "" : query.Replace("\r", " ").Replace("\n", " ").Trim();
            rec.query = WxClip(q, 28);
            rec.cand = cand;
            rec.indexed = indexed;
            rec.minScore = minScore;
            if (hits != null && scores != null)
            {
                for (int i = 0; i < hits.Count && i < scores.Count; i++)
                {
                    rec.items.Add(hits[i].text);
                    rec.scores.Add(scores[i]);
                }
            }
            vecHistory.Insert(0, rec);
            if (vecHistory.Count > 12) vecHistory.RemoveRange(12, vecHistory.Count - 12);
        }

        private const string VecDefUrl = "https://generativelanguage.googleapis.com/v1beta";
        private const string VecDefModel = "gemini-embedding-001";
        private const int VecWantDim = 768;     // 3072 维一条要 16KB，768 够用
        private const int VecMaxItemsPerScope = 400;

        private void InitVec()
        {
            if (cfgVecOn != null) return;
            cfgVecOn = Config.Bind("Vector", "Enabled", false,
                "向量记忆：开启后每轮检索记忆条目，相关度高的往事会额外注入");
            cfgVecUrl = Config.Bind("Vector", "Url", VecDefUrl,
                "向量接口：Gemini 填到 /v1beta，OpenAI 兼容填到 /v1");
            cfgVecKey = Config.Bind("Vector", "Key", "", "向量接口的 Key（跟主 / 副 API 分开）");
            cfgVecModel = Config.Bind("Vector", "Model", VecDefModel, "向量模型名");
            cfgVecTopK = Config.Bind("Vector", "TopK", 4, "每轮最多注入几条往事");
            cfgVecMin = Config.Bind("Vector", "MinScore", 0.52f,
                "相似度下限，低于它不注入。Gemini 对短句给分偏挤，0.5~0.6 之间比较合适");
        }

        private bool VecOn { get { return cfgVecOn != null && cfgVecOn.Value; } }

        private string VecUrl()
        {
            string u = (cfgVecUrl == null || cfgVecUrl.Value == null) ? "" : cfgVecUrl.Value.Trim();
            return u.Length == 0 ? VecDefUrl : u;
        }

        private string VecModel()
        {
            string m = (cfgVecModel == null || cfgVecModel.Value == null) ? "" : cfgVecModel.Value.Trim();
            return m.Length == 0 ? VecDefModel : m;
        }

        private string VecKey()
        {
            return (cfgVecKey == null || cfgVecKey.Value == null) ? "" : cfgVecKey.Value.Trim();
        }

        // ================= 存取 =================

        private string VecPath()
        {
            return Path.Combine(DataRoot, "vectors.json");
        }

        private void VecLoad()
        {
            if (vecLoaded) return;
            vecLoaded = true;
            try
            {
                if (!File.Exists(VecPath())) return;
                JObject o = JObject.Parse(File.ReadAllText(VecPath(), Encoding.UTF8));
                JArray arr = o["items"] as JArray;
                if (arr == null) return;
                for (int i = 0; i < arr.Count; i++)
                {
                    JArray it = arr[i] as JArray;
                    if (it == null || it.Count < 5) continue;
                    VecItem v = new VecItem();
                    v.id = (string)it[0];
                    v.scope = (string)it[1];
                    v.text = (string)it[2];
                    v.at = (it[3] == null) ? 0L : (long)it[3];
                    v.vec = (string)it[4];
                    if (v.id == null || v.vec == null) continue;
                    vecItems.Add(v);
                }
            }
            catch (Exception e)
            {
                DiagWarn("向量", "索引读不出来，这次当空 · " + e.Message);
            }
        }

        private void VecSave()
        {
            try
            {
                JArray arr = new JArray();
                for (int i = 0; i < vecItems.Count; i++)
                {
                    VecItem v = vecItems[i];
                    JArray it = new JArray();
                    it.Add(v.id);
                    it.Add(v.scope);
                    it.Add(v.text);
                    it.Add(v.at);
                    it.Add(v.vec);
                    arr.Add(it);
                }
                JObject o = new JObject();
                o["dim"] = vecDim;
                o["items"] = arr;
                WriteJsonAtomic(VecPath(), o.ToString());
            }
            catch (Exception e)
            {
                Logger.LogWarning("[AICHAT] save vectors: " + e.Message);
            }
        }

        private VecItem VecFind(string id)
        {
            for (int i = 0; i < vecItems.Count; i++)
                if (vecItems[i].id == id) return vecItems[i];
            return null;
        }

        private int VecCountScope(string scope)
        {
            int n = 0;
            for (int i = 0; i < vecItems.Count; i++) if (vecItems[i].scope == scope) n++;
            return n;
        }

        // ================= 编码 / 相似度 =================

        private static string VecToB64(float[] v)
        {
            byte[] b = new byte[v.Length * 4];
            Buffer.BlockCopy(v, 0, b, 0, b.Length);
            return Convert.ToBase64String(b);
        }

        private static float[] VecFromB64(string s)
        {
            try
            {
                byte[] b = Convert.FromBase64String(s);
                float[] v = new float[b.Length / 4];
                Buffer.BlockCopy(b, 0, v, 0, v.Length * 4);
                return v;
            }
            catch { return null; }
        }

        // 归一化：Gemini 返回的不是单位向量，自己除一遍，余弦就退化成点积
        private static void VecNormalize(float[] v)
        {
            if (v == null || v.Length == 0) return;
            double s = 0;
            for (int i = 0; i < v.Length; i++) s += v[i] * (double)v[i];
            s = Math.Sqrt(s);
            if (s < 1e-9) return;
            float k = (float)(1.0 / s);
            for (int i = 0; i < v.Length; i++) v[i] *= k;
        }

        private static float VecDot(float[] a, float[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return -1f;
            float s = 0f;
            for (int i = 0; i < a.Length; i++) s += a[i] * b[i];
            return s;
        }

        // 内容指纹：文本没变就不用重算向量
        private static string VecHash(string text)
        {
            uint h = 2166136261u;
            string s = (text == null) ? "" : text;
            for (int i = 0; i < s.Length; i++)
            {
                h ^= s[i];
                h *= 16777619u;
            }
            return h.ToString("x8");
        }

        // ================= 请求 =================

        private bool VecIsGemini()
        {
            string u = VecUrl().ToLower();
            string m = VecModel().ToLower();
            return u.Contains("generativelanguage") || u.Contains("batchembed")
                || u.Contains("aiplatform") || m.Contains("gemini");
        }

        private string VecEndpoint()
        {
            string u = VecUrl();
            string m = VecModel();
            if (VecIsGemini())
            {
                if (u.IndexOf(":batchEmbedContents", StringComparison.OrdinalIgnoreCase) >= 0) return u;
                string b = u.TrimEnd('/');
                int i = b.IndexOf("/models", StringComparison.OrdinalIgnoreCase);
                if (i > 8) b = b.Substring(0, i);
                return b + "/models/" + m + ":batchEmbedContents";
            }
            if (u.EndsWith("/embeddings", StringComparison.OrdinalIgnoreCase)) return u;
            return u.TrimEnd('/') + "/embeddings";
        }

        private IEnumerator VecEmbedCo(List<string> texts, Action<List<float[]>> ok, Action<string> fail)
        {
            string key = VecKey();
            if (key.Length == 0) { if (fail != null) fail("还没填向量 Key"); yield break; }
            if (texts == null || texts.Count == 0) { if (ok != null) ok(new List<float[]>()); yield break; }

            bool gem = VecIsGemini();
            string model = VecModel();
            JObject body = new JObject();
            if (gem)
            {
                JArray reqs = new JArray();
                for (int i = 0; i < texts.Count; i++)
                {
                    JObject r = new JObject();
                    r["model"] = "models/" + model;
                    r["outputDimensionality"] = VecWantDim;
                    JObject c = new JObject();
                    JArray parts = new JArray();
                    JObject p = new JObject();
                    p["text"] = texts[i];
                    parts.Add(p);
                    c["parts"] = parts;
                    r["content"] = c;
                    reqs.Add(r);
                }
                body["requests"] = reqs;
            }
            else
            {
                body["model"] = model;
                JArray input = new JArray();
                for (int i = 0; i < texts.Count; i++) input.Add(texts[i]);
                body["input"] = input;
            }

            string url = VecEndpoint();
            UnityWebRequest req;
            try { req = new UnityWebRequest(url, "POST"); }
            catch (Exception e) { if (fail != null) fail("向量地址不对 · " + e.Message); yield break; }

            req.uploadHandler = new UploadHandlerRaw(Utf8(body.ToString()));
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("Content-Type", "application/json");
            if (gem) req.SetRequestHeader("x-goog-api-key", key);
            else req.SetRequestHeader("Authorization", "Bearer " + key);
            req.timeout = 60;

            yield return req.SendWebRequest();

            string respText = (req.downloadHandler == null) ? "" : req.downloadHandler.text;
            string err = null;
            List<float[]> got = new List<float[]>();
            try
            {
                if (req.isNetworkError || req.isHttpError)
                    err = "HTTP " + req.responseCode + " · " + ParseError(respText);
                else
                {
                    JObject o = JObject.Parse(respText);
                    if (gem)
                    {
                        JArray es = o["embeddings"] as JArray;
                        if (es == null) err = "返回里没有 embeddings";
                        else
                            for (int i = 0; i < es.Count; i++)
                            {
                                JArray vals = es[i]["values"] as JArray;
                                if (vals == null) { got.Add(null); continue; }
                                float[] v = new float[vals.Count];
                                for (int k = 0; k < vals.Count; k++) v[k] = (float)vals[k];
                                VecNormalize(v);
                                got.Add(v);
                            }
                    }
                    else
                    {
                        JArray data = o["data"] as JArray;
                        if (data == null) err = "返回里没有 data";
                        else
                            for (int i = 0; i < data.Count; i++)
                            {
                                JArray vals = data[i]["embedding"] as JArray;
                                if (vals == null) { got.Add(null); continue; }
                                float[] v = new float[vals.Count];
                                for (int k = 0; k < vals.Count; k++) v[k] = (float)vals[k];
                                VecNormalize(v);
                                got.Add(v);
                            }
                    }
                }
            }
            catch (Exception e) { err = e.GetType().Name + ": " + e.Message; }
            try { req.Dispose(); } catch { }

            if (err == null && got.Count > 0 && got[0] != null) vecDim = got[0].Length;
            if (err != null)
            {
                vecStatus = "向量接口失败 · " + err;
                DiagErr("向量", err);
                if (fail != null) fail(err);
                yield break;
            }
            if (ok != null) ok(got);
        }

        // ================= 候选（来自已有记忆条目） =================

        private void VecCollect(string scope, List<string> ids, List<string> texts, List<long> times)
        {
            MemLoad(scope, false);
            VecPush(MemScopeIds(scope, memFacts), memFacts, scope, ids, texts, times);
            VecPush(MemScopeIds(scope, memEpisodes), memEpisodes, scope, ids, texts, times);
            VecPush(MemScopeIds(scope, memShared), memShared, scope, ids, texts, times);
        }

        // 记忆条目本身没有 id，用「scope + 序号 + 内容指纹」当键：
        // 内容变了指纹变，旧向量自然失效并被清掉
        private List<string> MemScopeIds(string scope, List<MemItem> src)
        {
            List<string> l = new List<string>();
            if (src == null) return l;
            for (int i = 0; i < src.Count; i++)
                l.Add(scope + "|" + VecHash(src[i].text));
            return l;
        }

        private void VecPush(List<string> ids, List<MemItem> src, string scope,
            List<string> outIds, List<string> outTexts, List<long> outTimes)
        {
            if (src == null) return;
            for (int i = 0; i < src.Count; i++)
            {
                if (string.IsNullOrEmpty(src[i].text)) continue;
                outIds.Add(ids[i]);
                outTexts.Add(src[i].text);
                outTimes.Add(src[i].at);
            }
        }

        // ================= 召回（发消息前跑一次） =================

        private IEnumerator VecRecallCo(string scope, string query)
        {
            vecLastBlock = "";
            if (!VecOn || string.IsNullOrEmpty(scope) || string.IsNullOrEmpty(query)) yield break;
            if (VecKey().Length == 0) { vecStatus = "还没填向量 Key"; yield break; }
            if (vecBusy) yield break;      // 上一轮还没回来，这轮用旧的（空）

            vecBusy = true;
            VecLoad();

            List<string> ids = new List<string>();
            List<string> texts = new List<string>();
            List<long> times = new List<long>();
            VecCollect(scope, ids, texts, times);

            // 同一 scope 里已失效的条目（记忆被删 / 改写）清掉
            int before = vecItems.Count;
            for (int i = vecItems.Count - 1; i >= 0; i--)
            {
                if (vecItems[i].scope != scope) continue;
                bool alive = false;
                for (int k = 0; k < ids.Count; k++) if (ids[k] == vecItems[i].id) { alive = true; break; }
                if (!alive) vecItems.RemoveAt(i);
            }
            if (vecItems.Count != before) VecSave();

            List<int> missing = new List<int>();
            for (int i = 0; i < ids.Count; i++)
                if (VecFind(ids[i]) == null) missing.Add(i);

            int take = Mathf.Min(missing.Count, 60);
            List<string> batch = new List<string>();
            batch.Add(query);
            for (int i = 0; i < take; i++) batch.Add(texts[missing[i]]);

            List<float[]> vecs = null;
            string err = null;
            yield return VecEmbedCo(batch, delegate (List<float[]> v) { vecs = v; },
                delegate (string e) { err = e; });
            vecBusy = false;
            if (err != null || vecs == null || vecs.Count != batch.Count)
            {
                if (err == null) vecStatus = "向量返回条数不对";
                yield break;
            }

            for (int i = 0; i < take; i++)
            {
                int ci = missing[i];
                VecItem it = new VecItem();
                it.id = ids[ci];
                it.scope = scope;
                it.text = texts[ci];
                it.at = times[ci];
                it.vec = VecToB64(vecs[i + 1]);
                vecItems.Add(it);
            }
            // 一个 scope 别无限长
            int drop = VecCountScope(scope) - VecMaxItemsPerScope;
            if (drop > 0)
            {
                List<VecItem> mine = new List<VecItem>();
                for (int i = 0; i < vecItems.Count; i++) if (vecItems[i].scope == scope) mine.Add(vecItems[i]);
                mine.Sort(delegate (VecItem a, VecItem b) { return a.at.CompareTo(b.at); });
                for (int i = 0; i < drop && i < mine.Count; i++) vecItems.Remove(mine[i]);
            }
            if (take > 0 || drop > 0) VecSave();

            float[] q = vecs[0];
            if (q == null) { vecStatus = "查询向量算不出来"; yield break; }

            // 已经被「记得的事 / 最近聊过的」直接塞进提示词的，别再重复一遍
            HashSet<string> shown = new HashSet<string>();
            List<MemItem> f5 = MemTop(memFacts, query, 5);
            List<MemItem> e4 = MemTop(memEpisodes, query, 4);
            List<MemItem> s4 = MemTop(memShared, query, 4);
            for (int i = 0; i < f5.Count; i++) shown.Add(f5[i].text);
            for (int i = 0; i < e4.Count; i++) shown.Add(e4[i].text);
            for (int i = 0; i < s4.Count; i++) shown.Add(s4[i].text);

            float min = (cfgVecMin == null) ? 0.55f : Mathf.Clamp(cfgVecMin.Value, 0f, 0.99f);
            int topK = (cfgVecTopK == null) ? 4 : Mathf.Clamp(cfgVecTopK.Value, 1, 10);

            List<VecItem> hits = new List<VecItem>();
            List<float> scores = new List<float>();
            for (int i = 0; i < vecItems.Count; i++)
            {
                VecItem it = vecItems[i];
                if (it.scope != scope || shown.Contains(it.text)) continue;
                float[] v = VecFromB64(it.vec);
                float sc = VecDot(q, v);
                if (sc < min) continue;
                int pos = hits.Count;
                for (int k = 0; k < scores.Count; k++) if (sc > scores[k]) { pos = k; break; }
                hits.Insert(pos, it);
                scores.Insert(pos, sc);
                if (hits.Count > topK) { hits.RemoveAt(hits.Count - 1); scores.RemoveAt(scores.Count - 1); }
            }

            int idxCnt = VecCountScope(scope);
            if (hits.Count == 0)
            {
                vecStatus = "这一轮没有相关的往事（候选 " + ids.Count + " 条 · 已索引 "
                          + idxCnt + " 条）";
                VecRecordHistory(scope, query, ids.Count, idxCnt, min, null, null);
                Logger.LogInfo("[VEC] no hit · cand=" + ids.Count + " idx=" + idxCnt
                    + " shown=" + shown.Count + " min=" + min.ToString("F2"));
                yield break;
            }

            StringBuilder sb = new StringBuilder();
            sb.Append("\n【忽然想起来的往事】\n");
            for (int i = 0; i < hits.Count; i++)
                sb.Append("- ").Append(hits[i].text).Append('\n');
            sb.Append("（这些是背景，别提「记忆」两个字，自然带过就行）\n");
            vecLastBlock = sb.ToString();
            vecStatus = "召回 " + hits.Count + " 条 · 最高 " + scores[0].ToString("F2");
            VecRecordHistory(scope, query, ids.Count, idxCnt, min, hits, scores);
            Logger.LogInfo("[VEC] recall " + hits.Count + " / cand=" + ids.Count
                + " idx=" + idxCnt + " top=" + scores[0].ToString("F2") + " scope=" + scope);
        }

        // 索引条数（界面显示用）
        private int VecCountAll()
        {
            VecLoad();
            return vecItems.Count;
        }

        private string VecBrief()
        {
            if (!VecOn) return "未开启";
            if (VecKey().Length == 0) return "未配置";
            return VecModel() + " · " + VecCountAll() + " 条";
        }
    }
}
