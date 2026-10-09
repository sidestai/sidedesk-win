using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SideDesk.Models;
using SideDesk.Services;
using SideDesk.UI.Yaml;

namespace SideDesk.Controls
{
    /// <summary>
    /// 记事编辑面板 - 右侧浮出式窗口（与 StickyNotePanel 同构，独立类型）
    /// </summary>
    public partial class DeskNotePanel
    {
        private Window? _dialog;
        private TextBox? _contentBox;
        private DeskNote? _currentNote;
        private string? _originalContent;
        private Action? _onSaved;
        private Action<DeskNote>? _onCommitNew;
        private bool _isNewNote = false;

        // Markdown 预览：与编辑框同格叠放，默认显示预览、双击正文切回编辑
        private MarkdownPreviewControl? _previewHost;
        private Button? _modeButton = null;
        private Button? _maxButton = null;
        private bool _noteMaximized;
        private Rect _noteRestoreBounds;   // 最大化前的窗口位置尺寸（还原用）
        private Button? _saveButton = null;
        private Emoji.Wpf.TextBlock? _timeText = null;
        private bool _previewVisible = false;
        private bool _previewFailed = false;
        private bool _previewPreparing = false;
        private bool _disposed = false;

        // 样式键不是外观 token（tokens.v1.json 不覆盖样式），按 NativeModePanel.FileAreaCard 的既有口径：
        // 键放 const 常量，骨架里不出现资源键字面量实参（check-theme-coupling 只认字面量调用）。
        private const string GhostButtonStyleKey = "GhostButtonStyle";
        private const string PrimaryButtonStyleKey = "PrimaryButtonStyle";
        private const string StandardButtonStyleKey = "StandardButtonStyle";

