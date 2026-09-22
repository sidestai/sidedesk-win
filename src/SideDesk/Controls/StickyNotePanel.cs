using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SideDesk.Models;

namespace SideDesk.Controls
{
    /// <summary>
    /// 便签编辑面板 - 右侧浮出式窗口
    /// </summary>
    public class StickyNotePanel
    {
        private Window? _dialog;   // 以下控件引用由 EnsureWindow/BuildUI 构建，窗口关闭（DisposePreview/Hide）时释放回 null
        private TextBox? _contentBox;
        private StickyNote? _currentNote;
        private string? _originalContent;
        private Action? _onSaved;
        private Action<StickyNote>? _onCommitNew;  // 新便签提交回调：非 null 表示这是一条尚未入库的新便签
        private bool _isNewNote = false;                  // 是否为尚未提交入库的新便签

        // Markdown 预览（#87）：与编辑框同格叠放，默认显示预览、双击正文切回编辑
        private MarkdownPreviewHost? _previewHost;
        private Button? _modeButton = null;                // 标题栏「预览/编辑」切换（保证随时能切回去）
        private Button? _saveButton = null;                // 渲染态下隐藏（不在编辑态时"保存"无意义）
        private Emoji.Wpf.TextBlock? _timeText = null;     // 标题栏时间（复用窗口时按便签更新）
        private bool _previewVisible = false;             // 当前是否预览态
        private bool _previewFailed = false;              // 预览初始化失败过 → 不再尝试、隐藏切换按钮
        private bool _previewPreparing = false;           // 首次预览初始化进行中（防重复起，也防切换按钮被连点）
        private bool _disposed = false;                   // 本窗口已关闭（异步回调据此早退；新窗口在 Show 里复位）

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
        /// 打开指定便签的编辑面板
        /// </summary>
        /// <param name="onSaved">保存后的回调（用于刷新侧边栏列表）</param>
        public void Show(Window owner, double left, double top, double width, double height,
            StickyNote note, Action? onSaved = null, Action<StickyNote>? onCommitNew = null)
        {
            // 同一条便签且已经显示 → 只激活
            if (_dialog != null && _dialog.IsVisible && _currentNote?.Id == note.Id)
            {
                _dialog.Activate();
                return;
            }

            // **窗口与预览宿主复用**（2026-09-22 性能整改）：关便签只是 Hide，窗口与其中的 WebView2 留着，
            // 于是"建控件 + 拉浏览器渲染进程 + 导航 + 页面就绪"这一串（实测 ~1s）整个应用只付一次，
            // 之后每次打开接近瞬时。原来每次打开都重建窗口 → 每次都重付这 1 秒
            var existing = _dialog;   // 非 null = 复用已有窗口（含其中的 WebView2 热态）

            if (existing != null)
            {
                SaveIfChanged();      // 上一条的改动先落库（含"空的新便签丢弃"语义）
                _previewHost?.Clear(); // 清掉上一条的渲染内容，避免切换瞬间露出旧内容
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
                // 复用：只换内容与几何（布局/控件树不动，预览宿主保持热态）
                existing.Owner = owner;              // 调用方可能不同（侧栏 ↔ 设置窗「我的数据」）
                existing.Left = left;
                existing.Top = top;
                existing.Height = height;
                if (_timeText != null) _timeText.Text = note.CreatedAt.ToString("MM-dd HH:mm");
                if (_contentBox != null && _contentBox.Text != note.Content) _contentBox.Text = note.Content;
                _contentBox?.ScrollToHome();
            }
            var dialog = existing ?? EnsureWindow(owner, left, top, height);

            // 打开时的初始态（#87 用户定稿）：有内容 → 直接渲染；新便签/空便签 → 编辑态。
            // 新便签必须落在编辑态：切到预览会让 SaveIfChanged 把 _isNewNote 复位并丢掉 _onCommitNew，
            // 这条新便签就再也入不了库（空内容也没什么可渲染的）
            var willPreview = !_isNewNote && !string.IsNullOrWhiteSpace(note.Content);
            if (willPreview)
            {
                // **首帧就不要露源码**（用户反馈"打开便签内容会闪烁"）：编辑框从一开始就隐藏，
                // 内容区先是面板底色，渲染完再一次性显形；失败路径才回落到编辑框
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
            else SwitchToEdit();   // 复用窗口时可能停在上一轮的预览态：走 SwitchToEdit 才能把宿主收起并接管焦点
        }

        /// <summary>建窗口 + 订阅事件 + 建 UI（正式打开与预热共用；复用路径不会走到这里），返回新建的窗口。</summary>
        private Window EnsureWindow(Window owner, double left, double top, double height)
        {
            var dialog = _dialog = new Window
            {
                Title = Framework.Lang.T("common.stickyNotes"),
                Width = 420,
                Height = height,
                Left = left,  // left 已经是 sidebar 右侧边缘的 X 坐标，直接使用
                Top = top,
                WindowStartupLocation = WindowStartupLocation.Manual,
                ResizeMode = ResizeMode.NoResize,  // 改为不可调整大小
                WindowStyle = WindowStyle.None,     // 移除标题栏
                AllowsTransparency = true,          // 允许透明
                Background = Brushes.Transparent,   // 透明背景
                Owner = owner,
                ShowInTaskbar = false,              // 不显示在任务栏
                ShowActivated = false               // 不抢焦点（预热时尤其重要）
            };
            dialog.Loaded += (s, e) => HideFromTaskbar(dialog);
            dialog.SetBinding(Window.BackgroundProperty,
                new System.Windows.Data.Binding("Background") { Source = owner });

            dialog.Closing += (s, e) => SaveIfChanged();
            // 真关闭（应用退出）时才释放；Hide 路径保留宿主以复用
            dialog.Closed += (s, e) => DisposePreview();

            dialog.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    // ESC 两段语义（#87）：预览态 → 编辑态 → 关闭（关闭=Hide，宿主留着复用）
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
                    // Ctrl+Enter：保存 + 回预览（与 Ctrl+S 的"保存但留在原地"互补）
                    ExplicitSave();
                    ShowPreview();
                    e.Handled = true;
                }
            };

