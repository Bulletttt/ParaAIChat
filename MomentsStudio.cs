// MomentsStudio.cs —— 独立「片场」App（page = 36）& 朋友圈 3D 虚拟片场多机位随机池系统
// 核心功能：
// 1) 8 大精细标签：food(干饭/厨房)、computer(电脑/书桌)、sit(坐姿休闲)、weather(天气/风景)、
//    street(出门/街拍)、hobby(兴趣/才艺)、home(宅家/客厅)、selfie(自拍/穿搭)；
// 2) 同一标签下支持收录无限个不同地点/视角的机位，市民发朋友圈时自动从对应标签池中随机抽签；
// 3) 每个机位支持三种拍摄模式：0=站姿摆拍 / 1=坐姿摆拍(含动态身高 refHeight 补偿) / 2=纯空镜(不放人物)；
// 4) 完美兼容游戏自带「拍照模式」自由视角：在拍照模式下摆好构图与坐姿/站姿，按 F7 点「+ 收录当前镜头」
//    即可 1:1 锁定相机坐标、角度、焦距及镜头前市民精确落点；发动态时单帧借位摆 Pose 拍完同一帧瞬间归位。

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        private class StudioSpot
        {
            public string id = "";
            public string tag = "food";      // 8 大标签之一
            public string name = "";         // 自定义机位名（如：我家灶台 / 二楼阳台晚霞）
            public int mode = 0;             // 0=站姿摆拍 / 1=坐姿摆拍 / 2=纯空镜(不放人)
            public Vector3 camPos = Vector3.zero;
            public Vector3 camFwd = Vector3.forward;
            public Vector3 camEuler = Vector3.zero;
            public bool hasExactCam = false;
            public float camFov = 50f;
            public Vector3 charPos = Vector3.zero;
            public Vector3 charFwd = Vector3.back;
            public float refHeight = 1.70f;  // 标点时镜头前参考市民身高（用于兼容高矮动态身高滑块）
            public ulong poseAnimGuid = 0UL; // 标点时自动捕获镜头前市民正在播放的动画 GUID（如坐椅子/拍照模式自选动作）
            public string savedAt = "";
            public string thumbFile = "";    // 标点时自动拍下的缩略图文件名（studio_thumbs/ 下）
        }

        private static readonly string[] StudioTagKeys = new string[]
        {
            "food", "computer", "sit", "weather", "street", "hobby", "home", "selfie"
        };

        private static readonly string[] StudioTagLabels = new string[]
        {
            "干饭/厨房", "电脑/书桌", "坐姿休闲", "天气/风景", "出门/街拍", "兴趣/才艺", "宅家/客厅", "自拍/穿搭"
        };

        private static readonly string[] StudioModeLabels = new string[]
        {
            "人物打卡", "纯空镜"
        };

        private readonly List<StudioSpot> studioSpotList = new List<StudioSpot>();
        private bool studioSpotsLoaded = false;
        private int studioFrom = 0;
        private int studioAddTagIdx = 0;
        private int studioAddModeIdx = 0;
        private string studioAddNameBuf = "";
        private string studioFilterTag = "all";
        private Vector2 studioScroll = Vector2.zero;
        private Texture2D studioPreviewTex = null;
        private string studioPreviewLabel = "";
        private string studioStatusMsg = "";
        private readonly Dictionary<string, Texture2D> studioThumbCache = new Dictionary<string, Texture2D>();

        private string StudioThumbsDir()
        {
            string d = Path.Combine(DataRoot, "studio_thumbs");
            try { if (!Directory.Exists(d)) Directory.CreateDirectory(d); } catch { }
            return d;
        }

        private Texture2D StudioGetThumbTex(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return null;
            Texture2D tex;
            if (studioThumbCache.TryGetValue(fileName, out tex)) return tex;
            try
            {
                string full = Path.Combine(StudioThumbsDir(), fileName);
                if (!File.Exists(full)) { studioThumbCache[fileName] = null; return null; }
                byte[] bytes = File.ReadAllBytes(full);
                Texture2D t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (ImageConversion.LoadImage(t, bytes))
                {
                    studioThumbCache[fileName] = t;
                    return t;
                }
                Destroy(t);
            }
            catch { }
            studioThumbCache[fileName] = null;
            return null;
        }

        // 标点瞬间顺手拍一张 256×192 缩略图留档，让每个片场机位在列表里一目了然！
        private void StudioCaptureSpotThumb(StudioSpot sp)
        {
            if (sp == null) return;
            GameObject camGo = null;
            RenderTexture rt = null;
            try
            {
                const int W = 256, H = 192;
                camGo = new GameObject("AIChatSpotThumbCam");
                Camera cam = camGo.AddComponent<Camera>();
                cam.enabled = false;
                cam.nearClipPlane = 0.06f;
                cam.farClipPlane = 300f;
                cam.clearFlags = CameraClearFlags.Skybox;
                Camera main = Camera.main;
                if (main != null) cam.cullingMask = main.cullingMask;
                cam.transform.position = sp.camPos;
                if (sp.hasExactCam)
                {
                    cam.transform.eulerAngles = sp.camEuler;
                    cam.fieldOfView = Mathf.Clamp(sp.camFov, 22f, 75f);
                }
                else
                {
                    cam.transform.forward = sp.camFwd;
                    cam.fieldOfView = 50f;
                }
                rt = RenderTexture.GetTemporary(W, H, 24);
                cam.targetTexture = rt;
                cam.Render();
                RenderTexture prev = RenderTexture.active;
                RenderTexture.active = rt;
                Texture2D tex = new Texture2D(W, H, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, W, H), 0, 0);
                tex.Apply();
                RenderTexture.active = prev;

                byte[] png = ImgEncodePng(tex);
                if (png != null && png.Length > 512)
                {
                    string fn = "spot_" + sp.id + ".png";
                    File.WriteAllBytes(Path.Combine(StudioThumbsDir(), fn), png);
                    sp.thumbFile = fn;
                    studioThumbCache[fn] = tex;
                }
                else
                {
                    Destroy(tex);
                }
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] spot thumb: " + e.Message); }
            finally
            {
                if (camGo != null)
                {
                    try { Camera c2 = camGo.GetComponent<Camera>(); if (c2 != null) c2.targetTexture = null; Destroy(camGo); }
                    catch { }
                }
                if (rt != null) { try { rt.Release(); } catch { } RenderTexture.ReleaseTemporary(rt); }
            }
        }

        // 缓存从 Setting.Animations 扫描出的站姿 / 坐姿拍照动作池
        private readonly Dictionary<string, List<ulong>> studioPosePool = new Dictionary<string, List<ulong>>();
        private readonly List<ulong> studioSitPoses = new List<ulong>();
        private readonly List<ulong> studioComputerPoses = new List<ulong>();
        private bool studioPosesScanned = false;
        private string studioLoadedSaveKey = "";

        // 按当前游戏存档隔离片场机位（不同存档建筑与世界坐标完全不同，必须独立存放！）
        private string StudioCurrentSaveKey()
        {
            try
            {
                SavedGameManager sgm = SavedGameManager.Instance;
                if (sgm != null && sgm.CurrentSavedGameGUID != 0UL)
                    return "save_" + sgm.CurrentSavedGameGUID.ToString();
            }
            catch { }
            try
            {
                TownManager tm = TownManager.Instance;
                if (tm != null && tm.CurrentTownGUID != 0UL)
                    return "town_" + tm.CurrentTownGUID.ToString();
            }
            catch { }
            return "default";
        }

        private string StudioCurrentSaveLabel()
        {
            try
            {
                SavedGameManager sgm = SavedGameManager.Instance;
                if (sgm != null && sgm.CurrentSavedGame != null)
                {
                    object sg = sgm.CurrentSavedGame;
                    PropertyInfo pn = sg.GetType().GetProperty("Name") ?? sg.GetType().GetProperty("SavedGameName");
                    if (pn != null)
                    {
                        string nm = pn.GetValue(sg, null) as string;
                        if (!string.IsNullOrEmpty(nm)) return nm;
                    }
                }
            }
            catch { }
            return "";
        }

        private string StudioSpotsPath()
        {
            return Path.Combine(DataRoot, "studio_spots_" + StudioCurrentSaveKey() + ".json");
        }

        private static string StudioTagLabelOf(string key)
        {
            for (int i = 0; i < StudioTagKeys.Length; i++)
                if (StudioTagKeys[i] == key) return StudioTagLabels[i];
            return key;
        }

        private void OpenStudioApp(int fromPage)
        {
            studioFrom = fromPage;
            studioStatusMsg = "";
            studioScroll = Vector2.zero;
            StudioLoadSpots();
            page = 36;
        }

        private void StudioLoadSpots()
        {
            string curKey = StudioCurrentSaveKey();
            if (studioSpotsLoaded && studioLoadedSaveKey == curKey) return;
            bool switched = !string.IsNullOrEmpty(studioLoadedSaveKey) && studioLoadedSaveKey != curKey;
            studioSpotsLoaded = true;
            studioLoadedSaveKey = curKey;
            studioSpotList.Clear();
            if (switched)
            {
                if (studioPreviewTex != null) { try { Destroy(studioPreviewTex); } catch { } studioPreviewTex = null; }
                studioPreviewLabel = "";
                studioStatusMsg = "";
            }
            try
            {
                string p = StudioSpotsPath();
                // 首次升级按存档隔离：若当前存档尚未建档，且存在旧版全局 studio_spots.json，自动迁移归属到当前存档并备份旧文件，避免串档！
                if (!File.Exists(p) && curKey != "default")
                {
                    string legacy = Path.Combine(DataRoot, "studio_spots.json");
                    if (File.Exists(legacy))
                    {
                        try
                        {
                            File.Copy(legacy, p, false);
                            string bak = Path.Combine(DataRoot, "studio_spots.legacy.bak");
                            if (File.Exists(bak)) File.Delete(bak);
                            File.Move(legacy, bak);
                            Logger.LogInfo("[AICHAT] migrated legacy studio_spots.json -> " + Path.GetFileName(p));
                        }
                        catch { }
                    }
                }
                if (!File.Exists(p)) return;
                string raw = File.ReadAllText(p, Encoding.UTF8).Trim();
                if (raw.Length == 0) return;

                if (raw.StartsWith("["))
                {
                    JArray arr = JArray.Parse(raw);
                    for (int i = 0; i < arr.Count; i++)
                    {
                        JObject jo = arr[i] as JObject;
                        if (jo == null) continue;
                        studioSpotList.Add(StudioParseSpotObj(jo, ""));
                    }
                }
                else
                {
                    // 兼容上一版单字典格式，自动迁移到多机位列表
                    JObject root = JObject.Parse(raw);
                    foreach (JProperty prop in root.Properties())
                    {
                        JObject jo = prop.Value as JObject;
                        if (jo == null) continue;
                        string mapped = prop.Name;
                        if (mapped == "work") mapped = "computer";
                        else if (mapped == "social") mapped = "street";
                        studioSpotList.Add(StudioParseSpotObj(jo, mapped));
                    }
                }
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] load studio_spots: " + e.Message); }
        }

        private static StudioSpot StudioParseSpotObj(JObject jo, string fallbackTag)
        {
            StudioSpot sp = new StudioSpot();
            sp.id = jo["id"] != null ? (string)jo["id"] : Guid.NewGuid().ToString("N").Substring(0, 8);
            sp.tag = jo["tag"] != null ? (string)jo["tag"] : (string.IsNullOrEmpty(fallbackTag) ? "selfie" : fallbackTag);
            sp.name = jo["name"] != null ? (string)jo["name"] : StudioTagLabelOf(sp.tag);
            sp.mode = jo["mode"] != null ? ((int)jo["mode"] == 2 ? 1 : 0) : 0; // 0=人物打卡 / 1=纯空镜（兼容旧版 mode=2）
            sp.camPos = StudioReadVec3(jo["camPos"], Vector3.zero);
            sp.camFwd = StudioReadVec3(jo["camFwd"], Vector3.forward);
            sp.camEuler = StudioReadVec3(jo["camEuler"], Vector3.zero);
            sp.hasExactCam = jo["hasExactCam"] != null && (bool)jo["hasExactCam"];
            sp.camFov = jo["camFov"] != null ? (float)jo["camFov"] : 50f;
            sp.charPos = StudioReadVec3(jo["charPos"], Vector3.zero);
            sp.charFwd = StudioReadVec3(jo["charFwd"], Vector3.back);
            sp.refHeight = jo["refHeight"] != null ? Mathf.Clamp((float)jo["refHeight"], 0.8f, 2.8f) : 1.70f;
            sp.poseAnimGuid = jo["poseAnimGuid"] != null ? (ulong)jo["poseAnimGuid"] : 0UL;
            sp.savedAt = jo["savedAt"] != null ? (string)jo["savedAt"] : "";
            sp.thumbFile = jo["thumbFile"] != null ? (string)jo["thumbFile"] : "";
            return sp;
        }

        private void StudioSaveSpots()
        {
            try
            {
                JArray arr = new JArray();
                for (int i = 0; i < studioSpotList.Count; i++)
                {
                    StudioSpot sp = studioSpotList[i];
                    JObject jo = new JObject();
                    jo["id"] = sp.id;
                    jo["tag"] = sp.tag;
                    jo["name"] = sp.name;
                    jo["mode"] = sp.mode;
                    jo["camPos"] = StudioWriteVec3(sp.camPos);
                    jo["camFwd"] = StudioWriteVec3(sp.camFwd);
                    jo["camEuler"] = StudioWriteVec3(sp.camEuler);
                    jo["hasExactCam"] = sp.hasExactCam;
                    jo["camFov"] = Math.Round(sp.camFov, 2);
                    jo["charPos"] = StudioWriteVec3(sp.charPos);
                    jo["charFwd"] = StudioWriteVec3(sp.charFwd);
                    jo["refHeight"] = Math.Round(sp.refHeight, 3);
                    if (sp.poseAnimGuid != 0UL) jo["poseAnimGuid"] = sp.poseAnimGuid;
                    jo["savedAt"] = sp.savedAt;
                    if (!string.IsNullOrEmpty(sp.thumbFile)) jo["thumbFile"] = sp.thumbFile;
                    arr.Add(jo);
                }
                File.WriteAllText(StudioSpotsPath(), arr.ToString(), Encoding.UTF8);
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] save studio_spots: " + e.Message); }
        }

        private static JArray StudioWriteVec3(Vector3 v)
        {
            JArray a = new JArray();
            a.Add(Math.Round(v.x, 3));
            a.Add(Math.Round(v.y, 3));
            a.Add(Math.Round(v.z, 3));
            return a;
        }

        private static Vector3 StudioReadVec3(JToken tk, Vector3 defVal)
        {
            JArray a = tk as JArray;
            if (a == null || a.Count < 3) return defVal;
            try { return new Vector3((float)a[0], (float)a[1], (float)a[2]); }
            catch { return defVal; }
        }

        private static float StudioMeasureBodyHeight(Transform tf)
        {
            if (tf == null) return 1.70f;
            Renderer[] rs = tf.GetComponentsInChildren<Renderer>();
            float best = 0f;
            if (rs != null)
            {
                for (int i = 0; i < rs.Length; i++)
                {
                    if (rs[i] == null || !rs[i].enabled) continue;
                    float h = rs[i].bounds.size.y;
                    if (h > best) best = h;
                }
            }
            return best > 0.6f ? best : 1.70f;
        }

        // 收录当前游戏相机（完美支持拍照模式自由视角！）为一条新机位，支持同一标签无限叠加
        private void StudioAddSpotFromMainCam()
        {
            StudioLoadSpots();
            Camera main = Camera.main;
            if (main == null)
            {
                studioStatusMsg = "未找到游戏主相机，请先进存档画面";
                return;
            }
            string tag = StudioTagKeys[Mathf.Clamp(studioAddTagIdx, 0, StudioTagKeys.Length - 1)];
            string tagLabel = StudioTagLabels[Mathf.Clamp(studioAddTagIdx, 0, StudioTagLabels.Length - 1)];
            int mode = Mathf.Clamp(studioAddModeIdx, 0, 1);

            Vector3 cPos = main.transform.position;
            Vector3 cFwd = main.transform.forward;
            Vector3 cEuler = main.transform.eulerAngles;
            float cFov = Mathf.Clamp(main.fieldOfView, 22f, 75f);
            Vector3 hFwd = new Vector3(cFwd.x, 0f, cFwd.z);
            if (hFwd.sqrMagnitude < 0.001f) hFwd = Vector3.forward;
            hFwd.Normalize();

            Vector3 bestCharPos = Vector3.zero;
            Vector3 bestCharFwd = (-hFwd).normalized;
            float refH = 1.70f;
            ulong capturedAnimGuid = 0UL;
            bool matchedActor = false;

            if (mode == 0)
            {
                float bestScore = 999f;
                try
                {
                    for (int i = 0; i < members.Count; i++)
                    {
                        if (members[i] == null) continue;
                        Transform mtf = FindCharacterVisual(members[i]);
                        if (mtf == null) continue;
                        Vector3 to = mtf.position - cPos;
                        float dist = to.magnitude;
                        if (dist < 0.35f || dist > 6.5f) continue;
                        float dot = Vector3.Dot(to.normalized, cFwd.normalized);
                        if (dot < 0.42f) continue;
                        float score = dist * (1.2f - dot);
                        if (score < bestScore)
                        {
                            bestScore = score;
                            bestCharPos = mtf.position;
                            Vector3 mf = mtf.forward; mf.y = 0f;
                            bestCharFwd = (mf.sqrMagnitude > 0.001f) ? mf.normalized : (-hFwd).normalized;
                            refH = StudioMeasureBodyHeight(mtf);
                            capturedAnimGuid = StudioGetCurrentAnimGuid(mtf);
                            matchedActor = true;
                        }
                    }
                }
                catch { }

                if (!matchedActor)
                {
                    Vector3 probe = cPos + hFwd * 1.6f;
                    float groundY = cPos.y - 1.35f;
                    try
                    {
                        if (selected != null)
                        {
                            Transform stf = FindCharacterVisual(selected);
                            if (stf != null) { groundY = stf.position.y; refH = StudioMeasureBodyHeight(stf); }
                        }
                        RaycastHit hit;
                        if (Physics.Raycast(new Vector3(probe.x, cPos.y + 1.2f, probe.z), Vector3.down, out hit, 12f))
                            groundY = hit.point.y;
                    }
                    catch { }
                    bestCharPos = new Vector3(probe.x, groundY, probe.z);
                    bestCharFwd = (-hFwd).normalized;
                }
            }

            int sameCnt = 0;
            for (int i = 0; i < studioSpotList.Count; i++)
                if (studioSpotList[i].tag == tag) sameCnt++;

            string customName = (studioAddNameBuf ?? "").Trim();
            StudioSpot sp = new StudioSpot();
            sp.id = Guid.NewGuid().ToString("N").Substring(0, 8);
            sp.tag = tag;
            sp.name = customName.Length > 0 ? customName : (tagLabel + " #" + (sameCnt + 1));
            sp.mode = mode;
            sp.camPos = cPos;
            sp.camFwd = cFwd.normalized;
            sp.camEuler = cEuler;
            sp.hasExactCam = true;
            sp.camFov = cFov;
            sp.charPos = bestCharPos;
            sp.charFwd = bestCharFwd;
            sp.refHeight = refH;
            sp.poseAnimGuid = capturedAnimGuid;
            sp.savedAt = DateTime.Now.ToString("MM-dd HH:mm");
            StudioCaptureSpotThumb(sp);
            studioSpotList.Insert(0, sp);
            StudioSaveSpots();
            studioAddNameBuf = "";
            studioStatusMsg = "已收录「" + sp.name + "」(" + StudioModeLabels[mode] + ")"
                + (mode == 1 ? " ✓"
                : (matchedActor ? (capturedAnimGuid != 0UL ? " · 已锁住站位与当前动作 ✓" : " · 已精准锁住人物站位 ✓") : " · 已记录前景站位 ✓"));
        }

        // 扫描游戏内置 Setting.Animations，分别归类站姿 Pose、坐姿 Pose、用电脑 Pose（绝不含躺姿！）
        private void StudioEnsurePosesScanned()
        {
            if (studioPosesScanned) return;
            studioPosesScanned = true;
            studioPosePool.Clear();
            studioSitPoses.Clear();
            studioComputerPoses.Clear();
            string[] cats = new string[] { "happy", "wave", "food", "tired", "think", "shy", "angry", "cool" };
            for (int i = 0; i < cats.Length; i++) studioPosePool[cats[i]] = new List<ulong>();

            try
            {
                Setting.Animations animCfg = Settings.Get<Setting.Animations>();
                if (animCfg == null || animCfg.AllAnimations == null) return;
                Setting.AnimationUnit[] list = animCfg.AllAnimations;
                for (int i = 0; i < list.Length; i++)
                {
                    Setting.AnimationUnit u = list[i];
                    if (u == null || u.AnimationAsset == 0UL || string.IsNullOrEmpty(u.DisplayName)) continue;
                    string low = u.DisplayName.ToLowerInvariant();
                    // 严格屏蔽移动、躺卧睡觉、如厕洗澡与过渡动画
                    if (low.Contains("walk") || low.Contains("run") || low.Contains("crawl")
                        || low.Contains("death") || low.Contains("die") || low.Contains("sleep")
                        || low.Contains("lay") || low.Contains("lie") || low.Contains("bed")
                        || low.Contains("toilet") || low.Contains("shower") || low.Contains("bath")
                        || low.Contains("transition") || low.Contains("enter") || low.Contains("exit"))
                        continue;

                    if (low.Contains("computer") || low.Contains("type") || low.Contains("typing") || low.Contains("keyboard") || low.Contains("laptop"))
                    {
                        studioComputerPoses.Add(u.AnimationAsset);
                        continue;
                    }
                    if (low.Contains("sit") || low.Contains("chair") || low.Contains("sofa") || low.Contains("couch"))
                    {
                        studioSitPoses.Add(u.AnimationAsset);
                        continue;
                    }

                    if (low.Contains("happy") || low.Contains("cheer") || low.Contains("laugh") || low.Contains("celebrat") || low.Contains("joy") || low.Contains("excited") || low.Contains("clap"))
                        studioPosePool["happy"].Add(u.AnimationAsset);
                    if (low.Contains("wave") || low.Contains("greet") || low.Contains("hello"))
                        studioPosePool["wave"].Add(u.AnimationAsset);
                    if (low.Contains("eat") || low.Contains("drink") || low.Contains("taste") || low.Contains("sip") || low.Contains("cook") || low.Contains("yum"))
                        studioPosePool["food"].Add(u.AnimationAsset);
                    if (low.Contains("tired") || low.Contains("yawn") || low.Contains("exhaust") || low.Contains("sigh") || low.Contains("bored") || low.Contains("sad"))
                        studioPosePool["tired"].Add(u.AnimationAsset);
                    if (low.Contains("think") || low.Contains("curious") || low.Contains("wonder") || low.Contains("read") || low.Contains("phone"))
                        studioPosePool["think"].Add(u.AnimationAsset);
                    if (low.Contains("shy") || low.Contains("flirt") || low.Contains("blush") || low.Contains("embarrass") || low.Contains("love"))
                        studioPosePool["shy"].Add(u.AnimationAsset);
                    if (low.Contains("angry") || low.Contains("annoy") || low.Contains("mad") || low.Contains("frustrat") || low.Contains("grumpy"))
                        studioPosePool["angry"].Add(u.AnimationAsset);
                    if (low.Contains("confident") || low.Contains("proud") || low.Contains("pose") || low.Contains("smug") || low.Contains("idle"))
                        studioPosePool["cool"].Add(u.AnimationAsset);
                }
                Logger.LogInfo("[AICHAT] studio poses scanned: sit=" + studioSitPoses.Count + " pc=" + studioComputerPoses.Count);
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] scan studio poses: " + e.Message); }
        }

        private ulong StudioPickPoseAnim(string poseTag, int spotMode, string sceneTag)
        {
            StudioEnsurePosesScanned();
            if (spotMode == 1)
            {
                if (sceneTag == "computer" && studioComputerPoses.Count > 0)
                    return studioComputerPoses[UnityEngine.Random.Range(0, studioComputerPoses.Count)];
                if (studioSitPoses.Count > 0)
                    return studioSitPoses[UnityEngine.Random.Range(0, studioSitPoses.Count)];
            }
            string tag = string.IsNullOrEmpty(poseTag) ? "happy" : poseTag.Trim().ToLowerInvariant();
            List<ulong> list;
            if (!studioPosePool.TryGetValue(tag, out list) || list.Count == 0)
            {
                if (!studioPosePool.TryGetValue("happy", out list) || list.Count == 0)
                    studioPosePool.TryGetValue("cool", out list);
            }
            if (list == null || list.Count == 0) return 0UL;
            return list[UnityEngine.Random.Range(0, list.Count)];
        }

        // 根据正文内容兜底推断 8 大片场标签
        private static string StudioInferScene(string rawScene, string rawShot, string text)
        {
            string sc = (rawScene ?? "").Trim().ToLowerInvariant();
            if (sc == "none") return "none";
            if (sc == "work") sc = "computer";
            if (sc == "social") sc = "street";
            for (int i = 0; i < StudioTagKeys.Length; i++)
                if (StudioTagKeys[i] == sc) return sc;

            string sh = (rawShot ?? "").Trim().ToLowerInvariant();
            if (sh == "none") return "none";

            string t = text ?? "";
            if (t.Contains("吃") || t.Contains("面") || t.Contains("饭") || t.Contains("咖啡") || t.Contains("奶茶")
                || t.Contains("做菜") || t.Contains("厨房") || t.Contains("外卖") || t.Contains("甜品") || t.Contains("宵夜") || t.Contains("辣油"))
                return "food";
            if (t.Contains("电脑") || t.Contains("键盘") || t.Contains("打游戏") || t.Contains("加班") || t.Contains("代码")
                || t.Contains("作业") || t.Contains("PPT") || t.Contains("工作") || t.Contains("书桌") || t.Contains("赶稿"))
                return "computer";
            if (t.Contains("沙发") || t.Contains("坐") || t.Contains("发呆") || t.Contains("看书") || t.Contains("摸鱼") || t.Contains("歇会"))
                return "sit";
            if (t.Contains("天气") || t.Contains("晚霞") || t.Contains("太阳") || t.Contains("下雨") || t.Contains("风")
                || t.Contains("云") || t.Contains("月亮") || t.Contains("日落") || t.Contains("晴"))
                return "weather";
            if (t.Contains("画画") || t.Contains("弹琴") || t.Contains("健身") || t.Contains("吉他") || t.Contains("手工") || t.Contains("看展") || t.Contains("练歌"))
                return "hobby";
            if (t.Contains("出门") || t.Contains("逛街") || t.Contains("散步") || t.Contains("朋友") || t.Contains("约会") || t.Contains("聚会") || t.Contains("街"))
                return "street";
            if (sh == "selfie") return "selfie";
            return "home";
        }

        private static string StudioInferPose(string rawPose, string text)
        {
            string p = (rawPose ?? "").Trim().ToLowerInvariant();
            if (p == "happy" || p == "wave" || p == "food" || p == "tired" || p == "think" || p == "shy" || p == "angry" || p == "cool")
                return p;
            string t = text ?? "";
            if (t.Contains("累") || t.Contains("困") || t.Contains("摸鱼") || t.Contains("加班") || t.Contains("不想")) return "tired";
            if (t.Contains("气") || t.Contains("无语") || t.Contains("烦") || t.Contains("离谱")) return "angry";
            if (t.Contains("害羞") || t.Contains("心动") || t.Contains("脸红")) return "shy";
            if (t.Contains("香") || t.Contains("好吃") || t.Contains("面") || t.Contains("饭") || t.Contains("咖啡")) return "food";
            if (t.Contains("想") || t.Contains("思考") || t.Contains("发呆") || t.Contains("电脑")) return "think";
            return "happy";
        }

        // 从同一标签的多机位池里随机抽选 1 个机位
        private StudioSpot StudioPickRandomSpot(string sceneKey)
        {
            StudioLoadSpots();
            List<StudioSpot> cands = new List<StudioSpot>();
            for (int i = 0; i < studioSpotList.Count; i++)
                if (studioSpotList[i].tag == sceneKey) cands.Add(studioSpotList[i]);
            if (cands.Count > 0)
                return cands[UnityEngine.Random.Range(0, cands.Count)];
            return null;
        }

        // 读取角色当前正在播放的动画资产 GUID（例如坐椅子 HumanSittingOnChairAnimation 或拍照模式里选的任意动作）
        private object StudioGetCharAnimator(Transform tf)
        {
            if (tf == null) return null;
            try
            {
                Component cv = tf.GetComponent("CharacterVisual");
                if (cv == null) cv = tf.GetComponentInChildren(typeof(CharacterVisual));
                if (cv == null) return null;
                PropertyInfo pAnim = cv.GetType().GetProperty("CharacterAnimator");
                return (pAnim != null) ? pAnim.GetValue(cv, null) : null;
            }
            catch { return null; }
        }

        private ulong StudioGetCurrentAnimGuid(Transform tf)
        {
            try
            {
                object charAnim = StudioGetCharAnimator(tf);
                if (charAnim == null) return 0UL;
                PropertyInfo pCur = charAnim.GetType().GetProperty("CurrentlyPlayingAnimationGUID");
                if (pCur == null) return 0UL;
                object val = pCur.GetValue(charAnim, null);
                return (val is ulong) ? (ulong)val : 0UL;
            }
            catch { return 0UL; }
        }

        private object StudioGetAnimancer(object charAnim)
        {
            if (charAnim == null) return null;
            try
            {
                FieldInfo fAn = charAnim.GetType().GetField("_animancer", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
                return (fAn != null) ? fAn.GetValue(charAnim) : null;
            }
            catch { return null; }
        }

        private object StudioGetCurrentAnimancerState(object animancer)
        {
            if (animancer == null) return null;
            try
            {
                PropertyInfo pStates = animancer.GetType().GetProperty("States");
                object states = (pStates != null) ? pStates.GetValue(animancer, null) : null;
                if (states == null) return null;
                PropertyInfo pCur = states.GetType().GetProperty("Current");
                return (pCur != null) ? pCur.GetValue(states, null) : null;
            }
            catch { return null; }
        }

        private void StudioEvalAnimancer(object animancer, Transform tf)
        {
            bool evaluated = false;
            try
            {
                if (animancer != null)
                {
                    MethodInfo mEval1 = animancer.GetType().GetMethod("Evaluate", new Type[] { typeof(float) });
                    if (mEval1 != null) { mEval1.Invoke(animancer, new object[] { 0.016f }); evaluated = true; }
                    MethodInfo mEval0 = animancer.GetType().GetMethod("Evaluate", Type.EmptyTypes);
                    if (mEval0 != null) { mEval0.Invoke(animancer, null); evaluated = true; }
                }
            }
            catch { }
            if (!evaluated && tf != null)
            {
                try
                {
                    Animator ua = tf.GetComponentInChildren<Animator>();
                    if (ua != null) ua.Update(0.016f);
                }
                catch { }
            }
        }

        private bool StudioPlayAnimImmediate(object charAnim, Transform tf, ulong animGuid, float playSpeed, float normTime)
        {
            if (charAnim == null || animGuid == 0UL || tf == null) return false;
            try
            {
                try
                {
                    MethodInfo mUnscaled = charAnim.GetType().GetMethod("SetModeTimeToUnscaled", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (mUnscaled != null) mUnscaled.Invoke(charAnim, null);
                }
                catch { }
                Animator ua = tf.GetComponentInChildren<Animator>();
                if (ua != null) ua.cullingMode = AnimatorCullingMode.AlwaysAnimate;

                MethodInfo mPlay = charAnim.GetType().GetMethod("PlayAnimation");
                if (mPlay == null) return false;
                object state = mPlay.Invoke(charAnim, new object[] { animGuid, null, 0f, playSpeed });
                if (state != null && normTime >= 0f)
                {
                    PropertyInfo pNorm = state.GetType().GetProperty("NormalizedTime");
                    if (pNorm != null && pNorm.CanWrite) pNorm.SetValue(state, normTime, null);
                }
                object animancer = StudioGetAnimancer(charAnim);
                StudioEvalAnimancer(animancer, tf);
                Logger.LogInfo("[AICHAT] studio clone pose guid=" + animGuid + " stateOk=" + (state != null) + " anOk=" + (animancer != null));
                return state != null;
            }
            catch (Exception e)
            {
                Logger.LogWarning("[AICHAT] studio pose play err: " + e.Message);
                return false;
            }
        }

        // 严格复刻 Paralives 官方拍照模式（UpdatePhotoMode）的替身克隆机制：
        // - 用 CharacterManager.Instance.CharacterPrefab 实例化一个干净的 IsFakePhotoModeModel 替身
        // - 没有任何活人 Layer 1/2/3 动态动作覆盖，Layer 0 坐姿/摆拍动作 100% 生效
        // - 完全不移动、不修改活人市民，彻底杜绝沉地板/洗澡卡死/打断行动！
        private CharacterVisual StudioSpawnPhotoClone(AssetCharacter c, CharacterVisual srcVisual, Vector3 pos, Quaternion rot)
        {
            if (c == null || srcVisual == null || srcVisual.Mesh == null) return null;
            CharacterManager cm = CharacterManager.Instance;
            if (cm == null || cm.CharacterPrefab == null) return null;
            try
            {
                CharacterVisual fake = UnityEngine.Object.Instantiate<CharacterVisual>(cm.CharacterPrefab);
                fake.transform.position = pos;
                fake.transform.rotation = rot;
                fake.CharacterGUID = c.GUID;
                fake.SetMesh(srcVisual.Mesh);
                if (srcVisual.TextureDictionary != null)
                {
                    foreach (KeyValuePair<string, Texture> kv in srcVisual.TextureDictionary)
                        fake.SetSkinTexture(kv.Key, kv.Value);
                }
                if (srcVisual.StandaloneMeshObjects != null)
                {
                    for (int i = 0; i < srcVisual.StandaloneMeshObjects.Count; i++)
                        if (srcVisual.StandaloneMeshObjects[i] != null)
                            fake.AddPhotoModeStandaloneItem(srcVisual.StandaloneMeshObjects[i]);
                }
                fake.RootScale = srcVisual.RootScale;
                fake.transform.localScale = srcVisual.transform.localScale;
                fake.IsFakePhotoModeModel = true;
                fake.gameObject.SetActive(true);
                return fake;
            }
            catch (Exception e)
            {
                Logger.LogWarning("[AICHAT] studio clone err: " + e.Message);
                return null;
            }
        }

        private int studioTestCycleIdx = 0;

        private static bool StudioIsSittingPoseGuid(ulong guid)
        {
            if (guid == 0UL) return false;
            if (guid == 646260265042359031UL || guid == 16590693338940945061UL || guid == 10904921270721113111UL
                || guid == 2544137477922770769UL || guid == 6793630580242207499UL || guid == 299956931424394935UL
                || guid == 4064727131966543772UL || guid == 1219970780409476205UL || guid == 16707425128128958366UL
                || guid == 14581698569170731079UL || guid == 7614693587648577122UL || guid == 16733316694024436049UL
                || guid == 4518107804794512185UL || guid == 1380065428662826310UL || guid == 11619637889502249277UL)
                return true;
            try
            {
                AssetManager am = AssetManager.Instance;
                if (am != null)
                {
                    AnimationClip clip = am.GetAnimation(guid, false);
                    if (clip != null && !string.IsNullOrEmpty(clip.name))
                    {
                        string low = clip.name.ToLowerInvariant();
                        if (low.Contains("sit") || low.Contains("chair") || low.Contains("couch")) return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static ulong StudioPickOne(ulong[] arr)
        {
            if (arr == null || arr.Length == 0) return 0UL;
            return arr[UnityEngine.Random.Range(0, arr.Length)];
        }

        // 立刻对官方替身执行 Paralives 的骨骼形变系统（UpdateCharacterBoneDeformations.UpdateBoneDeformation），
        // 保证身高、肩宽、臂长、头身比、脸骨与解限拉杆体型 100% 精准还原，绝不被默认骨架拉扁/拉长！
        private void StudioApplyBoneDeformation(AssetCharacter c, CharacterVisual fakeClone)
        {
            if (c == null || fakeClone == null) return;
            try
            {
                Setting.DeformationSliders sliders = Settings.Get<Setting.DeformationSliders>();
                CharacterDeformationSliderManager mgr = CharacterDeformationSliderManager.Instance;
                if (sliders == null || mgr == null) return;
                UpdateCharacterBoneDeformations ubd = new UpdateCharacterBoneDeformations();
                MethodInfo mDef = typeof(UpdateCharacterBoneDeformations).GetMethod(
                    "UpdateBoneDeformation",
                    BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
                if (mDef != null)
                    mDef.Invoke(ubd, new object[] { c, fakeClone, sliders, mgr });
            }
            catch (Exception e)
            {
                Logger.LogWarning("[AICHAT] studio bone deform err: " + e.Message);
            }
        }

        // 动作导演：严格只选「无实物穿帮、原地不偏心、不穿椅背」的干净官方动作，并返回该动作的峰值帧进度（peakNormTime），
        // 避免踩在 0.0~0.25 的起手过渡帧导致人物还垂着手没摆出动作！
        private ulong StudioPickContextPose(StudioSpot spot, string sceneKey, string poseTag, string postText, out string poseLabel, out float peakNormTime)
        {
            poseLabel = "";
            peakNormTime = 0.52f;
            string t = postText ?? "";
            string sc = (sceneKey ?? "").Trim().ToLowerInvariant();
            string ps = (poseTag ?? "").Trim().ToLowerInvariant();
            bool isSitSpot = (spot != null) && (spot.tag == "sit" || StudioIsSittingPoseGuid(spot.poseAnimGuid));

            if (isSitSpot)
            {
                ulong baseSit = (spot != null && spot.poseAnimGuid != 0UL) ? spot.poseAnimGuid : 646260265042359031UL;
                poseLabel = "机位坐姿";
                peakNormTime = 0.30f;
                return baseSit;
            }

            // 站姿 / 自拍打卡机位：仅用纯肢体无道具动作，精准定格在 0.50~0.55 动作高潮帧！
            if (ps == "shy" || t.Contains("害羞") || t.Contains("心动") || t.Contains("脸红"))
            {
                poseLabel = "害羞摆拍";
                peakNormTime = 0.52f;
                return StudioPickOne(new ulong[] { 17422905722208100349UL, 17020515142848448552UL });
            }
            if (ps == "angry" || t.Contains("气") || t.Contains("无语") || t.Contains("烦") || t.Contains("离谱"))
            {
                poseLabel = "抱臂无语";
                peakNormTime = 0.50f;
                return 13593030803170106748UL; // HumanAngryCrossedArmsAnimation（抱臂姿势最明确）
            }
            if (ps == "tired" || t.Contains("累") || t.Contains("困") || t.Contains("加班") || t.Contains("不想"))
            {
                poseLabel = "犯困伸懒腰";
                peakNormTime = 0.50f;
                return StudioPickOne(new ulong[] { 3807169955318177690UL, 10936332609591986407UL });
            }
            if (ps == "think" || t.Contains("想") || t.Contains("思考") || t.Contains("发呆"))
            {
                poseLabel = "托腮思考";
                peakNormTime = 0.50f;
                return 5591690500744607123UL; // 固定用 HumanThinkAnimation 峰值帧，100% 抬手托腮思考
            }
            if (ps == "wave" || sc == "street" || t.Contains("出门") || t.Contains("逛街") || t.Contains("散步"))
            {
                poseLabel = "随性街拍";
                peakNormTime = 0.52f;
                return StudioPickOne(new ulong[] { 12456616223350112516UL, 10237726659708229392UL, 9170053646980223091UL });
            }
            if (ps == "happy" || sc == "selfie" || t.Contains("开心") || t.Contains("哈哈") || t.Contains("穿搭") || t.Contains("自拍"))
            {
                poseLabel = "自信摆拍";
                peakNormTime = 0.55f;
                return StudioPickOne(new ulong[] { 10237726659708229392UL, 9170053646980223091UL, 1594848343876093295UL });
            }
            if (spot != null && spot.poseAnimGuid != 0UL)
            {
                poseLabel = "机位原定动作";
                peakNormTime = 0.50f;
                return spot.poseAnimGuid;
            }
            poseLabel = "随性站姿";
            peakNormTime = 0.55f;
            return StudioPickOne(new ulong[] { 10672510403667912762UL, 10237726659708229392UL, 9170053646980223091UL });
        }

        private bool CaptureMomentStudioShot(AssetCharacter c, string fileName, string sceneKey, string poseTag, string postText, out Texture2D previewOut)
        {
            StudioSpot picked = StudioPickRandomSpot(sceneKey);
            string dummyLabel;
            return CaptureMomentStudioShotWithSpot(c, fileName, sceneKey, poseTag, postText, picked, out previewOut, out dummyLabel);
        }

        // 支持指定机位（试拍）或随机抽签机位（发朋友圈）：
        // - 复刻官方拍照模式替身（IsFakePhotoModeModel）摆拍，绝不碰活人，100% 生效且零副作用
        // - 拍照瞬间自动临时隐藏机位旁边的活人市民（含本尊），防止两人重叠穿模！
        private bool CaptureMomentStudioShotWithSpot(AssetCharacter c, string fileName, string sceneKey, string poseTag, string postText, StudioSpot spot, out Texture2D previewOut, out string matchedPoseLabel)
        {
            previewOut = null;
            matchedPoseLabel = "";
            StudioLoadSpots();

            bool emptyScenic = (spot != null && spot.mode == 1);
            Transform tf = null;
            CharacterVisual srcVisual = null;
            Renderer bodyR = null;
            float curH = 1.70f;

            if (!emptyScenic)
            {
                if (CharacterManager.Instance != null && c != null)
                    srcVisual = CharacterManager.Instance.GetLoadedCharacterVisual(c.GUID);
                tf = (srcVisual != null) ? srcVisual.transform : FindCharacterVisual(c);
                if (tf == null) return false;
                Renderer[] rs = tf.GetComponentsInChildren<Renderer>();
                float bestH = 0f;
                if (rs != null)
                {
                    for (int i = 0; i < rs.Length; i++)
                    {
                        if (rs[i] == null || !rs[i].enabled) continue;
                        float h = rs[i].bounds.size.y;
                        if (h > bestH) { bestH = h; bodyR = rs[i]; }
                    }
                }
                // 即使活人正躺在床上睡觉（bounds.size.y 只有 ~0.35m），只要模型已加载，替身依然可以正常坐/站着拍照！
                if (bodyR == null && (srcVisual == null || srcVisual.Mesh == null)) return false;
                curH = (bestH >= 0.7f) ? bestH : 1.70f;
            }

            CharacterVisual fakeClone = null;
            Vector3 origPos = tf != null ? tf.position : Vector3.zero;
            Quaternion origRot = tf != null ? tf.rotation : Quaternion.identity;
            bool moved = false;
            List<Renderer> hiddenBystanders = new List<Renderer>();
            GameObject camGo = null;
            GameObject lightGo = null;
            RenderTexture rt = null;

            try
            {
                // 若有片场机位且需要出镜：优先生成官方拍照模式同款替身（不碰活人、无 Layer 覆盖冲突！）
                if (!emptyScenic && spot != null && tf != null)
                {
                    Vector3 side = Vector3.Cross(Vector3.up, spot.charFwd).normalized;
                    Vector3 targetPos = spot.charPos;
                    if (spot.poseAnimGuid == 0UL) targetPos += side * UnityEngine.Random.Range(-0.06f, 0.06f);
                    Quaternion baseLook = Quaternion.LookRotation(new Vector3(spot.charFwd.x, 0f, spot.charFwd.z).normalized, Vector3.up);
                    float yawJ = (spot.poseAnimGuid != 0UL) ? UnityEngine.Random.Range(-4f, 4f) : UnityEngine.Random.Range(-12f, 12f);
                    Quaternion targetRot = baseLook * Quaternion.Euler(0f, yawJ, 0f);

                    if (srcVisual != null)
                        fakeClone = StudioSpawnPhotoClone(c, srcVisual, targetPos, targetRot);

                    if (fakeClone != null)
                    {
                        float peakNorm;
                        ulong animToPlay = StudioPickContextPose(spot, sceneKey, poseTag, postText, out matchedPoseLabel, out peakNorm);
                        if (animToPlay == 0UL && srcVisual.CharacterAnimator != null)
                            animToPlay = srcVisual.CharacterAnimator.CurrentlyPlayingAnimationGUID;
                        if (animToPlay != 0UL && fakeClone.CharacterAnimator != null)
                            StudioPlayAnimImmediate(fakeClone.CharacterAnimator, fakeClone.transform, animToPlay, 1f, peakNorm);
                        // 极关键：Animancer 烘焙完姿势后，立刻执行一次官方骨骼形变（还原真实身高/肩宽/臂长/脸骨与解限拉杆，绝不拉伸！）
                        StudioApplyBoneDeformation(c, fakeClone);
                        Renderer cloneR = fakeClone.GetComponentInChildren<SkinnedMeshRenderer>();
                        if (cloneR != null) bodyR = cloneR;
                    }
                    else
                    {
                        // 兜底：极端情况没拿到 CharacterPrefab 时借位活人
                        tf.position = targetPos;
                        tf.rotation = targetRot;
                        moved = true;
                    }
                }

                // 临时隐藏恰好挡在片场站位附近的活人市民（使用替身时连同本尊也隐藏，但绝不能误藏 fakeClone 自己！finally 恢复）
                if (spot != null)
                {
                    CharacterManager cmB = CharacterManager.Instance;
                    for (int i = 0; i < members.Count; i++)
                    {
                        if (members[i] == null) continue;
                        if (!emptyScenic && fakeClone == null && members[i] == c) continue;
                        CharacterVisual bcv = (cmB != null) ? cmB.GetLoadedCharacterVisual(members[i].GUID) : null;
                        Transform btf = (bcv != null) ? bcv.transform : FindCharacterVisual(members[i]);
                        if (btf == null) continue;
                        if (fakeClone != null && btf == fakeClone.transform) continue;
                        // 使用替身拍本人时，无论活人本尊在房间多远处都临时隐藏（防止出现“两个范承同框分身术”！）
                        bool isActorLiveBody = (fakeClone != null && members[i] == c);
                        if (isActorLiveBody || Vector3.Distance(btf.position, spot.charPos) < 1.50f)
                        {
                            Renderer[] brs = btf.GetComponentsInChildren<Renderer>();
                            if (brs != null)
                            {
                                for (int k = 0; k < brs.Length; k++)
                                {
                                    if (brs[k] != null && brs[k].enabled)
                                    {
                                        brs[k].enabled = false;
                                        hiddenBystanders.Add(brs[k]);
                                    }
                                }
                            }
                        }
                    }
                }

                const int W = 512, H = 384;
                camGo = new GameObject("AIChatStudioCam");
                Camera cam = camGo.AddComponent<Camera>();
                cam.enabled = false;
                cam.nearClipPlane = 0.06f;
                cam.farClipPlane = 300f;
                cam.clearFlags = CameraClearFlags.Skybox;
                Camera main = Camera.main;
                if (main != null) cam.cullingMask = main.cullingMask;

                if (spot != null)
                {
                    cam.transform.position = spot.camPos;
                    if (spot.hasExactCam)
                    {
                        cam.transform.eulerAngles = spot.camEuler;
                        cam.fieldOfView = Mathf.Clamp(spot.camFov, 22f, 75f);
                        // 若非纯空镜且身高与参考身高差异明显（如解限超高/超矮 Para），轻调相机俯仰防止切头！
                        if (!emptyScenic && bodyR != null && Mathf.Abs(curH - spot.refHeight) > 0.14f)
                        {
                            Bounds bAdj = bodyR.bounds;
                            Vector3 aimAdj = bAdj.center;
                            aimAdj.y = bAdj.max.y - bAdj.size.y * 0.22f;
                            cam.transform.LookAt(aimAdj);
                        }
                    }
                    else
                    {
                        cam.transform.forward = spot.camFwd;
                        cam.fieldOfView = 50f;
                    }
                }
                else
                {
                    // 无片场机位兜底：智能正脸防穿墙柔光实拍
                    Bounds b = bodyR.bounds;
                    Vector3 head = b.center; head.y = b.max.y - b.size.y * 0.12f;
                    Vector3 chest = b.center; chest.y = b.max.y - b.size.y * 0.28f;
                    Vector3 fwd = tf.forward; fwd.y = 0f;
                    if (fwd.sqrMagnitude < 0.001f) fwd = Vector3.forward;
                    fwd.Normalize();

                    float[] angles = new float[] { 12f, -15f, 35f, -35f, 58f, -58f, 0f };
                    float dist = (sceneKey == "selfie") ? 0.92f : 1.32f;
                    Vector3 bestCamPos = head + fwd * dist + Vector3.up * 0.12f;
                    for (int a = 0; a < angles.Length; a++)
                    {
                        Vector3 dir = Quaternion.Euler(0f, angles[a], 0f) * fwd;
                        Vector3 cand = head + dir * dist + Vector3.up * ((sceneKey == "selfie") ? 0.14f : 0.10f);
                        RaycastHit hit;
                        if (!Physics.Raycast(head, (cand - head).normalized, out hit, dist + 0.15f))
                        {
                            bestCamPos = cand;
                            break;
                        }
                    }
                    cam.transform.position = bestCamPos;
                    cam.transform.LookAt((sceneKey == "selfie") ? (head + Vector3.down * 0.04f) : (chest + Vector3.up * 0.12f));
                    cam.fieldOfView = (sceneKey == "selfie") ? 50f : 52f;
                }

                // 柔和补光灯（仅非空镜时开启，保证人脸通透明亮、绝不拍成黑屋恐怖片）
                if (!emptyScenic)
                {
                    lightGo = new GameObject("AIChatStudioFillLight");
                    Light fill = lightGo.AddComponent<Light>();
                    fill.type = LightType.Point;
                    fill.color = new Color(1.0f, 0.96f, 0.90f, 1f);
                    fill.range = 6.5f;
                    fill.intensity = 1.40f;
                    fill.shadows = LightShadows.None;
                    lightGo.transform.position = cam.transform.position + Vector3.up * 0.35f;
                }

                rt = RenderTexture.GetTemporary(W, H, 24);
                cam.targetTexture = rt;
                cam.Render();

                RenderTexture prev = RenderTexture.active;
                RenderTexture.active = rt;
                Texture2D tex = new Texture2D(W, H, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, W, H), 0, 0);
                tex.Apply();
                RenderTexture.active = prev;

                if (!string.IsNullOrEmpty(fileName))
                {
                    byte[] png = ImgEncodePng(tex);
                    if (png == null || png.Length < 2048) { Destroy(tex); return false; }
                    File.WriteAllBytes(Path.Combine(MomentsImgDir, fileName), png);
                }
                previewOut = tex;
                return true;
            }
            catch (Exception e)
            {
                Logger.LogWarning("[AICHAT] studio shot: " + e.Message);
                return false;
            }
            finally
            {
                if (fakeClone != null)
                {
                    try
                    {
                        // 极关键：CharacterVisual.OnDestroy 会逐个 Destroy(TextureDictionary.Values)，
                        // 必须先 Clear() 断开对活人本尊贴图的共享引用，再销毁替身，否则多拍几次活人贴图会被删成白模！
                        if (fakeClone.TextureDictionary != null) fakeClone.TextureDictionary.Clear();
                        fakeClone.gameObject.SetActive(false);
                        Destroy(fakeClone.gameObject);
                    }
                    catch { }
                }
                for (int i = 0; i < hiddenBystanders.Count; i++)
                    if (hiddenBystanders[i] != null) hiddenBystanders[i].enabled = true;
                if (moved && tf != null)
                {
                    tf.position = origPos;
                    tf.rotation = origRot;
                }
                if (camGo != null)
                {
                    try
                    {
                        Camera c2 = camGo.GetComponent<Camera>();
                        if (c2 != null) c2.targetTexture = null;
                        Destroy(camGo);
                    }
                    catch { }
                }
                if (lightGo != null) { try { Destroy(lightGo); } catch { } }
                if (rt != null)
                {
                    try { rt.Release(); } catch { }
                    RenderTexture.ReleaseTemporary(rt);
                }
            }
        }

        private void StudioTestShootOne(StudioSpot sp)
        {
            if (sp == null) return;
            AssetCharacter actor = null;
            if (sp.mode == 0)
            {
                List<AssetCharacter> loaded = new List<AssetCharacter>();
                for (int i = 0; i < members.Count; i++)
                    if (members[i] != null && FindCharacterVisual(members[i]) != null) loaded.Add(members[i]);
                if (loaded.Count > 0) actor = loaded[UnityEngine.Random.Range(0, loaded.Count)];
                else if (selected != null && FindCharacterVisual(selected) != null) actor = selected;
                if (actor == null)
                {
                    studioStatusMsg = "当前地块没有已加载的市民模型，无法试拍人物机位";
                    return;
                }
            }
            Texture2D tex;
            string matchedPose;
            string testPose = "happy";
            string testText = "";
            if (sp.tag == "sit" || StudioIsSittingPoseGuid(sp.poseAnimGuid))
            {
                // 试拍轮播 3 种原地不偏移、不穿椅背的干净坐姿
                string[] sampleTexts = new string[] { "", "认真思考一下", "有点无语" };
                string[] samplePoses = new string[] { "happy", "think", "angry" };
                int ci = (studioTestCycleIdx++) % sampleTexts.Length;
                testText = sampleTexts[ci];
                testPose = samplePoses[ci];
            }
            else
            {
                // 站姿机位试拍轮播多种官方无道具摆拍
                string[] sampleTexts = new string[] { "今日穿搭打卡", "有点害羞", "思考人生", "好困伸个懒腰", "无语了", "出门散步" };
                string[] samplePoses = new string[] { "happy", "shy", "think", "tired", "angry", "wave" };
                int ci = (studioTestCycleIdx++) % sampleTexts.Length;
                testText = sampleTexts[ci];
                testPose = samplePoses[ci];
            }
            if (CaptureMomentStudioShotWithSpot(actor, "", sp.tag, testPose, testText, sp, out tex, out matchedPose) && tex != null)
            {
                if (studioPreviewTex != null) { try { Destroy(studioPreviewTex); } catch { } }
                studioPreviewTex = tex;
                // 若老机位之前没有缩略图，顺手把这次试拍保存成它的预览图！
                if (string.IsNullOrEmpty(sp.thumbFile))
                {
                    try
                    {
                        byte[] png = ImgEncodePng(tex);
                        if (png != null && png.Length > 512)
                        {
                            string fn = "spot_" + sp.id + ".png";
                            File.WriteAllBytes(Path.Combine(StudioThumbsDir(), fn), png);
                            sp.thumbFile = fn;
                            studioThumbCache.Remove(fn);
                            StudioSaveSpots();
                        }
                    }
                    catch { }
                }
                string poseSuffix = string.IsNullOrEmpty(matchedPose) ? "" : (" · " + matchedPose);
                studioPreviewLabel = sp.mode == 1
                    ? ("空镜试拍：" + sp.name)
                    : ("试拍预览：" + NameOf(actor) + " @ " + sp.name + poseSuffix);
                studioStatusMsg = "试拍成功 ✓（已按内容匹配动作，不打断活人）";
            }
            else
            {
                studioStatusMsg = "试拍失败：请确认存档场景已加载完成";
            }
        }

        // ================= 独立「片场」App 页面（page = 36） =================
        private void DrawStudioPage(float top)
        {
            ApBg();
            BuildAppUi();
            BuildChatStyles();
            StudioLoadSpots();

            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            string saveNm = StudioCurrentSaveLabel();
            string subTitle = string.IsNullOrEmpty(saveNm)
                ? "当前存档独立片场 · 多机位随机抽签"
                : ("存档「" + saveNm + "」独立片场 · 多机位随机抽签");
            ApBack(top + 6f, "片场", subTitle, delegate { page = studioFrom; });

            float viewTop = top + 56f;
            float viewH = H - (viewTop - PanelRect.y) - 16f;
            if (viewH < 120f) viewH = 120f;
            Rect view = new Rect(px, viewTop, pw, viewH);
            float cw = pw - 8f;

            // 计算筛选后的列表
            List<StudioSpot> shown = new List<StudioSpot>();
            for (int i = 0; i < studioSpotList.Count; i++)
                if (studioFilterTag == "all" || studioSpotList[i].tag == studioFilterTag)
                    shown.Add(studioSpotList[i]);

            float pvExtra = (studioPreviewTex != null) ? 186f : 0f;
            float contentH = 276f + pvExtra + 68f + Mathf.Max(1, shown.Count) * 72f + 36f;
            studioScroll = DragScroll("studioApp", view, studioScroll, contentH);
            studioScroll = GUI.BeginScrollView(view, studioScroll, new Rect(0f, 0f, cw, Mathf.Max(viewH, contentH)),
                                               false, false, GUIStyle.none, GUIStyle.none);

            float y = 2f;

            // 1) 收录新机位卡片
            ApSection(0f, y, "收录当前镜头（推荐在拍照模式调好后按 F7 收录）"); y += 22f;
            float addH = 224f;
            ApCard(new Rect(0f, y, cw, addH));
            float ay = y + 10f;

            // 8 个标签（2 行 × 4 列）
            float tw = (cw - 24f - 12f) / 4f;
            for (int i = 0; i < StudioTagKeys.Length; i++)
            {
                int r = i / 4, c = i % 4;
                Rect tr = new Rect(12f + c * (tw + 4f), ay + r * 30f, tw, 25f);
                bool on = (studioAddTagIdx == i);
                ApFill(tr, 8f, on ? WxAcc : (darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.05f)));
                GUI.Label(tr, StudioTagLabels[i], St(10, on ? WxOnAcc : WxInk, TextAnchor.MiddleCenter, on));
                if (GUI.Button(tr, GUIContent.none, GUIStyle.none))
                {
                    studioAddTagIdx = i;
                    if (StudioTagKeys[i] == "weather") studioAddModeIdx = 1;
                }
            }
            ay += 64f;

            // 2 种拍摄模式（人物打卡 / 纯空镜）
            ApSeg(new Rect(12f, ay, cw - 24f, 28f), StudioModeLabels, Mathf.Clamp(studioAddModeIdx, 0, 1),
                delegate (int idx) { studioAddModeIdx = idx; });
            ay += 36f;

            // 可选机位备注名
            Rect nmR = new Rect(12f, ay, cw - 24f, 34f);
            ApField(nmR, 10f, GUI.GetNameOfFocusedControl() == "studioNm");
            GUI.SetNextControlName("studioNm");
            ApGhostTx(new Rect(nmR.x + 10f, nmR.y + 7f, nmR.width - 20f, 20f), "可选机位名（如：我家厨房灶台、阳台晚霞）…", studioAddNameBuf);
            studioAddNameBuf = GUI.TextField(new Rect(nmR.x + 10f, nmR.y + 7f, nmR.width - 20f, 20f),
                studioAddNameBuf ?? "", 24, apInput);
            ay += 42f;

            ApButton(new Rect(12f, ay, cw - 24f, 36f), "+ 将当前镜头收录进片场", delegate { StudioAddSpotFromMainCam(); }, true);
            ay += 42f;
            GUI.Label(new Rect(12f, ay, cw - 24f, 28f),
                "提示：站姿角落选「人物打卡」，餐桌美食/电脑屏/晚霞推荐选「纯空镜」零穿模！",
                apHint);
            y += addH + 8f;

            if (!string.IsNullOrEmpty(studioStatusMsg))
            {
                GUI.Label(new Rect(2f, y, cw - 4f, 20f), studioStatusMsg, St(11, WxAcc, TextAnchor.MiddleLeft, false));
                y += 24f;
            }

            // 2) 实时试拍预览卡
            if (studioPreviewTex != null)
            {
                float pvW = Mathf.Min(cw - 24f, 212f);
                float pvH = pvW * 0.75f;
                ApCard(new Rect(0f, y, cw, pvH + 34f));
                GUI.Label(new Rect(12f, y + 7f, cw - 62f, 18f), studioPreviewLabel, apSub);
                ApButton(new Rect(cw - 50f, y + 5f, 38f, 20f), "关闭", delegate
                {
                    if (studioPreviewTex != null) { try { Destroy(studioPreviewTex); } catch { } studioPreviewTex = null; }
                }, false);
                GUI.DrawTexture(new Rect(12f, y + 28f, pvW, pvH), studioPreviewTex, ScaleMode.ScaleToFit);
                y += pvH + 42f;
            }

            // 3) 已收录机位筛选与列表
            ApSection(0f, y, "已收录机位（" + studioSpotList.Count + " 个 · 同标签随机）"); y += 22f;

            // 筛选胶囊条（全部 + 8 标签，分两行紧凑排列）
            string[] fltKeys = new string[StudioTagKeys.Length + 1];
            string[] fltLbls = new string[StudioTagKeys.Length + 1];
            fltKeys[0] = "all"; fltLbls[0] = "全部(" + studioSpotList.Count + ")";
            for (int i = 0; i < StudioTagKeys.Length; i++)
            {
                fltKeys[i + 1] = StudioTagKeys[i];
                int cnt = 0;
                for (int k = 0; k < studioSpotList.Count; k++) if (studioSpotList[k].tag == StudioTagKeys[i]) cnt++;
                fltLbls[i + 1] = StudioTagLabels[i].Split('/')[0] + (cnt > 0 ? ("(" + cnt + ")") : "");
            }
            float fw = (cw - 12f) / 5f;
            for (int i = 0; i < fltKeys.Length; i++)
            {
                int r = i / 5, c = i % 5;
                Rect fr = new Rect(c * (fw + 3f), y + r * 26f, fw, 22f);
                bool on = (studioFilterTag == fltKeys[i]);
                ApFill(fr, 7f, on ? new Color(WxAcc.r, WxAcc.g, WxAcc.b, darkMode ? 0.28f : 0.16f)
                    : (darkMode ? new Color(1f, 1f, 1f, 0.06f) : new Color(0f, 0f, 0f, 0.04f)));
                GUI.Label(fr, fltLbls[i], St(9, on ? WxAcc : WxSub, TextAnchor.MiddleCenter, on));
                if (GUI.Button(fr, GUIContent.none, GUIStyle.none)) studioFilterTag = fltKeys[i];
            }
            y += 56f;

            if (shown.Count == 0)
            {
                ApCard(new Rect(0f, y, cw, 54f));
                GUI.Label(new Rect(14f, y, cw - 28f, 54f),
                    "这个分类还没有片场机位，去拍照模式挑个好看角落收录一个吧！（未收录时自动走正脸柔光实拍）", apSub);
            }
            else
            {
                for (int i = 0; i < shown.Count; i++)
                {
                    StudioSpot sp = shown[i];
                    ApCard(new Rect(0f, y, cw, 66f));

                    // 左侧 68×50 机位缩略图（标点时自动拍下；点缩略图可放大预览）
                    Rect thR = new Rect(8f, y + 8f, 68f, 50f);
                    Texture2D thTex = StudioGetThumbTex(sp.thumbFile);
                    if (thTex != null)
                    {
                        GUI.DrawTexture(thR, thTex, ScaleMode.ScaleAndCrop);
                        if (GUI.Button(thR, GUIContent.none, GUIStyle.none))
                        {
                            if (studioPreviewTex != null) { try { Destroy(studioPreviewTex); } catch { } }
                            studioPreviewTex = new Texture2D(thTex.width, thTex.height, thTex.format, false);
                            Graphics.CopyTexture(thTex, studioPreviewTex);
                            studioPreviewLabel = "机位存档图：" + sp.name + "（" + StudioTagLabelOf(sp.tag) + "）";
                        }
                    }
                    else
                    {
                        ApFill(thR, 6f, darkMode ? new Color(1f, 1f, 1f, 0.07f) : new Color(0f, 0f, 0f, 0.05f));
                        GUI.Label(thR, "点试拍\n生成图", St(9, WxSub, TextAnchor.MiddleCenter, false));
                    }

                    float tx = thR.xMax + 10f;
                    float twLbl = cw - tx - 92f;
                    GUI.Label(new Rect(tx, y + 10f, twLbl, 20f), sp.name, St(13, WxInk, TextAnchor.MiddleLeft, true));
                    GUI.Label(new Rect(tx, y + 32f, twLbl, 16f),
                        StudioTagLabelOf(sp.tag) + " · " + StudioModeLabels[Mathf.Clamp(sp.mode, 0, 1)], apSub);
                    if (!string.IsNullOrEmpty(sp.savedAt))
                        GUI.Label(new Rect(tx, y + 47f, twLbl, 14f), sp.savedAt, St(9, WxSub, TextAnchor.MiddleLeft, false));

                    ApButton(new Rect(cw - 86f, y + 18f, 44f, 30f), "试拍", delegate { StudioTestShootOne(sp); }, true);
                    ApButton(new Rect(cw - 38f, y + 18f, 28f, 30f), "删", delegate
                    {
                        if (!string.IsNullOrEmpty(sp.thumbFile))
                        {
                            try
                            {
                                Texture2D oldT;
                                if (studioThumbCache.TryGetValue(sp.thumbFile, out oldT) && oldT != null) Destroy(oldT);
                                studioThumbCache.Remove(sp.thumbFile);
                                string fp = Path.Combine(StudioThumbsDir(), sp.thumbFile);
                                if (File.Exists(fp)) File.Delete(fp);
                            }
                            catch { }
                        }
                        studioSpotList.Remove(sp);
                        StudioSaveSpots();
                        studioStatusMsg = "已删除机位「" + sp.name + "」";
                    }, false);
                    y += 72f;
                }
            }

            GUI.EndScrollView();
        }
    }
}