        [ComImport, Guid("56FDF342-FD6D-11d0-958A-006097C9A090"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ITaskbarList
        {
            void HrInit();
            void AddTab(IntPtr hwnd);
            void DeleteTab(IntPtr hwnd);
            void ActivateTab(IntPtr hwnd);
            void SetActiveAlt(IntPtr hwnd);
        }

        public bool IsOpen => _dialog != null && _dialog.IsLoaded;

        /// <summary>
        /// 打开指定记事的编辑面板
        /// </summary>
        public void Show(Window owner, double left, double top, double width, double height,
            DeskNote note, Action? onSaved = null, Action<DeskNote>? onCommitNew = null)
        {
            if (_dialog != null && _dialog.IsVisible && _currentNote?.Id == note.Id)
            {
                _dialog.Activate();
                return;
            }

            var existing = _dialog;

            if (existing != null)
            {
                SaveIfChanged();
                _previewHost?.Clear();
            }

            _onSaved = onSaved;
            _onCommitNew = onCommitNew;
            _isNewNote = onCommitNew != null;
            _disposed = false;
            _previewFailed = false;
            _currentNote = note;
            _originalContent = note.Content;

            if (existing != null)
            {
                existing.Owner = owner;
                existing.Left = left;
                existing.Top = top;
                existing.Height = height;
                if (_timeText != null) _timeText.Text = note.CreatedAt.ToString("MM-dd HH:mm");
                if (_contentBox != null && _contentBox.Text != note.Content) _contentBox.Text = note.Content;
                _contentBox?.ScrollToHome();
            }
            var dialog = existing ?? EnsureWindow(owner, left, top, height);

            var willPreview = !_isNewNote && !string.IsNullOrWhiteSpace(note.Content);
            if (willPreview)
            {
                if (_contentBox != null) _contentBox.Visibility = Visibility.Collapsed;
                if (_saveButton != null) _saveButton.Visibility = Visibility.Collapsed;
            }
            else if (_contentBox != null)
            {
                _contentBox.Visibility = Visibility.Visible;
            }

            dialog.Show();
            if (existing != null) dialog.Activate();

            if (willPreview) ShowPreview();
            else SwitchToEdit();
        }

        private Window EnsureWindow(Window owner, double left, double top, double height)
        {
            var dialog = _dialog = new Window
            {
                Title = Framework.Lang.T("common.notes"),
                Width = 420,
                Height = height,
                Left = left,
                Top = top,
                WindowStartupLocation = WindowStartupLocation.Manual,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                Owner = owner,
                ShowInTaskbar = false,
                ShowActivated = false
            };
            dialog.Loaded += (s, e) => HideFromTaskbar(dialog);
            dialog.SetBinding(Window.BackgroundProperty,
                new System.Windows.Data.Binding("Background") { Source = owner });

            dialog.Closing += (s, e) => SaveIfChanged();
            dialog.Closed += (s, e) => DisposePreview();

            dialog.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    if (_previewVisible) SwitchToEdit();
                    else SaveAndClose();
                    e.Handled = true;
                }
                else if (e.Key == Key.S &&
                    (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
                {
                    ExplicitSave();
                    e.Handled = true;
                }
                else if (e.Key == Key.Enter &&
                    (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
                {
                    ExplicitSave();
                    ShowPreview();
                    e.Handled = true;
                }
            };

            BuildUI(dialog);
            return dialog;
        }

        /// <summary>最大化/还原（#461）：铺满 Owner 所在屏的工作区（WinForms Screen.FromPoint 带物理↔DIP 换算，
        /// 与 MainWindow 弹窗钳制同范式），再次点击恢复原位。工作区已排除任务栏与已登记 AppBar。</summary>
        private void ToggleMaximize(Window dialog)
        {
            if (_noteMaximized)
            {
                dialog.Left = _noteRestoreBounds.Left;
                dialog.Top = _noteRestoreBounds.Top;
                dialog.Width = _noteRestoreBounds.Width;
                dialog.Height = _noteRestoreBounds.Height;
                _noteMaximized = false;
                if (_maxButton != null)
                {
                    _maxButton.Content = UiIcons.Create("maximize", 13, "text.main");
                    _maxButton.ToolTip = Framework.Lang.T("notes.maximize");
                }
                return;
            }

            _noteRestoreBounds = new Rect(dialog.Left, dialog.Top, dialog.Width, dialog.Height);
            var wa = ScreenWorkAreaOf(dialog);
            dialog.Left = wa.Left;
            dialog.Top = wa.Top;
            dialog.Width = wa.Width;
            dialog.Height = wa.Height;
            _noteMaximized = true;
            if (_maxButton != null)
            {
                _maxButton.Content = UiIcons.Create("restore", 13, "text.main");
                _maxButton.ToolTip = Framework.Lang.T("notes.restore");
            }
        }

        /// <summary>取 window 中心点所在屏的工作区（WPF 逻辑坐标；WinForms 物理像素 ↔ DIP 换算）。</summary>
        private static Rect ScreenWorkAreaOf(Window window)
        {
            double cx = window.Left + window.Width / 2;
            double cy = window.Top + window.Height / 2;
            var source = PresentationSource.FromVisual(window);
            double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            var wa = System.Windows.Forms.Screen.FromPoint(
                new System.Drawing.Point((int)(cx * scaleX), (int)(cy * scaleY))).WorkingArea;
            return new Rect(wa.Left / scaleX, wa.Top / scaleY, wa.Width / scaleX, wa.Height / scaleY);
        }

        private void BuildUI(Window dialog)
        {
            var outerBorder = new Border
            {
                CornerRadius = Services.ThemeTokens.Radius(10),
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    // 阴影色不显式设：WPF 默认即黑（与 Styles.xaml 的投影同色），写死会新增主题耦合
                    Direction = 0,
                    ShadowDepth = 0,
                    BlurRadius = 20,
                    Opacity = 0.5
                },
                Margin = new Thickness(10)
            };
            UiTokens.SetBrush(outerBorder, Border.BackgroundProperty, "bg.input");

            var mainGrid = new Grid();
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            outerBorder.Child = mainGrid;

            // 标题栏
            var titleBar = new DockPanel();
            titleBar.LastChildFill = false;
            UiTokens.SetBrush(titleBar, Panel.BackgroundProperty, "bg.panel");
            titleBar.Margin = new Thickness(0);
            Grid.SetRow(titleBar, 0);

            var timeText = new Emoji.Wpf.TextBlock
            {
                Text = _currentNote?.CreatedAt.ToString("MM-dd HH:mm") ?? "",
                FontSize = UiTokens.Font("small", 11),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0)
            };
            UiTokens.SetBrush(timeText, TextBlock.ForegroundProperty, "text.muted");
            _timeText = timeText;
            DockPanel.SetDock(_timeText, Dock.Left);
            titleBar.Children.Add(_timeText);

            var titleLabel = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("common.notes"),
                FontSize = UiTokens.Font("bodyPlus", 14),
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 8, 0, 8)
            };
            UiTokens.SetBrush(titleLabel, TextBlock.ForegroundProperty, "text.main");
            DockPanel.SetDock(titleLabel, Dock.Left);
            titleBar.Children.Add(titleLabel);

            var closeButton = new Button
            {
                Content = "✕",
                Width = 32,
                Height = 32,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                FontSize = UiTokens.Font("largePlus", 16),
                Cursor = Cursors.Hand,
                Padding = new Thickness(0)
            };
            UiTokens.SetBrush(closeButton, Control.ForegroundProperty, "text.main");
            var closeTemplate = new ControlTemplate(typeof(Button));
            var borderFactory = new FrameworkElementFactory(typeof(Border));
            borderFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            borderFactory.SetValue(Border.CornerRadiusProperty, Services.ThemeTokens.Radius(6));
            var presenterFactory = new FrameworkElementFactory(typeof(ContentPresenter));
            presenterFactory.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenterFactory.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            borderFactory.AppendChild(presenterFactory);
            closeTemplate.VisualTree = borderFactory;
            closeButton.Style = null;
            closeButton.Template = closeTemplate;
            closeButton.Click += (s, e) => SaveAndClose();

            closeButton.MouseEnter += (s, e) =>
            {
                closeButton.Background = new SolidColorBrush(Color.FromArgb(255, 255, 50, 50));
            };
            closeButton.MouseLeave += (s, e) =>
            {
                closeButton.Background = Brushes.Transparent;
            };

            DockPanel.SetDock(closeButton, Dock.Right);
            titleBar.Children.Add(closeButton);

            // 最大化/还原（#461）：铺满所在屏工作区，便于编辑长文本；图标走 UiIcons（红线 10）
            _maxButton = new Button
            {
                Content = UiIcons.Create("maximize", 13, "text.main"),
                Width = 32,
                Height = 32,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Padding = new Thickness(0),
                ToolTip = Framework.Lang.T("notes.maximize")
            };
            _maxButton.Style = null;
            _maxButton.Template = closeTemplate;   // 与 ✕ 同模板（圆角 + 透明底）
            _maxButton.Click += (s, e) => ToggleMaximize(dialog);
            DockPanel.SetDock(_maxButton, Dock.Right);
            titleBar.Children.Add(_maxButton);

            _modeButton = new Button
            {
                Content = Framework.Lang.T("sticky.switchToEdit"),
                Height = 24,
                Padding = new Thickness(10, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0),
                Style = Application.Current?.TryFindResource(GhostButtonStyleKey) as Style,
                Cursor = Cursors.Hand,
                Visibility = Visibility.Collapsed,
                ToolTip = Framework.Lang.T("sticky.switchToEdit")
            };
            _modeButton.Click += (s, e) =>
            {
                if (_previewVisible) SwitchToEdit();
                else ShowPreview();
            };
            DockPanel.SetDock(_modeButton, Dock.Right);
            titleBar.Children.Add(_modeButton);

            titleBar.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount == 2) return;
                dialog.DragMove();
            };

