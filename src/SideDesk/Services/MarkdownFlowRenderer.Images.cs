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
    internal const string ImageReferenceTagPrefix = "image-ref:";

    private static void AppendImage(LinkInline link, InlineCollection target, RenderContext ctx)
    {
        var url = link.Url ?? "";
        var alt = link.FirstChild is LiteralInline lit ? lit.Content.ToString() : "";

        if (IsNoteImageUrl(url))
        {
            string? localPath = null;
            try { localPath = ResolveNoteImagePath(url); }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Warn("StickyMarkdown", $"便签图片路径解析失败: {url} ({ex.Message})");
            }
            var src = localPath != null ? LoadBitmap(localPath) : null;
            if (src == null)
            {
                if (localPath == null)
                    Framework.RuntimeLog.Warn("StickyMarkdown", $"便签图片文件不可用: {url}");
                target.Add(CreateImageFallback(url, alt, ctx.MutedBrush));
                return;
            }

            var img = new Image
            {
                Source = src,
                Tag = url,
                Stretch = Stretch.Uniform,
                MaxWidth = Math.Max(120, ctx.FontSize * 28),
                Margin = new Thickness(0, 2, 0, 2),
            };
            target.Add(new InlineUIContainer(img) { BaselineAlignment = BaselineAlignment.Bottom });
            return;
        }

        if (url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            var img = new Image
            {
                Tag = url,
                Stretch = Stretch.Uniform,
                MaxWidth = Math.Max(120, ctx.FontSize * 28),
                Margin = new Thickness(0, 2, 0, 2),
            };
            _ = LoadExternalImageAsync(url, img);
            target.Add(new InlineUIContainer(img) { BaselineAlignment = BaselineAlignment.Bottom });
        }
        else
        {
            target.Add(CreateImageFallback(url, alt, ctx.MutedBrush));
        }
    }

    private static bool IsNoteImageUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        string.Equals(uri.Host, "sd-mdview.local", StringComparison.OrdinalIgnoreCase);

    internal static InlineUIContainer CreateImageFallback(string url, string? alt, Brush? foreground = null)
    {
        var text = new TextBlock
        {
            Text = Framework.Lang.T("market.imageLoadFailed"),
            ToolTip = string.IsNullOrEmpty(alt) ? url : $"{alt}\n{url}",
            TextWrapping = TextWrapping.Wrap,
        };
        if (foreground != null) text.Foreground = foreground;
        else text.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMuted");
        return new InlineUIContainer(text)
        {
            Tag = ImageReferenceTagPrefix + url,
            BaselineAlignment = BaselineAlignment.Bottom,
        };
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

    private static BitmapSource? LoadBitmap(string path)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            return NoteImageService.RestoreUnusedAlpha(bmp);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("StickyMarkdown", $"便签图片解码失败: {path} ({ex.Message})");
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
