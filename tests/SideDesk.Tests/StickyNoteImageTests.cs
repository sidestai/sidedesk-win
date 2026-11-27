using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// StickyNoteImageService 回归测试（#216）：粘贴/拖入图片的落盘、同源引用、去重与删除回收。
/// 用唯一 noteId 落盘到真实 %LocalAppData%/SideDesk/note-images 并在末尾清理，不污染用户数据。
/// </summary>
public class StickyNoteImageTests
{
    // 1x1 透明 PNG（合法 PNG 字节，足以验证落盘/哈希/引用/回收链路）
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    [Fact]
    public void SaveImage_落盘并返回同源Markdown引用_同内容去重_删除回收孤儿()
    {
        var noteId = Guid.NewGuid().ToString("N");
        var dir = Path.Combine(NoteImageService.GetImagesRoot(NoteImageKind.StickyNote), noteId);
        try
        {
            var md = NoteImageService.SaveImage(NoteImageKind.StickyNote, noteId, Png);

            // 返回同虚拟主机（sd-mdview.local）的引用——预览页据此喂图，CSP img-src 'self' 已放行
            Assert.StartsWith($"![](https://sd-mdview.local/note-images/{noteId}/", md);
            Assert.EndsWith(".png)", md);

            // 文件确实落盘到 <noteId>/<hash>.png
            var fileName = md.Substring(md.LastIndexOf('/') + 1).TrimEnd(')');
            var file = Path.Combine(dir, fileName);
            Assert.True(File.Exists(file), "图片文件应落盘到 note-images/<noteId>/");

            // 同内容去重：再次保存返回相同引用且目录内仍只有一个文件
            var md2 = NoteImageService.SaveImage(NoteImageKind.StickyNote, noteId, Png);
            Assert.Equal(md, md2);
            Assert.Single(Directory.GetFiles(dir));
        }
        finally
        {
            // 删除回收（孤儿清理）
            NoteImageService.DeleteNoteImages(NoteImageKind.StickyNote, noteId);
            Assert.False(Directory.Exists(dir), "便签删除后应回收全部图片目录");
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("..")]
    [InlineData("../other")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("C:\\temp")]
    public void SaveImage_非法noteId拒绝落盘(string noteId)
    {
        Assert.Throws<ArgumentException>(() => NoteImageService.SaveImage(NoteImageKind.StickyNote, noteId, Png));
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("../other")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("C:\\temp")]
    public void DeleteNoteImages_非法noteId安全拒绝(string noteId)
    {
        var ex = Record.Exception(() => NoteImageService.DeleteNoteImages(NoteImageKind.StickyNote, noteId));
        Assert.Null(ex);
    }

    [Fact]
    public void EncodeClipboardPng_未使用Alpha通道按不透明编码()
    {
        var pixels = new byte[] { 10, 20, 30, 0, 40, 50, 60, 0 };
        var source = BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgra32, null, pixels, 8);
        source.Freeze();

        var decoded = DecodePng(NoteImageService.EncodeClipboardPng(source));
        var actual = new byte[8];
        decoded.CopyPixels(actual, 8, 0);

        Assert.Equal(new byte[] { 10, 20, 30, 255, 40, 50, 60, 255 }, actual);
    }

    [Fact]
    public void RestoreUnusedAlpha_修复旧截图但保留真实透明通道()
    {
        var hiddenRgb = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32,
            null, new byte[] { 10, 20, 30, 0 }, 4);
        hiddenRgb.Freeze();
        var restored = NoteImageService.RestoreUnusedAlpha(hiddenRgb);
        var restoredPixels = new byte[4];
        restored.CopyPixels(restoredPixels, 4, 0);
        Assert.Equal(new byte[] { 10, 20, 30, 255 }, restoredPixels);

        var realAlpha = BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgra32,
            null, new byte[] { 10, 20, 30, 0, 40, 50, 60, 128 }, 8);
        realAlpha.Freeze();
        Assert.Same(realAlpha, NoteImageService.RestoreUnusedAlpha(realAlpha));
    }

    private static BitmapSource DecodePng(byte[] png)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.StreamSource = new MemoryStream(png);
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    [Fact]
    public void DeleteNoteImages_无目录时不抛异常()
    {
        // 不存在的 noteId 调用应安全无操作（便签可能从未粘贴过图片）
        var ex = Record.Exception(() => NoteImageService.DeleteNoteImages(NoteImageKind.StickyNote, Guid.NewGuid().ToString("N")));
        Assert.Null(ex);
    }
}
