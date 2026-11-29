// InputGuard.cs —— 输入框聚焦时，暂时屏蔽「游戏本体」的键盘
//
// 背景：Paralives 用的是 Unity 新 Input System（Unity.InputSystem.dll），
// 之前 Harmony 打的是旧 UnityEngine.Input.GetKeyDown/GetKey，只能挡住插件自己的热键，
// 挡不住游戏本体。所以打字时 WASD / 快捷键照样会动游戏。
//
// 做法：IMGUI 的 GUI.TextField 键盘事件来自平台层（不走 InputSystem 设备），
// 而游戏读的是 InputSystem 的 Keyboard 设备。输入框聚焦时把这个设备 Disable，
// 游戏就收不到按键，TextField 仍然能正常输入和用中文输入法。
//
// 全程反射调用，不硬引用 InputSystem 程序集；找不到就安静跳过，绝不影响其它功能。
// 任何异常都被吞掉，且状态可随时恢复。

using System;
using System.Reflection;
using System.Runtime.InteropServices;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        private static bool igTried = false;
        private static bool igDisabled = false;
        private static object igKeyboard = null;
        private static MethodInfo igDisable = null, igEnable = null;
        private static int igDisableArgs = 1, igEnableArgs = 1;

        // 逃生热键：键盘设备被 Disable 之后，Unity 的旧 Input 和新 InputSystem 都读不到按键
        // （两者同源），F7/F8 会一起失灵 —— 点进搜索框后就关不掉手机了。
        // 所以这两个键再用 Win32 的按键状态兜一层，跟 Unity 的输入完全无关。
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);
        private static readonly bool[] igRawHeld = new bool[256];

        private static bool IgRawKeyDown(int vk)
        {
            int i = vk & 0xFF;
            bool down;
            try { down = (GetAsyncKeyState(vk) & 0x8000) != 0; }
            catch { return false; }
            bool was = igRawHeld[i];
            igRawHeld[i] = down;
            return down && !was;
        }

        private static void IgInit()
        {
            if (igTried) return;
            igTried = true;
            try
            {
                Type isT = Type.GetType("UnityEngine.InputSystem.InputSystem, Unity.InputSystem");
                Type kbT = Type.GetType("UnityEngine.InputSystem.Keyboard, Unity.InputSystem");
                if (isT == null || kbT == null) return;

                PropertyInfo cur = kbT.GetProperty("current",
                    BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
                if (cur != null) igKeyboard = cur.GetValue(null, null);

                Debug.Log("[INPUTGUARD] found InputSystem=" + (isT != null) +
                          " Keyboard=" + (kbT != null) + " device=" + (igKeyboard != null));

                MethodInfo[] ms = isT.GetMethods(BindingFlags.Public | BindingFlags.Static);
                for (int i = 0; i < ms.Length; i++)
                {
                    MethodInfo m = ms[i];
                    if (m.IsGenericMethodDefinition) continue;
                    ParameterInfo[] ps = m.GetParameters();
                    if (ps.Length < 1 || ps.Length > 2) continue;
                    if (ps.Length == 2 && ps[1].ParameterType != typeof(bool)) continue;
                    if (m.Name == "DisableDevice" && (igDisable == null || ps.Length < igDisableArgs))
                    { igDisable = m; igDisableArgs = ps.Length; }
                    else if (m.Name == "EnableDevice" && (igEnable == null || ps.Length < igEnableArgs))
                    { igEnable = m; igEnableArgs = ps.Length; }
                }
                Debug.Log("[INPUTGUARD] Disable/Enable methods: " +
                          (igDisable != null) + "/" + (igEnable != null));
            }
            catch (Exception e) { Debug.Log("[INPUTGUARD] init failed: " + e.Message); }
        }

        // enable=true → 恢复游戏键盘；enable=false → 屏蔽游戏键盘
        public static void SetGameKeyboard(bool enable)
        {
            IgInit();
            if (igKeyboard == null || igDisable == null || igEnable == null) return;
            try
            {
                if (!enable && !igDisabled)
                {
                    object[] a = igDisableArgs == 2
                        ? new object[] { igKeyboard, false } : new object[] { igKeyboard };
                    igDisable.Invoke(null, a);
                    igDisabled = true;
                    Debug.Log("[INPUTGUARD] game keyboard DISABLED (typing)");
                }
                else if (enable && igDisabled)
                {
                    object[] a = igEnableArgs == 2
                        ? new object[] { igKeyboard, false } : new object[] { igKeyboard };
                    igEnable.Invoke(null, a);
                    igDisabled = false;
                    Debug.Log("[INPUTGUARD] game keyboard ENABLED");
                }
            }
            catch { }
        }
    }
}
