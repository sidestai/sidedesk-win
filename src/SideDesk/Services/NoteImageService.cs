using System;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SideDesk.Services;

/// <summary>图片存取类型：便签（StickyNote）与记事（DeskNote）各自独立目录与 URL 前缀</summary>
public enum NoteImageKind
{
    /// <summary>便签（note-images / #216）</summary>
    StickyNote,
    /// <summary>记事（desk-note-images）</summary>
    DeskNote,
}

/// <summary>
/// 笔记图片存取（合并原 StickyNoteImageService / DeskNoteImageService 双胞胎）：
/// 粘贴 / 拖入的图片落盘到 <c>%LocalAppData%\SideDesk\{note-images|desk-note-images}\&lt;noteId&gt;\&lt;hash&gt;.png</c>，
/// 正文插入同虚拟主机（sd-mdview.local）的 Markdown 引用，由 <see cref="MarkdownFlowRenderer"/>
/// 反解为本地路径直接加载（安全契约见 docs/markdown-preview.md）。笔记删除时回收全部图片，避免孤儿文件。
/// </summary>
public static class NoteImageService
{
    /// <summary>取指定类型的图片根目录（与 MarkdownPreviewHost 虚拟主机映射同源）</summary>
    internal static string GetImagesRoot(NoteImageKind kind) =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SideDesk",
            kind == NoteImageKind.DeskNote ? "desk-note-images" : "note-images");

    /// <summary>URL 路径前缀（用于拼接 Markdown 同源引用）</summary>
    private static string UrlPrefix(NoteImageKind kind) =>
        kind == NoteImageKind.DeskNote ? "desk-note-images" : "note-images";

    /// <summary>日志分类</summary>
    private static string LogCategory(NoteImageKind kind) =>
        kind == NoteImageKind.DeskNote ? "DeskNoteMarkdown" : "StickyMarkdown";

    /// <summary>日志中显示的笔记类型标签</summary>
    private static string KindLabel(NoteImageKind kind) =>
        kind == NoteImageKind.DeskNote ? "记事" : "便签";

    /// <summary>
    /// 保存已归一为 PNG 的字节到 <c>&lt;noteId&gt;/&lt;sha256 前 16 位&gt;.png</c>；同内容去重复用同一文件；
    /// 返回可插入正文、走同虚拟主机的 Markdown 引用。
    /// </summary>
    public static string SaveImage(NoteImageKind kind, string noteId, byte[] pngBytes)
    {
        var dir = GetNoteDirectory(kind, noteId);
        using var sha = SHA256.Create();
        var hash = BitConverter.ToString(sha.ComputeHash(pngBytes)).Replace("-", "").ToLowerInvariant();
        var name = hash.Substring(0, 16) + ".png";
        if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, name);
        if (!File.Exists(file)) File.WriteAllBytes(file, pngBytes);
        return $"![](https://sd-mdview.local/{UrlPrefix(kind)}/{noteId}/{name})";
    }

    /// <summary>把任意格式图片文件解码并归一为 PNG 字节。失败返回 null。</summary>
    public static byte[]? LoadImageFileToPng(NoteImageKind kind, string path)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            return EncodePng(bmp);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn(LogCategory(kind), $"{KindLabel(kind)}图片解码失败: {ex.Message}");
            return null;
        }
    }

    /// <summary>从剪贴板 / 拖拽的 IDataObject 取位图并归一为 PNG 字节。失败返回 null。</summary>
    public static byte[]? ReadBitmapData(NoteImageKind kind, IDataObject data)
    {
        try
        {
            if (data.GetData(DataFormats.Bitmap) is BitmapSource src) return EncodeClipboardPng(src);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn(LogCategory(kind), $"{KindLabel(kind)}位图读取失败: {ex.Message}");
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

    /// <summary>剪贴板截图常把未使用的 Alpha 字节置 0；按不透明位图编码，避免内容被编码成全透明。</summary>
    public static byte[] EncodeClipboardPng(BitmapSource src)
    {
        var bgra = ToBgra32(src);
        int stride = checked(bgra.PixelWidth * 4);
        var pixels = new byte[checked(stride * bgra.PixelHeight)];
        bgra.CopyPixels(pixels, stride, 0);
        for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        var opaque = BitmapSource.Create(bgra.PixelWidth, bgra.PixelHeight,
            bgra.DpiX, bgra.DpiY, PixelFormats.Bgra32, null, pixels, stride);
        opaque.Freeze();
        return EncodePng(opaque);
    }

    /// <summary>修复旧版本已落盘的全透明截图：Alpha 全为 0 但 RGB 有内容，说明 Alpha 是未使用通道。</summary>
    internal static BitmapSource RestoreUnusedAlpha(BitmapSource src)
    {
        if (src.Format.BitsPerPixel < 32) return src;
        var bgra = ToBgra32(src);
        int stride = checked(bgra.PixelWidth * 4);
        var pixels = new byte[checked(stride * bgra.PixelHeight)];
        bgra.CopyPixels(pixels, stride, 0);
        bool hasHiddenRgb = false;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i + 3] != 0) return src;
            if (pixels[i] != 0 || pixels[i + 1] != 0 || pixels[i + 2] != 0) hasHiddenRgb = true;
        }
        if (!hasHiddenRgb) return src;
        for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        var restored = BitmapSource.Create(bgra.PixelWidth, bgra.PixelHeight,
            bgra.DpiX, bgra.DpiY, PixelFormats.Bgra32, null, pixels, stride);
        restored.Freeze();
        return restored;
    }

    private static BitmapSource ToBgra32(BitmapSource src) =>
        src.Format == PixelFormats.Bgra32
            ? src
            : new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);

    private static string GetNoteDirectory(NoteImageKind kind, string noteId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(noteId);
        if (noteId is "." or ".." || Path.IsPathRooted(noteId) ||
            noteId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("noteId 必须是单层安全目录名", nameof(noteId));

        var root = Path.GetFullPath(GetImagesRoot(kind));
        var dir = Path.GetFullPath(Path.Combine(root, noteId));
        if (!dir.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("noteId 不得越出图片根目录", nameof(noteId));
        return dir;
    }

    /// <summary>笔记删除时回收该笔记的全部图片（孤儿清理）。</summary>
    public static void DeleteNoteImages(NoteImageKind kind, string noteId)
    {
        try
        {
            var dir = GetNoteDirectory(kind, noteId);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn(LogCategory(kind), $"{KindLabel(kind)}图片清理失败: {ex.Message}");
        }
    }
}
