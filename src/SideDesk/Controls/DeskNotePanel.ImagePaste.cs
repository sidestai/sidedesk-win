using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SideDesk.Services;
using SideDesk.UI.Yaml;

namespace SideDesk.Controls
{
    // 记事粘贴 / 拖入图片：从 DeskNotePanel 主文件拆出的 partial
    public partial class DeskNotePanel
    {
        /// <summary>构建记事编辑框：含三连击选段与图片粘贴 / 拖入接线。返回所建编辑框（非空）。</summary>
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
                FontSize = UiTokens.Font("bodyPlus", 14),
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            UiTokens.SetBrush(box, Control.ForegroundProperty, "text.main");
            UiTokens.SetBrush(box, TextBoxBase.CaretBrushProperty, "text.main");
            _contentBox = box;
            Framework.TripleClickSelect.Enable(box);
            WireImagePasteHandlers();
            return box;
        }

        /// <summary>编辑框构建后调用：挂粘贴 / 拖入图片处理。</summary>
        private void WireImagePasteHandlers()
        {
            if (_contentBox == null) return;
            _contentBox.AllowDrop = true;
            System.Windows.DataObject.AddPastingHandler(_contentBox, OnPasting);
            _contentBox.PreviewDragOver += OnPreviewDragOver;
            _contentBox.Drop += OnDrop;
        }

        private void OnPasting(object? sender, System.Windows.DataObjectPastingEventArgs e)
        {
            if (_currentNote == null || e.DataObject?.GetDataPresent(DataFormats.Bitmap) != true) return;
            try
            {
                var bytes = Clipboard.GetImage() is { } src ? NoteImageService.EncodePng(src)
                            : NoteImageService.ReadBitmapData(NoteImageKind.DeskNote, e.DataObject);
                if (bytes == null) { e.CancelCommand(); return; }
                var md = NoteImageService.SaveImage(NoteImageKind.DeskNote, _currentNote.Id, bytes);
                e.DataObject = new System.Windows.DataObject(DataFormats.UnicodeText, md);
                e.FormatToApply = DataFormats.UnicodeText;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Warn("DeskNoteMarkdown", $"记事粘贴图片失败: {ex.Message}");
                e.CancelCommand();
                ThemedMessageBox.Show(_dialog, Framework.Lang.T("sticky.pasteImageFailed"), Framework.Lang.T("common.error"));
            }
        }

        private void OnPreviewDragOver(object? sender, DragEventArgs e)
        {
            if (HasDroppableImage(e.Data)) { e.Effects = DragDropEffects.Copy; e.Handled = true; }
        }

        private void OnDrop(object? sender, DragEventArgs e)
        {
            if (_currentNote == null || _contentBox == null) return;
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
                            var png = NoteImageService.LoadImageFileToPng(NoteImageKind.DeskNote, f);
                            if (png != null) refs.Add(NoteImageService.SaveImage(NoteImageKind.DeskNote, _currentNote.Id, png));
                        }
                }
                else if (e.Data.GetDataPresent(DataFormats.Bitmap))
                {
                    var png = NoteImageService.ReadBitmapData(NoteImageKind.DeskNote, e.Data);
                    if (png != null) refs.Add(NoteImageService.SaveImage(NoteImageKind.DeskNote, _currentNote.Id, png));
                }

                if (refs.Count > 0)
                {
                    var insert = string.Join("\n", refs) + "\n";
                    int caret = _contentBox.CaretIndex;
                    _contentBox.Text = _contentBox.Text.Insert(caret, insert);
                    _contentBox.CaretIndex = caret + insert.Length;
                    _contentBox.Focus();
                    SaveIfChanged();
                }
                e.Handled = true;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Warn("DeskNoteMarkdown", $"记事拖入图片失败: {ex.Message}");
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
