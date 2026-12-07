// Paralives AI Chat —— 头像：从文件夹导入 / 游戏内拍照 / 拖动裁剪成圆形
// 头像文件存在 BepInEx\plugins\ParaAIChat.avatars\<角色名>.png
// 删掉这个文件夹就全没了，不碰存档。

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using BepInEx;
using UnityEngine;

namespace ParaAIChat
{
    public partial class AiChatPlugin
    {
        private class AvatarEntry
        {
            public string path;
            public string label;
            public string stem;   // 文件名（不含扩展名），用来和角色头像键比对
            public Texture2D thumb;
        }

        private readonly List<AvatarEntry> avatarFiles = new List<AvatarEntry>();
        private readonly Dictionary<string, Texture2D> avatarCache = new Dictionary<string, Texture2D>();
        // 每张头像缓存对应文件的最后写入时间：文件被换掉或删掉就重读，
        // 否则换完头像要重启游戏才看得到变化。
        private readonly Dictionary<string, long> avatarStamp = new Dictionary<string, long>();
        // 游戏原生小人缩略图缓存（从磁盘 .thumbnail 读出的副本单独管理，绝不 Destroy 游戏原生的 ThumbnailTexture）
        private readonly Dictionary<string, Texture2D> gameThumbFileCache = new Dictionary<string, Texture2D>();
        private readonly Dictionary<string, Texture2D> thumbCache = new Dictionary<string, Texture2D>();

        private string avatarDir = "";
        private bool avatarScanned = false;
        private Texture2D ringTex;
        private Texture2D gridSelTex;

        // 裁剪状态
        private Texture2D cropSrc;
        private Vector2 cropCenter = new Vector2(0.5f, 0.5f);
        private float cropSide = 256f;
        private string cropTarget = "";
        private bool cropDragging = false;
        private Vector2 cropDragMouse;
        private Vector2 cropDragCenter;
        private bool suppressDraw = false;
        private int avatarFrom = 0;   // 从设置页直接进头像页时，返回要回设置页而不是人物详情
        // 这次从头像页退回去的目标页。GoAvatarBack 会把 avatarFrom 清零，
        // 而转场方向要等下一帧才读 ParentOf(3) —— 所以得单独记一份。
        private int avatarBackTo = 0;
        // 给自己换头像：跟角色走同一套裁剪/缓存，文件单独存 avatars\_me.png
        private bool avatarMe = false;
        private const string MeAvatarKey = "_me";
        // 滚轮：IMGUI 的 ScrollWheel 事件在手机的 GUI.matrix 缩放下收不到，
        // 改在 Update 里读 Input.mouseScrollDelta，用 used 标记保证一帧只吃一次
        private float cropWheel = 0f;
        private bool cropWheelUsed = false;

        // ================= 图片编解码（反射，避开 ReadOnlySpan 重载） =================
        private static Type FindType(string name)
        {
            try
            {
                Type t = Type.GetType(name);
                if (t != null) return t;
            }
            catch { }
            try
            {
                System.Reflection.Assembly[] asms = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < asms.Length; i++)
                {
                    Type t = asms[i].GetType(name, false);
                    if (t != null) return t;
                }
            }
            catch { }
            return null;
        }

        private static System.Reflection.MethodInfo imgLoad, imgPng;

        private static void EnsureImgApi()
        {
            if (imgLoad != null) return;
            Type t = FindType("UnityEngine.ImageConversion, UnityEngine.ImageConversionModule");
            if (t == null) t = FindType("UnityEngine.ImageConversion");
            if (t == null) return;
            imgLoad = t.GetMethod("LoadImage", new Type[] { typeof(Texture2D), typeof(byte[]) });
            imgPng = t.GetMethod("EncodeToPNG", new Type[] { typeof(Texture2D) });
        }

        private bool ImgLoad(Texture2D tex, byte[] data)
        {
            EnsureImgApi();
            if (imgLoad == null) return false;
            try { return (bool)imgLoad.Invoke(null, new object[] { tex, data }); }
            catch (Exception e) { Logger.LogWarning("[AICHAT] LoadImage: " + e.Message); return false; }
        }

        private static byte[] ImgEncodePng(Texture2D tex)
        {
            EnsureImgApi();
            if (imgPng == null) return null;
            try { return (byte[])imgPng.Invoke(null, new object[] { tex }); }
            catch { return null; }
        }

        // ================= 路径与加载 =================
        private string AvatarDir
        {
            get
            {
                if (string.IsNullOrEmpty(avatarDir))
                {
                    try { avatarDir = Path.Combine(Paths.PluginPath, "ParaAIChat.data", "avatars"); }
                    catch { avatarDir = Path.Combine(Environment.CurrentDirectory, "ParaAIChat.data", "avatars"); }
                    try { if (!Directory.Exists(avatarDir)) Directory.CreateDirectory(avatarDir); } catch { }
                }
                return avatarDir;
            }
        }

        private static string SafeName(string n)
        {
            if (string.IsNullOrEmpty(n)) return "unknown";
            char[] bad = Path.GetInvalidFileNameChars();
            string s = n;
            for (int i = 0; i < bad.Length; i++) s = s.Replace(bad[i], '_');
            return s.Trim();
        }

        // 头像按角色唯一 ID 存，避免同名角色（比如一堆"无名"）互相串图
        private static System.Reflection.FieldInfo fAssetGuid;

        private ulong CharGuidOf(AssetCharacter c)
        {
            try
            {
                if (c == null) return 0UL;
                if (fAssetGuid == null) fAssetGuid = c.GetType().GetField("GUID");
                if (fAssetGuid == null) return 0UL;
                object v = fAssetGuid.GetValue(c);
                return v == null ? 0UL : (ulong)v;
            }
            catch { return 0UL; }
        }

        private static bool IsPlaceholderName(string n)
        {
            return string.IsNullOrEmpty(n) || n == "无名" || n == "未加载" || n == "读取失败";
        }

        // 头像文件名（不含扩展名）：优先 "c"+GUID；拿不到 GUID 才退回名字
        private string AvatarKeyOf(AssetCharacter c)
        {
            ulong g = CharGuidOf(c);
            if (g != 0UL) return "c" + g.ToString();
            return SafeName(NameOf(c));
        }

        // 老版本按名字存的文件，只给"有真名字"的角色当兜底，占位名一律不认
        private string LegacyAvatarPathOf(AssetCharacter c)
        {
            string n = NameOf(c);
            if (IsPlaceholderName(n)) return null;
            return Path.Combine(AvatarDir, SafeName(n) + ".png");
        }

