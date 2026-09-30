using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Newtonsoft.Json;

namespace SideDesk.Services
{
    /// <summary>
    /// 网站 favicon 查询/下载/缓存服务，兼作本地文件图标（exe/图片）的加载工具。
    /// 下载的 favicon 持久化到本地，网址→本地图标路径建立索引，避免重复拉取远端图标。
    /// </summary>
    public static class FaviconService
    {
        // 测试缝隙：置为临时目录可隔离真实 LocalAppData（否则单测会读写用户真实缓存索引）
        internal static string? DirOverride;

        private static string DataDir => DirOverride ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDesk");
        private static string CacheDir => Path.Combine(DataDir, "favicons");
        private static string IndexFile => Path.Combine(DataDir, "favicon-cache.json");

        private static readonly HttpClient _http = CreateHttp();
        private static readonly Dictionary<string, string> _index = LoadIndex();
        private static readonly Dictionary<string, BitmapSource?> _iconCache = new();

        // 后台图标提取节流：选择弹窗会对上百个程序并发提取图标（且搜索每次按键都重建重提），
        // System.Drawing.Icon.ExtractAssociatedIcon 在高并发下会瞬时失败返回 null（GDI 句柄压力），
        // 形成“提取风暴”→ 刚添加的快捷项图标空白、需重启才恢复。限制后台并发数即可消除风暴。
        // 仅用于后台异步加载；UI 线程的同步 LoadFileIcon（按钮渲染/预览）不走限流，避免阻塞界面。
        private static readonly SemaphoreSlim _extractThrottle = new(4, 4);

        // 网址 favicon 重抓节流 + 失败负缓存：分组内多个网址项缓存图标同时失效时，
        // 避免并发发起大量 HTTP 抓取；对确实抓不到 favicon 的网址记录失败时刻，TTL 内不再重试，
        // 防止每次渲染都对同一失败网址重复抓取（呼应“缓存图标丢失时重新获取一次”的语义）。
        private static readonly SemaphoreSlim _fetchThrottle = new(3, 3);
        private static readonly Dictionary<string, DateTime> _fetchFailed = new();
        private static readonly TimeSpan _fetchRetryInterval = TimeSpan.FromMinutes(10);

        private static HttpClient CreateHttp()
        {
            var h = new HttpClient();
            h.Timeout = TimeSpan.FromSeconds(8);
            try { h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)"); } catch { }
            return h;
        }

        private static Dictionary<string, string> LoadIndex()
        {
            try
            {
                if (File.Exists(IndexFile))
                    return JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(IndexFile)) ?? new();
            }
            catch { }
            return new();
        }