            mainGrid.Children.Add(titleBar);

            // 内容区域
            var contentPanel = new Grid();
            contentPanel.Margin = new Thickness(12);
            Grid.SetRow(contentPanel, 1);

            var contentBox = BuildEditorBox();
            contentBox.TextChanged += (s, e) =>
            {
                if (_isNewNote && _currentNote != null && !string.IsNullOrWhiteSpace(contentBox.Text))
                {
                    _currentNote.Content = contentBox.Text;
                    CommitNewNote();
                    _originalContent = contentBox.Text;
                    _onSaved?.Invoke();
                }
            };
            _previewHost = new MarkdownPreviewControl();
            UiTokens.SetBrush(_previewHost, Border.BackgroundProperty, "bg.input");
            _previewHost.DoubleClicked += SwitchToEdit;
            _previewHost.LinkClicked += OpenExternalLink;
            _previewHost.Failed += OnPreviewFailed;

            var contentStack = new Grid();
            contentStack.Children.Add(contentBox);
            contentStack.Children.Add(_previewHost);
            Grid.SetRow(contentStack, 0);
            contentPanel.Children.Add(contentStack);

            // 底部按钮栏
            var footerPanel = new DockPanel
            {
                Margin = new Thickness(0, 8, 0, 0),
                LastChildFill = false
            };