        // 自动抓取游戏原生小人头像缩略图（不覆盖用户手动上传的自定义头像；未找到时安全返回 null 回退字母块）
        private Texture2D GetGameNativeAvatar(AssetCharacter c)
        {
            if (c == null || !AutoGameAvatarOn) return null;
            try
            {
                Texture2D nativeTex = c.ThumbnailTexture;
                if (nativeTex != null) return nativeTex;
                string tfp = c.ThumbnailFilePath;
                if (!string.IsNullOrEmpty(tfp) && File.Exists(tfp))
                {
                    Texture2D cached;
                    if (gameThumbFileCache.TryGetValue(tfp, out cached))
                    {
                        if (cached != null) return cached;
                        gameThumbFileCache.Remove(tfp);
                    }
                    byte[] bytes = File.ReadAllBytes(tfp);
                    if (bytes != null && bytes.Length > 0)
                    {
                        Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                        if (tex.LoadImage(bytes))
                        {
                            tex.filterMode = FilterMode.Bilinear;
                            tex.wrapMode = TextureWrapMode.Clamp;
                            gameThumbFileCache[tfp] = tex;
                            return tex;
                        }
                        Destroy(tex);
                    }
                }
            }
            catch { }
            return null;
        }

        private Texture2D GetAvatarTexture(AssetCharacter c)
        {
            string n = NameOf(c);
            if (string.IsNullOrEmpty(n)) return null;
            string key = AvatarKeyOf(c);
            string p = Path.Combine(AvatarDir, key + ".png");
            if (!File.Exists(p))
            {
                string leg = LegacyAvatarPathOf(c);
                if (leg != null && File.Exists(leg)) p = leg;
            }
            long stamp = -1;
            try { stamp = File.Exists(p) ? File.GetLastWriteTimeUtc(p).Ticks : -1; } catch { }

            Texture2D t;
            long old;
            if (avatarCache.TryGetValue(key, out t))
            {
                bool same = avatarStamp.TryGetValue(key, out old) && old == stamp;
                if (same) return (t != null) ? t : GetGameNativeAvatar(c);
                if (t != null) Destroy(t);
                avatarCache.Remove(key);
            }

            t = LoadCircleTexture(p, 256);
            avatarCache[key] = t;
            avatarStamp[key] = stamp;
            return (t != null) ? t : GetGameNativeAvatar(c);
        }

        // 独立读取玩家自设头像（avatars\_me.png），不受当前扮演市民切换影响
        private Texture2D GetUnboundMeAvatar()
        {
            string mp = Path.Combine(AvatarDir, MeAvatarKey + ".png");
            long stamp = -1;
            try { stamp = File.Exists(mp) ? File.GetLastWriteTimeUtc(mp).Ticks : -1; } catch { }

            Texture2D t;
            long old;
            if (avatarCache.TryGetValue(MeAvatarKey, out t))
            {
                bool same = avatarStamp.TryGetValue(MeAvatarKey, out old) && old == stamp;
                if (same) return t;
                if (t != null) Destroy(t);
                avatarCache.Remove(MeAvatarKey);
            }

            t = LoadCircleTexture(mp, 256);
            avatarCache[MeAvatarKey] = t;
            avatarStamp[MeAvatarKey] = stamp;
            return t;
        }

        // 自己的头像：若已绑定游戏内市民，直接走该市民头像（自定义上传图或游戏原生头像）；未绑定时走自设 avatars\_me.png
        private Texture2D GetMeAvatar()
        {
            if (HasBoundSelf)
            {
                AssetCharacter bc = GetBoundSelfChar();
                if (bc != null) return GetAvatarTexture(bc);
            }
            return GetUnboundMeAvatar();
        }

        // 进「我的头像」页：已绑定市民时直接改该市民头像，未绑定时写 avatars\_me.png
        private void OpenMeAvatar(int fromPage)
        {
            if (HasBoundSelf)
            {
                AssetCharacter bc = GetBoundSelfChar();
                if (bc != null)
                {
                    selected = bc;
                    avatarMe = false;
                    avatarFrom = fromPage;
                    cropTarget = AvatarKeyOf(bc);
                    chatErr = "";
                    importMsg = "";
                    avatarScanned = false;
                    page = 3;
                    return;
                }
            }
            avatarMe = true;
            avatarFrom = fromPage;
            cropTarget = MeAvatarKey;
            chatErr = "";
            importMsg = "";
            avatarScanned = false;
            page = 3;
        }

        private Texture2D LoadCircleTexture(string path, int size)
        {
            if (!File.Exists(path)) return null;
            try
            {
                byte[] b = File.ReadAllBytes(path);
                Texture2D raw = new Texture2D(2, 2, TextureFormat.ARGB32, false);
                if (!ImgLoad(raw, b)) { Destroy(raw); return null; }
                Texture2D t = CropCircle(raw, 0f, 0f, Mathf.Min(raw.width, raw.height), size);
                Destroy(raw);
                return t;
            }
            catch (Exception e)
            {
                Logger.LogWarning("[AICHAT] avatar load failed: " + e.Message);
                return null;
            }
        }

