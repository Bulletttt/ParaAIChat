// Motion.cs —— 手机界面的动效核心
//
// 参数全部来自 apple-design 技能（WWDC《Designing Fluid Interfaces》）：
//   · 用**弹簧**而不是固定时长的缓动：阻尼比 1.0 = 不过冲（绝大多数 UI），
//     0.8~0.9 = 带一点回弹，只给「手势本身带速度」的场合（上滑关闭）。
//   · 弹簧天生可打断：它从**当前值**继续走，不需要先跳回目标再重来。
//   · 手势松手时把**手指速度交接**给弹簧（§5），关闭还是回弹用速度（符号 + 动量投射）决定，
//     而不是只看拖了多远（§6）—— 这才是「跟手」的来源。
// 各页面只读进度值，不自己算时间。

using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        // ---------- 缓动 ----------
        // cubic-bezier(0.16, 1, 0.3, 1) 的近似：起步极快、尾部很长
        private static float EaseOutExpo(float t)
        {
            t = Mathf.Clamp01(t);
            return t >= 1f ? 1f : 1f - Mathf.Pow(2f, -10f * t);
        }

        // 比 expo 平缓一档：前 20% 走 59%（expo 要走 75%），低帧率下也看得见过程
        private static float EaseOutQuart(float t)
        {
            t = Mathf.Clamp01(t);
            float u = 1f - t;
            return 1f - u * u * u * u;
        }

        private static float EaseOutCubic(float t)
        {
            t = Mathf.Clamp01(t);
            float u = 1f - t;
            return 1f - u * u * u;
        }

        // 轻微过冲（图标入场、"弹一下"用）
        private static float EaseOutBack(float t, float s)
        {
            t = Mathf.Clamp01(t) - 1f;
            return 1f + t * t * ((s + 1f) * t + s);
        }

        // 指数逼近：用于跟随型动画（播放页滑入等），帧率无关
        private static float ExpApproach(float cur, float target, float dt, float speed)
        {
            return Mathf.Lerp(cur, target, 1f - Mathf.Exp(-speed * dt));
        }

        // 以矩形中心为基准缩放
        private static Rect CenterScale(Rect r, float s)
        {
            float w = r.width * s, h = r.height * s;
            return new Rect(r.x + (r.width - w) * 0.5f, r.y + (r.height - h) * 0.5f, w, h);
        }

        // ---------- 弹簧 ----------
        // 阻尼比（damping）：1.0 = 临界阻尼、不过冲；< 1 = 过冲、会弹。
        // 响应（response）：数值多快到达目标，单位秒。**不是时长** —— 收敛时间由参数涌现。
        // 积分用半隐式欧拉，按 4.5ms 一片切片，帧率再低也不会炸。
        private struct Spring
        {
            public float value, velocity;

            public void Snap(float v) { value = v; velocity = 0f; }

            public void Step(float target, float dt, float response, float damping)
            {
                float w = 6.2831853f / Mathf.Max(0.05f, response);
                float k = w * w;
                float c = 2f * damping * w;
                int n = Mathf.Clamp(Mathf.CeilToInt(dt / 0.0045f), 1, 16);
                float h = dt / n;
                for (int i = 0; i < n; i++)
                {
                    float acc = -k * (value - target) - c * velocity;
                    velocity += acc * h;
                    value += velocity * h;
                }
            }

            public bool Settled(float target)
            {
                return Mathf.Abs(value - target) < 0.004f && Mathf.Abs(velocity) < 0.05f;
            }
        }

        // ---------- 全局动画状态 ----------
        // ⚠️ 这些值只在 Update() 里推进（每帧恰好一次）。OnGUI 每帧会被调用 2~3 次，
        // 在里面累加 dt 会让动画快 2~3 倍 —— 这是之前「转场像瞬间完成」的真凶。
        private Spring sPanel, sPg, sTab, sPlayer, sClose;

        private int pgPrev = -2;         // 上一次的 page，用来检测切换
        private int pgFrom = -2;         // 正在离场的那一页
        private bool skipPgOnce = false; // 上滑关闭已经播过动画，别再叠一次
        private int pgDir = 1;           // 1 = 开 App（新页长出）；-1 = 回主屏
        private float pgT = 1f;          // 页面转场 0→1（弹簧输出）

        // 上滑关闭：拖动时 closeT 由手指位移直接驱动（1:1），松手交给弹簧
        private float closeT = 0f;
        private bool hsHolding = false;
        private float hsTo = 0f;         // 松手后的目标：1 = 关掉，0 = 弹回
        private float hsVel = 0f;        // 手指速度（closeT / 秒），松手时交接给弹簧
        private float hsPrevT = 0f;
        private float hsPrevClose = 0f;

        private float homeT = 1f;        // 主屏图标依次入场（时间轴，不是弹簧）
        private float homeStart = -999f;
        private bool wasOpen = false;

        private int pressIdx = -1;       // 正在按下的图标
        private float pressT = 1f;
        private float pressStart = -999f;

        private int nsTabSeen = -1;      // 音乐 app 的 tab
        private float tabT = 1f;

        // 转场进行中：页面在做缩放，页面里的状态栏会跟着缩，和外壳那条错开
        private bool pageTransitionActive = false;

        private float playerT = 0f;      // 播放页弹出
        private bool nsPlayerPrev = false;

        // F8 慢放：只是把动画时间轴拉长，方便看清每条曲线的中间态
        private float motionScale = 1f;

        private float Dur(float seconds) { return seconds / Mathf.Max(0.05f, motionScale); }

        private void MotionTick()
        {
            // 慢放只是把时间轴拉长，参数本身不变 —— 曲线形状和在正常速度下完全一致
            float raw = Time.unscaledDeltaTime;
            if (raw <= 0f) raw = 1f / 60f;
            // ⚠️ 弹簧积分用的是「动画时间」，慢放要让时间**流得更慢**，所以是乘不是除。
            // 写成除以 motionScale 会变成快放（20 倍慢放 → 20 倍快进），弹簧一两帧就冲完。
            float dt = Mathf.Min(raw, 0.05f) * Mathf.Clamp(motionScale, 0.02f, 4f);
            float now = Time.unscaledTime;

            if (open && !wasOpen) homeStart = now;
            wasOpen = open;

            if (page != pgPrev)
            {
                bool skipped = skipPgOnce;
                if (skipPgOnce) { skipPgOnce = false; pgFrom = page; }
                else
                {
                    pgFrom = pgPrev;
                    // 方向按「目标页是不是上一页的父页」判断，而不是比较层级：
                    // 「我的账号」既能从主屏进、也能从朋友圈进（meFrom 两种），
                    // 用层级猜会把 朋友圈→我的 当成返回、我的→朋友圈 当成进入，正好反了
                    // （她说的"我的资料页没做退出"就是这个）。
                    pgDir = (page == 0) ? -1 : (page == ParentOf(pgPrev) ? -1 : 1);
                    sPg.Snap(0f);          // 新的一次转场从 0 开始
                }
                Logger.LogInfo("[PAGE] " + pgPrev + " → " + page + " skip=" + skipped
                    + " from=" + pgFrom + " dir=" + pgDir + " pgT=" + pgT.ToString("F2")
                    + " scale=" + motionScale.ToString("F2"));
                // 回主屏不再重播图标入场：以前这里把 homeStart 重置成 now，
                // 每次退出 App 整屏图标都会依次淡入 + 回弹一次，很晃眼。
                // 入场只在「打开手机面板」时播一次（上面的 open && !wasOpen）。
                pgPrev = page;
            }
            if (nsTab != nsTabSeen) { nsTabSeen = nsTab; sTab.Snap(0f); }
            nsPlayerPrev = nsPlayer;

            // 面板开合：临界阻尼、响应 0.30 —— 干脆、不弹
            sPanel.Step(open ? 1f : 0f, dt, 0.30f, 1.0f);
            // 页面转场：开 App 时新页「长」出来，稍微柔一点
            sPg.Step(1f, dt, 0.34f, 1.0f);
            // tab 切换：更快、更利落
            sTab.Step(1f, dt, 0.24f, 1.0f);
            // 播放页：仿网易云从容丝滑上拉/下落 —— 临界阻尼 1.0、响应 0.44（绝不急躁、无生硬弹跳）
            sPlayer.Step(nsPlayer ? 1f : 0f, dt, 0.44f, 1.0f);

            // ⚠️ 弹簧是渐近逼近，永远不会正好等于 1。判定「转场结束」用的是 pgT < 1f，
            // 不把它钉到 1，就会永远停在 0.9999 —— 旧页面一直以 90% 画在新页面上（看着像页面小了一圈）。
            if (sPg.Settled(1f)) sPg.Snap(1f);
            if (sTab.Settled(1f)) sTab.Snap(1f);
            if (sPanel.Settled(open ? 1f : 0f)) sPanel.Snap(open ? 1f : 0f);
            if (sPlayer.Settled(nsPlayer ? 1f : 0f)) sPlayer.Snap(nsPlayer ? 1f : 0f);

            anim = Mathf.Clamp01(sPanel.value);
            pgT = Mathf.Clamp01(sPg.value);
            tabT = Mathf.Clamp01(sTab.value);
            playerT = Mathf.Clamp01(sPlayer.value);

            homeT = Mathf.Clamp01((now - homeStart) / Dur(0.42f));
            pressT = Mathf.Clamp01((now - pressStart) / Dur(0.18f));
            pageTransitionActive = (pgFrom != page && pgT < 0.999f) || closeT > 0.002f;

            // 上滑关闭：按住时 closeT 已经由手指写好了，这里只管松手之后
            if (hsHolding)
            {
                sClose.value = closeT;
                sClose.velocity = 0f;
            }
            else
            {
                sClose.Step(hsTo, dt, 0.30f, 0.85f);
                closeT = Mathf.Clamp01(sClose.value);
                if (hsTo >= 0.999f && sClose.Settled(1f))
                {
                    closeT = 0f; hsTo = 0f; sClose.Snap(0f);
                    // 一次上滑直接回桌面：播放页 / 队列 / 登录页一起收掉，不再分两段
                    if (nsPlayer) nsPlayer = false;
                    if (nsQueueOpen) nsQueueOpen = false;
                    if (qrOpen) QrClose();
                    if (page != 0) { skipPgOnce = true; page = 0; }
                }
                else if (hsTo < 0.001f && sClose.Settled(0f))
                {
                    closeT = 0f; sClose.Snap(0f);
                }
            }
            if (!open || (page == 0 && !nsPlayer)) { closeT = 0f; hsHolding = false; hsTo = 0f; }

            // 慢放或转场进行中才打点（平时静默）
            if ((motionScale < 1f || pageTransitionActive) && now - mLogT > 0.25f)
            {
                mLogT = now;
                Logger.LogInfo("[MOTION] pgT=" + pgT.ToString("F3") + " from=" + pgFrom + " page=" + page
                    + " panel=" + anim.ToString("F2") + " playerT=" + playerT.ToString("F2")
                    + " close=" + closeT.ToString("F2") + " scale=" + motionScale.ToString("F2"));
            }
        }

        private float mLogT = 0f;

        // 按压开始（PhoneHome 里按下图标时调用）
        private void PressStart(int idx)
        {
            pressIdx = idx;
            pressStart = Time.unscaledTime;
        }

        // 页面转场进度：弹簧已经负责曲线，这里不再叠缓动
        private float PgEase() { return pgT; }

        // 页面内容的变换
        private Matrix4x4 PgMatrix()
        {
            float e = PgEase();
            float off = (1f - e) * pgDir * PW * 0.32f;
            return Matrix4x4.TRS(new Vector3(off, 0f, 0f), Quaternion.identity, Vector3.one);
        }
    }
}
