using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace SideDesk.Services.Plugins;

/// <summary>
/// 插件安装管线：从 zip 解包到部署加载的核心流程，附带 sha256 完整性校验与兼容性门禁。
/// 供 <see cref="PluginMarketBridge"/>（SPA 协议安装）与市场服务（原生市场页）共用。
/// </summary>
internal static class PluginInstallPipeline
{
    /// <summary>安装结果：Ok=false 时 ErrorKey 为 i18n 键，ErrorDetail 为可选附加信息（如异常消息）</summary>
    internal readonly record struct InstallResult(bool Ok, PluginConfig? Config, string ErrorKey, string? ErrorDetail = null);

    /// <summary>UI 线程调度器（由启动期注入）；null 时直接在当前线程执行。</summary>
    internal static Func<Action, Task>? UiDispatcher { get; set; }

    /// <summary>在 UI 线程执行动作（经 <see cref="UiDispatcher"/>，无注入时直接执行）</summary>
    internal static Task RunOnUiAsync(Action action)
    {
        if (UiDispatcher != null) return UiDispatcher(action);
        action();
        return Task.CompletedTask;
    }

    // ==================== 安全校验 ====================

    /// <summary>计算文件 SHA256（hex 小写）</summary>
    internal static string ComputeSha256(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>
    /// 校验 zip 文件 sha256。expectedHex 为空时跳过校验（兼容旧 SPA 路径，调用方应自行 Warn）；
    /// 不匹配返回 false。
    /// </summary>
    internal static bool VerifySha256(string zipPath, string? expectedHex)
    {
        if (string.IsNullOrWhiteSpace(expectedHex)) return true;
        var actual = ComputeSha256(zipPath);
        return actual.Equals(expectedHex.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 兼容性门禁：minHostVersion 不足返回 "market.hostVersionTooLow"；
    /// apiVersion 超出宿主支持范围返回 "market.apiVersionUnsupported"；通过返回 null。
    /// </summary>
    internal static string? CheckCompatibility(PluginConfig cfg, string? hostVersion)
    {
        if (!string.IsNullOrEmpty(cfg.MinHostVersion)
            && PluginVersion.Compare(hostVersion, cfg.MinHostVersion) < 0)
            return "market.hostVersionTooLow";

        // 宿主当前支持 apiVersion=1（与 PluginLoaderService 加载门禁一致）
        if (cfg.ApiVersion > 1)
            return "market.apiVersionUnsupported";

        return null;
    }

    // ==================== 核心安装流程 ====================

    /// <summary>
    /// 本地 zip 插件包通用安装流程：sha256 校验 → 兼容性门禁 → 安全解压到同卷暂存 →
    /// 定位并校验 plugin.json → 卸载同 ID 旧插件 → 移动到 plugins/&lt;插件ID&gt; → 热加载。
    /// 不删除源 zip（由调用方决定）。
    /// </summary>
    /// <param name="zipPath">zip 文件路径</param>
    /// <param name="expectedSha256">期望 sha256（hex）；null/空跳过校验</param>
    /// <param name="hostVersion">宿主版本；null 时取 <see cref="PluginHostInfo.HostVersion"/></param>
    internal static async Task<InstallResult> InstallFromZipAsync(
        string zipPath, string? expectedSha256 = null, string? hostVersion = null)
    {
        hostVersion ??= PluginHostInfo.HostVersion;

        // 1. sha256 完整性校验
        if (!VerifySha256(zipPath, expectedSha256))
            return new InstallResult(false, null, "market.integrityCheckFailed");

        var pluginsDir = Composition.AppContainer.Resolve<PluginLoaderService>().PluginsDirectory;
        // 解压到 plugins 目录内的暂存目录（同卷）：目标目录名取决于 zip 内 plugin.json，
        // 需先解压校验再 Move 到位；同卷 Move 不会跨卷失败，也不会把未校验内容暴露给插件扫描
        var stagingDir = Path.Combine(pluginsDir, $".staging_{Guid.NewGuid():N}");
        try
        {
            // 2. 安全解压到同卷暂存目录（拦截 zip slip 越界路径）
            SafeExtractZip(zipPath, stagingDir);

            // 3. 定位插件根目录（兼容带/不带根文件夹的 zip）
            var pluginRoot = FindPluginRoot(stagingDir);
            if (pluginRoot == null)
                return new InstallResult(false, null, "market.pluginPackageMissingManifest");

            var configPath = Path.Combine(pluginRoot, "plugin.json");
            var cfg = Newtonsoft.Json.JsonConvert.DeserializeObject<PluginConfig>(
                File.ReadAllText(configPath));
            if (cfg == null || string.IsNullOrEmpty(cfg.Id))
                return new InstallResult(false, null, "market.pluginManifestMissingId");

            // 4. 兼容性门禁（minHostVersion + apiVersion）
            var compatError = CheckCompatibility(cfg, hostVersion);
            if (compatError != null)
                return new InstallResult(false, cfg, compatError);

            // HTML 组件模式：强制校验 moduleHtml 文件存在，避免安装后加载失败
            if (string.Equals(cfg.Mode, "html", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrEmpty(cfg.ModuleHtml)
                    || !File.Exists(Path.Combine(pluginRoot, cfg.ModuleHtml)))
                    return new InstallResult(false, cfg, "market.pluginHtmlLoadFailed");
            }

            // 5. 目标目录：plugins/<插件ID>；已装同 ID 插件先卸载并清理旧目录
            var folderName = SanitizeDirName(cfg.Id);
            var targetDir = Path.Combine(pluginsDir, folderName);
            await RunOnUiAsync(() => Composition.AppContainer.Resolve<PluginLoaderService>().UnloadPlugin(cfg.Id));
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await Task.Delay(200);
            if (Directory.Exists(targetDir))
                Directory.Delete(targetDir, true);

            // 6. 同卷移动到最终目录并加载
            MoveDirectory(pluginRoot, targetDir);
            LoadedPlugin? loaded = null;
            await RunOnUiAsync(() => loaded = Composition.AppContainer.Resolve<PluginLoaderService>().LoadDevPlugin(targetDir));

            if (loaded != null)
                return new InstallResult(true, loaded.Config, "");
            return new InstallResult(false, cfg, "market.pluginInstalledLoadFailedRetry");
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn($"[PluginInstallPipeline] install failed: {ex.Message}");
            return new InstallResult(false, null, "market.pluginInstallFailed", ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, true); } catch { }
        }
    }

    /// <summary>流式下载 HTTP 文件到指定路径（可选 Authorization 头与进度回调）</summary>
    internal static async Task DownloadHttpAsync(
        string url, string destPath, string? authorization = null, IProgress<double>? progress = null)
    {
        using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, url);
        if (!string.IsNullOrEmpty(authorization))
            req.Headers.TryAddWithoutValidation("Authorization", authorization);
        using var resp = await HttpLog.SendAsync(http, req, logBody: false,
            completionOption: System.Net.Http.HttpCompletionOption.ResponseHeadersRead);
        if (!resp.IsSuccessStatusCode)
            throw new System.Net.Http.HttpRequestException($"HTTP {(int)resp.StatusCode}");

        var total = resp.Content.Headers.ContentLength ?? -1;
        await using var fs = File.Create(destPath);
        await using var stream = await resp.Content.ReadAsStreamAsync();
        var buffer = new byte[81920];
        long readTotal = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer)) > 0)
        {
            await fs.WriteAsync(buffer.AsMemory(0, read));
            readTotal += read;
            if (total > 0 && progress != null)
                progress.Report((double)readTotal / total);
        }
        progress?.Report(1.0);
    }

    // ==================== 解包与目录工具（从 PluginMarketBridge 迁出） ====================

    private const int MaxZipEntries = 5000;
    private const long MaxZipTotalBytes = 200L * 1024 * 1024; // 200MB

    /// <summary>安全解压 zip：拒绝越界条目（zip slip 防护），并限制条目数与累计字节（防 zip bomb）</summary>
    /// <summary>
    /// 窥探本地 zip 的清单（#438：导入前读权限用，不安装）。取 zip 内**最浅层**的 plugin.json
    /// （兼容带/不带根文件夹的包）；失败返回 null（调用方按「无权限声明」处理）。
    /// </summary>
    internal static PluginConfig? PeekManifest(string zipPath)
    {
        var text = PeekManifestText(zipPath, "plugin.json");
        if (text == null) return null;
        try { return Newtonsoft.Json.JsonConvert.DeserializeObject<PluginConfig>(text); }
        catch { return null; }   // 静默: 读取失败已在 PeekManifestText 记名，这里只表示「无清单」
    }

    /// <summary>
    /// 取 zip 内**最浅层**指定清单文件的文本（兼容带/不带根文件夹的包）；读不到返回 null。
    /// 插件与模块共用同一份「找最浅清单」判据——两处各写一份必然漂移。
    /// </summary>
    internal static string? PeekManifestText(string zipPath, string manifestFileName)
    {
        try
        {
            using var zip = System.IO.Compression.ZipFile.OpenRead(zipPath);
            System.IO.Compression.ZipArchiveEntry? best = null;
            int bestDepth = int.MaxValue;
            foreach (var e in zip.Entries)
            {
                var norm = e.FullName.Replace('\\', '/');
                if (!norm.EndsWith(manifestFileName, StringComparison.OrdinalIgnoreCase)) continue;
                int depth = norm.Split('/').Length - 1;
                if (depth < bestDepth) { bestDepth = depth; best = e; }
            }
            if (best == null) return null;
            using var stream = best.Open();
            using var reader = new System.IO.StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn($"[Install] 窥探 zip 清单失败({manifestFileName}): {ex.Message}");
            return null;
        }
    }

    /// <summary>窥探本地 zip 声明的权限集合（#438）；无法读取时返回空集。</summary>
    internal static System.Collections.Generic.List<string> PeekPermissions(string zipPath)
        => PeekManifest(zipPath)?.Permissions ?? new System.Collections.Generic.List<string>();

    internal static void SafeExtractZip(string zipPath, string destDir, string label = "插件包")
    {
        Directory.CreateDirectory(destDir);
        var destFull = Path.GetFullPath(destDir);
        using var zip = ZipFile.OpenRead(zipPath);

        if (zip.Entries.Count > MaxZipEntries)
            throw new IOException($"{label}条目数超限（>{MaxZipEntries}）");

        long totalBytes = 0;
        foreach (var entry in zip.Entries)
        {
            var destPath = Path.GetFullPath(Path.Combine(destDir, entry.FullName));
            if (!destPath.StartsWith(destFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && destPath != destFull)
                throw new IOException($"非法的{label}条目: {entry.FullName}");

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(destPath);
                continue;
            }

            // 累计字节上限：先按声明长度快速拦截，写入时同步累计实际字节兼容伪造长度
            totalBytes += entry.Length;
            if (totalBytes > MaxZipTotalBytes)
                throw new IOException($"{label}解压体积超限（>{MaxZipTotalBytes / 1024 / 1024}MB）");

            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
            using (var entryStream = entry.Open())
            using (var fileStream = File.Create(destPath))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = entryStream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    fileStream.Write(buffer, 0, read);
                    totalBytes += read; // 实际写入字节同步累计，兼容声明长度被伪造的恶意包
                    if (totalBytes > MaxZipTotalBytes)
                        throw new IOException($"{label}解压体积超限（>{MaxZipTotalBytes / 1024 / 1024}MB）");
                }
            }
        }
    }

    /// <summary>在解压目录中定位插件根（含 plugin.json 的目录），兼容单层根文件夹的 zip</summary>
    internal static string? FindPluginRoot(string dir)
    {
        if (File.Exists(Path.Combine(dir, "plugin.json"))) return dir;
        foreach (var sub in Directory.GetDirectories(dir))
        {
            if (File.Exists(Path.Combine(sub, "plugin.json"))) return sub;
        }
        return null;
    }

    /// <summary>移动目录：同卷直接 Move，跨卷（如 C: Temp → F: plugins）回退为复制+删除</summary>
    internal static void MoveDirectory(string sourceDir, string destDir)
    {
        try
        {
            Directory.Move(sourceDir, destDir);
        }
        catch (IOException)
        {
            CopyDirectory(sourceDir, destDir);
            Directory.Delete(sourceDir, true);
        }
    }

    private static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir))
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), true);
        foreach (var sub in Directory.GetDirectories(sourceDir))
            CopyDirectory(sub, Path.Combine(destDir, Path.GetFileName(sub)));
    }

    /// <summary>目录名清洗：仅保留字母数字、连字符与下划线</summary>
    internal static string SanitizeDirName(string name)
    {
        var chars = name.Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_').ToArray();
        var result = new string(chars);
        return string.IsNullOrEmpty(result) ? "plugin" : result;
    }
}
