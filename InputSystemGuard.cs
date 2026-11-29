// InputSystemGuard.cs —— 新 Input System 下的「点手机不要穿透到游戏」
//
// 之前所有拦截都打在 UnityEngine.Input.GetMouseButtonDown / GetMouseButton 上。
// 但这个游戏用的是 Unity 的新 Input System（Paralives_Data/Managed 里有 Unity.InputSystem.dll，
// Player.log 也写着 "Input System module state changed to: Initialized"），
// 游戏读的是 Mouse.current.leftButton.wasPressedThisFrame / isPressed，
// 那套旧补丁一次都不会被调用 —— 表现就是点手机上的按钮时，游戏那边也收到了点击
// （点返回键顺手把家具选中、把镜头拖走）。
//
// 这里改用反射给 ButtonControl 的两个属性加前缀：
//   · 只在「面板开着且指针压在手机上」时才做判断（ShouldBlock 很便宜，平时零开销）；
//   · 只拦鼠标左键（其它设备/按键照旧）。
// 鼠标松手的信号不拦，避免游戏以为键一直按着。

using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ParaAIChat
{
    internal static class InputSystemGuard
    {
        private static PropertyInfo pDevice;
        private static bool installed;
        private static readonly BepInEx.Logging.ManualLogSource Lg =
            BepInEx.Logging.Logger.CreateLogSource("ParaAIChat");

        internal static void Install(Harmony h)
        {
            if (installed) return;
            installed = true;
            try
            {
                Type bc = Type.GetType("UnityEngine.InputSystem.Controls.ButtonControl, Unity.InputSystem");
                if (bc == null)
                {
                    Lg.LogInfo("[AICHAT] 没有新输入系统，InputSystemGuard 跳过");
                    return;
                }
                pDevice = bc.GetProperty("device", BindingFlags.Public | BindingFlags.Instance);

                int n = 0;
                n += PatchProp(h, bc, "wasPressedThisFrame");
                n += PatchProp(h, bc, "isPressed");

                // 游戏多半是通过 InputAction 读按键的（新输入系统的标准写法），
                // 光拦 ButtonControl 不够 —— 这两个方法一起拦，才能真正挡住「点手机时游戏也响应」。
                Type ia = Type.GetType("UnityEngine.InputSystem.InputAction, Unity.InputSystem");
                if (ia != null)
                {
                    n += PatchMethod(h, ia, "WasPressedThisFrame");
                    n += PatchMethod(h, ia, "IsPressed");
                }

                Lg.LogInfo("[AICHAT] InputSystemGuard 已挂 " + n + " 处");
            }
            catch (Exception e)
            {
                Lg.LogWarning("[AICHAT] InputSystemGuard 安装失败：" + e.Message);
            }
        }

        private static int PatchProp(Harmony h, Type t, string name)
        {
            try
            {
                PropertyInfo p = t.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                if (p == null) return 0;
                MethodInfo get = p.GetGetMethod();
                if (get == null) return 0;
                MethodInfo prefix = typeof(InputSystemGuard).GetMethod(
                    "Prefix", BindingFlags.NonPublic | BindingFlags.Static);
                h.Patch(get, new HarmonyMethod(prefix));
                return 1;
            }
            catch (Exception e)
            {
                Lg.LogWarning("[AICHAT] patch " + name + " 失败：" + e.Message);
                return 0;
            }
        }

        private static int PatchMethod(Harmony h, Type t, string name)
        {
            try
            {
                MethodInfo m = t.GetMethod(name, Type.EmptyTypes);
                if (m == null) return 0;
                MethodInfo prefix = typeof(InputSystemGuard).GetMethod(
                    "PrefixAction", BindingFlags.NonPublic | BindingFlags.Static);
                h.Patch(m, new HarmonyMethod(prefix));
                return 1;
            }
            catch (Exception e)
            {
                Lg.LogWarning("[AICHAT] patch " + name + " 失败：" + e.Message);
                return 0;
            }
        }

        // InputAction 的版本：没有 __instance 判断，指针压在手机上就一律说「没按」。
        private static bool PrefixAction(ref bool __result)
        {
            try
            {
                if (!GameUiGuard.ShouldBlock()) return true;
                __result = false;
                Hits++;
                return false;
            }
            catch { return true; }
        }

        internal static int Hits = 0;

        // Harmony 的 Prefix：返回 false 表示跳过原方法，用 __result 代替。
        private static bool Prefix(object __instance, ref bool __result)
        {
            try
            {
                if (!IsMouseLeft(__instance)) return true;   // 不是鼠标左键，原样放行
                if (!GameUiGuard.ShouldBlock()) return true; // 指针不在手机上，原样放行
                __result = false;                            // 伪装成「没按下」
                return false;
            }
            catch { return true; }
        }

        private static bool IsMouseLeft(object ctrl)
        {
            if (ctrl == null || pDevice == null) return false;
            object dev = pDevice.GetValue(ctrl, null);
            if (dev == null) return false;
            // Pointer 也要拦：游戏常用 Pointer.current.press（跨设备写法），
            // 它的 device 是 Pointer 不是 Mouse，以前一律被放行 —— 点手机照样选中地板。
            string tn = dev.GetType().Name;
            if (tn != "Mouse" && tn != "Pointer") return false;
            try
            {
                PropertyInfo np = ctrl.GetType().GetProperty("name", BindingFlags.Public | BindingFlags.Instance);
                string nm = np == null ? "" : (np.GetValue(ctrl, null) as string);
                // 左/右/中键和 Pointer.press 都算「点手机时的鼠标点击」
                return nm == "leftButton" || nm == "rightButton" || nm == "middleButton" || nm == "press";
            }
            catch { return false; }
        }
    }

    // 只在指针压在手机上时，把鼠标左键的「按下」伪装掉
    internal static class InputSystemMouseBlock
    {
        internal static void Init(Harmony h) { InputSystemGuard.Install(h); }
    }
}