            var saveBtn = new Button
            {
                Content = Framework.Lang.T("common.save"),
                Margin = new Thickness(0, 0, 8, 0),
                Style = Application.Current?.TryFindResource(PrimaryButtonStyleKey) as Style,
                Visibility = Visibility.Collapsed
            };
            _saveButton = saveBtn;
            saveBtn.Click += (s, e) =>
            {
                ExplicitSave();
            };
            DockPanel.SetDock(saveBtn, Dock.Left);
            footerPanel.Children.Add(saveBtn);

            var copyBtn = new Button
            {
                Content = Framework.Lang.T("sticky.copyAllText"),
                Style = Application.Current?.TryFindResource(StandardButtonStyleKey) as Style
            };
            copyBtn.Click += (s, e) =>
            {
                try { Clipboard.SetText(contentBox.Text); }
                catch { }
            };
            DockPanel.SetDock(copyBtn, Dock.Left);
            footerPanel.Children.Add(copyBtn);

            contentPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            contentPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(footerPanel, 1);
            contentPanel.Children.Add(footerPanel);

            UpdateModeButton();

            mainGrid.Children.Add(contentPanel);
            dialog.Content = outerBorder;
        }

        private async void ShowPreview()
        {
            if (_previewHost is not { } host || _contentBox is not { } box || _previewFailed || _disposed || _previewPreparing) return;

            SaveIfChanged();
            UpdateModeButton();

            _previewPreparing = true;
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var ok = await host.EnsureReadyAsync();
                if (_disposed) return;
                if (!ok)
                {
                    SwitchToEdit();
                    return;
                }
                Framework.RuntimeLog.Debug("DeskNoteMarkdown", $"预览就绪耗时 {sw.ElapsedMilliseconds}ms");

                _previewVisible = true;
                box.Visibility = Visibility.Collapsed;
                host.Render(box.Text);
                var painted = await host.WaitFirstRenderAsync(2000);
                if (_disposed) return;
                if (!painted) Framework.RuntimeLog.Debug("DeskNoteMarkdown", "首帧渲染回报超时，直接显形");
                host.MakeInteractive();
                UpdateModeButton();
            }
            finally
            {
                _previewPreparing = false;
            }
        }

        private void SwitchToEdit()
        {
            if (_disposed) return;
            _previewVisible = false;
            _previewHost?.Clear();
            if (_previewHost != null) _previewHost.Visibility = Visibility.Collapsed;
            if (_contentBox != null)
            {
                _contentBox.Visibility = Visibility.Visible;
                _contentBox.Focus();
            }
            UpdateModeButton();
        }

        private void UpdateModeButton()
        {
            if (_saveButton != null) _saveButton.Visibility = _previewVisible ? Visibility.Collapsed : Visibility.Visible;
            if (_modeButton == null) return;
            if (_previewFailed) { _modeButton.Visibility = Visibility.Collapsed; return; }
            _modeButton.Visibility = Visibility.Visible;
            var key = _previewVisible ? "sticky.switchToEdit" : "sticky.switchToPreview";
            _modeButton.Content = Framework.Lang.T(key);
            _modeButton.ToolTip = Framework.Lang.T(key);
        }

        private void OnPreviewFailed(string message)
        {
            _previewFailed = true;
            _previewVisible = false;
            if (_previewHost != null) _previewHost.Visibility = Visibility.Collapsed;
            if (_contentBox != null)
            {
                _contentBox.Visibility = Visibility.Visible;
                _contentBox.Focus();
            }
            UpdateModeButton();
        }

        private static void OpenExternalLink(string url)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(url)) return;
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[DeskNote] 打开外链失败: {ex.Message}");
            }
        }

        private void DisposePreview()
        {
            _disposed = true;
            var host = _previewHost;
            _previewHost = null;
            try { host?.Dispose(); } catch { }
        }

        private void SaveIfChanged()
        {
            if (_currentNote == null || _contentBox == null) return;
            string newContent = _contentBox.Text;

            if (_isNewNote)
            {
                if (!string.IsNullOrWhiteSpace(newContent))
                {
                    _currentNote.Content = newContent;
                    CommitNewNote();
                    _originalContent = newContent;
                    _onSaved?.Invoke();
                }
                else
                {
                    _isNewNote = false;
                    _onCommitNew = null;
                }
                return;
            }

            if (newContent == _originalContent) return;

            _currentNote.Content = newContent;
            Composition.AppContainer.Resolve<DeskNoteService>().Update(_currentNote);
            _originalContent = newContent;

            _onSaved?.Invoke();
        }

        private void ExplicitSave()
        {
            if (_currentNote == null || _contentBox == null) return;

            if (_isNewNote)
            {
                _currentNote.Content = _contentBox.Text;
                CommitNewNote();
                _originalContent = _contentBox.Text;
                _onSaved?.Invoke();
                return;
            }

            SaveIfChanged();
        }

        private void CommitNewNote()
        {
            _isNewNote = false;
            var handler = _onCommitNew;
            _onCommitNew = null;
            if (_currentNote is { } note) handler?.Invoke(note);
        }

        private void SaveAndClose()
        {
            SaveIfChanged();
            if (_saveButton != null) _saveButton.Visibility = Visibility.Collapsed;
            _previewHost?.Clear();
            _previewVisible = false;
            try { _dialog?.Hide(); } catch { }
            _currentNote = null;
        }

        public void SyncPosition(double left, double top, double width, double height)
        {
            if (_dialog is { IsLoaded: true } dialog)
            {
                dialog.Left = left;
                dialog.Top = top;
                dialog.Height = height;
            }
        }

        public void Activate()
        {
            if (_dialog is { IsLoaded: true } dialog)
                dialog.Activate();
        }

        public void Close()
        {
            SaveAndClose();
        }

        private void HideFromTaskbar(Window window)
        {
            try
            {
                var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;
                Type? clsid = Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11d0-958A-006097C9A090"));
                if (clsid == null) return;
                if ((ITaskbarList?)Activator.CreateInstance(clsid) is not { } taskbarList) return;
                taskbarList.HrInit();
                taskbarList.DeleteTab(hwnd);
                Marshal.ReleaseComObject(taskbarList);
            }
            catch { }
        }
    }
}
