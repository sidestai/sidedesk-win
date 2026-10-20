using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SideDesk.Controls;
using SideDesk.Models;

namespace SideDesk.UI.Yaml.Nodes;

/// <summary>
/// 文件区项图标的取图逻辑（从 <see cref="FileAreaBoardNode"/> 抽出，避免该巨类继续膨胀 —— ADR-0011 只减不增）。
/// 优先用随包位图 <c>resources/ui/icons/{name}.ico</c>（file / folder / folder-cloud / image / media / text），
/// 文件按扩展名归类到 image/media/text；位图缺失或解码失败时回退 <see cref="UiIcons"/> 的矢量图形（红线 10）。
/// </summary>
internal static class FileAreaIcons
{
    private static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".svg", ".ico" };
    private static readonly HashSet<string> MediaExts = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".avi", ".mkv", ".mov", ".wmv", ".flv", ".webm", ".mp3", ".wav", ".flac", ".aac", ".ogg", ".wma", ".m4a" };
    private static readonly HashSet<string> TextExts = new(StringComparer.OrdinalIgnoreCase)
        { ".txt", ".md", ".log", ".ini", ".cfg", ".json", ".xml", ".csv", ".yml", ".yaml" };

    /// <summary>文件项 → 位图图标语义名：目录看云标记，文件按扩展名归类，未命中归 file。</summary>
    public static string Name(FileAreaItem f)
    {
        if (f.IsFolder) return f.IsCloudFile ? "folder-cloud" : "folder";
        var ext = Path.GetExtension(string.IsNullOrWhiteSpace(f.Name) ? f.Path : f.Name);
        if (ImageExts.Contains(ext)) return "image";
        if (MediaExts.Contains(ext)) return "media";
        if (TextExts.Contains(ext)) return "text";
        return "file";
    }

    /// <summary>文件项图标元素：随包 .ico 位图优先，缺图回退矢量 folder/file；可带右间距（列表/弹出行用）。</summary>
    public static FrameworkElement Element(FileAreaItem f, double size, double rightMargin = 0)
    {
        FrameworkElement el = (FrameworkElement?)UiIcons.TryCreateImage(Name(f), size)
            ?? Vec(f.IsFolder ? "folder" : "file", size);
        el.Margin = new Thickness(0, 0, rightMargin, 0);
        return el;
    }

    /// <summary>云文件/云目录图标：云目录用 folder-cloud 位图（自带云语义，不叠加云标）；
    /// 云文件用类型图标 + 右下角云标记。</summary>
    public static Grid Cloud(FileAreaItem f, double size)
    {
        var grid = new Grid
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var baseIcon = Element(f, size);
        baseIcon.HorizontalAlignment = HorizontalAlignment.Center;
        baseIcon.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(baseIcon);
        if (!f.IsFolder)
        {
            var mark = Vec("cloud", Math.Max(8, size * 0.45));
            mark.HorizontalAlignment = HorizontalAlignment.Right;
            mark.VerticalAlignment = VerticalAlignment.Bottom;
            grid.Children.Add(mark);
        }
        return grid;
    }

    private static System.Windows.Shapes.Path Vec(string name, double size) => UiIcons.Create(name, size);
}
