using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using SideDesk.Framework;
using SideDesk.Services.Plugins;

namespace SideDesk.Services;

/// <summary>
/// 诊断包导出（issue #5）：把「日志 + 版本 + 环境 + 插件清单」打成 zip，供用户报障时一键附上。
/// <para>
/// 纯只读：不改任何设置、不删日志（日志滚动归 RuntimeLog，启动清理归 App），本服务**没有任何网络出口**
/// ——诊断包只落在用户本机、由用户自己决定发给谁。
/// </para>
/// <para>
/// 包内 <c>environment.txt</c> 与 <c>plugins.json</c> 用**英文键名 + 原值**（便于排障方机器解析，
/// 同 <c>dotnet --info</c> 的口径）；面向用户的说明文案走 <see cref="Lang"/>，不在本文件硬编码。
/// </para>
/// </summary>
public static class DiagnosticsService
{
    /// <summary>zip 内日志子目录名</summary>
    private const string LogsEntryPrefix = "logs/";

    /// <summary>输出目录接缝（单测隔离；null = 桌面）</summary>
    internal static string? OutputDirOverride { get; set; }

    /// <summary>日志目录：与 RuntimeLog 同源（app.log / crash*.log / keyboard.log / http.log 等都在此）</summary>
    public static string LogDirectory => Path.GetDirectoryName(RuntimeLog.FilePath) ?? "";

    /// <summary>
    /// 插件清单提供者接缝（单测注入假数据）。默认解析真实插件加载器——单测若直连
    /// <c>Composition.AppContainer.Resolve<PluginLoaderService>()</c> 会构造全局单例并订阅静态事件，跨用例互相污染（同 ADR-0003 的接缝思路）。
    /// </summary>
    internal static Func<string> PluginsJsonProvider { get; set; } = BuildPluginsJsonCore;

    /// <summary>应用版本：优先 InformationalVersion（含 commit 后缀），缺失回落 AssemblyName.Version</summary>
    public static string AppVersion => _version.Value;