            BuildUI(dialog);
            return dialog;
        }

        /// <summary>
        /// 场景预热（Tier 1，见 <see cref="Services.UiWarmup"/>）：把预览宿主的初始化成本
        /// （实测 629-1046ms，主要是拉浏览器渲染进程）提前到"用户刚看到便签列表"的时刻。
        ///
        /// 做法：在**离屏位置**造一次窗口并初始化宿主，完成后隐藏并回中性态；正式打开便签时
        /// 走复用路径，直接是热的。离屏是必须的——合成宿主需要真实布局与可见窗口才能初始化。
        ///
        /// 幂等：已建过窗口（开过便签或已预热）直接返回。失败不抛：预热失败只是回到"首次使用时再付成本"。
        /// </summary>
        public async Task WarmupAsync(Window owner)
        {
            if (_dialog != null || owner == null) return;   // 已有窗口 → 本身就是热的
            try
            {
                // 临时便签只用于把 UI 建起来（不入库：内容为空且 SaveIfChanged 会因内容未变而早退）
                _currentNote = new StickyNote { Content = "" };
                _originalContent = "";
                _isNewNote = false;
                _onSaved = null;
                _onCommitNew = null;
                _disposed = false;
                _previewFailed = false;

                var dialog = EnsureWindow(owner, -32000, -32000, 600);    // 深离屏：不闪烁、不抢焦点
                dialog.Show();
                var ok = _previewHost != null && await _previewHost.EnsureReadyAsync();
                Framework.RuntimeLog.Debug("StickyMarkdown", ok ? "便签预览预热完成" : "便签预览预热失败（首次打开时将重付成本）");
            }
            finally
            {
                // 回中性态（隐藏前先复位，避免缓存到"有保存按钮/有内容"的位图——见 SaveAndClose 注释）
                _currentNote = null;
                _previewVisible = false;
                _previewHost?.Clear();
                if (_saveButton != null) _saveButton.Visibility = Visibility.Collapsed;
                try { _dialog?.Hide(); } catch { }
            }
        }

