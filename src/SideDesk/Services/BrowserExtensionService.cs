using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Win32;
using SideDesk.Models;

namespace SideDesk.Services;

/// <summary>
/// 浏览器扩展管理服务：负责 SideDesk Chrome Extension 的下载、hash 校验、解压部署与注册表注册。
/// <para>
/// 工作流程：
/// 1. 启动时（插件模式开启）检查远端 zip 的 hash 是否与本地一致，不一致则重新下载并解压；
/// 2. 解压到 %LocalAppData%\SideDesk\BrowserExtension\sidedesk-chrome-extension\；
/// 3. 通过注册表 External Extension 机制将扩展注册到所有已知 Chromium 浏览器（默认浏览器 + 已登记浏览器）。
/// </para>
/// </summary>
public sealed class BrowserExtensionService
{
    private static readonly Lazy<BrowserExtensionService> _instance = new(() => new BrowserExtensionService());
    public static BrowserExtensionService Instance => _instance.Value;

    /// <summary>扩展 zip 下载地址（CDN）</summary>
    private const string ExtensionZipUrl = "https://cdn.bigjing.com/updates/sidedesk-cn/sidedesk-chrome-extension.zip";

    /// <summary>扩展存储根目录</summary>
    private static readonly string BaseDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDesk", "BrowserExtension");

    /// <summary>zip 本地缓存路径</summary>
    private static readonly string ZipPath = Path.Combine(BaseDir, "sidedesk-chrome-extension.zip");

    /// <summary>解压后的扩展目录</summary>
    private static readonly string ExtensionDir = Path.Combine(BaseDir, "sidedesk-chrome-extension");

    /// <summary>元数据文件（记录 hash / size / etag / 最后检查时间）</summary>
    private static readonly string MetaPath = Path.Combine(BaseDir, "extension-meta.json");

