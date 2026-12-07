// WeChatSkin.cs —— 微信 app：通讯录 / 群聊 / 朋友圈 / 我的资料合进一个壳
//
// 只借微信的「结构」（底四 tab、整行列表、分组、顶栏操作），配色是自己的低饱和一套。
// 业务仍是原来那几页：聊天(ChatPage) / 群聊 / 朋友圈 / 人设 / 人物详情。
// 界面里的每条信息都来自真实数据：聊天记录文件、文件时间、朋友圈动态、角色状态、成员姓名。
// 不摆没有实现的入口、不编未读数 / 微信号。不换新开关、不改存档、不引入外部资源。

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        private int wxTab = 0;              // 0 微信 / 1 通讯录 / 2 发现 / 3 我
        private int chatFrom = 0;           // 聊天页返回目标：1 人物详情 / 14 微信会话
        private Vector2 wxScroll = Vector2.zero;
        private bool wxSearching = false;
        private string wxQuery = "";
        private bool wxPlusOpen = false;

        private GUIStyle wxBarTx, wxBarLeftTx, wxCellTx, wxSubTx, wxTimeTx, wxGroupTx, wxTabTx, wxPlusTx;
        private GUIStyle wxHintTx, wxBigTx, wxSearchTx, wxAvatarTx, wxArrowTx, wxBackTx;
        private Texture2D[] wxIconOn, wxIconOff, wxGlyph;
        private Texture2D wxCornerMask, wxCircleMask, wxAvatarSq, wxPill, wxMenu, wxTopSearch, wxTopPlus, wxBackTex;
        private Texture2D wxBandTex;              // 整屏圆角底色，顶栏 / tab 栏分段复用
        private bool wxBandDark = false;
        private int wxBandSkin = -1;
        private float wxBandScale = -1f;
        private bool wxBuilt = false, wxDarkBuilt = false;
        private int wxToneBuilt = -1;

        private const float WX_ROW = 68f;
        private const float WX_FUNC = 58f;

        // —— 6 套可选视觉风格（可在 设置 → 外观 实时切换） ————————————————————
        // 0 原版经典（雾蓝灰）
        // 1 原生融景（Paralives 暖瓷白/炭灰 + 晴空蓝）
        // 2 iOS 精工（冷灰白/曜石黑 + 电光蓝）
        // 3 奶油手账（燕麦奶白/烘焙可可 + 鼠尾草绿）
        // 4 极简先锋（极简黑白高对比 + 信号橙点缀）
        // 5 夜之城 2077（2077 全息 HUD 红×赛博青 + 45°斜切角 + 扫描线 + 动态花屏）
        private int uiSkin = 0;
        private static readonly string[] UiSkinNames = { "原版经典", "原生融景", "iOS 精工", "奶油手账", "极简先锋", "赛博朋克" };

        private static Color C(float r, float g, float b) { return new Color(r, g, b, 1f); }

        private struct WxTone
        {
            public Color AccL, AccD;
            public Color BgL, BgD;
            public Color BarL, BarD;
            public Color CardL, CardD;
            public Color FloatL, FloatD;
            public Color InputL, InputD;
            public Color LineL, LineD;
            public Color InkL, InkD;
            public Color SubL, SubD;
            public Color DimL, DimD;
            public Color BadgeL, BadgeD;
            public Color BezelL, BezelD;
        }

        private static readonly WxTone[] WxTones =
        {
            // 0 原版经典（保留原配色，并细化层级）
            new WxTone {
                AccL = C(0.400f,0.522f,0.686f), AccD = C(0.588f,0.694f,0.827f),
                BgL  = C(0.945f,0.953f,0.965f), BgD  = C(0.078f,0.094f,0.122f),
                BarL = C(0.976f,0.980f,0.988f), BarD = C(0.063f,0.075f,0.098f),
                CardL= C(1.000f,1.000f,1.000f), CardD= C(0.129f,0.153f,0.192f),
                FloatL=C(1.000f,1.000f,1.000f), FloatD=C(0.163f,0.180f,0.208f),
                InputL=C(0.945f,0.949f,0.957f), InputD=C(0.212f,0.228f,0.260f),
                LineL= C(0.886f,0.902f,0.922f), LineD= C(0.180f,0.204f,0.247f),
                InkL = C(0.157f,0.184f,0.231f), InkD = C(0.902f,0.918f,0.945f),
                SubL = C(0.545f,0.580f,0.631f), SubD = C(0.545f,0.584f,0.647f),
                DimL = C(0.639f,0.671f,0.718f), DimD = C(0.427f,0.459f,0.518f),
                BadgeL=C(0.980f,0.318f,0.318f), BadgeD=C(0.980f,0.345f,0.345f),
                BezelL=C(0.860f,0.875f,0.900f), BezelD=C(0.210f,0.235f,0.275f)
            },
            // 1 原生融景（Paralives Cozy Bento）
            new WxTone {
                AccL = C(0.200f,0.600f,1.000f), AccD = C(0.294f,0.651f,1.000f),
                BgL  = C(0.965f,0.957f,0.933f), BgD  = C(0.102f,0.114f,0.137f),
                BarL = C(0.988f,0.984f,0.973f), BarD = C(0.125f,0.141f,0.173f),
                CardL= C(1.000f,1.000f,1.000f), CardD= C(0.141f,0.157f,0.196f),
                FloatL=C(1.000f,1.000f,1.000f), FloatD=C(0.165f,0.184f,0.227f),
                InputL=C(0.988f,0.984f,0.973f), InputD=C(0.196f,0.220f,0.267f),
                LineL= C(0.918f,0.898f,0.855f), LineD= C(0.200f,0.224f,0.275f),
                InkL = C(0.118f,0.141f,0.169f), InkD = C(0.945f,0.957f,0.973f),
                SubL = C(0.431f,0.467f,0.506f), SubD = C(0.680f,0.720f,0.780f),
                DimL = C(0.560f,0.600f,0.645f), DimD = C(0.540f,0.580f,0.645f),
                BadgeL=C(1.000f,0.420f,0.420f), BadgeD=C(1.000f,0.435f,0.435f),
                BezelL=C(0.905f,0.886f,0.847f), BezelD=C(0.235f,0.259f,0.302f)
            },
            // 2 iOS 精工（Sleek Glass）
            new WxTone {
                AccL = C(0.039f,0.518f,1.000f), AccD = C(0.161f,0.592f,1.000f),
                BgL  = C(0.949f,0.957f,0.973f), BgD  = C(0.055f,0.063f,0.082f),
                BarL = C(0.984f,0.988f,0.996f), BarD = C(0.090f,0.102f,0.129f),
                CardL= C(1.000f,1.000f,1.000f), CardD= C(0.102f,0.114f,0.141f),
                FloatL=C(1.000f,1.000f,1.000f), FloatD=C(0.129f,0.145f,0.180f),
                InputL=C(0.976f,0.980f,0.988f), InputD=C(0.169f,0.188f,0.231f),
                LineL= C(0.882f,0.898f,0.925f), LineD= C(0.173f,0.192f,0.235f),
                InkL = C(0.059f,0.090f,0.165f), InkD = C(0.973f,0.980f,0.988f),
                SubL = C(0.392f,0.455f,0.545f), SubD = C(0.665f,0.725f,0.805f),
                DimL = C(0.545f,0.605f,0.690f), DimD = C(0.525f,0.585f,0.670f),
                BadgeL=C(1.000f,0.231f,0.188f), BadgeD=C(1.000f,0.271f,0.227f),
                BezelL=C(0.820f,0.847f,0.886f), BezelD=C(0.245f,0.265f,0.305f)
            },
            // 3 奶油手账（Soft Editorial Pastel）
            new WxTone {
                AccL = C(0.431f,0.608f,0.502f), AccD = C(0.510f,0.702f,0.588f),
                BgL  = C(0.980f,0.965f,0.941f), BgD  = C(0.106f,0.094f,0.082f),
                BarL = C(0.996f,0.988f,0.973f), BarD = C(0.133f,0.118f,0.102f),
                CardL= C(1.000f,0.992f,0.976f), CardD= C(0.145f,0.129f,0.114f),
                FloatL=C(1.000f,0.992f,0.976f), FloatD=C(0.173f,0.153f,0.133f),
                InputL=C(0.988f,0.976f,0.957f), InputD=C(0.212f,0.188f,0.165f),
                LineL= C(0.918f,0.882f,0.831f), LineD= C(0.224f,0.196f,0.173f),
                InkL = C(0.227f,0.192f,0.165f), InkD = C(0.961f,0.937f,0.910f),
                SubL = C(0.500f,0.445f,0.398f), SubD = C(0.730f,0.680f,0.630f),
                DimL = C(0.650f,0.598f,0.548f), DimD = C(0.580f,0.530f,0.485f),
                BadgeL=C(0.851f,0.482f,0.424f), BadgeD=C(0.878f,0.533f,0.475f),
                BezelL=C(0.894f,0.855f,0.800f), BezelD=C(0.255f,0.220f,0.196f)
            },
            // 4 极简先锋（Neo-Minimal High-Contrast）
            new WxTone {
                AccL = C(0.078f,0.078f,0.090f), AccD = C(0.957f,0.957f,0.961f),
                BgL  = C(0.969f,0.969f,0.973f), BgD  = C(0.035f,0.035f,0.043f),
                BarL = C(1.000f,1.000f,1.000f), BarD = C(0.071f,0.071f,0.082f),
                CardL= C(1.000f,1.000f,1.000f), CardD= C(0.082f,0.082f,0.094f),
                FloatL=C(1.000f,1.000f,1.000f), FloatD=C(0.110f,0.110f,0.125f),
                InputL=C(1.000f,1.000f,1.000f), InputD=C(0.145f,0.145f,0.169f),
                LineL= C(0.894f,0.894f,0.906f), LineD= C(0.165f,0.165f,0.188f),
                InkL = C(0.035f,0.035f,0.043f), InkD = C(0.980f,0.980f,0.980f),
                SubL = C(0.322f,0.322f,0.357f), SubD = C(0.710f,0.710f,0.745f),
                DimL = C(0.560f,0.560f,0.600f), DimD = C(0.545f,0.545f,0.585f),
                BadgeL=C(1.000f,0.302f,0.176f), BadgeD=C(1.000f,0.333f,0.200f),
                BezelL=C(0.180f,0.180f,0.196f), BezelD=C(0.220f,0.220f,0.245f)
            },
            // 5 夜之城 2077（Night City V Holocall HUD：绯红 × 赛博青）
            new WxTone {
                AccL = C(0.882f,0.114f,0.282f), AccD = C(1.000f,0.200f,0.294f),
                BgL  = C(0.937f,0.949f,0.965f), BgD  = C(0.047f,0.031f,0.055f),
                BarL = C(0.976f,0.980f,0.992f), BarD = C(0.082f,0.047f,0.086f),
                CardL= C(1.000f,1.000f,1.000f), CardD= C(0.098f,0.063f,0.102f),
                FloatL=C(1.000f,1.000f,1.000f), FloatD=C(0.114f,0.071f,0.118f),
                InputL=C(0.969f,0.976f,0.988f), InputD=C(0.145f,0.090f,0.153f),
                LineL= C(0.839f,0.745f,0.776f), LineD= C(0.420f,0.133f,0.196f),
                InkL = C(0.086f,0.071f,0.102f), InkD = C(0.973f,0.933f,0.941f),
                SubL = C(0.369f,0.306f,0.337f), SubD = C(0.820f,0.635f,0.675f),
                DimL = C(0.549f,0.478f,0.510f), DimD = C(0.600f,0.440f,0.480f),
                BadgeL=C(0.008f,0.518f,0.780f), BadgeD=C(0.000f,0.941f,1.000f),
                BezelL=C(0.720f,0.760f,0.815f), BezelD=C(0.620f,0.125f,0.200f)
            }
        };

        private WxTone WxT { get { return WxTones[Mathf.Clamp(uiSkin, 0, WxTones.Length - 1)]; } }
        private Color WxAcc
        {
            get { Color c; return TryGetCustomSlotColor(0, out c) ? c : (darkMode ? WxT.AccD : WxT.AccL); }
        }
        private Color WxBg
        {
            get { Color c; return TryGetCustomSlotColor(1, out c) ? c : (darkMode ? WxT.BgD : WxT.BgL); }
        }
        private Color WxBarC
        {
            get { Color c; return TryGetCustomSlotColor(1, out c) ? c : (darkMode ? WxT.BarD : WxT.BarL); }
        }
        private Color WxCard
        {
            get { Color c; return TryGetCustomSlotColor(2, out c) ? c : (darkMode ? WxT.CardD : WxT.CardL); }
        }
        private Color WxGap
        {
            get
            {
                Color bg = WxBg;
                if (!darkMode) return bg;
                return new Color(bg.r * 0.60f, bg.g * 0.60f, bg.b * 0.60f, 1f);
            }
        }
        private Color WxFloat
        {
            get { Color c; return TryGetCustomSlotColor(2, out c) ? c : (darkMode ? WxT.FloatD : WxT.FloatL); }
        }
        private Color WxLine
        {
            get { Color c; return TryGetCustomSlotColor(4, out c) ? c : (darkMode ? WxT.LineD : WxT.LineL); }
        }
        // 输入框 / 下拉的表面色。深色主题永远比卡片亮一档，绝不挖洞。
        private Color WxInput  { get { WxTone t = WxT; return darkMode ? t.InputD : t.InputL; } }
        private Color WxInk
        {
            get { Color c; return TryGetCustomSlotColor(3, out c) ? c : (darkMode ? WxT.InkD : WxT.InkL); }
        }
        private Color WxSub
        {
            get
            {
                Color c;
                if (TryGetCustomSlotColor(3, out c)) return Color.Lerp(c, WxBg, 0.36f);
                return darkMode ? WxT.SubD : WxT.SubL;
            }
        }
        private Color WxDim
        {
            get
            {
                Color c;
                if (TryGetCustomSlotColor(3, out c)) return Color.Lerp(c, WxBg, 0.56f);
                return darkMode ? WxT.DimD : WxT.DimL;
            }
        }
        private Color WxBadgeC { get { WxTone t = WxT; return darkMode ? t.BadgeD : t.BadgeL; } }
        private Color WxBezelC
        {
            get { Color c; return TryGetCustomSlotColor(5, out c) ? c : (darkMode ? WxT.BezelD : WxT.BezelL); }
        }
        // 设置类页面的次级文字（字段名、分组标题、值、提示）。
        private Color WxLabel  { get { return darkMode ? Color.Lerp(WxInk, WxSub, 0.38f) : Color.Lerp(WxInk, WxSub, 0.55f); } }
        // 空输入框里的占位示例
        private Color WxGhost  { get { return darkMode ? Color.Lerp(WxSub, WxDim, 0.25f) : Color.Lerp(WxSub, WxDim, 0.45f); } }
        private Color WxTabOff { get { return WxSub; } }
        // Acc 底上的前景色。深色主题的 Acc 是浅蓝，写死近白色压不住（对比度约 2:1），
        // 按底色亮度自动换成深字。浅色主题的 Acc 深，仍然用白字。
        private Color WxOnAcc
        {
            get
            {
                Color a = WxAcc;
                float lum = a.r * 0.299f + a.g * 0.587f + a.b * 0.114f;
                return lum > 0.62f ? new Color(0.09f, 0.11f, 0.15f) : C(0.976f, 0.984f, 1.000f);
            }
        }

        // 功能行图标：低饱和彩色线性，跟主屏图标同路，不用微信那套高饱和纯色
        private static readonly Color[] WxGlyphInk =
        {
            C(0.380f,0.600f,0.880f),   // 群聊：蓝
            C(0.900f,0.470f,0.470f),   // 朋友圈：珊瑚
            C(0.660f,0.520f,0.880f),   // 我的资料：藕紫
            C(0.520f,0.660f,0.800f),   // 设置：灰蓝
        };

        private static readonly string[] WxTabs = { "微信", "通讯录", "发现", "我" };

        // ================= 贴图与样式 =================

        private void BuildWxSkin()
        {
            // 切日夜主题 / 换配色后必须重建，否则缓存里留着旧颜色
            if (wxBuilt && wxDarkBuilt == darkMode && wxToneBuilt == uiSkin) return;
            if (wxBuilt) WxDestroyTextures();

            wxBuilt = true; wxDarkBuilt = darkMode; wxToneBuilt = uiSkin;

            wxBarTx   = MakeStyle(17, WxInk, FontStyle.Normal, TextClipping.Overflow);
            wxBarTx.alignment = TextAnchor.MiddleCenter;
            wxBarLeftTx = MakeStyle(20, WxInk, FontStyle.Bold, TextClipping.Overflow);
            wxBarLeftTx.alignment = TextAnchor.MiddleLeft;
            wxCellTx  = MakeStyle(16, WxInk, FontStyle.Normal, TextClipping.Clip);
            // + 菜单的两行：必须垂直居中，MakeStyle 默认是 UpperLeft，
            // 之前两行文字挤在各自行区的顶部，卡片下半截就空出来了。
            wxPlusTx  = MakeStyle(15, WxInk, FontStyle.Normal, TextClipping.Clip);
            wxPlusTx.alignment = TextAnchor.MiddleLeft;
            wxSubTx   = MakeStyle(13, WxSub, FontStyle.Normal, TextClipping.Clip);
            wxTimeTx  = MakeStyle(11, WxDim, FontStyle.Normal, TextClipping.Clip);
            wxTimeTx.alignment = TextAnchor.MiddleRight;
            wxGroupTx = MakeStyle(12, WxSub, FontStyle.Normal, TextClipping.Clip);
            wxGroupTx.alignment = TextAnchor.MiddleLeft;
            wxTabTx   = MakeStyle(11, WxTabOff, FontStyle.Normal, TextClipping.Overflow);
            wxTabTx.alignment = TextAnchor.MiddleCenter;
            wxHintTx  = MakeStyle(12, WxSub, FontStyle.Normal, TextClipping.Overflow);
            wxBigTx   = MakeStyle(20, WxInk, FontStyle.Normal, TextClipping.Clip);
            wxSearchTx = MakeStyle(14, WxInk, FontStyle.Normal, TextClipping.Clip);
            wxSearchTx.alignment = TextAnchor.MiddleLeft;
            wxSearchTx.padding = new RectOffset(2, 2, 0, 0);
            wxAvatarTx = MakeStyle(20, WxOnAcc, FontStyle.Normal, TextClipping.Clip);
            wxAvatarTx.alignment = TextAnchor.MiddleCenter;
            wxArrowTx = MakeStyle(19, WxDim, FontStyle.Normal, TextClipping.Overflow);
            wxArrowTx.alignment = TextAnchor.MiddleRight;
            wxBackTx = MakeStyle(20, WxInk, FontStyle.Normal, TextClipping.Overflow);
            wxBackTx.alignment = TextAnchor.MiddleCenter;

            wxIconOn = new Texture2D[4];
            wxIconOff = new Texture2D[4];
            // 选中 / 未选必须是同一套几何，只换颜色。以前 On 走 solid 实心块、
            // Off 走线性描边，切 tab 时图标会「变形」，这是廉价感的主要来源。
            int[] tabKind = { 9, 6, 7, 8 };
            for (int i = 0; i < 4; i++)
            {
                wxIconOn[i]  = WxIcon(tabKind[i], WxAcc,    true);
                wxIconOff[i] = WxIcon(tabKind[i], WxTabOff, true);
            }

            wxGlyph = new Texture2D[4];
            for (int k = 0; k < 4; k++)
            {
                Color ink = WxGlyphInk[k];
                if (darkMode) ink = new Color(Mathf.Min(1f, ink.r * 1.06f),
                                              Mathf.Min(1f, ink.g * 1.06f),
                                              Mathf.Min(1f, ink.b * 1.06f), 1f);
                wxGlyph[k] = WxIcon(k, ink);
            }

            wxTopSearch = WxIcon(4, WxInk);
            wxTopPlus   = WxIcon(5, WxInk);
            wxCornerMask = WxMakeCornerMask();
            wxCircleMask = WxMakeCircleMask();
            wxAvatarSq = RoundTex(48, 48, 8, Color.white);
            wxPill = RoundTex(64, 32, 9, Color.white);
            wxMenu = RoundTex(128, 64, 10, Color.white);
            wxBackTex = RoundTex(30, 30, 15, Color.white);
        }

        // 子页统一用这个圆形返回钮，替掉原来那套「‹ 返回」文字头
        private void WxBackBtn(Rect r)
        {
            BuildWxSkin();
            wxBackTx.normal.textColor = WxInk;
            Color old = GUI.color;
            GUI.color = WxFloat;
            GUI.DrawTexture(r, wxBackTex);
            GUI.color = old;
            if (Ic("chevron-left") != null)
                IcDraw(new Rect(r.x + 6f, r.y + 6f, r.width - 12f, r.height - 12f), "chevron-left", WxInk);
            else GUI.Label(r, "‹", wxBackTx);
        }

        // 微信 logo：两个圆润气泡 + 各自的两点 + 大气泡的尖尾巴。
        // 主屏图标、tab 选中态都用它，造型一致才「像微信」。
        private void WxBubbleLogo(float[] m, float[] cut, int n)
        {
            GlDisc(m, n, -0.20f, 0.18f, 0.44f);      // 大气泡（左上）
            GlDisc(m, n, 0.42f, -0.30f, 0.32f);      // 小气泡（右下）
            for (int i = 0; i < 4; i++)               // 大气泡朝左下的尖尾巴
                GlDisc(m, n, -0.48f - i * 0.045f, -0.12f - i * 0.045f, 0.155f - i * 0.032f);
            GlDisc(cut, n, -0.34f, 0.24f, 0.072f);
            GlDisc(cut, n, -0.06f, 0.24f, 0.072f);
            GlDisc(cut, n, 0.32f, -0.26f, 0.055f);
            GlDisc(cut, n, 0.52f, -0.26f, 0.055f);
        }

        private void WxDestroyTextures()
        {
            if (wxIconOn != null) foreach (var t in wxIconOn) if (t != null) Destroy(t);
            if (wxIconOff != null) foreach (var t in wxIconOff) if (t != null) Destroy(t);
            if (wxGlyph != null) foreach (var t in wxGlyph) if (t != null) Destroy(t);
            Texture2D[] misc = { wxCornerMask, wxCircleMask, wxAvatarSq, wxPill, wxMenu, wxTopSearch, wxTopPlus, wxBackTex, wxBandTex };
            foreach (var t in misc) if (t != null) Destroy(t);
            wxBandTex = null;
        }

        // 顶栏 / 底 tab 栏贴着手机边缘。直接铺方形色块会把四角填成直角，
        // 跟设置页是同一个毛病。这里改为用「整屏圆角贴图」+ BeginGroup 只露出对应那条带：
        // 圆角外的像素天然透明，底下的 tPanel 露出来，四角就保持圆了。
        private void WxBand(Rect r)
        {
            BuildWxSkin();
            float s = Mathf.Max(0.5f, sc);
            if (wxBandTex == null || wxBandDark != darkMode || wxBandSkin != uiSkin || Mathf.Abs(wxBandScale - s) > 0.01f)
            {
                if (wxBandTex != null) Destroy(wxBandTex);
                wxBandTex = RoundTex((int)(PW * s), (int)(H * s), (int)(RADIUS * s), WxBarC);
                wxBandDark = darkMode; wxBandSkin = uiSkin; wxBandScale = s;
            }
            Color o = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, o.a);
            GUI.BeginGroup(r);
            GUI.DrawTexture(new Rect(-r.x, -r.y, PW, H), wxBandTex);
            GUI.EndGroup();
            GUI.color = o;
        }

        // 正圆遮罩：四角外不透明、正圆内透明，叠在头像图上即得抗锯齿正圆头像
        private Texture2D WxMakeCircleMask()
        {
            int n = 64;
            Texture2D t = new Texture2D(n, n, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[n * n];
            float c = n * 0.5f;
            float r = c - 0.5f;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float dx = (x + 0.5f) - c;
                    float dy = (y + 0.5f) - c;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = Mathf.Clamp01(d - r + 0.5f);
                    px[y * n + x] = new Color(1f, 1f, 1f, a);
                }
            t.SetPixels32(px);
            t.Apply(false, false);
            return t;
        }

        // 四角不透明、中间透明：叠在方形头像上就成了真机那种圆角方头像
        private Texture2D WxMakeCornerMask()
        {
            int n = 64;
            Texture2D t = new Texture2D(n, n, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float u = ((x + 0.5f) / n) * 2f - 1f;
                    float v = ((y + 0.5f) / n) * 2f - 1f;
                    float d = RRectDist(u, v, 0f, 0f, 1f, 1f, 0.22f);
                    float a = Mathf.Clamp01(d * 30f + 0.5f);
                    px[y * n + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            t.SetPixels32(px); t.Apply(false, false);
            return t;
        }

        // 线性描边图标（实心的当选中态 tab 图标）。全部用距离场画，任意缩放都干净。
        private void WxFrame(float[] m, float[] cut, int n, float cu, float cv,
                             float hw, float hh, float r, float w)
        {
            GlRRectF(m, n, cu, cv, hw, hh, r);
            GlRRectF(cut, n, cu, cv, Mathf.Max(0.02f, hw - w), Mathf.Max(0.02f, hh - w),
                     Mathf.Max(0.02f, r - w));
        }

        // 图标只有「一套几何」：选中 / 未选只换颜色，绝不换形状。
        private Texture2D WxIcon(int kind, Color ink, bool normalize = false)
        {
            int n = 64;
            float[] m = new float[n * n];
            float[] cut = new float[n * n];

            switch (kind)
            {
                case 0:   // 群聊：两个描边气泡
                    WxFrame(m, cut, n, -0.20f, 0.16f, 0.52f, 0.36f, 0.16f, 0.11f);
                    WxFrame(m, cut, n, 0.42f, -0.34f, 0.32f, 0.23f, 0.11f, 0.10f);
                    break;
                case 1:   // 朋友圈：相机
                    WxFrame(m, cut, n, 0f, -0.08f, 0.62f, 0.42f, 0.14f, 0.11f);
                    GlBar(m, n, -0.20f, 0.42f, 0.20f, 0.42f, 0.12f);
                    GlRing(m, n, 0f, -0.06f, 0.19f, 0.09f);
                    break;
                case 2:   // 我的资料：人像
                    GlRing(m, n, 0f, 0.36f, 0.22f, 0.10f);
                    WxFrame(m, cut, n, 0f, -0.34f, 0.50f, 0.26f, 0.22f, 0.11f);
                    break;
                case 3:   // 设置：齿轮
                    GlRing(m, n, 0f, 0f, 0.34f, 0.12f);
                    for (int i = 0; i < 8; i++)
                    {
                        float a = i * Mathf.PI / 4f;
                        float ca = Mathf.Cos(a), sa = Mathf.Sin(a);
                        GlLine(m, n, ca * 0.44f, sa * 0.44f, ca * 0.64f, sa * 0.64f, 0.13f);
                    }
                    break;
                case 4:   // 搜索
                    GlRing(m, n, -0.12f, 0.12f, 0.36f, 0.12f);
                    GlLine(m, n, 0.16f, -0.16f, 0.52f, -0.52f, 0.14f);
                    break;
                case 5:   // 加号
                    GlLine(m, n, -0.48f, 0f, 0.48f, 0f, 0.14f);
                    GlLine(m, n, 0f, -0.48f, 0f, 0.48f, 0.14f);
                    break;
                case 6:   // 通讯录 tab
                    GlRing(m, n, -0.30f, 0.34f, 0.20f, 0.09f);
                    WxFrame(m, cut, n, -0.30f, -0.26f, 0.28f, 0.26f, 0.19f, 0.10f);
                    GlLine(m, n, 0.14f, 0.34f, 0.66f, 0.34f, 0.11f);
                    GlLine(m, n, 0.14f, 0.02f, 0.66f, 0.02f, 0.11f);
                    GlLine(m, n, 0.14f, -0.30f, 0.54f, -0.30f, 0.11f);
                    break;
                case 7:   // 发现 tab（指南针）
                    GlRing(m, n, 0f, 0f, 0.60f, 0.10f);
                    GlLine(m, n, -0.26f, -0.22f, 0.26f, 0.24f, 0.15f);
                    GlDisc(m, n, 0f, 0f, 0.08f);
                    break;
                case 8:   // 我 tab
                    GlRing(m, n, 0f, 0.36f, 0.23f, 0.10f);
                    WxFrame(m, cut, n, 0f, -0.34f, 0.62f, 0.26f, 0.22f, 0.11f);
                    break;
                default:  // 微信 tab：圆润双气泡 + 两点 + 尾巴
                    WxBubbleLogo(m, cut, n);
                    break;
            }

            float[] alpha = new float[n * n];
            for (int i = 0; i < alpha.Length; i++)
                alpha[i] = Mathf.Clamp01(m[i] - cut[i]);
            // tab 四个图标手绘范围不一（指南针最圆最大、人像最瘦），
            // 统一按包围盒缩放到画布 80% 并居中，视觉大小和重心才一致。
            if (normalize) alpha = WxNormalize(alpha, n, 0.80f);

            Texture2D t = new Texture2D(n, n, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[n * n];
            for (int i = 0; i < px.Length; i++)
                px[i] = new Color32((byte)(ink.r * 255f), (byte)(ink.g * 255f),
                                    (byte)(ink.b * 255f), (byte)(alpha[i] * 255f));
            t.SetPixels32(px); t.Apply(false, false);
            return t;
        }

        private static float WxSample(float[] a, int n, float x, float y)
        {
            if (x < 0f || y < 0f || x > n - 1 || y > n - 1) return 0f;
            int x0 = (int)x, y0 = (int)y;
            int x1 = Mathf.Min(n - 1, x0 + 1), y1 = Mathf.Min(n - 1, y0 + 1);
            float fx = x - x0, fy = y - y0;
            float a0 = Mathf.Lerp(a[y0 * n + x0], a[y0 * n + x1], fx);
            float a1 = Mathf.Lerp(a[y1 * n + x0], a[y1 * n + x1], fx);
            return Mathf.Lerp(a0, a1, fy);
        }

        private static float[] WxNormalize(float[] a, int n, float fill)
        {
            int minX = n, minY = n, maxX = -1, maxY = -1;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                    if (a[y * n + x] > 0.35f)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
            if (maxX < minX) return a;
            float w = maxX - minX + 1f, h = maxY - minY + 1f;
            float s = (n * fill) / Mathf.Max(w, h);
            float cx = (minX + maxX + 1f) * 0.5f, cy = (minY + maxY + 1f) * 0.5f;
            float[] o = new float[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                    o[y * n + x] = WxSample(a, n,
                        (x + 0.5f - n * 0.5f) / s + cx,
                        (y + 0.5f - n * 0.5f) / s + cy);
            return o;
        }

        // ================= 会话列表的真实数据 =================

        private class WxConvInfo { public string preview = ""; public string time = ""; public string sig = ""; public float next = 0f; }
        private readonly Dictionary<string, WxConvInfo> wxConv = new Dictionary<string, WxConvInfo>();
        // 未读条数：回复落到某个会话、而玩家没停在那条聊天页时 +1；打开那条聊天清零。
        // key 用文件 key（角色的 FileKeyOf / 群的 "g_" + id），并落到 chat/unread.json，
        // 这样重开游戏还知道哪几条没看。
        private readonly Dictionary<string, int> wxUnread = new Dictionary<string, int>();
        private bool wxUnreadLoaded = false;

        private string UnreadPath() { return Path.Combine(ChatDir, "unread.json"); }

        private void WxUnreadLoad()
        {
            if (wxUnreadLoaded) return;
            wxUnreadLoaded = true;
            try
            {
                string p = UnreadPath();
                if (!File.Exists(p)) return;
                JObject o = JObject.Parse(File.ReadAllText(p, Encoding.UTF8));
                foreach (var kv in o)
                {
                    int n = (kv.Value == null) ? 0 : (int)kv.Value;
                    if (n > 0) wxUnread[kv.Key] = n;
                }
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] unread load: " + e.Message); }
        }

        private void WxUnreadSave()
        {
            try
            {
                JObject o = new JObject();
                foreach (var kv in wxUnread) if (kv.Value > 0) o[kv.Key] = kv.Value;
                File.WriteAllText(UnreadPath(), o.ToString(), Encoding.UTF8);
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] unread save: " + e.Message); }
        }

        private int WxUnreadByKey(string k)
        {
            if (string.IsNullOrEmpty(k)) return 0;
            WxUnreadLoad();
            int n;
            wxUnread.TryGetValue(k, out n);
            return n;
        }

        private void WxUnreadAddKey(string k)
        {
            if (string.IsNullOrEmpty(k)) return;
            WxUnreadLoad();
            int n;
            wxUnread.TryGetValue(k, out n);
            wxUnread[k] = n + 1;
            WxUnreadSave();
        }

        private void WxUnreadClearKey(string k)
        {
            if (string.IsNullOrEmpty(k)) return;
            WxUnreadLoad();
            if (!wxUnread.Remove(k)) return;
            WxUnreadSave();
        }

        private int WxUnreadOf(AssetCharacter c)
        {
            return (c == null) ? 0 : WxUnreadByKey(FileKeyOf(c));
        }

        private void WxUnreadAdd(AssetCharacter c)
        {
            if (c != null) WxUnreadAddKey(FileKeyOf(c));
        }

        private void WxUnreadClear(AssetCharacter c)
        {
            if (c != null) WxUnreadClearKey(FileKeyOf(c));
        }

        private int WxUnreadTotal()
        {
            WxUnreadLoad();
            int t = 0;
            // 只统计当前存档可见联系人与现有群聊的未读，避免其他存档/已离场角色的幽灵红点常驻消不掉
            for (int i = 0; i < members.Count; i++)
            {
                AssetCharacter c = members[i];
                if (c == null || IsBoundSelf(c)) continue;
                t += WxUnreadOf(c);
            }
            if (rooms != null)
            {
                for (int i = 0; i < rooms.Count; i++)
                {
                    if (rooms[i] != null && !string.IsNullOrEmpty(rooms[i].id)
                        && GroupAliveInSave(rooms[i]) && GroupVisibleToCurrentSelf(rooms[i]))
                        t += WxUnreadByKey("g_" + rooms[i].id);
                }
            }
            return t;
        }
        private float wxConvNext = 0f;

        private void WxRefreshConv()
        {
            if (Time.unscaledTime < wxConvNext) return;
            wxConvNext = Time.unscaledTime + 2f;

            HashSet<string> alive = new HashSet<string>();
            for (int i = 0; i < members.Count; i++)
            {
                AssetCharacter c = members[i];
                string key = FileKeyOf(c);
                alive.Add(key);

                // 先看文件动过没有：没动就直接用上次解析出来的预览，
                // 否则每 2 秒把所有角色的聊天记录整份 JSON 重解析一遍，人一多就卡。
                string p = null;
                string sig = "";
                bool previewFlip = false;
                try
                {
                    string cand = ResolveChatReadPath(c, out previewFlip);
                    p = cand;
                    if (p != null)
                    {
                        FileInfo fi = new FileInfo(p);
                        sig = fi.Length + "|" + fi.LastWriteTimeUtc.Ticks + "|" + (previewFlip ? "1" : "0");
                    }
                }
                catch { }

                WxConvInfo cached;
                wxConv.TryGetValue(key, out cached);
                if (cached != null && sig.Length > 0 && cached.sig == sig) continue;
                // 没聊过天的角色：预览是「此刻在做什么」，会随着市民走动一直变，
                // 每 2 秒重算一次看起来就是列表在闪；改成 10 秒一次，够新也不晃眼。
                if (cached != null && sig.Length == 0 && Time.unscaledTime < cached.next) continue;

                WxConvInfo info = new WxConvInfo();
                info.sig = sig;
                info.next = Time.unscaledTime + 10f;
                try
                {
                    if (p != null)
                    {
                        info.time = WxTime(File.GetLastWriteTime(p));
                        JArray arr = JArray.Parse(File.ReadAllText(p, Encoding.UTF8));
                        for (int k = arr.Count - 1; k >= 0; k--)
                        {
                            string s = (arr[k]["text"] == null) ? "" : (string)arr[k]["text"];
                            if (string.IsNullOrEmpty(s)) continue;
                            bool mine = arr[k]["mine"] != null && (bool)arr[k]["mine"];
                            if (previewFlip) mine = !mine;
                            info.preview = WxClip((mine ? "我: " : "") + ChatMessagePreviewText(s), 24);
                            break;
                        }
                    }
                }
                catch { }
                // 没聊过天就什么都不显示 —— 微信里空会话是不会有预览的。
                // （之前这里会填「此刻在做什么」，点进去又是空的，看着像消息丢了。）
                wxConv[key] = info;
            }

            // 离开存档/角色被删：清掉不再存在的条目
            List<string> dead = null;
            foreach (KeyValuePair<string, WxConvInfo> kv in wxConv)
            {
                if (alive.Contains(kv.Key)) continue;
                if (dead == null) dead = new List<string>();
                dead.Add(kv.Key);
            }
            if (dead != null) for (int i = 0; i < dead.Count; i++) wxConv.Remove(dead[i]);
        }

        private WxConvInfo WxConvOf(AssetCharacter c)
        {
            WxConvInfo v = null;
            try { wxConv.TryGetValue(FileKeyOf(c), out v); } catch { }
            if (v != null) return v;
            v = new WxConvInfo();
            v.preview = "还没聊过天，点开说句话";
            return v;
        }

        private string WxTime(DateTime t)
        {
            DateTime now = DateTime.Now;
            if (t.Date == now.Date) return t.ToString("HH:mm");
            if (t.Date == now.AddDays(-1).Date) return "昨天";
            if (t.Year == now.Year) return t.Month + "月" + t.Day + "日";
            return t.ToString("yyyy/M/d");
        }

        private string WxClip(string s, int n)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Trim();
            return s.Length > n ? s.Substring(0, n) + "…" : s;
        }

        private List<AssetCharacter> WxFiltered()
        {
            bool searching = wxSearching && wxQuery.Trim().Length > 0;
            string q = searching ? wxQuery.Trim().ToLowerInvariant() : "";
            if (!searching && !HasBoundSelf) return members;
            List<AssetCharacter> l = new List<AssetCharacter>();
            for (int i = 0; i < members.Count; i++)
            {
                if (IsBoundSelf(members[i])) continue;
                if (searching && !NameOf(members[i]).ToLowerInvariant().Contains(q)) continue;
                l.Add(members[i]);
            }
            return l;
        }

        private string WxMomentsSub()
        {
            try
            {
                if (!momentsLoaded) LoadMoments();
                if (moments.Count == 0) return "还没有动态，去看看大家最近在做什么";
                // moments 按新到旧插入（索引 0 最新），按当前视角可见性取第一条，确保玩家刚发的动态立刻显示在预览里
                for (int i = 0; i < moments.Count; i++)
                {
                    Moment m = moments[i];
                    if (m == null || !MomentVisibleToCurrentSelf(m)) continue;
                    string previewTxt = string.IsNullOrEmpty(m.text) ? "[图片]" : m.text;
                    return WxClip(m.author + "：" + previewTxt, 24);
                }
                return "还没有动态，去看看大家最近在做什么";
            }
            catch { return "看看大家最近在做什么"; }
        }

        private string WxLetter(AssetCharacter c)
        {
            string n = NameOf(c);
            if (n.Length == 0) return "#";
            char ch = char.ToUpperInvariant(n[0]);
            return (ch >= 'A' && ch <= 'Z') ? ch.ToString() : "#";
        }

        // ================= 顶层绘制 =================

        private void DrawWeChat(float top)
        {
            BuildWxSkin();
            float px = PanelRect.x, py = PanelRect.y, pw = PW;

            // 每帧同步字色：主题随时可切，缓存的样式不能留旧色
            wxBarTx.normal.textColor = WxInk;
            if (wxBarLeftTx != null) wxBarLeftTx.normal.textColor = WxInk;
            wxCellTx.normal.textColor = WxInk;
            wxSubTx.normal.textColor = WxSub;
            wxTimeTx.normal.textColor = WxDim;
            wxGroupTx.normal.textColor = WxSub;
            wxHintTx.normal.textColor = WxSub;
            wxBigTx.normal.textColor = WxInk;
            wxSearchTx.normal.textColor = WxInk;
            wxArrowTx.normal.textColor = WxDim;
            wxTabTx.normal.textColor = WxTabOff;

            WxRefreshConv();

            bool modern = (uiSkin >= 1);
            float barH = modern ? 50f : 46f;
            if (!modern) WxBand(new Rect(px, py, pw, top - py + barH));

            WxTopBar(px, top, pw, barH);

            if (!modern)
            {
                GUI.color = WxLine;
                GUI.DrawTexture(new Rect(px, top + barH, pw, 0.6f), Texture2D.whiteTexture);
                GUI.color = Color.white;
            }

            float tabH = modern ? 68f : 54f;
            float cy = top + barH;
            Rect content = new Rect(px, cy, pw, H - (cy - py) - tabH);
            // 内容区不再铺底色：外壳 tPanel 已经是 WxBg 的整屏圆角贴图。
            // 再盖一张方形 whiteTexture 只会把四角填实。

            // 下拉菜单的点击必须在列表**之前**处理：IMGUI 是「先画的先抢 hotControl」，
            // 菜单要是最后才画，点「发起群聊」会被下面的会话行吃掉，直接进单聊。
            if (wxPlusOpen) WxPlusMenuInput(px, top, pw);

            if (wxTab == 0) WxChats(content);
            else if (wxTab == 1) WxContacts(content);
            else if (wxTab == 2) WxDiscover(content);
            else WxMe(content);

            WxTabBar(px, py + H - tabH, pw, tabH);
            if (wxPlusOpen) WxPlusMenu(px, top, pw);
        }

        private void WxTopBar(float px, float top, float pw, float barH)
        {
            if (wxSearching)
            {
                Rect sr = new Rect(px + 14f, top + (barH - 34f) * 0.5f, pw - 78f, 34f);
                ApField(sr, sr.height * 0.5f, true);
                if (Ic("search") != null)
                    IcDraw(new Rect(sr.x + 11f, sr.y + (sr.height - 15f) * 0.5f, 15f, 15f), "search", WxSub);
                else GUI.DrawTexture(new Rect(sr.x + 11f, sr.y + (sr.height - 15f) * 0.5f, 15f, 15f), wxTopSearch);
                Rect qR = new Rect(sr.x + 32f, sr.y + 1f, sr.width - 42f, sr.height - 2f);
                ApGhostTx(qR, "搜索联系人或群聊…", wxQuery);
                wxQuery = GUI.TextField(qR, wxQuery, wxSearchTx);
                Rect cancel = new Rect(px + pw - 58f, sr.y, 48f, sr.height);
                if (GUI.Button(cancel, GUIContent.none, GUIStyle.none))
                { wxSearching = false; wxQuery = ""; }
                GUI.Label(cancel, "取消", St(13, WxAcc, TextAnchor.MiddleCenter, false));
                return;
            }

            // 「我」页真机没有标题，其余三页有
            if (uiSkin >= 1)
            {
                string title = (wxTab == 0) ? "消息" : WxTabs[wxTab];
                if (wxTab != 3)
                    GUI.Label(new Rect(px + 18f, top, pw - 110f, barH), title, wxBarLeftTx);

                Rect msBtn = new Rect(px + pw - 84f, top + (barH - 32f) * 0.5f, 32f, 32f);
                Rect mpBtn = new Rect(px + pw - 44f, top + (barH - 32f) * 0.5f, 32f, 32f);
                ApStrokeBox(msBtn, 16f, WxFloat, WxLine);
                ApStrokeBox(mpBtn, 16f, WxFloat, WxLine);
                Rect msrIcon = new Rect(msBtn.x + 8f, msBtn.y + 8f, 16f, 16f);
                Rect mplIcon = new Rect(mpBtn.x + 8f, mpBtn.y + 8f, 16f, 16f);
                if (Ic("search") != null) IcDraw(msrIcon, "search", WxInk);
                else GUI.DrawTexture(msrIcon, wxTopSearch);
                if (Ic("plus") != null) IcDraw(mplIcon, "plus", WxInk);
                else GUI.DrawTexture(mplIcon, wxTopPlus);
                if (GUI.Button(new Rect(msBtn.x - 4f, msBtn.y - 4f, 40f, 40f), GUIContent.none, GUIStyle.none))
                { wxSearching = true; wxQuery = ""; wxPlusOpen = false; }
                if (GUI.Button(new Rect(mpBtn.x - 4f, mpBtn.y - 4f, 40f, 40f), GUIContent.none, GUIStyle.none))
                    wxPlusOpen = !wxPlusOpen;
                return;
            }

            if (wxTab != 3)
                GUI.Label(new Rect(px + 52f, top, pw - 104f, barH), WxTabs[wxTab], wxBarTx);

            Rect sBtn = new Rect(px + pw - 88f, top, 42f, barH);
            Rect pBtn = new Rect(px + pw - 46f, top, 42f, barH);
            Rect srIcon = new Rect(sBtn.x + 10f, sBtn.y + 12f, 22f, 22f);
            Rect plIcon = new Rect(pBtn.x + 10f, pBtn.y + 12f, 22f, 22f);
            if (Ic("search") != null) IcDraw(srIcon, "search", WxInk);
            else GUI.DrawTexture(srIcon, wxTopSearch);
            if (Ic("plus") != null) IcDraw(plIcon, "plus", WxInk);
            else GUI.DrawTexture(plIcon, wxTopPlus);
            if (GUI.Button(sBtn, GUIContent.none, GUIStyle.none))
            { wxSearching = true; wxQuery = ""; wxPlusOpen = false; }
            if (GUI.Button(pBtn, GUIContent.none, GUIStyle.none)) wxPlusOpen = !wxPlusOpen;
        }

        // 菜单的命中区（只抢点击，不画东西）。视觉在 WxPlusMenuDraw 里最后画。
        private void WxPlusMenuInput(float px, float top, float pw)
        {
            Rect r = WxPlusMenuRect(px, top, pw);
            Rect a = WxPlusRowRect(r, 0);
            Rect b = WxPlusRowRect(r, 1);

            if (GUI.Button(a, GUIContent.none, GUIStyle.none)) { wxPlusOpen = false; OpenRoomNew(); return; }
            if (GUI.Button(b, GUIContent.none, GUIStyle.none)) { wxPlusOpen = false; OpenMoments(); return; }

            // 点菜单外面就关掉，并且把这一下吃掉，别穿透到下面的列表
            if (Event.current.type == EventType.MouseDown && !r.Contains(Event.current.mousePosition))
            {
                wxPlusOpen = false;
                Event.current.Use();
            }
        }

        // 菜单尺寸跟着两行内容走（行高 44 + 上下内边距 6）：
        // 以前是写死 166x92、把 128x64 的圆角贴图拉上去，行文字又是顶部对齐，
        // 两行挤在上半截、卡片底下空出 30 多像素 —— 这就是「底下空一大截」。
        private static Rect WxPlusMenuRect(float px, float top, float pw)
        {
            return new Rect(px + pw - 168f - 10f, top + 48f, 168f, 100f);
        }

        private static Rect WxPlusRowRect(Rect card, int i)
        {
            return new Rect(card.x + 6f, card.y + 6f + i * 44f, card.width - 12f, 44f);
        }

        private void WxPlusMenu(float px, float top, float pw)
        {
            Rect r = WxPlusMenuRect(px, top, pw);
            // 圆角按实际尺寸生成，别拿 128x64 的贴图硬拉 —— 拉出来的圆角是椭圆的
            Texture2D bg = ApRound(r.width, r.height, 12f);
            Color oc = GUI.color;
            GUI.color = WxFloat;
            if (bg != null) GUI.DrawTexture(r, bg);
            else GUI.DrawTexture(r, wxMenu);
            GUI.color = WxLine;
            GUI.DrawTexture(new Rect(r.x + 14f, r.y + 50f, r.width - 28f, 0.6f), Texture2D.whiteTexture);
            GUI.color = oc;

            WxPlusRow(WxPlusRowRect(r, 0), "contact-round", "发起群聊");
            WxPlusRow(WxPlusRowRect(r, 1), "camera", "朋友圈");
        }

        // 图标 + 垂直居中文字：微信的 + 菜单每项都有图标，只放文字看着像没做完
        private void WxPlusRow(Rect row, string icon, string text)
        {
            IcDraw(new Rect(row.x + 10f, row.y + (row.height - 18f) * 0.5f, 18f, 18f), icon, WxSub);
            GUI.Label(new Rect(row.x + 38f, row.y, row.width - 46f, row.height), text, wxPlusTx);
        }

        private void WxTabBar(float px, float ty, float pw, float tabH)
        {
            if (uiSkin >= 1)
            {
                // 现代悬浮圆角胶囊底栏
                Rect dock = new Rect(px + 12f, ty + 4f, pw - 24f, tabH - 16f);
                ApStrokeBox(dock, 18f, WxFloat, WxLine);
                float cw2 = (dock.width - 12f) / 4f;
                const float ico2 = 20f;
                for (int i = 0; i < 4; i++)
                {
                    Rect r = new Rect(dock.x + 6f + i * cw2, dock.y + 4f, cw2, dock.height - 8f);
                    bool on = (wxTab == i);
                    if (on)
                    {
                        Color pillC = new Color(WxAcc.r, WxAcc.g, WxAcc.b, darkMode ? 0.16f : 0.12f);
                        ApFill(r, 12f, pillC);
                    }
                    Rect ir = new Rect(r.x + (r.width - ico2) * 0.5f, r.y + 4f, ico2, ico2);
                    string icn = WxTabIcNames[i];
                    if (Ic(icn) != null) IcDraw(ir, icn, on ? WxAcc : WxTabOff);
                    else GUI.DrawTexture(ir, on ? wxIconOn[i] : wxIconOff[i]);
                    Color old = wxTabTx.normal.textColor;
                    wxTabTx.normal.textColor = on ? WxAcc : WxTabOff;
                    string tabLbl = (i == 0) ? "消息" : WxTabs[i];
                    GUI.Label(new Rect(r.x, r.y + 25f, r.width, 16f), tabLbl, wxTabTx);
                    wxTabTx.normal.textColor = old;
                    if (GUI.Button(r, GUIContent.none, GUIStyle.none))
                    {
                        wxTab = i; wxScroll = Vector2.zero; wxPlusOpen = false;
                        wxSearching = false; wxQuery = "";
                    }
                }
                return;
            }

            WxBand(new Rect(px, ty, pw, tabH));
            GUI.color = WxLine;
            GUI.DrawTexture(new Rect(px, ty, pw, 0.8f), Texture2D.whiteTexture);
            GUI.color = Color.white;
            float cw = pw / 4f;
            const float ico = 24f;
            for (int i = 0; i < 4; i++)
            {
                Rect r = new Rect(px + i * cw, ty, cw, tabH);
                bool on = (wxTab == i);
                if (on)
                {
                    // 现代胶囊高亮底：选中项一眼可辨，极简先锋深色模式用淡白胶囊
                    Color pillC = new Color(WxAcc.r, WxAcc.g, WxAcc.b, darkMode ? 0.16f : 0.12f);
                    Rect pillR = new Rect(r.x + 8f, r.y + 4f, cw - 16f, tabH - 12f);
                    ApFill(pillR, 12f, pillC);
                }
                Rect ir = new Rect(r.x + (cw - ico) * 0.5f, r.y + 6f, ico, ico);
                string icn = WxTabIcNames[i];
                if (Ic(icn) != null) IcDraw(ir, icn, on ? WxAcc : WxTabOff);
                else GUI.DrawTexture(ir, on ? wxIconOn[i] : wxIconOff[i]);
                Color old = wxTabTx.normal.textColor;
                wxTabTx.normal.textColor = on ? WxAcc : WxTabOff;
                GUI.Label(new Rect(r.x, r.y + 32f, cw, 16f), WxTabs[i], wxTabTx);
                wxTabTx.normal.textColor = old;
                if (GUI.Button(r, GUIContent.none, GUIStyle.none))
                {
                    wxTab = i; wxScroll = Vector2.zero; wxPlusOpen = false;
                    wxSearching = false; wxQuery = "";
                }
            }
        }

        // ================= 行与头像 =================

        // 微信那种小红点：1~99 显示数字，再多就是 99+
        private void WxBadge(Rect r, int n)
        {
            float w = (n < 10) ? r.width : Mathf.Max(r.width, 24f);
            Rect b = new Rect(r.x + r.width - w, r.y, w, r.height);
            ApFill(b, b.height * 0.5f, WxBadgeC);
            GUI.Label(b, n > 99 ? "99+" : n.ToString(),
                      St(n < 10 ? 11 : 10, Color.white, TextAnchor.MiddleCenter, false));
        }

        private void WxRowBg(Rect r, float inset)
        {
            GUI.color = WxCard;
            GUI.DrawTexture(r, Texture2D.whiteTexture);
            // 0.6px 的分隔线在 UI 缩放后会落到像素缝里，有的行整条消失。
            // 固定 1px、并对齐到整数 y，行行都在。
            GUI.color = WxLine;
            float ly = Mathf.Round(r.y + r.height - 1f);
            GUI.DrawTexture(new Rect(r.x + inset, ly,
                                     Mathf.Max(0f, r.width - inset), 1f), Texture2D.whiteTexture);
            GUI.color = Color.white;
        }

        private void WxGapBar(Rect r)
        {
            // 现代卡片风下直接留白，不画黑条分隔带
            if (uiSkin >= 1) return;
            GUI.color = WxGap;
            GUI.DrawTexture(r, Texture2D.whiteTexture);
            GUI.color = Color.white;
        }

        // 绘制头像贴图：支持方形自定义头像与游戏原生竖版半身像（自动以顶部正方形裁切居中头部 + 柔和背景底色，绝不拉伸或露白边）
        private void DrawAvatarTexFitted(Rect r, Texture2D tex, AssetCharacter c, bool dead, bool circle)
        {
            if (tex == null) return;
            Color old = GUI.color;
            // 游戏原生人物缩略图是竖版透明底半身像（如 292×372）：先铺一层低饱和柔和底色，再取顶部正方形裁出清晰头部
            bool isTallPortrait = tex.height > tex.width + 4;
            if (isTallPortrait)
            {
                Color baseTint = dead
                    ? new Color(0.62f, 0.63f, 0.65f, 1f)
                    : ((c != null) ? ColorFromName(c) : new Color(0.42f, 0.52f, 0.66f, 1f));
                Color softBg = darkMode
                    ? Color.Lerp(new Color(0.18f, 0.19f, 0.22f, 1f), baseTint, 0.35f)
                    : Color.Lerp(Color.white, baseTint, 0.32f);
                softBg.a = old.a;
                if (circle) ApFill(r, r.width * 0.5f, softBg);
                else
                {
                    GUI.color = softBg;
                    GUI.DrawTexture(r, Texture2D.whiteTexture);
                }
            }
            GUI.color = dead ? new Color(0.55f, 0.55f, 0.57f, old.a * 0.78f) : old;
            if (isTallPortrait)
            {
                float uvH = Mathf.Clamp((float)tex.width / (float)tex.height, 0.2f, 1f);
                // 略微向下偏 3% 留出头顶呼吸空间，避免切掉发顶
                float uvY = Mathf.Clamp(1f - uvH - 0.02f, 0f, 1f - uvH);
                GUI.DrawTextureWithTexCoords(r, tex, new Rect(0f, uvY, 1f, uvH), true);
            }
            else
            {
                GUI.DrawTexture(r, tex, ScaleMode.ScaleToFit);
            }
            GUI.color = old;
        }

        private void WxAvatarCircle(Rect r, AssetCharacter c, Color corner)
        {
            BuildWxSkin();
            AssetCharacter eff = (c != null) ? c : (HasBoundSelf ? GetBoundSelfChar() : null);
            bool dead = (eff != null && IsCharDead(eff));
            Texture2D custom = (eff != null) ? GetAvatarTexture(eff) : GetMeAvatar();
            Color old = GUI.color;
            if (custom != null)
            {
                DrawAvatarTexFitted(r, custom, eff, dead, true);
                // 自定义上传头像（LoadCircleTexture）本身已是透明圆图，无需再盖四角遮罩，彻底消除换底色/壁纸时露出方框；
                // 仅游戏原生竖版缩略图（height > width）需要圆角遮罩修边
                if (custom.height > custom.width + 4 && wxCircleMask != null)
                {
                    GUI.color = corner;
                    GUI.DrawTexture(r, wxCircleMask);
                    GUI.color = old;
                }
            }
            else
            {
                Color tint = dead
                    ? new Color(0.62f, 0.63f, 0.65f, 1f)
                    : ((eff != null) ? ColorFromName(eff) : new Color(0.42f, 0.52f, 0.66f, 1f));
                ApFill(r, r.width * 0.5f, tint);
                string n = (eff != null) ? NameOf(eff) : MeName;
                Color oldTx = wxAvatarTx.normal.textColor;
                wxAvatarTx.normal.textColor = dead ? new Color(1f, 1f, 1f, 0.85f) : Color.white;
                GUI.Label(r, n.Length > 0 ? n.Substring(0, 1) : "?", wxAvatarTx);
                wxAvatarTx.normal.textColor = oldTx;
            }
        }

        private void WxAvatar(Rect r, AssetCharacter c) { WxAvatar(r, c, WxCard); }

        private void WxAvatar(Rect r, AssetCharacter c, Color corner)
        {
            AssetCharacter eff = (c != null) ? c : (HasBoundSelf ? GetBoundSelfChar() : null);
            bool dead = (eff != null && IsCharDead(eff));
            // c 为空 = 自己：已绑定市民时直接走该市民头像，未绑定才走 avatars\_me.png
            Texture2D custom = (eff != null) ? GetAvatarTexture(eff) : GetMeAvatar();
            Color old = GUI.color;
            if (custom != null)
            {
                DrawAvatarTexFitted(r, custom, eff, dead, false);
            }
            else
            {
                Color tint = dead
                    ? new Color(0.62f, 0.63f, 0.65f, 1f)
                    : ((eff != null) ? ColorFromName(eff) : new Color(0.42f, 0.52f, 0.66f, 1f));
                GUI.color = new Color(tint.r, tint.g, tint.b, old.a);
                GUI.DrawTexture(r, wxAvatarSq);
                GUI.color = old;
                string n = (eff != null) ? NameOf(eff) : MeName;
                GUI.Label(r, n.Length > 0 ? n.Substring(0, 1) : "?", wxAvatarTx);
            }
            // 四角盖成所在区域的底色 → 方形贴图变成真机那种圆角方头像
            GUI.color = corner;
            GUI.DrawTexture(r, wxCornerMask);
            GUI.color = old;
        }

        private void WxFuncRow(Rect r, int glyph, string title, string sub, System.Action act)
        {
            Rect drawR = r;
            if (uiSkin >= 1)
            {
                drawR = new Rect(r.x + 12f, r.y + 3f, r.width - 24f, r.height - 6f);
                ApCard(drawR);
            }
            else
            {
                WxRowBg(r, 72f);
            }
            Rect gir = new Rect(drawR.x + 16f, drawR.y + (drawR.height - 30f) * 0.5f, 30f, 30f);
            string gn = WxGlyphIcNames[glyph];
            if (Ic(gn) != null)
            {
                Color gc = WxGlyphInk[glyph];
                if (darkMode) gc = new Color(Mathf.Min(1f, gc.r * 1.06f),
                    Mathf.Min(1f, gc.g * 1.06f), Mathf.Min(1f, gc.b * 1.06f), 1f);
                IcDraw(gir, gn, gc);
            }
            else GUI.DrawTexture(gir, wxGlyph[glyph]);
            GUI.Label(new Rect(drawR.x + 60f, drawR.y + 7f, drawR.width - 90f, 20f), title, wxCellTx);
            if (!string.IsNullOrEmpty(sub))
                GUI.Label(new Rect(drawR.x + 60f, drawR.y + 28f, drawR.width - 84f, 18f), sub, wxSubTx);
            GUI.Label(new Rect(drawR.x + drawR.width - 24f, drawR.y + 6f, 16f, drawR.height - 12f), "›", wxArrowTx);
            if (GUI.Button(drawR, GUIContent.none, GUIStyle.none)) act();
        }

        // ================= 四个 tab =================

        // 群是否属于当前存档：优先按 saveGuid 精确隔离；旧群无 saveGuid 时要求所有群成员都在当前存档中，防止别的档的群混入！
        private bool GroupAliveInSave(GroupDef g)
        {
            if (g == null || g.members == null || g.members.Count == 0) return false;
            try
            {
                if (!string.IsNullOrEmpty(g.saveGuid) && SavedGameManager.Instance != null
                    && SavedGameManager.Instance.CurrentSavedGameGUID != 0UL)
                {
                    string curSave = "save_" + SavedGameManager.Instance.CurrentSavedGameGUID.ToString();
                    if (!string.Equals(g.saveGuid, curSave, StringComparison.OrdinalIgnoreCase))
                        return false;
                }
            }
            catch { }

            List<AssetCharacter> all = null;
            try { all = CharacterManager.Instance.Characters; } catch { }
            if (all == null) return true;           // 读不到就别乱藏

            int found = 0, validMembers = 0;
            for (int i = 0; i < g.members.Count; i++)
            {
                string want = g.members[i];
                if (string.IsNullOrEmpty(want)) continue;
                validMembers++;
                for (int k = 0; k < all.Count; k++)
                {
                    AssetCharacter c = all[k];
                    if (c == null) continue;
                    if (NameOf(c) == want) { found++; break; }
                }
            }
            if (validMembers == 0) return false;
            // 有明确 saveGuid 的群只要还有至少 1 位成员在线即可；旧版无 saveGuid 的群须全员都在当前存档才展示，彻底防跨档串群
            return !string.IsNullOrEmpty(g.saveGuid) ? (found > 0) : (found >= validMembers);
        }

        private void WxChats(Rect view)
        {
            List<AssetCharacter> list = WxFiltered();
            string q = wxSearching ? wxQuery.Trim() : "";

            // 真群：groups.json 里的每一个群都是一条会话，按最后一条消息的时间倒序。
            // 以前这里是一条固定的假「群聊」入口（点进去选人现演），
            // 现在群是独立实体，换了存档也还在。
            GroupsEnsure();
            List<GroupDef> gshow = new List<GroupDef>();
            List<float> gtime = new List<float>();
            for (int i = 0; i < rooms.Count; i++)
            {
                if (q.Length > 0 && rooms[i].name.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                // 存档隔离 + 当前绑定市民过滤（A 建的群 B 不在里面，切到 B 不显示）
                if (!GroupAliveInSave(rooms[i]) || !GroupVisibleToCurrentSelf(rooms[i])) continue;
                string pv, tm;
                float at = RoomPreview(rooms[i], out pv, out tm);
                gshow.Add(rooms[i]);
                gtime.Add(at);
            }
            for (int i = 0; i < gshow.Count; i++)
            {
                for (int k = i + 1; k < gshow.Count; k++)
                {
                    if (gtime[k] > gtime[i])
                    {
                        GroupDef tg = gshow[i]; gshow[i] = gshow[k]; gshow[k] = tg;
                        float tf = gtime[i]; gtime[i] = gtime[k]; gtime[k] = tf;
                    }
                }
            }

            bool modern = (uiSkin >= 1);
            float pitch = modern ? (WX_ROW + 8f) : WX_ROW;
            float contentH = (list.Count + gshow.Count) * pitch + 16f;
            Rect canvas = new Rect(0f, 0f, view.width - 6f, contentH);
            wxScroll = DragScroll("wxChats", view, wxScroll, contentH);
            wxScroll = GUI.BeginScrollView(view, wxScroll, canvas, false, false,
                                           GUIStyle.none, GUIStyle.none);
            float y = modern ? 6f : 4f;

            for (int i = 0; i < gshow.Count; i++)
            {
                GroupDef g = gshow[i];
                Rect rg = modern
                    ? new Rect(12f, y, view.width - 30f, WX_ROW)
                    : new Rect(0f, y, view.width - 6f, WX_ROW);
                if (modern) ApCard(rg);
                else WxRowBg(rg, 72f);

                Rect avR = new Rect(rg.x + 12f, rg.y + 11f, 46f, 46f);
                DrawRoomAvatar(avR, g);
                string pv, tm;
                RoomPreview(g, out pv, out tm);
                GUI.Label(new Rect(rg.x + 68f, rg.y + 12f, rg.width - 140f, 22f), g.name, wxCellTx);
                GUI.Label(new Rect(rg.x + 68f, rg.y + 36f, rg.width - 80f, 18f), pv, wxSubTx);
                if (tm.Length > 0)
                    GUI.Label(new Rect(rg.x + rg.width - 74f, rg.y + 13f, 62f, 16f), tm, wxTimeTx);
                int gun = WxUnreadByKey("g_" + g.id);
                if (gun > 0)
                {
                    Rect br = modern
                        ? new Rect(avR.x + avR.width - 14f, avR.y - 3f, 18f, 18f)
                        : new Rect(rg.x + rg.width - 30f, rg.y + 40f, 18f, 18f);
                    WxBadge(br, gun);
                }
                if (GUI.Button(rg, GUIContent.none, GUIStyle.none)) RoomOpen(g.id);
                y += pitch;
            }

            for (int i = 0; i < list.Count; i++)
            {
                AssetCharacter c = list[i];
                Rect r = modern
                    ? new Rect(12f, y, view.width - 30f, WX_ROW)
                    : new Rect(0f, y, view.width - 6f, WX_ROW);
                if (modern) ApCard(r);
                else WxRowBg(r, 72f);

                Rect avR = new Rect(r.x + 12f, r.y + 11f, 46f, 46f);
                if (modern)
                {
                    WxAvatarCircle(avR, c, WxFloat);
                    if (!IsCharDead(c))
                    {
                        // 头像右下角在线/待机状态小绿点（带卡片色外圈镂空；已故市民不亮绿点）
                        Rect dotOuter = new Rect(avR.x + avR.width - 12f, avR.y + avR.height - 12f, 13f, 13f);
                        ApFill(dotOuter, 6.5f, WxFloat);
                        ApFill(new Rect(dotOuter.x + 2f, dotOuter.y + 2f, 9f, 9f), 4.5f, new Color(0.20f, 0.80f, 0.54f, 1f));
                    }
                }
                else WxAvatar(new Rect(r.x + 12f, r.y + 10f, 48f, 48f), c);

                WxConvInfo cv = WxConvOf(c);
                GUI.Label(new Rect(r.x + 68f, r.y + 12f, r.width - 140f, 22f), DisplayNameOf(c), wxCellTx);
                GUI.Label(new Rect(r.x + 68f, r.y + 36f, r.width - 80f, 18f), cv.preview, wxSubTx);
                if (cv.time.Length > 0)
                    GUI.Label(new Rect(r.x + r.width - 74f, r.y + 13f, 62f, 16f), cv.time, wxTimeTx);

                int un = WxUnreadOf(c);
                if (un > 0)
                {
                    Rect br = modern
                        ? new Rect(avR.x + avR.width - 14f, avR.y - 3f, 18f, 18f)
                        : new Rect(r.x + r.width - 30f, r.y + 40f, 18f, 18f);
                    WxBadge(br, un);
                }

                if (GUI.Button(r, GUIContent.none, GUIStyle.none))
                {
                    chatFrom = 14;
                    WxUnreadClear(c);
                    OpenChat(c);
                }
                y += pitch;
            }
            // 提示必须画在滚动内容里（坐标是 canvas 的 y），画到 EndScrollView 之后
            // 就会按屏幕坐标落到列表中间，把列表里某一行压住。
            if (gshow.Count == 0 && list.Count > 0 && !wxSearching)
            {
                GUI.Label(new Rect(16f, y + 6f, canvas.width - 32f, 18f),
                          "右上角 ＋ → 发起群聊，建一个一直在的群", wxHintTx);
            }
            else if (list.Count == 0 && gshow.Count == 0)
            {
                string msg = wxSearching ? "没找到" : "还没读到角色，进存档后等一秒";
                GUI.Label(new Rect(16f, 20f, canvas.width - 32f, 20f), msg, wxHintTx);
            }

            GUI.EndScrollView();
        }

        private void WxContacts(Rect view)
        {
            List<AssetCharacter> list = new List<AssetCharacter>(WxFiltered());
            list.Sort(delegate (AssetCharacter a, AssetCharacter b)
            { return string.Compare(NameOf(a), NameOf(b), StringComparison.OrdinalIgnoreCase); });

            // 预先算出字母索引表，先处理右侧索引条点击并消费事件，同时联系人行点击区右缩 28px，彻底杜绝点击穿透！
            List<string> letters = new List<string>();
            List<float> letterY = new List<float>();
            {
                float py = 2f * WX_FUNC + 12f;
                string pcur = "";
                for (int i = 0; i < list.Count; i++)
                {
                    string L = WxLetter(list[i]);
                    if (L != pcur)
                    {
                        pcur = L;
                        letters.Add(L);
                        letterY.Add(py);
                        py += 22f;
                    }
                    py += 62f;
                }
            }

            float idxPadRight = (letters.Count > 1) ? 28f : 0f;
            Rect idxPill = Rect.zero;
            float idxStep = 16f, idxPadV = 5f, idxY0 = 0f, pxIdx = 0f;
            if (letters.Count > 1)
            {
                float total = letters.Count * idxStep;
                float pillH = total + idxPadV * 2f;
                idxY0 = view.y + Mathf.Max(6f, (view.height - pillH) * 0.5f);
                pxIdx = view.x + view.width - 23f;
                idxPill = new Rect(pxIdx - 3f, idxY0, 24f, pillH);
                if ((Event.current.type == EventType.MouseDown || Event.current.type == EventType.MouseDrag)
                    && idxPill.Contains(Event.current.mousePosition))
                {
                    int li = Mathf.Clamp((int)((Event.current.mousePosition.y - (idxY0 + idxPadV)) / idxStep), 0, letters.Count - 1);
                    wxScroll = new Vector2(0f, letterY[li]);
                    Event.current.Use();
                }
            }

            float y = 0f;
            float rowW = view.width - 6f;
            float contentH = 2f * WX_FUNC + 12f + list.Count * 62f + letters.Count * 22f + 40f;
            Rect canvas = new Rect(0f, 0f, rowW, contentH);
            wxScroll = DragScroll("wxContacts", view, wxScroll, contentH);
            wxScroll = GUI.BeginScrollView(view, wxScroll, canvas, false, false,
                                           GUIStyle.none, GUIStyle.none);

            WxFuncRow(new Rect(0f, y, rowW, WX_FUNC), 0, "群聊", "建一个群，成员会一直留着",
                      delegate { OpenRoomNew(); });
            y += WX_FUNC;
            WxFuncRow(new Rect(0f, y, rowW, WX_FUNC), 2, "我的资料", "昵称和人设，用在聊天与朋友圈里",
                      delegate { meFrom = 14; page = 8; });
            y += WX_FUNC;
            WxGapBar(new Rect(0f, y, rowW, 12f));
            y += 12f;

            string cur = "";
            for (int i = 0; i < list.Count; i++)
            {
                string L = WxLetter(list[i]);
                if (L != cur)
                {
                    cur = L;
                    GUI.color = WxGap;
                    GUI.DrawTexture(new Rect(0f, y, rowW, 22f), Texture2D.whiteTexture);
                    GUI.color = Color.white;
                    GUI.Label(new Rect(14f, y, rowW - 28f, 22f), L, wxGroupTx);
                    y += 22f;
                }
                AssetCharacter c = list[i];
                Rect r = new Rect(0f, y, rowW, 62f);
                WxRowBg(r, 72f);
                WxAvatar(new Rect(r.x + 12f, r.y + 8f, 48f, 48f), c);
                string disp = DisplayNameOf(c) + (IsCharDead(c) ? "（已故）" : "");
                GUI.Label(new Rect(r.x + 72f, r.y + 18f, r.width - 92f - idxPadRight, 24f), disp, wxCellTx);
                Rect rowHit = new Rect(r.x, r.y, r.width - idxPadRight, r.height);
                if (GUI.Button(rowHit, GUIContent.none, GUIStyle.none))
                {
                    selected = c; page = 1; chatFrom = 14;
                }
                y += 62f;
            }
            GUI.EndScrollView();

            // 右侧字母索引视觉绘制（点击已在上方提前拦截并消费）
            if (letters.Count > 1)
            {
                Rect pill = new Rect(pxIdx, idxY0, 18f, letters.Count * idxStep + idxPadV * 2f);
                ApFill(pill, 9f, darkMode ? new Color(1f, 1f, 1f, 0.08f) : new Color(0f, 0f, 0f, 0.05f));
                GUIStyle idxSt = St(10, WxSub, TextAnchor.MiddleCenter, false);
                for (int i = 0; i < letters.Count; i++)
                {
                    Rect hit = new Rect(pxIdx, idxY0 + idxPadV + i * idxStep, 18f, idxStep);
                    GUI.Label(hit, letters[i], idxSt);
                }
            }
            if (list.Count == 0)
                GUI.Label(new Rect(view.x + 16f, view.y + 150f, view.width - 32f, 20f),
                          wxSearching ? "没找到这个人" : "还没读到角色", wxHintTx);
        }

        private void WxDiscover(Rect view)
        {
            float y = view.y + 10f;
            WxFuncRow(new Rect(view.x, y, view.width, WX_FUNC), 1, "朋友圈", WxMomentsSub(),
                      delegate { OpenMoments(); });
            y += WX_FUNC;
            WxGapBar(new Rect(view.x, y, view.width, 12f));
            y += 12f;
            WxFuncRow(new Rect(view.x, y, view.width, WX_FUNC), 0, "群聊", "看看群里都聊了什么",
                      delegate { OpenGroupChat(); });
            y += WX_FUNC;
            WxGapBar(new Rect(view.x, y, view.width, 12f));
            y += 12f;
            WxFuncRow(new Rect(view.x, y, view.width, WX_FUNC), 2, "零钱",
                      "当前余额 § " + WalletBalance().ToString("N0") + " · 红包与账单", delegate { page = 29; });
            y += WX_FUNC;
            WxGapBar(new Rect(view.x, y, view.width, 12f));
            y += 12f;

            WxFuncRow(new Rect(view.x, y, view.width, WX_FUNC), 2, "我的资料", "昵称和人设，用在聊天与朋友圈里",
                      delegate { meFrom = 14; page = 8; });
        }

        private void WxMe(Rect view)
        {
            float y = view.y + 12f;
            bool modern = (uiSkin >= 1);
            Rect card = modern
                ? new Rect(view.x + 12f, y, view.width - 24f, 96f)
                : new Rect(view.x, y, view.width, 104f);
            if (modern)
            {
                ApCard(card);
                WxAvatarCircle(new Rect(card.x + 16f, card.y + 16f, 64f, 64f), null, WxFloat);
                GUI.Label(new Rect(card.x + 92f, card.y + 22f, card.width - 110f, 30f), MeName, wxBigTx);
                GUI.Label(new Rect(card.x + 92f, card.y + 54f, card.width - 110f, 20f),
                          "头像、昵称和人设 ›", wxSubTx);
            }
            else
            {
                GUI.color = WxFloat;
                GUI.DrawTexture(card, Texture2D.whiteTexture);
                GUI.color = Color.white;
                WxAvatar(new Rect(card.x + 16f, card.y + 20f, 64f, 64f), null, WxFloat);
                GUI.Label(new Rect(card.x + 94f, card.y + 26f, card.width - 118f, 30f), MeName, wxBigTx);
                GUI.Label(new Rect(card.x + 94f, card.y + 58f, card.width - 118f, 20f),
                          "头像、昵称和人设 ›", wxSubTx);
            }
            if (GUI.Button(card, GUIContent.none, GUIStyle.none)) { meFrom = 14; page = 8; }
            y += card.height + 14f;

            WxFuncRow(new Rect(view.x, y, view.width, WX_FUNC), 2, "零钱",
                      "当前余额 § " + WalletBalance().ToString("N0") + " · 红包与账单", delegate { page = 29; });
            y += WX_FUNC;
            WxGapBar(new Rect(view.x, y, view.width, 12f));
            y += 12f;

            WxFuncRow(new Rect(view.x, y, view.width, WX_FUNC), 2, "我的资料",
                      "昵称和人设，用在聊天与朋友圈里", delegate { meFrom = 14; page = 8; });
            y += WX_FUNC;
            WxGapBar(new Rect(view.x, y, view.width, 12f));
            y += 12f;

            WxFuncRow(new Rect(view.x, y, view.width, WX_FUNC), 1, "朋友圈", WxMomentsSub(),
                      delegate { OpenMoments(); });
            y += WX_FUNC;
            WxFuncRow(new Rect(view.x, y, view.width, WX_FUNC), 0, "群聊",
                      "看看群里都聊了什么", delegate { OpenGroupChat(); });
            y += WX_FUNC;
            WxGapBar(new Rect(view.x, y, view.width, 12f));
            y += 12f;

            WxFuncRow(new Rect(view.x, y, view.width, WX_FUNC), 3, "设置",
                      "主题、字号、自定义背景", delegate { page = 9; });
            y += WX_FUNC + 18f;

            GUI.Label(new Rect(view.x + 16f, y, view.width - 32f, 20f),
                      "资料只存在本机，不会写进游戏存档", wxHintTx);
        }
    }
}
