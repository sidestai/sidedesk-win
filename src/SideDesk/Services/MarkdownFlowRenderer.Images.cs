using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Markdig.Syntax.Inlines;

namespace SideDesk.Services;

/// <summary>
/// <see cref="MarkdownFlowRenderer"/> 的图片分片：本地图反解、外链异步加载与降级。
/// 拆 partial 仅为控制单文件体量（UI 解耦门禁：基线文件只减不增），与主分片同一静态类。
/// </summary>
public static partial class MarkdownFlowRenderer
{
    private static void AppendImage(LinkInline link, InlineCollection target, RenderContext ctx)
    {
        var url = link.Url ?? "";
        var alt = link.FirstChild is LiteralInline lit ? lit.Content.ToString() : "";

        // 本地便签图：sd-mdview.local → 反解物理路径
        var localPath = ResolveNoteImagePath(url);
        var img = new Image
        {
            Stretch = Stretch.Uniform,
            MaxWidth = Math.Max(120, ctx.FontSize * 28),
            Margin = new Thickness(0, 2, 0, 2),
        };
        if (localPath != null)
        {
            var src = LoadBitmap(localPath);
            if (src != null) img.Source = src;
            else img = null;
        }
        else if (url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            // 外链异步加载：失败降级 alt 文本
            img.Source = null;
            _ = LoadExternalImageAsync(url, img);
        }
        else
        {
            img = null;
        }

        if (img != null)
        {
            img.Tag = url;   // canonical markdown url，供 FlowDocumentMarkdownWriter 回写 ![](url)
            target.Add(new InlineUIContainer(img) { BaselineAlignment = BaselineAlignment.Bottom });
        }
        else if (!string.IsNullOrEmpty(alt)) target.Add(new Run(alt) { Foreground = ctx.MutedBrush });
    }

    /// <summary>sd-mdview.local/{note-images|desk-note-images}/… → 本地文件路径（不存在返回 null）。</summary>
    internal static string? ResolveNoteImagePath(string url)
    {
        if (string.IsNullOrEmpty(url)) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        if (!string.Equals(uri.Host, "sd-mdview.local", StringComparison.OrdinalIgnoreCase)) return null;

        var path = Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/');
        string kindPrefix;
        NoteImageKind kind;
        if (path.StartsWith("note-images/", StringComparison.OrdinalIgnoreCase))
        {
            kindPrefix = "note-images/";
            kind = NoteImageKind.StickyNote;
        }
        else if (path.StartsWith("desk-note-images/", StringComparison.OrdinalIgnoreCase))
        {
            kindPrefix = "desk-note-images/";
            kind = NoteImageKind.DeskNote;
        }
        else return null;

        var rel = path.Substring(kindPrefix.Length);
        var full = Path.GetFullPath(Path.Combine(NoteImageService.GetImagesRoot(kind), rel));
        var root = Path.GetFullPath(NoteImageService.GetImagesRoot(kind));
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return null;
        return File.Exists(full) ? full : null;
    }

    private static BitmapImage? LoadBitmap(string path)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            // 静默: 本地图解码失败降级 alt 文本（调用方已兜底），不值得日志噪音
            return null;
        }
    }

    private static async System.Threading.Tasks.Task LoadExternalImageAsync(string url, Image img)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(url, UriKind.Absolute);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            // 宿主已在关闭（Current 为 null）时放弃回填，图片随控件一起销毁
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher != null) await dispatcher.InvokeAsync(() => img.Source = bmp);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug("StickyMarkdown", $"外链图片加载失败: {ex.Message}");
        }
    }
}