        private static void SaveIndex()
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                File.WriteAllText(IndexFile, JsonConvert.SerializeObject(_index, Formatting.Indented));
            }
            catch { }
        }

        /// <summary>把网址归一化为源（scheme://host）作为缓存键。</summary>
        private static string? NormalizeKey(string url)
        {
            try
            {
                var u = new Uri(url);
                if (u.Scheme != "http" && u.Scheme != "https") return null;
                return u.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
            }
            catch { return null; }
        }

        /// <summary>测试隔离：切换 DirOverride 后重载索引并清空内存缓存。</summary>
        internal static void ResetCacheForTests()
        {
            lock (_index) { _index.Clear(); }
            lock (_iconCache) { _iconCache.Clear(); }
            lock (_fetchFailed) { _fetchFailed.Clear(); }
            foreach (var kv in LoadIndex()) lock (_index) { _index[kv.Key] = kv.Value; }
        }

        /// <summary>
        /// 取缓存并校验可解码：不可解码（如旧版把 200 返回的 HTML 错误页存成 .ico）则删除缓存、
        /// 返回 null 让调用方走重抓自愈。命中即信会让坏文件永久占坑——Heal 触发的重抓同样被
        /// TryGetCached 短路，图标永远空白（issue #42 实机取证发现）。
        /// </summary>
        internal static string? GetValidCachedOrPurge(string url)
        {
            var key = NormalizeKey(url);
            if (key == null) return null;
            var cached = TryGetCached(url);
            if (cached == null) return null;
            if (LoadFileIcon(cached) != null) return cached;
            try
            {
                lock (_index) { _index.Remove(key); File.Delete(cached); SaveIndex(); }
                Framework.RuntimeLog.Info("Favicon", "缓存自愈：删除不可解码的坏图标 " + cached);
            }
            catch { }
            return null;
        }

        /// <summary>尝试直接命中缓存，返回本地 favicon 文件路径（未命中返回 null）。</summary>
        public static string? TryGetCached(string url)
        {
            var key = NormalizeKey(url);
            if (key == null) return null;
            lock (_index)
            {
                if (_index.TryGetValue(key, out var path) && File.Exists(path)) return path;
            }
            return null;
        }

        /// <summary>
        /// 异步获取网站 favicon：先查缓存；未命中则抓取页面解析 link[rel=icon]，
        /// 回退 /favicon.ico；下载到本地缓存并返回本地文件路径。失败返回 null。
        /// </summary>
        public static async Task<string?> FetchFaviconAsync(string url)
        {
            var key = NormalizeKey(url);
            if (key == null) return null;

            var cached = GetValidCachedOrPurge(url);
            if (cached != null) return cached;

            // 候选列表：页面解析出的图标链接在前，/favicon.ico 兜底
            var candidates = new List<string>();
            var parsed = await ResolvePageIconAsync(url);
            if (!string.IsNullOrEmpty(parsed)) candidates.Add(parsed);
            candidates.Add(key.TrimEnd('/') + "/favicon.ico");

            foreach (var favUrl in candidates)
            {
                try
                {
                    byte[]? bytes = await DownloadIconAsync(favUrl);
                    if (bytes == null) continue;
                    string? ext = GuessExt(favUrl, bytes);
                    Framework.RuntimeLog.Debug("Favicon", $"cand {favUrl} len={bytes.Length} ext={(ext ?? "<reject>")}");
                    if (ext == null) continue;   // 内容不是图片（HTML 错误页/防爬页）——尝试下一个候选
                    if (ext == ".svg") continue; // WPF 无法直接渲染 svg，尝试下一个候选
                    Directory.CreateDirectory(CacheDir);
                    string localPath = Path.Combine(CacheDir, SafeFileName(key) + ext);
                    await File.WriteAllBytesAsync(localPath, bytes);
                    lock (_index)
                    {
                        _index[key] = localPath;
                        SaveIndex();
                    }
                    return localPath;
                }
                catch (Exception ex) { Framework.RuntimeLog.Debug("Favicon", $"cand {favUrl} failed: {ex.Message}"); }
            }
            return null;
        }

        /// <summary>CDP 兜底抓取接缝（单测注入假抓取器）；默认让真实浏览器取字节（issue #49）。</summary>
        internal static Func<string, Task<CdpFetchResult?>> CdpFetchOverride { get; set; } = url => CdpPageFetcher.TryFetchAsync(url);

        /// <summary>当前是否允许 CDP 兜底（仅 CDP 模式启用）</summary>
        private static bool IsCdpModeAllowed()
        {
            try
            {
                var mode = (Application.Current as App)?.AppSettings?.DataConnectionMode;
                return string.Equals(mode, "cdp", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>
        /// 解析页面声明的图标链接。直连抓页面；直连失败（空体/反爬页）或页面无图标声明时，
        /// 经 CDP 浏览器重抓同一页面再解析（部分站点对 .NET HttpClient 直连返回 202 空体）。
        /// </summary>
        private static async Task<string?> ResolvePageIconAsync(string url)
        {
            string? html = null;
            try { html = await _http.GetStringAsync(url); }
            catch (Exception ex) { Framework.RuntimeLog.Debug("Favicon", $"page {url} fetch failed: {ex.Message}"); }

            string? parsed = null;
            if (!string.IsNullOrWhiteSpace(html)) parsed = ParseFaviconLink(html, url);
            Framework.RuntimeLog.Debug("Favicon", $"page {url} len={html?.Length ?? 0} parsed={(parsed ?? "<null>")}");
            if (parsed != null) return parsed;

            if (!IsCdpModeAllowed()) return null;
            var viaCdp = await CdpFetchOverride(url);
            if (viaCdp == null) return null;
            var cdpHtml = DecodeText(viaCdp.Bytes);
            var parsedViaCdp = string.IsNullOrEmpty(cdpHtml) ? null : ParseFaviconLink(cdpHtml, url);
            Framework.RuntimeLog.Debug("Favicon", $"page {url} via cdp len={cdpHtml?.Length ?? 0} parsed={(parsedViaCdp ?? "<null>")}");
            return parsedViaCdp;
        }

        /// <summary>
        /// 下载图标字节。直连取到有效图片即用；直连失败或内容被判非图片（防爬页）时，
        /// 经 CDP 浏览器兜底重取同一 URL。
        /// </summary>
        private static async Task<byte[]?> DownloadIconAsync(string favUrl)
        {
            try
            {
                var bytes = await _http.GetByteArrayAsync(favUrl);
                if (GuessExt(favUrl, bytes) != null) return bytes;
                Framework.RuntimeLog.Debug("Favicon", $"cand {favUrl} direct 内容非图片 → cdp 兜底");
            }
            catch (Exception ex) { Framework.RuntimeLog.Debug("Favicon", $"cand {favUrl} direct failed: {ex.Message}"); }
            
            if (!IsCdpModeAllowed()) return null;
            var viaCdp = await CdpFetchOverride(favUrl);
            return viaCdp?.Bytes;
        }

        /// <summary>响应体按 UTF-8 解码为文本（图标链接是 ASCII，编码不完美也不影响解析）。</summary>
        private static string DecodeText(byte[] bytes)
        {
            try { return System.Text.Encoding.UTF8.GetString(bytes); }
            catch { return ""; }
        }

        /// <summary>
        /// 后台节流抓取网站 favicon：命中本地缓存立即返回（不占限流额度），否则排队等信号量后再抓取。
        /// 供“分组内多个网址项缓存图标同时失效需批量重抓”的场景使用，避免并发 HTTP 风暴；
        /// 对抓取失败的网址在 _fetchRetryInterval 内不再重试，避免对无图标网址每次渲染重复请求。
        /// </summary>
        public static async Task<string?> FetchFaviconThrottledAsync(string url)
        {
            var cached = GetValidCachedOrPurge(url);
            if (cached != null) return cached;

            var key = NormalizeKey(url);
            if (key == null) return null;

            // TTL 内已失败过则跳过，避免对无 favicon 网址的重复抓取风暴
            lock (_fetchFailed)
            {
                if (_fetchFailed.TryGetValue(key, out var ts) && DateTime.UtcNow - ts < _fetchRetryInterval)
                {
                    Framework.RuntimeLog.Debug("Favicon", $"throttled {key} suppressed (failed {(int)(DateTime.UtcNow - ts).TotalMinutes} min ago)");
                    return null;
                }
            }

            await _fetchThrottle.WaitAsync().ConfigureAwait(false);
            string? path;
            try { path = await FetchFaviconAsync(url).ConfigureAwait(false); }
            finally { _fetchThrottle.Release(); }

            lock (_fetchFailed)
            {
                if (string.IsNullOrEmpty(path)) _fetchFailed[key] = DateTime.UtcNow;
                else _fetchFailed.Remove(key);
            }
            return path;
        }

        /// <summary>从页面 HTML 解析 &lt;link rel="icon"&gt; 的 href（支持相对路径/协议相对路径）。</summary>
        /// <summary>解析页面 favicon 声明：收集全部 icon 类 link（含 apple-touch-icon），按 sizes 面积降序
        /// 取最大尺寸——首个 rel=icon 常是 16×16 低质帧，大图标模式放大模糊「LOGO 不正确」（issue #42）。</summary>
        internal static string? ParseFaviconLink(string html, string baseUrl)
        {
            (string Url, long Area)? best = null;
            foreach (Match tag in Regex.Matches(html, @"<link\b[^>]*>", RegexOptions.IgnoreCase))
            {
                var relM = Regex.Match(tag.Value, @"rel\s*=\s*[""']([^""']*)[""']", RegexOptions.IgnoreCase);
                if (!relM.Success) continue;
                string rel = relM.Groups[1].Value.Trim().ToLowerInvariant();
                bool isIcon = rel == "icon" || rel == "shortcut icon" || rel.Split(' ').Contains("icon")
                    || rel.Split(' ').Contains("apple-touch-icon"); // apple-touch-icon 通常 180×180 高质量
                if (!isIcon) continue;
                var hrefM = Regex.Match(tag.Value, @"href\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase);
                if (!hrefM.Success) continue;
                string hrefVal = hrefM.Groups[1].Value.Trim();
                if (string.IsNullOrEmpty(hrefVal) || hrefVal.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
                string abs;
                try { abs = new Uri(new Uri(baseUrl), hrefVal).AbsoluteUri; } catch { continue; }

                long area = 0; // 无 sizes 声明按 0（排序垫底但仍是有效候选）
                var sizeM = Regex.Match(tag.Value, @"sizes\s*=\s*[""']([^""']*)[""']", RegexOptions.IgnoreCase);
                if (sizeM.Success)
                {
                    var dim = Regex.Match(sizeM.Groups[1].Value, @"(\d+)\s*[x×]\s*(\d+)", RegexOptions.IgnoreCase);
                    if (dim.Success) area = long.Parse(dim.Groups[1].Value) * long.Parse(dim.Groups[2].Value);
                }
                if (best == null || area > best.Value.Area)
                    best = (abs, area);
            }
            return best?.Url;
        }

        /// <summary>按文件魔数/扩展名推断图片格式；内容不是图片（如 200 返回的 HTML 错误/防爬页）返回 null。</summary>
        internal static string? GuessExt(string url, byte[] bytes)
        {
            if (bytes.Length >= 4 && bytes[0] == 0x89 && bytes[1] == 0x50) return ".png";
            if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8) return ".jpg";
            if (bytes.Length >= 6 && bytes[0] == 'G' && bytes[1] == 'I' && bytes[2] == 'F') return ".gif";
            // ICO 魔数校验（00 00 01 00）：URL 以 .ico 结尾但内容不是 ICO 的（HTML 错误页/防爬页常见，
            // 曾被原样存成 .ico → 渲染垃圾）
            if (bytes.Length >= 4 && bytes[0] == 0 && bytes[1] == 0 && bytes[2] == 1 && bytes[3] == 0) return ".ico";
            // 内容以 '<' 开头 = HTML/XML（错误页、首页跳转），不是任何图片格式 → null 让调用方试下一候选
            foreach (var b in bytes)
            {
                if (b == 0x3C /* '<' */) return null;
                if (b != 0x20 && b != 0x09 && b != 0x0D && b != 0x0A) break;
            }
            string path = url.Split('?')[0].ToLowerInvariant();
            if (path.EndsWith(".png")) return ".png";
            if (path.EndsWith(".jpg") || path.EndsWith(".jpeg")) return ".jpg";
            if (path.EndsWith(".gif")) return ".gif";
            if (path.EndsWith(".svg")) return ".svg";
            // 魔数与后缀都无法识别：URL 以 .ico 结尾仍交给解码器（解码失败不入缓存，自愈链路可重试）；其余无效
            return path.EndsWith(".ico") ? ".ico" : null;
        }

        private static string SafeFileName(string key)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                key = key.Replace(c, '_');
            return key.Replace("://", "_").Replace(":", "_").Replace(".", "_");
        }

        // ---------- 本地文件图标加载（供按钮渲染/预览复用） ----------

        /// <summary>判断图标字符串是否为路径形式（含路径分隔符，或为实际存在的文件）。</summary>
        public static bool IsPathIcon(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return false;
            if (s.IndexOfAny(new[] { '\\', '/' }) >= 0) return true;
            try { return File.Exists(s); } catch { return false; }
        }

        /// <summary>
        /// 从本地文件加载图标（带缓存）：exe 等提取关联图标，
        /// png/jpg/ico 等图片直接解码；.lnk 解析到目标/自定义图标提取，避免快捷方式箭头角标。失败返回 null。
        /// </summary>
        public static BitmapSource? LoadFileIcon(string? path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            lock (_iconCache)
            {
                if (_iconCache.TryGetValue(path, out var cached)) return cached;
            }
            BitmapSource? result = null;
            try
            {
                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext == ".lnk")
                {
                    // .lnk 的关联图标会被 shell 烘入快捷方式箭头角标，解析到自定义图标位置或目标文件提取纯图标
                    var resolved = ResolveShortcutIcon(path);
                    if (resolved != null)
                        result = LoadResolvedIcon(resolved.Value.File, resolved.Value.Index);
                }
                if (result == null)
                {
                    if (ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".ico")
                        result = DecodeImageFile(path);
                    else
                        result = ExtractAssociatedIconSource(path);
                }
            }
            catch { }
            // 只缓存成功结果：提取失败（如选择弹窗并发风暴中的瞬时失败）若缓存 null 会永久毒化该路径，
            // 导致刚添加的快捷项无图标、重启后才恢复；不缓存失败让下次调用可重试
            if (result != null)
            {
                lock (_iconCache) { _iconCache[path] = result; }
            }
            return result;
        }

        /// <summary>
        /// 后台节流加载文件图标：命中缓存立即返回（不占限流额度），否则排队等信号量后在线程池提取。
        /// 供选择弹窗等“对大量程序并发提图标”的场景使用，避免无上限并发引发 ExtractAssociatedIcon 瞬时失败风暴；
        /// 缓存优先也让搜索重建列表时对已加载图标的重复请求瞬间返回，不再重复提取。
        /// </summary>
        public static async Task<BitmapSource?> LoadFileIconThrottledAsync(string? path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            lock (_iconCache) { if (_iconCache.TryGetValue(path, out var cached)) return cached; }
            await _extractThrottle.WaitAsync().ConfigureAwait(false);
            try { return await Task.Run(() => LoadFileIcon(path)).ConfigureAwait(false); }
            finally { _extractThrottle.Release(); }
        }

        /// <summary>解码 png/jpg/ico 等图片文件，失败抛异常由调用方兜底。</summary>
        private static BitmapSource DecodeImageFile(string path)
        {
            // 多帧 ICO：BitmapImage 默认取第 0 帧（通常 16×16），大图标模式放大即模糊「LOGO 不正确」——
            // 用 IconBitmapDecoder 显式选像素面积最大的帧（issue #42）。其余格式保持原路径。
            if (path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using var fs = File.OpenRead(path);
                    var decoder = new IconBitmapDecoder(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    BitmapSource? biggest = null; long bestPx = 0;
                    foreach (var f in decoder.Frames)
                    {
                        long px = (long)f.PixelWidth * f.PixelHeight;
                        if (px > bestPx) { bestPx = px; biggest = f; }
                    }
                    if (biggest != null)
                    {
                        if (biggest.CanFreeze) biggest.Freeze();
                        return biggest;
                    }
                }
                catch { /* 帧枚举失败（非标准 ICO）回退 BitmapImage */ }
            }
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.UriSource = new Uri(path, UriKind.Absolute);
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.EndInit();
            if (bi.CanFreeze) bi.Freeze();
            return bi;
        }

        /// <summary>提取文件关联图标并转 BitmapSource，失败返回 null。</summary>
        private static BitmapSource? ExtractAssociatedIconSource(string path)
        {
            using (var icon = System.Drawing.Icon.ExtractAssociatedIcon(path))
            {
                if (icon == null) return null;
                var src = Imaging.CreateBitmapSourceFromHIcon(
                    icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                if (src.CanFreeze) src.Freeze();
                return src;
            }
        }

        /// <summary>
        /// 解析 .lnk 快捷方式的图标来源：优先自定义图标位置（IconLocation，含索引），否则目标文件（TargetPath）。
        /// 解析失败返回 null（调用方回退默认提取）。
        /// </summary>
        private static (string File, int Index)? ResolveShortcutIcon(string lnkPath)
        {
            try
            {
                var shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return null;
                object shell = Activator.CreateInstance(shellType)!;
                try
                {
                    object lnk = shellType.InvokeMember("CreateShortcut",
                        System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath })!;
                    string iconLocation = lnk.GetType().InvokeMember("IconLocation",
                        System.Reflection.BindingFlags.GetProperty, null, lnk, null) as string ?? "";
                    string targetPath = lnk.GetType().InvokeMember("TargetPath",
                        System.Reflection.BindingFlags.GetProperty, null, lnk, null) as string ?? "";
                    Marshal.ReleaseComObject(lnk);

                    // IconLocation 形如 "C:\app.ico, 2"，为空表示未设自定义图标
                    string file = iconLocation;
                    int index = 0;
                    int comma = iconLocation.LastIndexOf(',');
                    if (comma >= 0)
                    {
                        file = iconLocation.Substring(0, comma).Trim();
                        int.TryParse(iconLocation.Substring(comma + 1).Trim(), out index);
                    }
                    file = file.Trim().Trim('"');
                    if (string.IsNullOrEmpty(file) || !File.Exists(file))
                    {
                        file = targetPath;
                        index = 0;
                    }
                    if (string.IsNullOrEmpty(file) || !File.Exists(file)) return null;
                    return (file, index);
                }
                finally
                {
                    Marshal.ReleaseComObject(shell);
                }
            }
            catch { return null; }
        }

        /// <summary>从解析后的快捷方式图标来源加载：图片文件直接解码，exe/dll 按索引提取。</summary>
        private static BitmapSource? LoadResolvedIcon(string file, int index)
        {
            string ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".ico")
                return DecodeImageFile(file);
            if (index <= 0)
                return ExtractAssociatedIconSource(file) ?? ExtractIconByIndex(file, 0);
            return ExtractIconByIndex(file, index) ?? ExtractAssociatedIconSource(file);
        }

        /// <summary>按图标索引从 exe/dll 提取图标（PrivateExtractIcons），失败返回 null。</summary>
        private static BitmapSource? ExtractIconByIndex(string file, int index)
        {
            var icons = new IntPtr[1];
            var ids = new int[1];
            int n = PrivateExtractIcons(file, index, 48, 48, icons, ids, 1, 0);
            if (n <= 0 || icons[0] == IntPtr.Zero) return null;
            var src = Imaging.CreateBitmapSourceFromHIcon(
                icons[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            if (src.CanFreeze) src.Freeze();
            DestroyIcon(icons[0]);
            return src;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int PrivateExtractIcons(
            string szFileName, int nIconIndex, int cxIcon, int cyIcon,
            [Out] IntPtr[] phicon, [Out] int[] piconid, int nIcons, int flags);

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr hIcon);
    }
}