        // 从源图取一块方形区域，缩放成 size×size，套圆形 alpha
        private Texture2D CropCircle(Texture2D src, float left, float top, float side, int size)
        {
            Texture2D t = new Texture2D(size, size, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[size * size];
            float r = size * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x + 0.5f - r, dy = y + 0.5f - r;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = Mathf.Clamp01(r - d + 0.5f);

                    float u = (left + (x + 0.5f) * side / size) / src.width;
                    float v = (top + (y + 0.5f) * side / size) / src.height;
                    Color c = src.GetPixelBilinear(u, v);
                    px[y * size + x] = new Color(c.r, c.g, c.b, c.a * a);
                }
            }
            t.SetPixels32(px);
            t.Apply(false, false);
            return t;
        }

        private void ScanAvatars()
        {
            avatarFiles.Clear();
            try
            {
                string[] files = Directory.GetFiles(AvatarDir);
                for (int i = 0; i < files.Length; i++)
                {
                    string ext = Path.GetExtension(files[i]).ToLower();
                    if (ext != ".png" && ext != ".jpg" && ext != ".jpeg") continue;
                    AvatarEntry e = new AvatarEntry();
                    e.path = files[i];
                    e.stem = Path.GetFileNameWithoutExtension(files[i]);
                    // GUID 命名的文件在界面里不显示乱码 ID
                    ulong parsed;
                    e.label = (e.stem.Length > 1 && e.stem[0] == 'c' && ulong.TryParse(e.stem.Substring(1), out parsed))
                        ? "当前角色" : e.stem;
                    if (e.stem == MeAvatarKey) e.label = "我的头像";
                    avatarFiles.Add(e);
                }
            }
            catch (Exception ex) { chatErr = "读头像文件夹失败: " + ex.Message; }
            avatarScanned = true;
        }

        private Texture2D ThumbOf(AvatarEntry e)
        {
            if (e.thumb != null) return e.thumb;
            try
            {
                byte[] b = File.ReadAllBytes(e.path);
                Texture2D raw = new Texture2D(2, 2, TextureFormat.ARGB32, false);
                if (ImgLoad(raw, b))
                {
                    e.thumb = CropCircle(raw, 0f, 0f, Mathf.Min(raw.width, raw.height), 96);
                }
                Destroy(raw);
            }
            catch { }
            return e.thumb;
        }

        private Texture2D RingTex(int size, int thickness)
        {
            if (ringTex != null) return ringTex;
            Texture2D t = new Texture2D(size, size, TextureFormat.ARGB32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[size * size];
            float r = size * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x + 0.5f - r, dy = y + 0.5f - r;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    float edge = Mathf.Clamp01(thickness - Mathf.Abs(d - (r - thickness)));
                    px[y * size + x] = new Color(1f, 1f, 1f, edge);
                }
            }
            t.SetPixels32(px);
            t.Apply(false, false);
            ringTex = t;
            return t;
        }

        // ================= 入口 =================
        private void OpenAvatarPage(AssetCharacter c)
        {
            if (c == null) return;
            if (!avatarScanned) ScanAvatars();
            avatarMe = false;
            page = 3;
            chatErr = "";
        }

        // ================= 游戏内拍照模式（全反射，不引用游戏 UI 类型） =================
        private bool watchingPhoto = false;
        private string photoDir = "";
        private readonly List<string> photoDirs = new List<string>();   // 属性路径 + 两个兜底，都监听
        private string pendingPhoto = "";
        // 拍照抓到的图给谁用：0=头像（进裁剪页） 1=朋友圈配图（直接当配图）
        private int photoTarget = 0;
        private float pendingPhotoAt = 0f;
        private List<string> photoBaseline = new List<string>();
        private object photoWin = null;

        private static Type photoType;
        private static System.Reflection.PropertyInfo pActive, pGuid, pDir;
        private static System.Reflection.MethodInfo mShow, mHide, mTakePhoto;

        private static void EnsurePhotoApi()
        {
            if (photoType != null) return;
            photoType = FindType("UIPhotoMode");
            if (photoType == null) return;
            try { pActive = photoType.GetProperty("PhotoModeActive"); } catch { }
            try { pGuid = photoType.GetProperty("CurrentCharacterGUID"); } catch { }
            try
            {
                pDir = photoType.GetProperty("PhotoModeSaveDirectory",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            }
            catch { }
            try { mShow = photoType.GetMethod("Show", Type.EmptyTypes); } catch { }
            try { mHide = photoType.GetMethod("Hide", Type.EmptyTypes); } catch { }
            try { mTakePhoto = photoType.GetMethod("TakePhoto", Type.EmptyTypes); } catch { }
        }

        private void CallTakePhoto()
        {
            EnsurePhotoApi();
            if (mTakePhoto == null || photoWin == null) return;
            try
            {
                mTakePhoto.Invoke(photoWin, null);
                Logger.LogInfo("[AICHAT] TakePhoto()");
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] TakePhoto: " + e.Message); }
        }

        private object FindPhotoWin()
        {
            EnsurePhotoApi();
            if (photoType == null) return null;
            try
            {
                UnityEngine.Object[] arr = Resources.FindObjectsOfTypeAll(photoType);
                if (arr != null)
                {
                    for (int i = 0; i < arr.Length; i++)
                    {
                        UnityEngine.Component c = arr[i] as UnityEngine.Component;
                        if (c == null) continue;
                        // 只认场景里的实例，prefab 模板没有有效 scene
                        if (c.gameObject.scene.IsValid()) return c;
                    }
                }
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] find photomode: " + e.Message); }
            return null;
        }

        private bool PhotoActiveOf(object pm)
        {
            if (pActive == null || pm == null) return false;
            try { return (bool)pActive.GetValue(pm, null); } catch { return false; }
        }

        private void SetPhotoActive(object pm, bool v)
        {
            if (pActive == null || pm == null) return;
            try { pActive.SetValue(pm, v, null); } catch { }
        }

        private void SetPhotoGuid(object pm, ulong g)
        {
            if (pGuid == null || pm == null) return;
            try { pGuid.SetValue(pm, g, null); } catch { }
        }

        private string PhotoDirOf()
        {
            if (pDir == null) return "";
            try { return (string)pDir.GetValue(null, null); } catch { return ""; }
        }

        private void EnterGamePhotoMode() { StartPhotoFlow(0); }

        // 朋友圈配图：同一个拍照流程，只是抓到照片后不进裁剪页
        private void StartPhotoForMoments() { StartPhotoFlow(1); }

        // 私聊 / 群聊拍照直发：复用游戏内拍照模式，拍完自动关相机、回聊天页并发送给对方/群里
        private void StartPhotoForChat() { StartPhotoFlow(2); }
        private void StartPhotoForGroup() { StartPhotoFlow(3); }

        private void StartPhotoFlow(int target)
        {
            photoTarget = target;
            if (target == 0 && !avatarMe && selected == null) { chatErr = "先选一个角色"; return; }

            // 这里必须先定好"存给谁"：抓到照片 -> 裁剪页 -> 点「就这张」时
            // ConfirmCrop 靠 cropTarget 决定写哪个文件。以前只有「截屏取景」设了它，
            // 走游戏拍照这条路 cropTarget 是空的，于是照片进了裁剪页却怎么点都存不下来。
            if (target == 0)
            {
                cropTarget = avatarMe ? MeAvatarKey : AvatarKeyOf(selected);
                if (string.IsNullOrEmpty(cropTarget)) { chatErr = "这个角色没有可用的头像 key"; return; }
            }

            // 捏人界面没有官方拍照入口（实测：直接调游戏拍照动作会抛
            // "Values can only be retrieved while in message callbacks"，
            // 强行改状态又会把人踢出捏人界面）。所以这里改用截图取景，
            // 并自动把捏人界面的工具栏藏掉，拍出来是干净的角色照。
            if (CurrentPlayerState() == "CharacterCreator")
            {
                Logger.LogInfo("[AICHAT] paramaker detected → screen capture path");
                chatErr = "捏人界面没有官方相机，这里用截图取景（工具栏已自动隐藏）";
                StartCapture(true);
                return;
            }

            EnsurePhotoApi();
            if (pDir == null) { chatErr = "这个游戏版本没有拍照模式接口"; return; }

            try
            {
                photoDir = PhotoDirOf();
                // 用户可能改过游戏的拍照目录；属性读不到时按游戏默认的两个位置兜底，
                // 这几个目录都会监听，避免"存进去了但我们盯错了文件夹"。
                photoDirs.Clear();
                if (!string.IsNullOrEmpty(photoDir)) photoDirs.Add(photoDir);
                try
                {
                    string d1 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "ParalivesPhotoMode");
                    string d2 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "ParalivesPhotoMode");
                    if (!photoDirs.Contains(d1)) photoDirs.Add(d1);
                    if (!photoDirs.Contains(d2)) photoDirs.Add(d2);
                }
                catch { }
                if (string.IsNullOrEmpty(photoDir))
                {
                    // 静态属性没读到时，退回「桌面\ParalivesPhotoMode」——游戏默认就存这儿
                    try
                    {
                        photoDir = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                            "ParalivesPhotoMode");
                    }
                    catch { }
                }
                Logger.LogInfo("[AICHAT] photo dir = " + (string.IsNullOrEmpty(photoDir) ? "(empty)" : photoDir));

                // 从没拍过照的人，这个目录根本不存在：不建的话游戏存不下来，
                // 我们这边也只会一直等到超时（看着像"点了拍照没反应"）。
                if (!string.IsNullOrEmpty(photoDir))
                {
                    try
                    {
                        if (!Directory.Exists(photoDir))
                        {
                            Directory.CreateDirectory(photoDir);
                            Logger.LogInfo("[AICHAT] photo dir created: " + photoDir);
                        }
                    }
                    catch (Exception e)
                    {
                        Logger.LogWarning("[AICHAT] photo dir create failed: " + e.Message);
                        chatErr = "拍照目录建不出来：" + photoDir;
                        return;
                    }
                }

                // 先挂上监听（只依赖静态目录，不依赖界面实例）
                photoBaseline = ListPhotos();
                watchingPhoto = true;
                photoTipAt = Time.unscaledTime;
                photoDeadline = Time.unscaledTime + 300f;
                open = false;
                chatErr = "";

                // 不碰相机状态：游戏只在用户点图标时才实例化界面，
                // 强行设标记会让相机进"半开"状态（面板只剩拍照按钮）
                photoWin = null;
                Logger.LogInfo("[AICHAT] waiting for user to click the camera icon");
            }
            catch (Exception e)
            {
                chatErr = "进入拍照模式失败: " + e.Message;
                Logger.LogWarning("[AICHAT] enter photo mode: " + e);
            }
        }

        // ================= 用代码触发拍照模式（捏人界面也能用） =================
        // 结论（实测）：游戏拍照动作 OnPhotoMode(InputValue) 只能在真实输入回调里用，
        // 手工构造的 InputValue 一读就抛 InvalidOperationException；强改 Player.State 虽然
        // 能进 Photo，但会直接把玩家从捏人界面踢回世界视图，且拍照界面不出现。
        // 所以捏人界面改用截图取景 + 自动隐藏界面。
        private static Type hybridPlayerType;

        private UnityEngine.Component FindHybridPlayer()
        {
            try
            {
                if (hybridPlayerType == null) hybridPlayerType = FindType("HybridPlayer");
                if (hybridPlayerType == null) return null;
                UnityEngine.Object[] arr = Resources.FindObjectsOfTypeAll(hybridPlayerType);
                if (arr == null) return null;
                for (int i = 0; i < arr.Length; i++)
                {
                    UnityEngine.Component c = arr[i] as UnityEngine.Component;
                    if (c != null && c.gameObject.scene.IsValid()) return c;
                }
            }
            catch { }
            return null;
        }

        private object PlayerObjectOf(UnityEngine.Component hp)
        {
            try
            {
                System.Reflection.PropertyInfo pp = hybridPlayerType.GetProperty("Player");
                if (pp == null) return null;
                return pp.GetValue(hp, null);
            }
            catch { return null; }
        }

        private string CurrentPlayerState()
        {
            try
            {
                UnityEngine.Component hp = FindHybridPlayer();
                if (hp == null) return "?";
                object player = PlayerObjectOf(hp);
                if (player == null) return "null";
                System.Reflection.FieldInfo sf = player.GetType().GetField("State");
                if (sf == null) return "?";
                object st = sf.GetValue(player);
                return st == null ? "null" : st.ToString();
            }
            catch { return "?"; }
        }

        // 把当前可见的 UI 窗口名字打到日志里，方便排查哪一层挡着画面
        private void LogVisibleWindows()
        {
            try
            {
                Type wt = FindType("UIWindow");
                if (wt == null) return;
                UnityEngine.Object[] arr = Resources.FindObjectsOfTypeAll(wt);
                if (arr == null) return;
                int n = 0;
                for (int i = 0; i < arr.Length; i++)
                {
                    UnityEngine.Component c = arr[i] as UnityEngine.Component;
                    if (c == null || !c.gameObject.scene.IsValid()) continue;
                    if (!c.gameObject.activeInHierarchy) continue;
                    Logger.LogInfo("[AICHAT] visible UI: " + c.GetType().Name + " / " + c.gameObject.name);
                    n++;
                }
                Logger.LogInfo("[AICHAT] visible UI count = " + n);
            }
            catch (Exception e) { Logger.LogWarning("[AICHAT] log windows: " + e.Message); }
        }

        // 游戏自带的"隐藏界面"开关（Player.ShowUI），捏人界面截图前用它把工具栏收掉
        private bool SetPlayerUI(bool show)
        {
            try
            {
                UnityEngine.Component hp = FindHybridPlayer();
                if (hp == null) return false;
                object player = PlayerObjectOf(hp);
                if (player == null) return false;
                System.Reflection.FieldInfo f = player.GetType().GetField("ShowUI");
                if (f == null) return false;
                f.SetValue(player, show);
                return true;
            }
            catch (Exception e)
            {
                Logger.LogWarning("[AICHAT] set player UI: " + e.Message);
                return false;
            }
        }
        // 取消拍照流程：把面板叫回来，相机如果是我打开的也顺手关掉
        private void CancelPhotoFlow()
        {
            watchingPhoto = false;
            try
            {
                if (photoWin != null)
                {
                    try { SetPhotoActive(photoWin, false); } catch { }
                }
            }
            catch { }
            photoWin = null;
            if (photoTarget == 1) { moCompose = true; }   // 取消拍照就回到发一条
            else if (photoTarget == 2) { open = true; page = 2; }
            else if (photoTarget == 3) { open = true; page = 6; }
            else { open = true; page = 3; }
            chatErr = "";
            Logger.LogInfo("[AICHAT] photo flow cancelled");
        }

        private string HotkeyLabel()
        {
            try
            {
                if (hotkeyCfg != null)
                {
                    string t = hotkeyCfg.Value.ToString();
                    if (!string.IsNullOrEmpty(t))
                    {
                        t = t.Replace(" ", "");
                        t = t.Replace("Keypad", "小键盘").Replace("LeftControl", "Ctrl")
                             .Replace("RightControl", "Ctrl").Replace("LeftAlt", "Alt").Replace("RightAlt", "Alt")
                             .Replace("LeftShift", "Shift").Replace("RightShift", "Shift");
                        // KeyboardShortcut 输出是「主键+修饰键」（M+Ctrl），按习惯写成 Ctrl+M
                        string[] ps = t.Split('+');
                        string pre = "", main = "";
                        for (int i = 0; i < ps.Length; i++)
                        {
                            string q = ps[i];
                            if (q == "Ctrl" || q == "Alt" || q == "Shift") pre += q + "+";
                            else main += q;
                        }
                        if (pre.Length > 0 && main.Length > 0) return pre + main;
                        return t;
                    }
                }
            }
            catch { }
            return "F7";
        }

        // 面板收起时在屏幕底部给个小提示
        private float photoTipAt = -999f;

        private void DrawPhotoTip()
        {
            if (!watchingPhoto || !ready || suppressDraw) return;

            // 停留 4 秒后自己淡出，别一直压在画面底部（拍照会把它拍进去）。
            float age = Time.unscaledTime - photoTipAt;
            float tipAlpha = 1f;
            if (age > 4f) tipAlpha = 1f - (age - 4f) / 0.8f;
            if (tipAlpha <= 0f) return;

            string k = HotkeyLabel();
            string tip = "点右上角相机图标 → 拍照 · 按 " + k + " 取消";
            Vector2 sz = sName.CalcSize(new GUIContent(tip));
            float w = sz.x + 44f;
            float h = 40f;
            Rect r = new Rect((Screen.width - w) * 0.5f, Screen.height - 104f, w, h);

            Color old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.82f * tipAlpha);
            GUI.DrawTexture(r, tCardWhite);
            GUI.color = old;

            Rect inner = new Rect(r.x + 22f, r.y + (h - sz.y) * 0.5f, sz.x + 2f, sz.y);
            GUIStyle st = sName;
            Color prev = st.normal.textColor;
            st.normal.textColor = Color.white;
            GUI.color = new Color(1f, 1f, 1f, tipAlpha);   // 文字跟着一起淡
            GUI.Label(inner, tip, st);
            GUI.color = old;
            st.normal.textColor = prev;
        }

        private List<string> ListPhotos()
        {
            List<string> res = new List<string>();
            List<string> dirs = (photoDirs.Count > 0) ? photoDirs : new List<string> { photoDir };
            for (int k = 0; k < dirs.Count; k++)
            {
                if (string.IsNullOrEmpty(dirs[k])) continue;
                try
                {
                    if (!Directory.Exists(dirs[k])) continue;
                    string[] fs = Directory.GetFiles(dirs[k]);
                    for (int i = 0; i < fs.Length; i++)
                    {
                        string ext = Path.GetExtension(fs[i]).ToLower();
                        if (ext == ".png" || ext == ".jpg" || ext == ".jpeg") res.Add(fs[i]);
                    }
                }
                catch { }
            }
            return res;
        }

        // 每帧看一眼：用户退出拍照模式后，把新拍的那张接过来
        private float photoDeadline = 0f;

        private void TickPhotoMode()
        {
            // 关相机之后延迟一下再进裁剪页，给游戏一帧时间收掉全屏 UI
            if (!string.IsNullOrEmpty(pendingPhoto) && Time.unscaledTime >= pendingPhotoAt)
            {
                string pth = pendingPhoto;
                pendingPhoto = "";
                watchingPhoto = false;
                if (photoTarget == 1) { MomentsImgSet(pth); moCompose = true; }
                else if (photoTarget == 2) { open = true; page = 2; OpenPhotoSendConfirm(pth, false); }
                else if (photoTarget == 3) { open = true; page = 6; OpenPhotoSendConfirm(pth, true); }
                else { open = true; UseAvatarFile(pth); }
                return;
            }
            if (!watchingPhoto) return;

            // 一看到新照片就接过来，不管用户有没有退出拍照模式
            List<string> now = ListPhotos();
            for (int i = 0; i < now.Count; i++)
            {
                if (!photoBaseline.Contains(now[i]))
                {
                    watchingPhoto = false;
                    open = true;
                    Logger.LogInfo("[AICHAT] new photo: " + now[i]);

                    // 相机模式是全屏 UI，开着的时候点不动面板，先提示一句
                    bool camOn = false;
                    try
                    {
                        object pm = FindPhotoWin();
                        camOn = pm != null && PhotoActiveOf(pm);
                    }
                    catch { }
                    // 相机是全屏 UI，开着的时候我们的「就这张」点不到 —— 之前只提示一句，
                    // 结果就是"照片读到了但保存不了"。这里直接替她关掉相机再进裁剪。
                    if (camOn)
                    {
                        try { SetPhotoActive(FindPhotoWin(), false); } catch { }
                        pendingPhoto = now[i];
                        pendingPhotoAt = Time.unscaledTime + 0.35f;
                        chatErr = "";
                    }
                    else if (photoTarget == 1)
                    {
                        MomentsImgSet(now[i]);
                        moCompose = true;
                    }
                    else if (photoTarget == 2)
                    {
                        open = true;
                        page = 2;
                        OpenPhotoSendConfirm(now[i], false);
                    }
                    else if (photoTarget == 3)
                    {
                        open = true;
                        page = 6;
                        OpenPhotoSendConfirm(now[i], true);
                    }
                    else
                    {
                        UseAvatarFile(now[i]);
                    }
                    return;
                }
            }

            // 半天没拍就收场，别一直挂着
            if (Time.unscaledTime > photoDeadline)
            {
                watchingPhoto = false;
                open = true;
                page = (photoTarget == 2) ? 2 : ((photoTarget == 3) ? 6 : 3);
                chatErr = "没等到新照片 · 目录：" + photoDir;
            }
        }

        private void StartCapture(bool hideGameUI = false)
        {
            if (!avatarMe && chatWith == null && selected == null) return;
            cropTarget = avatarMe ? MeAvatarKey : AvatarKeyOf(selected);
            StartCoroutine(CaptureRoutine(hideGameUI));
        }

        // ===== 屏幕像素抓取（GDI BitBlt）=====
        // 不用 ScreenCapture 是因为它在 Unity 线性色彩空间下会把画面洗白（对比度塌、发灰），
        // 直接抓屏幕上已经过后期处理的像素，看到什么就是什么。
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int w, int h);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
        [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint lines, byte[] bits, ref BITMAPINFO bi, uint usage);

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize;
            public int biWidth;
            public int biHeight;
            public short biPlanes;
            public short biBitCount;
            public int biCompression;
            public int biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public int biClrUsed;
            public int biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO
        {
            public BITMAPINFOHEADER bmiHeader;
            public int bmiColors;
        }

        private Texture2D CaptureScreenGdi(int topSkip = 0)
        {
            int w = Screen.width;
            int h = Screen.height - topSkip;
            IntPtr screenDc = IntPtr.Zero, memDc = IntPtr.Zero, bmp = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                screenDc = GetDC(IntPtr.Zero);
                if (screenDc == IntPtr.Zero) return null;
                memDc = CreateCompatibleDC(screenDc);
                bmp = CreateCompatibleBitmap(screenDc, w, h);
                if (memDc == IntPtr.Zero || bmp == IntPtr.Zero) return null;
                old = SelectObject(memDc, bmp);
                // SRCCOPY | CAPTUREBLT；从上往下 topSkip 处开始抓
                if (!BitBlt(memDc, 0, 0, w, h, screenDc, 0, topSkip, 0x00CC0020 | 0x40000000)) return null;

                BITMAPINFO bi = new BITMAPINFO();
                bi.bmiHeader.biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER));
                bi.bmiHeader.biWidth = w;
                bi.bmiHeader.biHeight = h;    // 正数 = 自下而上，Unity 贴图就是这个行序
                bi.bmiHeader.biPlanes = 1;
                bi.bmiHeader.biBitCount = 32;
                bi.bmiHeader.biCompression = 0; // BI_RGB

                byte[] buf = new byte[w * h * 4];
                if (GetDIBits(memDc, bmp, 0, (uint)h, buf, ref bi, 0) == 0) return null;

                // GDI 不给 alpha，补成不透明，否则整张图会透明
                for (int i = 3; i < buf.Length; i += 4) buf[i] = 255;

                Texture2D tex = new Texture2D(w, h, TextureFormat.BGRA32, false);
                tex.LoadRawTextureData(buf);
                tex.Apply(false);
                return tex;
            }
            catch (Exception e)
            {
                Logger.LogWarning("[AICHAT] gdi capture: " + e.Message);
                return null;
            }
            finally
            {
                if (memDc != IntPtr.Zero && old != IntPtr.Zero) SelectObject(memDc, old);
                if (bmp != IntPtr.Zero) DeleteObject(bmp);
                if (memDc != IntPtr.Zero) DeleteDC(memDc);
                if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private IEnumerator CaptureRoutine(bool hideGameUI)
        {
            // 先让面板这一帧不画，再等两帧让屏幕真的刷新成"没有面板"的样子
            suppressDraw = true;

            // 捏人界面/需要干净画面时，把游戏自己的界面也收起来
            bool uiHidden = false;
            bool paramaker = false;
            if (hideGameUI || CurrentPlayerState() == "CharacterCreator")
            {
                paramaker = CurrentPlayerState() == "CharacterCreator";
                uiHidden = SetPlayerUI(false);
            }

            yield return null;
            yield return null;
            yield return new WaitForEndOfFrame();

            // 捏人界面顶部那条工具栏不受"隐藏界面"开关控制，直接跳过它
            int skip = paramaker ? Mathf.RoundToInt(Screen.height * 0.075f) : 0;
            Texture2D shot = CaptureScreenGdi(skip);
            if (shot == null)
            {
                try { shot = ScreenCapture.CaptureScreenshotAsTexture(); }
                catch (Exception e) { chatErr = "截图失败: " + e.Message; }
            }

            if (uiHidden) SetPlayerUI(true);
            suppressDraw = false;

            if (shot == null) yield break;

            cropSrc = shot;
            // 初始比取景圈大一点（0.72），一进来就能拖动、也能看出框是固定的
            cropSide = Mathf.Min(shot.width, shot.height) * 0.72f;
            cropCenter = new Vector2(shot.width * 0.5f, shot.height * 0.5f);
            page = 4;
        }

        private void UseAvatarFile(string path)
        {
            try
            {
                byte[] b = File.ReadAllBytes(path);
                Texture2D raw = new Texture2D(2, 2, TextureFormat.ARGB32, false);
                if (!ImgLoad(raw, b)) { Destroy(raw); chatErr = "这张图读不出来"; return; }
                cropSrc = raw;
                cropSide = Mathf.Min(raw.width, raw.height) * 0.72f;
                cropCenter = new Vector2(raw.width * 0.5f, raw.height * 0.5f);
                page = 4;
            }
            catch (Exception e) { chatErr = "读取失败: " + e.Message; }
        }

        private void ConfirmCrop()
        {
            if (cropSrc == null || string.IsNullOrEmpty(cropTarget)) return;
            try
            {
                float half = cropSide * 0.5f;
                float left = Mathf.Clamp(cropCenter.x - half, 0f, Mathf.Max(0f, cropSrc.width - cropSide));
                float top = Mathf.Clamp(cropCenter.y - half, 0f, Mathf.Max(0f, cropSrc.height - cropSide));

                Texture2D t = CropCircle(cropSrc, left, top, cropSide, 256);
                byte[] png = ImgEncodePng(t);
                string p = Path.Combine(AvatarDir, cropTarget + ".png");
                File.WriteAllBytes(p, png);

                // 换掉缓存里的旧头像
                Texture2D old;
                if (avatarCache.TryGetValue(cropTarget, out old) && old != null) Destroy(old);
                avatarCache[cropTarget] = t;

                Logger.LogInfo("[AICHAT] avatar saved: " + p);
                chatErr = "";
                GoAvatarBack();
                cropSrc = null;
                avatarScanned = false;
            }
            catch (Exception e)
            {
                chatErr = "保存失败: " + e.Message;
                Logger.LogWarning("[AICHAT] avatar save: " + e);
            }
        }

        private void ClearAvatar()
        {
            if (avatarMe)
            {
                try
                {
                    string mp = Path.Combine(AvatarDir, MeAvatarKey + ".png");
                    if (File.Exists(mp)) File.Delete(mp);
                    Texture2D oldMe;
                    if (avatarCache.TryGetValue(MeAvatarKey, out oldMe) && oldMe != null) Destroy(oldMe);
                    avatarCache[MeAvatarKey] = null;
                    avatarScanned = false;
                    GoAvatarBack();
                }
                catch (Exception e) { chatErr = e.Message; }
                return;
            }
            if (selected == null) return;
            string key = AvatarKeyOf(selected);
            try
            {
                string p = Path.Combine(AvatarDir, key + ".png");
                if (File.Exists(p)) File.Delete(p);
                // 老版本按名字存的也一并清掉，否则会被当兜底又显示出来
                string leg = LegacyAvatarPathOf(selected);
                if (leg != null && File.Exists(leg)) File.Delete(leg);
                Texture2D old;
                if (avatarCache.TryGetValue(key, out old) && old != null) Destroy(old);
                avatarCache[key] = null;
                avatarScanned = false;
                GoAvatarBack();
            }
            catch (Exception e) { chatErr = e.Message; }
        }

        private void OpenFolder()
        {
            try { System.Diagnostics.Process.Start("explorer.exe", AvatarDir); }
            catch (Exception e) { chatErr = "打不开文件夹: " + e.Message; }
        }

        // 设置页里的显眼入口：不用先绕去通讯录找人
        private void OpenAvatarEntry()
        {
            try { Refresh(); } catch { }
            if (selected == null && members.Count > 0) selected = members[0];
            if (selected == null)
            {
                chatErr = "先进存档，或到通讯录里选一个角色";
                importMsg = chatErr;
                importMsgUntil = Time.realtimeSinceStartup + 10f;
                return;
            }
            chatErr = "";
            avatarMe = false;
            avatarFrom = 9;
            avatarScanned = false;
            page = 3;
        }

        // 导入一张图片后直接进裁剪页（cropTarget 必须先按当前角色设好）
        private void ImportAvatarFrom(string path)
        {
            if (avatarMe)
            {
                cropTarget = MeAvatarKey;
                avatarScanned = false;
                chatErr = "";
                UseAvatarFile(path);
                return;
            }
            if (selected == null)
            {
                try { Refresh(); } catch { }
                if (selected == null && members.Count > 0) selected = members[0];
            }
            if (selected == null) { chatErr = "先到通讯录里选一个角色"; return; }
            cropTarget = AvatarKeyOf(selected);
            avatarScanned = false;
            chatErr = "";
            UseAvatarFile(path);
        }

        private void GoAvatarBack()
        {
            int p = (avatarFrom > 0) ? avatarFrom : 1;
            avatarBackTo = p;
            avatarFrom = 0;
            avatarMe = false;
            page = p;
        }

        // ================= 头像页 =================
        private void DrawAvatarPage(float top)
        {
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;

            Rect back = new Rect(px - 6f, top - 6f, 100f, 30f);
            WxBackBtn(new Rect(back.x + 1f, back.y + 2f, 26f, 26f));
            if (GUI.Button(back, GUIContent.none, GUIStyle.none)) GoAvatarBack();

            GUI.Label(new Rect(px, top + 20f, pw, 30f), avatarMe ? "我的头像" : "头像", sTitle);
            GUI.Label(new Rect(px, top + 48f, pw, 16f),
                avatarMe ? "给自己换一张 · 只存在本机，不进存档"
                         : (selected != null ? "给 " + NameOf(selected) + " 换一张" : "先选一个角色"), sSub);

            float y = top + 76f;

            // 四个操作：从电脑导入 / 游戏内拍照 / 截屏取景 / 打开文件夹
            float bw = (pw - 8f) / 2f;
            // 以前这里只弹资源管理器，让你自己把图拷进去 —— 看着像"没有确定按钮"。
            // 改成系统选图窗口（FilePicker.exe），选好点「打开」直接生效。
            GuiButton(new Rect(px, y, bw, 38f), "从电脑选图", true,
                      delegate { StartNativePickFor(3); });
            GuiButton(new Rect(px + bw + 8f, y, bw, 38f), "游戏拍照", false, EnterGamePhotoMode);
            y += 44f;
            GuiButton(new Rect(px, y, bw, 34f), "截屏取景", false, () => StartCapture(false));
            GuiButton(new Rect(px + bw + 8f, y, bw, 34f), "打开文件夹", false, OpenFolder);
            y += 42f;

            // 选图窗口的状态要看得见：打开了 / 取消了 / 图读不出来
            if (!string.IsNullOrEmpty(importMsg) && Time.realtimeSinceStartup < importMsgUntil)
            {
                GUI.Label(new Rect(px, y - 6f, pw, 16f), importMsg, sNumLbl);
                y += 18f;
            }

            if (!avatarScanned) ScanAvatars();

            // 网格
            GUI.Label(new Rect(px, y, pw, 16f), "文件夹里的图片", sNumLbl);
            y += 20f;

            const int cols = 3;
            float cell = (pw - 16f) / cols;
            float gridTop = y;
            float gridH = H - (gridTop - PanelRect.y) - 20f;

            if (avatarFiles.Count == 0)
            {
                GUI.Label(new Rect(px, gridTop + 6f, pw, 20f), "还没有图片", sBody);
                GUI.Label(new Rect(px, gridTop + 28f, pw, 36f), "点「打开文件夹」把照片放进去，再回来这里", sNumLbl);
            }
            else
            {
                float contentH = Mathf.Ceil(avatarFiles.Count / (float)cols) * (cell + 6f);
                Rect view = new Rect(px, gridTop, pw, gridH);
                Rect canvas = new Rect(0f, 0f, pw - 8f, Mathf.Max(contentH, gridH));
                avatarScroll = DragScroll("avatar", view, avatarScroll, canvas.height);
                avatarScroll = GUI.BeginScrollView(view, avatarScroll, canvas, false, false, GUIStyle.none, GUIStyle.none);
                for (int i = 0; i < avatarFiles.Count; i++)
                {
                    int cx = i % cols, cy = i / cols;
                    Rect cellR = new Rect(cx * (cell + 4f), cy * (cell + 6f), cell - 4f, cell - 4f);
                    DrawAvatarCell(cellR, i);
                }
                GUI.EndScrollView();
            }

            // 删除放到遍历之后：ScanAvatars 会清空并重建列表，边遍历边改会越界
            if (avatarDelDo)
            {
                avatarDelDo = false;
                string p2 = avatarDelPath;
                avatarDelPath = "";
                DeleteAvatarFile(p2);
            }

            if (!string.IsNullOrEmpty(chatErr))
                GUI.Label(new Rect(px, PanelRect.y + H - 40f, pw, 16f), chatErr, sNumLbl);
        }

        private Vector2 avatarScroll = Vector2.zero;
        // 头像网格删除：第一次点角标变红，3 秒内再点一次才真删
        private string avatarDelPath = "";
        private float avatarDelUntil = 0f;
        private bool avatarDelDo = false;

        private void DeleteAvatarFile(string path)
        {
            try
            {
                string stem = Path.GetFileNameWithoutExtension(path);
                Texture2D t;
                if (avatarCache.TryGetValue(stem, out t)) { if (t != null) Destroy(t); avatarCache.Remove(stem); }
                string key = avatarMe ? MeAvatarKey : (selected != null ? AvatarKeyOf(selected) : null);
                if (File.Exists(path)) File.Delete(path);
                ScanAvatars();
                avatarScroll = Vector2.zero;
                if (!string.IsNullOrEmpty(key) && stem == key)
                    chatErr = "已删除正在用的这张，头像会先显示字母占位";
            }
            catch (Exception e) { chatErr = "删除失败：" + e.Message; }
        }

        private void DrawAvatarCell(Rect r, int index)
        {
            if (index < 0 || index >= avatarFiles.Count) return;
            AvatarEntry e = avatarFiles[index];

            GUI.DrawTexture(r, tCard);

            Texture2D th = ThumbOf(e);
            float pad = 6f;
            Rect inner = new Rect(r.x + pad, r.y + pad, r.width - pad * 2f, r.height - pad * 2f - 14f);
            if (th != null)
                GUI.DrawTexture(inner, th, ScaleMode.ScaleToFit);

            GUI.Label(new Rect(r.x + 4f, r.yMax - 16f, r.width - 8f, 14f), e.label, sNumLbl);

            // 右上角删除角标：先画，否则点击会被下面整格的按钮先吃掉
            Rect delR = new Rect(r.xMax - 26f, r.y + 3f, 22f, 22f);
            bool delArmed = avatarDelPath == e.path && Time.unscaledTime < avatarDelUntil;
            ApFill(delR, 11f, delArmed ? C(0.878f, 0.361f, 0.361f) : new Color(0f, 0f, 0f, 0.45f));
            IcDraw(new Rect(delR.x + 5f, delR.y + 5f, 12f, 12f), delArmed ? "trash" : "x", Color.white);
            if (GUI.Button(delR, GUIContent.none, GUIStyle.none))
            {
                if (delArmed) { avatarDelPath = e.path; avatarDelDo = true; avatarDelUntil = 0f; }
                else { avatarDelPath = e.path; avatarDelUntil = Time.unscaledTime + 3f; }
            }

            if (GUI.Button(r, GUIContent.none, GUIStyle.none))
            {
                string key = avatarMe ? MeAvatarKey
                           : (selected != null ? AvatarKeyOf(selected) : null);
                if (!string.IsNullOrEmpty(key))
                {
                    cropTarget = key;
                    if (e.stem == key)
                    {
                        // 已经是这张，直接刷新缓存
                        Texture2D oldT;
                        if (avatarCache.TryGetValue(key, out oldT) && oldT != null) Destroy(oldT);
                        avatarCache[key] = LoadCircleTexture(e.path, 256);
                        GoAvatarBack();
                    }
                    else
                    {
                        UseAvatarFile(e.path);
                    }
                }
            }
        }

        // ================= 裁剪页 =================
        private void DrawCropPage(float top)
        {
            float px = PanelRect.x + PAD;
            float pw = PW - PAD * 2f;

            Rect back = new Rect(px - 6f, top - 6f, 100f, 30f);
            WxBackBtn(new Rect(back.x + 1f, back.y + 2f, 26f, 26f));
            if (GUI.Button(back, GUIContent.none, GUIStyle.none))
            {
                page = 3;
                cropSrc = null;
            }

            if (cropSrc == null) return;

            GUI.Label(new Rect(px, top + 16f, pw, 26f), "框住想要的部分", sTitle);
            GUI.Label(new Rect(px, top + 44f, pw, 16f), "拖动图片移动 · 滚轮缩放", sSub);

            float boxTop = top + 70f;
            float boxH = H - (boxTop - PanelRect.y) - 108f;
            if (boxH < 120f) boxH = 120f;
            Rect box = new Rect(px, boxTop, pw, boxH);

            // 取景圈固定大小、位置不动；图片在圈下面拖动 / 滚轮缩放。
            // cropSide 仍然是「圈在图片坐标系里的边长」，它只决定图片放大倍率：
            //   scale = 圈的屏幕边长 / cropSide
            // 这样 ConfirmCrop 的裁剪逻辑一行都不用改，裁出来正好是圈里那块。
            float iw = cropSrc.width, ih = cropSrc.height;
            float frame = Mathf.Min(box.width, box.height) * 0.78f;
            if (frame < 90f) frame = 90f;
            Rect frameRect = new Rect(box.x + (box.width - frame) * 0.5f,
                                      box.y + (box.height - frame) * 0.5f, frame, frame);

            float scale = frame / Mathf.Max(1f, cropSide);
            float dw = iw * scale, dh = ih * scale;
            // 让图片里的 cropCenter 这个点落在圈中心
            float imgX = frameRect.center.x - cropCenter.x * scale;
            float imgY = frameRect.center.y - (ih - cropCenter.y) * scale;
            Rect imgRect = new Rect(imgX, imgY, dw, dh);

            // 放大后图片会比 box 大，先裁到 box 里再画，别盖到标题和按钮上
            GUI.BeginClip(box);
            GUI.DrawTexture(new Rect(imgRect.x - box.x, imgRect.y - box.y, dw, dh),
                            cropSrc, ScaleMode.StretchToFill);
            GUI.EndClip();

            // 圈外压暗（只压 box 内的部分）
            Color old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.5f);
            GUI.DrawTexture(new Rect(box.x, box.y, box.width, Mathf.Max(0f, frameRect.y - box.y)), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(box.x, frameRect.yMax, box.width, Mathf.Max(0f, box.yMax - frameRect.yMax)), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(box.x, frameRect.y, Mathf.Max(0f, frameRect.x - box.x), frameRect.height), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(frameRect.xMax, frameRect.y, Mathf.Max(0f, box.xMax - frameRect.xMax), frameRect.height), Texture2D.whiteTexture);
            GUI.color = old;

            // 圆形取景圈：最终裁出来就是圆的，所见即所得
            GUI.DrawTexture(frameRect, RingTex(160, 3), ScaleMode.StretchToFill);

            // 拖动：鼠标往哪拖，图片就往哪走（cropCenter 反向移动）
            Event e = Event.current;
            if (e.type == EventType.MouseDown && box.Contains(e.mousePosition))
            {
                cropDragging = true;
                cropDragMouse = e.mousePosition;
                cropDragCenter = cropCenter;
            }
            else if (e.type == EventType.MouseDrag && cropDragging)
            {
                Vector2 d = e.mousePosition - cropDragMouse;
                cropCenter = cropDragCenter - new Vector2(d.x / scale, -d.y / scale);
                ClampCrop();
            }
            else if (e.type == EventType.MouseUp)
            {
                cropDragging = false;
            }
            // 鼠标在窗口外松开时 IMGUI 收不到 MouseUp，用物理左键兜底，免得卡在拖动状态
            if (cropDragging && (GetAsyncKeyState(0x01) & 0x8000) == 0) cropDragging = false;

            // 滚轮：向上放大图片（cropSide 越小，图片放得越大）
            if (!cropWheelUsed && Mathf.Abs(cropWheel) > 0.01f && box.Contains(e.mousePosition))
            {
                cropWheelUsed = true;
                float minSide = Mathf.Max(24f, Mathf.Min(iw, ih) * 0.05f);
                cropSide = Mathf.Clamp(cropSide / Mathf.Pow(1.18f, cropWheel),
                                       minSide, Mathf.Min(iw, ih));
                ClampCrop();
            }

            // 底部按钮
            float by = PanelRect.y + H - 56f;
            float bw2 = (pw - 8f) / 2f;
            GuiButton(new Rect(px, by, bw2, 44f), "就这张", true, ConfirmCrop);
            GuiButton(new Rect(px + bw2 + 8f, by, bw2, 44f), "删掉头像", false, ClearAvatar);

            if (!string.IsNullOrEmpty(chatErr))
                GUI.Label(new Rect(px, by - 20f, pw, 16f), chatErr, sNumLbl);
        }

        private void ClampCrop()
        {
            if (cropSrc == null) return;
            float half = cropSide * 0.5f;
            cropCenter.x = Mathf.Clamp(cropCenter.x, half, Mathf.Max(half, cropSrc.width - half));
            cropCenter.y = Mathf.Clamp(cropCenter.y, half, Mathf.Max(half, cropSrc.height - half));
        }

        // ================= 通用小按钮 =================
        private void GuiButton(Rect r, string label, bool primary, Action onClick)
        {
            if (primary)
            {
                Color old = GUI.color;
                GUI.color = new Color(th.Accent.r, th.Accent.g, th.Accent.b, 1f);
                GUI.DrawTexture(r, tCardWhite);
                GUI.color = old;
                GUI.Label(r, label, sBtnTxt);
            }
            else
            {
                GUI.DrawTexture(r, tCard);
                GUI.Label(r, label, sBtnPlain);
            }
            if (GUI.Button(r, GUIContent.none, GUIStyle.none) && onClick != null) onClick();
        }

        private void DisposeAvatars()
        {
            foreach (KeyValuePair<string, Texture2D> kv in avatarCache)
                if (kv.Value != null) Destroy(kv.Value);
            avatarCache.Clear();
            for (int i = 0; i < avatarFiles.Count; i++)
                if (avatarFiles[i].thumb != null) Destroy(avatarFiles[i].thumb);
            avatarFiles.Clear();
            if (ringTex != null) Destroy(ringTex);
            if (gridSelTex != null) Destroy(gridSelTex);
            if (cropSrc != null) Destroy(cropSrc);
        }
    }
}
