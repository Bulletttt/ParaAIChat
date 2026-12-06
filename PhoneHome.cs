// PhoneHome.cs —— 主屏幕 + 设置 + 备忘录 + 相册 + 音乐
// page 0 主屏幕 / 9 设置 / 10 备忘录 / 11 相册 / 12 音乐

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        // ================= 主屏幕 =================
        private class AppDef
        {
            public string name;     // 图标下的名字
            public string glyph;    // 图标中间的单字
            public Color col;       // 图标底色
            public int page;
            public AppDef(string n, string g, Color c, int p) { name = n; glyph = g; col = c; page = p; }
        }

        private static readonly AppDef[] Apps = new AppDef[]
        {
            // 通讯录 / 群聊 / 朋友圈 合并成「微信」(page 14)，里面用底部四 tab 分流。
            // 其余 app 不变，颜色沿用原来的白灰扁平一套。
            new AppDef("微信",   "信", new Color(0.400f, 0.522f, 0.686f), 14),   // 雾蓝灰
            new AppDef("音乐",   "乐", new Color(1.000f, 0.231f, 0.188f), 12),   // #FF3B30
            new AppDef("相册",   "相", new Color(0.686f, 0.322f, 0.871f), 11),   // #AF52DE
            new AppDef("备忘录", "记", new Color(1.000f, 0.584f, 0.000f), 10),   // #FF9500
            new AppDef("我的",   "我", new Color(0.345f, 0.337f, 0.839f), 8),    // #5856D6
            new AppDef("设置",   "设", new Color(0.557f, 0.557f, 0.576f), 9),    // #8E8E93
            new AppDef("附近",   "近", new Color(0.180f, 0.720f, 0.620f), 27),   // 翡翠青
            new AppDef("世界书", "书", new Color(0.545f, 0.361f, 0.965f), 28),   // 星紫
            new AppDef("片场",   "影", new Color(0.950f, 0.440f, 0.380f), 36),   // 珊瑚胶片红
        };

        private static Texture2D[] appIcons;
        private GUIStyle sIcon, sAppName, sClockBig, sClockSub;

        // 图标贴图按缩放重绘（BuildAssets 会调用）
        private void BuildAppIcons()
        {
            float S = sc;
            if (appIcons == null) appIcons = new Texture2D[Apps.Length];
            for (int i = 0; i < Apps.Length; i++)
            {
                if (appIcons[i] != null) Destroy(appIcons[i]);
                // 底色（渐变 + 顶光 + 内描边 + 相册风车/备忘录标题带）都由 AppIconTex 生成，
                // 符号层单独一张，绘制时叠上去
                appIcons[i] = AppIconTex(i, (int)(60 * S));
            }
            BuildAppGlyphs(S);   // 实心符号，跟着缩放一起重建
        }

        private void BuildPhoneStyles()
        {
            if (sIcon == null)
            {
                sIcon = MakeStyle(26, Color.white, FontStyle.Bold, TextClipping.Overflow);
                sIcon.alignment = TextAnchor.MiddleCenter;
                sAppName = MakeStyle(12, Color.white, FontStyle.Normal, TextClipping.Overflow);
                sAppName.alignment = TextAnchor.UpperCenter;
            }
            sIcon.normal.textColor = Color.white;
            // 深色壁纸下图标名必须是白的：日间主题的 th.Text 是近黑，压在暗壁纸上等于隐形
            bool onDarkWall = bgWallPhone != null && bgIsDark;
            // 深色壁纸 → 白字；浅色壁纸 → 中灰（参考图里图标名就是中灰，不是纯黑）
            sAppName.normal.textColor = onDarkWall ? new Color(1f, 1f, 1f, 0.94f)
                : (bgWallPhone != null ? new Color(0.30f, 0.32f, 0.36f, 1f) : th.Text);

            if (sClockBig == null)
            {
                // 参考图里的时钟是细体、居中、很大；粗体会显得笨
                sClockBig = MakeStyle(52, Color.white, FontStyle.Normal, TextClipping.Overflow);
                sClockBig.alignment = TextAnchor.MiddleCenter;
                sClockSub = MakeStyle(13, Color.white, FontStyle.Normal, TextClipping.Overflow);
                sClockSub.alignment = TextAnchor.MiddleCenter;
            }
            bool darkWall = bgWallPhone != null && bgIsDark;
            sClockBig.normal.textColor = darkWall ? new Color(1f, 1f, 1f, 0.96f)
                : (bgWallPhone != null ? new Color(0.16f, 0.18f, 0.22f, 0.92f) : th.Text);
            sClockSub.normal.textColor = darkWall ? new Color(1f, 1f, 1f, 0.66f)
                : (bgWallPhone != null ? new Color(0.34f, 0.36f, 0.41f, 0.92f) : th.Sub);
        }

        private void DrawHome(float top)
        {
            BuildPhoneStyles();
            BuildAppUi();
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;

            bool modern = (uiSkin >= 1);
            sClockBig.fontStyle = modern ? FontStyle.Bold : FontStyle.Normal;

            if (modern)
            {
                // 现代主屏排版：日期在上 + 粗体大时钟在下（夜之城 2077 附加全息前缀 + 红青色差）
                if (uiSkin == 5)
                {
                    Color oldSub = sClockSub.normal.textColor;
                    sClockSub.normal.textColor = WxBadgeC;
                    GUI.Label(new Rect(px, top + 6f, pw, 18f),
                        "HOLOCALL // " + WeekCn(DateTime.Now.DayOfWeek) + " · " + DateTime.Now.ToString("MM月dd日"), sClockSub);
                    sClockSub.normal.textColor = oldSub;

                    string nowStr = DateTime.Now.ToString("HH:mm");
                    Rect ckR = new Rect(px, top + 24f, pw, 62f);
                    Color oldBig = sClockBig.normal.textColor;
                    sClockBig.normal.textColor = new Color(WxBadgeC.r, WxBadgeC.g, WxBadgeC.b, 0.65f);
                    GUI.Label(new Rect(ckR.x - 1.5f, ckR.y, ckR.width, ckR.height), nowStr, sClockBig);
                    sClockBig.normal.textColor = new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.72f);
                    GUI.Label(new Rect(ckR.x + 1.5f, ckR.y, ckR.width, ckR.height), nowStr, sClockBig);
                    sClockBig.normal.textColor = oldBig;
                    GUI.Label(ckR, nowStr, sClockBig);
                }
                else
                {
                    GUI.Label(new Rect(px, top + 6f, pw, 18f),
                        WeekCn(DateTime.Now.DayOfWeek) + " · " + DateTime.Now.ToString("MM月dd日"), sClockSub);
                    GUI.Label(new Rect(px, top + 24f, pw, 62f), DateTime.Now.ToString("HH:mm"), sClockBig);
                }

                // 最新消息小组件卡片（读真实会话预览，点击直达聊天或微信）
                DrawHomeMsgWidget(new Rect(px, top + 100f, pw, 64f));
            }
            else
            {
                // 原版经典排版：细体大时钟在上 + 日期在下
                GUI.Label(new Rect(px, top + 6f, pw, 62f), DateTime.Now.ToString("HH:mm"), sClockBig);
                GUI.Label(new Rect(px, top + 68f, pw, 18f),
                    DateTime.Now.ToString("MM/dd") + "  " + WeekCn(DateTime.Now.DayOfWeek), sClockSub);
            }

            // App 网格：10 个图标采用 4 列布局（像真 iPhone 主屏，上方小组件 + 底部 Dock 间距刚好）
            int cols = 4;
            float cell = pw / cols;
            float iconSize = modern ? 54f : 56f;
            float rowH = iconSize + 22f + 10f;
            float gy = modern ? (top + 176f) : (top + 104f);
            for (int i = 0; i < Apps.Length; i++)
            {
                int r = i / cols, c = i % cols;
                float cx = px + c * cell + (cell - iconSize) / 2f;
                float cy = gy + r * rowH;

                // 依次入场（每个晚 50ms，带回弹）+ 按压缩小再弹回
                float st = Mathf.Clamp01((homeT - i * 0.032f) / 0.55f);
                float isc = 0.80f + 0.20f * EaseOutBack(st, 1.06f);
                if (pressIdx == i) isc *= 1f - 0.07f * (1f - EaseOutCubic(pressT));

                Rect hit = new Rect(cx, cy, iconSize, iconSize);
                GUI.color = new Color(1f, 1f, 1f, Mathf.Clamp01(panelAlpha * st * 1.8f));
                GUI.DrawTexture(CenterScale(hit, isc), appIcons[i]);
                DrawAppGlyph(CenterScale(hit, isc), i);
                GUI.color = new Color(1f, 1f, 1f, panelAlpha);

                // 微信图标右上角挂未读红点
                if (i == 0)
                {
                    int unHome = WxUnreadTotal();
                    if (unHome > 0) WxBadge(new Rect(hit.x + iconSize - 16f, hit.y - 4f, 18f, 18f), unHome);
                }
                // 附近图标右上角：检测到附近有人面对面交谈时挂青绿实时徽标
                if (i == 6 && NearbyActiveCount > 0)
                {
                    Rect nbDot = new Rect(hit.x + iconSize - 15f, hit.y - 3f, 16f, 16f);
                    ApFill(nbDot, 8f, uiSkin == 5 ? WxBadgeC : new Color(0.16f, 0.82f, 0.58f, 1f));
                    GUI.Label(nbDot, NearbyActiveCount.ToString(),
                        St(9, uiSkin == 5 ? C(0.05f, 0.05f, 0.08f) : Color.white, TextAnchor.MiddleCenter, false));
                }

                // 点击判定用未缩放的矩形，缩到 80% 时边缘也好点
                if (!homeGamesFolderOpen && Event.current.type == EventType.MouseDown && hit.Contains(Event.current.mousePosition))
                { PressStart(i); }
                if (!homeGamesFolderOpen && GUI.Button(hit, GUIContent.none, GUIStyle.none))
                {
                    // 转场从这个图标的位置长出来（iOS 点开 App 的观感）
                    pgAnchor = new Vector2((cx + iconSize * 0.5f) / PW, (cy + iconSize * 0.5f) / H);
                    int ap = Apps[i].page;
                    if (ap >= 0 && ap < pgIconAnchorSet.Length)
                    { pgIconAnchor[ap] = pgAnchor; pgIconAnchorSet[ap] = true; }
                    if (ap == 8) meFrom = 0;      // 从主屏图标进「我的账号」→ 返回回主屏
                    if (ap == 36) studioFrom = 0; // 从主屏图标进「片场」→ 返回回主屏
                    page = ap;
                    if (ap == 14) Refresh();   // 进微信前把家庭成员读出来
                }
                GUI.color = new Color(1f, 1f, 1f, panelAlpha * Mathf.Clamp01(st * 1.6f));
                GUI.Label(new Rect(px + c * cell, cy + iconSize + 6f, cell, 18f), Apps[i].name, sAppName);
                GUI.color = new Color(1f, 1f, 1f, panelAlpha);
            }

            // 第 9 格：iOS 风格「游戏」App 文件夹（刚好把 3×3 主屏网格补齐对称！里面放各种小游戏）
            {
                int fi = Apps.Length;
                int fr = fi / cols, fc = fi % cols;
                float fcx = px + fc * cell + (cell - iconSize) / 2f;
                float fcy = gy + fr * rowH;
                float fst = Mathf.Clamp01((homeT - fi * 0.032f) / 0.55f);
                float fisc = 0.80f + 0.20f * EaseOutBack(fst, 1.06f);
                if (pressIdx == fi) fisc *= 1f - 0.07f * (1f - EaseOutCubic(pressT));

                Rect fHit = new Rect(fcx, fcy, iconSize, iconSize);
                Rect fDraw = CenterScale(fHit, fisc);
                GUI.color = new Color(1f, 1f, 1f, Mathf.Clamp01(panelAlpha * fst * 1.8f));
                // 毛玻璃文件夹外框 + 内部 2×2 缩略小游戏图标预览
                Color fBg = darkMode ? new Color(1f, 1f, 1f, 0.16f) : new Color(0.12f, 0.14f, 0.20f, 0.12f);
                Color fRim = darkMode ? new Color(1f, 1f, 1f, 0.22f) : new Color(1f, 1f, 1f, 0.55f);
                ApFill(new Rect(fDraw.x - 1f, fDraw.y - 1f, fDraw.width + 2f, fDraw.height + 2f), 15f, fRim);
                ApFill(fDraw, 14f, fBg);
                float padM = fDraw.width * 0.14f;
                float gapM = fDraw.width * 0.09f;
                float miniS = (fDraw.width - padM * 2f - gapM) * 0.5f;
                Color[] miniCols = new Color[]
                {
                    new Color(0.95f, 0.28f, 0.36f, 1f),  // 谁是卧底
                    new Color(0.14f, 0.72f, 0.56f, 1f),  // 海龟汤
                    new Color(0.35f, 0.36f, 0.86f, 1f),  // 狼人杀
                    new Color(0.88f, 0.52f, 0.16f, 1f)   // 剧本杀
                };
                string[] miniGlyphs = new string[] { "卧", "汤", "狼", "剧" };
                for (int mi = 0; mi < 4; mi++)
                {
                    float mx = fDraw.x + padM + (mi % 2) * (miniS + gapM);
                    float my = fDraw.y + padM + (mi / 2) * (miniS + gapM);
                    Rect mr = new Rect(mx, my, miniS, miniS);
                    ApFill(mr, 5f, miniCols[mi]);
                    if (miniGlyphs[mi].Length > 0)
                        GUI.Label(mr, miniGlyphs[mi], St(9, Color.white, TextAnchor.MiddleCenter, true));
                }
                GUI.color = new Color(1f, 1f, 1f, panelAlpha);

                if (!homeGamesFolderOpen && Event.current.type == EventType.MouseDown && fHit.Contains(Event.current.mousePosition))
                    PressStart(fi);
                if (!homeGamesFolderOpen && GUI.Button(fHit, GUIContent.none, GUIStyle.none))
                {
                    homeGamesFolderOpen = true;
                    homeFolderHint = "";
                }
                GUI.color = new Color(1f, 1f, 1f, panelAlpha * Mathf.Clamp01(fst * 1.6f));
                GUI.Label(new Rect(px + fc * cell, fcy + iconSize + 6f, cell, 18f), "游戏", sAppName);
                GUI.color = new Color(1f, 1f, 1f, panelAlpha);
            }

            // 底部 Dock：半透明圆角条 + 图标（真手机 Dock 不带文字）
            float dockH = 72f;
            float dockY = PanelRect.y + H - dockH - 34f;
            Rect dock = new Rect(px - 6f, dockY, pw + 12f, dockH);
            Color dockOld = GUI.color;
            GUI.color = Color.white;
            if (modern && bgWallPhone == null)
            {
                ApFill(new Rect(dock.x - 1f, dock.y - 1f, dock.width + 2f, dock.height + 2f), 25f, WxLine);
                ApFill(dock, 24f, WxFloat);
            }
            else
            {
                DrawGlass("dock", dock, bgWallPhone, 30f, th.Panel);
            }
            GUI.color = dockOld;

            int[] dockApps = { 0, 1, -1, 5 };   // 微信 / 音乐 / B站(-1) / 设置
            float dIcon = 54f;
            float dcw = pw / dockApps.Length;
            for (int k = 0; k < dockApps.Length; k++)
            {
                int idx = dockApps[k];
                float dx = px + k * dcw + (dcw - dIcon) / 2f;
                float dy = dockY + (dockH - dIcon) / 2f;

                // Dock 图标比主屏晚一点点入场，排成一小段连续感
                float st = Mathf.Clamp01((homeT - (0.26f + k * 0.03f)) / 0.52f);
                float dsc = 0.84f + 0.16f * EaseOutBack(st, 1.05f);
                if (pressIdx == 100 + k) dsc *= 1f - 0.07f * (1f - EaseOutCubic(pressT));

                Rect ir = new Rect(dx, dy, dIcon, dIcon);
                Rect dr = CenterScale(ir, dsc);
                GUI.color = new Color(1f, 1f, 1f, Mathf.Clamp01(panelAlpha * st * 1.8f));
                if (idx == -1)
                {
                    // B 站专属高清 SDF 粉色小电视图标
                    GUI.DrawTexture(dr, GetBiliAppIconTex());
                }
                else
                {
                    GUI.DrawTexture(dr, appIcons[idx]);
                    DrawAppGlyph(dr, idx);
                }
                GUI.color = new Color(1f, 1f, 1f, panelAlpha);

                // 微信图标右上角挂未读红点（与上方主屏图标角标位置严格对齐）
                if (idx == 0)
                {
                    int un = WxUnreadTotal();
                    if (un > 0) WxBadge(new Rect(ir.x + dIcon - 15f, ir.y - 4f, 18f, 18f), un);
                }

                if (!homeGamesFolderOpen && Event.current.type == EventType.MouseDown && ir.Contains(Event.current.mousePosition))
                { PressStart(100 + k); }
                if (!homeGamesFolderOpen && GUI.Button(ir, GUIContent.none, GUIStyle.none))
                {
                    if (idx == -1)
                    {
                        OpenBilibiliApp();
                    }
                    else
                    {
                        pgAnchor = new Vector2((dx + dIcon * 0.5f) / PW, (dy + dIcon * 0.5f) / H);
                        int ap = Apps[idx].page;
                        if (ap >= 0 && ap < pgIconAnchorSet.Length)
                        { pgIconAnchor[ap] = pgAnchor; pgIconAnchorSet[ap] = true; }
                        if (ap == 8) meFrom = 0;      // 从主屏图标进「我的账号」→ 返回回主屏
                        page = ap;
                        if (ap == 14) Refresh();   // 进微信前把家庭成员读出来
                    }
                }
            }

            // iOS 风格展开态「游戏」文件夹浮层
            if (homeGamesFolderOpen) DrawGamesFolderOverlay();

            // Home 条由 ParaAIChat.OnGUI 统一画一条，这里不再重复画（之前叠成两道灰线）
        }

        private bool homeGamesFolderOpen = false;
        private string homeFolderHint = "";

        private void DrawGamesFolderOverlay()
        {
            // 圆角深色半透暗幕，点卡片外任意处收起文件夹
            ApFill(PanelRect, RADIUS, new Color(0f, 0f, 0f, 0.64f));

            float fw = PW - PAD * 2f - 8f;
            float fh = 296f;
            float fx = PanelRect.x + (PW - fw) * 0.5f;
            float fy = PanelRect.y + (H - fh) * 0.46f;
            Rect card = new Rect(fx, fy, fw, fh);

            ApFill(new Rect(card.x - 1f, card.y - 1f, card.width + 2f, card.height + 2f), 25f,
                new Color(1f, 1f, 1f, 0.24f));
            ApFill(card, 24f, darkMode
                ? new Color(0.14f, 0.15f, 0.20f, 0.96f)
                : new Color(0.97f, 0.98f, 1.00f, 0.97f));

            // 标题放在磨砂卡片内部顶部，绝不和背后主屏小组件文字撞车
            GUI.Label(new Rect(fx, fy + 14f, fw, 26f), "游戏",
                St(16, WxInk, TextAnchor.MiddleCenter, true));

            if (Event.current.type == EventType.MouseDown && !card.Contains(Event.current.mousePosition))
            {
                homeGamesFolderOpen = false;
                Event.current.Use();
                return;
            }

            string[] gNames = new string[] { "谁是卧底", "海龟汤", "狼人杀", "剧本杀", "游戏设置" };
            string[] gGlyphs = new string[] { "卧", "汤", "狼", "剧", "" };
            string[] gSubs = new string[] { "4到6人", "单人/组队", "5到8人", "4人推理本", "Token/智商" };
            Color[] gCols = new Color[]
            {
                new Color(0.94f, 0.26f, 0.35f, 1f),
                new Color(0.14f, 0.72f, 0.56f, 1f),
                new Color(0.35f, 0.36f, 0.86f, 1f),
                new Color(0.88f, 0.52f, 0.16f, 1f),
                new Color(0.42f, 0.45f, 0.52f, 1f)
            };

            float cellW = (fw - 24f) / 3f;
            float icS = 54f;
            float gy0 = fy + 50f;
            float rowStep = 104f;
            for (int i = 0; i < gNames.Length; i++)
            {
                int row = i / 3;
                int col = i % 3;
                float ix = fx + 12f + col * cellW + (cellW - icS) * 0.5f;
                float iy = gy0 + row * rowStep;
                Rect ir = new Rect(ix, iy, icS, icS);
                ApFill(ir, 14f, gCols[i]);
                if (gGlyphs[i].Length > 0)
                    GUI.Label(ir, gGlyphs[i], St(22, Color.white, TextAnchor.MiddleCenter, true));
                else
                    IcDraw(new Rect(ir.x + (icS - 24f) * 0.5f, ir.y + (icS - 24f) * 0.5f, 24f, 24f), "settings", Color.white);
                GUI.Label(new Rect(fx + 12f + col * cellW, iy + icS + 5f, cellW, 18f),
                    gNames[i], St(11, WxInk, TextAnchor.MiddleCenter, true));
                GUI.Label(new Rect(fx + 12f + col * cellW, iy + icS + 22f, cellW, 14f),
                    gSubs[i], St(9, WxSub, TextAnchor.MiddleCenter, false));

                int idx = i;
                if (GUI.Button(new Rect(ix - 4f, iy, icS + 8f, icS + 34f), GUIContent.none, GUIStyle.none))
                {
                    if (idx == 0)
                    {
                        homeGamesFolderOpen = false;
                        pgAnchor = new Vector2((ix + icS * 0.5f - PanelRect.x) / PW, (iy + icS * 0.5f - PanelRect.y) / H);
                        OpenUndercoverGame();
                    }
                    else if (idx == 1)
                    {
                        homeGamesFolderOpen = false;
                        pgAnchor = new Vector2((ix + icS * 0.5f - PanelRect.x) / PW, (iy + icS * 0.5f - PanelRect.y) / H);
                        OpenTurtleSoupGame();
                    }
                    else if (idx == 2)
                    {
                        homeGamesFolderOpen = false;
                        pgAnchor = new Vector2((ix + icS * 0.5f - PanelRect.x) / PW, (iy + icS * 0.5f - PanelRect.y) / H);
                        OpenWerewolfGame();
                    }
                    else if (idx == 3)
                    {
                        homeGamesFolderOpen = false;
                        pgAnchor = new Vector2((ix + icS * 0.5f - PanelRect.x) / PW, (iy + icS * 0.5f - PanelRect.y) / H);
                        OpenJubenshaGame();
                    }
                    else if (idx == 4)
                    {
                        homeGamesFolderOpen = false;
                        pgAnchor = new Vector2((ix + icS * 0.5f - PanelRect.x) / PW, (iy + icS * 0.5f - PanelRect.y) / H);
                        OpenGameSettings();
                    }
                }
            }

            GUI.Label(new Rect(fx + 14f, card.yMax - 38f, fw - 28f, 22f),
                string.IsNullOrEmpty(homeFolderHint) ? "点击空白处收起文件夹" : homeFolderHint,
                St(10, string.IsNullOrEmpty(homeFolderHint) ? WxDim : WxAcc, TextAnchor.MiddleCenter, false));
        }

        private static long WxConvTicks(WxConvInfo cv)
        {
            if (cv == null || string.IsNullOrEmpty(cv.sig)) return 0L;
            int bar = cv.sig.IndexOf('|');
            if (bar < 0 || bar >= cv.sig.Length - 1) return 0L;
            long ticks;
            return long.TryParse(cv.sig.Substring(bar + 1), out ticks) ? ticks : 0L;
        }

        // 现代主屏的最新消息小组件卡片（按真实最后聊天时间排序，优先最新未读，其次最近聊过的联系人）
        private void DrawHomeMsgWidget(Rect r)
        {
            if (members.Count == 0) Refresh();
            WxRefreshConv();

            AssetCharacter pick = null;
            WxConvInfo pickCv = null;
            bool pickUnread = false;
            long pickTicks = -1L;
            for (int i = 0; i < members.Count; i++)
            {
                AssetCharacter c = members[i];
                if (c == null || IsBoundSelf(c)) continue;
                WxConvInfo cv = WxConvOf(c);
                bool un = WxUnreadOf(c) > 0;
                long tk = WxConvTicks(cv);
                bool better = false;
                if (pick == null) better = true;
                else if (un && !pickUnread) better = true;
                else if (un == pickUnread && tk > pickTicks) better = true;
                if (better)
                {
                    pick = c;
                    pickCv = cv;
                    pickUnread = un;
                    pickTicks = tk;
                }
            }

            ApFill(new Rect(r.x - 1f, r.y - 1f, r.width + 2f, r.height + 2f), 19f, WxLine);
            ApFill(r, 18f, WxFloat);

            Rect avR = new Rect(r.x + 12f, r.y + (r.height - 40f) * 0.5f, 40f, 40f);
            if (pick != null)
            {
                WxAvatarCircle(avR, pick, WxFloat);
                Rect dotO = new Rect(avR.x + avR.width - 11f, avR.y + avR.height - 11f, 12f, 12f);
                ApFill(dotO, 6f, WxFloat);
                ApFill(new Rect(dotO.x + 2f, dotO.y + 2f, 8f, 8f), 4f, new Color(0.20f, 0.80f, 0.54f, 1f));
                string nm = NameOf(pick);
                string pv = (pickCv != null && !string.IsNullOrEmpty(pickCv.preview)) ? pickCv.preview : "点开说句话吧";
                string tm = (pickCv != null) ? pickCv.time : "";
                GUI.Label(new Rect(r.x + 62f, r.y + 12f, r.width - 122f, 20f), nm, apBody);
                if (!string.IsNullOrEmpty(tm))
                    GUI.Label(new Rect(r.x + r.width - 60f, r.y + 13f, 48f, 16f), tm, apRight);
                GUI.Label(new Rect(r.x + 62f, r.y + 34f, r.width - 76f, 18f), WxClip(pv, 18), apSub);

                if (GUI.Button(r, GUIContent.none, GUIStyle.none))
                {
                    chatFrom = 0;
                    WxUnreadClear(pick);
                    OpenChat(pick);
                }
            }
            else
            {
                ApFill(avR, 20f, new Color(WxAcc.r, WxAcc.g, WxAcc.b, 0.16f));
                IcDraw(new Rect(avR.x + 10f, avR.y + 10f, 20f, 20f), "messages-square", WxAcc);
                GUI.Label(new Rect(r.x + 62f, r.y + 12f, r.width - 76f, 20f), "微信消息", apBody);
                GUI.Label(new Rect(r.x + 62f, r.y + 34f, r.width - 76f, 18f), "点开查看角色与群聊", apSub);
                if (GUI.Button(r, GUIContent.none, GUIStyle.none))
                {
                    Refresh();
                    page = 14;
                }
            }
        }

        private static string WeekCn(DayOfWeek d)
        {
            switch (d)
            {
                case DayOfWeek.Monday: return "星期一";
                case DayOfWeek.Tuesday: return "星期二";
                case DayOfWeek.Wednesday: return "星期三";
                case DayOfWeek.Thursday: return "星期四";
                case DayOfWeek.Friday: return "星期五";
                case DayOfWeek.Saturday: return "星期六";
                default: return "星期日";
            }
        }

        // 各 App 页统一的返回头（左上角「‹ 标题」）
        private void DrawPageHeader(float top, string title)
        {
            float px = PanelRect.x + PAD;
            Rect back = new Rect(px - 6f, top - 4f, 26f, 30f);
            // 设置页的底是壁纸：深色壁纸时标题也要转白，否则黑字压在暗背景上看不清
            bool onDarkWall = bgWallPhone != null && bgIsDark;
            Color old = sTitle.normal.textColor;
            if (onDarkWall) sTitle.normal.textColor = new Color(1f, 1f, 1f, 0.95f);
            WxBackBtn(new Rect(back.x + 1f, back.y + 2f, 26f, 26f));
            if (GUI.Button(back, GUIContent.none, GUIStyle.none)) page = 0;
            GUI.Label(new Rect(px + 16f, top, PW - PAD * 2f - 20f, 28f), title, sTitle);
            sTitle.normal.textColor = old;
        }

        // ================= 设置 =================
        private void DrawSettings(float top)
        {
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            float y = top + 6f;

            DrawPageHeader(y, "设置");
            y += 44f;

            // 卡片一：外观（行间 1px 分割线）
            float card1H = 88f;                  // 两行各 44pt，跟 iOS 列表行高一致
            GUI.DrawTexture(new Rect(px, y, pw, card1H), tCard);
            GUI.Label(new Rect(px + 16f, y + 11f, 90f, 22f), "主题", sBody);
            DrawSegToggle(new Rect(px + pw - 142f, y + 7f, 124f, 30f), new string[] { "夜间", "日间" }, darkMode ? 0 : 1,
                delegate (int i)
                {
                    darkMode = (i == 0);
                    ApplyTheme();
                    try { if (darkCfg != null) { darkCfg.Value = darkMode; Config.Save(); } } catch { }
                });
            DrawHLine(new Rect(px + 14f, y + 44f, pw - 28f, 1f));   // 1px 发丝分隔线
            GUI.Label(new Rect(px + 16f, y + 55f, 90f, 22f), "大小/字号", sBody);
            int cur = sc < 0.95f ? 0 : (sc < 1.1f ? 1 : 2);
            DrawSegToggle(new Rect(px + pw - 202f, y + 51f, 184f, 30f), new string[] { "小", "中", "大" }, cur,
                delegate (int i) { SetScale(i == 0 ? 0.85f : (i == 1 ? 1f : 1.2f)); });
            y += card1H + 16f;

            // 卡片二：自定义背景（开关 / 模糊度 / 浓度）
            y += DrawBgSettings(px, y, pw) + 16f;

            // 卡片三：数据
            GUI.DrawTexture(new Rect(px, y, pw, 44f), tCard);
            GUI.Label(new Rect(px + 16f, y + 11f, pw - 32f, 22f), "打开数据文件夹", sBody);
            GUI.Label(new Rect(px + pw - 26f, y + 11f, 18f, 22f), "›", sChevron);
            if (GUI.Button(new Rect(px, y, pw, 44f), GUIContent.none, GUIStyle.none)) OpenDataFolder();
            y += 56f;

            GUI.Label(new Rect(px, y, pw, 18f), "版本 v0.6.2 · 快捷键 " + HotkeyLabel() + " · 拍照 Ctrl+P", sSubCenter);
        }

        // 分段选择器（两个/三个并排小按钮，选中的高亮）
        private void DrawSegToggle(Rect r, string[] opts, int sel, Action<int> onPick)
        {
            float w = (r.width - (opts.Length - 1) * 6f) / opts.Length;
            for (int i = 0; i < opts.Length; i++)
            {
                Rect b = new Rect(r.x + i * (w + 6f), r.y, w, r.height);
                Color old = GUI.color;
                GUI.color = (i == sel) ? th.Accent : th.Card;
                GUI.DrawTexture(b, tCardWhite);
                GUI.color = old;
                GUI.Label(b, opts[i], i == sel ? sOnAccent : sBtnPlain);
                if (i != sel && GUI.Button(b, GUIContent.none, GUIStyle.none) && onPick != null) onPick(i);
            }
        }

        private void OpenDataFolder()
        {
            try
            {
                if (!Directory.Exists(DataRoot)) Directory.CreateDirectory(DataRoot);
                Process.Start("explorer.exe", DataRoot);
            }
            catch (Exception e) { lastError = e.Message; }
        }

        // ================= 备忘录 =================
        private string notesText = "";
        private bool notesLoaded = false;
        private Vector2 notesScroll;
        private string notesSavedAt = "";
        private GUIStyle sNotesArea;

        private string NotesPath() { return Path.Combine(DataRoot, "notes.txt"); }

        private void DrawNotes(float top)
        {
            if (!notesLoaded)
            {
                try { notesText = File.Exists(NotesPath()) ? File.ReadAllText(NotesPath(), Encoding.UTF8) : ""; }
                catch { notesText = ""; }
                notesLoaded = true;
            }
            if (sNotesArea == null)
            {
                sNotesArea = MakeStyle(14, Color.white, FontStyle.Normal, TextClipping.Clip);
                sNotesArea.wordWrap = true;
            }
            sNotesArea.normal.textColor = th.Body;

            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;
            float y = top + 6f;

            DrawPageHeader(y, "备忘录");
            if (!string.IsNullOrEmpty(notesSavedAt))
                GUI.Label(new Rect(px + pw - 150f, y + 5f, 150f, 16f), "已保存 " + notesSavedAt, sSubCenter);

            y += 34f;
            float boxH = H - (y - PanelRect.y) - 108f;
            if (boxH < 120f) boxH = 120f;

            Rect view = new Rect(px, y, pw, boxH);
            GUI.DrawTexture(view, tCard);
            float contentH = Mathf.Max(boxH - 20f, sNotesArea.CalcHeight(new GUIContent(notesText == null ? "" : notesText), pw - 28f) + 30f);
            notesScroll = GUI.BeginScrollView(view, notesScroll, new Rect(0, 0, pw - 14f, contentH), false, false, GUIStyle.none, GUIStyle.none);
            notesText = GUI.TextArea(new Rect(8f, 8f, pw - 28f, contentH - 10f), notesText == null ? "" : notesText, 20000, sNotesArea);
            GUI.EndScrollView();

            GuiButton(new Rect(px, PanelRect.y + H - 88f, pw, 38f), "保存", true,
                delegate
                {
                    try
                    {
                        if (!Directory.Exists(DataRoot)) Directory.CreateDirectory(DataRoot);
                        File.WriteAllText(NotesPath(), notesText == null ? "" : notesText, Encoding.UTF8);
                        notesSavedAt = DateTime.Now.ToString("HH:mm:ss");
                    }
                    catch (Exception e) { lastError = e.Message; }
                });
        }

        // ================= 相册 =================
        private List<string> albumFiles = new List<string>();
        private readonly Dictionary<string, Texture2D> albumCache = new Dictionary<string, Texture2D>();
        private int albumZoom = -1;
        private Vector2 albumScroll;

        private void ScanAlbum()
        {
            albumFiles.Clear();
            albumZoom = -1;
            try
            {
                string[] dirs = { Path.Combine(DataRoot, "moments_img"), Path.Combine(DataRoot, "avatars") };
                for (int d = 0; d < dirs.Length; d++)
                {
                    if (!Directory.Exists(dirs[d])) continue;
                    string[] fs = Directory.GetFiles(dirs[d], "*.png");
                    Array.Sort(fs, delegate (string a, string b)
                    { return File.GetLastWriteTime(b).CompareTo(File.GetLastWriteTime(a)); });
                    albumFiles.AddRange(fs);
                }
            }
            catch (Exception e) { lastError = e.Message; }
            if (albumFiles.Count > 60) albumFiles.RemoveRange(60, albumFiles.Count - 60);
        }

        private Texture2D AlbumTex(string path)
        {
            Texture2D t;
            if (albumCache.TryGetValue(path, out t) && t != null) return t;
            try
            {
                byte[] raw = File.ReadAllBytes(path);
                t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!UnityEngine.ImageConversion.LoadImage(t, raw)) { Destroy(t); t = null; }
            }
            catch { t = null; }
            albumCache[path] = t;
            return t;
        }

        private void DrawAlbum(float top)
        {
            if (albumFiles.Count == 0 && albumZoom < 0) ScanAlbum();
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;

            if (albumZoom >= 0 && albumZoom < albumFiles.Count)
            {
                // 大图
                Texture2D t = AlbumTex(albumFiles[albumZoom]);
                if (GUI.Button(new Rect(px - 8f, top - 6f, 60f, 30f), GUIContent.none, GUIStyle.none)) albumZoom = -1;
                GUI.Label(new Rect(px, top, 60f, 26f), "‹", sTitle);
                if (t != null)
                {
                    Rect r = new Rect(px, top + 36f, pw, H - (top + 36f - PanelRect.y) - 40f);
                    GUI.DrawTexture(r, t, ScaleMode.ScaleToFit, true);
                    GUI.Label(new Rect(px, PanelRect.y + H - 32f, pw, 18f),
                        Path.GetFileNameWithoutExtension(albumFiles[albumZoom]) + " · 点左上角返回", sSubCenter);
                }
                return;
            }

            DrawPageHeader(top, "相册");
            GuiButton(new Rect(px + pw - 72f, top, 72f, 28f), "刷新", false, ScanAlbum);

            if (albumFiles.Count == 0)
            {
                GUI.Label(new Rect(px, top + 40f, pw, 20f), "还没有图片：拍头像或刷新朋友圈后会出现在这里", sBody);
                return;
            }

            int cols = 3;
            float cell = (pw - 12f) / cols;
            float thSize = cell;
            float rows = Mathf.CeilToInt(albumFiles.Count / (float)cols);
            float contentH = rows * (thSize + 8f) + 8f;

            float listTop = top + 36f;
            float listH = H - (listTop - PanelRect.y) - 40f;
            Rect alv = new Rect(px, listTop, pw, listH);
            albumScroll = DragScroll("album", alv, albumScroll, contentH);
            albumScroll = GUI.BeginScrollView(alv, albumScroll,
                new Rect(0, 0, pw - 8f, contentH), false, false, GUIStyle.none, GUIStyle.none);
            for (int i = 0; i < albumFiles.Count; i++)
            {
                int r = i / cols, c = i % cols;
                Rect ir = new Rect(c * (cell + 6f), 8f + r * (thSize + 8f), thSize, thSize);
                Texture2D t = AlbumTex(albumFiles[i]);
                if (t != null)
                {
                    GUI.DrawTexture(ir, t, ScaleMode.ScaleAndCrop, true);
                    if (GUI.Button(ir, GUIContent.none, GUIStyle.none)) albumZoom = i;
                }
            }
            GUI.EndScrollView();
        }

        private void DisposeAlbum()
        {
            foreach (KeyValuePair<string, Texture2D> kv in albumCache)
                if (kv.Value != null) Destroy(kv.Value);
            albumCache.Clear();
            albumFiles.Clear();
        }
    }
}
