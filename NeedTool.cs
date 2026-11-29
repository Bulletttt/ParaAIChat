// 需求工具：把当前家庭所有角色的需求一次性拉满
// 只在按 Ctrl+F7 时执行，不常驻、不改游戏逻辑。

using System;
using System.Collections.Generic;
using BepInEx;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        private void SatisfyHouseholdNeeds()
        {
            try
            {
                NeedManager nm = NeedManager.Instance;
                if (nm == null) { Logger.LogWarning("[NEED] NeedManager not ready"); return; }

                Setting.Needs st = null;
                try { st = nm.Setting; } catch { }
                if (st == null || st.AllNeeds == null || st.AllNeeds.Length == 0)
                {
                    Logger.LogWarning("[NEED] no need settings");
                    return;
                }

                List<AssetCharacter> all = CharacterManager.Instance.Characters;
                if (all == null) { Logger.LogWarning("[NEED] no characters"); return; }

                AssetManager am = null;
                try { am = AssetManager.Instance; } catch { }

                int chars = 0, changed = 0;

                for (int i = 0; i < all.Count; i++)
                {
                    AssetCharacter c = all[i];
                    if (c == null) continue;
                    bool inHouse = false;
                    try { inHouse = c.IsInHousehold; } catch { }
                    if (!inHouse) continue;

                    chars++;
                    string cname = NameOf(c);

                    for (int k = 0; k < st.AllNeeds.Length; k++)
                    {
                        Setting.Need n = st.AllNeeds[k];
                        if (n == null) continue;

                        bool enabled = true;
                        try { enabled = n.Enabled; } catch { }
                        if (!enabled) continue;

                        bool active = true;
                        try { active = nm.IsNeedActive(n.GUID, c); } catch { }
                        if (!active) continue;

                        float cap = 100f;
                        try { cap = nm.GetNeedCap(n.GUID, c); } catch { }
                        if (cap <= 0f) cap = 100f;

                        float before = 0f;
                        try { before = nm.GetNeedValue(n.GUID, c); } catch { }

                        string label = null;
                        try { label = n.DisplayName; } catch { }
                        if (string.IsNullOrEmpty(label))
                        {
                            try { label = am != null ? am.GetAssetName(n.GUID) : null; } catch { }
                        }
                        if (string.IsNullOrEmpty(label)) label = n.GUID.ToString();

                        try
                        {
                            nm.SetNeedToValue(n.GUID, c, cap, true);
                            changed++;
                        }
                        catch (Exception e)
                        {
                            Logger.LogWarning("[NEED] set " + label + " failed: " + e.Message);
                        }

                        Logger.LogInfo(string.Format("[NEED] {0} / {1}: {2:0.#} -> {3:0.#}", cname, label, before, cap));
                    }
                }

                Logger.LogInfo("[NEED] done. characters=" + chars + " applied=" + changed);
            }
            catch (Exception e)
            {
                Logger.LogError("[NEED] failed: " + e);
            }
        }
    }
}
