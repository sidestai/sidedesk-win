using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SideDesk.Services;

namespace SideDesk.Controls
{
    // #216 便签粘贴 / 拖入图片：从 StickyNotePanel 主文件拆出的 partial，避免主类继续膨胀（ADR-0011 只减不增）
    public partial class StickyNotePanel
    {
        /// <summary>构建便签编辑框（从主文件拆出，避免 StickyNotePanel 主类继续膨胀）：含三连击选段与 #216 图片粘贴 / 拖入接线。返回所建编辑框（非空）。</summary>
        private TextBox BuildEditorBox()
        {
            var box = new TextBox
            {
                Text = _currentNote?.Content ?? "",
                AcceptsReturn = true,
                AcceptsTab = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(12),
                FontSize = Framework.AppSettings.Instance.FS(14),
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                VerticalAlignment = VerticalAlignment.Stretch
            }.Res(Control.ForegroundProperty, "BrushTextMain").Res(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "BrushTextMain");
            _contentBox = box;
            // 三连击选中整行（对齐浏览器 textarea 的选段习惯）
            Framework.TripleClickSelect.Enable(box);
            // #216 粘贴 / 拖入图片：挂到编辑框，插入同虚拟主机的 Markdown 引用
            WireImagePasteHandlers();
            return box;
        }

        /// <summary>编辑框构建后调用：挂粘贴 / 拖入图片处理，插入落在本便签目录、同源虚拟主机的 Markdown 引用。</summary>
        private void WireImagePasteHandlers()
        {
            if (_contentBox == null) return;
            _contentBox.AllowDrop = true;
            System.Windows.DataObject.AddPastingHandler(_contentBox, OnPasting);
            _contentBox.PreviewDragOver += OnPreviewDragOver;
            _contentBox.Drop += OnDrop;
        }

        /// <summary>粘贴含位图的剪贴板内容时，拦下默认文本粘贴，改为插入便签图片的 Markdown 引用（落在当前便签目录）。</summary>
        private void OnPasting(object? sender, System.Windows.DataObjectPastingEventArgs e)
        {
            if (_currentNote == null || e.DataObject?.GetDataPresent(DataFormats.Bitmap) != true) return;
            if (string.IsNullOrWhiteSpace(_currentNote.Id))
            {
                Framework.RuntimeLog.Warn("StickyMarkdown", "便签尚无 Id，无法保存图片");
                e.CancelCommand();
                return;
            }
            try
            {
                // 优先读真实剪贴板位图（截图工具多走此路径），回退到事件携带的 IDataObject
                var bytes = Clipboard.GetImage() is { } src ? NoteImageService.EncodeClipboardPng(src)
                            : NoteImageService.ReadBitmapData(NoteImageKind.StickyNote, e.DataObject);
                if (bytes == null) { e.CancelCommand(); return; }
                var md = NoteImageService.SaveImage(NoteImageKind.StickyNote, _currentNote.Id, bytes);
                // 用纯文本 DataObject 替换，让默认粘贴命令在光标处插入引用（含选区替换），无需手动处理光标
                e.DataObject = new System.Windows.DataObject(DataFormats.UnicodeText, md);
                e.FormatToApply = DataFormats.UnicodeText;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Warn("StickyMarkdown", $"便签粘贴图片失败: {ex.Message}");
                e.CancelCommand();
                ThemedMessageBox.Show(_dialog, Framework.Lang.T("sticky.pasteImageFailed"), Framework.Lang.T("common.error"));
            }
        }

        /// <summary>拖拽经过时，若携带图片则允许放置（Copy）。</summary>
        private void OnPreviewDragOver(object? sender, DragEventArgs e)
        {
            if (HasDroppableImage(e.Data)) { e.Effects = DragDropEffects.Copy; e.Handled = true; }
        }

        /// <summary>拖入图片文件 / 位图：解码归一为 PNG 落盘，在光标处插入 Markdown 引用并立即保存。</summary>
        private void OnDrop(object? sender, DragEventArgs e)
        {
            if (_currentNote == null || _contentBox == null) return;
            if (string.IsNullOrWhiteSpace(_currentNote.Id))
            {
                Framework.RuntimeLog.Warn("StickyMarkdown", "便签尚无 Id，无法保存图片");
                e.Handled = true;
                return;
            }
            try
            {
                var refs = new System.Collections.Generic.List<string>();
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                    if (files != null)
                        foreach (var f in files)
                        {
                            if (!IsImageFile(f)) continue;
                            var png = NoteImageService.LoadImageFileToPng(NoteImageKind.StickyNote, f);
                            if (png != null) refs.Add(NoteImageService.SaveImage(NoteImageKind.StickyNote, _currentNote.Id, png));
                        }
                }
                else if (e.Data.GetDataPresent(DataFormats.Bitmap))
                {
                    var png = NoteImageService.ReadBitmapData(NoteImageKind.StickyNote, e.Data);
                    if (png != null) refs.Add(NoteImageService.SaveImage(NoteImageKind.StickyNote, _currentNote.Id, png));
                }

                if (refs.Count > 0)
                {
                    var insert = string.Join("\n", refs) + "\n";
                    int caret = _contentBox.CaretIndex;
                    _contentBox.Text = _contentBox.Text.Insert(caret, insert);
                    _contentBox.CaretIndex = caret + insert.Length;
                    _contentBox.Focus();
                    SaveIfChanged();   // 立即落库，避免关闭前引用丢失
                }
                e.Handled = true;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Warn("StickyMarkdown", $"便签拖入图片失败: {ex.Message}");
                ThemedMessageBox.Show(_dialog, Framework.Lang.T("sticky.pasteImageFailed"), Framework.Lang.T("common.error"));
            }
        }

        private static bool HasDroppableImage(IDataObject data)
        {
            if (data.GetDataPresent(DataFormats.Bitmap)) return true;
            if (data.GetDataPresent(DataFormats.FileDrop))
            {
                var files = data.GetData(DataFormats.FileDrop) as string[];
                if (files != null)
                    foreach (var f in files)
                        if (IsImageFile(f)) return true;
            }
            return false;
        }

        private static bool IsImageFile(string path)
        {
            var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            return ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp";
        }
    }
}