    private static readonly Lazy<string> _version = new(() =>
    {
        try
        {
            var asm = typeof(DiagnosticsService).Assembly;
            var info = asm.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                          .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
                          .FirstOrDefault()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info)) return info!;
            return asm.GetName().Version?.ToString() ?? "0.0.0";
        }
        catch { return "unknown"; }
    });

    /// <summary>默认导出目录（桌面；无桌面时回落临时目录）</summary>
    public static string DefaultOutputDirectory
    {
        get
        {
            if (!string.IsNullOrEmpty(OutputDirOverride)) return OutputDirOverride!;
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (!string.IsNullOrEmpty(desktop)) return desktop;
            return Path.GetTempPath();
        }
    }

    /// <summary>
    /// 生成诊断包并返回 zip 落盘路径。写入失败时抛出（调用方负责提示用户），
    /// 但**中途失败不留半截 zip**——先写 <c>.tmp</c>，成功后改名。
    /// </summary>
    public static string CreateBundle(string? outputDir = null)
    {
        var dir = string.IsNullOrWhiteSpace(outputDir) ? DefaultOutputDirectory : outputDir!;
        Directory.CreateDirectory(dir);
        string zipPath = Path.Combine(dir, $"sidedesk-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        string tmpPath = zipPath + ".tmp";

        try
        {
            var skipped = new List<string>();
            using (var zip = ZipFile.Open(tmpPath, ZipArchiveMode.Create))
            {
                AddText(zip, "version.txt", AppVersion + Environment.NewLine);
                AddText(zip, "environment.txt", BuildEnvironmentText());
                AddText(zip, "plugins.json", PluginsJsonProvider());
                AddLogFiles(zip, skipped);
                AddText(zip, "manifest.txt", BuildManifest(skipped));
            }
            if (File.Exists(zipPath)) File.Delete(zipPath);
            File.Move(tmpPath, zipPath);
            RuntimeLog.Info("Diagnostics", $"诊断包已导出：{zipPath}（{new FileInfo(zipPath).Length}B）");
            return zipPath;
        }
        catch (Exception ex)
        {
            RuntimeLog.Error("Diagnostics", ex);
            TryDelete(tmpPath);
            throw;
        }
    }

    /// <summary>环境快照：英文键名便于机器解析；值取自系统 API（不含账号/密钥等凭据）</summary>
    private static string BuildEnvironmentText()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"generated_at={DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"app_version={AppVersion}");
        sb.AppendLine($"api_region_base={Constants.URLs.HomePageBaseUrl}");
        sb.AppendLine($"runtime_mode={RuntimeMode.Name}");
        sb.AppendLine($"os={Environment.OSVersion.VersionString}");
        sb.AppendLine($"os_64bit={Environment.Is64BitOperatingSystem}");
        sb.AppendLine($"process_64bit={Environment.Is64BitProcess}");
        sb.AppendLine($"dotnet={Environment.Version}");
        sb.AppendLine($"culture={System.Globalization.CultureInfo.CurrentCulture.Name}");
        sb.AppendLine($"ui_language={Lang.Current}");
        sb.AppendLine($"log_level={RuntimeLog.MinLevel}");
        try { sb.AppendLine($"theme={AppSettings.Instance.CurrentTheme}"); } catch { }
        sb.AppendLine($"log_directory={LogDirectory}");
        return sb.ToString();
    }

    /// <summary>插件清单（默认实现；含加载失败项的兜底说明）</summary>
    private static string BuildPluginsJsonCore()
    {
        try
        {
            var loader = Composition.AppContainer.Resolve<PluginLoaderService>();
            var items = loader.Plugins.Select(p => new
            {
                id = p.Config?.Id,
                name = p.Config?.Name,
                version = p.Config?.Version,
                mode = p.Config?.Mode,
                author = p.Config?.Author,
                enabled = p.Config?.Enabled ?? false,
                permissions = p.Config?.Permissions,
                directory = p.PluginDirectory,
            }).ToList();
            return JsonConvert.SerializeObject(new
            {
                directory = loader.PluginsDirectory,
                count = items.Count,
                plugins = items,
            }, Formatting.Indented);
        }
        catch (Exception ex)
        {
            return JsonConvert.SerializeObject(new { error = $"{ex.GetType().Name}: {ex.Message}" }, Formatting.Indented);
        }
    }

    /// <summary>包内容说明：含被跳过的文件（不静默——用户据此判断包是否完整）</summary>
    private static string BuildManifest(List<string> skipped)
    {
        var sb = new StringBuilder();
        sb.AppendLine(Lang.T("settings.diagnosticsBundleManifest"));
        if (skipped.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(Lang.T("settings.diagnosticsBundleSkipped"));
            foreach (var s in skipped) sb.AppendLine("  " + s);
        }
        return sb.ToString();
    }

    /// <summary>把日志目录下所有 *.log（含 .1.log / .old.log 滚动产物）收进包；单个文件失败不影响其余</summary>
    private static void AddLogFiles(ZipArchive zip, List<string> skipped)
    {
        var dir = LogDirectory;
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
        foreach (var file in Directory.GetFiles(dir, "*.log"))
        {
            try
            {
                zip.CreateEntryFromFile(file, LogsEntryPrefix + Path.GetFileName(file), CompressionLevel.Optimal);
            }
            catch (Exception ex)
            {
                // 日志被占用/超长等：记名跳过，不中断导出
                skipped.Add($"{Path.GetFileName(file)} ({ex.GetType().Name})");
                RuntimeLog.Warn("Diagnostics", $"诊断包跳过日志文件 {file}：{ex.GetType().Name}");
            }
        }
    }

    private static void AddText(ZipArchive zip, string entryName, string content)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    /// <summary>用系统文件管理器打开日志目录（目录不存在就先建，避免点了没反应）</summary>
    public static void OpenLogDirectory()
    {
        var dir = LogDirectory;
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
    }
}
