// WorkshopThumbFix.cs —— 修复 Paralives 抢先体验版中 Steam 创意工坊 CC 的两大痛点：
// 1) SteamworksService.GetAssetWorkshopStatus 空引用崩溃导致捏人列表加载到一半直接中断（后面的发型如 ModHair_Iso 永远刷不出来）
// 2) 创意工坊 CC 缺失/全黑图标（含切换分类复用对象池后变黑）：完全不修改原文件，运行时自动补 Mod 自带的 icon / _GeneratedThumbnails / .mod.thumbnail 封面图

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace ParaAIChat
{
    internal static class WorkshopThumbFix
    {
        private static bool indexed = false;
        private static readonly Dictionary<ulong, string> byModGuid = new Dictionary<ulong, string>();
        private static readonly Dictionary<ulong, string> byEqGuid = new Dictionary<ulong, string>();
        private static readonly Dictionary<string, Sprite> spriteCache = new Dictionary<string, Sprite>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<Sprite> ourSprites = new HashSet<Sprite>();
        // 记录每个池化 UIEquipmentItem 实例最近一次成功补图对应的 Equipment GUID，切换分类复用对象池时绝不漏检
        private static readonly Dictionary<int, ulong> fixedSlotEq = new Dictionary<int, ulong>();

        private static FieldInfo fImageIcon;
        private static PropertyInfo pEquipment;
        private static FieldInfo fEqGuid;
        private static FieldInfo fCustomModGuid;

        internal static void Install(Harmony h)
        {
            int patched = 0;
            // 1) 修复 SteamworksService.GetAssetWorkshopStatus 抛 NRE 导致捏人列表 RefreshListContent 中途崩断的官方 Bug
            try
            {
                Type tSw = AccessTools.TypeByName("SteamworksService");
                if (tSw != null)
                {
                    MethodInfo mSw = AccessTools.Method(tSw, "GetAssetWorkshopStatus");
                    MethodInfo finSw = AccessTools.Method(typeof(WorkshopThumbFix), "SwallowWorkshopNre");
                    if (mSw != null && finSw != null)
                    {
                        h.Patch(mSw, finalizer: new HarmonyMethod(finSw));
                        patched++;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[ParaAIChat][CCThumbFix] SteamworksService patch failed: " + e.Message);
            }

            // 2) 修复创意工坊 CC 黑图标（覆盖 Init / RefreshEquipmentThumbnail / OnThumbnailCreated / LateUpdate 池化复用全生命周期）
            try
            {
                Type tUi = AccessTools.TypeByName("UIEquipmentItem");
                Type tEq = AccessTools.TypeByName("Setting.EquipmentItem");
                if (tUi == null || tEq == null)
                {
                    Debug.LogWarning("[ParaAIChat][CCThumbFix] UIEquipmentItem or EquipmentItem not found.");
                    return;
                }
                fImageIcon = AccessTools.Field(tUi, "ImageEquipmentIcon");
                pEquipment = AccessTools.Property(tUi, "Equipment");
                fEqGuid = AccessTools.Field(tEq, "GUID");
                fCustomModGuid = AccessTools.Field(tEq, "CustomModGUID");

                MethodInfo postFix = AccessTools.Method(typeof(WorkshopThumbFix), "PostFixItem");
                MethodInfo postLate = AccessTools.Method(typeof(WorkshopThumbFix), "PostLateUpdate");

                MethodInfo mInit = AccessTools.Method(tUi, "Init");
                if (mInit != null && postFix != null) { h.Patch(mInit, null, new HarmonyMethod(postFix)); patched++; }

                MethodInfo mRef = AccessTools.Method(tUi, "RefreshEquipmentThumbnail", new Type[] { typeof(bool) });
                if (mRef != null && postFix != null) { h.Patch(mRef, null, new HarmonyMethod(postFix)); patched++; }

                MethodInfo mDone = AccessTools.Method(tUi, "OnThumbnailCreated");
                if (mDone != null && postFix != null) { h.Patch(mDone, null, new HarmonyMethod(postFix)); patched++; }

                MethodInfo mLate = AccessTools.Method(tUi, "LateUpdate");
                if (mLate != null && postLate != null) { h.Patch(mLate, null, new HarmonyMethod(postLate)); patched++; }

                Debug.Log("[ParaAIChat][CCThumbFix] installed (" + patched + " hooks)");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[ParaAIChat][CCThumbFix] install failed: " + e.Message);
            }
        }

        private static Exception SwallowWorkshopNre(Exception __exception)
        {
            if (__exception is NullReferenceException) return null;
            return __exception;
        }

        private static void PostFixItem(object __instance)
        {
            TryFixItem(__instance, false);
        }

        private static void PostLateUpdate(object __instance)
        {
            TryFixItem(__instance, true);
        }

        private static void TryFixItem(object uiItem, bool fastPath)
        {
            if (uiItem == null || fImageIcon == null || pEquipment == null || fEqGuid == null || fCustomModGuid == null) return;
            try
            {
                object eq = pEquipment.GetValue(uiItem, null);
                if (eq == null) return;
                ulong modGuid = (ulong)fCustomModGuid.GetValue(eq);
                if (modGuid == 0UL) return; // 绝不动游戏本体自带装备

                Image img = fImageIcon.GetValue(uiItem) as Image;
                if (img == null) return;

                ulong eqGuid = (ulong)fEqGuid.GetValue(eq);
                int instId = ((UnityEngine.Object)uiItem).GetInstanceID();

                if (fastPath)
                {
                    ulong lastEq;
                    // 若该格已经针对当前装备贴好了我们的图，且没被游戏清空/隐藏，零开销直接返回
                    if (fixedSlotEq.TryGetValue(instId, out lastEq) && lastEq == eqGuid
                        && img.enabled && img.color.a > 0.5f && img.sprite != null)
                        return;
                }

                // 若池化格子切换了装备，且还留着旧装备的补图，强制刷新；否则仅在缺失/黑块时补图
                ulong prevEq;
                bool recycledWithStaleOurSprite = (img.sprite != null && ourSprites.Contains(img.sprite))
                    && (!fixedSlotEq.TryGetValue(instId, out prevEq) || prevEq != eqGuid);

                if (!recycledWithStaleOurSprite && img.sprite != null && ourSprites.Contains(img.sprite))
                {
                    if (!img.enabled || img.color.a < 0.5f)
                    {
                        img.color = Color.white;
                        img.enabled = true;
                    }
                    fixedSlotEq[instId] = eqGuid;
                    return;
                }

                if (!recycledWithStaleOurSprite && !NeedsFallback(img))
                {
                    fixedSlotEq[instId] = eqGuid;
                    return;
                }

                Sprite sp = GetFallbackSprite(eqGuid, modGuid);
                if (sp != null)
                {
                    img.sprite = sp;
                    img.color = Color.white;
                    img.enabled = true;
                    img.preserveAspect = true;
                    fixedSlotEq[instId] = eqGuid;
                }
            }
            catch { }
        }

        private static bool NeedsFallback(Image img)
        {
            if (!img.enabled || img.color.a < 0.05f) return true;
            if (img.sprite == null) return true;
            Texture2D tex = img.sprite.texture;
            if (tex == null || tex.width <= 8 || tex.height <= 8) return true;
            try
            {
                if (tex.isReadable)
                {
                    int w = tex.width, h = tex.height;
                    float maxLum = 0f;
                    float maxAlpha = 0f;
                    for (int iy = 1; iy <= 3; iy++)
                    {
                        for (int ix = 1; ix <= 3; ix++)
                        {
                            Color c = tex.GetPixel(w * ix / 4, h * iy / 4);
                            if (c.a > maxAlpha) maxAlpha = c.a;
                            float lum = (c.r * 0.3f + c.g * 0.59f + c.b * 0.11f) * c.a;
                            if (lum > maxLum) maxLum = lum;
                        }
                    }
                    if (maxAlpha < 0.04f || maxLum < 0.025f) return true;
                }
            }
            catch { }
            return false;
        }

        private static void EnsureIndex()
        {
            if (indexed) return;
            indexed = true;
            try
            {
                List<string> roots = new List<string>();
                try
                {
                    string ws = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "..", "workshop", "content", "1118520"));
                    if (Directory.Exists(ws)) roots.Add(ws);
                }
                catch { }
                try
                {
                    if (!string.IsNullOrEmpty(Application.persistentDataPath) && Directory.Exists(Application.persistentDataPath))
                        roots.Add(Application.persistentDataPath);
                }
                catch { }

                for (int r = 0; r < roots.Count; r++)
                    ScanRoot(roots[r]);

                Debug.Log("[ParaAIChat][CCThumbFix] indexed " + byModGuid.Count + " mods, " + byEqGuid.Count + " eq thumbs");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[ParaAIChat][CCThumbFix] scan error: " + e.Message);
            }
        }

        private static void ScanRoot(string root)
        {
            string[] dirs;
            try { dirs = Directory.GetDirectories(root, "*.mod", SearchOption.AllDirectories); }
            catch { return; }

            for (int i = 0; i < dirs.Length; i++)
            {
                string modDir = dirs[i];
                ulong modGuid = ParseModGuid(Path.GetFileName(modDir));
                if (modGuid == 0UL) continue;

                // 1) _GeneratedThumbnails\Equipments\<eqGuid>.png
                string genDir = Path.Combine(Path.Combine(modDir, "_GeneratedThumbnails"), "Equipments");
                string firstGenPng = null;
                if (Directory.Exists(genDir))
                {
                    try
                    {
                        string[] gFiles = Directory.GetFiles(genDir, "*.png", SearchOption.TopDirectoryOnly);
                        for (int g = 0; g < gFiles.Length; g++)
                        {
                            if (firstGenPng == null) firstGenPng = gFiles[g];
                            string stem = Path.GetFileNameWithoutExtension(gFiles[g]);
                            ulong eqG;
                            if (ulong.TryParse(stem, out eqG) && eqG != 0UL && !byEqGuid.ContainsKey(eqG))
                                byEqGuid[eqG] = gFiles[g];
                        }
                    }
                    catch { }
                }

                // 2) Mod 根目录下的 *icon* / *thumb* / *cover* 图片（支持 png/jpg/jpeg）以及 .mod.thumbnail
                string iconImg = null;
                string modThumb = null;
                try
                {
                    string[] topFiles = Directory.GetFiles(modDir, "*", SearchOption.TopDirectoryOnly);
                    for (int f = 0; f < topFiles.Length; f++)
                    {
                        string fn = Path.GetFileName(topFiles[f]);
                        string low = fn.ToLowerInvariant();
                        if (low.EndsWith(".mod.thumbnail"))
                        {
                            modThumb = topFiles[f];
                        }
                        else if ((low.EndsWith(".png") || low.EndsWith(".jpg") || low.EndsWith(".jpeg"))
                            && !low.Contains("mask") && !low.Contains("normal") && !low.Contains("light"))
                        {
                            if (low.Contains("icon") || low.Contains("thumb") || low.Contains("cover"))
                            {
                                if (iconImg == null) iconImg = topFiles[f];
                            }
                        }
                    }
                }
                catch { }

                string best = iconImg ?? firstGenPng ?? modThumb;
                if (!string.IsNullOrEmpty(best) && !byModGuid.ContainsKey(modGuid))
                    byModGuid[modGuid] = best;
            }
        }

        private static ulong ParseModGuid(string folderName)
        {
            if (string.IsNullOrEmpty(folderName)) return 0UL;
            string s = folderName;
            if (s.EndsWith(".mod", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(0, s.Length - 4);
            int u = s.LastIndexOf('_');
            if (u < 0 || u >= s.Length - 1) return 0UL;
            ulong val;
            return ulong.TryParse(s.Substring(u + 1), out val) ? val : 0UL;
        }

        private static Sprite GetFallbackSprite(ulong eqGuid, ulong modGuid)
        {
            EnsureIndex();
            string path = null;
            if (eqGuid != 0UL && byEqGuid.TryGetValue(eqGuid, out path)) { }
            else if (modGuid != 0UL && byModGuid.TryGetValue(modGuid, out path)) { }
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;

            Sprite cached;
            if (spriteCache.TryGetValue(path, out cached)) return cached;

            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                if (bytes == null || bytes.Length < 16) return null;
                Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!ImageConversion.LoadImage(tex, bytes, true))
                {
                    UnityEngine.Object.Destroy(tex);
                    return null;
                }
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.filterMode = FilterMode.Bilinear;
                int side = Mathf.Min(tex.width, tex.height);
                Rect sq = new Rect((tex.width - side) * 0.5f, (tex.height - side) * 0.5f, side, side);
                Sprite sp = Sprite.Create(tex, sq, new Vector2(0.5f, 0.5f), 100f);
                spriteCache[path] = sp;
                ourSprites.Add(sp);
                return sp;
            }
            catch
            {
                spriteCache[path] = null;
                return null;
            }
        }
    }
}
