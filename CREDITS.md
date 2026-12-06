# 开源致谢与第三方许可声明（Credits & Third-Party Notices）

本项目 **Paralives AI Chat (`ParaAIChat`)** 的全部 C# 源代码、IMGUI 界面绘制、原创内置推理微本与海龟汤谜题均为独立编写。以下列出本项目所依赖的第三方开源组件、图标素材，以及在产品设计、记忆架构与协议规范上给予启发与参考的开源社区项目和论文。

---

## 一、第三方库与素材许可（Third-Party Libraries & Assets）

### 1. Lucide Icons
- **用途**：手机主屏与微信界面线性矢量图标（PNG 资源位于 `ParaAIChat.data/icons/`）。
- **项目地址**：https://lucide.dev / https://github.com/lucide-icons/lucide
- **许可协议**：ISC License（完整许可副本见 `ParaAIChat.data/icons/LICENSE-Lucide.txt`）。

### 2. CSCore (.NET Audio Library)
- **用途**：音乐播放器音频流解码与播放支持（`CSCore.dll`）。
- **项目地址**：https://github.com/filoe/cscore
- **许可协议**：Microsoft Public License (Ms-PL)。

### 3. 运行时框架依赖（由游戏环境 / Mod 加载器提供）
- **BepInEx**：Unity / XNA 插件加载框架（LGPL-2.1 License，https://github.com/BepInEx/BepInEx）
- **Harmony / HarmonyX**：运行时方法补丁库（MIT License，https://github.com/pardeike/Harmony）
- **Newtonsoft.Json**：JSON 序列化与反序列化（MIT License，https://github.com/JamesNK/Newtonsoft.Json）

---

## 二、设计思路、学术论文与公开规范致谢（Inspirations & References）

> 说明：以下项目与论文仅在**交互理念、记忆/提示词架构或公开接口规范**层面提供启发与参考，本项目未直接复制或搬运其任何源代码、剧本正文或专有素材。

1. **SillyTavern（酒馆社区）& Character Card V3 规范**（https://github.com/SillyTavern/SillyTavern）
   - 借鉴了 Prompt Manager 分层拼装顺序、Character Card V3 字段划分、群聊健谈度（Talkativeness）、世界书（World Info）JSON 兼容与 Depth 深度注入，以及第一人称 `<内心>` CoT 与 Depth-0 尾注锚点等社区通用交互范式。
2. **Generative Agents（斯坦福小镇，Park et al., 2023）**（https://github.com/joonspk-research/generative_agents）
   - 私聊与群聊长期记忆检索机制参考了该论文提出的「重要性（Importance）+ 时间衰减（Recency）+ 话题相关性（Relevance）」三因子综合打分思路，结合三维关系状态（好感 / 信任 / 熟悉）与本地分层事实/事件/滚动概括独立实现。
3. **SillyTavern Memory Books & EGMemory**
   - 群聊长期记忆结构参考了上述社区方案的「分群独立沉淀 + 按话题按需召回 + 滚动压缩概括」记忆组织原则。
4. **开源多智能体剧本杀社区实践**
   - 借鉴了多智能体推理游戏中的严格信息隔离（角色私密视角）、滚动摘要压缩（防长对话降智）、分轮搜证（一搜公共区 / 二搜私密区）、证物公开/私藏博弈，以及 **独醒（`tpxbps/sober-alone`，MIT License，https://github.com/tpxbps/sober-alone）** 提出的 AI 内部心理怀疑图与抢麦反驳调度（`suspicion_graph` / `need_response`）、推理博弈边界原则、带编号线索引用（`[c01]`）及两步式剧本工坊（大纲逻辑自检 → 终稿生成）设计理念；其他代表性参考项目包括 `ScottishFold007/ai-murder-mystery`、`Zewang0217/ai-jubensha` 等。
5. **Apple WWDC《Designing Fluid Interfaces》**
   - 手机界面弹出、图标锚定缩放与底部上滑返回桌面的弹簧动效曲线参数参考了该交互设计指南。
6. **社区公开接口文档参考**
   - **NeteaseCloudMusicApi**（社区公开加密规范）：参考了网易云音乐 Web 端公开接口与加密格式说明，用于实现游戏内音乐播放与扫码登录。
   - **bilibili-API-collect**（https://github.com/SocialSisterYi/bilibili-API-collect）：参考了 B 站公开 Web 端二维码登录流程、WBI 签名算法规范与公开数据字段说明，用于实现游戏内平板端 B 站浏览、弹幕与播放功能。

---

## 三、数据与隐私说明
- 本插件所有聊天记录、人设、记忆档案、世界书、自定义剧本与第三方扫码登录凭证均**仅存储在本地 `ParaAIChat.data/` 目录**中，不经任何第三方中转服务器，不收集、不上传任何用户隐私数据。
- 删除 `ParaAIChat.dll` 即可完全移除插件，不修改《Paralives》游戏本体存档文件。
