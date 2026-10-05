using System;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media.Imaging;

namespace SideDesk.Services;

/// <summary>
/// 便签图片存取（#216）：粘贴 / 拖入的图片落盘到
/// <c>%LocalAppData%\SideDesk\note-images\&lt;noteId&gt;\&lt;hash&gt;.png</c>，
/// 正文插入同虚拟主机（sd-mdview.local）的 Markdown 引用，由 <see cref="Controls.MarkdownPreviewHost"/>
/// 经 <c>WebResourceRequested</c> 喂图。CSP <c>img-src 'self'</c> 已放行同主机，无需放宽
/// （安全契约见 docs/markdown-preview.md）。便签删除时回收该便签的全部图片，避免孤儿文件。
/// </summary>
public static class StickyNoteImageService
{
    /// <summary>便签图片根目录（与 MarkdownPreviewHost.NoteImagesRoot 同义；统一在此取，避免两处硬编码漂移）</summary>
    internal static string NoteImagesRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDesk", "note-images");

    /// <summary>
    /// 保存已归一为 PNG 的字节到 <c>&lt;noteId&gt;/&lt;sha256 前 16 位&gt;.png</c>；同内容去重复用同一文件；
    /// 返回可插入正文、走同虚拟主机的 Markdown 引用。
    /// </summary>
    public static string SaveImage(string noteId, byte[] pngBytes)
    {
        using var sha = SHA256.Create();
        var hash = BitConverter.ToString(sha.ComputeHash(pngBytes)).Replace("-", "").ToLowerInvariant();
        var name = hash.Substring(0, 16) + ".png";
        var dir = Path.Combine(NoteImagesRoot, noteId);
        if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, name);
        if (!File.Exists(file)) File.WriteAllBytes(file, pngBytes);
        return $"![](https://sd-mdview.local/note-images/{noteId}/{name})";
    }

    /// <summary>把任意格式图片文件解码并归一为 PNG 字节（便签图统一 .png，浏览器按 PNG 解码）。失败返回 null。</summary>
    public static byte[]? LoadImageFileToPng(string path)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.CacheOption = BitmapCacheOption.OnLoad;   // 立即加载，方法返回后即可释放文件句柄
            bmp.EndInit();
            return EncodePng(bmp);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("StickyMarkdown", $"便签图片解码失败: {ex.Message}");
            return null;
        }
    }

    /// <summary>从剪贴板 / 拖拽的 IDataObject 取位图并归一为 PNG 字节。失败返回 null。</summary>
    public static byte[]? ReadBitmapData(IDataObject data)
    {
        try
        {
            if (data.GetData(DataFormats.Bitmap) is BitmapSource src) return EncodePng(src);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("StickyMarkdown", $"便签位图读取失败: {ex.Message}");
        }
        return null;
    }

    /// <summary>BitmapSource → PNG 字节（WPF/WIC 原生支持 png/jpg/gif/bmp，webp 取决于系统编解码器）。</summary>
    public static byte[] EncodePng(BitmapSource src)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(src));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    /// <summary>便签删除时回收该便签的全部图片（孤儿清理）。</summary>
    public static void DeleteNoteImages(string noteId)
    {
        try
        {
            var dir = Path.Combine(NoteImagesRoot, noteId);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("StickyMarkdown", $"便签图片清理失败: {ex.Message}");
        }
    }
}
