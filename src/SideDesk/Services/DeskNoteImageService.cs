using System;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media.Imaging;

namespace SideDesk.Services;

/// <summary>
/// 记事图片存取：与 StickyNoteImageService 同构，图片落盘到独立目录
/// <c>%LocalAppData%\SideDesk\desk-note-images\&lt;noteId&gt;\&lt;hash&gt;.png</c>。
/// Markdown 预览复用同一虚拟主机（sd-mdview.local），路径走 /desk-note-images/。
/// </summary>
public static class DeskNoteImageService
{
    /// <summary>记事图片根目录</summary>
    internal static string NoteImagesRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDesk", "desk-note-images");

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
        return $"![](https://sd-mdview.local/desk-note-images/{noteId}/{name})";
    }

    /// <summary>把任意格式图片文件解码并归一为 PNG 字节。失败返回 null。</summary>
    public static byte[]? LoadImageFileToPng(string path)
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
            Framework.RuntimeLog.Warn("DeskNoteMarkdown", $"记事图片解码失败: {ex.Message}");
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
            Framework.RuntimeLog.Warn("DeskNoteMarkdown", $"记事位图读取失败: {ex.Message}");
        }
        return null;
    }

    /// <summary>BitmapSource → PNG 字节。</summary>
    public static byte[] EncodePng(BitmapSource src)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(src));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    /// <summary>记事删除时回收该记事的全部图片（孤儿清理）。</summary>
    public static void DeleteNoteImages(string noteId)
    {
        try
        {
            var dir = Path.Combine(NoteImagesRoot, noteId);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("DeskNoteMarkdown", $"记事图片清理失败: {ex.Message}");
        }
    }
}