    private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(60) };

    private bool _isWorking;

    private BrowserExtensionService() { }

    // ==================== 公共 API ====================

    /// <summary>
    /// 启动时调用：检查远端 hash，若变化则下载 + 解压 + 注册到所有浏览器。
    /// 仅在 DataConnectionMode == "extension" 时由 App 启动流程触发。
    /// </summary>
    public async Task CheckAndUpdateAsync()
    {
        if (_isWorking) return;
        _isWorking = true;
        try
        {
            Directory.CreateDirectory(BaseDir);

            var meta = LoadMeta();
            bool needDownload = true;

            // 尝试 HEAD 请求获取 ETag / Content-Length，与本地元数据比对以跳过不必要的下载
            try
            {
                using var headReq = new HttpRequestMessage(HttpMethod.Head, ExtensionZipUrl);
                using var headResp = await _http.SendAsync(headReq);
                if (headResp.IsSuccessStatusCode)
                {
                    var etag = headResp.Headers.ETag?.Tag;
                    var contentLen = headResp.Content.Headers.ContentLength;
                    if (!string.IsNullOrEmpty(etag) && etag == meta.ETag && contentLen == meta.Size)
                        needDownload = false;
                    else if (contentLen.HasValue && contentLen == meta.Size && meta.Sha256 != null && File.Exists(ZipPath))
                    {
                        // size 相同且本地 zip 存在：校验本地 hash 确认完整性
                        var localHash = ComputeFileSha256(ZipPath);
                        if (localHash == meta.Sha256) needDownload = false;
                    }
                }
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Warn($"[BrowserExtension] HEAD check failed, will download: {ex.Message}");
            }

            if (needDownload)
            {
                Framework.RuntimeLog.Debug("[BrowserExtension] downloading extension zip...");
                var tempZip = ZipPath + ".tmp";
                try
                {
                    var bytes = await _http.GetByteArrayAsync(ExtensionZipUrl);
                    await File.WriteAllBytesAsync(tempZip, bytes);

                    var newHash = ComputeFileSha256(tempZip);
                    if (newHash == meta.Sha256 && Directory.Exists(ExtensionDir))
                    {
                        // hash 未变，无需重新解压
                        File.Delete(tempZip);
                        Framework.RuntimeLog.Debug("[BrowserExtension] hash unchanged, skip extraction");
                    }
                    else
                    {
                        // hash 变化或首次安装：替换 zip + 重新解压
                        if (File.Exists(ZipPath)) File.Delete(ZipPath);
                        File.Move(tempZip, ZipPath);
                        ExtractExtension();
                        meta.Sha256 = newHash;
                        meta.Size = new FileInfo(ZipPath).Length;
                        Framework.RuntimeLog.Debug($"[BrowserExtension] extension updated, sha256={newHash[..12]}...");
                    }

                    // 更新 ETag（重新 HEAD 或从下载响应获取；简化处理：下载后标记）
                    meta.LastCheckUtc = DateTime.UtcNow;
                    SaveMeta(meta);
                }
                catch
                {
                    try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
                    throw;
                }
            }
            else
            {
                meta.LastCheckUtc = DateTime.UtcNow;
                SaveMeta(meta);
                Framework.RuntimeLog.Debug("[BrowserExtension] up-to-date, no action needed");
            }

            // 无论是否更新，都确保扩展已注册到所有浏览器（注册表可能被用户/浏览器清理）
            if (Directory.Exists(ExtensionDir))
                RegisterToAllBrowsers();
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn($"[BrowserExtension] check/update failed: {ex.Message}");
        }
        finally
        {
            _isWorking = false;
        }
    }

    /// <summary>
    /// 为指定浏览器注册扩展（添加新浏览器时调用）。
    /// 仅在扩展已解压到位时生效。
    /// </summary>
    public void RegisterForBrowser(BrowserConfig browser)
    {
        if (!Directory.Exists(ExtensionDir)) return;
        try
        {
            var vendorKey = GetRegistryVendorPath(browser.ExePath);
            if (vendorKey == null) return;
            WriteExtensionRegistry(vendorKey);
            Framework.RuntimeLog.Debug($"[BrowserExtension] registered for browser: {browser.Name} ({vendorKey})");
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn($"[BrowserExtension] register for {browser.Name} failed: {ex.Message}");
        }
    }

    /// <summary>
    /// 为默认浏览器注册扩展（首次开启插件模式时调用）。
    /// </summary>
    public void RegisterForDefaultBrowser()
    {
        if (!Directory.Exists(ExtensionDir)) return;
        try
        {
            var defaultExe = DataPollingService.FindDefaultBrowserExe();
            if (string.IsNullOrEmpty(defaultExe)) return;
            var vendorKey = GetRegistryVendorPath(defaultExe);
            if (vendorKey == null) return;
            WriteExtensionRegistry(vendorKey);
            Framework.RuntimeLog.Debug($"[BrowserExtension] registered for default browser: {defaultExe}");
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn($"[BrowserExtension] register for default browser failed: {ex.Message}");
        }
    }

    /// <summary>
    /// 完整安装流程：下载 + 解压 + 注册所有浏览器。
    /// 用于用户在设置中切换到「插件模式」时触发。
    /// </summary>
    public async Task InstallAsync()
    {
        if (_isWorking) return;
        _isWorking = true;
        try
        {
            Directory.CreateDirectory(BaseDir);

            // 如果本地 zip 不存在或扩展目录不存在，强制下载
            if (!File.Exists(ZipPath) || !Directory.Exists(ExtensionDir))
            {
                Framework.RuntimeLog.Debug("[BrowserExtension] first install, downloading...");
                var bytes = await _http.GetByteArrayAsync(ExtensionZipUrl);
                await File.WriteAllBytesAsync(ZipPath, bytes);
                ExtractExtension();

                var meta = LoadMeta();
                meta.Sha256 = ComputeFileSha256(ZipPath);
                meta.Size = new FileInfo(ZipPath).Length;
                meta.LastCheckUtc = DateTime.UtcNow;
                SaveMeta(meta);
            }

            RegisterToAllBrowsers();
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn($"[BrowserExtension] install failed: {ex.Message}");
        }
        finally
        {
            _isWorking = false;
        }
    }

    /// <summary>扩展是否已安装（本地目录存在且含 manifest.json）</summary>
    public bool IsInstalled => Directory.Exists(ExtensionDir) && File.Exists(Path.Combine(ExtensionDir, "manifest.json"));

    /// <summary>
    /// 卸载扩展：删除本地目录、zip 缓存、元数据，并清理所有浏览器注册表项。
    /// 用于用户从插件模式切换到 CDP 模式时调用。
    /// </summary>
    public void Uninstall()
    {
        try
        {
            // 1. 删除扩展目录
            if (Directory.Exists(ExtensionDir))
            {
                Directory.Delete(ExtensionDir, true);
                Framework.RuntimeLog.Debug($"[BrowserExtension] removed extension dir: {ExtensionDir}");
            }

            // 2. 删除 zip 缓存和元数据
            foreach (var f in new[] { ZipPath, MetaPath })
            {
                if (File.Exists(f))
                {
                    File.Delete(f);
                    Framework.RuntimeLog.Debug($"[BrowserExtension] removed: {f}");
                }
            }

            // 3. 清理所有浏览器注册表项
            UnregisterFromAllBrowsers();

            Framework.RuntimeLog.Debug("[BrowserExtension] uninstall complete");
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn($"[BrowserExtension] uninstall failed: {ex.Message}");
        }
    }

    /// <summary>获取已安装的扩展版本号（从 manifest.json 读取）</summary>
    public string? GetInstalledVersion()
    {
        try
        {
            var manifestPath = Path.Combine(ExtensionDir, "manifest.json");
            if (!File.Exists(manifestPath)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            return doc.RootElement.TryGetProperty("version", out var v) ? v.GetString() : null;
        }
        catch { return null; }
    }

    // ==================== 内部实现 ====================

    /// <summary>解压 zip 到扩展目录（先清空旧目录）</summary>
    private void ExtractExtension()
    {
        if (Directory.Exists(ExtensionDir))
            Directory.Delete(ExtensionDir, true);

        Directory.CreateDirectory(ExtensionDir);

        // 解压到临时目录，处理 zip 内可能有一层根文件夹的情况
        var tempDir = Path.Combine(BaseDir, $".extract_{Guid.NewGuid():N}");
        try
        {
            ZipFile.ExtractToDirectory(ZipPath, tempDir);

            // 如果解压后只有一个子目录且含 manifest.json，则以该子目录为扩展根
            var root = tempDir;
            if (!File.Exists(Path.Combine(root, "manifest.json")))
            {
                var subDirs = Directory.GetDirectories(root);
                if (subDirs.Length == 1 && File.Exists(Path.Combine(subDirs[0], "manifest.json")))
                    root = subDirs[0];
            }

            // 移动文件到最终目录
            foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(root, file);
                var dest = Path.Combine(ExtensionDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(file, dest, true);
            }

            Framework.RuntimeLog.Debug($"[BrowserExtension] extracted to {ExtensionDir}");
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
        }
    }

    /// <summary>注册扩展到所有已知浏览器（默认浏览器 + ProgramRegistry 中登记的浏览器）</summary>
    private void RegisterToAllBrowsers()
    {
        var registered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. 默认浏览器
        try
        {
            var defaultExe = DataPollingService.FindDefaultBrowserExe();
            if (!string.IsNullOrEmpty(defaultExe))
            {
                var vendorKey = GetRegistryVendorPath(defaultExe);
                if (vendorKey != null && registered.Add(vendorKey))
                    WriteExtensionRegistry(vendorKey);
            }
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn($"[BrowserExtension] register default browser failed: {ex.Message}");
        }

        // 2. ProgramRegistry 中登记的浏览器
        try
        {
            var app = (App)System.Windows.Application.Current;
            foreach (var browser in app.ProgramRegistry.Browsers)
            {
                if (string.IsNullOrEmpty(browser.ExePath)) continue;
                var vendorKey = GetRegistryVendorPath(browser.ExePath);
                if (vendorKey != null && registered.Add(vendorKey))
                    WriteExtensionRegistry(vendorKey);
            }
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn($"[BrowserExtension] register listed browsers failed: {ex.Message}");
        }
    }

    /// <summary>从所有浏览器注册表中移除扩展项</summary>
    private void UnregisterFromAllBrowsers()
    {
        var extId = GetExtensionId();
        var processed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryRemove(string? vendorKey)
        {
            if (vendorKey == null || !processed.Add(vendorKey)) return;
            try
            {
                var regPath = $@"{vendorKey}\Extensions\{extId}";
                Registry.CurrentUser.DeleteSubKeyTree(regPath, false);
                Framework.RuntimeLog.Debug($"[BrowserExtension] registry removed: HKCU\\{regPath}");
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Warn($"[BrowserExtension] unregister {vendorKey} failed: {ex.Message}");
            }
        }

        // 1. 默认浏览器
        try
        {
            var defaultExe = DataPollingService.FindDefaultBrowserExe();
            TryRemove(GetRegistryVendorPath(defaultExe ?? ""));
        }
        catch { }

        // 2. ProgramRegistry 中登记的浏览器
        try
        {
            var app = (App)System.Windows.Application.Current;
            foreach (var browser in app.ProgramRegistry.Browsers)
                TryRemove(GetRegistryVendorPath(browser.ExePath ?? ""));
        }
        catch { }
    }

    /// <summary>
    /// 根据浏览器 exe 路径推断注册表 Vendor 子路径。
    /// 返回如 "Software\Google\Chrome" 或 null（不支持的浏览器）。
    /// </summary>
    private static string? GetRegistryVendorPath(string exePath)
    {
        if (string.IsNullOrEmpty(exePath)) return null;
        var exeName = Path.GetFileNameWithoutExtension(exePath).ToLowerInvariant();

        return exeName switch
        {
            "chrome" => @"Software\Google\Chrome",
            "msedge" => @"Software\Microsoft\Edge",
            "brave" => @"Software\BraveSoftware\Brave-Browser",
            "vivaldi" => @"Software\Vivaldi",
            "opera" => @"Software\Opera Software\Opera Stable",
            "opera_gx" => @"Software\Opera Software\Opera GX Stable",
            "yandex" => @"Software\Yandex\YandexBrowser",
            "centbrowser" => @"Software\CentBrowser",
            "360se" => @"Software\360Se6",
            "360chrome" => @"Software\360Chrome",
            "qqbrowser" => @"Software\Tencent\QQBrowser",
            "sogouexplorer" => @"Software\Sogou\SogouExplorer",
            "2345explorer" => @"Software\2345.com\2345Explorer",
            _ => null
        };
    }

    /// <summary>
    /// 写入注册表 External Extension 键：HKCU\{vendorPath}\Extensions\{extId} → path = 扩展目录。
    /// Chromium 浏览器启动时会读取此键并加载未打包扩展。
    /// </summary>
    private void WriteExtensionRegistry(string vendorPath)
    {
        // 扩展 ID：从 manifest.json 的 key 字段计算，若无 key 则用固定 ID（基于安装路径哈希）
        var extId = GetExtensionId();
        var regPath = $@"{vendorPath}\Extensions\{extId}";

        using var key = Registry.CurrentUser.CreateSubKey(regPath);
        if (key == null) return;
        key.SetValue("path", ExtensionDir, RegistryValueKind.String);

        // 同时写入 external_crx 为空确保不冲突（部分浏览器版本检查此值）
        // 不写 external_version，让浏览器从 manifest 读取
        Framework.RuntimeLog.Debug($"[BrowserExtension] registry written: HKCU\\{regPath}");
    }

    /// <summary>
    /// 获取扩展 ID：优先从 manifest.json 的 "key" 字段计算（Chromium 标准算法），
    /// 若无 key 字段则基于扩展目录绝对路径生成确定性 ID。
    /// </summary>
    private string GetExtensionId()
    {
        try
        {
            var manifestPath = Path.Combine(ExtensionDir, "manifest.json");
            if (File.Exists(manifestPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
                if (doc.RootElement.TryGetProperty("key", out var keyElem))
                {
                    var keyStr = keyElem.GetString();
                    if (!string.IsNullOrEmpty(keyStr))
                        return ComputeIdFromKey(keyStr!);
                }
            }
        }
        catch { }

        // 兜底：基于路径生成确定性 ID
        return ComputeIdFromPath(ExtensionDir);
    }

    /// <summary>从 manifest.json 的 key 字段计算扩展 ID（Chromium 标准：SHA256 → 取前 16 字节 → 映射到 a-p）</summary>
    private static string ComputeIdFromKey(string base64Key)
    {
        try
        {
            var keyBytes = Convert.FromBase64String(base64Key);
            var hash = SHA256.HashData(keyBytes);
            return HashToExtensionId(hash);
        }
        catch
        {
            return ComputeIdFromPath(ExtensionDir);
        }
    }

    /// <summary>从路径生成确定性扩展 ID（与 Chromium 对未打包扩展的 ID 计算方式一致）</summary>
    private static string ComputeIdFromPath(string path)
    {
        // Chromium 对 --load-extension 的 ID 计算：SHA256(absolute_path) → 前 16 字节 → a-p 映射
        var pathBytes = System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(path));
        var hash = SHA256.HashData(pathBytes);
        return HashToExtensionId(hash);
    }

    /// <summary>将 SHA256 前 16 字节转换为 32 字符扩展 ID（每个半字节映射到 a-p）</summary>
    private static string HashToExtensionId(byte[] hash)
    {
        var id = new char[32];
        for (int i = 0; i < 16; i++)
        {
            id[i * 2] = (char)('a' + (hash[i] >> 4));
            id[i * 2 + 1] = (char)('a' + (hash[i] & 0x0F));
        }
        return new string(id);
    }

    /// <summary>计算文件 SHA256（hex 小写）</summary>
    private static string ComputeFileSha256(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    // ==================== 元数据持久化 ====================

    private class ExtensionMeta
    {
        public string? Sha256 { get; set; }
        public long? Size { get; set; }
        public string? ETag { get; set; }
        public DateTime? LastCheckUtc { get; set; }
    }

    private static ExtensionMeta LoadMeta()
    {
        try
        {
            if (File.Exists(MetaPath))
                return JsonSerializer.Deserialize<ExtensionMeta>(File.ReadAllText(MetaPath)) ?? new ExtensionMeta();
        }
        catch { }
        return new ExtensionMeta();
    }

    private static void SaveMeta(ExtensionMeta meta)
    {
        try
        {
            Directory.CreateDirectory(BaseDir);
            File.WriteAllText(MetaPath, JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn($"[BrowserExtension] save meta failed: {ex.Message}");
        }
    }
}
