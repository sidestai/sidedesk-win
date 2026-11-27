using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using SideDesk.Services;

namespace SideDesk.Controls;

public partial class RichNoteEditor
{
    private const double ImageMaxWidth = 300;

    private void PickAndInsertImage()
    {
        try
        {
            var dlg = new OpenFileDialog
            {
                Title = Framework.Lang.T("common.image"),
                Filter = "Images|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp",
                CheckFileExists = true,
            };
            if (dlg.ShowDialog() != true) return;
            var png = NoteImageService.LoadImageFileToPng(NoteImageKind.StickyNote, dlg.FileName);
            if (png != null) InsertImageFromBytes(png);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("StickyMarkdown", $"便签插入图片失败: {ex.Message}");
        }
    }

    private void OnPasting(object? sender, DataObjectPastingEventArgs e)
    {
        var data = e.DataObject;
        if (data?.GetDataPresent(DataFormats.Bitmap) == true)
        {
            e.CancelCommand();
            try
            {
                // 优先读真实剪贴板位图（截图工具多走此路径），回退到事件携带的 IDataObject
                var bytes = Clipboard.GetImage() is { } src ? NoteImageService.EncodeClipboardPng(src)
                            : NoteImageService.ReadBitmapData(NoteImageKind.StickyNote, data);
                if (bytes != null) InsertImageFromBytes(bytes);
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Warn("StickyMarkdown", $"便签粘贴图片失败: {ex.Message}");
            }
            return;
        }
        // 文本：降级为纯文本粘贴（挡掉外部颜色 / 字体 / 字号；粗斜体请用 Ctrl+B/I 施加）
        if (data?.GetDataPresent(DataFormats.UnicodeText) == true &&
            data.GetData(DataFormats.UnicodeText) is string text && !string.IsNullOrEmpty(text))
        {
            e.DataObject = new DataObject(DataFormats.UnicodeText, text);
            e.FormatToApply = DataFormats.UnicodeText;
        }
    }

    private void OnPreviewDragOver(object? sender, DragEventArgs e)
    {
        if (HasDroppableImage(e.Data)) { e.Effects = DragDropEffects.Copy; e.Handled = true; }
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        try
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
                    foreach (var f in files)
                    {
                        if (!IsImageFile(f)) continue;
                        var png = NoteImageService.LoadImageFileToPng(NoteImageKind.StickyNote, f);
                        if (png != null) InsertImageFromBytes(png);
                    }
            }
            else if (e.Data.GetDataPresent(DataFormats.Bitmap))
            {
                var png = NoteImageService.ReadBitmapData(NoteImageKind.StickyNote, e.Data);
                if (png != null) InsertImageFromBytes(png);
            }
            e.Handled = true;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("StickyMarkdown", $"便签拖入图片失败: {ex.Message}");
        }
    }

    /// <summary>把 PNG 字节落盘到本便签目录，并在光标处插入承载该图的 Image 容器（Tag 存 canonical url 供回写）。</summary>
    private void InsertImageFromBytes(byte[] pngBytes)
    {
        if (string.IsNullOrEmpty(_noteId))
        {
            Framework.RuntimeLog.Warn("StickyMarkdown", "便签尚无 Id，无法保存图片");
            return;
        }
        var md = NoteImageService.SaveImage(NoteImageKind.StickyNote, _noteId, pngBytes);
        var url = ExtractUrl(md);
        InsertAtCaret(BuildImage(url, pngBytes));
        TextChanged?.Invoke(this, EventArgs.Empty);
    }

    private void InsertAtCaret(InlineUIContainer container)
    {
        var sel = _rtb.Selection;
        var pos = sel.IsEmpty ? _rtb.CaretPosition : sel.Start;
        if (!sel.IsEmpty) sel.Text = string.Empty;
        pos = pos.GetInsertionPosition(LogicalDirection.Forward);
        var child = container.Child;
        container.Child = null;
        new InlineUIContainer(child, pos) { Tag = container.Tag };
        var after = pos.GetPositionAtOffset(1, LogicalDirection.Forward);
        if (after != null) _rtb.CaretPosition = after;
        _rtb.Focus();
    }

    private InlineUIContainer BuildImage(string url, byte[]? pngBytes)
    {
        var img = new Image
        {
            Tag = url,
            MaxWidth = ImageMaxWidth,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 2, 0, 2),
        };
        if (pngBytes is { Length: > 0 })
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.StreamSource = new MemoryStream(pngBytes);
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                img.Source = bmp;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Warn("StickyMarkdown", $"便签图片解码失败（保留引用）: {ex.Message}");
                return MarkdownFlowRenderer.CreateImageFallback(url, null, _rtb.Foreground);
            }
        }
        return new InlineUIContainer(img) { BaselineAlignment = BaselineAlignment.Bottom };
    }

    private static string ExtractUrl(string md)
    {
        int a = md.IndexOf('('), b = md.LastIndexOf(')');
        return a >= 0 && b > a ? md.Substring(a + 1, b - a - 1) : string.Empty;
    }

    private static bool HasDroppableImage(IDataObject data)
    {
        if (data.GetDataPresent(DataFormats.Bitmap)) return true;
        if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files)
            foreach (var f in files)
                if (IsImageFile(f)) return true;
        return false;
    }

    private static bool IsImageFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp";
    }
}
