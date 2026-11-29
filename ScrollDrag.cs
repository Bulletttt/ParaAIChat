// ScrollDrag.cs —— 按住拖动滚动（含惯性）+ 底部上滑回桌面
//
// Unity 自带的 ScrollView 只认滚轮：在游戏里滚轮要先让窗口拿到焦点，手指在触控板上
// 一点点推也很别扭。这里补一套「按住往上推就滚」的手感，松手还有一点惯性，
// 用在通讯录、聊天、朋友圈、群聊、相册、网易云的歌单/搜索结果这些长列表上。
//
// 注意：所有矩形都是「当前 GUI 空间」的坐标，所以必须在设置好矩阵之后再调用。

using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        private string dgKey = "";
        private bool dgArmed, dgDragging;
        private Vector2 dgDownMouse, dgDownScroll;
        private float dgLastY, dgLastT, dgVel;
        private string dgFlingKey = "";
        private float dgFlingVel;

        // key：每张列表一个唯一名字（否则两个列表会抢同一个拖动）
        // view：列表可视区域；contentH：内容总高度
        private Vector2 DragScroll(string key, Rect view, Vector2 scroll, float contentH)
        {
            float maxY = Mathf.Max(0f, contentH - view.height);
            if (maxY <= 0.5f) return scroll;    // 内容没超出可视区就不用拖

            Event e = Event.current;
            if (e != null)
            {
                if (e.type == EventType.MouseDown && e.button == 0 && view.Contains(e.mousePosition))
                {
                    dgKey = key; dgArmed = true; dgDragging = false;
                    dgDownMouse = e.mousePosition; dgDownScroll = scroll;
                    dgLastY = e.mousePosition.y; dgLastT = Time.unscaledTime; dgVel = 0f;
                    dgFlingKey = ""; dgFlingVel = 0f;
                }
                else if (dgArmed && dgKey == key && e.type == EventType.MouseDrag)
                {
                    float dy = e.mousePosition.y - dgDownMouse.y;
                    // 先走 7px 再算拖动：这样点一下（选歌、进详情）不会被当成拖动
                    if (!dgDragging && Mathf.Abs(dy) > 7f)
                    {
                        dgDragging = true;
                        // 关键：不清掉 hotControl，手指抬起时那一行按钮仍会认为"我被按着"，
                        // 于是拖动会被当成一次点击（实测会直接点进歌单）。
                        GUIUtility.hotControl = 0;
                    }
                    if (dgDragging)
                    {
                        scroll.y = Mathf.Clamp(dgDownScroll.y - dy, 0f, maxY);
                        float now = Time.unscaledTime;
                        float dt = Mathf.Max(0.001f, now - dgLastT);
                        dgVel = Mathf.Lerp(dgVel, (e.mousePosition.y - dgLastY) / dt, 0.55f);
                        dgLastY = e.mousePosition.y; dgLastT = now;
                        e.Use();   // 拖住了就别让里面的按钮继续收事件
                    }
                }
                else if (e.type == EventType.MouseUp)
                {
                    if (dgDragging && dgKey == key && Mathf.Abs(dgVel) > 80f)
                    {
                        dgFlingKey = key;
                        dgFlingVel = -dgVel;    // 手指往上推 → 松手后内容继续往上走
                    }
                    if (dgDragging && dgKey == key)
                    {
                        // 只在慢放模式下打点，平时不刷日志
                        if (motionScale < 1f)
                            Logger.LogInfo("[SCROLL] " + key + " y=" + scroll.y.ToString("F0") + " / " + maxY.ToString("F0"));
                    }
                    dgArmed = false; dgDragging = false;
                }
            }

            // 惯性：指数衰减，大致滑 0.4~0.6 秒；到顶/到底立刻停住
            if (dgFlingKey == key && Mathf.Abs(dgFlingVel) > 6f)
            {
                float dt = Mathf.Min(0.05f, Time.unscaledDeltaTime);
                float before = scroll.y;
                scroll.y = Mathf.Clamp(before + dgFlingVel * dt, 0f, maxY);
                dgFlingVel *= Mathf.Exp(-4.5f * dt);
                if (Mathf.Abs(scroll.y - before) < 0.01f || Mathf.Abs(dgFlingVel) <= 6f) dgFlingKey = "";
            }
            return scroll;
        }
    }
}
