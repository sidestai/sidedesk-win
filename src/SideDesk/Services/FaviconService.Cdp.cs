using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace SideDesk.Services;

/// <summary>
/// FaviconService 的 CDP 栅格化 partial：仅 SVG 图标站点的兜底链路（issue #50）。
/// 主文件抓取流程对 .svg 候选只收集不消费（WPF 无法解码 SVG）；栅格候选全灭后
/// 交由 CdpSvgRasterizer 经真实浏览器栅格化为 PNG，沿用 #49 的接缝风格便于单测注入。
/// </summary>
public static partial class FaviconService
{
    /// <summary>SVG 栅格化接缝（单测注入假栅格化器）；默认经 CDP 真实浏览器栅格化。</summary>
    internal static Func<string, Task<byte[]?>> CdpSvgRasterOverride { get; set; } =
        url => CdpSvgRasterizer.TryRasterizeAsync(url);

    /// <summary>
    /// SVG 候选兜底：CDP 模式下逐个栅格化为 PNG 并落盘入索引；全部失败返回 null
    /// （保持空占位，与栅格候选失败同语义，不写坏缓存）。
    /// </summary>
    private static async Task<string?> TrySvgRasterFallbackAsync(string key, List<string> svgCandidates)
    {
        if (svgCandidates.Count == 0 || !IsCdpModeAllowed()) return null;
        foreach (var svg in svgCandidates)
        {
            var png = await CdpSvgRasterOverride(svg).ConfigureAwait(false);
            if (png == null)
            {
                Framework.RuntimeLog.Debug("Favicon", $"svg 栅格化兜底失败 {svg}");
                continue;
            }
            Directory.CreateDirectory(CacheDir);
            string localPath = Path.Combine(CacheDir, SafeFileName(key) + ".png");
            await File.WriteAllBytesAsync(localPath, png).ConfigureAwait(false);
            lock (_index)
            {
                _index[key] = localPath;
                SaveIndex();
            }
            Framework.RuntimeLog.Debug("Favicon", $"svg 栅格化兜底成功 {svg} → {localPath} ({png.Length}B)");
            return localPath;
        }
        return null;
    }

    /// <summary>响应体按 UTF-8 解码为文本（图标链接是 ASCII，编码不完美也不影响解析）。</summary>
    private static string DecodeText(byte[] bytes)
    {
        try { return System.Text.Encoding.UTF8.GetString(bytes); }
        catch { return ""; }
    }
}