        private void BuildUI(Window dialog)
        {

            // 创建带圆角和阴影的外层容器
            var outerBorder = new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = (Brush)Application.Current.FindResource("BrushInputBG"), // 深灰色背景
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Colors.Black,
                    Direction = 0,
                    ShadowDepth = 0,
                    BlurRadius = 20,
                    Opacity = 0.5
                },
                Margin = new Thickness(10) // 为阴影留出空间
            };

            var mainGrid = new Grid();
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 标题栏
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 内容区

            outerBorder.Child = mainGrid;

            // === 标题栏区域 ===
            var titleBar = new DockPanel();
            titleBar.LastChildFill = false; // 关闭填充：让关闭按钮的 Dock.Right 生效，停靠到右上角
            titleBar.Background = (Brush)Application.Current.FindResource("BrushBG");
            titleBar.Margin = new Thickness(0);
            Grid.SetRow(titleBar, 0);

            // 先添加时间信息（左侧）——提为字段：复用窗口换便签时要更新它
            _timeText = new Emoji.Wpf.TextBlock
            {
                Text = _currentNote?.CreatedAt.ToString("MM-dd HH:mm") ?? "",
                FontSize = Framework.AppSettings.Instance.FS(11),
                Foreground = (Brush)Application.Current.FindResource("BrushTextMuted"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0)
            };
            DockPanel.SetDock(_timeText, Dock.Left);
            titleBar.Children.Add(_timeText);

            // 标题文本（中间，自动填充）
            var titleLabel = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("common.stickyNotes"),
                Foreground = (Brush)Application.Current.FindResource("BrushTextMain"),
                FontSize = Framework.AppSettings.Instance.FS(14),
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 8, 0, 8)
            };
            DockPanel.SetDock(titleLabel, Dock.Left);
            titleBar.Children.Add(titleLabel);

            // ✅ 最后添加关闭按钮（右侧停靠）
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
                Foreground = (Brush)Application.Current.FindResource("BrushTextMain"),
                FontSize = Framework.AppSettings.Instance.FS(16),
                Cursor = Cursors.Hand,
                Padding = new Thickness(0)
            };
            // 自定义模板：去掉默认按钮外观，但保证 Content(✕) 正常渲染，
            // 并让 Background 绑定生效以支持悬停变色（Template=null 会导致按钮完全不显示）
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

            // 鼠标悬停效果
            closeButton.MouseEnter += (s, e) => 
            {
                closeButton.Background = new SolidColorBrush(Color.FromArgb(255, 255, 50, 50));
            };
            closeButton.MouseLeave += (s, e) => 
            {
                closeButton.Background = Brushes.Transparent;
            };

            DockPanel.SetDock(closeButton, Dock.Right); // ✅ 关键：停靠到右侧
            titleBar.Children.Add(closeButton);

            // 「编辑源码 / 渲染预览」切换（#87）：唯一一条纯鼠标可达的回预览路径（另两条是 Ctrl+Enter、ESC）
            _modeButton = new Button
            {
                Content = Framework.Lang.T("sticky.switchToEdit"),
                Height = 24,
                Padding = new Thickness(10, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0),
                Style = (Style)Application.Current.FindResource("GhostButtonStyle"),
                Cursor = Cursors.Hand,
                Visibility = Visibility.Collapsed,   // 编辑态的初始值由 ShowPreview/SwitchToEdit 决定
                ToolTip = Framework.Lang.T("sticky.switchToEdit")
            };
            _modeButton.Click += (s, e) =>
            {
                if (_previewVisible) SwitchToEdit();
                else ShowPreview();
            };
            DockPanel.SetDock(_modeButton, Dock.Right);
            titleBar.Children.Add(_modeButton);

            // 使标题栏可拖动窗口
            titleBar.MouseLeftButtonDown += (s, e) => 
            {
                if (e.ClickCount == 2) return; // 双击不处理
                dialog.DragMove();
            };

            mainGrid.Children.Add(titleBar);

            // === 内容区域 ===
            var contentPanel = new Grid();
            contentPanel.Margin = new Thickness(12);
            Grid.SetRow(contentPanel, 1);

            // 编辑区（TextBox）
            _contentBox = new TextBox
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
                Foreground = (Brush)Application.Current.FindResource("BrushTextMain"),
                CaretBrush = (Brush)Application.Current.FindResource("BrushTextMain"),
                VerticalAlignment = VerticalAlignment.Stretch
            };
            // 三连击选中整行（对齐浏览器 textarea 的选段习惯）
            Framework.TripleClickSelect.Enable(_contentBox);
            // 新便签：首次输入内容时正式提交入库（不输入则不产生空便签）
            _contentBox.TextChanged += (s, e) =>
            {
                if (_isNewNote && _currentNote != null && !string.IsNullOrWhiteSpace(_contentBox.Text))
                {
                    _currentNote.Content = _contentBox.Text;
                    CommitNewNote();
                    _originalContent = _contentBox.Text;
                    _onSaved?.Invoke();
                }
            };
            // 预览宿主（#87）：与编辑框同格叠放，靠 Visibility 互斥切换——
            // 布局/外边距/窗口尺寸全不动，且 _contentBox.Text 仍是内容唯一真源（保存路径零改动）
            _previewHost = new MarkdownPreviewHost
            {
                Background = (Brush)Application.Current.FindResource("BrushInputBG"), // 与面板同底，避免首帧白闪
            };
            _previewHost.DoubleClicked += SwitchToEdit;                       // 页内双击
            _previewHost.LinkClicked += OpenExternalLink;
            _previewHost.Failed += OnPreviewFailed;

            var contentStack = new Grid();
            contentStack.Children.Add(_contentBox);
            contentStack.Children.Add(_previewHost);
            Grid.SetRow(contentStack, 0);
            contentPanel.Children.Add(contentStack);

            // 底部按钮栏
            var footerPanel = new DockPanel
            {
                Margin = new Thickness(0, 8, 0, 0),
                LastChildFill = false
            };

            // 不硬编码宽高：全局按钮样式自带 Padding，固定尺寸会裁剪文字
            var saveBtn = new Button
            {
                Content = Framework.Lang.T("common.save"),
                Margin = new Thickness(0, 0, 8, 0),
                Style = (Style)Application.Current.FindResource("PrimaryButtonStyle"),
                // 出生即收起：只有真正进编辑态才显示（用户反馈"不点编辑不该有保存按钮"）。
                // 默认 Visible 会让它在任何时序缝隙里先冒出来一下
                Visibility = Visibility.Collapsed
            };
            _saveButton = saveBtn;   // 渲染态下隐藏：不在编辑态时"保存"没有意义
            saveBtn.Click += (s, e) =>
            {
                ExplicitSave();
            };
            DockPanel.SetDock(saveBtn, Dock.Left);
            footerPanel.Children.Add(saveBtn);

            var copyBtn = new Button
            {
                Content = Framework.Lang.T("sticky.copyAllText"),
                Style = (Style)Application.Current.FindResource("StandardButtonStyle")
            };
            copyBtn.Click += (s, e) =>
            {
                try { Clipboard.SetText(_contentBox.Text); }
                catch { }
            };
            DockPanel.SetDock(copyBtn, Dock.Left);
            footerPanel.Children.Add(copyBtn);

            contentPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            contentPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(footerPanel, 1);
            contentPanel.Children.Add(footerPanel);

            // 切换按钮从第一帧就在（初始是编辑态语义）——预览首次初始化要建浏览器进程，
            // 按钮若等初始化成功才现身，用户会觉得"打开后卡了一下才有反应"
            UpdateModeButton();

            mainGrid.Children.Add(contentPanel);
            dialog.Content = outerBorder;
        }

        /// <summary>
        /// 进入预览态：把编辑框的当前文本转 HTML 交渲染页画出来（#87）。
        /// 失败（WebView2 运行时缺失等）自动退回编辑态，不打断用户。
        /// </summary>
        private async void ShowPreview()
        {
            if (_previewHost is not { } host || _contentBox is not { } box || _previewFailed || _disposed || _previewPreparing) return;

            // 预览前先落库：列表/统计立刻反映最新内容，也避免切来切去丢改动
            SaveIfChanged();
            // 按钮立刻出现（此刻仍是编辑态语义），别等 WebView2 初始化完才让它现身——
            // 首帧要建浏览器进程，按钮迟到会被读成"卡顿"
            UpdateModeButton();

            // **先等预览就绪再切换视图**（踩坑教训：先藏编辑框再初始化，一旦初始化吊住，
            // 用户就停在一片空白且无法输入的死状态里）。就绪前保持编辑器可见可编辑。
            _previewPreparing = true;
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var ok = await host.EnsureReadyAsync();
                if (_disposed) return;
                if (!ok)
                {
                    SwitchToEdit();   // OnPreviewFailed 已记日志，这里只复位视图
                    return;
                }
                // 首次打开的成本（建控件/建浏览器进程/导航/页面就绪）——留痕便于判断"卡顿"来自哪一段
                Framework.RuntimeLog.Debug("StickyMarkdown", $"预览就绪耗时 {sw.ElapsedMilliseconds}ms");

                _previewVisible = true;
                box.Visibility = Visibility.Collapsed;
                host.Render(Services.MarkdownService.ToHtml(box.Text));
                // 等内容真画上去再显形：否则先露出"空的底色面板"再跳出内容，又是一次闪烁
                var painted = await host.WaitFirstRenderAsync(2000);
                if (_disposed) return;
                if (!painted) Framework.RuntimeLog.Debug("StickyMarkdown", "首帧渲染回报超时，直接显形");
                host.MakeInteractive();
                UpdateModeButton();
            }
            finally
            {
                _previewPreparing = false;
            }
        }

        /// <summary>切回源码编辑态。内容唯一真源始终是编辑框，这里不做任何回写。</summary>
        private void SwitchToEdit()
        {
            if (_disposed) return;
            _previewVisible = false;
            _previewHost?.Clear();                                   // 释放页内渲染对象（图/SVG 不小）
            if (_previewHost != null) _previewHost.Visibility = Visibility.Collapsed;
            if (_contentBox != null)
            {
                _contentBox.Visibility = Visibility.Visible;
                _contentBox.Focus();
            }
            UpdateModeButton();
        }

        /// <summary>切换按钮的文案与可用性：显示的是"点下去会变成什么"。</summary>
        private void UpdateModeButton()
        {
            // 渲染态没有"保存"可点（不在编辑态，改的是编辑框文本）——随状态一起显隐
            if (_saveButton != null) _saveButton.Visibility = _previewVisible ? Visibility.Collapsed : Visibility.Visible;
            if (_modeButton == null) return;
            if (_previewFailed) { _modeButton.Visibility = Visibility.Collapsed; return; }
            _modeButton.Visibility = Visibility.Visible;
            var key = _previewVisible ? "sticky.switchToEdit" : "sticky.switchToPreview";
            _modeButton.Content = Framework.Lang.T(key);
            _modeButton.ToolTip = Framework.Lang.T(key);
        }

        /// <summary>预览不可用（WebView2 初始化失败）：留在编辑态，按钮隐掉，行为等同改造前。</summary>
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

        /// <summary>预览页里的外链：交系统默认浏览器打开（页面自身不导航）</summary>
        private static void OpenExternalLink(string url)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(url)) return;
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[StickyNote] 打开外链失败: {ex.Message}");
            }
        }

        /// <summary>释放预览宿主（窗口关闭时调用；App 退出兜底只见可视树里的实例，窗口一关就够不着了）</summary>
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

            // 新便签在关闭/切换场景：仅当内容非空才提交入库，空的新便签直接丢弃（避免留下空便签）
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
            StickyNoteManager.Update(_currentNote);
            _originalContent = newContent;

            _onSaved?.Invoke();
        }

        /// <summary>显式保存（保存按钮 / Ctrl+S）：新便签即使内容为空也提交入库（用户明确意图）</summary>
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

        /// <summary>将新便签正式提交入库（调用调用方的提交回调，如插入便签列表）</summary>
        private void CommitNewNote()
        {
            _isNewNote = false;
            var handler = _onCommitNew;
            _onCommitNew = null;
            if (_currentNote is { } note) handler?.Invoke(note);
        }

        /// <summary>
        /// 关闭便签视图。**只 Hide 不 Close**（2026-09-22 性能整改）：窗口连同其中的 WebView2 留着重用，
        /// 下次打开便签不必重建浏览器进程（实测省掉约 1 秒）。真释放走应用退出时的
        /// <c>App.DisposeAllWebView2</c>（隐藏窗口仍在 Application.Windows 里，兜得住）。
        /// </summary>
        private void SaveAndClose()
        {
            SaveIfChanged();
            // 收起前先回到"中性视觉态"（无保存按钮、无上一轮渲染内容）：Windows 会缓存被隐藏窗口的
            // 位图，下次显示时先亮一帧旧位图——编辑态关闭时那张位图里有保存按钮，于是
            // "打开便签看到保存按钮一闪再消失"（用户反馈 #87）。缓存成中性态就没有这一帧
            if (_saveButton != null) _saveButton.Visibility = Visibility.Collapsed;
            _previewHost?.Clear();   // 同上：避免下一轮开窗先闪出上一条便签的渲染内容
            _previewVisible = false;
            try { _dialog?.Hide(); } catch { }
            _currentNote = null;
        }

        public void SyncPosition(double left, double top, double width, double height)
        {
            if (_dialog is { IsLoaded: true } dialog)   // 与 IsOpen 同一条件
            {
                dialog.Left = left;  // left 已经是 sidebar 右侧边缘的 X 坐标，直接使用
                dialog.Top = top;
                dialog.Height = height;
            }
        }

        public void Activate()
        {
            if (_dialog is { IsLoaded: true } dialog)   // 与 IsOpen 同一条件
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
