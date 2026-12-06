// NativePick.cs —— 用独立进程弹 Windows 原生「打开」对话框挑背景图。
//
// 为什么不在游戏里直接调系统对话框：Unity 进程里 P/Invoke comdlg32 / COM IFileDialog
// 有已知崩溃（对话框会改进程当前工作目录，触发 Unity 的程序集重载崩溃；另有
// OPENFILENAME 结构体大小、缓冲区、字符集等坑），实测崩过一次 ntdll 0xc0000005。
// 这里改成：FilePicker.exe 独立弹窗 → 把选中的路径写进结果文件 → 游戏只读这个文件。
// 游戏进程不加载 shell COM、不切工作目录、不阻塞在模态循环里，崩不了。
//
// 好处是原生对话框自带排序、大图标/缩略图视图、地址栏、搜索、预览窗格，
// 图片多的时候比游戏内那个列表好用得多。

using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        private bool pickWaiting = false;
        private string pickResultPath = "";
        private float pickNextCheck = 0f;
        private float pickDeadline = 0f;

        private string PickerExePath()
        {
            return Path.Combine(DataRoot, "FilePicker.exe");
        }

        // 点「浏览…」时调用：只负责启动小程序，游戏本身一行系统对话框 API 都不碰
        // 用途：1 手机背景 / 2 音乐背景 / 3 角色头像 / 4 朋友圈封面
        private int pickKind = 1;

        private void StartNativePick(bool music)
        {
            StartNativePickFor(music ? 2 : 1);
        }

        private void StartNativePickFor(int kind)
        {
            pickKind = kind;
            bgPickMusic = (kind == 2);
            string exe = PickerExePath();
            if (!File.Exists(exe))
            {
                chatErr = "缺少 FilePicker.exe（选图小程序）";
                DiagErr("选图", chatErr);
                Logger.LogWarning("[AICHAT] native pick: FilePicker.exe missing");
                return;
            }

            try
            {
                string res = Path.Combine(DataRoot, "_pick_result.txt");
                try { if (File.Exists(res)) File.Delete(res); } catch { }
                try { if (File.Exists(res + ".tmp")) File.Delete(res + ".tmp"); } catch { }

                string start = BrowPath(2);   // 图片文件夹起步，可在对话框里随便跳
                if (string.IsNullOrEmpty(start) || !Directory.Exists(start)) start = DataRoot;
                string title = kind == 9 ? "选择角色参考音色音频（2~30秒，≤15MB）"
                             : (kind == 7 || kind == 8) ? "选择要发送的图片"
                             : kind == 6 ? "导入酒馆世界书 JSON"
                             : kind == 5 ? "选择朋友圈配图"
                             : kind == 3 ? "选择头像图片"
                             : kind == 4 ? "选择朋友圈封面"
                             : (kind == 2 ? "选择音乐背景图片" : "选择手机背景图片");
                string filter = kind == 9
                    ? "参考音频文件|*.mp3;*.wav;*.ogg;*.m4a|所有文件|*.*"
                    : kind == 6
                    ? "酒馆世界书 JSON|*.json|所有文件|*.*"
                    : "图片/动图文件|*.png;*.jpg;*.jpeg;*.bmp;*.gif|所有文件|*.*";

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = exe;
                psi.Arguments = Q(res) + " " + Q(start) + " " + Q(title) + " " + Q(filter) + " " + Q("Paralives");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                Process.Start(psi);

                pickResultPath = res;
                pickWaiting = true;
                pickNextCheck = 0f;
                pickDeadline = Time.realtimeSinceStartup + 300f;
                importMsg = "系统窗口已打开 · 选好点「打开」就会用上";
                importMsgUntil = pickDeadline;
                chatErr = "";
                Logger.LogInfo("[AICHAT] native pick opened -> " + start);
            }
            catch (Exception e)
            {
                chatErr = "打不开系统选图窗口：" + e.Message;
                DiagErr("选图", chatErr);
                Logger.LogWarning("[AICHAT] native pick start: " + e.Message);
            }
        }

        private static string Q(string s)
        {
            return "\"" + (s == null ? "" : s) + "\"";
        }

        // 挂在 Update：每 0.25 秒看一眼结果文件，不阻塞、不碰窗口句柄
        private void TickNativePick()
        {
            if (!pickWaiting) return;
            float now = Time.realtimeSinceStartup;
            if (now < pickNextCheck) return;
            pickNextCheck = now + 0.25f;

            try
            {
                if (!File.Exists(pickResultPath))
                {
                    if (now > pickDeadline)
                    {
                        pickWaiting = false;
                        importMsg = "没等到选图结果，可以重新点「浏览…」";
                        importMsgUntil = now + 10f;
                    }
                    return;
                }

                string s = File.ReadAllText(pickResultPath, new UTF8Encoding(false)).Trim();
                try { File.Delete(pickResultPath); } catch { }

                pickWaiting = false;
                importMsgUntil = 0f;

                if (s.Length == 0)
                {
                    importMsg = "已取消，背景没变";
                    importMsgUntil = now + 8f;
                    return;
                }
                if (s.StartsWith("ERR:", StringComparison.Ordinal))
                {
                    chatErr = "选图窗口出错：" + s.Substring(4);
                    DiagErr("选图", chatErr);
                    return;
                }
                if (!File.Exists(s))
                {
                    chatErr = "选的文件不见了：" + s;
                    DiagErr("选图", chatErr);
                    return;
                }

                if (pickKind == 9) VoiceImportRefFromFile(s);    // 角色语音条参考音色
                else if (pickKind == 8) RoomSendImageFromFile(s);// 群聊发送图片
                else if (pickKind == 7) ChatSendImageFromFile(s);// 私聊发送图片
                else if (pickKind == 6) WbImportFromFile(s);     // 酒馆世界书 JSON
                else if (pickKind == 3) ImportAvatarFrom(s);     // 头像：直接复制进头像目录
                else if (pickKind == 5) MomentsImgSet(s);        // 发朋友圈时挑的配图
                else if (pickKind == 4) CoverSetFile(s);         // 朋友圈封面
                else BrowsePick(s);                              // 背景 / 音乐背景
                Logger.LogInfo("[AICHAT] native pick result kind=" + pickKind + " -> " + Path.GetFileName(s));
            }
            catch (Exception e)
            {
                // 正在写 / 被杀软临时占用：下一帧再看，别把等待状态丢掉
                if (!File.Exists(pickResultPath)) return;
                pickWaiting = false;
                chatErr = "读取选图结果失败：" + e.Message;
                Logger.LogWarning("[AICHAT] native pick tick: " + e.Message);
            }
        }
    }
}
